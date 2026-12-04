// Throwaway spike (own-screen player model, 4 Dec): changes our player to another character and records what the game
// keeps about us, to find out whether a swap damages a save. Driven by the test bridge ([TestBridge] "model ..."), never
// shipped. One value per line, so two dumps can be compared with git diff --no-index. Saves stay out of reach: nothing
// here writes a save (Mod/HostWorld.cs does the swapping in co-op, Net/SaveGuard.cs the save files).
using System;
using System.Collections.Generic;
using System.Globalization;
using System.IO;
using System.Text;
using RDR2;
using RDR2.Native;
using RDR2Coop.Net;

namespace RDR2Coop.Mod
{
    static class ModelProbe
    {
        const int Model = 79;
        const int Outfits = 26796, OutfitSlots = 777;   // Global_26796: the whole outfit block (WorldShare.WorldLayout.Own)
        static readonly string DumpPath = Path.Combine("scripts", "RDR2Coop.model-{0}.txt");
        static readonly string[] Weapons =
        {
            "WEAPON_REVOLVER_CATTLEMAN", "WEAPON_REPEATER_CARBINE", "WEAPON_REVOLVER_DOUBLEACTION", "WEAPON_REVOLVER_SCHOFIELD",
            "WEAPON_RIFLE_SPRINGFIELD", "WEAPON_SHOTGUN_SAWEDOFF", "WEAPON_REVOLVER_LEMAT", "WEAPON_REVOLVER_CATTLEMAN_MEXICAN",
            "WEAPON_BOW", "WEAPON_MELEE_LANTERN", "WEAPON_LASSO", "WEAPON_SHOTGUN_PUMP", "WEAPON_PISTOL_VOLCANIC",
            "WEAPON_SNIPERRIFLE_ROLLINGBLOCK", "WEAPON_MELEE_KNIFE",
        };

        static bool _held;   // Arthur as he was before the first swap: model, clothes, the saved character and outfit block
        static uint _ownModel;
        static Appearance _ownLook;
        static uint _ownGlobal;
        static long[] _ownOutfit;
        static bool _hold;   // keep _ownGlobal and _ownOutfit in the live globals every tick

        /// <summary>One split "model ..." bridge line. Each logs what it did or why it refused.</summary>
        public static void Run(string[] parts)
        {
            if (parts.Length < 2) { Log("need dump, set, back or hold"); return; }
            switch (parts[1].ToLowerInvariant())
            {
                case "dump":
                    if (parts.Length < 3) { Log("dump needs a label"); return; }
                    Dump(parts[2]);
                    break;
                case "set":
                    if (parts.Length < 3) { Log("set needs a model name"); return; }
                    Set(parts[2]);
                    break;
                case "back": Back(); break;
                case "hold": Hold(parts.Length >= 3 && parts[2].Equals("on", StringComparison.OrdinalIgnoreCase)); break;
                default: Log("unknown command '" + parts[1] + "'"); break;
            }
        }

        /// <summary>Every tick: the protection, when on (nothing else runs by itself).</summary>
        public static void Tick()
        {
            if (!_hold || !_held || !MissionProbe.GlobalsOk) return;
            TakeOwnValues();
        }

        static void Hold(bool on)
        {
            if (on && !_held) { Log("hold: no capture yet: run set first"); return; }
            _hold = on;
            Log("hold " + (on ? "on: Arthur's saved character and outfit kept in place" : "off"));
        }

        // ---- the swap ------------------------------------------------------------------------------------------

        static void Set(string name)
        {
            if (!Ready("set")) return;
            uint model = MISC.GET_HASH_KEY(name);
            if (model == 0 || !STREAMING.IS_MODEL_A_PED(model)) { Log($"set: '{name}' is not a ped model"); return; }
            if (!_held) Capture();
            Swap(model);
            Log($"{name} ({model:X8}): ours now {EntityModel():X8}, saved character Global_{Model} {(OwnGlobal()):X8}, capture of Arthur still {_ownModel:X8}");
        }

        static void Back()
        {
            if (!Ready("back")) return;
            if (!_held) { Log("back: nothing captured: a swap lost the original, load a save"); return; }
            _hold = false;
            Swap(_ownModel);
            int ped = PLAYER.PLAYER_PED_ID();
            Looks.Apply(ped, _ownLook);   // his own pieces back on, instead of a random outfit
            Log($"back: model {EntityModel():X8} (Arthur {_ownModel:X8}), saved character Global_{Model} {OwnGlobal():X8}");
            if (EntityModel() == _ownModel) Log("back: done, Arthur is back (capture kept for another set/back)");
            else Log("back: the model isn't Arthur's again: load a save, don't save in this game");
        }

        /// <summary>The capture is the first state we saw, so a second swap never overwrites the real Arthur.</summary>
        static void Capture()
        {
            int ped = PLAYER.PLAYER_PED_ID();
            _ownModel = ENTITY.GET_ENTITY_MODEL(ped);
            _ownLook = Looks.Capture(ped);
            _ownGlobal = OwnGlobal();
            _ownOutfit = new long[OutfitSlots];
            for (int i = 0; i < OutfitSlots; i++) _ownOutfit[i] = GlobalAt(Outfits + i);
            _held = true;
            Log($"captured Arthur: model {_ownModel:X8}, {(_ownLook.Tags == null ? 0 : _ownLook.Tags.Count)} look pieces, Global_{Model} {_ownGlobal:X8}, outfit block {OutfitSlots} values ({_ownOutfit[0]:X8}...)");
        }

        static void Swap(uint model)
        {
            if (!Peds.Load(model)) { Log($"model {model:X8} won't load: not swapping"); return; }
            PLAYER.SET_PLAYER_MODEL(PLAYER.PLAYER_ID(), model, false);
            int ped = PLAYER.PLAYER_PED_ID();   // the handle can change with the model
            PED._SET_RANDOM_OUTFIT_VARIATION(ped, true);   // without this the new character can be invisible
        }

        /// <summary>What set and back refuse: a swap in a mission, cutscene or other busy state may break the game.</summary>
        static bool Ready(string what)
        {
            if (!MissionProbe.GlobalsOk) { Log($"{what}: the save globals aren't the 1491.50 layout: stopped"); return false; }
            if (MissionProbe.StoryMission || MissionProbe.InMissionScene) { Log($"{what}: a mission or cutscene is running: stopped, free roam only"); return false; }
            if (CAM.IS_SCREEN_FADED_OUT() || CAM.IS_SCREEN_FADING_OUT()) { Log($"{what}: the screen is faded (loading): stopped"); return false; }
            var me = Game.Player.Character;
            if (me == null || !me.Exists()) { Log($"{what}: no player character yet"); return false; }
            if (ENTITY.IS_ENTITY_DEAD(me.Handle)) { Log($"{what}: the player is dead"); return false; }
            if (PED.IS_PED_ON_MOUNT(me.Handle) || PED.IS_PED_IN_ANY_VEHICLE(me.Handle, false)) { Log($"{what}: on a horse or in a vehicle: get off first"); return false; }
            return true;
        }

        static uint EntityModel() => ENTITY.GET_ENTITY_MODEL(PLAYER.PLAYER_PED_ID());

        /// <summary>Global_79: the saved character's model hash is its low 32 bits (a global is 8 bytes).</summary>
        static uint OwnGlobal()
        {
            unsafe { return (uint)GlobalAt(Model); }
        }

        static void SetOwnGlobal(uint model)
        {
            unsafe { *GlobalPtr(Model) = model; }
        }

        /// <summary>Writes back only the captured values the game has changed. The count of slots put back.</summary>
        static int TakeOwnValues()
        {
            int fixedSlots = 0;
            if (OwnGlobal() != _ownGlobal)
            {
                Log($"hold: saved character had become {OwnGlobal():X8}, put back {_ownGlobal:X8}");
                SetOwnGlobal(_ownGlobal);
                fixedSlots++;
            }
            for (int i = 0; i < OutfitSlots; i++)
            {
                if (GlobalAt(Outfits + i) == _ownOutfit[i]) continue;
                if (fixedSlots < 10) Log($"hold: Global_{Outfits + i} had changed, put back {_ownOutfit[i]:X8}");
                unsafe { *GlobalPtr(Outfits + i) = _ownOutfit[i]; }
                fixedSlots++;
            }
            return fixedSlots;
        }

        static unsafe long* GlobalPtr(int global) => (long*)Game.GetGlobalPtr(global).MemoryAddress;
        static unsafe long GlobalAt(int global)
        {
            long* p = GlobalPtr(global);
            return p == null ? 0 : *p;
        }

        // ---- the dump ------------------------------------------------------------------------------------------

        static void Dump(string label)
        {
            foreach (char c in label) if (!char.IsLetterOrDigit(c) && c != '-') { Log($"dump: label '{label}' is not letters, digits and -"); return; }
            var ped = Game.Player.Character;
            if (ped == null || !ped.Exists()) { Log("dump: no player character"); return; }
            int h = ped.Handle;
            var sb = new StringBuilder(8192);
            Line(sb, "utc", DateTime.UtcNow.ToString("o", CultureInfo.InvariantCulture));
            Line(sb, "ped.model", ENTITY.GET_ENTITY_MODEL(h).ToString("X8", CultureInfo.InvariantCulture));
            Line(sb, "ped.health", ENTITY.GET_ENTITY_HEALTH(h).ToString(CultureInfo.InvariantCulture));
            Line(sb, "ped.maxhealth", ENTITY.GET_ENTITY_MAX_HEALTH(h, false).ToString(CultureInfo.InvariantCulture));
            Line(sb, "ped.weapon", Peds.CurrentWeapon(h).ToString("X8", CultureInfo.InvariantCulture));
            Line(sb, "cash", MONEY._MONEY_GET_CASH_BALANCE().ToString(CultureInfo.InvariantCulture));
            for (int i = 0; i < 3; i++) Line(sb, "core." + i, ATTRIBUTE._GET_ATTRIBUTE_CORE_VALUE(h, i).ToString(CultureInfo.InvariantCulture));
            foreach (string w in Weapons)
            {
                uint hash = MISC.GET_HASH_KEY(w);
                bool got = WEAPON.HAS_PED_GOT_WEAPON(h, hash, 0, false);
                Line(sb, "weapon." + w, got ? "held," + WEAPON.GET_AMMO_IN_PED_WEAPON(h, hash).ToString(CultureInfo.InvariantCulture) : "no");
            }
            Line(sb, "Global_" + Model, OwnGlobal().ToString("X8", CultureInfo.InvariantCulture));
            for (int r = 0; r < WorldLayout.Own.GetLength(0); r++)
                for (int j = 0; j < WorldLayout.Own[r, 1]; j++)
                {
                    int g = WorldLayout.Own[r, 0] + j;
                    Line(sb, "Global_" + g, GlobalAt(g).ToString("X16", CultureInfo.InvariantCulture));
                }
            string path = string.Format(DumpPath, label);
            try
            {
                File.WriteAllText(path + ".new", sb.ToString(), new UTF8Encoding(false));
                File.Copy(path + ".new", path, true);
                File.Delete(path + ".new");
                Log($"dump: {path} ({sb.Length} chars)");
            }
            catch (Exception e) { Log($"dump: writing {path} failed: {e.Message}"); }
        }

        static void Line(StringBuilder sb, string name, string value) => sb.Append(name).Append('=').Append(value).Append('\n');
        static void Log(string s) => CoopScript.Log("model probe: " + s);
    }
}
