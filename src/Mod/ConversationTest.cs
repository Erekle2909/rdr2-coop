// Testing aid ([Keys] ConversationTest=, [Testing] Conversation*=): plays a story mission's scripted conversation in
// this game on its own, outside its mission, the way a guest's game would have to play the host's mission dialogue.
// Missions start their dialogue by name (the decompiled 1491.50 scripts: "WNT1_SHORT" and the like) with each speaker
// added under a character name ("ARTHUR", "DUTCH"). Our character is [Testing] ConversationPlayer= (ARTHUR, or JOHN
// in the epilogue); the other speakers are made from
// [Testing] ConversationSpeakers=NAME:model,... Logs whether the conversation is created, loads, plays, which line
// it is on and whether each speaker is talking, so a log shows if a guest's game can voice the host's dialogue.
// [Testing] ConversationPauseAt=N pauses it for 3 s when line N starts, the way missions do during a ride, to see
// whether RESTART resumes there or starts over; ConversationSkip=N skips N lines once it starts (a guest who joins late).
// Each press plays the next root of [Testing] ConversationRoots; pressing while one runs stops it.
using System;
using System.Collections.Generic;
using System.Linq;
using RDR2;
using RDR2.Native;
using RDR2Coop.Net;
using Keys = System.Windows.Forms.Keys;

namespace RDR2Coop.Mod
{
    sealed class ConversationTest
    {
        public Keys Key = Keys.None;
        string[] _roots = { "WNT1_SHORT" };
        (string name, string model)[] _speakers = new (string, string)[0];
        bool _preload;
        string _player = "ARTHUR";
        int _pauseAt = -1, _skip;
        long _pausedMs = -1;
        bool _paused, _skipped;
        readonly List<(string name, int ped)> _cast = new List<(string, int)>();
        int _next, _step;   // 0 idle, 1 loading, 2 playing
        string _root;
        long _stepMs, _lastLogMs;
        int _lastLine = int.MinValue;
        readonly HashSet<string> _talked = new HashSet<string>();

        public void Configure(Ini ini)
        {
            _roots = ini.Get("Testing", "ConversationRoots", string.Join(",", _roots)).Split(',').Select(s => s.Trim()).Where(s => s.Length > 0).ToArray();
            _speakers = ini.Get("Testing", "ConversationSpeakers", "").Split(',').Select(x => x.Split(':')).Where(x => x.Length == 2)
                           .Select(x => (x[0].Trim(), x[1].Trim())).ToArray();
            _player = ini.Get("Testing", "ConversationPlayer", "ARTHUR").Trim();
            int.TryParse(ini.Get("Testing", "ConversationPauseAt", "-1"), out _pauseAt);
            int.TryParse(ini.Get("Testing", "ConversationSkip", "0"), out _skip);
            _preload = ini.Get("Testing", "ConversationPreload", "Yes").StartsWith("y", StringComparison.OrdinalIgnoreCase);
        }

        public bool OnKey(Keys k, long now)
        {
            if (Key == Keys.None || k != Key || _roots.Length == 0) return false;
            if (_step != 0) { Stop("stopped by the key"); return true; }
            _root = _roots[_next++ % _roots.Length];
            var me = Game.Player.Character;
            _cast.Clear(); _talked.Clear(); _lastLine = int.MinValue; _paused = _skipped = false; _pausedMs = -1;
            if (_player.Length > 0) _cast.Add((_player, PLAYER.PLAYER_PED_ID()));
            int i = 0;
            foreach (var (name, model) in _speakers)
            {
                if (model == "@player") { _cast.Add((name, PLAYER.PLAYER_PED_ID())); continue; }   // one ped under two names: does it voice both?
                uint hash = MISC.GET_HASH_KEY(model);
                if (!Peds.Load(hash)) { CoopScript.Log($"conversation test: model {model} won't load"); continue; }
                int ped = Peds.Spawn(hash, me.Position + me.ForwardVector * 2.5f + me.RightVector * (1.5f * i++ - 1f), me.Heading + 180f);
                if (ped != 0) _cast.Add((name, ped));
            }
            AUDIO._CLEAR_CONVERSATION_HISTORY_FOR_SCRIPTED_CONVERSATION(_root);
            bool created = AUDIO.CREATE_NEW_SCRIPTED_CONVERSATION(_root);
            foreach (var (name, ped) in _cast) AUDIO.ADD_PED_TO_CONVERSATION(_root, ped, name);
            if (_preload) AUDIO.PRELOAD_SCRIPT_CONVERSATION(_root, true, true, false);
            else AUDIO.START_SCRIPT_CONVERSATION(_root, true, true, false);
            _step = 1; _stepMs = _lastLogMs = now;
            CoopScript.Log($"conversation test: {_root} created {created}, speakers {string.Join(", ", _cast.Select(c => c.name))}, {(_preload ? "preloading" : "started")}");
            CoopScript.Say("Co-op test: conversation " + _root);
            return true;
        }

        public void Tick(long now)
        {
            if (_step == 0) return;
            if (_step == 1)
            {
                bool loaded = AUDIO.IS_SCRIPTED_CONVERSATION_LOADED(_root);
                if (_preload && loaded) { AUDIO.START_PRELOADED_CONVERSATION(_root); CoopScript.Log($"conversation test: {_root} loaded after {now - _stepMs} ms, started"); }
                if (!_preload || loaded) { _step = 2; _stepMs = now; return; }
                if (now - _stepMs > 10000) Stop($"{_root} didn't load in 10 s (created {AUDIO._IS_SCRIPTED_CONVERSATION_CREATED(_root)})");
                return;
            }
            bool playing = AUDIO.IS_SCRIPTED_CONVERSATION_PLAYING(_root);
            int line = AUDIO.GET_CURRENT_SCRIPTED_CONVERSATION_LINE(_root);
            if (!_skipped && _skip > 0 && line >= 0)
            {
                _skipped = true;
                for (int k = 0; k < _skip; k++) AUDIO.SKIP_TO_NEXT_SCRIPTED_CONVERSATION_LINE(_root);
                CoopScript.Log($"conversation test: skipped {_skip} line(s) from line {line}; now line {AUDIO.GET_CURRENT_SCRIPTED_CONVERSATION_LINE(_root)}");
            }
            if (!_paused && _pauseAt >= 0 && line == _pauseAt)
            {
                _paused = true; _pausedMs = now;
                AUDIO.PAUSE_SCRIPTED_CONVERSATION(_root, true, true, false, true);
                CoopScript.Log($"conversation test: paused at line {line}");
            }
            if (_pausedMs >= 0)
            {
                if (now - _pausedMs < 3000) { _stepMs = now; return; }
                _pausedMs = -1;
                CoopScript.Log($"conversation test: before restart line {AUDIO.GET_CURRENT_SCRIPTED_CONVERSATION_LINE(_root)}, playing {AUDIO.IS_SCRIPTED_CONVERSATION_PLAYING(_root)}");
                AUDIO.RESTART_SCRIPTED_CONVERSATION(_root);
                _stepMs = now; _lastLine = int.MinValue;
                CoopScript.Log("conversation test: restarted");
                return;
            }
            foreach (var (name, ped) in _cast) if (AUDIO.IS_ANY_SPEECH_PLAYING(ped) && _talked.Add(name)) CoopScript.Log($"conversation test: {name} talks (line {line}, {now - _stepMs} ms in)");
            if (line != _lastLine) { _lastLine = line; CoopScript.Log($"conversation test: {_root} line {line}, playing {playing}, any conversation {AUDIO._IS_ANY_CONVERSATION_PLAYING(false)}"); }
            if (!playing && now - _stepMs > 3000) { Stop($"{_root} ended after {now - _stepMs} ms; speakers heard: {(_talked.Count == 0 ? "none" : string.Join(", ", _talked))}"); return; }
            if (now - _stepMs > 120000) Stop($"{_root} still running after 2 min");
        }

        unsafe void Stop(string why)
        {
            CoopScript.Log("conversation test: " + why);
            CoopScript.Say("Co-op test: " + why);
            if (_root != null && AUDIO._IS_SCRIPTED_CONVERSATION_CREATED(_root)) AUDIO.STOP_SCRIPTED_CONVERSATION(_root, false, true);
            foreach (var (_, p) in _cast)
            {
                if (p == PLAYER.PLAYER_PED_ID()) continue;
                int h = p; ENTITY.SET_ENTITY_AS_MISSION_ENTITY(h, true, true); ENTITY.DELETE_ENTITY(&h);
            }
            _cast.Clear();
            _step = 0;
        }
    }
}
