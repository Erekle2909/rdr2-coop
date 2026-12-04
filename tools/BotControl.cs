// FakePlayer --control-stdin: one JSON object per line on stdin and stdout. Existing console logs go to stderr.
// {"id":1,"cmd":"move","x":100,"y":20,"z":72} holds that position. Add "owner":2 to follow that area's owner.
// {"cmd":"follow","owner":2} resumes normal movement around that player. Omit owner to follow the current host.
// {"cmd":"shoot","owner":1,"ped":3,"damage":40} uses the owning peer's network NPC id. {"cmd":"crime","owner":1,"ped":2}
// shoots a civilian through the same hit path as partner crime. An owner may also issue a witnessed crime notice:
// {"cmd":"crime","player":2,"type":"murder"} (or murderLaw, assaultLaw). {"cmd":"revive","player":2} revives a nearby partner.
// {"cmd":"state","player":2} and {"cmd":"ped","owner":1,"ped":2} query the last snapshots. {"cmd":"reconnect"}
// leaves the room and rejoins under the same name. Wait for the next "joined" event before sending more commands.
// {"cmd":"posseloot","enabled":true} accepts nearby matching shares; {"cmd":"posseloot"} reads completed credits in cents.
// {"cmd":"posseloot","amount":840} simulates finding 840 cents and sends a matching offer to each eligible, capable peer.
// {"cmd":"ready"} reads a travel vote; "enabled":true/false answers Y/N. A host may add "start":"rest" or "travel" with x/y/z.
// {"cmd":"support","enabled":true} opts into timed revives and supplies. "supply" takes player and type "ammo" or "tonic".
// {"cmd":"job"} enables job notices and reads progress. A guest can add "start":"hideout" or "bounty".
// {"cmd":"mission"} reads party confirmation, cutscene notices and objectives. A partner accepts invites automatically.
// {"cmd":"arrive"} reports reaching a mission start marker to the host. Use "move" separately to set the guest's position.
using System;
using System.Collections.Concurrent;
using System.Collections.Generic;
using System.IO;
using System.Linq;
using System.Runtime.Serialization;
using System.Runtime.Serialization.Json;
using System.Text;
using System.Threading;
using RDR2Coop.Net;

[DataContract]
sealed class BotCommand
{
    [DataMember(Name = "id")] public int? Id { get; set; }
    [DataMember(Name = "cmd")] public string Cmd { get; set; }
    [DataMember(Name = "x")] public float? X { get; set; }
    [DataMember(Name = "y")] public float? Y { get; set; }
    [DataMember(Name = "z")] public float? Z { get; set; }
    [DataMember(Name = "owner")] public byte Owner { get; set; }
    [DataMember(Name = "ped")] public ushort Ped { get; set; }
    [DataMember(Name = "player")] public byte Player { get; set; }
    [DataMember(Name = "damage")] public int? Damage { get; set; }
    [DataMember(Name = "type")] public string Crime { get; set; }
    [DataMember(Name = "enabled")] public bool? Enabled { get; set; }
    [DataMember(Name = "amount")] public int? Amount { get; set; }
    [DataMember(Name = "start")] public string Start { get; set; }
}

[DataContract]
sealed class BotReply
{
    [DataMember(Name = "event")] public string Event { get; set; }
    [DataMember(Name = "id", EmitDefaultValue = false)] public int? Id { get; set; }
    [DataMember(Name = "ok")] public bool Ok { get; set; }
    [DataMember(Name = "error", EmitDefaultValue = false)] public string Error { get; set; }
    [DataMember(Name = "player", EmitDefaultValue = false)] public byte Player { get; set; }
    [DataMember(Name = "host", EmitDefaultValue = false)] public byte Host { get; set; }
    [DataMember(Name = "following", EmitDefaultValue = false)] public byte? Following { get; set; }
    [DataMember(Name = "position", EmitDefaultValue = false)] public float[] Position { get; set; }
    [DataMember(Name = "down", EmitDefaultValue = false)] public bool? Down { get; set; }
    [DataMember(Name = "health", EmitDefaultValue = false)] public byte? Health { get; set; }
    [DataMember(Name = "checkpointSerial", EmitDefaultValue = false)] public uint? CheckpointSerial { get; set; }
    [DataMember(Name = "confirmedKills", EmitDefaultValue = false)] public int? ConfirmedKills { get; set; }
    [DataMember(Name = "dead", EmitDefaultValue = false)] public bool? Dead { get; set; }
    [DataMember(Name = "action", EmitDefaultValue = false)] public string Action { get; set; }
    [DataMember(Name = "lassoer", EmitDefaultValue = false)] public byte? Lassoer { get; set; }
    [DataMember(Name = "posseActive", EmitDefaultValue = false)] public bool? PosseActive { get; set; }
    [DataMember(Name = "posseCents", EmitDefaultValue = false)] public long? PosseCents { get; set; }
    [DataMember(Name = "posseCredits", EmitDefaultValue = false)] public int? PosseCredits { get; set; }
    [DataMember(Name = "offers", EmitDefaultValue = false)] public int? Offers { get; set; }
    [DataMember(Name = "recipients", EmitDefaultValue = false)] public int[] Recipients { get; set; }
    [DataMember(Name = "asking", EmitDefaultValue = false)] public bool? Asking { get; set; }
    [DataMember(Name = "readyAction", EmitDefaultValue = false)] public string ReadyAction { get; set; }
    [DataMember(Name = "readyApplied", EmitDefaultValue = false)] public int? ReadyApplied { get; set; }
    [DataMember(Name = "supportActive", EmitDefaultValue = false)] public bool? SupportActive { get; set; }
    [DataMember(Name = "partner", EmitDefaultValue = false)] public byte? Partner { get; set; }
    [DataMember(Name = "reviveMs", EmitDefaultValue = false)] public long? ReviveMs { get; set; }
    [DataMember(Name = "tonics", EmitDefaultValue = false)] public int? Tonics { get; set; }
    [DataMember(Name = "ammoBundles", EmitDefaultValue = false)] public int? AmmoBundles { get; set; }
    [DataMember(Name = "jobStage", EmitDefaultValue = false)] public string JobStage { get; set; }
    [DataMember(Name = "jobKind", EmitDefaultValue = false)] public string JobKind { get; set; }
    [DataMember(Name = "jobId", EmitDefaultValue = false)] public ulong? JobId { get; set; }
    [DataMember(Name = "jobRemaining", EmitDefaultValue = false)] public int? JobRemaining { get; set; }
    [DataMember(Name = "jobCredits", EmitDefaultValue = false)] public int? JobCredits { get; set; }
    [DataMember(Name = "jobCents", EmitDefaultValue = false)] public long? JobCents { get; set; }
    [DataMember(Name = "jobCamp", EmitDefaultValue = false)] public float[] JobCamp { get; set; }
    [DataMember(Name = "jobDrop", EmitDefaultValue = false)] public float[] JobDrop { get; set; }
    [DataMember(Name = "jobRequested", EmitDefaultValue = false)] public string JobRequested { get; set; }
    [DataMember(Name = "jobRequester", EmitDefaultValue = false)] public byte? JobRequester { get; set; }
    [DataMember(Name = "partyId", EmitDefaultValue = false)] public uint? PartyId { get; set; }
    [DataMember(Name = "partyConfirmed", EmitDefaultValue = false)] public bool? PartyConfirmed { get; set; }
    [DataMember(Name = "scene", EmitDefaultValue = false)] public string Scene { get; set; }
    [DataMember(Name = "run", EmitDefaultValue = false)] public long? Run { get; set; }
    [DataMember(Name = "sequence", EmitDefaultValue = false)] public long? Sequence { get; set; }
    [DataMember(Name = "sceneEnded", EmitDefaultValue = false)] public bool? SceneEnded { get; set; }
    [DataMember(Name = "sceneStarts", EmitDefaultValue = false)] public int? SceneStarts { get; set; }
    [DataMember(Name = "sceneEnds", EmitDefaultValue = false)] public int? SceneEnds { get; set; }
    [DataMember(Name = "objectives", EmitDefaultValue = false)] public float[][] Objectives { get; set; }
    [DataMember(Name = "objectiveUpdates", EmitDefaultValue = false)] public int? ObjectiveUpdates { get; set; }
    [DataMember(Name = "objectiveText", EmitDefaultValue = false)] public string ObjectiveText { get; set; }
    [DataMember(Name = "missionMarkers", EmitDefaultValue = false)] public float[][] MissionMarkers { get; set; }
}

sealed class BotInput
{
    readonly BlockingCollection<string> _lines = new BlockingCollection<string>(64);
    readonly TextWriter _out = Console.Out;
    readonly DataContractJsonSerializer _reader = new DataContractJsonSerializer(typeof(BotCommand));
    readonly DataContractJsonSerializer _writer = new DataContractJsonSerializer(typeof(BotReply));

    public BotInput()
    {
        Console.SetOut(Console.Error);
        new Thread(() =>
        {
            string line;
            while ((line = Console.ReadLine()) != null) _lines.Add(line);
        }) { IsBackground = true }.Start();
    }

    public bool TryRead(out BotCommand command)
    {
        command = null;
        if (!_lines.TryTake(out var line)) return false;
        try
        {
            if (line.Length <= 16384)
                using (var data = new MemoryStream(Encoding.UTF8.GetBytes(line))) command = (BotCommand)_reader.ReadObject(data);
        }
        catch (SerializationException) { }
        if (command?.Cmd == null)
        {
            Reply(new BotReply { Event = "reply", Error = "expected a JSON command object with cmd" });
            return false;
        }
        return true;
    }

    public void Joined(byte me, byte host) => Reply(new BotReply { Event = "joined", Ok = true, Player = me, Host = host });
    public void Reply(BotReply reply)
    {
        using (var data = new MemoryStream())
        {
            _writer.WriteObject(data, reply);
            _out.WriteLine(Encoding.UTF8.GetString(data.ToArray()));
            _out.Flush();
        }
    }
}

sealed class BotControl
{
    readonly BotInput _input;
    readonly BotJobs _jobs;
    BotMission _mission = new BotMission();
    byte _missionHost;
    public BotMission Mission(ServerLink link)
    {
        if (_missionHost != link.HostId)
        {
            _missionHost = link.HostId;
            _mission = new BotMission();
        }
        return _mission;
    }
    public void MissionNotice(ServerLink link, byte from, NoticeMsg notice)
    {
        if (from == link.HostId && !link.IAmHost)
            Mission(link).Notice(from, notice, _clock.ElapsedMilliseconds);
    }
    readonly Dictionary<byte, PlayerState> _players = new Dictionary<byte, PlayerState>();
    readonly Dictionary<byte, List<EntityState>> _worlds = new Dictionary<byte, List<EntityState>>();
    readonly Dictionary<(byte owner, ushort id), ImpactShots> _pending = new Dictionary<(byte, ushort), ImpactShots>();
    readonly Dictionary<(byte owner, ushort id), int> _kills = new Dictionary<(byte, ushort), int>();
    readonly System.Diagnostics.Stopwatch _clock = System.Diagnostics.Stopwatch.StartNew();
    readonly Dictionary<byte, long> _lastState = new Dictionary<byte, long>();
    PosseLootLedger _loot;
    BotSupport _support;
    public bool ModernSupport => _support != null;
    public void SupportNotice(byte from, string text) => _support?.Receive(from, text, _clock.ElapsedMilliseconds);
    PlayerState? FreshState(byte peer) => _lastState.TryGetValue(peer, out long at) && _clock.ElapsedMilliseconds - at <= 1500 ? StateOf(peer) : null;
    readonly PosseTravelBook _travel = new PosseTravelBook();
    int _travelApplied;
    long _lootCents;
    int _lootCredits;
    Vec3? _position;
    byte _follow;
    bool? _down;
    bool _holdingLasso;
    byte _shots;
    public BotControl(BotInput input, BotJobs jobs) { _input = input; _jobs = jobs; jobs.NewConnection(); }
    public byte Anchor(ServerLink link)
    {
        if (_follow != 0 && link.Roster.Any(p => p.Id == _follow)) return _follow;
        if (link.HostId != link.MyId) return link.HostId;
        return link.Roster.Where(p => p.Id != link.MyId).OrderBy(p => p.Id).Select(p => p.Id).FirstOrDefault();
    }
    public PlayerState? StateOf(byte peer) => _players.TryGetValue(peer, out var s) ? s : (PlayerState?)null;
    public void RecordState(byte peer, PlayerState state) { _players[peer] = state; _lastState[peer] = _clock.ElapsedMilliseconds; }
    public void RecordWorld(byte peer, WorldSnapshot w)
    {
        if (_pending.Count != 0 && _worlds.TryGetValue(peer, out var previous))
            foreach (var old in previous)
            {
                var key = (peer, old.Id);
                if (!_pending.ContainsKey(key)) continue;
                var current = w.Entities.FirstOrDefault(e => e.Id == old.Id);
                if (current.Id != 0 && current.Model == old.Model && !(old.Dead && !current.Dead)) continue;
                _pending.Remove(key);
                _kills.Remove(key);
            }
        _worlds[peer] = w.Entities;
    }
    public void ResetViews()
    {
        _worlds.Clear(); _players.Clear(); _pending.Clear(); _kills.Clear(); _lastState.Clear();
        _loot = null; _support = null; _follow = 0; _travel.Clear();
        _missionHost = 0;
    }
    bool TravelContext(ServerLink link)
    {
        bool busy = _players.TryGetValue(link.MyId, out var self) && !PosseLootRules.Active(self);
        _travel.Context(link.MyId, link.HostId, link.Roster.Select(p => p.Id), busy, _clock.ElapsedMilliseconds);
        return busy;
    }
    public void TravelNotice(ServerLink link, byte from, string text) =>
        _travel.Receive(from, text, TravelContext(link), _clock.ElapsedMilliseconds);
    public void LootNotice(ServerLink link, byte from, string text)
    {
        if (_loot == null) return;
        long now = _clock.ElapsedMilliseconds;
        foreach (var p in _loot.Receive(from, text, NearbyForLoot(link.MyId, from, now), cents => { _lootCents += cents; _lootCredits++; return true; }, now))
            link.SendNotice(p.To, NoticeKind.PosseLoot, p.Text);
    }
    bool NearbyForLoot(byte me, byte other, long now) => other != me && _players.TryGetValue(other, out var peer)
        && _players.TryGetValue(me, out var self) && _lastState.TryGetValue(other, out long seen)
        && now - seen < 2000 && PosseLootRules.Near(self, peer);
    public void Receipt(byte owner, string text)
    {
        if (!KillReceipt.Read(text, out uint seq, out ushort id)) return;
        var key = (owner, id);
        if (!_pending.TryGetValue(key, out var shots) || !shots.Confirm(seq, _clock.ElapsedMilliseconds, out _)) return;
        _kills.TryGetValue(key, out int count);
        _kills[key] = count + 1;
    }
    public void PruneViews(ServerLink link)
    {
        foreach (byte peer in _players.Keys.Concat(_worlds.Keys).Distinct().Where(id => !link.Roster.Any(p => p.Id == id)).ToList())
        {
            _players.Remove(peer); _worlds.Remove(peer); _lastState.Remove(peer); _loot?.Drop(peer);
            if (peer == _follow) _follow = 0;
            foreach (var key in _pending.Keys.Where(key => key.owner == peer).ToList())
            { _pending.Remove(key); _kills.Remove(key); }
        }
    }
    public void Revived() { _down = false; }

    public void ApplyState(byte me, ref PlayerState state)
    {
        if (_holdingLasso) state.Weapon = ToolUtil.Joaat("weapon_lasso");
        if (_position.HasValue) { state.Position = _position.Value; state.Velocity = new Vec3(); }
        if (_down == true) { state.Flags |= StateFlags.Downed; state.Health = 25; }
        if (_down == false) { state.Flags &= ~StateFlags.Downed; if (state.Health == 0) state.Health = 128; }
        if (state.Health == 0 && !state.Dead) state.Health = 255;
        state.Shots = unchecked((byte)(state.Shots + _shots));
        RecordState(me, state);
    }

    static bool Coord(float? n) => n.HasValue && Math.Abs(n.Value) <= 20000;
    static bool Down(PlayerState p) => (p.Flags & (StateFlags.Downed | StateFlags.Dead)) != 0;

    public bool Tick(ServerLink link, Dictionary<ushort, int> damage)
    {
        if (link.State == LinkState.Connected)
        {
            _jobs.Tick(link, StateOf(link.MyId));
            _support?.Tick(_clock.ElapsedMilliseconds);
            TravelContext(link);
            string travel = _travel.Outgoing(_clock.ElapsedMilliseconds, out byte to);
            if (travel != null) link.SendNotice(to, NoticeKind.ReadyCheck, travel);
            var plan = _travel.TakeTransition();
            if (plan != null) { _travelApplied++; if (plan.Destination.HasValue) _position = plan.Destination; }
        }
        if (_loot != null && link.State == LinkState.Connected)
            foreach (var p in _loot.Update(link.Roster.Select(e => e.Id), _clock.ElapsedMilliseconds))
                link.SendNotice(p.To, NoticeKind.PosseLoot, p.Text);
        if (!_input.TryRead(out var cmd)) return false;
        var reply = new BotReply { Event = "reply", Id = cmd.Id };
        if (cmd.Cmd != "reconnect" && link.State != LinkState.Connected) reply.Error = "peer is disconnected";
        else reply.Error = Act(cmd, reply, link, damage);
        reply.Ok = reply.Error == null;
        _input.Reply(reply);
        return reply.Ok && cmd.Cmd == "reconnect";
    }

    string Act(BotCommand cmd, BotReply r, ServerLink link, Dictionary<ushort, int> damage)
    {
        var me = link.MyId;
        if (cmd.Cmd == "reconnect") return null;
        if (cmd.Cmd == "mission" || cmd.Cmd == "arrive") return Mission(link).Command(cmd.Cmd, r, link, _clock.ElapsedMilliseconds);
        if (cmd.Cmd == "job") return _jobs.Command(cmd, r, link, StateOf(me));
        if (cmd.Cmd == "support")
        {
            if (cmd.Enabled == true && _support == null) _support = new BotSupport(link, FreshState, Revived);
            else if (cmd.Enabled == false) _support = null;
            r.SupportActive = ModernSupport; r.Partner = _support?.Partner; r.ReviveMs = _support?.LastReviveMs;
            r.Tonics = _support?.Tonics; r.AmmoBundles = _support?.Ammo;
            return null;
        }
        if (cmd.Cmd == "supply")
        {
            var item = cmd.Crime == "ammo" ? SupportItem.Ammo : cmd.Crime == "tonic" ? SupportItem.Tonic : SupportItem.None;
            return _support != null && _support.Offer(cmd.Player, item, _clock.ElapsedMilliseconds) ? null : "supply needs a nearby eligible peer, stock and ammo or tonic";
        }
        if (cmd.Cmd == "ready")
        {
            if (cmd.Start != null)
            {
                if (cmd.Start != "rest" && cmd.Start != "travel") return "start must be rest or travel";
                if (cmd.Start == "travel" && (!Coord(cmd.X) || !Coord(cmd.Y) || !Coord(cmd.Z))) return "supply valid destination x, y, z";
                Vec3? destination = cmd.Start == "travel" ? new Vec3(cmd.X.Value, cmd.Y.Value, cmd.Z.Value) : (Vec3?)null;
                if (!_travel.Begin((ulong)DateTime.UtcNow.Ticks, new TravelPlan(destination), TravelContext(link), _clock.ElapsedMilliseconds))
                    return "only an available host with partners and no active round can start a check";
            }
            else if (cmd.Enabled.HasValue && !_travel.Answer(cmd.Enabled.Value)) return "no unanswered ready check";
            r.Asking = _travel.Asking; r.ReadyAction = _travel.Question; r.ReadyApplied = _travelApplied;
            return null;
        }
        if (cmd.Cmd == "posseloot")
        {
            if (cmd.Enabled == true && _loot == null)
                _loot = new PosseLootLedger(me, () => BitConverter.ToUInt64(Guid.NewGuid().ToByteArray(), 0));
            else if (cmd.Enabled == false) _loot = null;
            r.PosseActive = _loot != null; r.PosseCents = _lootCents; r.PosseCredits = _lootCredits;
            if (cmd.Amount.HasValue)
            {
                r.Offers = 0;
                if (_loot == null) return "enable posseloot before simulating a pickup";
                int cents = cmd.Amount.Value;
                if (cents < 1 || cents > PosseLootRules.MaxCents) return $"amount must be 1..{PosseLootRules.MaxCents} cents";
                long now = _clock.ElapsedMilliseconds;
                var nearby = link.Roster.Select(p => p.Id).Where(id => NearbyForLoot(me, id, now));
                var offers = _loot.Share(PosseLootRules.ShareCents(cents, 100), nearby, now);
                r.Offers = offers.Count; r.Recipients = offers.Select(p => (int)p.To).ToArray();
                if (offers.Count == 0) return "no nearby eligible peer with a current posseloot ticket";
                foreach (var p in offers) link.SendNotice(p.To, NoticeKind.PosseLoot, p.Text);
            }
            return null;
        }
        if (cmd.Cmd == "move" || cmd.Cmd == "follow")
        {
            if (cmd.Owner != 0 && (cmd.Owner == me || !link.Roster.Any(p => p.Id == cmd.Owner)))
                return "owner must identify another player in the current roster";
            if (cmd.Cmd == "move")
            {
                if (!Coord(cmd.X) || !Coord(cmd.Y) || !Coord(cmd.Z)) return "move requires finite x, y, z within map bounds";
                _position = new Vec3(cmd.X.Value, cmd.Y.Value, cmd.Z.Value);
            }
            else _position = null;
            if (cmd.Cmd == "follow" || cmd.Owner != 0) _follow = cmd.Owner;
            return null;
        }
        if (cmd.Cmd == "down") { _down = true; return null; }
        byte player = cmd.Player == 0 ? me : cmd.Player;
        if (cmd.Cmd == "state" || cmd.Cmd == "revive" || (cmd.Cmd == "crime" && cmd.Player != 0))
        {
            if (!link.Roster.Any(peer => peer.Id == player) || !_players.TryGetValue(player, out var p)) return "no current state for that player";
            if (cmd.Cmd == "state")
            {
                r.Player = player; r.Position = new[] { p.Position.X, p.Position.Y, p.Position.Z }; r.Following = p.Following;
                r.CheckpointSerial = p.CheckpointSerial;
                r.Down = (p.Flags & StateFlags.Downed) != 0; r.Dead = p.Dead; r.Health = p.Health;
                return null;
            }
            if (cmd.Cmd == "revive")
            {
                if (player == me) { Revived(); return null; }
                if (_support != null) return _support.Begin(player, _clock.ElapsedMilliseconds) ? null : "timed revive needs a nearby downed support peer";
                if (!_players.TryGetValue(me, out var self) || Down(self) || !Down(p) || p.Dead || Vec3.Distance(self.Position, p.Position) >= 2.5f)
                    return "revive requires a living helper within 2.5 m of a downed partner";
                link.SendParty(new PartyMsg { Kind = PartyKind.Revive, Members = new List<byte> { player } });
                return null;
            }
            if (player == me || !_worlds.ContainsKey(me)) return "a witnessed crime notice requires a world owner and a remote player";
            uint crime = cmd.Crime == "murder" ? LawRules.Murder : cmd.Crime == "murderLaw" ? LawRules.MurderLaw : cmd.Crime == "assaultLaw" ? LawRules.AssaultLaw : 0;
            if (crime == 0) return "crime type must be murder, murderLaw or assaultLaw";
            link.SendNotice(player, NoticeKind.Law, LawNotice.Format(crime, p.Position));
            return null;
        }
        ActionKind restraint = cmd.Cmd == "lasso" ? ActionKind.Lasso : cmd.Cmd == "unlasso" ? ActionKind.Unlasso
            : cmd.Cmd == "hogtie" ? ActionKind.Hogtie : cmd.Cmd == "cutfree" ? ActionKind.CutFree : 0;
        if (cmd.Cmd != "shoot" && cmd.Cmd != "crime" && cmd.Cmd != "ped" && restraint == 0) return "unknown cmd";
        if (!link.Roster.Any(p => p.Id == cmd.Owner) || cmd.Ped == 0 || !_worlds.TryGetValue(cmd.Owner, out var entities))
            return "supply the owning player's id and a network ped id from that world";
        var target = entities.FirstOrDefault(e => e.Id == cmd.Ped);
        if (target.Id == 0) return "ped is absent from that owner's latest snapshot";
        if (cmd.Cmd == "ped")
        {
            _kills.TryGetValue((cmd.Owner, cmd.Ped), out int kills);
            r.ConfirmedKills = kills;
            r.Health = target.HealthPct; r.Dead = target.Dead; r.Action = target.Action.ToString(); r.Lassoer = target.Lassoer;
            r.Position = new[] { target.Position.X, target.Position.Y, target.Position.Z };
            return null;
        }
        if (restraint != 0)
        {
            if (cmd.Owner == me || target.Dead || (target.Flags & (EntityFlags.Protected | EntityFlags.PlayerHorse)) != 0
                || !_players.TryGetValue(me, out var helper) || Down(helper)
                || !Restraints.WithinReach(restraint, Vec3.Distance(helper.Position, target.Position), target.Action == EntityAction.Lassoed && target.Lassoer == me))
                return "restraint requires a nearby living remote NPC and an able helper";
            link.SendAction(cmd.Owner, restraint, cmd.Ped);
            _holdingLasso = restraint == ActionKind.Lasso || restraint == ActionKind.Hogtie;
            return null;
        }
        if (target.Dead || target.ProtectedFromHits || (_players.TryGetValue(me, out var shooter) && Down(shooter)))
            return "shooter must be up and target a living, unprotected ped";
        bool criminal = cmd.Cmd == "crime";
        if (criminal && (target.Flags & (EntityFlags.Animal | EntityFlags.Hostile)) != 0) return "crime needs a civilian ped";
        int value = cmd.Damage ?? 40;
        if (value < 1 || value > short.MaxValue || !Hit.Sane((short)value))
            return $"damage must be 1..{Hit.MaxDamage} or {Hit.Kill} for a lethal hit";
        if (cmd.Owner == me)
        {
            damage.TryGetValue(cmd.Ped, out int previous);
            damage[cmd.Ped] = previous + (criminal ? 1000 : value);
        }
        else
        {
            var key = (cmd.Owner, cmd.Ped);
            if (!_pending.TryGetValue(key, out var shots)) _pending[key] = shots = new ImpactShots();
            shots.Sent(link.SendTrackedHit(cmd.Owner, cmd.Ped, (short)value, criminal ? Hit.HeadBone : 0, ToolUtil.Joaat("weapon_revolver_cattleman")), _clock.ElapsedMilliseconds);
        }
        _shots++;
        return null;
    }
}
