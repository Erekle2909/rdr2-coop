// The mission leash (src/Mod/MissionLeash.cs uses it): how far from the host a guest in a story mission may go.
// Pure: no game calls. The zones are the author's numbers: a warning from 150 m, and movement away from the host
// stopped at 200 m. Past 300 m the leash lets go and MissionParty's own "going to the host" prompt takes over.
// It arms only once we have been within 200 m: a guest who joined far away is walked in by that prompt first,
// never dragged.
using System;

namespace RDR2Coop.Net
{
    public enum LeashZone { Free, Warn, Stop }

    // The host's on/off switch as a guest last heard it (NoticeKind.Leash, "on" or "off"): while the host is quiet
    // (paused, loading, gone) the leash lets go rather than holding a guest forever.
    public sealed class LeashSetting
    {
        public const int SendEveryMs = 3000, StaleMs = 10000;
        long _at = -1;
        bool _on;

        public static string Write(bool on) => on ? "on" : "off";

        public void OnNotice(string text, long now)
        {
            string first = (text ?? "").Split(' ')[0];   // fields a newer version adds are left for it
            if (first == "on") { _on = true; _at = now; }
            else if (first == "off") { _on = false; _at = now; }
        }

        public bool On(long now) => _on && now - _at <= StaleMs;

        public void Reset() { _on = false; _at = -1; }
    }

    public sealed class Leash
    {
        public const float WarnAt = 150f, StopAt = 200f, LetGoAt = Authority.LeaveRadius;

        public bool Armed { get; private set; }

        /// <summary>Each tick: the zone for this distance from the host. on: the host has the leash on.</summary>
        public LeashZone Tick(bool on, float distance)
        {
            if (!on || distance > LetGoAt) { Armed = false; return LeashZone.Free; }
            if (distance <= StopAt) Armed = true;
            if (!Armed) return LeashZone.Free;
            if (distance >= StopAt) return LeashZone.Stop;
            if (distance >= WarnAt) return LeashZone.Warn;
            return LeashZone.Free;
        }
    }
}
