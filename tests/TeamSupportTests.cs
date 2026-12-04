using System;
using System.Linq;
using RDR2Coop.Net;

static class TeamSupportTests
{
    public static void Run(Action<bool,string> check)
    {
        var a = new PlayerState();
        var b = new PlayerState { Flags = StateFlags.Downed, Position = new Vec3(2.5f, 0, 0) };
        check(SupportRules.Nearby(a, b, true) && !SupportRules.Nearby(a, b, false), "only the downed party member can receive a revive at the boundary");
        var seats = new byte[] { 3, 4, 2 };
        var nearer = new PlayerState { Flags = StateFlags.Downed, Position = new Vec3(1,0,0) };
        check(SupportRules.NearestDown(a, seats, id => id == 4 ? b : nearer) == 2, "quad revive picks the closest advertised patient and breaks equal distances by seat");
        check(SupportRules.NearestDown(a, seats, id => id == 4 ? b : (PlayerState?)null) == 4, "a patient at the range boundary is selectable even when the local ragdoll has drifted");
        b.Position.X = 2.51f;
        check(!SupportRules.Nearby(a,b,true), "walking outside revive reach interrupts");
        b.Position.X = 1; b.Flags = StateFlags.Downed | StateFlags.InCutscene;
        check(!SupportRules.Nearby(a,b,true), "a cutscene or loading partner cannot be revived");
        b.Flags = StateFlags.None; a.Flags = StateFlags.Downed;
        check(!SupportRules.Nearby(a,b,false), "a down helper cannot supply a standing partner");
        a.Flags = StateFlags.None; a.Pose = PoseFlags.Ragdoll;
        check(!SupportRules.Steady(a, a.Position), "ragdoll interrupts a rescue");
        a.Pose = PoseFlags.None; a.Position.X = 1;
        check(!SupportRules.Steady(a, new Vec3()), "moving away from the kneel position interrupts");
        ulong key = 555;
        string begin = SupportRules.Revive(2, 'B', key);
        check(SupportRules.ReadRevive(begin,2,out char kind,out ulong token) && kind == 'B' && token == key
            && !SupportRules.ReadRevive(begin,3,out _,out _) && !SupportRules.ReadRevive(begin+" x",2,out _,out _), "revive frames are addressed and bounded");
        var clock = new ReviveClock();
        check(!clock.Observe(1,key,'F',true,0) && clock.Helper == 0, "an instant finish cannot revive anyone");
        clock.Observe(1,key,'B',true,100);
        clock.Observe(1,key,'B',true,900);
        clock.Tick(false,1000);
        check(clock.Helper == 0 && !clock.Observe(1,key,'B',true,1100) && clock.Helper == 0, "losing contact retires the interrupted attempt");
        clock.Observe(1,++key,'B',true,1200); clock.Observe(1,key,'X',true,1400);
        check(clock.Helper == 0 && !clock.Observe(1,key,'F',true,4000), "a cancelled attempt cannot finish");
        clock.Observe(1,++key,'B',true,5000);
        clock.Tick(true,6000);
        check(clock.Helper == 0, "silence beyond the heartbeat window interrupts");
        key++;
        for (int t = 6500; t <= 9100; t += 200) clock.Observe(1,key,'B',true,t);
        check(!clock.Observe(2,key,'F',true,9200) && !clock.Observe(1,key,'F',true,9200)
            && clock.Observe(1,key,'F',true,9300) && !clock.Observe(1,key,'F',true,9400), "only the uninterrupted helper completes at the exact threshold and once");
        key++;
        for (int t = 10000; t <= 15600; t += 200) clock.Observe(1,key,'B',true,t);
        check(clock.Helper == 0 && !clock.Observe(1,key,'F',true,15700), "an endless heartbeat cannot hold the downed player past the attempt deadline");

        ulong nonce = 10;
        var sender = new SupplyExchange(1, () => ++nonce); var receiver = new SupplyExchange(2, () => ++nonce);
        var ids = new byte[]{ 1,2,3 };
        var hs = sender.Tick(ids,0).Single(m=>m.To==2); var hr = receiver.Tick(ids,0).Single(m=>m.To==1);
        sender.Receive(2,hr.Text,true,null,null,0); receiver.Receive(1,hs.Text,true,null,null,0);
        check(sender.Modern(2) && !sender.Modern(3) && !sender.Offer(3,SupportItem.Ammo,true,10).HasValue
            && !sender.Offer(2,SupportItem.Tonic,false,10).HasValue, "legacy or far partners cannot receive an inventory request");
        int sent = 1, got = 0;
        bool Take(SupportItem i) { if (sent == 0) return false; sent--; return true; }
        bool Give(SupportItem i) { got++; return true; }
        var offer = sender.Offer(2,SupportItem.Tonic,true,20).Value;
        var ready = receiver.Receive(1,offer.Text,true,null,Give,30).Value;
        check(sent == 1 && got == 0 && !sender.Receive(3,ready.Text,true,Take,null,35).HasValue, "an offer and spoofed claim cannot move inventory");
        var commit = sender.Receive(2,ready.Text,true,Take,null,40).Value;
        sender.Receive(2,ready.Text,true,Take,null,42);
        var ack = receiver.Receive(1,commit.Text,true,null,Give,45).Value;
        receiver.Receive(1,commit.Text,true,null,Give,46);
        sender.Receive(2,ack.Text,true,Take,null,50);
        check(sent == 0 && got == 1 && !sender.Tick(ids,800).Any(m=>m.Text==commit.Text), "the sender funds exactly one item, retries cannot mint another");
        var emptyOffer = sender.Offer(2,SupportItem.Ammo,true,1000).Value;
        var emptyReady = receiver.Receive(1,emptyOffer.Text,true,null,Give,1001).Value;
        check(!sender.Receive(2,emptyReady.Text,true,Take,null,1002).HasValue && got == 1, "an empty inventory blocks the commit");
        sent = 1;
        var moved = sender.Offer(2,SupportItem.Ammo,true,1100).Value;
        var ready2 = receiver.Receive(1,moved.Text,true,null,Give,1101).Value;
        var commit2 = sender.Receive(2,ready2.Text,true,Take,null,1102).Value;
        var decline = receiver.Receive(1,commit2.Text,false,null,Give,1103).Value;
        receiver.Receive(1,commit2.Text,true,null,Give,1104);
        bool Refund(SupportItem i) { sent++; return true; }
        sender.Receive(2,decline.Text,true,Take,Refund,1105); sender.Receive(2,decline.Text,true,Take,Refund,1106);
        check(sent == 1 && got == 1, "out-of-range commit is declined permanently and refunded exactly once");
        // One earlier tonic succeeded. The receiver bounds actual inventory grants, even if a sender fabricates ready/commit traffic.
        for (int i = 0; i < 12; i++)
        {
            long t = 2000 + i * 100;
            var spam = sender.Offer(2,SupportItem.Tonic,true,t).Value;
            var r = receiver.Receive(1,spam.Text,true,null,Give,t+1).Value;
            var c = sender.Receive(2,r.Text,true,_=>true,null,t+2).Value;
            var response = receiver.Receive(1,c.Text,true,null,Give,t+3).Value;
            sender.Receive(2,response.Text,true,null,_=>true,t+4);
        }
        check(got == 12, "a peer cannot grant unlimited supply credits in a short window");
        receiver.Drop(1); receiver.Tick(ids,3200);
        check(!receiver.Receive(1,commit2.Text,true,null,Give,3201).HasValue && got == 12, "rejoining with reused seat cannot replay an old inventory transfer");
    }
}
