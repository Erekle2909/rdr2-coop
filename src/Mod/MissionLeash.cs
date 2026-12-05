// The mission leash on our own screen (the rules: src/Net/Leash.cs). In the host's story mission, going too far
// from the host is warned from 150 m and held at 200 m. Only ever our own player or the horse we ride, never the
// host, the copied NPCs or other players' stand-ins. The host's on/off switch arrives as NoticeKind.Leash.
using RDR2;
using RDR2.Math;
using RDR2.Native;
using RDR2Coop.Net;

namespace RDR2Coop.Mod
{
    sealed class MissionLeash
    {
        readonly Leash _rules = new Leash();
        readonly LeashSetting _setting = new LeashSetting();
        static readonly uint[] MoveAway = { (uint)eInputType.MoveUpOnly, (uint)eInputType.MoveUD, (uint)eInputType.HorseMoveUpOnly, (uint)eInputType.HorseMoveUD };
        string _sent;
        long _sentMs = -LeashSetting.SendEveryMs, _lastSay;
        bool _held;
        int _heldMover;

        /// <summary>Host, every tick: the leash setting to the party (again every few seconds, so a lost one heals).</summary>
        public void HostTick(ServerLink link, bool hosting, long now)
        {
            if (!hosting) return;
            string text = LeashSetting.Write(Sync.MissionLeash);
            if (text == _sent && now - _sentMs < LeashSetting.SendEveryMs) return;
            _sent = text;
            _sentMs = now;
            link.SendNotice(Protocol.Broadcast, NoticeKind.Leash, text);
        }

        public void OnNotice(byte from, string text, ServerLink link, long now)
        {
            if (from != link.HostId) return;
            _setting.OnNotice(text, now);
        }

        /// <summary>Guest, every tick. member: in the host's party; sitOut: said no to this mission;
        /// suspended: a cutscene, a fall, an activity... where being held would fight the game.</summary>
        public void GuestTick(ServerLink link, PlayerState? host, bool member, bool sitOut, bool suspended, long now)
        {
            var me = Game.Player.Character;
            if (me == null || !me.Exists() || !host.HasValue) { _rules.Tick(false, 0f); Apply(new Vec3(0, 0, 0), 0f, LeashZone.Free); return; }
            var at = CoopScript.ToGame(host.Value.Position);
            float dx = me.Position.X - at.X, dy = me.Position.Y - at.Y;
            float distance = (float)System.Math.Sqrt(dx * dx + dy * dy);   // ground distance: a fall isn't being far
            bool on = _setting.On(now) && member && !sitOut && (host.Value.Flags & StateFlags.InMission) != 0;
            var zone = _rules.Tick(on, distance);
            if (!on || suspended) { Apply(host.Value.Position, distance, LeashZone.Free); return; }
            Apply(host.Value.Position, distance, zone);
            if (zone != LeashZone.Free && now - _lastSay > 4000)
            {
                _lastSay = now;
                Feed.Say($"Co-op: you're getting too far from {link.NameOf(link.HostId)} - head back");
            }
        }

        /// <summary>Applies the leash to our own player round this point. Every frame.</summary>
        public void Apply(Vec3 host, float distance, LeashZone zone)
        {
            int me = PLAYER.PLAYER_PED_ID();
            bool vehicle = PED.IS_PED_IN_ANY_VEHICLE(me, false);
            if (zone != LeashZone.Stop || vehicle)
            {
                // Only the stop acts (the warnings are the note above). A driven vehicle keeps warnings only: it
                // couldn't be held in a test seat to see it stop safely, and its 300 m prompt still applies.
                if (_held && _heldMover != 0 && Peds.Exists(_heldMover)) PED.SET_PED_MAX_MOVE_BLEND_RATIO(_heldMover, 3f);
                _held = false;
                _heldMover = 0;
                return;
            }
            int mover = PED.IS_PED_ON_MOUNT(me) ? PED.GET_MOUNT(me) : me;
            var ped = Game.Player.Character;
            float dx = ped.Position.X - host.X, dy = ped.Position.Y - host.Y;
            float len = (float)System.Math.Sqrt(dx * dx + dy * dy);
            if (len < 0.1f) return;
            var fwd = ped.ForwardVector;
            bool away = (fwd.X * dx + fwd.Y * dy) / len > 0.2f;   // facing the way we're too far in
            // Measured 4 Dec 2026: writing the velocity or the coordinates did nothing or launched us; the game's
            // own max move ratio at 0 stops us dead, and blocking the forward controls keeps a horse from creeping.
            // Nothing is applied while we face the host, so turning round and going back is free.
            PED.SET_PED_MAX_MOVE_BLEND_RATIO(mover, away ? 0f : 3f);   // 3 is the game's own max (sprint)
            if (away) foreach (uint input in MoveAway) PAD.DISABLE_CONTROL_ACTION(0, input, false);
            _held = true;
            _heldMover = mover;   // the horse too: we may get off before the stop lifts
        }

        /// <summary>Session over: nothing heard from the old host stays.</summary>
        public void Clear()
        {
            _setting.Reset();
            _rules.Tick(false, 0f);
            Apply(new Vec3(0, 0, 0), 0f, LeashZone.Free);
            _sent = null;
            _sentMs = -LeashSetting.SendEveryMs;
        }
    }
}
