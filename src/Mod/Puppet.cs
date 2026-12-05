// Another player as seen in our world: a ped we spawn and steer, plus a horse
// when they ride. While our game runs the area they are in, it also catches
// hits from our NPCs so their own character can take them.
using System.Collections.Generic;
using RDR2;
using RDR2.Math;
using RDR2.Native;
using RDR2Coop.Net;

namespace RDR2Coop.Mod
{
    sealed class Puppet
    {
        public uint PedModel { get; private set; }
        public int Handle => _ped;
        public int HorseHandle => _horse;
        public bool HasWaitingHorse => !_wasMounted && Peds.Exists(_horse);   // their horse stands where they got off
        public uint HorseModel => _horseModel;
        int _ped;
        int _horse;
        uint _horseModel;
        int _blip;
        int _threatBlip;
        string _name;
        static uint _pvpGroup;
        long _lastTaskMs;
        bool _standing, _horseStanding;
        // Our player sitting behind this stand-in (ride double): the game threw them off within a second or two when
        // the horse itself was given orders (29 Oct, both ways round). [Testing] RideDoubleSteer picks how the horse
        // is moved then: "rider" orders the stand-in in the saddle (as the game does with a gang member and a passenger),
        // "horse" the old way, "none" not at all. RideDoubleGroup=Yes also puts the stand-in in our group meanwhile.
        public static string CarrySteer = "rider";
        public static bool CarryGroup;
        bool _carrying;
        bool _wasMounted;
        bool _catchHits;
        bool _friendlyFire;
        readonly PuppetAim _aim = new PuppetAim();   // their aim and shots (AimShots.cs)
        public readonly Carrying Carried = new Carrying();   // what they carry (Carrying.cs)

        public bool Exists => Peds.Exists(_ped);
        public Vector3 Position => Peds.Position(_ped);

        public static Puppet Spawn(uint model, uint fallbackModel, Vector3 at, float heading, string name)
        {
            uint requested = model;   // compared next tick: the fallback must not look like a change
            uint spawnModel = model;
            if (!Peds.CanLoad(spawnModel) || !STREAMING.IS_MODEL_A_PED(spawnModel))
            {
                if (model == fallbackModel) return null;
                CoopScript.Log($"model {model:X8} not available, using {fallbackModel:X8}");
                spawnModel = fallbackModel;
            }
            // Non-blocking: request the model and retry on a later tick instead of stalling OnTick.
            int ped = Peds.TrySpawn(spawnModel, at, heading);
            if (ped == 0) return null;

            ENTITY.SET_ENTITY_INVINCIBLE(ped, true);
            PED.SET_PED_CAN_BE_KNOCKED_OFF_VEHICLE(ped, 1);   // never: on or off a horse is their game's call (it threw riders off at speed)
            ENTITY.SET_ENTITY_CAN_BE_DAMAGED(ped, false);
            PED.SET_PED_CAN_BE_TARGETTED(ped, false);
            PED.SET_PED_CONFIG_FLAG(ped, 249, true);   // PCF_BlockWeaponSwitching: taking a hit must not disarm the stand-in
            WEAPON.SET_PED_DROPS_WEAPONS_WHEN_DEAD(ped, false);
            PED.SET_PED_RELATIONSHIP_GROUP_HASH(ped, MISC.GET_HASH_KEY("PLAYER"));

            int blip = MAP.BLIP_ADD_FOR_ENTITY(MISC.GET_HASH_KEY("BLIP_STYLE_FRIENDLY"), ped);
            if (blip != 0) MAP._SET_BLIP_NAME(blip, name);
            Blips.Note(blip);

            return new Puppet { PedModel = requested, _ped = ped, _blip = blip, _name = name };
        }

        // The weapon in their hand (0 or unarmed: empty hands). Given with no ammo:
        // it's for show, and the stand-in ignores threats anyway (Peds.Spawn).
        // False while the weapon's model is still loading or the stand-in is still drawing it.
        //
        // Their weapon cycled on our screen (report of 3 Dec: "the host's character constantly cycles through
        // weapons, only on the guest's screen"; issue #7). The players' logs showed the stand-in's hand flipping
        // between two weapons, or between empty and unarmed, several times a second while theirs stayed the same:
        //  - it was given with unlocks honoured, so a weapon our own save hasn't unlocked (double-action, Schofield,
        //    a unique cattleman...) never arrived and the stand-in drew some other gun it had instead;
        //  - its hand was checked right after the equip order, before the draw finished, so every try counted as a
        //    miss, and every third miss took the weapon away and gave it again: the hand emptied and refilled forever.
        // Now: given once per weapon with unlocks ignored, like every other ped weapon in the mod; checked after the
        // draw has had time; and a gun of the same kind the game hands out instead (a base model for a variant) counts.
        public bool ShowWeapon(uint weapon, long now)
        {
            uint unarmed = MISC.GET_HASH_KEY("WEAPON_UNARMED");
            if (weapon == 0 || weapon == unarmed || !WEAPON.IS_WEAPON_VALID(weapon))
            {
                _equipFor = 0;
                WEAPON.SET_CURRENT_PED_WEAPON(_ped, unarmed, true, 0, false, false);
                return true;
            }
            if (!WEAPON._HAS_WEAPON_ASSET_LOADED(weapon)) { WEAPON._REQUEST_WEAPON_ASSET(weapon, 31, false); return false; }
            uint held = Peds.CurrentWeapon(_ped);
            if (held == weapon || (held != 0 && _equipFor == weapon && SameKind(held, weapon))) { _equipFor = weapon; return true; }
            if (_equipFor == weapon && now - _equipAskedMs < EquipSettleMs) return false;   // still drawing it: no new order
            if (!WEAPON.HAS_PED_GOT_WEAPON(_ped, weapon, 0, false))
                WEAPON.GIVE_WEAPON_TO_PED(_ped, weapon, 100, true, false, 0, false, 0.5f, 1f, 0, true, 0f, false);
            WEAPON.SET_CURRENT_PED_WEAPON(_ped, weapon, true, 0, false, false);
            _equipFor = weapon;
            _equipAskedMs = now;
            return Peds.CurrentWeapon(_ped) == weapon;
        }
        uint _equipFor;        // the weapon the last equip order was for
        long _equipAskedMs;    // when it was given
        const int EquipSettleMs = 1500;   // a long gun's draw off the back takes about a second

        // Their weapon wouldn't show at all (the LeMat in the weapons test: given, asset loaded, never equipped).
        // The stand-in then holds the base gun of the same kind (a Cattleman for a revolver, a Carbine for a
        // repeater...), or empty hands, instead of whatever it held before. Returns what it now holds (0: empty hands).
        public uint ShowStandInFor(uint weapon)
        {
            uint g = WEAPON.GET_WEAPONTYPE_GROUP(weapon);
            if (g != 0 && (WEAPON.IS_WEAPON_A_GUN(weapon) || WEAPON.IS_WEAPON_BOW(weapon)))
                foreach (var name in BaseGuns)
                {
                    uint b = MISC.GET_HASH_KEY(name);
                    if (b == weapon || WEAPON.GET_WEAPONTYPE_GROUP(b) != g) continue;
                    if (!WEAPON._HAS_WEAPON_ASSET_LOADED(b)) { WEAPON._REQUEST_WEAPON_ASSET(b, 31, false); break; }
                    if (!WEAPON.HAS_PED_GOT_WEAPON(_ped, b, 0, false))
                        WEAPON.GIVE_WEAPON_TO_PED(_ped, b, 100, true, false, 0, false, 0.5f, 1f, 0, true, 0f, false);
                    WEAPON.SET_CURRENT_PED_WEAPON(_ped, b, true, 0, false, false);
                    _equipFor = weapon;   // ShowWeapon now takes this same-kind gun as theirs
                    _equipAskedMs = 0;
                    return b;
                }
            WEAPON.SET_CURRENT_PED_WEAPON(_ped, MISC.GET_HASH_KEY("WEAPON_UNARMED"), true, 0, false, false);
            return 0;
        }
        static readonly string[] BaseGuns =
        {
            "WEAPON_REVOLVER_CATTLEMAN", "WEAPON_PISTOL_VOLCANIC", "WEAPON_REPEATER_CARBINE", "WEAPON_RIFLE_SPRINGFIELD",
            "WEAPON_SNIPERRIFLE_ROLLINGBLOCK", "WEAPON_SHOTGUN_PUMP", "WEAPON_BOW",
        };

        // A gun the game equipped in place of the one asked for, of the same kind (a revolver for a revolver...).
        static bool SameKind(uint held, uint wanted)
        {
            if (!(WEAPON.IS_WEAPON_A_GUN(held) || WEAPON.IS_WEAPON_BOW(held))) return false;
            uint g = WEAPON.GET_WEAPONTYPE_GROUP(wanted);
            return g != 0 && g == WEAPON.GET_WEAPONTYPE_GROUP(held);
        }

        // On while our game runs the area this player is in: our NPCs' hits on
        // the puppet are caught and sent to them. Off: invincible stand-in.
        public void SetCatchHits(bool on)
        {
            if (on == _catchHits || !Exists) return;
            _catchHits = on;
            if (on) Peds.ArmTrap(_ped);
            else
            {
                ENTITY.SET_ENTITY_INVINCIBLE(_ped, true);
                ENTITY.SET_ENTITY_CAN_BE_DAMAGED(_ped, false);
            }
        }

        long _lastRagdollMs, _grappleHoldUntil;
        readonly RopeThrow _rope = new RopeThrow();
        PhysicsTether _tether;
        long _nextLassoEquip;
        uint _lassoModel;
        public int RopeTarget => _rope.Target;

        public void BeginLasso(int target, long now)
        {
            if (_rope.Target == target || !Peds.Exists(target) || !Exists) return;
            EndLasso(_rope.Target);
            _lassoModel = ENTITY.GET_ENTITY_MODEL(target);
            _nextLassoEquip = 0;
            _rope.Begin(target, now);
        }

        public void EndLasso(int target, bool clearTask = true)
        {
            if (target == 0 || target != _rope.Target) return;
            _tether?.Delete(); _tether = null;
            if (clearTask && Exists && (_rope.Phase == RopePhase.Throw || _rope.Phase == RopePhase.Attached))
            {
                int held = PED._GET_LASSO_TARGET(_ped);
                if (held == 0 || held == target) TASK.CLEAR_PED_TASKS(_ped, false, false);
            }
            _rope.End();
            _lastTaskMs = 0;
        }

        bool FollowLasso(PlayerState s, long now)
        {
            int target = _rope.Target;
            if (!Sync.Lasso || (s.Flags & StateFlags.Downed) != 0 || s.VehicleId != 0 || Cutscenes.Playing || MissionProbe.InMissionScene
                || !Peds.Exists(target) || ENTITY.GET_ENTITY_MODEL(target) != _lassoModel || ENTITY.IS_ENTITY_DEAD(target)
                || ENTITY.IS_ENTITY_DEAD(_ped) || PED.IS_PED_HOGTIED(target) || Cutscenes.IsSceneEntity(target))
            { EndLasso(target); return false; }
            bool roped = PED.IS_PED_LASSOED(target);
            bool ours = roped && PED._GET_LASSOER_OF_PED(target) == _ped;
            if (roped && !ours) { EndLasso(target); return false; }
            if (_tether != null && (ours || !PhysicsTether.Eligible(_ped, target)))
            {
                _tether.Delete(); _tether = null;
                if (!ours) { EndLasso(target); return false; }
            }
            var before = _rope.Phase;
            bool ready = false;
            if (before == RopePhase.Equip && !ours && now >= _nextLassoEquip)
            {
                _nextLassoEquip = now + 150;
                ready = WEAPON._IS_WEAPON_LASSO(Peds.CurrentWeapon(_ped)) || ShowWeapon(MISC.GET_HASH_KEY("WEAPON_LASSO"), now);
                if (ready && Position.DistanceTo(Peds.Position(target)) > Restraints.RopeReach) { EndLasso(target); return false; }
            }
            if (!ours && _rope.ThrowExpired(now))
            {
                TASK.CLEAR_PED_TASKS(_ped, false, false);
                _tether = PhysicsTether.Create(_ped, target);
            }
            var phase = _rope.Tick(ready, ours, now, _tether != null, _tether?.Attached == true);
            if (phase == RopePhase.Idle)
            {
                _tether?.Delete(); _tether = null;
                if (before != RopePhase.Attached && before != RopePhase.Tethered)
                    CoopScript.Log($"lasso: {_name} {before} timed out, hand {Peds.CurrentWeapon(_ped):X8}, distance {Position.DistanceTo(Peds.Position(target)):0.0} m, target allows lasso {PED._GET_PED_LASSO_HOGTIE_FLAG(target, 0)}");
                _lastTaskMs = 0;
                return false;
            }
            if (phase == RopePhase.Throw && before == RopePhase.Equip)
            {
                TASK.TASK_LASSO_PED(_ped, target);
                CoopScript.Log($"lasso: {_name} threw at {target} with {Peds.CurrentWeapon(_ped):X8}");
            }
            else if (phase == RopePhase.Attached && before != RopePhase.Attached)
                CoopScript.Log($"lasso: {_name} attached to {target}");
            else if (phase == RopePhase.Tethered && before != RopePhase.Tethered)
                CoopScript.Log($"lasso: {_name} physics rope attached at both ends to {target}");
            // Stand, turn, aim and navigation are primary tasks and would replace the native throw/hold.
            // A confirmed physics rope is independent of those tasks; the holder can walk and drag it.
            return phase != RopePhase.Tethered;
        }
        readonly Stance _stance = new Stance();   // their crouch, jumps, climbs and falls ([Visuals] Stance)
        readonly Emotes.Act _act = new Emotes.Act();   // the scenario it plays for its player
        readonly ReloadCue _reload = new ReloadCue();   // their reload, once per reload (src/Net/ReloadCue.cs)
        uint _reloadSaid;   // the weapon its reload was last logged for
        uint _reloadWeapon;    // the gun in its hand when this reload started
        long _reloadAt;        // when its gun was ordered up
        long _emptiedAt;       // when its clip was emptied (0: the gun isn't up yet)
        bool _reloadSeen;      // the game has started the reload
        const int TaskAimingGun = 357;   // active once the gun is up, on foot and in the saddle (seen in game, 1491.50)

        // Keeps Follow from overwriting a TASK_GRAPPLE lunge with Peds.Steer before contact.
        public void HoldForGrapple(int ms) { _grappleHoldUntil = System.DateTime.UtcNow.Ticks + ms * System.TimeSpan.TicksPerMillisecond; _lastTaskMs = 0; }

        // Seated behind a rider (ride double): no orders, only the flash and bang of their shots.
        public void ShowShots(PlayerState s, long now)
        {
            if (!Exists) return;
            if (_aim.ShowShots(_ped, s, now) && _friendlyFire) MaybeFlashThreat(s);
        }

        void MaybeFlashThreat(PlayerState s)
        {
            int me = PLAYER.PLAYER_PED_ID();
            if (!Peds.Exists(me)) return;
            var mePos = Peds.Position(me);
            bool aimedNear = (s.Pose & PoseFlags.Aiming) != 0 && Vec3.Distance(s.AimAt, CoopScript.ToNet(mePos)) < 5f;
            bool closeHip = (s.Pose & PoseFlags.Aiming) == 0 && Position.DistanceTo(mePos) < 40f;
            if (aimedNear || closeHip) FlashThreat(mePos);
        }

        // Flashes RDR2's red directional threat arc on the minimap edge pointing toward this stand-in.
        // BLIP_STYLE_ENEMY_PASSIVE_THREAT has BLIP_NULL sprite (no dot) and fades out over 3 s; placed at
        // 80 m along the attacker's direction so the rim activates even when they are inside radar range.
        public void FlashThreat(Vector3 mePos)
        {
            if (!Exists) return;
            var dir = Position - mePos;
            dir.Z = 0f;
            float len = dir.Length();
            if (len < 0.1f) return;
            Blips.Remove(ref _threatBlip);
            var edge = mePos + dir * (80f / len);
            _threatBlip = MAP.BLIP_ADD_FOR_COORDS(MISC.GET_HASH_KEY("BLIP_STYLE_ENEMY_PASSIVE_THREAT"), edge);
            if (_threatBlip != 0) Blips.Mine.Add(_threatBlip);
        }

        // Their emote (EmoteMenu.cs; the animation is loaded), as a secondary upper-body task: following, walking and
        // riding carry on under it, so Follow needn't know. Not while it lies down or sits in a vehicle, and never on an
        // animal stand-in ([Coop] AppearAs= can be any ped model): the gestures are for a human skeleton.
        public void PlayEmote(string dict, string clip, int ms)
        {
            if (!Exists || !PED.IS_PED_HUMAN(_ped) || PED.IS_PED_RAGDOLL(_ped) || PED.IS_PED_IN_ANY_VEHICLE(_ped, false)) return;
            TASK.TASK_PLAY_ANIM(_ped, dict, clip, 8f, -8f, ms, EmoteList.Flags, 0f, false, 0, false, "", false);
        }

        // vehicle: the local vehicle (real or copy) they sit in, 0 = none.
        public void Follow(PlayerState s, long now, int vehicle)
        {
            if (!Exists || Cutscenes.Scripted.Contains(_ped)) return;   // playing the host in a cutscene here
            if (_rope.Target != 0 && FollowLasso(s, now)) return;
            if (System.DateTime.UtcNow.Ticks < _grappleHoldUntil || PED.GET_PED_IS_BEING_GRAPPLED(_ped) || PED.GET_PED_GRAPPLE_STATE(_ped) > 0) { _lastTaskMs = 0; return; }
            if (WaitingHorses.TimeUp(_horse)) DeleteHorse();   // their horse waited ten minutes unridden
            ShowShots(s, now);
            if ((s.Flags & StateFlags.Downed) != 0)
            {
                // Down in their game: lie where they are.
                if (Position.DistanceTo(CoopScript.ToGame(s.Position)) > 3f)
                    ENTITY.SET_ENTITY_COORDS(_ped, CoopScript.ToGame(s.Position), false, false, false, false);
                if (now - _lastRagdollMs > 1500)
                {
                    _lastRagdollMs = now;
                    PED.SET_PED_TO_RAGDOLL(_ped, 2000, 2000, 0, false, false, null);
                }
                return;
            }
            if (vehicle != 0)
            {
                if (_wasMounted) Dismount();
                Peds.SitIn(_ped, vehicle, s.Seat);
                return;
            }
            if (PED.IS_PED_IN_ANY_VEHICLE(_ped, false))
            {
                TASK.CLEAR_PED_TASKS_IMMEDIATELY(_ped, false, true);
                _lastTaskMs = 0;
            }
            if (s.Mounted) { FollowMounted(s, now); return; }
            if (_wasMounted) Dismount();
            // One order at a time on foot: their scenario (they stand still by it), else a move that has
            // started, else their aim, else plain following. Skipping stance and aim meanwhile is safe: both reset after a pause.
            if (Visuals.Emotes && Emotes.Play(_ped, s, now, _act)) { _lastTaskMs = 0; return; }   // sitting, leaning...: not steered meanwhile
            if (Carried.PickingUp) { _lastTaskMs = 0; return; }   // let TASK_CARRIABLE attach a shoulder load before steering overrides it
            bool stance = _stance.Show(_ped, s, now);   // a move plays: Steer only snaps it if it falls far behind
            if (stance) { _lastTaskMs = now; _standing = false; }
            bool reloading = ShowReload(s, now, !stance, false);
            // The reload plays where they are: steering or the aim order would cancel it. A stand-in that
            // has fallen far behind is steered instead (walking and reloading cannot be one order anyway).
            if (reloading && Position.DistanceTo(CoopScript.ToGame(s.Position)) < Peds.TeleportDistance) { _lastTaskMs = 0; return; }
            if (!stance && _aim.OnFoot(_ped, s, now, ref _lastTaskMs)) return;   // aiming: its order walks it (a move that started plays out first)
            if (PED.IS_PED_RAGDOLL(_ped)) { _lastTaskMs = 0; return; }
            _lastTaskMs = Peds.Steer(_ped, s.Position, s.Velocity, s.Heading, false, _lastTaskMs, ref _standing, now);
        }

        // Their reload, on this screen: the gun comes up, its clip is emptied, and the game's own aim task loads it
        // round by round. TASK_RELOAD_WEAPON is no use for this: it drops the gun, waits 3 s with no animation and fills
        // the clip, while IS_PED_RELOADING says true all along. The clip is emptied only once the gun is up: in the
        // saddle an empty gun that is still down gets that same reload without an animation.
        // True while it plays, so the caller gives no other order. canStart: false while a stance move plays.
        bool ShowReload(PlayerState s, long now, bool canStart, bool mounted)
        {
            if (MissionProbe.InMissionScene || Cutscenes.Playing) return _reload.Playing;   // the scene takes no new native
            uint held = Peds.CurrentWeapon(_ped);
            bool ready = canStart && Visuals.Aiming && WEAPON.IS_WEAPON_A_GUN(held);
            bool done = _reload.Playing && ReloadDone(held, now);
            if (_reload.Update((s.Pose & PoseFlags.Reloading) != 0, ready, now, done))
            {
                _reloadWeapon = held;
                _reloadAt = now;
                _emptiedAt = 0;
                _reloadSeen = false;
                _aim.RaiseForReload(_ped, s, mounted);
            }
            else if (_reload.Playing && _emptiedAt == 0 && now - _reloadAt > 250   // the order has had time to start
                     && (TASK.GET_IS_TASK_ACTIVE(_ped, TaskAimingGun) || now - _reloadAt > 1500))
            {
                _emptiedAt = now;
                WEAPON.SET_AMMO_IN_CLIP(_ped, held, 0);
            }
            return _reload.Playing;
        }

        // The stand-in's own reload is over, never started, or its gun was swapped. Logged once per weapon: rounds going
        // in one after another are the proof that the animation plays (IS_PED_RELOADING is not).
        bool ReloadDone(uint held, long now)
        {
            if (held != _reloadWeapon) return true;
            if (_emptiedAt == 0) return false;
            if (PED.IS_PED_RELOADING(_ped))
            {
                _reloadSeen = true;
                int clip = ClipOf(held);
                if (clip > 0 && _reloadSaid != held)
                {
                    _reloadSaid = held;
                    CoopScript.Log($"reload shown for weapon {held:X8}: {clip} in the clip {now - _emptiedAt} ms after it was emptied, still loading");
                }
                return false;
            }
            return _reloadSeen || now - _emptiedAt > 500;
        }

        unsafe int ClipOf(uint weapon)
        {
            int ammo = -1;
            WEAPON.GET_AMMO_IN_CLIP(_ped, &ammo, weapon);
            return ammo;
        }

        static unsafe uint PvpGroup()
        {
            if (_pvpGroup != 0) return _pvpGroup;
            uint g = 0;
            PED.ADD_RELATIONSHIP_GROUP("COOP_PVP", &g);
            uint player = MISC.GET_HASH_KEY("PLAYER");
            PED.SET_RELATIONSHIP_BETWEEN_GROUPS(6, g, player);   // Hate both ways: red reticle, enemy threat and hit direction
            PED.SET_RELATIONSHIP_BETWEEN_GROUPS(6, player, g);
            return _pvpGroup = g;
        }

        public void SetFriendlyFire(bool on)
        {
            if (on == _friendlyFire || !Exists) return;
            _friendlyFire = on;
            _aim.AtPlayer = on;
            PED.SET_PED_CAN_BE_TARGETTED(_ped, on);
            PED.SET_PED_CONFIG_FLAG(_ped, 233, on);   // PCF_PedIsEnemyToPlayer
            PED.SET_PED_RELATIONSHIP_GROUP_HASH(_ped, on ? PvpGroup() : MISC.GET_HASH_KEY("PLAYER"));
            if (!on) Blips.Remove(ref _threatBlip);
            Blips.Remove(ref _blip);
            _blip = MAP.BLIP_ADD_FOR_ENTITY(MISC.GET_HASH_KEY(on ? "BLIP_STYLE_ENEMY" : "BLIP_STYLE_FRIENDLY"), _ped);
            if (_blip != 0) { if (!string.IsNullOrEmpty(_name)) MAP._SET_BLIP_NAME(_blip, _name); Blips.Note(_blip); }
        }

        // Damage our NPCs did to the puppet since the last call (our own shots
        // don't count), for that player to take.
        public int TakeHits(int myPed, out int bone, ICollection<int> ignoreAlso = null)
        {
            bone = 0;
            return _catchHits && Exists ? Peds.TakeTrapped(_ped, 0, myPed, out bone, ignoreAlso) : 0;
        }

        public void TakeHitsSplit(int myPed, out int npcDamage, out int myDamage, out int bone, ICollection<int> ignoreAlso = null)
        {
            npcDamage = 0; myDamage = 0; bone = 0;
            if (_catchHits && Exists) Peds.TakeTrappedSplit(_ped, myPed, out npcDamage, out myDamage, out bone, ignoreAlso);
        }

        void FollowMounted(PlayerState s, long now)
        {
            if (!Peds.Exists(_horse) || _horseModel != s.MountModel || !WaitingHorses.CanCarry(_horse, s.MountPosition))
            {
                if (!Peds.TryLoad(s.MountModel)) return;   // non-blocking: wait for mount model to stream in
                DeleteHorse();
                _horse = Peds.TrySpawn(s.MountModel, CoopScript.ToGame(s.MountPosition), s.MountHeading);
                if (_horse == 0) return;
                _horseModel = s.MountModel;
                ENTITY.SET_ENTITY_INVINCIBLE(_horse, true);
                ENTITY.SET_ENTITY_CAN_BE_DAMAGED(_horse, false);
                _lastTaskMs = 0;
            }

            if (!_wasMounted || !PED.IS_PED_ON_MOUNT(_ped))
            {
                if (WaitingHorses.Take(_horse)) _lastTaskMs = 0;   // back on the horse that waited: steer it afresh
                PED.SET_PED_ONTO_MOUNT(_ped, _horse, -1, true);
                _wasMounted = true;
            }
            int me = PLAYER.PLAYER_PED_ID();
            bool carrying = PED.IS_PED_ON_MOUNT(me) && PED.GET_MOUNT(me) == _horse;
            if (carrying != _carrying)
            {
                _carrying = carrying;
                _lastTaskMs = 0;
                if (CarryGroup)
                {
                    if (carrying) PED.SET_PED_AS_GROUP_MEMBER(_ped, PLAYER.GET_PLAYER_GROUP(PLAYER.PLAYER_ID()));
                    else PED.REMOVE_PED_FROM_GROUP(_ped);
                }
                CoopScript.Log($"ride double: our player {(carrying ? "sits behind" : "left")} a partner's stand-in (steer {CarrySteer}{(CarryGroup ? ", in our group" : "")})");
            }
            if (carrying && CarrySteer == "none") return;
            if (carrying && CarrySteer == "rider")
            {
                _aim.StopMounted(_ped);
                if (CatchUpCarried(me, s, now)) { _lastTaskMs = 0; return; }
                _lastTaskMs = Peds.SteerRider(_ped, s.MountPosition, s.Velocity, s.MountHeading, _lastTaskMs, ref _horseStanding, now);
                return;
            }
            _lastTaskMs = Peds.Steer(_horse, s.MountPosition, s.Velocity, s.MountHeading, true, _lastTaskMs, ref _horseStanding, now);
            ShowReload(s, now, true, true);   // in the saddle too: the horse is steered, the rider is free to reload
            if (!_reload.Playing) _aim.Mounted(_ped, s, now);
        }

        long _carryFarSince = -1, _lastCarryCatchUp;

        // Our player sits behind them (ride double) and their horse here has fallen behind theirs (its rider's order
        // stalled on a fence, a rock, a wall): put it where theirs is, with us back in the seat behind. Moving a horse
        // by coordinates can leave a passenger behind: then we're sat on again.
        bool CatchUpCarried(int me, PlayerState s, long now)
        {
            var target = CoopScript.ToGame(s.MountPosition);
            float gap = Peds.Position(_horse).DistanceTo(target);
            if (!Riding.CatchUp(gap, ref _carryFarSince, _lastCarryCatchUp, now)) return false;
            _lastCarryCatchUp = now;
            RideDouble.CaughtUpAt = now;   // if the move throws us off anyway, the ride puts us back for a moment rather than ending
            ENTITY._SET_ENTITY_COORDS_AND_HEADING(_horse, target, s.MountHeading, false, false, false);
            if (!PED.IS_PED_ON_MOUNT(_ped) || PED.GET_MOUNT(_ped) != _horse) PED.SET_PED_ONTO_MOUNT(_ped, _horse, -1, true);
            if (PED.GET_MOUNT(me) != _horse) PED.SET_PED_ONTO_MOUNT(me, _horse, RideDouble.Seat, true);
            _horseStanding = false;
            CoopScript.Log($"ride double: their horse here was {gap:0.0} m behind theirs: caught up (we're {(PED.GET_MOUNT(me) == _horse ? "still" : "NOT")} behind them)");
            return true;
        }

        void Dismount()
        {
            _wasMounted = false;
            _aim.StopMounted(_ped);
            bool waits = Visuals.Horses && Peds.Exists(_horse);   // their horse stays where they left it
            if (waits) WaitingHorses.Leave(_ped, _horse);
            TASK.CLEAR_PED_TASKS_IMMEDIATELY(_ped, false, true);
            if (!waits) DeleteHorse();
            _lastTaskMs = 0;
        }

        void DeleteHorse()
        {
            WaitingHorses.Take(_horse);
            RideDouble.LetGo(_horse);   // never with our player still sitting on it
            Peds.Delete(_horse);
            _horse = 0;
            _horseModel = 0;
        }

        public void Delete()
        {
            EndLasso(_rope.Target);
            Carried.Delete();
            Blips.Remove(ref _threatBlip);
            Blips.Remove(ref _blip);
            DeleteHorse();
            Peds.Delete(_ped);
            _ped = 0;
        }
    }
}
