using System.Collections.Generic;
using System.Linq;
using RDR2Coop.Net;

static partial class NetTests
{
    static void HuntingRabbitTransport()
    {
        var pins = new HuntingRabbitPins();
        var slots = new ulong[HuntingRabbitStow.RabbitSlots];
        slots[0] = 1; slots[1] = 3; slots[2] = 91; slots[26] = 92; slots[50] = 93;
        var world = new EntityIds();
        ushort rabbitId = world.IdFor(91, 0);
        var party = new[] { new Vec3(100, 0, 0) }; // the players walked away from the body in the host's world
        for (ulong phase = 1; phase <= 3; phase++)
        {
            slots[0] = phase;
            pins.Refresh(243, slots);
            var candidates = new List<Candidate> { new Candidate { Handle = 94, Dead = true, Position = new Vec3(49, 0, 0) },
                new Candidate { Handle = 95, Key = true, Position = party[0] } };
            candidates.AddRange(pins.Handles.Select(h => new Candidate { Handle = h, Dead = true, MissionCarcass = pins.Contains(h) }));
            var picked = EntitySelector.Pick(candidates, party, 3);
            Check(picked.Count == 3 && picked.Contains(91) && picked.Contains(92) && picked.Contains(93),
                  "three mission carcasses retain their places under a saturated snapshot cap");
            world.KeepOnly(picked, (long)phase * 1000);
            Check(world.HandleFor(rabbitId) == 91, "active owner ID survives a walk beyond the ordinary corpse radius");
            Check(!EntitySelector.Pick(candidates, party, 192).Contains(94), "ambient carcass at 51 m remains outside the snapshot");
        }
        slots[26] = 77;
        pins.Refresh(244, slots);
        Check(pins.Contains(77) && !pins.Contains(92), "retry with a replacement rabbit releases former slot occupant");
        slots[0] = 5;
        pins.Refresh(244, slots);
        Check(pins.Handles.All(h => h == 0), "native transfer phase ended");
        slots[0] = 3;
        pins.Refresh(244, slots);
        pins.Refresh(0, slots);
        Check(!pins.Contains(91), "stopped hunting1 thread releases all previous pins despite stale slot contents");
        pins.Refresh(244, slots);
        pins.Refresh(-1, null);
        Check(!pins.Contains(93), "failed read releases all pins");
        slots[1] = 4;
        pins.Refresh(244, slots);
        Check(!pins.Contains(91), "wrong native array layout refused");
    }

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
        Check(HuntingRabbitStow.StandInMount(6201, 6202, 6201) == 6201, "currently ridden and published mission horse");
        Check(HuntingRabbitStow.StandInMount(0, 6201, 6201) == 6201, "the same published horse waits on dismount");
        Check(!HuntingRabbitStow.MatchesDestination(horse, HuntingRabbitStow.StandInMount(6202, 6201, 6202)),
              "riding a stolen horse cannot redirect the stow to the nearby mission horse");
        Check(!HuntingRabbitStow.MatchesDestination(horse, HuntingRabbitStow.StandInMount(0, 6202, 6202)),
              "dismounting the stolen horse still identifies its stand-in");
        Check(HuntingRabbitStow.StandInMount(0, 6201, 6202) == 0 && HuntingRabbitStow.StandInMount(0, 0, 6201) == 0,
              "a mount changed by the game or a missing last mount supplies no stand-in identity");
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
