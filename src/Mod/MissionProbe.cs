using System;
// Which story mission is running in this game, read from outside: each
// mission is its own game script, so a running thread of one of these names
// means that mission is on. Also checks once that global 35 holds the player's
// ped, as the public decompiled scripts for 1491.50 say, which tells us the
// globals in those scripts line up with the installed game.
using System.Collections.Generic;
using RDR2;
using RDR2.Native;

namespace RDR2Coop.Mod
{
    sealed class MissionProbe
    {
        internal static readonly string[] Names =
        {
            "winter1", "winter2", "winter4", "mudtown1", "mudtown2", "mudtown3", "mudtown3b", "mudtown4", "mudtown5",
            "mary1", "mary3", "saloon1", "utopia1", "utopia2", "sean1", "bounty1", "reverend1", "hunting1", "feud1",
            "grays1", "grays2", "grays3", "braithwaites1", "braithwaites2", "braithwaites3", "trelawny1",
            "mob1", "mob2", "mob3", "mob4", "mob5", "odriscolls1", "odriscolls3", "odriscolls4", "odriscolls5",
            "industry1", "industry3", "saint_denis1", "susan1", "guama1", "guama2", "guama3", "fussar1", "fussar2",
            "smuggler2", "gang1", "gang2", "gang3", "cornwall1", "train_robbery1", "train_robbery2", "train_robbery3",
            "train_robbery4", "native1", "native2", "native3", "native_son1", "native_son2", "native_son3",
            "finale1", "finale2", "finale3", "marston1", "marston2", "marston4", "marston5_1", "marston5_2", "marston5_3",
            "laramie1", "marston6", "marston7", "marston8", "beechers2_2", "abigail2_1", "sadie2", "sadie3", "sadie4",
            "sadie5", "dreamanim",
        };

        // Story-progression and optional honor missions implemented as rcm_* scripts (outside Global_1835011).
        internal static readonly string[] StoryRcmNames =
        {
            "rcm_abigail11", "rcm_abigail31",
            "rcm_beau_and_penelope10", "rcm_beau_and_penelope11", "rcm_beau_and_penelope12", "rcm_beau_and_penelope21",
            "rcm_beechers11", "rcm_beechers12",
            "rcm_braithwaites01",
            "rcm_calderon1", "rcm_calderon2", "rcm_calderon21", "rcm_calderon22",
            "rcm_doctors_opinion1",
            "rcm_down1", "rcm_down3",
            "rcm_dutch11", "rcm_dutch21", "rcm_dutch31",
            "rcm_edith_down21", "rcm_edith_down22",
            "rcm_gang02",
            "rcm_jack2",
            "rcm_mary01", "rcm_marybeth1",
            "rcm_mob01", "rcm_mob02",
            "rcm_monroe11",
            "rcm_mudtown3_1", "rcm_mudtown3_2", "rcm_mudtown3_3",
            "rcm_native1", "rcm_native2",
            "rcm_pearson1",
            "rcm_rains_fall1",
            "rcm_sadie11",
            "rcm_strauss11", "rcm_strauss21", "rcm_strauss31", "rcm_strauss33",
        };

        readonly List<(string name, uint hash)> _missions = new List<(string, uint)>();
        long _lastCheckMs = -1000;
        bool _checkedGlobal;

        public string Running { get; private set; }   // null when no story mission runs
        public string FailedMission { get; private set; }
        int _failRecord;

        // short_update uses a separate title for player death and an optional GXT reason for other failures.
        internal static string FailureLabel()
        {
            if (GInt(1347343 + 1) == 2) return "REPLAY_T_DEAD";
            string reason = GlobalText(1347343 + 3, 64);
            return !string.IsNullOrEmpty(reason) && HUD.DOES_TEXT_LABEL_EXIST(reason) ? reason : "REPLAY_T";
        }
        /// <summary>While no mission runs: the mission whose intro script ("mudtown3_intro") runs, which plays the
        /// mission's opening cutscene (MUD3_INT) before the mission script starts; null otherwise.</summary>
        public string Intro { get; private set; }
        readonly List<(string name, uint hash)> _intros = new List<(string, uint)>();

        // Global indices from the 1491.50 scripts (Global_N.f_k = N + k;
        // Global_N[i /*size*/].f_k = N + 1 + size * i + k). Only used once the
        // self-check says they fit this game.
        const int StoryMissionTable = 1835011, StoryMissionSize = 74;   // [79]: .f_3 script name
        const int StageInfo = 1572864;          // .f_8 mission record, .f_9 checkpoint, .f_10 next stage
        const int MissionRecords = 12106;       // [record]: .f_1 its state (5: done)
        const int SceneHandle = 43800, SceneLabelGlobal = 43802;   // the anim scene story cutscenes play in

        public static bool GlobalsOk { get; private set; }
        public static bool InMissionScene { get; private set; }   // a story cutscene (anim scene) is playing
        public static int Scene { get; private set; }             // ... its anim scene
        public static string SceneLabel { get; private set; }     // ... and label (cutscene@<label>)
        // Testing ([Testing] CutsceneAsStory, Mod/CutsceneTest.cs): a scene the test plays counts as a story cutscene of TestMission.
        internal static int TestScene;
        internal static string TestLabel, TestMission;
        public static bool StoryMission => _storyMission;
        static bool _storyMission;
        int _lastCheckpoint = -2;
        readonly RDR2Coop.Net.HostCheckpointRetries _retries = new RDR2Coop.Net.HostCheckpointRetries();
        public uint CheckpointSerial => _retries.Serial;
        string _lastScene;
        const int PromptTable = 1945188, PromptSize = 18;   // [n]: .f_3 prompt, .f_4 control, .f_6 point, .f_9 radius, .f_11 ped
        long _lastPromptScan;
        string _lastPrompts = "";

        public MissionProbe()
        {
            foreach (var n in Names) _missions.Add((n, MISC.GET_HASH_KEY(n)));
            foreach (var n in StoryRcmNames) _missions.Add((n, MISC.GET_HASH_KEY(n)));
            foreach (var n in Names) _intros.Add((n, MISC.GET_HASH_KEY(IntroScript(n))));
        }

        /// <summary>The script that plays a story mission's opening cutscene (guama3's is spelled guarma3_intro).</summary>
        internal static string IntroScript(string mission) => mission == "guama3" ? "guarma3_intro" : mission + "_intro";

        // Returns true when the running mission changed.
        public bool Tick(long now)
        {
            if (!_checkedGlobal)
            {
                _checkedGlobal = true;
                int g = GInt(35), me = PLAYER.PLAYER_PED_ID();
                string mud = GlobalText(StoryMissionTable + 1 + StoryMissionSize * 4 + 3, 32);
                GlobalsOk = g == me && mud == "mudtown1";
                CoopScript.Log($"script globals: global 35 = {g}, player ped = {me}, mission table [4] = '{mud}' -> " +
                               (GlobalsOk ? "decompiled 1491.50 globals match this game" : "globals DON'T match (different build?): global reads off"));
#if !NET48
                unsafe
                {
                    // Logged once: does this game leave leftovers in the upper half of a yes/no answer (read from the lower
                    // half since 1 Nov; before, every check said yes in those games)? IS_PED_SWIMMING is false here.
                    ulong* r = RDR2DN.NativeFunc.Invoke(0x9DE327631295B4C2, (ulong)me);
                    if (r != null) CoopScript.Log($"native answers: IS_PED_SWIMMING raw {*r:X16}: upper half " + ((*r >> 32) != 0 ? "NOT clear (leftovers: yes/no answers are read from the lower half)" : "clear"));
                }
#endif
            }
            if (MissionObjectives.Autopilot) WatchMenus();
            if (GlobalsOk) ReadStage(now);
            if (GlobalsOk && _storyMission && now - _lastPromptScan > 2000) { _lastPromptScan = now; ReadPrompts(); }
            if (now - _lastCheckMs < 1000) return false;
            _lastCheckMs = now;

            // The mission thread can exit while short_update still owns its retry/cancel menu.
            int failRecord = GlobalsOk && GInt(1935630 + 3) != 0 && GInt(1347343) == 2 ? GInt(1347343 + 2) : 0;
            if (failRecord != _failRecord)
            {
                _failRecord = failRecord;
                FailedMission = failRecord > 0 && failRecord < 771
                    ? Story().Find(m => m.kind == 1 && m.record == failRecord).name : null;
            }

            string running = null;
            foreach (var m in _missions)
                if (SCRIPTS.GET_NUMBER_OF_THREADS_RUNNING_THE_SCRIPT_WITH_THIS_HASH(m.hash) > 0) { running = m.name; break; }
            if (running == null && TestBridge.FakeMission != null) running = TestBridge.FakeMission;   // test bridge: fakemission
            _storyMission = running != null;
            string intro = null;
            if (running == null)
                foreach (var m in _intros)
                    if (SCRIPTS.GET_NUMBER_OF_THREADS_RUNNING_THE_SCRIPT_WITH_THIS_HASH(m.hash) > 0) { intro = m.name; break; }
            if (intro != Intro && intro != null) CoopScript.Log($"story mission intro running: {IntroScript(intro)}");
            Intro = intro;
            if (running == Running) return false;
            CoopScript.Log(running != null ? $"story mission running: {running}" : $"story mission ended: {Running}");
            Running = running;
            return true;
        }

        /// <summary>Testing ([Testing] GoToMission): the story missions whose start marker is up in this save, and where they
        /// start; done: how many the save has finished (state 5 in the story scripts' mission records, Global_12106).</summary>
        internal static List<(string name, RDR2.Math.Vector3 at)> Offered(out int done, out int count)
        {
            var list = new List<(string, RDR2.Math.Vector3)>();
            done = 0; count = 0;
            if (!GlobalsOk) return list;
            int entries = Math.Max(0, Math.Min(GInt(StoryMissionTable), 128));
            for (int i = 0; i < entries; i++)
            {
                int b = StoryMissionTable + 1 + StoryMissionSize * i, rec = GInt(b + 1);
                if (rec <= 0 || rec >= 771) continue;   // the table's unused tail
                count++;
                if (GInt(MissionRecords + 1 + 7 * rec + 1) == 5) done++;
                if (GInt(b + Net.MissionMarkers.MarkerField) == 0) continue;
                int s = b + Net.MissionMarkers.StartField;
                list.Add((GlobalText(b + 3, 32), new RDR2.Math.Vector3(GFloat(s), GFloat(s + 1), GFloat(s + 2))));
            }
            return list;
        }

        /// <summary>Testing (dev bridge /mission/story): every story mission in the table: its script name, its flow record
        /// (what the pause menu's replay launcher takes as its argument), the record's state (5: done) and kind (1: a
        /// story mission the launcher can replay), and whether its start marker is up.</summary>
        internal static List<(string name, int record, int state, int kind, bool offered)> Story()
        {
            var list = new List<(string, int, int, int, bool)>();
            if (!GlobalsOk) return list;
            int entries = Math.Max(0, Math.Min(GInt(StoryMissionTable), 128));
            for (int i = 0; i < entries; i++)
            {
                int b = StoryMissionTable + 1 + StoryMissionSize * i, rec = GInt(b + 1);
                if (rec <= 0 || rec >= 771) continue;
                int r = MissionRecords + 1 + 7 * rec;
                list.Add((GlobalText(b + 3, 32), rec, GInt(r + 1), GInt(r) & 31, GInt(b + Net.MissionMarkers.MarkerField) != 0));
            }
            return list;
        }

        internal static bool TryMud3Record(out int row, out int record) =>
            TryMarkerRecord(6, "mudtown3", out row, out record);

        static bool TryMarkerRecord(int index, string name, out int row, out int record)
        {
            row = StoryMissionTable + 1 + StoryMissionSize * index;
            record = 0;
            if (!GlobalsOk || GInt(StoryMissionTable) <= index ||
                !string.Equals(GlobalText(row + 3, 32), name, StringComparison.OrdinalIgnoreCase)) return false;
            record = GInt(row + 1);
            return record > 0 && record < 771;
        }

        // short_update.func_20/135 hold Story starts until respawn_dump_body finishes its movement exit.
        internal static bool UncleSpawnPending => (GInt(1572864 + 3) & 4096) != 0
            || SCRIPTS.GET_NUMBER_OF_THREADS_RUNNING_THE_SCRIPT_WITH_THIS_HASH(MISC.GET_HASH_KEY("RESPAWN_DUMP_BODY")) > 0;

        internal static bool UncleOffersMission(Net.Vec3 marker) => OffersMission(6, "mudtown3", marker);
        internal static bool JavierOffersMission(Net.Vec3 marker) => OffersMission(5, "mudtown2", marker);

        static bool OffersMission(int index, string name, Net.Vec3 marker)
        {
            return TryMarkerRecord(index, name, out int row, out int record) && GInt(row + Net.MissionMarkers.MarkerField) != 0
                && GInt(MissionRecords + 1 + 7 * record + 1) != 5
                && Net.Vec3.Distance(marker, CoopScript.ToNet(GVec(row + Net.MissionMarkers.StartField))) < 0.1f;
        }

        // The MUD3 intro owns one positive interaction on Uncle. Check the creator and actor before sending input.
        internal static int UncleWakePrompt(uint intro, uint action, uint model, out int actor)
        {
            actor = 0;
            if (!GlobalsOk || SCRIPTS.GET_NUMBER_OF_THREADS_RUNNING_THE_SCRIPT_WITH_THIS_HASH(intro) == 0) return 0;
            int count = GInt(PromptTable);
            if (count <= 0 || count > 64) return 0;
            for (int i = 0; i < count; i++)
            {
                int row = PromptTable + 1 + PromptSize * i;
                if ((GInt(row + 1) & 2) == 0 || (uint)GInt(row + 4) != action) continue;
                int thread = GInt(row + 16);
                if (thread <= 0 || !SCRIPTS.IS_THREAD_ACTIVE(thread, false) || SCRIPTS._GET_HASH_OF_THREAD(thread) != intro) continue;
                int ped = GInt(row + 11), prompt = GInt(row + 3);
                if (!Peds.Exists(ped) || ENTITY.GET_ENTITY_MODEL(ped) != model || ENTITY.IS_ENTITY_DEAD(ped)
                    || prompt == 0 || !HUD._UI_PROMPT_IS_VALID(prompt)) continue;
                actor = ped;
                return prompt;
            }
            return 0;
        }

        // Testing ([Testing] MissionAutopilot): the pause menu's state, logged when it changes, so a test driving the
        // menus by keys can check each step from the log.
        static readonly uint PauseMenu = MISC.GET_HASH_KEY("pause_menu"), ReplayLauncher = MISC.GET_HASH_KEY("pause_menu_replay_launcher");
        string _menus;
        void WatchMenus()
        {
            string now = $"pause menu {(HUD.IS_PAUSE_MENU_ACTIVE() ? "open" : "closed")}, pause_menu threads {SCRIPTS.GET_NUMBER_OF_THREADS_RUNNING_THE_SCRIPT_WITH_THIS_HASH(PauseMenu)}, replay launcher threads {SCRIPTS.GET_NUMBER_OF_THREADS_RUNNING_THE_SCRIPT_WITH_THIS_HASH(ReplayLauncher)}";
            if (now == _menus) return;
            _menus = now;
            CoopScript.Log("menus: " + now);
        }

        // Story cutscenes are anim scenes (not the game's "cutscene" system, so
        // ScriptHookRDR2DotNet's cutscene check misses them); the stage engine keeps its checkpoint in
        // globals. Read-only.
        void ReadStage(long now)
        {
            int scene = TestScene != 0 ? TestScene : GInt(SceneHandle);
            InMissionScene = scene != 0 && ANIMSCENE.DOES_ANIM_SCENE_EXIST(scene) && ANIMSCENE.IS_ANIM_SCENE_RUNNING(scene, false);
            Scene = scene;
            string label = !InMissionScene ? null : TestScene != 0 ? TestLabel : GlobalText(SceneLabelGlobal, 24);
            SceneLabel = label;
            if (label != _lastScene)
            {
                CoopScript.Log(label != null ? $"story cutscene playing: {label}" : $"story cutscene over: {_lastScene}");
                CoopScript.StartTrace();   // missions start and end around cutscenes: trace those moments too
                _lastScene = label;
            }
            int checkpoint = GInt(StageInfo + 9);
            // short_update's fail menu increments .f_12 for Retry Checkpoint and sets bit 2.
            // Skip also sets bit 2 but resets the count. Restart and Cancel use different bits.
            int record = GInt(StageInfo + 8);
            int attempt = GInt(StageInfo + 12);
            bool selected = (GInt(1347343 + 11) & 2) != 0 && attempt > 0 && checkpoint >= 0;
            bool playable = _retries.Pending && !selected && _storyMission && !InMissionScene
                && GInt(1935630 + 3) == 0 && CAM.IS_SCREEN_FADED_IN() && PLAYER.IS_PLAYER_CONTROL_ON(Game.Player.Handle);
            uint previous = _retries.Serial;
            _retries.Observe(record, attempt, selected, playable, now);
            if (previous != _retries.Serial)
                CoopScript.Log($"mission checkpoint resumed: record {record}, checkpoint {checkpoint}, serial {_retries.Serial}");
            if (checkpoint != _lastCheckpoint && checkpoint >= -1 && checkpoint < 64)
            {
                CoopScript.Log($"mission stage: record {record}, checkpoint {checkpoint}, next {GInt(StageInfo + 10)}");
                _lastCheckpoint = checkpoint;
            }
        }

        // Log-only for now: the mission's interaction prompts (talk, loot...)
        // as the shared prompt table holds them, to work out how a guest standing
        // at one could press it.
        void ReadPrompts()
        {
            int count = Math.Min(GInt(PromptTable), 64);
            var parts = new List<string>();
            var key = new System.Text.StringBuilder();
            for (int n = 0; n < count; n++)
            {
                int b = PromptTable + 1 + PromptSize * n;
                int prompt = GInt(b + 3);
                if (prompt == 0 || !HUD._UI_PROMPT_IS_VALID(prompt)) continue;
                var at = GVec(b + 6);
                parts.Add($"#{n} prompt {prompt} active {HUD._UI_PROMPT_IS_ACTIVE(prompt)} control {(uint)GInt(b + 4):X8} " +
                          $"at {at} r {GFloat(b + 9):0.0} ped {GInt(b + 11)}");
                key.Append(n).Append(':').Append(prompt).Append(':').Append(GInt(b + 4)).Append(' ');
            }
            // Logged when the set of prompts changes, not each time one turns active or inactive: that flickered a line
            // every second or two through whole missions (a sixth of the 3 Dec logs, pushing the session's start out
            // of the 1 MB that goes up).
            string line = string.Join("; ", parts), k = key.ToString();
            if (k == _lastPrompts) return;
            _lastPrompts = k;
            CoopScript.Log($"mission prompts ({parts.Count} of {count} slots): {line}");
        }

        // Globals read through their raw address: ScriptHookRDR2DotNet builds made after
        // its 2.2.0 release (still calling themselves 2.2.0) dropped Global.GetInt/GetFloat/GetVector3.
        internal static unsafe int GInt(int global) { var p = (int*)Game.GetGlobalPtr(global).MemoryAddress; return p == null ? 0 : *p; }
        internal static unsafe float GFloat(int global) { var p = (float*)Game.GetGlobalPtr(global).MemoryAddress; return p == null ? 0f : *p; }
        static unsafe RDR2.Math.Vector3 GVec(int global)
        {
            var p = (float*)Game.GetGlobalPtr(global).MemoryAddress;   // x, y, z each in its own 8-byte slot
            return p == null ? default(RDR2.Math.Vector3) : new RDR2.Math.Vector3(p[0], p[2], p[4]);
        }

        // Text stored inline in globals (8-byte slots), as the scripts keep labels.
        static unsafe string GlobalText(int global, int maxBytes)
        {
            byte* p = (byte*)Game.GetGlobalPtr(global).MemoryAddress;
            if (p == null) return null;
            var sb = new System.Text.StringBuilder();
            for (int i = 0; i < maxBytes && p[i] != 0; i++) sb.Append((char)p[i]);
            return sb.ToString();
        }
    }
}
