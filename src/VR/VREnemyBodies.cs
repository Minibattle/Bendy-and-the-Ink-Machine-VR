using System;
using System.Collections.Generic;
using UnityEngine;

namespace BendyVR.VR
{
    /// <summary>
    /// Things you pick up, throw or swing hit enemies, but an enemy is never stopped by them: its own body (the game's
    /// character controller) passes through them. Each enemy gets an invisible stand-in body, the same capsule as its
    /// own, on a layer that only those things collide with. It goes with the enemy, and is switched off while the enemy
    /// is dead or hidden.
    /// </summary>
    internal static class VREnemyBodies
    {
        public const int BodyLayer = 6;   // unnamed and unused by the game (looked for in chapters 3 and 4)

        private static readonly Dictionary<IntPtr, CapsuleCollider> Bodies = new Dictionary<IntPtr, CapsuleCollider>();
        private static bool _layerReady;

        /// <summary>The stand-in bodies' layer collides with the things you pick up and nothing else.</summary>
        public static void SetUpLayer(int props)
        {
            if (_layerReady) return;
            _layerReady = true;
            for (int l = 0; l < 32; l++) Physics.IgnoreLayerCollision(BodyLayer, l, l != props);
        }

        public static void Add(CharacterController cc)
        {
            try
            {
                if (cc == null || Bodies.ContainsKey(cc.Pointer)) return;
                VRRegularInteractables.EnsureLayerReady();
                var go = new GameObject("BendyVR_EnemyBody") { layer = BodyLayer };
                go.transform.SetParent(((Component)cc).transform, false);
                var capsule = go.AddComponent<CapsuleCollider>();
                capsule.direction = 1;
                Fit(capsule, cc);
                var body = go.AddComponent<Rigidbody>(); // moved with the enemy: thrown things bounce off it properly
                body.isKinematic = true;
                body.useGravity = false;
                Bodies[cc.Pointer] = capsule;
            }
            catch (Exception e) { ModLog.Warning($"[VR] Enemy body: {e.Message}"); }
        }

        private static void Fit(CapsuleCollider capsule, CharacterController cc)
        {
            // Only when it changed: a collider resized every frame rebuilds its shape every frame.
            var centre = cc.center; float radius = cc.radius, height = cc.height;
            if (capsule.center != centre) capsule.center = centre;
            if (!Mathf.Approximately(capsule.radius, radius)) capsule.radius = radius;
            if (!Mathf.Approximately(capsule.height, height)) capsule.height = height;
        }

        /// <summary>Per frame, from the enemy watch: on while the enemy is about, the same size as its own body.</summary>
        public static void Follow(CharacterController cc, bool alive)
        {
            if (cc == null || !Bodies.TryGetValue(cc.Pointer, out var capsule)) return;
            try
            {
                if (capsule == null) { Bodies.Remove(cc.Pointer); return; }
                if (capsule.enabled != alive) capsule.enabled = alive;
                if (alive) Fit(capsule, cc);
            }
            catch { Bodies.Remove(cc.Pointer); }
        }

        public static void OnSceneUnloaded()
        {
            var gone = new List<IntPtr>();
            foreach (var kv in Bodies) { try { if (kv.Value == null) gone.Add(kv.Key); } catch { gone.Add(kv.Key); } }
            foreach (var k in gone) Bodies.Remove(k);
        }

        internal static int Count => Bodies.Count;

        /// <summary>
        /// The trash cans keep their shape on the game's invisible-wall layer, which things you pick up pass through.
        /// They get a copy of it on the stand-in layer, so what you drop or throw hits them again (nothing else changes:
        /// the player still bumps into the original).
        /// </summary>
        public static int AddTrashCans(UnityEngine.SceneManagement.Scene scene)
        {
            if (!scene.IsValid()) return 0;
            int made = 0;
            try
            {
                VRRegularInteractables.EnsureLayerReady();
                foreach (var root in scene.GetRootGameObjects())
                    foreach (var c in root.GetComponentsInChildren<Collider>(true))
                    {
                        if (c == null || c.isTrigger || c.gameObject.layer != 18 || !c.name.StartsWith("TrashCan", StringComparison.OrdinalIgnoreCase)) continue;
                        if (c.transform.Find("BendyVR_PropSolid") != null) continue;
                        var go = new GameObject("BendyVR_PropSolid") { layer = BodyLayer };
                        go.transform.SetParent(c.transform, false);
                        var mesh = c.TryCast<MeshCollider>();
                        if (mesh != null)
                        {
                            var copy = go.AddComponent<MeshCollider>();
                            copy.sharedMesh = mesh.sharedMesh;
                            copy.convex = mesh.convex;
                        }
                        else
                        {
                            var box = go.AddComponent<BoxCollider>();
                            var b = c.bounds;
                            box.center = c.transform.InverseTransformPoint(b.center);
                            var s = c.transform.lossyScale;
                            box.size = new Vector3(b.size.x / Mathf.Max(1e-4f, Mathf.Abs(s.x)), b.size.y / Mathf.Max(1e-4f, Mathf.Abs(s.y)), b.size.z / Mathf.Max(1e-4f, Mathf.Abs(s.z)));
                        }
                        made++;
                    }
            }
            catch (Exception e) { ModLog.Warning($"[VR] Trash cans: {e.Message}"); }
            return made;
        }
    }
}
