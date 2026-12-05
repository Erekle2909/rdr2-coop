// Being drunk, sent to the others ([Visuals] Stance): our own level goes out as a notice when it
// changes and again every few seconds while it lasts, so a lost message or a newcomer catches up;
// going sober is said once, and a partner who stops sending lapses after 15 s. Neither our own
// controls nor anyone's camera are touched here: only the look of the stand-in. Pure logic.
using System;
using System.Collections.Generic;
using System.Globalization;

namespace RDR2Coop.Net
{
    public static class DrunkShare
    {
        public const int Sober = 16;      // under this (of 255) is sober: the game's own "slightly drunk" is not sent
        public const int ChangeMs = 1000; // a change is sent at most once a second
        public const int EveryMs = 5000;  // while drunk, again this often
        public const int LapseMs = 15000; // no word for this long: sober

        // 0 .. 255; a level under Sober packs as 0.
        public static byte Pack(float level)
        {
            if (float.IsNaN(level) || float.IsInfinity(level) || level <= 0f) return 0;
            if (level > 1f) level = 1f;
            byte b = (byte)(level * 255f);
            return b < Sober ? (byte)0 : b;
        }
    }

    // Our side: what to send, and when.
    public sealed class DrunkSender
    {
        byte _sent;                          // what the others have heard; sober until told otherwise
        long _lastMs = long.MinValue / 2;    // the last message about a change
        long _sentMs;                        // the last message at all

        // level: 0 .. 1; now: ms. The text of a notice to send, or null.
        public string Tick(float level, long now)
        {
            byte b = DrunkShare.Pack(level);
            if (b == _sent && (b == 0 || now - _sentMs < DrunkShare.EveryMs)) return null;
            if (now - _lastMs < DrunkShare.ChangeMs) return null;
            _lastMs = _sentMs = now;
            _sent = b;
            return b.ToString(CultureInfo.InvariantCulture);
        }

        // A new session: say the level again at once.
        public void Reset() { _sent = 0; _lastMs = long.MinValue / 2; _sentMs = 0; }
    }

    // Their side: the last level each player sent.
    public sealed class DrunkBook
    {
        readonly Dictionary<byte, (byte Level, long At)> _levels = new Dictionary<byte, (byte, long)>();

        public void OnNotice(byte from, string text, long now)
        {
            if (from == 0 || !int.TryParse(text, NumberStyles.None, CultureInfo.InvariantCulture, out int v) || v < 0 || v > 255) return;
            _levels[from] = ((byte)v, now);
        }

        public byte Level(byte id, long now)
        {
            if (!_levels.TryGetValue(id, out var e) || now - e.At > DrunkShare.LapseMs) return 0;
            return e.Level < DrunkShare.Sober ? (byte)0 : e.Level;
        }

        public void Remove(byte id) => _levels.Remove(id);
        public void Clear() => _levels.Clear();
    }
}
