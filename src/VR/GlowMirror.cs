using System.Collections.Generic;
using UnityEngine;

namespace BendyVR.VR
{
    /// <summary>
    /// The mod draws some things in place of the game's own (the lever on a save station, a wheel fitted to its valve);
    /// the game lights up only its own part when you can use it. This lights the stand-in along with it: the game's
    /// highlight values are copied across whenever they change.
    /// </summary>
    internal static class GlowMirror
    {
        // Hover glow, its strength, and the "you can use this" shimmer the game pulses on things waiting for you.
        private static readonly string[] Values = { "_Highlight", "_HighlightStrength", "_HighlightPower", "_Shimmer", "_ExtraGlow" };
        private const string SolidShader = "Meatly Shaders/Surfaces/Diffuse Highlight";

        private static Shader _solid;

        /// <summary>The game's solid highlight shader (a slot's own may be a see-through ghost of what goes in it).</summary>
        private static Shader Solid(Shader fallback)
        {
            if (_solid != null) return _solid;
            _solid = Shader.Find(SolidShader);
            if (_solid == null)
                foreach (var m in Resources.FindObjectsOfTypeAll<Material>())
                    if (m != null && m.shader != null && m.shader.name == SolidShader) { _solid = m.shader; break; }
            return _solid != null ? _solid : fallback;
        }

        private sealed class Link
        {
            public Renderer From;
            public List<Material> To = new List<Material>();
            public readonly float[] Last = { -1f, -1f, -1f, -1f, -1f }; // one for each of Values
        }

        private static readonly List<Link> Links = new List<Link>();

        /// <summary>The renderers the game lights for this interactable.</summary>
        public static List<Renderer> GameParts(Interactable i)
        {
            var list = new List<Renderer>();
            try
            {
                var rs = i != null ? i.m_HighlightMeshRenderers : null;
                if (rs != null) for (int k = 0; k < rs.Count; k++) if (rs[k] != null) list.Add(rs[k]);
            }
            catch { }
            return list;
        }

        /// <summary>Lights these renderers whenever the game lights the first of its own that can light.</summary>
        public static void Add(IList<Renderer> gameParts, IEnumerable<Renderer> standIns)
        {
            try
            {
                Renderer from = null;
                if (gameParts != null)
                    foreach (var r in gameParts)
                        if (r != null && r.sharedMaterial != null && r.sharedMaterial.HasProperty("_Highlight")) { from = r; break; }
                if (from == null) { ModLog.Warning("[VR] Glow: the game part has no highlight to follow."); return; }
                var link = new Link { From = from };
                foreach (var r in standIns)
                {
                    if (r == null) continue;
                    var mats = r.materials; // its own copies, lit on their own
                    foreach (var m in mats)
                    {
                        if (m == null) continue;
                        if (!m.HasProperty("_Highlight")) m.shader = Solid(from.sharedMaterial.shader); // the game's highlight shader
                        link.To.Add(m);
                    }
                }
                if (link.To.Count > 0) Links.Add(link);
            }
            catch (System.Exception e) { ModLog.Warning($"[VR] Glow: {e.Message}"); }
        }

        public static void Update()
        {
            for (int i = Links.Count - 1; i >= 0; i--)
            {
                var l = Links[i];
                try
                {
                    if (l.From == null) { Links.RemoveAt(i); continue; }
                    var src = l.From.sharedMaterial;
                    if (src == null) continue;
                    for (int k = 0; k < Values.Length; k++)
                    {
                        if (!src.HasProperty(Values[k])) continue;
                        float v = src.GetFloat(Values[k]);
                        if (v == l.Last[k]) continue;
                        l.Last[k] = v;
                        foreach (var m in l.To) if (m != null) m.SetFloat(Values[k], v);
                    }
                }
                catch { Links.RemoveAt(i); /* gone with its scene */ }
            }
        }

        /// <summary>For tests: the stand-ins' highlight, and the game part's.</summary>
        public static string DebugState()
        {
            var sb = new System.Text.StringBuilder();
            foreach (var l in Links)
                try { sb.Append($"[{l.From.name} glow {l.From.sharedMaterial.GetFloat("_Highlight"):F0}/shimmer {l.From.sharedMaterial.GetFloat("_Shimmer"):F0} -> {(l.To.Count > 0 ? l.To[0].GetFloat("_Highlight").ToString("F0") + "/" + l.To[0].GetFloat("_Shimmer").ToString("F0") + " " + l.To[0].shader.name : "-")}] "); } catch { }
            return sb.ToString();
        }
    }
}
