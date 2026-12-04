// Any player's pause menu pauses every game ([Gameplay] HostPauseForAll; from upstream 0.9.0-beta.8.11 and 0.9.1-beta.1
// by BigCheeseThe3st, Takeo's idea). The game side is src/Mod/PauseAll.cs; this is the part that needs no game: who is
// pausing us, and when our own "1" goes out again. Sent as NoticeKind.Pause "1" every EveryMs while a player's pause
// menu is open, "0" when it closes; a player who goes quiet for LapseMs (left, crashed, lost packets) stops pausing us.
using System.Collections.Generic;

namespace RDR2Coop.Net
{
    public sealed class PauseShare
    {
        public const int EveryMs = 1000, LapseMs = 3000;
        readonly Dictionary<byte, long> _first = new Dictionary<byte, long>(), _last = new Dictionary<byte, long>();

        public static string Format(bool paused) => paused ? "1" : "0";

        public void OnNotice(byte from, string text, long now)
        {
            if ((text ?? "").StartsWith("1"))
            {
                if (!_first.ContainsKey(from)) _first[from] = now;
                _last[from] = now;
            }
            else Forget(from);
        }

        public void Forget(byte from) { _first.Remove(from); _last.Remove(from); }

        public void Clear() { _first.Clear(); _last.Clear(); }

        /// <summary>Drops players with no word for LapseMs; returns how many went.</summary>
        public int Expire(long now)
        {
            var gone = new List<byte>();
            foreach (var kv in _last) if (now - kv.Value > LapseMs) gone.Add(kv.Key);
            foreach (var g in gone) Forget(g);
            return gone.Count;
        }

        public bool Any => _last.Count > 0;

        /// <summary>The player who paused first among those still pausing (0: nobody).</summary>
        public byte Who
        {
            get
            {
                byte who = 0; long at = long.MaxValue;
                foreach (var kv in _first) if (kv.Value < at || (kv.Value == at && kv.Key < who)) { at = kv.Value; who = kv.Key; }
                return who;
            }
        }

        /// <summary>Whether our own "1" is due: at once when the menu opens, then every EveryMs.</summary>
        public static bool Due(bool sent, long sentAt, long now) => !sent || now - sentAt >= EveryMs;

        /// <summary>Our scripts stop while our own pause menu (or the map) is open: no tick sees the menu, so a background
        /// thread sends our "1" when the game's tick has stood still this long (in game, 4 Dec: an 8 s pause menu was one
        /// 9021 ms tick gap, and the in-tick sender sent nothing).</summary>
        public const int StallMs = 1000;

        public static bool Stalled(long nowTick, long lastTick) => nowTick - lastTick > StallMs;
    }
}
