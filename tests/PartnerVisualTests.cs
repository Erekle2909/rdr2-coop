using System;
using RDR2Coop.Net;

// What a partner's stand-in does on our screen that the state alone doesn't show:
// their reload plays once per reload (src/Net/ReloadCue.cs).
static class PartnerVisualTests
{
    public static void Run(Action<bool, string> check)
    {
        Reloads(check);
        Drunks(check);
    }

    static void Reloads(Action<bool, string> check)
    {
        var r = new ReloadCue();
        check(!r.Update(false, true, 0) && !r.Playing, "not reloading");
        check(r.Update(true, true, 100) && r.Playing, "a reload starts");
        check(!r.Update(true, true, 200) && r.Playing, "once per reload");
        check(!r.Update(false, true, 900) && r.Playing, "theirs is over first: the stand-in started later and finishes its own");
        check(!r.Update(false, true, 1000, done: true) && !r.Playing, "over when the stand-in is done");
        check(r.Update(true, true, 1100), "the next reload plays too");
        check(!r.Update(true, true, 1200, done: true) && !r.Playing && !r.Update(true, true, 1300), "done before theirs: not played twice");
        r.Update(false, true, 1400);
        check(r.Update(true, true, 1500), "and the one after that plays");
        for (long ms = 1600; ms < 1500 + ReloadCue.PlayMs; ms += 100) r.Update(true, true, ms);
        check(!r.Update(true, true, 1500 + ReloadCue.PlayMs) && !r.Playing, "a stuck flag lets go");

        var wait = new ReloadCue();
        wait.Update(false, false, 0);
        check(!wait.Update(true, false, 100) && !wait.Playing, "its gun isn't in hand yet");
        check(wait.Update(true, true, 300), "plays once the gun is there");

        var gap = new ReloadCue();
        gap.Update(false, true, 0);
        check(gap.Update(true, true, 5000) && gap.Playing, "a reload first seen after a gap still plays");
        check(!gap.Update(true, true, 5100) && gap.Playing, "and only once");

        var held = new ReloadCue();
        check(held.Update(true, true, 0) && held.Playing, "a reload starts");
        check(!held.Update(true, true, 500) && held.Playing, "still playing");
        check(!held.Update(true, true, 3000) && !held.Playing, "a tick gap ends it (a pause, a load)");
        check(!held.Update(true, true, 3100) && !held.Playing, "the same reload still held does not play again");
        held.Update(false, true, 3200);
        check(held.Update(true, true, 3300) && held.Playing, "the next reload plays");
    }

    static void Drunks(Action<bool, string> check)
    {
        var d = new DrunkSender();
        check(d.Tick(0f, 0) == null, "sober: nothing is sent");
        check(d.Tick(0.5f, 1000) == "127", "drunk: sent at once");
        check(d.Tick(0.9f, 1500) == null && d.Tick(0.9f, 2000) == "229", "a change, at most once a second");
        check(d.Tick(0.9f, 6999) == null && d.Tick(0.9f, 7000) == "229", "again every 5 s, for lost messages and newcomers");
        check(d.Tick(0f, 8000) == "0" && d.Tick(0f, 20000) == null, "sober again: said once");
        check(d.Tick(float.NaN, 21000) == null && d.Tick(9f, 22000) == "255", "odd readings");

        var b = new DrunkBook();
        check(b.Level(2, 0) == 0, "unknown: sober");
        b.OnNotice(2, "127", 1000);
        check(b.Level(2, 1000 + DrunkShare.LapseMs) == 127 && b.Level(2, 1001 + DrunkShare.LapseMs) == 0, "no word for 15 s: sober");
        foreach (var bad in new[] { "", "x", "-1", "256", "1 2", null }) b.OnNotice(3, bad, 1000);
        check(b.Level(3, 1000) == 0, "bad messages change nothing");
        b.OnNotice(4, "9", 1000);
        check(b.Level(4, 1000) == 0, "under the limit counts as sober");
    }
}
