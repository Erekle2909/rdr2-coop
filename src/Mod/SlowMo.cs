// Shared slow motion ([Gameplay] SharedSlowMotion=Yes, the default; from upstream 0.9.0-beta.8.9 and 0.9.1-beta.1 by
// BigCheeseThe3st, where it replaced NoSlowMotion, which couldn't stop Dead Eye): when any player's game slows down
// (Dead Eye and the like; not the weapon wheel, see NoSlowMo.cs), every player's game slows to the same pace. Our own slow motion is sent to everyone
// while it lasts; the slowest partner's pace is set here every frame. A pace we set for a partner is never sent on
// (that would keep everyone slow for ever), and a partner's pace lapses after SlowMoShare.ExpireMs without a refresh.
// Not in story cutscenes, under the pause menu, on a loading screen or while a partner's pause holds us (PauseAll).
// With it on, NoSlowMo stands back (Sync.Load); with it off, NoSlowMotion works as before. Logging is this fork's
// quiet kind: only real slow motion (under x0.7, not in the first 15 s) is seen at all, and at most MaxLogged lines.
// Logic: src/Net/SlowMoShare.cs.
using RDR2;
using RDR2.Native;
using RDR2Coop.Net;

namespace RDR2Coop.Mod
{
    static class SlowMo
    {
        public static bool On = true;
        const float DeadEyeScale = 0.35f;   // Dead Eye's pace when our frame times can't show it
        const int MaxLogged = 40;
        static readonly SlowMoShare _share = new SlowMoShare();
        static readonly SlowDetector _detect = new SlowDetector();
        static float _sent = 1f, _applied = 1f;
        static long _sentAt, _startMs = -1;
        static byte _from;
        static int _logged;
        static bool _said;

        static void Log(string s) { if (_logged++ < MaxLogged) CoopScript.Log("slow motion: " + s); }

        public static void OnNotice(byte from, string text, long now) { if (On) _share.OnNotice(from, text, now); }

        /// <summary>Back to normal speed now: the mod is reloading (enzoCayetano).</summary>
        public static void Stop()
        {
            if (_applied < 1f) MISC.SET_TIME_SCALE(1f);
            _applied = 1f; _sent = 1f; _from = 0;
        }

        public static void Tick(ServerLink link, long now)
        {
            if (_startMs < 0) _startMs = now;
            bool connected = link.State == LinkState.Connected && link.Roster.Count > 1;
            if (!On)
            {
                if (_sent < 1f && connected) link.SendNotice(Protocol.Broadcast, NoticeKind.SlowMo, SlowMoShare.Format(1f));
                _sent = 1f;
                if (_applied < 1f) { MISC.SET_TIME_SCALE(1f); _applied = 1f; _from = 0; }
                return;
            }
            if (!_said) { _said = true; CoopScript.Log("slow motion: shared: Dead Eye and the like slow every player's game, the weapon wheel doesn't ([Gameplay] SharedSlowMotion=No turns it off)"); }
            if (PauseAll.Paused) { _applied = 1f; _from = 0; _detect.Reset(); return; }   // the pause holds the time scale; it sets 1 when it lets go
            bool quiet = Cutscenes.Playing || MissionProbe.InMissionScene || HUD.IS_PAUSE_MENU_ACTIVE() || DLC.GET_IS_LOADING_SCREEN_ACTIVE() || SceneQuiet.Now;

            // Ours: measured only while we don't run at a partner's pace.
            float mine = 1f;
            bool deadEye = false;
            if (connected && !quiet)
            {
                deadEye = Game.Player.IsInDeadEye;
                if (_applied < 1f || SlowDetector.InGrace(now - _startMs)) _detect.Reset();
                else mine = _detect.Frame(MISC.GET_SYSTEM_TIME_STEP(), MISC.GET_FRAME_TIME());
                if (deadEye && mine >= 1f) mine = DeadEyeScale;
            }
            else _detect.Reset();
            if (mine < 1f && (_sent >= 1f || now - _sentAt >= SlowMoShare.ResendMs || System.Math.Abs(mine - _sent) > 0.05f))
            {
                if (_sent >= 1f) Log($"ours started, x{mine:0.00}{(deadEye ? " (Dead Eye)" : "")}, sent to everyone");
                link.SendNotice(Protocol.Broadcast, NoticeKind.SlowMo, SlowMoShare.Format(mine));
                _sent = mine; _sentAt = now;
            }
            else if (mine >= 1f && _sent < 1f)
            {
                Log("ours ended");
                if (connected) link.SendNotice(Protocol.Broadcast, NoticeKind.SlowMo, SlowMoShare.Format(1f));
                _sent = 1f;
            }

            // Theirs: the slowest partner's pace, unless we're slow ourselves.
            byte who = 0;
            float target = connected && !quiet && mine >= 1f ? _share.Target(now, out who) : 1f;
            if (target < 1f)
            {
                if (_applied >= 1f || who != _from) Log($"{link.NameOf(who)}'s game is slow, ours follows at x{target:0.00}");
                MISC.SET_TIME_SCALE(target);
                _applied = target; _from = who;
            }
            else if (_applied < 1f)
            {
                Log($"{(_from != 0 ? link.NameOf(_from) : "a partner")}'s slow motion over, ours back to normal");
                MISC.SET_TIME_SCALE(1f);
                _applied = 1f; _from = 0;
            }
        }
    }
}
