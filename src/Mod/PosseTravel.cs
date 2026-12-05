using System;
using System.Linq;
using Keys = System.Windows.Forms.Keys;
using RDR2;
using RDR2.Native;
using RDR2Coop.Net;

namespace RDR2Coop.Mod
{
    sealed class PosseTravel
    {
        readonly PosseTravelBook _vote = new PosseTravelBook();
        ulong _lastId;
        long _nextQuestion;

        /// <summary>A rest/travel vote is running (any seat): the mission ready check waits.</summary>
        public bool Voting => _vote.Voting;

        public void Clear() { _vote.Clear(); _nextQuestion = 0; }

        static bool Unavailable(bool blocked)
        {
            if (blocked || HUD.IS_PAUSE_MENU_ACTIVE() || CAM.IS_SCREEN_FADED_OUT() || CAM.IS_SCREEN_FADING_OUT()) return true;
            var me = Game.Player.Character;
            return me == null || !me.Exists() || me.IsDead || PED.IS_PED_IN_COMBAT(me.Handle, 0)
                || PED.IS_PED_IN_ANY_VEHICLE(me.Handle, false);
        }

        void Context(ServerLink link, bool blocked, long now) =>
            _vote.Context(link.MyId, link.HostId, link.Roster.Select(p => p.Id), blocked, now);

        public void Begin(ServerLink link, bool rest, bool blocked, long now)
        {
            if (link == null || link.State != LinkState.Connected || !link.IAmHost || link.Roster.Count < 2)
            { CoopScript.Note("Ready checks need a host and at least one partner."); return; }
            bool busy = Unavailable(blocked);
            Context(link, busy, now);
            if (busy) { CoopScript.Note("Finish your current activity before starting a ready check."); return; }
            Vec3? destination = null;
            if (!rest)
            {
                if (!MAP.IS_WAYPOINT_ACTIVE()) { CoopScript.Note("Place a map waypoint before starting posse fast travel."); return; }
                var at = MAP._GET_WAYPOINT_COORDS();
                destination = new Vec3(at.X, at.Y, PATHFIND.GET_APPROX_FLOOR_FOR_POINT(at.X, at.Y));
            }
            _lastId = Math.Max(_lastId + 1, (ulong)DateTime.UtcNow.Ticks);
            if (!_vote.Begin(_lastId, new TravelPlan(destination), busy, now))
                CoopScript.Note("A ready check is still active, or the waypoint is unavailable.");
        }

        public void OnNotice(byte from, string text, ServerLink link, bool blocked, long now)
        {
            if (link == null || link.State != LinkState.Connected) return;
            bool busy = Unavailable(blocked);
            Context(link, busy, now);
            _vote.Receive(from, text, busy, now);
        }

        public bool OnKey(Keys key, ServerLink link, bool blocked, long now)
        {
            if (!_vote.Asking || (key != Keys.Y && key != Keys.N) || link == null) return false;
            bool busy = Unavailable(blocked);
            Context(link, busy, now);
            return !busy && _vote.Answer(key == Keys.Y);
        }

        public void Tick(ServerLink link, bool blocked, long now)
        {
            if (link == null || link.State != LinkState.Connected) { Clear(); return; }
            bool busy = _vote.Voting && Unavailable(blocked);
            Context(link, busy, now);
            string packet = _vote.Outgoing(now, out byte to);
            if (packet != null) link.SendNotice(to, NoticeKind.ReadyCheck, packet);
            string note = _vote.TakeNote();
            if (note != null) CoopScript.Note(note);
            if (_vote.Asking && now >= _nextQuestion)
            {
                _nextQuestion = now + 3000;
                CoopScript.Say("Ready to " + _vote.Question + "?  Y / N");
            }
            var plan = _vote.TakeTransition();
            if (plan == null || Unavailable(blocked)) return;
            if (plan.Destination.HasValue)
            {
                // The host waypoint was fixed when everyone was asked. Space riders out on arrival.
                var at = plan.Destination.Value;
                int slot = link.Roster.OrderBy(p => p.Id).ToList().FindIndex(p => p.Id == link.MyId);
                var site = new Vec3(at.X + 2.5f * (slot % 2), at.Y + 2.5f * (slot / 2), at.Z);
                CoopScript.TravelTo(CoopScript.ToGame(site), "the posse waypoint");
            }
            else
            {
                if (link.IAmHost) CLOCK.ADVANCE_CLOCK_TIME_TO(6, 0, 0);  // EnvSync sends the new host clock to everyone
                CoopScript.Note("The posse rested until morning.");
            }
        }
    }
}
