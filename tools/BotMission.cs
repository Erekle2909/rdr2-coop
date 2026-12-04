using System.Collections.Generic;
using System.Linq;
using RDR2Coop.Net;

// Observes the same host notices that a game client receives. A start here means a
// scene notice reached the peer; only a game client can confirm rendered playback.
sealed class BotMission
{
    readonly CutsceneInbox _scene = new CutsceneInbox();
    readonly GuestObjectiveText _text = new GuestObjectiveText();
    uint _party;
    bool _confirmed;
    int _starts, _ends, _objectiveUpdates;
    List<Vec3> _goals = new List<Vec3>();
    List<Objective> _markers = new List<Objective>();

    public void Party(byte me, PartyMsg message)
    {
        if (message.Kind == PartyKind.Invite && _party != message.PartyId)
        {
            _scene.Clear();
            _text.SelectHost(0);
            _goals.Clear();
            _starts = _ends = _objectiveUpdates = 0;
            _party = message.PartyId;
            _confirmed = false;
        }
        else if (_party != 0 && message.PartyId == _party)
        {
            if (message.Kind == PartyKind.Members)
                _confirmed = message.Members != null && message.Members.Contains(me);
            else if (message.Kind == PartyKind.End)
            {
                _party = 0;
                _confirmed = false;
            }
        }
    }

    public void Notice(byte host, NoticeMsg notice, long now)
    {
        switch (notice.Kind)
        {
            case NoticeKind.Cutscene:
                var last = _scene.Last;
                var message = CutsceneMsg.Read(notice.Text);
                if (!_scene.Accept(message)) break;
                if (message.End)
                {
                    if (last == null || !last.End || last.Run != message.Run || last.Label != message.Label) _ends++;
                }
                else if (last == null || last.End || last.Run != message.Run || last.Label != message.Label) _starts++;
                break;
            case NoticeKind.MissionStep:
                _markers = MissionMarkers.Parse(notice.Text, 8f);
                break;
            case NoticeKind.Objective:
                var goals = Objectives.Decode(notice.Text);
                if (goals == null) break;
                _goals = goals;
                _objectiveUpdates++;
                break;
            case NoticeKind.ObjectiveText:
                _text.Receive(host, host, notice.Text, now);
                break;
        }
    }

    public string Command(string command, BotReply reply, ServerLink link, long now)
    {
        if (command == "arrive")
        {
            if (link.IAmHost || !_confirmed || _party == 0) return "arrival needs a guest in the host's mission party";
            link.SendParty(new PartyMsg { Kind = PartyKind.AtObjective, PartyId = _party });
        }
        reply.PartyId = _party;
        reply.PartyConfirmed = _confirmed;
        reply.Scene = _scene.Last?.Label;
        reply.Run = _scene.Last?.Run;
        reply.Sequence = _scene.Last?.Sequence;
        reply.SceneEnded = _scene.Last?.End;
        reply.SceneStarts = _starts;
        reply.SceneEnds = _ends;
        reply.Objectives = _goals.Select(Coordinates).ToArray();
        reply.ObjectiveUpdates = _objectiveUpdates;
        reply.ObjectiveText = _text.Display(_party != 0, now);
        reply.MissionMarkers = _markers.Select(m => Coordinates(m.Position)).ToArray();
        return null;
    }

    static float[] Coordinates(Vec3 at) => new[] { at.X, at.Y, at.Z };
}
