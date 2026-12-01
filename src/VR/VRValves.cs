using System;
using System.Collections.Generic;
using UnityEngine;

namespace BendyVR.VR
{
    /// <summary>
    /// Physically grabbable valves and wheels. Valves are registered when the game initialises them
    /// (no scanning). A grab is only searched for on the frame a grip is pressed; while held, the
    /// hand's angular travel around the valve axis turns the visual and, past a threshold, fires the
    /// game's own Interact() so all scripted logic/tweens/audio run unchanged.
    /// </summary>
    internal static class VRValves
    {
        private sealed class Valve
        {
            public Interactable Interactable;
            public Transform Visual;
            public Vector3 LocalAxis;   // in Visual's local space
            public float Radius;
            public bool AxisResolved;
            public float RequiredDegrees;
            public float Turned;        // kept between grips, so a valve can be turned hand over hand
            public bool Knob;           // a dial: every step of turn is one of the game's steps, and it stays in the hand
        }

        private static readonly Dictionary<IntPtr, Valve> Registry = new Dictionary<IntPtr, Valve>();

        private static Valve _held;
        private static Hand _heldHand;
        private const float MaxRequiredDegrees = 120f;
        private static Vector3 _lastVec, _lastTwist, _twistAxis;
        private static float _nextTick;
        private static bool _allowInteract;

        public static bool IsValve(Interactable i) => i != null && Registry.ContainsKey(i.Pointer);

        // Named like a wheel but handled another way (carried, or turned only once put in place): never picked up here.
        private static readonly HashSet<IntPtr> Excluded = new HashSet<IntPtr>();

        /// <summary>Not a wheel to turn where it stands, however it is named.</summary>
        public static void Exclude(Interactable i)
        {
            if (i == null) return;
            Forget(i);
            Excluded.Add(i.Pointer);
        }

        /// <summary>Something named like a wheel that is really an item to carry, not one to turn.</summary>
        public static void Forget(Interactable i)
        {
            if (i == null || !Registry.ContainsKey(i.Pointer)) return;
            if (_held != null && _held.Interactable != null && _held.Interactable.Pointer == i.Pointer) Release();
            Registry.Remove(i.Pointer);
        }

        /// <summary>Lets our own completion through the Interactable.Interact block.</summary>
        public static bool AllowInteract => _allowInteract;
        public static bool IsHolding(Hand hand) => _held != null && _heldHand == hand;

        public static void Register(Interactable i, float requiredDegrees = -1)
        {
            if (i == null) return;
            Excluded.Remove(i.Pointer); // asked for by name: it is a wheel now
            if (Registry.ContainsKey(i.Pointer)) return;
            Registry[i.Pointer] = new Valve
            {
                Interactable = i,
                Visual = ((Component)i).transform,
                RequiredDegrees = Mathf.Min(requiredDegrees > 0 ? requiredDegrees : VRConfig.ValveTurnDegrees.Value, MaxRequiredDegrees),
            };
        }

        /// <summary>Generic hook: anything interactable named like a valve or wheel becomes grabbable.</summary>
        public static void ConsiderGeneric(Interactable i)
        {
            if (i == null) return;
            string n;
            try { n = ((Component)i).gameObject.name.ToLowerInvariant(); } catch { return; }
            if (Excluded.Contains(i.Pointer)) return;
            if (n.Contains("valve") || n.Contains("wheel") || n.Contains("crank")) Register(i);
        }

        public static void OnSceneUnloaded()
        {
            Release();
            var dead = new List<IntPtr>();
            foreach (var kv in Registry)
            {
                bool alive;
                try { alive = kv.Value.Interactable != null && kv.Value.Visual != null && kv.Value.Visual.gameObject != null; } catch { alive = false; }
                if (!alive) dead.Add(kv.Key);
            }
            foreach (var d in dead) Registry.Remove(d);
        }

        private static void ResolveAxis(Valve v)
        {
            v.AxisResolved = true;
            // The wheel's thin dimension is its rotation axis. Use mesh bounds in the visual's local space.
            var renderers = v.Visual.GetComponentsInChildren<MeshFilter>(true);
            Bounds b = default; bool has = false;
            foreach (var mf in renderers)
            {
                var mesh = mf.sharedMesh;
                if (mesh == null) continue;
                var mb = mesh.bounds;
                // Transform 8 corners into the visual's local space.
                for (int c = 0; c < 8; c++)
                {
                    var corner = mb.center + Vector3.Scale(mb.extents, new Vector3((c & 1) == 0 ? -1 : 1, (c & 2) == 0 ? -1 : 1, (c & 4) == 0 ? -1 : 1));
                    var p = v.Visual.InverseTransformPoint(mf.transform.TransformPoint(corner));
                    if (!has) { b = new Bounds(p, Vector3.zero); has = true; } else b.Encapsulate(p);
                }
            }
            if (!has) { v.LocalAxis = Vector3.forward; v.Radius = 0.15f; return; }

            var e = b.extents;
            if (e.x <= e.y && e.x <= e.z) v.LocalAxis = Vector3.right;
            else if (e.y <= e.x && e.y <= e.z) v.LocalAxis = Vector3.up;
            else v.LocalAxis = Vector3.forward;

            var ws = Vector3.Scale(e, v.Visual.lossyScale);
            v.Radius = Mathf.Clamp(Mathf.Max(ws.x, Mathf.Max(ws.y, ws.z)), 0.05f, 1.2f);
        }

        private static void Release()
        {
            if (_held != null) VRHands.SetHidden(_heldHand, false);
            _held = null;
        }

        public static void UpdateGrab()
        {
            if (!VRConfig.PhysicalValves.Value || VRUI.LaserActive) { Release(); return; }

            if (_held == null)
            {
                // Only look for a valve on the frame a grip goes down - no per-frame proximity scans.
                if (VRInput.Right.GripDown) TryGrab(Hand.Right);
                else if (VRInput.Left.GripDown) TryGrab(Hand.Left);
                return;
            }

            var state = VRInput.Get(_heldHand);
            bool alive;
            try { alive = _held.Interactable != null && _held.Visual != null && _held.Interactable.Active; } catch { alive = false; }
            if (!state.Grip || !alive) { Release(); return; }

            var handT = VRHands.GetHandTransform(_heldHand);
            var axis = _held.Visual.TransformDirection(_held.LocalAxis).normalized;
            var vec = Vector3.ProjectOnPlane(VRHandPhysics.Palm(_heldHand) - _held.Visual.position, axis);

            // The valve follows whichever is turning it more: the hand travelling around the rim, or the wrist twisting.
            float around = 0f;
            bool offHub = vec.magnitude > 0.035f * VRRig.WorldScale;
            if (offHub && _lastVec.sqrMagnitude > 0f) around = Vector3.SignedAngle(_lastVec, vec, axis);
            _lastVec = offHub ? vec : Vector3.zero;

            var twist = Vector3.ProjectOnPlane(handT.TransformDirection(_twistAxis), axis);
            float wrist = _lastTwist.sqrMagnitude > 0f ? Vector3.SignedAngle(_lastTwist, twist, axis) : 0f;
            _lastTwist = twist;

            float delta = Mathf.Abs(wrist) > Mathf.Abs(around) ? wrist : around;
            if (Mathf.Abs(delta) > 45f) return; // tracking glitch

            if (!_held.Knob) _held.Visual.Rotate(axis, delta, Space.World); // a knob: the game turns its own dial
            _held.Turned += delta;

            if (Mathf.Abs(_held.Turned) >= _nextTick)
            {
                _nextTick += 30f;
                VRInput.Haptic(_heldHand, 0.015f, 0.35f);
            }

            if (_held.Knob && Mathf.Abs(_held.Turned) >= _held.RequiredDegrees)
            {
                // One click of the dial, and the hand keeps hold for the next.
                var k = _held;
                k.Turned = 0f;
                _nextTick = 30f;
                VRInput.Haptic(_heldHand, 0.05f, 0.8f);
                _allowInteract = true;
                try { k.Interactable.Interact(); }
                catch (Exception e) { ModLog.Warning($"[VR] Dial: {e.Message}"); }
                finally { _allowInteract = false; }
                return;
            }

            if (Mathf.Abs(_held.Turned) >= _held.RequiredDegrees)
            {
                var v = _held;
                v.Turned = 0f;
                Release();
                VRInput.Haptic(_heldHand, 0.08f, 0.9f);
                _allowInteract = true;
                try { v.Interactable.Interact(); }
                catch (Exception e) { ModLog.Warning($"[VR] Valve interact failed: {e.Message}"); }
                finally { _allowInteract = false; }
            }
        }

        /// <summary>A crank: the handle is spun round its axle this far for the game's one turn of it.</summary>
        public static void AddCrank(Interactable i, float degrees)
        {
            if (i == null) return;
            Excluded.Remove(i.Pointer);
            Registry.Remove(i.Pointer);
            Registry[i.Pointer] = new Valve { Interactable = i, Visual = ((Component)i).transform, RequiredDegrees = degrees };
        }

        /// <summary>For tests: a hand turning this wheel all the way.</summary>
        internal static string DebugTurn(Interactable i)
        {
            if (!IsValve(i)) return "not a wheel";
            _allowInteract = true;
            try { i.Interact(); }
            finally { _allowInteract = false; }
            return "turned";
        }

        private static void TryGrab(Hand hand)
        {
            if (VRHands.HoldsAnything(hand) || VRWeapon.BlocksHand(hand)) return; // the seeing tool in it took the valve as well
            var handPos = VRHandPhysics.Palm(hand);
            float reach = VRConfig.ValveGrabRadius.Value * VRRig.WorldScale;
            Valve best = null; float bestDist = float.MaxValue;
            foreach (var v in Registry.Values)
            {
                try
                {
                    if (v.Interactable == null || !v.Interactable.Active || !v.Visual.gameObject.activeInHierarchy) continue;
                    // A place an item goes is not a wheel until the item is in it (a fitted valve then turns).
                    if (VRRegularInteractables.IsRegular(v.Interactable) || VRItemDock.IsSlot(v.Interactable)) continue;
                    if (!v.AxisResolved) ResolveAxis(v);
                    float d = Vector3.Distance(handPos, v.Visual.position) - v.Radius;
                    if (d < reach && d < bestDist) { bestDist = d; best = v; }
                }
                catch { /* destroyed */ }
            }
            if (best == null) return;

            VRRegularInteractables.CreateMovableVisual(best.Visual); // batched valves would otherwise not visibly turn
            _held = best; _heldHand = hand;
            VRHands.SetHidden(hand, true);
            _nextTick = Mathf.Floor(Mathf.Abs(best.Turned) / 30f) * 30f + 30f;
            _lastVec = _lastTwist = Vector3.zero;

            // Whichever hand direction lies flattest against the valve gives the steadiest reading of the wrist.
            var valveAxis = best.Visual.TransformDirection(best.LocalAxis).normalized;
            var handT = VRHands.GetHandTransform(hand);
            _twistAxis = Mathf.Abs(Vector3.Dot(handT.up, valveAxis)) < Mathf.Abs(Vector3.Dot(handT.right, valveAxis)) ? Vector3.up : Vector3.right;
            VRInput.Haptic(hand, 0.03f, 0.5f);
        }
    }
}
