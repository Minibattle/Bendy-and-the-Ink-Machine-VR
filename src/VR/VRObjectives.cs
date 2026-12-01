using System;
using UnityEngine;
using UnityEngine.UI;

namespace BendyVR.VR
{
    /// <summary>
    /// Moves the game's objective card onto the back of the off hand (left by default), and stands the card of the tape
    /// you are listening to in the room beside that tape. The cards keep their own layout and animations.
    /// </summary>
    internal static class VRObjectives
    {
        private const float CardWidth = 0.15f;   // metres, before world scale
        private const float AlongHand = -0.02f;   // metres from the wrist joint: on the wrist, like a watch
        private const float AlongWrist = -0.17f;  // the tape card sits further up the forearm, clear of the objective
        private const float AboveBack = 0.06f;    // metres off the top of the arm
        private const float TapeCardMetres = 0.7f;     // width of the tape's card
        private const float TapeSideGap = 0.2f;        // metres between the tape player and the card's edge
        private const float SettleSeconds = 1.5f; // text finishes laying itself out shortly after a card opens
        private const int TapeLayer = 30;              // seen only by the tape card's own camera, far from the level
        private const float TapeViewAspect = 0.6f;
        private static readonly Vector3 TapeStudio = new Vector3(0f, -5600f, 0f);

        /// <summary>One game UI element riding on the hand.</summary>
        private sealed class Card
        {
            public string Name;
            public float Along;
            public Canvas Canvas;
            public RectTransform Content, Root;
            public IntPtr Attached;
            public Action Fit;
            public float RefitUntil, NextRefit;
            public float HalfHeight;  // metres
            public bool Placed;
        }

        private static readonly Card Objective = new Card { Name = "BendyVR_HandObjectives", Along = AlongHand };
        private static readonly Card Tape = new Card { Name = "BendyVR_HandTape", Along = AlongWrist };
        private static Vector2 _refSize = new Vector2(1920, 1080);
        private static AudioLogModalController _tapeCard;
        private static Vector3 _tapeSpot;
        private static Camera _tapeCam;
        private static RenderTexture _tapeTexture;
        private static Transform _tapeQuad;

        public static bool Active => Objective.Attached != IntPtr.Zero;

        private static void EnsureCanvas(Card card)
        {
            if (card.Canvas != null) return;
            var go = new GameObject(card.Name);
            UnityEngine.Object.DontDestroyOnLoad(go);
            go.layer = 0;
            card.Canvas = go.AddComponent<Canvas>();
            card.Canvas.renderMode = RenderMode.WorldSpace;
            card.Canvas.sortingOrder = 100;
            go.AddComponent<CanvasGroup>().blocksRaycasts = false;

            var c = new GameObject("Content");
            c.layer = 0;
            card.Content = c.AddComponent<RectTransform>();
            card.Content.SetParent(go.transform, false);
            go.SetActive(false);
        }

        /// <summary>Takes a UI element off the HUD and onto its canvas on the hand.</summary>
        private static bool Mount(Card card, Component ctrl)
        {
            EnsureCanvas(card);
            var t = ctrl.GetComponent<RectTransform>();
            if (t == null) return false;

            // Keep the authored layout: our canvas gets the reference size the original canvas was laid out for.
            var srcCanvas = ctrl.GetComponentInParent<Canvas>();
            if (srcCanvas != null)
            {
                var scaler = srcCanvas.rootCanvas.GetComponent<CanvasScaler>();
                if (scaler != null && scaler.referenceResolution.x > 1) _refSize = scaler.referenceResolution;
            }
            card.Canvas.GetComponent<RectTransform>().sizeDelta = _refSize;
            card.Content.anchorMin = card.Content.anchorMax = new Vector2(0.5f, 0.5f);
            card.Content.pivot = new Vector2(0.5f, 0.5f);
            card.Content.sizeDelta = _refSize;
            card.Content.anchoredPosition = Vector2.zero;

            card.Root = t;
            Seat(card);
            card.Attached = ctrl.Pointer;
            card.Placed = false;
            card.Canvas.gameObject.SetActive(true);
            card.RefitUntil = Time.unscaledTime + SettleSeconds;
            return true;
        }

        private static void Seat(Card card)
        {
            card.Root.SetParent(card.Content, false);
            SetLayer(card.Root, TapeLayer); // both cards are filmed by their own cameras
        }

        /// <summary>
        /// The card is photographed by its own camera and shown on a panel that ignores depth, so that nothing in the
        /// level can ever hide it, whatever fonts or effects the card uses.
        /// </summary>
        private static void ShowTapeView()
        {
            if (_tapeCam == null)
            {
                _tapeTexture = new RenderTexture(1200, 2000, 24, RenderTextureFormat.ARGB32) { name = "BendyVR_TapeCard", useMipMap = true, autoGenerateMips = true, hideFlags = HideFlags.DontUnloadUnusedAsset };
                _tapeTexture.Create();
                UnityEngine.Object.DontDestroyOnLoad(_tapeTexture);

                var camGo = new GameObject("BendyVR_TapeCamera");
                UnityEngine.Object.DontDestroyOnLoad(camGo);
                camGo.transform.SetPositionAndRotation(TapeStudio - Vector3.forward * 10f, Quaternion.identity);
                _tapeCam = camGo.AddComponent<Camera>();
                _tapeCam.orthographic = true;
                _tapeCam.aspect = TapeViewAspect;
                _tapeCam.cullingMask = 1 << TapeLayer;
                _tapeCam.clearFlags = CameraClearFlags.SolidColor;
                _tapeCam.backgroundColor = new Color(0f, 0f, 0f, 0f);
                _tapeCam.targetTexture = _tapeTexture;
                _tapeCam.depth = -48;
                _tapeCam.nearClipPlane = 0.1f;
                _tapeCam.farClipPlane = 20f;
                _tapeCam.useOcclusionCulling = false;
                _tapeCam.allowHDR = false;
                _tapeCam.allowMSAA = false;

                var quad = GameObject.CreatePrimitive(PrimitiveType.Quad);
                quad.name = "BendyVR_TapePanel";
                UnityEngine.Object.Destroy(quad.GetComponent<Collider>());
                UnityEngine.Object.DontDestroyOnLoad(quad);
                var material = new Material(Shader.Find("UI/Default")) { mainTexture = _tapeTexture, renderQueue = 3990 };
                material.SetInt("unity_GUIZTestMode", (int)UnityEngine.Rendering.CompareFunction.Always);
                var renderer = quad.GetComponent<MeshRenderer>();
                renderer.sharedMaterial = material;
                renderer.shadowCastingMode = UnityEngine.Rendering.ShadowCastingMode.Off;
                renderer.receiveShadows = false;
                _tapeQuad = quad.transform;
            }
            _tapeCam.enabled = true;
            _tapeQuad.gameObject.SetActive(false); // until it has been given its spot
            Tape.Canvas.gameObject.layer = TapeLayer;
            Tape.Content.gameObject.layer = TapeLayer;
            Tape.Canvas.transform.SetPositionAndRotation(TapeStudio, Quaternion.identity);
        }

        private static void HideTapeView()
        {
            if (_tapeCam != null) _tapeCam.enabled = false;
            if (_tapeQuad != null) _tapeQuad.gameObject.SetActive(false);
        }

        private static void Unmount(Card card, Component ctrl)
        {
            if (ctrl == null || ctrl.Pointer != card.Attached) return;
            card.Attached = IntPtr.Zero;
            card.Root = null;
            if (card.Canvas != null) card.Canvas.gameObject.SetActive(false);
            if (card == Tape) HideTapeView();
        }

        // ------------------------------------------------------------------ objectives

        public static void Attach(ObjectivesController ctrl)
        {
            if (!VRConfig.ObjectivesOnHand.Value || ctrl == null || VRRig.Root == null) return;
            try
            {
                if (!Mount(Objective, ctrl)) return;
                ShowObjectiveView();
                Objective.Fit = () => Fit(ctrl);
                Fit(ctrl);
            }
            catch (Exception e) { ModLog.Warning($"[VR] Objectives on hand: {e.Message}"); }
        }

        /// <summary>Centres the card on the canvas and sizes it to sit on the back of the hand.</summary>
        public static void Fit(ObjectivesController ctrl)
        {
            if (ctrl == null || ctrl.Pointer != Objective.Attached || Objective.Content == null) return;
            try
            {
                var visuals = ctrl.m_Visuals;
                if (visuals == null) return;
                var root = ((Component)ctrl).GetComponent<RectTransform>();
                root.anchorMin = root.anchorMax = new Vector2(0.5f, 0.5f);
                root.anchoredPosition = -ctrl.m_VisualsOriginPosition; // the card's resting spot becomes the centre

                // The card sits under the game's own scaling inside our canvas; its width has to be measured in our
                // canvas's units, or the card came out a couple of millimetres wide.
                var canvasT = Objective.Canvas.transform;
                float rel = Mathf.Abs(visuals.lossyScale.x) / Mathf.Max(1e-9f, Mathf.Abs(canvasT.lossyScale.x));
                float width = Mathf.Max(50f, visuals.rect.width) * Mathf.Max(1e-6f, rel);
                float s = CardWidth * VRRig.WorldScale / width;
                canvasT.localScale = new Vector3(s, s, s);
                canvasT.SetPositionAndRotation(ObjectiveStudio, Quaternion.identity);
                // The card carries an offset of its own (about 60 units deep, and off to one side): whatever its
                // anchors say, its picture is moved onto the middle of our canvas, where its camera looks.
                var middle = visuals.TransformPoint(visuals.rect.center);
                root.position += canvasT.position - middle;
                float height = Mathf.Max(50f, visuals.rect.height) * Mathf.Max(1e-6f, rel) * s;
                FrameObjective(CardWidth * VRRig.WorldScale, height);
            }
            catch (Exception e) { ModLog.Warning($"[VR] Objectives fit: {e.Message}"); }
        }

        /// <summary>Takes over the card if it is not ours yet (made before the headset was ready, or made again).</summary>
        public static void EnsureAttached(ObjectivesController ctrl)
        {
            if (ctrl == null || ctrl.Pointer == Objective.Attached) return;
            Attach(ctrl);
        }

        /// <summary>A new objective on the card already ours: it shows in front of you again before going to the wrist.</summary>
        public static void Announce(ObjectivesController ctrl)
        {
            if (ctrl == null) return;
            if (ctrl.Pointer != Objective.Attached) { Attach(ctrl); return; }
            Restart();
        }

        private static void Restart()
        {
            _flying = false;
            _objShownAt = Time.unscaledTime;
        }

        public static void Detach(ObjectivesController ctrl)
        {
            bool ours = ctrl != null && ctrl.Pointer == Objective.Attached;
            Unmount(Objective, ctrl);
            if (ours) HideObjectiveView();
        }

        // ------------------------------------------------------------------ the objective, in front of your face

        private static readonly Vector3 ObjectiveStudio = new Vector3(0f, -5900f, 0f);
        private const float FaceCardMetres = 0.34f;     // width of the card as you see it
        private const float FaceDistance = 0.8f;        // metres in front of your eyes
        private const float FaceDrop = 0.1f;            // metres below eye level
        private static Camera _objCam;
        private static RenderTexture _objTexture;
        private static Transform _objQuad;
        private static float _objAspect = 1.5f;
        private const float FaceSeconds = 1f;
        private const float GrowSeconds = 0.25f;           // it appears in front of you, following your gaze
        private const float FlySeconds = 0.9f;          // and almost at once floats down onto the wrist
        private const float WristCardMetres = 0.15f;    // and stays there this wide until the game puts it away
        private static float _objShownAt;
        private static Vector3 _flyFromPos;
        private static Quaternion _flyFromRot;
        private static float _flyFromWidth;
        private static bool _flying;
        private static Vector3 _faceSpot;
        private static Quaternion _faceRot;

        /// <summary>
        /// The objective is photographed by its own camera, like the tape's card, and shown on a panel floating in
        /// front of you that nothing in the level can hide. On the wrist it never showed.
        /// </summary>
        private static void ShowObjectiveView()
        {
            if (_objCam == null)
            {
                _objTexture = new RenderTexture(1536, 1024, 24, RenderTextureFormat.ARGB32) { name = "BendyVR_ObjectiveCard", useMipMap = true, autoGenerateMips = true, hideFlags = HideFlags.DontUnloadUnusedAsset };
                _objTexture.Create();
                UnityEngine.Object.DontDestroyOnLoad(_objTexture);
                var camGo = new GameObject("BendyVR_ObjectiveCamera");
                UnityEngine.Object.DontDestroyOnLoad(camGo);
                camGo.transform.SetPositionAndRotation(ObjectiveStudio - Vector3.forward * 10f, Quaternion.identity);
                _objCam = camGo.AddComponent<Camera>();
                _objCam.orthographic = true;
                _objCam.cullingMask = 1 << TapeLayer;
                _objCam.clearFlags = CameraClearFlags.SolidColor;
                _objCam.backgroundColor = new Color(0f, 0f, 0f, 0f);
                _objCam.targetTexture = _objTexture;
                _objCam.depth = -47;
                _objCam.nearClipPlane = 0.1f;
                _objCam.farClipPlane = 20f;
                _objCam.useOcclusionCulling = false;
                _objCam.allowHDR = false;
                _objCam.allowMSAA = false;

                var quad = GameObject.CreatePrimitive(PrimitiveType.Quad);
                quad.name = "BendyVR_ObjectivePanel";
                UnityEngine.Object.Destroy(quad.GetComponent<Collider>());
                UnityEngine.Object.DontDestroyOnLoad(quad);
                var material = new Material(Shader.Find("UI/Default")) { mainTexture = _objTexture, renderQueue = 3990 };
                material.SetInt("unity_GUIZTestMode", (int)UnityEngine.Rendering.CompareFunction.Always);
                var renderer = quad.GetComponent<MeshRenderer>();
                renderer.sharedMaterial = material;
                renderer.shadowCastingMode = UnityEngine.Rendering.ShadowCastingMode.Off;
                renderer.receiveShadows = false;
                _objQuad = quad.transform;
            }
            _objCam.enabled = true;
            Restart();
            Objective.Canvas.gameObject.layer = TapeLayer;
            Objective.Content.gameObject.layer = TapeLayer;
            Objective.Canvas.transform.SetPositionAndRotation(ObjectiveStudio, Quaternion.identity);
        }

        private static void HideObjectiveView()
        {
            if (_objCam != null) _objCam.enabled = false;
            if (_objQuad != null) _objQuad.gameObject.SetActive(false);
        }

        /// <summary>Frames the card for its camera once it has been sized.</summary>
        private static void FrameObjective(float width, float height)
        {
            if (_objCam == null || width <= 0f || height <= 0f) return;
            _objAspect = width / height;
            _objCam.aspect = _objAspect;
            _objCam.orthographicSize = height * 0.5f * 1.08f;
        }

        /// <summary>
        /// It appears in front of you, a little below eye level, and stays where it appeared (it does not follow your
        /// head); almost at once it floats down onto the back of the off hand's wrist, and rides there like a watch.
        /// </summary>
        private static void PlaceObjective(float ws, Transform hand, Vector3 worldFinger, Vector3 worldBack, Vector3 textUp)
        {
            var head = VRRig.Head;
            if (head == null || _objQuad == null) return;
            float age = Time.unscaledTime - _objShownAt;
            if (age >= FaceSeconds && hand != null)
            {
                WristPose(hand, worldFinger, worldBack, textUp, ws, out var wristPos, out var wristRot);
                float wristWidth = WristCardMetres * 1.08f * ws;
                if (!_flying)
                {
                    _flying = true;
                    _flyFromPos = _objQuad.position;
                    _flyFromRot = _objQuad.rotation;
                    _flyFromWidth = _objQuad.localScale.x;
                }
                float t = Mathf.Clamp01((age - FaceSeconds) / FlySeconds);
                t = t * t * (3f - 2f * t);
                // An arc: it dips as it goes, rather than sliding straight through you.
                var pos = Vector3.Lerp(_flyFromPos, wristPos, t) + Vector3.down * (Mathf.Sin(t * Mathf.PI) * 0.08f * ws);
                float width = Mathf.Lerp(_flyFromWidth, wristWidth, t);
                _objQuad.SetPositionAndRotation(pos, Quaternion.Slerp(_flyFromRot, wristRot, t));
                _objQuad.localScale = new Vector3(width, width / Mathf.Max(0.2f, _objAspect), 1f);
                _objQuad.gameObject.SetActive(true);
                return;
            }
            // In front of you, following where you look until it leaves for the wrist.
            var forward = head.forward; forward.y = 0f;
            if (forward.sqrMagnitude < 1e-4f) forward = head.up; // looking straight down
            forward.y = 0f;
            forward.Normalize();
            _faceSpot = head.position + forward * (FaceDistance * ws) - Vector3.up * (FaceDrop * ws);
            var face = _faceSpot - head.position;
            _faceRot = Quaternion.LookRotation(face.sqrMagnitude > 1e-6f ? face : forward, Vector3.up);
            _objQuad.SetPositionAndRotation(_faceSpot, _faceRot);
            // It grows in place over a moment rather than popping up.
            float grow = Mathf.Clamp01(age / GrowSeconds);
            grow = grow * grow * (3f - 2f * grow);
            float w = FaceCardMetres * 1.08f * ws * Mathf.Max(0.02f, grow);
            _objQuad.localScale = new Vector3(w, w / Mathf.Max(0.2f, _objAspect), 1f);
            _objQuad.gameObject.SetActive(true);
        }

        /// <summary>
        /// On the back of the wrist, facing out of the back of the hand, read like a watch: the writing runs along the
        /// forearm with its top edge away from your eyes, so it is never upside down or mirrored to you.
        /// </summary>
        private static void WristPose(Transform hand, Vector3 worldFinger, Vector3 worldBack, Vector3 textUp, float ws, out Vector3 pos, out Quaternion rot)
        {
            // The hand's skeleton gives the palm side here: the back of the hand is the other way.
            var back = -worldBack;
            pos = hand.position + (worldFinger * AlongHand + back * AboveBack) * ws;
            // Fixed to the wrist like a watch face, the right way up as you raise the wrist to look at it. Turning the
            // hand turns it with the hand; it never flips over on its own.
            var up = Vector3.ProjectOnPlane(textUp, back);
            if (up.sqrMagnitude < 1e-6f) up = Vector3.ProjectOnPlane(worldFinger, back);
            rot = Quaternion.LookRotation(-back, up.normalized);
        }

        /// <summary>For tests: whether the objective panel is up, and where.</summary>
        internal static string DebugObjectivePanel()
        {
            if (_objQuad == null) return "no panel";
            var head = VRRig.Head;
            return $"panel shown={_objQuad.gameObject.activeSelf} {(head != null ? Vector3.Distance(head.position, _objQuad.position) / VRRig.WorldScale : -1f):F2} m from the eyes, {_objQuad.localScale.x / VRRig.WorldScale:F2} m wide, camera on={_objCam.enabled}";
        }

        /// <summary>For tests: how much of the objective camera's picture is drawn.</summary>
        internal static string DebugObjectivePicture()
        {
            if (_objCam == null || _objTexture == null) return "no camera";
            _objCam.Render();
            var prev = RenderTexture.active;
            RenderTexture.active = _objTexture;
            var tex = new Texture2D(_objTexture.width, _objTexture.height, TextureFormat.RGBA32, false);
            tex.ReadPixels(new Rect(0, 0, _objTexture.width, _objTexture.height), 0, 0);
            RenderTexture.active = prev;
            int drawn = 0; var px = tex.GetPixels32();
            for (int i = 0; i < px.Length; i += 7) if (px[i].a > 20) drawn++;
            UnityEngine.Object.Destroy(tex);
            string vis = "-";
            try
            {
                var groups = Objective.Root.GetComponentsInChildren<CanvasGroup>(true);
                vis = "";
                foreach (var g in groups) vis += $"{g.name} alpha {g.alpha:F2}; ";
            }
            catch { }
            try
            {
                foreach (var g in Objective.Root.GetComponentsInChildren<UnityEngine.UI.Graphic>(true))
                {
                    if (g.name != "BG" && g.name != "ObjectiveLbl") continue;
                    vis += $"[{g.name} at {g.rectTransform.position:F2} on={g.enabled} active={g.gameObject.activeInHierarchy} layer={g.gameObject.layer} color a={g.color.a:F2} renderer a={g.canvasRenderer.GetAlpha():F2} culled={g.canvasRenderer.cull} canvas={(g.canvas != null ? g.canvas.name + " " + g.canvas.renderMode + " layer " + g.canvas.gameObject.layer + " enabled " + g.canvas.enabled : "none")}] ";
                }
                vis += $" root active={Objective.Root.gameObject.activeInHierarchy} root parent={(Objective.Root.parent != null ? Objective.Root.parent.name : "none")}";
            }
            catch (Exception e) { vis += " " + e.Message; }
            return $"drawn {drawn * 7 * 100 / Mathf.Max(1, px.Length)}% of the picture; camera size {_objCam.orthographicSize:F2} at {_objCam.transform.position:F1}, canvas at {Objective.Canvas.transform.position:F1} scale {Objective.Canvas.transform.localScale.x:F5}; {vis}";
        }

        internal static void TestShowObjective(ObjectivesController ctrl)
        {
            if (!Mount(Objective, ctrl)) return;
            ShowObjectiveView();
            Objective.Fit = () => Fit(ctrl);
            Fit(ctrl);
            PlaceObjective(VRRig.WorldScale, null, Vector3.forward, Vector3.up, Vector3.forward);
        }

        /// <summary>For tests: the card on the wrist; does its top edge stay on the thumb side as the hand turns?</summary>
        internal static string TestWristTurn(Transform hand)
        {
            _objShownAt = Time.unscaledTime - 10f;
            string r = "";
            var start = hand.rotation;
            foreach (var deg in new[] { 0f, 60f, 120f, 180f })
            {
                hand.rotation = Quaternion.AngleAxis(deg, hand.forward) * start;
                PlaceObjective(VRRig.WorldScale, hand, hand.forward, hand.up, -hand.right);
                r += $"turned {deg:F0}: top toward thumb {Vector3.Dot(_objQuad.up, hand.right):F2}, faces off the back {Vector3.Dot(-_objQuad.forward, -hand.up):F2}; ";
            }
            hand.rotation = start;
            return r;
        }

        /// <summary>For tests: the card in its first second, with the head turned since it appeared.</summary>
        internal static string TestFaceFollow(float age)
        {
            _objShownAt = Time.unscaledTime - age;
            _flying = false;
            PlaceObjective(VRRig.WorldScale, null, Vector3.forward, Vector3.up, Vector3.right);
            var head = VRRig.Head;
            var to = (_objQuad.position - head.position); to.y = 0f;
            var fwd = head.forward; fwd.y = 0f;
            return $"{age:F1} s: {Vector3.Angle(to, fwd):F0} degrees off where you look";
        }

        /// <summary>For tests: where the card is this long after it was shown, with a stand-in wrist.</summary>
        internal static string TestPlaceObjective(Transform hand, float age)
        {
            _objShownAt = Time.unscaledTime - age;
            PlaceObjective(VRRig.WorldScale, hand, hand.forward, hand.up, hand.right);
            var head = VRRig.Head;
            // The readable side faces out along the quad's -forward; for you to read it, that points back at your eyes.
            float facing = Vector3.Dot(-_objQuad.forward, (head.position - _objQuad.position).normalized);
            float topAway = Vector3.Dot(_objQuad.up, Vector3.ProjectOnPlane(_objQuad.position - head.position, _objQuad.forward).normalized);
            float backSide = Vector3.Dot(_objQuad.position - hand.position, -hand.up);
            return $"{age:F1} s: {Vector3.Distance(_objQuad.position, hand.position) / VRRig.WorldScale:F2} m from the wrist, {Vector3.Distance(_objQuad.position, head.position) / VRRig.WorldScale:F2} m from the eyes, {_objQuad.localScale.x / VRRig.WorldScale:F2} m wide, faces you {facing:F2}, top away {topAway:F2}, on the back side {backSide / VRRig.WorldScale:F2}";
        }

        /// <summary>For tests: mounts the objective card without a headset, and says how big its writing comes out.</summary>
        internal static string TestObjective(ObjectivesController ctrl)
        {
            if (!Mount(Objective, ctrl)) return "could not mount";
            Objective.Fit = () => Fit(ctrl);
            Fit(ctrl);
            Canvas.ForceUpdateCanvases();
            float ws = VRRig.WorldScale;
            var sb = new System.Text.StringBuilder();
            var visuals = ctrl.m_Visuals;
            sb.Append($"visuals {visuals.rect.size:F0}, card {visuals.rect.width * Objective.Canvas.transform.lossyScale.x / ws * 100f:F1} cm wide; ");
            foreach (var g in ((Component)ctrl).GetComponentsInChildren<UnityEngine.UI.Graphic>(true))
            {
                var rt = g.rectTransform;
                float h = rt.rect.height * rt.lossyScale.y / ws * 100f, w = rt.rect.width * rt.lossyScale.x / ws * 100f;
                string font = "";
                var tmp = g.TryCast<TMPro.TMP_Text>();
                if (tmp != null) font = $" font {tmp.fontSize:F0} -> {tmp.fontSize * rt.lossyScale.y / ws * 100f:F2} cm, '{(tmp.text ?? "").Replace("\n", " ")}'";
                sb.Append($"[{g.name} {g.GetIl2CppType().Name} active={g.gameObject.activeInHierarchy} {w:F1}x{h:F1} cm{font}] ");
            }
            return sb.ToString();
        }

        // ------------------------------------------------------------------ the tape you are listening to

        public static void AttachTape(AudioLogModalController ctrl)
        {
            if (!VRConfig.ObjectivesOnHand.Value || ctrl == null || VRRig.Root == null) return;
            try
            {
                if (!Mount(Tape, ctrl)) return;
                _tapeCard = ctrl;
                ShowTapeView();
                Tape.Fit = () => FitTape(ctrl);
                FitTape(ctrl);
            }
            catch (Exception e) { ModLog.Warning($"[VR] Tape card on hand: {e.Message}"); }
        }

        /// <summary>Developer check: mounts the tape card without a headset and reports what it became.</summary>
        internal static Transform TestAttachTape(AudioLogModalController ctrl)
        {
            Mount(Tape, ctrl);
            _tapeCard = ctrl;
            ShowTapeView();
            FitTape(ctrl);
            FitTape(ctrl);
            return Tape.Canvas.transform;
        }

        /// <summary>Developer check: stands the card at a chosen spot, facing a chosen viewer.</summary>
        internal static void TestPlaceTape(Vector3 spot, Vector3 viewer)
        {
            _tapeSpot = spot;
            Tape.Placed = true;
            ShowAt(viewer);
        }

        /// <summary>Keeps the game's own card design and sets its real-world size from the artwork.</summary>
        public static void FitTape(AudioLogModalController ctrl)
        {
            if (ctrl == null || ctrl.Pointer != Tape.Attached || Tape.Content == null) return;
            try
            {
                if (ctrl.m_NameLbl == null || ctrl.m_LogLbl == null) return;

                // The card arrives scaled for the screen canvas it came from, which made the text tiny on the hand.
                Tape.Root.localScale = Vector3.one;

                var log = ctrl.m_LogLbl;
                // The card shrinks to nothing while you are out of earshot of the tape: there is nothing to measure then.
                float shown = log.rectTransform.lossyScale.y / Mathf.Max(1e-6f, Tape.Canvas.transform.lossyScale.y);
                if (shown < 0.05f) { Tape.RefitUntil = Time.unscaledTime + SettleSeconds; return; }

                var corners = new Il2CppInterop.Runtime.InteropTypes.Arrays.Il2CppStructArray<Vector3>(4);
                Vector2 min = new Vector2(float.MaxValue, float.MaxValue), max = new Vector2(float.MinValue, float.MinValue);
                foreach (var label in new[] { ctrl.m_NameLbl.rectTransform, ctrl.m_LogLbl.rectTransform })
                {
                    label.GetWorldCorners(corners);
                    for (int i = 0; i < 4; i++)
                    {
                        Vector2 p = Tape.Content.InverseTransformPoint(corners[i]);
                        min = Vector2.Min(min, p);
                        max = Vector2.Max(max, p);
                    }
                }
                Tape.Root.anchoredPosition -= (min + max) * 0.5f;

                float metresPerUnit = TapeCardMetres / Mathf.Max(50f, ctrl.m_LogLbl.rectTransform.rect.width); // the text column is as wide as the card
                float s = metresPerUnit * VRRig.WorldScale;
                Tape.Canvas.transform.localScale = new Vector3(s, s, s);
                Tape.HalfHeight = (max.y - min.y) * 0.6f * metresPerUnit; // the artwork reaches a little past the text

                if (_tapeCam != null)
                {
                    // Generous margins: the photograph's empty edges are transparent, and the artwork is never cut off.
                    float half = Mathf.Max(Tape.HalfHeight, TapeCardMetres * 0.5f / TapeViewAspect) * VRRig.WorldScale * 1.6f;
                    _tapeCam.orthographicSize = half;
                    _tapeQuad.localScale = new Vector3(half * 2f * TapeViewAspect, half * 2f, 1f);
                }
            }
            catch (Exception e) { ModLog.Warning($"[VR] Tape card fit: {e.Message}"); }
        }

        public static void DetachTape(AudioLogModalController ctrl) => Unmount(Tape, ctrl);

        // ------------------------------------------------------------------ per frame

        /// <summary>Per frame, only while a card is attached: lies on the back of the off hand, like a wristwatch.</summary>
        public static void Update()
        {
            if (Objective.Attached == IntPtr.Zero && Tape.Attached == IntPtr.Zero) return;
            var hand = VRRig.OffHand;
            if (hand == null) return;

            bool left = VRRig.Off == Hand.Left;
            Vector3 finger = new Vector3(0, -0.35f, 1f), thumb = new Vector3(left ? 0.3f : -0.3f, 1f, 0.4f);
            if (left ? VRInput.RefValidL : VRInput.RefValidR)
            {
                var refs = left ? VRInput.RefBonePosL : VRInput.RefBonePosR;
                finger = refs[12];
                thumb = refs[3];
            }
            finger.Normalize();
            var back = Vector3.Cross(finger, thumb).normalized * (left ? -1f : 1f);
            finger = Vector3.ProjectOnPlane(finger, back).normalized;
            var thumbSide = Vector3.ProjectOnPlane(Vector3.ProjectOnPlane(thumb, back), finger).normalized;

            float ws = VRRig.WorldScale;
            var worldBack = hand.rotation * back;
            var worldFinger = hand.rotation * finger;
            var textUp = hand.rotation * -thumbSide; // text runs along the arm, read with the wrist turned toward you
            Place(Objective, hand, worldFinger, worldBack, textUp, ws);
            Place(Tape, hand, worldFinger, worldBack, textUp, ws);
        }

        private static void Place(Card card, Transform hand, Vector3 worldFinger, Vector3 worldBack, Vector3 textUp, float ws)
        {
            if (card.Attached == IntPtr.Zero || card.Canvas == null) return;
            try
            {
                // The game's UI manager can move a card back onto its own canvas after opening it.
                if (card.Root != null && card.Root.parent != card.Content)
                {
                    Seat(card);
                    card.RefitUntil = Time.unscaledTime + SettleSeconds;
                }
                if (Time.unscaledTime < card.RefitUntil && Time.unscaledTime >= card.NextRefit)
                {
                    card.NextRefit = Time.unscaledTime + 0.2f;
                    card.Fit?.Invoke();
                }
            }
            catch
            {
                card.Attached = IntPtr.Zero;
                card.Root = null;
                card.Canvas.gameObject.SetActive(false);
                if (card == Tape) HideTapeView();
                return;
            }

            if (card == Tape) { PlaceTape(ws); return; }
            if (card == Objective) { PlaceObjective(ws, hand, worldFinger, worldBack, textUp); return; }

            var pos = hand.position + (worldFinger * card.Along + worldBack * AboveBack) * ws;
            card.Canvas.transform.SetPositionAndRotation(pos, Quaternion.LookRotation(-worldBack, textUp));
        }

        /// <summary>The tape's card stays put beside the tape at eye height, turning only to keep facing you.</summary>
        private static void PlaceTape(float ws)
        {
            var head = VRRig.Head;
            if (head == null) return;
            if (!Tape.Placed)
            {
                _tapeSpot = FindTapeSpot(head.position, ws);
                Tape.Placed = true;
            }
            ShowAt(head.position);
        }

        private static void ShowAt(Vector3 viewer)
        {
            if (_tapeQuad == null) return;
            var facing = _tapeSpot - viewer;
            facing.y = 0f;
            _tapeQuad.SetPositionAndRotation(_tapeSpot, facing.sqrMagnitude > 1e-4f ? Quaternion.LookRotation(facing, Vector3.up) : _tapeQuad.rotation);
            _tapeQuad.gameObject.SetActive(true);
        }

        /// <summary>To one side of the tape as you face it, on whichever side has room; in front of it if neither has.</summary>
        internal static Vector3 FindTapeSpot(Vector3 viewer, float ws)
        {
            var tape = _tapeCard != null && _tapeCard.m_DataVO != null ? _tapeCard.m_DataVO.LogWorldPosition : viewer;
            var toViewer = viewer - tape;
            toViewer.y = 0f;
            toViewer = toViewer.sqrMagnitude > 1e-4f ? toViewer.normalized : Vector3.forward;
            var side = Vector3.Cross(Vector3.up, toViewer);

            var from = tape + toViewer * (0.15f * ws);
            from.y = Mathf.Max(tape.y + 0.15f * ws, viewer.y - 0.05f * ws);
            float reach = (TapeCardMetres * 0.5f + TapeSideGap) * ws;
            foreach (var spot in new[] { from + side * reach, from - side * reach })
                if (!Physics.Linecast(from, spot, VRHandPhysics.WorldMask, QueryTriggerInteraction.Ignore)
                    && !Physics.CheckSphere(spot, 0.1f * ws, VRHandPhysics.WorldMask, QueryTriggerInteraction.Ignore))
                    return spot;
            return from + toViewer * (0.45f * ws);
        }

        private static void SetLayer(Transform t, int layer)
        {
            t.gameObject.layer = layer;
            for (int i = 0; i < t.childCount; i++) SetLayer(t.GetChild(i), layer);
        }
    }
}
