using System;
using System.Collections.Generic;

namespace RDR2Coop.Net
{
    public static class PosseHudSettings
    {
        public static bool On { get; private set; } = true;

        public static void Load(Ini ini)
        {
            string value = ini.Get("HUD", "PosseHud", "Yes");
            On = !(value.Equals("No", StringComparison.OrdinalIgnoreCase)
                   || value.Equals("False", StringComparison.OrdinalIgnoreCase) || value == "0");
        }

        public static void Toggle(string path)
        {
            bool next = !On;
            Ini.Set(path, "HUD", new Dictionary<string, string> { { "PosseHud", next ? "Yes" : "No" } });
            On = next;
        }
    }
}
