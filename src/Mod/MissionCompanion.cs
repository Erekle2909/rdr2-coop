// Companion play (0.9.0-beta.8.6, [Gameplay] CompanionPlay). While the host runs a story
// mission and party members are near, each guest takes one of the mission's companion peds
// over on the HOST's game: that ped follows the guest's own player state (riding, walking,
// aiming, shots) instead of its mission AI, so the host fights next to "Dutch" who is
// actually their partner. The mission still sees exactly its cast (the ped never leaves its
// group), and the companion leaves the world stream meanwhile: everyone else just sees the
// guest's stand-in as before. The host assigns the roles and tells guests which one they play.
// The mission gets its actors back for cutscenes. When combat resumes, eligible guests can
// return to the same named allies even if the mission has replaced those actors.
using System;
using System.Collections.Generic;
using System.Linq;
using RDR2;
using RDR2.Native;
using RDR2Coop.Net;

namespace RDR2Coop.Mod
{
    sealed class MissionCompanion
    {
        sealed class Taken
        {
            public int Ped;
            public int Mount;              // the horse it sat on when taken (it rides along), 0 = it was on foot
            public uint Weapon;
            public readonly PuppetAim Aim = new PuppetAim();
            public long LastTaskMs;
            public bool Standing;
            public int HiddenPuppet, HiddenHorse;   // the guest's stand-in and its horse, hidden while the guest plays this companion
            public CompanionLook Look;
            public long LastLook;
        }

        const float GuestRange = 100f;   // further from the host: their own area, not our mission
        const float VehicleClearance = 6f;   // release/skip companions near wagons, boats, or trains so mission boarding never soft-locks
        readonly Dictionary<byte, Taken> _taken = new Dictionary<byte, Taken>();   // guest -> the companion they play
        /// <summary>The guests playing a companion now (their stand-in is hidden: the companion draws the fire).</summary>
        public static readonly HashSet<byte> Playing = new HashSet<byte>();
        readonly CompanionRoles _roles = new CompanionRoles();
        readonly CompanionLookLease _lease = new CompanionLookLease();
        readonly GuestCompanionLook _look = new GuestCompanionLook();
        uint _sequence, _guestBadgeModel;
        long _guestNow, _resumeAfter;
        ServerLink _link;

        public void HostTick(ServerLink link, MissionParty party, string mission, Func<byte, PlayerState?> stateOf, Func<byte, Puppet> puppetOf, bool combatActive, long now)
        {
            _link = link;
            bool hosting = link.IAmHost && Sync.CompanionPlay && party.IsHosting;
            if (_roles.SetMission(hosting ? party.Id : 0, mission) && _taken.Count > 0)
                ReleaseAll(puppetOf, "the party or mission changed");
            bool on = hosting && MissionProbe.StoryMission && !MissionProbe.InMissionScene && combatActive;
            if (!on)
            {
                if (_taken.Count > 0) ReleaseAll(puppetOf, combatActive ? "the mission cut to a scene, ended, or the party is off" : "combat ended");
                return;
            }

            // The mission's allies in our group (Dutch, Bill...), alive, in combat, and clear of vehicles.
            int group = PLAYER.GET_PLAYER_GROUP(PLAYER.PLAYER_ID());
            var mePos = Game.Player.Character.Position;
            var myPos = CoopScript.ToNet(mePos);
            var vehiclePositions = EntityScan.Vehicles(new[] { mePos }, GuestRange).Where(Peds.Exists).Select(Peds.Position).ToList();
            var takenPeds = new HashSet<int>(_taken.Values.Select(t => t.Ped));
            var comps = MissionRoles.Allies().Where(h => Peds.Exists(h) && PED.IS_PED_HUMAN(h) && !ENTITY.IS_ENTITY_DEAD(h)
                                                         && PED.IS_PED_GROUP_MEMBER(h, group, false)
                                                         && !PED.IS_PED_IN_ANY_VEHICLE(h, false)
                                                         && (takenPeds.Contains(h) || PED.IS_PED_IN_COMBAT(h, 0))
                                                         && !NearVehicle(Peds.Position(h), vehiclePositions)).ToList();
            var guests = new List<byte>();
            foreach (byte id in party.Members)
            {
                var s = stateOf(id);
                if (!s.HasValue) continue;
                var v = s.Value;
                if (v.Dead || (v.Flags & (StateFlags.Downed | StateFlags.InCutscene)) != 0) continue;
                if (Vec3.Distance(v.Position, myPos) > GuestRange) continue;
                guests.Add(id);
            }

            var want = Companion.Assign(guests, comps, CurrentPed, id => _roles.PreferredPed(id, comps, MissionRoles.NameOf));
            // Release what changed or went: a guest who left or went down, a companion the mission took back or lost.
            foreach (var kv in _taken.ToList())
            {
                var w = want.FirstOrDefault(p => p.Key == kv.Key);
                if (w.Key == 0 || w.Value != kv.Value.Ped || !Peds.Exists(kv.Value.Ped) || ENTITY.IS_ENTITY_DEAD(kv.Value.Ped))
                    Release(kv.Key, puppetOf(kv.Key), w.Key == 0 ? "the guest is out of the mission" : "the mission's cast changed");
            }
            foreach (var p in want)
                if (!_taken.ContainsKey(p.Key)) Take(link, p.Key, p.Value, puppetOf, party.Id);
            foreach (var kv in _taken)
            {
                if (kv.Value.Look.Model != 0 && now - kv.Value.LastLook >= CompanionLookLease.RefreshMs)
                {
                    kv.Value.LastLook = now;
                    link.SendNotice(kv.Key, NoticeKind.CompanionAppearance, kv.Value.Look.Format());
                }
                var s = stateOf(kv.Key);
                if (s.HasValue) Drive(kv.Value, kv.Key, s.Value, puppetOf, now);
            }
        }

        int CurrentPed(byte guest) => _taken.TryGetValue(guest, out var taken) ? taken.Ped : 0;
        public string RoleOf(byte guest) => _taken.TryGetValue(guest, out var taken) ? CompanionLook.Name(taken.Look.Model) ?? MissionRoles.NameOf(taken.Ped) : null;

        void Take(ServerLink link, byte guest, int ped, Func<byte, Puppet> puppetOf, uint party)
        {
            PED.SET_BLOCKING_OF_NON_TEMPORARY_EVENTS(ped, true);   // the mission's chores no longer reach it
            PED.SET_PED_KEEP_TASK(ped, true);
            TASK.CLEAR_PED_TASKS(ped, false, false);
            var t = new Taken { Ped = ped, Mount = PED.IS_PED_ON_MOUNT(ped) ? PED.GET_MOUNT(ped) : 0 };
            _taken[guest] = t;
            Playing.Add(guest);
            // Out of the world stream: its copy on the guests' screens would double the guest's own stand-in.
            OwnedWorld.CompanionSkip.Add(ped);
            if (t.Mount != 0) OwnedWorld.CompanionSkip.Add(t.Mount);
            string name = MissionRoles.NameOf(ped);
            _roles.Remember(guest, name);
            uint model = ENTITY.GET_ENTITY_MODEL(ped);
            string knownName = CompanionLook.Name(model);
            name = knownName ?? name ?? "a companion";
            link.SendNotice(guest, NoticeKind.Companion, name);
            if (knownName != null)
            {
                t.Look = new CompanionLook { Party = party, Sequence = NextSequence(), Model = model, Outfit = PED._GET_PED_META_OUTFIT_HASH(ped) };
                link.SendNotice(guest, NoticeKind.CompanionAppearance, t.Look.Format());
            }
            CoopScript.Note($"Co-op: {link.NameOf(guest)} plays {name}");
            CoopScript.Log($"companion play: {link.NameOf(guest)} plays {name} ({ped})");
            Hide(t, puppetOf(guest));
        }

        void Release(byte guest, Puppet puppet, string why, bool notifyGuest = true)
        {
            if (!_taken.TryGetValue(guest, out var t)) return;
            _taken.Remove(guest);
            Playing.Remove(guest);
            if (notifyGuest) _link?.SendNotice(guest, NoticeKind.CompanionEnd, "");   // their "Playing as" badge goes (older versions ignore it)
            if (notifyGuest && t.Look.Model != 0)
            {
                string end = new CompanionLook { Party = t.Look.Party, Sequence = NextSequence() }.Format();
                _link?.SendNotice(guest, NoticeKind.CompanionAppearance, end);
                _link?.SendNotice(guest, NoticeKind.CompanionAppearance, end);
            }
            Unhide(t, puppet);
            OwnedWorld.CompanionSkip.Remove(t.Ped);
            if (t.Mount != 0) OwnedWorld.CompanionSkip.Remove(t.Mount);
            ReturnToMission(t.Ped);
            CoopScript.Log($"companion play: {(MissionRoles.NameOf(t.Ped) ?? "companion")} ({t.Ped}) is the mission's again: {why}");
        }

        void ReleaseAll(Func<byte, Puppet> puppetOf, string why)
        {
            foreach (byte guest in _taken.Keys.ToList()) Release(guest, puppetOf(guest), why);
        }

        static void ReturnToMission(int ped)
        {
            if (!Peds.Exists(ped)) return;
            // Clearing tasks after the mission has put this actor in its scene can interrupt its animation.
            int scene = MissionProbe.Scene;
            bool inHostScene = MissionProbe.InMissionScene && scene != 0 &&
                (Cutscenes.HostParts.Contains(ped) || (ANIMSCENE.DOES_ANIM_SCENE_EXIST(scene) && ANIMSCENE.IS_ENTITY_PLAYING_ANIM_SCENE(ped, scene)));
            if (!inHostScene) TASK.CLEAR_PED_TASKS(ped, false, false);
            PED.SET_BLOCKING_OF_NON_TEMPORARY_EVENTS(ped, false);
            PED.SET_PED_KEEP_TASK(ped, false);
        }

        public void YieldToScene(Func<byte, Puppet> puppetOf)
        {
            if (_taken.Count > 0) ReleaseAll(puppetOf, "the mission cut to a scene");
        }

        public void GuestLeft(byte guest, Puppet puppet)
        {
            _roles.Forget(guest);
            Release(guest, puppet, "the guest left", false);
        }

        // Session over: the puppets go with it, so only the game side is handed back.
        public void Clear()
        {
            _look.End(_guestNow);
            _lease.Clear();
            if (_guestBadgeModel != 0) Feed.SetBadge(null);
            _guestBadgeModel = 0; _resumeAfter = 0;
            foreach (var t in _taken.Values)
            {
                OwnedWorld.CompanionSkip.Remove(t.Ped);
                if (t.Mount != 0) OwnedWorld.CompanionSkip.Remove(t.Mount);
                ReturnToMission(t.Ped);
            }
            _taken.Clear();
            _roles.SetMission(0, null);
            Playing.Clear();
        }

        uint NextSequence() { if (++_sequence == 0) _sequence++; return _sequence; }
        public string GuestAppearanceStatus => _look.Status;
        public uint GuestAppearanceModel => _look.Model;
        static Appearance ReadPlayerLook()
        {
            int p = PLAYER.PLAYER_PED_ID();
            return Peds.Exists(p) && PED.IS_PED_HUMAN(p) && PED.IS_PED_READY_TO_RENDER(p) ? Looks.Capture(p) : default;
        }
        public uint GuestAppearanceHead => _look.MeasureHead(ReadPlayerLook());
        public uint GuestAppearanceSourceHead => _look.SourceHead;
        public uint GuestAppearanceOriginalHead => _look.OriginalHead;
        public uint GuestAppearanceOriginalLook => _look.OriginalLook;
        public uint GuestAppearanceLook { get { var look = ReadPlayerLook(); return look.Tags != null && look.Tags.Count != 0 ? look.Signature() : 0; } }

        public void OnAppearance(byte from, string text, ServerLink link, MissionParty party, long now)
        {
            if (!link.IAmHost && party.IsMember) _lease.Receive(from, link.HostId, party.Id, text, now);
        }

        public void GuestTick(ServerLink link, MissionParty party, bool scene, bool guardBusy, long now)
        {
            _guestNow = now;
            if (link.State != LinkState.Connected || link.IAmHost || !party.IsMember) _lease.Clear();
            else if (scene || MissionProbe.InMissionScene || Cutscenes.Active || HostWorld.Swapping) _lease.Close();
            uint role = _lease.Active(link.HostId, party.Id, now);
            if (role != _guestBadgeModel || (role != 0 && Feed.RoleBadge != "Playing as " + CompanionLook.Name(role)))
            {
                _guestBadgeModel = role;
                Feed.SetBadge(CompanionLook.Name(role));
            }
            if (!Sync.CompanionAppearance || guardBusy || HostWorld.Swapping || now < _resumeAfter || !party.Near
                || (role != 0 && SAVE.SAVEGAME_IS_SAVE_PENDING())) role = 0;
            _look.Tick(role, _lease.Current.Outfit, now);
        }

        public bool PreparePlayerSnapshot()
        {
            _resumeAfter = _guestNow + 2500;
            return _look.Restore(_guestNow);
        }

        // The companion does what the guest does: rides (its own horse follows the guest's), walks,
        // aims, fires (the flash and sound; the damage still comes from the guest's hits on copies).
        void Drive(Taken t, byte guest, PlayerState s, Func<byte, Puppet> puppetOf, long now)
        {
            if (!Peds.Exists(t.Ped)) return;
            Hide(t, puppetOf(guest));   // every tick: a stand-in rebuilt meanwhile comes back visible
            if (s.Mounted && Peds.Exists(t.Mount))
            {
                if (!PED.IS_PED_ON_MOUNT(t.Ped)) PED.SET_PED_ONTO_MOUNT(t.Ped, t.Mount, -1, true);
                t.LastTaskMs = Peds.Steer(t.Mount, s.MountPosition, s.Velocity, s.MountHeading, true, t.LastTaskMs, ref t.Standing, now);
            }
            else if (!t.Aim.OnFoot(t.Ped, s, now, ref t.LastTaskMs))
                t.LastTaskMs = Peds.Steer(t.Ped, s.Position, s.Velocity, s.Heading, false, t.LastTaskMs, ref t.Standing, now);
            if (s.Weapon != 0 && s.Weapon != t.Weapon && WEAPON.IS_WEAPON_VALID(s.Weapon))
            {
                WEAPON.GIVE_WEAPON_TO_PED(t.Ped, s.Weapon, 100, true, false, 0, false, 0.5f, 1f, 0, true, 0f, false);
                WEAPON.SET_PED_INFINITE_AMMO(t.Ped, true, s.Weapon);
                WEAPON.SET_CURRENT_PED_WEAPON(t.Ped, s.Weapon, true, 0, false, false);
                t.Weapon = s.Weapon;
            }
            t.Aim.ShowShots(t.Ped, s, now);
        }

        // The guest's stand-in doubles the companion on our screen while they play it: hidden
        // (it is still steered, so it reappears right where they are when the mission takes over).
        static void Hide(Taken t, Puppet p)
        {
            if (p == null) return;
            if (p.Exists)
            {
                ENTITY.SET_ENTITY_VISIBLE(p.Handle, false);
                ENTITY.SET_ENTITY_COLLISION(p.Handle, false, false);
                t.HiddenPuppet = p.Handle;
            }
            if (Peds.Exists(p.HorseHandle))
            {
                ENTITY.SET_ENTITY_VISIBLE(p.HorseHandle, false);
                ENTITY.SET_ENTITY_COLLISION(p.HorseHandle, false, false);
                t.HiddenHorse = p.HorseHandle;
            }
        }

        static void Unhide(Taken t, Puppet p)
        {
            int puppet = p != null && p.Exists ? p.Handle : t.HiddenPuppet;
            if (Peds.Exists(puppet))
            {
                ENTITY.SET_ENTITY_COLLISION(puppet, true, true);
                ENTITY.SET_ENTITY_VISIBLE(puppet, true);
            }
            int horse = p != null && Peds.Exists(p.HorseHandle) ? p.HorseHandle : t.HiddenHorse;
            if (Peds.Exists(horse))
            {
                ENTITY.SET_ENTITY_COLLISION(horse, true, true);
                ENTITY.SET_ENTITY_VISIBLE(horse, true);
            }
        }

        static bool NearVehicle(RDR2.Math.Vector3 pos, List<RDR2.Math.Vector3> vehicles)
        {
            for (int i = 0; i < vehicles.Count; i++)
                if (pos.DistanceTo(vehicles[i]) < VehicleClearance) return true;
            return false;
        }

    }
}
