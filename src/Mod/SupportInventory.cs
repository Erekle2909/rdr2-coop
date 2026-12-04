using RDR2.Native;
using RDR2Coop.Net;

namespace RDR2Coop.Mod
{
    static class SupportInventory
    {
        const int StoryInventory = 1, Rounds = 6;
        static uint Ammo => MISC.GET_HASH_KEY("AMMO_REVOLVER");
        static uint Tonic => MISC.GET_HASH_KEY("CONSUMABLE_TONIC");
        public static string Name(SupportItem item) => item == SupportItem.Ammo ? "6 revolver rounds" : "1 tonic";
        public static int Count(SupportItem item) => item == SupportItem.Ammo ? WEAPON.GET_PED_AMMO_BY_TYPE(PLAYER.PLAYER_PED_ID(), Ammo)
            : INVENTORY._INVENTORY_GET_INVENTORY_ITEM_COUNT_WITH_ITEMID(StoryInventory, Tonic, false);
        public static bool Take(SupportItem item)
        {
            int before = Count(item);
            if (item == SupportItem.Tonic) return before >= 1 && INVENTORY._INVENTORY_REMOVE_INVENTORY_ITEM_WITH_ITEMID(StoryInventory, Tonic, 1, MISC.GET_HASH_KEY("REMOVE_REASON_DEFAULT"));
            if (item != SupportItem.Ammo || before < Rounds) return false;
            int ped = PLAYER.PLAYER_PED_ID();
            WEAPON.SET_PED_AMMO_BY_TYPE(ped, Ammo, before - Rounds);
            return WEAPON.GET_PED_AMMO_BY_TYPE(ped, Ammo) == before - Rounds;
        }
        public static unsafe bool Give(SupportItem item)
        {
            if (item == SupportItem.Ammo)
            {
                int ped = PLAYER.PLAYER_PED_ID(), before = Count(item), max = 0;
                if (!WEAPON.GET_MAX_AMMO(ped, &max, MISC.GET_HASH_KEY("WEAPON_REVOLVER_CATTLEMAN")) || max - before < Rounds) return false;
                WEAPON.SET_PED_AMMO_BY_TYPE(ped, Ammo, before + Rounds);
                int after = WEAPON.GET_PED_AMMO_BY_TYPE(ped, Ammo);
                if (after == before + Rounds) return true;
                if (after > before && after < before + Rounds) WEAPON.SET_PED_AMMO_BY_TYPE(ped, Ammo, before);
                return false;
            }
            if (item != SupportItem.Tonic) return false;
            uint slot = MISC.GET_HASH_KEY("SLOTID_SATCHEL");
            if (!INVENTORY._INVENTORY_FITS_SLOT_ID(Tonic, slot)) return false;
            // SP's CHARACTER inventory contains the satchel slot. Native GUIDs are four 8-byte script slots.
            ulong* blank = stackalloc ulong[4], character = stackalloc ulong[4], stack = stackalloc ulong[4];
            for (int i = 0; i < 4; i++) { blank[i] = 0; character[i] = 0; stack[i] = 0; }
            if (!INVENTORY.INVENTORY_GET_GUID_FROM_ITEMID(StoryInventory, blank, MISC.GET_HASH_KEY("CHARACTER"), MISC.GET_HASH_KEY("SLOTID_NONE"), character)
                || !INVENTORY._INVENTORY_IS_GUID_VALID(character)) return false;
            INVENTORY.INVENTORY_GET_GUID_FROM_ITEMID(StoryInventory, character, Tonic, slot, stack); // empty first stack is valid for add
            return INVENTORY._INVENTORY_ADD_ITEM_WITH_GUID(StoryInventory, stack, character, Tonic, slot, 1, MISC.GET_HASH_KEY("ADD_REASON_DEFAULT"));
        }
    }
}
