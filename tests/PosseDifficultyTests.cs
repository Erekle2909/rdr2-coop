using System;
using System.Collections.Generic;
using System.Linq;
using RDR2Coop.Net;

static class PosseDifficultyTests
{
    public static void Run(Action<bool, string> check)
    {
        var origin = new Vec3(0, 0, 0);
        var remote = new PlayerState { Position = new Vec3(70, 0, 0) };
        check(PosseDifficultyRules.Participating(remote, origin) && !PosseDifficultyRules.Participating(null, origin), "near living partner with a fresh state");
        foreach (var flag in new[] {StateFlags.ScreenFaded, StateFlags.InCutscene, StateFlags.Dead, StateFlags.Downed})
        {
            remote.Flags = flag;
            check(!PosseDifficultyRules.Participating(remote, origin), "unavailable partner: " + flag);
        }
        remote.Flags = StateFlags.None; remote.Position.X = 91;
        check(!PosseDifficultyRules.Participating(remote, origin), "unlinked distant partner");
        check(PosseDifficultyRules.Parse("hard") == DifficultyLevel.Hard && PosseDifficultyRules.Parse(" OFF ") == DifficultyLevel.Off
              && PosseDifficultyRules.Parse(null) == DifficultyLevel.Balanced, "settings and default");
        check(PosseDifficultyRules.ScriptAllowsCombat(true, true, MissionRole.Enemy, false)
              && !PosseDifficultyRules.ScriptAllowsCombat(true, true, MissionRole.Enemy | MissionRole.KillerChecked, false)
              && !PosseDifficultyRules.ScriptAllowsCombat(true, true, MissionRole.Enemy, true)
              && !PosseDifficultyRules.ScriptAllowsCombat(true, false, MissionRole.None, false)
              && !PosseDifficultyRules.ScriptAllowsCombat(false, true, MissionRole.Ally | MissionRole.Enemy, false),
              "script roles preserve guarded, named, crucial and unmapped actors");
        check(PosseDifficultyRules.IsEnemyWave(new MissionSlot {Count = 3, Role = MissionRole.Enemy})
              && !PosseDifficultyRules.IsEnemyWave(new MissionSlot {Count = 1, Role = MissionRole.Enemy})
              && !PosseDifficultyRules.IsEnemyWave(new MissionSlot {Count = 3, Role = MissionRole.Enemy | MissionRole.KillerChecked})
              && !PosseDifficultyRules.IsEnemyWave(new MissionSlot {Count = 3, Role = MissionRole.Enemy, Names = new[] {"BOSS"}}), "only anonymous plain enemy waves can have a scripted health pool tuned");
        check(PosseDifficultyRules.SharedOpponent(true, MissionRole.None, 3)
              && !PosseDifficultyRules.SharedOpponent(false, MissionRole.None, 3), "an active law response is shared; an ordinary personal quarrel stays private");
        check(PosseDifficultyRules.MaxHealth(100, DifficultyLevel.Off, 4) == 100
              && PosseDifficultyRules.MaxHealth(100, DifficultyLevel.Balanced, 4) == 160
              && PosseDifficultyRules.MaxHealth(100, DifficultyLevel.Hard, 4) == 205, "off, balanced and hard scale");
        var tuning = new EnemyDifficulty(42, 100, 94);
        tuning.Plan(100, 100, 94, DifficultyLevel.Balanced, 2, false, out var max, out var hp, out var aim);
        check(max == 120 && hp == 120 && aim == 98, "a healthy duo enemy gets its first increase");
        tuning.Plan(max, 108, aim, DifficultyLevel.Balanced, 2, false, out max, out hp, out aim);
        check(max == 120 && hp == 108 && aim == 98, "damage persists on subsequent ticks");
        tuning.Plan(max, hp, aim, DifficultyLevel.Hard, 4, false, out max, out hp, out aim);
        check(max == 205 && hp == 108 && aim == 100, "adding players cannot heal a wounded actor");
        tuning.Plan(max, hp, aim, DifficultyLevel.Off, 1, false, out max, out hp, out aim);
        check(max == 100 && hp == 88 && aim == 94, "disconnect restores stats while preserving 12 points of damage");
        var wounded = new EnemyDifficulty(42, 100, 50);
        wounded.Plan(100, 65, 50, DifficultyLevel.Hard, 3, false, out max, out hp, out aim);
        wounded.Plan(max, hp, aim, DifficultyLevel.Off, 1, false, out max, out hp, out aim);
        check(max == 100 && hp == 65 && aim == 50, "pre-existing wounds do not grow when bonus health was never given");
        foreach (int captureHealth in new[] { 30, 85 })
        {
            var captive = new EnemyDifficulty(42, 75, 60);
            captive.Plan(75, 75, 60, DifficultyLevel.Balanced, 3, false, out max, out hp, out aim);
            captive.Plan(max, 85, aim, DifficultyLevel.Balanced, 3, false, out max, out hp, out aim);
            captive.PreserveCaptureHealth();
            captive.Plan(max, captureHealth, aim, DifficultyLevel.Off, 1, false, out max, out hp, out aim);
            check(max == 75 && hp == Math.Min(captureHealth, 75) && aim == 60, "native restraint health survives difficulty restore: " + captureHealth);
        }
        tuning.Plan(150, 90, 77, DifficultyLevel.Hard, 4, false, out max, out hp, out aim);
        check(max == 150 && hp == 90 && aim == 77, "story scripts that take over either stat keep their values");
        var fighters = new List<AggroPlayer>();
        for (byte i = 1; i <= 4; i++) fighters.Add(new AggroPlayer { Id = i, CanFight = true, Position = i == 2 ? new Vec3(35, 0, 0) : origin });
        var foes = Enumerable.Range(11, 8).Select(id => new AggroEnemy { Key = id, Shared = true, Target = 2, Position = new Vec3(35, 1, 0) }).ToList();
        var split = new AggroSplit();
        var moves = split.Plan(foes, fighters, 1, 1000).ToDictionary(x => x.Key, x => x.Value);
        var final = foes.Select(f => moves.TryGetValue(f.Key, out var next) ? next : f.Target).ToList();
        check(fighters.All(p => final.Count(x => x == p.Id) == 2), "eight enemies concentrated on one guest split evenly across a quad");
        var moved = moves.First();
        check(split.RecentAssignment(moved.Key, moved.Value, 2500) && !split.RecentAssignment(moved.Key, 2, 2500)
              && !split.RecentAssignment(moved.Key, moved.Value, 1000 + AggroSplit.HoldMs)
              && !split.RecentAssignment(999, moved.Value, 2500), "only the exact, recent target of a confirmed fight bridges a native combat handoff");
        foes.Reverse(); fighters.Reverse();
        var reversed = new AggroSplit().Plan(foes, fighters, 1, 1000);
        check(reversed.Count == moves.Count && reversed.All(m => moves[m.Key] == m.Value), "scan and roster order do not alter target choices");
    }
}
