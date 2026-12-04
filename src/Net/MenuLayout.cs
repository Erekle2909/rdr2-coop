// The co-op menu's layout rules, kept out of the drawing so the tests can check them (src/Mod/SidePanel.cs draws).
// A list shows the chosen row where it can; a settings row reads "label: value"; a long name is cut to fit.
using System;

namespace RDR2Coop.Net
{
    /// <summary>Where a line of text sits: as placed, centred on its x, or ending on its x.</summary>
    public enum TextSide { Left, Centre, Right }

    public static class MenuLayout
    {
        /// <summary>The rows to draw: the chosen one in the middle of the window where the list allows, last not included.</summary>
        public static (int first, int last) Window(int selected, int count, int max)
        {
            if (count <= 0 || max <= 0) return (0, 0);
            int first = Math.Max(0, Math.Min(Math.Max(0, selected) - max / 2, count - max));
            return (first, Math.Min(count, first + max));
        }

        /// <summary>A row's label split where the value starts (the first colon), or value null when there is none.</summary>
        public static (string name, string value) Split(string label)
        {
            label = label ?? "";
            int at = label.IndexOf(':');
            if (at <= 0) return (label, null);
            return (label.Substring(0, at).Trim(), label.Substring(at + 1).Trim());
        }

        /// <summary>Text cut to at most max characters, the cut marked with three dots.</summary>
        public static string Fit(string text, int max)
        {
            text = text ?? "";
            if (max <= 0) return "";
            return text.Length > max ? text.Substring(0, Math.Max(0, max - 3)) + "..." : text;
        }

        const int ScreenWidth = 1920;   // the width the game's right margin is counted on

        /// <summary>How many rows fit between top and bottom (bottom not included), never more than max.</summary>
        public static int RowsThatFit(float top, float bottom, float rowHeight, int max)
        {
            if (rowHeight <= 0f) return 0;
            return Math.Max(0, Math.Min(max, (int)((bottom - top) / rowHeight)));
        }

        /// <summary>A setting's value as a tick box: ticked for On, empty for Off, and null (plain text) for
        /// anything else, such as a name or a count.</summary>
        public static bool? Toggle(string value)
        {
            if (value == "On") return true;
            if (value == "Off") return false;
            return null;
        }

        /// <summary>Where a line starts, and how much of the screen its right margin takes. The game's text box
        /// runs from the start to the screen's right edge, so centred text starts at 2x - 1 and right-aligned
        /// text starts at 0 with everything past x as margin. x: the screen fraction the text sits on.</summary>
        public static (float start, int margin) Anchor(float x, TextSide side)
        {
            if (side == TextSide.Centre) return (2f * x - 1f, 0);
            if (side == TextSide.Right) return (0f, (int)Math.Round(ScreenWidth * (1f - x)));
            return (x, 0);
        }

        /// <summary>The text with the markup that lines it up. Left-aligned text with a font is what the menu
        /// drew before (no alignment markup needed); everything else gets a paragraph or a right margin.</summary>
        public static string Markup(string text, string font, TextSide side, int margin)
        {
            text = text ?? "";
            if (font != null) text = "<FONT FACE='" + font + "'>" + text + "</FONT>";
            if (side == TextSide.Centre) return "<P ALIGN='Center'>" + text + "</P>";
            if (side == TextSide.Right) return "<TEXTFORMAT RIGHTMARGIN='" + margin + "'><P ALIGN='Right'>" + text + "</P></TEXTFORMAT>";
            return text;
        }
    }
}
