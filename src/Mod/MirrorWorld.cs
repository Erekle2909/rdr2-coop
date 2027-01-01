// Showing an area another game runs: our own game stops spawning people, and
// the owner's NPCs are drawn as copies ("mirrors") that follow its snapshots.
// Hits on mirrors go to the owner, which decides who dies.
using System;
using System.Collections.Generic;
using System.Linq;
using RDR2;
using RDR2.Math;
using RDR2.Native;
using RDR2Coop.Net;

namespace RDR2Coop.Mod
{
    sealed class MirrorWorld
    {
        sealed class Mirror
        {
            public int Ped;
            public uint Model;
            public uint Weapon;
            public long LastTaskMs;
            public long BrawlLogMs;   // the last "brawl: copy ... holds" line
            public int Group = -1;   // -1 not set yet, 0 neutral copies, 1 hostile
            public bool StandsBy;     // brawling with someone it can't fight here (we're down): hates nobody meanwhile
            public readonly BrawlTarget Brawl = new BrawlTarget();
            public uint Outfit;
            public int LastShots = -1;
            public long KillSentMs;      // we killed this copy (fists, a finishing move, anything): when the owner was told
            public bool KillPending;     // ... and the hit loop still has to tell them
            public bool KnockoutLogged;
            public bool Standing;
            public int Blip;
            public readonly MirrorTie Tie = new MirrorTie();
            public long LastTieFocusMs = -10000, LastTieSnapMs;
            public bool TackleSent;
            public uint LookSig;
            public bool? Guarded;        // can't be hurt here (the owner's horse, a mission ally); null: not set yet
            public EntityAction Action;
            public uint Scenario;
            public bool Bound;           // migration: our own real ped, driven after the stream's copy — never deleted here
            public int OldMaxHealth;     // ... its real health pool, back on it when the loan ends
            public readonly Gunfire Fire = new Gunfire();   // its shots as real 0-damage bullets
            public int Baseline = Peds.TrapHealth;          // the health its trap last knew: local hits show against it
            public byte HealthPct = 100;                    // the owner's last word on its health
            public Puppet RopeActor;                        // only the stand-in we ordered to throw at this copy
            public byte LastLassoer;
            public long NextLassoTask;
            public bool LassoSent;                          // we roped it ourselves and the owner was told
            public long LastRopeRequest;
            public long AliveSinceMs = -1;                  // the owner said "alive" again since then, after dead (CopyHealth.CorpseStaysDown)
            public readonly TalkTurn Talk = new TalkTurn(); // our greetings and taunts to it, each told to the owner once
            public int Deaths;                              // died here on its own while alive for the owner ...
            public long FirstDeathMs;                       // ... this many times since then (CopyHealth.Died)
            // The model's estimated health only informs a visual stagger. The owner confirms lethal hits.
            public int EstMax;
            public int Pending;
            public long PendingAt, LastFlinchMs = -1000;
            public bool WasOwnerDead;
            public readonly ImpactShots Sent = new ImpactShots();
        }

        sealed class MirrorVehicle
        {
            public int Veh;
            public uint Model;
            public int StandIn;        // invisible local driver when the owner's has none
            public long LastDriveMs;
            public long DriverlessSinceMs = -1;
            public long LastSpeedMs;
            public long LastSnapLogMs, LastSnapMs;
            public long FarSinceMs = -1;   // first moment of the current spell more than VehicleBlockedGap off
            public int Blip;
            public bool Blipped;
            public bool Destroyed;
        }

        // How copy vehicles follow the owner's: "drive" (an AI driver chases
        // the real position) or "glide" (the body follows it exactly by
        // velocity; the horses are only told how fast to pull).
        public static string VehicleMode = "glide";

        // Measurements, logged every 10 s while copies exist.
        double _gapSum; int _gapCount; float _gapMax; int _snaps; long _lastStatsMs;

        sealed class MirrorTrain
        {
            public int Train;
            public uint Config;
            public long LastFixMs;
            public List<int> Cars = new List<int>();   // its carriages, removed with it even when the engine went first
        }

        const float TrainFixDistance = 40f;
        readonly Dictionary<ushort, MirrorTrain> _trains = new Dictionary<ushort, MirrorTrain>();
        readonly List<int> _oldTrains = new List<int>();   // copies DELETE_MISSION_TRAIN didn't remove at once (one just made): tried again
        bool _trainsOff;

        const float ClearRadius = 200f;
        const float VehicleSnapDistance = 15f;
        // Glide holds a copy within ~1 m; one more than this off for a second is blocked (rock, fence, its own team).
        const float VehicleBlockedGap = 5f;
        readonly Dictionary<ushort, MirrorVehicle> _vehicles = new Dictionary<ushort, MirrorVehicle>();
        readonly WorldBuffer _buffer;
        readonly Dictionary<ushort, Mirror> _mirrors = new Dictionary<ushort, Mirror>();
        long _hitLogMs, _deadLogMs;   // diagnostics (0.9.0): one line a second at most
        readonly SpawnBudget _spawns = new SpawnBudget();   // new copies a frame: a busy town all at once
        const int KillWaitMs = 3000;  // a copy we killed stays down this long for the owner's game to catch up
        public static bool HitFeedback = true;   // [Visuals] HitFeedback: hit marker, local enemy flinch and confirmed kill cue
        readonly HitFeelStats _feel = new HitFeelStats();
        long _feelLogMs;
        readonly HashSet<uint> _missingModels = new HashSet<uint>();   // not in this game's files: never tried again
        readonly RetryBook _retry = new RetryBook();                     // refused or slow for now: tried again after a wait
        readonly Dictionary<uint, long> _loadingSince = new Dictionary<uint, long>();
        long _lastClearMs;
        readonly HashSet<int> _hidden = new HashSet<int>();
        readonly HashSet<ushort> _taken = new HashSet<ushort>();   // copy horses we got on: ours now, never copied again
        // Migration (bubbles, [Gameplay] EntityMigration): _bound = our own real peds a follower simulates
        // (driven after the follower's stream id); _sim = their peds granted to us (our game simulates them);
        // _released = stream entries of a handback, ignored until they stop coming (never a fresh copy of our own ped).
        readonly Dictionary<ushort, (int handle, int maxHealth)> _bound = new Dictionary<ushort, (int, int)>();
        readonly Dictionary<ushort, int> _sim = new Dictionary<ushort, int>();
        readonly HashSet<ushort> _released = new HashSet<ushort>();
        readonly HashSet<int> _horseLogged = new HashSet<int>();   // breeds already logged by the guest clear   // our own script-made people (camp, side quests), hidden while we show the owner's world
        // Shops (Net/ShopClerks.cs): our own clerks kept at their counters, and the owner's ids they stand for (no copy).
        readonly HashSet<int> _clerks = new HashSet<int>();
        readonly Dictionary<ushort, int> _clerkFor = new Dictionary<ushort, int>();
        static HashSet<uint> _shopScripts;
        static uint _neutralGroup, _hostileGroup;   // the joaat of fixed names: the same for every instance; made on first use, owner or follower
        byte _myId;

        public MirrorWorld(int smoothingMs) { _buffer = new WorldBuffer(smoothingMs); }

        // Dev bridge and watchdog (Mod/DevBridge.cs): what this mirror holds, read on the main tick.
        public int MirrorCount => _mirrors.Count;
        public int VehicleCount => _vehicles.Count;
        public int TrainCount => _trains.Count;
        public int HiddenCount => _hidden.Count;
        public int BoundCount => _bound.Count;

        /// <summary>Our copies by game handle: the owner's id for each and, for people, their last health share (0-100).</summary>
        public void Index(Dictionary<int, (ushort id, int hpPct, bool vehicle)> into)
        {
            foreach (var kv in _mirrors) if (kv.Value.Ped != 0) into[kv.Value.Ped] = (kv.Key, kv.Value.HealthPct, false);
            foreach (var kv in _vehicles) if (kv.Value.Veh != 0) into[kv.Value.Veh] = (kv.Key, -1, true);
        }

        public bool IsHidden(int ped) => _hidden.Contains(ped);

        public void Push(WorldSnapshot w, long at) => _buffer.Push(w, at);

        public void ConfirmKill(byte owner, string text, long now)
        {
            if (owner != _ownerId || !KillReceipt.Read(text, out uint seq, out ushort id)
                || !_mirrors.TryGetValue(id, out var m) || m.Guarded == true || !m.Sent.Confirm(seq, now, out int delay)) return;
            _feel.OwnerKills++; _feel.Confirmed(delay);
            if (HitFeedback) HitMarker.Kill();
            CoopScript.Log($"hit feedback: owner {owner} confirmed kill of copy {id} for shot {seq} after {delay} ms");
        }
        public long NewestMs => _buffer.NewestMs;

        // owner: the game whose area we show; puppets: every other player here.
        ServerLink _link;
        byte _ownerId;

        /// <summary>Bubbles ([Gameplay] Bubbles, src/Net/Bubbles.cs): one of these per linked player, next to our own
        /// world; nothing of ours is suppressed, cleared or hidden here then (the crowd rule in CoopScript decides).</summary>
        public static bool Bubbles;

        /// <summary>Everything this mirror made (copies, their vehicles, stand-in drivers, trains): our own world never
        /// sends these on (bubbles).</summary>
        public IEnumerable<int> MadeHandles() =>
            _mirrors.Values.Select(m => m.Ped).Concat(_vehicles.Values.SelectMany(v => new[] { v.Veh, v.StandIn })).Concat(_trains.Values.Select(t => t.Train)).Where(h => h != 0);

        public void Tick(ServerLink link, byte owner, IDictionary<byte, Puppet> puppets, long now)
        {
            _link = link;
            _ownerId = owner;
            if (!Bubbles) SuppressAmbient();
            // Sampled first: the clear keeps an ambient person one of these states is about to adopt (below).
            var states = _buffer.Sample(now);
            _lastStates = states;
            if (!Bubbles && now - _lastClearMs > 1000)
            {
                _lastClearMs = now;
                ClearLocalPeds(puppets.Values, states);
            }
            _myId = link.MyId;

            // Vehicles before people, so passengers have somewhere to sit.
            var drivenByCopy = new HashSet<ushort>(states.Where(e => e.VehicleId != 0 && e.Seat == -1 && !e.Dead).Select(e => e.VehicleId));
            var vseen = new HashSet<ushort>();
            foreach (var v in _buffer.SampleVehicles(now))
            {
                vseen.Add(v.Id);
                UpdateVehicle(v, drivenByCopy.Contains(v.Id), now);
            }
            foreach (var id in _vehicles.Keys.Where(id => !vseen.Contains(id)).ToList())
                if (!_vehicles.TryGetValue(id, out var sv) || !Cutscenes.Scripted.Contains(sv.Veh)) RemoveVehicle(id);
            LogStats(now);

            // Trains: none of our own while we show someone else's area.
            if (!_trainsOff && !Bubbles) { VEHICLE.SET_RANDOM_TRAINS(false); VEHICLE.DELETE_ALL_TRAINS(); _trainsOff = true; }
            foreach (int old in _oldTrains.ToList()) { int h = old; if (Peds.Exists(h)) DeleteTrain(ref h); if (!Peds.Exists(old)) _oldTrains.Remove(old); }
            var tseen = new HashSet<ushort>();
            foreach (var t in _buffer.LatestTrains())
            {
                tseen.Add(t.Id);
                UpdateTrain(t, now);
            }
            foreach (var id in _trains.Keys.Where(id => !tseen.Contains(id)).ToList()) RemoveTrain(id);

            // A copy horse we sit on is ours from now on (the owner's game keeps its own): steered after the
            // owner's, it would throw us straight off (guests couldn't ride a horse they took, 29 Oct).
            int myPed = PLAYER.PLAYER_PED_ID();
            int myMount = PED.IS_PED_ON_MOUNT(myPed) ? PED.GET_MOUNT(myPed) : 0;
            if (myMount != 0) foreach (var kv in _mirrors.Where(kv => kv.Value.Ped == myMount).ToList()) Take(kv.Key, kv.Value);

            var seen = new HashSet<ushort>();
            // Horses first, so their riders can be put on them in the same tick; nearest first, since only a few new
            // copies are made a frame (SpawnBudget: a whole town at once left 20 models refused in one second, 3 Dec logs).
            _spawns.NewFrame();
            var mePos = Peds.Position(myPed);
            foreach (var e in states.OrderBy(s => s.MountId == 0 ? 0 : 1).ThenBy(s => CoopScript.ToGame(s.Position).DistanceTo(mePos)))
            {
                seen.Add(e.Id);
                Update(e, puppets, now);
            }
            foreach (var id in _mirrors.Keys.Where(id => !seen.Contains(id)).ToList())
                if (!_mirrors.TryGetValue(id, out var sm) || !Cutscenes.Scripted.Contains(sm.Ped)) Remove(id);
            foreach (var id in _clerkFor.Keys.Where(id => !seen.Contains(id)).ToList()) _clerkFor.Remove(id);
            _released.RemoveWhere(id => !seen.Contains(id));   // the handback's stream entries stopped coming
            SimTick(now);
            TalkScan(now);

            if (now - _feelLogMs > 60000)
            {
                _feelLogMs = now;
                if (_feel.Any) { CoopScript.Log(_feel.Line()); _feel.Reset(); }
            }
            int me = PLAYER.PLAYER_PED_ID();
            foreach (var kv in _mirrors)
            {
                if (!Peds.Exists(kv.Value.Ped) || Cutscenes.Scripted.Contains(kv.Value.Ped)) continue;
                if (kv.Value.Guarded == true) { kv.Value.KillPending = false; continue; }
                // We killed our copy outright (a punch, a finishing move): the owner's NPC dies too (bug #9: it got back up).
                if (kv.Value.KillPending)
                {
                    kv.Value.KillPending = false;
                    int b = 0;
                    unsafe { PED.GET_PED_LAST_DAMAGE_BONE(kv.Value.Ped, &b); }
                    uint how = PED.GET_PED_CAUSE_OF_DEATH(kv.Value.Ped);
                    kv.Value.Sent.Sent(link.SendTrackedHit(owner, kv.Key, Hit.Kill, b, how), now);
                    _feel.Hits++;
                    if (HitFeedback) HitMarker.Hit();
                    CoopScript.Log($"copy {kv.Key} ({kv.Value.Model:X8}) killed in our game by us (cause {how:X8}): told {owner}'s game to kill it");
                    continue;
                }
                if (ENTITY.IS_ENTITY_DEAD(kv.Value.Ped)) continue;
                if (PED.IS_PED_INCAPACITATED(kv.Value.Ped))
                {
                    // We knocked this copy out (fists, a choke-out): the owner's game knocks out the real NPC
                    // (v14: before, the owner's NPC just stood there while its copy lay limp here).
                    if (!kv.Value.KnockoutLogged)
                    {
                        kv.Value.KnockoutLogged = true;   // once per knockout episode; reset below when it's up again
                        link.SendAction(owner, ActionKind.Knockout, kv.Key);
                        CoopScript.Log($"copy {kv.Key} ({kv.Value.Model:X8}) knocked out in our game: told {owner}'s game");
                    }
                }
                else kv.Value.KnockoutLogged = false;
                int damage = TakeDamage(kv.Value, me, out int bone);
                if (damage > 0)
                {
                    var hm = kv.Value;
                    hm.Sent.Sent(link.SendTrackedHit(owner, kv.Key, (short)Math.Min(damage, Hit.MaxDamage), bone, Peds.CurrentWeapon(me)), now);
                    if (now - _hitLogMs > 1000) { _hitLogMs = now; CoopScript.Log($"hit sent to {owner}'s game: copy {kv.Key}, damage {damage} (owner said {hm.HealthPct}% of ~{hm.EstMax}, {hm.Pending} pending)"); }
                    _feel.Hits++;
                    if (now - hm.PendingAt > KillGuess.PendingMs) hm.Pending = 0;
                    // A heavy hit may stagger a fighting enemy immediately. Health and the red kill cue await the owner.
                    if (HitFeedback && hm.Group == 1 && !hm.Bound && hm.Action == EntityAction.None && now - hm.LastFlinchMs >= 450
                        && !PED.IS_PED_ON_MOUNT(hm.Ped) && !PED.IS_PED_IN_ANY_VEHICLE(hm.Ped, false)
                        && KillGuess.Kills(hm.HealthPct, hm.EstMax, hm.Pending, damage, bone))
                    {
                        hm.LastFlinchMs = now;
                        if (PED.SET_PED_TO_RAGDOLL(hm.Ped, 300, 300, 0, false, false, null)) _feel.Staggers++;
                    }
                    hm.Pending += damage; hm.PendingAt = now;
                    if (HitFeedback) HitMarker.Hit();
                }
                // The owner's word on its health, applied to the trap: local hits measure against
                // the baseline, then the baseline follows the owner, so a copy limps and weakens
                // with the real one instead of standing fresh until it drops dead (v15).
                // Never below CopyHealth.FloorPct: held at 1 health, anything here killed it while the real one lived.
                int want = CopyHealth.Trap(kv.Value.HealthPct, Peds.TrapHealth);
                kv.Value.Baseline = want;
                if (ENTITY.GET_ENTITY_HEALTH(kv.Value.Ped) != want) ENTITY.SET_ENTITY_HEALTH(kv.Value.Ped, want, 0);
            }
        }

        // A copy's health drop against its baseline, if our player caused it (damage from anything
        // else is the owner's to tell us about). Reads like Peds.TakeTrapped, but the baseline moves
        // with the owner's HealthPct instead of snapping back to full.
        static unsafe int TakeDamage(Mirror m, int byPed, out int bone)
        {
            bone = 0;
            int health = ENTITY.GET_ENTITY_HEALTH(m.Ped);
            int damage = m.Baseline - health;
            if (damage <= 0) return 0;
            bool byUs = ENTITY.HAS_ENTITY_BEEN_DAMAGED_BY_ENTITY(m.Ped, byPed, true, true);
            int b = 0;
            if (PED.GET_PED_LAST_DAMAGE_BONE(m.Ped, &b)) bone = b;
            ENTITY.CLEAR_ENTITY_LAST_DAMAGE_ENTITY(m.Ped);
            PED.CLEAR_PED_LAST_DAMAGE_BONE(m.Ped);
            return byUs ? damage : 0;
        }

        // The owner's game says this copy's NPC lives, and it decides: up again where it fell. Removing it made it
        // vanish ("they fall off the map") and pop up again. Its trap and tasks are set again on the next update.
        static bool Revive(Mirror m)
        {
            PED.RESURRECT_PED(m.Ped);
            PED.REVIVE_INJURED_PED(m.Ped);
            if (ENTITY.IS_ENTITY_DEAD(m.Ped)) return false;
            TASK.CLEAR_PED_TASKS_IMMEDIATELY(m.Ped, false, true);
            m.KillSentMs = 0; m.KillPending = false; m.LastTaskMs = 0; m.Guarded = null; m.KnockoutLogged = false;
            m.Sent.Clear(); m.Pending = 0;
            return true;
        }

        // Whether we caused this copy's death: the game names us as its source, or we damaged it.
        // What the game says about a copy that died here on its own, so testers' logs show the cause.
        static string DeathNote(Mirror m, EntityState e)
        {
            int p = m.Ped;
            var at = Peds.Position(p);
            string how = $"cause {PED.GET_PED_CAUSE_OF_DEATH(p):X8}, held at {m.Baseline} health (owner {e.HealthPct}%), "
                       + $"{at.DistanceTo(CoopScript.ToGame(e.Position)):0.0} m from the owner's spot, {ENTITY.GET_ENTITY_HEIGHT_ABOVE_GROUND(p):0.0} m above ground";
            if (PED.IS_PED_SWIMMING(p)) how += ", swimming";
            if (FIRE.IS_ENTITY_ON_FIRE(p)) how += ", on fire";
            if (PED.IS_PED_FALLING(p)) how += ", falling";
            if (PED.IS_PED_RAGDOLL(p)) how += ", ragdoll";
            return how + $", {m.Deaths} in {CopyHealth.WindowMs / 1000} s";
        }

        // Test bridge "bump": every live copy that isn't ours on loan takes this much damage from nobody.
        public string Bump(int damage)
        {
            var said = new List<string>();
            foreach (var kv in _mirrors)
            {
                var m = kv.Value;
                if (m.Bound || !Peds.Exists(m.Ped) || ENTITY.IS_ENTITY_DEAD(m.Ped)) continue;
                int before = ENTITY.GET_ENTITY_HEALTH(m.Ped);
                PED.APPLY_DAMAGE_TO_PED(m.Ped, damage, 0, 0, 0);
                said.Add($"copy {kv.Key} {before}->{ENTITY.GET_ENTITY_HEALTH(m.Ped)}{(ENTITY.IS_ENTITY_DEAD(m.Ped) ? " dead" : "")}");
            }
            return said.Count == 0 ? "no live copies" : string.Join(", ", said);
        }

        static bool KilledByUs(int ped)
        {
            int me = PLAYER.PLAYER_PED_ID();
            // Dead, we kill nobody: while players lay dead every copy that came near died "by us" (cause 0) and the
            // host's NPCs were killed with it, hundreds a minute (several testers, 31 Oct).
            if (ENTITY.IS_ENTITY_DEAD(me)) return false;
            return PED.GET_PED_SOURCE_OF_DEATH(ped) == me || ENTITY.HAS_ENTITY_BEEN_DAMAGED_BY_ENTITY(ped, me, true, true);
        }

        void Update(EntityState e, IDictionary<byte, Puppet> puppets, long now)
        {
            if (PosseBountyCarry.OwnsCopy(_ownerId, e.Id, e.Model)) return;
            if (Cutscenes.Active && Cutscenes.SuppressedMirrorIds.Contains(e.Id))
            {
                if (_mirrors.ContainsKey(e.Id)) Remove(e.Id);
                return;
            }
            if (_mirrors.TryGetValue(e.Id, out var existing) && Cutscenes.Scripted.Contains(existing.Ped))
            {
                if (Peds.Exists(existing.Ped)) return;   // playing the host's cutscene here
                Cutscenes.Scripted.Remove(existing.Ped);
            }
            // The owner's own horse while they're on foot: their stand-in's horse already
            // waits where they got off (0.8.0), so a copy would be a second horse.
            if ((e.Flags & EntityFlags.PlayerHorse) != 0 && puppets.TryGetValue(_ownerId, out var op) && op.HasWaitingHorse)
            {
                if (_mirrors.ContainsKey(e.Id)) Remove(e.Id);
                return;
            }
            if (_taken.Contains(e.Id) || _released.Contains(e.Id) || _sim.ContainsKey(e.Id)) return;
            // The owner's shop clerk where we keep our own: ours stands for it (our shop sells only through ours).
            if (_clerks.Count > 0 && ClerkFor(e) != 0)
            {
                if (_mirrors.ContainsKey(e.Id)) Remove(e.Id);
                return;
            }
            if (!_mirrors.TryGetValue(e.Id, out var m) || m.Model != e.Model || !Peds.Exists(m.Ped))
            {
                if (m != null) Remove(e.Id);
                int ped, oldMax = 0;
                // Migration: this stream entry is our own real ped (a follower simulates it): bound, not spawned.
                bool bound = _bound.TryGetValue(e.Id, out var b) && Peds.Exists(b.handle);
                if (bound) { ped = b.handle; oldMax = b.maxHealth; }
                else
                {
                    ped = Adopt(e);   // a matching ambient ped of ours: bound, not deleted + spawned
                    if (ped == 0)
                    {
                        if (!ModelReady(e.Model, now) || !_spawns.Take()) return;   // no budget left this frame: next frame
                        ped = Peds.Spawn(e.Model, CoopScript.ToGame(e.Position), e.Heading);
                        if (ped == 0)
                        {
                            if (_retry.Failed(e.Model, now, 5000))
                                CoopScript.Log($"cannot spawn model {e.Model:X8} right now ({LiveHidden} of our own people hidden, {_mirrors.Count} copies): trying again in 5 s");
                            return;
                        }
                    }
                }
                int estMax = bound ? oldMax : ENTITY.GET_ENTITY_MAX_HEALTH(ped, false);
                m = new Mirror { Ped = ped, Model = e.Model, Bound = bound, OldMaxHealth = oldMax,
                                 EstMax = estMax > 0 && estMax < Peds.TrapHealth ? estMax : 0 };   // an adopted ped already trapped: unknown
                _mirrors[e.Id] = m;
                if (!bound)
                {
                    // It swims where the owner's NPC swims and never drowns here: if the real one drowns, the owner says so.
                    PED.SET_PED_CONFIG_FLAG(ped, 265, false);   // PCF_DrownsInWater
                    PED.SET_PED_CONFIG_FLAG(ped, 266, false);   // PCF_DiesInstantlyWhenSwimming
                }
                // A copy carries only what the owner says its NPC holds (the weapon lines below), never its model's own
                // loadout: a brawling copy with a revolver of its own drew it on a guest in a saloon fist fight (3 Dec).
                if (!bound && PED.IS_PED_HUMAN(ped)) WEAPON.REMOVE_ALL_PED_WEAPONS(ped, true, true);   // animals keep their bite
            }
            if (Cutscenes.Scripted.Contains(m.Ped)) return;   // playing the host's cutscene here

            // The owner's horse and a story mission's allies: shown, never hurt here, since the owner's game ignores
            // our hits on them (a copy we could kill only dropped and came back). Anyone else is damage-trapped.
            bool guarded = e.ProtectedFromHits;
            if (m.Guarded != guarded)
            {
                Peds.ArmTrap(m.Ped);   // full trap health either way, so the hit loop never reads a guarded copy's health as damage
                if (guarded)
                {
                    m.Sent.Clear(); m.Pending = 0; m.KillPending = false;
                    ENTITY.SET_ENTITY_INVINCIBLE(m.Ped, true); ENTITY.SET_ENTITY_CAN_BE_DAMAGED(m.Ped, false);
                }
                m.Guarded = guarded;
            }

            // The same named outfit as in the owner's game (not a random one).
            if (e.Outfit != 0 && e.Outfit != m.Outfit)
            {
                Looks.EquipOutfit(m.Ped, e.Outfit);
                m.Outfit = e.Outfit;
                m.LookSig = 0;   // the full look goes on top of the outfit again
            }
            if (_looks.TryGetValue(e.Id, out var look) && look.Model == e.Model && m.LookSig != look.Signature())
            {
                Looks.Apply(m.Ped, look);
                m.LookSig = look.Signature();
            }

            // A spawned ped starts in its model's default group; for Arthur's
            // or gang members' models that is the player's own group, which
            // the game won't let us aim at. Copies always use our own groups.
            int group = (e.Flags & EntityFlags.Hostile) != 0 ? 1 : 0;
            // A brawler whose opponent is down stands by: in the hostile group it still hated the PLAYER group, and
            // went for the next one in it, the host's stand-in.
            bool standsBy = e.Action == EntityAction.Fighting && Sync.Brawling && FightTarget(e, puppets) == 0;
            if (group != m.Group || standsBy != m.StandsBy)
            {
                EnsureGroups();
                PED.SET_PED_RELATIONSHIP_GROUP_HASH(m.Ped, group == 1 && !standsBy ? _hostileGroup : _neutralGroup);
                if (group != m.Group && PED.IS_PED_HUMAN(m.Ped)) Talkable(m.Ped, group == 0);
                m.Group = group;
                m.StandsBy = standsBy;
            }

            bool hostile = (e.Flags & EntityFlags.Hostile) != 0;
            Blips.Sync(ref m.Blip, m.Ped, (e.Flags & EntityFlags.Blipped) != 0 && !e.Dead,
                       hostile ? "BLIP_STYLE_ENEMY" : "BLIP_STYLE_COMPANION");

            bool deadHere = ENTITY.IS_ENTITY_DEAD(m.Ped);
            if (e.HealthPct != m.HealthPct) m.Pending = 0;   // the owner answered our hits: its word counts from here
            if (e.Dead)
            {
                m.WasOwnerDead = true; m.KillPending = false; m.AliveSinceMs = -1;
                if (!deadHere) ENTITY.SET_ENTITY_HEALTH(m.Ped, 0, 0);
                return;
            }
            if (m.WasOwnerDead)
            {
                if (deadHere && CopyHealth.CorpseStaysDown(ref m.AliveSinceMs, now)) return;   // the owner's dead flag may only have flickered
                m.WasOwnerDead = false; m.AliveSinceMs = -1; m.Sent.Clear(); m.Pending = 0;
                if (deadHere) { if (!Revive(m)) Remove(e.Id); return; }
            }
            if (deadHere)
            {
                if (m.Guarded != true && m.KillSentMs == 0 && KilledByUs(m.Ped)) { m.KillSentMs = now; m.KillPending = true; return; }
                if (m.KillSentMs > 0 && now - m.KillSentMs < KillWaitMs) return;
                // Keeps dying here on its own (54 times in a minute in one guest's log): a fresh copy at the owner's spot,
                // not up again where it fell.
                bool fresh = m.KillSentMs == 0 && CopyHealth.Died(ref m.Deaths, ref m.FirstDeathMs, now);
                if (fresh || now - _deadLogMs > 1000)
                {
                    _deadLogMs = now;
                    string what = m.KillSentMs > 0 ? $"copy {e.Id} we killed is still alive in the owner's game after {KillWaitMs / 1000} s"
                                                   : $"copy {e.Id} died in our game but not in the owner's, and not by us (source {PED.GET_PED_SOURCE_OF_DEATH(m.Ped)}; {DeathNote(m, e)})";
                    bool back = !fresh && Revive(m);
                    CoopScript.Log(what + (fresh ? $": died {CopyHealth.RespawnAfter} times in {CopyHealth.WindowMs / 1000} s, removed, respawns at the owner's spot"
                                         : back ? ": back on its feet where it fell" : ": the game won't revive it: removed, respawns"));
                    if (back) return;
                }
                else if (Revive(m)) return;
                Remove(e.Id); return;   // died here but not in the owner's game, and won't get up: respawn next tick
            }

            // We roped this copy ourselves: the owner's stand-in of us lassoes the real one.
            bool ropedByUs = Sync.Lasso && !guarded && PED.IS_PED_LASSOED(m.Ped) && PED._GET_LASSOER_OF_PED(m.Ped) == PLAYER.PLAYER_PED_ID();
            bool ownerHasOurRope = e.Action == EntityAction.Lassoed && e.Lassoer == _myId;
            if (ropedByUs != m.LassoSent || (!guarded && Sync.Lasso && ownerHasOurRope != ropedByUs && now - m.LastRopeRequest >= 1000))
            {
                m.LassoSent = ropedByUs;
                m.LastRopeRequest = now;
                _link?.SendAction(_ownerId, ropedByUs ? ActionKind.Lasso : ActionKind.Unlasso, e.Id);
                CoopScript.Log(ropedByUs ? $"lassoed copy {e.Id}: told the owner" : $"let go of copy {e.Id}: told the owner");
            }
            if (MirrorRestraint(m, e, guarded, now)) return;
            if (ropedByUs) return; // the rope controls this copy until the owner's snapshot catches up

            // We tackled or grappled this copy: tell the owner and leave the copy alone while the grapple runs.
            bool grappledByUs = PED.GET_PED_IS_BEING_GRAPPLED(m.Ped) && PED._GET_PED_GRAPPLER(m.Ped) == PLAYER.PLAYER_PED_ID();
            if (grappledByUs)
            {
                if (!m.TackleSent)
                {
                    m.TackleSent = true;
                    _link?.SendAction(_ownerId, ActionKind.Tackle, e.Id);
                    CoopScript.Log($"tackle: grappled copy {e.Id} ({m.Model:X8}): told {_ownerId}'s game");
                }
                return;
            }
            m.TackleSent = false;

            // The weapon and its shots go on before the mount and seat checks, so a rider
            // or passenger shows them too (before v15 only foot soldiers were ever armed).
            // Brawling: fists or the melee weapon only, whatever gun the owner's NPC is said to hold (a test owner that
            // said "revolver" mid-brawl got the copy shooting at the guest with real bullets, 3 Dec).
            bool brawl = e.Action == EntityAction.Fighting && Sync.Brawling && PED.IS_PED_HUMAN(m.Ped);
            if (brawl) { if (m.Weapon != BrawlWeapon(e.Weapon)) FistsOnly(m, e.Weapon); }
            else if (e.Weapon != 0 && e.Weapon != m.Weapon && WEAPON.IS_WEAPON_VALID(e.Weapon))
            {
                WEAPON.GIVE_WEAPON_TO_PED(m.Ped, e.Weapon, 100, true, false, 0, false, 0.5f, 1f, 0, true, 0f, false);
                WEAPON.SET_PED_INFINITE_AMMO(m.Ped, true, e.Weapon);
                WEAPON.SET_CURRENT_PED_WEAPON(m.Ped, e.Weapon, true, 0, false, false);
                m.Weapon = e.Weapon;
            }
            m.HealthPct = e.HealthPct;

            int newShots = Shots.NewShots(m.LastShots, e.Shots);
            m.LastShots = e.Shots;
            if (newShots > 0 && m.Weapon != 0 && (WEAPON.IS_WEAPON_A_GUN(m.Weapon) || WEAPON.IS_WEAPON_BOW(m.Weapon)))
                m.Fire.Add(newShots);
            m.Fire.Tick(m.Ped, m.Weapon, TargetOf(e, puppets), 0.25f, now);   // real 0-damage bullets; the damage comes from the owner

            if (e.MountId != 0 && _mirrors.TryGetValue(e.MountId, out var horse) && Peds.Exists(horse.Ped))
            {
                if (!PED.IS_PED_ON_MOUNT(m.Ped)) PED.SET_PED_ONTO_MOUNT(m.Ped, horse.Ped, -1, true);
                return;   // the horse's own steering moves them both
            }

            // In a vehicle: sit in the copy's seat; the vehicle's steering moves them.
            bool seated = false;
            int inside = VehicleHandle(e.VehicleId);   // a copy wagon, or a copy train's engine
            if (inside != 0)
                seated = Peds.SitIn(m.Ped, inside, e.Seat);
            else if (PED.IS_PED_IN_ANY_VEHICLE(m.Ped, false))
                TASK.CLEAR_PED_TASKS_IMMEDIATELY(m.Ped, false, true);   // got out in the owner's game

            if (seated) return;
            if (!guarded && !m.Bound && e.Action == EntityAction.None && now - m.LastFlinchMs < 300 && PED.IS_PED_RAGDOLL(m.Ped)) return;
            if (ActOut(m, e, puppets, now)) return;

            // Between shots: aim at whoever the owner says they fight.
            if ((e.Flags & EntityFlags.Shooting) != 0 && e.Aim != 0 && e.Velocity.Length < 1f)
            {
                if (now - m.LastTaskMs < Peds.RetaskEveryMs) return;
                m.LastTaskMs = now;
                m.Standing = false;
                TASK.TASK_AIM_GUN_AT_COORD(m.Ped, TargetOf(e, puppets), 600, false, false);
                return;
            }

            // A riderless horse right next to us: we may be getting on it; held still till we're on (then Take).
            if ((e.Flags & EntityFlags.Animal) != 0 && PED._IS_THIS_MODEL_A_HORSE(m.Model) && PED._IS_MOUNT_SEAT_FREE(m.Ped, -1)
                && Peds.Position(m.Ped).DistanceTo(Game.Player.Character.Position) < 3f) return;
            m.LastTaskMs = Peds.Steer(m.Ped, e.Position, e.Velocity, e.Heading,
                (e.Flags & EntityFlags.Animal) != 0, m.LastTaskMs, ref m.Standing, now);
        }

        // Busy towns stream dozens of models in at once, often slower than a
        // few frames: keep asking on later ticks and only give up after 15 s.
        bool ModelReady(uint model, long now)
        {
            if (_missingModels.Contains(model) || !_retry.CanTry(model, now)) return false;
            if (STREAMING.HAS_MODEL_LOADED(model)) { _loadingSince.Remove(model); return true; }
            if (!new Model(model).IsInCdImage) { _missingModels.Add(model); CoopScript.Log($"model {model:X8} isn't in the game files"); return false; }
            if (!_loadingSince.ContainsKey(model) && !SpawnBudget.MayLoad(_loadingSince.Count)) return false;   // enough loading already
            STREAMING.REQUEST_MODEL(model, false);
            if (!_loadingSince.TryGetValue(model, out long since)) _loadingSince[model] = now;
            else if (now - since > 15000)
            {
                _loadingSince.Remove(model);
                if (_retry.Failed(model, now, 60000)) CoopScript.Log($"model {model:X8} didn't load in 15 s: copies with it are invisible for now, tried again in a minute");
            }
            return false;
        }

        void UpdateVehicle(VehicleState v, bool copyDrives, long now)
        {
            if (Cutscenes.Active && Cutscenes.SuppressedMirrorIds.Contains(v.Id))
            {
                if (_vehicles.ContainsKey(v.Id)) RemoveVehicle(v.Id);
                return;
            }
            if (_vehicles.TryGetValue(v.Id, out var existing) && Cutscenes.Scripted.Contains(existing.Veh))
            {
                if (Peds.Exists(existing.Veh))
                {
                    if (existing.StandIn != 0) { Peds.Delete(existing.StandIn); existing.StandIn = 0; }
                    return;   // in the host's cutscene here
                }
                Cutscenes.Scripted.Remove(existing.Veh);
            }
            // A copy we blew up while the owner's wagon is whole (an older host called a parked or broken-down wagon
            // destroyed: guests drove behind a wheel-less, smoking mission wagon, 2 Dec): made anew.
            if (!_vehicles.TryGetValue(v.Id, out var mv) || mv.Model != v.Model || !Peds.Exists(mv.Veh) || (mv.Destroyed && (v.Flags & VehicleFlags.Destroyed) == 0))
            {
                if (mv != null) RemoveVehicle(v.Id);
                // A wreck we never saw whole: no copy (exploding a wagon the moment it's made was the last thing a
                // guest's game did before going down, JTG 3 Dec; and it set fires out of nowhere).
                if ((v.Flags & VehicleFlags.Destroyed) != 0) return;
                if (!STREAMING.IS_MODEL_A_VEHICLE(v.Model)) { _missingModels.Add(v.Model); return; }
                if (!Peds.Gate.Open || !ModelReady(v.Model, now)) return;
                var at = CoopScript.ToGame(v.Position);
                if ((v.Flags & VehicleFlags.Boat) == 0) at = OnGround(at);   // our ground, not the owner's height (a wagon appeared 42 m up, 30 Oct)
                int veh = VEHICLE.CREATE_VEHICLE(v.Model, at, v.Rotation.Z, false, false, false, false);
                STREAMING.SET_MODEL_AS_NO_LONGER_NEEDED(v.Model);
                if (veh == 0)
                {
                    if (_retry.Failed(v.Model, now, 5000)) CoopScript.Log($"cannot spawn vehicle model {v.Model:X8} right now: trying again in 5 s");
                    return;
                }
                ENTITY.SET_ENTITY_AS_MISSION_ENTITY(veh, true, true);
                ENTITY.SET_ENTITY_INVINCIBLE(veh, true);   // the owner's game decides what breaks
                ENTITY.SET_ENTITY_LOAD_COLLISION_FLAG(veh, true);
                if ((v.Flags & VehicleFlags.Draft) != 0)
                {
                    VEHICLE._SET_DRAFT_VEHICLE_ANIMALS_CAN_DETACH(veh, false);
                    VEHICLE._SET_DRAFT_VEHICLE_YOKE_CAN_BREAK(veh, false);
                }
                mv = new MirrorVehicle { Veh = veh, Model = v.Model };
                _vehicles[v.Id] = mv;
            }
            if (Cutscenes.Scripted.Contains(mv.Veh)) return;   // in the host's cutscene here
            mv.Blipped = (v.Flags & VehicleFlags.Blipped) != 0;
            Blips.Sync(ref mv.Blip, mv.Veh, mv.Blipped, "BLIP_STYLE_OBJECTIVE");
            if ((v.Flags & VehicleFlags.Destroyed) != 0)
            {
                if (!mv.Destroyed)
                {
                    mv.Destroyed = true;
                    ENTITY.SET_ENTITY_INVINCIBLE(mv.Veh, false);
                    ENTITY.SET_ENTITY_CAN_BE_DAMAGED(mv.Veh, true);
                    if (!ENTITY.IS_ENTITY_DEAD(mv.Veh)) VEHICLE.EXPLODE_VEHICLE(mv.Veh, true, false, 0, 0);
                    CoopScript.Log($"vehicle {v.Id} (model {v.Model:X8}) destroyed in owner's game: exploded copy");
                }
                return;
            }

            // We drive the copy ourselves: leave it to us (the owner's wagon won't follow yet).
            if (VEHICLE.GET_PED_IN_VEHICLE_SEAT(mv.Veh, -1) == PLAYER.PLAYER_PED_ID()) return;

            var target = CoopScript.ToGame(v.Position);
            var current = Peds.Position(mv.Veh);
            // A boat sits on OUR water: the two games can disagree about the water level (a host's rowboat on the river
            // by Saint Denis at 49.8 while our water there was at 40.5, 30 Oct: it floated 9 m up). Small differences
            // (waves) stay the owner's.
            if ((v.Flags & VehicleFlags.Boat) != 0 && WaterAt(target, out float water) && Math.Abs(target.Z - water) > BoatOffWater)
            {
                if (now - mv.LastSnapLogMs > 30000) { mv.LastSnapLogMs = now; CoopScript.Log($"boat {v.Id} model {v.Model:X8}: the owner's height {target.Z:0.0}, our water {water:0.0}: on our water"); }
                target = new Vector3(target.X, target.Y, water);
            }
            // Wheels follow our own ground: heights differ a little between the
            // two games. Boats keep the owner's height (water is level).
            bool onGround = (v.Flags & VehicleFlags.Boat) == 0;
            float gap = onGround ? current.DistanceTo2D(target) : current.DistanceTo(target);
            // Too far off, flipped, or thrown into the air: put it back on its
            // wheels at the right spot, facing the right way.
            // (Not right after a snap: the ground there may still be streaming
            // in, and "56 m above ground" then just means "no ground yet".)
            bool upset = onGround && now - mv.LastSnapMs > 2000
                && (ENTITY.IS_ENTITY_UPSIDEDOWN(mv.Veh) || ENTITY.GET_ENTITY_HEIGHT_ABOVE_GROUND(mv.Veh) > 3f);
            // Glide pulls hard, so a copy more than 5 m off for a second is stuck on something: snap it (in view too:
            // a wagon fell 51 m behind on screen at 6 m/s before the old 60 m rule snapped it, 30 Oct).
            if (gap <= VehicleBlockedGap) mv.FarSinceMs = -1;
            else if (mv.FarSinceMs < 0) mv.FarSinceMs = now;
            // At most one snap a second: a copy where our ground hasn't loaded fell and snapped every frame (122 in 10 s, 30 Oct).
            bool snap = now - mv.LastSnapMs > 1000 && (gap > VehicleSnapDistance || (mv.FarSinceMs >= 0 && now - mv.FarSinceMs > 1000));
            if (snap || upset)
            {
                if (onGround) target = OnGround(target);
                ENTITY.SET_ENTITY_COORDS_NO_OFFSET(mv.Veh, target, false, false, false);
                if (onGround) ENTITY.SET_ENTITY_ROTATION(mv.Veh, 0f, 0f, v.Rotation.Z, 2, true);
                else ENTITY.SET_ENTITY_ROTATION(mv.Veh, v.Rotation.X, v.Rotation.Y, v.Rotation.Z, 2, true);
                ENTITY.SET_ENTITY_VELOCITY(mv.Veh, CoopScript.ToGame(v.Velocity));
                mv.LastDriveMs = 0;
                mv.LastSnapMs = now;
                mv.FarSinceMs = -1;
                _snaps++;
                if (now - mv.LastSnapLogMs > 5000)
                {
                    mv.LastSnapLogMs = now;
                    CoopScript.Log($"snapped vehicle {v.Id} model {v.Model:X8}: gap {gap:0.0} m, upside down {ENTITY.IS_ENTITY_UPSIDEDOWN(mv.Veh)}, " +
                                   $"above ground {ENTITY.GET_ENTITY_HEIGHT_ABOVE_GROUND(mv.Veh):0.0} m, owner speed {v.Velocity.Length:0.0}");
                }
                return;
            }
            _gapSum += gap; _gapCount++; if (gap > _gapMax) _gapMax = gap;

            if (VehicleMode == "glide") { Glide(mv, v, target, current, onGround, copyDrives, now); return; }

            // Someone has to hold the reins so the horses pull (or the engine of
            // a boat runs): the copy of the owner's driver, else a hidden stand-in.
            int driver = DriverFor(mv, copyDrives, now);
            if (driver == 0) return;

            // Drive like the game does: towards where the real one is heading at
            // its speed, a little faster when behind, slower when ahead.
            if (now - mv.LastDriveMs >= Peds.RetaskEveryMs * 2)
            {
                mv.LastDriveMs = now;
                var vel = CoopScript.ToGame(v.Velocity);
                float speed = new Vector3(vel.X, vel.Y, 0f).Length();
                if (speed < 0.5f && gap < 2f)
                {
                    TASK.TASK_VEHICLE_DRIVE_TO_COORD(driver, mv.Veh, current, 0f, 0UL, v.Model, DriveMode, 3f, 0f);
                }
                else
                {
                    var toTarget = target - current;
                    float ahead = speed > 0.1f ? Vector3.Dot(toTarget, vel / speed) : 0f;   // + = we're behind
                    float command = Math.Max(1f, speed + Math.Max(-2f, Math.Min(3f, ahead * 0.5f)));
                    TASK.TASK_VEHICLE_DRIVE_TO_COORD(driver, mv.Veh, target + vel * 1.5f, command, 0UL, v.Model, DriveMode, 1f, 0f);
                }
            }

            // Drifted: steer the velocity back towards the line. Built from the
            // owner's velocity (never from our current one, which would pile up
            // frame after frame) and capped, so it can't run away.
            if (gap > 4f)
            {
                var cur = ENTITY.GET_ENTITY_VELOCITY(mv.Veh, 0);
                var owner = CoopScript.ToGame(v.Velocity);
                var pull = (target - current) * 0.5f;
                var want = new Vector3(owner.X + pull.X, owner.Y + pull.Y, 0f);
                float max = new Vector3(owner.X, owner.Y, 0f).Length() + 4f;
                if (want.Length() > max) want = want.Normalized * max;
                ENTITY.SET_ENTITY_VELOCITY(mv.Veh, new Vector3(want.X, want.Y, onGround ? cur.Z : owner.Z + pull.Z));
            }
        }

        const float BoatOffWater = 1.5f;

        // The water surface below a point, probed from 50 m above it (GET_WATER_HEIGHT found none there on the river).
        internal static unsafe bool WaterAt(Vector3 at, out float height)
        {
            float h = 0f;
            bool ok = WATER.TEST_VERTICAL_PROBE_AGAINST_ALL_WATER(at.X, at.Y, at.Z + 50f, 0, &h) != 0;
            height = h;
            return ok;
        }

        void Glide(MirrorVehicle mv, VehicleState v, Vector3 target, Vector3 current, bool onGround, bool copyDrives, long now)
        {
            bool draft = (v.Flags & VehicleFlags.Draft) != 0;
            int driver = draft && now - mv.LastSpeedMs >= VehicleSteer.DriveEveryMs ? DriverFor(mv, copyDrives, now) : 0;
            VehicleSteer.Glide(mv.Veh, v.Model, target, current, CoopScript.ToGame(v.Velocity), v.Rotation.Z, onGround, draft, driver, ref mv.LastSpeedMs, now);
        }

        void LogStats(long now)
        {
            if (now - _lastStatsMs < 10000) return;
            _lastStatsMs = now;
            if (_gapCount > 0 || _snaps > 0)
                CoopScript.Log($"vehicles ({VehicleMode}): {_vehicles.Count} copies, gap avg {_gapSum / Math.Max(1, _gapCount):0.0} m, max {_gapMax:0.0} m, snaps {_snaps}");
            if (_spawns.Deferred > 0)
                CoopScript.Log($"copies: {_mirrors.Count} shown; {_spawns.Deferred} new ones put off to a later frame in 10 s (up to {_spawns.MostInOneFrame} waiting in one frame; {SpawnBudget.PerFrame} a frame, {_loadingSince.Count} models loading)");
            _spawns.Report();
            _gapSum = 0; _gapCount = 0; _gapMax = 0; _snaps = 0;
            // People copies, when the count changes: testers' logs show whether the owner's people were made here at all.
            int people = _mirrors.Count, down = _mirrors.Values.Count(x => ENTITY.IS_ENTITY_DEAD(x.Ped));
            if (people != _statsPeople || down != _statsDown)
            {
                _statsPeople = people; _statsDown = down;
                CoopScript.Log($"people: {people} copies of the owner's ({down} down here)");
            }
        }
        int _statsPeople = -1, _statsDown = -1;

        // Driving style for the copies' drivers (GTA-family "normal").
        public static int DriveMode = 786603;

        int DriverFor(MirrorVehicle mv, bool copyDrives, long now)
        {
            int seated = VEHICLE.GET_PED_IN_VEHICLE_SEAT(mv.Veh, -1);
            if (copyDrives)
            {
                // The copied driver sits down in the people pass; make room for it.
                if (mv.StandIn != 0) { Peds.Delete(mv.StandIn); mv.StandIn = 0; }
                return seated != mv.StandIn ? seated : 0;
            }
            if (Peds.Exists(mv.StandIn)) return mv.StandIn;
            if (seated != 0) { mv.DriverlessSinceMs = -1; return seated; }   // e.g. a player's puppet
            // Give a player's puppet a second to take the reins before a stand-in does.
            if (mv.DriverlessSinceMs < 0) mv.DriverlessSinceMs = now;
            if (now - mv.DriverlessSinceMs < 1000) return 0;
            int ped = Peds.Spawn(ENTITY.GET_ENTITY_MODEL(PLAYER.PLAYER_PED_ID()), Peds.Position(mv.Veh), 0f);
            if (ped == 0) return 0;
            ENTITY.SET_ENTITY_VISIBLE(ped, false);
            ENTITY.SET_ENTITY_INVINCIBLE(ped, true);
            PED.SET_PED_CAN_BE_TARGETTED(ped, false);
            PED.SET_PED_INTO_VEHICLE(ped, mv.Veh, -1);
            mv.StandIn = ped;
            return ped;
        }

        // Plays a scenario (sitting, leaning, a piano) where the owner's ped plays it. Played in place, one on a seat
        // or a prop sat in mid-air wherever that prop isn't here at that height (another camp, a prop not streamed,
        // the riverboat's piano with the boat elsewhere: 30 Oct, seated NPCs and a partner at a piano floating). Up
        // off the ground: our own seat or prop of any kind right there if there is one, else standing on the ground.
        internal static void PlayScenario(int ped, uint scenario, Vector3 at, float heading)
        {
            var ground = OnGround(at);
            if (at.Z - ground.Z > 0.4f)
            {
                if (TASK.DOES_SCENARIO_EXIST_IN_AREA(at, 1.0f, true, 0, false))
                {
                    TASK.TASK_USE_NEAREST_SCENARIO_TO_COORD_WARP(ped, at, 1.0f, -1, true, false, false, false);
                    return;
                }
                ENTITY._SET_ENTITY_COORDS_AND_HEADING(ped, ground, heading, false, false, false);
                return;
            }
            ENTITY._SET_ENTITY_COORDS_AND_HEADING(ped, at, heading, false, false, false);
            TASK.TASK_START_SCENARIO_IN_PLACE_HASH(ped, scenario, -1, true, 0, heading, false);
        }

        // The ground under a point (searching from just above it), else the point. From 1 m up, not 5: a copy standing
        // by a table, a wagon or a shelf landed on top of it (3 Dec).
        internal static unsafe Vector3 OnGround(Vector3 p)
        {
            float z = 0f;
            if (MISC.GET_GROUND_Z_FOR_3D_COORD(p.X, p.Y, p.Z + 1f, &z, false)) return new Vector3(p.X, p.Y, z);
            // Our ground a little higher than the owner's here (5 m, as before): still on it, not under it.
            return MISC.GET_GROUND_Z_FOR_3D_COORD(p.X, p.Y, p.Z + 5f, &z, false) ? new Vector3(p.X, p.Y, z) : p;
        }

        void UpdateTrain(TrainState t, long now)
        {
            if (!_trains.TryGetValue(t.Id, out var mt) || mt.Config != t.Config || !Peds.Exists(mt.Train))
            {
                if (mt != null) RemoveTrain(t.Id);
                if (_missingModels.Contains(t.Config)) return;
                int train = TrainConfigs.Create(t.Config, CoopScript.ToGame(t.Position), t.Direction, false);
                if (train == 0)
                {
                    _missingModels.Add(t.Config);
                    CoopScript.Log($"cannot create train config {t.Config:X8}");
                    return;
                }
                ENTITY.SET_ENTITY_AS_MISSION_ENTITY(train, true, true);
                ENTITY.SET_ENTITY_INVINCIBLE(train, true);
                VEHICLE._SET_TRAIN_STOPS_FOR_STATIONS(train, false);   // it stops when the owner's stops
                mt = new MirrorTrain { Train = train, Config = t.Config };
                int cars = VEHICLE._GET_TRAIN_CARRIAGE_TRAILER_NUMBER(train);
                for (int i = 0; i < cars; i++) { int c = VEHICLE.GET_TRAIN_CARRIAGE(train, i); if (c != 0 && c != train) mt.Cars.Add(c); }
                _trains[t.Id] = mt;
                CoopScript.Log($"train {t.Id}: created config {t.Config:X8} with {t.Cars} cars");
            }
            // We drive this copy ourselves: the owner's train follows ours (TrainDrive).
            if (Sync.Trains && VEHICLE.GET_PED_IN_VEHICLE_SEAT(mt.Train, -1) == PLAYER.PLAYER_PED_ID()) return;

            var target = CoopScript.ToGame(t.Position);
            var current = Peds.Position(mt.Train);
            if (current.DistanceTo(target) > TrainFixDistance && now - mt.LastFixMs > 2000)
            {
                VEHICLE.SET_MISSION_TRAIN_COORDS(mt.Train, target);   // back onto the right spot of the track
                mt.LastFixMs = now;
                CoopScript.Log($"train {t.Id}: moved {current.DistanceTo(target):0} m to catch up");
            }
            // Same speed as the owner's, a little more or less to close a gap
            // along the track.
            TrainDrive.Follow(mt.Train, target, t.Speed);
        }

        unsafe void RemoveTrain(ushort id)
        {
            if (_trains.TryGetValue(id, out var mt) && Peds.Exists(mt.Train))
            {
                int h = mt.Train;
                if (Sync.Trains) TrainDrive.EmptySeats(h);   // stand-ins and copies sit in it now
                DeleteTrain(ref h);
                if (Peds.Exists(mt.Train)) { _oldTrains.Add(mt.Train); CoopScript.Log($"train {id}: the old copy is still there: removing it again"); }
            }
            // Its carriages too: an engine the game removed (out of range, say) left them standing on the track, and a
            // new copy came on top (the author in a tester's game 30 Oct, still several trains after the copies were rebuilt).
            if (mt != null)
            {
                int left = 0;
                foreach (int c in mt.Cars)
                    if (Peds.Exists(c)) { left++; Peds.Delete(c); }
                if (left > 0) CoopScript.Log($"train {id}: {left} carriages of the old copy removed");
            }
            _trains.Remove(id);
        }

        static unsafe void DeleteTrain(ref int h)
        {
            int t = h;
            VEHICLE.DELETE_MISSION_TRAIN(&t);
            h = t;
        }

        void RemoveVehicle(ushort id)
        {
            if (_vehicles.TryGetValue(id, out var mv)) { Blips.Remove(ref mv.Blip); Peds.Delete(mv.StandIn); Peds.Delete(mv.Veh); }
            _vehicles.Remove(id);
        }

        // For the state we broadcast (which copy we sit in) and for seating
        // other players' puppets in the copies.
        public int HandleOf(ushort id) => _mirrors.TryGetValue(id, out var m) && Peds.Exists(m.Ped) && !ENTITY.IS_ENTITY_DEAD(m.Ped) ? m.Ped : 0;
        public ushort IdOfPed(int handle)
        {
            if (!Peds.Exists(handle)) return 0;
            foreach (var entry in _mirrors)
                if (entry.Value.Ped == handle) return entry.Key;
            return 0;
        }

        public IEnumerable<(uint model, Vector3 pos)> CopyModels() => _mirrors.Values.Where(m => Peds.Exists(m.Ped)).Select(m => (m.Model, Peds.Position(m.Ped)));
        public IEnumerable<int> CopyHandles() => _mirrors.Values.Select(m => m.Ped).Where(Peds.Exists);

        public int VehicleHandle(ushort id) => id != 0 && _vehicles.TryGetValue(id, out var mv) && Peds.Exists(mv.Veh) ? mv.Veh
            : Sync.Trains && id != 0 && _trains.TryGetValue(id, out var mt) && Peds.Exists(mt.Train) ? mt.Train : 0;   // a train: its engine

        public ushort IdOfVehicle(int handle)
        {
            foreach (var kv in _vehicles) if (kv.Value.Veh == handle) return kv.Key;
            if (Sync.Trains) foreach (var kv in _trains) if (kv.Value.Train == handle) return kv.Key;
            return 0;
        }

        public bool IsBlippedVehicle(int handle)
        {
            foreach (var kv in _vehicles) if (kv.Value.Veh == handle) return kv.Value.Blipped;
            return false;
        }

        unsafe bool MirrorRestraint(Mirror m, EntityState e, bool guarded, long now)
        {
            bool tied = PED.IS_PED_HOGTIED(m.Ped), ownerTied = e.Action == EntityAction.Hogtied;
            bool beingTied = !tied && !guarded && (e.Flags & EntityFlags.Animal) == 0 && PED.IS_PED_BEING_HOGTIED(m.Ped);
            bool near = (ownerTied || beingTied) && !guarded && (e.Flags & EntityFlags.Animal) == 0
                && Peds.Position(m.Ped).DistanceTo(Game.Player.Character.Position) <= Restraints.HandReach;
            bool tying = near && beingTied && PED.IS_PED_HOGTYING(PLAYER.PLAYER_PED_ID());
            int carryState = tied || ownerTied ? ENTITY.GET_CARRIABLE_ENTITY_STATE(m.Ped) : 0;
            if (near && ownerTied)
            {
                int target = 0;
                if (PLAYER.GET_PLAYER_INTERACTION_TARGET_ENTITY(PLAYER.PLAYER_ID(), &target, false, false) && target == m.Ped) m.LastTieFocusMs = now;
            }
            // eCarriableState 10 is the cut-free interaction. A replica escaping on its own must never free the original.
            bool cutting = near && carryState == 10 && now - m.LastTieFocusMs <= 2000;
            var step = m.Tie.Tick(ownerTied, tied, tying, cutting, now);
            if (ownerTied && m.RopeActor != null)
            {
                m.RopeActor.EndLasso(m.Ped);
                m.RopeActor = null;
            }
            if ((step & TieStep.RequestTie) != 0) _link?.SendAction(_ownerId, ActionKind.Hogtie, e.Id);
            if ((step & TieStep.RequestFree) != 0) _link?.SendAction(_ownerId, ActionKind.CutFree, e.Id);
            if ((step & TieStep.TieHere) != 0) Peds.TieOnGround(m.Ped);
            if ((step & TieStep.FreeHere) != 0) Peds.FreeOnGround(m.Ped);
            if (ownerTied && tied && carryState <= 3 && now - m.LastTieSnapMs >= 800)
            {
                m.LastTieSnapMs = now;
                var at = CoopScript.ToGame(e.Position);
                if (Peds.Position(m.Ped).DistanceTo(at) > 2f) ENTITY._SET_ENTITY_COORDS_AND_HEADING(m.Ped, at, e.Heading, false, false, false);
            }
            return (step & TieStep.Hold) != 0;
        }

        // Does what the NPC is busy with in the owner's game (sitting, leaning,
        // hands up, cowering, lying limp, brawling, on a rope). True while it is: no steering then.
        bool ActOut(Mirror m, EntityState e, IDictionary<byte, Puppet> puppets, long now)
        {
            var action = e.Action;
            if (action == EntityAction.Fighting && !Sync.Brawling) action = EntityAction.None;
            if (action == EntityAction.Lassoed && (!Sync.Lasso || m.Guarded == true)) action = EntityAction.None;
            // Some scenarios walk about (carrying, patrolling): just follow those.
            if (action == EntityAction.Scenario && e.Velocity.Length > 0.6f) action = EntityAction.None;
            uint scenario = action == EntityAction.Scenario ? e.Scenario : 0;
            bool changed = action != m.Action || scenario != m.Scenario || (action == EntityAction.Lassoed && e.Lassoer != m.LastLassoer);
            if (changed)
            {
                if (m.Action != EntityAction.None) TASK.CLEAR_PED_TASKS(m.Ped, false, false);   // stand up, hands down
                if (m.Action == EntityAction.Lassoed) m.RopeActor?.EndLasso(m.Ped);
                m.RopeActor = null;
                m.Brawl.Reset();
                m.LastLassoer = e.Lassoer;
                m.NextLassoTask = 0;
                m.Action = action;
                m.Scenario = scenario;
                m.LastTaskMs = 0;
            }
            if (action == EntityAction.None) return false;

            var at = CoopScript.ToGame(e.Position);
            switch (action)
            {
                case EntityAction.Scenario:
                    if (!changed) break;
                    PlayScenario(m.Ped, scenario, at, e.Heading);
                    break;
                case EntityAction.HandsUp:
                    if (changed) TASK.TASK_HANDS_UP(m.Ped, -1, 0, -1, false);
                    break;
                case EntityAction.Cower:
                    if (changed) TASK.TASK_COWER(m.Ped, -1, 0, null);
                    break;
                case EntityAction.Fighting:
                    {
                        // Brawling with a player in the owner's game: brawl with the same player here. Its
                        // fists can't actually hurt anyone (Melee.cs zeroes what reaches us; puppets' traps
                        // skip copies): the damage comes from the owner's game, like with bullets.
                        if (changed && PED.IS_PED_HUMAN(m.Ped)) FistsOnly(m, e.Weapon);
                        if (m.BrawlLogMs == 0 || now - m.BrawlLogMs > 15000)
                        {
                            m.BrawlLogMs = now;
                            CoopScript.Log($"brawl: copy {e.Id} ({m.Model:X8}) holds {Peds.CurrentWeapon(m.Ped):X8} (its owner's NPC {e.Weapon:X8})");
                        }
                        int enemy = FightTarget(e, puppets);
                        var step = m.Brawl.Next(enemy, FightsPlayer(m.Ped, puppets), now);
                        if (step != BrawlStep.Keep)
                        {
                            // Ended for real: the next order alone didn't take it off the player it had picked.
                            if (step == BrawlStep.End) TASK.CLEAR_PED_TASKS(m.Ped, false, false);
                            else TASK.CLEAR_PED_TASKS_IMMEDIATELY(m.Ped, false, true);
                            m.LastTaskMs = 0;
                            CoopScript.Log(step == BrawlStep.End ? $"brawl: copy {e.Id} leaves its fight ({(enemy == 0 ? "its opponent is down or not here" : "the owner names another player")})"
                                                                 : $"brawl: copy {e.Id} went for another player than the owner says: stopped");
                        }
                        if (enemy == 0) return false;   // nobody here to fight: follow instead
                        if (Peds.Position(m.Ped).DistanceTo(Peds.Position(enemy)) > 25f) return false;   // too far: follow first
                        if (now - m.LastTaskMs < 800) break;
                        m.LastTaskMs = now;
                        m.Standing = false;
                        TASK.TASK_COMBAT_PED(m.Ped, enemy, 0, 16);
                        break;
                    }
                case EntityAction.Lassoed:
                    {
                        // On a player's rope in the owner's game: that player's stand-in (or we) ropes the
                        // copy here, so the rope, the struggle and the dragging are the game's own. An NPC
                        // holds it (255): no rope here, just the ragdoll of being dragged, as before.
                        int holder = LassoHolder(e, puppets);
                        if (holder == PLAYER.PLAYER_PED_ID()) break;   // ours: our own rope is on it already
                        if (holder == 0) goto default;   // an NPC holds it, or the holder isn't here: just the ragdoll of being dragged
                        if (!PED.IS_PED_LASSOED(m.Ped) && now >= m.NextLassoTask
                            && Peds.Position(m.Ped).DistanceTo(Peds.Position(holder)) <= Restraints.RopeReach)
                        {
                            m.NextLassoTask = now + 1400;
                            if (puppets.TryGetValue(e.Lassoer, out var ropeActor))
                            {
                                m.RopeActor = ropeActor;
                                ropeActor.BeginLasso(m.Ped, now);
                            }
                        }
                        if (now - m.LastTaskMs < 800) break;
                        m.LastTaskMs = now;
                        if (Peds.Position(m.Ped).DistanceTo(at) > 2f)
                            ENTITY._SET_ENTITY_COORDS_AND_HEADING(m.Ped, at, e.Heading, false, false, false);
                        break;
                    }
                default:   // knocked over: limp, where the owner's lies
                    if (now - m.LastTaskMs < 800) break;
                    m.LastTaskMs = now;
                    if (Peds.Position(m.Ped).DistanceTo(at) > 2f)
                        ENTITY._SET_ENTITY_COORDS_AND_HEADING(m.Ped, at, e.Heading, false, false, false);
                    PED.SET_PED_TO_RAGDOLL(m.Ped, 1500, 1500, 0, false, false, null);
                    break;
            }
            return true;
        }

        // Greetings and taunts we give a copy (v15, [Gameplay] Talk): the owner is told, so the real NPC answers there.
        // Told from the key press on the person we're focused on, the way the game's own event_area_* and av_* scripts
        // read it (1491.50); the copy's own answer (looked for every 250 ms) catches what has no such press. Before, its
        // answer was the only sign, and only within 5 m: a copy that gave none, or stood farther off, was never reported.
        long _talkScanMs, _talkLogMs;
        int _talkFocus;
        void TalkScan(long now)
        {
            if (!Sync.Talk || Bubbles) return;
            TalkFocus(now);
            if (now - _talkScanMs < 250) return;
            _talkScanMs = now;
            int me = PLAYER.PLAYER_ID();
            var mePos = Game.Player.Character.Position;
            foreach (var kv in _mirrors)
            {
                var m = kv.Value;
                if (!CanTalkTo(m) || Peds.Position(m.Ped).DistanceTo(mePos) > TalkTurn.Reach) continue;
                bool taunted = PED.GET_IS_PED_RESPONDING_TO_NEGATIVE_INTERACTION(m.Ped, me);
                ActionKind? kind = taunted ? ActionKind.Antagonize
                                 : PED.GET_IS_PED_RESPONDING_TO_POSITIVE_INTERACTION(m.Ped, me) ? Friendly(m.Ped) : (ActionKind?)null;
                if (m.Talk.Answering(kind, now)) TellTalk(kv.Key, m, kind.Value, "it answered");
            }
        }

        // Every tick: a key press lasts one frame.
        unsafe void TalkFocus(long now)
        {
            int target = 0;
            if (!PLAYER.GET_PLAYER_INTERACTION_TARGET_ENTITY(PLAYER.PLAYER_ID(), &target, false, false)) target = 0;
            bool fresh = target != _talkFocus;
            _talkFocus = target;
            if (target == 0) return;
            bool taunt = PAD.IS_CONTROL_JUST_PRESSED(0, (uint)eInputType.InteractLockonNeg);
            bool greet = !taunt && PAD.IS_CONTROL_JUST_PRESSED(0, (uint)eInputType.InteractLockonPos);
            if (!fresh && !taunt && !greet) return;
            foreach (var kv in _mirrors)
            {
                var m = kv.Value;
                if (m.Ped != target) continue;
                if (!CanTalkTo(m) || m.Group != 0) return;
                if (fresh && now - _talkLogMs > 30000) { _talkLogMs = now; LogTalkState(kv.Key, m); }
                if ((taunt || greet) && Peds.Position(m.Ped).DistanceTo(Game.Player.Character.Position) <= TalkTurn.Reach && m.Talk.Pressed(now))
                    TellTalk(kv.Key, m, taunt ? ActionKind.Antagonize : Friendly(m.Ped), "key press");
                return;
            }
        }

        static bool CanTalkTo(Mirror m) =>
            Peds.Exists(m.Ped) && !Cutscenes.Scripted.Contains(m.Ped) && !ENTITY.IS_ENTITY_DEAD(m.Ped) && PED.IS_PED_HUMAN(m.Ped);

        // A kind word to someone scared calms them.
        static ActionKind Friendly(int ped) => PED._IS_PED_COWERING(ped) || PED.IS_PED_FLEEING(ped) ? ActionKind.Defuse : ActionKind.Greet;

        void TellTalk(ushort id, Mirror m, ActionKind kind, string how)
        {
            _link?.SendAction(_ownerId, kind, id);
            // Facing us is the visible answer while the owner's word travels.
            if (m.Action == EntityAction.None) TASK.TASK_TURN_PED_TO_FACE_ENTITY(m.Ped, PLAYER.PLAYER_PED_ID(), 2500, 0f, 0f, 0f);
            CoopScript.Log($"talk: a {kind.ToString().ToLowerInvariant()} for copy {id} ({m.Model:X8}, {how}): told the owner");
        }

        // What the game says about greeting the copy we focus on, for players' logs: a prompt a script of ours blocked
        // for the whole game, or a flag on this copy. Prompt types 3 greet, 4 antagonize; modes 0 block, 1 hide, 2 grey.
        static void LogTalkState(ushort id, Mirror m)
        {
            int me = PLAYER.PLAYER_ID();
            string Off(int type) => string.Concat(new[] { 0, 1, 2 }.Select(mode => PLAYER._GET_PLAYER_UI_PROMPT_IS_DISABLED(me, type, mode) ? "1" : "0"));
            string flags = string.Join(" ", new[] { 130, 178, 297, 301, 315, 331 }.Select(f => $"{f}={(PED.GET_PED_CONFIG_FLAG(m.Ped, f, true) ? 1 : 0)}"));
            CoopScript.Log($"talk: focused on copy {id} ({m.Model:X8}): prompts off greet {Off(3)} antagonize {Off(4)}, flags {flags}");
        }

        // Copies are blocked from non-temporary events (they do what the owner's NPC does, nothing of their own), and
        // that blocked the player's interactions with them too: guests couldn't focus, greet or antagonize anyone, in a
        // mission or out (3 Dec reports; not one TalkScan line in 21 guests' logs of 2-3 Dec). The game's own scripts make
        // a blocked ped interactable like this (the beat_* scripts' helper, 1491.50): interaction events let through, the
        // interaction lock-on (focus) forced, talking allowed. Hostile copies keep the weapon lock-on: off for them.
        static void Talkable(int ped, bool on)
        {
            PED.SET_PED_CONFIG_FLAG(ped, 178, on);    // PCF_AllowNonTempExceptionEvents
            PED.SET_PED_CONFIG_FLAG(ped, 297, on);    // PCF_ForceInteractionLockonOnTargetPed
            PED.SET_PED_CONFIG_FLAG(ped, 301, false); // PCF_DisableInteractionLockonOnTargetPed
            PED.SET_PED_CONFIG_FLAG(ped, 130, !on);   // PCF_DisableTalkTo
            if (!on) return;
            // The same helper clears these two; scripts set them with 130 to put their own prompts in greet's place.
            PED.SET_PED_CONFIG_FLAG(ped, 315, false);
            PED.SET_PED_CONFIG_FLAG(ped, 331, false);
        }

        // Our own shop clerk: one of a shop script's people (ShopClerks.Scripts), or the town's persistent character a
        // running shop script sells through. shop_general and most others never create their clerk: they take the
        // town's persistent character (PERSCHAR::_GET_PERSCHAR_PED_INDEX in the 1491.50 scripts). Every town has many
        // of those (bartenders, the sheriff, townsfolk), so a persistent character counts only while a shop script runs
        // and only right by us (the 3 Dec test kept 19 different models town-wide without these limits).
        static unsafe bool IsShopClerk(int h, bool shopRunning, Vector3 mePos)
        {
            ulong* arg = stackalloc ulong[4];
            if (ShopScripts.Contains(ENTITY._GET_ENTITY_SCRIPT(h, arg))) return true;
            if (!shopRunning || Peds.Position(h).DistanceTo(mePos) > ShopClerks.PersistentReach) return false;
            int pc = PERSCHAR._GET_PERSCHAR_INDEX_FROM_PED_INDEX(h);
            return pc != 0 && PERSCHAR._IS_PERSISTENT_CHARACTER_VALID(pc) && PERSCHAR._GET_PERSCHAR_PED_INDEX(pc) == h;
        }

        static HashSet<uint> ShopScripts
        {
            get
            {
                if (_shopScripts == null)
                {
                    _shopScripts = new HashSet<uint>();
                    foreach (var n in ShopClerks.Scripts) _shopScripts.Add(MISC.GET_HASH_KEY(n));
                }
                return _shopScripts;
            }
        }

        static bool AnyShopRunning()
        {
            foreach (uint s in ShopScripts)
                if (SCRIPTS.GET_NUMBER_OF_THREADS_RUNNING_THE_SCRIPT_WITH_THIS_HASH(s) > 0) return true;
            return false;
        }

        // Kept at the counter, seen and solid: never hidden (that left the guest a shop with nobody to buy from).
        void KeepClerk(int h)
        {
            if (_hidden.Remove(h) || !ENTITY.IS_ENTITY_VISIBLE(h)) Unhide(h);
            if (_clerks.Add(h))
                CoopScript.Log($"shop: our own clerk {ENTITY.GET_ENTITY_MODEL(h):X8} kept at the counter (our shop sells only through it); the host's copy of it isn't shown");
        }

        // Which of our clerks stands for this NPC of the owner's (0: none, it gets a copy as usual).
        int ClerkFor(EntityState e)
        {
            if (e.Dead || (e.Flags & (EntityFlags.Animal | EntityFlags.PlayerHorse | EntityFlags.Protected)) != 0) return 0;
            if (_clerkFor.TryGetValue(e.Id, out int had))
            {
                if (_clerks.Contains(had) && Peds.Exists(had)) return had;
                _clerkFor.Remove(e.Id);
            }
            var cands = new List<ClerkCandidate>();
            foreach (int h in _clerks)
                if (Peds.Exists(h) && !ENTITY.IS_ENTITY_DEAD(h))
                    cands.Add(new ClerkCandidate { Handle = h, Model = ENTITY.GET_ENTITY_MODEL(h), Position = CoopScript.ToNet(Peds.Position(h)) });
            int clerk = ShopClerks.StandFor(cands, e.Model, e.Position, new HashSet<int>(_clerkFor.Values));
            if (clerk == 0) return 0;
            _clerkFor[e.Id] = clerk;
            CoopScript.Log($"shop: the host's {e.Model:X8} ({e.Id}) is our clerk {ENTITY.GET_ENTITY_MODEL(clerk):X8} here: no copy on top of it");
            return clerk;
        }

        // A brawl stays a brawl here: the copy holds only the melee weapon (or bare fists) the owner's NPC fights with,
        // and the combat task can't pick a gun (a scripted saloon fight turned into a gunfight on a guest's screen).
        static uint _unarmed;
        static uint BrawlWeapon(uint weapon)
        {
            if (_unarmed == 0) _unarmed = MISC.GET_HASH_KEY("WEAPON_UNARMED");
            bool melee = weapon != 0 && weapon != _unarmed && WEAPON.IS_WEAPON_VALID(weapon)
                         && (WEAPON.IS_WEAPON_MELEE_WEAPON(weapon) || WEAPON._IS_WEAPON_KNIFE(weapon));
            return melee ? weapon : _unarmed;
        }

        static void FistsOnly(Mirror m, uint weapon)
        {
            uint held = BrawlWeapon(weapon);
            WEAPON.REMOVE_ALL_PED_WEAPONS(m.Ped, true, true);
            if (held != _unarmed) WEAPON.GIVE_WEAPON_TO_PED(m.Ped, held, 1, true, false, 0, false, 0.5f, 1f, 0, true, 0f, false);
            WEAPON.SET_CURRENT_PED_WEAPON(m.Ped, held, true, 0, false, false);
            m.Weapon = held;
            PED.SET_PED_COMBAT_ATTRIBUTES(m.Ped, 5, true);    // CA_CAN_FIGHT_ARMED_PEDS_WHEN_NOT_ARMED: fists against a gun too
            PED.SET_PED_COMBAT_ATTRIBUTES(m.Ped, 46, true);   // CA_ALWAYS_FIGHT: no running from a player who draws
        }

        // Who a brawling copy goes for: us, or the stand-in of the player it fights.
        int FightTarget(EntityState e, IDictionary<byte, Puppet> puppets)
        {
            if (e.Aim == _myId)
            {
                if (DownState.MeDown) return 0;   // nobody kicks a man who's down: the copy stands by instead (the owner's hits still land)
                var me = Game.Player.Character; return me != null && me.Exists() ? me.Handle : 0;
            }
            return e.Aim != 0 && puppets.TryGetValue(e.Aim, out var p) && p.Exists ? p.Handle : 0;
        }

        // The player (us or a stand-in) a copy really fights in our game, whatever it was told; 0: none. Not while it's
        // knocked over: stopping it then would stand it up.
        static int FightsPlayer(int ped, IDictionary<byte, Puppet> puppets)
        {
            if (PED.IS_PED_RAGDOLL(ped)) return 0;
            int target = PED.GET_CURRENT_TARGET_FOR_PED(ped);
            if (!Peds.Exists(target) || !PED.IS_PED_IN_COMBAT(ped, target)) return 0;
            if (target == PLAYER.PLAYER_PED_ID()) return target;
            foreach (var p in puppets.Values) if (p.Exists && p.Handle == target) return target;
            return 0;
        }

        // Who holds the rope here: the stand-in of the player who holds it in the owner's
        // game (0: an NPC holds it, or that player isn't here).
        int LassoHolder(EntityState e, IDictionary<byte, Puppet> puppets)
        {
            if (e.Lassoer == _myId) return PLAYER.PLAYER_PED_ID();
            return e.Lassoer != 0 && e.Lassoer != 255 && puppets.TryGetValue(e.Lassoer, out var p) && p.Exists ? p.Handle : 0;
        }

        Vector3 TargetOf(EntityState e, IDictionary<byte, Puppet> puppets)
        {
            if (e.Aim == _myId) return Game.Player.Character.Position;
            if (e.Aim != 0 && puppets.TryGetValue(e.Aim, out var p) && p.Exists) return p.Position;
            // Firing at something we don't copy (another NPC): straight ahead.
            double r = e.Heading * Math.PI / 180.0;
            return CoopScript.ToGame(e.Position) + new Vector3((float)-Math.Sin(r) * 20f, (float)Math.Cos(r) * 20f, 1f);
        }

        static unsafe void EnsureGroups()
        {
            if (_neutralGroup != 0) return;
            uint n = 0, h = 0;
            PED.ADD_RELATIONSHIP_GROUP("COOP_COPIES", &n);
            PED.ADD_RELATIONSHIP_GROUP("COOP_HOSTILE", &h);
            uint player = MISC.GET_HASH_KEY("PLAYER");
            // 3 = neutral, 5 = hate; set both ways.
            PED.SET_RELATIONSHIP_BETWEEN_GROUPS(3, n, player);
            PED.SET_RELATIONSHIP_BETWEEN_GROUPS(3, player, n);
            PED.SET_RELATIONSHIP_BETWEEN_GROUPS(5, h, player);
            PED.SET_RELATIONSHIP_BETWEEN_GROUPS(5, player, h);
            _neutralGroup = n;
            _hostileGroup = h;
            CoopScript.Log($"relationship groups: copies {n:X8}, hostile {h:X8}");
        }

        // A ped in one of our copy groups is a copy, whoever lost track of it (a delete
        // that didn't take while it was mounted or carried, an earlier owner change, an
        // earlier script instance): never a real NPC of this game.
        internal static bool IsCopyGroup(int ped)
        {
            if (_neutralGroup == 0) EnsureGroups();   // an owner that was never a follower (a reloaded script, say) sweeps the last instance's copies too
            uint g = PED.GET_PED_RELATIONSHIP_GROUP_HASH(ped);
            return g == _neutralGroup || g == _hostileGroup;
        }

        internal static void SuppressAmbient()
        {
            PED._SET_AMBIENT_PED_DENSITY_MULTIPLIER_THIS_FRAME(0f);
            PED.SET_SCENARIO_PED_DENSITY_MULTIPLIER_THIS_FRAME(0f);
            PED._SET_AMBIENT_ANIMAL_DENSITY_MULTIPLIER_THIS_FRAME(0f);
            VEHICLE.SET_VEHICLE_DENSITY_MULTIPLIER_THIS_FRAME(0f);
            VEHICLE.SET_RANDOM_VEHICLE_DENSITY_MULTIPLIER_THIS_FRAME(0f);
            VEHICLE.SET_PARKED_VEHICLE_DENSITY_MULTIPLIER_THIS_FRAME(0f);
        }

        // People our own game spawned before suppression kicked in. Card tables' players and our own peds are
        // kept. People our own scripts made (mission entities: the camp's gang, a side quest's stranger) are hidden
        // rather than deleted, since their scripts expect them, and come back when we stop showing the owner's world
        // (Clear): the owner's game sends its own copies of them, so keeping ours doubled everyone (bug #4: "when he
        // joins at the camp he sees double NPCs"). [Gameplay] OwnMissionsAsGuest=Yes keeps them as before.
        void ClearLocalPeds(IEnumerable<Puppet> puppets, List<EntityState> states)
        {
            var me = Game.Player.Character;
            var keep = new HashSet<int>(_mirrors.Values.Select(m => m.Ped)) { me.Handle };
            _clerks.RemoveWhere(c => !Peds.Exists(c) || Peds.Position(c).DistanceTo(me.Position) > HiddenPeople.ReleaseRadius);
            keep.UnionWith(_clerks);
            keep.UnionWith(Cutscenes.Scripted);
            foreach (var p in puppets) { keep.Add(p.Handle); keep.Add(p.HorseHandle); }
            if (me.IsOnMount && me.CurrentMount != null) keep.Add(me.CurrentMount.Handle);
            var horse = Game.Player.ActiveHorse;
            if (horse != null) keep.Add(horse.Handle);
            // Our horse by every name the game has for it (the saddle horse alone missed some players' horses: 29 Oct,
            // guests who couldn't call or ride theirs), and any horse we stand at (getting on it).
            keep.Add(PLAYER._GET_ACTIVE_HORSE_FOR_PLAYER(PLAYER.PLAYER_ID()));
            keep.Add(PED._GET_LAST_MOUNT(me.Handle));

            bool inCutscene = Cutscenes.Active;
            var mePos = me.Position;
            if (!inCutscene) LetGoFarHidden(mePos);
            int orphans = 0, hid = 0, removedHostile = 0;
            bool shopRunning = !inCutscene && AnyShopRunning();
            foreach (int h in EntityScan.Peds(new[] { mePos }, ClearRadius))
            {
                if (keep.Contains(h) || !Peds.Exists(h) || PED.IS_PED_A_PLAYER(h) || Cutscenes.IsSceneEntity(h)) continue;
                // Keep previously-hidden camp/script peds hidden, but never hide or delete scene-spawned actors during a cutscene.
                if (inCutscene) { if (_hidden.Contains(h)) Hide(h); continue; }
                if (IsCopyGroup(h)) orphans++;   // a copy we lost track of: a mission entity, but ours to delete
                else
                {
                    uint model = ENTITY.GET_ENTITY_MODEL(h);
                    if (PED._IS_THIS_MODEL_A_HORSE(model))
                    {
                        if (Peds.Position(h).DistanceTo(mePos) < 3f) continue;   // we may be getting on it
                        // A wagon's team: a copied wagon's horses came with it (not copies of their own), and hiding them
                        // left a horseless wagon driving along (the author in a tester's game 30 Oct). Our own wagons go with
                        // their horses below.
                        if (PED._GET_VEHICLE_DRAFT_HORSE_IS_ATTACHED_TO(h) != 0) continue;
                        // Hidden, never removed: a removed camp horse was put straight back by the camp script, once a
                        // second (guests in the host's story stand in the same camp, 29 Oct); hidden ones come back
                        // when our game runs the area again. Logged once per breed.
                        if (Hide(h) && _horseLogged.Add((int)model)) CoopScript.Log($"guest clear: horses of breed {model:X8} hidden while showing the owner's world (ours kept: saddle {horse?.Handle ?? 0}, active {PLAYER._GET_ACTIVE_HORSE_FOR_PLAYER(PLAYER.PLAYER_ID())}, last {PED._GET_LAST_MOUNT(me.Handle)})");
                        continue;
                    }
                    if (TableGames.CardPlayer(h)) continue;
                    if (PED._GET_VEHICLE_DRAFT_HORSE_IS_ATTACHED_TO(h) != 0) continue;   // goes with its wagon below
                    if (Peds.Position(h).DistanceTo(mePos) > ClearRadius) continue;
                    if (ENTITY.IS_ENTITY_A_MISSION_ENTITY(h))
                    {
                        if (Sync.OwnMissionsAsGuest || Peds.Ours.Contains(h)) continue;   // never the mod's own peds (wagon drivers, carried bodies, partners' horses)
                        if (IsShopClerk(h, shopRunning, mePos)) { KeepClerk(h); continue; }
                        // Removed, not hidden: one of ours that fights us or dislikes/hates us (hidden people still shoot and
                        // grab: a hideout's Del Lobos pinned a guest, robbers and ambushers (dislike, 4) the author, invisible,
                        // 31 Oct). The rest stay hidden: removing a horse race's 12 riders made its script put them straight back
                        // every 2 s, fresh and visible, and one of the horses killed the author. The host's copies never get here
                        // (IsCopyGroup above).
                        LogOwner(h);
                        int rel = PED.GET_RELATIONSHIP_BETWEEN_PEDS(h, me.Handle);
                        if (rel == 4 || rel == 5 || PED.IS_PED_IN_COMBAT(h, me.Handle))
                        {
                            _hidden.Remove(h);
                            ENTITY.SET_ENTITY_AS_MISSION_ENTITY(h, true, true);   // ours to delete (it's the hideout script's)
                            Peds.Delete(h);
                            removedHostile++;
                        }
                        else if (Hide(h)) hid++;
                        continue;
                    }
                    if (IsShopClerk(h, shopRunning, mePos)) { KeepClerk(h); continue; }   // a town's persistent clerk: never deleted
                    // The owner's snapshot has this very person here (same model, right spot, no copy yet):
                    // kept for Update to bind as the mirror (v14: the old delete + spawn was the visible pop).
                    if (WantedForAdoption(h, states)) continue;
                }
                ENTITY.SET_ENTITY_AS_MISSION_ENTITY(h, true, true);   // ambient peds can only be deleted as mission entities
                Peds.Delete(h);
            }
            if (orphans > 0) CoopScript.Log($"swept {orphans} orphan copies");
            if (removedHostile > 0) CoopScript.Log($"guest clear: removed {removedHostile} of our own script-made people who fight, dislike or hate us");
            if (hid > 0) CoopScript.Log($"hid {hid} of our own script-made people (camp, side quests) while showing the owner's world ({_hidden.Count} hidden)" +
                                        (_reshown > 0 ? $", {_reshown} of them again (their script had shown them)" : ""));
            _reshown = 0;

            if (inCutscene) return;
            var keepVehicles = new HashSet<int>(_vehicles.Values.Select(v => v.Veh)) { Peds.VehicleOf(me.Handle) };
            keepVehicles.UnionWith(Cutscenes.Scripted);
            foreach (int h in EntityScan.Vehicles(new[] { mePos }, ClearRadius))
            {
                if (keepVehicles.Contains(h) || !Peds.Exists(h) || ENTITY.IS_ENTITY_A_MISSION_ENTITY(h) || Cutscenes.IsSceneEntity(h)) continue;
                if (Peds.Position(h).DistanceTo(mePos) > ClearRadius) continue;
                ENTITY.SET_ENTITY_AS_MISSION_ENTITY(h, true, true);
                Peds.Delete(h);
            }
        }

        // An ambient person the owner's latest snapshot has right here (same model, no copy yet): kept so
        // Update can bind it as the mirror instead of this clear deleting it and a copy spawning on top.
        bool WantedForAdoption(int h, List<EntityState> states)
        {
            if (states.Count == 0 || ENTITY.IS_ENTITY_DEAD(h)) return false;
            uint model = ENTITY.GET_ENTITY_MODEL(h);
            var at = Peds.Position(h);
            foreach (var s in states)
                if (!s.Dead && s.Model == model && !_mirrors.ContainsKey(s.Id)
                    && (s.Flags & (EntityFlags.Protected | EntityFlags.PlayerHorse)) == 0
                    && at.DistanceTo(CoopScript.ToGame(s.Position)) <= Adoption.MaxDistance)
                    return true;
            return false;
        }

        // A matching ambient ped of ours right where the owner's NPC is, bound as the mirror (v14: the old
        // delete + spawn popped in towns). Guests only: in bubbles our own people are the real world here.
        int Adopt(EntityState e)
        {
            if (Bubbles || e.Dead || (e.Flags & (EntityFlags.Protected | EntityFlags.PlayerHorse)) != 0) return 0;
            var at = CoopScript.ToGame(e.Position);
            var me = Game.Player.Character;
            var cands = new List<AdoptCandidate>();
            foreach (int h in EntityScan.Peds(new[] { at }, Adoption.MaxDistance))
            {
                if (!Peds.Exists(h) || PED.IS_PED_A_PLAYER(h) || ENTITY.IS_ENTITY_DEAD(h)) continue;
                if (Peds.Ours.Contains(h) || IsCopyGroup(h) || _hidden.Contains(h)) continue;
                if (ENTITY.IS_ENTITY_A_MISSION_ENTITY(h)) continue;   // a game script's ped: its script expects it
                if (TableGames.CardPlayer(h) || PED._GET_VEHICLE_DRAFT_HORSE_IS_ATTACHED_TO(h) != 0) continue;
                uint model = ENTITY.GET_ENTITY_MODEL(h);
                if (model != e.Model) continue;
                if (PED._IS_THIS_MODEL_A_HORSE(model)
                    && (Peds.Position(h).DistanceTo(me.Position) < 3f   // we may be getting on it
                        || h == PLAYER._GET_ACTIVE_HORSE_FOR_PLAYER(PLAYER.PLAYER_ID())
                        || h == PED._GET_LAST_MOUNT(me.Handle))) continue;
                cands.Add(new AdoptCandidate { Handle = h, Model = model, Position = CoopScript.ToNet(Peds.Position(h)) });
            }
            int ped = Adoption.Pick(cands, e.Model, e.Position);
            if (ped == 0) return 0;
            ENTITY.SET_ENTITY_AS_MISSION_ENTITY(ped, true, true);   // ours to steer and remove now
            // Obedient like a spawned copy (Peds.Spawn): without this an adopted townsman kept his own mind, and in the
            // hostile group (which hates us) he fought us on his own, with his own gun and real bullets (3 Dec report).
            PED.SET_BLOCKING_OF_NON_TEMPORARY_EVENTS(ped, true);
            PED.SET_PED_KEEP_TASK(ped, true);
            TASK.CLEAR_PED_TASKS(ped, false, false);
            Peds.Ours.Add(ped);   // never hidden or cleared as a stray while it's a mirror
            CoopScript.Log($"adopted our own {e.Model:X8} as the copy of {e.Id}: no delete + spawn");
            return ped;
        }

        // Migration, owner side: this stream id of the follower's world is our own real ped
        // (they simulate it now): Update binds it instead of spawning a copy.
        public void Bind(ushort id, int handle, int oldMaxHealth)
        {
            _bound[id] = (handle, oldMaxHealth);
            CoopScript.Log($"migration: our {handle} answers to {id} in the holder's stream");
        }

        // The holder let go: our real ped is ours again. Its stream entry can still come for a
        // round or two (their snapshot was already on the wire): ignored until it stops (_released).
        public void Unbind(ushort id)
        {
            if (!_bound.TryGetValue(id, out var b)) return;
            _bound.Remove(id);
            _released.Add(id);
            if (_mirrors.TryGetValue(id, out var m) && m.Bound)
            {
                Blips.Remove(ref m.Blip);
                _mirrors.Remove(id);
                if (Peds.Exists(m.Ped)) HandBack(id, m.Ped, m.OldMaxHealth);
            }
        }

        // Migration, follower side: the owner granted us this copy's real one: the copy IS the real
        // one for us from now on — trap and copy group off, our OwnWorld streams it as ours.
        // Returns the ped for the caller's Taken answer (0: no live copy of it, the grant lapses).
        public int OnGrant(ushort id, long now)
        {
            if (!_mirrors.TryGetValue(id, out var m) || m.Bound || !Peds.Exists(m.Ped) || ENTITY.IS_ENTITY_DEAD(m.Ped)) return 0;
            int ped = m.Ped;
            _mirrors.Remove(id);
            Blips.Remove(ref m.Blip);
            PED.SET_PED_RELATIONSHIP_GROUP_HASH(ped, PED.GET_PED_RELATIONSHIP_GROUP_DEFAULT_HASH(ped));   // our OwnWorld deletes copy-grouped strays
            ENTITY.SET_ENTITY_INVINCIBLE(ped, false);
            ENTITY.SET_ENTITY_CAN_BE_DAMAGED(ped, true);
            PED.SET_PED_MAX_HEALTH(ped, 300);   // the trap's pool comes off; the stream's health fraction carries over
            ENTITY.SET_ENTITY_HEALTH(ped, Math.Max(1, 300 * LastHealthPct(id) / 100), 0);
            _sim[id] = ped;
            CoopScript.Log($"migration: {id} ({m.Model:X8}) granted to us: our game simulates it now");
            return ped;
        }

        // Migrations we hold: the brawl is over when it died or we walked off. Alive, it just becomes
        // ambient here again — the owner's resumed stream adopts it as its copy (Adopt), no pop.
        void SimTick(long now)
        {
            if (_sim.Count == 0) return;
            var me = Game.Player.Character.Position;
            foreach (var kv in _sim.ToList())
            {
                bool dead = !Peds.Exists(kv.Value) || ENTITY.IS_ENTITY_DEAD(kv.Value);
                bool far = !dead && Peds.Position(kv.Value).DistanceTo(me) > 25f;
                if (!dead && !far) continue;
                _sim.Remove(kv.Key);
                _link?.SendAction(_ownerId, ActionKind.Return, kv.Key);
                CoopScript.Log($"migration: {kv.Key} handed back to the owner ({(dead ? "it died" : "we walked off")})");
            }
        }

        // A migrated real ped the follower's stream dropped: ours again, as it was (health by the
        // stream's last word). Dead in their game: dead here too.
        void HandBack(ushort id, int ped, int oldMaxHealth)
        {
            TASK.CLEAR_PED_TASKS(ped, false, false);
            PED.SET_PED_RELATIONSHIP_GROUP_HASH(ped, PED.GET_PED_RELATIONSHIP_GROUP_DEFAULT_HASH(ped));
            ENTITY.SET_ENTITY_AS_MISSION_ENTITY(ped, false, true);
            if (ENTITY.IS_ENTITY_DEAD(ped)) { CoopScript.Log($"migration: {id} died out on loan"); return; }
            PED.SET_PED_MAX_HEALTH(ped, Math.Max(1, oldMaxHealth));
            ENTITY.SET_ENTITY_HEALTH(ped, Math.Max(1, oldMaxHealth * LastHealthPct(id) / 100), 0);
            ENTITY.SET_ENTITY_INVINCIBLE(ped, false);
            ENTITY.SET_ENTITY_CAN_BE_DAMAGED(ped, true);
            CoopScript.Log($"migration: {id} is ours again");
        }

        int LastHealthPct(ushort id)
        {
            foreach (var s in _lastStates) if (s.Id == id) return Math.Max(1, (int)s.HealthPct);
            return 100;
        }

        void Remove(ushort id)
        {
            if (_mirrors.TryGetValue(id, out var m))
            {
                m.RopeActor?.EndLasso(m.Ped);
                Blips.Remove(ref m.Blip);
                if (m.Bound)   // our own real ped out on loan: handed back, never deleted
                {
                    _bound.Remove(id);
                    _released.Add(id);
                    if (Peds.Exists(m.Ped)) HandBack(id, m.Ped, m.OldMaxHealth);
                }
                else if (!PosseBountyCarry.Retain(_ownerId, id, m.Ped)) Peds.Delete(m.Ped);
            }
            _mirrors.Remove(id);
        }

        // The owner's NPCs' full looks, by snapshot id (kept while the owner stays).
        readonly Dictionary<ushort, Appearance> _looks = new Dictionary<ushort, Appearance>();

        public void OnLook(ushort id, Appearance a)
        {
            if (_looks.Count > 400) _looks.Clear();
            _looks[id] = a;
        }


        static Dictionary<uint, string> _scriptNames;
        static readonly HashSet<uint> _ownersLogged = new HashSet<uint>();

        static unsafe void LogOwner(int h)
        {
            if (_scriptNames == null)
            {
                _scriptNames = new Dictionary<uint, string>();
                foreach (var n in MissionMap.Scripts()) _scriptNames[MISC.GET_HASH_KEY(n)] = n;
            }
            ulong* arg = stackalloc ulong[4];
            uint owner = ENTITY._GET_ENTITY_SCRIPT(h, arg);
            // Which scripts own the people we hide or remove, once each: the evidence for this rule (31 Oct).
            if (_ownersLogged.Add(owner))
                CoopScript.Log($"guest clear: people of script {owner:X8} ({(_scriptNames.TryGetValue(owner, out var name) ? name : "not in the mission map")}), " +
                               $"model {ENTITY.GET_ENTITY_MODEL(h):X8}, relationship to us {PED.GET_RELATIONSHIP_BETWEEN_PEDS(h, Game.Player.Character.Handle)}, " +
                               $"in combat with us {PED.IS_PED_IN_COMBAT(h, Game.Player.Character.Handle)}");
        }

        // One of our own script-made people out of sight: invisible, no collision, still. True if newly hidden.
        int _reshown;   // hidden people their scripts showed again, hidden again this sweep (logged with it)

        bool Hide(int h)
        {
            // Hidden before, but its script showed it again (a camp's people start their next chore visible and moving:
            // the author in a host's camp 30 Oct, "camp members, each doing their own stuff", twice over): hidden again.
            if (!_hidden.Add(h))
            {
                if (!ENTITY.IS_ENTITY_VISIBLE(h)) return false;
                _reshown++;
            }
            ENTITY.SET_ENTITY_VISIBLE(h, false);
            ENTITY.SET_ENTITY_COLLISION(h, false, false);
            ENTITY.FREEZE_ENTITY_POSITION(h, true);
            return true;
        }

        // Hidden people we've left far behind are let go (HiddenPeople), and handles of ones already gone forgotten: else
        // they piled up for the whole session, frozen out of the game's reach.
        int _letGo, _forgotten;
        long _letGoLogMs;

        void LetGoFarHidden(Vector3 mePos)
        {
            if (_hidden.Count == 0) return;
            foreach (int h in _hidden.ToList())
            {
                bool exists = Peds.Exists(h);
                var fate = HiddenPeople.Decide(exists, exists ? Peds.Position(h).DistanceTo(mePos) : 0f);
                if (fate == HiddenPeople.Fate.Keep) continue;
                _hidden.Remove(h);
                if (fate == HiddenPeople.Fate.Forget) { _forgotten++; continue; }
                Unhide(h);
                _letGo++;
            }
            long now = Environment.TickCount;
            if ((_letGo > 0 || _forgotten > 0) && unchecked(now - _letGoLogMs) > 30000)
            {
                _letGoLogMs = now;
                CoopScript.Log($"hidden people: let go {_letGo} far behind us, forgot {_forgotten} already gone ({_hidden.Count} still hidden)");
                _letGo = _forgotten = 0;
            }
        }

        static void Unhide(int h)
        {
            ENTITY.FREEZE_ENTITY_POSITION(h, false);
            ENTITY.SET_ENTITY_COLLISION(h, true, true);
            ENTITY.SET_ENTITY_VISIBLE(h, true);
        }

        int LiveHidden => _hidden.Count(Peds.Exists);

        void ShowHidden()
        {
            if (_hidden.Count == 0) return;
            int back = 0;
            foreach (int h in _hidden)
            {
                if (!Peds.Exists(h)) continue;
                Unhide(h);
                back++;
            }
            CoopScript.Log($"our own script-made people back: {back} of {_hidden.Count} (the rest are gone)");
            _hidden.Clear();
        }

        // A copy horse we got on: no longer a copy (no group, no trap, no blip, not steered), and that id isn't copied again.
        void Take(ushort id, Mirror m)
        {
            _mirrors.Remove(id);
            _taken.Add(id);
            Blips.Remove(ref m.Blip);
            PED.SET_PED_RELATIONSHIP_GROUP_HASH(m.Ped, PED.GET_PED_RELATIONSHIP_GROUP_DEFAULT_HASH(m.Ped));
            ENTITY.SET_ENTITY_INVINCIBLE(m.Ped, false);
            ENTITY.SET_ENTITY_CAN_BE_DAMAGED(m.Ped, true);
            // shortcut: it keeps the copy's big health pool (Peds.TrapHealth), so it's hard to kill; set a real horse's health if players notice
            Peds.Ours.Add(m.Ped);   // never hidden or cleared as one of our own script-made people
            CoopScript.Log($"copy horse {id} ({m.Model:X8}) taken: we rode off on it, it's ours now");
        }

        public void RemoveSuppressed(ICollection<ushort> ids)
        {
            if (ids == null || ids.Count == 0) return;
            foreach (ushort id in ids)
            {
                if (_mirrors.TryGetValue(id, out var m) && !Cutscenes.Scripted.Contains(m.Ped)) Remove(id);
                if (_vehicles.TryGetValue(id, out var mv) && !Cutscenes.Scripted.Contains(mv.Veh)) RemoveVehicle(id);
            }
        }

        public void ClearStandInFor(ushort id)
        {
            if (_vehicles.TryGetValue(id, out var mv) && mv.StandIn != 0)
            {
                Peds.Delete(mv.StandIn);
                mv.StandIn = 0;
            }
        }

        public void Clear()
        {
            ShowHidden();
            _clerks.Clear();
            _clerkFor.Clear();
            _taken.Clear();
            _looks.Clear();
            foreach (var kv in _sim) _link?.SendAction(_ownerId, ActionKind.Return, kv.Key);   // else the owner streams it never again
            _sim.Clear();   // the peds themselves become plain ambient here; the owner's stream re-adopts them
            _released.Clear();
            _bound.Clear();   // bound peds are handed back by the Remove loop below (Bound, never deleted)
            foreach (var id in _mirrors.Keys.ToList()) Remove(id);
            foreach (var id in _vehicles.Keys.ToList()) RemoveVehicle(id);
            foreach (var id in _trains.Keys.ToList()) RemoveTrain(id);
            foreach (int old in _oldTrains) { int h = old; if (Peds.Exists(h)) DeleteTrain(ref h); }
            _oldTrains.Clear();
            _lastStates = new List<EntityState>();
            if (_trainsOff) { VEHICLE.SET_RANDOM_TRAINS(true); _trainsOff = false; }
            _buffer.Clear();
        }

        public int Count => _mirrors.Count;
        internal int AdvertisedCount => _lastStates.Count;
        public bool Empty => _mirrors.Count == 0 && _vehicles.Count == 0 && _trains.Count == 0 && _hidden.Count == 0;

        // After a tick gap (pause menu, alt-tab, loading): a model asked for just before
        // it hasn't really been loading all that time; give it its 15 s again.
        public void AfterGap() => _loadingSince.Clear();

        List<EntityState> _lastStates = new List<EntityState>();

        // An enemy near `p` that fights (shoots or targets a player) right now: the down state's "fight's not over".
        // A fist fight doesn't count: a brawler goes on swinging at whoever's down, so a downed guest never got up and
        // nobody came (3 Dec test: ragdolled again and again until a revive).
        public bool CombatNear(Vector3 p, float radius) => _lastStates.Any(e =>
            !e.Dead && (e.Flags & EntityFlags.Hostile) != 0 && ((e.Flags & EntityFlags.Shooting) != 0 || e.Aim != 0)
            && e.Action != EntityAction.Fighting
            && CoopScript.ToGame(e.Position).DistanceTo(p) < radius);
    }
}
