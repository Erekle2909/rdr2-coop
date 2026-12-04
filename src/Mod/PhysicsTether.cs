using System;
using System.Collections.Generic;
using RDR2.Math;
using RDR2.Native;
using RDR2Coop.Net;

namespace RDR2Coop.Mod
{
    // One locally owned engine rope per target. All calls, including diagnostics, run on the game tick.
    sealed class PhysicsTether
    {
        static readonly Dictionary<int, PhysicsTether> ByTarget = new Dictionary<int, PhysicsTether>();
        readonly int _holder, _target;
        int _handle;
        PhysicsTether(int holder, int target, int handle) { _holder = holder; _target = target; _handle = handle; }

        public static int HolderOf(int target) => ByTarget.TryGetValue(target, out var rope) && rope.Attached ? rope._holder : 0;
        public bool Attached => Exists && Peds.Exists(_holder) && Peds.Exists(_target)
            && PHYSICS._IS_ROPE_ATTACHED_TO_ENTITY(_handle, _holder) && PHYSICS._IS_ROPE_ATTACHED_TO_ENTITY(_handle, _target);
        bool Exists => _handle != 0 && PHYSICS.DOES_ROPE_EXIST(_handle) && !PHYSICS._IS_ROPE_BROKEN(_handle);

        public static bool Eligible(int holder, int target)
        {
            return Peds.Exists(holder) && Peds.Exists(target) && !ENTITY.IS_ENTITY_DEAD(holder) && !ENTITY.IS_ENTITY_DEAD(target)
                && holder != target && !PED.IS_PED_A_PLAYER(target) && !PED.IS_PED_HOGTIED(target) && !PED.IS_PED_LASSOED(target)
                && !Cutscenes.Playing && !MissionProbe.InMissionScene && !Cutscenes.IsSceneEntity(target) && !Cutscenes.HostParts.Contains(target)
                && !OwnedWorld.CompanionSkip.Contains(target) && MissionRoles.Side(target) != MissionRole.Ally
                && PED._GET_PED_LASSO_HOGTIE_FLAG(target, 0);
        }

        public static PhysicsTether Create(int holder, int target)
        {
            if (ByTarget.ContainsKey(target) || !Eligible(holder, target)) return null;
            var pos = Peds.Position(holder);
            float gap = pos.DistanceTo(Peds.Position(target));
            if (!Restraints.WithinReach(ActionKind.Lasso, gap)) return null;
            // RDR2's two-entity rope takes local offsets for each end. Prefer the hand and torso where
            // available, falling back to that entity's own coordinate frame for other skeletons.
            string hand = ENTITY.GET_ENTITY_BONE_INDEX_BY_NAME(holder, "SKEL_R_Hand") >= 0 ? "SKEL_R_Hand" : null;
            string body = ENTITY.GET_ENTITY_BONE_INDEX_BY_NAME(target, "SKEL_Spine3") >= 0 ? "SKEL_Spine3" : null;
            int h = PHYSICS._ADD_ROPE_2(pos, Vector3.Zero, Math.Max(1.5f, gap + 0.25f), 4, false, -1, -1f);
            if (h == 0 || !PHYSICS.DOES_ROPE_EXIST(h)) return null;
            var rope = new PhysicsTether(holder, target, h);
            try
            {
                PHYSICS._ATTACH_ENTITIES_TO_ROPE_2(h, holder, target, 0f, 0f, 0f, 0f, 0f, 0f, hand, body);
                ByTarget.Add(target, rope);
                return rope;
            }
            catch { rope.Delete(); throw; }
        }

        public unsafe void Delete()
        {
            if (ByTarget.TryGetValue(_target, out var registered) && registered == this) ByTarget.Remove(_target);
            int h = _handle;
            _handle = 0;
            if (h == 0 || !PHYSICS.DOES_ROPE_EXIST(h)) return;
            try
            {
                if (Peds.Exists(_holder) && PHYSICS._IS_ROPE_ATTACHED_TO_ENTITY(h, _holder)) PHYSICS.DETACH_ROPE_FROM_ENTITY(h, _holder);
                if (Peds.Exists(_target) && PHYSICS._IS_ROPE_ATTACHED_TO_ENTITY(h, _target)) PHYSICS.DETACH_ROPE_FROM_ENTITY(h, _target);
            }
            finally { PHYSICS.DELETE_ROPE(&h); }
        }
    }
}
