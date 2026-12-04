// The co-op notes box (0.9.0-beta.20, [Visuals] Feed; the rules are src/Net/FeedLines.cs): every co-op message that
// used the game's subtitle line (Screen.DisplaySubtitle) comes here instead, so the bottom line is the story's
// dialogue again. A one-off note (a join, a gift) goes by as the game's own right-side notification ([Visuals]
// NativeUi); a question or a countdown stays in this small box on the right, between the contests panel (top right,
// to about y 350) and the game's own prompts (bottom right), until it is answered. [Visuals] Feed=No: the subtitle
// line as before. Also the companion badge: "Playing as Charles" stays on top of the box while the host's mission has
// us play him.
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
        static readonly Color Text = Color.FromArgb(255, 235, 228, 215), Badge = Color.FromArgb(255, 230, 190, 90);
        static readonly FeedLines _lines = new FeedLines();
        static readonly FeedQueue _queue = new FeedQueue();   // one-off notes, waiting for the game's notification
        static string _badge;
        static readonly System.Diagnostics.Stopwatch _clock = System.Diagnostics.Stopwatch.StartNew();

        /// <summary>A co-op note: the game's own notification, or the box. standing: a question or a countdown that
        /// must stay on screen until answered (a notification goes by on its own).</summary>
        public static void Say(string text, bool standing = false)
        {
            if (string.IsNullOrEmpty(text)) return;
            if (!On) { RDR2.UI.Screen.DisplaySubtitle(text); return; }
            string clean = FeedLines.Clean(text);
            bool posted = !standing && Visuals.NativeUi ? _queue.Post(text, _clock.ElapsedMilliseconds)
                                                        : _lines.Post(text, _clock.ElapsedMilliseconds);
            if (posted) CoopScript.Log("note: " + clean);   // tests and log readers see what players saw
        }

        /// <summary>"Playing as &lt;name&gt;" over the notes; null takes it away.</summary>
        public static void SetBadge(string name)
        {
            _badge = string.IsNullOrEmpty(name) ? null : FeedLines.Clean("Playing as " + name);
        }

        public static void Clear() { _lines.Clear(); _queue.Clear(); _badge = null; }

        /// <summary>One note a frame as the game's own notification, while it may show.</summary>
        static unsafe void ShowGameNote(bool visible)
        {
            string note = _queue.Take(visible);
            if (note == null) return;
            ulong* config = stackalloc ulong[7];   // the layout native 0xB2920B9760F0F36B reads: duration first, then sound
            for (int i = 0; i < 7; i++) config[i] = 0;
            *(int*)config = FeedLines.ShowMs(note);
            ulong* data = stackalloc ulong[3];
            data[0] = 0; data[1] = Ui.GameString(note); data[2] = 0;
            UIFEED._UI_FEED_POST_FEED_TICKER(config, data, true);
        }

        /// <summary>Every frame, connected or not (notes about joining come before the link is up).</summary>
        public static void Tick()
        {
            long now = _clock.ElapsedMilliseconds;
            bool visible = On && !MissionProbe.InMissionScene && !Cutscenes.Playing && !HUD.IS_PAUSE_MENU_ACTIVE()
                           && !CAM.IS_SCREEN_FADED_OUT() && !CAM.IS_SCREEN_FADING_OUT();
            if (On && Visuals.NativeUi) ShowGameNote(visible);
            _lines.Tick(now, visible);
            if (!visible) return;
            var rows = new List<(string text, Color color)>();
            if (_badge != null) rows.Add((_badge, Badge));
            foreach (var l in _lines.Lines) rows.Add((l.Text, Text));
            if (rows.Count == 0) return;
            float width = System.Math.Min(520f, 28f + 8.2f * rows.Max(r => r.text.Length));
            float x = Right - width + 12f;   // the text's left edge: the box starts 12 px further left
            float h = Line * rows.Count + 14f;
            GRAPHICS.DRAW_RECT((x - 12f + width / 2f) / 1280f, (Top - 7f + h / 2f) / 720f, width / 1280f, h / 720f, 0, 0, 0, 160, true, false);
            for (int i = 0; i < rows.Count; i++)
                Ui.Text(rows[i].text, x / 1280f, (Top + i * Line) / 720f, 0.34f, rows[i].color);
        }
    }
}
