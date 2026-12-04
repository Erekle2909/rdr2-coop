using System.Collections.Generic;
using System.Linq;
using RDR2Coop.Net;

static partial class NetTests
{
    static void MissionCargoPackets()
    {
        foreach (uint retry in new uint[] { 0, 17 })
        {
            var local = new PlayerState { CheckpointSerial = retry };
            byte[] old = Protocol.State(local);
            var legacy = Protocol.Read(old, old.Length).State;
            Check(legacy.CarryOwner == 0 && legacy.CarriedEntityId == 0 && legacy.CheckpointSerial == retry,
                  "legacy state has no mission cargo");
            local.CarryOwner = 1;
            local.CarriedEntityId = 812;
            byte[] frame = Protocol.State(local);
            var guest = Protocol.Read(frame, frame.Length).State;
            Check(guest.CarryOwner == 1 && guest.CarriedEntityId == 812 && guest.CheckpointSerial == retry && guest.Carrying == 0,
                  "physical custody includes owner and exact ID even when carrying visuals are disabled");
            for (int missing = 1; missing <= 3; missing++)
            {
                var shortFrame = Protocol.Read(frame, frame.Length - missing).State;
                Check(shortFrame.CarryOwner == 0 && shortFrame.CarriedEntityId == 0 && shortFrame.CheckpointSerial == retry,
                      "a partial optional identity cannot designate a corpse");
            }
        }
        var body = new EntityState { Id = 812, Model = HuntingRabbitStow.RabbitModel,
            Flags = EntityFlags.Animal | EntityFlags.Dead, Action = EntityAction.MissionCarcass };
        Check(!body.MissionCarryKnown, "older owner supplies no custody information");
        var pickup = new GuestRabbitPickup();
        Check(pickup.MayStow(2, null), "older owner follows the original transfer path");
        pickup.RequiresAward = true;
        Check(!pickup.MayStow(2, null) && !pickup.MayStow(2, 0) && !pickup.MayStow(2, 3) && pickup.MayStow(2, 2),
              "the same seat must hold the award when its local horse accepts it");
        foreach (byte seat in new byte[] { 0, 1, 2, 4 })
        {
            body.SetMissionCarrier(seat);
            var frame = Protocol.World(new WorldSnapshot { Seq = 2, Entities = new List<EntityState> { body } }).Single();
            var seen = Protocol.Read(frame, frame.Length).World.Entities.Single();
            Check(seen.MissionCarryKnown && seen.MissionCarrier == seat, "an upgraded owner distinguishes available from held");
        }
        body.Action = EntityAction.Lassoed;
        body.Lassoer = 3;
        body.SetMissionCarrier(2);
        Check(body.Lassoer == 3 && !body.MissionCarryKnown, "the ordinary rope holder stays untouched");
    }

    static void HuntingRabbitPickupMarker()
    {
        var rabbit = new EntityState { Id = 31, Model = HuntingRabbitStow.RabbitModel,
            Flags = EntityFlags.Animal | EntityFlags.Blipped };
        Check(rabbit.MirrorBlipStyle(true) == "BLIP_STYLE_COMPANION", "a marked living animal uses its normal map style");
        rabbit.Flags |= EntityFlags.Dead;
        rabbit.Action = EntityAction.MissionCarcass;
        var packet = Protocol.World(new WorldSnapshot { Seq = 2, Entities = new List<EntityState> { rabbit } }).Single();
        var seen = Protocol.Read(packet, packet.Length).World.Entities.Single();
        Check(seen.MirrorBlipStyle(true) == "BLIP_STYLE_PICKUP_ANIMAL", "a host-marked authored corpse keeps its own pickup marker");
        Check(seen.MirrorBlipStyle(false) == null, "a peer's copy or a bound original cannot get a story pickup marker");
        seen.Flags &= ~EntityFlags.Blipped;
        Check(seen.MirrorBlipStyle(true) == null, "removing the host's pickup marker removes the replica's marker");
        seen = rabbit; seen.Action = EntityAction.None;
        Check(seen.MirrorBlipStyle(true) == null, "an ordinary dead rabbit stays unmarked even with a native blip");
        seen = rabbit; seen.Model++;
        Check(seen.MirrorBlipStyle(true) == null, "a different species cannot use the rabbit pickup style");
    }

    static void HuntingRabbitStowRetry()
    {
        const int me = 123, other = 321;
        var held = new GuestRabbitPickup { Owner = 1, RabbitId = 73, Handle = 4501, HeldAt = 12000 };
        Check(!held.TookBackFromHorse(1, 73, me, me, true), "overlapping shoulder and old cargo during animation cannot trigger a retry");
        Check(!held.TookBackFromHorse(1, 73, me, 0, false) && !held.TookBackFromHorse(1, 73, me, other, false),
            "unattached bodies and another player's pickup never release our first receipt");
        Check(!held.TookBackFromHorse(2, 73, me, me, false) && !held.TookBackFromHorse(1, 74, me, me, false)
            && !held.TookBackFromHorse(1, 0, me, me, false), "another owner or another copy of that model cannot rearm the sent body");
        Check(held.TookBackFromHorse(1, 73, me, me, false), "the original recipient, exact entity and newly observed local shoulder rearm the sent body");
        Check(!default(GuestRabbitPickup).TookBackFromHorse(0, 0, 0, 0, false), "missing native identities cannot rearm any stow");
    }

    static void HuntingRabbitStowLayout()
    {
        const int body = 180, horse = 210;
        var slots = new ulong[HuntingRabbitStow.HorseSlot - HuntingRabbitStow.FirstSlot + 1];
        slots[0] = 3; slots[1] = HuntingRabbitStow.RabbitCount; slots[2] = body; slots[slots.Length - 1] = horse;
        Check(!HuntingRabbitStow.TryClassifyRabbit(true, true, -1, slots, body, out _),
              "a failed fresh read cannot reuse stale slots for a party or nonparty sender");
        Check(!HuntingRabbitStow.TryClassifyRabbit(true, false, 0, slots, body, out _),
              "unknown rabbit identity during the hunt cannot use the ordinary horse route");
        Check(!HuntingRabbitStow.TryClassifyRabbit(false, true, 0, null, body, out _),
              "loss of the mission name cannot reclassify a pinned real rabbit");
        Check(HuntingRabbitStow.TryClassifyRabbit(true, true, 9, slots, body, out var destination) && destination == horse,
              "a fresh retransmission resolves the exact original and authored horse");
        slots[1] = 2;
        Check(!HuntingRabbitStow.TryClassifyRabbit(true, true, 9, slots, body, out _), "wrong native array length fails closed");
        slots[1] = HuntingRabbitStow.RabbitCount;
        slots[2]++;
        Check(!HuntingRabbitStow.TryClassifyRabbit(true, true, 9, slots, body, out _),
              "a replaced native rabbit cannot become an ambient transfer while still pinned");
        Check(HuntingRabbitStow.TryClassifyRabbit(true, false, 9, slots, body, out destination) && destination == null
              && HuntingRabbitStow.TryClassifyRabbit(false, false, 0, null, body, out destination) && destination == null,
              "positively ambient rabbits and ordinary free-roam transfers retain their own-horse route");
    }

    static void HuntingRabbitWithVisualsOff()
    {
        const uint rabbit = HuntingRabbitStow.RabbitModel;
        var dead = new EntityState { Id = 45, Model = rabbit, Flags = EntityFlags.Dead | EntityFlags.Animal,
                                     Action = EntityAction.MissionCarcass };
        var chunk = Protocol.World(new WorldSnapshot { Seq = 1, Entities = new List<EntityState> { dead } }).Single();
        var received = Protocol.Read(chunk, chunk.Length).World.Entities.Single();
        Check(received.MissionRabbit, "the party can recognize the pinned native rabbit on its normal world stream");
        received.Action = EntityAction.None;
        Check(!received.MissionRabbit, "an ordinary corpse and an older owner's untagged rabbit do not use the exception");
        received = dead; received.Flags = EntityFlags.Animal;
        Check(!received.MissionRabbit, "the live animal is never a carcass target");
        received = dead; received.Model = 123;
        Check(!received.MissionRabbit, "a matching action cannot mark another model as the mission rabbit");
        foreach (bool guestVisuals in new[] { false, true })
        foreach (bool hostVisuals in new[] { false, true })
        {
            Check(HuntingRabbitStow.AllowTransfer(guestVisuals, dead.MissionRabbit)
                && HuntingRabbitStow.AllowTransfer(hostVisuals, HuntingRabbitStow.RequiredCargo(3, 91, true)),
                "the exact mission transfer is independent of both presentation settings");
        }
        Check(!HuntingRabbitStow.RequiredCargo(5, 91, true) && !HuntingRabbitStow.RequiredCargo(3, 0, true)
            && !HuntingRabbitStow.RequiredCargo(3, null, true) && !HuntingRabbitStow.RequiredCargo(3, 91, false),
            "late phase, different rabbit, unavailable horse or nonmember cannot bypass disabled carrying");
        Check(!HuntingRabbitStow.AllowTransfer(false, false) && HuntingRabbitStow.AllowTransfer(true, false),
            "ambient horse cargo still obeys the display setting");
        Check(GuestRabbitPickup.TryHorseId(101, 101, 0, false, out var waiting) && waiting == 0
            && !GuestRabbitPickup.TryHorseId(101, 101, 0, true, out _),
            "a native waiting-horse attachment sends the stand-in form exactly once with either setting");
        foreach (bool generalScan in new[] { false, true })
            Check(GuestRabbitPickup.TryHorseId(202, 101, 19, generalScan, out var world) && world == 19
                && !GuestRabbitPickup.TryHorseId(303, 101, 0, generalScan, out _)
                && !GuestRabbitPickup.TryHorseId(0, 0, 0, generalScan, out _),
                "only the actual waiting horse or an identified mirror can receive a picked-up mission rabbit");
    }

    static void DisplayedHorseCargoPrompt()
    {
        var locked = new HashSet<int>();
        int calls = 0;
        var prompts = new HorseCargoPrompt((horse, block) =>
        {
            Check(block ? locked.Add(horse) : locked.Remove(horse), "changed each native lock once");
            calls++;
        });
        prompts.Update(37, 0);
        prompts.Update(37, 91);
        Check(locked.SetEquals(new[] { 37 }) && calls == 1, "another horse's stow preserves the displayed cargo lock");
        prompts.Update(37, 37);
        prompts.Update(37, 37);
        Check(locked.Count == 0 && calls == 2, "native stow is available beside the intended horse");
        prompts.Update(37, 0);
        Check(locked.Contains(37), "stepping away restores the remaining display's protection");
        prompts.Update(0, 0);
        Check(locked.Count == 0, "removing reflected cargo must not block future stows on an empty horse");
        prompts.Update(37, 37);
        Check(locked.Count == 0, "displaying cargo during the interaction must not interrupt it");
        prompts.Update(37, 0);
        prompts.Update(91, 0);
        Check(locked.SetEquals(new[] { 91 }), "replacing the carrier releases the old horse");
        prompts.Update(0, 0);
        Check(locked.Count == 0, "deleting the puppet releases its last cargo lock");
    }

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
        Check(held.CanUseWaitingHorse(1, 5) && !held.CanUseWaitingHorse(2, 1) && !held.CanUseWaitingHorse(1, 5.1f)
              && !default(GuestRabbitPickup).CanUseWaitingHorse(1, 0), "native stow prompt is for the owner of a nearby exact carried rabbit");
        var mounts = new List<EntityState>();
        foreach (int ped in new[] { 21, 32, 43 })
            mounts.Add(new EntityState { Id = (ushort)ped, Model = 0x1234, Flags = EntityFlags.Animal | EntityState.OwnerHorseFlags(ped, 21, 32) });
        var part = Protocol.World(new WorldSnapshot { Seq = 1, Entities = mounts }).Single();
        var horses = Protocol.Read(part, part.Length).World.Entities;
        Check(horses[0].ProtectedFromHits && (horses[0].Flags & EntityFlags.PlayerHorse) != 0,
              "the last ridden horse alone is replaced by the guest's waiting puppet horse");
        Check(horses[1].ProtectedFromHits && (horses[1].Flags & EntityFlags.PlayerHorse) == 0 && !horses[2].ProtectedFromHits,
              "separate active horse of the same breed remains a protected, independently stowable world horse");
        Check(EntityState.OwnerHorseFlags(21, 21, 21) == EntityFlags.PlayerHorse
              && EntityState.OwnerHorseFlags(21, 0, 21) == EntityFlags.Protected, "same horse and never-mounted active horse");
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

    static void RenderedRabbitGuards()
    {
        Check(RenderedRabbitRules.FreeRoam(true, false, null, 0), "idle readable Story state permits pickup");
        Check(!RenderedRabbitRules.FreeRoam(true, true, null, 0) && !RenderedRabbitRules.FreeRoam(true, false, "mudtown3", 0)
              && !RenderedRabbitRules.FreeRoam(true, false, null, 55) && !RenderedRabbitRules.FreeRoam(false, false, null, 0),
              "running mission, intro-only thread, sticky failure or unknown globals prevent the probe");
        float[] worldPool = { 1.2f, 17f, 275f }; // intended carcass, two dead peds returned by the full pool scan
        Check(!worldPool.Skip(1).Any(RenderedRabbitRules.InReach), "distant corpses cannot block a local pickup");
        Check(RenderedRabbitRules.InReach(1.8f) && !RenderedRabbitRules.InReach(1.81f) && !RenderedRabbitRules.InReach(float.NaN),
              "only a competing corpse inside native prompt reach blocks the input");
        var claims = new MissionCarryClaims();
        claims.Reset(1, 2, 3, 0);
        uint award = 0;
        foreach (uint sequence in new uint[] { 20, 22, 21 })
        {
            byte before = claims.Claimant(73, 103, 150);
            claims.Observe(2, sequence, 73, 103, true, true, 150, 150);
            if (RenderedRabbitRules.NewAward(before, claims.Claimant(73, 103, 150), 2)) award = sequence;
        }
        Check(award == 20, "a renewal and reordered packet before the next world echo preserve the awarding packet");
    }
}
