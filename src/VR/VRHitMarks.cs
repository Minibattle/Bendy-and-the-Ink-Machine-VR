using System;
using System.Collections.Generic;
using UnityEngine;
using UnityEngine.Rendering;

namespace BendyVR.VR
{
    /// <summary>
    /// The cut an axe leaves in a wall. The game projects it with a decal system that would add a whole extra pass
    /// of the scene to every eye, so instead the same picture is laid on the wall as a small flat card. It belongs to
    /// the game's own mark, so it disappears when the game recycles that mark.
    /// </summary>
    internal static class VRHitMarks
    {
        private const string CardName = "BendyVR_HitMark";
        private const float LiftMetres = 0.002f; // just off the surface, so the wall never shows through
        private static readonly Dictionary<IntPtr, Material> Materials = new Dictionary<IntPtr, Material>();

        /// <summary>Gives every new mark on the struck object its card.</summary>
        public static void AddNew(RaycastHit hit)
        {
            if (hit.collider == null) return;
            try
            {
                foreach (var decal in hit.collider.transform.GetComponentsInChildren<Decal>(false))
                    if (decal.transform.Find(CardName) == null) AddCard(decal, hit.normal);
            }
            catch (Exception e) { ModLog.Warning($"[VR] Hit mark: {e.Message}"); }
        }

        internal static Transform AddCard(Decal decal, Vector3 normal)
        {
            var texture = decal.albedoTex != null ? decal.albedoTex : decal.shapeTex;
            if (texture == null) return null;

            var go = GameObject.CreatePrimitive(PrimitiveType.Quad);
            go.name = CardName;
            UnityEngine.Object.Destroy(go.GetComponent<Collider>());
            var t = go.transform;
            var d = decal.transform;
            // Lies flat on the surface, turned the way the game turned its mark, the size the game made it.
            float spin = d.localEulerAngles.z;
            t.SetPositionAndRotation(d.position + normal * (LiftMetres * VRRig.WorldScale),
                Quaternion.LookRotation(-normal) * Quaternion.Euler(0f, 0f, spin));
            var size = d.lossyScale;
            t.localScale = new Vector3(Mathf.Abs(size.x), Mathf.Abs(size.y), 1f);
            t.SetParent(d, true);

            var renderer = go.GetComponent<MeshRenderer>();
            renderer.sharedMaterial = MaterialFor(texture, decal.albedoColor);
            renderer.shadowCastingMode = ShadowCastingMode.Off;
            renderer.receiveShadows = false;
            return t;
        }

        private const string WritingName = "BendyVR_DecalCard";

        /// <summary>
        /// Writing and pictures the level projects onto its walls with the decal system ("THE DEMON / THE ANGEL" on
        /// the signpost, "DREAMS" on the wall) are switched off in the eyes with the rest of that system. Each one the
        /// game has no ready-made mesh for gets a flat card with the same picture, on the surface it projects onto.
        /// </summary>
        public static int AddDecalCards(UnityEngine.SceneManagement.Scene scene)
        {
            int added = 0;
            try
            {
                if (!scene.IsValid()) return 0;
                // The game's ready-made mesh copies of decals ("... REPLACEMENT"): those already show.
                var copies = new List<(Vector3 at, string name)>();
                foreach (var root in scene.GetRootGameObjects())
                    foreach (var r in root.GetComponentsInChildren<MeshRenderer>(true))
                        if (r.name.Contains("REPLACEMENT")) copies.Add((r.bounds.center, r.name));
                foreach (var root in scene.GetRootGameObjects())
                    foreach (var decal in root.GetComponentsInChildren<Decal>(true))
                    {
                        try
                        {
                            if (decal.albedoTex == null) continue;
                            var made = decal.transform.Find(WritingName);
                            if (made != null) { Replace(decal, made); continue; }
                            if (decal.GetComponent<MeshRenderer>() != null) continue; // the game's own mesh copy of a decal
                            bool copied = false;
                            var at = decal.transform.position;
                            float near = Mathf.Max(1f, decal.transform.lossyScale.magnitude * 0.5f);
                            foreach (var c in copies)
                                if ((c.at - at).sqrMagnitude < near * near && c.name.Contains(decal.albedoTex.name)) { copied = true; break; }
                            if (copied) continue;
                            var link = decal.GetComponent<OldDecalLinker>();
                            if (link != null && link.oldDecal != null) continue; // the game draws this one with a mesh
                            if (AddWriting(decal) != null) added++;
                        }
                        catch (Exception e) { ModLog.Warning($"[VR] Decal card: {e.Message}"); }
                    }
            }
            catch (Exception e) { ModLog.Warning($"[VR] Decal cards: {e.Message}"); }
            if (added > 0) ModLog.Msg($"[VR] {added} painted signs drawn as cards in {scene.name}.");
            return added;
        }

        // Surfaces a picture can lie on: everything but the game's invisible helpers (the AI's colliders, the ramps
        // laid over stairs), which a puddle used to land on and hang in the air.
        private const int SurfaceMask = Physics.DefaultRaycastLayers & ~((1 << 2) | (1 << 18) | (1 << 19));

        /// <summary>
        /// Where the decal's picture lands: along its projection, the first surface facing it, at several spots across
        /// its area. The middle answer is taken, so one stray thing in a corner of its box cannot lift it off the floor.
        /// </summary>
        private static bool SurfaceOf(Transform d, out Vector3 at) => SurfaceOf(d, out at, out _);

        private static bool SurfaceOf(Transform d, out Vector3 at, out Vector3 normal)
        {
            var fwd = d.forward; // projects along its forward axis
            var size = d.lossyScale;
            float depth = Mathf.Abs(size.z);
            var start = d.position - fwd * (depth * 0.5f + 0.01f);
            // Where the picture lands across its area; then the surface most of it lands on. A splash thrown into the
            // corner of a floor and a wall goes on the floor, where most of it is, lying flat, rather than one card
            // stood at the average of both.
            var hits = new List<KeyValuePair<Vector3, Vector3>>(25);
            for (int pass = 0; pass < 2 && hits.Count == 0; pass++)
            {
                float reach = pass == 0 ? depth + 0.02f : depth + 4f;
                for (int ix = -2; ix <= 2; ix++)
                    for (int iy = -2; iy <= 2; iy++)
                    {
                        var from = start + d.right * (size.x * 0.18f * ix) + d.up * (size.y * 0.18f * iy);
                        float best = float.MaxValue; RaycastHit first = default;
                        foreach (var hit in Physics.RaycastAll(from, fwd, reach, SurfaceMask, QueryTriggerInteraction.Ignore))
                            if (Vector3.Dot(hit.normal, fwd) <= -0.2f && hit.distance < best) { best = hit.distance; first = hit; }
                        if (best < float.MaxValue) hits.Add(new KeyValuePair<Vector3, Vector3>(first.point, first.normal));
                    }
            }
            at = default; normal = -fwd;
            if (hits.Count == 0) return false;

            // Group the landings by which way their surface faces.
            var groups = new List<(Vector3 n, Vector3 sum, int count)>();
            foreach (var h in hits)
            {
                int g = groups.FindIndex(x => Vector3.Dot(x.n, h.Value) > 0.9f);
                if (g < 0) groups.Add((h.Value, h.Key, 1));
                else groups[g] = (groups[g].n, groups[g].sum + h.Key, groups[g].count + 1);
            }
            int pick = 0; float score = float.MinValue;
            for (int i = 0; i < groups.Count; i++)
            {
                float sc = groups[i].count + (groups[i].n.y > 0.7f ? 2f : 0f); // a floor wins a close call
                if (sc > score) { score = sc; pick = i; }
            }
            var chosen = groups[pick];
            normal = chosen.n.normalized;
            var onPlane = chosen.sum / chosen.count;
            // The middle of the picture: where its centre line meets that surface.
            float facing = Vector3.Dot(fwd, normal);
            at = Mathf.Abs(facing) > 1e-3f ? d.position + fwd * (Vector3.Dot(onPlane - d.position, normal) / facing) : onPlane;
            if ((at - onPlane).sqrMagnitude > Mathf.Max(size.x, size.y) * Mathf.Max(size.x, size.y)) at = onPlane;
            return true;
        }

        private const int WrapSteps = 33; // rays across each side of a decal's picture

        /// <summary>
        /// The decal's picture laid over whatever it lands on, the way the game projects it: a splash thrown into the
        /// corner of a floor and a wall runs over both, bending at the corner. A grid of rays is cast along its
        /// projection; each lands on the first surface facing it, and neighbouring landings are joined into a small
        /// mesh. Gaps (a ray that found nothing, or a sudden jump in depth) are left open.
        /// </summary>
        private static Mesh WrapMesh(Transform d, out bool any)
        {
            any = false;
            var fwd = d.forward;
            var size = d.lossyScale;
            float depth = Mathf.Abs(size.z);
            float lift = LiftMetres * VRRig.WorldScale;
            int n = WrapSteps;
            var points = new Vector3[n * n];
            var valid = new bool[n * n];
            var along = new float[n * n];
            var normals = new Vector3[n * n];
            for (int pass = 0; pass < 2 && !any; pass++)
            {
                // First within its box; then a little past it, for decals placed just short of the surface.
                float reach = pass == 0 ? depth + 0.02f : depth + 4f;
                for (int iy = 0; iy < n; iy++)
                    for (int ix = 0; ix < n; ix++)
                    {
                        float u = ix / (float)(n - 1) - 0.5f, v = iy / (float)(n - 1) - 0.5f;
                        var from = d.position + d.right * (size.x * u) + d.up * (size.y * v) - fwd * (depth * 0.5f + 0.01f);
                        float best = float.MaxValue; RaycastHit first = default;
                        foreach (var hit in Physics.RaycastAll(from, fwd, reach, SurfaceMask, QueryTriggerInteraction.Ignore))
                            if (Vector3.Dot(hit.normal, fwd) <= -0.05f && hit.distance < best) { best = hit.distance; first = hit; }
                        int k = iy * n + ix;
                        if (best == float.MaxValue) { valid[k] = false; continue; }
                        valid[k] = true;
                        along[k] = best;
                        normals[k] = first.normal;
                        points[k] = d.InverseTransformPoint(first.point + first.normal * lift);
                        any = true;
                    }
            }
            if (!any) return null;

            var verts = new List<Vector3>(n * n);
            var uvs = new List<Vector2>(n * n);
            var index = new int[n * n];
            for (int k = 0; k < n * n; k++)
            {
                index[k] = -1;
                if (!valid[k]) continue;
                index[k] = verts.Count;
                verts.Add(points[k]);
                uvs.Add(new Vector2((k % n) / (float)(n - 1), (k / n) / (float)(n - 1)));
            }
            // Neighbours further apart along the projection than a grid step and a half are not one surface (a
            // ledge's edge over a drop); closer ones are joined even across a bend, so the picture runs on round
            // corners, steps and bevels instead of breaking into patches at every change of surface.
            float step = Mathf.Max(Mathf.Abs(size.x), Mathf.Abs(size.y)) / (n - 1);
            float maxGap = step * 1.5f;
            var tris = new List<int>();
            for (int iy = 0; iy < n - 1; iy++)
                for (int ix = 0; ix < n - 1; ix++)
                {
                    int a0 = iy * n + ix, a1 = a0 + 1, a2 = a0 + n, a3 = a2 + 1;
                    if (!valid[a0] || !valid[a1] || !valid[a2] || !valid[a3]) continue;
                    float lo = Mathf.Min(Mathf.Min(along[a0], along[a1]), Mathf.Min(along[a2], along[a3]));
                    float hi = Mathf.Max(Mathf.Max(along[a0], along[a1]), Mathf.Max(along[a2], along[a3]));
                    if (hi - lo > maxGap) continue;
                    tris.Add(index[a0]); tris.Add(index[a2]); tris.Add(index[a1]);
                    tris.Add(index[a1]); tris.Add(index[a2]); tris.Add(index[a3]);
                }
            if (tris.Count == 0) { any = false; return null; }
            var mesh = new Mesh { name = "BendyVR_DecalWrap" };
            mesh.vertices = verts.ToArray();
            mesh.uv = uvs.ToArray();
            mesh.triangles = tris.ToArray();
            mesh.RecalculateBounds();
            return mesh;
        }

        private static Transform AddWriting(Decal decal)
        {
            var d = decal.transform;
            var mesh = WrapMesh(d, out bool any);
            if (!any || mesh == null) return null; // nowhere to lie: better unseen than floating in mid-air

            var go = new GameObject(WritingName);
            var t = go.transform;
            t.SetParent(d, false);
            t.localPosition = Vector3.zero;
            t.localRotation = Quaternion.identity;
            t.localScale = Vector3.one;
            go.AddComponent<MeshFilter>().sharedMesh = mesh;
            var renderer = go.AddComponent<MeshRenderer>();
            renderer.sharedMaterial = WritingMaterial(decal.albedoTex, decal.albedoColor);
            renderer.shadowCastingMode = ShadowCastingMode.Off;
            renderer.receiveShadows = false;
            return t;
        }

        /// <summary>A picture made before the level's floors were all in place is laid down again.</summary>
        private static void Replace(Decal decal, Transform card)
        {
            var mesh = WrapMesh(decal.transform, out bool any);
            var mf = card.GetComponent<MeshFilter>();
            if (!any || mesh == null || mf == null) { card.gameObject.SetActive(false); return; }
            card.localPosition = Vector3.zero;
            card.localRotation = Quaternion.identity;
            card.localScale = Vector3.one;
            mf.sharedMesh = mesh;
            card.gameObject.SetActive(true);
        }

        private static readonly Dictionary<IntPtr, Material> WritingMaterials = new Dictionary<IntPtr, Material>();

        private static Material WritingMaterial(Texture2D texture, Color tint)
        {
            if (WritingMaterials.TryGetValue(texture.Pointer, out var m) && m != null) return m;
            m = new Material(Shader.Find("UI/Default"))
            {
                name = WritingName,
                mainTexture = texture,
                color = tint,
                renderQueue = 2500,
                hideFlags = HideFlags.DontUnloadUnusedAsset,
            };
            m.SetInt("unity_GUIZTestMode", (int)CompareFunction.LessEqual);
            WritingMaterials[texture.Pointer] = m;
            return m;
        }

        private static Material MaterialFor(Texture2D texture, Color tint)
        {
            if (Materials.TryGetValue(texture.Pointer, out var m) && m != null) return m;
            // A dark cut, darkening whatever it lies on: unlit, so it reads the same in light and in shadow.
            m = new Material(Shader.Find("UI/Default"))
            {
                name = CardName,
                mainTexture = texture,
                color = new Color(tint.r * 0.25f, tint.g * 0.25f, tint.b * 0.25f, tint.a),
                renderQueue = 2500,
                hideFlags = HideFlags.DontUnloadUnusedAsset,
            };
            m.SetInt("unity_GUIZTestMode", (int)CompareFunction.LessEqual);
            Materials[texture.Pointer] = m;
            return m;
        }
    }
}
