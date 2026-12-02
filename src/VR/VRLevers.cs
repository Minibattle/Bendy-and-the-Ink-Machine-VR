using System;
using System.Collections.Generic;
using DG.Tweening;
using UnityEngine;

namespace BendyVR.VR
{
    /// <summary>
    /// Levers are grabbed and pulled by hand. Sliding levers follow the hand along their track, rotating levers swing
    /// on their pivot. Let go early and the lever springs back; pull it home and the game's own lever action runs.
    /// </summary>
    internal static class VRLevers
    {
        private const float ReachMetres = 0.14f;
        private const float CompleteAt = 0.85f;
        private const float RotaryDegrees = 85f; // how far the game's own animation swings a power lever

        private sealed class Lever
        {
            public bool TriggerToo;      // the trigger works it as well (chapter 5's handbrake)
            public Interactable Interactable;
            public Transform T;
            public Renderer Handle;
            public bool Rotary;
            public Quaternion ClosedRot;
            public Vector3 StartLocal;
            public Transform End;
            public float Value;      // 0 at rest, 1 fully pulled
            public float GrabOffset; // slider: where along the track the hand took hold
            public Vector3 LastVector;
            public bool Done, Glowing;
            public float MaxDegrees = RotaryDegrees;
            public SaveStation Station; // repeats: pulls again every time you want to save
            public bool Latched;
            public Func<bool> Ready;    // when set, the lever stays put until this says it may move
            public CH3LeverLight Source; // knows where the lever's track really starts
            public bool Repeats;         // the game can switch it on again later (the toy machine's conveyor lever)
            public bool FromStart;       // the game slides it on from where it is, so it is put back to the start for that
            public float DoneAt;
            public Vector3 Axis = Vector3.up; // a rotary lever turns about this axis of its resting pose
            public bool FinishGameSwing;      // the game turns it by a set amount from wherever it is: done from the start, at once
        }

        private sealed class Push
        {
            public Lever Lever;
            public int Point;
            public float Offset;
            public Vector3 LastVector;
        }

        private static readonly Dictionary<IntPtr, Lever> Levers = new Dictionary<IntPtr, Lever>();
        private static readonly Lever[] Held = new Lever[2];
        private static readonly Push[] Pushing = new Push[3]; // the two hands, then the head
        private static readonly List<Vector4> Points = new List<Vector4>(24);
        private static float _nextGlow;

        public static bool AllowInteract { get; private set; }
        public static bool AllowGlow { get; private set; }

        public static bool IsLever(Interactable i) => i != null && Levers.ContainsKey(i.Pointer);
        public static bool IsHolding(Hand hand) => Held[(int)hand] != null;

        // ------------------------------------------------------------------ registration

        public static void AddRotary(InteractablePowerLever lever)
        {
            try
            {
                var arm = lever.m_Lever;
                if (arm == null || Levers.ContainsKey(lever.Pointer)) return;
                Levers[lever.Pointer] = new Lever
                {
                    Interactable = lever, T = arm, Rotary = true, ClosedRot = arm.localRotation,
                    Handle = arm.GetComponentInChildren<MeshRenderer>(true),
                };
            }
            catch (Exception e) { ModLog.Warning($"[VR] Lever: {e.Message}"); }
        }

        public static void AddSlider(CH3LeverLight lever)
        {
            try
            {
                var i = lever.m_Lever;
                if (i == null || lever.m_EndPosition == null || Levers.ContainsKey(i.Pointer)) return;
                var t = ((Component)i).transform;
                bool pulled = lever.IsComplete; // some levers start the level already pulled
                Levers[i.Pointer] = new Lever
                {
                    Interactable = i, T = t, StartLocal = t.localPosition, End = lever.m_EndPosition, Source = lever,
                    Handle = t.GetComponentInChildren<MeshRenderer>(true), Done = pulled, Value = pulled ? 1f : 0f,
                };
            }
            catch (Exception e) { ModLog.Warning($"[VR] Lever: {e.Message}"); }
        }

        /// <summary>Developer check: pulls a lever all the way, as a hand would.</summary>
        internal static string TestPull(Interactable i)
        {
            if (i == null || !Levers.TryGetValue(i.Pointer, out var l)) return "not registered";
            float track = (l.End.position - StartWorld(l)).magnitude;
            if (!Usable(l)) return $"not usable done={l.Done} active={l.Interactable.Active} track={track:F2}";
            l.Value = 1f;
            Apply(l);
            l.Done = true;
            AllowInteract = true;
            try { l.Interactable.Interact(); }
            finally { AllowInteract = false; }
            return $"pulled, track={track:F2}";
        }

        /// <summary>The Chapter 3 safehouse lever slides between two marked positions.</summary>
        public static void AddSafehouse(CH3SafehouseLever lever)
        {
            try
            {
                if (lever.m_Lever == null || lever.m_OnPosition == null) return;
                // The lever has no interaction of its own: once the handle is in, pulling it goes through the panel.
                var i = lever.m_Lever.GetComponentInChildren<Interactable>(true);
                var panel = lever.m_Panel;
                bool viaPanel = i == null;
                if (viaPanel) i = panel;
                if (i == null || Levers.ContainsKey(i.Pointer)) return;
                var t = lever.m_Lever.transform;
                Levers[i.Pointer] = new Lever
                {
                    Interactable = i, T = t, StartLocal = t.localPosition, End = lever.m_OnPosition,
                    Handle = t.GetComponentInChildren<MeshRenderer>(true),
                    Ready = viaPanel ? () => VRItemDock.WasPlaced(panel) : null,
                };
            }
            catch (Exception e) { ModLog.Warning($"[VR] Lever: {e.Message}"); }
        }

        /// <summary>
        /// The toy machine's conveyor lever, switched on once the plushies are out of the wheels. It slides sideways;
        /// pulled home, the game's own slide finishes it and brings it back for the next time.
        /// </summary>
        public static void AddToyMachine(CH3ToyMachine machine)
        {
            try
            {
                var i = machine.m_ConveyerSwitch;
                var t = machine.m_Lever;
                if (i == null || t == null || Levers.ContainsKey(i.Pointer)) return;
                var end = new GameObject("BendyVR_LeverEnd").transform;
                end.SetParent(t.parent, false);
                end.localPosition = t.localPosition - new Vector3(ToyLeverTravel, 0f, 0f); // as far as the game slides it
                end.localRotation = t.localRotation;
                Levers[i.Pointer] = new Lever
                {
                    Interactable = i, T = t, StartLocal = t.localPosition, End = end,
                    Handle = t.GetComponentInChildren<MeshRenderer>(true), Repeats = true, FromStart = true,
                };
            }
            catch (Exception e) { ModLog.Warning($"[VR] Toy machine lever: {e.Message}"); }
        }

        private const float ToyLeverTravel = 0.71f; // measured: 0.42 to -0.29 along its own X

        /// <summary>For tests: the toy machine lever pulled most of the way by hand, then let go of.</summary>
        internal static string DebugPullPart(Interactable i, float value)
        {
            if (i == null || !Levers.TryGetValue(i.Pointer, out var l)) return "not registered";
            if (!Usable(l)) return $"not usable done={l.Done} active={l.Interactable.Active} handle={(l.Handle != null)}";
            l.Value = value;
            Apply(l);
            if (l.Value >= CompleteAt) Complete(Hand.Left, l);
            return $"at {l.T.localPosition:F2} done={l.Done}";
        }

        /// <summary>
        /// The pull-down lever handles (Chapter 3's lift entrance, by the Butcher Gang fight; Chapter 4's map room,
        /// pipe room and bridge machine). The game turns the handle 80 degrees down about its own X axis.
        /// </summary>
        public static int AddHandleLevers(UnityEngine.SceneManagement.Scene scene)
        {
            int added = 0;
            try
            {
                foreach (var root in scene.GetRootGameObjects())
                    foreach (var i in root.GetComponentsInChildren<Interactable>(true))
                    {
                        var t = ((Component)i).transform;
                        if (t.name != "Handle" || t.parent == null || !t.parent.name.Contains("Lever_Interactable") || Levers.ContainsKey(i.Pointer)) continue;
                        Levers[i.Pointer] = new Lever
                        {
                            Interactable = i, T = t, Rotary = true, ClosedRot = t.localRotation, Axis = Vector3.right,
                            MaxDegrees = HandleLeverDegrees, FinishGameSwing = true,
                            Handle = t.GetComponentInChildren<MeshRenderer>(true),
                            // Ready again whenever the game switches it back on: chapter 4's lift lever is pulled once
                            // before its gear is in (Henry says it's stuck) and again after.
                            Repeats = true,
                        };
                        added++;
                    }
            }
            catch (Exception e) { ModLog.Warning($"[VR] Handle levers: {e.Message}"); }
            return added;
        }

        private const float HandleLeverDegrees = 80f;

        /// <summary>
        /// A handle the game turns by a set amount about one of its own axes (the Chapter 5 chute's handbrakes: 50
        /// degrees back about X). Pulled home by hand, the game's own swing runs from the start.
        /// </summary>
        /// <summary>A lever the trigger works as well as the hand.</summary>
        public static bool TriggerWorks(Interactable i) => i != null && Levers.TryGetValue(i.Pointer, out var l) && l.TriggerToo;

        public static bool AddTurning(Interactable i, Transform t, Vector3 axis, float degrees, bool repeats = false, bool triggerToo = false)
        {
            try
            {
                if (i == null || t == null || Levers.ContainsKey(i.Pointer)) return false;
                Levers[i.Pointer] = new Lever
                {
                    Interactable = i, T = t, Rotary = true, ClosedRot = t.localRotation, Axis = axis, MaxDegrees = degrees,
                    FinishGameSwing = true, Handle = t.GetComponentInChildren<MeshRenderer>(true), Repeats = repeats, TriggerToo = triggerToo,
                };
                return true;
            }
            catch (Exception e) { ModLog.Warning($"[VR] Turning lever: {e.Message}"); return false; }
        }

        /// <summary>The Chapter 5 boat's throttle: it slides to its "on" mark, and back when the boat is released.</summary>
        public static void AddThrottle(CH5DemonWorthy boat)
        {
            try
            {
                var i = boat.m_Lever;
                if (i == null || boat.m_LeverOn == null || Levers.ContainsKey(i.Pointer)) return;
                var t = ((Component)i).transform;
                Levers[i.Pointer] = new Lever
                {
                    Interactable = i, T = t, StartLocal = t.localPosition, End = boat.m_LeverOn, Repeats = true,
                    // Jammed while the boat is clogged or Bendy's hand has it: the game is not listening to the
                    // throttle then, and a pull it never heard left the lever stuck "done" for good.
                    Ready = () => { try { return !boat.m_IsClogged && !boat.m_grabSequencePlaying; } catch { return true; } },
                    Handle = t.GetComponentInChildren<MeshRenderer>(true) ?? t.parent?.GetComponentInChildren<MeshRenderer>(true),
                };
            }
            catch (Exception e) { ModLog.Warning($"[VR] Throttle: {e.Message}"); }
        }

        /// <summary>For tests: what a lever is, and a pull of it by hand to this far.</summary>
        internal static string DebugLever(Interactable i)
        {
            if (i == null || !Levers.TryGetValue(i.Pointer, out var l)) return "not registered";
            return $"rotary={l.Rotary} axis={l.Axis} degrees={l.MaxDegrees} usable={Usable(l)} handle={(l.Handle != null ? l.Handle.name : "none")}";
        }

        /// <summary>The Chapter 2 gate lever slides down its track, but only once every switch box has been thrown.</summary>
        public static void AddGate(CH2MainGateSwitchController gate)
        {
            try
            {
                var i = gate.m_GateSwitchInteract;
                var t = gate.m_GateSwitch;
                if (i == null || t == null || gate.m_GateSwitchEndPos == null || Levers.ContainsKey(i.Pointer)) return;
                Renderer handle = t.GetComponentInChildren<MeshRenderer>(true);
                if (handle == null) handle = ((Component)i).GetComponentInChildren<MeshRenderer>(true);
                Levers[i.Pointer] = new Lever
                {
                    Interactable = i, T = t, StartLocal = t.localPosition, End = gate.m_GateSwitchEndPos, Handle = handle,
                    Ready = () => gate != null && gate.m_ActiveSwitches >= gate.m_MaxSwitches,
                };
            }
            catch (Exception e) { ModLog.Warning($"[VR] Gate lever: {e.Message}"); }
        }

        /// <summary>Adds the game's own power lever to the side of a save station, sized to it.</summary>
        public static void AddSaveStation(SaveStation station)
        {
            try
            {
                var interact = station.m_Interact;
                if (interact == null || Levers.ContainsKey(interact.Pointer)) return;
                var t = BuildSaveLever(((Component)station).transform, out var handle);
                // On the part of the machine its save animation moves, so the lever goes along with it.
                var content = station.m_Content;
                if (content != null && t.parent != null) t.parent.SetParent(content, true);
                // It lights up whenever the station does.
                GlowMirror.Add(GlowMirror.GameParts(interact), t.parent != null ? t.parent.GetComponentsInChildren<Renderer>(true) : new Renderer[] { handle });
                Levers[interact.Pointer] = new Lever
                {
                    Interactable = interact, T = t, Rotary = true, ClosedRot = t.localRotation,
                    Handle = handle, MaxDegrees = RotaryDegrees, Station = station,
                };
            }
            catch (Exception e) { ModLog.Warning($"[VR] Save lever: {e}"); }
        }

        // The game's power lever on a save station: a third of its size on the power room wall (its frame then stands
        // about as tall as the station's clock face is wide).
        private const float SaveLeverScale = 0.4f;
        private const float SaveBevel = 5.85f - 0.01f; // just inside the bevel's edge

        /// <summary>
        /// Builds the game's power lever (its frame and its drum handle) against the left side of the clock body as
        /// you face it. As on the power room wall: the frame's back on the surface, its drum turning about the frame's
        /// width, the handle swinging down when pulled. Returns the handle, which turns about its own Y as the game's does.
        /// </summary>
        internal static Transform BuildSaveLever(Transform station, out Renderer handle)
        {
            var side = new Vector3(-0.08f, 4.95f, -0.94f); // on the left side of the clock body as you face it

            // The frame's own axes: X out of the wall it is fixed to (its front is -X), Y across, Z up.
            var root = new GameObject("BendyVR_SaveLever").transform;
            root.SetParent(station, false);
            root.localPosition = side;
            root.localRotation = Quaternion.LookRotation(Vector3.up, Vector3.right); // Z up, Y along the station, X into the clock
            root.localScale = Vector3.one * SaveLeverScale;

            var frame = VRGameParts.Make(VRGameParts.LeverFrame, root, "Frame");
            // The clock body's side ends at a 45 degree bevel up by its front top (x - y = -5.85 in its space, measured):
            // the frame's corner beyond it is cut off rather than left hanging in the air.
            var keep = Quaternion.Inverse(root.localRotation) * new Vector3(1f, -1f, 0f) * SaveLeverScale;
            float keepFrom = -(side.x - side.y + SaveBevel);
            frame.GetComponent<MeshFilter>().sharedMesh = VRGameParts.Cut(VRGameParts.LeverFrame, keep, keepFrom);
            var drum = VRGameParts.Make(VRGameParts.LeverHandle, root, "Handle");
            drum.transform.localPosition = new Vector3(0.208f, 0f, 0f); // where the game hangs it in its frame
            handle = drum;
            return drum.transform;
        }

        /// <summary>The game put the lever back to its starting position (a puzzle reset).</summary>
        public static void OnGameReset(Interactable i)
        {
            if (i != null && Levers.TryGetValue(i.Pointer, out var l)) { l.Done = false; l.Value = 0; }
        }

        /// <summary>A save, or the game itself, already has this lever pulled.</summary>
        public static void OnGameCompleted(Interactable i)
        {
            if (i != null && Levers.TryGetValue(i.Pointer, out var l)) { l.Done = true; l.Value = 1; }
        }

        public static void OnSceneUnloaded()
        {
            for (int h = 0; h < 2; h++)
            {
                Pushing[h] = null;
                if (Held[h] != null && !Alive(Held[h])) { Held[h] = null; VRHands.SetHidden((Hand)h, false); }
            }
            var dead = new List<IntPtr>();
            foreach (var kv in Levers) if (!Alive(kv.Value)) dead.Add(kv.Key);
            foreach (var k in dead) Levers.Remove(k);
        }

        private static bool Alive(Lever l)
        {
            try { return l != null && l.Interactable != null && l.T != null; } catch { return false; }
        }

        // ------------------------------------------------------------------ per frame

        public static void Update()
        {
            if (Levers.Count == 0 || VRRig.Mode != RigMode.Game) return;
            float dt = Time.unscaledDeltaTime;

            for (int h = 0; h < 2; h++)
            {
                var hand = (Hand)h;
                var state = VRInput.Get(hand);
                var lever = Held[h];
                if (lever != null)
                {
                    if (!Alive(lever) || !state.Grip || !state.PoseValid) { LetGo(hand); continue; }
                    Drag(hand, lever);
                }
                else if (!VRUI.LaserActive && state.GripDown && state.PoseValid && Free(hand))
                {
                    var near = Nearest(hand);
                    if (near != null) TakeHold(hand, near);
                }
            }

            for (int h = 0; h < 2; h++) UpdatePush((Hand)h);
            UpdateHeadPush();

            foreach (var l in Levers.Values)
            {
                if (l.Latched && l.Value < 0.2f) l.Latched = false;
                // A turning lever is ready again as soon as the game switches it back on, wherever its swing left it.
                if (l.Repeats && l.Done && Time.unscaledTime > l.DoneAt + 3f && Alive(l) && l.Interactable.Active
                    && (l.Rotary || (l.T.localPosition - l.StartLocal).sqrMagnitude < 0.0025f))
                {
                    // Back home and switched on again.
                    l.Done = false;
                    l.Value = 0f;
                    continue;
                }
                if (l.Done || l.Value <= 0f || Held[0] == l || Held[1] == l || !Alive(l)) continue;
                if ((Pushing[0] != null && Pushing[0].Lever == l) || (Pushing[1] != null && Pushing[1].Lever == l) || (Pushing[2] != null && Pushing[2].Lever == l)) continue;
                l.Value = Mathf.MoveTowards(l.Value, 0f, 2.5f * dt); // springs back when let go early
                Apply(l);
            }

            if (Time.unscaledTime < _nextGlow) return;
            _nextGlow = Time.unscaledTime + 0.125f;
            UpdateGlow();
        }

        private static bool Free(Hand hand) =>
            !VRValves.IsHolding(hand) && !VRHingedLids.IsHolding(hand) && !VRRegularInteractables.IsHolding(hand)
            && !VRItemDock.IsHolding(hand) && !VRDoors.IsHolding(hand) && !VRDarts.IsHolding(hand) && !VRSlides.IsHolding(hand) && !VRWeapon.BlocksHand(hand);

        private static bool Usable(Lever l) =>
            Alive(l) && !l.Done && l.Handle != null && (l.Station != null || l.Interactable.Active) && l.T.gameObject.activeInHierarchy
            && (l.Ready == null || l.Ready());

        /// <summary>Pressing down on a lever moves it without gripping it. It only ever goes further down this way.</summary>
        private static void UpdatePush(Hand hand)
        {
            int h = (int)hand;
            // A hand holding something (the seeing tool, an item, a weapon) pushes nothing: it took the lever along as
            // well, as if it held both.
            if (Held[h] != null || VRUI.LaserActive || !VRInput.Get(hand).PoseValid || !Free(hand)) { Pushing[h] = null; return; }

            float ws = VRRig.WorldScale;
            var palm = VRHandPhysics.Palm(hand);
            var push = Pushing[h];
            if (push == null)
            {
                foreach (var l in Levers.Values)
                {
                    if (!Usable(l) || l.Latched || Held[0] == l || Held[1] == l) continue;
                    var b = l.Handle.bounds;
                    float range = 0.3f * ws + b.extents.magnitude;
                    if ((b.center - palm).sqrMagnitude > range * range) continue;

                    VRHands.GetContactPoints(hand, Points);
                    for (int i = 0; i < Points.Count; i++)
                    {
                        if (b.SqrDistance(Points[i]) > Points[i].w * Points[i].w) continue;
                        var p = (Vector3)Points[i];
                        Pushing[h] = new Push
                        {
                            Lever = l, Point = i,
                            Offset = l.Rotary ? 0f : l.Value - AlongTrack(l, p),
                            LastVector = l.Rotary ? Vector3.ProjectOnPlane(p - l.T.position, RotaryAxis(l)) : Vector3.zero,
                        };
                        VRInput.Haptic(hand, 0.015f, 0.3f);
                        return;
                    }
                }
                return;
            }

            var lever = push.Lever;
            VRHands.GetContactPoints(hand, Points);
            if (!Usable(lever) || lever.Latched || push.Point >= Points.Count) { Pushing[h] = null; return; }
            var point = (Vector3)Points[push.Point];
            float slack = Points[push.Point].w + 0.05f * ws;
            if (lever.Handle.bounds.SqrDistance(point) > slack * slack) { Pushing[h] = null; return; }

            float before = lever.Value;
            if (lever.Rotary)
            {
                var axis = RotaryAxis(lever);
                var v = Vector3.ProjectOnPlane(point - lever.T.position, axis);
                float delta = Vector3.SignedAngle(push.LastVector, v, axis) / lever.MaxDegrees;
                push.LastVector = v;
                if (delta > 0f) lever.Value = Mathf.Clamp01(lever.Value + delta);
            }
            else lever.Value = Mathf.Max(lever.Value, Mathf.Clamp01(AlongTrack(lever, point) + push.Offset));

            if (lever.Value == before) return;
            Apply(lever);
            if (Mathf.FloorToInt(before * 8f) != Mathf.FloorToInt(lever.Value * 8f)) VRInput.Haptic(hand, 0.01f, 0.3f);
            if (lever.Value >= CompleteAt) { Pushing[h] = null; Complete(hand, lever); }
        }

        // The head is a ball a little behind the eyes; it pushes a lever along as a bare hand does.
        private const float HeadRadiusMetres = 0.11f;
        private const float HeadBackMetres = 0.06f;

        internal static Vector4 HeadBall()
        {
            var head = VRRig.Head;
            float ws = VRRig.WorldScale;
            var p = head.position - head.forward * (HeadBackMetres * ws);
            return new Vector4(p.x, p.y, p.z, HeadRadiusMetres * ws);
        }

        /// <summary>Leaning the head into a lever moves it, as pressing on it with a hand does: only ever further along.</summary>
        private static void UpdateHeadPush()
        {
            if (VRRig.Head == null || VRUI.LaserActive) { Pushing[2] = null; return; }
            float ws = VRRig.WorldScale;
            var ball = HeadBall();
            var point = (Vector3)ball;
            float radius = ball.w;
            var push = Pushing[2];
            if (push == null)
            {
                foreach (var l in Levers.Values)
                {
                    try
                    {
                        if (!Usable(l) || l.Latched || Held[0] == l || Held[1] == l) continue;
                        if (l.Handle.bounds.SqrDistance(point) > radius * radius) continue;
                        Pushing[2] = new Push
                        {
                            Lever = l, Point = 0,
                            Offset = l.Rotary ? 0f : l.Value - AlongTrack(l, point),
                            LastVector = l.Rotary ? Vector3.ProjectOnPlane(point - l.T.position, RotaryAxis(l)) : Vector3.zero,
                        };
                        return;
                    }
                    catch { /* destroyed */ }
                }
                return;
            }

            var lever = push.Lever;
            if (!Usable(lever) || lever.Latched) { Pushing[2] = null; return; }
            float slack = radius + 0.05f * ws;
            if (lever.Handle.bounds.SqrDistance(point) > slack * slack) { Pushing[2] = null; return; }
            float before = lever.Value;
            if (lever.Rotary)
            {
                var axis = RotaryAxis(lever);
                var v = Vector3.ProjectOnPlane(point - lever.T.position, axis);
                float delta = Vector3.SignedAngle(push.LastVector, v, axis) / lever.MaxDegrees;
                push.LastVector = v;
                if (delta > 0f) lever.Value = Mathf.Clamp01(lever.Value + delta);
            }
            else lever.Value = Mathf.Max(lever.Value, Mathf.Clamp01(AlongTrack(lever, point) + push.Offset));
            if (lever.Value == before) return;
            Apply(lever);
            if (lever.Value >= CompleteAt) { Pushing[2] = null; Complete(VRRig.Dominant, lever); }
        }

        private static Lever Nearest(Hand hand)
        {
            var palm = VRHandPhysics.Palm(hand);
            float reach = ReachMetres * VRRig.WorldScale;
            Lever best = null; float bestD = reach * reach;
            foreach (var l in Levers.Values)
            {
                try
                {
                    if (!Usable(l) || Held[0] == l || Held[1] == l) continue;
                    float d = l.Handle.bounds.SqrDistance(palm);
                    if (d < bestD) { bestD = d; best = l; }
                }
                catch { /* destroyed */ }
            }
            return best;
        }

        private static void TakeHold(Hand hand, Lever l)
        {
            Held[(int)hand] = l;
            SetGlow(l, false);
            VRHands.SetHidden(hand, true);
            VRInput.Haptic(hand, 0.03f, 0.5f);
            var palm = VRHandPhysics.Palm(hand);
            if (l.Rotary) l.LastVector = Vector3.ProjectOnPlane(palm - l.T.position, RotaryAxis(l));
            else l.GrabOffset = l.Value - AlongTrack(l, palm);
        }

        private static void LetGo(Hand hand)
        {
            Held[(int)hand] = null;
            VRHands.SetHidden(hand, false);
        }

        private static Vector3 StartWorld(Lever l)
        {
            var local = l.Source != null ? l.Source.m_OriginalPosition : l.StartLocal;
            return l.T.parent != null ? l.T.parent.TransformPoint(local) : local;
        }

        private static float AlongTrack(Lever l, Vector3 point)
        {
            var start = StartWorld(l);
            var track = l.End.position - start;
            float len = track.sqrMagnitude;
            return len > 1e-6f ? Vector3.Dot(point - start, track) / len : 0f;
        }

        private static Vector3 RotaryAxis(Lever l) =>
            (l.T.parent != null ? l.T.parent.rotation : Quaternion.identity) * (l.ClosedRot * -l.Axis);

        private static void Drag(Hand hand, Lever l)
        {
            var palm = VRHandPhysics.Palm(hand);
            float before = l.Value;
            if (l.Rotary)
            {
                var axis = RotaryAxis(l);
                var v = Vector3.ProjectOnPlane(palm - l.T.position, axis);
                if (v.sqrMagnitude < 0.0025f * VRRig.WorldScale * VRRig.WorldScale) return; // too close to the pivot to read
                l.Value = Mathf.Clamp01(l.Value + Vector3.SignedAngle(l.LastVector, v, axis) / l.MaxDegrees);
                l.LastVector = v;
            }
            else l.Value = Mathf.Clamp01(AlongTrack(l, palm) + l.GrabOffset);

            Apply(l);
            if (Mathf.FloorToInt(before * 8f) != Mathf.FloorToInt(l.Value * 8f)) VRInput.Haptic(hand, 0.01f, 0.3f);
            if (l.Value >= CompleteAt && !l.Latched) Complete(hand, l);
        }

        private static void Apply(Lever l)
        {
            if (l.Rotary) l.T.localRotation = l.ClosedRot * Quaternion.AngleAxis(-l.Value * l.MaxDegrees, l.Axis);
            else l.T.position = Vector3.Lerp(StartWorld(l), l.End.position, l.Value);
        }

        private static void Complete(Hand hand, Lever l)
        {
            if (l.Station != null)
            {
                l.Latched = true; // springs back up, ready for the next save
                if (Held[(int)hand] == l) LetGo(hand);
                VRInput.Haptic(hand, 0.1f, 0.9f);
                if (!l.Station.CanSave || !l.Interactable.Active) return;
            }
            else
            {
                l.Done = true;
                l.DoneAt = Time.unscaledTime;
                if (Held[(int)hand] == l) LetGo(hand);
                VRInput.Haptic(hand, 0.1f, 0.9f);
            }
            var hold = l.T.localPosition;
            var holdRot = l.T.localRotation;
            if (l.FinishGameSwing) l.T.localRotation = l.ClosedRot;
            // The game measures its slide from wherever the lever is: from the start, so it ends where it should and
            // carries on smoothly from the hand's spot.
            if (l.FromStart) l.T.localPosition = l.StartLocal;
            AllowInteract = true;
            try { l.Interactable.Interact(); } // the game's own animation finishes the last stretch
            catch (Exception e) { ModLog.Warning($"[VR] Lever failed: {e.Message}"); }
            finally { AllowInteract = false; }
            if (l.FromStart) l.T.localPosition = hold;
            if (l.FinishGameSwing)
            {
                // Its swing finishes at once, from the start, so it ends exactly where the game's own swing would and
                // whatever the game does when the swing ends still happens.
                try { ShortcutExtensions.DOKill(l.T, true); }
                catch { l.T.localRotation = holdRot; }
            }
        }

        private static void UpdateGlow()
        {
            float reach = ReachMetres * VRRig.WorldScale * 1.5f;
            foreach (var l in Levers.Values)
            {
                if (!Alive(l) || l.Handle == null) continue;
                bool near = false;
                if (Usable(l) && !VRUI.LaserActive && Held[0] != l && Held[1] != l)
                    for (int h = 0; h < 2 && !near; h++)
                        near = VRInput.Get((Hand)h).PoseValid && l.Handle.bounds.SqrDistance(VRHandPhysics.Palm((Hand)h)) < reach * reach;
                if (near != l.Glowing) SetGlow(l, near);
            }
        }

        internal static void DebugGlow(Interactable i, bool on) { if (i != null && Levers.TryGetValue(i.Pointer, out var l)) { l.Glowing = !on; SetGlow(l, on); } }

        private static void SetGlow(Lever l, bool on)
        {
            if (l.Glowing == on) return;
            l.Glowing = on;
            AllowGlow = true;
            try
            {
                if (on) l.Interactable.InteractEnter();
                else l.Interactable.InteractExit();
            }
            catch { /* cosmetic */ }
            finally { AllowGlow = false; }
        }
    }
}
