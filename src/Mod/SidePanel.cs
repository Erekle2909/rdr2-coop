// The co-op menu's side panel ([Gameplay] not a setting; part of the menu): a narrow panel against the left edge
// of the screen, the world visible beside it, in the game's own materials: its ink brush behind, its header plaque,
// its red selection frame, its tick boxes and scroll arrows, its title and body fonts. Laid out on the 1280x720 grid:
// header, status line, tabs with dots, the list, what the chosen row does, and the keys. The game lines the text up
// (centred and right-aligned), so nothing here guesses a line's width. Layout rules (which rows show, where a value
// starts, cutting a long name) are in src/Net/MenuLayout.cs; this file only draws.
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
        const float HeaderH = 64f, RowH = 28f, ListBottom = Y0 + H - 176f;
        const int MaxRows = 11, MaxNoteLines = 3;

        static readonly Color Cream = Color.FromArgb(255, 237, 233, 223), Text = Color.FromArgb(255, 220, 216, 206),
                              Dim = Color.FromArgb(255, 148, 143, 134), Faint = Color.FromArgb(255, 104, 100, 94),
                              Red = Color.FromArgb(255, 176, 26, 24), Back = Color.FromArgb(238, 10, 9, 8),
                              Glass = Color.FromArgb(140, 10, 9, 8), Chosen = Color.FromArgb(200, 58, 55, 50),
                              KeyCap = Color.FromArgb(255, 214, 211, 204), KeyText = Color.FromArgb(255, 22, 21, 19),
                              RuleC = Color.FromArgb(255, 79, 75, 69), Plaque = Color.FromArgb(255, 26, 24, 21),
                              Frame = Color.FromArgb(255, 204, 0, 0);
        const string SoundSet = "HUD_PLAYER_MENU";

        // Rough text widths on the grid, per character at scale 1 (the game has no text measuring native we use).
        // Only button sizes, footer spacing and how many characters fit still use them; the game lines text up.
        const float BodyEm = 22f;
        public static float Width(string text, float scale, float em) => (text ?? "").Length * em * scale;

        // One line of text's width per character at scale 1: the game's body font, or the wider plain one.
        static float Em() => Visuals.GameFont ? BodyEm : BodyEm * 1.25f;

        static int WrapChars => Visuals.GameFont ? 56 : 44;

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
            Ui.TextAt(t, X0 + W / 2f, Y0 + 16f, 0.62f, Cream, Ui.TitleFont, TextSide.Centre);
        }

        /// <summary>The line under the title: who's here, or what the last action did. Two lines at most.</summary>
        public static void Status(string line)
        {
            if (string.IsNullOrEmpty(line)) return;
            float y = _y + 2f;
            foreach (var l in Ui.Wrap(line, WrapChars).Take(2)) { Ui.TextAt(l, X0 + Pad, y, 0.28f, Dim, Ui.BodyFont); y += 17f; }
            _y = Math.Max(_y + 36f, y + 4f);
        }

        /// <summary>The tabs: the open one's name between the Q and E caps, a dot for each tab under it.</summary>
        public static void Tabs(string[] names, int current)
        {
            float y = _y;
            Cap("Q", X0 + Pad, y - 2f);
            Cap("E", X0 + W - Pad - 24f, y - 2f);
            string open = names[Math.Max(0, Math.Min(current, names.Length - 1))];
            Ui.TextAt(open, X0 + W / 2f, y, 0.40f, Cream, Ui.TitleFont, TextSide.Centre);
            float total = names.Length * 13f, dx = X0 + (W - total) / 2f + 3f;
            for (int i = 0; i < names.Length; i++) Ui.Box(dx + i * 13f, y + 26f, 7f, 7f, i == current ? Cream : Faint);
            _y = y + 44f;
        }

        /// <summary>The top line of the list, its bottom line, and the arrows that show rows continue past either
        /// edge. Draws both lines at once, so the list never covers the description below it. Returns the rows to
        /// draw, last not included.</summary>
        public static (int first, int last) BeginList(int selected, int count)
        {
            float top = _y;
            int rows = MenuLayout.RowsThatFit(top + 12f, ListBottom, RowH, MaxRows);
            var (first, last) = MenuLayout.Window(selected, count, rows);
            Rule(top, first > 0, "scroller_arrow_top");
            Rule(ListBottom, last < count, "scroller_arrow_bottom");
            if (first > 0 || last < count)
            {
                int at = Math.Max(0, Math.Min(selected, count - 1)) + 1;
                Ui.TextAt($"{at} of {count}", X0 + W - Pad, Y0 + H - 166f, 0.27f, Dim, Ui.BodyFont, TextSide.Right);
            }
            _y = top + 12f;
            return (first, last);
        }

        // A line across the panel; with an arrow, the line leaves a gap for it and the arrow fills the gap.
        static void Rule(float y, bool arrow, string name)
        {
            float x0 = X0 + Pad, x1 = X0 + W - Pad, mid = X0 + W / 2f;
            if (!arrow) { Ui.Box(x0, y, x1 - x0, 1f, RuleC); return; }
            Ui.Box(x0, y, mid - 13f - x0, 1f, RuleC);
            Ui.Box(mid + 13f, y, x1 - mid - 13f, 1f, RuleC);
            if (!Ui.Sprite("menu_textures", name, mid - 10f, y - 7.5f, 20f, 16f, Cream)) Ui.Box(mid - 13f, y, 26f, 1f, RuleC);
        }

        /// <summary>A note above the list (a search, an error): wrapped, at most MaxNoteLines in all.</summary>
        public static void Note(string text)
        {
            if (string.IsNullOrEmpty(text) || _noteLines >= MaxNoteLines) return;
            foreach (var l in Ui.Wrap(text, WrapChars))
            {
                if (_noteLines >= MaxNoteLines) break;
                _noteLines++;
                Ui.TextAt(l, X0 + Pad, _y, 0.26f, Dim, Ui.BodyFont);
                _y += 16f;
            }
            _y += 2f;
        }
        /// <summary>One row: its name, and its value on the right, or a tick box for a setting.</summary>
        public static void Row(string name, string value, RowState state, bool? tick = null)
        {
            float y = _y;
            _y += RowH;
            if (state == RowState.Chosen)
            {
                // The game's crafting-menu selection: a dark row with its red ink frame around it.
                float bx = X0 + 8f, bw = W - 16f, bh = RowH - 2f;
                Ui.Sprite("generic_textures", "selection_box_bg_1d", bx, y, bw, bh, Chosen);
                bool ink = Ui.Sprite("menu_textures", "crafting_highlight_l", bx - 8.5f, y - 0.5f, 13f, bh + 1f, Frame);
                ink &= Ui.Sprite("menu_textures", "crafting_highlight_r", bx + bw - 4.5f, y - 0.5f, 13f, bh + 1f, Frame);
                ink &= Ui.Sprite("menu_textures", "crafting_highlight_t", bx - 2.5f, y - 2.5f, bw + 5f, 10f, Frame);
                ink &= Ui.Sprite("menu_textures", "crafting_highlight_b", bx - 2.5f, y + bh - 10f, bw + 5f, 10f, Frame);
                if (!ink) { Ui.Box(bx, y, bw, bh, Chosen); Ui.Box(bx, y, 3f, bh, Red); }
            }
            var c = state == RowState.Off ? Faint : state == RowState.Alert ? Red : state == RowState.Chosen ? Cream : Text;
            string v = value == null ? null : MenuLayout.Fit(value, 18);
            float vw = v == null ? 0f : Width(v, 0.30f, Em());
            if (tick != null) vw = Math.Max(18f, vw);   // the box takes the value's place, or the word until it loads
            int nameMax = Math.Max(10, (int)((W - 2f * Pad - 16f - vw) / (Em() * 0.32f)));
            Ui.TextAt(MenuLayout.Fit(name, nameMax), X0 + Pad + 8f, y + 4f, 0.32f, c, Ui.BodyFont);
            if (tick == null)
            {
                if (v == null) return;
                Ui.TextAt(v, X0 + W - Pad - 8f, y + 4f, 0.30f, state == RowState.Chosen ? Cream : Dim, Ui.BodyFont, TextSide.Right);
                return;
            }
            // The tick box; until its dictionary loads, the value's word says the same thing.
            var tc = state == RowState.Chosen ? Cream : Text;
            float tx = X0 + W - Pad - 8f - 18f;
            bool box = Ui.Sprite("generic_textures", "tick_box", tx, y + 4f, 18f, 18f, tc);
            if (box && tick.Value) Ui.Sprite("generic_textures", "tick", tx, y + 4f, 18f, 18f, tc);
            if (!box) Ui.TextAt(v ?? (tick.Value ? "On" : "Off"), X0 + W - Pad - 8f, y + 4f, 0.30f, state == RowState.Chosen ? Cream : Dim, Ui.BodyFont, TextSide.Right);
        }

        // Details' heading: as much of the row's name as fits beside the position counter.
        static int HeadChars => Visuals.GameFont ? 34 : 28;

        /// <summary>What the chosen row does. Sits above the footer, wherever the list ended.</summary>
        public static void Details(string title, string body)
        {
            float top = Y0 + H - 166f;
            Ui.TextAt(MenuLayout.Fit(title, HeadChars), X0 + Pad, top, 0.38f, Cream, Ui.TitleFont);
            float by = top + 26f;
            foreach (var line in Ui.Wrap(body, WrapChars).Take(4)) { Ui.TextAt(line, X0 + Pad, by, 0.27f, Text, Ui.BodyFont); by += 18f; }
        }

        /// <summary>The keys along the bottom, the version at the left when it fits.</summary>
        public static void Footer(IList<(string what, string key)> keys, string version)
        {
            float fy = Y0 + H - 34f;
            Ui.Box(X0 + Pad, fy - 12f, W - 2f * Pad, 1f, RuleC);
            if (keys.Count <= 2) Ui.TextAt(version, X0 + Pad, fy, 0.24f, Faint, Ui.BodyFont);
            float fx = X0 + W - Pad;
            for (int i = keys.Count - 1; i >= 0; i--)
            {
                float cw = Cap(keys[i].key, 0f, 0f, draw: false);
                fx -= cw;
                Cap(keys[i].key, fx, fy - 3f);
                float descRight = fx - 6f;
                Ui.TextAt(keys[i].what, descRight, fy - 1f, 0.26f, Dim, Ui.BodyFont, TextSide.Right);
                fx = descRight - Width(keys[i].what, 0.26f, FooterEm) - 14f;
            }
        }

        // The footer's text is a little narrower than the body's; 20 measures closest, 25 in the plain font.
        static float FooterEm => Visuals.GameFont ? 20f : 25f;

        // A key cap (parchment, dark letters), the letter centred both ways; returns its width.
        // draw false: its width only, for laying out the row.
        static float Cap(string key, float x, float y, bool draw = true)
        {
            float s = key.Length == 1 ? 0.30f : 0.24f;
            float w = Math.Max(22f, 14f + Width(key, s, Em()));
            if (!draw) return w;
            Ui.Box(x, y, w, 20f, KeyCap);
            Ui.TextAt(key, x + w / 2f, y + (key.Length == 1 ? 2f : 4f), s, KeyText, Ui.TitleFont, TextSide.Centre);
            return w;
        }
    }
}
