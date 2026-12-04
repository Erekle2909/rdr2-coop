// The game is between scenes: a story cutscene, a screen fade, a loading screen, or our own black "the host is in a
// cutscene" screen. Nothing of ours may set the time scale then (a partner's pause, shared slow motion), and our pause
// beacon doesn't speak for us: a host's game hung and closed on the fade from hunting1's last cutscene to the ride back
// to camp (a tester's logs, 4 Dec: its pause beacon was sending while the game stood in that load, and slow motion went
// back and forth between the two games all mission). Set once a tick, before PauseAll and SlowMo.
using RDR2.Native;

namespace RDR2Coop.Mod
{
    static class SceneQuiet
    {
        /// <summary>True while a story scene, fade or loading screen is on (see the file's comment).</summary>
        public static bool Now { get; private set; }
        static bool _logged;

        public static void Update(bool ourBlackScreen, bool hostInScene)
        {
            bool now = ourBlackScreen || hostInScene || MissionProbe.InMissionScene || Cutscenes.Active
                || DLC.GET_IS_LOADING_SCREEN_ACTIVE()
                || CAM.IS_SCREEN_FADED_OUT() || CAM.IS_SCREEN_FADING_OUT() || CAM.IS_SCREEN_FADING_IN();
            if (now && !Now && !_logged) { _logged = true; CoopScript.Log("time scale: left alone during story scenes, fades and loading (pause and slow motion wait)"); }
            Now = now;
        }
    }
}
