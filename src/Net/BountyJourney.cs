using System;

namespace RDR2Coop.Net
{
    // A player already carrying the verified bounty may leave its owner's streaming radius.
    // Accept ordinary movement snapshots from that same player. Unused speed allowance banks
    // at most two metres of packet jitter, regardless of how often snapshots arrive.
    public sealed class BountyJourney
    {
        public const int MaxGapMs = 1700;
        const float FootSpeed = 6f, HorseSpeed = 23f, JitterMetres = 2f;
        uint _lastSequence;
        long _lastAt;
        float _bank;
        public bool Active { get; private set; }
        public Vec3 Position { get; private set; }

        public bool Begin(Vec3 position, uint stateSequence, long now)
        {
            Clear();
            if (!Valid(position) || now < 0) return false;
            Active = true; Position = position;
            _lastSequence = stateSequence; _lastAt = now; _bank = JitterMetres;
            return true;
        }

        public bool Advance(Vec3 position, uint stateSequence, bool mounted, long now)
        {
            if (!Active) return false;
            if (now < _lastAt || now - _lastAt > MaxGapMs || !Valid(position)) { Clear(); return false; }
            if (now == _lastAt || unchecked((int)(stateSequence - _lastSequence)) <= 0) return false;
            float allowed = _bank + (mounted ? HorseSpeed : FootSpeed) * (now - _lastAt) / 1000f;
            float moved = Vec3.Distance(Position, position);
            if (moved > allowed) { Clear(); return false; }
            _bank = Math.Min(JitterMetres, allowed - moved);
            Position = position; _lastAt = now; _lastSequence = stateSequence;
            return true;
        }

        static bool Valid(Vec3 pos) => Math.Abs(pos.X) <= 20000 && Math.Abs(pos.Y) <= 20000 && Math.Abs(pos.Z) <= 20000;
        public void Clear() { Active = false; Position = default; _lastAt = 0; _lastSequence = 0; _bank = 0; }
    }
}
