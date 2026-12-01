using System;
using System.Collections.Generic;
using UnityEngine;

namespace BendyVR.VR
{
    /// <summary>
    /// The story's walk-in triggers rely on the physics engine noticing the player enter them, which VR movement can
    /// slip past. Anything waiting for the player is also checked directly a few times a second, and the Chapter 1
    /// theatre, which the rest of the chapter hangs on, is started by hand if its own trigger never got wired up.
    /// </summary>
    internal static class VRTriggers
    {
        private const float CheckSeconds = 0.25f;

        private static readonly List<EventTrigger> Triggers = new List<EventTrigger>();
        private static CH1TheatreController _theatre;
        private static bool _theatreStarted, _needScan = true;
        private static float _nextCheck;

        public static void SetTheatre(CH1TheatreController theatre)
        {
            _theatre = theatre;
            _theatreStarted = false;
        }

        /// <summary>Records that the game's own sequence is running, so the fallback stays out of the way.</summary>
        public static void TheatreEntered() => _theatreStarted = true;

        public static void OnSceneUnloaded()
        {
            Triggers.Clear();
            _needScan = true;
            try { if (_theatre != null && ((Component)_theatre).gameObject == null) _theatre = null; }
            catch { _theatre = null; }
        }

        private static void Scan()
        {
            _needScan = false;
            Triggers.Clear();
            foreach (var t in Resources.FindObjectsOfTypeAll<EventTrigger>())
                if (((Component)t).gameObject.scene.IsValid()) Triggers.Add(t);
            ModLog.Msg($"[VR] Watching {Triggers.Count} walk-in triggers.");
        }

        public static void Update()
        {
            if (VRRig.Mode != RigMode.Game || Time.unscaledTime < _nextCheck) return;
            _nextCheck = Time.unscaledTime + CheckSeconds;

            var player = VRRig.PlayerCollider;
            if (player == null) return;
            if (_needScan) Scan();
            var at = player.bounds.center;

            for (int i = Triggers.Count - 1; i >= 0; i--)
            {
                var t = Triggers[i];
                try
                {
                    if (t == null) { Triggers.RemoveAt(i); continue; }
                    if (!Inside(t, at)) continue;

                    if (!t.m_IsActive || t.IsTriggered || t.m_UseAi || t.OnEnter == null) continue;

                    t.ActualTriggerEnter(player);
                }
                catch (Exception e)
                {
                    ModLog.Warning($"[VR] Walk-in trigger: {e.Message}");
                    Triggers.RemoveAt(i);
                }
            }

            UpdateTheatre(at);
        }

        private static bool Inside(EventTrigger t, Vector3 at)
        {
            var c = t.m_Collider;
            return c != null && c.enabled && c.gameObject.activeInHierarchy && c.bounds.Contains(at);
        }

        /// <summary>Walking in while the theatre is the current story stage always starts its sequence.</summary>
        private static void UpdateTheatre(Vector3 at)
        {
            if (_theatre == null || _theatreStarted) return;
            try
            {
                var enter = _theatre.m_TheatreEnterEvent;
                if (enter == null || enter.IsTriggered || _theatre.IsComplete || !Inside(enter, at) || !IsCurrentStage(_theatre)) return;

                _theatreStarted = true;
                _theatre.HandleTheatreEnterOnEnter(enter, Il2CppSystem.EventArgs.Empty);
            }
            catch (Exception e)
            {
                _theatreStarted = true;
                ModLog.Warning($"[VR] Theatre sequence: {e.Message}");
            }
        }

        private static bool IsCurrentStage(BaseController stage)
        {
            var chapter = GameManager.Instance?.CurrentChapter;
            var stages = chapter?.m_Controllers;
            int index = chapter != null ? chapter.m_CurrentController : -1;
            return stages != null && index >= 0 && index < stages.Length && stages[index] != null && stages[index].Pointer == stage.Pointer;
        }
    }
}
