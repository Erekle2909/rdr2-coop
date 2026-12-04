// Pelts, carcasses, and NPCs put onto a partner's stand-in horse (#15): watches partners'
// stand-in horses for anything our player stows on them, sends NoticeKind.HorseStow directly
// to that horse's owner, and applies incoming stow notices to our own horse. Once on the
// owner's real horse, Carrying broadcasts it back to everyone as usual.
// When the thing stowed is our copy of one of the horse owner's own NPCs or animals (a mission's carcass),
// the notice names its id in the owner's world and the owner puts the real one on its horse instead of a
// new one: story missions check their own entity (hunting1: "stow the rabbit" passes when the player's
// horse carries one of the mission's three rabbits), so a guest's stow then counts for the mission.
using System;
using System.Collections.Generic;
using System.Linq;
using RDR2;
using RDR2.Native;
using RDR2Coop.Net;
using Vector3 = RDR2.Math.Vector3;

namespace RDR2Coop.Mod
{
    sealed partial class HorseStow
    {
        const int ScanEveryMs = 250, TakeMs = 4000, LoadMs = 10000, MaxPending = 4;

        sealed class SentEntity
        {
            public int Horse;
            public uint Model;
            public byte Recipient;
            public ushort OwnerId;   // a mirrored NPC belongs to the recipient and is never ours to delete
        }

        sealed class PendingStow
        {
            public string Name;
            public int Horse;
            public uint Hash;
            public HorseStowKind Kind;
            public int Entity;
            public ushort OwnerId;   // our own NPC's id (our world): put the real one on the horse
            public bool Real;        // Entity is our own real NPC, never ours to delete
            public bool RequiredCargo;
            public byte MissionGuest;
            public int Thread;
            public uint Party, Checkpoint;
            public int AskedSlot;
            public bool Requested;
            public long SinceMs, AskedMs;
        }

        static readonly Dictionary<int, SentEntity> _sentEntities = new Dictionary<int, SentEntity>();
        static readonly Dictionary<int, HashSet<uint>> _sentPelts = new Dictionary<int, HashSet<uint>>();

        uint _seq;
        long _lastScanMs;
        readonly Dictionary<byte, BlastGate> _gates = new Dictionary<byte, BlastGate>();
        readonly HashSet<ulong> _seenSeqs = new HashSet<ulong>();
        readonly List<PendingStow> _pending = new List<PendingStow>();
        readonly ulong[] _huntSlots = new ulong[HuntingRabbitStow.HorseSlot - HuntingRabbitStow.FirstSlot + 1];
        GuestRabbitPickup _pickup;
        GuestRabbitPickup _deniedPickup;
        internal int PublishedMount { private get; set; }

        internal int StandInMount(int me, int current) =>
            HuntingRabbitStow.StandInMount(current, current == 0 ? PED._GET_LAST_MOUNT(me) : 0, PublishedMount);

        // Entities we stowed on a partner's stand-in horse: kept out of OwnedWorld while waiting
        // for the partner's own horse state to echo back.
        public static void Skip(HashSet<int> skip) => skip.UnionWith(_sentEntities.Keys);

        // Carrying.Make calls these when the partner's own horse state echoes back our stow,
        // preventing a duplicate pelt or duplicate entity on their stand-in horse.
        public static bool ConsumeSentPelt(int horse, uint pelt)
        {
            if (!_sentPelts.TryGetValue(horse, out var set) || !set.Remove(pelt)) return false;
            if (set.Count == 0) _sentPelts.Remove(horse);
            return true;
        }

        public static unsafe void ConsumeSentEntity(int horse, uint model)
        {
            foreach (var kv in _sentEntities.ToList())
            {
                if (kv.Value.Horse != horse || kv.Value.Model != model) continue;
                int e = kv.Key;
                _sentEntities.Remove(e);
                if (kv.Value.OwnerId != 0)
                {
                    // The owner's real one is on their horse now; our copy follows the owner's world again.
                    if (ENTITY.DOES_ENTITY_EXIST(e)) ENTITY.DETACH_ENTITY(e, true, true);
                    return;
                }
                if (ENTITY.DOES_ENTITY_EXIST(e))
                {
                    int h = e;
                    ENTITY._DELETE_CARRIABLE(&h);
                    Peds.Delete(e);
                }
                return;
            }
        }

        public void OnNotice(byte from, string text, ServerLink link, PlayerState? senderState, int me, int myMount, long now,
                             Func<ushort, int> ourPed, string mission, bool missionMember, uint party, uint checkpoint, bool fresh)
        {
            if (!HorseStowMsg.Read(text, out var msg)) return;
            bool partyRabbit = link.IAmHost && missionMember && mission == "hunting1"
                && msg.Kind == HorseStowKind.Dead && msg.Hash == HuntingRabbitStow.RabbitModel && msg.OwnerId != 0;
            if (!Visuals.Carrying && !partyRabbit) return;
            if (!_gates.TryGetValue(from, out var gate)) _gates[from] = gate = new BlastGate();
            if (!gate.Allow(now)) return;
            ulong key = ((ulong)from << 32) | msg.Seq;
            if (_seenSeqs.Contains(key)) return;

            int real = msg.OwnerId != 0 ? ourPed(msg.OwnerId) : 0;
            int? missionHorse = null;
            int thread = 0;
            bool huntingRabbit = mission == "hunting1" && msg.Hash == HuntingRabbitStow.RabbitModel && real != 0;
            if (msg.Hash == HuntingRabbitStow.RabbitModel && msg.OwnerId != 0)
            {
                if (huntingRabbit && MissionProbe.GlobalsOk && ScriptMemory.Check(ScriptMemory.GameDir()))
                    thread = ScriptMemory.Read(MISC.GET_HASH_KEY("hunting1"), HuntingRabbitStow.FirstSlot, _huntSlots);
                bool wasMissionRabbit = _claimWorld != null && _claimWorld.TrackedMissionRabbit(real);
                if (!HuntingRabbitStow.TryClassifyRabbit(huntingRabbit, wasMissionRabbit, thread, _huntSlots, real, out missionHorse)) return;
            }
            // A transient read failure should leave the identical retransmission eligible.
            if (_seenSeqs.Count >= 256) _seenSeqs.Clear();
            _seenSeqs.Add(key);
            bool required = HuntingRabbitStow.RequiredCargo((int)_huntSlots[0], missionHorse, partyRabbit);
            if (!HuntingRabbitStow.AllowTransfer(Visuals.Carrying, required)) return;
            int horse;
            if (msg.HorseId != 0 || missionHorse.HasValue)
            {
                horse = msg.HorseId != 0 ? ourPed(msg.HorseId) : StandInMount(me, myMount);
                if (!link.IAmHost || !missionMember || !HuntingRabbitStow.MatchesDestination(missionHorse, horse)
                    || !Peds.Exists(horse) || ENTITY.IS_ENTITY_DEAD(horse) || !PED._IS_THIS_MODEL_A_HORSE(ENTITY.GET_ENTITY_MODEL(horse))
                    || !Peds.Exists(real) || !ENTITY.IS_ENTITY_DEAD(real) || msg.Kind != HorseStowKind.Dead) return;
                if (!required || !fresh || !senderState.HasValue || !CarrierAvailable(senderState.Value)) return;
                _claims.Reset(thread, horse, party, checkpoint);
                if (!_claims.MayStow(from, msg.OwnerId, real, now)) return;
            }
            else if (huntingRabbit) horse = StandInMount(me, myMount);
            else horse = ResolveMyHorse(me, myMount, senderState);
            if (!Peds.Exists(horse))
            {
                CoopScript.Log($"horse stow: ignored {msg.Kind} {msg.Hash:X8} from {link.NameOf(from)} (no horse)");
                return;
            }
            if (senderState == null || !HorseStowMsg.WithinRange(senderState.Value.Position, CoopScript.ToNet(Peds.Position(horse))))
            {
                CoopScript.Log($"horse stow: ignored {msg.Kind} {msg.Hash:X8} from {link.NameOf(from)} (too far from our horse: "
                                 + (senderState == null ? "no state from them yet" : $"{Vec3.Distance(senderState.Value.Position, CoopScript.ToNet(Peds.Position(horse))):0} m") + ")");
                return;
            }
            if (_pending.Count >= MaxPending) return;
            var item = new PendingStow
            {
                Name = link.NameOf(from),
                Horse = horse,
                Hash = msg.Hash,
                Kind = msg.Kind,
                RequiredCargo = required,
                MissionGuest = required ? from : (byte)0, Thread = thread, Party = party, Checkpoint = checkpoint,
                SinceMs = now,
            };
            if (msg.OwnerId != 0)
            {
                string why = RealRefused(real, msg.Hash, horse);
                if (why != null)
                {
                    CoopScript.Log($"horse stow: ignored {item.Name}'s stow of {msg.OwnerId}: {why}");
                    return;
                }
                if (_pending.Any(p => p.Real && p.Entity == real) || Carries(horse, real)) return;
                item.Entity = real;
                item.Real = true;
                item.OwnerId = msg.OwnerId;
                ENTITY.SET_ENTITY_COORDS(real, Peds.Position(horse) + new Vector3(0f, 0f, 0.5f), false, false, false, false);
                ENTITY.SET_ENTITY_NO_COLLISION_ENTITY(real, horse, false);
                CoopScript.Log($"horse stow: {item.Name} stowed their copy of our {msg.Hash:X8} (id {msg.OwnerId}): the real one goes on our horse");
            }
            _pending.Add(item);
        }

        public void OnRoster(HashSet<byte> ids)
        {
            _claims.KeepRoster(ids);
            _pending.RemoveAll(p => p.MissionGuest != 0 && !ids.Contains(p.MissionGuest));
            if (ids.Count <= 1) PublishedMount = 0;
            foreach (byte id in _gates.Keys.Where(k => !ids.Contains(k)).ToList())
                _gates.Remove(id);
        }

        // Why our own NPC can't be the one that goes on our horse (null: it can).
        static string RealRefused(int ped, uint model, int horse)
        {
            if (ped == 0 || !ENTITY.DOES_ENTITY_EXIST(ped)) return "we don't have it any more";
            if (ENTITY.GET_ENTITY_MODEL(ped) != model) return "another model under that id now";
            if (!ENTITY.IS_ENTITY_A_PED(ped)) return "not a ped";
            if (!ENTITY.IS_ENTITY_DEAD(ped) && !PED.IS_PED_HOGTIED(ped)) return "alive and free here";
            if (ped == PLAYER.PLAYER_PED_ID() || ped == horse) return "that's us";
            int carrier = PED._GET_CARRIER_AS_PED(ped);
            if (carrier == 0) carrier = PED._GET_CARRIER_AS_MOUNT(ped);
            if (carrier != 0 && carrier != horse) return "someone here carries it";
            if (Vector3.Distance(Peds.Position(ped), Peds.Position(horse)) > 150f) return "too far from our horse";
            return null;
        }

        public void Tick(ServerLink link, Dictionary<byte, Puppet> puppets, long now, Func<byte, int, bool, ushort> copyOf,
                         Func<ushort, byte?> carrierOf, bool followHost)
        {
            if (now - _lastScanMs >= ScanEveryMs)
            {
                _lastScanMs = now;
                bool canStow = link.Roster.Count > 1 && !MissionProbe.InMissionScene && !Cutscenes.Playing;
                if (canStow && Visuals.Carrying)
                    ScanPartnerHorses(link, puppets, copyOf, carrierOf, now);
                else if (!Visuals.Carrying)
                {
                    _sentEntities.Clear();
                    _sentPelts.Clear();
                }
                int waitingHorse = puppets.TryGetValue(link.HostId, out var host) && host.HasWaitingHorse ? host.HorseHandle : 0;
                if (canStow && followHost && !link.IAmHost && link.HostId != 0)
                    ScanGuestRabbit(link, copyOf, carrierOf, waitingHorse, now);
                else
                    _pickup = default;
                int cargoHorse = 0;
                if (_pickup.Handle != 0 && waitingHorse != 0 && _pickup.MayStow(link.MyId, carrierOf(_pickup.RabbitId))
                    && _pickup.CanUseWaitingHorse(link.HostId, Vector3.Distance(Peds.Position(_pickup.Handle), Peds.Position(waitingHorse))))
                    cargoHorse = waitingHorse;
                WaitingHorses.SetCargoTarget(cargoHorse);
                TickPending(now);
            }
        }

        internal void CaptureMissionCarry(ref PlayerState state, int me, ServerLink link,
                                          Func<byte, int, bool, ushort> copyOf, Func<ushort, byte?> carrierOf)
        {
            if ((state.Flags & (StateFlags.Dead | StateFlags.Downed)) != 0) return;
            int held = PED._GET_FIRST_ENTITY_PED_IS_CARRYING(me);
            if (_deniedPickup.Handle != held || _deniedPickup.Owner != link.HostId) _deniedPickup = default;
            if (!Peds.Exists(held) || !ENTITY.IS_ENTITY_A_PED(held) || !ENTITY.IS_ENTITY_DEAD(held)
                || ENTITY.GET_ENTITY_MODEL(held) != HuntingRabbitStow.RabbitModel || PED._GET_CARRIER_AS_PED(held) != me) return;
            ushort id = copyOf(link.HostId, held, false);
            if (id == 0) return;
            byte? carrier = carrierOf(id);
            if (carrier.HasValue && carrier != 0 && carrier != link.MyId)
                _deniedPickup = new GuestRabbitPickup { Handle = held, Owner = link.HostId, RabbitId = id };
            if (carrier.HasValue && (carrier == link.MyId || (carrier == 0 && _deniedPickup.RabbitId != id)))
            {
                state.CarryOwner = link.HostId;
                state.CarriedEntityId = id;
            }
            else if (carrier.HasValue)
            {
                // Avoid a second cosmetic rabbit while the losing guest sets down the actual mirror.
                state.Carrying = 0;
                state.CarryKind = Carry.Nothing;
            }
        }

        // A host already on foot can have a world copy of the mission horse without a puppet horse.
        // Track what the local player physically picked up. Only a native cargo attachment finishes the transfer.
        void ScanGuestRabbit(ServerLink link, Func<byte, int, bool, ushort> copyOf, Func<ushort, byte?> carrierOf,
                             int waitingHorse, long now)
        {
            byte host = link.HostId;
            int me = PLAYER.PLAYER_PED_ID();
            int held = PED._GET_FIRST_ENTITY_PED_IS_CARRYING(me);
            if (held != 0)
            {
                var previous = _pickup;
                _pickup = default;
                if (Peds.Exists(held) && ENTITY.GET_ENTITY_MODEL(held) == HuntingRabbitStow.RabbitModel
                    && ENTITY.IS_ENTITY_DEAD(held) && !Carrying.Copies.Contains(held))
                {
                    ushort id = copyOf(host, held, Visuals.Carrying);
                    if (id != 0)
                    {
                        _pickup = new GuestRabbitPickup { Owner = host, RabbitId = id, Handle = held, HeldAt = now,
                            RequiresAward = carrierOf(id).HasValue || (previous.Handle == held && previous.Owner == host
                                           && previous.RabbitId == id && previous.RequiresAward) };
                        // A rejected stand-in stow has no host cargo echo. Re-arm it only after this player
                        // physically takes the exact story rabbit back out of the old horse's inventory.
                        if (_sentEntities.TryGetValue(held, out var sent) && sent.Model == HuntingRabbitStow.RabbitModel
                            && copyOf(host, held, false) == id && Peds.Exists(sent.Horse)
                            && _pickup.TookBackFromHorse(sent.Recipient, sent.OwnerId, me, PED._GET_CARRIER_AS_PED(held), Carries(sent.Horse, held)))
                            _sentEntities.Remove(held);
                    }
                }
                return;
            }
            int rabbit = _pickup.Handle;
            if (rabbit == 0) return;
            if (!_pickup.StillOwns(host, copyOf(host, rabbit, Visuals.Carrying), now) || !Peds.Exists(rabbit)
                || ENTITY.GET_ENTITY_MODEL(rabbit) != HuntingRabbitStow.RabbitModel || !ENTITY.IS_ENTITY_DEAD(rabbit)
                || _sentEntities.ContainsKey(rabbit))
            {
                _pickup = default;
                return;
            }
            int horse = PED._GET_CARRIER_AS_MOUNT(rabbit);
            if (horse == 0) horse = ENTITY.GET_ENTITY_ATTACHED_TO(rabbit);
            if (!Peds.Exists(horse) || horse == me) return;
            if (!ENTITY.IS_ENTITY_A_PED(horse) || !PED._IS_THIS_MODEL_A_HORSE(ENTITY.GET_ENTITY_MODEL(horse))) { _pickup = default; return; }
            // The ordinary scan already sends waiting-horse cargo with visuals on. With it off,
            // this native pickup can still finish on the waiting horse (wire id zero) or an identified world horse.
            if (!GuestRabbitPickup.TryHorseId(horse, waitingHorse, copyOf(host, horse, true), Visuals.Carrying, out var horseId))
            {
                // The ordinary scanner runs first. If the attachment beat the host's award,
                // retain its pickup witness until that scanner sees the award or the witness expires.
                if (horse != waitingHorse || !Visuals.Carrying) _pickup = default;
                return;
            }
            if (!Carries(horse, rabbit) || !_pickup.MayStow(link.MyId, carrierOf(_pickup.RabbitId))) return;
            Send(link, host, HuntingRabbitStow.RabbitModel, HorseStowKind.Dead, _pickup.RabbitId, horseId);
            CoopScript.Log($"horse stow: our player put {host}'s rabbit {_pickup.RabbitId} on their horse (world id {horseId})");
            _pickup = default;
        }

        void ScanPartnerHorses(ServerLink link, Dictionary<byte, Puppet> puppets, Func<byte, int, bool, ushort> copyOf,
                               Func<ushort, byte?> carrierOf, long now)
        {
            PruneSent();
            foreach (var kv in puppets)
            {
                byte partnerId = kv.Key;
                var puppet = kv.Value;
                int horse = puppet.HorseHandle;
                if (horse == 0 || !Peds.Exists(horse)) continue;

                // 1. Entities (carcasses, bodies, hogtied NPCs, large pelts) stowed on the partner's horse.
                if (PED.IS_PED_CARRYING_SOMETHING(horse))
                {
                    int set = ItemSets.Get(ItemSets.HorseStow);
                    try
                    {
                        PED.FIND_ALL_ATTACHED_CARRIABLE_ENTITIES(horse, set);
                        int n = Math.Min(ITEMSET.GET_ITEMSET_SIZE(set), 8);
                        for (int i = 0; i < n; i++)
                        {
                            int e = MISC._GET_ENTITY_FROM_ITEM(ITEMSET.GET_INDEXED_ITEM_IN_ITEMSET(i, set));
                            if (e == 0 || !ENTITY.DOES_ENTITY_EXIST(e) || Carrying.Copies.Contains(e) || _sentEntities.ContainsKey(e)) continue;
                            uint model = ENTITY.GET_ENTITY_MODEL(e);
                            if (model == 0) continue;
                            HorseStowKind kind = ENTITY.IS_ENTITY_A_PED(e)
                                ? (!ENTITY.IS_ENTITY_DEAD(e) && PED.IS_PED_HOGTIED(e) ? HorseStowKind.Hogtied : HorseStowKind.Dead)
                                : HorseStowKind.Object;
                            ushort ownerId = kind == HorseStowKind.Object ? (ushort)0 : copyOf?.Invoke(partnerId, e, true) ?? 0;
                            if (!link.IAmHost && kind == HorseStowKind.Dead && model == HuntingRabbitStow.RabbitModel)
                            {
                                ushort target = copyOf(link.HostId, e, false);
                                byte? carrier = target != 0 ? carrierOf(target) : null;
                                if ((carrier.HasValue || (_pickup.Handle == e && _pickup.RequiresAward))
                                    && (partnerId != link.HostId || _pickup.Handle != e || !_pickup.StillOwns(partnerId, target, now)
                                        || !_pickup.MayStow(link.MyId, carrier))) continue;
                            }
                            Send(link, partnerId, model, kind, ownerId);
                            _sentEntities[e] = new SentEntity { Horse = horse, Model = model, Recipient = partnerId, OwnerId = ownerId };
                            CoopScript.Log($"horse stow: sent {kind} {model:X8} put on {link.NameOf(partnerId)}'s horse"
                                           + (ownerId != 0 ? $" (their own, id {ownerId})" : ""));
                        }
                    }
                    finally { ItemSets.Done(set); }
                }

                // 2. Small and medium pelts stowed on the partner's horse (item hashes, up to 3 slots).
                for (int i = 0; i < 3; i++)
                {
                    uint pelt = (uint)PED._GET_PELT_FROM_HORSE(horse, i);
                    if (pelt == 0 || pelt == puppet.Carried.ShownPelt) continue;
                    if (_sentPelts.TryGetValue(horse, out var seen) && seen.Contains(pelt)) continue;
                    if (seen == null) _sentPelts[horse] = seen = new HashSet<uint>();
                    seen.Add(pelt);
                    Send(link, partnerId, pelt, HorseStowKind.Pelt);
                    CoopScript.Log($"horse stow: sent pelt {pelt:X8} put on {link.NameOf(partnerId)}'s horse");
                }
            }
        }

        void Send(ServerLink link, byte to, uint hash, HorseStowKind kind, ushort ownerId = 0, ushort horseId = 0)
        {
            string line = HorseStowMsg.Write(++_seq, hash, kind, ownerId, horseId);
            link.SendNotice(to, NoticeKind.HorseStow, line);
            link.SendNotice(to, NoticeKind.HorseStow, line);
        }

        void TickPending(long now)
        {
            for (int i = _pending.Count - 1; i >= 0; i--)
            {
                var item = _pending[i];
                if (item.MissionGuest != 0 && !CurrentTransfer(item))
                {
                    _pending.RemoveAt(i);
                    continue;
                }
                if (!HuntingRabbitStow.AllowTransfer(Visuals.Carrying, item.RequiredCargo) || !Peds.Exists(item.Horse))
                {
                    AbortPending(item);
                    _pending.RemoveAt(i);
                    continue;
                }
                if (item.Kind == HorseStowKind.Pelt)
                {
                    bool valid = ITEMDATABASE._ITEMDATABASE_IS_KEY_VALID(item.Hash, 0);
                    bool isPelt = valid && INVENTORY._INVENTORY_GET_INVENTORY_ITEM_IS_ANIMAL_PELT(item.Hash);
                    if (isPelt)
                    {
                        PED._SET_PELT_FOR_HORSE(item.Horse, (int)item.Hash);
                        CoopScript.Log($"horse stow: {item.Name} put pelt {item.Hash:X8} on our horse");
                        CoopScript.Say($"Co-op: {item.Name} stowed a pelt on your horse");
                    }
                    else CoopScript.Log($"horse stow: ignored invalid pelt {item.Hash:X8} from {item.Name} (valid={valid}, isPelt={isPelt})");
                    _pending.RemoveAt(i);
                    continue;
                }

                if (item.Entity == 0)
                {
                    if (!TrySpawnPending(item, now))
                    {
                        if (item.Entity == 0 && !item.Requested) _pending.RemoveAt(i);
                    }
                    continue;
                }

                if (!ENTITY.DOES_ENTITY_EXIST(item.Entity)) { _pending.RemoveAt(i); continue; }
                if (item.Real && ENTITY.GET_ENTITY_MODEL(item.Entity) != item.Hash) { _pending.RemoveAt(i); continue; }
                if (item.Real ? Carries(item.Horse, item.Entity)
                    : ENTITY.IS_ENTITY_ATTACHED_TO_ENTITY(item.Entity, item.Horse) || PED._GET_CARRIER_AS_PED(item.Entity) == item.Horse)
                {
                    ENTITY.SET_ENTITY_VISIBLE(item.Entity, true);
                    CoopScript.Log($"horse stow: {item.Name} put {item.Kind} {item.Hash:X8} on our horse" + (item.Real ? $" (our own, id {item.OwnerId})" : ""));
                    CoopScript.Say($"Co-op: {item.Name} put something on your horse");
                    _pending.RemoveAt(i);
                    continue;
                }
                int state = ENTITY.GET_CARRIABLE_ENTITY_STATE(item.Entity);
                uint config = ENTITY._GET_OPTIMAL_CARRY_CONFIG(item.Entity, 0);
                if (config == 0) config = ENTITY._GET_ENTITY_CARRY_CONFIG(item.Entity);
                if (item.AskedSlot == 0)
                {
                    // Wait until a dead/hogtied ped finishes transitioning into the carriable state before asking the horse to take it.
                    if (config != 0 && (item.Kind == HorseStowKind.Object || state >= 3 || now - item.SinceMs >= 1500))
                    {
                        item.AskedSlot = 1;
                        item.AskedMs = now;
                        TASK.TASK_CARRIABLE(item.Entity, config, item.Horse, item.Hash == HuntingRabbitStow.RabbitModel ? 5 : 0, 0);
                        continue;
                    }
                    if (now - item.SinceMs < TakeMs) continue;
                }
                else if (item.AskedSlot == 1 && now - item.AskedMs >= 750)
                {
                    item.AskedSlot = 2;
                    item.AskedMs = now;
                    if (config != 0) TASK.TASK_CARRIABLE(item.Entity, config, item.Horse, item.Hash == HuntingRabbitStow.RabbitModel ? 6 : 7, 0);
                    continue;
                }
                else if (now - item.SinceMs < TakeMs) continue;

                if (item.Real)
                {
                    CoopScript.Log($"horse stow: horse did not accept {item.OwnerId} from {item.Name} (state {state}, config {config:X8})");
                    CoopScript.Say($"Co-op: the horse couldn't take {item.Name}'s load");
                    _pending.RemoveAt(i);
                    continue;
                }
                PinOnHorse(item.Entity, item.Horse);
                CoopScript.Log($"horse stow: {item.Name} put {item.Kind} {item.Hash:X8} on our horse (pinned; state={state}, cfg={config:X8})");
                CoopScript.Say($"Co-op: {item.Name} put something on your horse");
                _pending.RemoveAt(i);
            }
        }

        // The mission enumerates the horse's carriables. A generic bone attachment alone does not appear here.
        internal static bool Carries(int horse, int entity)
        {
            if (!PED.IS_PED_CARRYING_SOMETHING(horse)) return false;
            int set = ItemSets.Get(ItemSets.HorseStow);
            try
            {
                PED.FIND_ALL_ATTACHED_CARRIABLE_ENTITIES(horse, set);
                for (int i = 0, count = ITEMSET.GET_ITEMSET_SIZE(set); i < count; i++)
                    if (MISC._GET_ENTITY_FROM_ITEM(ITEMSET.GET_INDEXED_ITEM_IN_ITEMSET(i, set)) == entity) return true;
                return false;
            }
            finally { ItemSets.Done(set); }
        }

        bool TrySpawnPending(PendingStow item, long now)
        {
            uint m = item.Hash;
            if (!new Model(m).IsInCdImage)
            {
                CoopScript.Log($"horse stow: {m:X8} is not a valid model; ignored");
                return false;
            }
            bool ped = STREAMING.IS_MODEL_A_PED(m);
            if (!ped && STREAMING.IS_MODEL_A_VEHICLE(m))
            {
                CoopScript.Log($"horse stow: {m:X8} is a vehicle; ignored");
                return false;
            }
            if (!STREAMING.HAS_MODEL_LOADED(m))
            {
                STREAMING.REQUEST_MODEL(m, false);
                item.Requested = true;
                if (now - item.SinceMs > LoadMs)
                {
                    STREAMING.SET_MODEL_AS_NO_LONGER_NEEDED(m);
                    item.Requested = false;
                    CoopScript.Log($"horse stow: model {m:X8} didn't load in 10 s");
                }
                return false;
            }
            if (!ped)
            {
                if (!ENTITY._IS_CARRIABLE_MODEL(m))
                {
                    STREAMING.SET_MODEL_AS_NO_LONGER_NEEDED(m);
                    item.Requested = false;
                    CoopScript.Log($"horse stow: {m:X8} is not a carriable model; ignored");
                    return false;
                }
                var x = Carrying.ExtentOf(m);
                if (Math.Max(x.X, Math.Max(x.Y, x.Z)) > 4f)
                {
                    STREAMING.SET_MODEL_AS_NO_LONGER_NEEDED(m);
                    item.Requested = false;
                    CoopScript.Log($"horse stow: {m:X8} is too big; ignored");
                    return false;
                }
            }
            var at = Peds.Position(item.Horse);
            int e = ped ? Peds.Spawn(m, at, 0f) : OBJECT.CREATE_OBJECT(m, at, false, false, true, false, true);
            if (!ped) STREAMING.SET_MODEL_AS_NO_LONGER_NEEDED(m);
            item.Requested = false;
            if (e == 0) { CoopScript.Log($"horse stow: couldn't spawn {m:X8}"); return false; }
            ENTITY.SET_ENTITY_VISIBLE(e, false);
            if (ped)
            {
                if (item.Kind == HorseStowKind.Hogtied)
                    TASK.TASK_KNOCKED_OUT_AND_HOGTIED(e, 0f, 1);
                else
                {
                    AUDIO.DISABLE_PED_PAIN_AUDIO(e, true);
                    ENTITY.SET_ENTITY_HEALTH(e, 0, 0);
                }
            }
            else
            {
                ENTITY.SET_ENTITY_AS_MISSION_ENTITY(e, true, true);
                TASK._MAKE_OBJECT_CARRIABLE(e);
            }
            ENTITY.SET_ENTITY_NO_COLLISION_ENTITY(e, item.Horse, false);
            item.Entity = e;
            item.SinceMs = now;
            return true;
        }

        static void PinOnHorse(int entity, int horse)
        {
            bool ped = ENTITY.IS_ENTITY_A_PED(entity), human = ped && PED.IS_PED_HUMAN(entity);
            float roll = human ? 90f : 0f, yaw = ped && !human ? 90f : 0f;
            ENTITY.ATTACH_ENTITY_TO_ENTITY(entity, horse, 0, 0f, -0.55f, 0.85f, 0f, roll, yaw, false, false, false, ped, 2, true, false, false);
            ENTITY.SET_ENTITY_COLLISION(entity, false, false);
            ENTITY.SET_ENTITY_VISIBLE(entity, true);
        }

        // The horse they stowed on: the one we ride, else of our horses (last ridden, owned, the game's active one) the
        // nearest to them. The last ridden alone can be another horse far off (a mission's, a stolen one).
        static int ResolveMyHorse(int me, int myMount, PlayerState? sender = null)
        {
            if (myMount != 0 && Peds.Exists(myMount)) return myMount;
            var mine = new[] { PED._GET_LAST_MOUNT(me), PLAYER.GET_MOUNT_OWNED_BY_PLAYER(PLAYER.PLAYER_ID()), Game.Player.ActiveHorse?.Handle ?? 0 }
                .Where(h => h != 0 && Peds.Exists(h)).Distinct().ToList();
            if (mine.Count == 0) return 0;
            if (sender == null) return mine[0];
            var at = sender.Value.Position;
            return mine.OrderBy(h => Vec3.Distance(at, CoopScript.ToNet(Peds.Position(h)))).First();
        }

        static void PruneSent()
        {
            foreach (var kv in _sentEntities.ToList())
                if (!ENTITY.DOES_ENTITY_EXIST(kv.Key) || !Peds.Exists(kv.Value.Horse))
                    _sentEntities.Remove(kv.Key);
            foreach (int h in _sentPelts.Keys.ToList())
                if (!Peds.Exists(h)) _sentPelts.Remove(h);
        }

        static void AbortPending(PendingStow item)
        {
            if (item.Requested) STREAMING.SET_MODEL_AS_NO_LONGER_NEEDED(item.Hash);
            if (item.Entity != 0 && !item.Real && ENTITY.DOES_ENTITY_EXIST(item.Entity)) Peds.Delete(item.Entity);
        }

        public void Clear()
        {
            _deniedPickup = default;
            _claims.Clear();
            _claimWorld = null;
            PublishedMount = 0;
            foreach (var item in _pending) AbortPending(item);
            _pending.Clear();
            _pickup = default;
            WaitingHorses.SetCargoTarget(0);
            _sentEntities.Clear();
            _sentPelts.Clear();
            _gates.Clear();
            _seenSeqs.Clear();
        }
    }
}
