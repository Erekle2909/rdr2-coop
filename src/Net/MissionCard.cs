// The card the party sees when a main story mission is completed: the time, the money each guest was
// paid, the kills and headshots, and which way the host's honor moved. Pure: the game side is
// src/Mod/MissionCards.cs. The notice text (NoticeKind.MissionCard) is
// "v1 <id> <seconds> <cents> <kills> <heads> <honor>", one line.
using System;
using System.Collections.Generic;
using System.Globalization;

namespace RDR2Coop.Net
{
    public struct MissionCard
    {
        public uint Id;
        public int Seconds, Cents, Kills, Heads;
        public int Honor;   // -1 fell, 0 no change, 1 rose

        public bool Equals(MissionCard other) =>
            Id == other.Id && Seconds == other.Seconds && Cents == other.Cents
            && Kills == other.Kills && Heads == other.Heads && Honor == other.Honor;

        public string Write() =>
            string.Format(CultureInfo.InvariantCulture, "v1 {0} {1} {2} {3} {4} {5}", Id, Seconds, Cents, Kills, Heads, Honor);

        public static bool Read(string text, out MissionCard card)
        {
            card = new MissionCard();
            var p = (text ?? "").Split(new[] { ' ' }, StringSplitOptions.None);
            if (p.Length != 7 || p[0] != "v1") return false;
            if (!uint.TryParse(p[1], NumberStyles.None, CultureInfo.InvariantCulture, out uint id) || id == 0) return false;
            if (!Num(p[2], out int s) || s < 0 || s > 86400) return false;
            if (!Num(p[3], out int c) || c < -10000000 || c > 10000000) return false;
            if (!Num(p[4], out int k) || k < 0 || k > 999) return false;
            if (!Num(p[5], out int h) || h < 0 || h > k) return false;
            if (!Num(p[6], out int o) || o < -1 || o > 1) return false;
            card = new MissionCard { Id = id, Seconds = s, Cents = c, Kills = k, Heads = h, Honor = o };
            return true;
        }

        static bool Num(string s, out int v) => int.TryParse(s, NumberStyles.AllowLeadingSign, CultureInfo.InvariantCulture, out v);

        // The lines under the title: what is worth saying, top to bottom.
        public List<string> Lines()
        {
            var lines = new List<string> { Clock(Seconds) };
            if (Cents != 0) lines.Add((Cents < 0 ? "-$" : "$") + (Math.Abs((long)Cents) / 100).ToString(CultureInfo.InvariantCulture)
                                    + "." + (Math.Abs((long)Cents) % 100).ToString("00", CultureInfo.InvariantCulture) + " each");
            if (Kills > 0)
            {
                string kills = Kills.ToString(CultureInfo.InvariantCulture) + (Kills == 1 ? " kill" : " kills");
                if (Heads > 0) kills += ", " + Heads.ToString(CultureInfo.InvariantCulture) + (Heads == 1 ? " headshot" : " headshots");
                lines.Add(kills);
            }
            if (Honor > 0) lines.Add("Host's honor rose");
            else if (Honor < 0) lines.Add("Host's honor fell");
            return lines;
        }

        static string Clock(int seconds)
        {
            if (seconds < 0) seconds = 0;
            int h = seconds / 3600, m = seconds / 60 % 60, s = seconds % 60;
            return h > 0 ? string.Format(CultureInfo.InvariantCulture, "{0}:{1:00}:{2:00}", h, m, s)
                         : string.Format(CultureInfo.InvariantCulture, "{0}:{1:00}", m, s);
        }
    }

    // The host's side: one main story mission, from the tick its script starts to the card at the end.
    // Won is the game's own mission record saying done (state 5, or 6 after a retry), and the card waits a moment for the
    // refill the host gets at the end (the last kill and payment arrive after the record changes).
    public sealed class MissionRun
    {
        public const int SettleMs = 2000;
        public const int GiveUpMs = 120000;   // a run that never came back (quit, restarted) is forgotten

        bool _active, _stopped, _doneWhenSeen;
        string _mission;
        int _honorStart, _seconds, _cents, _kills, _heads;
        long _startMs, _stoppedAt;

        public bool Active => _active;

        /// <summary>running: the mission script now (null between missions); done: the save says that one is won;
        /// honor: the host's honor now. The card when this tick completed one (Id 0: the caller sets it).</summary>
        public MissionCard? Tick(string running, Func<string, bool> done, int honor, long now)
        {
            if (running != null)
            {
                if (!_active) { Begin(running, done, honor, now); return null; }
                if (!string.Equals(running, _mission, StringComparison.OrdinalIgnoreCase))
                {
                    var replaced = Finish(done, honor, now);   // straight into the next mission: this one's card, and a new run
                    Begin(running, done, honor, now);
                    return replaced;
                }
                _stopped = false;   // the script is back: a retry, and the same run
                return null;
            }
            if (!_active) return null;
            if (!_stopped)
            {
                _stopped = true;
                _stoppedAt = now;
                _seconds = (int)((now - _startMs) / 1000);
                return null;
            }
            if (now - _stoppedAt >= GiveUpMs) { Clear(); return null; }
            if (_doneWhenSeen) { Clear(); return null; }   // a replay: the save already had it done
            if (!done(_mission)) return null;              // failed: no card, and a retry may still come
            if (now - _stoppedAt < SettleMs) return null;
            var card = Finish(done, honor, now);
            Clear();
            return card;
        }

        void Begin(string mission, Func<string, bool> done, int honor, long now)
        {
            _active = true;
            _mission = mission;
            _doneWhenSeen = done != null && done(mission);
            _honorStart = honor;
            _startMs = now;
            _stopped = false;
            _seconds = _cents = _kills = _heads = 0;
        }

        MissionCard? Finish(Func<string, bool> done, int honor, long now)
        {
            if (_mission == null || _doneWhenSeen || done == null || !done(_mission)) return null;
            int seconds = _stopped ? _seconds : (int)((now - _startMs) / 1000);
            int honorNow = honor - _honorStart;
            return new MissionCard
            {
                Seconds = Clamp(seconds, 86400),
                Cents = Clamp(_cents, 10000000),
                Kills = Clamp(_kills, 999),
                Heads = Clamp(_heads, 999),
                Honor = honorNow > 0 ? 1 : honorNow < 0 ? -1 : 0,
            };
        }

        static int Clamp(int v, int max) => v < 0 ? 0 : v > max ? max : v;

        /// <summary>A guest was paid this much for the mission.</summary>
        public void Paid(int cents) { if (_active && cents > 0) _cents += cents; }

        /// <summary>A person killed in the host's world, by anyone.</summary>
        public void Kill(bool head)
        {
            if (!_active) return;
            _kills++;
            if (head) _heads++;
        }

        public void Clear()
        {
            _active = false;
            _mission = null;
            _doneWhenSeen = false;
            _seconds = _cents = _kills = _heads = 0;
            _startMs = _stoppedAt = 0;
            _stopped = false;
        }
    }

    // Showing one card: 12 s on screen, and only while the screen can take it (not during a cutscene or a
    // menu). Hidden ticks stop the clock, so a card that lands at a cutscene is still read afterwards. A
    // card that never got its 12 s within a minute is dropped.
    public sealed class CardShow
    {
        public const int ShowMs = 12000;
        public const int WaitMs = 60000;

        MissionCard? _card;
        uint _lastId;
        long _offeredAt, _shownMs, _lastAt = -1;
        bool _shown;

        /// <summary>A card arrived: true when it is a new one (the same id again is the same card).</summary>
        public bool Offer(MissionCard card, long now)
        {
            if (card.Id == 0 || card.Id == _lastId) return false;
            _lastId = card.Id;
            _card = card;
            _offeredAt = now;
            _shownMs = 0;
            _lastAt = -1;
            _shown = false;
            return true;
        }

        /// <summary>canShow: nothing covers the screen. The card to draw now, or null.</summary>
        public MissionCard? Tick(bool canShow, long now)
        {
            if (!_card.HasValue) return null;
            if (!canShow) { _lastAt = -1; return null; }
            if (!_shown && now - _offeredAt > WaitMs) { _card = null; return null; }
            if (_lastAt >= 0) _shownMs += now - _lastAt;
            _lastAt = now;
            if (_shownMs >= ShowMs) { _card = null; _lastAt = -1; return null; }
            _shown = true;
            return _card;
        }

        public void Clear() { _card = null; _lastId = 0; _lastAt = -1; _shownMs = 0; _shown = false; }
    }
}
