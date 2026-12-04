using RDR2Coop.Net;

static partial class NetTests
{
    static void CutsceneEdgeTests()
    {
        Check(CutsceneEdge.InFrame(true, .2f, .6f) && CutsceneEdge.InFrame(true, .8f, .6f), "both frame edges accept a stand-in");
        Check(!CutsceneEdge.InFrame(true, .5f, .6f) && !CutsceneEdge.InFrame(true, .20f, .99f), "central or clipped shot hides it");
        Check(!CutsceneEdge.InFrame(false, .9f, .6f) && !CutsceneEdge.InFrame(true, -.01f, .5f), "off-camera or behind-camera anchor");
        Check(CutsceneEdge.Grounded(.10f) && !CutsceneEdge.Grounded(.8f) && !CutsceneEdge.Grounded(-.2f), "ankle next to terrain can be shown");
        Check(!CutsceneEdge.Grounded(float.NaN) && !CutsceneEdge.InFrame(true, float.NaN, .6f), "unknown telemetry cannot expose the actor");
    }
}
