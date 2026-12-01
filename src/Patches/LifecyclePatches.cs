using System;
using BendyVR.VR;
using HarmonyLib;
using TMG.Core;
using TMG.UI;
using UnityEngine;

namespace BendyVR.Patches
{
    // ---------------------------------------------------------------- menu backdrop script suppression

    [HarmonyPatch(typeof(TMGMonoBehaviour), nameof(TMGMonoBehaviour.Awake))]
    internal static class TMGAwakePatch
    {
        private static bool Prefix(TMGMonoBehaviour __instance)
        {
            if (!MenuStage.SuppressingScripts) return true; // one bool check for every other Awake
            try
            {
                var go = ((Component)__instance).gameObject;
                if (go.scene.name != MenuStage.SuppressedScene) return true;
                ((Behaviour)__instance).enabled = false; // also prevents OnEnable/Start/Update
                return false;
            }
            catch { return true; }
        }
    }

    // ---------------------------------------------------------------- title screen -> CH1 projector stage

    [HarmonyPatch(typeof(TitleScreenController), nameof(TitleScreenController.InitController))]
    internal static class TitleInitPatch
    {
        private static void Postfix(TitleScreenController __instance)
        {
            try { MenuStage.Enter(__instance); } catch (Exception e) { ModLog.Error($"[VR] Menu stage: {e}"); }
        }
    }

    [HarmonyPatch(typeof(TitleScreenController), nameof(TitleScreenController.PlayIn))]
    internal static class TitlePlayInPatch
    {
        private static void Postfix(TitleScreenController __instance)
        {
            VRSystem.Fade(0.3f, 0f);
            if (!MenuStage.Active) { try { MenuStage.Enter(__instance); } catch { /* logged on init */ } }
            VRUI.OnButtonsChanged();
        }
    }

    [HarmonyPatch(typeof(TitleScreenController), nameof(TitleScreenController.LaunchChapter))]
    internal static class TitleLaunchPatch { private static void Prefix() => MenuStage.Exit("chapter launched"); }

    [HarmonyPatch(typeof(TitleScreenController), nameof(TitleScreenController.StartNewGame))]
    internal static class TitleNewGamePatch { private static void Prefix() => MenuStage.Exit("new game"); }

    [HarmonyPatch(typeof(TitleScreenController), nameof(TitleScreenController.OnDisposed))]
    internal static class TitleDisposedPatch
    {
        // Skipping the closing credits restarts the game with the old title screen still about: it goes only after
        // the new one is up, and must not take the new one's menu with it.
        private static void Prefix(TitleScreenController __instance)
        {
            if (!MenuStage.IsCurrentTitle(__instance)) return;
            bool was = MenuStage.Active;
            MenuStage.Exit("title disposed");
            if (was) VRCredits.TitleLost(); // after the unlock card: the game threw its new title away
        }
    }

    [HarmonyPatch(typeof(GameManager), nameof(GameManager.LoadScene))]
    internal static class GameLoadScenePatch { private static void Prefix() => MenuStage.Exit("the game loads a scene"); }

    // ---------------------------------------------------------------- player / camera binding

    [HarmonyPatch(typeof(PlayerController), nameof(PlayerController.InitOnComplete))]
    internal static class PlayerInitPatch
    {
        private static void Postfix(PlayerController __instance) => VRRig.BindPlayer(__instance);
    }

    [HarmonyPatch(typeof(PlayerController), nameof(PlayerController.OnDisposed))]
    internal static class PlayerDisposedPatch
    {
        private static void Prefix() => VRRig.UnbindPlayer();
    }

    [HarmonyPatch(typeof(GameCamera), nameof(GameCamera.InitOnComplete))]
    internal static class GameCameraInitPatch
    {
        private static void Postfix() => VRRig.RefreshSourceCamera();
    }

    [HarmonyPatch(typeof(PlayerController), nameof(PlayerController.PlayRespawnEffects))]
    internal static class PlayerRespawnPatch
    {
        private static void Postfix() => VRRig.Recenter();
    }

    // ---------------------------------------------------------------- developer tests never touch the player's saves

    [HarmonyPatch(typeof(GameDataManager), nameof(GameDataManager.Save), typeof(bool), typeof(bool))]
    internal static class TestSaveGuardPatch
    {
        private static bool Prefix() => !DevDump.Enabled || DevDump.AllowSave();
    }

    [HarmonyPatch(typeof(GameDataManager), nameof(GameDataManager.SaveAsync))]
    internal static class TestSaveAsyncGuardPatch
    {
        private static bool Prefix() => !DevDump.Enabled || DevDump.AllowSave();
    }

    // ---------------------------------------------------------------- pause menu

    [HarmonyPatch(typeof(GameManager), nameof(GameManager.Pause))]
    internal static class PausePatch
    {
        private static void Postfix()
        {
            VRUI.ConvertAllCanvases(); // the pause menu's canvas, straight away
            if (!MenuStage.Active) VRUI.SetMode(PanelMode.Pause);
            VRSystem.Fade(0.2f, 0f);
        }
    }

    [HarmonyPatch(typeof(GameManager), nameof(GameManager.PauseGame))]
    internal static class PauseGamePatch
    {
        private static void Postfix() { if (!MenuStage.Active) VRUI.SetMode(PanelMode.Pause); }
    }

    [HarmonyPatch(typeof(GameManager), nameof(GameManager.Unpause))]
    internal static class UnpausePatch
    {
        private static void Postfix() { if (!MenuStage.Active) VRUI.SetMode(PanelMode.Hud); }
    }

    [HarmonyPatch(typeof(GameManager), nameof(GameManager.UnpauseGame))]
    internal static class UnpauseGamePatch
    {
        private static void Postfix() { if (!MenuStage.Active) VRUI.SetMode(PanelMode.Hud); }
    }

    // ---------------------------------------------------------------- full-screen fades -> compositor fades

    [HarmonyPatch(typeof(GameManager), nameof(GameManager.ShowScreenBlocker))]
    internal static class ShowBlockerPatch
    {
        private static void Postfix(GameManager __instance, float duration, float delay)
        {
            VRSystem.FadeColorAfter(delay, Mathf.Max(0.05f, duration), 0, 0, 0, 1f);
            HideBlockerGraphics(__instance.m_ScreenBlockerController);
        }

        internal static void HideBlockerGraphics(ScreenBlockerController c)
        {
            // The blocker is a full-screen UI image; on a floating panel it would look like a black card.
            try
            {
                if (c == null) return;
                foreach (var g in c.GetComponentsInChildren<UnityEngine.UI.Graphic>(true)) g.canvasRenderer.cull = true;
            }
            catch { /* ignore */ }
        }
    }

    [HarmonyPatch(typeof(GameManager), nameof(GameManager.HideScreenBlocker))]
    internal static class HideBlockerPatch
    {
        /// <summary>The mod hides the game's blocker itself and sets the headset's fade on its own.</summary>
        internal static bool Quiet;
        private static void Postfix(float duration, float delay) { if (!Quiet) VRSystem.FadeColorAfter(delay, Mathf.Max(0.05f, duration), 0, 0, 0, 0f); }
    }

    [HarmonyPatch(typeof(GameManager), nameof(GameManager.ShowWhiteScreenBlocker))]
    internal static class ShowWhiteBlockerPatch
    {
        private static void Postfix(GameManager __instance, float duration, float delay)
        {
            VRSystem.FadeColorAfter(delay, Mathf.Max(0.05f, duration), 1, 1, 1, 1);
            ShowBlockerPatch.HideBlockerGraphics(__instance.m_ScreenWhiteBlockerController);
        }
    }

    [HarmonyPatch(typeof(GameManager), nameof(GameManager.HideWhiteScreenBlocker))]
    internal static class HideWhiteBlockerPatch
    {
        private static void Postfix(float duration, float delay)
        {
            VRSystem.FadeColorAfter(delay, Mathf.Max(0.05f, duration), 1, 1, 1, 0);
        }
    }

    // ---------------------------------------------------------------- UI canvases -> VR panel

    [HarmonyPatch(typeof(UIManager), nameof(UIManager.Init))]
    internal static class UIManagerInitPatch
    {
        private static void Postfix() => VRUI.ConvertAllCanvases();
    }

    /// <summary>
    /// Every game UI element (subtitles, item pick-ups, menus, prompts) runs this when it is created. Its canvas is
    /// moved onto the VR panel right then; waiting for the background check left new elements invisible for up to
    /// three seconds. The base method is long and specific to this class, so the hook cannot catch other code.
    /// </summary>
    [HarmonyPatch(typeof(BaseUIController), nameof(BaseUIController.InitController))]
    internal static class UIControllerCreatedPatch
    {
        private static void Postfix(BaseUIController __instance)
        {
            try
            {
                var canvas = ((Component)__instance).GetComponentInParent<Canvas>();
                if (canvas != null) VRUI.ConvertCanvas(canvas.rootCanvas);
                else VRUI.ConvertAllCanvases();
            }
            catch { /* destroyed */ }
        }
    }

    [HarmonyPatch(typeof(UILayer), nameof(UILayer.Create))]
    internal static class UILayerCreatePatch
    {
        private static void Postfix(UILayer __result)
        {
            try
            {
                var c = __result != null ? __result.GetComponentInParent<Canvas>() : null;
                if (c != null) VRUI.ConvertCanvas(c.rootCanvas);
                else VRUI.ConvertAllCanvases();
            }
            catch { VRUI.ConvertAllCanvases(); }
        }
    }
}
