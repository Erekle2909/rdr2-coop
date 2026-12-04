using System;
using System.Collections.Generic;
using System.Globalization;
using System.Linq;
using RDR2;
using RDR2.Math;
using RDR2.Native;
using RDR2Coop.Net;

namespace RDR2Coop.Mod
{
    // Called only by TestBridge.Tick. Entity ids in these replies are local game handles.
    static class DevActions
    {
        const int Radius = 80, MaxNearby = 32;
        static readonly CultureInfo Invariant = CultureInfo.InvariantCulture;
        static uint _testOutlaws;
        static readonly Dictionary<int, uint> _spawnedOutlaws = new Dictionary<int, uint>();

        public static void Close()
        {
            if (_testOutlaws == 0) return;
            foreach (var ped in _spawnedOutlaws)
                if (Peds.Exists(ped.Key) && ENTITY.IS_ENTITY_A_PED(ped.Key) && ENTITY.GET_ENTITY_MODEL(ped.Key) == ped.Value
                    && PED.GET_PED_RELATIONSHIP_GROUP_HASH(ped.Key) == _testOutlaws)
                    Peds.Delete(ped.Key);
            _spawnedOutlaws.Clear();
            PED.REMOVE_RELATIONSHIP_GROUP(_testOutlaws);
            _testOutlaws = 0;
        }

        public static DevHttpReply Handle(DevHttpRequest request, Func<int, ushort> ownedId = null)
        {
            var args = DevActionArgs.Parse(request.Path, request.Arguments);
            var me = Game.Player.Character;
            if (me == null || !me.Exists()) return DevHttpReply.Error(409, "The local player is not loaded");
            switch (request.Path)
            {
                case "/nearby": return Nearby(me, ownedId);
                case "/act/move": return Move(me, args);
                case "/act/combat": return Combat(me, args);
                case "/world/spawn": return Spawn(me, args);
                case "/world/env": return Environment(args);
                default: return DevHttpReply.Error(404, "Unknown dev action path");
            }
        }

        static DevHttpReply Ok(string json = "{\"ok\":true}") => new DevHttpReply(200, json);

        static string Point(Vector3 p) => string.Format(Invariant, "[{0:0.###},{1:0.###},{2:0.###}]", p.X, p.Y, p.Z);

        static DevHttpReply Nearby(Ped me, Func<int, ushort> ownedId)
        {
            var origin = me.Position;
            var centres = new[] { origin };
            // The pool fallback in EntityScan may return entities outside the volume.
            var entities = EntityScan.Peds(centres, Radius).Concat(EntityScan.Vehicles(centres, Radius))
                .Distinct().Where(h => h != me.Handle && Peds.Exists(h))
                .Select(h => new { Id = h, Pos = Peds.Position(h) })
                .Select(e => new { e.Id, e.Pos, Distance = origin.DistanceTo(e.Pos) })
                .Where(e => e.Distance <= Radius).OrderBy(e => e.Distance).ThenBy(e => e.Id).Take(MaxNearby)
                .Select(e =>
                {
                    bool ped = ENTITY.IS_ENTITY_A_PED(e.Id);
                    bool hostile = ped && PED.IS_PED_IN_COMBAT(e.Id, me.Handle);
                    ushort netId = ownedId?.Invoke(e.Id) ?? 0;
                    int combatTarget = ped ? PED.GET_CURRENT_TARGET_FOR_PED(e.Id) : 0;
                    int tetherHolder = ped ? PhysicsTether.HolderOf(e.Id) : 0;
                    return string.Format(Invariant,
                        "{{\"id\":{0},\"kind\":\"{1}\",\"model\":{2},\"health\":{3},\"hostile\":{4},\"distance\":{5:0.##},\"pos\":{6},\"netId\":{7},\"combatTarget\":{8},\"maxHealth\":{9},\"accuracy\":{10},\"hogtied\":{11},\"lassoed\":{12},\"dead\":{13},\"lassoer\":{14},\"tetherHolder\":{15}}}",
                        e.Id, ped ? "ped" : "vehicle", ENTITY.GET_ENTITY_MODEL(e.Id), ENTITY.GET_ENTITY_HEALTH(e.Id),
                        hostile ? "true" : "false", e.Distance, Point(e.Pos), netId == 0 ? "null" : netId.ToString(Invariant),
                        combatTarget <= 0 ? "null" : combatTarget.ToString(Invariant),
                        ped ? PED.GET_PED_MAX_HEALTH(e.Id).ToString(Invariant) : "null",
                        ped ? PED.GET_PED_ACCURACY(e.Id).ToString(Invariant) : "null",
                        ped && PED.IS_PED_HOGTIED(e.Id) ? "true" : "false",
                        ped && PED.IS_PED_LASSOED(e.Id) ? "true" : "false",
                        ENTITY.IS_ENTITY_DEAD(e.Id) ? "true" : "false",
                        ped && PED.IS_PED_LASSOED(e.Id) ? PED._GET_LASSOER_OF_PED(e.Id).ToString(Invariant) : "null",
                        tetherHolder == 0 ? "null" : tetherHolder.ToString(Invariant));
                });
            return Ok("{\"radius\":80,\"cashCents\":" + Money.Cents.ToString(Invariant) + ",\"entities\":[" + string.Join(",", entities) + "]}");
        }

        static DevHttpReply Move(Ped me, DevActionArgs args)
        {
            switch (args.Action)
            {
                case "stop": TASK.CLEAR_PED_TASKS(me.Handle, false, false); break;
                case "walk":
                    TASK.TASK_GO_STRAIGHT_TO_COORD(me.Handle, CoopScript.ToGame(args.Position), 1f, 30000, me.Heading, 0.3f, 0);
                    break;
                case "teleport": CoopScript.TravelTo(CoopScript.ToGame(args.Position), "test location"); break;
            }
            return Ok();
        }

        static DevHttpReply Combat(Ped me, DevActionArgs args)
        {
            int target = args.Target;
            if (!Peds.Exists(target) || !ENTITY.IS_ENTITY_A_PED(target) || ENTITY.IS_ENTITY_DEAD(target)
                || target == me.Handle || Peds.Position(target).DistanceTo(me.Position) > Radius)
                return DevHttpReply.Error(409, "target must be another living ped within 80 metres");
            if (args.Action == "aim") TASK.TASK_AIM_GUN_AT_ENTITY(me.Handle, target, args.DurationMs, true, 1);
            else TASK.TASK_SHOOT_AT_ENTITY(me.Handle, target, args.DurationMs, MISC.GET_HASH_KEY("FIRING_PATTERN_SINGLE_SHOT"), false);
            return Ok();
        }

        static unsafe DevHttpReply Spawn(Ped me, DevActionArgs args)
        {
            uint model = MISC.GET_HASH_KEY(args.Model);
            bool vehicle = args.Action == "vehicle";
            if (!Peds.CanLoad(model) || (vehicle ? !STREAMING.IS_MODEL_A_VEHICLE(model) : !STREAMING.IS_MODEL_A_PED(model)))
                return DevHttpReply.Error(400, "The model does not match the requested kind");
            if (!Peds.Load(model))
            {
                STREAMING.SET_MODEL_AS_NO_LONGER_NEEDED(model);
                return DevHttpReply.Error(503, "Model streaming timed out");
            }
            var at = me.Position + me.ForwardVector * args.Distance;
            float ground = 0;
            if (MISC.GET_GROUND_Z_FOR_3D_COORD(at.X, at.Y, at.Z + 2f, &ground, false)) at.Z = ground + 0.5f;
            int handle = vehicle ? VEHICLE.CREATE_VEHICLE(model, at, me.Heading, false, false, false, false)
                                 : Peds.TrySpawn(model, at, me.Heading);
            if (vehicle || handle == 0) STREAMING.SET_MODEL_AS_NO_LONGER_NEEDED(model);
            if (!Peds.Exists(handle)) return DevHttpReply.Error(409, "The game could not create the entity");
            try
            {
                if (!vehicle)
                {
                    PED.SET_BLOCKING_OF_NON_TEMPORARY_EVENTS(handle, false);
                    if (args.Action == "hostile")
                    {
                        PED._SET_PED_CAN_BE_LASSOED(handle, true);
                        if (_testOutlaws == 0)
                        {
                            uint group = 0;
                            PED.ADD_RELATIONSHIP_GROUP("COOP_DEV_OUTLAWS", &group);
                            _testOutlaws = group;
                            if (group != 0) PED.SET_RELATIONSHIP_BETWEEN_GROUPS(5, group, MISC.GET_HASH_KEY("PLAYER"));
                        }
                        if (_testOutlaws != 0)
                        {
                            PED.SET_PED_RELATIONSHIP_GROUP_HASH(handle, _testOutlaws);
                            _spawnedOutlaws[handle] = model;
                        }
                        if (args.Armed)
                        {
                            uint gun = MISC.GET_HASH_KEY("WEAPON_REVOLVER_CATTLEMAN");
                            WEAPON.GIVE_WEAPON_TO_PED(handle, gun, 12, true, false, 0, false, 0.5f, 1f, 0, true, 0f, false);
                        }
                        TASK.TASK_COMBAT_PED(handle, me.Handle, 0, 16);
                    }
                    else PED.SET_PED_KEEP_TASK(handle, false);
                }
                return Ok(string.Format(Invariant, "{{\"ok\":true,\"id\":{0},\"pos\":{1},\"spawnMaxHealth\":{2},\"spawnAccuracy\":{3}}}",
                    handle, Point(Peds.Position(handle)), vehicle ? "null" : PED.GET_PED_MAX_HEALTH(handle).ToString(Invariant),
                    vehicle ? "null" : PED.GET_PED_ACCURACY(handle).ToString(Invariant)));
            }
            finally
            {
                // Hand a normal world ped/vehicle back to the engine so it can despawn after the test.
                if (!vehicle) Peds.Ours.Remove(handle);
                ENTITY.SET_ENTITY_AS_NO_LONGER_NEEDED(&handle);
            }
        }

        static DevHttpReply Environment(DevActionArgs args)
        {
            WeatherType weather = default;
            if (args.Weather != null && (!Enum.TryParse(args.Weather, true, out weather) || !Enum.IsDefined(typeof(WeatherType), weather)))
                return DevHttpReply.Error(400, "Unknown weather name");
            if (args.Hour >= 0) CLOCK.SET_CLOCK_TIME(args.Hour, args.Minute, 0);
            if (args.Weather != null) MISC.SET_CURR_WEATHER_STATE((uint)weather, (uint)weather, 1f, true);
            return Ok();
        }
    }
}
