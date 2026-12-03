// Invariant checks for automated runs ([Testing] Watchdog=Yes, or on with the dev bridge): fed one sample a second,
// says when something is wrong that no single test asked about. No game calls here: Mod/DevBridge.cs takes the samples.
using System;
using System.Collections.Generic;
using System.Globalization;

namespace RDR2Coop.Net
{
    public struct WatchSample
    {
        public long NowMs;
        public bool ScreenFaded;      // faded out (or fading) black
        public bool SceneExpected;    // a cutscene, a mission scene, a story swap or a loading screen: black is fine then
        public int Mirrors;           // copies of other games' people we hold
        public int Hidden;            // our own people hidden behind those copies
        public bool SaveGuardStuck;   // saves still guarded with no host story to be in
        public int TickErrors;        // errors in the tick since the mod started
        public List<PuppetSample> Puppets;
    }

    public struct PuppetSample
    {
        public byte Id;
        public float Drift;       // metres between the stand-in and the partner's last position
        public long HeardAgeMs;   // how old that position is
    }

    public sealed class WatchViolation
    {
        public long AtMs;
        public string Rule, Detail;
        public override string ToString() => Rule + ": " + Detail;
    }

    public sealed class Watchdog
    {
        public const int BlackScreenMs = 12000;
        public const float DriftMetres = 15f;
        public const int DriftMs = 3000, FreshMs = 1000;
        public const int SaveGuardMs = 60000;
        /// <summary>A pool "climbs" when, across this window, it grew by ClimbBy or more, ends at ClimbFloor or more,
        /// and never fell by more than ClimbSlack on the way (the beta.18 hidden-people leak: 22 -> 106 -> 161).</summary>
        public const int ClimbWindowMs = 120000, ClimbBy = 40, ClimbFloor = 60, ClimbSlack = 5;
        const int Keep = 50;

        long _blackSince = -1, _guardSince = -1;
        bool _blackSaid, _guardSaid;
        int _errors = -1;
        readonly Dictionary<byte, long> _driftSince = new Dictionary<byte, long>();
        readonly HashSet<byte> _driftSaid = new HashSet<byte>();
        readonly Queue<(long t, int mirrors, int hidden)> _pools = new Queue<(long, int, int)>();
        long _mirrorSaidMs = long.MinValue / 2, _hiddenSaidMs = long.MinValue / 2;
        readonly List<WatchViolation> _all = new List<WatchViolation>();

        public int Total { get; private set; }
        /// <summary>How long the screen has been black outside any scene, as of the last sample (0 when it isn't).</summary>
        public long BlackForMs { get; private set; }
        public IReadOnlyList<WatchViolation> Recent => _all;

        /// <summary>The new violations this sample shows (each problem once, until it clears).</summary>
        public List<WatchViolation> Feed(WatchSample s)
        {
            var found = new List<WatchViolation>();

            // A black screen with nothing that should make it black.
            if (s.ScreenFaded && !s.SceneExpected)
            {
                if (_blackSince < 0) _blackSince = s.NowMs;
                if (!_blackSaid && s.NowMs - _blackSince > BlackScreenMs)
                {
                    _blackSaid = true;
                    Add(found, s.NowMs, "black_screen", $"screen black {(s.NowMs - _blackSince) / 1000} s outside any cutscene");
                }
            }
            else { _blackSince = -1; _blackSaid = false; }
            BlackForMs = _blackSince < 0 ? 0 : s.NowMs - _blackSince;

            // Pools that only grow.
            _pools.Enqueue((s.NowMs, s.Mirrors, s.Hidden));
            while (_pools.Count > 0 && s.NowMs - _pools.Peek().t > ClimbWindowMs) _pools.Dequeue();
            if (_pools.Count > 1 && s.NowMs - _pools.Peek().t >= ClimbWindowMs * 3 / 4)
            {
                if (Climbs(true) && s.NowMs - _mirrorSaidMs > ClimbWindowMs)
                {
                    _mirrorSaidMs = s.NowMs;
                    Add(found, s.NowMs, "mirror_pool_climb", $"mirrors {_pools.Peek().mirrors} -> {s.Mirrors} in {ClimbWindowMs / 1000} s, never falling");
                }
                if (Climbs(false) && s.NowMs - _hiddenSaidMs > ClimbWindowMs)
                {
                    _hiddenSaidMs = s.NowMs;
                    Add(found, s.NowMs, "hidden_pool_climb", $"hidden people {_pools.Peek().hidden} -> {s.Hidden} in {ClimbWindowMs / 1000} s, never falling");
                }
            }

            // A stand-in far from where its player says they are, while their positions keep arriving.
            var present = new HashSet<byte>();
            foreach (var p in s.Puppets ?? new List<PuppetSample>())
            {
                present.Add(p.Id);
                bool off = p.HeardAgeMs <= FreshMs && p.Drift > DriftMetres;
                if (!off) { _driftSince.Remove(p.Id); _driftSaid.Remove(p.Id); continue; }
                if (!_driftSince.TryGetValue(p.Id, out long since)) _driftSince[p.Id] = since = s.NowMs;
                if (!_driftSaid.Contains(p.Id) && s.NowMs - since > DriftMs)
                {
                    _driftSaid.Add(p.Id);
                    Add(found, s.NowMs, "puppet_drift", $"player {p.Id}'s stand-in {p.Drift.ToString("0.#", CultureInfo.InvariantCulture)} m off for {(s.NowMs - since) / 1000} s");
                }
            }
            foreach (byte gone in new List<byte>(_driftSince.Keys)) if (!present.Contains(gone)) { _driftSince.Remove(gone); _driftSaid.Remove(gone); }

            // Saves guarded with no host story.
            if (s.SaveGuardStuck)
            {
                if (_guardSince < 0) _guardSince = s.NowMs;
                if (!_guardSaid && s.NowMs - _guardSince > SaveGuardMs)
                {
                    _guardSaid = true;
                    Add(found, s.NowMs, "saveguard_stuck", $"saves still guarded {(s.NowMs - _guardSince) / 1000} s after leaving the host's story");
                }
            }
            else { _guardSince = -1; _guardSaid = false; }

            // Errors in the tick.
            if (_errors >= 0 && s.TickErrors > _errors)
                Add(found, s.NowMs, "tick_error", $"{s.TickErrors - _errors} new error(s) in the tick (see RDR2Coop.log)");
            _errors = s.TickErrors;

            return found;
        }

        bool Climbs(bool mirrors)
        {
            int first = -1, last = 0, peak = 0;
            foreach (var p in _pools)
            {
                int v = mirrors ? p.mirrors : p.hidden;
                if (first < 0) { first = v; peak = v; }
                if (v > peak) peak = v;
                if (peak - v > ClimbSlack) return false;
                last = v;
            }
            return last - first >= ClimbBy && last >= ClimbFloor;
        }

        void Add(List<WatchViolation> found, long now, string rule, string detail)
        {
            var v = new WatchViolation { AtMs = now, Rule = rule, Detail = detail };
            found.Add(v);
            Total++;
            _all.Add(v);
            if (_all.Count > Keep) _all.RemoveAt(0);
        }
    }
}
