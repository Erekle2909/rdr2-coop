// Companion play in the host's story missions (0.9.0-beta.8.6, Mod/MissionCompanion.cs).
// Story missions are scripted for the player plus companions (Dutch, Bill...): while the host
// runs a mission and party members are near, each guest takes one companion over — the host's
// game drives that mission ped after the guest's own player state, so the mission still sees
// exactly its cast and the guest rides, shoots and brawls as the companion. The companion leaves
// the host's world stream meanwhile (the guest's own stand-in carries the picture for everyone
// else), so the assignment only has to be the same on every game: this pure pairing is all the
// wire needs beyond a NoticeKind.Companion "you play <name>" line.
using System.Collections.Generic;

namespace RDR2Coop.Net
{
    public static class Companion
    {
        public static List<KeyValuePair<byte, int>> Assign(IReadOnlyList<byte> guests, IReadOnlyList<int> companions) =>
            Assign(guests, companions, null);

        public static List<KeyValuePair<byte, int>> Assign(IReadOnlyList<byte> guests, IReadOnlyList<int> companions,
                                                           System.Func<byte, int> currentPed)
        {
            var waiting = new SortedSet<byte>(guests);
            var available = new SortedSet<int>(companions);
            var pairs = new List<KeyValuePair<byte, int>>(System.Math.Min(waiting.Count, available.Count));

            // Reserve surviving pairs before a newly arrived guest can claim another guest's companion.
            if (currentPed != null)
            {
                foreach (byte guest in waiting)
                {
                    int ped = currentPed(guest);
                    if (ped != 0 && available.Remove(ped))
                        pairs.Add(new KeyValuePair<byte, int>(guest, ped));
                }
                foreach (var pair in pairs) waiting.Remove(pair.Key);
            }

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
