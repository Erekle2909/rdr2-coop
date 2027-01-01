// What the game was doing when it was last seen running, kept in a small file (Mod/LastRunLog.cs) and written to the log
// at the next start. A game that crashes takes the reason with it: the log just stops, and a report like "FFFFFFFF in the
// Valentine mission" (issue #32) can't be told from a normal quit. Nothing tells the mod that the game is closing, so a
// quit is a guess: it goes through the pause menu. No names or addresses in here. Pure, so the tests can run it.
using System;
using System.Collections.Generic;
using System.Globalization;

namespace RDR2Coop.Net
{
    public sealed class LastRun
    {
        /// <summary>The file is written again this often even when nothing changed: how exact the "last seen" time is.</summary>
        public const int EveryMs = 5000;

        public string Version = "", Process = "", Mission = "", Scene = "", Role = "";
        public DateTime Seen;
        public int Players, People, Vehicles;
        public bool Menu, Loading;

        /// <summary>What makes a new write worthwhile at once: not the counts, which change all the time.</summary>
        public string Key => string.Join("|", Mission, Scene, Role, Players.ToString(CultureInfo.InvariantCulture), Menu ? "1" : "0", Loading ? "1" : "0");

        public string Write()
        {
            return string.Join("\n", "version=" + Clean(Version), "process=" + Clean(Process),
                "seen=" + Seen.ToString("yyyy-MM-dd HH:mm:ss", CultureInfo.InvariantCulture),
                "mission=" + Clean(Mission), "scene=" + Clean(Scene), "role=" + Clean(Role),
                "players=" + Players.ToString(CultureInfo.InvariantCulture), "people=" + People.ToString(CultureInfo.InvariantCulture),
                "vehicles=" + Vehicles.ToString(CultureInfo.InvariantCulture), "menu=" + (Menu ? "1" : "0"), "loading=" + (Loading ? "1" : "0"), "end=1") + "\n";
        }

        /// <summary>Null when the text isn't whole (the game went down while it was being written) or isn't ours.</summary>
        public static LastRun Read(string text)
        {
            var v = new Dictionary<string, string>();
            foreach (var line in (text ?? "").Split('\n'))
            {
                int eq = line.IndexOf('=');
                if (eq > 0) v[line.Substring(0, eq)] = line.Substring(eq + 1).Trim();
            }
            string Get(string k) => v.TryGetValue(k, out var s) ? s : "";
            int Num(string k) => int.TryParse(Get(k), NumberStyles.None, CultureInfo.InvariantCulture, out int n) ? n : 0;
            if (Get("end") != "1" || !DateTime.TryParseExact(Get("seen"), "yyyy-MM-dd HH:mm:ss", CultureInfo.InvariantCulture, DateTimeStyles.None, out var seen)) return null;
            return new LastRun { Version = Get("version"), Process = Get("process"), Seen = seen, Mission = Get("mission"), Scene = Get("scene"), Role = Get("role"),
                                 Players = Num("players"), People = Num("people"), Vehicles = Num("vehicles"), Menu = Get("menu") == "1", Loading = Get("loading") == "1" };
        }

        /// <summary>The log line for the next start, or null when there is nothing to say: the same game process is still
        /// running (only the mod was reloaded).</summary>
        public string Describe(string processNow)
        {
            if (Process == processNow) return null;
            string where = (Mission.Length > 0 ? "story mission " + Mission : "no story mission") + (Scene.Length > 0 ? ", cutscene " + Scene : "") + (Loading ? ", on a loading screen" : "");
            return "last session: " + (Menu ? "closed from the pause menu (looks like a normal quit)" : "stopped without the pause menu open (a crash, or the game was closed from outside)")
                 + $"; last seen {Seen.ToString("yyyy-MM-dd HH:mm:ss", CultureInfo.InvariantCulture)}, {where}, {(Role.Length > 0 ? Role : "not connected")}"
                 + $", {Players} player(s), {People} copied people, {Vehicles} copied vehicles, mod {Version}";
        }

        static string Clean(string s) => (s ?? "").Replace("\r", " ").Replace("\n", " ");
    }
}
