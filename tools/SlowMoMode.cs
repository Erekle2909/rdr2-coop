// FakePlayer's "slowmo" mode (shared slow motion): a 20 s cycle. From 5 s to 9 s it broadcasts its game at
// x0.35 every SlowMoShare.ResendMs, so the other game slows. On even cycles it sends x1 once at 9 s (the slow
// motion ended); on odd cycles it stays silent, like a game that crashed while slow. Prints each change.
using System;
using RDR2Coop.Net;

static class SlowMoMode
{
    const int CycleMs = 20000, StartMs = 5000, EndMs = 9000;
    static int _cycle = -1;
    static bool _on, _ended;
    static long _lastSend;

    public static void Tick(ServerLink link, long now)
    {
        int cycle = (int)(now / CycleMs), at = (int)(now % CycleMs);
        if (cycle != _cycle) { _cycle = cycle; _on = _ended = false; _lastSend = 0; }
        bool slow = at >= StartMs && at < EndMs;
        if (slow)
        {
            if (!_on) { _on = true; Console.WriteLine($"{DateTime.Now:HH:mm:ss} slowmo: on"); }
            if (now - _lastSend >= SlowMoShare.ResendMs)
            {
                link.SendNotice(Protocol.Broadcast, NoticeKind.SlowMo, SlowMoShare.Format(0.35f));
                _lastSend = now;
            }
        }
        else if (_on && !_ended)
        {
            _ended = true;
            if (cycle % 2 == 0)
            {
                link.SendNotice(Protocol.Broadcast, NoticeKind.SlowMo, SlowMoShare.Format(1f));
                Console.WriteLine($"{DateTime.Now:HH:mm:ss} slowmo: off");
            }
            else Console.WriteLine($"{DateTime.Now:HH:mm:ss} slowmo: gone silent");
        }
    }
}
