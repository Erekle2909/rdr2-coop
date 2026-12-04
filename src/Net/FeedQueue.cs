// Co-op notes as the game's own right-side notification ([Visuals] NativeUi; the game side is src/Mod/Feed.cs).
// A game notification is shown the moment it is posted and takes its own time to go, so the notes wait here while
// nothing may show (a cutscene, the pause menu, our own menu) and go out one at a time, each with the words the
// notes box would show. The same words twice within 5 s go once: a resent note (a downed player's "press F7", a
// question asked again) would otherwise stack up. Four wait at most; the oldest go first.
using System.Collections.Generic;
using System.Linq;

namespace RDR2Coop.Net
{
    public sealed class FeedQueue
    {
        public const int SameMs = 5000, MaxPending = 4;

        struct Note
        {
            public string Text;
        }

        readonly List<Note> _pending = new List<Note>();          // oldest first
        readonly Dictionary<string, long> _last = new Dictionary<string, long>();   // words -> when last taken

        /// <summary>Adds a note; false when it was empty or the same words within SameMs.</summary>
        public bool Post(string text, long now)
        {
            string clean = FeedLines.Clean(text);
            if (clean.Length == 0) return false;
            if (_last.TryGetValue(clean, out var at) && now - at < SameMs) return false;
            // Only SameMs of words is ever asked about again: drop the older ones, or a long session keeps them all.
            foreach (var old in _last.Where(kv => now - kv.Value >= SameMs).Select(kv => kv.Key).ToList()) _last.Remove(old);
            _last[clean] = now;
            _pending.Add(new Note { Text = clean });
            while (_pending.Count > MaxPending) _pending.RemoveAt(0);
            return true;
        }

        /// <summary>The oldest note to show now, or null when there is none or nothing may show.</summary>
        public string Take(bool visible)
        {
            if (!visible || _pending.Count == 0) return null;
            string text = _pending[0].Text;
            _pending.RemoveAt(0);
            return text;
        }

        public void Clear()
        {
            _pending.Clear();
            _last.Clear();
        }

        internal int Remembered => _last.Count;   // for the tests: words still remembered for the repeat check
    }
}
