using System;
using System.Collections.Generic;
using System.Globalization;
using System.Linq;
using System.Threading;

namespace RDR2Coop.Net
{
    public enum PosseJobKind { Hideout, Bounty }
    public enum PosseJobStage { Idle, Travel, Fighting, Deliver, Completed, Aborted }

    public readonly struct JobDelivery
    {
        public readonly byte To;
        public readonly string Text;
        public JobDelivery(byte to, string text) { To = to; Text = text; }
    }

    // The relay identifies the sending seat. A fresh host challenge for each seat and a guest
    // session nonce prevent old datagrams from following a recycled player ID onto its new owner.
    public sealed class PosseJobBook
    {
        public const int MaxActors = 24, TerminalMs = 15000;
        const int RetryMs = 750, FreshMs = 5000, MinResultMs = 3500;
        static readonly CultureInfo Inv = CultureInfo.InvariantCulture;
        static long _lastChallenge;
        sealed class Peer
        {
            public ulong HostKey, GuestKey, LastRequest;
            public long Pulse, NextChallenge;
            public bool Owed;
        }
        readonly Dictionary<byte, Peer> _peers = new Dictionary<byte, Peer>();
        readonly HashSet<byte> _seats = new HashSet<byte>();
        readonly Queue<long> _credits = new Queue<long>();
        byte _self, _host, _requester;
        ulong _guestKey, _hostKey, _requestId, _paidId;
        long _revision, _nextSend, _until, _requestUntil, _lastPulse, _lastState, _offerUntil;
        bool _blocked, _owed, _dead, _offered, _peerConfirmed;
        PosseJobStage _receivedStage;
        PosseJobKind? _request;
        public ulong Id { get; private set; }
        public PosseJobKind Kind { get; private set; }
        public PosseJobStage Stage { get; private set; }
        public Vec3 Camp { get; private set; }
        public Vec3 Drop { get; private set; }
        public int Total { get; private set; }
        public int Remaining { get; private set; }
        public int RewardCents => Stage != PosseJobStage.Completed ? 0 : Kind == PosseJobKind.Hideout ? 3500 : _dead ? 4500 : 6000;
        public bool Active => Stage == PosseJobStage.Travel || Stage == PosseJobStage.Fighting || Stage == PosseJobStage.Deliver;
        bool IsHost => _self != 0 && _self == _host;

        // Runtime messages tied to one particular job actor use the same established seat as
        // its snapshots. An unconfirmed challenge is insufficient for either endpoint.
        public bool TryPeerKey(byte peer, out ulong hostKey, out ulong guestKey)
        {
            hostKey = guestKey = 0;
            if (IsHost && _peers.TryGetValue(peer, out var p) && p.GuestKey != 0)
            { hostKey = p.HostKey; guestKey = p.GuestKey; return true; }
            if (!IsHost && peer != 0 && peer == _host && _peerConfirmed)
            { hostKey = _hostKey; guestKey = _guestKey; return true; }
            return false;
        }

        static ulong NewChallenge()
        {
            long previous, next;
            do
            {
                previous = Interlocked.Read(ref _lastChallenge);
                next = Math.Max(previous + 1, DateTime.UtcNow.Ticks);
            } while (Interlocked.CompareExchange(ref _lastChallenge, next, previous) != previous);
            return (ulong)next;
        }

        public void Clear()
        {
            _peers.Clear(); _seats.Clear();
            _self = _host = _requester = 0;
            _hostKey = _guestKey = _requestId = _paidId = Id = 0;
            _revision = _nextSend = _until = _requestUntil = _lastPulse = _lastState = _offerUntil = 0;
            _blocked = _owed = _dead = _offered = _peerConfirmed = false; _request = null;
            Stage = _receivedStage = PosseJobStage.Idle; Total = Remaining = 0; Camp = Drop = default;
        }

        public void Context(byte self, byte host, IEnumerable<byte> roster, bool story, long now)
        {
            if (self != _self || host != _host) Clear();
            _seats.Clear();
            if (roster != null)
                foreach (byte id in roster) if (id > 0 && id < Protocol.Broadcast) _seats.Add(id);
            if (!_seats.Contains(host) || !_seats.Contains(self)) { Clear(); return; }
            _self = self; _host = host; _blocked = story;
            if (_guestKey == 0) _guestKey = BitConverter.ToUInt64(Guid.NewGuid().ToByteArray(), 0) | 1UL;
            if (IsHost)
            {
                foreach (byte id in _seats)
                    if (id != self && !_peers.ContainsKey(id))
                    {
                        _peers.Add(id, new Peer { HostKey = NewChallenge() });
                        _nextSend = 0;
                    }
                if (_peers.Keys.Any(id => !_seats.Contains(id)))
                    foreach (byte id in _peers.Keys.Where(id => !_seats.Contains(id)).ToArray()) _peers.Remove(id);
                if (_requester != 0 && !_seats.Contains(_requester)) _request = null;
                if (story && Active) Abort(now);
                if (Terminal && (now >= _until || now >= _until - TerminalMs + MinResultMs && !_owed && !_peers.Values.Any(p => p.Owed)))
                { Stage = PosseJobStage.Idle; Changed(); }
            }
            else if (Stage != PosseJobStage.Idle && (story || now - _lastState > FreshMs))
            {
                // Keep the revision watermark. A later fresh copy can restore the current display.
                Stage = PosseJobStage.Idle; _offered = false;
            }
            if (story || now >= _requestUntil) _request = null;
        }

        bool Terminal => Stage == PosseJobStage.Completed || Stage == PosseJobStage.Aborted;
        static bool Known(PosseJobKind kind) => kind == PosseJobKind.Hideout || kind == PosseJobKind.Bounty;
        static bool Valid(Vec3 at) => Math.Abs(at.X) <= 20000 && Math.Abs(at.Y) <= 20000 &&
            Math.Abs(at.Z) <= 20000 && (at.X != 0 || at.Y != 0);
        void Changed() { _revision++; _nextSend = 0; }

        public bool Request(PosseJobKind kind, long now)
        {
            if (IsHost || _host == 0 || _blocked || Stage != PosseJobStage.Idle || _request.HasValue || !Known(kind)) return false;
            _requestId++; _request = kind; _requestUntil = now + FreshMs; _nextSend = 0;
            return true;
        }

        public PosseJobKind? TakeRequest(out byte from)
        {
            from = _requester;
            if (!IsHost) return null;
            var kind = _request; _request = null; _requester = 0;
            return kind;
        }
        public PosseJobKind? TakeRequest() => TakeRequest(out _);

        public bool Begin(PosseJobKind kind, Vec3 camp, Vec3 drop, int total, long now)
        {
            if (!IsHost || _blocked || Stage != PosseJobStage.Idle || !Known(kind) || !Valid(camp) || !Valid(drop)
                || total < 1 || total > MaxActors) return false;
            Id++; Kind = kind; Camp = camp; Drop = drop; Total = Remaining = total;
            Stage = PosseJobStage.Travel; _dead = _owed = false; _request = null;
            foreach (var peer in _peers.Values) peer.Owed = false;
            Changed(); return true;
        }

        public bool Arrive(long now)
        {
            if (!IsHost || _blocked || Stage != PosseJobStage.Travel) return false;
            Stage = PosseJobStage.Fighting; Changed(); return true;
        }

        // Called only by the host's world sampler, on the tracked originals. No guest progress,
        // kill counts, target posture or delivery coordinates are accepted from the wire.
        public bool Observe(int remaining, bool targetDead, bool targetTied, bool delivered, long now)
        {
            if (!IsHost || _blocked || (Stage != PosseJobStage.Fighting && Stage != PosseJobStage.Deliver)
                || remaining < 0 || remaining > Remaining) return false;
            if (Kind == PosseJobKind.Bounty && !targetDead && !_dead && remaining == 0) return false;
            bool dead = Kind == PosseJobKind.Bounty && (_dead || targetDead);
            bool captured = Kind == PosseJobKind.Bounty && (dead || targetTied);
            bool deliveryConfirmed = captured && delivered && (dead ? targetDead : targetTied);
            var next = Kind == PosseJobKind.Hideout && remaining == 0 || deliveryConfirmed
                ? PosseJobStage.Completed : captured ? PosseJobStage.Deliver : PosseJobStage.Fighting;
            if (remaining == Remaining && next == Stage && dead == _dead) return false;
            Remaining = remaining; Stage = next; _dead = dead;
            if (Stage == PosseJobStage.Completed)
            {
                _owed = true; _until = now + TerminalMs;
                foreach (var p in _peers.Values) p.Owed = true;
            }
            Changed(); return true;
        }

        public bool Abort(long now)
        {
            if (!IsHost || !Active) return false;
            Stage = PosseJobStage.Aborted; _until = now + TerminalMs;
            Changed(); return true;
        }

        static string Wire(FormattableString fields) => fields.ToString(Inv);
        static bool U(string s, out ulong n) => ulong.TryParse(s, NumberStyles.None, Inv, out n);
        static bool N(string s, out long n) => long.TryParse(s, NumberStyles.None, Inv, out n);
        static bool I(string s, out int n) => int.TryParse(s, NumberStyles.None, Inv, out n);
        static bool Point(string[] f, int at, out Vec3 point)
        {
            point = default;
            if (!float.TryParse(f[at], NumberStyles.Float, Inv, out float x)
                || !float.TryParse(f[at + 1], NumberStyles.Float, Inv, out float y)
                || !float.TryParse(f[at + 2], NumberStyles.Float, Inv, out float z)) return false;
            point = new Vec3(x, y, z); return Valid(point);
        }

        public void Receive(byte from, string text, long now)
        {
            if (_host == 0 || from == _self || !_seats.Contains(from) || text == null || text.Length > 260) return;
            var f = text.Split(' ');
            if (f.Length < 3 || f[0] != "J1" || !U(f[2], out ulong h) || h == 0) return;
            if (IsHost)
            {
                if (!_peers.TryGetValue(from, out var p) || h != p.HostKey || f.Length < 5
                    || !U(f[3], out ulong g) || g == 0) return;
                if (f[1] == "A" && f.Length == 5 && N(f[4], out long pulse) && pulse > 0)
                {
                    // A replacement guest that did not produce a roster edge must answer a fresh
                    // challenge. Its predecessor's unpaid entitlement cannot follow it.
                    if (p.GuestKey != 0 && p.GuestKey != g)
                    {
                        _peers[from] = new Peer { HostKey = NewChallenge() };
                        _nextSend = 0; return;
                    }
                    if (p.GuestKey == 0) _nextSend = 0;
                    p.GuestKey = g; p.Pulse = Math.Max(p.Pulse, pulse); return;
                }
                if (g != p.GuestKey) return;
                if (f[1] == "R" && f.Length == 5 && U(f[4], out ulong paid) && paid == Id && Stage == PosseJobStage.Completed)
                { p.Owed = false; return; }
                if (f[1] == "Q" && f.Length == 7 && U(f[4], out ulong request) && request > p.LastRequest
                    && I(f[5], out int kind) && Known((PosseJobKind)kind) && U(f[6], out ulong prior) && prior == Id)
                {
                    p.LastRequest = request;
                    if (!_blocked && Stage == PosseJobStage.Idle && !_request.HasValue)
                    { _request = (PosseJobKind)kind; _requester = from; _requestUntil = now + FreshMs; }
                }
                return;
            }
            if (from != _host) return;
            if (f[1] == "H" && f.Length == 3 && h >= _hostKey)
            {
                if (h != _hostKey)
                {
                    _hostKey = h; _nextSend = _revision = 0;
                    Id = _paidId = 0; _offered = _peerConfirmed = false; Stage = _receivedStage = PosseJobStage.Idle;
                }
                return;
            }
            if (f[1] != "S" || h != _hostKey || f.Length < 8 || !U(f[3], out ulong guest) || guest != _guestKey
                || !N(f[4], out long echo) || echo <= 0 || echo > _lastPulse || now + 1 - echo > FreshMs
                || !U(f[5], out ulong id) || !N(f[6], out long revision) || revision < _revision
                || !I(f[7], out int value) || value < 0 || value > (int)PosseJobStage.Aborted || id < Id) return;
            var stage = (PosseJobStage)value;
            if (revision == _revision && (id != Id || stage != _receivedStage)) return;
            if (stage == PosseJobStage.Idle)
            {
                if (f.Length != 8) return;
                Stage = _receivedStage = stage; Id = id; _revision = revision; _offered = false; _lastState = now; _peerConfirmed = true; return;
            }
            if (f.Length != 19 || _blocked || id == 0 || revision == 0 || !I(f[8], out int rawKind) || !Known((PosseJobKind)rawKind)
                || !I(f[9], out int total) || total < 1 || total > MaxActors || !I(f[10], out int remaining) || remaining < 0 || remaining > total
                || (f[11] != "0" && f[11] != "1") || (f[12] != "0" && f[12] != "1") || !Point(f, 13, out Vec3 camp) || !Point(f, 16, out Vec3 drop)) return;
            var kindValue = (PosseJobKind)rawKind;
            bool isDead = f[11] == "1", offer = f[12] == "1";
            if (offer && stage != PosseJobStage.Completed || isDead && kindValue != PosseJobKind.Bounty
                || stage == PosseJobStage.Deliver && kindValue != PosseJobKind.Bounty
                || stage == PosseJobStage.Completed && kindValue == PosseJobKind.Hideout && remaining != 0) return;
            if (revision == _revision && (kindValue != Kind || total != Total || remaining != Remaining || isDead != _dead
                || !camp.Equals(Camp) || !drop.Equals(Drop))) return;
            Id = id; _revision = revision; Stage = _receivedStage = stage; Kind = kindValue; Total = total; Remaining = remaining;
            _dead = isDead; _offered = offer; Camp = camp; Drop = drop; _lastState = now; _request = null; _peerConfirmed = true;
            _offerUntil = echo - 1 + FreshMs;
            if (offer && _paidId != Id) _nextSend = 0;
        }

        bool Credit(Func<int, bool> apply, long now)
        {
            // Amounts are calculated locally. Bound credits even across reconnects to a host
            // that advertises implausibly many distinct completions in quick succession.
            while (_credits.Count > 0 && now - _credits.Peek() >= 60000) _credits.Dequeue();
            if (apply == null || _credits.Count >= GiftLedger.PerMinute || !apply(RewardCents)) return false;
            _credits.Enqueue(now); return true;
        }

        public List<JobDelivery> Outgoing(long now, Func<int, bool> credit)
        {
            var result = new List<JobDelivery>();
            if (_host == 0 || now < _nextSend) return result;
            _nextSend = now + (Stage == PosseJobStage.Idle && !_request.HasValue ? 1800 : RetryMs);
            if (IsHost)
            {
                if (Stage == PosseJobStage.Completed && _owed && !_blocked && now < _until && Credit(credit, now)) _owed = false;
                foreach (var entry in _peers)
                {
                    var p = entry.Value;
                    if (now >= p.NextChallenge)
                    {
                        result.Add(new JobDelivery(entry.Key, Wire($"J1 H {p.HostKey}")));
                        p.NextChallenge = now + (p.GuestKey == 0 ? RetryMs : 3000);
                    }
                    if (p.GuestKey == 0) continue;
                    string state = Wire($"J1 S {p.HostKey} {p.GuestKey} {p.Pulse} {Id} {_revision} {(int)Stage}");
                    if (Stage != PosseJobStage.Idle)
                        state += Wire($" {(int)Kind} {Total} {Remaining} {(_dead ? 1 : 0)} {(p.Owed && now < _until ? 1 : 0)} {Camp.X:R} {Camp.Y:R} {Camp.Z:R} {Drop.X:R} {Drop.Y:R} {Drop.Z:R}");
                    result.Add(new JobDelivery(entry.Key, state));
                }
            }
            else if (_hostKey != 0)
            {
                _lastPulse = now + 1;
                result.Add(new JobDelivery(_host, Wire($"J1 A {_hostKey} {_guestKey} {_lastPulse}")));
                if (_request.HasValue && !_blocked && now < _requestUntil)
                    result.Add(new JobDelivery(_host, Wire($"J1 Q {_hostKey} {_guestKey} {_requestId} {(int)_request.Value} {Id}")));
                if (_offered && !_blocked && now <= _offerUntil && Stage == PosseJobStage.Completed)
                {
                    if (_paidId != Id && Credit(credit, now)) _paidId = Id;
                    if (_paidId == Id) result.Add(new JobDelivery(_host, Wire($"J1 R {_hostKey} {_guestKey} {Id}")));
                }
            }
            return result;
        }
    }
}
