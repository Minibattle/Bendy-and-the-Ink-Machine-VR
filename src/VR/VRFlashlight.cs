using System;
using System.Collections.Generic;
using UnityEngine;

namespace BendyVR.VR
{
    /// <summary>
    /// Chapter 3's flashlight, handled like the axe. Grip it where it lies to pick it up, or point at it and grip to
    /// take it from a distance. It shines where your hand
    /// points. Let go to put it on your back, where it is hidden so it never clips into your view but still lights the
    /// way ahead. Let go mid-swing to throw it: it flies, then comes back over your shoulder. Grip at either shoulder
    /// to take it again.
    /// </summary>
    internal static class VRFlashlight
    {
        private const float GrabMetres = 0.18f;
        private const float CatchMetres = 0.35f;     // thrown: caught this far from the palm
        private const float HandOverMetres = 0.16f;  // held: the other hand takes it this close
        private const float ThrowSpeedMetres = 1.6f;   // let go faster than this and it is thrown, not put away
        private const float ThrowBoost = 1.1f;
        private const float FlightSeconds = 0.8f;
        private const float ReturnSpeedMetres = 6f;
        private const float SpinDegrees = 540f;
        private const float RadiusMetres = 0.04f;
        private const float PendingSeconds = 10f;
        private const int Samples = 6;

        private enum State { Back, Held, Flying, Returning }

        private static readonly List<CH3Flashlight> Pickups = new List<CH3Flashlight>();
        private static readonly HashSet<IntPtr> PickupIds = new HashSet<IntPtr>();

        private static Transform _t;
        private static Renderer[] _renderers = new Renderer[0];
        private static State _state;
        private static int _hand = -1, _pendingHand = -1;
        private static float _pendingUntil, _nextLook, _flyTime;
        private static Vector3 _gripLocal, _pos, _vel, _spinAxis;
        private static Quaternion _rot = Quaternion.identity;
        private static readonly bool[] InZone = new bool[2];
        private static readonly Vector3[] PalmSamples = new Vector3[Samples];
        private static readonly float[] SampleTimes = new float[Samples];
        private static int _sampleCount, _sampleNext;

        public static bool Active => _t != null;
        public static bool IsHolding(Hand hand) => _t != null && _state == State.Held && _hand == (int)hand;
        public static bool AllowInteract { get; private set; }
        public static bool IsPickup(Interactable i) => i != null && PickupIds.Contains(i.Pointer);

        public static void Register(CH3Flashlight f)
        {
            try
            {
                if (f == null || f.m_Interaction == null) return;
                if (PickupIds.Add(f.m_Interaction.Pointer)) Pickups.Add(f);
            }
            catch (Exception e) { ModLog.Warning($"[VR] Flashlight pickup: {e.Message}"); }
        }

        public static void Update()
        {
            if (VRRig.Mode != RigMode.Game) return;
            if (_t == null)
            {
                if (Pickups.Count > 0 && !VRUI.LaserActive) TryPickUp(VRRig.WorldScale);
                if (Time.unscaledTime < _nextLook && _pendingHand < 0) return;
                _nextLook = Time.unscaledTime + 0.5f;
                Find();
                return;
            }
            if (!StillEquipped()) { End(); return; }

            float ws = VRRig.WorldScale, dt = Time.unscaledDeltaTime;
            if (TryTake(ws)) return;
            switch (_state)
            {
                case State.Held: UpdateHeld(ws); break;
                case State.Flying: UpdateFlying(dt, ws); break;
                case State.Returning: UpdateReturning(dt, ws); break;
                default: BackPose(ws, out _pos, out _rot); Place(); break;
            }
        }

        // ------------------------------------------------------------------ picking it up where it lies

        private static void TryPickUp(float ws)
        {
            for (int h = 0; h < 2; h++)
            {
                var hand = (Hand)h;
                var s = VRInput.Get(hand);
                if (!s.GripDown || !s.PoseValid || !Free(hand)) continue;
                var palm = VRHandPhysics.Palm(hand);
                float reach = GrabMetres * ws;
                foreach (var f in Pickups)
                {
                    try
                    {
                        if (f == null || f.m_Interaction == null || !f.m_Interaction.Active || !((Component)f).gameObject.activeInHierarchy) continue;
                        bool near = false;
                        foreach (var r in ((Component)f).GetComponentsInChildren<Renderer>())
                            if (r.enabled && r.bounds.SqrDistance(palm) <= reach * reach) { near = true; break; }
                        if (!near && !PointedAt(f, hand, ws)) continue; // or taken from a distance by pointing at it
                        _pendingHand = h;
                        _pendingUntil = Time.unscaledTime + PendingSeconds;
                        VRInput.Haptic(hand, 0.04f, 0.7f);
                        AllowInteract = true;
                        try { f.m_Interaction.Interact(); }
                        finally { AllowInteract = false; }
                        Find(); // the game equips it straight away: take it in this hand now
                        return;
                    }
                    catch (Exception e) { ModLog.Warning($"[VR] Flashlight pickup: {e.Message}"); }
                }
            }
        }

        private const float PointReachMetres = 3f;
        private const float PointSlackMetres = 0.15f;

        /// <summary>The hand points at the flashlight where it lies, within a few metres.</summary>
        private static bool PointedAt(CH3Flashlight f, Hand hand, float ws)
        {
            VRHands.GetPointer(hand, out var origin, out var rot);
            var dir = rot * Vector3.forward;
            foreach (var r in ((Component)f).GetComponentsInChildren<Renderer>())
            {
                if (!r.enabled) continue;
                var b = r.bounds;
                var to = b.center - origin;
                float along = Vector3.Dot(to, dir);
                if (along <= 0f || along > PointReachMetres * ws) continue;
                float off = (to - dir * along).magnitude - b.extents.magnitude * 0.6f;
                if (off <= PointSlackMetres * ws) return true;
            }
            return false;
        }

        private static void Find()
        {
            try
            {
                if (_pendingHand >= 0 && Time.unscaledTime > _pendingUntil) _pendingHand = -1;
                var go = GameManager.Instance?.Player?.WeaponGameObject;
                if (go == null || go.GetComponent<CH3Flashlight>() == null) return;
                _t = go.transform;
                _renderers = _t.GetComponentsInChildren<Renderer>(true);
                // Held by its middle.
                var b = new Bounds(); bool any = false;
                foreach (var r in _renderers)
                {
                    if (!any) { b = r.bounds; any = true; } else b.Encapsulate(r.bounds);
                }
                _gripLocal = any ? _t.InverseTransformPoint(b.center) : Vector3.zero;
                var hand = _pendingHand >= 0 ? (Hand)_pendingHand : VRConfig.LeftHanded.Value ? Hand.Left : Hand.Right;
                _pendingHand = -1;
                if (VRInput.Get(hand).Grip) Take(hand);
                else { _state = State.Back; SetVisible(false); }
            }
            catch (Exception e) { ModLog.Warning($"[VR] Flashlight: {e.Message}"); _t = null; }
        }

        private static bool StillEquipped()
        {
            try
            {
                var go = GameManager.Instance?.Player?.WeaponGameObject;
                return _t != null && _t.gameObject.activeInHierarchy && go != null && go.Pointer == _t.gameObject.Pointer;
            }
            catch { return false; }
        }

        // ------------------------------------------------------------------ in the hand

        private static void Take(Hand hand)
        {
            ReleaseHand();
            _hand = (int)hand;
            _state = State.Held;
            _sampleCount = _sampleNext = 0;
            SetVisible(true);
            VRHands.SetHidden(hand, true);
            VRInput.Haptic(hand, 0.04f, 0.6f);
        }

        private static void ReleaseHand()
        {
            if (_hand >= 0) VRHands.SetHidden((Hand)_hand, false);
            _hand = -1;
        }

        private static void End()
        {
            ReleaseHand();
            SetVisible(true);
            _t = null;
            _renderers = new Renderer[0];
            _state = State.Back;
        }

        private static void UpdateHeld(float ws)
        {
            var hand = (Hand)_hand;
            var s = VRInput.Get(hand);
            var palm = VRHandPhysics.Palm(hand);
            if (!s.Grip || !s.PoseValid) { Release(palm, ws); return; }

            PalmSamples[_sampleNext] = palm;
            SampleTimes[_sampleNext] = Time.unscaledTime;
            _sampleNext = (_sampleNext + 1) % Samples;
            if (_sampleCount < Samples) _sampleCount++;

            VRHands.GetPointer(hand, out _, out var rot);
            _rot = rot;
            _pos = palm;
            Place();
        }

        private static void Release(Vector3 palm, float ws)
        {
            var velocity = Vector3.zero;
            if (_sampleCount >= 2)
            {
                int newest = (_sampleNext + Samples - 1) % Samples;
                int oldest = _sampleCount < Samples ? 0 : _sampleNext;
                float span = SampleTimes[newest] - SampleTimes[oldest];
                if (span > 1e-3f) velocity = (PalmSamples[newest] - PalmSamples[oldest]) / span;
            }
            ReleaseHand();
            if (velocity.magnitude < ThrowSpeedMetres * ws)
            {
                _state = State.Back;
                SetVisible(false);
                return;
            }
            _vel = velocity * ThrowBoost;
            _spinAxis = Vector3.Cross(velocity, Vector3.up);
            if (_spinAxis.sqrMagnitude < 1e-6f) _spinAxis = _rot * Vector3.right;
            _pos = palm;
            _flyTime = 0f;
            _state = State.Flying;
        }

        // ------------------------------------------------------------------ thrown, and back over the shoulder

        private static void UpdateFlying(float dt, float ws)
        {
            _flyTime += dt;
            _vel += Physics.gravity * (ws * dt);
            var step = _vel * dt;
            float distance = step.magnitude;
            if (distance > 1e-5f && Physics.SphereCast(_pos, RadiusMetres * ws, step / distance, out var hit, distance,
                    VRHandPhysics.WorldMask | (1 << VRRegularInteractables.PassThroughLayer), QueryTriggerInteraction.Ignore))
            {
                _pos += step / distance * hit.distance;
                VRRegularInteractables.Knock(hit.collider, _vel * 0.5f);
                Place();
                _state = State.Returning;
                return;
            }
            _pos += step;
            _rot = Quaternion.AngleAxis(SpinDegrees * dt, _spinAxis) * _rot;
            Place();
            if (_flyTime >= FlightSeconds) _state = State.Returning;
        }

        private static void UpdateReturning(float dt, float ws)
        {
            BackPose(ws, out var target, out var rotation);
            _pos = Vector3.MoveTowards(_pos, target, ReturnSpeedMetres * ws * dt);
            _rot = Quaternion.RotateTowards(_rot, rotation, SpinDegrees * dt);
            Place();
            if ((_pos - target).sqrMagnitude > 0.0025f * ws * ws) return;
            _state = State.Back;
            SetVisible(false);
        }

        /// <summary>On your back, over the right shoulder, still lighting the way ahead.</summary>
        private static void BackPose(float ws, out Vector3 position, out Quaternion rotation)
        {
            var head = VRRig.Head;
            VRHolster.FlatFacing(head, out var forward, out var right);
            rotation = Quaternion.LookRotation(forward, Vector3.up);
            position = head.position + (right * 0.12f - forward * 0.15f - Vector3.up * 0.2f) * ws;
        }

        /// <summary>Puts its middle at _pos, turned to _rot.</summary>
        private static void Place() =>
            _t.SetPositionAndRotation(_pos - _rot * Vector3.Scale(_gripLocal, _t.lossyScale), _rot);

        private static void SetVisible(bool visible)
        {
            foreach (var r in _renderers)
                try { if (r != null) r.enabled = visible; } catch { /* destroyed */ }
        }

        /// <summary>Reaching over either shoulder takes it, wherever it has got to.</summary>
        private static bool TryTake(float ws)
        {
            if (VRUI.LaserActive) return false;
            for (int h = 0; h < 2; h++)
            {
                var hand = (Hand)h;
                var s = VRInput.Get(hand);
                if (!s.PoseValid || (_state == State.Held && _hand == h)) { InZone[h] = false; continue; }
                var palm = VRHandPhysics.Palm(hand);
                // Held in the other hand: a grip at it takes it over, as with the other things you carry.
                if (_state == State.Held && s.GripDown && Free(hand)
                    && (palm - _pos).sqrMagnitude <= (HandOverMetres + RadiusMetres) * (HandOverMetres + RadiusMetres) * ws * ws)
                {
                    Take(hand);
                    return true;
                }
                bool inZone = VRHolster.Reached(hand, palm, InZone);
                if (inZone && s.GripDown && Free(hand)) { Take(hand); return true; }
                // Thrown: caught in the air, squeezed as it comes or just before.
                if ((_state == State.Flying || _state == State.Returning) && s.GripFresh() && Free(hand)
                    && (palm - _pos).sqrMagnitude <= CatchMetres * CatchMetres * ws * ws)
                {
                    Take(hand);
                    VRInput.Haptic(hand, 0.06f, 0.9f);
                    return true;
                }
            }
            return false;
        }

        private static bool Free(Hand hand) =>
            !VRValves.IsHolding(hand) && !VRHingedLids.IsHolding(hand) && !VRRegularInteractables.IsHolding(hand)
            && !VRItemDock.IsHolding(hand) && !VRLevers.IsHolding(hand) && !VRDoors.IsHolding(hand) && !VRDarts.IsHolding(hand) && !VRSlides.IsHolding(hand)
            && !VRSeeingTool.IsHolding(hand) && !VRGunMag.IsHolding(hand) && !VRCarnival.IsHolding(hand);

        /// <summary>For tests: picks the first flashlight up with the right hand, as a grip on it would.</summary>
        public static bool DebugPickUp()
        {
            foreach (var f in Pickups)
            {
                if (f == null || f.m_Interaction == null) continue;
                _pendingHand = (int)Hand.Right;
                _pendingUntil = Time.unscaledTime + PendingSeconds;
                AllowInteract = true;
                try { f.m_Interaction.Interact(); } finally { AllowInteract = false; }
                return true;
            }
            return false;
        }

        /// <summary>For tests: looks for an equipped flashlight now.</summary>
        public static bool DebugFind() { Find(); return _t != null; }
        public static int DebugPickups => Pickups.Count;
        public static string DebugState => $"state {_state} hand {_hand} visible {(_renderers.Length > 0 && _renderers[0] != null && _renderers[0].enabled)}";

        /// <summary>For tests: lets go of it with this velocity, as a throw would.</summary>
        public static void DebugThrow(Vector3 velocity)
        {
            if (_t == null) return;
            _vel = velocity; _spinAxis = Vector3.right; _flyTime = 0f; _pos = _t.position; _state = State.Flying;
            ReleaseHand(); SetVisible(true);
        }

        public static void DebugStep(float dt)
        {
            float ws = VRRig.WorldScale;
            if (_state == State.Flying) UpdateFlying(dt, ws);
            else if (_state == State.Returning) UpdateReturning(dt, ws);
        }

        public static void OnSceneUnloaded()
        {
            if (_t != null && !StillEquipped()) End();
            Pickups.RemoveAll(f => { try { return f == null || ((Component)f).gameObject == null; } catch { return true; } });
            PickupIds.Clear();
            foreach (var f in Pickups) try { if (f.m_Interaction != null) PickupIds.Add(f.m_Interaction.Pointer); } catch { /* gone */ }
        }
    }
}
