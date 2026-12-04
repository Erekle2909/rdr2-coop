using System;
using System.Linq;
using RDR2Coop.Net;

static class PosseLootTests
{
    public static void Run(Action<bool, string> check)
    {
        var me = new PlayerState();
        var other = new PlayerState { Position = new Vec3(75f, 0, 0) };
        check(PosseLootRules.Near(me, other), "matching share includes a live partner on the boundary");
        other.Position.X = 76;
        check(!PosseLootRules.Near(me, other), "out-of-range partner excluded");
        other.Position.X = float.NaN;
        check(!PosseLootRules.Near(me, other), "invalid position excluded");
        other.Position.X = 0;
        foreach (var f in new[] { StateFlags.Downed, StateFlags.Dead, StateFlags.InCutscene, StateFlags.InMission, StateFlags.ScreenFaded })
        { other.Flags = f; check(!PosseLootRules.Near(me, other), "inactive partner excluded: " + f); }
        check(PosseLootRules.ShareCents(840, 100) == 840 && PosseLootRules.ShareCents(841, 50) == 420
            && PosseLootRules.ShareCents(int.MaxValue, 100) == PosseLootRules.MaxCents && PosseLootRules.ShareCents(1, 1) == 0,
            "matching share scales in whole cents, caps without overflow and never invents a fraction");

        var wallet = new LootCashWindow();
        check(wallet.Sample(100, 0, true, true, 0) == 0 && wallet.Sample(100, 0, true, true, 100) == 0
            && wallet.Sample(250, 0, true, false, 250) == 150, "confirmed loot may precede the observed cash increase");
        check(wallet.Sample(300, 0, true, false, 300) == 0 && wallet.Sample(300, 0, true, true, 360) == 50
            && wallet.Sample(300, 0, true, true, 400) == 0, "cash before completion is shared once");
        check(wallet.Sample(300, 500, true, true, 500) == 0 && wallet.Sample(810, 500, true, false, 560) == 10,
            "internal grant becoming visible one frame later is subtracted even with simultaneous loot");
        check(wallet.Sample(900, 590, true, true, 600) == 0 && wallet.Sample(900, 590, true, false, 1950) == 0
            && wallet.Sample(950, 590, true, false, 2100) == 0 && wallet.Sample(950, 590, true, true, 3400) == 0,
            "gift echoes and stale unmatched increases are never shared");
        wallet.Sample(1100, 590, false, true, 3450);
        check(wallet.Sample(1200, 590, true, true, 3500) == 0 && wallet.Sample(1250, 590, true, false, 7400) == 0,
            "entering range, game stalls, and mission or table gains cannot retroactively generate free-roam loot");

        ulong token = 100;
        var a = new PosseLootLedger(1, () => ++token);
        var b = new PosseLootLedger(2, () => ++token);
        var ids = new byte[] { 1, 2, 3 };
        var helloA = a.Update(ids, 0).Single(p => p.To == 2);
        var helloB = b.Update(ids, 0).Single(p => p.To == 1);
        a.Receive(2, helloB.Text, true, null, 1);
        b.Receive(1, helloA.Text, true, null, 1);
        int paid = 0;
        bool Credit(int cents) { paid += cents; return true; }
        var first = a.Share(840, ids, 5);
        check(first.Count == 1 && first[0].To == 2, "no self payment or payment to a legacy seat without a ticket");
        var second = a.Share(111, ids, 10).Single();
        b.Receive(1, second.Text, true, Credit, 11);
        var ack = b.Receive(1, first[0].Text, true, Credit, 14).Single();
        b.Receive(1, first[0].Text, true, Credit, 15);
        check(paid == 951, "out-of-order distinct grants both pay, duplicates cannot pay twice");
        a.Receive(3, ack.Text, true, null, 20);
        var retries = a.Update(ids, 805);
        check(retries.Count(x => x.Text == first[0].Text) == 1, "a different player cannot acknowledge the offer");
        a.Receive(2, ack.Text, true, null, 809);
        check(!a.Update(ids, 1610).Any(x => x.Text == first[0].Text), "the addressed acknowledgement stops retries");
        var retryCredit = a.Share(9, ids, 1620).Single();
        check(b.Receive(1, retryCredit.Text, true, _ => false, 1621).Count == 0
            && b.Receive(1, retryCredit.Text, true, Credit, 1622).Count == 1 && paid == 960, "wallet failure may be retried once successfully");
        var far = a.Share(99, ids, 1700).Single();
        b.Receive(1, far.Text, false, Credit, 1701);
        b.Receive(1, far.Text, true, Credit, 1702);
        check(paid == 960, "a declined out-of-range grant cannot pay upon re-entry");
        var stale = a.Share(11, ids, 1710).Single();
        b.Update(ids, 10100); b.Receive(1, stale.Text, true, Credit, 10101);
        check(paid == 960, "expired recipient ticket cannot pay even with an unseen sequence");
        b.Drop(1); b.Update(ids, 10500);
        b.Receive(1, stale.Text, true, Credit, 10501);
        check(paid == 960, "rejoined seat rejects old grants");
        foreach (string garbage in new[] { null, "", stale.Text.Replace("L1 2", "L1 3"), stale.Text + " 7", "L1 2 P 0000000000000000 1 2147483648" })
            b.Receive(1, garbage, true, Credit, 10503);
        check(paid == 960 && a.Share(PosseLootRules.MaxCents + 1, ids, 2000).Count == 0, "unknown and malformed notices cannot credit cash");
    }
}
