using RDR2.Native;
using RDR2Coop.Net;

namespace RDR2Coop.Mod
{
    // Build 1491.50, mudtown3_intro.iLocal_24 and iLocal_119. In mudtown3, func_109 copies
    // the itemset wagon to sLocal_579.f_0 and func_919 checks these five sLocal_193[15] records.
    static class Mud3HandoffProbe
    {
        const int IntroWagon = 24, IntroState = 119, CastArray = 193, MainWagon = 579;
        static readonly int[] CastSlots = { 0, 1, 2, 3, 11 };
        static readonly int[] PassengerSeats = { 0, 1, 4, 5 };  // func_772, after the cast setup gate

        public static void Observe(Json j, uint intro, int introThreads, uint main, int mainThreads)
        {
            using (var process = System.Diagnostics.Process.GetCurrentProcess())
                j.Key("processId").Num(process.Id);
            j.Key("pauseMenu").Bool(HUD.IS_PAUSE_MENU_ACTIVE());
            var locals = ReadLocals(j, "intro", intro, introThreads, IntroWagon, IntroState, out string status);
            j.Key("introLocalsStatus").Str(status);
            if (locals != null)
            {
                j.Key("introState").Num((int)locals[IntroState - IntroWagon]);
                WriteWagon(j, "intro", "wagon", (int)locals[0]);
            }

            locals = ReadLocals(j, "main", main, mainThreads, CastArray, MainWagon, out status);
            if (locals != null && (int)locals[0] != 15)
            {
                j.Key("castArrayLength").Num((int)locals[0]);
                status = locals[0] == 0 ? "cast array uninitialized" : "unexpected cast layout";
                locals = null;
            }
            j.Key("mainLocalsStatus").Str(status);
            if (locals == null) return;

            WriteWagon(j, "main", "mainWagon", (int)locals[MainWagon - CastArray]);
            j.Key("mainCast").Arr();
            foreach (int slot in CastSlots)
            {
                int offset = 1 + 6 * slot;  // one array length, six locals per record
                int ped = (int)locals[offset];
                int flags = (int)locals[offset + 4];
                // func_1529..1533 set f_4 & 1 after setup and return immediately while it is set.
                j.Obj().Key("slot").Num(slot).Key("handle").Num(ped).Key("setupComplete").Bool((flags & 1) != 0);
                if (!Peds.Exists(ped)) j.Key("entity").Str(ped == 0 ? "unassigned" : "missing");
                else if (!ENTITY.IS_ENTITY_A_PED(ped)) j.Key("entity").Str("wrong type");
                else j.Key("entity").Str("ped").Key("model").Hex(ENTITY.GET_ENTITY_MODEL(ped))
                      .Key("renderReady").Bool(PED.IS_PED_READY_TO_RENDER(ped)).Key("dead").Bool(ENTITY.IS_ENTITY_DEAD(ped));
                j.End();
            }
            j.End();
        }

        // One read per script gives both the returned thread ID and all requested locals from that instance.
        static ulong[] ReadLocals(Json j, string phase, uint script, int threads, int first, int last, out string status)
        {
            if (threads == 0) { status = "not running"; return null; }
            if (threads != 1) { status = "ambiguous thread count"; return null; }
            if (!ScriptMemory.Check(ScriptMemory.GameDir())) { status = "script memory unavailable"; return null; }
            var locals = new ulong[last - first + 1];
            int thread = ScriptMemory.Read(script, first, locals);
            if (thread <= 0)
            {
                j.Key(phase + "ReadResult").Num(thread);
                status = thread == 0 ? "thread ended before read" : "local read failed";
                return null;
            }
            j.Key(phase + "SampleThread").Num(thread);
            if (!SCRIPTS.IS_THREAD_ACTIVE(thread, false) || SCRIPTS._GET_HASH_OF_THREAD(thread) != script)
            {
                status = "thread mismatch";
                return null;
            }
            status = "read";
            return locals;
        }

        static void WriteWagon(Json j, string phase, string key, int wagon)
        {
            string status;
            if (wagon == 0) status = "unassigned";
            else if (!Peds.Exists(wagon)) status = "missing";
            else if (!ENTITY.IS_ENTITY_A_VEHICLE(wagon) || ENTITY.GET_ENTITY_MODEL(wagon) != MISC.GET_HASH_KEY("WAGON03X"))
                status = "unexpected entity";
            else status = "valid";
            j.Key(phase + "WagonHandle").Num(wagon).Key(phase + "WagonStatus").Str(status);
            if (status != "valid") return;

            int itemset = MissionProbe.GInt(43616);
            bool validSet = ITEMSET.IS_ITEMSET_VALID(itemset);
            j.Key(key).Obj().Key("handle").Num(wagon).Key("pos").Vec(CoopScript.ToNet(Peds.Position(wagon)))
                .Key("roll").Num(ENTITY.GET_ENTITY_ROLL(wagon))
                .Key("itemsetValid").Bool(validSet).Key("inHandoffItemset").Bool(validSet && ITEMSET.IS_IN_ITEMSET(wagon, itemset))
                .Key("driveable").Bool(VEHICLE.IS_VEHICLE_DRIVEABLE(wagon, false, false))
                .Key("driver").Num(VEHICLE.GET_PED_IN_VEHICLE_SEAT(wagon, -1)).Key("passengers").Arr();
            foreach (int seat in PassengerSeats)
                j.Obj().Key("seat").Num(seat).Key("ped").Num(VEHICLE.GET_PED_IN_VEHICLE_SEAT(wagon, seat)).End();
            j.End().Key("draftHarness").Arr();
            for (int slot = 0; slot < 6; slot++) j.Num(VEHICLE._GET_PED_IN_DRAFT_HARNESS(wagon, slot));
            j.End().End();
        }
    }
}
