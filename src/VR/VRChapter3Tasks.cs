using System;
using System.Collections.Generic;
using UnityEngine;

namespace BendyVR.VR
{
    /// <summary>
    /// Chapter 3's task stations. The gear boxes open when tapped with the wrench. What you gathered for the dropbox
    /// at the weapon station is put in by hand, one item at a time, and the last one completes it. With nothing
    /// carried for it, it takes the weapon you hold when you put it in, or a tap of the hand; the game then hands back
    /// your own weapon, which goes over your shoulder.
    /// </summary>
    internal static class VRChapter3Tasks
    {
        private static readonly List<CH3GearPanel> Panels = new List<CH3GearPanel>();
        private static readonly HashSet<IntPtr> PanelIds = new HashSet<IntPtr>();
        private static readonly List<CH3Dropbox> Boxes = new List<CH3Dropbox>();
        private static readonly HashSet<IntPtr> BoxIds = new HashSet<IntPtr>();
        private static readonly List<Vector4> Points = new List<Vector4>(24);
        private static float _nextTap;

        public static bool AllowInteract { get; private set; }
        public static bool IsStation(Interactable i) => i != null && (PanelIds.Contains(i.Pointer) || BoxIds.Contains(i.Pointer));

        public static void OnSceneLoaded(UnityEngine.SceneManagement.Scene scene)
        {
            if (!scene.IsValid()) return;
            try
            {
                foreach (var root in scene.GetRootGameObjects())
                {
                    foreach (var p in root.GetComponentsInChildren<CH3GearPanel>(true))
                        if (p.m_Interactable != null && PanelIds.Add(p.m_Interactable.Pointer)) Panels.Add(p);
                    foreach (var b in root.GetComponentsInChildren<CH3Dropbox>(true))
                        if (BoxIds.Add(b.Pointer)) Boxes.Add(b);
                    // The ink hearts: picked up into your inventory by hand.
                    foreach (var i in root.GetComponentsInChildren<Interactable>(true))
                    {
                        string n = ((Component)i).name;
                        if (n.StartsWith("CH3_Heart") || n.StartsWith("Interactable_Heart")) VRRegularInteractables.Register(i, RegularKind.Collectible);
                    }
                }
            }
            catch (Exception e) { ModLog.Warning($"[VR] Chapter 3 stations: {e.Message}"); }
        }

        public static void OnSceneUnloaded()
        {
            Panels.RemoveAll(p => { try { return p == null || ((Component)p).gameObject == null; } catch { return true; } });
            Boxes.RemoveAll(b => { try { return b == null || ((Component)b).gameObject == null; } catch { return true; } });
            PanelIds.Clear();
            BoxIds.Clear();
            foreach (var p in Panels) { try { PanelIds.Add(p.m_Interactable.Pointer); } catch { /* gone */ } }
            foreach (var b in Boxes) BoxIds.Add(b.Pointer);
        }

        private static Bounds AreaOf(Component c)
        {
            var col = c.GetComponent<Collider>();
            if (col != null) return col.bounds;
            var r = c.GetComponentInChildren<Renderer>();
            return r != null ? r.bounds : new Bounds(c.transform.position, Vector3.one);
        }

        /// <summary>The held weapon's head is here this frame.</summary>
        public static void WeaponAt(Vector3 head, MeleeWeapon weapon, Hand hand)
        {
            if (Panels.Count == 0 && Boxes.Count == 0) return;
            if (Time.unscaledTime < _nextTap) return;
            float margin = 0.06f * VRRig.WorldScale;
            bool wrench = false;
            try { wrench = weapon != null && weapon.name.Contains("Wrench"); } catch { /* destroyed */ }
            if (wrench)
                foreach (var p in Panels)
                {
                    try
                    {
                        var i = p.m_Interactable;
                        if (i == null || !i.Active || !((Component)i).gameObject.activeInHierarchy) continue;
                        var area = AreaOf(i);
                        area.Expand(margin * 2f);
                        if (!area.Contains(head)) continue;
                        Perform(i, hand, "[VR] Gear box unbolted with the wrench.");
                        return;
                    }
                    catch { /* gone */ }
                }
            foreach (var b in Boxes)
            {
                try
                {
                    if (!b.Active || !((Component)b).gameObject.activeInHierarchy || VRItemDock.IsSlot(b)) continue;
                    var area = AreaOf(b);
                    area.Expand(margin * 2f);
                    if (!area.Contains(head)) continue;
                    VRWeapon.LetGoForDropbox();
                    Perform(b, hand, "[VR] Weapon put in the dropbox.");
                    VRItemDock.DeliveredAll();
                    return;
                }
                catch { /* gone */ }
            }
        }

        /// <summary>
        /// A thrown weapon whose head passes through a dropbox waiting for one goes in, as if put in by hand. The line
        /// it flew along this frame is checked in steps, so a fast throw does not skip over the box.
        /// </summary>
        public static bool ThrownInto(Vector3 from, Vector3 to)
        {
            if (Boxes.Count == 0) return false;
            float margin = 0.1f * VRRig.WorldScale;
            foreach (var b in Boxes)
            {
                try
                {
                    if (!b.Active || !((Component)b).gameObject.activeInHierarchy || VRItemDock.IsSlot(b)) continue;
                    var area = ThrowArea(b);
                    area.Expand(margin * 2f);
                    bool inside = false;
                    for (int k = 0; k <= 4 && !inside; k++) inside = area.Contains(Vector3.Lerp(from, to, k / 4f));
                    if (!inside) continue;
                    VRWeapon.LetGoForDropbox();
                    _nextTap = 0f;
                    Perform(b, VRRig.Dominant, "[VR] Thrown weapon went into the dropbox.");
                    VRItemDock.DeliveredAll();
                    return true;
                }
                catch { /* gone */ }
            }
            return false;
        }

        /// <summary>
        /// The box itself, as drawn: its interaction volume reaches a couple of metres round it, and a throw anywhere
        /// near counted as going in.
        /// </summary>
        internal static Bounds ThrowArea(Component box)
        {
            var b = new Bounds(); bool any = false;
            foreach (var r in box.GetComponentsInChildren<MeshRenderer>())
            {
                if (r == null || !r.enabled || r.name.StartsWith("BendyVR_")) continue;
                if (!any) { b = r.bounds; any = true; } else b.Encapsulate(r.bounds);
            }
            if (!any && box.transform.parent != null)
                foreach (var r in box.transform.parent.GetComponentsInChildren<MeshRenderer>())
                {
                    if (r == null || !r.enabled || r.name.StartsWith("BendyVR_")) continue;
                    if ((r.bounds.center - box.transform.position).sqrMagnitude > 9f * VRRig.WorldScale * VRRig.WorldScale) continue;
                    if (!any) { b = r.bounds; any = true; } else b.Encapsulate(r.bounds);
                }
            if (any) return b;
            var area = AreaOf(box);
            area.Expand(-Mathf.Min(area.size.x, area.size.z) * 0.5f); // no drawn box found: the middle of the volume
            return area;
        }

        /// <summary>The wrench, thrown, struck this: a gear box it can open opens.</summary>
        public static void Struck(Collider collider, MeleeWeapon weapon)
        {
            if (collider == null || Panels.Count == 0) return;
            try
            {
                if (weapon == null || !weapon.name.Contains("Wrench")) return;
                foreach (var p in Panels)
                {
                    var i = p.m_Interactable;
                    if (i == null || !i.Active) continue;
                    var it = ((Component)i).transform;
                    if (collider.transform != it && !collider.transform.IsChildOf(it) && !collider.transform.IsChildOf(((Component)p).transform)) continue;
                    _nextTap = 0f;
                    Perform(i, VRRig.Dominant, "[VR] Gear box knocked open by the thrown wrench.");
                    return;
                }
            }
            catch (Exception e) { ModLog.Warning($"[VR] Thrown wrench: {e.Message}"); }
        }

        /// <summary>With no weapon to put in, the dropbox is tapped by hand.</summary>
        public static void Update()
        {
            if (Boxes.Count == 0 || VRRig.Mode != RigMode.Game || VRUI.LaserActive || VRWeapon.HasWeapon) return;
            if (Time.unscaledTime < _nextTap) return;
            for (int h = 0; h < 2; h++)
            {
                var hand = (Hand)h;
                if (!VRInput.Get(hand).PoseValid) continue;
                var palm = VRHandPhysics.Palm(hand);
                foreach (var b in Boxes)
                {
                    try
                    {
                        // Carrying what was gathered for it: each item is put in by hand, and the last one fills it.
                        if (!b.Active || !((Component)b).gameObject.activeInHierarchy || VRItemDock.IsSlot(b)) continue;
                        var area = AreaOf(b);
                        float near = 0.3f * VRRig.WorldScale + area.extents.magnitude;
                        if ((area.center - palm).sqrMagnitude > near * near) continue;
                        VRHands.GetContactPoints(hand, Points);
                        foreach (var p in Points)
                            if (area.SqrDistance(p) <= p.w * p.w) { Perform(b, hand, "[VR] Dropbox tapped."); VRItemDock.DeliveredAll(); return; }
                    }
                    catch { /* gone */ }
                }
            }
        }

        private static void Perform(Interactable i, Hand hand, string message)
        {
            _nextTap = Time.unscaledTime + 1f;
            try { VRInput.Haptic(hand, 0.06f, 0.8f); } catch { /* no headset */ }
            AllowInteract = true;
            try { i.Interact(); }
            catch (Exception e) { ModLog.Warning($"[VR] Station: {e.Message}"); }
            finally { AllowInteract = false; }
            ModLog.Msg(message);
        }

        /// <summary>For tests: the wrench's head at this gear box, or a weapon's head in the dropbox.</summary>
        public static void DebugWeaponAt(Vector3 head, MeleeWeapon weapon) { _nextTap = 0f; WeaponAt(head, weapon, Hand.Right); }

        /// <summary>
        /// Something dropped for a task (Piper's gear, Striker's power core, the thick ink of Fisher and the swollen
        /// searchers): grabbed by hand into the inventory like every other story item.
        /// </summary>
        public static void AddDrop(Interactable drop)
        {
            if (drop == null) return;
            VRRegularInteractables.Register(drop, RegularKind.Collectible);
        }

        /// <summary>The item a boss carries and drops when it dies: grabbed into the inventory, then taken to the dropbox.</summary>
        public static void AddBossDrop(string key, GameObject carried)
        {
            try
            {
                if (carried == null) return;
                var i = carried.GetComponentInChildren<Interactable>(true);
                if (i == null) return;
                VRItemDock.AddDelivery(key, i);
                if (!VRRegularInteractables.IsRegular(i)) AddDrop(i); // no dropbox in this level: still grabbed by hand
            }
            catch (Exception e) { ModLog.Warning($"[VR] Boss drop: {e.Message}"); }
        }

        /// <summary>Items just made beside a fallen boss: grabbed into the inventory, then taken to the dropbox.</summary>
        public static void AddDeliveriesNear(string key, string word, Vector3 at)
        {
            try
            {
                float reach = 8f * VRRig.WorldScale;
                foreach (var i in UnityEngine.Object.FindObjectsOfType<Interactable>())
                {
                    if (i == null) continue;
                    var t = ((Component)i).transform;
                    if (!t.name.Contains(word) || (t.position - at).sqrMagnitude > reach * reach) continue;
                    VRItemDock.AddDelivery(key, i);
                    if (!VRRegularInteractables.IsRegular(i)) AddDrop(i);
                }
            }
            catch (Exception e) { ModLog.Warning($"[VR] Drops: {e.Message}"); }
        }

        /// <summary>The ink an enemy left where it fell: the not-yet-known interactions near it.</summary>
        public static void AddDropsNear(Vector3 at)
        {
            try
            {
                float reach = 6f * VRRig.WorldScale;
                foreach (var i in UnityEngine.Object.FindObjectsOfType<Interactable>())
                {
                    if (i == null || VRRegularInteractables.IsRegular(i)) continue;
                    var t = ((Component)i).transform;
                    if ((t.position - at).sqrMagnitude > reach * reach) continue;
                    if (!t.name.Contains("Ink")) continue;
                    AddDrop(i);
                }
            }
            catch (Exception e) { ModLog.Warning($"[VR] Drops: {e.Message}"); }
        }

        public static string DebugState => $"gear boxes {Panels.Count}, dropboxes {Boxes.Count}";
    }
}
