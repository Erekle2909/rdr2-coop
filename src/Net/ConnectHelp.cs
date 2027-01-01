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
        /// <summary>Said when a host we were playing with stays silent: nothing is wrong with the address or the password.</summary>
        public const string HostGone = "their game is probably closed. Still trying; if they restarted it, ask if the address changed";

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

        /// <summary>The note when another player's mod version isn't ours, or null when it is. build is their roster
        /// Build: null from a server older than 0.9.0-beta.19, "" from a player older than 0.9.0-beta.7. Players' logs
        /// (3 Dec): beta.18 guests of beta.15 hosts got black cutscenes, the host's old build sending too little.</summary>
        public static string VersionNote(string ours, string build, string name, bool theyHost)
        {
            string theirs = (build ?? "").Trim().Split(' ')[0];
            if (theirs == ours) return null;
            name = (name ?? "").Length > 20 ? name.Substring(0, 20) : name ?? "";
            string who = theyHost ? $"the host ({name})" : name;
            return theirs.Length == 0
                ? $"Co-op: {who} runs an older Co-op than your {ours}: cutscenes and missions can go black. Both update: F10 twice > Update."
                : $"Co-op: {who} has Co-op {theirs}, you {ours}: cutscenes need the same version. Both update (F10 twice > Update).";
        }

        /// <summary>The subtitle when nobody answers us for a while (ServerLink.NoAnswer). Without a password the
        /// address isn't the problem: say that instead. ownPc: we only called this PC (Server= is empty, as in a fresh
        /// install): without a server of ours that's a player who hasn't picked a game yet, not a failed join.</summary>
        public static string NoAnswer(string why, bool havePassword, bool hosting, string key = "F10", string addressNote = null, bool ownPc = false)
        {
            if (ownPc && !hosting) return NoGameYet(key);
            if (!havePassword)
                return hosting
                    ? $"Co-op: your game can't host without a room password: press {key}, pick your own game and type one."
                    : $"Co-op: no room password set. Ask the host for it, then press {key}, pick their game and type it.";
            if (addressNote != null) return addressNote;   // a known address mistake (Playit's port) says more than "no answer"
            return "Co-op: " + why;
        }

        /// <summary>What to do when no game is picked: the same words at the start and on the status key.</summary>
        public static string NoGameYet(string key = "F10") =>
            $"Co-op: you're not in a game yet. Press {key} twice to host your own, or F in that menu to type a friend's address.";
    }
}
