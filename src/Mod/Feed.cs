// The co-op notes box (0.9.0-beta.20, [Visuals] Feed; the rules are src/Net/FeedLines.cs): every co-op message that
// used the game's subtitle line (Screen.DisplaySubtitle) comes here instead, so the bottom line is the story's
// dialogue again. A small box on the right, between the contests panel (top right, to about y 350) and the game's
// own prompts (bottom right); under the co-op menu's own text it hides. With Feed off, explicit prompts use
// the subtitle line. Routine notices use this box while the posse HUD is enabled.
// Also the companion badge: "Playing as Charles" stays on top of the box while the host's mission has us play him.
using System.Collections.Generic;
using System.Drawing;
using System.Linq;
using RDR2.Native;
using RDR2Coop.Net;

namespace RDR2Coop.Mod
{
    static class Feed
    {
        public static bool On = true;

        const float Right = 1264f, Top = 392f, Line = 22f;
        const int MaxRows = 6, MaxTextWidth = 480;
        static readonly Color Text = Color.FromArgb(255, 235, 228, 215), Badge = Color.FromArgb(255, 230, 190, 90);
        static readonly FeedLines _lines = new FeedLines();
        static int _revision = -1, _textWidth;
        static string _visibleBadge;
        static readonly List<(string text, Color color)> _rows = new List<(string, Color)>();
        static string _badge;
        internal static string RoleBadge => _badge;
        static readonly System.Diagnostics.Stopwatch _clock = System.Diagnostics.Stopwatch.StartNew();

        /// <summary>A co-op note: the box, or the subtitle line with the box off.</summary>
        public static void Say(string text)
        {
            if (string.IsNullOrEmpty(text)) return;
            if (!On) { RDR2.UI.Screen.DisplaySubtitle(text); return; }
            Post(text, true);
        }

        public static void Note(string text)
        {
            if (string.IsNullOrEmpty(text)) return;
            if (!On && !PosseHudSettings.On) { CoopScript.Log("note: " + FeedLines.Clean(text)); return; }
            Post(text, false);
        }

        static void Post(string text, bool prompt)
        {
            if (_lines.Post(text, _clock.ElapsedMilliseconds, prompt)) CoopScript.Log("note: " + FeedLines.Clean(text));
        }

        /// <summary>"Playing as &lt;name&gt;" over the notes; null takes it away.</summary>
        public static void SetBadge(string name)
        {
            _badge = string.IsNullOrEmpty(name) ? null : FeedLines.Clean("Playing as " + name);
        }

        public static void Clear() { _lines.Clear(); _badge = null; }

        /// <summary>Every frame, connected or not (notes about joining come before the link is up).</summary>
        public static void Tick(bool menuOpen)
        {
            long now = _clock.ElapsedMilliseconds;
            if (!On && !PosseHudSettings.On) { _lines.Clear(); return; }
            bool visible = !menuOpen && !MissionProbe.InMissionScene && !Cutscenes.Playing && !HUD.IS_PAUSE_MENU_ACTIVE()
                           && !CAM.IS_SCREEN_FADED_OUT() && !CAM.IS_SCREEN_FADING_OUT();
            _lines.Tick(now, visible);
            if (!visible) return;
            string badge = On && !PosseHud.Showing ? _badge : null;
            float horizontal = System.Math.Min(1f, Ui.Aspect() / (16f / 9f));
            int textWidth = System.Math.Max(1, (int)(MaxTextWidth * horizontal));
            if (_revision != _lines.Revision || badge != _visibleBadge || textWidth != _textWidth)
            {
                _revision = _lines.Revision; _visibleBadge = badge; _textWidth = textWidth;
                _rows.Clear();
                if (badge != null) foreach (string s in FeedLines.Wrap(badge, textWidth).Take(2)) _rows.Add((s, Badge));
                foreach (string s in _lines.VisibleRows(textWidth, MaxRows - _rows.Count)) _rows.Add((s, Text));
            }
            if (_rows.Count == 0) return;
            float width = 28f + _rows.Max(r => FeedLines.Width(r.text)) / horizontal;
            float x = Right - width + 12f;   // the text's left edge: the box starts 12 px further left
            float h = Line * _rows.Count + 14f;
            GRAPHICS.DRAW_RECT((x - 12f + width / 2f) / 1280f, (Top - 7f + h / 2f) / 720f, width / 1280f, h / 720f, 0, 0, 0, 160, true, false);
            for (int i = 0; i < _rows.Count; i++)
                Ui.Text(_rows[i].text, x / 1280f, (Top + i * Line) / 720f, 0.34f, _rows[i].color);
        }
    }
}
