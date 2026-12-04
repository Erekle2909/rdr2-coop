using System;

namespace RDR2Coop.Net
{
    public static class TommyFight
    {
        // 1491.50 mudtown2, func_1291. The game restores Tommy to 100 HP before each exchange.
        public const int Threshold = 50;
        public static bool TakesPunches(int stage) => stage == 1 || stage == 6;

        public static int PunchDamage(int stage, int health, int requested)
        {
            if (!TakesPunches(stage) || health <= Threshold || requested <= 0) return 0;
            return Math.Min(requested, health - Threshold);
        }
    }
}
