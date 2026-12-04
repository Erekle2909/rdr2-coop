// A pause pauses everyone ([Gameplay] HostPauseForAll=Yes, the default; from upstream 0.9.0-beta.8.11 and 0.9.1-beta.1
// by BigCheeseThe3st): while any player's pause menu is open, every other player's game stands still with
// "<name> paused the game" on screen, and runs again when they close it, or 3 s after their last word (they left or
// crashed). Not applied during a story cutscene or a loading screen here: a frozen cutscene loses its sound and sync.
// Our own pause is still sent then. Logic: src/Net/PauseShare.cs.
using System.Drawing;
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

        public static void OnNotice(byte from, string text, ServerLink link, long now)
        {
            if (!On || from == link.MyId) return;
            _share.OnNotice(from, text, now);
        }

        public static void Tick(ServerLink link, long now)
        {
            bool connected = link.State == LinkState.Connected && link.Roster.Count > 1;
            if (!On)
            {
                if (_sent && connected) link.SendNotice(Protocol.Broadcast, NoticeKind.Pause, PauseShare.Format(false));
                _sent = false; _share.Clear(); Resume("switched off");
                return;
            }
            if (!_said) { _said = true; CoopScript.Log("pause: any player's pause menu pauses every game ([Gameplay] HostPauseForAll=No turns it off)"); }
            bool ourMenu = HUD.IS_PAUSE_MENU_ACTIVE();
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
            bool hold = connected && _share.Any && !ourMenu && !Cutscenes.Playing && !DLC.GET_IS_LOADING_SCREEN_ACTIVE();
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
            else Resume(_share.Any ? "held back (our menu, a cutscene or a loading screen)" : "everyone's back");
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
