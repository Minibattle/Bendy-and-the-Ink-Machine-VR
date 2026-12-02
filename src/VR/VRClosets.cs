using System;
using System.Collections.Generic;
using UnityEngine;

namespace BendyVR.VR
{
    /// <summary>
    /// Chapter 3's hiding closets (the game's Little Miracle Stations). Open the door with your hand, then step or lean
    /// inside: the view fades out and the game's own hiding runs, so you end up inside with the door shut and the game
    /// knows you are hiding. While hidden the door can't be grabbed. Push the stick forward to leave: the door swings
    /// open, the view fades, and you are back outside.
    /// </summary>
    internal static class VRClosets
    {
        private enum Phase { None, Entering, ExitOpening, ExitDark }

        private const float OpenDegrees = 40f;      // the door has to be at least this far open to get in
        private const float InsideMetres = 0.4f;    // how close to the spot the game hides you at counts as inside
        private const float CheckSeconds = 0.1f;

        private static readonly List<LittleMiracleStationController> Stations = new List<LittleMiracleStationController>();
        private static LittleMiracleStationController _busy;
        private static Phase _phase;
        private static float _since, _nextCheck;

        public static void Register(LittleMiracleStationController station)
        {
            try
            {
                if (station == null || station.m_Door == null || station.m_DoorInteractable == null) return;
                foreach (var s in Stations) if (s != null && s.Pointer == station.Pointer) return;
                Stations.Add(station);
                VRHingedLids.RegisterCloset(station, () => _busy == null && !Hiding(station));
            }
            catch (Exception e) { ModLog.Warning($"[VR] Closet: {e.Message}"); }
        }

        // Something the player must sit out in hiding (Bendy and the Projectionist fighting outside).
        private static bool _mustStay;
        private static float _mustStayUntil;
        private static Func<bool> _stillGoing;
        private static float _mustStaySince;

        public static bool MustStay
        {
            get
            {
                if (!_mustStay) return false;
                bool going = true;
                // What is happening outside has visibly ended (the fight is switched off), even if the game's own end
                // was never seen: chapter 4's fight ends from its animation, out of the hooks' sight.
                if (_stillGoing != null && Time.unscaledTime - _mustStaySince > 2f) { try { going = _stillGoing(); } catch { going = false; } }
                if (going && Time.unscaledTime < _mustStayUntil) return true;
                SetMustStay(false);
                return false;
            }
        }

        /// <summary>The fight outside starts (on) or ends (off): the stick will not let you out meanwhile.</summary>
        /// <param name="stillGoing">Says whether it is still going on; once it says no, you may leave.</param>
        public static void SetMustStay(bool on, Func<bool> stillGoing = null)
        {
            if (!on && !_mustStay) return;
            _mustStay = on;
            _stillGoing = on ? stillGoing : null;
            _mustStaySince = Time.unscaledTime;
            _mustStayUntil = on ? Time.unscaledTime + 180f : 0f; // never stuck for good if the end is missed
        }

        /// <summary>The game would let you out: its door works as the way out.</summary>
        private static bool CanLeave(LittleMiracleStationController s)
        {
            try { return s.m_DoorInteractable != null && s.m_DoorInteractable.Active; } catch { return true; }
        }

        /// <summary>The player is in a closet, or on the way in or out of one.</summary>
        public static bool HidingNow
        {
            get
            {
                if (_busy != null) return true;
                foreach (var s in Stations) if (s != null && Hiding(s)) return true;
                return false;
            }
        }

        private static bool Hiding(LittleMiracleStationController s)
        {
            try { return s.isHiding; } catch { return false; }
        }

        /// <summary>The way into the closet: from where the game lets you out to where it hides you, flat.</summary>
        private static bool Doorway(LittleMiracleStationController s, out Vector3 hide, out Vector3 exit, out Vector3 axis, out float length)
        {
            hide = exit = axis = Vector3.zero;
            length = 0f;
            if (s.m_HidePosition == null || s.m_ExitPosition == null) return false;
            hide = s.m_HidePosition.position;
            exit = s.m_ExitPosition.position;
            axis = hide - exit; axis.y = 0f;
            length = axis.magnitude;
            if (length < 1e-3f) return false;
            axis /= length;
            return true;
        }

        /// <summary>
        /// Inside: past the doorway, near where the game would put you. Either your body or your head counts, so
        /// leaning in through the door works as well as walking in.
        /// </summary>
        private static bool Inside(LittleMiracleStationController s, float ws)
        {
            if (!Doorway(s, out var hide, out var exit, out var axis, out float length)) return false;
            float reach = InsideMetres * ws;

            var player = GameManager.Instance?.Player;
            var body = player != null ? ((Component)player).transform.position : hide + Vector3.up * 1000f;
            var head = VRRig.Head != null ? VRRig.Head.position : body;
            if (player == null) return false;
            foreach (var p in new[] { body, head })
            {
                if (!SameFloor(s, p, ws)) continue;
                var d = p - hide; d.y = 0f;
                // Past the halfway point to the hiding spot, and not off to one side.
                float along = Vector3.Dot(p - exit, axis);
                if (along < length * 0.6f) continue;
                if ((d - axis * Vector3.Dot(d, axis)).magnitude > reach) continue;
                if (d.magnitude <= reach * 1.5f) return true;
            }
            return false;
        }

        /// <summary>
        /// Walking in: standing at the open closet (in front of it or already in the doorway) with the stick pushing
        /// you into it. The closet's walls stop your body at the doorway, so this cannot wait for you to get inside.
        /// </summary>
        private static bool WalkingIn(LittleMiracleStationController s, float ws, Vector3? stickOverride = null)
        {
            var stick = stickOverride ?? VRRig.StickWorld;
            stick.y = 0f;
            if (stick.magnitude < 0.3f) return false;
            if (!Doorway(s, out _, out var exit, out var axis, out float length)) return false;
            if (Vector3.Dot(stick.normalized, axis) < 0.5f) return false; // not heading in

            var player = GameManager.Instance?.Player;
            if (player == null) return false;
            if (!SameFloor(s, ((Component)player).transform.position, ws)) return false;
            var p = ((Component)player).transform.position - exit; p.y = 0f;
            float along = Vector3.Dot(p, axis);
            float side = (p - axis * along).magnitude;
            return along > -WalkInMetres * ws && along < length && side < WalkInMetres * ws;
        }

        /// <summary>
        /// At the closet's own height. The checks above are flat, and chapter 3 stacks its floors: walking about on
        /// the floor above or below an open closet, right over or under it, counted as stepping in and hid you there.
        /// </summary>
        private static bool SameFloor(LittleMiracleStationController s, Vector3 p, float ws)
        {
            float floor = Mathf.Min(s.m_HidePosition.position.y, s.m_ExitPosition.position.y);
            float up = p.y - floor;
            return up > -1f * ws && up < 3f * ws; // feet or head, from a step below to a tall head above
        }

        private const float WalkInMetres = 0.6f; // how far in front of the closet, or to the side of its middle, still counts

        private static void Enter(LittleMiracleStationController s)
        {
            _busy = s;
            _phase = Phase.Entering;
            _since = 0f;
            VRHingedLids.HandOver(s.m_DoorInteractable);
            // Comfort Mode fades to black; otherwise the game's own climbing-in animation plays.
            if (VRConfig.ComfortMode.Value) VRSystem.Fade(0.15f, 1f);
            VRHingedLids.InteractWith(s.m_DoorInteractable);
        }

        private static void Exit(LittleMiracleStationController s)
        {
            _busy = s;
            _phase = Phase.ExitOpening;
            _since = 0f;
            VRHingedLids.InteractWith(s.m_DoorInteractable);
        }

        /// <summary>For tests: why the player can or can't leave now, and a try at leaving (as the stick does).</summary>
        internal static string DebugLeave(bool tryIt)
        {
            foreach (var s in Stations)
            {
                if (s == null || !Hiding(s)) continue;
                string why = $"hiding in {((Component)s).name}: door active={CanLeave(s)} must stay={MustStay} busy={_busy != null}";
                if (tryIt && !MustStay && CanLeave(s) && _busy == null) { Exit(s); why += " -> leaving"; }
                return why;
            }
            return $"not hiding (busy={_busy != null}, phase {_phase}, must stay={MustStay})";
        }

        public static void Update()
        {
            if (VRRig.Mode == RigMode.Game) Tick();
        }

        private static void Tick()
        {
            if (Stations.Count == 0) return;
            float dt = Time.unscaledDeltaTime;
            if (_busy == null)
            {
                // Hidden: stick forward leaves.
                if (VRInput.Move.y >= 0.6f && !VRUI.LaserActive && !MustStay)
                    foreach (var s in Stations)
                        if (s != null && Hiding(s) && CanLeave(s)) { Exit(s); return; }

                if (Time.unscaledTime < _nextCheck) return;
                _nextCheck = Time.unscaledTime + CheckSeconds;
                float ws = VRRig.WorldScale;
                foreach (var s in Stations)
                {
                    try
                    {
                        if (s == null || !((Component)s).gameObject.activeInHierarchy || Hiding(s)) continue;
                        if (!s.m_DoorInteractable.Active) continue;
                        if (VRHingedLids.LidAngle(s.m_DoorInteractable) < OpenDegrees) continue;
                        if (Inside(s, ws) || WalkingIn(s, ws)) { Enter(s); return; }
                    }
                    catch { /* gone */ }
                }
                return;
            }

            _since += dt;
            try
            {
                switch (_phase)
                {
                    case Phase.Entering:
                        if (Hiding(_busy) || _since > 4f) Done();
                        break;
                    case Phase.ExitOpening:
                        // Let the door be seen swinging open, then fade.
                        if (Quaternion.Angle(_busy.m_Door.localRotation, Quaternion.identity) > 55f || _since > 0.9f)
                        {
                            if (VRConfig.ComfortMode.Value) VRSystem.Fade(0.12f, 1f);
                            _phase = Phase.ExitDark;
                            _since = 0f;
                        }
                        break;
                    case Phase.ExitDark:
                        var player = GameManager.Instance?.Player;
                        if ((!Hiding(_busy) && (player == null || !player.isMoveLocked)) || _since > 3f) Done();
                        break;
                }
            }
            catch { Done(); }
        }

        private static void Done()
        {
            VRSystem.Fade(0.35f, 0f); // always back to clear, whatever the setting was when it went dark
            _busy = null;
            _phase = Phase.None;
        }

        public static void OnSceneUnloaded()
        {
            Stations.RemoveAll(s => { try { return s == null || ((Component)s).gameObject == null; } catch { return true; } });
            if (_busy != null) Done();
        }

        /// <summary>For tests: enters as stepping inside would, and leaves as the stick would.</summary>
        public static void DebugEnter(LittleMiracleStationController s) => Enter(s);
        public static void DebugExit(LittleMiracleStationController s) => Exit(s);
        public static bool DebugInside(LittleMiracleStationController s) => Inside(s, VRRig.WorldScale);
        public static bool DebugWalkingIn(LittleMiracleStationController s, Vector3 stick) => WalkingIn(s, VRRig.WorldScale, stick);
        public static void DebugTick() => Tick();
        public static string DebugState => $"phase {_phase} busy={_busy != null}";
    }
}
