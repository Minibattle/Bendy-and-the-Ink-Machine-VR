using System;
using System.Collections.Generic;
using DG.Tweening;
using UnityEngine;

namespace BendyVR.VR
{
    /// <summary>
    /// Doors swing on their real hinge: grip the handle side and push or pull. A door that can't open stays put, and
    /// grabbing it does what pressing interact would have done (the locked rattle, a line of dialogue, and so on).
    /// </summary>
    internal static class VRDoors
    {
        private const float ReachMetres = 0.16f;
        private const float MaxAngle = 125f;
        private const float StartAngle = 6f;

        private sealed class Door
        {
            public BaseDoorController Base;
            public DoorController Simple;
            public CustomDoorController Custom;
            public Interactable Front, Back;
            public Transform Hinge;
            public Quaternion Closed;
            public Vector3 LeafDir;      // hinge space, from the hinge toward the handle edge
            public float Width, HalfHeight, CentreY;
            public Vector3 LeafCentre;   // hinge space: how far the leaf's middle sits from the hinge line, across the door
            public float HalfThickness;
            public float Angle, Velocity;
            public bool Moving, Stuck;
            public bool OpenedByHand;    // once a handle has opened it, it can always be swung shut and open again
            public bool Sealed => Base != null && SealedDoors.Contains(Base.Pointer); // shut for good by the story
            public float GameAnimUntil;
            public float StopTweensUntil; // a door the game would swing by itself: the hand moves it instead
            public Vector3 LastVector;
            public bool PassThrough;     // standing open: the player walks through it instead of being shoved
            public readonly List<Collider> Colliders = new List<Collider>();
            public readonly List<KeyValuePair<GameObject, int>> Solid = new List<KeyValuePair<GameObject, int>>();
        }

        private static readonly List<Door> Doors = new List<Door>();
        private static readonly HashSet<IntPtr> Parts = new HashSet<IntPtr>();
        private static readonly Door[] Held = new Door[2];
        private static readonly Door[] Pushed = new Door[2];
        private static readonly int[] PushSide = new int[2];
        private static readonly List<Door> Pushable = new List<Door>();
        private static readonly List<Vector4> Points = new List<Vector4>(24);
        private static readonly PalmSpeeds Palms = new PalmSpeeds();
        private static float _nextPushScan;
        private const float MinHalfThickness = 0.05f;
        private const float HitBoost = 1.25f;       // a door flies a little faster than the hand that struck it
        private const float MaxSwingSpeed = 540f;   // degrees per second
        private const float SwingDrag = 1.4f;
        private const float FrameBounce = 0.2f;
        private const float ShutAngle = 2f;
        private const float PushContact = 0.5f;        // how much of the hand's own radius counts as touching
        private const float PushHalfThickness = 0.06f; // the leaf itself, ignoring handles that stick out of it
        private const float DoorwayMetres = 0.45f;

        public static bool AllowInteract { get; private set; }
        public static int Count => Doors.Count;
        public static bool IsDoorPart(Interactable i) => i != null && Parts.Contains(i.Pointer);
        public static bool IsHolding(Hand hand) => Held[(int)hand] != null;

        // ------------------------------------------------------------------ registration

        public static void Add(BaseDoorController door)
        {
            try
            {
                if (door.m_Door == null) return;
                var d = new Door { Base = door, Front = door.m_DoorFront, Back = door.m_DoorBack, Hinge = door.m_Door };
                if (!Measure(d)) return;
                Doors.Add(d); _doorsVersion++;
                if (d.Front != null) Parts.Add(d.Front.Pointer);
                if (d.Back != null) Parts.Add(d.Back.Pointer);
            }
            catch (Exception e) { ModLog.Warning($"[VR] Door: {e.Message}"); }
        }

        public static void Add(DoorController door)
        {
            try
            {
                if (door.m_DoorHinge == null) return;
                var d = new Door { Simple = door, Front = door, Hinge = door.m_DoorHinge };
                if (!Measure(d)) return;
                Doors.Add(d); _doorsVersion++;
                Parts.Add(door.Pointer);
            }
            catch (Exception e) { ModLog.Warning($"[VR] Door: {e.Message}"); }
        }

        /// <summary>Chapter 3's bathroom stalls and other one-off doors.</summary>
        public static void Add(CustomDoorController door)
        {
            try
            {
                if (door.m_DoorHinge == null || door.m_DoorInteractable == null) return;
                var d = new Door { Custom = door, Front = door.m_DoorInteractable, Hinge = door.m_DoorHinge };
                if (!Measure(d)) return;
                Doors.Add(d); _doorsVersion++;
                Parts.Add(d.Front.Pointer);
            }
            catch (Exception e) { ModLog.Warning($"[VR] Door: {e.Message}"); }
        }

        /// <summary>Finds the door leaf: the biggest mesh on the hinge, measured in hinge space.</summary>
        private static bool Measure(Door d)
        {
            d.Closed = d.Hinge.localRotation;
            foreach (var c in d.Hinge.GetComponentsInChildren<Collider>(true))
            {
                d.Solid.Add(new KeyValuePair<GameObject, int>(c.gameObject, c.gameObject.layer));
                if (!c.isTrigger) d.Colliders.Add(c);
            }
            float best = 0; Bounds leaf = default; bool found = false;
            foreach (var mf in d.Hinge.GetComponentsInChildren<MeshFilter>(true))
            {
                var mesh = mf.sharedMesh;
                if (mesh == null || mf.GetComponent<MeshRenderer>() == null || mf.GetComponent<MeshRenderer>().isPartOfStaticBatch) continue;
                var mb = mesh.bounds;
                Bounds b = default; bool has = false;
                for (int c = 0; c < 8; c++)
                {
                    var corner = mb.center + Vector3.Scale(mb.extents, new Vector3((c & 1) == 0 ? -1 : 1, (c & 2) == 0 ? -1 : 1, (c & 4) == 0 ? -1 : 1));
                    var p = d.Hinge.InverseTransformPoint(mf.transform.TransformPoint(corner));
                    if (!has) { b = new Bounds(p, Vector3.zero); has = true; } else b.Encapsulate(p);
                }
                float size = b.size.sqrMagnitude;
                if (size > best) { best = size; leaf = b; found = true; }
            }
            if (!found) return false;

            var c0 = leaf.center; c0.y = 0;
            bool alongX = Mathf.Abs(c0.x) >= Mathf.Abs(c0.z);
            d.LeafDir = alongX ? new Vector3(Mathf.Sign(c0.x), 0, 0) : new Vector3(0, 0, Mathf.Sign(c0.z));
            d.Width = alongX ? Mathf.Max(Mathf.Abs(leaf.min.x), Mathf.Abs(leaf.max.x)) : Mathf.Max(Mathf.Abs(leaf.min.z), Mathf.Abs(leaf.max.z));
            d.HalfHeight = leaf.extents.y;
            d.CentreY = leaf.center.y;
            d.LeafCentre = alongX ? new Vector3(0, 0, leaf.center.z) : new Vector3(leaf.center.x, 0, 0);
            d.HalfThickness = Mathf.Max(MinHalfThickness, alongX ? leaf.extents.z : leaf.extents.x);
            return d.Width > 0.2f;
        }

        public static void OnSceneUnloaded()
        {
            for (int h = 0; h < 2; h++)
                if (Held[h] != null && !Alive(Held[h])) { Held[h] = null; VRHands.SetHidden((Hand)h, false); }
            Doors.RemoveAll(d => !Alive(d));
            Enemies.Clear(); _doorsVersion++;
            VREnemyBodies.OnSceneUnloaded();
            // A sealed door gone with its level: its address may be reused by another object.
            SealedList.RemoveAll(x => { bool gone; try { gone = x == null || ((Component)x).gameObject == null; } catch { gone = true; } if (gone) SealedDoors.Remove(x != null ? x.Pointer : IntPtr.Zero); return gone; });
            Pushable.Clear();
            Pushed[0] = Pushed[1] = null;
            Parts.Clear();
            foreach (var d in Doors)
            {
                if (d.Front != null) Parts.Add(d.Front.Pointer);
                if (d.Back != null) Parts.Add(d.Back.Pointer);
            }
        }

        private static bool Alive(Door d)
        {
            try { return d != null && d.Hinge != null; } catch { return false; }
        }

        // ------------------------------------------------------------------ state

        /// <summary>
        /// The game has shut this door for good (chapter 2's chase ends with the door slammed behind you): it can't be
        /// taken hold of, pushed, knocked open or used with the trigger any more, and makes no sound when tried.
        /// </summary>
        // Kept by the game's door itself, not by the mod's record of it, which is rebuilt as level sections load.
        private static readonly HashSet<IntPtr> SealedDoors = new HashSet<IntPtr>();
        private static readonly List<BaseDoorController> SealedList = new List<BaseDoorController>();

        public static void Seal(BaseDoorController door)
        {
            if (door == null || !SealedDoors.Add(door.Pointer)) return;
            SealedList.Add(door);
            foreach (var d in Doors)
            {
                try
                {
                    if (d.Base == null || d.Base.Pointer != door.Pointer) continue;
                    d.OpenedByHand = false;
                    for (int h = 0; h < 2; h++) { if (Held[h] == d) LetGo((Hand)h, d); if (Pushed[h] == d) Pushed[h] = null; }
                }
                catch { /* destroyed */ }
            }
        }

        /// <summary>
        /// The game closed or locked this door itself (chapter 1 shuts every door before the chase). A door opened by
        /// hand earlier had stayed free to swing whatever the game said; from now on its lock counts again.
        /// </summary>
        public static void GameTookOver(IntPtr controller)
        {
            foreach (var d in Doors)
            {
                try
                {
                    bool mine = (d.Base != null && d.Base.Pointer == controller) || (d.Simple != null && d.Simple.Pointer == controller)
                                || (d.Custom != null && d.Custom.Pointer == controller);
                    if (!mine || !d.OpenedByHand) continue;
                    d.OpenedByHand = false;
                }
                catch { /* destroyed */ }
            }
        }

        private static bool IsLocked(Door d) => d.Base != null ? d.Base.IsLocked : d.Custom != null ? d.Custom.IsLocked : d.Simple.IsLocked;
        private static bool IsOpen(Door d) => d.Base != null ? d.Base.IsOpen : d.Custom != null ? d.Custom.IsOpen : d.Simple.IsOpen;

        private static float CurrentAngle(Door d) => Vector3.SignedAngle(ClosedDir(d), d.Hinge.TransformDirection(d.LeafDir), Up(d));

        private static bool Openable(Door d)
        {
            if (d.Sealed) return false;
            if (d.OpenedByHand) return true;
            if (IsLocked(d)) return false;
            if (IsOpen(d) || Mathf.Abs(CurrentAngle(d)) > 1.5f) return true; // already standing open or ajar
            return (d.Front != null && d.Front.Active) || (d.Back != null && d.Back.Active);
        }

        /// <summary>A door already open or ajar can be shoved with a bare hand. Closed doors need their handle.</summary>
        private static bool CanPush(Door d)
        {
            if (!Alive(d) || d.Sealed || !d.Hinge.gameObject.activeInHierarchy || Time.unscaledTime < d.GameAnimUntil) return false;
            if (d.OpenedByHand) return true;
            return !IsLocked(d) && (IsOpen(d) || Mathf.Abs(CurrentAngle(d)) > 1.5f);
        }

        /// <summary>Hands pass into a pushable door instead of stopping at it, so that they can move it.</summary>
        public static bool NearPushableDoor(Vector3 point)
        {
            foreach (var d in Pushable)
            {
                try
                {
                    var centre = d.Hinge.TransformPoint(d.LeafDir * (d.Width * 0.5f));
                    float range = d.Width * 0.6f + 0.35f * VRRig.WorldScale;
                    if ((centre - point).sqrMagnitude < range * range) return true;
                }
                catch { /* destroyed */ }
            }
            return false;
        }

        private static void UpdatePush(Hand hand, float dt)
        {
            int h = (int)hand;
            if (Held[h] != null || VRUI.LaserActive || !VRInput.Get(hand).PoseValid) { Pushed[h] = null; return; }

            float ws = VRRig.WorldScale;
            var palm = VRHandPhysics.Palm(hand);
            bool anyNear = false;
            foreach (var d in Pushable)
            {
                float reach = d.Width + 0.4f * ws;
                if (Alive(d) && (d.Hinge.position - palm).sqrMagnitude <= reach * reach) { anyNear = true; break; }
            }
            if (!anyNear) { Pushed[h] = null; return; }

            VRHands.GetContactPoints(hand, Points);
            Door touched = null; int side = 0; float need = 0f, contactAlong = 1f;

            foreach (var d in Pushable)
            {
                if (!Alive(d) || Held[0] == d || Held[1] == d) continue;
                float reach = d.Width + 0.4f * ws;
                if ((d.Hinge.position - palm).sqrMagnitude > reach * reach) continue;

                var normal = Vector3.Cross(Vector3.up, d.LeafDir); // hinge space: a positive angle swings the leaf toward this
                float leafOffset = Vector3.Dot(d.LeafCentre, normal);
                int useSide = Pushed[h] == d ? PushSide[h] : 0;
                foreach (var v in Points)
                {
                    var p = d.Hinge.InverseTransformPoint(v);
                    float along = Vector3.Dot(p, d.LeafDir);
                    if (along < d.Width * 0.12f || along > d.Width + v.w || Mathf.Abs(p.y - d.CentreY) > d.HalfHeight) continue;

                    float off = Vector3.Dot(p, normal) - leafOffset;
                    float clearance = v.w * PushContact + Mathf.Min(d.HalfThickness, PushHalfThickness);
                    if (useSide == 0)
                    {
                        if (Mathf.Abs(off) > clearance) continue;
                        useSide = off >= 0f ? 1 : -1; // the side the hand arrived from
                    }

                    float depth = clearance - off * useSide;
                    if (depth <= 0f || depth > clearance + 0.5f * ws) continue;
                    float angle = Mathf.Atan2(depth, along) * Mathf.Rad2Deg;
                    if (angle > need) { need = angle; touched = d; side = useSide; contactAlong = Mathf.Max(along, 0.2f); }
                }
                if (touched != null) break;
            }

            Pushed[h] = touched;
            PushSide[h] = side;
            if (touched == null) return;

            // The hand's speed into the door becomes the door's swing, so a hard hit sends it flying.
            float before = CurrentAngle(touched);
            var away = -side * touched.Hinge.TransformDirection(Vector3.Cross(Vector3.up, touched.LeafDir));
            float strike = Mathf.Max(0f, Vector3.Dot(Palms[(Hand)h], away)) / contactAlong * Mathf.Rad2Deg * HitBoost;
            float swing = -side * Mathf.Min(strike, MaxSwingSpeed);
            bool sameWay = touched.Velocity * swing > 0f;
            touched.Velocity = sameWay && Mathf.Abs(touched.Velocity) > Mathf.Abs(swing) ? touched.Velocity : swing;
            touched.Angle = Mathf.Clamp(before - side * need + touched.Velocity * dt, -MaxAngle, MaxAngle);
            touched.Moving = true;
            if (!touched.OpenedByHand && !IsOpen(touched)) FirstOpen(touched, palm);
            touched.OpenedByHand = true;
            if (Time.unscaledTime >= touched.GameAnimUntil) Apply(touched);
            VRInput.Haptic(hand, 0.006f, 0.15f);
        }

        /// <summary>
        /// The nearest door leaf a moving sphere would hit. Open doors stand on the props' layer, which the axe's world
        /// check skips, so they are tested directly. (The game's Unity build has no all-hits sphere cast.)
        /// </summary>
        public static bool CastDoors(Vector3 from, Vector3 dir, float distance, float radius, out RaycastHit hit, bool includeShut = false)
        {
            hit = default;
            bool any = false;
            float best = float.MaxValue;
            var ray = new Ray(from, dir);
            foreach (var d in Doors)
            {
                try
                {
                    if (!Alive(d) || (!d.PassThrough && !includeShut)) continue;
                    float reach = d.Width + distance + radius;
                    if ((d.Hinge.position - from).sqrMagnitude > reach * reach) continue;
                    foreach (var c in d.Colliders)
                    {
                        if (c == null || !c.enabled || !c.gameObject.activeInHierarchy) continue;
                        if (!c.Raycast(ray, out var h, distance + radius) || h.distance >= best) continue;
                        best = h.distance;
                        h.distance = Mathf.Max(0f, h.distance - radius); // the sphere's surface meets it this much sooner
                        hit = h;
                        any = true;
                    }
                }
                catch { /* destroyed */ }
            }
            return any;
        }

        /// <summary>The door this collider belongs to, if any.</summary>
        public static bool IsDoorCollider(Collider c)
        {
            try { foreach (var d in Doors) if (Alive(d) && c.transform.IsChildOf(d.Hinge)) return true; }
            catch { /* destroyed */ }
            return false;
        }

        /// <summary>
        /// The axe hit a door: one that can swing is knocked away from the blow, a shut or locked one just stops it.
        /// </summary>
        public static void Strike(Collider c, Vector3 point, Vector3 velocity)
        {
            try
            {
                foreach (var d in Doors)
                {
                    if (!Alive(d) || !c.transform.IsChildOf(d.Hinge)) continue;
                    if (Held[0] == d || Held[1] == d || !CanPush(d)) return;
                    var p = d.Hinge.InverseTransformPoint(point);
                    var normal = Vector3.Cross(Vector3.up, d.LeafDir);
                    int side = Vector3.Dot(p, normal) - Vector3.Dot(d.LeafCentre, normal) >= 0f ? 1 : -1;
                    float along = Mathf.Max(Vector3.Dot(p, d.LeafDir), 0.2f * VRRig.WorldScale);
                    var away = -side * d.Hinge.TransformDirection(normal);
                    float strike = Mathf.Max(0f, Vector3.Dot(velocity, away)) / along * Mathf.Rad2Deg * HitBoost;
                    if (strike < 5f) return;
                    float swing = -side * Mathf.Min(strike, MaxSwingSpeed);
                    if (d.Velocity * swing <= 0f || Mathf.Abs(swing) > Mathf.Abs(d.Velocity)) d.Velocity = swing;
                    d.Moving = true;
                    d.OpenedByHand = true;
                    return;
                }
            }
            catch { /* destroyed */ }
        }

        private static Vector3 Up(Door d) => d.Hinge.parent != null ? d.Hinge.parent.up : Vector3.up;

        private static Vector3 ClosedDir(Door d) =>
            (d.Hinge.parent != null ? d.Hinge.parent.rotation : Quaternion.identity) * (d.Closed * d.LeafDir);

        private static void Apply(Door d)
        {
            if (Time.unscaledTime < d.StopTweensUntil) StopGameSwing(d);
            d.Hinge.localRotation = Quaternion.Euler(0, d.Angle, 0) * d.Closed;
        }

        private static void StopGameSwing(Door d)
        {
            try { ShortcutExtensions.DOKill(d.Hinge, false); } catch { /* no tween */ }
        }

        // ------------------------------------------------------------------ per frame

        public static void Update()
        {
            if (Doors.Count == 0 || VRRig.Mode != RigMode.Game) return;
            float dt = Time.unscaledDeltaTime;

            for (int h = 0; h < 2; h++) Palms.Track((Hand)h, dt);

            for (int h = 0; h < 2; h++)
            {
                var hand = (Hand)h;
                var state = VRInput.Get(hand);
                var door = Held[h];
                if (door != null)
                {
                    if (!Alive(door) || !state.Grip || !state.PoseValid) { LetGo(hand, door); continue; }
                    if (!door.Stuck) Drag(hand, door, dt);
                }
                else if (!VRUI.LaserActive && state.GripDown && state.PoseValid && Free(hand))
                {
                    var near = Nearest(hand);
                    if (near != null) TakeHold(hand, near);
                }
            }

            if (Time.unscaledTime >= _nextPushScan)
            {
                _nextPushScan = Time.unscaledTime + 0.25f;
                Pushable.Clear();
                foreach (var d in Doors)
                {
                    if (CanPush(d)) Pushable.Add(d);
                    UpdatePassThrough(d);
                }
            }
            for (int h = 0; h < 2; h++) UpdatePush((Hand)h, dt);
            UpdateEnemies(dt);

            foreach (var d in Doors)
                if (d.Moving && Held[0] != d && Held[1] != d && Pushed[0] != d && Pushed[1] != d && Alive(d)) Swing(d, dt);
        }

        // ------------------------------------------------------------------ enemies

        // Enemies walk through doors (a door the player swung shut must never trap or block them), and one they walk
        // into is pushed aside as a body would push it. Only a door standing open or ajar swings: opening a shut one is
        // the game's own business (its sounds, story triggers and the view through the doorway).
        private sealed class Enemy
        {
            public Ai.BaseAiController Ai;
            public CharacterController Body;
            public Vector3 Last;
            public bool Seen;
            public int DoorsIgnored = -1;
        }

        private static readonly List<Enemy> Enemies = new List<Enemy>();
        private static float _nextEnemyScan;
        private static int _doorsVersion;

        private static void UpdateEnemies(float dt)
        {
            if (Time.unscaledTime >= _nextEnemyScan)
            {
                _nextEnemyScan = Time.unscaledTime + 2f;
                Enemies.RemoveAll(e => { try { return e.Ai == null || e.Body == null; } catch { return true; } });
                try
                {
                    foreach (var ai in UnityEngine.Object.FindObjectsOfType<Ai.BaseAiController>())
                    {
                        var cc = ai.m_CharacterController;
                        if (cc == null || Enemies.Exists(e => e.Ai.Pointer == ai.Pointer)) continue;
                        Enemies.Add(new Enemy { Ai = ai, Body = cc });
                        VREnemyBodies.Add(cc); // things thrown at them hit them; they never hit back
                    }
                }
                catch { /* none */ }
                foreach (var e in Enemies)
                {
                    if (e.DoorsIgnored == _doorsVersion) continue;
                    foreach (var d in Doors)
                        foreach (var c in d.Colliders)
                            try { if (c != null) Physics.IgnoreCollision(e.Body, c, true); } catch { /* destroyed */ }
                    e.DoorsIgnored = _doorsVersion;
                }
            }
            if (Enemies.Count == 0 || dt <= 0f) return;

            foreach (var e in Enemies)
            {
                try
                {
                    bool alive = e.Ai != null && e.Body != null && e.Body.enabled && ((Component)e.Ai).gameObject.activeInHierarchy;
                    VREnemyBodies.Follow(e.Body, alive);
                    if (!alive) { e.Seen = false; continue; }
                    var b = e.Body.bounds;
                    var at = b.center;
                    var velocity = e.Seen ? (at - e.Last) / dt : Vector3.zero;
                    e.Last = at; e.Seen = true;
                    float radius = Mathf.Max(b.extents.x, b.extents.z);
                    foreach (var d in Pushable) PushByBody(d, at, b.min.y, b.max.y, radius, velocity, dt);
                }
                catch { /* gone */ }
            }
        }

        /// <summary>For tests: the enemies seen, and how many door colliders each one ignores.</summary>
        internal static string DebugEnemies()
        {
            _nextEnemyScan = 0f;
            UpdateEnemies(0f);
            var sb = new System.Text.StringBuilder($"{Enemies.Count} enemies, {Doors.Count} doors:");
            foreach (var e in Enemies)
            {
                int all = 0, ignored = 0;
                foreach (var d in Doors)
                    foreach (var c in d.Colliders)
                        try { if (c == null) continue; all++; if (Physics.GetIgnoreCollision(e.Body, c)) ignored++; } catch { }
                sb.Append($" [{((Component)e.Ai).name}: ignores {ignored}/{all}]");
            }
            return sb.ToString();
        }

        /// <summary>A body (an enemy's upright capsule) against a door leaf: the leaf swings out of its way.</summary>
        private static void PushByBody(Door d, Vector3 centre, float bottom, float top, float radius, Vector3 velocity, float dt)
        {
            if (!Alive(d) || Held[0] == d || Held[1] == d || Pushed[0] == d || Pushed[1] == d) return;
            float reach = d.Width + radius;
            var flat = centre - d.Hinge.position; flat.y = 0f;
            if (flat.sqrMagnitude > reach * reach) return;
            // The height of the leaf's middle, if the body spans it.
            var leafMid = d.Hinge.TransformPoint(Vector3.up * d.CentreY);
            if (leafMid.y < bottom - d.HalfHeight || leafMid.y > top + d.HalfHeight) return;
            var p = d.Hinge.InverseTransformPoint(new Vector3(centre.x, Mathf.Clamp(leafMid.y, bottom, top), centre.z));
            float along = Vector3.Dot(p, d.LeafDir);
            if (along < d.Width * 0.05f || along > d.Width + radius) return;
            var normal = Vector3.Cross(Vector3.up, d.LeafDir);
            float off = Vector3.Dot(p, normal) - Vector3.Dot(d.LeafCentre, normal);
            float clearance = radius + Mathf.Min(d.HalfThickness, PushHalfThickness);
            if (Mathf.Abs(off) >= clearance) return;
            int side = off >= 0f ? 1 : -1;
            float depth = clearance - Mathf.Abs(off);
            float need = Mathf.Atan2(depth, Mathf.Max(along, 0.2f * VRRig.WorldScale)) * Mathf.Rad2Deg;
            var away = -side * d.Hinge.TransformDirection(normal);
            float strike = Mathf.Max(0f, Vector3.Dot(velocity, away)) / Mathf.Max(along, 0.2f * VRRig.WorldScale) * Mathf.Rad2Deg;
            float swing = -side * Mathf.Min(strike, MaxSwingSpeed);
            if (d.Velocity * swing <= 0f || Mathf.Abs(swing) > Mathf.Abs(d.Velocity)) d.Velocity = swing;
            d.Angle = Mathf.Clamp(CurrentAngle(d) - side * need, -MaxAngle, MaxAngle);
            d.Moving = true;
            if (Time.unscaledTime >= d.GameAnimUntil) Apply(d);
        }

        /// <summary>Only a shut door is solid to the player, and it waits until nobody is standing in its way.</summary>
        private static void UpdatePassThrough(Door d)
        {
            if (!Alive(d)) return;
            // A held door only lets you through if it can really swing: a locked one rattles and stays solid.
            bool held = (Held[0] == d || Held[1] == d) && !d.Stuck;
            bool open = d.Moving || held || Mathf.Abs(CurrentAngle(d)) > ShutAngle;
            if (open == d.PassThrough || (!open && PlayerInDoorway(d))) return;

            d.PassThrough = open;
            foreach (var part in d.Solid)
            {
                try { if (part.Key != null) part.Key.layer = open ? VRRegularInteractables.PassThroughLayer : part.Value; }
                catch { /* destroyed */ }
            }
        }

        private static bool PlayerInDoorway(Door d)
        {
            var head = d.Hinge.InverseTransformPoint(VRRig.Head.position);
            float along = Mathf.Clamp(Vector3.Dot(head, d.LeafDir), 0f, d.Width);
            var nearest = d.LeafDir * along;
            head.y = nearest.y = 0f;
            return (head - nearest).sqrMagnitude < DoorwayMetres * DoorwayMetres * VRRig.WorldScale * VRRig.WorldScale;
        }

        private static bool Free(Hand hand) =>
            !VRValves.IsHolding(hand) && !VRHingedLids.IsHolding(hand) && !VRRegularInteractables.IsHolding(hand)
            && !VRItemDock.IsHolding(hand) && !VRLevers.IsHolding(hand) && !VRDarts.IsHolding(hand) && !VRSlides.IsHolding(hand) && !VRWeapon.BlocksHand(hand);

        private static Door Nearest(Hand hand)
        {
            var palm = VRHandPhysics.Palm(hand);
            float reach = ReachMetres * VRRig.WorldScale;
            Door best = null; float bestD = reach;
            foreach (var d in Doors)
            {
                try
                {
                    if (!Alive(d) || d.Sealed || !d.Hinge.gameObject.activeInHierarchy || Held[0] == d || Held[1] == d) continue;
                    var p = d.Hinge.InverseTransformPoint(palm);
                    float along = Vector3.Dot(p, d.LeafDir);
                    if (along < d.Width * 0.55f || along > d.Width + reach) continue; // the handle side of the door
                    if (Mathf.Abs(p.y - d.CentreY) > d.HalfHeight * 0.7f) continue;
                    float off = (p - d.LeafDir * along - Vector3.up * p.y - d.LeafCentre).magnitude - d.HalfThickness;
                    if (off < bestD) { bestD = off; best = d; }
                }
                catch { /* destroyed */ }
            }
            return best;
        }

        private static void TakeHold(Hand hand, Door d)
        {
            Held[(int)hand] = d;
            VRHands.SetHidden(hand, true);
            VRInput.Haptic(hand, 0.03f, 0.5f);

            var palm = VRHandPhysics.Palm(hand);
            d.Stuck = !Openable(d) || Time.unscaledTime < d.GameAnimUntil;
            if (d.Stuck)
            {
                if (Time.unscaledTime >= d.GameAnimUntil)
                {
                    bool locked = IsLocked(d);
                    Perform(d, palm); // the rattle, or whatever the game does here
                    if (locked) Rattle(d);
                }
                return;
            }

            var up = Up(d);
            if (IsOpen(d)) d.OpenedByHand = true;
            d.Angle = CurrentAngle(d);
            d.Velocity = 0;
            d.Moving = false;
            d.LastVector = Vector3.ProjectOnPlane(palm - d.Hinge.position, up);
        }

        private static void LetGo(Hand hand, Door d)
        {
            Held[(int)hand] = null;
            VRHands.SetHidden(hand, false);
            if (d != null && !d.Stuck) d.Moving = Mathf.Abs(d.Velocity) > 3f;
        }

        private static void Drag(Hand hand, Door d, float dt)
        {
            var palm = VRHandPhysics.Palm(hand);
            var up = Up(d);
            var v = Vector3.ProjectOnPlane(palm - d.Hinge.position, up);
            if (v.sqrMagnitude < 0.01f * VRRig.WorldScale * VRRig.WorldScale) return; // too close to the hinge to read

            float delta = Vector3.SignedAngle(d.LastVector, v, up);
            d.LastVector = v;
            float before = d.Angle;
            d.Angle = Mathf.Clamp(d.Angle + delta, -MaxAngle, MaxAngle);
            d.Velocity = dt > 1e-4f ? Mathf.Lerp(d.Velocity, (d.Angle - before) / dt, 0.4f) : 0f;

            if (!d.OpenedByHand && !IsOpen(d) && Mathf.Abs(d.Angle) >= StartAngle) FirstOpen(d, palm);
            if (Time.unscaledTime >= d.GameAnimUntil) Apply(d);
            if (Mathf.FloorToInt(before / 12f) != Mathf.FloorToInt(d.Angle / 12f)) VRInput.Haptic(hand, 0.008f, 0.2f);
        }

        /// <summary>Tells the game the door has opened: sounds, story triggers and the view through the doorway.</summary>
        private static void FirstOpen(Door d, Vector3 palm)
        {
            d.OpenedByHand = true;
            Perform(d, palm);
            if (d.Custom != null)
            {
                // The bathroom stalls: the game's sound and story run, but the door stays in the hand rather than
                // swinging open by itself.
                StopGameSwing(d);
                d.StopTweensUntil = Time.unscaledTime + 0.5f;
                return;
            }
            if (d.Base == null) { d.GameAnimUntil = Time.unscaledTime + 1.5f; return; } // this door type finishes its own swing

            try { ShortcutExtensions.DOKill(d.Hinge, false); } catch { /* no tween */ }
            try { if (d.Base.m_Portal != null) d.Base.m_Portal.open = true; } catch { /* no portal */ }
            try { d.Base.SendOpenOnComplete(); } catch (Exception e) { ModLog.Warning($"[VR] Door open: {e.Message}"); }
        }

        /// <summary>
        /// A locked door rattles on every grab. The game only plays it when it is not still holding on to the last one,
        /// which it sometimes never lets go of.
        /// </summary>
        private static void Rattle(Door d)
        {
            try
            {
                var a = d.Base != null ? d.Base.m_LockAudioObject : d.Custom != null ? d.Custom.m_LockAudioObject : d.Simple.m_LockAudioObject;
                if (a != null)
                {
                    AudioSource src = null;
                    try { src = a.AudioSource; } catch { /* returned to the pool */ }
                    if (src != null && src.isPlaying && src.clip != null && src.time < src.clip.length - 0.05f) return; // still rattling
                }
                var played = d.Base != null ? d.Base.PlayLockedAudio() : d.Custom != null ? d.Custom.PlayLockedAudio() : d.Simple.PlayLockedAudio();
                if (d.Base != null) d.Base.m_LockAudioObject = played;
                else if (d.Custom != null) d.Custom.m_LockAudioObject = played;
                else d.Simple.m_LockAudioObject = played;
            }
            catch (Exception e) { ModLog.Warning($"[VR] Door rattle: {e.Message}"); }
        }

        /// <summary>For tests: rattles the door this interaction belongs to, as a grab would, and says whether it is heard.</summary>
        /// <summary>For tests: opens this door as a hand pulling it past the latch would, and says its angle.</summary>
        public static float DebugFirstOpen(Interactable part, float angle)
        {
            foreach (var d in Doors)
            {
                if (d.Front == null || part == null || d.Front.Pointer != part.Pointer) continue;
                d.Angle = angle;
                FirstOpen(d, d.Hinge.position + d.Hinge.forward);
                if (Time.unscaledTime >= d.GameAnimUntil) Apply(d);
                return CurrentAngle(d);
            }
            return float.NaN;
        }

        public static float DebugAngle(Interactable part)
        {
            foreach (var d in Doors)
                if (d.Front != null && part != null && d.Front.Pointer == part.Pointer) return CurrentAngle(d);
            return float.NaN;
        }

        /// <summary>For tests: the first door the game runs (a BaseDoorController), as if opened by hand; its state.</summary>
        internal static BaseDoorController DebugHandOpenedDoor()
        {
            foreach (var d in Doors) if (d.Base != null && Alive(d)) { d.OpenedByHand = true; return d.Base; }
            return null;
        }

        internal static string DebugDoorState(BaseDoorController c)
        {
            foreach (var d in Doors)
                if (d.Base != null && d.Base.Pointer == c.Pointer) return $"opened by hand={d.OpenedByHand} sealed={d.Sealed} locked={IsLocked(d)} openable={Openable(d)} pushable={CanPush(d)}";
            return "not a VR door";
        }

        /// <summary>For tests: every door the mod handles within <paramref name="metres"/> of a point, and its state.</summary>
        internal static string DebugDoorsNear(Vector3 point, float metres)
        {
            var sb = new System.Text.StringBuilder();
            foreach (var d in Doors)
            {
                try
                {
                    if (!Alive(d)) continue;
                    float m = Vector3.Distance(d.Hinge.position, point) / VRRig.WorldScale;
                    if (m > metres) continue;
                    string kind = d.Base != null ? "base " + ((Component)d.Base).name : d.Simple != null ? "simple " + ((Component)d.Simple).name : "custom " + ((Component)d.Custom).name;
                    sb.Append($"\n  {kind} hinge {d.Hinge.name} {m:F1} m away: sealed={d.Sealed} locked={IsLocked(d)} open={IsOpen(d)} angle {CurrentAngle(d):F0} openable={Openable(d)} pushable={CanPush(d)} active={d.Hinge.gameObject.activeInHierarchy}");
                }
                catch { /* gone */ }
            }
            return sb.Length == 0 ? " none" : sb.ToString();
        }

        public static string DebugRattle(Interactable part)
        {
            foreach (var d in Doors)
            {
                if (d.Front == null || part == null || d.Front.Pointer != part.Pointer) continue;
                Rattle(d);
                var a = d.Base != null ? d.Base.m_LockAudioObject : d.Custom != null ? d.Custom.m_LockAudioObject : d.Simple.m_LockAudioObject;
                AudioSource src = null;
                try { src = a != null ? a.AudioSource : null; } catch { /* pooled */ }
                return $"locked={IsLocked(d)} sound={(a != null)} playing={(src != null && src.isPlaying)} clip={(src != null && src.clip != null ? src.clip.name : "-")}";
            }
            return "not a door here";
        }

        private static void Perform(Door d, Vector3 palm)
        {
            var side = d.Front;
            if (d.Back != null && (side == null || !side.Active || (d.Back.Active && d.Hinge.InverseTransformPoint(palm).z > 0))) side = d.Back;
            if (side == null) return;
            AllowInteract = true;
            try { side.Interact(); }
            catch (Exception e) { ModLog.Warning($"[VR] Door interact: {e.Message}"); }
            finally { AllowInteract = false; }
        }

        /// <summary>A released door keeps swinging, slows down and bounces softly off its limits.</summary>
        private static void Swing(Door d, float dt)
        {
            d.Velocity *= Mathf.Exp(-SwingDrag * dt);
            float before = d.Angle;
            d.Angle += d.Velocity * dt;
            if (before != 0f && before * d.Angle <= 0f)
            {
                // Swung shut: it meets the frame instead of passing through it.
                d.Angle = 0f;
                d.Velocity = -d.Velocity * FrameBounce;
            }
            if (Mathf.Abs(d.Angle) >= MaxAngle)
            {
                d.Angle = Mathf.Sign(d.Angle) * MaxAngle;
                d.Velocity = -d.Velocity * 0.25f;
            }
            if (Mathf.Abs(d.Velocity) < 3f) { d.Velocity = 0; d.Moving = false; }
            Apply(d);
        }
    }
}
