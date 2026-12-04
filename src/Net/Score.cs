// The scoreboard's wire format and rules (0.9.0), pure so the tests can run them.
// NoticeKind.Score texts, first token the verb:
//   kill <human|animal> <model>   one line per kill (\n between, 20 at most), from the game that runs the
//                                 area (its owner, the only one that sees the real death) to the player who killed
//   stats <key=n ...>             Stats.Write of the sender's counters, broadcast every 5 s when they changed
using System;
using System.Collections.Generic;
using System.Linq;

namespace RDR2Coop.Net
{
    // A missing scan result alone does not mean a corpse disappeared. The game may stream it back into range.
    public sealed class ScoredCorpses
    {
        readonly Dictionary<int, (uint model, long aliveSince)> _judged = new Dictionary<int, (uint, long)>();
        public bool AlreadyScored(int handle) => _judged.ContainsKey(handle);

        public bool Take(int handle, uint model, byte killer, bool awaitingGuest)
        {
            if (killer == 0 || awaitingGuest || (_judged.TryGetValue(handle, out var seen) && seen.model == model)) return false;
            _judged[handle] = (model, -1);
            return true;
        }

        public void Prune(Func<int, uint, bool> sameEntity, Func<int, bool> dead, long now)
        {
            foreach (var pair in _judged.ToArray())
            {
                var seen = pair.Value;
                if (!sameEntity(pair.Key, seen.model)) _judged.Remove(pair.Key);
                else if (dead(pair.Key))
                {
                    if (seen.aliveSince >= 0) _judged[pair.Key] = (seen.model, -1);
                }
                else if (CopyHealth.CorpseStaysDown(ref seen.aliveSince, now)) _judged[pair.Key] = seen;
                else _judged.Remove(pair.Key);
            }
        }
        public void Clear() => _judged.Clear();
    }

    public static class Score
    {
        public const int MaxKills = 20;   // kills credited by one notice (a stick of dynamite's worth)

        public static string KillLine(bool human, uint model) => "kill " + (human ? "human" : "animal") + " " + model;
        // Older clients understand the first line and ignore the associated shot identity.
        public static string AnimalKill(uint model, uint seq, ushort id) => KillLine(false, model) + "\nshot " + KillReceipt.Write(seq, id);

        /// <summary>The kills in a notice; a line that isn't one is dropped, 20 at most.</summary>
        public static List<(bool human, uint model)> ParseKills(string text, bool native = true, Func<uint, ushort, uint, bool> matchShot = null)
        {
            var kills = new List<(bool, uint)>();
            var lines = (text ?? "").Split('\n');
            for (int i = 0; i < lines.Length; i++)
            {
                var p = lines[i].Split(' ');
                if (p.Length != 3 || p[0] != "kill" || (p[1] != "human" && p[1] != "animal") || !uint.TryParse(p[2], out uint model)) continue;
                if (i + 1 < lines.Length && (lines[i + 1] == "shot" || lines[i + 1].StartsWith("shot ", StringComparison.Ordinal)))
                {
                    string tag = lines[++i];
                    if (tag.Length < 5 || p[1] != "animal" || !KillReceipt.Read(tag.Substring(5), out uint seq, out ushort id)
                        || matchShot == null || !matchShot(seq, id, model)) continue;
                }
                else if (!native) continue;
                kills.Add((p[1] == "human", model));
                if (kills.Count == MaxKills) break;
            }
            return kills;
        }

        public static string StatsLine(IDictionary<string, int> stats) => "stats " + Stats.Write(stats);

        /// <summary>A "stats" notice's counters, or null for any other text.</summary>
        public static Dictionary<string, int> ParseStats(string text) =>
            text != null && text.StartsWith("stats ", StringComparison.Ordinal) ? Stats.Parse(text.Substring(6)) : null;

        /// <summary>Only the game that runs the area we're in may credit us with kills; our own we count ourselves.</summary>
        public static bool MayCredit(byte from, byte owner, byte me) => owner != 0 && from == owner && from != me;

        /// <summary>The panel: a title, a header and one line per player, ours first. Tones: 3 title, 2 header, 1 you, 0 others.</summary>
        public static List<(string text, int tone)> Lines(IEnumerable<(byte id, string name)> players, byte me, Func<byte, IDictionary<string, int>> statsOf)
        {
            var lines = new List<(string, int)> { ("Scoreboard", 3), ("kills people/animals | down | revived | won/lost | wins race/duel/shoot/hunt", 2) };
            foreach (var p in players.OrderBy(p => p.id != me))
            {
                var s = statsOf(p.id);
                string name = (p.name ?? "?").Length > 16 ? p.name.Substring(0, 16) : p.name ?? "?";
                lines.Add((s == null ? name + ": no stats yet" :
                    $"{name}: {N(s, "kills.human")}/{N(s, "kills.animal")} | {N(s, "downs")} | {N(s, "revives")} | {Dollars(N(s, "money.won"))}/{Dollars(N(s, "money.lost"))}" +
                    $" | {N(s, "race.wins")}/{N(s, "duel.wins")}/{N(s, "shoot.wins")}/{N(s, "hunt.wins")}", p.id == me ? 1 : 0));
            }
            return lines;
        }

        static int N(IDictionary<string, int> s, string key) => s.TryGetValue(key, out int v) ? v : 0;
        static string Dollars(int cents) => "$" + cents / 100 + "." + (cents % 100).ToString("00");
    }
}
