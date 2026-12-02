using BendyVR.VR;
using HarmonyLib;
using TMG.Controls;
using UnityEngine;

namespace BendyVR.Patches
{
    /// <summary>
    /// VR controller state is merged into the game's own static input queries. These are already
    /// polled by the game every frame; the postfixes only OR in values sampled once per frame by
    /// <see cref="VRInput.Update"/>.
    /// </summary>
    internal static class VRGameInput
    {
        public static bool Gameplay => !VRUI.LaserActive && !MenuStage.Active;
        public static HandState Dom => VRInput.Get(VRRig.Dominant);
        public static HandState Off => VRInput.Get(VRRig.Off);
    }

    [HarmonyPatch(typeof(PlayerInput), nameof(PlayerInput.MoveX))]
    internal static class MoveXPatch
    {
        private static void Postfix(ref float __result)
        {
            __result = VRGameInput.Gameplay ? VRRig.GameMoveX : 0f; // the controllers only; the keyboard and gamepad are ignored
        }
    }

    [HarmonyPatch(typeof(PlayerInput), nameof(PlayerInput.MoveY))]
    internal static class MoveYPatch
    {
        private static void Postfix(ref float __result)
        {
            __result = VRGameInput.Gameplay ? VRRig.GameMoveY : 0f;
        }
    }

    // Looking is done with your head; turning with the right stick (handled by the rig).
    [HarmonyPatch(typeof(PlayerInput), nameof(PlayerInput.LookX))]
    internal static class LookXPatch { private static void Postfix(ref float __result) => __result = 0; }

    [HarmonyPatch(typeof(PlayerInput), nameof(PlayerInput.LookY))]
    internal static class LookYPatch { private static void Postfix(ref float __result) => __result = 0; }

    internal static class VRInputPatchesState
    {
        /// <summary>The trigger asked the game to interact this time round (before any hold-back).</summary>
        public static bool PressedThisFrame;
    }

    [HarmonyPatch(typeof(PlayerInput), nameof(PlayerInput.InteractOnPressed))]
    internal static class InteractPressedPatch
    {
        private static void Postfix(ref bool __result)
        {
            // The hand holding the gun fires with its trigger, and only fires.
            __result = VRGameInput.Gameplay && ((VRGameInput.Dom.TriggerDown && !VRWeapon.IsGunHand(VRRig.Dominant))
                                                || (VRGameInput.Off.TriggerDown && !VRWeapon.IsGunHand(VRRig.Off)));
            VRInputPatchesState.PressedThisFrame = __result; // before the hold-back: for the fault check after the ray
            if (InteractionSource.TargetIsPhysical) __result = false; // the game runs the interaction straight from this press
            if (VRCarnival.Active) __result = false; // the game's trigger to quit: letting go of its item quits instead
        }
    }

    [HarmonyPatch(typeof(PlayerInput), nameof(PlayerInput.InteractOnReleased))]
    internal static class InteractReleasedPatch
    {
        private static void Postfix(ref bool __result)
        {
            __result = VRGameInput.Gameplay && ((VRGameInput.Dom.TriggerUp && !VRWeapon.IsGunHand(VRRig.Dominant))
                                                || (VRGameInput.Off.TriggerUp && !VRWeapon.IsGunHand(VRRig.Off)));
            if (InteractionSource.TargetIsPhysical) __result = false;
        }
    }

    [HarmonyPatch(typeof(PlayerInput), nameof(PlayerInput.Attack))]
    internal static class AttackPatch
    {
        private static void Postfix(ref bool __result)
        {
            if (VRCarnival.AnyGameRunning()) { __result = VRGameInput.Gameplay && VRCarnival.Attack(); return; }
            // A gun fires from the trigger of the hand holding it; on the back it does not fire at all.
            if (VRWeapon.GunOut) { __result = VRGameInput.Gameplay && VRWeapon.GunHeld && VRInput.Get(VRWeapon.GunHand).TriggerDown; return; }
            __result = VRGameInput.Gameplay && (VRWeapon.StruckRecently || (VRGameInput.Off.TriggerDown && !InteractionSource.AimingAtInteractable));
        }
    }

    [HarmonyPatch(typeof(PlayerInput), nameof(PlayerInput.AttackHold))]
    internal static class AttackHoldPatch
    {
        private static void Postfix(ref bool __result)
        {
            if (VRCarnival.AnyGameRunning()) { __result = false; return; }
            if (VRWeapon.GunOut) { __result = VRGameInput.Gameplay && VRWeapon.GunHeld && VRInput.Get(VRWeapon.GunHand).Trigger; return; }
            __result = VRGameInput.Gameplay && VRGameInput.Off.Trigger && !InteractionSource.AimingAtInteractable;
        }
    }

    [HarmonyPatch(typeof(PlayerInput), nameof(PlayerInput.Jump))]
    internal static class JumpPatch
    {
        private static void Postfix(ref bool __result)
        {
            __result = (VRGameInput.Gameplay && VRGameInput.Dom.PrimaryDown) || VRSkipHold.CardPress; // Space goes on from the Seeing Tool card
        }
    }

    [HarmonyPatch(typeof(PlayerInput), nameof(PlayerInput.Run))]
    internal static class RunPatch
    {
        private static void Postfix(ref bool __result)
        {
            __result = VRGameInput.Gameplay && VRInput.Run;
        }
    }

    [HarmonyPatch(typeof(PlayerInput), nameof(PlayerInput.RunDown))]
    internal static class RunDownPatch
    {
        private static void Postfix(ref bool __result)
        {
            __result = VRGameInput.Gameplay && VRInput.RunDown;
        }
    }

    [HarmonyPatch(typeof(PlayerInput), nameof(PlayerInput.SeeingTool))]
    internal static class SeeingToolPatch
    {
        private static void Postfix(ref bool __result)
        {
            // Never a button: it rides in the shirt pocket and is taken out by hand.
            __result = false;
        }
    }

    [HarmonyPatch(typeof(PlayerInput), nameof(PlayerInput.Pause))]
    internal static class PauseInputPatch
    {
        private static void Postfix(ref bool __result)
        {
            __result = !MenuStage.Active && VRRig.PausePressed();
        }
    }

    [HarmonyPatch(typeof(PlayerInput), nameof(PlayerInput.BackOnPressed))]
    internal static class BackPatch
    {
        private static void Postfix(ref bool __result)
        {
            __result = VRUI.LaserActive && VRGameInput.Dom.SecondaryDown; // the off hand's button closes the whole menu instead
        }
    }

    [HarmonyPatch(typeof(PlayerInput), nameof(PlayerInput.Any))]
    internal static class AnyPatch
    {
        private static void Postfix(ref bool __result)
        {
            // No press reaches the ending's film or the credits: a grip, or a quick press, skipped them by accident.
            // The credits are left by holding a trigger for five seconds (VRSkipHold), which goes to the main menu;
            // their unlock card after them goes on with one trigger press.
            if (VRSkipHold.CardPress) { __result = true; return; }
            if (VREnding.FilmVoid || VRCredits.Active || VRCredits.AwaitingPress) { __result = false; return; }
            __result = VRInput.AnyDown || IntroSkip.Pending;
        }
    }

    [HarmonyPatch(typeof(PlayerInput), nameof(PlayerInput.ExpoInvert))]
    internal static class ExpoInvertPatch { private static void Postfix(ref bool __result) => __result = false; }

    // ---------------------------------------------------------------- interaction ray from the hand

    [HarmonyPatch(typeof(InteractableInputController), nameof(InteractableInputController.UpdateInteraction), typeof(Vector3), typeof(Vector3))]
    internal static class InteractionRayPatch
    {
        private static void Prefix(InteractableInputController __instance, ref Vector3 origin, ref Vector3 direction)
        {
            HandRay(ref origin, ref direction);
            InteractionSource.Decide(__instance, origin, direction, __instance.m_LookDistance);
        }

        private static void Postfix(InteractableInputController __instance) => InteractionSource.Check(__instance);

        internal static void HandRay(ref Vector3 origin, ref Vector3 direction)
        {
            if (!VRInput.Get(InteractionSource.ActiveHand).PoseValid) return; // keep gaze interaction if the hand is lost
            VRHands.GetPointer(InteractionSource.ActiveHand, out var p, out var r);
            origin = p;
            direction = r * Vector3.forward;
        }
    }

    [HarmonyPatch(typeof(InteractableInputController), nameof(InteractableInputController.UpdateInteraction), typeof(Vector3), typeof(Vector3), typeof(float))]
    internal static class InteractionRayDistPatch
    {
        // The game's own reach is passed in here (it can be longer than the controller's look distance): the trigger is
        // kept off hand-worked things by the very same cast the game is about to make, so nothing it can reach slips by.
        private static void Prefix(InteractableInputController __instance, ref Vector3 origin, ref Vector3 direction, float distance)
        {
            InteractionRayPatch.HandRay(ref origin, ref direction);
            InteractionSource.Decide(__instance, origin, direction, distance);
        }

        private static void Postfix(InteractableInputController __instance) => InteractionSource.Check(__instance);
    }

    // ---------------------------------------------------------------- valves & wheels

    [HarmonyPatch(typeof(Interactable), nameof(Interactable.Init))]
    internal static class InteractableInitPatch
    {
        private static void Postfix(Interactable __instance)
        {
            VRValves.ConsiderGeneric(__instance);
            VRRegularInteractables.Consider(__instance);
        }
    }

    [HarmonyPatch(typeof(Interactable), nameof(Interactable.Interact))]
    internal static class InteractableInteractPatch
    {
        // Valves must be turned by hand; block the button shortcut unless our grab completed it.
        private static bool Prefix(Interactable __instance)
        {
            // An item being put into its slot right now: the slot no longer counts it as carried, so let it through first.
            if (VRItemDock.AllowInteract && VRItemDock.IsTarget(__instance)) return true;
            // A weapon the mod is handing over (the melting tommy gun too): another kind's check must not refuse it.
            if (VRWeapon.AllowInteract && VRWeapon.IsPickup(__instance)) return true;
            if (VRRegularInteractables.IsRegular(__instance)) return VRRegularInteractables.AllowInteract;
            if (VRHingedLids.IsLid(__instance)) return VRHingedLids.AllowInteract;
            // Before the item dock: carrying task items makes the dropbox one of its slots too, and that refused the
            // weapon put in or the hand's tap.
            if (VRChapter3Tasks.IsStation(__instance)) return VRChapter3Tasks.AllowInteract || VRItemDock.AllowInteract;
            if (VRChapter3.IsBorisBowl(__instance) || VRChapter3.IsSoupPot(__instance)) return VRChapter3.AllowInteract;
            if (VRInkMaker.IsDial(__instance)) return false; // turned by hand
            if (VRSlides.IsSlide(__instance)) return VRSlides.AllowInteract;
            if (VRLaterChapters.IsGripOperated(__instance)) return VRLaterChapters.AllowInteract;
            if (VRLaterChapters.IsBlocked(__instance)) return VRCarnival.AllowStart;
            if (VRItemDock.IsSlot(__instance)) return VRItemDock.AllowInteract || VRItemDock.TriggerWorks(__instance);
            if (VRLevers.IsLever(__instance)) return VRLevers.AllowInteract || VRLevers.TriggerWorks(__instance);
            if (VRPhysicalButtons.IsButtonTarget(__instance)) return VRPhysicalButtons.AllowInteract;
            if (VRDoors.IsDoorPart(__instance)) return VRDoors.AllowInteract;
            if (VRTouchables.IsTouchable(__instance)) return VRTouchables.AllowInteract;
            if (VRWeapon.IsPickup(__instance)) return VRWeapon.AllowInteract;
            if (VRFlashlight.IsPickup(__instance)) return VRFlashlight.AllowInteract;
            return !VRConfig.PhysicalValves.Value || VRValves.AllowInteract || !VRValves.IsValve(__instance);
        }
    }

    [HarmonyPatch(typeof(CH1PipeValve), nameof(CH1PipeValve.InitOnComplete))]
    internal static class CH1ValvePatch
    {
        private static void Postfix(CH1PipeValve __instance)
        {
            VRValves.Register(__instance.m_Valve);
            // The empty pipe is the place a found wheel goes (shown as a highlight), not a wheel to turn: it was
            // grabbable before the wheel had even been found.
            VRValves.Exclude(__instance.m_EmptyValve);
        }
    }

    [HarmonyPatch(typeof(CH1TheatreController), nameof(CH1TheatreController.InitOnComplete))]
    internal static class CH1FlowValvePatch
    {
        private static void Postfix(CH1TheatreController __instance)
        {
            VRValves.Register(__instance.m_Interactable);
            VRTriggers.SetTheatre(__instance);
        }
    }

    [HarmonyPatch(typeof(CH1TheatreController), nameof(CH1TheatreController.HandleTheatreEnterOnEnter))]
    internal static class TheatreEnterLogPatch
    {
        private static void Prefix()
        {
            VRTriggers.TheatreEntered();
        }
    }

    // ---------------------------------------------------------------- Chapter 2 gate switches are tapped by hand

    [HarmonyPatch(typeof(InteractableSwitchBox), nameof(InteractableSwitchBox.InitOnComplete))]
    internal static class SwitchBoxTouchPatch
    {
        private static void Postfix(InteractableSwitchBox __instance)
        {
            VRHingedLids.Register(__instance); // the door swings open by hand
            VRTouchables.Add(__instance.m_Switch);
        }
    }

    [HarmonyPatch(typeof(InteractableSwitchBox), nameof(InteractableSwitchBox.ForceDoorOpen))]
    internal static class SwitchBoxForceOpenPatch
    {
        private static void Postfix(InteractableSwitchBox __instance) => VRHingedLids.OnForceOpened(__instance);
    }

    [HarmonyPatch(typeof(CH2MainGateSwitchController), nameof(CH2MainGateSwitchController.InitOnComplete))]
    internal static class GateSwitchTouchPatch
    {
        private static void Postfix(CH2MainGateSwitchController __instance) => VRLevers.AddGate(__instance);
    }

    [HarmonyPatch(typeof(CH2MainGateSwitchController), nameof(CH2MainGateSwitchController.ForceComplete))]
    internal static class GateSwitchCompletedPatch
    {
        private static void Postfix(CH2MainGateSwitchController __instance) => VRLevers.OnGameCompleted(__instance.m_GateSwitchInteract);
    }

    [HarmonyPatch(typeof(InteractableMusicalInstrument), nameof(InteractableMusicalInstrument.Init))]
    internal static class InstrumentTouchPatch
    {
        private static void Postfix(InteractableMusicalInstrument __instance) => VRTouchables.Add(__instance, keepTrigger: true);
    }

    [HarmonyPatch(typeof(PoolBall), nameof(PoolBall.InitOnComplete))]
    internal static class PoolBallPatch
    {
        private static void Postfix(PoolBall __instance) => VRRegularInteractables.RegisterBall(__instance);
    }

    [HarmonyPatch(typeof(CH3InkPressurePuzzle), nameof(CH3InkPressurePuzzle.InitOnComplete))]
    internal static class CH3ValvePatch
    {
        private static void Postfix(CH3InkPressurePuzzle __instance)
        {
            var list = __instance.m_InkValves;
            if (list == null) return;
            // Each interaction advances the pressure puzzle one step: a quarter turn feels right.
            for (int i = 0; i < list.Count; i++) VRValves.Register(list[i]?.Valve, 90f);
        }
    }
}
