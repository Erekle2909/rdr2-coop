using System;
using System.Collections.Generic;
using System.Linq;
using RDR2Coop.Net;

static class PosseJobTests
{
    static readonly Vec3 Camp = new Vec3(-326.5f, 2160.25f, 77);
    static readonly Vec3 Sheriff = new Vec3(-276, 800, 114);

    sealed class Room
    {
        public readonly Dictionary<byte, PosseJobBook> Books = new Dictionary<byte, PosseJobBook>();
        public readonly Dictionary<byte, int> Cash = new Dictionary<byte, int>();
        public readonly List<(byte from, JobDelivery packet)> Sent = new List<(byte, JobDelivery)>();
        public byte HostId = 1;
        public long Now = 100;
        public bool Story, DropReceipts;
        public byte FailWallet;
        public PosseJobBook Host => Books[HostId];
        public Room(params byte[] seats)
        {
            foreach (var seat in seats) Join(seat);
            Run(2000);
        }
        public void Join(byte id)
        {
            Books[id] = new PosseJobBook(); Cash[id] = 0; Context();
        }
        public void Context()
        {
            foreach (var pair in Books) pair.Value.Context(pair.Key, HostId, Books.Keys, Story, Now);
        }
        public void Run(int ms)
        {
            long end = Now + ms;
            do
            {
                Context();
                foreach (var source in Books)
                {
                    bool Pay(int amount)
                    {
                        if (source.Key == FailWallet) return false;
                        Cash[source.Key] += amount; return true;
                    }
                    foreach (var packet in source.Value.Outgoing(Now, Pay))
                    {
                        Sent.Add((source.Key, packet));
                        if (DropReceipts && packet.Text.StartsWith("J1 R ", StringComparison.Ordinal)) continue;
                        if (Books.TryGetValue(packet.To, out var receiver)) receiver.Receive(source.Key, packet.Text, Now);
                    }
                }
                Now += 100;
            } while (Now < end);
        }
        public string Last(byte from, byte to, string verb) => Sent.Last(p => p.from == from && p.packet.To == to
            && p.packet.Text.StartsWith("J1 " + verb + " ", StringComparison.Ordinal)).packet.Text;
    }

    public static void Run(Action<bool, string> check)
    {
        foreach (int count in new[] { 2, 3, 4 })
        {
            var room = new Room(Enumerable.Range(1, count).Select(x => (byte)x).ToArray());
            var host = room.Host; var guest = room.Books[2];
            check(!guest.Begin(PosseJobKind.Hideout, Camp, Sheriff, 4, room.Now), "only host creates the job world");
            check(guest.Request(PosseJobKind.Hideout, room.Now), "a guest can request a job");
            room.Run(400);
            check(host.TakeRequest(out byte from) == PosseJobKind.Hideout && from == 2, "host receives one typed job request with real sender");
            string request = room.Last(2, 1, "Q");
            host.Receive(2, request, room.Now);
            check(host.TakeRequest() == null, "reordered retries cannot start another job");
            check(!host.Begin((PosseJobKind)10, Camp, Sheriff, 4, room.Now)
                && !host.Begin(PosseJobKind.Hideout, new Vec3(float.NaN, 1, 1), Sheriff, 4, room.Now)
                && !host.Begin(PosseJobKind.Hideout, Camp, Sheriff, 25, room.Now), "malformed job bounds rejected");
            check(host.Begin(PosseJobKind.Hideout, Camp, Sheriff, count + 2, room.Now), "host picks bounded camp and camp size");
            room.Run(200);
            check(room.Books.Values.All(b => b.Stage == PosseJobStage.Travel && b.Camp.X == Camp.X && b.Drop.Y == Sheriff.Y), "whole posse receives exact camp and sheriff");
            string traveling = room.Last(1, 2, "S");
            check(!guest.Arrive(room.Now) && !host.Observe(0, false, false, false, room.Now), "guest or pre-spawn progress is ignored");
            check(host.Arrive(room.Now) && !host.Arrive(room.Now), "one wave spawn transition");
            check(host.Observe(2, false, false, false, room.Now) && !host.Observe(3, false, false, false, room.Now)
                && !host.Observe(-1, false, false, false, room.Now), "host count only decreases on valid observations");
            room.Run(100);
            guest.Receive(1, traveling, room.Now);
            check(guest.Stage == PosseJobStage.Fighting && guest.Remaining == 2, "reordered older state cannot reopen travel");
            check(!guest.Observe(0, true, true, true, room.Now) && !guest.Abort(room.Now), "guests cannot invent kills or terminal states");
            room.DropReceipts = true;
            check(host.Observe(0, false, false, false, room.Now), "all host-observed outlaws gone completes the hideout");
            room.Run(4000);
            check(room.Cash.Values.All(c => c == 3500), "full reward once per player even with all receipts lost");
            string completed = room.Last(1, 2, "S");
            room.DropReceipts = false; room.Run(2200);
            check(room.Cash.Values.All(c => c == 3500) && host.Stage == PosseJobStage.Idle, "repeated receipt settles the job for replay");
            guest.Receive(1, completed, room.Now); host.Receive(2, request, room.Now);
            check(guest.Stage == PosseJobStage.Idle && host.TakeRequest() == null, "paid completion and previous request cannot reopen");
        }

        var bounty = new Room(1, 2); var h = bounty.Host;
        h.Begin(PosseJobKind.Bounty, Camp, Sheriff, 5, bounty.Now); h.Arrive(bounty.Now);
        check(!h.Observe(0, false, false, true, bounty.Now), "a supposedly living bounty must still be counted");
        h.Observe(4, false, false, true, bounty.Now);
        check(h.Stage == PosseJobStage.Fighting && h.RewardCents == 0, "an unrestrained living target near a sheriff does not pay");
        h.Observe(4, false, true, false, bounty.Now);
        check(h.Stage == PosseJobStage.Deliver, "host or guest's native tie moves shared bounty into delivery");
        bounty.Run(200); bounty.Join(3); bounty.Run(2000);
        check(bounty.Books[3].Stage == PosseJobStage.Deliver && bounty.Books[3].Remaining == 4, "late join sees current objective and remaining defenders");
        h.Observe(4, false, false, false, bounty.Now);
        check(h.Stage == PosseJobStage.Fighting, "escape or cutting rope reopens the capture");
        h.Observe(4, false, true, true, bounty.Now);
        bounty.FailWallet = 2; bounty.Run(600);
        check(bounty.Cash[1] == 6000 && bounty.Cash[2] == 0 && bounty.Cash[3] == 6000, "live delivery pays full share, temporary wallet failure stays unpaid");
        bounty.Join(4); bounty.FailWallet = 0; bounty.Run(2700);
        check(bounty.Cash[2] == 6000 && bounty.Cash[4] == 0, "retry funds failed wallet but a post-completion join cannot claim");
        bounty.Run(2500);
        h.Begin(PosseJobKind.Bounty, Camp, Sheriff, 3, bounty.Now); h.Arrive(bounty.Now);
        h.Observe(1, true, false, false, bounty.Now);
        check(h.Stage == PosseJobStage.Deliver && !h.Observe(1, false, false, true, bounty.Now), "a death requires a currently confirmed dead delivery");
        check(h.Observe(1, true, false, true, bounty.Now), "host-confirmed corpse brought to the sheriff completes the bounty");
        bounty.Run(2000);
        check(bounty.Cash[1] == 10500 && bounty.Cash[3] == 10500 && bounty.Cash[4] == 4500, "dead bounty pays its fixed lower reward to current posse");

        var interrupted = new Room(1, 2, 3);
        h = interrupted.Host; h.Begin(PosseJobKind.Hideout, Camp, Sheriff, 3, interrupted.Now); h.Arrive(interrupted.Now); interrupted.Run(300);
        interrupted.Books.Remove(3); interrupted.Context();
        check(h.Active, "guest disconnect does not destroy a host's active job");
        interrupted.Story = true; interrupted.Run(300);
        check(h.Stage == PosseJobStage.Aborted && interrupted.Cash.Values.All(c => c == 0) && !h.Observe(0, false, false, false, interrupted.Now), "story abort blocks progress and all money");
        interrupted.Run(4000);
        check(!h.Begin(PosseJobKind.Bounty, Camp, Sheriff, 2, interrupted.Now), "story blocks new job start");
        interrupted.Story = false; interrupted.Context(); h.Begin(PosseJobKind.Bounty, Camp, Sheriff, 2, interrupted.Now);
        interrupted.HostId = 2; interrupted.Books.Remove(1); interrupted.Context();
        check(interrupted.Host.Stage == PosseJobStage.Idle && interrupted.Host.Id == 0 && !interrupted.Host.Arrive(interrupted.Now), "host loss discards its job and world authority");

        var lost = new Room(1, 2, 3); h = lost.Host;
        check(h.TryPeerKey(2, out ulong priorHostKey, out ulong priorGuestKey) && priorHostKey != 0 && priorGuestKey != 0
            && lost.Books[2].TryPeerKey(1, out ulong agreedH, out ulong agreedG) && agreedH == priorHostKey && agreedG == priorGuestKey
            && !lost.Books[3].TryPeerKey(2, out _, out _), "only the two participating endpoints expose their established seat pair");
        h.Begin(PosseJobKind.Hideout, Camp, Sheriff, 1, lost.Now); h.Arrive(lost.Now); lost.Run(300);
        lost.FailWallet = 2; h.Observe(0, false, false, false, lost.Now); lost.Run(800);
        string pending = lost.Last(1, 2, "S");
        string hello = lost.Last(2, 1, "A");
        lost.Books.Remove(2); lost.Context(); lost.Join(2); lost.FailWallet = 0;
        check(!h.TryPeerKey(2, out _, out _) && !lost.Books[2].TryPeerKey(1, out _, out _), "recycled seat starts without established actor authority");
        lost.Books[2].Receive(1, pending, lost.Now); h.Receive(2, hello, lost.Now); lost.Run(2200);
        check(lost.Cash[2] == 0, "a recycled seat cannot spend a predecessor's receipt, greeting or completion");
        check(h.TryPeerKey(2, out ulong freshH, out ulong freshG) && freshH != priorHostKey && freshG != priorGuestKey
            && lost.Books[2].TryPeerKey(1, out agreedH, out agreedG) && agreedH == freshH && agreedG == freshG, "recycled seat installs an independent matching pair at both endpoints");

        var bad = new Room(1, 2, 3); h = bad.Host; var g = bad.Books[2];
        h.Begin(PosseJobKind.Hideout, Camp, Sheriff, 1, bad.Now); h.Arrive(bad.Now); bad.Run(300);
        string good = bad.Last(1, 2, "S");
        string corrupt(int i, string v) { var tokens = good.Split(' '); tokens[i] = v; return string.Join(" ", tokens); }
        foreach (string text in new[] { good.Substring(0, 20), corrupt(13, "NaN"), corrupt(14, "Infinity"),
            corrupt(7, "6"), corrupt(7, "5"), corrupt(10, "-1"), corrupt(10, "24"), corrupt(10, "0"), corrupt(12, "1"), new string('S', 400) })
        {
            g.Receive(1, text, bad.Now); check(g.Active && g.Remaining == 1, "malformed snapshot cannot alter active objective");
        }
        h.Observe(0, false, false, false, bad.Now);
        var offer = h.Outgoing(bad.Now, _ => true).Single(p => p.To == 2 && p.Text.StartsWith("J1 S ")).Text;
        g.Receive(3, offer, bad.Now); bad.Books[3].Receive(1, offer, bad.Now);
        check(g.Active && bad.Books[3].Active, "spoofed host identity and another recipient's offer rejected");
        g.Receive(1, offer, bad.Now + 7000);
        check(g.Active && !g.Outgoing(bad.Now + 7000, _ => { throw new Exception("stale payment"); }).Any(p => p.Text.StartsWith("J1 R ")), "expired recipient pulse rejects a delayed authentic completion");

        // A restarted host can have the same seat and a smaller sequence number than it used before.
        bad.Books[1] = new PosseJobBook(); bad.Context(); bad.Run(3300);
        check(g.Stage == PosseJobStage.Idle && g.Id == 0, "fresh host challenge resets old revision watermark");
        check(bad.Host.Begin(PosseJobKind.Hideout, Camp, Sheriff, 2, bad.Now), "a new host can immediately run an independent job");
        bad.Run(300);
        check(g.Stage == PosseJobStage.Travel && g.Total == 2, "job state resumes after host script reload");

        var legacyHost = new PosseJobBook();
        legacyHost.Context(1, 1, new byte[] { 1, 2 }, false, 100);
        legacyHost.Begin(PosseJobKind.Hideout, Camp, Sheriff, 1, 100);
        legacyHost.Arrive(200); legacyHost.Observe(0, false, false, false, 300);
        int local = 0;
        var legacyPackets = legacyHost.Outgoing(300, cents => { local += cents; return true; });
        check(local == 3500 && legacyPackets.All(p => p.Text.StartsWith("J1 H ")), "an unmodified peer sees an optional handshake and cannot block host pay");
        var notice = Protocol.NoticePacket(new NoticeMsg { Kind = (NoticeKind)39, Text = good }, 2);
        var read = Protocol.Read(notice, notice.Length);
        check(read.To == 2 && (byte)read.Notice.Kind == 39 && read.Notice.Text == good, "the complete targeted snapshot fits the existing protocol-14 notice");
        legacyHost.Context(1, 1, new byte[] { 1, 2 }, false, 300 + PosseJobBook.TerminalMs);
        check(legacyHost.Stage == PosseJobStage.Idle, "an older client never delays the next job past the bounded result window");
        Journey(check);
    }

    static void Journey(Action<bool, string> check)
    {
        var trip = new BountyJourney();
        Vec3 At(float metres) => new Vec3(metres, 10, 20);
        check(!trip.Begin(At(float.NaN), 1, 100) && !trip.Begin(At(20001), 1, 100), "invalid custody origin rejected");
        check(trip.Begin(At(0), 10, 100) && trip.Advance(At(4), 11, false, 800), "observed shoulder walk advances");
        check(!trip.Advance(At(6), 11, false, 900) && !trip.Advance(At(6), 9, false, 950) && trip.Position.X == 4,
            "duplicate and reordered movement cannot refresh custody or advance cargo");
        check(!trip.Advance(At(350), 12, true, 1000) && !trip.Active && !trip.Advance(At(5), 13, true, 1050),
            "teleport ends custody until a new physical pickup");
        trip.Begin(At(0), uint.MaxValue, 100);
        check(trip.Advance(At(20), 0, true, 1100) && trip.Advance(At(51), 1, true, 2550), "galloping and sequence rollover advance one journey");
        check(!trip.Advance(At(51), 1, true, 4200) && !trip.Advance(At(52), 2, true, 4300) && !trip.Active,
            "replayed movement cannot extend the bounded gap");
        trip.Begin(At(0), 1, 0);
        check(trip.Advance(At(2), 2, false, 20) && !trip.Advance(At(4), 3, false, 40),
            "packet-frequency jitter cannot turn into accumulated travel");
        trip.Begin(At(0), 1, 0);
        check(!trip.Advance(At(20), 2, false, 1000), "a shoulder cannot travel at mounted speed");
        trip.Begin(At(0), 1, 0); trip.Clear();
        check(!trip.Advance(At(1), 2, true, 500) && !trip.Active, "cleared custody cannot move cargo");
    }
}
