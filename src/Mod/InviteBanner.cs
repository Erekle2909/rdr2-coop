// The invite banner (4 Dec, players found the address too hidden): the host's address in big letters at the top of
// the screen, with C to copy it. Shown once when hosting starts and nobody has joined yet, and again for a while
// each time the status key is pressed. Drawn with the co-op menu's invite card (ServerBrowser.InviteCard).
using System;
using RDR2.Native;

namespace RDR2Coop.Mod
{
    static class InviteBanner
    {
        const float W = 560f, X = (1280f - W) / 2f, Y = 34f;
        static string _address;
        static int _until = Environment.TickCount;

        /// <summary>True while it's up (C copies then).</summary>
        public static bool Showing => _address != null && Environment.TickCount - _until < 0;

        public static void Show(string address, int ms)
        {
            if (string.IsNullOrEmpty(address)) return;
            _address = address;
            _until = Environment.TickCount + ms;
        }

        public static void Hide() => _until = Environment.TickCount;

        /// <summary>Every frame. hidden: the co-op menu or a pick list is open (the menu has its own card).</summary>
        public static void Tick(bool hidden, bool copied)
        {
            if (!Showing) return;
            if (hidden || MissionProbe.InMissionScene || Cutscenes.Playing || HUD.IS_PAUSE_MENU_ACTIVE() || CAM.IS_SCREEN_FADED_OUT()) return;
            Ui.Centered(true);
            try { ServerBrowser.InviteCard(X, Y, W, _address, copied, "Friends: F10 twice, F, type this, then your password."); }
            catch (Exception e) { CoopScript.Log("invite banner: " + e.Message); Hide(); }
            finally { Ui.Centered(false); }
        }
    }
}
