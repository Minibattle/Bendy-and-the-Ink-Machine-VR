using System;
using System.Collections.Generic;
using UnityEngine;

namespace BendyVR.VR
{
    /// <summary>
    /// Chapter 4's carnival games, played with your hands. The game never moves you, locks you or takes the view:
    /// you can walk about with the item in your hand.
    /// <list type="bullet">
    /// <item>The rifle and the hammer are taken by gripping them (or pointing at them and gripping). The game starts as
    /// usual. Let go and the game ends, and the item floats back to its place on the counter; when the game ends by
    /// itself (the rifle's shots run out), the same happens.</item>
    /// <item>The rifle is held by its grip and fires down its barrel from that hand's trigger. It kicks, less with the
    /// other hand on its front.</item>
    /// <item>The hammer is a hand-sized hammer: bring it down on the pad, and how hard you hit decides how high the
    /// weight goes.</item>
    /// <item>The bottles: three balls lie on the counter. Pick each up and throw it. After the third, the game scores
    /// the knocked-down bottles as usual, and three fresh balls lie on the counter again.</item>
    /// </list>
    /// </summary>
    internal static class VRCarnival
    {
        private enum Kind { Other, Rifle, Hammer, Balls }

        private const int Active_ = 2;                // the game's own "playing" state
        private const float ReturnSeconds = 1.0f; // slow enough to see it fly
        private const float SupportMetres = 0.3f;
        private const float HammerScale = 0.45f;      // the game's hammer is sized for the screen: this is hand-sized
        private const float HammerReachMetres = 0.25f;
        private const float HammerFullMetres = 20f; // only a full, hard swing rings the bell

        private static WinnableMiniGameBaseController _game;
        private static Kind _kind;
        private static int _hand = -1, _support = -1;
        private static bool _holding;

        // The item as the game holds it against its booth's view, and the points on it that matter.
        private static Quaternion _relRot = Quaternion.identity;
        private static Vector3 _gripLocal, _muzzleLocal, _barrelLocal, _headLocal;
        private static Vector3 _origScale, _origLocalPos;
        private static Quaternion _origLocalRot;
        private static bool _measured, _liftDone;
        private static readonly List<Renderer> HiddenOnCounter = new List<Renderer>();
        private static readonly Dictionary<IntPtr, float> Settling = new Dictionary<IntPtr, float>();

        /// <summary>For a few seconds after a game ends, its item is kept put away, whatever late callbacks do.</summary>
        private static void KeepSettled()
        {
            if (Settling.Count == 0) return;
            var done = new List<IntPtr>();
            foreach (var g in Games)
            {
                try
                {
                    if (!Settling.TryGetValue(g.Pointer, out float until)) continue;
                    if (Time.unscaledTime > until || (_game != null && _game.Pointer == g.Pointer)) { done.Add(g.Pointer); continue; }
                    var held = g.HeldObject;
                    if (held != null && Rest.TryGetValue(g.Pointer, out var rest))
                    {
                        held.localPosition = rest.pos; held.localRotation = rest.rot; held.localScale = rest.scale;
                    }
                    g.SetHeldObjectVisible(false);
                }
                catch { done.Add(g.Pointer); }
            }
            foreach (var p in done) Settling.Remove(p);
        }
        private static readonly Dictionary<IntPtr, (Vector3 pos, Quaternion rot, Vector3 scale)> Rest = new Dictionary<IntPtr, (Vector3, Quaternion, Vector3)>();

        private static readonly Vector3[] HeadPos = new Vector3[6];
        private static readonly float[] HeadTime = new float[6];
        private static int _samples, _next;
        private static float _hammerStrength = -1f, _hammerWait;
        private static bool _forceAttack;

        // Floating back to the counter.
        private static Transform _returning;
        private static WinnableMiniGameBaseController _returningGame;
        private static Vector3 _fromPos, _toPos, _fromScale, _toScale;
        private static Quaternion _fromRot, _toRot;
        private static float _returnT = 1f;

        private static float _kickPitch, _kickPitchV, _kickBack, _kickBackV;

        public static bool Active => _game != null;

        /// <summary>Which carnival games are played by hand for now: the hammer only, while it is tested on its own.</summary>
        public static bool Enabled(WinnableMiniGameBaseController g) => g != null;

        /// <summary>
        /// Any carnival game running at all, ours or one the game still thinks is going: the trigger then never
        /// reaches it (it hit the hammer's pad).
        /// </summary>
        public static bool AnyGameRunning()
        {
            if (_game != null) return true;
            foreach (var g in Games)
                try { if ((int)g.CurrentState != 0) return true; } catch { }
            return false;
        }
        public static bool IsHolding(Hand hand) => _game != null && _holding && (_hand == (int)hand || _support == (int)hand);
        public static bool HoldsRifle => _game != null && _holding && _kind == Kind.Rifle;

        /// <summary>While set, the start of a carnival game may run (the ball booth starts when its first ball is taken).</summary>
        public static bool AllowStart { get; private set; }

        /// <summary>While set, the game's own parts that move the player or the camera do nothing.</summary>
        public static bool Suppress { get; private set; }

        public static bool Attack()
        {
            if (_kind == Kind.Rifle)
            {
                bool shot = _holding && VRInput.Get((Hand)_hand).TriggerDown;
                if (shot)
                {
                    bool reloading = false;
                    try { reloading = _game.TryCast<Minigame_ShootingGallery>().m_IsReloading; } catch { }
                    if (!reloading && (int)_game.CurrentState == Active_) Kick();
                }
                return shot;
            }
            if (!_forceAttack) return false;
            _forceAttack = false;
            return true;
        }

        // ------------------------------------------------------------------ start and end

        /// <summary>The game is starting: no walking over to it, no camera; the item goes into the hand.</summary>
        public static void Begin(WinnableMiniGameBaseController game)
        {
            try
            {
                // Two carnival songs never play at once: any other game's music stops as this one starts.
                if (Games.Count < 3)
                    foreach (var g2 in Resources.FindObjectsOfTypeAll<WinnableMiniGameBaseController>())
                        try { if (((Component)g2).gameObject.scene.IsValid() && !Games.Exists(x => x.Pointer == g2.Pointer)) Games.Add(g2); } catch { }
                foreach (var other in Games)
                    try { if (other.Pointer != game.Pointer && other.m_MusicObject != null) other.m_MusicObject.Stop(); } catch { }
                // Another game started mid-way through the ball game: it ends, scored as it stands.
                if (game.TryCast<Minigame_BallToss>() == null)
                    foreach (var booth in Booths) if (booth.Started) FailBooth(booth, "another game started");
                _game = game;
                if (!Games.Exists(x => x.Pointer == game.Pointer)) Games.Add(game);
                _kind = game.TryCast<Minigame_ShootingGallery>() != null ? Kind.Rifle
                      : game.TryCast<Minigame_Hammer>() != null ? Kind.Hammer
                      : game.TryCast<Minigame_BallToss>() != null ? Kind.Balls : Kind.Other;
                _hand = (int)VRLaterChapters.LastHand;
                _support = -1;
                _holding = _kind == Kind.Rifle || _kind == Kind.Hammer;
                _measured = false;
                _liftDone = false;
                _lastHammer = default;
                _blowArmed = true;
                _lastValid = false;
                _letGo = false;
                _padRestKnown = false;
                _forceAttack = false;
                _hammerStrength = -1f;
                _samples = _next = 0;
                var held = game.HeldObject;
                if (held != null && !Rest.ContainsKey(game.Pointer))
                    Rest[game.Pointer] = (held.localPosition, held.localRotation, held.localScale); // how the game keeps it, once
                if (_holding)
                {
                    VRHands.SetHidden((Hand)_hand, true);
                    HideCounterItem(game); // in your hand now, not on the counter as well
                }
            }
            catch (Exception e) { ModLog.Warning($"[VR] Carnival start: {e.Message}"); _game = null; }
        }

        /// <summary>
        /// The game would walk you to its booth and take the view: in VR it starts where you stand. Returns false to
        /// skip the game's own walk; the game carries on from the point it would have reached.
        /// </summary>
        public static bool Prep(WinnableMiniGameBaseController game)
        {
            if (_game == null || game.Pointer != _game.Pointer) return true;
            // Straight to the game's own start: what it does once you are in place, without the view it would have
            // made for you there.
            try
            {
                game.SetState(WinnableMiniGameBaseController.MiniGameState.PREPPING);
                game.HandleGameStartupSequence();
            }
            catch (Exception e) { ModLog.Warning($"[VR] Carnival prep: {e.Message}"); }
            return false;
        }

        /// <summary>
        /// The game is over (let go, or finished): instead of the game walking you back, the item floats back to the
        /// counter and the game is made ready to play again. Returns false to skip the game's own ending.
        /// </summary>
        public static bool Quit(WinnableMiniGameBaseController game)
        {
            bool mine = _game != null && game.Pointer == _game.Pointer;
            if (mine && _kind == Kind.Hammer && _holding && !_letGo)
            {
                // The game ends the strength test after three swings (or a ring of the bell). In VR you keep the
                // hammer and keep swinging until you put it down: the tries start again.
                try
                {
                    var h = game.TryCast<Minigame_Hammer>();
                    h.m_CurrentTry = 0;
                    h.m_GameReset = true;
                    game.SetState(WinnableMiniGameBaseController.MiniGameState.ACTIVE);
                }
                catch { }
                return false;
            }
            _letGo = false;
            // Always ours in VR: the game's own ending walks you back with a view it never set up, and failed.
            // The game's own ending stops its music; this stands in for that ending, so it does the same. A round
            // still under way (the gallery's targets) is called off.
            try { if (game.m_MusicObject != null) game.m_MusicObject.Stop(); } catch { }
            try { game.TryCast<Minigame_ShootingGallery>()?.KillGameSequence(); } catch { }
            if (mine) ReleaseHands();
            try
            {
                var held = game.HeldObject;
                if (held != null) DG.Tweening.ShortcutExtensions.DOKill(held, false);
                var anim = game.m_HeldObjectAnimatedTransform;
                if (anim != null) DG.Tweening.ShortcutExtensions.DOKill(anim, false);
            }
            catch { }
            if (mine) _game = null;
            // The item you see lying by the booth (the big hammer to the side) flies from the hand back to its place;
            // the game's own copy, kept out of sight under the floor, is simply put away.
            if (_kind == Kind.Balls || !FlyHeldHome(game)) ResetGame(game);
            return false;
        }

        private static void ReleaseHands()
        {
            if (_holding && _hand >= 0) VRHands.SetHidden((Hand)_hand, false);
            if (_support >= 0) VRHands.SetHidden((Hand)_support, false);
            _holding = false;
            _support = -1;
        }

        private static readonly List<WinnableMiniGameBaseController> Games = new List<WinnableMiniGameBaseController>();
        private static float _nextGameScan;
        private static float _nextAwayCheck;
        private const float MusicAwayMetres = 6f; // further than this from every carnival game, no carnival music plays

        // The carnival songs, by clip: the game can start a song again on a new audio object, and the old one played on
        // where nothing pointed at it any more, so stopping only the game's current one left it going.
        private static readonly HashSet<string> MusicClips = new HashSet<string>();
        private static float _nextSourceScan;

        private static void NoteMusic(WinnableMiniGameBaseController g)
        {
            try
            {
                // Only a song a game is playing right now: the audio object is a pooled one, and between games it
                // can be carrying any other sound (Henry's grunts).
                if ((int)g.CurrentState != Active_) return;
                var m = g.m_MusicObject;
                var src = m != null ? m.AudioSource : null;
                if (src == null || !src.isPlaying || src.clip == null) return;
                if (src.clip.name.StartsWith("MUS_")) MusicClips.Add(src.clip.name);
            }
            catch { }
        }

        /// <summary>Walked away from all the carnival games: whatever carnival music is playing stops.</summary>
        private static void SilenceWhenAway()
        {
            if (Time.unscaledTime < _nextAwayCheck || Games.Count == 0 || VRRig.Head == null) return;
            _nextAwayCheck = Time.unscaledTime + 0.5f;
            foreach (var g in Games) NoteMusic(g);
            if (_game != null && _holding) return; // carrying a game's item: its own walk-away rule drops it first
            var head = VRRig.Head.position;
            float far = MusicAwayMetres * VRRig.WorldScale;
            foreach (var g in Games)
            {
                try
                {
                    var d = head - g.m_PickupStartingPosition; d.y = 0f;
                    if (d.magnitude < far) { OneSongOnly(); return; } // still near one
                }
                catch { }
            }
            if (Time.unscaledTime < _nextSourceScan) return;
            _nextSourceScan = Time.unscaledTime + 2f; // it looks through every sound: not every frame
            StopSongs("walked away from the games");
        }

        private static float _nextDupCheck;

        /// <summary>Stops a sound through the game's own audio object where it has one (which otherwise plays it again).</summary>
        private static void Silence(AudioSource a)
        {
            try
            {
                var o = a.GetComponent<AudioObject>() ?? a.GetComponentInParent<AudioObject>();
                if (o != null) { o.Stop(); o.Loops = 0; }
            }
            catch { }
            try { a.Stop(); } catch { }
        }

        /// <summary>A carnival song plays once: a copy left over from the last game (played again alongside the new one) stops.</summary>
        private static void OneSongOnly()
        {
            if (MusicClips.Count == 0 || Time.unscaledTime < _nextDupCheck) return;
            _nextDupCheck = Time.unscaledTime + 1.5f;
            var keep = new HashSet<IntPtr>();
            foreach (var g in Games)
                try { var src = g.m_MusicObject != null ? g.m_MusicObject.AudioSource : null; if (src != null && src.isPlaying) keep.Add(src.Pointer); } catch { }
            if (keep.Count == 0) return;
            foreach (var a in UnityEngine.Object.FindObjectsOfType<AudioSource>())
            {
                try
                {
                    if (!a.isPlaying || a.clip == null || !MusicClips.Contains(a.clip.name) || keep.Contains(a.Pointer)) continue;
                    Silence(a);
                }
                catch { }
            }
        }

        // Just after the ball game was lost: the song is kept off for a moment, in case the game's ending starts it again.
        private static float _hushUntil, _nextHush;

        private static void KeepHushed()
        {
            if (_hushUntil <= 0f) return;
            if (Time.unscaledTime > _hushUntil || (_game != null && _holding)) { _hushUntil = 0f; return; }
            if (Time.unscaledTime < _nextHush) return;
            _nextHush = Time.unscaledTime + 0.25f;
            StopSongs(null);
        }

        /// <summary>Every carnival song stops, whatever is playing it.</summary>
        private static void StopSongs(string why)
        {
            foreach (var g in Games)
            {
                try
                {
                    var m = g.m_MusicObject;
                    var src = m != null ? m.AudioSource : null;
                    // Only a carnival song: the game reuses these audio objects for other sounds, and stopping any
                    // music on them stopped chapter 4's ending song, which ended its cutscene early.
                    if (src != null && src.isPlaying && src.clip != null && MusicClips.Contains(src.clip.name)) m.Stop();
                }
                catch { }
            }
            if (MusicClips.Count == 0) return;
            foreach (var a in UnityEngine.Object.FindObjectsOfType<AudioSource>())
            {
                try
                {
                    if (a.isPlaying && a.clip != null && MusicClips.Contains(a.clip.name))
                    {
                        Silence(a);
                    }
                }
                catch { }
            }
        }

        internal static string DebugMusic()
        {
            var r = "songs known: " + string.Join(",", MusicClips) + "; playing:";
            foreach (var a in UnityEngine.Object.FindObjectsOfType<AudioSource>())
                try { if (a.isPlaying && a.clip != null && MusicClips.Contains(a.clip.name)) r += " " + a.clip.name; } catch { }
            foreach (var g in Games)
                try { var m = g.m_MusicObject; r += $" | {g.name} music={(m == null ? "none" : (m.AudioSource != null && m.AudioSource.clip != null ? m.AudioSource.clip.name : "?") + " playing=" + (m.AudioSource != null && m.AudioSource.isPlaying))}"; } catch { }
            return r;
        }

        /// <summary>Where this carnival start's item lies on the counter: what a hand reaches or points at to take it.</summary>
        public static bool ItemSpot(Interactable start, out Vector3 spot)
        {
            spot = default;
            if (start == null) return false;
            if (Games.Count == 0 && Time.unscaledTime >= _nextGameScan)
            {
                _nextGameScan = Time.unscaledTime + 5f;
                foreach (var g in Resources.FindObjectsOfTypeAll<WinnableMiniGameBaseController>())
                    try { if (((Component)g).gameObject.scene.IsValid()) Games.Add(g); } catch { }
            }
            foreach (var g in Games)
            {
                try
                {
                    if (g.m_InteractGameStart == null || g.m_InteractGameStart.Pointer != start.Pointer) continue;
                    spot = g.m_PickupStartingPosition;
                    return true;
                }
                catch { }
            }
            return false;
        }

        /// <summary>
        /// The pieces of the counter's copy of the item: the same model as the item, close to where it lies, and no
        /// bigger than it. Matching by model alone also took in booth parts built from the same plain shapes, which
        /// made a grip almost anywhere near take the item, and hid parts of the booth.
        /// </summary>
        private static List<Renderer> CounterCopy(WinnableMiniGameBaseController g, Interactable start, Vector3 spot)
        {
            var found = new List<Renderer>();
            var held = g.HeldObject;
            if (held == null || start == null) return found;
            float ws = VRRig.WorldScale;
            var meshes = new HashSet<IntPtr>();
            float itemSize = 0f;
            foreach (var mf in held.GetComponentsInChildren<MeshFilter>(true))
            {
                if (mf.sharedMesh == null) continue;
                meshes.Add(mf.sharedMesh.Pointer);
                itemSize = Mathf.Max(itemSize, Vector3.Scale(mf.sharedMesh.bounds.size, mf.transform.lossyScale).magnitude);
            }
            float near = Mathf.Max(1.2f * ws, itemSize);
            foreach (var mf in ((Component)start).GetComponentsInChildren<MeshFilter>(true))
            {
                if (mf.sharedMesh == null || !meshes.Contains(mf.sharedMesh.Pointer)) continue;
                var r = mf.GetComponent<Renderer>();
                if (r == null) continue;
                var mt = mf.transform;
                var centre = mt.TransformPoint(mf.sharedMesh.bounds.center);
                float size = Vector3.Scale(mf.sharedMesh.bounds.size, mt.lossyScale).magnitude;
                if ((centre - spot).magnitude > near || size > Mathf.Max(itemSize * 1.5f, 0.3f * ws)) continue;
                found.Add(r);
            }
            return found;
        }

        internal static string DebugItemBounds()
        {
            var sb = new System.Text.StringBuilder();
            foreach (var g in Resources.FindObjectsOfTypeAll<WinnableMiniGameBaseController>())
            {
                try
                {
                    if (!((Component)g).gameObject.scene.IsValid() || g.m_InteractGameStart == null) continue;
                    ItemBounds(g.m_InteractGameStart, out var b);
                    sb.Append($"[{g.name}: copy pieces {CounterCopy(g, g.m_InteractGameStart, g.m_PickupStartingPosition).Count}, reach box {b.size / VRRig.WorldScale:F2} m] ");
                }
                catch { }
            }
            return sb.ToString();
        }

        /// <summary>The whole of the item lying on the counter (its copy there), for reaching and pointing at.</summary>
        public static bool ItemBounds(Interactable start, out Bounds bounds)
        {
            bounds = default;
            if (!ItemSpot(start, out var spot)) return false;
            foreach (var g in Games)
            {
                try
                {
                    if (g.m_InteractGameStart == null || g.m_InteractGameStart.Pointer != start.Pointer || g.HeldObject == null) continue;
                    var meshes = new HashSet<IntPtr>();
                    foreach (var mf in g.HeldObject.GetComponentsInChildren<MeshFilter>(true)) if (mf.sharedMesh != null) meshes.Add(mf.sharedMesh.Pointer);
                    bool any = false;
                    foreach (var r in CounterCopy(g, start, spot))
                    {
                        if (!any) { bounds = r.bounds; any = true; } else bounds.Encapsulate(r.bounds);
                    }
                    if (any) return true;
                }
                catch { }
            }
            bounds = new Bounds(spot, Vector3.zero);
            return true;
        }

        /// <summary>The copy of the item the counter shows, out of sight while the item is in the hand.</summary>
        private static void HideCounterItem(WinnableMiniGameBaseController game)
        {
            ShowCounterItem();
            try
            {
                var start = game.m_InteractGameStart;
                if (start == null) return;
                foreach (var r in CounterCopy(game, start, game.m_PickupStartingPosition))
                    if (r.enabled) { r.enabled = false; HiddenOnCounter.Add(r); }
            }
            catch { /* gone */ }
        }

        private static float _nextCounterCheck;

        /// <summary>
        /// While the item is out of the counter (in the hand, or on its way back), its copy there stays hidden, even if
        /// something shows it again mid-game (the gun was seen back on the counter during a round). Its pieces are looked
        /// for afresh twice a second, in case the game showed a different copy.
        /// </summary>
        private static void KeepCounterHidden()
        {
            if (HiddenOnCounter.Count == 0) return;
            foreach (var r in HiddenOnCounter) try { if (r != null && r.enabled) r.enabled = false; } catch { }
            if (_game == null || Time.unscaledTime < _nextCounterCheck) return;
            _nextCounterCheck = Time.unscaledTime + 0.5f;
            try
            {
                var start = _game.m_InteractGameStart;
                if (start == null) return;
                foreach (var r in CounterCopy(_game, start, _game.m_PickupStartingPosition))
                    if (r.enabled) { r.enabled = false; if (!HiddenOnCounter.Contains(r)) HiddenOnCounter.Add(r); }
            }
            catch { /* gone */ }
        }

        private static void ShowCounterItem()
        {
            foreach (var r in HiddenOnCounter) try { if (r != null) r.enabled = true; } catch { }
            HiddenOnCounter.Clear();
        }

        /// <summary>Ready for another go: the item back as the game keeps it, the start armed again.</summary>
        private static void ResetGame(WinnableMiniGameBaseController game)
        {
            try
            {
                var held = game.HeldObject;
                if (held != null && Rest.TryGetValue(game.Pointer, out var rest))
                {
                    held.localPosition = rest.pos;
                    held.localRotation = rest.rot;
                    held.localScale = rest.scale;
                }
                // The game's own animations of the item still under way (the hammer's swing) are stopped: one finishing
                // after this left the hammer floating where it was let go.
                try { if (held != null) DG.Tweening.ShortcutExtensions.DOKill(held, false); } catch { }
                try { var anim = game.m_HeldObjectAnimatedTransform; if (anim != null) { DG.Tweening.ShortcutExtensions.DOKill(anim, false); } } catch { }
                Settling[game.Pointer] = Time.unscaledTime + 4f;
                Suppress = true;
                try { game.EnablePlayer(); } finally { Suppress = false; }
                game.SetHeldObjectVisible(false);
                ShowCounterItem(); // it has floated back into place
                game.SetState(WinnableMiniGameBaseController.MiniGameState.INACTIVE); // ready for another go
            }
            catch (Exception e) { ModLog.Warning($"[VR] Carnival reset: {e.Message}"); }
        }

        // ------------------------------------------------------------------ per frame

        public static void Update()
        {
            UpdateReturn();
            UpdateBooths();
            KeepSettled();
            SilenceWhenAway();
            KeepHushed();
            KeepCounterHidden();
            if (_game == null) return;
            Transform held;
            bool playing;
            try
            {
                held = _game.HeldObject;
                playing = (int)_game.CurrentState == Active_;
            }
            catch { _game = null; return; }
            if (held == null) return;
            if (_kind == Kind.Balls) { try { _game.SetHeldObjectVisible(false); } catch { } return; } // the balls are ours
            if (!_holding) return;
            float dt = Mathf.Max(Time.unscaledDeltaTime, 1e-4f), ws = VRRig.WorldScale;

            var hand = (Hand)_hand;
            var s = VRInput.Get(hand);
            if (!s.Grip)
            {
                // Let go: the game ends (the rifle's round is lost), and the item floats back to its place.
                LetGoOf("let go");
                return;
            }
            if (!s.PoseValid) return;
            if ((_kind == Kind.Hammer || _kind == Kind.Rifle) && WalkedAway())
            {
                LetGoOf("walked away");
                return;
            }
            if (!_liftDone) FinishLift(held);
            if (!_measured) Measure(held); // measured as it sits once lifted: a rifle measured mid-lift floated off the hand

            var palm = VRHandPhysics.Palm(hand);
            VRHands.GetPointer(hand, out _, out var pointer);
            var forward = pointer * Vector3.forward;
            var up = pointer * Vector3.up;
            var rot = _kind == Kind.Rifle ? RiflePose(held, ref palm, forward, up, dt, ws) : HammerPose(held, forward, up);
            var pos = palm - rot * Vector3.Scale(_gripLocal, held.lossyScale);
            if (_kind == Kind.Hammer) Collide(held, ref pos, ref rot, palm, ws);
            held.SetPositionAndRotation(pos, rot);
            _lastPos = pos; _lastRot = rot; _lastValid = true;
            if (_kind == Kind.Hammer) CheckBlow(held, dt, ws);
        }

        /// <summary>
        /// The game's lift of the item to the view, finished at once: its ending starts the game proper (the hammer's
        /// play, the rifle's targets), which killing it stopped.
        /// </summary>
        private static void FinishLift(Transform held)
        {
            _liftDone = true;
            try { DG.Tweening.ShortcutExtensions.DOComplete(held, true); } catch { }
            try { var anim = _game.m_HeldObjectAnimatedTransform; if (anim != null) DG.Tweening.ShortcutExtensions.DOComplete(anim, true); } catch { }
        }

        /// <summary>The rifle in the hand, with its kick. palm moves to where its grip goes.</summary>
        private static Quaternion RiflePose(Transform held, ref Vector3 palm, Vector3 forward, Vector3 up, float dt, float ws)
        {
            UpdateKick(dt);
            var rot = Quaternion.LookRotation(forward, up) * _relRot;
            // The front hand holds the rifle where it took hold: the barrel swings to follow it about the grip,
            // and the two hands share how it is rolled (as with the tommy gun).
            Steady(ref rot, held, palm, ws);
            var barrel = rot * _barrelLocal;
            var top = rot * (Quaternion.Inverse(_relRot) * Vector3.up);
            if (_kickPitch != 0f || _kickBack != 0f)
            {
                rot = Quaternion.AngleAxis(_kickPitch, Vector3.Cross(barrel, top)) * rot;
                palm -= barrel * (_kickBack * ws);
            }
            palm += barrel * (RifleAheadMetres * ws) - top * (RifleLowerMetres * ws); // a little out from the body, a little lower
            rot = Quaternion.AngleAxis(RifleTurnDegrees, top) * rot;                    // turned a touch to the right
            rot = Quaternion.AngleAxis(-RifleDipDegrees, Vector3.Cross(barrel, top)) * rot; // and level: its grip sat tilted up
            return rot;
        }

        /// <summary>A hammer: its handle runs out of the fist along the hand, its head ahead.</summary>
        private static Quaternion HammerPose(Transform held, Vector3 forward, Vector3 up)
        {
            if (Rest.TryGetValue(_game.Pointer, out var r0)) held.localScale = r0.scale * HammerScale;
            return Quaternion.LookRotation(up, forward);
        }

        /// <summary>The item's shape in its own space: where the hand holds it, which way its barrel points.</summary>
        private static void Measure(Transform held)
        {
            try
            {
                var look = _game.m_LocalLookTransform;
                // How the game holds it against its booth's view: the same against the hand.
                _relRot = look != null ? Quaternion.Inverse(look.rotation) * held.rotation : Quaternion.identity;
                var b = LocalBounds(held);
                if (_kind == Kind.Rifle)
                {
                    _barrelLocal = (Quaternion.Inverse(_relRot) * Vector3.forward).normalized;
                    var upLocal = (Quaternion.Inverse(_relRot) * Vector3.up).normalized;
                    float half = Mathf.Abs(Vector3.Dot(b.extents, Abs(_barrelLocal)));
                    float tall = Mathf.Abs(Vector3.Dot(b.extents, Abs(upLocal)));
                    _muzzleLocal = b.center + _barrelLocal * half;
                    _gripLocal = b.center - _barrelLocal * (half * 0.35f) - upLocal * (tall * 0.55f); // under the stock's front
                }
                else
                {
                    // The hammer pivots at the end of its handle: held a little way up the handle, the head at the top.
                    _gripLocal = new Vector3(b.center.x, b.min.y + b.size.y * 0.12f, b.center.z);
                    _headLocal = new Vector3(b.center.x, b.min.y + b.size.y * 0.92f, b.center.z);
                }
                _measured = true;
            }
            catch (Exception e) { ModLog.Warning($"[VR] Carnival hold: {e.Message}"); _measured = true; }
        }

        private static Bounds _lastHammer;
        private static Vector3 _lastPos;
        private static Quaternion _lastRot;
        private static bool _lastValid;
        private const float HammerSkinMetres = 0.05f;

        /// <summary>
        /// The hammer meets the world: swept from where it was to where the hand would put it, it stops at the first
        /// thing in its way (a wall, the floor, the strength test's pad) and the hand carries on without it, until the
        /// hand comes back or gets too far from it.
        /// </summary>
        private static void Collide(Transform held, ref Vector3 pos, ref Quaternion rot, Vector3 palm, float ws)
        {
            if (!_lastValid) return;
            var scale = held.lossyScale;
            Vector3 At(Vector3 p, Quaternion r, Vector3 local) => p + r * Vector3.Scale(local, scale);
            var mid = (_gripLocal + _headLocal) * 0.5f;
            float radius = HammerSkinMetres * ws;
            float allowed = 1f;
            foreach (var local in new[] { _headLocal, mid })
            {
                var from = At(_lastPos, _lastRot, local);
                var to = At(pos, rot, local);
                var step = to - from;
                float len = step.magnitude;
                if (len < 1e-5f) continue;
                if (Physics.SphereCast(from, radius, step / len, out var hit, len, VRHandPhysics.WorldMask, QueryTriggerInteraction.Ignore)
                    && !hit.collider.transform.IsChildOf(held))
                    allowed = Mathf.Min(allowed, hit.distance / len);
            }
            if (allowed >= 1f) return;
            var stopped = Vector3.Lerp(_lastPos, pos, allowed);
            var stoppedRot = Quaternion.Slerp(_lastRot, rot, allowed);
            // Far from the hand (pushed right through a wall): it rejoins the hand.
            if ((At(stopped, stoppedRot, _gripLocal) - palm).magnitude > 0.5f * ws) return;
            pos = stopped; rot = stoppedRot;
        }
        private static bool _blowArmed = true;
        private static bool _letGo;
        private static Vector3 _padRest;
        private static bool _padRestKnown;
        private static float _padDeepest;
        private const float PadReadyFraction = 0.25f; // ready again with the pad three quarters of the way back up
        private const float LeaveMetres = 3f;   // this far from the pad, the hammer is put back

        /// <summary>Gone off from the booth with its item still in hand (the strength test's pad, the gallery's counter).</summary>
        private static bool WalkedAway()
        {
            try
            {
                if (VRRig.Head == null) return false;
                var hammer = _game.TryCast<Minigame_Hammer>();
                var from = hammer != null && hammer.m_Button != null ? hammer.m_Button.position : _game.m_PickupStartingPosition;
                var d = VRRig.Head.position - from; d.y = 0f;
                return d.magnitude > LeaveMetres * VRRig.WorldScale;
            }
            catch { return false; }
        }

        /// <summary>
        /// The item put down (let go, or walked away with): the hammer just goes back; the rifle's round ends at once,
        /// scored as it stands (a win if the score already is one, a loss otherwise), and then it goes back.
        /// </summary>
        private static void LetGoOf(string why)
        {
            _letGo = true;
            var game = _game;
            if (_kind == Kind.Rifle)
            {
                try
                {
                    var g = game.TryCast<Minigame_ShootingGallery>();
                    g.KillGameSequence();
                    g.GameComplete(); // the game's own result for the score so far; it then ends the game, which comes back here
                }
                catch (Exception e) { ModLog.Warning($"[VR] Rifle round: {e.Message}"); }
            }
            if (_game != null && game != null && _game.Pointer == game.Pointer) Quit(game);
        }

        private static Bounds WorldBounds(Transform t)
        {
            var b = new Bounds(); bool any = false;
            foreach (var r in t.GetComponentsInChildren<Renderer>())
            {
                if (!r.enabled || !r.gameObject.activeInHierarchy) continue;
                if (!any) { b = r.bounds; any = true; } else b.Encapsulate(r.bounds);
            }
            if (!any) b = new Bounds(t.position, Vector3.zero);
            return b;
        }

        private static Vector3 Abs(Vector3 v) => new Vector3(Mathf.Abs(v.x), Mathf.Abs(v.y), Mathf.Abs(v.z));

        private static Bounds LocalBounds(Transform t)
        {
            var b = new Bounds(); bool any = false;
            foreach (var mf in t.GetComponentsInChildren<MeshFilter>(true))
            {
                if (mf.sharedMesh == null) continue;
                var mb = mf.sharedMesh.bounds;
                for (int i = 0; i < 8; i++)
                {
                    var corner = mb.center + Vector3.Scale(mb.extents, new Vector3((i & 1) == 0 ? -1 : 1, (i & 2) == 0 ? -1 : 1, (i & 4) == 0 ? -1 : 1));
                    var p = t.InverseTransformPoint(mf.transform.TransformPoint(corner));
                    if (!any) { b = new Bounds(p, Vector3.zero); any = true; } else b.Encapsulate(p);
                }
            }
            return b;
        }

        // ------------------------------------------------------------------ the rifle

        private const float RifleAheadMetres = 0.08f;
        private const float RifleLowerMetres = 0.04f;
        private const float RifleTurnDegrees = 4f;
        private const float RifleDipDegrees = 7f;
        private static Vector3 _supportLocal;

        /// <summary>
        /// The other hand on the rifle's front, as with the tommy gun: it takes hold anywhere ahead of the grip, keeps
        /// that spot of the rifle in the hand however far it moves, and only opening its grip lets go.
        /// </summary>
        private static void Steady(ref Quaternion rot, Transform held, Vector3 palm, float ws)
        {
            var otherHand = (Hand)(1 - _hand);
            var o = VRInput.Get(otherHand);
            if (_support >= 0 && !o.Grip) { VRHands.SetHidden(otherHand, false); _support = -1; }
            var scale = held.lossyScale;
            if (_support < 0 && o.GripDown && o.PoseValid)
            {
                var at = VRHandPhysics.Palm(otherHand);
                var barrel = rot * _barrelLocal;
                float ahead = Vector3.Dot(at - palm, barrel);
                var near = palm + barrel * ahead;
                if (ahead > 0.08f * ws && ahead < 1.4f * ws && Vector3.Distance(at, near) < SupportMetres * ws)
                {
                    _support = (int)otherHand;
                    var local = Quaternion.Inverse(rot) * (at - palm);
                    _supportLocal = _gripLocal + new Vector3(local.x / scale.x, local.y / scale.y, local.z / scale.z);
                    VRHands.SetHidden(otherHand, true);
                    VRInput.Haptic(otherHand, 0.03f, 0.5f);
                }
            }
            if (_support < 0 || !o.PoseValid) return;
            var front = VRHandPhysics.Palm(otherHand);
            var toHand = front - palm;
            if (toHand.sqrMagnitude < 1e-6f * ws * ws) return;
            var offset = Vector3.Scale(_supportLocal - _gripLocal, scale);
            rot = Quaternion.FromToRotation(rot * offset, toHand) * rot;
            // The roll: halfway between the two hands'.
            VRHands.GetPointer(otherHand, out _, out var frontRot);
            var axis = toHand.normalized;
            var topNow = Vector3.ProjectOnPlane(rot * (Quaternion.Inverse(_relRot) * Vector3.up), axis);
            var theirs = Vector3.ProjectOnPlane(frontRot * Vector3.up, axis);
            if (topNow.sqrMagnitude > 1e-6f && theirs.sqrMagnitude > 1e-6f && Vector3.Dot(topNow, theirs) > -0.5f)
                rot = Quaternion.AngleAxis(Vector3.SignedAngle(topNow, theirs, axis) * 0.5f, axis) * rot;
            rot = Quaternion.FromToRotation(rot * offset, toHand) * rot;
        }

        private static Vector3 _camPos;
        private static Quaternion _camRot;
        private static bool _camMoved;

        /// <summary>The gallery fires along the view: for its shot, the view looks out of the rifle's barrel.</summary>
        public static void BeforeGalleryUpdate()
        {
            _camMoved = false;
            if (!HoldsRifle || !_measured) return;
            try
            {
                var held = _game.HeldObject;
                var cam = GameManager.Instance.GameCamera.transform;
                _camPos = cam.position; _camRot = cam.rotation;
                var muzzle = held.TransformPoint(_muzzleLocal);
                var barrel = held.TransformDirection(_barrelLocal);
                cam.SetPositionAndRotation(muzzle, Quaternion.LookRotation(barrel, held.rotation * (Quaternion.Inverse(_relRot) * Vector3.up)));
                _camMoved = true;
            }
            catch { /* the game's own aim */ }
        }

        public static void AfterGalleryUpdate()
        {
            if (!_camMoved) return;
            _camMoved = false;
            try { GameManager.Instance.GameCamera.transform.SetPositionAndRotation(_camPos, _camRot); } catch { }
        }

        private static void Kick()
        {
            bool two = _support >= 0;
            const float omega = 25.5f, e = 2.71828f;
            _kickPitchV += (two ? 4f : 10f) * omega * e;
            _kickBackV += (two ? 0.025f : 0.06f) * omega * e;
            try
            {
                VRInput.Haptic((Hand)_hand, 0.045f, 1f);
                if (two) VRInput.Haptic((Hand)_support, 0.035f, 0.6f);
            }
            catch { /* no headset */ }
            try
            {
                var held = _game.HeldObject;
                VRGunFlash.FlashAtPoint(held.TransformPoint(_muzzleLocal), held.TransformDirection(_barrelLocal));
            }
            catch { }
        }

        private static void UpdateKick(float dt)
        {
            const float k = 650f;
            float omega = Mathf.Sqrt(k), damp = 2f * omega;
            dt = Mathf.Min(dt, 0.05f);
            for (int i = 0; i < 2; i++)
            {
                float h = dt * 0.5f;
                _kickPitchV += (-k * _kickPitch - damp * _kickPitchV) * h; _kickPitch += _kickPitchV * h;
                _kickBackV += (-k * _kickBack - damp * _kickBackV) * h; _kickBack += _kickBackV * h;
            }
            _kickPitch = Mathf.Clamp(_kickPitch, -8f, 35f);
            _kickBack = Mathf.Clamp(_kickBack, -0.05f, 0.15f);
            if (Mathf.Abs(_kickPitch) < 0.01f && Mathf.Abs(_kickPitchV) < 0.01f) _kickPitch = _kickPitchV = 0f;
            if (Mathf.Abs(_kickBack) < 1e-4f && Mathf.Abs(_kickBackV) < 1e-4f) _kickBack = _kickBackV = 0f;
        }

        // ------------------------------------------------------------------ the hammer

        private static void CheckBlow(Transform held, float dt, float ws)
        {
            var head = held.TransformPoint(_headLocal);
            HeadPos[_next] = head; HeadTime[_next] = Time.unscaledTime;
            _next = (_next + 1) % HeadPos.Length; _samples = Mathf.Min(_samples + 1, HeadPos.Length);
            if (_hammerWait > 0f) { _hammerWait -= dt; return; }
            var game = _game.TryCast<Minigame_Hammer>();
            if (game == null || game.m_Button == null || _samples < 2) return;
            // The pad sinks when struck and springs back: the next blow counts once it is all the way up again, and
            // the game is ready for it (it ignored one landing while it was still playing out the last).
            if (!_padRestKnown) { _padRest = game.m_Button.localPosition; _padRestKnown = true; }
            // How far down it went on the last blow; the next counts once it is most of the way back up.
            float sunk = (game.m_Button.localPosition - _padRest).magnitude;
            _padDeepest = Mathf.Max(_padDeepest, sunk);
            if (sunk > Mathf.Max(0.02f, _padDeepest * PadReadyFraction) || _forceAttack) return;
            try { if (!game.m_GameReset) game.m_GameReset = true; } catch { }
            int newest = (_next + HeadPos.Length - 1) % HeadPos.Length, oldest = _samples < HeadPos.Length ? 0 : _next;
            float span = HeadTime[newest] - HeadTime[oldest];
            if (span < 1e-3f) return;
            var velocity = (HeadPos[newest] - HeadPos[oldest]) / span;
            float speed = velocity.magnitude / ws;
            // Any part of the hammer meeting the pad counts, a tap as much as a full swing: the pad's own shape,
            // and the hammer's.
            var hammer = WorldBounds(held);
            // Where it was last frame too: a fast swing can pass right through the pad between two frames.
            if (_lastHammer.size.sqrMagnitude > 0f) { var now = hammer; hammer.Encapsulate(_lastHammer); _lastHammer = now; }
            else _lastHammer = hammer;
            var pad = WorldBounds(game.m_Button);
            if (pad.size.sqrMagnitude < 1e-6f) pad = new Bounds(game.m_Button.position, Vector3.one * (HammerReachMetres * ws));
            pad.Expand(0.06f * ws);
            bool touching = hammer.Intersects(pad);
            if (!touching) { _blowArmed = true; return; } // lifted clear: ready for the next blow
            if (!_blowArmed || velocity.y > -0.3f * ws) return; // only coming down onto it, and once per touch
            _blowArmed = false;
            _hammerStrength = Mathf.Clamp(speed / HammerFullMetres, 0.05f, 1f);
            float down = speed;
            _forceAttack = true;
            _padDeepest = 0f; // measured afresh for this blow
            _hammerWait = 0.15f;      // the next blow counts as soon as the pad is back up (checked below)
            VRInput.Haptic((Hand)_hand, 0.1f, 1f);
        }

        public static void BeforeHammerHit(Minigame_Hammer game)
        {
            if (_hammerStrength < 0f || _game == null || game.Pointer != _game.Pointer) return;
            try { game.m_ClickValue = _hammerStrength; } catch { } // the game's swinging meter is left to itself
            _hammerStrength = -1f;
        }

        // ------------------------------------------------------------------ back to the counter

        // Where each counter piece lives (its own local pose), kept from the first time it is seen.
        private static readonly Dictionary<IntPtr, (Vector3 pos, Quaternion rot, Vector3 scale)> CopyHome = new Dictionary<IntPtr, (Vector3, Quaternion, Vector3)>();
        private static (Vector3 pos, Quaternion rot, Vector3 scale) _home;
        private static Vector3 _pieceCentre, _parentScale, _fromCentre, _toCentre;

        private static void RememberCopyHome(Transform t)
        {
            if (t != null && !CopyHome.ContainsKey(t.Pointer)) CopyHome[t.Pointer] = (t.localPosition, t.localRotation, t.localScale);
        }

        /// <summary>
        /// Let go: the item in the hand flies, whole, straight to where it lies by the booth, growing to that one's
        /// size; there it is swapped for the one lying there, and the game is made ready again. (Flying the piece by
        /// the booth instead sent only part of it, from the wrong spot, and it seemed to vanish.)
        /// </summary>
        private static bool FlyHeldHome(WinnableMiniGameBaseController game)
        {
            try
            {
                var held = game.HeldObject;
                if (held == null) return false;
                var pieces = CounterCopy(game, game.m_InteractGameStart, game.m_PickupStartingPosition);
                // A piece of the held item and its twin by the booth: the same model.
                Transform hp = null, cp = null;
                foreach (var c in pieces)
                {
                    var cm = c.GetComponent<MeshFilter>()?.sharedMesh;
                    if (cm == null) continue;
                    foreach (var mf in held.GetComponentsInChildren<MeshFilter>(true))
                        if (mf.sharedMesh != null && mf.sharedMesh.Pointer == cm.Pointer) { hp = mf.transform; cp = c.transform; break; }
                    if (hp != null) break;
                }
                if (hp == null) return false;
                // Where the whole held item must be for its piece to lie exactly on the twin.
                var pieceRot = Quaternion.Inverse(held.rotation) * hp.rotation;
                var toRot = cp.rotation * Quaternion.Inverse(pieceRot);
                float factor = cp.lossyScale.x / Mathf.Max(1e-6f, hp.lossyScale.x);
                var toScale = held.localScale * factor;
                var pieceLocal = held.InverseTransformPoint(hp.position);
                var targetLossy = held.lossyScale * factor;
                var toPos = cp.position - toRot * Vector3.Scale(pieceLocal, targetLossy);

                var mesh = hp.GetComponent<MeshFilter>().sharedMesh;
                _pieceCentre = held.InverseTransformPoint(hp.TransformPoint(mesh.bounds.center)); // the item's middle, in its own space
                _returning = held;
                _returningGame = game;
                _fromPos = held.position; _fromRot = held.rotation; _fromScale = held.localScale;
                _toPos = toPos; _toRot = toRot; _toScale = toScale;
                _parentScale = held.parent != null ? held.parent.lossyScale : Vector3.one;
                _fromCentre = held.TransformPoint(_pieceCentre);
                _toCentre = toPos + toRot * Vector3.Scale(_pieceCentre, Vector3.Scale(_parentScale, toScale));
                _returnT = 0f;
                return true;
            }
            catch (Exception e) { ModLog.Warning($"[VR] Carnival return: {e.Message}"); return false; }
        }

        private static void UpdateReturn()
        {
            if (_returning == null || _returnT >= 1f) return;
            _returnT = Mathf.Min(1f, _returnT + Time.unscaledDeltaTime / ReturnSeconds);
            try
            {
                float t = _returnT * _returnT * (3f - 2f * _returnT);
                // Its middle goes straight there; turning about its own pivot (the end of the handle) swung it round.
                var r = Quaternion.Slerp(_fromRot, _toRot, t);
                var sc = Vector3.Lerp(_fromScale, _toScale, t);
                var centre = Vector3.Lerp(_fromCentre, _toCentre, t);
                _returning.SetPositionAndRotation(centre - r * Vector3.Scale(_pieceCentre, Vector3.Scale(_parentScale, sc)), r);
                _returning.localScale = sc;
                if (_returnT >= 1f)
                {
                    var g = _returningGame;
                    _returning = null;
                    _returningGame = null;
                    if (g != null) ResetGame(g); // swapped for the one lying there
                }
            }
            catch { _returning = null; }
        }

        /// <summary>
        /// How far a point is from the item lying by the booth, measured to its own shape (a box along its own axes,
        /// so the space around a leaning hammer is not counted as the hammer).
        /// </summary>
        public static bool ItemDistance(Interactable start, Vector3 point, out float distance)
        {
            distance = float.MaxValue;
            if (!ItemSpot(start, out var spot)) return false;
            foreach (var g in Games)
            {
                try
                {
                    if (g.m_InteractGameStart == null || g.m_InteractGameStart.Pointer != start.Pointer) continue;
                    foreach (var r in CounterCopy(g, start, spot))
                    {
                        RememberCopyHome(r.transform);
                        var mf = r.GetComponent<MeshFilter>();
                        if (mf == null || mf.sharedMesh == null) continue;
                        var local = r.transform.InverseTransformPoint(point);
                        var b = mf.sharedMesh.bounds;
                        var closest = r.transform.TransformPoint(b.ClosestPoint(local));
                        distance = Mathf.Min(distance, Vector3.Distance(point, closest));
                    }
                    if (distance < float.MaxValue) return true;
                }
                catch { }
            }
            distance = Vector3.Distance(point, spot);
            return true;
        }

        // ------------------------------------------------------------------ the bottles: balls on the counter

        private sealed class Booth
        {
            public Minigame_BallToss Game;
            public readonly List<Transform> Balls = new List<Transform>();
            public readonly HashSet<IntPtr> Thrown = new HashSet<IntPtr>();
            public float EndAt = -1f, GiveUpAt = -1f;
            public bool Started;
        }

        private static readonly List<Booth> Booths = new List<Booth>();
        private const int BallCount = 3;

        /// <summary>The ball booth: its start is handled here (taking a ball), and three balls are laid on its counter.</summary>
        public static void AddBallBooth(Minigame_BallToss game)
        {
            if (game != null && !Enabled(game)) return; // switched off for now
            if (game == null || Booths.Exists(b => b.Game.Pointer == game.Pointer)) return;
            var booth = new Booth { Game = game };
            Booths.Add(booth);
            try { if (game.m_InteractGameStart != null) VRLaterChapters.Block(game.m_InteractGameStart); } catch { }
            LayBalls(booth);
        }

        /// <summary>Three of the game's own balls, resting side by side on the counter where its ball lies.</summary>
        private static void LayBalls(Booth booth)
        {
            foreach (var old in booth.Balls) try { if (old != null) UnityEngine.Object.Destroy(old.gameObject); } catch { }
            booth.Balls.Clear();
            booth.Thrown.Clear();
            booth.EndAt = booth.GiveUpAt = -1f;
            try
            {
                var game = booth.Game;
                var prefab = game.m_BallObject;
                if (prefab == null) return;
                var at = game.m_PickupStartingPosition;
                if (at.sqrMagnitude < 1f && game.m_InteractGameStart != null) at = ((Component)game.m_InteractGameStart).transform.position; // not set yet at load
                var look = game.m_LocalLookTransform;
                var side = look != null ? look.right : Vector3.right;
                side.y = 0f; side = side.sqrMagnitude > 1e-4f ? side.normalized : Vector3.right;
                var sphere = prefab.GetComponent<SphereCollider>();
                float radius = sphere != null ? sphere.radius * Mathf.Abs(prefab.transform.lossyScale.x) : 0.4f;
                for (int i = 0; i < BallCount; i++)
                {
                    var spot = at + side * ((i - 1) * radius * 2.6f);
                    // On the counter's top, whatever its height.
                    if (Physics.Raycast(spot + Vector3.up * 3f, Vector3.down, out var hit, 6f, Physics.DefaultRaycastLayers, QueryTriggerInteraction.Ignore))
                        spot = hit.point + Vector3.up * (radius + 0.01f);
                    var go = UnityEngine.Object.Instantiate(prefab.gameObject);
                    go.name = "BendyVR_CarnivalBall";
                    go.transform.SetParent(null, true);
                    go.transform.position = spot;
                    go.SetActive(true);
                    foreach (var gm in go.GetComponents<Behaviour>())
                        if (gm.GetIl2CppType().Name == "GravityModifier") gm.enabled = false; // thrown balls get the world's full gravity already
                    var body = go.GetComponent<Rigidbody>();
                    if (body != null) { body.velocity = Vector3.zero; body.isKinematic = true; }
                    VRRegularInteractables.RegisterObject(go.transform, quiet: true);
                    VRRegularInteractables.StillUntilGrabbed(go.transform); // lies on the counter until taken
                    var me = go.transform;
                    VRRegularInteractables.OnGrabbed(me, () => BallTaken(booth));
                    VRRegularInteractables.OnReleased(me, () => BallThrown(booth, me));
                    booth.Balls.Add(me);
                }
                // The game's own ball on the counter stays out of sight while ours are there.
                try { if (game.m_InteractGameStart != null) foreach (var r in ((Component)game.m_InteractGameStart).GetComponentsInChildren<Renderer>(true)) r.enabled = false; } catch { }
            }
            catch (Exception e) { ModLog.Warning($"[VR] Carnival balls: {e.Message}"); }
        }

        /// <summary>The first ball taken starts the game (its music, its bottles set up).</summary>
        private static void BallTaken(Booth booth)
        {
            if (booth.Started) return;
            booth.Started = true;
            _hushUntil = 0f; // a new game: its song plays
            try
            {
                VRLaterChapters.SetLastHand(VRRig.Dominant);
                AllowStart = true;
                try { booth.Game.m_InteractGameStart.Interact(); } finally { AllowStart = false; }
            }
            catch (Exception e) { ModLog.Warning($"[VR] Ball game start: {e.Message}"); }
        }

        private static void BallThrown(Booth booth, Transform ball)
        {
            if (ball == null || !booth.Thrown.Add(ball.Pointer)) return;
            VRRegularInteractables.NoMoreGrabs(ball); // thrown is thrown: three fresh ones come with the next game
            try { booth.Game.m_BallCount = booth.Thrown.Count; } catch { }
            if (booth.Thrown.Count >= BallCount) booth.EndAt = Time.unscaledTime + 3f; // the last ball lands first
        }

        private const float BoothLeaveMetres = 4f; // this far from the ball booth mid-game, the game is lost

        /// <summary>The ball game given up: scored as it stands (a win if enough bottles are already down, a loss otherwise) and reset.</summary>
        private static void FailBooth(Booth booth, string why)
        {
            if (!booth.Started) return;
            booth.EndAt = -1f;
            try { booth.Game.m_BallCount = booth.Game.m_BallLimit; booth.Game.ThrowSequence(); }
            catch (Exception e) { ModLog.Warning($"[VR] Ball game end: {e.Message}"); }
            try { NoteMusic(booth.Game); } catch { }
            try { if ((int)booth.Game.CurrentState != 0) Quit(booth.Game); } catch { }
            try { booth.Game.SetState(WinnableMiniGameBaseController.MiniGameState.INACTIVE); } catch { }
            booth.Started = false;
            LayBalls(booth);
            StopSongs("the ball game was lost");
            _hushUntil = Time.unscaledTime + 5f;
        }

        private static void UpdateBooths()
        {
            foreach (var booth in Booths)
            {
                try
                {
                    if (booth.Started && VRRig.Head != null)
                    {
                        var d = VRRig.Head.position - booth.Game.m_PickupStartingPosition; d.y = 0f;
                        if (d.magnitude > BoothLeaveMetres * VRRig.WorldScale) { FailBooth(booth, "walked away"); continue; }
                    }
                    if (booth.EndAt > 0f && Time.unscaledTime >= booth.EndAt)
                    {
                        // All thrown: the game scores the bottles and ends as it does after its third ball.
                        booth.EndAt = -1f;
                        booth.GiveUpAt = Time.unscaledTime + 6f;
                        try { booth.Game.m_BallCount = booth.Game.m_BallLimit; booth.Game.ThrowSequence(); }
                        catch (Exception e) { ModLog.Warning($"[VR] Ball game end: {e.Message}"); }
                    }
                    bool over = booth.Started && (_game == null || _game.Pointer != booth.Game.Pointer);
                    if (booth.GiveUpAt > 0f && (over || Time.unscaledTime >= booth.GiveUpAt))
                    {
                        if (!over && _game != null && _game.Pointer == booth.Game.Pointer) Quit(_game);
                        booth.Started = false;
                        LayBalls(booth); // three fresh balls; the bottles stand up again when the next game starts
                    }
                }
                catch { /* gone with its level */ }
            }
        }

        public static void OnSceneUnloaded()
        {
            if (_game != null) ReleaseHands();
            _game = null;
            _returning = null;
            Games.Clear();
            Booths.RemoveAll(b => { try { return b.Game == null || ((Component)b.Game).gameObject == null; } catch { return true; } });
        }

        internal static string DebugBlow(float strength)
        {
            if (_game == null) return "no game";
            try { DG.Tweening.ShortcutExtensions.DOComplete(_game.HeldObject, true); } catch { }
            _liftDone = true;
            _hammerStrength = strength;
            _forceAttack = true;
            return $"counter copy hidden={HiddenOnCounter.Count > 0}";
        }

        /// <summary>For tests: the hand lets go of the item it holds.</summary>
        internal static void DebugRelease() { if (_game != null) LetGoOf("let go (test)"); }

        internal static string DebugReturning()
        {
            if (_returning == null) return "nothing flying";
            var r = _returning.GetComponent<Renderer>();
            return $"{_returning.name} at {_returning.position:F1} shown={(r != null && r.enabled && r.gameObject.activeInHierarchy)} scale {_returning.localScale:F2} t {_returnT:F2}";
        }

        internal static string DebugState() => _game == null ? "no game" : $"{_kind} in {(Hand)Mathf.Max(0, _hand)} holding={_holding} measured={_measured}";
        internal static int DebugBalls => Booths.Count > 0 ? Booths[0].Balls.Count : -1;
        internal static void DebugThrow(int n) { foreach (var b in Booths) foreach (var ball in b.Balls) { if (n-- <= 0) return; BallTaken(b); BallThrown(b, ball); } }
        internal static string DebugBoothStarted() { var r = ""; foreach (var b in Booths) r += $"started={b.Started} thrown={b.Thrown.Count} "; return r; }

        internal static void DebugThrowAll() { foreach (var b in Booths) foreach (var ball in b.Balls) { BallTaken(b); BallThrown(b, ball); } }
        internal static string DebugBooth() => Booths.Count == 0 ? "no booth" : $"started={Booths[0].Started} thrown={Booths[0].Thrown.Count} ending={(Booths[0].EndAt > 0f)} balls={Booths[0].Balls.Count}";
    }
}
