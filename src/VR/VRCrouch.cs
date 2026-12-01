using UnityEngine;

namespace BendyVR.VR
{
    /// <summary>
    /// Right stick click. Standing, it crouches (and stands back up). With your head down near seated height it
    /// toggles seated mode instead, which lifts the view to your standing eye height. Seated mode is remembered.
    /// </summary>
    internal static class VRCrouch
    {
        private const float CrouchMetres = 0.6f;
        private const float SeatedBelowMetres = 1.25f; // a click with the head lower than this means you are sitting

        private static bool _crouched;

        /// <summary>How far the view is moved up (seated) or down (crouched), in game units.</summary>
        public static float Offset
        {
            get
            {
                float metres = (VRConfig.SeatedMode.Value ? VRConfig.SeatedLift.Value : 0f) - (_crouched ? CrouchMetres : 0f);
                return metres * VRRig.WorldScale;
            }
        }

        public static void Update()
        {
            if (!VRInput.CrouchDown || VRUI.LaserActive || VRRig.Confined) return; // a vent, a ride: the game sets the height
            float head = VRSystem.HeadPosition.y; // metres above the play-area floor
            if (VRConfig.SeatedMode.Value)
            {
                VRConfig.SeatedMode.Value = false;
                _crouched = false;
            }
            else if (head < SeatedBelowMetres)
            {
                VRConfig.SeatedLift.Value = Mathf.Max(0.2f, VRConfig.PlayerEyeHeight.Value - head);
                VRConfig.SeatedMode.Value = true;
                _crouched = false;
            }
            else
            {
                _crouched = !_crouched;
            }
            try { VRConfig.Save(); } catch { /* saved on exit anyway */ }
            VRInput.Haptic(VRRig.DominantHand == VRRig.LeftHand ? Hand.Left : Hand.Right, 0.04f, 0.5f);
        }
    }
}
