using System;
using UnityEngine;

namespace BendyVR.VR
{
    /// <summary>
    /// A brief warm light at the muzzle on every shot, so firing lights up the room around you for an instant. One
    /// light, kept for the whole game, with no shadows, on for a few hundredths of a second.
    /// </summary>
    internal static class VRGunFlash
    {
        private const float FlashSeconds = 0.05f;
        private const float RangeMetres = 2.5f;

        private static Light _light;
        private static float _until, _start;

        public static void Flash()
        {
            try
            {
                var gun = GameManager.Instance?.Player?.WeaponGameObject;
                var g = gun != null ? gun.GetComponent<GunWeapon>() : null;
                if (g == null || !VRGuns.Muzzle(g, out var at, out var dir)) return;
                Ensure();
                if (_light == null) return;
                _light.transform.position = at + dir * (0.05f * VRRig.WorldScale);
                _light.range = RangeMetres * VRRig.WorldScale;
                _light.intensity = UnityEngine.Random.Range(2.2f, 3f);
                _light.enabled = true;
                _start = Time.unscaledTime;
                _until = _start + FlashSeconds;
            }
            catch { /* no light this time */ }
        }

        /// <summary>A flash just out of a barrel's end.</summary>
        public static void FlashAtPoint(Vector3 at, Vector3 dir)
        {
            try
            {
                Ensure();
                if (_light == null) return;
                _light.transform.position = at + dir * (0.05f * VRRig.WorldScale);
                _light.range = RangeMetres * VRRig.WorldScale;
                _light.intensity = UnityEngine.Random.Range(1.6f, 2.2f);
                _light.enabled = true;
                _start = Time.unscaledTime;
                _until = _start + FlashSeconds;
            }
            catch { /* no light this time */ }
        }

        public static void Update()
        {
            if (_light == null || !_light.enabled) return;
            float now = Time.unscaledTime;
            if (now >= _until) { _light.enabled = false; return; }
            float t = (now - _start) / FlashSeconds;
            _light.intensity *= 1f - t * 0.5f; // fades as it goes
        }

        private static void Ensure()
        {
            if (_light != null) return;
            var go = new GameObject("BendyVR_MuzzleFlash");
            UnityEngine.Object.DontDestroyOnLoad(go);
            _light = go.AddComponent<Light>();
            _light.type = LightType.Point;
            _light.color = new Color(1f, 0.78f, 0.45f);
            _light.shadows = LightShadows.None;
            _light.renderMode = LightRenderMode.ForcePixel;
            _light.enabled = false;
        }
    }
}
