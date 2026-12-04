// Copies of the owner's NPCs (MirrorWorld): the health their damage trap holds, and when a copy that keeps dying
// on its own here is spawned afresh. The owner's game decides when its NPC dies; a copy only shows it.
// The likely cause: an NPC under 1% in the owner's game (shot and writhing, a hurt driver at a wagon crash) comes
// over as 0%, so its copy was held at 1 health of the trap's 10000. Anything at all on our side (a bump, a short
// fall) then kills it, it's stood up again at 1 and dies again: once a second, 54 times in a minute in one guest's
// log. The log line for such a death says what the game saw, to confirm it. Pure: numbers, counting.
// Ported from IceMunkz's change to BigCheeseThe3st/rdr2-coop (pull request 95, issue 50).
using System;

namespace RDR2Coop.Net
{
    public static class CopyHealth
    {
        // The native killer wins over earlier damage. When the source is missing or is an object
        // (such as a projectile), the game must also attribute damage to our player.
        public static bool KilledBy(int player, int source, bool sourceIsPed, bool damagedByPlayer) =>
            player != 0 && (source == player || (!sourceIsPed && damagedByPlayer));

        /// <summary>The lowest share of the trap a live copy holds, in percent: 5% of the trap is still several times
        /// an ordinary person's health, so the local game can't finish it off, and it still limps like the real one.</summary>
        public const int FloorPct = 5;

        /// <summary>A copy that died here this many times (not by us, alive for the owner) within the window gets a
        /// fresh spawn at the owner's spot instead of being stood up where it fell again.</summary>
        public const int RespawnAfter = 3;
        public const long WindowMs = 30000;

        /// <summary>The health a live copy's trap is held at, from the owner's last word on its health.</summary>
        public static int Trap(int ownerPct, int trapHealth) =>
            Math.Max(FloorPct, Math.Min(100, ownerPct)) * (trapHealth / 100);

        /// <summary>Counts one death of a copy that the owner says lives; true when it's time for a fresh spawn
        /// (the fresh copy starts its own count).</summary>
        public static bool Died(ref int deaths, ref long firstMs, long now)
        {
            if (deaths == 0 || now - firstMs > WindowMs) { deaths = 0; firstMs = now; }
            return ++deaths >= RespawnAfter;
        }

        /// <summary>A body the owner called dead gets up only once the owner has said "alive" for this long. Upstream
        /// counted 2 readings, but readings are frames, and one stale snapshot is read for several frames (in game,
        /// 4 Dec: a one-snapshot flicker still stood the body up).</summary>
        public const int CorpseAliveMs = 300;

        /// <summary>The owner says alive, the body here is dead and the owner had called it dead: true = stay down for now.
        /// aliveSince: when the owner first said alive again (-1: not yet); the caller sets it back to -1 on a dead reading.</summary>
        public static bool CorpseStaysDown(ref long aliveSince, long now)
        {
            if (aliveSince < 0) aliveSince = now;
            return now - aliveSince < CorpseAliveMs;
        }
    }
}
