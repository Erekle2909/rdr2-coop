using System;
using System.Collections.Generic;
using System.Linq;
using RDR2.Native;
using RDR2Coop.Net;

namespace RDR2Coop.Mod
{
    sealed class PosseJobs
    {
        const float CampReach = 85f, DropReach = 15f;
        internal const uint BountyModel = 0xC3B9DF14;  // u_m_m_bht_banditoshack, distinct from every guard
        static readonly Vec3[] Posts = {
            new Vec3(-7, 3, 0), new Vec3(7, -4, 0), new Vec3(4, 9, 0), new Vec3(-10, -5, 0),
            new Vec3(12, 3, 0), new Vec3(1, -13, 0), new Vec3(-12, 9, 0), new Vec3(10, -11, 0),
            new Vec3(-3, 14, 0), new Vec3(15, 8, 0)
        };
        sealed class Actor
        {
            public int Ped, Blip;
            public uint Model;
            public bool Dead;
            public bool Original => Peds.Exists(Ped) && ENTITY.GET_ENTITY_MODEL(Ped) == Model;
        }
        static readonly HashSet<int> ActiveActors = new HashSet<int>();
        readonly List<Actor> _actors = new List<Actor>();
        readonly Queue<(byte from, string text)> _inbox = new Queue<(byte, string)>();
        readonly PosseBountyCarry _carry = new PosseBountyCarry();
        public readonly PosseJobBook Book = new PosseJobBook();
        ServerLink _link;
        Func<byte, PlayerState?> _state;
        Func<byte, Puppet> _puppet;
        OwnedWorld _world;
        byte _host, _self;
        bool _meDown, _blocked;
        uint _group;
        int _marker, _copy, _copyBlip;
        ulong _markedJob;
        bool _markedDrop;
        long _nextWorld, _spawnSince, _completedAt, _nextTarget, _nextCopy, _lastNear;
        ulong _announcedJob;

        public static bool IsActor(int handle) => ActiveActors.Contains(handle);
        public bool CarryingBounty(byte id) => _carry.Carrying(id);
        public void Drop(byte id) => _carry.Drop(id);
        public IEnumerable<int> Actors => _actors.Where(a => a.Original).Select(a => a.Ped);
        public int TargetHandle => _link?.IAmHost == true
            ? (Book.Kind == PosseJobKind.Bounty && _actors.Count != 0 && _actors[0].Original ? _actors[0].Ped : 0)
            : (Peds.Exists(_copy) ? _copy : 0);
        public ushort TargetNetId { get; private set; }
        public int RewardCount { get; private set; }
        public int LastRewardCents { get; private set; }
        public long RewardTotalCents { get; private set; }
        public string CampName => Book.Stage == PosseJobStage.Idle ? null : PosseJobSites.Camp(Book.Camp).Name;
        public string DropName => Book.Stage == PosseJobStage.Idle ? null : PosseJobSites.Drop(Book.Drop).Name;
        public string Objective
        {
            get
            {
                switch (Book.Stage)
                {
                    case PosseJobStage.Travel: return "Ride to " + CampName;
                    case PosseJobStage.Fighting: return Book.Kind == PosseJobKind.Hideout ? $"Clear {CampName} · {Book.Remaining} left" : "Capture or kill the bounty at " + CampName;
                    case PosseJobStage.Deliver: return "Bring the bounty to the " + DropName;
                    default: return null;
                }
            }
        }

        public bool Request(PosseJobKind kind, long now)
        {
            if (_link == null || _blocked || MissionProbe.StoryMission || HostWorld.Swapping || Activities.Busy) return false;
            if (!_link.IAmHost) return Book.Request(kind, now);
            return Begin(kind, _link.MyId, now);
        }
        bool Begin(PosseJobKind kind, byte requester, long now)
        {
            if (Book.Stage != PosseJobStage.Idle || !CanAct(requester) || _link.Roster.Count < 2 || Activities.Busy) return false;
            var at = requester == _self ? CoopScript.ToNet(Peds.Position(PLAYER.PLAYER_PED_ID())) : _state(requester).Value.Position;
            var site = PosseJobSites.Camp(at);
            int seats = Math.Min(4, _link.Roster.Count);
            int total = kind == PosseJobKind.Hideout ? 2 + 2 * seats : 1 + seats;
            if (!Book.Begin(kind, site.At, PosseJobSites.Drop(site.At).At, total, now)) return false;
            _spawnSince = _completedAt = 0;
            CoopScript.Log($"posse job {Book.Id}: {kind}, {site.Name}, {total} actors, requested by {requester}");
            return true;
        }
        public void OnNotice(byte from, string text, long now)
        {
            if (from != 0 && text != null && text.Length <= 260 && _inbox.Count < 128) _inbox.Enqueue((from, text));
        }
        public void Tick(ServerLink link, OwnedWorld world, Func<byte, PlayerState?> stateOf, Func<byte, Puppet> puppetOf,
                         bool meDown, long now, Func<int, ushort> hostCopyId = null)
        {
            if (link == null || link.State != LinkState.Connected || link.HostId == 0)
            { if (_link != null) Clear(); return; }
            if ((_host != 0 && _host != link.HostId) || (_self != 0 && _self != link.MyId)) Clear();
            _link = link; _world = world; _state = stateOf; _puppet = puppetOf; _host = link.HostId; _self = link.MyId; _meDown = meDown;
            _blocked = MissionProbe.StoryMission || MissionProbe.InMissionScene || Cutscenes.Active || HostWorld.Swapping;
            Book.Context(_self, _host, link.Roster.Select(p => p.Id), _blocked, now);
            while (_inbox.Count != 0)
            {
                var msg = _inbox.Dequeue();
                if (msg.text.StartsWith("held2 ",StringComparison.Ordinal))
                {
                    if (!link.IAmHost && msg.from == _host && Book.TryPeerKey(_host,out ulong hk,out ulong gk))
                        _carry.Confirm(msg.text,hk,gk);
                    continue;
                }
                if (msg.text.StartsWith("target2 ", StringComparison.Ordinal))
                {
                    if (msg.from == _host && !link.IAmHost && !_blocked && Book.Kind == PosseJobKind.Bounty && Book.Active
                        && Book.TryPeerKey(_host, out ulong hk, out ulong gk)
                        && BountyCarryCue.ReadTarget(msg.text, hk, gk, Book.Id, out ushort id))
                    { TargetNetId = id; _announcedJob = Book.Id; }
                    continue;
                }
                if (!BountyCarryCue.IsCue(msg.text)) { Book.Receive(msg.from, msg.text, now); continue; }
                if (_blocked || !link.IAmHost || Book.Stage != PosseJobStage.Deliver || !CanAct(msg.from)) continue;
                var puppet = puppetOf(msg.from);
                if (Book.TryPeerKey(msg.from,out ulong hostKey,out ulong guestKey) && _state(msg.from) is PlayerState movement)
                {
                    _carry.Receive(msg.from,msg.text,hostKey,guestKey,Book.Id,TargetNetId,TargetHandle,puppet?.Handle ?? 0,puppet?.HorseHandle ?? 0,movement,now);
                    if (_carry.Carrying(msg.from)) link.SendNotice(msg.from,NoticeKind.PosseJob,BountyCarryCue.Confirmation(hostKey,guestKey,Book.Id,TargetNetId));
                }
            }
            if (link.IAmHost && !_blocked)
            {
                _carry.Maintain(CanAct, Book, now);
                var request = Book.TakeRequest(out byte requester);
                if (request.HasValue) Begin(request.Value, requester, now);
                if (Book.Active && now >= _nextWorld)
                {
                    _nextWorld = now + 125;
                    if (Book.Stage == PosseJobStage.Travel) Travel(now);
                    else Observe(now);
                }
                if (Book.Active && TargetNetId != 0 && now >= _nextTarget)
                {
                    _nextTarget = now + 900;
                    foreach (var seat in link.Roster)
                        if (Book.TryPeerKey(seat.Id, out ulong hk, out ulong gk))
                            link.SendNotice(seat.Id, NoticeKind.PosseJob, BountyCarryCue.Target(hk, gk, Book.Id, TargetNetId));
                }
            }
            else if (!_blocked && Book.Active && Book.Kind == PosseJobKind.Bounty && _announcedJob == Book.Id)
            {
                FindCopy(hostCopyId, now);
                if (Book.Stage == PosseJobStage.Deliver && CanAct(_self) && Book.TryPeerKey(_host,out ulong hk,out ulong gk))
                    _carry.Guest(link,hk,gk, Book.Id, TargetNetId, hostCopyId, now);
                else _carry.ReleaseLocal();
            }
            if (!Book.Active || _blocked)
            {
                if (!link.IAmHost) { _carry.ReleaseLocal(); Blips.Remove(ref _copyBlip); _copy = 0; TargetNetId = 0; _announcedJob = 0; }
                if (Book.Stage == PosseJobStage.Completed && !_blocked && _completedAt == 0) _completedAt = now;
                if (_blocked || Book.Stage != PosseJobStage.Completed || now - _completedAt >= 2200)
                    if (_actors.Count > 0 || _group != 0) RemoveActors();
            }
            Marker();
            foreach (var p in Book.Outgoing(now, Credit)) link.SendNotice(p.To, NoticeKind.PosseJob, p.Text);
        }
        void FindCopy(Func<int, ushort> hostCopyId, long now)
        {
            if (hostCopyId == null || TargetNetId == 0 || now < _nextCopy) return;
            _nextCopy = now + 600;
            if (_carry.RetainedHandle != 0) { _copy = _carry.RetainedHandle; return; }
            if (Peds.Exists(_copy) && hostCopyId(_copy) == TargetNetId && _copyBlip != 0 && MAP.DOES_BLIP_EXIST(_copyBlip)) return;
            Blips.Remove(ref _copyBlip); _copy = 0;
            var me = Peds.Position(PLAYER.PLAYER_PED_ID());
            foreach (int h in EntityScan.Peds(new[] { me }, 110f))
            {
                if (!Peds.Exists(h) || ENTITY.GET_ENTITY_MODEL(h) != BountyModel || hostCopyId(h) != TargetNetId) continue;
                _copy = h; Blips.Sync(ref _copyBlip, h, true, "BLIP_STYLE_OBJECTIVE");
                if (_copyBlip != 0) { MAP._SET_BLIP_NAME(_copyBlip, "Wanted outlaw"); Blips.Mine.Add(_copyBlip); }
                break;
            }
        }
        bool CanAct(byte id)
        {
            if (id == 0 || _link == null || !_link.Roster.Exists(r => r.Id == id)) return false;
            if (id == _self) { int p = PLAYER.PLAYER_PED_ID(); return !_meDown && Peds.Exists(p) && !ENTITY.IS_ENTITY_DEAD(p); }
            var s = _state(id);
            return s.HasValue && (s.Value.Flags & (StateFlags.Dead | StateFlags.Downed | StateFlags.InCutscene | StateFlags.InMission | StateFlags.ScreenFaded)) == 0;
        }
        List<int> Nearby(Vec3 at, float radius)
        {
            var result = new List<int>();
            foreach (var seat in _link.Roster)
            {
                if (!CanAct(seat.Id)) continue;
                int h = seat.Id == _self ? PLAYER.PLAYER_PED_ID() : _puppet(seat.Id)?.Handle ?? 0;
                if (Peds.Exists(h) && Vec3.Distance(CoopScript.ToNet(Peds.Position(h)), at) <= radius) result.Add(h);
            }
            return result;
        }

        unsafe void Travel(long now)
        {
            var players = Nearby(Book.Camp, CampReach);
            if (players.Count == 0)
            {
                if (_actors.Count == 0) _spawnSince = 0;
                else if (now - _lastNear > 20000) Abort("the posse left before the wave finished spawning", now);
                return;
            }
            _lastNear = now;
            var camp = PosseJobSites.Camp(Book.Camp);
            var offset = Posts[_actors.Count];
            float x = camp.At.X + offset.X, y = camp.At.Y + offset.Y, z = 0f;
            STREAMING.REQUEST_COLLISION_AT_COORD(x, y, camp.At.Z);
            if (!MISC.GET_GROUND_Z_FOR_3D_COORD(x, y, camp.At.Z + 12f, &z, false) || Math.Abs(z - camp.At.Z) > 8f)
            {
                if (_spawnSince != 0 && now - _spawnSince > 20000) Abort("camp terrain unavailable", now);
                return;
            }
            if (_spawnSince == 0) _spawnSince = now;
            uint model = Book.Kind == PosseJobKind.Bounty && _actors.Count == 0 ? BountyModel : camp.GuardModel;
            int ped = Peds.TrySpawn(model, CoopScript.ToGame(new Vec3(x, y, z + 0.35f)), 0f);
            if (ped == 0) { if (now - _spawnSince > 20000) Abort("gang model unavailable", now); return; }
            var a = new Actor { Ped = ped, Model = model };
            _actors.Add(a); ActiveActors.Add(ped);
            if (_group == 0)
            {
                uint group = 0; PED.ADD_RELATIONSHIP_GROUP("COOP_JOB_OUTLAWS", &group); _group = group;
                if (_group != 0) PED.SET_RELATIONSHIP_BETWEEN_GROUPS(5, _group, MISC.GET_HASH_KEY("PLAYER"));
            }
            if (_group != 0) PED.SET_PED_RELATIONSHIP_GROUP_HASH(ped, _group);
            PED._SET_PED_CAN_BE_LASSOED(ped, true);
            PED.SET_BLOCKING_OF_NON_TEMPORARY_EVENTS(ped, false);
            uint gun = MISC.GET_HASH_KEY(_actors.Count % 3 == 0 ? "WEAPON_REPEATER_CARBINE" : "WEAPON_REVOLVER_CATTLEMAN");
            WEAPON.GIVE_WEAPON_TO_PED(ped, gun, 24, true, false, 0, false, 0.5f, 1f, 0, true, 0f, false);
            int enemy = players[(_actors.Count - 1) % players.Count];
            TASK.TASK_COMBAT_PED(ped, enemy, 0, 16);
            Blips.Sync(ref a.Blip, ped, true, Book.Kind == PosseJobKind.Bounty && _actors.Count == 1 ? "BLIP_STYLE_OBJECTIVE" : "BLIP_STYLE_ENEMY");
            if (a.Blip != 0) Blips.Mine.Add(a.Blip);
            if (a.Blip != 0 && Book.Kind == PosseJobKind.Bounty && _actors.Count == 1) MAP._SET_BLIP_NAME(a.Blip, "Wanted outlaw");
            _world.ForceNext();
            if (_actors.Count != Book.Total) return;
            Book.Arrive(now);
            CoopScript.Log($"posse job {Book.Id}: wave present at {camp.Name}, handles {string.Join(",", _actors.Select(v => v.Ped))}");
        }
        void Observe(long now)
        {
            int living = 0;
            foreach (var actor in _actors)
            {
                if (actor.Dead) continue;
                if (!actor.Original) { Abort("an encounter actor disappeared", now); return; }
                actor.Dead = ENTITY.IS_ENTITY_DEAD(actor.Ped);
                if (!actor.Dead) living++;
            }
            bool bounty = Book.Kind == PosseJobKind.Bounty, dead = false, tied = false, delivered = false;
            if (bounty)
            {
                int target = TargetHandle;
                if (target == 0) { Abort("the bounty left the world", now); return; }
                ushort id = _world.IdOf(target);
                if (id != 0 && !_carry.HasCarrier) TargetNetId = id;
                dead = _actors[0].Dead;
                tied = !dead && PED.IS_PED_HOGTIED(target);
                if ((dead || tied) && Vec3.Distance(CoopScript.ToNet(Peds.Position(target)), Book.Drop) <= DropReach)
                    delivered = _carry.DeliveredNear(Book.Drop,now) || Nearby(Book.Drop, DropReach + 3f).Count > 0;
            }
            if (Book.Observe(living, dead, tied, delivered, now))
                CoopScript.Log($"posse job {Book.Id}: {Book.Stage}, {living} remaining, target dead={dead} tied={tied} delivered={delivered}");
        }
        void Abort(string reason, long now)
        {
            if (Book.Abort(now)) CoopScript.Log($"posse job {Book.Id}: aborted, {reason}");
            RemoveActors();
        }
        bool Credit(int cents)
        {
            if (!Money.Give(cents)) return false;
            RewardCount++; LastRewardCents = cents; RewardTotalCents += cents;
            CoopScript.Note("+" + Money.Dollars(cents) + " posse job reward");
            CoopScript.Log($"posse job {Book.Id}: credited {cents} cents");
            return true;
        }
        void Marker()
        {
            if (!Book.Active || _blocked) { if (_marker != 0) Blips.Remove(ref _marker); return; }
            bool toDrop = Book.Stage == PosseJobStage.Deliver;
            if (_marker != 0 && MAP.DOES_BLIP_EXIST(_marker) && _markedJob == Book.Id && _markedDrop == toDrop) return;
            Blips.Remove(ref _marker); _markedJob = Book.Id; _markedDrop = toDrop;
            _marker = MAP.BLIP_ADD_FOR_COORDS(MISC.GET_HASH_KEY("BLIP_STYLE_OBJECTIVE"), CoopScript.ToGame(toDrop ? Book.Drop : Book.Camp));
            if (_marker != 0) { MAP._SET_BLIP_NAME(_marker, toDrop ? DropName : CampName); Blips.Mine.Add(_marker); }
        }
        void RemoveActors()
        {
            _carry.Clear();
            foreach (var a in _actors)
            {
                ActiveActors.Remove(a.Ped); Blips.Remove(ref a.Blip);
                if (a.Original) Peds.Delete(a.Ped);
            }
            _actors.Clear(); TargetNetId = 0;
            if (_group != 0) { PED.REMOVE_RELATIONSHIP_GROUP(_group); _group = 0; }
        }
        public void Clear()
        {
            RemoveActors(); Blips.Remove(ref _marker); Blips.Remove(ref _copyBlip); _copy = 0; _announcedJob = 0; _nextTarget = _nextCopy = 0; _inbox.Clear(); Book.Clear();
            _link = null; _self = _host = 0; _spawnSince = _completedAt = _nextWorld = 0;
            RewardCount = LastRewardCents = 0; RewardTotalCents = 0;
        }
    }
}
