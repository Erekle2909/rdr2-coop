// The ready-up check (plan: mission leash and ready-up). Soft: when the host comes near one of their mission
// markers (or picks "Ask who's ready"), guests are asked if they're coming. It never stops the host starting.
// Pure: no game calls. Sent as NoticeKind.Ready:
//   host, every second while open:  "ask <round> <seconds left> <players> <ready ids> <out ids>"   ("-" = none)
//   host, when it closes:           "end <round>" (answers kept) or "cancel <round>" (answers forgotten)
//   guest:                          "yes <round>" or "no <round>"
using System;
using System.Collections.Generic;
using System.Globalization;
using System.Linq;

namespace RDR2Coop.Net
{
    public enum ReadyAnswer : byte { None, Ready, Out }

    public sealed class ReadyHost
    {
        public const float AskAt = 60f, CancelAt = 100f;
        public const int AskMs = 30000, SendEveryMs = 1000;

        readonly Dictionary<byte, ReadyAnswer> _answers = new Dictionary<byte, ReadyAnswer>();
        uint _round;
        long _openedAt = -1, _lastSend;
        bool _manual, _visited, _everOpened;
        string _closing;
        long _closingAt = -1;

        public ReadyHost(uint firstRound) { _round = firstRound; }

        public bool Open => _openedAt >= 0;
        public uint Round => _round;
        /// <summary>How many are coming, the host included.</summary>
        public int ReadyCount { get { int n = 1; foreach (var a in _answers.Values) if (a == ReadyAnswer.Ready) n++; return n; } }

        /// <summary>From the menu: asks now, whatever the markers; the host walking off doesn't call it off.</summary>
        public void Ask(long now)
        {
            if (Open) return;
            _manual = true;
            OpenCheck(now);
        }

        /// <summary>Text to broadcast now, or null. nearestMarker: float.MaxValue when there is none.</summary>
        public string Tick(float nearestMarker, bool free, bool mission, ICollection<byte> members, long now)
        {
            if (!free || members == null || members.Count == 0) { if (Open) Close(now, false); return null; }
            if (!Open)
            {
                if (_closing != null)
                {
                    if (now - _closingAt < SendEveryMs) return null;
                    string once = _closing;
                    _closing = null;
                    return once;
                }
                if (nearestMarker > CancelAt) _visited = false;   // left: the next visit asks again
                if (mission || !(_manual || (!_visited && nearestMarker <= AskAt))) return null;
                _manual = false;
                _visited = true;
                OpenCheck(now);
            }
            else if (mission || now - _openedAt >= AskMs) { Close(now, false); return "end " + _round; }
            else if (!_manual && nearestMarker > CancelAt) { Close(now, true); return "cancel " + _round; }
            else if (members.All(m => _answers.ContainsKey(m))) { Close(now, false); return "end " + _round; }
            if (now - _lastSend < SendEveryMs) return null;
            _lastSend = now;
            return AskText(members, now);
        }

        /// <summary>A guest's yes or no. Strangers and old rounds don't count.</summary>
        public void OnAnswer(byte from, string text, ICollection<byte> members)
        {
            if (!Open || members == null || !members.Contains(from)) return;
            var f = (text ?? "").Split(' ');
            if (f.Length < 2 || !uint.TryParse(f[1], out uint round) || round != _round) return;
            if (f[0] == "yes") _answers[from] = ReadyAnswer.Ready;
            else if (f[0] == "no") _answers[from] = ReadyAnswer.Out;
        }

        void OpenCheck(long now)
        {
            if (_everOpened) _round++;
            _everOpened = true;
            _answers.Clear();
            _openedAt = now;
            _lastSend = now - SendEveryMs;
            _closing = null;
        }

        void Close(long now, bool cancel)
        {
            _openedAt = -1;
            _manual = false;
            if (cancel) _answers.Clear();
            _closing = (cancel ? "cancel " : "end ") + _round;
            _closingAt = now;
        }

        string AskText(ICollection<byte> members, long now)
        {
            int seconds = (int)((AskMs - (now - _openedAt) + 999) / 1000);
            var ready = _answers.Where(kv => kv.Value == ReadyAnswer.Ready).Select(kv => kv.Key).OrderBy(b => b).ToList();
            var outIds = _answers.Where(kv => kv.Value == ReadyAnswer.Out).Select(kv => kv.Key).OrderBy(b => b).ToList();
            return string.Format(CultureInfo.InvariantCulture, "ask {0} {1} {2} {3} {4}", _round, seconds, members.Count + 1, Ids(ready), Ids(outIds));
        }

        static string Ids(List<byte> ids) => ids.Count == 0 ? "-" : string.Join(",", ids);
    }

    public sealed class ReadyGuest
    {
        public const int StaleMs = 5000, ResendMs = 1000;

        uint _round;
        long _at = -1, _sentAt = -1;
        int _secs;
        string _readyIds = "", _outIds = "";
        bool _answered;

        public ReadyAnswer Answer { get; private set; }
        /// <summary>How many are coming, the host included, as the host last said.</summary>
        public int ReadyCount { get; private set; }
        public int Total { get; private set; }

        /// <summary>A fresh question we haven't answered.</summary>
        public bool Asking(long now) => _at >= 0 && !_answered && now - _at <= StaleMs;

        public int SecondsLeft(long now) => _at < 0 ? 0 : Math.Max(0, _secs - (int)((now - _at) / 1000));

        public void OnNotice(string text, long now)
        {
            var f = (text ?? "").Split(' ');
            if (f.Length == 0 || f[0].Length == 0) return;
            if (f[0] == "ask")
            {
                if (f.Length < 4 || !uint.TryParse(f[1], out uint round) || !int.TryParse(f[2], out int secs) || !int.TryParse(f[3], out int total)) return;
                if (round != _round || _at < 0) { _round = round; Answer = ReadyAnswer.None; _answered = false; }
                _at = now;
                _secs = secs;
                Total = total;
                _readyIds = f.Length > 4 ? f[4] : "-";
                _outIds = f.Length > 5 ? f[5] : "-";
                ReadyCount = (Ids(_readyIds).Count() + 1);
                return;
            }
            if (f.Length < 2 || !uint.TryParse(f[1], out uint r) || r != _round) return;
            if (f[0] == "end") { _at = -1; return; }                     // the answer is kept for the mission
            if (f[0] == "cancel") { _at = -1; Answer = ReadyAnswer.None; _answered = false; }
        }

        /// <summary>Y or N. False when nothing is being asked.</summary>
        public bool Reply(ReadyAnswer a, long now)
        {
            if (!Asking(now)) return false;
            Answer = a;
            _answered = true;
            _sentAt = -1;
            return true;
        }

        /// <summary>The answer to send or resend, or null. Resent until the host's own list shows it arrived.</summary>
        public string Tick(byte myId, long now)
        {
            if (!_answered || _at < 0 || now - _at > StaleMs) return null;
            if (Ids(_readyIds).Contains(myId) || Ids(_outIds).Contains(myId)) return null;
            if (_sentAt >= 0 && now - _sentAt < ResendMs) return null;
            _sentAt = now;
            return (Answer == ReadyAnswer.Ready ? "yes " : "no ") + _round;
        }

        public void Reset()
        {
            _round = 0;
            _at = -1;
            _sentAt = -1;
            _answered = false;
            Answer = ReadyAnswer.None;
            ReadyCount = Total = 0;
            _readyIds = _outIds = "";
        }

        static IEnumerable<byte> Ids(string text)
        {
            if (string.IsNullOrEmpty(text) || text == "-") yield break;
            foreach (string p in text.Split(','))
                if (byte.TryParse(p, NumberStyles.None, CultureInfo.InvariantCulture, out byte b)) yield return b;
        }
    }
}
