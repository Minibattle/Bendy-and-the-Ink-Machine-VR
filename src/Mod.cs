using System;
using System.Linq;
using System.Reflection;
using BendyVR.Settings;
using BendyVR.VR;
using BepInEx;
using BepInEx.Unity.IL2CPP;
using HarmonyLib;
using Il2CppInterop.Runtime;
using UnityEngine;
using UnityEngine.Events;
using UnityEngine.SceneManagement;

namespace BendyVR
{
    [BepInPlugin("bendyvr", "BendyVR", VRUpdater.Version)]
    public sealed class BendyVRMod : BasePlugin
    {
        private static bool _vr;
        private static bool _dump;
        private static bool _created;
        private static float _nextMaintenance;
        internal static Harmony HarmonyInstance;

        public override void Load()
        {
            ModLog.Source = Log;
            HarmonyInstance = new Harmony("bendyvr");
            AddComponent<ModRunner>();
            SceneManager.sceneLoaded += DelegateSupport.ConvertDelegate<UnityAction<Scene, LoadSceneMode>>(
                new Action<Scene, LoadSceneMode>((scene, _) => OnSceneWasLoaded(scene)));
            SceneManager.sceneUnloaded += DelegateSupport.ConvertDelegate<UnityAction<Scene>>(
                new Action<Scene>(scene => OnSceneWasUnloaded(scene)));

            VRConfig.Init(Config);
            ConsoleWindow.Apply(VRConfig.ShowConsole.Value);
            if (!VRConfig.Enabled.Value)
            {
                ModLog.Msg("VR disabled in BepInEx/config/BendyVR.cfg ([BendyVR] Enabled = false).");
                return;
            }

            if (!DevDump.Enabled) VRUpdater.Start(); // off the main thread; installs for the next launch

            if (DevDump.Enabled)
            {
                LoadTestHarness();
                return;
            }

            if (System.IO.File.Exists(System.IO.Path.Combine(ModPaths.Data, "BendyVR_patchtest")))
            {
                // Developer check: verify every patch target resolves against this game build, then undo.
                ApplyPatches();
                HarmonyInstance.UnpatchSelf();
                ModLog.Msg("Patch test complete; patches removed.");
                return;
            }

            if (!VRSystem.Init()) return;
            VRInput.Init();
            VRPrefs.Init();
            Settings.CursorFreedom.Install(); // the desktop mouse stays free: never locked to the window or hidden
            _vr = true;

            ApplyPatches();
            Application.runInBackground = true; // keep rendering when the desktop window loses focus
            IgnoreFlatInput();
            EnforceFramePacing();
            Trace.StartWatchdog();
        }

        /// <summary>
        /// Developer tool: no headset, no gameplay patches, only the script suppression the backdrop needs.
        /// </summary>
        private static void LoadTestHarness()
        {
            VRPrefs.Init(); // the test copy of the VR settings file: tests never touch the player's settings
            HarmonyInstance.CreateClassProcessor(typeof(Patches.TMGAwakePatch)).Patch();
            HarmonyInstance.CreateClassProcessor(typeof(Patches.TestSaveGuardPatch)).Patch();
            HarmonyInstance.CreateClassProcessor(typeof(Patches.TestSaveAsyncGuardPatch)).Patch();
            if (DevDump.FlagHas("allpatches"))
            {
                ApplyPatches(); // every hook live, to catch hooks that misbehave while the game starts and loads
            }
            else if (DevDump.WantsScreenPatches)
                foreach (var t in ScreenTestPatches)
                    HarmonyInstance.CreateClassProcessor(t).Patch();
            _dump = true;
            Application.runInBackground = true; // a test keeps going while another window has focus
        }

        /// <summary>The hooks a screen test needs: the levers, panels and overlays it photographs.</summary>
        private static readonly Type[] ScreenTestPatches =
        {
            typeof(Patches.SlideLeverInitPatch), typeof(Patches.SlideLeverActivatePatch), typeof(Patches.SlideLeverCompletePatch),
            typeof(Patches.SlideLeverResetPatch), typeof(Patches.SlideLeverDoResetPatch),
            typeof(Patches.VolumetricEyeProjectionPatch), typeof(Patches.PoolBallPatch), typeof(Patches.GateSwitchTouchPatch),
            typeof(Patches.HurtBorderPatch), typeof(Patches.HurtBorderShownPatch), typeof(Patches.VisionEffectStereoPatch),
            typeof(Patches.IntroNoteShownPatch), typeof(Patches.IntroNoteHiddenPatch),
            typeof(Patches.LoaderShownPatch), typeof(Patches.LoaderDisposedPatch), typeof(Patches.LoaderSceneStartPatch),
            typeof(Patches.ChapterTitleShownPatch), typeof(Patches.ChapterTitlePlayInPatch), typeof(Patches.ChapterTitleDisposedPatch),
        };

        /// <summary>In VR only the controllers count: the gamepad library is switched off.</summary>
        private static void IgnoreFlatInput()
        {
            try { InControl.InputManager.Enabled = false; }
            catch (Exception e) { ModLog.Warning($"[VR] Could not switch off the gamepad: {e.Message}"); }
        }

        /// <summary>Mouse clicks on menus go through Unity's input modules; the laser does not need them.</summary>
        private static void SilenceMouse()
        {
            try
            {
                foreach (var m in UnityEngine.Object.FindObjectsOfType<UnityEngine.EventSystems.BaseInputModule>())
                    if (m.enabled) m.enabled = false;
            }
            catch { /* none yet */ }
        }

        private static void ApplyPatches()
        {
            int ok = 0, failed = 0;
            var types = Assembly.GetExecutingAssembly().GetTypes()
                .Where(t => t.GetCustomAttributes(typeof(HarmonyPatch), false).Length > 0);
            foreach (var t in types)
            {
                try { HarmonyInstance.CreateClassProcessor(t).Patch(); ok++; }
                catch (Exception e)
                {
                    failed++;
                    ModLog.Warning($"Patch {t.Name} failed: {e.InnerException?.Message ?? e.Message}");
                }
            }
            ModLog.Msg($"Applied {ok} patches ({failed} failed).");
        }

        private const int MinPixelLights = 10;
        private const float MaxShadowDistance = 80f;   // about 26 m in the headset's scale
        private const float MaintenanceSeconds = 3f;   // these scans search the whole scene

        internal static void EnforceFramePacing()
        {
            if (!_vr) return;
            QualitySettings.vSyncCount = 0;
            Application.targetFrameRate = -1; // WaitGetPoses throttles to the headset's refresh rate
            // Levels hold well over a hundred lights; the lower presets drop the ones lighting a surface.
            if (QualitySettings.pixelLightCount < MinPixelLights) QualitySettings.pixelLightCount = MinPixelLights;
            if (QualitySettings.shadowDistance > MaxShadowDistance) QualitySettings.shadowDistance = MaxShadowDistance;
        }

        /// <summary>The game's own quality menu can undo the settings above.</summary>
        private static bool FramePacingDrifted() =>
            QualitySettings.vSyncCount != 0 || QualitySettings.pixelLightCount < MinPixelLights || QualitySettings.shadowDistance > MaxShadowDistance;

        internal static void EnsureCreated()
        {
            if (_created) { RestoreDestroyedRig(); return; }
            _created = true;
            try
            {
                var api = SystemInfo.graphicsDeviceType;
                if (api != UnityEngine.Rendering.GraphicsDeviceType.Direct3D11)
                    ModLog.Warning($"[VR] Graphics API is {api}; only Direct3D11 eye submission is supported.");
                Trace.Step("create: rig");
                VRRig.Create();
                Trace.Step("create: ui");
                VRUI.Create();
                Trace.Step("create: hands");
                VRHands.Create();
                if (VRConfig.SkipIntro.Value) VRSystem.BeginStartupBlack();
                ModLog.Msg("[VR] Rig created.");
            }
            catch (Exception e)
            {
                ModLog.Error($"[VR] Failed to create rig, disabling VR: {e}");
                _vr = false;
                try { HarmonyInstance.UnpatchSelf(); } catch { /* ignore */ }
                VRSystem.Shutdown();
            }
        }

        /// <summary>Quitting to the menu restarts the game, which destroys every persistent object, the VR rig included.</summary>
        private static void RestoreDestroyedRig()
        {
            if (VRRig.Root != null) return;
            // Each part on its own: one failing must not leave the player without hands.
            bool ok = true;
            try { VRRig.Create(); } catch (Exception e) { ok = false; ModLog.Error($"[VR] Could not rebuild the rig: {e}"); }
            try { VRUI.Create(); } catch (Exception e) { ok = false; ModLog.Error($"[VR] Could not rebuild the panels: {e}"); }
            try { VRHands.Create(); } catch (Exception e) { ok = false; ModLog.Error($"[VR] Could not rebuild the hands: {e}"); }
            try { VRUI.SetMode(PanelMode.Hud); } catch (Exception e) { ok = false; ModLog.Error($"[VR] Could not reset the panel: {e}"); }
            if (VRSystem.HoldBlack) try { VRUI.SetVeil(0f, 0, 0, 0, 1f); } catch { } // still on the way to the menu: black
            if (ok) ModLog.Msg("[VR] Rig rebuilt after the game restarted.");
        }

        private static void OnSceneWasLoaded(Scene scene)
        {
            string sceneName = scene.name;
            Trace.Step("scene loaded " + sceneName);
            if (_dump) { DevDump.Start(); return; }
            if (!_vr) return;
            if (VRRestart.OnSceneLoaded(sceneName)) return; // the end of the game: restarting it
            if (VREnding.IsEndingScene(scene)) return; // the ending's chapter 1, asleep behind the apartment door
            EnsureCreated();
            if (!_vr) return;
            Trace.Step("scene: canvases " + sceneName);
            VRUI.ConvertAllCanvases();
            Trace.Step("scene: hands");
            VRHands.OnSceneLoaded();
            Trace.Step("scene: props");
            VRRegularInteractables.RegisterSceneProps(scene);
            VREnemyBodies.AddTrashCans(scene);
            VRHitMarks.AddDecalCards(scene);
            VRSwitches.OnSceneLoaded(scene);
            VRChapter3Tasks.OnSceneLoaded(scene);
            VRChapter3.OnSceneLoaded();
            VRLaterChapters.OnSceneLoaded(scene);
            VRPerformance.OnSceneLoaded(scene);
            VRPostEffects.OnSceneLoaded();
            VRSceneOptimizations.OnSceneLoaded();
            Trace.Step("scene: camera");
            VRRig.RefreshSourceCamera();
            EnforceFramePacing();
            Trace.Step("scene: done");
        }

        private static void OnSceneWasUnloaded(Scene scene)
        {
            if (!_vr) return;
            string sceneName = scene.name;
            // The ending's sleeping chapter 1 going away: none of the mod's scene setup was ever done for it, and
            // tidying up here would undo what is set for the apartment you are still in (its stop on turning).
            if (VREnding.IsOwnChapter1(scene)) return;
            MenuStage.OnSceneUnloaded(sceneName);
            VREnding.OnSceneUnloaded(sceneName);
            VRRig.OnSceneUnloaded();
            VRValves.OnSceneUnloaded();
            VRRegularInteractables.OnSceneUnloaded();
            VRPhysicalButtons.OnSceneUnloaded();
            VRHingedLids.OnSceneUnloaded();
            VRItemDock.OnSceneUnloaded();
            VRLevers.OnSceneUnloaded();
            VRDarts.OnSceneUnloaded();
            VRTriggers.OnSceneUnloaded();
            VRDoors.OnSceneUnloaded();
            VRTouchables.OnSceneUnloaded();
            VRChapter3Tasks.OnSceneUnloaded();
            VRWeapon.OnSceneUnloaded();
            VRTied.End("level unloaded");
            VRFlashlight.OnSceneUnloaded();
            VRSeeingTool.OnSceneUnloaded();
            VRBoat.OnSceneUnloaded();
            VRClosets.OnSceneUnloaded();
            VRChapter3.OnSceneUnloaded();
            VRSlides.OnSceneUnloaded();
            VRLaterChapters.OnSceneUnloaded();
            VRCarnival.OnSceneUnloaded();
            VRInkMaker.OnSceneUnloaded();
        }

        // Markers around the game's own part of the frame, so that a freeze report says which part it stopped in.
        internal static void OnUpdate() { if (_vr) Trace.Step("frame: game update"); }
        internal static void OnFixedUpdate() { if (_vr) Trace.Step("frame: physics step"); }

        internal static void OnLateUpdate()
        {
            if (!_vr) return;
            EnsureCreated();
            if (!_vr) return;

            try
            {
                Trace.Step("late: begin");
                VRRig.LateUpdate();
                Trace.Step("late: stage");
                MenuStage.Update();
                Trace.Step("late: end");
            }
            catch (Exception e)
            {
                ModLog.Error($"[VR] Frame error: {e}");
            }

            // Housekeeping every few seconds: catch canvases and cameras the game made outside the hooks we have.
            if (Time.unscaledTime >= _nextMaintenance)
            {
                _nextMaintenance = Time.unscaledTime + MaintenanceSeconds;
                Trace.Step("maintenance");
                try { Maintenance(); } catch (Exception e) { ModLog.Warning($"[VR] Maintenance: {e.Message}"); }
            }
        }

        private static void Maintenance()
        {
            Trace.Step("maint: ui");
            SilenceMouse();
            VRUI.MaintenanceTick();
            Trace.Step("maint: camera");
            VRRig.RefreshSourceCamera();

            Trace.Step("maint: allCameras");
            SwitchOffStrayCameras();
            VRSystem.SyncFadeWithBlockers();
            VRLaterChapters.KeepRunSpeed();
            VRSystem.CheckStartupBlackTimeout();
            Trace.Step("maint: pacing");
            if (FramePacingDrifted()) EnforceFramePacing();
            Trace.Step("maint: done");
        }

        /// <summary>Any other camera drawing to the (unseen) window just wastes GPU time.</summary>
        private static void SwitchOffStrayCameras()
        {
            var cams = UnityEngine.Object.FindObjectsOfType<Camera>(); // Camera.allCameras crashes coreclr in this build
            Trace.Step("maint: loop");
            for (int i = 0; i < cams.Length; i++)
            {
                var c = cams[i];
                if (c == null) continue;
                if (c.name == "InvisibleCam") { ShrinkWatcher(c); continue; } // story events use it to tell when the player sees their triggers
                if (c.targetTexture != null) continue;
                if (VRRig.IsSourceCamera(c)) continue;
                c.enabled = false;
            }
        }

        private static RenderTexture _watcherTexture;

        /// <summary>
        /// The game's InvisibleCam only has to see (what it sees tells story events the player has looked at
        /// something), yet it drew a full-size deferred frame to the window every frame. It now draws into a tiny
        /// picture of the same shape with the simple renderer, which sees exactly the same things.
        /// </summary>
        internal static void ShrinkWatcher(Camera c)
        {
            try
            {
                if (c.targetTexture != null && c.targetTexture == _watcherTexture) return;
                if (_watcherTexture == null)
                {
                    float aspect = Screen.height > 0 ? (float)Screen.width / Screen.height : 16f / 9f;
                    _watcherTexture = new RenderTexture(128, Mathf.Max(16, Mathf.RoundToInt(128 / aspect)), 16) { name = "BendyVR_Watcher", hideFlags = HideFlags.DontUnloadUnusedAsset };
                    _watcherTexture.Create();
                }
                c.targetTexture = _watcherTexture;
                c.renderingPath = RenderingPath.Forward;
                c.allowHDR = false;
                c.allowMSAA = false;
                ModLog.Msg("[VR] The game's watcher camera now draws a tiny picture instead of a full frame.");
            }
            catch (Exception e) { ModLog.Warning($"[VR] Watcher camera: {e.Message}"); }
        }

        internal static void OnApplicationQuit()
        {
            VRPrefs.Flush();
            VRPrefs.LeaveFlatQuality();
            VRSystem.Shutdown(true);
        }
    }
}
