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
    }
}
