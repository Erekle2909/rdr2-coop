// FakePlayer --control-stdin: one JSON object per line on stdin and stdout. Existing console logs go to stderr.
// {"id":1,"cmd":"move","x":100,"y":20,"z":72} holds that position. {"cmd":"down"} downs this bot.
// {"cmd":"shoot","owner":1,"ped":3,"damage":40} uses the owning peer's network NPC id. {"cmd":"crime","owner":1,"ped":2}
// shoots a civilian through the same hit path as partner crime. An owner may also issue a witnessed crime notice:
// {"cmd":"crime","player":2,"type":"murder"} (or murderLaw, assaultLaw). {"cmd":"revive","player":2} revives a nearby partner.
// {"cmd":"state","player":2} and {"cmd":"ped","owner":1,"ped":2} query the last snapshots. {"cmd":"reconnect"}
// leaves the room and rejoins under the same name. Wait for the next "joined" event before sending more commands.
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
    [DataMember(Name = "position", EmitDefaultValue = false)] public float[] Position { get; set; }
    [DataMember(Name = "down", EmitDefaultValue = false)] public bool? Down { get; set; }
    [DataMember(Name = "health", EmitDefaultValue = false)] public byte? Health { get; set; }
    [DataMember(Name = "dead", EmitDefaultValue = false)] public bool? Dead { get; set; }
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
    readonly Dictionary<byte, PlayerState> _players = new Dictionary<byte, PlayerState>();
    readonly Dictionary<byte, List<EntityState>> _worlds = new Dictionary<byte, List<EntityState>>();
    Vec3? _position;
    bool? _down;
    byte _shots;
    public BotControl(BotInput input) { _input = input; }
    public void RecordState(byte peer, PlayerState state) => _players[peer] = state;
    public void RecordWorld(byte peer, WorldSnapshot w) => _worlds[peer] = w.Entities;
    public void ResetViews() { _worlds.Clear(); _players.Clear(); }
    public void PruneViews(ServerLink link)
    {
        foreach (byte peer in _players.Keys.Concat(_worlds.Keys).Distinct().Where(id => !link.Roster.Any(p => p.Id == id)).ToList())
        { _players.Remove(peer); _worlds.Remove(peer); }
    }
    public void Revived() { _down = false; }

    public void ApplyState(byte me, ref PlayerState state)
    {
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
        if (cmd.Cmd == "move")
        {
            if (!Coord(cmd.X) || !Coord(cmd.Y) || !Coord(cmd.Z)) return "move requires finite x, y, z within map bounds";
            _position = new Vec3(cmd.X.Value, cmd.Y.Value, cmd.Z.Value);
            return null;
        }
        if (cmd.Cmd == "down") { _down = true; return null; }
        byte player = cmd.Player == 0 ? me : cmd.Player;
        if (cmd.Cmd == "state" || cmd.Cmd == "revive" || (cmd.Cmd == "crime" && cmd.Player != 0))
        {
            if (!link.Roster.Any(peer => peer.Id == player) || !_players.TryGetValue(player, out var p)) return "no current state for that player";
            if (cmd.Cmd == "state")
            {
                r.Player = player; r.Position = new[] { p.Position.X, p.Position.Y, p.Position.Z };
                r.Down = (p.Flags & StateFlags.Downed) != 0; r.Dead = p.Dead; r.Health = p.Health;
                return null;
            }
            if (cmd.Cmd == "revive")
            {
                if (player == me) { Revived(); return null; }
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
        if (cmd.Cmd != "shoot" && cmd.Cmd != "crime" && cmd.Cmd != "ped") return "unknown cmd";
        if (!link.Roster.Any(p => p.Id == cmd.Owner) || cmd.Ped == 0 || !_worlds.TryGetValue(cmd.Owner, out var entities))
            return "supply the owning player's id and a network ped id from that world";
        var target = entities.FirstOrDefault(e => e.Id == cmd.Ped);
        if (target.Id == 0) return "ped is absent from that owner's latest snapshot";
        if (cmd.Cmd == "ped") { r.Health = target.HealthPct; r.Dead = target.Dead; return null; }
        if (target.Dead || (target.Flags & EntityFlags.PlayerHorse) != 0 || (_players.TryGetValue(me, out var shooter) && Down(shooter)))
            return "shooter must be up and target a living non-player-horse ped";
        bool criminal = cmd.Cmd == "crime";
        if (criminal && (target.Flags & (EntityFlags.Animal | EntityFlags.Hostile)) != 0) return "crime needs a civilian ped";
        int value = cmd.Damage ?? 40;
        if (value < 1 || value > short.MaxValue) return "damage must be a positive 16-bit value";
        if (cmd.Owner == me)
        {
            damage.TryGetValue(cmd.Ped, out int previous);
            damage[cmd.Ped] = previous + (criminal ? 1000 : value);
        }
        else link.SendHit(cmd.Owner, cmd.Ped, (short)value, criminal ? Hit.HeadBone : 0, ToolUtil.Joaat("weapon_revolver_cattleman"));
        _shots++;
        return null;
    }
}
