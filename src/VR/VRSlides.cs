using System;
using System.Collections.Generic;
using DG.Tweening;
using UnityEngine;

namespace BendyVR.VR
{
    /// <summary>
    /// Things that slide: desk drawers and the Chapter 5 toilet's tank lid. Grip one and pull it along its track; past
    /// halfway the game's own action runs (the drawer counts as opened, the lid comes off). A drawer pushed back past
    /// halfway closes again, and one let go glides the rest of the way to whichever end it is nearer. Trigger does
    /// nothing on them.
    /// </summary>
    internal static class VRSlides
    {
        private const float ReachMetres = 0.14f;
        private const float SettleSpeed = 3f;   // of the track per second, once let go

        private sealed class Slide
        {
            public Interactable Interactable;
            public Transform T;
            public Vector3 Closed, Open;   // local positions at each end of the track
            public bool OneShot;           // the lid: once the game takes over, it is the game's
            public bool IsOpen, Finished;
            public float Value, GrabOffset;
            public Renderer Handle;
        }

        private static readonly Dictionary<IntPtr, Slide> Slides = new Dictionary<IntPtr, Slide>();
        private static readonly Slide[] Held = new Slide[2];

        public static bool AllowInteract { get; private set; }
        public static bool IsSlide(Interactable i) => i != null && Slides.ContainsKey(i.Pointer);
        public static bool IsHolding(Hand hand) => Held[(int)hand] != null;

        // ------------------------------------------------------------------ registration

        /// <summary>A desk drawer: the game slides it to -0.2 on its own X to open it, and back to close it.</summary>
        public static void AddDrawer(InteractableDrawer drawer)
        {
            try
            {
                if (drawer == null || Slides.ContainsKey(drawer.Pointer)) return;
                var t = ((Component)drawer).transform;
                var closed = t.localPosition;
                bool open = drawer.m_IsOpen;
                if (open) closed.x = closed.x + DrawerTravel; // the save has it open: the track runs back from here
                var end = closed;
                end.x = DrawerOpenX;
                if (Mathf.Abs(end.x - closed.x) < 0.02f) end.x = closed.x - DrawerTravel;
                Add(drawer, t, closed, end, false, open);
            }
            catch (Exception e) { ModLog.Warning($"[VR] Drawer: {e.Message}"); }
        }

        private const float DrawerOpenX = -0.2f;
        private const float DrawerTravel = 0.2f;

        /// <summary>The toilet's tank lid: slid off to 0.7 along its own X, and then the game sets it aside.</summary>
        public static void AddToiletLid(CH5Toilet toilet)
        {
            try
            {
                var lid = toilet.m_Lid;
                if (lid == null || Slides.ContainsKey(lid.Pointer)) return;
                var t = ((Component)lid).transform;
                var closed = t.localPosition;
                var end = closed;
                end.x = 0.7f;
                if (Mathf.Abs(end.x - closed.x) < 0.05f) end.x = closed.x + 0.7f;
                Add(lid, t, closed, end, true, false);
            }
            catch (Exception e) { ModLog.Warning($"[VR] Toilet lid: {e.Message}"); }
        }

        private static void Add(Interactable i, Transform t, Vector3 closed, Vector3 open, bool oneShot, bool isOpen)
        {
            Renderer handle = t.GetComponentInChildren<MeshRenderer>(true);
            Slides[i.Pointer] = new Slide
            {
                Interactable = i, T = t, Closed = closed, Open = open, OneShot = oneShot, IsOpen = isOpen,
                Value = isOpen ? 1f : 0f, Handle = handle,
            };
        }

        public static void OnSceneUnloaded()
        {
            VRInput.GripBlocked = false; // a cutscene that blocked grabbing ends with its scene
            for (int h = 0; h < 2; h++) if (Held[h] != null && !Alive(Held[h])) { Held[h] = null; VRHands.SetHidden((Hand)h, false); }
            var dead = new List<IntPtr>();
            foreach (var kv in Slides) if (!Alive(kv.Value)) dead.Add(kv.Key);
            foreach (var k in dead) Slides.Remove(k);
        }

        private static bool Alive(Slide s)
        {
            try { return s != null && s.Interactable != null && s.T != null && s.T.gameObject != null; } catch { return false; }
        }

        // ------------------------------------------------------------------ per frame

        public static void Update()
        {
            if (Slides.Count == 0 || VRRig.Mode != RigMode.Game) return;
            float dt = Time.unscaledDeltaTime;
            for (int h = 0; h < 2; h++)
            {
                var hand = (Hand)h;
                var s = VRInput.Get(hand);
                var held = Held[h];
                if (held != null)
                {
                    if (!Alive(held) || !s.Grip || !s.PoseValid) { LetGo(hand); continue; }
                    Drag(hand, held);
                }
                else if (!VRUI.LaserActive && s.GripDown && s.PoseValid && Free(hand))
                {
                    var near = Nearest(hand);
                    if (near != null) TakeHold(hand, near);
                }
            }

            // Let go part way: it glides on to the end it is heading for.
            foreach (var sl in Slides.Values)
            {
                if (sl.Finished || Held[0] == sl || Held[1] == sl || !Alive(sl)) continue;
                float target = sl.IsOpen ? 1f : 0f;
                if (Mathf.Abs(sl.Value - target) < 1e-4f) continue;
                sl.Value = Mathf.MoveTowards(sl.Value, target, SettleSpeed * dt);
                Apply(sl);
            }
        }

        private static bool Free(Hand hand) =>
            !VRValves.IsHolding(hand) && !VRHingedLids.IsHolding(hand) && !VRRegularInteractables.IsHolding(hand)
            && !VRItemDock.IsHolding(hand) && !VRLevers.IsHolding(hand) && !VRDoors.IsHolding(hand) && !VRDarts.IsHolding(hand)
            && !VRWeapon.BlocksHand(hand) && !IsHolding(hand);

        private static bool Usable(Slide s) =>
            Alive(s) && !s.Finished && s.Handle != null && s.Interactable.Active && s.T.gameObject.activeInHierarchy;

        private static Slide Nearest(Hand hand)
        {
            var palm = VRHandPhysics.Palm(hand);
            float reach = ReachMetres * VRRig.WorldScale;
            Slide best = null; float bestD = reach * reach;
            foreach (var s in Slides.Values)
            {
                try
                {
                    if (!Usable(s) || Held[0] == s || Held[1] == s) continue;
                    float d = s.Handle.bounds.SqrDistance(palm);
                    if (d < bestD) { bestD = d; best = s; }
                }
                catch { /* destroyed */ }
            }
            return best;
        }

        private static Vector3 World(Slide s, Vector3 local) => s.T.parent != null ? s.T.parent.TransformPoint(local) : local;

        private static float Along(Slide s, Vector3 point)
        {
            var a = World(s, s.Closed);
            var track = World(s, s.Open) - a;
            float len = track.sqrMagnitude;
            return len > 1e-8f ? Vector3.Dot(point - a, track) / len : 0f;
        }

        private static void TakeHold(Hand hand, Slide s)
        {
            Held[(int)hand] = s;
            try { ShortcutExtensions.DOKill(s.T, false); } catch { /* no tween */ }
            // Where it really is now: the game may have been sliding it.
            s.Value = Mathf.Clamp01(Along(s, s.T.position) );
            s.GrabOffset = s.Value - Along(s, VRHandPhysics.Palm(hand));
            VRHands.SetHidden(hand, true);
            VRInput.Haptic(hand, 0.03f, 0.5f);
        }

        private static void LetGo(Hand hand)
        {
            Held[(int)hand] = null;
            VRHands.SetHidden(hand, false);
        }

        private static void Drag(Hand hand, Slide s)
        {
            float before = s.Value;
            s.Value = Mathf.Clamp01(Along(s, VRHandPhysics.Palm(hand)) + s.GrabOffset);
            Apply(s);
            if (Mathf.FloorToInt(before * 6f) != Mathf.FloorToInt(s.Value * 6f)) VRInput.Haptic(hand, 0.01f, 0.25f);
            if (!s.IsOpen && s.Value >= 0.5f) Toggle(hand, s, true);
            else if (s.IsOpen && !s.OneShot && s.Value <= 0.5f) Toggle(hand, s, false);
        }

        private static void Apply(Slide s) => s.T.localPosition = Vector3.Lerp(s.Closed, s.Open, s.Value);

        /// <summary>The game's own open (or close): its sounds and state. A drawer stays in the hand; the lid goes to the game.</summary>
        private static void Toggle(Hand hand, Slide s, bool open)
        {
            s.IsOpen = open;
            try { VRInput.Haptic(hand, 0.06f, 0.8f); } catch { /* no headset */ }
            AllowInteract = true;
            try { s.Interactable.Interact(); }
            catch (Exception e) { ModLog.Warning($"[VR] Slide: {e.Message}"); }
            finally { AllowInteract = false; }
            if (s.OneShot)
            {
                s.Finished = true; // the game slides it the rest of the way and sets it aside
                if (Held[(int)hand] == s) LetGo(hand);
                return;
            }
            try { ShortcutExtensions.DOKill(s.T, false); } catch { /* no tween */ }
            Apply(s); // still where the hand has it
        }

        // ------------------------------------------------------------------ tests

        internal static string DebugPull(Interactable i, float value)
        {
            if (i == null || !Slides.TryGetValue(i.Pointer, out var s)) return "not a slide";
            if (!Usable(s)) return $"not usable (waiting={s.Interactable.Active})";
            s.Value = Mathf.Clamp01(value);
            Apply(s);
            if (!s.IsOpen && s.Value >= 0.5f) Toggle(Hand.Right, s, true);
            else if (s.IsOpen && !s.OneShot && s.Value <= 0.5f) Toggle(Hand.Right, s, false);
            return $"at {s.T.localPosition:F2} (track {s.Closed:F2} to {s.Open:F2}) open={s.IsOpen} finished={s.Finished}";
        }

        internal static int Count => Slides.Count;
    }
}
