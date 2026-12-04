using System;
using System.Collections.Generic;
using RDR2.Native;
using RDR2Coop.Net;

namespace RDR2Coop.Mod
{
    // A player can pick up a living or dead mirror of the bounty. Report its host-owned entity ID.
    // The host moves only its own verified bounty and checks delivery from that entity's world position.
    sealed class PosseBountyCarry
    {
        readonly Dictionary<byte, (ulong hostKey, ulong guestKey, uint sequence)> _sequence = new Dictionary<byte, (ulong, ulong, uint)>();
        readonly BountyJourney _route = new BountyJourney();
        uint _sent;
        long _nextRead, _lastHeld, _emptyAt;
        byte _carrier;
        int _attached, _body;
        ushort _lastReported;
        bool _distant;
        int _localBody, _retained;
        byte _localOwner;
        ushort _localId;
        ulong _localJob, _localHostKey, _localGuestKey;
        bool _confirmed;
        static PosseBountyCarry _local;
        public bool Carrying(byte id) => id != 0 && _carrier == id;
        public bool HasCarrier => _carrier != 0;
        public int RetainedHandle => Peds.Exists(_retained) ? _retained : 0;
        public bool DeliveredNear(Vec3 drop, long now) => _distant && _carrier != 0 && now - _lastHeld <= 1000
            && Peds.Exists(_body) && Vec3.Distance(_route.Position, drop) <= 15f;

        // Called when the ordinary world stream unlinks. Its body is already physically on this player or horse.
        // The job takes responsibility for this one copy until the handoff or the session ends.
        public static bool Retain(byte owner, ushort id, int ped)
        {
            var l = _local;
            if (l == null || !l._confirmed || l._localOwner != owner || l._localId != id || l._localBody != ped
                || !Peds.Exists(ped) || ENTITY.GET_ENTITY_MODEL(ped) != PosseJobs.BountyModel) return false;
            int me = PLAYER.PLAYER_PED_ID();
            if (PED._GET_FIRST_ENTITY_PED_IS_CARRYING(me) != ped)
            {
                int horse = PED.IS_PED_ON_MOUNT(me) ? PED.GET_MOUNT(me) : PED._GET_LAST_MOUNT(me);
                if (!Peds.Exists(horse) || (PED._GET_CARRIER_AS_MOUNT(ped) != horse && !ENTITY.IS_ENTITY_ATTACHED_TO_ENTITY(ped, horse))) return false;
            }
            l._retained = ped;
            return true;
        }
        public static bool OwnsCopy(byte owner, ushort id, uint model) => _local != null && _local._retained != 0
            && model == PosseJobs.BountyModel && _local._localOwner == owner && _local._localId == id && Peds.Exists(_local._retained);
        public static bool IsRetained(int ped) => _local != null && _local._retained == ped && ped != 0;

        public void Confirm(string text, ulong hostKey, ulong guestKey)
        {
            if (_localBody != 0 && text == BountyCarryCue.Confirmation(hostKey, guestKey, _localJob, _localId)) _confirmed = true;
        }

        public void Guest(ServerLink link, ulong hostKey, ulong guestKey, ulong job, ushort targetId, Func<int, ushort> hostCopyId, long now)
        {
            if (targetId == 0 || hostCopyId == null || now < _nextRead) return;
            _nextRead = now + 350;
            if (_localBody != 0 && (_localHostKey != hostKey || _localGuestKey != guestKey)) ReleaseLocal();
            int me = PLAYER.PLAYER_PED_ID(), held = PED._GET_FIRST_ENTITY_PED_IS_CARRYING(me);
            ushort AsHostId(int ped) => _retained != 0 && ped == _retained && _localJob == job && _localId == targetId ? targetId : hostCopyId(ped);
            ushort id = Peds.Exists(held) ? AsHostId(held) : (ushort)0;
            if (id != targetId) id = 0;
            byte kind = id != 0 ? Carry.Shoulder : Carry.Nothing;
            if (id == 0)
            {
                int horse = PED.IS_PED_ON_MOUNT(me) ? PED.GET_MOUNT(me) : PED._GET_LAST_MOUNT(me);
                if (Peds.Exists(horse) && PED.IS_PED_CARRYING_SOMETHING(horse))
                {
                    int set = ItemSets.Get(ItemSets.Carrying);
                    try
                    {
                        PED.FIND_ALL_ATTACHED_CARRIABLE_ENTITIES(horse, set);
                        int n = Math.Min(8, ITEMSET.GET_ITEMSET_SIZE(set));
                        for (int i = 0; i < n; i++)
                        {
                            int item = MISC._GET_ENTITY_FROM_ITEM(ITEMSET.GET_INDEXED_ITEM_IN_ITEMSET(i, set));
                            if (!Peds.Exists(item) || !ENTITY.IS_ENTITY_A_PED(item) || !PED.IS_PED_HUMAN(item)) continue;
                            id = AsHostId(item);
                            if (id == targetId) { kind = Carry.Horse; held = item; break; }
                            id = 0;
                        }
                    }
                    finally { ItemSets.Done(set); }
                }
            }
            if (id == 0 && _lastReported == 0) return;
            if (id != 0)
            {
                if (_localBody != held || _localId != id || _localJob != job) ReleaseLocal();
                _localOwner = link.HostId; _localId = id; _localBody = held; _localJob = job; _local = this;
                _localHostKey = hostKey; _localGuestKey = guestKey; _emptyAt = 0;
            }
            else if (_emptyAt == 0) { _emptyAt = now; return; }   // stowing briefly takes it off both the shoulder and saddle
            else if (now - _emptyAt < 500) return;
            link.SendNotice(link.HostId, NoticeKind.PosseJob, BountyCarryCue.Write(hostKey, guestKey, job, ++_sent, id == 0 ? _lastReported : id, kind));
            _lastReported = id;
            if (id == 0) ReleaseLocal();
        }

        public void Receive(byte from, string text, ulong hostKey, ulong guestKey, ulong job, ushort targetId, int target, int puppet, int horse, PlayerState state, long now)
        {
            if (!BountyCarryCue.Read(text, hostKey, guestKey, job, targetId, out uint seq, out byte kind) || !Peds.Exists(target)) return;
            if (_sequence.TryGetValue(from, out var previous))
            {
                if (hostKey != previous.hostKey || guestKey != previous.guestKey) Drop(from);
                else if (unchecked((int)(seq - previous.sequence)) <= 0) return;
            }
            if (_carrier != 0 && from != _carrier) return;
            if (kind == Carry.Nothing)
            {
                _sequence[from] = (hostKey, guestKey, seq);
                if (_carrier == from) Detach();
                return;
            }
            int onto = kind == Carry.Horse ? horse : puppet;
            if (!ENTITY.IS_ENTITY_DEAD(target) && !PED.IS_PED_HOGTIED(target)) { if (_carrier == from) Detach(); return; }
            // Only a previously witnessed pickup may continue after the host's stand-in streams out. Position
            // comes from ordinary movement snapshots; a transport notice contains no destination coordinates.
            if (_carrier == from && _body == target && (!Peds.Exists(onto) || Vec3.Distance(state.Position, CoopScript.ToNet(Peds.Position(PLAYER.PLAYER_PED_ID()))) > 240f))
            {
                bool mounted = kind == Carry.Horse;
                if (mounted != state.Mounted || state.RidingWith != 0 || state.VehicleId != 0 || now - _lastHeld > 1700) return;
                if (mounted && (state.MountModel == 0 || Vec3.Distance(state.MountPosition, state.Position) > 5f)) return;
                var at = mounted ? state.MountPosition : state.Position;
                if (!_route.Advance(at, state.Seq, mounted, now))
                { if (!_route.Active) Detach(); return; }
                if (!_distant)
                {
                    if (Peds.Exists(_attached) && ENTITY.IS_ENTITY_ATTACHED_TO_ENTITY(target,_attached)) ENTITY.DETACH_ENTITY(target,true,true);
                    ENTITY.FREEZE_ENTITY_POSITION(target,true); _distant = true; _attached = 0;
                }
                ENTITY._SET_ENTITY_COORDS_AND_HEADING(target,CoopScript.ToGame(at),state.Heading,false,false,false);
                _sequence[from] = (hostKey, guestKey, seq); _lastHeld = now; return;
            }
            if (!Peds.Exists(onto) || !Peds.Exists(puppet)) return;
            // Require the physical host-side stand-in at the original. A different player cannot claim a captive
            // on our own shoulder or horse, nor can a stale cue move a target across the map.
            if (Peds.Position(onto).DistanceTo(Peds.Position(target)) > 5.5f ||
                (Peds.Position(puppet).DistanceTo(Peds.Position(onto)) > 8f && _attached != onto)) return;
            int carriedBy = PED._GET_CARRIER_AS_PED(target), carriedOn = PED._GET_CARRIER_AS_MOUNT(target);
            if (_body == 0 && (Peds.Exists(carriedBy) || Peds.Exists(carriedOn) || ENTITY.IS_ENTITY_ATTACHED(target))) return;
            _sequence[from] = (hostKey, guestKey, seq); _lastHeld = now;
            if (_attached == onto && _body == target && ENTITY.IS_ENTITY_ATTACHED_TO_ENTITY(target, onto))
            { _route.Begin(CoopScript.ToNet(Peds.Position(onto)),state.Seq,now); return; }
            Detach();
            int bone = kind == Carry.Shoulder ? Math.Max(0, PED.GET_PED_BONE_INDEX(onto, 14411)) : 0;
            ENTITY.ATTACH_ENTITY_TO_ENTITY(target, onto, bone, kind == Carry.Shoulder ? 0.15f : 0f,
                kind == Carry.Shoulder ? -0.05f : -0.45f, kind == Carry.Shoulder ? 0.18f : 0.5f,
                0f, 90f, kind == Carry.Shoulder ? 90f : 0f, false, false, false, true, 2, true, false, false);
            if (!ENTITY.IS_ENTITY_ATTACHED_TO_ENTITY(target, onto)) return;
            _carrier = from; _body = target; _attached = onto;
            _route.Begin(CoopScript.ToNet(Peds.Position(onto)),state.Seq,now);
        }

        public void Maintain(Func<byte, bool> present, PosseJobBook book, long now)
        {
            if (_carrier == 0) return;
            if (!present(_carrier) || now - _lastHeld > BountyJourney.MaxGapMs || (!_distant && !Peds.Exists(_attached))
                || !_sequence.TryGetValue(_carrier, out var owner) || !book.TryPeerKey(_carrier, out ulong hostKey, out ulong guestKey)
                || owner.hostKey != hostKey || owner.guestKey != guestKey) Detach();
        }
        public void Drop(byte id) { _sequence.Remove(id); if (_carrier == id) Detach(); }

        void Detach()
        {
            if (Peds.Exists(_body) && Peds.Exists(_attached) && ENTITY.IS_ENTITY_ATTACHED_TO_ENTITY(_body, _attached))
                ENTITY.DETACH_ENTITY(_body, true, true);
            if (_distant && Peds.Exists(_body)) ENTITY.FREEZE_ENTITY_POSITION(_body,false);
            _carrier = 0; _attached = _body = 0; _distant = false; _route.Clear();
        }
        public void ReleaseLocal()
        {
            if (_retained != 0 && Peds.Exists(_retained) && ENTITY.GET_ENTITY_MODEL(_retained) == PosseJobs.BountyModel) Peds.Delete(_retained);
            _retained = _localBody = 0; _confirmed = false; _localId = 0; _localJob = _localHostKey = _localGuestKey = 0; _emptyAt = 0;
            if (_local == this) _local = null;
        }
        public void Clear() { Detach(); ReleaseLocal(); _sequence.Clear(); _lastReported = 0; _nextRead = 0; }
    }
}
