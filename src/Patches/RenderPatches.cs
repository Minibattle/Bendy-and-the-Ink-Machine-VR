using HarmonyLib;
using UnityEngine;

namespace BendyVR.Patches
{
    /// <summary>The Chapter 1 chase begins once the ink machine is on screen while the player stands at the boards.</summary>
    [HarmonyPatch(typeof(CH1BendyFinaleController), nameof(CH1BendyFinaleController.Update))]
    internal static class ChaseLookPatch
    {
        private static void Prefix(CH1BendyFinaleController __instance)
        {
            if (__instance.m_CanScare) BendyVR.VR.VRMainCamera.MakeVisibleIfFaced(__instance.m_InkMachineMeshRenderer);
        }
    }

    /// <summary>
    /// The game switches off lights behind the camera to save time. That suits a monitor, but with a headset's wide
    /// view and free head movement the rooms' lights kept popping on and off as you looked around. Unity already skips
    /// any light outside the view, so these stay on unless they are too far away to light anything you can see.
    /// </summary>
    [HarmonyPatch(typeof(SimpleCull), nameof(SimpleCull.CullLights))]
    internal static class KeepLightsOnPatch
    {
        private const float RecheckSeconds = 1f;
        private const float BeyondRange = 60f;      // game units past the edge of a light's reach
        private static float _nextCheck;

        private static bool Prefix(SimpleCull __instance)
        {
            if (Time.unscaledTime < _nextCheck) return false;
            _nextCheck = Time.unscaledTime + RecheckSeconds;
            var lights = __instance._lightSet;
            if (lights == null) return false;
            var head = BendyVR.VR.VRRig.Head;
            foreach (var light in lights)
            {
                if (light == null) continue;
                bool wanted = true;
                if (head != null)
                {
                    float reach = light.range + BeyondRange;
                    wanted = (light.transform.position - head.position).sqrMagnitude <= reach * reach;
                }
                if (light.enabled != wanted) light.enabled = wanted;
            }
            return false;
        }
    }

    /// <summary>
    /// The game's light shafts rebuild the camera projection from its field of view and aspect ratio. Headset lenses
    /// are off-centre and differ per eye, so the shafts landed in the wrong place. This hands them the real projection.
    /// </summary>
    [HarmonyPatch(typeof(VolumetricLight), nameof(VolumetricLight.VolumetricLightRenderer_PreRenderEvent))]
    internal static class VolumetricEyeProjectionPatch
    {
        private const float ShaftNear = 0.01f; // the effect's own near plane, which its cone maths depends on

        private static bool Prefix(VolumetricLight __instance, VolumetricLightRenderer renderer, ref Matrix4x4 viewProj)
        {
            // A light switched on this frame has not finished starting up when the eyes are drawn.
            if (__instance._light == null || __instance._material == null || __instance._commandBuffer == null) return false;

            var cam = renderer._camera;
            if (cam == null) return true;
            var p = cam.projectionMatrix;
            float far = cam.farClipPlane;
            p.m22 = -(far + ShaftNear) / (far - ShaftNear);
            p.m23 = -(2f * far * ShaftNear) / (far - ShaftNear);
            viewProj = GL.GetGPUProjectionMatrix(p, true) * cam.worldToCameraMatrix;
            return true;
        }
    }
}
