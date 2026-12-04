// The dev bridge's actions (testing only, see DevBridge.cs): our player moves, fights and presses controls; people,
// animals and wagons appear on cue; the clock, weather and god mode change; story missions are listed and travelled to.
// All POST, all on the main script tick. What the bridge made goes again when it stops or the mod reloads.
using System;
using System.Collections.Generic;
using System.Globalization;
using System.Linq;
using RDR2;
using RDR2.Math;
using RDR2.Native;
using RDR2Coop.Net;

namespace RDR2Coop.Mod
{
    public partial class CoopScript
    {
        const int MaxDevSpawns = 40;
        readonly List<int> _devPeds = new List<int>(), _devVehicles = new List<int>();
        readonly Dictionary<(int group, uint control), long> _devHolds = new Dictionary<(int, uint), long>();
        uint _devGroup;

        sealed class DevFire
        {
            public int Target;          // one target, or
            public bool Hostiles;       // the bridge's live hostile spawns in turn
            public long Until, NextMs;
            public int Damage, Shots;
            public uint Weapon;
        }
        DevFire _devFire;
        const int DevFireEveryMs = 350;
        bool _devGod;

        static readonly Dictionary<string, (string model, string weapon, bool hostile)> SpawnKinds =
            new Dictionary<string, (string, string, bool)>(StringComparer.OrdinalIgnoreCase)
            {
                ["lawman"] = ("s_m_m_valdeputy_01", "WEAPON_REVOLVER_CATTLEMAN", true),
                ["gang"] = ("g_m_m_unibanditos_01", "WEAPON_REPEATER_CARBINE", true),
                ["townsman"] = ("a_m_m_valtownfolk_01", null, false),
                ["wolf"] = ("a_c_wolf", null, true),
                ["horse"] = ("a_c_horse_morgan_bay", null, false),
            };
        static readonly Dictionary<string, string> VehicleKinds = new Dictionary<string, string>(StringComparer.OrdinalIgnoreCase)
        {
            ["wagon"] = "wagon02x", ["coach"] = "stagecoach001x", ["cart"] = "cart01",
        };

        void DevActionsTick(long now)
        {
            if (_devFire != null) DevFireTick(now);
            if (_replay != null) ReplayTick(now);
            if (_devHolds.Count == 0) return;
            foreach (var kv in _devHolds.ToList())
            {
                if (now >= kv.Value) { _devHolds.Remove(kv.Key); continue; }
                PAD.SET_CONTROL_VALUE_NEXT_FRAME(kv.Key.group, kv.Key.control, 1f);
            }
        }

        void DevFireTick(long now)
        {
            var f = _devFire;
            if (now < f.NextMs) return;
            f.NextMs = now + DevFireEveryMs;
            int me = PLAYER.PLAYER_PED_ID();
            int target = f.Target;
            if (f.Hostiles)
            {
                var pos = Peds.Position(me);
                target = _devPeds.Where(p => Peds.Exists(p) && !ENTITY.IS_ENTITY_DEAD(p) && _devGroup != 0 && PED.GET_PED_RELATIONSHIP_GROUP_HASH(p) == _devGroup)
                                 .OrderBy(p => Peds.Position(p).DistanceTo(pos)).FirstOrDefault();
            }
            if (now > f.Until || target == 0 || !ENTITY.DOES_ENTITY_EXIST(target) || ENTITY.IS_ENTITY_DEAD(target) || ENTITY.IS_ENTITY_DEAD(me))
            {
                Log($"dev bridge: stopped firing after {f.Shots} shots" + (target != 0 && ENTITY.IS_ENTITY_DEAD(target) ? " (target down)" : ""));
                _devFire = null;
                return;
            }
            var from = Peds.Position(me);
            var to = ENTITY.GET_ENTITY_COORDS(target, true, true) + new Vector3(0f, 0f, 0.4f);   // chest height
            var dir = to - from;
            float len = dir.Length();
            if (len < 0.5f) return;
            dir = dir * (1f / len);
            ENTITY.SET_ENTITY_HEADING(me, (float)(Math.Atan2(dir.Y, dir.X) * 180.0 / Math.PI) - 90f);   // face it
            var muzzle = from + new Vector3(0f, 0f, 0.5f) + dir * 0.9f;
            uint weapon = f.Weapon != 0 && WEAPON.IS_WEAPON_VALID(f.Weapon) ? f.Weapon : MISC.GET_HASH_KEY("WEAPON_REVOLVER_CATTLEMAN");
            MISC.SHOOT_SINGLE_BULLET_BETWEEN_COORDS(muzzle, to, f.Damage, true, weapon, me, true, false, -1f, false);
            f.Shots++;
        }

        void DevActionsStop()
        {
            _devFire = null;
            _devHolds.Clear();
            int cleared = _devPeds.Count + _devVehicles.Count;
            foreach (int h in _devPeds) Peds.Delete(h);
            foreach (int h in _devVehicles) if (ENTITY.DOES_ENTITY_EXIST(h)) Entity.FromHandle(h)?.Delete();
            _devPeds.Clear(); _devVehicles.Clear();
            if (_devGod) { PLAYER.SET_PLAYER_INVINCIBLE(PLAYER.PLAYER_ID(), false); _devGod = false; }
            if (cleared > 0) Log($"dev bridge: removed {cleared} spawned entities");
        }

        DevBridge.Answer DevAction(DevRequest q)
        {
            bool action = q.Path.StartsWith("/act/") || q.Path.StartsWith("/world/") || q.Path.StartsWith("/mission/");
            if (!action) return null;
            if (q.Path == "/act/bow-observation") return q.Method == "GET" ? BowObservation() : Bad("use GET");
            if (q.Path == "/mission/mud3-handoff") return q.Method == "GET" ? Mud3Handoff() : Bad("use GET");
            if (q.Method != "POST" && q.Path != "/mission/list" && q.Path != "/mission/story") return Bad("actions are POST");
            var me = Game.Player.Character;
            if (me == null || !me.Exists()) return new DevBridge.Answer(503, DevHttp.Error("no player (loading screen?)"));
            // The marker test can wait minutes for the main thread. Recheck its target on the action's game tick.
            if ((q.Path == "/mission/fail" || q.Path == "/mission/cancel") && q.Q("expectedMission", "") != "")
            {
                if (q.Q("expectedMission", "") != "mudtown3" || _missionProbe.Running != "mudtown3"
                    || !MissionProbe.TryMud3Record(out _, out int target) || MissionProbe.GInt(1572864 + 8) != target
                    || SCRIPTS.GET_NUMBER_OF_THREADS_RUNNING_THE_SCRIPT_WITH_THIS_HASH(MISC.GET_HASH_KEY("mudtown3")) <= 0)
                    return new DevBridge.Answer(409, DevHttp.Error("MUD3 is no longer the active native mission"));
            }
            switch (q.Path)
            {
                case "/act/move": return ActMove(q, me);
                case "/act/hunting-ride-leg": return HuntingRideLeg(q, me);
                case "/act/combat": return ActCombat(q, me);
                case "/act/prompt": return ActPrompt(q);
                case "/act/interact": return ActInteract(q, me);
                case "/world/spawn": return WorldSpawn(q, me);
                case "/world/clear": { int n = _devPeds.Count + _devVehicles.Count; DevActionsStop(); return Done("removed", n); }
                case "/world/env": return WorldEnv(q, me);
                case "/world/hide-standins":   // test aid: hide every partner's stand-in as a cutscene could (ShowStandIn brings them back)
                    {
                        int n = 0;
                        foreach (var r in _remotes.Values)
                            if (r.Puppet != null && r.Puppet.Exists) { ENTITY.SET_ENTITY_VISIBLE(r.Puppet.Handle, false); n++; }
                        Log($"dev bridge: hid {n} stand-in(s)");
                        return Done("hidden", n);
                    }
                case "/world/say":   // a test tool's word to the player at the keyboard (the mod's own feed line)
                    {
                        string text = (q.Body != null && q.Body.Length > 0 ? q.Body : q.Q("text", "")).Trim();
                        if (text.Length == 0) return Bad("text is empty");
                        if (text.Length > 200) text = text.Substring(0, 200);
                        Say(text);
                        return Done("said", text.Length);
                    }
                case "/world/fade":   // test aid: the screen black (out=1) or back (out=0), as a mission's scene change does
                    {
                        bool fadeOut = q.Q("out", "1") != "0";
                        if (fadeOut) CAM.DO_SCREEN_FADE_OUT(300); else CAM.DO_SCREEN_FADE_IN(300);
                        Log($"dev bridge: screen fade {(fadeOut ? "out" : "in")}");
                        return Done("fade", fadeOut ? 1 : 0);
                    }
                case "/mission/list": return MissionList(null);
                case "/mission/launch": return MissionList(q.Q("name", ""));
                case "/mission/story": return MissionStory();
                case "/mission/marker":
                    string choice = q.Q("choice", "");
                    if (choice != "accept" && choice != "decline") return Bad("expected choice=accept or choice=decline");
                    if (!_link.IAmHost || !_assist.Asking) return new DevBridge.Answer(409, DevHttp.Error("no guest mission marker offer"));
                    if (choice == "accept" && _assist.WaitingForUncleSpawn)
                        return new DevBridge.Answer(409, DevHttp.Error("finish the current spawn transition before waking Uncle"));
                    _assist.OnKey(choice == "accept" ? System.Windows.Forms.Keys.Y : System.Windows.Forms.Keys.N);
                    return Done("answered", 1);
                case "/mission/replay": return MissionReplay(q);
                case "/mission/cancel": return ChooseFailAction(false);
                case "/mission/retry-checkpoint": return ChooseFailAction(true);
                case "/act/support":   // TestBridge's handler (CoopDiagnostics.DeveloperQuery), same arguments as there
                    {
                        var r = DeveloperQuery(new DevHttpRequest("POST", q.Path, q.Body ?? "", new Dictionary<string, string>(q.Query, StringComparer.Ordinal)));
                        return new DevBridge.Answer(r.Status, r.Json);
                    }
                case "/mission/fail":   // a stuck mission: our player dies (god mode off), so the game's own fail screen comes up
                    if (_missionProbe.Running == null) return new DevBridge.Answer(409, DevHttp.Error("no story mission running"));
                    if (MissionProbe.InMissionScene || Cutscenes.Active) return new DevBridge.Answer(409, DevHttp.Error("a cutscene is playing: a death is ignored there"));
                    _devGod = false; PLAYER.SET_PLAYER_INVINCIBLE(PLAYER.PLAYER_ID(), false);
                    ENTITY.SET_ENTITY_HEALTH(me.Handle, 0, 0);
                    Log($"dev bridge: failing {_missionProbe.Running} (player killed)");
                    return Ok(new Json().Obj().Key("ok").Bool(true).Key("failing").Str(_missionProbe.Running).End());
                case "/mission/skip-checkpoint":
                    return new DevBridge.Answer(501, DevHttp.Error("use the native Skip Checkpoint button; /mission/story reports the current replay offer"));
            }
            return null;
        }

        static DevBridge.Answer Done(string key, long n) => Ok(new Json().Obj().Key("ok").Bool(true).Key(key).Num(n).End());
        static DevBridge.Answer Bad(string why) => new DevBridge.Answer(400, DevHttp.Error(why));

        static bool TryPoint(DevRequest q, out Vector3 at)
        {
            at = Vector3.Zero;
            float x = q.QFloat("x", float.NaN), y = q.QFloat("y", float.NaN), z = q.QFloat("z", float.NaN);
            if (float.IsNaN(x) || float.IsNaN(y)) return false;
            if (float.IsNaN(z)) { z = 0f; unsafe { float gz = 0f; if (MISC.GET_GROUND_Z_FOR_3D_COORD(x, y, 1000f, &gz, false)) z = gz; } }
            at = new Vector3(x, y, z);
            return true;
        }

        static uint HashOf(string nameOrHex)
        {
            if (string.IsNullOrWhiteSpace(nameOrHex)) return 0;
            string s = nameOrHex.Trim();
            if (s.StartsWith("0x", StringComparison.OrdinalIgnoreCase)
                && uint.TryParse(s.Substring(2), NumberStyles.HexNumber, CultureInfo.InvariantCulture, out uint h)) return h;
            return MISC.GET_HASH_KEY(s);
        }

        /// <summary>A handle from ?target=: a number, "nearest" (any person), or "hostile" (the nearest of the bridge's hostile spawns alive).</summary>
        int Target(DevRequest q, Ped me)
        {
            string t = q.Q("target", "hostile");
            if (int.TryParse(t, out int h)) return ENTITY.DOES_ENTITY_EXIST(h) ? h : 0;
            var pos = me.Position;
            IEnumerable<int> pool = t.Equals("hostile", StringComparison.OrdinalIgnoreCase)
                ? _devPeds.Where(p => Peds.Exists(p) && !ENTITY.IS_ENTITY_DEAD(p) && PED.GET_PED_RELATIONSHIP_GROUP_HASH(p) == _devGroup && _devGroup != 0)
                : EntityScan.Peds(new[] { pos }, 60f).Where(p => p != me.Handle && !ENTITY.IS_ENTITY_DEAD(p));
            return pool.OrderBy(p => Peds.Position(p).DistanceTo(pos)).FirstOrDefault();
        }

        DevBridge.Answer ActMove(DevRequest q, Ped me)
        {
            int ped = me.Handle;
            if (q.Q("stop") == "1") { TASK.CLEAR_PED_TASKS(ped, true, false); return Done("stopped", 1); }
            if (!TryPoint(q, out var at)) return Bad("x and y needed (z optional: ground height)");
            float speed = Math.Max(0.5f, Math.Min(q.QFloat("speed", 2f), 3f));   // 1 walk, 2 run, 3 sprint
            if (PED.IS_PED_ON_MOUNT(ped) || PED.IS_PED_IN_ANY_VEHICLE(ped, false))
                TASK.TASK_GO_TO_COORD_ANY_MEANS(ped, at, speed, 0, false, 0, -1f);
            else
                TASK.TASK_FOLLOW_NAV_MESH_TO_COORD(ped, at, speed, -1, q.QFloat("stopRange", 1f), 0, 40000f);
            Log($"dev bridge: move to {at.X:0.#},{at.Y:0.#},{at.Z:0.#} at speed {speed:0.#}");
            return Ok(new Json().Obj().Key("ok").Bool(true).Key("to").Vec(ToNet(at)).Key("dist").Num(me.Position.DistanceTo(at), "0.#").End());
        }

        DevBridge.Answer HuntingRideLeg(DevRequest q, Ped me)
        {
            int rider = me.Handle;
            if (_link == null || !_link.IAmHost || !MissionProbe.GlobalsOk || _missionProbe.Running != "hunting1"
                || MissionProbe.GInt(1572864 + 9) != 3 || !PLAYER.IS_PLAYER_CONTROL_ON(PLAYER.PLAYER_ID())
                || !PED.IS_PED_ON_MOUNT(rider))
                return Bad("the mounted hunting1 host must control Arthur at checkpoint 3");
            int horse = PED.GET_MOUNT(rider);
            var slot = new ulong[1];
            if (horse == 0 || horse != q.QInt("horse", 0) || !ScriptMemory.Ready
                || ScriptMemory.Read(MISC.GET_HASH_KEY("hunting1"), HuntingRabbitStow.HorseSlot, slot) <= 0 || (int)slot[0] != horse)
                return Bad("the current hunting1 horse must match the rider's mount");
            if (!TryPoint(q, out var at) || !(me.Position.DistanceTo(at) <= 19f)
                || at.X < -358 || at.X > -276 || at.Y < 787 || at.Y > 890)
                return Bad("a short leg on the recorded Valentine exit is required");
            var delta = at - me.Position;
            float heading = MISC.GET_HEADING_FROM_VECTOR_2D(delta.X, delta.Y);
            // Steer the rider as Peds.SteerRider does. The road planner can take the other fork.
            TASK.TASK_GO_STRAIGHT_TO_COORD(rider, at, 2f, 12000, heading, .5f, 0);
            return Done("horse", horse);
        }

        DevBridge.Answer ActCombat(DevRequest q, Ped me)
        {
            int ped = me.Handle;
            string action = q.Q("action", "fight").ToLowerInvariant();
            uint weapon = HashOf(q.Q("weapon", action == "equip" || action == "shoot" || action == "aim" || action == "fight" || action == "hostiles" ? "WEAPON_REVOLVER_CATTLEMAN" : null));
            if (weapon != 0 && action != "stop")
            {
                if (!WEAPON.IS_WEAPON_VALID(weapon)) return Bad("not a weapon: " + q.Q("weapon"));
                if (Peds.CurrentWeapon(ped) != weapon)
                {
                    WEAPON.GIVE_WEAPON_TO_PED(ped, weapon, 200, true, false, 0, false, 0.5f, 1f, 0, true, 0f, false);
                    WEAPON.SET_CURRENT_PED_WEAPON(ped, weapon, true, 0, false, false);
                }
            }
            int ms = Math.Max(250, Math.Min(q.QInt("ms", 3000), 60000));
            int target = 0;
            switch (action)
            {
                case "equip": break;
                case "stop": TASK.CLEAR_PED_TASKS(ped, true, false); _devFire = null; break;
                case "hostiles":   // our player fires at the bridge's live hostile spawns, nearest first, until none are left or ms runs out
                    _devFire = new DevFire { Hostiles = true, Until = _clock.ElapsedMilliseconds + Math.Max(ms, q.QInt("ms", 30000)),
                                             Damage = Math.Max(1, Math.Min(q.QInt("damage", 60), 1000)), Weapon = weapon != 0 ? weapon : Peds.CurrentWeapon(ped) };
                    break;
                case "aim":
                case "shoot":
                case "fight":
                    if (q.Q("x") != null && action != "fight")
                    {
                        if (!TryPoint(q, out var at)) return Bad("bad x/y/z");
                        TASK.TASK_SHOOT_AT_COORD(ped, at, ms, MISC.GET_HASH_KEY("FIRING_PATTERN_FULL_AUTO"), 0UL);
                        break;
                    }
                    target = Target(q, me);
                    if (target == 0) return Bad("no target (target=<handle> | nearest | hostile)");
                    if (action == "aim") TASK.TASK_AIM_GUN_AT_ENTITY(ped, target, ms, false, 0);
                    // The game won't run AI shooting tasks on the player while it has control (seen in game): real bullets
                    // from our gun, credited to us, a few a second, the same as pulling the trigger.
                    else if (action == "shoot") _devFire = new DevFire { Target = target, Until = _clock.ElapsedMilliseconds + ms,
                                                                         Damage = Math.Max(1, Math.Min(q.QInt("damage", 60), 1000)), Weapon = weapon != 0 ? weapon : Peds.CurrentWeapon(ped) };
                    else TASK.TASK_COMBAT_PED(ped, target, 0, 16);
                    break;
                case "down":   // our own health to the edge: the co-op down state takes over from the next hit
                    ENTITY.SET_ENTITY_HEALTH(ped, 1, 0);
                    break;
                case "heal":
                    TestBridge.RunCommand("heal", BridgeSnapshot, m => { }, (a, b) => { });
                    break;
                default: return Bad("action: equip | aim | shoot | fight | hostiles | stop | down | heal");
            }
            Log($"dev bridge: combat {action}" + (target != 0 ? $" at {target}" : "") + (weapon != 0 ? $" with {weapon:X8}" : ""));
            return Ok(new Json().Obj().Key("ok").Bool(true).Key("action").Str(action).Key("target").Num(target).Key("weapon").Hex(weapon).End());
        }

        DevBridge.Answer ActPrompt(DevRequest q)
        {
            uint control = HashOf(q.Q("control"));
            if (control == 0) return Bad("control=<INPUT_... name or 0x hash> needed");
            int group = q.QInt("group", 0);
            if (group != 0 && group != 2) return Bad("group must be 0 (gameplay) or 2 (frontend)");
            int ms = Math.Max(16, Math.Min(q.QInt("ms", 150), 10000));
            if (q.Q("fixture") == "rabbit" && (control != 0xEB2AC491 || group != 0 || ms != 1200 || !CanPressRabbitPickup(q)))
                return Bad("original fixture guest, grounded rabbit or free pickup control is unavailable");
            _devHolds[(group, control)] = _clock.ElapsedMilliseconds + ms;
            Log($"dev bridge: hold control {control:X8} for {ms} ms");
            return Ok(new Json().Obj().Key("ok").Bool(true).Key("control").Hex(control).Key("ms").Num(ms).End());
        }

        bool RabbitPickupReady(int me) =>
            Peds.Exists(me) && PED.IS_PED_ON_FOOT(me) && !ENTITY.IS_ENTITY_IN_AIR(me, 0) && !PED.IS_PED_RAGDOLL(me)
            && ENTITY.GET_ENTITY_SPEED(me) < .3f && !ENTITY.IS_ENTITY_DEAD(me) && ENTITY.IS_ENTITY_VISIBLE(me)
            && PLAYER.IS_PLAYER_CONTROL_ON(PLAYER.PLAYER_ID()) && !HUD.IS_PAUSE_MENU_ACTIVE() && !DLC.GET_IS_LOADING_SCREEN_ACTIVE()
            && RenderedRabbitRules.FreeRoam(MissionProbe.GlobalsOk, MissionProbe.StoryMission, _missionProbe.Intro,
                MissionProbe.GlobalsOk ? MissionProbe.GInt(FailScreen) : 0) && !MissionProbe.InMissionScene && !Cutscenes.Playing
            && !CAM.IS_SCREEN_FADED_OUT() && !CAM.IS_SCREEN_FADING_IN() && !CAM.IS_SCREEN_FADING_OUT()
            && PED._GET_FIRST_ENTITY_PED_IS_CARRYING(me) == 0;

        static bool ReachableRabbit(int me, int rabbit)
        {
            if (!Peds.Exists(rabbit) || !ENTITY.IS_ENTITY_DEAD(rabbit) || ENTITY.GET_ENTITY_MODEL(rabbit) != HuntingRabbitStow.RabbitModel
                || ENTITY.IS_ENTITY_IN_AIR(rabbit, 0) || PED._GET_CARRIER_AS_PED(rabbit) != 0 || ENTITY.IS_ENTITY_ATTACHED(rabbit)
                || !RenderedRabbitRules.InReach(Vector3.Distance(Peds.Position(me), Peds.Position(rabbit)))) return false;
            int state = ENTITY.GET_CARRIABLE_ENTITY_STATE(rabbit);
            return state == 0 || state == 3; // no carry task yet, or the ground carriable state
        }

        bool CanPressRabbitPickup(DevRequest q)
        {
            int me = PLAYER.PLAYER_PED_ID(), rabbit = q.QInt("handle", 0), id = q.QInt("entity", 0);
            if (!Connected || _link.IAmHost || _link.MyId != q.QInt("guest", 0) || _link.HostId != q.QInt("owner", 0)
                || _link.Roster.Count != 2 || !_party.IsMember || _party.Id != q.QInt("party", 0) || q.QInt("player", 0) != me
                || !_link.Roster.Any(r => r.Id == _link.HostId && r.Name == "RabbitFixture" && r.Build == "rabbit-fixture")
                || id <= 0 || id > ushort.MaxValue || StowedCopyId(_link.HostId, rabbit, false) != id || HostMissionCarrier((ushort)id) != 0
                || _down.IsDown || !RabbitPickupReady(me) || !ReachableRabbit(me, rabbit)) return false;
            var here = Peds.Position(me);
            return !EntityScan.Peds(new[] { here }, RenderedRabbitRules.PickupRange).Any(h => h != rabbit && Peds.Exists(h)
                && ENTITY.IS_ENTITY_DEAD(h) && RenderedRabbitRules.InReach(Vector3.Distance(here, Peds.Position(h))));
        }

        DevBridge.Answer ActInteract(DevRequest q, Ped me)
        {
            int ped = me.Handle;
            string action = q.Q("action", "").ToLowerInvariant();
            var pos = me.Position;
            int pick(Func<int, bool> ok, float r, bool vehicles) =>
                (vehicles ? EntityScan.Vehicles(new[] { pos }, r) : EntityScan.Peds(new[] { pos }, r))
                .Where(ok).OrderBy(h => ENTITY.GET_ENTITY_COORDS(h, true, true).DistanceTo(pos)).FirstOrDefault();
            int target = int.TryParse(q.Q("target", ""), out int t) ? t : 0;
            switch (action)
            {
                case "face":
                    if (!Peds.Exists(target) || pos.DistanceTo(Peds.Position(target)) > 8f) return Bad("a nearby ped is required");
                    var delta = Peds.Position(target) - pos;
                    ENTITY.SET_ENTITY_HEADING(ped, MISC.GET_HEADING_FROM_VECTOR_2D(delta.X, delta.Y));
                    CAM.SET_GAMEPLAY_CAM_RELATIVE_HEADING(0f, 1f);
                    break;
                case "mount":
                    if (target == 0) target = pick(h => h != ped && PED._IS_THIS_MODEL_A_HORSE(ENTITY.GET_ENTITY_MODEL(h)) && !ENTITY.IS_ENTITY_DEAD(h), 15f, false);
                    if (target == 0) return Bad("no horse within 15 m");
                    if (q.Q("instant") == "1") PED.SET_PED_ONTO_MOUNT(ped, target, -1, true);
                    else TASK.TASK_MOUNT_ANIMAL(ped, target, -1, -1, 2f, 1, 0UL, 0UL);
                    break;
                case "dismount": TASK.TASK_DISMOUNT_ANIMAL(ped, 0, 0UL, 0UL, 0UL, 0); break;
                case "enter":
                    if (target == 0) target = pick(h => true, 15f, true);
                    if (target == 0) return Bad("no vehicle within 15 m");
                    PED.SET_PED_INTO_VEHICLE(ped, target, q.QInt("seat", -1));
                    break;
                case "exit":
                    if (PED.IS_PED_IN_ANY_VEHICLE(ped, false)) TASK.TASK_LEAVE_VEHICLE(ped, PED.GET_VEHICLE_PED_IS_IN(ped, false), 0, 0);
                    break;
                case "menu":   // a co-op menu row (F10), as the file bridge's menu command
                    TestBridge.RunCommand("menu " + q.Q("label", ""), BridgeSnapshot, m => { }, (a, b) => { });
                    break;
                default: return Bad("action: face | mount | dismount | enter | exit | menu");
            }
            Log($"dev bridge: interact {action}" + (target != 0 ? $" {target}" : ""));
            return Ok(new Json().Obj().Key("ok").Bool(true).Key("action").Str(action).Key("target").Num(target).End());
        }

        unsafe DevBridge.Answer WorldSpawn(DevRequest q, Ped me)
        {
            string kind = q.Q("kind", "lawman");
            int count = Math.Max(1, Math.Min(q.QInt("count", 1), 8));
            if (_devPeds.Count + _devVehicles.Count + count > MaxDevSpawns) return Bad($"at most {MaxDevSpawns} spawns at once: POST /world/clear first");
            float dist = Math.Max(2f, Math.Min(q.QFloat("dist", 15f), 150f));
            // Where: ?x&y[&z], else dist metres ahead of us (spread sideways when there are several).
            Vector3 centre;
            if (!TryPoint(q, out centre)) centre = me.Position + me.ForwardVector * dist;
            float heading = me.Heading + 180f;   // facing us

            var j = new Json().Obj().Key("ok").Bool(true).Key("kind").Str(kind).Key("spawned").Arr();
            if (VehicleKinds.TryGetValue(kind, out string vname) || q.Q("vehicle") != null)
            {
                uint vm = HashOf(q.Q("vehicle", vname));
                if (!Peds.Load(vm) || !STREAMING.IS_MODEL_A_VEHICLE(vm)) return new DevBridge.Answer(503, DevHttp.Error("vehicle model not loaded (yet?): retry, or check the name"));
                for (int i = 0; i < count; i++)
                {
                    var at = Ground(centre + me.RightVector * (i * 6f - (count - 1) * 3f));
                    int v = VEHICLE.CREATE_VEHICLE(vm, at, me.Heading, false, false, false, false);
                    if (v == 0) continue;
                    _devVehicles.Add(v);
                    j.Num(v);
                }
                STREAMING.SET_MODEL_AS_NO_LONGER_NEEDED(vm);
                Log($"dev bridge: spawned {count} x {kind}");
                return Ok(j.End().End());
            }

            SpawnKinds.TryGetValue(kind, out var preset);
            uint model = HashOf(q.Q("model", preset.model));
            if (model == 0) return Bad("kind: " + string.Join(" | ", SpawnKinds.Keys.Concat(VehicleKinds.Keys)) + ", or model=<ped model>");
            if (!STREAMING.IS_MODEL_A_PED(model)) return Bad("not a ped model: " + q.Q("model", preset.model));
            bool hostile = q.Q("hostile") != null ? q.Q("hostile") == "1" : preset.hostile;
            uint weapon = HashOf(q.Q("weapon", preset.weapon));
            int health = q.QInt("health", 0);
            if (hostile && _devGroup == 0)
            {
                uint g = 0;
                PED.ADD_RELATIONSHIP_GROUP("COOP_DEVTEST", &g);
                uint player = MISC.GET_HASH_KEY("PLAYER");
                PED.SET_RELATIONSHIP_BETWEEN_GROUPS(5, g, player);   // hate, both ways
                PED.SET_RELATIONSHIP_BETWEEN_GROUPS(5, player, g);
                _devGroup = g;
            }
            int made = 0;
            for (int i = 0; i < count; i++)
            {
                var at = Ground(centre + me.RightVector * (i * 2.5f - (count - 1) * 1.25f));
                int ped = Peds.Spawn(model, at, heading);
                if (ped == 0) continue;
                made++;
                _devPeds.Add(ped);
                PED.SET_BLOCKING_OF_NON_TEMPORARY_EVENTS(ped, false);   // they react like anyone else
                if (health > 0) { ENTITY.SET_ENTITY_MAX_HEALTH(ped, health); ENTITY.SET_ENTITY_HEALTH(ped, health, 0); }
                if (weapon != 0 && WEAPON.IS_WEAPON_VALID(weapon))
                    WEAPON.GIVE_WEAPON_TO_PED(ped, weapon, 200, true, false, 0, false, 0.5f, 1f, 0, true, 0f, false);
                if (hostile)
                {
                    PED.SET_PED_RELATIONSHIP_GROUP_HASH(ped, _devGroup);
                    PED.SET_PED_ACCURACY(ped, Math.Max(0, Math.Min(q.QInt("accuracy", 20), 100)));
                    if (q.Q("attack", "1") == "1") TASK.TASK_COMBAT_PED(ped, me.Handle, 0, 16);
                }
                j.Num(ped);
            }
            if (made == 0) return new DevBridge.Answer(503, DevHttp.Error("model not loaded (yet?): retry once or twice"));
            Log($"dev bridge: spawned {made} x {kind} ({model:X8})" + (hostile ? ", hostile" : ""));
            return Ok(j.End().End());
        }

        static unsafe Vector3 Ground(Vector3 at)
        {
            float z = 0f;
            return MISC.GET_GROUND_Z_FOR_3D_COORD(at.X, at.Y, at.Z + 5f, &z, false) ? new Vector3(at.X, at.Y, z + 0.2f) : at;
        }

        DevBridge.Answer WorldEnv(DevRequest q, Ped me)
        {
            var j = new Json().Obj().Key("ok").Bool(true);
            int hour = q.QInt("hour", -1);
            if (hour >= 0 && hour <= 23) { CLOCK.SET_CLOCK_TIME(hour, q.QInt("minute", 0), 0); j.Key("hour").Num(hour); }
            string weather = q.Q("weather");
            if (!string.IsNullOrEmpty(weather)) { MISC.SET_WEATHER_TYPE(HashOf(weather), true, true, false, 0f, false); j.Key("weather").Str(weather); }
            string pilot = q.Q("autopilot");   // the mod's own mission autopilot (vehicles): gets on the marked wagon, drives to the marker
            if (pilot != null) { MissionObjectives.Autopilot = pilot == "1"; j.Key("autopilot").Bool(MissionObjectives.Autopilot); }
            string god = q.Q("godmode");
            if (god != null) { _devGod = god == "1"; PLAYER.SET_PLAYER_INVINCIBLE(PLAYER.PLAYER_ID(), _devGod); j.Key("godmode").Bool(_devGod); }
            float clear = q.QFloat("clear", 0f);
            if (clear > 0f) { MISC.CLEAR_AREA(me.Position, Math.Min(clear, 200f), 0); j.Key("cleared").Num(Math.Min(clear, 200f)); }
            if (q.Q("clearWanted") == "1")
            {
                int pl = PLAYER.PLAYER_ID();
                LAW.CLEAR_WANTED_SCORE(pl); LAW.CLEAR_BOUNTY(pl); LAW.CLEAR_PLAYER_PAST_CRIMES(pl);
                j.Key("wantedCleared").Bool(true);
            }
            if (q.Q("heal") == "1") { TestBridge.RunCommand("heal", BridgeSnapshot, m => { }, (a, b) => { }); j.Key("healed").Bool(true); }
            Log("dev bridge: env " + string.Join(" ", q.Query.Select(kv => kv.Key + "=" + kv.Value)));
            return Ok(j.End());
        }

        DevBridge.Answer MissionList(string launch)
        {
            if (!MissionProbe.GlobalsOk) return new DevBridge.Answer(503, DevHttp.Error("the script globals don't match this game: no mission list"));
            var offered = MissionProbe.Offered(out int done, out int count);
            var me = Peds.Position(PLAYER.PLAYER_PED_ID());
            var j = new Json().Obj().Key("ok").Bool(true).Key("running").Str(_missionProbe.Running)
                .Key("finished").Num(done).Key("of").Num(count).Key("offered").Arr();
            foreach (var o in offered)
                j.Obj().Key("name").Str(o.name).Key("at").Vec(ToNet(o.at)).Key("dist").Num((o.at - me).Length(), "0").End();
            j.End();
            if (!string.IsNullOrEmpty(launch))
            {
                var pick = offered.FirstOrDefault(o => o.name.Equals(launch, StringComparison.OrdinalIgnoreCase));
                if (pick.name == null) return new DevBridge.Answer(404, DevHttp.Error(launch + " is not offered in this save (see /mission/list)"));
                Log($"dev bridge: travelling to {pick.name}'s start");
                TravelTo(pick.at, pick.name);   // its own start trigger runs once we're there
                j.Key("travelledTo").Str(pick.name);
            }
            return Ok(j.End());
        }
            // ---- Mission replays: the game's own "Replay Mission" (pause menu > Progress), asked for the way the menu does. ----
        // The menu puts the mission's flow record in Global_43890; short_update then starts pause_menu_replay_launcher with
        // it (stack 6006) and sets it back to -1 (decompiled 1491.50 short_update func_291). The launcher backs the story up,
        // fades out, puts Arthur at the start and runs the mission. Cancel Mission on the fail screen brings the story back.
        const string ReplayScript = "pause_menu_replay_launcher";
        const int ReplayRequest = 43890;
        // The death/fail screen (short_update func_2309/func_2313): Global_1935630.f_3 its sticky feed message (0: none),
        // Global_1347343.f_11 the flags its buttons set: 4 = Cancel Mission (refused while 64 is set), 1<<10 = waiting.
        const int FailScreen = 1935630 + 3, FailFlags = 1347343 + 11;
        sealed class Replay
        {
            public readonly string RequestId = Guid.NewGuid().ToString("N");
            public string Name, State = "queued", Error;
            public int Record;
            public long Since;
        }
        Replay _replay, _lastReplay;

        void AddHuntingRabbitState(Json j)
        {
            uint script = MISC.GET_HASH_KEY("hunting1");
            var slots = new ulong[HuntingRabbitStow.HorseSlot - HuntingRabbitStow.FirstSlot + 1];
            if (!ScriptMemory.Check(ScriptMemory.GameDir())) return;
            int thread = ScriptMemory.Read(script, HuntingRabbitStow.FirstSlot, slots);
            if (thread <= 0 || slots[1] != 3) return;
            int horse = (int)slots[HuntingRabbitStow.HorseSlot - HuntingRabbitStow.FirstSlot];
            bool hasHorse = Peds.Exists(horse) && PED._IS_THIS_MODEL_A_HORSE(ENTITY.GET_ENTITY_MODEL(horse));
            j.Key("huntingRabbit").Obj().Key("thread").Num(thread).Key("stage").Num((int)slots[0])
                .Key("scoreTracking").Obj().Key("scoreboard").Bool(Extras.Scoreboard).Key("huntingContest").Bool(Games.Hunting).End();
            if (hasHorse)
            {
                int me = PLAYER.PLAYER_PED_ID();
                int current = PED.IS_PED_ON_MOUNT(me) && RideDouble.With == 0 ? PED.GET_MOUNT(me) : 0;
                j.Key("horse").Vec(ToNet(Peds.Position(horse))).Key("horseHandle").Num(horse)
                    .Key("horseHeading").Num(ENTITY.GET_ENTITY_HEADING(horse), "0.##")
                    .Key("horseWorldId").Num(_owned.IdOf(horse)).Key("horseModel").Num(ENTITY.GET_ENTITY_MODEL(horse))
                    .Key("horseIsStandIn").Bool(_horseStow.StandInMount(me, current) == horse);
            }
            var single = new ulong[1];
            // hunting1's tutorial step, original saddle horse and Hosea in its first companion slot.
            if (ScriptMemory.Read(script, 1406, single) > 0) j.Key("task").Num((int)single[0]);
            if (ScriptMemory.Read(script, 6218, single) > 0 && Peds.Exists((int)single[0])
                && PED._IS_THIS_MODEL_A_HORSE(ENTITY.GET_ENTITY_MODEL((int)single[0])))
                j.Key("saddleHorse").Vec(ToNet(Peds.Position((int)single[0]))).Key("saddleHorseHandle").Num((int)single[0]);
            int hosea = (int)slots[174 - HuntingRabbitStow.FirstSlot];
            if (Peds.Exists(hosea) && ENTITY.GET_ENTITY_MODEL(hosea) == MISC.GET_HASH_KEY("CS_HOSEAMATTHEWS"))
                j.Key("hosea").Vec(ToNet(Peds.Position(hosea)));
            int checkpoint = MissionProbe.GInt(1572864 + 9);
            // hunting1 func_1879 checks Arthur and the Shire in Local_30.f_254[0].
            if (checkpoint == 1 && hasHorse && ScriptMemory.Read(script, 285, single) == thread)
            {
                int volume = (int)single[0];
                if (volume != 0 && VOLUME.DOES_VOLUME_EXIST(volume))
                    j.Key("playerInsideStable").Bool(ENTITY.IS_ENTITY_IN_VOLUME(PLAYER.PLAYER_PED_ID(), volume, true, 0))
                     .Key("horseInsideStable").Bool(ENTITY.IS_ENTITY_IN_VOLUME(horse, volume, true, 0));
            }
            // The stable shop owns this tutorial step (Local_38.f_139).
            if (checkpoint == 2 && ScriptMemory.Read(MISC.GET_HASH_KEY("shop_horse_shop_sp"), 177, single) > 0)
                j.Key("stableTask").Num((int)single[0]).Key("keyboardOpen").Bool(MISC.UPDATE_ONSCREEN_KEYBOARD() == 0);
            // hunting1 task 20 creates the rabbit-area blip in Local_30.f_167.
            if (checkpoint == 4 && ScriptMemory.Read(script, 197, single) == thread)
            {
                int blip = MissionMap.Handle(single[0]);
                if (blip != 0 && MAP.DOES_BLIP_EXIST(blip) && !MAP._IS_BLIP_ATTACHED_TO_ANY_ENTITY(blip))
                    j.Key("areaMarker").Vec(ToNet(MAP.GET_BLIP_COORDS(blip)));
            }
            j.Key("rabbits").Arr();
            for (int i = 0; i < 3; i++)
            {
                int rabbit = HuntingRabbitStow.RabbitAt(slots, i);
                if (!Peds.Exists(rabbit) || ENTITY.GET_ENTITY_MODEL(rabbit) != HuntingRabbitStow.RabbitModel) continue;
                j.Obj().Key("slot").Num(i).Key("handle").Num(rabbit).Key("worldId").Num(_owned.IdOf(rabbit)).Key("position").Vec(ToNet(Peds.Position(rabbit)))
                    .Key("dead").Bool(ENTITY.IS_ENTITY_DEAD(rabbit)).Key("stowed").Bool(hasHorse && HorseStow.Carries(horse, rabbit)).End();
            }
            j.End().End();
        }

        // winter4.c (1491.50), func_804 sets local 398 bit 12 when freight-car guards 02 and 07 are dead.
        void AddWinterFreightState(Json j)
        {
            const int first = 19, ready = 357, flags = 398;
            var slots = new ulong[flags - first + 1];
            uint script = MISC.GET_HASH_KEY("winter4");
            if (!ScriptMemory.Check(ScriptMemory.GameDir())) return;
            int thread = ScriptMemory.Read(script, first, slots);
            if (thread <= 0 || (uint)slots[ready - first] != 1) return;
            uint model = MISC.GET_HASH_KEY("G_M_M_UNICORNWALLGOONS_01");
            j.Key("freightGuards").Obj().Key("thread").Num(thread)
                .Key("cleared").Bool(((uint)slots[flags - first] & (1u << 12)) != 0).Key("guards").Arr();
            foreach (int slot in new[] { 19, 24 })
            {
                int ped = MissionMap.Handle(slots[slot - first]);
                if (!Peds.Exists(ped) || ENTITY.GET_ENTITY_MODEL(ped) != model) continue;
                j.Obj().Key("slot").Num(slot).Key("actor").Num(ped).Key("worldId").Num(_owned.IdOf(ped))
                    .Key("model").Num(model).Key("dead").Bool(ENTITY.IS_ENTITY_DEAD(ped)).End();
            }
            j.End().End();
        }

        // mudtown3_intro.func_37 requests the main mission. short_update.func_20 and func_646
        // select the active candidate and func_647 starts the script. Observe without changing any gate.
        DevBridge.Answer Mud3Handoff()
        {
            if (!MissionProbe.TryMud3Record(out int row, out int record))
                return new DevBridge.Answer(503, DevHttp.Error("MUD3 story record unavailable"));
            uint intro = MISC.GET_HASH_KEY("mudtown3_intro");
            uint main = MISC.GET_HASH_KEY("mudtown3");
            int introThreads = SCRIPTS.GET_NUMBER_OF_THREADS_RUNNING_THE_SCRIPT_WITH_THIS_HASH(intro);
            int mainThreads = SCRIPTS.GET_NUMBER_OF_THREADS_RUNNING_THE_SCRIPT_WITH_THIS_HASH(main);
            int count = MissionProbe.GInt(1898329), slot = -1;
            if (count >= 0 && count <= 15)
                for (int i = 0; i < count; i++)
                    if (MissionProbe.GInt(1898330 + 1 + i) == record) { slot = i; break; }
            var j = new Json().Obj().Key("ok").Bool(true).Key("record").Num(record)
                .Key("stageRecord").Num(MissionProbe.GInt(1572864 + 8))
                .Key("flowState").Num(MissionProbe.GInt(12106 + 1 + 7 * record + 1))
                .Key("introThread").Num(MissionProbe.GInt(row + 16)).Key("introRunning").Bool(introThreads > 0)
                .Key("mainThread").Num(MissionProbe.GInt(row + 7))
                .Key("mainRunning").Bool(mainThreads > 0)
                .Key("mainLoaded").Bool(SCRIPTS.HAS_SCRIPT_LOADED("mudtown3")).Key("launchHeld").Bool(MissionProbe.GInt(row + 71) != 0)
                .Key("gameMode").Num(MissionProbe.GInt(1572887 + 12)).Key("worldFlags").Num(MissionProbe.GInt(22))
                .Key("stageFlags").Num(MissionProbe.GInt(1572864 + 3)).Key("flowFlags").Num(MissionProbe.GInt(1935630))
                .Key("respawnRunning").Bool(SCRIPTS.GET_NUMBER_OF_THREADS_RUNNING_THE_SCRIPT_WITH_THIS_HASH(MISC.GET_HASH_KEY("RESPAWN_DUMP_BODY")) > 0)
                .Key("candidateCount").Num(count).Key("candidateSlot").Num(slot);
            if (slot >= 0)
            {
                int candidate = 1898346 + 1 + 6 * slot;
                j.Key("candidateFlags").Num(MissionProbe.GInt(candidate + 1))
                    .Key("candidateKind").Num(MissionProbe.GInt(candidate + 3)).Key("candidateRow").Num(MissionProbe.GInt(candidate + 4));
            }
            Mud3HandoffProbe.Observe(j, intro, introThreads, main, mainThreads);
            return Ok(j.End());
        }

        DevBridge.Answer MissionStory()
        {
            if (!MissionProbe.GlobalsOk) return new DevBridge.Answer(503, DevHttp.Error("the script globals don't match this game: no mission list"));
            var story = MissionProbe.Story();
            int failMessage = MissionProbe.GInt(FailScreen);
            var j = new Json().Obj().Key("ok").Bool(true).Key("running").Str(_missionProbe.Running)
                .Key("finished").Num(story.Count(m => m.state == 5)).Key("of").Num(story.Count)
                .Key("failScreen").Bool(failMessage != 0).Key("supportsReplayRequestId").Bool(true);
            if (failMessage != 0)
            {
                const int stage = 1572864, fail = 1347343;
                int flags = MissionProbe.GInt(FailFlags), source = MissionProbe.GInt(stage + 9), next = MissionProbe.GInt(stage + 10);
                j.Key("failRecord").Num(MissionProbe.GInt(fail + 2)).Key("failChoices").Obj().Key("message").Num(failMessage)
                    .Key("skip").Bool((flags & 8) != 0).Key("nextCheckpoint").Num(next).End();
                // short_update func_1067/2313: the choice menu is active only in fail state 2, before a selection.
                // pause_menu_replay_launcher sets stage.f_3 bit 15 for the duration of its replay.
                var replay = _lastReplay;
                if (Connected && _link.IAmHost && _link.Roster.Count == 2 && _party.IsHosting && _party.Id != 0
                    && _party.Members.Count == 1 && _link.Roster.Any(p => p.Id != _link.HostId && _party.Members.Contains(p.Id))
                    && replay != null && _replay == null && replay.State == "running" && replay.Error == null
                    && (_missionProbe.Running == null || _missionProbe.Running == replay.Name)
                    && (MissionProbe.GInt(stage + 3) & (1 << 15)) != 0 && MissionProbe.GInt(fail) == 2
                    && MissionProbe.GInt(stage + 8) == replay.Record && MissionProbe.GInt(fail + 2) == replay.Record
                    && (flags & (8 | 38)) == 8 && source >= 0 && next > source && next < 26
                    && story.Any(m => m.kind == 1 && m.record == replay.Record && m.name == replay.Name))
                    j.Key("replaySkip").Obj().Key("mission").Str(replay.Name).Key("record").Num(replay.Record)
                     .Key("message").Num(failMessage).Key("source").Num(source).Key("next").Num(next)
                     .Key("party").Num(_party.Id).Key("host").Num(_link.HostId).Key("guest").Num(_party.Members.First()).End();
            }
            j.Key("missions").Arr();
            foreach (var m in story)
                j.Obj().Key("name").Str(m.name).Key("record").Num(m.record).Key("state").Num(m.state).Key("done").Bool(m.state == 5)
                 .Key("replayable").Bool(m.kind == 1 && m.state == 5).Key("offered").Bool(m.offered).End();
            j.End();
            var r = _replay ?? _lastReplay;
            if (_missionProbe.Running == "hunting1") AddHuntingRabbitState(j);
            if (_missionProbe.Running == "winter2") Winter2ReturnRide.Describe(j, _owned);
            if (_missionProbe.Running == "winter4") AddWinterFreightState(j);
            if (_missionProbe.Running == "mudtown2") _owned.Brawl.Describe(j, _owned);
            if (r != null)
                j.Key("replay").Obj().Key("name").Str(r.Name).Key("record").Num(r.Record).Key("requestId").Str(r.RequestId).Key("state").Str(r.State)
                 .Key("error").Str(r.Error).Key("launcherRunning").Bool(LauncherRunning()).End();
            return Ok(j.End());
        }

        static bool LauncherRunning() => SCRIPTS.GET_NUMBER_OF_THREADS_RUNNING_THE_SCRIPT_WITH_THIS_HASH(MISC.GET_HASH_KEY(ReplayScript)) > 0;

        DevBridge.Answer MissionReplay(DevRequest q)
        {
            if (!MissionProbe.GlobalsOk) return new DevBridge.Answer(503, DevHttp.Error("the script globals don't match this game"));
            if (_missionProbe.Running != null) return new DevBridge.Answer(409, DevHttp.Error("a story mission is running: " + _missionProbe.Running));
            if (_replay != null || LauncherRunning() || MissionProbe.GInt(ReplayRequest) > 0) return new DevBridge.Answer(409, DevHttp.Error("a replay is already starting"));
            if (HostWorld.Swapping || _hostWorld?.InHostStory == true) return new DevBridge.Answer(409, DevHttp.Error("in (or swapping to) the host's world"));
            string name = q.Q("name", "");
            var m = MissionProbe.Story().FirstOrDefault(x => x.name.Equals(name, StringComparison.OrdinalIgnoreCase)
                                                           || x.record.ToString(CultureInfo.InvariantCulture) == q.Q("record", "-"));
            if (m.name == null) return new DevBridge.Answer(404, DevHttp.Error("no such story mission (see /mission/story): " + name));
            if (m.kind != 1) return new DevBridge.Answer(409, DevHttp.Error(m.name + " is not a mission the replay launcher takes"));
            if (m.state != 5) return new DevBridge.Answer(409, DevHttp.Error(m.name + " isn't finished in this save: only finished missions can be replayed"));
            SetGlobal(ReplayRequest, m.record);
            _replay = new Replay { Name = m.name, Record = m.record, Since = Environment.TickCount };
            Log($"dev bridge: replay of {m.name} asked for (flow record {m.record}, as the pause menu does)");
            return Ok(new Json().Obj().Key("ok").Bool(true).Key("replaying").Str(m.name).Key("record").Num(m.record)
                .Key("requestId").Str(_replay.RequestId).End());
        }

        void ReplayTick(long now)
        {
            var r = _replay;
            int age = Environment.TickCount - (int)r.Since;
            if (r.State == "queued")
            {
                if (MissionProbe.GInt(ReplayRequest) > 0)
                {
                    if (age > 15000) { SetGlobal(ReplayRequest, -1); EndReplay("short_update didn't take the request in 15 s (taken back)"); }
                    return;
                }
                r.State = "started"; r.Since = Environment.TickCount;
                Log($"dev bridge: replay launcher taken up for {r.Name}");
                return;
            }
            if (_missionProbe.Running != null) { r.State = "running"; Log($"dev bridge: replay of {r.Name}: mission script {_missionProbe.Running} running"); EndReplay(null); }
            else if (!LauncherRunning() && age > 5000) EndReplay("the launcher ended without starting the mission");
            else if (age > 90000) EndReplay("no mission script 90 s after the launcher started");
        }

        void EndReplay(string error)
        {
            if (error != null) { _replay.State = "failed"; _replay.Error = error; Log("dev bridge: replay of " + _replay.Name + " failed: " + error); }
            _lastReplay = _replay;
            _replay = null;
        }

        // The two fail-screen button handlers in short_update, followed by their shared fade and dismissal.
        // The native mission script owns the subsequent load and restoration of the checkpoint.
        DevBridge.Answer ChooseFailAction(bool retry)
        {
            if (!MissionProbe.GlobalsOk) return new DevBridge.Answer(503, DevHttp.Error("the script globals don't match this game"));
            int msg = MissionProbe.GInt(FailScreen), flags = MissionProbe.GInt(FailFlags);
            if (msg == 0) return new DevBridge.Answer(409, DevHttp.Error("no fail screen up"));
            if (retry)
            {
                if ((_link != null && Connected && !_link.IAmHost) || _missionProbe.Running == null
                    || MissionProbe.GInt(1572864 + 9) < 0)
                    return new DevBridge.Answer(409, DevHttp.Error("no active host story checkpoint"));
                const int attempt = 1572864 + 12;
                SetGlobal(attempt, MissionProbe.GInt(attempt) + 1);
            }
            else if ((flags & 64) != 0) return new DevBridge.Answer(409, DevHttp.Error("this fail screen offers no Cancel Mission"));
            SetGlobal(FailFlags, (flags | (retry ? 2 : 4)) & ~(1 << 10));
            CAM.DO_SCREEN_FADE_OUT(0);
            UISTICKYFEED._UI_STICKY_FEED_CLEAR_MESSAGE(msg);
            SetGlobal(FailScreen, 0);
            Log($"dev bridge: fail screen: {(retry ? "Retry Checkpoint" : "Cancel Mission")} (flags {flags:X} -> {MissionProbe.GInt(FailFlags):X})");
            return Ok(new Json().Obj().Key("ok").Bool(true).Key(retry ? "retryRequested" : "cancelled").Str(_missionProbe.Running).End());
        }

        static unsafe void SetGlobal(int global, int value)
        {
            var p = (int*)Game.GetGlobalPtr(global).MemoryAddress;
            if (p != null) *p = value;
        }
    }
}
