using System;
using System.Linq;
using RDR2Coop.Net;

static class MissionRendezvousTests
{
    public static void Run(Action<bool, string> check)
    {
        var site = new Vec3(-106f, -12f, 95f);
        var second = site + new Vec3(80, 0, 0);
        var away = site + new Vec3(100, 100, 0);
        var nearby = site + new Vec3(3, 2, 0);
        var host = new PlayerState { Position = away };
        var markers = new[] { new Objective { Position = site, Radius = 8 }, new Objective { Position = second, Radius = 8 } };
        var empty = new Objective[0];
        var snapshots = new Interpolator();
        check(!snapshots.Fresh(1, 2000), "a guest without a position cannot offer a rendezvous");
        snapshots.Push(new PlayerState { Seq = 1, Position = site }, 100);
        snapshots.Push(new PlayerState { Seq = 1, Position = site }, 2090);
        check(snapshots.Fresh(2100, 2000) && !snapshots.Fresh(2101, 2000), "a duplicate position cannot refresh a visitor after a stall");

        var visitor = new MarkerArrival();
        host.Flags = StateFlags.ScreenFaded;
        check(visitor.Tick(markers, nearby, host, 0) == MarkerRequest.None, "arrival during a fade waits");
        host.Flags = StateFlags.None;
        check(visitor.Tick(markers, nearby, host, 100) == MarkerRequest.First, "still at the marker when the host is ready");
        check(visitor.Tick(markers, nearby, host, 200) == MarkerRequest.None
            && visitor.Tick(markers, nearby, host, 600) == MarkerRequest.Repeat
            && visitor.Tick(markers, nearby, host, 16000) == MarkerRequest.None, "one bounded retransmission per visit");
        visitor.Tick(empty, nearby, host, 16100);
        check(visitor.Tick(markers, nearby, host, 16110) == MarkerRequest.First, "retry rearms a guest who stayed at the same place");
        visitor.Tick(markers, away, host, 16200);
        check(visitor.Tick(markers, second, host, 16300) == MarkerRequest.None
            && visitor.Tick(markers, second, host, 31110) == MarkerRequest.First, "cooldown defers the next arrival without consuming it");

        for (int seats = 2; seats <= 4; seats++)
        {
            var offer = new MarkerOffer();
            check(!offer.Accept() && !offer.Open(2, null, markers, away, 0) && !offer.Open(2, away, markers, away, 0),
                "no prompt for an absent member or unverified location");
            check(offer.Open(2, nearby, markers, away, 50) && !offer.Accepted, "first guest opens an offer without moving the host");
            for (byte id = 3; id <= seats; id++)
                check(!offer.Open(id, second, markers, away, 100) && offer.Guest == 2, "another marker cannot replace the first guest");
            check(offer.Accept() && !offer.Open(2, second, markers, away, 510)
                && offer.Validate(nearby, markers, away, 520) && offer.Marker.Equals(site), "consent stays bound to the original marker");
            offer.Defer();
            check(!offer.Accepted && offer.Guest == 2 && offer.Validate(nearby, markers, away, 525) && offer.Accept(),
                "a blocked spawn keeps the same guest invitation and requires fresh host consent");
            check(!offer.Validate(second, markers, away, 530) && !offer.Accepted && !offer.Accept(),
                "walking off the marker cancels queued consent");
            check(offer.Open(2, nearby, markers, away, 540) && !offer.Validate(null, markers, away, 550), "disconnect cancels the prompt");
            check(offer.Open(2, nearby, markers, away, 560) && !offer.Validate(nearby, empty, away, 570), "mission start cancels the prompt");
            check(offer.Open(2, nearby, markers, away, 580) && !offer.Open(2, nearby, markers, away, 12570)
                && !offer.Validate(nearby, markers, away, 12581), "duplicate requests never extend the host's deadline");
            check(offer.Open(2, nearby, markers, away, 12600) && !offer.Validate(nearby, markers, site, 12610),
                "a host who arrived independently needs no teleport");
            check(offer.Open(2, nearby, markers, away, 12700) && offer.Decline() && !offer.Accept()
                && !offer.Open(2, nearby, markers, away, 13200), "N closes the prompt and a retransmitted request cannot reopen it");
            if (seats > 2)
            {
                check(!offer.Open(3, nearby, markers, away, 13210), "another guest waiting at the declined marker cannot repeat the same invitation");
                check(offer.Open(3, second, markers, away, 13220), "a guest can still invite the host to a different marker");
            }
        }

        // The recorded rendezvous stopped outside Javier's on-foot trigger for 163 seconds.
        var saloonLanding = new Vec3(-312.77097f, 800.84894f, 119.480576f);
        var door = MarkerOffer.SaloonDoor;
        var candidates = Landing.Candidates(door, 0, 0, false, door).Where(MarkerOffer.InSaloonDoor);
        check(!MarkerOffer.InSaloonDoor(saloonLanding) && candidates.First().Equals(door),
            "Javier's preferred landing is inside the doorway that the recorded marker landing missed");
        check(MarkerOffer.InSaloonDoor(new Vec3(-307.3f, 798.5f, 118.8f))
            && !MarkerOffer.InSaloonDoor(door + new Vec3(1.5f, 0, 0))
            && !MarkerOffer.InSaloonDoor(door + new Vec3(0, 0, 2)),
            "the on-foot entrance includes the recorded approach and excludes walls and the floor above");

        var wake = new WakeConsent();
        check(!wake.Press(true), "no Wake input before the host consents");
        wake.Begin(2, 17, 100);
        check(wake.Valid(17, true, 500) && !wake.Press(false) && wake.Press(true) && !wake.Press(true),
            "the confirmed visit presses the real prompt once, only when active");
        wake.Begin(2, 17, 20000);
        check(!wake.Valid(17, true, 30000) && !wake.Press(true), "a late Wake prompt receives no input");
        wake.Begin(3, 17, 40000);
        check(!wake.Valid(17, false, 41000) && !wake.Press(true), "an absent visitor invalidates the confirmed start");
        wake.Begin(4, 17, 42000);
        check(!wake.Valid(18, true, 42001) && !wake.Press(true), "changing party discards pending consent");
    }
}
