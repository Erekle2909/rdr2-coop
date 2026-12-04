using System.Collections.Generic;
using RDR2Coop.Net;

static partial class NetTests
{
    static void MissionCarryClaimRace()
    {
        const ushort rabbit = 71, other = 72;
        const int body = 903, second = 904;
        var c = new MissionCarryClaims();
        c.Reset(127, 1000, 51, 0);
        c.Observe(2, 10, rabbit, body, true, true, 100, 100);
        c.Observe(3, 10, rabbit, body, true, true, 110, 110);
        c.Observe(4, 10, other, second, true, true, 110, 110);
        Check(c.Claimant(rabbit, body, 110) == 2 && c.Claimant(other, second, 110) == 4,
            "the first nearby physical pickup wins; two members may carry different authored bodies simultaneously");
        Check(!c.MayStow(3, rabbit, body, 115) && !c.MayStow(5, rabbit, body, 115),
            "neither losing newer guest nor untagged legacy stow can steal an active claim");
        c.Observe(2, 11, rabbit, body, true, false, 600, 600);
        c.Observe(2, 12, 0, 0, false, false, 700, 700);
        c.Observe(2, 11, other, second, true, true, 705, 705);
        Check(c.MayStow(2, rabbit, body, 3099), "the last shoulder packet survives distance and UDP stow/empty reordering");
        Check(c.Claimant(rabbit, body, 3101) == 0 && !c.MayStow(2, rabbit, body, 3101),
            "empty states and delayed older sequence never refresh abandoned custody");
        c.Observe(3, 11, rabbit, body, true, true, 3101, 3101);
        Check(c.Claimant(rabbit, body, 3101) == 0, "the losing mirror cannot inherit the item by continuing to publish its hold");
        c.Observe(3, 12, 0, 0, false, false, 3110, 3110);
        c.Observe(3, 13, rabbit, body, true, true, 3120, 3120);
        Check(c.Claimant(rabbit, body, 3120) == 3 && c.MayStow(3, rabbit, body, 3120), "new pickup after release can win");
        c.Observe(3, 14, 0, 0, false, false, 3130, 3130);
        c.Observe(3, 15, other, second, true, true, 3140, 3140);
        Check(c.Claimant(rabbit, body, 3140) == 0 && c.Claimant(other, second, 3140) == 3,
            "new body after the empty animation cancels that guest's old handoff");
    }

    static void MissionCarryClaimLifetime()
    {
        var c = new MissionCarryClaims();
        c.Reset(11, 22, 33, 0);
        for (int i = 0; i < 4; i++)
        {
            c.Observe(2, 1, 8, 100, true, true, 1000, 1000);
            Check(c.Claimant(8, 100, 1000) == 2 && !c.MayStow(7, 8, 888, 1000), "stale same-id handle never consumes another exact claim");
            c.Reset(i == 0 ? 12 : 11, i == 1 ? 23 : 22, i == 2 ? 34u : 33u, i == 3 ? 1u : 0u);
            c.Observe(2, 2, 8, 100, true, true, 1010, 1010);
            Check(c.Claimant(8, 100, 1010) == 0 && !c.MayStow(2, 8, 100, 1010),
                "thread, horse, party or retry change expires the original hold until a new pickup edge");
            c.Clear();
            c.Reset(11, 22, 33, 0);
        }
        c.Observe(2, 1, 8, 100, true, true, 10, 1011);
        c.Observe(3, 1, 8, 100, true, false, 1000, 1000);
        c.Observe(4, 1, 8, 100, false, true, 1000, 1000);
        Check(c.Claimant(8, 100, 1011) == 0, "stale peer, distant peer or invalid/native-held body cannot start custody");
        c.Observe(5, 1, 8, 100, true, true, 1020, 1020);
        c.Invalidate(5);
        Check(c.Claimant(8, 100, 1020) == 0 && !c.MayStow(5, 8, 100, 1021), "a downed claimant cannot subsequently issue an unclaimed legacy stow");
        c.Observe(6, 1, 8, 100, true, true, 1030, 1030);
        c.Forget(8, 888);
        Check(c.Claimant(8, 100, 1030) == 6, "invalidating another original leaves this body claimed");
        c.Forget(8, 100);
        Check(c.Claimant(8, 100, 1030) == 0, "native possession overrules a guest claim");
        c.Observe(7, 1, 8, 888, true, true, 1040, 1040);
        c.KeepRoster(new HashSet<byte> {1, 3});
        Check(c.Claimant(8, 888, 1040) == 0 && c.MayStow(9, 8, 888, 1040),
            "departed bodies release immediately; legacy clients can still use an unclaimed exact rabbit");
    }
}
