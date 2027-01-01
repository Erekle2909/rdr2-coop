// Who a brawling copy may swing at (MirrorWorld): only the player the owner's game names. A combat task goes on by
// itself once its target is out of it: with the guest down, the brawler's copy took the next player it hates, the
// host's stand-in, and stayed on them after the guest got up (3 Dec test; the owner had named the guest throughout).
// So a fight is ended, not just left, when its target goes, and a copy found fighting another player is stopped.
// Pure: handles in, what to do out.
namespace RDR2Coop.Net
{
    public enum BrawlStep
    {
        Keep,   // nothing to undo
        End,    // the target went or changed: clear the old fight first
        Stop,   // it picked another player by itself: clear it at once
    }

    public sealed class BrawlTarget
    {
        /// <summary>This long on the wrong player before it's stopped: longer than the 800 ms between fight orders,
        /// so a fresh order gets its chance first.</summary>
        public const int WrongMs = 1000;

        int _enemy;
        long _wrongSince = -1;

        /// <summary>The copy does something else now (its old task is already cleared).</summary>
        public void Reset() { _enemy = 0; _wrongSince = -1; }

        /// <summary>enemy: the ped the owner's word points to here (0: nobody, the copy stands by).
        /// fights: the player's ped the copy really fights right now (0: none).</summary>
        public BrawlStep Next(int enemy, int fights, long now)
        {
            bool left = _enemy != 0 && _enemy != enemy;
            _enemy = enemy;
            if (left) { _wrongSince = -1; return BrawlStep.End; }
            if (fights == 0 || fights == enemy) { _wrongSince = -1; return BrawlStep.Keep; }
            if (_wrongSince < 0) _wrongSince = now;
            if (now - _wrongSince < WrongMs) return BrawlStep.Keep;
            _wrongSince = -1;
            return BrawlStep.Stop;
        }
    }
}
