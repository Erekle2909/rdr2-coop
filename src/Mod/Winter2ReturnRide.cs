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
                .Key("playerKills").Num((int)counters[0]).Key("fourthRequired").Bool(((uint)counters[941 - 809] & 1048576) != 0)
                .Key("wolves").Arr();
            int arthur = PLAYER.PLAYER_PED_ID();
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
    }
}
