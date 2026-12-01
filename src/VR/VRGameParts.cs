using System;
using System.Collections.Generic;
using System.IO;
using System.IO.Compression;
using System.Reflection;
using UnityEngine;

namespace BendyVR.VR
{
    /// <summary>
    /// Pieces of the game reused where the mod needs a lever or a button: the power lever (its frame and its drum
    /// handle, from chapter 1's power room) and the lift's floor button (chapter 3). Each is only loaded in its own
    /// chapter, so the mod carries copies (made by the "partexport" test and tools/crop_parts.py: the model, and just
    /// the patches of the game's texture sheet it uses), drawn with the game's own surface shader.
    /// </summary>
    internal static class VRGameParts
    {
        public const string LeverFrame = "PowerLeverBase";
        public const string LeverHandle = "PowerLever";
        public const string Button = "LiftButton";

        private const string ShaderName = "Meatly Shaders/Surfaces/Diffuse Highlight";

        private static readonly Dictionary<string, Mesh> Meshes = new Dictionary<string, Mesh>();
        private static readonly Dictionary<string, Texture2D> Textures = new Dictionary<string, Texture2D>();
        private static readonly Dictionary<string, Material> Shared = new Dictionary<string, Material>();

        /// <summary>A part of the game, placed under this parent; with a material of its own when it lights up alone.</summary>
        public static MeshRenderer Make(string part, Transform parent, string name, bool ownMaterial = false)
        {
            var go = new GameObject(name);
            go.transform.SetParent(parent, false);
            go.AddComponent<MeshFilter>().sharedMesh = MeshOf(part);
            var r = go.AddComponent<MeshRenderer>();
            var shared = MaterialOf(part);
            if (ownMaterial)
            {
                var own = new Material(shared) { hideFlags = HideFlags.DontUnloadUnusedAsset };
                r.sharedMaterial = own;
            }
            else r.sharedMaterial = shared;
            return r;
        }

        /// <summary>Lit as the lift's buttons light when pressed (the game's own highlight), or plain.</summary>
        public static void SetLit(Renderer r, bool lit)
        {
            try
            {
                var m = r.sharedMaterial;
                m.SetFloat("_Highlight", lit ? 1f : 0f);
                m.SetFloat("_HighlightStrength", lit ? 0.09f : 0f);
            }
            catch { /* gone */ }
        }

        private static readonly Dictionary<string, Mesh> CutMeshes = new Dictionary<string, Mesh>();

        /// <summary>
        /// The part with everything where dot(keep, point) is below keepFrom cut away, and the cut closed over. In the
        /// part's own space.
        /// </summary>
        public static Mesh Cut(string part, Vector3 keep, float keepFrom)
        {
            string key = part + keep.ToString("F4") + keepFrom.ToString("F4");
            if (CutMeshes.TryGetValue(key, out var cached) && cached != null) return cached;
            var src = MeshOf(part);
            var mesh = MeshCut.Cut(src, keep, keepFrom);
            mesh.name = "BendyVR_" + part + "_Cut";
            mesh.hideFlags = HideFlags.DontUnloadUnusedAsset;
            CutMeshes[key] = mesh;
            return mesh;
        }

        private static Mesh MeshOf(string part)
        {
            if (Meshes.TryGetValue(part, out var cached) && cached != null) return cached;
            var mesh = new Mesh { name = "BendyVR_" + part, hideFlags = HideFlags.DontUnloadUnusedAsset };
            using (var r = new BinaryReader(Resource(part + ".mesh")))
            {
                var verts = new Vector3[r.ReadInt32()];
                for (int i = 0; i < verts.Length; i++) verts[i] = new Vector3(r.ReadSingle(), r.ReadSingle(), r.ReadSingle());
                var normals = new Vector3[r.ReadInt32()];
                for (int i = 0; i < normals.Length; i++) normals[i] = new Vector3(r.ReadSingle(), r.ReadSingle(), r.ReadSingle());
                var uv = new Vector2[r.ReadInt32()];
                for (int i = 0; i < uv.Length; i++) uv[i] = new Vector2(r.ReadSingle(), r.ReadSingle());
                mesh.vertices = verts;
                if (normals.Length == verts.Length) mesh.normals = normals;
                if (uv.Length == verts.Length) mesh.uv = uv;
                int parts = r.ReadInt32();
                mesh.subMeshCount = parts;
                for (int s = 0; s < parts; s++)
                {
                    var tris = new int[r.ReadInt32()];
                    for (int i = 0; i < tris.Length; i++) tris[i] = r.ReadInt32();
                    mesh.SetTriangles(tris, s);
                }
            }
            if (mesh.normals == null || mesh.normals.Length == 0) mesh.RecalculateNormals();
            mesh.RecalculateBounds();
            mesh.RecalculateTangents();
            Meshes[part] = mesh;
            return mesh;
        }

        private static Material MaterialOf(string part)
        {
            if (Shared.TryGetValue(part, out var cached) && cached != null) return cached;
            var shader = Shader.Find(ShaderName);
            if (shader == null)
                foreach (var m in Resources.FindObjectsOfTypeAll<Material>())
                    if (m != null && m.shader != null && m.shader.name == ShaderName) { shader = m.shader; break; }
            if (shader == null) shader = Shader.Find("Standard");
            var mat = new Material(shader) { name = "BendyVR_" + part, hideFlags = HideFlags.DontUnloadUnusedAsset };
            mat.SetTexture("_MainTex", TextureOf(part));
            mat.SetColor("_Color", part == Button ? new Color(1f, 0.985f, 0.985f, 1f) : Color.white);
            mat.SetFloat("_HighlightPower", 1f);
            mat.SetFloat("_Highlight", 0f);
            if (part == Button) mat.EnableKeyword("_EMISSION");
            // The ink effect pictures the shader also reads, from the game, where loaded.
            foreach (var t in Resources.FindObjectsOfTypeAll<Texture>())
            {
                if (t == null) continue;
                if (t.name == "Bendy_InkFx") mat.SetTexture("_BendyEffect", t);
                else if (t.name == "Ink_Waves") mat.SetTexture("_Normals", t);
            }
            Shared[part] = mat;
            return mat;
        }

        private static Texture2D TextureOf(string part)
        {
            if (Textures.TryGetValue(part, out var cached) && cached != null) return cached;
            ReadPng(Resource(part + ".png"), out int w, out int h, out var rgb);
            var tex = new Texture2D(w, h, TextureFormat.RGB24, true)
            {
                name = "BendyVR_" + part, hideFlags = HideFlags.DontUnloadUnusedAsset,
                wrapMode = TextureWrapMode.Clamp, filterMode = FilterMode.Trilinear, anisoLevel = 4,
            };
            // The full-size picture; Unity makes the smaller ones from it.
            var pixels = new Color32[w * h];
            for (int i = 0, o = 0; i < pixels.Length; i++, o += 3) pixels[i] = new Color32(rgb[o], rgb[o + 1], rgb[o + 2], 255);
            tex.SetPixels32(pixels);
            tex.Apply(true, true); // the copy in memory is no longer needed once on the graphics card
            Textures[part] = tex;
            return tex;
        }

        private static Stream Resource(string file) =>
            Assembly.GetExecutingAssembly().GetManifestResourceStream("BendyVR.Parts." + file)
            ?? throw new FileNotFoundException("BendyVR.Parts." + file);

        /// <summary>The plain 8-bit RGB pictures crop_parts.py writes; rows turned bottom-up, as textures store them.</summary>
        private static void ReadPng(Stream s, out int w, out int h, out byte[] rgb)
        {
            using var br = new BinaryReader(s);
            br.ReadBytes(8);
            w = h = 0;
            var idat = new MemoryStream();
            while (true)
            {
                int n = BigEndian(br.ReadBytes(4));
                string kind = System.Text.Encoding.ASCII.GetString(br.ReadBytes(4));
                var body = br.ReadBytes(n);
                br.ReadBytes(4);
                if (kind == "IHDR") { w = BigEndian(body, 0); h = BigEndian(body, 4); }
                else if (kind == "IDAT") idat.Write(body, 0, body.Length);
                else if (kind == "IEND") break;
            }
            idat.Position = 0;
            var raw = new MemoryStream();
            using (var z = new ZLibStream(idat, CompressionMode.Decompress)) z.CopyTo(raw);
            var data = raw.ToArray();
            int stride = w * 3 + 1;
            rgb = new byte[w * h * 3];
            for (int y = 0; y < h; y++)
                Buffer.BlockCopy(data, y * stride + 1, rgb, (h - 1 - y) * w * 3, w * 3);
        }

        private static int BigEndian(byte[] b, int o = 0) => (b[o] << 24) | (b[o + 1] << 16) | (b[o + 2] << 8) | b[o + 3];
    }
}
