using System;
using System.Collections.Generic;
using System.Diagnostics;
using System.IO;
using System.Linq;
using System.Net;
using System.Text.Json;
using System.Threading;
using System.Threading.Tasks;
using RDR2Coop.Net;

// The single real guest supplies its own controls. This host models one rabbit, with no native mission or horse.
static class RenderedRabbitHost
{
    public static int Run(string[] args)
    {
        int joinWait = 300;
        if ((args.Length != 4 && args.Length != 5) || !int.TryParse(args[1], out int port) || port < 1 || port > 65535
            || !int.TryParse(args[3], out int seconds) || seconds < 20 || seconds > 300
            || (args.Length == 5 && (!int.TryParse(args[4], out joinWait) || joinWait < 5 || joinWait > 600)))
        {
            Console.Error.WriteLine("--rendered-rabbit-host LOOPBACK_PORT PASSWORD_FILE SECONDS (20..300) [JOIN_SECONDS (5..600)]");
            return 2;
        }
        var claims = new MissionCarryClaims();
        uint party = (uint)Random.Shared.Next(1, int.MaxValue);
        ushort rabbit = (ushort)Random.Shared.Next(1, ushort.MaxValue);
        string run = Guid.NewGuid().ToString("N");
        const int body = 1; // fixture-local entity token for MissionCarryClaims
        claims.Reset(1, 2, party, 0);
        var clock = Stopwatch.StartNew();
        var stop = Task.Run(() => Console.ReadLine() == "end");
        byte guest = 0;
        Vec3 anchor = default, human = default;
        bool accepted = false, dead = false, emitted = false;
        long liveAt = -1, nextParty = 0, nextWorld = 0, heard = -1;
        uint worldSeq = 0, lastClaimSeq = 0;
        string failure = null;
        void Emit(object value) => Console.WriteLine(JsonSerializer.Serialize(value));
        using (var link = new ServerLink("RabbitFixture", true, File.ReadAllText(args[2]).Trim(), IPAddress.Loopback.ToString(), port)
               { Build = "rabbit-fixture" })
        {
            link.Joined += () =>
            {
                if (!link.IAmHost) { failure = "Fixture did not receive the host seat"; return; }
                Emit(new { @event = "ready", run, host = link.MyId, party, rabbit });
            };
            link.Disconnected += why => failure = why;
            link.RosterChanged += () =>
            {
                if (link.Roster.Count > 2 || (guest != 0 && !link.Roster.Any(r => r.Id == guest)))
                    failure = "Fixture party changed";
            };
            link.PartyReceived += (from, message) =>
            {
                if (from != guest || message.PartyId != party) return;
                if (message.Kind == PartyKind.Accept) accepted = true;
                if (message.Kind == PartyKind.Decline || message.Kind == PartyKind.End) failure = "Guest left the fixture party";
            };
            link.StateReceived += (from, state, now) =>
            {
                if (link.Roster.Count != 2 || from == link.MyId || !link.Roster.Any(r => r.Id == from)) return;
                if (guest != 0 && from != guest) { failure = "Guest identity changed"; return; }
                if ((state.Flags & (StateFlags.Dead | StateFlags.Downed | StateFlags.ScreenFaded | StateFlags.InCutscene
                                    | StateFlags.InMission | StateFlags.Mounted | StateFlags.Driving)) != 0 || state.VehicleId != 0) return;
                if (!float.IsFinite(state.Position.X) || !float.IsFinite(state.Position.Y) || !float.IsFinite(state.Position.Z)
                    || !float.IsFinite(state.Heading)) return;
                if (guest == 0)
                {
                    if (state.CarriedEntityId != 0 || state.Carrying != 0) return;
                    guest = from;
                }
                heard = now;
                if (liveAt < 0)
                {
                    double angle = state.Heading * Math.PI / 180;
                    anchor = state.Position + new Vec3((float)-Math.Sin(angle), (float)Math.Cos(angle), 0) * 1.2f;
                    human = state.Position + new Vec3(3, 0, 0);
                }
                if (!accepted) return;
                ushort id = state.CarryOwner == link.MyId ? state.CarriedEntityId : (ushort)0;
                bool valid = dead && id == rabbit;
                byte before = claims.Claimant(rabbit, body, now);
                claims.Observe(guest, state.Seq, id, valid ? body : 0, valid,
                    valid && Vec3.Distance(anchor, state.Position) <= MissionCarryClaims.PickupRange, now, now);
                if (valid && RenderedRabbitRules.NewAward(before, claims.Claimant(rabbit, body, now), guest)) lastClaimSeq = state.Seq;
            };
            try
            {
                while (clock.ElapsedMilliseconds < (liveAt < 0 ? joinWait * 1000L : liveAt + seconds * 1000L)
                       && failure == null && !(stop.IsCompletedSuccessfully && stop.Result))
                {
                    long now = clock.ElapsedMilliseconds;
                    link.Poll(now);
                    if (guest != 0 && now - heard > 3000) { failure = "Guest stopped sending playable on-foot state"; break; }
                    if (guest != 0 && now >= nextParty)
                    {
                        nextParty = now + 750;
                        link.SendParty(new PartyMsg { Kind = accepted ? PartyKind.Members : PartyKind.Invite, PartyId = party,
                            Members = accepted ? new List<byte> { guest } : null });
                    }
                    if (guest != 0 && now >= nextWorld)
                    {
                        nextWorld = now + 100;
                        link.SendState(new PlayerState { Seq = ++worldSeq, TimeMs = (int)now, Health = 255,
                            Flags = StateFlags.Bubbles | (accepted ? StateFlags.InMission : StateFlags.None),
                            PedModel = ToolUtil.Joaat("cs_charlessmith"), Position = human });
                        if (accepted)
                        {
                            if (liveAt < 0) { liveAt = now; Emit(new { @event = "live", run, guest }); }
                            if (!dead && now - liveAt >= 10000) { dead = true; Emit(new { @event = "dead", run, guest }); }
                            byte winner = claims.Claimant(rabbit, body, now);
                            var animal = new EntityState { Id = rabbit, Model = HuntingRabbitStow.RabbitModel, Position = anchor,
                                Flags = EntityFlags.Animal | (dead ? EntityFlags.Dead | EntityFlags.Blipped : EntityFlags.None),
                                HealthPct = dead ? (byte)0 : (byte)100, Action = dead ? EntityAction.MissionCarcass : EntityAction.None };
                            animal.SetMissionCarrier(winner);
                            link.SendWorld(new WorldSnapshot { Seq = worldSeq,
                                Entities = new List<EntityState> { animal } });
                            if (!emitted && winner == guest && lastClaimSeq != 0)
                            {
                                emitted = true;
                                Emit(new { @event = "award", run, guest, carryOwner = link.MyId, carriedEntityId = rabbit,
                                    guestSequence = lastClaimSeq, worldSequence = worldSeq, winner });
                            }
                        }
                    }
                    Thread.Sleep(20);
                }
            }
            finally
            {
                if (accepted)
                {
                    link.SendWorld(new WorldSnapshot { Seq = ++worldSeq, Entities = new List<EntityState>() });
                    link.SendParty(new PartyMsg { Kind = PartyKind.End, PartyId = party });
                }
            }
        }
        Emit(new { @event = "ended", run, reason = failure ?? "fixture deadline", hostAwardPublished = emitted });
        return emitted && failure == null ? 0 : 1;
    }
}
