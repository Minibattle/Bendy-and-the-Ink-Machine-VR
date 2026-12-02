using System;
using System.IO;
using System.IO.Compression;
using System.Reflection;
using System.Runtime.InteropServices;
using System.Text;
using Il2CppInterop.Runtime;
using Il2CppInterop.Runtime.InteropTypes.Arrays;
using UnityEngine;
using UnityEngine.Rendering;

namespace BendyVR.VR
{
    /// <summary>
    /// Builds the supplied hand model from the data embedded in the mod (baked from vr-hand.zip by
    /// tools/convert_hand.py). The source is one right hand; the left hand is a true mirror of its data.
    /// </summary>
    internal static class VRCustomHand
    {
        private const int Il2CppArrayHeader = 32; // klass, monitor, bounds, length on x64

        [UnmanagedFunctionPointer(CallingConvention.Cdecl)]
        private delegate void SetArrayDelegate(IntPtr self, IntPtr array);

        [UnmanagedFunctionPointer(CallingConvention.Cdecl)]
        private delegate void SetWeightsDelegate(IntPtr self, IntPtr bonesPerVertex, int vertexCount, IntPtr weights, int weightCount);

        /// <summary>Same layout as UnityEngine.BoneWeight1, which this game's build strips.</summary>
        [StructLayout(LayoutKind.Sequential)]
        private struct WeightPair
        {
            public float Weight;
            public int Bone;
        }

        private struct Bone
        {
            public string Name;
            public int Parent;
            public Vector3 Pos;
            public Quaternion Rot;
            public Matrix4x4 Bind;
        }

        private sealed class Data
        {
            public Bone[] Bones;
            public Vector3[] Positions, Normals;
            public Vector2[] Uvs;
            public int[] BoneIds;   // 4 per vertex
            public float[] Weights; // 4 per vertex
            public int[] Triangles;
        }

        public static bool TryBuild(out GameObject right, out GameObject left)
        {
            right = left = null;
            try
            {
                var data = ReadHand();
                var material = MakeMaterial();
                var holder = new GameObject("BendyVR_CustomHandHolder");
                holder.SetActive(false); // templates never render; each hand is a clone
                UnityEngine.Object.DontDestroyOnLoad(holder);
                right = BuildHand("BendyVR_HandRight", data, false, material, holder.transform);
                left = BuildHand("BendyVR_HandLeft", data, true, material, holder.transform);
                ModLog.Msg($"[VR] Custom hand loaded: {data.Positions.Length} vertices, {data.Triangles.Length / 3} triangles, {data.Bones.Length} bones.");
                return true;
            }
            catch (Exception e)
            {
                ModLog.Warning($"[VR] Custom hand failed to load: {e}");
                return false;
            }
        }

        private static Stream Resource(string name) =>
            Assembly.GetExecutingAssembly().GetManifestResourceStream("BendyVR.Hand." + name)
            ?? throw new FileNotFoundException("Missing embedded resource " + name);

        // ------------------------------------------------------------------ data

        private static Data ReadHand()
        {
            using var r = new BinaryReader(Resource("hands.bin"));
            if (Encoding.ASCII.GetString(r.ReadBytes(4)) != "BVH1") throw new InvalidDataException("Bad hand data");
            r.ReadInt32(); // hand count: the first is used
            r.ReadBytes(r.ReadInt32());
            r.ReadInt32();

            var d = new Data { Bones = new Bone[r.ReadInt32()] };
            for (int i = 0; i < d.Bones.Length; i++)
            {
                var b = new Bone { Name = Encoding.UTF8.GetString(r.ReadBytes(r.ReadInt32())), Parent = r.ReadInt32() };
                b.Pos = new Vector3(r.ReadSingle(), r.ReadSingle(), r.ReadSingle());
                b.Rot = new Quaternion(r.ReadSingle(), r.ReadSingle(), r.ReadSingle(), r.ReadSingle());
                var m = new Matrix4x4();
                m.m00 = r.ReadSingle(); m.m01 = r.ReadSingle(); m.m02 = r.ReadSingle(); m.m03 = r.ReadSingle();
                m.m10 = r.ReadSingle(); m.m11 = r.ReadSingle(); m.m12 = r.ReadSingle(); m.m13 = r.ReadSingle();
                m.m20 = r.ReadSingle(); m.m21 = r.ReadSingle(); m.m22 = r.ReadSingle(); m.m23 = r.ReadSingle();
                m.m30 = r.ReadSingle(); m.m31 = r.ReadSingle(); m.m32 = r.ReadSingle(); m.m33 = r.ReadSingle();
                b.Bind = m;
                d.Bones[i] = b;
            }

            int n = r.ReadInt32();
            d.Positions = new Vector3[n]; d.Normals = new Vector3[n]; d.Uvs = new Vector2[n];
            d.BoneIds = new int[n * 4]; d.Weights = new float[n * 4];
            for (int i = 0; i < n; i++)
            {
                d.Positions[i] = new Vector3(r.ReadSingle(), r.ReadSingle(), r.ReadSingle());
                d.Normals[i] = new Vector3(r.ReadSingle(), r.ReadSingle(), r.ReadSingle());
                d.Uvs[i] = new Vector2(r.ReadSingle(), r.ReadSingle());
                for (int k = 0; k < 4; k++) d.BoneIds[i * 4 + k] = r.ReadInt32();
                for (int k = 0; k < 4; k++) d.Weights[i * 4 + k] = r.ReadSingle();
            }

            d.Triangles = new int[r.ReadInt32()];
            for (int i = 0; i < d.Triangles.Length; i++) d.Triangles[i] = r.ReadInt32();
            return d;
        }

        private static void ReadAll(Stream s, byte[] buffer)
        {
            int done = 0;
            while (done < buffer.Length)
            {
                int n = s.Read(buffer, done, buffer.Length - done);
                if (n <= 0) throw new EndOfStreamException();
                done += n;
            }
        }

        private static unsafe Material MakeMaterial()
        {
            using var s = Resource("skin.bin");
            var head = new byte[4];
            ReadAll(s, head);
            int size = BitConverter.ToInt32(head, 0);
            var rgb = new byte[size * size * 3];
            using (var z = new ZLibStream(s, CompressionMode.Decompress)) ReadAll(z, rgb);

            var pixels = new Il2CppStructArray<Color32>(size * size);
            byte* dst = (byte*)pixels.Pointer + Il2CppArrayHeader;
            fixed (byte* src = rgb)
            {
                for (int i = 0; i < size * size; i++)
                {
                    dst[i * 4] = src[i * 3];
                    dst[i * 4 + 1] = src[i * 3 + 1];
                    dst[i * 4 + 2] = src[i * 3 + 2];
                    dst[i * 4 + 3] = 255;
                }
            }

            var tex = new Texture2D(size, size, TextureFormat.RGBA32, true) { name = "BendyVR_HandSkin", wrapMode = TextureWrapMode.Clamp };
            tex.SetPixels32(pixels);
            tex.Apply(true, true);
            UnityEngine.Object.DontDestroyOnLoad(tex);

            // Flat colour: the gradient is the shading, so the hands keep their tone in dark rooms. The mod's own shader
            // (BendyVR/HandSkin, from an asset bundle built with Unity) draws only the hand's front surface: with the game's
            // UI shader every part of the see-through hand showed through every other, which drew lines across it.
            var shader = HandShader();
            if (shader == null)
            {
                shader = Shader.Find("UI/Default");
                if (shader == null)
                {
                    ModLog.Warning("[VR] Transparent shader not in this build; the hands will be solid.");
                    shader = Shader.Find("Unlit/Texture") ?? Shader.Find("Standard");
                }
            }
            var mat = new Material(shader) { name = "BendyVR_HandSkin", mainTexture = tex, color = new Color(SkinTint.r, SkinTint.g, SkinTint.b, HandOpacity) };
            SetDepthTest(mat); // still hidden behind walls
            mat.renderQueue = HandQueue;
            UnityEngine.Object.DontDestroyOnLoad(mat);
            _skin = mat;
            return mat;
        }

        private const float HandOpacity = 0.8f;

        private static Shader _handShader;
        private static bool _handShaderTried;

        /// <summary>The hands' own shader, from the asset bundle embedded in the mod (tools/handshader). Null if it fails.</summary>
        private static Shader HandShader()
        {
            if (_handShaderTried) return _handShader;
            _handShaderTried = true;
            try
            {
                using var s = Resource("handshader.bin");
                var bytes = new byte[s.Length];
                ReadAll(s, bytes);
                var bundle = AssetBundle.LoadFromMemory(new Il2CppStructArray<byte>(bytes));
                if (bundle == null) { ModLog.Warning("[VR] Hand shader bundle did not load."); return null; }
                var asset = bundle.LoadAsset("Assets/Shaders/BendyVRHandSkin.shader", Il2CppType.Of<Shader>());
                _handShader = asset != null ? asset.Cast<Shader>() : null;
                if (_handShader == null || !_handShader.isSupported) { ModLog.Warning("[VR] Hand shader not usable here."); _handShader = null; return null; }
                UnityEngine.Object.DontDestroyOnLoad(_handShader);
                ModLog.Msg("[VR] Hands drawn with their own shader (front surface only).");
            }
            catch (Exception e) { ModLog.Warning($"[VR] Hand shader: {e.Message}"); _handShader = null; }
            return _handShader;
        }

        /// <summary>Hidden behind walls: both the mod's shader and the game's UI one take their depth test as a property.</summary>
        private static void SetDepthTest(Material m)
        {
            int lessEqual = (int)UnityEngine.Rendering.CompareFunction.LessEqual;
            if (m.HasProperty("_ZTest")) m.SetFloat("_ZTest", lessEqual);
            m.SetInt("unity_GUIZTestMode", lessEqual);
        }

        // The lit parts of the levels are a deep amber (green 0.73 and blue 0.28 of red, measured off the game's own
        // frames), the hand texture a paler yellow (0.85 and 0.55). This brings the hands to the same tone, a little darker.
        private static readonly Color SkinTint = new Color(0.8f, 0.69f, 0.41f);
        private static Material _skin;

        public enum Look { Cartoon, White, Real }

        /// <summary>
        /// After the tape's card (3990, drawn over the level whatever is nearer) and before the HUD and the fade veil: a
        /// hand in front of the card is seen over it, while the hand itself still hides behind walls (it keeps its depth
        /// test), so it never shows through the level.
        /// </summary>
        private const int HandQueue = 3000;

        // Real skin for the real world at the very end: the hand texture under the game's own lit surface shader, so
        // the room's lights fall on it, in a natural skin tone and solid.
        private static readonly Color RealSkin = new Color(0.95f, 0.78f, 0.66f, 1f);
        private const string LitShader = "Meatly Shaders/Surfaces/Diffuse Highlight";

        private static Texture _skinTexture;
        private static Shader _flatShader;
        private static Look _base = Look.Cartoon, _shown = Look.Cartoon;
        private static bool _white;

        /// <summary>The hands' everyday look: the cartoon tint, or real skin (the real world at the end).</summary>
        public static void SetLook(Look look)
        {
            _base = look == Look.Real ? Look.Real : Look.Cartoon;
            Apply();
        }

        /// <summary>Plain white hands (in the death tunnel), or their everyday look.</summary>
        public static void SetWhite(bool white)
        {
            if (white == _white) return;
            _white = white;
            Apply();
        }

        private static void Apply()
        {
            var want = _white ? Look.White : _base;
            if (_skin == null || want == _shown) return;
            try
            {
                if (_skinTexture == null) _skinTexture = _skin.mainTexture;
                if (_flatShader == null) _flatShader = _skin.shader;
                if (want == Look.Real)
                {
                    var lit = Shader.Find(LitShader);
                    if (lit == null)
                        foreach (var m in Resources.FindObjectsOfTypeAll<Material>())
                            if (m != null && m.shader != null && m.shader.name == LitShader) { lit = m.shader; break; }
                    if (lit != null) _skin.shader = lit;
                    _skin.mainTexture = _skinTexture;
                    _skin.color = RealSkin;
                    _skin.renderQueue = 2000;
                }
                else
                {
                    _skin.shader = _flatShader;
                    SetDepthTest(_skin);
                    _skin.renderQueue = HandQueue;
                    _skin.mainTexture = want == Look.White ? Texture2D.whiteTexture : _skinTexture;
                    _skin.color = want == Look.White ? new Color(1f, 1f, 1f, HandOpacity) : new Color(SkinTint.r, SkinTint.g, SkinTint.b, HandOpacity);
                }
                _shown = want;
            }
            catch { /* rebuilt with the next hands */ }
        }

        /// <summary>While a menu is up the hands draw after it, so they are seen in front of it rather than behind.</summary>
        public static void SetAboveMenus(bool above)
        {
            if (_skin != null) _skin.renderQueue = above ? 4002 : _shown == Look.Real ? 2000 : HandQueue;
        }

        // ------------------------------------------------------------------ building

        private static GameObject BuildHand(string name, Data d, bool mirror, Material material, Transform holder)
        {
            var root = new GameObject(name);
            root.transform.SetParent(holder, false);

            var bones = new Il2CppReferenceArray<Transform>(d.Bones.Length);
            var binds = new Matrix4x4[d.Bones.Length];
            for (int i = 0; i < d.Bones.Length; i++)
            {
                var b = d.Bones[i];
                // The finger code finds chains by name and knows the little finger as "pinky".
                var t = new GameObject(b.Name.Replace("PINK_", "pinky_")).transform;
                t.SetParent(b.Parent >= 0 ? bones[b.Parent] : root.transform, false);
                t.localPosition = mirror ? new Vector3(-b.Pos.x, b.Pos.y, b.Pos.z) : b.Pos;
                t.localRotation = mirror ? new Quaternion(b.Rot.x, -b.Rot.y, -b.Rot.z, b.Rot.w) : b.Rot;
                bones[i] = t;
                binds[i] = mirror ? MirrorX(b.Bind) : b.Bind;
            }

            var mesh = BuildMesh(name, d, mirror, binds);
            var go = new GameObject("Hand_Low");
            go.transform.SetParent(root.transform, false);
            var smr = go.AddComponent<SkinnedMeshRenderer>();
            smr.sharedMesh = mesh;
            smr.bones = bones;
            smr.rootBone = bones[0];
            smr.sharedMaterial = material;
            smr.updateWhenOffscreen = true;
            smr.shadowCastingMode = ShadowCastingMode.Off;
            return root;
        }

        private static Matrix4x4 MirrorX(Matrix4x4 m)
        {
            m.m01 = -m.m01; m.m02 = -m.m02; m.m03 = -m.m03;
            m.m10 = -m.m10; m.m20 = -m.m20; m.m30 = -m.m30;
            return m;
        }

        private static Mesh BuildMesh(string name, Data d, bool mirror, Matrix4x4[] binds)
        {
            int n = d.Positions.Length;
            var pos = new Il2CppStructArray<Vector3>(n);
            var nor = new Il2CppStructArray<Vector3>(n);
            var uv = new Il2CppStructArray<Vector2>(n);
            for (int i = 0; i < n; i++)
            {
                var p = d.Positions[i]; var q = d.Normals[i];
                pos[i] = mirror ? new Vector3(-p.x, p.y, p.z) : p;
                nor[i] = mirror ? new Vector3(-q.x, q.y, q.z) : q;
                uv[i] = d.Uvs[i];
            }

            var tris = new Il2CppStructArray<int>(d.Triangles.Length);
            for (int i = 0; i < d.Triangles.Length; i += 3)
            {
                tris[i] = d.Triangles[i];
                tris[i + 1] = d.Triangles[mirror ? i + 2 : i + 1]; // mirroring reverses the winding
                tris[i + 2] = d.Triangles[mirror ? i + 1 : i + 2];
            }

            var mesh = new Mesh { name = name };
            mesh.vertices = pos;
            mesh.normals = nor;
            mesh.uv = uv;
            mesh.triangles = tris;
            SetSkinning(mesh, d, binds);
            mesh.RecalculateBounds();
            UnityEngine.Object.DontDestroyOnLoad(mesh);
            return mesh;
        }

        /// <summary>This game's build strips the managed skinning setters, so the engine calls are made directly.</summary>
        private static unsafe void SetSkinning(Mesh mesh, Data d, Matrix4x4[] binds)
        {
            var setWeights = IL2CPP.ResolveICall<SetWeightsDelegate>("UnityEngine.Mesh::InternalSetBoneWeights");
            var setBinds = IL2CPP.ResolveICall<SetArrayDelegate>("UnityEngine.Mesh::set_bindposes");

            // The engine wants a bone count per vertex, then (weight, bone) pairs, heaviest first per vertex.
            int n = d.Positions.Length;
            var perVertex = new byte[n];
            var pairs = new WeightPair[n * 4];
            int count = 0;
            for (int i = 0; i < n; i++)
            {
                int start = count;
                for (int k = 0; k < 4; k++)
                    if (d.Weights[i * 4 + k] > 0f)
                        pairs[count++] = new WeightPair { Weight = d.Weights[i * 4 + k], Bone = d.BoneIds[i * 4 + k] };
                if (count == start) pairs[count++] = new WeightPair { Weight = 1f, Bone = 0 };
                perVertex[i] = (byte)(count - start);
            }
            fixed (byte* pv = perVertex)
            fixed (WeightPair* w = pairs)
                setWeights(mesh.Pointer, (IntPtr)pv, n, (IntPtr)w, count);

            var poses = new Il2CppStructArray<Matrix4x4>(binds.Length);
            for (int i = 0; i < binds.Length; i++) poses[i] = binds[i];
            setBinds(mesh.Pointer, poses.Pointer);
        }
    }
}
