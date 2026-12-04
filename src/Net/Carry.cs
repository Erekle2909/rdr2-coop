// What a partner carries, as their game sends it (0.8.0, [Visuals] Carrying): PlayerState.Carrying is
// the model (for a pelt stowed on a horse, the pelt's item hash) and CarryKind says where it is.
// These rules decide where our copy of it goes; pure, so they're tested without the game.
using System.Collections.Generic;
using System.Globalization;

namespace RDR2Coop.Net
{
    public enum HorseStowKind : byte { Pelt = 1, Dead = 2, Hogtied = 3, Object = 4 }

    // Sent directly to a horse's owner when a partner stows a pelt, carcass, or NPC on their
    // horse ("stow <seq> <hashHex> <kind>[ <ownerId>[ <horseId>]]"). ownerId: when the thing stowed is the
    // sender's copy of one of the horse owner's own NPCs or animals, that NPC's id in the owner's world, so
    // the owner puts the real one on the horse (a story mission checks its own carcass: hunting1's rabbit),
    // not a new one. Pure .NET so it can be unit-tested.
    public struct HorseStowMsg
    {
        public uint Seq;
        public uint Hash;
        public HorseStowKind Kind;
        public ushort OwnerId;   // 0: not one of the owner's own
        public ushort HorseId;   // set only when the guest stowed a mission rabbit on a world copy of the horse

        public const float MaxFromHorse = 25f;   // sender must be near the recipient's horse

        public static string Write(uint seq, uint hash, HorseStowKind kind, ushort ownerId = 0) =>
            Write(seq, hash, kind, ownerId, 0);

        public static string Write(uint seq, uint hash, HorseStowKind kind, ushort ownerId, ushort horseId)
        {
            string line = string.Format(CultureInfo.InvariantCulture, "stow {0} {1:X8} {2}", seq, hash, (byte)kind);
            if (ownerId != 0 || horseId != 0) line += " " + ownerId.ToString(CultureInfo.InvariantCulture);
            if (horseId != 0) line += " " + horseId.ToString(CultureInfo.InvariantCulture);
            return line;
        }

        public static bool Read(string text, out HorseStowMsg msg)
        {
            msg = default(HorseStowMsg);
            var f = (text ?? "").Trim().Split(' ');
            if (f.Length < 4 || f.Length > 6 || f[0] != "stow") return false;
            if (!uint.TryParse(f[1], NumberStyles.None, CultureInfo.InvariantCulture, out uint seq) || seq == 0) return false;
            if (!uint.TryParse(f[2], NumberStyles.HexNumber, CultureInfo.InvariantCulture, out uint hash) || hash == 0) return false;
            if (!byte.TryParse(f[3], NumberStyles.None, CultureInfo.InvariantCulture, out byte k)) return false;
            if (k < (byte)HorseStowKind.Pelt || k > (byte)HorseStowKind.Object) return false;
            ushort ownerId = 0, horseId = 0;
            if (f.Length >= 5 && (!ushort.TryParse(f[4], NumberStyles.None, CultureInfo.InvariantCulture, out ownerId) || ownerId == 0)) return false;
            if (ownerId != 0 && k != (byte)HorseStowKind.Dead && k != (byte)HorseStowKind.Hogtied) return false;
            if (f.Length == 6 && (!ushort.TryParse(f[5], NumberStyles.None, CultureInfo.InvariantCulture, out horseId)
                || horseId == 0 || horseId == ownerId || hash != HuntingRabbitStow.RabbitModel || k != (byte)HorseStowKind.Dead)) return false;
            msg = new HorseStowMsg { Seq = seq, Hash = hash, Kind = (HorseStowKind)k, OwnerId = ownerId, HorseId = horseId };
            return true;
        }

        public static bool WithinRange(Vec3 senderPos, Vec3 horsePos) =>
            Vec3.Distance(senderPos, horsePos) <= MaxFromHorse;
    }

    public static class HuntingRabbitStow
    {
        public const uint RabbitModel = 0xDFB55C81; // A_C_Rabbit_01
        // hunting1's rabbit objective state, its array length, three handles (24 slots per entry), then its horse.
        public const int FirstSlot = 78, HorseSlot = 188;
        public const int RabbitCount = 3, RabbitStride = 24, RabbitSlots = 3 + (RabbitCount - 1) * RabbitStride;
        public static int RabbitAt(ulong[] slots, int index) => (int)slots[2 + RabbitStride * index];
        static bool ValidLayout(ulong[] slots) =>
            slots != null && slots.Length > HorseSlot - FirstSlot && slots[1] == RabbitCount;

        // Null for an unrelated entity or script layout. Zero for a known rabbit whose horse is unavailable.
        public static int? MissionHorse(ulong[] slots, int entity)
        {
            if (entity == 0 || !ValidLayout(slots)) return null;
            for (int i = 0; i < RabbitCount; i++)
                if (RabbitAt(slots, i) == entity) return (int)slots[HorseSlot - FirstSlot];
            return null;
        }

        // A five-field receipt can also describe an ordinary carcass. Without a current native
        // layout we cannot classify it during hunting1. A previously shared mission body must
        // still appear in the fresh read before it can move, even if the mission name flickers.
        public static bool TryClassifyRabbit(bool hunting, bool wasMissionRabbit, int thread, ulong[] slots, int entity, out int? horse)
        {
            horse = null;
            if (entity == 0) return false;
            if (!hunting) return !wasMissionRabbit;
            if (thread <= 0 || !ValidLayout(slots)) return false;
            horse = MissionHorse(slots, entity);
            return !wasMissionRabbit || horse.HasValue;
        }

        // A world horse has its own ID. Only the horse the guest actually used can receive the story carcass.
        public static bool MatchesDestination(int? scriptedHorse, int actualHorse) =>
            actualHorse != 0 && scriptedHorse == actualHorse;

        public static bool RequiredCargo(int phase, int? scriptedHorse, bool partyMember) =>
            partyMember && phase == 3 && scriptedHorse.GetValueOrDefault() != 0;

        public static bool AllowTransfer(bool carryingEnabled, bool missionRabbit) => carryingEnabled || missionRabbit;

        // The guest's stand-in stays where the owner dismounted. A nearby active/saddle horse can be a different animal.
        public static int StandInMount(int current, int lastRidden, int published)
        {
            int ridden = current != 0 ? current : lastRidden;
            return ridden == published ? ridden : 0;
        }
    }

    public struct GuestRabbitPickup
    {
        public byte Owner;
        public ushort RabbitId;
        public int Handle;
        public long HeldAt;
        public bool RequiresAward;

        public bool MayStow(byte myId, byte? carrier) =>
            carrier.HasValue ? myId != 0 && carrier == myId : !RequiresAward;

        // Time for the native animation to move the held carcass into the mount's cargo inventory.
        public bool StillOwns(byte owner, ushort currentRabbitId, long now) =>
            Handle != 0 && Owner == owner && owner != 0 && RabbitId != 0 && RabbitId == currentRabbitId
            && now >= HeldAt && now - HeldAt <= 5000;

        public bool CanUseWaitingHorse(byte horseOwner, float distance) =>
            Handle != 0 && RabbitId != 0 && Owner != 0 && Owner == horseOwner && distance >= 0 && distance <= 5f;

        public bool TookBackFromHorse(byte sentTo, ushort sentRabbit, int localPlayer, int nativeCarrier, bool stillOnHorse) =>
            Handle != 0 && Owner != 0 && Owner == sentTo && RabbitId != 0 && RabbitId == sentRabbit
            && localPlayer != 0 && nativeCarrier == localPlayer && !stillOnHorse;

        // The general horse scan already sends native attachments on the stand-in when carrying is enabled.
        public static bool TryHorseId(int horse, int waitingHorse, ushort worldId, bool generalScan, out ushort id)
        {
            id = horse == waitingHorse ? (ushort)0 : worldId;
            return horse != 0 && (horse == waitingHorse ? !generalScan : id != 0);
        }
    }

    public sealed class HuntingRabbitPins
    {
        readonly int[] _handles = new int[HuntingRabbitStow.RabbitCount];
        public IReadOnlyList<int> Handles => _handles;

        // hunting1 func_1316 waits for the kill in phases 1/2 and for the transfer in phase 3.
        // Its native threads can end or replace the rabbit handles on retry.
        public void Refresh(int thread, ulong[] slots)
        {
            bool active = thread > 0 && slots != null && slots.Length >= HuntingRabbitStow.RabbitSlots
                && slots[1] == HuntingRabbitStow.RabbitCount && slots[0] >= 1 && slots[0] <= 3;
            for (int i = 0; i < _handles.Length; i++)
                _handles[i] = active ? HuntingRabbitStow.RabbitAt(slots, i) : 0;
        }

        public bool Contains(int handle) =>
            handle != 0 && (_handles[0] == handle || _handles[1] == handle || _handles[2] == handle);
    }

    // The mount-wide carrying flag also blocks adding cargo. Only lock a stand-in
    // showing a replica, and release that lock for the guest's native stow.
    public sealed class HorseCargoPrompt
    {
        readonly System.Action<int, bool> _setBlocked;
        int _blockedHorse;

        public HorseCargoPrompt(System.Action<int, bool> setBlocked) { _setBlocked = setBlocked; }

        public void Update(int displayedOn, int stowingOn)
        {
            int next = displayedOn == stowingOn ? 0 : displayedOn;
            if (_blockedHorse == next) return;
            if (_blockedHorse != 0) _setBlocked(_blockedHorse, false);
            if (next != 0) _setBlocked(next, true);
            _blockedHorse = next;
        }
    }

    public static class Carry
    {
        public const byte Nothing = 0, Shoulder = 1, Horse = 2;   // CarryKind values

        // On the shoulder only on foot (not riding, behind a rider, in a vehicle, down or dead). A horse's load stays on
        // their horse, ridden or waiting for them ([Visuals] Horses); with no horse of theirs here it shows
        // nowhere. Players on 0.7.x send 0 and a bad packet anything at all: both mean nothing.
        public static byte Where(PlayerState s)
        {
            if (s.Carrying == 0) return Nothing;
            if (s.CarryKind == Horse) return Horse;
            bool onFoot = !s.Mounted && s.RidingWith == 0 && s.VehicleId == 0 && (s.Flags & (StateFlags.Downed | StateFlags.Dead)) == 0;
            return s.CarryKind == Shoulder && onFoot ? Shoulder : Nothing;
        }

        // Which of the things a horse carries is the biggest (by size); -1 when there are none.
        public static int Biggest(IList<float> sizes)
        {
            int best = -1;
            float most = 0f;
            for (int i = 0; i < sizes.Count; i++)
            {
                float v = float.IsNaN(sizes[i]) ? -1f : sizes[i];   // a bad size still counts, but loses
                if (best < 0 || v > most) { best = i; most = v; }
            }
            return best;
        }
    }
}
