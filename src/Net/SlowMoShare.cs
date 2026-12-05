// Shared slow motion (from upstream 0.9.0-beta.8.9 / 0.9.1-beta.1, by BigCheeseThe3st): when any player's game slows
// down (Dead Eye, the weapon wheel...), every player's game slows to the same pace, so nobody's world runs ahead of
// the others'. The game side is src/Mod/SlowMo.cs; this is the part that needs no game: the notice text, partners'
// paces, and spotting slow motion in our own frame times. Sent as NoticeKind.SlowMo "<scale>" (invariant, 0.10..1;
// 1 = over). This fork's thresholds (the 2 Dec players' logs, 295 slow-motion lines in 26 logs): a steady x0.80-0.92
// is the two clocks disagreeing in ordinary play, and the first seconds after the mod starts are loading frames
// (x0.28), so only under x0.7 counts, and not in the first StartGraceMs. Upstream's x0.8 would have slowed partners'
// games for nothing.
using System;
using System.Collections.Generic;
using System.Globalization;

namespace RDR2Coop.Net
{
    public sealed class SlowMoShare
    {
        public const int ExpireMs = 1500;   // a partner's slow motion lapses without a refresh: nobody stays stuck slow
        public const int ResendMs = 300;
        public const float Min = 0.1f;
        readonly Dictionary<byte, KeyValuePair<float, long>> _partners = new Dictionary<byte, KeyValuePair<float, long>>();

        public static string Format(float scale) => Math.Max(Min, Math.Min(1f, scale)).ToString("0.00", CultureInfo.InvariantCulture);

        public static bool TryParse(string text, out float scale)
        {
            scale = 1f;
            var first = (text ?? "").Split(' ')[0];   // fields a newer version adds are left for it
            if (!float.TryParse(first, NumberStyles.Float, CultureInfo.InvariantCulture, out var s) || float.IsNaN(s) || float.IsInfinity(s) || s <= 0f) return false;
            scale = Math.Max(Min, Math.Min(1f, s));
            return true;
        }

        public void OnNotice(byte from, string text, long now)
        {
            if (!TryParse(text, out var s)) return;
            if (s >= 1f) _partners.Remove(from); else _partners[from] = new KeyValuePair<float, long>(s, now);
        }

        // The slowest fresh partner's pace (and who), 1 / 0 when nobody is slow.
        public float Target(long now, out byte who)
        {
            float t = 1f; who = 0;
            foreach (var p in _partners)
                if (now - p.Value.Value <= ExpireMs && p.Value.Key < t) { t = p.Value.Key; who = p.Key; }
            return t;
        }
    }

    // Our own slow motion, from the game's frame time against the real one. A frame that took long (a hitch: the
    // game caps its own step), and a frozen game (map, pause: x0), say nothing; only several slow frames in a row count.
    public sealed class SlowDetector
    {
        public const float SlowBelow = 0.7f, FrozenBelow = 0.05f, MaxRealStep = 0.05f;   // upstream: 0.8 (see the top)
        public const int Frames = 6;   // upstream: 4
        public const int EndFrames = 3;   // one jittery frame mid-slide must not snap partners back to full speed (enzoCayetano)
        public const int StartGraceMs = 15000;   // loading frames after the mod starts say nothing

        public static bool InGrace(long sinceStartMs) => sinceStartMs < StartGraceMs;
        int _run, _normal;
        float _avg = 1f;

        public float Frame(float real, float game)
        {
            if (real > 0.0005f && real <= MaxRealStep)
            {
                float r = game / real;
                if (r < FrozenBelow) { }
                else if (r < SlowBelow) { _avg = _run == 0 ? r : _avg * 0.8f + r * 0.2f; _run++; _normal = 0; }
                else if (_run < Frames) { _run = 0; }
                else if (++_normal >= EndFrames) { _run = 0; _normal = 0; }
            }
            return _run >= Frames ? Math.Max(SlowMoShare.Min, _avg) : 1f;
        }

        public void Reset() { _run = 0; _normal = 0; }
    }
}
