using System;
using System.Collections.Generic;
using System.Diagnostics;
using System.Linq;
using System.Threading;
using RDR2Coop.Net;

// Headless host for test_carry_relay.py. Only the Story thread, native body handles and positions
// are fixtures. The guest input, state codec, arbiter, world echo and receipt codec run normally.
static class RabbitRelayFixture
{
    const ushort First = 41, Second = 42;
    const int Horse = 900;
    const uint Party = 102;

    static int Handle(ushort id) => id == First ? 701 : id == Second ? 702 : 0;

    public static int Run(int port, string password, int guests)
    {
        if (guests != 2 && guests != 3) return 2;
        var clock = Stopwatch.StartNew();
        var claims = new MissionCarryClaims();
        claims.Reset(0, 0, Party, 0);  // hunting1 stage 2 can already publish its freshly killed mission rabbit
        using (var link = new ServerLink("StoryHost", true, password, System.Net.IPAddress.Loopback.ToString(), port))
        {
            var members = new HashSet<byte>();
            var attempted = new HashSet<byte>();
            var eligible = new HashSet<byte>();
            var reported = new Dictionary<byte, ushort>();
            WorldSnapshot? firstGrant = null;
            bool sendStale = false, awaitingWorldCheck = false;
            uint seq = 0;
            long next = 0;
            link.Joined += () => Console.WriteLine("joined " + link.MyId);
            link.Disconnected += reason => Console.WriteLine("disconnected " + reason);
            link.PartyReceived += (from, party) => {
                if (party.PartyId == Party && party.Kind == PartyKind.Accept && members.Add(from))
                    link.SendParty(new PartyMsg { PartyId = Party, Kind = PartyKind.Members, Members = members.ToList() });
            };
            link.RosterChanged += () => {
                foreach (byte gone in members.Where(g => !link.Roster.Any(p => p.Id == g)).ToList())
                {
                    members.Remove(gone);
                    if (firstGrant.HasValue) sendStale = true;
                    Console.WriteLine("left " + gone);
                }
                claims.KeepRoster(members);
            };
            link.StateReceived += (from, state, received) => {
                if (!members.Contains(from)) return;
                ushort id = state.CarryOwner == link.MyId ? state.CarriedEntityId : (ushort)0;
                if (id == 0 && reported.TryGetValue(from, out ushort previous) && previous != 0)
                    Console.WriteLine("empty " + from + " " + previous);
                reported[from] = id;
                int handle = Handle(id);
                bool stageThree = attempted.Count == guests;
                bool valid = stageThree && handle != 0;
                claims.Observe(from, state.Seq, id, handle, valid, Vec3.Distance(state.Position, default) <= MissionCarryClaims.PickupRange,
                    received, clock.ElapsedMilliseconds);
                if (id == First && state.Carrying == HuntingRabbitStow.RabbitModel && state.CarryKind == Carry.Shoulder)
                {
                    if (stageThree) eligible.Add(from);
                    else if (attempted.Add(from))
                    {
                        Console.WriteLine("attempt " + from + " " + id);
                        if (attempted.Count == guests)
                        {
                            claims.Reset(19, Horse, Party, 0);
                            Console.WriteLine("stage 3");
                        }
                    }
                }
            };
            link.NoticeReceived += (from, notice) => {
                if (members.Contains(from) && notice.Kind == NoticeKind.Text && notice.Text == "world checked")
                    awaitingWorldCheck = false;
                if (notice.Kind != NoticeKind.HorseStow || !HorseStowMsg.Read(notice.Text, out var stow)) return;
                bool allowed = members.Contains(from) && claims.MayStow(from, stow.OwnerId, Handle(stow.OwnerId), clock.ElapsedMilliseconds);
                Console.WriteLine("stow " + from + " " + stow.OwnerId + " " + stow.Seq + " " + (allowed ? "allow" : "deny"));
            };
            while (clock.ElapsedMilliseconds < 60000)
            {
                long now = clock.ElapsedMilliseconds;
                link.Poll(now);
                if (link.State == LinkState.Connected && now >= next)
                {
                    next = now + 80;
                    link.SendState(new PlayerState { Seq = ++seq, Health = 255, TimeMs = (int)now });
                    if (link.Roster.Any(p => p.Id != link.MyId && !members.Contains(p.Id)))
                        link.SendParty(new PartyMsg { PartyId = Party, Kind = PartyKind.Invite });
                    var world = new WorldSnapshot { Seq = seq, Entities = new List<EntityState>() };
                    foreach (ushort id in new[] { First, Second })
                    {
                        var body = new EntityState { Id = id, Model = HuntingRabbitStow.RabbitModel,
                            Flags = EntityFlags.Dead | EntityFlags.Animal, Action = EntityAction.MissionCarcass };
                        body.SetMissionCarrier(claims.Claimant(id, Handle(id), now));
                        world.Entities.Add(body);
                    }
                    // Each contender must report the same continuing hold at stage 3 before seeing the winner.
                    if (!awaitingWorldCheck && (attempted.Count < guests || eligible.Count == guests))
                    {
                        link.SendWorld(world);
                        if (world.Entities[0].MissionCarrier != 0) firstGrant = world;
                        if (sendStale)
                        {
                            link.SendWorld(firstGrant.Value);
                            Console.WriteLine("reordered " + firstGrant.Value.Seq + " " + seq);
                            link.SendNotice(Protocol.Broadcast, NoticeKind.Text, "reordered " + seq);
                            awaitingWorldCheck = true;
                            sendStale = false;
                        }
                    }
                }
                Thread.Sleep(5);
            }
            return 0;
        }
    }
}
