// Mission companion assignment runs on the host. Active roles take priority, followed by
// named roles from earlier in the same mission, then any remaining eligible mission allies.
using System;
using System.Collections.Generic;

namespace RDR2Coop.Net
{
    public sealed class CompanionRoles
    {
        readonly Dictionary<byte, string> _names = new Dictionary<byte, string>();
        uint _party;
        string _mission;

        // A different party or mission also invalidates any actors currently being driven.
        public bool SetMission(uint party, string mission)
        {
            if (party == 0 || string.IsNullOrEmpty(mission)) { party = 0; mission = null; }
            if (party == _party && string.Equals(mission, _mission, StringComparison.OrdinalIgnoreCase)) return false;
            _party = party;
            _mission = mission;
            _names.Clear();
            return true;
        }

        public void Remember(byte guest, string name)
        {
            if (_party != 0 && !string.IsNullOrEmpty(name)) _names[guest] = name;
        }

        public void Forget(byte guest) => _names.Remove(guest);

        public int PreferredPed(byte guest, IReadOnlyList<int> eligible, Func<int, string> nameOf)
        {
            if (!_names.TryGetValue(guest, out var name)) return 0;
            int found = 0;
            foreach (int ped in eligible)
            {
                if (!string.Equals(name, nameOf(ped), StringComparison.OrdinalIgnoreCase)) continue;
                if (found != 0 && found != ped) return 0;   // two actors have this name: let normal assignment decide
                found = ped;
            }
            return found;
        }
    }

    public static class Companion
    {
        public static List<KeyValuePair<byte, int>> Assign(IReadOnlyList<byte> guests, IReadOnlyList<int> companions) =>
            Assign(guests, companions, null, null);

        public static List<KeyValuePair<byte, int>> Assign(IReadOnlyList<byte> guests, IReadOnlyList<int> companions,
                                                           Func<byte, int> currentPed) =>
            Assign(guests, companions, currentPed, null);

        public static List<KeyValuePair<byte, int>> Assign(IReadOnlyList<byte> guests, IReadOnlyList<int> companions,
                                                           Func<byte, int> currentPed, Func<byte, int> preferredPed)
        {
            var waiting = new SortedSet<byte>(guests);
            var available = new SortedSet<int>(companions);
            var pairs = new List<KeyValuePair<byte, int>>(Math.Min(waiting.Count, available.Count));

            void Reserve(Func<byte, int> pick)
            {
                if (pick == null) return;
                foreach (byte guest in waiting)
                {
                    int ped = pick(guest);
                    if (ped != 0 && available.Remove(ped))
                        pairs.Add(new KeyValuePair<byte, int>(guest, ped));
                }
                foreach (var pair in pairs) waiting.Remove(pair.Key);
            }

            Reserve(currentPed);
            Reserve(preferredPed);
            foreach (byte guest in waiting)
            {
                if (available.Count == 0) break;
                int ped = available.Min;
                available.Remove(ped);
                pairs.Add(new KeyValuePair<byte, int>(guest, ped));
            }
            pairs.Sort((a, b) => a.Key.CompareTo(b.Key));
            return pairs;
        }
    }
}
