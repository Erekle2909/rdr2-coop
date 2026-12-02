// Install mistakes the log alone would hide from the player, said on screen once the game is up. The ones
// the loader and CoopScript already fix or report (two copies of the mod, ScriptHookRDRDotNet.asi) aren't here.
using System.IO;

namespace RDR2Coop.Net
{
    public static class InstallCheck
    {
        // Where people put the settings by mistake: the game folder itself, or the unpacked download's own folder.
        static readonly string[] Misplaced = { "RDR2Coop.ini", Path.Combine("RDR2-Coop", "scripts", "RDR2Coop.ini"), Path.Combine("RDR2-Coop", "RDR2Coop.ini") };

        /// <summary>What the player should fix, or null when the install looks right.</summary>
        public static string Problem(string gameDir, bool iniFound, string password, bool runServer, string key = "F10")
        {
            if (!iniFound)
            {
                foreach (var rel in Misplaced)
                    if (gameDir != null && File.Exists(Path.Combine(gameDir, rel)))
                        return $"Co-op: your settings are in {rel}, so the mod can't see them. Move RDR2Coop.ini into the game's scripts folder, or run RDR2CoopSetup.exe.";
                return "Co-op: no settings file (scripts\\RDR2Coop.ini in the game folder). Run RDR2CoopSetup.exe from the download, or copy its scripts\\RDR2Coop.ini there.";
            }
            if (string.IsNullOrEmpty(password))
                return runServer
                    ? $"Co-op: no room password set, so nobody can join you. Press {key}, pick your own game and type one (or run RDR2CoopSetup.exe)."
                    : $"Co-op: no room password set. Ask the host for it, then press {key}, pick their game and type it (or run RDR2CoopSetup.exe).";
            return null;
        }
    }
}
