// Mission party: on by default (the author, 25 Oct: "you are in one by default"). The host's
// game starts it as soon as a second player is on the server, and everyone who joins is in;
// the host can switch it off and on from the co-op menu (F10 twice). Members
// are kept with the host: their screen goes black while the host is in a cutscene or a faded
// transition (drawn by the mod with a line saying why, bug #23: the game's own fade hid any text), and they are put next to the host when it ends or whenever the host ends up far
// away (fast travel, mission skips). A member who is far from the host when that would happen
// is asked first (FollowPrompt: 30 s, N stays put for 5 minutes, Y goes now); one close by is
// in the host's world already and just follows. The mission itself only runs in the host's
// game; members take part through the copied NPCs and vehicles.
using System;
using System.Collections.Generic;
using System.Drawing;
using RDR2;
using RDR2.Math;
using RDR2.Native;
using RDR2Coop.Net;

namespace RDR2Coop.Mod
{
    sealed class MissionParty
    {
        enum Mode { None, Hosting, Member }

        const float FarDistance = Authority.LeaveRadius;   // past this we're out of the host's world anyway
        const float GuarmaY = -4500f;
        const int SettleMs = 1000;
        const int MaxRewardCents = 2500000;   // one payment: covers late-game story heist payouts up to $25,000
        const int InviteResendMs = 5000, RewardResendMs = 250, RewardDedupMs = 1500;
        static bool _inGuarmaZone;

        Mode _mode;
        uint _partyId;
        byte _host;
        readonly HashSet<byte> _members = new HashSet<byte>();
        long _lastSay, _lastNow, _lastInviteMs;
        int _rewardResendAmount, _lastRewardAmount;
        long _rewardResendAt, _lastRewardMs = -RewardDedupMs;
        bool _pendingMove;
        long _fadeUntilMs, _settleUntilMs;
        int _settlingMover;
        Vector3 _settleTarget;
        Vector3? _sceneLandingFrom;
        bool _hostOff;         // the host switched the party off: don't start it again until they switch it on
        readonly FollowPrompt _prompt = new FollowPrompt();
        bool _hidden;          // our screen is faded and we are frozen for the host's cutscene
        bool _transitionHadCutscene;  // a scene may end in several ticks of ordinary fade
        int _lastCash = -1;
        readonly Random _rng = new Random();

        public bool IsMember => _mode == Mode.Member;
        public bool Asking => _prompt.Asking;
        public bool Blacked => _hidden;   // our black "in a cutscene" screen is up
        public long LastCutsceneCoverMs { get; private set; } = -10000;
        public bool Near { get; private set; }   // a member within reach of the host (not asked to come over first)
        public bool CanFollow(byte host) => IsMember && _host == host && !Activities.Busy && !TableGames.Busy && !HostWorld.Swapping;
        public bool FollowsTransition(PlayerState host, Vec3 here, long now) =>
            _prompt.FollowTransition(host.Flags, Vec3.Distance(here, host.Position) <= FarDistance, Near, _hidden || _goNow, now);

        public uint Id => _partyId;
        public bool IsHosting => _mode == Mode.Hosting;
        /// <summary>Who's in (host side): companion play assigns each of them a mission ped.</summary>
        public IReadOnlyCollection<byte> Members => _members;
        public string Status => _mode == Mode.Hosting ? $"mission party on ({_members.Count} with you)"
                              : _mode == Mode.Member ? (_prompt.Asking ? "asked to go to the host (Y/N)" : "in the host's mission party")
                              : _hostOff ? "mission party off" : "no mission party";

        // Host (co-op menu, F10 twice): switches the party off (nobody follows you) or back on.
        public void Toggle(ServerLink link)
        {
            if (!link.IAmHost) { Say("Co-op: only the host starts missions"); return; }
            if (_mode == Mode.Hosting) { _hostOff = true; End(link, "mission party off: nobody follows you now"); }
            else { _hostOff = false; Start(link, false); }
        }

        void Start(ServerLink link, bool auto)
        {
            _mode = Mode.Hosting;
            _lastCash = MONEY._MONEY_GET_CASH_BALANCE();
            Money.Given = 0;   // what the mod paid before the party is in _lastCash already
            _partyId = (uint)_rng.Next(1, int.MaxValue);
            _members.Clear();
            _lastInviteMs = _lastNow;
            link.SendParty(new PartyMsg { Kind = PartyKind.Invite, PartyId = _partyId });
            CoopScript.Note(auto ? "Co-op: mission party on - everyone follows you into missions (switch it off from the co-op menu, F10 twice)"
                     : "Co-op: mission party on - everyone follows you into missions");
            CoopScript.Log($"party {_partyId}: on{(auto ? " (a second player is here)" : "")}");
        }

        void End(ServerLink link, string why)
        {
            if (_mode == Mode.Hosting) link.SendParty(new PartyMsg { Kind = PartyKind.End, PartyId = _partyId });
            Leave();
            CoopScript.Note("Co-op: " + why);
        }

        // Y/N while "going to the host in N s" is on screen.
        public void OnKey(System.Windows.Forms.Keys key, ServerLink link, long now)
        {
            if (_mode != Mode.Member) return;
            if (key == System.Windows.Forms.Keys.N && _prompt.Decline(now))
            {
                link.SendParty(new PartyMsg { Kind = PartyKind.Decline, PartyId = _partyId });
                Say($"Co-op: staying here; you're asked again in {FollowPrompt.StayMs / 60000} minutes (or when {link.NameOf(_host)} is far again)");
            }
            else if (key == System.Windows.Forms.Keys.Y && _prompt.Accept()) _goNow = true;
        }
        bool _goNow;

        // Host: someone joined or left the server while a party runs: prune departed members and invite newcomers.
        public void OnRoster(ServerLink link)
        {
            if (_mode != Mode.Hosting) return;
            var present = new HashSet<byte>();
            foreach (var p in link.Roster) present.Add(p.Id);
            _members.RemoveWhere(id => !present.Contains(id));
            if (link.Roster.Count - 1 > _members.Count)
            {
                _lastInviteMs = _lastNow;
                link.SendParty(new PartyMsg { Kind = PartyKind.Invite, PartyId = _partyId });
            }
        }

        public void OnMessage(byte from, PartyMsg m, ServerLink link)
        {
            switch (m.Kind)
            {
                case PartyKind.Invite when from == link.HostId:
                    if (_mode == Mode.Member && from == _host && m.PartyId == _partyId)
                    {
                        // Re-acknowledge in case our earlier Accept was dropped over UDP.
                        link.SendParty(new PartyMsg { Kind = PartyKind.Accept, PartyId = _partyId });
                        break;
                    }
                    Leave();
                    CoopScript.Log($"party {m.PartyId}: invited by {link.NameOf(from)}");
                    _mode = Mode.Member;   // in by default: the prompt asks before any move while far away
                    _partyId = m.PartyId;
                    _host = from;
                    link.SendParty(new PartyMsg { Kind = PartyKind.Accept, PartyId = _partyId });
                    CoopScript.Note($"Co-op: you're in {link.NameOf(from)}'s mission party (you're asked before being moved to them from far away)");
                    break;
                case PartyKind.Accept when _mode == Mode.Hosting && m.PartyId == _partyId:
                    bool added = _members.Add(from);
                    link.SendParty(new PartyMsg { Kind = PartyKind.Members, PartyId = _partyId, Members = new List<byte>(_members) });
                    if (added) CoopScript.Note($"Co-op: {link.NameOf(from)} joined the mission");
                    break;
                case PartyKind.Decline when _mode == Mode.Hosting && m.PartyId == _partyId:
                    CoopScript.Note($"Co-op: {link.NameOf(from)} stays where they are for now");
                    break;
                case PartyKind.Reward when _mode == Mode.Member && from == _host && m.PartyId == _partyId && m.Amount > 0:
                    if (m.Amount == _lastRewardAmount && _lastNow - _lastRewardMs < RewardDedupMs) break;   // duplicate UDP resend
                    _lastRewardAmount = m.Amount;
                    _lastRewardMs = _lastNow;
                    int amount = Math.Min(m.Amount, MaxRewardCents);
                    if ((long)MONEY._MONEY_GET_CASH_BALANCE() + amount > int.MaxValue / 2) break;   // never near an overflow
                    if (!MONEY._MONEY_INCREMENT_CASH_BALANCE(amount, MISC.GET_HASH_KEY("ADD_REASON_DEFAULT"))) break;
                    Money.RecordGrant(amount);
                    CoopScript.Note($"Co-op: mission money shared: +${amount / 100.0:0.00}");
                    CoopScript.Log($"party {_partyId}: received ${amount / 100.0:0.00}");
                    break;
                case PartyKind.End when from == _host && m.PartyId == _partyId:
                    Leave();
                    CoopScript.Note($"Co-op: {link.NameOf(from)} ended the mission party");
                    break;
            }
        }

        // hostState: the host's latest state (null if we have none yet).
        public void Tick(ServerLink link, PlayerState? hostState, long now, bool followTransition)
        {
            _lastNow = now;
            if (HostWorld.Swapping) return;   // the host's story is being swapped in: the screen and the player are the restore's
            if (_mode == Mode.Hosting)
            {
                if (!link.IAmHost) { End(link, "you're no longer the host"); return; }
                // Periodically resend Invite if any connected guest hasn't accepted yet (recovers lost UDP Invite).
                if (link.Roster.Count - 1 > _members.Count && now - _lastInviteMs >= InviteResendMs)
                {
                    _lastInviteMs = now;
                    link.SendParty(new PartyMsg { Kind = PartyKind.Invite, PartyId = _partyId });
                }
                if (_rewardResendAmount > 0 && now >= _rewardResendAt)
                {
                    link.SendParty(new PartyMsg { Kind = PartyKind.Reward, PartyId = _partyId, Amount = _rewardResendAmount });
                    _rewardResendAmount = 0;
                }
                // Money the host makes in a story mission goes to every member too (not free-roam cash: the party is always on).
                // Not what the mod paid us (gifts, a gift back, the mod's tables): a Give the balance doesn't show yet counts next tick
                // (shortcut: cash spent in the same tick as a Give stays counted as mod money, so that much mission money isn't shared).
                int cash = MONEY._MONEY_GET_CASH_BALANCE(), rise = cash - _lastCash, share = rise - Money.Given;
                Money.Given = Math.Max(0, Money.Given - Math.Max(0, rise));
                if (_lastCash >= 0 && share > 0 && _members.Count > 0 && !Activities.Busy && MissionProbe.StoryMission)   // card winnings (the game's tables or the mod's) aren't mission money
                {
                    link.SendParty(new PartyMsg { Kind = PartyKind.Reward, PartyId = _partyId, Amount = share });
                    _rewardResendAmount = share;
                    _rewardResendAt = now + RewardResendMs;
                    CoopScript.Log($"party {_partyId}: shared ${share / 100.0:0.00}");
                }
                _lastCash = cash;
                return;
            }
            if (link.IAmHost)
            {
                if (_mode == Mode.None && !_hostOff && link.Roster.Count > 1) Start(link, true);   // on by default once someone else is here
                if (_mode != Mode.Hosting && _mode != Mode.None) Leave();
                return;
            }

            if (_mode != Mode.Member) return;
            if (link.HostId != _host) { Leave(); return; }
            if (!hostState.HasValue || Activities.Busy)
            {
                Near = false;
                _goNow = false;
                CancelMove();
                Show();
                _prompt.Tick(false, now);
                return;
            }

            var host = hostState.Value;
            // Non-blocking teleport settle / fade-out progression so OnTick never stalls on Script.Yield().
            if (_settlingMover != 0)
            {
                if (Peds.Exists(_settlingMover) && !ENTITY.HAS_COLLISION_LOADED_AROUND_ENTITY(_settlingMover) && now < _settleUntilMs) return;
                if (Peds.Exists(_settlingMover))
                {
                    Settle(_settlingMover, _settleTarget);
                    ENTITY.FREEZE_ENTITY_POSITION(_settlingMover, false);
                }
                _settlingMover = 0;
                CAM.DO_SCREEN_FADE_IN(800);
                CoopScript.Note($"Co-op: brought you back to {link.NameOf(_host)}");
                return;
            }
            if (_pendingMove)
            {
                if (!CAM.IS_SCREEN_FADED_OUT() && now < _fadeUntilMs) return;
                _pendingMove = false;
                _settleTarget = MoveTo(host, link.MyId);
                _settlingMover = RideDouble.Mover(Game.Player.Character);
                if (Peds.Exists(_settlingMover)) ENTITY.FREEZE_ENTITY_POSITION(_settlingMover, true);
                _settleUntilMs = now + SettleMs;
                return;
            }
            // A host who's down or dead isn't in a cutscene, whatever their screen shows: we stay free to revive them.
            bool hostHidden = FollowPrompt.HostTransition(host.Flags);
            var me = Game.Player.Character;
            var hostAt = CoopScript.ToGame(host.Position);
            float distance = me.Position.DistanceTo(hostAt);
            bool far = distance > FarDistance;
            Near = !far;

            if (_sceneLandingFrom.HasValue)
            {
                if (!hostHidden && (host.Flags & (StateFlags.Downed | StateFlags.Dead)) == 0
                    && PLAYER.IS_PLAYER_CONTROL_ON(Game.Player.Handle) && !me.IsDead && FollowPrompt.NeedsReleaseLanding(distance, true))
                {
                    var action = FollowPrompt.SceneLanding(now, _settleUntilMs, me.Position.DistanceTo(_sceneLandingFrom.Value),
                        ENTITY.HAS_COLLISION_LOADED_AROUND_POSITION(hostAt));
                    if (action == SceneLandingAction.RequestCollision)
                    {
                        STREAMING.REQUEST_COLLISION_AT_COORD(hostAt);
                        return;
                    }
                    if (action == SceneLandingAction.ProbeFloor)
                    {
                        int mover = RideDouble.Mover(me);
                        if (LandingSpot.Land(mover, hostAt, host.Heading, link.MyId, "party after cutscene", wide: true))
                        {
                            _sceneLandingFrom = null;
                            return;
                        }
                        CoopScript.Log("party: destination loaded with no clear floor; staying in place");
                    }
                }
                EndSceneLanding();
            }

            // Far from the host and about to be faded out or moved: ask first. Close by, we're in their world already.
            bool wanted = far && !_hidden && !followTransition, go = _prompt.Tick(wanted, now) || (_goNow && wanted);
            _goNow = false;
            if (wanted && !go)
            {
                if (_prompt.Asking && now - _lastSay > 2500)   // keep the question on screen: other subtitles would replace it
                {
                    _lastSay = now;
                    Say($"Co-op: going to {link.NameOf(_host)} in {_prompt.SecondsLeft(now)} s - press N to stay here, Y to go now");
                }
                return;
            }

            if (hostHidden)
            {
                bool cutsceneCover = (host.Flags & StateFlags.InCutscene) != 0;
                _transitionHadCutscene |= cutsceneCover;
                Hide();
                if (Cutscenes.Playing) return;   // the host's cutscene plays here too (Cutscenes.cs): no black screen
                DrawWaiting(link.NameOf(_host), cutsceneCover);
                if (cutsceneCover) LastCutsceneCoverMs = now;
                return;
            }
            if (_hidden)
            {
                // The cutscene or transition is over: join the host, then show.
                if (FollowPrompt.NeedsReleaseLanding(distance, _transitionHadCutscene))
                {
                    if (_transitionHadCutscene)
                    {
                        _sceneLandingFrom = me.Position;
                        _settleUntilMs = now + SettleMs;
                        EnsureWorldZone(hostAt);
                        STREAMING.REQUEST_COLLISION_AT_COORD(hostAt);
                    }
                    else MoveTo(host, link.MyId);
                }
                Show();
                return;
            }
            if (far)
            {
                CAM.DO_SCREEN_FADE_OUT(300);
                _pendingMove = true;
                _fadeUntilMs = now + 400;
            }
        }

        void Hide()
        {
            if (_hidden) return;
            _hidden = true;
            var me = Game.Player.Character;
            ENTITY.FREEZE_ENTITY_POSITION(me.Handle, true);   // the black screen is drawn each tick (DrawWaiting), not the game's fade
            CoopScript.Log("mission party: host in a cutscene or loading: screen black with a message, us frozen");
            ENTITY.SET_ENTITY_INVINCIBLE(me.Handle, true);
            PLAYER.SET_PLAYER_CONTROL(Game.Player.Handle, false, 0, false);
        }

        void Show()
        {
            if (!_hidden) return;
            _hidden = false;
            _transitionHadCutscene = false;
            var me = Game.Player.Character;
            ENTITY.FREEZE_ENTITY_POSITION(me.Handle, false);
            ENTITY.SET_ENTITY_INVINCIBLE(me.Handle, false);
            PLAYER.SET_PLAYER_CONTROL(Game.Player.Handle, true, 0, false);
            CAM.DO_SCREEN_FADE_IN(800);   // only does anything if the game itself faded us meanwhile
            CoopScript.Log("mission party: the host's cutscene or loading is over: screen back, us free");
        }

        // Our own black screen with a line on top, every tick while hidden: the game's screen fade
        // covers script text, so players saw plain black and thought the game had hung.
        static void DrawWaiting(string host, bool cutscene)
        {
            GRAPHICS.DRAW_RECT(0.5f, 0.5f, 1f, 1f, 0, 0, 0, 255, true, false);
            string line = cutscene ? $"{host} is in a cutscene" : $"{host} is loading";
            const string next = "you'll join them when it ends (the cutscene plays in their game)";
            Ui.Text(line, 0.5f - line.Length * 0.00875f * 0.55f, 0.45f, 0.55f, Color.FromArgb(255, 235, 225, 200));
            Ui.Text(next, 0.5f - next.Length * 0.00875f * 0.4f, 0.5f, 0.4f, Color.FromArgb(220, 200, 190, 170));
        }

        void EndSceneLanding()
        {
            if (!_sceneLandingFrom.HasValue) return;
            var me = Game.Player.Character;
            EnsureWorldZone(me != null && me.Exists() ? me.Position : _sceneLandingFrom.Value);
            _sceneLandingFrom = null;
        }

        void CancelMove()
        {
            EndSceneLanding();
            if (!_pendingMove && _settlingMover == 0) return;
            if (_settlingMover != 0 && Peds.Exists(_settlingMover))
                ENTITY.FREEZE_ENTITY_POSITION(_settlingMover, false);
            _pendingMove = false;
            _settlingMover = 0;
            CAM.DO_SCREEN_FADE_IN(800);
        }

        public void Leave()
        {
            _mode = Mode.None;
            _host = 0;
            Near = false;
            _goNow = false;
            CancelMove();
            _rewardResendAmount = 0;
            Show();
            _members.Clear();
            _prompt.Reset();
        }

        // Next to the host: the first clear spot round them at their own level (Mod/Landing.cs: behind first, fanned out
        // by player id so guests don't pile up), never on a table, wagon, horse, roof or the host. From far away the
        // collision there isn't loaded yet: we go to the spot behind them first and land properly once it is (Settle).
        internal static Vector3 MoveTo(PlayerState host, byte slot = 0)
        {
            var me = Game.Player.Character;
            var hostAt = CoopScript.ToGame(host.Position);
            var at = CoopScript.ToGame(Landing.At(host.Position, host.Heading, (slot == 0 ? 0f : ((slot % 3) - 1) * 2f, -2.5f)));
            EnsureWorldZone(at);
            STREAMING.REQUEST_COLLISION_AT_COORD(at);
            int mover = RideDouble.Mover(me);
            _landHost = hostAt; _landHeading = host.Heading; _landSlot = slot;
            if (!LandingSpot.Land(mover, hostAt, host.Heading, slot, "party"))
            {
                ENTITY.SET_ENTITY_COORDS(mover, at, false, false, false, false);
                SnapToGround(mover, at);
            }
            CoopScript.Log($"party: moved next to the host at {Peds.Position(mover)}");
            return at;
        }

        static Vector3 _landHost;
        static float _landHeading;
        static byte _landSlot;

        // Once the collision round the host has loaded: a clear spot, else the ground under where we are.
        static void Settle(int mover, Vector3 target)
        {
            if (!LandingSpot.Land(mover, _landHost, _landHeading, _landSlot, "party")) SnapToGround(mover, target);
        }

        internal static void EnsureWorldZone(Vector3 target)
        {
            bool guarma = target.Y < GuarmaY;
            int wantWater = guarma ? 1 : 0;
            if (guarma == _inGuarmaZone && WATER._GET_WORLD_WATER_TYPE() == wantWater) return;
            _inGuarmaZone = guarma;
            STREAMING._SET_GUARMA_WORLDHORIZON_ACTIVE(guarma);
            WATER._SET_WORLD_WATER_TYPE(wantWater);
            CoopScript.Log($"party: switched world zone to {(guarma ? "Guarma" : "mainland")}");
        }

        static unsafe void SnapToGround(int mover, Vector3 target)
        {
            float gz = 0f;
            // From just above the host's height, not 20 m up: that found the highest surface (a roof, a tree, a shelf).
            if (MISC.GET_GROUND_Z_FOR_3D_COORD(target.X, target.Y, target.Z + 1f, &gz, false))
            {
                var cur = Peds.Position(mover);
                if (cur.Z < gz - 0.5f || Math.Abs(cur.Z - gz) > 5f)
                    ENTITY.SET_ENTITY_COORDS(mover, new Vector3(target.X, target.Y, gz + 0.5f), false, false, false, false);
            }
        }

        static void Say(string text) { if (!TableGames.Hold(text)) Feed.Say(text); }
    }
}
