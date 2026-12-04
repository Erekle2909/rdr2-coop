using System;
using System.Collections.Generic;
using RDR2Coop.Net;

static class CutsceneStartupTests
{
    public static void Run(Action<bool, string> check)
    {
        var parts = new[]
        {
            new KeyValuePair<string, ushort>("ARTHUR", CutsceneMsg.Host),
            new KeyValuePair<string, ushort>("DUTCH", 16)
        };
        var allHere = CutsceneCast.Plan(parts, id => id == CutsceneMsg.Host ? 201 : 207);
        var noAlly = CutsceneCast.Plan(parts, id => id == CutsceneMsg.Host ? 201 : 0);
        var noHost = CutsceneCast.Plan(parts, id => id == CutsceneMsg.Host ? 0 : 207);
        var nativeCast = CutsceneCast.Plan(new KeyValuePair<string, ushort>[0], id => 0);

        check(CutsceneStartup.Decide(null, 400, 400) == CutsceneStartStep.Wait, "an unstreamed asset never starts");
        check(CutsceneStartup.Decide(allHere, 400, 400) == CutsceneStartStep.Start, "both ready together: start immediately");
        check(CutsceneStartup.Decide(noAlly, 200, 200) == CutsceneStartStep.Wait, "fast load leaves time for the missing ally");
        check(CutsceneStartup.Decide(allHere, 900, 900) == CutsceneStartStep.Start, "cast arrived: no second load or fixed delay");
        check(noHost.MissingHost && CutsceneStartup.Decide(noHost, 1499, 1499) == CutsceneStartStep.Wait,
              "an advertised protagonist gets the same grace as a missing ally");
        check(!nativeCast.MissingHost && CutsceneStartup.Decide(nativeCast, 100, 100) == CutsceneStartStep.Start,
              "a scene with no advertised roles can use native actors immediately");
        check(CutsceneStartup.Decide(noHost, 1500, 1500) == CutsceneStartStep.Start, "the missing-host wait is bounded");
        check(CutsceneStartup.Decide(noAlly, 2500, 2500) == CutsceneStartStep.Start, "long load overlaps the full cast grace");
        check(CutsceneStartup.Decide(noAlly, 90, 2200) == CutsceneStartStep.Start, "corrected playback list keeps original cast deadline");
        check(CutsceneStartup.Decide(null, 7999, 8500) == CutsceneStartStep.Wait &&
              CutsceneStartup.Decide(null, 8000, 8501) == CutsceneStartStep.TimedOut, "asset timeout follows the current load");
    }
}
