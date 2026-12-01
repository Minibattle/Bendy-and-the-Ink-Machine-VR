using UnityEngine;

namespace BendyVR.VR
{
    /// <summary>
    /// The eyes are drawn by hand, so the game camera stays disabled and Unity's Camera.main comes back empty. Story
    /// scripts that use it then fail halfway through. This camera answers to Camera.main, follows the head and draws
    /// nothing. Camera shakes aimed at the main camera land here too, so they never shake the player's view.
    /// </summary>
    internal static class VRMainCamera
    {
        private const float LookCosine = 0.3f; // about 70 degrees either side of where the head points

        private static Camera _camera;

        public static Transform Transform => _camera != null ? _camera.transform : null;

        public static void Ensure(Transform parent)
        {
            if (_camera != null) return;

            var go = new GameObject("BendyVR_MainCamera") { tag = "MainCamera" };
            if (parent != null) go.transform.SetParent(parent, false);
            else Object.DontDestroyOnLoad(go);

            var target = new RenderTexture(1, 1, 24, RenderTextureFormat.ARGB32) { name = "BendyVR_MainCameraTarget", hideFlags = HideFlags.DontUnloadUnusedAsset };
            Object.DontDestroyOnLoad(target);

            _camera = go.AddComponent<Camera>();
            _camera.cullingMask = 0;
            _camera.clearFlags = CameraClearFlags.Nothing;
            // The decal system copies this camera's path. It must match the game camera or decals are misplaced.
            _camera.renderingPath = RenderingPath.DeferredShading;
            _camera.depth = -200f;
            _camera.fieldOfView = 110f;
            _camera.useOcclusionCulling = false;
            _camera.allowHDR = false;
            _camera.allowMSAA = false;
            _camera.targetTexture = target;
            SyncDecals();
        }

        /// <summary>Tells the decal system which rendering path to use now that a main camera exists.</summary>
        public static void SyncDecals()
        {
            try { DynamicDecals.system?.UpdateRenderingPath(); }
            catch (System.Exception e) { ModLog.Warning($"[VR] Decals: {e.Message}"); }
        }

        /// <summary>For testing the decal system's two rendering paths.</summary>
        internal static void SetPath(RenderingPath path)
        {
            if (_camera == null) return;
            _camera.renderingPath = path;
            SyncDecals();
        }

        /// <summary>
        /// Story scripts ask Unity whether an object is on screen, which hand-drawn eyes do not answer. When the player
        /// is facing the object, a one-pixel draw of its layer makes Unity report it as visible for this frame.
        /// </summary>
        public static void MakeVisibleIfFaced(Renderer renderer)
        {
            if (_camera == null || renderer == null) return;
            var t = _camera.transform;
            var to = renderer.bounds.center - t.position;
            if (Vector3.Dot(t.forward, to.normalized) < LookCosine) return;

            _camera.cullingMask = 1 << renderer.gameObject.layer;
            _camera.Render();
            _camera.cullingMask = 0;
        }
    }
}
