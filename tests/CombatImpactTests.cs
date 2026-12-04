using System;
using System.Collections.Generic;
using System.Linq;
using RDR2Coop.Net;

static class CombatImpactTests
{
    public static void Run(Action<bool, string> check)
    {
        const int guest = 19;
        check(!CopyHealth.KilledBy(guest, 20, true, true), "a second ped killed the rabbit after the guest damaged it");
        check(!CopyHealth.KilledBy(guest, 0, false, false), "holding the bow drawn leaves no local damage to credit");
        check(CopyHealth.KilledBy(guest, guest, true, false), "native attribution credits the guest who killed the rabbit");
        check(CopyHealth.KilledBy(guest, 0, false, true) && CopyHealth.KilledBy(guest, 900, false, true),
              "an unnamed source or projectile still needs damage attributed to the guest");
        check(!CopyHealth.KilledBy(guest, 900, false, false), "a projectile without guest damage cannot claim the rabbit");
        check(KillReceipt.Read(KillReceipt.Write(42, 16), out uint seq, out ushort id) && seq == 42 && id == 16, "receipt preserves NPC id and hit sequence");
        check(!KillReceipt.Read("42 0", out _, out _) && !KillReceipt.Read("2 3 damage", out _, out _), "malformed receipt cannot confirm a shot");
        var pending = new ImpactShots();
        pending.Sent(41, 100); pending.Sent(42, 110);
        check(!pending.Confirm(40, 150, out _), "unrelated shot cannot confirm a kill");
        check(pending.Confirm(42, 160, out int delay) && delay == 50 && !pending.Confirm(42, 170, out _), "repeated receipt confirms once");
        pending.Clear();
        check(!pending.Confirm(41, 180, out _), "pre-death receipt cannot follow a resurrection");
        pending.Sent(43, 200);
        check(!pending.Confirm(43, 4000, out _), "expired receipt stays silent");
        var fatal = LethalImpact.Applied(100, 105, 0, Hit.Kill, 19, true);
        check(fatal.Observe(95, 0, false, 0, true) == ImpactVerdict.Wait, "a hit received during Poll survives the earlier frame timestamp");
        check(fatal.Observe(110, 0, false, 0, true) == ImpactVerdict.Wait && fatal.Observe(240, 0, true, 0, true) == ImpactVerdict.Confirm,
              "native zero health during the hit, followed by delayed death without a killer handle");
        check(fatal.Observe(240, 0, true, 20, true) == ImpactVerdict.Discard, "an external killer wins over a pending receipt");
        check(fatal.Observe(240, 0, true, 19, false) == ImpactVerdict.Discard, "guard or ownership change discards the pending hit");
        check(fatal.Observe(240, 20, false, 0, true) == ImpactVerdict.Discard, "a healed victim cannot confirm the earlier shot");
        check(fatal.Observe(1800, 0, true, 19, true) == ImpactVerdict.Discard, "a late native death cannot confirm a past shot");
        check(LethalImpact.Applied(100, 105, 78, 40, 19, true) == null, "nonlethal damage cannot claim the next person's kill");
        check(LethalImpact.Applied(100, 105, 105, Hit.Kill, 1, false) == null, "mission host credit is ambiguous without immediate health loss");
        var queued = LethalImpact.Applied(100, 105, 105, Hit.Kill, 19, true);
        check(queued.Observe(150, 0, true, 0, true) == ImpactVerdict.Discard && queued.Observe(150, 0, true, 19, true) == ImpactVerdict.Confirm,
              "queued damage needs a matching native killer and exhausted health");
        check(LethalImpact.Applied(100, 0, 0, Hit.Kill, 19, true) == null, "already dying NPC cannot accumulate new claims");
        var burst = new ImpactBurst();
        burst.Mark(5, 100);
        check(!burst.Due(110, 100) && burst.Due(150, 100) && burst.Due(200, 150) && !burst.Due(400, 150), "bounded retry window");
        var actors = new[] { new Candidate { Handle = 5, Dead = true, RecentImpact = burst.Priority(5, 180), Position = new Vec3(75, 0, 0) },
                             new Candidate { Handle = 9, Position = new Vec3(2, 0, 0) } };
        check(EntitySelector.Pick(actors, new[] { new Vec3() }, 1).Single() == 5, "recently killed 75m target retains its stream slot");
        burst.Prune(2000);
        check(!burst.Priority(5, 2000), "normal corpse range resumes");

        var buffer = new WorldBuffer(300);
        void State(uint number, int clock, bool dead, EntityAction action, uint model = 3, EntityFlags flags = EntityFlags.None)
        {
            buffer.Push(new WorldSnapshot { Seq = number, Entities = new List<EntityState> {
                new EntityState { Id = 5, Model = model, Flags = flags | (dead ? EntityFlags.Dead : EntityFlags.None), Action = action } } }, clock);
        }
        State(1, 10, false, EntityAction.None);
        State(2, 15, false, EntityAction.None, flags: EntityFlags.Protected);
        check(buffer.Sample(16).Single().ProtectedFromHits, "mission ally protection applies before interpolation");
        State(3, 20, false, EntityAction.None, flags: EntityFlags.PlayerHorse);
        check(buffer.Sample(21).Single().ProtectedFromHits, "last mount is protected immediately");
        State(4, 130, false, EntityAction.Ragdoll);  // two packets lost
        check(buffer.Sample(131).Single().Action == EntityAction.Ragdoll, "ragdoll bypasses position smoothing");
        State(5, 150, true, EntityAction.None);
        check(buffer.Sample(151).Single().Dead, "owner death appears next frame");
        State(6, 180, false, EntityAction.None);
        State(5, 181, true, EntityAction.None);
        check(!buffer.Sample(182).Single().Dead, "late duplicate cannot undo resurrection");
        State(7, 185, true, EntityAction.None, model: 44);
        check(!buffer.Sample(186).Single().Dead, "same id on another model cannot kill the old copy");
    }
}
