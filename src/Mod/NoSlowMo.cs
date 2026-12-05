// No slow motion ([Gameplay] NoSlowMotion, only while [Gameplay] SharedSlowMotion=No (Mod/SlowMo.cs), beta 8.5; the testers' request, 13 Nov: slow motion from the weapon wheel,
// Dead Eye and the like unsettles the mod): the game's menu slow-down (weapon wheel, satchel) is switched off and the
// time scale is held at 1 every frame, so no game script can slow our game down. The menu slow-down stays off with
// shared slow motion on too (Tick still runs then): a partner switching weapons must not slow everyone; the wheel's own
// slow-down is given back once both settings are off. Not in story cutscenes (they keep
// their own timing), under the pause menu or on a loading screen (a time scale of 1 there would run the game under it).
// The game's own frame time is watched against the real one: when it still runs slow, the log says so (a few times).
// Frames longer than the game's own cap (a stutter: loading, a partner's model arriving) don't count. The 2 Dec logs
// (295 lines in 26 players' logs) showed what else didn't belong: a steady x0.80-0.92 during ordinary play, whatever the
// frame time (the two clocks measure slightly differently: no real slow motion), and the first seconds after the mod
// starts (loading frames, x0.28). So: under x0.7 only, for a run of frames (SlowFrames, a third of a second at 60 fps),
// and not in the first StartGraceMs. What's left is real: the kill cam, Dead Eye.
using RDR2;
using RDR2.Native;

namespace RDR2Coop.Mod
{
    static class NoSlowMo
    {
        public static bool On = true;
        const float SlowBelow = 0.7f;   // game time / real time under this: slow motion
        const float CappedAbove = 0.06f;   // the game caps its frame time at 1/15 s (seen: 67 ms of 662 ms on a stutter): a longer frame isn't slow motion
        const int MaxLogged = 6;
        const int SlowFrames = 20;   // this many slow frames in a row: really slow motion, not the clocks' jitter
        static int _logged, _run;
        static float _ratioSum;
        static bool _slow, _said;
        const int StartGraceMs = 15000;
        static int _startTick;
        static bool _menuSlowOff = true;   // true at start: the copy before a reload may have left it off, and the game remembers

        public static void Tick()
        {
            // The weapon wheel and satchel stay at normal speed with shared slow motion too: a partner switching weapons must not slow everyone.
            bool menusOff = On || SlowMo.On;
            if (menusOff) HUD._DISABLE_REDUCED_MENU_TIME_SCALE();
            else if (_menuSlowOff) HUD._ENABLE_REDUCED_MENU_TIME_SCALE();
            _menuSlowOff = menusOff;
            if (!On || SlowMo.On) return;   // shared slow motion sets the game's speed itself
            if (!_said) { _said = true; _startTick = System.Environment.TickCount; CoopScript.Log("no slow motion: the weapon wheel, Dead Eye and the like run at normal speed ([Gameplay] NoSlowMotion=No turns it off)"); }
            if (PauseAll.Paused || Cutscenes.Playing || MissionProbe.InMissionScene || HUD.IS_PAUSE_MENU_ACTIVE() || DLC.GET_IS_LOADING_SCREEN_ACTIVE()) { _slow = false; _run = 0; _ratioSum = 0; return; }
            MISC.SET_TIME_SCALE(1f);
            float real = MISC.GET_SYSTEM_TIME_STEP(), game = MISC.GET_FRAME_TIME();
            if (real <= 0.0005f || real >= CappedAbove || unchecked(System.Environment.TickCount - _startTick) < StartGraceMs) return;   // a stutter or no clock: says nothing either way
            if (game / real < SlowBelow) { _run++; _ratioSum += game / real; }
            else { _run = 0; _ratioSum = 0; _slow = false; }
            if (_run >= SlowFrames && !_slow)
            {
                _slow = true;
                if (_logged < MaxLogged) { _logged++; CoopScript.Log($"slow motion still seen: {_run} frames in a row at x{_ratioSum / _run:0.00} of real time (last {game * 1000:0} ms of {real * 1000:0} ms; something sets the time scale after us)"); }
            }
        }
    }
}
