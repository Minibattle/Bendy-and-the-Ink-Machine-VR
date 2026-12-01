using System;
using BendyVR.VR;
using HarmonyLib;
using TMPro;
using UnityEngine;

namespace BendyVR.Patches
{
    // ---------------------------------------------------------------- Settings > Controls: turn options

    /// <summary>
    /// An On/Off row of the mod's on the VR Graphics page, built with the game's own CreateOption; its arrows are
    /// handled here, never by the game's index-based switch.
    /// </summary>
    internal sealed class ToggleOption
    {
        public static readonly ToggleOption MergeEyes = new ToggleOption("BENDYVR_MERGE_EYES", "Spectator Eye Merge",
            () => VRMergeEyes.Enabled, v => { VRMergeEyes.Enabled = v; VRUI.UpdateMirrorCrop(); });   // both eyes in the desktop window
        public static readonly ToggleOption ComfortMode = new ToggleOption("BENDYVR_COMFORT_MODE", "Comfort Mode",
            () => VRConfig.ComfortMode.Value, v => { VRConfig.ComfortMode.Value = v; VRConfig.Save(); });  // hiding spots fade; cutscene motion vignetted
        public static readonly ToggleOption MovementVignette = new ToggleOption("BENDYVR_MOVEMENT_VIGNETTE", "Movement Vignette",
            () => VRConfig.MovementVignette.Value, v => { VRConfig.MovementVignette.Value = v; VRConfig.Save(); }); // a slight vignette while walking
        public static readonly ToggleOption VRPerformance = new ToggleOption("BENDYVR_VR_PERFORMANCE", "VR Optimizations",
            new[] { "Off", "On", "Extra Optimized" }, () => VRConfig.OptimizationLevel,
            v => { VRConfig.VRPerformance.Value = v > 0; VRConfig.VRExtraOptimized.Value = v == 2; VRConfig.Save(); VRPostEffects.Apply(); });
        public static readonly ToggleOption AutoUpdate = new ToggleOption("BENDYVR_AUTO_UPDATE", "Auto-Update",
            () => VRConfig.AutoUpdate.Value, v => { VRConfig.AutoUpdate.Value = v; VRConfig.Save(); }); // checked at the next start
        private static readonly ToggleOption[] All = { MergeEyes, ComfortMode, MovementVignette, VRPerformance, AutoUpdate };

        private readonly string _term, _label;
        private readonly string[] _states;
        private readonly Func<int> _get;
        private readonly Action<int> _set;
        private MenuItemOption _row;
        private float _lastToggle = -10f;
        // Written as the page's own rows are: capitals, and a colon after the name.
        private static bool _upper, _colon;

        private ToggleOption(string term, string label, Func<bool> get, Action<bool> set)
            : this(term, label, new[] { "Off", "On" }, () => get() ? 1 : 0, v => set(v == 1)) { }

        private ToggleOption(string term, string label, string[] states, Func<int> get, Action<int> set)
        {
            _term = term; _label = label; _states = states; _get = get; _set = set;
        }

        public static void BuildAll(OptionsMenuController c) { foreach (var t in All) t.Build(c); }
        public static bool HandleAny(MenuItemOption o, bool isRight) { foreach (var t in All) if (t.Handle(o, isRight)) return true; return false; }
        public static void RelabelAny(MenuItemOption o) { foreach (var t in All) if (t.IsOurs(o)) t.Relabel(o); }

        private void Build(OptionsMenuController c)
        {
            try
            {
                var parent = c.m_AdvancedMenuParent;
                if (parent == null) return;
                _row = null;
                bool styled = false;
                for (int i = 0; i < parent.childCount; i++)
                {
                    var opt = parent.GetChild(i).GetComponent<MenuItemOption>();
                    if (opt == null) continue;
                    if (opt.m_labelTerm == _term) { _row = opt; continue; }
                    string text = !styled && opt.m_Label != null && !(opt.m_labelTerm ?? "").StartsWith("BENDYVR_") ? (opt.m_Label.text ?? "").Trim() : "";
                    if (text.Length == 0) continue;
                    styled = true;
                    _colon = text.EndsWith(":");
                    _upper = text == text.ToUpperInvariant();
                }
                if (_row == null)
                {
                    var list = c.m_AdvancedMenuOptions;
                    int before = list.Count;
                    c.CreateOption(ref list, parent, _term, Status(), false);
                    if (list.Count > before) _row = list[list.Count - 1];
                }
                Relabel(_row);
                _row?.UpdateValue(Status());
            }
            catch (Exception e) { ModLog.Warning($"[VR] {_label} option: {e}"); }
        }

        private string Status() => _states[Mathf.Clamp(_get(), 0, _states.Length - 1)];

        private bool IsOurs(MenuItemOption o) => o != null && _row != null && o.Pointer == _row.Pointer;

        private void Relabel(MenuItemOption o)
        {
            if (o == null || o.m_Label == null) return;
            try
            {
                foreach (var loc in ((Component)o.m_Label).GetComponents<I2.Loc.Localize>()) ((Behaviour)loc).enabled = false;
                string text = _upper ? _label.ToUpperInvariant() : _label;
                o.m_Label.text = _colon ? text + ":" : text;
            }
            catch { /* cosmetic */ }
        }

        private bool Handle(MenuItemOption o, bool isRight)
        {
            if (!IsOurs(o)) return false;
            // One press can reach this twice, which flipped it straight back; a press within a moment of the last is
            // the same press.
            if (Time.unscaledTime - _lastToggle > 0.3f)
            {
                _lastToggle = Time.unscaledTime;
                // Right steps forward through the states as listed, left steps back; both wrap round.
                int n = _states.Length;
                _set((Mathf.Clamp(_get(), 0, n - 1) + (isRight ? 1 : -1) + n) % n);
                ModLog.Msg($"[VR] {_label}: {Status()}.");
            }
            o.UpdateValue(Status());
            Relabel(o);
            return true;
        }
    }

    /// <summary>
    /// Adds "Turn Mode" and "Snap Turn Sensitivity" rows built by the game's own CreateOption, and repurposes the
    /// mouse "Sensitivity" row as "Smooth Turn Sensitivity". Their arrows are handled here, never by the game's
    /// index-based switch, and the values live in BepInEx/config/BendyVR.cfg.
    /// </summary>
    internal static class TurnOptions
    {
        private const string ModeTerm = "BENDYVR_TURN_MODE";
        private const string SnapTerm = "BENDYVR_SNAP_TURN";
        private static readonly string[] Modes = { "Smooth", "Snap", "Off" };

        private static MenuItemOption _mode, _smooth, _snap;
        private static bool _upper, _colon;

        public static void Build(OptionsMenuController c)
        {
            try
            {
                var parent = c.m_SettingsMenuParent;
                if (parent == null) return;
                _mode = _smooth = _snap = null;

                for (int i = 0; i < parent.childCount; i++)
                {
                    var opt = parent.GetChild(i).GetComponent<MenuItemOption>();
                    if (opt == null) continue;
                    string term = opt.m_labelTerm ?? "";
                    if (term == ModeTerm) _mode = opt;
                    else if (term == SnapTerm) _snap = opt;
                    else if (_smooth == null && term.ToUpperInvariant().Contains("SENSITIVITY")) _smooth = opt;
                }
                if (_smooth == null) { ModLog.Warning("[VR] Sensitivity row not found; turn options not added."); return; }

                string original = _smooth.m_Label != null ? _smooth.m_Label.text ?? "" : "";
                _colon = original.TrimEnd().EndsWith(":");
                _upper = original.Length > 0 && original == original.ToUpperInvariant();

                var list = c.m_SettingsMenuOptions;
                if (_mode == null) _mode = Create(c, ref list, parent, ModeTerm, VRConfig.TurnModeValue);
                if (_snap == null) _snap = Create(c, ref list, parent, SnapTerm, VRConfig.SnapTurnSensitivity.Value.ToString());

                // Order: Turn Mode, Smooth Turn Sensitivity, Snap Turn Sensitivity.
                var smoothT = ((Component)_smooth).transform;
                if (_mode != null) ((Component)_mode).transform.SetSiblingIndex(smoothT.GetSiblingIndex());
                if (_snap != null) ((Component)_snap).transform.SetSiblingIndex(smoothT.GetSiblingIndex() + 1);

                Relabel(_smooth);
                Relabel(_mode);
                Relabel(_snap);
                _smooth.UpdateValue(VRConfig.SmoothTurnSensitivity.Value.ToString());
            }
            catch (Exception e) { ModLog.Warning($"[VR] Turn options: {e}"); }
        }

        private static MenuItemOption Create(OptionsMenuController c, ref Il2CppSystem.Collections.Generic.List<MenuItemOption> list,
            Transform parent, string term, string status)
        {
            int before = list.Count;
            c.CreateOption(ref list, parent, term, status, false);
            return list.Count > before ? list[list.Count - 1] : null;
        }

        private static string LabelFor(MenuItemOption o)
        {
            string text = IsSame(o, _mode) ? "Turn Mode" : IsSame(o, _snap) ? "Snap Turn Sensitivity" : "Smooth Turn Sensitivity";
            if (_upper) text = text.ToUpperInvariant();
            return _colon ? text + ":" : text;
        }

        private static bool IsSame(MenuItemOption a, MenuItemOption b) => a != null && b != null && a.Pointer == b.Pointer;

        public static bool IsOurs(MenuItemOption o) => IsSame(o, _mode) || IsSame(o, _smooth) || IsSame(o, _snap);

        public static void Relabel(MenuItemOption o)
        {
            if (o == null || o.m_Label == null) return;
            try
            {
                foreach (var loc in ((Component)o.m_Label).GetComponents<I2.Loc.Localize>()) ((Behaviour)loc).enabled = false;
                o.m_Label.text = LabelFor(o);
            }
            catch { /* cosmetic */ }
        }

        /// <summary>Handles a left/right press on one of our rows. Returns false if the row is not ours.</summary>
        public static bool Handle(MenuItemOption o, bool isRight)
        {
            if (!IsOurs(o)) return false;
            int step = isRight ? 1 : -1;
            if (IsSame(o, _mode))
            {
                int i = Array.IndexOf(Modes, VRConfig.TurnModeValue);
                i = (i + step + Modes.Length) % Modes.Length;
                VRConfig.TurnMode.Value = Modes[i];
                o.UpdateValue(Modes[i]);
            }
            else if (IsSame(o, _smooth))
            {
                int v = Mathf.Clamp(VRConfig.SmoothTurnSensitivity.Value + step, VRConfig.SmoothSensMin, VRConfig.SmoothSensMax);
                VRConfig.SmoothTurnSensitivity.Value = v;
                o.UpdateValue(v.ToString());
            }
            else
            {
                int v = Mathf.Clamp(VRConfig.SnapTurnSensitivity.Value + step, VRConfig.SnapSensMin, VRConfig.SnapSensMax);
                VRConfig.SnapTurnSensitivity.Value = v;
                o.UpdateValue(v.ToString());
            }
            Relabel(o);
            VRConfig.Save();
            return true;
        }
    }

    [HarmonyPatch(typeof(OptionsMenuController), nameof(OptionsMenuController.CheckOptionsDirection))]
    internal static class OptionDirectionPatch
    {
        private static IntPtr _lastOption;
        private static bool _lastRight;
        private static float _lastAt = -10f;

        private static bool Prefix(MenuItemOption option, bool isRight)
        {
            // One press of an arrow can reach here twice; the second flipped an on/off option straight back.
            if (option != null && option.Pointer == _lastOption && isRight == _lastRight && Time.unscaledTime - _lastAt < 0.25f) return false;
            if (option != null) { _lastOption = option.Pointer; _lastRight = isRight; _lastAt = Time.unscaledTime; }
            return !(TurnOptions.Handle(option, isRight) || ToggleOption.HandleAny(option, isRight));
        }

        // The game saves a new quality level straight past the VR settings file, so the next press started from the
        // old level again and the row always read "Medium". The level it actually set is copied across here.
        private static void Postfix(OptionsMenuController __instance, MenuItemOption option)
        {
            try
            {
                string term = option != null ? option.m_labelTerm : null;
                if (term == null || !term.ToUpperInvariant().Contains("QUALITY")) return;
                int level = QualitySettings.GetQualityLevel();
                BendyVR.Settings.VRPrefs.Set(BendyVR.Settings.VRPrefs.QualityKey, level);
                BendyVRMod.EnforceFramePacing();
                option.UpdateValue(__instance.GetQuality());
            }
            catch (Exception e) { ModLog.Warning($"[VR] Quality setting: {e.Message}"); }
        }
    }

    [HarmonyPatch(typeof(MenuItemOption), nameof(MenuItemOption.RefreshText))]
    internal static class OptionRefreshTextPatch
    {
        private static void Postfix(MenuItemOption __instance)
        {
            if (TurnOptions.IsOurs(__instance)) TurnOptions.Relabel(__instance);
            ToggleOption.RelabelAny(__instance);
        }
    }

    // ---------------------------------------------------------------- startup logo and chapter title cards

    /// <summary>
    /// The Joey Drew Studios logo intro (IntroController) skips itself when PlayerInput.Any() is true; we report a
    /// press until it has taken the skip path, with the headset already faded to black so nothing shows.
    /// </summary>
    internal static class IntroSkip
    {
        public static bool Pending;
    }

    [HarmonyPatch(typeof(IntroController), nameof(IntroController.InitOnComplete))]
    internal static class IntroInitPatch
    {
        private static void Postfix()
        {
            if (!VRConfig.SkipIntro.Value) return;
            IntroSkip.Pending = true;
            VRSystem.BeginStartupBlack(); // (re)hold black until the loading screen or menu appears
        }
    }

    [HarmonyPatch(typeof(IntroController), nameof(IntroController.Update))]
    internal static class IntroUpdatePatch
    {
        private static void Postfix(IntroController __instance)
        {
            if (!IntroSkip.Pending) return;
            try { if (__instance.m_IsSkipped) IntroSkip.Pending = false; } catch { IntroSkip.Pending = false; }
        }
    }

    [HarmonyPatch(typeof(IntroController), nameof(IntroController.OnDisposed))]
    internal static class IntroDisposedPatch
    {
        private static void Prefix() => IntroSkip.Pending = false;
    }

    /// <summary>Quit to the menu confirmed: the view goes black until the menu is back in its room.</summary>
    [HarmonyPatch(typeof(GameMenuController), nameof(GameMenuController.HandleQuitOKBtnOnClick))]
    internal static class QuitToMenuPatch { private static void Prefix() => VRSystem.BeginQuitBlack(); }

    [HarmonyPatch(typeof(GameMenuController), nameof(GameMenuController.Quit))]
    internal static class QuitToMenuDirectPatch { private static void Prefix() => VRSystem.BeginQuitBlack(); }

    [HarmonyPatch(typeof(GenericLoaderController), nameof(GenericLoaderController.InitController))]
    internal static class LoaderShownPatch
    {
        private static void Postfix(GenericLoaderController __instance)
        {
            VRSystem.EndStartupBlack("loading screen");
            VRUI.SetLoading(true);
            VRUI.StageElement(__instance);

            HideBacking(__instance);
        }

        /// <summary>The dark backing, chapter art and ink border read as a small square floating in the room.</summary>
        internal static void HideBacking(GenericLoaderController loader)
        {
            int hidden = 0;
            foreach (var image in new[] { loader.m_Blocker, loader.m_ChapterImage, loader.m_borderImage })
            {
                if (image == null) continue;
                image.enabled = false;
                ((Component)image).gameObject.SetActive(false);
                hidden++;
            }
        }
    }

    /// <summary>Loading a scene is what fades the backing in, so it is hidden again at that point.</summary>
    [HarmonyPatch(typeof(GenericLoaderController), nameof(GenericLoaderController.LoadScene))]
    internal static class LoaderSceneStartPatch
    {
        private static void Postfix(GenericLoaderController __instance) => LoaderShownPatch.HideBacking(__instance);
    }

    [HarmonyPatch(typeof(GenericLoaderController), nameof(GenericLoaderController.HideLoader))]
    internal static class LoaderHiddenPatch
    {
        private static void Postfix() => VRUI.SetLoading(false);
    }

    [HarmonyPatch(typeof(GenericLoaderController), nameof(GenericLoaderController.OnDisposed))]
    internal static class LoaderDisposedPatch
    {
        private static void Prefix(GenericLoaderController __instance)
        {
            VRUI.SetLoading(false);
            VRUI.UnstageElement(__instance);
            VRUI.ShowHud();
        }
    }

    [HarmonyPatch(typeof(ChapterTitleModalController), nameof(ChapterTitleModalController.InitController))]
    internal static class ChapterTitleShownPatch
    {
        private static void Postfix(ChapterTitleModalController __instance) => Show(__instance);

        internal static void Show(ChapterTitleModalController title)
        {
            // A full-screen backing would read as a dark card floating in the room.
            if (title.m_Blocker != null) title.m_Blocker.enabled = false;
            VRUI.StageElement(title);
            VRUI.BeginTitle(title);
        }
    }

    /// <summary>
    /// Chapter 1's opening note ("click to continue") and the Ink Machine pictures at its end are full-screen
    /// moments. They hang in the room on the stage panel, in front of whatever fade the game has running.
    /// </summary>
    internal static class FullScreenMoment
    {
        public static void Show(Component screen, bool onHead = false, float scale = 1f, bool black = false)
        {
            VRUI.StageElement(screen, onHead, scale);
            VRUI.BeginTitle(screen, black);
        }

        public static void Hide(Component screen)
        {
            VRUI.EndTitle(screen);
            VRUI.UnstageElement(screen);
        }
    }

    [HarmonyPatch(typeof(CH1IntroModalController), nameof(CH1IntroModalController.PlayIn))]
    internal static class IntroNoteShownPatch
    {
        private static void Prefix(CH1IntroModalController __instance)
        {
            FullScreenMoment.Show(__instance);
            VRHands.HideWhile(__instance);
        }
    }

    [HarmonyPatch(typeof(CH1IntroModalController), nameof(CH1IntroModalController.OnDisposed))]
    internal static class IntroNoteHiddenPatch
    {
        private static void Prefix(CH1IntroModalController __instance)
        {
            FullScreenMoment.Hide(__instance);
            VRHands.StopHiding(__instance);
        }
    }

    [HarmonyPatch(typeof(CH1ConclusionModalController), nameof(CH1ConclusionModalController.InitController))]
    internal static class EndingPicturesShownPatch
    {
        // The pictures at the end of chapter 1 fill most of the view, on black, as they fill the screen in the game.
        private static void Postfix(CH1ConclusionModalController __instance) => FullScreenMoment.Show(__instance, onHead: true, scale: 1.8f, black: true);
    }

    // No hook on the pictures' OnDisposed: it is a single jump into code the game shares with every other screen,
    // so a hook there ran for all of them and crashed the game. VRUI notices the pictures closing by itself.

    [HarmonyPatch(typeof(ChapterTitleModalController), nameof(ChapterTitleModalController.PlayIn))]
    internal static class ChapterTitlePlayInPatch
    {
        private static void Prefix(ChapterTitleModalController __instance)
        {
            ChapterTitleShownPatch.Show(__instance);
        }
    }

    [HarmonyPatch(typeof(ChapterTitleModalController), nameof(ChapterTitleModalController.OnDisposed))]
    internal static class ChapterTitleDisposedPatch
    {
        private static void Prefix(ChapterTitleModalController __instance)
        {
            VRUI.EndTitle(__instance);
            VRUI.UnstageElement(__instance);
        }
    }

    // ---------------------------------------------------------------- objectives card on the left hand

    [HarmonyPatch(typeof(ObjectivesController), nameof(ObjectivesController.InitController))]
    internal static class ObjectivesInitPatch
    {
        private static void Postfix(ObjectivesController __instance) => VRObjectives.Attach(__instance);
    }

    /// <summary>
    /// Every objective the game shows: the card is made once, sometimes before the VR rig exists, so it is taken over
    /// here as well as when it is made.
    /// </summary>
    [HarmonyPatch(typeof(GameManager), nameof(GameManager.ActualShowObjective))]
    internal static class ObjectiveShownPatch
    {
        private static void Postfix(ObjectivesController __result) => VRObjectives.Announce(__result);
    }

    /// <summary>The objective card appears at once (its slide and grow are skipped) and stays up twice as long.</summary>
    [HarmonyPatch(typeof(AbstractGameMenuController), nameof(AbstractGameMenuController.PlayIn))]
    internal static class ObjectivePlayInNowPatch
    {
        private static readonly System.Collections.Generic.Dictionary<System.IntPtr, float> Doubled = new System.Collections.Generic.Dictionary<System.IntPtr, float>();

        private static void Prefix(AbstractGameMenuController __instance)
        {
            if (__instance.TryCast<ObjectivesController>() == null) return;
            try
            {
                // Doubled once: a value that is not the one set last is the game's own for a new showing.
                float now = __instance.m_PlayoutDelay;
                if (!Doubled.TryGetValue(__instance.Pointer, out float set) || Mathf.Abs(set - now) > 1e-4f)
                    Doubled[__instance.Pointer] = __instance.m_PlayoutDelay = now * 2f;
                __instance.m_PlayInDelay = 0f;
            }
            catch { /* the game's timing */ }
        }

        private static void Postfix(AbstractGameMenuController __instance)
        {
            if (__instance.TryCast<ObjectivesController>() == null) return;
            try
            {
                if (__instance.m_Visuals != null) DG.Tweening.ShortcutExtensions.DOComplete(__instance.m_Visuals, true);
                if (__instance.m_Content != null) DG.Tweening.ShortcutExtensions.DOComplete(__instance.m_Content, true);
            }
            catch (System.Exception e) { ModLog.Warning($"[VR] Objective appears at once: {e.Message}"); }
        }
    }

    [HarmonyPatch(typeof(ObjectivesController), nameof(ObjectivesController.PlayInComplete))]
    internal static class ObjectivesPlayInPatch
    {
        private static void Postfix(ObjectivesController __instance) { VRObjectives.EnsureAttached(__instance); VRObjectives.Fit(__instance); }
    }

    [HarmonyPatch(typeof(ObjectivesController), nameof(ObjectivesController.OnDisposed))]
    internal static class ObjectivesDisposedPatch
    {
        private static void Prefix(ObjectivesController __instance) => VRObjectives.Detach(__instance);
    }

    // ---------------------------------------------------------------- the death tunnel's vision effect

    /// <summary>
    /// The effect twists and shakes the finished picture around the middle of the screen. Each eye's picture has a
    /// different middle, so the two eyes stop agreeing. The flashes and darkening work fine and are kept.
    /// </summary>
    [HarmonyPatch(typeof(VisionEffectController), nameof(VisionEffectController.BeginEffect))]
    internal static class VisionEffectStereoPatch
    {
        private static void Prefix(VisionEffectController __instance)
        {
            var material = __instance.VisionMaterial;
            if (material == null) return;
            material.SetFloat("_TwistPower", 0f);
            material.SetFloat("_ShakeMagnitude", 0f);
        }
    }

    /// <summary>The game's red vision effect going on or off: the death tunnel leaves it as the game wants.</summary>
    [HarmonyPatch(typeof(VisionEffectController), nameof(VisionEffectController.SetVisionEffect))]
    internal static class VisionEffectModePatch
    {
        // Comfort Mode: the game's red glitch opens with its hardest distortion (mode 2) before settling into its loop
        // (mode 1); the loop is shown from the start instead.
        private static void Prefix(ref int visionMode)
        {
            if (visionMode == 2 && VRConfig.ComfortMode.Value) visionMode = 1;
        }

        private static void Postfix(int visionMode) => VRDeathTunnel.NoteVision(visionMode);
    }

    [HarmonyPatch(typeof(DeathController), nameof(DeathController.InitOnComplete))]
    internal static class DeathTunnelPatch
    {
        private static void Postfix(DeathController __instance) => VRDeathTunnel.Register(__instance);
    }

    // ---------------------------------------------------------------- the hurt vignette has no place in a headset

    [HarmonyPatch(typeof(HurtBordersController), nameof(HurtBordersController.InitController))]
    internal static class HurtBorderPatch
    {
        private static void Postfix(HurtBordersController __instance) => Hide(__instance);

        internal static void Hide(HurtBordersController borders)
        {
            var go = ((Component)borders).gameObject;
            var group = go.GetComponent<CanvasGroup>();
            if (group == null) group = go.AddComponent<CanvasGroup>();
            group.alpha = 0f;
            group.blocksRaycasts = false;

            var images = borders.m_Borders;
            for (int i = 0; images != null && i < images.Count; i++)
                if (images[i] != null) images[i].enabled = false;
            if (borders.m_BlackImage != null) borders.m_BlackImage.enabled = false;
        }
    }

    /// <summary>The game turns a border image back on every time it shows one, as the Chapter 2 opening does.</summary>
    [HarmonyPatch(typeof(HurtBordersController), nameof(HurtBordersController.ShowBorder))]
    internal static class HurtBorderShownPatch
    {
        private static void Postfix(HurtBordersController __instance)
        {
            HurtBorderPatch.Hide(__instance);
            VRDamageVignette.OnHit(__instance);
        }
    }

    // ---------------------------------------------------------------- pause menu

    [HarmonyPatch(typeof(GameMenuController), nameof(GameMenuController.InitController))]
    internal static class PauseBackdropPatch
    {
        private static void Postfix(GameMenuController __instance)
        {
            foreach (var image in ((Component)__instance).GetComponentsInChildren<UnityEngine.UI.Image>(true))
            {
                string parent = image.transform.parent != null ? image.transform.parent.name : "";
                if (image.name == "Blocker" || image.name == "Blur" || parent.StartsWith("InkFlow")) image.enabled = false;
            }
        }
    }

    // ---------------------------------------------------------------- the tape card, beside the objectives

    [HarmonyPatch(typeof(AudioLogModalController), nameof(AudioLogModalController.InitController))]
    internal static class TapeCardInitPatch
    {
        private static void Postfix(AudioLogModalController __instance) => VRObjectives.AttachTape(__instance);
    }

    [HarmonyPatch(typeof(AudioLogModalController), nameof(AudioLogModalController.Show))]
    internal static class TapeCardShowPatch
    {
        private static void Postfix(AudioLogModalController __instance) => VRObjectives.FitTape(__instance);
    }

    [HarmonyPatch(typeof(AudioLogModalController), nameof(AudioLogModalController.OnDisposed))]
    internal static class TapeCardDisposedPatch
    {
        private static void Prefix(AudioLogModalController __instance) => VRObjectives.DetachTape(__instance);
    }

    // ---------------------------------------------------------------- screen blocker safety net

    [HarmonyPatch(typeof(ScreenBlockerController), nameof(ScreenBlockerController.DisableBlocker))]
    internal static class BlockerDisablePatch
    {
        private static void Postfix() => VRSystem.SyncFadeWithBlockers();
    }
}
