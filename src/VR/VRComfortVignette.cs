using UnityEngine;

namespace BendyVR.VR
{
    /// <summary>
    /// Comfort Mode: while a cutscene carries or turns your view, the edges of the view darken (a soft black ring),
    /// which keeps motion you are not making yourself easier to take. Movement Vignette: the same ring, a little
    /// lighter, while you walk with the stick. Nothing is drawn while neither is asked for.
    /// </summary>
    internal static class VRComfortVignette
    {
        private const int Segments = 48;
        private const float Distance = 1f;
        private const float Edge = 0.75f;      // tangent of the clear area's half angle: a slight ring at the edges
        private const float Softness = 1.6f;
        private const float FarEdge = 8f;
        private const float Strength = 0.8f;
        private const float InSpeed = 4f, OutSpeed = 1.5f;
        private const float HoldSeconds = 0.4f; // stays a moment after the motion stops, so short pauses don't flicker it

        private static GameObject _go;
        private static Mesh _mesh;
        private static Color[] _colors;
        private static float _level, _lastMotion = -10f;

        private static void Create()
        {
            _go = new GameObject("BendyVR_ComfortVignette");
            Object.DontDestroyOnLoad(_go);
            var vertices = new Vector3[(Segments + 1) * 3];
            _colors = new Color[vertices.Length];
            for (int i = 0; i <= Segments; i++)
            {
                float angle = i % Segments * Mathf.PI * 2f / Segments;
                float x = Mathf.Cos(angle), y = Mathf.Sin(angle);
                vertices[i * 3] = new Vector3(x * Edge, y * Edge, 1f) * Distance;
                vertices[i * 3 + 1] = new Vector3(x * Edge * Softness, y * Edge * Softness, 1f) * Distance;
                vertices[i * 3 + 2] = new Vector3(x * FarEdge, y * FarEdge, 1f) * Distance;
            }
            _mesh = VignetteRing.Build(_go, Segments, vertices, _colors, 3997);
        }

        private const float WalkingLevel = 0.7f;
        private static float _lastWalk = -10f;

        /// <summary>Per frame, after the view is placed.</summary>
        /// <param name="cutsceneMoving">The game is carrying you (counts with Comfort Mode on).</param>
        /// <param name="walking">You are walking and asked for the movement vignette.</param>
        public static void Update(bool cutsceneMoving, bool walking)
        {
            bool on = VRRig.Mode == RigMode.Game && VRRig.Head != null;
            if (on && cutsceneMoving && VRConfig.ComfortMode.Value) _lastMotion = Time.unscaledTime;
            if (on && walking) _lastWalk = Time.unscaledTime;
            float target = !on ? 0f
                : Time.unscaledTime - _lastMotion < HoldSeconds ? 1f
                : Time.unscaledTime - _lastWalk < HoldSeconds ? WalkingLevel : 0f;
            if (target <= 0f && _level <= 0f) return; // nothing to do while still
            if (_go == null) Create();
            _level = Mathf.MoveTowards(_level, target, (target > _level ? InSpeed : OutSpeed) * Time.unscaledDeltaTime);
            if (_level <= 0f)
            {
                _go.SetActive(false);
                _go.transform.SetParent(null, false);
                return;
            }
            if (_go.transform.parent != VRRig.Head)
            {
                _go.transform.SetParent(VRRig.Head, false);
                _go.transform.localPosition = Vector3.zero;
                _go.transform.localRotation = Quaternion.identity;
            }
            if (!_go.activeSelf) _go.SetActive(true);
            var solid = new Color(0f, 0f, 0f, Strength * _level);
            var clear = new Color(0f, 0f, 0f, 0f);
            for (int i = 0; i <= Segments; i++)
            {
                _colors[i * 3] = clear;
                _colors[i * 3 + 1] = solid;
                _colors[i * 3 + 2] = solid;
            }
            _mesh.colors = _colors;
        }
    }
}
