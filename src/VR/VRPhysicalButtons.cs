using System;
using System.Collections.Generic;
using UnityEngine;

namespace BendyVR.VR
{
    /// <summary>
    /// "Physical Button interactables": a real button on an object, pressed with the index fingertip. The object no
    /// longer glows or reacts to trigger; pushing the button performs the game's own interaction. The button is the
    /// lift's own floor button, scaled to fit, lit (as the lift's buttons light when pressed) while what it runs is on.
    /// </summary>
    internal static class VRPhysicalButtons
    {
        // Game units (1 m is about 3 units here). The lift button is a dome 0.12 across and 0.16 high, rising from its
        // flat back along (-1, -1, 0) of its own space (measured on the model).
        private const float ButtonScale = 0.85f;
        private const float CapRadius = 0.12f * ButtonScale;
        private const float CapHeight = 0.16f * ButtonScale;
        private const float Travel = 0.05f;
        private static readonly Vector3 ButtonOut = new Vector3(-1f, -1f, 0f).normalized;

        // The sloped rear panel of the Chapter 1 projector, relative to its controller's transform.
        // Measured on the Chapter 1 projector model, whose body is the renderer named "Projector".
        private static readonly Vector3 ModelPos = new Vector3(-40.975f, 4.361f, 1.825f);
        private static readonly Quaternion ModelRot = Quaternion.Euler(270f, 90f, 0f);
        private static readonly Vector3 PanelPos = new Vector3(-39.80f, 3.66f, 1.825f);
        private static readonly Vector3 PanelNormal = new Vector3(0.882f, 0.471f, 0f).normalized;

        // The two hands, then the head (a single ball), which presses buttons too.
        private static readonly List<Vector4>[] HandPoints = { new List<Vector4>(24), new List<Vector4>(24), new List<Vector4>(1) };
        private static readonly bool[] PointsReady = new bool[3];
        private const float NearButtonMetres = 0.5f;
        private static readonly Dictionary<IntPtr, bool> ProjectorOn = new Dictionary<IntPtr, bool>();

        private sealed class Button
        {
            public Interactable Target;
            public Transform Cap;
            public float Size = 1f;
            public bool OneShot;      // works once, then never glows again
            public IntPtr Owner;
            public MeshRenderer CapRenderer;
            public Vector3 Center, Normal;
            public float Depress;
            public bool Latched;
            public readonly bool[] Armed = new bool[3];
        }

        private static readonly List<Button> Buttons = new List<Button>();
        private static readonly HashSet<IntPtr> Targets = new HashSet<IntPtr>();

        public static bool AllowInteract { get; private set; }

        public static bool IsButtonTarget(Interactable i) => i != null && Targets.Contains(i.Pointer);

        /// <summary>Builds the button's visuals on a surface. Returns the moving cap.</summary>
        public static Transform BuildVisual(Transform parent, Vector3 center, Vector3 normal, float size = 1f)
        {
            var rot = Quaternion.FromToRotation(Vector3.up, normal);
            var root = new GameObject("BendyVR_PhysicalButton").transform;
            root.SetPositionAndRotation(center, rot);
            root.SetParent(parent, true);
            root.localScale = Vector3.one * size;

            // The cap moves in and out along the surface's normal (the root's up); the dome inside it faces that way.
            var cap = new GameObject("Cap").transform;
            cap.SetParent(root, false);
            var dome = VRGameParts.Make(VRGameParts.Button, cap, "LiftButton", ownMaterial: true);
            dome.transform.localRotation = Quaternion.FromToRotation(ButtonOut, Vector3.up);
            dome.transform.localScale = Vector3.one * ButtonScale;
            return cap;
        }

        /// <summary>Puts the button on the sloped rear panel of any projector built from the standard model.</summary>
        public static void AddToProjector(Interactable target, ProjectorController projector)
        {
            try
            {
                if (target == null || projector == null) return;
                MeshRenderer body = null;
                foreach (var r in ((Component)projector).GetComponentsInChildren<MeshRenderer>(true))
                    if (r.name == "Projector") { body = r; break; }
                if (body == null) return;

                var inverse = Quaternion.Inverse(ModelRot);
                var t = body.transform;
                Add(target, ((Component)projector).transform, t.position + t.rotation * (inverse * (PanelPos - ModelPos)), t.rotation * (inverse * PanelNormal));
                var added = Buttons[Buttons.Count - 1];
                added.Owner = projector.Pointer;
                ApplyLit(added, ProjectorOn.TryGetValue(projector.Pointer, out bool on) && on);
            }
            catch (Exception e) { ModLog.Warning($"[VR] Projector button: {e.Message}"); }
        }

        /// <summary>The projector started or stopped: its button glows only while it runs.</summary>
        public static void OnProjector(ProjectorController projector, bool on)
        {
            ProjectorOn[projector.Pointer] = on;
            foreach (var b in Buttons) if (b.Owner == projector.Pointer) ApplyLit(b, on);
        }

        /// <summary>A small button on the front of a radio, low on the right as you face it.</summary>
        public static void AddToRadio(Interactable radio)
        {
            try
            {
                var r = ((Component)radio).GetComponentInChildren<MeshRenderer>(true);
                if (r == null) return;
                var t = ((Component)radio).transform;
                var front = RadioFacing * t.forward;
                var right = Vector3.Cross(Vector3.up, -front).normalized;
                var mesh = r.GetComponent<MeshFilter>().sharedMesh.bounds.size; // depth, width, height
                var centre = t.position + (r.transform.position - t.position);
                var at = centre + front * (mesh.x * FaceDepth) + right * (mesh.y * 0.36f) - Vector3.up * (mesh.z * 0.36f);
                Add(radio, t, at, front, 0.4f);
                Buttons[Buttons.Count - 1].OneShot = true;
            }
            catch (Exception e) { ModLog.Warning($"[VR] Radio button: {e.Message}"); }
        }

        /// <summary>
        /// One button, here, for this interaction: any button it had already (and any copy of one carried over when
        /// the game copied the thing) is taken away first.
        /// </summary>
        public static void ReplaceOn(Interactable target, Transform parent, Vector3 center, Vector3 normal, float size)
        {
            try
            {
                for (int i = Buttons.Count - 1; i >= 0; i--)
                {
                    bool same;
                    try { same = Buttons[i].Target != null && Buttons[i].Target.Pointer == target.Pointer; } catch { same = true; }
                    if (!same) continue;
                    try { if (Buttons[i].Cap != null) Discard(Buttons[i].Cap.parent.gameObject); } catch { }
                    Buttons.RemoveAt(i);
                }
                Targets.Remove(target.Pointer);
                foreach (var t in parent.GetComponentsInChildren<Transform>(true))
                    if (t != null && t.name == "BendyVR_PhysicalButton") Discard(t.gameObject);
                Add(target, parent, center, normal, size);
            }
            catch (Exception e) { ModLog.Warning($"[VR] Button: {e.Message}"); }
        }

        /// <summary>Gone at once (Unity only destroys at the end of the frame).</summary>
        private static void Discard(GameObject go)
        {
            go.name = "BendyVR_RemovedButton";
            go.SetActive(false);
            UnityEngine.Object.Destroy(go);
        }

        // The cabinet face, measured on the model. Only the knobs and the plinth stand proud of it.
        private const float FaceDepth = 0.395f;

        /// <summary>+1 when the radio's speaker faces along its forward axis, -1 when it faces the other way.</summary>
        internal const float RadioFacing = -1f;

        public static void Add(Interactable target, Transform parent, Vector3 center, Vector3 normal, float size = 1f)
        {
            try
            {
                normal.Normalize();
                var b = new Button { Target = target, Center = center, Normal = normal, Size = size, Cap = BuildVisual(parent, center, normal, size) };
                b.CapRenderer = b.Cap.GetComponentInChildren<MeshRenderer>();
                Buttons.Add(b);
                Targets.Add(target.Pointer);
                ApplyLit(b, true); // ready to press

                target.AllowShimmer(false);
                target.m_EnableHighlight = false;
                target.ForceRemoveEffects();
            }
            catch (Exception e) { ModLog.Warning($"[VR] Physical button: {e}"); }
        }

        /// <summary>Lit, as a lift button is when pressed, while what it controls is running; plain while it is off.</summary>
        private static void ApplyLit(Button b, bool lit) => VRGameParts.SetLit(b.CapRenderer, lit);

        public static void OnSceneUnloaded()
        {
            for (int i = Buttons.Count - 1; i >= 0; i--)
            {
                bool alive;
                try { alive = Buttons[i].Cap != null && Buttons[i].Target != null; } catch { alive = false; }
                if (alive) continue;
                Buttons.RemoveAt(i);
            }
            Targets.Clear();
            foreach (var b in Buttons) Targets.Add(b.Target.Pointer);
        }

        /// <summary>True when this point is at a button, so the hand may reach through the object's blocky collider.</summary>
        public static bool IsNearButton(Vector3 point)
        {
            float r = 0.3f * VRRig.WorldScale;
            for (int i = 0; i < Buttons.Count; i++)
                if ((Buttons[i].Center - point).sqrMagnitude < r * r) return true;
            return false;
        }

        public static void Update()
        {
            if (Buttons.Count == 0 || VRRig.Mode != RigMode.Game) return;
            float dt = Time.unscaledDeltaTime;
            float near = NearButtonMetres * VRRig.WorldScale;
            PointsReady[0] = PointsReady[1] = PointsReady[2] = false;
            bool headOk = VRRig.Head != null && !VRUI.LaserActive;
            for (int i = 0; i < Buttons.Count; i++)
            {
                var b = Buttons[i];
                try
                {
                    if (b.Cap == null) continue;
                    // A button on something that moves (a radio the ink machine makes) goes with it.
                    var root = b.Cap.parent;
                    b.Center = root.position;
                    b.Normal = root.up;
                }
                catch { continue; }

                float target = 0;
                Hand touching = Hand.Left;
                bool touched = false, byHead = false;
                for (int h = 0; h < 3; h++)
                {
                    var hand = (Hand)Mathf.Min(h, 1);
                    if (h == 2)
                    {
                        // The head: one ball, pressing as a hand does.
                        if (!headOk) { b.Armed[h] = false; continue; }
                        if (!PointsReady[h]) { HandPoints[h].Clear(); HandPoints[h].Add(VRLevers.HeadBall()); PointsReady[h] = true; }
                        if (((Vector3)HandPoints[h][0] - b.Center).sqrMagnitude > near * near) { b.Armed[h] = true; continue; }
                    }
                    else
                    {
                        if (!VRInput.Get(hand).PoseValid) { b.Armed[h] = false; continue; }

                        // The lowest part of the hand over the cap: fingertip, knuckle or palm all count.
                        if ((VRHandPhysics.Palm(hand) - b.Center).sqrMagnitude > near * near) { b.Armed[h] = true; continue; }
                        if (!PointsReady[h]) { VRHands.GetContactPoints(hand, HandPoints[h]); PointsReady[h] = true; }
                    }
                    float capRadius = CapRadius * b.Size, capHeight = CapHeight * b.Size;
                    float lowest = float.MaxValue;
                    foreach (var p in HandPoints[h])
                    {
                        var rel = (Vector3)p - b.Center;
                        float height = Vector3.Dot(rel, b.Normal);
                        float radial = (rel - b.Normal * height).magnitude;
                        if (radial > capRadius + p.w || height < -0.2f) continue;
                        lowest = Mathf.Min(lowest, height - p.w);
                    }

                    // Only a hand arriving from above the cap counts, never one clipping in from the side.
                    if (lowest > capHeight) { b.Armed[h] = true; continue; }
                    if (lowest == float.MaxValue) { b.Armed[h] = false; continue; }
                    if (!b.Armed[h]) continue;

                    float d = Mathf.Clamp(capHeight - lowest, 0, Travel * b.Size);
                    if (d > target) { target = d; touching = hand; touched = true; byHead = h == 2; }
                }

                b.Depress = target >= b.Depress ? target : Mathf.MoveTowards(b.Depress, target, 0.35f * dt);
                b.Cap.localPosition = new Vector3(0, -b.Depress / b.Size, 0);

                if (!b.Latched && touched && b.Depress >= Travel * b.Size * 0.75f)
                {
                    b.Latched = true;
                    if (!byHead) VRInput.Haptic(touching, 0.06f, 0.9f);
                    if (b.OneShot) ApplyLit(b, false);
                    AllowInteract = true;
                    try { b.Target.Interact(); }
                    catch (Exception e) { ModLog.Warning($"[VR] Button press failed: {e.Message}"); }
                    finally { AllowInteract = false; }
                }
                else if (b.Latched && b.Depress < Travel * b.Size * 0.25f)
                {
                    b.Latched = false;
                    if (touched && !byHead) VRInput.Haptic(touching, 0.02f, 0.3f);
                }
            }
        }
    }
}
