using System.Collections.Generic;
using UnityEngine;

namespace BendyVR.VR
{
    /// <summary>
    /// The ink tunnel you walk after dying. The game's colour effect lifts the empty dark around the tunnel to a flat
    /// grey; on a screen its death effect hides that, but in a headset you can turn round and it was all there behind
    /// you (and showed through the damage vignette). In the tunnel that colour effect is off, so the dark is black with
    /// the light ahead as the game draws it, and the damage vignette is not shown.
    /// </summary>
    internal static class VRDeathTunnel
    {
        private static readonly List<Bounds> Tunnels = new List<Bounds>();
        private static Behaviour _lift; // the effect kept off while in the tunnel
        // The game switches this effect on only while its red vision effect plays, and off when it ends. Leaving the
        // tunnel puts it back the way the game last asked for, never simply on: switching it on after the game had
        // turned it off left the red glitch on for good.
        private static bool _gameWantsIt;

        /// <summary>The game turned its vision effect on or off.</summary>
        public static void NoteVision(int mode) => _gameWantsIt = mode != 0;

        public static void Register(DeathController death)
        {
            try
            {
                if (death == null) return;
                var all = new Bounds();
                bool any = false;
                foreach (var r in ((Component)death).GetComponentsInChildren<Renderer>(true))
                {
                    if (!any) { all = r.bounds; any = true; } else all.Encapsulate(r.bounds);
                }
                if (!any) return;
                all.Expand(1f);
                Tunnels.RemoveAll(b => b.center == all.center);
                Tunnels.Add(all);
            }
            catch (System.Exception e) { ModLog.Warning($"[VR] Death tunnel: {e.Message}"); }
        }

        /// <summary>The head is inside a death tunnel.</summary>
        public static bool Inside(Vector3 p)
        {
            for (int i = 0; i < Tunnels.Count; i++) if (Tunnels[i].Contains(p)) return true;
            return false;
        }

        /// <summary>Per frame: only a bounds check unless you are in the tunnel.</summary>
        public static void Update()
        {
            if (Tunnels.Count == 0 && _lift == null) return;
            bool inside = VRRig.Head != null && Inside(VRRig.Head.position);
            if (inside)
            {
                try
                {
                    if (_lift == null)
                    {
                        var cam = GameManager.Instance?.GameCamera?.Camera;
                        _lift = cam != null ? cam.GetComponent<AmplifyPostProcess>() : null;
                    }
                    if (_lift != null && _lift.enabled) _lift.enabled = false; // the game may switch it on again inside
                    VRCustomHand.SetWhite(true);
                }
                catch { _lift = null; }
            }
            else if (_lift != null)
            {
                try { _lift.enabled = _gameWantsIt; } catch { }
                _lift = null;
                VRCustomHand.SetWhite(false);
            }
            else VRCustomHand.SetWhite(false);
        }
    }
}
