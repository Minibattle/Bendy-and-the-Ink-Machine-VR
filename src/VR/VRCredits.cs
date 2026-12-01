using System;
using System.IO;
using System.IO.Compression;
using System.Reflection;
using UnityEngine;
using UnityEngine.Rendering;

namespace BendyVR.VR
{
    /// <summary>
    /// The game's closing credits (its scrolling credits screen). On a monitor they fill the screen; in the headset
    /// they are shown on a gently curved screen in front of you with everything else hidden, the apartment you came
    /// from included. Once the credits have scrolled to the studio's copyright, "Converted to VR by Minibattle Lop"
    /// floats up in front of the screen, and fades away before the Bendy logo comes on.
    /// </summary>
    internal static class VRCredits
    {
        private const int ScreenLayer = 31;           // drawn on its own: the eyes see only this while the credits run
        private const float DistanceMetres = 3.2f;
        private const float ArcDegrees = 92f;         // about 5 m wide: most of your view
        private const int Segments = 24;
        private const float TextDistanceMetres = 2.4f;
        private const float TextWidthMetres = 1.5f;

        private static CreditsScreenController _credits;
        private static GameObject _root;
        private static Material _screenMat, _textMat;
        private static Texture2D _textTex;
        private static float _endReachedAt = -1f, _shownAt = -1f;

        // Their timeline, measured in game: the scroll reaches the copyright at its bottom; the Bendy face follows.
        private const float TextDelay = 1.0f, TextFadeIn = 1.0f, TextHold = 3.0f, TextFadeOut = 1.0f;

        public static bool Active => _credits != null;

        /// <summary>The credits have reached their own end (an unlock card may follow): a press goes to the game then.</summary>
        public static bool Completed;


        /// <summary>The credits are on their way out (a skip went through).</summary>
        public static bool Quitting
        {
            get { try { return _credits != null && _credits.m_IsQuitting; } catch { return false; } }
        }

        public static void Begin(CreditsScreenController credits)
        {
            End();
            _credits = credits;
            _last = credits;
            _triggerLabel = null;
            _awaitLogged = false;
            Completed = false;
            QuitSent = false;
            _endReachedAt = _shownAt = -1f;
            try { Build(); ModLog.Msg("[VR] Credits: on a curved screen, everything else hidden."); }
            catch (Exception e) { ModLog.Warning($"[VR] Credits screen: {e.Message}"); }
        }

        private static float _tweenScale = -1f;
        private const float FastForward = 60f;

        /// <summary>
        /// Ends the credits by running them to their end, fast: their whole timeline (the scroll, its fades and the
        /// ending that restarts the game to the title) at sixty times speed. Ending them early instead (their skip, or
        /// their ending called before the scroll was through) restarted the game in a way that lost the title menu.
        /// </summary>
        public static void Finish()
        {
            if (_credits == null || Completed || _tweenScale >= 0f) return;
            _tweenScale = DG.Tweening.DOTween.timeScale;
            DG.Tweening.DOTween.timeScale = _tweenScale * FastForward;
            VRSystem.Fade(0.3f, 1f); // the rush of names is not shown; the menu after them fades in as ever
            ModLog.Msg("[VR] Credits: running to their end, fast.");
        }

        /// <summary>Their ending has run (the game's ActualComplete): back to normal speed for what follows.</summary>
        public static void OnCompleted()
        {
            Completed = true;
            StopFastForward(); // the unlock card and the restart after it run at their own pace
        }

        private static CreditsScreenController _last;   // kept after the curved screen goes: the card may outlast it
        private static bool _awaitLogged;

        private static bool CardShown(CreditsScreenController c)
        {
            try { var g = c.m_UnlockCanvasGroup; return g != null && g.gameObject.activeInHierarchy && g.alpha > 0.5f; }
            catch { return false; }
        }

        /// <summary>
        /// The Seeing Tool unlock card is up and waits for Space to go on to the menu. The game shows it after the
        /// credits' ending (ActualComplete) has run, then lets it be quit (m_CanActuallyQuit) until the press.
        /// </summary>
        public static bool AwaitingPress
        {
            get
            {
                var c = _last;
                if (c == null) return false;
                bool alive, waiting = false;
                try
                {
                    alive = ((Component)c).gameObject != null;
                    if (alive) waiting = !c.m_IsQuitting && c.m_CanActuallyQuit && CardShown(c);
                }
                catch { alive = false; }
                if (!alive) { _last = null; return false; }
                if (waiting && !_awaitLogged)
                {
                    _awaitLogged = true;
                    StopFastForward(); // what follows runs at its own pace
                    ModLog.Msg("[VR] Unlock card up: waiting for a trigger press (the game's Space) to go on.");
                }
                return waiting;
            }
        }

        private static float _cardPressedAt = -100f;
        private static bool _recovering;

        /// <summary>The card was pressed on: the game now quits the credits and restarts to its title.</summary>
        public static void CardPressed() => _cardPressedAt = Time.unscaledTime;

        /// <summary>
        /// The game's way on from the unlock card restarts to the title and then throws the new title away (seen in
        /// testing: the title is disposed right after it is made, leaving you in the dark). Once, shortly after a
        /// press on the card, a title lost like that is replaced by running the game's restart again.
        /// </summary>
        public static void TitleLost()
        {
            if (_recovering || Time.unscaledTime - _cardPressedAt > 30f) return;
            _recovering = true;
            ModRunner.Start(Recover());
        }

        private static System.Collections.IEnumerator Recover()
        {
            float until = Time.unscaledTime + 2f;
            while (Time.unscaledTime < until) yield return null;
            bool title = false;
            try { title = UnityEngine.Object.FindObjectOfType<TitleScreenController>() != null; } catch { }
            if (title || MenuStage.Active) { _recovering = false; yield break; }
            _cardPressedAt = -100f; // once
            ModLog.Msg("[VR] The title menu was lost after the unlock card: restarting to it again.");
            VRSystem.BeginQuitBlack();
            try { UnityEngine.SceneManagement.SceneManager.LoadScene("Reset"); }
            catch (Exception e) { ModLog.Warning($"[VR] Restart to the title: {e.Message}"); }
            _recovering = false;
        }

        private static TMPro.TextMeshProUGUI _triggerLabel;

        /// <summary>
        /// The unlock card asks for SPACE (a picture of the key) or a pad's A button: in the headset it is the trigger,
        /// so both are hidden and "TRIGGER" is written in their place, in the game's own font.
        /// </summary>
        private static void RelabelPrompt()
        {
            var c = _credits;
            if (c == null) return;
            try
            {
                var card = c.m_UnlockCanvasGroup;
                if (card == null || card.alpha <= 0.01f) return; // only once the card comes in: nothing to do each frame before
                var key = c.m_Keyboard;
                if (key == null) return;
                var keyImage = key.GetComponent<UnityEngine.UI.Image>();
                if (keyImage != null && keyImage.enabled) keyImage.enabled = false;
                TMPro.TMP_FontAsset font = null;
                var pad = c.m_Controller;
                if (pad != null)
                {
                    var padImage = pad.GetComponent<UnityEngine.UI.Image>();
                    if (padImage != null && padImage.enabled) padImage.enabled = false;
                    foreach (var t in pad.GetComponentsInChildren<TMPro.TextMeshProUGUI>(true))
                    {
                        if (font == null) font = t.font;
                        if (t.enabled) t.enabled = false;
                    }
                }
                if (_triggerLabel != null) return;
                var keyRect = key.GetComponent<RectTransform>();
                var go = new GameObject("BendyVR_TriggerPrompt") { layer = key.layer };
                var rect = go.AddComponent<RectTransform>();
                rect.SetParent(key.transform.parent, false);
                rect.anchorMin = keyRect.anchorMin; rect.anchorMax = keyRect.anchorMax; rect.pivot = keyRect.pivot;
                rect.anchoredPosition = keyRect.anchoredPosition;
                rect.sizeDelta = new Vector2(Mathf.Max(keyRect.rect.width * 3f, 240f), Mathf.Max(keyRect.rect.height, 40f));
                var label = go.AddComponent<TMPro.TextMeshProUGUI>();
                if (font != null) label.font = font;
                label.text = "TRIGGER";
                label.fontSize = 30f;
                label.color = Color.white;
                label.alignment = TMPro.TextAlignmentOptions.Center;
                label.enableWordWrapping = false;
                label.raycastTarget = false;
                _triggerLabel = label;
            }
            catch (Exception e) { ModLog.Warning($"[VR] Card prompt: {e.Message}"); _triggerLabel = null; }
        }

        /// <summary>Space did not move the card on (for the log).</summary>
        public static void ReportCard()
        {
            var c = _last;
            try { if (c != null) ModLog.Warning($"[VR] Card: still up after the press (quitting {c.m_IsQuitting}, can quit {c.m_CanQuit}/{c.m_CanActuallyQuit})."); }
            catch { }
        }

        /// <summary>The game has gone to the menu (or a level): nothing more waits on the credits.</summary>
        public static void ForgetTimeline() { _last = null; _awaitLogged = false; }

        /// <summary>A skip has sent the game to its menu: nothing more is done with the credits.</summary>
        public static bool QuitSent { get; internal set; }

        /// <summary>
        /// Skipping the credits: back to the main menu, once. The game has no pause menu during them, so they are run to
        /// their own end (which goes to the menu); a press on their unlock card after that restarted the game a second
        /// time while the first restart was under way, which threw the new title menu away and left you in the dark.
        /// </summary>
        public static void QuitToMenu()
        {
            if (_credits == null || QuitSent || Completed) return; // their own ending already goes to the menu
            Finish();
            QuitSent = true;
        }

        private static void StopFastForward()
        {
            if (_tweenScale < 0f) return;
            DG.Tweening.DOTween.timeScale = _tweenScale;
            _tweenScale = -1f;
        }

        public static void End()
        {
            StopFastForward();
            if (_root != null) UnityEngine.Object.Destroy(_root);
            _root = null;
            _credits = null;
        }

        /// <summary>Per frame: follows the credits and runs the text.</summary>
        public static void Update()
        {
            if (_credits == null) return;
            bool alive;
            try { alive = ((Component)_credits).gameObject != null && ((Component)_credits).gameObject.activeInHierarchy; } catch { alive = false; }
            if (!alive) { End(); return; }
            RelabelPrompt();
            if (_root == null) return;
            try
            {
                float scroll = _credits.m_ScrollView != null ? _credits.m_ScrollView.verticalNormalizedPosition : 1f;
                if (_endReachedAt < 0f && scroll <= 0.002f) _endReachedAt = Time.unscaledTime;
                float a = 0f;
                if (_endReachedAt >= 0f)
                {
                    float t = Time.unscaledTime - _endReachedAt - TextDelay;
                    a = t < 0f ? 0f : t < TextFadeIn ? t / TextFadeIn : t < TextFadeIn + TextHold ? 1f
                      : Mathf.Clamp01(1f - (t - TextFadeIn - TextHold) / TextFadeOut);
                }
                if (_textMat != null) _textMat.color = new Color(1f, 1f, 1f, a);
            }
            catch { /* the credits are going */ }
        }

        // ------------------------------------------------------------------ the eyes see only the credits

        private static int _mask;
        private static CameraClearFlags _clear;
        private static Color _background;

        public static void BeforeEyes(Camera cam)
        {
            if (_root == null) return;
            _mask = cam.cullingMask; _clear = cam.clearFlags; _background = cam.backgroundColor;
            cam.cullingMask = 1 << ScreenLayer;
            cam.clearFlags = CameraClearFlags.SolidColor;
            cam.backgroundColor = Color.black;
        }

        public static void AfterEyes(Camera cam)
        {
            if (_root == null) return;
            cam.cullingMask = _mask; cam.clearFlags = _clear; cam.backgroundColor = _background;
        }

        // ------------------------------------------------------------------ building

        private static void Build()
        {
            var head = VRRig.Head;
            float ws = VRRig.WorldScale;
            var forward = head.forward; forward.y = 0f;
            if (forward.sqrMagnitude < 1e-4f) forward = Vector3.forward;
            _root = new GameObject("BendyVR_Credits");
            _root.layer = ScreenLayer;
            _root.transform.SetPositionAndRotation(head.position, Quaternion.LookRotation(forward.normalized));

            var ui = VRUI.UiTexture;
            float aspect = ui != null ? (float)ui.height / ui.width : 9f / 16f;
            var screen = CurvedScreen("Screen", ScreenLayer, ui, DistanceMetres * ws, ArcDegrees, aspect, _root.transform, out float height);
            _screenMat = screen.GetComponent<MeshRenderer>().sharedMaterial;
            VRSkipHold.Attach(_root.transform, ScreenLayer);

            // The VR credit, floating between you and the screen.
            _textTex ??= LoadText();
            if (_textTex == null) return;
            var text = GameObject.CreatePrimitive(PrimitiveType.Quad);
            text.name = "ConvertedToVR";
            text.layer = ScreenLayer;
            UnityEngine.Object.Destroy(text.GetComponent<Collider>());
            text.transform.SetParent(_root.transform, false);
            float w = TextWidthMetres * ws;
            // Just under the screen as you see it, so the copyright on it stays clear.
            float under = (height * 0.5f + 0.15f * ws) * TextDistanceMetres / DistanceMetres;
            text.transform.localPosition = new Vector3(0f, -under, TextDistanceMetres * ws);
            text.transform.localScale = new Vector3(w, w * _textTex.height / _textTex.width, 1f);
            _textMat = new Material(Shader.Find("UI/Default")) { mainTexture = _textTex, color = new Color(1f, 1f, 1f, 0f), renderQueue = 3100 };
            var tr = text.GetComponent<MeshRenderer>();
            tr.sharedMaterial = _textMat;
            tr.shadowCastingMode = ShadowCastingMode.Off;
        }

        /// <summary>
        /// A screen curved round its parent's origin (where your head is), facing it along +z: radius away, arcDegrees
        /// wide, as tall as aspect (height over width) asks. Shows texture unlit. height is how tall it came out.
        /// </summary>
        internal static GameObject CurvedScreen(string name, int layer, Texture texture, float radius, float arcDegrees, float aspect, Transform parent, out float height)
        {
            float arc = arcDegrees * Mathf.Deg2Rad;
            height = radius * arc * aspect;
            var verts = new Vector3[(Segments + 1) * 2];
            var uv = new Vector2[verts.Length];
            var tris = new int[Segments * 6];
            for (int i = 0; i <= Segments; i++)
            {
                float u = (float)i / Segments, ang = (u - 0.5f) * arc;
                var at = new Vector3(Mathf.Sin(ang) * radius, 0f, Mathf.Cos(ang) * radius);
                verts[i * 2] = at - Vector3.up * (height * 0.5f);
                verts[i * 2 + 1] = at + Vector3.up * (height * 0.5f);
                uv[i * 2] = new Vector2(u, 0f);
                uv[i * 2 + 1] = new Vector2(u, 1f);
                if (i == Segments) continue;
                int k = i * 6, v = i * 2;
                tris[k] = v; tris[k + 1] = v + 1; tris[k + 2] = v + 2;
                tris[k + 3] = v + 2; tris[k + 4] = v + 1; tris[k + 5] = v + 3;
            }
            var mesh = new Mesh { name = "BendyVR_" + name, vertices = verts, uv = uv, triangles = tris };
            mesh.RecalculateBounds();
            var screen = new GameObject(name) { layer = layer };
            screen.transform.SetParent(parent, false);
            screen.AddComponent<MeshFilter>().sharedMesh = mesh;
            var r = screen.AddComponent<MeshRenderer>();
            r.sharedMaterial = new Material(Shader.Find("Unlit/Texture") ?? Shader.Find("UI/Default")) { mainTexture = texture };
            r.shadowCastingMode = ShadowCastingMode.Off;
            r.receiveShadows = false;
            return screen;
        }

        /// <summary>The credit, drawn once from the DK Black Bamboo font and bundled as how much ink each pixel has.</summary>
        private static Texture2D LoadText()
        {
            try
            {
                using var s = Assembly.GetExecutingAssembly().GetManifestResourceStream("BendyVR.Credits.credit_text.bin");
                if (s == null) return null;
                var head = new byte[8];
                s.Read(head, 0, 8);
                int w = BitConverter.ToInt32(head, 0), h = BitConverter.ToInt32(head, 4);
                var ink = new byte[w * h];
                using (var z = new ZLibStream(s, CompressionMode.Decompress))
                {
                    int done = 0;
                    while (done < ink.Length) { int n = z.Read(ink, done, ink.Length - done); if (n <= 0) break; done += n; }
                }
                var pixels = new Color32[w * h];
                for (int y = 0; y < h; y++)
                    for (int x = 0; x < w; x++)
                        pixels[(h - 1 - y) * w + x] = new Color32(255, 255, 255, ink[y * w + x]); // rows turned bottom-up
                var tex = new Texture2D(w, h, TextureFormat.RGBA32, true) { name = "BendyVR_CreditText", wrapMode = TextureWrapMode.Clamp, hideFlags = HideFlags.DontUnloadUnusedAsset };
                tex.SetPixels32(pixels);
                tex.Apply(true, true);
                return tex;
            }
            catch (Exception e) { ModLog.Warning($"[VR] Credit text: {e.Message}"); return null; }
        }
    }
}
