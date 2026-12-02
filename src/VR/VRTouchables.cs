using System;
using System.Collections.Generic;
using UnityEngine;

namespace BendyVR.VR
{
    /// <summary>Things that respond to simply being touched, such as the tape players.</summary>
    internal static class VRTouchables
    {
        private sealed class Touchable
        {
            public Interactable Interactable;
            public Renderer Renderer;
            public Collider Collider;
            public Bounds Area => Renderer != null ? Renderer.bounds : Collider.bounds;
            public GameObject Object => Renderer != null ? Renderer.gameObject : Collider.gameObject;
            public readonly bool[] Touching = new bool[3]; // the two hands, then the head
            public bool KeepTrigger;
            public float NextTap;
            public bool Lights;          // lights up for a moment when pressed, as the game lights it (the lift buttons)
            public bool Glowing;
            public Material[] GlowMaterials;
            public float GlowUntil;
        }

        private static readonly List<Touchable> Items = new List<Touchable>();
        private static readonly HashSet<IntPtr> Ids = new HashSet<IntPtr>();   // trigger does nothing on these
        private static readonly HashSet<IntPtr> Known = new HashSet<IntPtr>();
        private static readonly List<Vector4> Points = new List<Vector4>(24);
        private static float _nextScan;

        public static bool AllowInteract { get; private set; }
        public static bool IsTouchable(Interactable i) => i != null && Ids.Contains(i.Pointer);

        /// <param name="keepTrigger">Works by touch and still answers the trigger too.</param>
        /// <param name="byShape">Touched anywhere on its collision shape, not on its first drawn part (for things
        /// whose look keeps changing, such as the ink toy).</param>
        public static void Add(Interactable i, bool keepTrigger = false, bool byShape = false, bool lights = false)
        {
            try
            {
                if (i == null || Known.Contains(i.Pointer)) return;
                var c = ((Component)i).GetComponent<Collider>();
                var r = byShape && c != null ? null : ((Component)i).GetComponentInChildren<MeshRenderer>(true);
                if (c == null && r == null) return;
                Known.Add(i.Pointer);
                if (!keepTrigger) Ids.Add(i.Pointer);
                Items.Add(new Touchable { Interactable = i, Renderer = r, Collider = c, KeepTrigger = keepTrigger, Lights = lights });
            }
            catch (Exception e) { ModLog.Warning($"[VR] Touchable: {e.Message}"); }
        }

        /// <summary>For tests: what this touchable covers, and a touch on it as a hand would make.</summary>
        public static string DebugTouch(Interactable i)
        {
            foreach (var t in Items)
            {
                if (t.Interactable == null || i == null || t.Interactable.Pointer != i.Pointer) continue;
                bool active = t.Interactable.Active;
                AllowInteract = true;
                try { t.Interactable.Interact(); } finally { AllowInteract = false; }
                return $"area {t.Area.size:F2} at {t.Area.center:F1}, active={active}";
            }
            return "not touchable";
        }

        public static void OnSceneUnloaded()
        {
            Items.RemoveAll(t => !Alive(t));
            Ids.Clear();
            Known.Clear();
            foreach (var t in Items)
            {
                Known.Add(t.Interactable.Pointer);
                if (!t.KeepTrigger) Ids.Add(t.Interactable.Pointer);
            }
        }

        private static bool Alive(Touchable t)
        {
            try { return t.Interactable != null && (t.Renderer != null || t.Collider != null); } catch { return false; }
        }

        /// <summary>
        /// The button lights up for a moment as the game lights things you look at: its own highlight on its own
        /// materials. Held every frame, since the game clears the highlight of a button that has just gone inactive.
        /// </summary>
        private static void LightUp(Touchable t)
        {
            try
            {
                if (t.GlowMaterials == null)
                {
                    var list = new List<Material>();
                    var rs = t.Interactable.m_HighlightMeshRenderers;
                    if (rs != null)
                        for (int k = 0; k < rs.Count; k++)
                            if (rs[k] != null) foreach (var m in rs[k].materials) if (m != null && m.HasProperty("_Highlight")) list.Add(m);
                    if (list.Count == 0 && t.Renderer != null)
                        foreach (var m in t.Renderer.materials) if (m != null && m.HasProperty("_Highlight")) list.Add(m);
                    t.GlowMaterials = list.ToArray();
                }
                t.Glowing = true;
                t.GlowUntil = Time.unscaledTime + GlowSeconds;
                Glow(t, true);
            }
            catch (Exception e) { ModLog.Warning($"[VR] Button glow: {e.Message}"); }
        }

        private static void Glow(Touchable t, bool on)
        {
            if (t.GlowMaterials == null) return;
            foreach (var m in t.GlowMaterials)
                try
                {
                    m.SetFloat("_Highlight", on ? 1f : 0f);
                    m.SetFloat("_HighlightStrength", on ? 0.09f : 0f); // the brightest of the game's hover pulse
                }
                catch { /* gone */ }
        }

        /// <summary>A button that lights when pressed: looking at it does nothing, and only the press lights it.</summary>
        public static bool IsLit(Interactable i)
        {
            if (i == null) return false;
            foreach (var t in Items) if (t.Lights && t.Interactable != null && t.Interactable.Pointer == i.Pointer) return true;
            return false;
        }

        private const float GlowSeconds = 1f;
        private const float ButtonMarginMetres = 0.015f;

        private static void FadeGlows()
        {
            foreach (var t in Items)
            {
                if (!t.Glowing) continue;
                bool over = Time.unscaledTime >= t.GlowUntil;
                if (over) t.Glowing = false;
                Glow(t, !over);
            }
        }

        /// <summary>For tests: presses a touchable as a hand would, and says whether it lit up.</summary>
        public static string DebugPress(Interactable i)
        {
            foreach (var t in Items)
            {
                if (t.Interactable == null || i == null || t.Interactable.Pointer != i.Pointer) continue;
                if (t.Lights) LightUp(t);
                return $"lit={t.Glowing} on {(t.GlowMaterials != null ? t.GlowMaterials.Length : 0)} materials, highlight {DebugGlow(t)}";
            }
            return "not touchable";
        }

        private static string DebugGlow(Touchable t)
        {
            try { return t.GlowMaterials != null && t.GlowMaterials.Length > 0 ? t.GlowMaterials[0].GetFloat("_Highlight").ToString("F0") : "-"; } catch { return "?"; }
        }

        /// <summary>For tests: whether this button shows the highlight now.</summary>
        public static string DebugLit(Interactable i)
        {
            foreach (var t in Items)
                if (t.Interactable != null && i != null && t.Interactable.Pointer == i.Pointer) return DebugGlow(t);
            return "not touchable";
        }

        public static void Update()
        {
            FadeGlows();
            if (Items.Count == 0 || VRRig.Mode != RigMode.Game || VRUI.LaserActive) return;
            if (Time.unscaledTime < _nextScan) return;
            _nextScan = Time.unscaledTime + 0.033f;

            float ws = VRRig.WorldScale;
            for (int h = 0; h < 2; h++)
            {
                var hand = (Hand)h;
                if (!VRInput.Get(hand).PoseValid) continue;
                var palm = VRHandPhysics.Palm(hand);
                bool pointsReady = false;

                foreach (var t in Items)
                {
                    if (!Alive(t) || !t.Object.activeInHierarchy) continue;
                    var b = t.Area;
                    if (t.Lights) b.Expand(ButtonMarginMetres * 2f * ws); // a button set into a panel the hand stops at
                    float range = 0.3f * ws + b.extents.magnitude;
                    if ((b.center - palm).sqrMagnitude > range * range) { t.Touching[h] = false; continue; }

                    if (!pointsReady) { VRHands.GetContactPoints(hand, Points); pointsReady = true; }
                    bool touching = false;
                    foreach (var p in Points)
                        if (b.SqrDistance(p) <= p.w * p.w) { touching = true; break; }

                    if (touching && !t.Touching[h] && t.Interactable.Active && Time.unscaledTime >= t.NextTap)
                    {
                        t.NextTap = Time.unscaledTime + 0.25f; // a hand resting on the edge never rattles it
                        VRInput.Haptic(hand, 0.03f, 0.6f);
                        AllowInteract = true;
                        try { t.Interactable.Interact(); }
                        catch (Exception e) { ModLog.Warning($"[VR] Touch: {e.Message}"); }
                        finally { AllowInteract = false; }
                        if (t.Lights) LightUp(t);
                    }
                    t.Touching[h] = touching;
                }
            }
            HeadPress(ws);
        }

        /// <summary>The head presses buttons too (those that light, or are named as buttons): leaning into one taps it.</summary>
        private static void HeadPress(float ws)
        {
            if (VRRig.Head == null) return;
            var ball = VRLevers.HeadBall();
            var head = (Vector3)ball;
            foreach (var t in Items)
            {
                try
                {
                    if (!Alive(t) || !t.Object.activeInHierarchy) continue;
                    if (!t.Lights && ((Component)t.Interactable).name.IndexOf("button", StringComparison.OrdinalIgnoreCase) < 0) { t.Touching[2] = false; continue; }
                    var b = t.Area;
                    if (t.Lights) b.Expand(ButtonMarginMetres * 2f * ws);
                    bool touching = b.SqrDistance(head) <= ball.w * ball.w;
                    if (touching && !t.Touching[2] && t.Interactable.Active && Time.unscaledTime >= t.NextTap)
                    {
                        t.NextTap = Time.unscaledTime + 0.25f;
                        AllowInteract = true;
                        try { t.Interactable.Interact(); }
                        catch (Exception e) { ModLog.Warning($"[VR] Head press: {e.Message}"); }
                        finally { AllowInteract = false; }
                        if (t.Lights) LightUp(t);
                    }
                    t.Touching[2] = touching;
                }
                catch { /* gone */ }
            }
        }
    }
}
