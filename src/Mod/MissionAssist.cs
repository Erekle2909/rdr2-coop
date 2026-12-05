// Story missions from the guests' side. Between missions the host's game shares
// where its story missions start (the mission markers on its map, read from
// the story scripts' mission table: src/Net/MissionMarkers.cs); guests see them
// on their map ([Gameplay] Markers). A guest in the mission party who gets to
// one first can ask the host over ([Gameplay] MissionSteps): the host sees a
// prompt and only moves if they press Y. At Uncle's offered MUD3 marker the
// same confirmation also allows the host to use his authored Wake interaction.
using System;
using System.Collections.Generic;
using System.Linq;
using RDR2;
using RDR2.Math;
using RDR2.Native;
using RDR2Coop.Net;

namespace RDR2Coop.Mod
{
    sealed class MissionAssist
    {
        public const float DefaultRadius = 8f;   // map points don't say how big their area is
        const int SendEveryMs = 3000, ReadEveryMs = 2000, RepeatChangeMs = 10000;

        // Host: our mission markers as last shared.
        List<Objective> _sent = new List<Objective>();
        long _lastReadMs = -ReadEveryMs, _lastSendMs, _changedMs = -RepeatChangeMs;

        // Guest: the host's markers drawn here.
        List<Objective> _theirs = new List<Objective>();
        byte _theirsFrom;
        readonly List<int> _marks = new List<int>();
        readonly MarkerArrival _arrival = new MarkerArrival();
        uint _guestParty;
        bool _sayNoWaypoints;

        // Host: a guest asked us over.
        readonly MarkerOffer _offer = new MarkerOffer();
        uint _offerParty;
        public bool Asking => _offer.Guest != 0;
        public bool WaitingForUncleSpawn => Asking && _uncleOffer && MissionProbe.UncleSpawnPending;
        long _lastSay;
        bool _moving, _uncleOffer, _saloonOffer;
        readonly WakeConsent _wake = new WakeConsent();
        readonly ulong[] _introActor = new ulong[1];
        Vec3 _wakeSite;
        bool _approached, _faced;
        long _lastActorCheck;
        int _wakeActor, _wakePrompt;
        static readonly uint Uncle = MISC.GET_HASH_KEY("CS_UNCLE"), MudIntro = MISC.GET_HASH_KEY("mudtown3_intro"),
            Focus = MISC.GET_HASH_KEY("INPUT_INTERACT_LOCKON"), Wake = MISC.GET_HASH_KEY("INPUT_INTERACT_LOCKON_POS");

        // Host side, every tick.
        public void HostTick(ServerLink link, uint partyId, Func<byte, Vec3?> memberPosition, long now)
        {
            if (_theirsFrom != 0) { ClearMarks(); _sayNoWaypoints = false; }   // we host now: the old host's markers go
            if (now - _lastReadMs >= ReadEveryMs)
            {
                _lastReadMs = now;
                // Only between missions: during one the guests get none.
                var list = Sync.Markers && MissionProbe.GlobalsOk && !MissionProbe.StoryMission
                    ? MissionMarkers.Read(MissionProbe.GInt, MissionProbe.GFloat, CoopScript.ToNet(Game.Player.Character.Position), DefaultRadius)
                    : new List<Objective>();
                if (!MissionMarkers.Same(list, _sent))
                {
                    _sent = list;
                    _changedMs = now;
                    _lastSendMs = -SendEveryMs;
                    CoopScript.Log($"our mission markers for the guests: {_sent.Count}");
                }
            }
            // Again every few seconds for anyone who joined since (and a few times after a change, in case one got lost).
            // As a MissionStep notice, which 0.7.x ignores: it reads the Objectives packet as a running mission's
            // objectives, and would redraw them each time and keep asking us over from camp.
            if ((_sent.Count > 0 || now - _changedMs < RepeatChangeMs) && now - _lastSendMs >= SendEveryMs)
            {
                link.SendNotice(Protocol.Broadcast, NoticeKind.MissionStep, MissionMarkers.Write(_sent));
                _lastSendMs = now;
            }

            if (_wake.Guest != 0) TickWake(partyId, memberPosition(_wake.Guest), now);
            if (!Asking) return;
            if (partyId != _offerParty || !CanOffer) { _offer.Clear(); return; }
            if (!_offer.Validate(memberPosition(_offer.Guest), _sent, CoopScript.ToNet(Game.Player.Character.Position), now)) return;
            string guest = link.NameOf(_offer.Guest);
            if (WaitingForUncleSpawn)
            {
                _offer.Defer();
                if (now - _lastSay > 2500)
                {
                    _lastSay = now;
                    Say($"Co-op: {guest} is waiting at Uncle. Walk a few steps to finish spawning first.");
                }
                return;
            }
            if (_offer.Accepted)
            {
                var marker = _offer.Marker;
                byte guestId = _offer.Guest;
                if (_uncleOffer && !MissionProbe.UncleOffersMission(marker)) { _offer.Clear(); return; }
                if (_saloonOffer && !MissionProbe.JavierOffersMission(marker)) { _offer.Clear(); return; }
                _offer.Clear();
                if (_uncleOffer)
                {
                    _wake.Begin(guestId, partyId, now);
                    _wakeSite = marker;
                    _approached = _faced = false;
                    _wakePrompt = _wakeActor = 0;
                    _lastActorCheck = now - 200;
                }
                GoTo(CoopScript.ToGame(marker), guest, _saloonOffer);
                return;
            }
            if (now - _lastSay > 2500)
            {
                _lastSay = now;
                Say(_uncleOffer
                    ? $"Co-op: {guest} is waiting at Uncle. Y to join them and wake Uncle for Polite Society, N to stay"
                    : _saloonOffer ? $"Co-op: {guest} is at Javier's saloon. Y to join them at the entrance, N to stay"
                    : $"Co-op: {guest} is at one of your mission markers - Y to join them, N to stay");
            }
        }

        // Guest side, every tick.
        public void GuestTick(ServerLink link, uint partyId, PlayerState? host, long now)
        {
            _offer.Clear();
            _wake.Clear();
            if (_guestParty != partyId) { _arrival.Clear(); _guestParty = partyId; }
            if (_theirsFrom != 0 && _theirsFrom != link.HostId) { ClearMarks(); _sayNoWaypoints = false; }   // that host left
            if (_sayNoWaypoints && partyId != 0 && host.HasValue && !Cutscenes.Playing
                && (host.Value.Flags & (StateFlags.InCutscene | StateFlags.ScreenFaded)) == 0)
            {
                _sayNoWaypoints = false;
                string hostName = Plain(link.NameOf(link.HostId));
                Say(MissionObjectives.On
                    ? $"Co-op: {hostName}'s mission started - follow {hostName} or their yellow objective markers"
                    : $"Co-op: {hostName}'s mission started - objective waypoints stay on their map, follow {hostName}");
                CoopScript.Log($"mission waypoints notice shown for {link.NameOf(link.HostId)}'s mission");
            }
            if (!Sync.MissionSteps || partyId == 0 || !host.HasValue || _theirs.Count == 0) return;
            var request = _arrival.Tick(_theirs, CoopScript.ToNet(Game.Player.Character.Position), host.Value, now);
            if (request == MarkerRequest.None) return;
            link.SendParty(new PartyMsg { Kind = PartyKind.AtObjective, PartyId = partyId });
            if (request == MarkerRequest.First)
                Say($"Co-op: you're at {link.NameOf(link.HostId)}'s mission marker - {link.NameOf(link.HostId)} can press Y to join you");
        }

        public void OnObjectives(byte from, List<Objective> list, ServerLink link)
        {
            if (from != link.HostId || link.IAmHost || !Sync.Markers) return;
            list = list ?? new List<Objective>();
            if (from == _theirsFrom && MissionMarkers.Same(list, _theirs)) return;   // the host repeats its list every few seconds
            bool had = from == _theirsFrom && _theirs.Count > 0;
            if (from != _theirsFrom || list.Count == 0) _arrival.Clear();
            ClearMarks();
            _theirs = list;
            _theirsFrom = from;
            if (had && _theirs.Count == 0) _sayNoWaypoints = true;
            else if (_theirs.Count > 0) _sayNoWaypoints = false;
            string name = Plain(link.NameOf(from)) + "'s mission";
            foreach (var o in _theirs)
            {
                int b = MAP.BLIP_ADD_FOR_COORDS(MISC.GET_HASH_KEY("BLIP_STYLE_OBJECTIVE"), CoopScript.ToGame(o.Position));
                if (b == 0) continue;
                MAP._SET_BLIP_NAME(b, name);
                _marks.Add(b);
            }
            CoopScript.Log($"{link.NameOf(from)}'s mission markers: {_theirs.Count}");
        }

        static bool CanOffer => Sync.Markers && Sync.MissionSteps && !MissionProbe.InMissionScene && !MissionProbe.StoryMission
            && !Activities.Busy && !TableGames.Busy && !HostWorld.Swapping;

        public void OnAtObjective(byte from, uint requestParty, ServerLink link, uint partyId, Vec3? guestPosition, long now)
        {
            // Older guests send zero. Their current membership and position are checked in exactly the same way.
            if (!link.IAmHost || !CanOffer || _wake.Guest != 0 || partyId == 0 || (requestParty != 0 && requestParty != partyId)) return;
            if (!_offer.Open(from, guestPosition, _sent, CoopScript.ToNet(Game.Player.Character.Position), now)) return;
            _offerParty = partyId;
            _uncleOffer = MissionProbe.UncleOffersMission(_offer.Marker);
            _saloonOffer = MissionProbe.JavierOffersMission(_offer.Marker);
            _lastSay = now - 2501;
            CoopScript.Log($"{link.NameOf(from)} asked us to the mission marker");
        }

        // True when the key was ours.
        public bool OnKey(System.Windows.Forms.Keys key)
        {
            if (key == System.Windows.Forms.Keys.N)
            {
                if (_wake.Guest != 0) { _wake.Clear(); return true; }
                return _offer.Decline();
            }
            return key == System.Windows.Forms.Keys.Y && (WaitingForUncleSpawn || _offer.Accept());
        }

        unsafe void TickWake(uint partyId, Vec3? guest, long now)
        {
            if (MissionProbe.UncleSpawnPending)
            {
                _wake.Clear();
                Say("Co-op: finish spawning before waking Uncle.");
                return;
            }
            bool nearby = guest.HasValue && Vec3.Distance(guest.Value, _wakeSite) <= DefaultRadius + 4f;
            if (_wake.Expired(now) && nearby && CanOffer && MissionProbe.UncleOffersMission(_wakeSite))
                Say("Co-op: focus on Uncle and choose Wake when his prompt appears.");
            if (!_wake.Valid(partyId, nearby, now) || !CanOffer || HUD.IS_PAUSE_MENU_ACTIVE()
                || !MissionProbe.UncleOffersMission(_wakeSite))
            {
                _wake.Clear();
                return;
            }
            int me = PLAYER.PLAYER_PED_ID();
            if (!Peds.Exists(me) || ENTITY.IS_ENTITY_DEAD(me) || WEAPON.IS_PED_ARMED(me, 7)
                || PED.IS_PED_ON_MOUNT(me) || PED.IS_PED_IN_ANY_VEHICLE(me, false)
                || !PLAYER.IS_PLAYER_CONTROL_ON(PLAYER.PLAYER_ID()) || !CAM.IS_SCREEN_FADED_IN()) return;
            if (now - _lastActorCheck >= 200)
            {
                _lastActorCheck = now;
                _wakePrompt = MissionProbe.UncleWakePrompt(MudIntro, Wake, Uncle, out _wakeActor);
                // The intro may create its prompt only after its own actor enters interaction range.
                if (_wakeActor == 0 && ScriptMemory.Check(ScriptMemory.GameDir()) && ScriptMemory.Read(MudIntro, 20, _introActor) > 0)
                    _wakeActor = MissionMap.Handle(_introActor[0]); // mudtown3_intro's uLocal_19[0]
            }
            if (!Peds.Exists(_wakeActor) || ENTITY.IS_ENTITY_DEAD(_wakeActor) || ENTITY.GET_ENTITY_MODEL(_wakeActor) != Uncle) return;
            var target = Peds.Position(_wakeActor);
            var here = Peds.Position(me);
            float distance = here.DistanceTo(target);
            if (distance > 8f || target.DistanceTo(CoopScript.ToGame(_wakeSite)) > 8f) return;
            bool wakeActive = _wakePrompt != 0 && HUD._UI_PROMPT_IS_VALID(_wakePrompt) && HUD._UI_PROMPT_IS_ACTIVE(_wakePrompt);
            if (distance > 2.1f && !wakeActive)
            {
                if (!_approached && !_wake.Pressed)
                {
                    TASK.TASK_GO_TO_ENTITY(me, _wakeActor, 1800, 1.7f, 1f, 0f, 0);
                    _approached = true;
                }
                return;
            }
            if (!_faced)
            {
                ENTITY.SET_ENTITY_HEADING(me, MISC.GET_HEADING_FROM_VECTOR_2D(target.X - here.X, target.Y - here.Y));
                CAM.SET_GAMEPLAY_CAM_RELATIVE_HEADING(0f, 1f);
                _faced = true;
            }
            int focused = 0;
            bool hasTarget = PLAYER.GET_PLAYER_INTERACTION_TARGET_ENTITY(PLAYER.PLAYER_ID(), &focused, false, false);
            if (hasTarget && focused != _wakeActor) { _wake.Clear(); return; }
            PAD.SET_CONTROL_VALUE_NEXT_FRAME(0, Focus, 1f);
            if (!hasTarget || !wakeActive) return;
            // The prompt handle could have been recycled since the last scan. Prove both its owner and actor on this frame.
            int prompt = MissionProbe.UncleWakePrompt(MudIntro, Wake, Uncle, out int actor);
            if (_wake.Press(actor == focused && prompt == _wakePrompt && HUD._UI_PROMPT_IS_ENABLED(prompt)))
            {
                PAD.SET_CONTROL_VALUE_NEXT_FRAME(0, Wake, 1f);
                _wake.Clear();
                CoopScript.Log("mission marker: pressed Uncle's active Wake prompt");
            }

        }

        // Session over or the mod stopping: our markers go, and a move cut off half way doesn't leave the screen black.
        public void Clear()
        {
            ClearMarks();
            _sayNoWaypoints = false;
            _offer.Clear();
            _wake.Clear();
            _arrival.Clear();
            _sent.Clear();
            _lastReadMs = -ReadEveryMs;
            _guestParty = _offerParty = 0;
            if (_moving) { _moving = false; CAM.DO_SCREEN_FADE_IN(0); }
        }

        void ClearMarks()
        {
            foreach (var b in _marks) { int x = b; Blips.Remove(ref x); }
            _marks.Clear();
            _theirs = new List<Objective>();
            _theirsFrom = 0;
        }

        // Land at the agreed mission marker, horse and all, behind a fade.
        void GoTo(Vector3 near, string name, bool saloon)
        {
            var me = Game.Player.Character;
            int mover = RideDouble.Mover(me);
            var at = near + new Vector3(2f, 2f, 0f);
            _moving = true;
            CAM.DO_SCREEN_FADE_OUT(300);
            for (int i = 0; i < 20 && !CAM.IS_SCREEN_FADED_OUT(); i++) Script.Yield();
            STREAMING.REQUEST_COLLISION_AT_COORD(at);
            ENTITY.SET_ENTITY_COORDS(mover, at, false, false, false, false);
            for (int i = 0; i < 60 && !ENTITY.HAS_COLLISION_LOADED_AROUND_ENTITY(mover); i++) Script.Yield();
            // Story may have taken control while collision streamed around the marker.
            bool canLand = !saloon || (CanOffer && !Cutscenes.Active && PLAYER.IS_PLAYER_CONTROL_ON(PLAYER.PLAYER_ID()));
            bool doorway = saloon && canLand && mover == PLAYER.PLAYER_PED_ID()
                && PED.IS_PED_ON_FOOT(mover) && MissionProbe.JavierOffersMission(CoopScript.ToNet(near))
                && LandingSpot.Land(mover, CoopScript.ToGame(MarkerOffer.SaloonDoor), 0f, 0, "Javier's saloon entrance",
                    preferred: MarkerOffer.SaloonDoor, accept: p => MarkerOffer.InSaloonDoor(CoopScript.ToNet(p)))
                && MarkerOffer.InSaloonDoor(CoopScript.ToNet(Peds.Position(mover)));
            if (canLand && !doorway) LandingSpot.Land(mover, near, 0f, 0, "mission marker");
            at = Peds.Position(mover);
            CAM.DO_SCREEN_FADE_IN(600);
            _moving = false;
            Say(saloon && canLand && !doorway ? $"Co-op: joined {name} at the marker. Enter Javier's saloon on foot."
                : $"Co-op: joined {name} at the mission marker");
            CoopScript.Log($"moved to {name} at the mission marker {at}");
        }

        // The subtitles carry partners' names: no game markup (~ < >) in them.
        static void Say(string text) { text = Plain(text); if (!TableGames.Hold(text)) Feed.Say(text); }

        static string Plain(string s) => new string((s ?? "").Where(c => c != '~' && c != '<' && c != '>').ToArray());   // names come from strangers
    }
}
