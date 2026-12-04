using System;
using RDR2Coop.Net;

static class BountyCarryTests
{
    public static void Run(Action<bool, string> check)
    {
        var routes = new[] {
            (new Vec3(-76, 1227, 168), "Six Point Cabin", "Valentine sheriff"),
            (new Vec3(-2208, 727, 123), "Hanging Dog Ranch", "Strawberry sheriff"),
            (new Vec3(2454, 259, 68), "Fort Brennand", "Annesburg sheriff"),
            (new Vec3(-4204, -3439, 37), "Fort Mercer", "Armadillo sheriff"),
            (new Vec3(-5984, -3277, -22), "Gaptooth Breach", "Tumbleweed sheriff"),
            (new Vec3(1616, -374, 75), "Lonnie's Shack", "Rhodes sheriff")
        };
        foreach (var route in routes)
        {
            var camp = PosseJobSites.Camp(route.Item1);
            check(camp.Name == route.Item2 && PosseJobSites.Drop(camp.At).Name == route.Item3, route.Item2 + " routes to its nearest sheriff");
        }

        const ulong host = 9, guest = 10, job = 7;
        const ushort target = 23;
        foreach (byte action in new[] { Carry.Shoulder, Carry.Horse, Carry.Nothing })
        {
            string text = BountyCarryCue.Write(host, guest, job, 2, target, action);
            check(BountyCarryCue.Read(text, host, guest, job, target, out uint seq, out byte kind) && seq == 2 && kind == action,
                "the exact target can be carried or released with action " + action);
        }
        var invalid = new[] {
            "carry2 8 10 7 1 23 1", "carry2 9 11 7 1 23 1", "carry2 9 10 6 1 23 1", "carry2 9 10 7 1 21 1",
            "carry2 9 10 7 0 23 1", "carry2 9 10 7 1 23 3", "carry2 9 10 7 1 23 +1"
        };
        foreach (string cue in invalid)
            check(!BountyCarryCue.Read(cue, host, guest, job, target, out _, out _), "reject stale or malformed custody " + cue);
        check(BountyCarryCue.ReadTarget(BountyCarryCue.Target(host, guest, job, target), host, guest, job, out ushort id) && id == target,
            "guest's marked bounty has the exact host entity ID");
        foreach (string cue in new[] { "target2 9 12 7 23", "target2 9 10 8 23", "target2 9 10 7 0" })
            check(!BountyCarryCue.ReadTarget(cue, host, guest, job, out _), "reject wrong seat, job or empty bounty " + cue);
    }
}
