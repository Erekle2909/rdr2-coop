using System.Collections.Generic;

namespace RDR2Coop.Net
{
    // The host owns the real carcass. Only a fresh pickup beside that same body can start a claim.
    // A losing guest must put their mirror down before another pickup can compete for it.
    public sealed class MissionCarryClaims
    {
        public const int FreshMs = 1000, HandoffMs = 2500;
        public const float PickupRange = 4f;
        sealed class Lease { public byte Peer; public int Handle; public long Heard; }
        sealed class Peer { public uint Seq; public ushort LastId, GrantedId; public bool ReportedIdentity; }
        readonly Dictionary<byte, Peer> _peers = new Dictionary<byte, Peer>();
        readonly Dictionary<ushort, Lease> _leases = new Dictionary<ushort, Lease>();
        int _thread, _horse;
        uint _party, _checkpoint;

        public void Reset(int thread, int horse, uint party, uint checkpointSerial)
        {
            if (_thread == thread && _horse == horse && _party == party && _checkpoint == checkpointSerial) return;
            _leases.Clear();
            _thread = thread; _horse = horse; _party = party; _checkpoint = checkpointSerial;
        }

        public byte Claimant(ushort id, int handle, long now)
        {
            if (!_leases.TryGetValue(id, out var lease)) return 0;
            if (now >= lease.Heard && now - lease.Heard <= HandoffMs) return lease.Handle == handle ? lease.Peer : (byte)0;
            _leases.Remove(id);
            return 0;
        }

        public void Observe(byte guest, uint sequence, ushort id, int handle, bool valid, bool inPickupRange, long receivedAt, long now)
        {
            if (guest == 0 || guest == Protocol.Broadcast || now < receivedAt || now - receivedAt > FreshMs) return;
            if (!_peers.TryGetValue(guest, out var peer)) _peers[guest] = peer = new Peer();
            else if (unchecked((int)(sequence - peer.Seq)) <= 0) return;
            peer.Seq = sequence;
            if (id == 0)
            {
                peer.LastId = 0;
                return; // the final unloaded state and the horse receipt can arrive in either order
            }
            peer.ReportedIdentity = true;
            if (peer.GrantedId != id && _leases.TryGetValue(peer.GrantedId, out var old) && old.Peer == guest)
                _leases.Remove(peer.GrantedId);
            if (_thread <= 0 || _horse == 0 || _party == 0 || !valid || handle == 0) return;
            // The guest can lift a freshly killed animal before hunting1 switches to its
            // pickup objective. Consume the pickup edge only when that body is eligible.
            ushort previous = peer.LastId;
            peer.LastId = id;
            byte holder = Claimant(id, handle, now);
            if (holder == guest) _leases[id].Heard = receivedAt;
            else if (holder == 0 && previous != id && inPickupRange)
            {
                _leases[id] = new Lease { Peer = guest, Handle = handle, Heard = receivedAt };
                peer.GrantedId = id;
            }
        }

        public bool MayStow(byte guest, ushort id, int handle, long now)
        {
            if (guest == 0 || id == 0 || handle == 0 || _thread <= 0 || _horse == 0 || _party == 0) return false;
            byte holder = Claimant(id, handle, now);
            if (_leases.TryGetValue(id, out var lease) && lease.Handle != handle) return false;
            return holder == guest || (holder == 0 && (!_peers.TryGetValue(guest, out var peer) || !peer.ReportedIdentity));
        }

        public void Forget(ushort id, int handle)
        {
            if (_leases.TryGetValue(id, out var lease) && lease.Handle == handle) _leases.Remove(id);
        }

        public void Drop(byte guest)
        {
            if (!_peers.Remove(guest)) return;
            RemoveClaims(guest);
        }

        public void Invalidate(byte guest)
        {
            if (_peers.ContainsKey(guest)) RemoveClaims(guest);
        }

        void RemoveClaims(byte guest)
        {
            if (_leases.Count == 0) return;
            var remove = new List<ushort>();
            foreach (var entry in _leases) if (entry.Value.Peer == guest) remove.Add(entry.Key);
            foreach (var id in remove) _leases.Remove(id);
        }

        public void KeepRoster(ISet<byte> roster)
        {
            var departed = new List<byte>();
            foreach (byte guest in _peers.Keys) if (!roster.Contains(guest)) departed.Add(guest);
            foreach (byte guest in departed) Drop(guest);
        }

        public void Clear()
        {
            _leases.Clear(); _peers.Clear();
            _thread = _horse = 0; _party = _checkpoint = 0;
        }
    }
}
