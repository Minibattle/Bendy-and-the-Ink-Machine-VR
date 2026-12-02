using System;
using System.Collections.Generic;
using UnityEngine;

namespace BendyVR.VR
{
    /// <summary>
    /// Melee weapons and guns are physical objects. Grip one to pick it up, swing a melee weapon so its head strikes
    /// something to hit, and let go to throw it. It then flies back over your shoulder, where you can reach back and
    /// draw it with either hand. A gun is held by its grip and points where the hand points; the other hand on its
    /// front steadies it, its trigger fires it, and its top button drops the magazine (see <see cref="VRGunMag"/>).
    /// Other weapons stay mounted in the dominant hand and fire with trigger.
    /// </summary>
    internal static class VRWeapon
    {
        private const float GrabMetres = 0.18f;
        private const float SwingSpeedMetres = 1f;     // the head counts as swinging above this speed
        private const float StrikeSpeedMetres = 1.7f;
        private const float StrikeTravelMetres = 0.2f; // how far it must have swung, so a tap never counts
        private const float WhooshSpeedMetres = 2.5f;
        private const float WhooshTravelMetres = 0.2f;
        private const float HeadRadiusMetres = 0.035f;
        private const float MaxKnockMetres = 6f;
        private const float BodyRadiusMetres = 0.025f;
        private const float GripDepthMetres = 0.015f;  // the handle sits inside the fist, toward the palm
        private const float GripBackMetres = 0.015f;   // and just behind the centre of the palm
        private const float ContactSkinMetres = 0.004f;
        private const float MaxLagMetres = 0.5f;
        private const float StrikeCooldown = 0.3f;
        private const float WhooshCooldown = 0.5f;
        private const float FlightSeconds = 0.8f;
        private const float ReturnSpeedMetres = 6f;
        private const float ThrowBoost = 1.1f;
        private const float SpinDegrees = 720f;

        private enum State { None, Held, Flying, Returning, Holstered }

        /// <summary>Where a weapon's handle, head and striking edge are on its own mesh.</summary>
        private sealed class Profile
        {
            public Vector3 Grip, Handle, Blade, Tip;
            // A melee weapon's whole length for hits: across its head, then down the handle to the butt. The first
            // HeadCount are on the head (a larger ball). Null: the hit test uses Points.
            public Vector3[] StrikePoints;
            public int HeadCount = 1;
            public Vector3 Centre;     // where its weight is: a thrown gun turns about this
            public Vector3[] Points;   // spread over the whole weapon, each swept for hits
        }

        private static Transform _weaponParent;
        private static Transform _origParent;
        private static Vector3 _origLocalPos;
        private static Quaternion _origLocalRot;
        private static Transform _mount;
        private static Camera _weaponCam;
        private static int _weaponMask;

        private static readonly List<BaseWeapon> Pickups = new List<BaseWeapon>();
        private static readonly HashSet<IntPtr> PickupIds = new HashSet<IntPtr>();

        private static State _state;
        private static int _hand = -1, _pendingHand = -1;
        private static BaseWeapon _melee;
        private static GunWeapon _gun;
        private static int _support = -1;                 // the other hand on the gun's front, steadying it
        private const float SteadyMetres = 0.12f;         // a hand this far ahead of the grip steadies the barrel
        private static Vector3 _supportLocal;             // where on the gun (its mesh) the steadying hand took hold
        private static Vector3 _gunSpin;                  // a thrown gun's turn, radians per second (world)

        // Recoil: the gun kicks back and up on each shot and springs home. Two hands hold it down better.
        private static float _kickPitch, _kickPitchV, _kickBack, _kickBackV, _kickYaw, _kickYawV;
        private const float KickSpring = 650f;            // stiffness; critically damped
        private const float KickPitchDegrees = 20f, KickPitchSteadied = 4f;
        private const float KickBackMetres = 0.1f, KickBackSteadied = 0.025f;
        private static Profile _profile;
        private static Transform _meshT;
        private static Renderer[] _renderers = new Renderer[0];
        private static bool _placedByHand;

        private static Vector3 _gripPos, _flyVelocity, _spinAxis, _lastTipLocal;
        private static Vector3[] _lastPoints = new Vector3[0];
        private static float _swingTravel;
        private static Vector3 _heldGrip;
        private static Quaternion _heldRot = Quaternion.identity;
        private static bool _heldValid;
        private static Vector3 _gripOffset;                       // how far off the normal grip the hand took hold of it
        private static Quaternion _gripTurn = Quaternion.identity;
        private static int _strikeFrame = -10;

        /// <summary>The game's tutorials wait for an attack press, which a physical hit stands in for.</summary>
        public static bool StruckRecently => Time.frameCount - _strikeFrame <= 1;
        private static Quaternion _flyRot = Quaternion.identity;
        private static float _flyTime, _strikeWait, _whooshWait;
        private static bool _tipValid;
        private static readonly bool[] InZone = new bool[2];
        private static readonly HandMotion Motion = new HandMotion(); // a held gun's turns too, for its spin when thrown

        public static bool AllowInteract { get; private set; }
        public static bool IsPickup(Interactable i) => i != null && (PickupIds.Contains(i.Pointer) || FakeIds.Contains(i.Pointer));

        // Alice's weapon station hands its weapons out from a cubby you cannot reach into: pointing at one and
        // gripping takes it from there. The melting tommy gun is only something to look at, taken the same way.
        private static readonly List<CH3WeaponStation> Stations = new List<CH3WeaponStation>();
        private static readonly HashSet<IntPtr> FakeIds = new HashSet<IntPtr>();
        private const float StationReachMetres = 3f;
        private const float AimSlackMetres = 0.12f;
        private const float CatchMetres = 0.35f; // a thrown weapon is caught this far from the palm

        /// <summary>True while a weapon model is actually out in the hand.</summary>
        public static bool HasWeapon
        {
            get
            {
                try
                {
                    if (_weaponParent == null) return false;
                    for (int i = 0; i < _weaponParent.childCount; i++)
                        if (_weaponParent.GetChild(i).gameObject.activeSelf) return true;
                }
                catch { /* destroyed */ }
                return false;
            }
        }

        /// <summary>
        /// A weapon of the game's is out, not just something it shows in the hand's place: carried ink (a holdable)
        /// sits in the weapon holder too, and counting it left the dominant hand unable to take anything.
        /// </summary>
        public static bool HasRealWeapon
        {
            get
            {
                try
                {
                    if (_weaponParent == null) return false;
                    for (int i = 0; i < _weaponParent.childCount; i++)
                    {
                        var c = _weaponParent.GetChild(i);
                        if (c.gameObject.activeSelf && c.GetComponentInChildren<BaseWeapon>() != null) return true;
                    }
                }
                catch { /* destroyed */ }
                return false;
            }
        }

        /// <summary>A hand holding a weapon cannot grab anything else.</summary>
        public static bool BlocksHand(Hand hand) =>
            VRCarnival.IsHolding(hand) || VRSeeingTool.IsHolding(hand) ? true
            : VRFlashlight.Active ? VRFlashlight.IsHolding(hand)
            : VRGunMag.IsHolding(hand) || (_melee != null ? _state == State.Held && (_hand == (int)hand || _support == (int)hand) : hand == VRRig.Dominant && HasRealWeapon);

        /// <summary>A gun is the weapon out (in a hand or on the back).</summary>
        public static bool GunOut => _gun != null;

        /// <summary>The hand that last took the weapon.</summary>
        public static Hand LastHand { get; private set; } = Hand.Right;

        /// <summary>The gun is in a hand.</summary>
        public static bool GunHeld => _gun != null && _state == State.Held && _hand >= 0;

        public static Hand GunHand => (Hand)Mathf.Max(0, _hand);

        /// <summary>This hand holds the gun by its grip: its trigger fires and its top button drops the magazine.</summary>
        public static bool IsGunHand(Hand hand) => GunHeld && _hand == (int)hand;

        // ------------------------------------------------------------------ setup

        public static void Register(BaseWeapon weapon)
        {
            try
            {
                // Melee weapons and guns are both taken by hand where they lie (the tommy gun at its station).
                if (weapon == null || weapon.m_Interaction == null) return;
                if (weapon.TryCast<MeleeWeapon>() == null && weapon.TryCast<GunWeapon>() == null) return;
                var id = weapon.m_Interaction.Pointer;
                if (PickupIds.Contains(id))
                {
                    // Known by this address. If the weapon kept for it is gone (chapter 4's Boris fight makes pipe after
                    // pipe, and a new one can land where a destroyed one was), this one takes its place: before, it was
                    // never taken on, and with its trigger blocked it could not be picked up at all.
                    if (Pickups.Exists(w => Alive(w) && w.Pointer == weapon.Pointer)) return;
                    Pickups.RemoveAll(w => !Alive(w) || w.Pointer == weapon.Pointer);
                }
                PickupIds.Add(id);
                Pickups.Add(weapon);
            }
            catch (Exception e) { ModLog.Warning($"[VR] Weapon pickup: {e.Message}"); }
        }

        /// <summary>Alice's weapon station: what it hands out can be taken from where it stands.</summary>
        public static void AddStation(CH3WeaponStation s)
        {
            try
            {
                if (s == null || Stations.Exists(x => x.Pointer == s.Pointer)) return;
                Stations.Add(s);
                if (s.m_TommyGunFake != null) FakeIds.Add(s.m_TommyGunFake.Pointer);
            }
            catch (Exception e) { ModLog.Warning($"[VR] Weapon station: {e.Message}"); }
        }

        /// <summary>One of the station's weapons, which the game hands over from inside it.</summary>
        private static bool FromStation(BaseWeapon w)
        {
            foreach (var s in Stations)
            {
                try
                {
                    var p = w.Pointer;
                    if ((s.m_Wrench != null && s.m_Wrench.Pointer == p) || (s.m_InkTool != null && s.m_InkTool.Pointer == p)
                        || (s.m_Plunger != null && s.m_Plunger.Pointer == p) || (s.m_Axe != null && s.m_Axe.Pointer == p)
                        || (s.m_TommyGun != null && s.m_TommyGun.Pointer == p)) return true;
                }
                catch { /* gone */ }
            }
            return false;
        }

        /// <summary>How far off the hand's pointing line this thing is (in world units), or infinity when it is not ahead within reach.</summary>
        private static float AimOff(Component c, Hand hand, float ws)
        {
            VRHands.GetPointer(hand, out var origin, out var rot);
            return AimOff(c, origin, rot * Vector3.forward, ws);
        }

        private static float AimOff(Component c, Vector3 origin, Vector3 dir, float ws)
        {
            float best = float.MaxValue;
            foreach (var r in c.GetComponentsInChildren<Renderer>())
            {
                if (!r.enabled) continue;
                var b = r.bounds;
                var to = b.center - origin;
                float along = Vector3.Dot(to, dir);
                if (along <= 0f || along > StationReachMetres * ws) continue;
                float off = (to - dir * along).magnitude - b.extents.magnitude * 0.6f;
                if (off < best) best = off;
            }
            return best;
        }

        private static bool Aimed(Component c, Hand hand, float ws) => AimOff(c, hand, ws) <= AimSlackMetres * ws;

        /// <summary>The melting tommy gun at the station: a grip on it (or pointing at it) plays the game's moment.</summary>
        private static bool TryTakeFake(Hand hand, Vector3 palm, float ws)
        {
            foreach (var s in Stations)
            {
                try
                {
                    var fake = s.m_TommyGunFake;
                    if (!FakeShown(s, fake)) continue;
                    bool near = false;
                    foreach (var r in ((Component)fake).GetComponentsInChildren<Renderer>())
                        if (r.enabled && r.bounds.SqrDistance(palm) <= GrabMetres * ws * GrabMetres * ws) { near = true; break; }
                    if (!near && !Aimed(fake, hand, ws)) continue;
                    VRInput.Haptic(hand, 0.04f, 0.7f);
                    AllowInteract = true;
                    try { fake.Interact(); }
                    finally { AllowInteract = false; }
                    return true;
                }
                catch { /* gone */ }
            }
            return false;
        }

        private const float WalkUpMetres = 1.1f;
        private static float _walkUpWait;

        // The station's door, as the game moves it. The melting tommy gun is set out before the door opens, so
        // walking up to it (or gripping it) then would play its moment behind a shut door: the chapter waits for
        // that moment and never got it (a softlock). It is only reachable once the door has finished opening.
        private const float AfterOpenSeconds = 0.25f;  // the door's last bit of easing
        private const float OpenGiveUpSeconds = 8f;    // if the game never reports the door open, it is open by now
        private static readonly Dictionary<IntPtr, (float since, bool open)> Doors = new Dictionary<IntPtr, (float, bool)>();

        internal static void StationOpening(CH3WeaponStation s) { try { Doors[s.Pointer] = (Time.unscaledTime, false); } catch { } }
        internal static void StationOpened(CH3WeaponStation s) { try { Doors[s.Pointer] = (Time.unscaledTime, true); } catch { } }
        internal static void StationClosing(CH3WeaponStation s) { try { Doors[s.Pointer] = (float.MaxValue, false); } catch { } }

        /// <summary>Whether the station's door is all the way open, so what it holds can be seen.</summary>
        private static bool DoorOpen(CH3WeaponStation s)
        {
            if (!Doors.TryGetValue(s.Pointer, out var d)) return true; // never opened or closed since the level loaded: as the save left it
            float t = Time.unscaledTime - d.since;
            return d.open ? t >= AfterOpenSeconds : t >= OpenGiveUpSeconds;
        }

        /// <summary>
        /// Whether the game is waiting for the melting tommy gun: its task starts listening for it only once Alice's
        /// mission-start dialogue is over, but the gun stands in the station from the start. Melted before then, nothing
        /// heard it and the chapter waited for it for ever (a softlock). The Interactable's OnInteracted event (its
        /// first field, at 0x38) holds the task's listener once it is there.
        /// </summary>
        private static bool Listened(CH3MeltingTommyGun fake)
        {
            try { return System.Runtime.InteropServices.Marshal.ReadIntPtr(fake.Pointer, 0x38) != IntPtr.Zero; }
            catch { return true; }
        }

        /// <summary>The melting tommy gun is out where it can be seen: active, its door open and it drawn.</summary>
        private static bool FakeShown(CH3WeaponStation s, CH3MeltingTommyGun fake)
        {
            if (fake == null || !fake.Active || !((Component)fake).gameObject.activeInHierarchy || !DoorOpen(s) || !Listened(fake)) return false;
            bool drawn = false;
            var parts = fake.m_RenderObjects;
            if (parts != null && parts.Length > 0) { foreach (var r in parts) if (r != null && r.enabled && r.gameObject.activeInHierarchy) { drawn = true; break; } }
            else foreach (var r in ((Component)fake).GetComponentsInChildren<Renderer>()) if (r.enabled && r.TryCast<ParticleSystemRenderer>() == null) { drawn = true; break; }
            return drawn;
        }

        /// <summary>For tests: one look at whether the player has walked up to the melting tommy gun.</summary>
        internal static void DebugWalkUp(float ws) { _walkUpWait = 0f; TryWalkUpToFake(ws); }

        internal static string DebugFake()
        {
            foreach (var s in Stations)
                try
                {
                    var f = s.m_TommyGunFake;
                    bool known = Doors.TryGetValue(s.Pointer, out var d);
                    return $"listened={(f != null && Listened(f))} door {(known ? (d.since == float.MaxValue ? "closing/closed" : $"{(d.open ? "opened" : "opening")} {Time.unscaledTime - d.since:F2}s ago") : "untouched")} doorOpen={DoorOpen(s)} fake active={f?.Active} shown={(f != null && ((Component)f).gameObject.activeInHierarchy)} reachable={FakeShown(s, f)}";
                }
                catch (Exception e) { return e.Message; }
            return "no station";
        }

        /// <summary>
        /// Walking up to the melting tommy gun plays its moment, as reaching for it would. It can't be taken, and the
        /// chapter waits for it, so nothing may leave it unreachable (a weapon in the hand, a cubby the hand can't reach).
        /// </summary>
        private static void TryWalkUpToFake(float ws)
        {
            if (Stations.Count == 0) return;
            _walkUpWait -= Time.unscaledDeltaTime;
            if (_walkUpWait > 0f) return;
            _walkUpWait = 0.2f;
            Vector3 head;
            try { var p = GameManager.Instance?.Player; if (p == null) return; head = ((Component)p).transform.position; } // the body: the head follows it
            catch { return; }
            float reach = WalkUpMetres * ws;
            foreach (var s in Stations)
            {
                try
                {
                    var fake = s.m_TommyGunFake;
                    if (fake == null || fake.isInteracted || !FakeShown(s, fake)) continue;
                    bool near = false;
                    // Its collider, not its renderers: the ink particles report empty bounds at the world's origin.
                    foreach (var c in ((Component)fake).GetComponentsInChildren<Collider>())
                    {
                        if (!c.enabled) continue;
                        var b = c.bounds;
                        var flat = new Vector3(head.x, Mathf.Clamp(head.y, b.min.y, b.max.y), head.z); // height doesn't matter
                        if (b.SqrDistance(flat) <= reach * reach) { near = true; break; }
                    }
                    if (!near) continue;
                    ModLog.Msg("[VR] Walked up to the melting tommy gun: playing its moment.");
                    VRInput.Haptic(VRRig.Dominant, 0.04f, 0.7f);
                    AllowInteract = true;
                    try { fake.Interact(); }
                    finally { AllowInteract = false; }
                    return;
                }
                catch { /* gone */ }
            }
        }

        public static void OnSceneUnloaded()
        {
            Stations.RemoveAll(s => { try { return s == null || ((Component)s).gameObject == null; } catch { return true; } });
            FakeIds.Clear();
            Doors.Clear();
            foreach (var s in Stations) try { if (s.m_TommyGunFake != null) FakeIds.Add(s.m_TommyGunFake.Pointer); } catch { /* gone */ }
            Pickups.RemoveAll(w => !Alive(w));
            PickupIds.Clear();
            foreach (var w in Pickups)
                try { if (w.m_Interaction != null) PickupIds.Add(w.m_Interaction.Pointer); } catch { /* destroyed */ }
        }

        private static bool Alive(BaseWeapon w)
        {
            try { return w != null && ((Component)w).gameObject != null; } catch { return false; }
        }

        public static void Attach(PlayerController player)
        {
            try
            {
                _weaponParent = player.WeaponParent;
                if (_weaponParent == null) return;

                if (_mount == null) _mount = new GameObject("BendyVR_WeaponMount").transform;
                _mount.SetParent(VRRig.DominantHand, false);
                // Grip offset for weapons that stay in the hand: handle in the palm, barrel forward.
                _mount.localPosition = VRConfig.ParseVector(VRConfig.WeaponOffset.Value, new Vector3(0, -0.02f, 0.05f));
                _mount.localRotation = Quaternion.Euler(VRConfig.ParseVector(VRConfig.WeaponRotation.Value, new Vector3(-60f, 0, 0)));
                OnWorldScaleChanged();

                _origParent = _weaponParent.parent;
                _origLocalPos = _weaponParent.localPosition;
                _origLocalRot = _weaponParent.localRotation;
                _weaponParent.SetParent(_mount, false);
                _weaponParent.localPosition = Vector3.zero;
                _weaponParent.localRotation = Quaternion.identity;
            }
            catch (Exception e) { ModLog.Warning($"[VR] Weapon attach failed: {e.Message}"); }
        }

        /// <summary>The hand is scaled with the rig; undo that for the weapon so it keeps its game size.</summary>
        public static void OnWorldScaleChanged()
        {
            if (_mount != null) _mount.localScale = Vector3.one / Mathf.Max(0.01f, VRRig.WorldScale);
        }

        /// <summary>Returns the weapon to the player so it is destroyed with its scene, not kept by our rig.</summary>
        public static void Detach()
        {
            ClearMelee();
            if (_weaponParent == null) return;
            bool restored = false;
            try
            {
                if (_origParent != null && _origParent.gameObject != null)
                {
                    _weaponParent.SetParent(_origParent, false);
                    _weaponParent.localPosition = _origLocalPos;
                    _weaponParent.localRotation = _origLocalRot;
                    restored = true;
                }
            }
            catch { restored = false; }
            if (!restored)
            {
                try { UnityEngine.Object.Destroy(_weaponParent.gameObject); } catch { /* already gone */ }
            }
            _weaponParent = null;
            _origParent = null;
        }

        /// <summary>Weapon models are drawn by a separate overlay camera; fold its layers into the eye camera.</summary>
        public static void MergeWeaponCamera()
        {
            try
            {
                var gc = GameManager.Instance?.GameCamera;
                if (gc == null) return;
                var wc = gc.WeaponCamera;
                if (wc == null) return;
                if (_weaponCam != wc)
                {
                    _weaponCam = wc;
                    _weaponMask = wc.cullingMask;
                }
                wc.enabled = false;
                var main = gc.Camera;
                if (main != null) main.cullingMask |= _weaponMask & ~(1 << VRUI.UiLayer);
            }
            catch { /* ignore */ }
        }

        // ------------------------------------------------------------------ per frame

        public static void Update()
        {
            if (VRRig.Mode != RigMode.Game) return;
            if (_weaponParent == null)
            {
                // The holder went with its scene or the story: whichever hand held the weapon is free again.
                if (_melee != null || _hand >= 0) ClearMelee();
                return;
            }
            float dt = Time.unscaledDeltaTime, ws = VRRig.WorldScale;
            TryWalkUpToFake(ws);
            _strikeWait -= dt;
            _whooshWait -= dt;

            var current = CurrentMelee();
            if (current != null && !Shown(current)) current = null; // taken away or broken: it is gone from the hand
            if (current == null)
            {
                if (_melee != null || _hand >= 0) ClearMelee();
                if (!VRUI.LaserActive) TryPickUp(ws);
                return;
            }
            if (_melee == null || _melee.Pointer != current.Pointer) BeginMelee(current);
            // Reaching for another weapon while carrying one swaps them, as the game does.
            if (!VRUI.LaserActive && TryPickUp(ws, current)) return;
            if (_profile == null || _meshT == null || !_meshT.gameObject.activeInHierarchy)
            {
                // Nothing left to hold (the axe broke apart): free the hand rather than keep it hidden.
                if (_hand >= 0) { ReleaseHand(); _state = State.None; }
                return;
            }
            if (TryCatch(ws)) return;
            if (TryShoulderGrab(ws) && !GunHeld) return;

            switch (_state)
            {
                case State.Held: UpdateHeld(dt, ws); break;
                case State.Flying: UpdateFlying(dt, ws); break;
                case State.Returning: UpdateReturning(dt, ws); break;
                case State.Holstered: UpdateHolstered(ws); break;
            }
        }

        private static bool Shown(BaseWeapon w)
        {
            try { return ((Component)w).gameObject.activeInHierarchy; } catch { return false; }
        }

        private static BaseWeapon CurrentMelee()
        {
            try
            {
                var go = GameManager.Instance?.Player?.WeaponGameObject;
                if (go == null) return null;
                var melee = go.GetComponent<MeleeWeapon>();
                if (melee != null) return melee;
                return go.GetComponent<GunWeapon>();
            }
            catch { return null; }
        }

        private static bool Free(Hand hand) =>
            !VRSeeingTool.IsHolding(hand) && !VRValves.IsHolding(hand) && !VRHingedLids.IsHolding(hand) && !VRRegularInteractables.IsHolding(hand)
            && !VRItemDock.IsHolding(hand) && !VRLevers.IsHolding(hand) && !VRDoors.IsHolding(hand) && !VRDarts.IsHolding(hand) && !VRSlides.IsHolding(hand)
            && !VRGunMag.IsHolding(hand);

        private static bool TryPickUp(float ws, BaseWeapon carried = null)
        {
            for (int h = 0; h < 2; h++)
            {
                var hand = (Hand)h;
                var s = VRInput.Get(hand);
                if (!s.GripDown || !s.PoseValid || !Free(hand)) continue;
                if (carried != null && (_hand == h || _support == h)) continue; // that hand holds the weapon we have
                var palm = VRHandPhysics.Palm(hand);
                if (Stations.Count > 0 && TryTakeFake(hand, palm, ws)) return true;
                foreach (var w in Pickups)
                {
                    try
                    {
                        if (!Alive(w) || w.m_Interaction == null || !w.m_Interaction.Active || !((Component)w).gameObject.activeInHierarchy) continue;
                        if (carried != null && w.Pointer == carried.Pointer) continue;
                        // Within reach, or pointed at: Alice's station hands weapons out from a cubby, and a weapon
                        // lying about (chapter 4's axe) is taken the same way from where you stand.
                        if (!InReach(w, palm, GrabMetres * ws) && !Aimed(w, hand, ws)) continue;

                        if (carried != null) ClearMelee(); // let go of the one we have; the game puts it down
                        _pendingHand = h;
                        VRInput.Haptic(hand, 0.04f, 0.7f);
                        AllowInteract = true;
                        try { w.m_Interaction.Interact(); }
                        finally { AllowInteract = false; }
                        return true;
                    }
                    catch (Exception e) { ModLog.Warning($"[VR] Weapon pickup: {e.Message}"); }
                }
            }
            return false;
        }

        /// <summary>The weapon in the hand goes into the dropbox: the hand lets go, and what the game hands back goes on the back.</summary>
        internal static void LetGoForDropbox()
        {
            ClearMelee();
            _pendingHand = -1;
        }

        /// <summary>For tests: reaches for a weapon with the given hand as a grip would, carrying or not.</summary>
        internal static string DebugReachFor(MeleeWeapon w, Hand hand)
        {
            var current = CurrentMelee();
            if (current != null && (_melee == null || _melee.Pointer != current.Pointer)) BeginMelee(current);
            if (current != null) ClearMelee();
            _pendingHand = (int)hand;
            AllowInteract = true;
            try { w.m_Interaction.Interact(); }
            finally { AllowInteract = false; }
            return $"was carrying {(current != null ? current.name : "nothing")}";
        }

        internal static string DebugCarried
        {
            get { var c = CurrentMelee(); return c != null ? c.name : "nothing"; }
        }

        private static bool InReach(BaseWeapon w, Vector3 palm, float reach)
        {
            foreach (var r in ((Component)w).GetComponentsInChildren<Renderer>())
                if (r.enabled && r.bounds.SqrDistance(palm) <= reach * reach) return true;
            return false;
        }

        private static void BeginMelee(BaseWeapon weapon)
        {
            ReleaseHand();
            _melee = weapon;
            _gun = weapon.TryCast<GunWeapon>();
            _placedByHand = true;
            FindMesh(weapon);
            _tipValid = false;
            if (_gun != null && _meshT != null) VRGunMag.Begin(_gun, _meshT);
            if (_pendingHand >= 0) Take((Hand)_pendingHand);
            else
            {
                // Handed over by the story rather than picked up: it goes straight over the shoulder.
                _state = State.Returning;
                _gripPos = _meshT != null ? _meshT.position : VRRig.Head.position;
                _flyRot = _meshT != null ? _meshT.rotation : Quaternion.identity;
            }
            _pendingHand = -1;
        }

        private static void ClearMelee()
        {
            ReleaseHand();
            SetVisible(true);
            if (_gun != null) VRGunMag.End();
            _melee = null;
            _gun = null;
            _profile = null;
            _meshT = null;
            _renderers = new Renderer[0];
            _state = State.None;
            _pendingHand = -1;
            if (!_placedByHand || _weaponParent == null) return;
            _placedByHand = false;
            try { _weaponParent.localPosition = Vector3.zero; _weaponParent.localRotation = Quaternion.identity; }
            catch { /* destroyed */ }
        }

        private static void ReleaseHand()
        {
            if (_hand >= 0) VRHands.SetHidden((Hand)_hand, false);
            _hand = -1;
            ReleaseSupport();
        }

        private static void ReleaseSupport()
        {
            if (_support >= 0) VRHands.SetHidden((Hand)_support, false);
            _support = -1;
        }

        /// <param name="keepGrip">Passing it between hands: it stays exactly where it was taken hold of.</param>
        private static void Take(Hand hand, bool keepGrip = false)
        {
            if (!keepGrip)
            {
                _gripOffset = Vector3.zero;
                _gripTurn = Quaternion.identity;
            }
            ReleaseHand();
            _hand = (int)hand;
            LastHand = hand;
            _state = State.Held;
            Motion.Clear();
            _tipValid = false;
            _heldValid = false;
            ResetKick();
            SetVisible(true);
            VRHands.SetHidden(hand, true);
            VRInput.Haptic(hand, 0.05f, 0.8f);
        }

        // ------------------------------------------------------------------ in the hand

        private static void UpdateHeld(float dt, float ws)
        {
            if (_gun != null) { UpdateGunHeld(dt, ws); return; }
            var hand = (Hand)_hand;
            var s = VRInput.Get(hand);
            HandFrame(hand, out var palm, out var handle, out var blade);
            var normal = HeldRotation(handle, blade);
            var rotation = normal * _gripTurn;
            palm += normal * _gripOffset;
            Place(SolveCollision(palm, rotation, dt, ws), rotation);

            Motion.Add(palm);

            if (!VRUI.LaserActive)
            {
                // Passing it to the other hand.
                var otherHand = hand == Hand.Left ? Hand.Right : Hand.Left;
                var other = VRInput.Get(otherHand);
                if (other.GripDown && other.PoseValid && Free(otherHand)
                    && Vector3.Distance(VRHandPhysics.Palm(otherHand), palm) <= GrabMetres * ws * 2f)
                {
                    HandFrame(otherHand, out var newPalm, out var newHandle, out var newBlade);
                    var inverse = Quaternion.Inverse(HeldRotation(newHandle, newBlade));
                    _gripTurn = inverse * _heldRot;
                    _gripOffset = inverse * (_heldGrip - newPalm);
                    Take(otherHand, keepGrip: true);
                    return;
                }
                if (!s.Grip || !s.PoseValid) { Throw(palm); return; }
                CheckStrike(hand, palm, rotation, dt, ws);
                if (_melee != null && _profile != null && _profile.Points.Length > 0)
                    VRChapter3Tasks.WeaponAt(HeldPoint(palm, rotation, _profile.Points[0]), _melee.TryCast<MeleeWeapon>(), hand);
            }
            else _tipValid = false;
        }

        /// <summary>
        /// Any part of the weapon striking something during a real swing is a hit. The swing is measured relative to the
        /// player, so walking around with the weapon never counts as swinging it.
        /// </summary>
        private static Vector3[] StrikePoints => _profile.StrikePoints ?? _profile.Points;
        private static float StrikeRadius(int i, float ws) => (i < _profile.HeadCount ? HeadRadiusMetres : BodyRadiusMetres) * ws;

        private static void CheckStrike(Hand hand, Vector3 grip, Quaternion rotation, float dt, float ws)
        {
            var points = StrikePoints;
            var tipLocal = VRRig.Origin.InverseTransformPoint(HeldPoint(grip, rotation, _profile.Tip)); // real metres
            if (!_tipValid || _lastPoints.Length != points.Length)
            {
                _lastPoints = new Vector3[points.Length];
                for (int i = 0; i < points.Length; i++) _lastPoints[i] = HeldPoint(grip, rotation, points[i]);
                _lastTipLocal = tipLocal;
                _swingTravel = 0f;
                _tipValid = true;
                return;
            }

            float moved = (tipLocal - _lastTipLocal).magnitude;
            float speed = dt > 1e-4f ? moved / dt : 0f;
            _lastTipLocal = tipLocal;
            _swingTravel = speed >= SwingSpeedMetres ? _swingTravel + moved : 0f;

            if (speed >= WhooshSpeedMetres && _swingTravel >= WhooshTravelMetres && _whooshWait <= 0f)
            {
                _whooshWait = WhooshCooldown;
                try { _melee.HandleSwingBegin(); } catch { /* only the sound */ }
            }

            bool swinging = speed >= StrikeSpeedMetres && _swingTravel >= StrikeTravelMetres && _strikeWait <= 0f;
            bool struck = false;
            RaycastHit best = default;
            int mask = ~_melee.m_IgnoreLayers.value;
            if (swinging) RevealRising(grip, ws);
            for (int i = 0; i < points.Length; i++)
            {
                var now = HeldPoint(grip, rotation, points[i]);
                var from = _lastPoints[i];
                _lastPoints[i] = now;
                if (!swinging) continue;

                var step = now - from;
                float distance = step.magnitude;
                if (distance < 1e-5f) continue;
                float radius = StrikeRadius(i, ws);
                if (Physics.SphereCast(from, radius, step / distance, out var hit, distance, mask) && (!struck || hit.distance < best.distance))
                {
                    best = hit;
                    struck = true;
                }
            }
            if (swinging && !struck && Revealed.Count > 0)
                for (int i = 0; i < points.Length && !struck; i++)
                    if (StruckRevealed(_lastPoints[i], StrikeRadius(i, ws), out var inside)) { best = inside; struck = true; }
            HideRising();
            if (!struck) return;

            _strikeWait = StrikeCooldown;
            _swingTravel = 0f;
            VRInput.Haptic(hand, 0.08f, 1f);
            ApplyHit(best);
        }

        /// <summary>Where a point on the weapon would be for this grip, before anything solid stops it.</summary>
        private static Vector3 HeldPoint(Vector3 grip, Quaternion rotation, Vector3 point) =>
            grip + rotation * Vector3.Scale(point - _profile.Grip, _meshT.lossyScale);

        /// <summary>
        /// The weapon stops at solid geometry and slides along it, as carried items do. It rejoins the real hand if that
        /// gets far past a wall, and at enemies. Loose props in its way get knocked aside.
        /// </summary>
        private static Vector3 SolveCollision(Vector3 target, Quaternion rotation, float dt, float ws)
        {
            if (!_heldValid)
            {
                _heldValid = true;
                _heldGrip = target;
                _heldRot = rotation;
                return target;
            }

            var points = _profile.Points;
            float skin = ContactSkinMetres * ws;
            var solved = target;
            for (int pass = 0; pass < 2; pass++)
            {
                for (int i = 0; i < points.Length; i++)
                {
                    var from = HeldPoint(_heldGrip, _heldRot, points[i]);
                    var to = HeldPoint(solved, rotation, points[i]);
                    var step = to - from;
                    float distance = step.magnitude;
                    if (distance < 1e-5f) continue;
                    var direction = step / distance;
                    float radius = (i == 0 ? HeadRadiusMetres : BodyRadiusMetres) * ws;

                    if (pass == 0 && dt > 1e-4f && Physics.SphereCast(from, radius, direction, out var prop, distance, 1 << VRRegularInteractables.Layer, QueryTriggerInteraction.Ignore))
                        VRRegularInteractables.Knock(prop.collider, Vector3.ClampMagnitude(step / dt, MaxKnockMetres * ws));

                    // The world stops it, and so do enemies' bodies.
                    bool solid = Physics.SphereCast(from, radius, direction, out var hit, distance + skin, VRHandPhysics.WorldMask | VRRegularInteractables.EnemyMask, QueryTriggerInteraction.Ignore);
                    // An open door stands on the props' layer so the player can walk through it; it still stops the axe.
                    if (VRDoors.Count > 0 && VRDoors.CastDoors(from, direction, distance + skin, radius, out var doorHit)
                        && (!solid || doorHit.distance < hit.distance)) { hit = doorHit; solid = true; }
                    if (!solid) continue;
                    if (pass == 0 && dt > 1e-4f)
                    {
                        var swingVelocity = step / dt;
                        VRDoors.Strike(hit.collider, hit.point, swingVelocity);
                        VRHingedLids.Strike(hit.collider, hit.point, swingVelocity);
                    }
                    var contact = from + direction * Mathf.Max(0f, hit.distance - skin);
                    float push = Vector3.Dot(contact - to, hit.normal);
                    if (push > 0f) solved += hit.normal * push;
                }
            }

            // The seeing tool held in the other hand is solid to it too: the two bump rather than pass through.
            if (VRSeeingTool.HeldShape(out var toolA, out var toolB, out var toolRadius))
            {
                for (int pass = 0; pass < 2; pass++)
                    for (int i = 0; i < points.Length; i++)
                    {
                        var p = HeldPoint(solved, rotation, points[i]);
                        var ab = toolB - toolA;
                        float along = Mathf.Clamp01(Vector3.Dot(p - toolA, ab) / Mathf.Max(1e-6f, ab.sqrMagnitude));
                        var away = p - (toolA + ab * along);
                        float need = toolRadius + (i == 0 ? HeadRadiusMetres : BodyRadiusMetres) * ws;
                        float d = away.magnitude;
                        if (d >= need) continue;
                        var n = d > 1e-5f ? away / d : Vector3.Cross(ab, Vector3.up).normalized;
                        solved += n * (need - d);
                    }
            }

            float maxLag = MaxLagMetres * ws;
            if ((solved - target).sqrMagnitude > maxLag * maxLag) solved = target;
            _heldGrip = solved;
            _heldRot = rotation;
            return solved;
        }

        /// <summary>For tests: the held weapon put right through the middle of the held seeing tool; where it ends up.</summary>
        internal static string DebugBumpTool()
        {
            if (_profile == null || _meshT == null) return "no weapon";
            if (!VRSeeingTool.HeldShape(out var a, out var b, out var r)) return "the tool is not held";
            float ws = VRRig.WorldScale;
            var mid = (a + b) * 0.5f;
            var rot = _meshT.rotation;
            _heldValid = true; _heldGrip = mid; _heldRot = rot;
            var solved = SolveCollision(mid, rot, 0f, ws);
            float worst = float.MaxValue;
            for (int i = 0; i < _profile.Points.Length; i++)
            {
                var p = HeldPoint(solved, rot, _profile.Points[i]);
                var ab = b - a;
                float t = Mathf.Clamp01(Vector3.Dot(p - a, ab) / ab.sqrMagnitude);
                float gap = (p - (a + ab * t)).magnitude - r - (i == 0 ? HeadRadiusMetres : BodyRadiusMetres) * ws;
                worst = Mathf.Min(worst, gap);
            }
            return $"tool rod {(b - a).magnitude / ws:F2} m long, {r / ws:F3} m thick; the weapon put through it moved {(solved - mid).magnitude / ws:F2} m; " +
                   $"its nearest point now {worst / ws:F3} m clear (want >= -0.005)";
        }

        private static void ApplyHit(RaycastHit hit)
        {
            FinishRising(hit.collider);
            _strikeFrame = Time.frameCount;
            ClearAttackPrompt();
            try { _melee.OnRaycastHit(hit); }
            catch (Exception e) { ModLog.Warning($"[VR] Weapon hit: {e.Message}"); }
            VRHitMarks.AddNew(hit);
        }

        private static readonly List<CharacterController> Revealed = new List<CharacterController>();

        /// <summary>
        /// An ink enemy waiting in or rising out of the ink has its body switched off; only a zone in front of it is on,
        /// so a swing went straight through it. While the weapon is being swung, the bodies of those near it are
        /// switched on just for the strike test, so a blow through the body lands.
        /// </summary>
        internal static void RevealRising(Vector3 at, float ws)
        {
            Revealed.Clear();
            if (Searchers.Count == 0) return;
            float reach = RisingReachMetres * ws;
            for (int i = Searchers.Count - 1; i >= 0; i--)
            {
                var searcher = Searchers[i];
                try
                {
                    if (searcher == null || ((Component)searcher).gameObject == null) { Searchers.RemoveAt(i); continue; }
                    var t = ((Component)searcher).transform;
                    if ((t.position + Vector3.up * (1.2f * ws) - at).sqrMagnitude > reach * reach) continue;
                    var thought = searcher.CurrentThought;
                    if (!t.gameObject.activeInHierarchy) continue;
                    if (!Rising(thought) && !(thought == Ai.AiThought.DistanceActivation && StandingUp(t, ws))) continue;
                    var body = t.GetComponent<CharacterController>();
                    if (body == null || body.enabled) continue;
                    body.enabled = true;
                    Revealed.Add(body);
                }
                catch { Searchers.RemoveAt(i); }
            }
            if (Revealed.Count > 0) Physics.SyncTransforms(); // the bodies just switched on are where the enemies are now
        }

        /// <summary>
        /// Coming up out of the ink: the game starts the rise (Activate) and then waits it out (Wait, about a second)
        /// with the body still off; only then is it Idle with its body on. Measured in game.
        /// </summary>
        private static bool Rising(Ai.AiThought thought) =>
            thought == Ai.AiThought.Activate || thought == Ai.AiThought.Wait;

        /// <summary>Drawn standing out of the ink (not still under it), so a blow can find it.</summary>
        private static bool StandingUp(Transform t, float ws)
        {
            float top = float.MinValue;
            foreach (var r in t.GetComponentsInChildren<SkinnedMeshRenderer>())
                if (r.enabled) top = Mathf.Max(top, r.bounds.max.y);
            return top - t.position.y > 1f * ws;
        }

        /// <summary>
        /// A body switched on for this swing may already have the weapon inside it, and a sweep never reports what it
        /// starts in: the weapon touching it counts as the blow.
        /// </summary>
        private static bool StruckRevealed(Vector3 point, float radius, out RaycastHit hit)
        {
            hit = default;
            foreach (var body in Revealed)
            {
                try
                {
                    var b = body.bounds;
                    if (b.SqrDistance(point) > radius * radius) continue;
                    var toward = b.center - point;
                    if (toward.sqrMagnitude < 1e-6f) toward = Vector3.up;
                    var dir = toward.normalized;
                    float back = b.extents.magnitude + radius;
                    if (body.Raycast(new Ray(point - dir * back, dir), out hit, back * 3f)) return true;
                }
                catch { /* gone */ }
            }
            return false;
        }

        /// <summary>Every ink enemy the game has set up; the pool reuses them.</summary>
        private static readonly List<Ai.SearcherAi> Searchers = new List<Ai.SearcherAi>();

        internal static void RegisterSearcher(Ai.SearcherAi searcher)
        {
            if (searcher == null) return;
            foreach (var s in Searchers) if (s != null && s.Pointer == searcher.Pointer) return;
            Searchers.Add(searcher);
        }

        internal static void HideRising()
        {
            foreach (var body in Revealed)
            {
                try
                {
                    // Struck: the game now has it standing (and its body on). Otherwise back as it was.
                    var searcher = body.GetComponent<Ai.SearcherAi>();
                    var thought = searcher != null ? searcher.CurrentThought : Ai.AiThought.DistanceActivation;
                    if (thought == Ai.AiThought.DistanceActivation || Rising(thought)) body.enabled = false;
                }
                catch { /* gone */ }
            }
            Revealed.Clear();
        }

        private const float RisingReachMetres = 2.5f;
        internal static string DebugStanding(Transform t)
        {
            float top = float.MinValue; int n = 0;
            foreach (var r in t.GetComponentsInChildren<SkinnedMeshRenderer>()) { n++; if (r.enabled) top = Mathf.Max(top, r.bounds.max.y); }
            return $"skinned {n}, top {top - t.position.y:F1} above its feet, standing={StandingUp(t, VRRig.WorldScale)}";
        }

        internal static int DebugSearcherCount => Searchers.Count;
        /// <summary>For tests: picks a weapon up as a hand taking it would.</summary>
        internal static void DebugPickUp(Interactable i) { AllowInteract = true; try { i.Interact(); } finally { AllowInteract = false; } }
        internal static float DebugHeadRadius => HeadRadiusMetres * VRRig.WorldScale;

        internal static string DebugRevealed()
        {
            var sb = new System.Text.StringBuilder($"revealed {Revealed.Count}");
            foreach (var b in Revealed) sb.Append($" [on={b.enabled} height {b.height:F2} radius {b.radius:F2} centre {b.center:F2} bounds {b.bounds.size:F2} at {b.bounds.center:F1} layer {b.gameObject.layer}]");
            return sb.ToString();
        }

        /// <summary>For tests: a swing along this path, as a swing tests it, without cutting the rise short.</summary>
        internal static string DebugDrySwing(Vector3 from, Vector3 to, float radius)
        {
            RevealRising((from + to) * 0.5f, VRRig.WorldScale);
            int revealed = Revealed.Count;
            var step = to - from;
            bool hitSomething = Physics.SphereCast(from, radius, step.normalized, out var hit, step.magnitude, ~0, QueryTriggerInteraction.Ignore);
            string what = hitSomething ? hit.collider.name + " " + hit.collider.GetIl2CppType().Name : "nothing";
            bool inside = false;
            if (revealed > 0) inside = StruckRevealed((from + to) * 0.5f, radius, out _);
            HideRising();
            return $"revealed {revealed}, sweep strikes {what}, touching={inside}";
        }

        /// <summary>
        /// The game ignores hits on an ink enemy still rising out of the floor. In VR you can strike it then: its
        /// arrival is cut short, so the hit lands as it would on a standing enemy.
        /// </summary>
        internal static void FinishRising(Collider collider)
        {
            try
            {
                var searcher = collider != null ? collider.GetComponentInParent<Ai.SearcherAi>() : null;
                if (searcher == null) return;
                var thought = searcher.CurrentThought;
                var body = searcher.GetComponent<CharacterController>();
                // Waiting is also how it stands still elsewhere: only a rise (its body still off) is cut short.
                if (thought == Ai.AiThought.DistanceActivation || thought == Ai.AiThought.Activate
                    || (thought == Ai.AiThought.Wait && (body == null || !body.enabled || Revealed.Contains(body))))
                {
                    searcher.SetThought(Ai.AiThought.Idle);
                    if (body != null && !body.enabled) body.enabled = true; // standing now: its body takes this blow and the next
                }
            }
            catch (Exception e) { ModLog.Warning($"[VR] Rising searcher: {e.Message}"); }
        }

        private static void ClearAttackPrompt()
        {
            try
            {
                var gm = GameManager.Instance;
                var action = gm?.m_TutorialPopupController?.m_DataVO?.ActionRaw;
                if (action != null && action.Contains("ATTACK")) gm.HideTutorial();
            }
            catch (Exception e) { ModLog.Warning($"[VR] Attack prompt: {e.Message}"); }
        }

        // ------------------------------------------------------------------ thrown, and back over the shoulder

        private static void Throw(Vector3 palm)
        {
            var velocity = Motion.Velocity();
            _flyVelocity = velocity * ThrowBoost;
            _spinAxis = _meshT.rotation * Vector3.Cross(_profile.Handle, _profile.Blade);
            if (_gun != null) _gunSpin = ThrownSpin();
            _gripPos = palm;
            _flyRot = _meshT.rotation;
            _flyTime = 0f;
            _state = State.Flying;
            ReleaseHand();
        }

        private static void UpdateFlying(float dt, float ws)
        {
            _flyTime += dt;
            _flyVelocity += Physics.gravity * (ws * dt);
            Vector3 nextGrip;
            Quaternion nextRot;
            if (_gun != null)
            {
                // A gun turns about its own weight, as much as the hand turned it, and the air slows the turn a little.
                var offset = Vector3.Scale(_profile.Centre - _profile.Grip, _meshT.lossyScale);
                var centre = _gripPos + _flyRot * offset + _flyVelocity * dt;
                float speed = _gunSpin.magnitude;
                nextRot = speed > 1e-3f ? Quaternion.AngleAxis(speed * Mathf.Rad2Deg * dt, _gunSpin / speed) * _flyRot : _flyRot;
                _gunSpin *= Mathf.Exp(-0.8f * dt);
                nextGrip = centre - nextRot * offset;
            }
            else
            {
                nextGrip = _gripPos + _flyVelocity * dt;
                nextRot = Quaternion.AngleAxis(SpinDegrees * dt, _spinAxis) * _flyRot;
            }
            // Thrown into a dropbox waiting for a weapon: it goes in (before the box's own shape stops it).
            if (_gun == null && _profile != null
                && VRChapter3Tasks.ThrownInto(HeldPoint(_gripPos, _flyRot, _profile.Points[0]), HeldPoint(nextGrip, nextRot, _profile.Points[0])))
                return;
            RevealRising(nextGrip, ws);
            bool thrownHit = FindThrownHit(nextGrip, nextRot, ws, out var hit, out float along);
            // An ink enemy rising out of the floor: its body is what takes the blow, not the zone in front of it
            // (the game ignored that), and a sweep never finds a body the weapon is already inside.
            if (Revealed.Count > 0 && (!thrownHit || hit.collider.isTrigger))
            {
                var points = StrikePoints;
                for (int i = 0; i < points.Length; i++)
                {
                    float radius = StrikeRadius(i, ws) * 1.5f;
                    var at = HeldPoint(Vector3.Lerp(_gripPos, nextGrip, thrownHit ? along : 1f), nextRot, points[i]);
                    if (!StruckRevealed(at, radius, out var body)) continue;
                    hit = body;
                    thrownHit = true;
                    break;
                }
            }
            HideRising();
            if (thrownHit)
            {
                _gripPos = Vector3.Lerp(_gripPos, nextGrip, along);
                _flyRot = Quaternion.Slerp(_flyRot, nextRot, along);
                Place(_gripPos, _flyRot);
                VRRegularInteractables.Knock(hit.collider, _flyVelocity * 0.6f);
                VRHingedLids.Strike(hit.collider, hit.point, _flyVelocity);
                VRChapter3Tasks.Struck(hit.collider, _melee.TryCast<MeleeWeapon>());
                ApplyHit(hit);
                _state = State.Returning;
                return;
            }
            _gripPos = nextGrip;
            _flyRot = nextRot;
            Place(_gripPos, _flyRot);
            if (_flyTime >= FlightSeconds) _state = State.Returning;
        }

        /// <summary>Sweeps every part of the spinning weapon along this step of its flight and finds the first thing it touches.</summary>
        private static bool FindThrownHit(Vector3 nextGrip, Quaternion nextRot, float ws, out RaycastHit best, out float along)
        {
            best = default;
            along = 1f;
            bool found = false;
            int mask = ~_melee.m_IgnoreLayers.value | (1 << VRRegularInteractables.PassThroughLayer);
            var points = StrikePoints; // the whole weapon, as in the hand
            for (int i = 0; i < points.Length; i++)
            {
                var from = HeldPoint(_gripPos, _flyRot, points[i]);
                var step = HeldPoint(nextGrip, nextRot, points[i]) - from;
                float distance = step.magnitude;
                if (distance < 1e-5f) continue;
                var direction = step / distance;
                float radius = StrikeRadius(i, ws);

                bool solid = VRBoat.CastThrown(from, radius, direction, distance, mask, QueryTriggerInteraction.Ignore, out var hit);
                // Enemies can be hit through their trigger volumes, but the level's invisible event zones never stop the axe.
                if (VRBoat.CastThrown(from, radius, direction, distance, mask, QueryTriggerInteraction.Collide, out var zone)
                    && zone.collider.isTrigger && zone.collider.GetComponentInParent<Animator>() != null && (!solid || zone.distance < hit.distance))
                {
                    hit = zone;
                    solid = true;
                }
                if (!solid || hit.distance / distance >= along) continue;
                along = hit.distance / distance;
                best = hit;
                found = true;
            }
            return found;
        }

        private static void UpdateReturning(float dt, float ws)
        {
            HolsterPose(ws, out var target, out var rotation);
            _gripPos = Vector3.MoveTowards(_gripPos, target, ReturnSpeedMetres * ws * dt);
            _flyRot = Quaternion.RotateTowards(_flyRot, rotation, SpinDegrees * dt);
            Place(_gripPos, _flyRot);
            if ((_gripPos - target).sqrMagnitude > 0.0025f * ws * ws) return;
            _state = State.Holstered;
            SetVisible(false);
        }

        private static void UpdateHolstered(float ws)
        {
            HolsterPose(ws, out var pose, out var rotation);
            Place(pose, rotation);
        }

        /// <summary>Reaching over either shoulder always draws the weapon, wherever it has got to: it comes straight to the hand.</summary>
        private static bool TryShoulderGrab(float ws)
        {
            if (VRUI.LaserActive) return false;

            for (int h = 0; h < 2; h++)
            {
                var hand = (Hand)h;
                var s = VRInput.Get(hand);
                if (!s.PoseValid || (_state == State.Held && (_hand == h || _support == h))) { InZone[h] = false; continue; }
                var palm = VRHandPhysics.Palm(hand);
                bool inZone = VRHolster.Reached(hand, palm, InZone);
                if (inZone && s.GripDown && Free(hand))
                {
                    // The gun is in the other hand: the holster gives a magazine for it.
                    if (_gun != null && _state == State.Held) { if (VRGunMag.Active && VRGunMag.TakeMag(hand)) return true; continue; }
                    Take(hand);
                    return true;
                }
            }
            return false;
        }

        /// <summary>
        /// A thrown weapon, in flight or on its way back over the shoulder, is caught by a hand gripping as it passes
        /// (squeezed as it comes, or already held closed). The hand that just threw it gets a moment to let go first.
        /// </summary>
        private static bool TryCatch(float ws)
        {
            if ((_state != State.Flying && _state != State.Returning) || _profile == null || VRUI.LaserActive) return false;
            if (_state == State.Flying && _flyTime < 0.2f) return false;
            float reach = CatchMetres * ws;
            for (int h = 0; h < 2; h++)
            {
                var hand = (Hand)h;
                var s = VRInput.Get(hand);
                if (!s.PoseValid || !s.GripFresh() || !Free(hand)) continue; // squeezed as it comes, or just before
                var palm = VRHandPhysics.Palm(hand);
                foreach (var p in _profile.Points)
                {
                    if ((HeldPoint(_gripPos, _flyRot, p) - palm).sqrMagnitude > reach * reach) continue;
                    Take(hand);
                    VRInput.Haptic(hand, 0.06f, 0.9f);
                    return true;
                }
            }
            return false;
        }

        /// <summary>For tests: Alice's station items, and whether a hand pointing from here at each takes it.</summary>
        internal static string DebugStation(Vector3 from, float ws)
        {
            var sb = new System.Text.StringBuilder($"{Stations.Count} station(s); ");
            foreach (var s in Stations)
            {
                var names = new[] { "wrench", "ink tool", "plunger", "axe", "tommy gun", "melting tommy gun" };
                var comps = new Component[] { s.m_Wrench, s.m_InkTool, s.m_Plunger, s.m_Axe, s.m_TommyGun, s.m_TommyGunFake };
                for (int k = 0; k < names.Length; k++)
                {
                    var c = comps[k];
                    if (c == null) { sb.Append($"[{names[k]}: none] "); continue; }
                    Vector3 at = c.transform.position;
                    foreach (var r in c.GetComponentsInChildren<Renderer>()) { at = r.bounds.center; break; }
                    var dir = (at - from).normalized;
                    var wide = Quaternion.AngleAxis(25f, Vector3.up) * dir;
                    var w = c.TryCast<BaseWeapon>();
                    Interactable i = w != null ? w.m_Interaction : c.TryCast<Interactable>();
                    bool station = w != null ? FromStation(w) : FakeIds.Contains(c.Pointer);
                    sb.Append($"[{names[k]}: station item={station} grip only={(i != null && IsPickup(i))} pointed at={AimOff(c, from, dir, ws) <= AimSlackMetres * ws} pointed 25 degrees off={AimOff(c, from, wide, ws) <= AimSlackMetres * ws}] ");
                }
            }
            return sb.ToString();
        }

        private static void HolsterPose(float ws, out Vector3 position, out Quaternion rotation)
        {
            var head = VRRig.Head;
            VRHolster.FlatFacing(head, out var forward, out var right);
            position = head.position - (forward * 0.18f + Vector3.up * 0.3f) * ws;
            rotation = MeshRotation((Vector3.up - forward * 0.3f).normalized, right);
        }

        private static void SetVisible(bool visible)
        {
            foreach (var r in _renderers)
                try { if (r != null) r.enabled = visible; } catch { /* destroyed */ }
        }

        // ------------------------------------------------------------------ placing the model

        /// <summary>Hammer grip: the handle runs up through the fist, leaning forward, with the edge facing away from you.</summary>
        internal static void HandFrame(Hand hand, out Vector3 palm, out Vector3 handle, out Vector3 blade)
        {
            bool left = hand == Hand.Left;
            Vector3 finger = new Vector3(0f, -0.35f, 1f), across = new Vector3(left ? 0.3f : -0.3f, 1f, 0.4f);
            if (left ? VRInput.RefValidL : VRInput.RefValidR)
            {
                var refs = left ? VRInput.RefBonePosL : VRInput.RefBonePosR;
                finger = refs[MiddleKnuckle];
                across = refs[IndexKnuckle] - refs[PinkyKnuckle];
            }
            var t = VRHands.GetHandTransform(hand);
            var worldFinger = (t.rotation * finger).normalized;
            var worldAcross = t.rotation * across;
            GripAxes(worldFinger, worldAcross, out handle, out blade);

            var backOfHand = Vector3.Cross(worldFinger, worldAcross).normalized * (left ? -1f : 1f);
            palm = VRHandPhysics.Palm(hand) - (backOfHand * GripDepthMetres + worldFinger * GripBackMetres) * VRRig.WorldScale;
        }

        // OpenVR hand skeleton bones.
        private const int IndexKnuckle = 7, MiddleKnuckle = 12, PinkyKnuckle = 22;

        /// <summary>The handle runs across the palm, leaning slightly forward, with the edge in line with the forearm.</summary>
        private static void GripAxes(Vector3 finger, Vector3 across, out Vector3 handle, out Vector3 blade)
        {
            finger.Normalize();
            var up = Vector3.ProjectOnPlane(across, finger).normalized;
            handle = (up * 0.94f + finger * 0.34f).normalized;
            blade = Vector3.ProjectOnPlane(finger, handle).normalized;
        }

        private static Quaternion HeldRotation(Vector3 handle, Vector3 blade) => MeshRotation(handle, blade);

        private static Quaternion MeshRotation(Vector3 handle, Vector3 blade) =>
            Quaternion.LookRotation(handle, blade) * Quaternion.Inverse(Quaternion.LookRotation(_profile.Handle, _profile.Blade));

        /// <summary>Moves the weapon so that its grip point and orientation end up exactly here, whatever its animation is doing.</summary>
        private static void Place(Vector3 grip, Quaternion meshRotation)
        {
            var parent = _weaponParent;
            var relativeRot = Quaternion.Inverse(parent.rotation) * _meshT.rotation;
            var relativePos = parent.InverseTransformPoint(_meshT.position);
            var meshPos = grip - meshRotation * Vector3.Scale(_profile.Grip, _meshT.lossyScale);
            var parentRot = meshRotation * Quaternion.Inverse(relativeRot);
            parent.SetPositionAndRotation(meshPos - parentRot * Vector3.Scale(relativePos, parent.lossyScale), parentRot);
        }

        private static void FindMesh(BaseWeapon weapon)
        {
            _meshT = null;
            _profile = null;
            Mesh best = null;
            float bestSize = 0f;
            _renderers = ((Component)weapon).GetComponentsInChildren<Renderer>(true);
            foreach (var r in _renderers)
            {
                Mesh mesh = null;
                var filter = r.GetComponent<MeshFilter>();
                if (filter != null) mesh = filter.sharedMesh;
                var skinned = r.TryCast<SkinnedMeshRenderer>();
                if (skinned != null) mesh = skinned.sharedMesh;
                if (mesh == null) continue;
                float size = mesh.bounds.size.sqrMagnitude;
                if (size <= bestSize) continue;
                bestSize = size;
                best = mesh;
                _meshT = r.transform;
            }
            if (best != null) _profile = _gun != null ? GunProfile(_gun) : Measure(best, HeldByThinEnd(weapon, best));
        }

        /// <summary>
        /// The syringe's plunger end is the thicker one, so the shape alone reads it as the head and puts the needle in
        /// the fist. It is held by the plunger, needle out, and strikes with the needle.
        /// </summary>
        private static bool HeldByThinEnd(BaseWeapon weapon, Mesh mesh)
        {
            try
            {
                string n = (((Component)weapon).name + " " + mesh.name).ToLowerInvariant();
                return n.Contains("syringe") || n.Contains("inktool"); // the game calls it the ink tool
            }
            catch { return false; }
        }

        /// <summary>
        /// Reads the weapon's shape from its mesh: the longest axis is the handle, its thicker end is the head, and the
        /// deeper side of the head is the striking edge.
        /// </summary>
        // ------------------------------------------------------------------ guns

        /// <summary>
        /// A gun's shape, in its own space: the barrel runs along its bullets' direction and up is up. The tommy gun's
        /// pistol grip was measured off its model; any other gun is held a third of the way along, low down.
        /// </summary>
        private static Profile GunProfile(GunWeapon gun)
        {
            VRGuns.PassStandIns(gun);
            var gt = ((Component)gun).transform;
            var forward = Vector3.forward;
            var muzzle = Vector3.zero;
            bool hasMuzzle = false;
            try
            {
                if (gun.m_Bullets != null)
                {
                    var b = ((Component)gun.m_Bullets).transform;
                    forward = gt.InverseTransformDirection(b.forward).normalized;
                    muzzle = gt.InverseTransformPoint(b.position);
                    hasMuzzle = true;
                }
            }
            catch { /* the default */ }

            Vector3 grip, centre;
            Vector3[] points;
            if (gun.name.Contains("TommyGun"))
            {
                grip = new Vector3(-0.30f, 0.30f, -0.40f);
                centre = new Vector3(-0.30f, 0.50f, 0.10f); // between the drum and the grip
                var tip = new Vector3(-0.30f, 0.75f, 2.0f);
                points = new[]
                {
                    tip, new Vector3(-0.30f, 0.65f, 1.2f), VRGunMag.TommyDrumCentre, new Vector3(-0.30f, 0.75f, -0.2f),
                    grip, new Vector3(-0.30f, 0.35f, -1.75f), new Vector3(-0.30f, -0.2f, -1.8f),
                };
            }
            else
            {
                var b = new Bounds(); bool any = false;
                foreach (var r in _renderers)
                {
                    var mf = r.GetComponent<MeshFilter>();
                    if (mf == null || mf.sharedMesh == null) continue;
                    var mb = mf.sharedMesh.bounds;
                    for (int i = 0; i < 8; i++)
                    {
                        var corner = mb.center + Vector3.Scale(mb.extents, new Vector3((i & 1) == 0 ? -1 : 1, (i & 2) == 0 ? -1 : 1, (i & 4) == 0 ? -1 : 1));
                        var p = gt.InverseTransformPoint(r.transform.TransformPoint(corner));
                        if (!any) { b = new Bounds(p, Vector3.zero); any = true; } else b.Encapsulate(p);
                    }
                }
                grip = new Vector3(b.center.x, b.min.y + b.size.y * 0.35f, b.min.z + b.size.z * 0.35f);
                centre = b.center;
                var tip = hasMuzzle ? muzzle : new Vector3(b.center.x, b.center.y, b.max.z);
                points = new[] { tip, b.center, grip, new Vector3(b.center.x, b.center.y, b.min.z) };
            }

            Vector3 Local(Vector3 p) => _meshT.InverseTransformPoint(gt.TransformPoint(p));
            var profile = new Profile
            {
                Grip = Local(grip),
                Centre = Local(centre),
                Tip = Local(points[0]),
                Handle = _meshT.InverseTransformDirection(gt.TransformDirection(forward)).normalized,
            };
            var up = _meshT.InverseTransformDirection(gt.TransformDirection(Vector3.up));
            profile.Blade = Vector3.ProjectOnPlane(up, profile.Handle).normalized;
            profile.Points = new Vector3[points.Length];
            for (int i = 0; i < points.Length; i++) profile.Points[i] = Local(points[i]);
            return profile;
        }

        /// <summary>Where the hand holds a gun and which way it points: along the controller, as a pistol grip.</summary>
        private static void GunFrame(Hand hand, out Vector3 palm, out Vector3 forward, out Vector3 up)
        {
            VRHands.GetPointer(hand, out _, out var rot);
            forward = rot * Quaternion.Euler(GunPitchDegrees, 0f, 0f) * Vector3.forward;
            up = rot * Quaternion.Euler(GunPitchDegrees, 0f, 0f) * Vector3.up;
            palm = VRHandPhysics.Palm(hand);
        }

        private const float GunPitchDegrees = 0f;

        /// <summary>The gun in the hand: aimed by it, steadied by the other hand on its front, thrown when let go.</summary>
        private static void UpdateGunHeld(float dt, float ws)
        {
            var hand = (Hand)_hand;
            var s = VRInput.Get(hand);
            GunFrame(hand, out var palm, out var forward, out var up);
            up = Vector3.ProjectOnPlane(up, forward);
            if (up.sqrMagnitude < 1e-6f) up = Vector3.ProjectOnPlane(Vector3.up, forward);
            var rotation = MeshRotation(forward, up.normalized);
            if (_support >= 0)
            {
                var sh = (Hand)_support;
                var ss = VRInput.Get(sh);
                if (!ss.Grip) ReleaseSupport();
                else if (ss.PoseValid)
                {
                    // The front hand holds the front of the gun where it took hold: the barrel swings to follow it,
                    // turning about the grip. The grip hand still sets how the gun is rolled.
                    VRHands.GetPointer(sh, out _, out var frontRot);
                    Steady(ref rotation, palm, VRHandPhysics.Palm(sh), frontRot * Vector3.up, ws);
                }
            }

            UpdateKick(dt);
            var barrel = rotation * _profile.Handle;
            var top = rotation * _profile.Blade;
            var kicked = Quaternion.AngleAxis(_kickPitch, Vector3.Cross(barrel, top)) * Quaternion.AngleAxis(_kickYaw, top) * rotation;
            var kickedPalm = palm - barrel * (_kickBack * ws);
            Place(SolveCollision(kickedPalm, kicked, dt, ws), kicked);

            Motion.Add(palm, rotation);
            if (VRUI.LaserActive) return;

            var otherHand = hand == Hand.Left ? Hand.Right : Hand.Left;
            var other = VRInput.Get(otherHand);
            if (_support < 0 && other.GripDown && other.PoseValid && Free(otherHand))
            {
                var at = VRHandPhysics.Palm(otherHand);
                if (NearGun(at, ws))
                {
                    if (Vector3.Dot(at - palm, rotation * _profile.Handle) > SteadyMetres * ws)
                    {
                        _support = (int)otherHand;
                        // Where on the gun it took hold, kept so the gun stays in that spot in the hand.
                        var scale = _meshT.lossyScale;
                        var local = Quaternion.Inverse(rotation) * (at - palm);
                        _supportLocal = _profile.Grip + new Vector3(local.x / scale.x, local.y / scale.y, local.z / scale.z);
                        VRHands.SetHidden(otherHand, true);
                        VRInput.Haptic(otherHand, 0.04f, 0.6f);
                    }
                    else { Take(otherHand); return; } // taken by its grip: it changes hands
                }
            }

            if (!s.Grip || !s.PoseValid)
            {
                // Let go with the steadying hand still on it: that hand keeps it. Otherwise it is thrown.
                if (_support >= 0) { var keep = (Hand)_support; _support = -1; Take(keep); return; }
                Throw(palm);
                return;
            }
            // The off hand's lower face button drops it too (Touch X, Index A): the main hand's is jump.
            if (s.SecondaryDown || s.MagazineDown || (s.PrimaryDown && hand != VRRig.Dominant)) VRGunMag.Eject(hand);
        }

        /// <summary>
        /// The front hand has the front of the gun: the spot it took hold of follows it wherever it goes, however far,
        /// the gun turning about the grip. The two hands share how it is rolled.
        /// </summary>
        private static bool Steady(ref Quaternion rotation, Vector3 palm, Vector3 front, Vector3 frontUp, float ws)
        {
            var toHand = front - palm;
            if (toHand.sqrMagnitude <= 1e-6f * ws * ws) return false; // both hands in one spot: nothing to aim by
            var offset = Vector3.Scale(_supportLocal - _profile.Grip, _meshT.lossyScale);
            rotation = Quaternion.FromToRotation(rotation * offset, toHand) * rotation;
            // Roll: halfway between the grip hand's and the front hand's.
            var axis = toHand.normalized;
            var top = Vector3.ProjectOnPlane(rotation * _profile.Blade, axis);
            var theirs = Vector3.ProjectOnPlane(frontUp, axis);
            if (top.sqrMagnitude > 1e-6f && theirs.sqrMagnitude > 1e-6f && Vector3.Dot(top, theirs) > -0.5f)
                rotation = Quaternion.AngleAxis(Vector3.SignedAngle(top, theirs, axis) * 0.5f, axis) * rotation;
            rotation = Quaternion.FromToRotation(rotation * offset, toHand) * rotation; // the held spot back on the line
            return true;
        }

        /// <summary>For tests: the front hand takes hold this far along the barrel, then moves; where does the barrel point?</summary>
        internal static string DebugSteady(Vector3 palm, Vector3 forward, Vector3 up, float alongMetres, Vector3 frontMovedTo)
        {
            if (_gun == null || _profile == null) return "no gun";
            float ws = VRRig.WorldScale;
            var rotation = MeshRotation(forward, up);
            var at = palm + forward * (alongMetres * ws) - up * (0.05f * ws);
            var scale = _meshT.lossyScale;
            var local = Quaternion.Inverse(rotation) * (at - palm);
            _supportLocal = _profile.Grip + new Vector3(local.x / scale.x, local.y / scale.y, local.z / scale.z);
            var r = rotation;
            bool ok = Steady(ref r, palm, frontMovedTo, up, ws);
            var held = HeldPoint(palm, r, _supportLocal);
            var line = Vector3.Cross((held - palm).normalized, (frontMovedTo - palm).normalized).magnitude;
            return $"steadied={ok}; the held spot is {line:F3} off the line to the hand (want 0); barrel turned {Vector3.Angle(rotation * _profile.Handle, r * _profile.Handle):F1} degrees";
        }

        /// <summary>For tests: one shot's kick, stepped at 90 frames a second.</summary>
        internal static string DebugKick(bool twoHands)
        {
            if (_gun == null) return "no gun";
            int keepHand = _hand, keepSupport = _support;
            var keepState = _state;
            _hand = 1; _state = State.Held; _support = twoHands ? 0 : -1;
            ResetKick();
            Kick();
            float peakPitch = 0f, peakBack = 0f, peakAt = 0f;
            for (int i = 1; i <= 90; i++)
            {
                UpdateKick(1f / 90f);
                if (_kickPitch > peakPitch) { peakPitch = _kickPitch; peakAt = i / 90f; }
                peakBack = Mathf.Max(peakBack, _kickBack);
            }
            string r = $"{(twoHands ? "two hands" : "one hand")}: up {peakPitch:F1} degrees at {peakAt * 1000f:F0} ms, back {peakBack * 100f:F1} cm, after a second {_kickPitch:F2} degrees";
            ResetKick();
            _hand = keepHand; _support = keepSupport; _state = keepState;
            return r;
        }

        /// <summary>For tests: thrown with a turn; does it turn about its middle, and how far is it from a clean arc?</summary>
        internal static string DebugThrowGun(Vector3 palm, Quaternion rot, Vector3 velocity, Vector3 spinRadians)
        {
            if (_gun == null || _profile == null) return "no gun";
            float ws = VRRig.WorldScale;
            var offset = Vector3.Scale(_profile.Centre - _profile.Grip, _meshT.lossyScale);
            _gripPos = palm; _flyRot = rot; _flyVelocity = velocity; _gunSpin = spinRadians; _flyTime = 0f;
            var c0 = palm + rot * offset;
            var v0 = velocity;
            float worst = 0f; float t = 0f; const float dt = 1f / 90f;
            float turned = 0f;
            for (int i = 0; i < 30; i++)
            {
                var before = _flyRot;
                // Flight with no hits: the same steps UpdateFlying takes.
                _flyVelocity += Physics.gravity * (ws * dt);
                var centre = _gripPos + _flyRot * offset + _flyVelocity * dt;
                float speed = _gunSpin.magnitude;
                var nextRot = speed > 1e-3f ? Quaternion.AngleAxis(speed * Mathf.Rad2Deg * dt, _gunSpin / speed) * _flyRot : _flyRot;
                _gunSpin *= Mathf.Exp(-0.8f * dt);
                _gripPos = centre - nextRot * offset;
                _flyRot = nextRot;
                t += dt;
                turned += Quaternion.Angle(before, _flyRot);
                var ideal = c0 + v0 * t + Physics.gravity * (ws * 0.5f * t * (t + dt));
                worst = Mathf.Max(worst, Vector3.Distance(_gripPos + _flyRot * offset, ideal) / ws);
            }
            return $"middle strays {worst * 100f:F1} cm from a clean arc (want ~0); turned {turned:F0} degrees in a third of a second";
        }

        /// <summary>A shot: the gun jumps back and up in the hand, and both hands feel it.</summary>
        public static void Kick()
        {
            if (!GunHeld) return;
            bool two = _support >= 0;
            float omega = Mathf.Sqrt(KickSpring);
            const float e = 2.71828f; // a critically damped spring kicked this hard peaks at the amounts asked
            _kickPitchV += (two ? KickPitchSteadied : KickPitchDegrees) * omega * e * UnityEngine.Random.Range(0.8f, 1.15f);
            _kickBackV += (two ? KickBackSteadied : KickBackMetres) * omega * e;
            _kickYawV += UnityEngine.Random.Range(-1f, 1f) * (two ? 0.6f : 1.8f) * omega * e;
            try
            {
                VRInput.Haptic((Hand)_hand, 0.045f, 1f);
                if (two) VRInput.Haptic((Hand)_support, 0.035f, 0.6f);
            }
            catch { /* no headset */ }
            VRGunFlash.Flash();
        }

        private static void UpdateKick(float dt)
        {
            float omega = Mathf.Sqrt(KickSpring), damp = 2f * omega;
            dt = Mathf.Min(dt, 0.05f);
            Spring(ref _kickPitch, ref _kickPitchV, omega, damp, dt);
            Spring(ref _kickBack, ref _kickBackV, omega, damp, dt);
            Spring(ref _kickYaw, ref _kickYawV, omega, damp, dt);
            _kickPitch = Mathf.Clamp(_kickPitch, -8f, 40f);
            _kickBack = Mathf.Clamp(_kickBack, -0.05f, 0.18f);
            _kickYaw = Mathf.Clamp(_kickYaw, -6f, 6f);
        }

        private static void Spring(ref float x, ref float v, float omega, float damp, float dt)
        {
            // Two half steps keep a stiff spring stable at low frame rates.
            for (int i = 0; i < 2; i++)
            {
                float h = dt * 0.5f;
                v += (-omega * omega * x - damp * v) * h;
                x += v * h;
            }
        }

        private static void ResetKick() => _kickPitch = _kickPitchV = _kickBack = _kickBackV = _kickYaw = _kickYawV = 0f;

        /// <summary>How fast, and about what, the hand was turning the gun as it let go.</summary>
        private static Vector3 ThrownSpin()
        {
            return Motion.Spin(9f); // about one and a half turns a second at most
        }

        /// <summary>A hand close enough to any part of the gun to take hold of it.</summary>
        private static bool NearGun(Vector3 point, float ws)
        {
            float reach = GrabMetres * ws * 1.2f;
            foreach (var p in _profile.Points)
                if ((HeldPoint(_heldGrip, _heldRot, p) - point).sqrMagnitude <= reach * reach) return true;
            return false;
        }

        /// <summary>For tests: reaches for a gun with this hand as a grip would.</summary>
        internal static string DebugTakeGun(GunWeapon gun, Hand hand)
        {
            if (gun.m_Interaction == null) return "no pickup";
            bool registered = IsPickup(gun.m_Interaction);
            _pendingHand = (int)hand;
            AllowInteract = true;
            try { gun.m_Interaction.Interact(); }
            finally { AllowInteract = false; }
            var current = CurrentMelee();
            if (current != null && (_melee == null || _melee.Pointer != current.Pointer)) BeginMelee(current);
            return $"pickup registered={registered}; now out: {(current != null ? current.name : "nothing")}, held={GunHeld} in {(_hand >= 0 ? ((Hand)_hand).ToString() : "-")}";
        }

        /// <summary>For tests: the gun held in a stand-in hand pointing this way.</summary>
        internal static string DebugHoldGun(Vector3 palm, Vector3 forward, Vector3 up)
        {
            var current = CurrentMelee();
            if (current == null) return "no weapon out";
            if (_melee == null || _melee.Pointer != current.Pointer) BeginMelee(current);
            if (_gun == null || _profile == null) return "not a gun";
            var rotation = MeshRotation(forward, up);
            for (int i = 0; i < 3; i++) Place(palm, rotation);
            GunMuzzle(out var muzzle, out var dir);
            string look = "";
            foreach (var r in _renderers)
            {
                if (r == null) continue;
                r.gameObject.layer = 0; // so a test camera sees it
                look += $"[{r.name} on={r.enabled} shown={r.gameObject.activeInHierarchy} {Vector3.Distance(r.bounds.center, palm) / VRRig.WorldScale:F2} m from the palm, {r.bounds.size.magnitude / VRRig.WorldScale:F2} m across] ";
            }
            return look + $"mesh {_meshT.name} grip {_profile.Grip:F2} barrel {_profile.Handle:F2}; muzzle {Vector3.Distance(muzzle, palm) / VRRig.WorldScale:F2} m from the palm, points {Vector3.Angle(dir, forward):F0} degrees off the hand";
        }

        private static void GunMuzzle(out Vector3 at, out Vector3 dir)
        {
            at = Vector3.zero; dir = Vector3.forward;
            if (_gun != null) VRGuns.Muzzle(_gun, out at, out dir);
        }

        private static Profile Measure(Mesh mesh, bool flip = false)
        {
            var bounds = mesh.bounds;
            var size = bounds.size;
            int along = size.x >= size.y && size.x >= size.z ? 0 : size.y >= size.z ? 1 : 2;
            int a = (along + 1) % 3, b = (along + 2) % 3;
            float low = bounds.min[along], length = Mathf.Max(1e-4f, size[along]);

            float centreA = bounds.center[a], centreB = bounds.center[b];
            bool headHigh = true;
            var verts = mesh.isReadable ? mesh.vertices : null;
            int blade = size[a] >= size[b] ? a : b;
            float side = 1f, reach = size[blade] * 0.5f, backReach = reach;

            if (verts != null && verts.Length > 0)
            {
                float sumA = 0f, sumB = 0f, lowRadius = 0f, highRadius = 0f;
                int count = 0;
                for (int i = 0; i < verts.Length; i++)
                {
                    float t = (verts[i][along] - low) / length;
                    if (t < 0.4f || t > 0.6f) continue;
                    sumA += verts[i][a]; sumB += verts[i][b]; count++;
                }
                if (count > 0) { centreA = sumA / count; centreB = sumB / count; }

                for (int i = 0; i < verts.Length; i++)
                {
                    float t = (verts[i][along] - low) / length;
                    float radius = new Vector2(verts[i][a] - centreA, verts[i][b] - centreB).magnitude;
                    if (t <= 0.15f) lowRadius = Mathf.Max(lowRadius, radius);
                    if (t >= 0.85f) highRadius = Mathf.Max(highRadius, radius);
                }
                headHigh = highRadius >= lowRadius;
                if (flip) headHigh = !headHigh; // before the head's sides are read, so the strike points follow it

                // Which way the head sticks out, and which of its two sides is the deeper one.
                float maxA = 0f, minA = 0f, maxB = 0f, minB = 0f;
                for (int i = 0; i < verts.Length; i++)
                {
                    float t = (verts[i][along] - low) / length;
                    if (headHigh ? t < 0.7f : t > 0.3f) continue;
                    maxA = Mathf.Max(maxA, verts[i][a] - centreA); minA = Mathf.Min(minA, verts[i][a] - centreA);
                    maxB = Mathf.Max(maxB, verts[i][b] - centreB); minB = Mathf.Min(minB, verts[i][b] - centreB);
                }
                blade = maxA - minA >= maxB - minB ? a : b;
                float centre = blade == a ? centreA : centreB;
                float far = blade == a ? maxA : maxB, near = blade == a ? -minA : -minB;

                float posLow = float.MaxValue, posHigh = float.MinValue, negLow = float.MaxValue, negHigh = float.MinValue;
                for (int i = 0; i < verts.Length; i++)
                {
                    float t = (verts[i][along] - low) / length;
                    if (headHigh ? t < 0.7f : t > 0.3f) continue;
                    float offset = verts[i][blade] - centre;
                    if (offset >= far * 0.7f && far > 0f) { posLow = Mathf.Min(posLow, t); posHigh = Mathf.Max(posHigh, t); }
                    if (offset <= -near * 0.7f && near > 0f) { negLow = Mathf.Min(negLow, t); negHigh = Mathf.Max(negHigh, t); }
                }
                side = posHigh - posLow >= negHigh - negLow ? 1f : -1f;
                reach = side > 0f ? far : near;
                backReach = side > 0f ? near : far;
            }

            else if (flip) headHigh = false;
            float headSign = headHigh ? 1f : -1f;
            float buttEnd = headHigh ? low : low + length, headEnd = headHigh ? low + length : low;
            var profile = new Profile();
            var axis = Vector3.zero; axis[along] = headSign;
            var edge = Vector3.zero; edge[blade] = side;
            profile.Handle = axis;
            profile.Blade = edge;

            var grip = Vector3.zero;
            grip[a] = centreA; grip[b] = centreB; grip[along] = buttEnd + headSign * length * 0.2f;
            profile.Grip = grip;

            var tip = grip;
            tip[along] = headEnd - headSign * length * 0.12f;
            tip[blade] += side * reach * 0.85f;
            profile.Tip = tip;

            // The edge first, then the back of the head, its top, and down the handle to the butt.
            var back = tip;
            back[blade] -= side * (reach + backReach) * 0.85f;
            var top = grip;
            top[along] = headEnd;
            var neck = grip;
            neck[along] = headEnd - headSign * length * 0.3f;
            var middle = grip;
            middle[along] = low + length * 0.5f;
            var butt = grip;
            butt[along] = buttEnd;
            profile.Points = new[] { tip, back, top, neck, middle, grip, butt };
            // For hits the whole weapon counts, not only its edge: points close together across the head and all the
            // way down the handle, so nothing slips between them. (Wall contact keeps the few above: it runs every frame.)
            // Spaced no wider than the balls swept along them, so even a thin plank cannot pass between two.
            var strike = new List<Vector3>();
            for (int k = 0; k <= 5; k++) strike.Add(Vector3.Lerp(tip, back, k / 5f));      // the head: edge to back,
            for (int k = 1; k <= 4; k++) strike.Add(Vector3.Lerp(back, top, k / 4f));      // back to top,
            for (int k = 1; k < 4; k++) strike.Add(Vector3.Lerp(top, tip, k / 4f));       // top to edge
            int head = strike.Count;
            for (int k = 0; k <= 24; k++) strike.Add(Vector3.Lerp(top, butt, k / 24f));    // the handle, top to butt
            profile.StrikePoints = strike.ToArray();
            profile.HeadCount = head;
            return profile;
        }

        // ------------------------------------------------------------------ development check

        /// <summary>Flies the weapon past a block placed in the path of one part of it, and reports whether that counts as a hit.</summary>
        /// <summary>For tests: a small block halfway between two of the weapon's outline points (where a blow could slip
        /// past before), and whether the thrown weapon now hits it.</summary>
        internal static string DebugThrownBetween(MeleeWeapon weapon, Transform parent, int part)
        {
            _weaponParent = parent;
            _melee = weapon;
            FindMesh(weapon);
            if (_profile == null) return "no mesh";
            if (part + 1 >= _profile.Points.Length) return "done";
            const float ws = 3.05f;
            var start = new Vector3(300f, -4300f, 300f);
            var rotation = MeshRotation(Vector3.up, Vector3.right);
            var velocity = Vector3.forward * 10f;
            var block = GameObject.CreatePrimitive(PrimitiveType.Cube);
            var mid = Vector3.Lerp(_profile.Points[part], _profile.Points[part + 1], 0.5f);
            block.transform.position = HeldPoint(start + velocity * 0.3f, rotation, mid);
            block.transform.localScale = Vector3.one * 0.04f;
            Physics.SyncTransforms();
            string result = "missed";
            _gripPos = start;
            _flyRot = rotation;
            for (int frame = 0; frame < 60; frame++)
            {
                var next = _gripPos + velocity * 0.0111f;
                if (FindThrownHit(next, rotation, ws, out var hit, out _)) { result = $"hit on frame {frame}"; break; }
                _gripPos = next;
            }
            UnityEngine.Object.DestroyImmediate(block);
            Physics.SyncTransforms();
            _melee = null;
            float gap = (HeldPoint(Vector3.zero, rotation, _profile.Points[part]) - HeldPoint(Vector3.zero, rotation, _profile.Points[part + 1])).magnitude;
            return $"{result} (outline points {gap / ws * 100f:F0} cm apart; {(_profile.StrikePoints != null ? _profile.StrikePoints.Length : 0)} strike points)";
        }

        internal static string DebugThrownPart(MeleeWeapon weapon, Transform parent, int part)
        {
            _weaponParent = parent;
            _melee = weapon;
            FindMesh(weapon);
            if (_profile == null) return "no mesh";
            if (part >= _profile.Points.Length) return "done";
            const float ws = 3.05f;
            var start = new Vector3(300f, -4300f, 300f);
            var rotation = MeshRotation(Vector3.up, Vector3.right);
            var velocity = Vector3.forward * 10f;
            var block = GameObject.CreatePrimitive(PrimitiveType.Cube);
            block.transform.position = HeldPoint(start + velocity * 0.3f, rotation, _profile.Points[part]);
            block.transform.localScale = Vector3.one * 0.05f;
            Physics.SyncTransforms();
            string result = "missed";
            _gripPos = start;
            _flyRot = rotation;
            for (int frame = 0; frame < 60; frame++)
            {
                var next = _gripPos + velocity * 0.0111f;
                if (FindThrownHit(next, rotation, ws, out var hit, out _))
                {
                    result = $"hit {hit.collider.name} on frame {frame}";
                    break;
                }
                _gripPos = next;
            }
            UnityEngine.Object.DestroyImmediate(block);
            Physics.SyncTransforms();
            _melee = null;
            return result;
        }

        /// <summary>Holds a weapon in front of a test camera exactly as a hand with these axes would.</summary>
        internal static string DebugHold(MeleeWeapon weapon, Transform parent, Vector3 palm, Vector3 finger, Vector3 thumb)
        {
            _weaponParent = parent;
            FindMesh(weapon);
            if (_profile == null) return "no mesh";
            GripAxes(finger, thumb, out var handle, out var blade);
            for (int i = 0; i < 3; i++) Place(palm, MeshRotation(handle, blade));
            return $"mesh={_meshT.name} grip={_profile.Grip} handle={_profile.Handle} edge={_profile.Blade} tip={_profile.Tip}";
        }
    }
}
