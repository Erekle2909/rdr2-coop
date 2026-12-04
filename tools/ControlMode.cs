// FakePlayer --live: a bot a test script drives live. Commands come as JSON lines on stdin, everything the
// bot hears and does goes out as JSON lines on stdout (one object per line, "ev" names the event).
//   dotnet FakePlayer.dll <server> <port> <password> partner --live [--name Bot1] [--model cs_charlessmith]
// Commands ({"cmd": ...}):
//   follow [dist=4]                stand dist metres from the real player and keep up (the default)
//   move x y [z] [speed=4]         walk/run there (m/s), then stand
//   stop                           stand where it is
//   weapon name                    hold a weapon (weapon_revolver_cattleman...), "" for none
//   aim [x y z | player]           aim at a point or the real player; aim off with {"cmd":"aim","off":true}
//   shoot target=<npc id>|nearest|hostile [damage=40] [head=false]   hit an NPC of the area owner's world
//   pickup owner=<host id> target=<npc id>  shoulder the host's dead rabbit within 2 metres
//   stow owner=<same> target=<same> [horse=<world id> horseModel=<model hash>]  stow on the stand-in or a received horse
//   shootplayer [damage=35]        friendly fire on the real player (both games need [Gameplay] FriendlyFire)
//   crime                          headshot the nearest calm townsperson (law reacts in the area owner's game)
//   down | up                      lie downed waiting for a revive / get up
//   revive [player=<id>]           revive a downed player (the real one by default)
//   health pct                     the health share it reports (party list)
//   notice kind text [to=255]      send any notice (kind by name: Chat, Ping, Emote...)
//   world [max=20]                 print the NPCs of the area it shares
//   status                         print where it is and what it's doing
//   disconnect | reconnect         drop the link / join again under the same name
//   quit
// Events: ready, joined, roster, disconnected, notice (Cutscene, Conversation, Objective, Companion, MissionStep,
// Law, Party...: repeats of the same text are left out), party, hit (someone hurt us), action, world, status, error.
using System;
using System.Collections.Concurrent;
using System.Collections.Generic;
using System.Diagnostics;
using System.Globalization;
using System.Linq;
using System.Text;
using System.Threading;
using RDR2Coop.Net;

static class ControlMode
{
    static readonly ConcurrentQueue<Dictionary<string, string>> Commands = new ConcurrentQueue<Dictionary<string, string>>();
    static readonly object OutLock = new object();

    // ---- output --------------------------------------------------------------------------------------------

    public static void Emit(string ev, params object[] kv)
    {
        var sb = new StringBuilder("{\"ev\":").Append(Q(ev)).Append(",\"t\":").Append(_clock.ElapsedMilliseconds);
        for (int i = 0; i + 1 < kv.Length; i += 2)
        {
            sb.Append(',').Append(Q((string)kv[i])).Append(':');
            object v = kv[i + 1];
            if (v == null) sb.Append("null");
            else if (v is bool b) sb.Append(b ? "true" : "false");
            else if (v is string s) sb.Append(Q(s));
            else if (v is Vec3 p) sb.Append('[').Append(F(p.X)).Append(',').Append(F(p.Y)).Append(',').Append(F(p.Z)).Append(']');
            else if (v is float f) sb.Append(F(f));
            else if (v is double d) sb.Append(F((float)d));
            else if (v is RawJson r) sb.Append(r.Text);
            else sb.Append(Convert.ToString(v, CultureInfo.InvariantCulture));
        }
        sb.Append('}');
        lock (OutLock) { Console.Out.WriteLine(sb.ToString()); Console.Out.Flush(); }
    }

    public sealed class RawJson { public string Text; public RawJson(string t) { Text = t; } }

    static string F(float v) => float.IsNaN(v) || float.IsInfinity(v) ? "null" : v.ToString("0.##", CultureInfo.InvariantCulture);

    public static string Q(string v)
    {
        if (v == null) return "null";
        var sb = new StringBuilder("\"");
        foreach (char c in v)
        {
            if (c == '"') sb.Append("\\\"");
            else if (c == '\\') sb.Append("\\\\");
            else if (c == '\n') sb.Append("\\n");
            else if (c == '\r') sb.Append("\\r");
            else if (c < 0x20) sb.Append("\\u").Append(((int)c).ToString("x4"));
            else sb.Append(c);
        }
        return sb.Append('"').ToString();
    }

    // ---- input: flat JSON objects (strings, numbers, true/false/null) ---------------------------------------

    public static Dictionary<string, string> ParseFlat(string line)
    {
        var d = new Dictionary<string, string>(StringComparer.OrdinalIgnoreCase);
        int i = 0;
        void Ws() { while (i < line.Length && char.IsWhiteSpace(line[i])) i++; }
        string Str()
        {
            var sb = new StringBuilder();
            i++;   // opening quote
            while (i < line.Length && line[i] != '"')
            {
                if (line[i] == '\\' && i + 1 < line.Length)
                {
                    char e = line[++i];
                    if (e == 'n') sb.Append('\n');
                    else if (e == 't') sb.Append('\t');
                    else if (e == 'u' && i + 4 < line.Length) { sb.Append((char)Convert.ToInt32(line.Substring(i + 1, 4), 16)); i += 4; }
                    else sb.Append(e);
                }
                else sb.Append(line[i]);
                i++;
            }
            if (i >= line.Length) throw new FormatException("unterminated string");
            i++;
            return sb.ToString();
        }
        Ws();
        if (i >= line.Length || line[i] != '{') throw new FormatException("expected an object");
        i++;
        while (true)
        {
            Ws();
            if (i < line.Length && line[i] == '}') break;
            if (i >= line.Length || line[i] != '"') throw new FormatException("expected a key");
            string k = Str();
            Ws();
            if (i >= line.Length || line[i] != ':') throw new FormatException("expected ':'");
            i++;
            Ws();
            string v;
            if (i < line.Length && line[i] == '"') v = Str();
            else
            {
                int s = i;
                while (i < line.Length && line[i] != ',' && line[i] != '}' && !char.IsWhiteSpace(line[i])) i++;
                v = line.Substring(s, i - s);
                if (v == "null") v = null;
                if (v != null && v.Length == 0) throw new FormatException("expected a value");
            }
            d[k] = v;
            Ws();
            if (i < line.Length && line[i] == ',') { i++; continue; }
            if (i < line.Length && line[i] == '}') break;
            throw new FormatException("expected ',' or '}'");
        }
        return d;
    }

    static string S(Dictionary<string, string> c, string k, string fallback = null) => c.TryGetValue(k, out var v) && v != null ? v : fallback;
    static float N(Dictionary<string, string> c, string k, float fallback) =>
        c.TryGetValue(k, out var v) && float.TryParse(v, NumberStyles.Float, CultureInfo.InvariantCulture, out float f) ? f : fallback;
    static bool B(Dictionary<string, string> c, string k) => c.TryGetValue(k, out var v) && (v == "true" || v == "1");

    sealed class RabbitCarry
    {
        byte _source, _owner;
        ushort _rabbit;
        long _worldAt;
        List<EntityState> _world;
        uint _stowSeq;

        bool _confirmed;

        public void World(byte source, List<EntityState> entities, long now, byte me)
        {
            _source = source;
            _world = entities;
            _worldAt = now;
            if (_rabbit == 0 || source != _owner) return;
            var body = _world.FirstOrDefault(e => e.Id == _rabbit);
            if (body.MissionCarryKnown && body.MissionCarrier == me)
            {
                if (!_confirmed) Emit("custody", "owner", (int)source, "entity", (int)_rabbit, "carrier", (int)me);
                _confirmed = true;
            }
            else if (_confirmed || !body.MissionCarryKnown || body.MissionCarrier != 0)
            {
                Emit("custody", "owner", (int)source, "entity", (int)_rabbit, "carrier", (int)body.MissionCarrier);
                Drop();
            }
        }

        public void Reset() { _source = 0; _world = null; Drop(); }
        public void Drop() { _owner = 0; _rabbit = 0; _confirmed = false; }

        public bool Pickup(byte owner, ushort id, Vec3 pos, long now, out float distance)
        {
            distance = 0;
            if (_rabbit != 0 || id == 0 || owner == 0 || owner != _source || _world == null
                || now < _worldAt || now - _worldAt > 2000) return false;
            var body = _world.FirstOrDefault(e => e.Id == id);
            distance = Vec3.Distance(pos, body.Position);
            if (body.Id != id || !body.MissionCarryKnown || body.MissionCarrier != 0 || !(distance <= 2f)) return false;
            _rabbit = id;
            _owner = owner;
            return true;
        }

        public void State(ref PlayerState state, byte host)
        {
            if (_owner != host) Drop();
            if (_rabbit == 0) return;
            state.Carrying = HuntingRabbitStow.RabbitModel;
            state.CarryKind = Carry.Shoulder;
            state.CarryOwner = _owner;
            state.CarriedEntityId = _rabbit;
        }

        public string Stow(byte owner, ushort id, ushort horse, uint model, Vec3 pos, long now)
        {
            if (!_confirmed || _owner != owner || id != _rabbit || now < _worldAt || now - _worldAt > 2000) return null;
            if (horse != 0)
            {
                if (_source != owner || _world == null || now < _worldAt || now - _worldAt > 2000 || id == horse || model == 0) return null;
                var mount = _world.FirstOrDefault(e => e.Id == horse);
                if (mount.Id != horse || mount.Dead || mount.Model != model || !(Vec3.Distance(pos, mount.Position) <= 2f)) return null;
            }
            if (++_stowSeq == 0) _stowSeq++;
            string notice = HorseStowMsg.Write(_stowSeq, HuntingRabbitStow.RabbitModel, HorseStowKind.Dead, _rabbit, horse);
            Drop();
            return notice;
        }
    }

    // ---- the bot -------------------------------------------------------------------------------------------

    static Stopwatch _clock = Stopwatch.StartNew();

    public static int Run(string server, int port, string password, bool owner, string name, uint model)
    {
        new Thread(() =>
        {
            string line;
            while ((line = Console.In.ReadLine()) != null)
            {
                line = line.Trim();
                if (line.Length == 0) continue;
                try { Commands.Enqueue(ParseFlat(line)); }
                catch (Exception e) { Emit("error", "error", "bad command: " + e.Message, "line", line); }
            }
            Commands.Enqueue(new Dictionary<string, string> { ["cmd"] = "quit" });   // stdin closed: the script is gone
        }) { IsBackground = true }.Start();

        ServerLink link = null;
        byte other = 0;
        PlayerState? otherState = null;
        long otherStateAt = 0;
        List<EntityState> world = null;
        var rabbit = new RabbitCarry();
        var heard = new Dictionary<string, string>();
        uint seq = 0, worldSeq = 0;
        byte shots = 0;

        string behaviour = "follow";
        float followDist = 4f, speed = 4f;
        Vec3 pos = default, target = default;
        bool havePos = false, downed = false, aimPlayer = false;
        Vec3? aimAt = null;
        uint weapon = 0;
        byte health = 255;
        long lastStatus = 0;
        uint hostMountModel = 0;
        Vec3 hostMountPos = default;
        long hostMountAt = 0;

        Action connect = () =>
        {
            rabbit.Reset();
            hostMountModel = 0;
            link = new ServerLink(name, owner, password, server, port) { Build = "devbot" };
            var l = link;
            l.Joined += () => { rabbit.Reset(); Emit("joined", "id", (int)l.MyId, "host", (int)l.HostId); };
            l.RosterChanged += () => Emit("roster", "players", new RawJson("[" + string.Join(",", l.Roster.Select(e =>
                $"{{\"id\":{e.Id},\"name\":{Q(e.Name)},\"host\":{(e.Role == PlayerRole.Host ? "true" : "false")}}}")) + "]"));
            l.Disconnected += r => Emit("disconnected", "reason", r);
            l.NoAnswer += r => Emit("error", "error", r);
            l.StateReceived += (from, s, t) =>
            {
                if (from == l.MyId) return;
                if (from == l.HostId && s.Mounted)
                {
                    hostMountModel = s.MountModel;
                    hostMountPos = s.MountPosition;
                    hostMountAt = t;
                }
                if (other == 0 || other == from) { other = from; otherState = s; otherStateAt = t; }
            };
            l.WorldReceived += (from, w, t) =>
            {
                if (from == l.HostId) rabbit.World(from, w.Entities, t, l.MyId);
                if (from == other || (otherState.HasValue && otherState.Value.Following == from))
                { world = w.Entities; worldSeq = w.Seq; }
            };
            l.HitReceived += (from, h) => Emit("hit", "from", (int)from, "entity", (int)h.EntityId, "damage", (int)h.Damage, "bone", h.Bone, "weapon", "0x" + h.Weapon.ToString("X8"));
            l.ActionReceived += (from, a) => Emit("action", "from", (int)from, "kind", a.Kind.ToString(), "entity", (int)a.EntityId);
            l.PartyReceived += (from, m) =>
            {
                Emit("party", "from", (int)from, "kind", m.Kind.ToString(), "partyId", (long)m.PartyId,
                     "members", new RawJson("[" + string.Join(",", (m.Members ?? new List<byte>()).Select(x => x.ToString())) + "]"));
                if (m.Kind == PartyKind.Invite && !owner) l.SendParty(new PartyMsg { Kind = PartyKind.Accept, PartyId = m.PartyId });   // like pressing Y
                if (m.Kind == PartyKind.Revive && m.Members != null && m.Members.Contains(l.MyId)) downed = false;
            };
            l.NoticeReceived += (from, n) =>
            {
                string kind = n.Kind.ToString();
                if (n.Kind == NoticeKind.Door || n.Kind == NoticeKind.Clock || n.Kind == NoticeKind.Names || n.Kind == NoticeKind.WorldShare) return;   // chatty, not about the story
                string key = from + "/" + kind;
                bool killScore = n.Kind == NoticeKind.Score && n.Text != null && n.Text.StartsWith("kill ", StringComparison.Ordinal);
                if (!killScore && heard.TryGetValue(key, out var was) && was == n.Text) return;   // repeated status notices
                heard[key] = n.Text;
                Emit("notice", "from", (int)from, "kind", kind, "text", n.Text ?? "");
            };
        };

        connect();
        Emit("ready", "name", name, "server", server + ":" + port, "role", owner ? "owner" : "partner");
        long lastTick = 0;
        while (true)
        {
            long now = _clock.ElapsedMilliseconds;
            float dt = lastTick == 0 ? 0.033f : Math.Min(0.25f, (now - lastTick) / 1000f);
            lastTick = now;
            link?.Poll(now);

            while (Commands.TryDequeue(out var c))
            {
                string cmd = (S(c, "cmd", "") ?? "").ToLowerInvariant();
                try
                {
                    switch (cmd)
                    {
                        case "quit": link?.Dispose(); Emit("bye"); return 0;
                        case "follow": behaviour = "follow"; followDist = N(c, "dist", 4f); break;
                        case "stop": behaviour = "stand"; break;
                        case "move":
                            target = new Vec3(N(c, "x", pos.X), N(c, "y", pos.Y), N(c, "z", otherState?.Position.Z ?? pos.Z));
                            speed = Math.Max(0.5f, Math.Min(N(c, "speed", 4f), 12f));
                            behaviour = "move";
                            break;
                        case "weapon":
                            string wn = S(c, "name", "");
                            weapon = string.IsNullOrEmpty(wn) ? 0 : wn.StartsWith("0x") ? uint.Parse(wn.Substring(2), NumberStyles.HexNumber) : ToolUtil.Joaat(wn);
                            break;
                        case "aim":
                            if (B(c, "off")) { aimAt = null; aimPlayer = false; }
                            else if (S(c, "x") != null) { aimAt = new Vec3(N(c, "x", 0), N(c, "y", 0), N(c, "z", 0)); aimPlayer = false; }
                            else aimPlayer = true;
                            if (weapon == 0) weapon = ToolUtil.Joaat("weapon_revolver_cattleman");
                            break;
                        case "shoot":
                        case "crime":
                            {
                                if (world == null || other == 0) { Emit("error", "error", "no shared world yet (stand in the real player's area)"); break; }
                                bool crime = cmd == "crime";
                                string t = crime ? "calm" : S(c, "target", "nearest");
                                EntityState e = default;
                                if (ushort.TryParse(t, out ushort id)) e = world.FirstOrDefault(x => x.Id == id);
                                else
                                {
                                    var pool = world.Where(x => !x.Dead && (x.Flags & EntityFlags.PlayerHorse) == 0 && (x.Flags & EntityFlags.Protected) == 0);
                                    if (t == "hostile") pool = pool.Where(x => (x.Flags & EntityFlags.Hostile) != 0);
                                    if (t == "calm") pool = pool.Where(x => (x.Flags & (EntityFlags.Animal | EntityFlags.Hostile)) == 0);
                                    e = pool.OrderBy(x => Vec3.Distance(x.Position, pos)).FirstOrDefault();
                                }
                                if (e.Id == 0) { Emit("error", "error", "no NPC to shoot (" + t + ")"); break; }
                                if (weapon == 0) weapon = ToolUtil.Joaat("weapon_revolver_cattleman");
                                aimAt = e.Position; aimPlayer = false; shots++;
                                byte owner_ = otherState.HasValue && otherState.Value.Following != 0 ? otherState.Value.Following : other;
                                short dmg = (short)Math.Max(1, Math.Min(N(c, "damage", crime ? 100 : 40), 1000));
                                uint serial = link.SendTrackedHit(owner_, e.Id, dmg, crime || B(c, "head") ? Hit.HeadBone : 0, weapon);
                                Emit("shot", "entity", (int)e.Id, "owner", (int)owner_, "sequence", (long)serial,
                                    "weapon", weapon, "damage", (int)dmg, "dist", Vec3.Distance(e.Position, pos), "npcHealthPct", (int)e.HealthPct);
                                break;
                            }
                        case "punch":
                            {
                                ushort id;
                                if (world == null || other == 0 || !ushort.TryParse(S(c, "target", ""), out id) || id == 0)
                                { Emit("error", "error", "punch needs a received NPC id"); break; }
                                EntityState npc = world.FirstOrDefault(x => x.Id == id);
                                float distance = Vec3.Distance(npc.Position, pos);
                                if (npc.Id == 0 || npc.Dead || npc.ProtectedFromHits || distance > 3f || downed)
                                { Emit("error", "error", "punch needs a nearby living, unprotected NPC"); break; }
                                weapon = FriendlyFireRules.Unarmed;
                                aimAt = null;
                                aimPlayer = false;
                                byte receiver = otherState.HasValue && otherState.Value.Following != 0 ? otherState.Value.Following : other;
                                short amount = (short)Math.Max(1, Math.Min(N(c, "damage", 20), 30));
                                uint serial = link.SendTrackedHit(receiver, id, amount, B(c, "head") ? Hit.HeadBone : 0, weapon);
                                Emit("punch", "entity", (int)id, "owner", (int)receiver, "sequence", (long)serial,
                                    "damage", (int)amount, "dist", distance);
                                break;
                            }
                        case "shootplayer":
                            {
                                if (other == 0) { Emit("error", "error", "no real player seen yet"); break; }
                                if (weapon == 0) weapon = ToolUtil.Joaat("weapon_revolver_cattleman");
                                aimPlayer = true; shots++;
                                short dmg = (short)Math.Max(1, Math.Min(N(c, "damage", 35), 1000));
                                link.SendHit(other, 0, dmg, 0, weapon);
                                Emit("shot", "player", (int)other, "damage", (int)dmg);
                                break;
                            }
                        case "pickup":
                        case "stow":
                            {
                                if (link == null || link.State != LinkState.Connected || link.IAmHost || downed || !havePos
                                    || !byte.TryParse(S(c, "owner"), out byte giver) || giver == 0 || giver != link.HostId
                                    || !ushort.TryParse(S(c, "target"), out ushort item) || item == 0)
                                { Emit("error", "error", cmd + " needs a standing guest, the current host and an exact NPC id"); break; }
                                if (cmd == "pickup")
                                {
                                    if (!rabbit.Pickup(giver, item, pos, now, out float distance))
                                    { Emit("error", "error", "pickup needs empty hands and an available mission rabbit within 2 m"); break; }
                                    Emit("pickup", "owner", (int)giver, "entity", (int)item, "dist", distance);
                                }
                                else
                                {
                                    ushort horseId = 0;
                                    uint horseModel = 0;
                                    if (c.ContainsKey("horse") && (!ushort.TryParse(S(c, "horse"), out horseId) || horseId == 0
                                        || !uint.TryParse(S(c, "horseModel"), out horseModel)))
                                    { Emit("error", "error", "stow needs a valid destination horse id and model"); break; }
                                    string notice = rabbit.Stow(giver, item, horseId, horseModel, pos, now);
                                    if (notice == null)
                                    { Emit("error", "error", "stow needs a current host reservation for the held rabbit and the named horse nearby"); break; }
                                    link.SendNotice(giver, NoticeKind.HorseStow, notice);
                                    link.SendNotice(giver, NoticeKind.HorseStow, notice);
                                    Emit("stow", "owner", (int)giver, "entity", (int)item, "horse", (int)horseId);
                                }
                                break;
                            }
                        case "down": downed = true; rabbit.Drop(); break;
                        case "up": downed = false; break;
                        case "revive":
                            {
                                byte who = (byte)N(c, "player", other);
                                link.SendParty(new PartyMsg { Kind = PartyKind.Revive, Members = new List<byte> { who } });
                                Emit("revived", "player", (int)who);
                                break;
                            }
                        case "health": health = (byte)Math.Max(0, Math.Min(255, N(c, "pct", 100) * 255 / 100)); break;
                        case "notice":
                            {
                                if (!Enum.TryParse(S(c, "kind", "Text"), true, out NoticeKind k)) { Emit("error", "error", "unknown notice kind"); break; }
                                link.SendNotice((byte)N(c, "to", Protocol.Broadcast), k, S(c, "text", ""));
                                break;
                            }
                        case "world":
                            {
                                int max = (int)N(c, "max", 20);
                                var list = (world ?? new List<EntityState>()).OrderBy(x => Vec3.Distance(x.Position, pos)).Take(max)
                                    .Select(x => $"{{\"id\":{x.Id},\"model\":\"0x{x.Model:X8}\",\"dist\":{F(Vec3.Distance(x.Position, pos))},\"hp\":{x.HealthPct},\"flags\":{Q(x.Flags.ToString())},\"missionCarrier\":{(x.MissionCarryKnown ? x.MissionCarrier.ToString() : "null")}}}");
                                Emit("world", "seq", worldSeq, "count", world?.Count ?? 0, "npcs", new RawJson("[" + string.Join(",", list) + "]"),
                                    "hostMountModel", (long)hostMountModel, "hostMountPos", hostMountPos, "hostMountAgeMs", now - hostMountAt);
                                break;
                            }
                        case "status": lastStatus = now - 5001; break;
                        case "disconnect": link?.Dispose(); link = null; other = 0; otherState = null; world = null; Emit("disconnected", "reason", "asked"); break;
                        case "reconnect": link?.Dispose(); other = 0; otherState = null; world = null; connect(); break;
                        default: Emit("error", "error", "unknown command: " + cmd); break;
                    }
                    if (cmd != "status" && cmd != "world" && cmd != "") Emit("ok", "cmd", cmd);
                }
                catch (Exception e) { Emit("error", "error", cmd + ": " + e.Message); }
            }

            if (link != null && link.State == LinkState.Connected && otherState.HasValue)
            {
                var o = otherState.Value.Position;
                // Each bot keeps its own side of the player (by name), so two bots don't stand in one spot.
                double side = (name.Aggregate(0, (h, ch) => h * 31 + ch) & 0xFFFF) / 65536.0 * 2 * Math.PI;
                var mySpot = new Vec3(o.X + followDist * (float)Math.Cos(side), o.Y + followDist * (float)Math.Sin(side), o.Z);
                if (!havePos) { pos = mySpot; havePos = true; }
                Vec3 vel = default;
                if (!downed)
                {
                    Vec3 goal = behaviour == "move" ? target : behaviour == "follow" ? mySpot : pos;
                    float d = Vec3.Distance(goal, pos);
                    float keep = 0.3f;
                    float sp = behaviour == "follow" ? Math.Min(d > 40f ? 12f : d > 20f ? 7f : 4f, (d - keep) * 2f) : speed;   // 12: a horse's pace, so a riding host isn't left behind
                    if (d > 200f && behaviour == "follow") { pos = mySpot; }   // fell far behind: catch up at once
                    else if (d > keep && sp > 0.05f)
                    {
                        float step = Math.Min(sp * dt, d - keep);
                        var dir = new Vec3((goal.X - pos.X) / d, (goal.Y - pos.Y) / d, (goal.Z - pos.Z) / d);
                        pos = new Vec3(pos.X + dir.X * step, pos.Y + dir.Y * step, pos.Z + dir.Z * step);
                        vel = new Vec3(dir.X * sp, dir.Y * sp, 0);
                    }
                    else if (behaviour == "move") { behaviour = "stand"; Emit("arrived", "pos", pos); }
                }
                var s = new PlayerState
                {
                    Seq = ++seq, TimeMs = (int)now, PedModel = model, Position = pos, Velocity = vel,
                    Heading = vel.X == 0 && vel.Y == 0 ? 0 : (float)((Math.Atan2(vel.Y, vel.X) * 180 / Math.PI - 90 + 360) % 360),
                    Following = link.IAmHost ? (byte)0 : other, Weapon = weapon, Shots = shots, Health = downed ? (byte)0 : health,
                };
                rabbit.State(ref s, link.HostId);
                if (downed) s.Flags |= StateFlags.Downed;
                if (aimPlayer) { s.Pose |= PoseFlags.Aiming | PoseFlags.FriendlyFire; s.AimAt = o; }
                else if (aimAt.HasValue) { s.Pose |= PoseFlags.Aiming; s.AimAt = aimAt.Value; }
                link.SendState(s);

                if (now - lastStatus > 5000)
                {
                    lastStatus = now;
                    var received = otherState.Value;
                    Emit("status", "id", (int)link.MyId, "behaviour", behaviour, "pos", pos, "player", (int)other, "playerPos", o,
                         "playerSeq", received.Seq, "playerTimeMs", received.TimeMs, "playerStateAgeMs", now - otherStateAt,
                         "playerWeapon", received.Weapon, "playerShots", received.Shots, "playerAiming", (received.Pose & PoseFlags.Aiming) != 0,
                         "dist", Vec3.Distance(o, pos), "downed", downed, "npcs", world?.Count ?? 0, "weapon", "0x" + weapon.ToString("X8"));
                }
            }
            Thread.Sleep(33);
        }
    }
}
