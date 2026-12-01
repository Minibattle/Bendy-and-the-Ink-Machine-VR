using System;
using System.Collections.Generic;
using UnityEngine;

namespace BendyVR.VR
{
    /// <summary>
    /// Chapter 3's safehouse: Boris reacts when you walk up to him, and the hand carrying the bowl of soup is hidden
    /// while it carries it. Checked a few times a second, not every frame.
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

        /// <summary>The bowl the game puts in your hand replaces the hand while you carry it.</summary>
        private static void UpdateBowl(float ws)
        {
            GameObject bowl = null;
            try { bowl = _safehouse != null ? _safehouse.m_CarryBowl : null; } catch { _safehouse = null; }
            if (bowl == null || !bowl.activeInHierarchy) { ShowBowlHand(); return; }

            var r = bowl.GetComponentInChildren<Renderer>();
            var at = r != null ? r.bounds.center : bowl.transform.position;
            int best = -1; float bestD = 0.6f * ws;
            for (int h = 0; h < 2; h++)
            {
                if (!VRInput.Get((Hand)h).PoseValid) continue;
                float d = Vector3.Distance(VRHandPhysics.Palm((Hand)h), at);
                if (d < bestD) { bestD = d; best = h; }
            }
            if (best != _bowlHand) ShowBowlHand();
            TryPour(bowl, ws);
            if (best < 0) return;
            _bowlHand = best;
            VRHands.SetHidden((Hand)best, true);
        }

        private static void ShowBowlHand()
        {
            if (_bowlHand >= 0) VRHands.SetHidden((Hand)_bowlHand, false);
            _bowlHand = -1;
        }
    }
}
