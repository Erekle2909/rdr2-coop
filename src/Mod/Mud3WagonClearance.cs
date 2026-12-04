using System;
using System.Collections.Generic;
using RDR2.Math;
using RDR2.Native;
using RDR2Coop.Net;

namespace RDR2Coop.Mod
{
    // mudtown3_intro creates WAGON03X at this transform (1491.50, func_139) in slot 24.
    // Exclude the authored volume before the vehicle streams, then also check its live
    // transform, harness team and cast. No operation here changes a mission entity.
    sealed class Mud3WagonClearance
    {
        static readonly Vector3 Spawn = new Vector3(-102.0015f, -25.9114f, 95.91282f);
        const float Heading = -33.10399f;
        readonly ulong[] _intro = new ulong[5], _main = new ulong[1];
        readonly Dictionary<uint, (Vec3 low, Vec3 high)> _bounds = new Dictionary<uint, (Vec3, Vec3)>();
        readonly Dictionary<int, uint> _actors = new Dictionary<int, uint>();
        readonly Dictionary<byte, Vector3> _waiting = new Dictionary<byte, Vector3>();
        readonly Dictionary<byte, long> _retry = new Dictionary<byte, long>();
        readonly List<int> _obstacles = new List<int>();
        uint _model, _introScript, _mainScript;
        int _wagon;
        bool _reserveSpawn, _hasTeam;
        long _until;
        long _now, _refresh;
        bool _hadIntro, _hadMain;
        public bool Active { get; private set; }
        public int WagonHandle => _wagon;

        public void Update(bool intro, bool main, Vector3 host, long now)
        {
            _now = now;
            bool camp = host.DistanceTo(Spawn) < 80f;
            bool relevant = camp && (intro || main);
            if (relevant) _until = now + 5000;
            Active = relevant || now < _until;
            if (!Active)
            {
                _wagon = 0; _refresh = 0; _actors.Clear(); _waiting.Clear(); _retry.Clear(); _obstacles.Clear();
                return;
            }
            if (_hadIntro == intro && _hadMain == main && now < _refresh) return;
            _hadIntro = intro; _hadMain = main;
            _refresh = now + 100;  // pairwise suppression still runs every frame against the most recent members
            if (_model == 0)
            {
                _model = MISC.GET_HASH_KEY("WAGON03X");
                _introScript = MISC.GET_HASH_KEY("mudtown3_intro");
                _mainScript = MISC.GET_HASH_KEY("mudtown3");
            }
            if (MissionProbe.GlobalsOk && ScriptMemory.Ready)
            {
                if (intro && ScriptMemory.Read(_introScript, 20, _intro) > 0)
                {
                    for (int i = 0; i < 4; i++) Remember((int)_intro[i]);
                    RememberWagon((int)_intro[4]);
                }
                if (main && ScriptMemory.Read(_mainScript, 579, _main) > 0) RememberWagon((int)_main[0]);
            }
            if (!Wagon(_wagon)) _wagon = 0;
            if (_wagon == 0) RememberWagon(VEHICLE.GET_CLOSEST_VEHICLE(Spawn, 6f, _model, 0));
            _reserveSpawn = intro || _wagon == 0;
            _hasTeam = false;
            _obstacles.Clear();
            if (_wagon != 0)
            {
                _obstacles.Add(_wagon);
                for (int i = 0; i < 6; i++)
                {
                    int horse = VEHICLE._GET_PED_IN_DRAFT_HARNESS(_wagon, i);
                    if (Peds.Exists(horse) && !_obstacles.Contains(horse)) { _obstacles.Add(horse); _hasTeam = true; }
                }
            }
            foreach (var pair in _actors)
                if (Peds.Exists(pair.Key) && ENTITY.GET_ENTITY_MODEL(pair.Key) == pair.Value) _obstacles.Add(pair.Key);
            foreach (int part in Cutscenes.HostParts)
                if (Peds.Exists(part) && ENTITY.IS_ENTITY_A_PED(part) && !_obstacles.Contains(part)) _obstacles.Add(part);
            int me = PLAYER.PLAYER_PED_ID();
            if (Peds.Exists(me)) _obstacles.Add(me);
        }

        bool Wagon(int h) => Peds.Exists(h) && ENTITY.IS_ENTITY_A_VEHICLE(h) && ENTITY.GET_ENTITY_MODEL(h) == _model;
        void RememberWagon(int h) { if (Wagon(h)) _wagon = h; }
        void Remember(int h)
        {
            if (Peds.Exists(h) && ENTITY.IS_ENTITY_A_PED(h)) _actors[h] = ENTITY.GET_ENTITY_MODEL(h);
        }

        unsafe (Vec3 low, Vec3 high) Bounds(uint model, bool vehicle)
        {
            if (_bounds.TryGetValue(model, out var size)) return size;
            float* lo = stackalloc float[6]; float* hi = stackalloc float[6];
            for (int i = 0; i < 6; i++) { lo[i] = 0; hi[i] = 0; }
            MISC.GET_MODEL_DIMENSIONS(model, (Vector3*)lo, (Vector3*)hi);
            size = (new Vec3(lo[0], lo[2], lo[4]), new Vec3(hi[0], hi[2], hi[4]));
            if (hi[0] > lo[0] && hi[2] > lo[2] && hi[4] > lo[4]) _bounds[model] = size;
            else size = vehicle ? (new Vec3(-2,-4,-1), new Vec3(2,4,3)) : (new Vec3(-1,-2,-1.5f), new Vec3(1,2,2));
            return size;
        }

        public bool Clear(Vector3 p) => Clear(p, 0);

        bool Clear(Vector3 p, int ignore)
        {
            if (!Active) return true;
            if (_reserveSpawn)
            {
                var box = Bounds(_model, true);
                var local = CutsceneEdge.LocalAt(CoopScript.ToNet(p), CoopScript.ToNet(Spawn), Heading);
                if (CutsceneEdge.NearBody(local, box.low, box.high)) return false;
                if (!_hasTeam && CutsceneEdge.NearBody(local, new Vec3(-1.8f, box.high.Y, -1f),
                    new Vec3(1.8f, box.high.Y + 4f, 2.5f))) return false;
            }
            foreach (int entity in _obstacles)
            {
                if (entity == ignore || !Peds.Exists(entity)) continue;
                if (Overlaps(entity, p)) return false;
            }
            return true;
        }

        bool Overlaps(int entity, Vector3 p)
        {
            var box = Bounds(ENTITY.GET_ENTITY_MODEL(entity), ENTITY.IS_ENTITY_A_VEHICLE(entity));
            var local = ENTITY.GET_OFFSET_FROM_ENTITY_GIVEN_WORLD_COORDS(entity, p);
            return CutsceneEdge.NearBody(CoopScript.ToNet(local), box.low, box.high);
        }

        // Other camp actors and vehicles may walk into today's anchor between cuts.
        // Scan once at release and use the same set while selecting and verifying the landing.
        public Func<Vector3, bool> ReleaseSpace(int ped, Vector3 center)
        {
            var centers = new[] { center };
            var nearby = EntityScan.Peds(centers, 20f);
            nearby.AddRange(EntityScan.Vehicles(centers, 20f));
            nearby.RemoveAll(h => h == ped || !Peds.Exists(h) || Peds.Position(h).DistanceTo(center) > 22f);
            return point => Clear(point, ped) && !nearby.Exists(h => Peds.Exists(h) && Overlaps(h, point));
        }

        public void Protect(int ped)
        {
            if (!Active || !Peds.Exists(ped)) return;
            foreach (int other in _obstacles)
                if (other != ped && Peds.Exists(other)) ENTITY.SET_ENTITY_NO_COLLISION_ENTITY(ped, other, true);
        }

        public Vector3? SafePosition(Vector3 requested, byte seat, int ped, Func<Vector3, bool> check = null)
        {
            if (check == null) check = Clear;
            if (check(requested)) { _waiting.Remove(seat); _retry.Remove(seat); return requested; }
            if (_waiting.TryGetValue(seat, out var cached) && check(cached)) return cached;
            if (_retry.TryGetValue(seat, out long next) && next > _now) return null;
            var place = LandingSpot.Near(Spawn, Heading, seat, ped, p =>
            {
                if (!check(p)) return false;
                foreach (var pair in _waiting)
                    if (pair.Key != seat && pair.Value.DistanceTo(p) < 1.3f) return false;
                return true;
            }, wide: true, requireClearPath: false); // the initial point can be inside the wagon
            if (place.HasValue) _waiting[seat] = place.Value;
            else _retry[seat] = _now + 350;
            return place;
        }
    }
}
