// Ride double ([Convenience] RideDouble): sit behind a partner on their horse. Next to their horse
// (3 m, them in the saddle) the game's mount key (F) or [Keys] RideDouble puts us in the seat behind
// the rider. In our game their horse is their stand-in's (Puppet), so we send RidingWith = them
// (Riding.AsPassenger) and their game sits our stand-in behind them on their real horse (Carry).
// The game's dismount key or RideDouble again gets us off, and so does their getting off or leaving.
// Seats as Rockstar's own scripts use them: -1 is the rider, 0 the seat behind (SET_PED_ONTO_MOUNT);
// a ped comes off with _REMOVE_PED_FROM_MOUNT (TASK_DISMOUNT_ANIMAL differs in later ScriptHookRDR2DotNet builds).
using System;
using System.Collections.Generic;
using System.Linq;
using System.Windows.Forms;
using RDR2.Native;
using RDR2Coop.Net;
using Screen = RDR2.UI.Screen;

namespace RDR2Coop.Mod
{
    sealed class RideDouble
    {
        public const int Seat = 0;               // behind the rider
        const float Reach = 3f;
        const uint MountKey = 0xCEFD9220;        // INPUT_ENTER: mount (F)
        const uint DismountKey = 0xCBDB82A8;     // INPUT_HORSE_EXIT

        public Keys Key = Keys.None;             // [Keys] RideDouble
        public static byte With { get; private set; }   // whose horse we sit on, 0 = nobody's
        int _horse;                              // their stand-in's horse, in our game
        string _withName = "";
        byte _near;                              // a partner whose horse we could get on now (looked for every 200 ms)
        int _nearHorse;
        int _nearWagon;                          // else a wagon a partner sits in, with someone driving and a passenger seat free
        const float WagonReach = 4.5f;           // from the wagon's middle: a coach or wagon is 5-7 m long
        bool _takeMountKey, _keyPressed, _seated, _keyHeld, _leaving;   // _leaving: we're getting off on purpose
        long _lastLook, _onSince, _offAt;
        // Partners whose stand-in we sat behind a rider here (on our horse, or another stand-in's), and when.
        readonly Dictionary<byte, (int horse, long at)> _carried = new Dictionary<byte, (int horse, long at)>();

        // The test bridge's "ride": as if [Keys] RideDouble was pressed (a synthetic F never reaches the game's controls).
        public static bool TestPress;
        public static long CaughtUpAt;           // their horse here was just moved to theirs (Puppet.CatchUpCarried)

        public bool OnKey(Keys k)
        {
            if (!Extras.RideDouble || Key == Keys.None || k != Key) return false;
            _keyPressed = true;   // acted on in the tick
            return true;
        }

        // Our own seat, every tick. puppets: the other players' stand-ins here; stateOf: their latest states.
        public void Tick(int me, bool down, IDictionary<byte, Puppet> puppets, Func<byte, PlayerState> stateOf, ServerLink link, long now)
        {
            if (!Extras.RideDouble) return;
            if (TestPress) { TestPress = false; _keyPressed = true; }
            if (With != 0) { WhileRiding(me, down, puppets, stateOf, now); return; }
            if (now - _lastLook >= 200 || _keyPressed) { _lastLook = now; Look(me, down, puppets, stateOf); }
            bool go = _keyPressed;
            _keyPressed = false;
            if (_near == 0 && _nearWagon != 0)
            {
                if (_takeMountKey)
                {
                    PAD.DISABLE_CONTROL_ACTION(0, MountKey, false);   // F by their wagon sits us in a free seat, never pulls the driver off
                    go |= PAD.IS_DISABLED_CONTROL_JUST_PRESSED(0, MountKey);
                }
                if (go) Board(me, _nearWagon, link, puppets);
                return;
            }
            if (_near == 0)
            {
                if (go) Screen.DisplaySubtitle("Co-op: stand next to a partner on their horse or wagon to ride with them");
                var at = Peds.Position(me);
                // Our key, or the game's F with a partner close by: why nothing was found, for the log.
                if (go || (PAD.IS_CONTROL_JUST_PRESSED(0, MountKey) && puppets.Values.Any(p => p.Exists && p.Position.DistanceTo(at) < 8f)))
                {
                    CoopScript.Log("ride double: nothing to get on: " + (puppets.Count == 0 ? "no partners here" : string.Join("; ", puppets.Select(kv =>
                        $"{kv.Key}: horse {kv.Value.HorseHandle} {(kv.Value.HorseHandle != 0 ? Peds.Position(kv.Value.HorseHandle).DistanceTo(at).ToString("0.0") + " m" : "")}, "
                        + $"on it {kv.Value.HorseHandle != 0 && PED.GET_MOUNT(kv.Value.Handle) == kv.Value.HorseHandle}, carries {Riding.CanCarry(stateOf(kv.Key))}, "
                        + $"vehicle {Peds.VehicleOf(kv.Value.Handle)}{VehicleNote(Peds.VehicleOf(kv.Value.Handle), at)}, them {kv.Value.Position.DistanceTo(at):0.0} m")))
                        + $" (us: down or busy {down}, mission scene {MissionProbe.InMissionScene}, carrying {PED.IS_PED_CARRYING_SOMETHING(me)})");
                }
                return;
            }
            if (_takeMountKey)
            {
                PAD.DISABLE_CONTROL_ACTION(0, MountKey, false);   // F by their horse sits us behind them, never pulls them off
                go |= PAD.IS_DISABLED_CONTROL_JUST_PRESSED(0, MountKey);
            }
            if (!go || !Peds.Exists(_nearHorse)) return;   // (gone since the last look: the next one finds out)
            TASK.CLEAR_PED_TASKS_IMMEDIATELY(me, false, true);
            PED.SET_PED_ONTO_MOUNT(me, _nearHorse, Seat, true);
            With = _near; _horse = _nearHorse; _near = 0; _withName = Clean(link.NameOf(With));
            PED.SET_PED_CAN_BE_KNOCKED_OFF_VEHICLE(me, 1);   // never: at a canter the game threw the passenger off its partner's stand-in's horse (tested 30 Oct)
            _onSince = _lastLook = now; _seated = false; _offAt = 0; _keyHeld = true; _leaving = false;
            Screen.DisplaySubtitle($"Co-op: riding with {_withName} (dismount to get off)");
            CoopScript.Log($"ride double: behind {_withName}");
        }

        // The nearest partner's horse we could get on: them in the saddle, the seat behind free, us on foot
        // with empty arms (carrying something, F stows it on their horse as usual).
        void Look(int me, bool down, IDictionary<byte, Puppet> puppets, Func<byte, PlayerState> stateOf)
        {
            _near = 0; _nearWagon = 0;
            if (down || MissionProbe.InMissionScene || PED.IS_PED_ON_MOUNT(me) || PED.IS_PED_IN_ANY_VEHICLE(me, false)
                || ENTITY.IS_ENTITY_DEAD(me) || PED.IS_PED_CARRYING_SOMETHING(me)) return;
            var at = Peds.Position(me);
            float best = Reach;
            foreach (var kv in puppets)
            {
                int horse = kv.Value.HorseHandle;
                if (horse == 0 || !Riding.CanCarry(stateOf(kv.Key)) || PED.GET_MOUNT(kv.Value.Handle) != horse || !PED._IS_MOUNT_SEAT_FREE(horse, Seat)) continue;
                float d = Peds.Position(horse).DistanceTo(at);
                if (d > best) continue;
                best = d; _near = kv.Key; _nearHorse = horse;
            }
            if (_near == 0)
            {
                // A wagon (or coach, or boat) a partner sits in. Our F there went for the nearest door, which was often the
                // driver's: the game tried to pull their stand-in off the reins and the guest never got a seat (a tester, 3 Dec).
                best = WagonReach;
                foreach (var kv in puppets)
                {
                    int veh = Peds.VehicleOf(kv.Value.Handle);
                    if (veh == 0 || TrainDrive.IsTrain(veh) || VEHICLE.GET_PED_IN_VEHICLE_SEAT(veh, -1) == 0) continue;   // nobody driving: the game's F takes the reins
                    if (Riding.FreePassengerSeat(VEHICLE.GET_VEHICLE_MAX_NUMBER_OF_PASSENGERS(veh), s => VEHICLE.GET_PED_IN_VEHICLE_SEAT(veh, s) != 0) < 0) continue;
                    float d = Peds.Position(veh).DistanceTo(at);
                    if (d > best) continue;
                    best = d; _nearWagon = veh;
                }
                if (_nearWagon == 0) return;
            }
            // Our own horse nearer still: F mounts it as usual (RideDouble's key still works).
            int mine = PLAYER._GET_SADDLE_HORSE_FOR_PLAYER(PLAYER.PLAYER_ID());
            _takeMountKey = !(Peds.Exists(mine) && Peds.Position(mine).DistanceTo(at) < best);
        }

        static string VehicleNote(int veh, RDR2.Math.Vector3 at) => veh == 0 ? "" :
            $" ({Peds.Position(veh).DistanceTo(at):0.0} m, {VEHICLE.GET_VEHICLE_MAX_NUMBER_OF_PASSENGERS(veh)} passenger seats, driver {VEHICLE.GET_PED_IN_VEHICLE_SEAT(veh, -1)}, seat 0 {VEHICLE.GET_PED_IN_VEHICLE_SEAT(veh, 0)})";

        // Into the first free passenger seat of a partner's wagon, at once (a moving wagon has no door to climb in by).
        // Our state then names the seat as for any vehicle, and their game seats our stand-in in their real wagon.
        void Board(int me, int veh, ServerLink link, IDictionary<byte, Puppet> puppets)
        {
            _nearWagon = 0;
            if (!Peds.Exists(veh)) return;
            int seat = Riding.FreePassengerSeat(VEHICLE.GET_VEHICLE_MAX_NUMBER_OF_PASSENGERS(veh), s => VEHICLE.GET_PED_IN_VEHICLE_SEAT(veh, s) != 0);
            if (seat < 0) return;
            TASK.CLEAR_PED_TASKS_IMMEDIATELY(me, false, true);
            PED.SET_PED_INTO_VEHICLE(me, veh, seat);
            var with = puppets.FirstOrDefault(kv => Peds.VehicleOf(kv.Value.Handle) == veh).Key;
            string name = Clean(link.NameOf(with));
            Screen.DisplaySubtitle($"Co-op: riding along with {name}");
            CoopScript.Log($"ride along: into seat {seat} of {name}'s wagon {veh:X} (model {ENTITY.GET_ENTITY_MODEL(veh):X8}, driver {VEHICLE.GET_PED_IN_VEHICLE_SEAT(veh, -1)}), in it now {PED.IS_PED_IN_VEHICLE(me, veh, false)}");
        }

        // Behind someone. RideDouble's key gets us off at once; the game's dismount key after a moment, if the
        // game hasn't let us down itself by then; their getting off, going down or leaving at once.
        void WhileRiding(int me, bool down, IDictionary<byte, Puppet> puppets, Func<byte, PlayerState> stateOf, long now)
        {
            // The mount key that sat us behind them is still down for a few frames: on a horse the same key is the
            // game's dismount, and it took us straight off again (a tester's ride ended within a second every time,
            // 30 Oct; our own tests used RideDouble's key). Held off until the key is let go.
            if (_keyHeld)
            {
                PAD.DISABLE_CONTROL_ACTION(0, MountKey, false);
                PAD.DISABLE_CONTROL_ACTION(0, DismountKey, false);
                _keyHeld = PAD.IS_DISABLED_CONTROL_PRESSED(0, MountKey) || PAD.IS_DISABLED_CONTROL_PRESSED(0, DismountKey);
            }
            else if (_keyPressed) { _keyPressed = false; _leaving = true; Off(me); }
            else if (_offAt == 0 && (PAD.IS_CONTROL_JUST_PRESSED(0, DismountKey) || PAD.IS_DISABLED_CONTROL_JUST_PRESSED(0, DismountKey))) _offAt = now + 1500;
            else if (_offAt != 0 && now >= _offAt) { _offAt = 0; _leaving = true; Off(me); }
            if (now - _lastLook < 200) return;
            _lastLook = now;
            // (Not when the ride is ending anyway: they got off, or we asked to.)
            if (PED.GET_MOUNT(me) != _horse && now - CaughtUpAt < 2000 && Peds.Exists(_horse) && !down && !_leaving
                && Riding.CanCarry(stateOf(With)) && puppets.TryGetValue(With, out var cp) && cp.HorseHandle == _horse)
            {
                // Their horse was just moved to where theirs is and it took us off: back in the seat behind them.
                TASK.CLEAR_PED_TASKS_IMMEDIATELY(me, false, true);
                PED.SET_PED_ONTO_MOUNT(me, _horse, Seat, true);
                CoopScript.Log($"ride double: back behind {_withName} after their horse caught up (on it now {PED.GET_MOUNT(me) == _horse})");
                return;
            }
            if (PED.GET_MOUNT(me) != _horse)
            {
                if (now - _onSince < 1000) return;   // still getting on
                if (!_seated) Screen.DisplaySubtitle($"Co-op: couldn't get on {_withName}'s horse");
                int on = PED.GET_MOUNT(me);
                if (_seated) LandBeside(me, stateOf(With), puppets.ContainsKey(With));
                CoopScript.Log($"ride double: off {_withName}'s horse" + (_seated ? "" : " (never got on)") + $" (now on {on}, theirs {_horse} exists {Peds.Exists(_horse)}, their stand-in on it {(puppets.TryGetValue(With, out var sp) && PED.GET_MOUNT(sp.Handle) == _horse)})");
                With = 0; _horse = 0; _offAt = 0;
                PED.SET_PED_CAN_BE_KNOCKED_OFF_VEHICLE(me, 0);   // the game's own again
                return;
            }
            _seated = true;
            // The horse goes down (knocked over, tripped, shot) or its rider is thrown in their game: we come off too,
            // tumbling as a rider would (never-knocked-off only holds while the ride is a ride). Not for a fall alone:
            // a horse in the air over a fence or a drop counts as falling.
            var rs = stateOf(With);
            string thrown = ENTITY.IS_ENTITY_DEAD(_horse) ? "their horse died" : PED.IS_PED_RAGDOLL(_horse) ? "their horse went down"
                          : (rs.Pose & PoseFlags.Ragdoll) != 0 ? "they were thrown" : null;
            if (thrown != null)
            {
                CoopScript.Log($"ride double: thrown off {_withName}'s horse: {thrown}");
                _leaving = true;
                PED.SET_PED_CAN_BE_KNOCKED_OFF_VEHICLE(me, 0);
                PED.SET_PED_TO_RAGDOLL(me, 1500, 3000, 0, false, false, null);   // the next look ends the ride
                return;
            }
            string why = down ? "we're down or busy" : MissionProbe.InMissionScene ? "a mission scene" : !puppets.TryGetValue(With, out var p) ? "their stand-in went"
                       : p.HorseHandle != _horse ? $"their horse changed ({_horse} -> {p.HorseHandle})" : !Riding.CanCarry(stateOf(With)) ? $"their game says they can't carry (mounted {stateOf(With).Mounted}, flags {stateOf(With).Flags})" : null;
            if (why != null) { CoopScript.Log($"ride double: getting off {_withName}'s horse: {why}"); _leaving = true; Off(me); }   // the next look ends the ride
        }

        // Off their horse: where their horse here was is where we land, and theirs may be elsewhere if ours fell behind
        // (a tester landed somewhere along the way and vanished from their partner's screen, 3 Dec). Far from where their
        // game has them, we land beside them there instead.
        static void LandBeside(int me, PlayerState rider, bool here)
        {
            if (!here || !rider.Mounted || PED.IS_PED_ON_MOUNT(me) || PED.IS_PED_IN_ANY_VEHICLE(me, false)) return;
            var at = CoopScript.ToGame(rider.MountPosition);
            float gap = Peds.Position(me).DistanceTo(at);
            if (gap <= LandFar) return;
            double h = rider.MountHeading * Math.PI / 180.0;
            var side = new RDR2.Math.Vector3(at.X + (float)Math.Cos(h) * 1.5f, at.Y + (float)Math.Sin(h) * 1.5f, at.Z);   // their right
            side = MirrorWorld.OnGround(side);
            ENTITY.SET_ENTITY_COORDS(me, side, false, false, false, false);
            CoopScript.Log($"ride double: got off {gap:0.0} m from where they are: put beside them");
        }
        const float LandFar = 12f;

        // A partner's game says they sit behind st.RidingWith: put their stand-in in the seat behind that rider
        // here (on our own horse when it's us), or take it down once they've got off. True while it sits
        // there: nothing else may steer it then.
        public bool Carry(byte id, Puppet p, PlayerState st, byte myId, Puppet riderPuppet, long now)
        {
            if (!Extras.RideDouble) return false;
            _carried.TryGetValue(id, out var c);
            if (st.RidingWith == 0 && c.horse == 0) return false;                    // the usual case costs nothing
            if (st.RidingWith != 0 && c.horse != 0 && now - c.at < 250) return true;  // sitting there: looked at 4 times a second
            if (!p.Exists) return false;
            int horse = st.RidingWith == 0 ? 0 : st.RidingWith == myId ? MyMount() : riderPuppet?.HorseHandle ?? 0;
            if (WaitingHorses.All.Contains(horse)) horse = 0;   // the rider got off and left it waiting (Visuals.Horses)
            int on = PED.GET_MOUNT(p.Handle);
            if (horse != 0 && on == horse) { _carried[id] = (horse, now); return true; }
            _carried.Remove(id);
            if (c.horse != 0 && on == c.horse) PED._REMOVE_PED_FROM_MOUNT(p.Handle, true, false);   // off the last one: Follow walks it on
            // Onto the horse they sit on now, unless its seat is taken or they're nowhere near it (a stale or bad state).
            if (horse == 0 || !PED._IS_MOUNT_SEAT_FREE(horse, Seat) || Peds.Position(horse).DistanceTo(CoopScript.ToGame(st.Position)) > 10f) return false;
            TASK.CLEAR_PED_TASKS_IMMEDIATELY(p.Handle, false, true);
            PED.SET_PED_ONTO_MOUNT(p.Handle, horse, Seat, true);
            _carried[id] = (horse, now);
            return true;
        }

        // A stand-in's horse is about to be deleted (they got off, left or changed horse): get us off it first.
        public static void LetGo(int horse)
        {
            if (!Extras.RideDouble || horse == 0) return;
            int me = PLAYER.PLAYER_PED_ID();
            if (PED.IS_PED_ON_MOUNT(me) && PED.GET_MOUNT(me) == horse) PED._REMOVE_PED_FROM_MOUNT(me, true, false);
        }

        // What moves when co-op takes us somewhere (F9, the party fetching us, the host joining a guest): our
        // horse with us on it, else us. Behind a partner we get off first: that horse is their stand-in's, which
        // goes straight back to them, and would take us with it.
        public static int Mover(RDR2.Ped me)
        {
            if (!me.IsOnMount || me.CurrentMount == null) return me.Handle;
            if (With == 0) return me.CurrentMount.Handle;
            PED._REMOVE_PED_FROM_MOUNT(me.Handle, true, false);   // at once, as Rockstar's scripts do right before moving a rider
            return me.Handle;
        }

        // What we send while behind someone: on foot, RidingWith set.
        public void Fill(ref PlayerState s) { if (With != 0) s = Riding.AsPassenger(s, With); }

        // Session over: the stand-ins and their horses are gone (LetGo got us off ours first).
        public void Clear() { if (With != 0) PED.SET_PED_CAN_BE_KNOCKED_OFF_VEHICLE(PLAYER.PLAYER_PED_ID(), 0); With = 0; _horse = 0; _near = 0; _offAt = 0; _carried.Clear(); }

        static int MyMount() { int me = PLAYER.PLAYER_PED_ID(); return PED.IS_PED_ON_MOUNT(me) ? PED.GET_MOUNT(me) : 0; }

        static void Off(int me) { if (PED.IS_PED_ON_MOUNT(me)) PED._REMOVE_PED_FROM_MOUNT(me, true, false); }

        // Names come from strangers: no game markup in what we draw.
        static string Clean(string name) => new string(name.Where(ch => ch != '~' && ch != '<' && ch != '>').ToArray());
    }
}
