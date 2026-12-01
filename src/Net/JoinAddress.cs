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
            return t.Contains(":") || host.EndsWith(".ply.gg", StringComparison.OrdinalIgnoreCase) || host.EndsWith(".ts.net", StringComparison.OrdinalIgnoreCase)
                   || host.EndsWith(".playit.gg", StringComparison.OrdinalIgnoreCase);
        }

        /// <summary>host:port, as players paste it into Server=.</summary>
        public static string Format(string host, int port) => (host.Contains(":") ? "[" + host + "]" : host) + ":" + port;

        /// <summary>Tailscale gives each PC an address in 100.64.0.0/10.</summary>
        public static bool IsTailscale(IPAddress a)
        {
            if (a == null || a.AddressFamily != AddressFamily.InterNetwork) return false;
            var b = a.GetAddressBytes();
            return b[0] == 100 && b[1] >= 64 && b[1] < 128;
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
            if (TrySplit(shareAddress, port, out string h, out int p)) list.Add("Playit/tunnel: " + Format(h, p));
            if (!string.IsNullOrEmpty(tailscaleIp)) list.Add("Tailscale: " + Format(tailscaleIp, port));
            if (!string.IsNullOrEmpty(openedPublicIp)) list.Add("internet: " + Format(openedPublicIp, port));
            return list;
        }
    }
}
