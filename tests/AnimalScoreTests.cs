using System;
using System.Linq;
using RDR2Coop.Net;

static class AnimalScoreTests
{
    public static void Run(Action<bool, string> check)
    {
        const uint rabbit = HuntingRabbitStow.RabbitModel, wolf = 31;
        var dead = new ScoredCorpses();
        check(!dead.Take(17, wolf, 1, true), "an Arthur-sourced wolf still awaiting a guest verdict cannot score to him");
        check(!dead.Take(17, wolf, 0, false), "a missing native source leaves the corpse open");
        check(dead.Take(17, wolf, 2, false) && !dead.Take(17, wolf, 1, false), "a guest verdict wins once over a later native scan");
        dead.Prune((ped, model) => true, ped => true, 100);
        dead.Prune((ped, model) => true, ped => false, 600);
        dead.Prune((ped, model) => true, ped => true, 1100);
        check(!dead.Take(17, wolf, 2, false), "a missed proximity scan does not forget a live corpse handle");
        dead.Prune((ped, model) => false, ped => false, 1600);
        check(dead.Take(17, wolf, 1, false) && dead.Take(17, rabbit, 2, false), "a removed corpse or replaced model can be scored independently");
        dead.Prune((ped, model) => true, ped => false, 1700);
        dead.Prune((ped, model) => true, ped => false, 1700 + CopyHealth.CorpseAliveMs);
        check(dead.Take(17, rabbit, 2, false), "a stable resurrection permits a new kill on that actor");
        check(LethalImpact.Immediate(10, 0, 0, 19) && LethalImpact.Immediate(10, 0, 19, 19), "synchronous depletion, including mission inflictor");
        check(!LethalImpact.Immediate(0, 0, 19, 19) && !LethalImpact.Immediate(10, 5, 0, 19) && !LethalImpact.Immediate(10, 5, 19, 19)
            && !LethalImpact.Immediate(10, 0, 75, 19), "dying before the hit, unproven, and conflicting sources do not produce a guest verdict");

        var sent = new ImpactShots();
        sent.Sent(38, 100); sent.Sent(39, 115);
        string tagged = Score.AnimalKill(rabbit, 38, 7);
        bool Match(uint seq, ushort id, uint model) => id == 7 && model == rabbit && sent.Score(seq, 170);
        check(Score.ParseKills(tagged, false, Match).Single().model == rabbit, "a verified bubble shot can award a single guest animal point");
        check(Score.ParseKills(tagged, true, Match).Count == 0 && sent.Confirm(38, 180, out _), "duplicate score drops; independent kill marker can arrive afterwards");
        check(sent.Confirm(39, 150, out _) && Score.ParseKills(Score.AnimalKill(rabbit, 39, 7), true, Match).Count == 1,
              "visual receipt first leaves the scoreboard's credit intact");
        sent.Sent(40, 165);
        check(Score.ParseKills(Score.AnimalKill(wolf, 40, 7), true, Match).Count == 0
            && Score.ParseKills(Score.AnimalKill(rabbit, 40, 8), true, Match).Count == 0, "wrong model or entity does not consume the real credit");
        check(Score.ParseKills("kill animal 3\nshot broken", true, Match).Count == 0
            && Score.ParseKills("kill animal 3", false, Match).Count == 0, "invalid tags and unverified nonowner notices cannot downgrade to generic credit");
        check(Score.ParseKills("kill human 13\n" + Score.AnimalKill(rabbit, 40, 7), true, Match).Count == 2, "native kills and tagged animals share a legacy-compatible batch");
        sent.Sent(41, 180); sent.Clear();
        check(!sent.Score(41, 190), "resurrection or replacement invalidates the animal's local shot");

        sent.Sent(42, 150);
        string repeated = Score.AnimalKill(rabbit, 42, 7);
        var hunt = new Hunting();
        var contest = ContestRun.Join(2, 1, "1-3", hunt, "3", 100);
        contest.OnNotice(1, "start", "", 10100);
        foreach (var kill in new[] { repeated, repeated }.SelectMany(text => Score.ParseKills(text, true, Match)))
            hunt.Killed(kill.model, 11000);
        check(hunt.Report(11100) == "kill " + rabbit, "the guest's running hunt reports exactly one rabbit for a duplicated score");
    }
}
