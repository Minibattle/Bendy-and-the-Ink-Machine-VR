using System;
using UnityEngine;

namespace BendyVR.VR
{
    /// <summary>
    /// Guns shoot where they point. The game casts every shot from the camera, which in VR is your head; here it comes
    /// out of the gun's muzzle (where its bullet effect starts) along the barrel, with the game's own width, range and
    /// layers. There is no laser sight: you aim down the gun.
    /// </summary>
    internal static class VRGuns
    {
        private const float ShotRadius = 0.7f;   // the game's own, in game units
        private const float ExtraRange = 1.5f;   // the game adds this to the weapon's range

        public static int ShotsFired { get; private set; }
        internal static bool Testing; // tests have no headset rig

        /// <summary>Where the gun's shots start and which way they go.</summary>
        public static bool Muzzle(GunWeapon gun, out Vector3 origin, out Vector3 direction)
        {
            origin = direction = Vector3.zero;
            try
            {
                var bullets = gun.m_Bullets;
                if (bullets == null) return false;
                var t = ((Component)bullets).transform;
                origin = t.position;
                direction = t.forward;
                return direction.sqrMagnitude > 0.5f;
            }
            catch { return false; }
        }

        private static float Range(GunWeapon gun)
        {
            try { return gun.m_WeaponRange + ExtraRange; } catch { return 60f; }
        }

        private static int Mask(GunWeapon gun)
        {
            try { return ~gun.m_IgnoreLayers.value; } catch { return ~0; }
        }

        /// <summary>One shot, from the gun. False when the game's own shot should go ahead instead.</summary>
        public static bool Fire(GunWeapon gun)
        {
            if ((VRRig.Root == null && !Testing) || !Muzzle(gun, out var origin, out var direction)) return false;
            ShotsFired++;
            try
            {
                if (Physics.SphereCast(origin, ShotRadius, direction, out var hit, Range(gun), Mask(gun)))
                    gun.OnRaycastHit(hit);
            }
            catch (Exception e) { ModLog.Warning($"[VR] Gun shot: {e.Message}"); }
            return true;
        }

        /// <summary>Per frame: nothing to draw any more (the laser sight was removed).</summary>
        public static void Update() => VRGunFlash.Update();

        /// <summary>For tests: the gun's muzzle, where its laser lands, and how its barrel lies against its model.</summary>
        public static string DebugAim(GunWeapon gun)
        {
            if (!Muzzle(gun, out var origin, out var direction)) return "no muzzle";
            string model = "-";
            try
            {
                var m = gun.m_WeaponModel != null ? gun.m_WeaponModel.transform : ((Component)gun).transform;
                var r = m.GetComponentInChildren<Renderer>();
                if (r != null)
                {
                    var b = r.bounds;
                    float along = Vector3.Dot(origin - b.center, direction);
                    model = $"muzzle {along:F2} ahead of the model's middle, model size {b.size:F2}";
                }
            }
            catch { /* best effort */ }
            return $"muzzle at {origin:F2} pointing {direction:F2}; {model}";
        }
    }
}
