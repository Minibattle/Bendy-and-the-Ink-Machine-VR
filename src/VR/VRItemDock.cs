using System;
using System.Collections;
using System.Collections.Generic;
using UnityEngine;

namespace BendyVR.VR
{
    /// <summary>
    /// Items held in the inventory float in front of you whenever you are near something they work on. Grip one and
    /// push it into place to run the game's own "use item" action. Let go and it drifts back; throw it and it flies:
    /// into its place if it gets there, otherwise it reappears in front of you a moment later. Trigger does nothing on these targets.
    /// </summary>
    internal static class VRItemDock
    {
        private const float NearUnits = 15f;
        private const float GrabMetres = 0.16f;
        private const float GlowMetres = 0.8f;
        private const float FloatSizeMetres = 0.26f;
        private const float ThrowSpeedMetres = 1.0f;
        private const float ReturnSeconds = 1.5f;
        private const float PlaceMetres = 0.6f;   // letting a carried item go this close to its slot puts it in
        private const float CatchMetres = 0.45f;  // a thrown item passing this close to its slot goes in

        private sealed class Target
        {
            public Interactable Interactable;
            public Transform Point;
            public bool Filled, Glowing;
        }

        /// <summary>One kind of item and the places it can go.</summary>
        private sealed class Group
        {
            public Mesh Mesh;
            public Material[] Materials;
            public int Slice = -1;          // static-batched props draw one slice of a combined mesh
            public Material SliceMaterial;
            public Vector3 SourcePos;
            public Quaternion SourceRot;
            public Vector3 Scale;
            public float Size;
            public string Key;
            public bool DeliverAll;         // several items into one place; the game acts on the last one
            public int Carried;
            public readonly List<Interactable> Pickups = new List<Interactable>();
            public float InsertMetres;
            public bool TurnAfterPlace;     // put in place, it becomes a wheel to turn; the turn does the game's part
            public bool TriggerToo;         // the trigger still puts it in (chapter 5's pipes: some sockets are high up)
            public Func<int> Count;
            public Action<Target> AfterInsert;
            public readonly List<Target> Targets = new List<Target>();
        }

        private sealed class Floater
        {
            public Group Group;
            public Transform T;
            public int Hand = -1;
            public float Scale;
            public Vector3 Velocity, LastPos;
            public Vector3 Local;      // where it floats, relative to the player, so walking never moves it
            public bool LocalValid;
            public float Thrown; // seconds until it returns
            public int ThrownBy = -1;
        }

        private sealed class Settling
        {
            public Transform Item;
            public Vector3 Pos;
            public Quaternion Rot;
            public float Until;
        }

        private static readonly List<Group> Groups = new List<Group>();
        private static readonly HashSet<IntPtr> TargetIds = new HashSet<IntPtr>();
        private static readonly List<Floater> Floaters = new List<Floater>();
        private static readonly Floater[] Held = new Floater[2];
        private static readonly List<Settling> Settle = new List<Settling>();
        private static readonly HashSet<IntPtr> Seated = new HashSet<IntPtr>();
        private static float _nextCheck;

        public static bool AllowInteract { get; private set; }
        public static bool AllowGlow { get; private set; }

        public static bool IsTarget(Interactable i) => i != null && TargetIds.Contains(i.Pointer);

        /// <summary>
        /// True only while you really have an item for this target. Otherwise the target keeps working with trigger,
        /// so a save made while carrying something, or an item that could not be set up, can never block the game.
        /// </summary>
        public static bool IsSlot(Interactable i)
        {
            if (!IsTarget(i)) return false;
            foreach (var g in Groups)
            {
                if (g.Count() <= 0) continue;
                foreach (var t in g.Targets)
                    if (!t.Filled && t.Interactable.Pointer == i.Pointer) return true;
            }
            return false;
        }
        public static bool IsHolding(Hand hand) => Held[(int)hand] != null;

        /// <summary>A slot that the trigger may fill too: the game's own way still works on it.</summary>
        public static bool TriggerWorks(Interactable i)
        {
            if (!IsTarget(i)) return false;
            foreach (var g in Groups)
            {
                if (!g.TriggerToo) continue;
                foreach (var t in g.Targets) if (t.Interactable != null && t.Interactable.Pointer == i.Pointer) return true;
            }
            return false;
        }

        /// <summary>Slots filled by the game itself (by the trigger): what was carried for them is used up.</summary>
        private static void CheckFilledByGame()
        {
            foreach (var g in Groups)
            {
                if (!g.TriggerToo || g.Carried <= 0) continue;
                foreach (var t in g.Targets)
                {
                    if (t.Filled || !Gone(t.Interactable)) continue;
                    t.Filled = true;
                    g.Carried = Math.Max(0, g.Carried - 1);
                    if (g.Carried == 0)
                        for (int i = Floaters.Count - 1; i >= 0; i--) if (Floaters[i].Group == g) Remove(Floaters[i]);
                }
            }
        }

        /// <summary>Has an item been put into this target?</summary>
        public static bool WasPlaced(Interactable target)
        {
            if (target == null) return false;
            foreach (var g in Groups)
                foreach (var t in g.Targets)
                    if (t.Filled && t.Interactable != null && t.Interactable.Pointer == target.Pointer) return true;
            return false;
        }

        // ------------------------------------------------------------------ what can be docked where

        /// <summary>The Chapter 1 generator: any collected battery fits either slot.</summary>
        public static void Bind(CH1InkMachineRevealController reveal)
        {
            try
            {
                var group = new Group { InsertMetres = 0.3f };
                foreach (var b in reveal.m_Batteries)
                    if (b != null && Capture(((Component)b).transform, group)) break;
                if (group.Mesh == null) return;

                foreach (var s in reveal.m_BatterySlots)
                    if (s != null && s.Slot != null)
                        AddTarget(group, s.Slot, s.EndPos != null ? s.EndPos : ((Component)s.Slot).transform);

                group.Count = () => reveal.m_CollectedBatteries != null ? reveal.m_CollectedBatteries.Count : 0;
                group.AfterInsert = target => SeatBattery(reveal, target);
                Groups.Add(group);
            }
            catch (Exception e) { ModLog.Warning($"[VR] Generator dock: {e.Message}"); }
        }

        /// <summary>One item that is picked up in one place and used in another.</summary>
        public static void AddPair(Interactable pickup, Interactable target, Transform point = null, bool turnAfterPlace = false, bool triggerToo = false)
        {
            try
            {
                if (pickup == null || target == null) return;
                var group = new Group { InsertMetres = 0.5f, TurnAfterPlace = turnAfterPlace, TriggerToo = triggerToo };
                if (!Capture(((Component)pickup).transform, group)) return; // stays a normal trigger interaction
                AddTarget(group, target, point != null ? point : ((Component)target).transform);
                group.Pickups.Add(pickup);
                group.Count = () => group.Carried; // anything else leaves the target on plain trigger
                Groups.Add(group);
                var item = ((Component)pickup).transform;
                VRRegularInteractables.Register(pickup, RegularKind.Collectible, () =>
                {
                    group.Carried++;
                    PlaceIfAtTarget(group, item); // let go right where it belongs: it goes straight in
                });
            }
            catch (Exception e) { ModLog.Warning($"[VR] Item dock: {e.Message}"); }
        }

        /// <summary>
        /// An item the game gives you without one to pick up (chapter 5's end reel): it floats in front of you by the
        /// place it goes while <paramref name="carried"/> says you have it, and is pushed in by hand.
        /// </summary>
        public static void AddCarried(Transform look, Interactable target, Transform point, Func<bool> carried)
        {
            try
            {
                if (look == null || target == null || Groups.Exists(g => g.Targets.Exists(t => t.Interactable != null && t.Interactable.Pointer == target.Pointer))) return;
                var group = new Group { InsertMetres = 0.5f };
                if (!Capture(look, group)) return; // stays on the trigger
                AddTarget(group, target, point);
                group.Count = () => carried() ? 1 : 0;
                Groups.Add(group);
            }
            catch (Exception e) { ModLog.Warning($"[VR] Carried item: {e.Message}"); }
        }

        /// <summary>
        /// An item let go at the place it is meant for goes straight in, as if it had been carried there from the
        /// inventory: letting the sewer wheel go at its pipe mounts it, ready to turn.
        /// </summary>
        private static void PlaceIfAtTarget(Group group, Transform item)
        {
            try
            {
                if (item == null || group.Carried <= 0) return;
                float reach = PlaceMetres * VRRig.WorldScale;
                var let = VRRegularInteractables.LastCollectedAt;
                Target nearest = null; float best = float.MaxValue;
                foreach (var t in group.Targets)
                {
                    if (t.Filled || t.Point == null) continue;
                    // Measured to the slot's own shape when it has one, so a big pipe fitting is easy to hit.
                    var col = ((Component)t.Interactable).GetComponentInChildren<Collider>();
                    // A switched-off shape answers any point with itself (chapter 5's pipe sockets until a pipe is carried).
                    var at = col != null && col.enabled && col.gameObject.activeInHierarchy ? col.ClosestPoint(let) : t.Point.position;
                    float d = Vector3.Distance(at, let);
                    if (d < best) { best = d; nearest = t; }
                }
                if (nearest == null) return;
                if (best > reach)
                {
                    return;
                }
                if (!nearest.Interactable.Active)
                {
                    // The game would ignore it (the sewer pipe only takes the wheel once you have seen it empty):
                    // keep it rather than lose it.
                    return;
                }
                group.Carried--;
                if (!group.DeliverAll) nearest.Filled = true;
                if (group.TurnAfterPlace) { Mount(nearest, group); return; }
                AllowInteract = true;
                try
                {
                    nearest.Interactable.Interact();
                    group.AfterInsert?.Invoke(nearest);
                }
                finally { AllowInteract = false; }
            }
            catch (Exception e) { ModLog.Warning($"[VR] Placing item failed: {e.Message}"); }
        }

        private static bool Gone(Interactable i)
        {
            try { return i == null || !((Component)i).gameObject.activeInHierarchy; } catch { return true; }
        }

        /// <summary>Chapter 3's collection tasks: everything gathered goes into the dropbox at the weapon station.</summary>
        public static void AddDelivery(string key, Interactable pickup)
        {
            try
            {
                if (pickup == null) return;
                if (key == "gears") Backfaces.Add(((Component)pickup).transform); // modelled with no back
                var group = Groups.Find(g => g.Key == key);
                if (group == null)
                {
                    CH3Dropbox box = null;
                    foreach (var b in Resources.FindObjectsOfTypeAll<CH3Dropbox>())
                        if (((Component)b).gameObject.scene.IsValid()) { box = b; break; }
                    if (box == null) return;

                    group = new Group { Key = key, DeliverAll = true, InsertMetres = 0.5f };
                    if (!Capture(((Component)pickup).transform, group))
                    {
                        // Its look could not be copied: it is still picked up by hand, and the dropbox stays on a tap.
                        VRRegularInteractables.Register(pickup, RegularKind.Collectible);
                        return;
                    }
                    AddTarget(group, box, ((Component)box).transform);
                    var made = group;
                    group.Count = () => made.Carried;
                    Groups.Add(group);
                }
                var owner = group;
                group.Pickups.Add(pickup);
                VRRegularInteractables.Register(pickup, RegularKind.Collectible, () => owner.Carried++);
                if (key == "ink") VRRegularInteractables.CollectOnGrab(pickup); // ink blobs: into the inventory once let go
            }
            catch (Exception e) { ModLog.Warning($"[VR] Delivery item: {e.Message}"); }
        }

        /// <summary>For tests: carrying one of this group's items.</summary>
        public static bool DebugCarry(string key)
        {
            var g = Groups.Find(x => x.Key == key);
            if (g == null) return false;
            g.Carried = 1;
            return true;
        }

        /// <summary>For tests: puts the carried items of a group into its first target one by one, as hands would.</summary>
        public static string DebugDeliverOneByOne(string key, Func<bool> done)
        {
            var g = Groups.Find(x => x.Key == key);
            if (g == null || g.Targets.Count == 0) return "no group";
            var sb = new System.Text.StringBuilder();
            int n = g.Carried;
            for (int i = 0; i < n; i++)
            {
                var f = new Floater { Group = g, T = new GameObject("TestItem").transform };
                Insert(f, g.Targets[0], Hand.Right);
                sb.Append($"[after {i + 1}: carried {g.Carried}, filled={done()}] ");
            }
            return sb.ToString();
        }

        /// <summary>For tests: one of this group's items thrown from beside its first open target (aimed to land in it, or
        /// off to the side), flown as a throw is; true if it went in.</summary>
        public static IEnumerator DebugThrow(int index, Vector3 offset, float sideMiss, Action<string> report)
        {
            var g = index < Groups.Count ? Groups[index] : null;
            string key = g != null ? (g.Key ?? $"group {index}") : $"group {index}";
            Target target = g != null ? g.Targets.Find(x => !x.Filled && x.Interactable != null) : null;
            try { if (target != null && !target.Interactable.Active) target.Interactable.SetActive(true); } catch { } // as the game opens it once its items are found
            if (g == null || target == null) { report($"{key}: no open target"); yield break; }
            g.Carried = Math.Max(g.Carried, 1);
            float ws = VRRig.WorldScale;
            var aim = target.Point.position + new Vector3(sideMiss, 0f, 0f) * ws;
            var from = target.Point.position + offset * ws;
            const float flight = 0.6f;
            var v = (aim - from) / flight + Vector3.up * (0.5f * 9.81f * ws * flight);
            var f = new Floater { Group = g, T = new GameObject("BendyVR_TestThrow").transform, Thrown = ReturnSeconds, ThrownBy = 0, Velocity = v };
            f.T.position = from;
            Floaters.Add(f);
            bool wasFilled = target.Filled;
            float closest = float.MaxValue;
            for (float t = 0f; t < ReturnSeconds + 0.2f && Floaters.Contains(f); t += Time.unscaledDeltaTime)
            {
                closest = Mathf.Min(closest, Distance(g, target, f.T.position));
                UpdateThrown(f, 0, Time.unscaledDeltaTime, ws);
                yield return null;
            }
            bool went = !Floaters.Contains(f);
            if (!went) Remove(f);
            report($"{key} ({(target.Interactable != null ? ((Component)target.Interactable).name : "-")}): thrown from {(from - target.Point.position).magnitude / ws:F2} m{(sideMiss != 0f ? $", aimed {sideMiss:F1} m aside" : "")}: closest {closest / ws:F2} m; went in={went} target filled {wasFilled}->{target.Filled} carried now {g.Carried}");
        }

        public static string DebugGroups()
        {
            var sb = new System.Text.StringBuilder();
            foreach (var g in Groups) sb.Append($"[{g.Key ?? "-"} carried {g.Carried} targets {g.Targets.Count}] ");
            return sb.ToString();
        }

        /// <summary>The dropbox took everything gathered: nothing is carried for it any more.</summary>
        public static void DeliveredAll()
        {
            foreach (var g in Groups)
            {
                if (!g.DeliverAll) continue;
                g.Carried = 0;
                for (int i = Floaters.Count - 1; i >= 0; i--) if (Floaters[i].Group == g) Remove(Floaters[i]);
            }
        }

        /// <summary>A Chapter 3 task restarted: what you gathered is back out in the world.</summary>
        public static void ResetDeliveries()
        {
            foreach (var g in Groups)
            {
                if (!g.DeliverAll) continue;
                g.Carried = 0;
                for (int i = Floaters.Count - 1; i >= 0; i--) if (Floaters[i].Group == g) Remove(Floaters[i]);
                var owner = g;
                foreach (var p in g.Pickups)
                    if (!Gone(p)) VRRegularInteractables.Register(p, RegularKind.Collectible, () => owner.Carried++);
            }
        }

        /// <summary>Thick ink: carried to the tray of the nearest ink maker.</summary>
        public static void AddHoldable(Holdable holdable)
        {
            try
            {
                var group = new Group { Key = "holdable", InsertMetres = 0.5f };
                if (!Capture(((Component)holdable).transform, group)) return;
                foreach (var i in Resources.FindObjectsOfTypeAll<Interactable>())
                    if (i.name == "InkTray" && ((Component)i).gameObject.scene.IsValid()) AddTarget(group, i, ((Component)i).transform);
                if (group.Targets.Count == 0) return;

                // A fresh one replaces any left over from before a death.
                var old = Groups.Find(g => g.Key == "holdable");
                if (old != null)
                {
                    for (int i = Floaters.Count - 1; i >= 0; i--) if (Floaters[i].Group == old) Remove(Floaters[i]);
                    Groups.Remove(old);
                }
                group.Count = () => group.Carried;
                Groups.Add(group);
                VRRegularInteractables.Register(holdable, RegularKind.Collectible, () => { group.Carried = 1; HideHeldModel(holdable); });
                VRRegularInteractables.CollectOnGrab(holdable); // ink blobs: into the inventory once let go
            }
            catch (Exception e) { ModLog.Warning($"[VR] Holdable: {e.Message}"); }
        }

        private const int HiddenLayer = 30; // seen only by the tape card's camera, far from the level
        private static readonly List<Holdable> HeldModels = new List<Holdable>();
        private static readonly Dictionary<IntPtr, Renderer[]> HeldModelParts = new Dictionary<IntPtr, Renderer[]>();

        /// <summary>While ink is carried the game keeps showing its in-hand model, which rode on the hand: kept hidden.</summary>
        private static void KeepHeldModelsHidden()
        {
            // Only while ink is being carried; one out in the world (on an enemy, or dropped) stays visible.
            var carried = Groups.Find(g => g.Key == "holdable");
            if (carried == null || carried.Carried <= 0) { HeldModels.Clear(); HeldModelParts.Clear(); return; }
            for (int i = HeldModels.Count - 1; i >= 0; i--)
            {
                try
                {
                    var h = HeldModels[i];
                    if (h == null || h.m_HoldModel == null) { HeldModels.RemoveAt(i); continue; }
                    if (!HeldModelParts.TryGetValue(h.Pointer, out var parts))
                        HeldModelParts[h.Pointer] = parts = h.m_HoldModel.GetComponentsInChildren<Renderer>(true);
                    foreach (var r in parts)
                        if (r != null && (r.enabled || r.gameObject.layer != HiddenLayer)) { r.enabled = false; r.gameObject.layer = HiddenLayer; }
                }
                catch { HeldModels.RemoveAt(i); }
            }
        }

        /// <summary>The game shows carried ink stuck to the camera; here it floats in front of you instead.</summary>
        public static void HideHeldModel(Holdable holdable)
        {
            try
            {
                if (!HeldModels.Exists(x => x.Pointer == holdable.Pointer)) HeldModels.Add(holdable);
                if (holdable.m_HoldModel == null) return;
                // The game switches the model back on while you carry it, and it rode on the hand: on the tape card's
                // layer it is never drawn in the eyes, whatever the game does with it.
                foreach (var t in holdable.m_HoldModel.GetComponentsInChildren<Transform>(true)) t.gameObject.layer = HiddenLayer;
                foreach (var r in holdable.m_HoldModel.GetComponentsInChildren<Renderer>(true)) r.enabled = false;
            }
            catch { /* cosmetic */ }
        }

        /// <summary>The Chapter 1 pedestals: each collected item belongs on its own pedestal.</summary>
        public static void AddPedestal(CH1Pedestal pedestal)
        {
            try
            {
                if (pedestal.m_Collectable == null || pedestal.m_Pedestal == null) return;
                var group = new Group { InsertMetres = 0.5f };
                if (!Capture(((Component)pedestal.m_Collectable).transform, group)) return;
                AddTarget(group, pedestal.m_Pedestal, pedestal.m_Collected != null ? pedestal.m_Collected.transform : ((Component)pedestal.m_Pedestal).transform);
                group.Count = () => pedestal.isCollected && !pedestal.isComplete ? 1 : 0;
                Groups.Add(group);
            }
            catch (Exception e) { ModLog.Warning($"[VR] Pedestal dock: {e.Message}"); }
        }

        private static void AddTarget(Group g, Interactable i, Transform point)
        {
            g.Targets.Add(new Target { Interactable = i, Point = point });
            TargetIds.Add(i.Pointer);
        }

        /// <summary>Keeps the item's look, since the game may destroy the original once it is collected.</summary>
        private static bool Capture(Transform item, Group g)
        {
            var r = item.GetComponentInChildren<MeshRenderer>(true);
            var mf = r != null ? r.GetComponent<MeshFilter>() : null;
            if (mf == null || mf.sharedMesh == null) return false;
            g.Mesh = mf.sharedMesh;
            if (r.isPartOfStaticBatch)
            {
                // Batched props live inside one huge world-space mesh: keep just this prop's slice of it.
                g.Slice = VRRegularInteractables.FindSlice(r, g.Mesh);
                if (g.Slice < 0) return false;
                g.SliceMaterial = r.sharedMaterial;
                g.SourcePos = item.position;
                g.SourceRot = item.rotation;
                g.Scale = Vector3.one;
                var b = r.bounds.size;
                g.Size = Mathf.Max(0.01f, Mathf.Max(b.x, Mathf.Max(b.y, b.z)));
                return true;
            }
            g.Materials = r.sharedMaterials;
            g.Scale = r.transform.lossyScale;
            var s = Vector3.Scale(g.Mesh.bounds.size, g.Scale);
            g.Size = Mathf.Max(0.01f, Mathf.Max(s.x, Mathf.Max(s.y, s.z)));
            return true;
        }

        /// <summary>
        /// The game drops the real battery into the slot; make sure it arrives square and in place, and is drawn.
        /// The one it drops is the one nearest the slot: taking the first one switched on picked a battery still lying
        /// out in the level whenever they were collected in another order, and that one was moved in instead.
        /// </summary>
        private static void SeatBattery(CH1InkMachineRevealController reveal, Target target)
        {
            var slot = ((Component)target.Interactable).transform;
            var at = target.Point.position;
            Transform best = null; float bestD = float.MaxValue;
            foreach (var b in reveal.m_Batteries)
            {
                if (b == null) continue;
                var t = ((Component)b).transform;
                if (!t.gameObject.activeInHierarchy || Seated.Contains(t.Pointer)) continue;
                float d = (t.position - at).sqrMagnitude;
                if (d < bestD) { bestD = d; best = t; }
            }
            if (best == null) { ModLog.Msg("[VR] Battery in: no battery of the game's to seat."); return; }
            Seated.Add(best.Pointer);
            VRRegularInteractables.ShowAgain(best);
            best.rotation = slot.rotation;
            Settle.Add(new Settling { Item = best, Pos = at, Rot = slot.rotation, Until = Time.unscaledTime + 1.5f });
        }

        /// <summary>For tests: puts one carried generator battery into the given slot as a hand would.</summary>
        internal static string DebugInsertBattery(int slotIndex)
        {
            foreach (var g in Groups)
            {
                if (g.AfterInsert == null || g.DeliverAll || slotIndex >= g.Targets.Count || g.Key != null) continue;
                var t = g.Targets[slotIndex];
                if (t.Filled) return "filled already";
                t.Filled = true;
                AllowInteract = true;
                try { t.Interactable.Interact(); g.AfterInsert(t); }
                catch (Exception e) { return "failed " + e.Message; }
                finally { AllowInteract = false; }
                return "inserted";
            }
            return "no generator";
        }

        public static void OnSceneUnloaded()
        {
            for (int g = Groups.Count - 1; g >= 0; g--)
            {
                bool alive;
                try { alive = Groups[g].Targets.Count > 0 && Groups[g].Targets[0].Interactable != null && Groups[g].Targets[0].Point != null; }
                catch { alive = false; }
                if (alive) continue;
                for (int i = Floaters.Count - 1; i >= 0; i--)
                    if (Floaters[i].Group == Groups[g]) Remove(Floaters[i]);
                Groups.RemoveAt(g);
            }
            TargetIds.Clear();
            foreach (var g in Groups) foreach (var t in g.Targets) TargetIds.Add(t.Interactable.Pointer);
            Settle.Clear();
        }

        private static void Remove(Floater f)
        {
            if (f.Hand >= 0) { Held[f.Hand] = null; VRHands.SetHidden((Hand)f.Hand, false); }
            Floaters.Remove(f);
            try { if (f.T != null) UnityEngine.Object.Destroy(f.T.gameObject); } catch { /* gone */ }
        }

        // ------------------------------------------------------------------ per frame

        public static void Update()
        {
            UpdateSettling();
            if (Groups.Count == 0 || VRRig.Mode != RigMode.Game) return;
            if (HeldModels.Count > 0) KeepHeldModelsHidden(); // every frame: the game shows it again as it pleases

            if (Time.unscaledTime >= _nextCheck)
            {
                _nextCheck = Time.unscaledTime + 0.25f;
                foreach (var g in Groups) Reconcile(g);
                CheckFilledByGame();
            }

            float ws = VRRig.WorldScale, dt = Time.unscaledDeltaTime;
            bool input = !VRUI.LaserActive;
            for (int i = Floaters.Count - 1; i >= 0; i--)
            {
                if (i >= Floaters.Count) continue;
                var f = Floaters[i];
                if (f.Hand >= 0) { UpdateHeld(f, dt, ws, input); continue; }
                if (f.Thrown > 0f) { UpdateThrown(f, i, dt, ws); if (!Floaters.Contains(f)) continue; } // thrown into its place
                else UpdateFloating(f, i, dt, ws);
                if (input) TryGrab(f, ws);
            }
        }

        private static void UpdateSettling()
        {
            for (int i = Settle.Count - 1; i >= 0; i--)
            {
                if (Time.unscaledTime < Settle[i].Until) continue;
                try { Settle[i].Item.SetPositionAndRotation(Settle[i].Pos, Settle[i].Rot); } catch { /* gone */ }
                Settle.RemoveAt(i);
            }
        }

        private static bool Open(Target t) => !t.Filled && t.Interactable != null && t.Interactable.Active;

        /// <summary>Matches the floating items to what the game says you are carrying.</summary>
        private static void Reconcile(Group g)
        {
            var head = VRRig.Head.position;
            bool wanted = false;
            foreach (var t in g.Targets)
            {
                if (!Open(t)) continue;
                if (Near(t.Point.position, head)) { wanted = true; break; }
            }

            int want = wanted ? g.Count() : 0, have = 0;
            foreach (var f in Floaters) if (f.Group == g) have++;
            for (; have < want; have++) Floaters.Add(Spawn(g));
            for (int i = Floaters.Count - 1; i >= 0 && have > want; i--)
            {
                if (Floaters[i].Group != g || Floaters[i].Hand >= 0) continue;
                Remove(Floaters[i]);
                have--;
            }
        }

        private const float NearHeightUnits = 7f;   // about two metres up or down: the same floor
        private const float SeenUnits = 5f;         // closer than this it counts even round a corner

        /// <summary>
        /// Close enough for its items to come out: near it on the same floor, and not on the other side of a wall.
        /// Height used to be ignored, so the inventory showed on the floors above and below a dropbox.
        /// </summary>
        private static bool Near(Vector3 point, Vector3 head)
        {
            var d = point - head;
            if (Mathf.Abs(d.y) > NearHeightUnits) return false;
            float flat = new Vector2(d.x, d.z).sqrMagnitude;
            if (flat > NearUnits * NearUnits) return false;
            if (flat < SeenUnits * SeenUnits) return true;
            // Farther off: only if nothing solid stands between (the slot itself, and what it sits on, aside).
            return !Physics.Linecast(head, point, out var hit, VRHandPhysics.WorldMask, QueryTriggerInteraction.Ignore)
                   || (hit.point - point).sqrMagnitude < 2f * 2f;
        }

        internal static bool DebugNear(Vector3 point, Vector3 head) => Near(point, head);

        private static float FloatScale(Group g) => Mathf.Min(1f, FloatSizeMetres * VRRig.WorldScale / g.Size);

        private static Floater Spawn(Group g)
        {
            var go = MakeVisual(g);
            go.transform.position = Home(Floaters.Count, Floaters.Count + 1);
            go.transform.localScale = g.Scale * FloatScale(g);
            return new Floater { Group = g, T = go.transform, Scale = FloatScale(g), LastPos = go.transform.position };
        }

        /// <summary>The item's look, on its own: what floats in front of you, or sits where it was fitted.</summary>
        private static GameObject MakeVisual(Group g)
        {
            var go = new GameObject("BendyVR_FloatingItem");
            if (g.Slice >= 0)
            {
                var child = new GameObject("Visual");
                child.transform.SetParent(go.transform, false);
                var inverse = Quaternion.Inverse(g.SourceRot);
                child.transform.localRotation = inverse;
                child.transform.localPosition = inverse * -g.SourcePos;
                child.AddComponent<MeshFilter>().sharedMesh = g.Mesh;
                var cr = child.AddComponent<MeshRenderer>();
                var one = new Il2CppInterop.Runtime.InteropTypes.Arrays.Il2CppReferenceArray<Material>(1);
                one[0] = g.SliceMaterial;
                cr.sharedMaterials = one;
                // Only its own piece of the level's combined mesh, not every piece before it drawn invisibly.
                if (!VRRegularInteractables.DrawOnlyPieces(cr, g.Slice, 1, child.transform))
                    cr.sharedMaterials = VRRegularInteractables.SliceMaterials(g.Slice, g.SliceMaterial);
            }
            else
            {
                go.AddComponent<MeshFilter>().sharedMesh = g.Mesh;
                go.AddComponent<MeshRenderer>().sharedMaterials = g.Materials;
                if (g.Key == "gears") Backfaces.Add(go.transform);
            }
            return go;
        }

        private static Vector3 Home(int index, int count)
        {
            var head = VRRig.Head;
            float ws = VRRig.WorldScale;
            var fwd = head.forward; fwd.y = 0;
            if (fwd.sqrMagnitude < 1e-4f) fwd = Vector3.forward;
            fwd.Normalize();
            var right = new Vector3(fwd.z, 0, -fwd.x);
            float side = (index - (count - 1) * 0.5f) * 0.34f;
            return head.position + (fwd * 0.5f + right * side - Vector3.up * 0.32f) * ws;
        }

        private static void UpdateFloating(Floater f, int index, float dt, float ws)
        {
            float k = 1f - Mathf.Exp(-8f * dt);
            var origin = VRRig.Origin;
            if (!f.LocalValid) { f.Local = origin.InverseTransformPoint(f.T.position); f.LocalValid = true; }
            f.Local = Vector3.Lerp(f.Local, origin.InverseTransformPoint(Home(index, Floaters.Count)), k);
            f.T.position = origin.TransformPoint(f.Local);
            f.T.Rotate(Vector3.up, 35f * dt, Space.World);
            f.Scale = Mathf.Lerp(f.Scale, FloatScale(f.Group), k);
            f.T.localScale = f.Group.Scale * f.Scale;
        }

        private static void UpdateThrown(Floater f, int index, float dt, float ws)
        {
            f.Thrown -= dt;
            if (f.Thrown <= 0f)
            {
                f.Thrown = 0f;
                f.Velocity = Vector3.zero;
                f.T.position = Home(index, Floaters.Count); // back in front of you
                f.LocalValid = false;
                return;
            }
            f.Velocity += Vector3.down * (9.81f * ws * dt);
            var from = f.T.position;
            var wanted = from + f.Velocity * dt;
            var pos = VRHandPhysics.SweepPoint(from, wanted, 0.05f * ws);
            if ((pos - wanted).sqrMagnitude > 1e-6f) f.Velocity *= 0.35f; // hit something
            f.T.position = pos;
            // Thrown into its place: in it goes, as if pushed in by hand. The whole stretch it flew this frame counts,
            // so a fast throw never skips over the slot.
            var into = ThrownInto(f.Group, from, pos, ws);
            if (into != null) Insert(f, into, f.ThrownBy >= 0 ? (Hand)f.ThrownBy : Hand.Right);
        }

        private static Target ThrownInto(Group g, Vector3 from, Vector3 to, float ws)
        {
            float reach = Mathf.Max(g.InsertMetres, CatchMetres) * ws;
            Target best = null; float bestD = reach;
            foreach (var t in g.Targets)
            {
                if (!Open(t)) continue;
                float d = float.MaxValue;
                for (int i = 0; i <= 4; i++) d = Mathf.Min(d, Distance(g, t, Vector3.Lerp(from, to, i / 4f)));
                if (d < bestD) { bestD = d; best = t; }
            }
            return best;
        }

        private static bool Free(Hand hand) =>
            !VRValves.IsHolding(hand) && !VRRegularInteractables.IsHolding(hand) && !VRHingedLids.IsHolding(hand)
            && !VRLevers.IsHolding(hand) && !VRDoors.IsHolding(hand) && !VRDarts.IsHolding(hand) && !VRSlides.IsHolding(hand) && !IsHolding(hand) && !VRWeapon.BlocksHand(hand);

        private static bool InReach(Hand hand, Floater f, float ws) =>
            Vector3.Distance(VRHandPhysics.Palm(hand), f.T.position) <= GrabMetres * ws + f.Group.Size * f.Scale * 0.5f;

        private static void TryGrab(Floater f, float ws)
        {
            for (int h = 0; h < 2; h++)
            {
                var hand = (Hand)h;
                var s = VRInput.Get(hand);
                if (!s.GripDown || !s.PoseValid || !Free(hand) || !InReach(hand, f, ws)) continue;
                Take(f, hand);
                return;
            }
        }

        private static void Take(Floater f, Hand hand)
        {
            if (f.Hand >= 0) { Held[f.Hand] = null; VRHands.SetHidden((Hand)f.Hand, false); }
            f.Hand = (int)hand;
            f.Thrown = 0f;
            f.Velocity = Vector3.zero;
            f.LastPos = f.T.position;
            Held[(int)hand] = f;
            VRHands.SetHidden(hand, true);
            VRInput.Haptic(hand, 0.03f, 0.6f);
        }

        private static void UpdateHeld(Floater f, float dt, float ws, bool input)
        {
            var hand = (Hand)f.Hand;
            var s = VRInput.Get(hand);
            var pos = VRHandPhysics.Palm(hand);
            f.T.SetPositionAndRotation(pos, VRHands.GetHandTransform(hand).rotation);
            f.Scale = Mathf.MoveTowards(f.Scale, 1f, 3f * dt);
            f.T.localScale = f.Group.Scale * f.Scale;
            if (dt > 1e-4f) f.Velocity = Vector3.Lerp(f.Velocity, (pos - f.LastPos) / dt, 0.4f);
            f.LastPos = pos;

            Target nearest = null; float best = f.Group.InsertMetres * ws;
            foreach (var t in f.Group.Targets)
            {
                bool open = Open(t);
                float d = Distance(f.Group, t, pos);
                bool glow = open && d < GlowMetres * ws;
                if (glow != t.Glowing) SetGlow(t, glow);
                if (open && d < best) { best = d; nearest = t; }
            }
            if (nearest != null) { Insert(f, nearest, hand); return; }

            // Taken out of this hand by the other one.
            var otherHand = hand == Hand.Left ? Hand.Right : Hand.Left;
            var other = VRInput.Get(otherHand);
            if (input && other.GripDown && other.PoseValid && Free(otherHand) && InReach(otherHand, f, ws)) { Take(f, otherHand); return; }

            if (!s.Grip || !s.PoseValid) Release(f, hand, ws);
        }

        /// <summary>
        /// How far the hand is from a target. The dropbox is measured to its own shape, so an item held over its
        /// opening goes in; other slots to the exact spot the item sits in.
        /// </summary>
        private static float Distance(Group g, Target t, Vector3 pos)
        {
            if (g.DeliverAll)
            {
                try
                {
                    var col = ((Component)t.Interactable).GetComponentInChildren<Collider>();
                    if (col != null) return Mathf.Sqrt(col.bounds.SqrDistance(pos));
                }
                catch { /* gone */ }
            }
            return Vector3.Distance(pos, t.Point.position);
        }

        private static void Release(Floater f, Hand hand, float ws)
        {
            Held[(int)hand] = null;
            f.Hand = -1;
            f.LocalValid = false;
            VRHands.SetHidden(hand, false);
            foreach (var t in f.Group.Targets) if (t.Glowing) SetGlow(t, false);
            if (f.Velocity.magnitude >= ThrowSpeedMetres * ws)
            {
                f.Velocity *= 1.15f;
                f.Thrown = ReturnSeconds;
                f.ThrownBy = (int)hand;
            }
            else f.Velocity = Vector3.zero;
        }

        private static void Insert(Floater f, Target target, Hand hand)
        {
            foreach (var t in f.Group.Targets) if (t.Glowing) SetGlow(t, false);
            Remove(f);
            try { VRInput.Haptic(hand, 0.1f, 0.9f); } catch { /* no headset */ }
            if (f.Group.Carried > 0) f.Group.Carried--;
            if (f.Group.DeliverAll && f.Group.Carried > 0) return; // the game acts once everything is in
            if (!f.Group.DeliverAll) target.Filled = true;
            if (f.Group.TurnAfterPlace) { Mount(target, f.Group); return; }

            AllowInteract = true;
            try
            {
                target.Interactable.Interact();
                f.Group.AfterInsert?.Invoke(target);
            }
            catch (Exception e) { ModLog.Warning($"[VR] Placing item failed: {e.Message}"); }
            finally { AllowInteract = false; }
        }

        /// <summary>A wheel put in its place: now it is turned by hand, and the turn runs the game's own action.</summary>
        private static void Mount(Target t, Group g)
        {
            try
            {
                // The wheel you carried, on the door: a copy of its look on the door's own valve, which the hand turns.
                var holder = ((Component)t.Interactable).transform;
                for (var p = holder; p != null; p = p.parent) if (!p.gameObject.activeSelf) p.gameObject.SetActive(true);
                foreach (var r in holder.GetComponentsInChildren<Renderer>(true)) r.enabled = false;
                if (g.Mesh != null && holder.Find("BendyVR_FittedItem") == null)
                {
                    var go = MakeVisual(g);
                    go.name = "BendyVR_FittedItem";
                    go.transform.SetPositionAndRotation(holder.position, holder.rotation);
                    go.transform.localScale = g.Scale;
                    go.transform.SetParent(holder, true);
                    // The game lights its own wheel (now hidden) when it can be turned: this one lights with it.
                    GlowMirror.Add(GlowMirror.GameParts(t.Interactable), go.GetComponentsInChildren<Renderer>(true));
                    try { t.Interactable.SetShimmerActiveState(true); } catch { /* cosmetic */ } // ready to turn: it shimmers now
                }
                VRValves.Register(t.Interactable);
            }
            catch (Exception e) { ModLog.Warning($"[VR] Fitting wheel: {e.Message}"); }
        }

        /// <summary>For tests: the pair's item carried and let go right at its place.</summary>
        internal static string DebugFit(Interactable target)
        {
            foreach (var g in Groups)
                foreach (var t in g.Targets)
                {
                    if (t.Interactable == null || t.Interactable.Pointer != target.Pointer) continue;
                    var f = new Floater { Group = g, T = new GameObject("TestItem").transform };
                    g.Carried = 1;
                    Insert(f, t, Hand.Right);
                    return $"filled={t.Filled} turn after={g.TurnAfterPlace} a wheel now={VRValves.IsValve(target)}";
                }
            return "not a target";
        }

        private static void SetGlow(Target t, bool on)
        {
            t.Glowing = on;
            AllowGlow = true;
            try
            {
                if (on) t.Interactable.InteractEnter();
                else t.Interactable.InteractExit();
            }
            catch { /* cosmetic */ }
            finally { AllowGlow = false; }
        }
    }
}
