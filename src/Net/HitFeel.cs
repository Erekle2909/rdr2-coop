// A guest sees a white crosshair marker on impact. A heavy hit can stagger a hostile copy.
// Only a receipt for that shot from the owner can turn the marker red.
using System;

namespace RDR2Coop.Net
{
    public static class KillGuess
    {
        /// <summary>How much more our damage has to be than what we think is left: the owner's NPC may be tougher than
        /// its model (a mission's named men are), and a wrong guess drops a man who then gets up again.</summary>
        public const float Margin = 1.25f;
        /// <summary>Hits still on their way to the owner count against the health it last told us, for this long.</summary>
        public const int PendingMs = 1500;

        /// <summary>What we think the owner's NPC has left: its last word on health (percent of its max), of the
        /// copy's own max health (the same model), less our hits it hasn't answered yet.</summary>
        public static int Left(byte healthPct, int estMaxHealth, int pendingDamage)
        {
            if (estMaxHealth <= 0) return int.MaxValue;   // unknown: never guess a kill
            return Math.Max(0, healthPct * estMaxHealth / 100 - Math.Max(0, pendingDamage));
        }

        /// <summary>Estimate whether an incoming hit warrants a local stagger. A head shot is applied as at least
        /// Hit.MaxDamage by the owner (OwnedWorld.ApplyHit).</summary>
        public static bool Kills(byte healthPct, int estMaxHealth, int pendingDamage, int damage, int bone)
        {
            if (damage <= 0 || healthPct == 0) return false;
            int dealt = bone == Hit.HeadBone ? Math.Max(damage, Hit.MaxDamage) : damage;
            int left = Left(healthPct, estMaxHealth, pendingDamage);
            if (left == int.MaxValue) return false;
            return dealt >= Math.Max(1, (int)Math.Ceiling(left * Margin));
        }
    }

    /// <summary>The crosshair marker: a hit shows briefly, a kill a little longer and in red.</summary>
    public sealed class HitMarkerState
    {
        public const int HitMs = 180, KillMs = 450;
        long _at = long.MinValue / 2;
        bool _kill;

        public void Hit(long now) { if (_kill && now - _at < KillMs) return; _at = now; _kill = false; }   // a kill on screen isn't cut short by a hit
        public void Kill(long now) { _at = now; _kill = true; }

        /// <summary>0..1 (0: nothing to draw), fading out over the marker's time; kill: draw it red.</summary>
        public float Alpha(long now, out bool kill)
        {
            kill = _kill;
            int len = _kill ? KillMs : HitMs;
            long age = now - _at;
            if (age < 0 || age >= len) return 0f;
            return 1f - (float)age / len;
        }
    }

    /// <summary>Per-minute guest impact counts and round-trip time for owner-confirmed kills.</summary>
    public sealed class HitFeelStats
    {
        public int Hits, Staggers, OwnerKills;
        long _confirmSum; int _confirmCount; int _confirmMax;

        public void Confirmed(int ms)
        {
            if (ms < 0 || ms > 10000) return;
            _confirmSum += ms; _confirmCount++; if (ms > _confirmMax) _confirmMax = ms;
        }

        public bool Any => Hits + Staggers + OwnerKills > 0;

        public string Line()
        {
            string delay = _confirmCount == 0 ? "-" : $"{_confirmSum / _confirmCount} ms (max {_confirmMax})";
            return $"combat feel: {Hits} hits sent, {Staggers} local staggers, {OwnerKills} kills confirmed by owner, receipt delay {delay}";
        }

        public void Reset() { Hits = Staggers = OwnerKills = 0; _confirmSum = 0; _confirmCount = 0; _confirmMax = 0; }
    }
}
