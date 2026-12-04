// The characters a player can choose to be seen as by partners (F10 > Settings): a label and the
// game's model name. Pure: no game calls, so the list, its order and its labels are tested.
using System;
using System.Collections.Generic;

namespace RDR2Coop.Net
{
    public static class CharacterList
    {
        /// <summary>Label -> model. The first row is the player's own character (an empty model).</summary>
        public static readonly KeyValuePair<string, string>[] All =
        {
            new KeyValuePair<string, string>("My own character", ""),
            new KeyValuePair<string, string>("Charles", "cs_charlessmith"),
            new KeyValuePair<string, string>("Sadie", "cs_mrsadler"),
            new KeyValuePair<string, string>("John", "cs_johnmarston"),
            new KeyValuePair<string, string>("Javier", "cs_javierescuella"),
            new KeyValuePair<string, string>("Bill", "cs_billwilliamson"),
            new KeyValuePair<string, string>("Dutch", "cs_dutch"),
            new KeyValuePair<string, string>("Hosea", "cs_hoseamatthews"),
            new KeyValuePair<string, string>("Lenny", "cs_lenny"),
            new KeyValuePair<string, string>("Sean", "cs_sean"),
            new KeyValuePair<string, string>("Micah", "cs_micahbell"),
            new KeyValuePair<string, string>("Uncle", "cs_uncle"),
            new KeyValuePair<string, string>("Trelawny", "cs_josiahtrelawny"),
            new KeyValuePair<string, string>("Kieran", "cs_kieran"),
            new KeyValuePair<string, string>("Eagle Flies", "cs_eagleflies"),
        };

        /// <summary>The row's label for a model: any case, trimmed; empty is the player's own; an unknown model is named as custom.</summary>
        public static string LabelOf(string model)
        {
            string m = (model ?? "").Trim();
            if (m.Length == 0) return All[0].Key;
            foreach (var c in All)
                if (string.Equals(c.Value, m, StringComparison.OrdinalIgnoreCase)) return c.Key;
            return "Custom (" + m + ")";
        }
    }
}
