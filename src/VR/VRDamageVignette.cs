using UnityEngine;

namespace BendyVR.VR
{
    /// <summary>
    /// Ink closing in around your view as you take damage. It replaces the game's flat hurt border, follows the game's
    /// own hit count, and costs nothing while you are unhurt.
    /// </summary>
    internal static class VRDamageVignette
    {
        private const int Segments = 72;
        private const float Distance = 1f;       // in front of the eyes; drawn over the world regardless
        private const float FirstHitEdge = 1.2f; // tangent of the clear area's half angle: just inside the lens edge
        private const float LastHitEdge = 0.3f;  // only a small window left
        private const float Softness = 1.5f;     // how far out the ink takes to reach full strength
        private const float FarEdge = 8f;
        private const float CloseInSpeed = 3f;
        private const float RecoverSpeed = 0.5f;
        private const float HitFlinch = 0.12f;   // closes in a little further for a moment on every hit

        private static readonly Color Ink = new Color(0.015f, 0.01f, 0.02f, 1f);

        private static GameObject _go;
        private static Mesh _mesh;
        private static Vector3[] _vertices;
        private static Color[] _colors;
        private static HurtBordersController _source;
        private static float _level, _target;
        private static bool _showing;

        public static void Create()
        {
            _source = null;
            _showing = false;
            _level = _target = 0f;

            _go = new GameObject("BendyVR_DamageVignette");
            Object.DontDestroyOnLoad(_go);
            _go.layer = 0;

            _vertices = new Vector3[(Segments + 1) * 3];
            _colors = new Color[_vertices.Length];
            _mesh = VignetteRing.Build(_go, Segments, _vertices, _colors, 3998);
        }

        /// <summary>The game registered a hit.</summary>
        public static void OnHit(HurtBordersController source)
        {
            if (_go == null || VRRig.Head == null) return;
            _source = source;
            ReadTarget();
            _level = Mathf.Min(1f, Mathf.Max(_level, _target) + HitFlinch);
            if (_showing) return;
            _showing = true;
            _go.transform.SetParent(VRRig.Head, false);
            _go.transform.localPosition = Vector3.zero;
            _go.transform.localRotation = Quaternion.identity;
            _go.SetActive(true);
        }

        private static void ReadTarget()
        {
            _target = 0f;
            if (_source == null) return;
            _target = Mathf.Clamp01((float)_source.m_HitCount / Mathf.Max(1, _source.m_HitMax));
        }

        /// <summary>Per frame, but only does anything while hurt.</summary>
        public static void Update()
        {
            if (!_showing) return;
            ReadTarget();
            if (VRRig.Mode != RigMode.Game) _target = 0f;
            if (VRRig.Head != null && VRDeathTunnel.Inside(VRRig.Head.position)) { _target = 0f; _level = 0f; } // never in the death tunnel
            float speed = _level < _target ? CloseInSpeed : RecoverSpeed;
            _level = Mathf.MoveTowards(_level, _target, speed * Time.unscaledDeltaTime);
            if (_level <= 0f && _target <= 0f)
            {
                _showing = false;
                _go.SetActive(false);
                _go.transform.SetParent(null, false);
                return;
            }
            Build(_level, Time.unscaledTime);
        }

        private static void Build(float level, float time)
        {
            float eased = 1f - (1f - level) * (1f - level);
            float edge = Mathf.Lerp(FirstHitEdge, LastHitEdge, eased);
            float strength = Mathf.Lerp(0.8f, 0.97f, level) * Mathf.Clamp01(level / 0.1f);
            var clear = new Color(Ink.r, Ink.g, Ink.b, 0f);
            var solid = new Color(Ink.r, Ink.g, Ink.b, strength);

            for (int i = 0; i <= Segments; i++)
            {
                float angle = i % Segments * Mathf.PI * 2f / Segments;
                // An uneven, slowly creeping edge, so that it reads as ink rather than a lens.
                float wobble = 1f + 0.08f * Mathf.Sin(3f * angle + 1f + time * 0.35f)
                                  + 0.05f * Mathf.Sin(7f * angle + 2.3f - time * 0.5f)
                                  + 0.03f * Mathf.Sin(13f * angle + 4.1f + time * 0.7f);
                float x = Mathf.Cos(angle), y = Mathf.Sin(angle);
                float inner = edge * wobble, outer = inner * Softness;
                _vertices[i * 3] = new Vector3(x * inner * Distance, y * inner * Distance, Distance);
                _vertices[i * 3 + 1] = new Vector3(x * outer * Distance, y * outer * Distance, Distance);
                _vertices[i * 3 + 2] = new Vector3(x * FarEdge * Distance, y * FarEdge * Distance, Distance);
                _colors[i * 3] = clear;
                _colors[i * 3 + 1] = solid;
                _colors[i * 3 + 2] = solid;
            }
            _mesh.vertices = _vertices;
            _mesh.colors = _colors;
        }

        /// <summary>Developer check: shows one damage level in front of a camera.</summary>
        internal static void Preview(float level, Transform parent)
        {
            if (_go == null) Create();
            _go.transform.SetParent(parent, false);
            _go.transform.localPosition = Vector3.zero;
            _go.transform.localRotation = Quaternion.identity;
            _go.SetActive(level > 0f);
            Build(level, 0f);
        }
    }
}
