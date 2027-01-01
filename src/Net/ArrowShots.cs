using System;

namespace RDR2Coop.Net
{
    // A bow is readied, drawn and released, and the game's "is shooting" signal isn't proof that an arrow left: aiming
    // a bow without firing showed as arrow after arrow on partners' screens (report of 4 Dec). An arrow leaving is what
    // the game's own bow lesson (rcm_pearson1) waits for: the number of arrows goes down. So with a bow a shot is an
    // arrow fewer close to a shooting signal; either alone is not (a draw let down; arrows crafted with, sold or dropped).
    public sealed class ArrowShots
    {
        public const int WindowMs = 1000;   // how far apart the signal and the missing arrow may be, either one first
        const long Never = long.MinValue / 2;

        uint _type;              // the arrows on the string; each kind has its own count
        int _left;
        long _signalMs = Never, _fewerMs = Never;

        // Every frame with a bow in hand. type: the arrow kind it uses now; count: how many of a kind we carry.
        // True when an arrow left.
        public bool Fired(uint type, Func<uint, int> count, bool shooting, long now)
        {
            if (shooting) _signalMs = now;
            if (_type != 0)
            {
                // The kind it had a frame ago, before looking at a new one: the last fire arrow away, the bow goes back to plain ones.
                int left = count(_type);
                if (left < _left) _fewerMs = now;
                _left = left;
            }
            if (type != _type)
            {
                _type = type;
                _left = type != 0 ? count(type) : 0;
            }
            if (now - _fewerMs > WindowMs || now - _signalMs > WindowMs) return false;
            _fewerMs = Never;   // one shot per arrow
            return true;
        }

        // The bow was put away.
        public void Reset()
        {
            _type = 0;
            _left = 0;
            _signalMs = _fewerMs = Never;
        }
    }
}
