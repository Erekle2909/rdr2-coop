// The card at the end of a main story mission (rules: src/Net/MissionCard.cs). The host tracks the
// mission it runs and, when the save says it was won, sends the card to the party at once and twice
// more (a notice can be lost); everyone in the party shows the one their host sent, and the host shows
// its own too. Title and lines sit at the top of the middle 16:9 area, clear of the posse HUD at 845.
// Off with [Visuals] MissionCard=No (a host with it off still sends it).
using System;
using System.Drawing;
using RDR2Coop.Net;

namespace RDR2Coop.Mod
{
    sealed class MissionCards
    {
        const float Left = 450f, Top = 60f, Width = 380f;
        static readonly Color Paper = Color.FromArgb(255, 240, 232, 213), Gold = Color.FromArgb(255, 224, 195, 131),
                              Ink = Color.FromArgb(184, 19, 17, 15);
        static readonly Random Rng = new Random();

        readonly MissionRun _run = new MissionRun();
        readonly CardShow _show = new CardShow();
        readonly Func<string, bool> _done = MissionProbe.Done;
        uint _nextId = (uint)Rng.Next(1, int.MaxValue);
        MissionCard? _outbox;   // the host's card, still being sent for lost packets
        int _resends;
        long _nextResend;

        /// <summary>This game is tracking a main story mission: the kill count runs while it is on.</summary>
        public static bool Tracking { get; private set; }

        static bool _hooked;
        static MissionCards _live;

        public MissionCards()
        {
            _live = this;
            if (!_hooked) { _hooked = true; Kills.Killed += OnKill; }   // the fork's habit: one static hook, the live instance fed
        }

        // Every person the host's game credits, to any player: the whole posse's kills for the card.
        static void OnKill(byte player, bool human, uint model, bool head)
        {
            if (human) _live?._run.Kill(head);
        }

        public void Paid(int cents) => _run.Paid(cents);

        /// <summary>Host, every tick (after the party's own tick, so the last payment is counted).</summary>
        public void HostTick(ServerLink link, MissionParty party, string running, long now)
        {
            if (!link.IAmHost || !party.IsHosting || !MissionProbe.GlobalsOk)   // no globals: no honor baseline, so no card
            {
                if (_run.Active) _run.Clear();
                _outbox = null; _resends = 0; _nextResend = 0;   // a resend must not reach the next party
                Tracking = false;
                return;
            }
            string mission = running != null && MissionProbe.Known(running) ? running : null;
            int honor = MissionProbe.GlobalsOk ? MissionProbe.GInt(MissionProbe.HonorGlobal) : 0;
            var card = _run.Tick(mission, _done, honor, now);
            if (card.HasValue && party.Members.Count > 0) Post(link, card.Value, now);   // alone there is nobody to tell
            if (_outbox.HasValue && now >= _nextResend) Resend(link, now);
            Tracking = _run.Active;
        }

        void Post(ServerLink link, MissionCard card, long now)
        {
            card.Id = NextId();
            _outbox = card;
            _resends = 0;
            _nextResend = now + 400;
            Broadcast(link, card);
            _show.Offer(card, now);
            CoopScript.Log($"mission card: {card.Seconds}s, {card.Kills} kills ({card.Heads} headshots), ${card.Cents / 100.0:0.00} each, honor {card.Honor}");
        }

        void Resend(ServerLink link, long now)
        {
            Broadcast(link, _outbox.Value);
            _resends++;
            if (_resends < 2) _nextResend = now + 800;
            else { _outbox = null; _nextResend = 0; }
        }

        static void Broadcast(ServerLink link, MissionCard card) =>
            link.SendNotice(Protocol.Broadcast, NoticeKind.MissionCard, card.Write());

        uint NextId()
        {
            uint id = ++_nextId;
            if (id == 0) id = ++_nextId;   // 0 is "no card"
            return id;
        }

        /// <summary>A guest: the host's card, from the host, for a party member.</summary>
        public void OnNotice(byte from, string text, ServerLink link, bool member, long now)
        {
            if (link.IAmHost || !member || from != link.HostId) return;
            if (!MissionCard.Read(text, out var card)) return;
            if (_show.Offer(card, now)) CoopScript.Log($"mission card from {link.NameOf(from)}: {card.Seconds}s, {card.Kills} kills");
        }

        /// <summary>Every tick: the card while it is up and the screen can take it.</summary>
        public void Draw(bool canShow, long now)
        {
            if (!Visuals.MissionCard) { _show.Clear(); return; }
            var card = _show.Tick(canShow, now);
            if (!card.HasValue) return;
            var lines = card.Value.Lines();
            float height = 40f + lines.Count * 22f;
            Ui.Centered(true);
            try
            {
                Ui.Box(Left, Top, Width, height, Ink);
                Ui.TextCentredAt("MISSION COMPLETE", Left + Width / 2f, Top + 8f, 0.36f, Gold, Ui.TitleFont);
                for (int i = 0; i < lines.Count; i++)
                    Ui.TextCentredAt(lines[i], Left + Width / 2f, Top + 32f + i * 22f, 0.3f, Paper, Ui.TitleFont);
            }
            finally { Ui.Centered(false); }
        }

        public void Clear()
        {
            _run.Clear();
            _show.Clear();
            _outbox = null;
            _resends = 0;
            _nextResend = 0;
            Tracking = false;
        }
    }
}
