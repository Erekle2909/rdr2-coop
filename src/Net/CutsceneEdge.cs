namespace RDR2Coop.Net
{
    public static class CutsceneEdge
    {
        // Normalized screen coordinates of the upper body. Leave the central frame to the authored cast.
        public static bool InFrame(bool projected, float x, float y) => projected && y >= .08f && y <= .92f
            && ((x >= .04f && x <= .23f) || (x >= .77f && x <= .96f));

        public static bool Grounded(float ankleHeight) => ankleHeight >= -.08f && ankleHeight <= .22f;
    }
}
