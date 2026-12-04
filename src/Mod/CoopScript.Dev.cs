// The dev bridge's endpoints and the watchdog (testing only: see DevBridge.cs and Net/Watchdog.cs). Everything here
// runs on the main script tick. Endpoints that change the game are POST; reads are GET.
using System;
using System.Collections.Generic;
using System.IO;
using System.Linq;
using RDR2;
using RDR2.Math;
using RDR2.Native;
using RDR2Coop.Net;

namespace RDR2Coop.Mod
{
    public partial class CoopScript
    {
        static readonly string DevFlagPath = Path.Combine("scripts", "RDR2Coop.devbridge");
        const int DevCheckEveryMs = 2000, DevRetryMs = 30000, NoticeKeep = 20;

        DevBridge _dev;
        bool _devIni, _watchIni, _watchOff;
        int _devPort = DevHttp.DefaultPort;
        long _devCheckMs, _devRetryMs, _watchSampleMs;
        Watchdog _watch;
        internal static int TickErrors;   // errors in the tick since the mod started (the watchdog's tick_error)
        readonly Queue<string> _devNotices = new Queue<string>();
        float _lastGapMs;

        void DevInit(Ini ini)
        {
            _devIni = ini.Get("Testing", "DevBridge", "No").Trim().StartsWith("y", StringComparison.OrdinalIgnoreCase);
            _watchIni = ini.Get("Testing", "Watchdog", "No").Trim().StartsWith("y", StringComparison.OrdinalIgnoreCase);
            int port = ini.Get("Testing", "DevBridgePort", DevHttp.DefaultPort);
            _devPort = port >= 1024 && port <= 65535 ? port : DevHttp.DefaultPort;
        }

        /// <summary>Every tick: starts or stops the bridge as the settings and the flag file say, runs its requests, samples the watchdog.</summary>
        void DevTick(long now, long gap)
        {
            _lastGapMs = gap;
            if (now >= _devCheckMs)
            {
                _devCheckMs = now + DevCheckEveryMs;
                bool want = _devIni || File.Exists(DevFlagPath);
                if (want && _dev == null && now >= _devRetryMs)
                {
                    _dev = DevBridge.TryStart(_devPort, out string error);
                    if (_dev != null) Log($"dev bridge: listening on 127.0.0.1:{_devPort} ({(_devIni ? "[Testing] DevBridge=Yes" : "scripts\\RDR2Coop.devbridge")})");
                    else { _devRetryMs = now + DevRetryMs; Log($"dev bridge: can't listen on 127.0.0.1:{_devPort} ({error}); trying again in 30 s"); }
                }
                else if (!want && _dev != null) { DevStop(); Log("dev bridge: off (flag file gone)"); }
            }
            _dev?.Drain(DevHandle);
            DevActionsTick(now);
            WatchTick(now);
        }

        void DevStop()
        {
            DevActionsStop();   // spawns gone, held controls let go, god mode off
            if (_dev == null) return;
            _dev.Dispose();
            _dev = null;
        }

        void DevNotice(byte from, NoticeMsg n)
        {
            if (_dev == null) return;
            string text = n.Text ?? "";
            if (text.Length > 80) text = text.Substring(0, 80) + "...";
            _devNotices.Enqueue($"{_clock.ElapsedMilliseconds} from {from} {n.Kind}: {text}");
            while (_devNotices.Count > NoticeKeep) _devNotices.Dequeue();
        }

        TestBridge.Snapshot BridgeSnapshot() => new TestBridge.Snapshot
        {
            Mission = _missionProbe.Running,
            DialogueRoot = _dialogue.ActiveRoot,
            DialogueLine = _dialogue.ActiveLine,
            Objectives = _objectives.ActiveGoals,
            ObjectiveText = _objectives.ActiveText,
            CutsceneActive = MissionProbe.InMissionScene || Cutscenes.Active,
            CutsceneName = Cutscenes.ActiveName,
            PlayerCount = Connected ? _link.Roster.Count : 0,
            Role = !Connected ? "offline" : _link.IAmHost ? "host" : "guest",
            HostWorldState = _hostWorld?.StateName ?? "Off",
            Companions = _companions,
            Support = _support,
            Jobs = _jobs,
            Owned = _owned,
            IsDown = _down.IsDown,
        };

        bool Connected => _link != null && _link.State == LinkState.Connected;

        // ---- watchdog ------------------------------------------------------------------------------------------

        bool WatchOn => !_watchOff && (_watchIni || _dev != null);

        void WatchTick(long now)
        {
            if (!WatchOn) { _watch = null; return; }
            if (now < _watchSampleMs) return;
            _watchSampleMs = now + 1000;
            if (_watch == null) { _watch = new Watchdog(); Log("watchdog: on"); }
            foreach (var v in _watch.Feed(WatchSampleNow(now))) Log("watchdog: " + v);
        }

        WatchSample WatchSampleNow(long now)
        {
            bool faded = CAM.IS_SCREEN_FADED_OUT() || CAM.IS_SCREEN_FADING_OUT();
            bool scene = MissionProbe.InMissionScene || Cutscenes.Active || HostWorld.Swapping || DLC.GET_IS_LOADING_SCREEN_ACTIVE()
                         || _down.IsDown || ENTITY.IS_ENTITY_DEAD(PLAYER.PLAYER_PED_ID());
            var puppets = new List<PuppetSample>();
            foreach (var kv in _remotes)
            {
                var r = kv.Value;
                if (r.Puppet == null || !r.Puppet.Exists || !r.HasLast || r.CutsceneHid) continue;
                puppets.Add(new PuppetSample { Id = kv.Key, Drift = Vec3.Distance(ToNet(r.Puppet.Position), r.Last.Position), HeardAgeMs = now - r.HeardMs });
            }
            bool guestInHost = Connected && !_link.IAmHost && _hostWorld != null && _hostWorld.StateName != "Off";
            return new WatchSample
            {
                NowMs = now,
                ScreenFaded = faded,
                SceneExpected = scene,
                Mirrors = MirrorTotal(m => m.MirrorCount),
                Hidden = MirrorTotal(m => m.HiddenCount),
                SaveGuardStuck = _hostWorld != null && _hostWorld.InHostStory && _hostWorld.StateName == "Off" && !guestInHost,
                TickErrors = TickErrors,
                Puppets = puppets,
            };
        }

        int MirrorTotal(Func<MirrorWorld, int> f)
        {
            int n = _mirror != null ? f(_mirror) : 0;
            foreach (var m in _bubbleMirrors.Values) n += f(m);
            return n;
        }

        // ---- endpoints -----------------------------------------------------------------------------------------

        DevBridge.Answer DevHandle(DevRequest q)
        {
            string key = q.Method + " " + q.Path;
            switch (key)
            {
                case "GET /": case "GET /ping": return Ok(new Json().Obj().Key("ok").Bool(true).Key("version").Str(BuildInfo.Version).Key("clockMs").Num(_clock.ElapsedMilliseconds).End());
                case "GET /state": return Ok(DevState());
                case "GET /nearby": return Ok(DevNearby(q.QFloat("radius", 60f), q.QInt("limit", 60)));
                case "GET /net": return Ok(DevNet());
                case "GET /watchdog": return Ok(DevWatchdog());
                case "POST /watchdog":
                    _watchOff = q.Q("on", "1") == "0";
                    if (q.Q("reset") == "1" || _watchOff) _watch = null;
                    return Ok(DevWatchdog());
                case "GET /global": return DevGlobal(q);
                case "GET /log": return Ok(DevLog(q.QInt("after", 0), q.QInt("max", 100)));
                case "POST /cmd": return DevCmd(q.Body.Length > 0 ? q.Body : q.Q("line", ""));
            }
            return DevAction(q);   // CoopScript.DevActions.cs: /act, /world, /mission
        }

        static DevBridge.Answer Ok(Json j) => new DevBridge.Answer(200, j.ToString());

        Json DevState()
        {
            var j = new Json().Obj();
            j.Key("ok").Bool(true).Key("version").Str(BuildInfo.Version).Key("clockMs").Num(_clock.ElapsedMilliseconds).Key("lastFrameGapMs").Num(_lastGapMs);

            j.Key("session").Obj()
             .Key("role").Str(!Connected ? "offline" : _link.IAmHost ? "host" : "guest")
             .Key("myId").Num(_link?.MyId ?? 0).Key("hostId").Num(_link?.HostId ?? 0)
             .Key("players").Num(Connected ? _link.Roster.Count : 0)
             .Key("partyId").Num(_party.Id).Key("partyHost").Bool(_party.IsHosting).Key("partyMember").Bool(_party.IsMember)
             .Key("partyMembers").Arr();
            foreach (byte member in _party.Members) j.Num(member);
            j.End()
             .Key("areaOwner").Num(_owner).Key("bubbles").Bool(_bubbleMode)
             .End();

            var me = Game.Player.Character;
            if (me != null && me.Exists())
            {
                int ped = me.Handle;
                int mount = PED.IS_PED_ON_MOUNT(ped) ? PED.GET_MOUNT(ped) : 0;
                j.Key("player").Obj()
                 .Key("handle").Num(ped).Key("carriedHandle").Num(PED._GET_FIRST_ENTITY_PED_IS_CARRYING(ped))
                 .Key("pickupReady").Bool(RabbitPickupReady(ped))
                 .Key("pos").Vec(ToNet(me.Position)).Key("heading").Num(ENTITY.GET_ENTITY_HEADING(ped), "0.#")
                 .Key("visible").Bool(ENTITY.IS_ENTITY_VISIBLE(ped)).Key("control").Bool(PLAYER.IS_PLAYER_CONTROL_ON(PLAYER.PLAYER_ID()))
                 .Key("health").Num(ENTITY.GET_ENTITY_HEALTH(ped)).Key("maxHealth").Num(ENTITY.GET_ENTITY_MAX_HEALTH(ped, false))
                 .Key("cores").Obj()
                    .Key("health").Num(ATTRIBUTE._GET_ATTRIBUTE_CORE_VALUE(ped, 0))
                    .Key("stamina").Num(ATTRIBUTE._GET_ATTRIBUTE_CORE_VALUE(ped, 1))
                    .Key("deadEye").Num(ATTRIBUTE._GET_ATTRIBUTE_CORE_VALUE(ped, 2)).End()
                 .Key("weapon").Hex(Peds.CurrentWeapon(ped))
                 .Key("mount").Num(mount).Key("mountModel").Hex(mount != 0 ? ENTITY.GET_ENTITY_MODEL(mount) : 0)
                 .Key("vehicle").Num(Peds.VehicleOf(ped))
                 .Key("dead").Bool(ENTITY.IS_ENTITY_DEAD(ped)).Key("down").Bool(_down.IsDown)
                 .Key("wantedScore").Num(LAW.GET_WANTED_SCORE(PLAYER.PLAYER_ID())).Key("bounty").Num(LAW.GET_BOUNTY(PLAYER.PLAYER_ID()))
                 .Key("godmode").Bool(PLAYER.GET_PLAYER_INVINCIBLE(PLAYER.PLAYER_ID()))
                 .End();
            }
            else j.Key("player").Null();

            var goals = _objectives.ActiveGoals ?? new List<Vec3>();
            j.Key("mission").Obj()
             .Key("running").Str(_missionProbe.Running)
             .Key("story").Bool(MissionProbe.StoryMission)
             .Key("checkpoint").Num(MissionProbe.GlobalsOk ? MissionProbe.GInt(1572864 + 9) : -1)
             .Key("checkpointSerial").Num(_link?.IAmHost == true ? _missionProbe.CheckpointSerial : 0)
             .Key("objectiveText").Str(_objectives.ActiveText)
             .Key("objectives").Arr();
            foreach (var g in goals) j.Vec(g);
            j.End();
            if (_link?.IAmHost == true && _missionProbe.Running == "mudtown3" && MissionProbe.GlobalsOk && ScriptMemory.Ready)
            {
                // Build 1491.50 mudtown3 creates the opening wagon in sLocal_579.f_0.
                var slot = new ulong[1];
                if (ScriptMemory.Read(MISC.GET_HASH_KEY("mudtown3"), 579, slot) > 0 && Peds.Exists((int)slot[0])
                    && ENTITY.GET_ENTITY_MODEL((int)slot[0]) == MISC.GET_HASH_KEY("WAGON03X"))
                    j.Key("wagonPos").Vec(ToNet(Peds.Position((int)slot[0])));
            }
            j.Key("dialogue").Str(_dialogue.ActiveRoot).Key("dialogueLine").Num(_dialogue.ActiveRoot != null ? _dialogue.ActiveLine : -1)
             .End();

            j.Key("screen").Obj()
             .Key("fadedOut").Bool(CAM.IS_SCREEN_FADED_OUT()).Key("fadingOut").Bool(CAM.IS_SCREEN_FADING_OUT())
             .Key("fadingIn").Bool(CAM.IS_SCREEN_FADING_IN()).Key("loading").Bool(DLC.GET_IS_LOADING_SCREEN_ACTIVE())
             .Key("cutscene").Bool(MissionProbe.InMissionScene || Cutscenes.Active).Key("cutsceneName").Str(Cutscenes.ActiveName);
            if (_link?.IAmHost == true) j.Key("hostSceneRun").Num(_cutscenes.OutgoingRun);
            if (Connected && !_link.IAmHost)
            {
                j.Key("mud3Starts").Num(_cutscenes.Mud3Starts);
                if (_remotes.TryGetValue(_link.HostId, out var remoteHost) && remoteHost.HasLast && remoteHost.Interp.Fresh(_clock.ElapsedMilliseconds, 2000))
                    j.Key("hostCheckpointSerial").Num(remoteHost.Last.CheckpointSerial);
            }
            if (Connected && !_link.IAmHost && _cutscenes.HostNotice is CutsceneMsg notice)
            {
                bool playing = Cutscenes.Playing && ANIMSCENE.DOES_ANIM_SCENE_EXIST(Cutscenes.Scene)
                    && ANIMSCENE.IS_ANIM_SCENE_RUNNING(Cutscenes.Scene, false);
                int actor = RemotePuppet(_link.HostId)?.Handle ?? 0;
                bool hostInCast = playing && Cutscenes.HostBound && Peds.Exists(actor)
                    && ANIMSCENE.IS_ENTITY_PLAYING_ANIM_SCENE(actor, Cutscenes.Scene);
                j.Key("guestScene").Obj().Key("label").Str(notice.Label).Key("run").Num(notice.Run)
                 .Key("ended").Bool(notice.End).Key("playing").Bool(playing).Key("hostInCast").Bool(hostInCast)
                 .Key("sequence").Num(notice.Sequence)
                 .Key("sceneTime").Num(playing ? ANIMSCENE._GET_ANIM_SCENE_TIME(Cutscenes.Scene) : 0f)
                 .Key("waitingScreen").Bool(_party.Blacked && !Cutscenes.Playing && _clock.ElapsedMilliseconds - _party.LastCutsceneCoverMs < 250).End();
            }
            j.End();

            j.Key("hostWorld").Obj()
             .Key("state").Str(_hostWorld?.StateName ?? "Off").Key("inHostStory").Bool(_hostWorld?.InHostStory == true)
             .Key("swapping").Bool(HostWorld.Swapping)
             .End();

            j.Key("worlds").Obj()
             .Key("ownedCandidates").Num(_owned?.LastCandidates ?? 0).Key("ownedSentPeds").Num(_owned?.LastSentPeds ?? 0).Key("ownedSentVehicles").Num(_owned?.LastSentVehicles ?? 0)
             .Key("mirrors").Num(MirrorTotal(m => m.MirrorCount)).Key("mirrorVehicles").Num(MirrorTotal(m => m.VehicleCount))
             .Key("mirrorTrains").Num(MirrorTotal(m => m.TrainCount)).Key("hidden").Num(MirrorTotal(m => m.HiddenCount))
             .Key("bound").Num(MirrorTotal(m => m.BoundCount)).Key("bubbleMirrors").Num(_bubbleMirrors.Count)
             .Key("ourSpawns").Num(Peds.Ours.Count)
             .Key("puppets").Num(_remotes.Values.Count(r => r.Puppet != null && r.Puppet.Exists))
             .End();

            // The engine's pool lists (they sometimes come back empty for a while: EntityScan.cs).
            j.Key("pools").Obj()
             .Key("peds").Num(World.GetAllPeds().Length).Key("vehicles").Num(World.GetAllVehicles().Length).Key("objects").Num(World.GetAllObjects().Length)
             .End();

            j.Key("watchdog").Obj().Key("on").Bool(WatchOn).Key("violations").Num(_watch?.Total ?? 0).End();
            return j.End();
        }

        Json DevNearby(float radius, int limit)
        {
            radius = Math.Max(1f, Math.Min(radius, 500f));
            limit = Math.Max(1, Math.Min(limit, 300));
            var me = Game.Player.Character;
            var j = new Json().Obj().Key("ok").Bool(true).Key("radius").Num(radius);
            if (me == null || !me.Exists()) return j.Key("entities").Arr().End().End();
            Vector3 at = me.Position;
            int myPed = me.Handle;

            var mirrors = new Dictionary<int, (ushort id, int hpPct, bool vehicle)>();
            var mirrorOwner = new Dictionary<int, byte>();
            if (_mirror != null) { _mirror.Index(mirrors); foreach (var h in mirrors.Keys) mirrorOwner[h] = _owner; }
            foreach (var kv in _bubbleMirrors)
            {
                var one = new Dictionary<int, (ushort, int, bool)>();
                kv.Value.Index(one);
                foreach (var e in one) { mirrors[e.Key] = e.Value; mirrorOwner[e.Key] = kv.Key; }
            }
            var puppetOf = new Dictionary<int, (byte id, bool horse)>();
            foreach (var kv in _remotes)
            {
                var p = kv.Value.Puppet;
                if (p == null) continue;
                if (p.Handle != 0) puppetOf[p.Handle] = (kv.Key, false);
                if (p.HorseHandle != 0) puppetOf[p.HorseHandle] = (kv.Key, true);
            }
            bool hidden(int h) => (_mirror != null && _mirror.IsHidden(h)) || _bubbleMirrors.Values.Any(m => m.IsHidden(h));

            var found = new List<(float d, int h, bool veh)>();
            var points = new[] { at };
            foreach (int h in EntityScan.Peds(points, radius)) { float d = Peds.Position(h).DistanceTo(at); if (d <= radius) found.Add((d, h, false)); }
            foreach (int h in EntityScan.Vehicles(points, radius)) { float d = ENTITY.GET_ENTITY_COORDS(h, true, true).DistanceTo(at); if (d <= radius) found.Add((d, h, true)); }
            found.Sort((a, b) => a.d.CompareTo(b.d));
            j.Key("total").Num(found.Count).Key("entities").Arr();
            foreach (var f in found.Take(limit))
            {
                int h = f.h;
                uint model = ENTITY.GET_ENTITY_MODEL(h);
                string kind;
                if (h == myPed) kind = "me";
                else if (puppetOf.TryGetValue(h, out var pp)) kind = pp.horse ? "puppetHorse" : "puppet";
                else if (mirrors.TryGetValue(h, out var mi)) kind = mi.vehicle ? "mirrorVehicle" : "mirror";
                else if (f.veh) kind = "vehicle";
                else if (PED.IS_PED_A_PLAYER(h)) kind = "player";
                else if (PED._IS_THIS_MODEL_A_HORSE(model)) kind = "horse";
                else if (!PED.IS_PED_HUMAN(h)) kind = "animal";
                else kind = "ped";

                j.Obj().Key("handle").Num(h).Key("kind").Str(kind).Key("model").Hex(model).Key("dist").Num(f.d, "0.#")
                 .Key("pos").Vec(ToNet(ENTITY.GET_ENTITY_COORDS(h, true, true)));
                if (puppetOf.TryGetValue(h, out var pu)) j.Key("player").Num(pu.id);
                if (mirrors.TryGetValue(h, out var m))
                {
                    j.Key("netId").Num(m.id).Key("owner").Num(mirrorOwner.TryGetValue(h, out byte o) ? o : 0);
                    if (!m.vehicle && _link != null && !_link.IAmHost && o == _link.HostId)
                    {
                        byte? carrier = HostMissionCarrier(m.id);
                        if (carrier.HasValue)
                            j.Key("missionCarrier").Num(carrier.Value).Key("carryState").Num(ENTITY.GET_CARRIABLE_ENTITY_STATE(h))
                             .Key("nativeCarrier").Num(PED._GET_CARRIER_AS_PED(h)).Key("pickupReachable").Bool(ReachableRabbit(myPed, h));
                    }
                    if (!m.vehicle) j.Key("ownerHpPct").Num(m.hpPct);
                }
                j.Key("health").Num(ENTITY.GET_ENTITY_HEALTH(h)).Key("dead").Bool(ENTITY.IS_ENTITY_DEAD(h));
                if (!f.veh)
                {
                    j.Key("combat").Bool(PED.IS_PED_IN_COMBAT(h, 0)).Key("ragdoll").Bool(PED.IS_PED_RAGDOLL(h))
                     .Key("hogtied").Bool(PED.IS_PED_HOGTIED(h)).Key("onMount").Bool(PED.IS_PED_ON_MOUNT(h));
                    if (hidden(h)) j.Key("hiddenByMirror").Bool(true);
                    if (Peds.Ours.Contains(h)) j.Key("ours").Bool(true);
                }
                j.End();
            }
            return j.End().End();
        }

        Json DevNet()
        {
            long now = _clock.ElapsedMilliseconds;
            var j = new Json().Obj().Key("ok").Bool(true)
                .Key("state").Str(_link?.State.ToString() ?? "none")
                .Key("myId").Num(_link?.MyId ?? 0).Key("hostId").Num(_link?.HostId ?? 0);
            j.Key("hostScene").Str(_link?.IAmHost == true && MissionProbe.InMissionScene ? MissionProbe.SceneLabel : null)
                .Key("sceneHandle").Num(MissionProbe.InMissionScene ? MissionProbe.Scene : 0);
            if (_mud3Rig.Active && Peds.Exists(_mud3Rig.WagonHandle))
                j.Key("mud3Wagon").Obj().Key("handle").Num(_mud3Rig.WagonHandle).Key("pos").Vec(ToNet(Peds.Position(_mud3Rig.WagonHandle)))
                    .Key("roll").Num(ENTITY.GET_ENTITY_ROLL(_mud3Rig.WagonHandle)).Key("upsideDown").Bool(ENTITY.IS_ENTITY_UPSIDEDOWN(_mud3Rig.WagonHandle)).End();
            if (_link != null)
                j.Key("packets").Obj().Key("in").Num(_link.PacketsIn).Key("out").Num(_link.PacketsOut)
                 .Key("bytesIn").Num(_link.BytesIn).Key("bytesOut").Num(_link.BytesOut).End();
            j.Key("roster").Arr();
            if (_link != null)
                foreach (var e in _link.Roster)
                {
                    j.Obj().Key("id").Num(e.Id).Key("name").Str(e.Name).Key("role").Str(e.Role.ToString()).Key("build").Str(e.Build);
                    if (_remotes.TryGetValue(e.Id, out var r))
                    {
                        j.Key("heardAgeMs").Num(now - r.HeardMs).Key("hasState").Bool(r.HasLast);
                        if (r.HasLast) j.Key("pos").Vec(r.Last.Position).Key("following").Num(r.Last.Following).Key("health").Num(r.Last.Health)
                                        .Key("stateSeq").Num(r.Last.Seq).Key("carrying").Num(r.Last.Carrying).Key("carryKind").Num(r.Last.CarryKind)
                                        .Key("carryOwner").Num(r.Last.CarryOwner).Key("carriedEntityId").Num(r.Last.CarriedEntityId)
                                        .Key("stateTimeMs").Num(r.Last.TimeMs).Key("weapon").Num(r.Last.Weapon).Key("shots").Num(r.Last.Shots)
                                        .Key("aiming").Bool((r.Last.Pose & PoseFlags.Aiming) != 0).Key("aimAt").Vec(r.Last.AimAt)
                                        .Key("checkpointSerial").Num(r.Last.CheckpointSerial)
                                        .Key("downed").Bool((r.Last.Flags & StateFlags.Downed) != 0).Key("flags").Str(r.Last.Flags.ToString());
                        bool has = r.Puppet != null && r.Puppet.Exists;
                        j.Key("puppet").Num(has ? r.Puppet.Handle : 0);
                        if (has && r.HasLast) j.Key("puppetDrift").Num(Vec3.Distance(ToNet(r.Puppet.Position), r.Last.Position), "0.##");
                        if (has)   // what the eye gets: a stand-in can exist and still be unseen (the beta.22 vanished guest)
                        {
                            int ph = r.Puppet.Handle;
                            if (_mud3Rig.Active) j.Key("puppetRigClear").Bool(_mud3Rig.Clear(r.Puppet.Position));
                            j.Key("puppetPos").Vec(ToNet(r.Puppet.Position)).Key("puppetFrozen").Bool(ENTITY._IS_ENTITY_FROZEN(ph))
                             .Key("sceneStaged").Bool(r.Puppet.SceneStandIn.Active).Key("stageHidden").Bool(r.Puppet.SceneStandIn.Hidden);
                            if (r.Puppet.SceneStandIn.Active)
                            {
                                var stage = r.Puppet.SceneStandIn;
                                if (stage.AnkleHeight() is float ankle) j.Key("ankleHeight").Num(ankle, "0.###");
                                if (stage.RightAnkleHeight() is float rightAnkle) j.Key("rightAnkleHeight").Num(rightAnkle, "0.###");
                                if (stage.ScreenPoint(out float sx, out float sy))
                                    j.Key("screenX").Num(sx, "0.###").Key("screenY").Num(sy, "0.###");
                            }
                            var mePed = Game.Player.Character;
                            j.Key("puppetVisible").Bool(ENTITY.IS_ENTITY_VISIBLE(ph)).Key("puppetAlpha").Num(ENTITY.GET_ENTITY_ALPHA(ph))
                             .Key("puppetDead").Bool(ENTITY.IS_ENTITY_DEAD(ph));
                            if (mePed != null && mePed.Exists()) j.Key("puppetDist").Num(Vec3.Distance(ToNet(r.Puppet.Position), ToNet(mePed.Position)), "0.#");
                        }
                        j.Key("cutsceneHidden").Bool(r.CutsceneHid);
                    }
                    j.End();
                }
            j.End().Key("notices").Arr();
            foreach (var n in _devNotices) j.Str(n);
            return j.End().End();
        }

        Json DevWatchdog()
        {
            var j = new Json().Obj().Key("ok").Bool(true).Key("on").Bool(WatchOn).Key("total").Num(_watch?.Total ?? 0);
            if (WatchOn)
            {
                var s = WatchSampleNow(_clock.ElapsedMilliseconds);
                j.Key("now").Obj().Key("screenFaded").Bool(s.ScreenFaded).Key("sceneExpected").Bool(s.SceneExpected)
                 .Key("mirrors").Num(s.Mirrors).Key("hidden").Num(s.Hidden).Key("saveGuardStuck").Bool(s.SaveGuardStuck)
                 .Key("tickErrors").Num(s.TickErrors)
                 .Key("blackForMs").Num(_watch?.BlackForMs ?? 0)
                 .Key("saveGuard").Obj().Key("locked").Bool(_hostWorld?.InHostStory == true).Key("hostWorldState").Str(_hostWorld?.StateName ?? "Off").End()
                 .End();
            }
            j.Key("violations").Arr();
            if (_watch != null)
                foreach (var v in _watch.Recent)
                    j.Obj().Key("atMs").Num(v.AtMs).Key("rule").Str(v.Rule).Key("detail").Str(v.Detail).End();
            return j.End().End();
        }

        DevBridge.Answer DevGlobal(DevRequest q)
        {
            if (!MissionProbe.GlobalsOk) return new DevBridge.Answer(503, DevHttp.Error("global reads are off: this game build's globals don't match the decompiled ones"));
            int index = q.QInt("index", -1), count = q.QInt("count", 1);
            if (index < 0 || index > 4000000) return new DevBridge.Answer(400, DevHttp.Error("index must be 0..4000000"));
            count = Math.Max(1, Math.Min(count, 64));
            var j = new Json().Obj().Key("ok").Bool(true).Key("index").Num(index).Key("ints").Arr();
            for (int i = 0; i < count; i++) j.Num(MissionProbe.GInt(index + i));
            j.End().Key("floats").Arr();
            for (int i = 0; i < count; i++) j.Num(MissionProbe.GFloat(index + i), "0.####");
            return Ok(j.End().End());
        }

        static Json DevLog(int after, int max)
        {
            var j = new Json().Obj().Key("ok").Bool(true).Key("lines").Arr();
            foreach (var l in DevBridge.LogSince(after, Math.Max(1, Math.Min(max, 400)))) j.Str(l);
            return j.End().End();
        }

        DevBridge.Answer DevCmd(string text)
        {
            var lines = text.Replace("\r", "").Split('\n').Select(l => l.Trim()).Where(l => l.Length > 0 && !l.StartsWith("#")).ToList();
            if (lines.Count == 0) return new DevBridge.Answer(400, DevHttp.Error("no command (send them as the body, one per line, or ?line=)"));
            var j = new Json().Obj().Key("ok").Bool(true).Key("ran").Arr();
            foreach (var l in lines)
            {
                TestBridge.RunCommand(l, BridgeSnapshot, m => { _goToMission = m; GoToMission(); }, TravelTo);
                j.Str(l);
            }
            return Ok(j.End().End());
        }
    }
}
