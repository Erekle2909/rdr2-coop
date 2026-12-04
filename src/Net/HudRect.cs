using System;

namespace RDR2Coop.Net
{
    // Normalized screen coordinates, shared by the 2D panel and projected world labels.
    public struct HudRect
    {
        public readonly float Left, Top, Width, Height;
        public HudRect(float x, float y, float w, float h) { Left = x; Top = y; Width = w; Height = h; }

        public bool Intersects(HudRect other) => Left < other.Left + other.Width && other.Left < Left + Width
            && Top < other.Top + other.Height && other.Top < Top + Height;

        public static float CenteredScale(float aspect) => Math.Min(1f, (16f / 9f) / aspect);
        public static float GridX(float x, float k) => 0.5f + (x / 1280f - 0.5f) * k;
        public static HudRect FromGrid(float x, float y, float width, float height, float k) =>
            new HudRect(GridX(x, k), y / 720f, width / 1280f * k, height / 720f);
    }
}
