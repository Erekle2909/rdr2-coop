using System;
using RDR2Coop.Net;

// A crash report without a log line saying where the game was (issue #32).
static class LastRunTests
{
    public static void Run(Action<bool, string> check)
    {
        var run = new LastRun { Version = "0.9.0", Process = "10-5", Seen = new DateTime(2026, 12, 6, 1, 2, 3), Mission = "mudtown1", Scene = "MUD1_INT",
                                Role = "guest", Players = 2, People = 140, Vehicles = 3 };
        var back = LastRun.Read(run.Write());
        check(back != null && back.Write() == run.Write(), "what is written reads back the same");
        string line = back.Describe("11-9");
        check(line.Contains("without the pause menu") && line.Contains("2026-12-06 01:02:03") && line.Contains("story mission mudtown1")
              && line.Contains("cutscene MUD1_INT") && line.Contains("guest") && line.Contains("140 copied people"), "a crash says when, where and with how many copies: " + line);
        check(back.Describe("10-5") == null, "the same game process (the mod reloaded): nothing to say");

        run.Menu = true;
        check(LastRun.Read(run.Write()).Describe("11-9").Contains("normal quit"), "closed from the pause menu: a quit, not a crash");
        check(new LastRun { Seen = run.Seen }.Describe("1").Contains("no story mission") && new LastRun { Seen = run.Seen }.Describe("1").Contains("not connected"), "free roam, alone");

        string whole = run.Write();
        check(LastRun.Read(whole.Substring(0, whole.Length - 6)) == null, "a file cut off in the middle is ignored");
        check(LastRun.Read("") == null && LastRun.Read(null) == null && LastRun.Read("hello") == null, "empty or foreign text is ignored");
        check(LastRun.Read(whole.Replace("\n", "\r\n"))?.Mission == "mudtown1", "Windows line ends are fine");

        string key = run.Key;
        run.People = 141; run.Seen = run.Seen.AddSeconds(1);
        check(run.Key == key, "a count or the time alone doesn't write at once");
        run.Mission = "";
        check(run.Key != key, "a mission ending does");
    }
}
