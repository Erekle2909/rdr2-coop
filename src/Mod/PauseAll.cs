// A pause pauses everyone ([Gameplay] HostPauseForAll=Yes, the default; from upstream 0.9.0-beta.8.11 and 0.9.1-beta.1
// by BigCheeseThe3st): while any player's pause menu is open, every other player's game stands still with
// "<name> paused the game" on screen, and runs again when they close it, or 3 s after their last word (they left or
// crashed). Not applied during a story cutscene or a loading screen here: a frozen cutscene loses its sound and sync.
//
// Sending: our scripts don't run at all while our own pause menu or map is open (in game, 4 Dec: an 8 s pause menu
// was one 9 s tick gap, and upstream's in-tick sender, which only runs while the menu is open, sent nothing). So a
// background thread (no natives: it only reads what the last tick left and sends a notice) sends our "1" every second
// once the tick has stood still for PauseShare.StallMs, unless the last tick saw a loading screen or a cutscene; the
// first tick after it sends "0". A long stall that isn't the menu (a hitch) pauses partners for as long, which is fair:
// our world stood still too. Logic: src/Net/PauseShare.cs.
using System.Drawing;
using System.Threading;
using RDR2.Native;
using RDR2Coop.Net;

namespace RDR2Coop.Mod
{
    static class PauseAll
    {
        public static bool On = true;
        /// <summary>A partner's pause holds our game still right now (shared slow motion and NoSlowMotion stand back).</summary>
        public static bool Paused { get; private set; }
        static readonly PauseShare _share = new PauseShare();
        static long _sentAt;
        static bool _sent, _said;
        static string _line = "";

        // The beacon: written by the game's tick, read by the background thread; _gate keeps "1" and "0" in order.
        static readonly object _gate = new object();
        static ServerLink _beaconLink;
        static long _lastTick;
        static bool _beaconOk, _beaconSending;
        static int _beaconWords;
        static long _beaconSentAt;
        static Thread _beacon;
        static volatile bool _stopBeacon;

        public static void OnNotice(byte from, string text, ServerLink link, long now)
        {
            if (!On || from == link.MyId) return;
            _share.OnNotice(from, text, now);
        }

        public static void Tick(ServerLink link, long now)
        {
            bool connected = link.State == LinkState.Connected && link.Roster.Count > 1;
            bool ourMenu = HUD.IS_PAUSE_MENU_ACTIVE();
            BeaconTick(link, connected && On && !DLC.GET_IS_LOADING_SCREEN_ACTIVE() && !Cutscenes.Playing && !SceneQuiet.Now, ourMenu);   // a stall in a scene or a fade is a load, not our menu
            if (!On)
            {
                if (_sent && connected) link.SendNotice(Protocol.Broadcast, NoticeKind.Pause, PauseShare.Format(false));
                _sent = false; _share.Clear(); Resume("switched off");
                return;
            }
            if (!_said) { _said = true; CoopScript.Log("pause: any player's pause menu pauses every game ([Gameplay] HostPauseForAll=No turns it off)"); }
            if (connected)
            {
                if (ourMenu && PauseShare.Due(_sent, _sentAt, now))
                {
                    if (!_sent) CoopScript.Log("pause: we paused, every player's game pauses");
                    link.SendNotice(Protocol.Broadcast, NoticeKind.Pause, PauseShare.Format(true));
                    _sent = true; _sentAt = now;
                }
                else if (!ourMenu && _sent)
                {
                    CoopScript.Log("pause: we're back, every game runs again");
                    link.SendNotice(Protocol.Broadcast, NoticeKind.Pause, PauseShare.Format(false));
                    _sent = false;
                }
            }
            else { _sent = false; _share.Clear(); }

            if (_share.Expire(now) > 0) CoopScript.Log("pause: no word from a pausing player for 3 s, ours runs on");
            bool hold = connected && _share.Any && !ourMenu && !Cutscenes.Playing && !DLC.GET_IS_LOADING_SCREEN_ACTIVE() && !SceneQuiet.Now;
            if (hold)
            {
                if (!Paused)
                {
                    _line = link.NameOf(_share.Who) + " paused the game";
                    CoopScript.Log("pause: " + _line + ", ours pauses too");
                    Paused = true;
                }
                MISC.SET_TIME_SCALE(0f);
                Ui.Text(_line, 0.5f - _line.Length * 0.00875f * 0.55f, 0.45f, 0.55f, Color.FromArgb(255, 235, 225, 200));
            }
            else Resume(_share.Any ? "held back (our menu, a cutscene, a fade or a loading screen)" : "everyone's back");
        }

        // On the game's tick: the beacon's view of us, and the "0" after a stall it covered.
        static void BeaconTick(ServerLink link, bool ok, bool ourMenu)
        {
            int words = 0; long stood = 0;
            lock (_gate)
            {
                long tick = System.Environment.TickCount;
                if (_beaconSending)
                {
                    stood = tick - _lastTick; words = _beaconWords;
                    _beaconSending = false; _beaconWords = 0;
                    if (!ourMenu && link.State == LinkState.Connected) link.SendNotice(Protocol.Broadcast, NoticeKind.Pause, PauseShare.Format(false));
                }
                _lastTick = tick; _beaconLink = link; _beaconOk = ok;
            }
            if (words > 0) CoopScript.Log($"pause: our game stood still {stood} ms (pause menu, map or a hitch): partners were paused ({words} words sent), every game runs again");
            if (_beacon == null)
            {
                _beacon = new Thread(BeaconLoop) { IsBackground = true, Name = "RDR2Coop.PauseBeacon" };
                _beacon.Start();
            }
        }

        static void BeaconLoop()
        {
            while (!_stopBeacon)
            {
                Thread.Sleep(250);
                if (_stopBeacon) return;
                try
                {
                    lock (_gate)
                    {
                        long tick = System.Environment.TickCount;
                        if (!_beaconOk || _beaconLink == null || !PauseShare.Stalled(tick, _lastTick)) continue;
                        if (_beaconSending && tick - _beaconSentAt < PauseShare.EveryMs) continue;
                        _beaconLink.SendNotice(Protocol.Broadcast, NoticeKind.Pause, PauseShare.Format(true));
                        _beaconSending = true; _beaconSentAt = tick; _beaconWords++;
                    }
                }
                catch { }   // a closed link while the session ends: the next tick sets a new one
            }
        }

        /// <summary>Everyone runs again and who was pausing is forgotten (the session ended). True work on the game's thread.</summary>
        public static void Clear()
        {
            _share.Clear();
            _sent = false; _said = false;
            lock (_gate) { _beaconSending = false; _beaconWords = 0; }
            Resume("cleared");
        }

        /// <summary>The mod is stopping (a reload): everyone runs again and the beacon thread ends.</summary>
        public static void Stop()
        {
            _stopBeacon = true;
            Clear();
            _beacon = null;
        }

        static void Resume(string why)
        {
            if (!Paused) return;
            Paused = false;
            MISC.SET_TIME_SCALE(1f);
            CoopScript.Log("pause: " + why + ", ours runs again");
        }
    }
}
