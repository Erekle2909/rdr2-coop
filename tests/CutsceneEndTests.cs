using System;
using System.Linq;
using RDR2Coop.Net;

static class CutsceneEndTests
{
    public static void Run(Action<bool, string> check)
    {
        var start = new CutsceneMsg { Label = "MUD3_INT", Run = 7, Sequence = 1 };
        var lastFrame = new CutsceneMsg { Label = "MUD3_INT", Run = 7, Sequence = 300, Time = 60 };
        var ended = new CutsceneMsg { Label = "MUD3_INT", Run = 7, Sequence = 301, End = true }.Write();
        var nextRun = new CutsceneMsg { Label = "MUD3_INT", Run = 8, Sequence = 1 };
        const long endTime = 60000;
        for (int guests = 1; guests <= 3; guests++)
        {
            var views = Enumerable.Range(0, guests).Select(i => new CutsceneInbox()).ToArray();
            var repeats = new CutsceneEndRepeats();
            foreach (var view in views) view.Accept(start);
            check(repeats.Due(endTime - 1) == null && views.All(v => v.Accept(lastFrame) && !v.Last.End),
                guests + " guest(s) continue the scene while the host still sends updates");
            repeats.Remember(ended, endTime); // Both immediate copies are dropped for every guest.
            check(repeats.Due(endTime) == null && repeats.Due(endTime + CutsceneMsg.SendEveryMs - 1) == null,
                "repeat is outside the original packet burst");
            string first = repeats.Due(endTime + CutsceneMsg.SendEveryMs);
            check(first == ended, "first delayed end retains the host's run and sequence");
            // Each successive guest loses one more retry. Delayed scene frames follow the accepted end.
            for (int i = 0; i < guests; i++)
            {
                long delay = CutsceneMsg.SendEveryMs * ((1 << (i + 1)) - 1);
                string copy = i == 0 ? first : repeats.Due(endTime + delay);
                var view = views[i];
                check(copy == ended && view.Accept(CutsceneMsg.Read(copy)) && view.Last.End &&
                      !view.Accept(lastFrame) && !view.Accept(CutsceneMsg.Read(copy)),
                    "guest " + (i + 1) + " releases once despite dropped and reordered notices");
            }
            repeats.Clear(); // Host starts another run, potentially with the same asset.
            check(repeats.Due(endTime + 3000) == null &&
                  views.All(v => v.Accept(nextRun) && !v.Accept(CutsceneMsg.Read(ended)) && !v.Last.End),
                "a pending or in-flight old end cannot end the new run");
        }
        var paused = new CutsceneEndRepeats();
        paused.Remember(ended, endTime);
        check(paused.Due(endTime + CutsceneMsg.StaleMs) == null, "a host returning from a long pause drops expired repeats");
    }
}
