// Keeps scripts\RDR2Coop.lastrun up to date while the game runs and logs what it says at the next start (Net/LastRun.cs).
// The mod stopping in the normal way (Insert, a reload) removes the file; a game that goes down leaves it behind.
using System;
using System.IO;
using RDR2.Native;
using RDR2Coop.Net;

namespace RDR2Coop.Mod
{
    static class LastRunLog
    {
        static readonly string FilePath = Path.Combine("scripts", "RDR2Coop.lastrun");
        const int LookEveryMs = 500;
        static string _process = "", _lastKey;
        static long _nextLookMs, _nextWriteMs;
        static bool _failed;

        public static void AtStart()
        {
            try
            {
                using (var p = System.Diagnostics.Process.GetCurrentProcess())
                    _process = p.Id + "-" + p.StartTime.ToUniversalTime().Ticks;
                if (!File.Exists(FilePath)) return;
                string line = LastRun.Read(File.ReadAllText(FilePath))?.Describe(_process);
                if (line != null) CoopScript.Log(line);
                File.Delete(FilePath);
            }
            catch (Exception e) { CoopScript.Log("last session: couldn't be read: " + e.Message); }
        }

        public static void Tick(long now, MissionProbe probe, ServerLink link, int people, int vehicles)
        {
            if (_failed || now < _nextLookMs) return;
            _nextLookMs = now + LookEveryMs;
            bool connected = link.State == LinkState.Connected;
            var run = new LastRun
            {
                Version = BuildInfo.Version, Process = _process, Seen = DateTime.Now,
                Mission = probe.Running ?? probe.Intro ?? "", Scene = MissionProbe.InMissionScene ? MissionProbe.SceneLabel ?? "" : "",
                Role = !connected ? "" : link.IAmHost ? "host" : "guest", Players = connected ? link.Roster.Count : 1,
                People = people, Vehicles = vehicles,
                Menu = HUD.IS_PAUSE_MENU_ACTIVE(), Loading = DLC.GET_IS_LOADING_SCREEN_ACTIVE(),
            };
            if (run.Key == _lastKey && now < _nextWriteMs) return;
            _lastKey = run.Key;
            _nextWriteMs = now + LastRun.EveryMs;
            try { File.WriteAllText(FilePath, run.Write()); }
            catch (IOException) { }   // someone is reading it: the next write will do
            catch (Exception e) { _failed = true; CoopScript.Log("last session: can't be kept: " + e.Message); }
        }

        public static void OnStop()
        {
            try { File.Delete(FilePath); } catch (Exception) { }
        }
    }
}
