using System;
using System.Collections.Generic;
using System.Globalization;
using System.Linq;

namespace RDR2Coop.Net
{
    public static class SupportRules
    {
        public const float Reach = 2.5f;
        public const int ReviveMs = 2800, ContactMs = 900;
        const StateFlags Away = StateFlags.Dead | StateFlags.ScreenFaded | StateFlags.InCutscene;
        public static bool Nearby(PlayerState helper, PlayerState patient, bool revive) =>
            (helper.Flags & (Away | StateFlags.Downed | StateFlags.Mounted)) == 0 && (patient.Flags & (Away | StateFlags.Mounted)) == 0
            && helper.VehicleId == 0 && patient.VehicleId == 0 && ((patient.Flags & StateFlags.Downed) != 0) == revive
            && Vec3.Distance(helper.Position, patient.Position) <= Reach;
        public static byte NearestDown(PlayerState helper, IEnumerable<byte> peers, Func<byte, PlayerState?> stateOf)
        {
            byte selected = 0;
            float best = float.MaxValue;
            foreach (byte id in peers)
            {
                var peer = stateOf(id);
                if (!peer.HasValue || !Nearby(helper, peer.Value, true)) continue;
                float distance = Vec3.Distance(helper.Position, peer.Value.Position);
                if (distance < best || distance == best && id < selected) { best = distance; selected = id; }
            }
            return selected;
        }
        public static bool Steady(PlayerState helper, Vec3 start) => helper.Velocity.Length < 1.2f && Vec3.Distance(helper.Position, start) <= 0.85f
            && (helper.Pose & (PoseFlags.Aiming | PoseFlags.Falling | PoseFlags.Jumping | PoseFlags.Ragdoll | PoseFlags.Diving | PoseFlags.Swimming | PoseFlags.Climbing)) == 0;
        public static string Revive(byte to, char kind, ulong token) => "R1 " + to.ToString(CultureInfo.InvariantCulture) + " " + kind + " " + token.ToString("X16");
        public static bool ReadRevive(string text, byte self, out char kind, out ulong token)
        {
            kind = '\0'; token = 0;
            if (text == null || text.Length > 32) return false;
            var f = text.Split(' ');
            if (f.Length != 4 || f[0] != "R1" || !byte.TryParse(f[1], NumberStyles.None, CultureInfo.InvariantCulture, out byte to) || to != self
                || f[2].Length != 1 || "BFXA".IndexOf(f[2][0]) < 0 || f[3].Length != 16
                || !ulong.TryParse(f[3], NumberStyles.HexNumber, CultureInfo.InvariantCulture, out token) || token == 0) return false;
            kind = f[2][0]; return true;
        }
    }

    // Each downed player times the helper independently. A finish message cannot create a revive.
    public sealed class ReviveClock
    {
        public byte Helper { get; private set; }
        public long Started { get; private set; }
        ulong _token;
        long _lastContact;
        readonly Queue<(byte helper, ulong token)> _ended = new Queue<(byte, ulong)>();
        public void Cancel()
        {
            if (Helper != 0)
            {
                if (_ended.Count >= 64) _ended.Dequeue();
                _ended.Enqueue((Helper, _token));
            }
            Helper = 0; _token = 0;
        }
        public void Tick(bool eligible, long now)
        {
            if (Helper != 0 && (!eligible || now < _lastContact || now - _lastContact > SupportRules.ContactMs || now - Started > SupportRules.ReviveMs + 2200)) Cancel();
        }
        public bool Observe(byte from, ulong token, char kind, bool eligible, long now)
        {
            if (from == 0 || token == 0 || _ended.Contains((from, token))) return false;
            if (Helper == from && _token == token && kind == 'X') { Cancel(); return false; }
            if (Helper != 0 && (now - _lastContact > SupportRules.ContactMs || now - Started > SupportRules.ReviveMs + 2200)) Cancel();
            if (Helper == 0 && kind == 'B' && eligible && !_ended.Contains((from, token)))
            { Helper = from; Started = now; _token = token; }
            if (Helper != from || _token != token) return false;
            if (!eligible) { Cancel(); return false; }
            if (kind != 'B' && kind != 'F') return false;
            _lastContact = now;
            if (kind != 'F' || now - Started < SupportRules.ReviveMs) return false;
            Cancel(); return true;
        }
    }

    public enum SupportItem : byte { None, Tonic, Ammo }

    // One handoff per direction/peer. The sender debits only after a valid ready response. A receiver
    // remembers the committed outcome before answering, so retries cannot grant or reimburse twice.
    public sealed class SupplyExchange
    {
        const int LimitMs = 9000, RetryMs = 600;
        public readonly struct Message
        {
            public readonly byte To; public readonly string Text;
            public Message(byte to, string text) { To = to; Text = text; }
        }
        sealed class Transfer { public uint Seq; public SupportItem Item; public char Step; public long Started, Sent; }
        sealed class Peer
        {
            public ulong Local, Remote;
            public uint Next, Seen; public long Hello;
            public Transfer Out, In;
            public readonly Queue<long> Received = new Queue<long>();
        }
        readonly byte _self;
        readonly Func<ulong> _newToken;
        readonly Dictionary<byte, Peer> _peers = new Dictionary<byte, Peer>();
        static readonly CultureInfo Inv = CultureInfo.InvariantCulture;
        public SupplyExchange(byte self, Func<ulong> newToken) { _self = self; _newToken = newToken; }
        public bool Modern(byte peer) => _peers.TryGetValue(peer, out var p) && p.Remote != 0;
        public void Drop(byte id) => _peers.Remove(id);
        Message Pack(byte to, char step, ulong ticket, uint seq, SupportItem item) => new Message(to,
            "S1 " + to.ToString(Inv) + " " + step + " " + ticket.ToString("X16") + " " + seq.ToString(Inv) + " " + ((byte)item).ToString(Inv));
        public List<Message> Tick(IEnumerable<byte> roster, long now)
        {
            var result = new List<Message>();
            var seats = new HashSet<byte>(roster.Where(id => id != _self && id != 0 && id != Protocol.Broadcast));
            foreach (byte missing in _peers.Keys.Where(id => !seats.Contains(id)).ToArray()) Drop(missing);
            foreach (byte id in seats)
            {
                if (!_peers.TryGetValue(id, out var p)) _peers[id] = p = new Peer { Local = _newToken() };
                if (now >= p.Hello) { result.Add(Pack(id, 'H', p.Local, 0, SupportItem.None)); p.Hello = now + (p.Remote == 0 ? 1200 : 5000); }
                var o = p.Out;
                if (o == null) continue;
                if (now - o.Started >= LimitMs) { p.Out = null; continue; }
                if (now - o.Sent >= RetryMs) { o.Sent = now; result.Add(Pack(id, o.Step, p.Remote, o.Seq, o.Item)); }
            }
            return result;
        }
        public Message? Offer(byte to, SupportItem item, bool eligible, long now)
        {
            if (!eligible || !Modern(to) || (item != SupportItem.Tonic && item != SupportItem.Ammo)) return null;
            var p = _peers[to];
            if (p.Out != null || p.Next == uint.MaxValue) return null;
            var o = p.Out = new Transfer { Seq = ++p.Next, Step = 'O', Item = item, Started = now, Sent = now };
            return Pack(to, o.Step, p.Remote, o.Seq, item);
        }
        public Message? Receive(byte from, string text, bool nearby, Func<SupportItem,bool> take, Func<SupportItem,bool> give, long now)
        {
            if (!_peers.TryGetValue(from, out var p) || text == null || text.Length > 56) return null;
            var f = text.Split(' ');
            if (f.Length != 6 || f[0] != "S1" || !byte.TryParse(f[1], NumberStyles.None, Inv, out byte to) || to != _self || f[2].Length != 1
                || f[3].Length != 16 || !ulong.TryParse(f[3], NumberStyles.HexNumber, Inv, out ulong ticket) || ticket == 0
                || !uint.TryParse(f[4], NumberStyles.None, Inv, out uint seq) || !byte.TryParse(f[5], NumberStyles.None, Inv, out byte value)) return null;
            var item = (SupportItem)value; char step = f[2][0];
            if (step == 'H' && seq == 0 && value == 0)
            {
                if (p.Remote == 0) p.Remote = ticket;
                return null;
            }
            if (seq == 0 || (item != SupportItem.Ammo && item != SupportItem.Tonic)) return null;
            if (ticket == p.Local && (step == 'O' || step == 'C'))
            {
                var incoming = p.In;
                if (step == 'O' && seq > p.Seen)
                {
                    p.Seen = seq;
                    incoming = p.In = new Transfer { Seq = seq, Item = item, Step = nearby ? 'R' : 'N', Started = now };
                }
                if (incoming == null || incoming.Seq != seq || incoming.Item != item) return null;
                if (incoming.Step == 'R' && (!nearby || now - incoming.Started >= LimitMs)) incoming.Step = 'N';
                if (step == 'C' && incoming.Step == 'R')
                {
                    while (p.Received.Count > 0 && now - p.Received.Peek() >= 60000) p.Received.Dequeue();
                    bool accepted = p.Received.Count < 12 && give != null && give(item);
                    if (accepted) p.Received.Enqueue(now);
                    incoming.Step = accepted ? 'A' : 'N';
                }
                return Pack(from, incoming.Step, ticket, seq, item);
            }
            var o = p.Out;
            if (ticket != p.Remote || o == null || o.Seq != seq || o.Item != item || now - o.Started >= LimitMs) return null;
            if (step == 'R')
            {
                if (o.Step == 'O')
                {
                    if (!nearby || take == null || !take(item)) { p.Out = null; return null; }
                    o.Step = 'C';
                }
                o.Sent = now;
                return Pack(from, 'C', ticket, seq, item);
            }
            if (step == 'N' || (step == 'A' && o.Step == 'C'))
            {
                p.Out = null;
                if (step == 'N' && o.Step == 'C') give?.Invoke(item);
            }
            return null;
        }
    }
}
