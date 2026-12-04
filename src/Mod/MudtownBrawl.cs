using RDR2.Native;
using RDR2Coop.Net;

namespace RDR2Coop.Mod
{
    // 1491.50 mudtown2.c, func_1291: sLocal_165[10 /*9*/] is Tommy and iLocal_1162 is
    // the street fight stage. The script tests his health at stages 1 and 6. Its later
    // reversals and mounted attacks depend on Arthur's native grapple animations.
    sealed class MudtownBrawl
    {
        const int TommySlot = 256, StageSlot = 1162;
        readonly ulong[] _slot = new ulong[1];
        uint _script, _model;
        int _lastThread, _lastActor, _lastStage, _before, _after;
        byte _guest;
        uint _sequence;
        long _crossings;

        public bool CanPunch(int actor, uint model) => model == TommyModel && Read(actor, out _, out _, out int stage) && TommyFight.TakesPunches(stage);
        uint TommyModel => _model != 0 ? _model : (_model = MISC.GET_HASH_KEY("CS_MUD2BIGGUY"));

        public bool Read(int target, out int thread, out int actor, out int stage)
        {
            thread = actor = stage = 0;
            if (!MissionProbe.GlobalsOk || !ScriptMemory.Ready) return false;
            if (target != 0 && ENTITY.GET_ENTITY_MODEL(target) != TommyModel) return false;
            if (_script == 0) _script = MISC.GET_HASH_KEY("mudtown2");
            thread = ScriptMemory.Read(_script, TommySlot, _slot);
            if (thread <= 0) return false;
            actor = (int)_slot[0];
            if ((target != 0 && actor != target) || !Peds.Exists(actor) || ENTITY.GET_ENTITY_MODEL(actor) != TommyModel
                || ScriptMemory.Read(_script, StageSlot, _slot) != thread) return false;
            stage = (int)_slot[0];
            return stage >= 1 && stage <= 15;
        }

        public void Observe(int thread, int actor, int stage, int before, int after, byte guest, uint sequence)
        {
            // Measured immediately on either side of applying this specific incoming hit on the host's script tick.
            if (thread <= 0 || !TommyFight.TakesPunches(stage) || before <= TommyFight.Threshold || after <= 0 || after > TommyFight.Threshold) return;
            _lastThread = thread;
            _lastActor = actor;
            _lastStage = stage;
            _before = before;
            _after = after;
            _guest = guest;
            _sequence = sequence;
            _crossings++;
        }

        public void Describe(Json j, OwnedWorld owner)
        {
            if (!Read(0, out int thread, out int actor, out int stage)) return;
            j.Key("tommy").Obj().Key("thread").Num(thread).Key("actor").Num(actor).Key("worldId").Num(owner.IdOf(actor))
                .Key("stage").Num(stage).Key("position").Vec(CoopScript.ToNet(Peds.Position(actor))).Key("model").Num(_model)
                .Key("health").Num(ENTITY.GET_ENTITY_HEALTH(actor)).Key("dead").Bool(ENTITY.IS_ENTITY_DEAD(actor))
                .Key("crossings").Num(_crossings);
            if (thread == _lastThread && actor == _lastActor)
                j.Key("lastPunch").Obj().Key("guest").Num(_guest).Key("sequence").Num(_sequence)
                    .Key("stage").Num(_lastStage).Key("before").Num(_before).Key("after").Num(_after).End();
            j.End();
        }
    }
}
