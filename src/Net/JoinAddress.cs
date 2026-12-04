// Addresses players paste to join over the internet: Playit gives "name.ply.gg:12345", Tailscale "100.x.y.z"
// (the game's port), port forwarding "1.2.3.4:27460". Server= and the F10 search take any of them, the port
// included or not. And the addresses a host can hand out: a tunnel's (ShareAddress=) and this PC's Tailscale one.
using System;
using System.Collections.Generic;
using System.Linq;
using System.Net;
using System.Net.NetworkInformation;
using System.Net.Sockets;

namespace RDR2Coop.Net
{
    public static class JoinAddress
    {
        /// <summary>"host", "host:port", "[v6]:port" or a bare IPv6 into host and port (defaultPort when none).
        /// False for text that can't be an address (spaces, an empty host, a bad port).</summary>
        public static bool TrySplit(string text, int defaultPort, out string host, out int port)
        {
            host = null; port = defaultPort;
            string t = (text ?? "").Trim();
            if (t.StartsWith("udp://", StringComparison.OrdinalIgnoreCase)) t = t.Substring(6);
            t = t.TrimEnd('/');
            // The game's on-screen keyboard won't type ':' for some players: "host port", "host;port", "host,port"
            // and an IPv4 with a fifth number ("1.2.3.4.27460") mean host:port too.
            var m = System.Text.RegularExpressions.Regex.Match(t, @"^([^\s:;,\[\]]+?)(?:\s+|\s*[;,]\s*)(\d{1,5})$");
            if (m.Success && m.Groups[1].Value.IndexOf('.') > 0) t = m.Groups[1].Value + ":" + m.Groups[2].Value;   // a dot: not a room name like "Erekle 2"
            m = System.Text.RegularExpressions.Regex.Match(t, @"^(\d{1,3}(?:\.\d{1,3}){3})\.(\d{1,5})$");
            if (m.Success) t = m.Groups[1].Value + ":" + m.Groups[2].Value;
            if (t.Length == 0 || t.Any(char.IsWhiteSpace)) return false;
            if (t.StartsWith("["))
            {
                int close = t.IndexOf(']');
                if (close < 2) return false;
                host = t.Substring(1, close - 1);
                string rest = t.Substring(close + 1);
                if (rest.Length == 0) return true;
                return rest[0] == ':' && ParsePort(rest.Substring(1), out port);
            }
            int colons = t.Count(c => c == ':');
            if (colons > 1) { host = t; return IPAddress.TryParse(t, out _); }   // a bare IPv6, no port
            if (colons == 1)
            {
                int at = t.IndexOf(':');
                host = t.Substring(0, at);
                if (host.Length == 0 || !ParsePort(t.Substring(at + 1), out port)) return false;
            }
            else host = t;
            if (host.All(char.IsDigit)) return false;   // "1111" or "27460": a port or a typo, not a host
            return host.All(c => char.IsLetterOrDigit(c) || c == '.' || c == '-' || c == '_');
        }

        static bool ParsePort(string s, out int port) => int.TryParse(s, out port) && port > 0 && port < 65536;

        /// <summary>Text from the F10 search that names a server rather than a room: an IP, or a name with a dot
        /// and a port, or a name under a tunnel or VPN domain people paste (ply.gg, ts.net).</summary>
        public static bool LooksLikeAddress(string text)
        {
            if (!TrySplit(text, 1, out string host, out _)) return false;
            string t = text.Trim();
            if (IPAddress.TryParse(host, out _)) return true;
            if (host.IndexOf('.') < 0) return false;
            return t.Contains(":") || IsPlayit(host) || host.EndsWith(".ts.net", StringComparison.OrdinalIgnoreCase);
        }

        /// <summary>A name under one of Playit's tunnel domains.</summary>
        public static bool IsPlayit(string host)
        {
            string h = (host ?? "").Trim().TrimEnd('.');
            return h.EndsWith(".ply.gg", StringComparison.OrdinalIgnoreCase) || h.EndsWith(".playit.gg", StringComparison.OrdinalIgnoreCase)
                   || h.EndsWith(".joinmc.link", StringComparison.OrdinalIgnoreCase);
        }

        /// <summary>Playit gives every tunnel its own public port (name.ply.gg:12345) and forwards it to the game's
        /// port on the host's PC. A Playit name with the game's port (or no port, which means the game's) is almost
        /// always that local port copied by mistake: nothing answers there. True for that mistake.</summary>
        public static bool PlayitLocalPort(string host, int port, int localPort = ServerLink.DefaultPort)
            => IsPlayit(host) && (port == localPort || port == ServerLink.DefaultPort);

        /// <summary>What a guest calling a Playit name on the game's port sees, or null when the address is fine.</summary>
        public static string PlayitPortNote(string host, int port)
            => PlayitLocalPort(host, port)
                ? $"Co-op: Playit addresses end in their own port (like name.ply.gg:12345), not {port}. Copy the whole address from the host's Playit app."
                : null;

        /// <summary>What a guest sees when the address they typed doesn't resolve.</summary>
        public static string NotFoundNote(string host)
        {
            string h = (host ?? "").Length > 40 ? host.Substring(0, 40) : host;
            return IsPlayit(host)
                ? $"Co-op: can't find {h}. Check the spelling, or ask the host for their Playit address again (a new tunnel gets a new one)."
                : $"Co-op: can't find {h}. Check the spelling of the address the host gave you.";
        }

        /// <summary>Text that is only a number, like "27460" or "1111": a port or a typo, never a host to call
        /// (.NET would read it as an IPv4 address and call it for minutes).</summary>
        public static bool IsBareNumber(string text) => System.Text.RegularExpressions.Regex.IsMatch((text ?? "").Trim(), @"^\d{1,10}$");

        /// <summary>What a guest who typed only a number sees.</summary>
        public static string BareNumberNote(string text)
            => $"Co-op: {text.Trim()} is only a number. Type the host's whole address, like name.ply.gg:12345 or 100.x.y.z, or part of their game's name.";

        /// <summary>What a host whose ShareAddress= is a Playit name without its own port sees, or null.</summary>
        public static string SharePortNote(string share, int localPort)
            => TrySplit(share, localPort, out string h, out int p) && PlayitLocalPort(h, p, localPort)
                ? "Co-op: your Playit address has no Playit port. In the Playit app copy the tunnel's whole address (like name.ply.gg:12345) into ShareAddress."
                : null;

        /// <summary>host:port, as players paste it into Server=.</summary>
        public static string Format(string host, int port) => (host.Contains(":") ? "[" + host + "]" : host) + ":" + port;

        /// <summary>Tailscale gives each PC an address in 100.64.0.0/10.</summary>
        public static bool IsTailscale(IPAddress a)
        {
            if (a == null || a.AddressFamily != AddressFamily.InterNetwork) return false;
            var b = a.GetAddressBytes();
            return b[0] == 100 && b[1] >= 64 && b[1] < 128;
        }

        /// <summary>What the router's own internet address (UPnP) says about reaching it from outside:
        /// Shared = the provider's shared range (CGNAT, 100.64.0.0/10); Inner = a home-network range,
        /// so the router sits behind another router (the provider's modem, often itself shared);
        /// Public = friends can reach it. Not an IPv4 address: Public (nothing to warn about).</summary>
        public enum Reach { Public, Inner, Shared }

        public static Reach RouterReach(string ip)
        {
            if (!IPAddress.TryParse(ip ?? "", out var a) || a.AddressFamily != AddressFamily.InterNetwork) return Reach.Public;
            if (IsTailscale(a)) return Reach.Shared;   // the same 100.64.0.0/10 range
            var b = a.GetAddressBytes();
            return b[0] == 10 || (b[0] == 172 && b[1] >= 16 && b[1] < 32) || (b[0] == 192 && b[1] == 168) ? Reach.Inner : Reach.Public;
        }

        /// <summary>The note for a router friends can't reach from outside, or null when they can.</summary>
        public static string UnreachableNote(string ip)
        {
            const string fix = "so friends can't join it directly. Use Playit (only you install it) or Tailscale (everyone does): README-PLAYERS, PLAYING OVER THE INTERNET.";
            switch (RouterReach(ip))
            {
                case Reach.Shared: return $"Co-op server running, but your provider shares your internet address ({ip}, CGNAT), " + fix;
                case Reach.Inner: return $"Co-op server running, but your router is behind another one (its internet side is {ip}, a home-network address: usually the provider's modem), " + fix;
                default: return null;
            }
        }

        /// <summary>This PC's Tailscale address, or null when Tailscale isn't up.</summary>
        public static string LocalTailscale()
        {
            try
            {
                foreach (var nic in NetworkInterface.GetAllNetworkInterfaces())
                {
                    if (nic.OperationalStatus != OperationalStatus.Up) continue;
                    foreach (var u in nic.GetIPProperties().UnicastAddresses)
                        if (IsTailscale(u.Address)) return u.Address.ToString();
                }
            }
            catch (Exception) { }
            return null;
        }

        /// <summary>What a host tells friends, best first: the tunnel address they set (ShareAddress=, from Playit or
        /// similar), this PC's Tailscale address, then the internet address the router opened (when it isn't shared).</summary>
        public static List<string> ForFriends(string shareAddress, string tailscaleIp, string openedPublicIp, int port)
        {
            var list = new List<string>();
            if (TrySplit(shareAddress, port, out string h, out int p)) list.Add((PlayitLocalPort(h, p, port) ? "Playit (missing Playit's port!): " : "Playit/tunnel: ") + Format(h, p));
            if (!string.IsNullOrEmpty(tailscaleIp)) list.Add("Tailscale: " + Format(tailscaleIp, port));
            if (!string.IsNullOrEmpty(openedPublicIp)) list.Add("internet: " + Format(openedPublicIp, port));
            return list;
        }

        /// <summary>The address in a ForFriends entry: "Playit/tunnel: name.ply.gg:12345" gives "name.ply.gg:12345".</summary>
        public static string AddressOf(string entry)
        {
            string e = (entry ?? "").Trim();
            int at = e.LastIndexOf(": ", StringComparison.Ordinal);
            return at < 0 ? e : e.Substring(at + 2).Trim();
        }

        /// <summary>One short line for the notes box (it cuts notes at 90 letters, which hid the addresses at the end of
        /// the long status line from beta.20 on): the first address, and where the rest are. Null without any.</summary>
        public static string InviteNote(IList<string> entries)
        {
            if (entries == null || entries.Count == 0) return null;
            return "Friends join: " + AddressOf(entries[0]) + (entries.Count > 1 ? $" (+{entries.Count - 1} more: F10 twice, Invite friends)" : " (F10 twice: Invite friends)");
        }

        /// <summary>The co-op menu's "Invite friends" row.</summary>
        public static string InviteLabel(IList<string> entries)
        {
            if (entries == null || entries.Count == 0) return "Invite friends: no internet address yet";
            string a = AddressOf(entries[0]);
            return a.Length <= 34 ? "Invite friends: " + a : "Invite friends";
        }

        /// <summary>What the "Invite friends" row says beside the list: every address, and what a friend does with it.</summary>
        public static string InviteHelp(IList<string> entries)
        {
            const string how = "Your friend presses F10 twice, then F, types the address and Enter, then your co-op password.";
            if (entries == null || entries.Count == 0)
                return "No internet address found yet (it can take a few seconds after the game loads).\n"
                     + "Friends on your home network see your game in the Games tab.\n"
                     + "Over the internet: set up Playit (put its address in ShareAddress=) or Tailscale. The setup page shows how: erekle2909.github.io/rdr2-coop\n"
                     + how;
            var b = new System.Text.StringBuilder("Give a friend one of these:\n");
            foreach (string e in entries) b.Append("- ").Append(e).Append('\n');
            b.Append(how).Append("\nEnter copies ").Append(AddressOf(entries[0])).Append(" so you can paste it in a chat.");
            return b.ToString();
        }
    }
}
