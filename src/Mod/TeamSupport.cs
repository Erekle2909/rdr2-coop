using System;
using System.Collections.Generic;
using System.Drawing;
using System.Linq;
using RDR2.Native;
using RDR2Coop.Net;

namespace RDR2Coop.Mod
{
    sealed class TeamSupport
    {
        readonly Queue<(byte id, string text)> _inbox = new Queue<(byte, string)>();
        readonly Dictionary<byte,long> _legacyNear = new Dictionary<byte,long>();
        readonly HashSet<byte> _modernHelpers = new HashSet<byte>();
        ReviveClock _incoming = new ReviveClock();
        SupplyExchange _supplies;
        ServerLink _link;
        PlayerState _self;
        Func<byte, PlayerState?> _peers;
        DownState _down;
        byte _target, _ackPeer, _selfId;
        ulong _token, _ackToken;
        uint _episode, _scenario;
        int _actor, _health;
        Vec3 _start, _helperStart;
        long _started, _beat, _now, _networkAt, _ackUntil, _lastFrame = -1;
        bool _legacySent;
        public string Phase => _target != 0 ? "helping" : _incoming.Helper != 0 ? "receiving" : "idle";
        public byte PartnerId => _target != 0 ? _target : _incoming.Helper;
        public long ElapsedMs => _target != 0 ? Math.Max(0, _now - _started) : _incoming.Helper != 0 ? Math.Max(0, _now - _incoming.Started) : 0;
        public long LastCompletedMs { get; private set; }
        public bool Animating => _actor != 0 && Peds.Exists(_actor) && _scenario != 0 && PED.IS_PED_USING_SCENARIO_HASH(_actor, _scenario);

        static ulong NewToken() => BitConverter.ToUInt64(Guid.NewGuid().ToByteArray(), 0) | 1UL;
        public void OnNotice(byte from, string text)
        {
            if (_inbox.Count < 64 && text != null && text.Length <= 56) _inbox.Enqueue((from, text));
        }
        bool Scene => TableGames.Busy || Activities.Busy || MissionProbe.InMissionScene || Cutscenes.Active;
        PlayerState? Partner(byte peer) => peer == 0 || peer == _link?.MyId ? null : _peers?.Invoke(peer);
        bool CanHelp(byte peer)
        {
            var p = Partner(peer);
            return p.HasValue && !_down.IsDown && !Scene && SupportRules.Nearby(_self, p.Value, true);
        }
        bool CanReceiveRevive(byte peer)
        {
            var p = Partner(peer);
            if (!p.HasValue || !_down.IsDown || Scene) return false;
            var me = _self; me.Flags |= StateFlags.Downed;
            return SupportRules.Nearby(p.Value, me, true);
        }
        bool CanTrade(byte peer)
        {
            var p = Partner(peer);
            return p.HasValue && !_down.IsDown && !Scene && SupportRules.Nearby(_self, p.Value, false)
                && _self.Velocity.Length < 1.2f && p.Value.Velocity.Length < 1.2f;
        }
        string Name(byte peer) => new string(NameTag.Clean(_link.NameOf(peer)).Where(c => !char.IsControl(c) && c != '~' && c != '<' && c != '>').ToArray());
        void Send(SupplyExchange.Message? value)
        { if (value.HasValue) _link.SendNotice(value.Value.To, NoticeKind.TeamSupport, value.Value.Text); }
        void Signal(byte peer, char kind, ulong token) => _link.SendNotice(peer, NoticeKind.TeamSupport, SupportRules.Revive(peer, kind, token));

        public void Interact(byte downedTarget)
        {
            if (_link == null || _down == null) return;
            if (_target != 0) { Cancel(true); return; }
            if (downedTarget != 0)
            {
                if (!CanHelp(downedTarget) || !SupportRules.Steady(_self, _self.Position)) return;
                _target = downedTarget; _token = NewToken(); _started = _now; _beat = _now; _start = _self.Position; _legacySent = false;
                _actor = PLAYER.PLAYER_PED_ID(); _health = ENTITY.GET_ENTITY_HEALTH(_actor);
                var other = Partner(_target).Value.Position;
                float heading = MISC.GET_HEADING_FROM_VECTOR_2D(other.X - _start.X, other.Y - _start.Y);
                _scenario = MISC.GET_HASH_KEY("WORLD_HUMAN_CROUCH_INSPECT");
                TASK.TASK_START_SCENARIO_IN_PLACE_HASH(_actor, _scenario, SupportRules.ReviveMs + 1400, true, 0, heading, false);
                Signal(_target, 'B', _token);
                return;
            }
            var near = _link.Roster.Where(p => CanTrade(p.Id) && _supplies.Modern(p.Id)).OrderBy(p => Vec3.Distance(_self.Position, Partner(p.Id).Value.Position)).ToList();
            if (near.Count == 0) { CoopScript.Note("Stand beside a partner to share supplies"); return; }
            Action<byte> show = id => PickList.Open("Share with " + Name(id), new List<(string,Action)> {
                ($"Share 1 tonic ({SupportInventory.Count(SupportItem.Tonic)} held)", () => Offer(id, SupportItem.Tonic)),
                ($"Share 6 revolver rounds ({SupportInventory.Count(SupportItem.Ammo)} held)", () => Offer(id, SupportItem.Ammo))
            });
            if (near.Count == 1) show(near[0].Id);
            else PickList.Open("Choose a nearby partner", near.Select(p => (Name(p.Id), (Action)(() => show(p.Id)))).ToList());
        }

        public bool Offer(byte id, SupportItem item)
        {
            if (_link == null || _supplies == null || !_supplies.Modern(id) || !CanTrade(id)) { CoopScript.Note("Partner unavailable for a handoff"); return false; }
            if (SupportInventory.Count(item) < (item == SupportItem.Ammo ? 6 : 1)) { CoopScript.Note("You don't have " + SupportInventory.Name(item)); return false; }
            var o = _supplies.Offer(id, item, true, _now);
            if (o.HasValue) Send(o); else CoopScript.Note("Another handoff is in progress");
            return o.HasValue;
        }

        void EndAnimation()
        {
            if (Animating) TASK.CLEAR_PED_TASKS(_actor, false, false);
            _actor = 0;
        }
        void Cancel(bool notify)
        {
            if (_target == 0) return;
            if (notify && _link != null) { Signal(_target, 'X', _token); CoopScript.Note("Revive interrupted"); }
            EndAnimation(); _target = 0; _token = 0;
        }
        void Succeeded(byte peer)
        {
            LastCompletedMs = _now - _started;
            EndAnimation(); _target = 0; _token = 0;
            Stats.Add("revives"); CoopScript.Note("You revived " + Name(peer));
        }
        public void Clear()
        {
            Cancel(false); _inbox.Clear(); _legacyNear.Clear(); _modernHelpers.Clear(); _incoming = new ReviveClock();
            _supplies = null; _link = null; _down = null; _peers = null; _selfId = 0; _episode = 0; _ackPeer = 0; _networkAt = 0; _lastFrame = -1; LastCompletedMs = 0;
        }
        public void Drop(byte peer)
        {
            if (_target == peer) Cancel(false);
            if (_incoming.Helper == peer) _incoming.Cancel();
            if (_ackPeer == peer) _ackPeer = 0;
            _legacyNear.Remove(peer); _modernHelpers.Remove(peer); _supplies?.Drop(peer);
            int count = _inbox.Count;
            while (count-- > 0) { var n = _inbox.Dequeue(); if (n.id != peer) _inbox.Enqueue(n); }
            _networkAt = 0;
        }

        public bool TryLegacyRevive(byte from, DownState down, long now)
        {
            if (_link == null || down != _down || down.Episode != _episode || _modernHelpers.Contains(from) || _supplies.Modern(from)
                || !_legacyNear.TryGetValue(from, out long since) || now - since < SupportRules.ReviveMs || !CanReceiveRevive(from)) return false;
            down.GetUp(null, Name(from) + " revived you"); return true;
        }

        public void Tick(ServerLink link, PlayerState self, Func<byte,PlayerState?> peers, DownState down, long now)
        {
            if (link == null || link.MyId == 0) { if (_link != null) Clear(); return; }
            if (_link != link || _selfId != link.MyId) { if (_link != null) Clear(); _link = link; _selfId = link.MyId; _supplies = new SupplyExchange(link.MyId, NewToken); }
            _self = self; _peers = peers; _down = down; _now = now;
            if (_episode != down.Episode || (_lastFrame >= 0 && now - _lastFrame > SupportRules.ContactMs))
            { _incoming.Cancel(); _legacyNear.Clear(); if (_target != 0) Cancel(true); _episode = down.Episode; }
            _lastFrame = now;
            if (now >= _networkAt)
            {
                _networkAt = now + 150;
                foreach (var m in _supplies.Tick(link.Roster.Select(p => p.Id), now)) Send(m);
                foreach (var p in link.Roster)
                    if (!CanReceiveRevive(p.Id)) _legacyNear.Remove(p.Id);
                    else if (!_legacyNear.ContainsKey(p.Id)) _legacyNear[p.Id] = now;
            }
            if (_incoming.Helper != 0)
            {
                var helper = Partner(_incoming.Helper);
                _incoming.Tick(helper.HasValue && CanReceiveRevive(_incoming.Helper) && SupportRules.Steady(helper.Value, _helperStart), now);
            }
            while (_inbox.Count > 0)
            {
                var n = _inbox.Dequeue();
                if (n.id == link.MyId || !link.Roster.Any(p => p.Id == n.id)) continue;
                if (SupportRules.ReadRevive(n.text, link.MyId, out char kind, out ulong token))
                {
                    _modernHelpers.Add(n.id);
                    if (kind == 'A')
                    { if (_target == n.id && _token == token && now - _started >= SupportRules.ReviveMs) Succeeded(n.id); continue; }
                    if (_ackPeer == n.id && _ackToken == token && kind == 'F' && now <= _ackUntil) { Signal(n.id, 'A', token); continue; }
                    var helper = Partner(n.id);
                    bool eligible = helper.HasValue && CanReceiveRevive(n.id);
                    if (eligible && _incoming.Helper == 0 && kind == 'B') _helperStart = helper.Value.Position;
                    if (_incoming.Observe(n.id, token, kind, eligible && SupportRules.Steady(helper.Value, _helperStart), now))
                    {
                        LastCompletedMs = now - _incoming.Started;
                        down.GetUp(null, Name(n.id) + " revived you"); _ackPeer = n.id; _ackToken = token; _ackUntil = now + 2500;
                        Signal(n.id, 'A', token);
                    }
                }
                else Send(_supplies.Receive(n.id, n.text, CanTrade(n.id), item =>
                {
                    bool ok = SupportInventory.Take(item);
                    CoopScript.Note(ok ? "Handing " + Name(n.id) + " " + SupportInventory.Name(item) : "You no longer have " + SupportInventory.Name(item));
                    return ok;
                }, item =>
                {
                    bool ok = SupportInventory.Give(item);
                    CoopScript.Note(ok ? "+" + SupportInventory.Name(item) : "You cannot carry " + SupportInventory.Name(item));
                    return ok;
                }, now));
            }
            if (_target != 0) HelperTick(now);
            if (_incoming.Helper != 0) { down.HoldForRevive(now); Draw("Being revived by " + Name(_incoming.Helper), now - _incoming.Started); }
        }

        void HelperTick(long now)
        {
            var target = Partner(_target);
            long elapsed = now - _started;
            if (target.HasValue && (target.Value.Flags & StateFlags.Downed) == 0 && _legacySent) { Succeeded(_target); return; }
            // A modern target may stand up one snapshot before its acknowledgement arrives.
            bool awaiting = elapsed >= SupportRules.ReviveMs && target.HasValue && (target.Value.Flags & StateFlags.Downed) == 0;
            bool interrupted = !Peds.Exists(_actor) || _actor != PLAYER.PLAYER_PED_ID() || !SupportRules.Steady(_self, _start)
                || ENTITY.GET_ENTITY_HEALTH(_actor) < _health || PED.IS_PED_SHOOTING(_actor) || PED.IS_PED_RAGDOLL(_actor)
                || Math.Abs(PAD.GET_CONTROL_NORMAL(0, 0x4D8FB4C1)) > 0.3f || Math.Abs(PAD.GET_CONTROL_NORMAL(0, 0xFDA83190)) > 0.3f;
            if ((!CanHelp(_target) && !awaiting) || interrupted || elapsed > SupportRules.ReviveMs + 1700) { Cancel(true); return; }
            if (now >= _beat)
            {
                _beat = now + 220;
                Signal(_target, elapsed >= SupportRules.ReviveMs ? 'F' : 'B', _token);
                if (elapsed >= SupportRules.ReviveMs && !_supplies.Modern(_target) && !_modernHelpers.Contains(_target) && !_legacySent)
                { _legacySent = true; _link.SendParty(new PartyMsg { Kind = PartyKind.Revive, Members = new List<byte> { _target } }); }
            }
            Draw("Reviving " + Name(_target), elapsed);
        }

        static void Draw(string caption, long elapsed)
        {
            Ui.Centered(true);
            try
            {
                Ui.Box(520, 575, 240, 38, Color.FromArgb(205, 21, 20, 17));
                Ui.TextAt(caption, 531, 576, 0.32f, Color.Ivory, Ui.BodyFont);
                Ui.Box(531, 604, 218, 3, Color.Gray);
                Ui.Box(531, 604, 218 * Math.Min(1f, Math.Max(0, elapsed) / (float)SupportRules.ReviveMs), 3, Color.Wheat);
            }
            finally { Ui.Centered(false); }
        }
    }
}
