using System;
using System.Diagnostics;
using System.Linq;
using RDR2Coop.Net;

// An opt-in simulated participant using the same job book and receipts as an in-game guest.
// Currency counters last for this executable's lifetime, including a deliberate reconnect.
sealed class BotJobs
{
    readonly Stopwatch _clock = Stopwatch.StartNew();
    readonly PosseJobBook _book = new PosseJobBook();
    bool _enabled;
    int _credits;
    long _cents;
    PosseJobKind? _requested;
    byte _requester;

    public void NewConnection() { _book.Clear(); _requested = null; _requester = 0; }
    public void Receive(byte from, string text)
    {
        if (_enabled) _book.Receive(from, text, _clock.ElapsedMilliseconds);
    }

    void Context(ServerLink link, PlayerState? state, long now)
    {
        bool story = state.HasValue && (state.Value.Flags & StateFlags.InMission) != 0;
        _book.Context(link.MyId, link.HostId, link.Roster.Select(r => r.Id), story, now);
    }
    public void Tick(ServerLink link, PlayerState? state)
    {
        if (!_enabled) return;
        long now = _clock.ElapsedMilliseconds;
        Context(link, state, now);
        if (link.IAmHost)
        {
            var request = _book.TakeRequest(out byte from);
            if (request.HasValue) { _requested = request; _requester = from; }
        }
        foreach (var p in _book.Outgoing(now, Credit)) link.SendNotice(p.To, NoticeKind.PosseJob, p.Text);
    }
    bool Credit(int cents) { _credits++; _cents += cents; return true; }

    public string Command(BotCommand cmd, BotReply reply, ServerLink link, PlayerState? state)
    {
        if (cmd.Start != null && cmd.Start != "hideout" && cmd.Start != "bounty") return "start must be hideout or bounty";
        _enabled = true;
        long now = _clock.ElapsedMilliseconds;
        Context(link, state, now);
        if (cmd.Start != null)
        {
            if (link.IAmHost) return "a guest requests a job from the game host";
            var kind = cmd.Start == "hideout" ? PosseJobKind.Hideout : PosseJobKind.Bounty;
            if (!_book.Request(kind, now)) return "a job request is unavailable";
        }
        reply.JobStage = _book.Stage.ToString(); reply.JobId = _book.Id;
        reply.JobRemaining = _book.Stage == PosseJobStage.Idle ? 0 : _book.Remaining;
        reply.JobCredits = _credits; reply.JobCents = _cents;
        if (_book.Stage != PosseJobStage.Idle)
        {
            reply.JobKind = _book.Kind.ToString();
            reply.JobCamp = Point(_book.Camp); reply.JobDrop = Point(_book.Drop);
        }
        if (link.IAmHost && _requested.HasValue)
        { reply.JobRequested = _requested.Value.ToString(); reply.JobRequester = _requester; }
        return null;
    }
    static float[] Point(Vec3 p) => new[] { p.X, p.Y, p.Z };
}
