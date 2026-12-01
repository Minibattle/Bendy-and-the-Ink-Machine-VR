using System;
using BendyVR.Settings;
using BendyVR.VR;
using HarmonyLib;
using TMG.Data;
using UnityEngine;

namespace BendyVR.Patches
{
    // ---------------------------------------------------------------- forced-off options (belt and braces for cached values)

    [HarmonyPatch(typeof(PlayerSettings), nameof(PlayerSettings.Crosshair), MethodType.Getter)]
    internal static class CrosshairGetPatch { private static void Postfix(ref bool __result) => __result = false; }

    [HarmonyPatch(typeof(PlayerSettings), nameof(PlayerSettings.ViewBobbing), MethodType.Getter)]
    internal static class BobbingGetPatch { private static void Postfix(ref bool __result) => __result = false; }

    [HarmonyPatch(typeof(PlayerSettings), nameof(PlayerSettings.ViewSwaying), MethodType.Getter)]
    internal static class SwayingGetPatch { private static void Postfix(ref bool __result) => __result = false; }

    [HarmonyPatch(typeof(PlayerSettings), nameof(PlayerSettings.MotionBlur), MethodType.Getter)]
    internal static class MotionBlurGetPatch { private static void Postfix(ref bool __result) => __result = false; }

    [HarmonyPatch(typeof(PlayerSettings), nameof(PlayerSettings.DoF), MethodType.Getter)]
    internal static class DofGetPatch { private static void Postfix(ref bool __result) => __result = false; }

    [HarmonyPatch(typeof(PlayerSettings), nameof(PlayerSettings.VSync), MethodType.Getter)]
    internal static class VSyncGetPatch { private static void Postfix(ref bool __result) => __result = false; }

    [HarmonyPatch(typeof(PlayerSettings), nameof(PlayerSettings.currentQuality), MethodType.Setter)]
    internal static class QualitySetPatch
    {
        // Quality presets can re-enable vsync; the compositor must pace frames instead.
        private static void Postfix() => BendyVRMod.EnforceFramePacing();
    }

    // ---------------------------------------------------------------- options menu: hide VR-irrelevant rows, rename Advanced

    internal static class OptionsMenuVR
    {
        public const string VrGraphicsLabel = "VR Graphics";

        private static readonly string[] HiddenSettings =
        {
            "CROSSHAIR", "VIEW_BOBBING", "VIEW_SWAYING", "SETTINGS_CAMERA", "INVERTED",
        };

        private static readonly string[] HiddenAdvanced =
        {
            "MOTION_BLUR", "ADVANCED_DOF", "ADVANCED_VSYNC", "ADVANCED_RESOLUTION", "ADVANCED_FULLSCREEN",
        };

        // The game's own term is misspelt "ADVNACED_QUALITY".
        private static readonly string[] KeptAdvanced = { "QUALITY", "BENDYVR" };

        private static bool Matches(string term, string[] list)
        {
            if (string.IsNullOrEmpty(term)) return false;
            var t = term.ToUpperInvariant();
            foreach (var h in list) if (t.Contains(h)) return true;
            return false;
        }

        /// <summary>
        /// Hides rows by deactivating them (never removing them) so the game's index-based option
        /// handling keeps working. Category headers left with no visible rows are hidden too.
        /// </summary>
        public static void Filter(Transform parent, string[] hidden, string[] keepOnly = null)
        {
            if (parent == null) return;
            GameObject currentCategory = null;
            bool categoryHasVisible = false;
            int hiddenCount = 0;

            void CloseCategory()
            {
                if (currentCategory != null && !categoryHasVisible) currentCategory.SetActive(false);
            }

            for (int i = 0; i < parent.childCount; i++)
            {
                var child = parent.GetChild(i);
                var cat = child.GetComponent<MenuItemCategory>();
                if (cat != null)
                {
                    CloseCategory();
                    currentCategory = child.gameObject;
                    categoryHasVisible = false;
                    string term = null;
                    try { term = cat.m_Localize != null ? cat.m_Localize.Term : null; } catch { /* ignore */ }
                    if (Matches(term, hidden)) { child.gameObject.SetActive(false); currentCategory = null; }
                    continue;
                }

                var opt = child.GetComponent<MenuItemOption>();
                if (opt == null) continue;
                string label = null;
                try { label = opt.m_labelTerm; } catch { /* ignore */ }
                bool hide = keepOnly != null ? !Matches(label, keepOnly) : Matches(label, hidden);
                if (hide) { child.gameObject.SetActive(false); hiddenCount++; }
                else if (child.gameObject.activeSelf) categoryHasVisible = true;
            }
            CloseCategory();
        }

        public static void RenameAdvanced(OptionsMenuController c)
        {
            try
            {
                var btn = c.m_AdvancedBtn;
                if (btn == null) return;
                if (btn.m_Label != null) ((Behaviour)btn.m_Label).enabled = false; // stop I2 re-localising it
                if (btn.m_LabelUGUI != null) btn.m_LabelUGUI.text = VrGraphicsLabel;

                // The advanced page may carry its own "Advanced" heading.
                var parent = c.m_AdvancedMenu != null ? c.m_AdvancedMenu.transform : null;
                if (parent == null) return;
                foreach (var cat in parent.GetComponentsInChildren<MenuItemCategory>(true))
                {
                    string term = cat.m_Localize != null ? cat.m_Localize.Term : null;
                    if (term != null && term.ToUpperInvariant().Contains("MENU_ADVANCED"))
                    {
                        ((Behaviour)cat.m_Localize).enabled = false;
                        cat.m_Category.text = VrGraphicsLabel;
                    }
                }
                foreach (var tmp in parent.GetComponentsInChildren<TMPro.TextMeshProUGUI>(true))
                {
                    var txt = tmp.text;
                    if (txt != null && txt.Trim().Equals("ADVANCED", StringComparison.OrdinalIgnoreCase))
                        tmp.text = VrGraphicsLabel;
                }
            }
            catch (Exception e) { ModLog.Warning($"[VR] Could not rename Advanced: {e.Message}"); }
        }

        /// <summary>
        /// Catches the "Advanced" button wherever it is shown (title options, pause options), whatever re-localised
        /// it. Called from the laser's button refresh, i.e. only while a menu is open, at most twice a second.
        /// </summary>
        public static void RenameIfAdvanced(TMG.UI.Controls.BaseUIButton b)
        {
            try
            {
                var mib = ((Component)b).GetComponentInParent<MenuItemButton>();
                var label = mib != null ? mib.m_LabelUGUI : null;
                if (label == null) return;
                string term = null;
                try { term = mib.m_Label != null ? mib.m_Label.Term : null; } catch { /* ignore */ }
                string txt = label.text ?? "";
                bool isAdvanced = (term != null && term.ToUpperInvariant().Contains("ADVANCED"))
                                  || txt.Trim().Equals("ADVANCED", StringComparison.OrdinalIgnoreCase);
                if (!isAdvanced || txt == VrGraphicsLabel) return;
                foreach (var loc in ((Component)label).GetComponents<I2.Loc.Localize>()) ((Behaviour)loc).enabled = false;
                if (mib.m_Label != null) ((Behaviour)mib.m_Label).enabled = false;
                label.text = VrGraphicsLabel;
            }
            catch { /* cosmetic */ }
        }

        public static void FilterSettings(OptionsMenuController c) => Filter(c.m_SettingsMenuParent, HiddenSettings);
        public static void FilterAdvanced(OptionsMenuController c) => Filter(c.m_AdvancedMenuParent, HiddenAdvanced, KeptAdvanced);
    }

    [HarmonyPatch(typeof(OptionsMenuController), nameof(OptionsMenuController.GenerateSettingsMenu))]
    internal static class GenerateSettingsPatch
    {
        private static void Postfix(OptionsMenuController __instance)
        {
            TurnOptions.Build(__instance);
            OptionsMenuVR.FilterSettings(__instance);
        }
    }

    [HarmonyPatch(typeof(OptionsMenuController), nameof(OptionsMenuController.GenerateAdvancedMenu))]
    internal static class GenerateAdvancedPatch
    {
        private static void Postfix(OptionsMenuController __instance)
        {
            ToggleOption.BuildAll(__instance);
            OptionsMenuVR.FilterAdvanced(__instance);
            OptionsMenuVR.RenameAdvanced(__instance);
        }
    }

    [HarmonyPatch(typeof(OptionsMenuController), nameof(OptionsMenuController.GenerateOptionsMenu))]
    internal static class GenerateOptionsPatch
    {
        private static void Postfix(OptionsMenuController __instance) => OptionsMenuVR.RenameAdvanced(__instance);
    }

    [HarmonyPatch(typeof(OptionsMenuController), nameof(OptionsMenuController.RefreshAllText))]
    internal static class RefreshTextPatch
    {
        private static void Postfix(OptionsMenuController __instance) => OptionsMenuVR.RenameAdvanced(__instance);
    }

    [HarmonyPatch(typeof(OptionsMenuController), nameof(OptionsMenuController.ShowOptionsMenu))]
    internal static class ShowOptionsPatch
    {
        private static void Postfix(OptionsMenuController __instance) { VRUI.ConvertAllCanvases(); OptionsMenuVR.RenameAdvanced(__instance); VRUI.OnButtonsChanged(); }
    }

    [HarmonyPatch(typeof(OptionsMenuController), nameof(OptionsMenuController.ShowSettingsMenu))]
    internal static class ShowSettingsPatch
    {
        private static void Postfix(OptionsMenuController __instance) { OptionsMenuVR.FilterSettings(__instance); VRUI.OnButtonsChanged(); }
    }

    [HarmonyPatch(typeof(OptionsMenuController), nameof(OptionsMenuController.ShowAdvancedMenu))]
    internal static class ShowAdvancedPatch
    {
        private static void Postfix(OptionsMenuController __instance)
        {
            OptionsMenuVR.FilterAdvanced(__instance);
            OptionsMenuVR.RenameAdvanced(__instance);
            VRUI.OnButtonsChanged();
        }
    }

    // ---------------------------------------------------------------- crosshair and camera motion

    [HarmonyPatch(typeof(GameManager), nameof(GameManager.ShowCrosshair))]
    internal static class ShowCrosshairPatch { private static bool Prefix() => false; }

    [HarmonyPatch(typeof(MainCrosshairController), nameof(MainCrosshairController.Show))]
    internal static class CrosshairShowPatch { private static bool Prefix() => false; }

    [HarmonyPatch(typeof(MainCrosshairController), nameof(MainCrosshairController.PlayIn))]
    internal static class CrosshairPlayInPatch
    {
        private static void Postfix(MainCrosshairController __instance)
        {
            try { if (__instance.m_Crosshair != null) __instance.m_Crosshair.enabled = false; } catch { /* ignore */ }
        }
    }

    [HarmonyPatch(typeof(CameraMovements), nameof(CameraMovements.Sway))]
    internal static class SwayPatch { private static bool Prefix() => false; }

    [HarmonyPatch(typeof(FirstPersonHeadBob), nameof(FirstPersonHeadBob.UpdateCameraPosition))]
    internal static class HeadBobPatch { private static bool Prefix() => false; }

    [HarmonyPatch(typeof(PlayerController), nameof(PlayerController.SetCameraSway))]
    internal static class SetSwayPatch
    {
        // A very short method that may be shared with other classes: only the player's sway is forced off.
        private static void Prefix(PlayerController __instance, ref bool active)
        {
            if (__instance != null && __instance.TryCast<PlayerController>() != null) active = false;
        }
    }

    /// <summary>
    /// The game applying its graphics settings (quality, effects, ambient occlusion, volumetric light and the rest):
    /// VR Performance's choices are put straight back on top.
    /// </summary>
    [HarmonyPatch]
    internal static class GraphicsSettingsAppliedPatch
    {
        private static readonly string[] Methods = { "Initialize", "UpdateQuality", "UpdateEffects", "HandleAmbientOcclusionValueChange",
            "HandleVolumetricLightingValueChange", "HandleDOFValueChange", "HandleMotionBlurValueChange", "HandleBloomValueChange",
            "HandleFogValueChange", "HandleAAValueChange" };

        private static System.Collections.Generic.IEnumerable<System.Reflection.MethodBase> TargetMethods()
        {
            foreach (var m in typeof(OptionsControls).GetMethods(System.Reflection.BindingFlags.Public | System.Reflection.BindingFlags.Instance | System.Reflection.BindingFlags.DeclaredOnly))
                if (System.Array.IndexOf(Methods, m.Name) >= 0) yield return m;
        }

        private static void Postfix() => BendyVR.VR.VRPostEffects.Apply(gameSettingsChanged: true);
    }
}
