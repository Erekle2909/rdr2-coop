// The co-op menu's side panel ([Gameplay] not a setting; part of the menu): a narrow panel against the left edge
// of the screen, the world visible beside it, in the game's own materials: its ink brush behind, its header plaque,
// its selection box and arrows, its title and body fonts. Laid out on the 1280x720 grid: header, status line, tabs
// with dots, the list, what the chosen row does, and the keys. Layout rules (which rows show, where a value starts,
// cutting a long name) are in src/Net/MenuLayout.cs; this file only draws.
// The menu's clicks and keys: SidePanel.Play, one sound per press (HUD_PLAYER_MENU; HUD_SHOP_SOUNDSET is the fallback
// the mod already used if a player reports the set is silent).
using System;
using System.Collections.Generic;
using System.Drawing;
using System.Linq;
using RDR2.Native;
using RDR2Coop.Net;

namespace RDR2Coop.Mod
{
    static class SidePanel
    {
        public enum RowState { Normal, Chosen, Off, Alert }
        public enum Sound { None, Open, Select, Back, Up, Down, TabLeft, TabRight }

        // Layout on the 1280x720 grid: a 400 px panel at the left, 648 high.
        const float X0 = 36f, Y0 = 36f, W = 400f, H = 648f, Pad = 24f;
        const float HeaderH = 64f, RowH = 28f;
        public const int MaxRows = 11, MaxNoteLines = 3;

        static readonly Color Cream = Color.FromArgb(255, 237, 233, 223), Text = Color.FromArgb(255, 220, 216, 206),
                              Dim = Color.FromArgb(255, 148, 143, 134), Faint = Color.FromArgb(255, 104, 100, 94),
                              Red = Color.FromArgb(255, 176, 26, 24), Back = Color.FromArgb(238, 10, 9, 8),
                              Glass = Color.FromArgb(140, 10, 9, 8), Chosen = Color.FromArgb(200, 58, 55, 50),
                              KeyCap = Color.FromArgb(255, 214, 211, 204), KeyText = Color.FromArgb(255, 22, 21, 19),
                              RuleC = Color.FromArgb(255, 79, 75, 69), Plaque = Color.FromArgb(255, 26, 24, 21);
        const string SoundSet = "HUD_PLAYER_MENU", InkTexture = "menu_ink_large1";

        // Rough text widths on the grid, per character at scale 1 (the game has no text measuring native we use).
        const float BodyEm = 22f, TitleEm = 19f;
        public static float Width(string text, float scale, float em) => (text ?? "").Length * em * scale;

        static float _y;   // the next row's top
        static int _noteLines;

        public static void Play(Sound s)
        {
            string name = s == Sound.Open ? "MENU_ENTER" : s == Sound.Select ? "SELECT" : s == Sound.Back ? "BACK"
                        : s == Sound.Up ? "NAV_UP" : s == Sound.Down ? "NAV_DOWN" : s == Sound.TabLeft ? "NAV_LEFT"
                        : s == Sound.TabRight ? "NAV_RIGHT" : null;
            if (name != null) AUDIO.PLAY_SOUND_FRONTEND(name, SoundSet, true, 0);
        }

        public static void Begin()
        {
            Ui.LeftSide(true);
            bool ink = Ui.Sprite("generic_textures", "inkroller_1a", X0 - 16f, Y0 - 12f, W + 32f, H + 24f, Back);
            Ui.Box(X0, Y0, W, H, ink ? Glass : Back);
            _y = Y0 + HeaderH;
            _noteLines = 0;
        }

        public static void End() => Ui.LeftSide(false);

        public static void Header(string title)
        {
            Ui.Sprite("generic_textures", "menu_header_1a", X0, Y0, W, HeaderH, Plaque);
            // A short name (cut at 18 characters, the width of the plaque) reads as the game's own menu titles.
            string t = MenuLayout.Fit(title, 18);
            float tw = Width(t, 0.62f, TitleEm);
            Ui.TextAt(t, X0 + (W - tw) / 2f, Y0 + 16f, 0.62f, Cream, Ui.TitleFont);
        }

        /// <summary>The line under the title: who's here, or what the last action did. Two lines at most.</summary>
        public static void Status(string line)
        {
            if (string.IsNullOrEmpty(line)) return;
            float y = _y + 2f;
            foreach (var l in Ui.Wrap(line, 44).Take(2)) { Ui.TextAt(l, X0 + Pad, y, 0.28f, Dim, Ui.BodyFont); y += 17f; }
            _y = Math.Max(_y + 36f, y + 4f);
        }

        /// <summary>The tabs: the open one's name between the Q and E caps, a dot for each tab under it.</summary>
        public static void Tabs(string[] names, int current)
        {
            float y = _y;
            Cap("Q", X0 + Pad, y - 2f);
            Cap("E", X0 + W - Pad - 24f, y - 2f);
            string open = names[Math.Max(0, Math.Min(current, names.Length - 1))];
            float tw = Width(open, 0.40f, TitleEm);
            Ui.TextAt(open, X0 + (W - tw) / 2f, y, 0.40f, Cream, Ui.TitleFont);
            float total = names.Length * 13f, dx = X0 + (W - total) / 2f + 3f;
            for (int i = 0; i < names.Length; i++) Ui.Box(dx + i * 13f, y + 26f, 7f, 7f, i == current ? Cream : Faint);
            _y = y + 44f;
            Ui.Box(X0 + Pad, _y, W - 2f * Pad, 1f, RuleC);
            _y += 12f;
        }

        /// <summary>A note above the list (a search, an error): wrapped, at most MaxNoteLines in all.</summary>
        public static void Note(string text)
        {
            if (string.IsNullOrEmpty(text) || _noteLines >= MaxNoteLines) return;
            foreach (var l in Ui.Wrap(text, 44))
            {
                if (_noteLines >= MaxNoteLines) break;
                _noteLines++;
                Ui.TextAt(l, X0 + Pad, _y, 0.26f, Dim, Ui.BodyFont);
                _y += 16f;
            }
            _y += 2f;
        }

        public static void Rule()
        {
            Ui.Box(X0 + Pad, _y, W - 2f * Pad, 1f, RuleC);
            _y += 10f;
        }

        /// <summary>One row: its name, and its value on the right (arrows either side on the chosen setting).</summary>
        public static void Row(string name, string value, RowState state)
        {
            float y = _y;
            _y += RowH;
            if (state == RowState.Chosen)
            {
                bool box = Ui.Sprite("generic_textures", "selection_box_bg_1d", X0 + 8f, y, W - 16f, RowH - 2f, Color.FromArgb(170, Red.R, Red.G, Red.B));
                if (!box) Ui.Box(X0 + 8f, y, W - 16f, RowH - 2f, Chosen);
                Ui.Box(X0 + 8f, y, 3f, RowH - 2f, Red);
            }
            var c = state == RowState.Off ? Faint : state == RowState.Alert ? Red : state == RowState.Chosen ? Cream : Text;
            if (value == null)
            {
                Ui.TextAt(MenuLayout.Fit(name, 31), X0 + Pad + 8f, y + 4f, 0.32f, c, Ui.BodyFont);
                return;
            }
            string v = MenuLayout.Fit(value, 18);
            float vw = Width(v, 0.30f, BodyEm), arrows = state == RowState.Chosen ? 36f : 0f;
            int nameMax = Math.Max(10, (int)((W - 2f * Pad - 16f - vw - arrows) / (BodyEm * 0.32f)));
            Ui.TextAt(MenuLayout.Fit(name, nameMax), X0 + Pad + 8f, y + 4f, 0.32f, c, Ui.BodyFont);
            float vx = X0 + W - Pad - 8f - vw;
            Ui.TextAt(v, vx, y + 4f, 0.30f, state == RowState.Chosen ? Cream : Dim, Ui.BodyFont);
            if (state != RowState.Chosen) return;
            Ui.Sprite("generic_textures", "selection_arrow_left", vx - 18f, y + 8f, 11f, 11f, Cream);
            Ui.Sprite("generic_textures", "selection_arrow_right", vx + vw + 6f, y + 8f, 11f, 11f, Cream);
        }

        /// <summary>What the chosen row does. Sits above the footer, wherever the list ended.</summary>
        public static void Details(string title, string body)
        {
            float top = Y0 + H - 166f;
            Ui.Box(X0 + Pad, top - 10f, W - 2f * Pad, 1f, RuleC);
            Ui.TextAt(MenuLayout.Fit(title, 26), X0 + Pad, top, 0.38f, Cream, Ui.TitleFont);
            float by = top + 26f;
            foreach (var line in Ui.Wrap(body, 44).Take(4)) { Ui.TextAt(line, X0 + Pad, by, 0.27f, Text, Ui.BodyFont); by += 18f; }
        }

        /// <summary>The keys along the bottom, the version at the left.</summary>
        public static void Footer(IList<(string what, string key)> keys, string version)
        {
            float fy = Y0 + H - 34f;
            Ui.Box(X0 + Pad, fy - 12f, W - 2f * Pad, 1f, RuleC);
            Ui.TextAt(version, X0 + Pad, fy, 0.24f, Faint, Ui.BodyFont);
            float fx = X0 + W - Pad;
            for (int i = keys.Count - 1; i >= 0; i--)
            {
                float cw = Cap(keys[i].key, 0f, 0f, draw: false);
                fx -= cw;
                Cap(keys[i].key, fx, fy - 3f);
                fx -= 6f + Width(keys[i].what, 0.26f, BodyEm);
                Ui.TextAt(keys[i].what, fx, fy - 1f, 0.26f, Dim, Ui.BodyFont);
                fx -= 14f;
            }
        }

        // A key cap (parchment, dark letters); returns its width. draw false: its width only, for laying out the row.
        static float Cap(string key, float x, float y, bool draw = true)
        {
            float s = key.Length == 1 ? 0.30f : 0.24f;
            float em = Visuals.GameFont ? BodyEm : BodyEm * 1.25f;
            float w = Math.Max(22f, 10f + Width(key, s, em));
            if (!draw) return w;
            Ui.Box(x, y, w, 20f, KeyCap);
            Ui.TextAt(key, x + (w - Width(key, s, em)) / 2f, y + (key.Length == 1 ? -1f : 1f), s, KeyText, Ui.TitleFont);
            return w;
        }
    }
}
