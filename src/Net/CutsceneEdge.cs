namespace RDR2Coop.Net
{
    public sealed class SceneFooting
    {
        long _readAfter, _stableSince, _revealUntil;
        bool _observing, _visible;
        float _left, _right;

        public void Reset(long now)
        {
            // A newly stopped ped can keep blending out of locomotion after its root freezes.
            _readAfter = now + 650;
            _observing = false;
            _visible = false;
            _revealUntil = 0;
        }

        public bool Read(long now, float left, float right, out float correction, bool visible = false)
        {
            correction = 0;
            if (visible != _visible)
            {
                _revealUntil = visible ? now + 200 : 0;
                _visible = visible;
            }
            float low = System.Math.Min(left, right), high = System.Math.Max(left, right);
            if (now < _readAfter || !(low >= -.40f && high <= .60f && high - low <= .16f))
            {
                _observing = false;
                return false;
            }
            if (low < 0f || high > .17f)
            {
                // Move only if one translation could support both feet. A raised leg is not a floor shift.
                correction = System.Math.Max(-.12f, System.Math.Min(.12f, .09f - (low + high) * .5f));
                _readAfter = now + 180;
                _observing = false;
                return false;
            }
            float dl = left - _left, dr = right - _right;
            if (!_observing || System.Math.Abs(dl) > .025f || System.Math.Abs(dr) > .025f)
            {
                // Exposing a frozen stand-in can update both foot bones together.
                // The quad's hidden ankles read .042/.045 m, then .098/.098 m
                // on reveal. Restarting the settle timer hid it again every time.
                bool revealPose = _observing && _visible && now <= _revealUntil && now - _stableSince >= 200
                    && low >= .08f && high <= .12f && dl * dr > 0f && System.Math.Abs(dl - dr) <= .012f
                    && System.Math.Abs(dl) <= .065f && System.Math.Abs(dr) <= .065f;
                if (!revealPose) _stableSince = now;
                _revealUntil = 0;
                _left = left;
                _right = right;
                _observing = true;
            }
            return now - _stableSince >= 200;
        }
    }

    public static class CutsceneEdge
    {
        // A fixed Horseshoe Overlook mark seen at the edges of two MUD3_INT shots.
        // Its height identifies the camp level; the game must probe today's floor.
        public static Vec3? Mud3Mark(int guests) => guests == 1 ? new Vec3(-104.303f, -18.767f, 95.857f) : (Vec3?)null;

        // Normalized screen coordinates of the upper body. Leave the central frame to the authored cast.
        public static bool InFrame(bool projected, float x, float y) => Inside(projected, x, y, 0f);

        // During a camera move the projection changes between game ticks. Hide before
        // the outer limit, and require another 1% of camera space before revealing again.
        public static bool CanShow(bool projected, float x, float y, bool wasVisible) =>
            Inside(projected, x, y, wasVisible ? .01f : .02f);

        static bool Inside(bool projected, float x, float y, float inset) =>
            projected && y >= .08f + inset && y <= .92f - inset
            && ((x >= .04f + inset && x <= .23f - inset) || (x >= .77f + inset && x <= .96f - inset));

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
