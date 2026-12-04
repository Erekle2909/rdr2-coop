using System.Collections.Generic;
using System.Linq;
using RDR2.Native;
using RDR2Coop.Net;

namespace RDR2Coop.Mod
{
    sealed partial class HorseStow
    {
        readonly MissionCarryClaims _claims = new MissionCarryClaims();
        OwnedWorld _claimWorld;
        IReadOnlyCollection<byte> _claimMembers;
        uint _claimParty, _claimCheckpoint;

        internal void UpdateHostClaims(OwnedWorld world, uint party, uint checkpoint, IReadOnlyCollection<byte> members)
        {
            _claimWorld = world; _claimParty = party; _claimCheckpoint = checkpoint; _claimMembers = members;
            _claims.Reset(world.RabbitThread, world.RabbitHorse, party, checkpoint);
        }

        static bool CarrierAvailable(PlayerState sender) =>
            (sender.Flags & (StateFlags.Dead | StateFlags.Downed | StateFlags.InCutscene | StateFlags.ScreenFaded)) == 0;

        static bool NativelyHeld(int body) => PED._GET_CARRIER_AS_PED(body) != 0
            || PED._GET_CARRIER_AS_MOUNT(body) != 0 || ENTITY.IS_ENTITY_ATTACHED(body);

        internal void ObserveHostPickup(byte guest, PlayerState state, long receivedAt, long now, byte owner, OwnedWorld world, bool member)
        {
            if (!member) { _claims.Drop(guest); return; }
            if (!CarrierAvailable(state)) { _claims.Invalidate(guest); return; }
            ushort id = state.CarryOwner == owner ? state.CarriedEntityId : (ushort)0;
            int body = id == 0 ? 0 : world.PedOf(id);
            bool valid = world.CurrentMissionRabbit(body) && Peds.Exists(body) && ENTITY.IS_ENTITY_DEAD(body)
                && ENTITY.GET_ENTITY_MODEL(body) == HuntingRabbitStow.RabbitModel;
            if (valid && (NativelyHeld(body) || _pending.Any(p => p.MissionGuest != 0 && p.Entity == body)))
            {
                _claims.Forget(id, body);
                valid = false;
            }
            bool nearby = valid && Vec3.Distance(state.Position, CoopScript.ToNet(Peds.Position(body))) <= MissionCarryClaims.PickupRange;
            _claims.Observe(guest, state.Seq, id, body, valid, nearby, receivedAt, now);
        }

        internal byte PublishedClaimant(ushort id, int body, byte host, long now)
        {
            if (NativelyHeld(body))
            {
                _claims.Forget(id, body);
                return host;
            }
            var pending = _pending.FirstOrDefault(p => p.MissionGuest != 0 && p.OwnerId == id && p.Entity == body && CurrentTransfer(p));
            if (pending != null) return pending.MissionGuest;
            byte winner = _claims.Claimant(id, body, now);
            if (winner != 0 && (_claimMembers == null || !_claimMembers.Contains(winner)))
            {
                _claims.Drop(winner);
                return 0;
            }
            return winner;
        }

        bool CurrentTransfer(PendingStow item) =>
            _claimWorld != null && _claimMembers.Contains(item.MissionGuest) && item.Party == _claimParty && item.Checkpoint == _claimCheckpoint
            && item.Thread == _claimWorld.RabbitThread && item.Horse == _claimWorld.RabbitHorse
            && _claimWorld.CurrentMissionRabbit(item.Entity) && _claimWorld.PedOf(item.OwnerId) == item.Entity
            && Peds.Exists(item.Entity) && ENTITY.GET_ENTITY_MODEL(item.Entity) == item.Hash && ENTITY.IS_ENTITY_DEAD(item.Entity)
            && Peds.Exists(item.Horse) && TransferringTo(item.Entity, item.Horse);

        // A native animation can report the mount before its carriable inventory lists the body.
        static bool TransferringTo(int entity, int horse)
        {
            int ped = PED._GET_CARRIER_AS_PED(entity), mount = PED._GET_CARRIER_AS_MOUNT(entity);
            int attached = ENTITY.GET_ENTITY_ATTACHED_TO(entity);
            return (ped == 0 || ped == horse) && (mount == 0 || mount == horse) && (attached == 0 || attached == horse);
        }
    }
}
