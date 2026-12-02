using System;
using UnityEngine;
using UnityEngine.PostProcessing;

namespace BendyVR.VR
{
    /// <summary>
    /// The game's image effects, drawn twice in a headset (once per eye). Measured in chapter 3 on an RTX 3070, both
    /// eyes at full size took about 10 ms of GPU time; ambient occlusion was about 2.8 ms of that and the volumetric
    /// light about 1.5 to 2 ms.
    /// <list type="bullet">
    /// <item>Always: ambient occlusion on its fewest samples (it already works at half size, so it looks much the
    /// same), and the effects that are wrong in a headset kept off (depth of field, motion blur, colour fringes).</item>
    /// <item>With "VR Optimizations" on: ambient occlusion and the volumetric light are off.</item>
    /// </list>
    /// </summary>
    internal static class VRPostEffects
    {
        private const float CheckSeconds = 1f;

        private static float _nextCheck;
        private static bool _light;                 // the lighter effects are on
        private static bool _savedAo, _savedVolumetric;
        private static PostProcessingProfile _profile;
        private static VolumetricLightRenderer _volumetric;

        public static void Update()
        {
            if (Time.unscaledTime < _nextCheck) return;
            _nextCheck = Time.unscaledTime + CheckSeconds;
            Apply();
        }

        /// <summary>
        /// Puts the effects as the settings say, now (a scene's new camera, or the setting just changed). After the
        /// game's own graphics settings have just been applied, what they switched on is remembered as the player's
        /// choice (put back if VR Performance is turned off), then switched off again.
        /// </summary>
        public static void Apply(bool gameSettingsChanged = false)
        {
            try
            {
                if (!Find()) return;
                if (gameSettingsChanged && _light)
                {
                    _savedAo = _profile.ambientOcclusion.enabled;
                    _savedVolumetric = _volumetric != null && _volumetric.enabled;
                }
                Always();
                if (VRConfig.VRPerformance.Value) Lighten();
                else if (_light) Restore();
                FogClip(VRConfig.VRPerformance.Value);
            }
            catch (Exception e) { ModLog.Warning($"[VR] Image effects: {e.Message}"); _profile = null; _volumetric = null; }
        }

        public static void OnSceneLoaded() => _nextCheck = 0f;

        // ------------------------------------------------------------------ nothing drawn that the fog hides
        // The levels' fog is black and thick: in chapter 3's level 9 everything past about 175 units is at least 95%
        // fog (90% by about 150), yet the camera drew out to 215; with ten thousand things in a level that cost about 3 ms a frame in
        // the headset. With VR Optimizations on, the camera stops where the fog has hidden 90% of what is there.
        private const float FogHidden = 0.90f;
        private static Camera _clipCam;
        private static float _gameFar = -1f, _ourFar = -1f;

        private static void FogClip(bool on)
        {
            Camera cam = null;
            try { cam = GameManager.Instance?.GameCamera?.Camera; } catch { }
            if (cam == null) return;
            if (cam != _clipCam) { _clipCam = cam; _gameFar = cam.farClipPlane; _ourFar = -1f; }
            else if (_ourFar < 0f || !Mathf.Approximately(cam.farClipPlane, _ourFar)) _gameFar = cam.farClipPlane; // the game set it
            float want = _gameFar;
            if (on && !VREnding.Portal && RenderSettings.fog)
            {
                var c = RenderSettings.fogColor;
                float hidden = FogHiddenAt(FogHidden);
                // Only a dark fog: beyond the cut the background shows, which must look the same as the fog.
                if (c.r * 0.3f + c.g * 0.59f + c.b * 0.11f < 0.08f && hidden > 20f) want = Mathf.Min(_gameFar, hidden);
            }
            if (!Mathf.Approximately(cam.farClipPlane, want)) cam.farClipPlane = want;
            _ourFar = want;
        }

        /// <summary>The distance at which the fog has covered this share of what is behind it.</summary>
        private static float FogHiddenAt(float share)
        {
            float k = -Mathf.Log(1f - share);
            switch (RenderSettings.fogMode)
            {
                case FogMode.Linear: return RenderSettings.fogStartDistance + (RenderSettings.fogEndDistance - RenderSettings.fogStartDistance) * share;
                case FogMode.Exponential: return RenderSettings.fogDensity > 1e-5f ? k / RenderSettings.fogDensity : -1f;
                default: return RenderSettings.fogDensity > 1e-5f ? Mathf.Sqrt(k) / RenderSettings.fogDensity : -1f;
            }
        }

        internal static string DebugFogClip => $"game far clip {_gameFar:F0}, used {_ourFar:F0}";

        private static bool Find()
        {
            Camera cam = null;
            try { cam = GameManager.Instance?.GameCamera?.Camera; } catch { }
            if (cam == null) return false;
            var pp = cam.GetComponent<PostProcessingBehaviour>();
            var profile = pp != null ? pp.profile : null;
            var volumetric = cam.GetComponent<VolumetricLightRenderer>();
            bool changed = (_profile == null) != (profile == null) || (_profile != null && profile != null && _profile.Pointer != profile.Pointer)
                           || (_volumetric == null) != (volumetric == null) || (_volumetric != null && volumetric != null && _volumetric.Pointer != volumetric.Pointer);
            if (changed && _light) { Restore(); } // the old camera's own, put back before taking on the new one
            _profile = profile;
            _volumetric = volumetric;
            return _profile != null;
        }

        private static void Always()
        {
            var ao = _profile.ambientOcclusion.settings;
            if (ao.sampleCount != AmbientOcclusionModel.SampleCount.Lowest)
            {
                ao.sampleCount = AmbientOcclusionModel.SampleCount.Lowest;
                _profile.ambientOcclusion.settings = ao;
            }
            if (_profile.depthOfField.enabled) _profile.depthOfField.enabled = false;
            if (_profile.motionBlur.enabled) _profile.motionBlur.enabled = false;
            if (_profile.chromaticAberration.enabled) _profile.chromaticAberration.enabled = false;
        }

        private static void Lighten()
        {
            if (!_light)
            {
                _savedAo = _profile.ambientOcclusion.enabled;
                _savedVolumetric = _volumetric != null && _volumetric.enabled;
                _light = true;
                ModLog.Msg("[VR] VR Optimizations: ambient occlusion and volumetric light off.");
            }
            // Kept off, even if the game's own settings switch them on again.
            if (_profile.ambientOcclusion.enabled) _profile.ambientOcclusion.enabled = false;
            if (_volumetric != null && _volumetric.enabled) _volumetric.enabled = false;
        }

        private static void Restore()
        {
            _light = false;
            try
            {
                if (_profile != null) _profile.ambientOcclusion.enabled = _savedAo;
                if (_volumetric != null) _volumetric.enabled = _savedVolumetric;
            }
            catch { /* gone with its scene */ }
        }

        public static string DebugState
        {
            get
            {
                try
                {
                    var ao = _profile.ambientOcclusion;
                    return $"light={_light} ao={ao.enabled} samples {ao.settings.sampleCount} dof={_profile.depthOfField.enabled} motion blur={_profile.motionBlur.enabled} volumetric={(_volumetric != null ? _volumetric.enabled.ToString() : "-")}";
                }
                catch { return "-"; }
            }
        }
    }
}
