// Shops for guests (3 Dec reports: "guests can't buy from merchants"). A shop is the guest's own game script
// (shop_general, shop_gunsmith, ...): it sells only through its own clerk, and only once the player focuses that
// very ped (GET_PLAYER_INTERACTION_TARGET_ENTITY in the 1491.50 shop scripts). A guest's clerk was hidden like any
// other script-made person and the host's clerk shown as a copy, which no shop script of the guest's knows: the
// guest could focus the copy, but nothing to buy. Now the guest keeps its own clerk at the counter and the host's
// copy of the clerk isn't spawned on top of it. Each player buys with their own money from their own shop.
// Pure: the game side tells which script owns a person and where things stand.
using System.Collections.Generic;

namespace RDR2Coop.Net
{
    public struct ClerkCandidate
    {
        public int Handle;
        public uint Model;
        public Vec3 Position;
    }

    public static class ShopClerks
    {
        /// <summary>The 1491.50 scripts that own shop clerks (and the stable hands, the barber, the doctor...).</summary>
        public static readonly string[] Scripts =
        {
            "shop_bait", "shop_barber", "shop_butcher", "shop_doctor", "shop_dynamic", "shop_fence", "shop_general",
            "shop_gunsmith", "shop_horse_shop", "shop_horse_shop_sp", "shop_hotel", "shop_market", "shop_newspaper_boy",
            "shop_pearson", "shop_photo_studio", "shop_post_office", "shop_tailor", "shop_train_station", "shop_trapper",
            "scarletthorseshop",
        };

        /// <summary>A copy this close to our own clerk, same model, is that clerk (both games put it on the same spot
        /// behind the counter; a few steps for walking round it).</summary>
        public const float SameModelReach = 4f;

        /// <summary>A town's persistent character counts as our clerk only this close to us, while a shop script runs:
        /// the clerk behind the counter of the shop we stand in, not the town's bartenders, sheriff and townsfolk.</summary>
        public const float PersistentReach = 12f;

        /// <summary>Another model this close is still the clerk (a shop whose clerk differs between the two games'
        /// story points): nobody else stands on the clerk's very spot.</summary>
        public const float AnyModelReach = 1.2f;

        /// <summary>The clerk of ours that stands for the owner's NPC (model, position), or 0 for none: same model
        /// within SameModelReach first, else anyone within AnyModelReach. Each clerk stands for one copy at most
        /// (`taken`).</summary>
        public static int StandFor(IReadOnlyList<ClerkCandidate> clerks, uint model, Vec3 at, ICollection<int> taken = null)
        {
            int best = 0;
            float bestD = SameModelReach;
            foreach (var c in clerks)
            {
                if (c.Handle == 0 || c.Model != model || (taken != null && taken.Contains(c.Handle))) continue;
                float d = Vec3.Distance(c.Position, at);
                if (d <= bestD) { best = c.Handle; bestD = d; }
            }
            if (best != 0) return best;
            bestD = AnyModelReach;
            foreach (var c in clerks)
            {
                if (c.Handle == 0 || (taken != null && taken.Contains(c.Handle))) continue;
                float d = Vec3.Distance(c.Position, at);
                if (d <= bestD) { best = c.Handle; bestD = d; }
            }
            return best;
        }
    }
}
