using UnityEngine;
using UnityEngine.Rendering;

namespace BendyVR.VR
{
    /// <summary>
    /// The closing credits are skipped only by holding a trigger for five seconds, which goes to the main menu as the
    /// pause menu does. A small bar below the middle of the view fills while it is held and empties when it is let go;
    /// a quick press does nothing. The ending's film before them cannot be skipped, so no bar shows there.
    /// </summary>
    internal static class VRSkipHold
    {
        public const float HoldSeconds = 5f;
        private const float BarDistanceMetres = 1.6f;
        private const float BarDropMetres = 0.45f;     // below eye level, clear of the middle of the screen
        private const float BarWidthMetres = 0.5f;
        private const float BarHeightMetres = 0.035f;
        private static float _held;
        private static bool _needRelease;
        private static GameObject _bar;
        private static Transform _fill;

        // Not once they are on their way to the menu (a skip sent, or their own ending under way).
        private static float _cardPressAt = -10f;
        private const float CardPressSeconds = 0.1f;   // the game reads the press on its own frame
        private const float CardCheckSeconds = 0.5f;
        private static float _cardCheckAt = -1f;

        /// <summary>A trigger press on the unlock card, passed to the game for a moment as Space: it goes on to the menu.</summary>
        public static bool CardPress => Time.unscaledTime - _cardPressAt < CardPressSeconds && VRCredits.AwaitingPress;

        private static bool Showing => VRCredits.Active && !VRCredits.QuitSent && !VRCredits.Completed && !VRCredits.AwaitingPress;

        /// <summary>Puts the bar on a screen's root (where your head was, facing the screen), on its layer.</summary>
        public static void Attach(Transform root, int layer)
        {
            if (root == null) return;
            if (_bar != null) Object.Destroy(_bar);
            float ws = VRRig.WorldScale;
            _bar = new GameObject("BendyVR_SkipBar") { layer = layer };
            _bar.transform.SetParent(root, false);
            _bar.transform.localPosition = new Vector3(0f, -BarDropMetres * ws, BarDistanceMetres * ws);
            // Tilted to face the eye above it.
            _bar.transform.localRotation = Quaternion.LookRotation(new Vector3(0f, -BarDropMetres, BarDistanceMetres).normalized);

            float w = BarWidthMetres * ws, h = BarHeightMetres * ws, edge = 0.006f * ws;
            Quad("Back", layer, new Color(0f, 0f, 0f, 0.6f), 3200, new Vector3(0f, 0f, 0f), new Vector3(w + edge * 2f, h + edge * 2f, 1f));
            // The fill grows from the left edge: its pivot sits there.
            var pivot = new GameObject("FillPivot") { layer = layer };
            pivot.transform.SetParent(_bar.transform, false);
            pivot.transform.localPosition = new Vector3(-w * 0.5f, 0f, -0.002f * ws);
            var fill = Quad("Fill", layer, new Color(1f, 1f, 1f, 0.9f), 3201, Vector3.zero, new Vector3(w, h, 1f));
            fill.transform.SetParent(pivot.transform, false);
            fill.transform.localPosition = new Vector3(w * 0.5f, 0f, 0f);
            _fill = pivot.transform;
            _fill.localScale = new Vector3(0f, 1f, 1f);
            _bar.SetActive(false);
        }

        private static GameObject Quad(string name, int layer, Color color, int queue, Vector3 at, Vector3 scale)
        {
            var q = GameObject.CreatePrimitive(PrimitiveType.Quad);
            q.name = name;
            q.layer = layer;
            Object.Destroy(q.GetComponent<Collider>());
            q.transform.SetParent(_bar.transform, false);
            q.transform.localPosition = at;
            q.transform.localScale = scale;
            var r = q.GetComponent<MeshRenderer>();
            r.sharedMaterial = new Material(Shader.Find("UI/Default")) { color = color, renderQueue = queue };
            r.shadowCastingMode = ShadowCastingMode.Off;
            r.receiveShadows = false;
            return q;
        }

        /// <summary>Per frame.</summary>
        public static void Update()
        {
            // The Seeing Tool card after the credits: each fresh trigger press is the game's Space (Jump and "any key")
            // until their ending runs; after that no press goes through, as a second restart lost the menu.
            bool awaiting = VRCredits.AwaitingPress;
            if (awaiting && (VRInput.Left.TriggerDown || VRInput.Right.TriggerDown || DebugCardPress))
            {
                DebugCardPress = false;
                _cardPressAt = Time.unscaledTime;
                _cardCheckAt = Time.unscaledTime + CardCheckSeconds;
                VRCredits.CardPressed();
                ModLog.Msg("[VR] Card: trigger pressed (Space), on to the main menu.");
            }
            // Still waiting a moment after the press: the card did not take Space, so it is gone on from directly.
            if (_cardCheckAt > 0f && Time.unscaledTime >= _cardCheckAt)
            {
                _cardCheckAt = -1f;
                if (awaiting) VRCredits.ReportCard();
            }
            if (!Showing)
            {
                _held = 0f; _needRelease = false;
                try { if (_bar != null && _bar.activeSelf) _bar.SetActive(false); } catch { _bar = null; }
                return;
            }
            bool down = VRInput.Left.Trigger || VRInput.Right.Trigger || DebugHold;
            if (!down) { _held = 0f; _needRelease = false; }
            else if (!_needRelease)
            {
                _held += Time.unscaledDeltaTime;
                if (_held >= HoldSeconds)
                {
                    _held = 0f;
                    _needRelease = true; // the next skip needs a fresh hold
                    VRCredits.QuitToMenu();
                    ModLog.Msg("[VR] Trigger held: skipping.");
                }
            }
            try
            {
                if (_bar == null) return;
                bool show = _held > 0f;
                if (_bar.activeSelf != show) _bar.SetActive(show);
                if (show) _fill.localScale = new Vector3(Mathf.Clamp01(_held / HoldSeconds), 1f, 1f);
            }
            catch { _bar = null; /* its screen is gone */ }
        }

        internal static bool DebugHold; // tests: a trigger held
        internal static bool DebugCardPress; // tests: a trigger pressed on the unlock card

        /// <summary>For tests: how far along a hold is, 0 to 1, and whether the bar is drawn.</summary>
        internal static string DebugState() => $"held {_held:F2}s ({_held / HoldSeconds:P0}) bar={(_bar != null && _bar.activeSelf)} quit sent={VRCredits.QuitSent}";
    }
}
