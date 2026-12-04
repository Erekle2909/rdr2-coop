using System;
using System.Collections.Generic;
using RDR2.Math;
using RDR2.Native;
using RDR2Coop.Net;

namespace RDR2Coop.Mod
{
    sealed class HostSceneStandIn
    {
        int _actor, _scene, _foot = -1, _rightFoot = -1;
        readonly SceneFooting _footing = new SceneFooting();
        Vector3? _firstVisible;
        bool _anchored, _froze, _collisionOff;
        long _nextTry;
        public bool Active => _actor != 0;
        public bool Hidden { get; private set; }
        public Vector3? Anchor { get; private set; }

        public static unsafe bool Project(Vector3 p, out float x, out float y)
        {
            float sx = 0, sy = 0;
            bool ok = GRAPHICS.GET_SCREEN_COORD_FROM_WORLD_COORD(p.X, p.Y, p.Z, &sx, &sy);
            x = sx; y = sy;
            return ok;
        }

        static bool Torso(Vector3 feet, out float x, out float y) => Project(new Vector3(feet.X, feet.Y, feet.Z + 1f), out x, out y);
        static bool AtEdge(Vector3 feet) => CutsceneEdge.InFrame(Torso(feet, out float x, out float y), x, y);
        public bool ScreenPoint(out float x, out float y)
        {
            x = y = 0;
            return Active && _foot >= 0 && Torso(ENTITY.GET_WORLD_POSITION_OF_ENTITY_BONE(_actor, _foot), out x, out y);
        }

        bool Framed() => CutsceneEdge.CanShow(ScreenPoint(out float x, out float y), x, y, !Hidden);

        public void HideOutsideShot(int scene)
        {
            if (!Active || Hidden || _scene != scene || !Peds.Exists(_actor) || Cutscenes.Scripted.Contains(_actor)
                || ANIMSCENE.IS_ENTITY_PLAYING_ANIM_SCENE(_actor, scene) || Framed()) return;
            ENTITY.SET_ENTITY_VISIBLE(_actor, false);
            Hidden = true;
        }

        public float? AnkleHeight() => FootHeight(_foot);
        public float? RightAnkleHeight() => FootHeight(_rightFoot);

        unsafe float? FootHeight(int bone)
        {
            if (!Active || bone < 0 || !Peds.Exists(_actor)) return null;
            var ankle = ENTITY.GET_WORLD_POSITION_OF_ENTITY_BONE(_actor, bone);
            float ground = 0;
            return MISC.GET_GROUND_Z_FOR_3D_COORD(ankle.X, ankle.Y, ankle.Z + .5f, &ground, false) ? ankle.Z - ground : (float?)null;
        }

        public void Hold(int ped, int host, int scene, byte seat, int guests, long now, List<Vector3> spots, Mud3WagonClearance rig)
        {
            if (_scene != scene || _actor != ped)
            {
                // A camera/scene replacement may keep the same stand-in. Never re-enable
                // collisions briefly while switching scenes or moving to a new mark.
                _anchored = false;
                Anchor = null;
                _firstVisible = null;
                _nextTry = 0;
                _actor = ped;
                _scene = scene;
                _foot = ENTITY.GET_ENTITY_BONE_INDEX_BY_NAME(ped, "SKEL_L_Foot");
                _rightFoot = ENTITY.GET_ENTITY_BONE_INDEX_BY_NAME(ped, "SKEL_R_Foot");
                Hidden = true;
                ENTITY.SET_ENTITY_VISIBLE(ped, false);
            }
            bool free = !PED.IS_PED_ON_MOUNT(ped) && !PED.IS_PED_IN_ANY_VEHICLE(ped, false) && !ENTITY.IS_ENTITY_ATTACHED(ped)
                && !ENTITY.IS_ENTITY_DEAD(ped) && !PED.IS_PED_RAGDOLL(ped);
            if (free && !_collisionOff && !ENTITY.GET_ENTITY_COLLISION_DISABLED(ped))
            {
                ENTITY.SET_ENTITY_COLLISION(ped, false, true);
                _collisionOff = true;
            }
            if (_anchored && !rig.Clear(Peds.Position(ped)))
            {
                // The real wagon/actors can move during a cut. Hide before relocating.
                ENTITY.SET_ENTITY_VISIBLE(ped, false);
                _anchored = false;
                Anchor = null;
            }
            if (!_anchored && free && _foot >= 0 && _rightFoot >= 0 && now >= _nextTry)
            {
                _nextTry = now + 750;
                var spot = LandingSpot.Near(Peds.Position(host), ENTITY.GET_ENTITY_HEADING(host), seat, ped,
                    point => AtEdge(point) && rig.Clear(point) && !spots.Exists(other => other.DistanceTo(point) < 1.2f),
                    wide: true, preferred: CutsceneEdge.Mud3Mark(guests));
                if (spot.HasValue && (_froze || !ENTITY._IS_ENTITY_FROZEN(ped)))
                {
                    TASK.CLEAR_PED_TASKS_IMMEDIATELY(ped, false, true);
                    TASK.TASK_STAND_STILL(ped, -1);
                    var origin = Peds.Position(ped);
                    var left = ENTITY.GET_WORLD_POSITION_OF_ENTITY_BONE(ped, _foot);
                    var right = ENTITY.GET_WORLD_POSITION_OF_ENTITY_BONE(ped, _rightFoot);
                    float lift = origin.Z - (left.Z + right.Z) * .5f + .09f;
                    if (Math.Abs(lift) < 1.5f)
                    {
                        var at = spot.Value;
                        ENTITY.SET_ENTITY_COORDS_NO_OFFSET(ped, new Vector3(at.X, at.Y, at.Z + lift), false, false, false);
                        ENTITY.FREEZE_ENTITY_POSITION(ped, true);
                        _froze = _anchored = true;
                        _footing.Reset(now);
                        Anchor = at;
                        spots.Add(at);
                    }
                }
            }
            if (free && !ENTITY._IS_ENTITY_FROZEN(ped))
            {
                ENTITY.FREEZE_ENTITY_POSITION(ped, true);
                _froze = true;
            }
            bool show = false;
            if (_anchored && free)
            {
                var root = Peds.Position(ped);
                if (_footing.Read(now, AnkleHeight() ?? float.NaN, RightAnkleHeight() ?? float.NaN, out float dz, visible: !Hidden))
                {
                    show = (!_firstVisible.HasValue || root.DistanceTo(_firstVisible.Value) <= .12f) && Framed();
                    if (show && !_firstVisible.HasValue) _firstVisible = root;
                }
                else if (dz != 0)
                {
                    var next = new Vector3(root.X, root.Y, root.Z + dz);
                    if ((!_firstVisible.HasValue || next.DistanceTo(_firstVisible.Value) <= .12f) && rig.Clear(next))
                    {
                        ENTITY.SET_ENTITY_VISIBLE(ped, false);
                        ENTITY.SET_ENTITY_COORDS_NO_OFFSET(ped, next, false, false, false);
                    }
                }
            }
            Hidden = !show;
            if (show && ENTITY.GET_ENTITY_ALPHA(ped) != 255) ENTITY.RESET_ENTITY_ALPHA(ped);
            if (ENTITY.IS_ENTITY_VISIBLE(ped) != show) ENTITY.SET_ENTITY_VISIBLE(ped, show);
        }

        public bool Release(bool inCast, Mud3WagonClearance rig, byte seat, long now)
        {
            if (Active && Peds.Exists(_actor))
            {
                var here = Peds.Position(_actor);
                if (_collisionOff)
                {
                    if (now < _retryRelease) return false;
                    _retryRelease = now + 300;
                    var clear = rig.ReleaseSpace(_actor, here);
                    if (!clear(here))
                    {
                        if (_froze && inCast) { ENTITY.FREEZE_ENTITY_POSITION(_actor, false); _froze = false; }
                        if (inCast) return false;
                        var safe = rig.SafePosition(here, seat, _actor, clear);
                        if (!safe.HasValue) return false;
                        ENTITY.SET_ENTITY_COORDS(_actor, safe.Value, false, false, false, false);
                        if (!clear(Peds.Position(_actor))) return false;
                    }
                }
                if (_froze) ENTITY.FREEZE_ENTITY_POSITION(_actor, false);
                if (_collisionOff) ENTITY.SET_ENTITY_COLLISION(_actor, true, true);
                if (!inCast) ENTITY.RESET_ENTITY_ALPHA(_actor);
                ENTITY.SET_ENTITY_VISIBLE(_actor, true);
                if (_anchored && !inCast) TASK.CLEAR_PED_TASKS(_actor, false, false);
            }
            _actor = _scene = 0;
            _anchored = _froze = _collisionOff = Hidden = false;
            Anchor = null;
            _firstVisible = null;
            _nextTry = 0;
            _retryRelease = 0;
            return true;
        }

        long _retryRelease;
    }
}
