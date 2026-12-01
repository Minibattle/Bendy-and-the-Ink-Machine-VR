using UnityEngine;

namespace BendyVR.VR
{
    /// <summary>
    /// The back holster: where reaching with a hand and gripping draws what you carry (the weapon, the flashlight, or a
    /// magazine for the gun in your other hand). It covers both shoulders and the whole head, face included, so a reach
    /// anywhere up there finds it.
    /// </summary>
    internal static class VRHolster
    {
        private const float ShoulderRadiusMetres = 0.24f;
        private const float HeadRadiusMetres = 0.26f;    // from just behind the centre of the head: reaches past the face
        private const float ShoulderOutMetres = 0.18f;
        private const float ShoulderDownMetres = 0.08f;

        public static bool Contains(Vector3 point)
        {
            var head = VRRig.Head;
            if (head == null) return false;
            float ws = VRRig.WorldScale;
            FlatFacing(head, out var forward, out var right);

            float r = HeadRadiusMetres * ws;
            var middle = head.position - forward * (0.03f * ws);
            if ((point - middle).sqrMagnitude <= r * r) return true;

            r = ShoulderRadiusMetres * ws;
            var below = Vector3.up * (ShoulderDownMetres * ws) + forward * (0.05f * ws);
            var left = head.position - right * (ShoulderOutMetres * ws) - below;
            var rightZone = head.position + right * (ShoulderOutMetres * ws) - below;
            return (point - left).sqrMagnitude <= r * r || (point - rightZone).sqrMagnitude <= r * r;
        }

        /// <summary>
        /// The palm is at the holster (and not at the seeing tool's pocket, which takes that reach first). A light buzz
        /// as the hand arrives; wasIn remembers each hand between frames.
        /// </summary>
        public static bool Reached(Hand hand, Vector3 palm, bool[] wasIn)
        {
            int h = (int)hand;
            bool inZone = Contains(palm) && !VRSeeingTool.NearPocket(palm);
            if (inZone && !wasIn[h]) VRInput.Haptic(hand, 0.03f, 0.4f);
            wasIn[h] = inZone;
            return inZone;
        }

        /// <summary>The way the head faces, flat, and its right side.</summary>
        public static void FlatFacing(Transform head, out Vector3 forward, out Vector3 right)
        {
            forward = head.forward; forward.y = 0f;
            forward = forward.sqrMagnitude > 1e-4f ? forward.normalized : Vector3.forward;
            right = new Vector3(forward.z, 0f, -forward.x);
        }
    }
}
