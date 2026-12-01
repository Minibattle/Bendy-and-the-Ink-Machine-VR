using System;
using System.Collections.Generic;
using UnityEngine;

namespace BendyVR.VR
{
    /// <summary>
    /// The ink figures (the Lost Ones) standing about as set-dressing: each a 12,000-point body on 73 bones, skinned
    /// anew every frame for each eye. Chapter 5's final arena stands 49 of them; chapter 4's Holding Room 44, every one
    /// playing an idle loop (sitting, shy, shivering, crying). With "VR Optimizations" on they are drawn from a fixed copy
    /// of their pose instead: measured in the Holding Room at Medium, the GPU's work for both eyes fell from 8.7 to
    /// 5.4 ms. Turning it off puts them back as they were.
    /// <list type="bullet">
    /// <item>Figures with no animation of their own standing among a level's props.</item>
    /// <item>Figures playing one of the idle loops, wherever they stand. Ones the story moves (the one banging on the vent
    /// wall, the one on the stairs) and enemies are never touched.</item>
    /// </list>
    /// A figure is frozen once it has been showing for a moment, so its idle loop has put it in its pose.
    /// </summary>
    internal static class VRPerformance
    {
        private const float SettleSeconds = 1f;
        private const float CheckSeconds = 0.5f;
        private static readonly string[] IdleLoops = { "Sitting", "Idle", "Shy", "Shivering", "Crying" };

        private sealed class Figure
        {
            public SkinnedMeshRenderer R;
            public Animator Anim;
            public bool AnimWasOn;
            public GameObject Posed;
            public float ShownSince = -1f;
        }

        private static readonly List<Figure> Figures = new List<Figure>();
        private static float _nextCheck;

        public static int OnSceneLoaded(UnityEngine.SceneManagement.Scene scene)
        {
            int found = 0;
            try
            {
                Figures.RemoveAll(f => f.R == null);
                foreach (var root in scene.GetRootGameObjects())
                    foreach (var r in root.GetComponentsInChildren<SkinnedMeshRenderer>(true))
                    {
                        if (r == null || r.sharedMesh == null || !r.sharedMesh.name.StartsWith("LostOne_Mesh")) continue;
                        if (Figures.Exists(f => f.R != null && f.R.Pointer == r.Pointer)) continue;
                        if (!Candidate(r)) continue;
                        Figures.Add(new Figure { R = r, Anim = r.GetComponentInParent<Animator>() });
                        found++;
                    }
            }
            catch (Exception e) { ModLog.Warning($"[VR] Scene performance: {e.Message}"); }
            if (found > 0) ModLog.Msg($"[VR] Ink figures: {found} can be drawn from a fixed pose ({scene.name}).");
            _nextCheck = 0f;
            return found;
        }

        /// <summary>Freezes or unfreezes the figures as the setting says; a twice-a-second look, cheap.</summary>
        public static void Update()
        {
            if (Time.unscaledTime < _nextCheck || Figures.Count == 0) return;
            _nextCheck = Time.unscaledTime + CheckSeconds;
            bool on = VRConfig.VRPerformance.Value;
            int frozen = 0, thawed = 0;
            for (int i = Figures.Count - 1; i >= 0; i--)
            {
                var f = Figures[i];
                try
                {
                    if (f.R == null) { Figures.RemoveAt(i); continue; }
                    if (!on) { if (f.Posed != null) { Thaw(f); thawed++; } f.ShownSince = -1f; continue; }
                    if (f.Posed != null) continue;
                    if (!f.R.gameObject.activeInHierarchy) { f.ShownSince = -1f; continue; }
                    if (f.ShownSince < 0f) { f.ShownSince = Time.unscaledTime; continue; }
                    if (Time.unscaledTime - f.ShownSince < SettleSeconds) continue;
                    if (Freeze(f)) frozen++;
                }
                catch { Figures.RemoveAt(i); }
            }
        }

        /// <summary>Set-dressing: no enemy behind it, and either still among the props or playing an idle loop.</summary>
        private static bool Candidate(SkinnedMeshRenderer r)
        {
            bool props = false;
            for (var p = r.transform; p != null; p = p.parent)
            {
                if (p.GetComponent<Ai.BaseAiController>() != null) return false;
                if (p.name == "Props") props = true;
            }
            var anim = r.GetComponentInParent<Animator>();
            var controller = anim != null ? anim.runtimeAnimatorController : null;
            if (controller != null)
            {
                string n = controller.name;
                if (!n.StartsWith("LostOnes_")) return false;
                foreach (var loop in IdleLoops) if (n.IndexOf(loop, StringComparison.OrdinalIgnoreCase) >= 0) return true;
                return false; // a story animation (banging on the vent wall)
            }
            var legacy = r.GetComponentInParent<Animation>();
            if (legacy != null && legacy.enabled && legacy.GetClipCount() > 0) return false;
            return props; // standing still among the props
        }

        /// <summary>The figure as it stands now, drawn as a plain mesh; the skinned one is switched off.</summary>
        private static bool Freeze(Figure f)
        {
            try
            {
                var r = f.R;
                PoseNow(f);
                var mesh = new Mesh { name = r.sharedMesh.name + "_Posed" };
                r.BakeMesh(mesh); // in its own space without its scale: the copy sits under it and takes the scale from there
                mesh.RecalculateBounds();
                var go = new GameObject("BendyVR_Posed");
                go.layer = r.gameObject.layer;
                go.transform.SetParent(r.transform, false);
                go.AddComponent<MeshFilter>().sharedMesh = mesh;
                var m = go.AddComponent<MeshRenderer>();
                m.sharedMaterials = r.sharedMaterials;
                m.shadowCastingMode = r.shadowCastingMode;
                m.receiveShadows = r.receiveShadows;
                m.lightProbeUsage = r.lightProbeUsage;
                // Lit and shining as the figure itself: its reflections (the ink's gloss), where it samples light from,
                // and its own material values (the glowing eyes).
                m.reflectionProbeUsage = r.reflectionProbeUsage;
                m.probeAnchor = r.probeAnchor; // none: lit from the middle of its body, as the figure is (its feet were dull and red)
                if (r.HasPropertyBlock()) { var block = new MaterialPropertyBlock(); r.GetPropertyBlock(block); m.SetPropertyBlock(block); }
                r.enabled = false;
                f.Posed = go;
                if (f.Anim != null) { f.AnimWasOn = f.Anim.enabled; f.Anim.enabled = false; } // nothing left for it to move
                return true;
            }
            catch { return false; }
        }

        /// <summary>
        /// The game only animates a figure some camera can see: one that came into its section behind you still stood in
        /// its T-pose. Its idle loop is played once whatever it is seen by, so it is frozen in a pose of its own.
        /// </summary>
        private static void PoseNow(Figure f)
        {
            var anim = f.Anim;
            if (anim == null || !anim.isActiveAndEnabled || anim.runtimeAnimatorController == null) return;
            var culling = anim.cullingMode;
            try
            {
                anim.cullingMode = AnimatorCullingMode.AlwaysAnimate;
                anim.Update(0.5f); // into its loop, not on its very first frame
            }
            catch { }
            finally { try { anim.cullingMode = culling; } catch { } }
        }

        private static void Thaw(Figure f)
        {
            try
            {
                var mf = f.Posed.GetComponent<MeshFilter>();
                if (mf != null && mf.sharedMesh != null) UnityEngine.Object.Destroy(mf.sharedMesh);
                UnityEngine.Object.Destroy(f.Posed);
            }
            catch { }
            f.Posed = null;
            try { f.R.enabled = true; if (f.Anim != null) f.Anim.enabled = f.AnimWasOn; } catch { }
        }

        internal static string DebugState()
        {
            int frozen = 0, alive = 0;
            foreach (var f in Figures) { if (f.R == null) continue; alive++; if (f.Posed != null) frozen++; }
            return $"{alive} figures, {frozen} frozen";
        }
    }
}
