using RDR2Coop.Net;

static partial class NetTests
{
    static void GuestHuntingHorseStow()
    {
        var held = new GuestRabbitPickup { Owner = 1, Handle = 4501, RabbitId = 73, HeldAt = 10000 };
        Check(held.StillOwns(1, 73, 10000) && held.StillOwns(1, 73, 15000), "shoulder pickup survives native stow animation");
        Check(!held.StillOwns(2, 73, 10000) && !held.StillOwns(1, 74, 10000), "different owner or same-model rabbit refused");
        Check(!held.StillOwns(1, 0, 10000) && !held.StillOwns(1, 73, 15001) && !held.StillOwns(1, 73, 9999), "unmapped, stale, or out-of-order pickup refused");
        Check(!default(GuestRabbitPickup).StillOwns(1, 73, 10000), "no local shoulder pickup");

        var slots = new ulong[HuntingRabbitStow.HorseSlot - HuntingRabbitStow.FirstSlot + 1];
        slots[1] = 3; slots[26] = 7801; slots[110] = 6201;
        string line = HorseStowMsg.Write(11, HuntingRabbitStow.RabbitModel, HorseStowKind.Dead, 73, 5);
        var wire = Protocol.NoticePacket(new NoticeMsg { Kind = NoticeKind.HorseStow, Text = line }, 1);
        var packet = Protocol.Read(wire, wire.Length);
        Check(packet != null && HorseStowMsg.Read(packet.Notice.Text, out var msg) && msg.OwnerId == 73 && msg.HorseId == 5,
              "world horse and rabbit identities survive the relay packet");
        int? horse = HuntingRabbitStow.MissionHorse(slots, 7801);
        Check(HuntingRabbitStow.MatchesDestination(horse, 6201), "host resolves exact native identities in its own world");
        Check(!HuntingRabbitStow.MatchesDestination(horse, 6202) && !HuntingRabbitStow.MatchesDestination(horse, 0), "another nearby horse or a retired world ID cannot substitute");
        Check(!HuntingRabbitStow.MatchesDestination(HuntingRabbitStow.MissionHorse(slots, 7802), 6201), "ambient rabbit of the same model has no scripted horse");
        slots[110] = 0;
        Check(!HuntingRabbitStow.MatchesDestination(HuntingRabbitStow.MissionHorse(slots, 7801), 0), "missing scripted horse does not match a missing mirror");

        foreach (string bad in new[] { "stow 11 DFB55C81 2 73 73", "stow 11 DFB55C81 2 73 0", "stow 11 DFB55C81 2 0 5",
                                        "stow 11 DFB55C81 2 73 65536", "stow 11 DFB55C81 3 73 5", "stow 11 00000001 2 73 5" })
            Check(!HorseStowMsg.Read(bad, out _), "invalid world-horse handoff refused: " + bad);
        Check(HorseStowMsg.Write(7, 123, HorseStowKind.Pelt) == "stow 7 0000007B 1", "ordinary pelt wire compatible");
        Check(HorseStowMsg.Write(7, HuntingRabbitStow.RabbitModel, HorseStowKind.Dead, 73) == "stow 7 DFB55C81 2 73"
              && HorseStowMsg.Read("stow 7 DFB55C81 2 73", out var legacy) && legacy.HorseId == 0, "ordinary puppet horse retains legacy receipt");
    }
}
