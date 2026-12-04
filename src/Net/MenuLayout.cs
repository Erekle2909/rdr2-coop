// The co-op menu's layout rules, kept out of the drawing so the tests can check them (src/Mod/SidePanel.cs draws).
// A list shows the chosen row where it can; a settings row reads "label: value"; a long name is cut to fit.
using System;

namespace RDR2Coop.Net
{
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
    }
}
