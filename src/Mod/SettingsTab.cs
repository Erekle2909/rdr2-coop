// F10 > Settings (from upstream 0.9.0-beta.8.13 and 0.9.1-beta.1, by BigCheeseThe3st): the everyday settings of
// scripts\RDR2Coop.ini as menu rows (no password row: hosting asks for one each time, and [Coop] Password is the
// last joined game's). Enter flips an on/off row (the menu stays open) or asks for a text; each change is written to
// the ini at once (Ini.Set: only that section's line, comments kept) and the on/off ones take effect straight away.
// Name and hosting settings are read when you next join or host; the update ones when the game next starts.
// Settings that touch story saves (HostWorld, OwnMissionsAsGuest), the testing ones and Public/ListServer (this fork
// has no default room list) stay in the file only. The fork's own switches are here too: FriendlyFire, HolePunch,
// AutoUpdate, Campfires, MissionDialogue, MissionObjectives.
using System;
using System.Collections.Generic;
using RDR2Coop.Net;

namespace RDR2Coop.Mod
{
    static class SettingsTab
    {
        const string NextGame = " Takes effect when you next host or join.", NextStart = " Takes effect the next time the game starts.";

        sealed class Toggle
        {
            public string Section, Key, Label, Help, When; public bool Default;
        }

        static readonly Toggle[] Toggles =
        {
            T("Coop", "PreferHost", "Prefer to host the story", "Your story, missions and enRage world are the shared ones whenever you're in the game.", false, NextGame),
            T("Coop", "UPnP", "Ask my router to open the port", "When you host: asks your router for UDP 27460. Friends can join without it anyway (through your router, hole punching or a relay).", true, NextGame),
            T("Coop", "HolePunch", "Hole punching", "When you host behind CGNAT or two routers: opens the way to friends directly (public STUN).", true, NextGame),
            T("Coop", "AutoUpdate", "Install updates by themselves", "A new signed release installs itself and loads on the next start (you can roll back from More). Off: offered in F10 twice > Update.", true, NextStart),
            T("Gameplay", "SharedSlowMotion", "Shared slow motion", "When one player's game slows (Dead Eye and the like), everyone's slows with it. The weapon wheel and satchel stay at normal speed.", true, null),
            T("Gameplay", "NoSlowMotion", "No slow motion (when not shared)", "Only while shared slow motion is off: Dead Eye, the weapon wheel and the like run at normal speed.", true, null),
            T("Gameplay", "HostPauseForAll", "A pause pauses everyone", "When any player opens the pause menu, every player's game pauses too (\"<name> paused the game\").", true, null),
            T("Gameplay", "FriendlyFire", "Friendly fire", "Partners can shoot and hurt each other (both players need it on).", false, null),
            T("Gameplay", "Markers", "Host's mission markers on my map", "Where the host's story missions start.", true, null),
            T("Gameplay", "MissionSteps", "Call the host to a mission marker", "In a mission party, a guest at a marker can call the host over.", true, null),
            T("Gameplay", "MissionLeash", "Keep guests near in missions", "In the host's story missions, guests can't go more than about 200 m from the host. Set it on the host.", true, null),
            T("Gameplay", "ReadyCheck", "Ready check before missions", "When you host and get near one of your mission markers, guests are asked if they're coming. You can start anyway.", true, null),
            T("Gameplay", "Cutscenes", "See the host's cutscenes", "In a mission party, guests see the host's story cutscenes (Off: a black screen while the host watches).", true, null),
            T("Gameplay", "MissionDialogue", "Hear the host's mission dialogue", "In a mission party, guests hear the talk on the way and during the mission.", true, null),
            T("Gameplay", "Explosions", "Shared explosions and fire", "Dynamite and fire reach everyone's game.", true, null),
            T("Gameplay", "Campfires", "Shared campfires", "Wilderness campfires a player sets up show for partners.", true, null),
            T("Gameplay", "Brawling", "Shared fist fights", "An NPC fighting a player fights them in every game.", true, null),
            T("Gameplay", "Lasso", "Shared lasso", "A lassoed NPC shows on the rope in every game.", true, null),
            T("Gameplay", "Talk", "Shared NPC talk", "Greeting, antagonizing or defusing an NPC reaches the real one.", true, null),
            T("Gameplay", "Law", "Crimes count for who did them", "The law goes after the player who did it.", true, null),
            T("Gameplay", "Doors", "Shared doors", "Doors and broken things match.", true, null),
            T("Gameplay", "Trains", "Shared trains", "Trains players drive, and ones the mod didn't know.", true, null),
            T("Gameplay", "MiniGames", "Step back for mini-games", "Co-op stands back while you play poker, fish, bathe and the like.", true, null),
            T("Visuals", "Names", "Names over players", "Your partners' names over their heads.", true, null),
            T("Visuals", "Aiming", "Partners' aiming and shots", "They raise their gun, and you see and hear their shots.", true, null),
            T("Visuals", "Horses", "Partners' horses stay put", "Their horse stays where they leave it.", true, null),
            T("Visuals", "Stance", "Partners' stance", "Crouching, jumping, climbing, swimming, falling, and being drunk.", true, null),
            T("Visuals", "MissionCard", "Mission complete card", "When the host's story mission is completed, everyone in the mission party sees the time, the money and the kills.", true, null),
            T("Visuals", "Carrying", "What partners carry", "Bodies, hogtied people, pelts and carcasses.", true, null),
            T("Visuals", "Wear", "Partners' wet or dirty clothes", "Wet, dirty or bloody clothes.", true, null),
            T("Visuals", "Emotes", "Partners sitting and leaning", "Benches, chairs, rails, campfires and bedrolls.", true, null),
            T("Convenience", "Chat", "Text chat", "In-game text chat.", true, null),
            T("Convenience", "Waypoint", "Partners' waypoints", "Your partners' map waypoints show on your map.", true, null),
            T("Convenience", "MissionObjectives", "Host's mission objectives on my map", "In a mission party, where the host's mission sends you, with a route to the nearest.", true, null),
            T("Convenience", "PartyList", "Party list", "Who's in the session, their health, who's down, how far away.", true, null),
            T("Convenience", "RideDouble", "Ride double", "Sit behind a partner on their horse.", true, null),
            T("Convenience", "Ping", "Pings", "A 'look here' marker your partners see for 12 s.", true, null),
            T("Convenience", "GiveMoney", "Give money", "Hand a partner some of your cash.", true, null),
            T("Convenience", "Scoreboard", "Scoreboard", "The session's kills, downs, wins and winnings.", true, null),
            T("Convenience", "Spectate", "Watch a partner when down", "Watch a partner while you're down or dead.", true, null),
            T("Convenience", "EmoteMenu", "Emotes (wave, tip hat...)", "The mod's emotes. Off: you don't see your partners' either.", true, null),
        };

        static Toggle T(string s, string k, string l, string h, bool d, string when) => new Toggle { Section = s, Key = k, Label = l, Help = h, Default = d, When = when };

        static string _path;
        static Ini _ini = Ini.Parse("");
        static Action<Ini> _apply;

        public const int NameChars = 24, RoomChars = 40;

        /// <summary>Adds the rows. apply: re-reads the on/off settings into the mod (CoopScript's Visuals/Sync/Extras/Games.Load).</summary>
        public static void Register(string iniPath, Action<Ini> apply)
        {
            _path = iniPath; _apply = apply; _ini = Ini.Load(iniPath);
            Text("Coop", "Name", "Your name", NameChars, () => "Shown to the other players." + NextGame);
            Text("Coop", "RoomName", "Your game's name", RoomChars, () => "When you host: its name in the Games tab (empty = \"<your name>'s game\")." + NextGame);
            foreach (var t in Toggles)
            {
                var row = t;
                ServerBrowser.Extras.Add(new MenuExtra(() => row.Label + ": " + (On(row) ? "On" : "Off"), () => Flip(row), MenuExtra.Settings,
                    () => row.Help + (row.When ?? ""), keepOpen: true));
            }
        }

        static void Text(string section, string key, string label, int max, Func<string> help)
        {
            ServerBrowser.Extras.Add(new MenuExtra(() =>
            {
                string v = _ini.Get(section, key, "");
                return label + ": " + (v.Length == 0 ? "(none)" : v);
            }, () => PickList.AskFor(label, "Type it, then Enter (Esc keeps the old one)", false, max, v =>
            {
                if (v == null) return;
                v = Clean(v, max);
                if (key == "Name" && v.Length == 0) { CoopScript.Say("A name can't be empty."); return; }
                if (Save(section, key, v)) CoopScript.Say(label + ": " + (v.Length == 0 ? "(none)" : v) + ".");
            }), MenuExtra.Settings, help));
        }

        /// <summary>One line, trimmed, no ini-breaking characters, at most max characters.</summary>
        public static string Clean(string v, int max)
        {
            var s = new System.Text.StringBuilder();
            foreach (char c in v ?? "") if (c >= ' ' && c != '\u007f') s.Append(c);
            string r = s.ToString().Trim();
            return r.Length > max ? r.Substring(0, max).Trim() : r;
        }

        static bool On(Toggle t) => IsOn(_ini.Get(t.Section, t.Key, ""), t.Default);

        /// <summary>Read the way the mod reads it: empty = the default; a default-on setting is off only for "No...",
        /// a default-off one is on only for "Yes...".</summary>
        public static bool IsOn(string v, bool fallback)
        {
            v = (v ?? "").Trim();
            if (v.Length == 0) return fallback;
            return fallback ? !v.StartsWith("n", StringComparison.OrdinalIgnoreCase) : v.StartsWith("y", StringComparison.OrdinalIgnoreCase);
        }

        static void Flip(Toggle t)
        {
            bool now = !On(t);
            if (Save(t.Section, t.Key, now ? "Yes" : "No")) CoopScript.Log($"settings: {t.Section} {t.Key} = {(now ? "Yes" : "No")} (F10 > Settings)");
        }

        /// <summary>Writes one setting and applies the file again (false: couldn't, and the player was told).
        /// Before Register (no file yet) nothing is written.</summary>
        public static bool Save(string section, string key, string value)
        {
            if (_path == null) return false;
            try
            {
                Ini.Set(_path, section, new Dictionary<string, string> { { key, value } });
                _ini = Ini.Load(_path);
                _apply?.Invoke(_ini);
                return true;
            }
            catch (Exception e)
            {
                CoopScript.Log("settings: couldn't save " + key + " (" + e.Message + ")");
                CoopScript.Say("Couldn't save the setting: " + e.Message);
                return false;
            }
        }
    }
}
