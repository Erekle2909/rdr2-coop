using System;
using RDR2Coop.Net;

// The card at the end of a main story mission: when one is won (not failed, not retried, not replayed),
// what it says, and how long it stays up (src/Net/MissionCard.cs).
static class MissionCardTests
{
    public static void Run(Action<bool, string> check)
    {
        Runs(check);
        Messages(check);
        Showing(check);
    }

    static void Runs(Action<bool, string> check)
    {
        bool won = false;
        Func<string, bool> done = m => won;

        var run = new MissionRun();
        check(run.Tick(null, done, 0, 0) == null && !run.Active, "no mission");
        run.Tick("mudtown1", done, 3, 1000);
        check(run.Active, "a mission runs");
        run.Kill(true); run.Kill(false); run.Paid(5000); run.Paid(2500);
        check(run.Tick(null, done, 3, 61000) == null, "stopped, not won: no card");
        check(run.Tick("mudtown1", done, 3, 90000) == null && run.Active, "a retry is the same run");
        run.Kill(false);
        won = true;
        check(run.Tick("mudtown1", done, 4, 120000) == null, "marked done while it still runs: not yet");
        run.Tick(null, done, 4, 121000);
        check(run.Tick(null, done, 4, 122999) == null, "waits for the last kill and payment");
        var card = run.Tick(null, done, 4, 123000);
        check(card.HasValue && card.Value.Seconds == 120 && card.Value.Cents == 7500 && card.Value.Kills == 3
              && card.Value.Heads == 1 && card.Value.Honor == 1, "the card: time to the stop, totals kept over the retry");
        check(!run.Active && run.Tick(null, done, 4, 124000) == null, "once");

        var replay = new MissionRun();
        replay.Tick("mudtown1", done, 0, 0);
        replay.Tick(null, done, 0, 1000);
        check(!replay.Tick(null, done, 0, 9000).HasValue, "already finished when it started: a replay gets none");

        won = false;
        var quit = new MissionRun();
        quit.Tick("mudtown1", done, 0, 0);
        quit.Tick(null, done, 0, 1000);
        quit.Tick(null, done, 0, 1000 + MissionRun.GiveUpMs);
        check(!quit.Active, "never won and never retried: dropped");

        var next = new MissionRun();
        next.Tick("mudtown1", m => false, 0, 0);
        next.Kill(false);
        var first = next.Tick("mudtown2", m => m == "mudtown1", 0, 60000);
        check(first.HasValue && first.Value.Kills == 1 && next.Active, "straight into the next mission: the first one's card, and a new run");

        var fail = new MissionRun();
        fail.Tick("mudtown1", m => false, 0, 0);
        fail.Tick(null, m => false, 0, 1000);
        check(fail.Tick(null, m => false, 0, 10000) == null && fail.Active, "failed: no card, and the run waits for a retry");
    }

    static void Messages(Action<bool, string> check)
    {
        var c = new MissionCard { Id = 7, Seconds = 754, Cents = 7500, Kills = 8, Heads = 3, Honor = -1 };
        check(c.Write() == "v1 7 754 7500 8 3 -1" && MissionCard.Read(c.Write(), out var back) && back.Equals(c), "message round trip");
        foreach (var bad in new[] { null, "", "v1", "v2 7 1 1 1 1 0", "v1 0 1 1 1 1 0", "v1 7 -1 1 1 1 0", "v1 7 86401 1 1 1 0",
                                    "v1 7 1 10000001 1 1 0", "v1 7 1 1 1000 1 0", "v1 7 1 1 1 2 0", "v1 7 1 1 1 1 2", "v1 7 1 1 1 1 0 0" })
            check(!MissionCard.Read(bad, out _), "refused: " + bad);
        check(string.Join("|", c.Lines()) == "12:34|$75.00 each|8 kills, 3 headshots|Host's honor fell", "the lines");
        check(string.Join("|", new MissionCard { Id = 1, Seconds = 5, Kills = 1 }.Lines()) == "0:05|1 kill", "empty lines left out");
        check(new MissionCard { Seconds = 3725 }.Lines()[0] == "1:02:05", "over an hour");
    }

    static void Showing(Action<bool, string> check)
    {
        var c = new MissionCard { Id = 7, Seconds = 754, Cents = 7500, Kills = 8, Heads = 3, Honor = -1 };
        var show = new CardShow();
        check(show.Offer(c, 0) && !show.Offer(c, 400), "a repeat is the same card");
        check(show.Tick(false, 1000) == null && show.Tick(true, 30000).HasValue, "waits out a cutscene");
        check(show.Tick(false, 33000) == null && show.Tick(true, 40000).HasValue, "hidden time doesn't use it up");
        for (long ms = 40100; ms < 52000; ms += 100) show.Tick(true, ms);
        check(show.Tick(true, 52100) == null && !show.Offer(c, 50000), "gone after 12 s on screen, and it doesn't come back");
        var old = new CardShow();
        old.Offer(c, 0);
        check(old.Tick(true, CardShow.WaitMs + 1) == null, "a minute late: never shown");

        var two = new CardShow();
        var second = new MissionCard { Id = 8, Seconds = 30 };
        check(two.Offer(c, 0) && two.Offer(second, 100), "a new id is a new card");
        check(two.Tick(true, 200).Value.Id == 8, "the newest is the one shown");
    }
}
