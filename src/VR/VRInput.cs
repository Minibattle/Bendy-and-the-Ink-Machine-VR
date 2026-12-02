using System;
using System.IO;
using System.Reflection;
using System.Runtime.InteropServices;
using UnityEngine;
using Valve.VR;

namespace BendyVR.VR
{
    internal enum Hand { Left = 0, Right = 1 }

    /// <summary>Per-hand tracked state, refreshed once per frame from SteamVR Input.</summary>
    internal sealed class HandState
    {
        public bool PoseValid;
        public Vector3 Position;            // tracking space
        public Quaternion Rotation = Quaternion.identity;
        public Vector3 Velocity;            // tracking space, m/s

        public bool SkeletonValid;
        public Vector3 WristPosition;       // tracking space (pose * wrist bone)
        public Quaternion WristRotation = Quaternion.identity;
        public readonly float[] Curl = new float[5]; // thumb, index, middle, ring, pinky (0 = open)

        public bool Trigger, TriggerDown, TriggerUp;
        public float GripDownAt = -10f; // when the grip was last squeezed

        /// <summary>The grip is squeezed now, or was squeezed a moment ago and is still held: catching something
        /// flying at you does not need the press timed to the very frame it arrives.</summary>
        public bool GripFresh(float seconds = 0.4f) => GripDown || (Grip && Time.unscaledTime - GripDownAt <= seconds);
        public float TriggerPull;           // 0 (let go) to 1 (pulled all the way)
        public float TriggerPeak;           // the deepest pull since this press began
        public float TriggerTrough;         // the lightest pull since it was last let go
        public bool Grip, GripDown, GripUp;
        public bool Primary, PrimaryDown;
        public bool Secondary, SecondaryDown;
        public bool Pause, PauseDown;       // a pause button (Index trackpad press, a menu button)
        public bool Magazine, MagazineDown; // a button that only drops a held gun's magazine
    }

    /// <summary>
    /// SteamVR Input (action manifest) wrapper. State is sampled once per frame in
    /// <see cref="Update"/>; the game's input patches only read the cached values.
    /// </summary>
    internal static class VRInput
    {
        public static readonly HandState Left = new HandState();
        public static readonly HandState Right = new HandState();
        public static HandState Get(Hand h) => h == Hand.Left ? Left : Right;

        public static Vector2 Move, Turn;
        internal static Vector2? DebugMove; // tests: the stick held this way
        public static bool Run, RunDown;
        public static bool Crouch, CrouchDown;
        public static bool AnyDown;

        /// <summary>
        /// A cutscene where nothing should be taken hold of (the end of chapter 3, from the lift's crash): the grip
        /// buttons read as let go, so every hand system lets go and takes nothing new.
        /// </summary>
        public static bool GripBlocked;

        private static bool _ok, _xr;
        private static ulong _crouch;
        private static ulong _triggerPull, _gripPull;
        private const float GripPress = 0.25f, GripRelease = 0.15f; // squeeze, for controllers bound by how far
        private const float PressPull = 0.45f, ReleasePull = 0.3f; // a little under half a pull presses
        private const float RepressPull = 0.15f;                     // easing back this far from the deepest point lets go
        private static ulong _set, _move, _turn, _trigger, _grip, _primary, _secondary, _pause, _magazine, _run,
            _poseL, _poseR, _skelL, _skelR, _haptic, _srcL, _srcR;

        private static VRActiveActionSet_t[] _activeSets;
        private static uint _activeSetSize;
        private static uint _digitalSize, _analogSize, _poseSize, _summarySize;

        private static readonly VRBoneTransform_t[] Bones = new VRBoneTransform_t[31];

        // Reference (open hand) bones in wrist space, used once to align the game hand model.
        public static readonly Vector3[] RefBonePosL = new Vector3[31], RefBonePosR = new Vector3[31];
        public static bool RefValidL, RefValidR;

        /// <summary>The controllers the mod ships its own bindings for.</summary>
        private static readonly string[] OwnProfiles = { "knuckles", "oculus_touch", "vive_controller", "playstation_vr2_sense", "frame_controller" };

        public static bool Init()
        {
            if (VRSystem.OpenXR)
            {
                // Through OpenXR: the controllers are read by the plugin (VRXr), and the hands are placed by the fit
                // recorded the last time SteamVR was used (HandFit), as OpenXR gives no hand skeleton.
                _xr = _ok = true;
                HandFit.Load();
                return true;
            }
            try
            {
                string dir = Path.Combine(ModPaths.Data, "BendyVR", "Input");
                Directory.CreateDirectory(dir);
                foreach (var profile in OwnProfiles) ExtractResource("bindings_" + profile + ".json", dir);

                WriteManifest(dir);

                var input = OpenVR.Input;
                var err = input.SetActionManifestPath(Path.Combine(dir, "actions.json"));
                if (err != EVRInputError.None) ModLog.Warning($"[VR] SetActionManifestPath: {err}");

                input.GetActionSetHandle("/actions/main", ref _set);
                input.GetActionHandle("/actions/main/in/Move", ref _move);
                input.GetActionHandle("/actions/main/in/Turn", ref _turn);
                input.GetActionHandle("/actions/main/in/Trigger", ref _trigger);
                input.GetActionHandle("/actions/main/in/TriggerPull", ref _triggerPull);
                input.GetActionHandle("/actions/main/in/GripPull", ref _gripPull);
                input.GetActionHandle("/actions/main/in/Grip", ref _grip);
                input.GetActionHandle("/actions/main/in/Primary", ref _primary);
                input.GetActionHandle("/actions/main/in/Secondary", ref _secondary);
                input.GetActionHandle("/actions/main/in/Pause", ref _pause);
                input.GetActionHandle("/actions/main/in/Magazine", ref _magazine);
                input.GetActionHandle("/actions/main/in/Run", ref _run);
                input.GetActionHandle("/actions/main/in/Crouch", ref _crouch);
                input.GetActionHandle("/actions/main/in/PoseLeft", ref _poseL);
                input.GetActionHandle("/actions/main/in/PoseRight", ref _poseR);
                input.GetActionHandle("/actions/main/in/SkeletonLeft", ref _skelL);
                input.GetActionHandle("/actions/main/in/SkeletonRight", ref _skelR);
                input.GetActionHandle("/actions/main/out/Haptic", ref _haptic);
                input.GetInputSourceHandle("/user/hand/left", ref _srcL);
                input.GetInputSourceHandle("/user/hand/right", ref _srcR);

                _activeSets = new[] { new VRActiveActionSet_t { ulActionSet = _set, nPriority = 0 } };
                _activeSetSize = (uint)Marshal.SizeOf<VRActiveActionSet_t>();
                _digitalSize = (uint)Marshal.SizeOf<InputDigitalActionData_t>();
                _analogSize = (uint)Marshal.SizeOf<InputAnalogActionData_t>();
                _poseSize = (uint)Marshal.SizeOf<InputPoseActionData_t>();
                _summarySize = (uint)Marshal.SizeOf<VRSkeletalSummaryData_t>();

                _ok = true;
                return true;
            }
            catch (Exception e)
            {
                ModLog.Error($"[VR] Input init failed: {e}");
                return false;
            }
        }

        /// <summary>
        /// Writes actions.json with default bindings for the controllers actually connected. Controller types we
        /// ship no profile for (e.g. Steam Frame) get a copy of the Quest Touch bindings; with
        /// ControllerProfile = quest, every controller does.
        /// </summary>
        private static void WriteManifest(string dir)
        {
            string manifest = ReadResource("actions.json");
            string touch = ReadResource("bindings_oculus_touch.json");
            bool forceQuest = string.Equals(VRConfig.ControllerProfile.Value?.Trim(), "quest", StringComparison.OrdinalIgnoreCase);

            var types = new System.Collections.Generic.HashSet<string>(StringComparer.OrdinalIgnoreCase);
            if (forceQuest) foreach (var t in OwnProfiles) types.Add(t);
            foreach (var t in ConnectedControllerTypes()) types.Add(t);

            var extra = new System.Text.StringBuilder();
            foreach (var t in types)
            {
                bool own = Array.IndexOf(OwnProfiles, t) >= 0;
                if (own && !forceQuest) continue;
                string file = "bindings_quest_as_" + t + ".json";
                File.WriteAllText(Path.Combine(dir, file),
                    touch.Replace("\"controller_type\": \"oculus_touch\"", "\"controller_type\": \"" + t + "\""));
                extra.Append("    { \"controller_type\": \"").Append(t).Append("\", \"binding_url\": \"").Append(file).Append("\" },\n");
                ModLog.Msg($"[VR] Controller '{t}' uses the Quest (Touch) bindings.");
            }

            if (forceQuest)
            {
                // Drop the shipped per-controller entries so the Quest copies above are the only defaults.
                int a = manifest.IndexOf("\"default_bindings\"", StringComparison.Ordinal);
                int open = manifest.IndexOf('[', a), close = manifest.IndexOf(']', open);
                manifest = manifest.Substring(0, open + 1) + "\n" + extra.ToString().TrimEnd(',', '\n') + "\n  " + manifest.Substring(close);
            }
            else if (extra.Length > 0)
            {
                int a = manifest.IndexOf("\"default_bindings\"", StringComparison.Ordinal);
                int open = manifest.IndexOf('[', a);
                manifest = manifest.Substring(0, open + 1) + "\n" + extra + manifest.Substring(open + 1);
            }
            File.WriteAllText(Path.Combine(dir, "actions.json"), manifest);
        }

        private static System.Collections.Generic.IEnumerable<string> ConnectedControllerTypes()
        {
            var hmd = VRSystem.Hmd;
            var sb = new System.Text.StringBuilder(256);
            for (uint i = 0; i < OpenVR.k_unMaxTrackedDeviceCount; i++)
            {
                if (hmd.GetTrackedDeviceClass(i) != ETrackedDeviceClass.Controller) continue;
                var e = ETrackedPropertyError.TrackedProp_Success;
                sb.Clear();
                hmd.GetStringTrackedDeviceProperty(i, ETrackedDeviceProperty.Prop_ControllerType_String, sb, 256, ref e);
                string type = sb.ToString();
                sb.Clear();
                hmd.GetStringTrackedDeviceProperty(i, ETrackedDeviceProperty.Prop_InputProfilePath_String, sb, 256, ref e);
                ModLog.Msg($"[VR] Controller {i}: type '{type}', input profile '{sb}'");
                if (!string.IsNullOrEmpty(type)) yield return type;
            }
        }

        private static string ReadResource(string name)
        {
            using var s = Assembly.GetExecutingAssembly().GetManifestResourceStream("BendyVR.Input." + name);
            using var r = new StreamReader(s);
            return r.ReadToEnd();
        }

        private static void ExtractResource(string name, string dir)
        {
            // Always overwrite: SteamVR caches user rebinds separately, so this only refreshes defaults.
            using var s = Assembly.GetExecutingAssembly().GetManifestResourceStream("BendyVR.Input." + name);
            if (s == null) { ModLog.Warning($"[VR] Missing embedded resource {name}"); return; }
            using var f = File.Create(Path.Combine(dir, name));
            s.CopyTo(f);
        }

        public static void Update()
        {
            if (!_ok) return;
            if (_xr) { UpdateOpenXR(); return; }
            var input = OpenVR.Input;
            input.UpdateActionState(_activeSets, _activeSetSize);

            Move = Analog(_move, 0);
            if (DebugMove.HasValue) Move = DebugMove.Value;
            Turn = Analog(_turn, 0);
            bool prevRun = Run;
            Run = Digital(_run, 0);
            RunDown = Run && !prevRun;
            bool prevCrouch = Crouch;
            Crouch = Digital(_crouch, 0);
            CrouchDown = Crouch && !prevCrouch;

            UpdateHand(Left, _srcL, _poseL, _skelL, Hand.Left);
            UpdateHand(Right, _srcR, _poseR, _skelR, Hand.Right);

            AnyDown = Left.TriggerDown || Right.TriggerDown || Left.PrimaryDown || Right.PrimaryDown ||
                      Left.SecondaryDown || Right.SecondaryDown || Left.GripDown || Right.GripDown || Left.PauseDown || Right.PauseDown;
        }

        private static void UpdateHand(HandState s, ulong src, ulong poseAction, ulong skelAction, Hand hand)
        {
            UpdateTrigger(s, src);
            UpdateButtons(s, src);
            UpdatePose(s, poseAction, skelAction, hand);
        }

        private static void UpdateTrigger(HandState s, ulong src) =>
            ApplyTrigger(s, Analog(_triggerPull, src).x, Digital(_trigger, src));

        private static void ApplyTrigger(HandState s, float pull, bool click)
        {
            // Half a pull is a press: a trigger's click often needs it pulled the whole way.
            s.TriggerPull = pull;
            // Pressed past half; let go once it eases back a little from its deepest point, so quick repeated squeezes
            // (the menu's arrows) each count even when the trigger never travels all the way back out between them.
            bool down;
            if (s.Trigger)
            {
                s.TriggerPeak = Mathf.Max(s.TriggerPeak, pull);
                down = pull > ReleasePull && pull > s.TriggerPeak - RepressPull;
                if (!down) s.TriggerTrough = pull;
            }
            else
            {
                // A new press: past the press point, and squeezed again from wherever it eased back to.
                s.TriggerTrough = Mathf.Min(s.TriggerTrough, pull);
                down = pull >= PressPull && pull >= s.TriggerTrough + RepressPull;
                if (down) s.TriggerPeak = pull;
            }
            bool t = click && pull < 0.001f || down;
            s.TriggerDown = t && !s.Trigger; s.TriggerUp = !t && s.Trigger; s.Trigger = t;
        }

        private static void UpdateButtons(HandState s, ulong src)
        {
            float squeeze = _gripPull != 0 ? Analog(_gripPull, src).x : 0f;
            bool g = (Digital(_grip, src) || squeeze >= (s.Grip ? GripRelease : GripPress)) && !GripBlocked;
            s.GripDown = g && !s.Grip; s.GripUp = !g && s.Grip; s.Grip = g;
            if (s.GripDown) s.GripDownAt = Time.unscaledTime;
            bool p = Digital(_primary, src);
            s.PrimaryDown = p && !s.Primary; s.Primary = p;
            bool sc = Digital(_secondary, src);
            s.SecondaryDown = sc && !s.Secondary; s.Secondary = sc;
            bool pa = Digital(_pause, src);
            s.PauseDown = pa && !s.Pause; s.Pause = pa;
            bool mg = Digital(_magazine, src);
            s.MagazineDown = mg && !s.Magazine; s.Magazine = mg;
        }

        /// <summary>Where the hand is, and how its fingers curl (from the buttons, when there is no hand skeleton).</summary>
        private static void UpdatePose(HandState s, ulong poseAction, ulong skelAction, Hand hand)
        {
            var input = OpenVR.Input;
            var pose = new InputPoseActionData_t();
            if (input.GetPoseActionDataRelativeToNow(poseAction, ETrackingUniverseOrigin.TrackingUniverseStanding, VRSystem.PredictedSeconds, ref pose, _poseSize, 0) == EVRInputError.None
                && pose.bActive && pose.pose.bPoseIsValid)
            {
                s.PoseValid = true;
                VRSystem.ToUnity(pose.pose.mDeviceToAbsoluteTracking, out s.Position, out s.Rotation);
                var v = pose.pose.vVelocity;
                s.Velocity = new Vector3(v.v0, v.v1, -v.v2);
            }
            else s.PoseValid = false;

            s.SkeletonValid = false;
            if (!s.PoseValid) return;

            if (input.GetSkeletalBoneData(skelAction, EVRSkeletalTransformSpace.Model, EVRSkeletalMotionRange.WithController, Bones) == EVRInputError.None)
            {
                var wp = VRSystem.ToUnity(Bones[1].position);
                var wr = VRSystem.ToUnity(Bones[1].orientation);
                s.WristPosition = s.Position + s.Rotation * wp;
                s.WristRotation = s.Rotation * wr;
                s.SkeletonValid = true;

                var sum = new VRSkeletalSummaryData_t();
                if (input.GetSkeletalSummaryData(skelAction, EVRSummaryType.FromDevice, ref sum) == EVRInputError.None)
                {
                    s.Curl[0] = sum.flFingerCurl0; s.Curl[1] = sum.flFingerCurl1; s.Curl[2] = sum.flFingerCurl2;
                    s.Curl[3] = sum.flFingerCurl3; s.Curl[4] = sum.flFingerCurl4;
                }

                bool isLeft = hand == Hand.Left;
                if (isLeft ? !RefValidL : !RefValidR) CaptureReference(skelAction, isLeft);
            }
            else
            {
                // No skeleton (e.g. gamepad-like controller): approximate curls from buttons.
                float grip = s.Grip ? 1f : 0f, trig = s.Trigger ? 1f : 0f;
                s.Curl[0] = Mathf.Max(grip, trig) * 0.6f; s.Curl[1] = trig;
                s.Curl[2] = s.Curl[3] = s.Curl[4] = grip;
                s.WristPosition = s.Position;
                s.WristRotation = s.Rotation;
            }
        }

        private static void CaptureReference(ulong skelAction, bool isLeft)
        {
            var refBones = new VRBoneTransform_t[31];
            if (OpenVR.Input.GetSkeletalReferenceTransforms(skelAction, EVRSkeletalTransformSpace.Model,
                    EVRSkeletalReferencePose.OpenHand, refBones) != EVRInputError.None) return;

            var wristPos = VRSystem.ToUnity(refBones[1].position);
            var wristInv = Quaternion.Inverse(VRSystem.ToUnity(refBones[1].orientation));
            var dst = isLeft ? RefBonePosL : RefBonePosR;
            for (int i = 0; i < 31; i++) dst[i] = wristInv * (VRSystem.ToUnity(refBones[i].position) - wristPos);
            if (isLeft) RefValidL = true; else RefValidR = true;
        }

        private static bool Digital(ulong action, ulong src)
        {
            var d = new InputDigitalActionData_t();
            if (OpenVR.Input.GetDigitalActionData(action, ref d, _digitalSize, src) != EVRInputError.None || !d.bActive) return false;
            return d.bState;
        }

        private static Vector2 Analog(ulong action, ulong src)
        {
            var a = new InputAnalogActionData_t();
            if (OpenVR.Input.GetAnalogActionData(action, ref a, _analogSize, src) != EVRInputError.None || !a.bActive) return Vector2.zero;
            return new Vector2(a.x, a.y);
        }

        // ------------------------------------------------------------------ OpenXR (no SteamVR)

        /// <summary>
        /// Where OpenXR's grip pose sits on the controller, from SteamVR's own models of them (their "openxr_grip"
        /// part), in Unity's axes: OpenXR gives the grip, the mod's hands were fitted to SteamVR's raw controller pose.
        /// </summary>
        internal static void GripInRaw(Hand hand, string type, out Vector3 pos, out Quaternion rot)
        {
            float side = hand == Hand.Left ? 1f : -1f;
            if (type != null && type.IndexOf("frame", StringComparison.OrdinalIgnoreCase) >= 0)
            {
                pos = new Vector3(-0.003117f * side, -0.004277f, -0.099501f);
                rot = Quaternion.AngleAxis(-2.8091f, Vector3.right);
            }
            else // Touch, and what copies it (Quest, Pico, ...)
            {
                pos = new Vector3(0.007f * side, -0.00182941f, -0.1019482f);
                rot = Quaternion.AngleAxis(-20.6f, Vector3.right);
            }
        }

        private static void UpdateOpenXR()
        {
            VRXr.ReadInput(); // not focused (the headset's own menu up): every button reads as let go
            var l = VRXr.Hands[0];
            var r = VRXr.Hands[1];
            Move = new Vector2(l.StickX, l.StickY);
            if (DebugMove.HasValue) Move = DebugMove.Value;
            Turn = new Vector2(r.StickX, r.StickY);
            bool prevRun = Run;
            Run = l.StickClick != 0;
            RunDown = Run && !prevRun;
            bool prevCrouch = Crouch;
            Crouch = r.StickClick != 0;
            CrouchDown = Crouch && !prevCrouch;

            UpdateHandXr(Left, l, Hand.Left);
            UpdateHandXr(Right, r, Hand.Right);

            AnyDown = Left.TriggerDown || Right.TriggerDown || Left.PrimaryDown || Right.PrimaryDown ||
                      Left.SecondaryDown || Right.SecondaryDown || Left.GripDown || Right.GripDown || Left.PauseDown || Right.PauseDown;
        }

        private static void UpdateHandXr(HandState s, in VRXr.XrHand h, Hand hand)
        {
            ApplyTrigger(s, h.Trigger, false);
            bool g = h.Grip >= (s.Grip ? GripRelease : GripPress) && !GripBlocked;
            s.GripDown = g && !s.Grip; s.GripUp = !g && s.Grip; s.Grip = g;
            if (s.GripDown) s.GripDownAt = Time.unscaledTime;
            bool p = h.Primary != 0;
            s.PrimaryDown = p && !s.Primary; s.Primary = p;
            bool sc = h.Secondary != 0;
            s.SecondaryDown = sc && !s.Secondary; s.Secondary = sc;
            bool pa = h.Menu != 0;
            s.PauseDown = pa && !s.Pause; s.Pause = pa;
            s.MagazineDown = false; s.Magazine = false;

            s.PoseValid = h.PoseValid != 0;
            if (s.PoseValid)
            {
                VRXr.HandToUnity(h, out var gripPos, out var gripRot);
                // SteamVR's raw controller pose, which everything held is fitted to, from the grip.
                GripInRaw(hand, "touch", out var gp, out var gr);
                s.Rotation = gripRot * Quaternion.Inverse(gr);
                s.Position = gripPos - s.Rotation * gp;
                s.Velocity = h.VelocityValid != 0 ? new Vector3(h.Vx, h.Vy, -h.Vz) : Vector3.zero;
                // The hand itself: where SteamVR's hand skeleton put the wrist round this grip, as recorded.
                s.SkeletonValid = HandFit.Place(hand, gripPos, gripRot, out s.WristPosition, out s.WristRotation);
                if (!s.SkeletonValid) { s.WristPosition = s.Position; s.WristRotation = s.Rotation; }
            }
            else s.SkeletonValid = false;

            // No finger tracking through OpenXR: the fingers follow the trigger, the grip and where the thumb rests.
            float grab = Mathf.Clamp01(h.Grip);
            s.Curl[0] = Mathf.Max(h.ThumbTouch != 0 ? 0.55f : 0f, grab * 0.6f);
            s.Curl[1] = Mathf.Max(Mathf.Clamp01(h.Trigger), h.TriggerTouch != 0 ? 0.2f : 0f);
            s.Curl[2] = s.Curl[3] = s.Curl[4] = grab;
        }

        public static void Haptic(Hand hand, float duration = 0.02f, float amplitude = 0.4f, float frequency = 160f)
        {
            if (!_ok) return;
            if (_xr) { VRXr.Haptic(hand, duration, frequency, amplitude); return; }
            OpenVR.Input.TriggerHapticVibrationAction(_haptic, 0, duration, frequency, amplitude, hand == Hand.Left ? _srcL : _srcR);
        }
    }
}
