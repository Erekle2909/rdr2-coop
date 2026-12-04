namespace RDR2Coop.Net
{
    public static class CutsceneEdge
    {
        // Normalized screen coordinates of the upper body. Leave the central frame to the authored cast.
        public static bool InFrame(bool projected, float x, float y) => projected && y >= .08f && y <= .92f
            && ((x >= .04f && x <= .23f) || (x >= .77f && x <= .96f));

        public static bool Grounded(float ankleHeight) => ankleHeight >= -.08f && ankleHeight <= .22f;

        // One upright partner's capsule, including space for a normal step as gameplay resumes.
        public static bool NearBody(Vec3 local, Vec3 low, Vec3 high) =>
            local.X >= low.X - 1f && local.X <= high.X + 1f
            && local.Y >= low.Y - 1f && local.Y <= high.Y + 1f
            && local.Z >= low.Z - 2f && local.Z <= high.Z + 2f;

        public static Vec3 LocalAt(Vec3 point, Vec3 origin, float heading)
        {
            double angle = heading * System.Math.PI / 180;
            float x = point.X - origin.X, y = point.Y - origin.Y;
            return new Vec3((float)(x * System.Math.Cos(angle) + y * System.Math.Sin(angle)),
                (float)(-x * System.Math.Sin(angle) + y * System.Math.Cos(angle)), point.Z - origin.Z);
        }
    }
}
