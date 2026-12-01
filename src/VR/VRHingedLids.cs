using System;
using System.Collections.Generic;
using DG.Tweening;
using UnityEngine;

namespace BendyVR.VR
{
    /// <summary>
    /// Trunks and toolboxes: grip the lid and lift it on its real hinge. It stays where gravity takes it, can be
    /// closed again, and the first time it is lifted the game's own "opened" interaction runs. Chapter 2's switch box
    /// doors work the same way, swinging sideways with no gravity.
    /// </summary>
    internal static class VRHingedLids
    {
        private const float MaxAngle = 105f;    // the angle the game's own animation opens to
        private const float BoxDoorAngle = 180f; // the switch box door's own animation turns it this far
        private const float TriggerAngle = 20f;
        private const float ReachMetres = 0.14f;
        private const float Gravity = 420f;     // degrees per second squared

        private sealed class Lid
        {
            public Interactable Owner;       // the trunk, or the switch box door
            public InteractableSwitchBox Box;
            public float Max = MaxAngle;
            public float Dir = -1f;          // which way round local Z opens it
            public bool Gravity = true;
            public bool PlayerIgnored;
            public Vector3 AxisLocal = Vector3.forward; // the hinge, in the lid's own space
            public float OpenAt = TriggerAngle;
            public Func<bool> Usable;                  // when set, it can only be taken hold of while this says so
            public Renderer[] Body;                    // a trunk's whole shape, for "is this inside it"
            public Func<bool> StayOpen;
            public bool IgnoreActive;                  // only Usable says when it can be opened
            public bool EndGameSwing;                  // the game swings it with a tween whose end matters: end it at once
            public bool Closet;                        // the game swings it too: read where it is before moving it                // once opened it swings fully open and can't be shut while this says so
            // A switch box door's leaf, for pushing it with a hand: directions in its own space and sizes in world units.
            public Vector3 LeafLocal, NormalLocal;
            public float Width, HalfHeight, CentreHeight, HalfThickness, LeafOffset;
            public bool CanPush;
            public Transform T;
            public Renderer Top;
            public Quaternion Closed;
            public float Angle, Velocity;
            public bool Opened, Moving, Glowing;
            public Vector3 LastVector;
            public Vector3 Reach;      // grabbed from a distance: the hand works the lid as if it were right on it
            public bool TouchOnly;     // taken hold of only by really touching it: something to pick up sits right by it
        }

        private static readonly Dictionary<IntPtr, Lid> Lids = new Dictionary<IntPtr, Lid>();
        private static readonly Lid[] Held = new Lid[2];
        private static float _nextGlow;

        public static bool AllowInteract { get; private set; }
        public static bool AllowGlow { get; private set; }

        public static bool IsLid(Interactable i) => i != null && Lids.ContainsKey(i.Pointer);

        private static readonly Dictionary<IntPtr, Func<bool>> KeepOpen = new Dictionary<IntPtr, Func<bool>>();

        /// <summary>
        /// Once opened this trunk can't be shut, nor its lid grabbed, until this says otherwise: the hand reaching in
        /// for what is inside takes that, not the lid.
        /// </summary>
        public static void KeepOpenWhile(InteractableTrunk trunk, Func<bool> keep)
        {
            if (trunk == null) return;
            KeepOpen[trunk.Pointer] = keep;
            if (Lids.TryGetValue(trunk.Pointer, out var lid)) lid.StayOpen = keep;
        }

        /// <summary>For tests: lifts the lid past the point where the game opens it, as a hand would.</summary>
        public static void DebugOpenByHand(InteractableTrunk trunk)
        {
            if (!Lids.TryGetValue(trunk.Pointer, out var l) || l.Opened) return;
            l.Angle = l.OpenAt + 1f;
            Apply(l);
            FirstOpen(l);
        }

        public static string DebugLid(InteractableTrunk trunk) =>
            Lids.TryGetValue(trunk.Pointer, out var l) ? $"registered opened={l.Opened} angle={l.Angle:F0} moving={l.Moving} keep rule={(l.StayOpen != null)} held open={KeptOpen(l)}" : "not registered";

        private static bool KeptOpen(Lid l)
        {
            if (!l.Opened || l.StayOpen == null) return false;
            try { return l.StayOpen(); } catch { return false; }
        }
        public static bool IsHolding(Hand hand) => Held[(int)hand] != null;

        public static void Register(InteractableTrunk trunk)
        {
            try
            {
                var t = trunk.m_Lid;
                if (t == null || Lids.ContainsKey(trunk.Pointer)) return;
                Lids[trunk.Pointer] = new Lid
                {
                    Body = ((Component)trunk).GetComponentsInChildren<Renderer>(true),
                    Owner = trunk,
                    T = t,
                    Top = t.GetComponentInChildren<MeshRenderer>(true),
                    Closed = t.localRotation,
                    StayOpen = KeepOpen.TryGetValue(trunk.Pointer, out var keep) ? keep : null,
                };
                Lids[trunk.Pointer].TouchOnly = HoldsADoll(trunk);
                // The player walks through the lid rather than catching it with their legs.
                int passThrough = VRRegularInteractables.PassThroughLayer;
                foreach (var c in t.GetComponentsInChildren<Collider>(true)) c.gameObject.layer = passThrough;
            }
            catch (Exception e) { ModLog.Warning($"[VR] Lid: {e.Message}"); }
        }

        private const float TouchMetres = 0.04f;

        /// <summary>
        /// A doll sits in or on it (chapter 5's toolbox with the little Boris): reaching for the doll took hold of the
        /// lid, as anywhere near its box counted. Its lid is then taken only when the hand really touches it.
        /// </summary>
        private static bool HoldsADoll(InteractableTrunk trunk)
        {
            try
            {
                var box = ((Component)trunk).GetComponent<Collider>();
                if (box == null) return false;
                var b = box.bounds;
                foreach (var c in Physics.OverlapBox(b.center, b.extents * 1.1f, Quaternion.identity, ~0, QueryTriggerInteraction.Ignore))
                    if (c != null && c.name.Contains("Boris_Doll"))
                    {
                        ModLog.Msg($"[VR] {((Component)trunk).name}: a doll by it, so its lid is taken only when touched.");
                        return true;
                    }
            }
            catch { }
            return false;
        }

        /// <summary>How far the palm is from the lid itself (its own turned box, not the room-aligned box around it).</summary>
        private static float DistanceToLid(Lid l, Vector3 palm)
        {
            var mf = l.Top.GetComponent<MeshFilter>();
            if (mf == null || mf.sharedMesh == null) return Mathf.Sqrt(l.Top.bounds.SqrDistance(palm));
            var t = l.Top.transform;
            var b = mf.sharedMesh.bounds;
            var local = t.InverseTransformPoint(palm);
            var inside = new Vector3(Mathf.Clamp(local.x, b.min.x, b.max.x), Mathf.Clamp(local.y, b.min.y, b.max.y), Mathf.Clamp(local.z, b.min.z, b.max.z));
            return t.TransformVector(local - inside).magnitude;
        }

        internal static string DebugGrip(InteractableTrunk trunk) =>
            trunk != null && Lids.TryGetValue(trunk.Pointer, out var l) ? $"touch only={l.TouchOnly}" : "not a lid";

        internal static string DebugTouch(InteractableTrunk trunk, Vector3 palm) =>
            trunk != null && Lids.TryGetValue(trunk.Pointer, out var l) ? $"{DistanceToLid(l, palm) / VRRig.WorldScale:F2} m from the lid" : "not a lid";

        public static void Register(InteractableSwitchBox box)
        {
            try
            {
                var door = box.m_Door;
                if (door == null || Lids.ContainsKey(door.Pointer)) return;
                var t = ((Component)door).transform;
                var l = new Lid
                {
                    Owner = door,
                    Box = box,
                    Max = BoxDoorAngle,
                    Dir = 1f,
                    Gravity = false,
                    T = t,
                    Top = t.GetComponentInChildren<MeshRenderer>(true),
                    Closed = t.localRotation,
                };
                Lids[door.Pointer] = l;
                if (box.m_IsDoorOpen) MarkOpen(l);
                // The door stays solid to hands and props, the way doors are; only the player walks through it.
                MeasureLeaf(l);
                IgnorePlayer(l);
            }
            catch (Exception e) { ModLog.Warning($"[VR] Switch box door: {e.Message}"); }
        }

        /// <summary>
        /// The little door in front of an ink pressure puzzle's power core: it swings sideways on its hinge (the
        /// game turns it 50 degrees round its own Y), and once the puzzle is solved swinging it open runs the game's
        /// opening, which is what makes the core collectable.
        /// </summary>
        public static void RegisterPuzzleDoor(Interactable door, Func<bool> solved)
        {
            try
            {
                if (door == null || Lids.ContainsKey(door.Pointer)) return;
                var t = ((Component)door).transform;
                Lids[door.Pointer] = new Lid
                {
                    Owner = door,
                    T = t,
                    Top = t.GetComponentInChildren<MeshRenderer>(true),
                    Closed = t.localRotation,
                    AxisLocal = Vector3.up,
                    Dir = 1f,
                    Max = PuzzleDoorAngle,
                    Gravity = false,
                    EndGameSwing = true,
                    Usable = solved,
                    IgnoreActive = true, // the game never switches this door on: solving the puzzle unlocks it
                };
                // Touched, pushed or struck, it swings as the switch box doors do, not only when gripped.
                MeasureLeaf(Lids[door.Pointer]);
                IgnorePlayer(Lids[door.Pointer]);
            }
            catch (Exception e) { ModLog.Warning($"[VR] Puzzle door: {e.Message}"); }
        }

        private const float PuzzleDoorAngle = 95f;

        /// <summary>
        /// Something the game swings open by a set angle about one of its own axes: a box flap, a door. Swung past the
        /// opening point by hand, the game's own opening runs and its swing is ended at once, so the hand keeps it.
        /// </summary>
        /// <param name="key">What it is filed under: the interaction itself, or the part, when one interaction has two.</param>
        public static bool RegisterHinge(Interactable owner, Transform t, IntPtr key, Vector3 axis, float dir, float max, Func<bool> usable)
        {
            try
            {
                if (owner == null || t == null || Lids.ContainsKey(key)) return false;
                Lids[key] = new Lid
                {
                    Owner = owner,
                    T = t,
                    Top = t.GetComponentInChildren<MeshRenderer>(true),
                    Closed = t.localRotation,
                    AxisLocal = axis,
                    Dir = dir,
                    Max = max,
                    Gravity = false,
                    EndGameSwing = true,
                    Usable = usable,
                    Closet = true, // the game may have swung it: read where it is when taken hold of
                };
                return true;
            }
            catch (Exception e) { ModLog.Warning($"[VR] Hinge: {e.Message}"); return false; }
        }

        /// <summary>A save with the puzzle already done: the game has set its door open.</summary>
        public static void OnPuzzleDoorForced(Interactable door)
        {
            if (door == null || !Lids.TryGetValue(door.Pointer, out var l)) return;
            for (int h = 0; h < 2; h++) if (Held[h] == l) { Held[h] = null; VRHands.SetHidden((Hand)h, false); }
            l.Opened = true;
            l.Angle = MeasuredAngle(l);
            l.Velocity = 0f;
            l.Moving = false;
        }

        /// <summary>For tests: takes hold of a closet door as a hand would, and lets go.</summary>
        internal static string DebugGrabCloset(Interactable door)
        {
            if (door == null || !Lids.TryGetValue(door.Pointer, out var l)) return "not registered";
            StartDrag(Hand.Left, l, true);
            Held[0] = null; VRHands.SetHidden(Hand.Left, false);
            return $"pushable={Pushable(l)} width {l.Width:F2} half height {l.HalfHeight:F2} angle {l.Angle:F1}";
        }

        internal static float DebugAngle(Interactable door) => door != null && Lids.TryGetValue(door.Pointer, out var l) ? l.Angle : -1f;

        /// <summary>For tests: a held thing at this point, moving this way, against the door.</summary>
        internal static void DebugPushWith(Vector3 at, float radius, Vector3 velocity)
        {
            Palms.Set(Hand.Left, velocity);
            Push(Hand.Left, new Vector4(at.x, at.y, at.z, radius));
        }

        /// <summary>For tests: swings a registered door or lid to an angle as a hand would.</summary>
        public static string DebugSwingDoor(Interactable door, float angle)
        {
            if (door == null || !Lids.TryGetValue(door.Pointer, out var l)) return "not registered";
            bool could = CanOpen(l);
            if (could) { l.Angle = Mathf.Clamp(angle, 0f, l.Max); Apply(l); if (!l.Opened && l.Angle >= l.OpenAt) FirstOpen(l); }
            return $"could open={could} opened={l.Opened} angle={l.Angle:F0} measured={MeasuredAngle(l):F0}";
        }

        /// <summary>A save that already has the switch box open.</summary>
        public static void OnForceOpened(InteractableSwitchBox box)
        {
            Register(box);
            if (box.m_Door != null && Lids.TryGetValue(box.m_Door.Pointer, out var l)) MarkOpen(l);
        }

        /// <summary>The door leaf in its own space: it turns on its hinge axis, is thin one way and wide the other.</summary>
        private static void MeasureLeaf(Lid l)
        {
            try
            {
                var b = new Bounds(); bool any = false;
                foreach (var r in l.T.GetComponentsInChildren<MeshRenderer>(true))
                {
                    var f = r.GetComponent<MeshFilter>();
                    if (r.isPartOfStaticBatch || f == null || f.sharedMesh == null) continue;
                    var mb = f.sharedMesh.bounds;
                    for (int i = 0; i < 8; i++)
                    {
                        var corner = mb.center + Vector3.Scale(mb.extents, new Vector3((i & 1) == 0 ? -1 : 1, (i & 2) == 0 ? -1 : 1, (i & 4) == 0 ? -1 : 1));
                        var p = l.T.InverseTransformPoint(r.transform.TransformPoint(corner));
                        if (!any) { b = new Bounds(p, Vector3.zero); any = true; } else b.Encapsulate(p);
                    }
                }
                if (!any) return;
                float scale = Mathf.Abs(l.T.lossyScale.x);
                // The hinge's own axis is the height; of the other two, the wider is the leaf and the thinner its normal.
                var ax = new Vector3(Mathf.Abs(l.AxisLocal.x), Mathf.Abs(l.AxisLocal.y), Mathf.Abs(l.AxisLocal.z));
                int a = ax.x >= ax.y && ax.x >= ax.z ? 0 : ax.y >= ax.z ? 1 : 2;
                int u = (a + 1) % 3, v = (a + 2) % 3;
                if (b.size[v] > b.size[u]) { int t = u; u = v; v = t; }
                float alongMax = b.max[u], alongMin = b.min[u];
                float sign = Mathf.Abs(alongMax) >= Mathf.Abs(alongMin) ? 1f : -1f; // the leaf runs away from the hinge this way
                var unitU = Vector3.zero; unitU[u] = 1f;
                var unitV = Vector3.zero; unitV[v] = 1f;
                l.LeafLocal = unitU * sign;
                l.NormalLocal = unitV;
                l.Width = Mathf.Max(Mathf.Abs(alongMax), Mathf.Abs(alongMin)) * scale;
                l.HalfHeight = b.extents[a] * scale;
                l.CentreHeight = b.center[a] * scale;
                l.HalfThickness = b.extents[v] * scale;
                l.LeafOffset = b.center[v] * scale;
                l.CanPush = l.Width > 1e-3f;
            }
            catch (Exception e) { ModLog.Warning($"[VR] Switch box door size: {e.Message}"); }
        }

        /// <summary>A door swung out from a wall must not shove the player around.</summary>
        private static void IgnorePlayer(Lid l)
        {
            if (l.PlayerIgnored) return;
            try
            {
                var player = GameManager.Instance != null ? GameManager.Instance.Player : null;
                if (player == null) return;
                var mine = l.T.GetComponentsInChildren<Collider>(true);
                foreach (var pc in ((Component)player).GetComponentsInChildren<Collider>(true))
                    foreach (var c in mine) Physics.IgnoreCollision(pc, c, true);
                l.PlayerIgnored = true;
            }
            catch { /* tried again when the door is first moved */ }
        }

        // A switch box door once open; a puzzle's power core door whenever the puzzle lets it open.
        private static bool Pushable(Lid l) =>
            l.CanPush && Alive(l) && l.T.gameObject.activeInHierarchy && (l.Box != null ? l.Angle > 1f : CanOpen(l));

        /// <summary>Hands pass into an open switch box door instead of stopping at it, so that they can swing it.</summary>
        public static bool NearPushableDoor(Vector3 point)
        {
            foreach (var l in Lids.Values)
            {
                try
                {
                    if (!Pushable(l)) continue;
                    var centre = l.T.position + l.T.TransformDirection(l.LeafLocal) * (l.Width * 0.5f);
                    float range = l.Width * 0.6f + 0.3f * VRRig.WorldScale;
                    if ((centre - point).sqrMagnitude < range * range) return true;
                }
                catch { /* destroyed */ }
            }
            return false;
        }

        private static readonly List<Vector4> Points = new List<Vector4>();
        private static readonly PalmSpeeds Palms = new PalmSpeeds();
        private const float HitBoost = 1.25f;
        private const float MaxSwing = 540f; // degrees per second

        /// <summary>How fast a blow at this point moving this way turns the door (degrees per second, signed).</summary>
        private static float SwingFrom(Lid l, Vector3 point, Vector3 velocity)
        {
            var axis = HingeAxis(l);
            var lever = Vector3.ProjectOnPlane(point - l.T.position, axis);
            float r = lever.magnitude;
            if (r < 0.05f * VRRig.WorldScale) return 0f;
            var tangent = Vector3.Cross(axis, lever / r); // the way the leaf moves as the angle grows
            float speed = Vector3.Dot(velocity, tangent) / r * Mathf.Rad2Deg * HitBoost;
            return Mathf.Clamp(speed, -MaxSwing, MaxSwing);
        }

        /// <summary>The axe hit a switch box door: an open one swings away from the blow.</summary>
        public static void Strike(Collider c, Vector3 point, Vector3 velocity)
        {
            try
            {
                foreach (var l in Lids.Values)
                {
                    if (!l.CanPush || !Alive(l) || !c.transform.IsChildOf(l.T)) continue;
                    if (IsHeldByAnyone(l) || !CanOpen(l)) return;
                    float swing = SwingFrom(l, point, velocity);
                    if (l.Angle <= 0.5f && swing < 0f) return; // shut: it just stops the axe
                    if (Mathf.Abs(swing) < 5f) return;
                    l.Velocity = swing;
                    l.Moving = true;
                    if (!l.Opened && l.Angle + swing * 0.1f >= TriggerAngle) FirstOpen(l);
                    return;
                }
            }
            catch { /* destroyed */ }
        }

        /// <summary>A hand (or what it holds) touching an open switch box door swings it away from the fingers.</summary>
        private static void Push(Hand hand, Vector4? held)
        {
            float ws = VRRig.WorldScale;
            var palm = held.HasValue ? new Vector3(held.Value.x, held.Value.y, held.Value.z) : VRHandPhysics.Palm(hand);
            Lid near = null;
            foreach (var l in Lids.Values)
            {
                try
                {
                    if (!Pushable(l) || IsHeldByAnyone(l)) continue;
                    float reach = l.Width + 0.3f * ws;
                    if ((l.T.position - palm).sqrMagnitude <= reach * reach) { near = l; break; }
                }
                catch { /* destroyed */ }
            }
            if (near == null) return;

            var axis = HingeAxis(near);
            var leaf = near.T.TransformDirection(near.LeafLocal).normalized;
            var normal = near.T.TransformDirection(near.NormalLocal).normalized;
            // Which way a bigger angle moves the leaf along its normal.
            float turn = Mathf.Sign(Vector3.Dot(Vector3.Cross(axis, leaf), normal));
            if (held.HasValue) { Points.Clear(); Points.Add(held.Value); }
            else VRHands.GetContactPoints(hand, Points);
            float best = 0f; int side = 0;
            foreach (var v in Points)
            {
                var d = new Vector3(v.x, v.y, v.z) - near.T.position;
                float along = Vector3.Dot(d, leaf);
                if (along < near.Width * 0.1f || along > near.Width + v.w) continue;
                if (Mathf.Abs(Vector3.Dot(d, axis) - near.CentreHeight * near.Dir) > near.HalfHeight + v.w) continue;
                float off = Vector3.Dot(d, normal) - near.LeafOffset;
                float clearance = v.w * 0.5f + near.HalfThickness;
                if (Mathf.Abs(off) >= clearance) continue;
                float need = Mathf.Atan2(clearance - Mathf.Abs(off), Mathf.Max(along, 0.05f * ws)) * Mathf.Rad2Deg;
                if (need > best) { best = need; side = off >= 0f ? 1 : -1; }
            }
            if (side == 0) return;
            float before = near.Angle;
            near.Angle = Mathf.Clamp(near.Angle - side * turn * best, 0f, near.Max); // away from the hand
            // The hand's speed into the door carries on as its swing, so a flick sends it round.
            float swing = SwingFrom(near, palm, Palms[hand]);
            float away = -side * turn;
            near.Velocity = swing * away > 0f ? swing : 0f;
            near.Moving = Mathf.Abs(near.Velocity) > 1f;
            if (Mathf.Abs(near.Angle - before) < 1e-3f) return;
            Apply(near);
            VRInput.Haptic(hand, 0.006f, 0.15f);
            if (!near.Opened && near.Angle >= near.OpenAt && CanOpen(near)) FirstOpen(near); // pushed open: the game opens it
        }

        private static void MarkOpen(Lid l)
        {
            if (l.Opened && l.Angle > 0f) return;
            // The game set it straight to open: closed is the full swing back from here.
            l.Closed = l.T.localRotation * Quaternion.AngleAxis(-l.Dir * l.Max, l.AxisLocal);
            l.Opened = true;
            l.Angle = l.Max;
            l.Velocity = 0;
        }

        public static string DescribeLid(Interactable i)
        {
            if (i == null || !Lids.TryGetValue(i.Pointer, out var l)) return "not registered";
            return $"angle {l.Angle:F1} opened={l.Opened} moving={l.Moving} leaf {l.LeafLocal} normal {l.NormalLocal} width {l.Width:F2} half height {l.HalfHeight:F2} push={l.CanPush} pushable={Pushable(l)} playerIgnored={l.PlayerIgnored}";
        }

        public static string DescribeDoor(InteractableSwitchBox box)
        {
            if (box?.m_Door == null || !Lids.TryGetValue(box.m_Door.Pointer, out var l)) return "not registered";
            return $"angle {l.Angle:F1} velocity {l.Velocity:F0} moving={l.Moving} leaf {l.LeafLocal} normal {l.NormalLocal} width {l.Width:F2} half height {l.HalfHeight:F2} centre {l.CentreHeight:F2} half thickness {l.HalfThickness:F2} offset {l.LeafOffset:F2} push={l.CanPush} playerIgnored={l.PlayerIgnored}";
        }

        public static bool IsRegisteredBox(InteractableSwitchBox box) => box != null && box.m_Door != null && Lids.ContainsKey(box.m_Door.Pointer);

        /// <summary>For tests: swings a door to an angle as a hand would.</summary>
        public static void DebugSwing(InteractableSwitchBox box, float angle)
        {
            if (box?.m_Door == null || !Lids.TryGetValue(box.m_Door.Pointer, out var l)) return;
            l.Angle = Mathf.Clamp(angle, 0f, l.Max);
            Apply(l);
            if (!l.Opened && l.Angle >= TriggerAngle) FirstOpen(l);
        }

        /// <summary>The game's opening animation must not fight the hand that is holding the lid.</summary>
        public static void OnGameOpened(InteractableTrunk trunk)
        {
            if (!Lids.TryGetValue(trunk.Pointer, out var lid)) return;
            try { ShortcutExtensions.DOKill(lid.T, false); } catch { /* no tween */ }
            Apply(lid);
        }

        /// <summary>A save that already has the trunk open.</summary>
        public static void OnForceOpened(InteractableTrunk trunk)
        {
            if (!Lids.TryGetValue(trunk.Pointer, out var lid)) return;
            lid.Opened = true;
            lid.Angle = MaxAngle;
            lid.Velocity = 0;
            Apply(lid);
        }

        public static void OnSceneUnloaded()
        {
            var dead = new List<IntPtr>();
            foreach (var kv in Lids) if (!Alive(kv.Value)) dead.Add(kv.Key);
            foreach (var k in dead) { Lids.Remove(k); KeepOpen.Remove(k); }
            for (int h = 0; h < 2; h++) if (Held[h] != null && !Alive(Held[h])) { Held[h] = null; VRHands.SetHidden((Hand)h, false); }
        }

        private static bool Alive(Lid l)
        {
            try { return l != null && l.Owner != null && l.T != null; } catch { return false; }
        }

        private static void Apply(Lid l) => l.T.localRotation = l.Closed * Quaternion.AngleAxis(l.Dir * l.Angle, l.AxisLocal);

        private static Vector3 HingeAxis(Lid l) => (l.T.parent != null ? l.T.parent.rotation : Quaternion.identity) * (l.Closed * (l.AxisLocal * l.Dir));

        private static bool CanOpen(Lid l) => (l.Usable == null || l.Usable()) && (l.Opened || l.IgnoreActive || l.Owner.Active);

        /// <summary>Runs a lid's game interaction on purpose, past the block on pressing interact.</summary>
        public static void InteractWith(Interactable i)
        {
            AllowInteract = true;
            try { i.Interact(); }
            catch (Exception e) { ModLog.Warning($"[VR] Interact failed: {e.Message}"); }
            finally { AllowInteract = false; }
        }

        /// <summary>A hiding closet's door: it swings freely on its hinge. Stepping inside is what hides you.</summary>
        public static void RegisterCloset(LittleMiracleStationController station, Func<bool> usable)
        {
            var door = station.m_DoorInteractable;
            if (door == null || Lids.ContainsKey(door.Pointer)) return;
            var t = station.m_Door;
            Lids[door.Pointer] = new Lid
            {
                Owner = door,
                T = t,
                Top = t.GetComponentInChildren<MeshRenderer>(true),
                Closed = t.localRotation,
                AxisLocal = Vector3.up,
                Dir = 1f,
                Max = 90f,
                Gravity = false,
                OpenAt = float.MaxValue, // opening it never runs the game's hiding; walking in does
                Usable = usable,
                Closet = true,
            };
        }

        /// <summary>How far open a closet door is, in degrees.</summary>
        public static float LidAngle(Interactable i) => i != null && Lids.TryGetValue(i.Pointer, out var l) && Alive(l) ? MeasuredAngle(l) : 0f;

        /// <summary>The game is about to swing this door itself: forget where the hand left it.</summary>
        public static void HandOver(Interactable i)
        {
            if (i == null || !Lids.TryGetValue(i.Pointer, out var l)) return;
            for (int h = 0; h < 2; h++) if (Held[h] == l) { Held[h] = null; VRHands.SetHidden((Hand)h, false); }
            l.Velocity = 0f;
            l.Moving = false;
        }

        /// <summary>Where the game has left the door, in this lid's own terms.</summary>
        private static float MeasuredAngle(Lid l)
        {
            (Quaternion.Inverse(l.Closed) * l.T.localRotation).ToAngleAxis(out float deg, out Vector3 axis);
            if (deg > 180f) deg -= 360f;
            if (float.IsNaN(axis.x) || Mathf.Abs(deg) < 0.01f) return 0f;
            return Mathf.Clamp(deg * Mathf.Sign(Vector3.Dot(axis, l.AxisLocal * l.Dir)), 0f, l.Max);
        }

        /// <summary>True when the point is inside a trunk or toolbox whose lid is shut: what is in it can't be reached.</summary>
        public static bool InsideShutTrunk(Vector3 point)
        {
            foreach (var l in Lids.Values)
            {
                try
                {
                    if (l.Body == null || l.Body.Length == 0 || !Alive(l)) continue;
                    if (Quaternion.Angle(l.T.localRotation, l.Closed) > 12f) continue; // open
                    var b = new Bounds(); bool any = false;
                    foreach (var r in l.Body)
                    {
                        if (r == null || !r.gameObject.activeInHierarchy) continue;
                        if (!any) { b = r.bounds; any = true; } else b.Encapsulate(r.bounds);
                    }
                    if (any && b.Contains(point)) return true;
                }
                catch { /* destroyed */ }
            }
            return false;
        }

        public static void Update()
        {
            if (Lids.Count == 0 || VRRig.Mode != RigMode.Game) return;
            float dt = Time.unscaledDeltaTime;

            for (int h = 0; h < 2; h++) Palms.Track((Hand)h, dt);
            for (int h = 0; h < 2; h++)
            {
                var hand = (Hand)h;
                var state = VRInput.Get(hand);
                var lid = Held[h];
                if (lid != null)
                {
                    if (!Alive(lid)) { Held[h] = null; VRHands.SetHidden(hand, false); continue; }
                    if (!state.Grip || !state.PoseValid) { Held[h] = null; lid.Moving = true; VRHands.SetHidden(hand, false); continue; }
                    Drag(hand, lid, dt);
                }
                else if (!VRUI.LaserActive && state.PoseValid && Free(hand))
                {
                    if (state.GripDown)
                    {
                        var near = Nearest(hand);
                        if (near != null) { StartDrag(hand, near, false); continue; }
                    }
                    Push(hand, null);
                }
                else if (!VRUI.LaserActive && state.PoseValid && VRRegularInteractables.HeldShape(hand, out var c, out float r))
                    Push(hand, new Vector4(c.x, c.y, c.z, r)); // what the hand holds swings an open door as well
            }

            foreach (var l in Lids.Values)
                if (l.Moving && !IsHeldByAnyone(l) && Alive(l)) Fall(l, dt);

            if (Time.unscaledTime < _nextGlow) return;
            _nextGlow = Time.unscaledTime + 0.125f;
            UpdateGlow();
        }

        private static bool Free(Hand hand) =>
            !VRValves.IsHolding(hand) && !VRRegularInteractables.IsHolding(hand) && !VRItemDock.IsHolding(hand) && !VRLevers.IsHolding(hand) && !VRDoors.IsHolding(hand) && !VRDarts.IsHolding(hand) && !VRSlides.IsHolding(hand)
            && !VRWeapon.BlocksHand(hand);

        private static bool IsHeldByAnyone(Lid l) => Held[0] == l || Held[1] == l;

        private static Lid Nearest(Hand hand)
        {
            var palm = VRHandPhysics.Palm(hand);
            float reach = ReachMetres * VRRig.WorldScale;
            Lid best = null; float bestD = reach * reach;
            foreach (var l in Lids.Values)
            {
                try
                {
                    if (!Alive(l) || l.Top == null || !l.T.gameObject.activeInHierarchy || !CanOpen(l) || IsHeldByAnyone(l) || KeptOpen(l)) continue;
                    float d = l.Top.bounds.SqrDistance(palm);
                    if (l.TouchOnly)
                    {
                        float touch = TouchMetres * VRRig.WorldScale, at = DistanceToLid(l, palm);
                        if (at > touch) continue;
                        d = at * at;
                    }
                    if (d < bestD) { bestD = d; best = l; }
                }
                catch { /* destroyed */ }
            }
            return best;
        }

        private static Vector3 HandAt(Hand hand, Lid l) => VRHandPhysics.Palm(hand) + l.Reach;

        private static void StartDrag(Hand hand, Lid l, bool fromAfar)
        {
            if (l.Box != null) IgnorePlayer(l);
            Held[(int)hand] = l;
            VRHands.SetHidden(hand, !fromAfar);
            if (l.Closet) l.Angle = MeasuredAngle(l);
            if (l.Closet && !l.CanPush && l.Angle < 1f)
            {
                MeasureLeaf(l); // grabbed while shut: from now on hands, held and thrown things and weapons swing it
            }
            l.Velocity = 0;
            l.Reach = fromAfar ? l.Top.bounds.center - VRHandPhysics.Palm(hand) : Vector3.zero;
            l.LastVector = Vector3.ProjectOnPlane(HandAt(hand, l) - l.T.position, HingeAxis(l));
            VRInput.Haptic(hand, 0.03f, 0.5f);
        }

        private static void Drag(Hand hand, Lid l, float dt)
        {
            var axis = HingeAxis(l);
            var v = Vector3.ProjectOnPlane(HandAt(hand, l) - l.T.position, axis);
            if (v.sqrMagnitude < 0.0025f * VRRig.WorldScale * VRRig.WorldScale) return; // too close to the hinge to read

            float delta = Vector3.SignedAngle(l.LastVector, v, axis);
            l.LastVector = v;
            float before = l.Angle;
            l.Angle = Mathf.Clamp(l.Angle + delta, 0f, l.Max);
            l.Velocity = dt > 1e-4f ? (l.Angle - before) / dt : 0f;
            Apply(l);

            if (Mathf.FloorToInt(before / 15f) != Mathf.FloorToInt(l.Angle / 15f)) VRInput.Haptic(hand, 0.01f, 0.25f);
            if (!l.Opened && l.Angle >= l.OpenAt) FirstOpen(l);
        }

        private static void FirstOpen(Lid l)
        {
            l.Opened = true;
            SetGlow(l, false);
            AllowInteract = true;
            // A solved puzzle's door: the game's interaction is refused while the door is switched off.
            if (l.IgnoreActive && !l.Owner.Active) { try { l.Owner.SetActive(true); } catch { /* destroyed */ } }
            try { l.Owner.Interact(); }
            catch (Exception e) { ModLog.Warning($"[VR] Lid interact failed: {e.Message}"); }
            finally { AllowInteract = false; }
            if (KeptOpen(l))
            {
                // It swings the rest of the way open by itself and stays there.
                for (int h = 0; h < 2; h++) if (Held[h] == l) { Held[h] = null; VRHands.SetHidden((Hand)h, false); }
                l.Velocity = Mathf.Max(l.Velocity, 200f);
                l.Moving = true;
            }
            if (l.Box != null || l.EndGameSwing)
            {
                // The game swings the door with a tween that switches the box on when it ends: end it now, so the
                // switch is live, then put the door back where the hand has it.
                try { ShortcutExtensions.DOKill(l.T, true); } catch { /* no tween */ }
                Apply(l);
            }
        }

        /// <summary>Gravity closes a lid below vertical and rests it fully open beyond vertical.</summary>
        private static void Fall(Lid l, float dt)
        {
            if (KeptOpen(l)) l.Velocity += Gravity * dt; // held open until what is inside is taken
            else if (l.Gravity) l.Velocity += -Gravity * Mathf.Cos(l.Angle * Mathf.Deg2Rad) * dt;
            l.Velocity *= Mathf.Exp((l.Gravity ? -1.2f : -5f) * dt); // a side door just slows to a stop
            l.Angle += l.Velocity * dt;

            if (l.Angle <= 0f) { l.Angle = 0f; l.Velocity = -l.Velocity * 0.2f; }
            else if (l.Angle >= l.Max) { l.Angle = l.Max; l.Velocity = -l.Velocity * 0.2f; }

            if (!l.Opened && l.CanPush && l.Angle >= l.OpenAt && CanOpen(l)) FirstOpen(l); // knocked open
            bool atRest = Mathf.Abs(l.Velocity) < 6f && (!l.Gravity || l.Angle <= 0.01f || l.Angle >= l.Max - 0.01f);
            if (atRest) { l.Velocity = 0; l.Moving = false; }
            Apply(l);
        }

        private static void UpdateGlow()
        {
            foreach (var l in Lids.Values)
            {
                if (!Alive(l) || l.Opened || l.Top == null) continue;
                bool near = false;
                if (CanOpen(l) && !VRUI.LaserActive)
                {
                    float reach = ReachMetres * VRRig.WorldScale * 1.5f;
                    for (int h = 0; h < 2 && !near; h++)
                        near = VRInput.Get((Hand)h).PoseValid && l.Top.bounds.SqrDistance(VRHandPhysics.Palm((Hand)h)) < reach * reach;
                }
                if (near != l.Glowing) SetGlow(l, near);
            }
        }

        private static void SetGlow(Lid l, bool on)
        {
            if (l.Glowing == on) return;
            l.Glowing = on;
            AllowGlow = true;
            try
            {
                if (on) l.Owner.InteractEnter();
                else l.Owner.InteractExit();
            }
            catch { /* cosmetic */ }
            finally { AllowGlow = false; }
        }
    }
}
