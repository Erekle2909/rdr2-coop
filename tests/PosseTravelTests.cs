using System;
using System.Linq;
using RDR2Coop.Net;

static class PosseTravelTests
{
    public static void Run(Action<bool, string> check)
    {
        var seats = new byte[] { 1, 2 };
        PosseTravelBook Book(byte id) { var b = new PosseTravelBook(); b.Context(id, 1, seats, false, 100); return b; }
        var host = Book(1); var guest = Book(2);
        var at = new Vec3(100, 75, 32);
        check(!guest.Begin(9, new TravelPlan(at), false, 100), "a guest cannot initiate a host transition");
        check(host.Begin(10, new TravelPlan(at), false, 100), "host offers the fixed waypoint");
        string ask = host.Outgoing(100, out var to);
        check(to == Protocol.Broadcast && ask != null, "question reaches every seat");
        guest.Receive(3, ask, false, 101);
        check(!guest.Asking, "only an actual host's proposal prompts");
        guest.Receive(1, ask, false, 101);
        guest.Receive(1, "R1 go 10", false, 101);
        check(guest.Asking && guest.TakeTransition() == null, "a guest must explicitly accept the matching action");
        check(guest.Answer(true), "Y records consent");
        string yes = guest.Outgoing(102, out to);
        check(to == 1 && yes != null && guest.Outgoing(150, out _) == null, "vote addressed to host without flooding");
        check(guest.Outgoing(800, out _) == yes, "lost vote retried");
        host.Receive(3, yes, false, 800); host.Receive(2, "R1 yes 9", false, 800);
        check(host.TakeTransition() == null && host.Outgoing(800, out _) == ask, "unjoined and past votes do not count");
        host.Receive(2, yes, false, 801); host.Receive(2, yes, false, 802);
        string go = host.Outgoing(802, out _);
        check(host.TakeTransition()?.Destination?.X == at.X && host.TakeTransition() == null, "one transition on unanimous vote");
        check(host.Outgoing(1500, out _) == go, "dropped commit is repeated");
        guest.Receive(1, go, false, 1500); guest.Receive(1, go, false, 1501);
        check(guest.TakeTransition()?.Destination?.Y == at.Y && guest.TakeTransition() == null, "retries never teleport twice");

        foreach (int size in new[] { 3, 4 })
        {
            seats = Enumerable.Range(1, size).Select(i => (byte)i).ToArray();
            host = Book(1);
            check(host.Begin(20, new TravelPlan(null), false, 100), "start a larger rest vote");
            string larger = host.Outgoing(100, out _);
            foreach (byte id in seats.Skip(1).Take(size - 2))
            { var b = Book(id); b.Receive(1, larger, false, 102); b.Answer(true); host.Receive(id, b.Outgoing(103, out _), false, 104); }
            host.Outgoing(104, out _);
            check(host.Voting && host.TakeTransition() == null, "every current player must answer, including a legacy seat");
            host.Context(1, 1, seats, false, PosseTravelBook.VoteMs + 100);
            string expired = host.Outgoing(PosseTravelBook.VoteMs + 100, out _);
            check(expired.Contains("cancel") && host.TakeTransition() == null, "missing peer expires without a transition");
            guest = Book(2); guest.Receive(1, expired, false, 20100); guest.Receive(1, larger, false, 20101);
            check(!guest.Asking, "out-of-order cancel prevents a stale prompt");
        }

        host = Book(1); guest = Book(2);
        host.Begin(30, new TravelPlan(null), false, 200);
        guest.Receive(1, host.Outgoing(200, out _), false, 201);
        guest.Answer(false);
        host.Receive(2, guest.Outgoing(201, out _), false, 202);
        check(!host.Voting && host.Outgoing(202, out _).EndsWith("declined") && host.TakeTransition() == null, "N cancels promptly");
        host.Context(1, 1, seats, false, 5000);
        host.Begin(31, new TravelPlan(null), false, 5000);
        host.Context(1, 1, new byte[] { 1, 2 }, false, 5001);
        check(!host.Voting && host.Outgoing(5001, out _).EndsWith("roster"), "leaving never reduces the required quorum");
        guest = Book(2);
        guest.Receive(1, "R1 ask 32 1,2,3,4 rest", false, 5000); guest.Answer(true);
        guest.Context(2, 1, seats, true, 5001);
        guest.Receive(1, "R1 go 32", false, 5002);
        check(guest.Outgoing(5002, out _).Contains(" no ") && guest.TakeTransition() == null, "entering a mission withdraws previous consent");
        guest.Context(2, 3, seats, false, 5003);
        guest.Receive(1, "R1 ask 33 1,2,3,4 rest", false, 5005);
        check(!guest.Asking, "former host cannot request a vote after handover");

        check(WaypointNotice.Route(false, false, false, false, null, new Vec3(), at) == null, "GPS toggle disables the host waypoint");
        check(WaypointNotice.Route(true, false, false, false, null, new Vec3(), at)?.X == at.X, "GPS toggle follows the host waypoint");
        check(WaypointNotice.Route(true, false, true, false, null, new Vec3(), at) == null
            && WaypointNotice.Route(true, false, false, true, null, new Vec3(), at) == null, "personal route and mission GPS retain priority");
        check(WaypointNotice.Route(false, false, false, false, new[] { new Vec3(99, 1, 0) }, new Vec3(), at)?.X == 99, "host waypoint toggle preserves mission objectives");
    }
}
