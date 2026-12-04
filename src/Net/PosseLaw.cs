using System;
using System.Collections.Generic;
using System.Globalization;

namespace RDR2Coop.Net
{
    // Separate from the personal Law notice. An accomplice never reissues the underlying crime.
    public struct PosseLawEvent
    {
        public const uint Accomplice = 0xAF074F6D;
        public uint Id, Crime;
        public byte Culprit;
        public Vec3 At;

        static readonly HashSet<uint> Crimes = new HashSet<uint>(Array.ConvertAll(new[] {
            "ARSON", "ASSAULT", "ASSAULT_HORSE", "ASSAULT_LAW", "ASSAULT_LIVESTOCK", "BANK_ROBBERY",
            "BURGLARY", "CHEATING", "DISTURBANCE", "EXPLOSION", "GRAVE_ROBBERY", "HIT_AND_RUN", "HIT_AND_RUN_LAW",
            "INTIMIDATION", "JACK_HORSE", "JACK_VEHICLE", "JAIL_BREAK", "KIDNAPPING", "KIDNAPPING_LAW",
            "LASSO_ASSAULT", "LAW_IS_THREATENED", "LOOTING", "MURDER", "MURDER_HORSE", "MURDER_LAW",
            "MURDER_LIVESTOCK", "PROPERTY_DESTRUCTION", "RESIST_ARREST", "ROBBERY", "STAGECOACH_ROBBERY",
            "STOLEN_GOODS", "THEFT", "THEFT_HORSE", "THEFT_LIVESTOCK", "THEFT_VEHICLE", "THREATEN", "THREATEN_LAW",
            "TRAIN_ROBBERY", "TRAMPLE", "TRAMPLE_LAW", "TRESPASSING", "UNARMED_ASSAULT", "VANDALISM",
            "VANDALISM_VEHICLE", "VEHICLE_DESTRUCTION"
        }, name => LawRules.Joaat("CRIME_" + name)));

        public static bool KnownCrime(uint crime) => Crimes.Contains(crime);
        public static bool ValidPlayer(byte id) => id != 0 && id != Protocol.Broadcast;
        public string Format() => string.Format(CultureInfo.InvariantCulture, "v1 {0} {1} {2:X8} {3:0} {4:0} {5:0}", Id, Culprit, Crime, At.X, At.Y, At.Z);

        public static bool TryParse(string text, out PosseLawEvent e)
        {
            e = default;
            if (text == null || text.Length > 100) return false;
            var f = text.Split(' ');
            var inv = CultureInfo.InvariantCulture;
            if (f.Length != 7 || f[0] != "v1" || !uint.TryParse(f[1], NumberStyles.None, inv, out e.Id) || e.Id == 0
                || !byte.TryParse(f[2], NumberStyles.None, inv, out e.Culprit) || !ValidPlayer(e.Culprit)
                || !uint.TryParse(f[3], NumberStyles.AllowHexSpecifier, inv, out e.Crime) || !KnownCrime(e.Crime)) return false;
            bool Coordinate(string s, out int n) => int.TryParse(s, NumberStyles.AllowLeadingSign, inv, out n) && n >= -20000 && n <= 20000;
            if (!Coordinate(f[4], out int x) || !Coordinate(f[5], out int y) || !Coordinate(f[6], out int z)) return false;
            e.At = new Vec3(x, y, z);
            return true;
        }
    }

    public sealed class PosseLawGate
    {
        public const float Radius = 80f;
        public const int IncidentMs = 3000;
        const StateFlags Unavailable = StateFlags.Dead | StateFlags.Downed | StateFlags.InCutscene | StateFlags.ScreenFaded | StateFlags.InMission;
        readonly Dictionary<byte, uint> _latest = new Dictionary<byte, uint>();
        readonly Dictionary<byte, long> _lastCharge = new Dictionary<byte, long>();
        readonly LawGate _rate = new LawGate();

        public static bool Nearby(PlayerState? p, Vec3 at) => p.HasValue && (p.Value.Flags & Unavailable) == 0
            && Vec3.Distance(p.Value.Position, at) <= Radius;

        // Classic worlds have one authority. In bubbles, a linked game can also witness its own player.
        public bool Accept(byte from, byte owner, byte self, PosseLawEvent e, PlayerState? sender, PlayerState? culprit,
                           Vec3 here, bool enabled, long now, bool peerOwnsWorld = false)
        {
            if (!enabled || !PosseLawEvent.ValidPlayer(from) || !PosseLawEvent.ValidPlayer(owner) || !PosseLawEvent.ValidPlayer(self)
                || !PosseLawEvent.ValidPlayer(e.Culprit) || e.Culprit == self || (from != owner && !(peerOwnsWorld && from == e.Culprit))
                || !PosseLawEvent.KnownCrime(e.Crime) || e.Id == 0 || !sender.HasValue || (sender.Value.Flags & Unavailable) != 0
                || !(Vec3.Distance(sender.Value.Position, e.At) <= Authority.LeaveRadius) || !Nearby(culprit, e.At)
                || !(Vec3.Distance(here, e.At) <= Radius) || !(Vec3.Distance(here, culprit.Value.Position) <= Radius)) return false;
            if (_latest.TryGetValue(from, out var last) && unchecked((int)(e.Id - last)) <= 0) return false;
            _latest[from] = e.Id;
            if ((_lastCharge.TryGetValue(e.Culprit, out var at) && now - at < IncidentMs) || !_rate.Allow(now)) return false;
            _lastCharge[e.Culprit] = now;
            return true;
        }

        public void Drop(byte peer) { _latest.Remove(peer); _lastCharge.Remove(peer); }
    }
}
