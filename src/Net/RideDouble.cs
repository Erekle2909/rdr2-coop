// Ride double (0.8.0): the rules both games agree on when a player sits behind a partner on
// their horse. The passenger is sent as on foot with RidingWith set, so their partner's game sits
// their stand-in behind the rider, and older versions show them beside the horse rather than on a
// second horse of their own. Pure .NET, for the tests and FakePlayer.
namespace RDR2Coop.Net
{
    public static class Riding
    {
        // What we send while we sit behind `rider`: where we are and how fast we go, no horse of our own.
        public static PlayerState AsPassenger(PlayerState s, byte rider)
        {
            s.Flags &= ~StateFlags.Mounted;
            s.MountModel = 0;
            s.MountPosition = new Vec3(0, 0, 0);
            s.MountHeading = 0;
            s.RidingWith = rider;
            return s;
        }

        // A player who can carry someone behind them: in the saddle, not down or dead.
        public static bool CanCarry(PlayerState rider) =>
            rider.Mounted && (rider.Flags & (StateFlags.Downed | StateFlags.Dead)) == 0;

        // Behind a partner, their horse here is ridden after their game's by orders alone, and an order can stall
        // (a fence, a rock, a wall in the way): the horse stood still on the passenger's screen while the real one
        // rode on, and getting off left them wherever it had stopped (a tester, 3 Dec). Past CatchUpGap for
        // CatchUpAfterMs, or past SnapGap at once, it is put where theirs is, at most once a second.
        public const float CatchUpGap = 8f, SnapGap = 30f;
        public const long CatchUpAfterMs = 1500, CatchUpEveryMs = 1000;

        // farSince: when the gap last went past CatchUpGap (-1 = it isn't), kept up to date here.
        public static bool CatchUp(float gap, ref long farSince, long lastCatchUp, long now)
        {
            if (gap <= CatchUpGap) { farSince = -1; return false; }
            if (farSince < 0) farSince = now;
            if (now - lastCatchUp < CatchUpEveryMs) return false;
            if (gap < SnapGap && now - farSince < CatchUpAfterMs) return false;
            farSince = -1;
            return true;
        }

        // The passenger seat to put us in on a partner's wagon: the first free one (seats 0..), or -1. occupied(seat)
        // says whether someone sits there. Never the driver's seat (-1): the game's own key there pulled the driver out.
        public static int FreePassengerSeat(int seats, System.Func<int, bool> occupied)
        {
            for (int seat = 0; seat < seats; seat++)
                if (!occupied(seat)) return seat;
            return -1;
        }
    }
}
