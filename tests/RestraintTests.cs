using System;
using RDR2Coop.Net;

static class RestraintTests
{
    public static void Run(Action<bool, string> check)
    {
        check((byte)ActionKind.Hogtie == 1 && (byte)ActionKind.Lasso == 6 && (byte)ActionKind.Unlasso == 7
            && (byte)ActionKind.CutFree == 12 && (byte)EntityAction.Hogtied == 5, "existing protocol-14 values retain their meaning");
        var order = new RestraintOrder();
        bool Apply(byte from, ushort id, uint seq, ActionKind kind)
        {
            var data = Protocol.ActionPacket(new GuestAction { Seq = seq, EntityId = id, Kind = kind }, 2);
            var p = Protocol.Read(data, data.Length);
            return p.To == 2 && p.Action.Kind == kind && order.Accept(from, p.Action, 0);
        }
        check(Apply(3, 7, 10, ActionKind.Lasso) && Apply(3, 7, 12, ActionKind.Unlasso)
            && !Apply(3, 7, 11, ActionKind.Lasso) && !Apply(3, 7, 12, ActionKind.Unlasso), "reordered and duplicate actions cannot reattach a released rope");
        check(Apply(3, 7, 14, ActionKind.CutFree) && !Apply(3, 7, 13, ActionKind.Hogtie), "late tying cannot undo a cut-free request");
        check(Apply(3, 4, 2, ActionKind.Hogtie) && Apply(4, 7, 2, ActionKind.Hogtie), "ordering is independent by sender and target");
        check(!Apply(0, 3, 4, ActionKind.Lasso) && !Apply(3, 0, 4, ActionKind.Hogtie), "missing sender or target rejected");
        order.Leave(3);
        check(Apply(3, 7, uint.MaxValue, ActionKind.Lasso) && Apply(3, 7, 0, ActionKind.Unlasso), "rejoined peer and sequence wrap");
        check(Restraints.WithinReach(ActionKind.Hogtie, 4) && !Restraints.WithinReach(ActionKind.Hogtie, 4.1f)
            && Restraints.WithinReach(ActionKind.Lasso, 15) && !Restraints.WithinReach(ActionKind.CutFree, float.NaN), "hands and rope have distinct validated reach");
        check(Restraints.WithinReach(ActionKind.Unlasso, 20, true) && !Restraints.WithinReach(ActionKind.Unlasso, 20, false)
            && !Restraints.WithinReach(ActionKind.Lasso, 20, true) && !Restraints.WithinReach(ActionKind.Unlasso, float.PositiveInfinity, true),
            "only a confirmed holder may detach its rope past throwing range");
        var rope = new RopeThrow();
        rope.Begin(37, 0);
        check(rope.Tick(false, false, 100) == RopePhase.Equip && rope.Tick(true, false, 900) == RopePhase.Throw, "native throw waits for the equipped lasso");
        rope.Begin(37, 2400);
        check(rope.Tick(true, false, 3000) == RopePhase.Throw && rope.Tick(true, true, 3400) == RopePhase.Attached
            && rope.Tick(true, true, 15000) == RopePhase.Attached, "native throw survives steering and keeps a confirmed rope past acquisition timeout");
        check(rope.Tick(true, false, 15100) == RopePhase.Idle && rope.Target == 0, "native detach immediately returns movement control");
        rope.Begin(40, 20000); rope.Begin(40, 23000);
        check(rope.Tick(false, false, 23501) == RopePhase.Idle, "a repeated request cannot hold a stand-in forever while the weapon fails to load");
        rope.Begin(40, 25000); rope.Tick(true, false, 25000); rope.Begin(40, 27000);
        check(rope.Tick(true, false, 29501) == RopePhase.Idle, "a missed native throw ends without repeated task replacement");
        rope.Begin(41, 30000); rope.End();
        check(rope.Tick(true, true, 30001) == RopePhase.Idle, "release while drawing prevents a later throw");
        rope.Begin(41, 31000); rope.Tick(true, false, 31000);
        check(rope.Tick(true, false, 35500, true) == RopePhase.TetherPending && rope.Tick(true, false, 35600, true, true) == RopePhase.Tethered
            && rope.Tick(true, false, 45000, false, true) == RopePhase.Tethered, "a missed throw can become a confirmed engine tether after attachment");
        check(rope.Tick(true, false, 45100) == RopePhase.Idle, "losing either tether endpoint returns movement and clears authority");
        rope.Begin(42, 50000); rope.Tick(true, false, 50000); rope.Tick(false, false, 54600, true);
        check(rope.Tick(false, false, 55251, true) == RopePhase.Idle, "an unconfirmed fallback is abandoned within its attachment window");
        var mirror = new MirrorTie();
        check(mirror.Tick(true, false, false, false, 0) == (TieStep.TieHere | TieStep.Hold), "late joiner applies the actual owner tie");
        check(mirror.Tick(true, true, false, false, 100) == TieStep.Hold, "durable owner tie is never echoed as a guest action");
        check(mirror.Tick(true, false, false, false, 1100) == (TieStep.TieHere | TieStep.Hold), "a local escape without a player cut restores the owner tie");
        check(mirror.Tick(true, true, false, true, 1300) == TieStep.Hold, "wait for the player's cut to complete");
        check(mirror.Tick(true, false, false, false, 1400) == (TieStep.RequestFree | TieStep.Hold)
            && mirror.Tick(true, false, false, false, 1450) == TieStep.Hold
            && mirror.Tick(true, false, false, false, 2000) == (TieStep.RequestFree | TieStep.Hold), "cut request survives loss and has a bounded retry cadence");
        check(mirror.Tick(false, false, false, false, 2060) == TieStep.None, "owner release ends the cut request");
        check(mirror.Tick(false, false, true, false, 2100) == TieStep.Hold
            && mirror.Tick(false, true, false, false, 2200) == (TieStep.RequestTie | TieStep.Hold), "local completed hogtie requests ownership confirmation");
        check(mirror.Tick(false, true, false, false, 4300) == (TieStep.FreeHere | TieStep.Hold), "rejected or unsupported request converges to the owner's free state");
        check(mirror.Tick(true, true, false, false, 4500) == TieStep.Hold
            && mirror.Tick(false, true, false, false, 4600) == (TieStep.FreeHere | TieStep.Hold), "owner unties a locally hogtied copy");
        var legacyOwner = new MirrorTie();
        legacyOwner.Tick(true, true, false, true, 5000);
        check(legacyOwner.Tick(true, false, false, false, 5100) == (TieStep.RequestFree | TieStep.Hold)
            && legacyOwner.Tick(true, false, false, false, 7200) == (TieStep.TieHere | TieStep.Hold),
            "an old owner ignoring the optional cut-free action retains authority");
    }
}
