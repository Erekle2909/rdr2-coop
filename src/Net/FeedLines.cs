// The co-op notes (0.9.0-beta.20, [Visuals] Feed; game side: src/Mod/Feed.cs). Every "Co-op: ..." line used the
// game's one subtitle line at the bottom of the screen, the same line the story's dialogue uses, so a note hid a
// mission's talk and the next note hid the first. The notes now stack in a small box of their own on the right,
// each for a few seconds; the subtitle line is the story's again. A note that only updates the one before it
// (a countdown, "you're down ... 120 s" then "... 119 s") replaces it instead of stacking.
using System;
using System.Collections.Generic;

namespace RDR2Coop.Net
{
    public sealed class FeedLines
    {
        public const int MaxLines = 4, MinMs = 4000, MaxMs = 10000, PerCharMs = 60, MaxChars = 90;

        public sealed class Line
        {
            public string Text;
            public string Key;
            public long Until;
        }

        readonly List<Line> _lines = new List<Line>();   // oldest first
        long _lastNow = long.MinValue;

        public IReadOnlyList<Line> Lines => _lines;

        /// <summary>The text as the box shows it: no "Co-op: " (the box says whose notes these are), no game
        /// markup (~ &lt; &gt;: names come from strangers), one line, cut to MaxChars.</summary>
        public static string Clean(string text)
        {
            if (string.IsNullOrEmpty(text)) return "";
            var s = text.Replace('\n', ' ').Replace('\r', ' ').Trim();
            if (s.StartsWith("Co-op: ", StringComparison.Ordinal)) s = s.Substring(7);
            else if (s.StartsWith("Co-op:", StringComparison.Ordinal)) s = s.Substring(6).TrimStart();
            var b = new System.Text.StringBuilder(s.Length);
            foreach (char c in s) if (c != '~' && c != '<' && c != '>') b.Append(c);
            s = b.ToString();
            if (s.Length > 0) s = char.ToUpperInvariant(s[0]) + s.Substring(1);
            return s.Length > MaxChars ? s.Substring(0, MaxChars - 3) + "..." : s;
        }

        /// <summary>What makes two notes "the same note": the words before the first digit (at most 24 characters).
        /// "You're down - ... in 120 s" and "... in 119 s" share it; "Alex joined" and "Bea joined" don't.</summary>
        public static string KeyOf(string clean)
        {
            int end = Math.Min(clean.Length, 24);
            for (int i = 0; i < end; i++) if (char.IsDigit(clean[i])) { end = i; break; }
            return end < 8 ? clean : clean.Substring(0, end);   // too short a stem would join unrelated notes
        }

        public static int ShowMs(string clean) => Math.Max(MinMs, Math.Min(MaxMs, 2500 + PerCharMs * clean.Length));

        /// <summary>Adds a note; false when it only updated one already showing (or was empty).</summary>
        public bool Post(string text, long now)
        {
            string clean = Clean(text);
            if (clean.Length == 0) return false;
            string key = KeyOf(clean);
            bool fresh = _lines.RemoveAll(l => l.Key == key) == 0;   // the same note again (or its update): it moves to the newest place
            _lines.Add(new Line { Text = clean, Key = key, Until = now + ShowMs(clean) });
            while (_lines.Count > MaxLines) _lines.RemoveAt(0);
            return fresh;
        }

        /// <summary>Once a frame. visible false (a cutscene, the pause menu, a black screen): the notes wait, their
        /// time doesn't run, so nothing goes by unseen.</summary>
        public void Tick(long now, bool visible)
        {
            if (_lastNow != long.MinValue && !visible)
            {
                long d = now - _lastNow;
                if (d > 0) foreach (var l in _lines) l.Until += d;
            }
            _lastNow = now;
            _lines.RemoveAll(l => now >= l.Until);
        }

        public void Clear() => _lines.Clear();
    }
}
