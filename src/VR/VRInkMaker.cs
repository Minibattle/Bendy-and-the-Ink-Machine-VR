using System;
using System.Collections.Generic;
using UnityEngine;

namespace BendyVR.VR
{
    /// <summary>
    /// What the ink machines make. Chapter 5's pipe machine makes pipes: each is grabbed into the inventory like a
    /// story item, floats in front of you by its socket and is pushed in by hand (or put in with the trigger, as
    /// some sockets are high up). Chapter 4's ink machine makes a fresh copy of the thing each time, so each copy is set up as it
    /// comes out:
    /// <list type="bullet">
    /// <item>a cup or a bone is a loose prop to pick up and throw;</item>
    /// <item>a gear is a story item, taken into the inventory by hand;</item>
    /// <item>a radio gets one button in the middle of its top, which switches it on, and once it has landed it stays
    /// put instead of being shoved about by walking into it.</item>
    /// </list>
    /// </summary>
    internal static class VRInkMaker
    {
        private const float WatchSeconds = 6f;     // after the machine finishes, its new thing is looked for this long
        private const float ScanSeconds = 0.25f;

        private static readonly List<InkMakerController> Makers = new List<InkMakerController>();
        private static readonly List<CH5InkMakerController> PipeMakers = new List<CH5InkMakerController>();
        private static readonly HashSet<IntPtr> Done = new HashSet<IntPtr>();
        private static readonly List<(Rigidbody body, float seen)> Radios = new List<(Rigidbody, float)>();
        private static float _watchUntil, _nextScan;

        public static void Add(InkMakerController m)
        {
            if (m != null && !Makers.Exists(x => x.Pointer == m.Pointer)) Makers.Add(m);
        }

        public static void Add(CH5InkMakerController m)
        {
            if (m != null && !PipeMakers.Exists(x => x.Pointer == m.Pointer)) PipeMakers.Add(m);
        }

        // ------------------------------------------------------------------ chapter 4's dial
        // The dial on the machine's side is turned by hand: grip it and twist. Let go and it snaps to the nearest of
        // its four settings, and that is what the machine makes. (The game steps it on a quarter turn per press:
        // setting n is the dial turned -90 degrees n times about its own z axis.)

        private const float DialGrabMetres = 0.14f;

        /// <summary>Chapter 4's and chapter 5's machines have the same dial (setting n is -90 degrees n times).</summary>
        private sealed class DialOf
        {
            public IntPtr Ptr;
            public Func<Transform> Dial;
            public Func<Interactable> Frame;
            public Func<int> GetIndex;
            public Action<int> SetIndex;
            public Action Click;
        }

        private static DialOf Of(InkMakerController m) => new DialOf
        {
            Ptr = m.Pointer, Dial = () => m.m_Dial, Frame = () => m.m_DialFrame,
            GetIndex = () => m.m_CurrentDialIndex, SetIndex = v => m.m_CurrentDialIndex = v,
            Click = () => m.m_AudioSwitch?.Play("select")
        };

        private static DialOf Of(CH5InkMakerController m) => new DialOf
        {
            Ptr = m.Pointer, Dial = () => m.m_Dial, Frame = () => m.m_DialFrame,
            GetIndex = () => m.m_CurrentDialIndex, SetIndex = v => m.m_CurrentDialIndex = v,
            Click = () => m.m_AudioSwitch?.Play("select")
        };

        private static IEnumerable<DialOf> Dials()
        {
            foreach (var m in Makers) yield return Of(m);
            foreach (var m in PipeMakers) yield return Of(m);
        }

        private static DialOf _dialMaker;
        private static int _dialHand = -1, _dialShown;
        private static Quaternion _dialZero;
        private static float _dialStart, _dialAngle;
        private static Vector3 _dialRef;

        public static bool IsDial(Interactable i)
        {
            if (i == null) return false;
            foreach (var m in Makers)
                try { if (m.m_DialFrame != null && m.m_DialFrame.Pointer == i.Pointer) return true; } catch { }
            foreach (var m in PipeMakers)
                try { if (m.m_DialFrame != null && m.m_DialFrame.Pointer == i.Pointer) return true; } catch { }
            return false;
        }

        private static Vector3 DialAxis()
        {
            var d = _dialMaker.Dial();
            return (d.parent != null ? d.parent.rotation : Quaternion.identity) * _dialZero * Vector3.forward;
        }

        private static Vector3 TwistRef(Hand hand, Vector3 axis)
        {
            var t = VRHands.GetHandTransform(hand);
            var v = Vector3.ProjectOnPlane(t.up, axis);
            if (v.sqrMagnitude < 0.04f) v = Vector3.ProjectOnPlane(t.right, axis);
            return v.normalized;
        }

        private static int Setting(float angle) => ((Mathf.RoundToInt(-angle / 90f) % 4) + 4) % 4;

        private static void UpdateDial()
        {
            if ((Makers.Count == 0 && PipeMakers.Count == 0) || VRRig.Mode != RigMode.Game) return;
            if (_dialHand < 0) { TryTakeDial(); return; }
            var hand = (Hand)_dialHand;
            var s = VRInput.Get(hand);
            try
            {
                var dial = _dialMaker?.Dial();
                if (dial == null) { _dialHand = -1; VRHands.SetHidden(hand, false); return; }
                if (!s.Grip || !s.PoseValid) { LetGoOfDial(hand); return; }
                var axis = DialAxis();
                _dialAngle = _dialStart + Vector3.SignedAngle(_dialRef, TwistRef(hand, axis), axis);
                dial.localRotation = _dialZero * Quaternion.Euler(0f, 0f, _dialAngle);
                int at = Setting(_dialAngle);
                if (at != _dialShown) { _dialShown = at; VRInput.Haptic(hand, 0.02f, 0.5f); } // a click at each setting
            }
            catch { _dialHand = -1; VRHands.SetHidden(hand, false); }
        }

        private static void TryTakeDial()
        {
            if (VRUI.LaserActive) return;
            for (int h = 0; h < 2; h++)
            {
                var hand = (Hand)h;
                var s = VRInput.Get(hand);
                if (!s.GripDown || !s.PoseValid || VRHands.HoldsAnything(hand) || VRWeapon.BlocksHand(hand)) continue;
                var palm = VRHandPhysics.Palm(hand);
                float reach = DialGrabMetres * VRRig.WorldScale;
                foreach (var m in Dials())
                {
                    try
                    {
                        var frame = m.Frame();
                        var dial = m.Dial();
                        if (dial == null || frame == null || !frame.Active || !((Component)frame).gameObject.activeInHierarchy) continue;
                        bool near = false;
                        foreach (var r in dial.GetComponentsInChildren<Renderer>())
                            if (r.enabled && r.bounds.SqrDistance(palm) <= reach * reach) { near = true; break; }
                        if (!near)
                            foreach (var c in ((Component)frame).GetComponentsInChildren<Collider>())
                                if (c.enabled && c.bounds.SqrDistance(palm) <= reach * reach) { near = true; break; }
                        if (!near) continue;
                        try { DG.Tweening.ShortcutExtensions.DOKill(dial, true); } catch { } // a step still turning finishes first
                        _dialMaker = m;
                        int index = m.GetIndex();
                        _dialZero = dial.localRotation * Quaternion.Euler(0f, 0f, 90f * index);
                        _dialStart = _dialAngle = -90f * index;
                        _dialShown = index;
                        _dialRef = TwistRef(hand, DialAxis());
                        _dialHand = h;
                        VRHands.SetHidden(hand, true); // the hand is on the dial: it is not drawn through it
                        VRInput.Haptic(hand, 0.03f, 0.5f);
                        return;
                    }
                    catch { /* gone */ }
                }
            }
        }

        private static void LetGoOfDial(Hand hand)
        {
            _dialHand = -1;
            VRHands.SetHidden(hand, false);
            try
            {
                int was = _dialMaker.GetIndex(), now = Setting(_dialAngle);
                _dialMaker.Dial().localRotation = _dialZero * Quaternion.Euler(0f, 0f, -90f * now);
                _dialMaker.SetIndex(now);
                if (now != was) { try { _dialMaker.Click(); } catch { } }
                VRInput.Haptic(hand, 0.04f, 0.6f);
            }
            catch { /* gone */ }
        }

        /// <summary>For tests: turns the dial to a setting as a hand would, through the same snap.</summary>
        internal static string DebugTurnDial(int setting)
        {
            DialOf m = null;
            foreach (var d in Dials()) { try { if (d.Dial() != null) m = d; } catch { } } // the newest live one
            if (m == null) return "no machine";
            _dialMaker = m;
            int index = m.GetIndex();
            _dialZero = m.Dial().localRotation * Quaternion.Euler(0f, 0f, 90f * index);
            _dialAngle = -90f * setting + 20f; // let go a little off the setting: it snaps
            LetGoOfDial(Hand.Right);
            return $"was {index}, now {m.GetIndex()}, dial z {m.Dial().localEulerAngles.z:F0}";
        }

        /// <summary>The machine has finished making something: look for it as it comes out.</summary>
        public static void Made() => _watchUntil = Time.unscaledTime + WatchSeconds;

        public static void Update()
        {
            UpdateDial();
            if (Pending.Count > 0) SettleMade();
            if (Radios.Count > 0) SettleRadios();
            if (Time.unscaledTime > _watchUntil || Time.unscaledTime < _nextScan) return; // pending ones settle above
            _nextScan = Time.unscaledTime + ScanSeconds;
            foreach (var m in Makers)
            {
                try
                {
                    Look(m.m_InkMakerCup, Kind.Prop);
                    Look(m.m_InkMakerBone, Kind.Prop);
                    Look(m.m_InkMakerGear, Kind.Story);
                    Look(m.m_InkMakerRadio, Kind.Radio);
                }
                catch { /* gone with its level */ }
            }
            foreach (var m in PipeMakers)
            {
                try
                {
                    Look(m.m_InkMakerPipeBasic, Kind.Pipe);
                    Look(m.m_InkMakerPipeCorner, Kind.Pipe);
                    Look(m.m_InkMakerPipeThreeWay, Kind.Pipe);
                }
                catch { /* gone with its level */ }
            }
        }

        private enum Kind { Prop, Story, Radio, Pipe }

        /// <summary>Copies of this template, out in the world and not set up yet: noted, and set up once settled.</summary>
        private static void Look(Rigidbody template, Kind kind)
        {
            if (template == null) return;
            string name = template.name;
            foreach (var b in UnityEngine.Object.FindObjectsOfType<Rigidbody>())
            {
                if (b == null || b.Pointer == template.Pointer || Done.Contains(b.Pointer)) continue;
                if (!b.name.StartsWith(name) || !b.gameObject.activeInHierarchy) continue;
                Done.Add(b.Pointer);
                Pending.Add(new MadeThing { Body = b, Kind = kind, Seen = Time.unscaledTime, FullScale = template.transform.localScale });
            }
        }

        private sealed class MadeThing
        {
            public Rigidbody Body;
            public Kind Kind;
            public float Seen;
            public Vector3 FullScale;
        }

        private static readonly List<MadeThing> Pending = new List<MadeThing>();
        private static readonly List<CH4BridgeMachine> Bridges = new List<CH4BridgeMachine>();

        public static void AddBridge(CH4BridgeMachine b)
        {
            if (b != null && !Bridges.Exists(x => x.Pointer == b.Pointer)) Bridges.Add(b);
        }

        /// <summary>
        /// Something the machine made, once it has finished growing out of the machine and come to rest: set up then.
        /// Measured while still growing, a cup was held by the wrong spot and flew strangely.
        /// </summary>
        private static void SettleMade()
        {
            for (int i = Pending.Count - 1; i >= 0; i--)
            {
                var p = Pending[i];
                try
                {
                    if (p.Body == null) { Pending.RemoveAt(i); continue; }
                    var t = p.Body.transform;
                    float age = Time.unscaledTime - p.Seen;
                    bool grown = (t.localScale - p.FullScale).sqrMagnitude <= 0.0004f * Mathf.Max(1e-4f, p.FullScale.sqrMagnitude);
                    bool resting = p.Body.isKinematic || p.Body.velocity.sqrMagnitude < 0.04f;
                    if (age < 1f || ((!grown || !resting) && age < 8f)) continue;
                    Pending.RemoveAt(i);
                    if (!grown) t.localScale = p.FullScale;
                    SetUp(p.Body, p.Kind);
                }
                catch { Pending.RemoveAt(i); }
            }
        }

        private static void SetUp(Rigidbody b, Kind kind)
        {
            var t = b.transform;
            switch (kind)
            {
                case Kind.Prop:
                    // The body as a plain prop's: the machine's own settings (locked turning, an off-centre weight)
                    // made a thrown cup fly strangely.
                    b.constraints = RigidbodyConstraints.None;
                    b.ResetCenterOfMass();
                    b.ResetInertiaTensor();
                    b.drag = 0.05f;
                    b.angularDrag = 0.3f;
                    b.useGravity = true;
                    VRRegularInteractables.RegisterObject(t, quiet: true);
                    Log.Add($"{t.name}: prop={VRRegularInteractables.IsRegistered(t)}");
                    break;
                case Kind.Story:
                    var i = t.GetComponentInChildren<Interactable>(true);
                    Interactable slot = null;
                    foreach (var br in Bridges) try { if (br.m_MissingGear != null) { slot = br.m_MissingGear; break; } } catch { }
                    if (i != null && slot != null) VRItemDock.AddPair(i, slot); // floats in front of you at the bridge, fits in place
                    else if (i != null) VRRegularInteractables.Register(i, RegularKind.Collectible);
                    Log.Add($"{t.name}: story item by hand={(i != null && VRRegularInteractables.IsRegular(i))}, goes to {(slot != null ? slot.name : "nowhere known")}");
                    break;
                case Kind.Radio:
                    Radios.Add((b, Time.unscaledTime - 2f));
                    break;
                case Kind.Pipe:
                    var pipe = t.GetComponentInChildren<Interactable>(true);
                    var socket = SocketFor(t.name);
                    if (pipe != null && socket != null) VRItemDock.AddPair(pipe, socket, triggerToo: true);
                    else if (pipe != null) VRRegularInteractables.Register(pipe, RegularKind.Collectible);
                    Log.Add($"{t.name}: story item by hand={(pipe != null && VRRegularInteractables.IsRegular(pipe))}, goes to {(socket != null ? socket.name : "nowhere known")}");
                    break;
            }
        }

        /// <summary>A new radio, once it has come to rest: its button on top, and it no longer slides about.</summary>
        private static void SettleRadios()
        {
            for (int i = Radios.Count - 1; i >= 0; i--)
            {
                var (b, seen) = Radios[i];
                try
                {
                    if (b == null) { Radios.RemoveAt(i); continue; }
                    bool resting = b.isKinematic || b.velocity.sqrMagnitude < 0.01f;
                    if (Time.unscaledTime - seen < 1.5f || (!resting && Time.unscaledTime - seen < 6f)) continue;
                    Radios.RemoveAt(i);
                    b.velocity = Vector3.zero;
                    b.isKinematic = true; // walking into it no longer shoves it along
                    var t = b.transform;
                    var target = t.GetComponentInChildren<Interactable>(true);
                    if (target == null) continue;
                    // The middle of its top, as it stands.
                    var bounds = new Bounds(); bool any = false;
                    foreach (var r in t.GetComponentsInChildren<MeshRenderer>())
                    {
                        if (!r.enabled || r.name.StartsWith("BendyVR_")) continue;
                        if (!any) { bounds = r.bounds; any = true; } else bounds.Encapsulate(r.bounds);
                    }
                    if (!any) continue;
                    var centre = bounds.center;
                    var from = new Vector3(centre.x, bounds.max.y + 1f, centre.z);
                    var top = new Vector3(centre.x, bounds.max.y, centre.z);
                    // Its curved top, measured where it really is.
                    foreach (var hit in Physics.RaycastAll(from, Vector3.down, bounds.size.y + 1f, Physics.DefaultRaycastLayers, QueryTriggerInteraction.Ignore))
                        if (hit.collider.transform.IsChildOf(t)) { top = hit.point; break; }
                    VRPhysicalButtons.ReplaceOn(target, t, top, Vector3.up, 0.4f);
                    int buttons = 0;
                    foreach (var c in t.GetComponentsInChildren<Transform>(true)) if (c.name == "BendyVR_PhysicalButton") buttons++;
                    Log.Add($"{t.name}: buttons {buttons}, at {(top.y - bounds.max.y):F2} from the top of its box, pressable={VRPhysicalButtons.IsButtonTarget(target)}, stays put={b.isKinematic}");
                }
                catch { Radios.RemoveAt(i); }
            }
        }

        /// <summary>The empty socket in the administration's pipe puzzle that this pipe fits.</summary>
        private static Interactable SocketFor(string pipe)
        {
            foreach (var a in Resources.FindObjectsOfTypeAll<CH5Administration>())
            {
                if (a == null || !((Component)a).gameObject.scene.IsValid()) continue;
                if (pipe.Contains("PipeBasic")) return a.m_PipeBasicEmpty;
                if (pipe.Contains("PipeCorner")) return a.m_PipeCornerEmpty;
                if (pipe.Contains("PipeThreeWay")) return a.m_PipeThreeWayEmpty;
            }
            return null;
        }

        internal static readonly List<string> Log = new List<string>();

        public static void OnSceneUnloaded()
        {
            Makers.RemoveAll(m => { try { return m == null || ((Component)m).gameObject == null; } catch { return true; } });
            PipeMakers.RemoveAll(m => { try { return m == null || ((Component)m).gameObject == null; } catch { return true; } });
            Radios.Clear();
            Pending.Clear();
            Bridges.RemoveAll(b => { try { return b == null || ((Component)b).gameObject == null; } catch { return true; } });
        }
    }
}
