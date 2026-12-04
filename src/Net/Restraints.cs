using System;
using System.Collections.Generic;
using System.Linq;

namespace RDR2Coop.Net
{
    public static class Restraints
    {
        public const float RopeReach = 15f, HandReach = 4f;
        public static bool IsAction(ActionKind kind) => kind == ActionKind.Lasso || kind == ActionKind.Unlasso || kind == ActionKind.Hogtie || kind == ActionKind.CutFree;
        public static bool WithinReach(ActionKind kind, float distance, bool holdsTarget = false)
        {
            if (!(distance >= 0) || float.IsInfinity(distance)) return false;
            if (kind == ActionKind.Unlasso && holdsTarget) return true; // a dragging rope can extend past throwing range
            return IsAction(kind) && distance <= (kind == ActionKind.Lasso || kind == ActionKind.Unlasso ? RopeReach : HandReach);
        }
    }

    // Action packets already have a per-sender sequence. Unlike damage, restraint transitions are ordered:
    // a delayed "lasso" must never reattach a rope after "unlasso". Other targets are independent.
    public sealed class RestraintOrder
    {
        readonly Dictionary<(byte, ushort), (uint seq, long at)> _latest = new Dictionary<(byte, ushort), (uint, long)>();
        public bool Accept(byte sender, GuestAction action, long now)
        {
            if (sender == 0 || action.EntityId == 0 || !Restraints.IsAction(action.Kind)) return false;
            var key = (sender, action.EntityId);
            if (_latest.TryGetValue(key, out var last) && unchecked((int)(action.Seq - last.seq)) <= 0) return false;
            if (_latest.Count >= 256 && !_latest.ContainsKey(key))
            {
                foreach (var stale in _latest.Where(x => now - x.Value.at > EntityIds.GraveMs).Select(x => x.Key).ToList()) _latest.Remove(stale);
                if (_latest.Count >= 256) return false;
            }
            _latest[key] = (action.Seq, now);
            return true;
        }
        public void Leave(byte sender) { foreach (var key in _latest.Keys.Where(k => k.Item1 == sender).ToList()) _latest.Remove(key); }
        public void Clear() { _latest.Clear(); }
    }

    [Flags]
    public enum TieStep { None = 0, Hold = 1, TieHere = 2, FreeHere = 4, RequestTie = 8, RequestFree = 16 }

    public enum RopePhase { Idle, Equip, Throw, Attached, TetherPending, Tethered }

    // A repeat of the same network request must neither restart the draw/throw nor extend its deadline.
    public sealed class RopeThrow
    {
        public int Target { get; private set; }
        public RopePhase Phase { get; private set; }
        long _until;

        public void Begin(int target, long now)
        {
            if (target == 0 || Target == target) return;
            Target = target; Phase = RopePhase.Equip; _until = now + 3500;
        }

        public bool ThrowExpired(long now) => Phase == RopePhase.Throw && now >= _until;
        public RopePhase Tick(bool ready, bool attached, long now, bool canTether = false, bool tethered = false)
        {
            if (Target == 0) return RopePhase.Idle;
            if (attached) return Phase = RopePhase.Attached;
            if (tethered && (Phase == RopePhase.TetherPending || Phase == RopePhase.Tethered)) return Phase = RopePhase.Tethered;
            if (ThrowExpired(now) && canTether) { Phase = RopePhase.TetherPending; _until = now + 650; return Phase; }
            if (Phase == RopePhase.Attached || Phase == RopePhase.Tethered || now >= _until) { End(); return Phase; }
            if (Phase == RopePhase.Equip && ready) { Phase = RopePhase.Throw; _until = now + 4500; }
            return Phase;
        }

        public void End() { Target = 0; Phase = RopePhase.Idle; }
    }

    public sealed class MirrorTie
    {
        const int AckMs = 2000, RetryMs = 500;
        long _tyingUntil = -1, _cuttingUntil = -1, _until, _sendAt, _taskAt;
        TieStep _pending;
        bool _lastOwner;

        public TieStep Tick(bool ownerTied, bool tiedHere, bool tyingByUs, bool cuttingByUs, long now)
        {
            if (ownerTied != _lastOwner) { _taskAt = 0; _lastOwner = ownerTied; }
            if (tyingByUs) _tyingUntil = now + AckMs;
            if (cuttingByUs) _cuttingUntil = now + AckMs;
            if (ownerTied) _tyingUntil = -1; else _cuttingUntil = -1;
            if ((_pending == TieStep.RequestTie && ownerTied) || (_pending == TieStep.RequestFree && !ownerTied))
                _pending = TieStep.None;
            if (ownerTied != tiedHere && _pending == TieStep.None && (ownerTied ? now <= _cuttingUntil : now <= _tyingUntil))
            {
                _pending = ownerTied ? TieStep.RequestFree : TieStep.RequestTie;
                _until = now + AckMs; _sendAt = 0; _tyingUntil = _cuttingUntil = -1;
            }
            if (_pending != TieStep.None && now < _until)
            {
                if (now < _sendAt) return TieStep.Hold;
                _sendAt = now + RetryMs;
                return TieStep.Hold | _pending;
            }
            _pending = TieStep.None;
            if (tyingByUs || cuttingByUs) return TieStep.Hold;
            if (ownerTied == tiedHere) return ownerTied ? TieStep.Hold : TieStep.None;
            if (now < _taskAt) return TieStep.Hold;
            _taskAt = now + 1000;
            return TieStep.Hold | (ownerTied ? TieStep.TieHere : TieStep.FreeHere);
        }
    }
}
