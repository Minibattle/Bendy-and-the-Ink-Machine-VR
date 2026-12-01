using System;
using UnityEngine;

namespace BendyVR.VR
{
    /// <summary>
    /// The end of chapter 2: Henry wakes up tied to a support beam and can't move until the rope snaps. The hands are
    /// held behind the back on the beam for exactly as long as the game keeps the player locked.
    /// </summary>
    internal static class VRTied
    {
        private const float HipBelowHeadMetres = 0.75f;
        private const float GiveUpSeconds = 300f;   // never stay tied if the game somehow skips freeing the player

        private static bool _active, _wasLocked;
        private static float _started;
        private static PlayerController _player;
        private static Vector3 _beam;       // the beam's centre line
        private static float _beamHalf;     // half its width
        private static float _beamBottom, _beamTop;
        private static Vector3 _towardPlayer, _right;

        public static bool Active => _active;

        public static void Begin(CH2SacrificeController scene)
        {
            try
            {
                var tied = scene.m_TiedUpPosition;
                _player = GameManager.Instance != null ? GameManager.Instance.Player : null;
                if (tied == null || _player == null) return;
                var spot = tied.position;
                float ws = VRRig.WorldScale;

                // The nearest plank standing behind the spot.
                MeshRenderer best = null; float bestD = 3f * ws;
                foreach (var r in Resources.FindObjectsOfTypeAll<MeshRenderer>())
                {
                    if (!r.gameObject.scene.IsValid() || !r.gameObject.activeInHierarchy || !r.name.Contains("Plank")) continue;
                    var b = r.bounds;
                    if (b.size.y < b.size.x * 2f) continue; // standing upright, not lying
                    float d = Mathf.Sqrt(b.SqrDistance(spot));
                    if (d < bestD) { bestD = d; best = r; }
                }
                if (best != null)
                {
                    var b = best.bounds;
                    _beam = b.center;
                    _beamHalf = Mathf.Min(b.extents.x, b.extents.z);
                    _beamBottom = b.min.y; _beamTop = b.max.y;
                }
                else
                {
                    _beam = spot - tied.forward * (0.4f * ws);
                    _beamHalf = 0.12f * ws;
                    _beamBottom = spot.y - 10f; _beamTop = spot.y + 10f;
                }
                var toward = spot - _beam; toward.y = 0f;
                _towardPlayer = toward.sqrMagnitude > 1e-6f ? toward.normalized : tied.forward;
                _right = Vector3.Cross(Vector3.up, _towardPlayer).normalized;
                _active = true;
                _wasLocked = false;
                _started = Time.unscaledTime;
            }
            catch (Exception e) { ModLog.Warning($"[VR] Tied up: {e.Message}"); }
        }

        public static void End(string why)
        {
            if (!_active) return;
            _active = false;
            _player = null;
        }

        /// <summary>After the tracked hands are placed: while tied, they are put behind the back on the beam.</summary>
        /// <summary>Ends the tie once the game lets the player move again.</summary>
        public static bool StillTied()
        {
            if (!_active) return false;
            bool locked;
            try { locked = _player != null && (_player.isMoveLocked || _player.isLocked); }
            catch { End("player gone"); return false; }
            if (locked) _wasLocked = true;
            float since = Time.unscaledTime - _started;
            if ((_wasLocked && !locked) || (!_wasLocked && since > 10f) || since > GiveUpSeconds)
            {
                End(_wasLocked && !locked ? "the rope snapped" : "never tied");
                return false;
            }
            return true;
        }

        public static string Describe() => $"beam {_beam} half {_beamHalf:F2} toward player {_towardPlayer}";

        public static void Apply(Transform left, Transform right)
        {
            if (!StillTied()) return;
            if (VRUI.LaserActive) return; // a menu is open: the hands point at it, and go back to the beam after

            float ws = VRRig.WorldScale;
            float y = Mathf.Clamp(VRRig.Head.position.y - HipBelowHeadMetres * ws, _beamBottom + 0.1f * ws, _beamTop - 0.1f * ws);
            var centre = new Vector3(_beam.x, y, _beam.z);
            float side = _beamHalf + 0.035f * ws;
            var back = -_towardPlayer;
            // Each hand on its side of the beam, fingers reaching back around it, palm toward the wood.
            left.SetPositionAndRotation(centre - _right * side + _towardPlayer * (0.05f * ws), Quaternion.LookRotation(back, -_right));
            right.SetPositionAndRotation(centre + _right * side + _towardPlayer * (0.05f * ws), Quaternion.LookRotation(back, _right));
        }
    }
}
