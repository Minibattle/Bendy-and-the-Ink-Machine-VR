using System;
using System.Linq;
using System.Collections;
using System.Collections.Generic;
using System.IO;
using System.IO.Compression;
using System.Text;
using BendyVR.VR;
using UnityEngine;
using UnityEngine.SceneManagement;

namespace BendyVR
{
    /// <summary>
    /// Developer tool, enabled by an empty file UserData/BendyVR_dump. Runs without a headset: loads CH1 with its
    /// scripts suppressed, writes the projector's geometry to UserData/BendyVR_dump/dump.txt, smoke-tests engine
    /// calls the game's build stripped, and saves screenshots from the menu viewpoint.
    /// </summary>
    internal static class DevDump
    {
        private static readonly string Dir = Path.Combine(ModPaths.Data, "BendyVR_dump");
        public static bool Enabled => File.Exists(Path.Combine(ModPaths.Data, "BendyVR_dump.flag"));
        public static bool FlagHas(string word) => Enabled && File.ReadAllText(Path.Combine(ModPaths.Data, "BendyVR_dump.flag")).Contains(word);

        // ---- tests only ever play and save in the third save slot
        public const int TestSlot = 2;
        private static int _continueIndex = -1;

        /// <summary>Points the game at save slot 3, so a test never touches the player's own saves.</summary>
        internal static void UseTestSlot()
        {
            try
            {
                var data = GameManager.Instance.GameData;
                if (_continueIndex < 0) _continueIndex = data.ContinueIndex;
                data.CurrentSaveFile = data.SaveFiles[TestSlot];
                Log($"save slot 3 in use (slots={data.SaveFiles.Length}, continue={data.ContinueIndex})");
            }
            catch (Exception e) { Log("could not select save slot 3: " + e.Message); }
        }

        /// <summary>Tests may save, but only into slot 3, and never move the menu's Continue choice.</summary>
        internal static bool AllowSave()
        {
            try
            {
                var data = GameManager.Instance.GameData;
                if (data.CurrentSaveFile == null || data.SaveFiles[TestSlot] == null || data.CurrentSaveFile.Pointer != data.SaveFiles[TestSlot].Pointer)
                {
                    Log("blocked a save outside slot 3");
                    return false;
                }
                if (_continueIndex >= 0) data.ContinueIndex = _continueIndex;
                return true;
            }
            catch { return false; }
        }
        public static bool WantsScreenPatches => Enabled && File.ReadAllText(Path.Combine(ModPaths.Data, "BendyVR_dump.flag")).Contains("titlecheck") || File.ReadAllText(Path.Combine(ModPaths.Data, "BendyVR_dump.flag")).Contains("round24") || File.ReadAllText(Path.Combine(ModPaths.Data, "BendyVR_dump.flag")).Contains("round25") || File.ReadAllText(Path.Combine(ModPaths.Data, "BendyVR_dump.flag")).Contains("round26") || File.ReadAllText(Path.Combine(ModPaths.Data, "BendyVR_dump.flag")).Contains("survey27b") || File.ReadAllText(Path.Combine(ModPaths.Data, "BendyVR_dump.flag")).Contains("round29");

        private static bool DevFlag(string word) =>
            File.ReadAllText(Path.Combine(ModPaths.Data, "BendyVR_dump.flag")).Contains(word);

        private static StreamWriter _w;
        private static bool _started;

        private static void Log(string s)
        {
            _w.WriteLine(s);
            _w.Flush();
        }

        public static void Start()
        {
            if (_started) return;
            _started = true;
            Directory.CreateDirectory(Dir);
            _w = new StreamWriter(Path.Combine(Dir, "dump.txt"), false, Encoding.UTF8);
            ModRunner.Start(Run());
        }

        private static IEnumerator Wait(float seconds)
        {
            float end = Time.realtimeSinceStartup + seconds;
            while (Time.realtimeSinceStartup < end) yield return null;
        }

        private static void Smoke(string name, Action a)
        {
            Log("smoke: " + name + " ...");
            try { a(); Log("smoke: " + name + " OK"); }
            catch (Exception e) { Log("smoke: " + name + " EXCEPTION " + e.GetType().Name + ": " + e.Message); }
        }

        private static void SmokeTests()
        {
            var go = new GameObject("BendyVR_Smoke");
            go.transform.position = new Vector3(0, -3000, 0);
            Rigidbody rb = null;
            Smoke("AddComponent<Rigidbody>", () => rb = go.AddComponent<Rigidbody>());
            Smoke("rb.mass", () => rb.mass = 0.4f);
            Smoke("rb.useGravity", () => rb.useGravity = false);
            Smoke("rb.drag", () => rb.drag = 0.05f);
            Smoke("rb.angularDrag", () => rb.angularDrag = 0.1f);
            Smoke("rb.interpolation", () => rb.interpolation = RigidbodyInterpolation.Interpolate);
            Smoke("rb.collisionDetectionMode", () => rb.collisionDetectionMode = CollisionDetectionMode.ContinuousDynamic);
            Smoke("rb.isKinematic", () => rb.isKinematic = true);
            Smoke("rb.velocity", () => { rb.isKinematic = false; rb.velocity = Vector3.one; rb.isKinematic = true; });
            Smoke("AddComponent<CapsuleCollider>", () =>
            {
                var c = go.AddComponent<CapsuleCollider>();
                c.radius = 0.1f; c.height = 0.3f; c.direction = 1; c.center = Vector3.zero;
                Log("  capsule r=" + c.radius + " h=" + c.height);
            });
            Smoke("Physics.GetIgnoreLayerCollision", () => Log("  ignore(0,0)=" + Physics.GetIgnoreLayerCollision(0, 0)));
            Smoke("Physics.IgnoreLayerCollision", () => Physics.IgnoreLayerCollision(31, 30, true));
            Smoke("Physics.SyncTransforms", () => Physics.SyncTransforms());
            Smoke("Physics.queriesHitBackfaces", () => Log("  backfaces=" + Physics.queriesHitBackfaces));
            Smoke("LayerMask.LayerToName", () =>
            {
                var sb = new StringBuilder("  layers:");
                for (int i = 0; i < 32; i++) sb.Append(' ').Append(i).Append('=').Append(LayerMask.LayerToName(i));
                Log(sb.ToString());
            });
            Smoke("Renderer.isPartOfStaticBatch", () => Log("  n/a until a renderer exists"));
            Smoke("Shader.Find(Standard)", () => Log("  standard=" + (Shader.Find("Standard") != null)));
            UnityEngine.Object.Destroy(go);
        }

        private static string V(Vector3 v) => $"({v.x:F3}, {v.y:F3}, {v.z:F3})";

        private static string PathOf(Transform t)
        {
            var parts = new List<string>();
            for (var p = t; p != null; p = p.parent) parts.Insert(0, p.name);
            return string.Join("/", parts);
        }

        /// <summary>Lists every interactable in the later chapters (flag file containing the word "scan").</summary>
        private static IEnumerator ScanChapters()
        {
            yield return Wait(32f); // let the game's own startup scene changes finish first
            foreach (var name in new[] { "CH4", "CH5" })
            {
                Log("== scene " + name);
                MenuStage.SetSuppress(true, name);
                AsyncOperation op = null;
                try { op = SceneManager.LoadSceneAsync(name, LoadSceneMode.Additive); } catch (Exception e) { Log("load failed: " + e.Message); }
                if (op == null) { MenuStage.SetSuppress(false); continue; }
                float giveUp = Time.realtimeSinceStartup + 70f;
                while (!op.isDone && Time.realtimeSinceStartup < giveUp) yield return null;
                MenuStage.SetSuppress(false);
                Log("load finished=" + op.isDone);
                var scene = SceneManager.GetSceneByName(name);
                Exception failure = null;
                try
                {
                    foreach (var root in scene.GetRootGameObjects())
                    {
                        foreach (var c in root.GetComponentsInChildren<Camera>(true)) c.enabled = false;
                        foreach (var i in root.GetComponentsInChildren<Interactable>(true))
                        {
                            var t = ((Component)i).transform;
                            var r = t.GetComponentInChildren<MeshRenderer>(true);
                            Log($"{i.GetIl2CppType().Name}|{t.name}|parent={(t.parent != null ? t.parent.name : "-")}|static={(r != null && r.isPartOfStaticBatch)}|mesh={(r != null)}");
                        }
                    }
                }
                catch (Exception e) { failure = e; }
                if (failure != null) Log("scan failed: " + failure.Message);
                var un = SceneManager.UnloadSceneAsync(scene);
                while (un != null && !un.isDone) yield return null;
                yield return Wait(1f);
            }
            Log("== done");
        }

        private static void MeshInfo(string label, Transform t)
        {
            Log($"{label} {PathOf(t)} pos={V(t.position)} euler={V(t.eulerAngles)} scale={V(t.lossyScale)} right={V(t.right)} up={V(t.up)} fwd={V(t.forward)}");
            foreach (var r in t.GetComponentsInChildren<MeshRenderer>(true))
            {
                var mf = r.GetComponent<MeshFilter>();
                var m = mf != null ? mf.sharedMesh : null;
                var rt = r.transform;
                Log($"   r {r.name} static={r.isPartOfStaticBatch} worldC={V(r.bounds.center)} worldSize={V(r.bounds.size)} pos={V(rt.position)} euler={V(rt.eulerAngles)} scale={V(rt.lossyScale)} meshC={(m != null ? V(m.bounds.center) : "-")} meshSize={(m != null ? V(m.bounds.size) : "-")}");
            }
            foreach (var c in t.GetComponentsInChildren<Collider>(true))
                Log($"   c {c.GetIl2CppType().Name} {c.name} trigger={c.isTrigger} worldC={V(c.bounds.center)} size={V(c.bounds.size)} layer={c.gameObject.layer}");
        }

        private static IEnumerator Orbit(string name, Vector3 center, float r)
        {
            for (int i = 0; i < 4; i++)
            {
                float a = i * 90f * Mathf.Deg2Rad;
                yield return Shot(name + "_" + (i * 90).ToString("000"), center + new Vector3(Mathf.Sin(a) * r, r * 0.3f, Mathf.Cos(a) * r), center);
            }
        }

        /// <summary>Geometry of the props that get added controls (flag file containing the word "geo").</summary>
        private static IEnumerator Geometry()
        {
            yield return Wait(32f);
            Exception pf = null;
            try
            {
                var go = Resources.Load<GameObject>("UI/Objectives/ObjectiveController");
                Log("ObjectiveController loaded=" + (go != null));
                if (go != null) DumpRect(go.transform, 0, 5);
            }
            catch (Exception e) { pf = e; }
            if (pf != null) Log("prefab failed: " + pf.Message);

            foreach (var name in new[] { "CH1", "CH2", "CH3" })
            {
                Log("== scene " + name);
                MenuStage.SetSuppress(true, name);
                var op = SceneManager.LoadSceneAsync(name, LoadSceneMode.Additive);
                float giveUp = Time.realtimeSinceStartup + 70f;
                while (!op.isDone && Time.realtimeSinceStartup < giveUp) yield return null;
                MenuStage.SetSuppress(false);
                var scene = SceneManager.GetSceneByName(name);
                try { SceneManager.SetActiveScene(scene); } catch { /* lighting only */ }
                yield return Wait(1f);

                var targets = new List<(string, Vector3, float)>();
                Exception f = null;
                try
                {
                    foreach (var root in scene.GetRootGameObjects())
                    {
                        foreach (var c in root.GetComponentsInChildren<Camera>(true)) c.enabled = false;
                        foreach (var p in root.GetComponentsInChildren<ProjectorController>(true))
                        {
                            MeshInfo("projector", ((Component)p).transform);
                            foreach (var r in ((Component)p).GetComponentsInChildren<MeshRenderer>(true))
                                if (r.name == "Projector") targets.Add((name + "_projector", r.bounds.center, 6f));
                        }
                        int sv = 0;
                        foreach (var st in root.GetComponentsInChildren<SaveStation>(true))
                        {
                            MeshInfo("save", ((Component)st).transform);
                            if (st.m_Interact != null) MeshInfo("   saveInteract", ((Component)st.m_Interact).transform);
                            if (sv++ == 0) targets.Add((name + "_save", ((Component)st).GetComponentInChildren<MeshRenderer>(true).bounds.center, 5f));
                        }
                        foreach (var ra in root.GetComponentsInChildren<RadioEasterEggController>(true))
                        {
                            MeshInfo("radioCtl", ((Component)ra).transform);
                            if (ra.m_Radio != null)
                            {
                                MeshInfo("   radio", ((Component)ra.m_Radio).transform);
                                var rr = ((Component)ra.m_Radio).GetComponentInChildren<MeshRenderer>(true);
                                if (rr != null) targets.Add((name + "_radio", rr.bounds.center, 4f));
                            }
                        }
                        int dn = 0;
                        foreach (var d in root.GetComponentsInChildren<BaseDoorController>(true))
                        {
                            if (dn++ > 1) continue;
                            MeshInfo("door", ((Component)d).transform);
                            if (d.m_Door != null) MeshInfo("   hinge", d.m_Door);
                            Log("   locked=" + d.IsLocked + " unlockedAtStart=" + d.IsUnlockedAtStart);
                        }
                        foreach (var d in root.GetComponentsInChildren<DoorController>(true)) MeshInfo("doorCtl", ((Component)d).transform);
                    }
                }
                catch (Exception e) { f = e; }
                if (f != null) Log("geo failed: " + f);
                // The controls this mod adds, seen from where a player would stand.
                var views = new List<(string, Vector3, Vector3)>();
                Exception vf = null;
                try
                {
                    foreach (var root in scene.GetRootGameObjects())
                    {
                        foreach (var p in root.GetComponentsInChildren<ProjectorController>(true))
                        {
                            MeshRenderer body = null;
                            foreach (var r in ((Component)p).GetComponentsInChildren<MeshRenderer>(true)) if (r.name == "Projector") body = r;
                            if (body == null) continue;
                            var it = root.GetComponentInChildren<Interactable>(true);
                            VRPhysicalButtons.OnProjector(p, true);
                            VRPhysicalButtons.AddToProjector(it, p);
                            var c = body.bounds.center;
                            var rear = body.transform.rotation * (Quaternion.Inverse(Quaternion.Euler(270f, 90f, 0f)) * Vector3.right);
                            views.Add((name + "_view_projector", c + rear * 3.2f + Vector3.up * 1.2f, c));
                        }
                        int n = 0;
                        foreach (var st in root.GetComponentsInChildren<SaveStation>(true))
                        {
                            if (n++ > 0) continue;
                            var t = ((Component)st).transform;
                            VRLevers.BuildSaveLever(t, out _);
                            var body = t.TransformPoint(new Vector3(-0.1f, 4.6f, 0f));
                            views.Add((name + "_view_save_left", t.TransformPoint(new Vector3(2.6f, 5.2f, -3.4f)), body));
                            views.Add((name + "_view_save_side", t.TransformPoint(new Vector3(0.2f, 5.0f, -4.0f)), body));
                        }
                        foreach (var ra in root.GetComponentsInChildren<RadioEasterEggController>(true))
                        {
                            if (ra.m_Radio == null) continue;
                            VRPhysicalButtons.AddToRadio(ra.m_Radio);
                            var t = ((Component)ra.m_Radio).transform;
                            var c = ((Component)ra.m_Radio).GetComponentInChildren<MeshRenderer>(true).bounds.center;
                            views.Add((name + "_view_radio_fwd", c + t.forward * 2.3f + Vector3.up * 0.3f, c));
                            views.Add((name + "_view_radio_back", c - t.forward * 2.3f + Vector3.up * 0.3f, c));
                        }
                    }
                }
                catch (Exception e) { vf = e; }
                if (vf != null) Log("views failed: " + vf);
                foreach (var v in views) yield return Shot(v.Item1, v.Item2, v.Item3);
                var un = SceneManager.UnloadSceneAsync(scene);
                while (un != null && !un.isDone) yield return null;
            }
            Log("== done");
        }

        private static Matrix4x4 EyeProjection(float l, float r, float t, float b, float n, float f)
        {
            var m = new Matrix4x4();
            m.m00 = 2f / (r - l); m.m02 = (r + l) / (r - l);
            m.m11 = 2f / (b - t); m.m12 = (b + t) / (b - t);
            m.m22 = -(f + n) / (f - n); m.m23 = -(2f * f * n) / (f - n); m.m32 = -1f;
            return m;
        }

        private static void SaveRt(RenderTexture rt, string name)
        {
            var prev = RenderTexture.active;
            RenderTexture.active = rt;
            var tex = new Texture2D(rt.width, rt.height, TextureFormat.RGBA32, false);
            tex.ReadPixels(new Rect(0, 0, rt.width, rt.height), 0, 0);
            tex.Apply();
            RenderTexture.active = prev;
            var px = tex.GetPixels32();
            int w = rt.width, h = rt.height;
            var raw = new byte[(w * 3 + 1) * h];
            int o = 0; long sum = 0;
            for (int y = h - 1; y >= 0; y--)
            {
                raw[o++] = 0;
                for (int x = 0; x < w; x++) { var c = px[y * w + x]; raw[o++] = c.r; raw[o++] = c.g; raw[o++] = c.b; sum += c.r + c.g + c.b; }
            }
            WritePng(Path.Combine(Dir, name + ".png"), w, h, raw);
            Log($"image {name}: mean brightness {sum / (double)(w * h * 3):F1}");
            UnityEngine.Object.Destroy(tex);
        }

        /// <summary>Renders the real game camera the way the headset does and compares it with a flat render.</summary>
        private static IEnumerator Lighting()
        {
            yield return Wait(32f);
            Log("colorSpace=" + QualitySettings.activeColorSpace + " quality=" + QualitySettings.GetQualityLevel() + " names=" + string.Join(",", QualitySettings.names));
            int level = QualitySettings.GetQualityLevel();
            for (int i = 0; i < QualitySettings.names.Length; i++)
            {
                QualitySettings.SetQualityLevel(i, false);
                Log($"  level {i} {QualitySettings.names[i]}: pixelLights={QualitySettings.pixelLightCount} shadows={QualitySettings.shadows} dist={QualitySettings.shadowDistance} cascades={QualitySettings.shadowCascades} msaa={QualitySettings.antiAliasing}");
            }
            QualitySettings.SetQualityLevel(level, false);

            MenuStage.SetSuppress(true);
            var op = SceneManager.LoadSceneAsync("CH1", LoadSceneMode.Additive);
            while (!op.isDone) yield return null;
            MenuStage.SetSuppress(false);
            var scene = SceneManager.GetSceneByName("CH1");
            try { SceneManager.SetActiveScene(scene); } catch { /* lighting only */ }
            yield return Wait(1f);

            Log($"ambient mode={RenderSettings.ambientMode} light={RenderSettings.ambientLight} intensity={RenderSettings.ambientIntensity} fog={RenderSettings.fog}");
            Exception f = null;
            try
            {
                int point = 0, spot = 0, dir = 0, on = 0, shadow = 0;
                foreach (var root in scene.GetRootGameObjects())
                {
                    foreach (var c in root.GetComponentsInChildren<Camera>(true)) c.enabled = false;
                    foreach (var l in root.GetComponentsInChildren<Light>(true))
                    {
                        if (l.type == LightType.Point) point++; else if (l.type == LightType.Spot) spot++; else dir++;
                        if (l.isActiveAndEnabled) on++;
                        if (l.shadows != LightShadows.None) shadow++;
                    }
                    foreach (var d in root.GetComponentsInChildren<Minigame_Darts>(true))
                    {
                        MeshInfo("darts", ((Component)d).transform);
                        Log("   max=" + d.m_DartMax + " force=" + d.m_ThrowForce + " dart=" + (d.m_ThrowableDart != null ? d.m_ThrowableDart.name : "null"));
                        if (d.m_ThrowableDart != null) MeshInfo("   dartPrefab", ((Component)d.m_ThrowableDart).transform);
                    }
                }
                Log($"lights: point={point} spot={spot} directional={dir} enabled={on} withShadows={shadow}");
            }
            catch (Exception e) { f = e; }
            if (f != null) Log("light scan failed: " + f);

            Camera cam = null;
            GameCamera gc = null;
            foreach (var g in Resources.FindObjectsOfTypeAll<GameCamera>()) { gc = g; if (((Component)g).gameObject.scene.IsValid()) break; }
            if (gc != null) cam = ((Component)gc).GetComponentInChildren<Camera>(true);
            Log("gameCamera=" + (gc != null) + " camera=" + (cam != null ? cam.name : "null"));
            if (cam == null) { Log("== done"); yield break; }

            Exception ci = null;
            try
            {
                foreach (var c in ((Component)gc).GetComponentsInChildren<Camera>(true))
                    Log($"cam {PathOf(c.transform)} enabled={c.enabled} path={c.renderingPath} actual={c.actualRenderingPath} hdr={c.allowHDR} msaa={c.allowMSAA} depthMode={c.depthTextureMode} clear={c.clearFlags} mask={c.cullingMask} depth={c.depth} near={c.nearClipPlane} far={c.farClipPlane}");
                foreach (var b in cam.GetComponents<MonoBehaviour>()) Log($"   component {b.GetIl2CppType().Name} enabled={b.enabled}");
            }
            catch (Exception e) { ci = e; }
            if (ci != null) Log("camera info failed: " + ci.Message);

            var eye = new Vector3(-34.5f, 5.3f, 4.7f);
            var rot = Quaternion.LookRotation(new Vector3(-40.975f, 4.361f, 1.825f) - eye, Vector3.up);
            cam.enabled = false;
            cam.transform.SetPositionAndRotation(eye, rot);

            const int size = 900;
            var flat = new RenderTexture(1600, 900, 24, RenderTextureFormat.ARGB32);
            cam.ResetProjectionMatrix(); cam.fieldOfView = 70f; cam.aspect = 16f / 9f;
            cam.targetTexture = flat; cam.Render();
            SaveRt(flat, "light_flat");
            yield return null;

            float near = Mathf.Max(0.05f, cam.nearClipPlane), far = cam.farClipPlane;
            foreach (int aa in new[] { 1, 2 })
            {
                var left = new RenderTexture(size, size, 24, RenderTextureFormat.ARGB32, RenderTextureReadWrite.Default) { antiAliasing = aa };
                var right = new RenderTexture(size, size, 24, RenderTextureFormat.ARGB32, RenderTextureReadWrite.Default) { antiAliasing = aa };
                left.Create(); right.Create();
                float ipd = 0.0643f * 3.05f * 0.5f;
                cam.transform.SetPositionAndRotation(eye - rot * Vector3.right * ipd, rot);
                cam.projectionMatrix = EyeProjection(-1.663f, 1.211f, -1.752f, 1.156f, near, far);
                cam.targetTexture = left; cam.Render();
                cam.transform.SetPositionAndRotation(eye + rot * Vector3.right * ipd, rot);
                cam.projectionMatrix = EyeProjection(-1.207f, 1.674f, -1.720f, 1.176f, near, far);
                cam.targetTexture = right; cam.Render();
                SaveRt(left, "light_eye_left_msaa" + aa);
                SaveRt(right, "light_eye_right_msaa" + aa);
                yield return null;
            }
            cam.targetTexture = null;
            cam.ResetProjectionMatrix();
            Log("== done");
        }

        private static void DescribeTree(Transform t, string indent, int depth)
        {
            var sb = new StringBuilder();
            foreach (var c in t.GetComponents<Component>())
            {
                var type = c.GetIl2CppType().Name;
                if (type == "Transform") continue;
                sb.Append(type);
                var r = c.TryCast<Renderer>();
                if (r != null && r.sharedMaterial != null)
                    sb.Append("[" + r.sharedMaterial.name + "/" + (r.sharedMaterial.shader != null ? r.sharedMaterial.shader.name : "?") + " q=" + r.sharedMaterial.renderQueue + " on=" + r.enabled + "]");
                var l = c.TryCast<Light>();
                if (l != null) sb.Append("[" + l.type + " on=" + l.enabled + " i=" + l.intensity + " range=" + l.range + " angle=" + l.spotAngle + " cookie=" + (l.cookie != null ? l.cookie.name : "none") + "]");
                sb.Append(' ');
            }
            Log($"{indent}{t.name} active={t.gameObject.activeSelf} layer={t.gameObject.layer} pos={V(t.position)} : {sb}");
            if (depth <= 0) return;
            for (int i = 0; i < t.childCount; i++) DescribeTree(t.GetChild(i), indent + "  ", depth - 1);
        }

        /// <summary>Front-most surface of a mesh on a grid, so a button can be seated on what is really there.</summary>
        private static void DepthGrid(MeshRenderer r, Vector3 worldFront)
        {
            var mesh = r.GetComponent<MeshFilter>().sharedMesh;
            Log($"mesh {mesh.name} readable={mesh.isReadable} bounds c={V(mesh.bounds.center)} size={V(mesh.bounds.size)} batched={r.isPartOfStaticBatch}");
            var f = r.transform.InverseTransformDirection(worldFront);
            int depthAxis = Mathf.Abs(f.x) > Mathf.Abs(f.y) ? (Mathf.Abs(f.x) > Mathf.Abs(f.z) ? 0 : 2) : (Mathf.Abs(f.y) > Mathf.Abs(f.z) ? 1 : 2);
            var up = r.transform.InverseTransformDirection(Vector3.up);
            int upAxis = -1; float bestUp = 0;
            for (int i = 0; i < 3; i++) if (i != depthAxis && Mathf.Abs(up[i]) > bestUp) { bestUp = Mathf.Abs(up[i]); upAxis = i; }
            int sideAxis = 3 - depthAxis - upAxis;
            Log($"local front={V(f)} depthAxis={depthAxis} upAxis={upAxis} sideAxis={sideAxis} upSign={Mathf.Sign(up[upAxis])}");
            if (!mesh.isReadable) return;
            var managed = new List<Vector3>();
            foreach (var v in mesh.vertices) managed.Add(v);
            var tris = new List<int>();
            foreach (var i in mesh.triangles) tris.Add(i);
            float sign = Mathf.Sign(f[depthAxis]);
            var size = mesh.bounds.size; var centre = mesh.bounds.center;
            for (float vv = 0.45f; vv >= -0.46f; vv -= 0.05f)
            {
                var line = new StringBuilder($"h{vv,6:F2}:");
                for (float uu = -0.45f; uu <= 0.46f; uu += 0.075f)
                {
                    float a = centre[sideAxis] + uu * size[sideAxis], b = centre[upAxis] + vv * size[upAxis] * Mathf.Sign(up[upAxis]);
                    float best = float.MinValue;
                    for (int t = 0; t + 2 < tris.Count; t += 3)
                    {
                        Vector3 p0 = managed[tris[t]], p1 = managed[tris[t + 1]], p2 = managed[tris[t + 2]];
                        float d = (p1[sideAxis] - p0[sideAxis]) * (p2[upAxis] - p0[upAxis]) - (p2[sideAxis] - p0[sideAxis]) * (p1[upAxis] - p0[upAxis]);
                        if (Mathf.Abs(d) < 1e-7f) continue;
                        float w1 = ((a - p0[sideAxis]) * (p2[upAxis] - p0[upAxis]) - (p2[sideAxis] - p0[sideAxis]) * (b - p0[upAxis])) / d;
                        float w2 = ((p1[sideAxis] - p0[sideAxis]) * (b - p0[upAxis]) - (a - p0[sideAxis]) * (p1[upAxis] - p0[upAxis])) / d;
                        if (w1 < 0 || w2 < 0 || w1 + w2 > 1) continue;
                        float depth = sign * (p0[depthAxis] + w1 * (p1[depthAxis] - p0[depthAxis]) + w2 * (p2[depthAxis] - p0[depthAxis]));
                        if (depth > best) best = depth;
                    }
                    line.Append(best == float.MinValue ? "    -- " : $"{best,7:F2}");
                }
                Log(line.ToString());
            }
        }

        private static IEnumerator RoundCheck()
        {
            yield return Wait(32f);
            MenuStage.SetSuppress(true);
            var op = SceneManager.LoadSceneAsync("CH1", LoadSceneMode.Additive);
            while (!op.isDone) yield return null;
            MenuStage.SetSuppress(false);
            yield return Wait(2f);
            var scene = SceneManager.GetSceneByName("CH1");
            try { SceneManager.SetActiveScene(scene); } catch { /* lighting only */ }

            VolumetricLight shaft = null;
            Exception failure = null;
            var jukeboxAt = Vector3.zero;
            try
            {
                int shafts = 0, spots = 0;
                foreach (var root in scene.GetRootGameObjects())
                {
                    foreach (var c in root.GetComponentsInChildren<Camera>(true)) c.enabled = false;
                    foreach (var v in root.GetComponentsInChildren<VolumetricLight>(true))
                    {
                        shafts++;
                        var l = ((Component)v).GetComponent<Light>();
                        if (l != null && l.type == LightType.Spot) spots++;
                        Log($"shaft {PathOf(((Component)v).transform)} on={v.isActiveAndEnabled} type={(l != null ? l.type.ToString() : "?")} angle={(l != null ? l.spotAngle : 0)} range={(l != null ? l.range : 0)}");
                        if (shaft == null && v.isActiveAndEnabled && l != null && l.type == LightType.Spot) shaft = v;
                    }
                    foreach (var c in root.GetComponentsInChildren<Component>(true))
                        if (c.GetIl2CppType().Name == "Projector") Log("unity projector " + PathOf(c.transform));
                    foreach (var pc in root.GetComponentsInChildren<ProjectorController>(true))
                    {
                        Log("== projector controller " + PathOf(((Component)pc).transform));
                        DescribeTree(((Component)pc).transform, "  ", 5);
                        var list = pc.m_EnableGameObjects;
                        for (int i = 0; list != null && i < list.Count; i++)
                            if (list[i] != null) { Log("  enable object " + PathOf(list[i].transform)); DescribeTree(list[i].transform, "    ", 3); }
                    }
                    foreach (var radio in root.GetComponentsInChildren<RadioEasterEggController>(true))
                    {
                        var t = ((Component)radio.m_Radio).transform;
                        Log("== jukebox " + PathOf(t) + " pos=" + V(t.position) + " fwd=" + V(t.forward));
                        DescribeTree(t, "  ", 3);
                        var r = t.GetComponentInChildren<MeshRenderer>(true);
                        jukeboxAt = r.bounds.center;
                        DepthGrid(r, VRPhysicalButtons.RadioFacing * t.forward);
                    }
                    foreach (var v in root.GetComponentsInChildren<CH1PipeValve>(true))
                    {
                        Log("== pipe valve " + PathOf(((Component)v).transform));
                        DescribeTree(((Component)v).transform, "  ", 4);
                        Log("  m_Valve=" + (v.m_Valve != null ? PathOf(((Component)v.m_Valve).transform) + " active=" + v.m_Valve.Active : "null") + " m_EmptyValve=" + (v.m_EmptyValve != null ? PathOf(((Component)v.m_EmptyValve).transform) + " active=" + v.m_EmptyValve.Active : "null"));
                    }
                    foreach (var i in root.GetComponentsInChildren<Interactable>(true))
                    {
                        var n = ((Component)i).name.ToLowerInvariant();
                        if (n.Contains("valve") || n.Contains("pressure") || n.Contains("wheel") || n.Contains("gauge") || n.Contains("crank"))
                            Log($"interactable {i.GetIl2CppType().Name} {PathOf(((Component)i).transform)} active={i.Active} go={((Component)i).gameObject.activeInHierarchy}");
                    }
                }
                Log($"shafts={shafts} spots={spots}");
            }
            catch (Exception e) { failure = e; }
            if (failure != null) Log("scan failed: " + failure);

            if (jukeboxAt != Vector3.zero)
            {
                var facing = Vector3.zero;
                foreach (var root in scene.GetRootGameObjects())
                    foreach (var radio in root.GetComponentsInChildren<RadioEasterEggController>(true))
                        facing = VRPhysicalButtons.RadioFacing * ((Component)radio.m_Radio).transform.forward;
                yield return Shot("jukebox_front", jukeboxAt + facing * 6f + Vector3.up * 0.5f, jukeboxAt);
            }

            Exception ve = null;
            try
            {
                foreach (var root in scene.GetRootGameObjects())
                {
                    foreach (var i in root.GetComponentsInChildren<Interactable>(true))
                    {
                        if (((Component)i).name != "Interactable_Valve") continue;
                        var t = ((Component)i).transform;
                        Log("== theatre valve " + PathOf(t) + " pos=" + V(t.position) + " euler=" + V(t.eulerAngles));
                        DescribeTree(t, "  ", 3);
                        foreach (var c in t.GetComponentsInChildren<Collider>(true)) Log($"  collider {c.name} centre={V(c.bounds.center)} size={V(c.bounds.size)} trigger={c.isTrigger}");
                        foreach (var r in root.GetComponentsInChildren<MeshRenderer>(true))
                        {
                            if ((r.bounds.center - t.position).sqrMagnitude > 49f) continue;
                            var n = r.name.ToLowerInvariant();
                            if (n.Contains("valve") || n.Contains("wheel") || n.Contains("crank") || n.Contains("pipe") || n.Contains("gauge"))
                                Log($"  nearby {PathOf(r.transform)} centre={V(r.bounds.center)} size={V(r.bounds.size)} batched={r.isPartOfStaticBatch} euler={V(r.transform.eulerAngles)}");
                        }
                    }
                    foreach (var radio in root.GetComponentsInChildren<RadioEasterEggController>(true)) VRPhysicalButtons.AddToRadio(radio.m_Radio);
                }
            }
            catch (Exception e) { ve = e; }
            if (ve != null) Log("valve scan failed: " + ve);

            if (jukeboxAt != Vector3.zero)
            {
                var front = Vector3.zero;
                foreach (var root in scene.GetRootGameObjects())
                    foreach (var radio in root.GetComponentsInChildren<RadioEasterEggController>(true))
                        front = VRPhysicalButtons.RadioFacing * ((Component)radio.m_Radio).transform.forward;
                yield return Shot("jukebox_button", jukeboxAt + front * 2.2f + Vector3.up * 0.25f, jukeboxAt);
            }

            BendyVRMod.HarmonyInstance.CreateClassProcessor(typeof(Patches.VolumetricEyeProjectionPatch)).Patch();
            yield return Wait(3f);

            var go = new GameObject("BendyVR_ShaftCam");
            var cam = go.AddComponent<Camera>();
            cam.enabled = false;
            cam.nearClipPlane = 0.1f; cam.farClipPlane = 300f;
            cam.fieldOfView = 90f;
            go.AddComponent<VolumetricLightRenderer>();
            yield return null;

            var views = new[]
            {
                ("projector", new Vector3(-36f, 5.3f, 4f), new Vector3(-60f, 4f, 1.8f)),
                ("theatre", new Vector3(-66f, 4f, 72f), new Vector3(-55.9f, 3.3f, 67.7f)),
            };
            int eyeMsaa = Mathf.ClosestPowerOfTwo(Mathf.Clamp(VRConfig.EyeMsaa.Value, 1, 8));
            Log("eye msaa=" + eyeMsaa + " path=" + cam.actualRenderingPath);
            foreach (var (name, eye, look) in views)
            {
                go.transform.SetPositionAndRotation(eye, Quaternion.LookRotation(look - eye, Vector3.up));
                var plain = new RenderTexture(900, 900, 24, RenderTextureFormat.ARGB32);
                plain.Create();
                cam.targetTexture = plain;
                yield return null;
                cam.ResetProjectionMatrix(); cam.fieldOfView = 100f; cam.aspect = 1f;
                cam.Render();
                SaveRt(plain, "view_" + name + "_flat");

                cam.projectionMatrix = EyeProjection(-1.663f, 1.211f, -1.752f, 1.156f, cam.nearClipPlane, cam.farClipPlane);
                cam.Render();
                SaveRt(plain, "view_" + name + "_lens");

                var msaa = new RenderTexture(900, 900, 24, RenderTextureFormat.ARGB32, RenderTextureReadWrite.Default) { antiAliasing = Mathf.Max(2, eyeMsaa) };
                msaa.Create();
                cam.targetTexture = msaa;
                yield return null;
                cam.projectionMatrix = EyeProjection(-1.663f, 1.211f, -1.752f, 1.156f, cam.nearClipPlane, cam.farClipPlane);
                cam.Render();
                SaveRt(msaa, "view_" + name + "_lens_msaa");
            }
            Log("== done");
        }

        private static void TeleportPlayer(PlayerController player, Vector3 at)
        {
            var cc = player.CharacterController;
            if (cc != null) cc.enabled = false;
            ((Component)player).transform.position = at;
            if (cc != null) cc.enabled = true;
            Physics.SyncTransforms();
        }

        private static string TriggerState(EventTrigger t)
        {
            if (t == null) return "null";
            var c = t.m_Collider;
            return $"active={t.m_IsActive} triggered={t.IsTriggered} go={((Component)t).gameObject.activeInHierarchy} collider={(c != null ? c.GetIl2CppType().Name + " on=" + c.enabled + " isTrigger=" + c.isTrigger + " centre=" + V(c.bounds.center) + " size=" + V(c.bounds.size) + " layer=" + c.gameObject.layer : "null")}";
        }

        private static string LightState(ProjectorController pc)
        {
            var sb = new StringBuilder();
            foreach (var l in ((Component)pc).GetComponentsInChildren<Light>(true))
                sb.Append($"[{l.name} {l.type} active={l.gameObject.activeInHierarchy} on={l.enabled} i={l.intensity:F2}] ");
            return sb.ToString();
        }

        private static double MeanOf(RenderTexture rt)
        {
            var prev = RenderTexture.active;
            RenderTexture resolved = rt;
            if (rt.antiAliasing > 1)
            {
                resolved = RenderTexture.GetTemporary(rt.width, rt.height, 0, rt.format);
                Graphics.Blit(rt, resolved);
            }
            RenderTexture.active = resolved;
            var tex = new Texture2D(rt.width, rt.height, TextureFormat.RGBA32, false);
            tex.ReadPixels(new Rect(0, 0, rt.width, rt.height), 0, 0);
            tex.Apply();
            RenderTexture.active = prev;
            long sum = 0;
            var px = tex.GetPixels32();
            foreach (var c in px) sum += c.r + c.g + c.b;
            UnityEngine.Object.Destroy(tex);
            if (resolved != rt) RenderTexture.ReleaseTemporary(resolved);
            return sum / (double)(px.Length * 3);
        }

        private static void DrawEye(Camera cam, Camera weapon, RenderTexture rt, Vector3 eye, Quaternion rot, Matrix4x4 projection)
        {
            cam.transform.SetPositionAndRotation(eye, rot);
            cam.projectionMatrix = projection;
            cam.targetTexture = rt;
            cam.Render();
            if (weapon == null) { cam.targetTexture = null; return; }
            int mask = weapon.cullingMask;
            weapon.cullingMask = 0;
            weapon.projectionMatrix = projection;
            weapon.targetTexture = rt;
            weapon.Render();
            weapon.targetTexture = null;
            weapon.cullingMask = mask;
        }

        private static int CountLightsOn(Vector3 around, HashSet<string> off)
        {
            int on = 0;
            off.Clear();
            foreach (var l in UnityEngine.Object.FindObjectsOfType<Light>())
            {
                if ((l.transform.position - around).sqrMagnitude > 35f * 35f) continue;
                if (l.enabled) on++; else off.Add(l.name + V(l.transform.position));
            }
            return on;
        }

        private static void ListScreenElements(string when)
        {
            Log("--- screen elements " + when);
            foreach (var canvas in UnityEngine.Object.FindObjectsOfType<Canvas>())
            {
                if (!canvas.isRootCanvas) continue;
                foreach (var g in canvas.GetComponentsInChildren<UnityEngine.UI.Graphic>())
                {
                    if (!g.isActiveAndEnabled || g.color.a <= 0.01f) continue;
                    var r = g.rectTransform.rect;
                    var image = g.TryCast<UnityEngine.UI.Image>();
                    var raw = g.TryCast<UnityEngine.UI.RawImage>();
                    string art = image != null && image.sprite != null ? image.sprite.name : raw != null && raw.texture != null ? raw.texture.name : "-";
                    Log($"  ui {PathOf(g.transform)} {g.GetIl2CppType().Name} art={art} size=({r.width:F0},{r.height:F0}) alpha={g.color.a:F2}");
                }
            }
            var player = GameManager.Instance != null ? GameManager.Instance.Player : null;
            if (player != null)
                foreach (var r in ((Component)player).GetComponentsInChildren<Renderer>())
                    if (r.enabled) Log($"  player renderer {PathOf(r.transform)} {r.GetIl2CppType().Name} material={(r.sharedMaterial != null ? r.sharedMaterial.name : "-")} shader={(r.sharedMaterial != null && r.sharedMaterial.shader != null ? r.sharedMaterial.shader.name : "-")} layer={r.gameObject.layer}");
        }

        /// <summary>The same views before and after the performance settings.</summary>
        private static IEnumerator PerfCheck()
        {
            Application.runInBackground = true;
            yield return Wait(32f);
            SceneManager.LoadSceneAsync("CH1", LoadSceneMode.Single);
            float giveUp = Time.realtimeSinceStartup + 150f;
            while (Time.realtimeSinceStartup < giveUp)
            {
                bool ready = false;
                try { var g = GameManager.Instance; ready = g != null && g.Player != null && g.GameCamera != null && g.GameCamera.Camera != null; } catch { /* still loading */ }
                if (ready) break;
                yield return Wait(1f);
            }
            yield return Wait(8f);
            var gm = GameManager.Instance;
            var gc = gm.GameCamera;
            var cam = gc.Camera;
            var weapon = gc.WeaponCamera;
            BendyVRMod.HarmonyInstance.CreateClassProcessor(typeof(Patches.VolumetricEyeProjectionPatch)).Patch();
            foreach (var g in Resources.FindObjectsOfTypeAll<CH1GeneralController>())
                if (((Component)g).gameObject.scene.IsValid() && g.m_Projector != null) g.m_Projector.TurnOn(true);
            QualitySettings.SetQualityLevel(2, true);
            gc.VolumetricLighting = true;
            gc.AmbientOcclusion = true;
            cam.enabled = false; weapon.enabled = false;
            cam.nearClipPlane = 0.061f;
            var lens = EyeProjection(-1.663f, 1.211f, -1.752f, 1.156f, 0.061f, cam.farClipPlane);
            var before = new RenderTexture(1000, 1000, 24, RenderTextureFormat.ARGB32, RenderTextureReadWrite.Default) { antiAliasing = 2 };
            var after = new RenderTexture(1000, 1000, 24, RenderTextureFormat.ARGB32, RenderTextureReadWrite.Default) { antiAliasing = 1 };
            before.Create(); after.Create();
            var views = new[]
            {
                (new Vector3(-50f, 6f, 9f), new Vector3(-50f, 4f, 1.8f)),
                (new Vector3(58.96f, -5f, 71.98f), new Vector3(46f, -7f, 62f)),
            };
            for (int pass = 0; pass < 2; pass++)
            {
                if (pass == 1)
                {
                    VRRig.ApplyPerformanceSettings(gc);
                    QualitySettings.shadowDistance = 80f;
                    Log("volumetric=" + gc.m_VolumetricLighting.Resolution + " aoDownsampled=" + gc.m_PostProcessingProfileDepth.ambientOcclusion.settings.downsampling);
                    yield return Wait(1f);
                }
                for (int v = 0; v < views.Length; v++)
                {
                    var (eye, look) = views[v];
                    TeleportPlayer(gm.Player, eye - Vector3.up * 4.5f);
                    yield return Wait(1.5f);
                    var target = pass == 0 ? before : after;
                    var rot = Quaternion.LookRotation(look - eye, Vector3.up);
                    DrawEye(cam, weapon, target, eye, rot, lens);
                    yield return null;
                    DrawEye(cam, weapon, target, eye, rot, lens);
                    SaveRt(target, $"perf_{v}_{(pass == 0 ? "before" : "after")}");
                }
            }
            cam.targetTexture = null;
            Log("== done");
        }

        private static IEnumerator LoadTestChapter(string chapter)
        {
            yield return Wait(32f);
            UseTestSlot();
            SceneManager.LoadSceneAsync("CH1", LoadSceneMode.Single);
            float giveUp = Time.realtimeSinceStartup + 150f;
            while (Time.realtimeSinceStartup < giveUp)
            {
                bool ready = false;
                try { var g = GameManager.Instance; ready = g != null && g.Player != null && g.CurrentChapter != null; } catch { /* still loading */ }
                if (ready) break;
                yield return Wait(1f);
            }
            yield return Wait(6f);
            UseTestSlot();
            if (chapter != "CH1")
            {
                GameManager.Instance.CurrentChapter.LoadChapter(chapter);
                yield return Wait(40f);
                UseTestSlot();
            }
        }

        private static string Parts(Transform t)
        {
            var sb = new StringBuilder();
            foreach (var c in t.GetComponents<Component>()) sb.Append(c.GetIl2CppType().Name).Append(' ');
            return sb.ToString();
        }

        private static void Describe(string what, Transform t)
        {
            if (t == null) { Log(what + ": none"); return; }
            Log($"{what}: {PathOf(t)} active={t.gameObject.activeInHierarchy} pos={V(t.position)} layer={t.gameObject.layer} parts={Parts(t)}");
            foreach (var c in t.GetComponentsInChildren<Collider>(true)) Log($"   collider {c.GetIl2CppType().Name} on {c.name} enabled={c.enabled} trigger={c.isTrigger} layer={c.gameObject.layer} {Box(c.bounds)}");
            foreach (var r in t.GetComponentsInChildren<Renderer>(true)) Log($"   renderer {r.name} static={r.isPartOfStaticBatch} enabled={r.enabled} {Box(r.bounds)}");
            foreach (var b in t.GetComponentsInChildren<Rigidbody>(true)) Log($"   body on {b.name} kinematic={b.isKinematic} gravity={b.useGravity} mass={b.mass}");
            foreach (var i in t.GetComponentsInChildren<Interactable>(true)) Log($"   interactable {i.GetIl2CppType().Name} on {i.name} active={i.Active}");
        }

        private static double CentreMean(RenderTexture rt)
        {
            var prev = RenderTexture.active;
            RenderTexture.active = rt;
            var tex = new Texture2D(160, 160, TextureFormat.RGBA32, false);
            tex.ReadPixels(new Rect(rt.width / 2 - 80, rt.height / 2 - 80, 160, 160), 0, 0);
            tex.Apply();
            RenderTexture.active = prev;
            long sum = 0;
            foreach (var c in tex.GetPixels32()) sum += c.r + c.g + c.b;
            UnityEngine.Object.Destroy(tex);
            return sum / (160.0 * 160.0 * 3.0);
        }

        private static string Cameras()
        {
            var sb = new StringBuilder();
            try { foreach (var c in DynamicDecals.validCameras) sb.Append(c != null ? c.name : "null").Append(' '); } catch (Exception e) { sb.Append("? " + e.Message); }
            return sb.ToString();
        }

        /// <summary>The axe's own mark card, a soup can lighting up, and the chapter 1 note on the stage.</summary>
        private static IEnumerator Round29()
        {
            Application.runInBackground = true;
            VRUI.CreateStage();
            yield return LoadTestChapter("CH1");
            try
            {
                foreach (var note in UnityEngine.Object.FindObjectsOfType<CH1IntroModalController>())
                {
                    var c = ((Component)note).GetComponentInParent<Canvas>().rootCanvas;
                    Log($"chapter 1 note on screen: canvas camera={(c.worldCamera != null ? c.worldCamera.name : "-")} layer={c.gameObject.layer}");
                }
            }
            catch (Exception e) { Log("note check failed: " + e.Message); }

            var gm = GameManager.Instance;
            var cam = gm.GameCamera.Camera;
            gm.GameCamera.WeaponCamera.enabled = false;
            cam.enabled = false;
            float n = 0.061f, f = cam.farClipPlane;
            cam.nearClipPlane = n;
            var plain = EyeProjection(-1f, 1f, -1f, 1f, n, f);
            var rt = new RenderTexture(600, 600, 24, RenderTextureFormat.ARGB32);
            rt.Create();
            cam.targetTexture = rt;
            cam.projectionMatrix = plain;

            // ---- the axe's mark, drawn as our own card (the game's decal system never runs for this camera)
            MeleeWeapon axe = null;
            RaycastHit wall = default;
            bool found = false;
            foreach (var w in Resources.FindObjectsOfTypeAll<MeleeWeapon>()) if (((Component)w).gameObject.scene.IsValid()) { axe = w; break; }
            var eye = ((Component)gm.Player).transform.position + Vector3.up * 4.5f;
            for (int a = 0; a < 16 && !found; a++)
                if (Physics.Raycast(eye, Quaternion.Euler(0f, a * 22.5f, 0f) * Vector3.forward, out wall, 12f, ~0, QueryTriggerInteraction.Ignore)) found = true;
            if (found && axe != null)
            {
                var at = wall.point + wall.normal * 2.5f;
                var look = Quaternion.LookRotation(-wall.normal, Vector3.up);
                cam.transform.SetPositionAndRotation(at, look);
                cam.Render();
                SaveRt(rt, "mark_before");
                try
                {
                    axe.OnRaycastHit(wall);
                    VRHitMarks.AddNew(wall);
                    foreach (var d in wall.collider.transform.GetComponentsInChildren<Decal>(false))
                        Log($"mark decal albedo={(d.albedoTex != null ? d.albedoTex.name : "-")} shape={(d.shapeTex != null ? d.shapeTex.name : "-")} colour={d.albedoColor} scale={V(d.transform.lossyScale)} card={(d.transform.Find("BendyVR_HitMark") != null)}");
                }
                catch (Exception e) { Log("mark failed: " + e); }
                yield return null;
                cam.transform.SetPositionAndRotation(at, look);
                cam.Render();
                SaveRt(rt, "mark_card");
            }

            // ---- a soup can lighting up
            CannedSoupEdible soup = null;
            Vector3 view = default;
            foreach (var s in Resources.FindObjectsOfTypeAll<CannedSoupEdible>())
            {
                if (!((Component)s).gameObject.scene.IsValid() || !((Component)s).gameObject.activeInHierarchy) continue;
                var at = ((Component)s).transform.position;
                for (int a = 0; a < 8 && soup == null; a++)
                {
                    var from = at + Quaternion.Euler(0f, a * 45f, 0f) * new Vector3(0f, 0.6f, -1.6f);
                    if (!Physics.Linecast(from, at, ~(1 << 14), QueryTriggerInteraction.Ignore) && !Physics.CheckSphere(from, 0.2f, ~(1 << 14), QueryTriggerInteraction.Ignore)) { soup = s; view = from; }
                }
                if (soup != null) break;
            }
            Log("soup in clear view found=" + (soup != null));
            if (soup != null)
            {
                var sp = ((Component)soup).transform.position;
                cam.transform.SetPositionAndRotation(view, Quaternion.LookRotation(sp - view));
                cam.Render();
                SaveRt(rt, "soup_plain");
                Log($"soup centre brightness plain={CentreMean(rt):F1}");
                bool registered = false;
                try { registered = VRRegularInteractables.TestGlow(soup, true); } catch (Exception e) { Log("glow failed: " + e.Message); }
                Log($"soup registered={registered} highlight on={soup.m_EnableHighlight}");
                yield return Wait(1f);
                cam.transform.SetPositionAndRotation(view, Quaternion.LookRotation(sp - view));
                cam.Render();
                SaveRt(rt, "soup_lit");
                Log($"soup centre brightness lit={CentreMean(rt):F1}");
            }
            Log("== done");
            yield return Wait(2f);
            Application.Quit();
        }

        private static void ListProps(string chapter)
        {
            var groups = new Dictionary<string, int>();
            var examples = new Dictionary<string, Transform>();
            foreach (var t in Resources.FindObjectsOfTypeAll<Transform>())
            {
                if (!t.gameObject.scene.IsValid()) continue;
                string name = t.name.ToLowerInvariant();
                if (name.StartsWith("bendyvr")) continue;
                if (!(name.Contains("toolbox") || name.Contains("tool_box") || name.Contains("mug") || name.Contains("cup") || name.Contains("paper") || name.Contains("trash") || name.Contains("garbage") || name.Contains("bin_") || name.Contains("crumple"))) continue;
                string key = System.Text.RegularExpressions.Regex.Replace(t.name, @"\\s*\\(\\d+\\)$", "");
                groups[key] = groups.TryGetValue(key, out int n) ? n + 1 : 1;
                if (!examples.ContainsKey(key)) examples[key] = t;
            }
            foreach (var kv in groups)
            {
                var t = examples[kv.Key];
                var r = t.GetComponent<MeshRenderer>();
                var c = t.GetComponent<Collider>();
                var i = t.GetComponent<Interactable>();
                Log($"{chapter} prop '{kv.Key}' x{kv.Value} path={PathOf(t)} renderer={(r != null ? (r.isPartOfStaticBatch ? "static" : "moving") + " " + Box(r.bounds) : "none")} collider={(c != null ? c.GetIl2CppType().Name + (c.isTrigger ? " trigger" : "") : "none")} interactable={(i != null ? i.GetIl2CppType().Name : "none")} children={t.childCount} layer={t.gameObject.layer}");
            }
        }

        private static void ListNamed(string chapter, string[] words)
        {
            var groups = new Dictionary<string, Transform>();
            var counts = new Dictionary<string, int>();
            foreach (var t in Resources.FindObjectsOfTypeAll<Transform>())
            {
                if (!t.gameObject.scene.IsValid()) continue;
                string n = t.name.ToLowerInvariant();
                bool hit = false;
                foreach (var w in words) if (n.Contains(w)) { hit = true; break; }
                if (!hit) continue;
                string key = System.Text.RegularExpressions.Regex.Replace(t.name, @"\\s*\\(\\d+\\)$", "");
                counts[key] = counts.TryGetValue(key, out int c) ? c + 1 : 1;
                if (!groups.ContainsKey(key)) groups[key] = t;
            }
            foreach (var kv in groups)
            {
                var t = kv.Value;
                var r = t.GetComponent<MeshRenderer>();
                Log($"{chapter} '{kv.Key}' x{counts[kv.Key]} path={PathOf(t)} renderer={(r != null ? (r.isPartOfStaticBatch ? "static" : "moving") + " " + Box(r.bounds) : "none")} collider={(t.GetComponent<Collider>() != null ? t.GetComponent<Collider>().GetIl2CppType().Name : "none")} parts={Parts(t)} children={t.childCount}");
            }
        }

        /// <summary>Chapter 3: new grabbables, the closet by hand, the safehouse lever, the toolbox, the flashlight, Boris.</summary>
        private static IEnumerator Round41()
        {
            Application.runInBackground = true;
            yield return LoadTestChapter("CH3");
            yield return Wait(4f);
            for (int i = 0; i < SceneManager.sceneCount; i++) VRRegularInteractables.RegisterSceneProps(SceneManager.GetSceneAt(i));
            VRChapter3.OnSceneLoaded();
            PlayerController player = GameManager.Instance.Player;
            try
            {
                var counts = new Dictionary<string, int>();
                foreach (var t in Resources.FindObjectsOfTypeAll<Transform>())
                {
                    if (!t.gameObject.scene.IsValid() || !VRRegularInteractables.IsRegistered(t)) continue;
                    foreach (var w in new[] { "Spoon", "EmptySoupPot", "Boris_Doll", "Inkwell", "TinCup" })
                        if (t.name.Contains(w)) counts[w] = counts.TryGetValue(w, out int c) ? c + 1 : 1;
                }
                foreach (var kv in counts) Log($"grabbable {kv.Key}: {kv.Value}");
                foreach (var t in Resources.FindObjectsOfTypeAll<Transform>())
                    if (t.gameObject.scene.IsValid() && t.name.StartsWith("Prop_Spoon") && VRRegularInteractables.IsRegistered(t)) { Log("spoon shape: " + VRRegularInteractables.Shape(t)); break; }
                Log(VRChapter3.DebugState);

                CH3SafehouseController sc = null;
                foreach (var c in Resources.FindObjectsOfTypeAll<CH3SafehouseController>()) if (((Component)c).gameObject.scene.IsValid()) sc = c;
                var panel = sc.m_SafehouseLever.m_Panel;
                Log($"safehouse panel is a lever={VRLevers.IsLever(panel)} placed={VRItemDock.WasPlaced(panel)}");
                var tb = sc.m_Toolbox;
                var b = new Bounds(); bool any = false;
                foreach (var r in ((Component)tb).GetComponentsInChildren<Renderer>(true)) { if (!any) { b = r.bounds; any = true; } else b.Encapsulate(r.bounds); }
                Log($"inside the shut toolbox: middle={VRHingedLids.InsideShutTrunk(b.center)} beside it={VRHingedLids.InsideShutTrunk(b.center + Vector3.right * (b.extents.x + 1f))} lid registered={VRHingedLids.IsLid(tb)}");

                foreach (var f in Resources.FindObjectsOfTypeAll<CH3Flashlight>())
                    if (((Component)f).gameObject.scene.IsValid()) { f.Equip(); break; }
                Log("flashlight recognised once equipped=" + VRFlashlight.DebugFind() + ", the right hand still free for others=" + !VRWeapon.BlocksHand(Hand.Right));
            }
            catch (Exception e) { Log("checks failed: " + e); }

            LittleMiracleStationController st = null;
            try
            {
                float best = float.MaxValue;
                var pp = ((Component)player).transform.position;
                foreach (var c in Resources.FindObjectsOfTypeAll<LittleMiracleStationController>())
                {
                    if (!((Component)c).gameObject.scene.IsValid() || !((Component)c).gameObject.activeInHierarchy) continue;
                    float d = Vector3.Distance(((Component)c).transform.position, pp);
                    if (d < best) { best = d; st = c; }
                }
                Log($"closet door is a hand-opened door={VRHingedLids.IsLid(st.m_DoorInteractable)}");
                ((Component)player).transform.position = st.m_ExitPosition.position;
            }
            catch (Exception e) { Log("closet failed: " + e); }
            if (st != null)
            {
                yield return Wait(1f);
                try { VRClosets.DebugEnter(st); } catch (Exception e) { Log("enter failed: " + e); }
                for (int i = 0; i < 8; i++)
                {
                    yield return Wait(0.4f);
                    try { VRClosets.Update(); Log($"  in t={(i + 1) * 0.4f:F1} hiding={st.isHiding} {VRClosets.DebugState} door={V(st.m_Door.localEulerAngles)}"); } catch { /* gone */ }
                }
                try { VRClosets.DebugExit(st); } catch (Exception e) { Log("exit failed: " + e); }
                for (int i = 0; i < 8; i++)
                {
                    yield return Wait(0.4f);
                    try { VRClosets.Update(); Log($"  out t={(i + 1) * 0.4f:F1} hiding={st.isHiding} {VRClosets.DebugState} door={V(st.m_Door.localEulerAngles)} moveLocked={player.isMoveLocked}"); } catch { /* gone */ }
                }
            }
            Log("== done");
            yield return Wait(2f);
            Application.Quit();
        }

        /// <summary>Round 42: names of the books, plunger, laundry, buckets, bones, bowls, trains and stall doors.</summary>
        private static IEnumerator Survey42()
        {
            Application.runInBackground = true;
            bool early = DevFlag("ch12");
            var chapters = early ? new[] { "CH1", "CH2" } : new[] { "CH3", "CH4", "CH5" };
            yield return LoadTestChapter(chapters[0]);
            yield return Wait(4f);
            foreach (var ch in chapters)
            {
                if (ch != chapters[0])
                {
                    try { GameManager.Instance.CurrentChapter.LoadChapter(ch); } catch (Exception e) { Log("load failed " + e.Message); }
                    yield return Wait(45f);
                    UseTestSlot();
                }
                try
                {
                    for (int i = 0; i < SceneManager.sceneCount; i++) VRRegularInteractables.RegisterSceneProps(SceneManager.GetSceneAt(i));
                    var player = ((Component)GameManager.Instance.Player).transform.position;
                    Log($"=== {ch} player at {V(player)}");
                    var words = new[] { "bucket", "pail", "paint", "can_", "book", "plunger", "laundry", "cloth", "towel", "shirt", "sheet", "linen", "fold", "hang", "bucket", "bone", "skull", "rib", "bowl", "train", "toy", "stall", "toilet", "pant", "sock", "sweater", "basket", "rag", "fabric", "overall", "dress" };
                    var names = new Dictionary<string, int>();
                    var where = new Dictionary<string, Transform>();
                    var near = new Dictionary<string, float>();
                    foreach (var r in Resources.FindObjectsOfTypeAll<Renderer>())
                    {
                        if (!r.gameObject.scene.IsValid()) continue;
                        var t = r.transform;
                        var host = t;
                        for (var u = t; u != null; u = u.parent) if (u.name.StartsWith("Prop")) { host = u; break; }
                        string n = host.name.ToLowerInvariant() + "|" + t.name.ToLowerInvariant();
                        bool hit = false;
                        foreach (var w in words) if (n.Contains(w)) { hit = true; break; }
                        if (!hit) continue;
                        string key = System.Text.RegularExpressions.Regex.Replace(host.name, @"\s*\(\d+\)$", "") + (host != t ? " > " + System.Text.RegularExpressions.Regex.Replace(t.name, @"\s*\(\d+\)$", "") : "");
                        float d = Vector3.Distance(t.position, player);
                        names[key] = names.TryGetValue(key, out int c) ? c + 1 : 1;
                        if (!where.ContainsKey(key) || d < near[key]) { where[key] = host; near[key] = d; }
                    }
                    foreach (var kv in names)
                    {
                        var t = where[kv.Key];
                        var r = t.GetComponentInChildren<Renderer>(true);
                        var col = t.GetComponentInChildren<Collider>(true);
                        Log($"prop '{kv.Key}' x{kv.Value} {PathOf(t)} {(r != null ? Box(r.bounds) + " static=" + r.isPartOfStaticBatch + " type=" + r.GetIl2CppType().Name : "")} collider={(col != null ? col.GetIl2CppType().Name + (col.isTrigger ? "(trigger)" : "") + " layer " + col.gameObject.layer : "none")} interactable={(t.GetComponentInChildren<Interactable>(true) != null)} registered={VRRegularInteractables.IsRegistered(t)} parentScripts={ScriptsOn(t.parent)} nearest={near[kv.Key]:F0}");
                    }
                    int shown = 0;
                    foreach (var t in Resources.FindObjectsOfTypeAll<Transform>())
                    {
                        if (!t.gameObject.scene.IsValid() || !t.name.Contains("Stall") || shown >= 4) continue;
                        shown++;
                        Describe("stall " + ch, t);
                        Log("   parent scripts=" + ScriptsOn(t.parent) + " own=" + Parts(t) + " door collider known=" + (t.GetComponentInChildren<Collider>(true) != null && VRDoors.IsDoorCollider(t.GetComponentInChildren<Collider>(true))));
                    }
                }
                catch (Exception e) { Log("survey failed: " + e); }
            }
            Log("== done");
            yield return Wait(2f);
            Application.Quit();
        }

        /// <summary>Round 42: new props, stall doors, the rattle, the toolbox, held props bumping, the flashlight, closets.</summary>
        private static IEnumerator Round42()
        {
            Application.runInBackground = true;
            yield return LoadTestChapter("CH3");
            yield return Wait(4f);
            for (int i = 0; i < SceneManager.sceneCount; i++) VRRegularInteractables.RegisterSceneProps(SceneManager.GetSceneAt(i));
            VRChapter3.OnSceneLoaded();
            PlayerController player = GameManager.Instance.Player;
            var hand = new GameObject("TestHand").transform;
            var head = new GameObject("TestHead").transform;
            VRRig.LeftHand = hand; VRRig.RightHand = hand; VRRig.Head = head;
            head.position = ((Component)player).transform.position + Vector3.up * 5f;
            CH3SafehouseController sc = null;
            try
            {
                var counts = new Dictionary<string, int>();
                var notCounts = new Dictionary<string, int>();
                foreach (var t in Resources.FindObjectsOfTypeAll<Transform>())
                {
                    if (!t.gameObject.scene.IsValid()) continue;
                    foreach (var w in new[] { "Book_0", "FoldedCloth", "ClothLine", "Plunger_Static", "SoupBowl", "OfferingBowl", "ToyTrain", "Bone", "PaintCan", "Model_Bowl" })
                    {
                        if (!t.name.Contains(w)) continue;
                        var d = VRRegularInteractables.IsRegistered(t) ? counts : notCounts;
                        d[w] = d.TryGetValue(w, out int c) ? c + 1 : 1;
                    }
                }
                foreach (var kv in counts) Log($"grabbable {kv.Key}: {kv.Value}");
                foreach (var kv in notCounts) Log($"  named {kv.Key} but not grabbable: {kv.Value}");
                foreach (var t in Resources.FindObjectsOfTypeAll<Transform>())
                    if (t.gameObject.scene.IsValid() && t.name.StartsWith("Prop_Bone") && PathOf(t).Contains("BoneAchievement")) Log($"Boris's bone grabbable as scenery={VRRegularInteractables.IsRegistered(t)}");

                foreach (var c in Resources.FindObjectsOfTypeAll<CH3SafehouseController>()) if (((Component)c).gameObject.scene.IsValid()) sc = c;
                var stall = sc.m_LockedStall;
                Log($"doors {VRDoors.Count}; locked stall is a hand door={VRDoors.IsDoorPart(stall.m_DoorInteractable)} locked={stall.IsLocked}");
                foreach (var cd in Resources.FindObjectsOfTypeAll<CustomDoorController>())
                    if (((Component)cd).gameObject.scene.IsValid()) Log($"  custom door {PathOf(((Component)cd).transform).Replace("[ENVIRONMENT]/[SECTIONS]/", "")} hand door={VRDoors.IsDoorPart(cd.m_DoorInteractable)} locked={cd.IsLocked}");
            }
            catch (Exception e) { Log("props/doors failed: " + e); }

            // The locked stall rattles on the first grab and again on a later one.
            if (sc != null)
            {
                try { Log("rattle 1: " + VRDoors.DebugRattle(sc.m_LockedStall.m_DoorInteractable)); } catch (Exception e) { Log("rattle failed: " + e.Message); }
                yield return Wait(4f);
                try { Log("rattle 2: " + VRDoors.DebugRattle(sc.m_LockedStall.m_DoorInteractable)); } catch (Exception e) { Log("rattle failed: " + e.Message); }
                yield return Wait(0.3f);
                try { Log("rattle 3 while still rattling: " + VRDoors.DebugRattle(sc.m_LockedStall.m_DoorInteractable)); } catch (Exception e) { Log("rattle failed: " + e.Message); }
            }

            // The toolbox stays open until the handle is taken.
            if (sc != null)
            {
                try
                {
                    var handle = sc.m_SafehouseLever.m_Handle;
                    Log($"toolbox before: {VRHingedLids.DebugLid(sc.m_Toolbox)} handle shown={((Component)handle).gameObject.activeInHierarchy} usable={handle.Active}");
                    ((Component)handle).gameObject.SetActive(true); // as it is once the lever quest has begun
                    VRHingedLids.DebugOpenByHand(sc.m_Toolbox);
                    Log($"toolbox lifted by hand: {VRHingedLids.DebugLid(sc.m_Toolbox)} handle shown={((Component)handle).gameObject.activeInHierarchy} usable={handle.Active}");
                    ((Component)handle).gameObject.SetActive(false);
                    Log($"toolbox once the handle is taken: {VRHingedLids.DebugLid(sc.m_Toolbox)}");
                    ((Component)handle).gameObject.SetActive(true);
                }
                catch (Exception e) { Log("toolbox failed: " + e); }
            }

            if (DevFlag("lightonly")) goto Light;
            // A held book pressed into another one pushes it rather than passing through it.
            Transform a = null, b = null;
            try
            {
                var books = new List<Transform>();
                foreach (var t in Resources.FindObjectsOfTypeAll<Transform>())
                    if (t.gameObject.scene.IsValid() && t.gameObject.activeInHierarchy && t.name.StartsWith("Prop_Book_0") && VRRegularInteractables.IsRegistered(t)) books.Add(t);
                float best = float.MaxValue;
                for (int i = 0; i < books.Count; i++)
                    for (int j = i + 1; j < books.Count; j++)
                    {
                        float d = Vector3.Distance(books[i].position, books[j].position);
                        if (d > 2f && d < best) { best = d; a = books[i]; b = books[j]; }
                    }
                Log($"books {books.Count}; testing two {best:F1} apart");
            }
            catch (Exception e) { Log("books failed: " + e.Message); }
            if (a != null)
            {
                var ca = a.GetComponentInChildren<Collider>().bounds.center;
                var cb = b.GetComponentInChildren<Collider>().bounds.center;
                hand.position = ca; hand.rotation = Quaternion.identity;
                bool held = false;
                try { held = VRRegularInteractables.DebugGrab(a); } catch (Exception e) { Log("grab failed " + e.Message); }
                Log("held=" + held);
                for (int f = 0; f < 90 && held; f++)
                {
                    yield return null;
                    hand.position = Vector3.Lerp(ca, cb, Mathf.Min(1f, f / 60f));
                    try { VRRegularInteractables.DebugFollow(); } catch (Exception e) { Log("follow failed " + e.Message); break; }
                }
                try
                {
                    var na = a.GetComponentInChildren<Collider>().bounds;
                    var nb = b.GetComponentInChildren<Collider>().bounds;
                    Log($"after pressing one into the other: held book {Vector3.Distance(na.center, cb):F2} from where the other was, other moved {Vector3.Distance(nb.center, cb):F2}, overlapping={na.Intersects(nb) && Vector3.Distance(na.center, nb.center) < 0.3f}");
                    VRRegularInteractables.DebugRelease();
                }
                catch (Exception e) { Log("after failed " + e.Message); }
            }

            Light:
            // The flashlight: picked up where it lies, hidden on the back, thrown and back again.
            Log($"flashlights to pick up {VRFlashlight.DebugPickups}");
            CH3Flashlight fl = null;
            foreach (var f in Resources.FindObjectsOfTypeAll<CH3Flashlight>()) if (((Component)f).gameObject.scene.IsValid()) fl = f;
            try { Log($"flashlight {PathOf(((Component)fl).transform)} active={((Component)fl).gameObject.activeInHierarchy} interaction on={fl.m_Interaction.Active} interaction at {PathOf(((Component)fl.m_Interaction).transform)}"); } catch (Exception e) { Log("flashlight look failed " + e.Message); }
            try { fl.Activate(); } catch (Exception e) { Log("activate failed " + e.Message); } // as the story does when you reach it
            bool picked = false;
            try { picked = VRFlashlight.DebugPickUp(); } catch (Exception e) { Log("pickup failed " + e.Message); }
            for (int i = 0; i < 6; i++)
            {
                yield return Wait(0.5f);
                try { var w = player.WeaponGameObject; Log($"  after pickup t={(i + 1) * 0.5f:F1} weapon={(w != null ? w.name : "none")} interaction on={fl.m_Interaction.Active}"); } catch { }
            }
            if (picked)
            {
                bool found = false;
                try { found = VRFlashlight.DebugFind(); Log($"equipped after the grip={found} {VRFlashlight.DebugState}"); } catch (Exception e) { Log("find failed " + e); }
                if (found)
                {
                    try { VRFlashlight.DebugThrow(head.forward * 20f + Vector3.up * 5f); } catch (Exception e) { Log("throw failed " + e.Message); }
                    for (int f = 0; f < 240; f++)
                    {
                        try { VRFlashlight.DebugStep(1f / 60f); } catch (Exception e) { Log("step failed " + e.Message); break; }
                        if (f == 10 || f == 60 || f == 239) Log($"  thrown frame {f}: {VRFlashlight.DebugState}");
                    }
                }
            }

            // Closets: shut, open, and stepping inside.
            LittleMiracleStationController st = null;
            try
            {
                float best = float.MaxValue;
                var pp = ((Component)player).transform.position;
                foreach (var c in Resources.FindObjectsOfTypeAll<LittleMiracleStationController>())
                {
                    if (!((Component)c).gameObject.scene.IsValid() || !((Component)c).gameObject.activeInHierarchy) continue;
                    float d = Vector3.Distance(((Component)c).transform.position, pp);
                    if (d < best) { best = d; st = c; }
                }
                Log($"closet hide-to-exit {Vector3.Distance(st.m_HidePosition.position, st.m_ExitPosition.position):F2}; door shut angle={VRHingedLids.LidAngle(st.m_DoorInteractable):F0}");
                var closed = st.m_Door.localRotation;
                st.m_Door.localRotation = closed * Quaternion.AngleAxis(60f, Vector3.up);
                Log($"door swung 60 reads {VRHingedLids.LidAngle(st.m_DoorInteractable):F0}");
                st.m_Door.localRotation = closed;
                ((Component)player).transform.position = st.m_ExitPosition.position;
                head.position = st.m_ExitPosition.position + Vector3.up * 5f;
                Log($"standing outside counts as inside={VRClosets.DebugInside(st)}");
                head.position = Vector3.Lerp(st.m_ExitPosition.position, st.m_HidePosition.position, 0.85f) + Vector3.up * 5f;
                Log($"leaning the head in counts as inside={VRClosets.DebugInside(st)}");
                head.position = st.m_ExitPosition.position + Vector3.up * 5f;
            }
            catch (Exception e) { Log("closet failed: " + e); }
            if (st != null)
            {
                yield return Wait(1f);
                try { VRClosets.DebugEnter(st); } catch (Exception e) { Log("enter failed: " + e); }
                for (int i = 0; i < 6; i++)
                {
                    yield return Wait(0.5f);
                    try { VRClosets.DebugTick(); Log($"  in t={(i + 1) * 0.5f:F1} hiding={st.isHiding} {VRClosets.DebugState}"); } catch { /* gone */ }
                }
                try { VRClosets.DebugExit(st); } catch (Exception e) { Log("exit failed: " + e); }
                for (int i = 0; i < 6; i++)
                {
                    yield return Wait(0.5f);
                    try { VRClosets.DebugTick(); Log($"  out t={(i + 1) * 0.5f:F1} hiding={st.isHiding} {VRClosets.DebugState} door angle={VRHingedLids.LidAngle(st.m_DoorInteractable):F0}"); } catch { /* gone */ }
                }
            }
            Log("== done");
            yield return Wait(2f);
            Application.Quit();
        }

        /// <summary>Round 43: outlines on moved props, props going back to rest, the shrine bowl, the wheel plushies, stall doors, walking into closets.</summary>
        private static IEnumerator Round43()
        {
            Application.runInBackground = true;
            yield return LoadTestChapter("CH3");
            yield return Wait(4f);
            for (int i = 0; i < SceneManager.sceneCount; i++) VRRegularInteractables.RegisterSceneProps(SceneManager.GetSceneAt(i));
            VRChapter3.OnSceneLoaded();
            PlayerController player = GameManager.Instance.Player;
            var hand = new GameObject("TestHand").transform;
            var head = new GameObject("TestHead").transform;
            VRRig.LeftHand = hand; VRRig.RightHand = hand; VRRig.Head = head;
            head.position = ((Component)player).transform.position + Vector3.up * 5f;
            float ws = VRRig.WorldScale;

            // The shrine bowl.
            try
            {
                foreach (var t in Resources.FindObjectsOfTypeAll<Transform>())
                    if (t.gameObject.scene.IsValid() && t.name.StartsWith("Prop_OfferingBowl"))
                    {
                        string near = "";
                        foreach (var c in Physics.OverlapSphere(t.position, 1.5f)) if (c != null) near += c.name + ",";
                        Log($"offering bowl {PathOf(t)} grabbable={VRRegularInteractables.IsRegistered(t)} near: {near}");
                    }
            }
            catch (Exception e) { Log("bowl failed: " + e.Message); }

            // Outlines: lit after the prop has been moved, and lit before.
            var books = new List<Transform>();
            try
            {
                foreach (var t in Resources.FindObjectsOfTypeAll<Transform>())
                    if (t.gameObject.scene.IsValid() && t.gameObject.activeInHierarchy && VRRegularInteractables.IsRegistered(t)
                        && (t.name.StartsWith("Prop_Book_0") || t.name.StartsWith("Prop_FoldedCloth") || t.name.StartsWith("Prop_SoupBowl") || t.name.StartsWith("Prop_ToyTrain") || t.name.StartsWith("Prop_PaintCan")))
                        books.Add(t);
                Log($"props to try {books.Count}");
            }
            catch (Exception e) { Log("props failed: " + e.Message); }
            var tried = new List<Transform>();
            for (int k = 0; k < books.Count && tried.Count < 8; k++)
            {
                var t = books[k];
                bool firstLit = tried.Count % 2 == 0;
                try
                {
                    if (firstLit) Log($"  {t.name} lit where it lies: {VRRegularInteractables.DebugOutline(t)}");
                    VRRegularInteractables.DebugMakePhysical(t);
                    t.position += new Vector3(1.5f, 2f, 0.7f);
                    t.rotation = Quaternion.Euler(30f, 70f, 10f) * t.rotation;
                    Physics.SyncTransforms();
                    Log($"  {t.name} {(firstLit ? "lit before, then moved" : "moved, then lit first")}: {VRRegularInteractables.DebugOutline(t)}");
                    tried.Add(t);
                }
                catch (Exception e) { Log($"  {t.name} outline failed: {e.Message}"); }
            }

            // The wheel plushies.
            CH3ToyMachine machine = null;
            try
            {
                foreach (var m in Resources.FindObjectsOfTypeAll<CH3ToyMachine>()) if (((Component)m).gameObject.scene.IsValid()) machine = m;
                Log($"toy machine found={machine != null} plushies taken by hand={VRRegularInteractables.DebugTakenCount()}");
                // What is grabbable around the machine, and what stands on it.
                var mp = ((Component)machine).transform.position;
                if (machine.m_WheelLeft != null) mp = machine.m_WheelLeft.position;
                var rs = new List<Renderer>();
                foreach (var r in Resources.FindObjectsOfTypeAll<Renderer>())
                    if (r.gameObject.scene.IsValid() && r.enabled && r.gameObject.activeInHierarchy && Vector3.Distance(r.bounds.center, mp) < 60f) rs.Add(r);
                foreach (var t in Resources.FindObjectsOfTypeAll<Transform>())
                {
                    if (!t.gameObject.scene.IsValid() || !VRRegularInteractables.IsRegistered(t) || Vector3.Distance(t.position, mp) > 60f) continue;
                    var own = t.GetComponentInChildren<Renderer>();
                    if (own == null) continue;
                    var b = own.bounds;
                    string on = "";
                    foreach (var r in rs)
                    {
                        if (r.transform.IsChildOf(t)) continue;
                        var rb = r.bounds;
                        if (rb.min.y < b.max.y - 0.3f || rb.min.y > b.max.y + 0.3f) continue;
                        Log($"    {r.name} bottom {rb.min.y - b.min.y:F2} above the prop's bottom, prop height {b.size.y:F2}, top {rb.max.y - b.max.y:F2} above its top");
                        var d = rb.center - b.center; d.y = 0;
                        if (d.magnitude > Mathf.Max(b.extents.x, b.extents.z)) continue;
                        on += r.name + ",";
                    }
                    if (on.Length == 0) continue;
                    Log($"  near the machine: {t.name} {PathOf(t)} {Vector3.Distance(t.position, mp):F0} away; on it: {on}");
                }
            }
            catch (Exception e) { Log("machine failed: " + e.Message); }
            if (machine != null)
            {
                Interactable toy = null;
                try
                {
                    foreach (var sp in machine.m_SpinnersLeft) if (sp != null && sp.Toys != null && sp.Toys.Count > 0) { toy = sp.Toys[0]; break; }
                    if (toy != null)
                    {
                        Log($"plush '{toy.name}' active={toy.Active} shown={((Component)toy).gameObject.activeInHierarchy} {Parts(((Component)toy).transform)} found before={machine.m_ToysFound}");
                        if (!((Component)toy).gameObject.activeInHierarchy)
                        {
                            for (var u = ((Component)toy).transform; u != null; u = u.parent) if (!u.gameObject.activeSelf) u.gameObject.SetActive(true);
                        }
                        try { machine.Activate(false); } catch (Exception e) { Log("activate failed " + e.Message); }
                        Log($"machine started; plush active={toy.Active}");
                        if (!toy.Active) toy.SetActive(true);
                        hand.position = ((Component)toy).transform.position;
                        Log("take: " + VRRegularInteractables.DebugTake(toy));
                    }
                }
                catch (Exception e) { Log("take failed: " + e); }
                yield return Wait(1.5f);
                try
                {
                    {
                        bool gone = false;
                        try { gone = toy == null || !((Component)toy).gameObject.activeInHierarchy; } catch { gone = true; }
                        int left = 0; foreach (var sp in machine.m_SpinnersLeft) if (sp != null && sp.Toys != null) left += sp.Toys.Count;
                        Log($"after: original gone={gone} toys still jamming left={left} found={machine.m_ToysFound}");
                    }
                    VRRegularInteractables.DebugRelease();
                }
                catch (Exception e) { Log("after take failed: " + e); }
            }

            // Stall doors: opened by hand, the door stays where the hand has it.
            CH3SafehouseController sc = null;
            foreach (var c in Resources.FindObjectsOfTypeAll<CH3SafehouseController>()) if (((Component)c).gameObject.scene.IsValid()) sc = c;
            CustomDoorController stall = null;
            foreach (var cd in Resources.FindObjectsOfTypeAll<CustomDoorController>())
                if (((Component)cd).gameObject.scene.IsValid() && ((Component)cd).name == "BathroomDoorController") stall = cd;
            if (stall != null)
            {
                float at = float.NaN;
                try { at = VRDoors.DebugFirstOpen(stall.m_DoorInteractable, 20f); } catch (Exception e) { Log("stall failed " + e); }
                Log($"stall opened by hand at {at:F0}, game thinks open={stall.IsOpen}");
                yield return Wait(1.5f);
                try { Log($"stall 1.5 s later at {VRDoors.DebugAngle(stall.m_DoorInteractable):F0} (should not have swung by itself)"); } catch (Exception e) { Log("stall angle failed " + e.Message); }
            }
            else Log("no bathroom stall door found");

            // Closets: pushing the stick into an open closet from its doorway.
            try
            {
                LittleMiracleStationController st = null;
                float best = float.MaxValue;
                var pp = ((Component)player).transform.position;
                foreach (var c in Resources.FindObjectsOfTypeAll<LittleMiracleStationController>())
                {
                    if (!((Component)c).gameObject.scene.IsValid() || !((Component)c).gameObject.activeInHierarchy) continue;
                    float d = Vector3.Distance(((Component)c).transform.position, pp);
                    if (d < best) { best = d; st = c; }
                }
                var hide = st.m_HidePosition.position; var exit = st.m_ExitPosition.position;
                var inward = hide - exit; inward.y = 0f; inward.Normalize();
                var cc = ((Component)player).GetComponent<CharacterController>();
                if (cc != null) cc.enabled = false;
                ((Component)player).transform.position = exit;
                Log($"at the doorway pushing in={VRClosets.DebugWalkingIn(st, inward)}, pushing out={VRClosets.DebugWalkingIn(st, -inward)}, sideways={VRClosets.DebugWalkingIn(st, new Vector3(inward.z, 0, -inward.x))}");
                ((Component)player).transform.position = exit - inward * (0.4f * ws);
                Log($"a step in front pushing in={VRClosets.DebugWalkingIn(st, inward)}");
                ((Component)player).transform.position = exit - inward * (1.5f * ws);
                Log($"across the room pushing in={VRClosets.DebugWalkingIn(st, inward)}");
                ((Component)player).transform.position = pp;
                if (cc != null) cc.enabled = true;
            }
            catch (Exception e) { Log("closet failed: " + e); }

            Log("== done");
            yield return Wait(2f);
            Application.Quit();
        }

        private static IEnumerator FrameCost(string what)
        {
            yield return null;
            float total = 0f, worst = 0f; int n = 0;
            for (int f = 0; f < 180; f++)
            {
                yield return null;
                float dt = Time.unscaledDeltaTime;
                total += dt; n++; if (dt > worst) worst = dt;
            }
            int visuals = 0, slots = 0, bodies = 0, awake = 0;
            foreach (var r in Resources.FindObjectsOfTypeAll<MeshRenderer>())
                if (r.gameObject.scene.IsValid() && r.name == "BendyVR_MovableVisual" && r.enabled && r.gameObject.activeInHierarchy) { visuals++; slots += r.sharedMaterials.Length; }
            foreach (var rb in Resources.FindObjectsOfTypeAll<Rigidbody>())
                if (rb.gameObject.scene.IsValid() && rb.gameObject.layer == VRRegularInteractables.Layer) { bodies++; if (!rb.isKinematic && !rb.IsSleeping()) awake++; }
            Log($"{what}: {total / n * 1000f:F2} ms a frame (worst {worst * 1000f:F1}); moved-prop copies {visuals} drawing {slots} pieces; bodies {bodies}, awake {awake}");
        }

        /// <summary>Round 44: what touching a lot of props costs each frame, and where.</summary>
        private static IEnumerator Round44()
        {
            Application.runInBackground = true;
            QualitySettings.vSyncCount = 0;
            Application.targetFrameRate = 1000;
            yield return LoadTestChapter("CH3");
            yield return Wait(4f);
            for (int i = 0; i < SceneManager.sceneCount; i++) VRRegularInteractables.RegisterSceneProps(SceneManager.GetSceneAt(i));
            PlayerController player = GameManager.Instance.Player;
            var hand = new GameObject("TestHand").transform;
            var head = new GameObject("TestHead").transform;
            VRRig.LeftHand = hand; VRRig.RightHand = hand; VRRig.Head = head;
            var pp = ((Component)player).transform.position;
            head.position = pp + Vector3.up * 5f;

            yield return FrameCost("nothing touched");
            var near = new List<Transform>();
            foreach (var t in Resources.FindObjectsOfTypeAll<Transform>())
                if (t.gameObject.scene.IsValid() && t.gameObject.activeInHierarchy && VRRegularInteractables.IsRegistered(t) && Vector3.Distance(t.position, pp) < 80f) near.Add(t);
            near.Sort((x, y) => Vector3.Distance(x.position, pp).CompareTo(Vector3.Distance(y.position, pp)));
            // How a moved prop looks next to how the level drew it.
            for (int k = 0; k < near.Count && k < 3; k++)
            {
                var t = near[k];
                Log($"prop {t.name}: {VRRegularInteractables.DebugOwnMesh(t)}");
                var c = t.GetComponentInChildren<Renderer>().bounds.center;
                var eye = c + new Vector3(1.2f, 1.0f, 1.2f) * Mathf.Max(1f, t.GetComponentInChildren<Renderer>().bounds.extents.magnitude * 3f);
                yield return Shot($"own_{k}_before", eye, c);
                try { VRRegularInteractables.DebugMakePhysical(t); } catch (Exception e) { Log("touch failed " + e.Message); }
                var cb = (Rigidbody)null;
                try { cb = t.GetComponent<Rigidbody>(); if (cb != null) cb.isKinematic = true; } catch { }
                yield return Shot($"own_{k}_after", eye, c);
                t.position += Vector3.up * 2f;
                t.rotation = Quaternion.Euler(0f, 0f, 35f) * t.rotation;
                Physics.SyncTransforms();
                yield return Shot($"own_{k}_moved", eye + Vector3.up * 2f, c + Vector3.up * 2f);
                {
                    // Is the moved prop drawn where it now is? The picture with and without its copy.
                    var e2 = eye + Vector3.up * 2f;
                    var withIt = Pixels(e2, c + Vector3.up * 2f, out var cam2);
                    var copies = new List<MeshRenderer>();
                    foreach (var r in t.GetComponentsInChildren<MeshRenderer>(true)) if (r.name == "BendyVR_MovableVisual" && r.enabled) { r.enabled = false; copies.Add(r); }
                    var without = Pixels(e2, c + Vector3.up * 2f, out _);
                    foreach (var r in copies) r.enabled = true;
                    int diff = 0; float sx = 0, sy = 0;
                    for (int i = 0; i < withIt.Length; i++)
                    {
                        var p1 = withIt[i]; var p2 = without[i];
                        if (Mathf.Abs(p1.r - p2.r) + Mathf.Abs(p1.g - p2.g) + Mathf.Abs(p1.b - p2.b) < 30) continue;
                        diff++; sx += i % 320; sy += i / 320;
                    }
                    var expect = cam2;
                    Log($"  moved: copy changes {diff} pixels around ({(diff > 0 ? sx / diff : -1):F0},{(diff > 0 ? sy / diff : -1):F0}); the prop's middle is at ({expect.x:F0},{expect.y:F0}) of 320x180");
                    // Only the copy, on black: where is it drawn?
                    foreach (var r in copies) r.gameObject.layer = 30;
                    foreach (var where in new[] { "where it is now", "where it came from" })
                    {
                        var px = where == "where it is now" ? Pixels(e2, c + Vector3.up * 2f, out var at, 1 << 30) : Pixels(eye, c, out at, 1 << 30);
                        int lit = 0; float lx = 0, ly = 0;
                        for (int i = 0; i < px.Length; i++) if (px[i].r + px[i].g + px[i].b > 10) { lit++; lx += i % 320; ly += i / 320; }
                        Log($"  copy alone, looking {where}: {lit} pixels around ({(lit > 0 ? lx / lit : -1):F0},{(lit > 0 ? ly / lit : -1):F0}), prop middle at ({at.x:F0},{at.y:F0})");
                    }
                    {
                        // Carried far off, seen from a spot that faces away from where it came from.
                        var back = t.position;
                        var dir = (t.position - eye); dir.y = 0; dir.Normalize();
                        t.position += dir * 30f;
                        Physics.SyncTransforms();
                        var tc = t.position;
                        var far = Pixels(tc + dir * 6f + Vector3.up * 3f, tc, out var at2, 1 << 30);
                        int lit = 0; foreach (var q in far) if (q.r + q.g + q.b > 10) lit++;
                        Log($"  copy alone, carried 30 away with where it came from behind the view: {lit} pixels");
                        t.position = back;
                        Physics.SyncTransforms();
                    }
                    foreach (var r in copies) r.gameObject.layer = 0;
                    // and at the spot it came from
                    {
                        var w1 = Pixels(eye, c, out _);
                        foreach (var r in copies) r.enabled = false;
                        var w2 = Pixels(eye, c, out _);
                        foreach (var r in copies) r.enabled = true;
                        int dd = 0;
                        for (int i = 0; i < w1.Length; i++) if (Mathf.Abs(w1[i].r - w2[i].r) + Mathf.Abs(w1[i].g - w2[i].g) + Mathf.Abs(w1[i].b - w2[i].b) >= 30) dd++;
                        Log($"  looking where it came from: copy changes {dd} pixels");
                    }
                }
                try { if (cb != null) cb.isKinematic = false; Log("  outline: " + VRRegularInteractables.DebugOutline(t)); } catch (Exception e) { Log("outline failed " + e.Message); }
            }
            int touched = 0;
            foreach (var t in near)
            {
                if (touched >= 60) break;
                try { VRRegularInteractables.DebugMakePhysical(t); touched++; } catch (Exception e) { Log("touch failed " + e.Message); }
            }
            Log($"touched {touched} props");
            yield return Wait(4f);
            yield return FrameCost($"{touched} touched");

            // Which part costs: the copies that draw them, or their physics.
            var hidden = new List<MeshRenderer>();
            foreach (var r in Resources.FindObjectsOfTypeAll<MeshRenderer>())
                if (r.gameObject.scene.IsValid() && r.name == "BendyVR_MovableVisual" && r.enabled) { r.enabled = false; hidden.Add(r); }
            yield return FrameCost("same, copies hidden");
            foreach (var r in hidden) r.enabled = true;
            var stopped = new List<Rigidbody>();
            foreach (var rb in Resources.FindObjectsOfTypeAll<Rigidbody>())
                if (rb.gameObject.scene.IsValid() && rb.gameObject.layer == VRRegularInteractables.Layer && !rb.isKinematic) { rb.isKinematic = true; stopped.Add(rb); }
            yield return FrameCost("same, physics stopped");
            foreach (var rb in stopped) rb.isKinematic = false;

            Log("== done");
            yield return Wait(2f);
            Application.Quit();
        }

        /// <summary>Round 45 probe: the toy machine's lever, and the gears lying around chapter 3.</summary>
        private static IEnumerator Probe45()
        {
            Application.runInBackground = true;
            yield return LoadTestChapter("CH3");
            yield return Wait(4f);
            for (int i = 0; i < SceneManager.sceneCount; i++) VRRegularInteractables.RegisterSceneProps(SceneManager.GetSceneAt(i));
            var pp = ((Component)GameManager.Instance.Player).transform.position;
            try
            {
                var names = new Dictionary<string, int>();
                var where = new Dictionary<string, Transform>();
                foreach (var r in Resources.FindObjectsOfTypeAll<Renderer>())
                {
                    if (!r.gameObject.scene.IsValid()) continue;
                    var host = r.transform;
                    for (var u = r.transform; u != null; u = u.parent) if (u.name.StartsWith("Prop") || u.name.StartsWith("CH3_")) { host = u; break; }
                    string n = (host.name + "|" + r.name).ToLowerInvariant();
                    if (!n.Contains("gear") && !n.Contains("cog") && !n.Contains("sprocket")) continue;
                    string key = System.Text.RegularExpressions.Regex.Replace(host.name, @"\s*\(\d+\)$", "") + (host != r.transform ? " > " + System.Text.RegularExpressions.Regex.Replace(r.name, @"\s*\(\d+\)$", "") : "");
                    names[key] = names.TryGetValue(key, out int c) ? c + 1 : 1;
                    where[key] = host;
                }
                foreach (var kv in names)
                {
                    var t = where[kv.Key];
                    var r = t.GetComponentInChildren<Renderer>(true);
                    var col = t.GetComponentInChildren<Collider>(true);
                    Log($"gear '{kv.Key}' x{kv.Value} {PathOf(t)} size={(r != null ? r.bounds.size.ToString("F2") : "-")} static={(r != null && r.isPartOfStaticBatch)} active={t.gameObject.activeInHierarchy} collider={(col != null ? col.GetIl2CppType().Name : "none")} interactable={(t.GetComponentInChildren<Interactable>(true) != null)} anim={(t.GetComponentInParent<Animator>() != null)} registered={VRRegularInteractables.IsRegistered(t)} parentScripts={ScriptsOn(t.parent)}");
                }
            }
            catch (Exception e) { Log("gears failed: " + e); }
            try
            {
                int basic = 0, loose = 0, other = 0;
                foreach (var t in Resources.FindObjectsOfTypeAll<Transform>())
                {
                    if (!t.gameObject.scene.IsValid() || !VRRegularInteractables.IsRegistered(t)) continue;
                    if (t.name.StartsWith("Prop_Gear_Basic")) basic++;
                    else if (t.name.StartsWith("Collectible_Gear")) { loose++; Log($"  loose gear {PathOf(t)}"); }
                }
                foreach (var t in Resources.FindObjectsOfTypeAll<Transform>())
                    if (t.gameObject.scene.IsValid() && t.name.StartsWith("Collectible_Gear") && !VRRegularInteractables.IsRegistered(t) && t.parent != null && t.parent.name == "Props") other++;
                Log($"grabbable gears: Prop_Gear_Basic {basic}, loose Collectible_Gear {loose}; loose ones left out {other}");
            }
            catch (Exception e) { Log("gear count failed: " + e); }

            CH3ToyMachine m = null;
            foreach (var x in Resources.FindObjectsOfTypeAll<CH3ToyMachine>()) if (((Component)x).gameObject.scene.IsValid()) m = x;
            if (m == null) { Log("no machine"); }
            else
            {
                Transform lever = null; Interactable sw = null;
                try
                {
                    lever = m.m_Lever; sw = m.m_ConveyerSwitch;
                    Log($"lever {PathOf(lever)} local {lever.localPosition:F3} rot {lever.localEulerAngles:F0} parts {Parts(lever)} renderers {lever.GetComponentsInChildren<Renderer>(true).Length}");
                    Log($"switch {PathOf(((Component)sw).transform)} active={sw.Active} parts {Parts(((Component)sw).transform)} switch under lever={((Component)sw).transform.IsChildOf(lever)} lever under switch={lever.IsChildOf(((Component)sw).transform)}");
                    foreach (var r in lever.GetComponentsInChildren<Renderer>(true)) Log($"  lever renderer {r.name} {r.bounds.center:F2} size {r.bounds.size:F2} static={r.isPartOfStaticBatch}");
                    Log($"lever right axis {lever.parent.TransformDirection(Vector3.right):F2}");
                    VRChapter3.OnSceneLoaded();
                    Log($"lever is a hand lever={VRLevers.IsLever(sw)}; before switching on: {VRLevers.DebugPullPart(sw, 0.5f)}");
                    m.EnableConveyer();
                    Log($"enabled: switch active={sw.Active}");
                    Log("pulled 90%: " + VRLevers.DebugPullPart(sw, 0.9f));
                }
                catch (Exception e) { Log("lever failed: " + e); }
                for (int i = 0; i < 8 && lever != null; i++)
                {
                    yield return Wait(0.5f);
                    try { Log($"  t={(i + 1) * 0.5f:F1} lever local {lever.localPosition:F3}"); } catch { }
                }
            }
            Log("== done");
            yield return Wait(2f);
            Application.Quit();
        }

        private static InkToyController InkToy;
        private static readonly List<(Vector3, Vector3)> Probe46Shots = new List<(Vector3, Vector3)>();

        /// <summary>Round 46 probe: the signpost where you choose a path, and the inky figure in the bowl.</summary>
        private static IEnumerator Probe46()
        {
            Application.runInBackground = true;
            yield return LoadTestChapter("CH3");
            yield return Wait(4f);
            try
            {
                Transform post = null;
                foreach (var t in Resources.FindObjectsOfTypeAll<Transform>()) if (t.gameObject.scene.IsValid() && t.name == "CH3_SignPost") post = t;
                var pc = post.GetComponent<Renderer>().bounds.center;
                Log($"signpost at {pc:F1}");
                foreach (var r in Resources.FindObjectsOfTypeAll<Renderer>())
                {
                    if (!r.gameObject.scene.IsValid() || Vector3.Distance(r.bounds.center, pc) > 14f) continue;
                    var mat = r.sharedMaterial;
                    string shader = mat != null && mat.shader != null ? mat.shader.name : "-";
                    if (shader.Contains("Surfaces/Diffuse") && !r.name.ToLowerInvariant().Contains("sign")) continue;
                    Log($"r {PathOf(r.transform).Replace("[ENVIRONMENT]/[SECTIONS]/Floors/Floor_01/DecisionHallway/", "")} type={r.GetIl2CppType().Name} shader={shader} mat={(mat != null ? mat.name : "-")} tex={(mat != null && mat.mainTexture != null ? mat.mainTexture.name : "-")} queue={(mat != null ? mat.renderQueue : 0)} layer={r.gameObject.layer} on={r.enabled} active={r.gameObject.activeInHierarchy} at {r.bounds.center - pc:F1} size={r.bounds.size:F2} scripts={ScriptsOn(r.transform)}");
                }
            }
            catch (Exception e) { Log("signs failed: " + e); }
            try
            {
                foreach (var c in Resources.FindObjectsOfTypeAll<Canvas>())
                {
                    if (!c.gameObject.scene.IsValid()) continue;
                    string path = PathOf(((Component)c).transform);
                    if (!path.Contains("DecisionHallway")) continue;
                    Log($"canvas {path.Replace("[ENVIRONMENT]/[SECTIONS]/Floors/Floor_01/DecisionHallway/", "")} mode={c.renderMode} layer={c.gameObject.layer} active={c.gameObject.activeInHierarchy} enabled={c.enabled} cam={(c.worldCamera != null ? c.worldCamera.name : "none")} at {((Component)c).transform.position:F1} scripts={ScriptsOn(((Component)c).transform)}");
                    foreach (var g in ((Component)c).GetComponentsInChildren<UnityEngine.UI.Graphic>(true))
                        Log($"   graphic {g.name} {g.GetIl2CppType().Name} layer={g.gameObject.layer} active={g.gameObject.activeInHierarchy} mat={(g.material != null ? g.material.name + "/" + g.material.shader.name : "-")}");
                }
                foreach (var pj in Resources.FindObjectsOfTypeAll<Projector>())
                    if (pj.gameObject.scene.IsValid() && PathOf(pj.transform).Contains("DecisionHallway"))
                        Log($"projector {PathOf(pj.transform)} on={pj.enabled} active={pj.gameObject.activeInHierarchy} mat={(pj.material != null ? pj.material.name + "/" + pj.material.shader.name : "-")} ignore={pj.ignoreLayers:X}");
                foreach (var mb in Resources.FindObjectsOfTypeAll<MonoBehaviour>())
                    if (mb.gameObject.scene.IsValid() && Vector3.Distance(mb.transform.position, new Vector3(220.04f, 13.88f, -66.22f)) < 10f)
                        Log($"script {mb.GetIl2CppType().Name} on {PathOf(mb.transform)}");
                foreach (var cam in Camera.allCameras) Log($"camera {cam.name} mask={cam.cullingMask:X} depth={cam.depth} enabled={cam.enabled}");
            }
            catch (Exception e) { Log("canvas failed: " + e); }
            Probe46Shots.Clear();
            try
            {
                int total = 0, on = 0;
                var kinds = new Dictionary<string, int>();
                foreach (var d in Resources.FindObjectsOfTypeAll<Decal>())
                {
                    if (!d.gameObject.scene.IsValid()) continue;
                    total++;
                    if (d.isActiveAndEnabled) on++;
                    string k = $"{d.decalType}/{(d.albedoTex != null ? "albedo" : "-")}/{(d.shapeTex != null ? "shape" : "-")}/{(d.normalTex != null ? "normal" : "-")}";
                    kinds[k] = kinds.TryGetValue(k, out int c) ? c + 1 : 1;
                    if (!PathOf(d.transform).Contains("DecisionHallway")) continue;
                    var mr = d.GetComponent<MeshRenderer>();
                    Log($"decal {PathOf(d.transform).Replace("[ENVIRONMENT]/[SECTIONS]/Floors/Floor_01/DecisionHallway/", "")} on={d.isActiveAndEnabled} type={d.decalType} light={d.lightingModel} albedo={(d.albedoTex != null ? d.albedoTex.name : "-")} shape={(d.shapeTex != null ? d.shapeTex.name : "-")} color={d.albedoColor} limit={d.projectionLimit:F2} scale={d.transform.lossyScale:F2} fwd={d.transform.forward:F2} at={d.transform.position:F1} renderer={(mr != null)} mat={(d.renderMaterial != null ? d.renderMaterial.shader.name : "-")}");
                }
                Log($"decals in the level: {total}, switched on {on}");
                foreach (var kv in kinds) Log($"  kind {kv.Key}: {kv.Value}");
            }
            catch (Exception e) { Log("decals failed: " + e); }
            {
                var pc = new Vector3(220.04f, 13.88f, -66.22f);
                foreach (var t in Resources.FindObjectsOfTypeAll<Transform>()) if (t.gameObject.scene.IsValid() && t.name == "CH3_SignPost") { pc = t.position; Log($"post forward {t.forward:F2}"); }
                int cards = 0;
                for (int i = 0; i < SceneManager.sceneCount; i++) cards += VRHitMarks.AddDecalCards(SceneManager.GetSceneAt(i));
                Log($"cards added {cards}");
                foreach (var d in Resources.FindObjectsOfTypeAll<Decal>())
                    if (d.gameObject.scene.IsValid() && d.transform.Find("BendyVR_DecalCard") != null && PathOf(d.transform).Contains("DecisionHallway"))
                    {
                        var c = d.transform.Find("BendyVR_DecalCard");
                        if (!d.gameObject.activeInHierarchy) continue;
                        Log($"  card for {d.name}: component on={d.enabled} object active={d.gameObject.activeInHierarchy} card at {c.position:F2} decal at {d.transform.position:F2}");
                    }
                yield return Shot("sign_front", pc + new Vector3(0, 1, 9), pc + Vector3.up);
                yield return Shot("sign_back", pc + new Vector3(0, 1, -9), pc + Vector3.up);

                foreach (var d in Resources.FindObjectsOfTypeAll<Decal>())
                    if (d.gameObject.scene.IsValid() && d.name.Contains("devil_or_angel"))
                    {
                        var c = d.transform.Find("BendyVR_DecalCard");
                        if (c == null) { Log("no card"); continue; }
                        var mr = c.GetComponent<MeshRenderer>();
                        Log($"card on={mr.enabled} active={c.gameObject.activeInHierarchy} scale {c.lossyScale:F2} rot {c.eulerAngles:F0} tex {(mr.sharedMaterial.mainTexture != null ? mr.sharedMaterial.mainTexture.name + " " + mr.sharedMaterial.mainTexture.width + "x" + mr.sharedMaterial.mainTexture.height : "-")} color {mr.sharedMaterial.color}");
                        var e1 = c.position - c.forward * 7f;
                        Probe46Shots.Add((e1, c.position));
                        c.gameObject.layer = 30;
                        var px = Pixels(pc + new Vector3(0, 2, -4), pc + Vector3.up * 2f, out _, 1 << 30);
                        int lit = 0, dark = 0; foreach (var q in px) { if (q.a > 0 && (q.r + q.g + q.b) > 10) lit++; }
                        Log($"card alone: {lit} pixels drawn");
                        c.gameObject.layer = 0;
                        if (Physics.Raycast(pc + new Vector3(0, 2, -4), (c.position - (pc + new Vector3(0, 2, -4))).normalized, out var h, 20f)) Log($"looking at the card hits {h.collider.name} at {h.point:F2}, card at {c.position:F2}");
                    }
            }
            foreach (var sh in Probe46Shots) yield return Shot("sign_close", sh.Item1, sh.Item2);
            try
            {
                foreach (var t in Resources.FindObjectsOfTypeAll<Transform>())
                {
                    if (!t.gameObject.scene.IsValid() || !t.name.StartsWith("CH3_BendyDoll")) continue;
                    var i = t.GetComponentInParent<Interactable>();
                    Log($"doll {PathOf(t)} parent scripts={ScriptsOn(t.parent)} own={ScriptsOn(t)} interactable up={(i != null ? i.GetIl2CppType().Name + " on " + ((Component)i).name + " active=" + i.Active : "none")} child interactables={t.GetComponentsInChildren<Interactable>(true).Length} collider={(t.GetComponentInChildren<Collider>(true) != null ? t.GetComponentInChildren<Collider>(true).GetIl2CppType().Name : "none")}");
                    for (var u = t.parent; u != null && u.parent != null; u = u.parent)
                        foreach (var it in u.GetComponents<Interactable>()) Log($"   ancestor {u.name} has {it.GetIl2CppType().Name} active={it.Active}");
                }
                VRChapter3.OnSceneLoaded();
                foreach (var c in Resources.FindObjectsOfTypeAll<InkToyController>())
                    if (((Component)c).gameObject.scene.IsValid())
                    {
                        var ti = c.m_ToyInteractable;
                        Log($"ink toy {PathOf(((Component)ti).transform)} touchable={VRTouchables.IsTouchable(ti)} index before={c.m_CurrentToyIndex}");
                        Log("  touch: " + VRTouchables.DebugTouch(ti));
                        InkToy = c;
                    }
            }
            catch (Exception e) { Log("doll failed: " + e); }
            yield return Wait(4f);
            try { if (InkToy != null) Log($"  index 4 s after the touch={InkToy.m_CurrentToyIndex}"); } catch (Exception e) { Log("toy after failed " + e.Message); }
            Log("== done");
            yield return Wait(2f);
            Application.Quit();
        }

        private static string SearcherState(Ai.SearcherAi s)
        {
            var sb = new StringBuilder();
            sb.Append($"thought={s.CurrentThought} invincible={s.m_IsInvincible} active={((Component)s).gameObject.activeInHierarchy} at {((Component)s).transform.position:F1} cols:");
            foreach (var c in ((Component)s).GetComponentsInChildren<Collider>(true))
                sb.Append($" [{c.name} {c.GetIl2CppType().Name} on={c.enabled && c.gameObject.activeInHierarchy} trig={c.isTrigger} layer={c.gameObject.layer} size={c.bounds.size:F1} centre={c.bounds.center - ((Component)s).transform.position:F1}]");
            return sb.ToString();
        }

        /// <summary>Round 47 probe: ink enemies rising out of the floor, the switches, the elevator buttons, the wrench.</summary>
        private static IEnumerator Probe47()
        {
            Application.runInBackground = true;
            yield return LoadTestChapter("CH3");
            yield return Wait(4f);
            try
            {
                foreach (var c in Resources.FindObjectsOfTypeAll<CH3SearcherController>())
                    if (((Component)c).gameObject.scene.IsValid()) { c.SetActive(true); c.CallSearcher(1, null); Log($"called a searcher from {PathOf(((Component)c).transform)}"); break; }
            }
            catch (Exception e) { Log("call failed: " + e); }
            for (int w = 0; w < 30; w++)
            {
                yield return Wait(0.2f);
                int n = 0;
                foreach (var b in Resources.FindObjectsOfTypeAll<Ai.SearcherAi>()) if (((Component)b).gameObject.scene.IsValid()) n++;
                if (n > 0) { Log($"searcher appeared after {(w + 1) * 0.2f:F1} s"); break; }
                if (w == 29)
                    foreach (var b in Resources.FindObjectsOfTypeAll<Ai.BaseAiController>())
                        Log($"  ai {b.name} {b.GetIl2CppType().Name} scene={((Component)b).gameObject.scene.name} active={((Component)b).gameObject.activeInHierarchy}");
            }
            var all = new List<Ai.SearcherAi>();
            try
            {
                foreach (var s in Resources.FindObjectsOfTypeAll<Ai.SearcherAi>())
                    if (((Component)s).gameObject.scene.IsValid()) all.Add(s);
                Log($"searchers {all.Count}");
                for (int i = 0; i < all.Count && i < 4; i++) Log($"  {PathOf(((Component)all[i]).transform)} {SearcherState(all[i])}");
            }
            catch (Exception e) { Log("searchers failed: " + e); }
            Ai.SearcherAi one = null;
            foreach (var s in all) if (((Component)s).gameObject.activeInHierarchy) { one = s; break; }
            if (one == null && all.Count > 0) { one = all[0]; try { ((Component)one).gameObject.SetActive(true); } catch { } }
            if (one != null)
            {
                try
                {
                    var t = ((Component)one).transform;
                    var mid = t.position + Vector3.up * 2.5f;
                    var side = t.right * 4f;
                    Log($"before: health {one.m_CurrentHealth} {SearcherState(one)}");
                    // A swing through the waiting enemy's body, as the weapon tests it.
                    bool plain = Physics.SphereCast(mid + side, 0.3f, -side.normalized, out var ph, 8f, ~0, QueryTriggerInteraction.Ignore);
                    Log($"swing without the fix strikes: {(plain ? ph.collider.name + " " + ph.collider.GetIl2CppType().Name : "nothing")}");
                    VRWeapon.RegisterSearcher(one);
                    one.SetThought(Ai.AiThought.Activate); // rising, as when the player comes near
                    Log($"rising: {SearcherState(one)}");
                    VRWeapon.RevealRising(mid, VRRig.WorldScale);
                    Log(VRWeapon.DebugRevealed());

                    Physics.SyncTransforms();
                    {
                        var cc1 = t.GetComponent<CharacterController>();
                        var bc = cc1.bounds.center;
                        var ray = new Ray(bc + Vector3.right * 5f, Vector3.left);
                        bool own = cc1.Raycast(ray, out var oh, 10f);
                        bool world = Physics.Raycast(ray, out var wh, 10f, ~0, QueryTriggerInteraction.Ignore);
                        int over = 0; foreach (var oc in Physics.OverlapSphere(bc, 0.5f, ~0, QueryTriggerInteraction.Ignore)) if (oc.transform == t) over++;
                        Log($"   body ray: own={own} world={(world ? wh.collider.name : "nothing")} overlap={over} enabled={cc1.enabled} right={t.right:F2}");
                    }
                    mid = t.GetComponent<CharacterController>().bounds.center;
                    bool hitIt = Physics.SphereCast(mid + side, 0.3f, -side.normalized, out var hit, 8f, ~0, QueryTriggerInteraction.Ignore);
                    Log($"swing with the fix strikes: {(hitIt ? hit.collider.name + " " + hit.collider.GetIl2CppType().Name : "nothing")}");
                    if (hitIt && hit.collider.GetComponent<Ai.SearcherAi>() != null)
                    {
                        VRWeapon.FinishRising(hit.collider);
                        var info = new WeaponInfo { Damage = 1, Attacker = ((Component)GameManager.Instance.Player).gameObject };
                        one.Hit(hit, info);
                    }
                    VRWeapon.HideRising();
                    Log($"after the hit: health {one.m_CurrentHealth} {SearcherState(one)}");
                }
                catch (Exception e) { Log("strike failed: " + e); }
                yield return Wait(1f);
                try { Log($"1 s later: health {one.m_CurrentHealth} {SearcherState(one)}"); } catch { }
                try { one.Activate(); Log("activated"); } catch (Exception e) { Log("activate failed: " + e.Message); }
                for (int i = 0; i < 16; i++)
                {
                    yield return Wait(0.25f);
                    try { Log($"  t={(i + 1) * 0.25f:F2} {SearcherState(one)}"); } catch (Exception e) { Log("state failed " + e.Message); break; }
                }
            }
            Log("== done");
            yield return Wait(2f);
            Application.Quit();
        }

        /// <summary>Round 48: every switch, button, lever and elevator control, and which hand system has it.</summary>
        private static IEnumerator Survey48()
        {
            Application.runInBackground = true;
            var chapters = DevFlag("ch3only") ? new[] { "CH3" } : new[] { "CH1", "CH2", "CH3", "CH4", "CH5" };
            bool first = true;
            foreach (var ch in chapters)
            {
                if (first) { yield return LoadTestChapter(ch); first = false; }
                else
                {
                    try { GameManager.Instance.CurrentChapter.LoadChapter(ch); } catch (Exception e) { Log("load failed " + e.Message); }
                    yield return Wait(45f);
                    UseTestSlot();
                }
                yield return Wait(4f);
                Log($"=== {ch}");
                try
                {
                    var seen = new HashSet<string>();
                    foreach (var i in Resources.FindObjectsOfTypeAll<Interactable>())
                    {
                        if (!((Component)i).gameObject.scene.IsValid()) continue;
                        var t = ((Component)i).transform;
                        string path = PathOf(t);
                        string type = i.GetIl2CppType().Name;
                        string n = (path + "|" + type).ToLowerInvariant();
                        if (!(n.Contains("switch") || n.Contains("button") || n.Contains("lever") || n.Contains("elevator") || n.Contains("lift") || n.Contains("breaker") || n.Contains("panel") || n.Contains("power"))) continue;
                        string handled = VRLevers.IsLever(i) ? "lever" : VRTouchables.IsTouchable(i) ? "touch" : VRPhysicalButtons.IsButtonTarget(i) ? "button"
                            : VRRegularInteractables.IsRegular(i) ? "grab" : VRHingedLids.IsLid(i) ? "lid" : VRDoors.IsDoorPart(i) ? "door" : "TRIGGER";
                        string key = System.Text.RegularExpressions.Regex.Replace(path, @"\s*\(\d+\)", "") + "|" + type + "|" + handled;
                        if (!seen.Add(key)) continue;
                        Log($"  {handled,-7} {type,-28} {path.Replace("[ENVIRONMENT]/[SECTIONS]/", "")} parent={ScriptsOn(t.parent)} size={(t.GetComponentInChildren<Renderer>(true) != null ? t.GetComponentInChildren<Renderer>(true).bounds.size.ToString("F1") : "-")}");
                        if (handled == "TRIGGER" && (path.Contains("Lever") || path.Contains("Button")))
                        {
                            var up = new StringBuilder();
                            for (var u = t; u != null; u = u.parent) up.Append($" <{u.name}: {ScriptsOn(u)} rot {u.localEulerAngles:F0}>");
                            Log("      chain" + up);
                            var kids = new StringBuilder();
                            foreach (var k in t.GetComponentsInChildren<Transform>(true)) kids.Append($" {k.name}[{ScriptsOn(k)}]");
                            Log("      below" + kids);
                        }
                    }
                }
                catch (Exception e) { Log("survey failed: " + e); }
            }
            Log("== done");
            yield return Wait(2f);
            Application.Quit();
        }

        /// <summary>Round 48 probe: how far and which way the lever handles swing when the game pulls them.</summary>
        private static IEnumerator Probe48()
        {
            Application.runInBackground = true;
            foreach (var ch in new[] { "CH3", "CH4" })
            {
                if (ch == "CH3") yield return LoadTestChapter(ch);
                else
                {
                    try { GameManager.Instance.CurrentChapter.LoadChapter(ch); } catch (Exception e) { Log("load failed " + e.Message); }
                    yield return Wait(45f);
                    UseTestSlot();
                }
                yield return Wait(4f);
                var handles = new List<Interactable>();
                foreach (var i in Resources.FindObjectsOfTypeAll<Interactable>())
                {
                    if (!((Component)i).gameObject.scene.IsValid()) continue;
                    var t = ((Component)i).transform;
                    if (t.name == "Handle" && t.parent != null && t.parent.name.Contains("Lever_Interactable")) handles.Add(i);
                }
                var closed = new Dictionary<IntPtr, Quaternion>();
                foreach (var h in handles)
                {
                    var t = ((Component)h).transform;
                    closed[h.Pointer] = t.localRotation;
                    Log($"{ch} handle {PathOf(t).Replace("[ENVIRONMENT]/[SECTIONS]/", "")} active={h.Active} rot {t.localEulerAngles:F0}");
                    try { VRRegularInteractables.DebugForceInteract(h); } catch (Exception e) { Log("  interact failed " + e.Message); }
                }
                yield return Wait(3f);
                foreach (var h in handles)
                {
                    var t = ((Component)h).transform;
                    (Quaternion.Inverse(closed[h.Pointer]) * t.localRotation).ToAngleAxis(out float deg, out Vector3 axis);
                    Log($"  after: rot {t.localEulerAngles:F0} turned {deg:F0} about {axis:F2} (local)");
                }
            }
            Log("== done");
            yield return Wait(2f);
            Application.Quit();
        }

        /// <summary>Round 48: weapons swapped by reaching, lever handles and lift buttons by hand.</summary>
        private static IEnumerator Round48()
        {
            Application.runInBackground = true;
            yield return LoadTestChapter("CH3");
            yield return Wait(4f);
            for (int i = 0; i < SceneManager.sceneCount; i++) VRSwitches.OnSceneLoaded(SceneManager.GetSceneAt(i));
            try
            {
                foreach (var i in Resources.FindObjectsOfTypeAll<Interactable>())
                {
                    if (!((Component)i).gameObject.scene.IsValid()) continue;
                    var t = ((Component)i).transform;
                    if (t.name == "Handle" && t.parent != null && t.parent.name.Contains("Lever_Interactable")) Log($"handle lever {PathOf(t).Replace("[ENVIRONMENT]/[SECTIONS]/", "")}: {VRLevers.DebugLever(i)}");
                    if (t.name.StartsWith("Button_") || t.name == "ButtonInteractable") Log($"lift button {t.name} touchable={VRTouchables.IsTouchable(i)}");
                }
            }
            catch (Exception e) { Log("switches failed: " + e); }

            var weapons = new List<MeleeWeapon>();
            try
            {
                foreach (var w in Resources.FindObjectsOfTypeAll<BaseWeapon>())
                {
                    if (!((Component)w).gameObject.scene.IsValid()) continue;
                    var m = w.TryCast<MeleeWeapon>();
                    Log($"weapon {w.name} {w.GetIl2CppType().Name} {PathOf(((Component)w).transform).Replace("[ENVIRONMENT]/[SECTIONS]/", "")} pickup={(m != null && VRWeapon.IsPickup(m.m_Interaction))} active={(m != null && m.m_Interaction != null && m.m_Interaction.Active)} shown={((Component)w).gameObject.activeInHierarchy}");
                    if (m != null && m.m_Interaction != null) weapons.Add(m);
                }
            }
            catch (Exception e) { Log("weapons failed: " + e); }
            MeleeWeapon a = null, b = null;
            foreach (var w in weapons) { if (a == null) a = w; else if (b == null && w.name != a.name) b = w; }
            if (a != null && b != null)
            {
                foreach (var w in new[] { a, b })
                {
                    for (var u = ((Component)w).transform; u != null; u = u.parent) if (!u.gameObject.activeSelf) u.gameObject.SetActive(true);
                    if (!w.m_Interaction.Active) w.m_Interaction.SetActive(true);
                }
                try { Log("take " + a.name + ": " + VRWeapon.DebugReachFor(a, Hand.Right)); } catch (Exception e) { Log("take failed " + e); }
                yield return Wait(2f);
                Log($"carrying {VRWeapon.DebugCarried}; {b.name} can be picked up={(b.m_Interaction != null && b.m_Interaction.Active)}");
                try { Log("reach for " + b.name + ": " + VRWeapon.DebugReachFor(b, Hand.Left)); } catch (Exception e) { Log("swap failed " + e.Message); }
                yield return Wait(2f);
                try { Log($"carrying {VRWeapon.DebugCarried}; {a.name} back as a pickup: shown={((Component)a).gameObject.activeInHierarchy} interaction={(a.m_Interaction != null ? "active=" + a.m_Interaction.Active : "none")} at {((Component)a).transform.position:F1}"); }
                catch (Exception e) { Log("after swap: " + e.Message); }
            }
            else Log("fewer than two weapons");
            Log("== done");
            yield return Wait(2f);
            Application.Quit();
        }

        /// <summary>Round 49: every interaction in chapters 3-5 no hand system has, and what the grabbable ones are.</summary>
        private static IEnumerator Survey49()
        {
            Application.runInBackground = true;
            bool first = true;
            foreach (var ch in new[] { "CH3", "CH4", "CH5" })
            {
                if (first) { yield return LoadTestChapter(ch); first = false; }
                else
                {
                    try { GameManager.Instance.CurrentChapter.LoadChapter(ch); } catch (Exception e) { Log("load failed " + e.Message); }
                    yield return Wait(45f);
                    UseTestSlot();
                }
                yield return Wait(4f);
                Log($"=== {ch}");
                try
                {
                    for (int i = 0; i < SceneManager.sceneCount; i++) VRSwitches.OnSceneLoaded(SceneManager.GetSceneAt(i));
                    var seen = new Dictionary<string, int>();
                    var first1 = new Dictionary<string, string>();
                    foreach (var i in Resources.FindObjectsOfTypeAll<Interactable>())
                    {
                        if (!((Component)i).gameObject.scene.IsValid()) continue;
                        var t = ((Component)i).transform;
                        string handled = VRLevers.IsLever(i) ? "lever" : VRTouchables.IsTouchable(i) ? "touch" : VRPhysicalButtons.IsButtonTarget(i) ? "button"
                            : VRRegularInteractables.IsRegular(i) ? "grab:" + VRRegularInteractables.DebugKindOf(i) : VRHingedLids.IsLid(i) ? "lid" : VRDoors.IsDoorPart(i) ? "door"
                            : VRItemDock.IsTarget(i) ? "dock" : VRWeapon.IsPickup(i) ? "weapon" : "TRIGGER";
                        string name = System.Text.RegularExpressions.Regex.Replace(t.name, @"\s*\(\d+\)", "");
                        string parentName = t.parent != null ? System.Text.RegularExpressions.Regex.Replace(t.parent.name, @"\s*\(\d+\)", "") : "-";
                        string key = $"{handled} {i.GetIl2CppType().Name} {parentName}/{name}";
                        seen[key] = seen.TryGetValue(key, out int c) ? c + 1 : 1;
                        if (!first1.ContainsKey(key)) first1[key] = PathOf(t).Replace("[ENVIRONMENT]/[SECTIONS]/", "") + " scripts up=" + ScriptsOn(t.parent);
                    }
                    var keys = new List<string>(seen.Keys); keys.Sort();
                    foreach (var k in keys) Log($"  {k} x{seen[k]}   {first1[k]}");
                }
                catch (Exception e) { Log("survey failed: " + e); }
            }
            Log("== done");
            yield return Wait(2f);
            Application.Quit();
        }

        private static ObjectivesController Probe49Card;

        /// <summary>Round 49 probe: how big the objective card's writing is on the wrist.</summary>
        private static IEnumerator Probe49()
        {
            Application.runInBackground = true;
            yield return LoadTestChapter("CH3");
            yield return Wait(6f);
            try
            {
                ObjectivesController ctrl = null;
                try
                {
                    var data = ObjectiveDataVO.Create("OBJECTIVE", "FIND THE GEARS AND BRING THEM BACK", "", 0f, true, 0f);
                    GameManager.Instance.ShowObjective(data);
                }
                catch (Exception e) { Log("show failed " + e.Message); }
                if (ctrl == null) foreach (var c in Resources.FindObjectsOfTypeAll<ObjectivesController>()) if (((Component)c).gameObject.scene.IsValid()) ctrl = c;
                Probe49Card = ctrl;
            }
            catch (Exception e) { Log("objective failed: " + e); }
            yield return Wait(3f);
            foreach (var c in Resources.FindObjectsOfTypeAll<ObjectivesController>())
            {
                Log($"card {((Component)c).name} scene '{((Component)c).gameObject.scene.name}' valid={((Component)c).gameObject.scene.IsValid()} active={((Component)c).gameObject.activeInHierarchy}");
                if (((Component)c).gameObject.scene.IsValid()) Probe49Card = c;
            }
            try { Log(Probe49Card == null ? "no objectives card" : "objective card: " + VRObjectives.TestObjective(Probe49Card)); } catch (Exception e) { Log("measure failed: " + e); }
            Log("== done");
            yield return Wait(2f);
            Application.Quit();
        }

        /// <summary>Round 49: gear boxes and the wrench, the dropbox, hearts, gun shots, comfort mode.</summary>
        private static IEnumerator Round49()
        {
            Application.runInBackground = true;
            yield return LoadTestChapter("CH3");
            yield return Wait(4f);
            for (int i = 0; i < SceneManager.sceneCount; i++) VRChapter3Tasks.OnSceneLoaded(SceneManager.GetSceneAt(i));
            Log($"comfort mode default={VRConfig.ComfortMode.Value}; {VRChapter3Tasks.DebugState}");
            int hearts = 0;
            foreach (var i in Resources.FindObjectsOfTypeAll<Interactable>())
                if (((Component)i).gameObject.scene.IsValid() && ((Component)i).name.Contains("Heart") && VRRegularInteractables.DebugKindOf(i) == "Collectible") hearts++;
            Log($"hearts picked up by hand: {hearts}");

            MeleeWeapon wrench = null, axe = null; GunWeapon gun = null;
            foreach (var w in Resources.FindObjectsOfTypeAll<BaseWeapon>())
            {
                if (!((Component)w).gameObject.scene.IsValid()) continue;
                if (w.name.Contains("Wrench")) wrench = w.TryCast<MeleeWeapon>();
                if (w.name.StartsWith("Weapon_Axe")) axe = w.TryCast<MeleeWeapon>();
                if (w.name.StartsWith("Weapon_TommyGun(")) gun = w.TryCast<GunWeapon>();
            }

            // A gear box: the axe does nothing, the wrench opens it, and its gear goes into the inventory by hand.
            CH3GearPanel panel = null;
            foreach (var p in Resources.FindObjectsOfTypeAll<CH3GearPanel>())
                if (((Component)p).gameObject.scene.IsValid() && !p.m_IsEmpty) { panel = p; break; }
            if (panel != null && wrench != null && axe != null)
            {
                try
                {
                    panel.Activate();
                    panel.ActivateInteraction();
                    var i = panel.m_Interactable;
                    var c = ((Component)i).GetComponent<Collider>();
                    var at = c != null ? c.bounds.center : ((Component)i).transform.position;
                    Log($"gear box {PathOf(((Component)panel).transform).Replace("[ENVIRONMENT]/[SECTIONS]/", "")} active={i.Active} station={VRChapter3Tasks.IsStation(i)} gear={(panel.m_Gear != null ? panel.m_Gear.name + " active=" + panel.m_Gear.Active + " kind=" + VRRegularInteractables.DebugKindOf(panel.m_Gear) : "none")}");
                    VRChapter3Tasks.DebugWeaponAt(at, axe);
                    Log($"  axe tapped on it: interaction still active={i.Active}");
                    VRChapter3Tasks.DebugWeaponAt(at, wrench);
                    Log($"  wrench tapped on it: interaction still active={i.Active}");
                }
                catch (Exception e) { Log("gear box failed: " + e); }
                yield return Wait(3f);
                try { Log($"  3 s later: bolts off, gear {(panel.m_Gear != null ? "active=" + panel.m_Gear.Active + " kind=" + VRRegularInteractables.DebugKindOf(panel.m_Gear) : "none")}"); } catch (Exception e) { Log("after failed " + e.Message); }
            }
            else Log($"missing: panel={panel != null} wrench={wrench != null} axe={axe != null}");

            // The dropbox takes the weapon held in it.
            CH3Dropbox box = null;
            foreach (var b in Resources.FindObjectsOfTypeAll<CH3Dropbox>()) if (((Component)b).gameObject.scene.IsValid()) box = b;
            if (box != null && axe != null)
            {
                try
                {
                    box.SetActive(true);
                    var c = ((Component)box).GetComponent<Collider>();
                    var at = c != null ? c.bounds.center : ((Component)box).transform.position;
                    Log($"dropbox active={box.Active} station={VRChapter3Tasks.IsStation(box)} trigger works={!Patches.InteractionSource.IsPhysical(box)}");
                    VRChapter3Tasks.DebugWeaponAt(at, axe);
                }
                catch (Exception e) { Log("dropbox failed: " + e); }
            }

            // Guns: is the shot the gun's own, from its muzzle?
            if (gun != null)
            {
                try
                {
                    for (var u = ((Component)gun).transform; u != null; u = u.parent) if (!u.gameObject.activeSelf) u.gameObject.SetActive(true);
                    Log("gun aim: " + VRGuns.DebugAim(gun));
                    VRGuns.Testing = true;
                    int before = VRGuns.ShotsFired;
                    gun.CheckHitRaycast();
                    Log($"gun hit check goes through the muzzle: {VRGuns.ShotsFired > before}");
                    VRGuns.Testing = false;
                }
                catch (Exception e) { Log("gun failed: " + e); }
            }
            Log("== done");
            yield return Wait(2f);
            Application.Quit();
        }

        private static string GearTaskState(CH3GearTaskController gt)
        {
            int open = 0;
            foreach (var p in gt.m_GearPanels) if (p != null && p.m_Interactable != null && p.m_Interactable.Active) open++;
            foreach (var p in gt.m_EmptyGearPanels) if (p != null && p.m_Interactable != null && p.m_Interactable.Active) open++;
            string piper = "none";
            try { if (gt.m_Piper != null) piper = $"{((Component)gt.m_Piper).name} active={((Component)gt.m_Piper).gameObject.activeInHierarchy} thought={gt.m_Piper.CurrentThought}"; } catch { }
            return $"gears {gt.m_GearCount}, misses {gt.m_FalseCount}, boxes waiting {open}, full left {gt.m_GearPanels.Count}, empty left {gt.m_EmptyGearPanels.Count}, piper {piper}";
        }

        /// <summary>Round 50: the gear task done the VR way, Piper's gear, a spawning ink enemy, the toy trains.</summary>
        private static IEnumerator Round50()
        {
            Application.runInBackground = true;
            yield return LoadTestChapter("CH3");
            yield return Wait(4f);
            for (int i = 0; i < SceneManager.sceneCount; i++) { VRChapter3Tasks.OnSceneLoaded(SceneManager.GetSceneAt(i)); VRRegularInteractables.RegisterSceneProps(SceneManager.GetSceneAt(i)); }
            var player = GameManager.Instance.Player;

            // The toy trains that can be picked up.
            foreach (var t in Resources.FindObjectsOfTypeAll<Transform>())
                if (t.gameObject.scene.IsValid() && t.name.StartsWith("Prop_ToyTrain") && VRRegularInteractables.IsRegistered(t))
                {
                    var r = t.GetComponentInChildren<Renderer>(true);
                    Log($"train {t.name} renderers {t.GetComponentsInChildren<Renderer>(true).Length} size {(r != null ? r.bounds.size.ToString("F1") : "-")} parent {(t.parent != null ? t.parent.name : "-")}");
                }

            MeleeWeapon wrench = null;
            foreach (var w in Resources.FindObjectsOfTypeAll<BaseWeapon>())
                if (((Component)w).gameObject.scene.IsValid() && w.name.Contains("Wrench")) wrench = w.TryCast<MeleeWeapon>();

            CH3GearTaskController gt = null;
            foreach (var c in Resources.FindObjectsOfTypeAll<CH3GearTaskController>()) if (((Component)c).gameObject.scene.IsValid()) gt = c;
            if (gt == null || wrench == null) { Log($"missing task={gt != null} wrench={wrench != null}"); }
            else
            {
                var all = new List<CH3GearPanel>();
                foreach (var p in gt.m_GearPanels) all.Add(p);
                foreach (var p in gt.m_EmptyGearPanels) all.Add(p);
                var done = new HashSet<IntPtr>();
                foreach (var p in all)
                {
                    var pp = p.Pointer;
                    try
                    {
                        p.add_OnComplete(Il2CppInterop.Runtime.DelegateSupport.ConvertDelegate<Il2CppSystem.EventHandler>(
                            new Action<Il2CppSystem.Object, Il2CppSystem.EventArgs>((sender, e) => { done.Add(pp); Log($"      >> box finished event ({(p.m_IsEmpty ? "empty" : "full")})"); })));
                        p.Activate();
                        p.ActivateInteraction();
                    }
                    catch (Exception e) { Log("setup failed " + e.Message); }
                }
                foreach (var p in all)
                {
                    try
                    {
                        var i = p.m_Interactable;
                        var col = ((Component)i).GetComponent<Collider>();
                        Log($"  {((Component)p).name}{(p.m_IsEmpty ? " (empty)" : "")}: waiting={i.Active}");
                        VRChapter3Tasks.DebugWeaponAt(col != null ? col.bounds.center : ((Component)i).transform.position, wrench);
                    }
                    catch (Exception e) { Log("  open failed " + e.Message); }
                    yield return Wait(3f);
                    try
                    {
                        var g = p.m_Gear;
                        bool takeable = g != null && g.Active && ((Component)g).gameObject.activeInHierarchy;
                        var gr = g != null ? ((Component)g).GetComponentInChildren<Renderer>() : null;
                        Log($"    opened: gear takeable={takeable} kind={VRRegularInteractables.DebugKindOf(g)} drawn={(gr != null && gr.enabled && gr.gameObject.activeInHierarchy)} layer={(g != null ? ((Component)g).gameObject.layer : -1)} finished={done.Contains(p.Pointer)}");
                        if (takeable) VRRegularInteractables.DebugCollect(g);
                    }
                    catch (Exception e) { Log("    gear failed " + e.Message); }
                    yield return Wait(2f);
                    Log($"    after taking: finished={done.Contains(p.Pointer)}");
                }
                yield return Wait(4f);
                Log("after all boxes: " + GearTaskState(gt));
            }

            // A spawning ink enemy with the player walking up to it.
            try
            {
                foreach (var c in Resources.FindObjectsOfTypeAll<CH3SearcherController>())
                    if (((Component)c).gameObject.scene.IsValid()) { c.SetActive(true); c.CallSearcher(1, null); break; }
            }
            catch (Exception e) { Log("call failed: " + e.Message); }
            Ai.SearcherAi one = null;
            for (int w = 0; w < 30 && one == null; w++)
            {
                yield return Wait(0.2f);
                foreach (var b in Resources.FindObjectsOfTypeAll<Ai.SearcherAi>())
                    if (((Component)b).gameObject.scene.IsValid() && ((Component)b).gameObject.activeInHierarchy && b.CurrentThought == Ai.AiThought.DistanceActivation) { one = b; break; }
            }
            if (one != null)
            {
                var st = ((Component)one).transform;
                try
                {
                    var cc = ((Component)player).GetComponent<CharacterController>();
                    if (cc != null) cc.enabled = false;
                    ((Component)player).transform.position = st.position + st.forward * 6f;
                    if (cc != null) cc.enabled = true;
                    Log($"walked up to a waiting ink enemy; health {one.m_CurrentHealth}");
                }
                catch (Exception e) { Log("walk failed " + e.Message); }
                for (int f = 0; f < 30; f++)
                {
                    yield return Wait(0.2f);
                    try
                    {
                        var body = st.GetComponent<CharacterController>();
                        float top = -99f;
                        foreach (var r in st.GetComponentsInChildren<SkinnedMeshRenderer>()) top = Mathf.Max(top, r.bounds.max.y - st.position.y);
                        Log($"  t={(f + 1) * 0.2f:F1} thought={one.CurrentThought} body on={body.enabled} drawn top {top:F1} above its feet");
                    }
                    catch (Exception e) { Log("spawn state failed " + e.Message); break; }
                }
            }
            else Log("no waiting ink enemy");

            Log("== done");
            yield return Wait(2f);
            Application.Quit();
        }

        /// <summary>Round 51: big train, a hit on a waiting ink enemy, lift button glow, thrown wrench, Piper's gear.</summary>
        private static IEnumerator Round51()
        {
            Application.runInBackground = true;
            yield return LoadTestChapter("CH3");
            yield return Wait(4f);
            for (int i = 0; i < SceneManager.sceneCount; i++)
            {
                var sc = SceneManager.GetSceneAt(i);
                VRChapter3Tasks.OnSceneLoaded(sc); VRRegularInteractables.RegisterSceneProps(sc); VRSwitches.OnSceneLoaded(sc);
            }
            var player = GameManager.Instance.Player;
            int big = 0, small = 0;
            foreach (var t in Resources.FindObjectsOfTypeAll<Transform>())
                if (t.gameObject.scene.IsValid() && t.name.StartsWith("Prop_ToyTrain"))
                {
                    bool whole = System.Text.RegularExpressions.Regex.IsMatch(t.name, @"^Prop_ToyTrain(\s*\(\d+\))?$");
                    if (VRRegularInteractables.IsRegistered(t)) { if (whole) big++; else small++; }
                }
            Log($"grabbable: big trains {big}, single engines and wagons {small}");

            foreach (var i in Resources.FindObjectsOfTypeAll<Interactable>())
                if (((Component)i).gameObject.scene.IsValid() && ((Component)i).name == "Button_9") { Log("lift button press: " + VRTouchables.DebugPress(i)); break; }

            MeleeWeapon wrench = null, axe = null;
            foreach (var w in Resources.FindObjectsOfTypeAll<BaseWeapon>())
            {
                if (!((Component)w).gameObject.scene.IsValid()) continue;
                if (w.name.Contains("Wrench")) wrench = w.TryCast<MeleeWeapon>();
                if (w.name.StartsWith("Weapon_Axe")) axe = w.TryCast<MeleeWeapon>();
            }
            CH3GearPanel panel = null;
            foreach (var p in Resources.FindObjectsOfTypeAll<CH3GearPanel>()) if (((Component)p).gameObject.scene.IsValid() && !p.m_IsEmpty) { panel = p; break; }
            if (panel != null && wrench != null)
            {
                try
                {
                    panel.Activate(); panel.ActivateInteraction();
                    var col = ((Component)panel.m_Interactable).GetComponent<Collider>();
                    VRChapter3Tasks.Struck(col, axe);
                    Log($"thrown axe hits a gear box: still shut={panel.m_Interactable.Active}");
                    VRChapter3Tasks.Struck(col, wrench);
                }
                catch (Exception e) { Log("thrown failed " + e); }
                yield return Wait(3f);
                try { Log($"thrown wrench hits it: gear out={(panel.m_Gear != null && panel.m_Gear.Active)}"); } catch { }
            }

            CH3GearTaskController gt = null;
            foreach (var c in Resources.FindObjectsOfTypeAll<CH3GearTaskController>()) if (((Component)c).gameObject.scene.IsValid()) gt = c;
            try
            {
                var piperGear = gt != null && gt.m_Piper != null ? gt.m_Piper.m_Gear : null;
                var gi = piperGear != null ? piperGear.GetComponentInChildren<Interactable>(true) : null;
                Log($"Piper's gear before: {(gi != null ? VRRegularInteractables.DebugKindOf(gi) : "none")}");
                VRChapter3Tasks.AddBossDrop("gears", piperGear);
                Log($"Piper's gear registered: {(gi != null ? VRRegularInteractables.DebugKindOf(gi) : "none")}, trigger blocked={(gi != null && Patches.InteractionSource.IsPhysical(gi))}");
            }
            catch (Exception e) { Log("piper failed " + e); }

            // A waiting ink enemy standing in view, struck with the axe's own damage.
            try
            {
                foreach (var c in Resources.FindObjectsOfTypeAll<CH3SearcherController>())
                    if (((Component)c).gameObject.scene.IsValid()) { c.SetActive(true); c.CallSearcher(1, null); break; }
            }
            catch (Exception e) { Log("call failed: " + e.Message); }
            Ai.SearcherAi one = null;
            for (int w = 0; w < 30 && one == null; w++)
            {
                yield return Wait(0.2f);
                foreach (var b in Resources.FindObjectsOfTypeAll<Ai.SearcherAi>())
                    if (((Component)b).gameObject.scene.IsValid() && ((Component)b).gameObject.activeInHierarchy && b.CurrentThought == Ai.AiThought.DistanceActivation) { one = b; break; }
            }
            if (one != null && axe != null)
            {
                try
                {
                    Log($"ink enemies known to the weapon before adding by hand: {VRWeapon.DebugSearcherCount}");
                    VRWeapon.RegisterSearcher(one);
                    var t = ((Component)one).transform;
                    one.SetThought(Ai.AiThought.Activate);
                    var info = axe.GetWeaponInfo();
                    if (info != null && info.Attacker == null) info.Attacker = ((Component)player).gameObject;
                    Log($"waiting ink enemy health {one.m_CurrentHealth}; axe damage {(info != null ? info.Damage : -1)}; {VRWeapon.DebugStanding(t)}");
                    var mid = t.position + Vector3.up * 2.5f + t.forward * 1.1f;
                    VRWeapon.RevealRising(mid, VRRig.WorldScale);
                    Physics.SyncTransforms();
                    Log("  " + VRWeapon.DebugRevealed());
                    bool hitIt = Physics.SphereCast(mid + t.right * 4f, 0.3f, -t.right, out var hit, 8f, ~0, QueryTriggerInteraction.Ignore);
                    Log($"  swing through it strikes: {(hitIt ? hit.collider.name + " " + hit.collider.GetIl2CppType().Name : "nothing")}");
                    if (hitIt && hit.collider.GetComponent<Ai.SearcherAi>() != null)
                    {
                        VRWeapon.FinishRising(hit.collider);
                        one.Hit(hit, info);
                    }
                    VRWeapon.HideRising();
                    Log($"  after the blow: health {one.m_CurrentHealth} thought {one.CurrentThought}");
                }
                catch (Exception e) { Log("strike failed: " + e); }
                yield return Wait(1.5f);
                try { Log($"  1.5 s later: health {one.m_CurrentHealth} thought {one.CurrentThought}"); } catch { }
            }
            else Log("no waiting ink enemy or axe");
            Log("== done");
            yield return Wait(2f);
            Application.Quit();
        }

        /// <summary>Round 55: chapters 4 and 5 made hands-on: drawers, the toilet lid, box flaps, handbrakes, things taken hold of.</summary>
        private static IEnumerator Round55(string chapter)
        {
            Application.runInBackground = true;
            yield return LoadTestChapter(chapter);
            yield return Wait(8f);
            var head = new GameObject("TestHead").transform;
            VRRig.Head = head;
            for (int s = 0; s < SceneManager.sceneCount; s++)
            {
                var sc = SceneManager.GetSceneAt(s);
                VRSwitches.OnSceneLoaded(sc);
                VRLaterChapters.OnSceneLoaded(sc);
            }
            Log($"registered: {VRSlides.Count} sliding, {VRLaterChapters.GripCount} taken hold of");

            int drawers = 0;
            foreach (var d in Resources.FindObjectsOfTypeAll<InteractableDrawer>())
            {
                if (!((Component)d).gameObject.scene.IsValid() || drawers++ > 0) continue;
                try
                {
                    Log($"drawer {d.name}: open={d.m_IsOpen}");
                    Log("  pulled to 0.8: " + VRSlides.DebugPull(d, 0.8f) + $"; game says open={d.m_IsOpen}");
                    Log("  pushed to 0.2: " + VRSlides.DebugPull(d, 0.2f) + $"; game says open={d.m_IsOpen}");
                }
                catch (Exception e) { Log("drawer failed: " + e); }
            }
            foreach (var t in Resources.FindObjectsOfTypeAll<CH5Toilet>())
            {
                if (!((Component)t).gameObject.scene.IsValid()) continue;
                Vector3 before = Vector3.zero;
                try
                {
                    before = ((Component)t.m_Lid).transform.localPosition;
                    if (!t.m_Lid.Active) t.m_Lid.SetActive(true);
                    Log("toilet lid pulled to 0.6: " + VRSlides.DebugPull(t.m_Lid, 0.6f));
                }
                catch (Exception e) { Log("toilet failed: " + e); }
                yield return Wait(1.5f);
                try { Log($"  1.5 s later the lid is at {((Component)t.m_Lid).transform.localPosition:F2} (was {before:F2})"); } catch { Log("  lid gone"); }
            }
            foreach (var box in Resources.FindObjectsOfTypeAll<CH5CardboardBox>())
            {
                if (!((Component)box).gameObject.scene.IsValid()) continue;
                try
                {
                    Log($"box {box.name}: lid={VRHingedLids.IsLid(box.m_Interactable)} active={box.m_IsActive} waiting={box.m_Interactable.Active}");
                    if (box.m_IsActive && box.m_Interactable.Active) Log("  flap lifted to 60: " + VRHingedLids.DebugSwingDoor(box.m_Interactable, 60f));
                }
                catch (Exception e) { Log("box failed: " + e); }
            }
            foreach (var a in Resources.FindObjectsOfTypeAll<CH4AbyssController>())
                if (((Component)a).gameObject.scene.IsValid()) try { Log($"abyss exit door: lid={VRHingedLids.IsLid(a.m_ExitDoor)} waiting={a.m_ExitDoor.Active}"); } catch { }
            foreach (var b in Resources.FindObjectsOfTypeAll<CH5ChuteBrakes>())
            {
                if (!((Component)b).gameObject.scene.IsValid()) continue;
                try
                {
                    var rot = b.m_Handbrake.localEulerAngles;
                    Log($"handbrake {b.name}: lever={VRLevers.IsLever(b)} waiting={b.Active} at {rot:F0}");
                }
                catch (Exception e) { Log("brake failed: " + e); }
            }
            foreach (var i in Resources.FindObjectsOfTypeAll<Interactable>())
            {
                if (!((Component)i).gameObject.scene.IsValid() || !VRLaterChapters.IsGripOperated(i)) continue;
                Log($"taken hold of: {i.name} waiting={i.Active}");
            }
            // One that is ready, operated by a grip.
            foreach (var i in Resources.FindObjectsOfTypeAll<Interactable>())
            {
                if (!((Component)i).gameObject.scene.IsValid() || !VRLaterChapters.IsGripOperated(i) || !i.Active) continue;
                bool ran = false;
                i.add_OnInteracted(Il2CppInterop.Runtime.DelegateSupport.ConvertDelegate<Il2CppSystem.EventHandler>(
                    new Action<Il2CppSystem.Object, Il2CppSystem.EventArgs>((s, e) => { ran = true; })));
                Log($"gripping {i.name}: {VRLaterChapters.DebugGrip(i)}; the game's interaction ran={ran}");
                break;
            }
            // Trigger on a grip-operated thing does nothing.
            foreach (var i in Resources.FindObjectsOfTypeAll<Interactable>())
            {
                if (!((Component)i).gameObject.scene.IsValid() || !VRLaterChapters.IsGripOperated(i) || !i.Active) continue;
                bool ran = false;
                i.add_OnInteracted(Il2CppInterop.Runtime.DelegateSupport.ConvertDelegate<Il2CppSystem.EventHandler>(
                    new Action<Il2CppSystem.Object, Il2CppSystem.EventArgs>((s, e) => { ran = true; })));
                try { i.Interact(); } catch { }
                Log($"trigger on {i.name}: ran={ran} (want false)");
                break;
            }

            // What still only answers the trigger.
            var left = new SortedSet<string>();
            foreach (var i in Resources.FindObjectsOfTypeAll<Interactable>())
            {
                try
                {
                    var go = ((Component)i).gameObject;
                    if (!go.scene.IsValid() || BendyVR.Patches.InteractionSource.IsPhysical(i)) continue;
                    left.Add($"{i.GetIl2CppType().Name} {go.name}");
                }
                catch { }
            }
            Log("still trigger-only: " + string.Join("; ", left));
            Log("== done");
            yield return Wait(1f);
            Application.Quit();
        }

        /// <summary>
        /// Every interaction in a later chapter: its name, the kind of interactable, the chapter script that owns it,
        /// whether a hands-on system already handles it, and its size, to choose how each should be made physical.
        /// </summary>
        private static IEnumerator Survey45(string chapter)
        {
            Application.runInBackground = true;
            yield return LoadTestChapter(chapter);
            yield return Wait(8f);
            var seen = new Dictionary<string, int>();
            var lines = new List<string>();
            foreach (var i in Resources.FindObjectsOfTypeAll<Interactable>())
            {
                try
                {
                    var go = ((Component)i).gameObject;
                    if (!go.scene.IsValid()) continue;
                    string kind = i.GetIl2CppType().Name;
                    string owner = "-";
                    for (var p = go.transform; p != null && owner == "-"; p = p.parent)
                        foreach (var mb in p.GetComponents<MonoBehaviour>())
                        {
                            if (mb == null) continue;
                            var n = mb.GetIl2CppType().Name;
                            if (n.StartsWith("CH4") || n.StartsWith("CH5") || n.EndsWith("Controller") && n != kind) { owner = n + "@" + p.name; break; }
                        }
                    bool handled = BendyVR.Patches.InteractionSource.IsPhysical(i);
                    var r = go.GetComponentInChildren<Renderer>();
                    string size = r != null ? (r.bounds.size.magnitude / VRRig.WorldScale).ToString("F2") + "m" : "-";
                    string key = $"{kind} | {go.name} | {owner} | handled={handled}";
                    if (seen.TryGetValue(key, out var c)) { seen[key] = c + 1; continue; }
                    seen[key] = 1;
                    lines.Add(key + $" | size {size} | active={go.activeInHierarchy} waiting={i.Active} | path {TPath(go.transform)}");
                }
                catch (Exception e) { Log("survey error " + e.Message); }
            }
            lines.Sort();
            foreach (var l in lines)
            {
                var k = l.Substring(0, l.IndexOf(" | size"));
                Log($"{seen[k]}x {l}");
            }
            Log($"{lines.Count} kinds of interaction in {chapter}");
            Log("== done");
            yield return Wait(1f);
            Application.Quit();
        }

        private static IEnumerator TunnelLook()
        {
            Application.runInBackground = true;
            yield return LoadTestChapter("CH4");
            yield return Wait(6f);
            var gm = GameManager.Instance;
            DeathController death = null; VisionEffectController vision = null;
            foreach (var d in Resources.FindObjectsOfTypeAll<DeathController>()) if (((Component)d).gameObject.scene.IsValid()) death = d;
            foreach (var v in Resources.FindObjectsOfTypeAll<VisionEffectController>()) if (((Component)v).gameObject.scene.IsValid()) vision = v;
            if (death == null) { Log("no tunnel"); Log("== done"); yield break; }
            var start = death.m_StartLocation;
            TeleportPlayer(gm.Player, start.position);
            yield return Wait(1f);
            var cam = gm.GameCamera.Camera;
            Log($"start {V(start.position)} fwd {V(start.forward)}; game cam clear={cam.clearFlags} bg={cam.backgroundColor} far={cam.farClipPlane}; fog={RenderSettings.fog} {RenderSettings.fogMode} col={RenderSettings.fogColor} dens={RenderSettings.fogDensity} {RenderSettings.fogStartDistance}-{RenderSettings.fogEndDistance}; ambient={RenderSettings.ambientLight} sky={(RenderSettings.skybox != null ? RenderSettings.skybox.name : "-")}");
            try { foreach (var c in Resources.FindObjectsOfTypeAll<Camera>()) if (c.gameObject.activeInHierarchy) Log($"  camera {c.name} on={c.enabled} clear={c.clearFlags} bg={c.backgroundColor} depth={c.depth}"); } catch (Exception e) { Log("cams " + e.Message); }
            var eye = start.position + Vector3.up * 4.8f;
            foreach (var dir in new[] { start.forward, -start.forward, start.right, -start.right, Vector3.up })
            {
                bool hit = Physics.Raycast(eye, dir, out var h, 500f, Physics.DefaultRaycastLayers, QueryTriggerInteraction.Ignore);
                try { Log($"  ray {V(dir)}: {(hit ? h.distance.ToString("F1") + " on " + PathOf(h.transform) : "nothing")}"); } catch (Exception e) { Log("ray " + e.Message); }
            }
            var bounds = new Bounds(start.position, Vector3.zero);
            foreach (var r in ((Component)death).GetComponentsInChildren<Renderer>(true)) bounds.Encapsulate(r.bounds);
            Log($"tunnel renderers bounds {Box(bounds)}");
            if (vision != null) try { vision.BeginEffect(true); } catch (Exception e) { Log("effect " + e.Message); }
            yield return Wait(4f);
            var rt = new RenderTexture(600, 600, 24);
            rt.Create();
            var proj = EyeProjection(-1.2f, 1.2f, -1.2f, 1.2f, 0.06f, cam.farClipPlane);
            DrawEye(cam, gm.GameCamera.WeaponCamera, rt, eye, Quaternion.LookRotation(start.forward), proj); SaveRt(rt, "tunnel_fwd");
            DrawEye(cam, gm.GameCamera.WeaponCamera, rt, eye, Quaternion.LookRotation(-start.forward), proj); SaveRt(rt, "tunnel_back");
            foreach (var r in ((Component)death).GetComponentsInChildren<Renderer>(true))
                Log($"  renderer {PathOf(r.transform)} on={r.enabled && r.gameObject.activeInHierarchy} mat={(r.sharedMaterial != null ? r.sharedMaterial.name + "/" + r.sharedMaterial.shader.name : "-")} {Box(r.bounds)}");
            var back = Quaternion.LookRotation(-start.forward + Vector3.up * 0.6f);
            var bg = cam.backgroundColor;
            cam.backgroundColor = new Color(0f, 0f, 0f, 1f);
            DrawEye(cam, gm.GameCamera.WeaponCamera, rt, eye, back, proj); Log($"bg opaque black: {MeanOf(rt):F1}");
            cam.backgroundColor = new Color(1f, 0f, 0f, 1f);
            DrawEye(cam, gm.GameCamera.WeaponCamera, rt, eye, back, proj); Log($"bg red: {MeanOf(rt):F1}"); SaveRt(rt, "tunnel_red");
            cam.backgroundColor = bg;
            RenderSettings.fog = false;
            DrawEye(cam, gm.GameCamera.WeaponCamera, rt, eye, back, proj); Log($"fog off: {MeanOf(rt):F1}");
            RenderSettings.fog = true;
            var amb = RenderSettings.ambientLight; RenderSettings.ambientLight = Color.black;
            DrawEye(cam, gm.GameCamera.WeaponCamera, rt, eye, back, proj); Log($"ambient off: {MeanOf(rt):F1}");
            RenderSettings.ambientLight = amb;
            DrawEye(cam, gm.GameCamera.WeaponCamera, rt, eye, back, proj); Log($"as is: {MeanOf(rt):F1}");
            VRDeathTunnel.Register(death);
            VRRig.Head.position = eye; // the rig's head stands where the photographs are taken
            VRDeathTunnel.Update();
            DrawEye(cam, gm.GameCamera.WeaponCamera, rt, eye, back, proj); Log($"behind, blacked out: {MeanOf(rt):F1}"); SaveRt(rt, "tunnel_back_black");
            DrawEye(cam, gm.GameCamera.WeaponCamera, rt, eye, Quaternion.LookRotation(start.right), proj); Log($"to the side: {MeanOf(rt):F1}"); SaveRt(rt, "tunnel_side_black");
            DrawEye(cam, gm.GameCamera.WeaponCamera, rt, eye, Quaternion.LookRotation(start.forward), proj); Log($"ahead after: {MeanOf(rt):F1}"); SaveRt(rt, "tunnel_fwd_black");
            Log($"head inside test: start={VRDeathTunnel.Inside(eye)} far away={VRDeathTunnel.Inside(eye + Vector3.up * 50f)}");
            foreach (var cmp in cam.GetComponents<Behaviour>())
            {
                string nm = cmp.GetIl2CppType().Name;
                Log($"  game camera has {nm} on={cmp.enabled}");
            }
            var back2 = Quaternion.LookRotation(-start.forward + Vector3.up * 0.6f);
            foreach (var cmp in cam.GetComponents<Behaviour>())
            {
                string nm = cmp.GetIl2CppType().Name;
                if (!cmp.enabled || nm == "Camera" || nm.Contains("FlareLayer")) continue;
                cmp.enabled = false;
                DrawEye(cam, gm.GameCamera.WeaponCamera, rt, eye, back2, proj);
                Log($"  without {nm}: behind {MeanOf(rt):F1}");
                if (nm.Contains("PostProcess")) { DrawEye(cam, gm.GameCamera.WeaponCamera, rt, eye, Quaternion.LookRotation(start.forward), proj); SaveRt(rt, "tunnel_fwd_no_" + nm); }
                cmp.enabled = true;
            }
            cam.targetTexture = null;
            Log("== done");
            yield return Wait(1f);
            Application.Quit();
        }

        private static string Playing()
        {
            var head = VRRig.Head != null ? VRRig.Head.position : Camera.main.transform.position;
            var r = "";
            foreach (var a in Resources.FindObjectsOfTypeAll<AudioSource>())
            {
                try
                {
                    if (!a.isPlaying || a.clip == null) continue;
                    if (a.clip.length < 8f || a.clip.name.Contains("amb_") || a.clip.name.Contains("loop")) continue; // music only
                    var t = ((Component)a).transform;
                    r += $"[{a.clip.name} on {t.name}/{(t.parent != null ? t.parent.name : "-")} {Vector3.Distance(head, t.position):F0}m vol {a.volume:F2} 2d={a.spatialBlend < 0.5f}] ";
                }
                catch { }
            }
            return r == "" ? "nothing long playing" : r;
        }

        private static IEnumerator CarnMusic()
        {
            Application.runInBackground = true;
            yield return LoadTestChapter("CH4");
            yield return Wait(6f);
            for (int s = 0; s < SceneManager.sceneCount; s++) VRLaterChapters.OnSceneLoaded(SceneManager.GetSceneAt(s));
            var player = GameManager.Instance.Player;
            var pt = ((Component)player).transform;
            Log("at load: " + VRCarnival.DebugMusic());
            foreach (var bt in Resources.FindObjectsOfTypeAll<Minigame_BallToss>())
            {
                if (!((Component)bt).gameObject.scene.IsValid()) continue;
                var spot = bt.m_PickupStartingPosition;
                var away = (VRRig.Head.position - spot); away.y = 0f; away = away.normalized;
                var headAt = spot + away * 1.2f * VRRig.WorldScale;
                void Put() { var d = headAt - VRRig.Head.position; d.y = 0f; VRRig.Origin.position += d; }
                Put();
                for (float until = Time.unscaledTime + 1f; Time.unscaledTime < until;) { Put(); yield return null; }
                VRCarnival.AddBallBooth(bt);
                VRCarnival.DebugThrow(2);
                for (float until = Time.unscaledTime + 4f; Time.unscaledTime < until;) { Put(); VRCarnival.Update(); yield return null; }
                Log($"two balls thrown: {VRCarnival.DebugBoothStarted()} state {bt.CurrentState}; {VRCarnival.DebugMusic()}; head {Vector3.Distance(VRRig.Head.position, spot):F1} m off");
                headAt = spot + away * 5f * VRRig.WorldScale;
                for (float until = Time.unscaledTime + 1.5f; Time.unscaledTime < until;) { Put(); VRCarnival.Update(); yield return null; }
                Log($"walked 5 m off: {VRCarnival.DebugBoothStarted()} state {bt.CurrentState}; {VRCarnival.DebugMusic()}");
                for (float until = Time.unscaledTime + 5f; Time.unscaledTime < until;) { Put(); VRCarnival.Update(); yield return null; }
                Log($"5 s later: {VRCarnival.DebugBoothStarted()} state {bt.CurrentState}; {VRCarnival.DebugMusic()}");
                for (float until = Time.unscaledTime + 4f; Time.unscaledTime < until;) { Put(); VRCarnival.Update(); yield return null; }
                Log($"9 s later: {VRCarnival.DebugBoothStarted()} state {bt.CurrentState}; {VRCarnival.DebugMusic()}");
                headAt = spot + away * 1.2f * VRRig.WorldScale;
                for (float until = Time.unscaledTime + 1f; Time.unscaledTime < until;) { Put(); VRCarnival.Update(); yield return null; }
                VRCarnival.DebugThrow(1);
                for (float until = Time.unscaledTime + 4f; Time.unscaledTime < until;) { Put(); VRCarnival.Update(); yield return null; }
                Log($"back and a new game started: {VRCarnival.DebugBoothStarted()} state {bt.CurrentState}; {VRCarnival.DebugMusic()}");
                for (float until = Time.unscaledTime + 2f; Time.unscaledTime < until;) { Put(); VRCarnival.Update(); yield return null; }
                for (float until = Time.unscaledTime + 3f; Time.unscaledTime < until;) { Put(); VRCarnival.Update(); yield return null; }
                Log($"5 s on: {VRCarnival.DebugMusic()}");
            }
            foreach (var g in Resources.FindObjectsOfTypeAll<WinnableMiniGameBaseController>())
            {
                if (!((Component)g).gameObject.scene.IsValid() || g.TryCast<Minigame_Hammer>() == null) continue;
                break;
                var start = g.m_InteractGameStart;
                if (!start.Active) start.SetActive(true);
                var cc0 = pt.GetComponent<CharacterController>();
                if (cc0 != null) cc0.enabled = false;
                pt.position = g.m_PickupStartingPosition + (pt.position - g.m_PickupStartingPosition).normalized * 1.2f * VRRig.WorldScale;
                if (cc0 != null) cc0.enabled = true;
                yield return Wait(1f);
                Log("grip hammer: " + VRLaterChapters.DebugGrip(start));
                for (float until = Time.unscaledTime + 4f; Time.unscaledTime < until;) { VRCarnival.Update(); yield return null; }
                Log($"playing the hammer: {VRCarnival.DebugState()}; {VRCarnival.DebugMusic()}");
                VRCarnival.DebugRelease();
                for (float until = Time.unscaledTime + 3f; Time.unscaledTime < until;) { VRCarnival.Update(); yield return null; }
                Log($"let go: {VRCarnival.DebugState()}; {VRCarnival.DebugMusic()}");
                var cc = pt.GetComponent<CharacterController>();
                if (cc != null) cc.enabled = false;
                pt.position += (pt.position - g.m_PickupStartingPosition).normalized * 25f * VRRig.WorldScale;
                if (cc != null) cc.enabled = true;
                for (float until = Time.unscaledTime + 3f; Time.unscaledTime < until;) { VRCarnival.Update(); yield return null; }
                Log($"walked 25 m off ({Vector3.Distance(VRRig.Head.position, g.m_PickupStartingPosition):F0} m from the hammer): {VRCarnival.DebugState()}; {VRCarnival.DebugMusic()}");
                break;
            }
            Log("== done");
            yield return Wait(1f);
            Application.Quit();
        }

        private static unsafe bool Field(IntPtr obj, int offset) => *(IntPtr*)((byte*)obj + offset) != IntPtr.Zero;

        private static IEnumerator CanDump()
        {
            Application.runInBackground = true;
            yield return LoadTestChapter("CH4");
            yield return Wait(6f);
            string P(Transform t) { var s2 = ""; for (var u = t; u != null; u = u.parent) s2 = u.name + "/" + s2; return s2; }
            int n = 0;
            foreach (var t in Resources.FindObjectsOfTypeAll<Transform>())
            {
                if (!t.name.Contains("BaconSoup") && !t.name.Contains("Soup")) continue;
                if (t.parent != null && (t.parent.name.Contains("BaconSoup") || t.parent.name.Contains("Soup"))) continue; // roots only
                if (n++ > 12) break;
                var comps = "";
                foreach (var c in t.GetComponents<Component>()) comps += c.GetIl2CppType().Name + ",";
                var kids = "";
                foreach (var c in t.GetComponentsInChildren<Component>(true)) { var nm = c.GetIl2CppType().Name; if (nm != "Transform" && nm != "MeshFilter" && nm != "MeshRenderer" && !kids.Contains(nm)) kids += nm + ","; }
                Log($"{P(t)} scene={t.gameObject.scene.name} active={t.gameObject.activeInHierarchy}: {comps} | inside: {kids}");
            }
            Transform pick = null; int shelf = 0, hidden = 0;
            foreach (var w in Resources.FindObjectsOfTypeAll<BaconSoupWeapon>())
            {
                if (!((Component)w).gameObject.scene.IsValid() || !((Component)w).name.Contains("Clone")) continue;
                shelf++; if (pick == null) pick = ((Component)w).transform;
            }
            foreach (var w in Resources.FindObjectsOfTypeAll<ThrowWeapon>())
                if (((Component)w).gameObject.scene.IsValid() && !((Component)w).gameObject.activeSelf) hidden++;
            Log($"thrown-can copies on shelves: {shelf}, shelf pick-ups hidden: {hidden}, physical={(pick != null && VRRegularInteractables.IsRegistered(pick))}");
            // Each can dropped hard onto the floor: does it burst with a sound, like the game's own?
            int burst = 0, tried = 0;
            var order = new List<BaconSoupWeapon>();
            foreach (var w in Resources.FindObjectsOfTypeAll<BaconSoupWeapon>()) if (!((Component)w).name.Contains("Clone")) order.Add(w);
            foreach (var w in Resources.FindObjectsOfTypeAll<BaconSoupWeapon>()) if (((Component)w).name.Contains("Clone")) order.Add(w);
            foreach (var w in order)
            {
                if (!((Component)w).gameObject.scene.IsValid() || !((Component)w).gameObject.activeInHierarchy || tried >= 3) continue;
                var t = ((Component)w).transform;
                if (t == pick) continue;
                tried++;
                if (tried == 1)
                    foreach (var w0 in Resources.FindObjectsOfTypeAll<BaconSoupWeapon>())
                        if (((Component)w0).gameObject.scene.IsValid() && !((Component)w0).name.Contains("Clone")) Log($"  a level can: {((Component)w0).name} active={((Component)w0).gameObject.activeInHierarchy}");
                var gmods = 0; foreach (var b in t.GetComponentsInChildren<Behaviour>(true)) if (b.GetIl2CppType().Name == "GravityModifier" && b.enabled) gmods++;
                Log($"  set-up of {t.name}: info={(w.m_WeaponInfo != null)} hittable={(w.m_MyHittable != null)} +88={Field(w.Pointer, 88)} +152={Field(w.Pointer, 152)} +160={Field(w.Pointer, 160)} respawner={(w.m_Respawner != null)}");
                var body = w.m_RigidBody;
                t.position += Vector3.up * 1.5f * VRRig.WorldScale;
                body.isKinematic = false; body.useGravity = true; body.velocity = Vector3.down * 6f * VRRig.WorldScale;
                var before = new HashSet<IntPtr>();
                foreach (var a0 in UnityEngine.Object.FindObjectsOfType<AudioSource>()) if (a0.isPlaying) before.Add(a0.Pointer);
                string heard = "";
                bool sound = false, gone = false;
                for (float until = Time.unscaledTime + 2f; Time.unscaledTime < until;)
                {
                    yield return null;
                    try
                    {
                        if (t == null || !t.gameObject.activeInHierarchy) { gone = true; break; }
                        foreach (var a in UnityEngine.Object.FindObjectsOfType<AudioSource>())
                            if (a.isPlaying && !before.Contains(a.Pointer) && a.clip != null) { sound = true; heard += a.clip.name + " "; before.Add(a.Pointer); }
                        if (w.m_Active != null && !w.m_Active.activeSelf) gone = true;
                    }
                    catch { gone = true; break; }
                }
                if (sound || gone) burst++;
                Log($"  can {t.name}: extra gravity on={gmods} sound={sound} ({heard}) burst={gone}");
            }
            Log($"cans that burst with a sound when dropped: {burst}/{tried}");
            if (pick != null)
            {
                Log($"grab copy: {VRRegularInteractables.DebugGrab(pick)}");
                yield return Wait(0.5f);
                VRRegularInteractables.DebugRelease();
                var body = pick.GetComponent<Rigidbody>();
                Log($"released: kinematic={(body != null ? body.isKinematic.ToString() : "-")}");
                yield return Wait(4f);
                VRRig.Head.parent.Rotate(0f, 180f, 0f); // look away: the game puts cans back out of sight
                yield return Wait(8f);
                bool alive; try { alive = pick != null && pick.gameObject != null && pick.gameObject.activeInHierarchy; } catch { alive = false; }
                Log($"thrown copy still there={alive}");
                int shelf2 = 0, hidden2 = 0;
                foreach (var w in Resources.FindObjectsOfTypeAll<BaconSoupWeapon>())
                    if (((Component)w).gameObject.scene.IsValid() && ((Component)w).name.Contains("Clone") && ((Component)w).gameObject.activeInHierarchy) shelf2++;
                foreach (var w in Resources.FindObjectsOfTypeAll<ThrowWeapon>())
                    if (((Component)w).gameObject.scene.IsValid() && ((Component)w).gameObject.activeSelf) hidden2++;
                Log($"copies now: {shelf2}, shelf pick-ups showing (want 0): {hidden2}");
            }
            Log("== done");
            yield return Wait(1f);
            Application.Quit();
        }

        private static IEnumerator Carnival2()
        {
            Application.runInBackground = true;
            yield return LoadTestChapter("CH4");
            yield return Wait(6f);
            for (int s = 0; s < SceneManager.sceneCount; s++) VRLaterChapters.OnSceneLoaded(SceneManager.GetSceneAt(s));
            var player = GameManager.Instance.Player;
            var pt = ((Component)player).transform;
            Log("reach: " + VRCarnival.DebugItemBounds());
            foreach (var bt0 in Resources.FindObjectsOfTypeAll<Minigame_BallToss>())
                if (((Component)bt0).gameObject.scene.IsValid())
                    Log($"at the ball booth a grip takes: {VRLaterChapters.DebugReach(bt0.m_PickupStartingPosition)} (want nothing)");
            foreach (var g in Resources.FindObjectsOfTypeAll<WinnableMiniGameBaseController>())
            {
                if (!((Component)g).gameObject.scene.IsValid() || g.TryCast<Minigame_BallToss>() != null) continue;
                var start = g.m_InteractGameStart;
                if (start == null) continue;
                if (!start.Active) start.SetActive(true);
                var spot = g.m_PickupStartingPosition;
                Log($"{g.name}: a hand at its item takes {VRLaterChapters.DebugReach(spot)}; 0.5 m off, {VRLaterChapters.DebugReach(spot + Vector3.right * 0.5f * VRRig.WorldScale)}; 1 m up, {VRLaterChapters.DebugReach(spot + Vector3.up * VRRig.WorldScale)}");
                var before = pt.position; var yaw = pt.eulerAngles.y;
                try { Log($"{g.name}: grip " + VRLaterChapters.DebugGrip(start) + "; " + VRCarnival.DebugState()); } catch (Exception e) { Log("  grip failed " + e.Message); }
                for (float until = Time.unscaledTime + 6f; Time.unscaledTime < until && (int)g.CurrentState != 2;) yield return null;
                Log($"  state {g.CurrentState}; player moved {Vector3.Distance(before, pt.position):F2}, turned {Mathf.DeltaAngle(yaw, pt.eulerAngles.y):F0}, locked={player.isLocked} move-locked={player.isMoveLocked}; held visible={(g.HeldObject != null && g.HeldObject.GetComponentInChildren<Renderer>() != null && g.HeldObject.GetComponentInChildren<Renderer>().enabled)}");
                var hm = g.TryCast<Minigame_Hammer>();
                if (hm != null)
                {
                    Log("  while held, the counter copy is still found: " + VRCarnival.DebugItemBounds());
                    Log($"  before a blow: try {hm.m_CurrentTry}/{hm.m_TryMax} click {hm.m_ClickValue:F2} reset={hm.m_GameReset}; " + VRCarnival.DebugBlow(0.8f));
                    for (float until = Time.unscaledTime + 4f; Time.unscaledTime < until;) yield return null;
                    Log($"  4 s after a blow of 0.8: try {hm.m_CurrentTry}/{hm.m_TryMax} click {hm.m_ClickValue:F2} state {g.CurrentState}");
                }
                if (g.TryCast<Minigame_ShootingGallery>() != null)
                {
                    VRCarnival.DebugRelease();
                    Log($"  rifle dropped: {VRCarnival.DebugState()}, state {g.CurrentState}, music {(g.m_MusicObject == null ? "stopped" : "still there")}");
                }
                if (hm != null)
                {
                    VRCarnival.DebugRelease();
                    for (int f = 0; f < 40; f++) { VRCarnival.Update(); if (f % 8 == 0) Log("  flying back: " + VRCarnival.DebugReturning()); yield return null; }
                }
                try { g.ExitGame(); } catch (Exception e) { Log("  exit failed " + e.Message); }
                for (float until = Time.unscaledTime + 2f; Time.unscaledTime < until;) { VRCarnival.Update(); yield return null; }
                try { g.HandleOnQuitGame(); Log("  the game ending again by itself: no error"); } catch (Exception e) { Log("  the game ending by itself failed: " + e.Message); }
                Log($"  after letting go: {VRCarnival.DebugState()}, state {g.CurrentState}, start ready={start.Active}; player moved {Vector3.Distance(before, pt.position):F2}, turned {Mathf.DeltaAngle(yaw, pt.eulerAngles.y):F0}, locked={player.isLocked}");
            }
            foreach (var bt in Resources.FindObjectsOfTypeAll<Minigame_BallToss>())
            {
                if (!((Component)bt).gameObject.scene.IsValid()) continue;
                Log($"ball booth as loaded: {VRCarnival.DebugBalls} balls laid");
                VRCarnival.AddBallBooth(bt);
                Log($"ball booth: {VRCarnival.DebugBalls} balls laid; {VRCarnival.DebugBooth()}");
                foreach (var t in Resources.FindObjectsOfTypeAll<Transform>())
                    if (t.name == "BendyVR_CarnivalBall" && t.gameObject.scene.IsValid())
                        Log($"  ball at {t.position:F1} (counter ball was at {bt.m_PickupStartingPosition:F1}) grabbable={VRRegularInteractables.IsRegistered(t)} tag {t.tag}");
                foreach (var t in Resources.FindObjectsOfTypeAll<Transform>())
                    if (t.name == "BendyVR_CarnivalBall" && t.gameObject.scene.IsValid())
                    {
                        var c = t.GetComponent<Collider>();
                        var p0 = t.position;
                        VRRegularInteractables.Knock(c, Vector3.right * 5f);
                        Log($"  a ball knocked: still kinematic={t.GetComponent<Rigidbody>().isKinematic}, moved {Vector3.Distance(p0, t.position):F2} (want True, 0)");
                        break;
                    }
                var before = pt.position;
                VRCarnival.DebugThrowAll();
                Log("  all three thrown: " + VRCarnival.DebugBooth() + $", game state {bt.CurrentState}");
                for (float until = Time.unscaledTime + 12f; Time.unscaledTime < until;) { VRCarnival.Update(); yield return null; }
                Log($"  12 s on: {VRCarnival.DebugBooth()}, game state {bt.CurrentState}, start armed={bt.m_InteractGameStart.Active}; player moved {Vector3.Distance(before, pt.position):F2}, locked={player.isLocked}");
            }
            Log("== done");
            yield return Wait(1f);
            Application.Quit();
        }

        private static IEnumerator CarnivalDump()
        {
            Application.runInBackground = true;
            yield return LoadTestChapter("CH4");
            yield return Wait(6f);
            string P(Transform t) { var s = ""; for (var u = t; u != null; u = u.parent) s = u.name + "/" + s; return s; }
            foreach (var g in Resources.FindObjectsOfTypeAll<WinnableMiniGameBaseController>())
            {
                if (!((Component)g).gameObject.scene.IsValid()) continue;
                var h = g.HeldObject;
                Log($"game {g.name}: held {(h != null ? P(h) : "-")} at {(h != null ? h.position.ToString("F1") : "-")} scale {(h != null ? h.lossyScale.ToString("F2") : "-")} start {g.m_InteractGameStart?.name} at {(g.m_InteractGameStart != null ? ((Component)g.m_InteractGameStart).transform.position.ToString("F1") : "-")}; pickup start {g.m_PickupStartingPosition:F2} ref {g.m_HeldItemReferencePosition:F2}; held-pos transform {(g.m_HeldItemPositionTransform != null ? P(g.m_HeldItemPositionTransform) : "-")}; animated {(g.m_HeldObjectAnimatedTransform != null ? P(g.m_HeldObjectAnimatedTransform) : "-")}; visuals {(g.m_HeldObjectVisuals != null ? g.m_HeldObjectVisuals.Length : 0)}");
                if (h != null)
                {
                    var bounds = new Bounds(); bool any = false;
                    foreach (var r in h.GetComponentsInChildren<Renderer>(true)) { if (!any) { bounds = r.bounds; any = true; } else bounds.Encapsulate(r.bounds); Log($"   renderer {P(r.transform)} on={r.enabled} active={r.gameObject.activeInHierarchy} size {r.bounds.size:F2}"); }
                    Log($"   held local axes: right {h.right:F2} up {h.up:F2} fwd {h.forward:F2}; bounds {bounds.center - h.position:F2} size {bounds.size:F2}");
                }
                var bt = g.TryCast<Minigame_BallToss>();
                if (bt != null)
                {
                    var bo = bt.m_BallObject;
                    Log($"   ball object {(bo != null ? P(bo.transform) + " tag " + bo.tag + " active " + bo.gameObject.activeInHierarchy + " layer " + bo.gameObject.layer + " kinematic " + bo.isKinematic : "-")}; limit {bt.m_BallLimit} force {bt.m_ThrowForce} win {bt.m_WinAmount}; balls {(bt.m_Balls != null ? bt.m_Balls.Count : -1)}");
                    if (bo != null) foreach (var c in bo.GetComponents<Component>()) Log($"     ball has {c.GetIl2CppType().Name}");
                    if (bt.m_Bottles != null) foreach (var b in bt.m_Bottles) { if (b == null) continue; var col = ((Component)b).GetComponent<Collider>(); Log($"   bottle {b.name} at {((Component)b).transform.position:F1} trigger={(col != null && col.isTrigger)} body={(b.m_Rigidbody != null ? "kinematic " + b.m_Rigidbody.isKinematic : "none")} colliders {((Component)b).GetComponentsInChildren<Collider>(true).Length}"); }
                }
                var sg = g.TryCast<Minigame_ShootingGallery>();
                if (sg != null) Log($"   shots {sg.m_TotalShotCount} win {sg.m_WinScore}");
            }
            Log("== done");
            yield return Wait(1f);
            Application.Quit();
        }

        /// <summary>The ink machine made to make each thing in turn; what the mod does with each copy.</summary>
        private static IEnumerator InkMakerTest()
        {
            Application.runInBackground = true;
            yield return LoadTestChapter("CH4");
            yield return Wait(6f);
            InkMakerController maker = null;
            foreach (var m in Resources.FindObjectsOfTypeAll<InkMakerController>())
                if (((Component)m).gameObject.scene.IsValid() && m.name == "Prop_InkMaker") maker = m;
            if (maker == null) { Log("no ink maker"); Log("== done"); Application.Quit(); yield break; }
            VRInkMaker.Add(maker);
            foreach (var br in Resources.FindObjectsOfTypeAll<CH4BridgeMachine>())
                if (((Component)br).gameObject.scene.IsValid())
                {
                    VRInkMaker.AddBridge(br);
                    Log($"bridge slot {br.m_MissingGear?.name}: grabbable={VRRegularInteractables.IsRegular(br.m_MissingGear)} (want False)");
                }
            for (int k = 0; k < 7; k++)
            {
                try { maker.m_CurrentDialIndex = k; maker.MakerOnComplete(); Log($"made with dial {k}"); }
                catch (Exception e) { Log($"dial {k}: {e.Message}"); continue; }
                for (float until = Time.unscaledTime + 9f; Time.unscaledTime < until;) { VRInkMaker.Update(); yield return null; }
                foreach (var l in VRInkMaker.Log) Log("  " + l);
                VRInkMaker.Log.Clear();
            }
            Log("== done");
            yield return Wait(1f);
            Application.Quit();
        }

        /// <summary>Round 63: chapter 4's carnival games started by hand, the soup cans, the lift.</summary>
        private static IEnumerator Round63()
        {
            Application.runInBackground = true;
            yield return LoadTestChapter("CH4");
            yield return Wait(6f);
            for (int s = 0; s < SceneManager.sceneCount; s++) VRLaterChapters.OnSceneLoaded(SceneManager.GetSceneAt(s));
            foreach (var c in Resources.FindObjectsOfTypeAll<CH4Cart>())
                if (((Component)c).gameObject.scene.IsValid())
                    Log($"lift: by grip={VRLaterChapters.IsGripOperated(c.m_CartInteraction)} (want False), by trigger={!BendyVR.Patches.InteractionSource.IsPhysical(c.m_CartInteraction)} (want True)");
            int cans = 0, blocked = 0;
            foreach (var w in Resources.FindObjectsOfTypeAll<BaconSoupWeapon>())
            {
                if (!((Component)w).gameObject.scene.IsValid()) continue;
                cans++;
                Log($"  can {w.name}: a physical prop={VRRegularInteractables.IsRegistered(((Component)w).transform)} body kinematic={(w.m_RigidBody != null ? w.m_RigidBody.isKinematic.ToString() : "none")} active={((Component)w).gameObject.activeInHierarchy}");
                foreach (var i in ((Component)w).GetComponentsInChildren<Interactable>(true)) if (VRLaterChapters.IsBlocked(i)) { blocked++; break; }
            }
            Log($"soup cans: {cans}, thrown by hand (their game pick-up switched off): {blocked}, physical props: {VRRegularInteractables.IsRegisteredCount("Weapon_BaconSoup")}");

            foreach (var g in Resources.FindObjectsOfTypeAll<WinnableMiniGameBaseController>())
            {
                if (!((Component)g).gameObject.scene.IsValid()) continue;
                var start = g.m_InteractGameStart;
                Log($"game {g.name} ({g.GetIl2CppType().Name}): start {(start != null ? start.name : "-")} by grip={(start != null && VRLaterChapters.IsGripOperated(start))} ready={(start != null && start.Active)} state {g.CurrentState}");
                if (start == null) continue;
                if (!start.Active) start.SetActive(true);
                try { Log("  grip: " + VRLaterChapters.DebugGrip(start) + "; " + VRCarnival.DebugState() + "; " + VRRig.DebugView); } catch (Exception e) { Log("  grip failed " + e.Message); }
                for (float until = Time.unscaledTime + 8f; Time.unscaledTime < until && (int)g.CurrentState != 2;) yield return null;
                try { Log($"  up to 8 s on: state {g.CurrentState}, held {(g.HeldObject != null ? g.HeldObject.name : "-")}; {VRCarnival.DebugState()}"); } catch { }
                try { g.ExitGame(); } catch (Exception e) { Log("  exit failed " + e.Message); }
                for (int f = 0; f < 240 && VRCarnival.Active; f++) yield return null;
                Log($"  after letting go: {VRCarnival.DebugState()}; {VRRig.DebugView}");
            }
            Log("== done");
            yield return Wait(1f);
            Application.Quit();
        }

        /// <summary>Ink puddles near the start of chapter 4: what each is and whether it lies on anything.</summary>
        private static IEnumerator Puddles()
        {
            Application.runInBackground = true;
            yield return LoadTestChapter("CH4");
            yield return Wait(6f);
            var at = ((Component)GameManager.Instance.Player).transform.position;
            Log($"player at {at:F1}");
            for (int s = 0; s < SceneManager.sceneCount; s++) VRHitMarks.AddDecalCards(SceneManager.GetSceneAt(s));
            foreach (var d in Resources.FindObjectsOfTypeAll<global::Decal>())
            {
                if (!d.gameObject.scene.IsValid() || d.name != "DynamicDecal_ink_splat_decal (2)") continue;
                var card = d.transform.Find("BendyVR_DecalCard");
                if (card == null) { Log("the slanted splat by the S sign: no picture"); continue; }
                var mesh = card.GetComponent<MeshFilter>()?.sharedMesh;
                if (mesh == null) { Log("  no mesh"); continue; }
                int on = 0, floor = 0, wall = 0; var vs = mesh.vertices;
                foreach (var v in vs)
                {
                    var w = card.TransformPoint(v);
                    if (Physics.CheckSphere(w, 0.06f, Physics.DefaultRaycastLayers, QueryTriggerInteraction.Ignore)) on++;
                    if (Physics.Raycast(w + Vector3.up * 0.3f, Vector3.down, out var hh, 0.5f, Physics.DefaultRaycastLayers, QueryTriggerInteraction.Ignore) && hh.normal.y > 0.7f) floor++; else wall++;
                }
                Log($"the slanted splat at {d.transform.position:F1}: {vs.Length} points, {mesh.triangles.Length / 3} triangles, {on} touching a surface, {floor} over a floor, {wall} elsewhere (a wall)");
            }
            foreach (var m in Resources.FindObjectsOfTypeAll<InkMakerController>())
                if (((Component)m).gameObject.scene.IsValid())
                    Log($"ink maker {m.name}: crank spun by hand={VRValves.IsValve(m.m_Crank)}, dial tapped={VRTouchables.IsTouchable(m.m_DialFrame)} (want True), dial a knob={VRValves.IsValve(m.m_DialFrame)} (want False)");
            foreach (var i in Resources.FindObjectsOfTypeAll<Interactable>())
            {
                if (!((Component)i).gameObject.scene.IsValid()) continue;
                string n = ((Component)i).name;
                if (i.TryCast<Holdable>() == null && !n.Contains("Ink") && !n.Contains("Blob")) continue;
                try { VRRegularInteractables.Consider(i); } catch { }
                Log($"ink item {n} ({i.GetIl2CppType().Name}): {VRRegularInteractables.DebugKind(i)}");
            }
            foreach (var a in Resources.FindObjectsOfTypeAll<CH4AccountingController>())
            {
                if (!((Component)a).gameObject.scene.IsValid()) continue;
                var hatch = a.m_HatchValve;
                try
                {
                    Log("valve fitted: " + VRItemDock.DebugFit(hatch) + $"; still a slot={VRItemDock.IsSlot(hatch)} (want False); the carried valve shows on the door={((Component)hatch).transform.Find("BendyVR_FittedItem") != null}");
                    var fitted = ((Component)hatch).transform.Find("BendyVR_FittedItem");
                    if (fitted != null)
                    {
                        var r = fitted.GetComponentInChildren<Renderer>();
                        Log($"  its look: {(r != null ? r.bounds.size.ToString("F2") : "none")} drawn={r != null && r.enabled && r.gameObject.activeInHierarchy}");
                    }
                }
                catch (Exception e) { Log("valve failed " + e); }
            }
            string Below(Vector3 p)
            {
                return Physics.Raycast(p + Vector3.up * 0.5f, Vector3.down, out var h, 6f, Physics.DefaultRaycastLayers, QueryTriggerInteraction.Ignore)
                    ? $"{h.distance - 0.5f:F2} ({h.collider.name} L{h.collider.gameObject.layer})" : "nothing";
            }
            foreach (var r in Resources.FindObjectsOfTypeAll<Renderer>())
            {
                if (!r.gameObject.scene.IsValid()) continue;
                string n = r.name.ToLowerInvariant();
                if (!(n.Contains("ink") || n.Contains("splat") || n.Contains("puddle") || n.Contains("decal"))) continue;
                var c = r.bounds.center;
                if ((c - at).sqrMagnitude > 90f * 90f) continue;
                var mat = r.sharedMaterial;
                Log($"renderer {r.name} ({r.GetIl2CppType().Name}) on={r.enabled && r.gameObject.activeInHierarchy} at {c:F1} size {r.bounds.size:F1} layer {r.gameObject.layer} shader {(mat != null && mat.shader != null ? mat.shader.name : "-")} parent {r.transform.parent?.name}; floor below {Below(c)}");
            }
            foreach (var d in Resources.FindObjectsOfTypeAll<global::Decal>())
            {
                if (!d.gameObject.scene.IsValid()) continue;
                var t = d.transform;
                if ((t.position - at).sqrMagnitude > 90f * 90f) continue;
                var card = t.Find("BendyVR_DecalCard");
                Log($"decal {d.name} at {t.position:F1} on={d.gameObject.activeInHierarchy} enabled={d.enabled} fwd {t.forward:F2} scale {t.lossyScale:F1} tex {(d.albedoTex != null ? d.albedoTex.name : "-")} renderer={(d.GetComponent<MeshRenderer>() != null)}; card {(card != null ? (card.gameObject.activeSelf ? "at " + card.position.ToString("F1") : "hidden") : "none")}; floor below decal {Below(t.position)}");
            }
            Log("== done");
            yield return Wait(1f);
            Application.Quit();
        }

        /// <summary>Round 61: chapter 4's first valve, books and puddles; the ink blob's held model; Boris's head.</summary>
        private static IEnumerator Round61(string chapter)
        {
            Application.runInBackground = true;
            yield return LoadTestChapter(chapter);
            yield return Wait(6f);
            float ws = VRRig.WorldScale;
            if (chapter == "CH3")
            {
                foreach (var c in Resources.FindObjectsOfTypeAll<CH3ClosingSequenceController>())
                    if (((Component)c).gameObject.scene.IsValid())
                        try { Log("Boris's head: " + VRRig.DebugHead(((Component)c.m_Boris).transform)); } catch (Exception e) { Log("boris failed " + e.Message); }
                Log("== done"); yield return Wait(1f); Application.Quit(); yield break;
            }
            for (int s = 0; s < SceneManager.sceneCount; s++) { VRLaterChapters.OnSceneLoaded(SceneManager.GetSceneAt(s)); Log($"cards added in {SceneManager.GetSceneAt(s).name}: {VRHitMarks.AddDecalCards(SceneManager.GetSceneAt(s))}"); }

            foreach (var a in Resources.FindObjectsOfTypeAll<CH4AccountingController>())
            {
                if (!((Component)a).gameObject.scene.IsValid()) continue;
                var floor = a.m_FloorValve; var hatch = a.m_HatchValve;
                bool ran = false;
                try
                {
                    try { a.Activate(); } catch (Exception e) { Log("activate: " + e.Message); }
                    VRValves.ConsiderGeneric(floor); VRValves.ConsiderGeneric(hatch);
                    Log($"valves: floor a wheel to turn={VRValves.IsValve(floor)} (want False), hatch a wheel={VRValves.IsValve(hatch)} (want False); floor ready={floor.Active}, hatch ready={hatch.Active}");
                    if (!floor.Active) floor.SetActive(true);
                    Log("  picked up: " + VRRegularInteractables.DebugCollect(floor) + $", floor valve gone={!((Component)floor).gameObject.activeInHierarchy}, hatch ready={hatch.Active}");
                    hatch.add_OnInteracted(Il2CppInterop.Runtime.DelegateSupport.ConvertDelegate<Il2CppSystem.EventHandler>(
                        new Action<Il2CppSystem.Object, Il2CppSystem.EventArgs>((s, e) => { ran = true; })));
                    Log("  fitted: " + VRItemDock.DebugFit(hatch) + $"; the game's hatch action ran={ran} (want False until turned)");
                    Log("  " + VRValves.DebugTurn(hatch) + $"; the game's hatch action ran={ran} (want True)");
                }
                catch (Exception e) { Log("valve failed " + e); }
                yield return Wait(3f);
                try { Log($"  3 s later the hatch door is at {((Component)hatch).transform.parent.localEulerAngles:F0}"); } catch { }
            }

            foreach (var i in Resources.FindObjectsOfTypeAll<Interactable>())
            {
                if (!((Component)i).gameObject.scene.IsValid() || !((Component)i).name.StartsWith("Interactable_Book_")) continue;
                bool grip = VRLaterChapters.IsGripOperated(i);
                Log($"book {i.name}: touched={VRTouchables.IsTouchable(i)} grip={grip} (want touched True, grip False)");
            }
            foreach (var i in Resources.FindObjectsOfTypeAll<Interactable>())
            {
                if (!((Component)i).gameObject.scene.IsValid() || !((Component)i).name.StartsWith("Interactable_Book_") || !i.Active) continue;
                try { Log($"a tap on {i.name}: {VRTouchables.DebugTouch(i)}; the view held still={VRRig.DebugHolding}"); } catch (Exception e) { Log("tap failed " + e.Message); }
                break;
            }

            // Puddles and signs drawn as cards: how far each is from the surface it is meant to lie on.
            int cards = 0, off = 0; string worst = "";
            foreach (var t in Resources.FindObjectsOfTypeAll<Transform>())
            {
                if (t.name != "BendyVR_DecalCard" || !t.gameObject.scene.IsValid() || !t.gameObject.activeSelf) continue;
                cards++;
                var face = t.forward; // the card faces back along the projection
                if (!Physics.Raycast(t.position - face * 1f, face, out var hit, 2f, Physics.DefaultRaycastLayers, QueryTriggerInteraction.Ignore))
                {
                    off++;
                    if (worst.Length < 400) worst += $"[{t.parent?.name} at {t.position:F0}] ";
                }
            }
            Log($"decal cards: {cards}, not on a surface: {off} {worst}");
            int shown = 0;
            foreach (var d in Resources.FindObjectsOfTypeAll<global::Decal>())
            {
                if (!d.gameObject.scene.IsValid() || !d.name.Contains("ink_splat") || shown++ >= 3) continue;
                var t = d.transform;
                string Ray(Vector3 dir)
                {
                    return Physics.Raycast(t.position, dir, out var h, 30f, Physics.DefaultRaycastLayers, QueryTriggerInteraction.Ignore)
                        ? $"{h.distance:F2} ({h.collider.name} layer {h.collider.gameObject.layer})" : "none";
                }
                var card = t.Find("BendyVR_DecalCard");
                Log($"splat {d.name} at {t.position:F2} active={d.gameObject.activeInHierarchy} scale {t.lossyScale:F2} forward {t.forward:F2} up {t.up:F2} parent {t.parent?.name}; " +
                    $"hits: forward {Ray(t.forward)}, back {Ray(-t.forward)}, down {Ray(Vector3.down)}, up {Ray(Vector3.up)}; card {(card != null ? (card.position - t.position).ToString("F2") : "none")}; " +
                    $"projection {d.GetIl2CppType().FullName}");
            }

            foreach (var h in Resources.FindObjectsOfTypeAll<Holdable>())
            {
                if (!((Component)h).gameObject.scene.IsValid()) continue;
                try
                {
                    VRItemDock.HideHeldModel(h);
                    var m = h.m_HoldModel;
                    Log($"holdable {h.name}: held model {(m != null ? m.name + " layer " + m.gameObject.layer : "none")}");
                }
                catch (Exception e) { Log("holdable failed " + e.Message); }
                break;
            }
            Log("== done");
            yield return Wait(1f);
            Application.Quit();
        }

        /// <summary>Round 60: Alice's station taken by pointing, catching in mid-air, the inventory only near its bin.</summary>
        private static IEnumerator Round60()
        {
            Application.runInBackground = true;
            yield return LoadTestChapter("CH3");
            yield return Wait(6f);
            float ws = VRRig.WorldScale;
            var player = ((Component)GameManager.Instance.Player).transform;
            var eye = player.position + Vector3.up * 5f;

            foreach (var s in Resources.FindObjectsOfTypeAll<CH3WeaponStation>())
                if (((Component)s).gameObject.scene.IsValid())
                {
                    VRWeapon.AddStation(s);
                    var st = ((Component)s).transform;
                    try { Log("station from 2 m in front: " + VRWeapon.DebugStation(st.position + st.forward * 2f * ws + Vector3.up * ws, ws)); } catch (Exception e) { Log("station failed " + e); }
                    try { Log("station from 2 m behind: " + VRWeapon.DebugStation(st.position - st.forward * 2f * ws + Vector3.up * ws, ws)); } catch { }
                }

            string thrown = null; Vector3 spot = Vector3.zero;
            try { thrown = VRRegularInteractables.DebugThrowPast(eye + player.forward * 1.5f * ws - player.right * 0.6f * ws, player.right, out spot); } catch (Exception e) { Log("throw failed " + e); }
            if (thrown != null)
            {
                Log($"threw {thrown}; a closed hand far off: {VRRegularInteractables.DebugCatch(spot + Vector3.up * 2f * ws)}");
                string got = "-";
                for (int f = 0; f < 30 && got == "-"; f++)
                {
                    yield return null;
                    var r = VRRegularInteractables.DebugCatch(spot);
                    if (r.StartsWith("caught")) got = $"{r} after {f + 1} frames";
                    else if (f % 5 == 0) Log("  frame " + f + ": " + r);
                }
                Log("a closed hand in its path: " + got);
                VRRegularInteractables.DebugLand();
            }
            else Log("no loose prop to throw");

            var p = eye + player.forward * 3f;
            Log($"inventory near: 3 units ahead {VRItemDock.DebugNear(p, eye)}, 12 units below {VRItemDock.DebugNear(p - Vector3.up * 12f, eye)} (want False), 12 units above {VRItemDock.DebugNear(p + Vector3.up * 12f, eye)} (want False)");
            foreach (var b in Resources.FindObjectsOfTypeAll<CH3Dropbox>())
            {
                if (!((Component)b).gameObject.scene.IsValid()) continue;
                var bt = ((Component)b).transform;
                var at = bt.position;
                Log($"dropbox: from 3 m in front {VRItemDock.DebugNear(at, at + bt.forward * 3f * ws + Vector3.up * 1.6f * ws)}, from 3.5 m behind {VRItemDock.DebugNear(at, at - bt.forward * 3.5f * ws + Vector3.up * 1.6f * ws)}, from the floor below {VRItemDock.DebugNear(at, at - Vector3.up * 14f)} (want False)");
            }
            Log("== done");
            yield return Wait(1f);
            Application.Quit();
        }

        /// <summary>Round 59: the chapter 3 ending's fades, step by step.</summary>
        private static IEnumerator Round59()
        {
            string flag0 = File.ReadAllText(Path.Combine(ModPaths.Data, "BendyVR_dump.flag"));
            Application.runInBackground = true;
            yield return LoadTestChapter("CH3");
            yield return Wait(6f);
            Log($"frame pacing: vsync count {QualitySettings.vSyncCount}, frame rate cap {Application.targetFrameRate}, quality {QualitySettings.GetQualityLevel()} {QualitySettings.names[QualitySettings.GetQualityLevel()]}, fixed step {Time.fixedDeltaTime:F4}, max step {Time.maximumDeltaTime:F3}, pixel lights {QualitySettings.pixelLightCount}, shadows {QualitySettings.shadows} {QualitySettings.shadowResolution} dist {QualitySettings.shadowDistance} cascades {QualitySettings.shadowCascades}, lod bias {QualitySettings.lodBias}, msaa {QualitySettings.antiAliasing}, frames queued {QualitySettings.maxQueuedFrames}");
            foreach (var c in UnityEngine.Object.FindObjectsOfType<Camera>())
                Log($"camera {c.name}: on={c.enabled} active={c.gameObject.activeInHierarchy} target={(c.targetTexture != null ? c.targetTexture.width + "x" + c.targetTexture.height : "screen")} mask {c.cullingMask:X} depth {c.depth} clear {c.clearFlags} rect {c.pixelRect} far {c.farClipPlane} occlusion {c.useOcclusionCulling} path {c.actualRenderingPath} components {string.Join(",", System.Linq.Enumerable.Select(c.GetComponents<Behaviour>(), x => x.GetIl2CppType().Name + (x.enabled ? "" : "(off)")))}");
            foreach (var c in UnityEngine.Object.FindObjectsOfType<Camera>())
                if (c.name == "InvisibleCam")
                {
                    BendyVRMod.ShrinkWatcher(c);
                    yield return null; yield return null;
                    var probe = GameObject.CreatePrimitive(PrimitiveType.Cube);
                    probe.layer = 17;
                    probe.transform.position = c.transform.position + c.transform.forward * 5f;
                    yield return null; yield return null; yield return null;
                    var probeR = probe.GetComponent<Renderer>();
                    Log($"watcher now: target {c.targetTexture?.width}x{c.targetTexture?.height} path {c.renderingPath} on={c.enabled}; a thing in front of it on its layer is seen={probeR.isVisible}");
                    probe.transform.position = c.transform.position - c.transform.forward * 5f;
                    yield return null; yield return null; yield return null;
                    Log($"  and behind it seen={probeR.isVisible} (want False)");
                    UnityEngine.Object.Destroy(probe);
                }
            if (flag0.Contains("camsonly")) { Log("== done"); Application.Quit(); yield break; }
            CH3ClosingSequenceController end = null;
            foreach (var c in Resources.FindObjectsOfTypeAll<CH3ClosingSequenceController>()) if (((Component)c).gameObject.scene.IsValid()) end = c;
            if (end == null) { Log("no closing sequence"); Log("== done"); Application.Quit(); yield break; }
            VRSystem.FadeTrace = new List<string>();
            var gm = GameManager.Instance;
            string Blocker()
            {
                try { var g = gm.m_ScreenBlockerController.m_Blocker; return g == null ? "-" : $"{g.alpha:F2} shown={((Component)g).gameObject.activeInHierarchy}"; } catch { return "?"; }
            }
            void Flush() { foreach (var l in VRSystem.FadeTrace) Log("  " + l); VRSystem.FadeTrace.Clear(); }

            foreach (var step in new[] { "drop", "alice", "boris" })
            {
                Log($"== {step}, at {Time.time:F2}; blocker {Blocker()}");
                try
                {
                    if (step == "drop") end.DOLiftDrop();
                    else if (step == "alice") end.HandleAliceOnWaypointComplete(null, null);
                    else end.DOBorisPull();
                }
                catch (Exception e) { Log("  failed: " + e.Message); }
                Log($"  grabbing blocked={VRInput.GripBlocked}");
                for (int i = 0; i < 24; i++)
                {
                    yield return Wait(0.5f);
                    VRSystem.UpdatePendingFade();
                    Flush();
                    if (i % 2 == 1) Log($"  {Time.time:F1}: game blocker {Blocker()}, headset aims at {VRSystem.FadeAlpha:F0}");
                }
            }
            VRSystem.FadeTrace = null;
            Log("== done");
            yield return Wait(1f);
            Application.Quit();
        }

        /// <summary>Round 58: the objective card's timing and wrist, the lift buttons' glow, the gun's kick.</summary>
        private static IEnumerator Round58()
        {
            Application.runInBackground = true;
            yield return LoadTestChapter("CH3");
            yield return Wait(6f);
            var player = GameManager.Instance.Player;
            var head = new GameObject("TestHead").transform;
            VRRig.Head = head;
            var eye = ((Component)player).transform.position + Vector3.up * 5f;
            head.SetPositionAndRotation(eye, Quaternion.LookRotation(((Component)player).transform.forward, Vector3.up));
            float ws = VRRig.WorldScale;
            for (int s = 0; s < SceneManager.sceneCount; s++) VRSwitches.OnSceneLoaded(SceneManager.GetSceneAt(s));

            // The objective: no slide-in, twice the time on screen.
            float shown = Time.unscaledTime;
            try { GameManager.Instance.ShowObjective(ObjectiveDataVO.Create("OBJECTIVE", "FIND THE GEARS AND BRING THEM BACK", "", 3f, false, 0f)); }
            catch (Exception e) { Log("show failed " + e.Message); }
            ObjectivesController card = null;
            for (int f = 0; f < 30 && card == null; f++)
            {
                yield return null;
                foreach (var c in Resources.FindObjectsOfTypeAll<ObjectivesController>()) if (((Component)c).gameObject.scene.IsValid() && ((Component)c).gameObject.activeInHierarchy) card = c;
            }
            if (card != null)
            {
                try
                {
                    Log($"card: play-out delay {card.m_PlayoutDelay:F2} s, play-in delay {card.m_PlayInDelay:F2}; one frame in, the card is at scale {card.m_Visuals.localScale.x:F2}, slide {card.m_Visuals.anchoredPosition:F0} (rest {card.m_VisualsOriginPosition:F0})");
                }
                catch (Exception e) { Log("card read failed " + e.Message); }
                float gone = -1f;
                for (float until = Time.unscaledTime + 30f; Time.unscaledTime < until;)
                {
                    bool up;
                    try { up = card != null && ((Component)card).gameObject.activeInHierarchy; } catch { up = false; }
                    if (!up) { gone = Time.unscaledTime - shown; break; }
                    yield return null;
                }
                Log($"the card was up {gone:F1} s");

                var wrist = new GameObject("TestWrist").transform;
                wrist.SetPositionAndRotation(eye + (head.forward * 0.35f - Vector3.up * 0.3f) * ws,
                    Quaternion.LookRotation(head.right, -(Vector3.up - head.forward * 0.6f).normalized));
                try
                {
                    VRObjectives.TestShowObjective(card);
                    Log("objective " + VRObjectives.TestFaceFollow(0.1f));
                    head.rotation = Quaternion.AngleAxis(40f, Vector3.up) * head.rotation;
                    Log("head turned 40 degrees: objective " + VRObjectives.TestFaceFollow(0.6f));
                    head.rotation = Quaternion.AngleAxis(-40f, Vector3.up) * head.rotation;
                    foreach (var age in new[] { 0.5f, 1.5f, 2.5f }) Log("objective " + VRObjectives.TestPlaceObjective(wrist, age));
                    Log("wrist: " + VRObjectives.TestWristTurn(wrist));
                }
                catch (Exception e) { Log("objective failed " + e); }
            }
            else Log("no card");

            // A lift button: looking at it does nothing; pressing it lights it the game's way, for a moment.
            foreach (var i in Resources.FindObjectsOfTypeAll<Interactable>())
            {
                if (!((Component)i).gameObject.scene.IsValid() || !VRTouchables.IsLit(i)) continue;
                try
                {
                    i.InteractEnter();
                    Log($"lift button {i.name}: looked at, highlighted={i.isHighlighted} (want False)");
                    Log($"  looked at, game highlight {VRTouchables.DebugLit(i)}");
                    i.InteractExit();
                    Log("  pressed: " + VRTouchables.DebugPress(i));
                }
                catch (Exception e) { Log("lift button failed " + e); }
                for (float until = Time.unscaledTime + 0.5f; Time.unscaledTime < until;) { VRTouchables.Update(); yield return null; }
                try { i.InteractExit(); VRTouchables.Update(); Log($"  the pointer leaving at 0.5 s: still lit {VRTouchables.DebugLit(i)} (want 1)"); } catch { }
                for (float until = Time.unscaledTime + 0.8f; Time.unscaledTime < until;) { VRTouchables.Update(); yield return null; }
                try { Log($"  1.3 s after: lit {VRTouchables.DebugLit(i)} (want 0); pressed again: {VRTouchables.DebugPress(i)}"); } catch { }
                break;
            }

            // The gun's kick: one hand twice as hard, no change with two.
            GunWeapon gun = null;
            foreach (var g in Resources.FindObjectsOfTypeAll<GunWeapon>()) if (((Component)g).gameObject.scene.IsValid()) gun = g;
            if (gun != null)
            {
                try
                {
                    ((Component)gun).gameObject.SetActive(true);
                    if (gun.m_Interaction != null) gun.m_Interaction.SetActive(true);
                    Log("take: " + VRWeapon.DebugTakeGun(gun, Hand.Right));
                }
                catch (Exception e) { Log("take failed: " + e); }
                yield return Wait(1f);
                try { Log("kick " + VRWeapon.DebugKick(false)); Log("kick " + VRWeapon.DebugKick(true)); } catch (Exception e) { Log("kick failed: " + e); }
            }
            Log("== done");
            yield return Wait(1f);
            Application.Quit();
        }

        /// <summary>Round 56: the gun's feel: recoil, two hands, a thrown gun's turn, thrown and picked-up magazines.</summary>
        private static IEnumerator Round56()
        {
            Application.runInBackground = true;
            VRGuns.Testing = true;
            yield return LoadTestChapter("CH3");
            yield return Wait(4f);
            var player = GameManager.Instance.Player;
            var head = new GameObject("TestHead").transform;
            VRRig.Head = head;
            var eye = ((Component)player).transform.position + Vector3.up * 5f;
            head.SetPositionAndRotation(eye, Quaternion.LookRotation(((Component)player).transform.forward, Vector3.up));
            float ws = VRRig.WorldScale;
            GunWeapon gun = null;
            foreach (var g in Resources.FindObjectsOfTypeAll<GunWeapon>()) if (((Component)g).gameObject.scene.IsValid()) gun = g;
            if (gun == null) { Log("no gun"); Log("== done"); Application.Quit(); yield break; }
            try
            {
                ((Component)gun).gameObject.SetActive(true);
                if (gun.m_Interaction != null) gun.m_Interaction.SetActive(true);
                Log("take: " + VRWeapon.DebugTakeGun(gun, Hand.Right));
            }
            catch (Exception e) { Log("take failed: " + e); }
            yield return Wait(1f);
            var palm = eye + (head.forward * 0.4f - Vector3.up * 0.25f + head.right * 0.15f) * ws;
            try { Log("held: " + VRWeapon.DebugHoldGun(palm, head.forward, Vector3.up)); } catch (Exception e) { Log("hold failed: " + e); }

            try { Log("kick " + VRWeapon.DebugKick(false)); Log("kick " + VRWeapon.DebugKick(true)); } catch (Exception e) { Log("kick failed: " + e); }
            try
            {
                Log("front hand up 10 cm: " + VRWeapon.DebugSteady(palm, head.forward, Vector3.up, 0.35f, palm + (head.forward * 0.35f + Vector3.up * 0.05f) * ws));
                Log("front hand pulled a metre away: " + VRWeapon.DebugSteady(palm, head.forward, Vector3.up, 0.35f, palm + (head.forward * 0.6f - head.right * 0.8f) * ws));
                Log("front hand left 15 cm: " + VRWeapon.DebugSteady(palm, head.forward, Vector3.up, 0.35f, palm + (head.forward * 0.35f - head.right * 0.15f - Vector3.up * 0.05f) * ws));
            }
            catch (Exception e) { Log("steady failed: " + e); }
            try
            {
                Log("thrown, flicked: " + VRWeapon.DebugThrowGun(palm, Quaternion.LookRotation(head.forward, Vector3.up), (head.forward * 4f + Vector3.up) * ws, head.right * 6f));
                Log("thrown, no turn: " + VRWeapon.DebugThrowGun(palm, Quaternion.LookRotation(head.forward, Vector3.up), (head.forward * 4f + Vector3.up) * ws, Vector3.zero));
                VRWeapon.DebugHoldGun(palm, head.forward, Vector3.up);
            }
            catch (Exception e) { Log("throw failed: " + e); }

            // A shot lights the muzzle.
            try { gun.m_ClipCount = gun.m_ClipMax; gun.OnAttack(); Log($"one round fired by the game: clip {gun.m_ClipCount}"); Log($"after a shot: muzzle light on={GameObject.Find("BendyVR_MuzzleFlash")?.GetComponent<Light>()?.enabled}"); }
            catch (Exception e) { Log("fire failed: " + e); }
            for (float until = Time.unscaledTime + 0.3f; Time.unscaledTime < until;) { VRGuns.Update(); yield return null; }
            Log($"0.3 s later the light is on={GameObject.Find("BendyVR_MuzzleFlash")?.GetComponent<Light>()?.enabled} (want False)");

            // Magazines: ejected keeps its rounds; thrown flies like a thrown prop and falls at the world's gravity.
            try { gun.m_ClipCount = 11; VRGunMag.Eject(Hand.Right); Log($"ejected with 11 left: magazine holds {VRGunMag.DebugLastRounds}, gun {gun.m_ClipCount}"); }
            catch (Exception e) { Log("eject failed: " + e); }
            Vector3 start = Vector3.zero;
            try
            {
                start = palm + head.forward * 0.2f * ws + Vector3.up * 0.4f * ws;
                Log("magazine " + VRGunMag.DebugThrowMag(Hand.Left, start, Vector3.up * 0.01f * ws));
            }
            catch (Exception e) { Log("mag throw failed: " + e); }
            float t0 = Time.time;
            for (float until = Time.unscaledTime + 0.25f; Time.unscaledTime < until;) { VRGunMag.Update(); yield return null; }
            try
            {
                float t = Time.time - t0;
                float fell = (start.y - VRGunMag.DebugLastLoose.y) / ws;
                Log($"dropped magazine fell {fell:F2} m in {t:F2} s (real gravity: {0.5f * 9.81f * t * t:F2} m; Unity's alone would be {0.5f * 9.81f * t * t / ws:F2})");
            }
            catch (Exception e) { Log("fall failed: " + e); }
            try { Log("magazine " + VRGunMag.DebugThrowMag(Hand.Left, start, head.forward * 3f * ws)); } catch (Exception e) { Log("mag throw failed: " + e); }
            for (float until = Time.unscaledTime + 0.2f; Time.unscaledTime < until;) { VRGunMag.Update(); yield return null; }
            try { Log($"thrown one went {Vector3.Dot(VRGunMag.DebugLastLoose - start, head.forward) / ws:F2} m forward in 0.2 s (want ~0.7); loose now {VRGunMag.DebugLooseCount}"); } catch { }
            yield return Wait(2f);
            try { Log("picked up and in: " + VRGunMag.DebugPickUpAndInsert(Hand.Left) + " (want 18, a fresh one)"); } catch (Exception e) { Log("pick up failed: " + e); }
            try { Log("state: " + VRGunMag.DebugState()); } catch { }
            Log("== done");
            yield return Wait(1f);
            Application.Quit();
        }

        /// <summary>Round 54: the gun in the hand and its magazine, the holster's reach, the objective on the wrist.</summary>
        private static IEnumerator Round54()
        {
            Application.runInBackground = true;
            yield return LoadTestChapter("CH3");
            yield return Wait(4f);
            var player = GameManager.Instance.Player;
            var head = new GameObject("TestHead").transform;
            VRRig.Head = head;
            var eye = ((Component)player).transform.position + Vector3.up * 5f;
            head.SetPositionAndRotation(eye, Quaternion.LookRotation(((Component)player).transform.forward, Vector3.up));
            float ws = VRRig.WorldScale;

            // The holster: a hand in front of the face, beside the head and over the shoulder all reach it.
            Log($"holster: face {VRHolster.Contains(eye + head.forward * 0.15f * ws)}, top of head {VRHolster.Contains(eye + Vector3.up * 0.15f * ws)}, " +
                $"shoulder {VRHolster.Contains(eye + head.right * 0.25f * ws - Vector3.up * 0.15f * ws)}, chest {VRHolster.Contains(eye - Vector3.up * 0.45f * ws + head.forward * 0.2f * ws)} (want false), " +
                $"arm's length {VRHolster.Contains(eye + head.forward * 0.55f * ws)} (want false)");

            // The objective: placed once in front of you, then on the back of the wrist, facing you, top edge away.
            ObjectivesController card = null;
            try { GameManager.Instance.ShowObjective(ObjectiveDataVO.Create("OBJECTIVE", "FIND THE GEARS AND BRING THEM BACK", "", 0f, true, 0f)); }
            catch (Exception e) { Log("show failed " + e.Message); }
            yield return Wait(3f);
            foreach (var c in Resources.FindObjectsOfTypeAll<ObjectivesController>()) if (((Component)c).gameObject.scene.IsValid()) card = c;
            if (card != null)
            {
                // A left hand raised to look at like a watch: fingers to the right, back of the hand up toward the eyes.
                var wrist = new GameObject("TestWrist").transform;
                wrist.SetPositionAndRotation(eye + (head.forward * 0.35f - Vector3.up * 0.3f) * ws,
                    Quaternion.LookRotation(head.right, -(Vector3.up - head.forward * 0.6f).normalized));
                try
                {
                    VRObjectives.TestShowObjective(card);
                    foreach (var age in new[] { 0.1f, 0.3f, 0.7f, 1.3f, 5f })
                        Log("objective " + VRObjectives.TestPlaceObjective(wrist, age));
                }
                catch (Exception e) { Log("objective failed " + e); }
            }

            // The tommy gun: taken by hand, held, its magazine out and a new one in.
            GunWeapon gun = null;
            foreach (var g in Resources.FindObjectsOfTypeAll<GunWeapon>()) if (((Component)g).gameObject.scene.IsValid()) gun = g;
            if (gun != null)
            {
                try
                {
                    ((Component)gun).gameObject.SetActive(true);
                    if (gun.m_Interaction != null) gun.m_Interaction.SetActive(true);
                    Log("take: " + VRWeapon.DebugTakeGun(gun, Hand.Right));
                }
                catch (Exception e) { Log("take failed: " + e); }
                yield return Wait(1f);
                var palm = eye + (head.forward * 0.4f - Vector3.up * 0.25f + head.right * 0.15f) * ws;
                try
                {
                    Log("held: " + VRWeapon.DebugHoldGun(palm, head.forward, Vector3.up));
                    Log("magazine: " + VRGunMag.DebugState());
                }
                catch (Exception e) { Log("hold failed: " + e); }
                foreach (var r in ((Component)gun).GetComponentsInChildren<Renderer>(true)) r.gameObject.layer = 0; // seen by the test camera
                var marker = GameObject.CreatePrimitive(PrimitiveType.Sphere);
                UnityEngine.Object.Destroy(marker.GetComponent<Collider>());
                marker.transform.position = palm;
                marker.transform.localScale = Vector3.one * 0.03f * ws;
                yield return Shot("gun_side", palm - head.right * 0.7f * ws + head.forward * 0.1f * ws, palm + head.forward * 0.1f * ws);
                yield return Shot("gun_view", eye, palm + head.forward * 0.3f * ws);
                try
                {
                    try { VRGunMag.Eject(Hand.Right); } catch (Exception e) { Log("  eject note: " + e.Message); }
                    Log("ejected: " + VRGunMag.DebugState());
                }
                catch (Exception e) { Log("eject failed: " + e); }
                yield return Shot("gun_empty", palm - head.right * 0.7f * ws + head.forward * 0.1f * ws, palm + head.forward * 0.1f * ws);
                for (int i = 0; i < 6; i++) { try { gun.OnAttack(); } catch { } yield return Wait(0.2f); }
                Log($"after six pulls of the trigger empty: reloading={gun.m_IsReloading} clip {gun.m_ClipCount} (want no reload, 0)");
                try { Log("reload: " + VRGunMag.DebugReload(Hand.Left) + "; " + VRGunMag.DebugState()); }
                catch (Exception e) { Log("reload failed: " + e); }
                for (int i = 0; i < 3; i++) { try { gun.OnAttack(); } catch { } yield return Wait(0.2f); }
                Log($"after three shots: clip {gun.m_ClipCount}");
            }
            else Log("no gun");

            Log("== done");
            yield return Wait(2f);
            Application.Quit();
        }

        /// <summary>The guns' parts: what can be held, where the magazine is, and which way it points.</summary>
        private static IEnumerator GunDump()
        {
            Application.runInBackground = true;
            yield return LoadTestChapter("CH3");
            yield return Wait(4f);
            var player = GameManager.Instance.Player;
            Transform wp = null;
            try { wp = player.WeaponParent; Log($"weapon parent {TPath(wp)} active={wp.gameObject.activeInHierarchy}"); } catch (Exception e) { Log("no weapon parent " + e.Message); }
            foreach (var g in Resources.FindObjectsOfTypeAll<GunWeapon>())
            {
                if (!((Component)g).gameObject.scene.IsValid()) continue;
                var gt = ((Component)g).transform;
                Log($"gun {TPath(gt)} active={gt.gameObject.activeInHierarchy} clip {g.m_ClipCount}/{g.m_ClipMax} reloadMax {g.m_ReloadMax} rate {g.m_FireRate} range {g.m_WeaponRange} model {(g.m_WeaponModel != null ? g.m_WeaponModel.name : "-")}");
                if (wp != null) Log($"  in weapon parent: pos {wp.InverseTransformPoint(gt.position):F3} rot {(Quaternion.Inverse(wp.rotation) * gt.rotation).eulerAngles:F1} scale {gt.lossyScale:F3}");
                if (g.m_Bullets != null)
                {
                    var b = ((Component)g.m_Bullets).transform;
                    Log($"  bullets {b.name}: local to gun pos {gt.InverseTransformPoint(b.position):F3} forward {gt.InverseTransformDirection(b.forward):F2}");
                }
                foreach (var t in gt.GetComponentsInChildren<Transform>(true))
                {
                    string line = $"  {TPath(t).Replace(TPath(gt), "")} pos {gt.InverseTransformPoint(t.position):F3} active={t.gameObject.activeSelf}";
                    var mf = t.GetComponent<MeshFilter>();
                    var r = t.GetComponent<Renderer>();
                    var sk = t.GetComponent<SkinnedMeshRenderer>();
                    Mesh m = mf != null ? mf.sharedMesh : sk != null ? sk.sharedMesh : null;
                    if (m != null)
                    {
                        var bb = m.bounds;
                        line += $" mesh {m.name} readable={m.isReadable} verts {m.vertexCount} local bounds c {bb.center:F3} s {bb.size:F3} renderer={(r != null ? r.enabled.ToString() : "-")} layer {t.gameObject.layer}";
                        if (r != null) line += $" world bounds in gun c {gt.InverseTransformPoint(r.bounds.center):F3}";
                    }
                    Log(line);
                    if (m != null && m.isReadable)
                    {
                        // A side profile: along the barrel (gun z) in bins, how far up and down the shape reaches.
                        var v = m.vertices;
                        var lo = new float[24]; var hi = new float[24];
                        for (int i = 0; i < 24; i++) { lo[i] = float.MaxValue; hi[i] = float.MinValue; }
                        float zmin = float.MaxValue, zmax = float.MinValue;
                        var gp = new Vector3[v.Length];
                        for (int i = 0; i < v.Length; i++) { gp[i] = gt.InverseTransformPoint(t.TransformPoint(v[i])); zmin = Mathf.Min(zmin, gp[i].z); zmax = Mathf.Max(zmax, gp[i].z); }
                        for (int i = 0; i < v.Length; i++)
                        {
                            int bin = Mathf.Clamp((int)((gp[i].z - zmin) / Mathf.Max(1e-5f, zmax - zmin) * 24f), 0, 23);
                            lo[bin] = Mathf.Min(lo[bin], gp[i].y); hi[bin] = Mathf.Max(hi[bin], gp[i].y);
                        }
                        var sb = new System.Text.StringBuilder($"    profile z {zmin:F3}..{zmax:F3}: ");
                        for (int i = 0; i < 24; i++) sb.Append($"[{i}: {lo[i]:F3}..{hi[i]:F3}] ");
                        Log(sb.ToString());
                        // Every vertex, sorted along the barrel, in gun space.
                        var order = new List<Vector3>(gp);
                        order.Sort((a, c) => a.z.CompareTo(c.z));
                        var vb = new System.Text.StringBuilder("    verts (z,y,x): ");
                        foreach (var q in order) vb.Append($"{q.z:F2},{q.y:F2},{q.x:F2} ");
                        Log(vb.ToString());
                        Log($"    submeshes {m.subMeshCount} triangles {m.triangles.Length / 3}");
                        // A side view of the gun.
                        gt.gameObject.SetActive(true);
                        var side = gt.position + gt.TransformDirection(new Vector3(-0.3f, 0.3f, 0.1f));
                        shotFrom = side + gt.right * -6f;
                        shotAt = side;
                    }
                }
            }
            if (shotFrom != Vector3.zero) yield return Shot("tommy_side", shotFrom, shotAt);
            Log("== done");
            yield return Wait(1f);
            Application.Quit();
        }

        private static Vector3 shotFrom, shotAt;

        private static string TPath(Transform t)
        {
            var s = t.name;
            for (var p = t.parent; p != null; p = p.parent) s = p.name + "/" + s;
            return s;
        }

        /// <summary>Round 53: the objective's flight to the wrist, the bin filled item by item, thrown props, the puzzle door, the syringe.</summary>
        private static IEnumerator Round53()
        {
            Application.runInBackground = true;
            yield return LoadTestChapter("CH3");
            yield return Wait(4f);
            for (int i = 0; i < SceneManager.sceneCount; i++)
            {
                var sc = SceneManager.GetSceneAt(i);
                VRChapter3Tasks.OnSceneLoaded(sc); VRSwitches.OnSceneLoaded(sc);
            }
            VRChapter3.OnSceneLoaded();
            var player = GameManager.Instance.Player;
            var head = new GameObject("TestHead").transform;
            VRRig.Head = head;
            var eye = ((Component)player).transform.position + Vector3.up * 5f;
            head.SetPositionAndRotation(eye, Quaternion.LookRotation(((Component)player).transform.forward, Vector3.up));
            float ws = VRRig.WorldScale;

            // The objective: in front of the face, then flown down to the wrist.
            ObjectivesController card = null;
            try { GameManager.Instance.ShowObjective(ObjectiveDataVO.Create("OBJECTIVE", "FIND THE GEARS AND BRING THEM BACK", "", 0f, true, 0f)); }
            catch (Exception e) { Log("show failed " + e.Message); }
            yield return Wait(3f);
            foreach (var c in Resources.FindObjectsOfTypeAll<ObjectivesController>()) if (((Component)c).gameObject.scene.IsValid()) card = c;
            if (card != null)
            {
                var wrist = new GameObject("TestWrist").transform;
                wrist.SetPositionAndRotation(eye + (head.forward * 0.35f - Vector3.up * 0.35f - head.right * 0.15f) * ws,
                    Quaternion.LookRotation(head.forward, -head.forward + Vector3.up));
                try
                {
                    VRObjectives.TestShowObjective(card);
                    foreach (var age in new[] { 0.5f, 2.9f, 3.3f, 3.7f, 10f }) Log("objective " + VRObjectives.TestPlaceObjective(wrist, age));
                }
                catch (Exception e) { Log("objective failed " + e); }
                yield return Wait(0.5f);
                yield return Shot("objective_wrist", eye - head.forward * 0.2f * ws, wrist.position);
            }
            else Log("no objective card");

            // The bin, while carrying gathered gears: shortcuts step aside, each gear goes in by hand.
            MeleeWeapon axe = null;
            foreach (var w in Resources.FindObjectsOfTypeAll<BaseWeapon>())
            {
                if (!((Component)w).gameObject.scene.IsValid()) continue;
                Log($"weapon in level: {w.name}");
                if (w.name.StartsWith("Weapon_Axe")) axe = w.TryCast<MeleeWeapon>();
                if (w.name.StartsWith("Weapon_InkTool"))
                {
                    try
                    {
                        var stand = new GameObject("TestHand").transform;
                        stand.position = eye + head.forward * 0.5f * ws;
                        Log("syringe held: " + VRWeapon.DebugHold(w.TryCast<MeleeWeapon>(), stand, stand.position, head.forward, Vector3.up));
                    }
                    catch (Exception e) { Log("syringe failed: " + e.Message); }
                }
            }
            CH3WeaponStationController station = null;
            foreach (var c in Resources.FindObjectsOfTypeAll<CH3WeaponStationController>()) if (((Component)c).gameObject.scene.IsValid()) station = c;
            if (station != null && station.m_Dropbox != null && axe != null)
            {
                var box = station.m_Dropbox;
                int took = 0;
                try
                {
                    station.ActivateDropbox();
                    box.add_OnInteracted(Il2CppInterop.Runtime.DelegateSupport.ConvertDelegate<Il2CppSystem.EventHandler>(
                        new Action<Il2CppSystem.Object, Il2CppSystem.EventArgs>((s, e) => { took++; })));
                    foreach (var g in Resources.FindObjectsOfTypeAll<CH3GearPanel>()) if (((Component)g).gameObject.scene.IsValid()) { VRItemDock.AddDelivery("gears", g.m_Gear); break; }
                    VRItemDock.DebugCarry("gears");
                    Log($"carrying: {VRItemDock.DebugGroups()}");
                    var c = ((Component)box).GetComponent<Collider>();
                    VRChapter3Tasks.DebugWeaponAt(c != null ? c.bounds.center : ((Component)box).transform.position, axe);
                    Log($"weapon put in while carrying: dropbox acted {took} times (want 0)");
                }
                catch (Exception e) { Log("dropbox failed: " + e); }
                yield return Wait(1.2f);
                try { Log("placing by hand: " + VRItemDock.DebugDeliverOneByOne("gears", () => took > 0) + $" dropbox acted {took} times (want 1)"); }
                catch (Exception e) { Log("deliver failed: " + e); }
            }
            else Log("no dropbox");

            // A thrown prop wakes the one it lands on.
            for (int i = 0; i < SceneManager.sceneCount; i++) VRRegularInteractables.RegisterSceneProps(SceneManager.GetSceneAt(i));
            try { Log(VRRegularInteractables.DebugThrowAtNeighbour()); } catch (Exception e) { Log("throw failed: " + e); }
            for (int f = 0; f < 40; f++)
            {
                try { var st = VRRegularInteractables.DebugKnockStep(); if (f < 6 || f % 10 == 0) Log($"  frame {f}: {st}"); } catch (Exception e) { Log("  step failed " + e.Message); }
                yield return null;
            }
            Log("thrown: " + VRRegularInteractables.DebugThrowResult());

            // The ink pressure puzzles' doors and cores.
            foreach (var p in Resources.FindObjectsOfTypeAll<CH3InkPressurePuzzle>())
            {
                if (!((Component)p).gameObject.scene.IsValid()) continue;
                try
                {
                    var door = p.m_Door; var core = p.m_Collectable;
                    Log($"puzzle {p.name}: door {(door != null ? door.name : "-")} waiting={(door != null && door.Active)} lid={VRHingedLids.IsLid(door)}; core {(core != null ? core.name : "-")} kind={VRRegularInteractables.DebugKindOf(core)} valve={VRValves.IsValve(core)}");
                    if (door == null) continue;
                    Log("  before solving: " + VRHingedLids.DebugSwingDoor(door, 60f));
                    // As the last valve turn does when the puzzle is solved.
                    p.DisableInteraction();
                    door.SetShimmerActiveState(true);
                    var pz = p;
                    door.add_OnInteracted(Il2CppInterop.Runtime.DelegateSupport.ConvertDelegate<Il2CppSystem.EventHandler>(
                        new Action<Il2CppSystem.Object, Il2CppSystem.EventArgs>((s, e) => { Log("  door handler ran"); pz.HandleDoorOnInteracted(s, e); })));
                    Log($"  solved: door waiting={door.Active}");
                    Log("  swung to 60: " + VRHingedLids.DebugSwingDoor(door, 60f) + $", core now kind={VRRegularInteractables.DebugKindOf(core)} valve={VRValves.IsValve(core)}");
                }
                catch (Exception e) { Log("puzzle failed: " + e); }
            }

            Log("== done");
            yield return Wait(2f);
            Application.Quit();
        }

        /// <summary>Round 52: objective in front of the face, delayed fades, the dropbox, the call button, Boris's soup.</summary>
        private static IEnumerator Round52()
        {
            Application.runInBackground = true;
            yield return LoadTestChapter("CH3");
            yield return Wait(4f);
            for (int i = 0; i < SceneManager.sceneCount; i++)
            {
                var sc = SceneManager.GetSceneAt(i);
                VRChapter3Tasks.OnSceneLoaded(sc); VRSwitches.OnSceneLoaded(sc);
            }
            VRChapter3.OnSceneLoaded();
            var player = GameManager.Instance.Player;
            var head = new GameObject("TestHead").transform;
            VRRig.Head = head;
            var eye = ((Component)player).transform.position + Vector3.up * 5f;
            head.SetPositionAndRotation(eye, Quaternion.LookRotation(((Component)player).transform.forward, Vector3.up));

            // The objective, in front of the face.
            ObjectivesController card = null;
            try
            {
                GameManager.Instance.ShowObjective(ObjectiveDataVO.Create("OBJECTIVE", "FIND THE GEARS AND BRING THEM BACK", "", 0f, true, 0f));
            }
            catch (Exception e) { Log("show failed " + e.Message); }
            yield return Wait(0.3f);
            foreach (var c in Resources.FindObjectsOfTypeAll<ObjectivesController>()) if (((Component)c).gameObject.scene.IsValid()) card = c;
            if (card != null)
            {
                try { VRObjectives.TestShowObjective(card); Log("objective: " + VRObjectives.DebugObjectivePanel()); } catch (Exception e) { Log("objective failed " + e); }
                for (int k = 0; k < 6; k++)
                {
                    yield return Wait(0.5f);
                    try { Log($"  t={(k + 1) * 0.5f:F1} " + VRObjectives.DebugObjectivePicture()); } catch (Exception e) { Log("picture failed " + e.Message); }
                }
                yield return Shot("objective_face", eye - head.forward * 0.3f, eye + head.forward * 3f - Vector3.up * 0.3f);
            }
            else Log("no objective card");

            // A fade the game starts after a delay waits for it.
            try
            {
                GameManager.Instance.ShowScreenBlocker(0.3f, 1.5f, null);
                Log($"blocker asked for in 1.5 s: headset fade waiting={VRSystem.DebugPendingFade}");
            }
            catch (Exception e) { Log("fade failed " + e.Message); }
            yield return Wait(2f);
            Log($"2 s later: still waiting={VRSystem.DebugPendingFade}");
            try { GameManager.Instance.HideScreenBlocker(0.2f, 0f, null); } catch { }

            // The dropbox, while carrying something gathered for it.
            MeleeWeapon axe = null;
            foreach (var w in Resources.FindObjectsOfTypeAll<BaseWeapon>())
                if (((Component)w).gameObject.scene.IsValid() && w.name.StartsWith("Weapon_Axe")) axe = w.TryCast<MeleeWeapon>();
            CH3WeaponStationController station = null;
            foreach (var c in Resources.FindObjectsOfTypeAll<CH3WeaponStationController>()) if (((Component)c).gameObject.scene.IsValid()) station = c;
            if (station != null && station.m_Dropbox != null && axe != null)
            {
                var box = station.m_Dropbox;
                bool took = false;
                try
                {
                    Log($"dropbox before: waiting={box.Active}");
                    station.ActivateDropbox();
                    box.add_OnInteracted(Il2CppInterop.Runtime.DelegateSupport.ConvertDelegate<Il2CppSystem.EventHandler>(
                        new Action<Il2CppSystem.Object, Il2CppSystem.EventArgs>((s, e) => { took = true; })));
                    foreach (var g in Resources.FindObjectsOfTypeAll<CH3GearPanel>()) if (((Component)g).gameObject.scene.IsValid()) { VRItemDock.AddDelivery("gears", g.m_Gear); break; }
                    Log($"carrying a gear: {VRItemDock.DebugCarry("gears")}; {VRItemDock.DebugGroups()}; dropbox now a dock slot={VRItemDock.IsSlot(box)} waiting={box.Active}");
                    var c = ((Component)box).GetComponent<Collider>();
                    var at = c != null ? c.bounds.center : ((Component)box).transform.position;
                    Log($"dropbox shape {(c != null ? c.GetIl2CppType().Name + " " + c.bounds.size.ToString("F2") : "none")}");
                    VRChapter3Tasks.DebugWeaponAt(at, axe);
                }
                catch (Exception e) { Log("dropbox failed: " + e); }
                yield return Wait(1f);
                Log($"weapon put in: the dropbox took it={took}; {VRItemDock.DebugGroups()}");
            }
            else Log("no dropbox");

            // The call button.
            foreach (var i in Resources.FindObjectsOfTypeAll<Interactable>())
                if (((Component)i).gameObject.scene.IsValid() && ((Component)i).name == "ButtonInteractable")
                {
                    var r = ((Component)i).GetComponentInChildren<Renderer>();
                    Log($"call button waiting={i.Active} touchable={VRTouchables.IsTouchable(i)} size {(r != null ? r.bounds.size.ToString("F2") : "-")} {VRTouchables.DebugPress(i)}");
                    break;
                }

            // Boris's soup.
            try
            {
                CH3SafehouseController sh = null;
                foreach (var c in Resources.FindObjectsOfTypeAll<CH3SafehouseController>()) if (((Component)c).gameObject.scene.IsValid()) sh = c;
                bool given = false;
                sh.m_BorisBowl.add_OnInteracted(Il2CppInterop.Runtime.DelegateSupport.ConvertDelegate<Il2CppSystem.EventHandler>(
                    new Action<Il2CppSystem.Object, Il2CppSystem.EventArgs>((s, e) => { given = true; })));
                sh.m_CarryBowl.SetActive(true);
                sh.m_BorisBowl.SetActive(true);
                Log("soup: " + VRChapter3.DebugPour() + $", Boris's bowl got it={given}");
                sh.m_CarryBowl.SetActive(false);
            }
            catch (Exception e) { Log("soup failed: " + e); }

            Log("== done");
            yield return Wait(2f);
            Application.Quit();
        }

        private static string Pose(Transform t) =>
            t == null ? "null" : $"{PathOf(t)} pos={V(t.position)} local={V(t.localPosition)} euler={V(t.localEulerAngles)} worldEuler={V(t.eulerAngles)} active={t.gameObject.activeInHierarchy}";

        /// <summary>Chapter 3 in motion: the soup bowl, the toolbox lever, the flashlight and a hiding closet.</summary>
        private static IEnumerator Survey41b()
        {
            Application.runInBackground = true;
            yield return LoadTestChapter("CH3");
            yield return Wait(4f);
            PlayerController player = null;
            try
            {
                player = GameManager.Instance.Player;
                Log("weapon parent " + Pose(player.WeaponParent));
                Log("hand container " + Pose(player.m_HandContainer));
                Log("camera container " + Pose(player.m_CameraContainer));
                CH3SafehouseController sc = null;
                foreach (var c in Resources.FindObjectsOfTypeAll<CH3SafehouseController>()) if (((Component)c).gameObject.scene.IsValid()) sc = c;
                if (sc != null)
                {
                    Log("carry bowl " + Pose(sc.m_CarryBowl != null ? sc.m_CarryBowl.transform : null));
                    var tb = sc.m_Toolbox;
                    if (tb != null)
                    {
                        var b = new Bounds(); bool any = false;
                        foreach (var r in ((Component)tb).GetComponentsInChildren<Renderer>(true)) { if (!any) { b = r.bounds; any = true; } else b.Encapsulate(r.bounds); }
                        Log($"toolbox {PathOf(((Component)tb).transform)} active={tb.Active} lid={Pose(tb.m_Lid)} bounds {Box(b)}");
                    }
                    var lev = sc.m_SafehouseLever;
                    if (lev != null)
                    {
                        Log($"safehouse lever: handle={(lev.m_Handle != null ? Pose(((Component)lev.m_Handle).transform) + " on=" + lev.m_Handle.Active : "null")} panel={(lev.m_Panel != null ? PathOf(((Component)lev.m_Panel).transform) + " on=" + lev.m_Panel.Active : "null")} lever={(lev.m_Lever != null ? Pose(lev.m_Lever.transform) : "null")}");
                        if (lev.m_Lever != null) Log("  lever interactables: " + string.Join(", ", lev.m_Lever.GetComponentsInChildren<Interactable>(true).Select(x => PathOf(((Component)x).transform) + " on=" + x.Active)));
                    }
                }
            }
            catch (Exception e) { Log("safehouse failed: " + e); }

            // The flashlight, equipped.
            try
            {
                foreach (var f in Resources.FindObjectsOfTypeAll<CH3Flashlight>())
                {
                    if (!((Component)f).gameObject.scene.IsValid()) continue;
                    Log("flashlight before " + Pose(((Component)f).transform) + " lights=" + (f.m_Lights != null ? f.m_Lights.Count : -1));
                    f.Equip();
                    Log("flashlight after " + Pose(((Component)f).transform));
                    var sb = new StringBuilder();
                    foreach (var r in ((Component)f).GetComponentsInChildren<Renderer>(true)) sb.Append($"[{Pose(r.transform)} bounds {Box(r.bounds)}] ");
                    Log("  renderers " + sb);
                    if (f.m_Lights != null) foreach (var l in f.m_Lights) Log($"  light {Pose(l.transform)} forward={V(l.transform.forward)} type={l.type} enabled={l.enabled}");
                    Log("  weapon game object " + (player.WeaponGameObject != null ? PathOf(player.WeaponGameObject.transform) : "none"));
                    break;
                }
            }
            catch (Exception e) { Log("flashlight failed: " + e); }

            // A closet, entered and left.
            LittleMiracleStationController st = null;
            try
            {
                float best = float.MaxValue;
                var pp = ((Component)player).transform.position;
                foreach (var c in Resources.FindObjectsOfTypeAll<LittleMiracleStationController>())
                {
                    if (!((Component)c).gameObject.scene.IsValid() || !((Component)c).gameObject.activeInHierarchy) continue;
                    float d = Vector3.Distance(((Component)c).transform.position, pp);
                    if (d < best) { best = d; st = c; }
                }
                if (st != null)
                {
                    Log("station " + Pose(((Component)st).transform));
                    Log("  door " + Pose(st.m_Door));
                    foreach (var mf in st.m_Door.GetComponentsInChildren<MeshFilter>(true))
                        Log($"  door mesh {mf.name} bounds {(mf.sharedMesh != null ? mf.sharedMesh.bounds.ToString("F2") : "-")} meshLocal={V(st.m_Door.InverseTransformPoint(mf.transform.position))} static={(mf.GetComponent<MeshRenderer>() != null && mf.GetComponent<MeshRenderer>().isPartOfStaticBatch)}");
                    foreach (var c in st.m_Door.GetComponentsInChildren<Collider>(true)) Log($"  door collider {PathOf(c.transform)} {c.GetIl2CppType().Name} trigger={c.isTrigger} layer={c.gameObject.layer} {Box(c.bounds)}");
                    Log("  door interactable " + (st.m_DoorInteractable != null ? PathOf(((Component)st.m_DoorInteractable).transform) + " on=" + st.m_DoorInteractable.Active : "null"));
                    Log("  hide " + Pose(st.m_HidePosition) + " | exit " + Pose(st.m_ExitPosition) + " | look " + Pose(st.m_CameraLook));
                    // stand right outside it
                    ((Component)player).transform.position = st.m_ExitPosition.position;
                }
            }
            catch (Exception e) { Log("station failed: " + e); }
            if (st != null)
            {
                yield return Wait(1f);
                try { st.m_DoorInteractable.Interact(); Log("door interacted"); } catch (Exception e) { Log("enter failed: " + e.Message); }
                for (int i = 0; i < 10; i++)
                {
                    yield return Wait(0.4f);
                    try { Log($"  t={(i + 1) * 0.4f:F1} hiding={st.isHiding} door={V(st.m_Door.localEulerAngles)} player={V(((Component)player).transform.position)} locked={player.isLocked}/{player.isMoveLocked} doorOn={st.m_DoorInteractable.Active}"); } catch { /* gone */ }
                }
                try { st.m_DoorInteractable.Interact(); Log("door interacted again"); } catch (Exception e) { Log("exit failed: " + e.Message); }
                for (int i = 0; i < 10; i++)
                {
                    yield return Wait(0.4f);
                    try { Log($"  t={(i + 1) * 0.4f:F1} hiding={st.isHiding} door={V(st.m_Door.localEulerAngles)} player={V(((Component)player).transform.position)} locked={player.isLocked}/{player.isMoveLocked} doorOn={st.m_DoorInteractable.Active}"); } catch { /* gone */ }
                }
            }
            Log("== done");
            yield return Wait(2f);
            Application.Quit();
        }

        /// <summary>Chapter 3: what can be interacted with, the weapons, the stations, and the small props.</summary>
        private static IEnumerator Survey41()
        {
            Application.runInBackground = true;
            yield return LoadTestChapter("CH3");
            yield return Wait(4f);
            try
            {
                var player = ((Component)GameManager.Instance.Player).transform.position;
                Log($"player at {V(player)}");
                var groups = new Dictionary<string, int>();
                var first = new Dictionary<string, Interactable>();
                foreach (var i in Resources.FindObjectsOfTypeAll<Interactable>())
                {
                    if (!((Component)i).gameObject.scene.IsValid()) continue;
                    string key = i.GetIl2CppType().Name + " " + System.Text.RegularExpressions.Regex.Replace(((Component)i).name, @"\s*\(\d+\)$", "");
                    groups[key] = groups.TryGetValue(key, out int c) ? c + 1 : 1;
                    if (!first.ContainsKey(key)) first[key] = i;
                }
                foreach (var kv in groups)
                {
                    var i = first[kv.Key];
                    var t = ((Component)i).transform;
                    Log($"interactable {kv.Key} x{kv.Value} {PathOf(t)} active={t.gameObject.activeInHierarchy} on={i.Active} dist={Vector3.Distance(t.position, player):F0} parentScripts={ScriptsOn(t.parent)}");
                }
                foreach (var w in Resources.FindObjectsOfTypeAll<BaseWeapon>())
                {
                    if (!((Component)w).gameObject.scene.IsValid()) continue;
                    var t = ((Component)w).transform;
                    Log($"weapon {w.GetIl2CppType().Name} {PathOf(t)} active={t.gameObject.activeInHierarchy} scripts={ScriptsOn(t)} children={t.childCount}");
                }
                foreach (var st in Resources.FindObjectsOfTypeAll<LittleMiracleStationController>())
                {
                    if (!((Component)st).gameObject.scene.IsValid()) continue;
                    var t = ((Component)st).transform;
                    var sb = new StringBuilder();
                    foreach (var part in t.GetComponentsInChildren<Transform>(true)) sb.Append(part.name).Append(part.GetComponent<Collider>() != null ? "*" : "").Append(' ');
                    Log($"station {PathOf(t)} active={t.gameObject.activeInHierarchy} dist={Vector3.Distance(t.position, player):F0} parts: {sb}");
                    break;
                }
                var words = new[] { "spoon", "cup", "pot", "pan", "bowl", "plush", "boris", "bottle", "ink", "potion", "lantern", "lamp", "toolbox", "lever", "ladle", "jar", "flask", "poison" };
                var names = new Dictionary<string, int>();
                var where = new Dictionary<string, Transform>();
                foreach (var r in Resources.FindObjectsOfTypeAll<MeshRenderer>())
                {
                    if (!r.gameObject.scene.IsValid()) continue;
                    var t = r.transform;
                    var host = t.parent != null && t.parent.name.StartsWith("Prop") ? t.parent : t;
                    string n = host.name.ToLowerInvariant();
                    bool hit = false;
                    foreach (var w in words) if (n.Contains(w)) { hit = true; break; }
                    if (!hit) continue;
                    string key = System.Text.RegularExpressions.Regex.Replace(host.name, @"\s*\(\d+\)$", "");
                    names[key] = names.TryGetValue(key, out int c) ? c + 1 : 1;
                    if (!where.ContainsKey(key)) where[key] = host;
                }
                foreach (var kv in names)
                {
                    var t = where[kv.Key];
                    var r = t.GetComponentInChildren<MeshRenderer>();
                    Log($"prop '{kv.Key}' x{kv.Value} {PathOf(t)} {(r != null ? Box(r.bounds) + " static=" + r.isPartOfStaticBatch : "")} collider={(t.GetComponentInChildren<Collider>() != null ? t.GetComponentInChildren<Collider>().GetIl2CppType().Name : "none")} interactable={(t.GetComponentInChildren<Interactable>() != null)} dist={Vector3.Distance(t.position, player):F0}");
                }
            }
            catch (Exception e) { Log("survey failed: " + e); }
            Log("== done");
            yield return Wait(2f);
            Application.Quit();
        }

        /// <summary>How the squeak toys are drawn: static, batched, culled by the level's baked visibility?</summary>
        private static IEnumerator Round40()
        {
            Application.runInBackground = true;
            yield return LoadTestChapter("CH2");
            yield return Wait(3f);
            try
            {
                var cam = GameManager.Instance?.GameCamera?.Camera;
                Log($"game camera occlusion culling={(cam != null ? cam.useOcclusionCulling.ToString() : "-")}");
                foreach (var toy in Resources.FindObjectsOfTypeAll<SqueakToy>())
                {
                    if (!((Component)toy).gameObject.scene.IsValid()) continue;
                    var t = ((Component)toy).transform;
                    var sb = new StringBuilder();
                    foreach (var r in t.GetComponentsInChildren<Renderer>(true))
                        sb.Append($"[{r.name} {r.GetIl2CppType().Name} static={r.gameObject.isStatic} batched={r.isPartOfStaticBatch} occlusionWhenDynamic={r.allowOcclusionWhenDynamic} bounds={Box(r.bounds)}] ");
                    Log($"toy {PathOf(t)} registered={VRRegularInteractables.IsRegistered(t)} {sb}");
                }
            }
            catch (Exception e) { Log("toys failed: " + e); }

            // Hold one and turn with it.
            SqueakToy held = null;
            foreach (var toy in Resources.FindObjectsOfTypeAll<SqueakToy>())
                if (((Component)toy).gameObject.scene.IsValid() && ((Component)toy).gameObject.activeInHierarchy && ((Component)toy).name.Contains("Squeak")) { held = toy; break; }
            if (held != null)
            {
                var hand = new GameObject("TestHand").transform;
                VRRig.LeftHand = hand; VRRig.RightHand = hand;
                var centre = ((Component)held).transform.position + Vector3.up * 2f;
                hand.position = centre + Vector3.forward * 1.5f;
                bool ok = false;
                try { VRRegularInteractables.Consider(held); ok = VRRegularInteractables.DebugGrab(held); } catch (Exception e) { Log("grab failed: " + e); }
                Log($"plush {PathOf(((Component)held).transform)} held={ok}");
                if (ok)
                {
                    for (int f = 0; f <= 180; f++)
                    {
                        float yaw = f * 2f; // a full circle, as the hand swings round when you turn
                        hand.position = centre + Quaternion.Euler(0f, yaw, 0f) * Vector3.forward * 1.5f;
                        hand.rotation = Quaternion.Euler(0f, yaw, 0f);
                        try { VRRegularInteractables.DebugFollow(); } catch (Exception e) { Log("follow failed: " + e.Message); break; }
                        if (f % 30 == 0) Log($"  turned {yaw:F0}: {VRRegularInteractables.DebugHeldLook()}");
                        yield return null;
                    }
                    for (int f = 0; f <= 90; f++)
                    {
                        hand.rotation = Quaternion.Euler(0f, 0f, f * 4f); // the wrist turned over
                        try { VRRegularInteractables.DebugFollow(); } catch (Exception e) { Log("follow failed: " + e.Message); break; }
                        if (f % 30 == 0) Log($"  wrist {f * 4}: {VRRegularInteractables.DebugHeldLook()}");
                        yield return null;
                    }
                }
            }
            Log("== done");
            yield return Wait(2f);
            Application.Quit();
        }

        /// <summary>Every reel held in a stand-in hand: does what is drawn sit where the reel is? And the axe meets doors.</summary>
        private static IEnumerator Round39()
        {
            Application.runInBackground = true;
            yield return LoadTestChapter("CH1");
            for (int i = 0; i < SceneManager.sceneCount; i++) VRRegularInteractables.RegisterSceneProps(SceneManager.GetSceneAt(i));
            Log("world scale " + VRRig.WorldScale);
            var hand = new GameObject("TestHand").transform;
            VRRig.LeftHand = hand;
            VRRig.RightHand = hand;
            var reels = new List<Transform>();
            foreach (var t in Resources.FindObjectsOfTypeAll<Transform>())
                if (t.gameObject.scene.IsValid() && t.name.Contains("Projector_Reel") && VRRegularInteractables.IsRegistered(t) && t.gameObject.activeInHierarchy) reels.Add(t);
            foreach (var t in reels)
                try { Log($"visual {PathOf(t).Replace("[ENVIRONMENT]/[SECTIONS]/", "")}: {VRRegularInteractables.DebugVisual(t)}"); } catch (Exception e) { Log("visual failed: " + e.Message); }
            if (DevFlag("visualonly")) { Log("== done"); yield return Wait(2f); Application.Quit(); yield break; }
            foreach (var t in reels)
            {
                string name = PathOf(t).Replace("[ENVIRONMENT]/[SECTIONS]/", "");
                bool held = false;
                try
                {
                    var col = t.GetComponentInChildren<Collider>();
                    hand.position = col.bounds.center + Vector3.up * 1.5f;
                    hand.rotation = Quaternion.identity;
                    held = VRRegularInteractables.DebugGrab(t);
                }
                catch (Exception e) { Log($"{name}: grab failed {e.Message}"); }
                if (!held) { Log($"{name}: not held"); continue; }
                bool trace = DevFlag("trace") && (name.Contains("Boris") || name.Contains("NoCollider (6)"));
                if (trace) Log($"{name} grabbed: {VRRegularInteractables.DebugWhere(t)}");
                string last = "";
                for (int f = 0; f < 120; f++)
                {
                    yield return null;
                    try { last = VRRegularInteractables.DebugFollow(); } catch (Exception e) { last = "follow failed " + e.Message; break; }
                    if (trace && (f < 4 || f == 20 || f == 59 || f == 62 || f == 119)) Log($"  frame {f}: {VRRegularInteractables.DebugWhere(t)}");
                    if (f == 60) hand.position += new Vector3(2f, 0.5f, 0f); // carried somewhere else
                }
                Log($"{name}: {last}");
                try { VRRegularInteractables.DebugRelease(); } catch { /* ignore */ }
            }

            // Collider.Raycast, which the axe now uses on doors, must exist in this build.
            try
            {
                foreach (var d in Resources.FindObjectsOfTypeAll<BaseDoorController>())
                {
                    if (!((Component)d).gameObject.scene.IsValid() || d.m_Door == null) continue;
                    var c = d.m_Door.GetComponentInChildren<BoxCollider>();
                    if (c == null || c.isTrigger) continue;
                    var from = c.bounds.center + d.m_Door.forward * 3f;
                    bool direct = c.Raycast(new Ray(from, -d.m_Door.forward), out var h, 10f);
                    bool cast = VRDoors.CastDoors(from, -d.m_Door.forward, 10f, 0.1f, out var h2, includeShut: true);
                    Log($"door ray: direct={direct} at {h.distance:F2}, through the axe check={cast} at {h2.distance:F2}");
                    break;
                }
            }
            catch (Exception e) { Log("door ray failed: " + e); }
            Log("== done");
            yield return Wait(2f);
            Application.Quit();
        }

        /// <summary>Sunk reels ease out calmly; an open box door swings when struck; the tied-up hands start and end on time.</summary>
        private static IEnumerator Round38()
        {
            Application.runInBackground = true;
            yield return LoadTestChapter("CH1");
            for (int i = 0; i < SceneManager.sceneCount; i++) VRRegularInteractables.RegisterSceneProps(SceneManager.GetSceneAt(i));
            var reels = new List<Transform>();
            foreach (var t in Resources.FindObjectsOfTypeAll<Transform>())
                if (t.gameObject.scene.IsValid() && t.name.Contains("Projector_Reel") && VRRegularInteractables.IsRegistered(t) && t.gameObject.activeInHierarchy && t.position.y > 6f) reels.Add(t);
            foreach (var t in reels)
            {
                try
                {
                    var col = t.GetComponentInChildren<Collider>();
                    var sb = new StringBuilder();
                    foreach (var o in Physics.OverlapBox(col.bounds.center, col.bounds.extents * 1.3f, Quaternion.identity, ~0, QueryTriggerInteraction.Collide))
                    {
                        if (o == col || o.transform.IsChildOf(t)) continue;
                        bool pen = Physics.ComputePenetration(col, col.transform.position, col.transform.rotation, o, o.transform.position, o.transform.rotation, out _, out float depth);
                        sb.Append($" [{PathOf(o.transform)} {o.GetIl2CppType().Name} layer {o.gameObject.layer} trigger={o.isTrigger} static={(o.attachedRigidbody == null)} pen={(pen ? depth.ToString("F2") : "-")}]");
                    }
                    Log($"around {t.name} at {V(t.position)} rot {V(t.eulerAngles)}:{sb}");
                }
                catch (Exception e) { Log("around failed: " + e.Message); }
            }
            if (DevFlag("aroundonly")) { Log("== done"); yield return Wait(2f); Application.Quit(); yield break; }
            var start = new Dictionary<IntPtr, Vector3>();
            foreach (var t in reels)
            {
                start[t.Pointer] = t.position;
                try { Log($"high reel {t.name} y={t.position.y:F2}: {VRRegularInteractables.DebugMakePhysical(t)}"); } catch (Exception e) { Log("make physical failed: " + e.Message); }
            }
            for (int k = 0; k < 4; k++)
            {
                yield return Wait(0.5f);
                foreach (var t in reels)
                    try { Log($"  t={(k + 1) * 0.5f:F1} {t.name}: moved {Vector3.Distance(start[t.Pointer], t.position):F2} speed {VRRegularInteractables.DebugSpeed(t):F2}"); } catch { /* gone */ }
            }

            if (DevFlag("reelsonly")) { Log("== done"); yield return Wait(2f); Application.Quit(); yield break; }
            yield return LoadTestChapter("CH2");
            yield return Wait(3f);
            try
            {
                foreach (var b in Resources.FindObjectsOfTypeAll<InteractableSwitchBox>())
                {
                    if (!((Component)b).gameObject.scene.IsValid()) continue;
                    b.ActivateDoor();
                    VRHingedLids.DebugSwing(b, 60f);
                    var d = ((Component)b.m_Door).transform;
                    var col = d.GetComponentInChildren<Collider>();
                    var point = col.bounds.center;
                    // An axe blow straight into the door's face, both ways.
                    VRHingedLids.Strike(col, point, d.right * 20f);
                    Log("struck one way: " + VRHingedLids.DescribeDoor(b));
                    VRHingedLids.Strike(col, point, -d.right * 20f);
                    Log("struck the other way: " + VRHingedLids.DescribeDoor(b));
                    break;
                }
            }
            catch (Exception e) { Log("strike failed: " + e); }

            CH2SacrificeController sac = null;
            foreach (var c in Resources.FindObjectsOfTypeAll<CH2SacrificeController>()) if (((Component)c).gameObject.scene.IsValid()) sac = c;
            if (sac != null)
            {
                try { sac.Activate(); Log("activated: tied=" + VRTied.Active + " " + VRTied.Describe()); } catch (Exception e) { Log("activate failed: " + e); }
                for (int i = 0; i < 300 && VRTied.Active; i++)
                {
                    yield return Wait(1f);
                    try { if (!VRTied.StillTied()) Log($"freed after {i + 1} s"); } catch (Exception e) { Log("tick failed: " + e.Message); break; }
                }
                Log("tied at the end=" + VRTied.Active);
            }
            Log("== done");
            yield return Wait(2f);
            Application.Quit();
        }

        /// <summary>Reels at rest, door collider layers, and the chapter 2 sacrifice: when the player is locked and freed.</summary>
        private static IEnumerator Round37()
        {
            Application.runInBackground = true;
            var sb0 = new StringBuilder("layers ignoring the player (8):");
            for (int l = 0; l < 32; l++) if (Physics.GetIgnoreLayerCollision(8, l)) sb0.Append(' ').Append(l);
            sb0.Append(" | ignoring props (14):");
            for (int l = 0; l < 32; l++) if (Physics.GetIgnoreLayerCollision(14, l)) sb0.Append(' ').Append(l);
            Log(sb0.ToString());

            if (!DevFlag("skipch1"))
            {
                yield return LoadTestChapter("CH1");
                for (int i = 0; i < SceneManager.sceneCount; i++) VRRegularInteractables.RegisterSceneProps(SceneManager.GetSceneAt(i));
                try
                {
                    int mask = VRHandPhysics.WorldMask | (1 << VRRegularInteractables.PassThroughLayer);
                    foreach (var t in Resources.FindObjectsOfTypeAll<Transform>())
                    {
                        if (!t.gameObject.scene.IsValid() || !t.name.Contains("Projector_Reel") || !VRRegularInteractables.IsRegistered(t) || !t.gameObject.activeInHierarchy) continue;
                        var col = t.GetComponentInChildren<Collider>();
                        if (col == null) { Log($"reel {PathOf(t)} has no collider"); continue; }
                        float floor = Physics.Raycast(col.bounds.center, Vector3.down, out var fh, 30f, VRHandPhysics.WorldMask, QueryTriggerInteraction.Ignore) ? col.bounds.min.y - fh.point.y : -1f;
                        var sb = new StringBuilder();
                        foreach (var o in Physics.OverlapBox(col.bounds.center, col.bounds.extents, Quaternion.identity, mask, QueryTriggerInteraction.Ignore))
                        {
                            if (o == col || o.transform.IsChildOf(t)) continue;
                            if (Physics.ComputePenetration(col, col.transform.position, col.transform.rotation, o, o.transform.position, o.transform.rotation, out var dir, out float depth) && depth > 0.005f)
                                sb.Append($" [{o.name} layer {o.gameObject.layer} by {depth:F2}]");
                        }
                        Log($"reel {PathOf(t)} y={t.position.y:F2} gap below={floor:F2} {VRRegularInteractables.Shape(t)} overlaps:{(sb.Length == 0 ? " none" : sb.ToString())}");
                    }
                    foreach (var d in Resources.FindObjectsOfTypeAll<BaseDoorController>())
                    {
                        if (!((Component)d).gameObject.scene.IsValid() || d.m_Door == null) continue;
                        var sbd = new StringBuilder();
                        foreach (var c in d.m_Door.GetComponentsInChildren<Collider>(true)) sbd.Append($" [{c.name} {c.GetIl2CppType().Name} layer {c.gameObject.layer} trigger={c.isTrigger}]");
                        Log($"door {PathOf(((Component)d).transform)}:{sbd}");
                        break;
                    }
                }
                catch (Exception e) { Log("ch1 failed: " + e); }
            }

            yield return LoadTestChapter("CH2");
            yield return Wait(3f);
            CH2SacrificeController sac = null;
            foreach (var c in Resources.FindObjectsOfTypeAll<CH2SacrificeController>()) if (((Component)c).gameObject.scene.IsValid()) sac = c;
            Log("sacrifice found=" + (sac != null));
            if (sac == null) { Log("== done"); yield return Wait(2f); Application.Quit(); yield break; }
            PlayerController player = null;
            try
            {
                player = GameManager.Instance.Player;
                var tp = sac.m_TiedUpPosition;
                Log($"tied position {PathOf(tp)} pos={V(tp.position)} forward={V(tp.forward)} up={V(tp.up)}");
                var near = new SortedDictionary<float, string>();
                foreach (var r in Resources.FindObjectsOfTypeAll<MeshRenderer>())
                {
                    if (!r.gameObject.scene.IsValid() || !r.gameObject.activeInHierarchy) continue;
                    float dd = Mathf.Sqrt(r.bounds.SqrDistance(tp.position));
                    if (dd > 4f) continue;
                    float k = dd; while (near.ContainsKey(k)) k += 1e-5f;
                    near[k] = $"{PathOf(r.transform)} {Box(r.bounds)}";
                }
                foreach (var kv in near) Log($"near tied spot {kv.Key:F2}: {kv.Value}");
                var spawner = sac.m_SacrificeSpawner;
                if (spawner != null) Log($"sacrifice spawner {PathOf(((Component)spawner).transform)} pos={V(((Component)spawner).transform.position)} fwd={V(((Component)spawner).transform.forward)}");
                Log($"before: locked={player.isLocked} moveLocked={player.isMoveLocked} player={V(((Component)player).transform.position)}");
                sac.Activate();
                Log("activated");
            }
            catch (Exception e) { Log("sacrifice failed: " + e); }
            bool lastL = false, lastM = false;
            for (int i = 0; i < 300; i++)
            {
                yield return Wait(1f);
                try
                {
                    bool l = player.isLocked, m = player.isMoveLocked;
                    if (i == 0 || l != lastL || m != lastM)
                        Log($"t={i + 1}s locked={l} moveLocked={m} player={V(((Component)player).transform.position)} tied={V(sac.m_TiedUpPosition.position)}");
                    lastL = l; lastM = m;
                    if (i > 5 && !l && !m) break;
                }
                catch (Exception e) { Log("watch failed: " + e.Message); break; }
            }
            Log("== done");
            yield return Wait(2f);
            Application.Quit();
        }

        /// <summary>The sewer wheel let go at its pipe mounts there; what the switch box doors collide with.</summary>
        private static IEnumerator Round36()
        {
            Application.runInBackground = true;
            if (DevFlag("reels"))
            {
                yield return LoadTestChapter("CH1");
                for (int i = 0; i < SceneManager.sceneCount; i++) VRRegularInteractables.RegisterSceneProps(SceneManager.GetSceneAt(i));
                int n = 0;
                foreach (var t in Resources.FindObjectsOfTypeAll<Transform>())
                {
                    if (!t.gameObject.scene.IsValid() || !t.name.Contains("Projector_Reel") || !VRRegularInteractables.IsRegistered(t) || !t.gameObject.activeInHierarchy) continue;
                    try
                    {
                        float ws = 3.05f;
                        Log($"reel {t.name} lift: {VRRegularInteractables.DebugPath(t, Vector3.up * 0.15f * ws)}");
                        Log($"reel {t.name} slide: {VRRegularInteractables.DebugPath(t, Vector3.right * 0.15f * ws)}");
                    }
                    catch (Exception e) { Log("path failed: " + e.Message); }
                    if (++n >= 12) break;
                }
                Log("== done");
                yield return Wait(2f);
                Application.Quit();
                yield break;
            }
            yield return LoadTestChapter("CH2");
            yield return Wait(3f);
            try
            {
                foreach (var b in Resources.FindObjectsOfTypeAll<InteractableSwitchBox>())
                {
                    if (!((Component)b).gameObject.scene.IsValid()) continue;
                    var d = ((Component)b.m_Door).transform;
                    foreach (var c in d.GetComponentsInChildren<Collider>(true))
                        Log($"door collider {PathOf(c.transform)} {c.GetIl2CppType().Name} trigger={c.isTrigger} layer={c.gameObject.layer} enabled={c.enabled} {Box(c.bounds)}");
                    foreach (var r in d.GetComponentsInChildren<MeshRenderer>(true))
                    {
                        var mf = r.GetComponent<MeshFilter>();
                        Log($"door renderer {PathOf(r.transform)} static={r.isPartOfStaticBatch} mesh={(mf != null && mf.sharedMesh != null ? mf.sharedMesh.name + " " + mf.sharedMesh.bounds.ToString("F2") : "none")} {Box(r.bounds)}");
                    }
                    Log($"door pivot {V(d.position)} up={V(d.up)} forward={V(d.forward)} right={V(d.right)} box layer={((Component)b).gameObject.layer} {VRHingedLids.DescribeDoor(b)}");
                    break;
                }
            }
            catch (Exception e) { Log("door survey failed: " + e); }

            CH2SewerController sewer = null;
            foreach (var sc in Resources.FindObjectsOfTypeAll<CH2SewerController>()) if (((Component)sc).gameObject.scene.IsValid()) sewer = sc;
            Log("sewer found=" + (sewer != null));
            if (sewer == null) { Log("== done"); yield return Wait(2f); Application.Quit(); yield break; }
            void Show(string when)
            {
                try
                {
                    var v = sewer.m_Valve;
                    foreach (var part in new[] { (Component)v.m_Valve, (Component)v.m_EmptyValve, sewer.m_ValvePickup })
                    {
                        if (part == null) { Log($"{when}: (none)"); continue; }
                        var sb = new StringBuilder();
                        foreach (var r in part.GetComponentsInChildren<Renderer>(true)) sb.Append($"[{r.name} on={r.enabled} active={r.gameObject.activeInHierarchy}] ");
                        Log($"{when}: {part.name} active={part.gameObject.activeInHierarchy} pos={V(part.transform.position)} interactActive={(part.TryCast<Interactable>() != null ? part.TryCast<Interactable>().Active.ToString() : "-")} renderers {sb}");
                    }
                }
                catch (Exception e) { Log($"{when} failed: {e.Message}"); }
            }
            Show("before");
            bool early = DevFlag("early");
            if (!early)
            {
                try { sewer.m_Valve.ActivateEmpty(); Log("empty pipe seen (the infirmary trigger)"); } catch (Exception e) { Log("empty failed: " + e.Message); }
            }
            try { sewer.KillJack(); Log("jack killed"); } catch (Exception e) { Log("kill failed: " + e.Message); }
            yield return Wait(3f);
            Show("dropped");
            try
            {
                var wheel = ((Component)sewer.m_ValvePickup).transform;
                var slot = ((Component)sewer.m_Valve.m_EmptyValve).transform;
                wheel.position = slot.position;
                Log("wheel moved to the pipe; let go: " + VRRegularInteractables.DebugCollect(sewer.m_ValvePickup));
            }
            catch (Exception e) { Log("let go failed: " + e); }
            yield return Wait(3f);
            Show("let go at the pipe");
            yield return Wait(3f);
            Show("3 s later");
            Log("== done");
            yield return Wait(2f);
            Application.Quit();
        }

        /// <summary>Reels are held by their middle; the chapter 2 switch box doors swing open and switch the box on.</summary>
        private static IEnumerator Round35()
        {
            Application.runInBackground = true;
            yield return LoadTestChapter("CH1");
            for (int i = 0; i < SceneManager.sceneCount; i++) VRRegularInteractables.RegisterSceneProps(SceneManager.GetSceneAt(i));
            try
            {
                int n = 0;
                foreach (var t in Resources.FindObjectsOfTypeAll<Transform>())
                {
                    if (!t.gameObject.scene.IsValid() || !t.name.Contains("Projector_Reel") || !VRRegularInteractables.IsRegistered(t)) continue;
                    var mf = t.GetComponentInChildren<MeshFilter>(true);
                    Log($"reel {t.name}: middle {VRRegularInteractables.CentreOffset(t):F2} from pivot, scale {t.lossyScale.x:F2}, {VRRegularInteractables.Shape(t)}; mesh {(mf != null && mf.sharedMesh != null ? mf.sharedMesh.name + " " + mf.sharedMesh.bounds.size.ToString("F2") + " child rot " + mf.transform.localEulerAngles.ToString("F0") : "none")}");
                    if (++n >= 40) break;
                }
            }
            catch (Exception e) { Log("reels failed: " + e); }

            if (DevFlag("reelsonly")) { Log("== done"); yield return Wait(2f); Application.Quit(); yield break; }
            yield return LoadTestChapter("CH2");
            yield return Wait(3f);
            var boxes = new List<InteractableSwitchBox>();
            try
            {
                foreach (var b in Resources.FindObjectsOfTypeAll<InteractableSwitchBox>())
                {
                    if (!((Component)b).gameObject.scene.IsValid()) continue;
                    boxes.Add(b);
                    var d = ((Component)b.m_Door).transform;
                    var r = d.GetComponentInChildren<MeshRenderer>(true);
                    Log($"box {PathOf(((Component)b).transform)} registered={VRHingedLids.IsRegisteredBox(b)} door={PathOf(d)} euler={V(d.localEulerAngles)} open={b.m_IsDoorOpen} doorActive={b.m_Door.Active} switchActive={(b.m_Switch != null && b.m_Switch.Active)} renderer={(r != null ? Box(r.bounds) : "none")} pivot={V(d.position)}");
                }
            }
            catch (Exception e) { Log("boxes failed: " + e); }
            foreach (var b in boxes)
            {
                try
                {
                    b.ActivateDoor(); // the game makes the door usable once the gate puzzle starts
                    var d = ((Component)b.m_Door).transform;
                    Log($"swing 10: doorActive={b.m_Door.Active}");
                    VRHingedLids.DebugSwing(b, 10f);
                    Log($"  at 10: euler={V(d.localEulerAngles)} open={b.m_IsDoorOpen} switchActive={b.m_Switch.Active}");
                    VRHingedLids.DebugSwing(b, 60f);
                    Log($"  at 60: euler={V(d.localEulerAngles)} open={b.m_IsDoorOpen} switchActive={b.m_Switch.Active}");
                }
                catch (Exception e) { Log("swing failed: " + e); }
            }
            yield return Wait(1.5f);
            foreach (var b in boxes)
            {
                try
                {
                    var d = ((Component)b.m_Door).transform;
                    Log($"after 1.5 s: euler={V(d.localEulerAngles)} open={b.m_IsDoorOpen} switchActive={b.m_Switch.Active}");
                    VRHingedLids.DebugSwing(b, 180f);
                    Log($"  at 180: euler={V(d.localEulerAngles)}");
                }
                catch (Exception e) { Log("after failed: " + e); }
            }
            Log("== done");
            yield return Wait(2f);
            Application.Quit();
        }

        /// <summary>Lists what each save slot holds, without loading or saving anything.</summary>
        private static IEnumerator Slots34()
        {
            Application.runInBackground = true;
            yield return Wait(8f);
            for (int w = 0; w < 40; w++)
            {
                bool ready = false;
                try { ready = GameManager.Instance != null && GameManager.Instance.GameData != null; } catch { /* loading */ }
                if (ready) break;
                yield return Wait(1f);
            }
            try
            {
                var data = GameManager.Instance.GameData;
                Log($"continue={data.ContinueIndex} ch2={data.HasChapter02} ch3={data.HasChapter03} ch4={data.HasChapter04} ch5={data.HasChapter05}");
                for (int i = 0; i < data.SaveFiles.Length; i++)
                {
                    var f = data.SaveFiles[i];
                    if (f == null) { Log($"slot {i + 1}: empty"); continue; }
                    Log($"slot {i + 1}: chapter={f.CurrentChapter} playtime={f.PlayTime} ngplus={f.IsNewGamePlus} completed={f.CompleteCount} died={f.HasDied}");
                }
            }
            catch (Exception e) { Log("slots failed: " + e); }
            Log("== done");
            yield return Wait(1f);
            System.Diagnostics.Process.GetCurrentProcess().Kill(); // no chance to write anything on the way out
        }

        /// <summary>Everything named like a film reel in chapters 1 and 2.</summary>
        private static IEnumerator Reels34()
        {
            Application.runInBackground = true;
            yield return LoadTestChapter("CH1");
            for (int i = 0; i < SceneManager.sceneCount; i++) VRRegularInteractables.RegisterSceneProps(SceneManager.GetSceneAt(i));
            Transform reel = null;
            int reels = 0;
            foreach (var t in Resources.FindObjectsOfTypeAll<Transform>())
            {
                if (!t.gameObject.scene.IsValid() || !t.name.Contains("Projector_Reel")) continue;
                bool known = VRRegularInteractables.IsRegistered(t);
                if (known) reels++;
                Log($"reel {PathOf(t)} registered={known} collider={(t.GetComponentInChildren<Collider>() != null ? t.GetComponentInChildren<Collider>().GetIl2CppType().Name : "none")}");
                if (known && reel == null && t.gameObject.activeInHierarchy) reel = t;
            }
            Log($"reels registered: {reels}");
            if (reel != null)
            {
                var start = reel.position;
                try { VRRegularInteractables.Knock(reel.GetComponentInChildren<Collider>(), new Vector3(0f, 8f, 0f)); } catch (Exception e) { Log("knock failed: " + e); }
                for (int i = 0; i < 6; i++)
                {
                    yield return Wait(0.5f);
                    try { Log($"reel t={(i + 1) * 0.5f:F1}: y={reel.position.y:F2} (started {start.y:F2})"); } catch { /* gone */ }
                }
            }
            Log("== done");
            yield return Wait(2f);
            Application.Quit();
        }

        /// <summary>A paint can knocked into the air must land on the floor; and which parts of the player can touch props.</summary>
        private static IEnumerator Round33()
        {
            Application.runInBackground = true;
            yield return LoadTestChapter("CH1");
            for (int i = 0; i < SceneManager.sceneCount; i++) VRRegularInteractables.RegisterSceneProps(SceneManager.GetSceneAt(i));
            try
            {
                foreach (var c in ((Component)GameManager.Instance.Player).GetComponentsInChildren<Collider>(true))
                    Log($"player collider {PathOf(c.transform)} {c.GetIl2CppType().Name} layer={c.gameObject.layer} trigger={c.isTrigger} enabled={c.enabled} touchesProps={!Physics.GetIgnoreLayerCollision(14, c.gameObject.layer)}");
            }
            catch (Exception e) { Log("player colliders failed: " + e.Message); }
            Transform can = null;
            foreach (var t in Resources.FindObjectsOfTypeAll<Transform>())
                if (t.gameObject.scene.IsValid() && t.name.StartsWith("Prop_PaintCan") && t.gameObject.activeInHierarchy) { can = t; break; }
            if (can != null)
            {
                var start = can.position;
                try
                {
                    var col = can.GetComponentInChildren<Collider>();
                    Log($"paint can collider {col.GetIl2CppType().Name} convex={(col.TryCast<MeshCollider>() != null ? col.TryCast<MeshCollider>().convex.ToString() : "-")}");
                    VRRegularInteractables.Knock(col, new Vector3(0f, 8f, 0f));
                }
                catch (Exception e) { Log("knock failed: " + e); }
                for (int i = 0; i < 6; i++)
                {
                    yield return Wait(0.5f);
                    try { Log($"paint can t={(i + 1) * 0.5f:F1}: y={can.position.y:F2} (started {start.y:F2}) speed={(can.GetComponent<Rigidbody>() != null ? can.GetComponent<Rigidbody>().velocity.magnitude : -1f):F2}"); } catch { /* gone */ }
                }
            }
            Log("== done");
            yield return Wait(2f);
            Application.Quit();
        }

        /// <summary>Steps the quality option both ways through every value, as the arrows would, and logs what results.</summary>
        private static IEnumerator Quality32()
        {
            Application.runInBackground = true;
            yield return LoadTestChapter("CH1");
            var gm = GameManager.Instance;
            try { gm.Pause(); } catch (Exception e) { Log("pause failed: " + e.Message); }
            yield return new WaitForSecondsRealtime(2f);
            OptionsMenuController options = null;
            try
            {
                gm.m_PauseMenu.ShowOptionsMenu();
                options = gm.m_PauseMenu.m_OptionsMenuController;
            }
            catch (Exception e) { Log("options failed: " + e.Message); }
            yield return new WaitForSecondsRealtime(1.5f);
            MenuItemOption quality = null;
            try
            {
                options.ShowAdvancedMenu();
                var list = options.m_AdvancedMenuOptions;
                var sb = new StringBuilder();
                for (int i = 0; i < list.Count; i++)
                {
                    var o = list[i];
                    sb.Append($"[{i} {o.m_labelTerm} shown={((Component)o).gameObject.activeSelf}] ");
                    if (quality == null && o.m_labelTerm != null && o.m_labelTerm.ToUpperInvariant().Contains("QUALITY")) quality = o;
                }
                Log("advanced rows: " + sb);
                Log($"quality names: {string.Join(", ", QualitySettings.names)}");
            }
            catch (Exception e) { Log("advanced failed: " + e); }
            yield return new WaitForSecondsRealtime(1f);
            if (quality != null)
            {
                foreach (bool right in new[] { true, true, true, true, true, false, false, false, false, false })
                {
                    try
                    {
                        options.CheckOptionsDirection(quality, right);
                        var texts = new StringBuilder();
                        foreach (var tmp in ((Component)quality).GetComponentsInChildren<TMPro.TextMeshProUGUI>(true)) texts.Append('[').Append(tmp.text).Append(']');
                        Log($"{(right ? "right" : "left ")}: row reads {texts}; game shows '{options.GetQuality()}' level={QualitySettings.GetQualityLevel()} ({QualitySettings.names[QualitySettings.GetQualityLevel()]}) saved={PlayerPrefsManager.GetInt("QUALITY")}");
                    }
                    catch (Exception e) { Log("step failed: " + e.Message); }
                    yield return new WaitForSecondsRealtime(0.4f);
                }
            }
            Log("== done");
            yield return Wait(2f);
            Application.Quit();
        }

        /// <summary>The mod's highlight on a toolbox (the game's own shader glow) and on a tin cup (the outline).</summary>
        private static IEnumerator Round31()
        {
            Application.runInBackground = true;
            yield return LoadTestChapter("CH1");
            for (int i = 0; i < SceneManager.sceneCount; i++) VRRegularInteractables.RegisterSceneProps(SceneManager.GetSceneAt(i));
            var gm = GameManager.Instance;
            var cam = gm.GameCamera.Camera;
            gm.GameCamera.WeaponCamera.enabled = false;
            cam.enabled = false;
            float n = 0.061f, f = cam.farClipPlane;
            cam.nearClipPlane = n;
            cam.projectionMatrix = EyeProjection(-1f, 1f, -1f, 1f, n, f);
            var rt = new RenderTexture(600, 600, 24, RenderTextureFormat.ARGB32);
            rt.Create();
            cam.targetTexture = rt;
            Log("outline shader available=" + (Shader.Find("Hidden/Internal-Colored") != null));
            foreach (var name in new[] { "Prop_Toolbox_Static", "Prop_TinCup_Static", "Prop_PaintCan" })
            {
                Transform prop = null;
                foreach (var t in Resources.FindObjectsOfTypeAll<Transform>())
                    if (t.gameObject.scene.IsValid() && t.name.StartsWith(name) && t.gameObject.activeInHierarchy) { prop = t; break; }
                if (prop == null) { Log(name + ": none"); continue; }
                var r0 = prop.GetComponentInChildren<Renderer>();
                var centre = r0 != null ? r0.bounds.center : prop.position;
                var view = centre + new Vector3(0f, 1.5f, -2.2f);
                cam.transform.SetPositionAndRotation(view, Quaternion.LookRotation(centre - view));
                cam.Render();
                SaveRt(rt, name + "_plain");
                bool lit = false;
                try { lit = VRRegularInteractables.TestOwnHighlight(prop, true); } catch (Exception e) { Log(name + " highlight failed: " + e); }
                yield return null;
                cam.transform.SetPositionAndRotation(view, Quaternion.LookRotation(centre - view));
                cam.Render();
                SaveRt(rt, name + "_lit");
                Log($"{name}: highlighted={lit}");
            }

            yield return LoadTestChapter("CH2");
            gm = GameManager.Instance;
            cam = gm.GameCamera.Camera;
            gm.GameCamera.WeaponCamera.enabled = false;
            cam.enabled = false;
            cam.nearClipPlane = n;
            cam.projectionMatrix = EyeProjection(-1f, 1f, -1f, 1f, n, cam.farClipPlane);
            rt = new RenderTexture(600, 600, 24, RenderTextureFormat.ARGB32); // the last one went with the old level
            rt.Create();
            cam.targetTexture = rt;
            PoolBall ball = null;
            foreach (var b in Resources.FindObjectsOfTypeAll<PoolBall>()) if (((Component)b).gameObject.scene.IsValid()) { ball = b; break; }
            if (ball != null)
            {
                var centre = ((Component)ball).transform.position;
                var view = centre + new Vector3(0f, 1.2f, -1.6f);
                cam.transform.SetPositionAndRotation(view, Quaternion.LookRotation(centre - view));
                cam.Render();
                SaveRt(rt, "ball_plain");
                bool lit = false;
                try { lit = VRRegularInteractables.TestOwnHighlight(((Component)ball).transform, true); } catch (Exception e) { Log("ball failed: " + e); }
                yield return null;
                cam.transform.SetPositionAndRotation(view, Quaternion.LookRotation(centre - view));
                cam.Render();
                SaveRt(rt, "ball_lit");
                Log("pool ball highlighted=" + lit);
            }
            Log("== done");
            yield return Wait(2f);
            Application.Quit();
        }

        private static string HighlightState(Renderer r)
        {
            var sb = new StringBuilder();
            foreach (var m in r.sharedMaterials)
            {
                if (m == null) continue;
                sb.Append($"[{m.shader.name}");
                foreach (var prop in new[] { "_Highlight", "_HighlightStrength", "_HighlightPower", "_Shimmer" })
                    if (m.HasProperty(prop)) sb.Append($" {prop}={m.GetFloat(prop):F2}");
                sb.Append("] ");
            }
            return sb.ToString();
        }

        /// <summary>The wrench in Boris, the paint buckets, and how the game's own highlight looks on props it never lights.</summary>
        private static IEnumerator Survey31()
        {
            Application.runInBackground = true;
            yield return LoadTestChapter("CH1");

            // ---- the game's own highlight values, read off a soup can it has just lit
            try
            {
                foreach (var soup in Resources.FindObjectsOfTypeAll<CannedSoupEdible>())
                {
                    if (!((Component)soup).gameObject.scene.IsValid() || !((Component)soup).gameObject.activeInHierarchy) continue;
                    soup.InteractEnter();
                    break;
                }
            }
            catch (Exception e) { Log("soup failed: " + e.Message); }
            yield return Wait(1.5f);
            try
            {
                foreach (var soup in Resources.FindObjectsOfTypeAll<CannedSoupEdible>())
                {
                    if (!((Component)soup).gameObject.scene.IsValid() || !((Component)soup).gameObject.activeInHierarchy) continue;
                    var r = ((Component)soup).GetComponentInChildren<MeshRenderer>();
                    Log($"lit soup: {HighlightState(r)} instance={r.material.name}");
                    var list = soup.m_HighlightMeshRenderers;
                    Log($"lit soup highlight renderers={(list != null ? list.Count : -1)} enabled={soup.m_EnableHighlight}");
                    break;
                }
            }
            catch (Exception e) { Log("soup read failed: " + e.Message); }

            // ---- the wrench, and everything named like a bucket
            try
            {
                foreach (var t in Resources.FindObjectsOfTypeAll<Transform>())
                {
                    if (!t.gameObject.scene.IsValid()) continue;
                    string n = t.name.ToLowerInvariant();
                    if (n.Contains("wrench")) Describe("wrench-like", t);
                }
                foreach (var ped in Resources.FindObjectsOfTypeAll<CH1Pedestal>())
                    if (((Component)ped).gameObject.scene.IsValid() && ped.m_Collectable != null)
                        Log($"pedestal item {PathOf(((Component)ped.m_Collectable).transform)} active={ped.m_Collectable.Active} regular={VRRegularInteractables.IsRegular(ped.m_Collectable)}");
                ListBuckets("CH1");
                foreach (var name in new[] { "Prop_Toolbox_Static", "Prop_TinCup_Static" })
                    foreach (var t in Resources.FindObjectsOfTypeAll<Transform>())
                        if (t.gameObject.scene.IsValid() && t.name.StartsWith(name))
                        {
                            foreach (var r in t.GetComponentsInChildren<MeshRenderer>(true)) Log($"{name} renderer {r.name}: {HighlightState(r)}");
                            break;
                        }
            }
            catch (Exception e) { Log("ch1 scan failed: " + e); }

            yield return LoadTestChapter("CH2");
            try
            {
                ListBuckets("CH2");
                foreach (var b in Resources.FindObjectsOfTypeAll<PoolBall>())
                    if (((Component)b).gameObject.scene.IsValid()) { var r = ((Component)b).GetComponentInChildren<MeshRenderer>(); Log($"pool ball: {HighlightState(r)} highlight enabled={b.m_Interactable.m_EnableHighlight} renderers={b.m_Interactable.m_HighlightMeshRenderers?.Count}"); break; }
                foreach (var toy in Resources.FindObjectsOfTypeAll<SqueakToy>())
                    if (((Component)toy).gameObject.scene.IsValid()) { var r = ((Component)toy).GetComponentInChildren<MeshRenderer>(); Log($"squeak toy: {HighlightState(r)} highlight enabled={toy.m_EnableHighlight} renderers={toy.m_HighlightMeshRenderers?.Count}"); break; }
            }
            catch (Exception e) { Log("ch2 scan failed: " + e); }
            Log("== done");
            yield return Wait(2f);
            Application.Quit();
        }

        private static void ListBuckets(string chapter)
        {
            var groups = new Dictionary<string, Transform>();
            var counts = new Dictionary<string, int>();
            foreach (var t in Resources.FindObjectsOfTypeAll<Transform>())
            {
                if (!t.gameObject.scene.IsValid()) continue;
                string n = t.name.ToLowerInvariant();
                if (!(n.Contains("bucket") || n.Contains("paintcan") || n.Contains("paint_can") || n.Contains("inkcan") || n.Contains("ink_can") || n.Contains("pail"))) continue;
                string key = System.Text.RegularExpressions.Regex.Replace(t.name, @"\\s*\\(\\d+\\)$", "");
                counts[key] = counts.TryGetValue(key, out int c) ? c + 1 : 1;
                if (!groups.ContainsKey(key)) groups[key] = t;
            }
            foreach (var kv in groups)
            {
                var t = kv.Value;
                var r = t.GetComponent<MeshRenderer>();
                Log($"{chapter} bucket-like '{kv.Key}' x{counts[kv.Key]} path={PathOf(t)} renderer={(r != null ? (r.isPartOfStaticBatch ? "static" : "moving") + " " + Box(r.bounds) : "none")} collider={(t.GetComponent<Collider>() != null ? t.GetComponent<Collider>().GetIl2CppType().Name : "none")} interactable={(t.GetComponent<Interactable>() != null)} children={t.childCount} parent={(t.parent != null ? t.parent.name : "-")}");
            }
        }

        /// <summary>The toolboxes and cups become grabbable, and one is knocked over to check it really moves and still draws.</summary>
        private static IEnumerator Round30()
        {
            Application.runInBackground = true;
            yield return LoadTestChapter("CH1");
            Transform box = null;
            try
            {
                for (int i = 0; i < SceneManager.sceneCount; i++) VRRegularInteractables.RegisterSceneProps(SceneManager.GetSceneAt(i));
                foreach (var t in Resources.FindObjectsOfTypeAll<Transform>())
                    if (t.gameObject.scene.IsValid() && t.name.StartsWith("Prop_Toolbox_Static")) { box = t; break; }
                Log("toolbox found=" + (box != null) + " layer=" + (box != null ? box.gameObject.layer : -1));
            }
            catch (Exception e) { Log("register failed: " + e); }
            if (box == null) { Log("== done"); Application.Quit(); yield break; }

            var gm = GameManager.Instance;
            var cam = gm.GameCamera.Camera;
            gm.GameCamera.WeaponCamera.enabled = false;
            cam.enabled = false;
            float n = 0.061f, f = cam.farClipPlane;
            cam.nearClipPlane = n;
            cam.projectionMatrix = EyeProjection(-1f, 1f, -1f, 1f, n, f);
            var rt = new RenderTexture(600, 600, 24, RenderTextureFormat.ARGB32);
            rt.Create();
            cam.targetTexture = rt;
            var start = box.position;
            var view = start + new Vector3(0f, 3f, -4f);
            cam.transform.SetPositionAndRotation(view, Quaternion.LookRotation(start - view));
            cam.Render();
            SaveRt(rt, "toolbox_before");
            try
            {
                var col = box.GetComponent<Collider>();
                Log($"toolbox collider={(col != null ? col.GetIl2CppType().Name + " " + Box(col.bounds) : "none")}");
                VRRegularInteractables.Knock(col, new Vector3(0f, 6f, 5f));
            }
            catch (Exception e) { Log("knock failed: " + e); }
            yield return Wait(3f);
            Log($"toolbox moved from {V(start)} to {V(box.position)}; visuals={box.GetComponentsInChildren<MeshRenderer>(false).Length}");
            cam.transform.SetPositionAndRotation(view, Quaternion.LookRotation(box.position - view));
            cam.Render();
            SaveRt(rt, "toolbox_after");
            Log("== done");
            yield return Wait(2f);
            Application.Quit();
        }

        /// <summary>The props to make grabbable, and what happens to the sewer wheel when it is placed.</summary>
        private static IEnumerator Survey30()
        {
            Application.runInBackground = true;
            yield return LoadTestChapter("CH1");
            try { ListProps("CH1"); } catch (Exception e) { Log("CH1 props failed: " + e); }
            yield return LoadTestChapter("CH2");
            try { ListProps("CH2"); } catch (Exception e) { Log("CH2 props failed: " + e); }

            CH2SewerController sewer = null;
            foreach (var sc in Resources.FindObjectsOfTypeAll<CH2SewerController>()) if (((Component)sc).gameObject.scene.IsValid()) sewer = sc;
            Log("sewer found=" + (sewer != null));
            if (sewer != null)
            {
                void Show(string when)
                {
                    try
                    {
                        var v = sewer.m_Valve;
                        foreach (var part in new[] { (Component)v.m_Valve, (Component)v.m_EmptyValve, sewer.m_ValvePickup })
                        {
                            if (part == null) { Log($"{when}: (none)"); continue; }
                            var sb = new StringBuilder();
                            foreach (var r in part.GetComponentsInChildren<Renderer>(true)) sb.Append($"[{r.name} on={r.enabled} active={r.gameObject.activeInHierarchy} static={r.isPartOfStaticBatch}] ");
                            Log($"{when}: {PathOf(part.transform)} active={part.gameObject.activeInHierarchy} pos={V(part.transform.position)} renderers {sb}");
                        }
                    }
                    catch (Exception e) { Log($"{when} failed: {e.Message}"); }
                }
                Show("before");
                try { sewer.KillJack(); Log("jack killed"); } catch (Exception e) { Log("kill failed: " + e.Message); }
                yield return Wait(3f);
                Show("dropped");
                try { sewer.m_ValvePickup.Interact(); Log("wheel picked up"); } catch (Exception e) { Log("pickup failed: " + e.Message); }
                yield return Wait(2f);
                Show("carried");
                try { sewer.m_Valve.m_EmptyValve.Interact(); Log("wheel placed"); } catch (Exception e) { Log("place failed: " + e.Message); }
                yield return Wait(3f);
                Show("placed");
            }
            Log("== done");
            yield return Wait(2f);
            Application.Quit();
        }

        /// <summary>Starts the game and loads two chapters with every hook live, then quits cleanly.</summary>
        private static IEnumerator AllPatchesRun()
        {
            Application.runInBackground = true;
            yield return LoadTestChapter("CH1");
            Log("chapter 1 loaded with every hook live");
            yield return Wait(10f);
            GameManager.Instance.CurrentChapter.LoadChapter("CH2");
            yield return Wait(45f);
            Log("chapter 2 loaded with every hook live");
            Log("== done");
            yield return Wait(2f);
            Application.Quit();
        }

        private static double GpuFrame(Camera cam, RenderTexture rt, Texture2D probe, bool decals)
        {
            var watch = System.Diagnostics.Stopwatch.StartNew();
            for (int e = 0; e < 2; e++)
            {
                if (decals) { cam.enabled = true; DynamicDecals.system.CullProjections(cam); DynamicDecals.system.RenderProjections(cam); }
                cam.Render();
            }
            if (decals) cam.enabled = false;
            var prev = RenderTexture.active;
            RenderTexture.active = rt;
            probe.ReadPixels(new Rect(0, 0, 1, 1), 0, 0); // waits for the graphics card to finish
            RenderTexture.active = prev;
            watch.Stop();
            return watch.Elapsed.TotalMilliseconds;
        }

        /// <summary>How many decals each chapter has, and what drawing them costs the graphics card.</summary>
        private static IEnumerator Perf28b()
        {
            Application.runInBackground = true;
            foreach (var chapter in new[] { "CH1", "CH2" })
            {
                yield return LoadTestChapter(chapter);
                var gm = GameManager.Instance;
                var cam = gm.GameCamera.Camera;
                gm.GameCamera.WeaponCamera.enabled = false;
                cam.enabled = false;
                float n = 0.061f, f = cam.farClipPlane;
                cam.nearClipPlane = n;
                cam.projectionMatrix = EyeProjection(-1.663f, 1.211f, -1.752f, 1.156f, n, f);
                var rt = new RenderTexture(2200, 2200, 24, RenderTextureFormat.ARGB32);
                rt.Create();
                cam.targetTexture = rt;
                var probe = new Texture2D(1, 1, TextureFormat.RGBA32, false);

                int all = 0, active = 0, pooled = 0;
                var kinds = new Dictionary<string, int>();
                foreach (var pr in Resources.FindObjectsOfTypeAll<Projection>())
                {
                    if (!((Component)pr).gameObject.scene.IsValid()) continue;
                    all++;
                    if (!((Component)pr).gameObject.activeInHierarchy || !pr.enabled) continue;
                    active++;
                    if (((Component)pr).name.Contains("Hit_Effect")) pooled++;
                    string k = pr.GetIl2CppType().Name;
                    kinds[k] = kinds.TryGetValue(k, out int c) ? c + 1 : 1;
                }
                var sb = new StringBuilder();
                foreach (var kv in kinds) sb.Append(kv.Key).Append('=').Append(kv.Value).Append(' ');
                Log($"{chapter}: decals in level={all} active={active} hit marks={pooled} kinds: {sb}");

                // A few views around the start of the chapter.
                var start = ((Component)gm.Player).transform.position + Vector3.up * 4.5f;
                for (int view = 0; view < 4; view++)
                {
                    cam.transform.SetPositionAndRotation(start, Quaternion.Euler(10f, view * 90f, 0f));
                    double off = 0, on = 0;
                    for (int i = 0; i < 4; i++) { GpuFrame(cam, rt, probe, false); GpuFrame(cam, rt, probe, true); yield return null; }
                    for (int i = 0; i < 20; i++)
                    {
                        off += GpuFrame(cam, rt, probe, false);
                        yield return null;
                        on += GpuFrame(cam, rt, probe, true);
                        yield return null;
                    }
                    Log($"{chapter} view {view}: two eyes without decals {off / 20:F2} ms, with decals {on / 20:F2} ms");
                }
            }
            Log("== done");
            yield return Wait(2f);
            Application.Quit();
        }

        /// <summary>What the decal fix costs per eye, and whether switching the camera on once is enough.</summary>
        private static IEnumerator Perf28()
        {
            Application.runInBackground = true;
            yield return LoadTestChapter("CH1");
            var gm = GameManager.Instance;
            var cam = gm.GameCamera.Camera;
            var weapon = gm.GameCamera.WeaponCamera;
            cam.enabled = false; weapon.enabled = false;
            float n = 0.061f, f = cam.farClipPlane;
            cam.nearClipPlane = n;
            var eyeProj = EyeProjection(-1.663f, 1.211f, -1.752f, 1.156f, n, f);
            var plain = EyeProjection(-1f, 1f, -1f, 1f, n, f);
            var rt = new RenderTexture(1800, 1800, 24, RenderTextureFormat.ARGB32);
            rt.Create();
            MeleeWeapon axe = null;
            RaycastHit wall = default;
            bool found = false;
            foreach (var w in Resources.FindObjectsOfTypeAll<MeleeWeapon>()) if (((Component)w).gameObject.scene.IsValid()) { axe = w; break; }
            var eye = ((Component)gm.Player).transform.position + Vector3.up * 4.5f;
            for (int a = 0; a < 16 && !found; a++)
                if (Physics.Raycast(eye, Quaternion.Euler(0f, a * 22.5f, 0f) * Vector3.forward, out wall, 12f, ~0, QueryTriggerInteraction.Ignore)) found = true;
            if (!found || axe == null) { Log("no wall or axe"); Log("== done"); yield break; }
            for (int i = 0; i < 4; i++) axe.OnRaycastHit(wall);
            var at = wall.point + wall.normal * 2.5f;
            var look = Quaternion.LookRotation(-wall.normal, Vector3.up);
            var system = DynamicDecals.system;

            // mode 0: plain render; 1: decal calls only; 2: decal calls with the camera switched on each time
            var watch = new System.Diagnostics.Stopwatch();
            for (int round = 0; round < 2; round++)
            {
                foreach (int mode in new[] { 0, 1, 2 })
                {
                    double total = 0, worst = 0;
                    for (int frame = 0; frame < 40; frame++)
                    {
                        cam.transform.SetPositionAndRotation(at, look);
                        cam.projectionMatrix = eyeProj;
                        cam.targetTexture = rt;
                        watch.Restart();
                        for (int e = 0; e < 2; e++)
                        {
                            if (mode == 2) cam.enabled = true;
                            if (mode >= 1) { system.CullProjections(cam); system.RenderProjections(cam); }
                            cam.Render();
                        }
                        if (mode == 2) cam.enabled = false;
                        GL.Flush();
                        watch.Stop();
                        double ms = watch.Elapsed.TotalMilliseconds;
                        total += ms; worst = Math.Max(worst, ms);
                        yield return null;
                    }
                    Log($"round {round} mode {mode}: {total / 40:F2} ms per frame of two eyes (worst {worst:F2})");
                }
            }

            // Does one switched-on render leave the decal system ready for later switched-off renders?
            var fresh = new GameObject("BendyVR_FreshCam").AddComponent<Camera>();
            fresh.CopyFrom(cam);
            fresh.enabled = false;
            fresh.targetTexture = rt;
            fresh.transform.SetPositionAndRotation(at, look);
            fresh.projectionMatrix = plain;
            system.CullProjections(fresh); system.RenderProjections(fresh); fresh.Render();
            Log($"fresh camera, never switched on: centre {CentreMean(rt):F1}");
            SaveRt(rt, "decal_fresh_off");
            yield return null;
            fresh.enabled = true;
            system.CullProjections(fresh); system.RenderProjections(fresh); fresh.Render();
            fresh.enabled = false;
            Log($"fresh camera, switched on once: centre {CentreMean(rt):F1}");
            yield return null;
            for (int frame = 0; frame < 3; frame++)
            {
                system.CullProjections(fresh); system.RenderProjections(fresh); fresh.Render();
                yield return null;
            }
            Log($"fresh camera, off again afterwards: centre {CentreMean(rt):F1}");
            SaveRt(rt, "decal_fresh_after");
            for (int frame = 0; frame < 3; frame++) { fresh.Render(); yield return null; }
            Log($"fresh camera, off, no decal calls: centre {CentreMean(rt):F1}");
            SaveRt(rt, "decal_fresh_nocalls");
            Log("== done");
            yield return Wait(2f);
            Application.Quit();
        }

        /// <summary>Why the axe's wall mark does not show in the eyes, and whether a rising searcher can be hit.</summary>
        private static IEnumerator Survey27b()
        {
            Application.runInBackground = true;
            yield return LoadTestChapter("CH1");
            var gm = GameManager.Instance;
            var cam = gm.GameCamera.Camera;
            var weapon = gm.GameCamera.WeaponCamera;
            cam.enabled = false; weapon.enabled = false;
            float n = 0.061f, f = cam.farClipPlane;
            cam.nearClipPlane = n;
            var plain = EyeProjection(-1f, 1f, -1f, 1f, n, f);
            var eyeProj = EyeProjection(-1.663f, 1.211f, -1.752f, 1.156f, n, f);
            var rt = new RenderTexture(600, 600, 24, RenderTextureFormat.ARGB32);
            rt.Create();
            MeleeWeapon axe = null;
            RaycastHit wall = default;
            bool found = false;
            try
            {
                foreach (var w in Resources.FindObjectsOfTypeAll<MeleeWeapon>()) if (((Component)w).gameObject.scene.IsValid()) { axe = w; break; }
                var eye = ((Component)gm.Player).transform.position + Vector3.up * 4.5f;
                for (int a = 0; a < 16 && !found; a++)
                    if (Physics.Raycast(eye, Quaternion.Euler(0f, a * 22.5f, 0f) * Vector3.forward, out wall, 12f, ~0, QueryTriggerInteraction.Ignore)) found = true;
                Log($"wall={found} main={(Camera.main != null ? Camera.main.name : "none")} decal cameras: {Cameras()}");
            }
            catch (Exception e) { Log("setup failed: " + e); }
            if (!found || axe == null) { Log("== done"); yield break; }
            if (File.ReadAllText(Path.Combine(ModPaths.Data, "BendyVR_dump.flag")).Contains("enemyonly")) goto Enemy;

            var at = wall.point + wall.normal * 2.5f;
            var look = Quaternion.LookRotation(-wall.normal, Vector3.up);
            void Shot(string name)
            {
                DrawEye(cam, weapon, rt, at, look, plain);
                double a = CentreMean(rt);
                SaveRt(rt, name + "_plain");
                DrawEye(cam, weapon, rt, at, look, eyeProj);
                double b = CentreMean(rt);
                SaveRt(rt, name + "_eye");
                Log($"{name}: centre brightness plain={a:F1} eye={b:F1} decal cameras: {Cameras()}");
            }
            yield return null;
            Shot("wall_before");
            try { for (int i = 0; i < 4; i++) axe.OnRaycastHit(wall); } catch (Exception e) { Log("hit failed: " + e.Message); }
            yield return null;
            yield return null;
            Shot("wall_marked");
            VRMainCamera.Ensure(null);
            yield return null;
            yield return null;
            Shot("wall_marked_vrmain");
            try
            {
                if (!DynamicDecals.validCameras.Contains(cam)) DynamicDecals.validCameras.Add(cam);
            }
            catch (Exception e) { Log("add camera failed: " + e.Message); }
            yield return null;
            Shot("wall_marked_added");
            for (int frame = 0; frame < 3; frame++)
            {
                try
                {
                    cam.transform.SetPositionAndRotation(at, look);
                    cam.projectionMatrix = plain;
                    cam.targetTexture = rt;
                    VRRig.PrepareDecals(cam);
                    cam.Render();
                    cam.enabled = false;
                    Log($"wall_marked_prepared frame {frame}: centre brightness={CentreMean(rt):F1}");
                    if (frame == 2) SaveRt(rt, "wall_marked_prepared");
                }
                catch (Exception e) { Log("prepared render failed: " + e); }
                yield return null;
            }

            // The camera drawn by Unity itself, the way the flat game does it.
            cam.projectionMatrix = plain;
            cam.transform.SetPositionAndRotation(at, look);
            cam.targetTexture = rt;
            cam.enabled = true;
            yield return null;
            yield return null;
            yield return new WaitForEndOfFrame();
            cam.enabled = false;
            Log($"wall_marked_unity: centre brightness={CentreMean(rt):F1}");
            SaveRt(rt, "wall_marked_unity");

            // Drawn by hand, telling the decal system about the camera first.
            try
            {
                var system = DynamicDecals.system;
                cam.transform.SetPositionAndRotation(at, look);
                cam.projectionMatrix = plain;
                cam.targetTexture = rt;
                system.CullProjections(cam);
                system.RenderProjections(cam);
                cam.Render();
                Log($"wall_marked_handed: centre brightness={CentreMean(rt):F1}");
                SaveRt(rt, "wall_marked_handed");
            }
            catch (Exception e) { Log("handed render failed: " + e); }

            // ---- a rising searcher, hit with the mod's patch in place
            Enemy:
            yield return LoadTestChapter("CH2");
            Ai.SearcherAi searcher = null;
            try
            {
                foreach (var a in Resources.FindObjectsOfTypeAll<Ai.SearcherAi>())
                    if (((Component)a).gameObject.scene.IsValid()) { searcher = a; if (((Component)a).gameObject.activeInHierarchy) break; }
                if (searcher != null && !((Component)searcher).gameObject.activeInHierarchy) ((Component)searcher).gameObject.SetActive(true);
                MeleeWeapon axe2 = null;
                foreach (var w in Resources.FindObjectsOfTypeAll<MeleeWeapon>()) if (((Component)w).gameObject.scene.IsValid()) { axe2 = w; break; }
                if (searcher != null && axe2 != null)
                {
                    foreach (var thought in new[] { Ai.AiThought.Idle, Ai.AiThought.DistanceActivation, Ai.AiThought.Activate })
                    {
                      try
                      {
                        searcher.SetThought(thought);
                        int before = searcher.m_CurrentHealth;
                        var body = ((Component)searcher).GetComponent<CapsuleCollider>();
                        var target = body != null ? body.bounds.center : ((Component)searcher).transform.position + Vector3.up * 3f;
                        var from = target + ((Component)searcher).transform.forward * 3f;
                        bool hitIt = Physics.SphereCast(from, 0.1f, (target - from).normalized, out var hit, 6f, ~0, QueryTriggerInteraction.Collide);
                        Log($"  ray reached {(hitIt ? hit.collider.name : "nothing")}");
                        VRWeapon.FinishRising(hit.collider);
                        if (hitIt) searcher.Hit(hit, axe2.GetWeaponInfo());
                        Log($"searcher struck while {thought}: health {before} -> {searcher.m_CurrentHealth}, now {searcher.CurrentThought}");
                        searcher.m_CurrentHealth = before;
                      }
                      catch (Exception e) { Log($"searcher struck while {thought} failed: {e.Message} {e.InnerException?.Message}"); }
                    }
                }
                else Log($"searcher={searcher != null} axe={axe2 != null}");
            }
            catch (Exception e) { Log("searcher failed: " + e); }
            Log("== done");
            yield return Wait(2f);
            Application.Quit();
        }

        /// <summary>Measures this round's objects: the axe's wall mark, plushies, the smasher's drops and a searcher spawning.</summary>
        private static IEnumerator Survey27()
        {
            Application.runInBackground = true;
            yield return LoadTestChapter("CH1");

            // ---- the axe's mark on a wall
            var gm = GameManager.Instance;
            Exception af = null;
            try
            {
                MeleeWeapon axe = null;
                foreach (var w in Resources.FindObjectsOfTypeAll<MeleeWeapon>()) if (((Component)w).gameObject.scene.IsValid()) { axe = w; break; }
                Log("axe found=" + (axe != null));
                var eye = ((Component)gm.Player).transform.position + Vector3.up * 4.5f;
                RaycastHit wall = default;
                bool found = false;
                for (int a = 0; a < 16 && !found; a++)
                    if (Physics.Raycast(eye, Quaternion.Euler(0f, a * 22.5f, 0f) * Vector3.forward, out wall, 12f, ~0, QueryTriggerInteraction.Ignore)) found = true;
                Log($"wall found={found} {(found ? PathOf(wall.transform) + " at " + V(wall.point) + " parts=" + Parts(wall.transform) : "")}");
                foreach (var h in Resources.FindObjectsOfTypeAll<HittableObject>())
                    if (((Component)h).gameObject.scene.IsValid()) { Log($"hittable {h.GetIl2CppType().Name} {PathOf(((Component)h).transform)}"); break; }
                if (axe != null && found)
                {
                    axe.OnRaycastHit(wall);
                    Log("OnRaycastHit called on the wall");
                }
            }
            catch (Exception e) { af = e; }
            if (af != null) Log("axe failed: " + af);
            yield return Wait(1f);
            try
            {
                foreach (var t in Resources.FindObjectsOfTypeAll<Transform>())
                {
                    if (!t.name.Contains("Hit_Effect")) continue;
                    Log($"hit effect {PathOf(t)} active={t.gameObject.activeInHierarchy} pos={V(t.position)} parts={Parts(t)}");
                }
            }
            catch (Exception e) { Log("effect scan failed: " + e.Message); }

            yield return LoadTestChapter("CH2");
            gm = GameManager.Instance;

            // ---- plushies and other small props
            try
            {
                int n = 0;
                foreach (var t in Resources.FindObjectsOfTypeAll<Transform>())
                {
                    if (!t.gameObject.scene.IsValid() || n > 60) continue;
                    string name = t.name.ToLowerInvariant();
                    if (name.StartsWith("bendyvr")) continue;
                    if (!(name.Contains("plush") || name.Contains("doll") || name.Contains("toy"))) continue;
                    if (t.parent != null && t.parent.name.ToLowerInvariant() == name) continue;
                    n++;
                    Describe("plush-like", t);
                }
            }
            catch (Exception e) { Log("plush scan failed: " + e); }

            // ---- the smasher's victim, the sewer wheel, the pool balls
            try
            {
                foreach (var s in Resources.FindObjectsOfTypeAll<CH2CSmasherController>())
                {
                    if (!((Component)s).gameObject.scene.IsValid()) continue;
                    Describe("miner hat", s.m_MinerHat != null ? s.m_MinerHat.transform : null);
                    Describe("searcher B", s.m_SearcherB);
                    Log("smasher sewer controller=" + (s.m_SewerController != null));
                }
                foreach (var s in Resources.FindObjectsOfTypeAll<CH2SewerController>())
                {
                    if (!((Component)s).gameObject.scene.IsValid()) continue;
                    Describe("valve pickup", s.m_ValvePickup != null ? ((Component)s.m_ValvePickup).transform : null);
                }
                foreach (var b in Resources.FindObjectsOfTypeAll<PoolBall>())
                    if (((Component)b).gameObject.scene.IsValid()) { Log($"pool ball interactable active={b.m_Interactable.Active}"); break; }
            }
            catch (Exception e) { Log("drops failed: " + e); }

            // ---- a searcher rising out of the floor
            Ai.SearcherAi searcher = null;
            try
            {
                foreach (var a in Resources.FindObjectsOfTypeAll<Ai.SearcherAi>())
                {
                    if (!((Component)a).gameObject.scene.IsValid()) continue;
                    Log($"searcher {PathOf(((Component)a).transform)} goActive={((Component)a).gameObject.activeInHierarchy} thought={a.CurrentThought} active={a.IsActive}");
                    if (searcher == null) searcher = a;
                }
                if (searcher != null)
                {
                    var t = ((Component)searcher).transform;
                    TeleportPlayer(gm.Player, t.position + t.forward * 6f);
                    ((Component)searcher).gameObject.SetActive(true);
                    searcher.Activate();
                    Log("searcher activated");
                }
            }
            catch (Exception e) { Log("searcher failed: " + e); }
            for (int i = 0; i < 28 && searcher != null; i++)
            {
                yield return Wait(0.25f);
                try
                {
                    var t = ((Component)searcher).transform;
                    var cc = ((Component)searcher).GetComponent<CharacterController>();
                    var model = searcher.m_ModelRenderer;
                    var sb = new StringBuilder();
                    foreach (var c in ((Component)searcher).GetComponentsInChildren<Collider>(true))
                        if (c.enabled && c.gameObject.activeInHierarchy) sb.Append($"[{c.name} {(c.isTrigger ? "T" : "S")} L{c.gameObject.layer} y{c.bounds.center.y:F2}] ");
                    var from = t.position + t.forward * 3f + Vector3.up * 3f;
                    string ray = "-";
                    if (Physics.SphereCast(from, 0.1f, (t.position + Vector3.up * 3f - from).normalized, out var hit, 6f, ~0, QueryTriggerInteraction.Collide))
                        ray = $"{hit.collider.name} L{hit.collider.gameObject.layer}";
                    Log($"t={i * 0.25f:F2} thought={searcher.CurrentThought} y={t.position.y:F2} modelY={(model != null ? model.bounds.center.y : 0f):F2} cc={(cc != null && cc.enabled)} health={searcher.m_CurrentHealth} invincible={searcher.m_IsInvincible} colliders={sb} ray={ray}");
                    if (i == 4)
                    {
                        var fake = hit;
                        searcher.Hit(fake, null);
                        Log($"  hit applied: health={searcher.m_CurrentHealth} thought={searcher.CurrentThought}");
                    }
                }
                catch (Exception e) { Log("sample failed: " + e.Message); }
            }
            Log("== done");
            yield return Wait(2f);
            Application.Quit();
        }

        /// <summary>Checks the smasher levers, a projector light starting up, the thrown axe and the tape card behind a wall.</summary>
        private static IEnumerator Round26()
        {
            Application.runInBackground = true;
            yield return Wait(32f);
            SceneManager.LoadSceneAsync("CH1", LoadSceneMode.Single);
            float giveUp = Time.realtimeSinceStartup + 150f;
            while (Time.realtimeSinceStartup < giveUp)
            {
                bool ready = false;
                try { var g = GameManager.Instance; ready = g != null && g.Player != null && g.CurrentChapter != null; } catch { /* still loading */ }
                if (ready) break;
                yield return Wait(1f);
            }
            yield return Wait(6f);
            GameManager.Instance.CurrentChapter.LoadChapter("CH2");
            yield return Wait(30f);

            // ---- the smasher's two levers, pulled in turn
            CH2CSmasherController smasher = null;
            try
            {
                foreach (var s in Resources.FindObjectsOfTypeAll<CH2CSmasherController>()) if (((Component)s).gameObject.scene.IsValid()) smasher = s;
                Log("smasher found=" + (smasher != null));
            }
            catch (Exception e) { Log("smasher failed: " + e); }
            if (smasher != null)
            {
                for (int pull = 0; pull < 6; pull++)
                {
                    string report = "";
                    try
                    {
                        var down = smasher.m_Lever; var up = smasher.m_LeverUp;
                        var lever = down.m_Lever.Active ? down : up;
                        string which = down.m_Lever.Active ? "down" : "up";
                        report = $"pull {pull}: smasherDown={smasher.IsDown} downActive={down.m_Lever.Active} upActive={up.m_Lever.Active} using {which}: {VRLevers.TestPull(lever.m_Lever)}";
                    }
                    catch (Exception e) { report = "pull failed: " + e; }
                    Log(report);
                    float until = Time.realtimeSinceStartup + 40f;
                    bool changed = false;
                    bool wasDown = false;
                    try { wasDown = smasher.IsDown; } catch { /* gone */ }
                    while (!changed && Time.realtimeSinceStartup < until)
                    {
                        yield return Wait(0.5f);
                        try { changed = smasher.IsDown != wasDown && (smasher.m_Lever.m_Lever.Active || smasher.m_LeverUp.m_Lever.Active); } catch { /* gone */ }
                    }
                    yield return Wait(3f);
                    try
                    {
                        foreach (var l in new[] { smasher.m_Lever, smasher.m_LeverUp })
                            Log($"  lever {((Component)l).name} active={l.m_Lever.Active} atLocal={V(((Component)l.m_Lever).transform.localPosition)} original={V(l.m_OriginalPosition)} end={V(l.m_EndPosition.localPosition)}");
                    }
                    catch (Exception e) { Log("lever state failed: " + e.Message); }
                }
            }

            // ---- a projector light drawn the moment it is switched on
            var cam = GameManager.Instance.GameCamera.Camera;
            try
            {
                foreach (var p in Resources.FindObjectsOfTypeAll<ProjectorController>())
                {
                    if (!((Component)p).gameObject.scene.IsValid()) continue;
                    TeleportPlayer(GameManager.Instance.Player, ((Component)p).transform.position + Vector3.up * 2f);
                    p.TurnOn(true);
                    cam.Render();
                    Log("projector switched on and drawn in the same frame");
                    break;
                }
            }
            catch (Exception e) { Log("projector failed: " + e); }
            yield return Wait(3f);

            // ---- every part of the thrown axe
            Exception af = null;
            try
            {
                MeleeWeapon axe = null;
                foreach (var w in Resources.FindObjectsOfTypeAll<MeleeWeapon>()) if (((Component)w).gameObject.scene.IsValid()) { axe = w; break; }
                Log("axe found=" + (axe != null));
                if (axe != null)
                {
                    var parent = new GameObject("BendyVR_ThrowTest").transform;
                    ((Component)axe).transform.SetParent(parent, false);
                    for (int part = 0; part < 7; part++) Log($"thrown axe part {part}: {VRWeapon.DebugThrownPart(axe, parent, part)}");
                }
            }
            catch (Exception e) { af = e; }
            if (af != null) Log("axe failed: " + af);

            // ---- the tape card seen through a wall
            try
            {
                foreach (var log in Resources.FindObjectsOfTypeAll<AudioLog>())
                {
                    if (!((Component)log).gameObject.scene.IsValid()) continue;
                    ((Component)log).gameObject.SetActive(true);
                    log.SetActive(true);
                    log.Interact();
                    break;
                }
            }
            catch (Exception e) { Log("tape failed: " + e); }
            yield return Wait(3f);
            var viewAt = new Vector3(600f, -4300f, 600f);
            GameObject wall = null, camGo = null;
            RenderTexture shot = null;
            Camera photo = null;
            try
            {
                foreach (var c in UnityEngine.Object.FindObjectsOfType<AudioLogModalController>())
                {
                    c.enabled = false;
                    if (c.m_CanvasGroup != null) c.m_CanvasGroup.alpha = 1f;
                    VRObjectives.TestAttachTape(c);
                    VRObjectives.TestPlaceTape(viewAt + Vector3.forward * 6f, viewAt);
                }
                wall = GameObject.CreatePrimitive(PrimitiveType.Cube);
                wall.transform.position = viewAt + Vector3.forward * 3f;
                wall.transform.localScale = new Vector3(30f, 30f, 0.5f);
                wall.GetComponent<MeshRenderer>().material.color = new Color(0.45f, 0.3f, 0.2f);
                camGo = new GameObject("BendyVR_TestCam");
                camGo.transform.position = viewAt;
                photo = camGo.AddComponent<Camera>();
                photo.enabled = false;
                photo.fieldOfView = 60f;
                photo.clearFlags = CameraClearFlags.SolidColor;
                photo.backgroundColor = Color.black;
                shot = new RenderTexture(800, 800, 24, RenderTextureFormat.ARGB32);
            }
            catch (Exception e) { Log("tape view failed: " + e); }
            yield return Wait(1f);
            try { if (photo != null) Photograph(photo, shot, "tape_through_wall"); } catch (Exception e) { Log("photo failed: " + e.Message); }
            Log("== done");
            yield return Wait(2f);
            Application.Quit(); // a clean exit, so that the whole log reaches the disk
        }

        /// <summary>Checks the stage, the instant pause close, the tape position and the death tunnel in each eye.</summary>
        private static IEnumerator Round25()
        {
            Application.runInBackground = true;
            yield return Wait(32f);
            VRUI.CreateStage();
            SceneManager.LoadSceneAsync("CH1", LoadSceneMode.Single);
            float giveUp = Time.realtimeSinceStartup + 150f;
            while (Time.realtimeSinceStartup < giveUp)
            {
                bool ready = false;
                try { var g = GameManager.Instance; ready = g != null && g.Player != null && g.CurrentChapter != null; } catch { /* still loading */ }
                if (ready) break;
                yield return Wait(1f);
            }
            yield return Wait(6f);
            GameManager.Instance.CurrentChapter.LoadChapter("CH2");

            // ---- the title on its own panel, while subtitles stay on the main one
            yield return Wait(25f);
            try { GameManager.Instance.ShowChapterTitle("MENU/CH2_LABEL", "MENU/CH2_TITLE", false); } catch (Exception e) { Log("title failed: " + e); }
            float titleWait = Time.realtimeSinceStartup + 10f;
            ChapterTitleModalController title = null;
            while (title == null && Time.realtimeSinceStartup < titleWait)
            {
                try { title = UnityEngine.Object.FindObjectOfType<ChapterTitleModalController>(); } catch { /* loading */ }
                yield return Wait(0.2f);
            }
            Log("title found=" + (title != null));
            yield return Wait(2.5f);
            try
            {
                if (title != null)
                {
                    var c = ((Component)title).GetComponentInParent<Canvas>().rootCanvas;
                    Log($"title twist check: stage camera on={VRUI.StageTexture != null}");
                    Log($"title canvas {PathOf(c.transform)} camera={(c.worldCamera != null ? c.worldCamera.name : "-")} layer={c.gameObject.layer} layer30='{LayerMask.LayerToName(30)}'");
                    SaveRt(VRUI.StageTexture, "stage_title");
                }
                foreach (var s in UnityEngine.Object.FindObjectsOfType<MainSubtitlesController>())
                {
                    var c = ((Component)s).GetComponentInParent<Canvas>().rootCanvas;
                    Log($"subtitle canvas {PathOf(c.transform)} layer={c.gameObject.layer} separate={title == null || c != ((Component)title).GetComponentInParent<Canvas>().rootCanvas}");
                }
            }
            catch (Exception e) { Log("stage failed: " + e); }
            yield return Wait(8f);
            try { Log($"after the title: stage canvases closed={UnityEngine.Object.FindObjectOfType<ChapterTitleModalController>() == null}"); } catch { /* gone */ }

            // ---- pausing and instantly closing, twice, once from the options page
            var gm = GameManager.Instance;
            for (int round = 0; round < 2; round++)
            {
                Exception pf = null;
                try { gm.Pause(); } catch (Exception e) { pf = e; }
                if (pf != null) Log("pause failed: " + pf);
                yield return new WaitForSecondsRealtime(2.5f);
                try
                {
                    var menu = gm.m_PauseMenu;
                    Log($"paused={gm.isPaused} menu={menu != null} timeScale={Time.timeScale}");
                    if (round == 1 && menu != null) menu.ShowOptionsMenu();
                }
                catch (Exception e) { Log("pause state failed: " + e.Message); }
                yield return new WaitForSecondsRealtime(1.5f);
                float closedAt = Time.realtimeSinceStartup;
                try { gm.m_PauseMenu.PlayOutComplete(); } catch (Exception e) { Log("close failed: " + e); }
                yield return null;
                try { Log($"closed: paused={gm.isPaused} menu={gm.m_PauseMenu != null} timeScale={Time.timeScale} ready={gm.isPauseReady} after {Time.realtimeSinceStartup - closedAt:F3}s"); }
                catch (Exception e) { Log("closed state failed: " + e.Message); }
                yield return new WaitForSecondsRealtime(2f);
            }

            // ---- where the tape's card would stand
            try
            {
                foreach (var log in Resources.FindObjectsOfTypeAll<AudioLog>())
                {
                    if (!((Component)log).gameObject.scene.IsValid()) continue;
                    ((Component)log).gameObject.SetActive(true);
                    log.SetActive(true);
                    log.Interact();
                    Log($"tape at {V(((Component)log).transform.position)}");
                    break;
                }
            }
            catch (Exception e) { Log("tape failed: " + e); }
            yield return Wait(3f);
            try
            {
                foreach (var c in UnityEngine.Object.FindObjectsOfType<AudioLogModalController>())
                {
                    VRObjectives.TestAttachTape(c);
                    var viewer = c.m_DataVO.LogWorldPosition + new Vector3(4f, 1.5f, 3f);
                    Log($"tape data position={V(c.m_DataVO.LogWorldPosition)} card spot={V(VRObjectives.FindTapeSpot(viewer, 3.05f))}");
                }
            }
            catch (Exception e) { Log("tape spot failed: " + e); }

            // ---- the death tunnel, as each eye sees it
            VisionEffectController vision = null;
            DeathController death = null;
            Exception df = null;
            var cam = gm.GameCamera.Camera;
            var weapon = gm.GameCamera.WeaponCamera;
            try
            {
                foreach (var v in Resources.FindObjectsOfTypeAll<VisionEffectController>()) if (((Component)v).gameObject.scene.IsValid()) vision = v;
                foreach (var d in Resources.FindObjectsOfTypeAll<DeathController>()) if (((Component)d).gameObject.scene.IsValid()) death = d;
                Log($"vision={(vision != null ? PathOf(((Component)vision).transform) : "none")} death={(death != null ? PathOf(((Component)death).transform) : "none")}");
                if (vision != null)
                {
                    var m = vision.VisionMaterial;
                    Log($"vision material={(m != null ? m.name : "-")} shader={(m != null && m.shader != null ? m.shader.name : "-")} post={(vision.PostProcessScript != null ? PathOf(vision.PostProcessScript.transform) : "none")} postEnabled={(vision.PostProcessScript != null && vision.PostProcessScript.enabled)}");
                    if (m != null && m.shader != null)
                        for (int i = 0; i < m.shader.GetPropertyCount(); i++) Log($"  property {m.shader.GetPropertyName(i)} {m.shader.GetPropertyType(i)}");
                }
                foreach (var a in Resources.FindObjectsOfTypeAll<AmplifyPostProcess>())
                    if (((Component)a).gameObject.scene.IsValid()) Log($"post effect on {PathOf(a.transform)} enabled={a.enabled} material={(a.PostProcessMat != null ? a.PostProcessMat.name : "-")}");
                if (death != null)
                {
                    TeleportPlayer(gm.Player, death.m_StartLocation.position);
                    foreach (var r in ((Component)death).GetComponentsInChildren<Renderer>(true))
                        Log($"tunnel renderer {PathOf(r.transform)} active={r.gameObject.activeInHierarchy} shader={(r.sharedMaterial != null && r.sharedMaterial.shader != null ? r.sharedMaterial.shader.name : "-")} layer={r.gameObject.layer} {Box(r.bounds)}");
                    Log($"tunnel start={V(death.m_StartLocation.position)} forward={V(death.m_StartLocation.forward)}");
                }
            }
            catch (Exception e) { df = e; }
            if (df != null) Log("tunnel failed: " + df);
            yield return Wait(3f);
            if (death != null)
            {
                float n = 0.061f, f = cam.farClipPlane;
                cam.enabled = false; weapon.enabled = false;
                cam.nearClipPlane = n;
                var left = EyeProjection(-1.663f, 1.211f, -1.752f, 1.156f, n, f);
                var right = EyeProjection(-1.211f, 1.663f, -1.752f, 1.156f, n, f);
                var rt = new RenderTexture(800, 800, 24, RenderTextureFormat.ARGB32, RenderTextureReadWrite.Default);
                rt.Create();
                var centre = death.m_StartLocation.position + Vector3.up * 4.8f;
                var look = Quaternion.LookRotation(death.m_StartLocation.forward, Vector3.up);
                var eyeOffset = look * Vector3.right * (0.0315f * 3.05f);
                foreach (bool effect in new[] { false, true })
                {
                    try { if (effect && vision != null) vision.BeginEffect(true); } catch (Exception e) { Log("begin failed: " + e.Message); }
                    yield return Wait(effect ? 5f : 1f);
                    yield return null;
                    string tag = effect ? "vision" : "plain";
                    DrawEye(cam, weapon, rt, centre - eyeOffset, look, left);
                    SaveRt(rt, $"tunnel_{tag}_left");
                    DrawEye(cam, weapon, rt, centre + eyeOffset, look, right);
                    SaveRt(rt, $"tunnel_{tag}_right");
                }
                cam.targetTexture = null;
            }
            Log("== done");
        }

        private static void Photograph(Camera cam, RenderTexture rt, string name)
        {
            cam.targetTexture = rt;
            cam.Render();
            SaveRt(rt, name);
        }

        /// <summary>Checks this round's work in the real Chapter 2 opening, with the real game code.</summary>
        private static IEnumerator Round24()
        {
            Application.runInBackground = true;
            yield return Wait(32f);
            SceneManager.LoadSceneAsync("CH1", LoadSceneMode.Single);
            float giveUp = Time.realtimeSinceStartup + 150f;
            while (Time.realtimeSinceStartup < giveUp)
            {
                bool ready = false;
                try { var g = GameManager.Instance; ready = g != null && g.Player != null && g.CurrentChapter != null; } catch { /* still loading */ }
                if (ready) break;
                yield return Wait(1f);
            }
            yield return Wait(6f);
            GameManager.Instance.CurrentChapter.LoadChapter("CH2");
            yield return Wait(45f);

            // ---- photographs of the vignette and the tape card, away from the level
            var camGo = new GameObject("BendyVR_TestCam");
            camGo.transform.position = new Vector3(0f, -4000f, 0f);
            var cam = camGo.AddComponent<Camera>();
            cam.enabled = false;
            cam.clearFlags = CameraClearFlags.SolidColor;
            cam.backgroundColor = new Color(0.75f, 0.72f, 0.65f);
            cam.fieldOfView = 100f;
            cam.nearClipPlane = 0.05f;
            cam.farClipPlane = 30f;
            cam.cullingMask = 1;
            var rt = new RenderTexture(900, 900, 24, RenderTextureFormat.ARGB32);
            Exception vf = null;
            try
            {
                foreach (float level in new[] { 0.2f, 0.4f, 0.6f, 0.8f, 1f })
                {
                    VRDamageVignette.Preview(level, camGo.transform);
                    Photograph(cam, rt, $"vignette_{level * 100f:F0}");
                }
                VRDamageVignette.Preview(0f, camGo.transform);
            }
            catch (Exception e) { vf = e; }
            if (vf != null) Log("vignette failed: " + vf);

            // ---- damage counting
            HurtBordersController hurt = null;
            Exception hf = null;
            try
            {
                GameManager.Instance.ShowHurtBorder(true);
                hurt = GameManager.Instance.m_HurtBordersController;
                Log($"hurt controller exists={hurt != null}");
                Log($"hurt after a hit: hits={hurt.m_HitCount} max={hurt.m_HitMax} relax={hurt.m_RelaxTime}");
                GameManager.Instance.ShowHurtBorder(true);
                Log($"hurt after two hits: hits={hurt.m_HitCount}");
            }
            catch (Exception e) { hf = e; }
            if (hf != null) Log("hurt failed: " + hf);
            float hurtStart = Time.realtimeSinceStartup;
            int lastHits = -1;
            while (hurt != null && Time.realtimeSinceStartup - hurtStart < 20f)
            {
                if (hurt.m_HitCount != lastHits) { lastHits = hurt.m_HitCount; Log($"hurt t={Time.realtimeSinceStartup - hurtStart:F1} hits={lastHits}"); }
                yield return Wait(0.25f);
            }

            // ---- the gate lever's track
            Exception gf = null;
            CH2MainGateSwitchController gate = null;
            Transform lever = null;
            try
            {
                foreach (var g in Resources.FindObjectsOfTypeAll<CH2MainGateSwitchController>())
                    if (((Component)g).gameObject.scene.IsValid()) gate = g;
                Log("gate controller found=" + (gate != null));
                Log("switch boxes=" + Resources.FindObjectsOfTypeAll<InteractableSwitchBox>().Length);
                foreach (var sb in Resources.FindObjectsOfTypeAll<InteractableSwitchBox>())
                {
                    var section = ((Component)sb).transform.parent;
                    foreach (var part in section.GetComponentsInChildren<Transform>(true))
                    {
                        string where = PathOf(part);
                        if (where.Contains("Interactable_Switch_Box") && !where.EndsWith("Box") && !where.EndsWith("(1)") && !where.EndsWith("(2)")) continue;
                        Log($"hallway {where} active={part.gameObject.activeInHierarchy} pos={V(part.position)} local={V(part.localPosition)} scripts={ScriptsOn(part)}renderer={part.GetComponent<MeshRenderer>() != null} collider={part.GetComponent<Collider>() != null}");
                    }
                    break;
                }
                foreach (var c in GameObject.Find("[CHAPTER_CONTROLLERS]") != null ? GameObject.Find("[CHAPTER_CONTROLLERS]").GetComponentsInChildren<BaseController>(true) : new Il2CppInterop.Runtime.InteropTypes.Arrays.Il2CppReferenceArray<BaseController>(0))
                    Log($"chapter controller {c.GetIl2CppType().Name} {PathOf(((Component)c).transform)}");
                foreach (var sb in Resources.FindObjectsOfTypeAll<InteractableSwitchBox>()) Log($"switch box {PathOf(((Component)sb).transform)} loaded={((Component)sb).gameObject.scene.IsValid()}");
                foreach (var mb in Resources.FindObjectsOfTypeAll<MonoBehaviour>())
                {
                    string type = mb.GetIl2CppType().Name;
                    if (!mb.gameObject.scene.IsValid()) continue;
                    string lower = (type + " " + mb.name).ToLowerInvariant();
                    if (lower.Contains("gate") || (lower.Contains("lever") && !type.Contains("Light")) || type.Contains("PowerLever"))
                        Log($"gate-like {type} {PathOf(mb.transform)} active={mb.gameObject.activeInHierarchy} parentScripts={ScriptsOn(mb.transform.parent)}");
                }
                if (gate != null)
                {
                    lever = gate.m_GateSwitch;
                    var end = gate.m_GateSwitchEndPos;
                    var interact = gate.m_GateSwitchInteract;
                    Log($"gate lever {PathOf(lever)} start={V(lever.position)} end={PathOf(end)} endWorld={V(end.position)} endAsLocal={V(lever.parent.TransformPoint(end.localPosition))} sameParent={end.parent == lever.parent} endInsideLever={end.IsChildOf(lever)}");
                    Log($"gate interact {PathOf(((Component)interact).transform)} active={interact.Active} switches={gate.m_ActiveSwitches}/{gate.m_MaxSwitches}");
                    foreach (var r in lever.GetComponentsInChildren<MeshRenderer>(true)) Log($"gate renderer {PathOf(r.transform)} static={r.isPartOfStaticBatch} {Box(r.bounds)}");
                    gate.DOGateRise();
                }
            }
            catch (Exception e) { gf = e; }
            if (gf != null) Log("gate failed: " + gf);
            yield return Wait(6f);
            try { if (lever != null) Log($"gate lever after the game moved it={V(lever.position)}"); } catch { /* gone */ }

            // ---- pool balls
            var balls = new List<PoolBall>();
            Exception bf = null;
            try
            {
                foreach (var b in Resources.FindObjectsOfTypeAll<PoolBall>())
                    if (((Component)b).gameObject.scene.IsValid()) balls.Add(b);
                foreach (var b in balls)
                    Log($"ball {((Component)b).name} y={((Component)b).transform.position.y:F3} layer={((Component)b).gameObject.layer} regular={VRRegularInteractables.IsRegular(b.m_Interactable)} kin={b.m_RigidBody.isKinematic} cd={b.m_RigidBody.collisionDetectionMode}");
                foreach (var b in balls)
                    if (((Component)b).name.Contains("White")) { b.m_RigidBody.velocity = new Vector3(-9f, 0f, 0f); Log("white ball struck"); }
            }
            catch (Exception e) { bf = e; }
            if (bf != null) Log("balls failed: " + bf);
            yield return Wait(8f);
            try
            {
                foreach (var b in balls)
                    Log($"ball after strike {((Component)b).name} pos={V(((Component)b).transform.position)} speed={b.m_RigidBody.velocity.magnitude:F2}");
            }
            catch (Exception e) { Log("balls failed: " + e.Message); }

            // ---- the tape card
            Exception tf = null;
            try
            {
                foreach (var log in Resources.FindObjectsOfTypeAll<AudioLog>())
                {
                    if (!((Component)log).gameObject.scene.IsValid()) continue;
                    var i = ((Component)log).GetComponentInChildren<Interactable>(true);
                    if (i == null) continue;
                    ((Component)log).gameObject.SetActive(true);
                    i.SetActive(true);
                    i.Interact();
                    Log("tape started");
                    break;
                }
            }
            catch (Exception e) { tf = e; }
            if (tf != null) Log("tape failed: " + tf);
            yield return Wait(4f);
            try
            {
                foreach (var c in UnityEngine.Object.FindObjectsOfType<AudioLogModalController>())
                {
                    for (var up = c.m_LogLbl.transform; up != null; up = up.parent) Log($"tape scale {up.name}={V(up.localScale)}");
                    c.enabled = false; // it hides itself when the listener is far from the tape
                    if (c.m_CanvasGroup != null) c.m_CanvasGroup.alpha = 1f;
                    for (var up = c.m_LogLbl.transform; up != null && up != ((Component)c).transform; up = up.parent) up.localScale = Vector3.one;
                    var canvas = VRObjectives.TestAttachTape(c);
                    canvas.gameObject.layer = 0;
                    canvas.SetPositionAndRotation(camGo.transform.position + camGo.transform.forward * 4f, camGo.transform.rotation);
                    var l = c.m_LogLbl;
                    Log($"tape card world width={c.m_LogLbl.rectTransform.rect.width * c.m_LogLbl.rectTransform.lossyScale.x:F3} lines={l.textInfo.lineCount} font={l.fontSize} auto={l.enableAutoSizing} rect={l.rectTransform.rect.width:F0}x{l.rectTransform.rect.height:F0} letterWorld={l.fontSize * canvas.lossyScale.y:F3} worldScale={VRRig.WorldScale:F2}");
                    cam.fieldOfView = 75f;
                }
            }
            catch (Exception e) { Log("tape card failed: " + e); }
            yield return null;
            yield return new WaitForEndOfFrame();
            try { Photograph(cam, rt, "tape_card"); } catch (Exception e) { Log("tape photo failed: " + e.Message); }
            Log("== done");
        }

        private static string Box(Bounds b) => $"centre={V(b.center)} size={V(b.size)}";

        /// <summary>Measures the Chapter 2 objects the hands-on interactions are built from.</summary>
        private static IEnumerator Survey24()
        {
            Application.runInBackground = true;
            yield return Wait(32f);
            SceneManager.LoadSceneAsync("CH2", LoadSceneMode.Single);
            float giveUp = Time.realtimeSinceStartup + 150f;
            while (Time.realtimeSinceStartup < giveUp)
            {
                bool ready = false;
                try { var g = GameManager.Instance; ready = g != null && g.Player != null && g.GameCamera != null; } catch { /* still loading */ }
                if (ready) break;
                yield return Wait(1f);
            }
            yield return Wait(12f);
            Exception f = null;
            try
            {
                foreach (var b in Resources.FindObjectsOfTypeAll<PoolBall>())
                {
                    if (!((Component)b).gameObject.scene.IsValid()) continue;
                    var rb = b.m_RigidBody;
                    var c = ((Component)b).GetComponentInChildren<Collider>(true);
                    var r = ((Component)b).GetComponentInChildren<MeshRenderer>(true);
                    var i = b.m_Interactable;
                    Log($"ball {PathOf(((Component)b).transform)} active={((Component)b).gameObject.activeInHierarchy} pos={V(((Component)b).transform.position)} scale={V(((Component)b).transform.lossyScale)} layer={((Component)b).gameObject.layer}");
                    Log("  body=" + (rb != null ? $"{PathOf(rb.transform)} mass={rb.mass} drag={rb.drag} ang={rb.angularDrag} kin={rb.isKinematic} grav={rb.useGravity} cons={rb.constraints} cd={rb.collisionDetectionMode}" : "none"));
                    Log("  collider=" + (c != null ? $"{c.GetIl2CppType().Name} {PathOf(c.transform)} trig={c.isTrigger} layer={c.gameObject.layer} {Box(c.bounds)}" : "none"));
                    Log("  renderer=" + (r != null ? $"static={r.isPartOfStaticBatch} {Box(r.bounds)}" : "none") + " interactable=" + (i != null ? $"{PathOf(((Component)i).transform)} active={i.Active}" : "none"));
                }
                foreach (var m in Resources.FindObjectsOfTypeAll<InteractableMusicalInstrument>())
                {
                    if (!((Component)m).gameObject.scene.IsValid()) continue;
                    var c = ((Component)m).GetComponent<Collider>();
                    var rs = ((Component)m).GetComponentsInChildren<MeshRenderer>(true);
                    Log($"instrument {PathOf(((Component)m).transform)} type={m.InstrumentType} active={m.Active} go={((Component)m).gameObject.activeInHierarchy} model=" + (m.m_Instrument != null ? PathOf(m.m_Instrument) : "-"));
                    Log("  collider=" + (c != null ? c.GetIl2CppType().Name + " " + Box(c.bounds) : "none") + $" renderers={rs.Length} first=" + (rs.Length > 0 ? rs[0].name + " " + Box(rs[0].bounds) : "-"));
                }
                foreach (var g in Resources.FindObjectsOfTypeAll<CH2MainGateSwitchController>())
                {
                    if (!((Component)g).gameObject.scene.IsValid()) continue;
                    var t = g.m_GateSwitch; var e = g.m_GateSwitchEndPos; var i = g.m_GateSwitchInteract;
                    Log($"gate lever {PathOf(t)} pos={V(t.position)} local={V(t.localPosition)} end {PathOf(e)} pos={V(e.position)} local={V(e.localPosition)} endChildOfLever={e.IsChildOf(t)} sameParent={e.parent == t.parent}");
                    Log($"  interact {PathOf(((Component)i).transform)} active={i.Active} max={g.m_MaxSwitches}");
                    foreach (var r in t.GetComponentsInChildren<MeshRenderer>(true)) Log($"  renderer {PathOf(r.transform)} static={r.isPartOfStaticBatch} {Box(r.bounds)}");
                }
                foreach (var pc in Resources.FindObjectsOfTypeAll<ProjectorController>())
                    if (((Component)pc).gameObject.scene.IsValid()) Log($"projector {PathOf(((Component)pc).transform)}");
                Log($"standard shader={Shader.Find("Standard") != null} ui shader={Shader.Find("UI/Default") != null}");
            }
            catch (Exception e) { f = e; }
            if (f != null) Log("scan failed: " + f);

            // How the game counts damage.
            Exception hf = null;
            HurtBordersController hurt = null;
            try
            {
                hurt = GameManager.Instance.m_HurtBordersController;
                Log($"hurt start hits={hurt.m_HitCount} max={hurt.m_HitMax} relax={hurt.m_RelaxTime}");
                for (int n = 0; n < 2; n++) { hurt.ShowBorder(true); Log($"hurt after hit {n + 1}: hits={hurt.m_HitCount} isHit={hurt.m_IsHit} isMax={hurt.m_IsHitMax}"); }
            }
            catch (Exception e) { hf = e; }
            if (hf != null) Log("hurt failed: " + hf);
            float hurtStart = Time.realtimeSinceStartup;
            int lastHits = -1;
            while (hurt != null && Time.realtimeSinceStartup - hurtStart < 25f)
            {
                if (hurt.m_HitCount != lastHits) { lastHits = hurt.m_HitCount; Log($"hurt t={Time.realtimeSinceStartup - hurtStart:F1} hits={lastHits} timer={hurt.m_Timer:F1}"); }
                yield return Wait(0.25f);
            }

            // The tape card as the game lays it out.
            Exception tf = null;
            try
            {
                foreach (var log in Resources.FindObjectsOfTypeAll<AudioLog>())
                {
                    if (!((Component)log).gameObject.scene.IsValid()) continue;
                    var i = ((Component)log).GetComponentInChildren<Interactable>(true);
                    Log($"tape {PathOf(((Component)log).transform)} interactable={i != null}");
                    if (i == null) continue;
                    ((Component)log).gameObject.SetActive(true);
                    i.SetActive(true);
                    i.Interact();
                    Log("tape started");
                    break;
                }
            }
            catch (Exception e) { tf = e; }
            if (tf != null) Log("tape failed: " + tf);
            for (int n = 0; n < 4; n++)
            {
                yield return Wait(3f);
                Exception cf = null;
                try
                {
                    foreach (var c in UnityEngine.Object.FindObjectsOfType<AudioLogModalController>())
                        foreach (var l in new[] { c.m_NameLbl, c.m_LogLbl })
                        {
                            var rt = l.rectTransform;
                            Log($"card {PathOf(rt)} rect={rt.rect.width:F0}x{rt.rect.height:F0} anchors={rt.anchorMin}-{rt.anchorMax} font={l.fontSize} auto={l.enableAutoSizing} min={l.fontSizeMin} max={l.fontSizeMax} wrap={l.enableWordWrapping} lines={l.textInfo.lineCount} chars={l.text.Length} visible={l.maxVisibleCharacters} preferred={l.preferredWidth:F0}x{l.preferredHeight:F0}");
                            foreach (var layout in l.GetComponentsInParent<UnityEngine.EventSystems.UIBehaviour>(true))
                                if (!layout.GetIl2CppType().Name.Contains("TextMesh")) Log($"   on {PathOf(layout.transform)}: {layout.GetIl2CppType().Name}");
                        }
                }
                catch (Exception e) { cf = e; }
                if (cf != null) Log("card failed: " + cf.Message);
            }
            Log("== done");
        }

        /// <summary>Plays the real Chapter 2 opening, recording the title, the fade and anything visible on the UI panel.</summary>
        private static IEnumerator TitleCheck()
        {
            Application.runInBackground = true;
            yield return Wait(32f);
            SceneManager.LoadSceneAsync("CH1", LoadSceneMode.Single);
            float giveUp = Time.realtimeSinceStartup + 150f;
            while (Time.realtimeSinceStartup < giveUp)
            {
                bool ready = false;
                try { var g = GameManager.Instance; ready = g != null && g.Player != null && g.CurrentChapter != null; } catch { /* still loading */ }
                if (ready) break;
                yield return Wait(1f);
            }
            yield return Wait(6f);
            Exception f = null;
            try { GameManager.Instance.CurrentChapter.LoadChapter("CH2"); Log("LoadChapter(CH2) called, headset active=" + VRSystem.Active); }
            catch (Exception e) { f = e; }
            if (f != null) { Log("load failed: " + f); Log("== done"); yield break; }

            var last = new Dictionary<string, string>();
            bool wasTitle = false;
            int shots = 0;
            float start = Time.realtimeSinceStartup, nextShot = 0f;
            while (Time.realtimeSinceStartup - start < 110f)
            {
                float t = Time.realtimeSinceStartup - start;
                Exception sf = null;
                try
                {
                    if (VRUI.TitleShowing != wasTitle)
                    {
                        wasTitle = VRUI.TitleShowing;
                        Log($"t={t:F1} title showing={wasTitle} fade={VRSystem.FadeAlpha:F2} backdrop={VRUI.TitleBackdropAlpha:F2}");
                    }
                    var now = new HashSet<string>();
                    foreach (var canvas in UnityEngine.Object.FindObjectsOfType<Canvas>())
                        foreach (var g in canvas.GetComponentsInChildren<UnityEngine.UI.Graphic>())
                        {
                            string path = PathOf(g.transform);
                            float seen = g.color.a * g.canvasRenderer.GetInheritedAlpha();
                            if (!g.isActiveAndEnabled || seen <= 0.02f || g.canvasRenderer.cull || path.Contains("Crosshair") || path.Contains("BendyVR")) continue;
                            now.Add(path);
                            if (last.ContainsKey(path)) continue;
                            var image = g.TryCast<UnityEngine.UI.Image>();
                            var label = g.TryCast<TMPro.TextMeshProUGUI>();
                            string art = image != null && image.sprite != null ? image.sprite.name : label != null ? "text '" + label.text + "'" : "-";
                            last[path] = art;
                            Log($"t={t:F1} visible {path} {art} alpha={seen:F2} fade={VRSystem.FadeAlpha:F2} backdrop={VRUI.TitleBackdropAlpha:F2}");
                        }
                    foreach (var path in new List<string>(last.Keys))
                        if (!now.Contains(path)) { last.Remove(path); Log($"t={t:F1} gone {path}"); }
                    var borders = GameManager.Instance != null ? GameManager.Instance.m_HurtBordersController : null;
                    if (borders != null && !last.ContainsKey("#hurt"))
                    {
                        var group = ((Component)borders).GetComponent<CanvasGroup>();
                        last["#hurt"] = "logged";
                        Log($"t={t:F1} hurt border group alpha={(group != null ? group.alpha : -1f):F2}");
                    }
                    if (wasTitle && t >= nextShot && shots < 6)
                    {
                        nextShot = t + 1.5f;
                        shots++;
                        SaveRt(VRUI.UiTexture, "title_ui_" + shots);
                        if (VRSystem.Active) SaveRt(VRRig.LeftEyeTexture, "title_eye_" + shots);
                    }
                }
                catch (Exception e) { sf = e; }
                last.Remove("#hurt");
                if (sf != null) Log("sample failed: " + sf.Message);
                yield return Wait(0.2f);
            }
            Log("== done");
        }

        /// <summary>Goes from Chapter 1 into Chapter 2 the way the game does, recording every new thing on screen.</summary>
        private static IEnumerator LoaderCheck()
        {
            Application.runInBackground = true;
            yield return Wait(32f);
            SceneManager.LoadSceneAsync("CH1", LoadSceneMode.Single);
            float giveUp = Time.realtimeSinceStartup + 150f;
            while (Time.realtimeSinceStartup < giveUp)
            {
                bool ready = false;
                try { var g = GameManager.Instance; ready = g != null && g.Player != null && g.CurrentChapter != null; } catch { /* still loading */ }
                if (ready) break;
                yield return Wait(1f);
            }
            yield return Wait(6f);
            Exception f = null;
            try { GameManager.Instance.CurrentChapter.LoadChapter("CH2"); Log("LoadChapter(CH2) called"); }
            catch (Exception e) { f = e; }
            if (f != null) { Log("load failed: " + f); Log("== done"); yield break; }

            var seen = new HashSet<string>();
            float start = Time.realtimeSinceStartup;
            while (Time.realtimeSinceStartup - start < 75f)
            {
                Exception sf = null;
                try
                {
                    foreach (var canvas in UnityEngine.Object.FindObjectsOfType<Canvas>())
                    {
                        foreach (var g in canvas.GetComponentsInChildren<UnityEngine.UI.Graphic>())
                        {
                            string path = PathOf(g.transform);
                            if (!g.isActiveAndEnabled || g.color.a <= 0.01f || path.Contains("TitleScreen") || path.Contains("Crosshair")) continue;
                            if (!seen.Add(path)) continue;
                            var r = g.rectTransform.rect;
                            var image = g.TryCast<UnityEngine.UI.Image>();
                            var raw = g.TryCast<UnityEngine.UI.RawImage>();
                            string art = image != null && image.sprite != null ? image.sprite.name : raw != null && raw.texture != null ? raw.texture.name : "-";
                            Log($"t={Time.realtimeSinceStartup - start:F1} ui {path} {g.GetIl2CppType().Name} art={art} size=({r.width:F0},{r.height:F0}) pos={V(g.rectTransform.anchoredPosition)} alpha={g.color.a:F2}");
                        }
                    }
                }
                catch (Exception e) { sf = e; }
                if (sf != null) Log("sample failed: " + sf.Message);
                yield return Wait(0.15f);
            }
            Log("== done");
        }

        /// <summary>Plays into Chapter 2, listing what is on screen, and every switch-like interactable in the level.</summary>
        private static IEnumerator Chapter2Check()
        {
            Application.runInBackground = true;
            yield return Wait(32f);
            ListScreenElements("title");
            SceneManager.LoadSceneAsync("CH2", LoadSceneMode.Single);
            float start = Time.realtimeSinceStartup;
            bool ready = false;
            int shots = 0;
            while (Time.realtimeSinceStartup - start < 150f && !ready)
            {
                try { var g = GameManager.Instance; ready = g != null && g.Player != null && g.GameCamera != null && g.GameCamera.Camera != null; } catch { /* still loading */ }
                yield return Wait(1f);
                if (++shots % 8 == 0) ListScreenElements($"loading t={Time.realtimeSinceStartup - start:F0}");
            }
            Log("player ready=" + ready);
            for (int i = 0; i < 5; i++)
            {
                yield return Wait(3f);
                ListScreenElements($"in game t={Time.realtimeSinceStartup - start:F0}");
            }
            Exception f = null;
            try
            {
                var groups = new Dictionary<string, int>();
                foreach (var i in Resources.FindObjectsOfTypeAll<Interactable>())
                {
                    var go = ((Component)i).gameObject;
                    if (!go.scene.IsValid()) continue;
                    string type = i.GetIl2CppType().Name;
                    string name = go.name;
                    string key = type + " | " + System.Text.RegularExpressions.Regex.Replace(name, @"\s*\(\d+\)$", "");
                    groups[key] = groups.TryGetValue(key, out int n) ? n + 1 : 1;
                    string lower = (type + name).ToLowerInvariant();
                    if (lower.Contains("switch") || lower.Contains("button") || lower.Contains("lever") || lower.Contains("gate") || lower.Contains("breaker") || lower.Contains("plunger"))
                        Log($"switch-like {type} {PathOf(go.transform)} pos={V(go.transform.position)} parentScripts={ScriptsOn(go.transform.parent)}");
                }
                foreach (var kv in groups) Log($"interactables {kv.Value,3} x {kv.Key}");
            }
            catch (Exception e) { f = e; }
            if (f != null) Log("scan failed: " + f);
            Log("== done");
        }

        private static string ScriptsOn(Transform t)
        {
            if (t == null) return "-";
            var sb = new StringBuilder();
            foreach (var c in t.GetComponents<MonoBehaviour>()) sb.Append(c.GetIl2CppType().Name).Append(' ');
            return sb.ToString();
        }

        /// <summary>Equips the real axe, holds it as a hand would, and strikes something with the game's hit code.</summary>
        private static IEnumerator AxeCheck()
        {
            Application.runInBackground = true;
            yield return Wait(32f);
            SceneManager.LoadSceneAsync("CH1", LoadSceneMode.Single);
            float giveUp = Time.realtimeSinceStartup + 150f;
            while (Time.realtimeSinceStartup < giveUp)
            {
                bool ready = false;
                try { var g = GameManager.Instance; ready = g != null && g.Player != null && g.GameCamera != null && g.GameCamera.Camera != null; } catch { /* still loading */ }
                if (ready) break;
                yield return Wait(1f);
            }
            yield return Wait(8f);
            var gm = GameManager.Instance;
            var gc = gm.GameCamera;
            var cam = gc.Camera;
            var weapon = gc.WeaponCamera;
            MeleeWeapon axe = null;
            foreach (var w in Resources.FindObjectsOfTypeAll<MeleeWeapon>())
            {
                if (!((Component)w).gameObject.scene.IsValid()) continue;
                Log($"melee weapon {PathOf(((Component)w).transform)} active={((Component)w).gameObject.activeInHierarchy} interaction={(w.m_Interaction != null ? w.m_Interaction.name + " active=" + w.m_Interaction.Active : "none")} range={w.m_WeaponRange} ignore={w.m_IgnoreLayers.value}");
                if (axe == null || ((Component)w).name.ToLowerInvariant().Contains("axe")) axe = w;
            }
            if (axe == null) { Log("no melee weapon in this scene"); Log("== done"); yield break; }

            Exception equipError = null;
            try
            {
                ((Component)axe).gameObject.SetActive(true);
                axe.m_Interaction.SetActive(true);
                axe.m_Interaction.Interact();
                Log("interact ran");
            }
            catch (Exception e) { equipError = e; }
            if (equipError != null) Log("equip failed: " + equipError);
            yield return Wait(3f);
            var held = gm.Player.WeaponGameObject;
            Log("player weapon=" + (held != null ? PathOf(held.transform) : "none") + " parent=" + PathOf(gm.Player.WeaponParent));

            var eye = new Vector3(46f, -5f, 72f);
            TeleportPlayer(gm.Player, eye - Vector3.up * 4.5f);
            yield return Wait(1f);
            cam.enabled = false; weapon.enabled = false;
            cam.nearClipPlane = 0.061f;
            cam.cullingMask |= weapon.cullingMask;
            var rot = Quaternion.Euler(10f, 200f, 0f);
            var rt = new RenderTexture(800, 800, 24, RenderTextureFormat.ARGB32, RenderTextureReadWrite.Default) { antiAliasing = 2 };
            rt.Create();
            var lens = EyeProjection(-1.663f, 1.211f, -1.752f, 1.156f, 0.061f, cam.farClipPlane);

            // A right hand held out in front: fingers ahead, thumb up.
            var finger = rot * new Vector3(0.1f, -0.25f, 1f);
            var thumb = rot * new Vector3(-0.25f, 1f, 0.2f);
            var palm = eye + rot * new Vector3(0.45f, -1.0f, 1.3f);
            Exception holdError = null;
            for (int f = 0; f < 3; f++)
            {
                try { Log(VRWeapon.DebugHold(axe, gm.Player.WeaponParent, palm, finger, thumb)); }
                catch (Exception e) { holdError = e; }
                yield return null;
            }
            if (holdError != null) Log("hold failed: " + holdError);
            VRWeapon.DebugHold(axe, gm.Player.WeaponParent, palm, finger, thumb);
            cam.transform.SetPositionAndRotation(eye, rot);
            cam.projectionMatrix = lens;
            cam.targetTexture = rt;
            cam.Render();
            SaveRt(rt, "axe_held_front");
            var side = palm + rot * new Vector3(2.6f, 0.6f, 0.4f);
            cam.transform.SetPositionAndRotation(side, Quaternion.LookRotation(palm + rot * Vector3.forward * 0.4f + Vector3.up * 0.8f - side, Vector3.up));
            cam.Render();
            SaveRt(rt, "axe_held_side");

            // --- a real strike on something breakable
            Exception strikeError = null;
            try
            {
                int hittables = 0, struck = 0;
                foreach (var target in Resources.FindObjectsOfTypeAll<HittableObject>())
                {
                    var go = ((Component)target).gameObject;
                    if (!go.scene.IsValid() || !go.activeInHierarchy) continue;
                    hittables++;
                    if (struck >= 3) continue;
                    var c = go.GetComponent<Collider>();
                    if (c == null) c = go.GetComponentInChildren<Collider>();
                    if (c == null || !c.enabled) continue;
                    var from = c.bounds.center + Vector3.up * (c.bounds.extents.y + 2f);
                    if (!c.Raycast(new Ray(from, Vector3.down), out var hit, 20f)) continue;
                    Log($"striking {target.GetIl2CppType().Name} {PathOf(go.transform)} through {hit.transform.name} rendererOn={(go.GetComponentInChildren<Renderer>() != null)} colliderOn={c.enabled}");
                    axe.OnRaycastHit(hit);
                    struck++;
                    Log($"   after the hit: active={go.activeInHierarchy} colliderOn={(c != null && c.enabled)}");
                }
                Log($"hittable objects={hittables} struck={struck}");
            }
            catch (Exception e) { strikeError = e; }
            if (strikeError != null) Log("strike failed: " + strikeError);
            cam.targetTexture = null;
            Log("== done");
        }

        /// <summary>The same view through OpenVR's depth range and through the one Unity expects.</summary>
        private static IEnumerator DepthCheck()
        {
            Application.runInBackground = true;
            yield return Wait(32f);
            SceneManager.LoadSceneAsync("CH1", LoadSceneMode.Single);
            float giveUp = Time.realtimeSinceStartup + 150f;
            while (Time.realtimeSinceStartup < giveUp)
            {
                bool ready = false;
                try { var g = GameManager.Instance; ready = g != null && g.Player != null && g.GameCamera != null && g.GameCamera.Camera != null; } catch { /* still loading */ }
                if (ready) break;
                yield return Wait(1f);
            }
            yield return Wait(8f);
            var gm = GameManager.Instance;
            var gc = gm.GameCamera;
            var cam = gc.Camera;
            var weapon = gc.WeaponCamera;
            BendyVRMod.HarmonyInstance.CreateClassProcessor(typeof(Patches.KeepLightsOnPatch)).Patch();
            QualitySettings.SetQualityLevel(2, true);
            cam.enabled = false; weapon.enabled = false;
            cam.nearClipPlane = 0.061f;
            float n = 0.061f, f = cam.farClipPlane;
            var unity = EyeProjection(-1.663f, 1.211f, -1.752f, 1.156f, n, f);
            var runtime = unity;
            runtime.m22 = f / (n - f);
            runtime.m23 = n * f / (n - f);
            var rt = new RenderTexture(800, 800, 24, RenderTextureFormat.ARGB32, RenderTextureReadWrite.Default) { antiAliasing = 2 };
            rt.Create();
            var eye = new Vector3(58.96f, -5f, 71.98f);
            var look = Quaternion.LookRotation(new Vector3(-0.79f, -0.15f, -0.59f), Vector3.up);
            TeleportPlayer(gm.Player, eye - Vector3.up * 4.5f);
            yield return Wait(2f);
            foreach (var (name, projection) in new[] { ("unity", unity), ("openvr", runtime) })
            {
                for (int v = 0; v < 2; v++)
                {
                    yield return null;
                    var rot = Quaternion.Euler(0f, v == 0 ? -14f : 14f, 0f) * look;
                    DrawEye(cam, weapon, rt, eye, rot, projection);
                    SaveRt(rt, $"depth_{name}_{v}");
                }
            }
            cam.targetTexture = null;
            Log("== done");
        }

        /// <summary>Your buzzed spots from the headset log, then the pause overlay, then what quitting destroys.</summary>
        private static IEnumerator Round19Check()
        {
            Application.runInBackground = true;
            yield return Wait(32f);
            SceneManager.LoadSceneAsync("CH1", LoadSceneMode.Single);
            float giveUp = Time.realtimeSinceStartup + 150f;
            while (Time.realtimeSinceStartup < giveUp)
            {
                bool ready = false;
                try { var g = GameManager.Instance; ready = g != null && g.Player != null && g.GameCamera != null && g.GameCamera.Camera != null; } catch { /* still loading */ }
                if (ready) break;
                yield return Wait(1f);
            }
            yield return Wait(8f);
            var gm = GameManager.Instance;
            var gc = gm.GameCamera;
            var cam = gc.Camera;
            var weapon = gc.WeaponCamera;
            var harmony = BendyVRMod.HarmonyInstance;
            harmony.CreateClassProcessor(typeof(Patches.VolumetricEyeProjectionPatch)).Patch();
            harmony.CreateClassProcessor(typeof(Patches.KeepLightsOnPatch)).Patch();
            QualitySettings.SetQualityLevel(2, true);
            gc.VolumetricLighting = true;
            cam.enabled = false; weapon.enabled = false;
            cam.nearClipPlane = 0.061f;

            var rt = new RenderTexture(640, 640, 24, RenderTextureFormat.ARGB32, RenderTextureReadWrite.Default) { antiAliasing = 2 };
            rt.Create();
            var lens = EyeProjection(-1.663f, 1.211f, -1.752f, 1.156f, 0.061f, cam.farClipPlane);
            float tan = Mathf.Tan(50f * Mathf.Deg2Rad);
            var flat = EyeProjection(-tan, tan, -tan, tan, 0.061f, cam.farClipPlane);
            var spots = new[]
            {
                (new Vector3(58.96f, -5f, 71.98f), new Vector3(-0.79f, -0.15f, -0.59f)),
                (new Vector3(59.48f, -4.98f, 60.33f), new Vector3(0.24f, -0.15f, -0.96f)),
                (new Vector3(39.40f, -5f, 57.50f), new Vector3(-0.34f, -0.19f, -0.92f)),
                (new Vector3(-18.56f, 5f, 8.06f), new Vector3(0.40f, -0.12f, 0.91f)),
            };
            for (int i = 0; i < spots.Length; i++)
            {
                var (eye, look) = spots[i];
                TeleportPlayer(gm.Player, eye - Vector3.up * 4.5f);
                yield return Wait(2f);
                var baseRot = Quaternion.LookRotation(look, Vector3.up);
                var left = Quaternion.Euler(0f, -14f, 0f) * baseRot;
                var right = Quaternion.Euler(0f, 14f, 0f) * baseRot;
                var side = baseRot * Vector3.right;
                DrawEye(cam, weapon, rt, eye, left, flat); SaveRt(rt, $"probe{i}_0");
                yield return null;
                DrawEye(cam, weapon, rt, eye, right, flat); SaveRt(rt, $"probe{i}_1");
                yield return null;
                DrawEye(cam, weapon, rt, eye, left, lens); SaveRt(rt, $"probe{i}_2");
                yield return null;
                DrawEye(cam, weapon, rt, eye, right, lens); SaveRt(rt, $"probe{i}_3");
                yield return null;
                DrawEye(cam, weapon, rt, eye + side * 1.5f, baseRot, lens); SaveRt(rt, $"probe{i}_4");
                yield return null;
            }
            cam.targetTexture = null;
            cam.enabled = true; weapon.enabled = true;

            // --- the pause screen
            Exception pauseError = null;
            try { gm.Pause(); Log("paused=" + gm.isPaused); }
            catch (Exception e) { pauseError = e; }
            if (pauseError != null) Log("pause failed: " + pauseError);
            yield return Wait(3f);
            Exception dumpError = null;
            try
            {
                foreach (var g in UnityEngine.Object.FindObjectsOfType<UnityEngine.UI.Image>())
                {
                    var r = g.rectTransform.rect;
                    string n = g.name.ToLowerInvariant();
                    string sprite = g.sprite != null ? g.sprite.name : "none";
                    bool large = r.width > 900f && r.height > 500f;
                    bool named = (n + sprite.ToLowerInvariant()).Contains("border") || n.Contains("shadow") || n.Contains("vignette") || n.Contains("black") || n.Contains("blocker");
                    if (large || named) Log($"overlay {PathOf(g.transform)} sprite={sprite} size=({r.width:F0},{r.height:F0}) colour={g.color} enabled={g.enabled} raycast={g.raycastTarget}");
                }
                foreach (var cg in UnityEngine.Object.FindObjectsOfType<CanvasGroup>())
                    if (cg.name.ToLowerInvariant().Contains("black") || cg.name.ToLowerInvariant().Contains("border")) Log($"group {PathOf(cg.transform)} alpha={cg.alpha}");
                var hb = gm.m_HurtBordersController;
                Log("hurt borders=" + (hb != null ? PathOf(((Component)hb).transform) : "none"));
            }
            catch (Exception e) { dumpError = e; }
            if (dumpError != null) Log("overlay dump failed: " + dumpError);

            // --- what quitting to the menu takes with it
            var marker = new GameObject("BendyVR_QuitMarker");
            UnityEngine.Object.DontDestroyOnLoad(marker);
            Exception quitError = null;
            try { gm.m_PauseMenu.Quit(); Log("quit called"); }
            catch (Exception e) { quitError = e; }
            if (quitError != null) Log("quit failed: " + quitError);
            for (int i = 0; i < 40; i++)
            {
                yield return Wait(0.5f);
                bool alive = marker != null;
                if (!alive) { Log($"marker destroyed after {i * 0.5f:F1}s"); break; }
            }
            Log("marker survived=" + (marker != null) + " active scene=" + SceneManager.GetActiveScene().name);
            Log("== done");
        }

        /// <summary>Finds every light and glow that travels with the player or the camera.</summary>
        private static IEnumerator FollowerCheck()
        {
            Application.runInBackground = true;
            yield return Wait(32f);
            SceneManager.LoadSceneAsync("CH1", LoadSceneMode.Single);
            float giveUp = Time.realtimeSinceStartup + 150f;
            while (Time.realtimeSinceStartup < giveUp)
            {
                bool ready = false;
                try { var g = GameManager.Instance; ready = g != null && g.Player != null && g.GameCamera != null && g.GameCamera.Camera != null; } catch { /* still loading */ }
                if (ready) break;
                yield return Wait(1f);
            }
            yield return Wait(8f);
            var gm = GameManager.Instance;
            var cam = gm.GameCamera.Camera;
            var player = ((Component)gm.Player).transform;

            Exception f = null;
            var before = new Dictionary<IntPtr, Vector3>();
            var beforeDir = new Dictionary<IntPtr, Vector3>();
            try
            {
                Log("--- player hierarchy");
                DescribeTree(player, "", 5);
                foreach (var l in Resources.FindObjectsOfTypeAll<Light>())
                {
                    if (!((Component)l).gameObject.scene.IsValid()) continue;
                    before[l.Pointer] = l.transform.position;
                    beforeDir[l.Pointer] = l.transform.forward;
                }
                Log("lights tracked: " + before.Count);
            }
            catch (Exception e) { f = e; }
            if (f != null) Log("first pass failed: " + f);

            TeleportPlayer(gm.Player, new Vector3(46f, 0.5f, 72f));
            for (int i = 0; i < 20; i++)
            {
                cam.transform.rotation = Quaternion.Euler(10f, i * 18f, 0f);
                yield return null;
            }

            Exception f2 = null;
            try
            {
                foreach (var l in Resources.FindObjectsOfTypeAll<Light>())
                {
                    if (!before.TryGetValue(l.Pointer, out var was)) continue;
                    bool moved = (l.transform.position - was).sqrMagnitude > 0.01f;
                    bool turned = Vector3.Angle(l.transform.forward, beforeDir[l.Pointer]) > 1f;
                    if (moved || turned)
                        Log($"FOLLOWS: {PathOf(l.transform)} {l.type} moved={moved} turned={turned} active={l.isActiveAndEnabled} range={l.range:F1} angle={l.spotAngle:F0} i={l.intensity:F2} cookie={(l.cookie != null ? l.cookie.name : "none")} cull={l.cullingMask}");
                }
                int decals = 0;
                foreach (var d in Resources.FindObjectsOfTypeAll<Projection>())
                {
                    if (!((Component)d).gameObject.scene.IsValid()) continue;
                    decals++;
                    var path = PathOf(((Component)d).transform);
                    if (path.Contains("PlayerController")) Log("decal on player: " + path + " type=" + d.GetIl2CppType().Name);
                }
                Log("decals in scene: " + decals);
            }
            catch (Exception e) { f2 = e; }
            if (f2 != null) Log("second pass failed: " + f2);

            // --- what the chase cutscene really moves, sampled through the whole sequence
            CH1BendyFinaleController finale = null;
            foreach (var x in Resources.FindObjectsOfTypeAll<CH1BendyFinaleController>()) if (((Component)x).gameObject.scene.IsValid()) finale = x;
            var harmony = BendyVRMod.HarmonyInstance;
            VRMainCamera.Ensure(null);
            var machine = finale.m_InkMachineMeshRenderer;
            var main = VRMainCamera.Transform;
            main.position = machine.bounds.center - Vector3.forward * 20f + Vector3.up * 2f;
            main.rotation = Quaternion.LookRotation(machine.bounds.center - main.position, Vector3.up);
            harmony.CreateClassProcessor(typeof(Patches.ChaseLookPatch)).Patch();
            finale.m_CanScare = true;
            var container = gm.Player.CameraParent != null ? gm.Player.CameraParent : gm.Player.HeadContainer;
            Log("container=" + PathOf(container));
            float start = Time.realtimeSinceStartup;
            string last = "";
            var previous = cam.transform.position;
            float biggestStep = 0f;
            while (Time.realtimeSinceStartup - start < 34f)
            {
                yield return null;
                biggestStep = Mathf.Max(biggestStep, Vector3.Distance(cam.transform.position, previous));
                previous = cam.transform.position;
                float t = Time.realtimeSinceStartup - start;
                if (t < 0.25f * Mathf.Floor(t / 0.25f) + Time.unscaledDeltaTime)
                {
                    Exception sf = null;
                    try
                    {
                        var free = gc_FreeRoam(gm);
                        string line = $"locked={gm.Player.isLocked} moveLocked={gm.Player.isMoveLocked} camParent={cam.transform.parent?.name} containerParent={container.parent?.name} freeParent={free?.parent?.name}";
                        if (line != last) { Log($"t={t:F2} STATE {line}"); last = line; }
                        Log($"t={t:F2} cam={V(cam.transform.position)} {V(cam.transform.eulerAngles)} local={V(cam.transform.localPosition)} cont={V(container.position)} {V(container.eulerAngles)} body={V(player.position)} yaw={player.eulerAngles.y:F1} free={(free != null ? V(free.position) + " " + V(free.eulerAngles) : "-")} step={biggestStep:F3}");
                        biggestStep = 0f;
                    }
                    catch (Exception e) { sf = e; }
                    if (sf != null) { Log("sample failed: " + sf); break; }
                }
            }
            Log("== done");
        }

        private static Transform gc_FreeRoam(GameManager gm)
        {
            try { return gm.GameCamera.FreeRoamCam; } catch { return null; }
        }

        /// <summary>The headset's camera state: decals in both rendering paths, the chase trigger, and a real hand.</summary>
        private static IEnumerator Round17Check()
        {
            Application.runInBackground = true;
            yield return Wait(32f);
            SceneManager.LoadSceneAsync("CH1", LoadSceneMode.Single);
            float giveUp = Time.realtimeSinceStartup + 150f;
            while (Time.realtimeSinceStartup < giveUp)
            {
                bool ready = false;
                try { var g = GameManager.Instance; ready = g != null && g.Player != null && g.GameCamera != null && g.GameCamera.Camera != null; } catch { /* still loading */ }
                if (ready) break;
                yield return Wait(1f);
            }
            yield return Wait(8f);
            var gm = GameManager.Instance;
            var gc = gm.GameCamera;
            var cam = gc.Camera;
            var weapon = gc.WeaponCamera;
            var harmony = BendyVRMod.HarmonyInstance;
            harmony.CreateClassProcessor(typeof(Patches.VolumetricEyeProjectionPatch)).Patch();
            harmony.CreateClassProcessor(typeof(Patches.KeepLightsOnPatch)).Patch();

            var centre = new Vector3(46f, -5f, 72f);
            TeleportPlayer(gm.Player, centre - Vector3.up * 4.5f);
            yield return Wait(2f);

            Exception setup = null;
            try
            {
                QualitySettings.SetQualityLevel(2, true);
                Log("decal path before=" + DynamicDecals.system.renderingPath + " main=" + (Camera.main != null ? Camera.main.name : "EMPTY"));
                cam.enabled = false; weapon.enabled = false;
                cam.nearClipPlane = 0.061f;
                VRMainCamera.Ensure(null);
            }
            catch (Exception e) { setup = e; }
            if (setup != null) Log("setup failed: " + setup);

            var rt = new RenderTexture(800, 800, 24, RenderTextureFormat.ARGB32, RenderTextureReadWrite.Default) { antiAliasing = 2 };
            rt.Create();
            var lens = EyeProjection(-1.663f, 1.211f, -1.752f, 1.156f, 0.061f, cam.farClipPlane);
            foreach (var (label, path) in new[] { ("forward", RenderingPath.Forward), ("deferred", RenderingPath.DeferredShading) })
            {
                VRMainCamera.SetPath(path);
                yield return Wait(1f);
                Log($"main camera {path}: decal path={DynamicDecals.system.renderingPath}");
                foreach (int yaw in new[] { 150, 180, 210, 240 })
                {
                    yield return null;
                    DrawEye(cam, weapon, rt, centre, Quaternion.Euler(8f, yaw, 0f), lens);
                    SaveRt(rt, $"decal_{label}_{yaw}");
                }
            }

            // The chase: the game camera is off, so only the new one-pixel draw can report the ink machine.
            CH1BendyFinaleController finale = null;
            foreach (var f in Resources.FindObjectsOfTypeAll<CH1BendyFinaleController>()) if (((Component)f).gameObject.scene.IsValid()) finale = f;
            var machine = finale.m_InkMachineMeshRenderer;
            Log($"ink machine renderer={machine.name} layer={machine.gameObject.layer} active={machine.gameObject.activeInHierarchy} enabled={machine.enabled} at {V(machine.bounds.center)}");
            var main = VRMainCamera.Transform;
            main.position = machine.bounds.center - Vector3.forward * 20f + Vector3.up * 2f;
            main.rotation = Quaternion.LookRotation(machine.bounds.center - main.position, Vector3.up);
            finale.m_CanScare = true;
            for (int i = 0; i < 20; i++) yield return null;
            Log($"without the fix: visible={machine.isVisible} scare still waiting={finale.m_CanScare} machine enabled={machine.enabled}");
            harmony.CreateClassProcessor(typeof(Patches.ChaseLookPatch)).Patch();
            for (int i = 0; i < 20; i++) yield return null;
            Log($"with the fix: scare still waiting={finale.m_CanScare} machine enabled={machine.enabled}");

            // A real hand against the room.
            GameObject right = null, left = null, hand = null;
            Exception handError = null;
            var eye = new Vector3(50.6f, -5f, 74.9f);
            var rot = Quaternion.LookRotation(new Vector3(38f, -6.5f, 68f) - eye, Vector3.up);
            try
            {
                VRCustomHand.TryBuild(out right, out left);
                hand = UnityEngine.Object.Instantiate(right);
                hand.SetActive(true);
                hand.transform.localScale = Vector3.one * 3.05f;
                hand.transform.position = eye + rot * new Vector3(0.15f, -0.45f, 1.1f);
                hand.transform.rotation = rot * Quaternion.Euler(-70f, 0f, 0f);
                TeleportPlayer(gm.Player, eye - Vector3.up * 4.5f);
            }
            catch (Exception e) { handError = e; }
            if (handError != null) Log("hand failed: " + handError);
            yield return Wait(2f);
            DrawEye(cam, weapon, rt, eye, rot, EyeProjection(-1.2f, 1.2f, -1.2f, 1.2f, 0.061f, cam.farClipPlane));
            SaveRt(rt, "hand_transparent");
            cam.targetTexture = null;
            Log("== done");
        }

        /// <summary>Really turns the game camera, so the game's own light culling reacts as it does in the headset.</summary>
        private static IEnumerator CullCheck()
        {
            Application.runInBackground = true;
            yield return Wait(32f);
            SceneManager.LoadSceneAsync("CH1", LoadSceneMode.Single);
            float giveUp = Time.realtimeSinceStartup + 150f;
            while (Time.realtimeSinceStartup < giveUp)
            {
                bool ready = false;
                try { var g = GameManager.Instance; ready = g != null && g.Player != null && g.GameCamera != null && g.GameCamera.Camera != null; } catch { /* still loading */ }
                if (ready) break;
                yield return Wait(1f);
            }
            yield return Wait(8f);
            var gm = GameManager.Instance;
            var cam = gm.GameCamera.Camera;
            var centre = new Vector3(46f, -5f, 72f);
            TeleportPlayer(gm.Player, centre - Vector3.up * 4.5f);
            yield return Wait(2f);

            var off = new HashSet<string>();
            for (int pass = 0; pass < 2; pass++)
            {
                if (pass == 1)
                {
                    BendyVRMod.HarmonyInstance.CreateClassProcessor(typeof(Patches.KeepLightsOnPatch)).Patch();
                    yield return Wait(3f);
                }
                Log(pass == 0 ? "--- the game's own culling" : "--- with lights kept on");
                for (int yaw = 0; yaw < 360; yaw += 45)
                {
                    for (int f = 0; f < 10; f++)
                    {
                        cam.transform.SetPositionAndRotation(centre, Quaternion.Euler(5f, yaw, 0f));
                        yield return null;
                    }
                    int on = CountLightsOn(centre, off);
                    Log($"facing {yaw,3}: {on} on, {off.Count} off");
                }
            }

            GameObject right = null, left = null, hand = null;
            Exception handError = null;
            try
            {
                VRCustomHand.TryBuild(out right, out left);
                hand = UnityEngine.Object.Instantiate(right);
                hand.SetActive(true);
                hand.transform.localScale = Vector3.one * 3.05f;
                var smr = hand.GetComponentInChildren<SkinnedMeshRenderer>(true);
                Log($"hand materials={smr.sharedMaterials.Length} first={smr.sharedMaterials[0].name}");
            }
            catch (Exception e) { handError = e; }
            if (handError != null) Log("hand failed: " + handError);

            var eye = new Vector3(50.6f, -5f, 74.9f);
            var rot = Quaternion.LookRotation(new Vector3(38f, -6.5f, 68f) - eye, Vector3.up);
            TeleportPlayer(gm.Player, eye - Vector3.up * 4.5f);
            yield return Wait(2f);
            if (hand != null)
            {
                hand.transform.position = eye + rot * new Vector3(0.15f, -0.45f, 1.1f);
                hand.transform.rotation = rot * Quaternion.Euler(-70f, 0f, 0f);
            }
            var rt = new RenderTexture(1000, 1000, 24, RenderTextureFormat.ARGB32, RenderTextureReadWrite.Default) { antiAliasing = 2 };
            rt.Create();
            var weapon = gm.GameCamera.WeaponCamera;
            cam.enabled = false; weapon.enabled = false;
            cam.nearClipPlane = 0.061f;
            yield return null;
            DrawEye(cam, weapon, rt, eye, rot, EyeProjection(-1.2f, 1.2f, -1.2f, 1.2f, 0.061f, cam.farClipPlane));
            SaveRt(rt, "hand_real");
            cam.targetTexture = null;
            Log("== done");
        }

        /// <summary>Turns on the spot in the break room, to catch lights that shift when the view turns.</summary>
        private static IEnumerator ViewCheck()
        {
            Application.runInBackground = true;
            yield return Wait(32f);
            SceneManager.LoadSceneAsync("CH1", LoadSceneMode.Single);
            float giveUp = Time.realtimeSinceStartup + 150f;
            while (Time.realtimeSinceStartup < giveUp)
            {
                bool ready = false;
                try { var g = GameManager.Instance; ready = g != null && g.Player != null && g.GameCamera != null && g.GameCamera.Camera != null; } catch { /* still loading */ }
                if (ready) break;
                yield return Wait(1f);
            }
            yield return Wait(8f);
            var gm = GameManager.Instance;
            var gc = gm.GameCamera;
            var cam = gc.Camera;
            var weapon = gc.WeaponCamera;
            var centre = new Vector3(46f, -5f, 72f);

            Exception info = null;
            try
            {
                Log("brightness material=" + (gc.Brightness.PostProcessMat != null ? gc.Brightness.PostProcessMat.GetFloat("_Brightness").ToString("F3") : "none") + " pref=" + PlayerPrefs.GetFloat("BRIGHTNESS", -1f) + " / '" + PlayerPrefs.GetString("BRIGHTNESS", "unset") + "'");
                foreach (var l in UnityEngine.Object.FindObjectsOfType<Light>())
                {
                    if ((l.transform.position - centre).sqrMagnitude > 30f * 30f) continue;
                    var v = ((Component)l).GetComponent<VolumetricLight>();
                    var sb = new StringBuilder();
                    foreach (var c in l.GetComponents<MonoBehaviour>()) sb.Append(c.GetIl2CppType().Name).Append(' ');
                    Log($"light {l.name} {l.type} at {V(l.transform.position)} fwd={V(l.transform.forward)} range={l.range:F1} angle={l.spotAngle:F0} i={l.intensity:F2} shadows={l.shadows} cookie={(l.cookie != null ? l.cookie.name : "none")} shaft={(v != null && v.enabled)} scripts=[{sb}]");
                }
                foreach (var r in UnityEngine.Object.FindObjectsOfType<MeshRenderer>())
                    if (r.name.ToLowerInvariant().Contains("poster") && (r.bounds.center - centre).sqrMagnitude < 40f * 40f) Log($"poster {r.name} at {V(r.bounds.center)} size={V(r.bounds.size)}");
                QualitySettings.SetQualityLevel(2, true);
                gc.VolumetricLighting = true;
                BendyVRMod.HarmonyInstance.CreateClassProcessor(typeof(Patches.VolumetricEyeProjectionPatch)).Patch();
            }
            catch (Exception e) { info = e; }
            if (info != null) Log("info failed: " + info);

            TeleportPlayer(gm.Player, centre - Vector3.up * 4.5f);
            yield return Wait(3f);
            var rt = new RenderTexture(800, 800, 24, RenderTextureFormat.ARGB32, RenderTextureReadWrite.Default) { antiAliasing = 2 };
            rt.Create();
            cam.enabled = false; weapon.enabled = false;
            cam.nearClipPlane = 0.061f;
            var lens = EyeProjection(-1.663f, 1.211f, -1.752f, 1.156f, 0.061f, cam.farClipPlane);
            float tan = Mathf.Tan(50f * Mathf.Deg2Rad);
            var plain = EyeProjection(-tan, tan, -tan, tan, 0.061f, cam.farClipPlane);

            foreach (int yaw in new[] { 0, 90, 180, 270 })
            {
                foreach (int turn in new[] { -18, 18 })
                {
                    var rot = Quaternion.Euler(8f, yaw + turn, 0f);
                    yield return null;
                    DrawEye(cam, weapon, rt, centre, rot, lens);
                    SaveRt(rt, $"view_y{yaw:000}_{(turn < 0 ? "a" : "b")}_lens");
                    DrawEye(cam, weapon, rt, centre, rot, plain);
                    SaveRt(rt, $"view_y{yaw:000}_{(turn < 0 ? "a" : "b")}_flat");
                }
            }
            cam.targetTexture = null;
            Log("== done");
        }

        /// <summary>Draws the break room with and without the game's second camera stage.</summary>
        private static IEnumerator StackCheck()
        {
            Application.runInBackground = true;
            yield return Wait(32f);
            SceneManager.LoadSceneAsync("CH1", LoadSceneMode.Single);
            float giveUp = Time.realtimeSinceStartup + 150f;
            while (Time.realtimeSinceStartup < giveUp)
            {
                bool ready = false;
                try { var g = GameManager.Instance; ready = g != null && g.Player != null && g.GameCamera != null && g.GameCamera.Camera != null; } catch { /* still loading */ }
                if (ready) break;
                yield return Wait(1f);
            }
            yield return Wait(8f);
            var gm = GameManager.Instance;
            var gc = gm.GameCamera;
            var cam = gc.Camera;
            var weapon = gc.WeaponCamera;
            Exception info = null;
            try
            {
                Log("colour stage on " + PathOf(((Component)gc.PostProcessBerhaviourColor).transform) + " depth stage on " + PathOf(((Component)gc.PostProcessBerhaviourDepth).transform));
                Log("brightness effect on " + PathOf(((Component)gc.Brightness).transform) + " on=" + gc.Brightness.enabled);
                foreach (var b in weapon.GetComponents<MonoBehaviour>()) Log($"weapon camera script {b.GetIl2CppType().Name} on={b.enabled}");
                Log($"weapon camera clear={weapon.clearFlags} mask={weapon.cullingMask} depth={weapon.depth} hdr={weapon.allowHDR} msaa={weapon.allowMSAA} path={weapon.renderingPath}");
                Log($"main camera clear={cam.clearFlags} hdr={cam.allowHDR}");
                QualitySettings.SetQualityLevel(2, true);
            }
            catch (Exception e) { info = e; }
            if (info != null) Log("info failed: " + info);

            var eye = new Vector3(50.6f, -5f, 74.9f);
            var rot = Quaternion.LookRotation(new Vector3(38f, -6.5f, 68f) - eye, Vector3.up);
            TeleportPlayer(gm.Player, eye - Vector3.up * 4.5f);
            yield return Wait(3f);

            var plain = new RenderTexture(1200, 1200, 24, RenderTextureFormat.ARGB32);
            plain.Create();
            var msaa = new RenderTexture(1346, 1346, 24, RenderTextureFormat.ARGB32, RenderTextureReadWrite.Default) { antiAliasing = 2 };
            msaa.Create();

            cam.enabled = false; weapon.enabled = false;
            float tan = Mathf.Tan(50f * Mathf.Deg2Rad);
            var symmetric = EyeProjection(-tan, tan, -tan, tan, 0.061f, cam.farClipPlane);
            var lens = EyeProjection(-1.663f, 1.211f, -1.752f, 1.156f, 0.061f, cam.farClipPlane);
            cam.nearClipPlane = 0.061f;

            foreach (var (name, rt, projection) in new[] { ("plain", plain, symmetric), ("lens", msaa, lens) })
            {
                cam.targetTexture = rt;
                yield return null;
                cam.transform.SetPositionAndRotation(eye, rot);
                cam.projectionMatrix = projection;
                cam.Render();
                SaveRt(rt, "stack_" + name + "_1_main_only");

                cam.transform.SetPositionAndRotation(eye, rot);
                cam.Render();
                int mask = weapon.cullingMask;
                weapon.cullingMask = 0;
                weapon.transform.SetPositionAndRotation(eye, rot);
                weapon.projectionMatrix = projection;
                weapon.targetTexture = rt;
                weapon.Render();
                weapon.targetTexture = null;
                weapon.cullingMask = mask;
                SaveRt(rt, "stack_" + name + "_2_with_colour_stage");
            }

            cam.targetTexture = null;
            Log("== done");
        }

        /// <summary>Runs the theatre from the saved story state through the same calls the fallback makes.</summary>
        private static IEnumerator TheatreCheck()
        {
            Application.runInBackground = true;
            yield return Wait(32f);
            SceneManager.LoadSceneAsync("CH1", LoadSceneMode.Single);
            float giveUp = Time.realtimeSinceStartup + 150f;
            while (Time.realtimeSinceStartup < giveUp)
            {
                bool ready = false;
                try { var g = GameManager.Instance; ready = g != null && g.Player != null && g.GameCamera != null; } catch { /* still loading */ }
                if (ready) break;
                yield return Wait(1f);
            }
            yield return Wait(8f);
            var gm = GameManager.Instance;
            CH1TheatreController theatre = null;
            foreach (var t in Resources.FindObjectsOfTypeAll<CH1TheatreController>()) if (((Component)t).gameObject.scene.IsValid()) theatre = t;
            var enter = theatre.m_TheatreEnterEvent;
            var main = theatre.m_TheatreMainEvent;
            var chapter = gm.CurrentChapter;
            var stage = chapter.m_Controllers[chapter.m_CurrentController];
            Log($"current stage={stage.GetIl2CppType().Name} isTheatre={stage.Pointer == theatre.Pointer} complete={theatre.IsComplete}");
            Log($"enter: active={enter.m_IsActive} triggered={enter.IsTriggered} onEnterFlag={enter.m_OnEnter} listeners={enter.OnEnter != null} useAi={enter.m_UseAi}");
            Log($"main: active={main.m_IsActive} triggered={main.IsTriggered} onEnterFlag={main.m_OnEnter} listeners={main.OnEnter != null}");
            var cutout = theatre.m_Cutout;
            var cutoutStart = cutout.position;
            Log("cutout at " + V(cutoutStart) + " lights " + LightState(theatre.m_ProjectorController));

            gm.GameCamera.Camera.enabled = false;
            Log("game camera disabled: Camera.main is " + (Camera.main != null ? Camera.main.name : "EMPTY"));
            VRMainCamera.Ensure(null);
            yield return null;
            Log("after the fix: Camera.main is " + (Camera.main != null ? Camera.main.name : "EMPTY"));

            Exception f1 = null;
            try { theatre.HandleTheatreEnterOnEnter(enter, Il2CppSystem.EventArgs.Empty); Log("enter handler ran"); }
            catch (Exception e) { f1 = e; }
            if (f1 != null) Log("enter handler failed: " + f1);
            float moved = 0f;
            for (int i = 0; i < 80 && !main.m_IsActive; i++)
            {
                moved = Mathf.Max(moved, Vector3.Distance(cutout.position, cutoutStart));
                yield return Wait(0.25f);
            }
            Log($"cutout moved up to {moved:F2} units; main: active={main.m_IsActive} listeners={main.OnEnter != null}");

            Exception f2 = null;
            try { main.ActualTriggerEnter(gm.Player.CharacterController); Log("main trigger ran"); }
            catch (Exception e) { f2 = e; }
            if (f2 != null) Log("main trigger failed: " + f2);
            yield return Wait(3f);
            Log("lights " + LightState(theatre.m_ProjectorController));
            Log("== done");
        }

        /// <summary>Changes one thing at a time between the game's own view and the headset's, to find what darkens it.</summary>
        private static IEnumerator FactorCheck()
        {
            Application.runInBackground = true;
            yield return Wait(32f);
            SceneManager.LoadSceneAsync("CH1", LoadSceneMode.Single);
            float giveUp = Time.realtimeSinceStartup + 150f;
            while (Time.realtimeSinceStartup < giveUp)
            {
                bool ready = false;
                try { var g = GameManager.Instance; ready = g != null && g.Player != null && g.GameCamera != null && g.GameCamera.Camera != null; } catch { /* still loading */ }
                if (ready) break;
                yield return Wait(1f);
            }
            yield return Wait(8f);
            var gm = GameManager.Instance;
            var gc = gm.GameCamera;
            var cam = gc.Camera;

            Exception chainError = null;
            try
            {
                var ch = gm.CurrentChapter;
                Log("chapter current=" + ch.m_CurrentController);
                var list = ch.m_Controllers;
                for (int i = 0; i < list.Length; i++)
                    Log($"  stage {i}: {(list[i] != null ? list[i].GetIl2CppType().Name + " '" + ((Component)list[i]).name + "' complete=" + list[i].IsComplete : "null")}");
                foreach (var b in cam.GetComponents<MonoBehaviour>()) Log($"  camera script {b.GetIl2CppType().Name} on={b.enabled}");
                var pp = gc.m_PostProcessingProfileColor;
                if (pp != null) Log($"  colour profile: grading={pp.colorGrading.enabled} bloom={pp.bloom.enabled} eyeAdapt={pp.eyeAdaptation.enabled} vignette={pp.vignette.enabled} ca={pp.chromaticAberration.enabled} grain={pp.grain.enabled}");
                var pd = gc.m_PostProcessingProfileDepth;
                if (pd != null) Log($"  depth profile: fog={pd.fog.enabled} ao={pd.ambientOcclusion.enabled} aa={pd.antialiasing.enabled} dof={pd.depthOfField.enabled} mb={pd.motionBlur.enabled}");
                QualitySettings.SetQualityLevel(2, true);
                gc.VolumetricLighting = true;
            }
            catch (Exception e) { chainError = e; }
            if (chainError != null) Log("chain failed: " + chainError);

            var eye = new Vector3(-36f, 5.3f, 4f);
            var rot = Quaternion.LookRotation(new Vector3(-60f, 4f, 1.8f) - eye, Vector3.up);
            TeleportPlayer(gm.Player, eye - Vector3.up * 4.5f);
            yield return Wait(3f);

            var plain = new RenderTexture(1000, 1000, 24, RenderTextureFormat.ARGB32);
            plain.Create();
            var msaa = new RenderTexture(1000, 1000, 24, RenderTextureFormat.ARGB32, RenderTextureReadWrite.Default) { antiAliasing = 2 };
            msaa.Create();
            float tan = Mathf.Tan(50f * Mathf.Deg2Rad);

            for (int step = 0; step <= 6; step++)
            {
                cam.enabled = step < 4;
                cam.nearClipPlane = step >= 3 ? 0.061f : 0.3f;
                if (step >= 5) foreach (var c in UnityEngine.Object.FindObjectsOfType<Camera>()) if (c != cam && c.targetTexture == null) c.enabled = false;
                if (step >= 6) cam.stereoTargetEye = StereoTargetEyeMask.None;
                var rt = step >= 2 ? msaa : plain;
                cam.targetTexture = rt;
                yield return Wait(0.5f);
                double total = 0;
                for (int n = 0; n < 4; n++)
                {
                    cam.transform.SetPositionAndRotation(eye, rot);
                    if (step >= 1) cam.projectionMatrix = EyeProjection(-tan, tan, -tan, tan, cam.nearClipPlane, cam.farClipPlane);
                    else { cam.ResetProjectionMatrix(); cam.fieldOfView = 100f; cam.aspect = 1f; }
                    cam.Render();
                    total += MeanOf(rt);
                    yield return null;
                }
                string[] names = { "game view", "+custom projection", "+msaa target", "+near clip", "+camera disabled", "+other cameras off", "+stereo none" };
                Log($"step {step} {names[step]}: mean {total / 4:F1}");
                SaveRt(rt == msaa ? msaa : plain, "factor_" + step);
            }
            cam.targetTexture = null;
            Log("== done");
        }

        /// <summary>Plays the real chapter on the real game camera and draws it the way the headset does.</summary>
        private static IEnumerator LiveCheck()
        {
            Application.runInBackground = true;
            yield return Wait(32f);
            Log("loading CH1 as a real chapter");
            SceneManager.LoadSceneAsync("CH1", LoadSceneMode.Single);
            float giveUp = Time.realtimeSinceStartup + 150f;
            while (Time.realtimeSinceStartup < giveUp)
            {
                bool ready = false;
                try { var g = GameManager.Instance; ready = g != null && g.Player != null && g.GameCamera != null && g.GameCamera.Camera != null; } catch { /* still loading */ }
                if (ready) break;
                yield return Wait(1f);
            }
            GameManager gm = null;
            try { gm = GameManager.Instance; } catch { /* reported below */ }
            if (gm == null || gm.Player == null || gm.GameCamera == null) { Log("the chapter never produced a player"); Log("== done"); yield break; }
            yield return Wait(8f);

            var gc = gm.GameCamera;
            var cam = gc.Camera;
            CH1TheatreController theatre = null;
            Exception f1 = null;
            try
            {
                Log($"camera {PathOf(cam.transform)} path={cam.renderingPath} actual={cam.actualRenderingPath} hdr={cam.allowHDR} msaa={cam.allowMSAA} mask={cam.cullingMask} near={cam.nearClipPlane} far={cam.farClipPlane} occlusion={cam.useOcclusionCulling} depthMode={cam.depthTextureMode} quality={QualitySettings.GetQualityLevel()} volumetric={gc.VolumetricLighting}");
                foreach (var b in cam.GetComponents<MonoBehaviour>()) Log($"   component {b.GetIl2CppType().Name} enabled={b.enabled}");
                foreach (var c in UnityEngine.Object.FindObjectsOfType<Camera>()) Log($"   camera {PathOf(c.transform)} enabled={c.enabled} depth={c.depth} mask={c.cullingMask} target={(c.targetTexture != null ? c.targetTexture.name : "screen")}");
                foreach (var t in Resources.FindObjectsOfTypeAll<CH1TheatreController>()) if (((Component)t).gameObject.scene.IsValid()) theatre = t;
                Log("theatre=" + (theatre != null));
            }
            catch (Exception e) { f1 = e; }
            if (f1 != null) Log("camera info failed: " + f1);
            if (theatre == null) { Log("== done"); yield break; }

            var projector = theatre.m_ProjectorController;
            Log("before start: enter " + TriggerState(theatre.m_TheatreEnterEvent));
            Log("before start: main " + TriggerState(theatre.m_TheatreMainEvent));
            Log("before start: lights " + LightState(projector));

            // --- the sequence, exactly as walking in would run it
            Exception f2 = null;
            try { theatre.ForceStart(); Log("ForceStart ran"); } catch (Exception e) { f2 = e; }
            if (f2 != null) Log("ForceStart failed: " + f2);
            yield return Wait(1f);
            Log("started: enter " + TriggerState(theatre.m_TheatreEnterEvent));
            if (theatre.m_TheatreEnterEvent.m_Collider != null) TeleportPlayer(gm.Player, theatre.m_TheatreEnterEvent.m_Collider.bounds.center);
            for (int i = 0; i < 24; i++)
            {
                yield return Wait(1f);
                if (i % 4 == 0 || theatre.m_TheatreMainEvent.m_IsActive) Log($"t+{i}: enter triggered={theatre.m_TheatreEnterEvent.IsTriggered} main {TriggerState(theatre.m_TheatreMainEvent)}");
                if (theatre.m_TheatreMainEvent.m_IsActive) break;
            }
            if (theatre.m_TheatreMainEvent.m_Collider != null) TeleportPlayer(gm.Player, theatre.m_TheatreMainEvent.m_Collider.bounds.center);
            yield return Wait(3f);
            Log("after main trigger: main " + TriggerState(theatre.m_TheatreMainEvent));
            Log("after main trigger: lights " + LightState(projector));

            // --- the picture
            Exception f3 = null;
            try { projector.TurnOn(true); } catch (Exception e) { f3 = e; }
            if (f3 != null) Log("TurnOn failed: " + f3);
            BendyVRMod.HarmonyInstance.CreateClassProcessor(typeof(Patches.VolumetricEyeProjectionPatch)).Patch();
            TeleportPlayer(gm.Player, new Vector3(-66f, 0.5f, 72f));
            yield return Wait(3f);
            Log("rendering: lights " + LightState(projector));

            Exception f4 = null;
            try
            {
                foreach (var g in Resources.FindObjectsOfTypeAll<CH1GeneralController>())
                    if (((Component)g).gameObject.scene.IsValid() && g.m_Projector != null) g.m_Projector.TurnOn(true);
                QualitySettings.SetQualityLevel(2, true);
                QualitySettings.pixelLightCount = 10;
                gc.VolumetricLighting = true;
            }
            catch (Exception e) { f4 = e; }
            if (f4 != null) Log("setup failed: " + f4);

            var flat = new RenderTexture(1200, 1200, 24, RenderTextureFormat.ARGB32);
            flat.Create();
            var left = new RenderTexture(1346, 1346, 24, RenderTextureFormat.ARGB32, RenderTextureReadWrite.Default) { antiAliasing = 2 };
            var right = new RenderTexture(1346, 1346, 24, RenderTextureFormat.ARGB32, RenderTextureReadWrite.Default) { antiAliasing = 2 };
            left.Create(); right.Create();

            var views = new[]
            {
                ("theatre", new Vector3(-66f, 4f, 72f), new Vector3(-55.9f, 3.3f, 67.7f)),
                ("mainroom", new Vector3(-36f, 5.3f, 4f), new Vector3(-60f, 4f, 1.8f)),
                ("projector_beam", new Vector3(-50f, 6f, 9f), new Vector3(-50f, 4f, 1.8f)),
            };
            foreach (var (name, eye, look) in views)
            {
                TeleportPlayer(gm.Player, eye - Vector3.up * 4.5f);
                yield return Wait(2f);
                var rot = Quaternion.LookRotation(look - eye, Vector3.up);

                // The way the game itself draws it.
                cam.enabled = true;
                cam.nearClipPlane = 0.3f;
                cam.ResetProjectionMatrix(); cam.fieldOfView = 100f; cam.aspect = 1f;
                cam.targetTexture = flat;
                yield return null;
                cam.transform.SetPositionAndRotation(eye, rot);
                cam.Render();
                SaveRt(flat, "vr_" + name + "_0_game");

                // The way the rig draws it.
                foreach (var c in UnityEngine.Object.FindObjectsOfType<Camera>())
                    if (c != cam && c.targetTexture == null) c.enabled = false;
                cam.enabled = false;
                cam.nearClipPlane = 0.02f * 3.05f;
                cam.stereoTargetEye = StereoTargetEyeMask.None;
                float n = cam.nearClipPlane, fa = cam.farClipPlane, ipd = 0.0643f * 3.05f * 0.5f;
                yield return null;
                cam.transform.SetPositionAndRotation(eye - rot * Vector3.right * ipd, rot);
                cam.projectionMatrix = EyeProjection(-1.663f, 1.211f, -1.752f, 1.156f, n, fa);
                cam.targetTexture = left;
                cam.Render();
                cam.transform.SetPositionAndRotation(eye + rot * Vector3.right * ipd, rot);
                cam.projectionMatrix = EyeProjection(-1.207f, 1.674f, -1.720f, 1.176f, n, fa);
                cam.targetTexture = right;
                cam.Render();
                SaveRt(left, "vr_" + name + "_1_left");
                SaveRt(right, "vr_" + name + "_2_right");
            }
            cam.targetTexture = null;
            cam.ResetProjectionMatrix();
            Log("== done");
        }

        /// <summary>Reports how the dart board is built, so the grabbable darts can be checked without a headset.</summary>
        private static IEnumerator DartCheck()
        {
            yield return Wait(32f);
            MenuStage.SetSuppress(true);
            var op = SceneManager.LoadSceneAsync("CH1", LoadSceneMode.Additive);
            while (!op.isDone) yield return null;
            MenuStage.SetSuppress(false);
            yield return Wait(2f);
            var scene = SceneManager.GetSceneByName("CH1");
            Exception failure = null;
            try
            {
                foreach (var root in scene.GetRootGameObjects())
                {
                    foreach (var r in root.GetComponentsInChildren<MeshRenderer>(true))
                    {
                        var mf = r.GetComponent<MeshFilter>();
                        var mesh = mf != null ? mf.sharedMesh : null;
                        bool named = PathOf(r.transform).Contains("Minigame_Darts");
                        bool sized = mesh != null && Mathf.Abs(mesh.bounds.size.x - 1.005f) < 0.02f;
                        if (!named && !sized) continue;
                        Log($"renderer {PathOf(r.transform)} active={r.gameObject.activeInHierarchy} mesh={(mesh != null ? mesh.name : "null")} size={(mesh != null ? V(mesh.bounds.size) : "-")} centre={(mesh != null ? V(mesh.bounds.center) : "-")} batched={r.isPartOfStaticBatch} static={r.gameObject.isStatic} scale={V(r.transform.lossyScale)} pos={V(r.transform.position)} right={V(r.transform.right)} layer={r.gameObject.layer} readable={(mesh != null && mesh.isReadable)}");
                        if (!sized || !mesh.isReadable) continue;
                        var verts = mesh.vertices;
                        float min = mesh.bounds.min.x, max = mesh.bounds.max.x, span = max - min;
                        float lowEnd = 0f, highEnd = 0f;
                        foreach (var v in verts)
                        {
                            float radius = new Vector2(v.y - mesh.bounds.center.y, v.z - mesh.bounds.center.z).magnitude;
                            if (v.x < min + span * 0.12f) lowEnd = Mathf.Max(lowEnd, radius);
                            if (v.x > max - span * 0.12f) highEnd = Mathf.Max(highEnd, radius);
                        }
                        Log($"   ends: -X radius={lowEnd:F3} +X radius={highEnd:F3} minX={min:F3} maxX={max:F3}");
                    }
                    foreach (var c in root.GetComponentsInChildren<Collider>(true))
                        if (PathOf(c.transform).Contains("Minigame_Darts"))
                            Log($"collider {PathOf(c.transform)} type={c.GetIl2CppType().Name} trigger={c.isTrigger} enabled={c.enabled} layer={c.gameObject.layer} inWorldMask={((VRHandPhysics.WorldMask >> c.gameObject.layer) & 1) == 1}");
                    foreach (var d in root.GetComponentsInChildren<Minigame_Darts>(true))
                    {
                        Log("start interactable=" + (d.m_InteractGameStart != null ? PathOf(((Component)d.m_InteractGameStart).transform) : "null"));
                        VRDarts.Bind(d);
                    }
                }
            }
            catch (Exception e) { failure = e; }
            if (failure != null) Log("dart check failed: " + failure);
            Log("== done");
        }

        // ---------------------------------------------------------------- round 85: can sounds, the cart ride, the seeing tool

        internal static class SoundSpy
        {
            public static string Heard = "";
            private static string N(Component o) { try { return o == null ? "-" : PathOf(o.transform); } catch { return "?"; } }
            public static void Switch1(S13Audio.S13Switch __instance, string id) => Heard += $"[switch {N(__instance)} '{id}'] ";
            public static void Switch0(S13Audio.S13Switch __instance) => Heard += $"[switch {N(__instance)}] ";
            public static void Simple(S13Audio.S13ObjectSimple __instance) => Heard += $"[simple {N(__instance)}] ";
            public static void OnEnable(S13Audio.S13BehaviorOnEnable __instance) => Heard += $"[on-enable {N(__instance)}] ";
            public static void Bounce(ThrowableObject __instance) => Heard += $"[bounce-sound {((Component)__instance).name}] ";
            public static void Burst(BaconSoupWeapon __instance) => Heard += $"[burst {((Component)__instance).name}] ";
            public static void Struck(ThrowableObject __instance, Collision collision)
            {
                try { Heard += $"[hit {((Component)__instance).name} on {collision.collider.name} L{collision.collider.gameObject.layer} v{collision.relativeVelocity.magnitude:F1} kin={__instance.m_RigidBody.isKinematic}] "; } catch { }
            }

            public static void Install()
            {
                var h = BendyVRMod.HarmonyInstance;
                void P(System.Reflection.MethodBase m, string post)
                {
                    try { h.Patch(m, postfix: new HarmonyLib.HarmonyMethod(typeof(SoundSpy).GetMethod(post))); }
                    catch (Exception e) { Log($"spy {post}: {e.Message}"); }
                }
                P(HarmonyLib.AccessTools.Method(typeof(S13Audio.S13Switch), "Play", new[] { typeof(string) }), nameof(Switch1));
                P(HarmonyLib.AccessTools.Method(typeof(S13Audio.S13Switch), "Play", Type.EmptyTypes), nameof(Switch0));
                P(HarmonyLib.AccessTools.Method(typeof(S13Audio.S13ObjectSimple), "Play"), nameof(Simple));
                P(HarmonyLib.AccessTools.Method(typeof(S13Audio.S13BehaviorOnEnable), "OnEnable"), nameof(OnEnable));
                P(HarmonyLib.AccessTools.Method(typeof(ThrowableObject), "HitPlaySoundSimple"), nameof(Bounce));
                P(HarmonyLib.AccessTools.Method(typeof(BaconSoupWeapon), "DoHitStuff"), nameof(Burst));
                P(HarmonyLib.AccessTools.Method(typeof(ThrowableObject), "OnCollisionEnter"), nameof(Struck));
            }
        }

        private static IEnumerator CanSound()
        {
            Application.runInBackground = true;
            yield return LoadTestChapter("CH4");
            yield return Wait(6f);
            SoundSpy.Install();
            var cans = new List<BaconSoupWeapon>();
            foreach (var w in Resources.FindObjectsOfTypeAll<BaconSoupWeapon>()) if (!((Component)w).name.Contains("Clone")) cans.Add(w);
            foreach (var w in Resources.FindObjectsOfTypeAll<BaconSoupWeapon>()) if (((Component)w).name.Contains("Clone")) cans.Add(w);
            int tried = 0;
            foreach (var w in cans)
            {
                if (!((Component)w).gameObject.scene.IsValid() || !((Component)w).gameObject.activeInHierarchy || tried >= 4) continue;
                tried++;
                var t = ((Component)w).transform;
                string kids = "";
                foreach (var c in t.GetComponentsInChildren<Component>(true))
                {
                    var nm = c.GetIl2CppType().Name;
                    if (nm.StartsWith("S13") || nm == "AudioSource") kids += $"{c.name}:{nm}({(c.gameObject.activeSelf ? "on" : "off")}) ";
                }
                Log($"can {t.name} layer {t.gameObject.layer} body kin={w.m_RigidBody?.isKinematic} mask={Mask(w.Pointer)}; audio parts: {kids}");
                SoundSpy.Heard = "";
                var body = w.m_RigidBody;
                t.position += Vector3.up * 1.5f * VRRig.WorldScale;
                body.isKinematic = false; body.useGravity = true; body.velocity = Vector3.down * 6f * VRRig.WorldScale;
                yield return Wait(0.3f);
                string playing = "";
                try { foreach (var a in UnityEngine.Object.FindObjectsOfType<AudioSource>()) if (a.isPlaying && a.name.StartsWith("BendyVR_CanLand")) playing += (a.clip != null ? a.clip.name : a.name) + $" vol {a.volume:F2} mixer {(a.outputAudioMixerGroup != null ? a.outputAudioMixerGroup.name : "-")} "; } catch { }
                yield return Wait(1.7f);
                Log($"  dropped: {SoundSpy.Heard}; playing on the can 0.3 s after: {playing}");
            }
            Log("== done");
            yield return Wait(1f);
            Application.Quit();
        }

        private static unsafe int Mask(IntPtr obj) => *(int*)((byte*)obj + 80);

        private static IEnumerator CartRide()
        {
            Application.runInBackground = true;
            yield return LoadTestChapter("CH4");
            yield return Wait(6f);
            CH4CartRide ride = null;
            foreach (var r in Resources.FindObjectsOfTypeAll<CH4CartRide>()) if (((Component)r).gameObject.scene.IsValid()) ride = r;
            if (ride == null) { Log("no cart ride loaded"); Log("== done"); Application.Quit(); yield break; }
            var gm = GameManager.Instance; var player = gm.Player; var pt = ((Component)player).transform;
            string Y(Transform t) => t == null ? "-" : $"{t.eulerAngles.y:F0}";
            Log($"ride {PathOf(((Component)ride).transform)}; point {PathOf(ride.m_CameraPoint)}; free cam {PathOf(ride.m_FreeRoamCam)}; handle {PathOf(ride.m_Handle)}; lock {ride.m_ViewAngleLock}");
            Log($"interactable {PathOf(((Component)ride.m_Interactable).transform)} active={ride.m_Interactable.Active}; grip-operated={VRLaterChapters.IsGripOperated(ride.m_Interactable)}");
            TeleportPlayer(player, ride.m_CameraPoint.position);
            yield return Wait(1f);
            try { ride.SetActive(true); } catch (Exception e) { Log("set active " + e.Message); }
            try { ride.m_Interactable.SetActive(true); ride.m_Interactable.Interact(); } catch (Exception e) { Log("interact " + e.Message); }
            for (int i = 0; i < 16; i++)
            {
                yield return Wait(1f);
                try
                {
                    var cc = player.CameraParent;
                    Log($"t{i}: in cart={ride.IsInCart} locked={player.isLocked} move-locked={player.isMoveLocked} ride at {V(((Component)ride).transform.position)} yaw ride {Y(((Component)ride).transform)} point {Y(ride.m_CameraPoint)} free {Y(ride.m_FreeRoamCam)} free parent {Y(ride.m_FreeRoamCam?.parent)} cam {Y(cc)} cam parent {PathOf(cc?.parent)}; {VRRig.DebugView}");
                }
                catch (Exception e) { Log("sample " + e.Message); }
            }
            Log("== done");
            yield return Wait(1f);
            Application.Quit();
        }

        /// <summary>Ink enemies called up out of the ink: what they are doing while they rise, and whether a swing finds them.</summary>
        private static IEnumerator RiseTest()
        {
            Application.runInBackground = true;
            yield return LoadTestChapter("CH3");
            yield return Wait(8f);
            var before = new HashSet<IntPtr>();
            foreach (var b in Resources.FindObjectsOfTypeAll<Ai.SearcherAi>())
                if (((Component)b).gameObject.scene.IsValid() && ((Component)b).gameObject.activeInHierarchy) before.Add(b.Pointer);
            Log($"ink enemies up before: {before.Count}; known to the weapon: {VRWeapon.DebugSearcherCount}");
            try
            {
                foreach (var c in Resources.FindObjectsOfTypeAll<CH3SearcherController>())
                    if (((Component)c).gameObject.scene.IsValid()) { c.SetActive(true); c.CallSearcher(1, null); Log("called one"); break; }
            }
            catch (Exception e) { Log("call failed: " + e.Message); }
            Ai.SearcherAi one = null;
            for (float until = Time.unscaledTime + 6f; Time.unscaledTime < until && one == null;)
            {
                foreach (var b in Resources.FindObjectsOfTypeAll<Ai.SearcherAi>())
                    if (((Component)b).gameObject.scene.IsValid() && ((Component)b).gameObject.activeInHierarchy && !before.Contains(b.Pointer)) { one = b; break; }
                yield return null;
            }
            if (one == null) { Log("none came up"); Log("== done"); yield return Wait(1f); Application.Quit(); yield break; }
            Log($"known to the weapon: {VRWeapon.DebugSearcherCount}");
            var t = ((Component)one).transform;
            float ws = VRRig.WorldScale;
            try
            {
                // The player walks up to it: it rises out of the ink.
                var pt = ((Component)GameManager.Instance.Player).transform;
                var pcc = pt.GetComponent<CharacterController>();
                if (pcc != null) pcc.enabled = false;
                pt.position = t.position + t.forward * 2.5f * ws;
                if (pcc != null) pcc.enabled = true;
                Log($"player moved to {V(pt.position)}, enemy at {V(t.position)}");
                one.SetThought(Ai.AiThought.Activate); // rising, as when the player comes near
            }
            catch (Exception e) { Log("move " + e.Message); }
            MeleeWeapon axe = null;
            foreach (var w in Resources.FindObjectsOfTypeAll<MeleeWeapon>()) if (((Component)w).gameObject.scene.IsValid()) { axe = w; break; }
            bool struck = false;
            for (float start = Time.unscaledTime; Time.unscaledTime < start + 6f;)
            {
                try
                {
                    var cc = t.GetComponent<CharacterController>();
                    if (!struck && one.CurrentThought == Ai.AiThought.Wait && Time.unscaledTime > start + 0.5f && axe != null)
                    {
                        // A blow mid-rise, as the weapon lands it: the rise cut short, then the game's own hit.
                        struck = true;
                        var info = axe.GetWeaponInfo();
                        if (info != null && info.Attacker == null) info.Attacker = ((Component)GameManager.Instance.Player).gameObject;
                        VRWeapon.FinishRising(cc);
                        Physics.SyncTransforms();
                        var c0 = cc.bounds.center;
                        if (Physics.SphereCast(c0 + t.right * 4f * ws, 0.1f * ws, -t.right, out var hit, 8f * ws, ~0, QueryTriggerInteraction.Ignore))
                        {
                            Log($"  mid-rise blow strikes {hit.collider.name}; thought now {one.CurrentThought}, body on={cc.enabled}");
                            one.Hit(hit, info);
                        }
                        else Log($"  mid-rise blow finds nothing; thought now {one.CurrentThought}, body on={cc.enabled}");
                        Log($"  health after the blow {one.m_CurrentHealth}");
                    }
                    var mid = cc != null ? cc.bounds.center : t.position + Vector3.up * 1.2f * ws;
                    var side = t.right * 1.5f * ws;
                    string dry = VRWeapon.DebugDrySwing(mid + side, mid - side, VRWeapon.DebugHeadRadius);
                    Log($"t={Time.unscaledTime - start:F1} body {(cc != null ? V(cc.bounds.size) : "-")} thought={one.CurrentThought} health={one.m_CurrentHealth} invincible={one.m_IsInvincible} body on={(cc != null && cc.enabled)} {VRWeapon.DebugStanding(t)}; {dry}");
                }
                catch (Exception e) { Log("sample " + e.Message); }
                yield return Wait(0.25f);
            }
            Log("== done");
            yield return Wait(1f);
            Application.Quit();
        }

        /// <summary>The chapter 5 dock's handbrake: pulled, the boat goes on a stretch; pulled again, the rest of the way.</summary>
        private static IEnumerator BoatLever()
        {
            Application.runInBackground = true;
            yield return LoadTestChapter("CH5");
            yield return Wait(8f);
            CH5ChuteBrakes b = null;
            CH5Dock dock = null;
            foreach (var x in Resources.FindObjectsOfTypeAll<CH5ChuteBrakes>()) if (((Component)x).gameObject.scene.IsValid()) { b = x; break; }
            foreach (var x in Resources.FindObjectsOfTypeAll<CH5Dock>()) if (((Component)x).gameObject.scene.IsValid()) { dock = x; break; }
            if (b == null || dock == null) { Log("no dock"); Log("== done"); yield return Wait(1f); Application.Quit(); yield break; }
            for (int s = 0; s < SceneManager.sceneCount; s++) VRLaterChapters.OnSceneLoaded(SceneManager.GetSceneAt(s));
            try { dock.Activate(); } catch (Exception e) { Log("dock " + e.Message); }
            yield return Wait(1f);
            try { b.Activate(); } catch (Exception e) { Log("brakes " + e.Message); }
            yield return Wait(1f);
            Log($"before: active={b.Active} {VRLevers.DebugLever(b)} boat at {V(dock.m_Boat.position)} location {dock.m_CurrentLocation}/{dock.m_LocationMax}");
            Log("first pull: " + VRLevers.DebugPullPart(b, 1f));
            for (int pulls = 1; pulls < 3;)
            {
                float giveUp = Time.unscaledTime + 30f;
                while (Time.unscaledTime < giveUp)
                {
                    yield return Wait(2f);
                    VRLevers.Update();
                    string state = VRLevers.DebugLever(b);
                    Log($"  active={b.Active} {state} boat at {V(dock.m_Boat.position)} location {dock.m_CurrentLocation}");
                    if (state.Contains("usable=True")) break;
                }
                pulls++;
                Log($"pull {pulls}: " + VRLevers.DebugPullPart(b, 1f));
            }
            yield return Wait(6f);
            Log($"after: boat at {V(dock.m_Boat.position)} location {dock.m_CurrentLocation}");
            Log("== done");
            yield return Wait(1f);
            Application.Quit();
        }

        /// <summary>The chapter 5 boat: how the player rides it, and what its colliders by the controls are.</summary>
        private static IEnumerator BoatRide()
        {
            Application.runInBackground = true;
            yield return LoadTestChapter("CH5");
            yield return Wait(8f);
            CH5DemonWorthy boat = null;
            foreach (var x in Resources.FindObjectsOfTypeAll<CH5DemonWorthy>()) if (((Component)x).gameObject.scene.IsValid()) { boat = x; break; }
            if (boat == null) { Log("no boat"); Log("== done"); yield return Wait(1f); Application.Quit(); yield break; }
            var gm = GameManager.Instance;
            var player = gm.Player;
            var pt = ((Component)player).transform;
            var bt = ((Component)boat).transform;
            Log($"boat {PathOf(bt)} active={((Component)boat).gameObject.activeInHierarchy} content {(boat.m_Content != null ? PathOf(boat.m_Content) : "-")} lever {(boat.m_Lever != null ? PathOf(((Component)boat.m_Lever).transform) : "-")} engine {(boat.m_EngineButton != null ? PathOf(((Component)boat.m_EngineButton).transform) : "-")}");
            Log($"exterior {(boat.m_ExteriorCollider != null ? PathOf(boat.m_ExteriorCollider.transform) : "-")} interior {(boat.m_InteriorCollider != null ? PathOf(boat.m_InteriorCollider.transform) : "-")}");
            foreach (var c in bt.GetComponentsInChildren<Collider>(true))
                Log($"  collider {PathOf(c.transform)} {c.GetIl2CppType().Name} on={c.enabled && c.gameObject.activeInHierarchy} trig={c.isTrigger} layer={c.gameObject.layer} centre {V(bt.InverseTransformPoint(c.bounds.center))} size {V(c.bounds.size)}");
            try
            {
                var leverAt = ((Component)boat.m_Lever).transform.position;
                Log($"  lever at {V(bt.InverseTransformPoint(leverAt))} (boat space), engine at {V(bt.InverseTransformPoint(((Component)boat.m_EngineButton).transform.position))}");
            }
            catch { }
            try
            {
                var cc = pt.GetComponent<CharacterController>();
                cc.enabled = false;
                pt.position = boat.m_Content.position + Vector3.up * 1f;
                cc.enabled = true;
                boat.Activate();
                boat.ActivateEngine();
                boat.ActivateLever();
            }
            catch (Exception e) { Log("board " + e.Message); }
            yield return Wait(1f);
            try { var seq = boat.ThrottleSequence(); Log("throttle " + (seq != null)); } catch (Exception e) { Log("throttle " + e.Message); }
            try
            {
                VRBoat.Update();
                var body = pt.GetComponent<CharacterController>();
                foreach (var c in bt.GetComponentsInChildren<Collider>(true))
                    if (VRBoat.IsConsole(c)) Log($"  console part {c.name}: player passes it={Physics.GetIgnoreCollision(body, c)}");
                Log($"  riding the boat: {(VRBoat.Riding(pt.position) != null)}; standing on the dock instead: {(VRBoat.Riding(pt.position + bt.forward * 20f) != null)}");
            }
            catch (Exception e) { Log("console " + e.Message); }
            for (float start = Time.unscaledTime; Time.unscaledTime < start + 12f;)
            {
                try
                {
                    Log($"t={Time.unscaledTime - start:F1} boat {V(bt.position)} yaw {bt.eulerAngles.y:F1} content {V(boat.m_Content.position)} | player {V(pt.position)} yaw {pt.eulerAngles.y:F1} parent {(pt.parent != null ? pt.parent.name : "-")} locked={player.isLocked} moveLocked={player.isMoveLocked} cam parent {(gm.GameCamera.transform.parent != null ? gm.GameCamera.transform.parent.name : "-")}");
                }
                catch (Exception e) { Log("sample " + e.Message); }
                yield return Wait(1f);
            }
            Log("== done");
            yield return Wait(1f);
            Application.Quit();
        }

        /// <summary>The ink pressure puzzles' power core doors: struck or pushed, they swing open as the switch box doors do.</summary>
        private static IEnumerator PuzzleDoor()
        {
            Application.runInBackground = true;
            yield return LoadTestChapter("CH3");
            yield return Wait(8f);
            CH3InkPressurePuzzle puzzle = null;
            foreach (var x in Resources.FindObjectsOfTypeAll<CH3InkPressurePuzzle>()) if (((Component)x).gameObject.scene.IsValid() && x.m_Door != null) { puzzle = x; break; }
            if (puzzle == null) { Log("no puzzle"); Log("== done"); yield return Wait(1f); Application.Quit(); yield break; }
            var door = puzzle.m_Door;
            var dt = ((Component)door).transform;
            Log($"door {PathOf(dt)}: {VRHingedLids.DescribeLid(door)}");
            Log($"  struck before solving: ");
            Collider col = null;
            foreach (var c in dt.GetComponentsInChildren<Collider>(true)) { col = c; break; }
            Log($"  collider {(col != null ? PathOf(col.transform) + " on=" + col.enabled : "none")}");
            Patches.PowerCoreDoorPatch.Solved.Add(puzzle.Pointer);
            Log($"solved: {VRHingedLids.DescribeLid(door)}");
            if (col != null)
            {
                // A blow on the door's far edge, one way and then the other: one of them swings it open.
                var hinge = dt.position;
                var edge = col.bounds.center;
                var axis = dt.up;
                var lever = Vector3.ProjectOnPlane(edge - hinge, axis);
                var tangent = Vector3.Cross(axis, lever.normalized);
                for (int k = 0; k < 1; k++)
                {
                    var v = tangent * (k == 0 ? 8f : -8f) * VRRig.WorldScale;
                    VRHingedLids.Strike(col, edge, v);
                    for (float until = Time.unscaledTime + 1.5f; Time.unscaledTime < until;) { VRHingedLids.Update(); yield return null; }
                    Log($"  struck {(k == 0 ? "one way" : "the other way")}: {VRHingedLids.DescribeLid(door)}");
                }
            }
            yield return Wait(1f);
            try { Log($"core collectable: {(puzzle.m_Collectable != null ? puzzle.m_Collectable.Active.ToString() : "none")}"); } catch { }
            Log("== done");
            yield return Wait(1f);
            Application.Quit();
        }

        /// <summary>The real tunnel ride: the throttle pulled, and what the game does with the player on the way.</summary>
        private static IEnumerator BoatRide2()
        {
            Application.runInBackground = true;
            yield return LoadTestChapter("CH5");
            yield return Wait(8f);
            CH5DemonWorthy boat = null;
            CH5Tunnels tunnels = null;
            foreach (var x in Resources.FindObjectsOfTypeAll<CH5DemonWorthy>()) if (((Component)x).gameObject.scene.IsValid()) { boat = x; break; }
            foreach (var x in Resources.FindObjectsOfTypeAll<CH5Tunnels>()) if (((Component)x).gameObject.scene.IsValid()) { tunnels = x; break; }
            Log($"boat {(boat != null)} tunnels {(tunnels != null ? PathOf(((Component)tunnels).transform) : "none")}");
            if (boat == null || tunnels == null) { Log("== done"); yield return Wait(1f); Application.Quit(); yield break; }
            var gm = GameManager.Instance;
            var player = gm.Player;
            var pt = ((Component)player).transform;
            var bt = ((Component)boat).transform;
            {
                // How the game applies a forced turn to Henry inside a turned holder: relative to it, or in the world.
                var holder = new GameObject("TestHolder").transform;
                holder.rotation = Quaternion.Euler(0f, 90f, 0f);
                var oldParent = pt.parent;
                pt.SetParent(holder, true);
                try { player.SetLock(false); player._isMoveLocked_k__BackingField = false; } catch { }
                var want = Quaternion.Euler(0f, 30f, 0f);
                for (int k = 0; k < 2; k++)
                {
                    var given = k == 0 ? want : Quaternion.Inverse(holder.rotation) * want;
                    for (int f = 0; f < 5; f++) { try { player.m_PlayerLook.ForceRotation(given); } catch (Exception e) { Log("force " + e.Message); } yield return null; }
                    Log($"  holder at 90: a turn of 30 given {(k == 0 ? "as a world turn" : "relative to the holder")} leaves Henry at {pt.eulerAngles.y:F0} (local {pt.localEulerAngles.y:F0})");
                }
                pt.SetParent(oldParent, true);
                UnityEngine.Object.Destroy(holder.gameObject);
            }
            try { tunnels.Activate(); } catch (Exception e) { Log("tunnels " + e.Message); }
            yield return Wait(1f);
            try
            {
                var cc = pt.GetComponent<CharacterController>();
                cc.enabled = false;
                pt.position = boat.m_Content.TransformPoint(new Vector3(0f, 2.3f, 0f));
                cc.enabled = true;
                player.SetLock(false);
                boat.Activate();
                boat.ActivateLever();
            }
            catch (Exception e) { Log("board " + e.Message); }
            yield return Wait(1f);
            Log($"before: player parent {(pt.parent != null ? PathOf(pt.parent) : "-")} locked={player.isLocked} moveLocked={player.isMoveLocked} riding={(VRBoat.Riding(pt.position) != null)} lever {VRLevers.DebugLever(boat.m_Lever)}");
            Log("throttle: " + VRLevers.DebugPullPart(boat.m_Lever, 1f));
            yield return Wait(2f);
            Log($"carried by the boat: {(VRBoat.Carrying(pt) != null ? VRBoat.Carrying(pt).name : "no")}; parent {(pt.parent != null ? pt.parent.name : "-")}");
            if (pt.parent != null)
            {
                // How the game applies a forced turn under a turned parent: as local (the spin) or as world.
                var parent = pt.parent;
                var saved = parent.rotation;
                parent.rotation = Quaternion.Euler(0f, 90f, 0f) * saved;
                var want = Quaternion.Euler(0f, 30f, 0f);
                try { player.m_PlayerLook.ForceRotation(want); } catch (Exception e) { Log("force " + e.Message); }
                yield return null; yield return null;
                Log($"  parent turned to {parent.eulerAngles.y:F0}; a world turn of 30 given as is leaves Henry at {pt.eulerAngles.y:F0}");
                try { player.m_PlayerLook.ForceRotation(Quaternion.Inverse(parent.rotation) * want); } catch { }
                yield return null; yield return null;
                Log($"  given relative to the boat, Henry is at {pt.eulerAngles.y:F0}");
                parent.rotation = saved;
            }
            try
            {
                boat.Clog();
                Log($"clogged={boat.m_IsClogged}: throttle {VRLevers.DebugLever(boat.m_Lever)}; pushed: {VRLevers.DebugPullPart(boat.m_Lever, 1f)}");
                boat.ForceUnclog();
            }
            catch (Exception e) { Log("clog " + e.Message); }
            yield return Wait(4f);
            VRLevers.Update();
            Log($"unclogged={!boat.m_IsClogged}: throttle {VRLevers.DebugLever(boat.m_Lever)} active={boat.m_Lever.Active}");
            var lastBoat = bt.position;
            for (float start = Time.unscaledTime; Time.unscaledTime < start + 2f;)
            {
                try
                {
                    var cam = gm.GameCamera;
                    Log($"t={Time.unscaledTime - start:F1} boat {V(bt.position)} yaw {bt.eulerAngles.y:F0} | player {V(pt.position)} local {V(bt.InverseTransformPoint(pt.position))} yaw {pt.eulerAngles.y:F0} parent {(pt.parent != null ? pt.parent.name : "-")} locked={player.isLocked} moveLocked={player.isMoveLocked} riding={(VRBoat.Riding(pt.position) != null)} cam {(cam.transform.parent != null ? cam.transform.parent.name : "-")} freeroam={cam.Camera.transform.parent?.name}");
                }
                catch (Exception e) { Log("sample " + e.Message); }
                yield return Wait(1f);
            }
            Log("== done");
            yield return Wait(1f);
            Application.Quit();
        }

        /// <summary>Round 106: the back of the boat lets thrown weapons by, Sammy's face is found, the red glitch's hard start in Comfort Mode.</summary>
        private static IEnumerator Round106()
        {
            Application.runInBackground = true;
            yield return LoadTestChapter("CH5");
            yield return Wait(8f);
            foreach (var b in Resources.FindObjectsOfTypeAll<CH5DemonWorthy>())
            {
                if (!((Component)b).gameObject.scene.IsValid()) continue;
                VRBoat.Register(b);
                foreach (var c in ((Component)b).GetComponentsInChildren<Collider>(true))
                    if (!c.isTrigger && c.enabled && c.gameObject.activeInHierarchy)
                        Log($"  {c.name}: (z {b.m_Content.InverseTransformPoint(c.bounds.center).z:F1})");
                break;
            }
            foreach (var b in Resources.FindObjectsOfTypeAll<CH5DemonWorthy>())
            {
                if (!((Component)b).gameObject.scene.IsValid()) continue;
                var ct = b.m_Content;
                var mid = ct.TransformPoint(new Vector3(0f, 4f, 0f));
                foreach (var (name, local) in new[] { ("console", new Vector3(0.8f, 1f, 3.3f)), ("drum", new Vector3(0f, -1.6f, -7.4f)), ("floor below", new Vector3(0f, -30f, 0f)) })
                {
                    var to = ct.TransformPoint(local) - mid;
                    bool any = VRBoat.CastThrown(mid, 0.1f, to.normalized, to.magnitude * 1.5f, ~0, QueryTriggerInteraction.Ignore, out var h);
                    Log($"  thrown at the {name}: stops at {(any ? h.collider.name + " after " + h.distance.ToString("F1") : "nothing")}");
                }
                break;
            }
            int n = 0;
            foreach (var s in Resources.FindObjectsOfTypeAll<SammyLawrence_Ai>())
                if (((Component)s).gameObject.scene.IsValid()) { n++; Log($"Sammy {PathOf(((Component)s).transform)} active={((Component)s).gameObject.activeInHierarchy} head {VRRig.DebugHead(((Component)s).transform)}"); }
            Log($"Sammys: {n}");
            var gm = GameManager.Instance;
            VisionEffectController vision = null;
            try { vision = gm.GameCamera.Camera.GetComponent<VisionEffectController>(); } catch { }
            if (vision != null)
            {
                bool was = VRConfig.ComfortMode.Value;
                foreach (bool comfort in new[] { false, true })
                {
                    VRConfig.ComfortMode.Value = comfort;
                    vision.SetVisionEffect(2);
                    Log($"comfort {comfort}: hard start asked, effect mode now {vision.VisionMaterial.GetFloat("_EffectMode")}");
                    vision.SetVisionEffect(0);
                }
                VRConfig.ComfortMode.Value = was;
            }
            else Log("no vision effect");
            Log("== done");
            yield return Wait(1f);
            Application.Quit();
        }

        private static IEnumerator SeeingTool()
        {
            Application.runInBackground = true;
            yield return LoadTestChapter("CH5");
            yield return Wait(6f);
            var player = GameManager.Instance.Player;
            var tool = player.m_SeeingTool;
            Log($"tool {(tool != null ? PathOf(tool) : "none")} enabled={player.m_IsSeeingToolEnabled} can have={player.m_CanHaveSeeingTool} active={player.isSeeingToolActive}");
            if (tool == null) { Log("== done"); Application.Quit(); yield break; }
            void Show(string when)
            {
                Log($"{when}: tool on={tool.gameObject.activeInHierarchy} self={tool.gameObject.activeSelf} local {V(tool.localPosition)} rot {V(tool.localEulerAngles)} scale {V(tool.lossyScale)} active={player.isSeeingToolActive}");
                foreach (var r in tool.GetComponentsInChildren<Renderer>(true))
                    Log($"  renderer {PathOf(r.transform)} {r.GetIl2CppType().Name} on={r.enabled && r.gameObject.activeInHierarchy} layer {r.gameObject.layer} size {V(r.bounds.size)} mat {(r.sharedMaterial != null ? r.sharedMaterial.name + "/" + r.sharedMaterial.shader.name : "-")}");
                foreach (var c in tool.GetComponentsInChildren<Component>(true))
                {
                    var nm = c.GetIl2CppType().Name;
                    if (nm != "Transform" && nm != "MeshFilter" && nm != "MeshRenderer" && nm != "SkinnedMeshRenderer") Log($"  part {c.name}: {nm}");
                }
                var cam = GameManager.Instance.GameCamera.Camera;
                string fx = "";
                foreach (var b in cam.GetComponents<Behaviour>()) fx += $"{b.GetIl2CppType().Name}={(b.enabled ? 1 : 0)} ";
                Log($"  camera effects: {fx}");
            }
            Show("at start");
            Log($"tool parent {(tool.parent != null ? PathOf(tool.parent) : "-")}");
            foreach (var mf in tool.GetComponentsInChildren<MeshFilter>(true))
            {
                if (mf.sharedMesh == null) continue;
                var mb = mf.sharedMesh.bounds;
                var c = tool.InverseTransformPoint(mf.transform.TransformPoint(mb.center));
                var ax = tool.InverseTransformDirection(mf.transform.TransformVector(new Vector3(mb.size.x, 0, 0)));
                var ay = tool.InverseTransformDirection(mf.transform.TransformVector(new Vector3(0, mb.size.y, 0)));
                var az = tool.InverseTransformDirection(mf.transform.TransformVector(new Vector3(0, 0, mb.size.z)));
                var fz = tool.InverseTransformDirection(mf.transform.forward);
                Log($"  mesh {mf.name} ({mf.sharedMesh.name}) centre {V(c)} x {V(ax)} y {V(ay)} z {V(az)} forward {V(fz)} readable={mf.sharedMesh.isReadable}");
            }
            try { player.AllowSeeingTool(true); player.EnableSeeingTool(true); } catch (Exception e) { Log("allow " + e.Message); }
            yield return Wait(0.5f);
            try { player.UseSeeingTool(true); } catch (Exception e) { Log("use " + e.Message); }
            yield return Wait(2f);
            Show("in use");
            try { player.UseSeeingTool(false); } catch (Exception e) { Log("unuse " + e.Message); }
            yield return Wait(2f);
            Show("put away");
            Log($"rig mode {VRRig.Mode}; pocket: {VRSeeingTool.DebugState}");
            for (float until = Time.unscaledTime + 0.1f; Time.unscaledTime < until;) { VRWeapon.Update(); VRSeeingTool.Update(); yield return null; }
            Log($"after updates: {VRSeeingTool.DebugState}; head {V(VRRig.Head.position)}");
            try
            {
                foreach (var w in Resources.FindObjectsOfTypeAll<MeleeWeapon>())
                    if (((Component)w).gameObject.scene.IsValid() && w.m_Interaction != null)
                    {
                        ((Component)w).gameObject.SetActive(true); w.m_Interaction.SetActive(true); VRWeapon.DebugPickUp(w.m_Interaction);
                        Log($"equipped {((Component)w).name}"); break;
                    }
            }
            catch (Exception e) { Log("equip " + e.Message); }
            for (float until = Time.unscaledTime + 2f; Time.unscaledTime < until;) { VRWeapon.Update(); yield return null; }
            Log($"weapon before taking the tool: {(player.WeaponGameObject != null ? player.WeaponGameObject.name + " on=" + player.WeaponGameObject.activeSelf : "none")}");
            VRSeeingTool.DebugTake(Hand.Left);
            for (float until = Time.unscaledTime + 0.5f; Time.unscaledTime < until;) { VRWeapon.Update(); VRSeeingTool.Update(); yield return null; }
            VRWeapon.Update(); VRSeeingTool.Update();
            Log($"taken: {VRSeeingTool.DebugState}; {VRSeeingTool.DebugHeld()}; weapon {(player.WeaponGameObject != null ? player.WeaponGameObject.name + " on=" + player.WeaponGameObject.activeSelf : "none")}");
            try { GameManager.Instance.ShowTutorial(new TutorialDataVO("Tutorial/TUTORIAL_SEEING_TOOL")); } catch (Exception e) { Log("tutorial " + e.Message); }
            yield return null;
            Log($"tutorial shown after the seeing tool prompt: {GameManager.Instance.m_TutorialPopupController?.gameObject.activeInHierarchy}");
            var fwd = VRRig.Head.forward; fwd.y = 0f;
            VRSeeingTool.DebugThrow(fwd.normalized * 4f * VRRig.WorldScale);
            for (float until = Time.unscaledTime + 0.1f; Time.unscaledTime < until;) { VRWeapon.Update(); VRSeeingTool.Update(); yield return null; }
            Log($"thrown: {VRSeeingTool.DebugState}");
            for (float until = Time.unscaledTime + 0.9f; Time.unscaledTime < until;) { VRWeapon.Update(); VRSeeingTool.Update(); yield return null; }
            Log($"1 s later: {VRSeeingTool.DebugState}");
            for (float until = Time.unscaledTime + 2f; Time.unscaledTime < until;) { VRWeapon.Update(); VRSeeingTool.Update(); yield return null; }
            Log($"3 s later: {VRSeeingTool.DebugState}");
            Log("== done");
            yield return Wait(1f);
            Application.Quit();
        }

        /// <summary>The puddles: the game's own projection beside the mod's copy, from where you would stand.</summary>
        /// <summary>Every lever and button model in a chapter, listed and drawn on its own, to pick game parts to reuse.</summary>
        private static IEnumerator PartSurvey(string chapter)
        {
            Application.runInBackground = true;
            yield return LoadTestChapter(chapter);
            yield return Wait(6f);
            var gm = GameManager.Instance;
            var cam = gm.GameCamera.Camera;
            var rt = new RenderTexture(400, 400, 24); rt.Create();
            var seen = new HashSet<string>();
            var picks = new List<MeshFilter>();
            foreach (var mf in Resources.FindObjectsOfTypeAll<MeshFilter>())
            {
                try
                {
                    if (!mf.gameObject.scene.IsValid() || mf.sharedMesh == null) continue;
                    string path = PathOf(mf.transform).ToLowerInvariant();
                    string mesh = mf.sharedMesh.name;
                    string m = mesh.ToLowerInvariant();
                    if (!(m.Contains("lever") || m.Contains("button") || m.Contains("switch") || path.Contains("lever") || path.Contains("liftbutton") || path.Contains("buttoninteract"))) continue;
                    var r = mf.GetComponent<MeshRenderer>();
                    string mats = "";
                    if (r != null) foreach (var mt in r.sharedMaterials) mats += (mt != null ? mt.name + "/" + mt.shader.name : "-") + " ";
                    Log($"{PathOf(mf.transform)} mesh {mesh} verts {mf.sharedMesh.vertexCount} readable={mf.sharedMesh.isReadable} size {V(mf.sharedMesh.bounds.size)} scale {V(mf.transform.lossyScale)} active={mf.gameObject.activeInHierarchy} mats {mats}");
                    if (seen.Add(mesh) && !r.isPartOfStaticBatch) picks.Add(mf);
                }
                catch { }
            }
            var light = new GameObject("TestLight").AddComponent<Light>();
            light.type = LightType.Point; light.range = 50f; light.intensity = 2f;
            int k = 0;
            foreach (var mf in picks)
            {
                if (k >= 24) break;
                GameObject copy = null;
                try
                {
                    copy = new GameObject("TestCopy");
                    copy.transform.position = new Vector3(0f, 3000f, 0f);
                    copy.transform.rotation = mf.transform.rotation;
                    copy.transform.localScale = mf.transform.lossyScale;
                    copy.AddComponent<MeshFilter>().sharedMesh = mf.sharedMesh;
                    copy.AddComponent<MeshRenderer>().sharedMaterials = mf.GetComponent<MeshRenderer>().sharedMaterials;
                    var b = copy.GetComponent<MeshRenderer>().bounds;
                    float size = Mathf.Max(b.size.x, Mathf.Max(b.size.y, b.size.z));
                    foreach (int side in new[] { 0, 1 })
                    {
                        var dir = side == 0 ? new Vector3(1f, 0.5f, 1f).normalized : new Vector3(-1f, 0.5f, -1f).normalized;
                        var eye = b.center + dir * size * 2.2f;
                        light.transform.position = eye + Vector3.up * size;
                        var proj = EyeProjection(-0.5f, 0.5f, -0.5f, 0.5f, size * 0.05f, size * 10f);
                        DrawEye(cam, gm.GameCamera.WeaponCamera, rt, eye, Quaternion.LookRotation(b.center - eye), proj);
                        SaveRt(rt, $"part{k:D2}_{side}_{mf.sharedMesh.name.Replace(' ', '_')}");
                    }
                }
                catch (Exception e) { Log("draw " + e.Message); }
                if (copy != null) UnityEngine.Object.Destroy(copy);
                k++;
                yield return null;
            }
            Log("== done");
            yield return Wait(1f);
            Application.Quit();
        }

        /// <summary>Writes a mesh (positions, normals, uvs, triangles per part) for the mod to carry.</summary>
        private static void ExportMesh(Mesh m, string name)
        {
            using (var w = new BinaryWriter(File.Create(Path.Combine(Dir, name + ".mesh"))))
            {
                var v = m.vertices; var n = m.normals; var uv = m.uv;
                w.Write(v.Length);
                foreach (var p in v) { w.Write(p.x); w.Write(p.y); w.Write(p.z); }
                w.Write(n.Length);
                foreach (var p in n) { w.Write(p.x); w.Write(p.y); w.Write(p.z); }
                w.Write(uv.Length);
                foreach (var p in uv) { w.Write(p.x); w.Write(p.y); }
                w.Write(m.subMeshCount);
                for (int s = 0; s < m.subMeshCount; s++) { var t = m.GetTriangles(s); w.Write(t.Length); foreach (int i in t) w.Write(i); }
            }
            Log($"exported mesh {name}: {m.vertexCount} verts, {m.subMeshCount} parts, bounds {V(m.bounds.center)} size {V(m.bounds.size)}");
        }

        /// <summary>A material's shader and every property, with its textures written as pictures.</summary>
        private static void ExportMaterial(Material mt, string name)
        {
            var sh = mt.shader;
            var sb = new StringBuilder();
            sb.AppendLine("shader " + sh.name);
            sb.AppendLine("queue " + mt.renderQueue);
            foreach (var kw in mt.shaderKeywords) sb.AppendLine("keyword " + kw);
            int count = sh.GetPropertyCount();
            for (int i = 0; i < count; i++)
            {
                string prop = sh.GetPropertyName(i);
                int type = (int)sh.GetPropertyType(i);
                try
                {
                    if (type == 0) { var c = mt.GetColor(prop); sb.AppendLine($"color {prop} {c.r} {c.g} {c.b} {c.a}"); }
                    else if (type == 1) { var c = mt.GetVector(prop); sb.AppendLine($"vector {prop} {c.x} {c.y} {c.z} {c.w}"); }
                    else if (type == 2 || type == 3) sb.AppendLine($"float {prop} {mt.GetFloat(prop)}");
                    else if (type == 4)
                    {
                        var tex = mt.GetTexture(prop);
                        if (tex == null) { sb.AppendLine($"texture {prop} -"); continue; }
                        var sc = mt.GetTextureScale(prop); var of = mt.GetTextureOffset(prop);
                        string file = name + prop;
                        var rt = RenderTexture.GetTemporary(tex.width, tex.height, 0, RenderTextureFormat.ARGB32, RenderTextureReadWrite.sRGB);
                        Graphics.Blit(tex, rt);
                        SaveRt(rt, file);
                        RenderTexture.ReleaseTemporary(rt);
                        sb.AppendLine($"texture {prop} {file} {tex.width}x{tex.height} wrap {tex.wrapMode} filter {tex.filterMode} scale {sc.x} {sc.y} offset {of.x} {of.y} name {tex.name}");
                    }
                }
                catch (Exception e) { sb.AppendLine($"? {prop} {e.Message}"); }
            }
            File.WriteAllText(Path.Combine(Dir, name + ".mat.txt"), sb.ToString());
            Log($"exported material {name}: {sh.name}, {count} properties");
        }

        /// <summary>The game's power lever (handle and frame) and lift button, written out for the mod to carry.</summary>
        private static IEnumerator PartExport(string chapter)
        {
            Application.runInBackground = true;
            yield return LoadTestChapter(chapter);
            yield return Wait(6f);
            foreach (var m in Resources.FindObjectsOfTypeAll<Mesh>())
            {
                string n = m.name.ToLowerInvariant();
                if (n.Contains("lever") || n.Contains("button") || n.Contains("power") || n.Contains("frame") || n.Contains("pulley"))
                    Log($"mesh asset {m.name} verts {m.vertexCount} readable={m.isReadable} size {V(m.bounds.size)}");
            }
            foreach (var mc in Resources.FindObjectsOfTypeAll<MeshCollider>())
                if (mc.gameObject.scene.IsValid() && PathOf(mc.transform).ToLowerInvariant().Contains("lever"))
                    Log($"collider {PathOf(mc.transform)} mesh {(mc.sharedMesh != null ? mc.sharedMesh.name + " readable=" + mc.sharedMesh.isReadable : "-")}");
            foreach (var mc in Resources.FindObjectsOfTypeAll<MeshCollider>())
            {
                if (!mc.gameObject.scene.IsValid() || mc.sharedMesh == null || mc.sharedMesh.name != "PowerLeverBase") continue;
                ExportMesh(mc.sharedMesh, "PowerLeverBase");
                var br = mc.GetComponent<MeshRenderer>();
                if (br != null) for (int k = 0; k < br.sharedMaterials.Length; k++) ExportMaterial(br.sharedMaterials[k], "PowerLeverBase_" + k);
                break;
            }
            bool lever = false, button = false;
            foreach (var mf in Resources.FindObjectsOfTypeAll<MeshFilter>())
            {
                try
                {
                    if (!mf.gameObject.scene.IsValid() || mf.sharedMesh == null) continue;
                    var r = mf.GetComponent<MeshRenderer>();
                    if (!lever && mf.sharedMesh.name == "PowerLever")
                    {
                        lever = true;
                        Log($"power lever at {PathOf(mf.transform)}; local {V(mf.transform.localPosition)} rot {V(mf.transform.localEulerAngles)} scale {V(mf.transform.localScale)}");
                        foreach (var sib in mf.transform.parent.parent.GetComponentsInChildren<Renderer>(true))
                            Log($"  beside it: {PathOf(sib.transform)} {sib.GetIl2CppType().Name} static={sib.isPartOfStaticBatch} bounds {V(sib.bounds.center)} {V(sib.bounds.size)} local {V(sib.transform.localPosition)} rot {V(sib.transform.localEulerAngles)} scale {V(sib.transform.lossyScale)}");
                        ExportMesh(mf.sharedMesh, "PowerLever");
                        for (int k = 0; k < r.sharedMaterials.Length; k++) ExportMaterial(r.sharedMaterials[k], "PowerLever_" + k);
                    }
                    if (!button && mf.sharedMesh.name == "CH3_Elevator_Button")
                    {
                        button = true;
                        ExportMesh(mf.sharedMesh, "LiftButton");
                        for (int k = 0; k < r.sharedMaterials.Length; k++) ExportMaterial(r.sharedMaterials[k], "LiftButton_" + k);
                    }
                }
                catch (Exception e) { Log("export " + e); }
            }
            Log("== done");
            yield return Wait(1f);
            Application.Quit();
        }

        /// <summary>The save station's game lever and the projector's lift button, drawn where they stand.</summary>
        private static IEnumerator PartsLook()
        {
            Application.runInBackground = true;
            yield return LoadTestChapter("CH1");
            yield return Wait(6f);
            var gm = GameManager.Instance;
            var cam = gm.GameCamera.Camera;
            var rt = new RenderTexture(600, 600, 24); rt.Create();
            var proj = EyeProjection(-0.6f, 0.6f, -0.6f, 0.6f, 0.05f, 200f);
            void Shot(Transform at, Vector3 from, string name)
            {
                var look = Quaternion.LookRotation(at.position - from);
                DrawEye(cam, gm.GameCamera.WeaponCamera, rt, from, look, proj);
                SaveRt(rt, name);
            }
            foreach (var st in Resources.FindObjectsOfTypeAll<SaveStation>())
            {
                if (!((Component)st).gameObject.scene.IsValid()) continue;
                var lever = ((Component)st).transform.Find("BendyVR_SaveLever");
                if (lever == null) { Log("no lever on " + PathOf(((Component)st).transform)); continue; }
                var handle = lever.Find("Handle");
                Log($"save lever at {V(lever.position)} scale {V(lever.lossyScale)}; frame {V(lever.Find("Frame").GetComponent<Renderer>().bounds.size)} handle {V(handle.GetComponent<Renderer>().bounds.size)} material {handle.GetComponent<Renderer>().sharedMaterial.shader.name}");
                var st_t = ((Component)st).transform;
                var outward = -lever.right; // the frame's front
                var centre = lever.position;
                Shot(lever, centre + outward * 4f + st_t.up * 0.5f + lever.up * 2f, "lever_side");
                Shot(lever, centre + outward * 3f - lever.up * 3f + st_t.up * 1f, "lever_angle");
                Log("half pulled: " + VRLevers.DebugPullPart(st.m_Interact, 0.5f));
                Shot(lever, centre + outward * 4f + st_t.up * 0.5f + lever.up * 2f, "lever_half");
                break;
            }
            foreach (var p in Resources.FindObjectsOfTypeAll<ProjectorController>())
            {
                if (!((Component)p).gameObject.scene.IsValid()) continue;
                var b = ((Component)p).GetComponentInChildren<Transform>(true);
                Transform button = null;
                foreach (var t in ((Component)p).GetComponentsInChildren<Transform>(true)) if (t.name == "BendyVR_PhysicalButton") { button = t; break; }
                if (button == null) continue;
                Log($"projector button at {V(button.position)} up {V(button.up)}");
                var from = button.position + button.up * 2.5f + Vector3.up * 0.5f;
                Shot(button, from, "button_off");
                VRPhysicalButtons.OnProjector(p, true);
                Shot(button, from, "button_on");
                VRPhysicalButtons.OnProjector(p, false);
                break;
            }
            Log("== done");
            yield return Wait(1f);
            Application.Quit();
        }

        /// <summary>A lift button as the game lights it when pressed, beside the mod's copy, both off and lit.</summary>
        private static IEnumerator ButtonLook()
        {
            Application.runInBackground = true;
            yield return LoadTestChapter("CH3");
            yield return Wait(6f);
            var gm = GameManager.Instance;
            var cam = gm.GameCamera.Camera;
            var rt = new RenderTexture(500, 500, 24); rt.Create();
            MeshRenderer real = null;
            foreach (var mf in Resources.FindObjectsOfTypeAll<MeshFilter>())
                if (mf.gameObject.scene.IsValid() && mf.sharedMesh != null && mf.sharedMesh.name == "CH3_Elevator_Button" && mf.gameObject.activeInHierarchy) { real = mf.GetComponent<MeshRenderer>(); break; }
            if (real == null) { Log("no lift button"); Log("== done"); yield return Wait(1f); Application.Quit(); yield break; }
            var t = real.transform;
            // The copy, just beside the real one, facing the same way.
            var outward = t.TransformDirection(new Vector3(-1f, -1f, 0f)).normalized;
            var across = Vector3.Cross(Vector3.up, outward).normalized;
            var holder = new GameObject("TestCopyHolder").transform;
            holder.SetPositionAndRotation(t.position + across * 0.45f + outward * 0.05f, t.rotation);
            holder.localScale = t.lossyScale;
            var copy = VRGameParts.Make(VRGameParts.Button, holder, "copy", ownMaterial: true);
            var mid = (t.position + holder.position) * 0.5f;
            var eye = mid + outward * 1.2f;
            var proj = EyeProjection(-0.4f, 0.4f, -0.4f, 0.4f, 0.02f, 50f);
            Log($"real button material {real.sharedMaterial.name} highlight {real.sharedMaterial.GetFloat("_Highlight")}, glow {real.sharedMaterial.GetFloat("_ExtraGlow")}");
            foreach (bool lit in new[] { false, true })
            {
                foreach (var m in real.materials) { m.SetFloat("_Highlight", lit ? 1f : 0f); m.SetFloat("_HighlightStrength", lit ? 0.09f : 0f); }
                VRGameParts.SetLit(copy, lit);
                yield return null;
                DrawEye(cam, gm.GameCamera.WeaponCamera, rt, eye, Quaternion.LookRotation(mid - eye), proj);
                SaveRt(rt, lit ? "liftbutton_lit" : "liftbutton_off");
            }
            Log("== done");
            yield return Wait(1f);
            Application.Quit();
        }

        /// <summary>Round 112: the save station's side around the lever; chapter 5's pipe machine, pipe slots and Sammy.</summary>
        private static IEnumerator Round112()
        {
            Application.runInBackground = true;
            yield return LoadTestChapter("CH1");
            yield return Wait(6f);
            var gm = GameManager.Instance;
            foreach (var st in Resources.FindObjectsOfTypeAll<SaveStation>())
            {
                if (!((Component)st).gameObject.scene.IsValid()) continue;
                var s = ((Component)st).transform;
                var lever = s.Find("BendyVR_SaveLever");
                if (lever == null) continue;
                Log($"station {PathOf(s)} scale {V(s.lossyScale)}");
                foreach (var r in s.GetComponentsInChildren<Renderer>(true))
                    if (!r.name.StartsWith("BendyVR") && !r.transform.IsChildOf(lever)) Log($"  renderer {r.name} {Box(r.bounds)}");
                foreach (var c in s.GetComponentsInChildren<Collider>(true)) Log($"  collider {c.GetIl2CppType().Name} {c.name} enabled={c.enabled} trigger={c.isTrigger}");
                // The frame's own corners, in the station's space.
                var frame = lever.Find("Frame").GetComponent<MeshFilter>();
                var fb = frame.sharedMesh.bounds;
                float x0 = 9, x1 = -9, y0 = 9, y1 = -9, z0 = 9, z1 = -9;
                for (int k = 0; k < 8; k++)
                {
                    var c = fb.center + Vector3.Scale(fb.extents, new Vector3((k & 1) == 0 ? -1 : 1, (k & 2) == 0 ? -1 : 1, (k & 4) == 0 ? -1 : 1));
                    var l = s.InverseTransformPoint(frame.transform.TransformPoint(c));
                    x0 = Mathf.Min(x0, l.x); x1 = Mathf.Max(x1, l.x); y0 = Mathf.Min(y0, l.y); y1 = Mathf.Max(y1, l.y); z0 = Mathf.Min(z0, l.z); z1 = Mathf.Max(z1, l.z);
                }
                Log($"frame in station space: x {x0:F2}..{x1:F2} y {y0:F2}..{y1:F2} z {z0:F2}..{z1:F2}; frame mesh bounds {fb.center:F3} {fb.size:F3}");
                lever.gameObject.SetActive(false);
                Physics.SyncTransforms();
                // The station's side, seen from outside along +z: how deep each point of it is (blank: nothing).
                for (float y = y1 + 0.3f; y >= y0 - 0.2f; y -= 0.05f)
                {
                    var sb = new StringBuilder($"  y {y:F2}: ");
                    for (float x = x0 - 0.4f; x <= x1 + 0.4f; x += 0.05f)
                    {
                        var from = s.TransformPoint(new Vector3(x, y, -3f));
                        var dir = s.TransformDirection(Vector3.forward);
                        string cell = "  .  ";
                        foreach (var h in Physics.RaycastAll(from, dir, 4f * s.lossyScale.z, ~0, QueryTriggerInteraction.Ignore))
                            if (h.collider.transform.IsChildOf(s) || h.collider.transform == s) { var l = s.InverseTransformPoint(h.point); if (cell == "  .  " || l.z < float.Parse(cell)) cell = l.z.ToString("F2").PadLeft(5); }
                        sb.Append(cell).Append(' ');
                    }
                    Log(sb.ToString());
                }
                Log($"  columns: x from {x0 - 0.4f:F2} by 0.05");
                lever.gameObject.SetActive(true);
                break;
            }

            GameManager.Instance.CurrentChapter.LoadChapter("CH5");
            yield return Wait(40f);
            UseTestSlot();
            yield return Wait(8f);
            foreach (var m in Resources.FindObjectsOfTypeAll<CH5InkMakerController>())
            {
                if (!((Component)m).gameObject.scene.IsValid()) continue;
                Log($"CH5 ink maker {PathOf(((Component)m).transform)} active={((Component)m).gameObject.activeInHierarchy} dial index {m.m_CurrentDialIndex}");
                Describe("  dial frame", m.m_DialFrame != null ? ((Component)m.m_DialFrame).transform : null);
                Describe("  dial", m.m_Dial);
                Describe("  crank", m.m_Crank != null ? ((Component)m.m_Crank).transform : null);
                Describe("  tray", m.m_InkTray != null ? ((Component)m.m_InkTray).transform : null);
                Log($"  crank a valve={VRValves.IsValve(m.m_Crank)} dial touchable={VRTouchables.IsTouchable(m.m_DialFrame)} dial a valve={VRValves.IsValve(m.m_DialFrame)}");
                foreach (var b in new[] { m.m_InkMakerPipeBasic, m.m_InkMakerPipeCorner, m.m_InkMakerPipeThreeWay, m.m_InkMakerGear })
                    if (b != null) Describe("  template", b.transform);
                Describe("  eject", m.m_Eject);
            }
            foreach (var a in Resources.FindObjectsOfTypeAll<CH5Administration>())
            {
                if (!((Component)a).gameObject.scene.IsValid()) continue;
                Log($"admin {PathOf(((Component)a).transform)} pieces {a.m_PipePuzzlePieces}/{a.m_PipePuzzlePiecesNeeded}");
                foreach (var e in new[] { a.m_PipeBasicEmpty, a.m_PipeCornerEmpty, a.m_PipeThreeWayEmpty })
                    if (e != null) { Describe("  empty", ((Component)e).transform); Log($"    grip-operated={VRLaterChapters.IsGripOperated(e)} physical={BendyVR.Patches.InteractionSource.IsPhysical(e)}"); }
                foreach (var o in new[] { a.m_PipeBasicObject, a.m_PipeCornerObject, a.m_PipeThreeWayObject })
                    if (o != null) Describe("  placed", o.transform);
            }
            foreach (var c in Resources.FindObjectsOfTypeAll<CH5LostHarborSammyController>())
                if (((Component)c).gameObject.scene.IsValid()) Log($"sammy controller {PathOf(((Component)c).transform)}");
            Log("== done");
            yield return Wait(1f);
            Application.Quit();
        }

        /// <summary>Round 113: the save lever's cut corner; the seeing tool against the weapon; chapter 5's pipe machine.</summary>
        private static IEnumerator Round113()
        {
            Application.runInBackground = true;
            yield return LoadTestChapter("CH1");
            yield return Wait(6f);
            var gm = GameManager.Instance;
            var cam = gm.GameCamera.Camera;
            var rt = new RenderTexture(600, 600, 24); rt.Create();
            var proj = EyeProjection(-0.5f, 0.5f, -0.5f, 0.5f, 0.05f, 200f);
            foreach (var st in Resources.FindObjectsOfTypeAll<SaveStation>())
            {
                if (!((Component)st).gameObject.scene.IsValid()) continue;
                var s = ((Component)st).transform;
                var lever = s.Find("BendyVR_SaveLever");
                if (lever == null) continue;
                var mf = lever.Find("Frame").GetComponent<MeshFilter>();
                var m = mf.sharedMesh;
                Log($"frame mesh {m.name}: {m.vertexCount} points, {m.triangles.Length / 3} triangles");
                float worst = -9f;
                foreach (var v in m.vertices) { var l = s.InverseTransformPoint(mf.transform.TransformPoint(v)); worst = Mathf.Max(worst, l.y - l.x - 5.85f); }
                Log($"  furthest past the bevel: {worst:F3} (want <= 0)");
                // From in front of the station and to its left, a little above, looking at the top of the lever.
                var corner = s.TransformPoint(new Vector3(-0.45f, 5.45f, -1.0f));
                foreach (var (name, from) in new[] { ("cut_front", s.TransformPoint(new Vector3(-3.5f, 6.2f, -2.2f))), ("cut_side", s.TransformPoint(new Vector3(-1.2f, 6.0f, -3.5f))) })
                {
                    DrawEye(cam, gm.GameCamera.WeaponCamera, rt, from, Quaternion.LookRotation(corner - from), proj);
                    SaveRt(rt, name);
                }
                break;
            }

            GameManager.Instance.CurrentChapter.LoadChapter("CH5");
            yield return Wait(40f);
            UseTestSlot();
            yield return Wait(8f);
            for (int s2 = 0; s2 < SceneManager.sceneCount; s2++) VRLaterChapters.OnSceneLoaded(SceneManager.GetSceneAt(s2));
            var player = GameManager.Instance.Player;

            // The seeing tool in the left hand, the axe in the right: pushed into each other.
            try { player.AllowSeeingTool(true); player.EnableSeeingTool(true); } catch (Exception e) { Log("allow " + e.Message); }
            try
            {
                foreach (var w in Resources.FindObjectsOfTypeAll<MeleeWeapon>())
                    if (((Component)w).gameObject.scene.IsValid() && w.m_Interaction != null)
                    {
                        ((Component)w).gameObject.SetActive(true); w.m_Interaction.SetActive(true); VRWeapon.DebugPickUp(w.m_Interaction);
                        Log($"equipped {((Component)w).name}"); break;
                    }
            }
            catch (Exception e) { Log("equip " + e.Message); }
            for (float until = Time.unscaledTime + 2f; Time.unscaledTime < until;) { VRWeapon.Update(); yield return null; }
            VRSeeingTool.DebugTake(Hand.Left);
            for (float until = Time.unscaledTime + 0.5f; Time.unscaledTime < until;) { VRWeapon.Update(); VRSeeingTool.Update(); yield return null; }
            Log("bump: " + VRWeapon.DebugBumpTool());

            // The pipe machine.
            foreach (var mk in Resources.FindObjectsOfTypeAll<CH5InkMakerController>())
            {
                if (!((Component)mk).gameObject.scene.IsValid()) continue;
                VRTouchables.Add(mk.m_DialFrame, byShape: true);
                VRInkMaker.Add(mk);
                Log($"dial touchable={VRTouchables.IsTouchable(mk.m_DialFrame)} by trigger={!BendyVR.Patches.InteractionSource.IsPhysical(mk.m_DialFrame)} (want False); index {mk.m_CurrentDialIndex}");
                Log("  touched: " + VRTouchables.DebugTouch(mk.m_DialFrame));
                yield return Wait(1f);
                Log($"  index now {mk.m_CurrentDialIndex}");
                foreach (var a in Resources.FindObjectsOfTypeAll<CH5Administration>())
                {
                    if (!((Component)a).gameObject.scene.IsValid()) continue;
                    // Back to before the puzzle: the sockets empty and waiting.
                    foreach (var o in new[] { a.m_PipeBasicObject, a.m_PipeCornerObject, a.m_PipeThreeWayObject }) if (o != null) o.SetActive(false);
                    foreach (var e in new[] { a.m_PipeBasicEmpty, a.m_PipeCornerEmpty, a.m_PipeThreeWayEmpty })
                        if (e != null) { ((Component)e).gameObject.SetActive(true); e.SetActive(true); }
                    Log($"socket grip-operated={VRLaterChapters.IsGripOperated(a.m_PipeBasicEmpty)} (want False)");
                }
                for (int k = 0; k < 4; k++)
                {
                    try { mk.m_CurrentDialIndex = k; mk.MakerOnComplete(); VRInkMaker.Made(); Log($"made with dial {k}"); }
                    catch (Exception e) { Log($"dial {k}: {e.Message}"); continue; }
                    for (float until = Time.unscaledTime + 9f; Time.unscaledTime < until;) { VRInkMaker.Update(); VRItemDock.Update(); yield return null; }
                    foreach (var l in VRInkMaker.Log) Log("  " + l);
                    VRInkMaker.Log.Clear();
                }
                foreach (var a in Resources.FindObjectsOfTypeAll<CH5Administration>())
                {
                    if (!((Component)a).gameObject.scene.IsValid()) continue;
                    foreach (var e in new[] { a.m_PipeBasicEmpty, a.m_PipeCornerEmpty, a.m_PipeThreeWayEmpty })
                        if (e != null) Log($"socket {e.name}: dock target={VRItemDock.IsTarget(e)} trigger works={VRItemDock.TriggerWorks(e)} by trigger={!BendyVR.Patches.InteractionSource.IsPhysical(e)}");
                    // Picked up by hand: it shrinks into the inventory, and the socket waits for it.
                    foreach (var i in Resources.FindObjectsOfTypeAll<Interactable>())
                    {
                        if (!((Component)i).gameObject.scene.IsValid() || !((Component)i).name.StartsWith("Prop_InkMaker_Pipe") || !((Component)i).name.Contains("Clone")) continue;
                        Log($"  {i.name}: {VRRegularInteractables.DebugKind(i)} collected={VRRegularInteractables.DebugCollect(i)} game has it: pieces {a.m_PipePuzzlePieces}");
                    }
                    yield return Wait(1f);
                    foreach (var e in new[] { a.m_PipeBasicEmpty, a.m_PipeCornerEmpty, a.m_PipeThreeWayEmpty })
                        if (e != null) Log($"  socket {e.name}: a slot now={VRItemDock.IsSlot(e)} trigger works={VRItemDock.TriggerWorks(e)} by trigger={!BendyVR.Patches.InteractionSource.IsPhysical(e)} glow ok");
                    // The trigger on one: the game puts it in, and what was carried for it is used up.
                    var basic = a.m_PipeBasicEmpty;
                    try { basic.Interact(); } catch (Exception ex) { Log("trigger " + ex.Message); }
                    yield return Wait(1f);
                    VRItemDock.Update();
                    yield return Wait(0.5f);
                    VRItemDock.Update();
                    Log($"  after the trigger on {basic?.name}: pieces {a.m_PipePuzzlePieces}, placed shown={a.m_PipeBasicObject.activeSelf}, still a slot={VRItemDock.IsSlot(basic)}; {VRItemDock.DebugGroups()}");
                }
                break;
            }
            Log("== done");
            yield return Wait(1f);
            Application.Quit();
        }

        /// <summary>Round 114: chapter 5's toolboxes and little Borises; the seeing tool put away; the vault's box.</summary>
        private static IEnumerator Round114()
        {
            Application.runInBackground = true;
            yield return LoadTestChapter("CH5");
            yield return Wait(8f);
            for (int s = 0; s < SceneManager.sceneCount; s++) VRLaterChapters.OnSceneLoaded(SceneManager.GetSceneAt(s));
            var borises = new List<Transform>();
            var boxes = new List<Transform>();
            foreach (var t in Resources.FindObjectsOfTypeAll<Transform>())
            {
                if (!t.gameObject.scene.IsValid()) continue;
                string n = t.name.ToLowerInvariant();
                if (n.Contains("boris")) borises.Add(t);
                if (n.Contains("toolbox") || n.Contains("tool_box")) boxes.Add(t);
            }
            foreach (var b in borises) Log($"boris {PathOf(b)} at {V(b.position)} active={b.gameObject.activeInHierarchy} parts={Parts(b)}");
            foreach (var b in boxes)
            {
                float near = float.MaxValue; Transform which = null;
                foreach (var x in borises) { float d = (x.position - b.position).magnitude; if (d < near) { near = d; which = x; } }
                if (near > 6f) continue;
                Describe($"toolbox {near:F1} from {(which != null ? which.name : "-")}", b);
                Log($"   a loose prop={VRRegularInteractables.IsRegistered(b)}");
                foreach (var i in b.GetComponentsInChildren<Interactable>(true)) Log($"   {i.name}: lid={VRHingedLids.IsLid(i)} {VRRegularInteractables.DebugKind(i)}");
                foreach (var tr in b.GetComponentsInChildren<InteractableTrunk>(true)) Log($"   grip: {VRHingedLids.DebugGrip(tr)}; doll at {V(which.position)}");
                if (which != null)
                {
                    Describe("   its boris", which);
                    foreach (var i in which.GetComponentsInChildren<Interactable>(true)) Log($"   {i.name}: {VRRegularInteractables.DebugKind(i)}");
                }
            }

            var player = GameManager.Instance.Player;
            try { player.AllowSeeingTool(true); player.EnableSeeingTool(true); } catch (Exception e) { Log("allow " + e.Message); }
            var tool = player.m_SeeingTool;
            if (tool != null)
            {
                foreach (var c in tool.GetComponentsInChildren<Collider>(true)) Log($"tool collider {c.name} {c.GetIl2CppType().Name} enabled={c.enabled} trigger={c.isTrigger} layer={c.gameObject.layer} active={c.gameObject.activeInHierarchy}");
                for (float until = Time.unscaledTime + 0.2f; Time.unscaledTime < until;) { VRSeeingTool.Update(); yield return null; }
                VRSeeingTool.DebugTake(Hand.Left);
                for (float until = Time.unscaledTime + 0.5f; Time.unscaledTime < until;) { VRSeeingTool.Update(); yield return null; }
                int on = 0; foreach (var c in tool.GetComponentsInChildren<Collider>(true)) if (c.enabled) on++;
                Log($"held: {on} colliders on");
                VRSeeingTool.DebugThrow(Vector3.zero);
                for (float until = Time.unscaledTime + 3f; Time.unscaledTime < until;) { VRSeeingTool.Update(); yield return null; }
                on = 0; foreach (var c in tool.GetComponentsInChildren<Collider>(true)) if (c.enabled) on++;
                Log($"put away ({VRSeeingTool.DebugState}): {on} colliders on (want 0)");
            }
            foreach (var v in Resources.FindObjectsOfTypeAll<CH5Vault>())
                if (((Component)v).gameObject.scene.IsValid() && v.m_Box != null)
                    Log($"vault box: tapped={VRTouchables.IsTouchable(v.m_Box.m_Interactable)} lid={VRHingedLids.IsLid(v.m_Box.m_Interactable)} (want False) by trigger={!BendyVR.Patches.InteractionSource.IsPhysical(v.m_Box.m_Interactable)} (want False)");
            Log("== done");
            yield return Wait(1f);
            Application.Quit();
        }

        /// <summary>Round 115: what draws skinned (the ink figures), the end reel, the toolbox, the run speed, the tool's rod.</summary>
        private static IEnumerator Round115()
        {
            Application.runInBackground = true;
            yield return LoadTestChapter("CH5");
            yield return Wait(8f);
            for (int s = 0; s < SceneManager.sceneCount; s++) VRLaterChapters.OnSceneLoaded(SceneManager.GetSceneAt(s));
            // Skinned figures, grouped by model.
            var groups = new Dictionary<string, List<SkinnedMeshRenderer>>();
            foreach (var r in Resources.FindObjectsOfTypeAll<SkinnedMeshRenderer>())
            {
                if (!r.gameObject.scene.IsValid() || r.sharedMesh == null) continue;
                string key = r.sharedMesh.name + " | " + (r.sharedMaterial != null ? r.sharedMaterial.name + " / " + r.sharedMaterial.shader.name : "-");
                if (!groups.TryGetValue(key, out var list)) groups[key] = list = new List<SkinnedMeshRenderer>();
                list.Add(r);
            }
            foreach (var kv in groups)
            {
                var r = kv.Value[0];
                int on = 0; foreach (var x in kv.Value) if (x.gameObject.activeInHierarchy && x.enabled) on++;
                var anim = r.GetComponentInParent<Animator>();
                Log($"skinned x{kv.Value.Count} ({on} on) {kv.Key}: verts {r.sharedMesh.vertexCount}, bones {r.bones.Length}, quality {r.quality}, offscreen {r.updateWhenOffscreen}, shadows {r.shadowCastingMode}, mats {r.sharedMaterials.Length}, animator {(anim != null ? anim.cullingMode.ToString() + " ctrl=" + (anim.runtimeAnimatorController != null ? anim.runtimeAnimatorController.name : "-") : "none")}, at {PathOf(r.transform)}");
            }
            var gm = GameManager.Instance;
            VRLaterChapters.KeepRunSpeed();
            Log($"chapter {gm.CurrentChapter.m_Chapter}: run {gm.Player.m_RunSpeed:F2} origin {gm.Player.m_OriginRunSpeed:F2} walk {gm.Player.m_MoveSpeed:F2}");
            foreach (var st in Resources.FindObjectsOfTypeAll<CH5ReelStation>())
                if (((Component)st).gameObject.scene.IsValid())
                    Log($"reel station: dock target={VRItemDock.IsTarget(st.m_EmptyReel)} slot now={VRItemDock.IsSlot(st.m_EmptyReel)} grip-operated={VRLaterChapters.IsGripOperated(st.m_EmptyReel)} (want False) empty reel active={st.m_EmptyReel.Active}/{((Component)st.m_EmptyReel).gameObject.activeInHierarchy}; {VRItemDock.DebugGroups()}");
            foreach (var tr in Resources.FindObjectsOfTypeAll<InteractableTrunk>())
            {
                if (!((Component)tr).gameObject.scene.IsValid() || ((Component)tr).name != "Prop_Toolbox_NoHighlight") continue;
                var lid = tr.m_Lid.GetComponentInChildren<MeshRenderer>();
                Log($"toolbox {VRHingedLids.DebugGrip(tr)}; lid centre: {VRHingedLids.DebugTouch(tr, lid.bounds.center)}; doll: {VRHingedLids.DebugTouch(tr, new Vector3(-115.724f, -94.99f, -267.615f))}; lid box corner: {VRHingedLids.DebugTouch(tr, lid.bounds.max)}");
            }
            var player = gm.Player;
            try { player.AllowSeeingTool(true); player.EnableSeeingTool(true); } catch { }
            VRSeeingTool.DebugTake(Hand.Left);
            for (float until = Time.unscaledTime + 0.5f; Time.unscaledTime < until;) { VRSeeingTool.Update(); yield return null; }
            var tool = player.m_SeeingTool;
            var tb = new Bounds(); bool any = false;
            foreach (var r in tool.GetComponentsInChildren<Renderer>()) if (r.enabled) { if (!any) { tb = r.bounds; any = true; } else tb.Encapsulate(r.bounds); }
            int cols = 0; foreach (var c in tool.GetComponentsInChildren<Collider>(true)) if (c.enabled) cols++;
            if (VRSeeingTool.HeldShape(out var a, out var b, out var rad))
                Log($"tool drawn {tb.center:F2} size {tb.size:F2}; rod {a:F2} to {b:F2} radius {rad:F2}; both ends inside the drawing={tb.Contains(a) && tb.Contains(b)}; game colliders on {cols} (want 0); rod shape {(GameObject.Find("BendyVR_SeeingToolSolid") != null ? "there, layer " + GameObject.Find("BendyVR_SeeingToolSolid").layer : "missing")}");
            Log("== done");
            yield return Wait(1f);
            Application.Quit();
        }

        /// <summary>Round 116: settings written in game go to the VR file; the ink figures drawn from a fixed pose.</summary>
        private static IEnumerator Round116()
        {
            Application.runInBackground = true;
            PlayerPrefs.SetInt("QUALITY", 0);
            PlayerPrefs.SetString("BENDYVR_TEST", "written in VR");
            PlayerPrefs.Save();
            Log($"after writing: QUALITY reads {PlayerPrefs.GetInt("QUALITY", -1)} (want 0), test key '{PlayerPrefs.GetString("BENDYVR_TEST", "-")}', has it={PlayerPrefs.HasKey("BENDYVR_TEST")}, CROSSHAIR reads {PlayerPrefs.GetInt("CROSSHAIR", -1)} (want 0)");
            yield return LoadTestChapter("CH5");
            yield return Wait(8f);
            var gm = GameManager.Instance;
            var cam = gm.GameCamera.Camera;
            var rt = new RenderTexture(500, 700, 24); rt.Create();
            var proj = EyeProjection(-0.5f, 0.5f, -0.7f, 0.7f, 0.05f, 200f);
            SkinnedMeshRenderer one = null; int all = 0, on = 0;
            foreach (var r in Resources.FindObjectsOfTypeAll<SkinnedMeshRenderer>())
                if (r.gameObject.scene.IsValid() && r.sharedMesh != null && r.sharedMesh.name.StartsWith("LostOne_Mesh")) { all++; if (r.enabled) on++; if (one == null && r.gameObject.activeInHierarchy) one = r; }
            Log($"lost ones: {all}, {on} skinned now");
            if (one != null)
            {
                var c = one.bounds.center;
                var from = c + one.transform.root.forward * 0f + new Vector3(0f, 0.3f, 0f) + (Camera.main != null ? Vector3.zero : Vector3.zero);
                // From in front of the figure (its body faces along its root's forward or back: try both, keep the brighter).
                var face = one.transform.parent != null ? one.transform.parent.forward : one.transform.forward;
                from = c + face * 6f;
                var dirs = new[] { one.transform.forward, -one.transform.forward, one.transform.right, -one.transform.right };
                for (int k = 0; k < 4; k++) { var f = c + dirs[k] * 2.2f; DrawEye(cam, gm.GameCamera.WeaponCamera, rt, f, Quaternion.LookRotation(c - f), proj); SaveRt(rt, "lostone_skinned" + k); }
                var skinnedBounds = one.bounds;
                float t0 = Time.realtimeSinceStartup;
                int n = 0;
                for (int s = 0; s < SceneManager.sceneCount; s++) n += VRPerformance.OnSceneLoaded(SceneManager.GetSceneAt(s));
                Log($"optimised {n} in {(Time.realtimeSinceStartup - t0) * 1000f:F0} ms; skinned still on: {CountOn()}");
                yield return null;
                for (int k = 0; k < 4; k++) { var f = c + dirs[k] * 2.2f; DrawEye(cam, gm.GameCamera.WeaponCamera, rt, f, Quaternion.LookRotation(c - f), proj); SaveRt(rt, "lostone_posed" + k); }
                var posed = one.transform.Find("BendyVR_Posed");
                Log($"skinned bounds {skinnedBounds.center:F2} {skinnedBounds.size:F2}; posed {(posed != null ? posed.GetComponent<MeshRenderer>().bounds.center.ToString("F2") + " " + posed.GetComponent<MeshRenderer>().bounds.size.ToString("F2") : "none")}");
                foreach (var r in Resources.FindObjectsOfTypeAll<SkinnedMeshRenderer>())
                    if (r.gameObject.scene.IsValid() && r.sharedMesh != null && r.sharedMesh.name.StartsWith("LostOne_Mesh") && r.enabled) Log("  still skinned: " + PathOf(r.transform));
            }
            Log("== done");
            yield return Wait(1f);
            Application.Quit();

            int CountOn()
            {
                int k = 0;
                foreach (var r in Resources.FindObjectsOfTypeAll<SkinnedMeshRenderer>())
                    if (r.gameObject.scene.IsValid() && r.sharedMesh != null && r.sharedMesh.name.StartsWith("LostOne_Mesh") && r.enabled) k++;
                return k;
            }
        }

        /// <summary>Round 117: chapter 5's controllers and slot 3's progress; the credits video; the real-world house's props.</summary>
        private static IEnumerator Round117()
        {
            Application.runInBackground = true;
            yield return LoadTestChapter("CH5");
            yield return Wait(8f);
            var gm = GameManager.Instance;
            var save = gm.GameData.CurrentSaveFile;
            var d = save != null ? save.CH5Data : null;
            Log($"slot {save?.ID}: chapter {save?.CurrentChapter}, CH5 data {(d != null ? "has=" + d.HasSaveData + " at " + d.PlayerPosition?.X + "," + d.PlayerPosition?.Y + "," + d.PlayerPosition?.Z : "none")}");
            if (d != null) foreach (var (n, o) in new[] { ("Safehouse", d.SafehouseObjective), ("Caves", d.CavesObjective), ("Dock", d.DockObjective), ("Tunnels", d.TunnelsObjective), ("LostHarbour", d.LostHarbourObjective), ("Administration", d.AdministrationObjective), ("Vault", d.VaultObjective), ("GiantInkMachine", d.GiantInkMachineObjective), ("ThroneRoom", d.ThroneRoomObjective), ("BendyArena", d.BendyArenaObjective) })
                Log($"  objective {n}: started {o?.IsStarted} complete {o?.IsComplete}");
            var ch = gm.CurrentChapter;
            for (int i = 0; i < ch.m_Controllers.Length; i++)
            {
                var c = ch.m_Controllers[i];
                Log($"  controller {i}: {(c != null ? c.name + " (" + c.GetIl2CppType().Name + ") complete=" + c.IsComplete + " active=" + c.m_IsActive : "-")}{(i == ch.m_CurrentController ? "  <- current" : "")}");
            }
            Log($"player at {V(((Component)gm.Player).transform.position)}");
            foreach (var v in Resources.FindObjectsOfTypeAll<UnityEngine.Video.VideoPlayer>())
            {
                if (!v.gameObject.scene.IsValid()) continue;
                Log($"video {PathOf(v.transform)} mode {v.renderMode} camera {(v.targetCamera != null ? v.targetCamera.name : "-")} texture {(v.targetTexture != null ? v.targetTexture.name + " " + v.targetTexture.width + "x" + v.targetTexture.height : "-")} renderer {(v.targetMaterialRenderer != null ? PathOf(v.targetMaterialRenderer.transform) : "-")} alpha {v.targetCameraAlpha} clip {(v.clip != null ? v.clip.name : v.url)} active={v.gameObject.activeInHierarchy}");
                foreach (var ri in Resources.FindObjectsOfTypeAll<UnityEngine.UI.RawImage>())
                    if (ri.gameObject.scene.IsValid() && v.targetTexture != null && ri.texture != null && ri.texture.Pointer == v.targetTexture.Pointer)
                        Log($"   shown by {PathOf(ri.transform)} canvas {ri.canvas?.renderMode}");
            }
            foreach (var c in Resources.FindObjectsOfTypeAll<CH5ClosingSequenceController>())
            {
                if (!((Component)c).gameObject.scene.IsValid()) continue;
                var t = ((Component)c).transform;
                while (t.parent != null && t.parent.name != "[SECTIONS]") t = t.parent;
                Log($"closing sequence in section {PathOf(t)} at {V(((Component)c).transform.position)}");
                var names = new Dictionary<string, int>();
                foreach (var r in t.GetComponentsInChildren<MeshRenderer>(true))
                {
                    var b = r.bounds.size;
                    if (Mathf.Max(b.x, Mathf.Max(b.y, b.z)) > 3f) continue; // room-sized pieces are not props
                    string k = r.name + " static=" + r.isPartOfStaticBatch + " col=" + (r.GetComponent<Collider>() != null) + " size " + b.ToString("F1") + " grab=" + VRRegularInteractables.IsRegistered(r.transform);
                    names[k] = names.TryGetValue(k, out var n) ? n + 1 : 1;
                }
                foreach (var kv in names) Log($"  prop x{kv.Value} {kv.Key}");
            }
            foreach (var cr in Resources.FindObjectsOfTypeAll<CH5TheEndCredits>())
                if (((Component)cr).gameObject.scene.IsValid()) Log($"credits at {PathOf(((Component)cr).transform)} {V(((Component)cr).transform.position)}");
            Log("== done");
            yield return Wait(1f);
            Application.Quit();
        }

        /// <summary>Round 118: the game's scenes; the credits scene, its video, and frames of it over time.</summary>
        private static IEnumerator Round118()
        {
            Application.runInBackground = true;
            yield return Wait(30f);
            UseTestSlot();
            int n = SceneManager.sceneCountInBuildSettings;
            for (int i = 0; i < n; i++) Log($"scene {i}: {SceneUtility.GetScenePathByBuildIndex(i)}");
            string credits = null;
            for (int i = 0; i < n; i++) { var p = SceneUtility.GetScenePathByBuildIndex(i); if (p.ToLowerInvariant().Contains("credit") || p.ToLowerInvariant().Contains("end")) Log("  candidate " + p); if (p.ToLowerInvariant().Contains("credit")) credits = System.IO.Path.GetFileNameWithoutExtension(p); }
            credits = "TheEnd";
            SceneManager.LoadSceneAsync(credits, LoadSceneMode.Additive);
            yield return Wait(8f);
            var scene = SceneManager.GetSceneByName(credits);
            foreach (var root in scene.GetRootGameObjects())
                foreach (var t in root.GetComponentsInChildren<Transform>(true)) Log($"  {PathOf(t)} {Parts(t)} active={t.gameObject.activeInHierarchy} at {V(t.position)}");
            UnityEngine.Video.VideoPlayer v = null;
            foreach (var root in scene.GetRootGameObjects()) { v = root.GetComponentInChildren<UnityEngine.Video.VideoPlayer>(true); if (v != null) break; }
            if (v != null)
            {
                Log($"credits video: mode {v.renderMode} camera {(v.targetCamera != null ? PathOf(v.targetCamera.transform) : "-")} clip {(v.clip != null ? v.clip.name + " " + v.clip.length.ToString("F1") + " s " + v.clip.width + "x" + v.clip.height : v.url)} aspect {v.aspectRatio} playing={v.isPlaying} audio {v.audioOutputMode}");
                var rt = new RenderTexture(480, 270, 0); rt.Create();
                v.renderMode = UnityEngine.Video.VideoRenderMode.RenderTexture;
                v.targetTexture = rt;
                v.gameObject.SetActive(true);
                v.Play();
                yield return Wait(2f);
                double len = v.clip != null ? v.clip.length : 120;
                for (double t = len - 40; t < len; t += 2)
                {
                    v.time = t;
                    yield return Wait(0.8f);
                    SaveRt(rt, "credits_" + ((int)t).ToString("D3"));
                }
            }
            SceneManager.LoadSceneAsync("Apartment", LoadSceneMode.Additive);
            yield return Wait(15f);
            var apt = SceneManager.GetSceneByName("Apartment");
            var names = new Dictionary<string, int>();
            foreach (var root in apt.GetRootGameObjects())
                foreach (var r in root.GetComponentsInChildren<MeshRenderer>(true))
                {
                    var b = r.bounds.size;
                    if (Mathf.Max(b.x, Mathf.Max(b.y, b.z)) > 2.5f) continue;
                    var mf = r.GetComponent<MeshFilter>();
                    string k = $"{PathOf(r.transform)} mesh={(mf != null && mf.sharedMesh != null ? mf.sharedMesh.name : "-")} static={r.isPartOfStaticBatch} col={(r.GetComponentInParent<Collider>() != null)} body={(r.GetComponentInParent<Rigidbody>() != null)} size {b:F2} at {V(r.bounds.center)}";
                    names[k] = 1;
                }
            foreach (var k in names.Keys) Log("  apt " + k);
            foreach (var root in apt.GetRootGameObjects()) Log($"apt root {root.name} {Parts(root.transform)}");
            Log("== done");
            yield return Wait(1f);
            Application.Quit();
        }

        /// <summary>Round 119: the game's own credits, start to end: what is loaded, the video, the scrolling credits' timeline.</summary>
        private static IEnumerator Round119()
        {
            Application.runInBackground = true;
            yield return LoadTestChapter("CH1");
            yield return Wait(4f);
            float start = Time.realtimeSinceStartup;
            try { GameManager.Instance.ShowCredits(); Log("credits asked for"); } catch (Exception e) { Log("ShowCredits " + e.Message); }
            string last = "";
            while (Time.realtimeSinceStartup - start < 420f)
            {
                yield return Wait(0.5f);
                var sb = new StringBuilder();
                try
                {
                    for (int s = 0; s < SceneManager.sceneCount; s++) sb.Append(SceneManager.GetSceneAt(s).name).Append(' ');
                    foreach (var v in Resources.FindObjectsOfTypeAll<UnityEngine.Video.VideoPlayer>())
                        if (v.gameObject.scene.IsValid() && v.isPlaying) sb.Append($"| video {v.name} {v.renderMode} t={v.time:F0} ");
                    foreach (var c in Resources.FindObjectsOfTypeAll<CreditsScreenController>())
                    {
                        if (!((Component)c).gameObject.scene.IsValid() && !((Component)c).gameObject.activeInHierarchy) continue;
                        var canvas = ((Component)c).GetComponentInParent<Canvas>();
                        sb.Append($"| credits on={((Component)c).gameObject.activeInHierarchy} canvas {(canvas != null ? canvas.renderMode + " " + canvas.name : "-")} scroll {(c.m_ScrollView != null ? c.m_ScrollView.verticalNormalizedPosition.ToString("F3") : "-")} alpha {(c.m_CreditsCanvasGroup != null ? c.m_CreditsCanvasGroup.alpha.ToString("F2") : "-")} face {(c.m_BendyFace != null ? c.m_BendyFace.gameObject.activeInHierarchy + " scale " + c.m_BendyFace.localScale.x.ToString("F2") : "-")} unlock {(c.m_UnlockCanvasGroup != null ? c.m_UnlockCanvasGroup.alpha.ToString("F2") : "-")} black {(c.m_BlackOutImage != null ? c.m_BlackOutImage.color.a.ToString("F2") : "-")}");
                    }
                }
                catch (Exception e) { sb.Append("err " + e.Message); }
                string now = sb.ToString();
                if (now != last) Log($"{Time.realtimeSinceStartup - start:F1} s: {now}");
                last = now;
            }
            Log("== done");
            yield return Wait(1f);
            Application.Quit();
        }

        /// <summary>
        /// Round 120: slot 3 saved just before chapter 5's final Bendy fight (every section before it done, the arena
        /// started), then loaded again to check where it puts you. Also the apartment's props and the credits screen.
        /// </summary>
        private static IEnumerator Round120()
        {
            Application.runInBackground = true;
            yield return LoadTestChapter("CH5");
            yield return Wait(8f);
            var gm = GameManager.Instance;
            var save = gm.GameData.CurrentSaveFile;
            Log($"saving into slot {save.ID + 1}");
            var d = save.CH5Data;
            if (d == null) { d = new CH5DataVO(); save.CH5Data = d; }
            ObjectiveSaveDataVO Done(ObjectiveSaveDataVO o, bool complete) { o ??= new ObjectiveSaveDataVO(); o.IsStarted = true; o.IsComplete = complete; return o; }
            d.SafehouseObjective = Done(d.SafehouseObjective, true);
            d.CavesObjective = Done(d.CavesObjective, true);
            d.DockObjective = Done(d.DockObjective, true);
            d.TunnelsObjective = Done(d.TunnelsObjective, true);
            d.LostHarbourObjective = Done(d.LostHarbourObjective, true);
            d.AdministrationObjective = Done(d.AdministrationObjective, true);
            d.VaultObjective = Done(d.VaultObjective, true);
            d.GiantInkMachineObjective = Done(d.GiantInkMachineObjective, true);
            d.ThroneRoomObjective = Done(d.ThroneRoomObjective, true);
            d.BendyArenaObjective = Done(d.BendyArenaObjective, false);
            d.PipePuzzleBasic = Done(d.PipePuzzleBasic, true);
            d.PipePuzzleCorner = Done(d.PipePuzzleCorner, true);
            d.PipePuzzleThreeWay = Done(d.PipePuzzleThreeWay, true);
            save.CurrentChapter = 5;
            foreach (var tr in Resources.FindObjectsOfTypeAll<CH5ThroneRoom>())
                Log($"throne room {PathOf(((Component)tr).transform)} scene={((Component)tr).gameObject.scene.IsValid()} end {(tr.m_PlayerEndLocation != null ? V(tr.m_PlayerEndLocation.position) : "-")} camera end {(tr.m_CameraEndLocation != null ? V(tr.m_CameraEndLocation.position) : "-")} look {(tr.m_LookLocation != null ? V(tr.m_LookLocation.position) : "-")}");
            foreach (var ar in Resources.FindObjectsOfTypeAll<CH5BendyArena>())
            {
                if (!((Component)ar).gameObject.scene.IsValid()) continue;
                Log($"arena maze exit {(ar.m_MazeExitTrigger != null ? V(((Component)ar.m_MazeExitTrigger).transform.position) : "-")} pillar door {(ar.m_PillarRoomEntranceDoor != null ? V(((Component)ar.m_PillarRoomEntranceDoor).transform.position) : "-")}");
                if (ar.m_HallwayDoors != null) for (int i = 0; i < ar.m_HallwayDoors.Length; i++) Log($"  hallway door {i} {V(((Component)ar.m_HallwayDoors[i]).transform.position)}");
                if (ar.m_HallwayLevers != null) for (int i = 0; i < ar.m_HallwayLevers.Length; i++) Log($"  hallway lever {i} {V(((Component)ar.m_HallwayLevers[i]).transform.position)}");
            }
            foreach (var sp in Resources.FindObjectsOfTypeAll<PlayerSpawnNode>())
                if (((Component)sp).gameObject.scene.IsValid()) Log($"spawn node {PathOf(((Component)sp).transform)} {V(((Component)sp).transform.position)}");
            // Where the throne room's reveal leaves you: the start of the final fight.
            Transform end = null; // the game's own respawn point at the start of the final section
            foreach (var sp in Resources.FindObjectsOfTypeAll<PlayerSpawnNode>())
                if (((Component)sp).gameObject.scene.IsValid() && ((Component)sp).name == "PlayerSpawner_BendyHallway") end = ((Component)sp).transform;
            var pt = end != null ? end : ((Component)gm.Player).transform;
            Log($"the throne room leaves you at {V(pt.position)} facing {pt.eulerAngles.y:F0} ({(end != null ? "its end spot" : "no end spot found")})");
            // The game saves wherever the player really stands: put them there first.
            var body = ((Component)gm.Player).transform;
            var cc = body.GetComponent<CharacterController>();
            if (cc != null) cc.enabled = false;
            body.SetPositionAndRotation(pt.position + Vector3.up * 0.1f, Quaternion.Euler(0f, pt.eulerAngles.y, 0f));
            if (cc != null) cc.enabled = true;
            yield return Wait(2f);
            Log($"player moved to {V(body.position)}");
            d.PlayerPosition = new Vector3DataVO(pt.position);
            d.PlayerRotation = new Vector3DataVO(pt.eulerAngles);
            d.HasSaveData = true;
            try { gm.GameDataManager.Save(false, false); Log("saved"); } catch (Exception e) { Log("save " + e.Message); }
            yield return Wait(4f);

            // Checked in a run of its own ("round121"): loading the chapter here would save over this first.
            Log("== done");
            yield return Wait(1f);
            Application.Quit();
        }

        /// <summary>Round 121: slot 3 loaded as the game's Load does it (its chapter's scene with its save): where it puts you.</summary>
        private static IEnumerator Round121()
        {
            Application.runInBackground = true;
            yield return Wait(32f);
            UseTestSlot();
            var save = GameManager.Instance.GameData.CurrentSaveFile;
            var d = save.CH5Data;
            Log($"slot 3: chapter {save.CurrentChapter}, CH5 saved spot {(d != null && d.PlayerPosition != null ? d.PlayerPosition.X.ToString("F1") + "," + d.PlayerPosition.Y.ToString("F1") + "," + d.PlayerPosition.Z.ToString("F1") : "-")} has data {d?.HasSaveData}, arena started {d?.BendyArenaObjective?.IsStarted}");
            SceneManager.LoadSceneAsync("CH5", LoadSceneMode.Single);
            for (float until = Time.realtimeSinceStartup + 150f; Time.realtimeSinceStartup < until;)
            {
                bool ready = false;
                try { var g = GameManager.Instance; ready = g != null && g.Player != null && g.CurrentChapter != null; } catch { }
                if (ready) break;
                yield return Wait(1f);
            }
            yield return Wait(20f);
            var gm = GameManager.Instance;
            var ch = gm.CurrentChapter;
            for (int i = 8; i < ch.m_Controllers.Length; i++)
            {
                try { var c = ch.m_Controllers[i]; Log($"  controller {i}: {c.name} complete={c.IsComplete} active={c.m_IsActive}{(i == ch.m_CurrentController ? "  <- current" : "")}"); }
                catch { Log($"  controller {i}: gone"); }
            }
            Log($"loaded: you are at {V(((Component)gm.Player).transform.position)}");
            Log("== done");
            yield return Wait(1f);
            Application.Quit();
        }

        /// <summary>Round 122: what each of the mod's per-frame parts costs in chapter 5; the apartment's props; the credits screen.</summary>
        private static IEnumerator Round122()
        {
            Application.runInBackground = true;
            // Slot 3 as saved before the final fight, loaded as the game's Load does: the arena and its ink figures.
            yield return Wait(32f);
            UseTestSlot();
            SceneManager.LoadSceneAsync("CH5", LoadSceneMode.Single);
            for (float until = Time.realtimeSinceStartup + 150f; Time.realtimeSinceStartup < until;)
            {
                bool ready = false;
                try { var g = GameManager.Instance; ready = g != null && g.Player != null && g.CurrentChapter != null; } catch { }
                if (ready) break;
                yield return Wait(1f);
            }
            yield return Wait(20f);
            for (int s = 0; s < SceneManager.sceneCount; s++) { var sc = SceneManager.GetSceneAt(s); VRRegularInteractables.RegisterSceneProps(sc); VRLaterChapters.OnSceneLoaded(sc); VRPerformance.OnSceneLoaded(sc); }
            var parts = new (string, Action)[]
            {
                ("hands", VRHands.UpdateHands), ("objectives", VRObjectives.Update), ("ui", VRUI.UpdatePanelAndLaser),
                ("weapon", VRWeapon.Update), ("seeing tool", VRSeeingTool.Update), ("flashlight", VRFlashlight.Update),
                ("valves", VRValves.UpdateGrab), ("item dock", VRItemDock.Update), ("levers", VRLevers.Update), ("boat", VRBoat.Update),
                ("slides", VRSlides.Update), ("later chapters", VRLaterChapters.Update), ("carnival", VRCarnival.Update),
                ("ink maker", VRInkMaker.Update), ("doors", VRDoors.Update), ("darts", VRDarts.Update), ("touchables", VRTouchables.Update),
                ("ch3 tasks", VRChapter3Tasks.Update), ("guns", VRGuns.Update), ("gun mag", VRGunMag.Update), ("triggers", VRTriggers.Update),
                ("lids", VRHingedLids.Update), ("closets", VRClosets.Update), ("ch3", VRChapter3.Update), ("props", VRRegularInteractables.Update),
                ("buttons", VRPhysicalButtons.Update), ("ui panels", VRUI.RenderPanels),
            };
            var total = new double[parts.Length];
            var sw = new System.Diagnostics.Stopwatch();
            int frames = 0;
            for (float until = Time.realtimeSinceStartup + 8f; Time.realtimeSinceStartup < until; frames++)
            {
                for (int i = 0; i < parts.Length; i++)
                {
                    sw.Restart();
                    try { parts[i].Item2(); } catch { }
                    total[i] += sw.Elapsed.TotalMilliseconds;
                }
                yield return null;
            }
            var order = new List<int>(); for (int i = 0; i < parts.Length; i++) order.Add(i);
            order.Sort((a, b) => total[b].CompareTo(total[a]));
            double sum = 0; foreach (var t in total) sum += t;
            Log($"per frame over {frames} frames: all parts {sum / frames:F3} ms");
            foreach (var i in order) Log($"  {parts[i].Item1}: {total[i] / frames:F3} ms");

            // The apartment's props.
            SceneManager.LoadSceneAsync("Apartment", LoadSceneMode.Additive);
            yield return Wait(15f);
            var apt = SceneManager.GetSceneByName("Apartment");
            VRRegularInteractables.RegisterSceneProps(apt);
            int n = 0;
            foreach (var root in apt.GetRootGameObjects())
                foreach (var t in root.GetComponentsInChildren<Transform>(true))
                {
                    if (VRRegularInteractables.IsRegistered(t)) { n++; Log($"  grabbable: {t.name} at {V(t.position)}"); }
                    string ln = t.name.ToLowerInvariant();
                    if (ln.Contains("hat") || ln.Contains("fedora") || ln.Contains("coat")) Log($"  hat? {PathOf(t)} {Parts(t)}");
                }
            Log($"apartment grabbables: {n}");
            var d5 = GameManager.Instance.GameData.CurrentSaveFile.CH5Data;
            Log($"slot 3 still: chapter {GameManager.Instance.GameData.CurrentSaveFile.CurrentChapter}, spot {d5?.PlayerPosition?.X:F1},{d5?.PlayerPosition?.Y:F1},{d5?.PlayerPosition?.Z:F1}");
            Log("== done");
            yield return Wait(1f);
            Application.Quit();
        }

        /// <summary>Round 123: the HUD panel's cost with nothing on it; the credits as the headset shows them, and the VR credit.</summary>
        private static IEnumerator Round123()
        {
            Application.runInBackground = true;
            yield return Wait(32f);
            var eye = new GameObject("TestEye").AddComponent<Camera>();
            UnityEngine.Object.DontDestroyOnLoad(eye.gameObject);
            eye.enabled = false;

            try { GameManager.Instance.ShowCredits(); } catch (Exception e) { Log("ShowCredits " + e.Message); }
            float start = Time.realtimeSinceStartup;
            var rt = new RenderTexture(800, 600, 24) { hideFlags = HideFlags.DontUnloadUnusedAsset }; rt.Create();
            var proj = EyeProjection(-1.2f, 1.2f, -0.9f, 0.9f, 0.05f, 500f);
            bool early = false, text = false, behind = false;
            while (Time.realtimeSinceStartup - start < 125f)
            {
                VRUI.ConvertAllCanvases();
                VRUI.RenderPanels();
                VRCredits.Update();
                float t = Time.realtimeSinceStartup - start;
                Camera cam = eye; // the credits run in an empty scene: the headset draws them with its own camera
                if (cam != null && VRCredits.Active)
                {
                    var head = VRRig.Head != null ? VRRig.Head : eye.transform;
                    if (!early && t > 6f) { early = true; Shot("credits_vr_early", head.position, head.rotation); }
                    if (!behind && t > 8f) { behind = true; Shot("credits_vr_behind", head.position, head.rotation * Quaternion.Euler(0f, 180f, 0f)); }
                    if (!text && t > 114.6f) { text = true; Shot("credits_vr_text", head.position, head.rotation); }
                }
                yield return null;

                void Shot(string name, Vector3 at, Quaternion look)
                {
                    VRCredits.BeforeEyes(cam);
                    try { DrawEye(cam, null, rt, at, look, proj); }
                    finally { VRCredits.AfterEyes(cam); }
                    SaveRt(rt, name);
                }
            }
            Log($"credits on the curved screen: {VRCredits.Active}");
            try { var sf = GameManager.Instance.GameData.CurrentSaveFile; Log($"slot 3 now: chapter {sf.CurrentChapter}, CH5 spot {sf.CH5Data?.PlayerPosition?.X:F1},{sf.CH5Data?.PlayerPosition?.Z:F1}"); } catch { }
            Log("== done");
            yield return Wait(1f);
            Application.Quit();
        }

        /// <summary>Round 124: a door opened by hand, then closed and locked by the game, stays shut.</summary>
        private static IEnumerator Round124()
        {
            Application.runInBackground = true;
            yield return LoadTestChapter("CH1");
            yield return Wait(6f);
            var door = VRDoors.DebugHandOpenedDoor();
            if (door == null) { Log("no door"); }
            else
            {
                Log($"door {PathOf(((Component)door).transform)} opened by hand: {VRDoors.DebugDoorState(door)}");
                try { door.Lock(); door.Close(); } catch (Exception e) { Log("lock/close " + e.Message); }
                yield return Wait(1f);
                Log($"after the game locks and closes it: {VRDoors.DebugDoorState(door)} (want opened by hand=False openable=False)");
                try { door.Unlock(); } catch { }
                yield return null;
                Log($"after the game unlocks it: {VRDoors.DebugDoorState(door)}");
            }
            Log("== done");
            yield return Wait(1f);
            Application.Quit();
        }

        /// <summary>Round 125: chapter 2's chase door, once the game slams it, can't be opened.</summary>
        private static IEnumerator Round125()
        {
            Application.runInBackground = true;
            yield return LoadTestChapter("CH2");
            yield return Wait(6f);
            foreach (var c in Resources.FindObjectsOfTypeAll<CH2BendyChaseController>())
            {
                if (!((Component)c).gameObject.scene.IsValid() || c.m_DoorController == null) continue;
                var door = c.m_DoorController;
                Log($"chase door {PathOf(((Component)door).transform)} before: {VRDoors.DebugDoorState(door)} (want sealed=True)");
                Log($"before, doors near it:{VRDoors.DebugDoorsNear(((Component)door).transform.position, 12f)}");
                try { c.HandleBarricadeTriggerOnEnter(null, null); } catch (Exception e) { Log("barricade " + e.Message); }
                yield return Wait(2f);
                Log($"after the game slams it: {VRDoors.DebugDoorState(door)}");
                yield return Wait(3f);
                Log($"doors near it:{VRDoors.DebugDoorsNear(((Component)door).transform.position, 12f)}");
                Log("its parts: " + Parts(((Component)door).transform) + " | children: " + string.Join(", ", ((Component)door).GetComponentsInChildren<Interactable>(true).Select(i => i.name + "(" + i.GetIl2CppType().Name + ")")));
            }
            Log("== done");
            yield return Wait(1f);
            Application.Quit();
        }

        /// <summary>Round 126: chapter 3's plushies and toy planes: what they are called and whether they can be picked up.</summary>
        private static IEnumerator Round126()
        {
            Application.runInBackground = true;
            yield return LoadTestChapter("CH3");
            yield return Wait(8f);
            for (int s = 0; s < SceneManager.sceneCount; s++) VRRegularInteractables.RegisterSceneProps(SceneManager.GetSceneAt(s));
            var seen = new Dictionary<string, int>();
            foreach (var t in Resources.FindObjectsOfTypeAll<Transform>())
            {
                if (!t.gameObject.scene.IsValid()) continue;
                string n = t.name.ToLowerInvariant();
                if (!(n.Contains("plush") || n.Contains("plane") || n.Contains("doll") || n.Contains("toy"))) continue;
                if (t.GetComponent<Renderer>() == null && t.GetComponentInChildren<Renderer>(true) == null) continue;
                var r = t.GetComponentInChildren<Renderer>(true);
                string parent = t.parent != null ? t.parent.name : "-";
                string key = $"{System.Text.RegularExpressions.Regex.Replace(t.name, @" \(\d+\)$", "")} | parent {parent} | grab={VRRegularInteractables.IsRegistered(t)} interactable={(t.GetComponentInChildren<Interactable>(true) != null)} static={(r != null && r.isPartOfStaticBatch)} size {(r != null ? r.bounds.size.ToString("F1") : "-")}";
                seen[key] = seen.TryGetValue(key, out var c) ? c + 1 : 1;
            }
            foreach (var kv in seen) Log($"x{kv.Value} {kv.Key}");
            Log("== done");
            yield return Wait(1f);
            Application.Quit();
        }

        /// <summary>Round 127: what a squeak toy does when squeaked, and how chapter 3's gears are drawn.</summary>
        private static IEnumerator Round127()
        {
            Application.runInBackground = true;
            foreach (var chapter in new[] { "CH2", "CH3" })
            {
                yield return LoadTestChapter(chapter);
                yield return Wait(6f);
                Log($"== {chapter}");
                var toys = new List<SqueakToy>();
                foreach (var toy in Resources.FindObjectsOfTypeAll<SqueakToy>())
                    if (((Component)toy).gameObject.scene.IsValid()) toys.Add(toy);
                Log($"squeak toys: {toys.Count}");
                foreach (var toy in toys.Take(3))
                {
                    var t = ((Component)toy).transform;
                    var sb = new StringBuilder();
                    foreach (var c in t.GetComponentsInChildren<Component>(true)) sb.Append($"{c.name}:{c.GetIl2CppType().Name} ");
                    Log($"toy {PathOf(t)} active={t.gameObject.activeInHierarchy} scale={t.localScale} {sb}");
                    try { Log($"  clip={(toy.m_SqueakClip != null ? toy.m_SqueakClip.name : "-")} audio={(toy.m_SqueakAudio != null ? ((Component)toy.m_SqueakAudio).name : "-")}"); } catch (Exception e) { Log("  clip " + e.Message); }
                }
                if (toys.Count > 0)
                {
                    for (int mode = 0; mode < 2; mode++)
                    {
                        var toy = toys[Math.Min(mode, toys.Count - 1)];
                        var parts = ((Component)toy).GetComponentsInChildren<Transform>(true);
                        var before = parts.Select(p => (p.localPosition, p.localRotation, p.localScale)).ToArray();
                        try { if (mode == 0) toy.PlaySound(); else toy.OnInteract(); } catch (Exception e) { Log((mode == 0 ? "PlaySound " : "OnInteract ") + e.Message); }
                        try { Log($"  tweens on it: {DG.Tweening.DOTween.TweensByTarget(((Component)toy).transform, false)?.Count}"); } catch (Exception e) { Log("  tweens " + e.Message); }
                        for (float s = 0f; s < 1.6f; s += 0.1f)
                        {
                            var sb = new StringBuilder();
                            for (int k = 0; k < parts.Length; k++)
                            {
                                var p = parts[k];
                                if (p.localPosition != before[k].Item1 || p.localRotation != before[k].Item2 || p.localScale != before[k].Item3)
                                    sb.Append($"[{p.name} pos {p.localPosition.ToString("F3")} rot {p.localEulerAngles.ToString("F1")} scale {p.localScale.ToString("F3")}] ");
                            }
                            Log($"  {(mode == 0 ? "PlaySound" : "OnInteract")} t={s:F1}: {(sb.Length == 0 ? "unchanged" : sb.ToString())}");
                            yield return Wait(0.1f);
                        }
                    }
                }
                if (chapter != "CH3") continue;
                var seen = new HashSet<IntPtr>();
                foreach (var t in Resources.FindObjectsOfTypeAll<Transform>())
                {
                    if (!t.gameObject.scene.IsValid() || !t.name.Contains("Gear")) continue;
                    var mf = t.GetComponent<MeshFilter>();
                    if (mf == null || mf.sharedMesh == null || !seen.Add(mf.sharedMesh.Pointer)) continue;
                    var r = t.GetComponent<MeshRenderer>();
                    var mats = r != null ? string.Join(",", r.sharedMaterials.Select(m => m != null ? m.name + "/" + m.shader.name : "-")) : "-";
                    Log($"gear mesh {mf.sharedMesh.name} on {PathOf(t)} readable={mf.sharedMesh.isReadable} subs={mf.sharedMesh.subMeshCount} tris={mf.sharedMesh.triangles.Length / 3} batched={(r != null && r.isPartOfStaticBatch)} interactable={t.GetComponentInParent<Interactable>() != null} mats {mats}");
                }
            }
            Log("== done");
            yield return Wait(1f);
            Application.Quit();
        }

        /// <summary>Round 128: the gear task's gears have a back; plushies squeak, and Bendy ones squish.</summary>
        private static IEnumerator Round128()
        {
            Application.runInBackground = true;
            yield return LoadTestChapter("CH3");
            yield return Wait(8f);
            for (int s = 0; s < SceneManager.sceneCount; s++) VRRegularInteractables.RegisterSceneProps(SceneManager.GetSceneAt(s));

            Transform gear = null;
            foreach (var p in Resources.FindObjectsOfTypeAll<CH3GearPanel>())
                if (((Component)p).gameObject.scene.IsValid() && p.m_Gear != null) { gear = ((Component)p.m_Gear).transform; VRItemDock.AddDelivery("gears", p.m_Gear); break; }
            if (gear == null) Log("no gear");
            else
            {
                Log($"gear {PathOf(gear)} back faces: {gear.GetComponentsInChildren<Transform>(true).Count(x => x.name == "BendyVR_Back")}");
                Camera cam = null;
                try { cam = GameManager.Instance.GameCamera.Camera; } catch { }
                if (cam != null)
                {
                    var head = VRRig.Head != null ? VRRig.Head : cam.transform;
                    for (var u = gear; u != null; u = u.parent) if (!u.gameObject.activeSelf) u.gameObject.SetActive(true);
                    var r = gear.GetComponentInChildren<MeshRenderer>(true);
                    var thin = r.GetComponent<MeshFilter>().sharedMesh.bounds.size;
                    int axis = thin.x < thin.y ? (thin.x < thin.z ? 0 : 2) : (thin.y < thin.z ? 1 : 2);
                    var normal = r.transform.TransformDirection(axis == 0 ? Vector3.right : axis == 1 ? Vector3.up : Vector3.forward).normalized;
                    gear.position = head.position + head.forward * 4f;
                    var centre = r.bounds.center;
                    var rt = new RenderTexture(600, 600, 24); rt.Create();
                    var proj = EyeProjection(-0.5f, 0.5f, -0.5f, 0.5f, 0.05f, 500f);
                    yield return null;
                    foreach (var side in new[] { 1f, -1f })
                    {
                        var at = centre + normal * side * 3f;
                        DrawEye(cam, null, rt, at, Quaternion.LookRotation(centre - at, Vector3.up), proj);
                        SaveRt(rt, side > 0 ? "gear_side_a" : "gear_side_b");
                    }
                }
            }

            var tried = new HashSet<string>();
            foreach (var t in Resources.FindObjectsOfTypeAll<Transform>())
            {
                if (!t.gameObject.scene.IsValid() || !t.gameObject.activeInHierarchy) continue;
                string kind = t.name.StartsWith("CH3_Alice_Doll") ? "alice" : t.name.StartsWith("Prop_BendyDoll_Basic") ? "bendy" : t.name.StartsWith("BendyDoll_Basic_Squeak") ? "squeak toy" : null;
                if (kind == null || tried.Contains(kind)) continue;
                var before = t.localScale;
                string said = VRRegularInteractables.DebugSqueak(t);
                if (said == "not registered") continue;
                tried.Add(kind);
                Log($"{kind} {t.name}: {said}");
                float least = 1f;
                for (float until = Time.realtimeSinceStartup + 0.4f; Time.realtimeSinceStartup < until;)
                {
                    VRRegularInteractables.Update();
                    least = Mathf.Min(least, t.localScale.x / before.x);
                    yield return null;
                }
                Log($"  smallest {least:F3} of its size, back to {t.localScale.x / before.x:F3}");
            }
            Log("== done");
            yield return Wait(1f);
            Application.Quit();
        }

        /// <summary>Round 129: the save lever rides the machine's save animation; a closet door once grabbed swings; plush squish.</summary>
        private static IEnumerator Round129()
        {
            Application.runInBackground = true;
            yield return LoadTestChapter("CH3");
            yield return Wait(8f);
            for (int s = 0; s < SceneManager.sceneCount; s++) VRRegularInteractables.RegisterSceneProps(SceneManager.GetSceneAt(s));

            SaveStation station = null;
            foreach (var st in Resources.FindObjectsOfTypeAll<SaveStation>())
                if (((Component)st).gameObject.scene.IsValid() && ((Component)st).gameObject.activeInHierarchy) { station = st; break; }
            if (station == null) Log("no save station");
            else
            {
                var root = ((Component)station).transform;
                var lever = root.GetComponentsInChildren<Transform>(true).FirstOrDefault(x => x.name == "BendyVR_SaveLever");
                Log($"station {PathOf(root)} content {(station.m_Content != null ? PathOf(station.m_Content) : "-")} lever {(lever != null ? PathOf(lever) : "none")}");
                var parts = root.GetComponentsInChildren<Transform>(true);
                var before = parts.Select(p => (p.position, p.rotation, p.lossyScale)).ToArray();
                var leverBefore = lever != null ? lever.position : Vector3.zero;
                try { station.OnSave(); } catch (Exception e) { Log("OnSave " + e.Message); }
                var moved = new HashSet<string>();
                float leverMost = 0f;
                for (float until = Time.realtimeSinceStartup + 4f; Time.realtimeSinceStartup < until;)
                {
                    for (int k = 0; k < parts.Length; k++)
                        if (parts[k] != null && ((parts[k].position - before[k].Item1).sqrMagnitude > 1e-6f || Quaternion.Angle(parts[k].rotation, before[k].Item2) > 0.1f || (parts[k].lossyScale - before[k].Item3).sqrMagnitude > 1e-6f))
                            moved.Add(parts[k].name);
                    if (lever != null) leverMost = Mathf.Max(leverMost, (lever.position - leverBefore).magnitude);
                    yield return null;
                }
                Log($"moved during the save animation: {string.Join(", ", moved.Take(25))}");
                Log($"lever moved up to {leverMost:F3} units with it");
            }

            LittleMiracleStationController closet = null;
            foreach (var c in Resources.FindObjectsOfTypeAll<LittleMiracleStationController>())
                if (((Component)c).gameObject.scene.IsValid() && ((Component)c).gameObject.activeInHierarchy && c.m_DoorInteractable != null) { closet = c; break; }
            if (closet == null) Log("no closet");
            else
            {
                VRClosets.Register(closet);
                var door = closet.m_DoorInteractable;
                Log($"closet {PathOf(((Component)closet).transform)} grabbed shut: {VRHingedLids.DebugGrabCloset(door)}");
                var r = closet.m_Door.GetComponentInChildren<MeshRenderer>(true);
                var centre = r.bounds.center;
                Log($"  swung to 30: {VRHingedLids.DebugSwingDoor(door, 30f)}");
                foreach (var dir in new[] { closet.m_Door.right, -closet.m_Door.right, closet.m_Door.forward, -closet.m_Door.forward })
                {
                    centre = r.bounds.center;
                    float a0 = VRHingedLids.DebugAngle(door);
                    VRHingedLids.DebugPushWith(centre - dir * 0.25f * VRRig.WorldScale, 0.3f * VRRig.WorldScale, dir * 3f * VRRig.WorldScale);
                    Log($"  held prop pushed along {dir.ToString("F2")}: angle {a0:F1} -> {VRHingedLids.DebugAngle(door):F1}");
                }
                for (float until = Time.realtimeSinceStartup + 1.5f; Time.realtimeSinceStartup < until;) { VRHingedLids.Update(); yield return null; }
                Log($"  after it swings on: {VRHingedLids.DebugAngle(door):F1}");
            }

            foreach (var t in Resources.FindObjectsOfTypeAll<Transform>())
            {
                if (!t.gameObject.scene.IsValid() || !t.gameObject.activeInHierarchy || !t.name.StartsWith("CH3_Boris_Doll")) continue;
                var before = t.localScale;
                string said = VRRegularInteractables.DebugSqueak(t);
                if (said == "not registered") continue;
                float least = 1f;
                for (float until = Time.realtimeSinceStartup + 0.4f; Time.realtimeSinceStartup < until;) { VRRegularInteractables.Update(); least = Mathf.Min(least, t.localScale.x / before.x); yield return null; }
                Log($"boris {t.name}: {said}, smallest {least:F3}, back to {t.localScale.x / before.x:F3}");
                break;
            }
            Log("== done");
            yield return Wait(1f);
            Application.Quit();
        }

        /// <summary>Round 130: the save lever and fitted valve light with the game's parts; the seeing tool is put away with the weapon.</summary>
        private static IEnumerator Round130()
        {
            Application.runInBackground = true;
            yield return LoadTestChapter("CH3");
            yield return Wait(6f);
            foreach (var st in Resources.FindObjectsOfTypeAll<SaveStation>())
            {
                if (!((Component)st).gameObject.scene.IsValid() || !((Component)st).gameObject.activeInHierarchy) continue;
                VRLevers.AddSaveStation(st);
                try { st.m_Interact.InteractEnter(); } catch (Exception e) { Log("enter " + e.Message); }
                for (int f = 0; f < 10; f++) { GlowMirror.Update(); yield return null; }
                Log($"save station lit: {GlowMirror.DebugState()}");
                try { st.m_Interact.InteractExit(); } catch { }
                for (int f = 0; f < 10; f++) { GlowMirror.Update(); yield return null; }
                Log($"save station unlit: {GlowMirror.DebugState()}");
                break;
            }

            yield return LoadTestChapter("CH4");
            yield return Wait(6f);
            foreach (var acc in Resources.FindObjectsOfTypeAll<CH4AccountingController>())
            {
                if (!((Component)acc).gameObject.scene.IsValid() || acc.m_HatchValve == null) continue;
                Log("valve fitted: " + VRItemDock.DebugFit(acc.m_HatchValve));
                try { acc.m_HatchValve.InteractEnter(); } catch (Exception e) { Log("enter " + e.Message); }
                for (int f = 0; f < 10; f++) { GlowMirror.Update(); yield return null; }
                Log($"valve lit: {GlowMirror.DebugState()}");
                try { acc.m_HatchValve.InteractExit(); } catch { }
                for (int f = 0; f < 10; f++) { GlowMirror.Update(); yield return null; }
                Log($"valve unlit: {GlowMirror.DebugState()}");
                break;
            }

            yield return LoadTestChapter("CH5");
            yield return Wait(8f);
            var player = GameManager.Instance.Player;
            try { player.AllowSeeingTool(true); player.EnableSeeingTool(true); } catch (Exception e) { Log("allow " + e.Message); }
            try
            {
                foreach (var w in Resources.FindObjectsOfTypeAll<MeleeWeapon>())
                    if (((Component)w).gameObject.scene.IsValid() && w.m_Interaction != null)
                    { ((Component)w).gameObject.SetActive(true); w.m_Interaction.SetActive(true); VRWeapon.DebugPickUp(w.m_Interaction); Log($"equipped {((Component)w).name}"); break; }
            }
            catch (Exception e) { Log("equip " + e.Message); }
            string Weapons() { try { return $"weapon={(player.WeaponGameObject != null ? player.WeaponGameObject.name : "none")} put away={(player.InactiveWeapon != null ? player.InactiveWeapon.name : "none")}"; } catch { return "?"; } }
            for (float until = Time.unscaledTime + 2f; Time.unscaledTime < until;) { VRWeapon.Update(); VRSeeingTool.Update(); yield return null; }
            Log($"armed: {Weapons()} tool {VRSeeingTool.DebugState}");
            VRSeeingTool.DebugTake(Hand.Left);
            for (float until = Time.unscaledTime + 1f; Time.unscaledTime < until;) { VRWeapon.Update(); VRSeeingTool.Update(); yield return null; }
            Log($"tool taken: {Weapons()} tool {VRSeeingTool.DebugState} (want Held)");
            try { player.UnEquipWeapon(); } catch (Exception e) { Log("unequip " + e.Message); }
            for (float until = Time.unscaledTime + 1f; Time.unscaledTime < until;) { VRWeapon.Update(); VRSeeingTool.Update(); yield return null; }
            Log($"game put the weapon away: {Weapons()} tool {VRSeeingTool.DebugState} (want Pocket, hidden)");
            try { player.EquipWeapon(); } catch (Exception e) { Log("equip " + e.Message); }
            for (float until = Time.unscaledTime + 1f; Time.unscaledTime < until;) { VRWeapon.Update(); VRSeeingTool.Update(); yield return null; }
            Log($"weapon back: {Weapons()} tool {VRSeeingTool.DebugState} (want Pocket, shown)");
            Log("== done");
            yield return Wait(1f);
            Application.Quit();
        }

        private static string MatFloats(Renderer r)
        {
            var sb = new StringBuilder();
            try
            {
                var m = r.sharedMaterial;
                sb.Append($"{r.name} '{m.name}' {m.shader.name} block={r.HasPropertyBlock()}: ");
                int n = m.shader.GetPropertyCount();
                for (int i = 0; i < n; i++)
                {
                    var type = m.shader.GetPropertyType(i);
                    string name = m.shader.GetPropertyName(i);
                    if (type == UnityEngine.Rendering.ShaderPropertyType.Float || type == UnityEngine.Rendering.ShaderPropertyType.Range) sb.Append($"{name}={m.GetFloat(name):F2} ");
                    else if (type == UnityEngine.Rendering.ShaderPropertyType.Color && name.IndexOf("Highlight", StringComparison.OrdinalIgnoreCase) >= 0) sb.Append($"{name}={m.GetColor(name)} ");
                }
            }
            catch (Exception e) { sb.Append(e.Message); }
            return sb.ToString();
        }

        private static IEnumerator WatchShimmer(string what, Interactable i)
        {
            var rs = GlowMirror.GameParts(i);
            Log($"{what}: shimmering={i.m_IsShimmering} allow={i.m_AllowShimmer} highlight enabled={i.m_EnableHighlight} parts={rs.Count}");
            try { i.SetShimmerActiveState(true); } catch (Exception e) { Log("shimmer " + e.Message); }
            for (int f = 0; f < 4; f++)
            {
                yield return Wait(0.3f);
                GlowMirror.Update();
                if (rs.Count > 0) Log($"  {MatFloats(rs[0])}");
                Log($"  mirror {GlowMirror.DebugState()} shimmering={i.m_IsShimmering}");
            }
        }

        /// <summary>Round 131: how the game's shimmer lights the save station and the hatch valve; the seeing tool and the weapon put away.</summary>
        private static IEnumerator Round131()
        {
            Application.runInBackground = true;
            if (!FlagHas("glowonly"))
            {
            yield return LoadTestChapter("CH1");
            yield return Wait(6f);
            var player = GameManager.Instance.Player;
            try { player.AllowSeeingTool(true); player.EnableSeeingTool(true); } catch (Exception e) { Log("allow " + e.Message); }
            try
            {
                foreach (var w in Resources.FindObjectsOfTypeAll<MeleeWeapon>())
                    if (((Component)w).gameObject.scene.IsValid() && w.m_Interaction != null)
                    { ((Component)w).gameObject.SetActive(true); w.m_Interaction.SetActive(true); VRWeapon.DebugPickUp(w.m_Interaction); Log($"equipped {((Component)w).name}"); break; }
            }
            catch (Exception e) { Log("equip " + e.Message); }
            string Weapons() { try { return $"weapon={(player.WeaponGameObject != null ? player.WeaponGameObject.name : "none")} put away={(player.InactiveWeapon != null ? player.InactiveWeapon.name : "none")}"; } catch { return "?"; } }
            for (float until = Time.unscaledTime + 2f; Time.unscaledTime < until;) { VRWeapon.Update(); VRSeeingTool.Update(); yield return null; }
            Log($"armed: {Weapons()} tool {VRSeeingTool.DebugState}");
            VRSeeingTool.DebugTake(Hand.Left);
            for (float until = Time.unscaledTime + 1f; Time.unscaledTime < until;) { VRWeapon.Update(); VRSeeingTool.Update(); yield return null; }
            Log($"tool taken: {Weapons()} tool {VRSeeingTool.DebugState} (want Held)");
            VRSeeingTool.DebugThrow(Vector3.zero);
            for (float until = Time.unscaledTime + 3f; Time.unscaledTime < until;) { VRWeapon.Update(); VRSeeingTool.Update(); yield return null; }
            Log($"tool back in the pocket: {Weapons()} tool {VRSeeingTool.DebugState}");
            var carried = player.WeaponGameObject;
            try { carried.SetActive(false); } catch (Exception e) { Log("hide " + e.Message); }
            for (float until = Time.unscaledTime + 1f; Time.unscaledTime < until;) { VRWeapon.Update(); VRSeeingTool.Update(); yield return null; }
            Log($"game put the weapon away: {Weapons()} active={carried.activeInHierarchy} tool {VRSeeingTool.DebugState} (want Pocket, hidden)");
            try { carried.SetActive(true); } catch (Exception e) { Log("show " + e.Message); }
            for (float until = Time.unscaledTime + 1f; Time.unscaledTime < until;) { VRWeapon.Update(); VRSeeingTool.Update(); yield return null; }
            Log($"weapon back: {Weapons()} tool {VRSeeingTool.DebugState} (want Pocket, shown)");
            }

            if (!FlagHas("valveonly"))
            {
            yield return LoadTestChapter("CH3");
            yield return Wait(6f);
            foreach (var st in Resources.FindObjectsOfTypeAll<SaveStation>())
            {
                if (!((Component)st).gameObject.scene.IsValid() || !((Component)st).gameObject.activeInHierarchy) continue;
                VRLevers.AddSaveStation(st);
                yield return WatchShimmer("save station", st.m_Interact);
                VRLevers.DebugGlow(st.m_Interact, true);
                for (int f = 0; f < 5; f++) { GlowMirror.Update(); yield return null; }
                Log($"  hand at the lever: {GlowMirror.DebugState()}");
                break;
            }
            }

            yield return LoadTestChapter("CH4");
            yield return Wait(6f);
            foreach (var acc in Resources.FindObjectsOfTypeAll<CH4AccountingController>())
            {
                if (!((Component)acc).gameObject.scene.IsValid() || acc.m_HatchValve == null) continue;
                Log("valve fitted: " + VRItemDock.DebugFit(acc.m_HatchValve));
                yield return WatchShimmer("hatch valve", acc.m_HatchValve);
                break;
            }
            Log("== done");
            yield return Wait(1f);
            Application.Quit();
        }

        /// <summary>
        /// One load case for the bottleneck test: the frame, the two eyes' drawing on the CPU, and what the frame timing
        /// reports for the main thread, the render thread and the GPU.
        /// </summary>
        private static IEnumerator Measure(string what, int width, int height, bool eyes, float seconds = 5f)
        {
            RenderTexture left = null, right = null;
            if (eyes)
            {
                left = new RenderTexture(width, height, 24) { antiAliasing = 2 }; left.Create();
                right = new RenderTexture(width, height, 24) { antiAliasing = 2 }; right.Create();
            }
            Camera cam = null;
            try { cam = GameManager.Instance.GameCamera.Camera; } catch { }
            var sw = new System.Diagnostics.Stopwatch();
            double frameMs = 0, eyeMs = 0, gpuDone = 0;
            int frames = 0, synced = 0;
            var probe = new Texture2D(1, 1, TextureFormat.RGBA32, false);
            void Sync(RenderTexture rt) { var was = RenderTexture.active; RenderTexture.active = rt; probe.ReadPixels(new Rect(0, 0, 1, 1), 0, 0, false); RenderTexture.active = was; }
            yield return Wait(1f); // settle
            float last = Time.realtimeSinceStartup;
            for (float until = Time.realtimeSinceStartup + seconds; Time.realtimeSinceStartup < until; frames++)
            {
                if (eyes && cam != null)
                {
                    var t = cam.transform; var pos = t.position; var rot = t.rotation; var proj = cam.projectionMatrix;
                    bool sync = frames % 4 == 0; // every 4th frame: wait for the GPU before and after, to time its part
                    if (sync) Sync(left);
                    sw.Restart();
                    try
                    {
                        cam.projectionMatrix = EyeProjection(-1.2f, 1.2f, -1.25f, 1.25f, cam.nearClipPlane, cam.farClipPlane);
                        t.position = pos - t.right * 0.1f; cam.targetTexture = left; cam.Render();
                        t.position = pos + t.right * 0.1f; cam.targetTexture = right; cam.Render();
                    }
                    finally { cam.targetTexture = null; t.SetPositionAndRotation(pos, rot); cam.projectionMatrix = proj; }
                    double cpu = sw.Elapsed.TotalMilliseconds;
                    if (sync) { Sync(right); gpuDone += sw.Elapsed.TotalMilliseconds; synced++; }
                    else eyeMs += cpu;
                }
                yield return null;
                float now = Time.realtimeSinceStartup;
                frameMs += (now - last) * 1000.0; last = now;
            }
            if (left != null) { left.Release(); right.Release(); }
            int plain = frames - synced;
            Log($"  {what}: frame {frameMs / frames:F2} ms ({frames / seconds:F0} fps); eyes: CPU {(plain > 0 ? eyeMs / plain : 0):F2} ms to issue, {(synced > 0 ? gpuDone / synced : 0):F2} ms until the GPU has drawn them");
        }

        private static IEnumerator MeasureAll(string scene)
        {
            Camera cam = null;
            try { cam = GameManager.Instance.GameCamera.Camera; } catch { }
            Log($"== {scene}: camera at {(cam != null ? V(cam.transform.position) : "-")} rendering path {(cam != null ? cam.actualRenderingPath.ToString() : "-")} shadows {QualitySettings.shadows} distance {QualitySettings.shadowDistance} cascades {QualitySettings.shadowCascades} quality level {QualitySettings.GetQualityLevel()} pixel lights {QualitySettings.pixelLightCount}");
            bool wasOn = cam != null && cam.enabled;
            if (cam != null) cam.enabled = false; // as in VR: the game's own camera never draws by itself
            yield return Measure("game only, no eyes", 0, 0, false);
            yield return Measure("two eyes, Quest 3 / Index size (2016x2240)", 2016, 2240, true);
            yield return Measure("two eyes, 70% size (1411x1568)", 1411, 1568, true);
            yield return Measure("two eyes, half size (1008x1120)", 1008, 1120, true);
            var shadows = QualitySettings.shadows;
            QualitySettings.shadows = ShadowQuality.Disable;
            yield return Measure("two eyes, full size, shadows off", 2016, 2240, true);
            QualitySettings.shadows = shadows;
            var lights = QualitySettings.pixelLightCount;
            QualitySettings.pixelLightCount = 1;
            yield return Measure("two eyes, full size, 1 pixel light", 2016, 2240, true);
            QualitySettings.pixelLightCount = lights;
            if (cam != null && FlagHas("effects"))
            {
                // Each image effect on the camera, switched off on its own.
                var effects = new List<Behaviour>();
                foreach (var c in cam.GetComponents<Behaviour>()) if (c != null && c.enabled && c.TryCast<Camera>() == null) effects.Add(c);
                Log($"  camera effects: {string.Join(", ", effects.Select(e => e.GetIl2CppType().Name))}");
                foreach (var e in effects)
                {
                    e.enabled = false;
                    yield return Measure($"two eyes, full size, without {e.GetIl2CppType().Name}", 2016, 2240, true, 4f);
                    e.enabled = true;
                }
                foreach (var e in effects) e.enabled = false;
                yield return Measure("two eyes, full size, no effects at all", 2016, 2240, true, 4f);
                foreach (var e in effects) e.enabled = true;
            }
            if (cam != null) cam.enabled = wasOn;
            int skinned = 0, renderers = 0, lightsOn = 0, shadowLights = 0;
            foreach (var r in UnityEngine.Object.FindObjectsOfType<Renderer>()) { if (!r.enabled) continue; renderers++; if (r.TryCast<SkinnedMeshRenderer>() != null) skinned++; }
            foreach (var l in UnityEngine.Object.FindObjectsOfType<Light>()) { if (!l.enabled) continue; lightsOn++; if (l.shadows != LightShadows.None) shadowLights++; }
            Log($"  scene: {renderers} renderers on ({skinned} skinned), {lightsOn} lights on ({shadowLights} casting shadows), {SceneManager.sceneCount} scenes loaded");
        }

        /// <summary>Round 132: is a headset frame held up by the CPU or the GPU? The final arena, then chapter 3.</summary>
        private static IEnumerator Round132()
        {
            Application.runInBackground = true;
            QualitySettings.vSyncCount = 0;
            Application.targetFrameRate = -1;
            Log($"GPU {SystemInfo.graphicsDeviceName} ({SystemInfo.graphicsDeviceType}, {SystemInfo.graphicsMemorySize} MB); CPU {SystemInfo.processorType} x{SystemInfo.processorCount}");
            yield return Wait(32f);
            UseTestSlot();
            SceneManager.LoadSceneAsync("CH5", LoadSceneMode.Single); // slot 3: the final arena with its ink figures
            for (float until = Time.realtimeSinceStartup + 150f; Time.realtimeSinceStartup < until;)
            {
                bool ready = false;
                try { var g = GameManager.Instance; ready = g != null && g.Player != null && g.CurrentChapter != null; } catch { }
                if (ready) break;
                yield return Wait(1f);
            }
            yield return Wait(20f);
            for (int s = 0; s < SceneManager.sceneCount; s++) { var sc = SceneManager.GetSceneAt(s); VRRegularInteractables.RegisterSceneProps(sc); VRLaterChapters.OnSceneLoaded(sc); VRPerformance.OnSceneLoaded(sc); }
            QualitySettings.vSyncCount = 0;
            if (!FlagHas("effects")) yield return MeasureAll("chapter 5, final arena");

            yield return LoadTestChapter("CH3");
            yield return Wait(8f);
            QualitySettings.vSyncCount = 0;
            for (int s = 0; s < SceneManager.sceneCount; s++) VRRegularInteractables.RegisterSceneProps(SceneManager.GetSceneAt(s));
            yield return MeasureAll("chapter 3, start");
            Log("== done");
            yield return Wait(1f);
            Application.Quit();
        }

        private static string PostFx(UnityEngine.PostProcessing.PostProcessingProfile p)
        {
            try
            {
                var ao = p.ambientOcclusion.settings;
                var vl = $"aa={p.antialiasing.enabled}({p.antialiasing.settings.method}) ao={p.ambientOcclusion.enabled}(samples {ao.sampleCount} down {ao.downsampling} radius {ao.radius:F2}) ssr={p.screenSpaceReflection.enabled} dof={p.depthOfField.enabled} motionblur={p.motionBlur.enabled} eye={p.eyeAdaptation.enabled} bloom={p.bloom.enabled} grading={p.colorGrading.enabled} lut={p.userLut.enabled} chroma={p.chromaticAberration.enabled} grain={p.grain.enabled} vignette={p.vignette.enabled} dither={p.dithering.enabled} fog={p.fog.enabled}";
                return vl;
            }
            catch (Exception e) { return "profile " + e.Message; }
        }

        /// <summary>Round 133: what the post-processing has on, and what each VR saving is worth (chapter 3's start).</summary>
        private static IEnumerator Round133()
        {
            Application.runInBackground = true;
            QualitySettings.vSyncCount = 0;
            Application.targetFrameRate = -1;
            yield return LoadTestChapter("CH3");
            yield return Wait(8f);
            QualitySettings.vSyncCount = 0;
            var cam = GameManager.Instance.GameCamera.Camera;
            var pp = cam.GetComponent<UnityEngine.PostProcessing.PostProcessingBehaviour>();
            var vol = cam.GetComponent<VolumetricLightRenderer>();
            var p = pp != null ? pp.profile : null;
            Log($"profile {(p != null ? p.name : "none")}: {(p != null ? PostFx(p) : "")}");
            Log($"volumetric light: resolution {(vol != null ? vol.Resolution.ToString() : "none")}");
            cam.enabled = false;
            yield return Measure("as the game has it", 2016, 2240, true, 4f);
            if (p != null && FlagHas("each"))
            {
                p.ambientOcclusion.enabled = false;
                yield return Measure("without ambient occlusion", 2016, 2240, true, 4f);
                p.ambientOcclusion.enabled = true;
                var aoLow = p.ambientOcclusion.settings; var aoWas = aoLow;
                aoLow.sampleCount = UnityEngine.PostProcessing.AmbientOcclusionModel.SampleCount.Lowest; p.ambientOcclusion.settings = aoLow;
                yield return Measure("ambient occlusion on its lowest samples", 2016, 2240, true, 4f);
                p.ambientOcclusion.settings = aoWas;
                p.bloom.enabled = false;
                yield return Measure("without bloom", 2016, 2240, true, 4f);
                p.bloom.enabled = true;
                var bl = p.bloom.settings; var blWas = bl; var bb = bl.bloom; bb.antiFlicker = false; bl.bloom = bb; p.bloom.settings = bl;
                Log($"  bloom anti-flicker was {blWas.bloom.antiFlicker}, radius {blWas.bloom.radius:F1}");
                yield return Measure("bloom without anti-flicker", 2016, 2240, true, 4f);
                p.bloom.settings = blWas;
                p.fog.enabled = false;
                yield return Measure("without fog", 2016, 2240, true, 4f);
                p.fog.enabled = true;
                if (vol != null)
                {
                    vol.enabled = false;
                    yield return Measure("without volumetric light", 2016, 2240, true, 4f);
                    vol.enabled = true;
                }
                p.ambientOcclusion.enabled = false;
                if (vol != null) vol.enabled = false;
                yield return Measure("without ambient occlusion and volumetric light", 2016, 2240, true, 4f);
                p.ambientOcclusion.enabled = true;
                if (vol != null) vol.enabled = true;
            }
            else if (p != null)
            {
                p.depthOfField.enabled = false; p.motionBlur.enabled = false; p.chromaticAberration.enabled = false;
                yield return Measure("no depth of field, motion blur, colour fringes", 2016, 2240, true, 4f);
                if (p.antialiasing.enabled && p.antialiasing.settings.method == UnityEngine.PostProcessing.AntialiasingModel.Method.Taa)
                {
                    p.antialiasing.enabled = false;
                    yield return Measure("  and no TAA", 2016, 2240, true, 4f);
                }
                var ao = p.ambientOcclusion.settings;
                ao.downsampling = true; ao.sampleCount = UnityEngine.PostProcessing.AmbientOcclusionModel.SampleCount.Lowest;
                p.ambientOcclusion.settings = ao;
                yield return Measure("  and cheap ambient occlusion", 2016, 2240, true, 4f);
                p.eyeAdaptation.enabled = false;
                yield return Measure("  and no eye adaptation", 2016, 2240, true, 4f);
                p.eyeAdaptation.enabled = true;
            }
            if (vol != null)
            {
                vol.Resolution = VolumetricLightRenderer.VolumtericResolution.Quarter;
                yield return Measure("  and quarter-size volumetric light", 2016, 2240, true, 4f);
            }
            Log($"after: {(p != null ? PostFx(p) : "")}");
            Log("== done");
            yield return Wait(1f);
            Application.Quit();
        }

        /// <summary>Round 134: pictures of a scene with VR Performance off and on.</summary>
        private static IEnumerator Round134()
        {
            Application.runInBackground = true;
            yield return LoadTestChapter("CH3");
            yield return Wait(10f);
            var cam = GameManager.Instance.GameCamera.Camera;
            cam.enabled = false;
            var rt = new RenderTexture(1600, 1200, 24) { antiAliasing = 2 }; rt.Create();
            var proj = EyeProjection(-1.0f, 1.0f, -0.75f, 0.75f, cam.nearClipPlane, cam.farClipPlane);
            var at = cam.transform.position; var look = cam.transform.rotation;
            var views = new[] { ("ahead", look), ("left", look * Quaternion.Euler(0f, -70f, 0f)), ("right", look * Quaternion.Euler(0f, 70f, 0f)) };
            foreach (bool on in new[] { false, true })
            {
                VRConfig.VRPerformance.Value = on;
                VRPostEffects.Apply();
                Log($"VR Performance {(on ? "on" : "off")}: {VRPostEffects.DebugState}");
                for (int f = 0; f < 30; f++) yield return null; // the effects settle (ambient occlusion, light shafts)
                foreach (var (name, rot) in views)
                {
                    for (int f = 0; f < 5; f++) { DrawEye(cam, null, rt, at, rot, proj); yield return null; }
                    SaveRt(rt, $"perf_{name}_{(on ? "on" : "off")}");
                }
            }
            VRConfig.VRPerformance.Value = true;
            Log("== done");
            yield return Wait(1f);
            Application.Quit();
        }

        private static OptionsControls GameOptions()
        {
            foreach (var m in Resources.FindObjectsOfTypeAll<OptionsMenuController>())
                if (m != null && m.m_OptionControls != null) return m.m_OptionControls;
            // The menu has never been opened: the game's own settings code, made as the menu makes it.
            try { var oc = new OptionsControls(); try { oc.Initialize(); } catch (Exception e) { Log("options init " + e.Message); } return oc; }
            catch (Exception e) { Log("options " + e.Message); return null; }
        }

        /// <summary>Round 135: the game's settings can't undo VR Performance; how fast each chapter runs at Medium with it on.</summary>
        private static IEnumerator Round135()
        {
            Application.runInBackground = true;
            yield return LoadTestChapter("CH3");
            yield return Wait(8f);
            VRConfig.VRPerformance.Value = true;
            VRPostEffects.Apply();
            Log($"VR Performance on: {VRPostEffects.DebugState}");
            var oc = GameOptions();
            if (oc == null) Log("no options controls");
            else if (!FlagHas("fpsonly"))
            {
                try { Log("quality to medium: " + oc.UpdateQuality(2)); } catch (Exception e) { Log("quality " + e.Message); }
                Log($"  after the game's quality change: {VRPostEffects.DebugState} (want ao=False volumetric=False)");
                try { oc.UpdateEffects(1); } catch (Exception e) { Log("effects " + e.Message); }
                Log($"  after the game's effects change: {VRPostEffects.DebugState}");
                try { oc.HandleAmbientOcclusionValueChange(); } catch (Exception e) { Log("ao " + e.Message); }
                Log($"  after the game's ambient occlusion change: {VRPostEffects.DebugState}");
                try { oc.HandleVolumetricLightingValueChange(true); } catch (Exception e) { Log("vl " + e.Message); }
                Log($"  after the game's volumetric light change: {VRPostEffects.DebugState}");
                yield return Wait(1.5f);
                Log($"  a moment later: {VRPostEffects.DebugState}");
                VRConfig.VRPerformance.Value = false; VRPostEffects.Apply();
                Log($"VR Performance off: {VRPostEffects.DebugState} (the game's own choices back)");
                VRConfig.VRPerformance.Value = true; VRPostEffects.Apply();
                try { oc.UpdateQuality(2); } catch { }
            }

            QualitySettings.vSyncCount = 0;
            Application.targetFrameRate = -1;
            foreach (var chapter in new[] { "CH1", "CH2", "CH3", "CH4", "CH5" })
            {
                if (chapter != "CH3") { yield return LoadTestChapter(chapter); yield return Wait(8f); }
                try { oc?.UpdateQuality(2); } catch (Exception e) { Log("medium " + e.Message); } // 2 is Medium (0 very low .. 3 high)
                Log($"  quality setting {BendyVR.Settings.VRPrefs.GetInt("QUALITY", () => -1)}, unity level {QualitySettings.GetQualityLevel()} ({QualitySettings.names[QualitySettings.GetQualityLevel()]})");
                VRPostEffects.Apply();
                QualitySettings.vSyncCount = 0;
                var cam = GameManager.Instance.GameCamera.Camera;
                cam.enabled = false;
                Log($"== {chapter} at Medium, VR Performance on: {VRPostEffects.DebugState}");
                var rot = cam.transform.rotation;
                yield return Measure("looking ahead", 2016, 2240, true, 6f);
                cam.transform.rotation = rot * Quaternion.Euler(0f, 180f, 0f);
                yield return Measure("looking behind", 2016, 2240, true, 6f);
                cam.transform.rotation = rot;
            }
            Log("== done");
            yield return Wait(1f);
            Application.Quit();
        }

        /// <summary>Round 136: what each of the game's quality choices sets Unity to.</summary>
        private static IEnumerator Round136()
        {
            Application.runInBackground = true;
            yield return Wait(32f);
            Log($"unity levels: {string.Join(", ", QualitySettings.names)}; now {QualitySettings.GetQualityLevel()}");
            var oc = GameOptions();
            for (int q = -1; q <= 3; q++)
            {
                string label = "?";
                try { label = oc.UpdateQuality(q); } catch (Exception e) { label = e.Message; }
                Log($"UpdateQuality({q}) -> '{label}': setting {BendyVR.Settings.VRPrefs.GetInt("QUALITY", () => -1)}, unity level {QualitySettings.GetQualityLevel()} ({QualitySettings.names[QualitySettings.GetQualityLevel()]}), shadows {QualitySettings.shadows}, pixel lights {QualitySettings.pixelLightCount}");
                yield return null;
            }
            Log("== done");
            yield return Wait(1f);
            Application.Quit();
        }

        /// <summary>Round 137: chapter 4's first book: what the game does to Henry and its camera during and after its flight.</summary>
        private static IEnumerator Round137()
        {
            Application.runInBackground = true;
            yield return LoadTestChapter("CH4");
            yield return Wait(8f);
            CH4AccountingController acc = null;
            foreach (var a in Resources.FindObjectsOfTypeAll<CH4AccountingController>()) if (((Component)a).gameObject.scene.IsValid()) { acc = a; break; }
            if (acc == null) { Log("no accounting"); }
            else
            {
                var player = GameManager.Instance.Player;
                var pt = ((Component)player).transform;
                var gc = GameManager.Instance.GameCamera;
                var cam = gc.Camera.transform;
                string State()
                {
                    string fr = "-";
                    try { fr = gc.FreeRoamCam != null ? gc.FreeRoamCam.name : "none"; } catch { }
                    return $"henry {V(pt.position)} yaw {pt.eulerAngles.y:F1} | camera {V(cam.position)} yaw {cam.eulerAngles.y:F1} pitch {cam.eulerAngles.x:F1} parent {(cam.parent != null ? cam.parent.name : "-")} | locked={player.isLocked} moveLocked={player.isMoveLocked} free roam {fr} hold={VRRig.DebugHolding}";
                }
                Log("before: " + State());
                try { acc.HandleInitialBookOnInteracted(null, null); } catch (Exception e) { Log("book " + e.Message); }
                string last = null;
                for (float t0 = Time.realtimeSinceStartup, t = 0f; t < 25f; t = Time.realtimeSinceStartup - t0)
                {
                    var now = State();
                    if (now != last) { Log($"  t={t:F2}: {now}"); last = now; }
                    yield return Wait(0.1f);
                }
            }
            Log("== done");
            yield return Wait(1f);
            Application.Quit();
        }

        /// <summary>Round 138: chapter 4's books pressed as a hand does: which one turns the game's camera, and is the view held.</summary>
        private static IEnumerator Round138()
        {
            Application.runInBackground = true;
            yield return LoadTestChapter("CH4");
            yield return Wait(8f);
            for (int s2 = 0; s2 < SceneManager.sceneCount; s2++) VRLaterChapters.OnSceneLoaded(SceneManager.GetSceneAt(s2));
            var gc = GameManager.Instance.GameCamera;
            var cam = gc.Camera.transform;
            var player = GameManager.Instance.Player;
            var books = new List<Interactable>();
            foreach (var i in Resources.FindObjectsOfTypeAll<Interactable>())
                if (((Component)i).gameObject.scene.IsValid() && ((Component)i).name.StartsWith("Interactable_Book_")) books.Add(i);
            Log($"books: {books.Count}");
            foreach (var acc in Resources.FindObjectsOfTypeAll<CH4AccountingController>())
            {
                if (!((Component)acc).gameObject.scene.IsValid()) continue;
                try { acc.HandleArchiveDoorTriggerOnEnter(null, null); } catch (Exception e) { Log("door trigger " + e.Message); }
                try { acc.HandleArchiveEntranceTriggerOnEnter(null, null); } catch (Exception e) { Log("entrance " + e.Message); }
            }
            yield return Wait(6f);
            Log($"active now: {string.Join(", ", books.Select(x => x.name + "=" + x.Active))}");
            books.Sort((x, y) => y.Active.CompareTo(x.Active));
            foreach (var b in books)
            {
                float before = cam.eulerAngles.y;
                string said = VRTouchables.DebugTouch(b);
                float most = 0f; bool held = false, locked = false;
                for (float until = Time.realtimeSinceStartup + 3f; Time.realtimeSinceStartup < until;)
                {
                    most = Mathf.Max(most, Mathf.Abs(Mathf.DeltaAngle(before, cam.eulerAngles.y)));
                    held |= VRRig.DebugHolding;
                    try { locked |= player.isMoveLocked; } catch { }
                    yield return null;
                }
                Log($"  {PathOf(((Component)b).transform)} active={b.Active}: {said}; camera turned up to {most:F0} degrees, view held={held}, move locked={locked}");
                if (most > 5f) break;
            }
            Log("== done");
            yield return Wait(1f);
            Application.Quit();
        }

        /// <summary>Round 139: chapter 4's lift lever pulled before the gear is in, then after.</summary>
        private static IEnumerator Round139()
        {
            Application.runInBackground = true;
            yield return LoadTestChapter("CH4");
            yield return Wait(8f);
            CH4BridgeMachine b = null;
            foreach (var x in Resources.FindObjectsOfTypeAll<CH4BridgeMachine>()) if (((Component)x).gameObject.scene.IsValid()) { b = x; break; }
            if (b == null || b.m_Lever == null) { Log("no bridge machine"); }
            else
            {
                var lever = b.m_Lever;
                for (int s3 = 0; s3 < SceneManager.sceneCount; s3++) VRLevers.AddHandleLevers(SceneManager.GetSceneAt(s3));
                Log($"lever {PathOf(((Component)lever).transform)} type {lever.GetIl2CppType().Name} section active={((Component)lever).gameObject.activeInHierarchy}: {VRLevers.DebugLever(lever)}");
                try { b.Activate(); } catch (Exception e) { Log("activate " + e.Message); }
                yield return Wait(2f);
                Log($"after the machine starts: {VRLevers.DebugLever(lever)}");
                Log($"pulled before the gear: {VRLevers.DebugPullPart(lever, 1f)}");
                for (float until = Time.realtimeSinceStartup + 8f; Time.realtimeSinceStartup < until;) { VRLevers.Update(); yield return null; }
                Log($"  8 s later: {VRLevers.DebugLever(lever)}");
                try { b.HandleMissingGearOnInteracted(null, null); } catch (Exception e) { Log("gear " + e.Message); }
                for (float until = Time.realtimeSinceStartup + 5f; Time.realtimeSinceStartup < until;) { VRLevers.Update(); yield return null; }
                Log($"gear in, 5 s later: {VRLevers.DebugLever(lever)}");
                Log($"pulled after the gear: {VRLevers.DebugPullPart(lever, 1f)}");
                yield return Wait(2f);
                Log($"  after: {VRLevers.DebugLever(lever)}");
            }
            Log("== done");
            yield return Wait(1f);
            Application.Quit();
        }

        /// <summary>Round 140: nothing can lock the mouse to the window or hide it.</summary>
        private static IEnumerator Round140()
        {
            yield return Wait(20f);
            BendyVR.Settings.CursorFreedom.Install();
            Log($"start: lock {Cursor.lockState} visible {Cursor.visible}");
            Cursor.lockState = CursorLockMode.Locked; Cursor.visible = false;
            yield return null;
            Log($"after trying to lock and hide it: lock {Cursor.lockState} visible {Cursor.visible} (want None, True)");
            Cursor.lockState = CursorLockMode.Confined;
            yield return null;
            Log($"after trying to confine it: lock {Cursor.lockState}");
            Log("== done");
            yield return Wait(1f);
            Application.Quit();
        }

        /// <summary>Round 141: chapter 4's skinned figures: what they are, where they stand, and whether they move.</summary>
        private static IEnumerator Round141()
        {
            Application.runInBackground = true;
            yield return LoadTestChapter("CH4");
            yield return Wait(8f);
            var seen = new Dictionary<string, int>();
            foreach (var r in Resources.FindObjectsOfTypeAll<SkinnedMeshRenderer>())
            {
                if (r == null || !r.gameObject.scene.IsValid() || r.sharedMesh == null) continue;
                string chain = "";
                bool ai = false;
                for (var p2 = r.transform.parent; p2 != null; p2 = p2.parent)
                {
                    if (p2.GetComponent<Ai.BaseAiController>() != null) ai = true;
                    if (chain.Length < 120) chain = p2.name + "/" + chain;
                }
                var anim = r.GetComponentInParent<Animator>();
                string a = anim == null ? "no animator" : $"animator on={anim.enabled} controller={(anim.runtimeAnimatorController != null ? anim.runtimeAnimatorController.name : "none")}";
                var legacy = r.GetComponentInParent<Animation>();
                string key = $"{r.sharedMesh.name} verts {r.sharedMesh.vertexCount} bones {r.bones.Length} | ai={ai} | {a} | legacy={(legacy != null ? legacy.GetClipCount().ToString() : "-")} | shadows {r.shadowCastingMode} | {System.Text.RegularExpressions.Regex.Replace(chain, @" \(\d+\)", "")}";
                seen[key] = seen.TryGetValue(key, out var c) ? c + 1 : 1;
            }
            foreach (var kv in seen.OrderByDescending(k => k.Value)) Log($"x{kv.Value} {kv.Key}");
            Log("== done");
            yield return Wait(1f);
            Application.Quit();
        }

        /// <summary>Round 142: chapter 4's Holding Room crowd: as the game has it, lighter, and frozen in their pose.</summary>
        private static IEnumerator Round142()
        {
            Application.runInBackground = true;
            QualitySettings.vSyncCount = 0;
            Application.targetFrameRate = -1;
            yield return LoadTestChapter("CH4");
            yield return Wait(8f);
            var crowd = new List<SkinnedMeshRenderer>();
            foreach (var r in Resources.FindObjectsOfTypeAll<SkinnedMeshRenderer>())
                if (r != null && r.gameObject.scene.IsValid() && r.sharedMesh != null && r.sharedMesh.name.StartsWith("LostOne_Mesh") && PathOf(r.transform).Contains("Holding_Room")) crowd.Add(r);
            Log($"crowd: {crowd.Count}");
            if (crowd.Count == 0) { Application.Quit(); yield break; }
            foreach (var r in crowd) for (var p2 = r.transform; p2 != null; p2 = p2.parent) if (!p2.gameObject.activeSelf) p2.gameObject.SetActive(true);
            // The middle of the main crowd (the median, so a few far-off figures don't pull it away).
            var xs = crowd.Select(r => r.bounds.center.x).OrderBy(v => v).ToList();
            var ys = crowd.Select(r => r.bounds.center.y).OrderBy(v => v).ToList();
            var zs = crowd.Select(r => r.bounds.center.z).OrderBy(v => v).ToList();
            var mid = new Vector3(xs[xs.Count / 2], ys[ys.Count / 2], zs[zs.Count / 2]);
            int near = crowd.Count(r => (r.bounds.center - mid).magnitude < 15f);
            try { GameOptions()?.UpdateQuality(2); } catch (Exception e) { Log("medium " + e.Message); }
            VRConfig.VRPerformance.Value = true; VRPostEffects.Apply();
            var cam = GameManager.Instance.GameCamera.Camera;
            cam.enabled = false;
            Vector3 best = mid; float bestSeen = -1;
            foreach (var dir in new[] { Vector3.forward, Vector3.back, Vector3.left, Vector3.right })
            {
                // From the side with a clear view of the crowd: the first wall along that way, a little inside it.
                var from = mid + Vector3.up * 1.5f;
                float d = Physics.Raycast(from, dir, out var hit, 30f) ? hit.distance - 1f : 30f;
                if (d > bestSeen) { bestSeen = d; best = from + dir * Mathf.Min(d, 14f); }
            }
            cam.transform.position = best;
            cam.transform.rotation = Quaternion.LookRotation(mid - best);
            Log($"crowd middle {V(mid)}, {near} within 15 units; camera at {V(best)}; quality level {QualitySettings.GetQualityLevel()}, shadows {QualitySettings.shadows}");
            QualitySettings.vSyncCount = 0;
            var rt = new RenderTexture(1600, 1200, 24) { antiAliasing = 2 }; rt.Create();
            var shotProj = EyeProjection(-1.0f, 1.0f, -0.75f, 0.75f, cam.nearClipPlane, cam.farClipPlane);
            for (int s3 = 0; s3 < SceneManager.sceneCount; s3++) VRPerformance.OnSceneLoaded(SceneManager.GetSceneAt(s3));
            VRConfig.VRPerformance.Value = false;
            for (float until = Time.realtimeSinceStartup + 2f; Time.realtimeSinceStartup < until;) { VRPerformance.Update(); yield return null; }
            Log($"VR Optimizations off: {VRPerformance.DebugState()}");
            DrawEye(cam, null, rt, cam.transform.position, cam.transform.rotation, shotProj); SaveRt(rt, "crowd_moving");
            yield return Measure("VR Optimizations off", 2016, 2240, true, 6f);
            // Frozen while nobody looks at them (the camera turned away, nothing drawn): they must not stand in a T-pose.
            foreach (var r in crowd) { var an = r.GetComponentInParent<Animator>(); if (an != null) an.cullingMode = AnimatorCullingMode.CullCompletely; }
            var lookAt = cam.transform.rotation;
            cam.transform.rotation = lookAt * Quaternion.Euler(0f, 180f, 0f);
            for (int s4 = 0; s4 < SceneManager.sceneCount; s4++) VRPerformance.OnSceneLoaded(SceneManager.GetSceneAt(s4));
            VRConfig.VRPerformance.Value = true;
            for (float until = Time.realtimeSinceStartup + 3f; Time.realtimeSinceStartup < until;) { VRPerformance.Update(); yield return null; }
            cam.transform.rotation = lookAt;
            Log($"VR Optimizations on (frozen unseen): {VRPerformance.DebugState()}");
            foreach (var r in crowd.Take(2))
            {
                var posed = r.transform.Find("BendyVR_Posed");
                var mr = posed != null ? posed.GetComponent<MeshRenderer>() : null;
                var pm = posed != null ? posed.GetComponent<MeshFilter>().sharedMesh : null;
                var sb = new StringBuilder();
                foreach (var m in r.sharedMaterials) sb.Append($"[{m.name} / {m.shader.name} keywords {string.Join(" ", m.shaderKeywords)}] ");
                Log($"figure {r.name}: block={r.HasPropertyBlock()} mats {sb} | source mesh normals {r.sharedMesh.normals.Length} tangents {r.sharedMesh.tangents.Length} colors {r.sharedMesh.colors.Length} uv2 {r.sharedMesh.uv2.Length} | posed normals {(pm != null ? pm.normals.Length : -1)} tangents {(pm != null ? pm.tangents.Length : -1)} colors {(pm != null ? pm.colors.Length : -1)} uv2 {(pm != null ? pm.uv2.Length : -1)} | skinned motion {r.skinnedMotionVectors} quality {r.quality} updateOffscreen {r.updateWhenOffscreen} root {(r.rootBone != null ? r.rootBone.name : "-")} scale {r.transform.lossyScale}");
                if (mr != null) Log($"  copy: lightprobes {mr.lightProbeUsage} reflection {mr.reflectionProbeUsage} anchor {(mr.probeAnchor != null ? mr.probeAnchor.name : "-")} | figure: lightprobes {r.lightProbeUsage} reflection {r.reflectionProbeUsage} anchor {(r.probeAnchor != null ? r.probeAnchor.name : "-")}");
                if (r.HasPropertyBlock())
                {
                    var blk = new MaterialPropertyBlock(); r.GetPropertyBlock(blk);
                    var sh = r.sharedMaterial.shader; var vals = new StringBuilder();
                    for (int k = 0; k < sh.GetPropertyCount(); k++) { var n = sh.GetPropertyName(k); var ty = sh.GetPropertyType(k); if (ty == UnityEngine.Rendering.ShaderPropertyType.Float || ty == UnityEngine.Rendering.ShaderPropertyType.Range) vals.Append($"{n}={blk.GetFloat(n):F2}/{r.sharedMaterial.GetFloat(n):F2} "); }
                    Log($"  block vs material: {vals}");
                }
            }
            DrawEye(cam, null, rt, cam.transform.position, cam.transform.rotation, shotProj); SaveRt(rt, "crowd_frozen");
            yield return Measure("VR Optimizations on", 2016, 2240, true, 6f);
            VRConfig.VRPerformance.Value = false;
            for (float until = Time.realtimeSinceStartup + 1.5f; Time.realtimeSinceStartup < until;) { VRPerformance.Update(); yield return null; }
            Log($"turned off again: {VRPerformance.DebugState()} (want none frozen)");
            var anims = new List<Animator>();
            foreach (var r in crowd) { var an = r.GetComponentInParent<Animator>(); if (an != null && an.enabled) { an.enabled = false; anims.Add(an); } }
            yield return null;
            DrawEye(cam, null, rt, cam.transform.position, cam.transform.rotation, shotProj); SaveRt(rt, "crowd_stopped");
            yield return Measure($"animation stopped only ({anims.Count} animators), the game's own figures", 2016, 2240, true, 6f);
            foreach (var an in anims) an.enabled = true;
            VRConfig.VRPerformance.Value = true;
            Log("== done");
            yield return Wait(1f);
            Application.Quit();
        }

        /// <summary>Round 143: chapter 4's crowd frozen before anyone has looked at them: never a T-pose.</summary>
        private static IEnumerator Round143()
        {
            Application.runInBackground = true;
            yield return LoadTestChapter("CH4");
            yield return Wait(4f);
            var cam = GameManager.Instance.GameCamera.Camera;
            cam.enabled = false; // nothing drawn: the game's animators, culled, never play
            var crowd = new List<SkinnedMeshRenderer>();
            foreach (var r in Resources.FindObjectsOfTypeAll<SkinnedMeshRenderer>())
                if (r != null && r.gameObject.scene.IsValid() && r.sharedMesh != null && r.sharedMesh.name.StartsWith("LostOne_Mesh") && PathOf(r.transform).Contains("Holding_Room/Section_Controllers/LostOnesPack")) crowd.Add(r);
            foreach (var r in crowd) for (var p2 = r.transform; p2 != null; p2 = p2.parent) if (!p2.gameObject.activeSelf) p2.gameObject.SetActive(true);
            for (int s3 = 0; s3 < SceneManager.sceneCount; s3++) VRPerformance.OnSceneLoaded(SceneManager.GetSceneAt(s3));
            VRConfig.VRPerformance.Value = true;
            for (float until = Time.realtimeSinceStartup + 3f; Time.realtimeSinceStartup < until;) { VRPerformance.Update(); yield return null; }
            Log($"frozen unseen: {VRPerformance.DebugState()} ({crowd.Count} in the Holding Room)");
            var xs = crowd.Select(r => r.bounds.center).ToList();
            var mid = new Vector3(xs.Select(v => v.x).OrderBy(v => v).ElementAt(xs.Count / 2), xs.Select(v => v.y).OrderBy(v => v).ElementAt(xs.Count / 2), xs.Select(v => v.z).OrderBy(v => v).ElementAt(xs.Count / 2));
            var at = mid + Vector3.forward * 8.5f + Vector3.up * 1.5f;
            var rt = new RenderTexture(1600, 1200, 24) { antiAliasing = 2 }; rt.Create();
            DrawEye(cam, null, rt, at, Quaternion.LookRotation(mid - at), EyeProjection(-1.0f, 1.0f, -0.75f, 0.75f, cam.nearClipPlane, cam.farClipPlane));
            SaveRt(rt, "crowd_frozen_unseen");
            Log("== done");
            yield return Wait(1f);
            Application.Quit();
        }

        /// <summary>Round 144: chapter 4: hidden in the closet while Bendy and the Projectionist fight; can the player leave after?</summary>
        private static IEnumerator Round144()
        {
            Application.runInBackground = true;
            yield return LoadTestChapter("CH4");
            yield return Wait(6f);
            CH4ProjectionistBendyFight fight = null;
            foreach (var f in Resources.FindObjectsOfTypeAll<CH4ProjectionistBendyFight>()) if (((Component)f).gameObject.scene.IsValid()) { fight = f; break; }
            if (fight == null) { Log("no fight"); Application.Quit(); yield break; }
            var ft = ((Component)fight).transform;
            LittleMiracleStationController closet = null; float best = float.MaxValue;
            foreach (var c in Resources.FindObjectsOfTypeAll<LittleMiracleStationController>())
            {
                if (!((Component)c).gameObject.scene.IsValid()) continue;
                float d = (((Component)c).transform.position - ft.position).sqrMagnitude;
                if (d < best) { best = d; closet = c; }
            }
            Log($"fight {PathOf(ft)}; nearest closet {PathOf(((Component)closet).transform)} {Mathf.Sqrt(best):F1} away");
            for (var p2 = ((Component)closet).transform; p2 != null; p2 = p2.parent) if (!p2.gameObject.activeSelf) p2.gameObject.SetActive(true);
            var player = GameManager.Instance.Player;
            ((Component)player).transform.position = closet.m_ExitPosition.position;
            yield return Wait(1f);
            VRClosets.Register(closet);
            VRClosets.DebugEnter(closet);
            for (float until = Time.realtimeSinceStartup + 6f; Time.realtimeSinceStartup < until;) { VRClosets.Update(); yield return null; }
            Log($"after hiding: {VRClosets.DebugLeave(false)}");
            try { fight.Activate(); } catch (Exception e) { Log("fight " + e.Message); }
            // Nothing draws in a test: the fight's animations are made to play anyway, as they do in view.
            foreach (var an in ((Component)fight).GetComponentsInChildren<Animator>(true)) an.cullingMode = AnimatorCullingMode.AlwaysAnimate;
            if (fight.m_Battle != null) foreach (var an in fight.m_Battle.GetComponentsInChildren<Animator>(true)) an.cullingMode = AnimatorCullingMode.AlwaysAnimate;
            string last = null;
            for (float t0 = Time.realtimeSinceStartup, t = 0f; t < 90f; t = Time.realtimeSinceStartup - t0)
            {
                VRClosets.Update();
                string anim = "-";
                try { var ba = fight.m_BendyAnimator; if (ba != null) { var st = ba.GetCurrentAnimatorStateInfo(0); anim = $"bendy anim t={st.normalizedTime:F2} on={ba.isActiveAndEnabled}"; } } catch { }
                string now = $"{VRClosets.DebugLeave(false)} | door interactable on={closet.m_DoorInteractable.Active} player locked={player.isLocked}/{player.isMoveLocked} | bendy active={fight.m_IsBendyActive} battle={(fight.m_Battle != null && fight.m_Battle.activeInHierarchy)} {anim}";
                if (now != last && (last == null || t % 5f < 0.3f || !now.StartsWith(last.Substring(0, Math.Min(40, last.Length))))) { Log($"  t={t:F1}: {now}"); last = now; }
                yield return Wait(0.25f);
            }
            Log($"try leaving: {VRClosets.DebugLeave(true)}");
            for (float until = Time.realtimeSinceStartup + 5f; Time.realtimeSinceStartup < until;) { VRClosets.Update(); yield return null; }
            Log($"after: {VRClosets.DebugLeave(false)}");
            Log("== done");
            yield return Wait(1f);
            Application.Quit();
        }

        /// <summary>Round 145: chapter 4's cart ride to the final boss: how the cart and its camera point turn.</summary>
        private static IEnumerator Round145()
        {
            Application.runInBackground = true;
            yield return LoadTestChapter("CH4");
            yield return Wait(6f);
            var rides = Resources.FindObjectsOfTypeAll<CH4CartRide>().Where(r => ((Component)r).gameObject.scene.IsValid()).ToList();
            foreach (var r in rides) Log($"ride {PathOf(((Component)r).transform)} waypoints {(r.m_Waypoints != null ? r.m_Waypoints.Count : -1)} camera point {(r.m_CameraPoint != null ? PathOf(r.m_CameraPoint) : "-")} view lock {r.m_ViewAngleLock}");
            var ride = rides.FirstOrDefault();
            if (ride == null) { Application.Quit(); yield break; }
            for (var p2 = ((Component)ride).transform; p2 != null; p2 = p2.parent) if (!p2.gameObject.activeSelf) p2.gameObject.SetActive(true);
            try { ride.SetActive(true); } catch (Exception e) { Log("active " + e.Message); }
            try { ride.EnterCart(); } catch (Exception e) { Log("enter " + e.Message); }
            var t = ((Component)ride).transform;
            float Yaw(Transform x) => x != null ? x.eulerAngles.y : float.NaN;
            for (float t0 = Time.realtimeSinceStartup, e = 0f; e < 60f; e = Time.realtimeSinceStartup - t0)
            {
                string cp = ride.m_CameraPoint != null ? $"{Yaw(ride.m_CameraPoint):F0} (local {ride.m_CameraPoint.localEulerAngles.y:F0})" : "-";
                Log($"  t={e:F1}: in cart={ride.IsInCart} cart at {V(t.position)} yaw {Yaw(t):F0} parent {(t.parent != null ? t.parent.name + " " + Yaw(t.parent).ToString("F0") : "-")} | camera point yaw {cp}");
                yield return Wait(0.5f);
            }
            Log("== done");
            yield return Wait(1f);
            Application.Quit();
        }

        /// <summary>Round 146: chapter 5's opening: what showing and dropping the seeing tool does.</summary>
        private static IEnumerator Round146()
        {
            Application.runInBackground = true;
            yield return LoadTestChapter("CH5");
            yield return Wait(6f);
            var sc = Resources.FindObjectsOfTypeAll<CH5OpeningScenes>().FirstOrDefault(x => ((Component)x).gameObject.scene.IsValid());
            if (sc == null) { Log("no opening scenes"); Application.Quit(); yield break; }
            var player = GameManager.Instance.Player;
            var cam = GameManager.Instance.GameCamera.Camera;
            string State()
            {
                var st = sc.m_SeeingTool;
                string tool = st != null ? $"{PathOf(st)} active={st.gameObject.activeInHierarchy} at {V(st.position)}" : "-";
                var fx = string.Join(",", cam.GetComponents<Behaviour>().Where(b => b.enabled).Select(b => b.GetIl2CppType().Name));
                string ptool = "-";
                try { ptool = $"enabled={player.m_IsSeeingToolEnabled} allowed={player.m_CanHaveSeeingTool} active={player.isSeeingToolActive} tool shown={(player.m_SeeingTool != null && player.m_SeeingTool.gameObject.activeInHierarchy)}"; } catch { }
                return $"scene tool {tool} | player tool {ptool} | camera effects {fx}";
            }
            Log("before: " + State());
            try { sc.EnableSeeingTool(); } catch (Exception e) { Log("enable " + e.Message); }
            yield return Wait(1f);
            Log("after EnableSeeingTool: " + State());
            try { sc.DropSeeingTool(); } catch (Exception e) { Log("drop " + e.Message); }
            yield return Wait(3f);
            Log("after DropSeeingTool: " + State());
            Log("== done");
            yield return Wait(1f);
            Application.Quit();
        }

        /// <summary>Round 147: the game raising the seeing tool puts it in the pocket; the hand still takes it out.</summary>
        private static IEnumerator Round147()
        {
            Application.runInBackground = true;
            yield return LoadTestChapter("CH5");
            yield return Wait(6f);
            var player = GameManager.Instance.Player;
            string P() { try { return $"enabled={player.m_IsSeeingToolEnabled} allowed={player.m_CanHaveSeeingTool} up={player.isSeeingToolActive}"; } catch { return "?"; } }
            try { player.AllowSeeingTool(false); player.EnableSeeingTool(false); } catch { }
            Log("before: " + P());
            try { player.UseSeeingTool(true); } catch (Exception e) { Log("use " + e.Message); }
            for (float until = Time.realtimeSinceStartup + 1.5f; Time.realtimeSinceStartup < until;) { VRSeeingTool.Update(); yield return null; }
            Log($"the game raised it: {P()} | {VRSeeingTool.DebugState} (want up=False, in the pocket)");
            VRSeeingTool.DebugTake(Hand.Left);
            for (float until = Time.realtimeSinceStartup + 1f; Time.realtimeSinceStartup < until;) { VRSeeingTool.Update(); yield return null; }
            Log($"taken out by hand: {P()} | {VRSeeingTool.DebugState} (want up=True, Held)");
            try { player.UseSeeingTool(false); } catch { }
            yield return null;
            Log($"the game put it away while held: {P()} | {VRSeeingTool.DebugState} (want still Held)");
            VRSeeingTool.DebugThrow(Vector3.zero);
            for (float until = Time.realtimeSinceStartup + 3f; Time.realtimeSinceStartup < until;) { VRSeeingTool.Update(); yield return null; }
            Log($"let go: {P()} | {VRSeeingTool.DebugState} (want up=False, Pocket)");
            Log("== done");
            yield return Wait(1f);
            Application.Quit();
        }

        /// <summary>Round 148: chapter 4's carousel boss (Bertrum): what its frames cost, and what particles and lights add.</summary>
        private static IEnumerator Round148()
        {
            Application.runInBackground = true;
            yield return LoadTestChapter("CH4");
            yield return Wait(6f);
            var boss = Resources.FindObjectsOfTypeAll<CH4BertrumController>().FirstOrDefault(x => ((Component)x).gameObject.scene.IsValid());
            if (boss == null) { Log("no boss"); Application.Quit(); yield break; }
            var bt = ((Component)boss).transform;
            Transform section = bt; while (section.parent != null && section.parent.name != "[SECTIONS]") section = section.parent;
            foreach (var t in section.GetComponentsInChildren<Transform>(true)) if (t == section || t.IsChildOf(section)) { }
            for (var p2 = bt; p2 != null; p2 = p2.parent) if (!p2.gameObject.activeSelf) p2.gameObject.SetActive(true);
            // The whole arena on, as walking in would have it.
            foreach (Transform c in section) if (!c.gameObject.activeSelf) c.gameObject.SetActive(true);
            var player = GameManager.Instance.Player;
            try { GameOptions()?.UpdateQuality(2); } catch (Exception e) { Log("medium " + e.Message); }
            VRConfig.VRPerformance.Value = true; VRPostEffects.Apply();
            QualitySettings.vSyncCount = 0; Application.targetFrameRate = -1;
            var centre = boss.m_Center != null ? boss.m_Center.position : bt.position;
            // The room's own steps, in the story's order: power on, walk in, pull the storage lever; then Bertrum.
            var room = Resources.FindObjectsOfTypeAll<CH4RideStorageController>().FirstOrDefault(x => ((Component)x).gameObject.scene.IsValid());
            var body = ((Component)player).transform;
            var cc = body.GetComponent<CharacterController>();
            void Put(Vector3 at) { if (cc != null) cc.enabled = false; body.position = at; if (cc != null) cc.enabled = true; }
            if (room != null)
            {
                if (room.m_CheatPoint != null) Put(room.m_CheatPoint.position);
                if (VRRig.Head != null) VRRig.Head.position = body.position + Vector3.up * 5f;
                yield return Wait(2f);
                foreach (var step in new (string, Action)[] {
                    ("activate", () => room.Activate()),
                    ("power", () => room.HandlePowerStationOnPowerActivated(null, null)),
                    ("enter", () => room.HandleStorageEnterTriggerOnEnter(null, null)),
                    ("lever", () => room.HandleStorageLeverOnComplete(null, null)) })
                {
                    try { step.Item2(); Log($"room: {step.Item1}"); } catch (Exception e) { Log($"room {step.Item1}: {e.Message}"); }
                    yield return Wait(3f);
                }
            }
            else Log("no ride storage controller");
            Put(centre + new Vector3(14f, 0f, 0f));
            yield return Wait(1f);
            foreach (var an in section.GetComponentsInChildren<Animator>(true)) an.cullingMode = AnimatorCullingMode.AlwaysAnimate;
            if (!boss.m_IsActive) { try { boss.Activate(); Log("bertrum: activate"); } catch (Exception e) { Log("activate " + e.Message); } }
            yield return Wait(15f); // past its start-up, spinning
            int topOn = boss.m_TopLights != null ? boss.m_TopLights.Count : -1, botOn = boss.m_BottomLights != null ? boss.m_BottomLights.Count : -1;
            Log($"bertrum active={boss.m_IsActive} phase {boss.m_CurrentPhase} riding={boss.m_IsRidingBert}; top lights {topOn}, bottom lights {botOn}");
            var cam = GameManager.Instance.GameCamera.Camera;
            cam.enabled = false;
            cam.transform.position = centre + new Vector3(16f, 4f, 0f);
            cam.transform.rotation = Quaternion.LookRotation(centre - cam.transform.position);
            // Lights near the head stay on (the mod's light culling): the head is put where the test camera is.
            if (VRRig.Head != null) VRRig.Head.SetPositionAndRotation(cam.transform.position, cam.transform.rotation);
            yield return Wait(3f);
            var ps = section.GetComponentsInChildren<ParticleSystem>(true).Where(x => x.gameObject.activeInHierarchy).ToList();
            var lights = section.GetComponentsInChildren<Light>(true).Where(x => x.enabled && x.gameObject.activeInHierarchy).ToList();
            var allLights = UnityEngine.Object.FindObjectsOfType<Light>().Where(x => x.enabled).ToList();
            int particles = ps.Sum(x => x.particleCount);
            Log($"boss {PathOf(bt)} section {section.name}: {ps.Count} particle systems ({ps.Count(x => x.isPlaying)} playing, {particles} particles), {lights.Count} lights in the arena ({lights.Count(l => l.shadows != LightShadows.None)} with shadows, {lights.Count(l => l.type == LightType.Point)} point), {allLights.Count} lights on in the level ({allLights.Count(l => l.shadows != LightShadows.None)} with shadows)");
            foreach (var g in ps.GroupBy(x => System.Text.RegularExpressions.Regex.Replace(x.name, @" \(\d+\)", "")).OrderByDescending(g => g.Count()).Take(12))
                Log($"  particles x{g.Count()} {g.Key}: {g.Sum(x => x.particleCount)} live, max {g.First().main.maxParticles}");
            foreach (var l in allLights.Where(l => l.shadows != LightShadows.None).Take(15)) Log($"  shadow light {l.name} {l.type} range {l.range:F0} at {V(l.transform.position)} {(l.transform.IsChildOf(section) ? "arena" : "elsewhere")}");
            var shot = new RenderTexture(1600, 1200, 24) { antiAliasing = 2 }; shot.Create();
            DrawEye(cam, null, shot, cam.transform.position, cam.transform.rotation, EyeProjection(-1.0f, 1.0f, -0.75f, 0.75f, cam.nearClipPlane, cam.farClipPlane));
            SaveRt(shot, "carousel");
            int near = 0, skinned = 0; foreach (var r in UnityEngine.Object.FindObjectsOfType<Renderer>()) { if (!r.enabled || (r.bounds.center - centre).sqrMagnitude > 60f * 60f) continue; near++; if (r.TryCast<SkinnedMeshRenderer>() != null) skinned++; }
            Log($"boss: {boss.gameObject.activeInHierarchy} centre {V(centre)}; renderers within 60: {near} ({skinned} skinned); all particle systems playing in the level: {UnityEngine.Object.FindObjectsOfType<ParticleSystem>().Count(x => x.isPlaying)}");
            yield return Measure("as the game has it", 2016, 2240, true, 6f);
            var psr = ps.Select(x => x.GetComponent<ParticleSystemRenderer>()).Where(r => r != null && r.enabled).ToList();
            foreach (var r in psr) r.enabled = false;
            foreach (var x in ps) x.Pause(true);
            yield return Measure("no particles", 2016, 2240, true, 6f);
            foreach (var r in psr) r.enabled = true;
            foreach (var x in ps) x.Play(true);
            var shadowed = allLights.Where(l => l.shadows != LightShadows.None).ToList();
            var was = shadowed.Select(l => l.shadows).ToList();
            foreach (var l in shadowed) l.shadows = LightShadows.None;
            yield return Measure("no light shadows", 2016, 2240, true, 6f);
            for (int i = 0; i < shadowed.Count; i++) shadowed[i].shadows = was[i];
            int px = QualitySettings.pixelLightCount;
            QualitySettings.pixelLightCount = 2;
            yield return Measure("2 pixel lights", 2016, 2240, true, 6f);
            QualitySettings.pixelLightCount = px;
            var bossLights = new List<Light>();
            foreach (var list in new[] { boss.m_TopLights, boss.m_BottomLights }) if (list != null) foreach (var go in list) if (go != null) bossLights.AddRange(go.GetComponentsInChildren<Light>(true).Where(l => l.enabled));
            Log($"  the boss's own lights on: {bossLights.Count} ({bossLights.Count(l => l.shadows != LightShadows.None)} with shadows, types {string.Join(",", bossLights.Select(l => l.type.ToString()).Distinct())})");
            foreach (var l in bossLights) l.enabled = false;
            yield return Measure("the boss's own lights off", 2016, 2240, true, 6f);
            foreach (var l in bossLights) l.enabled = true;
            Log("== done");
            yield return Wait(1f);
            Application.Quit();
        }

        /// <summary>Round 149: slot 3 saved in chapter 4 just before Ride Storage (Bertrum's carousel), at the room's cheat point.</summary>
        private static IEnumerator Round149()
        {
            Application.runInBackground = true;
            yield return LoadTestChapter("CH4");
            yield return Wait(8f);
            var gm = GameManager.Instance;
            var save = gm.GameData.CurrentSaveFile;
            var d = save.CH4Data;
            if (d == null) { d = new CH4DataVO(); save.CH4Data = d; }
            ObjectiveSaveDataVO Done(ObjectiveSaveDataVO o, bool started, bool complete) { o ??= new ObjectiveSaveDataVO(); o.IsStarted = started; o.IsComplete = complete; return o; }
            d.AccountingObjective = Done(d.AccountingObjective, true, true);
            d.BridgeMachineObjective = Done(d.BridgeMachineObjective, true, true);
            d.LostOnesObjective = Done(d.LostOnesObjective, true, true);
            d.VentObjective = Done(d.VentObjective, true, true);
            d.MapRoomObjective = Done(d.MapRoomObjective, true, true);
            d.WarehouseObjective = Done(d.WarehouseObjective, true, true);
            d.FairGamesObjective = Done(d.FairGamesObjective, true, true);
            d.ResearchObjective = Done(d.ResearchObjective, true, true);
            d.RideStorageObjective = Done(d.RideStorageObjective, true, false);
            d.MaintenanceObjective = Done(d.MaintenanceObjective, false, false);
            d.HauntedHouseObjective = Done(d.HauntedHouseObjective, false, false);
            save.CurrentChapter = 4;
            var room = Resources.FindObjectsOfTypeAll<CH4RideStorageController>().FirstOrDefault(x => ((Component)x).gameObject.scene.IsValid());
            foreach (var sp in Resources.FindObjectsOfTypeAll<PlayerSpawnNode>())
                if (((Component)sp).gameObject.scene.IsValid()) Log($"spawn node {PathOf(((Component)sp).transform)} {V(((Component)sp).transform.position)}");
            var pt = room != null && room.m_CheatPoint != null ? room.m_CheatPoint : ((Component)gm.Player).transform;
            Log($"Ride Storage cheat point {(room != null && room.m_CheatPoint != null ? V(room.m_CheatPoint.position) : "-")}, enter trigger {(room != null && room.m_StorageEnterTrigger != null ? V(((Component)room.m_StorageEnterTrigger).transform.position) : "-")}");
            var body = ((Component)gm.Player).transform;
            var cc = body.GetComponent<CharacterController>();
            if (cc != null) cc.enabled = false;
            body.SetPositionAndRotation(pt.position + Vector3.up * 0.1f, Quaternion.Euler(0f, pt.eulerAngles.y, 0f));
            if (cc != null) cc.enabled = true;
            yield return Wait(2f);
            d.PlayerPosition = new Vector3DataVO(pt.position);
            d.PlayerRotation = new Vector3DataVO(pt.eulerAngles);
            d.HasSaveData = true;
            try { gm.GameDataManager.Save(false, false); Log("saved"); } catch (Exception e) { Log("save " + e.Message); }
            yield return Wait(4f);
            Log("== done");
            yield return Wait(1f);
            Application.Quit();
        }

        private static Vector3 centreOf(CH4BertrumController b) => b.m_Center != null ? b.m_Center.position : ((Component)b).transform.position;

        /// <summary>Round 150: slot 3 (chapter 4, before Bertrum) loaded as Continue does; the tape played; the fight measured.</summary>
        private static IEnumerator Round150()
        {
            Application.runInBackground = true;
            yield return Wait(32f);
            UseTestSlot();
            SceneManager.LoadSceneAsync("CH4", LoadSceneMode.Single);
            for (float until = Time.realtimeSinceStartup + 150f; Time.realtimeSinceStartup < until;)
            {
                bool ready = false;
                try { var g = GameManager.Instance; ready = g != null && g.Player != null && g.CurrentChapter != null; } catch { }
                if (ready) break;
                yield return Wait(1f);
            }
            yield return Wait(20f);
            for (int s2 = 0; s2 < SceneManager.sceneCount; s2++) { var sc = SceneManager.GetSceneAt(s2); VRLaterChapters.OnSceneLoaded(sc); VRPerformance.OnSceneLoaded(sc); }
            var player = GameManager.Instance.Player;
            var body = ((Component)player).transform;
            if (VRRig.Head != null) VRRig.Head.position = body.position + Vector3.up * 5f;
            var boss = Resources.FindObjectsOfTypeAll<CH4BertrumController>().FirstOrDefault(x => ((Component)x).gameObject.scene.IsValid());
            Log($"loaded at {V(body.position)}; boss {(boss != null ? "found, active=" + boss.m_IsActive : "none")}; tape {(boss != null && boss.m_AudioLog != null ? PathOf(((Component)boss.m_AudioLog).transform) + " on=" + boss.m_AudioLog.Active : "-")}");
            if (boss == null || boss.m_AudioLog == null) { Application.Quit(); yield break; }
            try { GameOptions()?.UpdateQuality(2); } catch (Exception e) { Log("medium " + e.Message); }
            VRConfig.VRPerformance.Value = true; VRPostEffects.Apply();
            QualitySettings.vSyncCount = 0; Application.targetFrameRate = -1;
            // Walk up to the tape (the room's own triggers on the way), then press it.
            var tape = boss.m_AudioLog;
            var cc = body.GetComponent<CharacterController>();
            var to = ((Component)tape).transform.position;
            // Inside the storage room, past its doors, through the game's own "entered the room" step.
            var room = Resources.FindObjectsOfTypeAll<CH4RideStorageController>().FirstOrDefault(x => ((Component)x).gameObject.scene.IsValid());
            if (room != null)
            {
                foreach (var stepName in new[] { "lever", "enter" })
                {
                    try { if (stepName == "lever") room.HandleStorageLeverOnComplete(null, null); else room.HandleStorageEnterTriggerOnEnter(null, null); Log($"room: {stepName}"); }
                    catch (Exception e) { Log($"room {stepName}: {e.Message.Split((char)10)[0]}"); }
                    yield return Wait(2f);
                }
            }
            var inside = to + (((Component)boss).transform.position - to).normalized * 3f; inside.y = to.y;
            if (cc != null) cc.enabled = false;
            body.position = new Vector3(to.x, body.position.y, to.z) + (new Vector3(centreOf(boss).x, 0f, centreOf(boss).z) - new Vector3(to.x, 0f, to.z)).normalized * 4f;
            if (cc != null) cc.enabled = true;
            if (VRRig.Head != null) VRRig.Head.position = body.position + Vector3.up * 5f;
            yield return Wait(3f);
            Log($"by the tape: {V(body.position)}; tape on={tape.Active}; touch: {VRTouchables.DebugTouch(tape)}");
            if (!boss.m_IsActive)
            {
                try { tape.SetActive(true); } catch (Exception e) { Log("tape on " + e.Message.Split((char)10)[0]); }
                Log($"tape switched on={tape.Active}; touch again: {VRTouchables.DebugTouch(tape)}");
                try { tape.Interact(); Log("tape pressed directly"); } catch (Exception e) { Log("tape " + e.Message.Split((char)10)[0]); }
            }
            var centre = boss.m_Center != null ? boss.m_Center.position : ((Component)boss).transform.position;
            float startedAt = -1f;
            for (float t0 = Time.realtimeSinceStartup, e = 0f; e < 120f; e = Time.realtimeSinceStartup - t0)
            {
                if (VRRig.Head != null) VRRig.Head.position = body.position + Vector3.up * 5f;
                if (boss.m_IsActive && startedAt < 0f) { startedAt = e; Log($"  the fight began {e:F0} s after the tape"); }
                if (startedAt >= 0f && e - startedAt > 20f) break;
                if (e > 60f && startedAt < 0f) { try { boss.Activate(); Log("  no fight after 60 s: bertrum activated directly"); } catch (Exception ex) { Log("activate " + ex.Message.Split((char)10)[0]); } startedAt = e; }
                yield return Wait(1f);
            }
            Log($"bertrum active={boss.m_IsActive} phase {boss.m_CurrentPhase} riding={boss.m_IsRidingBert} player locked={player.isLocked}/{player.isMoveLocked} at {V(body.position)}");
            yield return Wait(8f);
            var cam = GameManager.Instance.GameCamera.Camera;
            cam.enabled = false;
            var look = (centre - body.position); look.y = 0f;
            cam.transform.position = body.position + Vector3.up * 5f;
            cam.transform.rotation = Quaternion.LookRotation(look.sqrMagnitude > 0.01f ? look : Vector3.forward);
            if (VRRig.Head != null) VRRig.Head.SetPositionAndRotation(cam.transform.position, cam.transform.rotation);
            yield return Wait(2f);
            var shot = new RenderTexture(1600, 1200, 24) { antiAliasing = 2 }; shot.Create();
            DrawEye(cam, null, shot, cam.transform.position, cam.transform.rotation, EyeProjection(-1.0f, 1.0f, -0.75f, 0.75f, cam.nearClipPlane, cam.farClipPlane));
            SaveRt(shot, "carousel_fight");
            var allPs = UnityEngine.Object.FindObjectsOfType<ParticleSystem>().Where(x => x.isPlaying || x.particleCount > 0).ToList();
            var allLights = UnityEngine.Object.FindObjectsOfType<Light>().Where(x => x.enabled).ToList();
            Log($"fight: {allPs.Count} particle systems going ({allPs.Sum(x => x.particleCount)} particles), {allLights.Count} lights on ({allLights.Count(l => l.shadows != LightShadows.None)} with shadows, {allLights.Count(l => l.type == LightType.Point)} point, {allLights.Count(l => l.type == LightType.Spot)} spot)");
            foreach (var g in allPs.GroupBy(x => System.Text.RegularExpressions.Regex.Replace(x.name, @" \(\d+\)", "")).OrderByDescending(g => g.Sum(x => x.particleCount)).Take(10))
                Log($"  particles x{g.Count()} {g.Key}: {g.Sum(x => x.particleCount)} live");
            yield return Measure("fight, as the game has it", 2016, 2240, true, 6f);
            var psr = allPs.Select(x => x.GetComponent<ParticleSystemRenderer>()).Where(r => r != null && r.enabled).ToList();
            foreach (var r in psr) r.enabled = false;
            yield return Measure("fight, no particles drawn", 2016, 2240, true, 6f);
            foreach (var r in psr) r.enabled = true;
            var shadowed = allLights.Where(l => l.shadows != LightShadows.None).ToList();
            var was = shadowed.Select(l => l.shadows).ToList();
            foreach (var l in shadowed) l.shadows = LightShadows.None;
            yield return Measure("fight, no light shadows", 2016, 2240, true, 6f);
            for (int i = 0; i < shadowed.Count; i++) shadowed[i].shadows = was[i];
            var bossLights = new List<Light>();
            foreach (var list in new[] { boss.m_TopLights, boss.m_BottomLights }) if (list != null) foreach (var go in list) if (go != null) bossLights.AddRange(go.GetComponentsInChildren<Light>(true).Where(l => l.enabled));
            Log($"  the boss's own lights on: {bossLights.Count} ({bossLights.Count(l => l.shadows != LightShadows.None)} with shadows)");
            foreach (var l in bossLights) l.enabled = false;
            yield return Measure("fight, the boss's own lights off", 2016, 2240, true, 6f);
            foreach (var l in bossLights) l.enabled = true;
            // The VR Optimizations scene changes: nearest shadow lights only, thinner smoke.
            for (float until = Time.realtimeSinceStartup + 2f; Time.realtimeSinceStartup < until;) { VRSceneOptimizations.Update(); yield return null; }
            Log($"VR Optimizations scene changes: {VRSceneOptimizations.DebugState()}");
            yield return Wait(4f); // the smoke thins out
            DrawEye(cam, null, shot, cam.transform.position, cam.transform.rotation, EyeProjection(-1.0f, 1.0f, -0.75f, 0.75f, cam.nearClipPlane, cam.farClipPlane));
            SaveRt(shot, "carousel_optimized");
            yield return Measure("with the VR Optimizations scene changes", 2016, 2240, true, 8f);
            VRConfig.VRPerformance.Value = false;
            for (float until = Time.realtimeSinceStartup + 1f; Time.realtimeSinceStartup < until;) { VRSceneOptimizations.Update(); yield return null; }
            Log($"turned off: {VRSceneOptimizations.DebugState()}");
            VRConfig.VRPerformance.Value = true;
            Log("== done");
            yield return Wait(1f);
            Application.Quit();
        }

        /// <summary>Round 151: the three-way VR Optimizations: the scene changes only in the carousel room on On.</summary>
        private static IEnumerator Round151()
        {
            Application.runInBackground = true;
            yield return Wait(32f);
            UseTestSlot();
            SceneManager.LoadSceneAsync("CH4", LoadSceneMode.Single);
            for (float until = Time.realtimeSinceStartup + 150f; Time.realtimeSinceStartup < until;)
            {
                bool ready = false;
                try { var g = GameManager.Instance; ready = g != null && g.Player != null && g.CurrentChapter != null; } catch { }
                if (ready) break;
                yield return Wait(1f);
            }
            yield return Wait(20f);
            VRSceneOptimizations.OnSceneLoaded();
            var body = ((Component)GameManager.Instance.Player).transform;
            var boss = Resources.FindObjectsOfTypeAll<CH4BertrumController>().FirstOrDefault(x => ((Component)x).gameObject.scene.IsValid());
            var tape = boss != null && boss.m_AudioLog != null ? ((Component)boss.m_AudioLog).transform.position : body.position;
            var spots = new (string name, Vector3 at)[]
            {
                ("cheat point", body.position + Vector3.up * 1.6f),
                ("by the tape", tape + Vector3.up * 1f),
                ("carousel centre", centreOf(boss) + Vector3.up * 2f),
                ("40 m away", centreOf(boss) + new Vector3(40f, 2f, 0f)),
                ("80 m away", centreOf(boss) + new Vector3(80f, 2f, 0f)),
                ("200 m away", centreOf(boss) + new Vector3(0f, 2f, 200f)),
            };
            foreach (int level in new[] { 1, 2, 0 })
            {
                VRConfig.VRPerformance.Value = level > 0; VRConfig.VRExtraOptimized.Value = level == 2;
                Log($"== level {level} ({VRConfig.OptimizationLevel})");
                foreach (var (name, at) in spots)
                {
                    for (float until = Time.realtimeSinceStartup + 1.2f; Time.realtimeSinceStartup < until;) { if (VRRig.Head != null) VRRig.Head.position = at; VRSceneOptimizations.Update(); yield return null; }
                    Log($"  {name} {V(at)}: {VRSceneOptimizations.DebugState()}");
                }
            }
            VRConfig.VRPerformance.Value = true; VRConfig.VRExtraOptimized.Value = false;
            Log("== done");
            yield return Wait(1f);
            Application.Quit();
        }

        /// <summary>Round 152: the VR Graphics page's rows as they read, and the VR Optimizations row stepped through.</summary>
        private static IEnumerator Round152()
        {
            Application.runInBackground = true;
            yield return LoadTestChapter("CH1");
            var gm = GameManager.Instance;
            try { gm.Pause(); } catch (Exception e) { Log("pause failed: " + e.Message); }
            yield return new WaitForSecondsRealtime(2f);
            OptionsMenuController options = null;
            try { gm.m_PauseMenu.ShowOptionsMenu(); options = gm.m_PauseMenu.m_OptionsMenuController; } catch (Exception e) { Log("options failed: " + e.Message); }
            yield return new WaitForSecondsRealtime(1.5f);
            MenuItemOption ours = null;
            try
            {
                options.ShowAdvancedMenu();
                foreach (var o in options.m_AdvancedMenuOptions)
                {
                    var texts = new StringBuilder();
                    foreach (var tmp in ((Component)o).GetComponentsInChildren<TMPro.TextMeshProUGUI>(true)) texts.Append('[').Append(tmp.text).Append(']');
                    Log($"  {o.m_labelTerm}: {texts}");
                    if (o.m_labelTerm == "BENDYVR_VR_PERFORMANCE") ours = o;
                }
            }
            catch (Exception e) { Log("advanced failed: " + e); }
            yield return new WaitForSecondsRealtime(1f);
            if (ours != null)
                for (int i = 0; i < 3; i++)
                {
                    try { options.CheckOptionsDirection(ours, true); } catch (Exception e) { Log("step " + e.Message); }
                    var texts = new StringBuilder();
                    foreach (var tmp in ((Component)ours).GetComponentsInChildren<TMPro.TextMeshProUGUI>(true)) texts.Append('[').Append(tmp.text).Append(']');
                    Log($"press {i + 1}: row reads {texts}; level {VRConfig.OptimizationLevel}");
                    yield return new WaitForSecondsRealtime(0.6f);
                }
            Log("== done");
            yield return Wait(1f);
            Application.Quit();
        }

        /// <summary>Round 153: walking on the chapter 5 boat whatever the game's locks; the quit-to-menu black is asked for.</summary>
        private static IEnumerator Round153()
        {
            Application.runInBackground = true;
            yield return LoadTestChapter("CH5");
            yield return Wait(8f);
            CH5DemonWorthy boat = null;
            foreach (var x in Resources.FindObjectsOfTypeAll<CH5DemonWorthy>()) if (((Component)x).gameObject.scene.IsValid()) { boat = x; break; }
            if (boat == null) { Log("no boat"); Application.Quit(); yield break; }
            var gm = GameManager.Instance;
            var player = gm.Player;
            var pt = ((Component)player).transform;
            var bt = boat.m_Content != null ? boat.m_Content : ((Component)boat).transform;
            try
            {
                var cc = pt.GetComponent<CharacterController>();
                cc.enabled = false; pt.position = bt.TransformPoint(new Vector3(0f, 2.3f, 0f)); cc.enabled = true;
                player.SetLock(false);
                boat.Activate(); boat.ActivateLever();
            }
            catch (Exception e) { Log("board " + e.Message); }
            yield return Wait(2f);
            IEnumerator Walk(string what, Func<bool> keepLocked)
            {
                try { var cc0 = pt.GetComponent<CharacterController>(); cc0.enabled = false; pt.position = bt.TransformPoint(new Vector3(0f, 2.3f, 0f)); cc0.enabled = true; } catch { }
                yield return null;
                var from = bt.InverseTransformPoint(pt.position);
                for (float until = Time.realtimeSinceStartup + 1.5f; Time.realtimeSinceStartup < until;)
                {
                    keepLocked?.Invoke();
                    VRInput.DebugMove = new Vector2(0f, 1f); VRInput.Move = VRInput.DebugMove.Value;
                    try { VRRig.DebugStepOrigin(); } catch (Exception e) { Log("step " + e.Message.Split((char)10)[0]); }
                    yield return null;
                }
                VRInput.DebugMove = null; VRInput.Move = Vector2.zero;
                var moved = bt.InverseTransformPoint(pt.position) - from; moved.y = 0f;
                Log($"{what}: walked {moved.magnitude:F2} m on the boat; on boat={VRRig.OnBoat} carried={(VRBoat.Carrying(pt) != null)} locked={player.isLocked} moveLocked={player.isMoveLocked} mode={VRRig.Mode}");
                yield return Wait(0.5f);
            }
            yield return Walk("free, before the ride", null);
            yield return Walk("walking stopped by the game, before the ride", () => { player._isMoveLocked_k__BackingField = true; return true; });
            yield return Walk("locked by the game, before the ride", () => { if (!player.isLocked) player.SetLock(true); return true; });
            try { player.SetLock(false); } catch { }
            Log("throttle: " + VRLevers.DebugPullPart(boat.m_Lever, 1f));
            yield return Wait(3f);
            yield return Walk("riding", null);
            yield return Walk("locked by the game, riding", () => { if (!player.isLocked) player.SetLock(true); return true; });
            try { player.SetLock(false); } catch { }
            yield return Walk("riding, back", null);
            // Off the boat, a lock still holds.
            try
            {
                var cc = pt.GetComponent<CharacterController>();
                cc.enabled = false; pt.SetParent(null, true); pt.position = ((Component)boat).transform.position + Vector3.up * 2f + ((Component)boat).transform.right * 30f; cc.enabled = true;
            }
            catch (Exception e) { Log("off " + e.Message); }
            yield return Wait(1f);
            var at = pt.position;
            for (float until = Time.realtimeSinceStartup + 1.5f; Time.realtimeSinceStartup < until;)
            {
                if (!player.isLocked) player.SetLock(true);
                VRInput.DebugMove = new Vector2(0f, 1f); VRInput.Move = VRInput.DebugMove.Value;
                try { VRRig.DebugStepOrigin(); } catch { }
                yield return null;
            }
            VRInput.DebugMove = null;
            var off = pt.position - at; off.y = 0f;
            Log($"off the boat, locked: moved {off.magnitude:F2} m (want 0); on boat={VRRig.OnBoat}");
            try { player.SetLock(false); } catch { }
            try { gm.Pause(); } catch (Exception e) { Log("pause " + e.Message); }
            yield return Wait(2f);
            Log("quitting to the menu");
            try { gm.m_PauseMenu.HandleQuitOKBtnOnClick(null, null); } catch (Exception e) { Log("quit " + e.Message); }
            yield return Wait(6f);
            Log("== done");
            yield return Wait(1f);
            Application.Quit();
        }

        /// <summary>Round 154: what holds Henry in place on the boat once the throttle is pulled.</summary>
        private static IEnumerator Round154()
        {
            Application.runInBackground = true;
            yield return LoadTestChapter("CH5");
            yield return Wait(8f);
            CH5DemonWorthy boat = null;
            foreach (var x in Resources.FindObjectsOfTypeAll<CH5DemonWorthy>()) if (((Component)x).gameObject.scene.IsValid()) { boat = x; break; }
            if (boat == null) { Log("no boat"); Application.Quit(); yield break; }
            var gm = GameManager.Instance;
            var player = gm.Player;
            var pt = ((Component)player).transform;
            var bt = boat.m_Content != null ? boat.m_Content : ((Component)boat).transform;
            var cc = pt.GetComponent<CharacterController>();
            try
            {
                cc.enabled = false; pt.position = bt.TransformPoint(new Vector3(0f, 2.3f, 0f)); cc.enabled = true;
                player.SetLock(false);
                boat.Activate(); boat.ActivateLever();
            }
            catch (Exception e) { Log("board " + e.Message); }
            yield return Wait(2f);
            Log("throttle: " + VRLevers.DebugPullPart(boat.m_Lever, 1f));
            for (int i = 0; i < 6; i++)
            {
                try { VRRig.DebugStepOrigin(); } catch { }
                Log($"t+{i * 0.5f:F1}: local {V(bt.InverseTransformPoint(pt.position))} parent {(pt.parent != null ? pt.parent.name : "-")} locked={player.isLocked}/{player.isMoveLocked} cc on={cc.enabled} | {VRRig.DebugMoveState()}");
                yield return Wait(0.5f);
            }
            // The body pushed by hand: does it stay where it is put?
            var before = bt.InverseTransformPoint(pt.position);
            try { cc.Move(bt.forward * 0.8f); } catch (Exception e) { Log("move " + e.Message); }
            var justAfter = bt.InverseTransformPoint(pt.position);
            yield return null; yield return null; yield return null;
            var later = bt.InverseTransformPoint(pt.position);
            Log($"pushed 0.8 m: {V(before)} -> {V(justAfter)} -> 3 frames later {V(later)}");
            // The stick, for 2 s, with the rig stepped.
            var from = bt.InverseTransformPoint(pt.position);
            for (float until = Time.realtimeSinceStartup + 2f; Time.realtimeSinceStartup < until;)
            {
                VRInput.DebugMove = new Vector2(0f, 1f); VRInput.Move = VRInput.DebugMove.Value;
                try { VRRig.DebugStepOrigin(); } catch (Exception e) { Log("step " + e.Message.Split((char)10)[0]); }
                yield return null;
            }
            VRInput.DebugMove = null;
            var moved = bt.InverseTransformPoint(pt.position) - from; moved.y = 0f;
            Log($"stick 2 s: walked {moved.magnitude:F2} m; {VRRig.DebugMoveState()} locked={player.isLocked}/{player.isMoveLocked}");
            Log($"move speed {player.m_MoveSpeed}");
            foreach (bool lockIt in new[] { false, true })
            {
                try { cc.enabled = false; pt.position = bt.TransformPoint(new Vector3(0f, 2.3f, 0f)); cc.enabled = true; } catch { }
                yield return null;
                var start = bt.InverseTransformPoint(pt.position);
                var side = VRRig.Head != null ? VRRig.Head.right : pt.right; side.y = 0f; side.Normalize();
                var startWorld = pt.position;
                for (float until = Time.realtimeSinceStartup + 1f; Time.realtimeSinceStartup < until;)
                {
                    if (lockIt && !player.isLocked) player.SetLock(true);
                    VRInput.DebugMove = new Vector2(1f, 0f); VRInput.Move = VRInput.DebugMove.Value;
                    try { VRRig.DebugStepOrigin(); } catch { }
                    pt.rotation = bt.rotation; // the game turning him back to face the bow
                    yield return null;
                }
                VRInput.DebugMove = null;
                var d = pt.position - startWorld; d.y = 0f;
                Log($"stick right 1 s, faced to the bow{(lockIt ? ", locked" : "")}: moved {d.magnitude:F2} m, {Vector3.Angle(d, side):F0} degrees off the stick's direction");
                try { player.SetLock(false); } catch { }
            }
            Log("== done");
            yield return Wait(1f);
            Application.Quit();
        }

        internal static class EndSpy
        {
            public static float Start;
            public static void Called(System.Reflection.MethodBase __originalMethod) { try { Log($"  t+{Time.realtimeSinceStartup - Start:F1} called {__originalMethod.DeclaringType.Name}.{__originalMethod.Name}"); } catch { } }
            public static void Install()
            {
                var h = BendyVRMod.HarmonyInstance;
                foreach (var t in new[] { typeof(JoeyApartmentController), typeof(CreditsScreenController), typeof(GameManager) })
                    foreach (var m in t.GetMethods(System.Reflection.BindingFlags.Public | System.Reflection.BindingFlags.Instance | System.Reflection.BindingFlags.DeclaredOnly))
                    {
                        if (m.IsSpecialName || m.Name == "Update" || m.Name.StartsWith("get_") || m.Name.StartsWith("set_") || m.IsGenericMethod || m.Name.EndsWith("b__33_4")) continue;
                        if (t == typeof(GameManager) && !System.Text.RegularExpressions.Regex.IsMatch(m.Name, "Load|Quit|Title|Menu|Scene|Restart|Credit|Chapter|Exit|Reset|Blocker|Fade|Player|Pause|Init|Objective")) continue;
                        try { h.Patch(m, prefix: new HarmonyLib.HarmonyMethod(typeof(EndSpy).GetMethod(nameof(Called)))); } catch (Exception e) { Log($"spy {m.Name}: {e.Message.Split((char)10)[0]}"); }
                    }
            }
        }

        /// <summary>Round 176: the apartment with chapter 1 loaded behind it, then the mod's own scene-load steps run on chapter 1 one by one (as in the headset): what each changes.</summary>
        /// <summary>Round 178: the apartment from the player's own eye, with and without its sleeping chapter 1, occlusion culling on and off: how much is drawn.</summary>
        /// <summary>Round 182: every image-effect profile loaded with the apartment and its sleeping chapter 1, and chapter 1's own cameras.</summary>
        private static IEnumerator Round182()
        {
            Application.runInBackground = true;
            yield return Wait(32f);
            UseTestSlot();
            if (FlagHas("ch1")) { yield return LoadTestChapter("CH1"); }
            else
            {
                SceneManager.LoadSceneAsync("Apartment", LoadSceneMode.Single);
                for (float until = Time.realtimeSinceStartup + 60f; Time.realtimeSinceStartup < until && !VREnding.DebugReady;) yield return Wait(1f);
            }
            yield return Wait(2f);
            foreach (var prof in Resources.FindObjectsOfTypeAll<UnityEngine.PostProcessing.PostProcessingProfile>())
                try { Log($"profile {prof.name}: grading={prof.colorGrading.enabled} bloom={prof.bloom.enabled} vignette={prof.vignette.enabled} grain={prof.grain.enabled} ao={prof.ambientOcclusion.enabled} lut={prof.userLut.enabled} lutTex={(prof.userLut.settings.lut != null ? prof.userLut.settings.lut.name : "-")}"); } catch (Exception e) { Log("profile " + e.Message); }
            foreach (var pp in Resources.FindObjectsOfTypeAll<UnityEngine.PostProcessing.PostProcessingBehaviour>())
                try { Log($"behaviour on {PathOf(pp.transform)} scene '{pp.gameObject.scene.name}' profile {(pp.profile != null ? pp.profile.name : "-")}"); } catch { }
            void Dump()
            {
                foreach (var prof in Resources.FindObjectsOfTypeAll<UnityEngine.PostProcessing.PostProcessingProfile>())
                {
                    if (!prof.name.Contains("ColorFX")) continue;
                    try
                    {
                        var g = prof.colorGrading.settings; var b = prof.bloom.settings;
                        Log($"{prof.name} tonemap {g.tonemapping.tonemapper} exp {g.basic.postExposure:F3} temp {g.basic.temperature:F3} tint {g.basic.tint:F3} hue {g.basic.hueShift:F3} sat {g.basic.saturation:F3} contrast {g.basic.contrast:F3}");
                        Log($"   mixer R({g.channelMixer.red}) G({g.channelMixer.green}) B({g.channelMixer.blue}); wheels mode {g.colorWheels.mode} lin lift {g.colorWheels.linear.lift} gamma {g.colorWheels.linear.gamma} gain {g.colorWheels.linear.gain}; log slope {g.colorWheels.log.slope} power {g.colorWheels.log.power} offset {g.colorWheels.log.offset}");
                        Log($"   bloom intensity {b.bloom.intensity:F3} threshold {b.bloom.threshold:F3} soft {b.bloom.softKnee:F3} radius {b.bloom.radius:F3} anti flicker {b.bloom.antiFlicker}; dirt {b.lensDirt.intensity:F3}");
                    }
                    catch (Exception e) { Log("dump " + e.Message.Split((char)10)[0]); }
                }
            }
            Dump();
            if (FlagHas("ch1"))
            {
                SceneManager.LoadSceneAsync("Apartment", LoadSceneMode.Single);
                for (float until = Time.realtimeSinceStartup + 60f; Time.realtimeSinceStartup < until && !VREnding.DebugReady;) yield return Wait(1f);
                yield return Wait(2f);
                Log("-- apartment");
                Dump();
            }
            Log("== done");
            yield return Wait(1f);
            Application.Quit();
        }

        /// <summary>Round 181: the ending's fixes: the shelf holds things, chapter 1's own image effects through the door,
        /// the film's curved screen, Joey hidden; and chapter 1 through the door beside chapter 1 on its own.</summary>
        private static IEnumerator Round181()
        {
            Application.runInBackground = true;
            yield return Wait(32f);
            UseTestSlot();
            SceneManager.LoadSceneAsync("Apartment", LoadSceneMode.Single);
            for (float until = Time.realtimeSinceStartup + 60f; Time.realtimeSinceStartup < until && !VREnding.DebugReady;) yield return Wait(1f);
            yield return Wait(2f);
            var jc = UnityEngine.Object.FindObjectOfType<JoeyApartmentController>();
            var gm = GameManager.Instance;
            string Prof(Camera c) { try { var pp = c.GetComponent<UnityEngine.PostProcessing.PostProcessingBehaviour>(); return pp == null ? "no pp" : $"pp '{pp.name}' profile {(pp.profile != null ? pp.profile.name : "none")} on={pp.enabled}"; } catch { return "?"; } }
            // the shelf: a ball dropped onto it
            GameObject ball = null;
            try
            {
                var top = GameObject.Find("BendyVR_ShelfTop");
                Log($"shelf top {(top != null ? Box(top.GetComponent<Collider>().bounds) : "MISSING")}");
                var drop = new Vector3(-29.2f, 9.5f, 29.85f);
                for (float x = -31.4f; x <= -28.6f; x += 0.1f)
                    if (Physics.Raycast(new Vector3(x, 9.5f, 29.85f), Vector3.down, out var h, 5f, ~0, QueryTriggerInteraction.Ignore) && h.collider.name == "BendyVR_ShelfTop") { drop = new Vector3(x, 9.5f, 29.85f); break; }
                Log($"ball dropped at {V(drop)}");
                ball = GameObject.CreatePrimitive(PrimitiveType.Cube);
                ball.transform.localScale = Vector3.one * 0.3f;
                ball.transform.position = drop;
                ball.AddComponent<Rigidbody>();
            }
            catch (Exception e) { Log("shelf " + e.Message); }
            yield return Wait(3f);
            try { Log($"ball after 3 s at {V(ball.transform.position)} (shelf top 8.21: resting there means solid)"); } catch { }
            var cam = gm.GameCamera.Camera;
            Log($"apartment camera {cam.name}: {Prof(cam)}; weapon camera {(gm.GameCamera.WeaponCamera != null ? gm.GameCamera.WeaponCamera.name + ": " + Prof(gm.GameCamera.WeaponCamera) : "-")}");
            var ch1 = SceneManager.GetSceneByName("CH1");
            foreach (var root in ch1.GetRootGameObjects())
                foreach (var pp in root.GetComponentsInChildren<UnityEngine.PostProcessing.PostProcessingBehaviour>(true))
                    Log($"chapter 1 has {PathOf(pp.transform)}: profile {(pp.profile != null ? pp.profile.name : "none")}");
            var rt = new RenderTexture(960, 540, 24); rt.Create();
            var p0 = EyeProjection(-1f, 1f, -0.5625f, 0.5625f, 0.05f, 1000f);
            var views = new List<(Vector3, Quaternion)>();
            try
            {
                var pt = ((Component)gm.Player).transform; var cc = pt.GetComponent<CharacterController>();
                cc.enabled = false; pt.position = ((Component)jc.m_AnimationTrigger).transform.position; cc.enabled = true;
                jc.HandleAnimationTriggerOnEnter(null, null);
            }
            catch (Exception e) { Log("trigger " + e.Message.Split((char)10)[0]); }
            for (float until = Time.realtimeSinceStartup + 150f; Time.realtimeSinceStartup < until && !VREnding.Portal;) yield return null;
            float start = Time.realtimeSinceStartup, next = 0f;
            bool filmShot = false;
            while (Time.realtimeSinceStartup - start < 150f && !filmShot)
            {
                var ct = cam.transform;
                if (VRRig.Head != null) VRRig.Head.SetPositionAndRotation(ct.position, ct.rotation);
                VREnding.Update();
                float t = Time.realtimeSinceStartup - start;
                if (VREnding.Through && !VREnding.FilmVoid && t >= next && views.Count < 6)
                {
                    next = t + 3f;
                    if (views.Count == 0) Log($"through: camera {Prof(cam)}");
                    var eye = VREnding.Map(ct.position);
                    var rot = VREnding.MapRotation(Quaternion.LookRotation(Vector3.ProjectOnPlane(ct.forward, Vector3.up)));
                    foreach (var turn in new[] { 0f, 90f, -90f })
                    {
                        var r2 = Quaternion.Euler(0f, turn, 0f) * rot;
                        var lp = cam.transform.localPosition; var lr = cam.transform.localRotation;
                        DrawEye(cam, null, rt, eye, r2, p0);
                        cam.transform.localPosition = lp; cam.transform.localRotation = lr;
                        SaveRt(rt, $"thru_{views.Count:D2}_{(int)turn}");
                        views.Add((eye, r2));
                    }
                }
                if (VREnding.FilmVoid && t >= next)
                {
                    next = t + 8f;
                    try
                    {
                        var film = GameObject.Find("BendyVR_EndingFilm");
                        var scr = film.transform.Find("Screen").GetComponent<MeshRenderer>();
                        Log($"film screen {Box(scr.bounds)} head {V(VRRig.Head.position)}");
                        int mask = cam.cullingMask; var clear = cam.clearFlags;
                        cam.cullingMask = 1 << VREnding.FilmLayer; cam.clearFlags = CameraClearFlags.SolidColor;
                        var lp = cam.transform.localPosition; var lr = cam.transform.localRotation;
                        DrawEye(cam, null, rt, VRRig.Head.position, film.transform.rotation, EyeProjection(-1.4f, 1.4f, -0.79f, 0.79f, 0.05f, 1000f));
                        cam.transform.localPosition = lp; cam.transform.localRotation = lr;
                        cam.cullingMask = mask; cam.clearFlags = clear;
                        SaveRt(rt, $"film_{(int)t}");
                        if (t > 40f) filmShot = true;
                    }
                    catch (Exception e) { Log("film " + e.Message.Split((char)10)[0]); filmShot = true; }
                }
                yield return null;
            }
            try
            {
                VREnding.HideJoey(jc);
                int off = 0, all = 0;
                foreach (var r in ((Component)jc.m_JoeyAnimation).transform.parent.GetComponentsInChildren<Renderer>(true)) { all++; if (r.forceRenderingOff) off++; }
                Log($"joey: {off} of {all} parts not drawn");
            }
            catch (Exception e) { Log("joey " + e.Message); }
            Log($"{views.Count} views through the door; now chapter 1 on its own");
            SceneManager.LoadSceneAsync("CH1", LoadSceneMode.Single);
            for (float until = Time.realtimeSinceStartup + 120f; Time.realtimeSinceStartup < until;)
            {
                bool ready = false;
                try { ready = GameManager.Instance.Player != null && GameManager.Instance.CurrentChapter != null; } catch { }
                if (ready) break;
                yield return Wait(1f);
            }
            yield return Wait(6f);
            cam = GameManager.Instance.GameCamera.Camera;
            Log($"chapter 1 on its own: camera {cam.name} {Prof(cam)}");
            rt = new RenderTexture(960, 540, 24); rt.Create(); // the old one went with the scenes
            for (int i = 0; i < views.Count; i++)
            {
                var lp = cam.transform.localPosition; var lr = cam.transform.localRotation;
                DrawEye(cam, null, rt, views[i].Item1, views[i].Item2, p0);
                cam.transform.localPosition = lp; cam.transform.localRotation = lr;
                SaveRt(rt, $"ref_{i / 3:D2}_{(i % 3 == 0 ? 0 : i % 3 == 1 ? 90 : -90)}");
            }
            Log("== done");
            yield return Wait(1f);
            Application.Quit();
        }

        /// <summary>
        /// Round 187: the credits skipped only by a trigger held five seconds: a quick press does nothing, the bar
        /// fills while held (pictured), and the full hold skips them.
        /// </summary>
        /// <summary>Round 189: the ending played to the end of the credits (the unlock card up), then skipped by a held trigger: where you end up.</summary>
        private static IEnumerator Round189()
        {
            Application.runInBackground = true;
            yield return Wait(32f);
            UseTestSlot();
            SceneManager.LoadSceneAsync("Apartment", LoadSceneMode.Single);
            for (float until = Time.realtimeSinceStartup + 60f; Time.realtimeSinceStartup < until && !VREnding.DebugReady;) yield return Wait(1f);
            yield return Wait(2f);
            var jc = UnityEngine.Object.FindObjectOfType<JoeyApartmentController>();
            var gm = GameManager.Instance;
            if (FlagHas("card"))
            {
                // As a first finish: the Seeing Tool card shows after the credits (slot 3, in memory).
                try { var f = GameManager.Instance.GameData.CurrentSaveFile; Log($"save: id {f.ID} complete count {f.CompleteCount} new game plus {f.IsNewGamePlus}"); f.CompleteCount = 0; f.IsNewGamePlus = false; }
                catch (Exception e) { Log("save " + e.Message.Split((char)10)[0]); }
            }
            string St()
            {
                string sc = "";
                for (int i = 0; i < SceneManager.sceneCount; i++) sc += SceneManager.GetSceneAt(i).name + " ";
                string pl = "-";
                try { pl = $"locked={gm.Player.isLocked}/{gm.Player.isMoveLocked} at {V(((Component)gm.Player).transform.position)}"; } catch { }
                string cr = "-";
                try { var c = UnityEngine.Object.FindObjectOfType<CreditsScreenController>(); if (c != null) cr = $"canQuit={c.m_CanQuit}/{c.m_CanActuallyQuit} quitting={c.m_IsQuitting} unlock alpha={(c.m_UnlockCanvasGroup != null ? c.m_UnlockCanvasGroup.alpha : -1):F2}"; } catch { }
                return $"scenes [{sc}] active {SceneManager.GetActiveScene().name} | player {pl} | credits {cr} | vr credits {VRCredits.Active} | {VREnding.DebugState}";
            }
            try
            {
                var pt = ((Component)gm.Player).transform; var cc = pt.GetComponent<CharacterController>();
                cc.enabled = false; pt.position = ((Component)jc.m_AnimationTrigger).transform.position; cc.enabled = true;
                jc.HandleAnimationTriggerOnEnter(null, null);
            }
            catch (Exception e) { Log("trigger " + e.Message.Split((char)10)[0]); }
            for (float until = Time.realtimeSinceStartup + 150f; Time.realtimeSinceStartup < until && !VREnding.Portal;) yield return null;
            Log("door opening: " + St());
            var cam = gm.GameCamera.Camera;
            for (float until = Time.realtimeSinceStartup + 90f; Time.realtimeSinceStartup < until && !VREnding.FilmVoid;)
            {
                var ct = cam.transform;
                if (VRRig.Head != null) VRRig.Head.SetPositionAndRotation(ct.position, ct.rotation);
                yield return null;
            }
            Log("film: " + St());
            for (float until = Time.realtimeSinceStartup + 400f; Time.realtimeSinceStartup < until && !VRCredits.Active;) yield return Wait(0.5f);
            Log("credits: " + St());
            // To the end, as you watched them: the unlock card shown.
            for (float until = Time.realtimeSinceStartup + 400f; Time.realtimeSinceStartup < until && VRCredits.Active;)
            {
                CreditsScreenController c = null;
                try { c = UnityEngine.Object.FindObjectOfType<CreditsScreenController>(); } catch { }
                if (!FlagHas("nohold") && c != null && c.m_ScrollView != null && c.m_ScrollView.verticalNormalizedPosition < 0.6f) break; // skipped part way, as a player would
                try { if (c != null) Log($"  scroll {(c.m_ScrollView != null ? c.m_ScrollView.verticalNormalizedPosition : -1):F3} credits alpha {(c.m_CreditsCanvasGroup != null ? c.m_CreditsCanvasGroup.alpha : -1):F2} unlock {(c.m_UnlockCanvasGroup != null ? c.m_UnlockCanvasGroup.alpha : -1):F2} canQuit={c.m_CanQuit}/{c.m_CanActuallyQuit}"); } catch { }
                yield return Wait(2f);
            }
            Log("unlock card up: " + St());
            if (FlagHas("card"))
            {
                VRSkipHold.DebugHold = true;
                for (float until = Time.realtimeSinceStartup + 6f; Time.realtimeSinceStartup < until;) { VRSkipHold.Update(); VRCredits.Update(); yield return null; }
                VRSkipHold.DebugHold = false;
                bool pressed = false, dumped = false, shot = false, shotSaved = false; float shotAt = 0f;
                for (float until = Time.realtimeSinceStartup + 75f, next = 0f; Time.realtimeSinceStartup < until;)
                {
                    VRSkipHold.Update(); VRCredits.Update();
                    if (Time.realtimeSinceStartup >= next)
                    {
                        next = Time.realtimeSinceStartup + 1f;
                        string cs = "none";
                        try
                        {
                            foreach (var c in Resources.FindObjectsOfTypeAll<CreditsScreenController>())
                            {
                                if (!((Component)c).gameObject.scene.IsValid()) continue;
                                var g = c.m_UnlockCanvasGroup;
                                cs = $"{c.name} on={((Component)c).gameObject.activeInHierarchy} quitting={c.m_IsQuitting} canQuit={c.m_CanQuit}/{c.m_CanActuallyQuit} card {(g != null ? g.name + " on=" + g.gameObject.activeInHierarchy + " alpha=" + g.alpha.ToString("F2") : "-")} credits alpha {(c.m_CreditsCanvasGroup != null ? c.m_CreditsCanvasGroup.alpha : -1):F2}";
                            }
                        }
                        catch (Exception e) { cs = "err " + e.Message.Split((char)10)[0]; }
                        Log($"  t{Time.realtimeSinceStartup:F0}: {cs} | awaiting={VRCredits.AwaitingPress} completed={VRCredits.Completed} vr credits={VRCredits.Active} title={(UnityEngine.Object.FindObjectOfType<TitleScreenController>() != null)} stage={MenuStage.Active}");
                        if (!dumped && VRCredits.AwaitingPress)
                        {
                            dumped = true;
                            foreach (var c in Resources.FindObjectsOfTypeAll<CreditsScreenController>())
                            {
                                if (!((Component)c).gameObject.scene.IsValid()) continue;
                                foreach (var (label, go) in new[] { ("keyboard", c.m_Keyboard), ("controller", c.m_Controller) })
                                {
                                    if (go == null) { Log($"  {label}: none"); continue; }
                                    foreach (var t in go.GetComponentsInChildren<Transform>(true))
                                    {
                                        string comps = "";
                                        foreach (var k in t.GetComponents<Component>()) comps += k.GetIl2CppType().Name + " ";
                                        string extra = "";
                                        var tmp = t.GetComponent<TMPro.TextMeshProUGUI>(); if (tmp != null) extra += $" text '{tmp.text}' font {tmp.font?.name} size {tmp.fontSize} colour {tmp.color}";
                                        var img = t.GetComponent<UnityEngine.UI.Image>(); if (img != null) extra += $" sprite {img.sprite?.name} colour {img.color}";
                                        var rtf = t as RectTransform; if (rtf != null) extra += $" rect {rtf.rect.size}";
                                        Log($"  {label}: {PathOf(t)} on={t.gameObject.activeInHierarchy} [{comps}]{extra}");
                                    }
                                }
                            }
                        }
                        if (dumped && !shot && VRCredits.AwaitingPress)
                        {
                            shot = true;
                            try
                            {
                                // The test's own starting menu never closed (it loads the ending directly): hidden for the picture.
                                foreach (var ti in Resources.FindObjectsOfTypeAll<TitleScreenController>())
                                    if (((Component)ti).gameObject.scene.IsValid()) ((Component)ti).gameObject.SetActive(false);
                                var lab = GameObject.Find("BendyVR_TriggerPrompt");
                                var tm = lab != null ? lab.GetComponent<TMPro.TextMeshProUGUI>() : null;
                                Log($"  label: {(tm != null ? $"'{tm.text}' on={lab.activeInHierarchy} enabled={tm.enabled} font {tm.font?.name} size {tm.fontSize} rect {lab.GetComponent<RectTransform>().rect.size} at {lab.GetComponent<RectTransform>().anchoredPosition}" : "missing")}");
                                foreach (var c in Resources.FindObjectsOfTypeAll<CreditsScreenController>())
                                    if (((Component)c).gameObject.scene.IsValid() && c.m_Keyboard != null) Log($"  space key picture shown={c.m_Keyboard.GetComponent<UnityEngine.UI.Image>().enabled}, rect {c.m_Keyboard.GetComponent<RectTransform>().rect.size}");
                            }
                            catch (Exception e) { Log("  label " + e.Message.Split((char)10)[0]); }
                            next = Time.realtimeSinceStartup + 0.3f; shotAt = Time.realtimeSinceStartup + 0.2f;
                        }
                        if (shot && !shotSaved && Time.realtimeSinceStartup >= shotAt)
                        {
                            shotSaved = true;
                            try { VRUI.RenderPanels(); SaveRt(VRUI.UiTexture, "card_prompt"); Log("  card picture saved"); } catch (Exception e) { Log("  shot " + e.Message.Split((char)10)[0]); }
                        }
                        if (!pressed && Time.realtimeSinceStartup > until - 60f && VRCredits.AwaitingPress) { pressed = true; VRSkipHold.DebugCardPress = true; Log("  pressing trigger on the card"); }
                    }
                    yield return null;
                }
                Log("== done"); yield return Wait(1f); Application.Quit(); yield break;
            }
            VRSkipHold.DebugHold = !FlagHas("nohold");
            string lastSc = null; IntPtr lastTitle = (IntPtr)(-1); int fr = 0;
            void Watch()
            {
                fr++;
                string sc = "";
                for (int q = 0; q < SceneManager.sceneCount; q++) { var sq = SceneManager.GetSceneAt(q); sc += sq.name + (sq.isLoaded ? "" : "(loading)") + " "; }
                IntPtr tp = IntPtr.Zero;
                try { var ti = UnityEngine.Object.FindObjectOfType<TitleScreenController>(true); if (ti != null) tp = ti.Pointer; } catch { }
                if (sc != lastSc || tp != lastTitle) { Log($"  frame {fr} t={Time.realtimeSinceStartup:F2}: scenes [{sc}] title {tp} stage={MenuStage.Active} credits={VRCredits.Active}"); lastSc = sc; lastTitle = tp; }
            }
            for (float until = Time.realtimeSinceStartup + 7f; Time.realtimeSinceStartup < until && VRCredits.Active;) { VRSkipHold.Update(); VRCredits.Update(); Watch(); yield return null; }
            for (int k = 0; k < 240; k++)
            {
                VRSkipHold.Update(); Watch();
                if (k % 10 == 0) { TitleScreenController ti = null; try { ti = UnityEngine.Object.FindObjectOfType<TitleScreenController>(); } catch { } Log($"  f{k}: quit sent={VRCredits.QuitSent} quitting={VRCredits.Quitting} credits={VRCredits.Active} title={(ti != null)} stage={MenuStage.Active}"); }
                yield return null;
            }
            VRSkipHold.DebugHold = false;
            Log("held: " + St());
            var eye = new GameObject("TestEye").AddComponent<Camera>();
            UnityEngine.Object.DontDestroyOnLoad(eye.gameObject);
            eye.enabled = false;
            var rt = new RenderTexture(800, 600, 24) { hideFlags = HideFlags.DontUnloadUnusedAsset }; rt.Create();
            var proj = EyeProjection(-1.2f, 1.2f, -0.9f, 0.9f, 0.05f, 500f);
            for (int i = 0; i < 8; i++)
            {
                yield return Wait(4f);
                TitleScreenController title = null;
                try { title = UnityEngine.Object.FindObjectOfType<TitleScreenController>(); } catch { }
                Log($"+{(i + 1) * 4} s: title={(title != null)} stage={MenuStage.Active} black={VRSystem.HoldBlack} laser={VRUI.LaserActive} | " + St());
                if (i == 3 || i == 7)
                {
                    try
                    {
                        VRUI.RenderPanels();
                        var head = VRRig.Head != null ? VRRig.Head : eye.transform;
                        DrawEye(eye, null, rt, head.position, head.rotation, proj);
                        SaveRt(rt, $"after_credits_{i}");
                    }
                    catch (Exception e) { Log("shot " + e.Message.Split((char)10)[0]); }
                }
            }
            Log("== done");
            yield return Wait(1f);
            Application.Quit();
        }

        /// <summary>Round 188: chapter 4's haunted house ride to its end: whether the ride still holds you (no crouching) after.</summary>
        private static IEnumerator Round188()
        {
            Application.runInBackground = true;
            yield return LoadTestChapter("CH4");
            yield return Wait(6f);
            var hh = Resources.FindObjectsOfTypeAll<CH4HauntedHouseController>().FirstOrDefault(x => ((Component)x).gameObject.scene.IsValid());
            if (hh == null || hh.m_Cart == null) { Log("no haunted house"); Log("== done"); yield return Wait(1f); Application.Quit(); yield break; }
            var ride = hh.m_Cart;
            var player = GameManager.Instance.Player;
            for (var p2 = ((Component)ride).transform; p2 != null; p2 = p2.parent) if (!p2.gameObject.activeSelf) p2.gameObject.SetActive(true);
            try { hh.Activate(); } catch (Exception e) { Log("activate " + e.Message.Split((char)10)[0]); }
            TeleportPlayer(player, ride.m_CameraPoint.position);
            yield return Wait(1f);
            try { ride.SetActive(true); ride.m_Interactable.SetActive(true); ride.m_Interactable.Interact(); } catch (Exception e) { Log("interact " + e.Message.Split((char)10)[0]); }
            for (float until = Time.realtimeSinceStartup + 30f; Time.realtimeSinceStartup < until && !VRRig.Confined;) yield return Wait(0.5f);
            Log($"riding: in cart={ride.IsInCart} confined={VRRig.Confined}");
            bool wasConfined = VRRig.Confined;
            float t0 = Time.realtimeSinceStartup;
            var ct = ((Component)ride).transform; var at0 = ct.position;
            yield return Wait(10f);
            Log($"cart moved {Vector3.Distance(at0, ct.position):F1} in 10 s; ending the ride as the game does");
            try { hh.CartRideOnComplete(); } catch (Exception e) { Log("complete " + e.Message.Split((char)10)[0]); }
            yield return Wait(1f);
            Log($"after {Time.realtimeSinceStartup - t0:F0} s: in cart={ride.IsInCart} confined={VRRig.Confined} (was {wasConfined}) locked={player.isLocked}");
            yield return Wait(5f);
            Log($"5 s later: in cart={ride.IsInCart} confined={VRRig.Confined} locked={player.isLocked}; {VRRig.DebugView}");
            Log("== done");
            yield return Wait(1f);
            Application.Quit();
        }

        private static IEnumerator Round187()
        {
            Application.runInBackground = true;
            yield return Wait(32f);
            var eye = new GameObject("TestEye").AddComponent<Camera>();
            UnityEngine.Object.DontDestroyOnLoad(eye.gameObject);
            eye.enabled = false;
            var rt = new RenderTexture(800, 600, 24) { hideFlags = HideFlags.DontUnloadUnusedAsset }; rt.Create();
            var proj = EyeProjection(-1.2f, 1.2f, -0.9f, 0.9f, 0.05f, 500f);
            try { GameManager.Instance.ShowCredits(); } catch (Exception e) { Log("ShowCredits " + e.Message); }
            for (float until = Time.realtimeSinceStartup + 20f; Time.realtimeSinceStartup < until && !VRCredits.Active;) yield return null;
            Log($"credits up: {VRCredits.Active}");
            // Does the rig run the hold by itself here, or must the test step it?
            float probe = Time.realtimeSinceStartup;
            VRSkipHold.DebugHold = true;
            for (int i = 0; i < 30; i++) yield return null;
            VRSkipHold.DebugHold = false;
            bool manual = VRSkipHold.DebugState().StartsWith("held 0.00");
            Log($"rig steps the hold itself: {!manual}");
            yield return null; if (manual) VRSkipHold.Update();
            IEnumerator Hold(float seconds, string shotAt)
            {
                float s0 = Time.realtimeSinceStartup; bool shot = false;
                VRSkipHold.DebugHold = true;
                while (Time.realtimeSinceStartup - s0 < seconds && VRCredits.Active)
                {
                    VRUI.RenderPanels();
                    if (manual) VRSkipHold.Update();
                    VRCredits.Update();
                    if (shotAt != null && !shot && Time.realtimeSinceStartup - s0 > 2.5f)
                    {
                        shot = true;
                        Log("at 2.5 s: " + VRSkipHold.DebugState());
                        var head = VRRig.Head != null ? VRRig.Head : eye.transform;
                        VRCredits.BeforeEyes(eye);
                        try { DrawEye(eye, null, rt, head.position, head.rotation * Quaternion.Euler(12f, 0f, 0f), proj); }
                        finally { VRCredits.AfterEyes(eye); }
                        SaveRt(rt, shotAt);
                    }
                    yield return null;
                }
                VRSkipHold.DebugHold = false;
                for (int i = 0; i < 3; i++) { if (manual) VRSkipHold.Update(); VRCredits.Update(); yield return null; }
            }
            string Q0() { try { var c = UnityEngine.Object.FindObjectOfType<CreditsScreenController>(); return c == null ? "no credits" : $"canQuit={c.m_CanQuit} canActuallyQuit={c.m_CanActuallyQuit} quitting={c.m_IsQuitting}"; } catch (Exception e) { return e.Message; } }
            Log("before: " + Q0());
            yield return Hold(0.4f, null);
            yield return Wait(2f);
            Log($"after a quick press: credits still on {VRCredits.Active} (want True); {VRSkipHold.DebugState()}");
            yield return Hold(2f, null);
            Log($"after 2 s held and let go: credits still on {VRCredits.Active} (want True); {VRSkipHold.DebugState()}");
            yield return Hold(6f, "skip_bar");
            Log("just after the hold: " + Q0());
            for (float until = Time.realtimeSinceStartup + 20f; Time.realtimeSinceStartup < until && VRCredits.Active;) { VRCredits.Update(); yield return null; }
            string Q() { try { var c = UnityEngine.Object.FindObjectOfType<CreditsScreenController>(); return c == null ? "no credits" : $"canQuit={c.m_CanQuit} canActuallyQuit={c.m_CanActuallyQuit} quitting={c.m_IsQuitting} keyboard={(c.m_Keyboard != null && c.m_Keyboard.activeInHierarchy)} controller={(c.m_Controller != null && c.m_Controller.activeInHierarchy)}"; } catch (Exception e) { return e.Message; } }
            Log($"after a 5 s hold: credits still on {VRCredits.Active} (want False); {Q()}");
            yield return Hold(6f, null);
            for (float until = Time.realtimeSinceStartup + 5f; Time.realtimeSinceStartup < until && VRCredits.Active;) { VRCredits.Update(); yield return null; }
            Log($"after a second 5 s hold: credits still on {VRCredits.Active}; {Q()}");
            Log("== done");
            yield return Wait(1f);
            Application.Quit();
        }

        /// <summary>
        /// Round 186: the chapter 1 generator batteries collected out of order (the second first, the first still
        /// lying in the level) and put in at once: which battery ends up in each slot, and is it drawn.
        /// </summary>
        private static IEnumerator Round186()
        {
            Application.runInBackground = true;
            yield return LoadTestChapter("CH1");
            yield return Wait(4f);
            var reveal = Resources.FindObjectsOfTypeAll<CH1InkMachineRevealController>().FirstOrDefault(x => ((Component)x).gameObject.scene.IsValid());
            if (reveal == null) { Log("no generator"); Application.Quit(); yield break; }
            try { reveal.InternalActivate(); Log("generator activated"); } catch (Exception e) { Log("activate " + e.Message.Split((char)10)[0]); }
            // The batteries and slots switched on as the game does once the generator is reached.
            try
            {
                foreach (var bb in reveal.m_Batteries) if (bb != null && !bb.Active) bb.SetActive(true);
                foreach (var ss in reveal.m_BatterySlots) if (ss != null && ss.Slot != null && !ss.Slot.Active) ss.Slot.SetActive(true);
            }
            catch (Exception e) { Log("switch on " + e.Message.Split((char)10)[0]); }
            yield return Wait(2f);
            void Show(string when)
            {
                var sb = new StringBuilder(when + ":");
                for (int i = 0; i < reveal.m_Batteries.Count; i++)
                {
                    var b = reveal.m_Batteries[i]; if (b == null) continue;
                    var t = ((Component)b).transform;
                    int drawn = 0; foreach (var r in t.GetComponentsInChildren<Renderer>(true)) if (r.enabled && r.gameObject.activeInHierarchy) drawn++;
                    sb.Append($" battery{i} {V(t.position)} active={t.gameObject.activeInHierarchy} drawn={drawn};");
                }
                for (int i = 0; i < reveal.m_BatterySlots.Count; i++)
                {
                    var s = reveal.m_BatterySlots[i]; if (s == null) continue;
                    sb.Append($" slot{i} end {V(s.EndPos.position)} ready={s.Slot.Active};");
                }
                sb.Append($" collected {reveal.m_CollectedBatteries.Count} count {reveal.m_BatteryCount}");
                Log(sb.ToString());
            }
            Show("start");
            for (int round = 0; round < 2; round++)
            {
                int which = round == 0 ? 1 : 0;
                Log($"collect battery{which}: {VRRegularInteractables.DebugCollect(reveal.m_Batteries[which])}");
                // The generator's own handlers are not hooked up without its start: called as the events would.
                try { reveal.HandleBatteryOnInteracted(reveal.m_Batteries[which], null); } catch (Exception e) { Log("collect handler " + e.Message.Split((char)10)[0]); }
                yield return Wait(1f);
                Show("collected");
                try { reveal.HandleEmptyBatteryOnInteracted(reveal.m_BatterySlots[round].Slot, null); } catch (Exception e) { Log("insert handler " + e.Message.Split((char)10)[0]); }
                Log($"insert into slot{round}: {VRItemDock.DebugInsertBattery(round)}");
                for (int k = 0; k < 6; k++) { yield return Wait(0.5f); Show($"  +{(k + 1) * 0.5f:F1}s"); }
                yield return Wait(4f);
                Show("settled");
            }
            Log("== done");
            yield return Wait(1f);
            Application.Quit();
        }

        /// <summary>
        /// Round 185: items let go right at the place they go are put straight in: a chapter 1 battery at the
        /// generator, and the sewer wheel at its pipe before the infirmary has shown the pipe empty. And the empty
        /// pipe (the highlight) is not a wheel to grab.
        /// </summary>
        private static IEnumerator Round185()
        {
            Application.runInBackground = true;
            yield return LoadTestChapter("CH1");
            yield return Wait(4f);
            try
            {
                var reveal = Resources.FindObjectsOfTypeAll<CH1InkMachineRevealController>().FirstOrDefault(x => ((Component)x).gameObject.scene.IsValid());
                var battery = reveal.m_Batteries[0];
                var slot = reveal.m_BatterySlots[0];
                var bt = ((Component)battery).transform;
                var at = slot.EndPos != null ? slot.EndPos.position : ((Component)slot.Slot).transform.position;
                Log($"battery {PathOf(bt)} active={bt.gameObject.activeInHierarchy}; slot active={slot.Slot.Active}; collected {reveal.m_CollectedBatteries.Count}");
                bt.position = at + Vector3.up * 0.2f;
                Log("battery let go at its slot: " + VRRegularInteractables.DebugCollect(battery));
                Log($"after: collected {reveal.m_CollectedBatteries.Count}; slot placed={VRItemDock.WasPlaced(slot.Slot)}");
            }
            catch (Exception e) { Log("battery " + e.Message.Split((char)10)[0]); }
            yield return Wait(3f);

            GameManager.Instance.CurrentChapter.LoadChapter("CH2");
            yield return Wait(40f);
            UseTestSlot();
            CH2SewerController sewer = null;
            foreach (var sc in Resources.FindObjectsOfTypeAll<CH2SewerController>()) if (((Component)sc).gameObject.scene.IsValid()) sewer = sc;
            if (sewer == null) { Log("no sewer"); Application.Quit(); yield break; }
            var pipe = sewer.m_Valve;
            Log($"empty pipe grabbable as a wheel: {VRValves.IsValve(pipe.m_EmptyValve)} (want False); its wheel: {VRValves.IsValve(pipe.m_Valve)}");
            try { sewer.KillJack(); Log("jack killed"); } catch (Exception e) { Log("kill " + e.Message); }
            yield return Wait(3f);
            try
            {
                var wheel = sewer.m_ValvePickup;
                Log($"empty pipe ready before: {pipe.m_EmptyValve.Active}");
                ((Component)wheel).transform.position = ((Component)pipe.m_EmptyValve).transform.position;
                Log("wheel let go at the pipe: " + VRRegularInteractables.DebugCollect(wheel));
                Log($"after: pipe placed={VRItemDock.WasPlaced(pipe.m_EmptyValve)} ready={pipe.m_EmptyValve.Active} turnable={VRValves.IsValve(pipe.m_EmptyValve)}");
            }
            catch (Exception e) { Log("wheel " + e.Message.Split((char)10)[0]); }
            yield return Wait(2f);
            Log("== done");
            yield return Wait(1f);
            Application.Quit();
        }

        /// <summary>
        /// Round 184: chapter 2 played, quit to the menu, then loaded again from the menu as a player does (the hang
        /// seen after a quit to the menu). Progress is logged every few seconds so a stall shows where it stopped.
        /// </summary>
        private static IEnumerator Round184()
        {
            Application.runInBackground = true;
            yield return LoadTestChapter("CH2");
            yield return Wait(5f);
            var gm = GameManager.Instance;
            Log($"in {SceneManager.GetActiveScene().name}; quitting to the menu");
            try { gm.Pause(); } catch (Exception e) { Log("pause " + e.Message); }
            yield return Wait(2f);
            try { gm.m_PauseMenu.HandleQuitOKBtnOnClick(null, null); } catch (Exception e) { Log("quit " + e.Message); }
            TitleScreenController title = null;
            for (float until = Time.realtimeSinceStartup + 90f; Time.realtimeSinceStartup < until;)
            {
                yield return Wait(2f);
                title = UnityEngine.Object.FindObjectOfType<TitleScreenController>();
                Log($"  menu? title={(title != null)} stage={MenuStage.Active} black={VRSystem.HoldBlack} scenes={Scenes()}");
                if (title != null && MenuStage.Active && !VRSystem.HoldBlack) break;
            }
            yield return Wait(8f);
            UseTestSlot();
            Log("loading chapter 2 from the menu");
            try { title.LaunchChapter("CH2"); } catch (Exception e) { Log("launch " + e.Message.Split((char)10)[0]); }
            float start = Time.realtimeSinceStartup;
            for (float until = start + 150f; Time.realtimeSinceStartup < until;)
            {
                yield return Wait(3f);
                bool ready = false;
                try { var g = GameManager.Instance; ready = g != null && g.Player != null && g.CurrentChapter != null && ((Component)g.Player).gameObject.activeInHierarchy; } catch { }
                Log($"  t+{Time.realtimeSinceStartup - start:F0}s ready={ready} stage={MenuStage.Active} black={VRSystem.HoldBlack} scenes={Scenes()}");
                if (ready && Time.realtimeSinceStartup - start > 20f) break;
            }
            UseTestSlot();
            Log("== done");
            yield return Wait(1f);
            Application.Quit();
        }

        private static string Scenes()
        {
            var parts = new List<string>();
            for (int i = 0; i < SceneManager.sceneCount; i++) { var s = SceneManager.GetSceneAt(i); parts.Add(s.name + (s.isLoaded ? "" : "(loading)")); }
            return string.Join(",", parts);
        }

        /// <summary>
        /// Round 183: how chapter 1 is drawn on its own (camera, lighting settings, image effects) beside how the ending
        /// draws it through the apartment's door; and whether anything of the apartment is drawn after the ending that
        /// was not before it (the flicker).
        /// </summary>
        private static IEnumerator Round183()
        {
            Application.runInBackground = true;
            void Cam(string where)
            {
                try
                {
                    var gc = GameManager.Instance.GameCamera;
                    foreach (var c in new[] { gc.Camera, gc.WeaponCamera })
                    {
                        if (c == null) continue;
                        var parts = new List<string>();
                        foreach (var m in c.GetComponents<Component>()) parts.Add(m.GetIl2CppType().Name);
                        Log($"{where} camera {c.name}: near {c.nearClipPlane:F2} far {c.farClipPlane:F1} path {c.renderingPath}/{c.actualRenderingPath} hdr {c.allowHDR} msaa {c.allowMSAA} clear {c.clearFlags} depthTex {c.depthTextureMode} | {string.Join(", ", parts)}");
                        var pp = c.GetComponent<UnityEngine.PostProcessing.PostProcessingBehaviour>();
                        if (pp != null && pp.profile != null)
                        {
                            var p = pp.profile;
                            Log($"   profile {p.name}: fog={p.fog.enabled} (exclude sky {p.fog.settings.excludeSkybox}) ao={p.ambientOcclusion.enabled} ssr={p.screenSpaceReflection.enabled} dof={p.depthOfField.enabled} aa={p.antialiasing.enabled} eye={p.eyeAdaptation.enabled} bloom={p.bloom.enabled} grading={p.colorGrading.enabled} vignette={p.vignette.enabled} grain={p.grain.enabled} dither={p.dithering.enabled}");
                        }
                    }
                }
                catch (Exception e) { Log(where + " camera " + e.Message.Split((char)10)[0]); }
                Log($"{where} lighting (active {SceneManager.GetActiveScene().name}): fog {RenderSettings.fog} {RenderSettings.fogMode} col {RenderSettings.fogColor} dens {RenderSettings.fogDensity:F4} start {RenderSettings.fogStartDistance:F1} end {RenderSettings.fogEndDistance:F1}; ambient {RenderSettings.ambientMode} {RenderSettings.ambientLight} sky {RenderSettings.ambientSkyColor} eq {RenderSettings.ambientEquatorColor} ground {RenderSettings.ambientGroundColor} int {RenderSettings.ambientIntensity:F2}; skybox {(RenderSettings.skybox != null ? RenderSettings.skybox.name : "-")}; reflection {RenderSettings.defaultReflectionMode} {RenderSettings.reflectionIntensity:F2}");
            }

            yield return LoadTestChapter("CH1");
            yield return Wait(2f);
            Cam("chapter 1 on its own");

            SceneManager.LoadSceneAsync("Apartment", LoadSceneMode.Single);
            for (float until = Time.realtimeSinceStartup + 60f; Time.realtimeSinceStartup < until && !VREnding.DebugReady;) yield return Wait(1f);
            yield return Wait(2f);
            Cam("apartment");
            var ch1 = SceneManager.GetSceneByName("CH1");
            var apt = SceneManager.GetActiveScene();
            try { SceneManager.SetActiveScene(ch1); Cam("sleeping chapter 1 made active"); SceneManager.SetActiveScene(apt); } catch (Exception e) { Log("active " + e.Message); }

            var jc = UnityEngine.Object.FindObjectOfType<JoeyApartmentController>();
            var gm = GameManager.Instance;
            var before = new HashSet<IntPtr>();
            int total = 0;
            foreach (var root in apt.GetRootGameObjects())
                foreach (var r in root.GetComponentsInChildren<Renderer>(true)) { total++; if (r.enabled) before.Add(r.Pointer); }
            Log($"apartment renderers: {before.Count} drawn of {total}");
            try
            {
                var pt = ((Component)gm.Player).transform; var cc = pt.GetComponent<CharacterController>();
                cc.enabled = false; pt.position = ((Component)jc.m_AnimationTrigger).transform.position; cc.enabled = true;
                jc.HandleAnimationTriggerOnEnter(null, null);
            }
            catch (Exception e) { Log("trigger " + e.Message.Split((char)10)[0]); }
            for (float until = Time.realtimeSinceStartup + 150f; Time.realtimeSinceStartup < until && !VREnding.Portal;) yield return null;
            Cam("door opening");
            var cam = gm.GameCamera.Camera;
            var rt = new RenderTexture(960, 540, 24); rt.Create();
            int shot = 0;
            void Picture(string what)
            {
                try
                {
                    var ct = cam.transform;
                    var eye = ct.position; var rot = Quaternion.LookRotation(Vector3.ProjectOnPlane(ct.forward, Vector3.up));
                    var p0 = EyeProjection(-1f, 1f, -0.5625f, 0.5625f, cam.nearClipPlane, cam.farClipPlane);
                    bool portalOn = VREnding.Portal && !VREnding.Through;
                    if (VREnding.Through) { eye = VREnding.Map(eye); rot = VREnding.MapRotation(rot); }
                    if (portalOn) VREnding.RenderEye(cam, rt, eye, rot, p0);
                    int mask = cam.cullingMask; var clear = cam.clearFlags;
                    if (portalOn) { cam.cullingMask &= ~(1 << VREnding.Layer); cam.clearFlags = CameraClearFlags.Depth; }
                    var lp = cam.transform.localPosition; var lr = cam.transform.localRotation;
                    DrawEye(cam, null, rt, eye, rot, p0);
                    cam.transform.localPosition = lp; cam.transform.localRotation = lr;
                    cam.cullingMask = mask; cam.clearFlags = clear;
                    SaveRt(rt, $"door_{shot++:D2}_{what}");
                }
                catch (Exception e) { Log("picture " + e.Message.Split((char)10)[0]); }
            }
            float opened = Time.realtimeSinceStartup, nextShot = 0f;
            for (float until = Time.realtimeSinceStartup + 90f; Time.realtimeSinceStartup < until && !VREnding.Through;)
            {
                var ct = cam.transform;
                if (VRRig.Head != null) VRRig.Head.SetPositionAndRotation(ct.position, ct.rotation);
                VREnding.Update();
                float t = Time.realtimeSinceStartup - opened;
                if (t >= nextShot) { nextShot = t + 2f; Log($"t+{t:F0} far {cam.farClipPlane:F0}"); Picture($"t{t:F0}"); }
                yield return null;
            }
            Picture("through");
            for (float u = Time.realtimeSinceStartup + 3f; Time.realtimeSinceStartup < u;) { VREnding.Update(); yield return null; }
            Picture("inside");
            Cam("through");
            VREnding.End();
            int extra = 0;
            foreach (var root in apt.GetRootGameObjects())
                foreach (var r in root.GetComponentsInChildren<Renderer>(true))
                    if (r.enabled && !before.Contains(r.Pointer)) { extra++; if (extra <= 25) Log($"  drawn after the ending but not before: {PathOf(r.transform)}"); }
            Log($"after the ending: {extra} apartment renderers drawn that were not before");
            Log("== done");
            yield return Wait(1f);
            Application.Quit();
        }

        /// <summary>
        /// Round 180: the apartment's shelves and Joey, listed; then chapter 1 through the front door photographed, and the
        /// same views of chapter 1 loaded on its own, to compare.
        /// </summary>
        private static IEnumerator Round180()
        {
            Application.runInBackground = true;
            yield return Wait(32f);
            UseTestSlot();
            SceneManager.LoadSceneAsync("Apartment", LoadSceneMode.Single);
            for (float until = Time.realtimeSinceStartup + 60f; Time.realtimeSinceStartup < until && !VREnding.DebugReady;) yield return Wait(1f);
            yield return Wait(2f);
            var jc = UnityEngine.Object.FindObjectOfType<JoeyApartmentController>();
            var gm = GameManager.Instance;
            var apt = jc != null ? ((Component)jc).gameObject.scene : default;
            try
            {
                foreach (var root in apt.GetRootGameObjects())
                    foreach (var r in root.GetComponentsInChildren<Renderer>(true))
                    {
                        string n = r.name.ToLowerInvariant();
                        if (!n.Contains("shelf") && !n.Contains("shelv") && !n.Contains("ledge") && !n.Contains("plank")) continue;
                        var b = r.bounds;
                        int near = 0; var names = new List<string>();
                        foreach (var c in Physics.OverlapBox(b.center, b.extents, Quaternion.identity, ~0, QueryTriggerInteraction.Ignore)) { near++; if (names.Count < 6) names.Add($"{c.name} L{c.gameObject.layer}"); }
                        Log($"shelf? {PathOf(r.transform)} on={r.enabled} static={r.isPartOfStaticBatch} L{r.gameObject.layer} {Box(b)} own collider={(r.GetComponent<Collider>() != null)} overlapping colliders {near}: {string.Join(", ", names)}");
                    }
                // the Bendy doll sits on the shelf in the player's picture
                foreach (var root in apt.GetRootGameObjects())
                    foreach (var t in root.GetComponentsInChildren<Transform>(true))
                        if (t.name.ToLowerInvariant().Contains("bendy") && t.GetComponent<Renderer>() != null) Log($"bendy thing {PathOf(t)} {Box(t.GetComponent<Renderer>().bounds)}");
            }
            catch (Exception e) { Log("shelves " + e.Message); }
            try
            {
                var ja = jc.m_JoeyAnimation;
                Log($"joey animation on {PathOf(((Component)ja).transform)}; character look {(jc.m_CharacterLook != null ? "set" : "-")}; post credit start {(jc.m_PostCreditStartLocation != null ? V(jc.m_PostCreditStartLocation.position) : "-")} end {(jc.m_PostCreditEndLocation != null ? V(jc.m_PostCreditEndLocation.position) : "-")}; free roam cam {(jc.m_FreeRoamCam != null ? jc.m_FreeRoamCam.name : "-")}");
                foreach (var r in ((Component)ja).GetComponentsInChildren<Renderer>(true)) Log($"  joey renderer {PathOf(r.transform)} [{r.GetIl2CppType().Name}] on={r.enabled} {Box(r.bounds)}");
            }
            catch (Exception e) { Log("joey " + e.Message); }

            var cam = gm.GameCamera.Camera;
            var rt = new RenderTexture(960, 540, 24); rt.Create();
            var p0 = EyeProjection(-1f, 1f, -0.5625f, 0.5625f, 0.05f, 1000f);
            var views = new List<(Vector3, Quaternion)>();
            try
            {
                var pt = ((Component)gm.Player).transform; var cc = pt.GetComponent<CharacterController>();
                cc.enabled = false; pt.position = ((Component)jc.m_AnimationTrigger).transform.position; cc.enabled = true;
                jc.HandleAnimationTriggerOnEnter(null, null);
            }
            catch (Exception e) { Log("trigger " + e.Message.Split((char)10)[0]); }
            for (float until = Time.realtimeSinceStartup + 150f; Time.realtimeSinceStartup < until && !VREnding.Portal;) yield return null;
            float start = Time.realtimeSinceStartup, next = 0f;
            while (Time.realtimeSinceStartup - start < 60f && !VREnding.FilmVoid)
            {
                var ct = cam.transform;
                if (VRRig.Head != null) VRRig.Head.SetPositionAndRotation(ct.position, ct.rotation);
                VREnding.Update();
                float t = Time.realtimeSinceStartup - start;
                if (VREnding.Through && t >= next && views.Count < 8)
                {
                    next = t + 2f;
                    var eye = VREnding.Map(ct.position);
                    var rot = VREnding.MapRotation(Quaternion.LookRotation(Vector3.ProjectOnPlane(ct.forward, Vector3.up)));
                    foreach (var turn in new[] { 0f, 90f, -90f })
                    {
                        var r2 = Quaternion.Euler(0f, turn, 0f) * rot;
                        var lp = cam.transform.localPosition; var lr = cam.transform.localRotation;
                        DrawEye(cam, null, rt, eye, r2, p0);
                        cam.transform.localPosition = lp; cam.transform.localRotation = lr;
                        SaveRt(rt, $"thru_{views.Count:D2}_{(int)turn}");
                        views.Add((eye, r2));
                    }
                    Log($"through view at {V(eye)}");
                }
                yield return null;
            }
            Log($"{views.Count} views through the door; film={VREnding.FilmVoid}; now chapter 1 on its own");
            SceneManager.LoadSceneAsync("CH1", LoadSceneMode.Single);
            for (float until = Time.realtimeSinceStartup + 120f; Time.realtimeSinceStartup < until;)
            {
                bool ready = false;
                try { ready = GameManager.Instance.Player != null && GameManager.Instance.CurrentChapter != null; } catch { }
                if (ready) break;
                yield return Wait(1f);
            }
            yield return Wait(6f);
            cam = GameManager.Instance.GameCamera.Camera;
            for (int i = 0; i < views.Count; i++)
            {
                var lp = cam.transform.localPosition; var lr = cam.transform.localRotation;
                DrawEye(cam, null, rt, views[i].Item1, views[i].Item2, p0);
                cam.transform.localPosition = lp; cam.transform.localRotation = lr;
                SaveRt(rt, $"ref_{i / 3:D2}_{(i % 3 == 0 ? 0 : i % 3 == 1 ? 90 : -90)}");
            }
            Log($"fog {RenderSettings.fog} {RenderSettings.fogMode} col {RenderSettings.fogColor} dens {RenderSettings.fogDensity:F3} ambient {RenderSettings.ambientLight} mode {RenderSettings.ambientMode}");
            Log("== done");
            yield return Wait(1f);
            Application.Quit();
        }

        /// <summary>The apartment after the game's loader: what Henry stands on, and when it stops holding him.</summary>
        private static IEnumerator Round179()
        {
            Application.runInBackground = true;
            yield return LoadTestChapter("CH1");
            var gm = GameManager.Instance;
            string Row(int l) { var sb = new StringBuilder(); for (int k = 0; k < 32; k++) if (Physics.GetIgnoreLayerCollision(l, k)) sb.Append(k).Append(' '); return sb.ToString(); }
            string Under(Transform p)
            {
                var sb = new StringBuilder();
                foreach (var h in Physics.RaycastAll(p.position + Vector3.up * 1f, Vector3.down, 40f, ~0, QueryTriggerInteraction.Ignore))
                    sb.Append($"[{h.distance - 1f:F2} {PathOf(h.collider.transform)} L{h.collider.gameObject.layer} ign={Physics.GetIgnoreLayerCollision(p.gameObject.layer, h.collider.gameObject.layer)}] ");
                return sb.ToString();
            }
            try { var p1 = ((Component)gm.Player).transform; Log($"CH1: henry layer {p1.gameObject.layer} ignores layers: {Row(p1.gameObject.layer)}; under: {Under(p1)}"); } catch (Exception e) { Log("ch1 row " + e.Message); }
            try { gm.LoadScene(new GenericLoaderDataVO("Apartment")); Log("loader to the apartment"); } catch (Exception e) { Log("load " + e.Message.Split((char)10)[0]); }
            for (float until = Time.realtimeSinceStartup + 90f; Time.realtimeSinceStartup < until && !(SceneManager.GetSceneByName("Apartment").isLoaded && VREnding.DebugReady);) yield return null;
            Log($"apartment ready={VREnding.DebugReady}");
            VRSystem.HeadValid = true; VRSystem.HeadPosition = new Vector3(0f, 1.7f, 0f);
            Collider floor = null;
            string FloorState(Collider c)
            {
                if (c == null) return "none";
                try { return $"{PathOf(c.transform)} [{c.GetIl2CppType().Name}] scene={c.gameObject.scene.name} layer={c.gameObject.layer} on={c.enabled} active={c.gameObject.activeInHierarchy} trigger={c.isTrigger} {Box(c.bounds)}"; }
                catch { return "destroyed"; }
            }
            if (FlagHas("grid"))
            {
                var pt = ((Component)gm.Player).transform;
                var cc = pt.GetComponent<CharacterController>();
                Log($"cc height {cc.height:F2} radius {cc.radius:F2} centre {V(cc.center)} step {cc.stepOffset:F2} skin {cc.skinWidth:F3} slope {cc.slopeLimit:F0} henry {V(pt.position)} scale {V(pt.lossyScale)}");
                var start = pt.position;
                for (float dz = -4f; dz <= 8.01f; dz += 0.5f)
                {
                    var sb = new StringBuilder();
                    for (float dx = -4f; dx <= 4.01f; dx += 0.5f)
                    {
                        var o = new Vector3(start.x + dx, start.y + 3f, start.z + dz);
                        var hits = Physics.RaycastAll(o, Vector3.down, 30f, ~0, QueryTriggerInteraction.Ignore);
                        float best = float.MaxValue; string what = "";
                        foreach (var h in hits) if (!h.collider.transform.IsChildOf(pt) && h.distance < best) { best = h.distance; what = h.collider.name; }
                        sb.Append(best == float.MaxValue ? "  HOLE " : $"{o.y - best,6:F2}").Append(best == float.MaxValue ? "" : (what.StartsWith("Apparment") ? " " : "*"));
                    }
                    Log($"z {start.z + dz,7:F2}: {sb}");
                }
                var names = new HashSet<string>();
                for (float dz = -4f; dz <= 8.01f; dz += 0.5f) for (float dx = -4f; dx <= 4.01f; dx += 0.5f)
                    foreach (var h in Physics.RaycastAll(new Vector3(start.x + dx, start.y + 3f, start.z + dz), Vector3.down, 30f, ~0, QueryTriggerInteraction.Ignore))
                        if (!h.collider.transform.IsChildOf(pt) && names.Add(PathOf(h.collider.transform))) Log($"  floor part {PathOf(h.collider.transform)} [{h.collider.GetIl2CppType().Name}] L{h.collider.gameObject.layer} {Box(h.collider.bounds)}");
                // walk him there the way room scale does
                var target = new Vector3(-26.41f, start.y, 31.60f);
                for (int k = 0; k < 120; k++)
                {
                    var d = target - pt.position; d.y = 0f;
                    if (d.magnitude > 0.05f) d = d.normalized * 0.05f;
                    cc.Move(d + Vector3.down * 0.11f);
                    yield return null;
                }
                Log($"walked to {V(pt.position)} grounded={cc.isGrounded}; under: {Under(pt)}");
            }
            try
            {
                var pt = ((Component)gm.Player).transform;
                JoeyApartmentController joey = null;
                foreach (var j in Resources.FindObjectsOfTypeAll<JoeyApartmentController>()) if (((Component)j).gameObject.scene.IsValid()) joey = j;
                Log($"start location {(joey?.m_StartLocation != null ? V(joey.m_StartLocation.position) + " yaw " + joey.m_StartLocation.eulerAngles.y.ToString("F0") : "-")} henry {V(pt.position)} yaw {pt.eulerAngles.y:F0}");
                var c0 = new Vector3(-26.4f, 6.7f, 30.6f);
                foreach (var c in Physics.OverlapBox(c0, new Vector3(3f, 3f, 1.2f), Quaternion.identity, ~0, QueryTriggerInteraction.Collide))
                    if (!c.transform.IsChildOf(pt)) Log($"  near the doorway: {PathOf(c.transform)} [{c.GetIl2CppType().Name}] L{c.gameObject.layer} trigger={c.isTrigger} on={c.enabled} {Box(c.bounds)}");
            }
            catch (Exception e) { Log("start " + e.Message); }
            if (FlagHas("badspot"))
            {
                var pt = ((Component)gm.Player).transform;
                var cc = pt.GetComponent<CharacterController>();
                // where the player's run had him: behind the entrance door, hanging on the floor's edge
                cc.enabled = false; pt.position = new Vector3(-26.41f, 6.45f, 31.60f); cc.enabled = true;
                Log($"badspot: henry put at {V(pt.position)} overVoid={VRRig.OverVoid(pt)}");
                for (float u = Time.realtimeSinceStartup + 6f; Time.realtimeSinceStartup < u;)
                {
                    try { if (VRRig.Head != null) { VRRig.Head.localPosition = VRSystem.HeadPosition; VRRig.Head.localRotation = Quaternion.identity; } VRRig.DebugStepOrigin(); VREnding.Update(); } catch { }
                    cc.Move(Vector3.down * 0.3f); // gravity, as the game's own would
                    yield return null;
                }
                Log($"badspot after 6 s: henry {V(pt.position)} grounded={cc.isGrounded} overVoid={VRRig.OverVoid(pt)}");
                // room scale off the edge: on the floor inside the doorway, the head walks on through it
                cc.enabled = false; pt.position = new Vector3(-26.2f, 6.74f, 30.5f); cc.enabled = true;
                VRRig.Recenter();
                for (int k = 0; k < 150; k++)
                {
                    VRSystem.HeadPosition = new Vector3(0f, 1.7f, Mathf.Min(2f, k / 50f));
                    try { if (VRRig.Head != null) { VRRig.Head.localPosition = VRSystem.HeadPosition; VRRig.Head.localRotation = Quaternion.identity; } VRRig.DebugStepOrigin(); VREnding.Update(); } catch { }
                    if (k % 25 == 0) Log($"edge walk {k}: head world {V(VRRig.Head.position)} henry {V(pt.position)} overVoid={VRRig.OverVoid(pt)} | {VRRig.DebugMoveState()}");
                    yield return null;
                }
                VRSystem.HeadPosition = new Vector3(0f, 1.7f, 0f);
            }
            if (FlagHas("headwalk"))
            {
                var pt = ((Component)gm.Player).transform;
                var cc = pt.GetComponent<CharacterController>();
                for (int pass = 0; pass < 2; pass++)
                {
                    VRRig.Recenter();
                    for (int k = 0; k < 360; k++)
                    {
                        float a = k / 360f * Mathf.PI * 2f;
                        // the head walks in every direction out to 2 m from the middle of the play space
                        VRSystem.HeadPosition = new Vector3(Mathf.Sin(a) * 2f * Mathf.Min(1f, k / 60f), 1.7f, Mathf.Cos(a) * 2f * Mathf.Min(1f, k / 60f));
                        try { if (VRRig.Head != null) { VRRig.Head.localPosition = VRSystem.HeadPosition; VRRig.Head.localRotation = Quaternion.identity; } VRRig.DebugStepOrigin(); VREnding.Update(); } catch { }
                        if (k % 30 == 0) Log($"headwalk {pass}/{k}: head local {V(VRSystem.HeadPosition)} world {V(VRRig.Head.position)} henry {V(pt.position)} grounded={cc.isGrounded} | {VRRig.DebugMoveState()}");
                        yield return null;
                    }
                }
                VRSystem.HeadPosition = new Vector3(0f, 1.7f, 0f);
            }
            float t0 = Time.realtimeSinceStartup;
            float next = 0f;
            while (Time.realtimeSinceStartup - t0 < 30f)
            {
                try { if (VRRig.Head != null) { VRRig.Head.localPosition = VRSystem.HeadPosition; VRRig.Head.localRotation = Quaternion.identity; } VRRig.DebugStepOrigin(); VREnding.Update(); } catch { }
                if (Time.realtimeSinceStartup - t0 >= next)
                {
                    next += 0.25f;
                    try
                    {
                        var pt = ((Component)gm.Player).transform;
                        var cc = pt.GetComponent<CharacterController>();
                        int pl = pt.gameObject.layer;
                        string under = "nothing";
                        Collider hitC = null;
                        if (Physics.Raycast(pt.position + Vector3.up * 1f, Vector3.down, out var hit, 40f, ~0, QueryTriggerInteraction.Ignore)) { hitC = hit.collider; under = $"{hit.distance - 1f:F2} below: {FloorState(hitC)}"; }
                        if (floor == null && hitC != null && !hitC.transform.IsChildOf(pt)) { floor = hitC; Log("floor picked: " + FloorState(floor)); }
                        string ign = floor != null ? Physics.GetIgnoreLayerCollision(pl, floor.gameObject.layer).ToString() : "-";
                        if (Time.realtimeSinceStartup - t0 < 0.3f) Log($"apartment: henry layer {pl} ignores layers: {Row(pl)}; under: {Under(pt)}");
                        if (FlagHas("push") && cc.enabled) cc.Move(Vector3.down * 0.1f + Vector3.forward * 0.02f);
                        Log($"t+{Time.realtimeSinceStartup - t0:F2} henry {V(pt.position)} layer {pl} cc on={cc.enabled} grounded={cc.isGrounded} ign0={ign} | under {under.Substring(0, Math.Min(60, under.Length))} | {VREnding.DebugState}");
                    }
                    catch (Exception e) { Log("probe " + e.Message.Split((char)10)[0]); }
                }
                yield return null;
            }
            Log("== done");
            yield return Wait(1f);
            Application.Quit();
        }

        private static IEnumerator Round178()
        {
            Application.runInBackground = true;
            VREnding.DebugSkip = FlagHas("noending");
            yield return Wait(32f);
            UseTestSlot();
            SceneManager.LoadSceneAsync("Apartment", LoadSceneMode.Single);
            for (float until = Time.realtimeSinceStartup + 40f; Time.realtimeSinceStartup < until && !VREnding.DebugReady;) yield return Wait(1f);
            yield return Wait(4f);
            var cam = GameManager.Instance.GameCamera.Camera;
            var rt = new RenderTexture(800, 450, 24); rt.Create();
            var p0 = EyeProjection(-1f, 1f, -0.5625f, 0.5625f, 0.05f, 500f);
            var apt = SceneManager.GetSceneByName("Apartment");
            var aptR = new List<Renderer>();
            foreach (var root in apt.GetRootGameObjects()) foreach (var r0 in root.GetComponentsInChildren<Renderer>()) if (r0.enabled) aptR.Add(r0);
            var ct = cam.transform; var eye = ct.position; var rot = ct.rotation;
            foreach (bool occl in new[] { true, false })
            {
                cam.useOcclusionCulling = occl;
                for (int a = 0; a < 360; a += 90)
                {
                    var q = Quaternion.Euler(0f, a, 0f) * rot;
                    var lp = ct.localPosition; var lr = ct.localRotation;
                    DrawEye(cam, null, rt, eye, q, p0);
                    int seen = 0; foreach (var r0 in aptR) if (r0 != null && r0.isVisible) seen++;
                    ct.localPosition = lp; ct.localRotation = lr;
                    SaveRt(rt, $"occl_{(VREnding.DebugSkip ? "off" : "on")}_{(occl ? "cull" : "nocull")}_{a}");
                    yield return null;
                    Log($"ending {(VREnding.DebugSkip ? "off" : "on")} occlusion {occl} turn {a}: apartment renderers seen {seen}/{aptR.Count}");
                }
            }
            var sb = new System.Text.StringBuilder();
            for (int k = 0; k < SceneManager.sceneCount; k++) sb.Append(SceneManager.GetSceneAt(k).name + " ");
            Log($"scenes {sb}; camera occlusion was default; {VREnding.DebugState}");
            Log("== done");
            yield return Wait(1f);
            Application.Quit();
        }

        /// <summary>Round 177: chapter 5's end into the apartment the game's way: the game's black screen and the headset's fade, with or without the ending's chapter 1.</summary>
        private static IEnumerator Round177()
        {
            Application.runInBackground = true;
            VREnding.DebugSkip = FlagHas("noending");
            yield return LoadTestChapter("CH5");
            yield return Wait(4f);
            VRSystem.FadeTrace = new List<string>();
            var gm = GameManager.Instance;
            string Blocker()
            {
                try { var g = gm.m_ScreenBlockerController.m_Blocker; return g == null ? "-" : $"{g.alpha:F2} shown={((Component)g).gameObject.activeInHierarchy}"; } catch { return "?"; }
            }
            EndSpy.Install(); EndSpy.Start = Time.realtimeSinceStartup;
            if (FlagHas("reel"))
            {
                CH5TheEnd end = null;
                foreach (var x in Resources.FindObjectsOfTypeAll<CH5TheEnd>()) if (((Component)x).gameObject.scene.IsValid()) { end = x; break; }
                var pt0 = ((Component)gm.Player).transform;
                try { var cc = pt0.GetComponent<CharacterController>(); cc.enabled = false; pt0.position = end.m_CameraLook != null ? end.m_CameraLook.position : ((Component)end).transform.position; cc.enabled = true; } catch { }
                try { end.Activate(); } catch (Exception e) { Log("activate " + e.Message.Split((char)10)[0]); }
                yield return Wait(1f);
                try { end.HandleReelStationOnInteracted(null, null); Log("reel put in"); } catch (Exception e) { Log("reel " + e.Message.Split((char)10)[0]); }
                yield return Wait(3f);
                try { end.HandleReelStationOnComplete(null, null); Log("reel station complete"); } catch (Exception e) { Log("complete " + e.Message.Split((char)10)[0]); }
                string lastScenes = "";
                for (float until = Time.realtimeSinceStartup + 400f; Time.realtimeSinceStartup < until && !(SceneManager.GetSceneByName("Apartment").isLoaded && VREnding.DebugReady);)
                {
                    try { if (VRRig.Head != null) { VRRig.Head.localPosition = new Vector3(0f, 1.7f, 0f); VRRig.Head.localRotation = Quaternion.identity; } VRRig.DebugStepOrigin(); } catch { }
                    var sb0 = new System.Text.StringBuilder();
                    for (int k = 0; k < SceneManager.sceneCount; k++) sb0.Append(SceneManager.GetSceneAt(k).name + " ");
                    if (sb0.ToString() != lastScenes) { lastScenes = sb0.ToString(); Log($"t+{Time.realtimeSinceStartup - EndSpy.Start:F0} scenes {lastScenes}; {VRRig.DebugMoveState()}"); }
                    yield return null;
                }
                Log($"apartment loaded={SceneManager.GetSceneByName("Apartment").isLoaded} after {Time.realtimeSinceStartup - EndSpy.Start:F0} s");
            }
            else if (FlagHas("realend"))
            {
                foreach (var m in typeof(CH5ClosingSequenceController).GetMethods(System.Reflection.BindingFlags.Public | System.Reflection.BindingFlags.Instance | System.Reflection.BindingFlags.DeclaredOnly))
                    if (!m.IsSpecialName && m.Name != "Update" && !m.IsGenericMethod) try { BendyVRMod.HarmonyInstance.Patch(m, prefix: new HarmonyLib.HarmonyMethod(typeof(EndSpy).GetMethod(nameof(EndSpy.Called)))); } catch { }
                CH5ClosingSequenceController end = null;
                foreach (var x in Resources.FindObjectsOfTypeAll<CH5ClosingSequenceController>()) if (((Component)x).gameObject.scene.IsValid()) { end = x; break; }
                try { ((Component)end).gameObject.SetActive(true); end.Activate(); Log("closing sequence activated"); } catch (Exception e) { Log("end " + e.Message.Split((char)10)[0]); }
                for (float until = Time.realtimeSinceStartup + 300f; Time.realtimeSinceStartup < until && !SceneManager.GetSceneByName("Apartment").isLoaded;) yield return Wait(1f);
                Log($"apartment loaded={SceneManager.GetSceneByName("Apartment").isLoaded} after {Time.realtimeSinceStartup - EndSpy.Start:F0} s");
            }
            else try { gm.LoadScene(new GenericLoaderDataVO("Apartment")); Log($"the game's loader takes us to the apartment (ending {(VREnding.DebugSkip ? "off" : "on")})"); } catch (Exception e) { Log("load " + e.Message.Split((char)10)[0]); }
            VRSystem.HeadValid = true; VRSystem.HeadPosition = new Vector3(0f, 1.7f, 0f);
            for (int i = 0; i < 50; i++)
            {
                for (float u = Time.realtimeSinceStartup + 1f; Time.realtimeSinceStartup < u;)
                {
                    if (FlagHas("wobble")) VRSystem.HeadPosition = new Vector3(0.5f + 0.3f * Mathf.Sin(Time.realtimeSinceStartup), 1.6f, -0.4f + 0.3f * Mathf.Cos(Time.realtimeSinceStartup * 0.7f));
                    try { if (VRRig.Head != null) { VRRig.Head.localPosition = VRSystem.HeadPosition; VRRig.Head.localRotation = Quaternion.identity; } VRRig.DebugStepOrigin(); VREnding.Update(); } catch { }
                    yield return null;
                }
                try { Log($"  rig mode {VRRig.Mode} origin {(VRRig.Origin != null ? V(VRRig.Origin.position) : "-")} head {(VRRig.Head != null ? V(VRRig.Head.position) : "-")} ws {VRRig.WorldScale:F2}; {VRRig.DebugMoveState()}; {VRRig.DebugView}"); } catch (Exception e) { Log("rig " + e.Message.Split((char)10)[0]); }
                VRSystem.UpdatePendingFade();
                foreach (var l in VRSystem.FadeTrace) Log("  " + l);
                VRSystem.FadeTrace.Clear();
                if (i == 4 || i == 8 || i == 20 || i == 30)
                {
                    try
                    {
                        var sc = VRRig.DebugSourceCam;
                        Log($"  eye cam {sc.name} in {sc.gameObject.scene.name} near {sc.nearClipPlane:F3} far {sc.farClipPlane:F1} mask {sc.cullingMask:X} clear {sc.clearFlags} occl {sc.useOcclusionCulling} path {sc.actualRenderingPath} at {V(sc.transform.position)} | head {V(VRRig.Head.position)} | fog {RenderSettings.fog} {RenderSettings.fogMode} end {RenderSettings.fogEndDistance:F0} dens {RenderSettings.fogDensity:F3} col {RenderSettings.fogColor} ambient {RenderSettings.ambientLight} active {SceneManager.GetActiveScene().name}");
                        var rt = new RenderTexture(800, 450, 24); rt.Create();
                        var proj = EyeProjection(-1f, 1f, -0.5625f, 0.5625f, sc.nearClipPlane, sc.farClipPlane);
                        var lp = sc.transform.position; var lr = sc.transform.rotation;
                        sc.cullingMatrix = VRRig.DebugCulling(sc.nearClipPlane, sc.farClipPlane);
                        sc.transform.SetPositionAndRotation(VRRig.Head.position, VRRig.Head.rotation);
                        sc.projectionMatrix = proj; sc.cullingMatrix = proj * sc.worldToCameraMatrix; sc.cullingMatrix = VRRig.DebugCulling(sc.nearClipPlane, sc.farClipPlane);
                        sc.targetTexture = rt; sc.Render(); sc.targetTexture = null;
                        SaveRt(rt, $"vr_eye_{i:D2}");
                        sc.ResetCullingMatrix(); sc.useOcclusionCulling = false;
                        sc.targetTexture = rt; sc.Render(); sc.targetTexture = null; sc.useOcclusionCulling = true;
                        SaveRt(rt, $"vr_eye_noocc_{i:D2}");
                        sc.transform.SetPositionAndRotation(lp, lr); sc.ResetProjectionMatrix(); sc.ResetCullingMatrix();
                        rt.Release();
                    }
                    catch (Exception e) { Log("eye " + e.Message.Split((char)10)[0]); }
                }
                if (i == 10 && FlagHas("drop")) { try { var ptx = ((Component)gm.Player).transform; var ccx = ptx.GetComponent<CharacterController>(); ccx.enabled = false; ptx.position += Vector3.down * 200f; ccx.enabled = true; Log($"dropped Henry to {V(ptx.position)}"); } catch (Exception e) { Log("drop " + e.Message); } }
                if (i == 15) { try { gm.Pause(); Log("paused"); } catch (Exception e) { Log("pause " + e.Message.Split((char)10)[0]); } }
                if (i == 18)
                {
                    try
                    {
                        foreach (var m in Resources.FindObjectsOfTypeAll<GameMenuController>())
                            Log($"pause menu {((Component)m).gameObject.scene.name} active={((Component)m).gameObject.activeInHierarchy}: '{m.m_ObjectiveHeaderLbl?.text}' / '{m.m_ObjectiveMessageLbl?.text}' / '{m.m_ObjectiveTipLbl?.text}'");
                        Log($"save chapter {gm.GameData.CurrentSaveFile.CurrentChapter}");
                    }
                    catch (Exception e) { Log("menu " + e.Message.Split((char)10)[0]); }
                    try { gm.Unpause(); } catch { }
                }
                if (i == 12)
                {
                    foreach (var c in UnityEngine.Object.FindObjectsOfType<Canvas>())
                        if (c.isRootCanvas && c.enabled && c.gameObject.activeInHierarchy)
                        {
                            var parts = new List<string>();
                            foreach (var g in c.GetComponentsInChildren<UnityEngine.UI.Graphic>()) if (g.enabled && g.color.a > 0.5f && g.rectTransform.rect.width > 500f) parts.Add($"{PathOf(g.transform)} a={g.color.a:F1} cull={g.canvasRenderer.cull}");
                            foreach (var cg in c.GetComponentsInChildren<CanvasGroup>()) if (cg.alpha > 0.01f) parts.Add($"group {cg.name} {cg.alpha:F2}");
                            Log($"canvas {PathOf(c.transform)} mode {c.renderMode}: {string.Join("; ", parts)}");
                        }
                }
                if (i % 3 == 2)
                {
                    var sb = new System.Text.StringBuilder();
                    for (int k = 0; k < SceneManager.sceneCount; k++) { var sc = SceneManager.GetSceneAt(k); sb.Append($"{sc.name}({(sc.isLoaded ? "in" : "loading")}) "); }
                    string pl = "-"; try { pl = V(((Component)gm.Player).transform.position); } catch { }
                    string chap = "-"; try { var cc = gm.CurrentChapter; chap = cc == null ? "none" : $"{((Component)cc).name} in {((Component)cc).gameObject.scene.name}"; } catch { }
                    string obj = "-"; try { var o = gm.CurrentObjective; obj = o == null ? "none" : o.ToString(); } catch { }
                    string cam0 = "-"; try { var c = gm.GameCamera.Camera; cam0 = $"{c.name} in {c.gameObject.scene.name} at {V(c.transform.position)} on={c.enabled}"; } catch { }
                    Log($"  chapter {chap}; objective {obj}; camera {cam0}");
                    Log($"+{i + 1}s blocker {Blocker()} headset fade {VRSystem.FadeAlpha:F2} scenes {sb}active {SceneManager.GetActiveScene().name} player {pl} timeScale {Time.timeScale} {VREnding.DebugState}");
                }
            }
            VRSystem.FadeTrace = null;
            Log("== done");
            yield return Wait(1f);
            Application.Quit();
        }

        private static IEnumerator Round176()
        {
            Application.runInBackground = true;
            yield return Wait(32f);
            UseTestSlot();
            SceneManager.LoadSceneAsync("Apartment", LoadSceneMode.Single);
            for (float until = Time.realtimeSinceStartup + 60f; Time.realtimeSinceStartup < until && !VREnding.DebugReady;) yield return Wait(1f);
            var ch1 = SceneManager.GetSceneByName("CH1");
            var gm = GameManager.Instance;
            var rt = new RenderTexture(800, 450, 24); rt.Create();
            var p0 = EyeProjection(-1f, 1f, -0.5625f, 0.5625f, 0.05f, 500f);
            int pic = 0;
            string State()
            {
                int on = 0, all = 0;
                var apt = SceneManager.GetSceneByName("Apartment");
                foreach (var root in apt.GetRootGameObjects()) foreach (var r0 in root.GetComponentsInChildren<Renderer>(true)) { all++; if (r0.enabled && r0.gameObject.activeInHierarchy) on++; }
                string pl = "-";
                try { var pt = ((Component)gm.Player).transform; pl = $"{V(pt.position)} in {pt.gameObject.scene.name}"; } catch { }
                string cam = "-";
                try { var c = gm.GameCamera.Camera; cam = $"{c.name} in {c.gameObject.scene.name} mask {c.cullingMask:X}"; } catch { }
                int cv = 0; foreach (var c in UnityEngine.Object.FindObjectsOfType<Canvas>()) if (c.enabled && c.isRootCanvas && c.gameObject.activeInHierarchy) cv++;
                var cam2 = gm.GameCamera.Camera; var lp = cam2.transform.localPosition; var lr = cam2.transform.localRotation;
                DrawEye(cam2, null, rt, cam2.transform.position, cam2.transform.rotation, p0);
                cam2.transform.localPosition = lp; cam2.transform.localRotation = lr;
                SaveRt(rt, $"steps_{pic++:D2}");
                return $"apartment renderers on {on}/{all}; player {pl}; camera {cam}; active canvases {cv}; active scene {SceneManager.GetActiveScene().name}; fog {RenderSettings.fog}";
            }
            Log("before: " + State());
            void Step(string name, Action a)
            {
                try { a(); } catch (Exception e) { Log($"{name} threw {e.Message.Split((char)10)[0]}"); }
                Log($"after {name}: " + State());
            }
            Step("canvases", VRUI.ConvertAllCanvases);
            Step("hands", VRHands.OnSceneLoaded);
            Step("props", () => VRRegularInteractables.RegisterSceneProps(ch1));
            Step("decal cards", () => VRHitMarks.AddDecalCards(ch1));
            Step("switches", () => VRSwitches.OnSceneLoaded(ch1));
            Step("ch3 tasks", () => VRChapter3Tasks.OnSceneLoaded(ch1));
            Step("ch3", VRChapter3.OnSceneLoaded);
            Step("later chapters", () => VRLaterChapters.OnSceneLoaded(ch1));
            Step("performance", () => VRPerformance.OnSceneLoaded(ch1));
            Step("post effects", VRPostEffects.OnSceneLoaded);
            Step("optimizations", VRSceneOptimizations.OnSceneLoaded);
            Step("source camera", VRRig.RefreshSourceCamera);
            for (int i = 0; i < 4; i++) { yield return Wait(2f); Log($"+{(i + 1) * 2}s: " + State()); }
            Log("== done");
            yield return Wait(1f);
            Application.Quit();
        }

        /// <summary>Round 175: from chapter 5's end the game's own way into the apartment: what the eyes draw there.</summary>
        private static IEnumerator Round175()
        {
            Application.runInBackground = true;
            yield return LoadTestChapter("CH5");
            yield return Wait(4f);
            CH5TheEnd end = null;
            foreach (var x in Resources.FindObjectsOfTypeAll<CH5TheEnd>()) if (((Component)x).gameObject.scene.IsValid()) { end = x; break; }
            try { end.THE_END(); Log("THE_END called"); } catch (Exception e) { Log("end " + e.Message.Split((char)10)[0]); }
            var rt = new RenderTexture(800, 450, 24); rt.Create();
            var p0 = EyeProjection(-1f, 1f, -0.5625f, 0.5625f, 0.05f, 500f);
            for (int i = 0; i < 12; i++)
            {
                yield return Wait(5f);
                var sb = new System.Text.StringBuilder();
                for (int k = 0; k < SceneManager.sceneCount; k++) { var sc = SceneManager.GetSceneAt(k); sb.Append($"{sc.name}(loaded={sc.isLoaded}) "); }
                int aptOn = 0, aptAll = 0;
                var apt = SceneManager.GetSceneByName("Apartment");
                if (apt.IsValid() && apt.isLoaded) foreach (var root in apt.GetRootGameObjects()) foreach (var r0 in root.GetComponentsInChildren<Renderer>(true)) { aptAll++; if (r0.enabled && r0.gameObject.activeInHierarchy) aptOn++; }
                var gm = GameManager.Instance;
                string camInfo = "-";
                try
                {
                    var cam = gm.GameCamera.Camera;
                    camInfo = $"{PathOf(cam.transform)} scene {cam.gameObject.scene.name} at {V(cam.transform.position)} mask {cam.cullingMask:X} clear {cam.clearFlags} occl {cam.useOcclusionCulling} far {cam.farClipPlane} enabled {cam.enabled}";
                    var lp = cam.transform.localPosition; var lr = cam.transform.localRotation;
                    DrawEye(cam, null, rt, cam.transform.position, cam.transform.rotation, p0);
                    cam.transform.localPosition = lp; cam.transform.localRotation = lr;
                    SaveRt(rt, $"apt_real_{i:D2}");
                }
                catch (Exception e) { camInfo = e.Message.Split((char)10)[0]; }
                Log($"+{(i + 1) * 5}s scenes {sb} active {SceneManager.GetActiveScene().name}; apartment renderers on {aptOn}/{aptAll}; camera {camInfo}; fog {RenderSettings.fog} {RenderSettings.fogMode} density {RenderSettings.fogDensity} end {RenderSettings.fogEndDistance}; ambient {RenderSettings.ambientLight}; {VREnding.DebugState}");
            }
            Log("== done");
            yield return Wait(1f);
            Application.Quit();
        }

        /// <summary>Round 173b: inventory items thrown into their places (and one thrown wide), chapter 1.</summary>
        private static IEnumerator Round174()
        {
            Application.runInBackground = true;
            yield return LoadTestChapter("CH1");
            yield return Wait(6f);
            Log("groups: " + VRItemDock.DebugGroups());
            for (int k = 0; k < 7; k++)
            {
                yield return VRItemDock.DebugThrow(k, new Vector3(0f, 0.4f, 1.5f), 1.2f, Log);   // wide
                yield return VRItemDock.DebugThrow(k, new Vector3(0f, 0.4f, 1.5f), 0f, Log);     // at it
            }
            Log("groups after: " + VRItemDock.DebugGroups());
            Log("== done");
            yield return Wait(1f);
            Application.Quit();
        }

        /// <summary>Round 173: chapter 1's projector: what it switches on, its lights and beam, and the screens and walls about it (pictures).</summary>
        private static IEnumerator Round173()
        {
            Application.runInBackground = true;
            yield return LoadTestChapter("CH1");
            yield return Wait(4f);
            var pc = UnityEngine.Object.FindObjectOfType<ProjectorController>();
            if (pc == null) { Log("no projector"); Application.Quit(); yield break; }
            var focus = MenuStage.ProjectorFocus(pc);
            Log($"projector {PathOf(((Component)pc).transform)} pivot {V(((Component)pc).transform.position)} fwd {V(((Component)pc).transform.forward)} focus {V(focus)}");
            try { pc.SetEnableGameObjectsActive(true); } catch { }
            foreach (var go in pc.m_EnableGameObjects)
            {
                if (go == null) continue;
                foreach (var t in go.GetComponentsInChildren<Transform>(true))
                {
                    var parts = new List<string>(); foreach (var c in t.GetComponents<Component>()) if (c != null && !(c is Transform)) parts.Add(c.GetIl2CppType().Name);
                    var l = t.GetComponent<Light>(); var r0 = t.GetComponent<Renderer>();
                    Log($"  enables {PathOf(t)} at {V(t.position)} fwd {V(t.forward)} [{string.Join(",", parts)}]{(l != null ? $" light {l.type} angle {l.spotAngle} range {l.range} cookie {(l.cookie != null ? l.cookie.name : "-")}" : "")}{(r0 != null ? $" box {V(r0.bounds.center)} size {V(r0.bounds.size)} mat {(r0.sharedMaterial != null ? r0.sharedMaterial.name : "-")}" : "")}");
                }
            }
            foreach (var r0 in Resources.FindObjectsOfTypeAll<Renderer>())
            {
                if (!r0.gameObject.scene.IsValid()) continue;
                string n = PathOf(r0.transform).ToLower();
                if ((r0.bounds.center - focus).magnitude > 40f) continue;
                if (n.Contains("screen") || n.Contains("project") || n.Contains("beam") || n.Contains("cone") || n.Contains("cartoon") || n.Contains("film"))
                    Log($"near: {PathOf(r0.transform)} box {V(r0.bounds.center)} size {V(r0.bounds.size)} on={r0.enabled && r0.gameObject.activeInHierarchy} mat {(r0.sharedMaterial != null ? r0.sharedMaterial.name : "-")}");
            }
            var gm = GameManager.Instance; var cam = gm.GameCamera.Camera;
            var rt = new RenderTexture(800, 450, 24); rt.Create();
            var p0 = EyeProjection(-1f, 1f, -0.5625f, 0.5625f, 0.05f, 500f);
            var save = cam.transform.localPosition; var saveR = cam.transform.localRotation;
            for (int a = 0; a < 360; a += 90)
            {
                var d = Quaternion.Euler(0f, a, 0f) * Vector3.forward;
                DrawEye(cam, null, rt, focus + Vector3.up * 1.5f - d * 2f, Quaternion.LookRotation(d), p0); SaveRt(rt, $"ch1proj_{a}");
                string hit = Physics.Raycast(focus + Vector3.up * 1.5f + d * 1.5f, d, out var h, 100f, 1, QueryTriggerInteraction.Ignore) ? $"{h.distance:F1} {h.collider.name}" : "-";
                Log($"toward {a}° {V(d)}: wall {hit}");
            }
            cam.transform.localPosition = save; cam.transform.localRotation = saveR;
            Log("== done");
            yield return Wait(1f);
            Application.Quit();
        }

        /// <summary>Round 172: the ending as the headset draws it: chapter 1 through the apartment's front door, then around you, then the film on its projector wall.</summary>
        private static IEnumerator Round172()
        {
            Application.runInBackground = true;
            yield return Wait(32f);
            UseTestSlot();
            SceneManager.LoadSceneAsync("Apartment", LoadSceneMode.Single);
            for (float until = Time.realtimeSinceStartup + 60f; Time.realtimeSinceStartup < until && !VREnding.DebugReady;) yield return Wait(1f);
            Log($"layer 29 is called '{LayerMask.LayerToName(29)}'; {VREnding.DebugState}");
            int on29 = 0; foreach (var t in Resources.FindObjectsOfTypeAll<Transform>()) if (t.gameObject.scene.IsValid() && t.gameObject.scene.name != "CH1" && t.gameObject.layer == 29) on29++;
            Log($"things outside chapter 1 on layer 29: {on29}");
            var jc = UnityEngine.Object.FindObjectOfType<JoeyApartmentController>();
            var gm = GameManager.Instance;
            var cam = gm.GameCamera.Camera;
            var rt = new RenderTexture(960, 540, 24); rt.Create();
            var p0 = EyeProjection(-1f, 1f, -0.5625f, 0.5625f, 0.05f, 1000f);
            int shot = 0;
            void Picture(string what, Vector3 eye, Quaternion rot)
            {
                try
                {
                    bool filmOn = VREnding.FilmVoid, portalOn = VREnding.Portal && !VREnding.Through && !filmOn;
                    if (VREnding.Through && !filmOn) { eye = VREnding.Map(eye); rot = VREnding.MapRotation(rot); }
                    if (portalOn) VREnding.RenderEye(cam, rt, eye, rot, p0);
                    int mask = cam.cullingMask; var clear = cam.clearFlags; var back = cam.backgroundColor;
                    if (filmOn) { cam.cullingMask = 1 << VREnding.FilmLayer; cam.clearFlags = CameraClearFlags.SolidColor; cam.backgroundColor = Color.black; }
                    if (portalOn) { cam.cullingMask &= ~(1 << VREnding.Layer); cam.clearFlags = CameraClearFlags.Depth; }
                    var lp = cam.transform.localPosition; var lr = cam.transform.localRotation;
                    DrawEye(cam, null, rt, eye, rot, p0);
                    cam.transform.localPosition = lp; cam.transform.localRotation = lr; // the game's camera as it was
                    cam.cullingMask = mask; cam.clearFlags = clear; cam.backgroundColor = back;
                    SaveRt(rt, $"ending_{shot++:D2}_{what}");
                }
                catch (Exception e) { Log("picture " + e.Message.Split((char)10)[0]); }
            }
            // From where the finale starts, looking at the closed door: the apartment as ever.
            var startEye = jc.m_FinalLocationStart.position; var look = jc.m_FinalLocationEnter.position - startEye; look.y = 0f;
            Picture("before", startEye, Quaternion.LookRotation(look));
            try
            {
                var pt = ((Component)gm.Player).transform; var cc = pt.GetComponent<CharacterController>();
                cc.enabled = false; pt.position = ((Component)jc.m_AnimationTrigger).transform.position; cc.enabled = true;
                jc.HandleAnimationTriggerOnEnter(null, null);
                Log("at joey's trigger");
            }
            catch (Exception e) { Log("trigger " + e.Message.Split((char)10)[0]); }
            for (float until = Time.realtimeSinceStartup + 150f; Time.realtimeSinceStartup < until && !VREnding.Portal;) yield return null;
            Log("finale begun: " + VREnding.DebugState);
            float start = Time.realtimeSinceStartup, next = 0f;
            bool film = false;
            while (Time.realtimeSinceStartup - start < 120f)
            {
                float t = Time.realtimeSinceStartup - start;
                var ct = cam.transform;
                if (VRRig.Head != null) VRRig.Head.SetPositionAndRotation(ct.position, ct.rotation);
                VREnding.Update();
                if (t >= next)
                {
                    next = t + 1.5f;
                    Log($"t+{t:F0} camera {V(ct.position)} | {VREnding.DebugState}");
                    if (t < 40f) Picture($"t{t:F0}", ct.position, Quaternion.LookRotation(Vector3.ProjectOnPlane(ct.forward, Vector3.up)));
                }
                if (!film && UnityEngine.Object.FindObjectOfType<CH5TheEndCredits>() != null) { film = true; Log($"t+{t:F0} the film began: {VREnding.DebugState}; suppressing={MenuStage.SuppressingScripts}"); }
                if (film && shot < 20 && t > 18f && (int)t % 10 == 0 && t >= next - 1.4f)
                {
                    // Looking at the film's wall from where you stand.
                    var at = ct.position; var fwd = ct.forward; fwd.y = 0f;
                    Picture($"film{t:F0}", at, Quaternion.LookRotation(fwd));
                }
                if (!VREnding.Portal && film) { Log($"t+{t:F0} back to the apartment (post credits): {VREnding.DebugState}"); break; }
                yield return null;
            }
            Log("== done");
            yield return Wait(1f);
            Application.Quit();
        }

        /// <summary>Round 171: the apartment left to run as the game runs it after chapter 5: every step, credits included, and how it goes back to the title.</summary>
        private static IEnumerator Round171()
        {
            Application.runInBackground = true;
            yield return Wait(32f);
            UseTestSlot();
            EndSpy.Install();
            EndSpy.Start = Time.realtimeSinceStartup;
            SceneManager.LoadSceneAsync("Apartment", LoadSceneMode.Single);
            yield return Wait(15f);
            var jc = UnityEngine.Object.FindObjectOfType<JoeyApartmentController>();
            var gm = GameManager.Instance;
            float start = Time.realtimeSinceStartup, next = 0f;
            bool walked = false;
            var seenVid = new HashSet<string>();
            while (Time.realtimeSinceStartup - start < 360f)
            {
                float t = Time.realtimeSinceStartup - start;
                if (t >= next)
                {
                    next = t + 10f;
                    try { var ct = gm.GameCamera.Camera.transform; Log($"t+{t:F0} camera {V(ct.position)} under {ct.parent?.name} | locked={gm.Player.isLocked}/{gm.Player.isMoveLocked} | scenes {SceneManager.sceneCount} active {SceneManager.GetActiveScene().name} | credits {(UnityEngine.Object.FindObjectOfType<CreditsScreenController>() != null)}"); } catch (Exception e) { Log($"t+{t:F0} {e.Message.Split((char)10)[0]}"); }
                }
                try
                {
                    foreach (var v in Resources.FindObjectsOfTypeAll<UnityEngine.Video.VideoPlayer>())
                        if (v.gameObject.scene.IsValid() && v.isPlaying && seenVid.Add(v.name + v.gameObject.scene.name)) Log($"t+{t:F0} video playing {PathOf(v.transform)} clip {(v.clip != null ? v.clip.name : "-")}");
                    // Free to walk (after any credits): go to Joey's trigger, as a player would.
                    if (!walked && jc != null && gm.Player != null && !gm.Player.isLocked && !gm.Player.isMoveLocked && UnityEngine.Object.FindObjectOfType<CreditsScreenController>() == null && t > 5f)
                    {
                        walked = true;
                        var pt = ((Component)gm.Player).transform; var cc = pt.GetComponent<CharacterController>();
                        cc.enabled = false; pt.position = ((Component)jc.m_AnimationTrigger).transform.position; cc.enabled = true;
                        jc.HandleAnimationTriggerOnEnter(null, null);
                        Log($"t+{t:F0} walked to joey's trigger");
                    }
                }
                catch { }
                yield return null;
            }
            Log("== done");
            yield return Wait(1f);
            Application.Quit();
        }

        /// <summary>Round 170: the apartment's ending from Joey's trigger: every step its controller takes, the camera, videos and credits, over five minutes.</summary>
        private static IEnumerator Round170()
        {
            Application.runInBackground = true;
            yield return Wait(32f);
            UseTestSlot();
            EndSpy.Install();
            EndSpy.Start = Time.realtimeSinceStartup;
            SceneManager.LoadSceneAsync("Apartment", LoadSceneMode.Single);
            yield return Wait(20f);
            var jc = UnityEngine.Object.FindObjectOfType<JoeyApartmentController>();
            if (jc == null) { Log("no controller"); Application.Quit(); yield break; }
            var gm = GameManager.Instance;
            var cam = gm.GameCamera.Camera;
            try
            {
                var pt = ((Component)gm.Player).transform; var cc = pt.GetComponent<CharacterController>();
                cc.enabled = false; pt.position = ((Component)jc.m_AnimationTrigger).transform.position; cc.enabled = true;
                jc.HandleAnimationTriggerOnEnter(null, null);
                Log("joey's trigger entered");
            }
            catch (Exception e) { Log("trigger " + e.Message.Split((char)10)[0]); }
            float start = Time.realtimeSinceStartup, next = 0f;
            var seenVid = new HashSet<string>();
            bool doorTried = false;
            while (Time.realtimeSinceStartup - start < 300f)
            {
                float t = Time.realtimeSinceStartup - start;
                if (t >= next)
                {
                    next = t + 5f;
                    var ct = cam.transform;
                    Log($"t+{t:F0} camera {V(ct.position)} looking {V(ct.forward)} under {ct.parent?.name} | locked={gm.Player.isLocked}/{gm.Player.isMoveLocked} | scenes {SceneManager.sceneCount} active {SceneManager.GetActiveScene().name} | credits {(UnityEngine.Object.FindObjectOfType<CreditsScreenController>() != null)} | door usable {(jc.m_DoorInteractable != null && jc.m_DoorInteractable.Active)}");
                }
                foreach (var v in Resources.FindObjectsOfTypeAll<UnityEngine.Video.VideoPlayer>())
                    if (v.gameObject.scene.IsValid() && v.isPlaying && seenVid.Add(v.name + v.gameObject.scene.name)) Log($"t+{t:F0} video playing {PathOf(v.transform)} clip {(v.clip != null ? v.clip.name : "-")}");
                // Once the door can be used, use it.
                if (!doorTried && jc.m_DoorInteractable != null && jc.m_DoorInteractable.Active && t > 10f)
                {
                    doorTried = true;
                    try { jc.HandleDoorInteractableOnInteracted(null, null); Log($"t+{t:F0} door used"); } catch (Exception e) { Log("door " + e.Message.Split((char)10)[0]); }
                }
                yield return null;
            }
            Log("== done");
            yield return Wait(1f);
            Application.Quit();
        }

        /// <summary>Round 169: the apartment's ending played: what lights up and where the game's camera looks, through the credits and after them.</summary>
        private static IEnumerator Round169()
        {
            Application.runInBackground = true;
            yield return Wait(32f);
            UseTestSlot();
            SceneManager.LoadSceneAsync("Apartment", LoadSceneMode.Single);
            yield return Wait(20f);
            var jc = UnityEngine.Object.FindObjectOfType<JoeyApartmentController>();
            if (jc == null) { Log("no controller"); Application.Quit(); yield break; }
            var gm = GameManager.Instance;
            var cam = gm.GameCamera.Camera;
            var rt = new RenderTexture(800, 450, 24); rt.Create();
            var p0 = EyeProjection(-1f, 1f, -0.5625f, 0.5625f, 0.05f, 300f);
            var on = new HashSet<IntPtr>();
            foreach (var l in Resources.FindObjectsOfTypeAll<Light>()) if (l.gameObject.scene.IsValid() && l.isActiveAndEnabled) on.Add(l.Pointer);
            foreach (var r0 in Resources.FindObjectsOfTypeAll<Renderer>()) if (r0.gameObject.scene.IsValid() && r0.enabled && r0.gameObject.activeInHierarchy) on.Add(r0.Pointer);
            int shot = 0;
            IEnumerator Watch(string what, float seconds)
            {
                float start = Time.realtimeSinceStartup, nextShot = 0f;
                while (Time.realtimeSinceStartup - start < seconds)
                {
                    float t = Time.realtimeSinceStartup - start;
                    foreach (var l in Resources.FindObjectsOfTypeAll<Light>())
                        if (l.gameObject.scene.IsValid() && l.isActiveAndEnabled && on.Add(l.Pointer)) Log($"{what} t+{t:F0} light on: {PathOf(l.transform)} {l.type} at {V(l.transform.position)} fwd {V(l.transform.forward)} cookie {(l.cookie != null ? l.cookie.name : "-")} range {l.range}");
                    foreach (var r0 in Resources.FindObjectsOfTypeAll<Renderer>())
                        if (r0.gameObject.scene.IsValid() && r0.enabled && r0.gameObject.activeInHierarchy && on.Add(r0.Pointer)) Log($"{what} t+{t:F0} shown: {PathOf(r0.transform)} box {V(r0.bounds.center)} size {V(r0.bounds.size)} mat {(r0.sharedMaterial != null ? r0.sharedMaterial.name : "-")}");
                    if (t >= nextShot)
                    {
                        nextShot = t + 4f;
                        var ct = cam.transform;
                        Log($"{what} t+{t:F0} game camera at {V(ct.position)} looking {V(ct.forward)} under {ct.parent?.name}; credits {(UnityEngine.Object.FindObjectOfType<CreditsScreenController>() != null)}");
                        DrawEye(cam, gm.GameCamera.WeaponCamera, rt, ct.position, ct.rotation, p0); SaveRt(rt, $"apt_{shot++:D2}_{what}");
                    }
                    yield return null;
                }
            }
            try { jc.ShowCredits(); Log("credits shown"); } catch (Exception e) { Log("credits " + e.Message.Split((char)10)[0]); }
            yield return Watch("credits", 40f);
            try { jc.ActivatePostCredits(); Log("post credits"); } catch (Exception e) { Log("post " + e.Message.Split((char)10)[0]); }
            yield return Watch("post", 30f);
            Log("== done");
            yield return Wait(1f);
            Application.Quit();
        }

        /// <summary>Round 168: Joey's projector in the apartment: which way it points, and the walls around it (pictures and distances).</summary>
        private static IEnumerator Round168()
        {
            Application.runInBackground = true;
            yield return Wait(32f);
            UseTestSlot();
            SceneManager.LoadSceneAsync("Apartment", LoadSceneMode.Single);
            yield return Wait(20f);
            var proj = GameObject.Find("Projector");
            if (proj == null) { Log("no projector"); Application.Quit(); yield break; }
            var pr = proj.GetComponent<Renderer>();
            var c = pr.bounds.center;
            var mf = proj.GetComponent<MeshFilter>();
            Log($"projector box {V(c)} size {V(pr.bounds.size)} pivot {V(proj.transform.position)} rot {V(proj.transform.eulerAngles)} mesh {(mf != null && mf.sharedMesh != null ? mf.sharedMesh.name + " local box " + V(mf.sharedMesh.bounds.center) + " " + V(mf.sharedMesh.bounds.size) + " batched=" + pr.isPartOfStaticBatch : "-")}");
            for (int a = 0; a < 360; a += 45)
            {
                var d = Quaternion.Euler(0f, a, 0f) * Vector3.forward;
                var from = c + Vector3.up * 1.5f;
                string hit = Physics.Raycast(from + d * 1.5f, d, out var h, 60f, ~0, QueryTriggerInteraction.Ignore) ? $"{h.distance + 1.5f:F1} m: {h.collider.name} normal {V(h.normal)} at {V(h.point)}" : "nothing";
                Log($"from the projector toward {a}° ({V(d)}): {hit}");
            }
            var gm = GameManager.Instance;
            var cam = gm.GameCamera.Camera;
            var rt = new RenderTexture(800, 600, 24); rt.Create();
            var p0 = EyeProjection(-1f, 1f, -0.75f, 0.75f, 0.05f, 300f);
            DrawEye(cam, gm.GameCamera.WeaponCamera, rt, c + Vector3.up * 6f, Quaternion.LookRotation(Vector3.down, Vector3.forward), p0); SaveRt(rt, "projector_top");
            DrawEye(cam, gm.GameCamera.WeaponCamera, rt, c + new Vector3(4f, 2f, 0f), Quaternion.LookRotation(c - (c + new Vector3(4f, 2f, 0f))), p0); SaveRt(rt, "projector_east");
            DrawEye(cam, gm.GameCamera.WeaponCamera, rt, c + new Vector3(0f, 2f, 4f), Quaternion.LookRotation(c - (c + new Vector3(0f, 2f, 4f))), p0); SaveRt(rt, "projector_north");
            Log("== done");
            yield return Wait(1f);
            Application.Quit();
        }

        /// <summary>Round 167: chapter 5's projector ending (the reel put in): projection walls, lights, videos and scene changes over time.</summary>
        private static IEnumerator Round167()
        {
            Application.runInBackground = true;
            yield return LoadTestChapter("CH5");
            yield return Wait(4f);
            CH5TheEnd end = null;
            foreach (var x in Resources.FindObjectsOfTypeAll<CH5TheEnd>()) if (((Component)x).gameObject.scene.IsValid()) { end = x; break; }
            if (end == null) { Log("no end"); Application.Quit(); yield break; }
            var sec = ((Component)end).transform;
            var player = GameManager.Instance.Player;
            var pt = ((Component)player).transform;
            void Tree(Transform t, int depth)
            {
                var parts = new List<string>();
                foreach (var comp in t.GetComponents<Component>()) if (comp != null && !(comp is Transform)) parts.Add(comp.GetIl2CppType().Name);
                string extra = "";
                var r0 = t.GetComponent<Renderer>(); if (r0 != null) extra = $" box {V(r0.bounds.center)} size {V(r0.bounds.size)} mat {(r0.sharedMaterial != null ? r0.sharedMaterial.name : "-")}";
                var l0 = t.GetComponent<Light>(); if (l0 != null) extra += $" light {l0.type} range {l0.range} angle {l0.spotAngle} fwd {V(t.forward)} cookie {(l0.cookie != null ? l0.cookie.name : "-")}";
                Log($"{new string(' ', depth * 2)}{t.name} on={t.gameObject.activeSelf} at {V(t.position)} [{string.Join(",", parts)}]{extra}");
                if (depth >= 6) return;
                for (int c = 0; c < t.childCount && c < 50; c++) { var ch = t.GetChild(c); if (ch.name.StartsWith("Prop_") && !ch.name.Contains("Projection") && !ch.name.Contains("Projector") && depth >= 2) continue; Tree(ch, depth + 1); }
            }
            Tree(sec, 0);
            try { Log($"end: camera look {(end.m_CameraLook != null ? V(end.m_CameraLook.position) : "-")}"); } catch { }
            // Stand by the projector and run the ending.
            try { var cc = pt.GetComponent<CharacterController>(); cc.enabled = false; pt.position = (end.m_CameraLook != null ? end.m_CameraLook.position : sec.position); cc.enabled = true; } catch { }
            try { end.Activate(); } catch (Exception e) { Log("activate " + e.Message.Split((char)10)[0]); }
            yield return Wait(1f);
            try { end.HandleReelStationOnInteracted(null, null); Log("reel put in"); } catch (Exception e) { Log("reel " + e.Message.Split((char)10)[0]); }
            yield return Wait(3f);
            try { end.HandleReelStationOnComplete(null, null); Log("reel station complete"); } catch (Exception e) { Log("complete " + e.Message.Split((char)10)[0]); }
            var seen = new HashSet<string>();
            float start = Time.realtimeSinceStartup;
            while (Time.realtimeSinceStartup - start < 150f)
            {
                var now = new List<string>();
                for (int i = 0; i < SceneManager.sceneCount; i++) now.Add("scene " + SceneManager.GetSceneAt(i).name);
                foreach (var v in Resources.FindObjectsOfTypeAll<UnityEngine.Video.VideoPlayer>())
                    if (v.gameObject.scene.IsValid() && v.gameObject.activeInHierarchy) now.Add($"video {PathOf(v.transform)} playing={v.isPlaying} clip {(v.clip != null ? v.clip.name : "-")} mode {v.renderMode} renderer {(v.GetComponentInParent<Renderer>() != null ? V(v.GetComponentInParent<Renderer>().bounds.center) + " size " + V(v.GetComponentInParent<Renderer>().bounds.size) : "-")}");
                foreach (var l in Resources.FindObjectsOfTypeAll<Light>())
                    if (l.gameObject.scene.IsValid() && l.gameObject.activeInHierarchy && l.enabled && PathOf(l.transform).Contains("TheEnd")) now.Add($"light {PathOf(l.transform)} {l.type} at {V(l.transform.position)} fwd {V(l.transform.forward)}");
                float t = Time.realtimeSinceStartup - start;
                foreach (var n in now) if (seen.Add(n)) Log($"t+{t:F0} {n}");
                yield return Wait(0.5f);
            }
            Log("== done");
            yield return Wait(1f);
            Application.Quit();
        }

        /// <summary>Round 166: in the apartment at the end, chapter 1 loaded alongside with its scripts asleep: its start, the door behind it, how much of it is static-batched, and whether its roots move.</summary>
        private static IEnumerator Round166()
        {
            Application.runInBackground = true;
            yield return Wait(32f);
            UseTestSlot();
            SceneManager.LoadSceneAsync("Apartment", LoadSceneMode.Single);
            yield return Wait(20f);
            MenuStage.SetSuppress(true, "CH1");
            var op = SceneManager.LoadSceneAsync("CH1", LoadSceneMode.Additive);
            while (!op.isDone) yield return null;
            MenuStage.SetSuppress(false);
            var ch1 = SceneManager.GetSceneByName("CH1");
            int all = 0, batched = 0, roots = 0;
            Transform start = null;
            foreach (var root in ch1.GetRootGameObjects())
            {
                roots++;
                foreach (var r0 in root.GetComponentsInChildren<MeshRenderer>(true)) { all++; if (r0.isPartOfStaticBatch) batched++; }
                if (start == null) { var cc = root.GetComponentInChildren<ChapterController>(true); if (cc != null) start = cc.m_ChapterStartPoint; }
                Log($"ch1 root {root.name} at {V(root.transform.position)} static={root.isStatic}");
            }
            Log($"ch1: {roots} roots, {all} mesh renderers, {batched} static-batched");
            if (start != null)
            {
                Log($"start point {PathOf(start)} at {V(start.position)} facing {start.eulerAngles.y:F0}");
                foreach (var d in Resources.FindObjectsOfTypeAll<BaseDoorController>())
                {
                    if (((Component)d).gameObject.scene.handle != ch1.handle) continue;
                    var dt = ((Component)d).transform;
                    float dist = (dt.position - start.position).magnitude;
                    if (dist < 40f) Log($"door {PathOf(dt)} {d.GetIl2CppType().Name} at {V(dt.position)} rot {dt.eulerAngles.y:F0} {dist:F1} from the start; behind={Vector3.Dot(dt.position - start.position, start.forward) < 0}");
                }
                foreach (var r0 in Resources.FindObjectsOfTypeAll<MeshRenderer>())
                {
                    if (r0.gameObject.scene.handle != ch1.handle) continue;
                    if (!r0.name.ToLower().Contains("door")) continue;
                    float dist = (r0.bounds.center - start.position).magnitude;
                    if (dist < 25f) Log($"door mesh {PathOf(r0.transform)} at {V(r0.bounds.center)} size {V(r0.bounds.size)} {dist:F1} from the start; batched={r0.isPartOfStaticBatch}");
                }
            }
            {
                var apt = SceneManager.GetSceneByName("Apartment");
                int aAll = 0, aB = 0; var aBox = new Bounds(); bool first = true;
                foreach (var root in apt.GetRootGameObjects())
                {
                    Log($"apartment root {root.name}");
                    foreach (var r0 in root.GetComponentsInChildren<MeshRenderer>(true)) { aAll++; if (r0.isPartOfStaticBatch) aB++; if (first) { aBox = r0.bounds; first = false; } else aBox.Encapsulate(r0.bounds); }
                }
                Log($"apartment: {aAll} mesh renderers, {aB} static-batched, box {V(aBox.center)} size {V(aBox.size)}");
                // Chapter 1 outside its entrance (where the apartment would stand): x beyond the door wall.
                int outside = 0;
                foreach (var r0 in Resources.FindObjectsOfTypeAll<Renderer>())
                {
                    if (r0.gameObject.scene.handle != ch1.handle || !r0.gameObject.activeInHierarchy) continue;
                    var b = r0.bounds;
                    if (b.min.x > 35.6f && b.center.z > -35f && b.center.z < 55f && b.center.y > -20f && b.center.y < 40f) { outside++; if (outside < 25) Log($"  ch1 outside the door: {PathOf(r0.transform)} box {V(b.center)} size {V(b.size)}"); }
                }
                Log($"ch1 renderers wholly outside the entrance: {outside}");
                var sec = GameObject.Find("MainRoom_4");
                if (sec != null) { var bb = new Bounds(); bool f2 = true; foreach (var r0 in sec.GetComponentsInChildren<Renderer>(true)) { if (f2) { bb = r0.bounds; f2 = false; } else bb.Encapsulate(r0.bounds); } Log($"MainRoom_4 box {V(bb.center)} size {V(bb.size)}"); }
                try { var jc = UnityEngine.Object.FindObjectOfType<JoeyApartmentController>(); Log($"apartment controller: final start {V(jc.m_FinalLocationStart.position)} enter {V(jc.m_FinalLocationEnter.position)} door {V(jc.m_FinalDoor.position)} quad {(jc.m_QuadTexture != null ? V(jc.m_QuadTexture.transform.position) : "-")} free roam {(jc.m_FreeRoamCam != null ? PathOf(jc.m_FreeRoamCam) : "-")}"); } catch (Exception e) { Log("ctl " + e.Message); }
            }
            var door = GameObject.Find("Final_Door");
            if (door != null) { var rr = door.GetComponent<Renderer>(); Log($"apartment door at {V(rr.bounds.center)} size {V(rr.bounds.size)}"); }
            Log("== done");
            yield return Wait(1f);
            Application.Quit();
        }

        /// <summary>Round 165: the Apartment scene (the very end): everything in it, its video players and screens.</summary>
        private static IEnumerator Round165()
        {
            Application.runInBackground = true;
            yield return Wait(32f);
            UseTestSlot();
            SceneManager.LoadSceneAsync(File.ReadAllText(Path.Combine(ModPaths.Data, "BendyVR_dump.flag")).Contains("theend") ? "TheEnd" : "Apartment", LoadSceneMode.Single);
            yield return Wait(25f);
            for (int i = 0; i < SceneManager.sceneCount; i++)
            {
                var sc = SceneManager.GetSceneAt(i);
                Log($"scene {sc.name}");
                void Tree(Transform t, int depth)
                {
                    var parts = new List<string>();
                    foreach (var comp in t.GetComponents<Component>()) if (comp != null && !(comp is Transform)) parts.Add(comp.GetIl2CppType().Name);
                    string extra = "";
                    var r0 = t.GetComponent<Renderer>(); if (r0 != null) extra = $" box {V(r0.bounds.center)} size {V(r0.bounds.size)} mat {(r0.sharedMaterial != null ? r0.sharedMaterial.name : "-")}";
                    Log($"{new string(' ', depth * 2)}{t.name} on={t.gameObject.activeSelf} at {V(t.position)} rot {t.eulerAngles.y:F0} [{string.Join(",", parts)}]{extra}");
                    if (depth >= 5) return;
                    for (int c = 0; c < t.childCount && c < 60; c++) Tree(t.GetChild(c), depth + 1);
                }
                foreach (var root in sc.GetRootGameObjects()) Tree(root.transform, 0);
            }
            foreach (var v in Resources.FindObjectsOfTypeAll<UnityEngine.Video.VideoPlayer>())
            {
                if (!v.gameObject.scene.IsValid()) continue;
                Log($"video {PathOf(v.transform)} scene {v.gameObject.scene.name} active={v.gameObject.activeInHierarchy} mode {v.renderMode} cam {(v.targetCamera != null ? v.targetCamera.name : "-")} tex {(v.targetTexture != null ? v.targetTexture.name + " " + v.targetTexture.width + "x" + v.targetTexture.height : "-")} renderer {(v.targetMaterialRenderer != null ? PathOf(v.targetMaterialRenderer.transform) : "-")} clip {(v.clip != null ? v.clip.name + " " + v.clip.length.ToString("F0") + "s " + v.clip.width + "x" + v.clip.height : "-")} url {v.url}");
            }
            var gm = GameManager.Instance;
            try { Log($"player {(gm != null && gm.Player != null ? V(((Component)gm.Player).transform.position) : "none")}"); } catch { }
            Log("== done");
            yield return Wait(1f);
            Application.Quit();
        }

        /// <summary>Round 164: chapter 5's ending: its video players, screens, projector, the closing sequence and the house; the scenes the game has.</summary>
        private static IEnumerator Round164()
        {
            Application.runInBackground = true;
            yield return LoadTestChapter("CH5");
            yield return Wait(4f);
            var names = new List<string>();
            for (int i = 0; i < SceneManager.sceneCountInBuildSettings; i++) names.Add(System.IO.Path.GetFileNameWithoutExtension(SceneUtility.GetScenePathByBuildIndex(i)));
            Log("scenes in the build: " + string.Join(", ", names));
            for (int i = 0; i < SceneManager.sceneCount; i++) Log($"loaded scene {SceneManager.GetSceneAt(i).name}");
            foreach (var v in Resources.FindObjectsOfTypeAll<UnityEngine.Video.VideoPlayer>())
            {
                if (!v.gameObject.scene.IsValid()) continue;
                string r2 = "";
                try { r2 = $"mode {v.renderMode} cam {(v.targetCamera != null ? v.targetCamera.name : "-")} tex {(v.targetTexture != null ? v.targetTexture.name + " " + v.targetTexture.width + "x" + v.targetTexture.height : "-")} renderer {(v.targetMaterialRenderer != null ? PathOf(v.targetMaterialRenderer.transform) : "-")} prop {v.targetMaterialProperty} clip {(v.clip != null ? v.clip.name + " " + v.clip.length.ToString("F0") + "s" : "-")} url {v.url} alpha {v.targetCameraAlpha} plane {v.renderMode}"; } catch (Exception e) { r2 = e.Message; }
                Log($"video {PathOf(v.transform)} active={v.gameObject.activeInHierarchy} {r2}");
            }
            foreach (var t in new[] { "CH5ClosingSequenceController", "CH5TheEndCredits", "CH5TheEnd", "CH5FinaleCamera" })
            {
                UnityEngine.Object[] found = t switch
                {
                    "CH5ClosingSequenceController" => Resources.FindObjectsOfTypeAll<CH5ClosingSequenceController>(),
                    "CH5TheEndCredits" => Resources.FindObjectsOfTypeAll<CH5TheEndCredits>(),
                    "CH5TheEnd" => Resources.FindObjectsOfTypeAll<CH5TheEnd>(),
                    _ => Resources.FindObjectsOfTypeAll<CH5FinaleCamera>(),
                };
                foreach (var o in found) { var c = o.TryCast<Component>(); if (c == null || !c.gameObject.scene.IsValid()) continue; Log($"{t}: {PathOf(c.transform)} active={c.gameObject.activeInHierarchy} at {V(c.transform.position)}"); }
            }
            foreach (var c in Resources.FindObjectsOfTypeAll<CH5ClosingSequenceController>())
            {
                if (!((Component)c).gameObject.scene.IsValid()) continue;
                var root = ((Component)c).transform;
                while (root.parent != null) root = root.parent;
                Log($"closing sequence's root {root.name}; its tree:");
                void Tree(Transform t, int depth)
                {
                    if (depth > 4) return;
                    var parts = new List<string>();
                    foreach (var comp in t.GetComponents<Component>()) if (comp != null && !(comp is Transform)) parts.Add(comp.GetIl2CppType().Name);
                    Log($"{new string(' ', depth * 2)}{t.name} active={t.gameObject.activeSelf} at {V(t.position)} [{string.Join(",", parts)}]");
                    for (int i = 0; i < t.childCount && i < 40; i++) Tree(t.GetChild(i), depth + 1);
                }
                Tree(((Component)c).transform, 0);
            }
            foreach (var l in Resources.FindObjectsOfTypeAll<Light>())
                if (l.gameObject.scene.IsValid() && l.cookie != null) Log($"light with a picture: {PathOf(l.transform)} {l.type} cookie {l.cookie.name} at {V(l.transform.position)} fwd {V(l.transform.forward)} active={l.gameObject.activeInHierarchy}");
            foreach (var p2 in Resources.FindObjectsOfTypeAll<ProjectorController>())
                if (((Component)p2).gameObject.scene.IsValid()) Log($"projector {PathOf(((Component)p2).transform)} at {V(((Component)p2).transform.position)}");
            Log("== done");
            yield return Wait(1f);
            Application.Quit();
        }

        /// <summary>Round 163: save slot 2 (just before the Sammy fight, the user's) copied into slot 3, then the fight's end (Sammy grabbing you) played: where the game's camera goes and where the view goes.</summary>
        private static IEnumerator Round163()
        {
            Application.runInBackground = true;
            yield return Wait(30f);
            try
            {
                var data = GameManager.Instance.GameData;
                var src = data.SaveFiles[1];
                var dst = new TMG.Data.SaveFileData(TestSlot);
                dst.CurrentChapter = src.CurrentChapter; dst.HasDied = src.HasDied; dst.PlayTime = src.PlayTime;
                dst.IsNewGamePlus = src.IsNewGamePlus; dst.CompleteCount = src.CompleteCount; dst.Internecion = src.Internecion;
                if (src.Internecions != null) { var a = new Il2CppInterop.Runtime.InteropTypes.Arrays.Il2CppStructArray<int>(src.Internecions.Length); for (int i = 0; i < a.Length; i++) a[i] = src.Internecions[i]; dst.Internecions = a; }
                data.SaveFiles[TestSlot] = dst;
                UseTestSlot();
                GameManager.Instance.GameDataManager.Save(false, false);
                Log($"slot 2 copied to slot 3: chapter {dst.CurrentChapter}, state {(dst.Internecion != null ? dst.Internecion.Length : 0)} chars, {(dst.Internecions != null ? dst.Internecions.Length : 0)} values");
            }
            catch (Exception e) { Log("copy " + e.Message.Split((char)10)[0]); Application.Quit(); yield break; }
            UseTestSlot();
            SceneManager.LoadSceneAsync("CH5", LoadSceneMode.Single); // as Continue does: at the save's own spot
            for (float until = Time.realtimeSinceStartup + 150f; Time.realtimeSinceStartup < until;)
            {
                bool ready = false;
                try { var g = GameManager.Instance; ready = g != null && g.Player != null && g.CurrentChapter != null; } catch { }
                if (ready) break;
                yield return Wait(1f);
            }
            yield return Wait(20f);
            UseTestSlot();
            var gm = GameManager.Instance;
            var player = gm.Player;
            var pt = ((Component)player).transform;
            var cam = gm.GameCamera.Camera.transform;
            SammyLawrence_Ai sammy = null;
            foreach (var x in Resources.FindObjectsOfTypeAll<SammyLawrence_Ai>()) if (((Component)x).gameObject.scene.IsValid()) { sammy = x; break; }
            Log($"loaded: henry at {V(pt.position)}; sammy {(sammy != null ? V(((Component)sammy).transform.position) + " active=" + ((Component)sammy).gameObject.activeInHierarchy : "none")}");
            if (sammy == null) { Application.Quit(); yield break; }
            VRSystem.HeadValid = true; VRSystem.HeadPosition = new Vector3(0f, 1.7f, 0f);
            void FakeHead() { VRSystem.HeadValid = true; if (VRRig.Head != null) { VRRig.Head.localPosition = VRSystem.HeadPosition; VRRig.Head.localRotation = Quaternion.identity; } }
            for (int f = 0; f < 60; f++) { FakeHead(); try { VRRig.DebugStepOrigin(); } catch { } yield return null; }
            float Yaw(Vector3 f) { f.y = 0f; return Mathf.Atan2(f.x, f.z) * Mathf.Rad2Deg; }
            var cont = player.CameraParent;
            var cam0 = cam.position; float camYaw0 = Yaw(cam.forward), viewYaw0 = Yaw(VRRig.Head.forward); var view0 = VRRig.Head.position;
            try { sammy.TriggerDeath(); Log("fight's end triggered"); } catch (Exception e) { Log("death " + e.Message.Split((char)10)[0]); }
            float start = Time.realtimeSinceStartup, next = 0f;
            while (Time.realtimeSinceStartup - start < 30f)
            {
                FakeHead();
                try { VRRig.DebugStepOrigin(); } catch { }
                FakeHead();
                float t = Time.realtimeSinceStartup - start;
                if (t >= next)
                {
                    next = t + 1f;
                    Log($"t+{t:F1} locked={player.isLocked}/{player.isMoveLocked} | game camera {V(cam.position - cam0)} yaw {Mathf.DeltaAngle(camYaw0, Yaw(cam.forward)):F0} under {cam.parent?.name} (container {V(cont.position - cam0)} under {cont.parent?.name}) | view {V(VRRig.Head.position - view0)} yaw {Mathf.DeltaAngle(viewYaw0, Yaw(VRRig.Head.forward)):F0} | {VRRig.DebugView} {VRRig.DebugMoveState().Split(' ')[0]}");
                }
                yield return null;
            }
            VRSystem.HeadValid = false;
            Log("== done");
            yield return Wait(1f);
            Application.Quit();
        }

        /// <summary>Round 162: chapter 5, after Sammy is beaten: what the game's camera does in height, and the view.</summary>
        private static IEnumerator Round162()
        {
            Application.runInBackground = true;
            yield return LoadTestChapter("CH5");
            yield return Wait(8f);
            CH5LostHarborSammyController ctl = null;
            foreach (var c in Resources.FindObjectsOfTypeAll<CH5LostHarborSammyController>()) if (((Component)c).gameObject.scene.IsValid()) { ctl = c; break; }
            if (ctl == null) { Log("no sammy controller"); Application.Quit(); yield break; }
            var gm = GameManager.Instance;
            var player = gm.Player;
            var pt = ((Component)player).transform;
            var cc = pt.GetComponent<CharacterController>();
            var cam = gm.GameCamera.Camera.transform;
            try
            {
                var at = ctl.m_SammyNoMaskPosition != null ? ctl.m_SammyNoMaskPosition : ((Component)ctl).transform;
                cc.enabled = false; pt.position = at.position - at.forward * 3f * VRRig.WorldScale + Vector3.up * 0.5f; cc.enabled = true;
            }
            catch (Exception e) { Log("place " + e.Message); }
            yield return Wait(2f);
            string Chain(Transform t) { string r2 = ""; for (var x = t; x != null && x != pt.parent; x = x.parent) r2 = x.name + "(" + x.position.y.ToString("F2") + ")/" + r2; return r2; }
            Log($"camera chain: {Chain(cam)}; player CameraParent {(player.CameraParent != null ? player.CameraParent.name : "-")} HeadContainer {(player.HeadContainer != null ? player.HeadContainer.name : "-")}");
            SammyLawrence_Ai sammy = null;
            foreach (var x in Resources.FindObjectsOfTypeAll<SammyLawrence_Ai>()) if (((Component)x).gameObject.scene.IsValid()) { sammy = x; break; }
            Log($"sammy {(sammy != null ? PathOf(((Component)sammy).transform) + " active=" + ((Component)sammy).gameObject.activeInHierarchy + " camera parent " + (sammy.m_CameraParent != null ? PathOf(sammy.m_CameraParent) : "-") : "none")}");
            if (sammy != null && !((Component)sammy).gameObject.activeInHierarchy) { try { ((Component)sammy).gameObject.SetActive(true); } catch { } }
            foreach (var step in new[] { "mask", "axe" })
            {
                try
                {
                    if (step == "mask") { if (sammy != null) sammy.RemoveMask(); else ctl.HandleSammyOnRemoveMask(null, null); }
                    else { if (sammy != null) sammy.GetAxe(); else ctl.HandleOnGetAxe(null, null); }
                }
                catch (Exception e) { Log(step + " " + e.Message.Split((char)10)[0]); }
                float start = Time.realtimeSinceStartup, next = 0f;
                while (Time.realtimeSinceStartup - start < 14f)
                {
                    try { VRRig.DebugStepOrigin(); } catch { }
                    float t = Time.realtimeSinceStartup - start;
                    if (t >= next)
                    {
                        next = t + 0.5f;
                        Log($"{step} t+{t:F1} locked={player.isLocked}/{player.isMoveLocked} feet {pt.position.y:F2} cam under {(player.CameraParent != null && player.CameraParent.parent != null ? player.CameraParent.parent.name : "-")} | camParent {(player.CameraParent != null ? player.CameraParent.position.y : 0f):F2} head container {(player.HeadContainer != null ? player.HeadContainer.position.y : 0f):F2} camera {cam.position.y:F2} pitch {cam.eulerAngles.x:F0} | origin {VRRig.Origin.position.y:F2} head {VRRig.Head.position.y:F2} | {VRRig.DebugView} {VRRig.DebugMoveState().Split(' ')[0]}");
                    }
                    yield return null;
                }
            }
            Log("== done");
            yield return Wait(1f);
            Application.Quit();
        }

        /// <summary>Round 161: what pulls Henry to one corner of the boat once it goes: each suspect switched off in turn.</summary>
        private static IEnumerator Round161()
        {
            Application.runInBackground = true;
            yield return LoadTestChapter("CH5");
            yield return Wait(8f);
            CH5DemonWorthy boat = null;
            foreach (var x in Resources.FindObjectsOfTypeAll<CH5DemonWorthy>()) if (((Component)x).gameObject.scene.IsValid()) { boat = x; break; }
            if (boat == null) { Log("no boat"); Application.Quit(); yield break; }
            foreach (var x in Resources.FindObjectsOfTypeAll<CH5Tunnels>()) if (((Component)x).gameObject.scene.IsValid()) { try { x.Activate(); } catch { } break; }
            yield return Wait(1f);
            var player = GameManager.Instance.Player;
            var pt = ((Component)player).transform;
            var bt = boat.m_Content != null ? boat.m_Content : ((Component)boat).transform;
            var cc = pt.GetComponent<CharacterController>();
            try
            {
                cc.enabled = false; pt.position = bt.TransformPoint(new Vector3(0f, 2.3f, 0f)); cc.enabled = true;
                player.SetLock(false);
                boat.Activate(); boat.ActivateLever();
            }
            catch (Exception e) { Log("board " + e.Message); }
            yield return Wait(2f);
            Log("throttle: " + VRLevers.DebugPullPart(boat.m_Lever, 1f));
            for (float until = Time.realtimeSinceStartup + 22f; Time.realtimeSinceStartup < until;) { try { VRRig.DebugStepOrigin(); } catch { } yield return null; }
            Log($"after the start: henry local {V(bt.InverseTransformPoint(pt.position))}; components on the player: {string.Join(", ", Names(((Component)player).gameObject))}");
            var inner = boat.m_InteriorCollider != null ? boat.m_InteriorCollider.GetComponent<Collider>() : null;
            var buoy = boat.m_Byoyancy;
            for (int test = 0; test < 6; test++)
            {
                string what = test switch { 0 => "nothing off", 1 => "the player controller off", 2 => "the interior box off", 3 => "buoyancy off", 4 => "the rig not stepped", 5 => "nothing off again" };
                try
                {
                    if (test == 1) ((Behaviour)player).enabled = false;
                    if (test == 2 && inner != null) inner.enabled = false;
                    if (test == 3 && buoy != null) ((Behaviour)buoy).enabled = false;
                }
                catch (Exception e) { Log("off " + e.Message); }
                try { cc.enabled = false; pt.position = bt.TransformPoint(new Vector3(0f, 2.3f, 0f)); cc.enabled = true; Physics.SyncTransforms(); } catch { }
                var from = bt.InverseTransformPoint(pt.position);
                string path = "";
                for (int f = 0; f < 120; f++)
                {
                    if (test != 4) { try { VRRig.DebugStepOrigin(); } catch { } }
                    yield return null;
                    if (f % 20 == 19) path += " " + V(bt.InverseTransformPoint(pt.position));
                }
                Log($"{what}: from {V(from)} ->{path}");
                try
                {
                    ((Behaviour)player).enabled = true;
                    if (inner != null) inner.enabled = true;
                    if (buoy != null) ((Behaviour)buoy).enabled = true;
                }
                catch { }
                yield return Wait(0.5f);
            }
            Log("== done");
            yield return Wait(1f);
            Application.Quit();
        }

        private static IEnumerable<string> Names(GameObject go)
        {
            foreach (var c in go.GetComponents<Component>()) if (c != null) yield return c.GetIl2CppType().Name + ((c is Behaviour b && !b.enabled) ? "(off)" : "");
        }

        /// <summary>Round 160: Henry sliding over the deck while the boat goes: without a head, then with one held still.</summary>
        private static IEnumerator Round160()
        {
            Application.runInBackground = true;
            yield return LoadTestChapter("CH5");
            yield return Wait(8f);
            CH5DemonWorthy boat = null;
            foreach (var x in Resources.FindObjectsOfTypeAll<CH5DemonWorthy>()) if (((Component)x).gameObject.scene.IsValid()) { boat = x; break; }
            if (boat == null) { Log("no boat"); Application.Quit(); yield break; }
            foreach (var x in Resources.FindObjectsOfTypeAll<CH5Tunnels>()) if (((Component)x).gameObject.scene.IsValid()) { try { x.Activate(); } catch { } break; }
            yield return Wait(1f);
            var player = GameManager.Instance.Player;
            var pt = ((Component)player).transform;
            var bt = boat.m_Content != null ? boat.m_Content : ((Component)boat).transform;
            var cc = pt.GetComponent<CharacterController>();
            try
            {
                cc.enabled = false; pt.position = bt.TransformPoint(new Vector3(0f, 2.3f, 0f)); cc.enabled = true;
                player.SetLock(false);
                boat.Activate(); boat.ActivateLever();
            }
            catch (Exception e) { Log("board " + e.Message); }
            yield return Wait(2f);
            Log("throttle: " + VRLevers.DebugPullPart(boat.m_Lever, 1f));
            float start = Time.realtimeSinceStartup;
            Vector3 lastBoat = bt.position, lastLocal = bt.InverseTransformPoint(pt.position);
            int frames = 0;
            while (Time.realtimeSinceStartup - start < 40f)
            {
                float t = Time.realtimeSinceStartup - start;
                bool head = t > 20f;
                if (head)
                {
                    VRSystem.HeadValid = true; VRSystem.HeadPosition = new Vector3(0f, 1.7f, 0f);
                    if (VRRig.Head != null) { VRRig.Head.localPosition = VRSystem.HeadPosition; VRRig.Head.localRotation = Quaternion.identity; }
                }
                var beforeStep = bt.InverseTransformPoint(pt.position);
                VRRig.DebugCarried = Vector3.zero; VRRig.DebugRoomMoved = Vector3.zero;
                try { VRRig.DebugStepOrigin(); } catch { }
                var afterStep = bt.InverseTransformPoint(pt.position);
                yield return null;
                var nextFrame = bt.InverseTransformPoint(pt.position);
                frames++;
                bool boatMoving = (bt.position - lastBoat).sqrMagnitude > 1e-8f;
                if ((t > 12.5f && t < 13f) || (t > 32.5f && t < 33f) || frames % 60 == 0)
                    Log($"t+{t:F2} ground normal {V(player.m_GroundNormal)} boat up {V(bt.up)} exempt={player.m_movementSlideExempt} external {V(player.m_ExternalForce)} head={head} boat moved {(bt.position - lastBoat).magnitude:F3} | henry local before step {V(beforeStep)} after step {V(afterStep)} next frame {V(nextFrame)} | carried {V(VRRig.DebugCarried)} room moved {V(VRRig.DebugRoomMoved)}");
                lastBoat = bt.position;
            }
            VRSystem.HeadValid = false;
            Log("== done");
            yield return Wait(1f);
            Application.Quit();
        }

        /// <summary>Round 159: which way the view faces on the boat as it turns (head held still in the room), and recentring back aboard.</summary>
        private static IEnumerator Round159()
        {
            Application.runInBackground = true;
            yield return LoadTestChapter("CH5");
            yield return Wait(8f);
            CH5DemonWorthy boat = null;
            foreach (var x in Resources.FindObjectsOfTypeAll<CH5DemonWorthy>()) if (((Component)x).gameObject.scene.IsValid()) { boat = x; break; }
            if (boat == null) { Log("no boat"); Application.Quit(); yield break; }
            var player = GameManager.Instance.Player;
            var pt = ((Component)player).transform;
            var bt = boat.m_Content != null ? boat.m_Content : ((Component)boat).transform;
            foreach (var x in Resources.FindObjectsOfTypeAll<CH5Tunnels>()) if (((Component)x).gameObject.scene.IsValid()) { try { x.Activate(); Log("tunnels on"); } catch (Exception e) { Log("tunnels " + e.Message); } break; }
            yield return Wait(1f);
            var cc = pt.GetComponent<CharacterController>();
            try
            {
                cc.enabled = false; pt.position = bt.TransformPoint(new Vector3(0f, 2.3f, 0f)); cc.enabled = true;
                player.SetLock(false);
                boat.Activate(); boat.ActivateLever();
            }
            catch (Exception e) { Log("board " + e.Message); }
            void FakeHead()
            {
                VRSystem.HeadValid = true;
                VRSystem.HeadPosition = new Vector3(0f, 1.7f, 0f);
                if (VRRig.Head != null) { VRRig.Head.localPosition = VRSystem.HeadPosition; VRRig.Head.localRotation = Quaternion.identity; }
            }
            float Yaw(Vector3 f) { f.y = 0f; return Mathf.Atan2(f.x, f.z) * Mathf.Rad2Deg; }
            yield return Wait(2f);
            Log("throttle: " + VRLevers.DebugPullPart(boat.m_Lever, 1f));
            float start = Time.realtimeSinceStartup, nextLog = 0f;
            bool movedOff = false, recentred = false;
            while (Time.realtimeSinceStartup - start < 90f)
            {
                FakeHead();
                try { VRRig.DebugStepOrigin(); } catch (Exception e) { Log("step " + e.Message.Split((char)10)[0]); }
                FakeHead();
                float t = Time.realtimeSinceStartup - start;
                if ((t > 12.5f && t < 13.2f) || (recentred && t < 27.3f)) Log($"  frame t+{t:F2} henry local {V(bt.InverseTransformPoint(pt.position))} boat {V(bt.position)} | {VRRig.DebugMoveState()}");
                if (t >= nextLog)
                {
                    nextLog = t + 1f;
                    float boatYaw = bt.eulerAngles.y, headYaw = VRRig.Head != null ? Yaw(VRRig.Head.forward) : 0f;
                    Log($"t+{t:F0} boat yaw {boatYaw:F0} view yaw {headYaw:F0} view against the boat {Mathf.DeltaAngle(boatYaw, headYaw):F0} | henry {pt.eulerAngles.y:F0} at local {V(bt.InverseTransformPoint(pt.position))} carried={(VRBoat.Carrying(pt) != null)} aboard={(VRBoat.Riding(pt.position) != null)} | {VRRig.DebugMoveState()}");
                }
                if (!movedOff && t > 25f)
                {
                    movedOff = true;
                    try { cc.enabled = false; pt.position = bt.TransformPoint(new Vector3(12f, 0f, 3f)); cc.enabled = true; } catch { }
                    Log($"put off the side: aboard={(VRBoat.Riding(pt.position) != null)} carried={(VRBoat.Carrying(pt) != null)}");
                }
                if (movedOff && !recentred && t > 27f)
                {
                    recentred = true;
                    VRRig.Recenter();
                    Log($"recentred: at local {V(bt.InverseTransformPoint(pt.position))} aboard={(VRBoat.Riding(pt.position) != null)}");
                }
                if (t > 35f && t < 39.5f) { var root = ((Component)boat).transform; root.rotation = Quaternion.Euler(0f, 20f * Time.unscaledDeltaTime, 0f) * root.rotation; }
                yield return null;
            }
            VRSystem.HeadValid = false;
            Log("== done");
            yield return Wait(1f);
            Application.Quit();
        }

        /// <summary>Round 158: walking on the moving boat as in a headset: room scale on, the head tracked and held still in the room.</summary>
        private static IEnumerator Round158()
        {
            Application.runInBackground = true;
            yield return LoadTestChapter("CH5");
            yield return Wait(8f);
            CH5DemonWorthy boat = null;
            foreach (var x in Resources.FindObjectsOfTypeAll<CH5DemonWorthy>()) if (((Component)x).gameObject.scene.IsValid()) { boat = x; break; }
            if (boat == null) { Log("no boat"); Application.Quit(); yield break; }
            var player = GameManager.Instance.Player;
            var pt = ((Component)player).transform;
            var bt = boat.m_Content != null ? boat.m_Content : ((Component)boat).transform;
            var cc = pt.GetComponent<CharacterController>();
            try
            {
                cc.enabled = false; pt.position = bt.TransformPoint(new Vector3(0f, 2.3f, 0f)); cc.enabled = true;
                player.SetLock(false);
                boat.Activate(); boat.ActivateLever();
            }
            catch (Exception e) { Log("board " + e.Message); }
            Log($"room scale {VRConfig.RoomScale.Value}, hand directed {VRConfig.HandDirectedMovement.Value}");
            void FakeHead()
            {
                VRSystem.HeadValid = true;
                VRSystem.HeadPosition = new Vector3(0f, 1.7f, 0f);
                if (VRRig.Head != null) { VRRig.Head.localPosition = VRSystem.HeadPosition; VRRig.Head.localRotation = Quaternion.identity; }
            }
            IEnumerator Walks(string when)
            {
                foreach (var stick in new[] { new Vector2(0f, 1f), new Vector2(1f, 0f), new Vector2(0f, -1f), new Vector2(-1f, 0f) })
                {
                    for (int f = 0; f < 10; f++) { FakeHead(); try { VRRig.DebugStepOrigin(); } catch { } yield return null; } // settle
                    var from = bt.InverseTransformPoint(pt.position);
                    float maxAway = 0f;
                    for (float until = Time.realtimeSinceStartup + 0.5f; Time.realtimeSinceStartup < until;)
                    {
                        FakeHead();
                        VRInput.DebugMove = stick; VRInput.Move = stick;
                        try { VRRig.DebugStepOrigin(); } catch (Exception e) { Log("step " + e.Message.Split((char)10)[0]); }
                        var m = bt.InverseTransformPoint(pt.position) - from; m.y = 0f; maxAway = Mathf.Max(maxAway, m.magnitude);
                        yield return null;
                    }
                    VRInput.DebugMove = null; VRInput.Move = Vector2.zero;
                    for (int f = 0; f < 20; f++) { FakeHead(); try { VRRig.DebugStepOrigin(); } catch { } yield return null; } // stick let go: does he stay?
                    var moved = bt.InverseTransformPoint(pt.position) - from; moved.y = 0f;
                    Log($"{when}, stick {stick}: furthest {maxAway:F2} m, kept {moved.magnitude:F2} m once let go; at {V(bt.InverseTransformPoint(pt.position))}");
                    // Back to the deck's middle for the next.
                    try { cc.enabled = false; pt.position = bt.TransformPoint(new Vector3(0f, 2.3f, 0f)); cc.enabled = true; } catch { }
                }
            }
            yield return Wait(2f);
            yield return Walks("before the lever");
            Log("throttle: " + VRLevers.DebugPullPart(boat.m_Lever, 1f));
            yield return Wait(3f);
            yield return Walks("riding");
            VRSystem.HeadValid = false;
            Log("== done");
            yield return Wait(1f);
            Application.Quit();
        }

        /// <summary>Round 157: the shape of the wall the lever switches on, and walking the deck with the body passing it.</summary>
        private static IEnumerator Round157()
        {
            Application.runInBackground = true;
            yield return LoadTestChapter("CH5");
            yield return Wait(8f);
            CH5DemonWorthy boat = null;
            foreach (var x in Resources.FindObjectsOfTypeAll<CH5DemonWorthy>()) if (((Component)x).gameObject.scene.IsValid()) { boat = x; break; }
            if (boat == null) { Log("no boat"); Application.Quit(); yield break; }
            var player = GameManager.Instance.Player;
            var pt = ((Component)player).transform;
            var bt = boat.m_Content != null ? boat.m_Content : ((Component)boat).transform;
            var cc = pt.GetComponent<CharacterController>();
            try
            {
                cc.enabled = false; pt.position = bt.TransformPoint(new Vector3(0f, 2.3f, 0f)); cc.enabled = true;
                player.SetLock(false);
                boat.Activate(); boat.ActivateLever();
            }
            catch (Exception e) { Log("board " + e.Message); }
            yield return Wait(2f);
            Log("throttle: " + VRLevers.DebugPullPart(boat.m_Lever, 1f));
            yield return Wait(3f);
            var inner = boat.m_InteriorCollider != null ? boat.m_InteriorCollider.GetComponent<Collider>() : null;
            if (inner == null) { Log("no interior collider"); Application.Quit(); yield break; }
            var mc = inner.TryCast<MeshCollider>();
            Log($"interior: on={inner.enabled} convex={(mc != null && mc.convex)} mesh {(mc != null && mc.sharedMesh != null ? mc.sharedMesh.name + " verts " + mc.sharedMesh.vertexCount + " readable " + mc.sharedMesh.isReadable : "-")} scale {V(inner.transform.lossyScale)} local pos {V(bt.InverseTransformPoint(inner.transform.position))}");
            // Its walls, felt for by rays from the deck's middle outwards and from outside inwards, at three heights.
            foreach (float h in new[] { 0.5f, 2.5f, 5f })
            {
                string outw = "", inw = "";
                for (int a = 0; a < 360; a += 30)
                {
                    var d = bt.TransformDirection(Quaternion.Euler(0f, a, 0f) * Vector3.forward);
                    var mid = bt.TransformPoint(new Vector3(0f, h, 0f));
                    outw += inner.Raycast(new Ray(mid, d), out var o, 30f) ? $" {a}:{o.distance:F1}" : $" {a}:-";
                    inw += inner.Raycast(new Ray(mid + d * 30f, -d), out var i, 30f) ? $" {a}:{30f - i.distance:F1}" : $" {a}:-";
                }
                Log($"height {h}: from the middle out{outw}");
                Log($"height {h}: from outside in{inw}");
            }
            try { Physics.IgnoreCollision(cc, inner, true); } catch (Exception e) { Log("ignore " + e.Message); }
            for (int dir = 0; dir < 8; dir++)
            {
                try { cc.enabled = false; pt.position = bt.TransformPoint(new Vector3(0f, 2.3f, 0f)); cc.enabled = true; Physics.IgnoreCollision(cc, inner, true); } catch { }
                yield return null;
                var from = bt.InverseTransformPoint(pt.position);
                var localDir = Quaternion.Euler(0f, dir * 45f, 0f) * Vector3.forward;
                for (float until = Time.realtimeSinceStartup + 2.5f; Time.realtimeSinceStartup < until;)
                {
                    var world = bt.TransformDirection(localDir); world.y = 0f;
                    var head = VRRig.Head != null ? VRRig.Head.forward : pt.forward; head.y = 0f; head.Normalize();
                    var right = new Vector3(head.z, 0f, -head.x);
                    VRInput.DebugMove = new Vector2(Vector3.Dot(world, right), Vector3.Dot(world, head)); VRInput.Move = VRInput.DebugMove.Value;
                    try { VRRig.DebugStepOrigin(); } catch { }
                    yield return null;
                }
                VRInput.DebugMove = null; VRInput.Move = Vector2.zero;
                yield return Wait(0.5f);
                var to = bt.InverseTransformPoint(pt.position);
                string block = "-";
                try
                {
                    var w = bt.TransformDirection(localDir); w.y = 0f; w.Normalize();
                    var p1 = pt.position + cc.center + Vector3.up * (cc.height * 0.5f - cc.radius);
                    var p2 = pt.position + cc.center - Vector3.up * (cc.height * 0.5f - cc.radius);
                    if (Physics.CapsuleCast(p1, p2, cc.radius * 0.95f, w, out var hit, 1f, ~0, QueryTriggerInteraction.Ignore))
                        block = $"{hit.collider.name} L{hit.collider.gameObject.layer} {hit.distance:F2}";
                }
                catch { }
                Log($"passing it, walk {dir * 45}°: from {V(from)} to {V(to)}; stopped by {block}; on boat={(VRBoat.Riding(pt.position) != null)}");
            }
            Log("== done");
            yield return Wait(1f);
            Application.Quit();
        }

        /// <summary>Round 156: what solid things come up around the boat once the lever is pulled, and walking from where the game puts Henry, all through the ride.</summary>
        private static IEnumerator Round156()
        {
            Application.runInBackground = true;
            yield return LoadTestChapter("CH5");
            yield return Wait(8f);
            CH5DemonWorthy boat = null;
            foreach (var x in Resources.FindObjectsOfTypeAll<CH5DemonWorthy>()) if (((Component)x).gameObject.scene.IsValid()) { boat = x; break; }
            if (boat == null) { Log("no boat"); Application.Quit(); yield break; }
            var player = GameManager.Instance.Player;
            var pt = ((Component)player).transform;
            var bt = boat.m_Content != null ? boat.m_Content : ((Component)boat).transform;
            var cc = pt.GetComponent<CharacterController>();
            try
            {
                cc.enabled = false; pt.position = bt.TransformPoint(new Vector3(0f, 2.3f, 0f)); cc.enabled = true;
                player.SetLock(false);
                boat.Activate(); boat.ActivateLever();
            }
            catch (Exception e) { Log("board " + e.Message); }
            yield return Wait(2f);
            Dictionary<IntPtr, string> Solid()
            {
                var d = new Dictionary<IntPtr, string>();
                foreach (var c in UnityEngine.Object.FindObjectsOfType<Collider>())
                {
                    if (c == null || c.isTrigger || !c.enabled) continue;
                    if ((c.ClosestPointOnBounds(pt.position) - pt.position).sqrMagnitude > 15f * 15f) continue;
                    if (c is CharacterController) continue;
                    d[c.Pointer] = $"{PathOf(c.transform)} {c.GetIl2CppType().Name} layer {c.gameObject.layer} local {V(bt.InverseTransformPoint(c.bounds.center))} size {V(c.bounds.size)} passes={Physics.GetIgnoreCollision(cc, c)}";
                }
                return d;
            }
            var before = Solid();
            Log($"before the lever: {before.Count} solid colliders near");
            foreach (var kv in before) Log("  " + kv.Value);
            Log("throttle: " + VRLevers.DebugPullPart(boat.m_Lever, 1f));
            var known = new HashSet<IntPtr>(before.Keys);
            float rideStart = Time.realtimeSinceStartup;
            int round = 0;
            while (Time.realtimeSinceStartup - rideStart < 45f && round < 12)
            {
                yield return Wait(1f);
                VRBoat.Update();
                var now = Solid();
                foreach (var kv in now) if (known.Add(kv.Key)) Log($"t+{Time.realtimeSinceStartup - rideStart:F0} new: {kv.Value}");
                foreach (var k in before.Keys) if (!now.ContainsKey(k) && known.Remove(k)) Log($"t+{Time.realtimeSinceStartup - rideStart:F0} gone: {before[k]}");
                var at = bt.InverseTransformPoint(pt.position);
                string walks = "";
                for (int dir = 0; dir < 4; dir++)
                {
                    var from = bt.InverseTransformPoint(pt.position);
                    var localDir = Quaternion.Euler(0f, dir * 90f, 0f) * Vector3.forward;
                    for (float until = Time.realtimeSinceStartup + 0.6f; Time.realtimeSinceStartup < until;)
                    {
                        VRBoat.Update();
                        var world = bt.TransformDirection(localDir); world.y = 0f;
                        var head = VRRig.Head != null ? VRRig.Head.forward : pt.forward; head.y = 0f; head.Normalize();
                        var right = new Vector3(head.z, 0f, -head.x);
                        VRInput.DebugMove = new Vector2(Vector3.Dot(world, right), Vector3.Dot(world, head)); VRInput.Move = VRInput.DebugMove.Value;
                        try { VRRig.DebugStepOrigin(); } catch { }
                        yield return null;
                    }
                    VRInput.DebugMove = null; VRInput.Move = Vector2.zero;
                    var moved = bt.InverseTransformPoint(pt.position) - from; moved.y = 0f;
                    string block = "";
                    try
                    {
                        var w = bt.TransformDirection(localDir); w.y = 0f; w.Normalize();
                        var p1 = pt.position + cc.center + Vector3.up * (cc.height * 0.5f - cc.radius);
                        var p2 = pt.position + cc.center - Vector3.up * (cc.height * 0.5f - cc.radius);
                        if (Physics.CapsuleCast(p1, p2, cc.radius * 0.95f, w, out var hit, 0.5f, ~0, QueryTriggerInteraction.Ignore))
                            block = $" [{hit.collider.name} L{hit.collider.gameObject.layer} {hit.distance:F2}]";
                    }
                    catch { }
                    walks += $" {dir * 90}°:{moved.magnitude:F2}{block}";
                }
                Log($"t+{Time.realtimeSinceStartup - rideStart:F0} at local {V(at)} parent {(pt.parent != null ? pt.parent.name : "-")} locked={player.isLocked}/{player.isMoveLocked} cc on={cc.enabled} | walks{walks} | {VRRig.DebugMoveState()}");
                round++;
            }
            Log("== done");
            yield return Wait(1f);
            Application.Quit();
        }

        /// <summary>Round 155: how far Henry can walk each way on the moving boat, and what stops him.</summary>
        private static IEnumerator Round155()
        {
            Application.runInBackground = true;
            yield return LoadTestChapter("CH5");
            yield return Wait(8f);
            CH5DemonWorthy boat = null;
            foreach (var x in Resources.FindObjectsOfTypeAll<CH5DemonWorthy>()) if (((Component)x).gameObject.scene.IsValid()) { boat = x; break; }
            if (boat == null) { Log("no boat"); Application.Quit(); yield break; }
            var player = GameManager.Instance.Player;
            var pt = ((Component)player).transform;
            var bt = boat.m_Content != null ? boat.m_Content : ((Component)boat).transform;
            var cc = pt.GetComponent<CharacterController>();
            try
            {
                cc.enabled = false; pt.position = bt.TransformPoint(new Vector3(0f, 2.3f, 0f)); cc.enabled = true;
                player.SetLock(false);
                boat.Activate(); boat.ActivateLever();
            }
            catch (Exception e) { Log("board " + e.Message); }
            yield return Wait(2f);
            Log("throttle: " + VRLevers.DebugPullPart(boat.m_Lever, 1f));
            yield return Wait(3f);
            Log($"cc radius {cc.radius} height {cc.height} centre {V(cc.center)} slope {cc.slopeLimit} step {cc.stepOffset}");
            void Colliders(string what, GameObject go)
            {
                if (go == null) { Log($"{what}: none"); return; }
                foreach (var c in go.GetComponentsInChildren<Collider>(true))
                {
                    var b = c.bounds;
                    Log($"{what}: {PathOf(c.transform)} {c.GetIl2CppType().Name} trigger={c.isTrigger} on={c.enabled && c.gameObject.activeInHierarchy} layer {c.gameObject.layer} local centre {V(bt.InverseTransformPoint(b.center))} size {V(b.size)}");
                }
            }
            Colliders("interior", boat.m_InteriorCollider);
            Colliders("exterior", boat.m_ExteriorCollider);
            int n = 0;
            foreach (var c in ((Component)boat).GetComponentsInChildren<Collider>(true))
            {
                if (c.isTrigger || !c.enabled || !c.gameObject.activeInHierarchy) continue;
                if (++n > 60) break;
                Log($"boat collider: {PathOf(c.transform)} {c.GetIl2CppType().Name} layer {c.gameObject.layer} local {V(bt.InverseTransformPoint(c.bounds.center))} size {V(c.bounds.size)} console={VRBoat.IsConsole(c)}");
            }
            for (int dir = 0; dir < 8; dir++)
            {
                try { cc.enabled = false; pt.position = bt.TransformPoint(new Vector3(0f, 2.3f, 0f)); cc.enabled = true; } catch { }
                yield return null;
                var from = bt.InverseTransformPoint(pt.position);
                float ang = dir * 45f;
                var localDir = Quaternion.Euler(0f, ang, 0f) * Vector3.forward;
                Vector3 lastLocal = from; float stuckFor = 0f;
                for (float until = Time.realtimeSinceStartup + 3f; Time.realtimeSinceStartup < until;)
                {
                    VRBoat.Update();
                // The stick pushed towards that way on the boat, whichever way the head looks.
                    var world = bt.TransformDirection(localDir); world.y = 0f;
                    var head = VRRig.Head != null ? VRRig.Head.forward : pt.forward; head.y = 0f; head.Normalize();
                    var right = new Vector3(head.z, 0f, -head.x);
                    VRInput.DebugMove = new Vector2(Vector3.Dot(world, right), Vector3.Dot(world, head)); VRInput.Move = VRInput.DebugMove.Value;
                    try { VRRig.DebugStepOrigin(); } catch (Exception e) { Log("step " + e.Message.Split((char)10)[0]); }
                    var now = bt.InverseTransformPoint(pt.position);
                    if ((now - lastLocal).sqrMagnitude < 1e-6f) stuckFor += Time.unscaledDeltaTime; else stuckFor = 0f;
                    lastLocal = now;
                    if (stuckFor > 0.3f) break;
                    yield return null;
                }
                VRInput.DebugMove = null; VRInput.Move = Vector2.zero;
                var to = bt.InverseTransformPoint(pt.position);
                var moved = to - from; moved.y = 0f;
                // What stands in the way now.
                string block = "-";
                try
                {
                    var w = bt.TransformDirection(localDir); w.y = 0f; w.Normalize();
                    var p1 = pt.position + cc.center + Vector3.up * (cc.height * 0.5f - cc.radius);
                    var p2 = pt.position + cc.center - Vector3.up * (cc.height * 0.5f - cc.radius);
                    if (Physics.CapsuleCast(p1, p2, cc.radius * 0.95f, w, out var hit, 1f, ~0, QueryTriggerInteraction.Ignore))
                        block = $"{PathOf(hit.collider.transform)} ({hit.collider.GetIl2CppType().Name}, layer {hit.collider.gameObject.layer}) {hit.distance:F2} m on";
                }
                catch (Exception e) { block = "cast " + e.Message; }
                Log($"walk {ang:F0}°: {moved.magnitude:F2} m to local {V(to)}; stopped by {block}; on boat={(VRBoat.Riding(pt.position) != null)}");
                yield return Wait(0.3f);
            }
            Log("== done");
            yield return Wait(1f);
            Application.Quit();
        }

        private static IEnumerator PuddleView()
        {
            Application.runInBackground = true;
            yield return LoadTestChapter("CH4");
            yield return Wait(6f);
            for (int s = 0; s < SceneManager.sceneCount; s++) VRHitMarks.AddDecalCards(SceneManager.GetSceneAt(s));
            var gm = GameManager.Instance;
            var cam = gm.GameCamera.Camera;
            var at = ((Component)gm.Player).transform.position;
            var rt = new RenderTexture(700, 500, 24); rt.Create();
            var proj = EyeProjection(-1.0f, 1.0f, -0.71f, 0.71f, 0.05f, cam.farClipPlane);
            int shown = 0;
            var list = new List<global::Decal>();
            foreach (var d in Resources.FindObjectsOfTypeAll<global::Decal>())
                if (d.gameObject.scene.IsValid() && d.name.Contains("ink_splat") && d.gameObject.activeInHierarchy) list.Add(d);
            list.Sort((a, b) => (a.transform.position - at).sqrMagnitude.CompareTo((b.transform.position - at).sqrMagnitude));
            foreach (var d in list)
            {
                if (shown >= 4) break;
                var t = d.transform;
                var box = new Bounds(t.position, Vector3.zero);
                for (int c = 0; c < 8; c++)
                    box.Encapsulate(t.TransformPoint(new Vector3((c & 1) - 0.5f, ((c >> 1) & 1) - 0.5f, ((c >> 2) & 1) - 0.5f)));
                Log($"decal {d.name} at {V(t.position)} scale {V(t.lossyScale)} fwd {V(t.forward)} box {V(box.size)}");
                foreach (var r in Resources.FindObjectsOfTypeAll<MeshRenderer>())
                {
                    if (!r.gameObject.scene.IsValid() || !r.enabled || !r.gameObject.activeInHierarchy || !r.bounds.Intersects(box)) continue;
                    if (r.name.StartsWith("BendyVR")) continue;
                    var mf = r.GetComponent<MeshFilter>();
                    var m = mf != null ? mf.sharedMesh : null;
                    Log($"  over {PathOf(r.transform)} layer {r.gameObject.layer} static batch={r.isPartOfStaticBatch} mesh {(m != null ? m.name : "-")} readable={(m != null && m.isReadable)} verts {(m != null ? m.vertexCount : 0)} subs {(m != null ? m.subMeshCount : 0)}");
                }
                // A view from 1.6 m up, 2.5 m back from the decal, looking at it.
                var flat = t.forward; if (Mathf.Abs(flat.y) > 0.9f) flat = t.up; flat.y = 0f; flat = flat.sqrMagnitude > 1e-4f ? flat.normalized : Vector3.forward;
                float ws = VRRig.WorldScale;
                var eye = t.position - flat * 2.5f * ws + Vector3.up * 1.6f * ws;
                var look = Quaternion.LookRotation(t.position - eye);
                var card = t.Find("BendyVR_DecalCard");
                if (card != null) card.gameObject.SetActive(false);
                DrawEye(cam, gm.GameCamera.WeaponCamera, rt, eye, look, proj); SaveRt(rt, $"puddle{shown}_none");
                try { var sys = DynamicDecals.system; sys.CullProjections(cam); sys.RenderProjections(cam); } catch (Exception e) { Log("game decals " + e.Message); }
                DrawEye(cam, gm.GameCamera.WeaponCamera, rt, eye, look, proj); SaveRt(rt, $"puddle{shown}_game");
                if (card != null) card.gameObject.SetActive(true);
                DrawEye(cam, gm.GameCamera.WeaponCamera, rt, eye, look, proj); SaveRt(rt, $"puddle{shown}_mod");
                shown++;
                yield return null;
            }
            Log("== done");
            yield return Wait(1f);
            Application.Quit();
        }

        /// <summary>Round 194: walking up to the melting tommy gun plays it (it could be left unreachable).</summary>
        /// <summary>Round 218: chapter 3's gear boxes, and whether any part of one was taken on as a loose prop.</summary>
        /// <summary>The mod's per-level setup, as Mod runs it when a level loads in VR, each step timed.</summary>
        private static void TimedSceneHooks(UnityEngine.SceneManagement.Scene scene)
        {
            void T(string what, Action a)
            {
                var sw = System.Diagnostics.Stopwatch.StartNew();
                try { a(); } catch (Exception e) { Log($"   {what} failed: {e.Message}"); }
                if (sw.ElapsedMilliseconds > 30) Log($"   {what}: {sw.ElapsedMilliseconds} ms");
            }
            Log($"hooks for {scene.name}:");
            var all = System.Diagnostics.Stopwatch.StartNew();
            T("props", () => VRRegularInteractables.RegisterSceneProps(scene));
            T("trash cans", () => Log("   trash cans copied: " + VREnemyBodies.AddTrashCans(scene)));
            T("decals", () => VRHitMarks.AddDecalCards(scene));
            T("switches", () => VRSwitches.OnSceneLoaded(scene));
            T("ch3 tasks", () => VRChapter3Tasks.OnSceneLoaded(scene));
            T("ch3", () => VRChapter3.OnSceneLoaded());
            T("later chapters", () => VRLaterChapters.OnSceneLoaded(scene));
            T("performance", () => VRPerformance.OnSceneLoaded(scene));
            T("post effects", () => VRPostEffects.OnSceneLoaded());
            T("scene optimizations", () => VRSceneOptimizations.OnSceneLoaded());
            Log($"   all: {all.ElapsedMilliseconds} ms");
        }

        private static void TimedUnloadHooks()
        {
            var sw = System.Diagnostics.Stopwatch.StartNew();
            try
            {
                VRValves.OnSceneUnloaded(); VRRegularInteractables.OnSceneUnloaded(); VRPhysicalButtons.OnSceneUnloaded();
                VRHingedLids.OnSceneUnloaded(); VRItemDock.OnSceneUnloaded(); VRLevers.OnSceneUnloaded(); VRDarts.OnSceneUnloaded();
                VRTriggers.OnSceneUnloaded(); VRDoors.OnSceneUnloaded(); VRTouchables.OnSceneUnloaded(); VRChapter3Tasks.OnSceneUnloaded();
                VRWeapon.OnSceneUnloaded(); VRFlashlight.OnSceneUnloaded(); VRSeeingTool.OnSceneUnloaded(); VRBoat.OnSceneUnloaded();
                VRClosets.OnSceneUnloaded(); VRChapter3.OnSceneUnloaded(); VRSlides.OnSceneUnloaded(); VRLaterChapters.OnSceneUnloaded();
                VRCarnival.OnSceneUnloaded(); VRInkMaker.OnSceneUnloaded();
            }
            catch (Exception e) { Log("unload hooks failed: " + e); }
            Log($"unload hooks: {sw.ElapsedMilliseconds} ms");
        }

        /// <summary>
        /// Round 220: chapter 4 finished the game's way (its chapter controller completes it: the save moves on to chapter
        /// 5 and loads it), with the mod's level setup run on both, every frame counted. Then chapter 5's dial.
        /// </summary>
        private static IEnumerator Round220()
        {
            Application.runInBackground = true;
            yield return LoadTestChapter("CH4");
            yield return Wait(6f);
            var ch4 = SceneManager.GetSceneByName("CH4");
            TimedSceneHooks(ch4);
            yield return Wait(2f);
            ChapterController chapter = null;
            try { chapter = GameManager.Instance.CurrentChapter.TryCast<ChapterController>(); } catch (Exception e) { Log("chapter failed " + e.Message); }
            if (chapter == null) { Log("no chapter controller"); Log("== done"); yield return Wait(1f); Application.Quit(); yield break; }
            Log($"chapter {chapter.m_Chapter} active={chapter.m_IsActive}: completing it");
            UseTestSlot();
            try
            {
                var save = GameManager.Instance.GameData.CurrentSaveFile;
                if (save.CH4Data == null) { save.CH4Data = new CH4DataVO(); Log("test save had no chapter 4 record: made one"); }
            }
            catch (Exception e) { Log("save record failed " + e.Message); }
            bool unloaded = false;
            try { chapter.CompleteChapter(); } catch (Exception e) { Log("complete failed " + e); }
            int lastFrame = Time.frameCount;
            float start = Time.realtimeSinceStartup, worst = 0f, prev = start;
            bool hooked = false;
            while (Time.realtimeSinceStartup - start < 120f)
            {
                yield return null;
                float now = Time.realtimeSinceStartup;
                if (now - prev > worst) worst = now - prev;
                if (now - prev > 1f) Log($"   long frame {now - prev:F1} s at {now - start:F1} s");
                prev = now;
                var ch5 = SceneManager.GetSceneByName("CH5");
                if (!unloaded && !SceneManager.GetSceneByName("CH4").isLoaded) { unloaded = true; Log($"CH4 gone at {now - start:F1} s"); TimedUnloadHooks(); }
                if (!hooked && ch5.IsValid() && ch5.isLoaded)
                {
                    bool ready = false;
                    try { ready = GameManager.Instance.Player != null && GameManager.Instance.CurrentChapter != null; } catch { }
                    if (ready)
                    {
                        hooked = true;
                        Log($"CH5 loaded at {now - start:F1} s, frames {Time.frameCount - lastFrame}");
                        TimedSceneHooks(ch5);
                        break;
                    }
                }
            }
            Log($"after {Time.realtimeSinceStartup - start:F1} s: scenes {string.Join(",", Enumerable.Range(0, SceneManager.sceneCount).Select(i => SceneManager.GetSceneAt(i).name))}, worst frame {worst:F1} s, chapter {(GameManager.Instance.CurrentChapter != null ? GameManager.Instance.CurrentChapter.name : "none")}");
            for (int i = 0; i < 10; i++)
            {
                yield return Wait(3f);
                string p = "?";
                try { p = V(((Component)GameManager.Instance.Player).transform.position); } catch { }
                Log($"   +{(i + 1) * 3} s: frame {Time.frameCount}, player {p}, worst {worst:F1}");
            }
            // Chapter 5's dial, turned by hand as chapter 4's is.
            foreach (var m in Resources.FindObjectsOfTypeAll<CH5InkMakerController>())
                if (((Component)m).gameObject.scene.IsValid()) VRInkMaker.Add(m);
            try { Log("ch5 dial to 3: " + VRInkMaker.DebugTurnDial(3)); Log("ch5 dial to 0: " + VRInkMaker.DebugTurnDial(0)); }
            catch (Exception e) { Log("ch5 dial failed " + e); }
            try
            {
                foreach (var m in Resources.FindObjectsOfTypeAll<CH5InkMakerController>())
                    if (((Component)m).gameObject.scene.IsValid() && m.m_DialFrame != null)
                        Log($"ch5 dial frame: hand-only={BendyVR.Patches.InteractionSource.IsPhysical(m.m_DialFrame)} touchable={VRTouchables.IsTouchable(m.m_DialFrame)} is dial={VRInkMaker.IsDial(m.m_DialFrame)}");
            }
            catch (Exception e) { Log("ch5 dial frame failed " + e.Message); }
            Log("== done");
            yield return Wait(1f);
            Application.Quit();
        }

        /// <summary>
        /// Round 219, chapter 3: the empty soup pot answers a touch; a weapon thrown through the dropbox goes in; the
        /// closets no longer count you as stepping in from the floor above or below.
        /// </summary>
        /// <summary>
        /// Chapter 4's levers and wheels from the edge of the game's own reach: the trigger must be held back on each,
        /// by the same cast the game makes (the old check cast only as far as the controller's look distance).
        /// </summary>
        private static IEnumerator Round224()
        {
            Application.runInBackground = true;
            yield return LoadTestChapter("CH4");
            yield return Wait(6f);
            for (int i = 0; i < SceneManager.sceneCount; i++) TimedSceneHooks(SceneManager.GetSceneAt(i));
            yield return Wait(2f);
            var player = GameManager.Instance.Player;
            var c = player.m_Interaction;
            Log($"controller look distance {c.m_LookDistance:F2}, sphere {c.m_SphereCastThickness:F2}; the game's own distance passed in: {BendyVR.Patches.InteractionSource.LastDistance:F2}");
            float reach = Mathf.Max(BendyVR.Patches.InteractionSource.LastDistance, c.m_LookDistance);
            int ok = 0, bad = 0;
            foreach (var it in Resources.FindObjectsOfTypeAll<Interactable>())
            {
                if (it == null || !((Component)it).gameObject.scene.IsValid() || !((Component)it).gameObject.activeInHierarchy) continue;
                bool lever = BendyVR.VR.VRLevers.IsLever(it) && !BendyVR.VR.VRLevers.TriggerWorks(it), valve = VRConfig.PhysicalValves.Value && BendyVR.VR.VRValves.IsValve(it);
                if (!lever && !valve) continue;
                var col = ((Component)it).GetComponent<Collider>();
                if (col == null || !col.enabled) continue;
                var target = col.bounds.center;
                foreach (float share in new[] { 0.5f, 0.9f })
                {
                    // From in front of it (towards where the player can stand), share of the reach away.
                    var dir = (((Component)player).transform.position - target); dir.y = 0f;
                    if (dir.sqrMagnitude < 1e-4f) dir = Vector3.forward;
                    var from = target + dir.normalized * reach * share;
                    bool blocked = BendyVR.Patches.InteractionSource.DebugDecide(c, from, (target - from).normalized, reach);
                    bool sees = Physics.SphereCast(from, c.m_SphereCastThickness, (target - from).normalized, out var hit, reach, ~c.m_IgnoreLayers.value) && hit.transform.GetComponent<Interactable>() == it;
                    bool oldBlocked = (from - target).magnitude <= c.m_LookDistance && sees;
                    if (sees) { if (blocked) ok++; else bad++; }
                    Log($"{(lever ? "lever" : "wheel")} '{((Component)it).name}' at {share:P0} of reach: game's cast reaches it={sees}, held back now={blocked}, held back before={oldBlocked}");
                }
            }
            Log($"reached and held back {ok}, reached and let through {bad} (want 0)");
            Log("== done");
            yield return Wait(1f);
            Application.Quit();
        }

        internal static string BulletLog = "";
        public static void BulletSeen(GameObject other)
        {
            try { if (BulletLog.Length < 600) BulletLog += $"[{other.name} L{other.layer} hittable={(other.GetComponent<Ai.BaseAiController>() != null)}] "; } catch { }
        }

        /// <summary>Round 225: what a tommy gun shot hits on enemies and cutouts, and whether it does damage.</summary>
        private static IEnumerator Round225()
        {
            Application.runInBackground = true;
            foreach (var ch in new[] { "CH3", "CH4" })
            {
                if (ch == "CH3") yield return LoadTestChapter("CH3");
                else { GameManager.Instance.CurrentChapter.LoadChapter("CH4"); yield return Wait(40f); UseTestSlot(); }
                yield return Wait(6f);
                for (int i = 0; i < SceneManager.sceneCount; i++) TimedSceneHooks(SceneManager.GetSceneAt(i));
                yield return Wait(1f);
                GunWeapon gun = null;
                foreach (var w in Resources.FindObjectsOfTypeAll<BaseWeapon>())
                    if (((Component)w).gameObject.scene.IsValid() && w.name.Contains("TommyGun") && w.TryCast<GunWeapon>() != null) { gun = w.TryCast<GunWeapon>(); break; }
                if (gun == null) { Log($"{ch}: no tommy gun"); continue; }
                int mask = ~gun.m_IgnoreLayers.value;
                foreach (var w in Resources.FindObjectsOfTypeAll<GunWeapon>()) Log($"  gun object {w.name} scene={((Component)w).gameObject.scene.name} range {w.m_WeaponRange:F2} active={((Component)w).gameObject.activeInHierarchy}");
                Log($"{ch}: gun {gun.name}, range {gun.m_WeaponRange:F1}, layers hit: {Convert.ToString(mask, 2).PadLeft(32, '0')} (layer 6 hit={(mask & (1 << 6)) != 0})");
                // An enemy put in front of the gun, with its stand-in body, shot with the gun's own bullet particles.
                for (var u = ((Component)gun).transform; u != null; u = u.parent) if (!u.gameObject.activeSelf) u.gameObject.SetActive(true);
                Ai.BaseAiController enemy = null;
                foreach (var ai in Resources.FindObjectsOfTypeAll<Ai.BaseAiController>())
                    if (((Component)ai).gameObject.scene.IsValid() && ai.m_CharacterController != null && ai.m_Health > 0 && ai.m_Health < 100 && ai.name.Contains("Clone")) { enemy = ai; break; }
                if (enemy == null) { Log("no enemy to shoot"); continue; }
                var pp = ((Component)GameManager.Instance.Player).transform.position;
                var bt = ((Component)gun.m_Bullets).transform;
                var gt = ((Component)gun).transform;
                var open = Vector3.forward; float far = 0f;
                for (int a = 0; a < 16; a++)
                {
                    var d = Quaternion.Euler(0f, a * 22.5f, 0f) * Vector3.forward;
                    float dist = Physics.Raycast(pp + Vector3.up * 2.5f, d, out var wh, 40f, ~(1 << 6) & ~(1 << 19), QueryTriggerInteraction.Ignore) ? wh.distance : 40f;
                    if (dist > far) { far = dist; open = d; }
                }
                Log($"most open way {open:F2}, {far:F1} clear");
                gt.position = pp + Vector3.up * 2.5f + open * 1.5f;
                gt.rotation = Quaternion.FromToRotation(bt.forward, open) * gt.rotation;
                for (var u = ((Component)enemy).transform; u != null; u = u.parent) if (!u.gameObject.activeSelf) u.gameObject.SetActive(true);
                var cc = enemy.m_CharacterController;
                var et = ((Component)enemy).transform;
                et.position += (bt.position + open * 5f) - cc.bounds.center;
                VREnemyBodies.Add(cc); VREnemyBodies.Follow(cc, true);
                yield return new WaitForFixedUpdate();
                yield return null;
                try
                {
                    BendyVRMod.HarmonyInstance.Patch(HarmonyLib.AccessTools.Method(typeof(CH3InkBullet), "OnParticleCollision"),
                        prefix: new HarmonyLib.HarmonyMethod(typeof(DevDump).GetMethod(nameof(BulletSeen), System.Reflection.BindingFlags.Public | System.Reflection.BindingFlags.Static)));
                }
                catch (Exception e) { Log("bullet spy: " + e.Message); }
                Log($"enemy thought {enemy.CurrentThought} invincible {enemy.m_IsInvincible} layer {((Component)cc).gameObject.layer} cc on the AI's object {((Component)cc).gameObject.Pointer == ((Component)enemy).gameObject.Pointer}");
                Log($"{ch}: shooting '{enemy.name}' at {cc.bounds.center:F1} from {bt.position:F1} along {bt.forward:F2}; bullets: {VRGuns.DebugBullets(gun)}");
                var probe = Physics.Raycast(bt.position, bt.forward, out var ph, 20f) ? $"{ph.collider.name}[L{ph.collider.gameObject.layer}] d{ph.distance:F1}" : "nothing";
                Log($"  first thing on the bullets' line: {probe}");
                foreach (bool fixd in new[] { false, true })
                {
                    if (fixd) VRGuns.PassStandIns(gun);
                    int hp0 = enemy.m_CurrentHealth;
                    BulletLog = "";
                    for (int k = 0; k < 6; k++)
                    {
                        var aim = (cc.bounds.center - bt.position).normalized;
                        gt.rotation = Quaternion.FromToRotation(bt.forward, aim) * gt.rotation;
                        gun.m_Bullets.Emit(3);
                        yield return Wait(0.25f);
                    }
                    yield return Wait(0.5f);
                    Log($"  {(fixd ? "with the fix" : "as before")}: bullets {VRGuns.DebugBullets(gun)} health {hp0} -> {enemy.m_CurrentHealth}; bullets touched {BulletLog}");
                }
            }
            Log("== done");
            yield return Wait(1f);
            Application.Quit();
        }

        /// <summary>Every lever and switch in chapters 3 and 4: whether the mod has it, whether the trigger is let through.</summary>
        private static IEnumerator Round223()
        {
            Application.runInBackground = true;
            foreach (var ch in new[] { "CH3", "CH4" })
            {
                if (ch == "CH3") yield return LoadTestChapter("CH3");
                else { GameManager.Instance.CurrentChapter.LoadChapter("CH4"); yield return Wait(40f); UseTestSlot(); }
                yield return Wait(6f);
                for (int i = 0; i < SceneManager.sceneCount; i++) TimedSceneHooks(SceneManager.GetSceneAt(i));
                yield return Wait(1f);
                int n = 0;
                foreach (var it in Resources.FindObjectsOfTypeAll<Interactable>())
                {
                    try
                    {
                        if (!((Component)it).gameObject.scene.IsValid()) continue;
                        string type = it.GetIl2CppType().Name, name = ((Component)it).name;
                        bool lever = BendyVR.VR.VRLevers.IsLever(it);
                        bool looks = lever || (type + name).IndexOf("Lever", StringComparison.OrdinalIgnoreCase) >= 0 || (type + name).IndexOf("Switch", StringComparison.OrdinalIgnoreCase) >= 0 || type.Contains("SaveStation") || (type + name).IndexOf("Handle", StringComparison.OrdinalIgnoreCase) >= 0;
                        if (!looks) continue;
                        n++;
                        Log($"{ch} {type} '{name}': lever={lever} triggerWorks={BendyVR.VR.VRLevers.TriggerWorks(it)} physical(trigger blocked)={BendyVR.Patches.InteractionSource.IsPhysical(it)} active={it.Active}");
                    }
                    catch (Exception e) { Log("item failed " + e.Message); }
                }
                Log($"{ch}: {n} levers/switches listed");
            }
            Log("== done");
            yield return Wait(1f);
            Application.Quit();
        }

        /// <summary>
        /// The melting tommy gun before its task listens for it (Alice's mission-start dialogue still on): door open,
        /// standing right at it, walking up must not melt it. Once a listener is there, it melts as before.
        /// </summary>
        private static IEnumerator Round222()
        {
            Application.runInBackground = true;
            foreach (var t in new[] { typeof(Patches.WeaponStationOpenPatch), typeof(Patches.WeaponStationOpenedPatch), typeof(Patches.WeaponStationClosePatch) })
                BendyVRMod.HarmonyInstance.CreateClassProcessor(t).Patch();
            yield return LoadTestChapter("CH3");
            yield return Wait(6f);
            float ws = VRRig.WorldScale;
            var player = GameManager.Instance.Player;
            CH3WeaponStation station = null;
            foreach (var x in Resources.FindObjectsOfTypeAll<CH3WeaponStation>())
                if (((Component)x).gameObject.scene.IsValid()) { station = x; VRWeapon.AddStation(x); }
            CH3WeaponStationController ctl = null;
            foreach (var c in Resources.FindObjectsOfTypeAll<CH3WeaponStationController>()) if (((Component)c).gameObject.scene.IsValid()) ctl = c;
            if (station == null || station.m_TommyGunFake == null) { Log("no station or fake"); Log("== done"); yield return Wait(1f); Application.Quit(); yield break; }
            var fake = station.m_TommyGunFake;
            Log($"start: {VRWeapon.DebugFake()}");
            var tr = ((Component)fake).transform;
            while (tr != null) { tr.gameObject.SetActive(true); tr = tr.parent; }
            try { fake.ResetInteraction(); fake.SetActive(true); } catch (Exception e) { Log("fake on: " + e.Message); }
            try { if (ctl != null) ctl.Open(); else station.Open(); } catch (Exception e) { Log("open: " + e.Message); }
            yield return Wait(6f);
            {
                var col = ((Component)fake).GetComponentInChildren<Collider>();
                var dir = ((Component)station).transform.forward;
                TeleportPlayer(player, ((Component)fake).transform.position + dir * 0.6f * ws - Vector3.up * 0.5f * ws);
                var me = ((Component)player).transform.position;
                var edge = col.bounds.ClosestPoint(new Vector3(me.x, col.bounds.center.y, me.z));
                var flat = new Vector3(me.x - edge.x, 0f, me.z - edge.z).normalized;
                TeleportPlayer(player, new Vector3(edge.x, me.y, edge.z) + flat * 0.5f * ws);
            }
            yield return null;
            Log($"door open, nothing listening yet: {VRWeapon.DebugFake()}");
            for (float until = Time.unscaledTime + 1.5f; Time.unscaledTime < until;) { VRWeapon.DebugWalkUp(3.05f); yield return null; }
            Log($"stood at it 1.5 s: melted={fake.isInteracted} active={fake.Active} (want False, True)");
            int melted = 0;
            var handler = Il2CppInterop.Runtime.DelegateSupport.ConvertDelegate<Il2CppSystem.EventHandler>(
                new Action<Il2CppSystem.Object, Il2CppSystem.EventArgs>((o, e) => melted++));
            fake.add_OnInteracted(handler);
            Log($"the task listening: {VRWeapon.DebugFake()}");
            for (float until = Time.unscaledTime + 1.5f; Time.unscaledTime < until;) { VRWeapon.DebugWalkUp(3.05f); yield return null; }
            Log($"stood at it 1.5 s more: heard {melted}x melted={fake.isInteracted} (want 1, True)");
            Log("== done");
            yield return Wait(2f);
            Application.Quit();
        }

        /// <summary>
        /// The Bertrum fight, from save slot 1 (read only: saves outside slot 3 are blocked). The tape in his room is
        /// played to start it; once it runs, what it costs is measured: both eyes at 2692 round eight ways, the CPU's
        /// frame, and what is drawn (lights, shadows, renderers) near him.
        /// </summary>
        private static IEnumerator Round221()
        {
            Application.runInBackground = true;
            yield return Wait(30f);
            string chapter = null;
            try
            {
                var data = GameManager.Instance.GameData;
                var f = data.SaveFiles[0];
                Log($"slot 1: chapter={f.CurrentChapter} playtime={f.PlayTime}");
                if (_continueIndex < 0) _continueIndex = data.ContinueIndex;
                data.CurrentSaveFile = f;
                chapter = f.CurrentChapter.ToString();
            }
            catch (Exception e) { Log("slot 1 failed " + e); }
            string scene = chapter != null && chapter.Contains("4") ? "CH4" : "CH4";
            SceneManager.LoadSceneAsync(scene, LoadSceneMode.Single);
            float giveUp = Time.realtimeSinceStartup + 150f;
            while (Time.realtimeSinceStartup < giveUp)
            {
                bool ready = false;
                try { var g = GameManager.Instance; ready = g != null && g.Player != null && g.CurrentChapter != null && UnityEngine.Object.FindObjectOfType<CH4BertrumController>() != null; } catch { }
                if (ready) break;
                yield return Wait(1f);
            }
            yield return Wait(10f);
            try { GameManager.Instance.GameData.CurrentSaveFile = GameManager.Instance.GameData.SaveFiles[0]; } catch { }
            for (int i = 0; i < SceneManager.sceneCount; i++) TimedSceneHooks(SceneManager.GetSceneAt(i));
            var bert = UnityEngine.Object.FindObjectOfType<CH4BertrumController>();
            var player = GameManager.Instance.Player;
            if (bert == null) { Log("no Bertrum"); Log("== done"); yield return Wait(1f); Application.Quit(); yield break; }
            Log($"player at {V(((Component)player).transform.position)}, Bertrum at {V(((Component)bert).transform.position)}, tape at {(bert.m_AudioLog != null ? V(((Component)bert.m_AudioLog).transform.position) : "none")}");
            try
            {
                var tape = ((Component)bert.m_AudioLog).transform.position;
                TeleportPlayer(player, tape + (((Component)bert).transform.position - tape).normalized * 0f + Vector3.up * 0.2f);
            }
            catch (Exception e) { Log("move failed " + e.Message); }
            yield return Wait(2f);
            try { if (!bert.m_AudioLog.m_Active) { bert.Activate(); Log("Bertrum activated (as on entering his room)"); } } catch (Exception e) { Log("activate failed " + e.Message); }
            yield return Wait(1f);
            try { bert.m_AudioLog.Interact(); Log("tape played"); } catch (Exception e) { Log("tape failed " + e.Message); }
            float until = Time.realtimeSinceStartup + 180f;
            while (Time.realtimeSinceStartup < until && !bert.m_IsActive) yield return Wait(1f);
            Log($"fight running={bert.m_IsActive} after {180f - (until - Time.realtimeSinceStartup):F0}s");
            yield return Wait(8f);

            VRConfig.VRPerformance.Value = !DevFlag("perfoff");
            try { VRPostEffects.Apply(); } catch (Exception e) { Log("VR optimizations failed " + e.Message); }
            for (int i = 0; i < SceneManager.sceneCount; i++) try { VRPerformance.OnSceneLoaded(SceneManager.GetSceneAt(i)); } catch { }
            for (int i = 0; i < 30; i++) { try { VRPerformance.Update(); VRPostEffects.Update(); } catch { } yield return null; }

            // What is near: lights (and their shadows), renderers, particles.
            var at = ((Component)bert).transform.position;
            float near = 40f * VRRig.WorldScale;
            int nLights = 0, nShadow = 0, nRend = 0, nSkinned = 0, nPart = 0;
            var lightTypes = new Dictionary<string, int>();
            foreach (var l in UnityEngine.Object.FindObjectsOfType<Light>())
            {
                if (!l.enabled || !l.gameObject.activeInHierarchy || (l.transform.position - at).magnitude > near) continue;
                nLights++; if (l.shadows != LightShadows.None) nShadow++;
                string k = $"{l.type}/{l.renderMode}/{(l.shadows != LightShadows.None ? "shadow" : "noshadow")}/r{l.range:F0}/{(l.bakingOutput.isBaked ? "baked" : "realtime")}";
                lightTypes[k] = lightTypes.TryGetValue(k, out var c0) ? c0 + 1 : 1;
            }
            foreach (var r in UnityEngine.Object.FindObjectsOfType<Renderer>())
            {
                if (!r.enabled || !r.gameObject.activeInHierarchy || (r.bounds.center - at).magnitude > near) continue;
                nRend++; if (r.TryCast<SkinnedMeshRenderer>() != null) nSkinned++; if (r.TryCast<ParticleSystemRenderer>() != null) nPart++;
            }
            Log($"near Bertrum ({near:F0} units): {nLights} lights ({nShadow} with shadows), {nRend} renderers ({nSkinned} skinned, {nPart} particle)");
            foreach (var kv in lightTypes) Log($"   lights {kv.Key}: {kv.Value}");
            Log($"quality: pixel lights {QualitySettings.pixelLightCount}, shadows {QualitySettings.shadows} {QualitySettings.shadowResolution} distance {QualitySettings.shadowDistance} cascades {QualitySettings.shadowCascades}");

            // CPU: the game's frame with nothing drawn.
            var cam = GameManager.Instance.GameCamera.Camera;
            var effectsCam = GameManager.Instance.GameCamera.WeaponCamera;
            cam.enabled = false; if (effectsCam != null) effectsCam.enabled = false;
            {
                double tot = 0, worst = 0; int n = 0;
                for (int f = 0; f < 150; f++) { yield return null; if (f < 10) continue; double d = Time.unscaledDeltaTime * 1000.0; tot += d; n++; if (d > worst) worst = d; }
                Log($"CPU frame, nothing drawn, fight running={bert.m_IsActive}: {tot / n:F2} ms (worst {worst:F1})");
            }

            const int size = 2692;
            var left = new RenderTexture(size, size, 24, RenderTextureFormat.ARGB32); left.Create();
            var right = new RenderTexture(size, size, 24, RenderTextureFormat.ARGB32); right.Create();
            var probe = new Texture2D(1, 1, TextureFormat.RGBA32, false);
            var proj = EyeProjection(-1.35f, 1.25f, -1.4f, 1.4f, cam.nearClipPlane, cam.farClipPlane);
            var ct = cam.transform;
            double ms = 0;
            IEnumerator Time2(float yaw, int frames)
            {
                double total = 0; int n = 0;
                for (int f = 0; f < frames; f++)
                {
                    var head = ct.position;
                    var rot = Quaternion.Euler(0f, yaw, 0f);
                    var was = RenderTexture.active; RenderTexture.active = right; probe.ReadPixels(new Rect(0, 0, 1, 1), 0, 0, false); RenderTexture.active = was;
                    var sw = System.Diagnostics.Stopwatch.StartNew();
                    foreach (var (eye, rt) in new[] { (-0.032f, left), (0.032f, right) })
                    {
                        ct.rotation = rot;
                        var p0 = ct.position; ct.position = head + rot * Vector3.right * eye * 3.05f;
                        cam.projectionMatrix = proj; cam.targetTexture = rt; cam.Render(); cam.targetTexture = null;
                        if (effectsCam != null)
                        {
                            int mask = effectsCam.cullingMask; effectsCam.cullingMask = 0;
                            effectsCam.projectionMatrix = proj; effectsCam.targetTexture = rt; effectsCam.Render(); effectsCam.targetTexture = null; effectsCam.cullingMask = mask;
                        }
                        ct.position = p0;
                    }
                    was = RenderTexture.active; RenderTexture.active = right; probe.ReadPixels(new Rect(0, 0, 1, 1), 0, 0, false); RenderTexture.active = was;
                    if (f >= 2) { total += sw.Elapsed.TotalMilliseconds; n++; }
                    yield return null;
                }
                ms = n > 0 ? total / n : 0;
            }
            float baseYaw = ct.eulerAngles.y, worstYaw = baseYaw; double worstMs = 0;
            IEnumerator Sweep(string label)
            {
                worstMs = 0;
                var sb = new StringBuilder(label + ":");
                for (int k = 0; k < 8; k++)
                {
                    yield return Time2(baseYaw + k * 45f, 10);
                    sb.Append($" {k * 45}:{ms:F1}");
                    if (ms > worstMs) { worstMs = ms; worstYaw = baseYaw + k * 45f; }
                }
                Log(sb + $"  worst {worstMs:F2} ms");
            }
            yield return Sweep("both eyes, as is");
            float lookYaw = worstYaw;

            // What each piece costs, at the worst view: on and off in turn, four times each, so drift cancels out.
            IEnumerator AB(string what, Action off, Action on)
            {
                double tOn = 0, tOff = 0;
                for (int r = 0; r < 4; r++)
                {
                    yield return Time2(lookYaw, 6); tOn += ms;
                    try { off(); } catch (Exception e) { Log($"   {what} failed: {e.Message}"); yield break; }
                    yield return Time2(lookYaw, 6); tOff += ms;
                    try { on(); } catch { }
                }
                Log($"   {what}: on {tOn / 4:F2} ms, off {tOff / 4:F2} ms, saves {(tOn - tOff) / 4:F2}");
            }
            var ppMain = cam.GetComponent<UnityEngine.PostProcessing.PostProcessingBehaviour>();
            var ppFx = effectsCam != null ? effectsCam.GetComponent<UnityEngine.PostProcessing.PostProcessingBehaviour>() : null;
            foreach (var (name, pb) in new[] { ("main", ppMain), ("weapon camera", ppFx) })
            {
                var prof = pb != null ? pb.profile : null;
                if (prof == null) { Log($"{name} post: none"); continue; }
                Log($"{name} post (enabled {pb.enabled}, same profile as main {(ppMain != null && ppMain.profile != null && ppMain.profile.Pointer == prof.Pointer)}): AO={prof.ambientOcclusion.enabled} SSR={prof.screenSpaceReflection.enabled} DOF={prof.depthOfField.enabled} motionBlur={prof.motionBlur.enabled} eyeAdapt={prof.eyeAdaptation.enabled} bloom={prof.bloom.enabled} grading={prof.colorGrading.enabled} lut={prof.userLut.enabled} chroma={prof.chromaticAberration.enabled} grain={prof.grain.enabled} vignette={prof.vignette.enabled} dither={prof.dithering.enabled} fog={prof.fog.enabled} AA={prof.antialiasing.enabled} {prof.antialiasing.settings.method}");
            }
            if (!DevFlag("bertonly")) {
            if (ppMain != null) yield return AB("main post-processing", () => ppMain.enabled = false, () => ppMain.enabled = true);
            if (ppFx != null) yield return AB("weapon camera post-processing", () => ppFx.enabled = false, () => ppFx.enabled = true);
            var prof2 = ppMain != null ? ppMain.profile : null;
            if (prof2 != null)
            {
                if (prof2.bloom.enabled) yield return AB("bloom", () => prof2.bloom.enabled = false, () => prof2.bloom.enabled = true);
                if (prof2.eyeAdaptation.enabled) yield return AB("eye adaptation", () => prof2.eyeAdaptation.enabled = false, () => prof2.eyeAdaptation.enabled = true);
                if (prof2.colorGrading.enabled) yield return AB("colour grading", () => prof2.colorGrading.enabled = false, () => prof2.colorGrading.enabled = true);
                if (prof2.vignette.enabled) yield return AB("vignette", () => prof2.vignette.enabled = false, () => prof2.vignette.enabled = true);
                if (prof2.grain.enabled) yield return AB("grain", () => prof2.grain.enabled = false, () => prof2.grain.enabled = true);
                if (prof2.antialiasing.enabled) yield return AB("antialiasing", () => prof2.antialiasing.enabled = false, () => prof2.antialiasing.enabled = true);
                if (prof2.fog.enabled) yield return AB("post fog", () => prof2.fog.enabled = false, () => prof2.fog.enabled = true);
                if (prof2.screenSpaceReflection.enabled) yield return AB("SSR", () => prof2.screenSpaceReflection.enabled = false, () => prof2.screenSpaceReflection.enabled = true);
            }
            var bright = cam.GetComponent<BrightnessImageEffect>();
            if (bright != null && bright.enabled) yield return AB("brightness effect", () => bright.enabled = false, () => bright.enabled = true);
            var vision = cam.GetComponent<VisionEffectController>();
            if (vision != null && vision.enabled) yield return AB("vision effect", () => vision.enabled = false, () => vision.enabled = true);
            var flare = cam.GetComponent<FlareLayer>();
            if (flare != null && flare.enabled) yield return AB("flare layer", () => flare.enabled = false, () => flare.enabled = true);
            var skinned = UnityEngine.Object.FindObjectsOfType<SkinnedMeshRenderer>().Where(r => r.enabled).ToList();
            yield return AB($"skinned meshes ({skinned.Count})", () => { foreach (var r in skinned) r.enabled = false; }, () => { foreach (var r in skinned) r.enabled = true; });
            var parts = UnityEngine.Object.FindObjectsOfType<ParticleSystemRenderer>().Where(r => r.enabled).ToList();
            yield return AB($"particles ({parts.Count})", () => { foreach (var r in parts) r.enabled = false; }, () => { foreach (var r in parts) r.enabled = true; });
            int pix = QualitySettings.pixelLightCount;
            yield return AB($"pixel lights {pix} -> 2", () => QualitySettings.pixelLightCount = 2, () => QualitySettings.pixelLightCount = pix);
            var bertRends = ((Component)bert).GetComponentsInChildren<Renderer>().Where(r => r.enabled).ToList();
            yield return AB($"Bertrum himself ({bertRends.Count} renderers)", () => { foreach (var r in bertRends) r.enabled = false; }, () => { foreach (var r in bertRends) r.enabled = true; });
            }
            // Bertrum's parts: which keep still relative to him over a few seconds of the fight, and their materials.
            {
                var root = ((Component)bert).transform;
                var rs = root.GetComponentsInChildren<MeshRenderer>(true).ToList();
                var first = rs.Select(r => root.worldToLocalMatrix * r.transform.localToWorldMatrix).ToList();
                var on0 = rs.Select(r => r.enabled && r.gameObject.activeInHierarchy).ToList();
                for (int f = 0; f < 600; f++) yield return null;
                int still = 0, moved = 0, toggled = 0; var mats = new HashSet<IntPtr>(); var stillMats = new HashSet<IntPtr>(); int slots = 0;
                var movers = new Dictionary<string, int>();
                for (int i = 0; i < rs.Count; i++)
                {
                    var r = rs[i]; if (r == null) { toggled++; continue; } var m = root.worldToLocalMatrix * r.transform.localToWorldMatrix;
                    bool same = true; for (int k = 0; k < 16; k++) if (Mathf.Abs(m[k] - first[i][k]) > 1e-3f) same = false;
                    if ((r.enabled && r.gameObject.activeInHierarchy) != on0[i]) toggled++;
                    foreach (var mt in r.sharedMaterials) if (mt != null) { mats.Add(mt.Pointer); slots++; if (same) stillMats.Add(mt.Pointer); }
                    if (same) still++; else { moved++; string k2 = r.transform.parent != null ? r.transform.parent.name : "-"; movers[k2] = movers.TryGetValue(k2, out var c2) ? c2 + 1 : 1; }
                }
                Log($"Bertrum's mesh parts: {rs.Count} ({slots} material slots, {mats.Count} materials); still relative to him {still} ({stillMats.Count} materials), moved {moved}, switched on/off {toggled}; static {rs.Count(r => r != null && r.isPartOfStaticBatch)}");
                rs = rs.Where(r => r != null).ToList();
                var dis = rs.Where(r => r.sharedMaterials.Any(m => m != null && m.shader != null && m.shader.name.Contains("Dissolve"))).Count();
                var ex = rs.Take(6).Select(r => r.name + "/" + (r.sharedMaterial != null ? r.sharedMaterial.name : "-"));
                Log($"   with the dissolve shader {dis}; e.g. " + string.Join(", ", ex));
                Log("   moving parts under: " + string.Join(", ", movers.OrderByDescending(kv => kv.Value).Take(12).Select(kv => $"{kv.Key} {kv.Value}")));
            }
            if (DevFlag("bertonly"))
            {
                var pm = cam.GetComponent<UnityEngine.PostProcessing.PostProcessingBehaviour>();
                var pr = pm != null ? pm.profile : null;
                if (pr != null && pr.bloom.enabled) yield return AB("main camera's bloom (the colour camera's stays)", () => pr.bloom.enabled = false, () => pr.bloom.enabled = true);
                var dissolve = UnityEngine.Object.FindObjectsOfType<Renderer>().Where(r => r.enabled && r.sharedMaterials.Any(m => m != null && m.shader != null && m.shader.name.Contains("Dissolve"))).ToList();
                yield return AB($"dissolve-shader renderers ({dissolve.Count}: {string.Join(", ", dissolve.Take(4).Select(r => r.name))})", () => { foreach (var r in dissolve) r.enabled = false; }, () => { foreach (var r in dissolve) r.enabled = true; });
            }
            if (DevFlag("bertonly"))
            {
                var pm2 = cam.GetComponent<UnityEngine.PostProcessing.PostProcessingBehaviour>();
                bool BloomNow() { try { return pm2 != null && pm2.profile != null && pm2.profile.bloom.enabled; } catch { return false; } }
                bool keepExtra = VRConfig.VRExtraOptimized.Value;
                VRConfig.VRExtraOptimized.Value = true; VRConfig.VRPerformance.Value = true;
                yield return Wait(0.6f); VRSceneOptimizations.Update();
                Log($"single bloom, setting on (extra): main bloom now {BloomNow()} (want False); {VRSceneOptimizations.DebugState()}");
                VRConfig.VRPerformance.Value = false;
                yield return Wait(0.6f); VRSceneOptimizations.Update();
                Log($"single bloom, setting off: main bloom now {BloomNow()} (want True)");
                VRConfig.VRExtraOptimized.Value = keepExtra; VRConfig.VRPerformance.Value = true;
            }
            // What is on screen at the worst view.
            {
                cam.enabled = false;
                yield return Time2(lookYaw, 3);
                int seen = 0, slotsSeen = 0, statik = 0; var byShader = new Dictionary<string, int>();
                foreach (var r in UnityEngine.Object.FindObjectsOfType<Renderer>())
                {
                    if (!r.isVisible) continue;
                    seen++; if (r.isPartOfStaticBatch) statik++;
                    foreach (var m in r.sharedMaterials) { if (m == null) continue; slotsSeen++; string k = m.shader != null ? m.shader.name : "?"; byShader[k] = byShader.TryGetValue(k, out var c1) ? c1 + 1 : 1; }
                }
                Log($"seen at the worst angle: {seen} renderers ({statik} static-batched), {slotsSeen} material slots; rendering path {cam.actualRenderingPath}; by shader: " + string.Join(", ", byShader.OrderByDescending(kv => kv.Value).Take(8).Select(kv => $"{kv.Key} {kv.Value}")));
            }
            cam.enabled = true; if (effectsCam != null) effectsCam.enabled = true;
            Log("== done");
            yield return Wait(1f);
            Application.Quit();
        }

        private static IEnumerator Round219()
        {
            Application.runInBackground = true;
            try { Log("hand fit: " + BendyVR.VR.HandFit.DebugPlace() + "; VR open=" + VRSystem.Active + " openxr=" + VRSystem.OpenXR); } catch (Exception e) { Log("hand fit failed " + e); }
            yield return LoadTestChapter("CH3");
            yield return Wait(6f);
            var player = GameManager.Instance.Player;
            try
            {
                VRChapter3.OnSceneLoaded();
                foreach (var c in Resources.FindObjectsOfTypeAll<CH3SafehouseController>())
                    if (((Component)c).gameObject.scene.IsValid() && c.m_EmptyPot != null)
                        Log($"empty pot: active={c.m_EmptyPot.Active} touch: {VRTouchables.DebugTouch(c.m_EmptyPot)}; trigger still works={!BendyVR.Patches.InteractionSource.IsPhysical(c.m_EmptyPot)}");
            }
            catch (Exception e) { Log("pot failed " + e); }

            try
            {
                VRChapter3Tasks.OnSceneLoaded(SceneManager.GetSceneByName("CH3"));
                CH3Dropbox box = null;
                foreach (var b in Resources.FindObjectsOfTypeAll<CH3Dropbox>()) if (((Component)b).gameObject.scene.IsValid()) box = b;
                if (box != null)
                {
                    box.SetActive(true);
                    var c = ((Component)box).GetComponent<Collider>();
                    var at = c != null ? c.bounds.center : ((Component)box).transform.position;
                    float ws = VRRig.WorldScale;
                    var drawn = VRChapter3Tasks.ThrowArea(box);
                    Log($"dropbox volume {(c != null ? Box(c.bounds) : "none")}, drawn box {Box(drawn)}, ws {ws:F2}");
                    at = drawn.center;
                    bool miss = VRChapter3Tasks.ThrownInto(at + Vector3.right * 3f * ws, at + Vector3.right * 2f * ws);
                    int took = 0;
                    box.add_OnInteracted(Il2CppInterop.Runtime.DelegateSupport.ConvertDelegate<Il2CppSystem.EventHandler>(
                        new Action<Il2CppSystem.Object, Il2CppSystem.EventArgs>((o, e) => { took++; })));
                    // A fast throw: from one side of the box to the other in a single frame.
                    bool hit = VRChapter3Tasks.ThrownInto(at - Vector3.right * 1.2f * ws, at + Vector3.right * 1.2f * ws);
                    Log($"dropbox: a throw past it went in={miss}; a throw through it went in={hit}, box took it {took}x");
                }
                else Log("no dropbox");
            }
            catch (Exception e) { Log("dropbox failed " + e); }

            try
            {
                int n = 0;
                foreach (var st in Resources.FindObjectsOfTypeAll<LittleMiracleStationController>())
                {
                    if (!((Component)st).gameObject.scene.IsValid() || st.m_HidePosition == null) continue;
                    VRClosets.Register(st);
                    var hide = st.m_HidePosition.position;
                    // Other floors straight above and below the spot.
                    var floors = new List<string>();
                    foreach (var h in Physics.RaycastAll(hide + Vector3.up * 200f, Vector3.down, 400f, Physics.DefaultRaycastLayers, QueryTriggerInteraction.Ignore))
                        if (Mathf.Abs(h.point.y - hide.y) > 3f) floors.Add($"{h.point.y - hide.y:F0}");
                    var at = ((Component)player).transform.position;
                    TeleportPlayer(player, hide);
                    bool inside = VRClosets.DebugInside(st);
                    TeleportPlayer(player, hide + Vector3.down * 25f);
                    bool below = VRClosets.DebugInside(st);
                    TeleportPlayer(player, hide + Vector3.up * 25f);
                    bool above = VRClosets.DebugInside(st);
                    TeleportPlayer(player, at);
                    Log($"closet {((Component)st).name} at y {hide.y:F0}: inside at the spot={inside}, 25 below={below}, 25 above={above}; other floors in its column at {string.Join(" ", floors)}");
                    if (++n >= 12) break;
                }
            }
            catch (Exception e) { Log("closets failed " + e); }
            Log("== done");
            yield return Wait(1f);
            Application.Quit();
        }

        private static IEnumerator Round218()
        {
            Application.runInBackground = true;
            yield return LoadTestChapter("CH3");
            yield return Wait(6f);
            for (int i = 0; i < SceneManager.sceneCount; i++) try { VRRegularInteractables.RegisterSceneProps(SceneManager.GetSceneAt(i)); } catch (Exception e) { Log("props failed " + e.Message); }
            // Each gear box opened as a wrench hit opens it; which of its parts moved, and how far.
            MeleeWeapon wrench = null;
            foreach (var w in Resources.FindObjectsOfTypeAll<MeleeWeapon>()) if (((Component)w).gameObject.scene.IsValid() && ((Component)w).name.Contains("Wrench")) { wrench = w; break; }
            VRChapter3Tasks.OnSceneLoaded(((Component)GameManager.Instance.Player).gameObject.scene);
            for (int i = 0; i < SceneManager.sceneCount; i++) VRChapter3Tasks.OnSceneLoaded(SceneManager.GetSceneAt(i));
            foreach (var p in new CH3GearPanel[0])
            {
                var box = ((Component)p).transform;
                var parts = new List<(Renderer r, Vector3 pos)>();
                foreach (var r in box.GetComponentsInChildren<Renderer>(true)) parts.Add((r, r.bounds.center));
                string panelPath = p.m_Panel != null ? PathOf(p.m_Panel) : "-";
                int underPanel = p.m_Panel != null ? p.m_Panel.GetComponentsInChildren<Renderer>(true).Count : 0;
                bool active = p.m_Interactable != null && p.m_Interactable.Active;
                try
                {
                    if (p.m_Interactable != null)
                    {
                        if (!p.m_Interactable.Active) p.ActivateInteraction();
                        var area = p.m_Interactable.GetComponent<Collider>();
                        var at = area != null ? area.bounds.center : ((Component)p.m_Interactable).transform.position;
                        VRChapter3Tasks.DebugWeaponAt(at, wrench);
                    }
                }
                catch (Exception e) { Log("open failed " + e.Message); }
                yield return Wait(2f);
                var moved = new List<string>();
                foreach (var (r, pos) in parts) if (r != null && (r.bounds.center - pos).magnitude > 0.05f) moved.Add($"{r.name} {(r.bounds.center - pos).magnitude:F2}");
                Log($"gear box {PathOf(box)} (empty={p.m_IsEmpty}, was offered={active}): panel {panelPath} ({underPanel} of {parts.Count} parts under it); moved: {(moved.Count == 0 ? "nothing" : string.Join(", ", moved))}");
            }
            int shown = 0;
            foreach (var t in Resources.FindObjectsOfTypeAll<Transform>())
            {
                if (!t.gameObject.scene.IsValid() || !(t.name.StartsWith("Prop_Gear") || t.name.Contains("Gearbox") || t.name.Contains("GearBox")) || t.name.StartsWith("Prop_GearPanel")) continue;
                if (shown++ >= 30) continue;
                var b = new Bounds(); bool any = false;
                foreach (var r in t.GetComponentsInChildren<Renderer>(true)) { if (!any) { b = r.bounds; any = true; } else b.Encapsulate(r.bounds); }
                var kids = new List<string>(); for (int k = 0; k < t.childCount && k < 6; k++) kids.Add(t.GetChild(k).name);
                Log($"{PathOf(t)}: prop={VRRegularInteractables.IsRegistered(t)} size {V(b.size / 3.05f)} m, children [{string.Join(", ", kids)}], parts {string.Join(" ", t.GetComponents<Component>().Select(c => c.GetIl2CppType().Name))}");
            }
            Log($"{shown} gear-named objects");
            // What a swung wrench does to each gear box: every collider in it knocked, as the held weapon knocks props.
            var boxes = new List<Transform>();
            foreach (var t in Resources.FindObjectsOfTypeAll<Transform>())
                if (t.gameObject.scene.IsValid() && t.name.StartsWith("Prop_GearPanel") && t.parent != null && t.parent.name == "Gears") boxes.Add(t);
            foreach (var box in boxes)
            {
                var gear = box.Find("Gears/Removeable_Gear") ?? box.GetComponentsInChildren<Transform>(true).FirstOrDefault(x => x.name == "Removeable_Gear");
                string gearInfo = gear == null ? "no gear" : $"gear at {PathOf(gear).Replace(PathOf(box), "")}, {gear.GetComponentsInChildren<Renderer>(true).Count} renderers under it, children [{string.Join(", ", Enumerable.Range(0, gear.childCount).Select(k => gear.GetChild(k).name))}]";
                var parts = new List<(Renderer r, Vector3 pos)>();
                foreach (var r in box.GetComponentsInChildren<Renderer>(true)) parts.Add((r, r.bounds.center));
                foreach (var c in box.GetComponentsInChildren<Collider>(true)) try { VRRegularInteractables.Knock(c, Vector3.forward * 3f); } catch { }
                yield return Wait(2f);
                var moved = new List<string>();
                foreach (var (r, pos) in parts) if (r != null && (r.bounds.center - pos).magnitude > 0.05f) moved.Add(r.name);
                Log($"knocked {PathOf(box)}: {gearInfo}; fell: {(moved.Count == 0 ? "nothing" : string.Join(", ", moved))}");
            }
            foreach (var bk in new Breakable[0])
            {
                if (!((Component)bk).gameObject.scene.IsValid()) continue;
                var pieces = new List<string>();
                if (bk.m_Pieces != null) for (int k = 0; k < bk.m_Pieces.Count && k < 8; k++) if (bk.m_Pieces[k] != null) pieces.Add(((Component)bk.m_Pieces[k]).name);
                Log($"breakable {PathOf(((Component)bk).transform)} axe only={bk.m_AxeOnly} pieces={bk.m_Pieces?.Count}: {string.Join(", ", pieces)}");
            }
            foreach (var t in Resources.FindObjectsOfTypeAll<Transform>())
                if (t.gameObject.scene.IsValid() && (t.name.StartsWith("Prop_GearPanel_Static") || t.name.StartsWith("Prop_Gear_Panel")))
                    Log($"{PathOf(t)}: {string.Join(" ", t.GetComponentsInChildren<Component>(true).Select(c => c.GetIl2CppType().Name).Distinct())}");
            foreach (var p in new CH3GearPanel[0])
            {
                var root = ((Component)p).transform;
                var top = root; while (top.parent != null && top.parent.name != "Props" && top.parent.name != "Environment") top = top.parent;
                var regs = new List<string>();
                foreach (var t in top.GetComponentsInChildren<Transform>(true))
                    if (VRRegularInteractables.IsRegistered(t)) regs.Add($"{t.name}(layer {t.gameObject.layer}, body {(t.GetComponent<Rigidbody>() != null)})");
                for (var t = root.parent; t != null; t = t.parent)
                    if (VRRegularInteractables.IsRegistered(t)) regs.Add("parent " + t.name);
                Log($"gear box {PathOf(root)} ID {p.ID} panel={(p.m_Panel != null ? p.m_Panel.name : "-")} top={top.name}: registered as props: {(regs.Count == 0 ? "none" : string.Join(", ", regs))}");
            }
            Log("== done");
            yield return Wait(1f);
            Application.Quit();
        }

        /// <summary>
        /// Round 217: chapter 3's level 9 (Floor_03), measured as the headset draws it (two 2692x2692 eyes, the game camera
        /// then its screen-effects camera, no MSAA), with VR Optimizations on, and one change at a time.
        /// </summary>
        private static IEnumerator Round217()
        {
            Application.runInBackground = true;
            yield return LoadTestChapter("CH3");
            yield return Wait(6f);
            Transform floor = null;
            foreach (var t in Resources.FindObjectsOfTypeAll<Transform>())
                if (t.name == "Floor_03" && t.gameObject.scene.IsValid() && t.parent != null && t.parent.name == "Floors") { floor = t; break; }
            if (floor == null) { Log("no Floor_03"); Log("== done"); yield return Wait(1f); Application.Quit(); yield break; }
            var sb = new StringBuilder("Floor_03 sections:");
            for (int i = 0; i < floor.childCount; i++) sb.Append($" {floor.GetChild(i).name}({(floor.GetChild(i).gameObject.activeInHierarchy ? "on" : "off")})");
            Log(sb.ToString());
            // Somewhere to stand: a cheat or start point on this floor, else above the middle of its floors.
            Vector3 at = Vector3.zero; string where = null;
            foreach (var c in Resources.FindObjectsOfTypeAll<BaseController>())
            {
                try
                {
                    if (!((Component)c).transform.IsChildOf(floor)) continue;
                    var f = c.GetIl2CppType().GetField("m_CheatPoint", Il2CppSystem.Reflection.BindingFlags.Instance | Il2CppSystem.Reflection.BindingFlags.NonPublic | Il2CppSystem.Reflection.BindingFlags.Public);
                    var v = f != null ? f.GetValue(c) : null;
                    var tp = v != null ? v.TryCast<Transform>() : null;
                    if (tp != null) { at = tp.position; where = $"{((Component)c).name}'s cheat point"; break; }
                }
                catch { }
            }
            if (where == null)
            {
                var b = new Bounds(); bool any = false;
                foreach (var r in floor.GetComponentsInChildren<Renderer>()) { if (!any) { b = r.bounds; any = true; } else b.Encapsulate(r.bounds); }
                if (Physics.Raycast(b.center + Vector3.up * b.extents.y, Vector3.down, out var hit, b.size.y * 2f)) at = hit.point + Vector3.up * 0.5f; else at = b.center;
                where = "the middle of the floor";
            }
            Log($"standing at {V(at)} ({where})");
            var player = GameManager.Instance.Player;
            TeleportPlayer(player, at);
            for (int i = 0; i < floor.childCount; i++) floor.GetChild(i).gameObject.SetActive(true); // the whole floor, as when you walk it
            yield return Wait(4f);

            VRConfig.VRPerformance.Value = true;
            try { VRPostEffects.Apply(); } catch (Exception e) { Log("VR optimizations failed " + e.Message); }
            for (int i = 0; i < SceneManager.sceneCount; i++) try { VRPerformance.OnSceneLoaded(SceneManager.GetSceneAt(i)); } catch { }
            for (int i = 0; i < 30; i++) { try { VRPerformance.Update(); VRPostEffects.Update(); } catch { } yield return null; }

            var cam = GameManager.Instance.GameCamera.Camera;
            var effectsCam = GameManager.Instance.GameCamera.WeaponCamera;
            cam.enabled = false; if (effectsCam != null) effectsCam.enabled = false;
            int renderers = 0, skinned = 0, lights = 0, shadowLights = 0, probes = 0, particles = 0;
            foreach (var r in UnityEngine.Object.FindObjectsOfType<Renderer>()) { if (!r.enabled) continue; renderers++; if (r.TryCast<SkinnedMeshRenderer>() != null) skinned++; if (r.TryCast<ParticleSystemRenderer>() != null) particles++; }
            foreach (var l in UnityEngine.Object.FindObjectsOfType<Light>()) { if (!l.enabled) continue; lights++; if (l.shadows != LightShadows.None) shadowLights++; }
            foreach (var rp in UnityEngine.Object.FindObjectsOfType<ReflectionProbe>()) if (rp.enabled && rp.mode == UnityEngine.Rendering.ReflectionProbeMode.Realtime) probes++;
            Log($"scene: {renderers} renderers ({skinned} skinned, {particles} particle), {lights} lights ({shadowLights} with shadows), {probes} realtime reflection probes; quality level {QualitySettings.GetQualityLevel()}, pixel lights {QualitySettings.pixelLightCount}, shadows {QualitySettings.shadows} {QualitySettings.shadowResolution} distance {QualitySettings.shadowDistance} cascades {QualitySettings.shadowCascades}, LOD bias {QualitySettings.lodBias}, far clip {cam.farClipPlane}, path {cam.actualRenderingPath}");
            var effects = new List<Behaviour>();
            foreach (var c in cam.GetComponents<Behaviour>()) if (c != null && c.enabled && c.TryCast<Camera>() == null) effects.Add(c);
            if (effectsCam != null) foreach (var c in effectsCam.GetComponents<Behaviour>()) if (c != null && c.enabled && c.TryCast<Camera>() == null) effects.Add(c);
            Log("camera effects: " + string.Join(", ", effects.Select(e => e.GetIl2CppType().Name)));
            var pp = cam.GetComponent<UnityEngine.PostProcessing.PostProcessingBehaviour>() ?? (effectsCam != null ? effectsCam.GetComponent<UnityEngine.PostProcessing.PostProcessingBehaviour>() : null);
            var prof = pp != null ? pp.profile : null;
            if (prof != null) Log($"post effects on: AO={prof.ambientOcclusion.enabled} SSR={prof.screenSpaceReflection.enabled} DOF={prof.depthOfField.enabled} motionBlur={prof.motionBlur.enabled} eyeAdapt={prof.eyeAdaptation.enabled} bloom={prof.bloom.enabled} grading={prof.colorGrading.enabled} lut={prof.userLut.enabled} chroma={prof.chromaticAberration.enabled} grain={prof.grain.enabled} vignette={prof.vignette.enabled} dither={prof.dithering.enabled} fog={prof.fog.enabled} AA={prof.antialiasing.enabled}");

            const int size = 2692;
            var left = new RenderTexture(size, size, 24, RenderTextureFormat.ARGB32); left.Create();
            var right = new RenderTexture(size, size, 24, RenderTextureFormat.ARGB32); right.Create();
            var probe = new Texture2D(1, 1, TextureFormat.RGBA32, false);
            var proj = EyeProjection(-1.35f, 1.25f, -1.4f, 1.4f, cam.nearClipPlane, cam.farClipPlane);
            var ct = cam.transform;
            var head = ct.position; var baseYaw = ct.eulerAngles.y;
            double gpuMs = 0;
            IEnumerator Time(float yaw, int frames)
            {
                double total = 0; int n = 0;
                for (int f = 0; f < frames; f++)
                {
                    var rot = Quaternion.Euler(0f, yaw, 0f);
                    var was = RenderTexture.active; RenderTexture.active = right; probe.ReadPixels(new Rect(0, 0, 1, 1), 0, 0, false); RenderTexture.active = was;
                    var sw = System.Diagnostics.Stopwatch.StartNew();
                    foreach (var (eye, rt) in new[] { (-0.032f, left), (0.032f, right) })
                    {
                        ct.SetPositionAndRotation(head + rot * Vector3.right * eye * 3.05f, rot);
                        cam.projectionMatrix = proj; cam.targetTexture = rt; cam.Render(); cam.targetTexture = null;
                        if (effectsCam != null)
                        {
                            int mask = effectsCam.cullingMask; effectsCam.cullingMask = 0;
                            effectsCam.projectionMatrix = proj; effectsCam.targetTexture = rt; effectsCam.Render(); effectsCam.targetTexture = null; effectsCam.cullingMask = mask;
                        }
                    }
                    was = RenderTexture.active; RenderTexture.active = right; probe.ReadPixels(new Rect(0, 0, 1, 1), 0, 0, false); RenderTexture.active = was;
                    if (f >= 2) { total += sw.Elapsed.TotalMilliseconds; n++; }
                    yield return null;
                }
                gpuMs = n > 0 ? total / n : 0;
            }
            float worstYaw = baseYaw; double worst = 0;
            for (int k = 0; k < 8; k++)
            {
                float yaw = baseYaw + k * 45f;
                yield return Time(yaw, 12);
                Log($"  looking {k * 45} deg round: {gpuMs:F2} ms for both eyes");
                if (gpuMs > worst) { worst = gpuMs; worstYaw = yaw; }
            }
            Log($"worst view: {worstYaw - baseYaw:F0} deg, {worst:F2} ms (100 fps needs under 10 ms in all, VR's own work included)");

            if (DevFlag("sweep"))
            {
                Log($"fog: on={RenderSettings.fog} mode={RenderSettings.fogMode} density={RenderSettings.fogDensity} start={RenderSettings.fogStartDistance} end={RenderSettings.fogEndDistance} colour={RenderSettings.fogColor}; occlusion culling={cam.useOcclusionCulling}");
                if (prof != null && prof.fog.enabled) Log($"post fog: exclude skybox={prof.fog.settings.excludeSkybox}");
                foreach (var sc in UnityEngine.Object.FindObjectsOfType<SimpleCull>()) Log($"SimpleCull on {sc.name}: override={sc.overrideCullingDistance} distance={sc.cullingDistance}");
                // CPU to issue both eyes (no waiting), then the whole thing with the GPU.
                double cpu = 0; int cn = 0;
                for (int f = 0; f < 20; f++)
                {
                    var rot = Quaternion.Euler(0f, worstYaw, 0f);
                    var sw = System.Diagnostics.Stopwatch.StartNew();
                    foreach (var (eye, rt) in new[] { (-0.032f, left), (0.032f, right) })
                    {
                        ct.SetPositionAndRotation(head + rot * Vector3.right * eye * 3.05f, rot);
                        cam.projectionMatrix = proj; cam.targetTexture = rt; cam.Render(); cam.targetTexture = null;
                        if (effectsCam != null) { int mask = effectsCam.cullingMask; effectsCam.cullingMask = 0; effectsCam.projectionMatrix = proj; effectsCam.targetTexture = rt; effectsCam.Render(); effectsCam.targetTexture = null; effectsCam.cullingMask = mask; }
                    }
                    if (f >= 4) { cpu += sw.Elapsed.TotalMilliseconds; cn++; }
                    yield return null;
                }
                yield return Time(worstYaw, 24);
                Log($"worst view: CPU {cpu / cn:F2} ms to issue both eyes; {gpuMs:F2} ms with the GPU done ({VRPostEffects.DebugFogClip})");
                if (DevFlag("onlyfog")) { left.Release(); right.Release(); Log("== done"); yield return Wait(1f); Application.Quit(); yield break; }
                var farAt = cam.farClipPlane;
                foreach (var far in new[] { 215f, 160f, 120f, 90f, 70f })
                {
                    cam.farClipPlane = far;
                    yield return Time(worstYaw, 24);
                    Log($"  far clip {far}: {gpuMs:F2} ms");
                }
                cam.farClipPlane = farAt;
                var culls = new List<SimpleCull>(UnityEngine.Object.FindObjectsOfType<SimpleCull>());
                var dists = culls.Select(c => (c.overrideCullingDistance, c.cullingDistance)).ToList();
                foreach (var d in new[] { 60f, 40f })
                {
                    foreach (var c in culls) { c.overrideCullingDistance = true; c.cullingDistance = d; }
                    for (int k = 0; k < 10; k++) yield return null;
                    yield return Time(worstYaw, 24);
                    Log($"  SimpleCull distance {d}: {gpuMs:F2} ms");
                }
                for (int i = 0; i < culls.Count; i++) { culls[i].overrideCullingDistance = dists[i].Item1; culls[i].cullingDistance = dists[i].Item2; }
                var lod = QualitySettings.lodBias;
                QualitySettings.lodBias = lod * 0.75f;
                yield return Time(worstYaw, 24);
                Log($"  LOD bias x0.75: {gpuMs:F2} ms");
                QualitySettings.lodBias = lod;
                left.Release(); right.Release();
                Log("== done");
                yield return Wait(1f);
                Application.Quit();
                yield break;
            }

            IEnumerator Try(string what, Action on, Action off)
            {
                try { on(); } catch (Exception e) { Log($"  {what}: could not set ({e.Message})"); yield break; }
                yield return Time(worstYaw, 24);
                double with = gpuMs;
                try { off(); } catch { }
                yield return Time(worstYaw, 24);
                Log($"  {what}: {with:F2} ms (as it is: {gpuMs:F2}) -> saves {gpuMs - with:F2}");
            }
            var shadowsWas = QualitySettings.shadows; var distWas = QualitySettings.shadowDistance; var resWas = QualitySettings.shadowResolution;
            var cascWas = QualitySettings.shadowCascades; var pixWas = QualitySettings.pixelLightCount; var lodWas = QualitySettings.lodBias; var farWas = cam.farClipPlane;
            yield return Try("shadows off", () => QualitySettings.shadows = ShadowQuality.Disable, () => QualitySettings.shadows = shadowsWas);
            yield return Try("hard shadows only", () => QualitySettings.shadows = ShadowQuality.HardOnly, () => QualitySettings.shadows = shadowsWas);
            yield return Try("shadow distance halved", () => QualitySettings.shadowDistance = distWas * 0.5f, () => QualitySettings.shadowDistance = distWas);
            yield return Try("shadow resolution one step lower", () => QualitySettings.shadowResolution = (ShadowResolution)Mathf.Max(0, (int)resWas - 1), () => QualitySettings.shadowResolution = resWas);
            yield return Try("one shadow cascade", () => QualitySettings.shadowCascades = 1, () => QualitySettings.shadowCascades = cascWas);
            yield return Try("pixel lights 2", () => QualitySettings.pixelLightCount = 2, () => QualitySettings.pixelLightCount = pixWas);
            yield return Try("LOD bias halved", () => QualitySettings.lodBias = lodWas * 0.5f, () => QualitySettings.lodBias = lodWas);
            yield return Try("far clip halved", () => cam.farClipPlane = farWas * 0.5f, () => cam.farClipPlane = farWas);
            var shadowed = new List<(Light, LightShadows)>();
            foreach (var l in UnityEngine.Object.FindObjectsOfType<Light>()) if (l.enabled && l.shadows != LightShadows.None) shadowed.Add((l, l.shadows));
            yield return Try($"all {shadowed.Count} lights' shadows hard", () => { foreach (var (l, _) in shadowed) l.shadows = LightShadows.Hard; }, () => { foreach (var (l, sh) in shadowed) l.shadows = sh; });
            if (prof != null)
            {
                if (prof.bloom.enabled) yield return Try("bloom off (look changes a lot)", () => prof.bloom.enabled = false, () => prof.bloom.enabled = true);
                if (prof.colorGrading.enabled) yield return Try("colour grading off", () => prof.colorGrading.enabled = false, () => prof.colorGrading.enabled = true);
                if (prof.eyeAdaptation.enabled) yield return Try("eye adaptation off", () => prof.eyeAdaptation.enabled = false, () => prof.eyeAdaptation.enabled = true);
                if (prof.vignette.enabled) yield return Try("vignette off", () => prof.vignette.enabled = false, () => prof.vignette.enabled = true);
                if (prof.grain.enabled) yield return Try("grain off", () => prof.grain.enabled = false, () => prof.grain.enabled = true);
                if (prof.dithering.enabled) yield return Try("dithering off", () => prof.dithering.enabled = false, () => prof.dithering.enabled = true);
                if (prof.screenSpaceReflection.enabled) yield return Try("screen-space reflections off", () => prof.screenSpaceReflection.enabled = false, () => prof.screenSpaceReflection.enabled = true);
                if (prof.antialiasing.enabled) yield return Try("post anti-aliasing off", () => prof.antialiasing.enabled = false, () => prof.antialiasing.enabled = true);
                if (prof.fog.enabled) yield return Try("post fog off", () => prof.fog.enabled = false, () => prof.fog.enabled = true);
            }
            foreach (var e in effects)
            {
                if (e.TryCast<UnityEngine.PostProcessing.PostProcessingBehaviour>() != null) continue;
                var eff = e;
                yield return Try($"{eff.GetIl2CppType().Name} off", () => eff.enabled = false, () => eff.enabled = true);
            }
            int particlesOn = 0; var parts = new List<ParticleSystemRenderer>();
            foreach (var r in UnityEngine.Object.FindObjectsOfType<ParticleSystemRenderer>()) if (r.enabled) { parts.Add(r); particlesOn++; }
            yield return Try($"all {particlesOn} particle systems hidden", () => { foreach (var r in parts) r.enabled = false; }, () => { foreach (var r in parts) r.enabled = true; });
            left.Release(); right.Release();
            Log("== done");
            yield return Wait(1f);
            Application.Quit();
        }

        /// <summary>Round 216: the hand drawn with its own shader and with the game's UI shader, from three sides.</summary>
        private static IEnumerator Round216()
        {
            Application.runInBackground = true;
            yield return Wait(30f);
            GameObject right = null;
            try
            {
                if (!VRCustomHand.TryBuild(out right, out _)) { Log("hands did not build"); }
            }
            catch (Exception e) { Log("build failed " + e); }
            if (right == null) { Log("== done"); yield return Wait(1f); Application.Quit(); yield break; }
            var hand = UnityEngine.Object.Instantiate(right);
            hand.transform.SetParent(null, false);
            hand.SetActive(true);
            const int layer = 3;
            foreach (var t in hand.GetComponentsInChildren<Transform>(true)) t.gameObject.layer = layer;
            hand.transform.position = new Vector3(0f, -5000f, 0f);
            yield return null;
            var smr = hand.GetComponentInChildren<SkinnedMeshRenderer>();
            Log($"hand: renderer={(smr != null)} shader={(smr != null ? smr.sharedMaterial.shader.name : "-")} supported={(smr != null && smr.sharedMaterial.shader.isSupported)}");
            if (smr == null) { Log("== done"); yield return Wait(1f); Application.Quit(); yield break; }
            smr.updateWhenOffscreen = true;
            var camGo = new GameObject("BendyVR_HandTestCam");
            var cam = camGo.AddComponent<Camera>();
            cam.enabled = false;
            cam.cullingMask = 1 << layer;
            cam.clearFlags = CameraClearFlags.SolidColor;
            cam.backgroundColor = new Color(0.25f, 0.25f, 0.3f, 1f);
            cam.nearClipPlane = 0.01f; cam.farClipPlane = 50f; cam.fieldOfView = 40f;
            var rt = new RenderTexture(640, 640, 24, RenderTextureFormat.ARGB32);
            cam.targetTexture = rt;
            var mat = smr.sharedMaterial;
            var own = mat.shader;
            var ui = Shader.Find("UI/Default");
            var b = smr.bounds;
            float size = Mathf.Max(0.05f, b.extents.magnitude);
            var dirs = new[] { ("back", Vector3.forward), ("side", Vector3.right), ("palm", Vector3.back) };
            foreach (var (shaderName, shader) in new[] { ("own", own), ("ui", ui) })
            {
                mat.shader = shader;
                mat.SetInt("unity_GUIZTestMode", 4);
                if (mat.HasProperty("_ZTest")) mat.SetFloat("_ZTest", 4f);
                foreach (var (name, d) in dirs)
                {
                    camGo.transform.position = b.center - d * size * 3f;
                    camGo.transform.rotation = Quaternion.LookRotation(d);
                    cam.Render();
                    SaveRt(rt, $"hand_{shaderName}_{name}");
                }
            }
            mat.shader = own;
            Log("== done");
            yield return Wait(1f);
            Application.Quit();
        }

        /// <summary>Round 215: trash cans solid to things you pick up again, and the shaders the game has loaded.</summary>
        private static IEnumerator Round215()
        {
            Application.runInBackground = true;
            yield return LoadTestChapter("CH3");
            yield return Wait(6f);
            int made = 0;
            for (int i = 0; i < SceneManager.sceneCount; i++) made += VREnemyBodies.AddTrashCans(SceneManager.GetSceneAt(i));
            Log($"trash cans given a shape things you pick up hit: {made}; props hit that layer={VRRegularInteractables.Collides(VRRegularInteractables.Layer, VREnemyBodies.BodyLayer)}, player hits it={VRRegularInteractables.Collides(8, VREnemyBodies.BodyLayer)}");
            // A ball dropped onto a trash can from above: does it land on it?
            foreach (var c in Resources.FindObjectsOfTypeAll<Collider>())
            {
                if (c == null || !c.gameObject.scene.IsValid() || c.gameObject.layer != 18 || !c.name.StartsWith("TrashCan") || !c.gameObject.activeInHierarchy) continue;
                var top = c.bounds.center + Vector3.up * (c.bounds.extents.y + 2f);
                var ball = new GameObject("BendyVR_TestBall") { layer = VRRegularInteractables.Layer };
                ball.transform.position = top;
                ball.AddComponent<SphereCollider>().radius = 0.2f;
                var body = ball.AddComponent<Rigidbody>(); body.isKinematic = true;
                Physics.SyncTransforms();
                bool lands = body.SweepTest(Vector3.down, out var hit, 6f, QueryTriggerInteraction.Ignore);
                Log($"ball over {PathOf(c.transform)}: lands on {(lands ? hit.collider.name + " (layer " + hit.collider.gameObject.layer + ")" : "nothing")}");
                UnityEngine.Object.Destroy(ball);
                break;
            }
            var names = new SortedSet<string>();
            foreach (var sh in Resources.FindObjectsOfTypeAll<Shader>()) if (sh != null) names.Add(sh.name);
            var sb = new StringBuilder($"{names.Count} shaders:");
            foreach (var n in names)
                if (n.Contains("Unlit") || n.Contains("Transparent") || n.Contains("Legacy") || n.Contains("TextMesh") || n.Contains("Standard") || n.Contains("Sprites") || n.Contains("Particles") || n.Contains("Meatly") || n.Contains("UI/") || n.Contains("Hidden/Internal")) sb.Append(" | ").Append(n);
            Log(sb.ToString());
            Log("== done");
            yield return Wait(1f);
            Application.Quit();
        }

        /// <summary>Round 214: what trash cans are made of (their colliders and layers), and the invisible-wall layer's
        /// colliders that belong to things you can see.</summary>
        private static IEnumerator Round214()
        {
            Application.runInBackground = true;
            yield return LoadTestChapter("CH3");
            yield return Wait(6f);
            SurveyTrash("CH3");
            GameManager.Instance.CurrentChapter.LoadChapter("CH4");
            yield return Wait(45f);
            UseTestSlot();
            yield return Wait(6f);
            SurveyTrash("CH4");
            Log("== done");
            yield return Wait(1f);
            Application.Quit();
        }

        private static void SurveyTrash(string chapter)
        {
            Log("== " + chapter);
            try { for (int i = 0; i < SceneManager.sceneCount; i++) VRRegularInteractables.RegisterSceneProps(SceneManager.GetSceneAt(i)); } catch { }
            try
            {
                var seen = new HashSet<IntPtr>();
                int shown = 0;
                foreach (var c in Resources.FindObjectsOfTypeAll<Collider>())
                {
                    if (c == null || !c.gameObject.scene.IsValid() || c.isTrigger) continue;
                    var t = c.transform;
                    string path = PathOf(t).ToLowerInvariant();
                    if (!(path.Contains("trash") || path.Contains("garbage") || path.Contains("bin"))) continue;
                    if (shown++ < 25)
                    {
                        var r = c.GetComponentInParent<Renderer>() ?? c.GetComponentInChildren<Renderer>();
                        Log($"  {PathOf(t)}: {c.GetIl2CppType().Name} layer {c.gameObject.layer} ({LayerMask.LayerToName(c.gameObject.layer)}) on={c.enabled && c.gameObject.activeInHierarchy} body={(c.attachedRigidbody != null ? (c.attachedRigidbody.isKinematic ? "kinematic" : "dynamic") : "none")} drawn by {(r != null ? r.name : "nothing")} prop={VRRegularInteractables.IsRegistered(t) || VRRegularInteractables.IsRegistered(t.root)}");
                    }
                }
                Log($"  {shown} trash colliders in all");
                var names = new Dictionary<string, int>();
                foreach (var c in Resources.FindObjectsOfTypeAll<Collider>())
                {
                    if (c == null || !c.gameObject.scene.IsValid() || c.isTrigger || c.gameObject.layer != 18) continue;
                    var r = c.GetComponentInParent<Renderer>() ?? c.GetComponentInChildren<Renderer>();
                    if (r == null) continue;
                    string nm = System.Text.RegularExpressions.Regex.Replace(r.name, @"[ (_]*[0-9)]+$", "");
                    names[nm] = names.TryGetValue(nm, out var k) ? k + 1 : 1;
                }
                var top = new List<KeyValuePair<string, int>>(names);
                top.Sort((a, b) => b.Value.CompareTo(a.Value));
                Log("  invisible-wall layer colliders on things you can see, by what draws them:");
                for (int i = 0; i < top.Count && i < 25; i++) Log($"    {top[i].Value} x {top[i].Key}");
            }
            catch (Exception e) { Log("survey failed " + e); }
        }

        /// <summary>Round 213: the whole axe hits, things you pick up ignore each other but not enemies, and a survey of
        /// colliders with nothing drawn (invisible walls).</summary>
        private static IEnumerator Round213()
        {
            Application.runInBackground = true;
            yield return LoadTestChapter("CH3");
            yield return Wait(6f);
            Log("== CH3");
            var names = new StringBuilder("layers:");
            for (int l = 0; l < 32; l++) { var n = LayerMask.LayerToName(l); if (!string.IsNullOrEmpty(n)) names.Append($" {l}={n}"); }
            Log(names.ToString());
            try
            {
                int on3 = 0, on6 = 0;
                foreach (var go in Resources.FindObjectsOfTypeAll<GameObject>()) if (go.scene.IsValid()) { if (go.layer == 3) on3++; if (go.layer == 6) on6++; }
                Log($"layer 3 used by {on3} objects, layer 6 (enemy stand-in bodies) by {on6}");
                foreach (var c in Resources.FindObjectsOfTypeAll<Camera>())
                    if (((Component)c).gameObject.scene.IsValid()) Log($"camera {c.name}: draws layer 7={(c.cullingMask & (1 << 7)) != 0}, layer 14={(c.cullingMask & (1 << 14)) != 0}");
                int lights = 0, skip7 = 0, skip14 = 0;
                foreach (var l in Resources.FindObjectsOfTypeAll<Light>())
                {
                    if (!((Component)l).gameObject.scene.IsValid()) continue;
                    lights++;
                    if ((l.cullingMask & (1 << 7)) == 0) skip7++;
                    if ((l.cullingMask & (1 << 14)) == 0) skip14++;
                }
                Log($"lights: {lights}, not lighting layer 7: {skip7}, not lighting layer 14: {skip14}");
            }
            catch (Exception e) { Log("layer check failed " + e.Message); }
            try
            {
                MeleeWeapon axe = null;
                foreach (var w in Resources.FindObjectsOfTypeAll<MeleeWeapon>()) if (((Component)w).gameObject.scene.IsValid() && ((Component)w).name.Contains("Axe")) { axe = w; break; }
                if (axe == null) foreach (var w in Resources.FindObjectsOfTypeAll<MeleeWeapon>()) if (((Component)w).gameObject.scene.IsValid()) { axe = w; break; }
                Log("weapon: " + (axe != null ? ((Component)axe).name : "none"));
                if (axe != null)
                {
                    var parent = new GameObject("BendyVR_ThrowTest").transform;
                    ((Component)axe).transform.SetParent(parent, false);
                    for (int part = 0; part < 6; part++) Log($"between outline points {part} and {part + 1}: {VRWeapon.DebugThrownBetween(axe, parent, part)}");
                }
            }
            catch (Exception e) { Log("axe failed " + e); }
            // Things you pick up: registered as usual, then checked against each other.
            try
            {
                for (int i = 0; i < SceneManager.sceneCount; i++) VRRegularInteractables.RegisterSceneProps(SceneManager.GetSceneAt(i));
                Log("props: " + VRRegularInteractables.DebugApart());
            }
            catch (Exception e) { Log("props failed " + e.Message); }
            // Colliders with nothing drawn on or under them, by layer, and the names that come up most.
            try
            {
                var byLayer = new Dictionary<int, int>();
                var byName = new Dictionary<string, int>();
                foreach (var c in Resources.FindObjectsOfTypeAll<Collider>())
                {
                    if (c == null || !c.gameObject.scene.IsValid() || !c.enabled || !c.gameObject.activeInHierarchy || c.isTrigger) continue;
                    if (c.GetComponentInChildren<Renderer>() != null || c.GetComponentInParent<Renderer>() != null) continue;
                    int layer = c.gameObject.layer;
                    byLayer[layer] = byLayer.TryGetValue(layer, out var k) ? k + 1 : 1;
                    string nm = System.Text.RegularExpressions.Regex.Replace(c.name, @"[ (]*[0-9)]+$", "");
                    nm = LayerMask.LayerToName(layer) + "/" + c.GetIl2CppType().Name + "/" + nm;
                    byName[nm] = byName.TryGetValue(nm, out var j) ? j + 1 : 1;
                }
                var sb = new StringBuilder("undrawn colliders by layer:");
                foreach (var kv in byLayer) sb.Append($" {kv.Key}({LayerMask.LayerToName(kv.Key)})={kv.Value}");
                Log(sb.ToString());
                var top = new List<KeyValuePair<string, int>>(byName);
                top.Sort((a, b) => b.Value.CompareTo(a.Value));
                for (int i = 0; i < top.Count && i < 30; i++) Log($"   {top[i].Value} x {top[i].Key}");
            }
            catch (Exception e) { Log("survey failed " + e.Message); }

            Log("== CH4");
            GameManager.Instance.CurrentChapter.LoadChapter("CH4");
            yield return Wait(45f);
            UseTestSlot();
            yield return Wait(6f);
            try
            {
                Log("doors: " + VRDoors.DebugEnemies());
                foreach (var ai in UnityEngine.Object.FindObjectsOfType<Ai.BaseAiController>())
                {
                    var cc = ai.m_CharacterController;
                    if (cc == null) continue;
                    int layer = ((Component)cc).gameObject.layer;
                    var standIn = ((Component)cc).transform.Find("BendyVR_EnemyBody");
                    Log($"enemy {((Component)ai).name} on layer {layer} ({LayerMask.LayerToName(layer)}): its own body stopped by props={VRRegularInteractables.Collides(layer, VRRegularInteractables.Layer)}, stand-in body={(standIn != null ? $"yes, on={standIn.GetComponent<CapsuleCollider>().enabled}" : "no")}, props hit the stand-in={VRRegularInteractables.Collides(VRRegularInteractables.Layer, VREnemyBodies.BodyLayer)}, the player hits it={VRRegularInteractables.Collides(8, VREnemyBodies.BodyLayer)}, enemies hit it={VRRegularInteractables.Collides(layer, VREnemyBodies.BodyLayer)}");
                }
            }
            catch (Exception e) { Log("enemies failed " + e.Message); }
            Log("== done");
            yield return Wait(1f);
            Application.Quit();
        }

        /// <summary>Round 212: the soup taken from the cooked pot (chapter 3), and chapter 5's handbrake on the trigger.</summary>
        private static IEnumerator Round212()
        {
            Application.runInBackground = true;
            yield return LoadTestChapter("CH3");
            yield return Wait(6f);
            foreach (var c in Resources.FindObjectsOfTypeAll<CH3SafehouseController>())
                if (((Component)c).gameObject.scene.IsValid() && c.m_FullPot != null)
                {
                    try
                    {
                        VRChapter3.OnSceneLoaded();
                        ((Component)c.m_FullPot).gameObject.SetActive(true);
                        var sound = GameManager.Instance.AudioManager.Play(c.m_SoupClip, AudioObjectType.SOUND_EFFECT, 0, false);
                        c.HandleCookOnComplete(sound, null); // the soup is ready: the game offers the pot
                    }
                    catch (Exception e) { Log("cook failed " + e.Message); }
                    yield return Wait(2f);
                    try
                    {
                        Log($"cooked: pot offered={c.m_FullPot.Active} shown={((Component)c.m_FullPot).gameObject.activeInHierarchy}");
                        Log("soup: " + VRChapter3.DebugTakeSoup());
                    }
                    catch (Exception e) { Log("soup failed " + e); }
                    yield return Wait(1f);
                    try { VRChapter3.Update(); } catch { }
                    try
                    {
                        int drawn = 0;
                        foreach (var r in c.m_CarryBowl.GetComponentsInChildren<Renderer>()) if (r.enabled) drawn++;
                        Log($"a second later: bowl carried={c.m_CarryBowl.activeInHierarchy}, pieces drawn={drawn}, dock: {VRItemDock.DebugGroups()}");
                    }
                    catch (Exception e) { Log("bowl failed " + e.Message); }
                    break;
                }
            if (DevFlag("onlysoup")) { Log("== done"); yield return Wait(1f); Application.Quit(); yield break; }
            Log("== CH5");
            GameManager.Instance.CurrentChapter.LoadChapter("CH5");
            yield return Wait(45f);
            UseTestSlot();
            yield return Wait(6f);
            try { VRLaterChapters.OnSceneLoaded(((Component)GameManager.Instance.Player).gameObject.scene); } catch (Exception e) { Log("scene setup failed " + e.Message); }
            for (int i = 0; i < SceneManager.sceneCount; i++) try { VRLaterChapters.OnSceneLoaded(SceneManager.GetSceneAt(i)); } catch { }
            foreach (var b in Resources.FindObjectsOfTypeAll<CH5ChuteBrakes>())
                if (((Component)b).gameObject.scene.IsValid())
                    Log($"handbrake {((Component)b).name}: lever={VRLevers.IsLever(b)} trigger works={VRLevers.TriggerWorks(b)} hand-only={BendyVR.Patches.InteractionSource.IsPhysical(b)}");
            Log("== done");
            yield return Wait(1f);
            Application.Quit();
        }

        /// <summary>Round 211: update 1.1 checks across chapters 3, 4 and 5.</summary>
        private static IEnumerator Round211()
        {
            Application.runInBackground = true;
            yield return LoadTestChapter("CH3");
            yield return Wait(6f);
            Log("== CH3");
            // Subtitles: seen while a line is up, and not after.
            try { GameManager.Instance.ShowSubtitles("BendyVR test line", 3f); } catch (Exception e) { Log("subtitles failed " + e.Message); }
            yield return Wait(1f);
            Log($"subtitle up: showing={VRUI.SubtitleShowing}");
            yield return Wait(5f);
            Log($"subtitle over: showing={VRUI.SubtitleShowing}");
            // The soup pot.
            foreach (var c in Resources.FindObjectsOfTypeAll<CH3SafehouseController>())
                if (((Component)c).gameObject.scene.IsValid() && c.m_FullPot != null)
                {
                    try
                    {
                        ((Component)c.m_FullPot).gameObject.SetActive(true);
                        c.m_FullPot.SetActive(true);
                        VRChapter3.OnSceneLoaded();
                        Log("soup: " + VRChapter3.DebugTakeSoup());
                        Log("dock: " + VRItemDock.DebugGroups());
                    }
                    catch (Exception e) { Log("soup failed " + e); }
                    break;
                }
            yield return PlankTest();
            yield return DoorTest();

            Log("== CH4");
            GameManager.Instance.CurrentChapter.LoadChapter("CH4");
            yield return Wait(45f);
            UseTestSlot();
            yield return Wait(6f);
            foreach (var m in Resources.FindObjectsOfTypeAll<InkMakerController>())
                if (((Component)m).gameObject.scene.IsValid()) VRInkMaker.Add(m);
            try { Log("dial to 2: " + VRInkMaker.DebugTurnDial(2)); Log("dial to 1: " + VRInkMaker.DebugTurnDial(1)); Log("dial to 0: " + VRInkMaker.DebugTurnDial(0)); }
            catch (Exception e) { Log("dial failed " + e); }
            try
            {
                foreach (var m in Resources.FindObjectsOfTypeAll<InkMakerController>())
                    if (((Component)m).gameObject.scene.IsValid() && m.m_DialFrame != null)
                        Log($"dial frame: hand-only={BendyVR.Patches.InteractionSource.IsPhysical(m.m_DialFrame)} touchable={VRTouchables.IsTouchable(m.m_DialFrame)}");
            }
            catch (Exception e) { Log("dial frame failed " + e.Message); }
            yield return PlankTest();
            yield return DoorTest();

            Log("== CH5");
            GameManager.Instance.CurrentChapter.LoadChapter("CH5");
            yield return Wait(45f);
            UseTestSlot();
            yield return Wait(6f);
            foreach (var b in Resources.FindObjectsOfTypeAll<CH5ChuteBrakes>())
                if (((Component)b).gameObject.scene.IsValid())
                    Log($"handbrake {((Component)b).name}: lever={VRLevers.IsLever(b)} trigger works={VRLevers.TriggerWorks(b)} hand-only={BendyVR.Patches.InteractionSource.IsPhysical(b)}");
            Log("== done");
            yield return Wait(1f);
            Application.Quit();
        }

        private static IEnumerator PlankTest()
        {
            Breakable plank = null;
            foreach (var b in Resources.FindObjectsOfTypeAll<Breakable>())
                try { if (((Component)b).gameObject.scene.IsValid() && ((Component)b).gameObject.activeInHierarchy && b.m_Pieces != null && b.m_Pieces.Count > 0) { plank = b; break; } } catch { }
            if (plank == null) { Log("planks: none here"); yield break; }
            var pieces = new List<Transform>();
            for (int i = 0; i < plank.m_Pieces.Count; i++) if (plank.m_Pieces[i] != null) pieces.Add(((Component)plank.m_Pieces[i]).transform);
            string name = ((Component)plank).name;
            try { plank.Destroy(((Component)plank).transform.position + Vector3.up); } catch (Exception e) { Log("plank break failed " + e.Message); yield break; }
            yield return Wait(2.5f);
            int reg = 0;
            foreach (var t in pieces) if (VRRegularInteractables.IsRegistered(t)) reg++;
            Log($"planks: broke {name}, {reg}/{pieces.Count} pieces can be picked up");
        }

        private static IEnumerator DoorTest()
        {
            yield return null;
            try { Log("doors: " + VRDoors.DebugEnemies()); } catch (Exception e) { Log("doors failed " + e.Message); }
        }

        /// <summary>Round 195: chapter 4's ending song, on an audio object a carnival game once used, is not stopped by the carnival's music rule.</summary>
        private static IEnumerator Round195()
        {
            Application.runInBackground = true;
            yield return LoadTestChapter("CH4");
            yield return Wait(6f);
            CH4ClosingSequenceController end = null;
            foreach (var c in Resources.FindObjectsOfTypeAll<CH4ClosingSequenceController>()) if (((Component)c).gameObject.scene.IsValid()) end = c;
            Log($"ending: {(end == null ? "none" : $"boris song {end.m_BorisMusicClip?.name} ending song {end.m_EndingMusicClip?.name}")}");
            WinnableMiniGameBaseController game = null;
            foreach (var g in Resources.FindObjectsOfTypeAll<WinnableMiniGameBaseController>()) if (((Component)g).gameObject.scene.IsValid()) { game = g; break; }
            if (game == null || end == null) { Log("no carnival game with a music object, or no ending"); Log("== done"); yield return Wait(1f); Application.Quit(); yield break; }
            VRCarnival.Begin(game); // as after playing it: the games are known
            VRCarnival.DebugRelease();
            foreach (var clip in new[] { end.m_EndingMusicClip, end.m_BorisMusicClip })
            {
                if (clip == null) continue;
                // As in play: the game's pooled audio object, once this game's music, now carries the ending's song.
                var obj = GameManager.Instance.AudioManager.Play(clip, AudioObjectType.MUSIC);
                game.m_MusicObject = obj;
                var src = obj.AudioSource;
                // Far from every game, as at the chapter's end.
                TeleportPlayer(GameManager.Instance.Player, ((Component)end).transform.position);
                for (float until = Time.unscaledTime + 5f; Time.unscaledTime < until;) { VRCarnival.Update(); yield return null; }
                Log($"{clip.name} on {game.name}'s audio object after 5 s far away: playing={src.isPlaying} time={src.time:F1}");
                obj.Stop();
            }
            Log(VRCarnival.DebugMusic());
            Log("== done");
            yield return Wait(1f);
            Application.Quit();
        }

        private static IEnumerator Round194()
        {
            Application.runInBackground = true;
            yield return LoadTestChapter("CH3");
            yield return Wait(6f);
            float ws = VRRig.WorldScale;
            var player = GameManager.Instance.Player;
            CH3WeaponStation station = null;
            foreach (var s in Resources.FindObjectsOfTypeAll<CH3WeaponStation>())
                if (((Component)s).gameObject.scene.IsValid()) { station = s; VRWeapon.AddStation(s); }
            if (station == null) { Log("no station"); yield break; }
            var fake = station.m_TommyGunFake;
            Log($"rig mode {VRRig.Mode}; fake: {(fake == null ? "none" : $"active={fake.Active} shown={((Component)fake).gameObject.activeInHierarchy}")}");
            if (fake == null) { Log("== done"); yield return Wait(1f); Application.Quit(); yield break; }
            if (!((Component)fake).gameObject.activeInHierarchy)
            {
                Log("showing it for the test");
                var t = ((Component)fake).transform;
                while (t != null) { t.gameObject.SetActive(true); t = t.parent; }
                yield return Wait(1f);
                Log($"fake now active={fake.Active} shown={((Component)fake).gameObject.activeInHierarchy}");
            }
            var at = ((Component)fake).transform.position;
            Describe("fake", ((Component)fake).transform);
            Log($"claimed by: regular={VRRegularInteractables.IsRegular(fake)} lid={VRHingedLids.IsLid(fake)} touchable={VRTouchables.IsTouchable(fake)} door={VRDoors.IsDoorPart(fake)} slot={VRItemDock.IsSlot(fake)} button={VRPhysicalButtons.IsButtonTarget(fake)} gripop={VRLaterChapters.IsGripOperated(fake)} pickup={VRWeapon.IsPickup(fake)}");
            int melted = 0;
            fake.add_OnInteracted(Il2CppInterop.Runtime.DelegateSupport.ConvertDelegate<Il2CppSystem.EventHandler>(
                new Action<Il2CppSystem.Object, Il2CppSystem.EventArgs>((o, e) => { melted++; })));
            var dir = ((Component)station).transform.forward;
            TeleportPlayer(player, at + dir * 3f * ws - Vector3.up * 0.5f * ws);
            for (float until = Time.unscaledTime + 2f; Time.unscaledTime < until;) { VRWeapon.Update(); yield return null; }
            Log($"3 m away: interacted {melted} times, active={fake.Active} player={V(((Component)player).transform.position)} gun={V(at)}");
            TeleportPlayer(player, at + dir * 0.7f * ws - Vector3.up * 0.5f * ws);
            for (float until = Time.unscaledTime + 3f; Time.unscaledTime < until;) { VRWeapon.Update(); yield return null; }
            Log($"walked up: interacted {melted} times, isInteracted={fake.isInteracted} active={fake.Active} shown={((Component)fake).gameObject.activeInHierarchy} player={V(((Component)player).transform.position)}");
            Log("== done");
            yield return Wait(1f);
            Application.Quit();
        }

        /// <summary>
        /// Round 196: the melting tommy gun set out behind the shut station door, the player standing right at it, then the
        /// door opened. Its moment must play only once the door has finished opening.
        /// </summary>
        private static IEnumerator Round196()
        {
            Application.runInBackground = true;
            foreach (var t in new[] { typeof(Patches.WeaponStationOpenPatch), typeof(Patches.WeaponStationOpenedPatch), typeof(Patches.WeaponStationClosePatch) })
                BendyVRMod.HarmonyInstance.CreateClassProcessor(t).Patch();
            yield return LoadTestChapter("CH3");
            yield return Wait(6f);
            float ws = VRRig.WorldScale;
            var player = GameManager.Instance.Player;
            CH3WeaponStation station = null;
            foreach (var x in Resources.FindObjectsOfTypeAll<CH3WeaponStation>())
                if (((Component)x).gameObject.scene.IsValid()) { station = x; VRWeapon.AddStation(x); }
            CH3WeaponStationController ctl = null;
            foreach (var c in Resources.FindObjectsOfTypeAll<CH3WeaponStationController>()) if (((Component)c).gameObject.scene.IsValid()) ctl = c;
            if (station == null || station.m_TommyGunFake == null) { Log("no station or fake"); Log("== done"); yield return Wait(1f); Application.Quit(); yield break; }
            var fake = station.m_TommyGunFake;
            var door = station.m_Door;
            Log($"start: {VRWeapon.DebugFake()} door at {V(door.localPosition)} {V(door.localEulerAngles)}");
            for (int run = 0; run < 2; run++)
            {
                // The door shut first.
                try { if (ctl != null) ctl.Close(); else station.Close(); } catch (Exception e) { Log("close: " + e.Message); }
                yield return Wait(4f);
                Log($"closed: {VRWeapon.DebugFake()} door at {V(door.localPosition)} {V(door.localEulerAngles)}");
                // The gun set out behind it, as the story does.
                var t = ((Component)fake).transform;
                while (t != null) { t.gameObject.SetActive(true); t = t.parent; }
                try { fake.ResetInteraction(); fake.SetActive(true); } catch (Exception e) { Log("fake on: " + e.Message); }
                int melted = 0; float meltAt = -1f;
                var handler = Il2CppInterop.Runtime.DelegateSupport.ConvertDelegate<Il2CppSystem.EventHandler>(
                    new Action<Il2CppSystem.Object, Il2CppSystem.EventArgs>((o, e) => { melted++; if (meltAt < 0f) meltAt = Time.unscaledTime; }));
                fake.add_OnInteracted(handler);
                float openedAt = -1f;
                var onOpen = Il2CppInterop.Runtime.DelegateSupport.ConvertDelegate<Il2CppSystem.EventHandler>(
                    new Action<Il2CppSystem.Object, Il2CppSystem.EventArgs>((o, e) => { if (openedAt < 0f) openedAt = Time.unscaledTime; }));
                station.add_OnOpen(onOpen);
                var dir = ((Component)station).transform.forward;
                var at = ((Component)fake).transform.position;
                TeleportPlayer(player, at + dir * 0.6f * ws - Vector3.up * 0.5f * ws);
                yield return null;
                {
                    // Right up against the gun's collider: half the walk-up reach from its edge.
                    var col = ((Component)fake).GetComponentInChildren<Collider>();
                    var me = ((Component)player).transform.position;
                    var edge = col.bounds.ClosestPoint(new Vector3(me.x, col.bounds.center.y, me.z));
                    var flat = new Vector3(me.x - edge.x, 0f, me.z - edge.z).normalized;
                    TeleportPlayer(player, new Vector3(edge.x, me.y, edge.z) + flat * 0.5f * ws);
                }
                for (float until = Time.unscaledTime + 1f; Time.unscaledTime < until;) { VRWeapon.DebugWalkUp(3.05f); yield return null; }
                Log($"standing at the shut door 1 s: melted {melted} {VRWeapon.DebugFake()}");
                float t0 = Time.unscaledTime;
                try { if (ctl != null) ctl.Open(); else station.Open(); } catch (Exception e) { Log("open: " + e.Message); }
                var lastDoor = door.localPosition; var lastRot = door.localEulerAngles; float stillSince = -1f;
                for (float until = Time.unscaledTime + 10f; Time.unscaledTime < until;)
                {
                    VRWeapon.DebugWalkUp(3.05f);
                    if (door.localPosition != lastDoor || door.localEulerAngles != lastRot) { lastDoor = door.localPosition; lastRot = door.localEulerAngles; stillSince = -1f; }
                    else if (stillSince < 0f) stillSince = Time.unscaledTime;
                    yield return null;
                }
                Log($"run {run}: open called at 0; door stopped moving at {(stillSince < 0 ? -1 : stillSince - t0):F2}s; OnOpen at {(openedAt < 0 ? -1 : openedAt - t0):F2}s; melted {melted}x first at {(meltAt < 0 ? -1 : meltAt - t0):F2}s (want after both)");
                {
                    var me = ((Component)player).transform.position;
                    Log($"   player {V(me)} gun {V(((Component)fake).transform.position)} ws {ws:F2} isInteracted={fake.isInteracted}");
                    foreach (var c in ((Component)fake).GetComponentsInChildren<Collider>(true)) Log($"   collider {c.name} enabled={c.enabled} active={c.gameObject.activeInHierarchy} {Box(c.bounds)} dist {Mathf.Sqrt(c.bounds.SqrDistance(new Vector3(me.x, Mathf.Clamp(me.y, c.bounds.min.y, c.bounds.max.y), me.z))):F2} (reach {1.1f * ws:F2})");
                }
                Log($"   now: {VRWeapon.DebugFake()} door at {V(door.localPosition)} {V(door.localEulerAngles)}");
                station.remove_OnOpen(onOpen);
                fake.remove_OnInteracted(handler);
                if (melted > 0) break;
            }
            Log("== done");
            yield return Wait(1f);
            Application.Quit();
        }

        private static IEnumerator Run()
        {
            var flag = File.ReadAllText(Path.Combine(ModPaths.Data, "BendyVR_dump.flag"));
            if (flag.Contains("round55")) { yield return Round55(flag.Contains("ch5") ? "CH5" : "CH4"); yield break; }
            if (flag.Contains("survey45")) { yield return Survey45(flag.Contains("ch5") ? "CH5" : "CH4"); yield break; }
            if (flag.Contains("puddleview")) { yield return PuddleView(); yield break; }
            if (flag.Contains("buttonlook")) { yield return ButtonLook(); yield break; }
            if (flag.Contains("round224")) { yield return Round224(); yield break; }
            if (flag.Contains("round225")) { yield return Round225(); yield break; }
            if (flag.Contains("round223")) { yield return Round223(); yield break; }
            if (flag.Contains("round222")) { yield return Round222(); yield break; }
            if (flag.Contains("round221")) { yield return Round221(); yield break; }
            if (flag.Contains("round220")) { yield return Round220(); yield break; }
            if (flag.Contains("round219")) { yield return Round219(); yield break; }
            if (flag.Contains("round218")) { yield return Round218(); yield break; }
            if (flag.Contains("round217")) { yield return Round217(); yield break; }
            if (flag.Contains("round216")) { yield return Round216(); yield break; }
            if (flag.Contains("round215")) { yield return Round215(); yield break; }
            if (flag.Contains("round214")) { yield return Round214(); yield break; }
            if (flag.Contains("round213")) { yield return Round213(); yield break; }
            if (flag.Contains("round212")) { yield return Round212(); yield break; }
            if (flag.Contains("round211")) { yield return Round211(); yield break; }
            if (flag.Contains("round196")) { yield return Round196(); yield break; }
            if (flag.Contains("round195")) { yield return Round195(); yield break; }
            if (flag.Contains("round194")) { yield return Round194(); yield break; }
            if (flag.Contains("round182")) { yield return Round182(); yield break; }
            if (flag.Contains("round181")) { yield return Round181(); yield break; }
            if (flag.Contains("round189")) { yield return Round189(); yield break; }
            if (flag.Contains("round188")) { yield return Round188(); yield break; }
            if (flag.Contains("round187")) { yield return Round187(); yield break; }
            if (flag.Contains("round186")) { yield return Round186(); yield break; }
            if (flag.Contains("round185")) { yield return Round185(); yield break; }
            if (flag.Contains("round184")) { yield return Round184(); yield break; }
            if (flag.Contains("round183")) { yield return Round183(); yield break; }
            if (flag.Contains("round180")) { yield return Round180(); yield break; }
            if (flag.Contains("round179")) { yield return Round179(); yield break; }
            if (flag.Contains("round178")) { yield return Round178(); yield break; }
            if (flag.Contains("round177")) { yield return Round177(); yield break; }
            if (flag.Contains("round176")) { yield return Round176(); yield break; }
            if (flag.Contains("round175")) { yield return Round175(); yield break; }
            if (flag.Contains("round174")) { yield return Round174(); yield break; }
            if (flag.Contains("round173")) { yield return Round173(); yield break; }
            if (flag.Contains("round172")) { yield return Round172(); yield break; }
            if (flag.Contains("round171")) { yield return Round171(); yield break; }
            if (flag.Contains("round170")) { yield return Round170(); yield break; }
            if (flag.Contains("round169")) { yield return Round169(); yield break; }
            if (flag.Contains("round168")) { yield return Round168(); yield break; }
            if (flag.Contains("round167")) { yield return Round167(); yield break; }
            if (flag.Contains("round166")) { yield return Round166(); yield break; }
            if (flag.Contains("round165")) { yield return Round165(); yield break; }
            if (flag.Contains("round164")) { yield return Round164(); yield break; }
            if (flag.Contains("round163")) { yield return Round163(); yield break; }
            if (flag.Contains("round162")) { yield return Round162(); yield break; }
            if (flag.Contains("round161")) { yield return Round161(); yield break; }
            if (flag.Contains("round160")) { yield return Round160(); yield break; }
            if (flag.Contains("round159")) { yield return Round159(); yield break; }
            if (flag.Contains("round158")) { yield return Round158(); yield break; }
            if (flag.Contains("round157")) { yield return Round157(); yield break; }
            if (flag.Contains("round156")) { yield return Round156(); yield break; }
            if (flag.Contains("round155")) { yield return Round155(); yield break; }
            if (flag.Contains("round154")) { yield return Round154(); yield break; }
            if (flag.Contains("round153")) { yield return Round153(); yield break; }
            if (flag.Contains("round152")) { yield return Round152(); yield break; }
            if (flag.Contains("round151")) { yield return Round151(); yield break; }
            if (flag.Contains("round150")) { yield return Round150(); yield break; }
            if (flag.Contains("round149")) { yield return Round149(); yield break; }
            if (flag.Contains("round148")) { yield return Round148(); yield break; }
            if (flag.Contains("round147")) { yield return Round147(); yield break; }
            if (flag.Contains("round146")) { yield return Round146(); yield break; }
            if (flag.Contains("round145")) { yield return Round145(); yield break; }
            if (flag.Contains("round144")) { yield return Round144(); yield break; }
            if (flag.Contains("round143")) { yield return Round143(); yield break; }
            if (flag.Contains("round142")) { yield return Round142(); yield break; }
            if (flag.Contains("round141")) { yield return Round141(); yield break; }
            if (flag.Contains("round140")) { yield return Round140(); yield break; }
            if (flag.Contains("round139")) { yield return Round139(); yield break; }
            if (flag.Contains("round138")) { yield return Round138(); yield break; }
            if (flag.Contains("round137")) { yield return Round137(); yield break; }
            if (flag.Contains("round136")) { yield return Round136(); yield break; }
            if (flag.Contains("round135")) { yield return Round135(); yield break; }
            if (flag.Contains("round134")) { yield return Round134(); yield break; }
            if (flag.Contains("round133")) { yield return Round133(); yield break; }
            if (flag.Contains("round132")) { yield return Round132(); yield break; }
            if (flag.Contains("round131")) { yield return Round131(); yield break; }
            if (flag.Contains("round130")) { yield return Round130(); yield break; }
            if (flag.Contains("round129")) { yield return Round129(); yield break; }
            if (flag.Contains("round128")) { yield return Round128(); yield break; }
            if (flag.Contains("round127")) { yield return Round127(); yield break; }
            if (flag.Contains("round126")) { yield return Round126(); yield break; }
            if (flag.Contains("round125")) { yield return Round125(); yield break; }
            if (flag.Contains("round124")) { yield return Round124(); yield break; }
            if (flag.Contains("round123")) { yield return Round123(); yield break; }
            if (flag.Contains("round122")) { yield return Round122(); yield break; }
            if (flag.Contains("round121")) { yield return Round121(); yield break; }
            if (flag.Contains("round120")) { yield return Round120(); yield break; }
            if (flag.Contains("round119")) { yield return Round119(); yield break; }
            if (flag.Contains("round118")) { yield return Round118(); yield break; }
            if (flag.Contains("round117")) { yield return Round117(); yield break; }
            if (flag.Contains("round116")) { yield return Round116(); yield break; }
            if (flag.Contains("round115")) { yield return Round115(); yield break; }
            if (flag.Contains("round114")) { yield return Round114(); yield break; }
            if (flag.Contains("round113")) { yield return Round113(); yield break; }
            if (flag.Contains("round112")) { yield return Round112(); yield break; }
            if (flag.Contains("partslook")) { yield return PartsLook(); yield break; }
            if (flag.Contains("partexport")) { yield return PartExport(flag.Contains("ch3") ? "CH3" : "CH1"); yield break; }
            if (flag.Contains("partsurvey")) { yield return PartSurvey(flag.Contains("ch5") ? "CH5" : flag.Contains("ch4") ? "CH4" : flag.Contains("ch3") ? "CH3" : flag.Contains("ch2") ? "CH2" : "CH1"); yield break; }
            if (flag.Contains("cansound")) { yield return CanSound(); yield break; }
            if (flag.Contains("cartride")) { yield return CartRide(); yield break; }
            if (flag.Contains("seeingtool")) { yield return SeeingTool(); yield break; }
            if (flag.Contains("risetest")) { yield return RiseTest(); yield break; }
            if (flag.Contains("boatlever")) { yield return BoatLever(); yield break; }
            if (flag.Contains("boatride2")) { yield return BoatRide2(); yield break; }
            if (flag.Contains("round106")) { yield return Round106(); yield break; }
            if (flag.Contains("boatride")) { yield return BoatRide(); yield break; }
            if (flag.Contains("puzzledoor")) { yield return PuzzleDoor(); yield break; }
            if (flag.Contains("tunnel")) { yield return TunnelLook(); yield break; }
            if (flag.Contains("carnmusic")) { yield return CarnMusic(); yield break; }
            if (flag.Contains("candump")) { yield return CanDump(); yield break; }
            if (flag.Contains("carnival2")) { yield return Carnival2(); yield break; }
            if (flag.Contains("carnivaldump")) { yield return CarnivalDump(); yield break; }
            if (flag.Contains("inkmaker")) { yield return InkMakerTest(); yield break; }
            if (flag.Contains("round63")) { yield return Round63(); yield break; }
            if (flag.Contains("puddles")) { yield return Puddles(); yield break; }
            if (flag.Contains("round61")) { yield return Round61(flag.Contains("ch3") ? "CH3" : "CH4"); yield break; }
            if (flag.Contains("round60")) { yield return Round60(); yield break; }
            if (flag.Contains("round59")) { yield return Round59(); yield break; }
            if (flag.Contains("round58")) { yield return Round58(); yield break; }
            if (flag.Contains("round56")) { yield return Round56(); yield break; }
            if (flag.Contains("round54")) { yield return Round54(); yield break; }
            if (flag.Contains("gundump")) { yield return GunDump(); yield break; }
            if (flag.Contains("round53")) { yield return Round53(); yield break; }
            if (flag.Contains("round52")) { yield return Round52(); yield break; }
            if (flag.Contains("round51")) { yield return Round51(); yield break; }
            if (flag.Contains("round50")) { yield return Round50(); yield break; }
            if (flag.Contains("round49")) { yield return Round49(); yield break; }
            if (flag.Contains("probe49")) { yield return Probe49(); yield break; }
            if (flag.Contains("survey49")) { yield return Survey49(); yield break; }
            if (flag.Contains("round48")) { yield return Round48(); yield break; }
            if (flag.Contains("probe48")) { yield return Probe48(); yield break; }
            if (flag.Contains("survey48")) { yield return Survey48(); yield break; }
            if (flag.Contains("probe47")) { yield return Probe47(); yield break; }
            if (flag.Contains("probe46")) { yield return Probe46(); yield break; }
            if (flag.Contains("probe45")) { yield return Probe45(); yield break; }
            if (flag.Contains("round44")) { yield return Round44(); yield break; }
            if (flag.Contains("round43")) { yield return Round43(); yield break; }
            if (flag.Contains("round42")) { yield return Round42(); yield break; }
            if (flag.Contains("survey42")) { yield return Survey42(); yield break; }
            if (flag.Contains("round41")) { yield return Round41(); yield break; }
            if (flag.Contains("survey41b")) { yield return Survey41b(); yield break; }
            if (flag.Contains("survey41")) { yield return Survey41(); yield break; }
            if (flag.Contains("round40")) { yield return Round40(); yield break; }
            if (flag.Contains("round39")) { yield return Round39(); yield break; }
            if (flag.Contains("round38")) { yield return Round38(); yield break; }
            if (flag.Contains("round37")) { yield return Round37(); yield break; }
            if (flag.Contains("round36")) { yield return Round36(); yield break; }
            if (flag.Contains("round35")) { yield return Round35(); yield break; }
            if (flag.Contains("slots34")) { yield return Slots34(); yield break; }
            if (flag.Contains("reels34")) { yield return Reels34(); yield break; }
            if (flag.Contains("round33")) { yield return Round33(); yield break; }
            if (flag.Contains("quality32")) { yield return Quality32(); yield break; }
            if (flag.Contains("round31")) { yield return Round31(); yield break; }
            if (flag.Contains("survey31")) { yield return Survey31(); yield break; }
            if (flag.Contains("round30")) { yield return Round30(); yield break; }
            if (flag.Contains("survey30")) { yield return Survey30(); yield break; }
            if (flag.Contains("allpatches")) { yield return AllPatchesRun(); yield break; }
            if (flag.Contains("round29")) { yield return Round29(); yield break; }
            if (flag.Contains("perf28b")) { yield return Perf28b(); yield break; }
            if (flag.Contains("perf28")) { yield return Perf28(); yield break; }
            if (flag.Contains("survey27b")) { yield return Survey27b(); yield break; }
            if (flag.Contains("survey27")) { yield return Survey27(); yield break; }
            if (flag.Contains("round26")) { yield return Round26(); yield break; }
            if (flag.Contains("round25")) { yield return Round25(); yield break; }
            if (flag.Contains("round24")) { yield return Round24(); yield break; }
            if (flag.Contains("survey24")) { yield return Survey24(); yield break; }
            if (flag.Contains("titlecheck")) { yield return TitleCheck(); yield break; }
            if (flag.Contains("perfcheck")) { yield return PerfCheck(); yield break; }
            if (flag.Contains("loadercheck")) { yield return LoaderCheck(); yield break; }
            if (flag.Contains("chapter2")) { yield return Chapter2Check(); yield break; }
            if (flag.Contains("axecheck")) { yield return AxeCheck(); yield break; }
            if (flag.Contains("depthcheck")) { yield return DepthCheck(); yield break; }
            if (flag.Contains("round19")) { yield return Round19Check(); yield break; }
            if (flag.Contains("followers")) { yield return FollowerCheck(); yield break; }
            if (flag.Contains("round17")) { yield return Round17Check(); yield break; }
            if (flag.Contains("cullcheck")) { yield return CullCheck(); yield break; }
            if (flag.Contains("viewturn")) { yield return ViewCheck(); yield break; }
            if (flag.Contains("stack")) { yield return StackCheck(); yield break; }
            if (flag.Contains("theatre")) { yield return TheatreCheck(); yield break; }
            if (flag.Contains("factor")) { yield return FactorCheck(); yield break; }
            if (flag.Contains("live")) { yield return LiveCheck(); yield break; }
            if (flag.Contains("round")) { yield return RoundCheck(); yield break; }
            if (flag.Contains("darts")) { yield return DartCheck(); yield break; }
            if (flag.Contains("light")) { yield return Lighting(); yield break; }
            if (flag.Contains("geo")) { yield return Geometry(); yield break; }
            if (flag.Contains("scan"))
            {
                yield return ScanChapters();
                yield break;
            }
            yield return Wait(8f);
            Log("== smoke tests");
            SmokeTests();

            Log("== loading CH1");
            MenuStage.SetSuppress(true);
            var op = SceneManager.LoadSceneAsync(MenuStage.BackdropScene, LoadSceneMode.Additive);
            while (!op.isDone) yield return null;
            MenuStage.SetSuppress(false);
            var scene = SceneManager.GetSceneByName(MenuStage.BackdropScene);
            try { SceneManager.SetActiveScene(scene); } catch { /* lighting only */ }
            yield return Wait(0.5f);

            Exception failure = null;
            ProjectorController projector = null;
            CH1GeneralController general = null;
            Transform start = null;
            try
            {
                foreach (var root in scene.GetRootGameObjects())
                {
                    foreach (var c in root.GetComponentsInChildren<Camera>(true)) c.enabled = false;
                    if (projector == null) projector = root.GetComponentInChildren<ProjectorController>(true);
                    if (general == null) general = root.GetComponentInChildren<CH1GeneralController>(true);
                    if (start == null)
                    {
                        var cc = root.GetComponentInChildren<ChapterController>(true);
                        if (cc != null) start = cc.m_ChapterStartPoint;
                    }
                }
                DumpProjector(projector, general, start);
            }
            catch (Exception e) { failure = e; }
            if (failure != null) Log("dump failed: " + failure);

            yield return HandShots();

            Exception f3 = null;
            try { DumpStory(scene); DumpMenuPrefabs(); } catch (Exception e) { f3 = e; }
            if (f3 != null) Log("story dump failed: " + f3);
            Vector3[] eyes = { new Vector3(-25f, 5f, 14f), new Vector3(-28f, 5f, 10f), new Vector3(-22f, 5f, 8f), new Vector3(-31f, 5f, 16f), new Vector3(-26f, 7f, 18f) };
            for (int i = 0; i < eyes.Length; i++) yield return Shot("bug_" + i, eyes[i], new Vector3(-38f, 2.5f, -5f));

            if (projector != null)
            {
                Transform can = null;
                foreach (var root in scene.GetRootGameObjects())
                    foreach (var c in root.GetComponentsInChildren<CannedSoupEdible>(true))
                        if (c.name == "BaconSoup_7") can = ((Component)c).transform;
                if (can != null)
                {
                    bool made = VRRegularInteractables.CreateMovableVisual(can);
                    Log("movable can visual created=" + made);
                    var home = can.position;
                    yield return Shot("can_home", home + new Vector3(2.2f, 1.4f, -2.2f), home);
                    can.SetPositionAndRotation(home + new Vector3(2.0f, 3.0f, -3.0f), Quaternion.Euler(35f, 60f, 20f));
                    yield return Shot("can_moved", can.position + new Vector3(2.0f, 0.8f, -2.0f), can.position);
                }
                Exception f2 = null;
                try { ScanSlope(projector); DumpSoup(scene); } catch (Exception e) { f2 = e; }
                if (f2 != null) Log("scan failed: " + f2);

                var focus = MenuStage.ProjectorFocus(projector);
                Log("focus " + V(focus));
                var away = start != null ? start.position - focus : Vector3.right;
                away.y = 0; away.Normalize();
                const float ws = 3.05f;
                var sb = new StringBuilder();
                bool ok = MenuStage.FindViewerSpot(focus, away, ws, VRConfig.MenuSpotBack.Value, VRConfig.MenuSpotRight.Value, out var spot, sb);
                Log("== viewer search (found=" + ok + ") " + V(spot));
                Log(sb.ToString());
                yield return Shot("viewer_spot", spot + Vector3.up * 1.65f * ws, focus);


            }
            Log("== done");
            _w.Flush();
        }

        /// <summary>The supplied hand model, open and curled, both sides, against a plain background.</summary>
        private static IEnumerator HandShots()
        {
            Exception failure = null;
            var stage = new GameObject("BendyVR_HandStage").transform;
            stage.position = new Vector3(0, 2000, 0);
            try
            {
                var light = new GameObject("BendyVR_HandLight").AddComponent<Light>();
                light.type = LightType.Directional;
                light.intensity = 1.2f;
                light.transform.SetParent(stage, false);
                light.transform.rotation = Quaternion.Euler(35, 20, 0);

                Place(stage, Hand.Right, 0f, new Vector3(-0.17f, 0.12f, 0));
                Place(stage, Hand.Left, 0f, new Vector3(0.17f, 0.12f, 0));
                Place(stage, Hand.Right, 1f, new Vector3(-0.17f, -0.12f, 0));
                Place(stage, Hand.Left, 1f, new Vector3(0.17f, -0.12f, 0));
            }
            catch (Exception e) { failure = e; }
            Log(failure != null ? "hand build failed: " + failure : "hand build OK");
            if (failure != null) yield break;
            yield return null;
            yield return Shot("hand_back", stage.position + new Vector3(0, 0, -0.62f), stage.position);
            yield return Shot("hand_front", stage.position + new Vector3(0, 0, 0.62f), stage.position);
            yield return Shot("hand_side", stage.position + new Vector3(0.62f, 0.05f, -0.05f), stage.position);
            UnityEngine.Object.Destroy(stage.gameObject);
        }

        private static void Place(Transform stage, Hand hand, float curl, Vector3 at)
        {
            var mount = new GameObject("Mount").transform;
            mount.SetParent(stage, false);
            mount.localPosition = at;
            mount.localRotation = Quaternion.Euler(-90, 0, 0); // fingers up
            if (VRHands.DebugPose(hand, mount, curl) == null) throw new InvalidOperationException("no hand built");
        }

        private static void DumpTransform(string label, Transform t)
        {
            if (t == null) { Log(label + " null"); return; }
            Log($"{label} {PathOf(t)} active={t.gameObject.activeInHierarchy} pos={V(t.position)} euler={V(t.eulerAngles)} localEuler={V(t.localEulerAngles)} scale={V(t.lossyScale)} layer={t.gameObject.layer}");
            foreach (var r in t.GetComponentsInChildren<MeshRenderer>(true))
                Log($"   renderer {r.name} static={r.isPartOfStaticBatch} c={V(r.bounds.center)} size={V(r.bounds.size)}");
            foreach (var c in t.GetComponentsInChildren<Collider>(true))
                Log($"   collider {c.GetIl2CppType().Name} on {c.name} trigger={c.isTrigger} enabled={c.enabled} c={V(c.bounds.center)} size={V(c.bounds.size)} layer={c.gameObject.layer}");
        }

        private static void DumpStory(Scene scene)
        {
            Log("== story objects");
            foreach (var root in scene.GetRootGameObjects())
            {
                foreach (var c in root.GetComponentsInChildren<Camera>(true)) Log("camera " + PathOf(c.transform) + " rt=" + (c.targetTexture != null ? c.targetTexture.name : "none"));
                foreach (var trunk in root.GetComponentsInChildren<InteractableTrunk>(true))
                {
                    DumpTransform("trunk", ((Component)trunk).transform);
                    var lid = trunk.m_Lid;
                    DumpTransform("lid", lid);
                    if (lid != null)
                    {
                        var closed = lid.localRotation;
                        Exception fe = null;
                        try { trunk.ForceOpen(); } catch (Exception e) { fe = e; }
                        Log("lid open localEuler=" + V(lid.localEulerAngles) + (fe != null ? " (ForceOpen threw " + fe.Message + ")" : ""));
                        lid.localRotation = closed;
                    }
                    Log("trunk trigger collider=" + (trunk.m_TriggerCollider != null ? trunk.m_TriggerCollider.name : "null"));
                }
                foreach (var lv in root.GetComponentsInChildren<CH3LeverLight>(true))
                {
                    DumpTransform("leverLight", ((Component)lv).transform);
                    Log("   end=" + (lv.m_EndPosition != null ? V(lv.m_EndPosition.position) + " local " + V(lv.m_EndPosition.localPosition) : "null"));
                    if (lv.m_Lever != null) { DumpTransform("   leverInteractable", ((Component)lv.m_Lever).transform); Log("   type=" + lv.m_Lever.GetIl2CppType().Name + " active=" + lv.m_Lever.Active); }
                }
                foreach (var pl in root.GetComponentsInChildren<InteractablePowerLever>(true))
                {
                    DumpTransform("powerLever", ((Component)pl).transform);
                    var arm = pl.m_Lever;
                    DumpTransform("   arm", arm);
                    if (arm != null)
                    {
                        var closed = arm.localRotation;
                        Exception fe = null;
                        try { pl.ForceOpen(); } catch (Exception e) { fe = e; }
                        Log("   arm open localEuler=" + V(arm.localEulerAngles) + (fe != null ? " threw " + fe.Message : ""));
                        arm.localRotation = closed;
                    }
                }
                foreach (var pd in root.GetComponentsInChildren<CH1Pedestal>(true))
                {
                    DumpTransform("pedestal", ((Component)pd).transform);
                    Log("   type=" + pd.m_CollectableType);
                    if (pd.m_Collectable != null) DumpTransform("   collectable", ((Component)pd.m_Collectable).transform);
                    if (pd.m_Pedestal != null) DumpTransform("   pedestalTarget", ((Component)pd.m_Pedestal).transform);
                    if (pd.m_Collected != null) DumpTransform("   collectedShown", pd.m_Collected.transform);
                }
                foreach (var rv in root.GetComponentsInChildren<CH1InkMachineRevealController>(true))
                {
                    Log("reveal " + PathOf(((Component)rv).transform) + " max=" + rv.m_MaxBatteries + " count=" + rv.m_BatteryCount);
                    DumpTransform("generator", rv.m_Generator);
                    if (rv.m_Batteries != null) foreach (var b in rv.m_Batteries) if (b != null) { DumpTransform("battery", ((Component)b).transform); Log("   type=" + b.GetIl2CppType().Name + " active=" + b.Active + " single=" + b.isSingleInteraction); }
                    if (rv.m_BatterySlots != null) foreach (var sl in rv.m_BatterySlots)
                    {
                        if (sl == null) continue;
                        if (sl.Slot != null) { DumpTransform("slot", ((Component)sl.Slot).transform); Log("   active=" + sl.Slot.Active); }
                        DumpTransform("slotStart", sl.StartPos);
                        DumpTransform("slotEnd", sl.EndPos);
                    }
                    if (rv.m_CollectedBatteries != null) foreach (var g in rv.m_CollectedBatteries) if (g != null) DumpTransform("collected", g.transform);
                    if (rv.m_InteractTutorial != null) DumpTransform("interactTutorial", rv.m_InteractTutorial.transform);
                }
            }
        }

        private static void DumpRect(Transform t, int depth, int max)
        {
            var rt = t.TryCast<RectTransform>();
            var sb = new StringBuilder(new string(' ', depth * 2)).Append(t.name).Append(t.gameObject.activeSelf ? "" : " (off)");
            if (rt != null) sb.Append($" anchors {rt.anchorMin.x:F2},{rt.anchorMin.y:F2}-{rt.anchorMax.x:F2},{rt.anchorMax.y:F2} pos {rt.anchoredPosition.x:F0},{rt.anchoredPosition.y:F0} size {rt.sizeDelta.x:F0}x{rt.sizeDelta.y:F0}");
            var g = t.GetComponent<UnityEngine.UI.Graphic>();
            if (g != null) sb.Append($" [{g.GetIl2CppType().Name} a={g.color.a:F2}]");
            Log(sb.ToString());
            if (depth >= max) return;
            for (int i = 0; i < t.childCount; i++) DumpRect(t.GetChild(i), depth + 1, max);
        }

        private static void DumpMenuPrefabs()
        {
            Log("== menu prefabs");
            var go = Resources.Load<GameObject>("UI/Menus/GameMenuController");
            Log("GameMenuController loaded=" + (go != null));
            if (go == null) return;
            DumpRect(go.transform, 0, 3);
            var c = go.GetComponent<GameMenuController>();
            if (c != null) Log("m_Visuals=" + (c.m_Visuals != null ? c.m_Visuals.name : "null") + " m_Content=" + (c.m_Content != null ? c.m_Content.name : "null"));
        }

        private static bool _slopeFound;
        private static Vector3 _slopeCenter, _slopeNormal;

        /// <summary>Maps the projector body with rays (its mesh is static-batched and unreadable).</summary>
        private static void ScanSlope(ProjectorController p)
        {
            Log("== slope scan");
            var boxes = new List<Collider>();
            foreach (var c in ((Component)p).GetComponents<Collider>()) if (c.enabled) { boxes.Add(c); c.enabled = false; }
            Physics.SyncTransforms();
            bool backfaces = Physics.queriesHitBackfaces;
            Physics.queriesHitBackfaces = false;

            var pts = new List<(Vector3 p, Vector3 n)>();
            for (float z = 1.30f; z <= 2.36f; z += 0.08f)
            {
                var row = new StringBuilder($"z={z:F2}:");
                for (float x = -42.5f; x <= -39.2f; x += 0.15f)
                {
                    if (!Physics.Raycast(new Vector3(x, 9f, z), Vector3.down, out var hit, 8f, 1, QueryTriggerInteraction.Ignore)) continue;
                    if (hit.collider.name != "Projector") continue;
                    row.Append($" [{x:F2} y{hit.point.y:F2} n{hit.normal.x:F2},{hit.normal.y:F2},{hit.normal.z:F2}]");
                    if (hit.normal.x > 0.25f && hit.normal.y > 0.3f && hit.normal.y < 0.97f && Mathf.Abs(hit.normal.z) < 0.25f) pts.Add((hit.point, hit.normal));
                }
                Log(row.ToString());
            }
            Physics.queriesHitBackfaces = backfaces;
            foreach (var c in boxes) c.enabled = true;
            Physics.SyncTransforms();

            if (pts.Count == 0) { Log("no slope points"); return; }
            Vector3 sum = Vector3.zero, nsum = Vector3.zero, min = pts[0].p, max = pts[0].p;
            foreach (var q in pts) { sum += q.p; nsum += q.n; min = Vector3.Min(min, q.p); max = Vector3.Max(max, q.p); }
            _slopeCenter = sum / pts.Count; _slopeNormal = nsum.normalized; _slopeFound = true;
            var t = ((Component)p).transform;
            Log($"slope points={pts.Count} center={V(_slopeCenter)} normal={V(_slopeNormal)} min={V(min)} max={V(max)}");
            Log($"slope in projector space: center={V(t.InverseTransformPoint(_slopeCenter))} normal={V(t.InverseTransformDirection(_slopeNormal))}");
        }

        private static void DumpSoup(Scene scene)
        {
            Log("== soup cans");
            int n = 0;
            foreach (var root in scene.GetRootGameObjects())
                foreach (var can in root.GetComponentsInChildren<CannedSoupEdible>(true))
                {
                    if (n++ > 12) continue;
                    var t = ((Component)can).transform;
                    Log($"can {PathOf(t)} type={can.GetIl2CppType().Name} layer={t.gameObject.layer} active={t.gameObject.activeInHierarchy} pos={V(t.position)} scale={V(t.lossyScale)} children={t.childCount}");
                    foreach (var c in t.GetComponentsInChildren<Collider>(true))
                        Log($"   collider {c.GetIl2CppType().Name} on {c.name} trigger={c.isTrigger} size={V(c.bounds.size)}");
                    foreach (var r in t.GetComponentsInChildren<MeshRenderer>(true))
                        Log($"   renderer {r.name} staticBatch={r.isPartOfStaticBatch} gameObjectStatic={r.gameObject.isStatic} size={V(r.bounds.size)}");
                    Log($"   rigidbody={t.GetComponentInChildren<Rigidbody>(true) != null}");
                }
            Log("soup total " + n);
            Log("== batch slices");
            foreach (var root in scene.GetRootGameObjects())
                foreach (var can in root.GetComponentsInChildren<CannedSoupEdible>(true))
                    foreach (var r in ((Component)can).GetComponentsInChildren<MeshRenderer>(true))
                    {
                        if (r.name.StartsWith("BendyVR_") || !r.isPartOfStaticBatch) continue;
                        var mesh = r.GetComponent<MeshFilter>().sharedMesh;
                        Log($"slice {can.name}: found {VRRegularInteractables.FindSlice(r, mesh)} of {mesh.subMeshCount} in {mesh.name}");
                    }
            Log("== can mesh sources");
            string[] paths = { "gameplay/characters/ai_lostonefighter_weapon", "gameplay/characters/ai_lostonefighter", "gameplay/weapons/weapon_axe", "gameplay/ch3/ch3gear" };
            foreach (var path in paths)
            {
                var go = Resources.Load<GameObject>(path);
                Log("resource " + path + " loaded=" + (go != null));
                if (go == null) continue;
                foreach (var mf in go.GetComponentsInChildren<MeshFilter>(true))
                {
                    var m = mf.sharedMesh;
                    var mr = mf.GetComponent<MeshRenderer>();
                    Log("   meshfilter " + PathOf(mf.transform) + " mesh=" + (m != null ? m.name : "null") + " readable=" + (m != null && m.isReadable)
                        + " bounds=" + (m != null ? V(m.bounds.size) : "-") + " mat=" + (mr != null && mr.sharedMaterial != null ? mr.sharedMaterial.name + "/" + mr.sharedMaterial.shader.name : "-"));
                }
                foreach (var c in go.GetComponentsInChildren<BaconSoupWeapon>(true)) Log("   BaconSoupWeapon on " + PathOf(((Component)c).transform));
            }
            foreach (var m in Resources.FindObjectsOfTypeAll<Mesh>())
            {
                var nm = m.name.ToLowerInvariant();
                if (nm.Contains("soup") || nm.Contains("cannedsoup") || nm == "can") Log("loaded mesh " + m.name + " readable=" + m.isReadable + " size=" + V(m.bounds.size) + " verts=" + m.vertexCount);
            }
            foreach (var w in Resources.FindObjectsOfTypeAll<BaconSoupWeapon>()) Log("loaded BaconSoupWeapon " + PathOf(((Component)w).transform));
        }

        private static Vector3 _projectorCenter;
        private static float _projectorRadius;

        private static void DumpProjector(ProjectorController p, CH1GeneralController g, Transform start)
        {
            Log("== scene objects");
            Log("projector=" + (p != null) + " general=" + (g != null) + " start=" + (start != null ? V(start.position) : "null"));
            if (p == null) return;
            var t = ((Component)p).transform;
            Log("projector transform " + PathOf(t) + " pos " + V(t.position) + " euler " + V(t.eulerAngles) + " scale " + V(t.lossyScale));
            Log("right " + V(t.right) + " up " + V(t.up) + " forward " + V(t.forward));
            if (p.m_ProjectorWheels != null)
                foreach (var w in p.m_ProjectorWheels)
                    if (w != null) Log("wheel " + PathOf(w) + " pos " + V(w.position) + " right " + V(w.right));

            var renderers = new List<MeshRenderer>();
            Interactable it = null;
            if (g != null) { try { it = g.m_ProjectorInteract; } catch { /* suppressed */ } }
            if (it != null)
            {
                var itT = ((Component)it).transform;
                Log("interactable " + PathOf(itT) + " pos " + V(itT.position) + " euler " + V(itT.eulerAngles) + " scale " + V(itT.lossyScale));
                foreach (var c in ((Component)it).GetComponentsInChildren<Collider>(true))
                    Log("  collider " + c.GetIl2CppType().Name + " on " + c.name + " trigger? bounds c=" + V(c.bounds.center) + " size=" + V(c.bounds.size) + " layer " + c.gameObject.layer);
                try
                {
                    if (it.m_HighlightMeshRenderers != null)
                        foreach (var r in it.m_HighlightMeshRenderers) if (r != null) renderers.Add(r);
                }
                catch { /* ignore */ }
            }
            foreach (var r in t.GetComponentsInChildren<MeshRenderer>(true)) renderers.Add(r);

            var total = new Bounds();
            bool any = false;
            var seen = new HashSet<IntPtr>();
            foreach (var r in renderers)
            {
                if (!seen.Add(r.Pointer)) continue;
                var b = r.bounds;
                if (!any) { total = b; any = true; } else total.Encapsulate(b);
                var mf = r.GetComponent<MeshFilter>();
                var mesh = mf != null ? mf.sharedMesh : null;
                bool readable = false;
                try { readable = mesh != null && mesh.isReadable; } catch { /* stripped */ }
                Log("renderer " + PathOf(r.transform) + " mesh=" + (mesh != null ? mesh.name : "null") + " readable=" + readable
                    + " staticBatch=" + r.isPartOfStaticBatch + " bounds c=" + V(b.center) + " size=" + V(b.size)
                    + " pos=" + V(r.transform.position) + " euler=" + V(r.transform.eulerAngles) + " scale=" + V(r.transform.lossyScale));
                if (readable) DumpFaces(r.transform, mesh);
            }
            if (any) { _projectorCenter = total.center; _projectorRadius = total.extents.magnitude; Log("total bounds c=" + V(total.center) + " size=" + V(total.size)); }

            Log("== colliders near projector");
            foreach (var c in Physics.OverlapSphere(t.position, 12f, ~0, QueryTriggerInteraction.Collide))
                Log("  " + c.GetIl2CppType().Name + " " + c.name + " layer " + c.gameObject.layer + " c=" + V(c.bounds.center) + " size=" + V(c.bounds.size));
        }

        /// <summary>Groups the mesh's triangles into flat faces, in world space.</summary>
        private static void DumpFaces(Transform t, Mesh mesh)
        {
            var verts = mesh.vertices;
            var tris = mesh.triangles;
            var faces = new Dictionary<string, (float area, Vector3 sum, Vector3 n, Vector3 min, Vector3 max)>();
            for (int i = 0; i + 2 < tris.Length; i += 3)
            {
                Vector3 a = t.TransformPoint(verts[tris[i]]), b = t.TransformPoint(verts[tris[i + 1]]), c = t.TransformPoint(verts[tris[i + 2]]);
                var cross = Vector3.Cross(b - a, c - a);
                float area = cross.magnitude * 0.5f;
                if (area < 1e-5f) continue;
                var n = cross.normalized;
                float d = Vector3.Dot(n, a);
                string key = $"{Mathf.Round(n.x * 12)}|{Mathf.Round(n.y * 12)}|{Mathf.Round(n.z * 12)}|{Mathf.Round(d * 3)}";
                var centroid = (a + b + c) / 3f;
                if (!faces.TryGetValue(key, out var f)) f = (0, Vector3.zero, n, a, a);
                f.area += area; f.sum += centroid * area;
                f.min = Vector3.Min(Vector3.Min(Vector3.Min(f.min, a), b), c);
                f.max = Vector3.Max(Vector3.Max(Vector3.Max(f.max, a), b), c);
                faces[key] = f;
            }
            var list = new List<(float area, Vector3 sum, Vector3 n, Vector3 min, Vector3 max)>(faces.Values);
            list.Sort((x, y) => y.area.CompareTo(x.area));
            for (int i = 0; i < Mathf.Min(14, list.Count); i++)
            {
                var f = list[i];
                Log($"  face area={f.area:F3} normal={V(f.n)} center={V(f.sum / f.area)} min={V(f.min)} max={V(f.max)}");
            }
        }

        private static Color32[] Pixels(Vector3 eye, Vector3 target, out Vector3 targetOnScreen, int mask = -1)
        {
            const int w = 320, h = 180;
            var go = new GameObject("BendyVR_DumpCam");
            var cam = go.AddComponent<Camera>();
            cam.enabled = false;
            cam.fieldOfView = 80f;
            cam.nearClipPlane = 0.05f;
            cam.farClipPlane = 300f;
            cam.cullingMask = mask;
            if (mask != -1) { cam.clearFlags = CameraClearFlags.SolidColor; cam.backgroundColor = Color.black; }
            go.transform.SetPositionAndRotation(eye, Quaternion.LookRotation(target - eye, Vector3.up));
            var rt = new RenderTexture(w, h, 24, RenderTextureFormat.ARGB32);
            cam.targetTexture = rt;
            cam.Render();
            var prev = RenderTexture.active;
            RenderTexture.active = rt;
            var tex = new Texture2D(w, h, TextureFormat.RGBA32, false);
            tex.ReadPixels(new Rect(0, 0, w, h), 0, 0);
            RenderTexture.active = prev;
            var sp = cam.WorldToScreenPoint(target);
            targetOnScreen = new Vector3(sp.x, sp.y, sp.z);
            var px = tex.GetPixels32();
            var copy = new Color32[px.Length];
            for (int i = 0; i < px.Length; i++) copy[i] = px[i];
            cam.targetTexture = null;
            UnityEngine.Object.Destroy(rt); UnityEngine.Object.Destroy(tex); UnityEngine.Object.Destroy(go);
            return copy;
        }

        private static IEnumerator Shot(string name, Vector3 eye, Vector3 target)
        {
            yield return null;
            Exception failure = null;
            try
            {
                const int w = 960, h = 540;
                var go = new GameObject("BendyVR_DumpCam");
                var cam = go.AddComponent<Camera>();
                cam.enabled = false;
                cam.fieldOfView = 80f;
                cam.useOcclusionCulling = false;
                cam.nearClipPlane = 0.05f;
                cam.farClipPlane = 300f;
                cam.clearFlags = CameraClearFlags.SolidColor;
                cam.backgroundColor = new Color(0.25f, 0f, 0.25f);
                go.transform.SetPositionAndRotation(eye, Quaternion.LookRotation(target - eye, Vector3.up));
                var rt = new RenderTexture(w, h, 24, RenderTextureFormat.ARGB32);
                cam.targetTexture = rt;
                cam.Render();
                var prev = RenderTexture.active;
                RenderTexture.active = rt;
                var tex = new Texture2D(w, h, TextureFormat.RGBA32, false);
                tex.ReadPixels(new Rect(0, 0, w, h), 0, 0);
                tex.Apply();
                RenderTexture.active = prev;
                var px = tex.GetPixels32();
                var raw = new byte[(w * 3 + 1) * h];
                int o = 0;
                for (int y = h - 1; y >= 0; y--)
                {
                    raw[o++] = 0;
                    for (int x = 0; x < w; x++)
                    {
                        var c = px[y * w + x];
                        raw[o++] = c.r; raw[o++] = c.g; raw[o++] = c.b;
                    }
                }
                WritePng(Path.Combine(Dir, name + ".png"), w, h, raw);
                cam.targetTexture = null;
                UnityEngine.Object.Destroy(rt);
                UnityEngine.Object.Destroy(tex);
                UnityEngine.Object.Destroy(go);
                Log("shot " + name + " eye " + V(eye) + " target " + V(target));
            }
            catch (Exception e) { failure = e; }
            if (failure != null) Log("shot " + name + " failed: " + failure.Message);
        }

        private static void WritePng(string path, int w, int h, byte[] raw)
        {
            using var fs = File.Create(path);
            fs.Write(new byte[] { 0x89, 0x50, 0x4E, 0x47, 0x0D, 0x0A, 0x1A, 0x0A });
            var ihdr = new byte[13];
            WriteBE(ihdr, 0, w); WriteBE(ihdr, 4, h);
            ihdr[8] = 8; ihdr[9] = 2; // 8-bit RGB
            Chunk(fs, "IHDR", ihdr);
            using (var ms = new MemoryStream())
            {
                using (var z = new ZLibStream(ms, System.IO.Compression.CompressionLevel.Fastest, true)) z.Write(raw, 0, raw.Length);
                Chunk(fs, "IDAT", ms.ToArray());
            }
            Chunk(fs, "IEND", new byte[0]);
        }

        private static void WriteBE(byte[] b, int o, int v)
        {
            b[o] = (byte)(v >> 24); b[o + 1] = (byte)(v >> 16); b[o + 2] = (byte)(v >> 8); b[o + 3] = (byte)v;
        }

        private static void Chunk(Stream s, string type, byte[] data)
        {
            var len = new byte[4]; WriteBE(len, 0, data.Length);
            s.Write(len);
            var t = Encoding.ASCII.GetBytes(type);
            s.Write(t);
            s.Write(data);
            uint crc = 0xFFFFFFFF;
            foreach (var b in t) crc = Crc(crc, b);
            foreach (var b in data) crc = Crc(crc, b);
            crc ^= 0xFFFFFFFF;
            var c = new byte[4]; WriteBE(c, 0, (int)crc);
            s.Write(c);
        }

        private static uint Crc(uint crc, byte b)
        {
            crc ^= b;
            for (int k = 0; k < 8; k++) crc = (crc & 1) != 0 ? 0xEDB88320 ^ (crc >> 1) : crc >> 1;
            return crc;
        }
    }
}
