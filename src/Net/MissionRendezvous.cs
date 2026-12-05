using System;
using System.Collections.Generic;

namespace RDR2Coop.Net
{
    public enum MarkerRequest { None, First, Repeat }

    public sealed class MarkerArrival
    {
        const int AskEveryMs = 15000, RepeatMs = 500;
        internal const float HostFar = 30f;
        Vec3? _marker;
        long _lastAsk = -AskEveryMs;
        bool _asked, _repeated;

        public void Clear()
        {
            _marker = null;
            _asked = _repeated = false;
            _lastAsk = -AskEveryMs;
        }

        public MarkerRequest Tick(IReadOnlyList<Objective> markers, Vec3 guest, PlayerState host, long now)
        {
            if (markers.Count == 0) { Clear(); return MarkerRequest.None; }
            var marker = Nearest(markers, guest);
            if (!Nullable.Equals(marker, _marker))
            {
                _marker = marker;
                _asked = _repeated = false;
            }
            if (!marker.HasValue || (host.Flags & (StateFlags.InMission | StateFlags.InCutscene | StateFlags.ScreenFaded | StateFlags.Dead | StateFlags.Downed)) != 0
                || Vec3.Distance(guest, host.Position) < HostFar) return MarkerRequest.None;
            if (!_asked && now - _lastAsk >= AskEveryMs)
            {
                _lastAsk = now;
                _asked = true;
                return MarkerRequest.First;
            }
            // A notice can beat the position packet that proves the arrival, or be lost over UDP.
            if (_asked && !_repeated && now - _lastAsk >= RepeatMs && now - _lastAsk < 2000)
            {
                _repeated = true;
                return MarkerRequest.Repeat;
            }
            return MarkerRequest.None;
        }

        internal static Vec3? Nearest(IReadOnlyList<Objective> markers, Vec3 guest)
        {
            Vec3? nearest = null;
            float best = float.PositiveInfinity;
            foreach (var marker in markers)
            {
                float dx = marker.Position.X - guest.X, dy = marker.Position.Y - guest.Y;
                float squared = dx * dx + dy * dy, reach = marker.Radius + 4f;
                if (squared <= reach * reach && squared < best) { nearest = marker.Position; best = squared; }
            }
            return nearest;
        }
    }

    public sealed class MarkerOffer
    {
        const int OfferMs = 12000;

        // mudtown2_intro's on-foot start volume (f_422): center, yaw, and full box dimensions.
        internal static readonly Vec3 SaloonDoor = new Vec3(-307.2292f, 796.5427f, 118.7948f);
        internal static bool InSaloonDoor(Vec3 point)
        {
            const double yaw = 10.04827 * Math.PI / 180;
            float dx = point.X - SaloonDoor.X, dy = point.Y - SaloonDoor.Y;
            return Math.Abs(dx * Math.Cos(yaw) + dy * Math.Sin(yaw)) <= 2.225486 / 2
                && Math.Abs(-dx * Math.Sin(yaw) + dy * Math.Cos(yaw)) <= 4.122518 / 2
                && Math.Abs(point.Z - SaloonDoor.Z) <= 3.912962 / 2;
        }

        public byte Guest { get; private set; }
        public Vec3 Marker { get; private set; }
        public bool Accepted { get; private set; }
        long _until, _declinedUntil;
        Vec3? _declinedMarker;

        public bool Open(byte guest, Vec3? position, IReadOnlyList<Objective> markers, Vec3 host, long now)
        {
            if (guest == 0 || (Guest != 0 && now <= _until) || !position.HasValue
                || Vec3.Distance(host, position.Value) < MarkerArrival.HostFar) return false;
            var marker = MarkerArrival.Nearest(markers, position.Value);
            if (!marker.HasValue || (now <= _declinedUntil && Nullable.Equals(marker, _declinedMarker))) return false;
            Guest = guest;
            Marker = marker.Value;
            Accepted = false;
            _until = now + OfferMs;
            return true;
        }

        public bool Validate(Vec3? guest, IReadOnlyList<Objective> markers, Vec3 host, long now)
        {
            if (Guest != 0 && now <= _until && guest.HasValue && Vec3.Distance(host, guest.Value) >= MarkerArrival.HostFar
                && Nullable.Equals(MarkerArrival.Nearest(markers, guest.Value), (Vec3?)Marker)) return true;
            Clear();
            return false;
        }

        public bool Accept()
        {
            if (Guest == 0) return false;
            Accepted = true;
            return true;
        }

        public void Defer() { Accepted = false; }  // keep the invitation, require a fresh answer once ready

        public bool Decline()
        {
            if (Guest == 0) return false;
            _declinedMarker = Marker;
            _declinedUntil = _until;
            Guest = 0;
            Accepted = false;
            return true;
        }

        public void Clear() { Guest = 0; Accepted = false; _declinedMarker = null; }
    }

    // An accepted MUD3 start may drive its one native Wake prompt during this visit.
    public sealed class WakeConsent
    {
        public byte Guest { get; private set; }
        uint _party;
        long _until;
        public bool Pressed { get; private set; }
        public bool Expired(long now) => Guest != 0 && now >= _until;

        public void Begin(byte guest, uint party, long now)
        {
            Guest = guest;
            _party = party;
            _until = now + 10000;
            Pressed = false;
        }

        public bool Valid(uint party, bool guestAtSite, long now)
        {
            if (Guest != 0 && _party == party && guestAtSite && now < _until) return true;
            Clear();
            return false;
        }

        public bool Press(bool activePrompt)
        {
            if (!activePrompt || Guest == 0 || Pressed) return false;
            Pressed = true;
            return true;
        }

        public void Clear() { Guest = 0; Pressed = false; }
    }
}
