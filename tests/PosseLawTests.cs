using System;
using RDR2Coop.Net;

static class PosseLawTests
{
    public static void Run(Action<bool, string> check)
    {
        const byte owner = 1, culprit = 2, self = 3;
        var at = new Vec3(12, -5, 19);
        var near = new PlayerState { Position = at };
        var boundary = new PlayerState { Position = new Vec3(92, -5, 19) };
        var far = new PlayerState { Position = new Vec3(93, -5, 19) };
        var e = new PosseLawEvent { Id = 42, Crime = LawRules.Murder, Culprit = culprit, At = at };
        check((byte)NoticeKind.SharedLaw == 35 && Protocol.Version == 14, "optional law notice keeps protocol 14");
        var bytes = Protocol.NoticePacket(new NoticeMsg { Kind = NoticeKind.SharedLaw, Text = e.Format() }, self);
        var packet = Protocol.Read(bytes, bytes.Length);
        check(packet.To == self && packet.Notice.Kind == NoticeKind.SharedLaw && PosseLawEvent.TryParse(packet.Notice.Text, out var parsed)
            && parsed.Id == 42 && parsed.Culprit == culprit && parsed.Crime == LawRules.Murder && Vec3.Distance(at, parsed.At) == 0, "law notice payload round trip");
        check(PosseLawEvent.KnownCrime(LawRules.Joaat("CRIME_ROBBERY")) && !PosseLawEvent.KnownCrime(PosseLawEvent.Accomplice)
            && !PosseLawEvent.KnownCrime(LawRules.Joaat("CRIME_SELF_DEFENCE")), "known crimes include robbery and exclude response/self-defence");
        foreach (var wire in new[] { "v2 1 2 E28ECE7E 0 0 0", "v1 1 255 E28ECE7E 0 0 0", "v1 1 2 AF074F6D 0 0 0",
                                     "v1 1 2 E28ECE7E NaN 0 0", "v1 1 2 E28ECE7E 20001 0 0", "v1 0 2 E28ECE7E 0 0 0" })
            check(!PosseLawEvent.TryParse(wire, out _), "malformed or unsafe shared law payload rejected: " + wire);

        bool Accept(PosseLawGate g, byte from, byte me, PlayerState? source, PlayerState? accused, bool on, long now, bool bubbles = false) =>
            g.Accept(from, owner, me, e, source, accused, at, on, now, bubbles);
        var gate = new PosseLawGate();
        check(!Accept(gate, owner, self, near, near, false, 0) && Accept(gate, owner, self, near, near, true, 1),
            "personal law is the default, enabling nearby owner report works");
        check(!Accept(gate, owner, self, near, near, true, 2) && !Accept(gate, owner, self, near, near, true, 90000),
            "duplicate reports are charged just once even much later");
        e.Id = 43;
        check(!Accept(gate, culprit, self, near, near, true, 10, true), "a second witness/source does not charge the same accomplice twice");
        check(!Accept(gate, 4, self, near, near, true, 3001) && !Accept(gate, owner, culprit, near, near, true, 3001),
            "a third party cannot accuse somebody and culprit never gets a second charge");
        check(!Accept(gate, owner, self, null, near, true, 3001) && !Accept(gate, owner, self, near, null, true, 3001),
            "departed sender or accused cannot start a pursuit");
        check(!Accept(gate, owner, self, near, far, true, 3001) && Accept(gate, owner, self, near, boundary, true, 3001),
            "party response is limited to 80 metres around the incident and offender");
        e.Id = 44;
        foreach (var flag in new[] { StateFlags.Downed, StateFlags.Dead, StateFlags.InCutscene, StateFlags.ScreenFaded, StateFlags.InMission })
            check(!Accept(gate, culprit, self, near, new PlayerState { Position = at, Flags = flag }, true, 6005, true), "unavailable culprit " + flag);
        check(!Accept(gate, culprit, self, near, near, true, 6005) && Accept(gate, culprit, self, near, near, true, 6005, true),
            "only the owner reports in a classic world; a linked bubble culprit may report its own game-confirmed crime");
        e.Id = 45;
        check(!gate.Accept(culprit, owner, self, e, near, near, far.Position, true, 9500, true), "distant local player is excluded");
        check(new PosseLawGate().Accept(owner, owner, owner, e, near, near, at, true, 1000), "nearby owning host can respond to a guest crime locally");
        var rate = new PosseLawGate();
        for (int i = 0; i < LawGate.PerMinute; i++)
        {
            e.Id++; check(Accept(rate, owner, self, near, near, true, i * 4000), "within incident rate limit " + i);
        }
        e.Id++;
        check(!Accept(rate, owner, self, near, near, true, 36000), "bounded number of new crimes per receiver per minute");
        e.Id++;
        check(Accept(rate, owner, self, near, near, true, 61000), "new crime eligible after the rate window");
        var rejoin = new PosseLawGate();
        e.Id = 99;
        check(Accept(rejoin, culprit, self, near, near, true, 10, true), "old occupant contributes a witnessed incident");
        e.Id = 1;
        check(!Accept(rejoin, culprit, self, near, near, true, 20, true), "old sequence rejected on the same connection");
        rejoin.Drop(culprit);
        check(Accept(rejoin, culprit, self, near, near, true, 30, true), "new occupant reusing that slot can restart at one");
    }
}
