// A partner's reload, on the other screen. Their state says the gun in the hand is being
// reloaded; the stand-in plays the reload once per reload, until its own is done (it starts
// later than theirs, so it ends later too) and never for longer than PlayMs. A stop in our own
// ticks (pause menu, loading, a scene) ends the cue, but a reload still held on the next tick is
// not a new one. Pure logic.
namespace RDR2Coop.Net
{
    public sealed class ReloadCue
    {
        public const int PlayMs = 5000;    // the longest a reload holds the stand-in (raising the gun and a full reload take about 3 s)...
        public const int BreakMs = 1000;   // ...and no update for longer than this (a pause, a load) is a break, not a rising edge

        bool _playing, _was;
        long _startMs;
        long _lastMs = long.MinValue / 2;

        public bool Playing => _playing;

        // reloading: their flag on this state; ready: their gun is in the stand-in's hand; now: ms;
        // done: the stand-in's own reload has ended.
        // True on the one update that should start the animation.
        public bool Update(bool reloading, bool ready, long now, bool done = false)
        {
            if (now - _lastMs > BreakMs) _playing = false;   // a gap stops the cue; the flag still up is not a fresh edge
            _lastMs = now;
            if (!reloading) _was = false;
            if (_playing)
            {
                if (!done && now - _startMs < PlayMs) return false;
                _playing = false;
            }
            if (!reloading || _was || !ready) return false;
            _was = true;
            _playing = true;
            _startMs = now;
            return true;
        }
    }
}
