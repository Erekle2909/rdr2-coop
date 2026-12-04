// Fighting as a posse (0.9.0-beta.20; game side: src/Mod/PosseCombat.cs, run by the game that owns the area).
//
// Shared fire ([Gameplay] SplitAggro): story scripts and the game's own combat AI aim at the one player they know,
// so every enemy in a fight shot at the host while the guests' stand-ins stood by untouched ("like a ghost").
// Once a fight is on, enemies around a heavily targeted player share their attacks with nearby partners.
// Nobody is taken from a fight he just got: a choice holds HoldMs. A guest who
// goes down (or plays a mission companion, which draws its own fire) is given nobody, and his enemies go back to
// the host.
//
// Posse difficulty ([Gameplay] PosseDifficulty, off unless asked for): story fights are made for one man; with
// partners who revive each other they are no contest. With it on, the owner's enemies shoot straighter and hit
// harder for each partner in the area, up to three partners.
using System;
using System.Collections.Generic;
using System.Linq;

namespace RDR2Coop.Net
{
    public struct AggroEnemy
    {
        public int Key;          // the owner's handle
        public Vec3 Position;
        public byte Target;      // who it fights now: a player id, or AggroSplit.Other (someone else, nobody we know)
        public bool Shared;      // an enemy of the whole posse (a mission's, a gang's). False: a quarrel of one player's
                                 // (a person he taunted): never moved
    }

    public struct AggroPlayer
    {
        public byte Id;
        public Vec3 Position;
        public bool CanFight;    // not down, dead, in a cutscene, or playing a mission companion
    }

    public sealed class AggroSplit
    {
        public const byte Other = 255;
        public const int HoldMs = 8000;
        public const float NearerBy = 0.75f;   // a guest within 75% of the host's distance is "clearly nearer"
        public const float MaxGuestDistance = 60f;

        readonly Dictionary<int, (long At, byte Target)> _choices = new Dictionary<int, (long, byte)>();

        // The combat native can briefly lose the pair as a new TASK_COMBAT_PED starts.
        // Only accept the exact target we assigned if the game also names it as the current target.
        public bool RecentAssignment(int enemy, byte currentTarget, long now) =>
            _choices.TryGetValue(enemy, out var choice) && choice.Target == currentTarget && now - choice.At < HoldMs;

        /// <summary>Which enemies should fight someone else now: (enemy, player id). host: the owner's own id.
        /// Only enemies fighting a player already are moved (stealth and calm people stay as they are).</summary>
        public List<KeyValuePair<int, byte>> Plan(IList<AggroEnemy> enemies, IList<AggroPlayer> players, byte host, long now)
        {
            var moves = new List<KeyValuePair<int, byte>>();
            var alive = new HashSet<int>();
            foreach (var e in enemies) alive.Add(e.Key);
            foreach (var k in new List<int>(_choices.Keys)) if (!alive.Contains(k)) _choices.Remove(k);

            if (!players.Any(p => p.Id == host)) return moves;
            var fighters = players.Where(p => p.CanFight).OrderBy(p => p.Id).ToList();
            if (fighters.Count == 0) return moves;
            var shared = enemies.Where(e => e.Shared && e.Target != Other).OrderBy(e => e.Key).ToList();
            var target = shared.ToDictionary(e => e.Key, e => e.Target);
            var load = fighters.ToDictionary(p => p.Id, p => shared.Count(e => e.Target == p.Id));
            var positions = players.ToDictionary(p => p.Id, p => p.Position);
            bool InReach(AggroEnemy e, AggroPlayer p) => p.Id == host || Vec3.Distance(e.Position, p.Position) <= MaxGuestDistance;
            void Assign(AggroEnemy e, byte to)
            {
                byte previous = target[e.Key];
                if (load.ContainsKey(previous)) load[previous]--;
                load[to]++;
                Move(moves, target, e.Key, to, now);
            }

            // An unavailable target is released immediately, even during the usual hold.
            foreach (var e in shared)
            {
                if (load.ContainsKey(e.Target)) continue;
                var replacement = fighters.Where(p => InReach(e, p)).OrderBy(p => load[p.Id])
                    .ThenBy(p => Vec3.Distance(e.Position, p.Position)).ThenBy(p => p.Id).FirstOrDefault();
                if (replacement.Id != 0) Assign(e, replacement.Id);
            }

            // If the fire is concentrated on any one player, give the closest suitable enemies to
            // under-targeted partners. Stable ties make the result independent of native scan order.
            while (true)
            {
                int bestGap = 1; float bestCost = float.MaxValue;
                AggroEnemy selected = default; byte destination = 0;
                foreach (var e in shared)
                {
                    byte current = target[e.Key];
                    if (!load.TryGetValue(current, out int count) || Holding(e.Key, now)) continue;
                    float currentDistance = Vec3.Distance(e.Position, positions[current]);
                    foreach (var p in fighters)
                    {
                        int gap = count - load[p.Id];
                        if (gap < 2 || gap < bestGap || !InReach(e, p)) continue;
                        float cost = Vec3.Distance(e.Position, p.Position) - currentDistance;
                        if (gap > bestGap || cost < bestCost)
                        {
                            selected = e; destination = p.Id; bestGap = gap; bestCost = cost;
                        }
                    }
                }
                if (destination == 0) break;
                Assign(selected, destination);
            }

            // With one enemy there is no load imbalance. Let it engage a clearly closer guest.
            if (shared.Count == 1 && target[shared[0].Key] == host && !Holding(shared[0].Key, now))
            {
                var e = shared[0];
                var nearest = fighters.Where(p => p.Id != host && InReach(e, p)).OrderBy(p => Vec3.Distance(e.Position, p.Position)).FirstOrDefault();
                if (nearest.Id != 0 && Vec3.Distance(e.Position, nearest.Position) < Vec3.Distance(e.Position, positions[host]) * NearerBy)
                    Assign(e, nearest.Id);
            }
            return moves;
        }

        public void Clear() => _choices.Clear();

        bool Holding(int key, long now) => _choices.TryGetValue(key, out var choice) && now - choice.At < HoldMs;

        void Move(List<KeyValuePair<int, byte>> moves, Dictionary<int, byte> target, int key, byte to, long now)
        {
            if (target[key] == to) return;
            target[key] = to;
            _choices[key] = (now, to);
            moves.RemoveAll(m => m.Key == key);
            moves.Add(new KeyValuePair<int, byte>(key, to));
        }

    }

    public static class PosseScale
    {
        public const int MaxPartners = 3;

        /// <summary>How much harder the owner's enemies hit with this many partners in the area (0: the game's own).</summary>
        public static float Damage(int partners) => 1f + 0.25f * Clamp(partners);

        /// <summary>How much straighter they shoot: added to each enemy's accuracy (0-100), with partners.</summary>
        public static int AccuracyAdd(int partners) => 8 * Clamp(partners);

        public static int Accuracy(int own, int partners) => Math.Max(0, Math.Min(100, own + AccuracyAdd(partners)));

        static int Clamp(int partners) => Math.Max(0, Math.Min(MaxPartners, partners));
    }
}
