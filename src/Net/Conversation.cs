// Story mission dialogue in guests' games ([Gameplay] MissionDialogue): missions start their talk as scripted
// conversations by name ("WNT1_SHORT") with each speaker added under a character name ("DUTCH"). The host's game
// looks for the mission's conversation names (ConversationData.cs, from the decompiled scripts) while one plays and
// says which and how far it has got; each guest in the mission party plays the same conversation in their own game,
// the host's character voiced by the host's stand-in and the others by the copies of the same people, or the stand-in
// when they have none (game side: src/Mod/MissionDialogue.cs). The Conversation notice, broadcast by the host:
//   talk <mission> <conversation> <line> <p|w> <ARTHUR|JOHN>   playing (p) or paused by the mission (w), at that line,
//                                                               the host's character speaking as that name
//   end <conversation>                                          it's over
// Table lines: mission|conversation names|speaker names; in the names, ~NAME shares the prefix (up to its first _)
// of the name before it: WNT1_SHORT,~GREET is WNT1_SHORT,WNT1_GREET.
using System;
using System.Collections.Generic;
using System.Globalization;
using System.Linq;

namespace RDR2Coop.Net
{
    public sealed class ConversationMsg
    {
        public const int SendEveryMs = 500, StaleMs = 3000;
        public string Mission, Root, Player = "ARTHUR";
        public int Line;
        public bool Paused, End;

        public string Write() => End ? "end " + Root
            : string.Format(CultureInfo.InvariantCulture, "talk {0} {1} {2} {3} {4}", Mission, Root, Line, Paused ? "w" : "p", Player);

        /// <summary>Null for anything that isn't a well-formed notice.</summary>
        public static ConversationMsg Read(string text)
        {
            var f = (text ?? "").Trim().Split(' ');
            if (f.Length == 2 && f[0] == "end" && Name(f[1])) return new ConversationMsg { Root = f[1], End = true };
            if (f.Length != 6 || f[0] != "talk" || !Name(f[1].ToUpperInvariant()) || !Name(f[2]) || !Name(f[5])) return null;
            if (!int.TryParse(f[3], NumberStyles.AllowLeadingSign, CultureInfo.InvariantCulture, out int line) || line < -1 || line > 999) return null;
            if (f[4] != "p" && f[4] != "w") return null;
            return new ConversationMsg { Mission = f[1], Root = f[2], Line = line, Paused = f[4] == "w", Player = f[5] };
        }

        // Some conversation names have lower case letters (BRT2_intro1, BRT2_wait2).
        static bool Name(string s) => s.Length > 0 && s.Length <= 32 && s.All(c => c == '_' || c >= 'A' && c <= 'Z' || c >= 'a' && c <= 'z' || c >= '0' && c <= '9');
    }

    public static class Conversations
    {
        public const int MaxCast = 52;   // tried in game: 52 names on one ped, the speaker last, still plays (the table's largest cast is 52)

        /// <summary>The story's people as missions name them, with the models their copies can have.</summary>
        static readonly Dictionary<string, string[]> Models = new Dictionary<string, string[]>(StringComparer.OrdinalIgnoreCase)
        {
            // ARTHUR has no NPC model (he's the host, or not there in the epilogue); a copy with a player's model is
            // someone else's character, so John's copy is only his NPC model.
            { "JOHN", new[] { "CS_johnmarston" } },
            { "DUTCH", new[] { "CS_dutch" } }, { "BILL", new[] { "CS_billwilliamson" } }, { "JAVIER", new[] { "CS_javierescuella" } },
            { "UNCLE", new[] { "CS_uncle" } }, { "HOSEA", new[] { "CS_hoseamatthews" } },
            { "MICAH", new[] { "CS_micahbell", "CS_micah" } }, { "MICAH_BELL", new[] { "CS_micahbell", "CS_micah" } },
            { "CHARLES", new[] { "CS_charlessmith" } }, { "CHARLES_SMITH", new[] { "CS_charlessmith" } },
            { "SEAN", new[] { "CS_sean" } }, { "LENNY", new[] { "CS_lenny" } }, { "ABIGAIL", new[] { "CS_abigailroberts" } },
            { "KIERAN", new[] { "CS_kieran" } }, { "JACK", new[] { "CS_jackmarston", "CS_jackmarston_teen" } },
            { "TEEN_JACK", new[] { "CS_jackmarston_teen" } }, { "MARYBETH", new[] { "CS_marybeth" } }, { "MOLLY", new[] { "CS_mollyoshea" } },
            { "PEARSON", new[] { "CS_mrpearson" } }, { "STRAUSS", new[] { "CS_leostrauss" } },
            { "GRIMSHAW", new[] { "CS_susangrimshaw" } }, { "SUSAN", new[] { "CS_susangrimshaw" } }, { "KAREN", new[] { "CS_karen" } },
            { "SWANSON", new[] { "CS_revswanson" } }, { "TILLY", new[] { "CS_tilly" } }, { "TILL", new[] { "CS_tilly" } },
            { "TRELAWNY", new[] { "CS_josiahtrelawny" } }, { "SADIE", new[] { "CS_mrsadler" } }, { "SADIE_ADLER", new[] { "CS_mrsadler" } },
            { "CLEET", new[] { "CS_cleet" } }, { "JOE", new[] { "CS_joe" } }, { "EAGLEFLIES", new[] { "CS_eagleflies" } },
            { "EAGLE_FLIES", new[] { "CS_eagleflies" } }, { "RAINS_FALL", new[] { "CS_rainsfall" } }, { "PAYTAH", new[] { "CS_paytah" } },
            { "HERCULE", new[] { "CS_hercule" } }, { "MONROE", new[] { "CS_captainmonroe" } }, { "LEON", new[] { "CS_leon" } },
            { "FAVOURS", new[] { "CS_colfavours" } }, { "BRONTE", new[] { "CS_bronte" } }, { "CORNWALL", new[] { "CS_leviticuscornwall" } },
            { "COLM_ODRISCOLL", new[] { "CS_colmodriscoll" } }, { "CATHERINE", new[] { "CS_catherinebraithwaite" } },
            { "GARETH_BW", new[] { "CS_garethbraithwaite" } }, { "LEVI_SIMON", new[] { "CS_levisimon" } }, { "LEVI", new[] { "CS_levisimon" } },
            { "JAMIE", new[] { "CS_jamie" } }, { "LEMIEUX", new[] { "CS_henrilemiux" } }, { "BAPTISTE", new[] { "CS_baptiste" } },
            { "TAVISH_GRAY", new[] { "CS_tavishgray" } }, { "SHERIFF_GRAY", new[] { "CS_leighgray" } }, { "MILTON", new[] { "CS_andrewmilton" } },
            { "ROSS", new[] { "CS_edgarross" } }, { "ARCHIE_DOWNES", new[] { "CS_archiedown" } }, { "EDITH_DOWNES", new[] { "CS_edithdown" } },
            { "DUNCAN_GEDDES", new[] { "CS_duncangeddes" } }, { "HECTOR_FELLOWES", new[] { "CS_hectorfellowes" } },
            { "ANTHONY_FOREMAN", new[] { "CS_antonyforemen" } }, { "CRAWLEY", new[] { "CS_hobartcrawley" } }, { "CLAY", new[] { "CS_clay" } },
            { "LARAMIE_LEADER", new[] { "CS_laramie" } }, { "LUCA", new[] { "CS_lucanapoli" } }, { "PIERRE", new[] { "CS_frenchartist" } },
        };

        /// <summary>Names every mission may add its people under: the gang and the player's two characters.</summary>
        public static readonly string[] Gang =
        {
            "ARTHUR", "JOHN", "DUTCH", "BILL", "JAVIER", "UNCLE", "HOSEA", "MICAH", "MICAH_BELL", "CHARLES", "CHARLES_SMITH", "SEAN",
            "LENNY", "ABIGAIL", "KIERAN", "JACK", "TEEN_JACK", "MARYBETH", "MOLLY", "PEARSON", "STRAUSS", "GRIMSHAW", "SUSAN", "KAREN",
            "SWANSON", "TILLY", "TRELAWNY", "SADIE", "SADIE_ADLER", "CLEET", "JOE", "EAGLEFLIES", "EAGLE_FLIES",
        };

        static Dictionary<string, (string[] roots, string[] speakers)> _all;

        public static Dictionary<string, (string[] roots, string[] speakers)> Parse(IEnumerable<string> lines)
        {
            var all = new Dictionary<string, (string[], string[])>(StringComparer.OrdinalIgnoreCase);
            foreach (var l in lines)
            {
                var f = l.Split('|');
                if (f.Length != 3 || f[0].Length == 0) continue;
                all[f[0]] = (Unpack(f[1]), f[2].Split(new[] { ',' }, StringSplitOptions.RemoveEmptyEntries));
            }
            return all;
        }

        public static string[] Unpack(string packed)
        {
            var list = new List<string>();
            string prefix = "";
            foreach (var t in packed.Split(new[] { ',' }, StringSplitOptions.RemoveEmptyEntries))
            {
                string n = t[0] == '~' ? prefix + t.Substring(1) : t;
                int us = n.IndexOf('_');
                prefix = us > 0 ? n.Substring(0, us + 1) : "";
                list.Add(n);
            }
            return list.ToArray();
        }

        static (string[] roots, string[] speakers) Of(string mission)
        {
            if (_all == null) _all = Parse(ConversationData.Lines);
            return mission != null && _all.TryGetValue(mission, out var e) ? e : (new string[0], new string[0]);
        }

        /// <summary>The conversation names a story mission may use (empty for anything else).</summary>
        public static string[] Roots(string mission) => Of(mission).roots;

        /// <summary>Everyone a guest adds to the host's conversation: the host's character first, then the mission's
        /// own speaker names, then the gang. A speaker missing from a conversation silences their lines or keeps it
        /// from starting (mudtown3's roadside stranger, MUD3_EventPed); one ped added under many names voices them all,
        /// so more is safer. The mission's own names go before the gang so the cap never drops them.</summary>
        public static List<string> Cast(string mission, string player)
        {
            var cast = new List<string>();
            var seen = new HashSet<string>(StringComparer.OrdinalIgnoreCase);
            foreach (var n in new[] { player }.Concat(Of(mission).speakers).Concat(Gang))
                if (!string.IsNullOrEmpty(n) && cast.Count < MaxCast && seen.Add(n)) cast.Add(n);
            return cast;
        }

        /// <summary>The models a copy voicing this speaker can have; empty when we don't know (the stand-in voices them).</summary>
        public static string[] ModelsOf(string speaker) => speaker != null && Models.TryGetValue(speaker, out var m) ? m : new string[0];

        /// <summary>The host's character's speaker name, from the host's player model.</summary>
        public static string PlayerName(bool john) => john ? "JOHN" : "ARTHUR";

        /// <summary>Host: what the tracked conversation is doing. Paused: the mission paused it (it isn't playing but
        /// still has a line); ended: gone, or no line and not playing.</summary>
        public static (bool ended, bool paused) State(bool created, bool playing, int line)
        {
            if (!created) return (true, false);
            if (playing) return (false, false);
            return line >= 0 ? (false, true) : (true, false);
        }

        /// <summary>Guest: lines to skip once our copy starts so it catches up with the host's (a guest who joins late).</summary>
        public static int Skip(int hostLine, int ourLine) => hostLine > ourLine && ourLine >= 0 ? Math.Min(hostLine - ourLine, 50) : 0;
    }
}
