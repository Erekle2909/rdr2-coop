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
        // Natural trio run: River's frozen root stayed at 95.894, but the left ankle rose during the first half second.
        var footing = new SceneFooting();
        footing.Reset(3750);
        foreach (var sample in new[] { (3750, .094f), (3906, .118f), (4062, .184f), (4218, .287f) })
            Check(!footing.Read(sample.Item1, sample.Item2, .097f, out float dz) && dz == 0,
                  "the observed pre-settle left ankle cannot be revealed or chase a moving pose");
        Check(!footing.Read(4500, .287f, .097f, out float split) && split == 0, "a lifted foot must not sink the planted one");
        Check(!footing.Read(4600, .287f, .28f, out float lower) && lower < -.08f && lower >= -.12f,
              "a shifted floor under both feet permits a bounded hidden vertical correction");
        Check(!footing.Read(4616, .287f, .28f, out float repeated) && repeated == 0, "wait for the corrected bones to update");
        Check(!footing.Read(5000, .097f, .094f, out _) && footing.Read(5300, .095f, .093f, out _),
              "a settled standing pose with two supported ankles can become visible");
        Check(!footing.Read(5316, .096f, float.NaN, out _), "a missing right-foot floor hides the actor");
        var wagon = new Vec3(-102.0015f, -25.9114f, 95.91282f);
        var oldAnchor = new Vec3(-101.873f, -25.138f, 95.927f);
        var low = new Vec3(-1.25f, -2.5f, -.8f);
        var high = new Vec3(1.25f, 2.5f, 2.7f);
        Check(CutsceneEdge.NearBody(CutsceneEdge.LocalAt(oldAnchor, wagon, -33.10399f), low, high),
              "reject the observed 0.78m anchor before the real wagon spawns");
        var rotated = Landing.At(wagon, 90f, (0f, 3.2f));
        Check(CutsceneEdge.NearBody(CutsceneEdge.LocalAt(rotated, wagon, 90f), low, high),
              "collision clearance uses the wagon's heading and includes the stand-in's radius");
        Check(!CutsceneEdge.NearBody(new Vec3(4, 0, 0), low, high), "a grounded spot beside the wagon clears its padded body");
        foreach (byte seat in new byte[] { 2, 3, 4 })
        {
            bool safe = false;
            foreach (var offset in Landing.Offsets(seat, wide: true))
                if (offset.right * offset.right + offset.ahead * offset.ahead > 100) safe = true;
            Check(safe, "wide recovery reaches clear area even if the whole first ring is occupied");
        }
    }
}
