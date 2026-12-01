using System;
using System.Collections.Generic;
using UnityEngine;

namespace BendyVR.VR
{
    /// <summary>
    /// The Chapter 1 dart board without its minigame mode: the darts are simply objects. Grip one, even out of the
    /// board, throw it, and it sticks into whatever it hits.
    /// </summary>
    internal static class VRDarts
    {
        private const float ReachMetres = 0.14f;
        private const float TipLocal = 0.66f;   // the point of the dart model, along its local -X
        private const float Embed = 0.06f;
        private const int VelocitySamples = 6;

        private sealed class Dart
        {
            public Transform T;
            public int Hand = -1;
            public bool Flying;
            public Vector3 Velocity;
            public float FlightTime;
            public readonly Vector3[] Pos = new Vector3[VelocitySamples];
            public readonly float[] Time = new float[VelocitySamples];
            public int Count, Next;
        }

        private static readonly List<Dart> Darts = new List<Dart>();
        private static readonly Dart[] Held = new Dart[2];

        public static bool IsHolding(Hand hand) => Held[(int)hand] != null;

        public static void Bind(Minigame_Darts game)
        {
            try
            {
                // The minigame takes over the player and the camera, so it is never allowed to start.
                var start = game.m_InteractGameStart;
                if (start == null) return;
                start.SetActive(false);
                start.AllowShimmer(false);
                start.ForceRemoveEffects();

                // The start interactable's sphere surrounds the board and would catch every thrown dart.
                var holder = ((Component)start).transform;
                foreach (var c in holder.GetComponents<Collider>()) c.enabled = false;

                // The three darts in the board are its children. The minigame's other dart models are hidden props.
                foreach (var r in holder.GetComponentsInChildren<MeshRenderer>(true))
                {
                    var t = r.transform;
                    t.SetParent(null, true);
                    Darts.Add(new Dart { T = t });
                }
                ModLog.Msg($"[VR] Dart board ready: {Darts.Count} darts.");
            }
            catch (Exception e) { ModLog.Warning($"[VR] Darts: {e.Message}"); }
        }

        public static void OnSceneUnloaded()
        {
            for (int h = 0; h < 2; h++)
                if (Held[h] != null && !Alive(Held[h])) { Held[h] = null; VRHands.SetHidden((Hand)h, false); }
            Darts.RemoveAll(d => !Alive(d));
        }

        private static bool Alive(Dart d)
        {
            try { return d != null && d.T != null; } catch { return false; }
        }

        public static void Update()
        {
            if (Darts.Count == 0 || VRRig.Mode != RigMode.Game) return;
            float dt = Time.unscaledDeltaTime, ws = VRRig.WorldScale;

            for (int h = 0; h < 2; h++)
            {
                var hand = (Hand)h;
                var s = VRInput.Get(hand);
                var held = Held[h];
                if (held != null)
                {
                    if (!Alive(held)) { Held[h] = null; VRHands.SetHidden(hand, false); continue; }
                    Carry(hand, held, ws);
                    if (!s.Grip || !s.PoseValid) Throw(hand, held);
                }
                else if (!VRUI.LaserActive && s.GripDown && s.PoseValid && Free(hand))
                {
                    var d = Pick(hand, ws);
                    if (d != null) Take(hand, d);
                }
            }

            foreach (var d in Darts)
                if (d.Flying && Alive(d)) Fly(d, dt, ws);
        }

        private static bool Free(Hand hand) =>
            !VRValves.IsHolding(hand) && !VRHingedLids.IsHolding(hand) && !VRRegularInteractables.IsHolding(hand)
            && !VRItemDock.IsHolding(hand) && !VRLevers.IsHolding(hand) && !VRDoors.IsHolding(hand)
            && !VRWeapon.BlocksHand(hand);

        /// <summary>A dart within reach, or the one the hand points at from the game's interaction distance.</summary>
        private static Dart Pick(Hand hand, float ws)
        {
            var palm = VRHandPhysics.Palm(hand);
            VRHands.GetPointer(hand, out var origin, out var rot);
            var dir = rot * Vector3.forward;
            Dart best = null; float bestScore = float.MaxValue;
            foreach (var d in Darts)
            {
                if (!Alive(d) || d.Hand >= 0) continue;
                var pos = d.T.position;
                float near = Vector3.Distance(palm, pos);
                float score;
                if (near < ReachMetres * ws + 0.35f) score = near - 1000f;
                else
                {
                    var to = pos - origin;
                    float along = Vector3.Dot(to, dir);
                    if (along <= 0 || along > VRRegularInteractables.LookDistance) continue;
                    float off = (to - dir * along).magnitude;
                    if (off > 0.12f * ws) continue;
                    if (Physics.Linecast(origin, pos, VRHandPhysics.WorldMask, QueryTriggerInteraction.Ignore)) continue;
                    score = off;
                }
                if (score < bestScore) { bestScore = score; best = d; }
            }
            return best;
        }

        private static void Take(Hand hand, Dart d)
        {
            d.Hand = (int)hand;
            d.Flying = false;
            d.Count = d.Next = 0;
            Held[(int)hand] = d;
            VRHands.SetHidden(hand, true);
            VRInput.Haptic(hand, 0.03f, 0.6f);
        }

        /// <summary>The model's point is along local -X; this turns that onto a world direction.</summary>
        private static Quaternion Aim(Vector3 forward, Vector3 up) =>
            Quaternion.LookRotation(forward, up) * Quaternion.Euler(0, 90f, 0);

        private static void Carry(Hand hand, Dart d, float ws)
        {
            VRHands.GetPointer(hand, out _, out var rot);
            var forward = rot * Vector3.forward;
            var target = VRHandPhysics.Palm(hand) + forward * (0.1f * ws);
            var pos = VRHandPhysics.SweepPoint(d.T.position, target, 0.015f * ws);
            if ((pos - target).sqrMagnitude > 0.25f * ws * ws) pos = target; // the real hand is well past a wall
            d.T.SetPositionAndRotation(pos, Aim(forward, rot * Vector3.up));

            d.Pos[d.Next] = target; d.Time[d.Next] = Time.unscaledTime;
            d.Next = (d.Next + 1) % VelocitySamples;
            d.Count = Mathf.Min(d.Count + 1, VelocitySamples);
        }

        private static void Throw(Hand hand, Dart d)
        {
            Held[(int)hand] = null;
            d.Hand = -1;
            VRHands.SetHidden(hand, false);

            var velocity = Vector3.zero;
            if (d.Count >= 2)
            {
                int newest = (d.Next + VelocitySamples - 1) % VelocitySamples;
                int oldest = d.Count < VelocitySamples ? 0 : d.Next;
                float dt = d.Time[newest] - d.Time[oldest];
                if (dt > 1e-3f) velocity = (d.Pos[newest] - d.Pos[oldest]) / dt;
            }
            d.Velocity = velocity * 1.3f;
            d.Flying = true;
            d.FlightTime = 0f;
        }

        private static void Fly(Dart d, float dt, float ws)
        {
            d.FlightTime += dt;
            d.Velocity += Vector3.down * (9.81f * ws * 0.7f * dt);
            float speed = d.Velocity.magnitude;
            var dir = speed > 0.01f ? d.Velocity / speed : Vector3.down;

            float tip = TipLocal * d.T.lossyScale.x;
            var tipPos = d.T.position + d.T.rotation * Vector3.left * tip;
            float travel = speed * dt;

            if (Physics.SphereCast(tipPos, 0.012f * ws, dir, out var hit, travel + 0.01f * ws, VRHandPhysics.WorldMask, QueryTriggerInteraction.Ignore))
            {
                d.Flying = false;
                var rot = Aim(dir, Mathf.Abs(dir.y) > 0.95f ? Vector3.forward : Vector3.up);
                d.T.SetPositionAndRotation(hit.point + dir * (Embed * ws * 0.5f) - rot * Vector3.left * tip, rot);
                return;
            }

            d.T.SetPositionAndRotation(d.T.position + dir * travel, Aim(dir, Mathf.Abs(dir.y) > 0.95f ? Vector3.forward : Vector3.up));
            if (d.FlightTime > 8f) d.Flying = false; // fell out of the world
        }
    }
}
