using System;
using RDR2Coop.Net;

static class PosseHudTests
{
    public static void Run(Action<bool, string> check)
    {
        var here = new Vec3(10, 0, 0);
        var partner = new PlayerState { Position = new Vec3(40, 0, 0), Health = 128 };
        PosseHudRow Row(bool onScreen, string role = null, string key = null) =>
            PosseHudRow.From("Pine", partner, here, onScreen, role, key);
        var healthy = Row(true);
        check(healthy.Name == "Pine" && healthy.Condition == PosseCondition.Active
              && Math.Abs(healthy.Health.Value - 128f / 255) < 0.0001f, "the bar comes from the actual partner health");
        check(healthy.Location == "30 m" && Row(false).Location == "30 m  E", "out of frame adds a compass bearing");
        check(Row(true, "Charles Smith").Detail == "Charles Smith", "show the player's current companion role");
        partner.Health = 255;
        check(Row(true).Health == 1f, "full bar");
        partner.Health = 0;
        check(!Row(true).Health.HasValue && Row(true).Detail == "Health unknown", "legacy health zero is unknown");
        partner.Flags = StateFlags.Downed;
        check(Row(false).Detail.Contains("needs revive") && Row(false, null, "F7").Detail.Contains("revive [F7]")
              && Row(false).Health == 0f, "revive key only when the action is available");
        partner.Flags |= StateFlags.Dead;
        check(Row(true).Condition == PosseCondition.Down, "a player held down by co-op remains revivable");
        partner.Flags = StateFlags.Dead;
        check(Row(true).Condition == PosseCondition.Dead && Row(true).Detail == "Dead", "a dead peer has no revive prompt");
        var waiting = PosseHudRow.From("~r~River<>\u001b", null, here, false, null, null);
        check(waiting.Name == "River" && waiting.Location == "" && waiting.Health == null
              && waiting.Condition == PosseCondition.Waiting, "unknown position/health produce no invented values");
        foreach (float aspect in new[] { 16f / 9f, 21f / 9f })
        {
            var panel = HudRect.FromGrid(845, 50, 310, 53, HudRect.CenteredScale(aspect));
            float right = panel.Left + panel.Width, bottom = panel.Top + panel.Height;
            check(panel.Intersects(NameTag.Bounds(right + 0.006f, bottom + 0.005f, 9, 0.36f, aspect)),
                  "a name whose anchor is outside can still cover the objective");
            check(!panel.Intersects(NameTag.Bounds(panel.Left - 0.11f, bottom, 9, 0.36f, aspect))
                  && !panel.Intersects(NameTag.Bounds(right - 0.02f, bottom + 0.08f, 9, 0.36f, aspect)),
                  "labels left of or below the panel remain visible");
        }
    }
}
