// One game's link to the relay server (server/relay.py). Receiving happens on
// a background thread; everything else (joining, keepalive, timeouts, events)
// runs when the game calls Poll() from its tick, so game code never sees
// other threads. The one exception: while the tick is stalled (pause menu,
// alt-tab, loading screen: ScriptHookRDR2DotNet doesn't tick then) the
// receiver thread sends the keepalive Hello itself, so the server never times
// a living game out, and it drops the packets that would be stale anyway.
// That thread may only touch sockets, Protocol bytes, Environment.TickCount
// and this class's locked fields: never natives, Game.*, Say, events or Drop
// (a native from a foreign thread deadlocks or aborts the script).
using System;
using System.Collections.Concurrent;
using System.Collections.Generic;
using System.Linq;
using System.Net;
using System.Net.Sockets;
using System.Threading;

namespace RDR2Coop.Net
{
    public enum LinkState { Connecting, Connected, Closed }

    public sealed class ServerLink : IDisposable
    {
        public const int DefaultPort = 27460;
        // Nothing from the server this long: dropped. 5 s until 0.9.0-beta.20: the 3 Dec logs have guests dropped 25-45 s
        // after joining, again on each rejoin, with their own game ticking fine; a link that goes quiet for a few seconds
        // (Wi-Fi, a busy router, the host's game loading) now rides it out. The relay waits longer still (Relay.TimeoutS).
        public const int TimeoutMs = 10000;
        const int LateChallengeMs = 5000;  // a Challenge this soon after joining is a late one from the join itself
        const int StatsEveryMs = 60000;   // a link line in the log this often while in a session
        const int HelloEveryMs = 1000;      // while joining
        const int KeepaliveEveryMs = 2000;  // once in: the server answers with Welcome
        const int StallMs = 1000;           // no Poll for this long: the game isn't ticking

        volatile LinkState _state = LinkState.Connecting;
        public LinkState State { get => _state; private set => _state = value; }
        public string Name { get; }
        public string Build { get; set; } = "";   // the mod version and build, told to the server at login (its join log)
        public byte MyId { get; private set; }
        public byte HostId { get; private set; }
        public bool IAmHost => MyId != 0 && MyId == HostId;
        public List<RosterEntry> Roster { get; private set; } = new List<RosterEntry>();
        // Traffic counters for the dev bridge's /net: packets from the server (counted on the main tick) and to it.
        public long PacketsIn { get; private set; }
        public long BytesIn { get; private set; }
        long _packetsOut, _bytesOut;
        public long PacketsOut => Interlocked.Read(ref _packetsOut);
        public long BytesOut => Interlocked.Read(ref _bytesOut);
        public int LocalPort => ((IPEndPoint)_udp.Client.LocalEndPoint).Port;

        public event Action Joined;
        public event Action<string> Disconnected;
        public event Action RosterChanged;
        public event Action<byte, PlayerState, long> StateReceived;
        public event Action<byte, WorldSnapshot, long> WorldReceived;
        public event Action<byte, Hit> HitReceived;
        public event Action<byte, PartyMsg> PartyReceived;
        public event Action<byte, Appearance> AppearanceReceived;
        public event Action<byte, List<Objective>> ObjectivesReceived;
        public event Action<byte, GuestAction> ActionReceived;
        public event Action<byte, NoticeMsg> NoticeReceived;
        public event Action<byte, ushort, Appearance> EntityLookReceived;
        /// <summary>Once per call when the server hasn't answered at all for NoAnswerMs: a wrong address, a host that
        /// isn't up, or (hole punching) a wrong password, which the host can't even refuse because it never hears us.</summary>
        public event Action<string> NoAnswer;
        public const int NoAnswerMs = 20000;
        const int StrictSayAfterMs = 8000;   // a strict router is said only if the host hasn't answered by then

        /// <summary>A port from the settings, or DefaultPort when it isn't 1..65535 (a typo there used to stop the server starting).</summary>
        public static int ValidPort(int port) => port >= 1 && port <= 65535 ? port : DefaultPort;
        long _callingSinceMs = -1, _polledMs = -1;
        bool _noAnswerSaid;
        bool _wasIn;   // we were in this game before: silence now means the host left, not that we can't get in

        readonly UdpClient _udp;
        volatile IPEndPoint _server;   // its port can change while we call: the host's router gave it a new one (AskPort)
        readonly string _password;
        readonly bool _preferHost;
        readonly ConcurrentQueue<(IPEndPoint from, byte[] data)> _inbox = new ConcurrentQueue<(IPEndPoint, byte[])>();
        readonly Thread _receiver;
        volatile bool _running = true;
        long _lastHeardMs, _connectedMs;
        // One Hello clock for both threads: two Hellos less than a second apart would
        // leave two challenges open, and the Auth to the first is "wrong password".
        readonly object _helloLock = new object();
        int _lastHelloTick = Environment.TickCount - HelloEveryMs;
        volatile int _lastPollTick = Environment.TickCount;
        uint _hitSeq;
        readonly HashSet<(byte, uint)> _seenHits = new HashSet<(byte, uint)>();
        readonly Queue<(byte, uint)> _seenOrder = new Queue<(byte, uint)>();
        readonly WorldAssembler _assembler = new WorldAssembler();
        volatile IPEndPoint _mine;   // our socket's internet address, from STUN (hole punching, Punch.cs)
        volatile byte[] _stunTxA, _stunTxB;
        volatile bool _heardHost;    // any packet from the server since we started calling
        readonly Punch.NatCheck _nat = new Punch.NatCheck();   // our router's kind, from both STUN servers
        volatile string _strictSaid;   // set by ReceiveLoop when our router is strict; said once by Poll
        volatile string _punchGaveUp;   // set by PunchLoop when it stops asking the host to punch; said once by Poll
        int _stunTurn;
        readonly bool _punching;
        // Link counters (receiver thread writes the rx ones, Send the tx ones; read for the log): what the link did before
        // a drop, which the logs couldn't tell (3 Dec: 57 drops, no word on whether anything still arrived).
        volatile int _lastRxTick = Environment.TickCount;
        int _rxPackets, _rxBytes, _txPackets, _txBytes, _hellos, _longestQuietMs;
        int _statsRx, _statsRxBytes, _statsTx, _statsHellos;   // at the last stats line
        long _statsAtMs = -1;
        volatile string _stats;
        /// <summary>What the link looked like when it dropped for silence (counts, quiet time), for the log; else null.</summary>
        public string DropDetail { get; private set; }
        /// <summary>A link line once a minute while in a session (null between): packets each way, the longest quiet.</summary>
        public string TakeStats() => Interlocked.Exchange(ref _stats, null);

        public ServerLink(string name, bool preferHost, string password, string serverHost, int port = DefaultPort)
        {
            Name = name ?? "";
            _preferHost = preferHost;
            _password = password ?? "";
            var all = Dns.GetHostAddresses(serverHost);
            var ip = Array.Find(all, a => a.AddressFamily == AddressFamily.InterNetwork) ?? all[0];
            _server = new IPEndPoint(ip, port);
            _udp = new UdpClient(0, ip.AddressFamily) { Client = { ReceiveTimeout = 1000 } };   // the receiver wakes once a second even when nothing arrives
            IgnoreConnectionResets(_udp);
            _punching = Punch.ShouldPunchHost(serverHost, ip);
            _receiver = new Thread(ReceiveLoop) { IsBackground = true, Name = "RDR2Coop.Receive" };
            _receiver.Start();
            if (_punching) new Thread(PunchLoop) { IsBackground = true, Name = "RDR2Coop.Punch" }.Start();
        }

        // While joining a public address: learn ours from STUN, then ask the host (through ntfy) to punch to it
        // every few seconds. Our own Hellos to the host open our side of the NAT.
        void PunchLoop()
        {
            string topic = Punch.Topic(_server, _password);
            bool asked = false;   // our last post asked the host for its port: look for the answer before the next one
            var budget = new Punch.Budget();
            bool calling = false;
            int natAsks = 0;
            Punch.Log($"hole punching: joining {_server} from local port {LocalPort}");
            while (_running && Punch.Enabled)
            {
                int now = Environment.TickCount;
                if (State != LinkState.Connecting) calling = false;
                else if (!calling) { calling = true; budget.Reset(now); }   // a new round each time we start calling
                else if (!_heardHost && budget.GaveUp == null)
                {
                    if (_mine == null)
                    {
                        if (budget.MayAskStun())
                        {
                            var tx = Punch.SendStun(_udp, _stunTurn++);
                            if (tx != null) { _stunTxB = _stunTxA; _stunTxA = tx; }
                            if (_stunTurn % 5 == 0) Punch.Log($"hole punching: no STUN answer after {_stunTurn} tries");
                        }
                    }
                    else
                    {
                        if (!_nat.Known && natAsks++ < 4)
                        {
                            // The other STUN server's view too (one a second, a few times): a strict router shows each its own port.
                            var tx = Punch.SendStun(_udp, _stunTurn++);
                            if (tx != null) { _stunTxB = _stunTxA; _stunTxA = tx; }
                        }
                        if (budget.MayPost(now))
                        {
                            if (asked && Punch.ReadPort(_server, _password) is IPEndPoint moved && MoveTo(moved)) topic = Punch.Topic(_server, _password);
                            // Every third post goes where the host listens whatever its port is: the port we were given may
                            // be an old one, or the game's own where the host's router uses another (half the hosts' logs).
                            asked = budget.Posts % 3 == 1;
                            string err = asked ? Punch.AskPort(_server, _password, _mine) : Punch.Post(topic, _mine);
                            budget.Posted(err, Environment.TickCount);
                            if (err != null || budget.Posts % 10 == 1) Punch.Log($"hole punching: asked the host to punch to {_mine} ({(err == null ? "posted, " + budget.Posts + " so far" : "post failed: " + err)}); heard from host: {_heardHost}");
                        }
                    }
                    if (budget.GaveUp != null && !_heardHost)
                    {
                        Punch.Log("hole punching: stopped: " + budget.GaveUp);
                        _punchGaveUp = budget.GaveUp;   // said on the game thread by Poll
                    }
                }
                Thread.Sleep(1000);
            }
        }

        /// <summary>The host's port as the host itself told it: call that one from now on. Only the port may differ, and only
        /// while nothing answers on the one we have. True when we moved.</summary>
        internal bool MoveTo(IPEndPoint host)
        {
            var had = _server;
            if (host == null || _heardHost || State != LinkState.Connecting || !host.Address.Equals(had.Address) || host.Port == had.Port) return false;
            _server = host;
            Punch.Log($"hole punching: the host's port is {host.Port} now, not {had.Port}: calling that one");
            return true;
        }

        // Call once per game tick with a steady millisecond clock.
        public void Poll(long nowMs)
        {
            if (State == LinkState.Closed) return;
            _lastPollTick = Environment.TickCount;
            // Time without ticks (a loading screen, the pause menu) isn't the host's silence: we weren't calling either.
            if (_callingSinceMs >= 0 && nowMs - _polledMs > StallMs) _callingSinceMs += nowMs - _polledMs;
            _polledMs = nowMs;

            while (_inbox.TryDequeue(out var msg))
                if (msg.from.Equals(_server)) { PacketsIn++; BytesIn += msg.data.Length; Handle(msg.data, nowMs); }

            HelloIfDue(State == LinkState.Connected ? KeepaliveEveryMs : HelloEveryMs);

            if (State != LinkState.Connecting) _callingSinceMs = -1;
            else if (_callingSinceMs < 0) { _callingSinceMs = nowMs; _noAnswerSaid = false; _heardHost = false; }
            else if (!_noAnswerSaid && !_heardHost && nowMs - _callingSinceMs > NoAnswerMs)
            {
                _noAnswerSaid = true;
                NoAnswer?.Invoke(_wasIn ? $"no answer from {_server} since we lost it: {ConnectHelp.HostGone}"
                    : IPAddress.IsLoopback(_server.Address) ? $"nothing answers on this PC ({_server}): no co-op server runs here"
                    : _punching && _nat.Strict ? "no answer yet: " + Punch.StrictGuestNote
                    : _punching
                    ? $"no answer from {_server} yet: check the room password (it must match the host's exactly) and that the host's game is loaded in story mode"
                    : $"no answer from {_server} yet: check the address and that the host's game is loaded in story mode");
            }

            string strict = _strictSaid;
            if (strict != null && (State != LinkState.Connecting || _heardHost)) _strictSaid = null;   // we got in anyway
            else if (strict != null && _callingSinceMs >= 0 && nowMs - _callingSinceMs > StrictSayAfterMs)
            {
                _strictSaid = null;
                NoAnswer?.Invoke(strict);
            }

            string gaveUp = _punchGaveUp;
            if (gaveUp != null)
            {
                _punchGaveUp = null;
                if (State == LinkState.Connecting && !_heardHost && !_wasIn)   // we got in before: reaching them isn't the problem
                    NoAnswer?.Invoke($"can't reach {_server} directly ({gaveUp}): the host needs 0.9.0-beta.17 or newer with HolePunch=Yes, or share a Playit/Tailscale address instead");
            }

            int quiet = unchecked(Environment.TickCount - _lastRxTick);   // the receiver's clock: a slow tick isn't silence
            if (State == LinkState.Connected && nowMs - _lastHeardMs > TimeoutMs && quiet > TimeoutMs)
            {
                DropDetail = $"nothing from {_server} for {quiet / 1000.0:0.0} s (handled {(nowMs - _lastHeardMs) / 1000.0:0.0} s ago); " +
                             $"in the session {(nowMs - _connectedMs) / 1000} s: in {_rxPackets} packets ({_rxBytes / 1024} KB), out {_txPackets} ({_txBytes / 1024} KB), " +
                             $"keepalives {_hellos}, longest quiet before {_longestQuietMs} ms, game ticking {!Stalled}, local port {LocalPort}";
                Drop("server not answering", nowMs);
            }
            else if (State == LinkState.Connected)
            {
                if (_statsAtMs < 0) _statsAtMs = nowMs;
                else if (nowMs - _statsAtMs >= StatsEveryMs)
                {
                    int rx = _rxPackets - _statsRx, rxb = _rxBytes - _statsRxBytes, tx = _txPackets - _statsTx, h = _hellos - _statsHellos;
                    _stats = $"link: last {(nowMs - _statsAtMs) / 1000} s: in {rx} packets ({rxb / 1024} KB, {rxb / 1024.0 / ((nowMs - _statsAtMs) / 1000.0):0.0} KB/s), out {tx}, keepalives {h}, longest quiet {_longestQuietMs} ms";
                    _statsAtMs = nowMs; _statsRx = _rxPackets; _statsRxBytes = _rxBytes; _statsTx = _txPackets; _statsHellos = _hellos;
                    _longestQuietMs = 0;
                }
            }
        }

        void HelloIfDue(int everyMs)
        {
            lock (_helloLock)
            {
                if (unchecked(Environment.TickCount - _lastHelloTick) < everyMs) return;
                _lastHelloTick = Environment.TickCount;
            }
            Interlocked.Increment(ref _hellos);
            Send(Protocol.Hello(Name, _preferHost, Build));
        }

        bool Stalled => unchecked(Environment.TickCount - _lastPollTick) > StallMs;

        // What the receiver keeps while the tick is stalled: positions, snapshots and
        // challenges are stale by the time the game is back (and a minute of them is
        // thousands of packets), and so are hits on us (the game was frozen: it took
        // none). Hits on our NPCs and actions (a hogtie, which the follower never
        // resends) are few and wait for the first tick back, like Welcome, Roster,
        // Reject, Notice and the rest. A packet too short to have a type is left for
        // Handle to reject.
        internal static bool KeepWhileStalled(byte[] d)
        {
            if (d.Length < 5) return true;
            switch ((PacketType)d[4])
            {
                case PacketType.State: case PacketType.World: case PacketType.Challenge: return false;
                case PacketType.Hit: return d.Length >= 13 && (d[11] | d[12]) != 0;   // EntityId after magic, type, from, to, seq: 0 = us
                default: return true;
            }
        }

        public void SendState(PlayerState s) { if (State == LinkState.Connected) Send(Protocol.State(s)); }

        public void SendWorld(WorldSnapshot w)
        {
            if (State != LinkState.Connected) return;
            foreach (var packet in Protocol.World(w)) Send(packet);
        }

        // Hits matter more than positions: send each one twice, the receiver
        // drops the repeat by (sender, sequence).
        public void SendHit(byte to, ushort entityId, short damage, int bone, uint weapon = 0) => SendTrackedHit(to, entityId, damage, bone, weapon);
        public uint SendTrackedHit(byte to, ushort entityId, short damage, int bone, uint weapon = 0)
        {
            if (State != LinkState.Connected || to == 0 || to == MyId) return 0;
            var data = Protocol.HitPacket(new Hit { Seq = ++_hitSeq, EntityId = entityId, Damage = damage, Bone = bone, Weapon = weapon }, to);
            Send(data);
            Send(data);
            return _hitSeq;
        }

        public void SendParty(PartyMsg m) { if (State == LinkState.Connected) Send(Protocol.PartyPacket(m)); }

        public void SendAppearance(Appearance a) { if (State == LinkState.Connected) Send(Protocol.AppearancePacket(a)); }

        public void SendEntityLook(ushort id, Appearance a) { if (State == LinkState.Connected) Send(Protocol.EntityLookPacket(id, a)); }

        public void SendObjectives(List<Objective> o) { if (State == LinkState.Connected) Send(Protocol.ObjectivesPacket(o)); }

        public void SendNotice(byte to, NoticeKind kind, string text)
        {
            if (State == LinkState.Connected && to != MyId) Send(Protocol.NoticePacket(new NoticeMsg { Kind = kind, Text = text }, to));
        }

        // Like hits: twice, deduplicated by (sender, sequence) on arrival.
        // Extra is kind-specific payload (e.g. a migration grant carries the
        // new owner's entity id so the owner can bind its mirror).
        public void SendAction(byte to, ActionKind kind, ushort entityId, ushort extra = 0)
        {
            if (State != LinkState.Connected || to == 0 || to == MyId) return;
            var data = Protocol.ActionPacket(new GuestAction { Seq = ++_hitSeq, Kind = kind, EntityId = entityId, Extra = extra }, to);
            Send(data);
            Send(data);
        }

        public string NameOf(byte id) => Roster.Find(e => e.Id == id).Name ?? "?";

        void Handle(byte[] data, long nowMs)
        {
            var p = Protocol.Read(data, data.Length);
            if (p == null) return;
            _lastHeardMs = nowMs;

            switch (p.Type)
            {
                case PacketType.Challenge:
                    // The server only challenges an address it doesn't know: it dropped us (a dead
                    // link, a restart). Start again cleanly instead of rejoining with stale puppets,
                    // copies and area owner. Not in the first seconds: a late challenge from joining.
                    if (State == LinkState.Connected && nowMs - _connectedMs > LateChallengeMs) Drop("the server forgot us", nowMs);
                    lock (_helloLock) _lastHelloTick = Environment.TickCount;   // this Auth answers it: no second Hello for a second
                    Send(Protocol.Auth(p.Nonce, _password));
                    return;
                case PacketType.Welcome:
                    if (p.ProtocolVersion != Protocol.Version) return;
                    bool fresh = State != LinkState.Connected || MyId != p.MyId;
                    MyId = p.MyId;
                    HostId = p.HostId;
                    if (fresh)
                    {
                        _seenHits.Clear();
                        _seenOrder.Clear();
                        _assembler.Clear();
                        State = LinkState.Connected;
                        _wasIn = true;
                        _connectedMs = nowMs;
                        _statsAtMs = -1; _longestQuietMs = 0; DropDetail = null;
                        _rxPackets = _rxBytes = _txPackets = _txBytes = _hellos = 0;
                        _statsRx = _statsRxBytes = _statsTx = _statsHellos = 0;
                        Joined?.Invoke();
                    }
                    return;
                case PacketType.Reject:
                    State = LinkState.Closed;
                    Disconnected?.Invoke("refused: " + p.Reason);
                    return;
                case PacketType.Roster:
                    foreach (var gone in Roster.Where(o => !p.Roster.Exists(n => n.Id == o.Id))) _assembler.Forget(gone.Id);
                    bool changed = RosterDiffers(Roster, p.Roster);
                    Roster = p.Roster;
                    var host = p.Roster.Find(e => e.Role == PlayerRole.Host);
                    HostId = host.Id;
                    if (changed) RosterChanged?.Invoke();
                    return;
            }

            if (State != LinkState.Connected || p.From == 0 || p.From == MyId) return;
            if (p.Type == PacketType.State) StateReceived?.Invoke(p.From, p.State, nowMs);
            else if (p.Type == PacketType.World && _assembler.Add(p.From, p.World, out var whole)) WorldReceived?.Invoke(p.From, whole, nowMs);
            else if (p.Type == PacketType.Hit && FirstTime(p.From, p.Hit.Seq)) HitReceived?.Invoke(p.From, p.Hit);
            else if (p.Type == PacketType.Party) PartyReceived?.Invoke(p.From, p.Party);
            else if (p.Type == PacketType.Appearance) AppearanceReceived?.Invoke(p.From, p.Appearance);
            else if (p.Type == PacketType.Objectives) ObjectivesReceived?.Invoke(p.From, p.Objectives);
            else if (p.Type == PacketType.Action && FirstTime(p.From, p.Action.Seq)) ActionReceived?.Invoke(p.From, p.Action);
            else if (p.Type == PacketType.Notice) NoticeReceived?.Invoke(p.From, p.Notice);
            else if (p.Type == PacketType.EntityLook) EntityLookReceived?.Invoke(p.From, p.LookId, p.Appearance);
        }

        bool FirstTime(byte from, uint seq)
        {
            if (!_seenHits.Add((from, seq))) return false;
            _seenOrder.Enqueue((from, seq));
            if (_seenOrder.Count > 512) _seenHits.Remove(_seenOrder.Dequeue());
            return true;
        }

        static bool RosterDiffers(List<RosterEntry> a, List<RosterEntry> b)
        {
            if (a.Count != b.Count) return true;
            for (int i = 0; i < a.Count; i++)
                if (a[i].Id != b[i].Id || a[i].Role != b[i].Role || a[i].Name != b[i].Name || a[i].Build != b[i].Build) return true;
            return false;
        }

        void Drop(string reason, long nowMs)
        {
            State = LinkState.Connecting;
            MyId = 0;
            HostId = 0;
            Roster = new List<RosterEntry>();
            _assembler.Clear();
            Disconnected?.Invoke(reason);
        }

        void Send(byte[] data)
        {
            Interlocked.Increment(ref _packetsOut); Interlocked.Add(ref _bytesOut, data.Length);
            Interlocked.Increment(ref _txPackets);
            Interlocked.Add(ref _txBytes, data.Length);
            try { _udp.Send(data, data.Length, _server); }
            catch (SocketException) { }
            catch (ObjectDisposedException) { }
        }

        void ReceiveLoop()
        {
            var any = new IPEndPoint(IPAddress.Any, 0);
            while (_running)
            {
                try
                {
                    var from = any;
                    var data = _udp.Receive(ref from);
                    if (!from.Equals(_server) && Punch.TryReadStun(data, from, out var me, _stunTxA, _stunTxB))
                    {
                        if (_mine == null) { Punch.Log("hole punching: STUN says we are " + me); _mine = me; }   // the first answer: what we tell the host
                        if (_nat.Saw(from, me))
                        {
                            Punch.Log("hole punching: our router is strict (the two STUN servers see ports " + _nat.Ports + ")");
                            _strictSaid = Punch.StrictGuestNote;   // said on the game thread by Poll
                        }
                        continue;
                    }
                    if (from.Equals(_server))
                    {
                        int t = Environment.TickCount, gap = unchecked(t - _lastRxTick);
                        if (State == LinkState.Connected && gap > _longestQuietMs) _longestQuietMs = gap;
                        _lastRxTick = t;
                        Interlocked.Increment(ref _rxPackets);
                        Interlocked.Add(ref _rxBytes, data.Length);
                    }
                    if (from.Equals(_server) && !_heardHost)
                    {
                        _heardHost = true;
                        if (_punching) Punch.Log($"hole punching: first packet from the host ({data.Length} bytes): the path is open");
                    }
                    if (!Stalled || KeepWhileStalled(data)) _inbox.Enqueue((from, data));
                }
                catch (SocketException) { }   // the 1 s receive timeout, or a reset we couldn't switch off
                catch (ObjectDisposedException) { return; }
                // The game isn't ticking: keep our seat on the server from here (sockets only).
                if (State == LinkState.Connected && Stalled) HelloIfDue(HelloEveryMs);
            }
        }

        // Windows (and Wine) report an ICMP "port unreachable" as an error on
        // the next Receive; SIO_UDP_CONNRESET turns that off.
        internal static void IgnoreConnectionResets(UdpClient udp)
        {
            try { udp.Client.IOControl(unchecked((int)0x9800000C), new byte[] { 0, 0, 0, 0 }, null); }
            catch (Exception) { }
        }

        public void Dispose()
        {
            if (State == LinkState.Connected) Send(Protocol.Bye());
            State = LinkState.Closed;
            _running = false;
            _udp.Close();
        }
    }
}
