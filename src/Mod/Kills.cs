// Who killed what (0.9.0, [Convenience] Scoreboard or [Games] Hunting): the kills for the scoreboard and the hunting contest.
// Only the game that runs an area (its owner) sees its NPCs die for real, so it alone credits kills there:
// every 500 ms it looks at the dead peds within 150 m (each handle once) and, by their source of death,
// counts its own (Stats kills.human / kills.animal) and sends a partner theirs (their stand-in was the
// inflictor: OwnedWorld.ApplyHit passes it) as a Score notice "kill <human|animal> <model>".
// A confirmed guest animal kill carries the original hit sequence and entity id. Mission scripts can still
// use Arthur as the inflictor. The guest checks its own shot on that owner's copy before counting it.
// API for other features (the hunting contest):
//   Kills.Killed (player, human, model): raised on this game for every kill it credits: our own
//     (player == our id; from our own scan, or from the owner's notice) and partners' kills in our area.
//   Stats.Get("kills.human") / ("kills.animal"): our own tally.
// It draws nothing and creates nothing in the world.
using System.Collections.Generic;
using RDR2.Native;
using RDR2Coop.Net;

namespace RDR2Coop.Mod
{
    static class Kills
    {
        public delegate void KillHandler(byte player, bool human, uint model);
        public static event KillHandler Killed;

        const int ScanMs = 500;
        const float Range = 150f;
        // Dead peds already looked at; kept while they're still around (the game reuses handles once they're gone).
        static readonly ScoredCorpses _judged = new ScoredCorpses();
        static readonly Dictionary<byte, List<string>> _theirs = new Dictionary<byte, List<string>>();
        static long _scanMs;

        // Every tick; works every 500 ms while our game runs the area.
        public static void Tick(ServerLink link, bool iOwn, int me, IDictionary<byte, Puppet> puppets, OwnedWorld world, long now)
        {
            if (!(Extras.Scoreboard || Games.Hunting) || !iOwn) { _theirs.Clear(); return; }
            if (now - _scanMs < ScanMs) return;
            _scanMs = now;
            _judged.Prune((h, model) => Peds.Exists(h) && ENTITY.GET_ENTITY_MODEL(h) == model, h => ENTITY.IS_ENTITY_DEAD(h), now);
            var around = EntityScan.Peds(new[] { Peds.Position(me) }, Range);
            foreach (int ped in around)
            {
                if (ped == me || _judged.AlreadyScored(ped) || OwnedWorld.Skip.Contains(ped) || OwnedWorld.CompanionSkip.Contains(ped)
                    || !ENTITY.IS_ENTITY_DEAD(ped) || MirrorWorld.IsCopyGroup(ped)) continue;
                int source = PED.GET_PED_SOURCE_OF_DEATH(ped);
                byte killer = source == me ? link.MyId : PlayerOf(source, puppets);
                if (killer == 0) continue;
                bool human = PED.IS_PED_HUMAN(ped);
                uint model = ENTITY.GET_ENTITY_MODEL(ped);
                if (!_judged.Take(ped, model, killer, !human && world.AwaitingLethalVerdict(ped, model))) continue;
                if (killer == link.MyId) Stats.Add(human ? "kills.human" : "kills.animal");
                else Queue(killer, Score.KillLine(human, model));
                Killed?.Invoke(killer, human, model);
            }
            foreach (var kv in _theirs)
                for (int i = 0; i < kv.Value.Count; i += Score.MaxKills)
                    link.SendNotice(kv.Key, NoticeKind.Score, string.Join("\n", kv.Value.GetRange(i, System.Math.Min(Score.MaxKills, kv.Value.Count - i))));
            _theirs.Clear();
        }

        public static void ConfirmedAnimal(int ped, uint model, byte guest, uint seq, ushort id)
        {
            if (!(Extras.Scoreboard || Games.Hunting) || !_judged.Take(ped, model, guest, false)) return;
            Queue(guest, Score.AnimalKill(model, seq, id));
            Killed?.Invoke(guest, false, model);
        }

        static void Queue(byte guest, string text)
        {
            if (!_theirs.TryGetValue(guest, out var lines)) _theirs[guest] = lines = new List<string>();
            lines.Add(text);
        }

        public static void OnCredit(byte from, string text, ServerLink link, byte owner, MirrorWorld view, long now)
        {
            foreach (var k in Score.ParseKills(text, Score.MayCredit(from, owner, link.MyId),
                (seq, id, model) => view != null && view.ScoreAnimal(from, seq, id, model, now)))
            {
                Stats.Add(k.human ? "kills.human" : "kills.animal");
                Killed?.Invoke(link.MyId, k.human, k.model);
            }
        }

        public static void Clear() { _judged.Clear(); _theirs.Clear(); }

        static byte PlayerOf(int handle, IDictionary<byte, Puppet> puppets)
        {
            if (handle != 0) foreach (var kv in puppets) if (kv.Value.Handle == handle) return kv.Key;
            return 0;
        }
    }
}
