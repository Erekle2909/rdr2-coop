using System;
using System.Collections.Generic;
using System.Globalization;
using System.Linq;

namespace RDR2Coop.Net
{
    public sealed class TravelPlan
    {
        public readonly Vec3? Destination; // null means rest until morning
        public TravelPlan(Vec3? destination) { Destination = destination; }
        public string Name => Destination.HasValue ? "fast travel to the host's waypoint" : "rest until 06:00";
    }

    public sealed class PosseTravelBook
    {
        public const int VoteMs = 20000;
        const int RetryMs = 600, EndMs = 3600;
        enum Stage { Idle, Voting, Agreed, Cancelled }
        Stage _stage;
        byte _self, _host;
        string _seats = "", _reason;
        ulong _id, _highest;
        long _until, _nextSend;
        bool? _reply;
        readonly HashSet<byte> _yes = new HashSet<byte>();
        TravelPlan _plan, _transition;
        public bool Asking => _stage == Stage.Voting && _self != _host && !_reply.HasValue;
        public bool Voting => _stage == Stage.Voting;
        public string Question => _plan?.Name;
        public string Note { get; private set; }
        public int Ready => _yes.Count;
        public ulong Id => _id;
        public TravelPlan TakeTransition() { var p = _transition; _transition = null; return p; }
        public string TakeNote() { var n = Note; Note = null; return n; }

        public void Clear()
        {
            _self = _host = 0; _highest = 0; _seats = ""; _id = 0; _stage = Stage.Idle;
            _reply = null; _yes.Clear(); _plan = _transition = null; Note = null;
        }

        // The accepted set is the complete room at the moment the host asks. Joining or leaving
        // invalidates the vote. An older seat that cannot answer counts as unready until timeout.
        public void Context(byte self, byte host, IEnumerable<byte> roster, bool blocked, long now)
        {
            if (self != _self || host != _host) { Clear(); _self = self; _host = host; }
            string seats = string.Join(",", roster.Distinct().OrderBy(x => x));
            if (_stage == Stage.Voting)
            {
                if (seats != _seats) Stop("roster", now);
                else if (now >= _until) Stop("timeout", now);
                else if (blocked)
                {
                    if (self == host) Stop("busy", now);
                    else Answer(false);
                }
            }
            if (seats != _seats || blocked) _transition = null;
            _seats = seats;
            if ((_stage == Stage.Agreed || _stage == Stage.Cancelled) && now >= _until) _stage = Stage.Idle;
        }

        public bool Begin(ulong id, TravelPlan plan, bool blocked, long now)
        {
            if (_host == 0 || _host != _self || blocked || _stage != Stage.Idle || id <= _highest
                || plan == null || !_seats.Contains(",") || !ValidDestination(plan.Destination)) return false;
            Start(id, plan, now);
            _yes.Add(_host);
            Note = "Waiting for everyone to " + plan.Name;
            return true;
        }
        static bool ValidDestination(Vec3? at) => !at.HasValue || (Math.Abs(at.Value.X) <= 20000 && Math.Abs(at.Value.Y) <= 20000
            && Math.Abs(at.Value.Z) <= 20000 && (at.Value.X != 0 || at.Value.Y != 0));
        void Start(ulong id, TravelPlan plan, long now)
        {
            _highest = _id = id; _plan = plan; _stage = Stage.Voting; _yes.Clear();
            _reply = null; _until = now + VoteMs; _nextSend = 0;
        }
        public bool Answer(bool yes)
        {
            if (_stage != Stage.Voting || _host == _self || _reply == false || (_reply == true && yes)) return false;
            _reply = yes; _nextSend = 0;
            Note = yes ? "Ready. Waiting for the posse." : "You declined the ready check.";
            return true;
        }

        public void Receive(byte from, string text, bool blocked, long now)
        {
            if (text == null || text.Length > 120 || from == 0 || from == _self || _host == 0) return;
            var f = text.Split(' ');
            if (f.Length < 3 || f[0] != "R1" || !ulong.TryParse(f[2], NumberStyles.None, CultureInfo.InvariantCulture, out ulong id) || id == 0) return;
            string verb = f[1];
            if (_self == _host)
            {
                if (_stage != Stage.Voting || _id != id || f.Length != 3 || !HasSeat(from) || now >= _until) return;
                if (verb == "no") Stop("declined", now);
                else if (verb == "yes") _yes.Add(from);
                return;
            }
            if (from != _host) return;
            if (verb == "ask")
            {
                if (id <= _highest || f.Length < 5 || f[3] != _seats || !HasSeat(_self) || !HasSeat(_host)) return;
                Vec3? at = null;
                if (f[4] == "travel" && f.Length == 8)
                {
                    if (!WaypointNotice.TryParse(string.Join(" ", f, 5, 3), out at) || !at.HasValue || !ValidDestination(at)) return;
                }
                else if (f[4] != "rest" || f.Length != 5) return;
                Start(id, new TravelPlan(at), now);
                if (blocked) Answer(false);
                return;
            }
            if (verb == "cancel" && f.Length == 4 && id >= _highest)
            {
                if (id == _id && Voting) Stop(f[3], now);
                _highest = id; // a reordered ask must not reopen a cancelled round
            }
            if (verb == "go" && f.Length == 3 && Voting && id == _id && _reply == true && !blocked && now < _until)
                Agree(now);
        }

        bool HasSeat(byte id) => ("," + _seats + ",").Contains("," + id.ToString(CultureInfo.InvariantCulture) + ",");
        void Agree(long now)
        {
            _stage = Stage.Agreed; _transition = _plan; _nextSend = 0; _until = now + EndMs;
            Note = "Everyone is ready.";
        }
        void Stop(string why, long now)
        {
            _stage = Stage.Cancelled; _reason = why; _transition = null; _nextSend = 0; _until = now + EndMs;
            Note = why == "timeout" ? "Ready check expired. Everyone must answer Y."
                 : why == "roster" ? "Ready check cancelled. The posse changed."
                 : why == "declined" ? "Ready check declined." : "Ready check cancelled.";
        }

        public string Outgoing(long now, out byte to)
        {
            to = _self == _host ? Protocol.Broadcast : _host;
            if (_stage == Stage.Voting && _self == _host && _yes.Count == _seats.Count(c => c == ',') + 1) Agree(now);
            if (_stage == Stage.Idle || now < _nextSend) return null;
            _nextSend = now + RetryMs;
            string id = _id.ToString(CultureInfo.InvariantCulture);
            if (_self != _host)
                return Voting && _reply.HasValue ? "R1 " + (_reply.Value ? "yes " : "no ") + id : null;
            if (_stage == Stage.Agreed) return "R1 go " + id;
            if (_stage == Stage.Cancelled) return "R1 cancel " + id + " " + _reason;
            return "R1 ask " + id + " " + _seats + " " + (_plan.Destination.HasValue ? "travel " + WaypointNotice.Encode(_plan.Destination.Value) : "rest");
        }
    }
}
