using System;
using System.Collections.Generic;
using System.Linq;

namespace RDR2Coop.Net
{
    // Sample on the game thread. Alert counts survive recovery so a soak can detect a transient failure.
    public sealed class CoopWatchdog
    {
        readonly Dictionary<string, long> _since = new Dictionary<string, long>();
        readonly HashSet<string> _active = new HashSet<string>();
        long _last = -1, _poolAt = -1;
        int _oldExcess, _oldHidden, _mirrorGrowth, _hiddenGrowth;
        public int AlertCount { get; private set; }
        public IEnumerable<string> Active => _active.OrderBy(k => k);
        public string LastAlert { get; private set; }

        public void Sample(long now, bool unexpectedBlack, bool guardWithoutHost, int mirrors, int expected, int hidden,
                           IDictionary<byte, float> puppetDistances)
        {
            if (_last != -1 && now - _last > 2000)
            {
                _since.Clear();
                _active.Clear();
                _poolAt = -1;
            }
            _last = now;
            Hold("blackScreen", unexpectedBlack, now, 12000);
            // HostWorld allows a 30 s reconnect grace, then a 90 s restore and a 15 s retry.
            Hold("saveGuard", guardWithoutHost, now, 135000);
            var drift = new HashSet<string>();
            foreach (var pair in puppetDistances)
            {
                string key = "puppetDrift/" + pair.Key;
                drift.Add(key);
                Hold(key, pair.Value > 15f, now, 3000);
            }
            foreach (string key in _since.Keys.Where(k => k.StartsWith("puppetDrift/", StringComparison.Ordinal) && !drift.Contains(k)).ToArray())
                Hold(key, false, now, 0);

            int excess = Math.Max(0, mirrors - expected);
            if (_poolAt < 0)
            {
                _poolAt = now; _oldExcess = excess; _oldHidden = hidden;
                _mirrorGrowth = _hiddenGrowth = 0;
            }
            if (now - _poolAt < 5000) return;
            _mirrorGrowth = excess > _oldExcess ? _mirrorGrowth + 1 : 0;
            _hiddenGrowth = hidden > _oldHidden ? _hiddenGrowth + 1 : 0;
            // Four consecutive growing windows distinguish retained pools from the initial town/mission population.
            Hold("mirrorPoolGrowth", _mirrorGrowth >= 4 && excess >= 16, now, 0);
            Hold("hiddenPedPoolGrowth", _hiddenGrowth >= 4 && hidden >= 24, now, 0);
            _poolAt = now; _oldExcess = excess; _oldHidden = hidden;
        }

        void Hold(string key, bool condition, long now, long threshold)
        {
            if (!condition) { _since.Remove(key); _active.Remove(key); return; }
            if (!_since.TryGetValue(key, out long start)) _since[key] = start = now;
            if (now - start < threshold || !_active.Add(key)) return;
            AlertCount++;
            LastAlert = key;
        }
    }
}
