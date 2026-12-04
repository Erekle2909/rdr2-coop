using System;
using System.Collections.Generic;
using System.Linq;
using RDR2Coop.Net;

static class CoopWatchdogTests
{
    public static void Run(Action<bool, string> check)
    {
        var w = new CoopWatchdog();
        var distances = new Dictionary<byte, float> { { 3, 16 } };
        for (int t = 0; t <= 12000; t += 500)
        {
            w.Sample(t, true, true, 12, 12, 5, distances);
            if (t == 2500) check(w.AlertCount == 0, "short transient is ignored");
            if (t == 3000) check(w.Active.Single() == "puppetDrift/3", "drift is tracked per player");
        }
        check(w.AlertCount == 2 && w.Active.Contains("blackScreen"), "black screen sustained for 12 seconds");
        distances.Clear();
        w.Sample(12500, false, true, 12, 12, 5, distances);
        check(!w.Active.Any(), "leaving peer and visible screen clear live alerts");
        for (int t = 13000; t <= 135000; t += 500) w.Sample(t, false, true, 12, 12, 5, distances);
        check(w.Active.Single() == "saveGuard" && w.AlertCount == 3, "unreleased guard after reconnect and restore allowance");
        w.Sample(135500, false, false, 0, 0, 0, distances);
        check(!w.Active.Any() && w.AlertCount == 3, "soak history survives recovery");

        w = new CoopWatchdog();
        for (int t = 0; t <= 20000; t += 500)
            w.Sample(t, false, false, 8 * (t / 5000), 4 * (t / 5000), 6 * (t / 5000), distances);
        check(w.Active.Contains("mirrorPoolGrowth") && w.Active.Contains("hiddenPedPoolGrowth"), "sustained growth of both retained pools");
        for (int t = 20500; t <= 25000; t += 500) w.Sample(t, false, false, 35, 35, 2, distances);
        check(!w.Active.Any(), "authoritative population growth and cleaned pools recover");
        w.Sample(32000, true, false, 3, 3, 0, distances);
        w.Sample(55000, true, false, 3, 3, 0, distances);
        check(!w.Active.Any(), "a suspended script does not count as observed black-screen duration");
    }
}
