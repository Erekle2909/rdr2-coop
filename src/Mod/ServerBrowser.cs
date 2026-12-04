// The in-game server browser (the status key twice, F10 F10, by default): co-op servers on this network
// and rooms listed online, picked with the arrow keys; Enter asks for the
// room's password with the game's own keyboard. Searching runs on a
// background thread; drawing and the keyboard run from the game's tick. F narrows the list to
// names containing what you type (the author: "let's add a search box for the server browser").
// Features add their own rows (0.9.0): ServerBrowser.Extras, one MenuExtra each, registered in CoopScript.Start;
// a row whose label comes back null is hidden for now (e.g. "Join the poker table" when there is none).
using System;
using System.Collections.Generic;
using System.Drawing;
using System.Linq;
using System.Threading;
using System.Windows.Forms;
using RDR2.Native;
using RDR2.UI;
using RDR2Coop.Net;

namespace RDR2Coop.Mod
{
    // A row a feature adds to the co-op menu: its label now (null = not shown) and what Enter does (the menu closes first).
    sealed class MenuExtra
    {
        public const string PlayTogether = "Play together", More = "More", Settings = "Settings";
        public readonly Func<string> Label;
        public readonly Action Act;
        public readonly string Section;   // the tab it's listed under
        public readonly Func<string> Help;  // what it does, for the menu's details panel (null: the label says it)
        public readonly bool KeepOpen;   // true: Enter runs it and the menu stays open (a setting toggled in place)
        public MenuExtra(Func<string> label, Action act, string section = PlayTogether, Func<string> help = null, bool keepOpen = false) { Label = label; Act = act; Section = section; Help = help; KeepOpen = keepOpen; }
    }

    sealed class ServerBrowser
    {
        public static readonly List<MenuExtra> Extras = new List<MenuExtra>();
        public static Func<string> Status;   // one line under the title: connected or not, who's here, whose world this is
        const string Session = "Session", Games = "Games";

        enum Mode { Closed, List, Password, Search }
        const int KeyboardPassword = 2;   // KTEXTTYPE_PASSWORD
        const int KeyboardText = 0;       // KTEXTTYPE_DEFAULT
        const int SearchChars = 64;   // room names, or an address like name.ply.gg:12345

        readonly string _listServer;          // empty: online list off
        readonly Func<Room, bool> _isOwn;     // our own built-in server, left out
        readonly Func<bool> _canHost;         // not running our own server: offer to
        readonly Func<string> _hostPassword;  // our own room's password, offered again
        readonly Func<string> _partyLabel;    // the mission party row's text, null when we don't host
        readonly Func<string> _updateLabel;   // the update row's text, null when there is none
        readonly Action _update;
        readonly Action _toggleParty;
        readonly Keys _closeKey;
        Mode _mode;
        volatile List<Room> _rooms;
        volatile string _message;
        int _selected;
        int _tab;   // index into Tabs
        string _filter = "";
        Room _picked;
        string _passwordNote;   // why the password box opened again, shown on it
        long _keyboardSince;

        public ServerBrowser(string listServer, Func<Room, bool> isOwn, Func<bool> canHost, Func<string> hostPassword,
                             Func<string> partyLabel, Action toggleParty, Keys closeKey, Func<string> updateLabel, Action update)
        {
            _partyLabel = partyLabel;
            _updateLabel = updateLabel;
            _update = update;
            _toggleParty = toggleParty;
            _closeKey = closeKey;
            _listServer = listServer ?? "";
            _isOwn = isOwn;
            _canHost = canHost;
            _hostPassword = hostPassword;
        }

        public bool IsOpen => _mode != Mode.Closed;

        public void Toggle()
        {
            if (IsOpen) { Close(); return; }
            _mode = Mode.List;
            _filter = "";
            _tab = 0;
            SidePanel.Play(SidePanel.Sound.Open);
            Refresh();
        }

        void Close()
        {
            if (_mode == Mode.Password || _mode == Mode.Search) MISC.CANCEL_ONSCREEN_KEYBOARD();
            _mode = Mode.Closed;
        }

        static string SafeLabel(Func<string> get, string what, ref int errors)
        {
            try { return get(); }
            catch (Exception e) { errors++; CoopScript.Log($"menu row ({what}): {e.GetType().Name}: {e.Message}"); return null; }
        }

        void Refresh()
        {
            // The menu rows (decided here, on the game's thread) show at once; servers once found.
            var actions = new List<Room>();
            int errors = 0;
            if (SafeLabel(_updateLabel, "update", ref errors) != null) actions.Add(new Room { Name = "Update", Version = Protocol.Version, Max = 4, Update = true });
            if (SafeLabel(_partyLabel, "party", ref errors) != null) actions.Add(new Room { Name = "Mission party", Version = Protocol.Version, Max = 4, Party = true });
            try { if (_canHost()) actions.Add(new Room { Name = "Host your own game here", Version = Protocol.Version, Max = 4, HostHere = true }); }
            catch (Exception e) { errors++; CoopScript.Log($"menu row (host): {e.GetType().Name}: {e.Message}"); }
            foreach (var section in new[] { MenuExtra.PlayTogether, MenuExtra.Settings, MenuExtra.More })   // grouped under their headings
                for (int i = 0; i < Extras.Count; i++)
                {
                    if (Extras[i].Section != section) continue;
                    string label = SafeLabel(Extras[i].Label, $"extra {i}", ref errors);
                    if (label != null) actions.Add(new Room { Name = label, Version = Protocol.Version, Max = 4, Extra = i });
                }
            _rooms = actions;
            _message = "Searching for games...";
            _selected = FirstIn(_tab);
            CoopScript.Log($"menu: opened ({actions.Count} rows, {errors} error(s), filter '{_filter}')");
            new Thread(() =>
            {
                var rooms = new List<Room>();
                string note = null;
                try { rooms.AddRange(RoomList.QueryLan(ServerLink.DefaultPort)); } catch (Exception e) { CoopScript.Log("browser LAN: " + e.Message); }
                if (_listServer.Length > 0)
                {
                    try { rooms.AddRange(RoomList.FetchOnline(_listServer).Where(r => r != null)); }
                    catch (Exception e) { note = "Online list unavailable: " + e.Message; CoopScript.Log("browser online: " + e.Message); }
                }
                else note = "Online list is off (ListServer= in RDR2Coop.ini).";
                rooms = rooms.Where(r => !_isOwn(r)).ToList();
                _message = note ?? (rooms.Count == 0 ? "No games found. R looks again." : null);
                _rooms = actions.Concat(rooms).ToList();
            }) { IsBackground = true, Name = "RDR2Coop.Browser" }.Start();
        }

        // Every feature row's label now, once after a setting changes: the same setting can sit on another tab
        // (friendly fire is in Settings and on Session), whose row kept the text copied when the menu opened.
        // Not read while drawing: the contest row also records what it said, so a stale one can't quit a contest.
        void RefreshLabels()
        {
            var rooms = _rooms;
            if (rooms == null) return;
            int errors = 0, before = 0;
            for (int i = rooms.Count - 1; i >= 0; i--)
            {
                var r = rooms[i];
                if (r.Extra < 0 || r.Extra >= Extras.Count) continue;
                string label = SafeLabel(Extras[r.Extra].Label, $"extra {r.Extra}", ref errors);
                if (label != null) { r.Name = label; continue; }
                // Its feature is gone for now (disconnected, nothing to act on): a row keeping the old words could
                // run something else, so take it out like a reopened menu would.
                rooms.RemoveAt(i);
                if (i < _selected) before++;
            }
            _selected = rooms.Count == 0 || _selected < 0 ? -1 : Math.Min(_selected - before, rooms.Count - 1);
        }

        // True when the key was for the browser (the game shouldn't act on it).
        public bool OnKey(Keys key)
        {
            if (_mode != Mode.List) return _mode == Mode.Password || _mode == Mode.Search;
            var rooms = Shown();
            switch (key)
            {
                case Keys.Up: Step(-1); SidePanel.Play(SidePanel.Sound.Up); return true;
                case Keys.Down: Step(1); SidePanel.Play(SidePanel.Sound.Down); return true;
                case Keys.Left: case Keys.Q: SwitchTab(-1); SidePanel.Play(SidePanel.Sound.TabLeft); return true;
                case Keys.Right: case Keys.E: case Keys.Tab: SwitchTab(1); SidePanel.Play(SidePanel.Sound.TabRight); return true;
                case Keys.R: Refresh(); return true;
                case Keys.F:
                    _mode = Mode.Search;
                    _keyboardSince = Environment.TickCount;
                    MISC.DISPLAY_ONSCREEN_KEYBOARD(KeyboardText, "", "", "", "", "", "", SearchChars + 1);   // + 1 like ScriptHookRDR2DotNet's GetUserInput
                    return true;
                case Keys.Escape: SidePanel.Play(SidePanel.Sound.Back); Close(); return true;
                case Keys.Enter:
                    SidePanel.Play(SidePanel.Sound.Select);
                    if (rooms == null || _selected < 0 || _selected >= rooms.Count || SectionOf(rooms[_selected]) != Tabs[_tab]) return true;
                    var room = rooms[_selected];
                    if (room.Party) { Close(); RunAction(_toggleParty, "party"); return true; }
                    if (room.Extra >= 0 && room.Extra < Extras.Count && Extras[room.Extra].KeepOpen)
                    {
                        // A setting: it changes in place, so the menu stays open and the rows read the new value.
                        RunAction(Extras[room.Extra].Act, $"extra {room.Extra}");
                        RefreshLabels();
                        return true;
                    }
                    if (room.Extra >= 0) { Close(); if (room.Extra < Extras.Count) RunAction(Extras[room.Extra].Act, $"extra {room.Extra}"); return true; }
                    if (room.Update) { RunAction(_update, "update"); return true; }
                    if (!room.HostHere && room.Version != Protocol.Version) { _message = $"'{room.Name}' runs another co-op version (protocol {room.Version}, yours {Protocol.Version})."; return true; }
                    if (!room.HostHere && room.Players >= room.Max) { _message = $"'{room.Name}' is full."; return true; }
                    _picked = room;
                    _passwordNote = null;
                    _mode = Mode.Password;
                    _keyboardSince = Environment.TickCount;
                    // Empty, never prefilled: a hidden prefilled password got typed in a second time.
                    MISC.DISPLAY_ONSCREEN_KEYBOARD(KeyboardPassword, "", "", "", "", "", "", 64);
                    return true;
            }
            return false;
        }

        // Every tick while open. A room to join (and its password) once picked, else null.
        public Room Tick(string fallbackPassword, out string password)
        {
            password = null;
            if (_mode == Mode.List)
            {
                PAD.DISABLE_ALL_CONTROL_ACTIONS(0);
                Draw();
                return null;
            }
            if (_mode == Mode.Search) { TickSearch(); return null; }
            if (_mode != Mode.Password) return null;
            // The game's keyboard only shows built-in text as its title: ours goes above it.
            DrawLines(new List<(string, Color)>
            {
                _picked.HostHere ? ("Password for your game", Color.FromArgb(255, 200, 40, 40))
                                 : ($"Room password for '{_picked.Name}'", Color.FromArgb(255, 200, 40, 40)),
                (_picked.HostHere ? (string.IsNullOrEmpty(_hostPassword()) ? "Type one (tell your friends), then Enter (Esc goes back)"
                                                                           : "Enter keeps your saved one, or type a new one (Esc goes back)")
                                  : _passwordNote ?? "Type it, then Enter to join (Esc goes back to the list)", Color.White),
            });
            int status = MISC.UPDATE_ONSCREEN_KEYBOARD();
            if (status == 1)
            {
                password = MISC.GET_ONSCREEN_KEYBOARD_RESULT() ?? "";
                if (!_picked.HostHere && IsAddressAgain(password, _picked))
                {
                    // The address typed a second time: the box asks for the room's password, not where the room is.
                    _passwordNote = "That was the address again: now type the room's PASSWORD (ask the host), then Enter";
                    password = null;
                    _keyboardSince = Environment.TickCount;
                    MISC.DISPLAY_ONSCREEN_KEYBOARD(KeyboardPassword, "", "", "", "", "", "", 64);
                    return null;
                }
                _mode = Mode.Closed;
                return _picked;
            }
            if (status == 2) { _mode = Mode.List; return null; }   // cancelled
            if (status == 3 && Environment.TickCount - _keyboardSince > 1000)
            {
                // The game's keyboard didn't open: use the password from the settings file.
                CoopScript.Log("browser: on-screen keyboard unavailable, using the ini password");
                password = fallbackPassword;
                _mode = Mode.Closed;
                return _picked;
            }
            return null;
        }

        internal static bool IsAddressAgain(string typed, Room picked) =>
            JoinAddress.TrySplit(typed, picked.Port, out string h, out _) && string.Equals(h, picked.Address, StringComparison.OrdinalIgnoreCase);

        // The search keyboard: what's typed becomes the filter (empty shows everything again).
        void TickSearch()
        {
            DrawLines(new List<(string, Color)>
            {
                ("Find a game by name, or join by address", Color.FromArgb(255, 200, 40, 40)),
                ("Type part of its name, or the address the host gave you (like name.ply.gg:12345 or 100.x.y.z), then Enter (Esc goes back)", Color.White),
            });
            int status = MISC.UPDATE_ONSCREEN_KEYBOARD();
            if (status == 1)
            {
                string typed = RoomList.CleanSearch(MISC.GET_ONSCREEN_KEYBOARD_RESULT(), SearchChars);
                if (JoinAddress.IsBareNumber(typed))
                {
                    // Players typed "27460", "1111" or a Playit port alone, and it was called as an address for minutes.
                    CoopScript.Log("browser: typed only a number: " + typed);
                    CoopScript.Say(JoinAddress.BareNumberNote(typed));
                    typed = "";
                }
                if (JoinAddress.LooksLikeAddress(typed) && JoinAddress.TrySplit(typed, ServerLink.DefaultPort, out string host, out int port))
                {
                    // An address (Playit, Tailscale, port forwarding): straight to its password, no list needed.
                    _picked = new Room { Name = JoinAddress.Format(host, port), Address = host, Port = port, Version = Protocol.Version, Max = 99 };
                    CoopScript.Log("browser: joining by address " + _picked.Name);
                    _passwordNote = null;
                    _mode = Mode.Password;
                    _keyboardSince = Environment.TickCount;
                    MISC.DISPLAY_ONSCREEN_KEYBOARD(KeyboardPassword, "", "", "", "", "", "", 64);
                    return;
                }
                _filter = typed;
                _tab = Array.IndexOf(Tabs, Games);   // a search is for games
                _selected = FirstIn(_tab);
                _mode = Mode.List;
            }
            else if (status == 2) _mode = Mode.List;   // cancelled: the filter stays as it was
            else if (status == 3 && Environment.TickCount - _keyboardSince > 1000) { _message = "The game's keyboard didn't open."; _mode = Mode.List; }
        }

        List<Room> Shown() => RoomList.Filter(_rooms ?? new List<Room>(), _filter);

        // The menu's tabs, left to right; each row sits in the one SectionOf names.
        // (27 Oct: no "Play together" tab: the mod's own mini-games are gone from the menu; future ones are the game's own,
        // like its poker. Rows that still say PlayTogether, the partner actions, are listed under Session.)
        static readonly string[] Tabs = { Session, Games, MenuExtra.Settings, MenuExtra.More };

        static string SectionOf(Room r) => r.Update || r.Party || r.HostHere ? Session
            : r.Extra >= 0 && r.Extra < Extras.Count ? (Extras[r.Extra].Section == MenuExtra.PlayTogether ? Session : Extras[r.Extra].Section) : Games;

        // rooms: the list the caller draws from (the server search swaps _rooms from its own thread: a list read again
        // here could be shorter, and drawing it threw "index out of range", a tester's game 30 Oct).
        List<int> RowsIn(int tab, List<Room> rooms = null)
        {
            rooms = rooms ?? Shown();
            var rows = new List<int>();
            for (int i = 0; i < rooms.Count; i++) if (SectionOf(rooms[i]) == Tabs[tab]) rows.Add(i);
            return rows;
        }

        int FirstIn(int tab) { var rows = RowsIn(tab); return rows.Count > 0 ? rows[0] : -1; }

        void Step(int by)
        {
            var rows = RowsIn(_tab);
            if (rows.Count == 0) { _selected = -1; return; }
            int at = rows.IndexOf(_selected);
            _selected = rows[at < 0 ? 0 : (at + by + rows.Count) % rows.Count];
        }

        void SwitchTab(int by)
        {
            _tab = (_tab + by + Tabs.Length) % Tabs.Length;
            _selected = FirstIn(_tab);
        }

        // The list is drawn by src/Mod/SidePanel.cs: a 400 px panel against the left edge, in the game's own
        // materials (its ink brush, header plaque, selection box and arrows, title and body fonts).


        static void RunAction(Action act, string what)
        {
            try { act?.Invoke(); }
            catch (Exception e) { CoopScript.Log($"menu action ({what}): {e.GetType().Name}: {e.Message}"); }
        }

        void Draw()
        {
            try { DrawList(); }
            catch (Exception e) { CoopScript.Log($"menu draw: {e.GetType().Name}: {e.Message}"); Close(); }
        }

        void DrawList()
        {
            var rooms = Shown();
            SidePanel.Begin();
            try
            {
                SidePanel.Header("Co-op");
                string line = null;
                try { line = Status?.Invoke(); } catch (Exception e) { CoopScript.Log("menu status: " + e.Message); }
                SidePanel.Status(line);
                SidePanel.Tabs(Tabs, _tab);

                var rows = RowsIn(_tab, rooms);
                if (Tabs[_tab] == Games)
                {
                    if (_filter.Length > 0) SidePanel.Note($"Showing names with \"{_filter}\". Press F to change it.");
                    if (_message != null) SidePanel.Note(_message);
                }
                if (rows.Count == 0 && _filter.Length == 0 && _message == null)
                    SidePanel.Note(Tabs[_tab] == Session ? "Nothing to do here right now." : "Nothing here yet.");

                int at = Math.Max(0, rows.IndexOf(_selected));
                var (first, last) = SidePanel.BeginList(at, rows.Count);
                for (int k = first; k < last; k++)
                {
                    var r = rooms[rows[k]];
                    bool chosen = rows[k] == _selected;
                    var (name, value) = Label(r);
                    bool? tick = Tabs[_tab] == MenuExtra.Settings ? Tick(r, value) : null;
                    SidePanel.Row(name, value, chosen ? SidePanel.RowState.Chosen : State(r), tick);
                }

                // What the chosen row does: the chosen row is always in the window, so it is in the list above it.
                if (_selected >= 0 && _selected < rooms.Count && SectionOf(rooms[_selected]) == Tabs[_tab])
                {
                    var (title, body) = Details(rooms[_selected]);
                    SidePanel.Details(title, body);
                }

                var keys = new List<(string what, string key)> { ("Select", "ENTER") };
                if (Tabs[_tab] == Games) { keys.Add(("Find a game", "F")); keys.Add(("Look again", "R")); }
                keys.Add(("Close", _closeKey.ToString()));
                SidePanel.Footer(keys, BuildInfo.Version + " - enzoCayetano fork");
            }
            finally { SidePanel.End(); }
        }

        // A row's name and its value: settings read "label: value", servers "name" and "players/max".
        (string name, string value) Label(Room r)
        {
            int unused = 0;
            if (r.Update) return ("Update", null);
            if (r.Party) return (SafeLabel(_partyLabel, "party", ref unused) ?? "Mission party (host only)", null);
            if (r.HostHere) return ("Host your own game here", null);
            string name = r.Name ?? "";
            if (r.Extra >= 0 && r.Extra < Extras.Count)
            {
                if (Tabs[_tab] != MenuExtra.Settings) return (name, null);
                var (label, value) = MenuLayout.Split(name);
                return (label, value);
            }
            return (name, $"{r.Players}/{r.Max}");
        }

        // A settings row that stays open when entered is an on/off setting: show its value as a tick box.
        static bool? Tick(Room r, string value)
        {
            if (r.Extra < 0 || r.Extra >= Extras.Count || !Extras[r.Extra].KeepOpen) return null;
            return MenuLayout.Toggle(value);
        }

        static SidePanel.RowState State(Room r)
        {
            if (r.Update) return SidePanel.RowState.Alert;
            if (r.Extra >= 0 || r.Party || r.HostHere) return SidePanel.RowState.Normal;
            return r.Version != Protocol.Version || r.Players >= r.Max ? SidePanel.RowState.Off : SidePanel.RowState.Normal;
        }

        // The chosen row's title and what it does.
        // A row's name as a heading: before any ": state" or "(note)". SidePanel.Details cuts it to the panel.
        static string Short(string name)
        {
            name = name ?? "";
            int cut = name.IndexOfAny(new[] { ':', '(' });
            return (cut > 0 ? name.Substring(0, cut) : name).Trim();
        }

        (string title, string body) Details(Room r)
        {
            if (r.Update) return ("Update", "Downloads the new version (only ones signed by the mod), keeps your settings, and loads it for you.");
            if (r.Party) return ("Mission party", "When you start a story mission, your partners are asked to join it and come along. Only the host can switch this. Enter switches it on or off.");
            if (r.HostHere) return ("Host here", "Start your own co-op game on this PC: your story, your world. Friends join you from their co-op menu (give them the password).");
            if (r.Extra >= 0 && r.Extra < Extras.Count)
            {
                string help = null;
                try { help = Extras[r.Extra].Help?.Invoke(); } catch (Exception e) { CoopScript.Log("menu help: " + e.Message); }
                return (Short(r.Name), help ?? r.Name);
            }
            string where = r.Lan ? "on your home network" : "online";
            string can = r.Version != Protocol.Version ? $"It runs another co-op version (protocol {r.Version}, yours {Protocol.Version}): you can't join it."
                       : r.Players >= r.Max ? "It's full right now."
                       : "Enter joins it (you'll be asked for the room's password).";
            string name = r.Name ?? "";
            return (name, $"{r.Players} of {r.Max} players, {where}.\n{can}");
        }

        // The password and search screens: the same panel, a title and a line or two above the game's keyboard.
        void DrawLines(List<(string text, Color color)> lines)
        {
            SidePanel.Begin();
            try
            {
                SidePanel.Header("Co-op");
                if (lines.Count > 0) SidePanel.Status(lines[0].text);
                for (int i = 1; i < lines.Count; i++) SidePanel.Note(lines[i].text);
            }
            finally { SidePanel.End(); }
        }
    }
}
