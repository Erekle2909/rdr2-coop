using RDR2Coop.Net;
using System.Linq;

static partial class NetTests
{
    static void CutsceneEdgeTests()
    {
        Check(CutsceneEdge.InFrame(true, .2f, .6f) && CutsceneEdge.InFrame(true, .8f, .6f), "both frame edges accept a stand-in");
        Check(!CutsceneEdge.InFrame(true, .5f, .6f) && !CutsceneEdge.InFrame(true, .20f, .99f), "central or clipped shot hides it");
        Check(!CutsceneEdge.InFrame(false, .9f, .6f) && !CutsceneEdge.InFrame(true, -.01f, .5f), "off-camera or behind-camera anchor");
        Check(CutsceneEdge.Grounded(.10f) && !CutsceneEdge.Grounded(.8f) && !CutsceneEdge.Grounded(-.2f), "ankle next to terrain can be shown");
        Check(!CutsceneEdge.Grounded(float.NaN) && !CutsceneEdge.InFrame(true, float.NaN, .6f), "unknown telemetry cannot expose the actor");
        // The trio's third seat entered the top of a moving shot. At 2.454s the feet
        // and rig were safe but the current native torso projection was (.911, .069).
        foreach (var p in new[] { (.934f, .039f), (.921f, .061f), (.911f, .069f) })
            Check(!CutsceneEdge.CanShow(true, p.Item1, p.Item2, true) && !CutsceneEdge.CanShow(true, p.Item1, p.Item2, false),
                  "a previous visible frame cannot carry a stand-in into the top border");
        Check(CutsceneEdge.InFrame(true, .911f, .085f) && !CutsceneEdge.CanShow(true, .911f, .085f, true),
              "a moving shot hides before reaching the hard outer limit");
        Check(!CutsceneEdge.CanShow(true, .911f, .096f, false) && CutsceneEdge.CanShow(true, .911f, .096f, true)
              && CutsceneEdge.CanShow(true, .911f, .11f, false), "require a larger margin to re-enter the shot");
        Check(!CutsceneEdge.CanShow(false, .911f, .35f, true) && !CutsceneEdge.CanShow(true, .5f, .35f, true)
              && CutsceneEdge.CanShow(true, .085f, .387f, false) && CutsceneEdge.CanShow(true, .166f, .401f, false),
              "a camera cut hides immediately; both recorded duo camera angles can reveal");
        // Both guests were frozen and clear on these same host frames. Group the
        // 458 post-settle samples by where their torsos projected in the quad run.
        var secondShot = new Vec3(-104.303f, -18.767f, 95.857f);
        var host = new Vec3(-105.6f, -24.4f, 95.9f);
        var ordinary = Landing.Offsets(2, true).Select(o => Landing.At(host, 0f, o)).ToArray();
        var duo = Landing.Candidates(host, 0f, 2, true, CutsceneEdge.Mud3Mark(1)).ToArray();
        Check(duo[0].Equals(secondShot) && duo.Skip(1).SequenceEqual(ordinary),
              "try the observed two-shot mark first; unsafe marks fall through to the original candidates");
        foreach (int guests in new[] { 0, 2, 3 })
            Check(Landing.Candidates(host, 0f, 2, true, CutsceneEdge.Mud3Mark(guests)).SequenceEqual(ordinary),
                  "only the single guest in a duo gets the preferred mark");
        var far = new Vec3(host.X, host.Y + 40, host.Z);
        Check(Landing.Candidates(far, 0f, 2, true, CutsceneEdge.Mud3Mark(1)).First().Equals(Landing.At(far, 0f, (2f, -2.5f))),
              "a distant scene origin cannot send a guest to the recorded camp location");
        int originalShown = 0, duoShown = 0, shared = 0;
        foreach (var shot in new (int count, float oldX, float oldY, float newX, float newY)[] {
            (20, .085f, .387f, .909f, .320f),                        // opening
            (24, -1f, -1f, .166f, .401f),                            // 28.203s, reverse angle
            (100, -1f, -1f, .236f, .374f),                           // B in the cast's central frame
            (314, -1f, -1f, -1f, -1f)                               // neither torso projects
        })
        {
            bool a = CutsceneEdge.InFrame(shot.oldX >= 0, shot.oldX, shot.oldY);
            bool b = CutsceneEdge.InFrame(shot.newX >= 0, shot.newX, shot.newY);
            if (a) originalShown += shot.count;
            if (b) duoShown += shot.count;
            if (a && b) shared += shot.count;
        }
        Check(originalShown == 20 && duoShown == 44 && shared == 20,
              "the fixed mark covers every opening sample plus 24 at the opposite edge after the cut");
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
        // Host samples at the same unmoving mark: duo and trio passed; the quad's
        // fourth seat showed only 2/61 samples inside the stricter reveal window.
        foreach (var pose in new (float left, float right, float x, float y)[] {
            (.086f, .091f, .175f, .402f), (.084f, .087f, .853f, .415f), (.041f, .043f, .854f, .421f)
        })
        {
            var mark = new SceneFooting();
            mark.Reset(0);
            Check(!mark.Read(650, pose.left, pose.right, out _) && mark.Read(900, pose.left, pose.right, out _),
                  "two supported feet must settle before the first reveal");
            Check(CutsceneEdge.CanShow(true, pose.x, pose.y, false)
                  && mark.Read(916, .098f, .098f, out float dy, visible: true) && dy == 0
                  && mark.Read(932, .098f, .098f, out _, visible: true),
                  "a fixed grounded guest stays visible when rendering updates both foot bones to the standing pose");
            Check(!mark.Read(950, .155f, .098f, out _, visible: true), "one lifting foot still requires a new settle");
        }
        foreach (var invalid in new (int time, float left, float right)[] {
            (916, .098f, .045f), (916, .118f, .120f), (916, .15f, .15f), (1160, .098f, .098f),
            (916, float.NaN, .098f), (916, .3f, .098f)
        })
        {
            var mark = new SceneFooting();
            mark.Reset(0);
            mark.Read(650, .042f, .045f, out _);
            mark.Read(900, .042f, .045f, out _);
            mark.Read(901, .042f, .045f, out _, visible: true);
            Check(!mark.Read(invalid.time, invalid.left, invalid.right, out _, visible: true),
                  "a split, excessive, late, missing or raised-foot change cannot use the reveal allowance");
        }
        var oneReveal = new SceneFooting();
        oneReveal.Reset(0);
        oneReveal.Read(650, .042f, .045f, out _);
        oneReveal.Read(900, .042f, .045f, out _);
        Check(oneReveal.Read(916, .082f, .084f, out _, visible: true)
              && !oneReveal.Read(932, .118f, .120f, out _, visible: true), "only one supported pose change per reveal");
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
