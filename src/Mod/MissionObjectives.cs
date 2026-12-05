// The host's mission objectives on guests' maps ([Convenience] MissionObjectives; the notice and table:
// src/Net/Objective.cs). Host: once a second while a story mission runs, reads the script statics the mission keeps its
// objective markers in, asks the game whether each is a marker and where (DOES_BLIP_EXIST / GET_BLIP_COORDS: what the
// mission itself asks of those same values) and sends the places when they change, and every 5 s. Guest in the mission
// party: a yellow "<host>'s objective" marker on our map for each place, and Waypoints draws our GPS route to the
// nearest (Objectives.Route). The markers go when the host's mission has none, ends, or stops telling us.
using System;
using System.Collections.Generic;
using System.Linq;
using RDR2.Native;
using RDR2Coop.Net;

namespace RDR2Coop.Mod
{
    sealed class MissionObjectives
    {
        public static bool On = true;
        /// <summary>Testing ([Testing] MissionAutopilot): the host's player takes the mission's next step by itself (gets on
        /// the marked wagon, drives to the marked place), so a test sees later objectives and talk with no one at the keys.</summary>
        public static bool Autopilot;
        const string Style = "BLIP_STYLE_OBJECTIVE";

        /// <summary>Guest: the host's objective places we show (empty when none): Waypoints routes to the nearest.</summary>
        public static IList<Vec3> Goals => _shown;
        public IList<Vec3> ActiveGoals => _sentGoals.Count > 0 ? (IList<Vec3>)_sentGoals : Goals;
        public string ActiveText { get; private set; } = "";
        static readonly List<Vec3> _shown = new List<Vec3>();

        // Host
        long _lastMs = -Objectives.SendEveryMs, _sentMs;
        string _sent = "", _mission;
        List<Vec3> _sentGoals = new List<Vec3>();
        ulong[] _buf = new ulong[0];
        readonly HashSet<string> _noTable = new HashSet<string>(), _why = new HashSet<string>();
        string _raw = "";
        readonly List<Vec3> _onSomeone = new List<Vec3>();   // this read's markers on people or vehicles (for the autopilot)
        long _pilotMs;
        Vec3? _drivingTo;
        string _pilotSaid;
        readonly HostObjectiveText _hostText = new HostObjectiveText();
        readonly GuestObjectiveText _guestText = new GuestObjectiveText();
        readonly HashSet<byte> _textRoster = new HashSet<byte>();
        string _textMission;
        bool _sharingText;
        long _lastTextCheck = -Objectives.SendEveryMs;

        // Guest
        List<Vec3> _last = new List<Vec3>();
        long _lastAtMs = -Objectives.StaleMs;
        readonly List<int> _blips = new List<int>();

        public void HostTick(ServerLink link, string mission, bool hosting, long now, string textMission, string failedMission)
        {
            UpdateHostText(link, textMission, failedMission, On && hosting && link.Roster.Count >= 2, now);
            if (now - _lastMs < Objectives.SendEveryMs) return;
            _lastMs = now;
            var goals = new List<Vec3>();
            if (On && hosting && link.Roster.Count >= 2 && mission != null) goals = Read(mission);
            if (Autopilot && mission != null) { if (MissionProbe.InMissionScene) Said("in a story cutscene"); else Pilot(goals, now); }
            if (mission != _mission) { _mission = mission; if (mission != null) CoopScript.Log($"objectives: {mission} keeps its markers in {Objectives.Slots(mission).Length} slots"); }
            string text = Objectives.Encode(goals);
            if (text == _sent && (text.Length == 0 || now - _sentMs < Objectives.ResendMs)) return;
            if (Objectives.Changed(_sentGoals, goals)) CoopScript.Log(goals.Count == 0 ? "objectives: none now" : $"objectives: {mission}: {string.Join("; ", goals)}");
            _sentGoals = goals;
            link.SendNotice(Protocol.Broadcast, NoticeKind.Objective, text);
            if (text.Length == 0) link.SendNotice(Protocol.Broadcast, NoticeKind.Objective, text);   // the last word, twice
            _sent = text; _sentMs = now;
        }

        void UpdateHostText(ServerLink link, string mission, string failedMission, bool sharing, long now)
        {
            _guestText.SelectHost(0);
            if (mission == _textMission && sharing == _sharingText && now - _lastTextCheck < Objectives.SendEveryMs) return;
            _lastTextCheck = now;
            _textMission = mission;
            _sharingText = sharing;
            bool newRoster = !_textRoster.SetEquals(link.Roster.Select(p => p.Id));
            if (newRoster) { _textRoster.Clear(); foreach (var p in link.Roster) _textRoster.Add(p.Id); }
            string current = _hostText.Active;
            if (sharing)
            {
                string cached = UILOG._UILOG_GET_CACHED_OBJECTIVE();
                current = cached;
                if (mission != null && !string.IsNullOrEmpty(cached))
                {
                    current = ObjectiveText.Resolve(cached, Localize);
                    if (current.Length == 0) current = null; // unresolved labels do not establish an empty native cache
                }
            }
            string failureText = sharing && failedMission != null ? ObjectiveText.Resolve(MissionProbe.FailureLabel(), Localize) : null;
            string packet = _hostText.Update(mission, current, newRoster, now, sharing, failedMission, failureText);
            ActiveText = sharing ? _hostText.Active : "";
            if (packet == null) return;
            link.SendNotice(Protocol.Broadcast, NoticeKind.ObjectiveText, packet);
            if ((mission == null && failedMission == null) || !sharing) link.SendNotice(Protocol.Broadcast, NoticeKind.ObjectiveText, packet);
        }

        static string Localize(string key) => HUD.DOES_TEXT_LABEL_EXIST(key) ? HUD._GET_LABEL_TEXT_2(key) : null;

        public void OnTextNotice(byte from, string text, ServerLink link, long now)
        {
            if (!link.IAmHost) _guestText.Receive(from, link.HostId, text, now);
        }

        List<Vec3> Read(string mission)
        {
            var found = new List<Vec3>();
            var slots = Objectives.Slots(mission);
            if (slots.Length == 0)
            {
                if (_noTable.Add(mission)) CoopScript.Log($"objectives: no marker slots known for {mission}: guests follow the host there");
                return found;
            }
            if (!ScriptMemory.Check(ScriptMemory.GameDir())) { Why(mission, "the script memory reader isn't ready"); return found; }
            uint hash = MISC.GET_HASH_KEY(mission);
            if (ScriptMemory.Info(hash, out int size, out int sp) <= 0) { Why(mission, "its script thread wasn't found"); return found; }
            int first = slots[0].Index, last = slots[slots.Length - 1].Index, limit = sp > 0 && sp <= size ? sp : size;
            if (last >= limit) { Why(mission, $"its statics end before slot {last} (size {size}, stack at {sp}): the table doesn't fit this game"); return found; }
            int count = last - first + 1;
            if (_buf.Length < count) _buf = new ulong[count];
            for (int at = 0; at < count; at += 16384)
                if (ScriptMemory.Read(hash, first + at, _buf, at, Math.Min(16384, count - at)) <= 0) { Why(mission, "its statics couldn't be read"); return found; }
            var raw = new List<string>();
            Vec3? partyTarget = null;
            _onSomeone.Clear();
            foreach (var s in slots)
            {
                ulong v = _buf[s.Index - first];
                int b = MissionMap.Handle(v);
                bool exists = b != 0 && !Blips.Mine.Contains(b) && MAP.DOES_BLIP_EXIST(b);
                bool attached = exists && MAP._IS_BLIP_ATTACHED_TO_ANY_ENTITY(b);
                if (v != 0) raw.Add($"{s.Index}={v:X}" + (exists ? (attached ? " (on someone)" : " (a place)") : ""));
                if (!exists) continue;
                var position = CoopScript.ToNet(MAP.GET_BLIP_COORDS(b));
                if (attached) _onSomeone.Add(position);
                if (s.OffEntitiesOnly && attached) continue;   // an enemy's, a friend's or the wagon's marker
                if (Objectives.KeepNearHost(mission, s.Index, attached)) partyTarget = position;
                found.Add(position);
            }
            // What the slots hold, when it changes (a few times a mission): shows a slot that holds something the table
            // didn't expect, or a mission that keeps its markers elsewhere.
            string rawText = string.Join(" ", raw.Take(24)) + (raw.Count > 24 ? $" (+{raw.Count - 24})" : "");
            if (rawText != _raw) { _raw = rawText; CoopScript.Log($"objectives: {mission} slots: {(rawText.Length == 0 ? "all empty" : rawText)}, {found.Count} marker(s)"); }
            return Objectives.Pick(found, CoopScript.ToNet(Peds.Position(PLAYER.PLAYER_PED_ID())), partyTarget);
        }

        // Testing: the mission's next step. On foot by a marked vehicle: into its driver's seat. Driving with a marked
        // place ahead: drive there (asked again when the place changes).
        void Pilot(List<Vec3> goals, long now)
        {
            if (now - _pilotMs < 3000) return;
            _pilotMs = now;
            int me = PLAYER.PLAYER_PED_ID();
            if (!PED.IS_PED_IN_ANY_VEHICLE(me, false))
            {
                _drivingTo = null;
                if (_onSomeone.Count == 0) { Said("on foot, nothing marked on a vehicle"); return; }
                // The marked vehicle is the one nearest a marker on someone (any other vehicle by it, a boat at a jetty, isn't).
                var marks = _onSomeone.Select(CoopScript.ToGame).ToList();
                var near = EntityScan.Vehicles(marks, 6f);
                if (near.Count == 0) { Said($"no vehicle within 6 m of the marked {string.Join("; ", _onSomeone)} (me at {CoopScript.ToNet(Peds.Position(me))})"); return; }
                int v = near.OrderBy(x => marks.Min(m => (ENTITY.GET_ENTITY_COORDS(x, false, false) - m).Length())).First();
                int seat = VEHICLE.GET_PED_IN_VEHICLE_SEAT(v, -1) == 0 ? -1 : -2;   // the driver's seat when free, else any free one
                PED.SET_PED_INTO_VEHICLE(me, v, seat);
                CoopScript.Log($"autopilot: into the marked vehicle {v} ({ENTITY.GET_ENTITY_MODEL(v):X8}) " + (seat == -1 ? "as its driver" : "as a passenger (someone drives it)"));
                return;
            }
            int veh = PED.GET_VEHICLE_PED_IS_IN(me, false);
            if (VEHICLE.GET_PED_IN_VEHICLE_SEAT(veh, -1) != me) { Said($"riding vehicle {veh}, not its driver"); return; }
            if (goals.Count == 0) { Said($"driving vehicle {veh}, no marked place yet"); return; }
            var at = CoopScript.ToNet(Peds.Position(me));
            var goal = goals.OrderBy(g => Vec3.Distance(g, at)).First();
            if (_drivingTo.HasValue && Vec3.Distance(_drivingTo.Value, goal) < 5f) return;
            _drivingTo = goal;
            TASK.TASK_VEHICLE_DRIVE_TO_COORD(me, veh, CoopScript.ToGame(goal), 8f, 0UL, ENTITY.GET_ENTITY_MODEL(veh), MirrorWorld.DriveMode, 6f, 0f);
            CoopScript.Log($"autopilot: driving to {goal} ({Vec3.Distance(goal, at):0} m)");
        }

        void Said(string why)
        {
            if (why == _pilotSaid) return;
            _pilotSaid = why;
            CoopScript.Log("autopilot: " + why);
        }

        // Why a mission's markers weren't read: once a mission and reason.
        void Why(string mission, string why)
        {
            if (_why.Add(mission + why)) CoopScript.Log($"objectives: can't read {mission}'s markers: {why}");
        }

        public void OnNotice(byte from, string text, ServerLink link, long now)
        {
            if (from != link.HostId) return;
            var goals = Objectives.Decode(text);
            if (goals == null) return;
            _last = goals; _lastAtMs = now;
        }

        /// <summary>Guest side, every tick. member: we're in the host's mission party (near or far).</summary>
        public void GuestTick(bool member, byte host, string hostName, long now)
        {
            if (_textRoster.Count != 0) { _textRoster.Clear(); _textMission = null; _hostText.Clear(); }
            _guestText.SelectHost(host);
            ActiveText = _guestText.Display(On && member, now);
            var want = On && member && now - _lastAtMs < Objectives.StaleMs ? _last : new List<Vec3>();
            bool alive = _blips.All(b => MAP.DOES_BLIP_EXIST(b));
            if (alive && want.Count == _shown.Count && want.Zip(_shown, (a, b) => a.Equals(b)).All(x => x)) return;
            if (alive && want.Count > 0 && want.Count == _blips.Count && !Objectives.Changed(_shown, want))
            {
                for (int i = 0; i < want.Count; i++) MAP.SET_BLIP_COORDS(_blips[i], CoopScript.ToGame(want[i]));   // the same goals, moved a little
                _shown.Clear(); _shown.AddRange(want);
                return;
            }
            ClearBlips();
            if (want.Count == 0) { CoopScript.Log("objectives: the host's are off our map"); return; }
            // Names come from strangers: no ~ < > (the game's text markup).
            string name = new string((hostName ?? "host").Where(c => c != '~' && c != '<' && c != '>').ToArray()) + "'s objective";
            foreach (var g in want)
            {
                int b = MAP.BLIP_ADD_FOR_COORDS(MISC.GET_HASH_KEY(Style), CoopScript.ToGame(g));
                if (b == 0) continue;
                MAP._SET_BLIP_NAME(b, name);
                Blips.Mine.Add(b);
                Blips.Note(b);
                _blips.Add(b);
                _shown.Add(g);
            }
            CoopScript.Log($"objectives: {name} on our map: {string.Join("; ", _shown)}");
        }

        public void Clear()
        {
            ClearBlips();
            _hostText.Clear();
            _guestText.SelectHost(0);
            _textRoster.Clear();
            _textMission = null;
            ActiveText = "";
            _lastTextCheck = -Objectives.SendEveryMs;
            _last.Clear(); _lastAtMs = -Objectives.StaleMs;
            _sentGoals.Clear(); _sent = "";
        }

        void ClearBlips()
        {
            for (int i = 0; i < _blips.Count; i++) { int b = _blips[i]; Blips.Remove(ref b); }
            _blips.Clear();
            _shown.Clear();
        }
    }
}
