// Being drunk on the other screen ([Visuals] Stance): our own level goes out as a notice (rules in
// src/Net/DrunkShare.cs), and a partner's stand-in sways as much as they do. Their controls and their
// camera stay theirs; only the ped here is set. Nothing is created, so there is nothing to clean up.
using System;
using System.Collections.Generic;
using System.Globalization;
using RDR2;
using RDR2.Native;
using RDR2Coop.Net;

namespace RDR2Coop.Mod
{
    static class Drunk
    {
        static readonly DrunkSender _sender = new DrunkSender();
        static readonly DrunkBook _book = new DrunkBook();
        static readonly Dictionary<byte, (int Ped, byte Level)> _shown = new Dictionary<byte, (int, byte)>();
        static long _readMs = -1;
        static float _level;
        static byte _logged;
        static bool _scaleSaid;

        public static void Tick(ServerLink link, int me, IDictionary<byte, Puppet> puppets, long now)
        {
            if (MissionProbe.InMissionScene || Cutscenes.Playing) return;   // a scene tick takes no new native
            if (_readMs < 0 || now - _readMs >= 1000)
            {
                _readMs = now;
                float level = 0f;
                try { level = me == 0 ? 0f : PED._GET_PED_DRUNKNESS(me); }
                catch (Exception) { level = 0f; }
                if (float.IsNaN(level) || level < 0f) level = 0f;
                if (level > 1f)   // some builds answer 0 .. 255
                {
                    level /= 255f;
                    if (!_scaleSaid) { _scaleSaid = true; CoopScript.Log("drunk: the game's level reads above 1 (0-255): divided by 255"); }
                }
                _level = level;
            }
            string text = _sender.Tick(_level, now);
            if (text != null)
            {
                link.SendNotice(Protocol.Broadcast, NoticeKind.Drunk, text);
                byte own = byte.Parse(text, CultureInfo.InvariantCulture);
                if (own != _logged)
                {
                    _logged = own;
                    CoopScript.Log(own >= DrunkShare.Sober ? $"drunk: our level {own}" : "drunk: sober");
                }
            }
            if (puppets == null) return;
            foreach (var kv in puppets)
            {
                var p = kv.Value;
                if (p == null || !p.Exists || !PED.IS_PED_HUMAN(p.Handle) || Cutscenes.Scripted.Contains(p.Handle)) continue;
                byte level = _book.Level(kv.Key, now);
                bool known = _shown.TryGetValue(kv.Key, out var had);
                if (known && had.Ped == p.Handle && had.Level == level) continue;
                // A new stand-in that is sober is left as it is.
                if (level == 0 && (!known || had.Ped != p.Handle)) { _shown[kv.Key] = (p.Handle, level); continue; }
                PED._SET_PED_DRUNKNESS(p.Handle, level > 0, level / 255f);
                AUDIO.SET_PED_IS_DRUNK(p.Handle, level > 0);
                CoopScript.Log($"drunk: partner {kv.Key}'s stand-in set to {level} of 255");
                _shown[kv.Key] = (p.Handle, level);
            }
        }

        public static void OnNotice(byte from, string text, long now) => _book.OnNotice(from, text, now);

        public static void Remove(byte id)
        {
            _book.Remove(id);
            _shown.Remove(id);
        }

        public static void Clear()
        {
            _book.Clear();
            _shown.Clear();
            _sender.Reset();
            _readMs = -1;
            _logged = 0;
            _scaleSaid = false;
        }
    }
}
