// The ready-up question in the game (rules and messages: src/Net/ReadyCheck.cs). Host: when it comes near one of
// its mission markers (or picks "Ask who's ready" in the co-op menu), everyone in the party is asked if they're
// coming; the count shows and nobody is stopped from starting. Guest: the question, Y (ready, and brought to the
// host if far) or N (sits this mission out: no leash, no prompts). Everyone's game shows what the host says.
using System;
using System.Collections.Generic;
using RDR2;
using RDR2Coop.Net;

namespace RDR2Coop.Mod
{
    sealed class ReadyUp
    {
        static readonly Random Rng = new Random();
        ReadyHost _host = NewHost();
        readonly ReadyGuest _guest = new ReadyGuest();
        long _lastSay;
        int _lastCount = -1;

        static ReadyHost NewHost() => new ReadyHost((uint)Rng.Next(1, int.MaxValue));

        public bool Asking(long now) => _guest.Asking(now);

        /// <summary>Our own ready question is up (host): a travel vote waits.</summary>
        public bool HostAsking => _host.Open;

        /// <summary>We said N to this mission: the leash and the party's prompts leave us be.</summary>
        public bool SitOut(PlayerState? host) =>
            _guest.Answer == ReadyAnswer.Out && host.HasValue
            && (host.Value.Flags & (StateFlags.InMission | StateFlags.InCutscene)) != 0;

        /// <summary>Host, every tick. markers: where our mission markers are (MissionAssist).</summary>
        public void HostTick(ServerLink link, MissionParty party, IList<Objective> markers, bool free, long now)
        {
            float nearest = float.MaxValue;
            if (Sync.ReadyCheck && markers != null && markers.Count > 0)
            {
                var me = CoopScript.ToNet(Game.Player.Character.Position);
                foreach (var m in markers)
                {
                    float dx = m.Position.X - me.X, dy = m.Position.Y - me.Y;
                    float d = (float)Math.Sqrt(dx * dx + dy * dy);
                    if (d < nearest) nearest = d;
                }
            }
            var members = new List<byte>(party.Members);
            string text = _host.Tick(nearest, free, MissionProbe.StoryMission, members, now);
            if (text == null) return;
            link.SendNotice(Protocol.Broadcast, NoticeKind.Ready, text);
            int total = members.Count + 1;
            if (text.StartsWith("ask"))
            {
                if (_host.ReadyCount == _lastCount) return;
                _lastCount = _host.ReadyCount;
                Say($"Co-op: {_host.ReadyCount}/{total} ready - you can start any time");
                return;
            }
            _lastCount = -1;
            Say($"Co-op: ready check over - {_host.ReadyCount}/{total} ready");
        }

        /// <summary>Guest, every tick. canAnswer: not down, not in an activity.</summary>
        public void GuestTick(ServerLink link, MissionParty party, bool canAnswer, long now)
        {
            if (!party.IsMember) { _guest.Reset(); return; }
            string answer = _guest.Tick(link.MyId, now);
            if (answer != null) link.SendNotice(link.HostId, NoticeKind.Ready, answer);
            if (!canAnswer || !_guest.Asking(now) || now - _lastSay < 2500) return;
            _lastSay = now;
            Say($"Co-op: {link.NameOf(link.HostId)} is about to start a mission ({_guest.ReadyCount}/{_guest.Total} ready) - Y: ready, N: sit this one out ({_guest.SecondsLeft(now)} s)");
        }

        public void OnNotice(byte from, string text, ServerLink link, MissionParty party, long now)
        {
            if (link.IAmHost) { _host.OnAnswer(from, text, new List<byte>(party.Members)); return; }   // answers come from guests
            if (from != link.HostId) return;
            _guest.OnNotice(text, now);
        }

        /// <summary>Y or N while the question is up. True when the key was ours.</summary>
        public bool OnKey(System.Windows.Forms.Keys key, MissionParty party, long now)
        {
            if (key == System.Windows.Forms.Keys.Y && _guest.Reply(ReadyAnswer.Ready, now))
            {
                party.BringToHost();
                Say("Co-op: you're ready");
                return true;
            }
            if (key == System.Windows.Forms.Keys.N && _guest.Reply(ReadyAnswer.Out, now))
            {
                Say("Co-op: sitting this mission out");
                return true;
            }
            return false;
        }

        /// <summary>Host, from the co-op menu: asks now, whatever the markers.</summary>
        public void Ask(long now) => _host.Ask(now);

        public void Clear()
        {
            _host = NewHost();
            _guest.Reset();
            _lastCount = -1;
        }

        static void Say(string text) { if (!TableGames.Hold(text)) Feed.Say(text); }
    }
}
