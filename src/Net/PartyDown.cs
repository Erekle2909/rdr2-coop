// Party down (the author, 26 Oct: a death in co-op should wait "until all party members are dead"): a downed
// player's game lets its own death happen only once every other player in the session is down or dead too.
using System.Collections.Generic;
using System.Linq;

namespace RDR2Coop.Net
{
    public static class PartyDown
    {
        /// <summary>Whether every other player is down (true for each who is); false with nobody else in the session.</summary>
        public static bool AllDown(IEnumerable<bool> othersDown)
        {
            var l = othersDown.ToList();
            return l.Count > 0 && l.All(d => d);
        }
    }

    // The story scripts count Retry Checkpoint selections per checkpoint. Publish the retry once the
    // same mission has given control back, keeping its serial in every host snapshot for loss recovery.
    public sealed class HostCheckpointRetries
    {
        public uint Serial { get; private set; } = 1; // zero is a host without checkpoint reporting
        public bool Pending => _pendingRecord != -1;
        int _pendingRecord = -1, _lastSelection;
        long _selectedAt;

        public void Observe(int record, int attempt, bool selected, bool playable, long now)
        {
            int selection = selected && record > 0 ? attempt : 0;
            if (selection > 0 && (selection != _lastSelection || record != _pendingRecord))
            {
                _pendingRecord = record;
                _selectedAt = now;
            }
            _lastSelection = selection;
            if (!Pending) return;
            if ((record > 0 && record != _pendingRecord) || now - _selectedAt > 180000)
                _pendingRecord = -1;
            else if (selection == 0 && record == _pendingRecord && playable)
            {
                if (++Serial == 0) Serial++;
                _pendingRecord = -1;
            }
        }
    }

    public sealed class GuestCheckpointRetries
    {
        byte _host;
        uint _party, _last;

        public bool Observe(byte host, uint party, uint serial)
        {
            if (party == 0 || _party != party || _host != host || _last == 0)
            {
                _host = host;
                _party = party;
                _last = serial;
                return false;
            }
            if (serial == 0 || unchecked((int)(serial - _last)) <= 0) return false;
            _last = serial;
            return true;
        }
    }
}
