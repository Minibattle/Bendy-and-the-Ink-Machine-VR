using System;
using System.Collections.Generic;
using TMG.UI.Controls;
using UnityEngine;
using UnityEngine.EventSystems;
using UnityEngine.Rendering;
using UnityEngine.UI;

namespace BendyVR.VR
{
    internal enum PanelMode { Hud, World, Pause }

    /// <summary>
    /// All game UI is redirected to one UI camera rendering into a texture, shown on a quad in the
    /// world. Menus are operated with a smoothed laser pointer from the dominant hand.
    /// </summary>
    internal static class VRUI
    {
        public const int UiLayer = 5;

        private static Camera _uiCam;
        private static RenderTexture _uiRt;
        private static Transform _panel;
        private static Material _panelMat;
        private static float _panelAspect; // height / width
        private static float _panelWidth = 1f;
        private static Rect _crop = new Rect(0, 0, 1, 1);

        private static Transform _laser, _dot;
        private static Material _laserMat;

        private static PanelMode _mode = PanelMode.Hud;
        public static bool LaserActive => _mode != PanelMode.Hud;

        // Smoothed pointer
        private static Vector3 _ptrPos;
        private static Quaternion _ptrRot = Quaternion.identity;
        private static bool _ptrInit;

        // Button cache, refreshed on events and every half second while the laser is up
        private static readonly List<BaseUIButton> Buttons = new List<BaseUIButton>(64);
        private static readonly List<RectTransform> ButtonRects = new List<RectTransform>(64);
        // An option's arrows, and the row they belong to. The game shows the arrows while the pointer is on the row
        // and hides them when it leaves; going from the row onto an arrow counted as leaving, so the arrows hid
        // and only the first press (on the list from before) got through.
        private static readonly Dictionary<IntPtr, BaseUIButton> RowOfArrow = new Dictionary<IntPtr, BaseUIButton>();
        private static float _nextButtonRefresh;
        private static BaseUIButton _hovered, _pressed;
        private static PointerEventData _ped;

        private static readonly HashSet<int> ConvertedCanvases = new HashSet<int>();
        private static readonly List<Canvas> Canvases = new List<Canvas>();

        // Desktop mirror
        private static RawImage _mirror;
        private static int _mirrorW, _mirrorH;
        private static int _mirrorCanvasId;

        public static void Create()
        {
            ConvertedCanvases.Clear();
            Staged.Clear();
            StagedIds.Clear();
            Canvases.Clear();
            Buttons.Clear();
            ButtonRects.Clear();
            _hovered = _pressed = null;
            _ped = null;
            _loading = false;
            _title = null;
            _titleUp = false;

            int w = Mathf.Clamp(VRConfig.UiTextureWidth.Value, 640, 4096);
            int h = Mathf.Clamp(VRConfig.UiTextureHeight.Value, 360, 4096);
            _panelAspect = (float)h / w;

            _uiRt = new RenderTexture(w, h, 24, RenderTextureFormat.ARGB32) { name = "BendyVR_UI", useMipMap = false, hideFlags = HideFlags.DontUnloadUnusedAsset };
            _uiRt.Create();
            UnityEngine.Object.DontDestroyOnLoad(_uiRt);

            var camGo = new GameObject("BendyVR_UICamera");
            UnityEngine.Object.DontDestroyOnLoad(camGo);
            camGo.transform.position = new Vector3(0, -5000, 0);
            _uiCam = camGo.AddComponent<Camera>();
            _uiCam.orthographic = true;
            _uiCam.cullingMask = 1 << UiLayer;
            _uiCam.clearFlags = CameraClearFlags.SolidColor;
            _uiCam.backgroundColor = new Color(0, 0, 0, 0);
            _uiCam.targetTexture = _uiRt;
            _uiCam.depth = -50;
            _uiCam.nearClipPlane = 0.01f;
            _uiCam.farClipPlane = 50f;
            _uiCam.useOcclusionCulling = false;
            _uiCam.allowHDR = false;
            _uiCam.allowMSAA = false;
            _uiCam.enabled = false; // drawn by RenderPanels right before the eyes, so nothing shows a frame late

            var shader = Shader.Find("UI/Default");

            // Panel
            _panelMat = DrawnOverWorld(new Material(shader) { mainTexture = _uiRt, renderQueue = 4000 });
            _panel = MakePrimitive(PrimitiveType.Quad, "BendyVR_UIPanel", _panelMat).transform;

            // Laser + dot
            _laserMat = DrawnOverWorld(new Material(shader) { color = new Color(1f, 0.82f, 0.45f, 0.85f), renderQueue = 4001 });
            _laser = MakePrimitive(PrimitiveType.Cube, "BendyVR_Laser", _laserMat).transform;
            _dot = MakePrimitive(PrimitiveType.Sphere, "BendyVR_LaserDot", _laserMat).transform;
            _dot.localScale = Vector3.one * 0.012f;
            _laser.gameObject.SetActive(false);
            _dot.gameObject.SetActive(false);

            // Drawn over the world and under the panel, standing in for the headset fade behind a chapter title.
            _backdropMat = DrawnOverWorld(new Material(shader) { color = new Color(0f, 0f, 0f, 0f), renderQueue = 3999 });
            _backdrop = MakePrimitive(PrimitiveType.Quad, "BendyVR_TitleBackdrop", _backdropMat).transform;
            _backdrop.gameObject.SetActive(false);

            // The headset fade drawn in the scene as well, just in front of the eyes: some headsets (Steam Frame)
            // never showed the compositor's fade, so cutscenes that cut to black stayed visible. Under the panel, so
            // subtitles still read over black.
            _veilMat = DrawnOverWorld(new Material(shader) { color = new Color(0f, 0f, 0f, 0f), renderQueue = 3998 });
            _veil = MakePrimitive(PrimitiveType.Quad, "BendyVR_FadeVeil", _veilMat).transform;
            _veil.gameObject.SetActive(false);

            VRDamageVignette.Create();
            CreateStage();
            CreateMirror();
            ConvertAllCanvases();
        }

        /// <summary>Drawn over everything already in the eyes, whatever is nearer.</summary>
        private static Material DrawnOverWorld(Material m)
        {
            m.SetInt("unity_GUIZTestMode", (int)CompareFunction.Always);
            return m;
        }

        /// <summary>Stretches a picture over this part of the window, with no margins.</summary>
        private static void Stretch(RectTransform rt, Vector2 min, Vector2 max)
        {
            rt.anchorMin = min; rt.anchorMax = max;
            rt.offsetMin = Vector2.zero; rt.offsetMax = Vector2.zero;
        }

        private static GameObject MakePrimitive(PrimitiveType type, string name, Material mat)
        {
            var go = GameObject.CreatePrimitive(type);
            go.name = name;
            UnityEngine.Object.Destroy(go.GetComponent<Collider>());
            UnityEngine.Object.DontDestroyOnLoad(go);
            var r = go.GetComponent<MeshRenderer>();
            r.sharedMaterial = mat;
            r.shadowCastingMode = ShadowCastingMode.Off;
            r.receiveShadows = false;
            go.layer = 0;
            return go;
        }

        private static void CreateMirror()
        {
            var go = new GameObject("BendyVR_Mirror");
            UnityEngine.Object.DontDestroyOnLoad(go);
            var canvas = go.AddComponent<Canvas>();
            canvas.renderMode = RenderMode.ScreenSpaceOverlay;
            canvas.sortingOrder = short.MaxValue;
            _mirrorCanvasId = canvas.GetInstanceID(); // never redirect our own mirror

            var imgGo = new GameObject("Image");
            imgGo.transform.SetParent(go.transform, false);
            _mirror = imgGo.AddComponent<RawImage>();
            _mirror.texture = VRRig.RightEyeTexture;
            _mirror.raycastTarget = false;
            var rt = _mirror.rectTransform;
            Stretch(rt, Vector2.zero, Vector2.one);

            var leftGo = new GameObject("LeftHalf");
            leftGo.transform.SetParent(go.transform, false);
            _mirrorLeft = leftGo.AddComponent<RawImage>();
            _mirrorLeft.texture = VRRig.LeftEyeTexture;
            _mirrorLeft.raycastTarget = false;
            leftGo.SetActive(false);
            go.SetActive(VRConfig.DesktopMirror.Value);
            BlendSlices.Clear(); // the old ones went with the old window
            try { UpdateMirrorCrop(); }
            catch (Exception e) { ModLog.Warning($"[VR] Desktop window: {e.Message}"); }
        }

        private static RawImage _mirrorLeft;
        private static readonly List<RawImage> BlendSlices = new List<RawImage>();
        private const int BlendSliceCount = 8;
        private const float BlendBand = 0.12f; // tangent units: how far into the right eye's view the left eye fades out

        /// <summary>The eye images were rebuilt: point the desktop window at the new ones.</summary>
        public static void RebindMirror()
        {
            if (_mirror != null) _mirror.texture = VRRig.RightEyeTexture;
            if (_mirrorLeft != null) _mirrorLeft.texture = VRRig.LeftEyeTexture;
            UpdateMirrorCrop();
        }

        /// <summary>
        /// The desktop window shows the right eye, cropped to fill the window. With "Merge Eyes" on it shows a wider
        /// view the way SteamVR's "both eyes, right dominant" view does: everything the right eye sees comes from the
        /// right eye, and only the strip at the far left that the right eye cannot see is filled in from the left eye.
        /// </summary>
        public static void UpdateMirrorCrop()
        {
            if (_mirror == null) return;
            _mirrorW = Screen.width; _mirrorH = Screen.height;
            float winAspect = (float)Mathf.Max(1, _mirrorW) / Mathf.Max(1, _mirrorH);
            var rightRt = _mirror.rectTransform;
            _mirror.texture = VRRig.RightEyeTexture;

            if (!VRMergeEyes.Enabled)
            {
                if (_mirrorLeft != null) _mirrorLeft.gameObject.SetActive(false);
                foreach (var slice in BlendSlices) if (slice != null) slice.gameObject.SetActive(false);
                Stretch(rightRt, Vector2.zero, Vector2.one);
                float eyeAspect = (float)VRSystem.EyeWidth / Mathf.Max(1, VRSystem.EyeHeight);
                // Crop the eye texture to fill the window, keeping its middle.
                if (eyeAspect > winAspect)
                {
                    float w = winAspect / eyeAspect;
                    _mirror.uvRect = new Rect((1 - w) * 0.5f, 0, w, 1);
                }
                else
                {
                    float h = eyeAspect / winAspect;
                    _mirror.uvRect = new Rect(0, (1 - h) * 0.5f, 1, h);
                }
                return;
            }

            // Heights and widths here are in the terms each eye's own projection was built from (VRSystem.BuildProjection
            // maps z..w to the bottom..top of the picture), so a point lands where that eye really drew it. Reading the
            // heights the other way round put the joined view a little higher or lower than the eyes themselves.
            VRSystem.GetEyeTangents(out var l, out var r);
            float left = l.x, right = r.y;                   // the outermost edges either eye sees
            float low = Mathf.Max(l.z, r.z), high = Mathf.Min(l.w, r.w);
            float width = right - left, height = high - low;
            float visW = width, visH = height;
            if (width / height > winAspect) visW = height * winAspect; // trim the sides
            else visH = width / winAspect;                             // trim top and bottom
            float xc = (left + right) * 0.5f, yc = (low + high) * 0.5f;
            float x0 = xc - visW * 0.5f, x1 = xc + visW * 0.5f, y0 = yc - visH * 0.5f, y1 = yc + visH * 0.5f;

            float V(float y, Vector4 e) => (y - e.z) / (e.w - e.z);
            float U(float x, Vector4 e) => (x - e.x) / (e.y - e.x);

            // The join sits where the right eye's view ends on the left, out at the edge of the picture.
            float seam = Mathf.Clamp(r.x, x0, x1);
            float split = (seam - x0) / Mathf.Max(1e-4f, x1 - x0);

            _mirrorLeft.texture = VRRig.LeftEyeTexture;
            _mirrorLeft.gameObject.SetActive(split > 0.001f);
            var leftRt = _mirrorLeft.rectTransform;
            Stretch(leftRt, Vector2.zero, new Vector2(split, 1f));
            _mirrorLeft.uvRect = Rect.MinMaxRect(U(x0, l), V(y0, l), U(seam, l), V(y1, l));

            Stretch(rightRt, new Vector2(split, 0f), Vector2.one);
            _mirror.uvRect = Rect.MinMaxRect(U(seam, r), V(y0, r), U(x1, r), V(y1, r));

            // Past the join the left eye keeps going a little way, fading out over the right eye, so there is no line.
            while (BlendSlices.Count < BlendSliceCount)
            {
                var go = new GameObject("Blend" + BlendSlices.Count);
                go.transform.SetParent(_mirror.transform.parent, false);
                var img = go.AddComponent<RawImage>();
                img.raycastTarget = false;
                BlendSlices.Add(img);
            }
            float bandEnd = Mathf.Min(x1, seam + BlendBand);
            for (int i = 0; i < BlendSlices.Count; i++)
            {
                var img = BlendSlices[i];
                if (img == null) { BlendSlices.Clear(); return; } // rebuilt next time
                float a = seam + (bandEnd - seam) * i / BlendSliceCount, b = seam + (bandEnd - seam) * (i + 1) / BlendSliceCount;
                bool show = split > 0.001f && b > a + 1e-4f;
                img.gameObject.SetActive(show);
                if (!show) continue;
                img.texture = VRRig.LeftEyeTexture;
                img.color = new Color(1f, 1f, 1f, 1f - (i + 0.5f) / BlendSliceCount);
                var srt = img.rectTransform;
                Stretch(srt, new Vector2((a - x0) / (x1 - x0), 0f), new Vector2((b - x0) / (x1 - x0), 1f));
                img.uvRect = Rect.MinMaxRect(U(a, l), V(y0, l), U(b, l), V(y1, l));
            }
        }

        // ---------------------------------------------------------------- canvases

        /// <summary>Redirects every screen-space canvas to the UI camera. Cheap when nothing changed.</summary>
        public static void ConvertAllCanvases()
        {
            if (_uiCam == null) return;
            var all = UnityEngine.Object.FindObjectsOfType<Canvas>();
            for (int i = 0; i < all.Length; i++) ConvertCanvas(all[i]);
        }

        public static void ConvertCanvas(Canvas c)
        {
            if (c == null || !c.isRootCanvas) return;
            int id = c.GetInstanceID();
            if (id == _mirrorCanvasId && id != 0) return;
            if (StagedIds.Contains(id)) return;
            if (!ConvertedCanvases.Add(id))
            {
                // Already handled - but the game may re-point it at another camera.
                if (c.renderMode == RenderMode.WorldSpace || c.worldCamera == _uiCam) return;
            }
            else if (c.renderMode == RenderMode.WorldSpace) return; // diegetic world canvases stay put

            c.renderMode = RenderMode.ScreenSpaceCamera;
            c.worldCamera = _uiCam;
            c.planeDistance = 1f;
            if (c.gameObject.layer != UiLayer) SetLayerRecursive(c.transform, UiLayer);
            Canvases.Add(c);
            _nextButtonRefresh = 0;
        }

        private static void SetLayerRecursive(Transform t, int layer)
        {
            t.gameObject.layer = layer;
            for (int i = 0; i < t.childCount; i++) SetLayerRecursive(t.GetChild(i), layer);
        }

        // ---------------------------------------------------------------- modes (event driven)

        private static bool _hudHidden;
        private static float _hudHiddenAt;

        /// <summary>Hides the head-locked panel until the game has moved on from the title menu.</summary>
        public static void HideHudUntilPlay()
        {
            if (_panel == null) return;
            _hudHidden = true;
            _hudHiddenAt = Time.unscaledTime;
            _panel.gameObject.SetActive(false);
        }

        public static void ShowHud()
        {
            if (!_hudHidden) return;
            _hudHidden = false;
            if (_panel != null) _panel.gameObject.SetActive(true);
        }

        private static readonly List<Canvas> PausedCanvases = new List<Canvas>();

        /// <summary>The pause menu shares the HUD panel; subtitles are put away while it is open.</summary>
        private static void HideSubtitlesWhilePaused(bool paused)
        {
            if (paused)
            {
                try
                {
                    foreach (var s in UnityEngine.Object.FindObjectsOfType<MainSubtitlesController>())
                    {
                        var c = ((Component)s).GetComponentInParent<Canvas>();
                        if (c == null) continue;
                        c = c.rootCanvas;
                        if (!c.enabled || PausedCanvases.Contains(c)) continue;
                        c.enabled = false;
                        PausedCanvases.Add(c);
                    }
                }
                catch { /* none */ }
                return;
            }
            foreach (var c in PausedCanvases) try { if (c != null) c.enabled = true; } catch { /* gone */ }
            PausedCanvases.Clear();
        }

        public static void SetMode(PanelMode mode)
        {
            if (_panel == null) return;
            if (mode != PanelMode.Hud) ShowHud();
            HideSubtitlesWhilePaused(mode == PanelMode.Pause);
            VRCustomHand.SetAboveMenus(mode != PanelMode.Hud); // the hands show in front of a menu, not behind it
            _mode = mode;
            _ptrInit = false;
            _nextButtonRefresh = 0;
            ClearHover();

            bool laser = LaserActive;
            if (_laser != null) _laser.gameObject.SetActive(laser);
            if (_dot != null) _dot.gameObject.SetActive(false);

            if (mode != PanelMode.Pause) SetCrop(new Rect(0, 0, 1, 1));
            if (mode == PanelMode.Hud)
            {
                LockToHead();
            }
            else if (_panel.parent != null) _panel.SetParent(null, true);
            if (mode == PanelMode.Pause) PlaceInFront(VRConfig.MenuDistance.Value * VRRig.WorldScale, VRConfig.MenuPanelWidth.Value * VRRig.WorldScale, true);
        }

        private static bool _loading;
        public static bool Loading => _loading;

        public static void SetLoading(bool loading) => _loading = loading;

        // ---------------------------------------------------------------- the stage: full-screen moments in the room

        private const int StageLayer = 30; // the game keeps it for UI particles, far from this camera
        private static readonly List<Canvas> Staged = new List<Canvas>();
        private static readonly HashSet<int> StagedIds = new HashSet<int>();
        private static Camera _stageCam;
        private static RenderTexture _stageRt;
        private static Transform _stagePanel;
        private static bool _stageUnplaced;

        public static RenderTexture StageTexture => _stageRt;

        /// <summary>
        /// Loading screens and chapter titles hang still in the room while subtitles and prompts ride on your head. Each
        /// group gets its own panel, so that one showing never moves or resizes the other.
        /// </summary>
        internal static void CreateStage()
        {
            int w = Mathf.Clamp(VRConfig.UiTextureWidth.Value, 640, 4096);
            int h = Mathf.Clamp(VRConfig.UiTextureHeight.Value, 360, 4096);
            _stageRt = new RenderTexture(w, h, 24, RenderTextureFormat.ARGB32) { name = "BendyVR_Stage", useMipMap = false, hideFlags = HideFlags.DontUnloadUnusedAsset };
            _stageRt.Create();
            UnityEngine.Object.DontDestroyOnLoad(_stageRt);

            var camGo = new GameObject("BendyVR_StageCamera");
            UnityEngine.Object.DontDestroyOnLoad(camGo);
            camGo.transform.position = new Vector3(0, -5200, 0);
            _stageCam = camGo.AddComponent<Camera>();
            _stageCam.orthographic = true;
            _stageCam.cullingMask = 1 << StageLayer;
            _stageCam.clearFlags = CameraClearFlags.SolidColor;
            _stageCam.backgroundColor = new Color(0, 0, 0, 0);
            _stageCam.targetTexture = _stageRt;
            _stageCam.depth = -49;
            _stageCam.nearClipPlane = 0.01f;
            _stageCam.farClipPlane = 50f;
            _stageCam.useOcclusionCulling = false;
            _stageCam.allowHDR = false;
            _stageCam.allowMSAA = false;
            _stageCam.enabled = false;

            var material = DrawnOverWorld(new Material(Shader.Find("UI/Default")) { mainTexture = _stageRt, renderQueue = 4000 });
            var go = MakePrimitive(PrimitiveType.Quad, "BendyVR_StagePanel", material);
            _stagePanel = go.transform;
            go.SetActive(false);
        }

        /// <summary>Moves a loading screen or title onto the stage.</summary>
        private static bool _stageOnHead;

        /// <param name="onHead">The panel rides on the head at a set distance instead of hanging in the room.</param>
        private static float _stageScale = 1f;

        /// <param name="scale">How much larger than a menu it is shown (on the head only).</param>
        public static void StageElement(Component element, bool onHead = false, float scale = 1f)
        {
            if (_stageCam == null || element == null) return;
            if (onHead) { _stageOnHead = true; _stageUnplaced = true; _stageScale = scale; }
            var canvas = element.GetComponentInParent<Canvas>();
            if (canvas == null) return;
            canvas = canvas.rootCanvas;
            if (!StagedIds.Add(canvas.GetInstanceID())) return;

            Staged.Add(canvas);
            canvas.renderMode = RenderMode.ScreenSpaceCamera;
            canvas.worldCamera = _stageCam;
            canvas.planeDistance = 1f;
            SetLayerRecursive(canvas.transform, StageLayer);
            if (Staged.Count == 1) _stageUnplaced = true;
        }

        public static void UnstageElement(Component element)
        {
            if (element == null) return;
            Canvas canvas;
            try { canvas = element.GetComponentInParent<Canvas>(); } catch { return; } // already destroyed
            if (canvas == null) return;
            canvas = canvas.rootCanvas;
            if (!StagedIds.Remove(canvas.GetInstanceID())) return;

            Staged.RemoveAll(c => c == null || c.GetInstanceID() == canvas.GetInstanceID());
            canvas.worldCamera = _uiCam;
            SetLayerRecursive(canvas.transform, UiLayer);
            CloseStageIfEmpty();
        }

        private static void CloseStageIfEmpty()
        {
            if (Staged.Count > 0 || _stageCam == null) return;
            _stageCam.enabled = false;
            _stagePanel.SetParent(null, false);
            _stagePanel.gameObject.SetActive(false);
            _stageUnplaced = false;
            _stageOnHead = false;
            _stageScale = 1f;
        }

        private static void PlaceStage()
        {
            _stageUnplaced = false;
            if (_stageOnHead)
            {
                // Head space is in real metres: the same size and distance wherever you look or walk.
                float w = VRConfig.MenuPanelWidth.Value * _stageScale;
                _stagePanel.SetParent(VRRig.Head, false);
                _stagePanel.localPosition = new Vector3(0f, -0.05f, VRConfig.MenuDistance.Value);
                _stagePanel.localRotation = Quaternion.identity;
                _stagePanel.localScale = new Vector3(w, w * _panelAspect, 1f);
                _stagePanel.gameObject.SetActive(true);
                return;
            }
            _stagePanel.SetParent(null, true);
            var head = VRRig.Head.position;
            var forward = VRRig.Head.forward;
            forward.y = 0;
            forward = forward.sqrMagnitude < 1e-4f ? Vector3.forward : forward.normalized;
            var at = head + forward * (VRConfig.MenuDistance.Value * VRRig.WorldScale);
            at.y = head.y - 0.1f;
            float width = VRConfig.MenuPanelWidth.Value * VRRig.WorldScale;
            _stagePanel.SetPositionAndRotation(at, Quaternion.LookRotation(at - head));
            _stagePanel.localScale = new Vector3(width, width * _panelAspect, 1f);
            _stagePanel.gameObject.SetActive(true);
        }

        // ---------------------------------------------------------------- chapter title

        private static Component _title;
        private static bool _titleUp;
        private static Transform _backdrop;
        private static Material _backdropMat;
        private static Color _backdropFrom, _backdropTo;
        private static float _backdropStart, _backdropSeconds;

        public static bool TitleShowing => _titleUp;

        private static MainSubtitlesController _subs;
        private static float _nextSubsScan;

        /// <summary>A subtitle line is on screen (the game empties the text when a line ends).</summary>
        public static bool SubtitleShowing
        {
            get
            {
                try
                {
                    if (_subs == null && Time.unscaledTime >= _nextSubsScan)
                    {
                        _nextSubsScan = Time.unscaledTime + 2f;
                        foreach (var s in UnityEngine.Object.FindObjectsOfType<MainSubtitlesController>()) { _subs = s; break; }
                    }
                    if (_subs == null) return false;
                    var t = _subs.m_SubtitleText;
                    return t != null && ((Component)t).gameObject.activeInHierarchy && !string.IsNullOrEmpty(t.text) && t.color.a > 0.05f;
                }
                catch { _subs = null; return false; }
            }
        }
        public static RenderTexture UiTexture => _uiRt;
        public static float TitleBackdropAlpha => _backdropMat != null ? _backdropMat.color.a : 0f;

        /// <summary>The title hangs in the room like a loading screen, in front of whatever fade the game has running.</summary>
        private static bool _backdropBlack;

        /// <param name="black">Solid black behind it the whole time, whatever fade the game runs.</param>
        public static void BeginTitle(Component title, bool black = false)
        {
            if (_titleUp || _panel == null || VRRig.Head == null) return;
            _title = title;
            _titleUp = true;
            _backdropBlack = black;
            if (black && _backdropMat != null) { _backdropMat.color = Color.black; _backdropFrom = _backdropTo = Color.black; }
            _backdrop.SetParent(VRRig.Head, false); // head space is in real metres
            _backdrop.localPosition = new Vector3(0f, 0f, 0.25f);
            _backdrop.localRotation = Quaternion.identity;
            _backdrop.localScale = new Vector3(6f, 6f, 1f);
            _backdrop.gameObject.SetActive(true);
            VRSystem.ReleaseFadeToTitle();
        }

        public static void EndTitle(Component owner = null)
        {
            if (!_titleUp) return;
            if (owner != null && _title != null && owner.Pointer != _title.Pointer) return; // another screen is up
            _titleUp = false;
            _title = null;
            _backdropBlack = false;
            VRSystem.TakeFadeBackFromTitle();
            if (_backdrop != null)
            {
                _backdrop.SetParent(null, false);
                _backdrop.gameObject.SetActive(false);
            }
        }

        private static Transform _veil;
        private static Material _veilMat;
        private static Color _veilFrom, _veilTo;
        private static float _veilStart, _veilSeconds;

        /// <summary>The fade, drawn by the mod itself in front of the eyes.</summary>
        public static void SetVeil(float seconds, float r, float g, float b, float alpha)
        {
            if (_veilMat == null) return;
            _veilFrom = _veilMat.color;
            if (_veilFrom.a < 0.001f) { _veilFrom.r = r; _veilFrom.g = g; _veilFrom.b = b; }
            _veilTo = new Color(r, g, b, alpha);
            _veilStart = Time.unscaledTime;
            _veilSeconds = seconds;
            if (seconds <= 0f) _veilMat.color = _veilTo;
            UpdateVeil();
        }

        public static float VeilAlpha => _veilMat != null ? _veilMat.color.a : 0f;

        /// <summary>Per frame while a fade is up or moving. Nothing at all while the view is clear.</summary>
        private static void UpdateVeil()
        {
            if (_veilMat == null) return;
            var c = _veilMat.color;
            if (c.a < 0.001f && _veilTo.a < 0.001f) { if (_veil.gameObject.activeSelf) _veil.gameObject.SetActive(false); return; }
            float t = _veilSeconds > 0f ? Mathf.Clamp01((Time.unscaledTime - _veilStart) / _veilSeconds) : 1f;
            _veilMat.color = Color.Lerp(_veilFrom, _veilTo, t);
            if (VRRig.Head == null) return;
            if (_veil.parent != VRRig.Head)
            {
                _veil.SetParent(VRRig.Head, false); // head space is in real metres
                _veil.localPosition = new Vector3(0f, 0f, 0.12f);
                _veil.localRotation = Quaternion.identity;
                _veil.localScale = new Vector3(4f, 4f, 1f);
            }
            if (!_veil.gameObject.activeSelf) _veil.gameObject.SetActive(true);
        }

        public static void SetTitleBackdrop(float seconds, float r, float g, float b, float alpha)
        {
            if (_backdropBlack) return; // kept solid black for this screen
            if (_backdropMat == null) return;
            _backdropFrom = _backdropMat.color;
            _backdropFrom.r = r; _backdropFrom.g = g; _backdropFrom.b = b;
            _backdropTo = new Color(r, g, b, alpha);
            _backdropStart = Time.unscaledTime;
            _backdropSeconds = seconds;
            if (seconds <= 0f) _backdropMat.color = _backdropTo;
        }

        private static void UpdateTitleBackdrop()
        {
            float t = _backdropSeconds > 0f ? Mathf.Clamp01((Time.unscaledTime - _backdropStart) / _backdropSeconds) : 1f;
            _backdropMat.color = Color.Lerp(_backdropFrom, _backdropTo, t);
        }

        private const float HudCloser = 0.8f;
        private const float HudLarger = 1.05f;

        /// <summary>HUD and subtitles ride on the head, so they never lag behind while walking or turning.</summary>
        private static void LockToHead()
        {
            if (VRRig.Head == null) return;
            _panel.SetParent(VRRig.Head, false); // head space is in real metres
            // Scaled with the distance so that the panel looks the same size, then enlarged on top of that.
            float distance = VRConfig.HudDistance.Value * HudCloser;
            float w = VRConfig.HudWidth.Value * HudCloser * HudLarger;
            _panel.localPosition = new Vector3(0, 0, distance);
            _panel.localRotation = Quaternion.identity;
            _panel.localScale = new Vector3(w, w * _panelAspect, 1);
        }

        public static void PlaceInWorld(Vector3 center, Quaternion facing, float width)
        {
            if (_panel == null) return;
            if (_panel.parent != null) _panel.SetParent(null, true);
            _panel.SetPositionAndRotation(center, facing);
            _panelWidth = width;
            ApplyPanelScale();
        }

        private static void ApplyPanelScale() =>
            _panel.localScale = new Vector3(_panelWidth * _crop.width, _panelWidth * _panelAspect * _crop.height, 1);

        /// <summary>Shows only part of the UI texture on the panel, at the same on-screen size.</summary>
        private static void SetCrop(Rect crop)
        {
            _crop = crop;
            if (_panelMat == null) return;
            _panelMat.mainTextureOffset = crop.position;
            _panelMat.mainTextureScale = crop.size;
            if (_panel != null && _panel.parent == null) ApplyPanelScale();
        }

        private static void PlaceInFront(float distance, float width, bool levelOut)
        {
            var hp = VRRig.Head.position;
            var fwd = VRRig.Head.forward;
            if (levelOut) { fwd.y = 0; if (fwd.sqrMagnitude < 1e-4f) fwd = Vector3.forward; fwd.Normalize(); }
            var pos = hp + fwd * distance;
            if (levelOut) pos.y = hp.y - 0.1f;
            PlaceInWorld(pos, Quaternion.LookRotation(pos - hp), width);
        }

        public static void OnButtonsChanged() => _nextButtonRefresh = 0;

        private static float _nextMenuConvert;

        /// <summary>
        /// Draws the UI panels now, after this frame's text and layout changes, so subtitles and prompts appear in the
        /// same frame the game shows them rather than one frame later.
        /// </summary>
        public static void RenderPanels()
        {
            if (_uiCam == null) return;
            // A menu that opens builds its own canvas; while one is up, new canvases are picked up within a moment
            // instead of waiting for the slow background check.
            if (LaserActive && Time.unscaledTime >= _nextMenuConvert)
            {
                _nextMenuConvert = Time.unscaledTime + 0.2f;
                ConvertAllCanvases();
            }
            // In play, the HUD (subtitles, prompts) is drawn every third frame: it is still, so nobody sees the
            // difference, and the frame gets the time back. Menus and the title screen stay every frame.
            bool still = _mode == PanelMode.Hud && !LaserActive && !_titleUp && !VRCredits.Active; // the credits scroll: every frame
            if (still)
            {
                // Nothing on the HUD (most of play): drawn once more to clear it, then not at all until something shows.
                if (Time.unscaledTime >= _nextHudCheck) { _nextHudCheck = Time.unscaledTime + 0.2f; _hudShowing = AnyHudShowing(); }
                if (!_hudShowing) { if (_hudCleared) return; _hudCleared = true; }
                else { _hudCleared = false; if (Time.frameCount % 3 != 0) return; } // still text: a third of the frames is plenty
            }
            else _hudCleared = false;
            Canvas.ForceUpdateCanvases();
            _uiCam.Render();
            if (_stageCam != null && Staged.Count > 0) _stageCam.Render();
        }

        private static float _nextHudCheck;
        private static bool _hudShowing = true, _hudCleared;

        /// <summary>Is any part of any HUD canvas showing (subtitles, prompts, the save icon)?</summary>
        private static bool AnyHudShowing()
        {
            try
            {
                foreach (var c in Canvases)
                {
                    if (c == null || !c.isActiveAndEnabled) continue;
                    foreach (var cr in c.GetComponentsInChildren<CanvasRenderer>(false))
                        if (!cr.cull && cr.absoluteDepth >= 0 && cr.GetInheritedAlpha() > 0.01f) return true;
                }
                return false;
            }
            catch { return true; }
        }

        // ---------------------------------------------------------------- per frame

        public static void UpdatePanelAndLaser()
        {
            UpdateVeil();
            if (_titleUp)
            {
                if (_title == null || !_title.gameObject.activeInHierarchy)
                {
                    // The screen closed without telling us: take its backdrop down and give its canvas back.
                    var gone = _title;
                    EndTitle();
                    if (gone != null) UnstageElement(gone);
                    CloseStageIfEmpty();
                }
                else UpdateTitleBackdrop();
            }
            if (_stageUnplaced && VRRig.Head != null) PlaceStage();
            if (_mode == PanelMode.Hud) { if (_panel.parent == null) LockToHead(); return; }
            UpdateLaser();
        }

        public static void MaintenanceTick()
        {
            if (_hudHidden && Time.unscaledTime - _hudHiddenAt > 1f
                && (UnityEngine.Object.FindObjectOfType<TitleScreenController>() == null || Time.unscaledTime - _hudHiddenAt > 60f))
                ShowHud();
            if (_titleUp && (_title == null || !_title.gameObject.activeInHierarchy)) EndTitle(); // it went away without closing
            if (Staged.RemoveAll(c => c == null) > 0)
            {
                StagedIds.Clear();
                foreach (var c in Staged) StagedIds.Add(c.GetInstanceID());
                CloseStageIfEmpty();
            }
            ConvertAllCanvases();
            Trace.Step("maint: mirror");
            if (_mirror != null && (Screen.width != _mirrorW || Screen.height != _mirrorH)) UpdateMirrorCrop();
        }

        private const float QuickClickSeconds = 0.6f;
        private static float _pressedAt;
        private static Hand _laserHand = Hand.Right;
        private static bool _laserHandChosen;

        private static void UpdateLaser()
        {
            if (!_laserHandChosen) { _laserHand = VRRig.Dominant; _laserHandChosen = true; }
            var otherHand = _laserHand == Hand.Left ? Hand.Right : Hand.Left;
            if (VRInput.Get(otherHand).TriggerDown && VRInput.Get(otherHand).PoseValid)
            {
                _laserHand = otherHand; // the laser moves to whichever hand last pulled trigger
                _ptrInit = false;
                _pressed = null;
            }

            var handState = VRInput.Get(_laserHand);
            if (!handState.PoseValid) { _laser.gameObject.SetActive(false); _dot.gameObject.SetActive(false); return; }

            VRHands.GetPointer(_laserHand, out var rawPos, out var rawRot);

            // Exponential smoothing, frame-rate independent. Position follows faster than rotation
            // since hand tremor is mostly angular.
            float dt = Time.unscaledDeltaTime;
            float s = Mathf.Max(1f, VRConfig.LaserSmoothing.Value);
            if (!_ptrInit) { _ptrPos = rawPos; _ptrRot = rawRot; _ptrInit = true; }
            else
            {
                _ptrPos = Vector3.Lerp(_ptrPos, rawPos, 1f - Mathf.Exp(-s * 2f * dt));
                _ptrRot = Quaternion.Slerp(_ptrRot, rawRot, 1f - Mathf.Exp(-s * dt));
            }

            var dir = _ptrRot * Vector3.forward;
            float length = 4f * VRRig.WorldScale;
            bool hit = RayPanel(_ptrPos, dir, out var hitPoint, out var uv);
            if (hit) length = Vector3.Distance(_ptrPos, hitPoint);

            _laser.gameObject.SetActive(true);
            _laser.SetPositionAndRotation(_ptrPos + dir * (length * 0.5f), _ptrRot);
            float thick = 0.0035f * VRRig.WorldScale;
            _laser.localScale = new Vector3(thick, thick, length);
            _dot.localScale = Vector3.one * (0.012f * VRRig.WorldScale);
            _dot.gameObject.SetActive(hit);
            if (hit) _dot.position = hitPoint;

            if (Time.unscaledTime >= _nextButtonRefresh) RefreshButtons();

            BaseUIButton target = null;
            Vector2 screen = default;
            if (hit)
            {
                screen = new Vector2(uv.x * _uiRt.width, uv.y * _uiRt.height);
                target = PickButton(screen);
            }

            // Squeezing the trigger jolts the controller: once it is on its way down, the button under the dot stays the
            // one pressed, even if the dot slips just off a small button such as a menu arrow.
            bool squeezing = handState.Trigger || handState.TriggerPull > 0.12f;
            if (squeezing && _hovered != null && !Same(target, _hovered)) target = _hovered;
            if (!Same(target, _hovered)) Hover(target);

            var ped = Ped(screen);
            if (handState.TriggerDown && _hovered != null)
            {
                _pressed = _hovered;
                _pressedAt = Time.unscaledTime;
                try { _pressed.OnPointerDown(ped); } catch (Exception e) { ModLog.Warning($"[VR] PointerDown: {e.Message}"); }
            }
            if (handState.TriggerUp && _pressed != null)
            {
                var p = _pressed; _pressed = null;
                try
                {
                    p.OnPointerUp(ped);
                    // Pulling the trigger jolts the controller, which can carry the dot off a small button before
                    // the trigger is let go: a quick press still counts as a click on what it started on.
                    if (Same(p, _hovered) || Time.unscaledTime - _pressedAt < QuickClickSeconds)
                    {
                        p.OnPointerClick(ped);
                        VRInput.Haptic(_laserHand, 0.03f, 0.6f);
                    }
                }
                catch (Exception e) { ModLog.Warning($"[VR] PointerClick: {e.Message}"); }
                // Menus usually rebuild after a click; look again shortly.
                _nextButtonRefresh = Time.unscaledTime + 0.12f;
            }
        }

        private static bool RayPanel(Vector3 origin, Vector3 dir, out Vector3 point, out Vector2 uv)
        {
            point = default; uv = default;
            var n = _panel.forward;
            float denom = Vector3.Dot(n, dir);
            if (Mathf.Abs(denom) < 1e-5f) return false;
            float t = Vector3.Dot(_panel.position - origin, n) / denom;
            if (t <= 0 || t > 20f) return false;
            point = origin + dir * t;
            var local = _panel.InverseTransformPoint(point);
            if (local.x < -0.5f || local.x > 0.5f || local.y < -0.5f || local.y > 0.5f) return false;
            uv = new Vector2(_crop.x + (local.x + 0.5f) * _crop.width, _crop.y + (local.y + 0.5f) * _crop.height);
            return true;
        }

        private static void RefreshButtons()
        {
            _nextButtonRefresh = Time.unscaledTime + 0.5f;
            Buttons.Clear();
            ButtonRects.Clear();
            RowOfArrow.Clear();
            for (int i = Canvases.Count - 1; i >= 0; i--)
            {
                var c = Canvases[i];
                bool alive;
                try { alive = c != null && c.gameObject != null; } catch { alive = false; }
                if (!alive) { Canvases.RemoveAt(i); continue; }
                if (!c.isActiveAndEnabled) continue;

                var found = c.GetComponentsInChildren<BaseUIButton>(false);
                for (int j = 0; j < found.Length; j++)
                {
                    var b = found[j];
                    if (b == null || !b.isActiveAndEnabled) continue;
                    var rt = b.GetComponent<RectTransform>();
                    if (rt == null) continue;
                    Buttons.Add(b);
                    ButtonRects.Add(rt);
                    BendyVR.Patches.OptionsMenuVR.RenameIfAdvanced(b);
                }
                foreach (var o in c.GetComponentsInChildren<MenuItemOption>(false))
                {
                    try
                    {
                        if (o == null || !o.isActiveAndEnabled || o.m_Button == null) continue;
                        foreach (var arrow in new[] { o.m_LeftBtn, o.m_RightBtn })
                        {
                            if (arrow == null) continue;
                            RowOfArrow[arrow.Pointer] = o.m_Button;
                            if (Buttons.Exists(x => x.Pointer == arrow.Pointer)) continue;
                            var rt = arrow.GetComponent<RectTransform>();
                            if (rt == null) continue;
                            Buttons.Add(arrow); // hidden until its row is pointed at
                            ButtonRects.Add(rt);
                        }
                    }
                    catch { /* destroyed mid-frame */ }
                }
            }
            if (_hovered != null && !Buttons.Exists(x => x.Pointer == _hovered.Pointer)) ClearHover();
            else if (_hovered != null) _hovered = Buttons.Find(x => x.Pointer == _hovered.Pointer);
        }

        private static BaseUIButton PickButton(Vector2 screen)
        {
            BaseUIButton best = null;
            float bestArea = float.MaxValue;
            for (int i = 0; i < Buttons.Count; i++)
            {
                var rt = ButtonRects[i];
                try
                {
                    if (!RectTransformUtility.RectangleContainsScreenPoint(rt, screen, _uiCam)) continue;
                    var r = rt.rect;
                    float area = Mathf.Abs(r.width * r.height * rt.lossyScale.x * rt.lossyScale.y);
                    if (area < bestArea) { bestArea = area; best = Buttons[i]; }
                }
                catch { /* destroyed mid-frame */ }
            }
            // Just off a small button (a menu arrow): the nearest one within a little margin still counts, even when the
            // dot is inside a bigger one around it (an option's whole row, which a press does nothing on). Without that
            // the row took every press that landed a little beside the arrow.
            var container = best;
            float containerArea = bestArea;
            float bestGap = NearButtonUnits;
            for (int i = 0; i < Buttons.Count; i++)
            {
                var rt = ButtonRects[i];
                try
                {
                    if (container != null)
                    {
                        if (Buttons[i].Pointer == container.Pointer) continue;
                        var rr = rt.rect;
                        float a = Mathf.Abs(rr.width * rr.height * rt.lossyScale.x * rt.lossyScale.y);
                        if (a > containerArea * 0.25f) continue; // only a much smaller button can win over the one under the dot
                    }
                    if (!RectTransformUtility.ScreenPointToLocalPointInRectangle(rt, screen, _uiCam, out var local)) continue;
                    var r = rt.rect;
                    float dx = Mathf.Max(0f, Mathf.Max(r.xMin - local.x, local.x - r.xMax));
                    float dy = Mathf.Max(0f, Mathf.Max(r.yMin - local.y, local.y - r.yMax));
                    var root = rt.GetComponentInParent<Canvas>();
                    float toCanvas = root != null ? Mathf.Abs(rt.lossyScale.x) / Mathf.Max(1e-6f, Mathf.Abs(root.rootCanvas.transform.lossyScale.x)) : 1f;
                    float gap = Mathf.Sqrt(dx * dx + dy * dy) * toCanvas;
                    if (gap < bestGap) { bestGap = gap; best = Buttons[i]; }
                }
                catch { /* destroyed mid-frame */ }
            }
            return best;
        }

        private const float NearButtonUnits = 45f; // in the menu's own pixels

        private static PointerEventData Ped(Vector2 screen)
        {
            if (_ped == null)
            {
                _ped = new PointerEventData(EventSystem.current);
                _ped.button = PointerEventData.InputButton.Left;
            }
            _ped.position = screen;
            return _ped;
        }

        private static bool Same(BaseUIButton a, BaseUIButton b) =>
            a == null ? b == null : b != null && a.Pointer == b.Pointer;

        private static BaseUIButton RowOf(BaseUIButton b) =>
            b != null && RowOfArrow.TryGetValue(b.Pointer, out var row) ? row : null;

        /// <summary>The pointer moves to another button; an arrow's row counts as still pointed at.</summary>
        private static void Hover(BaseUIButton target)
        {
            var old = _hovered;
            var oldRow = RowOf(old) ?? old;
            var newRow = RowOf(target) ?? target;
            if (old != null && !Same(old, newRow)) SafeExit(old);
            if (oldRow != null && !Same(oldRow, old) && !Same(oldRow, newRow)) SafeExit(oldRow);
            if (newRow != null && !Same(newRow, target) && !Same(newRow, old) && !Same(newRow, oldRow)) SafeEnter(newRow);
            _hovered = target;
            if (target != null && !Same(target, oldRow)) SafeEnter(target);
            if (target != null) VRInput.Haptic(_laserHand, 0.01f, 0.25f);
        }

        private static void SafeEnter(BaseUIButton b)
        {
            try { b.OnPointerEnter(Ped(default)); } catch { /* ignored */ }
        }

        private static void SafeExit(BaseUIButton b)
        {
            try { b.OnPointerExit(Ped(default)); } catch { /* ignored */ }
        }

        private static void ClearHover()
        {
            if (_hovered != null) SafeExit(_hovered);
            var row = RowOf(_hovered);
            if (row != null) SafeExit(row);
            _hovered = null;
            _pressed = null;
        }
    }
}
