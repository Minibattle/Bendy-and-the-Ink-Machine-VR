using System;
using System.Collections.Generic;
using UnityEngine;

namespace BendyVR.VR
{
    /// <summary>
    /// Lights' shadows and ambient smoke, both drawn once per eye in a headset. Measured in chapter 4's carousel room
    /// (Bertrum) at Medium: its 33 shadow-casting lights cost about 2 ms of CPU and 1.8 ms of GPU time a frame, and the
    /// room's smoke clouds about 1.6 ms of GPU time. With "VR Optimizations" On, while you are in that room (anywhere at
    /// all on "Extra Optimized"):
    /// <list type="bullet">
    /// <item>only the few shadow-casting lights nearest your head keep their shadows (looked at again twice a second as
    /// you move, so those around you stay right);</item>
    /// <item>the levels' ambient smoke makes half as many puffs;</item>
    /// <item>bloom is done once, not twice: the game blooms the picture on its main camera and then again on its second
    /// (colour) camera, which takes in everything the first drew. The main camera's bloom is left out (measured in the
    /// Bertrum fight: about 0.8 ms of GPU time for both eyes).</item>
    /// </list>
    /// Turning it off puts every light and smoke cloud back as the game had it.
    /// </summary>
    internal static class VRSceneOptimizations
    {
        private const int ShadowLights = 4;
        private const float CheckSeconds = 0.5f;
        private const float SmokeShare = 0.5f;

        private static readonly Dictionary<IntPtr, (Light light, LightShadows shadows)> Shadowed = new Dictionary<IntPtr, (Light, LightShadows)>();
        private static readonly Dictionary<IntPtr, (ParticleSystem ps, int max)> Smoke = new Dictionary<IntPtr, (ParticleSystem, int)>();
        private static float _nextCheck, _nextScan;
        private static bool _on;

        private static Bounds? _room;
        private static bool _roomLooked;

        public static void OnSceneLoaded() { _nextScan = 0f; _nextCheck = 0f; _room = null; _roomLooked = false; }

        /// <summary>Whether the head is inside the carousel room: the box its section's own walls and floors make.</summary>
        internal static bool InCarouselRoom()
        {
            var head = VRRig.Head;
            if (head == null) return false;
            if (!_roomLooked || (_room == null && Time.unscaledTime >= _nextRoomLook))
            {
                _roomLooked = true;
                _nextRoomLook = Time.unscaledTime + 5f;
                _room = RoomBounds();
            }
            return _room != null && _room.Value.Contains(head.position);
        }

        private static float _nextRoomLook;

        /// <summary>
        /// The arena: everything belonging to Bertrum's controller (the carousel and the props around it), a few metres
        /// wider. The room's whole section also takes in the corridors leading to it.
        /// </summary>
        private static Bounds? RoomBounds()
        {
            var boss = UnityEngine.Object.FindObjectOfType<CH4BertrumController>();
            if (boss == null) return null;
            Bounds? b = null;
            foreach (var r in ((Component)boss).GetComponentsInChildren<Renderer>(true))
            {
                if (r == null || !r.gameObject.activeInHierarchy || r.bounds.size.sqrMagnitude < 1e-6f) continue; // switched-off parts have no place
                if (r is ParticleSystemRenderer) continue;
                if (b == null) b = r.bounds; else { var x = b.Value; x.Encapsulate(r.bounds); b = x; }
            }
            if (b != null) { var x = b.Value; x.Expand(new Vector3(8f, 6f, 8f)); b = x; ModLog.Msg($"[VR] Carousel room found: {x.center} size {x.size}."); }
            return b;
        }

        public static void Update()
        {
            if (Time.unscaledTime < _nextCheck) return;
            _nextCheck = Time.unscaledTime + CheckSeconds;
            try
            {
                int level = VRConfig.OptimizationLevel;
                bool want = level == 2 || (level == 1 && InCarouselRoom());
                if (!want) { if (_on) Restore(); return; }
                _on = true;
                if (Time.unscaledTime >= _nextScan) { _nextScan = Time.unscaledTime + 3f; Scan(); }
                LimitShadows();
                SingleBloom();
            }
            catch (Exception e) { ModLog.Warning($"[VR] Scene optimizations: {e.Message}"); }
        }

        /// <summary>Lights that cast shadows and smoke clouds now in the level, remembered as the game set them.</summary>
        private static void Scan()
        {
            foreach (var l in UnityEngine.Object.FindObjectsOfType<Light>())
            {
                if (l == null || Shadowed.ContainsKey(l.Pointer)) continue;
                if (l.shadows == LightShadows.None || l.type == LightType.Directional) continue;
                Shadowed[l.Pointer] = (l, l.shadows);
            }
            foreach (var ps in UnityEngine.Object.FindObjectsOfType<ParticleSystem>())
            {
                if (ps == null || Smoke.ContainsKey(ps.Pointer) || !ps.name.StartsWith("SmokeParticles")) continue;
                var main = ps.main;
                Smoke[ps.Pointer] = (ps, main.maxParticles);
                main.maxParticles = Mathf.Max(1, Mathf.RoundToInt(main.maxParticles * SmokeShare)); // at most half as many puffs at once
            }
        }

        private static readonly List<(float d, Light l, LightShadows s)> Near = new List<(float, Light, LightShadows)>();

        /// <summary>The nearest few keep their own shadows; the rest none.</summary>
        private static void LimitShadows()
        {
            var head = VRRig.Head;
            if (head == null) return;
            var at = head.position;
            Near.Clear();
            var gone = new List<IntPtr>();
            foreach (var kv in Shadowed)
            {
                var (l, s) = kv.Value;
                if (l == null) { gone.Add(kv.Key); continue; }
                if (!l.enabled || !l.gameObject.activeInHierarchy) { if (l.shadows != LightShadows.None) l.shadows = LightShadows.None; continue; }
                // Distance to the edge of its reach: a big light just behind you still lights what you see.
                float d = Mathf.Max(0f, (l.transform.position - at).magnitude - l.range * 0.5f);
                Near.Add((d, l, s));
            }
            foreach (var p in gone) Shadowed.Remove(p);
            Near.Sort((a, b) => a.d.CompareTo(b.d));
            for (int i = 0; i < Near.Count; i++)
            {
                var want = i < ShadowLights ? Near[i].s : LightShadows.None;
                if (Near[i].l.shadows != want) Near[i].l.shadows = want;
            }
        }

        private static readonly Dictionary<IntPtr, UnityEngine.PostProcessing.PostProcessingProfile> BloomOff = new Dictionary<IntPtr, UnityEngine.PostProcessing.PostProcessingProfile>();

        /// <summary>The main camera's profile (the game swaps it at times) without its bloom; the colour camera keeps its own.</summary>
        private static void SingleBloom()
        {
            var gc = GameManager.Instance?.GameCamera;
            if (gc == null || gc.Camera == null || gc.WeaponCamera == null) return;
            var colour = gc.WeaponCamera.GetComponent<UnityEngine.PostProcessing.PostProcessingBehaviour>();
            var colourProfile = colour != null ? colour.profile : null;
            if (colourProfile == null || !colourProfile.bloom.enabled) return; // no second bloom: the main one stays
            var main = gc.Camera.GetComponent<UnityEngine.PostProcessing.PostProcessingBehaviour>();
            var profile = main != null ? main.profile : null;
            if (profile == null || profile.Pointer == colourProfile.Pointer || !profile.bloom.enabled) return;
            profile.bloom.enabled = false;
            BloomOff[profile.Pointer] = profile;
        }

        private static void Restore()
        {
            _on = false;
            foreach (var kv in BloomOff) { try { if (kv.Value != null) kv.Value.bloom.enabled = true; } catch { } }
            BloomOff.Clear();
            foreach (var kv in Shadowed) { try { if (kv.Value.light != null) kv.Value.light.shadows = kv.Value.shadows; } catch { } }
            foreach (var kv in Smoke)
            {
                try
                {
                    var (ps, max) = kv.Value;
                    if (ps == null) continue;
                    var main = ps.main; main.maxParticles = max;
                }
                catch { }
            }
            Shadowed.Clear();
            Smoke.Clear();
        }

        internal static string DebugState()
        {
            int casting = 0; foreach (var kv in Shadowed) if (kv.Value.light != null && kv.Value.light.shadows != LightShadows.None) casting++;
            return $"bloom left out on {BloomOff.Count} profile(s); level={VRConfig.OptimizationLevel} in room={InCarouselRoom()} room={_room?.center}/{_room?.size} on={_on} shadow lights known {Shadowed.Count}, casting {casting}; smoke clouds lighter {Smoke.Count}";
        }
    }
}
