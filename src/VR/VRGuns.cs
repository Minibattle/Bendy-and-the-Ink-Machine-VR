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

        /// <summary>
        /// The tommy gun does its damage with its bullet particles: what a bullet touches is hit, if that very object
        /// can be hit. Enemies' invisible stand-in bodies (VREnemyBodies, there so thrown things bump into them) sit
        /// in front of the enemy and took every bullet, doing nothing. The tommy gun's bullets pass through them.
        /// </summary>
        public static unsafe void PassStandIns(GunWeapon gun)
        {
            try
            {
                if (gun == null || !gun.name.Contains("TommyGun") || !Ready()) return;
                int bit = 1 << VREnemyBodies.BodyLayer;
                foreach (var ps in ((Component)gun).GetComponentsInChildren<ParticleSystem>(true))
                {
                    IntPtr self = ps.Pointer; // the module is a struct holding just its particle system
                    int m = 0;
                    _getMask((IntPtr)(&self), (IntPtr)(&m));
                    if ((m & bit) == 0) continue;
                    m &= ~bit;
                    _setMask((IntPtr)(&self), (IntPtr)(&m));
                }
            }
            catch (Exception e) { ModLog.Warning($"[VR] Tommy gun bullets: {e.Message}"); }
        }

        // This game's build strips the collision module's layer property, so the engine calls are made directly.
        private delegate void MaskDelegate(IntPtr module, IntPtr mask);
        [return: System.Runtime.InteropServices.MarshalAs(System.Runtime.InteropServices.UnmanagedType.U1)]
        private delegate bool EnabledDelegate(IntPtr module);
        private static MaskDelegate _getMask, _setMask;
        private static EnabledDelegate _enabled;
        private static bool _resolved;

        private static bool Ready()
        {
            if (!_resolved)
            {
                _resolved = true;
                try
                {
                    _getMask = Il2CppInterop.Runtime.IL2CPP.ResolveICall<MaskDelegate>("UnityEngine.ParticleSystem/CollisionModule::get_collidesWith_Injected");
                    _setMask = Il2CppInterop.Runtime.IL2CPP.ResolveICall<MaskDelegate>("UnityEngine.ParticleSystem/CollisionModule::set_collidesWith_Injected");
                    _enabled = Il2CppInterop.Runtime.IL2CPP.ResolveICall<EnabledDelegate>("UnityEngine.ParticleSystem/CollisionModule::get_enabled_Injected");
                }
                catch (Exception e) { ModLog.Warning($"[VR] Tommy gun bullets: {e.Message}"); }
            }
            return _getMask != null && _setMask != null;
        }

        /// <summary>For tests: the layers the gun's bullet particles collide with.</summary>
        internal static unsafe string DebugBullets(GunWeapon gun)
        {
            var sb = new System.Text.StringBuilder();
            try
            {
                if (!Ready()) return "engine calls not found";
                foreach (var ps in ((Component)gun).GetComponentsInChildren<ParticleSystem>(true))
                {
                    IntPtr self = ps.Pointer;
                    int m = 0;
                    _getMask((IntPtr)(&self), (IntPtr)(&m));
                    bool on = _enabled != null && _enabled((IntPtr)(&self));
                    sb.Append($"{ps.name}: collision {(on ? "on" : "off")} mask {m:X8} layer 6 {((m & (1 << VREnemyBodies.BodyLayer)) != 0 ? "hit" : "passed")}; ");
                }
            }
            catch (Exception e) { sb.Append(e.Message); }
            return sb.ToString();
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
