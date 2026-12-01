using System;
using System.Collections;
using UnityEngine;
using UnityEngine.SceneManagement;

namespace BendyVR.VR
{
    /// <summary>
    /// Replaces the flat title-screen backdrop with the opening area of Chapter 1: the CH1 scene is
    /// loaded additively with all of the game's scripts suppressed, the viewer is placed facing the
    /// projector, and the title menu floats in front of them. Only the laser pointer works here.
    /// </summary>
    internal static class MenuStage
    {
        public const string BackdropScene = "CH1";

        public static bool Active { get; private set; }

        /// <summary>True while our additive CH1 is being activated: TMG scripts are blocked from waking.</summary>
        public static bool SuppressingScripts { get; private set; }

        private static bool _loading;
        private static Scene _scene;
        private static bool _sceneValid;
        private static ProjectorController _projector;
        private static Il2CppSystem.Collections.Generic.List<Transform> _wheels;

        private static IntPtr _title;

        /// <summary>The title screen the menu stands for (an old one can outlive a restart for a moment).</summary>
        public static bool IsCurrentTitle(TitleScreenController t)
        {
            try { return t == null || _title == IntPtr.Zero || t.Pointer == _title; } catch { return true; }
        }

        public static void Enter(TitleScreenController title)
        {
            BendyVRMod.EnsureCreated();
            if (VRRig.Root == null) return;
            try { _title = title != null ? title.Pointer : IntPtr.Zero; } catch { _title = IntPtr.Zero; }
            HideFlatBackdrop(title);
            VRUI.SetMode(PanelMode.World);
            Active = true;
            VRCustomHand.SetLook(VRCustomHand.Look.Cartoon); // back from the real world at the end

            if (_sceneValid && _scene.isLoaded) { Stage(); return; }
            if (_loading) return;

            // Until CH1 streams in the headset stays black (the menu showed for a while as a small panel in an empty
            // void); Stage() fades it in once the menu stands in its room. The menu is placed meanwhile all the same.
            VRSystem.BeginQuitBlack();
            VRRig.EnterMenuStage(new Vector3(0, 0, 0), Quaternion.identity);
            VRUI.PlaceInWorld(new Vector3(0, 1.45f, VRConfig.MenuDistance.Value), Quaternion.identity, VRConfig.MenuPanelWidth.Value);
            ModRunner.Start(LoadBackdrop());
        }

        public static void Exit(string why = "")
        {
            if (!Active) return;
            Active = false;
            _title = IntPtr.Zero;
            VRSystem.EndStartupBlack("menu left"); // left before it was staged: the game's own load takes over
            _projector = null; _wheels = null;
            VRRig.ExitMenuStage();
            VRUI.SetMode(PanelMode.Hud);
            VRUI.HideHudUntilPlay(); // the title menu is still drawn for a moment while the save starts loading
            if (_sceneValid && _scene.isLoaded)
            {
                try { SceneManager.UnloadSceneAsync(_scene); } catch { /* the game's own load will unload it */ }
            }
            _sceneValid = false;
        }

        private static void HideFlatBackdrop(TitleScreenController t)
        {
            try
            {
                if (t.m_BackgroundImages != null) foreach (var i in t.m_BackgroundImages) if (i != null) i.enabled = false;
                if (t.m_ForegroundImages != null) foreach (var i in t.m_ForegroundImages) if (i != null) i.enabled = false;
                if (t.m_BlackOutImage != null) t.m_BlackOutImage.enabled = false;
                if (t.m_LightFlickerImage != null) t.m_LightFlickerImage.enabled = false;
                if (t.m_FullFlickerImage != null) t.m_FullFlickerImage.enabled = false;
            }
            catch (Exception e) { ModLog.Warning($"[VR] Could not hide title backdrop: {e.Message}"); }
        }

        private static IEnumerator LoadBackdrop()
        {
            _loading = true;
            SuppressingScripts = true;
            AsyncOperation op = null;
            try { op = SceneManager.LoadSceneAsync(BackdropScene, LoadSceneMode.Additive); }
            catch (Exception e) { ModLog.Error($"[VR] Could not load menu backdrop: {e.Message}"); }

            if (op != null)
            {
                _scene = SceneManager.GetSceneByName(BackdropScene);
                _sceneValid = true;
                while (!op.isDone) yield return null;
                _scene = SceneManager.GetSceneByName(BackdropScene);
            }
            SuppressingScripts = false;
            _loading = false;

            if (op == null) { VRSystem.EndStartupBlack("menu backdrop failed"); yield break; }
            if (!Active)
            {
                // The menu was left while its room was still loading: the room goes too, or it stays with no menu in it.
                if (_scene.IsValid() && _scene.isLoaded) { try { SceneManager.UnloadSceneAsync(_scene); } catch { } }
                _sceneValid = false;
                yield break;
            }
            Neutralise();
            Stage();
        }

        /// <summary>Silences everything in the backdrop that could act on its own.</summary>
        private static void Neutralise()
        {
            foreach (var root in _scene.GetRootGameObjects())
            {
                foreach (var c in root.GetComponentsInChildren<Camera>(true)) c.enabled = false;
                foreach (var a in root.GetComponentsInChildren<AudioListener>(true)) a.enabled = false;
                foreach (var a in root.GetComponentsInChildren<AudioSource>(true)) { a.Stop(); a.enabled = false; }
                foreach (var e in root.GetComponentsInChildren<UnityEngine.EventSystems.EventSystem>(true)) e.enabled = false;
                foreach (var cv in root.GetComponentsInChildren<Canvas>(true)) cv.enabled = false;
            }
            try { SceneManager.SetActiveScene(_scene); } catch { /* lighting falls back to the title scene */ }
        }

        private static void Stage()
        {
            _projector = null;
            Transform start = null;
            foreach (var root in _scene.GetRootGameObjects())
            {
                if (_projector == null) _projector = root.GetComponentInChildren<ProjectorController>(true);
                if (start == null)
                {
                    var cc = root.GetComponentInChildren<ChapterController>(true);
                    if (cc != null) start = cc.m_ChapterStartPoint;
                }
            }

            Vector3 focus; Vector3 away;
            if (_projector != null)
            {
                focus = ProjectorFocus(_projector);
                try { _projector.SetEnableGameObjectsActive(true); } catch { /* cosmetic */ }
                try { _wheels = _projector.m_ProjectorWheels; } catch { _wheels = null; }
                away = start != null ? start.position - focus : -((Component)_projector).transform.forward;
            }
            else if (start != null)
            {
                ModLog.Warning("[VR] No projector found in CH1; using the chapter start point.");
                focus = start.position + start.forward * 3f;
                away = -start.forward;
            }
            else
            {
                ModLog.Warning("[VR] CH1 staging data missing; menu floats at the origin.");
                VRSystem.EndStartupBlack("menu staging data missing");
                return;
            }

            away.y = 0;
            if (away.sqrMagnitude < 1e-4f) away = Vector3.back;
            away.Normalize();

            float ws = VRRig.WorldScale;
            if (!FindViewerSpot(focus, away, ws, VRConfig.MenuSpotBack.Value, VRConfig.MenuSpotRight.Value, out var viewer, null))
                ModLog.Warning("[VR] No clear standing spot found near the projector; using the closest guess.");

            var toFocus = focus - viewer; toFocus.y = 0;
            var facing = Quaternion.LookRotation(toFocus.sqrMagnitude > 1e-4f ? toFocus : -away, Vector3.up);

            // Menu floats between the viewer and the projector, nudged sideways so the projector stays in view.
            var right = facing * Vector3.right;
            var eye = viewer + Vector3.up * VRConfig.PlayerEyeHeight.Value * ws;
            var panelPos = viewer + facing * Vector3.forward * (VRConfig.MenuDistance.Value * ws) + right * (VRConfig.MenuSideOffset.Value * ws)
                           + Vector3.up * (VRConfig.PlayerEyeHeight.Value - 0.2f) * ws;
            var toPanel = panelPos - viewer; toPanel.y = 0f;
            VRRig.EnterMenuStage(viewer, Quaternion.LookRotation(toPanel, Vector3.up)); // the menu is dead ahead
            var look = panelPos - eye; look.y *= 0.3f;
            VRUI.PlaceInWorld(panelPos, Quaternion.LookRotation(look, Vector3.up), VRConfig.MenuPanelWidth.Value * ws);
            ModLog.Msg($"[VR] Menu staged in CH1 at {viewer} (projector {(_projector != null ? "found" : "missing")}).");
            VRUpdater.TellIfInstalled();
            VRCredits.ForgetTimeline();
            VRSystem.EndStartupBlack("menu staged");
        }

        internal static void SetSuppress(bool on, string scene = BackdropScene)
        {
            SuppressingScripts = on;
            SuppressedScene = scene;
        }

        /// <summary>The scene whose scripts are being kept asleep.</summary>
        internal static string SuppressedScene { get; private set; } = BackdropScene;

        /// <summary>The visible projector. Its controller's own transform is an empty pivot far away, by the door.</summary>
        internal static Vector3 ProjectorFocus(ProjectorController p)
        {
            foreach (var r in ((Component)p).GetComponentsInChildren<MeshRenderer>(true))
                if (r.name == "Projector") return r.bounds.center;
            return ((Component)p).transform.position;
        }

        /// <summary>
        /// Finds a floor spot near the wanted position (back and to the right of the projector) that is really inside
        /// the room: solid floor at the room's level, a ceiling overhead, clear space all around at chest and eye
        /// height, and an unobstructed view of the projector. Back faces count, because room walls are one-sided.
        /// </summary>
        internal static bool FindViewerSpot(Vector3 focus, Vector3 away, float ws, float back, float right, out Vector3 spot, System.Text.StringBuilder log)
        {
            away.y = 0; away.Normalize();
            var side = Vector3.Cross(Vector3.up, -away).normalized;
            var wanted = away * back + side * right;
            float wantedDist = wanted.magnitude * ws;
            var wantedDir = wanted.normalized;

            bool backfaces = Physics.queriesHitBackfaces;
            Physics.queriesHitBackfaces = true;
            try
            {
                float baseFloor = RoomFloor(focus, ws);
                log?.AppendLine($"room floor y={baseFloor:F2}, wanted distance {wantedDist:F2}");

                float[] angles = { 0, 15, -15, 30, -30, 45, -45, 60, -60, 90, -90, 120, -120, 150, -150, 180 };
                float[] scales = { 1f, 0.85f, 0.7f, 0.55f, 0.42f, 0.3f };
                foreach (var scale in scales)
                    foreach (var angle in angles)
                    {
                        var dir = Quaternion.Euler(0, angle, 0) * wantedDir;
                        var p = focus + dir * (wantedDist * scale);
                        string why = CheckSpot(p, focus, baseFloor, ws, out var floorPoint);
                        log?.AppendLine($"  scale {scale:F2} angle {angle,5:F0} at ({p.x:F2}, {p.z:F2}): {why ?? "OK"}");
                        if (why != null) continue;
                        spot = floorPoint;
                        return true;
                    }
                spot = focus + wantedDir * (wantedDist * 0.42f);
                spot.y = baseFloor;
                return false;
            }
            finally { Physics.queriesHitBackfaces = backfaces; }
        }

        /// <summary>The lowest floor found in a ring around the projector (it stands on a raised platform).</summary>
        private static float RoomFloor(Vector3 focus, float ws)
        {
            float best = focus.y;
            bool any = false;
            for (int i = 0; i < 12; i++)
            {
                var dir = Quaternion.Euler(0, i * 30f, 0) * Vector3.forward;
                var from = focus + dir * (1.2f * ws) + Vector3.up * (0.6f * ws);
                if (Physics.Raycast(from, Vector3.down, out var hit, 4f * ws, ~0, QueryTriggerInteraction.Ignore))
                {
                    if (!any || hit.point.y < best) best = hit.point.y;
                    any = true;
                }
            }
            return best;
        }

        /// <summary>Returns null when the spot is good, otherwise why it is not.</summary>
        private static string CheckSpot(Vector3 p, Vector3 focus, float baseFloor, float ws, out Vector3 floorPoint)
        {
            floorPoint = p;
            var top = new Vector3(p.x, baseFloor + 1.2f * ws, p.z);
            if (Physics.CheckSphere(top, 0.15f * ws, ~0, QueryTriggerInteraction.Ignore)) return "inside geometry";
            if (!Physics.Raycast(top, Vector3.down, out var floor, 2.5f * ws, ~0, QueryTriggerInteraction.Ignore)) return "no floor";
            if (Mathf.Abs(floor.point.y - baseFloor) > 0.3f * ws) return $"floor at wrong level ({floor.point.y:F2})";
            floorPoint = floor.point;

            float eyeH = 1.65f * ws;
            var eye = floor.point + Vector3.up * eyeH;
            if (!Physics.Raycast(top, Vector3.up, 5f * ws, ~0, QueryTriggerInteraction.Ignore)) return "no ceiling";
            if (Physics.Raycast(floor.point + Vector3.up * 0.2f * ws, Vector3.up, eyeH, ~0, QueryTriggerInteraction.Ignore)) return "low ceiling";

            float clearance = 0.75f * ws;
            for (int i = 0; i < 8; i++)
            {
                var d = Quaternion.Euler(0, i * 45f, 0) * Vector3.forward;
                if (Physics.Raycast(floor.point + Vector3.up * 1.0f * ws, d, clearance, ~0, QueryTriggerInteraction.Ignore)) return "wall too close (chest)";
                if (Physics.Raycast(eye, d, clearance, ~0, QueryTriggerInteraction.Ignore)) return "wall too close (eyes)";
            }

            // The projector must be visible; hits on the projector itself (close to it) do not count.
            var look = focus + Vector3.up * 0.6f * ws;
            float dist = Vector3.Distance(eye, look);
            if (Physics.Raycast(eye, (look - eye) / dist, out var block, dist, ~0, QueryTriggerInteraction.Ignore) && block.distance < dist - 2f * ws)
                return "projector blocked";
            return null;
        }

        /// <summary>Spins the projector reels while the menu is up (cosmetic, a handful of transforms).</summary>
        public static void Update()
        {
            if (!Active || _wheels == null) return;
            float d = 90f * Time.unscaledDeltaTime;
            for (int i = 0; i < _wheels.Count; i++)
            {
                var w = _wheels[i];
                if (w != null) w.Rotate(Vector3.right, d, Space.Self);
            }
        }

        public static void OnSceneUnloaded(string name)
        {
            if (name != BackdropScene || !_sceneValid) return;
            bool still;
            try { still = _scene.isLoaded; } catch { still = false; }
            if (!still) { _sceneValid = false; _projector = null; _wheels = null; }
        }
    }
}
