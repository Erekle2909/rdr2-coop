// File-driven command bridge for automated in-game testing: inactive unless scripts\RDR2Coop.cmd exists
// (a single throttled File.Exists check every 500 ms for normal play). Reads newline-separated commands,
// deletes the command file, and executes them safely on the main script tick.
using System;
using System.Collections.Generic;
using System.Globalization;
using System.IO;
using System.Text;
using RDR2;
using RDR2.Math;
using RDR2.Native;
using RDR2Coop.Net;

namespace RDR2Coop.Mod
{
    sealed class TestBridge
    {
        const int PollEveryMs = 500;
        const int StageCheckpointGlobal = 1572864 + 9;
        static readonly string CmdPath = Path.Combine("scripts", "RDR2Coop.cmd");
        static readonly string StatusPath = Path.Combine("scripts", "RDR2Coop.status.json");

        long _nextPollMs;
        DevHttpBridge _http;

        public void Configure(bool enable)
        {
            Close();
            if (!enable) return;
            try { _http = DevHttpBridge.Start(); }
            catch (Exception e) { CoopScript.Log("dev bridge: listener could not start: " + e.Message); }
        }

        public void Close()
        {
            _http?.Dispose();
            _http = null;
            DevActions.Close();
        }

        /// <summary>bump: hurts the copies of the owner's people a little, with no one to blame (a knock, a short
        /// fall), as the local game does in a fight. Set by CoopScript; returns a line for the log.</summary>
        public static Func<int, string> BumpCopies;
        /// <summary>down: puts our player down as a hit would (set by CoopScript).</summary>
        public static Action<string> GoDown;
        /// <summary>handback &lt;s&gt;: until this Environment.TickCount, our controls are handed back every frame, as some
        /// mission scripts do (DownState must keep a downed player down without fighting it each frame).</summary>
        public static int HandBackUntil;
        /// <summary>fakemission &lt;name|off&gt;: MissionProbe reports this story mission as running (it does not really
        /// run, so a guest's attempts to end it are seen to fail: the 3-tries cap). fakemission done: the script
        /// stops and the save is taken to have finished it, as a mission complete card needs.</summary>
        public static string FakeMission;
        public static string FakeDone;

        public sealed class Snapshot
        {
            public string Mission;
            public string DialogueRoot;
            public int DialogueLine;
            public IList<Vec3> Objectives;
            public string ObjectiveText;
            public bool CutsceneActive;
            public string CutsceneName;
            public int PlayerCount;
            public string Role;
            public string HostWorldState;
            public MissionCompanion Companions;
            public TeamSupport Support;
            public PosseJobs Jobs;
            public OwnedWorld Owned;
            public bool IsDown;
        }

        public void Tick(long now, Func<Snapshot> getSnapshot, Action<string> goToMission, Action<Vector3, string> travelTo,
                         Func<DevHttpRequest, DevHttpReply> developerQuery)
        {
            _http?.Pump(request => request.Path == "/state" ? new DevHttpReply(200, FormatStatus(getSnapshot(), true)) : developerQuery(request));
            if (now < _nextPollMs) return;
            _nextPollMs = now + PollEveryMs;
            if (!File.Exists(CmdPath)) return;

            string[] lines;
            try
            {
                lines = File.ReadAllLines(CmdPath);
                File.Delete(CmdPath);
            }
            catch (Exception)
            {
                return;   // writer may still hold the file; retry next poll
            }

            foreach (string raw in lines)
            {
                string line = raw?.Trim();
                if (string.IsNullOrEmpty(line) || line.StartsWith("#")) continue;
                try { RunCommand(line, getSnapshot, goToMission, travelTo); }
                catch (Exception e) { CoopScript.Log($"test bridge: '{line}' failed: {e.Message}"); }
            }
        }

        internal static void RunCommand(string line, Func<Snapshot> getSnapshot, Action<string> goToMission, Action<Vector3, string> travelTo)
        {
            var parts = line.Split(new[] { ' ', '\t' }, StringSplitOptions.RemoveEmptyEntries);
            if (parts.Length == 0) return;
            string verb = parts[0].ToLowerInvariant();
            switch (verb)
            {
                case "status":
                    WriteStatus(getSnapshot());
                    break;
                case "goto":
                    if (parts.Length >= 2)
                    {
                        CoopScript.Log($"test bridge: goto {parts[1]}");
                        goToMission(parts[1]);
                    }
                    break;
                case "tp":
                    if (parts.Length >= 4
                        && float.TryParse(parts[1], NumberStyles.Float, CultureInfo.InvariantCulture, out float x)
                        && float.TryParse(parts[2], NumberStyles.Float, CultureInfo.InvariantCulture, out float y)
                        && float.TryParse(parts[3], NumberStyles.Float, CultureInfo.InvariantCulture, out float z))
                    {
                        CoopScript.Log($"test bridge: tp {x:0.##} {y:0.##} {z:0.##}");
                        travelTo(new Vector3(x, y, z), $"{x:0},{y:0},{z:0}");
                    }
                    break;
                case "heal":
                    Heal();
                    break;
                case "bump":   // bump [damage]: each live copy of the owner's people takes this much, from nobody
                    {
                        int dmg = 50;
                        if (parts.Length >= 2) int.TryParse(parts[1], out dmg);
                        CoopScript.Log($"test bridge: bump {dmg}: " + (BumpCopies?.Invoke(dmg) ?? "no copies here"));
                    }
                    break;
                case "ride":   // ride: the RideDouble key (behind a partner on their horse, into their wagon, or off again)
                    RideDouble.TestPress = true;
                    CoopScript.Log("test bridge: ride");
                    break;
                case "out":   // out: out of any vehicle or off any horse at once, on foot where we are
                    {
                        int me = PLAYER.PLAYER_PED_ID();
                        TASK.CLEAR_PED_TASKS_IMMEDIATELY(me, false, true);
                        CoopScript.Log($"test bridge: out (in a vehicle {PED.IS_PED_IN_ANY_VEHICLE(me, false)}, on a mount {PED.IS_PED_ON_MOUNT(me)})");
                    }
                    break;
                case "vehicle":   // vehicle <model>: one parked 7 m ahead of us (a wagon for the partner bot's "driver" mode)
                    if (parts.Length >= 2) SpawnVehicle(parts[1]);
                    break;
                case "down":   // down: our player goes down (a partner can revive; up when no fight is near for 10 s)
                    CoopScript.Log("test bridge: down");
                    GoDown?.Invoke("test bridge");
                    break;
                case "handback":   // handback [seconds]: our controls handed back every frame for this long, like a mission script
                    {
                        int secs = 6;
                        if (parts.Length >= 2) int.TryParse(parts[1], out secs);
                        HandBackUntil = Environment.TickCount + secs * 1000;
                        CoopScript.Log($"test bridge: handback {secs} s");
                    }
                    break;
                case "fakemission":   // fakemission <script name|done|off>: running here, or finished
                    if (parts.Length >= 2 && parts[1].Equals("done", StringComparison.OrdinalIgnoreCase)) { FakeDone = FakeMission; FakeMission = null; }
                    else if (parts.Length >= 2 && !parts[1].Equals("off", StringComparison.OrdinalIgnoreCase)) { FakeMission = parts[1]; FakeDone = null; }
                    else { FakeMission = null; FakeDone = null; }
                    CoopScript.Log($"test bridge: fakemission {(FakeMission != null ? FakeMission : FakeDone != null ? "done " + FakeDone : "off")}");
                    break;
                case "menu":   // menu <label start>: what Enter on that co-op menu row does
                    {
                        string want = line.Substring(parts[0].Length).Trim();
                        foreach (var row in ServerBrowser.Extras)
                        {
                            string label = null;
                            try { label = row.Label(); } catch (Exception) { }
                            if (label == null || want.Length == 0 || !label.StartsWith(want, StringComparison.OrdinalIgnoreCase)) continue;
                            CoopScript.Log($"test bridge: menu '{label}'");
                            row.Act();
                            return;
                        }
                        CoopScript.Log($"test bridge: no menu row starts with '{want}'");
                    }
                    break;
                default:
                    CoopScript.Log($"test bridge: unknown command '{verb}'");
                    break;
            }
        }

        static void SpawnVehicle(string name)
        {
            var me = Game.Player.Character;
            if (me == null || !me.Exists()) return;
            uint model = MISC.GET_HASH_KEY(name);
            if (!STREAMING.IS_MODEL_A_VEHICLE(model)) { CoopScript.Log($"test bridge: vehicle '{name}' is no vehicle model"); return; }
            if (!Peds.Load(model)) { CoopScript.Log($"test bridge: vehicle {name} won't load"); return; }
            var at = me.Position + me.ForwardVector * 7f;
            int veh = VEHICLE.CREATE_VEHICLE(model, at, me.Heading + 90f, false, false, false, false);
            STREAMING.SET_MODEL_AS_NO_LONGER_NEEDED(model);
            CoopScript.Log($"test bridge: vehicle {name} -> {veh}");
        }

        static void Heal()
        {
            var me = Game.Player.Character;
            if (me == null || !me.Exists()) return;
            int ped = me.Handle;
            int player = PLAYER.PLAYER_ID();
            ENTITY.SET_ENTITY_HEALTH(ped, Math.Max(1, me.MaxHealth), 0);
            ATTRIBUTE._SET_ATTRIBUTE_CORE_VALUE(ped, 0, 100);   // Health core
            ATTRIBUTE._SET_ATTRIBUTE_CORE_VALUE(ped, 1, 100);   // Stamina core
            ATTRIBUTE._SET_ATTRIBUTE_CORE_VALUE(ped, 2, 100);   // Dead Eye core
            PLAYER.RESTORE_PLAYER_STAMINA(player, 100f);
            PLAYER._SPECIAL_ABILITY_RESTORE_OUTER_RING(player, 100f);
            CoopScript.Log("test bridge: healed player");
        }

        static string FormatStatus(Snapshot s, bool developer = false)
        {
            var me = Game.Player.Character;
            bool hasMe = me != null && me.Exists();
            Vector3 pos = hasMe ? me.Position : Vector3.Zero;
            int checkpoint = MissionProbe.GlobalsOk ? MissionProbe.GInt(StageCheckpointGlobal) : -1;
            var goals = s.Objectives ?? Array.Empty<Vec3>();

            var sb = new StringBuilder(512);
            sb.Append("{\n");
            sb.Append("  \"utc\": ").Append(JsonStr(DateTime.UtcNow.ToString("o", CultureInfo.InvariantCulture))).Append(",\n");
            sb.Append("  \"mission\": ").Append(JsonStr(s.Mission)).Append(",\n");
            sb.Append("  \"checkpoint\": ").Append(checkpoint.ToString(CultureInfo.InvariantCulture)).Append(",\n");
            sb.Append("  \"isStoryMission\": ").Append(MissionProbe.StoryMission ? "true" : "false").Append(",\n");
            sb.Append("  \"dialogue\": { \"root\": ").Append(JsonStr(s.DialogueRoot)).Append(", \"line\": ")
              .Append((s.DialogueRoot != null ? s.DialogueLine : -1).ToString(CultureInfo.InvariantCulture)).Append(" },\n");
            sb.Append("  \"objectives\": { \"count\": ").Append(goals.Count.ToString(CultureInfo.InvariantCulture)).Append(", \"coords\": [");
            for (int i = 0; i < goals.Count; i++)
            {
                if (i > 0) sb.Append(", ");
                sb.Append('[')
                  .Append(goals[i].X.ToString("0.###", CultureInfo.InvariantCulture)).Append(", ")
                  .Append(goals[i].Y.ToString("0.###", CultureInfo.InvariantCulture)).Append(", ")
                  .Append(goals[i].Z.ToString("0.###", CultureInfo.InvariantCulture)).Append(']');
            }
            sb.Append("] },\n");
            if (developer) sb.Append("  \"objectiveText\": ").Append(JsonStr(s.ObjectiveText ?? "")).Append(",\n");
            if (developer && s.Support != null)
            {
                sb.Append("  \"support\": {\"phase\":").Append(JsonStr(s.Support.Phase))
                    .Append(",\"partner\":").Append(s.Support.PartnerId)
                    .Append(",\"elapsedMs\":").Append(s.Support.ElapsedMs)
                    .Append(",\"animating\":").Append(s.Support.Animating ? "true" : "false")
                    .Append(",\"tonics\":").Append(hasMe ? SupportInventory.Count(SupportItem.Tonic).ToString(CultureInfo.InvariantCulture) : "null")
                    .Append(",\"revolverAmmo\":").Append(hasMe ? SupportInventory.Count(SupportItem.Ammo).ToString(CultureInfo.InvariantCulture) : "null")
                    .Append(",\"lastCompletedMs\":").Append(s.Support.LastCompletedMs).Append("},\n");
            }
            if (developer && s.Jobs != null) AppendJob(sb, s.Jobs, s.Owned);
            if (developer && s.Companions != null)
            {
                var role = s.Companions;
                sb.Append("  \"appearance\": {\"state\":").Append(JsonStr(role.GuestAppearanceStatus))
                    .Append(",\"player\":").Append(hasMe ? me.Handle : 0)
                    .Append(",\"playerModel\":").Append(hasMe ? ENTITY.GET_ENTITY_MODEL(me.Handle) : 0u)
                    .Append(",\"health\":").Append(hasMe ? ENTITY.GET_ENTITY_HEALTH(me.Handle) : 0)
                    .Append(",\"weapon\":").Append(hasMe ? Peds.CurrentWeapon(me.Handle) : 0u)
                    .Append(",\"roleModel\":").Append(role.GuestAppearanceModel)
                    .Append(",\"head\":").Append(role.GuestAppearanceHead)
                    .Append(",\"sourceHead\":").Append(role.GuestAppearanceSourceHead)
                    .Append(",\"originalHead\":").Append(role.GuestAppearanceOriginalHead)
                    .Append(",\"originalLook\":").Append(role.GuestAppearanceOriginalLook)
                    .Append(",\"look\":").Append(role.GuestAppearanceLook).Append("},\n");
            }
            sb.Append("  \"cutscene\": { \"active\": ").Append(s.CutsceneActive ? "true" : "false")
              .Append(", \"name\": ").Append(JsonStr(s.CutsceneName)).Append(" },\n");
            sb.Append("  \"playerCount\": ").Append(s.PlayerCount.ToString(CultureInfo.InvariantCulture)).Append(",\n");
            sb.Append("  \"role\": ").Append(JsonStr(s.Role)).Append(",\n");
            sb.Append("  \"hostWorld\": ").Append(JsonStr(s.HostWorldState)).Append(",\n");
            sb.Append("  \"down\": ").Append(s.IsDown ? "true" : "false").Append(",\n");
            sb.Append("  \"bounty\": ").Append(LAW.GET_BOUNTY(PLAYER.PLAYER_ID()).ToString(CultureInfo.InvariantCulture)).Append(",\n");
            sb.Append("  \"pos\": ");
            if (hasMe)
            {
                sb.Append('[')
                  .Append(pos.X.ToString("0.###", CultureInfo.InvariantCulture)).Append(", ")
                  .Append(pos.Y.ToString("0.###", CultureInfo.InvariantCulture)).Append(", ")
                  .Append(pos.Z.ToString("0.###", CultureInfo.InvariantCulture)).Append("]\n");
            }
            else sb.Append("null\n");
            sb.Append("}\n");
            return sb.ToString();
        }

        static void AppendJob(StringBuilder sb, PosseJobs jobs, OwnedWorld owned)
        {
            var job = jobs.Book;
            sb.Append("  \"job\": {\"id\":").Append(job.Id)
                .Append(",\"stage\":").Append(JsonStr(job.Stage.ToString()))
                .Append(",\"kind\":").Append(JsonStr(job.Kind.ToString()))
                .Append(",\"campName\":").Append(JsonStr(jobs.CampName))
                .Append(",\"dropName\":").Append(JsonStr(jobs.DropName))
                .Append(",\"camp\":").Append(Point(job.Camp)).Append(",\"drop\":").Append(Point(job.Drop))
                .Append(",\"total\":").Append(job.Total).Append(",\"remaining\":").Append(job.Remaining)
                .Append(",\"target\":").Append(jobs.TargetHandle).Append(",\"targetNetId\":").Append(jobs.TargetNetId)
                .Append(",\"rewardCount\":").Append(jobs.RewardCount).Append(",\"rewardTotalCents\":").Append(jobs.RewardTotalCents)
                .Append(",\"actors\":[");
            bool first = true;
            foreach (int actor in jobs.Actors)
            {
                if (!first) sb.Append(',');
                first = false;
                sb.Append("{\"handle\":").Append(actor).Append(",\"netId\":").Append(owned?.IdOf(actor) ?? 0).Append('}');
            }
            sb.Append("]},\n");
        }

        static string Point(Vec3 v) => FormattableString.Invariant($"[{v.X:0.###},{v.Y:0.###},{v.Z:0.###}]");

        static void WriteStatus(Snapshot s)
        {
            string tmp = StatusPath + ".tmp";
            File.WriteAllText(tmp, FormatStatus(s), new UTF8Encoding(false));
            File.Copy(tmp, StatusPath, true);
            try { File.Delete(tmp); } catch (Exception) { }
        }

        internal static string JsonStr(string v)
        {
            if (v == null) return "null";
            var sb = new StringBuilder(v.Length + 2);
            sb.Append('"');
            foreach (char c in v)
            {
                switch (c)
                {
                    case '"': sb.Append("\\\""); break;
                    case '\\': sb.Append("\\\\"); break;
                    case '\n': sb.Append("\\n"); break;
                    case '\r': sb.Append("\\r"); break;
                    case '\t': sb.Append("\\t"); break;
                    default:
                        if (c < 0x20) sb.Append("\\u").Append(((int)c).ToString("x4", CultureInfo.InvariantCulture));
                        else sb.Append(c);
                        break;
                }
            }
            sb.Append('"');
            return sb.ToString();
        }
    }
}
