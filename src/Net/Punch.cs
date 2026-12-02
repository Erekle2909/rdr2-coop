// Joining a host behind CGNAT without Playit or Tailscale: UDP hole punching.
// The host learns the internet address of its game port from a public STUN
// server (through the game's own socket) and shows it in F10. A joining friend
// learns theirs the same way and posts it to an ntfy.sh topic made from the
// host's address and the room password; the host reads the topic and sends a
// few packets to the friend, so both NATs let the other side's packets in.
// Works when a NAT keeps one public port per socket (most home routers and
// many CGNATs); one that picks a new port per destination still needs Playit.
using System;
using System.IO;
using System.Net;
using System.Net.Sockets;
using System.Security.Cryptography;
using System.Text;
using System.Threading;

namespace RDR2Coop.Net
{
    public static class Punch
    {
        static readonly string[] StunServers = { "stun.l.google.com:19302", "stun.cloudflare.com:3478" };
        const string Ntfy = "https://ntfy.sh/";
        static readonly byte[] Cookie = { 0x21, 0x12, 0xA4, 0x42 };
        public static readonly byte[] Packet = { (byte)'R', (byte)'D', (byte)'C', (byte)'P' };   // not Protocol's magic: Read() ignores it
        public static Action<string> Log = _ => { };   // the mod's log (set by CoopScript); called from background threads

        /// <summary>Worth punching to: a public IPv4 (not this PC, a home network, CGNAT or Tailscale range).</summary>
        public static bool Worth(IPAddress a) =>
            a.AddressFamily == AddressFamily.InterNetwork && !IPAddress.IsLoopback(a) && JoinAddress.RouterReach(a.ToString()) == JoinAddress.Reach.Public;

        /// <summary>A STUN binding request (RFC 5389) from the game's socket; the answer comes back on it.</summary>
        public static void SendStun(UdpClient udp, int turn)
        {
            try
            {
                string[] hp = StunServers[turn % StunServers.Length].Split(':');
                var ip = Array.Find(Dns.GetHostAddresses(hp[0]), a => a.AddressFamily == AddressFamily.InterNetwork);
                if (ip == null) return;
                var req = new byte[20];
                req[1] = 1;   // Binding request, no attributes
                Array.Copy(Cookie, 0, req, 4, 4);
                using (var rng = RandomNumberGenerator.Create()) { var id = new byte[12]; rng.GetBytes(id); Array.Copy(id, 0, req, 8, 12); }
                udp.Send(req, req.Length, new IPEndPoint(ip, int.Parse(hp[1])));
            }
            catch (Exception e) { Log("hole punching: STUN request failed: " + e.Message); }   // asked again later
        }

        /// <summary>A STUN success answer from a STUN port: our address as the internet sees it.</summary>
        public static bool TryReadStun(byte[] d, IPEndPoint from, out IPEndPoint mapped)
        {
            mapped = null;
            if (from.Port != 19302 && from.Port != 3478) return false;
            if (d.Length < 20 || d[0] != 0x01 || d[1] != 0x01) return false;
            for (int i = 0; i < 4; i++) if (d[4 + i] != Cookie[i]) return false;
            for (int i = 20; i + 4 <= d.Length;)
            {
                int type = d[i] << 8 | d[i + 1], len = d[i + 2] << 8 | d[i + 3];
                if (type == 0x0020 && len >= 8 && i + 12 <= d.Length && d[i + 5] == 1)   // XOR-MAPPED-ADDRESS, IPv4
                {
                    int port = (d[i + 6] << 8 | d[i + 7]) ^ 0x2112;
                    var ip = new byte[4];
                    for (int k = 0; k < 4; k++) ip[k] = (byte)(d[i + 8 + k] ^ Cookie[k]);
                    mapped = new IPEndPoint(new IPAddress(ip), port);
                    return true;
                }
                i += 4 + len + (-len & 3);
            }
            return false;
        }

        /// <summary>The ntfy topic a host and its friends meet on: only someone with the address and the password finds it.</summary>
        public static string Topic(IPEndPoint host, string password)
        {
            using (var sha = SHA256.Create())
            {
                var h = sha.ComputeHash(Encoding.UTF8.GetBytes("rdr2coop|" + host + "|" + password));
                return "rdr2coop-" + BitConverter.ToString(h, 0, 16).Replace("-", "").ToLowerInvariant();
            }
        }

        /// <summary>Friend side: "punch me at ip:port". Null when posted, else why not.</summary>
        public static string Post(string topic, IPEndPoint me)
        {
            try
            {
                ServicePointManager.SecurityProtocol |= SecurityProtocolType.Tls12;
                var req = (HttpWebRequest)WebRequest.Create(Ntfy + topic);
                req.Method = "POST";
                req.Timeout = 5000;
                var body = Encoding.ASCII.GetBytes(me.ToString());
                using (var s = req.GetRequestStream()) s.Write(body, 0, body.Length);
                req.GetResponse().Dispose();
                return null;
            }
            catch (Exception e) { return e.Message; }   // tried again in a few seconds
        }

        /// <summary>Host side, on its own thread until stop: reads the topic (null while our address isn't known)
        /// and calls punch for each friend who posts. Reconnects when the topic changes or the stream drops.</summary>
        public static void Listen(Func<string> topic, Action<IPEndPoint> punch, WaitHandle stop, Action<string> log)
        {
            while (!stop.WaitOne(0))
            {
                string t = topic();
                if (t == null) { stop.WaitOne(2000); continue; }
                try
                {
                    ServicePointManager.SecurityProtocol |= SecurityProtocolType.Tls12;
                    var req = (HttpWebRequest)WebRequest.Create(Ntfy + t + "/raw");
                    req.Timeout = 15000;
                    req.ReadWriteTimeout = 70000;   // ntfy sends a keepalive line every 45 s
                    using (var resp = req.GetResponse())
                    using (var r = new StreamReader(resp.GetResponseStream()))
                    {
                        string line;
                        while ((line = r.ReadLine()) != null && !stop.WaitOne(0) && topic() == t)
                        {
                            if (!JoinAddress.TrySplit(line, 0, out string host, out int port) || port == 0 || !IPAddress.TryParse(host, out var ip)) continue;
                            log("hole punching to a friend at " + ip + ":" + port);
                            punch(new IPEndPoint(ip, port));
                        }
                    }
                }
                catch (Exception e) { log("hole punching: " + e.Message); stop.WaitOne(5000); }
            }
        }
    }
}
