namespace RDR2Coop.Net
{
    internal static class RenderedRabbitRules
    {
        public const float PickupRange = 1.8f;
        public static bool InReach(float distance) => distance >= 0 && distance <= PickupRange;

        public static bool FreeRoam(bool globalsKnown, bool running, string intro, int failMessage) =>
            globalsKnown && !running && intro == null && failMessage == 0;

        public static bool NewAward(byte before, byte after, byte guest) =>
            before == 0 && guest != 0 && after == guest;
    }
}
