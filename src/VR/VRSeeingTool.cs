using System;
using UnityEngine;

namespace BendyVR.VR
{
    /// <summary>
    /// Chapter 5's seeing tool (the game's Ink Viewer mirror). Once Allison has given it to you, a small copy rides in
    /// a pocket in the middle of your chest. Grip at the pocket and it grows
    /// into your hand (from wherever it is: the pocket always gives it to you), held by its handle: the game's own tool,
    /// showing the hidden writing through its glass. Let go and it is thrown, as the axe is: it flies until it hits
    /// something or a moment has passed, then floats back to the pocket, shrinking as it arrives, and can be caught on
    /// the way.
    /// </summary>
    internal static class VRSeeingTool
    {
        private const float PocketScale = 0.3f;        // the copy in the pocket, against the tool's full size
        private const float PocketReachMetres = 0.12f; // how close a hand must come to the pocket to take it
        private const float CatchMetres = 0.35f;     // thrown: caught this far from the palm
        private const float HandOverMetres = 0.16f;  // held: the other hand takes it this close
        private const float ReturnSpeedMetres = 6f;    // as the axe
        private const float FlightSeconds = 0.8f;
        private const float ThrowBoost = 1.1f;
        private const float SpinDegrees = 720f;
        private const float RadiusMetres = 0.05f;
        private const float GrowSeconds = 0.15f;
        private const float GripAlong = 0.6f;          // the fist on the handle, from the middle of the mirror toward its end

        private enum State { Pocket, Held, Flying, Returning }

        private static State _state = State.Pocket;
        private static int _hand = -1;
        private static Transform _tool;        // the game's tool (shown while held)
        private static Transform _copy;        // the copy: in the pocket, growing into the hand, thrown and coming back
        private static Vector3 _copyFullScale;
        private static float _scale = PocketScale;

        // The tool's shape, in its own space: where the fist goes, its middle, and how it is held.
        private static Vector3 _gripLocal, _centreLocal;
        private static Vector3 _endLocal, _topLocal;   // its long middle line, handle end to the top of the mirror
        private static float _radiusLocal;
        private static Quaternion _frame = Quaternion.identity; // forward: looking through the glass; up: handle to glass

        private static float _grow, _growFrom, _nextLook, _flyTime;
        private static Vector3 _pos, _flyVelocity, _spinAxis;  // _pos: the middle of the mirror
        private static Quaternion _rot = Quaternion.identity;
        private static readonly bool[] InZone = new bool[2];
        private static readonly HandMotion Motion = new HandMotion();

        public static bool IsHolding(Hand hand) => _state == State.Held && _hand == (int)hand;

        /// <summary>The mod itself is taking the tool out or putting it away (not the game).</summary>
        public static bool Using { get; private set; }

        /// <summary>
        /// The game raises the tool to your face itself (chapter 5's opening, when Allison gives it to you). In a headset
        /// that looked wrong: instead it goes in your pocket, to take out when you choose.
        /// </summary>
        public static bool GameWantsToolUp(bool up)
        {
            if (Using) return true;
            if (!up) return _state != State.Held; // put away by the game: only when you aren't holding it
            try
            {
                var p = GameManager.Instance?.Player;
                if (p != null) { p.AllowSeeingTool(true); p.EnableSeeingTool(true); }
            }
            catch { }
            return false;
        }

        // The held tool's rod as a real shape on the props' layer: held props bump into it as into each other, and the
        // player (whose layer ignores the props') walks through it.
        private static CapsuleCollider _solid;

        private static void UpdateSolid()
        {
            bool on = HeldShape(out var a, out var b, out var r);
            if (_solid == null)
            {
                if (!on) return;
                var go = new GameObject("BendyVR_SeeingToolSolid");
                UnityEngine.Object.DontDestroyOnLoad(go);
                go.layer = VRRegularInteractables.PassThroughLayer;
                var body = go.AddComponent<Rigidbody>();
                body.isKinematic = true;
                _solid = go.AddComponent<CapsuleCollider>();
                _solid.direction = 2; // along its forward
            }
            if (_solid.gameObject.activeSelf != on) _solid.gameObject.SetActive(on);
            if (!on) return;
            var along = b - a;
            _solid.transform.SetPositionAndRotation((a + b) * 0.5f, along.sqrMagnitude > 1e-8f ? Quaternion.LookRotation(along) : Quaternion.identity);
            _solid.radius = r;
            _solid.height = along.magnitude + r * 2f;
        }

        /// <summary>The held tool's solid shape (a rod with this radius), for the weapon in the other hand to bump into.</summary>
        public static bool HeldShape(out Vector3 a, out Vector3 b, out float radius)
        {
            a = b = Vector3.zero; radius = 0f;
            if (_state != State.Held || _radiusLocal <= 0f) return false;
            var size = _copyFullScale * _scale;
            a = _pos + _rot * Vector3.Scale(_endLocal - _centreLocal, size);
            b = _pos + _rot * Vector3.Scale(_topLocal - _centreLocal, size);
            radius = _radiusLocal * Mathf.Abs(size.x);
            return true;
        }

        /// <summary>The player has the tool: the pocket and the hand take over from the game's button.</summary>
        public static bool Available
        {
            get
            {
                try
                {
                    var p = GameManager.Instance?.Player;
                    return p != null && p.m_IsSeeingToolEnabled && p.m_CanHaveSeeingTool && p.m_SeeingTool != null;
                }
                catch { return false; }
            }
        }

        /// <summary>
        /// Moments the player can't use what they carry: hiding in a closet, or the game has put the weapon away
        /// (it is in the inventory, but unequipped).
        /// </summary>
        private static bool PutAwayByGame()
        {
            if (VRClosets.HidingNow) return true;
            if (_state == State.Held) return false; // the game puts the weapon away for its tool; the other hand keeps it
            try
            {
                var w = GameManager.Instance?.Player?.WeaponGameObject;
                return w != null && !w.activeInHierarchy; // carried, but the game has it put away
            }
            catch { return false; }
        }

        /// <summary>A hand here takes the tool (wherever it is), not the weapon over the shoulder.</summary>
        public static bool NearPocket(Vector3 palm)
        {
            if (_copy == null || VRRig.Head == null || !_copy.gameObject.activeSelf && _state == State.Pocket) return false;
            float r = PocketReachMetres * VRRig.WorldScale;
            return (palm - PocketPoint(VRRig.WorldScale)).sqrMagnitude <= r * r;
        }

        /// <summary>Runs after the weapon has been placed: the tool hangs from the same holder the weapon moves.</summary>
        public static void Update()
        {
            try { UpdateSolid(); } catch { _solid = null; }
            if (VRRig.Mode != RigMode.Game || VRRig.Head == null) { Hide(); return; }
            if (Time.unscaledTime >= _nextLook || _copy == null)
            {
                _nextLook = Time.unscaledTime + 0.5f;
                if (!Available) { Drop(); return; }
                if (_copy == null && !Build()) return;
            }
            if (_copy == null) return;
            if (PutAwayByGame())
            {
                // Hidden in a closet, or the game has your weapon put away: the tool can't be taken out either.
                if (_state == State.Held) PutAway();
                _state = State.Pocket;
                _copy.gameObject.SetActive(false);
                return;
            }

            float ws = VRRig.WorldScale, dt = Time.unscaledDeltaTime;
            if (TryPocket() || TryCatch(ws)) { if (_state == State.Held) UpdateHeld(dt); return; }
            switch (_state)
            {
                case State.Held: UpdateHeld(dt); break;
                case State.Flying: UpdateFlying(dt, ws); break;
                case State.Returning: UpdateReturning(dt, ws); break;
                default:
                    PocketPose(ws, out _pos, out _rot);
                    _scale = PocketScale;
                    PlaceCopy();
                    break;
            }
        }

        // ------------------------------------------------------------------ the copy and the tool's shape

        private static bool Build()
        {
            try
            {
                var player = GameManager.Instance.Player;
                _tool = player.m_SeeingTool;
                if (_tool == null) return false;
                var root = new GameObject("BendyVR_SeeingToolCopy");
                MeshFilter body = null;
                float bodySize = -1f;
                var glass = Vector3.zero;
                int glassCount = 0;
                foreach (var mf in _tool.GetComponentsInChildren<MeshFilter>(true))
                {
                    var r = mf.GetComponent<MeshRenderer>();
                    if (r == null || mf.sharedMesh == null) continue;
                    var part = new GameObject("part");
                    part.layer = mf.gameObject.layer;
                    part.transform.SetParent(root.transform, false);
                    // Laid out as in the tool, relative to the tool itself.
                    part.transform.localPosition = _tool.InverseTransformPoint(mf.transform.position);
                    part.transform.localRotation = Quaternion.Inverse(_tool.rotation) * mf.transform.rotation;
                    part.transform.localScale = Div(mf.transform.lossyScale, _tool.lossyScale);
                    part.AddComponent<MeshFilter>().sharedMesh = mf.sharedMesh;
                    var copy = part.AddComponent<MeshRenderer>();
                    copy.sharedMaterials = r.sharedMaterials;
                    copy.shadowCastingMode = UnityEngine.Rendering.ShadowCastingMode.Off;

                    // The biggest part is the mirror itself; the flat ones are its glass.
                    var size = mf.sharedMesh.bounds.size;
                    float volume = size.x * size.y + size.y * size.z + size.z * size.x;
                    if (volume > bodySize)
                    {
                        if (body != null) { glass += PartCentre(body); glassCount++; }
                        body = mf; bodySize = volume;
                    }
                    else { glass += PartCentre(mf); glassCount++; }
                }
                Measure(body, glassCount > 0 ? glass / glassCount : (Vector3?)null);
                _copy = root.transform;
                _copyFullScale = _tool.lossyScale;
                UnityEngine.Object.DontDestroyOnLoad(root);
                _state = State.Pocket;
                _scale = PocketScale;
                return true;
            }
            catch (Exception e) { ModLog.Warning($"[VR] Seeing tool: {e.Message}"); return false; }
        }

        private static Vector3 PartCentre(MeshFilter mf) => _tool.InverseTransformPoint(mf.transform.TransformPoint(mf.sharedMesh.bounds.center));

        /// <summary>The handle is the end of the mirror's long side away from the glass; the glass is looked through along the tool's forward.</summary>
        private static void Measure(MeshFilter body, Vector3? glass)
        {
            _gripLocal = _centreLocal = Vector3.zero;
            _frame = Quaternion.identity;
            if (body == null) return;
            var b = body.sharedMesh.bounds;
            _centreLocal = PartCentre(body);
            Vector3 Axis(Vector3 v) => _tool.InverseTransformVector(body.transform.TransformVector(v));
            var axes = new[] { Axis(new Vector3(b.size.x, 0f, 0f)), Axis(new Vector3(0f, b.size.y, 0f)), Axis(new Vector3(0f, 0f, b.size.z)) };
            var along = axes[0];
            foreach (var a in axes) if (a.sqrMagnitude > along.sqrMagnitude) along = a;
            float half = along.magnitude * 0.5f;
            var up = along.normalized;
            if (glass.HasValue ? Vector3.Dot(glass.Value - _centreLocal, up) < 0f : up.y < 0f) up = -up;
            _gripLocal = _centreLocal - up * (half * GripAlong);
            // Its solid shape, for the weapon to bump into: a rod down its middle, as thick as most of the mirror's width.
            float width = 0f;
            foreach (var a in axes) if (a != along) width = Mathf.Max(width, a.magnitude);
            _radiusLocal = width * 0.25f;
            float inset = Mathf.Min(_radiusLocal, half * 0.5f);
            _endLocal = _centreLocal - up * (half - inset);
            _topLocal = _centreLocal + up * (half - inset);
            var look = Vector3.ProjectOnPlane(Vector3.forward, up);
            if (look.sqrMagnitude < 1e-4f) look = Vector3.ProjectOnPlane(Vector3.right, up);
            _frame = Quaternion.LookRotation(look.normalized, up);
        }

        private static Vector3 Div(Vector3 a, Vector3 b) =>
            new Vector3(b.x != 0f ? a.x / b.x : 1f, b.y != 0f ? a.y / b.y : 1f, b.z != 0f ? a.z / b.z : 1f);

        /// <summary>The tool's rotation for this way of looking through it and this way up (handle to glass).</summary>
        private static Quaternion ToolRotation(Vector3 look, Vector3 up) => Quaternion.LookRotation(look, up) * Quaternion.Inverse(_frame);

        private static void PlaceCopy()
        {
            _copy.gameObject.SetActive(true);
            var scale = _copyFullScale * _scale;
            _copy.SetPositionAndRotation(_pos - _rot * Vector3.Scale(_centreLocal, scale), _rot);
            _copy.localScale = scale;
        }

        // ------------------------------------------------------------------ the pocket

        private static Vector3 PocketPoint(float ws)
        {
            var head = VRRig.Head;
            var forward = head.forward; forward.y = 0f;
            forward = forward.sqrMagnitude > 1e-4f ? forward.normalized : Vector3.forward;
            return head.position + (forward * 0.13f - Vector3.up * 0.38f) * ws;
        }

        /// <summary>The pocket: in the middle of the chest, upright, tipped back.</summary>
        private static void PocketPose(float ws, out Vector3 position, out Quaternion rotation)
        {
            var forward = VRRig.Head.forward; forward.y = 0f;
            forward = forward.sqrMagnitude > 1e-4f ? forward.normalized : Vector3.forward;
            var tilt = Quaternion.AngleAxis(-20f, new Vector3(forward.z, 0f, -forward.x));
            position = PocketPoint(ws);
            rotation = ToolRotation(tilt * forward, tilt * Vector3.up);
        }

        /// <summary>A grip at the pocket always gives you the tool, wherever it is: in the pocket, thrown, or in the other hand.</summary>
        private static bool TryPocket()
        {
            if (VRUI.LaserActive) return false;
            for (int h = 0; h < 2; h++)
            {
                var hand = (Hand)h;
                var s = VRInput.Get(hand);
                if (!s.PoseValid || IsHolding(hand)) { InZone[h] = false; continue; }
                bool inZone = NearPocket(VRHandPhysics.Palm(hand));
                if (inZone && !InZone[h]) VRInput.Haptic(hand, 0.03f, 0.4f);
                InZone[h] = inZone;
                if (inZone && s.GripDown && Free(hand)) { Take(hand); return true; }
            }
            return false;
        }

        /// <summary>Thrown or on its way back: a hand gripping as it passes catches it. In the other hand: gripped, it changes hands.</summary>
        private static bool TryCatch(float ws)
        {
            if (VRUI.LaserActive) return false;
            if (_state == State.Held)
            {
                var other = _hand == (int)Hand.Left ? Hand.Right : Hand.Left;
                var o = VRInput.Get(other);
                float near = (HandOverMetres + RadiusMetres) * ws;
                if (!o.PoseValid || !o.GripDown || !Free(other) || (VRHandPhysics.Palm(other) - _pos).sqrMagnitude > near * near) return false;
                Take(other);
                return true;
            }
            if (_state != State.Flying && _state != State.Returning) return false;
            if (_state == State.Flying && _flyTime < 0.2f) return false; // the hand that threw it lets go first
            float reach = (CatchMetres + RadiusMetres) * ws;
            for (int h = 0; h < 2; h++)
            {
                var hand = (Hand)h;
                var s = VRInput.Get(hand);
                if (!s.PoseValid || !s.GripFresh() || !Free(hand)) continue; // squeezed as it comes, or just before
                if ((VRHandPhysics.Palm(hand) - _pos).sqrMagnitude > reach * reach) continue;
                Take(hand);
                VRInput.Haptic(hand, 0.06f, 0.9f);
                return true;
            }
            return false;
        }

        private static bool Free(Hand hand) =>
            !VRWeapon.BlocksHand(hand) && !VRValves.IsHolding(hand) && !VRHingedLids.IsHolding(hand)
            && !VRRegularInteractables.IsHolding(hand) && !VRItemDock.IsHolding(hand) && !VRLevers.IsHolding(hand)
            && !VRDoors.IsHolding(hand) && !VRDarts.IsHolding(hand) && !VRSlides.IsHolding(hand);

        // ------------------------------------------------------------------ in the hand: the game's own tool

        private static void Take(Hand hand)
        {
            if (_state == State.Held && _hand >= 0) VRHands.SetHidden((Hand)_hand, false); // passed from the other hand
            else
            {
                try
                {
                    var player = GameManager.Instance.Player;
                    _weapon = player.WeaponGameObject;
                    _weaponOn = _weapon != null && _weapon.activeSelf;
                    Using = true;
                    try { player.UseSeeingTool(true); } finally { Using = false; }
                    // At once, so the game's own switching (the weapon off, the tool on) is over before the hand takes it.
                    try { DG.Tweening.TweenExtensions.Complete(player.m_SeeingToolSequence, true); } catch { }
                }
                catch (Exception e) { ModLog.Warning($"[VR] Seeing tool: {e.Message}"); }
                KeepWeapon();
                _grow = 0f;
                _growFrom = _scale;
            }
            _hand = (int)hand;
            _state = State.Held;
            Motion.Clear();
            VRHands.SetHidden(hand, true);
            VRInput.Haptic(hand, 0.04f, 0.6f);
        }

        // The game puts the weapon away while its tool is out; in VR the other hand keeps it (or can draw it).
        private static GameObject _weapon;
        private static bool _weaponOn;

        private static void KeepWeapon()
        {
            try
            {
                var w = GameManager.Instance.Player.WeaponGameObject;
                if (w != null && (_weapon == null || w.Pointer != _weapon.Pointer)) { _weapon = w; _weaponOn = true; } // one taken up meanwhile
                if (_weaponOn && _weapon != null && !_weapon.activeSelf) _weapon.SetActive(true);
            }
            catch { _weapon = null; }
        }

        private static void HeldPose(Hand hand, out Vector3 palm, out Quaternion rotation)
        {
            // Held by the handle like the axe: up through the fist, looking through the glass the way the fingers point.
            VRWeapon.HandFrame(hand, out palm, out var handle, out var blade);
            rotation = ToolRotation(blade, handle);
        }

        private static void UpdateHeld(float dt)
        {
            var hand = (Hand)_hand;
            var s = VRInput.Get(hand);
            HeldPose(hand, out var palm, out _rot);
            KeepWeapon();
            Motion.Add(palm);
            if ((!s.Grip || !s.PoseValid) && !_debugGrip) { Throw(palm); return; }

            // Grows into the hand; then the game's own tool takes over.
            _grow += dt;
            if (_grow < GrowSeconds)
            {
                _scale = Mathf.Lerp(_growFrom, 1f, _grow / GrowSeconds);
                _pos = palm + _rot * Vector3.Scale(_centreLocal - _gripLocal, _copyFullScale * _scale);
                PlaceCopy();
                SetToolShown(false);
                return;
            }
            _scale = 1f;
            _pos = palm + _rot * Vector3.Scale(_centreLocal - _gripLocal, _copyFullScale);
            _copy.gameObject.SetActive(false);
            try
            {
                if (!_tool.gameObject.activeSelf) _tool.gameObject.SetActive(true);
                SetToolShown(true);
                _tool.SetPositionAndRotation(palm - _rot * Vector3.Scale(_gripLocal, _tool.lossyScale), _rot);
            }
            catch { }
        }

        private static void PutAway()
        {
            if (_hand >= 0) VRHands.SetHidden((Hand)_hand, false);
            _hand = -1;
            Using = true;
            try { GameManager.Instance.Player.UseSeeingTool(false); } catch { }
            finally { Using = false; }
            SetToolShown(false);
        }

        private static void SetToolShown(bool shown)
        {
            try
            {
                foreach (var r in _tool.GetComponentsInChildren<Renderer>(true)) if (r.enabled != shown) r.enabled = shown;
                // Its glass has solid shapes of its own, which caught the player walking: always off. The rod below stands in.
                foreach (var c in _tool.GetComponentsInChildren<Collider>(true)) if (c.enabled) c.enabled = false;
            }
            catch { }
        }

        // ------------------------------------------------------------------ thrown, and back to the pocket

        private static void Throw(Vector3 palm)
        {
            var velocity = Motion.Velocity();
            PutAway();
            _flyVelocity = velocity * ThrowBoost;
            _spinAxis = _rot * Vector3.right; // end over end, as the axe
            _flyTime = 0f;
            _state = State.Flying;
            PlaceCopy();
        }

        private static void UpdateFlying(float dt, float ws)
        {
            _flyTime += dt;
            _flyVelocity += Physics.gravity * (ws * dt);
            var step = _flyVelocity * dt;
            float distance = step.magnitude;
            _rot = Quaternion.AngleAxis(SpinDegrees * dt, _spinAxis) * _rot;
            const int mask = ~((1 << 2) | (1 << 5) | (1 << 8) | (1 << 30)); // not the player, the UI or what rays ignore
            if (distance > 1e-5f && VRBoat.CastThrown(_pos, RadiusMetres * ws, step / distance, distance, mask, QueryTriggerInteraction.Ignore, out var hit))
            {
                _pos += step / distance * hit.distance;
                VRRegularInteractables.Knock(hit.collider, _flyVelocity * 0.6f);
                VRHingedLids.Strike(hit.collider, hit.point, _flyVelocity);
                _state = State.Returning;
            }
            else _pos += step;
            PlaceCopy();
            if (_flyTime >= FlightSeconds) _state = State.Returning;
        }

        private static void UpdateReturning(float dt, float ws)
        {
            PocketPose(ws, out var target, out var rotation);
            float left = Vector3.Distance(_pos, target);
            _pos = Vector3.MoveTowards(_pos, target, ReturnSpeedMetres * ws * dt);
            _rot = Quaternion.RotateTowards(_rot, rotation, SpinDegrees * dt);
            // Full size on the way, shrinking over the last stretch.
            _scale = Mathf.Lerp(PocketScale, 1f, Mathf.Clamp01(left / (0.3f * ws)));
            PlaceCopy();
            if (left > 0.005f * ws) return;
            _state = State.Pocket;
            _scale = PocketScale;
            SetToolShown(true); // the game's own use of it (if it ever shows it) looks as it should
        }

        // ------------------------------------------------------------------ gone

        private static void Hide()
        {
            if (_copy != null && _state != State.Held) _copy.gameObject.SetActive(false);
        }

        /// <summary>The tool is taken away (or not given yet): the pocket is empty.</summary>
        private static void Drop()
        {
            if (_state == State.Held) PutAway();
            _hand = -1;
            _state = State.Pocket;
            if (_copy != null) UnityEngine.Object.Destroy(_copy.gameObject);
            if (_tool != null) SetToolShown(true);
            _copy = null;
            _tool = null;
        }

        public static void OnSceneUnloaded()
        {
            try { if (_tool == null || _tool.gameObject == null) Drop(); } catch { Drop(); }
        }

        // ------------------------------------------------------------------ tests

        public static string DebugState =>
            $"state {_state} hand {_hand} copy {(_copy != null && _copy.gameObject.activeSelf ? "middle at " + _pos.ToString("F2") + " scale " + _scale.ToString("F2") : "hidden")} pocket {(_copy != null && VRRig.Head != null ? PocketPoint(VRRig.WorldScale).ToString("F2") : "-")} available={Available}";
        private static bool _debugGrip; // tests have no hands: the grip counts as held until thrown
        public static void DebugTake(Hand hand) { if (_copy == null) Build(); _debugGrip = true; Take(hand); }
        public static void DebugThrow(Vector3 velocity)
        {
            _debugGrip = false;
            if (_state != State.Held) return;
            HeldPose((Hand)_hand, out var palm, out _rot);
            Motion.ForgetSamples();
            Throw(palm);
            _flyVelocity = velocity;
        }
        /// <summary>Where the game's tool's handle and glass are, against the hand holding it.</summary>
        public static string DebugHeld()
        {
            if (_state != State.Held || _tool == null) return "not held";
            var hand = VRHands.GetHandTransform((Hand)_hand);
            var grip = _tool.TransformPoint(_gripLocal);
            var mid = _tool.TransformPoint(_centreLocal);
            return $"handle {(grip - VRHandPhysics.Palm((Hand)_hand)).magnitude / VRRig.WorldScale:F3} m from the palm, middle {(mid - hand.position).magnitude / VRRig.WorldScale:F3} m from the hand, tool shown={_tool.gameObject.activeInHierarchy}";
        }
    }
}
