using System;
using System.Collections.Generic;
using System.Drawing;
using System.Linq;
using RDR2.Native;
using RDR2Coop.Net;

namespace RDR2Coop.Mod
{
    sealed class PosseHud
    {
        const float Left = 845f, Top = 50f, Width = 310f, RowHeight = 29f;
        static readonly Color Paper = Color.FromArgb(255, 240, 232, 213), Muted = Color.FromArgb(235, 201, 196, 181),
                              Red = Color.FromArgb(255, 237, 122, 103), Gold = Color.FromArgb(255, 224, 195, 131),
                              Ink = Color.FromArgb(184, 19, 17, 15), Track = Color.FromArgb(200, 94, 88, 77);
        readonly List<PosseHudRow> _rows = new List<PosseHudRow>();
        string _objective;
        string[] _goals = Array.Empty<string>();
        long _nextRefresh;
        public static HudRect? ScreenBounds { get; private set; }
        public static bool Showing => ScreenBounds.HasValue;
        public static void BeginFrame() => ScreenBounds = null;

        static unsafe bool OnScreen(Vec3 position)
        {
            float x = 0, y = 0;
            return GRAPHICS.GET_SCREEN_COORD_FROM_WORLD_COORD(position.X, position.Y, position.Z + 0.8f, &x, &y)
                && x >= 0 && x <= 1 && y >= 0 && y <= 1;
        }

        public void Tick(ServerLink link, Vec3 here, Func<byte, PlayerState?> stateOf, Func<byte, string> roleOf,
                         byte reviveTarget, string reviveKey, string ownRole, string objective, long now)
        {
            if (link.Roster.Count < 2 || MissionProbe.InMissionScene || Cutscenes.Playing || HUD.IS_PAUSE_MENU_ACTIVE()
                || CAM.IS_SCREEN_FADED_OUT() || CAM.IS_SCREEN_FADING_OUT() || CAM.IS_SCREEN_FADING_IN()) { _nextRefresh = 0; return; }
            if (now >= _nextRefresh)
            {
                _nextRefresh = now + 150;
                _rows.Clear();
                foreach (var e in link.Roster.Where(e => e.Id != link.MyId).OrderBy(e => e.Id).Take(3))
                {
                    var state = stateOf(e.Id);
                    _rows.Add(PosseHudRow.From(e.Name, state, here, state.HasValue && OnScreen(state.Value.Position),
                                              roleOf(e.Id), e.Id == reviveTarget ? reviveKey : null));
                }
            }
            if (_rows.Count == 0) return;
            if (_objective != objective)
            {
                _objective = objective;
                _goals = string.IsNullOrEmpty(objective) ? Array.Empty<string>() : Ui.Wrap(objective, 41).ToArray();
            }
            int goalLines = Math.Min(2, _goals.Length);
            float roleHeight = string.IsNullOrEmpty(ownRole) ? 0 : 15f;
            // The rightmost 125 px stay clear for native ammo; even three rows plus both footer lines end above the scoreboard.
            float height = 9 + _rows.Count * RowHeight + roleHeight + goalLines * 15;
            Ui.Centered(true);
            try
            {
                ScreenBounds = Ui.Bounds(Left, Top, Width, height);
                Ui.Box(Left, Top, Width, height, Ink);
                float y = Top + 3;
                foreach (var row in _rows)
                {
                    var color = row.Condition == PosseCondition.Down ? Red : Paper;
                    Ui.TextAt(row.Name, Left + 10, y, 0.32f, color, Ui.BodyFont);
                    Ui.TextAt(row.Location, Left + 224, y + 1, 0.27f, Muted, Ui.BodyFont);
                    if (row.Health.HasValue)
                    {
                        Ui.Box(Left + 11, y + 22, 72, 3, Track);
                        if (row.Health.Value > 0) Ui.Box(Left + 11, y + 22, 72 * row.Health.Value, 3, Paper);
                    }
                    if (row.Detail.Length > 0) Ui.TextAt(row.Detail, Left + (row.Health.HasValue ? 90 : 10), y + 13, 0.25f, row.Condition == PosseCondition.Down ? Red : Muted, Ui.BodyFont);
                    y += RowHeight;
                }
                if (roleHeight > 0)
                {
                    Ui.TextAt(ownRole.Length > 42 ? ownRole.Substring(0, 39) + "…" : ownRole, Left + 10, y, 0.28f, Gold, Ui.BodyFont);
                    y += roleHeight;
                }
                for (int i = 0; i < goalLines; i++)
                {
                    string line = _goals[i];
                    if (line.Length > 42) line = line.Substring(0, 39) + "…";
                    else if (i == 1 && _goals.Length > 2) line += "…";
                    Ui.TextAt(line, Left + 10, y + i * 15, 0.29f, Gold, Ui.BodyFont);
                }
            }
            finally { Ui.Centered(false); }
        }
    }
}
