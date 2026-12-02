using System;
using System.Collections.Generic;
using UnityEngine;

namespace BendyVR.VR
{
    internal enum RigMode { Free, Menu, Game }

    /// <summary>
    /// Owns the tracking origin, head, hands and eye rendering. Driven from the plugin's LateUpdate.
    /// Per frame work is limited to what VR fundamentally needs (pose -> transforms, two eye renders,
    /// submit). Everything else is event driven from Harmony patches.
    /// </summary>
    internal static class VRRig
    {
        public static GameObject Root;
        public static Transform Origin, Head, LeftHand, RightHand;
        public static RigMode Mode = RigMode.Free;

        public static Transform DominantHand => VRConfig.LeftHanded.Value ? LeftHand : RightHand;
        public static Transform OffHand => VRConfig.LeftHanded.Value ? RightHand : LeftHand;
        public static Hand Dominant => VRConfig.LeftHanded.Value ? Hand.Left : Hand.Right;
        public static Hand Off => VRConfig.LeftHanded.Value ? Hand.Right : Hand.Left;

        private static RenderTexture _leftEye, _rightEye;
        private static Camera _fallbackCam;
        private static Camera _sourceCam;
        private static Camera _colorCam;   // the game's second camera, which applies grading, bloom and brightness

        // Game binding
        private static PlayerController _player;
        private static CharacterController _cc;
        private static Transform _camContainer;
        private static Transform _camContainerRestParent; // cutscenes hand the camera container to another parent
        private static bool _inCutscene;
        private static float _cutsceneYaw;
        private static Vector3 _cutscenePos, _cutsceneHeadAnchor;
        private const float CutsceneTurnRate = 8f, CutsceneFollowRate = 12f;
        private static Vector3 _camContainerRestLocal;   // camera container offset in player space at rest
        private static Vector3 _originShift;             // world XZ shift from roomscale / turning
        private static float _originYaw;                 // world yaw of the tracking space
        private static float _lastBodyYaw;               // the yaw we last gave Henry's body
        private static float _lastSnapAt = -10f;         // when the game last snapped Henry's facing round
        private static Transform _ridden;                // the boat carrying Henry
        private static float _riddenYaw;
        private static Vector3 _riddenOriginLocal;       // the play space's spot on the boat, so it travels with it
        private static bool _riddenOriginValid;

        // A cutscene moving or turning the view this frame (Comfort Mode darkens the edges then).
        private static bool _cutsceneMoving;
        private static Vector3 _lastCutOrigin;
        private static float _lastCutYaw;
        private static bool _ownTurn; // you turned this frame: not the cutscene's motion

        private static float _peakY;                     // recent highest point, to tell real landings apart
        private static bool _turnLatched;
        private static bool _needsRecenter;

        // Fixed origin for menu mode
        private static Vector3 _menuOriginPos;
        private static Vector3 _menuViewer;
        private static Quaternion _menuFacing = Quaternion.identity;
        private static float _recenterAt = -1f;
        private static bool _menuAlignPending;
        private static Quaternion _menuOriginRot = Quaternion.identity;

        // Movement output read by input patches
        public static float GameMoveX, GameMoveY;

        /// <summary>True while the stick is walking Henry (physically walking around your room is silent).</summary>
        public static bool StickMoving { get; private set; }
        /// <summary>Where the stick is sending you, flat in the world (zero when it is centred).</summary>
        public static Vector3 StickWorld { get; private set; }

        /// <summary>True when Henry has actually dropped, as opposed to the capsule settling.</summary>
        public static bool FellRecently => _player != null && _peakY - ((Component)_player).transform.position.y > 0.35f;

        /// <summary>Game units per real metre. Applied as the tracking origin's scale.</summary>
        public static float WorldScale { get; private set; } = 1f;
        private static float _gameEyeHeight = -1f;

        public static void Create()
        {
            _player = null; _cc = null; _camContainer = null; _camContainerRestParent = null; _colorCam = null;
            _inCutscene = false;
            _originShift = Vector3.zero;
            Mode = RigMode.Free;

            Root = new GameObject("BendyVR_Rig");
            UnityEngine.Object.DontDestroyOnLoad(Root);
            Origin = new GameObject("Origin").transform; Origin.SetParent(Root.transform, false);
            Head = new GameObject("Head").transform; Head.SetParent(Origin, false);
            LeftHand = new GameObject("LeftHand").transform; LeftHand.SetParent(Origin, false);
            RightHand = new GameObject("RightHand").transform; RightHand.SetParent(Origin, false);

            var camGo = new GameObject("BendyVR_FallbackEye");
            camGo.transform.SetParent(Root.transform, false);
            _fallbackCam = camGo.AddComponent<Camera>();
            _fallbackCam.enabled = false;
            _fallbackCam.nearClipPlane = 0.02f;
            _fallbackCam.farClipPlane = 600f;
            _fallbackCam.clearFlags = CameraClearFlags.Skybox;
            _fallbackCam.backgroundColor = Color.black;
            _fallbackCam.cullingMask = ~(1 << 5); // everything but UI (UI is shown on our panel)
            _fallbackCam.useOcclusionCulling = true;

            CreateEyeTextures();
            _sourceCam = _fallbackCam;
            MeasureHenryFromPrefab();
            ApplyWorldScale();
        }

        // ------------------------------------------------------------------ world scale

        /// <summary>Reads Henry's eye height from the player prefab so the menu already uses the right scale.</summary>
        private static void MeasureHenryFromPrefab()
        {
            try
            {
                var prefab = Resources.Load<GameObject>("gameplay/characters/player/playercontroller");
                if (prefab == null) { ModLog.Warning("[VR] Player prefab not found; world scale waits for the player."); return; }
                var root = prefab.transform;
                var cc = prefab.GetComponentInChildren<CharacterController>(true);
                Transform eye = null;
                var pc = prefab.GetComponentInChildren<PlayerController>(true);
                if (pc != null)
                {
                    try { eye = pc.CameraParent; } catch { /* not serialised */ }
                    if (eye == null) try { eye = pc.HeadContainer; } catch { /* not serialised */ }
                }
                if (eye == null)
                    foreach (var t in prefab.GetComponentsInChildren<Transform>(true))
                        if (t.name.IndexOf("camera", StringComparison.OrdinalIgnoreCase) >= 0) { eye = t; break; }
                if (eye == null || cc == null) { ModLog.Warning("[VR] Could not measure Henry from the prefab."); return; }

                var ccT = ((Component)cc).transform;
                float feet = root.InverseTransformPoint(ccT.TransformPoint(cc.center - Vector3.up * cc.height * 0.5f)).y;
                float eyeY = root.InverseTransformPoint(eye.position).y;
                SetGameEyeHeight(eyeY - feet, "prefab " + eye.name);
            }
            catch (Exception e) { ModLog.Warning($"[VR] Measuring Henry failed: {e.Message}"); }
        }

        private static void SetGameEyeHeight(float h, string source)
        {
            if (h < 0.3f || h > 10f) { ModLog.Warning($"[VR] Ignoring implausible eye height {h:F2} ({source})."); return; }
            _gameEyeHeight = h;
            ModLog.Msg($"[VR] Henry's eye height is {h:F2} game units ({source}).");
            ApplyWorldScale();
        }

        public static void ApplyWorldScale()
        {
            float s = VRConfig.WorldScale.Value;
            if (s <= 0f)
                s = _gameEyeHeight > 0 ? _gameEyeHeight / Mathf.Max(1f, VRConfig.PlayerEyeHeight.Value) : 1f;
            s = Mathf.Clamp(s, 0.25f, 4f);
            bool same = Mathf.Approximately(s, WorldScale) && Origin != null && Mathf.Approximately(Origin.localScale.x, s);
            WorldScale = s;
            if (Origin != null) Origin.localScale = Vector3.one * s;
            if (same) return;
            VRWeapon.OnWorldScaleChanged();
            ModLog.Msg($"[VR] World scale {s:F2}.");
        }

        private static void CreateEyeTextures()
        {
            if (_leftEye != null && _rightEye != null) { VRSystem.SetEyeTextures(_leftEye, _rightEye); return; }
            // The game renders deferred, which never uses multisampling. A multisampled eye only costs memory and a resolve.
            _leftEye = MakeEye("BendyVR_LeftEye", 1);
            _rightEye = MakeEye("BendyVR_RightEye", 1);
            VRSystem.SetEyeTextures(_leftEye, _rightEye);
        }

        private static RenderTexture MakeEye(string name, int msaa)
        {
            var rt = new RenderTexture((int)VRSystem.EyeWidth, (int)VRSystem.EyeHeight, 24, RenderTextureFormat.ARGB32, RenderTextureReadWrite.Default)
            {
                name = name,
                antiAliasing = msaa,
                useMipMap = false,
                hideFlags = HideFlags.DontUnloadUnusedAsset, // the game clears unused assets on every level load
            };
            rt.Create();
            UnityEngine.Object.DontDestroyOnLoad(rt);
            return rt;
        }

        public static RenderTexture LeftEyeTexture => _leftEye;
        public static RenderTexture RightEyeTexture => _rightEye;

        // ------------------------------------------------------------------ game binding (events)

        public static void BindPlayer(PlayerController player)
        {
            try
            {
                _player = player;
                _cc = player.CharacterController;
                _camContainer = player.CameraParent;
                if (_camContainer == null) _camContainer = player.HeadContainer;
                _camContainerRestParent = _camContainer != null ? _camContainer.parent : null;
                _inCutscene = false;
                _camContainerRestLocal = _camContainer != null
                    ? ((Component)player).transform.InverseTransformPoint(_camContainer.position)
                    : new Vector3(0, 1.6f, 0);
                _originShift = Vector3.zero;
                _originYaw = _lastBodyYaw = ((Component)player).transform.eulerAngles.y;
                _peakY = ((Component)player).transform.position.y;
                _needsRecenter = true;

                if (_cc != null)
                {
                    var ptT = ((Component)player).transform;
                    var ccT = ((Component)_cc).transform;
                    float feet = ptT.InverseTransformPoint(ccT.TransformPoint(_cc.center - Vector3.up * _cc.height * 0.5f)).y;
                    SetGameEyeHeight(_camContainerRestLocal.y - feet, "player");
                }

                try { player.SetCameraSway(false); } catch { /* optional */ }

                VRWeapon.Attach(player);
                VRRegularInteractables.ExcludeFromRay(player);
                Mode = RigMode.Game;
            }
            catch (Exception e) { ModLog.Error($"[VR] BindPlayer: {e}"); }
            RefreshSourceCamera();
        }

        public static void UnbindPlayer()
        {
            VRWeapon.Detach();
            _player = null; _cc = null; _camContainer = null;
            if (Mode == RigMode.Game) Mode = RigMode.Free;
            RefreshSourceCamera();
        }

        public static void OnSceneUnloaded()
        {
            _holdView = false;
            _face = null;
            _noTurn = _noTurnStrict = _noTurnKeep = false;
            if (_confined) SetConfined(false);
            if (_player == null) return;
            bool alive;
            try { alive = ((Component)_player).gameObject.scene.isLoaded; } catch { alive = false; }
            if (!alive) UnbindPlayer();
        }

        public static void EnterMenuStage(Vector3 viewerFloorPos, Quaternion viewerYaw)
        {
            _menuViewer = viewerFloorPos;
            _menuFacing = viewerYaw;
            _menuOriginPos = viewerFloorPos;
            _menuOriginRot = viewerYaw;
            _menuAlignPending = !VRSystem.HeadValid;
            Mode = RigMode.Menu;
            // Re-centre the user's real position onto the stage spot.
            if (VRSystem.HeadValid)
            {
                var hp = VRSystem.HeadPosition; hp.y = 0;
                float hmdYaw = VRSystem.HeadRotation.eulerAngles.y;
                _menuOriginRot = viewerYaw * Quaternion.Euler(0, -hmdYaw, 0);
                _menuOriginPos = viewerFloorPos - _menuOriginRot * (hp * WorldScale); // tracking metres are scaled by the rig
            }
            RefreshSourceCamera();
        }

        public static void ExitMenuStage()
        {
            if (Mode == RigMode.Menu) Mode = _player != null ? RigMode.Game : RigMode.Free;
            RefreshSourceCamera();
        }

        /// <summary>Picks which camera renders the eyes. Called on events and from the maintenance tick every few seconds.</summary>
        public static void RefreshSourceCamera()
        {
            if (Root == null) return;
            VRMainCamera.Ensure(Head);
            Camera cam = null;
            if (Mode != RigMode.Menu)
            {
                try
                {
                    var gm = GameManager.Instance;
                    var gc = gm != null ? gm.GameCamera : null;
                    if (gc != null && gc.Camera != null && ((Component)gc).gameObject.activeInHierarchy) cam = gc.Camera;
                }
                catch { cam = null; }
            }
            if (cam == null) cam = _fallbackCam;

            if (cam != _sourceCam)
            {
                _sourceCam = cam;
                VRMainCamera.SyncDecals();
            }
            _colorCam = null;
            if (cam != _fallbackCam)
            {
                try { _colorCam = GameManager.Instance.GameCamera.WeaponCamera; } catch { _colorCam = null; }
                cam.enabled = false;                 // we render it manually per eye
                cam.nearClipPlane = 0.02f * WorldScale;
                cam.stereoTargetEye = StereoTargetEyeMask.None;
                VRWeapon.MergeWeaponCamera();
                ApplyGameLook();
            }
        }

        public static bool IsSourceCamera(Camera c) => c == _sourceCam;
        internal static Camera DebugSourceCam => _sourceCam;
        internal static Matrix4x4 DebugCulling(float near, float far) => SharedCullingMatrix(Head.position, Head.rotation, WorldScale, near, far);

        public static Collider PlayerCollider => _cc;

        /// <summary>Soft effects that look the same at lower internal resolution, which matters at headset resolution.</summary>
        internal static void ApplyPerformanceSettings(GameCamera gc)
        {
            var shafts = gc.m_VolumetricLighting;
            if (shafts != null && shafts.Resolution != VolumetricLightRenderer.VolumtericResolution.Quarter)
                shafts.Resolution = VolumetricLightRenderer.VolumtericResolution.Quarter;

            var depth = gc.m_PostProcessingProfileDepth;
            if (depth == null) return;
            var occlusion = depth.ambientOcclusion.settings;
            if (occlusion.downsampling) return;
            occlusion.downsampling = true;
            depth.ambientOcclusion.settings = occlusion;
        }

        /// <summary>
        /// No vignette in a headset, and the cheaper internal resolutions. Everything else is left to the player's
        /// settings: this runs every few seconds, and forcing light shafts and shadows back on here undid the menu.
        /// </summary>
        private static void ApplyGameLook()
        {
            try
            {
                var gc = GameManager.Instance?.GameCamera;
                if (gc == null || gc.m_VolumetricLighting == null) return;
                ApplyPerformanceSettings(gc);
                if (gc.m_PostProcessingProfileColor != null) gc.m_PostProcessingProfileColor.vignette.enabled = false;
                if (gc.m_PostProcessingProfileDepth != null) gc.m_PostProcessingProfileDepth.vignette.enabled = false;
            }
            catch (Exception e) { ModLog.Warning($"[VR] Game look: {e.Message}"); }
        }

        public static void Recenter()
        {
            _needsRecenter = true;
            _userRecenter = true;
            if (_confined) _confinedPending = true;
            // Riding chapter 5's boat: back on its deck, wherever you had got to (fallen off, stuck), facing its bow.
            try { if (_player != null) VRBoat.PutAboard(((Component)_player).transform, _cc); }
            catch (Exception e) { ModLog.Warning($"[VR] Back on the boat: {e.Message}"); }
        }

        // ------------------------------------------------------------------ per frame

        private static readonly HashSet<string> FailedOnce = new HashSet<string>();

        /// <summary>
        /// One part of the frame's work: if it throws, the rest still runs, and the eyes are still drawn and sent to the
        /// headset. (One part failing every frame used to skip both, which froze the picture in the headset while the
        /// game played on.) Each part's first failure is logged.
        /// </summary>
        private static void Safe(string what, Action work)
        {
            try { work(); }
            catch (Exception e)
            {
                if (FailedOnce.Add(what)) ModLog.Error($"[VR] {what} failed (the frame carries on without it): {e}");
            }
        }

        public static void LateUpdate()
        {
            Trace.Step("rig: WaitGetPoses");
            VRSystem.WaitGetPoses();
            Trace.Step("rig: input");
            Safe("VRInput.Update", () => VRInput.Update());

            // SteamVR's recenter moves the play space; give the new pose a moment to arrive, then put the player back.
            Safe("recenter", () => { if (VRSystem.PollRecenter()) _recenterAt = Time.unscaledTime + 0.2f; });
            if (_recenterAt > 0f && Time.unscaledTime >= _recenterAt)
            {
                _recenterAt = -1f;
                if (Mode == RigMode.Menu) EnterMenuStage(_menuViewer, _menuFacing);
                else Recenter();
            }

            Safe("pause button", () => CheckPauseButton());

            Trace.Step("rig: origin");
            Safe("VRCrouch.Update", () => VRCrouch.Update());
            Safe("unmap rig", () => VREnding.UnmapRig(Origin)); // the rig works out where it is in the game's own space
            Safe("origin", () => UpdateOrigin());
            Safe("map rig", () => VREnding.MapRig(Origin));   // through the ending's front door: the play space stands in chapter 1
            Trace.Step("rig: tracked");
            Safe("tracked transforms", () => ApplyTrackedTransforms());
            Trace.Step("rig: hands");
            Safe("VRHands.UpdateHands", () => VRHands.UpdateHands());
            Safe("VRObjectives.Update", () => VRObjectives.Update());
            Trace.Step("rig: ui");
            Safe("VRUI.UpdatePanelAndLaser", () => VRUI.UpdatePanelAndLaser());
            Safe("VRDamageVignette.Update", () => VRDamageVignette.Update());
            Safe("comfort vignette", () => VRComfortVignette.Update(GameMovedYou() || _cutsceneMoving, VRConfig.MovementVignette.Value && StickMoving));
            Safe("VRDeathTunnel.Update", () => VRDeathTunnel.Update());
            Safe("VRCredits.Update", () => VRCredits.Update());
            Safe("VRSkipHold.Update", () => VRSkipHold.Update());
            Trace.Step("rig: valves");
            Safe("VRWeapon.Update", () => VRWeapon.Update());
            Safe("VRSeeingTool.Update", () => VRSeeingTool.Update()); // after the weapon: it hangs from the holder the weapon moves
            Safe("VRFlashlight.Update", () => VRFlashlight.Update());
            Safe("VRValves.UpdateGrab", () => VRValves.UpdateGrab());
            Safe("VRItemDock.Update", () => VRItemDock.Update());
            Safe("VRLevers.Update", () => VRLevers.Update());
            Safe("GlowMirror.Update", () => GlowMirror.Update());
            Safe("VRPostEffects.Update", () => VRPostEffects.Update());
            Safe("VRPerformance.Update", () => VRPerformance.Update());
            Safe("VRSceneOptimizations.Update", () => VRSceneOptimizations.Update());
            Safe("VRBoat.Update", () => VRBoat.Update());
            Safe("VREnding.Update", () => VREnding.Update());
            Safe("VRSlides.Update", () => VRSlides.Update());
            Safe("VRLaterChapters.Update", () => VRLaterChapters.Update());
            Safe("VRCarnival.Update", () => VRCarnival.Update());
            Safe("VRInkMaker.Update", () => VRInkMaker.Update());
            Trace.Step("rig: doors");
            Safe("VRDoors.Update", () => VRDoors.Update());
            Safe("VRDarts.Update", () => VRDarts.Update());
            Safe("VRSystem.UpdatePendingFade", () => VRSystem.UpdatePendingFade());
            Safe("VRTouchables.Update", () => VRTouchables.Update());
            Safe("VRChapter3Tasks.Update", () => VRChapter3Tasks.Update());
            Safe("VRGuns.Update", () => VRGuns.Update());
            Safe("VRGunMag.Update", () => VRGunMag.Update());
            Safe("VRTriggers.Update", () => VRTriggers.Update());
            Safe("VRHingedLids.Update", () => VRHingedLids.Update());
            Safe("VRClosets.Update", () => VRClosets.Update());
            Safe("VRChapter3.Update", () => VRChapter3.Update());
            Trace.Step("rig: props");
            Safe("VRRegularInteractables.Update", () => VRRegularInteractables.Update());
            Trace.Step("rig: buttons");
            Safe("VRPhysicalButtons.Update", () => VRPhysicalButtons.Update());

            Trace.Step("rig: ui render");
            Safe("VRUI.RenderPanels", () => VRUI.RenderPanels());
            Trace.Step("rig: render");
            RenderEyes();
            Trace.Step("rig: submit");
            VRSystem.QueueSubmit();
            Trace.Step("rig: done");
        }

        private static void ApplyTrackedTransforms()
        {
            if (VRSystem.HeadValid)
                Head.SetLocalPositionAndRotation(VRSystem.HeadPosition, VRSystem.HeadRotation);

            var l = VRInput.Left; var r = VRInput.Right;
            if (l.PoseValid) LeftHand.SetLocalPositionAndRotation(l.WristPosition, l.WristRotation);
            if (r.PoseValid) RightHand.SetLocalPositionAndRotation(r.WristPosition, r.WristRotation);
            VRTied.Apply(LeftHand, RightHand);
            if (l.PoseValid) VRHandPhysics.Apply(Hand.Left, LeftHand);
            if (r.PoseValid) VRHandPhysics.Apply(Hand.Right, RightHand);
        }

        /// <summary>The frame the pause menu was opened; that same button press must not also close it.</summary>
        public static int PauseOpenedFrame { get; private set; } = -10;

        /// <summary>
        /// A pause button was pressed this frame. A button shared with something else gives way to it: the Quest's Y
        /// drops the magazine of a gun held in that hand instead, and the main hand's seeing-tool button never pauses.
        /// </summary>
        public static bool PausePressed()
        {
            for (int h = 0; h < 2; h++)
            {
                var hand = (Hand)h;
                var s = VRInput.Get(hand);
                if (!s.PauseDown) continue;
                bool shared = s.SecondaryDown || s.MagazineDown;
                if (shared && (hand == Dominant || VRWeapon.IsGunHand(hand))) continue;
                return true;
            }
            return false;
        }

        /// <summary>The game has no pause input of its own to hook, so a pause button opens and closes it directly.</summary>
        private static void CheckPauseButton()
        {
            if (Mode != RigMode.Game || MenuStage.Active || !PausePressed()) return;
            try
            {
                var gm = GameManager.Instance;
                if (gm == null) return;
                if (gm.isPaused)
                {
                    // Skips the menu's closing animation, from any of its pages.
                    var menu = gm.m_PauseMenu;
                    if (Time.frameCount > PauseOpenedFrame && menu != null && !menu.IsQuitting) menu.PlayOutComplete();
                    return;
                }
                if (!gm.isPauseReady) return;
                PauseOpenedFrame = Time.frameCount;
                gm.Pause();
            }
            catch (Exception e) { ModLog.Warning($"[VR] Pause: {e.Message}"); }
        }

        private static void UpdateOrigin()
        {
            switch (Mode)
            {
                case RigMode.Menu:
                    if (_menuAlignPending && VRSystem.HeadValid) EnterMenuStage(_menuViewer, _menuFacing);
                    Origin.SetPositionAndRotation(_menuOriginPos, _menuOriginRot);
                    GameMoveX = GameMoveY = 0;
                    return;

                case RigMode.Game when _player != null:
                    UpdateGameOrigin();
                    return;

                default:
                    GameMoveX = GameMoveY = 0;
                    return;
            }
        }

        private static bool _noTurn;
        private static bool _userRecenter; // asked for by the player (not the one made on loading in)

        // Which way a vehicle you ride faces: the view turns with it, so seated you face the way it goes.
        private static Func<Transform> _headingFrom;

        /// <summary>While this gives a transform, the view turns with it (a vehicle); null when the ride is over.</summary>
        public static void FollowHeading(Func<Transform> from) => _headingFrom = from;

        private static Transform Heading()
        {
            if (_headingFrom == null) return null;
            Transform t = null;
            try { t = _headingFrom(); } catch { }
            if (t == null) _headingFrom = null;
            return t;
        }
        private static bool _confined, _confinedPending;
        private static float _confinedLift;
        private static Func<bool> _confinedWhile;

        private static bool _noTurnStrict, _noTurnKeep;
        private static float _noTurnUntil;

        /// <summary>
        /// This cutscene moves you but never turns your view (the chapter 4 lift, chapter 3's opening). Strict: not even
        /// what the game does to Henry's own facing turns you (chapter 5's fight with Sammy swung the view about).
        /// </summary>
        /// <param name="untilLeft">Ends with this cutscene; otherwise lasts the given time through several.</param>
        public static void NoTurn(bool strict = false, float seconds = 90f, bool untilLeft = true)
        {
            _noTurn = true;
            if (strict) { _noTurnStrict = true; _noTurnKeep = !untilLeft; _noTurnUntil = Time.unscaledTime + seconds; } // never stuck if it never ends
        }

        private static bool NoTurnAtAll
        {
            get
            {
                if (_noTurnStrict && Time.unscaledTime > _noTurnUntil) _noTurnStrict = false;
                return _noTurnStrict || Time.unscaledTime < _faceUntil;
            }
        }

        private static float _faceYaw, _faceUntil = -1f;

        /// <summary>
        /// For a while, the view faces this way whatever the head does (after dying, while the screen is black, you are
        /// turned to the far end of the tunnel you walk down). Nothing else the game does turns you meanwhile.
        /// </summary>
        public static void FaceToward(Vector3 direction, float seconds)
        {
            direction.y = 0f;
            if (direction.sqrMagnitude < 1e-6f) return;
            _faceYaw = Mathf.Atan2(direction.x, direction.z) * Mathf.Rad2Deg;
            _faceUntil = Time.unscaledTime + seconds;
        }

        private static void ApplyFace()
        {
            if (Time.unscaledTime >= _faceUntil || Head == null) return;
            _originYaw += Mathf.DeltaAngle(Head.eulerAngles.y, _faceYaw); // the head ends up looking that way
        }

        // Comfort vignette outside cutscenes: the game moving you along (not your stick, your feet, or the boat).
        private static Vector3 _vigPos;
        private static float _vigYaw, _lastStickAt = -10f;
        private static bool _vigValid;

        private static bool GameMovedYou()
        {
            if (Origin == null) return false;
            float dt = Time.unscaledDeltaTime;
            var pos = Origin.position;
            bool moved = false;
            if (StickMoving) _lastStickAt = Time.unscaledTime;
            if (_vigValid && !_inCutscene && !_holdView && _ridden == null && dt > 1e-4f
                && Time.unscaledTime - _lastStickAt > 0.4f && Mathf.Abs(Mathf.DeltaAngle(_vigYaw, _originYaw)) < 0.01f)
            {
                var d = pos - _vigPos;
                d.y = 0f; // falling and crouching are not it
                float speed = d.magnitude / dt / WorldScale;
                moved = speed > 0.4f && speed < 20f; // faster is a jump to a new place, not motion
            }
            _vigPos = pos;
            _vigYaw = _originYaw;
            _vigValid = true;
            return moved;
        }

        /// <summary>
        /// In a vent or a ride: crouching is off, and your eyes are put at the game's own height for the space, now and
        /// each time you recentre (so ducking or sitting down for comfort never sinks you into the floor).
        /// </summary>
        public static void SetConfined(bool on, Func<bool> stillIn = null)
        {
            if (on == _confined && stillIn == null) return;
            _confined = on;
            _confinedPending = on;
            _confinedWhile = on ? stillIn : null;
            if (!on) _confinedLift = 0f;
        }

        public static bool Confined => _confined;

        private static bool _holdView, _holdUntilFree;
        private static float _holdUntil, _holdSince;
        private static Transform _face;
        private static float _raise;

        /// <summary>
        /// A moment where the game flies its camera about (chapter 4's first book shows you the shelf): in a headset
        /// the view stays where you are instead; the scene plays out with its sound and events all the same.
        /// </summary>
        /// <param name="untilFree">Also let go as soon as the player can move again (the cutscene is over).</param>
        public static void HoldView(bool on, bool untilFree = false)
        {
            _holdView = on;
            _holdUntilFree = on && untilFree;
            _holdSince = Time.unscaledTime;
            _holdUntil = Time.unscaledTime + 30f; // never stuck if the game forgets to end it
        }

        /// <summary>The game's free-roaming camera is done: a hold that waits for the player to be free carries on.</summary>
        public static void EndFreeRoamHold()
        {
            if (_holdView && !_holdUntilFree) HoldView(false);
        }

        /// <summary>This cutscene lifts you to someone's face: the view rises to it rather than staying low.</summary>
        public static void RaiseToFaceOf(Transform who)
        {
            _face = FindHead(who);
            if (_face == null) { _raise = 0f; return; }
        }

        private const float FaceBelowMetres = 0.12f; // eyes this far under the head bone: level with the face
        private const float MaxRaiseMetres = 0.5f;   // never lifted further than this

        internal static string DebugHead(Transform who) { var h = FindHead(who); return h == null ? "none" : $"{h.name} at {h.position.y - who.position.y:F1} above its feet"; }
        internal static bool DebugHolding => _holdView;
        internal static string DebugView => $"view held={_holdView} no turn={_noTurn} confined={_confined}";

        private static Transform FindHead(Transform who)
        {
            if (who == null) return null;
            Transform best = null;
            foreach (var t in who.GetComponentsInChildren<Transform>(true))
            {
                string n = t.name.ToLowerInvariant();
                if (!n.Contains("head") || n.Contains("headset") || n.Contains("nub") || n.Contains("end")) continue;
                if (best == null || t.position.y > best.position.y) best = t;
            }
            return best != null ? best : who;
        }

        /// <summary>The cutscene's lift: eyes a little below the face's top bone, in front of it, never lowered.</summary>
        private static void ApplyRaise(float dt)
        {
            if (_face == null) return;
            float want;
            try { want = _face.position.y - FaceBelowMetres * WorldScale - Head.position.y; }
            catch { _face = null; return; }
            want = Mathf.Clamp(want, 0f, MaxRaiseMetres * WorldScale);
            _raise = Mathf.Lerp(_raise, want, 1f - Mathf.Exp(-2.5f * dt)); // the rig was just placed afresh, so this is the whole gap
            Origin.position += Vector3.up * _raise;
        }

        /// <summary>
        /// Places the play space around Henry each frame. The steps run in this order on purpose: each one measures
        /// the head from where the steps before it left the play space.
        /// </summary>
        private static void UpdateGameOrigin()
        {
            Transform pt;
            try { pt = ((Component)_player).transform; }
            catch { UnbindPlayer(); return; } // destroyed with its scene

            if (ViewHeld(pt)) return;

            bool paused = VRUI.LaserActive;
            bool locked = false;
            try { locked = _player.isLocked; } catch { /* ignore */ }
            ApplyFace();

            float bodyYaw = pt.eulerAngles.y;
            FollowGameTurn(pt, bodyYaw, locked);

            _peakY = Mathf.Max(pt.position.y, _peakY - 6f * Time.unscaledDeltaTime);

            if (CutsceneRunning(locked))
            {
                UpdateCutscene(locked, paused);
                return;
            }
            if (_inCutscene) LeaveCutscene(pt);
            CheckConfinedEnd();

            CarryWithBoat(pt);
            if (!paused) ApplyStickTurn(pt);
            ApplyConfinedLift(pt);
            ApplyRecenter(pt, bodyYaw);
            FaceBowOnce(pt);

            PlaceOrigin(pt);
            DragBodyUnderHead(pt, locked);
            StopHeadAtWalls(pt);
            float targetYaw = ApplyStickMove(pt, paused, locked, bodyYaw);
            RememberSpotOnBoat(pt);

            if (locked) return;
            TurnBody(pt, targetYaw);
        }

        /// <summary>
        /// While the game flies its camera about, everything stays where it is. Only the body's turn is noted, so
        /// nothing jumps when it ends. True while the view is held.
        /// </summary>
        private static bool ViewHeld(Transform pt)
        {
            if (_holdView && Time.unscaledTime > _holdUntil) _holdView = false;
            if (_holdView && _holdUntilFree && Time.unscaledTime - _holdSince > 1.5f)
            {
                bool still = true;
                try { still = _player.isLocked || _player.isMoveLocked; } catch { }
                if (!still) { _holdView = false;  }
            }
            if (!_holdView) return false;
            _lastBodyYaw = pt.eulerAngles.y;
            GameMoveX = GameMoveY = 0f;
            StickMoving = false;
            return true;
        }

        /// <summary>Anything the game did to Henry's facing (cutscenes, forced look-ats) turns the player with him.</summary>
        private static void FollowGameTurn(Transform pt, float bodyYaw, bool locked)
        {
            float gameTurn = Mathf.DeltaAngle(_lastBodyYaw, bodyYaw);
            _cutsceneMoving = false;
            // Riding the boat (Henry is carried inside it): the view turns with the boat itself, never with what the
            // game does to Henry or its camera on the way. Henry's own turns are the boat's, already counted.
            var ridden = VRBoat.Carrying(pt);
            VRBoat.OpenDockWall(ridden != null, _cc);
            if (ridden != null)
            {
                float boatYaw = ridden.eulerAngles.y;
                if (_ridden == ridden) _originYaw += Mathf.DeltaAngle(_riddenYaw, boatYaw);
                else _riddenOriginValid = false;
                if (_ridden != ridden) {  _faceBow = true; }
                _riddenYaw = boatYaw;
            }
            // Aboard the boat (carried by it, or standing in it before and after the ride) you can always walk about it:
            // the game's stop on walking is lifted, and when it has Henry locked too, the body is moved by the mod.
            OnBoat = ridden != null || VRBoat.Riding(pt.position) != null;
            if (OnBoat) { try { if (_player.isMoveLocked) _player._isMoveLocked_k__BackingField = false; } catch { } }
            else if (NoTurnAtAll) { } // what the cutscene does to Henry's facing leaves the view alone
            // Riding a vehicle whose heading the view follows (chapter 4's cart): Henry turns with it as well, and
            // adding his turn on top turned the view twice as far as the cart.
            else if (locked && Heading() != null) { }
            else if (locked) _originYaw += gameTurn;
            else if (Mathf.Abs(gameTurn) > 30f)
            {
                // A one-off snap (a cutscene putting Henry somewhere) turns you with him. Snaps coming one after another
                // are the game turning him back each frame from what the headset says, and following those spun the
                // view round and round (seen riding the boat): they are left alone.
                if (Time.unscaledTime - _lastSnapAt > 0.5f) _originYaw += gameTurn;
                _lastSnapAt = Time.unscaledTime;
            }
            _ridden = ridden;
            _lastBodyYaw = bodyYaw;
        }

        private static void CheckConfinedEnd()
        {
            if (!_confined || _confinedWhile == null) return;
            bool still;
            try { still = _confinedWhile(); } catch { still = false; }
            if (!still) SetConfined(false);
        }

        /// <summary>
        /// On the boat the play space is carried with it, turning and all, so you stay where you stand on it. Left in
        /// the world, the body was dragged over the deck towards the head each time the boat turned.
        /// </summary>
        private static void CarryWithBoat(Transform pt)
        {
            if (_ridden == null || !_riddenOriginValid) return;
            PlaceOrigin(pt);
            var carried = _ridden.TransformPoint(_riddenOriginLocal) - Origin.position;
            carried.y = 0f;
            DebugCarried = carried;
            _originShift += carried;
        }

        /// <summary>Snap or smooth turning from the stick.</summary>
        private static void ApplyStickTurn(Transform pt)
        {
            float delta = ReadTurn();
            if (delta == 0) return;
            // The body has walked since last frame: measure the head from there, or the turn undoes the step.
            PlaceOrigin(pt);
            TurnAboutHead(pt, delta);
        }

        /// <summary>
        /// Turns the play space around the head, so the view pivots where you stand. The play space must already be
        /// placed for this frame.
        /// </summary>
        private static void TurnAboutHead(Transform pt, float degrees)
        {
            Vector3 headBefore = Head.position;
            _originYaw += degrees;
            PlaceOrigin(pt);
            var d = headBefore - Head.position; d.y = 0f;
            _originShift += d;
        }

        /// <summary>In a confined space, eyes at the game's eye height for it.</summary>
        private static void ApplyConfinedLift(Transform pt)
        {
            if (!_confined || !_confinedPending || !VRSystem.HeadValid || _camContainer == null) return;
            _confinedLift += _camContainer.position.y - Head.position.y;
            _confinedPending = false;
            PlaceOrigin(pt);
        }

        /// <summary>Face the way Henry faces, and put the user's real-world spot on top of him.</summary>
        private static void ApplyRecenter(Transform pt, float bodyYaw)
        {
            if (!_needsRecenter || !VRSystem.HeadValid) return;
            _originYaw += Mathf.DeltaAngle(Head.eulerAngles.y, bodyYaw);
            PlaceOrigin(pt);
            var d = pt.position - Head.position; d.y = 0;
            _originShift += d;
            _needsRecenter = false;
            _userRecenter = false;
            PlaceOrigin(pt);
        }

        /// <summary>
        /// The ride begins facing the bow, as chapter 4's cart faces you along its track. From then on the view turns
        /// with the boat, so if you never turn yourself you keep facing forward in it.
        /// </summary>
        private static void FaceBowOnce(Transform pt)
        {
            if (!_faceBow || _ridden == null || !VRSystem.HeadValid) return;
            _faceBow = false;
            PlaceOrigin(pt);
            var bow = _ridden.forward; bow.y = 0f;
            var look = Head.forward; look.y = 0f;
            if (bow.sqrMagnitude > 1e-4f && look.sqrMagnitude > 1e-4f)
                TurnAboutHead(pt, Vector3.SignedAngle(look, bow, Vector3.up));
        }

        /// <summary>Room scale: Henry's body is dragged under the headset as you walk about your room.</summary>
        private static void DragBodyUnderHead(Transform pt, bool locked)
        {
            if (!VRConfig.RoomScale.Value || locked || _cc == null || !VRSystem.HeadValid) return;
            var headLocalWorld = Origin.TransformPoint(VRSystem.HeadPosition);
            var delta = headLocalWorld - pt.position; delta.y = 0;
            if (!(delta.sqrMagnitude > 0.0025f)) return; // 5 cm dead zone
            var before = pt.position;
            // The small downward push keeps the controller grounded, so walking in your room never counts as landing.
            _cc.Move(delta + Vector3.down * (0.04f * WorldScale));
            if (OverVoid(pt))
            {
                // Walking in your room never takes Henry where nothing lies under him. Thin one-sided walls let the
                // body slip through (the apartment's entrance door, while it loaded) and he fell for ever.
                _cc.enabled = false; pt.position = before; _cc.enabled = true;
            }
            var moved = pt.position - before; moved.y = 0; DebugRoomMoved = moved;
            _originShift -= moved;
            PlaceOrigin(pt);
        }

        /// <summary>Nothing solid under Henry for a long way down: past the edge of the world.</summary>
        internal static bool OverVoid(Transform pt)
        {
            int mask = ~(1 << pt.gameObject.layer);
            return !Physics.Raycast(pt.position + Vector3.up * WorldScale, Vector3.down, 40f * WorldScale, mask, QueryTriggerInteraction.Ignore);
        }

        /// <summary>Leaning into a wall: the view stops at the surface instead of going through it.</summary>
        private static void StopHeadAtWalls(Transform pt)
        {
            if (!VRSystem.HeadValid) return;
            var head = Head.position;
            var body = new Vector3(pt.position.x, head.y, pt.position.z);
            var clear = VRHandPhysics.SweepPoint(body, head, 0.1f * WorldScale);
            var push = clear - head; push.y = 0;
            if (push.sqrMagnitude > 1e-6f) { _originShift += push; PlaceOrigin(pt); }
        }

        /// <summary>
        /// Stick walking. The game only lets Henry run forwards, so his body turns to face the direction of travel;
        /// standing still, it faces wherever you are looking. Returns the way the body should face.
        /// </summary>
        private static float ApplyStickMove(Transform pt, bool paused, bool locked, float bodyYaw)
        {
            var stick = paused ? Vector2.zero : VRInput.Move;
            StickMoving = stick.sqrMagnitude >= 0.01f;
            StickWorld = Vector3.zero;

            var headFwd = Head.forward; headFwd.y = 0;
            float targetYaw = headFwd.sqrMagnitude > 1e-4f ? Mathf.Atan2(headFwd.x, headFwd.z) * Mathf.Rad2Deg : bodyYaw;
            GameMoveX = GameMoveY = 0;
            if (!StickMoving) return targetYaw;

            Quaternion dirRot = VRConfig.HandDirectedMovement.Value ? OffHand.rotation : Head.rotation;
            var fwd = dirRot * Vector3.forward; fwd.y = 0;
            if (fwd.sqrMagnitude < 1e-4f) fwd = pt.forward;
            fwd.Normalize();
            var right = new Vector3(fwd.z, 0, -fwd.x);
            var world = fwd * stick.y + right * stick.x;
            StickWorld = world;

            if (OnBoat) BoatWalk(world); // the game keeps Henry facing the bow on the ride: walked by the mod, any way
            else if (locked)
            {
                var local = pt.InverseTransformDirection(world);
                GameMoveX = Mathf.Clamp(local.x, -1, 1);
                GameMoveY = Mathf.Clamp(local.z, -1, 1);
            }
            else
            {
                targetYaw = Mathf.Atan2(world.x, world.z) * Mathf.Rad2Deg;
                GameMoveY = Mathf.Clamp01(world.magnitude);
            }
            return targetYaw;
        }

        /// <summary>
        /// Where the play space sits on the boat, kept after this frame's walk. Kept before it, the next frame put the
        /// view back where the walk began and room scale then pulled the body back under the head (in a headset you
        /// could hardly move about the boat once it went).
        /// </summary>
        private static void RememberSpotOnBoat(Transform pt)
        {
            if (_ridden != null) { PlaceOrigin(pt); _riddenOriginLocal = _ridden.InverseTransformPoint(Origin.position); _riddenOriginValid = true; }
            else _riddenOriginValid = false;
        }

        private static void TurnBody(Transform pt, float targetYaw)
        {
            var bodyRot = Quaternion.Euler(0, targetYaw, 0);
            pt.rotation = bodyRot;
            _lastBodyYaw = pt.eulerAngles.y;
            // The game sets Henry's turn relative to whatever holds him (measured: a world turn of 30 inside a holder
            // turned 90 left him at 120). On the boat that added the boat's own turn on top, every frame: the ride's
            // endless spin.
            var lookRot = pt.parent != null ? Quaternion.Inverse(pt.parent.rotation) * bodyRot : bodyRot;
            try { _player.m_PlayerLook?.ForceRotation(lookRot); } catch { /* optional */ }
            if (_camContainer != null) _camContainer.rotation = Head.rotation; // what the game thinks you are looking at
        }

        private static float ReadTurn()
        {
            float tx = VRInput.Turn.x;
            switch (VRConfig.TurnModeValue)
            {
                case "Smooth":
                    return Mathf.Abs(tx) > 0.2f ? tx * VRConfig.SmoothTurnSpeed * Time.unscaledDeltaTime : 0f;
                case "Snap":
                    if (!_turnLatched && Mathf.Abs(tx) > 0.7f) { _turnLatched = true; return Mathf.Sign(tx) * VRConfig.SnapTurnAngle; }
                    if (Mathf.Abs(tx) < 0.3f) _turnLatched = false;
                    return 0f;
                default:
                    return 0f;
            }
        }

        private static float _strayParentSince = -1f;

        private static bool CutsceneRunning(bool locked)
        {
            if (_camContainer == null) return false;
            bool moveLocked = false;
            try { moveLocked = _player.isMoveLocked; } catch { /* ignore */ }
            if (locked || moveLocked) { _strayParentSince = -1f; return true; }
            if (_camContainer.parent == _camContainerRestParent) { _strayParentSince = -1f; return false; }
            // The camera was left with something else after a ride, and the player is free again: once that has
            // lasted a few seconds, it is where the camera now lives, and play carries on normally.
            if (_strayParentSince < 0f) _strayParentSince = Time.unscaledTime;
            if (Time.unscaledTime - _strayParentSince < 3f) return true;
            _camContainerRestParent = _camContainer.parent;
            _strayParentSince = -1f;
            return false;
        }

        /// <summary>
        /// The game owns the camera here: the view travels and turns with it, smoothed, while your head stays free to
        /// look around. Only its heading is followed, because tilting the whole room in a headset is disorienting.
        /// </summary>
        private static void UpdateCutscene(bool locked, bool paused)
        {
            float dt = Time.unscaledDeltaTime, ws = WorldScale;
            var vehicle = Heading();
            var facing = vehicle != null ? vehicle.forward : _camContainer.forward;
            facing.y = 0f;
            float yaw = facing.sqrMagnitude > 0.04f ? Mathf.Atan2(facing.x, facing.z) * Mathf.Rad2Deg : _cutsceneYaw;

            _riddenOriginValid = false;
            if (!_inCutscene)
            {
                _lastCutOrigin = Origin.position;
                _lastCutYaw = _originYaw;
                _inCutscene = true;
                _cutsceneYaw = yaw;
                _cutscenePos = _needsRecenter ? _camContainer.position : Head.position;
                _cutsceneHeadAnchor = VRSystem.HeadPosition;
                if (_needsRecenter && VRSystem.HeadValid) _originYaw += Mathf.DeltaAngle(Head.eulerAngles.y, yaw);
            }

            if (_confined && _confinedPending && VRSystem.HeadValid)
            {
                _cutsceneHeadAnchor.y = VRSystem.HeadPosition.y; // a recentre in a vent: back to the vent's height
                _confinedPending = false;
            }
            if (_userRecenter && VRSystem.HeadValid)
            {
                // Back where the game's camera is (the seat of a vehicle), facing its way.
                _userRecenter = false;
                _needsRecenter = false;
                _cutsceneHeadAnchor = VRSystem.HeadPosition;
                _cutscenePos = _camContainer.position;
                _cutsceneYaw = yaw;
                _originYaw += Mathf.DeltaAngle(Head.eulerAngles.y, yaw);
            }
            if (NoTurnAtAll) _cutsceneYaw = yaw; // kept up with, so nothing swings round once it ends
            float step = (_noTurn && vehicle == null) || _ridden != null || NoTurnAtAll ? 0f : Mathf.DeltaAngle(_cutsceneYaw, yaw) * (1f - Mathf.Exp(-CutsceneTurnRate * dt));
            _cutsceneYaw += step;
            _originYaw += step;
            if (!paused)
            {
                float turn = ReadTurn();
                if (turn != 0f)
                {
                    // Turned about where you stand, not about the middle of your play space.
                    var off = VRSystem.HeadPosition - _cutsceneHeadAnchor;
                    off.y = 0f;
                    var turned = Quaternion.Euler(0f, -turn, 0f) * off;
                    _cutsceneHeadAnchor += off - turned;
                    _originYaw += turn;
                    _ownTurn = true;
                }
            }

            // On the boat the view stays where your body is on it, whatever the game's camera does.
            var target = _ridden != null ? ((Component)_player).transform.TransformPoint(_camContainerRestLocal) : _camContainer.position;
            float snap = 3f * ws;
            _cutscenePos = (target - _cutscenePos).sqrMagnitude > snap * snap
                ? target
                : Vector3.Lerp(_cutscenePos, target, 1f - Mathf.Exp(-CutsceneFollowRate * dt));

            var rotation = Quaternion.Euler(0f, _originYaw, 0f);
            Origin.SetPositionAndRotation(_cutscenePos - rotation * (_cutsceneHeadAnchor * ws), rotation);
            if (dt > 1e-4f && !_ownTurn)
            {
                // Carried or turned by the cutscene (not by your own turning or walking).
                float speed = (Origin.position - _lastCutOrigin).magnitude / dt / ws;
                float yawRate = Mathf.Abs(Mathf.DeltaAngle(_lastCutYaw, _originYaw)) / dt;
                _cutsceneMoving = speed > 0.25f || yawRate > 8f;
            }
            _lastCutOrigin = Origin.position;
            _lastCutYaw = _originYaw;
            _ownTurn = false;
            ApplyRaise(dt);

            // Some locked moments still let you move, such as crawling through a vent; and when only the camera has been
            // handed elsewhere (after a ride) and the player is free, walking works as ever.
            var stick = paused ? Vector2.zero : VRInput.Move;
            bool moveLocked = false;
            try { moveLocked = _player.isMoveLocked; } catch { }
            StickMoving = (locked || !moveLocked) && stick.sqrMagnitude >= 0.01f;
            StickWorld = Vector3.zero;
            GameMoveX = GameMoveY = 0f;
            if (!StickMoving) return;
            var fwd = Head.forward; fwd.y = 0f;
            if (fwd.sqrMagnitude < 1e-4f) return;
            fwd.Normalize();
            var world = fwd * stick.y + new Vector3(fwd.z, 0f, -fwd.x) * stick.x;
            var local = ((Component)_player).transform.InverseTransformDirection(world);
            GameMoveX = Mathf.Clamp(local.x, -1f, 1f);
            GameMoveY = Mathf.Clamp(local.z, -1f, 1f);
            if (OnBoat) BoatWalk(world); // locked or not, he walks
        }

        /// <summary>
        /// On the boat the mod walks Henry itself, in whatever direction the stick says: the game turns him back to face
        /// the bow every frame of the ride and ignores the stick while he is locked, so its own walking went nowhere.
        /// </summary>
        private static void BoatWalk(Vector3 world)
        {
            GameMoveX = GameMoveY = 0f;
            if (_cc == null || !_cc.enabled) return;
            float speed = 0f;
            try { speed = _player.m_MoveSpeed; } catch { }
            if (speed <= 0f || speed > 20f) speed = 3f;
            try { _cc.Move(Vector3.ClampMagnitude(world, 1f) * speed * Time.unscaledDeltaTime + Vector3.down * (0.04f * WorldScale)); } catch { return; }
            if (!_inCutscene) PlaceOrigin(((Component)_player).transform); // the view comes along, as when the game walks him
        }

        internal static string DebugMoveState() =>
            $"cutscene={_inCutscene} stick={StickMoving} game move=({GameMoveX:F2},{GameMoveY:F2}) cc on={(_cc != null && _cc.enabled)} cam parent {(_camContainer != null && _camContainer.parent != null ? _camContainer.parent.name : "-")} rest parent {(_camContainerRestParent != null ? _camContainerRestParent.name : "-")} hold={_holdView} confined={_confined} shift={_originShift} origin={(Origin != null ? Origin.position : Vector3.zero)} yaw={_originYaw:F0} carryValid={_riddenOriginValid} recenter={_needsRecenter}";
        internal static void DebugStepOrigin() => UpdateOrigin(); // tests: the rig's movement, without a headset

        /// <summary>Whether the player is aboard chapter 5's boat this frame.</summary>
        public static bool OnBoat { get; private set; }
        private static bool _faceBow;

        internal static Vector3 DebugCarried, DebugRoomMoved;

        /// <summary>Hands the view back to the player from exactly where the cutscene left it.</summary>
        private static void LeaveCutscene(Transform pt)
        {
            _inCutscene = false;
            _noTurn = false;
            if (!_noTurnKeep) _noTurnStrict = false;
            _lastBodyYaw = pt.eulerAngles.y;
            var held = Origin.position;
            _originShift = Vector3.zero;
            PlaceOrigin(pt);
            if (_needsRecenter) return; // just loaded in: the normal recentre puts you on the spawn point

            var offset = held - Origin.position;
            offset.y = 0f;
            _originShift = offset;
            PlaceOrigin(pt);

            // Never leave the view stranded away from the body, where it could end up inside a wall.
            var stray = pt.position - Head.position;
            stray.y = 0f;
            if (stray.sqrMagnitude > WorldScale * WorldScale) { _originShift += stray; PlaceOrigin(pt); }
        }

        private static void PlaceOrigin(Transform pt)
        {
            Vector3 feet = pt.position;
            if (_cc != null)
            {
                var c = pt.TransformPoint(_cc.center);
                feet = c - Vector3.up * (_cc.height * 0.5f * pt.lossyScale.y);
            }

            // Follow scripted camera motion (cutscenes, crawling in vents) by applying the camera
            // container's deviation from its rest position.
            Vector3 scripted = Vector3.zero;
            if (_camContainer != null)
                scripted = _camContainer.position - pt.TransformPoint(_camContainerRestLocal);

            Origin.SetPositionAndRotation(feet + scripted + _originShift + Vector3.up * (_confined ? _confinedLift : VRCrouch.Offset), Quaternion.Euler(0, _originYaw, 0));
        }

        /// <summary>Both eyes see the same set of objects and shadow casters, so a shadow can never exist in only one.</summary>
        private static Matrix4x4 SharedCullingMatrix(Vector3 head, Quaternion rot, float ws, float near, float far)
        {
            var a = VRSystem.LeftProjection;
            var b = VRSystem.RightProjection;
            float left = Mathf.Min((a.m02 - 1f) / a.m00, (b.m02 - 1f) / b.m00) * CullMargin;
            float right = Mathf.Max((a.m02 + 1f) / a.m00, (b.m02 + 1f) / b.m00) * CullMargin;
            float bottom = Mathf.Min((a.m12 - 1f) / a.m11, (b.m12 - 1f) / b.m11) * CullMargin;
            float top = Mathf.Max((a.m12 + 1f) / a.m11, (b.m12 + 1f) / b.m11) * CullMargin;

            // Stepped back just far enough for this one view to contain both eyes.
            float halfIpd = (VRSystem.RightEyeOffset - VRSystem.LeftEyeOffset).magnitude * 0.5f * ws;
            var position = head - rot * Vector3.forward * (halfIpd / Mathf.Max(0.1f, Mathf.Min(-left, right)));

            var projection = new Matrix4x4();
            projection.m00 = 2f / (right - left); projection.m02 = (right + left) / (right - left);
            projection.m11 = 2f / (top - bottom); projection.m12 = (top + bottom) / (top - bottom);
            projection.m22 = -(far + near) / (far - near); projection.m23 = -(2f * far * near) / (far - near);
            projection.m32 = -1f;
            var view = Matrix4x4.Scale(new Vector3(1f, 1f, -1f)) * Matrix4x4.TRS(position, rot, Vector3.one).inverse;
            return projection * view;
        }

        private const float CullMargin = 1.05f;

        // Occlusion culling (the game's baked "what can be seen from here") is only right where the game's camera can
        // be. A head leaning into a wall, out past the body, or a shared culling point that has slipped behind a wall,
        // made whole parts of the world vanish as you looked about. For those frames it is switched off; everywhere
        // else it stays on (it saves a lot of drawing).
        private static Camera _occlusionCam;
        private static bool _occlusionWanted;
        private const float HeadInWallMetres = 0.08f;
        private const float LeanOutMetres = 0.35f;

        private static void KeepOcclusionHonest(Camera cam, Vector3 head, Quaternion rot, float ws)
        {
            if (cam != _occlusionCam) { _occlusionCam = cam; _occlusionWanted = cam.useOcclusionCulling; }
            if (!_occlusionWanted) return;
            bool safe = true;
            try
            {
                if (Physics.CheckSphere(head, HeadInWallMetres * ws, VRHandPhysics.WorldMask, QueryTriggerInteraction.Ignore)) safe = false;
                else
                {
                    var a = VRSystem.LeftProjection; var b = VRSystem.RightProjection;
                    float left = Mathf.Min((a.m02 - 1f) / a.m00, (b.m02 - 1f) / b.m00) * CullMargin;
                    float right = Mathf.Max((a.m02 + 1f) / a.m00, (b.m02 + 1f) / b.m00) * CullMargin;
                    float halfIpd = (VRSystem.RightEyeOffset - VRSystem.LeftEyeOffset).magnitude * 0.5f * ws;
                    var back = head - rot * Vector3.forward * (halfIpd / Mathf.Max(0.1f, Mathf.Min(-left, right)));
                    if (Physics.Linecast(head, back, VRHandPhysics.WorldMask, QueryTriggerInteraction.Ignore)) safe = false;
                }
                if (safe && _player != null)
                {
                    var body = ((Component)_player).transform.position;
                    var lean = head - body; lean.y = 0f;
                    float allowed = (_cc != null ? _cc.radius * ((Component)_player).transform.lossyScale.x : 0f) + LeanOutMetres * ws;
                    if (lean.sqrMagnitude > allowed * allowed) safe = false;
                }
            }
            catch { safe = true; }
            if (cam.useOcclusionCulling != safe) cam.useOcclusionCulling = safe;
        }

        private static bool _decalsFailed;
        internal static bool DecalSystemInEyes = false;

        /// <summary>
        /// Marks such as the axe's cut in a wall are drawn by the game's decal system, which ignores switched-off
        /// cameras. The game camera is switched on just while each view is drawn by hand, and off again before Unity
        /// would draw it on its own, so it is never drawn twice.
        /// </summary>
        internal static void PrepareDecals(Camera cam)
        {
            // Switched off: preparing a camera makes the decal system add a whole extra depth pass of the scene to it,
            // which cost far more than the marks were worth. Axe marks are drawn by VRHitMarks instead.
            if (!DecalSystemInEyes) return;
            if (cam == _fallbackCam || Mode != RigMode.Game) return;
            cam.enabled = true;
            if (_decalsFailed) return;
            try
            {
                var system = DynamicDecals.system;
                if (system == null) return;
                system.CullProjections(cam);
                system.RenderProjections(cam);
            }
            catch (Exception e)
            {
                _decalsFailed = true;
                ModLog.Warning($"[VR] Decals unavailable: {e.Message}");
            }
        }

        /// <summary>The game finishes its picture on a second camera. It draws nothing here, only its screen effects.</summary>
        private static void RenderColorStage(RenderTexture eye, Matrix4x4 projection)
        {
            if (_colorCam == null) return;
            try
            {
                int mask = _colorCam.cullingMask;
                _colorCam.cullingMask = 0;
                _colorCam.projectionMatrix = projection;
                _colorCam.targetTexture = eye;
                _colorCam.Render();
                _colorCam.targetTexture = null;
                _colorCam.cullingMask = mask;
            }
            catch { _colorCam = null; }
        }

        /// <summary>Puts the camera at one eye, with that eye's lens, drawing into that eye's picture.</summary>
        private static void AimEye(Camera cam, Transform ct, Vector3 head, Quaternion headRot, float ws,
            Vector3 eyeOffset, Quaternion eyeRot, Matrix4x4 projection, Matrix4x4 culling, RenderTexture eye)
        {
            ct.SetPositionAndRotation(head + headRot * (eyeOffset * ws), headRot * eyeRot);
            cam.projectionMatrix = projection;
            cam.cullingMatrix = culling;
            cam.targetTexture = eye;
        }

        private static void RenderEyes()
        {
            var cam = _sourceCam;
            if (cam == null) { _sourceCam = cam = _fallbackCam; }

            Transform ct;
            try { ct = cam.transform; }
            catch { _sourceCam = cam = _fallbackCam; ct = cam.transform; }

            if (_leftEye == null || _rightEye == null)
            {
                // Destroyed by something else: build new ones rather than failing every frame.
                ModLog.Warning("[VR] Eye images were destroyed; rebuilding them.");
                _leftEye = _rightEye = null;
                CreateEyeTextures();
                VRUI.RebindMirror();
            }
            else if (!_leftEye.IsCreated() || !_rightEye.IsCreated())
            {
                // Lost (device reset etc.): recreate before the submit stub references a dead native texture.
                _leftEye.Create(); _rightEye.Create();
                VRSystem.SetEyeTextures(_leftEye, _rightEye);
            }

            var hp = Head.position; var hr = Head.rotation;
            float ws = WorldScale;
            VRSystem.EnsureProjection(cam.nearClipPlane, cam.farClipPlane);

            var sharedCulling = SharedCullingMatrix(hp, hr, ws, cam.nearClipPlane, cam.farClipPlane);
            KeepOcclusionHonest(cam, hp, hr, ws);

            AimEye(cam, ct, hp, hr, ws, VRSystem.LeftEyeOffset, VRSystem.LeftEyeRotation, VRSystem.LeftProjection, sharedCulling, _leftEye);
            VRCredits.BeforeEyes(cam); // the credits: only their screen is seen
            bool film = VREnding.FilmVoid; // the ending film: its screen alone, in the dark
            bool ending = VREnding.Portal && !VREnding.Through && !film; // the ending: chapter 1 through the apartment's front door, drawn first
            int endMask = cam.cullingMask; var endClear = cam.clearFlags; var endBack = cam.backgroundColor;
            if (film) { cam.cullingMask = 1 << VREnding.FilmLayer; cam.clearFlags = CameraClearFlags.SolidColor; cam.backgroundColor = Color.black; }
            if (ending) { cam.cullingMask &= ~(1 << VREnding.Layer); cam.clearFlags = CameraClearFlags.Depth; }
            if (ending) VREnding.RenderEye(cam, _leftEye, ct.position, ct.rotation, VRSystem.LeftProjection);
            PrepareDecals(cam);
            Trace.Step("decals ready");
            Trace.Step("render left");
            cam.Render();
            Trace.Step("colour left");
            RenderColorStage(_leftEye, VRSystem.LeftProjection);

            AimEye(cam, ct, hp, hr, ws, VRSystem.RightEyeOffset, VRSystem.RightEyeRotation, VRSystem.RightProjection, sharedCulling, _rightEye);
            if (ending) VREnding.RenderEye(cam, _rightEye, ct.position, ct.rotation, VRSystem.RightProjection);
            Trace.Step("render right");
            cam.Render();
            Trace.Step("colour right");
            RenderColorStage(_rightEye, VRSystem.RightProjection);
            if (ending || film) { cam.cullingMask = endMask; cam.clearFlags = endClear; cam.backgroundColor = endBack; }
            VRCredits.AfterEyes(cam);
            Trace.Step("rig: after eyes");

            // Leave the game camera at the head pose so gameplay code (AI vision, audio, LOD) sees the head.
            ct.SetPositionAndRotation(hp, hr);
            if (cam != _fallbackCam) cam.enabled = false; // Unity must never draw it on its own as well
        }
    }
}
