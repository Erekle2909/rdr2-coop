using RDR2Coop.Net;

static partial class NetTests
{
    static void Winter2PursuitTests()
    {
        var slots = new ulong[1 + 4 * 21];
        slots[0] = 6;
        uint wolf = Hunting.Hash("A_C_WOLF");
        for (int i = 0; i < 4; i++)
        {
            int start = 1 + i * 21;
            int ped = 80 + i, blip = 100 + i;
            slots[start] = (uint)ped | (1UL << 48);
            slots[start + 1] = (ulong)blip;
            slots[start + 8] = 1;
            foreach (int phase in new[] { 3, 20, 21 })
            {
                slots[start + 2] = (ulong)phase;
                Check(Winter2Pursuit.Hit(slots, ped, wolf, blip, true, true) == PursuitHit.PartyCredit,
                      "each revealed chase wolf can count while following the route or attacking John");
            }
            Check(Winter2Pursuit.Hit(slots, ped, wolf, blip, true, false) == PursuitHit.Protected, "requires a present playable party member");
            Check(Winter2Pursuit.Hit(slots, ped, wolf, blip, false, true) == PursuitHit.Protected, "invisible pre-spawn");
            Check(Winter2Pursuit.Hit(slots, ped, wolf, blip + 10, true, true) == PursuitHit.Protected, "wrong actor blip");
            slots[start + 2] = 3;
            slots[start + 8] = 0;
            Check(Winter2Pursuit.Hit(slots, ped, wolf, blip, true, true) == PursuitHit.Protected, "first reveal has not initialized");
            slots[start + 8] = 1;
            foreach (ulong resolved in new[] { 1UL, 2UL, 0x80000000UL })
            {
                slots[start + 11] = resolved;
                Check(Winter2Pursuit.Hit(slots, ped, wolf, blip, true, true) == PursuitHit.Protected, "native already resolved");
            }
            slots[start + 11] = 0;
            foreach (int phase in new[] { 0, 25, 26 })
            {
                slots[start + 2] = (ulong)phase;
                Check(Winter2Pursuit.Hit(slots, ped, wolf, blip, true, true) == PursuitHit.Protected, "preparation or escape is authored");
            }
        }
        Check(Winter2Pursuit.Hit(slots, 314, wolf, 100, true, true) == PursuitHit.Unrelated, "same model outside the chase including the first pack");
        Check(Winter2Pursuit.Hit(slots, 80, Hunting.Hash("CS_JOHNMARSTON"), 100, true, true) == PursuitHit.Unrelated, "wrong model in a reused slot");
        Check(Winter2Pursuit.Hit(new ulong[6], 80, wolf, 100, true, true) == PursuitHit.Unrelated, "incomplete native array");
        slots[0] = 4;
        Check(Winter2Pursuit.Hit(slots, 80, wolf, 100, true, true) == PursuitHit.Unrelated, "unexpected mission layout");
    }
}
