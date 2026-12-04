using System;
using System.Collections.Generic;
using System.Globalization;
using System.Linq;

namespace RDR2Coop.Net
{
    // A visual receipt for a lethal hit the owner actually applied; never deals damage.
    public static class KillReceipt
    {
        public static string Write(uint seq, ushort id) => seq.ToString(CultureInfo.InvariantCulture) + " " + id.ToString(CultureInfo.InvariantCulture);
        public static bool Read(string text, out uint seq, out ushort id)
        {
            seq = 0; id = 0;
            var p = (text ?? "").Split(' ');
            return p.Length == 2 && uint.TryParse(p[0], NumberStyles.None, CultureInfo.InvariantCulture, out seq) && seq != 0
                && ushort.TryParse(p[1], NumberStyles.None, CultureInfo.InvariantCulture, out id) && id != 0;
        }
    }

    // One tracker per mirror instance: a removed/replaced NPC does not inherit the previous one's shots.
    public sealed class ImpactShots
    {
        readonly Dictionary<uint, (long at, bool visual, bool score)> _shots = new Dictionary<uint, (long, bool, bool)>();
        public void Sent(uint seq, long now)
        {
            if (seq == 0) return;
            if (_shots.Count >= 32) _shots.Remove(_shots.OrderBy(k => k.Value.at).First().Key);
            _shots[seq] = (now, false, false);
        }
        public bool Confirm(uint seq, long now, out int delay) => Take(seq, now, false, out delay);
        public bool Score(uint seq, long now) => Take(seq, now, true, out _);

        bool Take(uint seq, long now, bool score, out int delay)
        {
            delay = 0;
            if (!_shots.TryGetValue(seq, out var s) || (score ? s.score : s.visual)) return false;
            if (now < s.at || now - s.at > 3000) { _shots.Remove(seq); return false; }
            delay = (int)(now - s.at);
            if (score) s.score = true; else s.visual = true;
            if (s.score && s.visual) _shots.Remove(seq); else _shots[seq] = s;
            return true;
        }
        public void Clear() => _shots.Clear();
    }

    public enum ImpactVerdict { Wait, Confirm, Discard }

    // RDR2 can set health to zero in APPLY_DAMAGE_TO_PED and report death a few frames later.
    // A missing native killer is credible only when the hit itself depleted health synchronously.
    public sealed class LethalImpact
    {
        public const int WindowMs = 1200;
        public static bool Immediate(int before, int after, int killer, int inflictor) =>
            before > 0 && after <= 0 && (killer == 0 || killer == inflictor);
        readonly long _applied;
        readonly int _before, _source;
        readonly bool _directZero, _uniqueSource;
        bool _sawZero;

        LethalImpact(long now, int before, int after, int source, bool uniqueSource)
        {
            _applied = now; _before = before; _source = source; _uniqueSource = uniqueSource;
            _directZero = _sawZero = after <= 0;
        }

        public static LethalImpact Applied(long now, int before, int after, int damage, int source, bool uniqueSource)
        {
            if (before <= 0) return null;
            if (after > 0 && !(after == before && damage >= before && source != 0 && uniqueSource)) return null;
            return new LethalImpact(now, before, after, source, uniqueSource);
        }

        public ImpactVerdict Observe(long now, int health, bool dead, int killer, bool eligible)
        {
            if (!eligible || now - _applied > WindowMs || (health > 0 && (_sawZero || health != _before)))
                return ImpactVerdict.Discard;
            if (now < _applied) return ImpactVerdict.Wait;  // the tick timestamp can precede the hit received during Poll
            if (health <= 0) _sawZero = true;
            if (!dead) return ImpactVerdict.Wait;
            if (!_sawZero || (killer != 0 && killer != _source)) return ImpactVerdict.Discard;
            return _directZero || (_uniqueSource && killer != 0 && killer == _source) ? ImpactVerdict.Confirm : ImpactVerdict.Discard;
        }
    }

    // Send fresh full snapshots during impact edges. Retried snapshots describe the current
    // native state, so an NPC that recovers cannot be knocked back down by a stale retry.
    public sealed class ImpactBurst
    {
        const int FastMs = 200, IntervalMs = 50, PriorityMs = 1000;
        readonly Dictionary<int, long> _priority = new Dictionary<int, long>();
        long _fastUntil = long.MinValue;
        public void Mark(int handle, long now) { _priority[handle] = now + PriorityMs; _fastUntil = now + FastMs; }
        public bool Due(long now, long lastSend) => now <= _fastUntil && now - lastSend >= IntervalMs;
        public bool Priority(int handle, long now) => _priority.TryGetValue(handle, out var end) && now <= end;
        public void Prune(long now)
        {
            if (_priority.Count == 0) return;
            foreach (int h in _priority.Where(p => now > p.Value).Select(p => p.Key).ToList()) _priority.Remove(h);
        }
        public void Clear() { _priority.Clear(); _fastUntil = long.MinValue; }
    }
}
