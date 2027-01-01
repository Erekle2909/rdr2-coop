namespace RDR2Coop.Net
{
    // Our greetings and taunts to one copy (MirrorWorld.TalkScan). One reaches us twice: as the key press, and as the
    // copy's answer, which starts a moment later and can last seconds. The owner hears of it once; taunts are counted
    // there (three start a fight).
    public sealed class TalkTurn
    {
        public const float Reach = 30f;       // the widest interaction range the game's own scripts set
        public const int PressGapMs = 1000;   // presses closer together are one
        public const int AnswerGapMs = 4000;  // an answer this soon after something we told belongs to it

        long _toldMs;
        bool _told;
        ActionKind? _answering;

        // The greet or antagonize key on it. True: tell the owner.
        public bool Pressed(long now) => Tell(now, PressGapMs);

        // What it answers right now (null: nothing), asked every scan. True: tell the owner.
        public bool Answering(ActionKind? kind, long now)
        {
            bool started = kind != null && kind != _answering;
            _answering = kind;
            return started && Tell(now, AnswerGapMs);
        }

        bool Tell(long now, int gap)
        {
            if (_told && now - _toldMs < gap) return false;
            _told = true;
            _toldMs = now;
            return true;
        }
    }
}
