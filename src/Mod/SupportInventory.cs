using RDR2.Native;
using RDR2Coop.Net;

namespace RDR2Coop.Mod
{
    static class SupportInventory
    {
        const int StoryInventory = 1, Rounds = 6;
        const uint AddReasonDefault = 0x2CD419DC, RemoveReasonGiven = 0xAD5377D4, RemoveReasonDefault = 0xF77DE93D;
        static uint Ammo => MISC.GET_HASH_KEY("AMMO_REVOLVER");
        static uint Tonic => MISC.GET_HASH_KEY("CONSUMABLE_TONIC");
        public static string Name(SupportItem item) => item == SupportItem.Ammo ? "6 revolver rounds" : "1 tonic";
        static int TonicCount() => INVENTORY._INVENTORY_GET_INVENTORY_ITEM_COUNT_WITH_ITEMID(StoryInventory, Tonic, false);
        public static int Count(SupportItem item) => item == SupportItem.Ammo ? WEAPON.GET_PED_AMMO_BY_TYPE(PLAYER.PLAYER_PED_ID(), Ammo)
            : item == SupportItem.Tonic ? TonicCount() : 0;
        public static bool Take(SupportItem item) => Change(item, false);
        public static bool Give(SupportItem item) => Change(item, true);

        static bool Change(SupportItem item, bool add)
        {
            if (item == SupportItem.Ammo) return ChangeAmmo(add ? Rounds : -Rounds);
            if (item != SupportItem.Tonic) return false;
            int before = TonicCount();
            if (!add && before < 1) return false;
            if (add) AddTonic();
            else INVENTORY._INVENTORY_REMOVE_INVENTORY_ITEM_WITH_ITEMID(StoryInventory, Tonic, 1, RemoveReasonDefault);
            int after = TonicCount();
            CoopScript.Log($"Support inventory tonic {(add ? 1 : -1):+#;-#} held {before} -> {after}");
            return after == before + (add ? 1 : -1);
        }

        static unsafe bool ChangeAmmo(int delta)
        {
            int ped = PLAYER.PLAYER_PED_ID();
            uint ammo = Ammo;
            int before = WEAPON.GET_PED_AMMO_BY_TYPE(ped, ammo);
            if (delta < 0 && before < -delta) return false;
            if (delta > 0)
            {
                int max = 0;
                if (!WEAPON.GET_MAX_AMMO(ped, &max, MISC.GET_HASH_KEY("WEAPON_REVOLVER_CATTLEMAN")) || max - before < delta)
                {
                    CoopScript.Log($"Support inventory ammo +{delta} refused, held {before}, maximum {max}");
                    return false;
                }
            }
            AdjustAmmo(ped, ammo, delta);
            int after = WEAPON.GET_PED_AMMO_BY_TYPE(ped, ammo);
            CoopScript.Log($"Support inventory ammo {delta:+#;-#} held {before} -> {after}");
            if (after == before + delta) return true;
            // A capped stack or an incomplete debit must be restored before the wire transfer is declined.
            int changed = after - before;
            if ((delta > 0 && changed > 0 && changed < delta) || (delta < 0 && changed < 0 && changed > delta))
            {
                AdjustAmmo(ped, ammo, -changed);
                CoopScript.Log($"Support inventory ammo partial rollback held {WEAPON.GET_PED_AMMO_BY_TYPE(ped, ammo)}, expected {before}");
            }
            return false;
        }

        static void AdjustAmmo(int ped, uint ammo, int delta)
        {
            // Positive-quantity removal requires USED, GIVEN, DROPPED or DEBUG in Story Mode.
            if (delta < 0) WEAPON._REMOVE_AMMO_FROM_PED_BY_TYPE(ped, ammo, -delta, RemoveReasonGiven);
            else WEAPON._ADD_AMMO_TO_PED_BY_TYPE(ped, ammo, delta, AddReasonDefault);
        }

        static unsafe void AddTonic()
        {
            uint slot = MISC.GET_HASH_KEY("SLOTID_SATCHEL");
            if (!INVENTORY._INVENTORY_FITS_SLOT_ID(Tonic, slot)) return;
            // SP's CHARACTER inventory contains the satchel slot. Native GUIDs are four 8-byte script slots.
            ulong* blank = stackalloc ulong[4], character = stackalloc ulong[4], stack = stackalloc ulong[4];
            for (int i = 0; i < 4; i++) { blank[i] = 0; character[i] = 0; stack[i] = 0; }
            if (!INVENTORY.INVENTORY_GET_GUID_FROM_ITEMID(StoryInventory, blank, MISC.GET_HASH_KEY("CHARACTER"), MISC.GET_HASH_KEY("SLOTID_NONE"), character)
                || !INVENTORY._INVENTORY_IS_GUID_VALID(character)) return;
            INVENTORY.INVENTORY_GET_GUID_FROM_ITEMID(StoryInventory, character, Tonic, slot, stack); // empty first stack is valid for add
            INVENTORY._INVENTORY_ADD_ITEM_WITH_GUID(StoryInventory, stack, character, Tonic, slot, 1, AddReasonDefault);
        }
    }
}
