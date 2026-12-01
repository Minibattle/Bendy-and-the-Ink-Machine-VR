using UnityEngine;

namespace BendyVR.VR
{
    /// <summary>
    /// Stops the hands at solid world geometry. Two spheres (palm and fingertips) are swept from where the hand was
    /// to where the controller is; on contact the hand slides along the surface. If your real hand gets far past a
    /// wall, the virtual one lets go and rejoins it rather than staying stuck.
    /// </summary>
    internal static class VRHandPhysics
    {
        // Default, BreakablePlank, StaticPlank, SelfDefault, Locked: the layers walls and props are built from.
        public const int WorldMask = (1 << 0) | (1 << 11) | (1 << 12) | (1 << 24) | (1 << 31);

        private const float PalmOffset = 0.09f, PalmRadius = 0.045f;
        private const float TipOffset = 0.17f, TipRadius = 0.018f;
        private const float Skin = 0.004f;
        private const float MaxLag = 0.35f;

        private sealed class State
        {
            public bool Valid;
            public Vector3 LocalPos;      // origin space, so walking does not count as hand movement
            public Quaternion LocalRot = Quaternion.identity;
        }

        private static readonly State[] States = { new State(), new State() };

        /// <summary>Unit vector along the hand in wrist space.</summary>
        private static Vector3 HandForward(Hand hand)
        {
            bool left = hand == Hand.Left;
            if (left ? VRInput.RefValidL : VRInput.RefValidR)
            {
                var v = (left ? VRInput.RefBonePosL : VRInput.RefBonePosR)[12];
                if (v.sqrMagnitude > 1e-6f) return v.normalized;
            }
            return new Vector3(0, -0.35f, 1f).normalized;
        }

        /// <summary>World position of the centre of the palm.</summary>
        public static Vector3 Palm(Hand hand)
        {
            var t = VRHands.GetHandTransform(hand);
            return t.position + t.rotation * (HandForward(hand) * (PalmOffset * VRRig.WorldScale));
        }

        public static void Apply(Hand hand, Transform t)
        {
            var s = States[(int)hand];
            var origin = VRRig.Origin;
            if (VRRig.Mode != RigMode.Game || VRUI.LaserActive || VRTied.Active || VRValves.IsHolding(hand)
                || VRRegularInteractables.IsHolding(hand) || VRHingedLids.IsHolding(hand) || VRItemDock.IsHolding(hand) || VRLevers.IsHolding(hand) || VRDoors.IsHolding(hand) || VRDarts.IsHolding(hand) || VRWeapon.BlocksHand(hand)
                || VRDoors.NearPushableDoor(t.position) || VRHingedLids.NearPushableDoor(t.position)
                || VRPhysicalButtons.IsNearButton(t.position)
                || VRRegularInteractables.IsNearPickup(t.position))
            {
                s.Valid = false;
                return;
            }

            Vector3 target = t.position;
            Quaternion rot = t.rotation;
            if (!s.Valid)
            {
                s.Valid = true;
                s.LocalPos = origin.InverseTransformPoint(target);
                s.LocalRot = Quaternion.Inverse(origin.rotation) * rot;
                return;
            }

            float ws = VRRig.WorldScale;
            var forward = HandForward(hand);
            Vector3 fromWrist = origin.TransformPoint(s.LocalPos);
            Quaternion fromRot = origin.rotation * s.LocalRot;
            Vector3 pos = target;

            // Two passes let the hand slide into a corner.
            for (int pass = 0; pass < 2; pass++)
            {
                pos = Sweep(fromWrist, fromRot, pos, rot, forward * (PalmOffset * ws), PalmRadius * ws, ws);
                pos = Sweep(fromWrist, fromRot, pos, rot, forward * (TipOffset * ws), TipRadius * ws, ws);
            }

            if ((pos - target).sqrMagnitude > (MaxLag * ws) * (MaxLag * ws)) pos = target;

            t.position = pos;
            s.LocalPos = origin.InverseTransformPoint(pos);
            s.LocalRot = Quaternion.Inverse(origin.rotation) * rot;
        }

        /// <summary>Moves a sphere from one point toward another, stopping at and sliding along solid geometry.</summary>
        public static Vector3 SweepPoint(Vector3 from, Vector3 to, float radius)
        {
            float skin = Skin * VRRig.WorldScale;
            var pos = to;
            for (int pass = 0; pass < 2; pass++)
            {
                var delta = pos - from;
                float len = delta.magnitude;
                if (len < 1e-5f) return pos;
                var dir = delta / len;
                RaycastHit hit;
                // The boat's console never stops the head: you lean right over it to reach its controls.
                bool blocked = VRBoat.HasConsole
                    ? VRBoat.CastPastConsole(from, radius, dir, len + skin, WorldMask, out hit)
                    : Physics.SphereCast(from, radius, dir, out hit, len + skin, WorldMask, QueryTriggerInteraction.Ignore);
                if (!blocked) return pos;
                var contact = from + dir * Mathf.Max(0, hit.distance - skin);
                float push = Vector3.Dot(contact - pos, hit.normal);
                if (push > 0) pos += hit.normal * push;
            }
            return pos;
        }

        private static Vector3 Sweep(Vector3 fromWrist, Quaternion fromRot, Vector3 wrist, Quaternion rot, Vector3 offset, float radius, float ws)
        {
            var from = fromWrist + fromRot * offset;
            var to = wrist + rot * offset;
            var delta = to - from;
            float len = delta.magnitude;
            if (len < 1e-5f) return wrist;

            var dir = delta / len;
            float skin = Skin * ws;
            if (!Physics.SphereCast(from, radius, dir, out var hit, len + skin, WorldMask, QueryTriggerInteraction.Ignore))
                return wrist;

            var contact = from + dir * Mathf.Max(0, hit.distance - skin);
            float push = Vector3.Dot(contact - to, hit.normal);
            return push > 0 ? wrist + hit.normal * push : wrist;
        }
    }
}
