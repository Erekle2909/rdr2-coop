using System;
using System.Collections.Generic;
using RDR2Coop.Net;

static class DevActionTests
{
    public static void Run(Action<bool, string> check)
    {
        DevActionArgs Parse(string path, params string[] pairs)
        {
            var args = new Dictionary<string, string>();
            for (int i = 0; i < pairs.Length; i += 2) args.Add(pairs[i], pairs[i + 1]);
            return DevActionArgs.Parse(path, args);
        }
        bool Rejects(string path, params string[] pairs)
        {
            try { Parse(path, pairs); return false; }
            catch (ArgumentException) { return true; }
        }

        const string move = "/act/move", combat = "/act/combat", spawn = "/world/spawn", env = "/world/env";
        check(Parse("/nearby") != null && Rejects("/nearby", "native", "0x1"), "nearby has no action arguments");
        var walk = Parse(move, "action", "walk", "x", "12.5", "y", "-425", "z", "68");
        check(walk.Position.X == 12.5f && walk.Position.Y == -425f && walk.Position.Z == 68f, "finite coordinates pass");
        check(Rejects(move, "action", "walk", "x", "1", "z", "0")
              && Rejects(move, "action", "teleport", "x", "NaN", "y", "1", "z", "2")
              && Rejects(move, "action", "teleport", "x", "1", "y", "Infinity", "z", "2")
              && Rejects(move, "action", "teleport", "x", "1", "y", "0", "z", "9000"), "invalid positions cannot move the player");
        check(Parse(move, "action", "stop").Action == "stop" && Rejects(move, "action", "stop", "x", "1"), "stop cannot carry a destination");
        var shot = Parse(combat, "action", "shoot", "target", "23");
        const string support = "/act/support";
        check(Parse(support).Action == "interact" && Parse(support, "action", "ammo", "target", "2").Target == 2
            && Parse(support, "action", "tonic", "target", "3").Action == "tonic", "support accepts the shared F7 action and specific inventory offers");
        check(Rejects(support, "action", "reviveNow") && Rejects(support, "action", "interact", "target", "2")
            && Rejects(support, "action", "ammo", "target", "255") && Rejects(support, "action", "tonic")
            && Rejects(support, "action", "ammo", "target", "2", "quantity", "99"), "developer support cannot override the partner, timer or quantity");
        check(shot.Target == 23 && shot.DurationMs == 1000 && Parse(combat, "action", "aim", "target", "1", "durationMs", "100").DurationMs == 100,
              "combat targets and durations");
        check(Rejects(combat, "action", "shoot", "target", "0") && Rejects(combat, "action", "shoot", "target", "5", "durationMs", "5001")
              && Rejects(combat, "action", "native", "target", "1"), "unknown commands or invalid ids and duration rejected");
        check(Parse(spawn, "kind", "ped", "model", "CS_Uncle").Distance == 8f && Parse(spawn, "kind", "vehicle", "model", "WAGON02X", "distance", "10").Distance == 10,
              "model names and spawn range");
        check(Rejects(spawn, "kind", "ped", "model", "../model") && Rejects(spawn, "kind", "native", "model", "CS_Uncle") &&
              Rejects(spawn, "kind", "hostile", "model", "CS_Uncle", "distance", "-6"), "bad spawn inputs rejected");
        check(Parse(spawn, "kind", "hostile", "model", "g_m_m_uniduster_01", "armed", "true").Armed &&
              Rejects(spawn, "kind", "ped", "model", "cs_uncle", "armed", "true"), "only test hostiles accept an armed loadout");
        var world = Parse(env, "hour", "23", "minute", "59", "weather", "Sunny");
        check(world.Hour == 23 && world.Minute == 59 && world.Weather == "Sunny" && Parse(env, "weather", "Snow").Hour == -1,
              "clock and weather can be set separately or together");
        check(Rejects(env) && Rejects(env, "hour", "24") && Rejects(env, "minute", "12") && Rejects(env, "weather", "7") &&
              Rejects(env, "hour", "12", "minute", "60") && Rejects(env, "hour", "12", "foo", "1"), "invalid world changes rejected before application");
    }
}
