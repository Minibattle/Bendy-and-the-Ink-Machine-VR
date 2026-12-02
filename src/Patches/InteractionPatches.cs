using System;
using System.Reflection;
using BendyVR.VR;
using HarmonyLib;
using InControl;
using Il2CppInterop.Runtime;
using TMG.GamepadControl;
using UnityEngine;

namespace BendyVR.Patches
{
    /// <summary>
    /// PlayerController.Update casts the interaction ray from one of its own transforms (position + forward, read
    /// inside the native method, so argument patches alone are not reliable). For the duration of Update that
    /// transform is moved onto the dominant hand's pointer and put back afterwards, so prompts, highlights and
    /// trigger interactions follow the hand.
    /// </summary>
    internal static class InteractionSource
    {
        // From the game's code: PlayerController.Update reads the transform field at this object offset.
        private const int RayTransformOffset = 96;

        private static IntPtr _player;
        private static Transform _source;
        private static Vector3 _savedPos;
        private static Quaternion _savedRot;
        private static bool _moved;
        private static Hand _aimHand = Hand.Right;
        private static float _nextAim;

        /// <summary>True while the ray rests on something that is operated by hand, so trigger must do nothing.</summary>
        public static bool TargetIsPhysical { get; private set; }

        /// <summary>Anything with a hands-on way of working. Trigger never operates these.</summary>
        public static bool IsPhysical(Interactable i)
        {
            if (i == null) return false;
            return VRRegularInteractables.IsRegular(i) || VRHingedLids.IsLid(i) || (VRItemDock.IsSlot(i) && !VRItemDock.TriggerWorks(i)) || (VRLevers.IsLever(i) && !VRLevers.TriggerWorks(i))
                   || VRPhysicalButtons.IsButtonTarget(i) || VRDoors.IsDoorPart(i) || VRTouchables.IsTouchable(i) || VRWeapon.IsPickup(i) || VRFlashlight.IsPickup(i)
                   || VRChapter3Tasks.IsStation(i) || VRChapter3.IsBorisBowl(i) || VRChapter3.IsSoupPot(i) || VRInkMaker.IsDial(i) || VRSlides.IsSlide(i) || VRLaterChapters.IsGripOperated(i) || VRLaterChapters.IsBlocked(i)
                   || (VRConfig.PhysicalValves.Value && VRValves.IsValve(i));
        }

        /// <summary>Repeats the game's own ray, because its press handling never passes through Interactable.Interact.</summary>
        private static bool RayHitsPhysical(PlayerController player, Vector3 origin, Vector3 direction)
        {
            try
            {
                var c = player.m_Interaction;
                if (c == null) return false;
                if (IsPhysical(c.Interactable)) return true;
                if (!Physics.SphereCast(origin, c.m_SphereCastThickness, direction, out var hit, c.m_LookDistance, ~c.m_IgnoreLayers.value)) return false;
                return IsPhysical(hit.transform.GetComponent<Interactable>());
            }
            catch { return false; }
        }

        /// <summary>
        /// Just before the game casts its interaction ray and, on a trigger press, works whatever it hits (it calls the
        /// target's OnInteract itself, never Interact): the same cast as the game's, with its own distance. A hand-worked
        /// target (a lever, a wheel) holds the press back.
        /// </summary>
        public static void Decide(InteractableInputController c, Vector3 origin, Vector3 direction, float distance)
        {
            try
            {
                if (c == null) return;
                LastDistance = distance;
                if (!VRGameInput.Gameplay) return;
                // Exactly what the game is about to hit decides it (the guess made at the start of the frame is replaced).
                Interactable target = null;
                if (Physics.SphereCast(origin, c.m_SphereCastThickness, direction, out var hit, distance, ~c.m_IgnoreLayers.value))
                    target = hit.transform.GetComponent<Interactable>();
                TargetIsPhysical = IsPhysical(target);
            }
            catch { }
        }

        internal static float LastDistance;
        private static float _nextReport;

        /// <summary>
        /// After the game's ray: a trigger press that reached something worked by hand is a fault (it should have been
        /// held back). Logged, with what it hit and why, so it can be traced.
        /// </summary>
        public static void Check(InteractableInputController c)
        {
            try
            {
                if (c == null || !VRInputPatchesState.PressedThisFrame || Time.unscaledTime < _nextReport) return;
                var i = c.Interactable;
                if (i == null || TargetIsPhysical || !IsPhysical(i)) return; // held back as it should be: nothing to report
                _nextReport = Time.unscaledTime + 2f;
                ModLog.Warning($"[VR] Trigger reached '{((Component)i).name}' ({i.GetIl2CppType().Name}), which is worked by hand: held back={TargetIsPhysical}, hand {ActiveHand}, lever={BendyVR.VR.VRLevers.IsLever(i)} wheel={BendyVR.VR.VRValves.IsValve(i)}, gameplay={VRGameInput.Gameplay}.");
            }
            catch { }
        }

        internal static bool DebugDecide(InteractableInputController c, Vector3 origin, Vector3 direction, float distance)
        {
            TargetIsPhysical = false;
            try { Decide(c, origin, direction, distance); return TargetIsPhysical; }
            finally { TargetIsPhysical = false; }
        }

        /// <summary>The hand whose ray the game is using right now.</summary>
        public static Hand ActiveHand { get; private set; } = Hand.Right;

        /// <summary>True when a hand points at something usable, so trigger means "use" rather than "attack".</summary>
        public static bool AimingAtInteractable { get; private set; }

        private static bool Aims(Hand hand)
        {
            if (!VRInput.Get(hand).PoseValid) return false;
            VRHands.GetPointer(hand, out var p, out var r);
            const int ignore = (1 << 5) | (1 << 8) | (1 << VRRegularInteractables.Layer) | (1 << VRRegularInteractables.DoorLayer);
            if (!Physics.Raycast(p, r * Vector3.forward, out var hit, VRRegularInteractables.LookDistance, ~ignore, QueryTriggerInteraction.Collide)) return false;
            if (hit.collider == null) return false;
            var target = hit.collider.GetComponentInParent<Interactable>();
            return target != null && !IsPhysical(target);
        }

        /// <summary>Whichever hand pressed trigger; otherwise whichever hand is pointing at something.</summary>
        private static Hand ChooseHand()
        {
            var dom = VRRig.Dominant;
            var off = VRRig.Off;
            if (Time.unscaledTime >= _nextAim)
            {
                _nextAim = Time.unscaledTime + 0.1f;
                bool d = Aims(dom), o = Aims(off);
                _aimHand = d || !o ? dom : off;
                AimingAtInteractable = d || o;
            }
            if (VRInput.Get(dom).TriggerDown) return dom;
            if (VRInput.Get(off).TriggerDown) return off;
            return _aimHand;
        }

        public static Transform Find(PlayerController player)
        {
            if (player == null) return null;
            if (player.Pointer == _player) return _source;
            _player = player.Pointer;
            _source = null;
            try
            {
                foreach (var f in typeof(PlayerController).GetFields(BindingFlags.NonPublic | BindingFlags.Static))
                {
                    if (!f.Name.StartsWith("NativeFieldInfoPtr_")) continue;
                    var info = (IntPtr)f.GetValue(null);
                    if (info == IntPtr.Zero || IL2CPP.il2cpp_field_get_offset(info) != RayTransformOffset) continue;
                    string name = f.Name.Substring("NativeFieldInfoPtr_".Length);
                    var prop = typeof(PlayerController).GetProperty(name, BindingFlags.Public | BindingFlags.Instance);
                    _source = prop?.GetValue(player) as Transform;
                    ModLog.Msg($"[VR] Interaction ray comes from PlayerController.{name} ({(_source != null ? _source.name : "null")}).");
                    break;
                }
            }
            catch (Exception e) { ModLog.Warning($"[VR] Could not find the interaction ray transform: {e.Message}"); }
            return _source;
        }

        public static void Begin(PlayerController player)
        {
            _moved = false;
            TargetIsPhysical = false;
            if (!VRGameInput.Gameplay) return;
            ActiveHand = ChooseHand();
            if (!VRInput.Get(ActiveHand).PoseValid) return;
            var t = Find(player);
            if (t == null) return;
            VRHands.GetPointer(ActiveHand, out var p, out var r);
            TargetIsPhysical = RayHitsPhysical(player, p, r * Vector3.forward);
            _savedPos = t.localPosition;
            _savedRot = t.localRotation;
            t.SetPositionAndRotation(p, r);
            _moved = true;
        }

        private static Interactable _otherGlow;
        private static float _nextOtherGlow;

        /// <summary>The game's ray follows one hand. Whatever the other hand points at lights up in the same way.</summary>
        public static void UpdateOtherHand(PlayerController player)
        {
            if (Time.unscaledTime < _nextOtherGlow) return;
            _nextOtherGlow = Time.unscaledTime + 0.1f;
            try
            {
                var c = player.m_Interaction;
                var other = ActiveHand == Hand.Left ? Hand.Right : Hand.Left;
                Interactable target = null;
                if (c != null && VRGameInput.Gameplay && VRInput.Get(other).PoseValid && !VRWeapon.BlocksHand(other))
                {
                    VRHands.GetPointer(other, out var p, out var r);
                    if (Physics.SphereCast(p, c.m_SphereCastThickness, r * Vector3.forward, out var hit, c.m_LookDistance, ~c.m_IgnoreLayers.value))
                    {
                        var found = hit.transform.GetComponent<Interactable>();
                        if (found != null && found.Active) target = found;
                    }
                }

                var main = c?.Interactable;
                if (target != null && main != null && target.Pointer == main.Pointer) target = null; // already lit by the game's ray

                var previous = _otherGlow;
                bool same = previous != null && target != null && previous.Pointer == target.Pointer;
                if (previous != null && !same && (main == null || previous.Pointer != main.Pointer)) previous.InteractExit();
                if (target != null && !same) target.InteractEnter();
                _otherGlow = target;
            }
            catch { _otherGlow = null; /* it was destroyed */ }
        }

        /// <summary>What this hand's pointing lights up right now (the game's own ray, or the other hand's).</summary>
        public static Interactable LitFor(Hand hand)
        {
            try
            {
                if (hand == ActiveHand) return GameManager.Instance?.Player?.m_Interaction?.Interactable;
                return _otherGlow;
            }
            catch { return null; }
        }

        public static void End()
        {
            if (!_moved || _source == null) return;
            _moved = false;
            try { _source.SetLocalPositionAndRotation(_savedPos, _savedRot); } catch { /* destroyed */ }
        }
    }

    [HarmonyPatch(typeof(PlayerController), nameof(PlayerController.Update))]
    internal static class PlayerUpdateRayPatch
    {
        private static void Prefix(PlayerController __instance) => InteractionSource.Begin(__instance);
        private static void Postfix(PlayerController __instance)
        {
            InteractionSource.End();
            InteractionSource.UpdateOtherHand(__instance);
        }
        private static Exception Finalizer(Exception __exception) { InteractionSource.End(); return __exception; }
    }

    // ---------------------------------------------------------------- inputs the game reads from the gamepad directly

    /// <summary>PlayerController polls these buttons itself for run toggle, jump and the seeing tool.</summary>
    [HarmonyPatch(typeof(GamepadInput), nameof(GamepadInput.GetButtonDown))]
    internal static class GamepadButtonDownPatch
    {
        private static void Postfix(InputControlType inputControlType, ref bool __result)
        {
            __result = false; // a real gamepad is ignored in VR
            if (!VRGameInput.Gameplay) return;
            switch (inputControlType)
            {
                case InputControlType.LeftStickButton: __result = VRInput.RunDown; break;
                case InputControlType.Action1: __result = VRGameInput.Dom.PrimaryDown; break;
                // LeftTrigger was the seeing tool: it is only ever taken from the shirt pocket by hand.
            }
        }
    }

    [HarmonyPatch(typeof(GamepadInput), nameof(GamepadInput.GetButton))]
    internal static class GamepadButtonPatch { private static void Postfix(ref bool __result) => __result = false; }

    [HarmonyPatch(typeof(GamepadInput), nameof(GamepadInput.GetButtonUp))]
    internal static class GamepadButtonUpPatch { private static void Postfix(ref bool __result) => __result = false; }

    [HarmonyPatch(typeof(GamepadInput), nameof(GamepadInput.GetAxis))]
    internal static class GamepadAxisPatch { private static void Postfix(ref float __result) => __result = 0f; }

    [HarmonyPatch(typeof(GamepadInput), nameof(GamepadInput.GetAxisRaw))]
    internal static class GamepadAxisRawPatch { private static void Postfix(ref float __result) => __result = 0f; }

    // ---------------------------------------------------------------- physical buttons: no glow, no trigger

    [HarmonyPatch(typeof(Interactable), nameof(Interactable.InteractEnter))]
    internal static class InteractEnterPatch
    {
        private static bool Prefix(Interactable __instance)
        {
            if (VRPhysicalButtons.IsButtonTarget(__instance)) return false;
            if (VRHingedLids.IsLid(__instance)) return VRHingedLids.AllowGlow;
            if (VRItemDock.IsSlot(__instance)) return VRItemDock.AllowGlow || VRItemDock.TriggerWorks(__instance);
            if (VRLevers.IsLever(__instance)) return VRLevers.AllowGlow;
            if (VRDoors.IsDoorPart(__instance)) return false;
            if (VRTouchables.IsLit(__instance)) return false; // lift buttons light when pressed, not looked at
            return true;
        }
    }

    [HarmonyPatch(typeof(Interactable), nameof(Interactable.AllowShimmer))]
    internal static class AllowShimmerPatch
    {
        private static void Prefix(Interactable __instance, ref bool _active)
        {
            if (VRPhysicalButtons.IsButtonTarget(__instance)) _active = false;
        }
    }

    [HarmonyPatch(typeof(Interactable), nameof(Interactable.SetShimmerActiveState))]
    internal static class ShimmerStatePatch
    {
        private static void Prefix(Interactable __instance, ref bool _active)
        {
            if (VRPhysicalButtons.IsButtonTarget(__instance)) _active = false;
        }
    }

    // ---------------------------------------------------------------- trunks and the generator

    [HarmonyPatch(typeof(InteractableTrunk), nameof(InteractableTrunk.Init))]
    internal static class TrunkInitPatch
    {
        private static void Postfix(InteractableTrunk __instance) => VRHingedLids.Register(__instance);
    }

    [HarmonyPatch(typeof(InteractableTrunk), nameof(InteractableTrunk.OnInteract))]
    internal static class TrunkInteractPatch
    {
        private static void Postfix(InteractableTrunk __instance) => VRHingedLids.OnGameOpened(__instance);
    }

    [HarmonyPatch(typeof(InteractableTrunk), nameof(InteractableTrunk.ForceOpen))]
    internal static class TrunkForceOpenPatch
    {
        private static void Postfix(InteractableTrunk __instance) => VRHingedLids.OnForceOpened(__instance);
    }

    [HarmonyPatch(typeof(CH1InkMachineRevealController), nameof(CH1InkMachineRevealController.InitOnComplete))]
    internal static class GeneratorDockPatch
    {
        private static void Postfix(CH1InkMachineRevealController __instance) => VRItemDock.Bind(__instance);
    }

    [HarmonyPatch(typeof(CH1Pedestal), nameof(CH1Pedestal.InitOnComplete))]
    internal static class PedestalDockPatch
    {
        private static void Postfix(CH1Pedestal __instance)
        {
            if (__instance.m_Collectable != null) VRRegularInteractables.Register(__instance.m_Collectable, RegularKind.Collectible);
            VRItemDock.AddPedestal(__instance);
        }
    }

    // ---------------------------------------------------------------- items in chapters 2 to 5

    /// <summary>
    /// The swollen searcher crushed in the sewer drops a valve wheel and its hard hat. The game only hands over the
    /// wheel at that moment. The wheel is carried and goes to your inventory when let go. The hat is just a prop.
    /// </summary>
    [HarmonyPatch(typeof(CH2SewerController), nameof(CH2SewerController.KillJack))]
    internal static class SewerValveItemPatch
    {
        private static void Postfix(CH2SewerController __instance)
        {
            var wheel = __instance.m_ValvePickup;
            VRValves.Forget(wheel);
            if (wheel != null && __instance.m_Valve != null) VRItemDock.AddPair(wheel, __instance.m_Valve.m_EmptyValve);
            if (wheel != null && !VRRegularInteractables.IsRegular(wheel)) VRRegularInteractables.Register(wheel, RegularKind.Collectible);
            var jack = __instance.m_Jack;
            if (jack != null) VRRegularInteractables.RegisterObject(jack.m_Hat);
        }
    }

    /// <summary>The end of chapter 2: tied to the beam until the rope snaps. The method is long and specific to this scene.</summary>
    [HarmonyPatch(typeof(CH2SacrificeController), nameof(CH2SacrificeController.Activate))]
    internal static class SacrificeTiedPatch
    {
        private static void Postfix(CH2SacrificeController __instance) => VRTied.Begin(__instance);
    }

    /// <summary>Chapter 3's hiding closets open by hand. The method is specific to this class and long enough to hook.</summary>
    [HarmonyPatch(typeof(LittleMiracleStationController), nameof(LittleMiracleStationController.InitOnComplete))]
    internal static class ClosetPatch
    {
        private static void Postfix(LittleMiracleStationController __instance) => VRClosets.Register(__instance);
    }

    [HarmonyPatch(typeof(CH2LostKeysController), nameof(CH2LostKeysController.InitOnComplete))]
    internal static class LostKeysItemPatch
    {
        private static void Postfix(CH2LostKeysController __instance)
        {
            if (__instance.m_Keys != null) VRRegularInteractables.Register(__instance.m_Keys, RegularKind.Collectible);
        }
    }

    [HarmonyPatch(typeof(CH3BoneController), nameof(CH3BoneController.InitOnComplete))]
    internal static class BoneItemPatch
    {
        private static void Postfix(CH3BoneController __instance)
        {
            if (__instance.m_Boris != null) VRItemDock.AddPair(__instance.m_Bone, __instance.m_Boris.Interact);
        }
    }

    [HarmonyPatch(typeof(CH3SafehouseLever), nameof(CH3SafehouseLever.InitOnComplete))]
    internal static class SafehouseLeverItemPatch
    {
        private static void Postfix(CH3SafehouseLever __instance)
        {
            VRItemDock.AddPair(__instance.m_Handle, __instance.m_Panel);
            VRLevers.AddSafehouse(__instance);
        }
    }

    [HarmonyPatch(typeof(CH3GearPanel), nameof(CH3GearPanel.InitOnComplete))]
    internal static class GearPanelItemPatch
    {
        private static void Postfix(CH3GearPanel __instance) => VRItemDock.AddDelivery("gears", __instance.m_Gear);
    }

    [HarmonyPatch(typeof(CH3GearTaskController), nameof(CH3GearTaskController.GearDropOnComplete))]
    internal static class PiperGearItemPatch
    {
        private static void Postfix(Interactable gear) => VRItemDock.AddDelivery("gears", gear);
    }

    /// <summary>
    /// The ink pressure puzzles: the little door in front of the power core swings open by hand, and the core can
    /// only be picked up once the game has made it collectable, at the end of the door's swing. Taken earlier, the
    /// game ignored it and it was left floating loose.
    /// </summary>
    [HarmonyPatch(typeof(CH3InkPressurePuzzle), nameof(CH3InkPressurePuzzle.InitOnComplete))]
    internal static class PowerCoreDoorPatch
    {
        private static void Postfix(CH3InkPressurePuzzle __instance)
        {
            VRValves.Forget(__instance.m_Collectable);
            VRValves.Forget(__instance.m_Door);
            var puzzle = __instance;
            VRHingedLids.RegisterPuzzleDoor(__instance.m_Door, () => Solved.Contains(puzzle.Pointer));
        }

        internal static readonly System.Collections.Generic.HashSet<System.IntPtr> Solved = new System.Collections.Generic.HashSet<System.IntPtr>();
    }

    /// <summary>
    /// The puzzle's valves stop working once its ink is all the way up: from then on its door can be swung open
    /// (the game wires the door up in the same step).
    /// </summary>
    [HarmonyPatch(typeof(CH3InkPressurePuzzle), nameof(CH3InkPressurePuzzle.DisableInteraction))]
    internal static class PowerCorePuzzleSolvedPatch
    {
        private static void Postfix(CH3InkPressurePuzzle __instance) => PowerCoreDoorPatch.Solved.Add(__instance.Pointer);
    }

    [HarmonyPatch(typeof(CH3InkPressurePuzzle), nameof(CH3InkPressurePuzzle.ForceComplete))]
    internal static class PowerCorePuzzleLoadedPatch
    {
        private static void Postfix(CH3InkPressurePuzzle __instance) => VRHingedLids.OnPuzzleDoorForced(__instance.m_Door);
    }

    [HarmonyPatch(typeof(CH3InkPressurePuzzle), nameof(CH3InkPressurePuzzle._HandleDoorOnInteracted_b__26_0))]
    internal static class PowerCoreItemPatch
    {
        private static void Postfix(CH3InkPressurePuzzle __instance)
        {
            VRValves.Forget(__instance.m_Collectable);
            VRItemDock.AddDelivery("cores", __instance.m_Collectable);
        }
    }

    [HarmonyPatch(typeof(CH3PowerCoreTaskController), nameof(CH3PowerCoreTaskController.GearDropOnComplete))]
    internal static class StrikerCoreItemPatch
    {
        private static void Postfix(Interactable powerCore) => VRItemDock.AddDelivery("cores", powerCore);
    }

    [HarmonyPatch(typeof(CH3ProjectionistTaskController), nameof(CH3ProjectionistTaskController.InitOnComplete))]
    internal static class HeartItemPatch
    {
        private static void Postfix(CH3ProjectionistTaskController __instance)
        {
            VRItemDock.AddDelivery("hearts", __instance.m_FirstHeart);
            if (__instance.m_Hearts == null) return;
            foreach (var heart in __instance.m_Hearts) VRItemDock.AddDelivery("hearts", heart);
        }
    }

    [HarmonyPatch(typeof(CH3BaseTaskController), nameof(CH3BaseTaskController.SendOnRestart))]
    internal static class TaskRestartItemPatch
    {
        private static void Postfix() => VRItemDock.ResetDeliveries();
    }

    [HarmonyPatch(typeof(CH4AccountingController), nameof(CH4AccountingController.InitOnComplete))]
    internal static class AccountingValveItemPatch
    {
        // The valve on the floor is carried to the hatch, fitted, and then turned to open it.
        private static void Postfix(CH4AccountingController __instance)
        {
            VRValves.Exclude(__instance.m_FloorValve);
            VRValves.Exclude(__instance.m_HatchValve);
            VRItemDock.AddPair(__instance.m_FloorValve, __instance.m_HatchValve, turnAfterPlace: true);
        }
    }

    [HarmonyPatch(typeof(CH4BridgeMachine), nameof(CH4BridgeMachine.InitOnComplete))]
    internal static class BridgeGearItemPatch
    {
        // Its "missing gear" is the place the gear goes (shown as a highlight), not a gear to pick up: the gear the
        // ink machine makes is paired with it when it is made.
        private static void Postfix(CH4BridgeMachine __instance) => VRInkMaker.AddBridge(__instance);
    }

    [HarmonyPatch(typeof(CH4MaintenanceController), nameof(CH4MaintenanceController.InitOnComplete))]
    internal static class DiscItemPatch
    {
        private static void Postfix(CH4MaintenanceController __instance)
        {
            if (__instance.m_Disc != null) VRRegularInteractables.Register(__instance.m_Disc, RegularKind.Collectible);
        }
    }

    [HarmonyPatch(typeof(Holdable), nameof(Holdable.OnInteract))]
    internal static class HoldableCarryPatch
    {
        private static void Postfix(Holdable __instance) => VRItemDock.HideHeldModel(__instance);
    }

    // ---------------------------------------------------------------- projector buttons follow their projector

    [HarmonyPatch(typeof(ProjectorController), nameof(ProjectorController.InitTurnOn))]
    internal static class ProjectorInitOnPatch { private static void Postfix(ProjectorController __instance) => VRPhysicalButtons.OnProjector(__instance, true); }

    [HarmonyPatch(typeof(ProjectorController), nameof(ProjectorController.InitTurnOff))]
    internal static class ProjectorInitOffPatch { private static void Postfix(ProjectorController __instance) => VRPhysicalButtons.OnProjector(__instance, false); }

    [HarmonyPatch(typeof(ProjectorController), nameof(ProjectorController.TurnOn))]
    internal static class ProjectorOnPatch { private static void Postfix(ProjectorController __instance) => VRPhysicalButtons.OnProjector(__instance, true); }

    [HarmonyPatch(typeof(ProjectorController), nameof(ProjectorController.TurnOff))]
    internal static class ProjectorOffPatch { private static void Postfix(ProjectorController __instance) => VRPhysicalButtons.OnProjector(__instance, false); }

    [HarmonyPatch(typeof(ProjectorController), nameof(ProjectorController.TurnOffSilent))]
    internal static class ProjectorOffSilentPatch { private static void Postfix(ProjectorController __instance) => VRPhysicalButtons.OnProjector(__instance, false); }

    [HarmonyPatch(typeof(CH2RecordingStudioController), nameof(CH2RecordingStudioController.InitOnComplete))]
    internal static class StudioProjectorPatch
    {
        private static void Postfix(CH2RecordingStudioController __instance) =>
            VRPhysicalButtons.AddToProjector(__instance.m_ProjectorInteract, __instance.m_ProjectorController);
    }

    [HarmonyPatch(typeof(InteractableInputController), nameof(InteractableInputController.Interact))]
    internal static class ControllerInteractPatch
    {
        private static bool Prefix(InteractableInputController __instance) => !InteractionSource.IsPhysical(__instance.Interactable);
    }

    [HarmonyPatch(typeof(BaseWeapon), nameof(BaseWeapon.Init))]
    internal static class WeaponPickupPatch { private static void Postfix(BaseWeapon __instance) => VRWeapon.Register(__instance); }

    /// <summary>A gun's shot comes out of the gun, not the camera (your head).</summary>
    [HarmonyPatch(typeof(BaseWeapon), nameof(BaseWeapon.CheckHitRaycast))]
    internal static class GunAimPatch
    {
        private static bool Prefix(BaseWeapon __instance)
        {
            var gun = __instance.TryCast<GunWeapon>();
            return gun == null || !VRGuns.Fire(gun);
        }
    }

    [HarmonyPatch(typeof(CH3WeaponStation), nameof(CH3WeaponStation.Init))]
    internal static class WeaponStationPatch { private static void Postfix(CH3WeaponStation __instance) => VRWeapon.AddStation(__instance); }

    /// <summary>The station's door: what it holds can only be taken once the door is all the way open.</summary>
    [HarmonyPatch(typeof(CH3WeaponStation), nameof(CH3WeaponStation.Open))]
    internal static class WeaponStationOpenPatch { private static void Prefix(CH3WeaponStation __instance) => VRWeapon.StationOpening(__instance); }

    [HarmonyPatch(typeof(CH3WeaponStation), nameof(CH3WeaponStation.SendOnOpen))]
    internal static class WeaponStationOpenedPatch { private static void Prefix(CH3WeaponStation __instance) => VRWeapon.StationOpened(__instance); }

    [HarmonyPatch(typeof(CH3WeaponStation), nameof(CH3WeaponStation.Close))]
    internal static class WeaponStationClosePatch { private static void Prefix(CH3WeaponStation __instance) => VRWeapon.StationClosing(__instance); }

    // ---------------------------------------------------------------- chapter 4's carnival games, by hand

    [HarmonyPatch(typeof(WinnableMiniGameBaseController), nameof(WinnableMiniGameBaseController.HandleOnGameStart))]
    internal static class CarnivalStartPatch { private static void Prefix(WinnableMiniGameBaseController __instance) => VRCarnival.Begin(__instance); }

    /// <summary>The game would walk you to its booth and take the view: in VR you play where you stand.</summary>
    [HarmonyPatch(typeof(WinnableMiniGameBaseController), nameof(WinnableMiniGameBaseController.PrepPlayerForGame))]
    internal static class CarnivalPrepPatch { private static bool Prefix(WinnableMiniGameBaseController __instance) => VRCarnival.Prep(__instance); }

    /// <summary>The game would walk you back from its booth: in VR the item just floats back to the counter.</summary>
    [HarmonyPatch(typeof(WinnableMiniGameBaseController), nameof(WinnableMiniGameBaseController.HandleOnQuitGame))]
    internal static class CarnivalQuitPatch { private static bool Prefix(WinnableMiniGameBaseController __instance) => VRCarnival.Quit(__instance); }

    [HarmonyPatch(typeof(GameCamera), nameof(GameCamera.ExitFreeRoamCam))]
    internal static class CarnivalCameraPatch { private static bool Prefix() => !VRCarnival.Suppress; }

    [HarmonyPatch(typeof(PlayerController), nameof(PlayerController.SetCollision))]
    internal static class CarnivalCollisionPatch { private static bool Prefix() => !VRCarnival.Suppress; }

    /// <summary>The ball booth, once open: three balls on its counter, thrown by hand.</summary>
    [HarmonyPatch(typeof(Minigame_BallToss), nameof(Minigame_BallToss.Activate))]
    internal static class BallBoothOpenPatch { private static void Postfix(Minigame_BallToss __instance) => VRCarnival.AddBallBooth(__instance); }

    [HarmonyPatch(typeof(Minigame_BallToss), nameof(Minigame_BallToss.ForceOpen))]
    internal static class BallBoothForcePatch { private static void Postfix(Minigame_BallToss __instance) => VRCarnival.AddBallBooth(__instance); }

    [HarmonyPatch(typeof(Minigame_BallToss), nameof(Minigame_BallToss.InitOnComplete))]
    internal static class BallBoothInitPatch { private static void Postfix(Minigame_BallToss __instance) => VRCarnival.AddBallBooth(__instance); }

    [HarmonyPatch(typeof(Minigame_ShootingGallery), nameof(Minigame_ShootingGallery.Update))]
    internal static class GalleryAimPatch
    {
        private static void Prefix() => VRCarnival.BeforeGalleryUpdate();
        private static void Postfix() => VRCarnival.AfterGalleryUpdate();
    }

    [HarmonyPatch(typeof(Minigame_Hammer), nameof(Minigame_Hammer.DOHammerHit))]
    internal static class HammerBlowPatch { private static void Prefix(Minigame_Hammer __instance) => VRCarnival.BeforeHammerHit(__instance); }

    // ---------------------------------------------------------------- chapter 4's lift, vent and ride; chapter 3's opening

    [HarmonyPatch(typeof(CH4Cart), nameof(CH4Cart.HandleCartInteractionOnInteracted))]
    internal static class LiftNoTurnPatch { private static void Prefix() => VRRig.NoTurn(); }

    [HarmonyPatch(typeof(CH3OpeningSequenceController), nameof(CH3OpeningSequenceController.Activate))]
    internal static class Chapter3OpeningNoTurnPatch { private static void Prefix() => VRRig.NoTurn(); }

    [HarmonyPatch(typeof(CH4HoldingRoomController), nameof(CH4HoldingRoomController.HandleEnterVentOnComplete))]
    internal static class VentInPatch { private static void Postfix() => VRRig.SetConfined(true); }

    [HarmonyPatch(typeof(CH4VentController), nameof(CH4VentController.HandleVentExitTriggerOnEnter))]
    internal static class VentOutPatch { private static void Prefix() => VRRig.SetConfined(false); }

    [HarmonyPatch(typeof(CH4ProjectionistBendyFight), nameof(CH4ProjectionistBendyFight.Activate))]
    internal static class FightStartPatch
    {
        // Over once the game has switched the fight off and Bendy is gone.
        private static void Prefix(CH4ProjectionistBendyFight __instance) =>
            VRClosets.SetMustStay(true, () => __instance != null && ((__instance.m_Battle != null && __instance.m_Battle.activeInHierarchy) || __instance.m_IsBendyActive));
    }

    [HarmonyPatch(typeof(CH4ProjectionistBendyFight), nameof(CH4ProjectionistBendyFight.EventOnComplete))]
    internal static class FightEndPatch { private static void Postfix() => VRClosets.SetMustStay(false); }

    [HarmonyPatch(typeof(CH4ProjectionistBendyFight), nameof(CH4ProjectionistBendyFight.ForceComplete))]
    internal static class FightSkipPatch { private static void Postfix() => VRClosets.SetMustStay(false); }

    [HarmonyPatch(typeof(CH4CartRide), nameof(CH4CartRide.OnCartEntered))]
    internal static class RideInPatch
    {
        private static void Postfix(CH4CartRide __instance)
        {
            var ride = __instance;
            VRRig.SetConfined(true, () => ride != null && ride.IsInCart);
            // The view turns with the cart, so seated you face the way it goes.
            VRRig.FollowHeading(() => ride != null && ride.IsInCart ? ride.m_CameraPoint : null);
        }
    }

    /// <summary>
    /// The haunted house ride's end: the game never clears its "in the cart" flag, so the ride's confinement (no
    /// crouching) would last for the rest of the chapter. The view keeps following the cart's seat: letting it go made
    /// the chapter's later cutscenes turn the view.
    /// </summary>
    [HarmonyPatch(typeof(CH4HauntedHouseController), nameof(CH4HauntedHouseController.CartRideOnComplete))]
    internal static class RideOutPatch
    {
        private static void Prefix()
        {
            VRRig.SetConfined(false);
        }
    }

    /// <summary>Soup cans the game makes later, or puts back after one has burst: thrown by hand too.</summary>
    [HarmonyPatch(typeof(ThrowableObject), nameof(ThrowableObject.InitOnComplete))]
    internal static class CanMadePatch
    {
        private static void Postfix(ThrowableObject __instance)
        {
            var can = __instance.TryCast<BaconSoupWeapon>();
            if (can != null) VRLaterChapters.AddCanLater(can);
        }
    }

    /// <summary>
    /// A soup can bursting. The game plays its landing sound only for a soft bump, and a hard hit bursts it in
    /// silence; a throw by hand is nearly always hard, so most cans made no sound. Every burst now sounds.
    /// </summary>
    [HarmonyPatch(typeof(BaconSoupWeapon), nameof(BaconSoupWeapon.DoHitStuff))]
    internal static class CanBurstSoundPatch
    {
        private static void Prefix(BaconSoupWeapon __instance) => VRLaterChapters.CanLandSound(__instance);
    }

    /// <summary>A soup can put (back) on its shelf: a can thrown by hand lies there instead.</summary>
    [HarmonyPatch(typeof(ThrowWeaponRespawner), nameof(ThrowWeaponRespawner.GenerateThrowWeapon))]
    internal static class ShelfCanPatch
    {
        private static void Postfix(ThrowWeaponRespawner __instance)
        {
            try { if (__instance.m_ThrowWeapon != null) VRLaterChapters.ShelfCan(__instance.m_ThrowWeapon); } catch { }
        }
    }

    [HarmonyPatch(typeof(ThrowableObject), nameof(ThrowableObject.Reset))]
    internal static class CanBackPatch
    {
        private static void Postfix(ThrowableObject __instance)
        {
            var can = __instance.TryCast<BaconSoupWeapon>();
            if (can != null) VRLaterChapters.AddCanLater(can);
        }
    }

    /// <summary>The ink-making machine: its handle is spun round, its dial on the other side twisted like a knob.</summary>
    [HarmonyPatch(typeof(InkMakerController), nameof(InkMakerController.InitOnComplete))]
    internal static class InkMakerPatch
    {
        private static void Postfix(InkMakerController __instance)
        {
            VRValves.AddCrank(__instance.m_Crank, 360f);
            // The dial is turned by hand (VRInkMaker): neither a tap nor the trigger moves it.
            VRInkMaker.Add(__instance); // what it makes is set up as it comes out
        }
    }

    [HarmonyPatch(typeof(InkMakerController), nameof(InkMakerController.MakerOnComplete))]
    internal static class InkMakerMadePatch { private static void Postfix() => VRInkMaker.Made(); }

    /// <summary>Chapter 5's pipe machine: its dial is turned by hand as chapter 4's is; the pipes it makes are carried.</summary>
    [HarmonyPatch(typeof(CH5InkMakerController), nameof(CH5InkMakerController.InitOnComplete))]
    internal static class PipeMakerPatch
    {
        private static void Postfix(CH5InkMakerController __instance)
        {
            VRInkMaker.Add(__instance);
        }
    }

    [HarmonyPatch(typeof(CH5InkMakerController), nameof(CH5InkMakerController.MakerOnComplete))]
    internal static class PipeMakerMadePatch { private static void Postfix() => VRInkMaker.Made(); }

    /// <summary>
    /// Chapter 4's first book: the game turns its camera to the shelf and back. In VR the view stays with you until you
    /// can move again: after its camera flight the game keeps you locked a little longer, and following the camera then
    /// swung the view about.
    /// </summary>
    [HarmonyPatch(typeof(CH4AccountingController), nameof(CH4AccountingController.HandleInitialBookOnInteracted))]
    internal static class FirstBookHoldViewPatch
    {
        private static void Prefix()
        {
            VRRig.HoldView(true, untilFree: true);
            // And for a while after: nothing the game does to its camera or to Henry's facing turns the view.
            VRRig.NoTurn(strict: true, seconds: 20f, untilLeft: false);
        }
    }

    /// <summary>Chapter 5: once Sammy is beaten (his mask off) and through the fight's end, nothing turns the view.</summary>
    [HarmonyPatch(typeof(CH5LostHarborSammyController), nameof(CH5LostHarborSammyController.HandleSammyOnRemoveMask))]
    internal static class SammyBeatenNoTurnPatch { private static void Prefix() => VRRig.NoTurn(strict: true); }

    [HarmonyPatch(typeof(CH5LostHarborSammyController), nameof(CH5LostHarborSammyController.HandleOnGetAxe))]
    internal static class SammyAxeNoTurnPatch { private static void Prefix() => VRRig.NoTurn(strict: true); }

    /// <summary>Chapter 5, the fight's end: Sammy grabs you and the game carries its camera; the view goes with it as in
    /// the game, only never turned left or right.</summary>
    [HarmonyPatch(typeof(SammyLawrence_Ai), nameof(SammyLawrence_Ai.TriggerDeath))]
    internal static class SammyGrabNoTurnPatch { private static void Prefix() => VRRig.NoTurn(strict: true); }

    /// <summary>Chapter 5's vault: opening the glowing box flies the game's camera to it. In VR the view stays put.</summary>
    [HarmonyPatch(typeof(CH5Vault), nameof(CH5Vault.HandleInteractableOnInteracted))]
    internal static class VaultBoxHoldViewPatch { private static void Postfix() => VRRig.HoldView(true, untilFree: true); }

    /// <summary>
    /// Dying: while the screen is black the game puts you at the start of the ink tunnel (twice: as it goes black and
    /// as it comes back). The view is turned to face the tunnel's far end, where you walk.
    /// </summary>
    [HarmonyPatch(typeof(DeathController.__c__DisplayClass12_0), nameof(DeathController.__c__DisplayClass12_0._HandlePlayerOnDeath_b__0))]
    internal static class DeathFaceTunnelPatch
    {
        private static void Postfix(DeathController.__c__DisplayClass12_0 __instance) => Face(__instance, 8f);

        internal static void Face(DeathController.__c__DisplayClass12_0 c, float seconds)
        {
            try
            {
                var d = c.__4__this;
                if (d == null || d.m_StartLocation == null) return;
                var start = d.m_StartLocation.position;
                var dir = d.m_ExitTrigger != null ? ((Component)d.m_ExitTrigger).transform.position - start : d.m_StartLocation.forward;
                VRRig.FaceToward(dir, seconds);
            }
            catch { /* leave the view be */ }
        }
    }

    [HarmonyPatch(typeof(DeathController.__c__DisplayClass12_0), nameof(DeathController.__c__DisplayClass12_0._HandlePlayerOnDeath_b__1))]
    internal static class DeathFaceTunnelEndPatch
    {
        // Once more as the game puts you there again, then free as the picture comes back.
        private static void Postfix(DeathController.__c__DisplayClass12_0 __instance) => DeathFaceTunnelPatch.Face(__instance, 0.15f);
    }

    /// <summary>Chapter 1's end: Bendy at the exit, the floor breaking and the fall into the ink. The view is never turned.</summary>
    [HarmonyPatch(typeof(CH1BendyFinaleController), nameof(CH1BendyFinaleController.HandleExitEventTriggerOnEnter))]
    internal static class Chapter1ExitNoTurnPatch { private static void Prefix() => VRRig.NoTurn(strict: true, seconds: 30f, untilLeft: false); }

    [HarmonyPatch(typeof(CH1BendyFinaleController), nameof(CH1BendyFinaleController.HandleOnFallingEventTriggerOnEnter))]
    internal static class Chapter1FallNoTurnPatch { private static void Prefix() => VRRig.NoTurn(strict: true, seconds: 30f, untilLeft: false); }

    /// <summary>Chapter 2's end: the soup can rolling round the corner and Boris. The view is never turned.</summary>
    [HarmonyPatch(typeof(CH2ClosingSequenceController), nameof(CH2ClosingSequenceController.HandleFinalTriggerOnEnter))]
    internal static class Chapter2EndNoTurnPatch { private static void Prefix() => VRRig.NoTurn(strict: true, seconds: 60f, untilLeft: false); }

    /// <summary>Chapter 5: the plank that breaks under you and the fall after it. The view is never turned.</summary>
    [HarmonyPatch(typeof(CH5LostHarbour), nameof(CH5LostHarbour.HandlePlankBreakTriggerOnEnter))]
    internal static class PlankBreakNoTurnPatch { private static void Prefix() => VRRig.NoTurn(strict: true, seconds: 30f, untilLeft: false); }

    [HarmonyPatch(typeof(CH5LostHarbour), nameof(CH5LostHarbour.HandleFallTriggerOnEnter))]
    internal static class PlankFallNoTurnPatch { private static void Prefix() => VRRig.NoTurn(strict: true, seconds: 30f, untilLeft: false); }

    /// <summary>Chapter 5's ending: the cutscene showing the end reel, Bendy's reveal at the final fight and the real world.</summary>
    [HarmonyPatch(typeof(CH5ThroneRoom), nameof(CH5ThroneRoom.HandleAudioLogOnInteracted))]
    internal static class EndReelNoTurnPatch { private static void Prefix() => VRRig.NoTurn(strict: true); }

    [HarmonyPatch(typeof(CH5TheEnd), nameof(CH5TheEnd.HandleReelStationOnComplete))]
    internal static class TheEndNoTurnPatch { private static void Prefix() => VRRig.NoTurn(strict: true); }

    /// <summary>Chapter 5's pillar room (the giant ink tubes): turning a power station's valve plays a little camera turn. It never turns the view.</summary>
    [HarmonyPatch(typeof(CH5PowerStation), nameof(CH5PowerStation.HandleValveOnInteracted))]
    internal static class PowerValveNoTurnPatch { private static void Prefix() => VRRig.NoTurn(strict: true); }

    [HarmonyPatch(typeof(CH5BendyArena), nameof(CH5BendyArena.HandleOnStartUpComplete))]
    internal static class FinalFightNoTurnPatch { private static void Prefix() => VRRig.NoTurn(strict: true); }

    [HarmonyPatch(typeof(CH5BendyArena), nameof(CH5BendyArena.InternalActivate))]
    internal static class FinalFightStartNoTurnPatch { private static void Prefix() => VRRig.NoTurn(strict: true, seconds: 40f, untilLeft: false); }

    /// <summary>The real world at the very end: no cutscene turns the view, and the hands are skin as they really are.</summary>
    [HarmonyPatch(typeof(CH5ClosingSequenceController), nameof(CH5ClosingSequenceController.Activate))]
    internal static class RealWorldPatch
    {
        private static void Prefix()
        {
            VRRig.NoTurn(strict: true, seconds: 3600f, untilLeft: false);
            VRCustomHand.SetLook(VRCustomHand.Look.Real);
        }
    }

    /// <summary>The apartment at the very end: chapter 1 gets ready (asleep) to lie behind the front door.</summary>
    [HarmonyPatch(typeof(JoeyApartmentController), nameof(JoeyApartmentController.InitOnComplete))]
    internal static class EndingApartmentPatch { private static void Postfix(JoeyApartmentController __instance) => VREnding.OnApartmentLoaded(__instance); }

    /// <summary>
    /// The apartment opens from white. The game's loader also leaves its black screen up there, and nothing ever
    /// takes it down. On a monitor the room covers it, but the headset shows it as a fade, so you stayed in the dark.
    /// It is taken down as the apartment begins, and the headset is left white for the game's own fade in from white.
    /// </summary>
    [HarmonyPatch(typeof(JoeyApartmentController), nameof(JoeyApartmentController.Activate))]
    internal static class ApartmentRevealPatch
    {
        private static void Prefix(JoeyApartmentController __instance)
        {
            try { VREnding.OnApartmentActivate(__instance); } catch { }
            // Nothing in the apartment's cutscenes turns your view: Joey's talk, the walk to the door, and after the
            // credits. (The real world's own stop on turning ends with chapter 5's scene.)
            VRRig.NoTurn(strict: true, seconds: 3600f, untilLeft: false);
            try
            {
                var gm = GameManager.Instance;
                if (gm == null) return;
                HideBlockerPatch.Quiet = true;
                try { gm.HideScreenBlocker(0f, 0f, null); } finally { HideBlockerPatch.Quiet = false; }
                VRSystem.FadeColor(0f, 1f, 1f, 1f, 1f);
                ModLog.Msg("[VR] Apartment: the loader's black screen taken down; it opens from white.");
            }
            catch (Exception e) { ModLog.Warning($"[VR] Apartment reveal: {e.Message}"); }
        }
    }

    /// <summary>Joey has finished: the walk through the front door, into chapter 1's real first room.</summary>
    [HarmonyPatch(typeof(JoeyApartmentController), nameof(JoeyApartmentController.HandleJoeyClipsOnComplete))]
    internal static class EndingFinalePatch { private static void Prefix() => VREnding.BeginFinale(); }

    /// <summary>The ending film: on chapter 1's projector wall.</summary>
    [HarmonyPatch(typeof(CH5TheEndCredits), nameof(CH5TheEndCredits.InitOnComplete))]
    internal static class EndingFilmPatch { private static void Postfix(CH5TheEndCredits __instance) => VREnding.ShowFilm(__instance); }

    /// <summary>After the film the game takes you back into the apartment (its post-credits walk): all as the game has it, but Joey unseen.</summary>
    [HarmonyPatch(typeof(JoeyApartmentController), nameof(JoeyApartmentController.ActivatePostCredits))]
    internal static class EndingPostCreditsPatch
    {
        private static void Prefix() => VREnding.End();
        private static void Postfix(JoeyApartmentController __instance)
        {
            VREnding.HideJoey(__instance);
            VRRig.NoTurn(strict: true, seconds: 3600f, untilLeft: false); // the game turns the camera here: you are not turned
        }
    }

    /// <summary>The credits have reached their end (an unlock card may follow; a trigger press then goes on).</summary>
    [HarmonyPatch(typeof(CreditsScreenController), nameof(CreditsScreenController.ActualComplete))]
    internal static class CreditsCompletePatch { private static void Prefix() => VRCredits.OnCompleted(); }

    /// <summary>
    /// A broken plank's pieces (loose bodies the game flings and leaves lying about) can be picked up like any other
    /// loose prop. The game hands them out from SilentDestroy, which every break goes through.
    /// </summary>
    [HarmonyPatch(typeof(Breakable), nameof(Breakable.SilentDestroy))]
    internal static class BrokenPiecesPatch
    {
        private static void Prefix(Breakable __instance, out System.Collections.Generic.List<Transform> __state)
        {
            __state = new System.Collections.Generic.List<Transform>();
            try
            {
                var pieces = __instance.m_Pieces;
                if (pieces == null) return;
                for (int i = 0; i < pieces.Count; i++)
                    if (pieces[i] != null) __state.Add(((Component)pieces[i]).transform);
            }
            catch { /* none */ }
        }

        private static void Postfix(System.Collections.Generic.List<Transform> __state)
        {
            if (__state == null || __state.Count == 0) return;
            ModRunner.Start(Register(__state));
        }

        // After they have flown: the game's push is not undone by taking them on.
        private static System.Collections.IEnumerator Register(System.Collections.Generic.List<Transform> pieces)
        {
            float until = Time.time + 1.5f;
            while (Time.time < until) yield return null;
            foreach (var t in pieces)
                try { if (t != null && t.gameObject.activeInHierarchy) VRRegularInteractables.RegisterObject(t, quiet: true); } catch { }
        }
    }

    /// <summary>The closing credits: on their own curved screen in the headset.</summary>
    [HarmonyPatch(typeof(CreditsScreenController), nameof(CreditsScreenController.InitController))]
    internal static class CreditsPatch { private static void Postfix(CreditsScreenController __instance) => VRCredits.Begin(__instance); }

    /// <summary>Chapter 2: the door slammed shut behind you at the end of Bendy's chase stays shut.</summary>
    [HarmonyPatch(typeof(CH2BendyChaseController), nameof(CH2BendyChaseController.HandleBarricadeTriggerOnEnter))]
    internal static class ChaseDoorSealedPatch { private static void Postfix(CH2BendyChaseController __instance) => VRDoors.Seal(__instance.m_DoorController); }

    /// <summary>The slam's own end: shut for good, whichever way it was reached.</summary>
    [HarmonyPatch(typeof(CH2BendyChaseController), nameof(CH2BendyChaseController.HandleDoorCloseOnComplete))]
    internal static class ChaseDoorClosedPatch { private static void Postfix(CH2BendyChaseController __instance) => VRDoors.Seal(__instance.m_DoorController); }

    /// <summary>
    /// The chase door is the game's alone from the moment its section is set up: never taken hold of, pushed or used
    /// by the player. Opened by hand before the chase, it stayed open through the slam.
    /// </summary>
    [HarmonyPatch]
    internal static class ChaseDoorDonePatch
    {
        private static System.Collections.Generic.IEnumerable<System.Reflection.MethodBase> TargetMethods()
        {
            yield return AccessTools.Method(typeof(CH2BendyChaseController), nameof(CH2BendyChaseController.Activate));
            yield return AccessTools.Method(typeof(CH2BendyChaseController), nameof(CH2BendyChaseController.InitOnComplete));
        }

        private static void Postfix(CH2BendyChaseController __instance)
        {
            try
            {
                if (__instance.m_DoorController != null) VRDoors.Seal(__instance.m_DoorController);
            }
            catch { /* not set up yet */ }
        }
    }

    /// <summary>Every way the game closes or locks a door: the door is the game's again, lock and all.</summary>
    [HarmonyPatch]
    internal static class DoorClosedByGamePatch
    {
        private static System.Collections.Generic.IEnumerable<System.Reflection.MethodBase> TargetMethods()
        {
            foreach (var type in new[] { typeof(BaseDoorController), typeof(DoorController), typeof(CustomDoorController) })
                foreach (var m in type.GetMethods(System.Reflection.BindingFlags.Public | System.Reflection.BindingFlags.Instance | System.Reflection.BindingFlags.DeclaredOnly))
                    if (m.Name == "Close" || m.Name == "ForceClose" || m.Name == "Lock") yield return m;
        }

        private static void Prefix(Il2CppInterop.Runtime.InteropTypes.Il2CppObjectBase __instance) => VRDoors.GameTookOver(__instance.Pointer);
    }

    [HarmonyPatch(typeof(GameCamera), nameof(GameCamera.ExitFreeRoamCam))]
    internal static class FreeRoamEndPatch { private static void Postfix() => VRRig.EndFreeRoamHold(); }

    /// <summary>The end of chapter 3: after the lift crashes, Boris leans over you; the view rises to his face.</summary>
    [HarmonyPatch(typeof(CH3ClosingSequenceController), nameof(CH3ClosingSequenceController.LiftDropOnComplete))]
    internal static class BorisFacePatch
    {
        private static void Prefix(CH3ClosingSequenceController __instance)
        {
            try { VRRig.RaiseToFaceOf(((Component)__instance.m_Boris).transform); }
            catch (System.Exception e) { ModLog.Warning($"[VR] Boris's face: {e.Message}"); }
        }
    }

    /// <summary>When Boris pulls you away, the view goes back to following the game's camera alone.</summary>
    [HarmonyPatch(typeof(CH3ClosingSequenceController), nameof(CH3ClosingSequenceController.DOBorisPull))]
    internal static class BorisPullPatch { private static void Prefix() => VRRig.RaiseToFaceOf(null); }

    /// <summary>The end of chapter 3: from the lift's crash on, nothing can be taken hold of.</summary>
    [HarmonyPatch(typeof(CH3ClosingSequenceController), nameof(CH3ClosingSequenceController.DOLiftDrop))]
    internal static class Chapter3EndNoGrabPatch
    {
        private static void Prefix()
        {
            VRInput.GripBlocked = true;
            ModLog.Msg("[VR] Chapter 3 ending: hands can no longer take hold of anything.");
        }
    }

    /// <summary>Every round the gun really fires kicks it in the hand.</summary>
    [HarmonyPatch(typeof(GunWeapon), nameof(GunWeapon.OnAttack))]
    internal static class GunKickPatch
    {
        private static void Prefix(GunWeapon __instance, out int __state) => __state = __instance.m_ClipCount;

        private static void Postfix(GunWeapon __instance, int __state)
        {
            if (__state > 0 && __instance.m_ClipCount < __state) VRWeapon.Kick();
        }
    }

    /// <summary>A gun reloaded by hand with magazines never reloads itself: empty, it just clicks.</summary>
    [HarmonyPatch(typeof(GunWeapon), nameof(GunWeapon.Reload))]
    internal static class GunReloadPatch
    {
        private static bool Prefix(GunWeapon __instance)
        {
            if (!VRGunMag.Manages(__instance)) return true;
            __instance.m_ReloadCount = 0;
            return false;
        }
    }

    // ---------------------------------------------------------------- Chapter 3 task drops go into the inventory by hand

    // Piper's gear and Striker's power core: registered as soon as the boss is there and again when it dies, so the
    // drop is never picked up with trigger before it has landed.
    [HarmonyPatch(typeof(CH3GearTaskController), nameof(CH3GearTaskController.CheckForPiper))]
    internal static class PiperSpawnPatch { private static void Postfix(CH3GearTaskController __instance) => VRChapter3Tasks.AddBossDrop("gears", __instance.m_Piper?.m_Gear); }

    // The game makes the dropped item when the boss dies, beside it, and slides it to the floor.
    [HarmonyPatch(typeof(CH3GearTaskController), nameof(CH3GearTaskController.HandlePiperOnDeath))]
    internal static class PiperDeathPatch
    {
        private static void Postfix(CH3GearTaskController __instance)
        {
            try { if (__instance.m_Piper != null) VRChapter3Tasks.AddDeliveriesNear("gears", "Gear", ((Component)__instance.m_Piper).transform.position); }
            catch (System.Exception e) { ModLog.Warning($"[VR] Piper drop: {e.Message}"); }
        }
    }

    [HarmonyPatch(typeof(CH3PowerCoreTaskController), nameof(CH3PowerCoreTaskController.HandleStrikerOnDeath))]
    internal static class StrikerDeathPatch
    {
        private static void Postfix(CH3PowerCoreTaskController __instance)
        {
            try { if (__instance.m_Striker != null) VRChapter3Tasks.AddDeliveriesNear("cores", "Core", ((Component)__instance.m_Striker).transform.position); }
            catch (System.Exception e) { ModLog.Warning($"[VR] Striker drop: {e.Message}"); }
        }
    }

    [HarmonyPatch(typeof(CH3ThickInkTaskController), nameof(CH3ThickInkTaskController.HandleFisherOnDeath))]
    internal static class FisherInkDropPatch
    {
        private static void Postfix(CH3ThickInkTaskController __instance)
        {
            try
            {
                var fisher = __instance.m_Fisher;
                var ink = fisher != null && fisher.m_ThickInk != null ? fisher.m_ThickInk.GetComponentInChildren<Interactable>(true) : null;
                if (ink != null) VRChapter3Tasks.AddDrop(ink);
                else if (fisher != null) VRChapter3Tasks.AddDropsNear(((Component)fisher).transform.position);
            }
            catch (System.Exception e) { ModLog.Warning($"[VR] Fisher ink: {e.Message}"); }
        }
    }

    [HarmonyPatch(typeof(CH3ThickInkTaskController), nameof(CH3ThickInkTaskController.HandleSwollenSearcherOnDeath))]
    internal static class SwollenInkDropPatch
    {
        private static void Postfix(Il2CppSystem.Object sender)
        {
            try
            {
                var c = sender != null ? sender.TryCast<Component>() : null;
                if (c != null) VRChapter3Tasks.AddDropsNear(c.transform.position);
            }
            catch (System.Exception e) { ModLog.Warning($"[VR] Swollen ink: {e.Message}"); }
        }
    }

    /// <summary>The Chapter 5 boat's throttle and engine button.</summary>
    [HarmonyPatch(typeof(CH5DemonWorthy), nameof(CH5DemonWorthy.InitOnComplete))]
    internal static class BoatControlsPatch { private static void Postfix(CH5DemonWorthy __instance) => VRSwitches.AddBoat(__instance); }

    /// <summary>Ink enemies, so a swing can strike one while it rises out of the ink.</summary>
    [HarmonyPatch(typeof(Ai.SearcherAi), nameof(Ai.SearcherAi.InitOnComplete))]
    internal static class SearcherSetupPatch { private static void Postfix(Ai.SearcherAi __instance) => VRWeapon.RegisterSearcher(__instance); }

    [HarmonyPatch(typeof(CH3Flashlight), nameof(CH3Flashlight.InitOnComplete))]
    internal static class FlashlightPickupPatch { private static void Postfix(CH3Flashlight __instance) => VRFlashlight.Register(__instance); }

    /// <summary>Melee hits come from the weapon really striking something, so the canned swing never plays.</summary>
    [HarmonyPatch(typeof(MeleeWeapon), nameof(MeleeWeapon.OnAttack))]
    internal static class MeleeSwingPatch { private static bool Prefix() => false; }

    [HarmonyPatch(typeof(Minigame_Darts), nameof(Minigame_Darts.InitOnComplete))]
    internal static class DartBoardPatch { private static void Postfix(Minigame_Darts __instance) => VRDarts.Bind(__instance); }

    // ---------------------------------------------------------------- radios, tape players, save stations, doors

    [HarmonyPatch(typeof(RadioEasterEggController), nameof(RadioEasterEggController.InitOnComplete))]
    internal static class RadioButtonPatch
    {
        private static void Postfix(RadioEasterEggController __instance)
        {
            if (__instance.m_Radio != null) VRPhysicalButtons.AddToRadio(__instance.m_Radio);
        }
    }

    [HarmonyPatch(typeof(AudioLog), nameof(AudioLog.InitOnComplete))]
    internal static class TapePlayerPatch { private static void Postfix(AudioLog __instance) => VRTouchables.Add(__instance, keepTrigger: true); }

    [HarmonyPatch(typeof(SaveStation), nameof(SaveStation.InitOnComplete))]
    internal static class SaveLeverPatch
    {
        // A very short method: the game may share its body with other classes, so check what really called it.
        private static void Postfix(SaveStation __instance)
        {
            if (__instance != null && __instance.TryCast<SaveStation>() != null) VRLevers.AddSaveStation(__instance);
        }
    }

    [HarmonyPatch(typeof(BaseDoorController), nameof(BaseDoorController.InitOnComplete))]
    internal static class DoorPatch { private static void Postfix(BaseDoorController __instance) => VRDoors.Add(__instance); }

    [HarmonyPatch(typeof(DoorController), nameof(DoorController.Init))]
    internal static class SimpleDoorPatch { private static void Postfix(DoorController __instance) => VRDoors.Add(__instance); }

    [HarmonyPatch(typeof(CustomDoorController), nameof(CustomDoorController.InitOnComplete))]
    internal static class CustomDoorPatch { private static void Postfix(CustomDoorController __instance) => VRDoors.Add(__instance); }

    // ---------------------------------------------------------------- levers

    [HarmonyPatch(typeof(InteractablePowerLever), nameof(InteractablePowerLever.Init))]
    internal static class PowerLeverInitPatch
    {
        private static void Postfix(InteractablePowerLever __instance) => VRLevers.AddRotary(__instance);
    }

    [HarmonyPatch(typeof(InteractablePowerLever), nameof(InteractablePowerLever.ForceOpen))]
    internal static class PowerLeverForceOpenPatch
    {
        private static void Postfix(InteractablePowerLever __instance) => VRLevers.OnGameCompleted(__instance);
    }

    [HarmonyPatch(typeof(CH3LeverLight), nameof(CH3LeverLight.InitOnComplete))]
    internal static class SlideLeverInitPatch
    {
        private static void Postfix(CH3LeverLight __instance) => VRLevers.AddSlider(__instance);
    }

    [HarmonyPatch(typeof(CH3LeverLight), nameof(CH3LeverLight.Activate))]
    internal static class SlideLeverActivatePatch
    {
        private static void Postfix(CH3LeverLight __instance, bool isAlreadyActive)
        {
            if (isAlreadyActive) VRLevers.OnGameCompleted(__instance.m_Lever);
            else VRLevers.OnGameReset(__instance.m_Lever);
        }
    }

    [HarmonyPatch(typeof(CH3LeverLight), nameof(CH3LeverLight.ForceComplete))]
    internal static class SlideLeverCompletePatch
    {
        private static void Postfix(CH3LeverLight __instance) => VRLevers.OnGameCompleted(__instance.m_Lever);
    }

    [HarmonyPatch(typeof(CH3LeverLight), nameof(CH3LeverLight.Reset))]
    internal static class SlideLeverResetPatch
    {
        private static void Postfix(CH3LeverLight __instance) => VRLevers.OnGameReset(__instance.m_Lever);
    }

    [HarmonyPatch(typeof(CH3LeverLight), nameof(CH3LeverLight.DOReset))]
    internal static class SlideLeverDoResetPatch
    {
        private static void Postfix(CH3LeverLight __instance) => VRLevers.OnGameReset(__instance.m_Lever);
    }

    // ---------------------------------------------------------------- mouse cursor stays free in VR

    [HarmonyPatch(typeof(CharacterLook), nameof(CharacterLook.UpdateCursorLock))]
    internal static class CursorLockPatch { private static bool Prefix() => false; }

    [HarmonyPatch(typeof(CharacterLook), nameof(CharacterLook.InternalLockUpdate))]
    internal static class CursorLockInternalPatch { private static bool Prefix() => false; }

    // ---------------------------------------------------------------- footsteps only for real movement

    [HarmonyPatch(typeof(CharacterFootsteps), nameof(CharacterFootsteps.ProgressStepCycle))]
    internal static class FootstepCyclePatch { private static bool Prefix() => VRRig.StickMoving; }

    [HarmonyPatch(typeof(CharacterFootsteps), nameof(CharacterFootsteps.PlayFootStepScuffAudio))]
    internal static class FootstepScuffPatch
    {
        // A very short method that may be shared with other classes: only footsteps are silenced.
        private static bool Prefix(CharacterFootsteps __instance) =>
            VRRig.StickMoving || __instance == null || __instance.TryCast<CharacterFootsteps>() == null;
    }

    [HarmonyPatch(typeof(CharacterFootsteps), nameof(CharacterFootsteps.PlayLandAudio))]
    internal static class FootstepLandPatch { private static bool Prefix() => VRRig.FellRecently; }

    // ---------------------------------------------------------------- on-screen control prompts

    /// <summary>The tutorial prompts name keyboard keys; show what to do on the controllers instead.</summary>
    [HarmonyPatch(typeof(TutorialPopupController), nameof(TutorialPopupController.UpdatePrompt))]
    internal static class TutorialPromptPatch
    {
        private static readonly System.Collections.Generic.Dictionary<IntPtr, float> KeyWidths = new System.Collections.Generic.Dictionary<IntPtr, float>();

        private static void Postfix(TutorialPopupController __instance)
        {
            try
            {
                string action = __instance.m_DataVO?.ActionRaw ?? "";
                string key =
                    action.Contains("JUMP") ? "A" :
                    action.Contains("INTERACT") ? "Grab" :
                    action.Contains("RUN") ? "Stick Click" :
                    action.Contains("ATTACK") ? "Swing" : null;
                if (key == null) return;

                Hide(__instance.m_ButtonImage);
                Hide(__instance.m_MouseImageLeft);
                Hide(__instance.m_MouseImageRight);
                Hide(__instance.m_MouseImageMiddle);
                if (__instance.m_KeyboardImage == null || __instance.m_KeyboardLbl == null) return;
                __instance.m_KeyboardImage.SetActive(true);
                __instance.m_KeyboardLbl.text = key;

                // Longer words need a wider key cap.
                var rt = __instance.m_KeyboardImage.GetComponent<RectTransform>();
                if (rt == null) return;
                if (!KeyWidths.TryGetValue(rt.Pointer, out float width)) KeyWidths[rt.Pointer] = width = rt.sizeDelta.x;
                rt.sizeDelta = new Vector2(width * Mathf.Max(1f, key.Length * 0.65f), rt.sizeDelta.y);
            }
            catch (Exception e) { ModLog.Warning($"[VR] Prompt: {e.Message}"); }
        }

        private static void Hide(GameObject image)
        {
            if (image != null) image.SetActive(false);
        }
    }

    /// <summary>The seeing tool is taken from the shirt pocket by hand: no prompt for a button that does nothing.</summary>
    [HarmonyPatch(typeof(GameManager), nameof(GameManager.ShowTutorial))]
    internal static class SeeingToolTutorialPatch
    {
        private static bool Prefix(TutorialDataVO data)
        {
            try
            {
                string action = data?.ActionRaw ?? "";
                if (action.ToUpperInvariant().Contains("SEEING")) {  return false; }
            }
            catch { }
            return true;
        }
    }

    [HarmonyPatch(typeof(CH1GeneralController), nameof(CH1GeneralController.InitOnComplete))]
    internal static class ProjectorButtonPatch
    {
        private static void Postfix(CH1GeneralController __instance)
        {
            try
            {
                var target = __instance.m_ProjectorInteract;
                var projector = __instance.m_Projector;
                if (target == null || projector == null) return;
                VRPhysicalButtons.OnProjector(projector, __instance.m_IsProjectorOn);
                VRPhysicalButtons.AddToProjector(target, projector);
            }
            catch (Exception e) { ModLog.Warning($"[VR] Projector button: {e.Message}"); }
        }
    }

    /// <summary>Only your own hand takes the seeing tool out; the game putting it up to your face puts it in your pocket.</summary>
    [HarmonyPatch(typeof(PlayerController), nameof(PlayerController.UseSeeingTool))]
    internal static class SeeingToolUsePatch
    {
        private static bool Prefix(bool __0) => VRSeeingTool.GameWantsToolUp(__0);
    }
}
