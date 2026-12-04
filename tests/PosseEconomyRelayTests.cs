using System;
using System.Collections.Generic;
using System.Diagnostics;
using System.Linq;
using RDR2Coop.Net;

static partial class NetTests
{
    // Set RDR2COOP_LEGACY_FAKEPLAYER to an older protocol-14 FakePlayer.dll to substitute its real process for seat four.
    static void ServerPosseEconomy(int port)
    {
        var links = new List<ServerLink>();
        Process oldProcess = null;
        try
        {
            foreach (string name in new[] { "Owner", "Collector", "Observer" })
            {
                links.Add(Link(port, name));
                Check(PumpUntil(() => links.All(l => l.Roster.Count == links.Count), links.ToArray()), "economy peer joined: " + name);
            }
            var clients = links.Select(l => new EconomyClient(l)).ToArray();
            var host = clients[0]; var collector = clients[1]; var observer = clients[2];
            string oldDll = Environment.GetEnvironmentVariable("RDR2COOP_LEGACY_FAKEPLAYER");
            ServerLink legacy = null;
            if (string.IsNullOrEmpty(oldDll)) { legacy = Link(port, "Legacy"); links.Add(legacy); }
            else
            {
                var start = new ProcessStartInfo("dotnet", $"\"{oldDll}\" 127.0.0.1 {port} pw partner walk --name Legacy --seconds 60")
                    { UseShellExecute = false, RedirectStandardOutput = true, RedirectStandardError = true, CreateNoWindow = true };
                oldProcess = Process.Start(start);
                oldProcess.BeginOutputReadLine(); oldProcess.BeginErrorReadLine();
            }
            var active = links.ToArray();
            void Until(Func<bool> condition, string why) => Check(PumpUntil(condition, active), why);
            Until(() => links.All(l => l.Roster.Count == 4), "four peers joined the economy room");
            byte legacyId = host.Link.Roster.Single(p => p.Name == "Legacy").Id;
            host.Move(0); collector.Move(10); observer.Move(20);
            legacy?.SendState(At(1, 4));
            Until(() => clients.All(c => c.States.Count == 4), "each new peer saw the baseline state packets");
            foreach (var c in clients) c.Send(c.Loot.Update(c.Link.Roster.Select(e => e.Id), c.Now));
            Until(() => clients.All(c => c.LootPackets >= 2), "three clients exchanged production loot tickets");

            var first = host.Earn(750);
            var second = collector.Earn(325);
            Check(first.Count == 2 && second.Count == 2 && !first.Concat(second).Any(d => d.To == legacyId), "unknown-peer capability excludes a fourth share");
            observer.DropReplyFrom = host.Id;
            host.Send(first); collector.Send(second); collector.Send(second);
            Until(() => observer.Credits >= 2 && collector.Credits >= 1 && host.Credits >= 1, "two simultaneous loot sources reached all eligible recipients");
            foreach (var c in clients) c.Now += 800;
            var retries = host.Loot.Update(host.Link.Roster.Select(p => p.Id), host.Now);
            Check(retries.Any(p => p.To == observer.Id), "a lost acknowledgement triggers a production retry");
            int retryPackets = observer.LootPackets;
            host.Send(retries); host.Send(first);
            Until(() => observer.LootPackets >= retryPackets + 2, "receiver handled the retried and replayed grant");
            Check(observer.Cents == 1075 && observer.Credits == 2 && collector.Cents == 750 && host.Cents == 325, "receipts pay once per real source");
            var wallet = new LootCashWindow();
            wallet.Sample(10000, 0, true, false, 100);
            Check(wallet.Sample(10000 + observer.Cents, observer.Cents, true, true, 150) == 0, "both mod credits stay out of the next loot event");

            var inFlight = host.Loot.Share(21, new[] { observer.Id }, host.Now).Single();
            observer.Move(160);
            Until(() => host.States[observer.Id].Position.X == 160 && collector.States[observer.Id].Position.X == 160, "distant position reached both looters");
            Check(!host.Earn(23).Any(d => d.To == observer.Id), "a distant fourth share cannot originate");
            int packets = observer.LootPackets;
            host.Send(new[] { inFlight, inFlight });
            Until(() => observer.LootPackets >= packets + 2, "late distance-crossing payments reached receiver");
            Check(observer.Cents == 1075 && observer.Credits == 2, "recipient distance check prevents the in-flight payout");

            var report = new PosseLawEvent { Id = 1, Culprit = collector.Id, Crime = LawRules.Murder, At = collector.Here.Position };
            observer.Move(20);
            Until(() => host.States[observer.Id].Position.X == 20, "opt-out test observer is nearby");
            packets = observer.LootPackets;
            host.Send(new[] { inFlight });
            Until(() => observer.LootPackets > packets, "old grant redelivered after re-entering range");
            Check(observer.Cents == 1075 && observer.Credits == 2, "re-entry cannot revive the previously declined payment");
            int messages = observer.LawPackets;
            host.Report(observer.Id, report);
            Until(() => observer.LawPackets > messages, "default-off law notice arrived");
            Check(observer.Charges == 0, "default settings leave witnesses uncharged");
            observer.LawEnabled = true;
            observer.Move(160);
            Until(() => host.States[observer.Id].Position.X == 160, "opt-in test observer is out of range");
            report.Id++; messages = observer.LawPackets;
            host.Report(observer.Id, report);
            Until(() => observer.LawPackets > messages, "far law notice arrived");
            Check(observer.Charges == 0, "distant accomplice is excluded even when opted in");
            observer.Move(20);
            Until(() => host.States[observer.Id].Position.X == 20, "observer rejoined nearby");
            observer.Bubbles = true;
            report.Id++; messages = observer.LawPackets;
            host.Report(observer.Id, report); host.Report(observer.Id, report);
            collector.Report(observer.Id, report);  // the same incident reported by its other legitimate source
            Until(() => observer.LawPackets >= messages + 3, "repeated and cross-source law reports arrived");
            Check(observer.Charges == 1 && collector.Charges == 0, "one optional accomplice charge, separate from the culprit's own law");
            observer.Now += PosseLawGate.IncidentMs + 1;
            report.Id++; report.Culprit = host.Id; messages = observer.LawPackets;
            collector.Report(observer.Id, report);
            Until(() => observer.LawPackets > messages, "an unrelated peer's accusation reached the gate");
            Check(observer.Charges == 1, "a peer cannot assign the owner's crime to the group");
            report.Id++; report.Culprit = collector.Id; messages = observer.LawPackets;
            observer.Bubbles = false;
            collector.Report(observer.Id, report);
            Until(() => observer.LawPackets > messages, "follower self-report reached classic area");
            Check(observer.Charges == 1, "the shared area's owner determines classic witnessed law");
            report.Id++; messages = observer.LawPackets; observer.Bubbles = true;
            collector.Report(observer.Id, report);
            Until(() => observer.LawPackets > messages, "bubble owner's own crime reached the observer");
            Check(observer.Charges == 2, "bubble owner can attest to a new crime in its own game");

            uint lastLegacy = host.States[legacyId].Seq;
            host.Link.SendNotice(legacyId, NoticeKind.SharedLaw, report.Format());
            host.Move(3); legacy?.SendState(At(lastLegacy + 1, 4));
            Until(() => host.States[legacyId].Seq != lastLegacy && observer.States[host.Id].Position.X == 3, "the fourth peer still exchanges ordinary gameplay after optional notices");
        }
        finally
        {
            if (oldProcess != null)
            {
                if (!oldProcess.HasExited) { oldProcess.Kill(); oldProcess.WaitForExit(); }
                oldProcess.Dispose();
            }
            Bye(links.ToArray());
        }
    }

    sealed class EconomyClient
    {
        public readonly ServerLink Link;
        public readonly PosseLootLedger Loot;
        public readonly Dictionary<byte, PlayerState> States = new Dictionary<byte, PlayerState>();
        readonly PosseLawGate _law = new PosseLawGate();
        public int Cents, Credits, Charges, LootPackets, LawPackets;
        public bool LawEnabled, Bubbles;
        public byte DropReplyFrom;
        public long Now = 100;
        public byte Id => Link.MyId;
        public PlayerState Here;
        public EconomyClient(ServerLink link)
        {
            Link = link;
            ulong ticket = (ulong)Id << 32;
            Loot = new PosseLootLedger(Id, () => ++ticket);
            Link.StateReceived += (from, state, at) => States[from] = state;
            Link.NoticeReceived += Receive;
        }
        public void Move(float x)
        {
            Here = At(Here.Seq + 1, x);
            Here.Health = 255; Here.Following = Link.IAmHost ? (byte)0 : Link.HostId;
            States[Id] = Here;
            Link.SendState(Here);
        }
        public List<LootDelivery> Earn(int cents) => Loot.Share(PosseLootRules.ShareCents(cents, 100),
            States.Where(p => PosseLootRules.Near(Here, p.Value)).Select(p => p.Key), Now);
        public void Send(IEnumerable<LootDelivery> packets)
        {
            foreach (var p in packets) Link.SendNotice(p.To, NoticeKind.PosseLoot, p.Text);
        }
        public void Report(byte to, PosseLawEvent incident) => Link.SendNotice(to, NoticeKind.SharedLaw, incident.Format());
        PlayerState? State(byte id) => States.TryGetValue(id, out var p) ? p : (PlayerState?)null;
        void Receive(byte from, NoticeMsg msg)
        {
            var sender = State(from);
            if (msg.Kind == NoticeKind.PosseLoot)
            {
                LootPackets++;
                var replies = Loot.Receive(from, msg.Text, sender.HasValue && PosseLootRules.Near(Here, sender.Value),
                    amount => { Credits++; Cents += amount; return true; }, Now);
                if (DropReplyFrom == from && replies.Count > 0) DropReplyFrom = 0;
                else Send(replies);
            }
            else if (msg.Kind == NoticeKind.SharedLaw)
            {
                LawPackets++;
                if (PosseLawEvent.TryParse(msg.Text, out var e)
                    && _law.Accept(from, Link.HostId, Id, e, sender, State(e.Culprit), Here.Position, LawEnabled, Now, Bubbles)) Charges++;
            }
        }
    }
}
