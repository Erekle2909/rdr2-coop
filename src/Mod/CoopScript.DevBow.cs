using System.Diagnostics;
using System.Linq;
using RDR2;
using RDR2.Math;
using RDR2.Native;
using RDR2Coop.Net;

namespace RDR2Coop.Mod
{
    public partial class CoopScript
    {
        // On-demand observation for the opt-in rendered Story host bow trial.
        DevBridge.Answer BowObservation()
        {
            const int stage = 1572864;
            var replay = _lastReplay;
            var me = Game.Player.Character;
            if (!MissionProbe.GlobalsOk || NETWORK.NETWORK_IS_SESSION_ACTIVE() || !Connected || !_link.IAmHost
                || _link.Roster.Count != 2 || !_party.IsHosting || _party.Id == 0 || _party.Members.Count != 1
                || !_link.Roster.Any(p => p.Id != _link.HostId && _party.Members.Contains(p.Id))
                || _replay != null || replay == null || replay.Name != "hunting1" || replay.State != "running" || replay.Error != null
                || _missionProbe.Running != replay.Name || MissionProbe.GInt(stage + 8) != replay.Record
                || (MissionProbe.GInt(stage + 3) & (1 << 15)) == 0 || MissionProbe.GInt(stage + 9) != 4
                || MissionProbe.GInt(FailScreen) != 0 || !ScriptMemory.Check(ScriptMemory.GameDir()))
                return Bad("requires the hunting1 rabbit checkpoint in a two-player Story replay");
            var slots = new ulong[2];
            int thread = ScriptMemory.Read(MISC.GET_HASH_KEY("hunting1"), HuntingRabbitStow.FirstSlot, slots);
            if (thread <= 0 || (slots[0] != 1 && slots[0] != 2) || slots[1] != HuntingRabbitStow.RabbitCount
                || me == null || !me.Exists() || me.IsDead || _down.IsDown || _browser.IsOpen || PickList.IsOpen || Chat.Typing
                || MissionProbe.InMissionScene || Cutscenes.Active || HUD.IS_PAUSE_MENU_ACTIVE() || !CAM.IS_SCREEN_FADED_IN()
                || DLC.GET_IS_LOADING_SCREEN_ACTIVE() || !CAM.IS_GAMEPLAY_CAM_RENDERING() || !PLAYER.IS_PLAYER_CONTROL_ON(PLAYER.PLAYER_ID())
                || PED.IS_PED_ON_MOUNT(me.Handle) || PED.IS_PED_IN_ANY_VEHICLE(me.Handle, false))
                return Bad("requires an on-foot player in control at the live rabbit objective");

            int ped = me.Handle;
            uint weapon = Peds.CurrentWeapon(ped);
            uint type = weapon == MISC.GET_HASH_KEY("WEAPON_BOW") ? WEAPON.GET_PED_AMMO_TYPE_FROM_WEAPON(ped, weapon) : 0;
            var rot = CAM.GET_GAMEPLAY_CAM_ROT(2);
            bool ground = rot.X < -14f && !PLAYER.IS_PLAYER_TARGETTING_ANYTHING(PLAYER.PLAYER_ID()) && BowGround(ped, rot);
            using (var process = Process.GetCurrentProcess())
                return Ok(new Json().Obj().Key("ok").Bool(true).Key("ready").Bool(true).Key("process").Num(process.Id)
                    .Key("ped").Num(ped).Key("thread").Num(thread).Key("record").Num(replay.Record)
                    .Key("party").Num(_party.Id).Key("host").Num(_link.HostId).Key("guest").Num(_party.Members.First())
                    .Key("weapon").Num(weapon).Key("regularArrows").Bool(type == MISC.GET_HASH_KEY("AMMO_ARROW"))
                    .Key("ammo").Num(type == 0 ? 0 : WEAPON.GET_PED_AMMO_BY_TYPE(ped, type))
                    .Key("aiming").Bool(PLAYER.IS_PLAYER_FREE_AIMING(PLAYER.PLAYER_ID()))
                    .Key("attack").Bool(PAD.IS_CONTROL_PRESSED(0, MISC.GET_HASH_KEY("INPUT_ATTACK")))
                    .Key("pitch").Num(rot.X).Key("ground").Bool(ground).End());
        }

        static unsafe bool BowGround(int ped, Vector3 rot)
        {
            var cam = CAM.GET_GAMEPLAY_CAM_COORD();
            var to = Aim.Along(ToNet(cam), ToNet(rot), 16f);
            // Include characters, mounts, objects and vehicles. Only an anonymous, upward-facing terrain hit qualifies.
            int ray = SHAPETEST.START_EXPENSIVE_SYNCHRONOUS_SHAPE_TEST_LOS_PROBE(cam.X, cam.Y, cam.Z,
                to.X, to.Y, to.Z, 511, ped, 0);
            ulong* hit = stackalloc ulong[1];
            float* at = stackalloc float[6];
            float* normal = stackalloc float[6];
            int* entity = stackalloc int[2];
            hit[0] = 0;
            if (ray == 0 || SHAPETEST.GET_SHAPE_TEST_RESULT(ray, (bool*)hit, (Vector3*)at, (Vector3*)normal, entity) != 2
                || hit[0] == 0 || entity[0] != 0 || normal[4] < 0.65f) return false;
            float distance = Vec3.Distance(ToNet(Peds.Position(ped)), new Vec3(at[0], at[2], at[4])), terrain = 0f;
            if (distance < 2 || distance > 12 || !MISC.GET_GROUND_Z_FOR_3D_COORD(at[0], at[2], at[4] + 1f, &terrain, false)
                || System.Math.Abs(terrain - at[4]) >= 0.35f) return false;
            // The third-person camera sees round shoulders. Check the player's arrow path for nearby obstructions too.
            var hand = PED.GET_PED_BONE_COORDS(ped, 7966, 0f, 0f, 0f);
            if (Vec3.Distance(ToNet(Peds.Position(ped)), ToNet(hand)) > 2f) return false;
            ray = SHAPETEST.START_EXPENSIVE_SYNCHRONOUS_SHAPE_TEST_LOS_PROBE(hand.X, hand.Y, hand.Z,
                at[0], at[2], at[4] + 0.12f, 511, ped, 0);
            return ray != 0 && SHAPETEST.GET_SHAPE_TEST_RESULT(ray, (bool*)hit, (Vector3*)at, (Vector3*)normal, entity) == 2
                && hit[0] == 0;
        }
    }
}
