using System;
using UnityEngine;

namespace BendyVR.VR
{
    /// <summary>
    /// Switches and buttons that only answered the trigger: the lever handles become levers you pull, and the lift's
    /// buttons (inside it and at each floor) and the boat's engine button are pressed with your hand.
    /// </summary>
    internal static class VRSwitches
    {
        public static void OnSceneLoaded(UnityEngine.SceneManagement.Scene scene)
        {
            if (!scene.IsValid()) return;
            int levers = VRLevers.AddHandleLevers(scene);
            int buttons = 0;
            try
            {
                foreach (var root in scene.GetRootGameObjects())
                    foreach (var i in root.GetComponentsInChildren<Interactable>(true))
                        if (IsLiftButton(i)) { VRTouchables.Add(i, lights: true); buttons++; }
            }
            catch (Exception e) { ModLog.Warning($"[VR] Lift buttons: {e.Message}"); }
            if (levers + buttons > 0) ModLog.Msg($"[VR] {levers} lever handles and {buttons} lift buttons work by hand in {scene.name}.");
        }

        private static bool IsLiftButton(Interactable i)
        {
            var t = ((Component)i).transform;
            if (((Component)i).GetComponent<CH3LiftButton>() != null) return true; // the floor buttons inside the lift
            var parent = t.parent;
            if (parent == null) return false;
            if (t.name == "Button_Open" && parent.name == "Main Elevator Model") return true;
            return t.name == "ButtonInteractable" && parent.name == "LiftCaller"; // calling it at each floor
        }

        /// <summary>The Chapter 5 boat: its throttle is pulled and its engine button pressed by hand.</summary>
        public static void AddBoat(CH5DemonWorthy boat)
        {
            if (boat == null) return;
            VRLevers.AddThrottle(boat);
            VRBoat.Register(boat);
            try { if (boat.m_EngineButton != null) VRTouchables.Add(boat.m_EngineButton); }
            catch (Exception e) { ModLog.Warning($"[VR] Boat button: {e.Message}"); }
        }
    }
}
