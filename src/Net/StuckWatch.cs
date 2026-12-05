// Says when a steered character has stopped making progress towards the place it was sent (Mod/Peds.cs): a partner or
// an NPC that walks on the spot against something only this game has (a closed door, a cart, a fence: #98, BigCheese
// 0.9.1-beta.4). Pure, so NetTests covers it. ForgetMs is ours: a character not steered for a while (a stand-in in a
// car, a mission person given its own task) starts over when it's sent somewhere again, instead of teleporting at once.
using System.Collections.Generic;

namespace RDR2Coop.Net
{
    public sealed class StuckWatch
    {
        public const int StuckMs = 1500, ForgetMs = 1200, MaxTracked = 256;
        public const float Gap = 1.5f, Moved = 0.3f;

        struct Seen { public Vec3 At; public long Since, Checked; }
        readonly Dictionary<int, Seen> _seen = new Dictionary<int, Seen>();

        /// <summary>True once the character kept Gap or more from where it's sent and moved less than Moved for StuckMs.</summary>
        public bool Check(int id, Vec3 at, float gap, long now)
        {
            if (gap < Gap || !_seen.TryGetValue(id, out var s) || now - s.Checked > ForgetMs || Vec3.Distance(at, s.At) > Moved)
            {
                if (_seen.Count > MaxTracked) _seen.Clear();
                _seen[id] = new Seen { At = at, Since = now, Checked = now };
                return false;
            }
            if (now - s.Since < StuckMs) { s.Checked = now; _seen[id] = s; return false; }
            _seen.Remove(id);
            return true;
        }
    }
}
