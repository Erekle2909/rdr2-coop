namespace RDR2Coop.Net
{
    public enum PursuitHit { Unrelated, Protected, PartyCredit }

    // 1491.50 winter2.c: the return ride uses the first four records of Local_508[6 /*21*/].
    // func_1283 reveals each wolf with its enemy blip in stage 3, pursues in 20 and attacks John in 21.
    // func_1282 tests completion bits in field 11. func_1736 compares the killer with Arthur for iLocal_809.
    public static class Winter2Pursuit
    {
        public const int ArraySlot = 508, Words = 1 + 4 * 21;
        public static readonly uint WolfModel = Hunting.Hash("A_C_WOLF");

        public static PursuitHit Hit(ulong[] slots, int ped, uint model, int attachedBlip, bool visible, bool partyMember)
        {
            if (ped <= 0 || model != WolfModel || slots == null || slots.Length != Words || (uint)slots[0] != 6)
                return PursuitHit.Unrelated;
            for (int at = 1; at < Words; at += 21)
            {
                if (MissionMap.Handle(slots[at]) != ped) continue;
                int stage = (int)slots[at + 2];
                bool inChase = (stage == 3 && (int)slots[at + 8] == 1) || stage == 20 || stage == 21;
                bool resolved = ((uint)slots[at + 11] & 0x80000003u) != 0;
                return partyMember && inChase && !resolved && visible && attachedBlip > 0 && MissionMap.Handle(slots[at + 1]) == attachedBlip
                    ? PursuitHit.PartyCredit : PursuitHit.Protected;
            }
            return PursuitHit.Unrelated;
        }
    }
}
