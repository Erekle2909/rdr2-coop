// Joining a host behind CGNAT without Playit or Tailscale: UDP hole punching.
// The host learns the internet address of its game port from a public STUN
// server (through the game's own socket) and shows it in F10. A joining friend
// learns theirs the same way and posts it to an ntfy.sh topic made from the
// host's address and the room password; the host reads the topic and sends a
// few packets to the friend, so both NATs let the other side's packets in.
// Works when a NAT keeps one public port per socket (most home routers and
// many CGNATs); one that picks a new port per destination still needs Playit.
using System;
using System.Collections.Generic;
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
        internal static string Ntfy = "https://ntfy.sh/";   // the tests use a server of their own
        static readonly byte[] Cookie = { 0x21, 0x12, 0xA4, 0x42 };
        public static readonly byte[] Packet = { (byte)'R', (byte)'D', (byte)'C', (byte)'P' };   // not Protocol's magic: Read() ignores it
        public static Action<string> Log = _ => { };   // the mod's log (set by CoopScript); called from background threads
        public static volatile bool Enabled = true;    // [Coop] HolePunch=No switches STUN + ntfy off

        /// <summary>Worth punching to: a public IPv4 (not this PC, a home network, CGNAT or Tailscale range).</summary>
        public static bool Worth(IPAddress a) =>
            a != null && a.AddressFamily == AddressFamily.InterNetwork && !IPAddress.IsLoopback(a)
            && JoinAddress.RouterReach(a.ToString()) == JoinAddress.Reach.Public;

        /// <summary>Whether a guest joining serverHost (resolved to ip) should run STUN + ntfy hole punching.
        /// Tunnel / VPN hostnames (.ply.gg, .playit.gg, .ts.net) resolve to public IPs but are already relays.</summary>
        public static bool ShouldPunchHost(string serverHost, IPAddress ip)
        {
            if (!Enabled || string.IsNullOrEmpty(serverHost)) return false;
            string h = serverHost.Trim();
            if (h.EndsWith(".ply.gg", StringComparison.OrdinalIgnoreCase)
                || h.EndsWith(".playit.gg", StringComparison.OrdinalIgnoreCase)
                || h.EndsWith(".ts.net", StringComparison.OrdinalIgnoreCase))
                return false;
            return Worth(ip);
        }

        /// <summary>A STUN binding request (RFC 5389) from the game's socket; returns the 12-byte transaction ID sent, or null.</summary>
        public static byte[] SendStun(UdpClient udp, int turn)
        {
            try
            {
                string[] hp = StunServers[turn % StunServers.Length].Split(':');
                var ip = Array.Find(Dns.GetHostAddresses(hp[0]), a => a.AddressFamily == AddressFamily.InterNetwork);
                if (ip == null) return null;
                var req = new byte[20];
                req[1] = 1;   // Binding request, no attributes
                Array.Copy(Cookie, 0, req, 4, 4);
                var id = new byte[12];
                using (var rng = RandomNumberGenerator.Create()) rng.GetBytes(id);
                Array.Copy(id, 0, req, 8, 12);
                udp.Send(req, req.Length, new IPEndPoint(ip, int.Parse(hp[1])));
                return id;
            }
            catch (ObjectDisposedException) { return null; }   // the server or link was closed meanwhile: nothing to ask for
            catch (Exception e)
            {
                Log("hole punching: STUN request failed: " + e.Message);
                return null;
            }
        }

        /// <summary>A STUN success answer from a STUN port: our address as the internet sees it.
        /// When expectedTxA or expectedTxB is given, the 12-byte transaction ID in the header must match one of them.</summary>
        public static bool TryReadStun(byte[] d, IPEndPoint from, out IPEndPoint mapped, byte[] expectedTxA = null, byte[] expectedTxB = null)
        {
            mapped = null;
            if (from == null || (from.Port != 19302 && from.Port != 3478)) return false;
            if (d == null || d.Length < 20 || d[0] != 0x01 || d[1] != 0x01) return false;
            for (int i = 0; i < 4; i++) if (d[4 + i] != Cookie[i]) return false;
            if ((expectedTxA != null || expectedTxB != null) && !TxEquals(d, 8, expectedTxA) && !TxEquals(d, 8, expectedTxB))
                return false;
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

        static bool TxEquals(byte[] d, int offset, byte[] tx)
        {
            if (tx == null || tx.Length != 12 || d.Length < offset + 12) return false;
            for (int i = 0; i < 12; i++) if (d[offset + i] != tx[i]) return false;
            return true;
        }

        /// <summary>Rate-limits and filters incoming punch requests: public IPv4 only, at most once per 3 s per IP and 8 per 5 s overall.</summary>
        public static bool AllowPunch(IPAddress ip, Dictionary<IPAddress, int> lastByIp, Queue<int> window, int nowTick)
        {
            if (!Worth(ip)) return false;
            while (window.Count > 0 && unchecked(nowTick - window.Peek()) >= 5000) window.Dequeue();
            if (window.Count >= 8) return false;
            if (lastByIp.TryGetValue(ip, out int prev) && unchecked(nowTick - prev) < 3000) return false;
            if (lastByIp.Count > 256) lastByIp.Clear();
            lastByIp[ip] = nowTick;
            window.Enqueue(nowTick);
            return true;
        }

        /// <summary>Our port's internet address as each of the two STUN servers sees it. A router that gives every
        /// destination its own port (a symmetric or "strict" NAT) shows two different ones: the address one STUN server
        /// saw is useless to anyone else, so hole punching can't work through it. Players' logs (3 Dec): hosts whose
        /// port changed every session, and guests whose host punched 74 times without a packet getting through.</summary>
        public sealed class NatCheck
        {
            IPEndPoint _a, _b;   // as seen by StunServers[0] (port 19302) and StunServers[1] (port 3478)
            int _differ;         // answers in a row that disagreed with the other server's last one
            public bool Known => _a != null && _b != null;
            /// <summary>Two answers in a row disagreed: one could be the router renewing our mapping between them.</summary>
            public bool Strict { get; private set; }

            /// <summary>One STUN answer: from is the STUN server it came from, mapped what it saw. True when this
            /// answer is the one that showed the router is strict.</summary>
            public bool Saw(IPEndPoint from, IPEndPoint mapped)
            {
                if (from == null || mapped == null) return false;
                if (from.Port == 19302) _a = mapped; else _b = mapped;
                if (!Known) return false;
                if (_a.Equals(_b)) { _differ = 0; Strict = false; return false; }
                if (++_differ < 2 || Strict) return false;
                Strict = true;
                return true;
            }

            public string Ports => (_a?.Port.ToString() ?? "?") + " and " + (_b?.Port.ToString() ?? "?");
        }

        /// <summary>The host's note for a strict router.</summary>
        public const string StrictHostNote = "Co-op: your router gives each friend a different port (strict NAT), so they can't join you directly. Use Playit (only you install it) or Tailscale.";
        /// <summary>The guest's note for a strict router.</summary>
        public const string StrictGuestNote = "your router gives each address its own port (strict NAT), so a direct join may fail: ask the host for a Playit address";

        /// <summary>How long and how often a guest asks the host (through ntfy) to punch: a round starts when the guest
        /// starts calling, posts every 4 s then every 15 s, waits a minute after each 429 (ntfy's free limit) and gives up
        /// after GiveUpMs, a third 429 or MaxStunTries unanswered STUN requests, so a host on an older build or with
        /// HolePunch=No doesn't leave the guest posting forever.</summary>
        public sealed class Budget
        {
            public const int GiveUpMs = 180000, MaxStunTries = 20, MaxRateLimits = 3, RateLimitPauseMs = 60000;
            int _start, _lastPost, _nextAllowed, _rateLimits, _stunTries;
            public int Posts { get; private set; }
            public string GaveUp { get; private set; }   // why we stopped this round, or null

            public void Reset(int now) { _start = now; _lastPost = now - 60000; _nextAllowed = now; _rateLimits = 0; _stunTries = 0; Posts = 0; GaveUp = null; }

            /// <summary>Whether another STUN request may go out; false (and GaveUp set) once MaxStunTries went unanswered.</summary>
            public bool MayAskStun()
            {
                if (GaveUp != null) return false;
                if (_stunTries >= MaxStunTries) { GaveUp = "no STUN server answered, so we can't tell the host where to punch"; return false; }
                _stunTries++;
                return true;
            }

            /// <summary>Whether a post is due now; false (and GaveUp set) once the round ran out of time.</summary>
            public bool MayPost(int now)
            {
                if (GaveUp != null) return false;
                if (unchecked(now - _start) >= GiveUpMs) { GaveUp = "the host never answered our direct-join requests"; return false; }
                if (unchecked(now - _nextAllowed) < 0) return false;
                return unchecked(now - _lastPost) >= (Posts < 30 ? 4000 : 15000);
            }

            /// <summary>Records a post's result (null = posted, else the error text).</summary>
            public void Posted(string err, int now)
            {
                _lastPost = now;
                if (err == null) { Posts++; return; }
                if (err.Contains("429"))
                {
                    if (++_rateLimits >= MaxRateLimits) GaveUp = "ntfy.sh keeps refusing our requests (too many)";
                    else _nextAllowed = unchecked(now + RateLimitPauseMs);
                }
            }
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

        // The port in a friend's address goes stale: the router gives the host a new one each session, or friends type the
        // address without it. So the host also listens on a topic without the port (still the address and the password):
        // "port? ip:port" there gets the friend punched to, and the host's present address posted on the answers' topic.
        const string PortAsk = "port? ";
        static string AskTopic(IPAddress host, string password) => Topic(new IPEndPoint(host, 0), password);
        static string AnswerTopic(IPAddress host, string password) => AskTopic(host, password) + "-port";
        public const int PortAnswerEveryMs = 10000;   // at most this often, whoever asks: ntfy limits the host's posts too

        /// <summary>Friend side: "punch me at ip:port, and which port is yours?". Null when posted, else why not.</summary>
        public static string AskPort(IPEndPoint host, string password, IPEndPoint me) => PostText(AskTopic(host.Address, password), PortAsk + me);

        /// <summary>Friend side: the host's answer to AskPort from the last minutes, or null.</summary>
        public static IPEndPoint ReadPort(IPEndPoint host, string password)
        {
            try
            {
                ServicePointManager.SecurityProtocol |= SecurityProtocolType.Tls12;
                var req = (HttpWebRequest)WebRequest.Create(Ntfy + AnswerTopic(host.Address, password) + "/raw?poll=1&since=2m");
                req.Timeout = req.ReadWriteTimeout = 5000;
                using (var resp = req.GetResponse())
                using (var r = new StreamReader(resp.GetResponseStream())) return LastPort(r.ReadToEnd(), host.Address);
            }
            catch (Exception e) { Log("hole punching: couldn't ask for the host's port: " + e.Message); return null; }
        }

        /// <summary>The newest line that is the host's own address with a port; anything else is ignored.</summary>
        internal static IPEndPoint LastPort(string lines, IPAddress host)
        {
            IPEndPoint last = null;
            foreach (var line in (lines ?? "").Split('\n'))
                if (JoinAddress.TrySplit(line, 0, out string h, out int port) && port != 0 && IPAddress.TryParse(h, out var ip) && ip.Equals(host))
                    last = new IPEndPoint(ip, port);
            return last;
        }

        /// <summary>Friend side: "punch me at ip:port". Null when posted, else why not.</summary>
        public static string Post(string topic, IPEndPoint me) => PostText(topic, me.ToString());

        static string PostText(string topic, string text)
        {
            try
            {
                ServicePointManager.SecurityProtocol |= SecurityProtocolType.Tls12;
                var req = (HttpWebRequest)WebRequest.Create(Ntfy + topic);
                req.Method = "POST";
                req.Timeout = 5000;
                var body = Encoding.ASCII.GetBytes(text);
                using (var s = req.GetRequestStream()) s.Write(body, 0, body.Length);
                req.GetResponse().Dispose();
                return null;
            }
            catch (Exception e) { return e.Message; }   // tried again in a few seconds
        }

        /// <summary>Host side, on its own thread until stop: reads our topics (host is null while our address isn't known)
        /// and calls punch for each friend who posts. Reconnects when the topic changes or the stream drops.</summary>
        public static void Listen(Func<IPEndPoint> host, string password, Action<IPEndPoint> punch, WaitHandle stop, Action<string> log)
        {
            var lastByIp = new Dictionary<IPAddress, int>();
            var window = new Queue<int>();
            int answered = Environment.TickCount - PortAnswerEveryMs;
            while (!stop.WaitOne(0))
            {
                if (!Enabled) { stop.WaitOne(2000); continue; }
                var me = host();
                if (me == null) { stop.WaitOne(2000); continue; }
                HttpWebRequest req = null;
                WebResponse open = null;   // what we're reading from: Abort alone doesn't end a read on .NET 9
                RegisteredWaitHandle abortReg = null;
                try
                {
                    ServicePointManager.SecurityProtocol |= SecurityProtocolType.Tls12;
                    req = (HttpWebRequest)WebRequest.Create(Ntfy + Topic(me, password) + "," + AskTopic(me.Address, password) + "/raw");
                    req.Timeout = 15000;
                    req.ReadWriteTimeout = 70000;   // ntfy sends a keepalive line every 45 s
                    abortReg = ThreadPool.RegisterWaitForSingleObject(
                        stop, (s, _) =>
                        {
                            try { ((HttpWebRequest)s).Abort(); } catch (Exception) { }
                            try { Volatile.Read(ref open)?.Close(); } catch (Exception) { }
                        }, req, -1, true);
                    using (var resp = req.GetResponse())
                    using (var r = new StreamReader(resp.GetResponseStream()))
                    {
                        Volatile.Write(ref open, resp);
                        if (stop.WaitOne(0)) break;   // stopped just before that line
                        string line;
                        while ((line = r.ReadLine()) != null && !stop.WaitOne(0) && Enabled && me.Equals(host()))
                        {
                            bool asks = line.StartsWith(PortAsk, StringComparison.Ordinal);
                            if (asks) line = line.Substring(PortAsk.Length);
                            if (!JoinAddress.TrySplit(line, 0, out string friend, out int port) || port == 0 || !IPAddress.TryParse(friend, out var ip)) continue;
                            if (!AllowPunch(ip, lastByIp, window, Environment.TickCount)) continue;
                            log("hole punching to a friend at " + ip + ":" + port);
                            punch(new IPEndPoint(ip, port));
                            if (!asks || unchecked(Environment.TickCount - answered) < PortAnswerEveryMs) continue;
                            answered = Environment.TickCount;
                            string err = PostText(AnswerTopic(me.Address, password), me.ToString());
                            log("hole punching: told a friend our port is " + me.Port + (err == null ? "" : ": failed: " + err));
                        }
                    }
                }
                catch (Exception e)
                {
                    if (stop.WaitOne(0)) break;
                    log("hole punching: " + e.Message);
                    stop.WaitOne(5000);
                }
                finally
                {
                    if (abortReg != null) abortReg.Unregister(null);
                }
            }
        }
    }
}
