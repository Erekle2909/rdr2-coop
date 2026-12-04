using System;
using System.Collections.Generic;
using System.Globalization;
using System.Linq;

namespace RDR2Coop.Net
{
    public static class PosseLootRules
    {
        public const float Range = 75f;
        public const int MaxCents = GiftLedger.MaxCents;
        public static bool Active(PlayerState p) => (p.Flags & (StateFlags.Dead | StateFlags.Downed | StateFlags.InCutscene | StateFlags.ScreenFaded | StateFlags.InMission)) == 0;
        public static bool Near(PlayerState a, PlayerState b) => Active(a) && Active(b) && Vec3.Distance(a.Position, b.Position) <= Range;
        public static int ShareCents(int earned, int percent) => earned <= 0 || percent < 1 || percent > 100 ? 0
            : (int)Math.Min(MaxCents, (long)earned * percent / 100);
    }

    // The wallet and the local pickup/completion event can arrive in either order. Match them in
    // one short window. Internal credits are tracked independently of the mission party's counter.
    public sealed class LootCashWindow
    {
        const int WindowMs = 1200;
        int _cash = -1, _pending;
        long _lastGrant, _unseenGrant, _lastSample = -1, _pendingAt, _evidenceAt = -10000;
        bool _active;
        public int Sample(int cash, long grantTotal, bool eligible, bool evidence, long now)
        {
            if (cash < 0 || grantTotal < 0) { _cash = -1; _active = false; return 0; }
            if (_cash < 0 || grantTotal < _lastGrant) { _cash = cash; _lastGrant = grantTotal; _unseenGrant = 0; _active = false; }
            int increase = Math.Max(0, cash - _cash);
            _unseenGrant += grantTotal - _lastGrant;
            int internalCents = (int)Math.Min(increase, _unseenGrant);
            increase -= internalCents; _unseenGrant -= internalCents;
            bool continuous = _active && now >= _lastSample && now - _lastSample <= WindowMs;
            _cash = cash; _lastGrant = grantTotal; _lastSample = now; _active = eligible;
            if (!eligible || !continuous) { _pending = 0; _evidenceAt = -10000; return 0; }
            if (now - _pendingAt > WindowMs) _pending = 0;
            if (evidence) _evidenceAt = now;
            if (increase > 0)
            {
                if (_pending == 0) _pendingAt = now;
                _pending = (int)Math.Min(int.MaxValue, (long)_pending + increase);
            }
            if (_pending == 0 || now - _evidenceAt > WindowMs) return 0;
            int earned = _pending;
            _pending = 0; _evidenceAt = -10000;
            return earned;
        }
    }

    public readonly struct LootDelivery
    {
        public readonly byte To;
        public readonly string Text;
        public LootDelivery(byte to, string text) { To = to; Text = text; }
    }

    // Recipient-issued tickets bind each grant to a particular pair of live seats and a short time
    // window. An older client never advertises a ticket. Sequence numbers survive ticket rotation.
    public sealed class PosseLootLedger
    {
        const int TicketMs = 6000, RetryMs = 750, ExpireMs = 3000, MaxPending = 64;
        static readonly CultureInfo Inv = CultureInfo.InvariantCulture;
        sealed class Peer
        {
            public ulong Local, Previous, Remote, SeenBits;
            public long LocalAt, PreviousUntil, RemoteAt, NextHello;
            public uint NextSeq, Highest;
        }
        sealed class Pending
        {
            public LootDelivery Packet;
            public ulong Ticket;
            public long At, Sent;
        }
        readonly byte _self;
        readonly Func<ulong> _newTicket;
        readonly Dictionary<byte, Peer> _peers = new Dictionary<byte, Peer>();
        readonly Dictionary<(byte, uint), Pending> _pending = new Dictionary<(byte, uint), Pending>();
        public PosseLootLedger(byte self, Func<ulong> newTicket) { _self = self; _newTicket = newTicket; }

        public void Drop(byte peer)
        {
            _peers.Remove(peer);
            foreach (var key in _pending.Keys.Where(k => k.Item1 == peer).ToArray()) _pending.Remove(key);
        }

        static string Prefix(byte to, string verb, ulong ticket) => "L1 " + to.ToString(Inv) + " " + verb + " " + ticket.ToString("X16", Inv);
        public List<LootDelivery> Update(IEnumerable<byte> roster, long now)
        {
            var result = new List<LootDelivery>();
            var seats = new HashSet<byte>(roster.Where(p => p != 0 && p != Protocol.Broadcast && p != _self));
            foreach (var gone in _peers.Keys.Where(p => !seats.Contains(p)).ToArray()) Drop(gone);
            foreach (byte id in seats)
            {
                if (!_peers.TryGetValue(id, out var p)) _peers[id] = p = new Peer();
                if (p.Local == 0 || now - p.LocalAt >= TicketMs)
                {
                    p.Previous = now - p.LocalAt < TicketMs + ExpireMs ? p.Local : 0;
                    p.PreviousUntil = p.LocalAt + TicketMs + ExpireMs;
                    p.Local = _newTicket(); p.LocalAt = now; p.NextHello = now;
                }
                if (p.Local != 0 && now >= p.NextHello)
                {
                    p.NextHello = now + 1800;
                    result.Add(new LootDelivery(id, Prefix(id, "H", p.Local)));
                }
            }
            foreach (var entry in _pending.ToArray())
            {
                var p = entry.Value;
                if (now - p.At >= ExpireMs) { _pending.Remove(entry.Key); continue; }
                if (now - p.Sent < RetryMs) continue;
                result.Add(p.Packet); p.Sent = now;
            }
            return result;
        }

        public List<LootDelivery> Share(int cents, IEnumerable<byte> eligible, long now)
        {
            var result = new List<LootDelivery>();
            if (cents <= 0 || cents > PosseLootRules.MaxCents) return result;
            foreach (byte to in eligible.Distinct())
            {
                if (!_peers.TryGetValue(to, out var p) || p.Remote == 0 || now - p.RemoteAt > TicketMs || _pending.Count >= MaxPending) continue;
                uint seq = ++p.NextSeq;
                if (seq == 0) seq = ++p.NextSeq;
                var packet = new LootDelivery(to, Prefix(to, "P", p.Remote) + " " + seq.ToString(Inv) + " " + cents.ToString(Inv));
                _pending[(to, seq)] = new Pending { Packet = packet, Ticket = p.Remote, At = now, Sent = now };
                result.Add(packet);
            }
            return result;
        }

        public List<LootDelivery> Receive(byte from, string text, bool eligible, Func<int, bool> credit, long now)
        {
            var result = new List<LootDelivery>();
            if (!_peers.TryGetValue(from, out var p) || text == null || text.Length > 64) return result;
            var f = text.Split(' ');
            if (f.Length < 4 || f[0] != "L1" || !byte.TryParse(f[1], NumberStyles.None, Inv, out byte to) || to != _self
                || f[3].Length != 16 || !ulong.TryParse(f[3], NumberStyles.AllowHexSpecifier, Inv, out ulong ticket) || ticket == 0) return result;
            if (f[2] == "H" && f.Length == 4) { p.Remote = ticket; p.RemoteAt = now; return result; }
            if (f.Length < 5 || !uint.TryParse(f[4], NumberStyles.None, Inv, out uint seq) || seq == 0) return result;
            if (f[2] == "A" && f.Length == 5)
            {
                if (_pending.TryGetValue((from, seq), out var pay) && pay.Ticket == ticket) _pending.Remove((from, seq));
                return result;
            }
            if (f[2] != "P" || f.Length != 6
                || !(ticket == p.Local && now - p.LocalAt < TicketMs + ExpireMs || ticket == p.Previous && now < p.PreviousUntil)
                || !int.TryParse(f[5], NumberStyles.None, Inv, out int amount) || amount <= 0 || amount > PosseLootRules.MaxCents) return result;
            int ahead = unchecked((int)(seq - p.Highest));
            if (p.Highest != 0 && ahead <= -64) return result;
            bool taken = p.Highest != 0 && ahead <= 0 && (p.SeenBits & (1UL << -ahead)) != 0;
            if (!taken)
            {
                // An offer first received outside range/at a table stays declined if retried later.
                // A temporary wallet failure may be retried while this ticket is still current.
                if (eligible && (credit == null || !credit(amount))) return result;
                if (p.Highest == 0 || ahead > 0)
                {
                    p.SeenBits = ahead >= 64 ? 1 : (p.SeenBits << ahead) | 1UL;
                    p.Highest = seq;
                }
                else p.SeenBits |= 1UL << -ahead;
            }
            result.Add(new LootDelivery(from, Prefix(from, "A", ticket) + " " + seq.ToString(Inv)));
            return result;
        }
    }
}
