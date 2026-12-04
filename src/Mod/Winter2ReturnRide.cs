using System;
using RDR2.Math;
using RDR2.Native;
using RDR2Coop.Net;

namespace RDR2Coop.Mod
{
    static class Winter2ReturnRide
    {
        static readonly uint Script = Hunting.Hash("winter2");
        static readonly ulong[] Slots = new ulong[Winter2Pursuit.Words];

        public static PursuitHit Hit(int ped, bool activeMember)
        {
            if (!MissionProbe.GlobalsOk || !ScriptMemory.Ready || !Peds.Exists(ped) || !ENTITY.IS_ENTITY_A_PED(ped))
                return PursuitHit.Unrelated;
            uint model = ENTITY.GET_ENTITY_MODEL(ped);
            if (model != Winter2Pursuit.WolfModel || ScriptMemory.Read(Script, Winter2Pursuit.ArraySlot, Slots) <= 0)
                return PursuitHit.Unrelated;
            return Winter2Pursuit.Hit(Slots, ped, model, MAP.GET_BLIP_FROM_ENTITY(ped), ENTITY.IS_ENTITY_VISIBLE(ped), activeMember);
        }

        // 1491.50 winter2: context starts at 991. Fields 597..599 are the checkpoint and its two steps.
        // These reads run only when the development bridge is asked for the Story mission.
        public static void Describe(Json j, OwnedWorld owner)
        {
            if (!MissionProbe.GlobalsOk || !ScriptMemory.Ready) return;
            var steps = new ulong[3];
            int thread = ScriptMemory.Read(Script, 991 + 597, steps);
            if (thread <= 0 || (int)steps[0] != 5) return;
            var counters = new ulong[941 - 809 + 1];
            if (ScriptMemory.Read(Script, 809, counters) != thread
                || ScriptMemory.Read(Script, Winter2Pursuit.ArraySlot, Slots) != thread || (uint)Slots[0] != 6) return;
            j.Key("winter2Pursuit").Obj().Key("thread").Num(thread).Key("checkpoint").Num((int)steps[0])
                .Key("rideStep").Num((int)steps[1]).Key("packStep").Num((int)steps[2])
                .Key("playerKills").Num((int)counters[0]).Key("fourthRequired").Bool(((uint)counters[941 - 809] & 1048576) != 0);
            int arthur = PLAYER.PLAYER_PED_ID();
            if ((int)steps[1] <= 1) DescribeRoute(j, thread, arthur);
            j.Key("wolves").Arr();
            for (int i = 0; i < 4; i++)
            {
                int at = 1 + 21 * i;
                int ped = MissionMap.Handle(Slots[at]);
                if (!Peds.Exists(ped) || !ENTITY.IS_ENTITY_A_PED(ped) || ENTITY.GET_ENTITY_MODEL(ped) != Winter2Pursuit.WolfModel) continue;
                uint flags = (uint)Slots[at + 11];
                bool dead = ENTITY.IS_ENTITY_DEAD(ped);
                bool resolved = dead || PED.IS_PED_INJURED(ped) || PED.IS_PED_DEAD_OR_DYING(ped, true) || PED.IS_PED_FATALLY_INJURED(ped)
                    || (flags & 0x80000003u) != 0;
                int blip = MAP.GET_BLIP_FROM_ENTITY(ped);
                j.Obj().Key("index").Num(i).Key("actor").Num(ped).Key("worldId").Num(owner.IdOf(ped))
                    .Key("model").Num(Winter2Pursuit.WolfModel).Key("health").Num(ENTITY.GET_ENTITY_HEALTH(ped))
                    .Key("shootable").Bool(!resolved && Winter2Pursuit.Hit(Slots, ped, Winter2Pursuit.WolfModel,
                        blip, ENTITY.IS_ENTITY_VISIBLE(ped), true) == PursuitHit.PartyCredit)
                    .Key("dead").Bool(dead).Key("resolved").Bool(resolved).Key("credited").Bool((flags & 67108864) != 0)
                    .Key("trampled").Bool((flags & 134217728) != 0)
                    .Key("killedByArthur").Bool(dead && arthur != 0 && PED.GET_PED_SOURCE_OF_DEATH(ped) == arthur).End();
            }
            j.End().End();
        }

        // winter2 func_767 restores the two mounts. func_1235 sends Javier down the recorded
        // return route; func_770 reveals the pursuit wolves as his waypoint index advances.
        static unsafe void DescribeRoute(Json j, int thread, int arthur)
        {
            const string route = "wnt2_ride_return";
            var actor = new ulong[1];
            var mounts = new ulong[2];
            if (!Peds.Exists(arthur) || !PED.IS_PED_ON_MOUNT(arthur) || !TASK.GET_IS_WAYPOINT_RECORDING_LOADED(route)
                || ScriptMemory.Read(Script, 65, actor) != thread || ScriptMemory.Read(Script, 637, mounts) != thread) return;
            int javier = MissionMap.Handle(actor[0]), horse = MissionMap.Handle(mounts[0]), companionHorse = MissionMap.Handle(mounts[1]);
            if (horse == 0 || companionHorse == 0 || horse == companionHorse || PED.GET_MOUNT(arthur) != horse
                || !Peds.Exists(javier) || !ENTITY.IS_ENTITY_A_PED(javier) || PED.IS_PED_INJURED(javier)
                || !PED.IS_PED_ON_MOUNT(javier) || PED.GET_MOUNT(javier) != companionHorse
                || !TASK.IS_WAYPOINT_PLAYBACK_GOING_ON_FOR_PED(javier, route)) return;

            var position = ENTITY.GET_ENTITY_COORDS(arthur, false, false);
            int count, closest;
            int leader = TASK.GET_PED_WAYPOINT_PROGRESS(javier);
            if (!TASK.WAYPOINT_RECORDING_GET_NUM_POINTS(route, &count) || leader < 0 || leader >= count
                || !TASK.WAYPOINT_RECORDING_GET_CLOSEST_WAYPOINT(route, position, &closest) || closest < 0 || closest >= count) return;
            // Keep the rider close to the recorded mountain path and within a few points of Javier.
            int next = Math.Min(Math.Min(closest + 6, leader + 4), count - 1);
            Vector3 nearest, target;
            if (next <= closest || !TASK.WAYPOINT_RECORDING_GET_COORD(route, closest, &nearest)
                || !TASK.WAYPOINT_RECORDING_GET_COORD(route, next, &target)
                || !(position.DistanceTo(nearest) <= 20f) || !(position.DistanceTo(target) <= 35f)) return;
            j.Key("rideRoute").Obj().Key("name").Str(route).Key("mount").Num(horse).Key("javier").Num(javier)
                .Key("closest").Num(closest).Key("leader").Num(leader).Key("next").Num(next)
                .Key("target").Vec(new Vec3(target.X, target.Y, target.Z)).End();
        }
    }
}
