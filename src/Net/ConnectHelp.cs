// What a player sees when joining fails or the link drops: the link's short reasons (ServerLink, the server's
// Reject) turned into one subtitle that says what happened and what to do. The reasons themselves stay as they
// are in the log. Subtitles cut long lines: each text stays well under 160 characters.
using System;
using System.Text.RegularExpressions;

namespace RDR2Coop.Net
{
    public static class ConnectHelp
    {
        public const string Wrong = "refused: wrong password", NotAnswering = "server not answering", Forgot = "the server forgot us";

        /// <summary>The subtitle for a Disconnected reason. havePassword: ours isn't empty; key: the menu key (F10).</summary>
        public static string Explain(string reason, bool havePassword, string key = "F10")
        {
            reason = reason ?? "";
            if (reason == Wrong)
                return havePassword
                    ? $"Co-op: wrong room password. It must match the host's exactly (capitals count): press {key}, pick the game and type it again."
                    : $"Co-op: you have no room password. Ask the host for it, then press {key}, pick their game and type it.";
            var v = Regex.Match(reason, @"^refused: version mismatch: server (\d+), you (\d+)$");
            if (v.Success)
                return int.Parse(v.Groups[2].Value) < int.Parse(v.Groups[1].Value)
                    ? $"Co-op: your co-op version is older than the host's. Press {key} and pick Update, then join again."
                    : "Co-op: the host's co-op version is older than yours. Ask them to update, then join again.";
            if (reason.StartsWith("refused: server full", StringComparison.Ordinal))
                return "Co-op: that game is full (4 players). Join again once someone leaves.";
            if (reason == NotAnswering)
                return "Co-op: lost the host for 5 s (their game closed or crashed, or the connection dropped). Reconnecting by itself...";
            if (reason == Forgot)
                return "Co-op: the host's co-op server restarted (they loaded a save or reloaded mods). Rejoining by itself...";
            return "Co-op: " + reason;
        }

        /// <summary>The subtitle when nobody answers us for a while (ServerLink.NoAnswer). Without a password the
        /// address isn't the problem: say that instead.</summary>
        public static string NoAnswer(string why, bool havePassword, bool hosting, string key = "F10", string addressNote = null)
        {
            if (!havePassword)
                return hosting
                    ? $"Co-op: your game can't host without a room password: press {key}, pick your own game and type one."
                    : $"Co-op: no room password set. Ask the host for it, then press {key}, pick their game and type it.";
            if (addressNote != null) return addressNote;   // a known address mistake (Playit's port) says more than "no answer"
            return "Co-op: " + why;
        }
    }
}
