using System;
using System.Collections.Generic;
using UnityEngine;

namespace BendyVR.VR
{
    /// <summary>
    /// Chapter 3's safehouse: Boris reacts when you walk up to him. The cooked soup is a story item: grip the pot to
    /// take it, and it goes into the inventory (the game's bowl in the hand is not drawn), to be pushed into Boris's
    /// bowl by hand like any other carried item. Checked a few times a second, apart from the grip.
    /// </summary>
    internal static class VRChapter3
    {
        private const float BorisMetres = 1.3f;

        private static readonly List<Interactable> Boris = new List<Interactable>();
        private static CH3SafehouseController _safehouse;
        private static float _next, _borisWait;
        private static int _bowlHand = -1;

        public static void OnSceneLoaded()
        {
            try
            {
                Boris.RemoveAll(i => { try { return i == null || ((Component)i).gameObject == null; } catch { return true; } });
                foreach (var b in Resources.FindObjectsOfTypeAll<BorisAi>())
                {
                    if (!((Component)b).gameObject.scene.IsValid()) continue;
                    foreach (var i in ((Component)b).GetComponentsInChildren<Interactable>(true))
                        if (i.name == "Interact" && !Boris.Contains(i)) Boris.Add(i);
                }
                foreach (var c in Resources.FindObjectsOfTypeAll<CH3SafehouseController>())
                    if (((Component)c).gameObject.scene.IsValid()) _safehouse = c;
                // The soup: carried in the inventory once taken from the pot, and put into Boris's bowl by hand.
                if (_safehouse != null && _safehouse.m_CarryBowl != null && _safehouse.m_BorisBowl != null)
                {
                    var bowl = _safehouse.m_CarryBowl;
                    VRItemDock.AddCarried(bowl.transform, _safehouse.m_BorisBowl, ((Component)_safehouse.m_BorisBowl).transform,
                        () => { try { return bowl != null && bowl.activeInHierarchy; } catch { return false; } });
                }
                // The toolbox holding the lever handle stays open until the handle is taken, so the hand reaching
                // in for it gets the handle and not the lid.
                if (_safehouse != null && _safehouse.m_Toolbox != null && _safehouse.m_SafehouseLever != null && _safehouse.m_SafehouseLever.m_Handle != null)
                {
                    var handle = _safehouse.m_SafehouseLever.m_Handle;
                    bool seenActive = false; // the handle only becomes takeable once the game has opened the box
                    VRHingedLids.KeepOpenWhile(_safehouse.m_Toolbox, () =>
                    {
                        try
                        {
                            if (handle == null || !((Component)handle).gameObject.activeInHierarchy) return false;
                            if (handle.Active) { seenActive = true; return true; }
                            return !seenActive;
                        }
                        catch { return false; }
                    });
                }
                // The empty pot, once the three cans are in: touching it starts the soup (the trigger still works too).
                if (_safehouse != null && _safehouse.m_EmptyPot != null)
                    VRTouchables.Add(_safehouse.m_EmptyPot, keepTrigger: true, byShape: true);
                // The ink toy in the bowl changes shape when touched.
                foreach (var toy in Resources.FindObjectsOfTypeAll<InkToyController>())
                    if (((Component)toy).gameObject.scene.IsValid() && toy.m_ToyInteractable != null)
                        VRTouchables.Add(toy.m_ToyInteractable, byShape: true);
                // The plushies jamming the toy machine's wheels are taken by hand, not with trigger.
                foreach (var m in Resources.FindObjectsOfTypeAll<CH3ToyMachine>())
                {
                    if (!((Component)m).gameObject.scene.IsValid()) continue;
                    VRLevers.AddToyMachine(m); // and its conveyor lever is pulled by hand
                    foreach (var side in new[] { m.m_SpinnersLeft, m.m_SpinnersRight })
                    {
                        if (side == null) continue;
                        foreach (var spinner in side)
                        {
                            if (spinner == null || spinner.Toys == null) continue;
                            foreach (var toy in spinner.Toys) VRRegularInteractables.RegisterTaken(toy);
                        }
                    }
                }
            }
            catch (Exception e) { ModLog.Warning($"[VR] Chapter 3: {e.Message}"); }
        }

        public static bool AllowInteract { get; private set; }

        /// <summary>The pot of cooked soup: taken with a grip, not with trigger.</summary>
        public static bool IsSoupPot(Interactable i)
        {
            try { return i != null && _safehouse != null && _safehouse.m_FullPot != null && i.Pointer == _safehouse.m_FullPot.Pointer; }
            catch { return false; }
        }

        private const float PotReachMetres = 0.25f;

        /// <summary>Per frame: a grip at the pot of cooked soup takes the soup.</summary>
        private static void TryTakeSoup()
        {
            Interactable pot;
            try { pot = _safehouse != null ? _safehouse.m_FullPot : null; } catch { _safehouse = null; return; }
            if (pot == null || VRUI.LaserActive) return;
            try
            {
                if (!pot.Active || !((Component)pot).gameObject.activeInHierarchy) return;
                float reach = PotReachMetres * VRRig.WorldScale;
                for (int h = 0; h < 2; h++)
                {
                    var s = VRInput.Get((Hand)h);
                    if (!s.GripDown || !s.PoseValid || VRHands.HoldsAnything((Hand)h)) continue;
                    var palm = VRHandPhysics.Palm((Hand)h);
                    bool near = false;
                    foreach (var c in ((Component)pot).GetComponentsInChildren<Collider>())
                        if (c.enabled && c.bounds.SqrDistance(palm) <= reach * reach) { near = true; break; }
                    if (!near)
                        foreach (var r in ((Component)pot).GetComponentsInChildren<Renderer>())
                            if (r.enabled && r.bounds.SqrDistance(palm) <= reach * reach) { near = true; break; }
                    if (!near) continue;
                    VRInput.Haptic((Hand)h, 0.05f, 0.7f);
                    AllowInteract = true;
                    try { pot.Interact(); }
                    finally { AllowInteract = false; }
                    ModLog.Msg("[VR] Soup taken from the pot: into the inventory.");
                    return;
                }
            }
            catch (Exception e) { ModLog.Warning($"[VR] Soup pot: {e.Message}"); }
        }

        /// <summary>Boris's bowl: the soup is poured into it by bringing the carried bowl to it, not with trigger.</summary>
        public static bool IsBorisBowl(Interactable i)
        {
            try { return i != null && _safehouse != null && _safehouse.m_BorisBowl != null && i.Pointer == _safehouse.m_BorisBowl.Pointer; }
            catch { return false; }
        }

        private const float PourMetres = 0.3f; // the carried bowl this close to Boris's pours the soup

        /// <summary>The carried bowl brought to Boris's bowl gives him the soup.</summary>
        private static void TryPour(GameObject carried, float ws)
        {
            try
            {
                var target = _safehouse.m_BorisBowl;
                if (target == null || !target.Active || !((Component)target).gameObject.activeInHierarchy) return;
                var r = carried.GetComponentInChildren<Renderer>();
                var at = r != null ? r.bounds.center : carried.transform.position;
                var area = BowlArea(target);
                area.Expand(PourMetres * 2f * ws);
                if (!area.Contains(at)) return;
                Pour(target);
            }
            catch (Exception e) { ModLog.Warning($"[VR] Soup for Boris: {e.Message}"); }
        }

        private static Bounds BowlArea(CH3BorisBowl bowl)
        {
            var c = ((Component)bowl).GetComponent<Collider>();
            if (c != null) return c.bounds;
            var r = ((Component)bowl).GetComponentInChildren<Renderer>();
            return r != null ? r.bounds : new Bounds(((Component)bowl).transform.position, Vector3.one);
        }

        private static void Pour(CH3BorisBowl bowl)
        {
            AllowInteract = true;
            try { bowl.Interact(); }
            finally { AllowInteract = false; }
            if (_bowlHand >= 0) VRInput.Haptic((Hand)_bowlHand, 0.08f, 0.8f);
        }

        /// <summary>For tests: the soup taken from the pot as a grip there does, then the carried bowl hidden as each update does.</summary>
        internal static string DebugTakeSoup()
        {
            if (_safehouse == null) return "no safehouse";
            var pot = _safehouse.m_FullPot;
            if (pot == null) return "no pot";
            bool physical = BendyVR.Patches.InteractionSource.IsPhysical(pot);
            AllowInteract = true;
            try { pot.Interact(); } finally { AllowInteract = false; }
            var bowl = _safehouse.m_CarryBowl;
            UpdateBowl(VRRig.WorldScale);
            int drawn = 0;
            if (bowl != null) foreach (var r in bowl.GetComponentsInChildren<Renderer>()) if (r.enabled) drawn++;
            return $"pot trigger-proof={physical}, pot still offered={pot.Active}, bowl carried={(bowl != null && bowl.activeInHierarchy)}, bowl pieces drawn={drawn}";
        }

        /// <summary>For tests: the carried bowl held at Boris's bowl.</summary>
        public static string DebugPour()
        {
            if (_safehouse == null) return "no safehouse";
            var carried = _safehouse.m_CarryBowl;
            if (carried == null) return "no carried bowl";
            var area = BowlArea(_safehouse.m_BorisBowl);
            carried.transform.position = area.center + Vector3.up * 0.2f;
            bool before = _safehouse.m_BorisBowl.Active;
            TryPour(carried, VRRig.WorldScale);
            return $"boris bowl was waiting={before}, now waiting={_safehouse.m_BorisBowl.Active}, trigger blocked={IsBorisBowl(_safehouse.m_BorisBowl)}";
        }

        public static string DebugState => $"boris interactions {Boris.Count}, safehouse {(_safehouse != null)}";

        public static void OnSceneUnloaded()
        {
            try { if (_safehouse != null && ((Component)_safehouse).gameObject == null) _safehouse = null; } catch { _safehouse = null; }
            ShowBowlHand();
        }

        public static void Update()
        {
            if ((Boris.Count == 0 && _safehouse == null) || VRRig.Mode != RigMode.Game) return;
            TryTakeSoup();
            if (Time.unscaledTime < _next) return;
            _next = Time.unscaledTime + 0.25f;
            float ws = VRRig.WorldScale;
            UpdateBoris(ws);
            UpdateBowl(ws);
        }

        /// <summary>Walking up to Boris does what pressing interact on him did.</summary>
        private static void UpdateBoris(float ws)
        {
            if (Time.unscaledTime < _borisWait || Boris.Count == 0) return;
            var player = GameManager.Instance?.Player;
            if (player == null) return;
            var me = ((Component)player).transform.position;
            float reach = BorisMetres * ws;
            foreach (var i in Boris)
            {
                try
                {
                    if (i == null || !i.Active || !((Component)i).gameObject.activeInHierarchy) continue;
                    var d = ((Component)i).transform.position - me; d.y = 0f;
                    if (d.sqrMagnitude > reach * reach) continue;
                    _borisWait = Time.unscaledTime + 2f;
                    i.Interact();
                    return;
                }
                catch { /* gone */ }
            }
        }

        /// <summary>The bowl the game puts in your hand is in the inventory instead: it is not drawn there.</summary>
        private static void UpdateBowl(float ws)
        {
            GameObject bowl = null;
            try { bowl = _safehouse != null ? _safehouse.m_CarryBowl : null; } catch { _safehouse = null; }
            if (bowl == null || !bowl.activeInHierarchy) return;
            foreach (var r in bowl.GetComponentsInChildren<Renderer>())
                if (r.enabled) r.enabled = false;
        }

        private static void ShowBowlHand()
        {
            if (_bowlHand >= 0) VRHands.SetHidden((Hand)_bowlHand, false);
            _bowlHand = -1;
        }
    }
}
