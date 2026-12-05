// Story-mode co-op for up to 4 players through a relay server (server/relay.py,
// or the one built into this mod: BuiltInServer).
// Every game runs the area around its own player; when players are close, one
// game runs the shared area (the host's if the host is there, so its story and
// enRage world are the one you share) and the others show copies of its NPCs.
// Each player sees the others as puppets; hits go to the game that owns the NPC
// or, for NPC hits on a player, to that player.
using System;
using System.Collections.Generic;
using System.Diagnostics;
using System.IO;
using System.Linq;
using System.Windows.Forms;
using RDR2;
using RDR2.Math;
using RDR2.Native;
using RDR2Coop.Net;
using LinkState = RDR2Coop.Net.LinkState;
using Appearance = RDR2Coop.Net.Appearance;
using Screen = RDR2.UI.Screen;

namespace RDR2Coop.Mod
{
    public partial class CoopScript : Script
    {
        sealed class Remote
        {
            public Interpolator Interp;
            public Puppet Puppet;
            public int FarBlip;            // their marker while too far for a puppet
            public long FarBlipMs;
            public PlayerState Last;
            public bool HasLast;
            public long HeardMs;           // their last position's arrival: silent too long = away (paused)
            public long LastDriveMs;
            public long SeatLogMs;         // last "not in their seat" log line
            public Appearance Look;
            public long LookAppliedMs = long.MinValue / 2;   // "long ago": now - long.MinValue overflows to a negative and the clothes never went on
            public bool HasLook;
            public uint AppliedLook;
            public uint AppliedWeapon;     // the weapon their puppet holds
            public long WeaponTryMs, WeaponWaitSince = -1;
            public uint WeaponTrying;      // the weapon the retries below are for
            public bool WeaponSlow;        // it wouldn't show for 5 s: try only every WeaponSlowRetryMs (#7)
            public long WeaponSince;       // diagnostics: when their weapon last changed,
            public uint HandWas;           // what the stand-in's hand held last tick,
            public int HandChanges;        // and how often that changed since (a cycling hand, 3 Dec report)
            public uint LoggedWeapon;      // diagnostics (0.9.0): said once per weapon and once for aiming
            public bool LoggedAim;
            public Appearance MountLook;   // their own horse's look (saddle, coat...)
            public bool HasMountLook;
            public uint AppliedMountLook;
            public int AppliedMountHorse;
            public bool CutsceneHid;
            public long ShownCheckMs;      // ShowStandIn: when we last looked whether their stand-in is still on screen
            public int ReShown;            // ...and how often in a row it had to be shown again
            public int Rebuilds, ShownLogs;
        }

        const int WeaponSlowRetryMs = 10000;   // a weapon the stand-in won't take (#7): retried this often after 5 s of misses
        const int StaleWorldMs = 3000;    // bubbles: a linked game's world older than this is dropped
        const float PuppetRange = 400f;   // further than this: no puppet (the area isn't loaded)
        const ushort MountLookId = 0;     // EntityLook id meaning "the sender's own horse" (NPC ids start at 1)
        // The online room list (list-server/). ListServer= in the ini overrides; "off" turns it off.
        const string DefaultListServer = "";   // no online room list by default: games are found on the home network (LAN); ListServer= sets one

        readonly Stopwatch _clock = Stopwatch.StartNew();
        readonly Dictionary<byte, Remote> _remotes = new Dictionary<byte, Remote>();
        ServerLink _link;
        BuiltInServer _builtIn;
        int _inviteCopiedAt = Environment.TickCount - 60000;   // when "Invite friends" last put the address on the clipboard
        ServerBrowser _browser;
        Updater _updater;
        string _updatedNotice;
        Keys _browserKey;          // None: the status key pressed twice opens the browser
        int _lastStatusKey;
        string _iniPath, _name = "", _password = "";
        LogSender _logs;   // beta builds: opt-in log uploads (Net/LogShare.cs)
        bool _preferHost;
        // Our own server's settings, kept for "Host your own game here" after joining someone else's.
        int _hostPort;
        string _hostPassword = "", _roomName = "", _listServer = "";
        bool _upnpOn, _public;
        OwnedWorld _owned;
        MirrorWorld _mirror;
        // Bubbles ([Gameplay] Bubbles, src/Net/Bubbles.cs): one mirror per linked player, our own world always on.
        readonly Dictionary<byte, MirrorWorld> _bubbleMirrors = new Dictionary<byte, MirrorWorld>();
        readonly HashSet<byte> _linked = new HashSet<byte>();
        bool _bubbleMode;
        readonly DoublesSync _doubles = new DoublesSync();
        readonly BubbleCrowd _crowd = new BubbleCrowd();
        byte _owner;                 // whose game runs our area (our own id when ours)
        string _status = "";
        uint _appearAs;
        Keys _teleportKey, _statusKey, _spawnWagonKey, _spawnTrainKey, _partyKey, _clockKey, _pokerFoldKey, _pokerDeckKey, _pokerAwayKey;
        int _clockHour = 13;
        readonly MissionParty _party = new MissionParty();
        readonly DownState _down = new DownState();
        readonly RideDouble _ride = new RideDouble();   // sitting behind a partner on their horse
        readonly TableGames _tables = new TableGames();   // poker, blackjack...: co-op stands back while we play
        Keys _reviveKey, _travelKey, _nemesisKey, _followWaypointKey;
        readonly CutsceneTest _cutsceneTest = new CutsceneTest();
        readonly ConversationTest _conversationTest = new ConversationTest();
        readonly SoftsaveProbe _softsave = new SoftsaveProbe();
        readonly Cutscenes _cutscenes = new Cutscenes();
        readonly Mud3WagonClearance _mud3Rig = new Mud3WagonClearance();
        readonly MissionDialogue _dialogue = new MissionDialogue();
        readonly MissionObjectives _objectives = new MissionObjectives();
        readonly MissionRoles _missionRoles = new MissionRoles();
        HostWorld _hostWorld;
        bool _travelPending;
        readonly MissionProbe _missionProbe = new MissionProbe();
        MissionRecorder _missionRec;   // beta logs on: the memory of game scripts that start while we play, for mapping them (Net/MissionTape.cs)
        readonly MissionBlock _missionBlock = new MissionBlock();
        readonly MissionAssist _assist = new MissionAssist();
        readonly MissionCompanion _companions = new MissionCompanion();   // guests play the mission's companions on the host's screen
        readonly PosseCombat _posse = new PosseCombat();   // enemies share their fire between the players; posse difficulty (beta.20)
        readonly Chat _chat = new Chat();
        readonly EnrageLink _enrage = new EnrageLink();   // run from the tick: waiting inside a key handler isn't safe
        readonly EnvSync _env = new EnvSync();
        readonly PartyList _partyList = new PartyList();
        readonly PosseHud _posseHud = new PosseHud();
        readonly Scoreboard _scoreboard = new Scoreboard();   // the session's kills, downs, revives, winnings, contest wins
        readonly Contests _contests = new Contests();   // races, duels, shooting, hunting: the mod's contests
        readonly Spectator _spectate = new Spectator();   // watching a partner while we're down or dead
        readonly Pings _pings = new Pings(); readonly MoneyGifts _gifts = new MoneyGifts();   // "look here" pings, giving a partner money
        readonly PosseLoot _loot = new PosseLoot();
        readonly TeamSupport _support = new TeamSupport();
        readonly PosseTravel _posseTravel = new PosseTravel();
        readonly PosseJobs _jobs = new PosseJobs();
        PlayerState? _localState;
        readonly EmoteMenu _emotes = new EmoteMenu();   // wave, point, laugh...: partners see them
        readonly Tables _modTables = new Tables();   // the mod's own card and dice tables (poker, blackjack...)
        readonly GamePoker _gamePoker = new GamePoker();   // guests in card players' seats at the game's own poker
        readonly Waypoints _waypoints = new Waypoints();
        readonly Explosions _explosions = new Explosions();
        readonly LawSync _law = new LawSync();
        readonly DoorSync _doors = new DoorSync();
        readonly Campfires _campfires = new Campfires();
        readonly HorseStow _horseStow = new HorseStow();
        readonly TackleSync _tackle = new TackleSync();
        readonly TestBridge _testBridge = new TestBridge();
        long _lastMountCheck, _lastMountSent;
        uint _mountSig;
        int _lastMount;
        Vector3 _travelTo;
        string _travelName = "", _goToMission = "";
        long _lastRevivePrompt;
        bool _enrageNoticeShown;
        long _lastLookCheck;
        readonly LookSender _lookSender = new LookSender();
        int _sendEveryMs = 33, _smoothingMs = 70;
        uint _seq;
        long _lastSendMs, _lastTickMs;

        public CoopScript()
        {
            Interval = 0;
            Tick += OnTick;
            KeyDown += OnKeyDown;
            Aborted += OnAborted;

            Log($"RDR2 Co-op (Erekle fork) {BuildInfo.Version} (protocol {Protocol.Version}), ScriptHookRDR2DotNet {typeof(Script).Assembly.GetName().Version}, {Environment.OSVersion}");
            try { Start(); }
            catch (Exception e) { Log("start failed: " + e); _status = "Co-op couldn't start: " + e.Message + " (details in scripts\\RDR2Coop.log)"; }
        }

        void Start()
        {
            // The game runs .NET with SSL 3 and TLS 1.0 only (seen under Proton; Windows without strong
            // crypto set does the same): GitHub, where updates come from, wants TLS 1.2.
            System.Net.ServicePointManager.SecurityProtocol |= System.Net.SecurityProtocolType.Tls12;
            // BaseDirectory is the folder the mod's DLL is in (scripts\); the settings may sit beside it or one level down.
            string iniPath = Path.Combine(BaseDirectory, "scripts", "RDR2Coop.ini");
            if (!File.Exists(iniPath)) iniPath = Path.Combine(BaseDirectory, "RDR2Coop.ini");
            if (!File.Exists(iniPath)) iniPath = Path.Combine(BaseDirectory, "..", "scripts", "RDR2Coop.ini");   // our .NET 9 loader: the DLL is in RDR2Coop\, the settings stay in scripts\
            if (!File.Exists(iniPath)) Log("settings file not found next to the game or in scripts\\; using defaults");
            var ini = Ini.Load(iniPath);
            PosseHudSettings.Load(ini);
            _watchdogEnabled = ini.Get("Testing", "Watchdog", "No").Equals("Yes", StringComparison.OrdinalIgnoreCase);
            // [Testing] DevBridge: one listener on 127.0.0.1:27469, CoopScript.Dev.cs's (it also serves the paths TestBridge's handlers
            // answer, /act/support through DeveloperQuery); TestBridge's own HttpListener isn't started so the two never fight for the port.
            _iniPath = iniPath;
            DevInit(ini);   // testing: the dev bridge and watchdog (CoopScript.Dev.cs), off unless asked for
            string name = ini.Get("Coop", "Name", Environment.UserName);
            string server = ini.Get("Coop", "Server", "127.0.0.1");
            int port = ini.Get("Coop", "Port", ServerLink.DefaultPort);
            if (ServerLink.ValidPort(port) != port) { Log($"Port={port} isn't a port (1-65535): using {ServerLink.DefaultPort}"); port = ServerLink.DefaultPort; }
            string password = ini.Get("Coop", "Password", "");
            bool preferHost = ini.Get("Coop", "PreferHost", "No").StartsWith("y", StringComparison.OrdinalIgnoreCase);
            string appearAs = ini.Get("Coop", "AppearAs", "");
            string listServer = RoomList.ListServerFrom(ini.Get("Coop", "ListServer", ""), DefaultListServer, out string listNote);
            if (listNote != null) Log(listNote);
            _listServer = listServer;
            _public = ini.Get("Coop", "Public", "No").StartsWith("y", StringComparison.OrdinalIgnoreCase);
            _upnpOn = !ini.Get("Coop", "UPnP", "Yes").StartsWith("n", StringComparison.OrdinalIgnoreCase);
            Punch.Enabled = !ini.Get("Coop", "HolePunch", "Yes").StartsWith("n", StringComparison.OrdinalIgnoreCase);
            _roomName = ini.Get("Coop", "RoomName", name + "'s game");
            bool runServer = ini.Get("Coop", "RunServer", "No").StartsWith("y", StringComparison.OrdinalIgnoreCase);
            _shareAddress = ini.Get("Coop", "ShareAddress", "").Trim();
            // Server= may carry its port (Playit's name.ply.gg:12345): that port wins over Port=.
            if (!runServer && JoinAddress.TrySplit(server, port, out string serverHost, out int serverPort) && (serverHost != server || serverPort != port))
            {
                Log($"Server={server}: {serverHost} port {serverPort}");
                server = serverHost; port = serverPort;
            }
            _hostPort = runServer ? port : ini.Get("Coop", "HostPort", ServerLink.DefaultPort);
            if (ServerLink.ValidPort(_hostPort) != _hostPort) { Log($"HostPort={_hostPort} isn't a port (1-65535): using {ServerLink.DefaultPort}"); _hostPort = ServerLink.DefaultPort; }
            _hostPassword = runServer ? password : ini.Get("Coop", "HostPassword", "");
            if (runServer)
            {
                _builtIn = StartOwnServer(password);
                server = "127.0.0.1";   // our own server (or whatever already runs on that port here)
            }
            _wantsHost = runServer;
            _appearAs = string.IsNullOrWhiteSpace(appearAs) ? 0 : MISC.GET_HASH_KEY(appearAs.Trim());
            _teleportKey = ParseKey(ini.Get("Keys", "TeleportToPartner", "F9"), Keys.F9);
            _statusKey = ParseKey(ini.Get("Keys", "ShowStatus", "F10"), Keys.F10);
            _spawnWagonKey = ParseKey(ini.Get("Keys", "SpawnWagon", ""), Keys.None);   // testing aids: off unless set in the ini
            _spawnTrainKey = ParseKey(ini.Get("Keys", "SpawnTrain", ""), Keys.None);
            _clockKey = ParseKey(ini.Get("Keys", "SetClock", ""), Keys.None);
            _pokerFoldKey = ParseKey(ini.Get("Keys", "PokerForceFold", ""), Keys.None);
            _pokerDeckKey = ParseKey(ini.Get("Keys", "PokerDeckTest", ""), Keys.None);
            _pokerAwayKey = ParseKey(ini.Get("Keys", "PokerSendAway", ""), Keys.None);
            _cutsceneTest.Key = ParseKey(ini.Get("Keys", "CutsceneTest", ""), Keys.None);   // testing: plays [Testing] CutsceneLabel on its own (Mod/CutsceneTest.cs)
            _cutsceneTest.Configure(ini);
            _conversationTest.Key = ParseKey(ini.Get("Keys", "ConversationTest", ""), Keys.None);   // testing: plays [Testing] ConversationRoots on their own (Mod/ConversationTest.cs)
            _conversationTest.Configure(ini);
            _softsave.Key = ParseKey(ini.Get("Keys", "SoftsaveProbe", ""), Keys.None);
            _softsave.DumpKey = ParseKey(ini.Get("Keys", "SoftsaveDump", ""), Keys.None);   // testing: this world's save globals to scripts\RDR2Coop.worlddump.bin
            _softsave.InjectKey = ParseKey(ini.Get("Keys", "SoftsaveInject", ""), Keys.None);   // testing: that dump's world into this game, our own player data kept   // testing: the game's menu-less restore, round trip (Mod/SoftsaveProbe.cs)   // testing: a random card player at the game's poker leaves after this hand   // testing: the next hand at the game's poker comes from the mod's deck   // testing: the next card player to act at the game's poker folds
            PokerWatch.On = ini.Get("Testing", "PokerTrace", "No").StartsWith("y", StringComparison.OrdinalIgnoreCase);   // records the game's own poker (scripts\RDR2Coop.poker.log)   // testing aid: the hour [Testing] ClockHour= says (camp poker: 11-16 or 21-01)
            if (!int.TryParse(ini.Get("Testing", "ClockHour", "13"), out _clockHour) || _clockHour < 0 || _clockHour > 23) _clockHour = 13;
            _partyKey = ParseKey(ini.Get("Keys", "MissionParty", ""), Keys.None);   // F8 is ScriptHookRDR2DotNet's console: the co-op menu has it
            _reviveKey = ParseKey(ini.Get("Keys", "Revive", "F7"), Keys.F7);
            _chat.Key = ParseKey(ini.Get("Keys", "Chat", "T"), Keys.T);   // T: free in story mode (Red Dead Online's chat key)
            _ride.Key = ParseKey(ini.Get("Keys", "RideDouble", ""), Keys.None);   // the game's mount key by their horse does it too
            _travelKey = ParseKey(ini.Get("Keys", "TravelTo", ""), Keys.None);
            _followWaypointKey = ParseKey(ini.Get("Keys", "FollowHostWaypoint", "OemCloseBrackets"), Keys.OemCloseBrackets);
            _nemesisKey = ParseKey(ini.Get("Keys", "Nemeses", "F11"), Keys.F11);
            _browserKey = ParseKey(ini.Get("Keys", "ServerBrowser", ""), Keys.None);   // Home, F6...: taken by the game
            _partyList.Key = ParseKey(ini.Get("Keys", "PartyList", ""), Keys.None);
            _scoreboard.Key = ParseKey(ini.Get("Keys", "Scoreboard", ""), Keys.None);
            _pings.Key = ParseKey(ini.Get("Keys", "Ping", ""), Keys.None);
            _emotes.Key = ParseKey(ini.Get("Keys", "EmoteMenu", ""), Keys.None);
            _browser = new ServerBrowser(listServer, IsOwnServer, () => _builtIn == null, () => _hostPassword,
                                         () => _link != null && _link.IAmHost ? (_party.IsHosting ? "Mission party: on (switch off)" : "Mission party: off (switch on)") : null,
                                         () => _party.Toggle(_link), _browserKey != Keys.None ? _browserKey : _statusKey,
                                         () => _updater?.MenuLabel, () => { if (_updater?.IsInstalled == true && _browser.IsOpen) _browser.Toggle(); _updater?.Begin(); });
            // First on the Session tab: how friends get in. beta.20's notes box cut the long status line at 90 letters,
            // and the addresses were at its end: hosts had nowhere to read them (a player, 4 Dec).
            ServerBrowser.Extras.Add(new MenuExtra(() => _builtIn == null ? null
                    : Environment.TickCount - _inviteCopiedAt < 4000 ? "Invite friends: address copied"
                    : JoinAddress.InviteLabel(InviteList()),
                () => CopyInvite(), help: () => _builtIn == null ? null : JoinAddress.InviteHelp(InviteList()), keepOpen: true) { First = true });
            ServerBrowser.Extras.Add(new MenuExtra(() => _link != null && _link.State == LinkState.Connected && _link.Roster.Count > 1 ? null : "Join a friend by address",
                () => _browser.OpenAddressBox(), help: () => "Type the address your friend (the host) gave you, like name.ply.gg:12345, then Enter, then their co-op password. A space works instead of ':'.", keepOpen: true) { First = true });
            _spectate.Key = _teleportKey; ServerBrowser.Extras.Add(new MenuExtra(() => _spectate.MenuLabel, () => _spectate.MenuAct(), help: () => "Watch a partner through their camera while you're down or dead."));
            ServerBrowser.Extras.Add(new MenuExtra(() => "Posse HUD: " + (PosseHudSettings.On ? "On" : "Off"), TogglePosseHud,
                MenuExtra.More, () => "Show teammate health, distance, companion roles and the shared mission objective."));
            ServerBrowser.Extras.Add(new MenuExtra(() => "Shared law: " + (Sync.SharedLaw ? "On" : "Off"), ToggleSharedLaw,
                MenuExtra.More, () => "Answer as an accomplice when someone witnesses a nearby partner's crime."));
            ServerBrowser.Extras.Add(new MenuExtra(() => _link?.IAmHost == true && _link.Roster.Count > 1 ? "Rest with the posse" : null,
                () => _posseTravel.Begin(_link, true, TravelBlocked, _clock.ElapsedMilliseconds), help: () => "Ask everyone to rest until morning."));
            ServerBrowser.Extras.Add(new MenuExtra(() => _link?.IAmHost == true && _link.Roster.Count > 1 ? "Fast travel with the posse" : null,
                () => _posseTravel.Begin(_link, false, TravelBlocked, _clock.ElapsedMilliseconds), help: () => "Ask everyone to travel to your map waypoint."));
            ServerBrowser.Extras.Add(new MenuExtra(() => _link != null && !_link.IAmHost && _link.State == LinkState.Connected ? "Follow host waypoint: " + (_waypoints.FollowHost ? "On" : "Off") : null,
                () => _waypoints.ToggleFollow(_link), MenuExtra.More));
            ServerBrowser.Extras.Add(new MenuExtra(() => JobsAvailable ? "Gang hideout clear" : null,
                () => StartPosseJob(PosseJobKind.Hideout), help: () => "Ride to a gang camp, clear the outlaws and collect a posse payout."));
            ServerBrowser.Extras.Add(new MenuExtra(() => JobsAvailable ? "Posse bounty hunt" : null,
                () => StartPosseJob(PosseJobKind.Bounty), help: () => "Bring in a wanted outlaw with your partners. A live bounty pays more."));
            ServerBrowser.Extras.Add(new MenuExtra(() => _emotes.MenuLabel(_link), () => _emotes.Open(), help: () => "Wave, tip your hat, point, clap and more. Your partners see it."));
            // Not while we're in the host's story as a guest: our own story comes back through this version's leave.
            ServerBrowser.Extras.Add(new MenuExtra(() => _hostWorld?.InHostStory == true ? null : _updater?.SwitchLabel, () => { if (_hostWorld?.InHostStory != true) _updater?.Switch(); }, MenuExtra.More, () => _updater?.SwitchHelp));
            ServerBrowser.Extras.Add(new MenuExtra(() => _hostWorld?.InHostStory == true ? null : _updater?.RcLabel, () => { if (_hostWorld?.InHostStory != true) _updater?.SwitchRc(); }, MenuExtra.More, () => _updater?.RcHelp));
#if !NET48
            ServerBrowser.Extras.Add(new MenuExtra(() => _hostWorld?.InHostStory == true ? null : _updater?.RollbackLabel, () => { if (_hostWorld?.InHostStory != true) { if (_browser.IsOpen) _browser.Toggle(); _updater?.Rollback(); } }, MenuExtra.More, () => _updater?.RollbackHelp));
#endif
            ServerBrowser.Extras.Add(new MenuExtra(() => _logs?.MenuLabel, () => _logs?.Toggle(), MenuExtra.More, () => "Sends your co-op logs to the developer so bugs get found and fixed sooner. Addresses and folders are removed first. Enter switches it on or off."));
            ServerBrowser.Extras.Add(new MenuExtra(() => "Save logs to the Desktop", SaveLogs, MenuExtra.More, () => "Puts the co-op logs in a zip on your Desktop, to attach when you report a problem (github.com/Erekle2909/rdr2-coop/issues). Addresses and folders are removed first; your settings and password aren't included."));
            Contests.Register("race", () => new Race(), Races.Setup, Races.View);
            Contests.Register("hunting", () => new Hunting(), Hunts.Setup, Hunts.View);
            Contests.Register("shooting", () => new Shooting(), Shootings.Setup, Shootings.View);
            Func<byte, int> standIn = id => _remotes.TryGetValue(id, out var sr) && sr.Puppet != null && sr.Puppet.Exists ? sr.Puppet.Handle : 0;   // a partner's stand-in here (0: none), for the duel to aim at
            Contests.Register("duel", () => new Duel(), done => Duels.Setup(done, _link, standIn), (c, now) => Duels.View(c, now, standIn));
            ServerBrowser.Extras.Add(new MenuExtra(() => _pings.MenuLabel(_link), () => _pings.Request(), help: () => "Marks the spot you're looking at, so your partners can see where you mean."));
            ServerBrowser.Extras.Add(new MenuExtra(() => _gifts.MenuLabel(_link), () => _gifts.MenuAct(_link), help: () => "Give some of your money to a partner, up to $10,000 at a time."));
            ServerBrowser.Extras.Add(new MenuExtra(() => _gamePoker.MenuLabel(_link), () => _gamePoker.MenuAct(_link), help: () => "Take a card player's seat at the host's poker table: the game deals you in and you play their chips."));
            ServerBrowser.Extras.Add(new MenuExtra(
                () => Sync.FriendlyFire ? "Friendly fire: on" : "Friendly fire: off",
                () =>
                {
                    bool ff = !Sync.FriendlyFire;
                    if (!SettingsTab.Save("Gameplay", "FriendlyFire", ff ? "Yes" : "No")) Sync.FriendlyFire = ff;   // kept in the ini (F10 > Settings shows the same), or for this session only
                    Say($"Co-op: friendly fire {(Sync.FriendlyFire ? "on" : "off")}"); Log($"friendly fire: {(Sync.FriendlyFire ? "on" : "off")} (menu)");
                },
                help: () => "Let partners shoot and hurt each other (both players need it on)."));
            if (ini.Get("Games", "HighCard", "No").StartsWith("y", StringComparison.OrdinalIgnoreCase)) Tables.Register("highcard", () => new HighCard());   // the tables' sample game
            Tables.Register("dice", () => new LiarsDice());
            Tables.Register("dominoes", () => new Dominoes());
            Tables.Register("blackjack", () => new Blackjack());
            Tables.Register("poker", () => new Poker());
            SettingsTab.Register(_iniPath, fresh =>   // F10 > Settings: on/off ones now; name and hosting ones at the next join or host
            {
                Visuals.Load(fresh); Sync.Load(fresh); Extras.Load(fresh); Games.Load(fresh);
                _name = fresh.Get("Coop", "Name", _name);
                _roomName = fresh.Get("Coop", "RoomName", _name + "'s game");
                _upnpOn = !fresh.Get("Coop", "UPnP", "Yes").StartsWith("n", StringComparison.OrdinalIgnoreCase);
                _preferHost = fresh.Get("Coop", "PreferHost", "No").StartsWith("y", StringComparison.OrdinalIgnoreCase);
                Punch.Enabled = !fresh.Get("Coop", "HolePunch", "Yes").StartsWith("n", StringComparison.OrdinalIgnoreCase);
            });
            ServerBrowser.InviteAddress = InviteAddress;
            ServerBrowser.CopyInvite = CopyInvite;
            ServerBrowser.InviteCopied = () => InviteCopied;
            ServerBrowser.Status = () => _link == null ? null
                : _link.State != LinkState.Connected ? "Not connected (" + _link.State + ")"
                : string.Join(", ", _link.Roster.Select(p => p.Name + (p.Role == PlayerRole.Host ? " (host)" : "")))
                  + "    this area: " + (_owner == 0 ? "-" : _owner == _link.MyId ? "your game" : _link.NameOf(_owner) + "'s game");
            string dll = Path.Combine(BaseDirectory, "RDR2Coop.dll");   // where ScriptHookRDR2DotNet loaded us from
            if (!File.Exists(dll)) dll = Path.Combine(BaseDirectory, "scripts", "RDR2Coop.dll");
            string upMarker = AppDomain.CurrentDomain.GetData("rdr2coop.updatedTo") as string;
            AppDomain.CurrentDomain.SetData("rdr2coop.updatedTo", null);
            if (UpdateCheck.FormatReloadedNotice(upMarker, BuildInfo.Version) is string upNotice)
            {
                _updatedNotice = upNotice;
                Log(upNotice);
            }
            _updater = new Updater(dll,
                                   !ini.Get("Coop", "UpdateCheck", "Yes").StartsWith("n", StringComparison.OrdinalIgnoreCase),
                                   !ini.Get("Coop", "AutoUpdate", "Yes").StartsWith("n", StringComparison.OrdinalIgnoreCase));
            var to = ini.Get("Testing", "TravelTo", "-283,790,118").Split(',');
            _travelTo = to.Length == 3 && float.TryParse(to[0], System.Globalization.NumberStyles.Float, System.Globalization.CultureInfo.InvariantCulture, out var tx)
                && float.TryParse(to[1], System.Globalization.NumberStyles.Float, System.Globalization.CultureInfo.InvariantCulture, out var ty)
                && float.TryParse(to[2], System.Globalization.NumberStyles.Float, System.Globalization.CultureInfo.InvariantCulture, out var tz)
                ? new Vector3(tx, ty, tz) : new Vector3(-283f, 790f, 118f);
            _travelName = ini.Get("Testing", "TravelName", "Valentine");
            _goToMission = ini.Get("Testing", "GoToMission", "").Trim();
            Visuals.Load(ini);
            Sync.Load(ini);
            Extras.Load(ini);
            Games.Load(ini);
            TraceOn = ini.Get("Testing", "TraceJoins", "No").StartsWith("y", StringComparison.OrdinalIgnoreCase);

            int sendHz = Clamp(ini.Get("Net", "SendHz", 30), 5, 60);
            int worldHz = Clamp(ini.Get("Net", "WorldHz", 20), 2, 30);
            _smoothingMs = Clamp(ini.Get("Net", "SmoothingMs", 70), 0, 500);
            Peds.RetaskEveryMs = Clamp(ini.Get("Net", "RetaskMs", 150), 50, 1000);
            MirrorWorld.DriveMode = ini.Get("Net", "DriveMode", MirrorWorld.DriveMode);
            MirrorWorld.VehicleMode = ini.Get("Net", "VehicleMode", MirrorWorld.VehicleMode).ToLowerInvariant();
            _sendEveryMs = 1000 / sendHz;
            Log($"settings {iniPath} (exists {File.Exists(iniPath)}): name {name}, server {server}:{port}, " +
                $"prefer host {preferHost}, send {sendHz} Hz, world {worldHz} Hz, smoothing {_smoothingMs} ms, retask {Peds.RetaskEveryMs} ms");
            if (password.Length == 0) Log("no Password set in RDR2Coop.ini; the server will refuse us");
            _installNote = InstallCheck.Problem(ScriptMemory.GameDir(), File.Exists(iniPath), password, runServer, (_statusKey == Keys.None ? Keys.F10 : _statusKey).ToString());
            if (_installNote != null) { Log("install check: " + _installNote); _installNoteLeft = 2; }
            try
            {
                string gameDir = Path.GetDirectoryName(Process.GetCurrentProcess().MainModule.FileName), shr = Path.Combine(gameDir, "ScriptHookRDR2.dll");
                Log(OtherMods.Describe(gameDir));
#if !NET48
                // Our loader only (the author, 1 Nov: "force anyone using our mod to use our loader"): ScriptHookRDRDotNet
                // ran scripts\ mods like enRage outside it, unpatched (two testers). Off, like the move to
                // the loader does; it's already loaded, so it goes at the next start.
                string shdn = Path.Combine(gameDir, "ScriptHookRDRDotNet.asi");
                if (File.Exists(shdn))
                    try { File.Delete(shdn + ".off"); File.Move(shdn, shdn + ".off"); _shdnOff = true; Log("ScriptHookRDRDotNet.asi switched off (.off): scripts\\ mods run through the co-op loader from the next start"); }
                    catch (Exception e) { Log("ScriptHookRDRDotNet.asi couldn't be switched off (" + e.Message + ")"); }
#endif
                Log(File.Exists(shr) ? $"ScriptHookRDR2.dll {FileVersionInfo.GetVersionInfo(shr).FileVersion}, {new FileInfo(shr).Length} bytes" : "ScriptHookRDR2.dll: not in the game folder");
            }
            catch (Exception e) { Log("other mods: couldn't look (" + e.GetType().Name + ")"); }

            _owned = new OwnedWorld(worldHz, _horseStow);
            _hostWorld = new HostWorld(id => _remotes.TryGetValue(id, out var hr) && hr.HasLast ? hr.Last : (PlayerState?)null);
            _hostWorld.PreparePlayerSnapshot = _companions.PreparePlayerSnapshot;
            _hostWorld.AtStart(_clock.ElapsedMilliseconds);
            _mirror = new MirrorWorld(_smoothingMs);
            TestBridge.GoDown = why => _down.GoDown(why);
            TestBridge.BumpCopies = dmg => string.Join("; ", new[] { _mirror.Bump(dmg) }.Concat(_bubbleMirrors.Values.Select(b => b.Bump(dmg))));
            _name = name;
            _logs = new LogSender(iniPath, ini, name, BuildInfo.Version, _clock.ElapsedMilliseconds, () => _clock.ElapsedMilliseconds);
            _missionRec = new MissionRecorder(_logs.On && !ini.Get("Testing", "RecordMissions", "Yes").Trim().Equals("No", StringComparison.OrdinalIgnoreCase),
                                              ini.Get("Testing", "KeepRecordings", "No").Trim().Equals("Yes", StringComparison.OrdinalIgnoreCase),
                                              ini.Get("Testing", "RecordAllScripts", "No").Trim().Equals("Yes", StringComparison.OrdinalIgnoreCase));
            _preferHost = preferHost;
            _password = password;
            if (!runServer && !Resolves(server))
            {
                // Server= isn't an address (often the room's name, as the browser shows it): stay on, not connected,
                // so F10 works, and look for a room by that name to join.
                Log($"Server={server} in RDR2Coop.ini isn't an address this PC can find: looking for a room called that");
                _status = $"Co-op: no server '{(server.Length > 20 ? server.Substring(0, 20) : server)}'. Looking for a game called that...";
                Say(_status);
                string wanted = server;
                System.Threading.Tasks.Task.Run(() =>
                {
                    var rooms = new List<Room>();
                    try { rooms.AddRange(RoomList.QueryLan(ServerLink.DefaultPort)); } catch (Exception e) { Log("room by name, home network: " + e.Message); }
                    try { if (!string.IsNullOrEmpty(_listServer)) rooms.AddRange(RoomList.FetchOnline(_listServer)); } catch (Exception e) { Log("room by name, online list: " + e.Message); }
                    _roomByNameWanted = wanted;
                    _roomByName = RoomList.FindByName(rooms, wanted) ?? new Room { Name = null };
                });
                server = "127.0.0.1";
            }
            Connect(server, port, password);
        }

        volatile Room _roomByName;   // the room Server= named (Name null: none found), set by the lookup above
        string _roomByNameWanted, _byNameNote;   // the note: shown 3 times, 6 s apart, once you move after loading (and on the status key)
        int _byNameNoteLeft;
#if !NET48
        bool _shdnOff;   // ScriptHookRDRDotNet.asi was switched off at this start: the restart popup says so
#endif
        long _byNameNoteMs;
        string _shareAddress = "";   // [Coop] ShareAddress: the host's tunnel address (Playit), shown to hand to friends
        string _installNote;   // InstallCheck's finding at start: said twice once the game is up
        bool _wantsHost;       // RunServer=Yes (or hosting again from the browser): a missing password is ours to set
        int _installNoteLeft;
        long _installNoteMs;

        // The addresses for friends, looked up at most every 2 s (the menu's details panel asks every frame, and the
        // Tailscale lookup walks the network adapters).
        List<string> _invite;
        int _inviteAt;
        List<string> InviteList()
        {
            if (_builtIn == null) return new List<string>();
            if (_invite == null || Environment.TickCount - _inviteAt > 2000) { _invite = _builtIn.FriendsJoinList(); _inviteAt = Environment.TickCount; }
            return _invite;
        }

        // "Invite friends" in the co-op menu: the best address on the clipboard, for the host to paste in a chat.
        bool CopyInvite()
        {
            string address = InviteAddress();
            if (address == null) { Say("Co-op: no internet address yet. Friends on your home network see your game in the Games tab."); return false; }
            if (ClipboardText.Set(address)) { _inviteCopiedAt = Environment.TickCount; Log("invite address copied"); return true; }
            Say("Co-op: couldn't copy it. Friends join: " + address);
            return false;
        }

        string InviteAddress() { var list = InviteList(); return list.Count == 0 ? null : JoinAddress.AddressOf(list[0]); }
        bool InviteCopied => Environment.TickCount - _inviteCopiedAt < 3000;
        bool _inviteBannerShown;   // once per server start: the banner when hosting starts and nobody has joined

        void SaveLogs()
        {
            try
            {
                string game = ScriptMemory.GameDir(), dir = Environment.GetFolderPath(Environment.SpecialFolder.DesktopDirectory);
                bool desktop = !string.IsNullOrEmpty(dir) && Directory.Exists(dir);
                if (!desktop) dir = Path.Combine(game, "scripts");
                string zip = Path.Combine(dir, LogBundle.FileName(DateTime.Now));
                Log("saving the logs to " + zip);
                int n = LogBundle.Write(game, zip, $"RDR2 Co-op (Erekle fork) {BuildInfo.Version} ({LogSender.Build}), saved {DateTime.Now:yyyy-MM-dd HH:mm}");
                Log(n == 0 ? "no logs to save" : $"saved {n} log(s)");
                Say(n == 0 ? "Co-op: no logs to save yet"
                    : "Co-op: logs saved to " + (desktop ? "your Desktop" : "the game's scripts folder") + " as " + Path.GetFileName(zip));
            }
            catch (Exception e) { Log("saving the logs failed: " + e); Say("Co-op: couldn't save the logs (" + e.Message + ")"); }
        }

        static bool Resolves(string host)
        {
            if (System.Net.IPAddress.TryParse(host, out _)) return true;
            try { return System.Net.Dns.GetHostAddresses(host).Length > 0; } catch (Exception) { return false; }
        }

        // The tick side of the lookup: join the room it found, or say how to pick one.
        void JoinRoomByName()
        {
            var room = _roomByName;
            if (room == null) return;
            _roomByName = null;
            if (room.Name == null)
            {
                Log($"no room called '{_roomByNameWanted}' found");
                string shortName = _roomByNameWanted.Length > 20 ? _roomByNameWanted.Substring(0, 20) : _roomByNameWanted;
                _byNameNote = $"Co-op: no game called '{shortName}'. Press {_statusKey} twice to pick one";   // subtitles cut off long lines
                _byNameNoteLeft = 3;
                return;
            }
            Log($"Server= named the room '{room.Name}': joining it");
            SwitchTo(room, _password);
        }

        void Connect(string server, int port, string password)
        {
            Punch.Log = Log;
            _link = new ServerLink(_name, _preferHost, password, server, port) { Build = BuildInfo.Version + " " + LogSender.Build };

            _link.Joined += () =>
            {
                Note($"Co-op: joined {server} as player {_link.MyId}");
                Log($"joined {server}:{port} as player {_link.MyId}, host {_link.HostId}");
            };
            _link.RosterChanged += OnRoster;
            string menuKey = (_statusKey == Keys.None ? Keys.F10 : _statusKey).ToString();
            bool hosting = _builtIn != null || _wantsHost;
            string addressNote = hosting ? null : JoinAddress.PlayitPortNote(server, port);
            _link.NoAnswer += why => { Say(ConnectHelp.NoAnswer(why, !string.IsNullOrEmpty(password), hosting, menuKey, addressNote)); Log(why); };
            _link.Disconnected += reason =>
            {
                ClearSession();
                Say(ConnectHelp.Explain(reason, !string.IsNullOrEmpty(password), menuKey));   // what to do about it, not just the reason
                Log("disconnected: " + reason + (_link.DropDetail is string detail && reason == ConnectHelp.NotAnswering ? " (" + detail + ")" : ""));
            };
            _link.StateReceived += (from, s, at) =>
            {
                var r = RemoteFor(from);
                if (!r.Interp.Push(s, at)) return;
                r.Last = s;
                r.HasLast = true;
                r.HeardMs = at;
                if (_link.IAmHost && _owned != null)
                    _horseStow.ObserveHostPickup(from, s, at, _clock.ElapsedMilliseconds, _link.HostId, _owned,
                        _party.IsHosting && _party.Members.Contains(from) && _missionProbe.Running == "hunting1");
            };
            _link.WorldReceived += (from, w, at) =>
            {
                if (_bubbleMode) { if (_linked.Contains(from)) BubbleMirror(from).Push(w, at); }
                else if (from == _owner && _owner != _link.MyId) _mirror.Push(w, at);
            };
            _link.HitReceived += OnHit;
            _link.ObjectivesReceived += (from, list) => _assist.OnObjectives(from, list, _link);   // a 0.7.x host's; ours come as a MissionStep notice
            _link.NoticeReceived += (from, n) =>
            {
                DevNotice(from, n);
                if (n.Kind == NoticeKind.Chat) { _chat.OnNotice(from, n, _link, _clock.ElapsedMilliseconds); return; }
                if (n.Kind == NoticeKind.Clock) { if (from == _link.HostId && !_link.IAmHost) _env.OnClock(n.Text, _owner == _link.HostId); return; }
                if (n.Kind == NoticeKind.Waypoint) { _waypoints.OnNotice(from, n.Text, _link); return; }
                if (n.Kind == NoticeKind.Explosion) { _explosions.OnNotice(from, n.Text, _clock.ElapsedMilliseconds); return; }
                if (n.Kind == NoticeKind.Campfire) { _campfires.OnNotice(from, n.Text, _clock.ElapsedMilliseconds); return; }
                if (n.Kind == NoticeKind.HorseStow)
                {
                    int mp = PLAYER.PLAYER_PED_ID();
                    int mm = PED.IS_PED_ON_MOUNT(mp) && RideDouble.With == 0 ? PED.GET_MOUNT(mp) : 0;
                    _horseStow.OnNotice(from, n.Text, _link, _remotes.TryGetValue(from, out var hr) && hr.HasLast ? hr.Last : (PlayerState?)null,
                        mp, mm, _clock.ElapsedMilliseconds, _owned.PedOf, _missionProbe.Running, _party.IsHosting && _party.Members.Contains(from),
                        _party.Id, _missionProbe.CheckpointSerial, hr != null && hr.Interp.Fresh(_clock.ElapsedMilliseconds, MissionCarryClaims.FreshMs));
                    return;
                }
                if (n.Kind == NoticeKind.ConfirmedKill)
                {
                    ReceivedWorld(from)?.ConfirmKill(from, n.Text, _clock.ElapsedMilliseconds);
                    return;
                }
                if (n.Kind == NoticeKind.Law) { _law.OnNotice(from, n.Text, _link, _owner, _clock.ElapsedMilliseconds); return; }
                if (n.Kind == NoticeKind.Door) { _doors.OnNotice(from, n.Text, _link, _owner, _remotes.TryGetValue(from, out var dr) && dr.HasLast ? dr.Last : (PlayerState?)null, _clock.ElapsedMilliseconds); return; }
                if (n.Kind == NoticeKind.MissionStep) { _assist.OnObjectives(from, MissionMarkers.Parse(n.Text, MissionAssist.DefaultRadius), _link); return; }   // the host's mission markers
                if (n.Kind == NoticeKind.Score) { _scoreboard.OnNotice(from, n.Text, _link, _owner, ReceivedWorld(from), _clock.ElapsedMilliseconds); return; }
                if (n.Kind == NoticeKind.EntityKeys) { _doubles.OnNotice(from, n.Text); return; }
                if (n.Kind == NoticeKind.WorldShare) { _hostWorld.OnNotice(from, n.Text, _link, _clock.ElapsedMilliseconds); return; }
                if (n.Kind == NoticeKind.Cutscene) { _cutscenes.OnNotice(from, n.Text, _link, _clock.ElapsedMilliseconds); return; }
                if (n.Kind == NoticeKind.Pause) { PauseAll.OnNotice(from, n.Text, _link, _clock.ElapsedMilliseconds); return; }
                if (n.Kind == NoticeKind.SlowMo) { SlowMo.OnNotice(from, n.Text, _clock.ElapsedMilliseconds); return; }
                if (n.Kind == NoticeKind.Objective) { _objectives.OnNotice(from, n.Text, _link, _clock.ElapsedMilliseconds); return; }
                if (n.Kind == NoticeKind.ObjectiveText) { _objectives.OnTextNotice(from, n.Text, _link, _clock.ElapsedMilliseconds); return; }
                if (n.Kind == NoticeKind.Conversation) { _dialogue.OnNotice(from, n.Text, _link, _clock.ElapsedMilliseconds); return; }
                if (n.Kind == NoticeKind.Ping) { _pings.OnNotice(from, n.Text, _link, _clock.ElapsedMilliseconds); return; }
                if (n.Kind == NoticeKind.Money) { _gifts.OnNotice(from, n.Text, _link, _clock.ElapsedMilliseconds); return; }
                if (n.Kind == NoticeKind.PosseLoot) { _loot.OnNotice(from, n.Text); return; }
                if (n.Kind == NoticeKind.TeamSupport) { _support.OnNotice(from, n.Text); return; }
                if (n.Kind == NoticeKind.CompanionAppearance) { _companions.OnAppearance(from, n.Text, _link, _party, _clock.ElapsedMilliseconds); return; }
                if (n.Kind == NoticeKind.ReadyCheck) { _posseTravel.OnNotice(from, n.Text, _link, TravelBlocked, _clock.ElapsedMilliseconds); return; }
                if (n.Kind == NoticeKind.PosseJob) { _jobs.OnNotice(from, n.Text, _clock.ElapsedMilliseconds); return; }
                if (n.Kind == NoticeKind.SharedLaw) { _law.OnSharedNotice(from, n.Text, _link, _owner, _down.IsDown, PossePeer, _clock.ElapsedMilliseconds, _bubbleMode); return; }
                if (n.Kind == NoticeKind.Emote) { _emotes.OnNotice(from, n.Text, _link, _clock.ElapsedMilliseconds); return; }
                if (n.Kind == NoticeKind.Contest) { _contests.OnNotice(from, n.Text, _link, id => _remotes.TryGetValue(id, out var cr) && cr.HasLast ? cr.Last.Position : (Vec3?)null, _clock.ElapsedMilliseconds); return; }
                if (n.Kind == NoticeKind.GamePoker) { _gamePoker.OnNotice(from, n.Text, id => _remotes.TryGetValue(id, out var gp) && gp.HasLast ? gp.Last.Position : (Vec3?)null); return; }
                if (n.Kind == NoticeKind.Table) { _modTables.OnNotice(from, n.Text, _link, id => _remotes.TryGetValue(id, out var tr) && tr.HasLast ? tr.Last.Position : (Vec3?)null, _clock.ElapsedMilliseconds); return; }
                // The host's game has us playing one of its mission's companions (0.9.0-beta.8.6).
                if (n.Kind == NoticeKind.Companion) { if (from == _link.HostId) { Note($"Co-op: you're playing {n.Text} in {_link.NameOf(from)}'s mission"); Feed.SetBadge(n.Text); } return; }
                if (n.Kind == NoticeKind.CompanionEnd) { if (from == _link.HostId) Feed.SetBadge(null); return; }   // beta.20: the badge goes with it
                // One receiver for every activity: the tables seat them, and the line shows once (not at each table game's 5 s repeat).
                if (n.Kind == NoticeKind.Activity) { if (_tables.OnNotice(from, n.Text, _clock.ElapsedMilliseconds)) Activities.OnNotice(from, _link.NameOf(from), n.Text, _clock.ElapsedMilliseconds); return; }
                _enrage.OnNotice(from, n, _link, _clock.ElapsedMilliseconds);
            };
            _link.ActionReceived += (from, a) =>
            {
                // Migration (bubbles): a linked game hands us one of its ambient people (Grant), answers
                // ours (Taken: bind our real ped to its stream id), or hands one back (Return: unbind).
                if (a.Kind == ActionKind.Grant)
                {
                    if (_bubbleMode && _linked.Contains(from))
                    {
                        int ped = BubbleMirror(from).OnGrant(a.EntityId, _clock.ElapsedMilliseconds);
                        if (ped != 0) _link.SendAction(from, ActionKind.Taken, a.EntityId, _owned.IdForPed(ped, _clock.ElapsedMilliseconds));
                    }
                    return;
                }
                if (a.Kind == ActionKind.Taken)
                {
                    if (_bubbleMode && _linked.Contains(from))
                    {
                        int ped = _owned.OnTaken(from, a, _clock.ElapsedMilliseconds);
                        if (ped != 0) BubbleMirror(from).Bind(a.Extra, ped, ENTITY.GET_ENTITY_MAX_HEALTH(ped, false));
                    }
                    return;
                }
                if (a.Kind == ActionKind.Return)
                {
                    ushort gid = _owned.OnReturn(from, a, _clock.ElapsedMilliseconds);
                    if (gid != 0 && _bubbleMirrors.TryGetValue(from, out var bm)) bm.Unbind(gid);
                    return;
                }
                if (a.Kind == ActionKind.Tackle && a.EntityId == 0)
                {
                    if (_remotes.TryGetValue(from, out var tr) && tr.Puppet != null)
                        _tackle.OnPartnerTackle(from, _link, tr.Puppet, PLAYER.PLAYER_PED_ID(),
                            _down.IsDown || Activities.Busy || MissionProbe.InMissionScene || Cutscenes.Playing,
                            _clock.ElapsedMilliseconds);
                    return;
                }
                if (_remotes.TryGetValue(from, out var r) && r.HasLast
                    && (!Restraints.IsAction(a.Kind) || (r.Last.Flags & (StateFlags.Dead | StateFlags.Downed)) == 0)
                    && (_bubbleMode ? _linked.Contains(from) : _owner == _link.MyId && r.Last.Following == _link.MyId))
                    _owned.ApplyAction(from, a, r.Puppet, _clock.ElapsedMilliseconds);
                else if (Restraints.IsAction(a.Kind))
                    _owned.RejectRestraint(from, a, _clock.ElapsedMilliseconds, "guest down, absent or outside this owner's area");
            };
            _link.EntityLookReceived += (from, id, a) =>
            {
                if (id == MountLookId) { var r = RemoteFor(from); r.MountLook = a; r.HasMountLook = true; return; }
                if (_bubbleMode) { if (_linked.Contains(from)) BubbleMirror(from).OnLook(id, a); }
                else if (from == _owner && _owner != _link.MyId) _mirror.OnLook(id, a);
            };
            _link.AppearanceReceived += (from, a) =>
            {
                var r = RemoteFor(from);
                r.Look = a;
                r.HasLook = true;
            };
            _link.PartyReceived += (from, m) =>
            {
                if (m.Kind == PartyKind.AtObjective)
                {
                    _assist.OnAtObjective(from, m.PartyId, _link, _party.Id, ActiveMissionGuest(from), _clock.ElapsedMilliseconds);
                    return;
                }
                if (m.Kind == PartyKind.Revive)
                {
                    if (m.Members != null && m.Members.Contains(_link.MyId) && _down.IsDown)
                        _support.TryLegacyRevive(from, _down, _clock.ElapsedMilliseconds);
                    return;
                }
                _party.OnMessage(from, m, _link);
            };

            _status = $"Co-op: calling {server}:{port}";
            Log(_status);
            if (addressNote != null) Log("Playit address on the game's own port: " + addressNote);
            Say(addressNote ?? _status);
        }

        // Everything that belonged to the session we were in.
        void ClearSession()
        {
            PickList.Close();
            _missionBlock.Restore();
            _party.Leave();
            _companions.Clear();
            _posse.Clear();
            Feed.SetBadge(null);
            _chat.Clear();
            if (_down.IsDown) _down.GetUp(null, "disconnected");
            _down.Guard(false);
            _hostRetries.Observe(0, 0, 0);
            _ffChecks.Clear();
            foreach (var r in _remotes.Values) { r.Puppet?.Delete(); Blips.Remove(ref r.FarBlip); }
            _remotes.Clear();
            _assist.Clear();
            _ride.Clear();
            _enrage.Clear();
            _waypoints.Clear();
            _objectives.Clear();
            _explosions.Clear();
            _campfires.Clear();
            _horseStow.Clear();
            _tackle.Clear();
            _law.Clear();
            _support.Clear();
            _posseTravel.Clear();
            _jobs.Clear();
            _loot.Clear();
            _localState = null;
            Melee.Clear();   // our melee defence back to full
            _doors.Clear();
            _tables.Clear();
            _scoreboard.Clear();
            _contests.Clear(_link);
            _spectate.Stop();
            _pings.Clear(); _gifts.Clear();   // gifts nobody answered come back
            _emotes.Clear();
            _modTables.Clear(_link);
            _gamePoker.Clear();
            AppDomain.CurrentDomain.SetData("rdr2coop.puppets", null);   // stale handles could be reused by new peds
            AppDomain.CurrentDomain.SetData("rdr2coop.copies", null);
            AppDomain.CurrentDomain.SetData("rdr2coop.puppetNames", null);
            _sharedPuppets = new int[0]; _sharedCopies = new int[0]; _sharedNames = new string[0];
            _cutscenes.Stop("session ended");
            _dialogue.Stop("session ended");
            _mirror.Clear();
            ClearBubbleMirrors();
            _owned.Clear();   // migration loans: the mirrors' Clear already handed the peds back
            _owner = 0;
        }

        // From the server browser: leave this session (and stop our own server,
        // since we're joining someone else's) and join the picked room. The
        // choice is saved, so the next start goes straight back there.
        BuiltInServer StartOwnServer(string password)
        {
            var b = BuiltInServer.Start(_hostPort, password, _upnpOn, _roomName, _public && _listServer.Length > 0 ? _listServer : null, _shareAddress, out string why);
            if (why != null) { Log(why); Say(why); }
            return b;
        }

        // From the server browser: leave the room we're in and host our own
        // game again (our server, our story world).
        void HostOwn(string password)
        {
            if (string.IsNullOrEmpty(password)) password = _hostPassword;   // Enter on an empty box keeps the saved one
            if (string.IsNullOrEmpty(password)) { Say("Co-op: your game needs a room password to host"); return; }
            Log("browser: hosting our own game again");
            _link?.Dispose();
            ClearSession();
            _builtIn?.Dispose();
            _hostPassword = _password = password;
            _wantsHost = true;
            _builtIn = StartOwnServer(password);
            _inviteBannerShown = false;   // a new server: its banner again
            try
            {
                Ini.SetCoop(_iniPath, new Dictionary<string, string> { { "RunServer", "Yes" }, { "Server", "127.0.0.1" }, { "Port", _hostPort.ToString() },
                                                                       { "Password", password }, { "HostPassword", password }, { "HostPort", _hostPort.ToString() } });
            }
            catch (Exception e) { Log("couldn't save hosting to the settings file: " + e.Message); }
            Connect("127.0.0.1", _hostPort, password);
        }

        void SwitchTo(Room room, string password)
        {
            if (room.HostHere) { HostOwn(password); return; }
            Log($"browser: joining '{room.Name}' at {room.Address}:{room.Port}");
            // A name that doesn't resolve (a mistyped or expired Playit address) used to throw here, after we had
            // already left our game: check it first and stay where we are.
            try { System.Net.Dns.GetHostAddresses(room.Address); }
            catch (Exception e) when (e is System.Net.Sockets.SocketException || e is ArgumentException)
            {
                Log($"browser: can't find {room.Address}: {e.Message}");
                Say(JoinAddress.NotFoundNote(room.Address));
                return;
            }
            _link?.Dispose();
            ClearSession();
            _builtIn?.Dispose();
            _builtIn = null;
            _wantsHost = false;
            _password = password;
            try
            {
                // Password is now the room's: our own room's stays in HostPassword for coming back.
                Ini.SetCoop(_iniPath, new Dictionary<string, string> { { "Server", room.Address }, { "Port", room.Port.ToString() },
                                                                       { "Password", password }, { "RunServer", "No" },
                                                                       { "HostPassword", _hostPassword }, { "HostPort", _hostPort.ToString() } });
            }
            catch (Exception e) { Log("couldn't save the room to the settings file: " + e.Message); }
            Connect(room.Address, room.Port, password);
        }

        bool IsOwnServer(Room r)
        {
            var b = _builtIn;
            if (b == null || r.Port != b.Port) return false;
            if (!r.Lan) return r.Address == b.ListedAs;   // our own listing in the online list
            if (!System.Net.IPAddress.TryParse(r.Address, out var a)) return false;
            return System.Net.IPAddress.IsLoopback(a) ||
                   System.Net.Dns.GetHostAddresses(System.Net.Dns.GetHostName()).Any(x => x.Equals(a));
        }

        Remote RemoteFor(byte id)
        {
            if (!_remotes.TryGetValue(id, out var r))
                _remotes[id] = r = new Remote { Interp = new Interpolator(_smoothingMs) };
            return r;
        }

        // Once per player and version: a guest hears about the host's version, the host about each guest's.
        readonly HashSet<string> _versionSaid = new HashSet<string>();
        void WarnOtherVersions()
        {
            foreach (var e in _link.Roster)
            {
                if (e.Id == _link.MyId) continue;
                bool theyHost = e.Id == _link.HostId;
                if (!theyHost && !_link.IAmHost) continue;   // guests: only the host's version decides what we see
                string note = ConnectHelp.VersionNote(BuildInfo.Version, e.Build, e.Name, theyHost);
                if (note == null || !_versionSaid.Add(e.Id + "/" + (e.Build ?? "?"))) continue;
                Log($"version: {e.Name} (id {e.Id}) runs {(e.Build == null ? "a build older than 0.9.0-beta.19 (no versions in the roster)" : e.Build.Length == 0 ? "a build older than 0.9.0-beta.7" : e.Build)}; we run {BuildInfo.Version}");
                Say(note);
            }
        }

        void OnRoster()
        {
            StartTrace();
            Trace("roster");
            var ids = new HashSet<byte>(_link.Roster.Select(e => e.Id));
            WarnOtherVersions();
            foreach (var id in _remotes.Keys.Where(id => !ids.Contains(id)).ToList())
            {
                _companions.GuestLeft(id, _remotes[id].Puppet);
                _hostWorld?.OnRosterLeft(id);
                _owned.DropGuest(id, _clock.ElapsedMilliseconds);   // its migration loans end (its mirror's Clear hands the peds back)
                _loot.Drop(id);
                _jobs.Drop(id);
                _law.Drop(id);
                _support.Drop(id);
                if (_bubbleMirrors.TryGetValue(id, out var bm)) { bm.Clear(); _bubbleMirrors.Remove(id); }
                _linked.Remove(id);
                _doubles.Forget(id);
                _remotes[id].Puppet?.Delete();
                Blips.Remove(ref _remotes[id].FarBlip);
                _remotes.Remove(id);
            }
            _waypoints.OnRoster(ids);
            _tables.OnRoster(ids);
            _scoreboard.OnRoster(ids);
            _contests.OnRoster(ids, _link, _clock.ElapsedMilliseconds);
            _pings.OnRoster(ids);
            _modTables.OnRoster(ids, _link, _clock.ElapsedMilliseconds);
            _gamePoker.OnRoster(ids);
            _campfires.OnRoster(ids);
            _horseStow.OnRoster(ids);
            _tackle.OnRoster(ids);
            string who = string.Join(", ", _link.Roster.Select(e => e.Name + (e.Role == PlayerRole.Host ? " (host)" : "")));
            if (!PosseHudSettings.On) Note("Co-op: " + who);
            Log("roster: " + who);
            _party.OnRoster(_link);
            _partyList.Show(_clock.ElapsedMilliseconds);
            _lookSender.Resend();   // newcomers need our look
            _lastMountSent = 0;     // and our horse's look
        }

        // ScriptHookRDR2DotNet stops a script for good when its tick throws (F10 then
        // does nothing at all): log the error, show it, and carry on instead.
        void OnTick(object sender, EventArgs e)
        {
            try
            {
                _logs?.Tick(_clock.ElapsedMilliseconds);
                PosseHud.BeginFrame();
                HitMarker.Draw();
                try { TickBody(); }
                finally
                {
                    Feed.Tick((_browser != null && _browser.IsOpen) || PickList.IsOpen);
                    InviteBanner.Tick((_browser != null && _browser.IsOpen) || PickList.IsOpen, InviteCopied);
                }
            }
            // The loader's abort (the mod closing) goes on to the loader, which stops the script: not an error (30 Oct).
            catch (Exception ex) when (ex.GetType().Name != "ScriptAbortedException") { TickFailed(ex); }
        }

        string _lastError = "";
        long _lastErrorMs;

        void TickFailed(Exception ex)
        {
            long now = _clock.ElapsedMilliseconds;
            string key = ex.GetType().Name + ": " + ex.Message;
            TickErrors++;
            if (key == _lastError && now - _lastErrorMs < 60000) return;   // the same error every tick: once a minute
            _lastError = key;
            _lastErrorMs = now;
            Log("error in the tick: " + ex);
            Say("Co-op error: " + key + " (details in scripts\\RDR2Coop.log)");
            _logs?.OnError(now);
        }

        void TickBody()
        {
            if (_link == null) return;
            if (_travelPending) { _travelPending = false; TravelTo(_travelTo, _travelName); }
            if (_roomByName != null) JoinRoomByName();
            long now = _clock.ElapsedMilliseconds;
            long gap = _lastTickMs == 0 ? 0 : now - _lastTickMs;
            _lastTickMs = now;
            if (gap > 2000)
            {
                // The gap was ours (pause menu, alt-tab, loading): the receiver dropped the partners'
                // positions meanwhile, so give them a fresh 20 s before they count as away, and
                // models asked for just before it their 15 s again.
                Log($"tick gap {gap} ms (pause menu, alt-tab or loading)");
                foreach (var r in _remotes.Values) r.HeardMs = now;
                _mirror.AfterGap();
                foreach (var bm in _bubbleMirrors.Values) bm.AfterGap();
            }
            _missionProbe.Tick(now);
            // A cut or pan can move a held stand-in outside the shot before its next puppet update.
            // Hide immediately on the new camera frame. Hold can reveal it later after all checks.
            if (_link.IAmHost && MissionProbe.InMissionScene)
                foreach (var r in _remotes)
                    if (!MissionCompanion.Playing.Contains(r.Key)) r.Value.Puppet?.SceneStandIn.HideOutsideShot(MissionProbe.Scene);
            if (_watchdogEnabled && now >= _nextWatchdogMs) SampleWatchdog(now);
            if (_goToMission.Length > 0) GoToMission();
            _testBridge.Tick(now, BridgeSnapshot, m => { _goToMission = m; GoToMission(); }, TravelTo, DeveloperQuery);
            DevTick(now, gap);   // the dev bridge (CoopScript.Dev.cs): requests, actions, watchdog
            _missionRoles.Tick(now);
            _missionRec?.Tick(now, h => _remotes.Values.Any(r => r.Puppet != null && r.Puppet.Handle == h) ? "partner" : null);
            _missionBlock.Tick(!Sync.OwnMissionsAsGuest && _link != null && _link.State == LinkState.Connected && !_link.IAmHost, now);
            OwnMissionWarning(now);
            _tables.Tick(_link, now);
            Activities.Tick(_link, now);   // after the tables: its Busy counts theirs
            string note = _builtIn?.TakeNote();
            if (note != null) Say(note);
            var meNow = Game.Player.Character;
            // The invite banner once hosting has started, while nobody has joined yet (first in-world frames past 12 s).
            if (!_inviteBannerShown && _builtIn != null && now > 12000 && meNow != null && meNow.Exists()
                && _link != null && _link.Roster.Count <= 1 && InviteAddress() is string inviteAt)
            {
                _inviteBannerShown = true;
                InviteBanner.Show(inviteAt, 20000);
                Log("invite banner shown");
            }
            if (meNow != null && meNow.Exists())   // not over a loading screen
            {
                if (_updatedNotice != null && now > 3500) { string n = _updatedNotice; _updatedNotice = null; Say(n); }
#if !NET48
                int rosterCount = _link != null && _link.State == LinkState.Connected ? _link.Roster.Count : 0;
                bool inHostStory = _hostWorld?.InHostStory == true;
                bool canAutoReload = UpdateCheck.CanAutoReload(_remotes.Count, rosterCount, inHostStory, MissionProbe.InMissionScene || _cutscenes.HasGuestScene, _browser.IsOpen || PickList.IsOpen || _shdnOff);
                _updater?.TickReload(canAutoReload, inHostStory);
#endif
                string un = _updater?.TakeNote();
                if (un != null) Say(un);
            }
            if (meNow != null && meNow.Exists() && !PickList.IsOpen && _updater?.TakeMoved() == true)   // the new loader is in place
                PickList.Open("Co-op: restart the game", new List<(string, Action)> { ("OK, I'll restart the game", null) }, null,
                              "Co-op moved to its new loader. Close the game and start it again (Insert isn't enough). Settings stay.", 5000);
#if !NET48
            if (_shdnOff && meNow != null && meNow.Exists() && !PickList.IsOpen)
            {
                _shdnOff = false;
                PickList.Open("Co-op: restart the game", new List<(string, Action)> { ("OK, I'll restart the game", null) }, null,
                              "Co-op switched off ScriptHookRDRDotNet: your scripts\\ mods (like enRage) run through the co-op loader from now on. Close the game and start it again (Insert isn't enough).", 5000);
            }
#endif
            if (_byNameNoteLeft > 0 && meNow != null && meNow.Exists() && now > 15000 && now - _byNameNoteMs > 6000 && (_byNameNoteLeft < 3 || ENTITY.GET_ENTITY_SPEED(meNow.Handle) > 0.5f)) { _byNameNoteMs = now; _byNameNoteLeft--; Say(_byNameNote); }   // the game hides the text while you stand idle after loading: from the first move
            if (_installNoteLeft > 0 && meNow != null && meNow.Exists() && now > 20000 && now - _installNoteMs > 10000) { _installNoteMs = now; _installNoteLeft--; Say(_installNote); }
            if (PickList.IsOpen) PickList.Tick();
            if (_browser.IsOpen)
            {
                var room = _browser.Tick(_password, out string pw);
                if (room != null) SwitchTo(room, pw);
            }
            _chat.Tick(_link, now);
            PokerWatch.Tick(now);
            _cutsceneTest.Tick(now);
            _conversationTest.Tick(now);
            _softsave.Tick(now);
            PokerWatch.FrameTick();
            if (!_enrageNoticeShown && now > 20000)   // once, when the game is up: the loader found an enRage the co-op patch doesn't fit
            {
                _enrageNoticeShown = true;
                if (AppDomain.CurrentDomain.GetData("rdr2coop.enrageNotice") is string notice) { Say(notice); Log(notice); }
            }
            Trace("tick: poll");
            _link.Poll(now);
            if (_link.TakeStats() is string linkStats) Log(linkStats);
            if (gap > 2000) _explosions.Clear();   // partners' blasts kept while we were frozen: long over, not into the game now
            Trace("tick: host world");
            bool hostInScene = _remotes.TryGetValue(_link.HostId, out var sceneHost) && sceneHost.HasLast
                && now - sceneHost.HeardMs <= Authority.CutsceneAwayMs && (sceneHost.Last.Flags & StateFlags.InCutscene) != 0;
            _companions.GuestTick(_link, _party, Cutscenes.Active || _cutscenes.HasGuestScene || MissionProbe.InMissionScene || hostInScene,
                // The companion's face and outfit only while the save guard holds the guest's own saves: a save made
                // without it would keep the companion's look in the guest's story.
                _hostWorld.ChangingStory || !_hostWorld.InHostStory, now);
            _hostWorld.Tick(_link, now);   // every frame, connected or not: a dropped link takes the guest's own story back
            SceneQuiet.Update(_party.Blacked, hostInScene);   // before PauseAll and SlowMo: no time scale of ours between scenes
            PauseAll.Tick(_link, now);   // first: a partner's pause holds the time scale at 0, and nothing after it sets one
            NoSlowMo.Tick();   // only with SharedSlowMotion=No
            SlowMo.Tick(_link, now);
#if !NET48
            EnrageGuest.Tick(_link.State == LinkState.Connected && !_link.IAmHost && _link.Roster.Count > 1, now);
#endif
            if (_link.State != LinkState.Connected) return;

            var me = Game.Player.Character;
            if (me == null || !me.Exists()) return;
            byte myId = _link.MyId;
            var myPos = ToNet(me.Position);

            Trace("tick: authority");
            // Whose game runs our area?
            var others = new Dictionary<byte, OtherPlayer>();
            foreach (var kv in _remotes)
                if (kv.Value.HasLast) others[kv.Key] = new OtherPlayer { Position = kv.Value.Last.Position, Following = kv.Value.Last.Following,
                                                                         Away = now - kv.Value.HeardMs > Authority.AwayMs
                                                                                // A game in a cutscene or a loading fade goes quiet for longer: keep its area rather than
                                                                                // spawning our own people into it and theirs back on top (Kaz's "two of each NPC")
                                                                                && !((kv.Value.Last.Flags & (StateFlags.InCutscene | StateFlags.ScreenFaded)) != 0 && now - kv.Value.HeardMs < Authority.CutsceneAwayMs) };
            PlayerState? hostState = _remotes.TryGetValue(_link.HostId, out var hr) && hr.HasLast ? hr.Last : (PlayerState?)null;
            bool hostAvailable = hostState.HasValue && others.TryGetValue(_link.HostId, out var hostArea) && !hostArea.Away;
            bool canFollow = hostAvailable && _party.CanFollow(_link.HostId);
            // A guest already following the scene keeps its cast when the mission moves the host.
            bool followTransition = canFollow && _party.FollowsTransition(hostState.Value, myPos, now);
            byte owner = followTransition ? _link.HostId : Authority.Pick(myId, myPos, _link.HostId, others, _owner == 0 ? myId : _owner);
            if (Activities.Busy && !Tables.Seated) owner = myId;   // in a mini-game or activity our own game runs our area (a mod table keeps the shared world)

            // Bubbles: our own world always runs; linked players' worlds show next to it. The old area owner stays only
            // as the lead (trains, doors, law, respawn) and for the host's story missions (strict follow, as before).
            bool hostInMission = _remotes.TryGetValue(_link.HostId, out var hm) && hm.HasLast && (hm.Last.Flags & StateFlags.InMission) != 0;
            bool nearHost = owner == _link.HostId;   // the host's game runs our area (Authority's own distance), as strict follow always meant
            // Every player in the session has to have it on (StateFlags.Bubbles), or the old shared area runs for everyone
            // (someone still joining, with no state yet, doesn't flip it off for a frame).
            bool everyone = _link.Roster.Where(p => p.Id != myId).All(p => !_remotes.TryGetValue(p.Id, out var br) || !br.HasLast || (br.Last.Flags & StateFlags.Bubbles) != 0);
            bool strictFollow = Bubbles.StrictFollow(_link.IAmHost, _party.IsMember, hostInMission, nearHost)
                             || Bubbles.StrictFollowHost(_link.IAmHost, _party.IsHosting, MissionProbe.StoryMission);
            bool bubble = Sync.Bubbles && everyone && (followTransition ? _bubbleMode : !strictFollow);
            if (bubble != _bubbleMode)
            {
                Log(bubble ? "bubbles: on (our own world runs, linked players' worlds show alongside)"
                    : !Sync.Bubbles ? "bubbles: off" : !everyone ? "bubbles: off for now (not everyone in the session has [Gameplay] Bubbles=Yes)" : "bubbles: off for now (strict follow: the host's story mission)");
                if (Cutscenes.Active) _cutscenes.Stop("world sharing mode changed");
                if (bubble) _mirror.Clear(); else ClearBubbleMirrors();
                _bubbleMode = bubble;
                MirrorWorld.Bubbles = bubble;
            }
            if (bubble)
            {
                var was = new HashSet<byte>(_linked);
                _linked.Clear();
                foreach (var kv in others) if (Bubbles.Linked(myPos, kv.Value, was.Contains(kv.Key))) _linked.Add(kv.Key);
                if (followTransition) _linked.Add(_link.HostId);
                foreach (var id in _linked.Where(id => !was.Contains(id))) Log($"bubbles: linked with {_link.NameOf(id)}");
                foreach (var id in was.Where(id => !_linked.Contains(id))) { Log($"bubbles: unlinked from {(_link.NameOf(id) is var who && who != "?" ? who : $"player {id} (left)")}"); _doubles.Forget(id); if (_bubbleMirrors.TryGetValue(id, out var gone)) { gone.Clear(); _bubbleMirrors.Remove(id); } }
            }
            if (owner != _owner)
            {
                if (!bubble) { if (Cutscenes.Active) _cutscenes.Stop("area owner changed"); _mirror.Clear(); }
                if (_owner != 0 && !bubble) Note(owner == myId ? "Co-op: your game runs this area" : $"Co-op: sharing {_link.NameOf(owner)}'s world");
                string why = owner != myId || _link.IAmHost ? ""
                    : Activities.Busy && !Tables.Seated ? " (we're busy with an activity: our game runs it)"
                    : $" ({Authority.WhyOwn(myPos, _link.HostId, others, _owner == 0 ? myId : _owner)})";
                Log($"area owner {_owner} -> {owner}{why}");
                _owner = owner;
            }

            AimSender.CountShots(me.Handle, now);
            if (now - _lastSendMs >= _sendEveryMs)
            {
                _lastSendMs = now;
                Trace("tick: capture");
                var s = Capture(me, now);
                s.Following = owner == myId ? (byte)0 : owner;
                if (Sync.Bubbles) s.Flags |= StateFlags.Bubbles;
                int veh = Peds.VehicleOf(me.Handle);
                if (veh != 0)
                {
                    // Vehicle ids live in the area owner's id space.
                    if (bubble)
                    {
                        // Bubbles: every game has its own vehicles; say whose world this one is in.
                        s.VehicleOwner = myId;
                        s.VehicleId = 0;
                        if (OwnedWorld.Skip.Contains(veh))
                        {
                            foreach (var kv in _bubbleMirrors)
                            {
                                ushort vid = kv.Value.IdOfVehicle(veh);
                                if (vid != 0) { s.VehicleOwner = kv.Key; s.VehicleId = vid; break; }
                            }
                        }
                        else s.VehicleId = _owned.IdForVehicle(veh);
                    }
                    else { s.VehicleOwner = owner; s.VehicleId = owner == myId ? _owned.IdForVehicle(veh) : _mirror.IdOfVehicle(veh); }
                    s.Seat = Peds.SeatOf(veh, me.Handle);
                    // During a host story mission, don't let guests take seat -1 of a blipped mission vehicle
                    // (or any vehicle driven by the host): bump them to the first free passenger seat instead.
                    if (!_link.IAmHost && hostInMission && s.Seat == -1)
                    {
                        bool missionVeh = bubble ? _bubbleMirrors.Values.Any(m => m.IsBlippedVehicle(veh)) : _mirror.IsBlippedVehicle(veh);
                        bool hostDriving = s.VehicleId != 0 && _remotes.TryGetValue(_link.HostId, out var hvr) && hvr.HasLast
                            && hvr.Last.VehicleId == s.VehicleId && hvr.Last.Seat == -1;
                        if (missionVeh || hostDriving)
                        {
                            int maxSeats = VEHICLE.GET_VEHICLE_MAX_NUMBER_OF_PASSENGERS(veh);
                            int freeSeat = -1;
                            for (int sIdx = 0; sIdx < maxSeats; sIdx++)
                                if (VEHICLE.GET_PED_IN_VEHICLE_SEAT(veh, sIdx) == 0) { freeSeat = sIdx; break; }
                            if (freeSeat >= 0) { PED.SET_PED_INTO_VEHICLE(me.Handle, veh, freeSeat); s.Seat = (sbyte)freeSeat; }
                            else TASK.TASK_LEAVE_VEHICLE(me.Handle, veh, 0, 0);
                        }
                    }
                    if (s.Seat == -1)
                    {
                        // We drive: the game that owns the vehicle steers its real one after ours
                        // (a train by our seat alone: older versions would push it like a wagon).
                        if (!Sync.Trains || !TrainDrive.IsTrain(veh)) s.Flags |= StateFlags.Driving;
                        s.MountPosition = ToNet(Peds.Position(veh));
                        s.MountHeading = ENTITY.GET_ENTITY_ROTATION(veh, 2).Z;
                        s.Velocity = ToNet(ENTITY.GET_ENTITY_VELOCITY(veh, 0));
                    }
                }
                Activities.Outgoing(ref s);
                if (!_link.IAmHost && hostInMission && _party.CanFollow(_link.HostId) && !MissionProbe.InMissionScene && !Cutscenes.Playing)
                    _horseStow.CaptureMissionCarry(ref s, me.Handle, _link, StowedCopyId, HostMissionCarrier);
                _link.SendState(s);
                _localState = s;
            }

            Trace("tick: look");
            // Our look, when it changes (and every 15 s for anyone who joined late).
            if (_appearAs == 0 && now - _lastLookCheck > 2000)
            {
                _lastLookCheck = now;
                var look = Looks.Capture(me.Handle);
                if (_lookSender.ShouldSend(look.Signature(), now, out bool changed))
                {
                    if (changed) Log($"our look: {look.Tags.Count} pieces");
                    _link.SendAppearance(look);
                }
            }

            // Our own horse's look, while we ride it and after we get off (removing a saddle happens
            // on foot and clears ActiveHorse, so keep watching _lastMount; a horse's look is EntityLook id 0).
            if (now - _lastMountCheck > 2000)
            {
                _lastMountCheck = now;
                bool mounted = me.IsOnMount && me.CurrentMount != null && RideDouble.With == 0;   // riding double: not our horse
                int active = Game.Player.ActiveHorse != null && Peds.Exists(Game.Player.ActiveHorse.Handle) ? Game.Player.ActiveHorse.Handle : 0;
                if (_lastMount != 0 && !Peds.Exists(_lastMount)) _lastMount = 0;
                int mount = mounted ? me.CurrentMount.Handle : active != 0 ? active : _lastMount;
                if (mount != 0)
                {
                    _lastMount = mount;
                    var look = Looks.Capture(mount);
                    uint sig = look.Signature();
                    if (sig != _mountSig || now - _lastMountSent > 15000)
                    {
                        if (sig != _mountSig) Log($"our horse look: {look.Tags.Count} pieces ({(mounted ? "mounted" : "on foot")}, model {look.Model:X8})");
                        _mountSig = sig;
                        _lastMountSent = now;
                        _link.SendEntityLook(MountLookId, look);
                    }
                }
            }

            // Puppets for everyone close enough to be in a loaded area.
            var puppets = new Dictionary<byte, Puppet>();
            bool stageIntro = _link.IAmHost && _party.IsHosting && MissionProbe.InMissionScene
                && string.Equals(MissionProbe.SceneLabel, "MUD3_INT", StringComparison.OrdinalIgnoreCase);
            bool hostingParty = _link.IAmHost && _party.IsHosting;
            _owned.UpdateHuntingRabbits(hostingParty && _party.Members.Count > 0 && _missionProbe.Running == "hunting1", now);
            _horseStow.UpdateHostClaims(_owned, hostingParty ? _party.Id : 0, _missionProbe.CheckpointSerial, _party.Members);
            _mud3Rig.Update(hostingParty && (_missionProbe.Intro == "mudtown3" || stageIntro),
                hostingParty && _missionProbe.Running == "mudtown3", me.Position, now);
            var stageSpots = stageIntro ? _remotes.Values.Select(r => r.Puppet?.SceneStandIn.Anchor)
                .Where(at => at.HasValue).Select(at => at.Value).ToList() : null;
            foreach (var kv in _remotes)
            {
                var r = kv.Value;
                bool scripted = r.Puppet != null && r.Puppet.Exists && Cutscenes.Scripted.Contains(r.Puppet.Handle);
                bool stagePartner = stageIntro && _party.Members.Contains(kv.Key) && !MissionCompanion.Playing.Contains(kv.Key);
                if ((stageIntro || r.Puppet?.SceneStandIn.Active == true) && MissionProbe.InMissionScene && r.Puppet != null && r.Puppet.Exists)
                    scripted |= ANIMSCENE.IS_ENTITY_PLAYING_ANIM_SCENE(r.Puppet.Handle, MissionProbe.Scene);
                if (r.Puppet != null && r.Puppet.Exists)
                {
                    if (!scripted) _mud3Rig.Protect(r.Puppet.Handle);
                    if ((!stagePartner || scripted) && !r.Puppet.LeaveHostScene(scripted, _mud3Rig, kv.Key, now)) continue;
                }
                if (r.Puppet != null && r.Puppet.RopeTarget != 0 && (scripted || Cutscenes.Active || MissionProbe.InMissionScene))
                    r.Puppet.EndLasso(r.Puppet.RopeTarget, false);
                if (scripted)
                {
                    Blips.Remove(ref r.FarBlip);
                    if (Cutscenes.Active && Peds.Exists(r.Puppet.HorseHandle) && !Cutscenes.Scripted.Contains(r.Puppet.HorseHandle))
                    {
                        ENTITY.SET_ENTITY_VISIBLE(r.Puppet.HorseHandle, false);
                        ENTITY.SET_ENTITY_COLLISION(r.Puppet.HorseHandle, false, false);
                        r.CutsceneHid = true;
                    }
                    puppets[kv.Key] = r.Puppet;
                    continue;
                }
                bool hideForCutscene = Cutscenes.Active && !_link.IAmHost;
                if (hideForCutscene)
                {
                    if (r.Puppet != null && r.Puppet.Exists)
                    {
                        SetPuppetHidden(r.Puppet, true);
                        r.CutsceneHid = true;
                        puppets[kv.Key] = r.Puppet;
                    }
                    continue;
                }
                if (r.CutsceneHid)
                {
                    r.CutsceneHid = false;
                    if (r.Puppet != null && r.Puppet.Exists) SetPuppetHidden(r.Puppet, false);
                }
                if (!r.HasLast || (r.Puppet?.SceneStandIn.Active != true && Vec3.Distance(r.Last.Position, myPos) > PuppetRange))
                {
                    r.Puppet?.Delete();
                    r.Puppet = null;
                    FarMarker(r, kv.Key, now);
                    continue;
                }
                Blips.Remove(ref r.FarBlip);   // close enough: the puppet carries their marker
                var st = r.Interp.Sample(now);
                if (_mud3Rig.Active && !stagePartner && st.VehicleId == 0 && (st.Flags & StateFlags.Mounted) == 0)
                {
                    // The guest's true marker position still reaches MissionAssist. On the host only,
                    // place their on-foot stand-in outside the wagon before the rig spawns or takes over.
                    var requested = ToGame(st.Position);
                    var safe = _mud3Rig.SafePosition(requested, kv.Key, r.Puppet?.Handle ?? 0);
                    if (!safe.HasValue)
                    {
                        if (r.Puppet != null && r.Puppet.Exists && !_mud3Rig.Clear(r.Puppet.Position)
                            && !PED.IS_PED_ON_MOUNT(r.Puppet.Handle) && !PED.IS_PED_IN_ANY_VEHICLE(r.Puppet.Handle, false))
                        {
                            ENTITY.SET_ENTITY_COLLISION(r.Puppet.Handle, false, true);
                            r.Puppet.Delete();
                            r.Puppet = null;
                        }
                        continue;
                    }
                    if (safe.Value.DistanceTo(requested) > .05f)
                    {
                        st.Position = ToNet(safe.Value);
                        st.Velocity = new Vec3();
                    }
                    if (r.Puppet != null && r.Puppet.Exists && !_mud3Rig.Clear(r.Puppet.Position)
                        && !PED.IS_PED_ON_MOUNT(r.Puppet.Handle) && !PED.IS_PED_IN_ANY_VEHICLE(r.Puppet.Handle, false))
                        ENTITY.SET_ENTITY_COORDS(r.Puppet.Handle, safe.Value, false, false, false, false);
                }
                if (stagePartner && (r.Puppet == null || !r.Puppet.Exists) && !_mud3Rig.Clear(ToGame(st.Position)))
                {
                    var safe = _mud3Rig.SafePosition(ToGame(st.Position), kv.Key, 0);
                    if (!safe.HasValue) continue;
                    st.Position = ToNet(safe.Value);
                }
                if (r.Puppet == null || !r.Puppet.Exists || (!r.Puppet.SceneStandIn.Active && r.Puppet.PedModel != st.PedModel))
                {
                    Trace($"puppet {kv.Key}: spawn");
                    r.Puppet?.Delete();
                    r.Puppet = Puppet.Spawn(st.PedModel, ENTITY.GET_ENTITY_MODEL(me.Handle), ToGame(st.Position), st.Heading, _link.NameOf(kv.Key));
                    r.AppliedLook = 0;
                    r.AppliedWeapon = 0;
                    r.WeaponTrying = 0;   // a new stand-in gets the fast tries again
                    if (r.Puppet == null) continue;   // model still streaming; try next tick
                    _mud3Rig.Protect(r.Puppet.Handle);
                }
                if (stagePartner)
                {
                    r.Puppet.SceneStandIn.Hold(r.Puppet.Handle, me.Handle, MissionProbe.Scene, kv.Key, _party.Members.Count, now, stageSpots, _mud3Rig);
                    continue;
                }
                // Their clothes, once we have them (only for the same model).
                if (r.HasLook && r.Look.Model == r.Puppet.PedModel && r.Look.Signature() != r.AppliedLook && now - r.LookAppliedMs > 5000)   // rebuilding the clothes resets the pose: not more than once in 5 s
                {
                    Trace($"puppet {kv.Key}: look");
                    Looks.Apply(r.Puppet.Handle, r.Look);
                    r.AppliedLook = r.Look.Signature();
                    r.LookAppliedMs = now;
                    Log($"{_link.NameOf(kv.Key)}'s look applied ({r.Look.Tags.Count} pieces)");
                }
                // The weapon in their hand (the author: "add the showing of the weapons").
                if (r.Last.Weapon != 0 && r.Last.Weapon != r.LoggedWeapon) { r.LoggedWeapon = r.Last.Weapon; Log($"{_link.NameOf(kv.Key)} holds weapon {r.Last.Weapon:X8}"); }
                if ((r.Last.Pose & PoseFlags.Aiming) != 0 && !r.LoggedAim) { r.LoggedAim = true; Log($"{_link.NameOf(kv.Key)} aims (weapon {r.Last.Weapon:X8}; their stand-in holds {Peds.CurrentWeapon(r.Puppet.Handle):X8})"); }
                // A weapon the stand-in won't take (a partner's Carbine Repeater, #7) was given and equipped again every
                // 300 ms forever; each forced equip broke its walk, so it stood still and only jumped to catch up.
                // After 5 s of misses it's tried every WeaponSlowRetryMs instead, and meanwhile the stand-in holds the base gun
                // of the same kind (Puppet.ShowStandInFor) or walks empty-handed, not the gun it held before.
                if (r.Last.Weapon != r.WeaponTrying) { r.WeaponTrying = r.Last.Weapon; r.WeaponWaitSince = -1; r.WeaponSlow = false; r.WeaponSince = now; r.HandChanges = 0; }
                uint hand = Peds.CurrentWeapon(r.Puppet.Handle);
                if (hand != r.HandWas) { r.HandWas = hand; r.HandChanges++; }
                bool weaponChanged = r.Last.Weapon != r.AppliedWeapon && now - r.WeaponTryMs > (r.WeaponSlow ? WeaponSlowRetryMs : 300);
                bool disarmed = !weaponChanged && r.Last.Weapon != 0 && r.Last.Weapon == r.AppliedWeapon && now - r.WeaponTryMs > 1000
                    && (WEAPON.IS_WEAPON_A_GUN(r.Last.Weapon) || WEAPON.IS_WEAPON_BOW(r.Last.Weapon))
                    && !WEAPON.IS_WEAPON_A_GUN(Peds.CurrentWeapon(r.Puppet.Handle)) && !WEAPON.IS_WEAPON_BOW(Peds.CurrentWeapon(r.Puppet.Handle));
                if (weaponChanged || disarmed)
                {
                    r.WeaponTryMs = now;
                    if (r.Puppet.ShowWeapon(r.Last.Weapon, now))
                    {
                        if (r.Last.Weapon != 0 && r.AppliedWeapon != r.Last.Weapon)
                            Log($"weapon {r.Last.Weapon:X8} for {_link.NameOf(kv.Key)} shown in {now - r.WeaponSince} ms (their stand-in holds {Peds.CurrentWeapon(r.Puppet.Handle):X8}, hand changed {r.HandChanges} times)");
                        r.AppliedWeapon = r.Last.Weapon; r.WeaponWaitSince = -1; r.WeaponSlow = false;
                    }
                    else if (r.WeaponWaitSince < 0) r.WeaponWaitSince = now;
                    else if (!r.WeaponSlow && now - r.WeaponWaitSince > 5000)
                    {
                        uint heldBefore = Peds.CurrentWeapon(r.Puppet.Handle);
                        uint standIn = r.Puppet.ShowStandInFor(r.Last.Weapon);
                        Log($"weapon {r.Last.Weapon:X8} for {_link.NameOf(kv.Key)} not shown in 5 s (asset loaded {WEAPON._HAS_WEAPON_ASSET_LOADED(r.Last.Weapon)}, their stand-in held {heldBefore:X8}, hand changed {r.HandChanges} times); "
                            + (standIn != 0 ? $"it holds {standIn:X8} of the same kind instead" : "it walks empty-handed") + $", and theirs is tried again every {WeaponSlowRetryMs / 1000} s");
                        r.WeaponSlow = true;
                        if (standIn != 0) r.AppliedWeapon = r.Last.Weapon;   // settled: the same-kind gun stays until their weapon changes
                    }
                }
                // Set friendly fire / combat flags BEFORE Follow() so AimShots starts with the right relationship group on tick 1.
                bool ff = FriendlyFireRules.Mutual(Sync.FriendlyFire, r.Last.Pose);
                r.Puppet.SetCatchHits(ff || (bubble ? _linked.Contains(kv.Key) : owner == myId && r.Last.Following == myId));
                r.Puppet.SetFriendlyFire(ff);
                if (Visuals.Wear) Wear.Show(kv.Key, r.Puppet.Handle, r.AppliedLook, r.Last, now);   // wet, muddy or bloody clothes
                Trace($"puppet {kv.Key}: follow");
                int vehicle = VehicleFor(r.Last, kv.Key, owner, myId);
                // In a vehicle in their game but not in ours: why, every 5 s (a guest couldn't get on the host's wagon, 3 Dec).
                if (st.VehicleId != 0 && (vehicle == 0 || Peds.VehicleOf(r.Puppet.Handle) != vehicle) && now - r.SeatLogMs > 5000 && st.RidingWith == 0)
                {
                    r.SeatLogMs = now;
                    Log($"{_link.NameOf(kv.Key)} sits in vehicle {st.VehicleId} (of {VehicleWorld(st, kv.Key)}'s world) seat {st.Seat}: here {vehicle}"
                        + (vehicle != 0 ? $", seat {st.Seat} holds {(st.Seat >= -1 && st.Seat < VEHICLE.GET_VEHICLE_MAX_NUMBER_OF_PASSENGERS(vehicle) ? VEHICLE.GET_PED_IN_VEHICLE_SEAT(vehicle, st.Seat) : -2)} (their stand-in {r.Puppet.Handle}, us {me.Handle}), {Peds.Position(vehicle).DistanceTo(ToGame(st.Position)):0.0} m from them" : ""));
                }
                // Sitting behind someone (ride double): seated, not steered; its shots still show.
                if (_ride.Carry(kv.Key, r.Puppet, st, myId, _remotes.TryGetValue(st.RidingWith, out var rider) ? rider.Puppet : null, now))
                    r.Puppet.ShowShots(st, now);
                else if (!_tables.Sit(kv.Key, r.Puppet, st, now)) r.Puppet.Follow(st, now, vehicle);   // at a card table: seated there, not steered
                var cargo = st;
                if (_jobs.CarryingBounty(kv.Key)) { cargo.CarryKind = Carry.Nothing; cargo.Carrying = 0; }
                r.Puppet.Carried.Show(r.Puppet, cargo, now);
                // Their horse's saddle and coat, once their horse is here (same breed only).
                int horse = r.Puppet.HorseHandle;
                if (horse != 0 && Peds.Exists(horse) && r.HasMountLook && r.MountLook.Model == r.Puppet.HorseModel
                    && (r.MountLook.Signature() != r.AppliedMountLook || horse != r.AppliedMountHorse))
                {
                    Looks.Apply(horse, r.MountLook);
                    r.AppliedMountLook = r.MountLook.Signature();
                    r.AppliedMountHorse = horse;
                    Log($"{_link.NameOf(kv.Key)}'s horse look applied ({r.MountLook.Tags.Count} pieces)");
                }
                // Our game runs the area and they drive one of our real vehicles:
                // it follows the copy they steer in their game (a train by its speed alone).
                bool ourVehicle = VehicleWorld(r.Last, kv.Key) == myId;   // the vehicle is ours: they drive its copy (or our area's one)
                bool train = ourVehicle && vehicle != 0 && TrainDrive.IsTrain(vehicle);
                if (train && Sync.Trains && VEHICLE.GET_PED_IN_VEHICLE_SEAT(vehicle, -1) == r.Puppet.Handle) TrainDrive.FollowDriver(vehicle, st);
                bool missionDriverProtected = _link.IAmHost && MissionProbe.StoryMission && MAP._DOES_ENTITY_HAVE_BLIP(vehicle)
                    && (PED.IS_PED_IN_VEHICLE(me.Handle, vehicle, false) || VEHICLE.GET_PED_IN_VEHICLE_SEAT(vehicle, -1) != r.Puppet.Handle);
                if (ourVehicle && vehicle != 0 && !train && !missionDriverProtected && (st.Flags & StateFlags.Driving) != 0
                    && VEHICLE.GET_PED_IN_VEHICLE_SEAT(vehicle, -1) == r.Puppet.Handle)
                {
                    var target = ToGame(st.MountPosition);
                    // A boat goes along on OUR water: the driver's game can have the water metres higher or lower (30 Oct).
                    if (VEHICLE.IS_THIS_MODEL_A_BOAT(ENTITY.GET_ENTITY_MODEL(vehicle)) && MirrorWorld.WaterAt(target, out float water)) target = new Vector3(target.X, target.Y, water);
                    VehicleSteer.Glide(vehicle, ENTITY.GET_ENTITY_MODEL(vehicle), target, Peds.Position(vehicle), ToGame(st.Velocity),
                        st.MountHeading, !VEHICLE.IS_THIS_MODEL_A_BOAT(ENTITY.GET_ENTITY_MODEL(vehicle)),
                        VEHICLE.IS_DRAFT_VEHICLE(vehicle), r.Puppet.Handle, ref r.LastDriveMs, now);
                }
                if (now - r.ShownCheckMs > 1000) { r.ShownCheckMs = now; ShowStandIn(r, kv.Key); }
                if (r.Puppet == null) continue;   // rebuilt: a new stand-in next tick
                Trace($"puppet {kv.Key}: catch hits");
                puppets[kv.Key] = r.Puppet;
            }
            // The browser has the keys. In a mini-game or activity (a card table, fishing, the bath...) no ride starts
            // (and F stays the game's): it counts as being down.
            if (!_browser.IsOpen) _ride.Tick(me.Handle, _down.IsDown || Activities.Busy, puppets, id => _remotes[id].Last, _link, now);
            Trace("tick: share with enRage");
            ShareWithEnrage(puppets.Where(kv => kv.Value.Exists).Select(kv => (kv.Value.Handle, _link.NameOf(kv.Key))), (bubble ? _bubbleMirrors.Values.SelectMany(m => m.CopyHandles()) : _mirror.CopyHandles()).Concat(Carrying.Copies), now);

            Melee.Tick(Sync.Brawling && !bubble && owner != myId);

            if (_link.IAmHost)
            {
                _cutscenes.PrepareHostParts(_missionProbe.Running ?? _missionProbe.Intro ?? MissionProbe.TestMission, _party.IsHosting, _link.Roster.Count, _owned);
                // The first shared cast must include companions who were guest-controlled in combat.
                if (MissionProbe.InMissionScene) _companions.YieldToScene(RemotePuppet);
            }
            if (bubble)
            {
                BubbleTick(me, myId, myPos, owner, puppets, others, followTransition, now);
            }
            else if (owner == myId)
            {
                if (!_mirror.Empty) { if (Cutscenes.Active) _cutscenes.Stop("area owner changed"); _mirror.Clear(); }   // copies belong to a follower only, whatever path made us the owner
                var followers = new Dictionary<byte, Puppet>();
                var positions = new List<Vec3>();
                foreach (var kv in puppets)
                {
                    if (_remotes[kv.Key].Last.Following != myId) continue;
                    followers[kv.Key] = kv.Value;
                    positions.Add(_remotes[kv.Key].Last.Position);
                }
                Trace("tick: owned area");
                _owned.Tick(_link, followers, puppets.Values, positions, now, id => _remotes.TryGetValue(id, out var pr) && pr.HasLast ? pr.Last.Pose : PoseFlags.None);
                _law.OwnerTick(_link, followers, now);
                _doors.Tick(_link, owner, positions, now);
                Trace("tick: posse combat");
                TickPosseCombat(followers, myId, now);
                Trace("tick: take hits");
                foreach (var kv in followers)
                {
                    kv.Value.TakeHitsSplit(me.Handle, out int npcDmg, out int myDmg, out int bone);
                    if (npcDmg > 0) _link.SendHit(kv.Key, 0, (short)Math.Min(npcDmg, short.MaxValue), bone, PED.IS_PED_RAGDOLL(kv.Value.Handle) ? Hit.RagdollFlag : 0u);
                    if (myDmg > 0) SendFriendlyFireHit(kv.Key, myDmg, bone, me.Handle);
                }
                if (Sync.FriendlyFire)
                {
                    foreach (var kv in puppets)
                    {
                        if (followers.ContainsKey(kv.Key)) continue;
                        kv.Value.TakeHitsSplit(me.Handle, out _, out int myDmg, out int bone);
                        if (myDmg > 0) SendFriendlyFireHit(kv.Key, myDmg, bone, me.Handle);
                    }
                }
            }
            else
            {
                Trace("tick: mirror");
                _posse.Clear();
                _mirror.Tick(_link, owner, puppets, now);
                _doors.Tick(_link, owner, null, now);
                if (Sync.FriendlyFire)
                {
                    foreach (var kv in puppets)
                    {
                        kv.Value.TakeHitsSplit(me.Handle, out _, out int myDmg, out int bone);
                        if (myDmg > 0) SendFriendlyFireHit(kv.Key, myDmg, bone, me.Handle);
                    }
                }
            }
            _law.SharedTick(_link, owner, bubble || owner == myId, _down.IsDown, PossePeer, now);
            _law.FollowerTick(!bubble && owner != myId, now);   // another game's area: its owner judges our crimes there
            CheckFriendlyFireLanded(me, now);
            Trace("tick: explosions");
            _explosions.Tick(_link, me, owner, puppets, id => _remotes.TryGetValue(id, out var x) && x.HasLast ? x.Last : (PlayerState?)null, now);
            _campfires.Tick(_link, me, id => _remotes.TryGetValue(id, out var x) && x.HasLast ? x.Last : (PlayerState?)null, now);
            _horseStow.Tick(_link, puppets, now, StowedCopyId, HostMissionCarrier, hostInMission && _party.CanFollow(_link.HostId));
            _tackle.Tick(_link, me.Handle, puppets, now);

            Trace("tick: party");
            _party.Tick(_link, TableGames.Busy || !hostAvailable ? null : hostState, now, followTransition);   // at a table: no fading or fetching us
            Trace("tick: cutscenes");
            if (_link.IAmHost) _cutscenes.HostTick(_link, _owned, _missionProbe.Running ?? _missionProbe.Intro ?? MissionProbe.TestMission, _party.IsHosting, now);
            else
            {
                bool watch = canFollow && (_party.Near || followTransition)
                    && (hostState.Value.Flags & (StateFlags.Downed | StateFlags.Dead)) == 0;
                _cutscenes.GuestTick(watch, bubble ? BubbleMirror(_link.HostId) : _mirror,
                    id => _remotes.TryGetValue(id, out var cr) && cr.Puppet != null && cr.Puppet.Exists ? cr.Puppet.Handle : 0,
                    _link.HostId, now, hostAvailable && (hostState.Value.Flags & StateFlags.InCutscene) != 0);
            }
            Trace("tick: mission dialogue");
            if (_link.IAmHost) _dialogue.HostTick(_link, _missionProbe.Running, _party.IsHosting, now);
            else _dialogue.GuestTick(_party.IsMember && _party.Near, bubble ? BubbleMirror(_link.HostId) : _mirror, id => _remotes.TryGetValue(id, out var dr) && dr.Puppet != null && dr.Puppet.Exists ? dr.Puppet.Handle : 0, _link.HostId, now);
            Trace("tick: mission objectives");
            if (_link.IAmHost) _objectives.HostTick(_link, _missionProbe.Running ?? MissionDialogue.TestMission, _party.IsHosting, now,
                _missionProbe.Running ?? _missionProbe.Intro, _missionProbe.FailedMission);
            else _objectives.GuestTick(_party.IsMember, _link.HostId, _link.NameOf(_link.HostId), now);
            Trace("tick: enRage link");
            _enrage.Tick(_link, _down.IsDown, now);
            if (bubble) { if (_linked.Contains(_link.HostId) && !TableGames.Busy) _enrage.DrawNames(_link.HostId, BubbleMirror(_link.HostId).HandleOf); }
            else if (owner != myId && !TableGames.Busy) _enrage.DrawNames(owner, _mirror.HandleOf);
            Trace("tick: waypoints");
            _waypoints.Tick(_link, now);
            _posseTravel.Tick(_link, TravelBlocked, now);
            Trace("tick: mission assist");
            if (_link.IAmHost) _env.HostTick(_link, now);
            if (_link.IAmHost) _assist.HostTick(_link, _party.Id, ActiveMissionGuest, now);
            else _assist.GuestTick(_link, _party.IsMember ? _party.Id : 0, hostAvailable ? hostState : null, now);
            bool hostCombat = _link.IAmHost && (PED.IS_PED_IN_COMBAT(me.Handle, 0) || _owned.CombatNear(me.Position, 60f, now));
            _companions.HostTick(_link, _party, _missionProbe.Running ?? _missionProbe.Intro, id => _remotes.TryGetValue(id, out var x) && x.HasLast ? x.Last : (PlayerState?)null,
                                 RemotePuppet, hostCombat, now);   // no-op unless we're the host mid-mission in combat

            Trace("tick: down");
            // Down / revive.
            uint retryParty = _party.IsMember && !_link.IAmHost ? _party.Id : 0;
            if (_hostRetries.Observe(_link.HostId, retryParty, hostState?.CheckpointSerial ?? 0)
                && _down.IsDown && canFollow)
                _down.GetUp(null, "mission checkpoint restarted"); // MissionParty handles following the host's new position.
            Vector3? ownerPos = owner != myId && _remotes.TryGetValue(owner, out var or) && or.HasLast ? ToGame(or.Last.Position) : (Vector3?)null;
            bool ownerHidden = owner != myId && _remotes.TryGetValue(owner, out var oh) && oh.HasLast && (oh.Last.Flags & (StateFlags.InCutscene | StateFlags.ScreenFaded)) != 0;
            // Party down (26 Oct): everyone in the session can go down; the game's own death only once all are down.
            // During a host story mission, only nearby party members count so distant players can't stall mission retry.
            var partnerIds = _link.Roster.Where(p => p.Id != myId).Select(p => p.Id).ToList();
            if (_link.IAmHost && MissionProbe.StoryMission && _party.IsHosting)
            {
                partnerIds = partnerIds.Where(id => _party.Members.Contains(id)
                    && _remotes.TryGetValue(id, out var pr) && pr.HasLast
                    && Vec3.Distance(pr.Last.Position, myPos) <= Authority.LeaveRadius).ToList();
            }
            bool allOthersDown = partnerIds.Count > 0 && PartyDown.AllDown(partnerIds.Select(id => _remotes.TryGetValue(id, out var dr) && dr.HasLast && (dr.Last.Flags & (StateFlags.Downed | StateFlags.Dead)) != 0));
            bool fight = bubble ? _owned.ArmedCombatNear(me.Position, 60f, now) || _bubbleMirrors.Values.Any(m => m.CombatNear(me.Position, 150f))
                       : owner != myId ? _mirror.CombatNear(me.Position, 150f) : _owned.ArmedCombatNear(me.Position, 60f, now);   // fist fights don't keep anyone down
            if (!TableGames.Busy) _down.Tick(owner != myId, ownerPos, fight, ownerHidden, _link.NameOf(owner), partnerIds.Count, allOthersDown, now);
            if (_localState.HasValue) _support.Tick(_link, _localState.Value, PossePeer, _down, now);
            _jobs.Tick(_link, _owned, JobPeer, id => _remotes.TryGetValue(id, out var peer) ? peer.Puppet : null, _down.IsDown, now, HostCopyId);
            _spectate.Tick(_down.IsDown || me.IsDead, _link, id => _remotes.TryGetValue(id, out var sr) && sr.Puppet != null && sr.Puppet.Exists ? sr.Puppet.Handle : 0, now);
            var downed = DownedNear();
            if (downed != 0 && now - _lastRevivePrompt > 2000)
            {
                _lastRevivePrompt = now;
                Say($"Co-op: press {_reviveKey} to revive {_link.NameOf(downed)}");
            }
            Trace("tick: party list");
            if (!_browser.IsOpen && !PickList.IsOpen && !_party.Blacked)
            {
                if (PosseHudSettings.On && !_partyList.ShowingDetails(now))
                {
                    if (!Chat.Typing && !Activities.Busy && !TableGames.Busy && !HostWorld.Swapping)
                        _posseHud.Tick(_link, myPos, id => _remotes.TryGetValue(id, out var pl) && pl.HasLast
                            && now - pl.HeardMs <= Authority.AwayMs ? pl.Last : (PlayerState?)null,
                            _companions.RoleOf, _down.IsDown || me.IsDead ? (byte)0 : downed, _reviveKey.ToString(),
                            Feed.RoleBadge, _jobs.Book.Active ? _jobs.Objective : _objectives.ActiveText, now);
                }
                else if (!Cutscenes.Playing)
                    _partyList.Tick(_link, id => _remotes.TryGetValue(id, out var pl) && pl.HasLast ? pl.Last : (PlayerState?)null, me, _down.IsDown, now);
            }
            if (Visuals.Names && !TableGames.Busy && !Cutscenes.Playing && !_party.Blacked)
                NameTags.Draw(puppets, _link.NameOf, me.Position);
            Kills.Tick(_link, bubble || owner == myId, me.Handle, puppets, _owned, now);
            _scoreboard.Tick(_link, now, _contests.Showing);   // the contest panel has the slot while it shows
            _contests.Tick(_link, myPos, now);
            _pings.Tick(_link, me, now); _gifts.Tick(_link, now);
            if (_localState.HasValue) _loot.Tick(_link, _localState.Value, PossePeer, now);
            _emotes.Tick(_link, me.Handle, _down.IsDown, puppets, now);
            _gamePoker.Tick(_link, myPos, id => _remotes.TryGetValue(id, out var gt) && gt.HasLast ? gt.Last.Position : (Vec3?)null, now);
            _modTables.Tick(_link, myPos, id => _remotes.TryGetValue(id, out var tr) && tr.HasLast ? tr.Last.Position : (Vec3?)null, _down.IsDown, _browser.IsOpen, now);
            Trace("tick: end");
        }

        // enRage (with its co-op patch) reads these from the script domain: the
        // other players' characters count as "you" (with their names, for
        // per-player grudges), copies count as nobody. New arrays each time
        // (never edited in place); only when they change.
        long _lastShareMs;
        int[] _sharedPuppets = new int[0], _sharedCopies = new int[0];
        string[] _sharedNames = new string[0];

        void ShareWithEnrage(IEnumerable<(int handle, string name)> puppets, IEnumerable<int> copies, long now)
        {
            if (now - _lastShareMs < 250) return;
            _lastShareMs = now;
            var list = puppets.OrderBy(p => p.handle).ToList();
            var p2 = list.Select(p => p.handle).ToArray();
            var names = list.Select(p => p.name).ToArray();
            var c = copies.OrderBy(h => h).ToArray();
            AppDomain.CurrentDomain.SetData("rdr2coop.myName", _link.NameOf(_link.MyId));
            if (!names.SequenceEqual(_sharedNames)) { _sharedNames = names; AppDomain.CurrentDomain.SetData("rdr2coop.puppetNames", names); }
            if (!p2.SequenceEqual(_sharedPuppets)) { _sharedPuppets = p2; AppDomain.CurrentDomain.SetData("rdr2coop.puppets", p2); }
            if (!c.SequenceEqual(_sharedCopies)) { _sharedCopies = c; AppDomain.CurrentDomain.SetData("rdr2coop.copies", c); }
        }

        // Use the same player positions and reach that both participants validate during the revive.
        // A downed stand-in can roll or settle locally while its player is stationary.
        byte DownedNear() => _localState.HasValue
            ? SupportRules.NearestDown(_localState.Value, _remotes.Keys, PossePeer) : (byte)0;

        Puppet RemotePuppet(byte id) => _remotes.TryGetValue(id, out var r) ? r.Puppet : null;

        void TickPosseCombat(IDictionary<byte, Puppet> partners, byte myId, long now) =>
            _posse.Tick(partners, myId, _link.IAmHost, _down.IsDown, id => _remotes.TryGetValue(id, out var pc)
                && pc.HasLast && now - pc.HeardMs <= Authority.AwayMs ? pc.Last : (PlayerState?)null, _link.NameOf, now);

        MirrorWorld ReceivedWorld(byte id) => _bubbleMode ? (_bubbleMirrors.TryGetValue(id, out var m) ? m : null) : id == _owner ? _mirror : null;

        // The local vehicle (real when our game runs the area, else a copy) a
        // remote player says they sit in, if we share the same area owner.
        MirrorWorld BubbleMirror(byte id)
        {
            if (!_bubbleMirrors.TryGetValue(id, out var m)) _bubbleMirrors[id] = m = new MirrorWorld(_smoothingMs);
            return m;
        }

        void ClearBubbleMirrors()
        {
            _doubles.ShowAll();
            _crowd.Clear();
            foreach (var m in _bubbleMirrors.Values) m.Clear();
            _bubbleMirrors.Clear();
            _linked.Clear();
            OwnedWorld.Skip.Clear();
        }

        // Bubbles: our own world for the linked players, their worlds as copies, the lead's jobs (law, doors) as before,
        // and the crowd rule: near a higher-priority linked player our game stops spawning ambient life and retires its
        // own off-screen ambient people there (never one on screen, fighting, fleeing, tied or dead).
        void BubbleTick(Ped me, byte myId, Vec3 myPos, byte lead, Dictionary<byte, Puppet> puppets, Dictionary<byte, OtherPlayer> others, bool followTransition, long now)
        {
            var linkedPuppets = puppets.Where(kv => _linked.Contains(kv.Key)).ToDictionary(kv => kv.Key, kv => kv.Value);
            var positions = linkedPuppets.Keys.Select(id => _remotes[id].Last.Position).ToList();
            // A linked game whose world stopped arriving (a cutscene, a loading screen, a stall): its copies go and it
            // stops counting for the crowd and the trains, until its world comes again.
            var live = new HashSet<byte>();
            foreach (byte id in _linked)
            {
                var m = BubbleMirror(id);
                if (now - m.NewestMs <= StaleWorldMs) { live.Add(id); continue; }
                // The local scene can still own these actors while the host's world stream is paused.
                if (id == _link.HostId && followTransition && _cutscenes.HasGuestScene) continue;
                if (!m.Empty) { m.Clear(); Log($"bubbles: {_link.NameOf(id)}'s world stopped arriving: their copies removed until it does"); }
            }
            OwnedWorld.Skip.Clear();
            foreach (var m in _bubbleMirrors.Values) OwnedWorld.Skip.UnionWith(m.MadeHandles());
            OwnedWorld.Skip.UnionWith(_doubles.Hidden);   // our people hidden as doubles: never sent either
            Trace("tick: owned (bubbles)");
            _owned.Tick(_link, linkedPuppets, puppets.Values, positions, now, id => _remotes.TryGetValue(id, out var pr) && pr.HasLast ? pr.Last.Pose : PoseFlags.None);
            if (_link.IAmHost) TickPosseCombat(linkedPuppets, myId, now);
            else _posse.Clear();
            foreach (var kv in linkedPuppets)
            {
                kv.Value.TakeHitsSplit(me.Handle, out int npcDmg, out int myDmg, out int bone, OwnedWorld.Skip);   // our NPCs hurting their stand-in: theirs to feel (copies' hits are their own games')
                if (npcDmg > 0) _link.SendHit(kv.Key, 0, (short)Math.Min(npcDmg, short.MaxValue), bone, PED.IS_PED_RAGDOLL(kv.Value.Handle) ? Hit.RagdollFlag : 0u);
                if (myDmg > 0) SendFriendlyFireHit(kv.Key, myDmg, bone, me.Handle);
            }
            if (lead == myId) { _law.OwnerTick(_link, linkedPuppets, now); _doors.Tick(_link, lead, positions, now); }
            else _doors.Tick(_link, lead, null, now);
            Trace("tick: mirrors (bubbles)");
            foreach (byte id in live) BubbleMirror(id).Tick(_link, id, puppets, now);
            Trace("tick: doubles (bubbles)");
            _doubles.Tick(_link, _owned, live, BubbleMirror, myPos, now);

            var linkedOthers = others.Where(kv => live.Contains(kv.Key)).ToDictionary(kv => kv.Key, kv => kv.Value);
            int horse = Game.Player.ActiveHorse?.Handle ?? 0, mount = me.IsOnMount && me.CurrentMount != null ? me.CurrentMount.Handle : 0;
            var keep = new HashSet<int>(puppets.Values.SelectMany(p => new[] { p.Handle, p.HorseHandle })) { me.Handle, horse, mount, PED._GET_LAST_MOUNT(me.Handle) };
            Trace("tick: crowd (bubbles)");
            _crowd.Tick(myId, myPos, _link.HostId, linkedOthers, keep, new List<Vec3>(positions) { myPos }, now);
        }

        int VehicleFor(PlayerState st, byte remoteId, byte owner, byte myId)
        {
            if (st.VehicleId == 0) return 0;
            byte inWorld = VehicleWorld(st, remoteId);
            if (inWorld == myId) return _owned.VehicleHandle(st.VehicleId);   // one of ours: they sit in (or drive) our real one
            if (_bubbleMode) return _linked.Contains(inWorld) ? BubbleMirror(inWorld).VehicleHandle(st.VehicleId) : 0;
            return inWorld == owner ? _mirror.VehicleHandle(st.VehicleId) : 0;
        }

        // Whose world a player's vehicle id is in, in either mode (older versions send no owner: their area owner's).
        static byte VehicleWorld(PlayerState st, byte remoteId) => st.VehicleOwner != 0 ? st.VehicleOwner : st.Following != 0 ? st.Following : remoteId;

        // Our shot on a partner's stand-in: theirs to feel, only when both of us have friendly fire on.
        void SendFriendlyFireHit(byte targetId, int damage, int bone, int meHandle)
        {
            if (!_remotes.TryGetValue(targetId, out var tr) || !tr.HasLast || !FriendlyFireRules.Mutual(Sync.FriendlyFire, tr.Last.Pose)) return;
            uint weapon = Peds.CurrentWeapon(meHandle);
            if (weapon == 0) weapon = FriendlyFireRules.Unarmed;   // a weapon hash marks a player-to-player hit (0 and Hit.RagdollFlag are NPC hits)
            short capped = (short)Math.Min(damage, Hit.MaxDamage);
            _link.SendHit(targetId, 0, capped, bone, weapon);
            Log($"friendly fire: hit {_link.NameOf(targetId)} for {capped} (weapon {weapon:X8}, bone {bone})");
        }

        // A partner's shot on us: its bullet is fired at the hit bone for the game's own impact and flinch.
        // Half a second later we check it landed; if it missed (cover, a bone that moved), the damage goes in directly.
        struct FfCheck { public int Health, Damage, Bone, Inflictor; public long AtMs; public bool Applied; }
        readonly List<FfCheck> _ffChecks = new List<FfCheck>();
        readonly GuestCheckpointRetries _hostRetries = new GuestCheckpointRetries();

        ushort StowedCopyId(byte partner, int handle, bool includeOrdinary)
        {
            if (_bubbleMode) return _bubbleMirrors.TryGetValue(partner, out var mirror) ? mirror.IdOfPed(handle, includeOrdinary) : (ushort)0;
            return partner == _owner && _owner != _link.MyId ? _mirror.IdOfPed(handle, includeOrdinary) : (ushort)0;
        }

        byte? HostMissionCarrier(ushort id)
        {
            byte host = _link.HostId;
            if (_bubbleMode) return _bubbleMirrors.TryGetValue(host, out var mirror) ? mirror.MissionCarrierOf(id) : null;
            return _owner == host ? _mirror.MissionCarrierOf(id) : null;
        }

        void CheckFriendlyFireLanded(Ped me, long now)
        {
            if (_ffChecks.Count == 0) return;
            for (int i = _ffChecks.Count - 1; i >= 0; i--)
            {
                var c = _ffChecks[i];
                if (now - c.AtMs < 500) continue;
                _ffChecks.RemoveAt(i);
                if (me == null || !me.Exists()) continue;
                int health = ENTITY.GET_ENTITY_HEALTH(me.Handle);
                if (!c.Applied && health >= c.Health && !me.IsDead)
                {
                    PED.APPLY_DAMAGE_TO_PED(me.Handle, c.Damage, 0, c.Bone, Peds.Exists(c.Inflictor) ? c.Inflictor : 0);
                    Log($"friendly fire: the bullet missed, damage applied directly (health {c.Health} -> {ENTITY.GET_ENTITY_HEALTH(me.Handle)})");
                }
                else Log($"friendly fire: health {c.Health} -> {health}");
            }
        }

        // A hit on one of our NPCs (when our game runs the area), a partner's friendly-fire shot on us,
        // or an NPC in someone else's game hitting our character (EntityId 0).
        long _hitLogMs, _hitReactMs = -2000;
        void OnHit(byte from, Hit hit)
        {
            if (!Hit.Sane(hit.Damage)) return;
            long nowMs = _clock.ElapsedMilliseconds;
            if (nowMs - _hitLogMs > 1000) { _hitLogMs = nowMs; Log($"hit from {_link.NameOf(from)}: entity {hit.EntityId}, damage {hit.Damage} (we run area {_owner}, they follow {(_remotes.TryGetValue(from, out var rr) && rr.HasLast ? rr.Last.Following : -1)})"); }
            if (hit.EntityId != 0)
            {
                // Only players in our area can shoot our NPCs.
                if (_remotes.TryGetValue(from, out var r) && r.HasLast && (_bubbleMode ? _linked.Contains(from) : _owner == _link.MyId && r.Last.Following == _link.MyId))
                {
                    int victim = _owned.PedOf(hit.EntityId);
                    var pursuit = _link.IAmHost && _missionProbe.Running == "winter2"
                        ? Winter2ReturnRide.Hit(victim, !MissionProbe.InMissionScene && ActiveMissionGuest(from).HasValue)
                        : PursuitHit.Unrelated;
                    if (pursuit == PursuitHit.Protected) return;
                    // Burning here: our fire burns it (a partner's fire bottle is made here too), so their copy's burns would count twice.
                    if (Sync.Explosions && Peds.Exists(victim) && FIRE.IS_ENTITY_ON_FIRE(victim)) return;
                    _law.BeforeGuestHit(from, victim, nowMs);   // the crime is theirs, not ours
                    _owned.ApplyHit(hit, r.Puppet, _remotes.Values.Where(x => x.Puppet != null).Select(x => x.Puppet), from, nowMs, pursuit);
                    _law.AfterGuestHit(from, victim, nowMs);
                }
                return;
            }
            var me = Game.Player.Character;
            if (me == null || !me.Exists() || me.IsDead) return;
            if (FriendlyFireRules.IsPartnerHit(hit))
            {
                // Friendly fire from a partner: requires FriendlyFire=Yes on our side too.
                bool hasShooter = _remotes.TryGetValue(from, out var sr) && sr.HasLast;
                bool busy = TableGames.Busy || Activities.Busy || MissionProbe.InMissionScene || Cutscenes.Playing;
                bool mutual = hasShooter && FriendlyFireRules.Mutual(Sync.FriendlyFire, sr.Last.Pose);
                if (!hasShooter || !FriendlyFireRules.CanAccept(mutual, _down.IsDown || me.IsDead, busy, sr.Last.Position, ToNet(me.Position)))
                {
                    if (!mutual) Log($"friendly fire: ignored hit from {_link.NameOf(from)} (needs FriendlyFire on both sides)");
                    return;
                }
                int dmg = FriendlyFireRules.EffectiveDamage(hit.Damage, hit.Bone);
                if (dmg <= 0) return;
                Log($"friendly fire: {_link.NameOf(from)} hit us for {dmg} (weapon {hit.Weapon:X8}, bone {hit.Bone})");
                int inflictor = sr.Puppet != null && sr.Puppet.Exists ? sr.Puppet.Handle : 0;
                sr.Puppet?.FlashThreat(me.Position);
                if (_down.WouldFinish(dmg)) { _down.GoDown($"shot by {_link.NameOf(from)}"); return; }
                bool shotFx = false;
                var check = new FfCheck { Health = ENTITY.GET_ENTITY_HEALTH(me.Handle), Damage = dmg, Bone = hit.Bone, Inflictor = inflictor, AtMs = nowMs };
                if (inflictor != 0 && WEAPON.IS_WEAPON_VALID(hit.Weapon) && (WEAPON.IS_WEAPON_A_GUN(hit.Weapon) || WEAPON.IS_WEAPON_BOW(hit.Weapon)))
                {
                    // Shoot a full-damage bullet through the actual hit bone (default ID_SKEL_SPINE3 = 14413) from the
                    // shooter's direction so RDR2 plays the real impact, flinch, blood, and directional hit feedback.
                    int targetBone = hit.Bone != 0 ? hit.Bone : 14413;
                    var hitPt = PED.GET_PED_BONE_COORDS(me.Handle, targetBone, 0f, 0f, 0f);
                    var dir = sr.Puppet.Position - me.Position;
                    dir.Z = 0f;
                    float len = dir.Length();
                    var unit = len > 0.1f ? dir * (1f / len) : new Vector3(1f, 0f, 0f);
                    var fromPos = hitPt + unit * Math.Min(Math.Max(len, 0.8f), 2.5f);
                    var toPos = hitPt - unit * 0.6f;
                    MISC.SHOOT_SINGLE_BULLET_BETWEEN_COORDS(fromPos, toPos, dmg, true, hit.Weapon, inflictor, true, false, -1f, false);
                    shotFx = true;
                }
                if (!shotFx) { PED.APPLY_DAMAGE_TO_PED(me.Handle, dmg, 0, hit.Bone, inflictor); check.Applied = true; }
                if (_ffChecks.Count >= 16) _ffChecks.RemoveAt(0);
                _ffChecks.Add(check);
                return;
            }
            // Only the game that runs our area has NPCs that can reach us.
            if ((_bubbleMode ? !_linked.Contains(from) : from != _owner) || _down.IsDown || TableGames.Busy) return;   // the card games make us invincible at the table too
            if (_down.WouldFinish(hit.Damage)) { _down.GoDown($"hit by an NPC in {_link.NameOf(from)}'s game"); return; }
            PED.APPLY_DAMAGE_TO_PED(me.Handle, hit.Damage, 0, hit.Bone, 0);
            bool ragdollFlag = (hit.Weapon & Hit.RagdollFlag) != 0;
            var react = HitReaction.Decide(hit.Damage, me.MaxHealth, ragdollFlag, nowMs, ref _hitReactMs);
            if (react != HitReactionKind.None && !me.IsOnMount && !PED.IS_PED_IN_ANY_VEHICLE(me.Handle, false) && !PED.IS_PED_RAGDOLL(me.Handle))
            {
                if (react == HitReactionKind.Ragdoll) PED.SET_PED_TO_RAGDOLL(me.Handle, 600, 1200, 0, false, false, null);
                else { PED.SET_PED_TO_RAGDOLL(me.Handle, 250, 450, 3, false, false, null); CAM.SHAKE_GAMEPLAY_CAM("SMALL_EXPLOSION_SHAKE", 0.25f); }
                Log($"hit reaction: {react} (damage {hit.Damage}/{me.MaxHealth}, standInRagdoll {ragdollFlag})");
            }
        }

        PlayerState Capture(Ped me, long now)
        {
            var s = new PlayerState
            {
                Seq = ++_seq,
                TimeMs = (int)now,
                PedModel = _appearAs != 0 ? _appearAs : ENTITY.GET_ENTITY_MODEL(me.Handle),
                Position = ToNet(me.Position),
                Heading = me.Heading,
                Velocity = ToNet(me.Velocity),
            };
            if (me.IsDead) s.Flags |= StateFlags.Dead;
            if (MissionProbe.InMissionScene) s.Flags |= StateFlags.InCutscene;
            if (MissionProbe.StoryMission) s.Flags |= StateFlags.InMission;
            if (_link.IAmHost && MissionProbe.GlobalsOk) s.CheckpointSerial = _missionProbe.CheckpointSerial;
            if (!TableGames.Busy && !me.IsDead && !_down.IsDown && !CAM.IS_DEATH_FAIL_CAMERA_RUNNING() && (CAM.IS_SCREEN_FADED_OUT() || CAM.IS_SCREEN_FADING_OUT()))
                s.Flags |= StateFlags.ScreenFaded;   // a table game's fades aren't a mission's, nor is a death screen: partners don't black out for it
            if (_down.IsDown) s.Flags |= StateFlags.Downed;

            var horse = me.IsOnMount ? me.CurrentMount : null;
            if (horse != null && horse.Exists())
            {
                s.Flags |= StateFlags.Mounted;
                s.MountModel = ENTITY.GET_ENTITY_MODEL(horse.Handle);
                s.MountPosition = ToNet(horse.Position);
                s.MountHeading = horse.Heading;
                s.Velocity = ToNet(horse.Velocity);
            }
            _ride.Fill(ref s);   // behind a partner on their horse: sent on foot, RidingWith set
            if (s.Mounted && _link.Roster.Count > 1) _horseStow.PublishedMount = horse.Handle;
            s.Weapon = WeaponInHand(me.Handle);
            s.Health = _partyList.Health(me.Handle, now);
            s.Pose |= Stance.Read(me.Handle, now);
            if (Sync.FriendlyFire) s.Pose |= PoseFlags.FriendlyFire;
            AimSender.Capture(ref s);
            if (Visuals.Wear) Wear.Ours(me.Handle, now, ref s);
            if (Visuals.Emotes) s.Scenario = Emotes.Ours(me.Handle, now);
            Carrying.Capture(me.Handle, s.Mounted ? horse.Handle : 0, ref s, now);
            return s;
        }

        // A guest whose own game is in a story mission (a save in chapter 1, which runs as one long mission, mid-mission,
        // or the host's story restored here mid-mission): the block only stops missions starting, so that mission ran on
        // under the host's (bug #4; 21 of 85 installs on 3 Dec), its people hidden but its fail checks, cutscenes, blips
        // and prompts all live, and the guest was told to load a save after chapter 1, which a new player doesn't have.
        // Now it's ended here the way the pause menu's mission replay ends a running mission (FORCE_CLEANUP with flag 2,
        // which every story mission script answers by cleaning up and stopping: winter1 4642, rcm_down1 4650). Our own
        // story is untouched: in the host's story it's held aside and comes back on leaving; otherwise the save on disk
        // has it and its start point comes back with the others. Waits for the host's story to settle in, and never
        // during a cutscene (a fade would stay). If the game starts it again, ended again up to 3 times, then left with
        // the old note. [Gameplay] OwnMissionsAsGuest=Yes keeps it running.
        string _ownMissionWarned;
        long _ownMissionSaid, _ownMissionSeenMs = -1;
        readonly Dictionary<string, int> _ownMissionEnded = new Dictionary<string, int>();
        const int OwnMissionSettleMs = 8000, OwnMissionTries = 3;
        void OwnMissionWarning(long now)
        {
            bool guest = _link != null && _link.State == LinkState.Connected && !_link.IAmHost && !Sync.OwnMissionsAsGuest;
            string running = guest ? _missionProbe.Running : null;
            if (!guest) _ownMissionEnded.Clear();
            if (running == null) { _ownMissionWarned = null; _ownMissionSeenMs = -1; return; }
            if (running != _ownMissionWarned)
            {
                _ownMissionWarned = running;
                _ownMissionSaid = long.MinValue / 2;
                _ownMissionSeenMs = now;
                Log($"own story mission running as a guest: {running}: ending it here once the host's story has settled (its people are hidden meanwhile)");
            }
            _ownMissionEnded.TryGetValue(running, out int ended);
            if (ended < OwnMissionTries)
            {
                if (now - _ownMissionSeenMs < OwnMissionSettleMs || HostWorld.Swapping || MissionProbe.InMissionScene || _cutscenes.HasGuestScene) return;
                _ownMissionEnded[running] = ended + 1;
                _ownMissionSeenMs = now;   // a restart gets the settle time again
                PLAYER.FORCE_CLEANUP_FOR_ALL_THREADS_WITH_THIS_NAME(running, 2);
                Log(ended == 0 ? $"own missions: ended our own {running} (the host's story is the one played; our own comes back on leaving)"
                               : $"own missions: {running} started again here: ended again ({ended + 1} of {OwnMissionTries})");
                if (ended == 0) Note($"Co-op: your own {running} mission stopped here - you play {_link.NameOf(_link.HostId)}'s story together");
                return;
            }
            if (now - _ownMissionSaid < 30000) return;
            if (_ownMissionSaid < 0) Log($"own missions: {running} keeps starting again here: left running");
            _ownMissionSaid = now;
            Say($"Co-op: your own save keeps starting its story mission ({running}), so its people may appear on top of {_link.NameOf(_link.HostId)}'s. Rejoin after saving outside a mission.");
        }

        // The weapon in our hand (unarmed, or one in a holster, counts as none).
        static unsafe uint WeaponInHand(int ped)
        {
            uint w = 0;
            if (!WEAPON.GET_CURRENT_PED_WEAPON(ped, &w, true, 0, false)) return 0;
            return w == MISC.GET_HASH_KEY("WEAPON_UNARMED") ? 0 : w;
        }

        void OnKeyDown(object sender, KeyEventArgs e)
        {
            TableGames.Answering = true;   // what our keys answer shows even at a card table
            if (_link == null)
            {
                // Start failed: the status key says why.
                if (e.KeyCode == (_statusKey == Keys.None ? Keys.F10 : _statusKey) && _status.Length > 0) Say(_status);
                return;
            }
            if (_chat.OnKey(e.KeyCode, _link, _browser.IsOpen || PickList.IsOpen, _clock.ElapsedMilliseconds)) return;
            if (PickList.IsOpen) { PickList.OnKey(e.KeyCode); return; }
            if (_browser.IsOpen && (e.KeyCode == _browserKey || e.KeyCode == _statusKey)) { _browser.Toggle(); return; }
            if (_browserKey != Keys.None && e.KeyCode == _browserKey) { _browser.Toggle(); return; }
            if (_browser.OnKey(e.KeyCode)) return;
            if (e.KeyCode == Keys.C && InviteBanner.Showing) { CopyInvite(); return; }   // the banner's Copy
            if (_logs != null && _logs.OnKey(e.KeyCode)) return;   // the beta-logs question comes before every other Y/N
            if (_hostWorld != null && _hostWorld.OnKey(e.KeyCode)) return;   // bring back the last session's checkpoint?
            if (TableGames.Busy && (e.KeyCode == Keys.Y || e.KeyCode == Keys.N)) return;   // the questions they answer wait too
            if (Activities.Busy && (e.KeyCode == _teleportKey || e.KeyCode == _travelKey || e.KeyCode == _ride.Key)) { Say("Co-op: finish what you're doing first"); return; }
            if (_partyKey != Keys.None && e.KeyCode == _partyKey) { _party.Toggle(_link); return; }
            if (_partyList.OnKey(e.KeyCode)) return;
            if (_scoreboard.OnKey(e.KeyCode)) return;
            if (_spectate.OnKey(e.KeyCode)) return;   // down or dead: the teleport key picks a partner to watch, Esc stops
            if (_pings.OnKey(e.KeyCode)) return;
            if (_cutsceneTest.OnKey(e.KeyCode, _clock.ElapsedMilliseconds)) return;
            if (_conversationTest.OnKey(e.KeyCode, _clock.ElapsedMilliseconds)) return;
            if (_softsave.OnKey(e.KeyCode, _clock.ElapsedMilliseconds)) return;
            if (_emotes.OnKey(e.KeyCode)) return;
            if (e.KeyCode == _travelKey) { _travelPending = true; return; }
            if (_followWaypointKey != Keys.None && e.KeyCode == _followWaypointKey) { _waypoints.ToggleFollow(_link); return; }
            if (_posseTravel.OnKey(e.KeyCode, _link, TravelBlocked, _clock.ElapsedMilliseconds)) return;
            if (e.KeyCode == _nemesisKey && _enrage.RequestList(_link)) { Say($"Co-op: asking {_link.NameOf(_link.HostId)}'s enRage about your nemeses"); return; }
            if (e.KeyCode == _reviveKey) { HandleSupportInteraction(); return; }
            if (_ride.OnKey(e.KeyCode)) return;
            if (!Activities.Busy && _assist.OnKey(e.KeyCode)) return;
            if (e.KeyCode == Keys.Y || e.KeyCode == Keys.N) _party.OnKey(e.KeyCode, _link, _clock.ElapsedMilliseconds);
            if (e.KeyCode == _statusKey)
            {
                if (_browserKey == Keys.None && Environment.TickCount - _lastStatusKey < 3000)
                {
                    _lastStatusKey = 0;
                    _browser.Toggle();
                    return;
                }
                _lastStatusKey = Environment.TickCount;
                _partyList.ShowDetails(_clock.ElapsedMilliseconds);
                string players = string.Join(", ", _link.Roster.Select(p => p.Name + (p.Role == PlayerRole.Host ? " (host)" : "")
                                                                            + _tables.Doing(p.Id, _link.MyId, _clock.ElapsedMilliseconds)));
                string area = _owner == 0 ? "-" : _owner == _link.MyId ? "your game" : _link.NameOf(_owner) + "'s game";
                Say((_byNameNote != null ? _byNameNote + " | " : "") + $"Co-op {BuildInfo.Version}: {_link.State} | players: {players} | this area: {area} | NPC copies: {_mirror.Count} | {_party.Status}" +
                    (_builtIn != null ? " | " + _builtIn.Status : "") + (_updater?.StatusNote is string us ? " | " + us : "") +
                    (_browserKey == Keys.None ? $" | {_statusKey} again: server browser" : "") + (_logs?.Status(_clock.ElapsedMilliseconds) is string ls ? " | " + ls : ""));
                // Its own note: at the end of the line above it was cut off by the notes box (beta.20 to .22).
                if (_builtIn != null && JoinAddress.InviteNote(_builtIn.FriendsJoinList()) is string invite) Say(invite);
                if (InviteAddress() is string inviteNow) InviteBanner.Show(inviteNow, 12000);   // big, with C to copy
            }
            else if (e.KeyCode == _pokerFoldKey) Say(PokerWatch.ArmFold());
            else if (e.KeyCode == _pokerDeckKey) Say(PokerWatch.ArmDeck());
            else if (e.KeyCode == _pokerAwayKey) Say(PokerWatch.SendAway());
            else if (e.KeyCode == _clockKey)
            {
                CLOCK.SET_CLOCK_TIME(_clockHour, 0, 0);   // a partner hosting sends their clock again: this is for testing alone
                Say($"Co-op: the time is now {_clockHour:00}:00");
                Log($"testing: clock set to {_clockHour:00}:00");
                StartTrace();   // a jump in time sets off many scripts at once: with [Testing] TraceJoins, the next 20 s are traced
            }
            else if (e.KeyCode == _spawnWagonKey)
            {
                // Testing aid: a coach (or cart) with its horses, 8 m ahead.
                var me = Game.Player.Character;
                if (me == null || !me.Exists()) return;
                var at = me.Position + me.ForwardVector * 8f;
                foreach (var name in new[] { "stagecoach001x", "cart01", "wagon02x" })
                {
                    uint model = MISC.GET_HASH_KEY(name);
                    if (!Peds.Load(model)) continue;
                    int veh = VEHICLE.CREATE_VEHICLE(model, at, me.Heading, false, false, false, false);
                    STREAMING.SET_MODEL_AS_NO_LONGER_NEEDED(model);
                    if (veh == 0) continue;
                    Say("Co-op: spawned " + name);
                    Log("spawned " + name);
                    return;
                }
                Say("Co-op: no wagon model could be loaded");
            }
            else if (e.KeyCode == _spawnTrainKey)
            {
                // Testing aid: a passenger train at our feet (stand on the rails), rolling at 8 m/s.
                var me = Game.Player.Character;
                if (me == null || !me.Exists()) return;
                int train = TrainConfigs.Create(TrainConfigs.Default, me.Position, true, true, true);
                if (train == 0) { Say("Co-op: no train - see RDR2Coop.log"); return; }
                VEHICLE.SET_TRAIN_SPEED(train, 8f);
                VEHICLE.SET_TRAIN_CRUISE_SPEED(train, 8f);
                me.Position = me.Position + new Vector3(0f, 0f, 0f) + me.RightVector * 6f;   // step off the track
                Say("Co-op: spawned a train");
                Log("spawned a test train");
            }
            else if (e.KeyCode == _teleportKey)
            {
                // To the nearest other player we can see.
                var me = Game.Player.Character;
                if (me == null || !me.Exists()) return;
                var target = _remotes.Values.Where(r => r.Puppet != null && r.Puppet.Exists)
                    .OrderBy(r => r.Puppet.Position.DistanceTo(me.Position)).FirstOrDefault();
                if (target == null) { Say("Co-op: nobody close enough to teleport to"); return; }
                int mover = RideDouble.Mover(me);
                if (!LandingSpot.Land(mover, target.Puppet.Position, ENTITY.GET_ENTITY_HEADING(target.Puppet.Handle), 0, "teleport key"))
                    ENTITY.SET_ENTITY_COORDS(mover, target.Puppet.Position + new Vector3(1.5f, 1.5f, 0f), false, false, false, false);
            }
        }

        void OnAborted(object sender, EventArgs e)
        {
            _companions.Clear();
            _testBridge.Close();
            _hostWorld?.OnAbort();   // never leave the player frozen behind a restore's black screen
            DevStop();   // the dev bridge lets go of its port: the reloaded mod listens on it again
            PickList.Close();
            EntityScan.Release();
            _logs?.OnStop();
            foreach (var r in _remotes.Values) { r.Puppet?.Delete(); Blips.Remove(ref r.FarBlip); }
            _cutscenes?.Stop("script aborted");
            _dialogue?.Stop("script aborted");
            _objectives?.Clear();
            _mirror?.Clear();
            ClearBubbleMirrors();
            _waypoints.Clear();
            _explosions.Clear();   // nobody stays fire- and explosion-proof
            _campfires.Clear();
            _horseStow.Clear();
            _tackle.Clear();
            Melee.Clear();         // nor with their melee defence lowered
            _support.Clear();
            _posseTravel.Clear();
            _jobs.Clear();
            _law.Clear();
            _loot.Clear();
            _localState = null;
            _assist?.Clear();
            _missionBlock.Restore();   // a guest's own missions back before the mod goes
            _doors.Clear();    // doors back as our own game had them
            _party?.Leave();   // never leave us faded, frozen or without control
            _contests.Clear(_link);   // the contest we host is called off; its blips and markers go
            _spectate.Stop();   // the game's own camera back
            _pings.Clear(); _gifts.Clear();   // gifts nobody answered come back
            _emotes.Clear();
            _modTables.Clear(_link);   // we get up; the table we host closes
            _chat.Clear();
            if (_down != null && _down.IsDown) _down.GetUp(null, "co-op stopped");
            _down?.Guard(false);
            _link?.Dispose();
            _builtIn?.Dispose();
            _updater?.Stop();
            AppDomain.CurrentDomain.SetData("rdr2coop.puppets", null);
            AppDomain.CurrentDomain.SetData("rdr2coop.copies", null);
            AppDomain.CurrentDomain.SetData("rdr2coop.puppetNames", null);
        }

        // Too far away for a puppet: a named marker at where they are, moved once a
        // second, so the map shows everyone in the session wherever they ride.
        void FarMarker(Remote r, byte id, long now)
        {
            if (!r.HasLast) { Blips.Remove(ref r.FarBlip); return; }
            if (r.FarBlip == 0 || !MAP.DOES_BLIP_EXIST(r.FarBlip))
            {
                r.FarBlip = MAP.BLIP_ADD_FOR_COORDS(MISC.GET_HASH_KEY("BLIP_STYLE_FRIENDLY"), ToGame(r.Last.Position));
                if (r.FarBlip != 0) { MAP._SET_BLIP_NAME(r.FarBlip, _link.NameOf(id)); Blips.Mine.Add(r.FarBlip); }
                r.FarBlipMs = now;
            }
            else if (now - r.FarBlipMs > 1000)
            {
                MAP.SET_BLIP_COORDS(r.FarBlip, ToGame(r.Last.Position));
                r.FarBlipMs = now;
            }
        }

        // Testing aid ([Testing] GoToMission=list, or a mission's script name): once after loading, logs the story
        // missions this save offers and travels to the named one's start point, so its own start trigger runs.
        void GoToMission()
        {
            string want = _goToMission;
            _goToMission = "";
            if (!MissionProbe.GlobalsOk) { Log("go to mission: the script globals don't match this game, no mission list"); return; }
            var me = Peds.Position(PLAYER.PLAYER_PED_ID());
            var offered = MissionProbe.Offered(out int done, out int count);
            Log($"go to mission: this save has finished {done} of its {count} story missions and offers {offered.Count}: " +
                string.Join("; ", offered.Select(o => $"{o.name} at {o.at.X:0},{o.at.Y:0},{o.at.Z:0} ({(o.at - me).Length():0} m)")));
            if (want.Equals("list", StringComparison.OrdinalIgnoreCase)) return;
            var pick = offered.FirstOrDefault(o => o.name.Equals(want, StringComparison.OrdinalIgnoreCase));
            if (pick.name == null) { Log($"go to mission: {want} is not offered here"); return; }
            Log($"go to mission: travelling to {pick.name}'s start");
            TravelTo(pick.at, pick.name);
        }

        // Testing aid: there in one go, horse and all, on the ground.
        internal static unsafe void TravelTo(Vector3 at, string name)
        {
            var me = Game.Player.Character;
            int mover = RideDouble.Mover(me);
            CAM.DO_SCREEN_FADE_OUT(300);
            for (int i = 0; i < 20 && !CAM.IS_SCREEN_FADED_OUT(); i++) Yield();
            STREAMING.REQUEST_COLLISION_AT_COORD(at);
            ENTITY.SET_ENTITY_COORDS(mover, at, false, false, false, false);
            for (int i = 0; i < 120 && !ENTITY.HAS_COLLISION_LOADED_AROUND_ENTITY(mover); i++) Yield();
            float z = 0f;
            if (MISC.GET_GROUND_Z_FOR_3D_COORD(at.X, at.Y, at.Z + 20f, &z, false))
                ENTITY.SET_ENTITY_COORDS(mover, new Vector3(at.X, at.Y, z + 0.5f), false, false, false, false);
            CAM.DO_SCREEN_FADE_IN(600);
            Say("Co-op: travelled to " + name);
        }

        // A partner's stand-in that something else hid stays hidden for good: a tester's guest was gone from the host's
        // screen after mudtown2's last cutscene (4 Dec), fast travel didn't bring them back and only a restart of the
        // guest's game did (a new stand-in). Nothing of ours hides it there (only a guest hides its partners for a
        // cutscene, and a companion the guest plays hides it on purpose), so the mission or the game's cutscene did.
        // Checked once a second outside scenes, fades and loading: shown again; hidden again three times in a row, rebuilt.
        void ShowStandIn(Remote r, byte id)
        {
            if (r.Puppet == null || !r.Puppet.Exists || SceneQuiet.Now || r.CutsceneHid || MissionCompanion.Playing.Contains(id)) return;
            int ped = r.Puppet.Handle, horse = r.Puppet.HorseHandle;
            bool pedHidden = !ENTITY.IS_ENTITY_VISIBLE(ped) || ENTITY.GET_ENTITY_ALPHA(ped) < 255;
            bool horseHidden = Peds.Exists(horse) && (!ENTITY.IS_ENTITY_VISIBLE(horse) || ENTITY.GET_ENTITY_ALPHA(horse) < 255);
            if (!pedHidden && !horseHidden) { r.ReShown = 0; return; }
            if (++r.ReShown > 3 && r.Rebuilds < 3)   // something keeps hiding it: a new one (three times at most)
            {
                r.Rebuilds++;
                Log($"{_link.NameOf(id)}'s stand-in keeps going out of sight: rebuilt ({r.Rebuilds} of 3)");
                r.Puppet.Delete();
                r.Puppet = null;
                r.ReShown = 0;
                return;
            }
            if (r.ShownLogs++ < 20) Log($"{_link.NameOf(id)}'s stand-in was out of sight (stand-in hidden {pedHidden}, its horse hidden {horseHidden}): shown again");
            foreach (int h in new[] { ped, horse })
            {
                if (!Peds.Exists(h)) continue;
                ENTITY.RESET_ENTITY_ALPHA(h);
                ENTITY.SET_ENTITY_VISIBLE(h, true);
                ENTITY.SET_ENTITY_COLLISION(h, true, true);
            }
        }

        static void SetPuppetHidden(Puppet p, bool hidden)
        {
            ENTITY.SET_ENTITY_VISIBLE(p.Handle, !hidden);
            ENTITY.SET_ENTITY_COLLISION(p.Handle, !hidden, !hidden);
            if (Peds.Exists(p.HorseHandle))
            {
                ENTITY.SET_ENTITY_VISIBLE(p.HorseHandle, !hidden);
                ENTITY.SET_ENTITY_COLLISION(p.HorseHandle, !hidden, !hidden);
            }
        }

        static int Clamp(int v, int lo, int hi) => Math.Max(lo, Math.Min(hi, v));

        static Keys ParseKey(string s, Keys fallback) =>
            !string.IsNullOrWhiteSpace(s) && Enum.TryParse(s, true, out Keys k) ? k : fallback;

        internal static Vec3 ToNet(Vector3 v) => new Vec3(v.X, v.Y, v.Z);
        internal static Vector3 ToGame(Vec3 v) => new Vector3(v.X, v.Y, v.Z);

        PlayerState? PossePeer(byte id)
        {
            if (!_remotes.TryGetValue(id, out var remote) || !remote.HasLast
                || _clock.ElapsedMilliseconds - remote.HeardMs > Authority.AwayMs) return null;
            byte peerOwner = remote.Last.Following == 0 ? id : remote.Last.Following;
            return (_bubbleMode ? _linked.Contains(id) : peerOwner == _owner) ? remote.Last : (PlayerState?)null;
        }

        Vec3? ActiveMissionGuest(byte id)
        {
            if (!_party.IsHosting || !_party.Members.Contains(id) || !_remotes.TryGetValue(id, out var peer)
                || !peer.Interp.Fresh(_clock.ElapsedMilliseconds, 2000)
                || (peer.Last.Flags & (StateFlags.Dead | StateFlags.Downed | StateFlags.InCutscene)) != 0) return null;
            return peer.Last.Position;
        }

        PlayerState? JobPeer(byte id)
        {
            if (id == _link.MyId) return _localState;
            return _remotes.TryGetValue(id, out var peer) && peer.HasLast && _clock.ElapsedMilliseconds - peer.HeardMs <= Authority.AwayMs
                ? peer.Last : (PlayerState?)null;
        }

        ushort HostCopyId(int handle)
        {
            if (_link.IAmHost) return 0;
            if (!_bubbleMode) return _owner == _link.HostId ? _mirror.IdOfPed(handle) : (ushort)0;
            return _bubbleMirrors.TryGetValue(_link.HostId, out var view) ? view.IdOfPed(handle) : (ushort)0;
        }

        bool JobsAvailable => _link != null && _link.State == LinkState.Connected && _link.Roster.Count >= 2
            && _jobs.Book.Stage == PosseJobStage.Idle && !MissionProbe.StoryMission && !MissionProbe.InMissionScene && !HostWorld.Swapping
            && !Cutscenes.Active && !Activities.Busy && !TableGames.Busy && !_down.IsDown;

        void StartPosseJob(PosseJobKind kind)
        {
            if (!JobsAvailable || !_jobs.Request(kind, _clock.ElapsedMilliseconds)) { Note("A posse job is unavailable right now."); return; }
            if (!_link.IAmHost) Note(kind == PosseJobKind.Hideout ? "Requested a gang hideout clear." : "Requested a posse bounty hunt.");
        }

        bool TravelBlocked => _jobs.Book.Active || _down.IsDown || HostWorld.Swapping || Cutscenes.Active || MissionProbe.StoryMission
            || MissionProbe.InMissionScene || Activities.Busy || TableGames.Busy || Chat.Typing || PickList.IsOpen
            || _party.Asking || _assist.Asking || (_logs?.Asking ?? false);

        void ToggleSharedLaw()
        {
            bool next = !Sync.SharedLaw;
            try
            {
                Ini.Set(_iniPath, "Gameplay", new Dictionary<string, string> { { "SharedLaw", next ? "Yes" : "No" } });
                Sync.SharedLaw = next;
            }
            catch (Exception e)
            {
                Log("couldn't save SharedLaw: " + e.Message);
                Note("Couldn’t save the shared law setting");
            }
        }

        void TogglePosseHud()
        {
            try { PosseHudSettings.Toggle(_iniPath); }
            catch (Exception e)
            {
                Log("couldn't save PosseHud: " + e.Message);
                Say("Co-op: couldn't save the posse HUD setting");
            }
        }

        internal static void Note(string text) { if (!TableGames.Hold(text, routine: true)) Feed.Note(text); }
        internal static void Say(string text) { if (!TableGames.Hold(text)) Feed.Say(text); }

        // [Testing] TraceJoins=Yes: for 20 s after anyone joins or leaves, or a
        // story cutscene starts or ends, log a marker before each step of the
        // tick, so the last line before a ScriptHook error names the step that failed.
        internal static bool TraceOn;
        static int _traceUntil;
        internal static void Trace(string step)
        {
            if (TraceOn && Environment.TickCount - _traceUntil < 0) Log("trace " + step);
        }

        internal static void StartTrace() => _traceUntil = Environment.TickCount + 20000;

        static readonly object LogLock = new object();   // the server and UPnP threads log too

        internal static void Log(string line)
        {
            try
            {
                lock (LogLock)
                    File.AppendAllText(Path.Combine("scripts", "RDR2Coop.log"),
                        DateTime.Now.ToString("yyyy-MM-dd HH:mm:ss ") + line + Environment.NewLine);
                MissionRecorder.OnLog(line);
                DevBridge.OnLog(line);
            }
            catch (Exception) { }
        }
    }
}
