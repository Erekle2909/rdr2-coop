using System;
using System.Collections.Generic;
using RDR2Coop.Net;

static class CompanionAppearanceTests
{
    public static void Run(Action<bool, string> check)
    {
        const byte host = 1;
        const uint party = 17, charles = 0x53DD98DF, sadie = 0x155E51DB;
        var lease = new CompanionLookLease();
        var role = new CompanionLook { Party = party, Sequence = 1, Model = charles, Outfit = 0x13 };
        var encoded = Protocol.NoticePacket(new NoticeMsg { Kind = NoticeKind.CompanionAppearance, Text = role.Format() }, 2);
        var packet = Protocol.Read(encoded, encoded.Length);
        check(packet.To == 2 && (byte)packet.Notice.Kind == 39 && Protocol.Version == 14
            && CompanionLook.TryRead(packet.Notice.Text, out var decoded) && decoded.Outfit == 0x13 && CompanionLook.Name(decoded.Model) == "Charles", "native role and outfit travel in optional notice 39");
        check(!CompanionLook.TryRead("v1 17 2 DEADBEEF 0", out _) && !CompanionLook.TryRead("v1 17 2 0 2", out _)
            && !CompanionLook.TryRead("v1 17 0 53DD98DF 0", out _), "unknown models and malformed messages rejected");
        check(!lease.Receive(3, host, party, role.Format(), 10) && !lease.Receive(host, host, 9, role.Format(), 20)
            && lease.Receive(host, host, party, role.Format(), 30), "assignment requires the active party and actual host");
        check(lease.Active(host, party, 2000) == charles && lease.Active(3, party, 2000) == 0
            && lease.Active(host, party + 1, 2000) == 0, "role belongs to its session and party");
        var sameSequence = role; sameSequence.Model = sadie;
        check(!lease.Receive(host, host, party, sameSequence.Format(), 2000), "sequence cannot change character");
        check(lease.Receive(host, host, party, role.Format(), 4000) && lease.Active(host, party, 9000) == charles
            && lease.Active(host, party, 12000) == 0, "heartbeats keep a role alive and disconnect expires it");
        lease.Close();
        check(!lease.Receive(host, host, party, role.Format(), 12500) && lease.Active(host, party, 12501) == 0, "late pre-cutscene role cannot reapply");
        role.Model = sadie; role.Sequence++;
        check(lease.Receive(host, host, party, role.Format(), 12600) && lease.Active(host, party, 12601) == sadie, "a fresh role after a cutscene or reassignment can apply");
        var end = new CompanionLook { Party = party, Sequence = 3 };
        check(lease.Receive(host, host, party, end.Format(), 13000) && !lease.Receive(host, host, party, role.Format(), 13001)
            && lease.Active(host, party, 13002) == 0, "authoritative release survives delayed role packet");
        lease.Clear(); role.Sequence = 1;
        check(lease.Receive(3, 3, party, role.Format(), 13300), "new host starts its own sequence after disconnect");
        check(CompanionLook.FaceApplied(13, 42, 42) && !CompanionLook.FaceApplied(13, 42, 13)
            && !CompanionLook.FaceApplied(13, 13, 13) && !CompanionLook.FaceApplied(13, 0, 0),
            "clothes alone or unreadable face never pass appearance verification");
        var before = new Appearance { Model = charles, Tags = new List<MetaTag> { new MetaTag { Drawable = 13 }, new MetaTag { Drawable = 25 }, new MetaTag { Drawable = 42 } } };
        var after = new Appearance { Model = charles, Tags = new List<MetaTag> { new MetaTag { Drawable = 42 }, new MetaTag { Drawable = 13 } } };
        check(CompanionLook.RemovedDrawable(before, after) == 25 && CompanionLook.Contains(before, 25), "removing HEADS on the private clone identifies the real drawable even when slots reorder");
        after.Tags.RemoveAt(0);
        check(CompanionLook.RemovedDrawable(before, after) == 0 && CompanionLook.RemovedDrawable(before, default) == 0, "an incomplete clone or two missing drawables cannot identify the face");
        check(CompanionLook.SamePlayer(7, 31, 7, 31) && !CompanionLook.SamePlayer(7, 31, 8, 31)
            && !CompanionLook.SamePlayer(7, 31, 7, 32), "restore cannot overwrite an externally replaced protagonist");
    }
}
