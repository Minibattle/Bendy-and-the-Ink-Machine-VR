using System;
using System.Collections;
using System.Collections.Generic;
using UnityEngine;
using UnityEngine.SceneManagement;

namespace BendyVR.VR
{
    /// <summary>
    /// The very end of the game, in Joey's apartment. On a monitor the front door opens onto a giant flat video of the
    /// first room of chapter 1. In the headset the real room is there instead: chapter 1 is loaded alongside the
    /// apartment with its scripts asleep (as the menu's backdrop is), and each eye first draws it from where you would
    /// stand if the apartment's front door were chapter 1's entrance door, then draws the apartment over it from where
    /// you really are. The apartment has no wall in its open doorway, so the room shows through it, in depth. Once
    /// you are through the door the apartment is no longer drawn: you stand in chapter 1, its entrance door behind you.
    /// Neither place can be moved to meet the other (most of both is static-batched), so the meeting is in the drawing.
    /// The ending film then plays on a big screen in a black void.
    /// </summary>
    internal static class VREnding
    {
        /// <summary>Chapter 1's things while it shows through the door: a layer the game leaves unnamed and unused.</summary>
        public static int Layer { get; private set; } = 27;
        private const string Ch1 = "CH1";

        private static Scene _ch1;
        private static bool _loading, _ready;
        private static Camera _cam;
        private static JoeyApartmentController _joey;

        // The meeting of the two doors: a point of the apartment maps to chapter 1 as Ch1Door + Turn * (p - AptDoor).
        private static Vector3 _aptDoor, _ch1Door, _aptOut;
        private static Quaternion _turn = Quaternion.identity;
        private static readonly List<Renderer> HiddenUntilThrough = new List<Renderer>(); // chapter 1's entrance door
        private static readonly List<Renderer> Apartment = new List<Renderer>();
        private static readonly List<Renderer> Shown = new List<Renderer>(); // chapter 1's, switched on only for the finale
        private static readonly List<(Light light, int mask)> Ch1Lights = new List<(Light, int)>(); // their own masks, back once you are there
        private static readonly List<Light> AptLightsOff = new List<Light>();
        private static bool _through;

        /// <summary>The doorway shows chapter 1 (from the finale's start until the ending is over).</summary>
        public static bool Portal { get; private set; }
        public static bool Through => _through;

        /// <summary>The scene is the ending's sleeping chapter 1: the mod's own scene setup (props, cards...) leaves it alone.</summary>
        public static bool IsEndingScene(Scene scene) => _loading && scene.name == Ch1;

        /// <summary>The scene is the chapter 1 the ending loaded (behind the apartment's door), not one the game loaded.</summary>
        public static bool IsOwnChapter1(Scene scene) => scene.name == Ch1 && _ch1.handle != 0 && scene.handle == _ch1.handle;

        public static void OnApartmentLoaded(JoeyApartmentController joey)
        {
            _joey = joey;
            try { MakeShelfSolid(((Component)joey).gameObject.scene); } catch { }
            if (DebugSkip) return;
            if (_loading || (_ready && _ch1.IsValid() && _ch1.isLoaded)) return;
            ModRunner.Start(Load());
        }

        private static IEnumerator Load()
        {
            _loading = true;
            AsyncOperation op = null;
            Remember();
            // Chapter 1's game scripts stay asleep for as long as it lies behind the door, also the ones that only wake
            // later (switched on afterwards): awake, it took over as the game's chapter (its objectives, its start point).
            MenuStage.SetSuppress(true, Ch1);
            _suppressing = true;
            try { op = SceneManager.LoadSceneAsync(Ch1, LoadSceneMode.Additive); }
            catch (Exception e) { ModLog.Warning($"[VR] Ending: could not load chapter 1: {e.Message}"); }
            if (op != null) while (!op.isDone) yield return null;
            _loading = false;
            if (op == null) { Unsuppress(); yield break; }
            _ch1 = SceneManager.GetSceneByName(Ch1);
            try { Prepare(); _ready = true; }
            catch (Exception e) { ModLog.Warning($"[VR] Ending: {e}"); }
            Restore("as it loaded");
        }

        private static bool _suppressing;
        private static void Unsuppress()
        {
            if (!_suppressing) return;
            _suppressing = false;
            if (MenuStage.SuppressedScene == Ch1) MenuStage.SetSuppress(false);
        }

        // The game's chapter and objective while in the apartment: chapter 1 never takes them over.
        private static ChapterController _chapterBefore;
        private static ObjectiveDataVO _objectiveBefore;
        private static float _nextGuard;

        private static void Remember()
        {
            try { var gm = GameManager.Instance; _chapterBefore = gm?.CurrentChapter; _objectiveBefore = gm?.m_CurrentObjective; } catch { }
        }

        private static void Restore(string when)
        {
            try
            {
                var gm = GameManager.Instance;
                if (gm == null) return;
                bool changed = false;
                var cc = gm.CurrentChapter;
                if (cc != null && ((Component)cc).gameObject.scene.handle == _ch1.handle) { gm.CurrentChapter = _chapterBefore; changed = true; }
                var o = gm.m_CurrentObjective;
                if (!Same(o, _objectiveBefore)) { gm.m_CurrentObjective = _objectiveBefore; changed = true; }
                if (changed) ModLog.Warning($"[VR] Ending: chapter 1 had taken over the game's chapter or objective ({when}); put back.");
            }
            catch { }
        }

        private static bool Same(ObjectiveDataVO a, ObjectiveDataVO b) => a == null ? b == null : b != null && a.Pointer == b.Pointer;

        /// <summary>A layer with no name that nothing in the loaded scenes uses.</summary>
        private static int FreeLayer()
        {
            var used = new HashSet<int>();
            foreach (var t in Resources.FindObjectsOfTypeAll<Transform>()) try { if (t.gameObject.scene.IsValid() && t.gameObject.scene.name != Ch1) used.Add(t.gameObject.layer); } catch { }
            for (int i = 29; i >= 8; i--) if (string.IsNullOrEmpty(LayerMask.LayerToName(i)) && !used.Contains(i) && i != VRRegularInteractables.Layer && i != VRUI.UiLayer) return i; // never one the mod itself uses
            return 27;
        }

        /// <summary>Chapter 1 asleep, unseen by the apartment's eyes and lights, and nothing of it to bump into.</summary>
        private static void Prepare()
        {
            Transform start = null, entrance = null;
            ProjectorController projector = null;
            foreach (var root in _ch1.GetRootGameObjects())
            {
                if (start == null) { var cc = root.GetComponentInChildren<ChapterController>(true); if (cc != null) start = cc.m_ChapterStartPoint; }
                if (projector == null) projector = root.GetComponentInChildren<ProjectorController>(true);
                foreach (var d in root.GetComponentsInChildren<BaseDoorController>(true))
                    if (((Component)d).name == "CH1_EntranceDoor") entrance = ((Component)d).transform;
            }
            var front = GameObject.Find("Final_Door");
            if (start == null || entrance == null || front == null || _joey == null) { ModLog.Warning("[VR] Ending: a door or chapter 1's start not found."); return; }

            Layer = FreeLayer();
            Ch1Lights.Clear();
            foreach (var root in _ch1.GetRootGameObjects())
                foreach (var t in root.GetComponentsInChildren<Transform>(true)) t.gameObject.layer = Layer;
            try { projector?.SetEnableGameObjectsActive(true); } catch { }
            Physics.SyncTransforms();
            int ch1Mask = 1 << Layer, aptMask = ~(1 << Layer) & ~(1 << 2);

            // Chapter 1's door: the wall it is set in (a thin slab), facing into the room; its floor under it.
            var wall = entrance.Find("Wall_Door");
            var wb = wall != null && wall.GetComponent<Renderer>() != null ? wall.GetComponent<Renderer>().bounds : new Bounds(entrance.position, Vector3.one);
            var into = start.position - wb.center; into.y = 0f;
            into = wb.size.x < wb.size.z ? new Vector3(Mathf.Sign(into.x), 0f, 0f) : new Vector3(0f, 0f, Mathf.Sign(into.z));
            _ch1Door = new Vector3(wb.center.x, wb.center.y, wb.center.z);
            if (Physics.Raycast(_ch1Door + into * 2f + Vector3.up * 3f, Vector3.down, out var ch1Floor, 20f, ch1Mask, QueryTriggerInteraction.Ignore)) _ch1Door.y = ch1Floor.point.y;
            else _ch1Door.y = wb.min.y;
            foreach (var r in entrance.GetComponentsInChildren<MeshRenderer>(true)) if (r.name != "Wall_Door") HiddenUntilThrough.Add(r);

            // The apartment's front door: a thin slab too, facing out (the way the finale goes through it).
            var fb = front.GetComponent<Renderer>().bounds;
            var outward = _joey.m_FinalLocationEnter.position - fb.center; outward.y = 0f;
            _aptOut = fb.size.x < fb.size.z ? new Vector3(Mathf.Sign(outward.x), 0f, 0f) : new Vector3(0f, 0f, Mathf.Sign(outward.z));
            _aptDoor = fb.center;
            if (Physics.Raycast(_aptDoor - _aptOut * 2f + Vector3.up * 1f, Vector3.down, out var aptFloor, 20f, aptMask, QueryTriggerInteraction.Ignore)) _aptDoor.y = aptFloor.point.y;
            else _aptDoor.y = fb.min.y;
            _turn = Quaternion.FromToRotation(_aptOut, into);

            foreach (var root in _ch1.GetRootGameObjects())
            {
                foreach (var c in root.GetComponentsInChildren<Camera>(true)) c.enabled = false;
                foreach (var a in root.GetComponentsInChildren<AudioListener>(true)) a.enabled = false;
                foreach (var a in root.GetComponentsInChildren<AudioSource>(true)) { a.Stop(); a.enabled = false; }
                foreach (var e in root.GetComponentsInChildren<UnityEngine.EventSystems.EventSystem>(true)) e.enabled = false;
                foreach (var cv in root.GetComponentsInChildren<Canvas>(true)) cv.enabled = false;
                foreach (var col in root.GetComponentsInChildren<Collider>(true)) col.enabled = false;
                foreach (var l in root.GetComponentsInChildren<Light>(true)) { Ch1Lights.Add((l, l.cullingMask)); l.cullingMask = 1 << Layer; }
                // Only its looks are wanted: no script of it runs at all (one awake set chapter 1's objectives).
                foreach (var mb in root.GetComponentsInChildren<MonoBehaviour>(true)) try { if (mb.enabled) mb.enabled = false; } catch { }
            }

            // Chapter 1 on the apartment's side of the doorway would stand inside the apartment: never drawn.
            int hidden = 0;
            foreach (var root in _ch1.GetRootGameObjects())
                foreach (var r in root.GetComponentsInChildren<Renderer>(true))
                {
                    var b = r.bounds;
                    float near = Vector3.Dot(b.center - _ch1Door, -into) - Mathf.Abs(b.extents.x * into.x) - Mathf.Abs(b.extents.z * into.z);
                    if (near > 0.1f) { r.enabled = false; hidden++; }
                }
            foreach (var r in HiddenUntilThrough) r.enabled = false;
            // Chapter 1 stands in the same space as the apartment: until the finale none of it is drawn at all (drawn,
            // it filled the apartment with its unlit walls: the player stood in the dark).
            Shown.Clear();
            foreach (var root in _ch1.GetRootGameObjects())
                foreach (var r in root.GetComponentsInChildren<Renderer>(true))
                    if (r.enabled) { Shown.Add(r); r.enabled = false; }

            Apartment.Clear();
            foreach (var root in front.scene.GetRootGameObjects())
            {
                foreach (var r in root.GetComponentsInChildren<Renderer>(true)) Apartment.Add(r);
                foreach (var l in root.GetComponentsInChildren<Light>(true)) l.cullingMask &= ~(1 << Layer);
            }
            ReadChapter1Lighting();
            ModLog.Msg($"[VR] Ending: chapter 1 is ready behind the apartment's front door (layer {Layer}; {hidden} of its parts outside its entrance left out; its ambient {_ch1Lighting.Light}, fog {_ch1Lighting.Fog}).");
        }

        /// <summary>The finale begins: the doorway shows chapter 1, and the game's flat video is put out.</summary>
        public static void BeginFinale()
        {
            if (!_ready) { ModLog.Warning("[VR] Ending: chapter 1 is not ready; the game's own video plays."); return; }
            Portal = true;
            _through = false;
            foreach (var r in Shown) try { if (r != null) r.enabled = true; } catch { }
            // The door opens on chapter 1: its own image effects from now on, not only once you are through (until then
            // it looked wrong through the doorway, then suddenly right).
            UseChapter1Effects();
            UseChapter1Reach();
            ModLog.Msg("[VR] Ending: through the front door lies chapter 1's first room.");
        }

        /// <summary>The ending is over (the post-credits apartment, or anything else loads): all as it was.</summary>
        public static void End()
        {
            _guarding = false;
            EndFilm();
            RestoreApartmentEffects();
            RestoreApartmentReach();
            if (!_loading) Unsuppress();
            if (!Portal && !_ready && !_loading) return;
            Portal = false;
            // Only once through was anything of the apartment switched off (and then only what was drawn).
            if (_through) foreach (var r in Apartment) try { if (r != null) r.enabled = true; } catch { }
            _through = false;
            foreach (var l in AptLightsOff) try { if (l != null) l.enabled = true; } catch { }
            AptLightsOff.Clear();
            Ch1Lights.Clear();
            Apartment.Clear();
            HiddenUntilThrough.Clear();
            Shown.Clear();
            EndFilm();
            if (_ch1.IsValid() && _ch1.isLoaded) { try { SceneManager.UnloadSceneAsync(_ch1); } catch { } }
            _ready = false;
        }

        public static void OnSceneUnloaded(string name)
        {
            if (name == "Apartment") End();
        }

        /// <summary>Per frame while the doorway shows chapter 1: the game's video kept out of sight, and whether you are through.</summary>
        public static void Update()
        {
            Guard();
            if (_ready && !Portal && Time.unscaledTime >= _nextGuard) { _nextGuard = Time.unscaledTime + 1f; Restore("later"); }
            if (!Portal) return;
            try { if (_joey != null && _joey.m_QuadTexture != null) { var r = _joey.m_QuadTexture.GetComponent<Renderer>(); if (r != null && r.enabled) r.enabled = false; } } catch { }
            if (_through || VRRig.Head == null) return;
            if (Vector3.Dot(VRRig.Head.position - _aptDoor, _aptOut) < 0.4f * VRRig.WorldScale) return;
            _through = true;
            // Only what is drawn now is switched off, and only that comes back. Switching every renderer back on made
            // the ones that were off on purpose (props the mod draws its own copy of, the game's hidden alternatives)
            // draw in the same place as the visible ones: they flickered when you came back to the apartment.
            var drawn = new List<Renderer>();
            foreach (var r in Apartment) try { if (r != null && r.enabled) { r.enabled = false; drawn.Add(r); } } catch { }
            Apartment.Clear();
            Apartment.AddRange(drawn);
            foreach (var r in HiddenUntilThrough) try { if (r != null) r.enabled = true; } catch { }
            try { SceneManager.SetActiveScene(_ch1); } catch { } // its light and fog
            // What the game makes from here on (the ending film) is made in chapter 1, the active scene: its scripts
            // must run. Chapter 1's own were switched off one by one when it loaded, and stay off.
            Unsuppress();
            // You (hands and all) are in chapter 1 now: its lights light everything again, the apartment's none.
            foreach (var (l, mask) in Ch1Lights) try { if (l != null) l.cullingMask = mask; } catch { }
            AptLightsOff.Clear();
            try
            {
                foreach (var root in ((Component)_joey).gameObject.scene.GetRootGameObjects())
                    foreach (var l in root.GetComponentsInChildren<Light>()) if (l.enabled) { l.enabled = false; AptLightsOff.Add(l); }
            }
            catch { }
            UseChapter1Effects();
            ModLog.Msg("[VR] Ending: through the door; the apartment is gone.");
        }

        // The game's picture is finished by an image-effect profile on each camera, and it is the apartment's camera
        // that still draws you through the door. Its profile (its colour grading, grain, bloom) made chapter 1 look
        // wrong: once through, the cameras use chapter 1's own camera's profile, and get their own back at the end.
        private static readonly List<(UnityEngine.PostProcessing.PostProcessingBehaviour pp, UnityEngine.PostProcessing.PostProcessingProfile profile)> SwappedEffects =
            new List<(UnityEngine.PostProcessing.PostProcessingBehaviour, UnityEngine.PostProcessing.PostProcessingProfile)>();

        private static void UseChapter1Effects()
        {
            try
            {
                var theirs = new Dictionary<string, UnityEngine.PostProcessing.PostProcessingProfile>();
                UnityEngine.PostProcessing.PostProcessingProfile any = null;
                foreach (var root in _ch1.GetRootGameObjects())
                    foreach (var pp in root.GetComponentsInChildren<UnityEngine.PostProcessing.PostProcessingBehaviour>(true))
                    {
                        if (pp.profile == null) continue;
                        theirs[pp.name] = pp.profile;
                        any ??= pp.profile;
                    }
                // The game camera comes with the player in each chapter, so chapter 1 usually has none lying asleep: its
                // profiles are found by name instead. The apartment's are chapter 1's with "Apartment" on the end
                // (PostProcessing_DepthFXApartment is chapter 1's PostProcessing_DepthFX).
                var byName = new Dictionary<string, UnityEngine.PostProcessing.PostProcessingProfile>();
                foreach (var prof in Resources.FindObjectsOfTypeAll<UnityEngine.PostProcessing.PostProcessingProfile>())
                    if (prof != null && !byName.ContainsKey(prof.name)) byName[prof.name] = prof;
                var gc = GameManager.Instance.GameCamera;
                foreach (var cam in new[] { gc.Camera, gc.WeaponCamera })
                {
                    if (cam == null) continue;
                    var pp = cam.GetComponent<UnityEngine.PostProcessing.PostProcessingBehaviour>();
                    if (pp == null || pp.profile == null) continue;
                    if (SwappedEffects.Exists(s => s.pp.Pointer == pp.Pointer)) continue; // done when the door opened
                    string mine = pp.profile.name;
                    UnityEngine.PostProcessing.PostProcessingProfile want = null;
                    if (theirs.TryGetValue(pp.name, out var p)) want = p;
                    else if (mine.EndsWith("Apartment") && byName.TryGetValue(mine.Substring(0, mine.Length - "Apartment".Length), out var named)) want = named;
                    else if (mine == "PostProcessing_ColorFXApartment") want = Chapter1ColourFrom(pp.profile);
                    else want = any;
                    if (want == null) { ModLog.Msg($"[VR] Ending: no chapter 1 counterpart for {cam.name}'s {mine}; kept."); continue; }
                    if (pp.profile.Pointer == want.Pointer) continue;
                    SwappedEffects.Add((pp, pp.profile));
                    pp.profile = want;
                    ModLog.Msg($"[VR] Ending: {cam.name} now finishes its picture as chapter 1's camera does ({want.name}).");
                }
                VRPostEffects.Apply(); // the VR settings, on chapter 1's profile too
            }
            catch (Exception e) { ModLog.Warning($"[VR] Ending: chapter 1's image effects: {e.Message}"); }
        }

        private static UnityEngine.PostProcessing.PostProcessingProfile _ch1Colour;

        /// <summary>
        /// Chapter 1's colour profile (PostProcessing_ColorFX) comes with its player and is not loaded at the end of the
        /// game. Measured side by side, the apartment's differs from it in two settings only: a warmer colour temperature
        /// (20, chapter 1's 0) and stronger bloom (0.08, chapter 1's 0.05). A copy with chapter 1's values stands in.
        /// </summary>
        private static UnityEngine.PostProcessing.PostProcessingProfile Chapter1ColourFrom(UnityEngine.PostProcessing.PostProcessingProfile apartment)
        {
            if (_ch1Colour != null) return _ch1Colour;
            var copy = UnityEngine.Object.Instantiate(apartment);
            copy.name = "PostProcessing_ColorFX (BendyVR copy)";
            copy.hideFlags = HideFlags.DontUnloadUnusedAsset;
            var g = copy.colorGrading.settings;
            var basic = g.basic;
            basic.temperature = 0f;
            g.basic = basic;
            copy.colorGrading.settings = g;
            var b = copy.bloom.settings;
            var bloom = b.bloom;
            bloom.intensity = 0.05f;
            b.bloom = bloom;
            copy.bloom.settings = b;
            _ch1Colour = copy;
            ModLog.Msg($"[VR] Ending: chapter 1's colour made from the apartment's (temperature {copy.colorGrading.settings.basic.temperature:F0}, bloom {copy.bloom.settings.bloom.intensity:F2}).");
            return copy;
        }

        private static void RestoreApartmentEffects()
        {
            foreach (var (pp, profile) in SwappedEffects) try { if (pp != null) pp.profile = profile; } catch { }
            SwappedEffects.Clear();
        }

        // ------------------------------------------------------------------ the apartment's furniture and Joey

        /// <summary>
        /// The wall shelf is drawn only: nothing put on it or thrown at it stayed there. Its top board is made solid
        /// (the brackets under it are left out; they are thin).
        /// </summary>
        private static void MakeShelfSolid(Scene apt)
        {
            try
            {
                foreach (var root in apt.GetRootGameObjects())
                    foreach (var r in root.GetComponentsInChildren<MeshRenderer>(true))
                    {
                        if (r.name != "Wall_Shelf" || r.GetComponentInChildren<Collider>() != null) continue;
                        var b = r.bounds;
                        const float board = 0.12f;
                        var go = new GameObject("BendyVR_ShelfTop");
                        SceneManager.MoveGameObjectToScene(go, apt);
                        go.transform.position = new Vector3(b.center.x, b.max.y - board * 0.5f, b.center.z);
                        go.AddComponent<BoxCollider>().size = new Vector3(b.size.x, board, b.size.z);
                        ModLog.Msg($"[VR] Apartment: the wall shelf is solid ({b.size.x:F1} by {b.size.z:F1}, top at {b.max.y:F2}).");
                    }
            }
            catch (Exception e) { ModLog.Warning($"[VR] Apartment shelf: {e.Message}"); }
        }

        /// <summary>
        /// After the credits the game puts you back in the apartment with the camera where Joey is: in a headset you
        /// stood inside his body. All of Joey is left undrawn for it.
        /// </summary>
        public static void HideJoey(JoeyApartmentController joey)
        {
            try
            {
                var anim = joey?.m_JoeyAnimation;
                if (anim == null) return;
                var t = ((Component)anim).transform;
                var whole = t.parent != null && t.parent.name == "JoeyDrew" ? t.parent : t;
                int n = 0;
                foreach (var r in whole.GetComponentsInChildren<Renderer>(true)) { r.forceRenderingOff = true; n++; }
                ModLog.Msg($"[VR] After the credits: Joey is not drawn ({n} parts).");
            }
            catch (Exception e) { ModLog.Warning($"[VR] Hiding Joey: {e.Message}"); }
        }

        // ------------------------------------------------------------------ the apartment's guard
        // Reported: arriving from chapter 5's real ending, the apartment was a black void around your hands (not seen in
        // tests). Its first half minute is logged, and if the view or Henry is ever outside the apartment before the
        // finale, Henry is put back where he last stood in it and the view recentred on him.
        private static Bounds _aptBounds;
        private static bool _guarding;
        private static float _activatedAt, _nextWatch, _nextLog;
        private static Vector3 _lastGood;
        private static bool _lastGoodValid;
        private static int _rescues;

        public static void OnApartmentActivate(JoeyApartmentController joey)
        {
            _joey = joey ?? _joey;
            _guarding = false; _lastGoodValid = false; _rescues = 0;
            try
            {
                var apt = ((Component)_joey).gameObject.scene;
                bool any = false;
                foreach (var root in apt.GetRootGameObjects())
                    foreach (var r in root.GetComponentsInChildren<MeshRenderer>(true))
                    {
                        if (r.gameObject.layer == 5) continue;
                        var b = r.bounds;
                        if (b.size.magnitude > 400f) continue; // a sky or backdrop, not a room
                        if (!any) { _aptBounds = b; any = true; } else _aptBounds.Encapsulate(b);
                    }
                if (!any) return;
                _guarding = true;
                _activatedAt = Time.unscaledTime;
                _nextLog = 0f;
                ModLog.Msg($"[VR] Apartment: guarded inside {_aptBounds.min} to {_aptBounds.max}.");
            }
            catch (Exception e) { ModLog.Warning($"[VR] Apartment guard: {e.Message}"); }
        }

        private static void Guard()
        {
            if (!_guarding || Portal || _joey == null) return;
            float now = Time.unscaledTime;
            if (now < _nextWatch) return;
            _nextWatch = now + 0.25f;
            Transform pt; CharacterController cc;
            try { var pl = GameManager.Instance.Player; pt = ((Component)pl).transform; cc = pt.GetComponent<CharacterController>(); }
            catch { return; }
            if (pt == null || VRRig.Head == null) return;
            var head = VRRig.Head.position;
            var inside = _aptBounds; inside.Expand(2f * VRRig.WorldScale);
            bool overVoid = VRRig.OverVoid(pt);
            bool henryIn = inside.Contains(pt.position) && !overVoid, headIn = inside.Contains(head);

            if (now - _activatedAt < 40f && now >= _nextLog)
            {
                _nextLog = now + 2f;
                string cam = "-";
                try { var c = GameManager.Instance.GameCamera.Camera; cam = $"{c.name} at {c.transform.position} near {c.nearClipPlane:F2} far {c.farClipPlane:F0} mask {c.cullingMask:X} under {c.transform.parent?.name}"; } catch { }
            }

            if (henryIn && headIn)
            {
                // Only a spot with floor right under Henry counts: grounded on the very edge of the floor (his body
                // hanging over the drop behind the entrance door) it was kept, and every rescue put him back there.
                if ((cc == null || cc.isGrounded) && OnFloor(pt, cc)) { _lastGood = pt.position; _lastGoodValid = true; }
                return;
            }
            if (_rescues >= 10) return;
            _rescues++;
            // From the second rescue on, the game's own start spot: the last good one has already failed once.
            bool useLast = _lastGoodValid && _rescues == 1;
            var back = useLast ? _lastGood : (_joey.m_StartLocation != null ? _joey.m_StartLocation.position : _aptBounds.center);
            if (!useLast) _lastGoodValid = false;
            var was = pt.position;
            if (!henryIn)
            {
                try { if (cc != null) cc.enabled = false; pt.position = back; if (cc != null) cc.enabled = true; } catch { }
            }
            VRRig.Recenter();
            ModLog.Warning($"[VR] Apartment: {(henryIn ? "the view" : "Henry")} was outside the apartment{(overVoid ? " (nothing under him)" : "")} (Henry {was}, view {head}); put back at {back} and recentred.");
        }

        /// <summary>Floor directly under the middle of Henry, within a step of his feet.</summary>
        private static bool OnFloor(Transform pt, CharacterController cc)
        {
            float reach = (cc != null ? cc.height * 0.5f + cc.stepOffset : 3f) + 0.5f;
            int mask = ~(1 << pt.gameObject.layer);
            return Physics.Raycast(pt.position, Vector3.down, reach, mask, QueryTriggerInteraction.Ignore);
        }

        // Through the door, the play space itself stands in chapter 1 (Henry stays where the game walks him): the
        // game's own camera draws chapter 1 with its real lighting and effects, and your hands, and what you hold,
        // are there with you. Drawn by a second, plain camera with the hands laid over it, it looked wrong, and
        // things showed through its walls.
        private static bool _mapped;
        private static Vector3 _rigPos;
        private static Quaternion _rigRot;

        public static void UnmapRig(Transform origin)
        {
            if (!_mapped || origin == null) return;
            origin.SetPositionAndRotation(_rigPos, _rigRot);
            _mapped = false;
        }

        public static void MapRig(Transform origin)
        {
            if (!_through || origin == null) return;
            _rigPos = origin.position; _rigRot = origin.rotation;
            origin.SetPositionAndRotation(Map(_rigPos), _turn * _rigRot);
            _mapped = true;
        }

        public static Vector3 Map(Vector3 p) => _ch1Door + _turn * (p - _aptDoor);
        internal static Quaternion MapRotation(Quaternion q) => _turn * q;
        internal static Vector3 Unmap(Vector3 p) => _aptDoor + Quaternion.Inverse(_turn) * (p - _ch1Door);
        internal static Quaternion UnmapRotation(Quaternion q) => Quaternion.Inverse(_turn) * q;
        internal static bool DebugReady => _ready;
        internal static bool DebugSkip;
        internal static string DebugState => $"ready={_ready} portal={Portal} through={_through} apt door {_aptDoor} out {_aptOut} ch1 door {_ch1Door} turn {_turn.eulerAngles.y:F0} film {(_film != null)}";

        /// <summary>Chapter 1 drawn into this eye from the mapped place, before the apartment is drawn over it.</summary>
        public static void RenderEye(Camera source, RenderTexture target, Vector3 eye, Quaternion rot, Matrix4x4 projection)
        {
            if (_cam == null)
            {
                var go = new GameObject("BendyVR_EndingCamera");
                UnityEngine.Object.DontDestroyOnLoad(go);
                _cam = go.AddComponent<Camera>();
                _cam.enabled = false;
            }
            // Drawn as chapter 1's own camera draws it (deferred, HDR, as far as 215), under chapter 1's own ambient
            // light, reflections and fog: drawn plainer, under the apartment's, it looked wrong until you were through,
            // and everything past 40 (the apartment's camera's reach) was black.
            _cam.CopyFrom(source);
            _cam.cullingMask = 1 << Layer;
            _cam.clearFlags = CameraClearFlags.SolidColor;
            _cam.backgroundColor = Color.black;
            _cam.allowMSAA = false;
            _cam.farClipPlane = Ch1FarClip;
            _cam.transform.SetPositionAndRotation(Map(eye), _turn * rot);
            _cam.projectionMatrix = projection; // built for the game camera's reach, chapter 1's since the door opened
            _cam.ResetCullingMatrix();
            _cam.targetTexture = target;
            var mine = Lighting.Read();
            _ch1Lighting.Apply();
            try { _cam.Render(); }
            finally { mine.Apply(); }
            _cam.targetTexture = null;
        }

        /// <summary>How far chapter 1's own game camera sees (measured). The apartment's sees only 40.</summary>
        private const float Ch1FarClip = 215f;
        private static float _aptFarClip = -1f;

        /// <summary>The game camera sees as far as chapter 1's does, from the door opening until the ending is over.</summary>
        private static void UseChapter1Reach()
        {
            try
            {
                var c = GameManager.Instance.GameCamera.Camera;
                if (_aptFarClip < 0f) _aptFarClip = c.farClipPlane;
                c.farClipPlane = Ch1FarClip;
            }
            catch { }
        }

        private static void RestoreApartmentReach()
        {
            if (_aptFarClip < 0f) return;
            try { GameManager.Instance.GameCamera.Camera.farClipPlane = _aptFarClip; } catch { }
            _aptFarClip = -1f;
        }

        /// <summary>A scene's lighting settings (they are the active scene's), to draw chapter 1 under its own.</summary>
        private struct Lighting
        {
            public bool Fog; public FogMode FogMode; public Color FogColor; public float FogDensity, FogStart, FogEnd;
            public UnityEngine.Rendering.AmbientMode Ambient; public Color Light, Sky, Equator, Ground; public float AmbientIntensity, Reflection;

            public static Lighting Read() => new Lighting
            {
                Fog = RenderSettings.fog, FogMode = RenderSettings.fogMode, FogColor = RenderSettings.fogColor,
                FogDensity = RenderSettings.fogDensity, FogStart = RenderSettings.fogStartDistance, FogEnd = RenderSettings.fogEndDistance,
                Ambient = RenderSettings.ambientMode, Light = RenderSettings.ambientLight, Sky = RenderSettings.ambientSkyColor,
                Equator = RenderSettings.ambientEquatorColor, Ground = RenderSettings.ambientGroundColor,
                AmbientIntensity = RenderSettings.ambientIntensity, Reflection = RenderSettings.reflectionIntensity,
            };

            public void Apply()
            {
                RenderSettings.fog = Fog; RenderSettings.fogMode = FogMode; RenderSettings.fogColor = FogColor;
                RenderSettings.fogDensity = FogDensity; RenderSettings.fogStartDistance = FogStart; RenderSettings.fogEndDistance = FogEnd;
                RenderSettings.ambientMode = Ambient; RenderSettings.ambientSkyColor = Sky; RenderSettings.ambientEquatorColor = Equator;
                RenderSettings.ambientGroundColor = Ground; RenderSettings.ambientLight = Light;
                RenderSettings.ambientIntensity = AmbientIntensity; RenderSettings.reflectionIntensity = Reflection;
            }
        }

        private static Lighting _ch1Lighting;

        /// <summary>Chapter 1's lighting settings, read by making it the active scene for a moment.</summary>
        private static void ReadChapter1Lighting()
        {
            var was = SceneManager.GetActiveScene();
            var mine = Lighting.Read();
            try
            {
                SceneManager.SetActiveScene(_ch1);
                _ch1Lighting = Lighting.Read();
            }
            catch { _ch1Lighting = mine; }
            finally { try { SceneManager.SetActiveScene(was); } catch { } mine.Apply(); }
        }

        private const int VoidLayer = 31;          // the void's screen, the only thing drawn while the film runs
        private const float ScreenArcDegrees = 110f; // curved round you: about 7.7 m wide
        private const float ScreenDistanceMetres = 4f;

        private static GameObject _film;
        private static RenderTexture _filmTexture;

        /// <summary>The ending film is on: the eyes see its screen in the black and nothing else.</summary>
        public static bool FilmVoid => _film != null;
        public static int FilmLayer => VoidLayer;

        /// <summary>
        /// The ending film (the game's "THE END" reel with its credits, played once you are through the door): on a
        /// monitor it fills the screen from a camera of its own. In the headset the view cuts to a black void with the
        /// film on a big screen before you; its sound plays as ever.
        /// </summary>
        public static void ShowFilm(CH5TheEndCredits film)
        {
            if (film == null) return;
            try
            {
                var vp = film.m_VideoPlayer;
                if (vp == null) return;
                int w = 1440, h = 810;
                try { if (vp.clip != null) { w = (int)vp.clip.width; h = (int)vp.clip.height; } } catch { }
                if (_filmTexture == null || _filmTexture.width != w || _filmTexture.height != h)
                {
                    _filmTexture = new RenderTexture(w, h, 0, RenderTextureFormat.ARGB32) { name = "BendyVR_EndingFilm" };
                    _filmTexture.Create();
                }
                vp.renderMode = UnityEngine.Video.VideoRenderMode.RenderTexture;
                vp.targetTexture = _filmTexture;
                foreach (var c in ((Component)film).GetComponentsInChildren<Camera>(true)) c.enabled = false;
                foreach (var cv in ((Component)film).GetComponentsInChildren<Canvas>(true)) cv.enabled = false;

                EndFilm();
                var head = VRRig.Head;
                float ws = VRRig.WorldScale;
                var fwd = head != null ? head.forward : Vector3.forward; fwd.y = 0f;
                if (fwd.sqrMagnitude < 1e-4f) fwd = Vector3.forward;
                fwd.Normalize();
                var at = head != null ? head.position : Vector3.zero;
                // A screen curved round where you stand, level with your eyes.
                _film = new GameObject("BendyVR_EndingFilm") { layer = VoidLayer };
                _film.transform.SetPositionAndRotation(at, Quaternion.LookRotation(fwd, Vector3.up));
                VRCredits.CurvedScreen("Screen", VoidLayer, _filmTexture, ScreenDistanceMetres * ws, ScreenArcDegrees, (float)h / w, _film.transform, out _);
                VRSkipHold.Attach(_film.transform, VoidLayer);
                // Your hands are with you in the dark: plain white, drawn with the screen.
                VRCustomHand.SetWhite(true);
                VRHands.SetLayer(VoidLayer);
                ModLog.Msg("[VR] Ending: the film plays on a big curved screen in the dark; your hands are white.");
            }
            catch (Exception e) { ModLog.Warning($"[VR] Ending film: {e.Message}"); }
        }

        private static void EndFilm()
        {
            if (_film == null) return;
            try { UnityEngine.Object.Destroy(_film); } catch { }
            _film = null;
            VRCustomHand.SetWhite(false);
            VRHands.SetLayer(0);
        }
    }
}
