using System;
using System.Collections.Generic;
using UnityEngine;

namespace BendyVR.VR
{
    /// <summary>
    /// Chapter 5's boat. Its control console (terminal, throttle, engine button, lamp) does not stop the player's body
    /// or head, so you can stand right at it to press the button and pull the throttle; hands still touch it. While you
    /// ride it, the view turns with the boat and stays with your body: the game's camera moves in the moments on the
    /// way (the hand grabbing the boat, being set down at the end) are not followed.
    /// </summary>
    internal static class VRBoat
    {
        // The console's parts, measured in game: Content/Model/Model_Boat_Terminal, Content/Lever/Model_Lever_Light (and
        // its Lever_Light), Content/PowerButton/FlowPanelBase_Button, Content/Lighting/TerminalLight/BendyLightFixture.
        private static readonly string[] ConsoleParts =
            { "Model_Boat_Terminal", "Model_Lever_Light", "Lever_Light", "FlowPanelBase_Button", "BendyLightFixture" };

        private static readonly List<CH5DemonWorthy> Boats = new List<CH5DemonWorthy>();
        private static readonly List<Collider> Console = new List<Collider>();
        private static readonly HashSet<IntPtr> ConsoleIds = new HashSet<IntPtr>();
        private static IntPtr _ignoredFor;
        private static float _nextIgnore;

        public static bool HasConsole => ConsoleIds.Count > 0;
        public static bool IsConsole(Collider c) => c != null && (ConsoleIds.Contains(c.Pointer) || (_wallOpen && WallIds.Contains(c.Pointer)));

        public static void Register(CH5DemonWorthy boat)
        {
            if (boat == null) return;
            try
            {
                foreach (var b in Boats) if (b != null && b.Pointer == boat.Pointer) return;
                Boats.Add(boat);
                int n = 0;
                foreach (var c in ((Component)boat).GetComponentsInChildren<Collider>(true))
                {
                    if (c.isTrigger || Array.IndexOf(ConsoleParts, c.name) < 0 || !ConsoleIds.Add(c.Pointer)) continue;
                    Console.Add(c);
                    n++;
                }
                _ignoredFor = IntPtr.Zero;
                ModLog.Msg($"[VR] Boat: {n} console parts let the player stand right at them.");
            }
            catch (Exception e) { ModLog.Warning($"[VR] Boat: {e.Message}"); }
        }

        public static void OnSceneUnloaded()
        {
            Boats.RemoveAll(b => { try { return b == null || ((Component)b).gameObject == null; } catch { return true; } });
            Console.RemoveAll(c => { try { return c == null || c.gameObject == null; } catch { return true; } });
            ConsoleIds.Clear();
            foreach (var c in Console) ConsoleIds.Add(c.Pointer);
            _ignoredFor = IntPtr.Zero;
        }

        // The harbour's invisible wall behind the boat at the dock (Section_Controllers/BoatBackBlocker): it stands in the
        // world, not on the boat, so when the boat sets off it slides in over the back half of the deck (measured: from
        // 6 m behind the deck's middle to half a metre) and shoves Henry forward into the corner by the console, straight
        // back there after a recentre too. In the game Henry is locked at the console for the ride. It stays solid at the
        // dock and lets the player by while the boat carries him; the boat's own box around its deck still keeps him aboard.
        private static readonly List<Collider> Wall = new List<Collider>();
        private static readonly HashSet<IntPtr> WallIds = new HashSet<IntPtr>();
        private static bool _wallOpen, _wallLooked;

        /// <summary>Opens the dock's wall to the player while the boat carries him, and closes it again after (each frame, cheap).</summary>
        public static void OpenDockWall(bool riding, CharacterController body)
        {
            if (riding == _wallOpen) return;
            _wallOpen = riding;
            try
            {
                if (riding && !_wallLooked)
                {
                    _wallLooked = true;
                    var go = GameObject.Find("BoatBackBlocker");
                    if (go != null) foreach (var c in go.GetComponentsInChildren<Collider>(true)) if (!c.isTrigger && WallIds.Add(c.Pointer)) Wall.Add(c);
                }
                if (body != null) foreach (var c in Wall) if (c != null) Physics.IgnoreCollision(body, c, riding);
            }
            catch { /* gone with its scene */ }
        }

        /// <summary>Keeps the player's body from bumping the console (switching a collider off and on forgets this, so it is renewed).</summary>
        public static void Update()
        {
            if (Console.Count == 0 || Time.unscaledTime < _nextIgnore) return;
            _nextIgnore = Time.unscaledTime + 1f;
            try
            {
                var player = GameManager.Instance?.Player;
                if (player == null) return;
                var body = ((Component)player).GetComponent<CharacterController>();
                if (body == null) return;
                foreach (var c in Console)
                    if (c != null && c.enabled && c.gameObject.activeInHierarchy) Physics.IgnoreCollision(body, c, true);
                if (_wallOpen) foreach (var c in Wall) if (c != null && c.enabled && c.gameObject.activeInHierarchy) Physics.IgnoreCollision(body, c, true);
                if (_ignoredFor != body.Pointer) { _ignoredFor = body.Pointer;  }
            }
            catch { /* gone with its scene */ }
        }

        /// <summary>
        /// The boat carrying the player: the game puts Henry inside the boat's content when the throttle is pulled
        /// (measured), and locks his walking. In VR you walk about the boat freely while it goes.
        /// </summary>
        public static Transform Carrying(Transform player)
        {
            foreach (var b in Boats)
            {
                try
                {
                    if (b == null || !((Component)b).gameObject.activeInHierarchy) continue;
                    var content = b.m_Content != null ? b.m_Content : ((Component)b).transform;
                    if (player.IsChildOf(content)) return content;
                }
                catch { /* gone */ }
            }
            return null;
        }

        /// <summary>The middle of the deck, in the boat's content: where Henry stands on it (measured), clear of the console.</summary>
        private static readonly Vector3 DeckMiddle = new Vector3(0f, 2.3f, 0f);

        /// <summary>
        /// While the boat carries the player (from the throttle to the ride's end), puts him back in the middle of its
        /// deck facing the bow: recentring is the way back aboard after falling off or getting stuck.
        /// </summary>
        public static bool PutAboard(Transform player, CharacterController cc)
        {
            var content = Carrying(player);
            if (content == null) return false;
            bool was = cc != null && cc.enabled;
            if (cc != null) cc.enabled = false;
            player.position = content.TransformPoint(DeckMiddle);
            var fwd = content.forward; fwd.y = 0f;
            if (fwd.sqrMagnitude > 1e-4f) player.rotation = Quaternion.LookRotation(fwd);
            if (cc != null) cc.enabled = was;
            Physics.SyncTransforms(); // its physics there too, or the next move set out from where it was
            return true;
        }

        /// <summary>The boat the player stands in, if any (inside its outer collision box).</summary>
        public static Transform Riding(Vector3 feet)
        {
            foreach (var b in Boats)
            {
                try
                {
                    if (b == null || !((Component)b).gameObject.activeInHierarchy || b.m_ExteriorCollider == null) continue;
                    var box = b.m_ExteriorCollider.GetComponent<BoxCollider>();
                    if (box == null) continue;
                    var p = box.transform.InverseTransformPoint(feet) - box.center;
                    var half = box.size * 0.5f + Vector3.one * 0.5f;
                    if (Mathf.Abs(p.x) <= half.x && Mathf.Abs(p.y) <= half.y + 2f && Mathf.Abs(p.z) <= half.z)
                        return b.m_Content != null ? b.m_Content : ((Component)b).transform;
                }
                catch { /* gone */ }
            }
            return null;
        }

        /// <summary>A sphere cast for something thrown: the boat stops it like anything else.</summary>
        public static bool CastThrown(Vector3 from, float radius, Vector3 dir, float distance, int mask, QueryTriggerInteraction triggers, out RaycastHit hit) =>
            Physics.SphereCast(from, radius, dir, out hit, distance, mask, triggers);

        /// <summary>A sphere cast that goes through the console (for the head and body): the nearest other hit.</summary>
        public static bool CastPastConsole(Vector3 from, float radius, Vector3 dir, float distance, int mask, out RaycastHit hit) =>
            CastSkipping(from, radius, dir, distance, mask, QueryTriggerInteraction.Ignore, out hit);

        /// <summary>
        /// Casts, and on hitting a part to be passed carries on from just beyond that point. (The "all hits" casts fill
        /// a copy of the list in the game, never the mod's own, so every hit came back empty and thrown weapons went
        /// through everything.)
        /// </summary>
        private static bool CastSkipping(Vector3 from, float radius, Vector3 dir, float distance, int mask, QueryTriggerInteraction triggers, out RaycastHit hit)
        {
            float travelled = 0f;
            for (int pass = 0; pass < 4; pass++)
            {
                if (!Physics.SphereCast(from + dir * travelled, radius, dir, out hit, distance - travelled, mask, triggers)) return false;
                bool skip = IsConsole(hit.collider);
                if (!skip) { hit.distance += travelled; return true; }
                travelled += hit.distance + radius * 2f + 0.01f; // past it, and starting inside it is ignored
                if (travelled >= distance) return false;
            }
            hit = default;
            return false;
        }
    }
}
