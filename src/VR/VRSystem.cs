using System;
using System.IO;
using System.Reflection;
using System.Runtime.CompilerServices;
using System.Runtime.InteropServices;
using UnityEngine;
using Valve.VR;

namespace BendyVR.VR
{
    /// <summary>
    /// Thin layer over the OpenVR C API: init, tracking, eye projection, texture submission
    /// (on Unity's render thread) and conversion helpers. No Unity XR plugin is needed - the
    /// game ships without one, so we talk to SteamVR directly.
    /// </summary>
    internal static class VRSystem
    {
        public static bool Active { get; private set; }

        /// <summary>Running through OpenXR (no SteamVR): VRXr does the work SteamVR's calls do otherwise.</summary>
        public static bool OpenXR { get; private set; }

        public static CVRSystem Hmd;
        public static CVRCompositor Compositor;

        public static uint EyeWidth, EyeHeight;

        // WaitGetPoses runs on the render thread (inside the native stub, after Submit) because it touches the
        // D3D11 context, exactly like Valve's own Unity plugin. It writes the HMD pose here; the main thread reads it.
        private static IntPtr _poseBuf;
        private static int _poseValidOffset;

        public static Vector3 HeadPosition;      // tracking space (standing universe), Unity coords
        public static Quaternion HeadRotation = Quaternion.identity;
        public static bool HeadValid;

        public static Vector3 LeftEyeOffset, RightEyeOffset;
        public static Quaternion LeftEyeRotation = Quaternion.identity, RightEyeRotation = Quaternion.identity;

        // Raw projection tangents per eye, cached; matrices rebuilt only if near/far changes.
        private static float _lL, _lR, _lT, _lB, _rL, _rR, _rT, _rB;

        /// <summary>Each eye's view edges as tangents: left, right, top (negative is up), bottom.</summary>
        public static void GetEyeTangents(out Vector4 left, out Vector4 right)
        {
            left = new Vector4(_lL, _lR, _lT, _lB);
            right = new Vector4(_rL, _rR, _rT, _rB);
        }
        private static float _projNear = -1, _projFar = -1;
        public static Matrix4x4 LeftProjection, RightProjection;
        private static bool _projLogged;

        // Render-thread submission. Unity's render thread must never enter managed code (it crashes
        // the managed runtime), so the plugin-event callback is a tiny native x64 stub that calls
        // IVRCompositor::Submit/PostPresentHandoff straight from the FnTable. Its data lives in unmanaged memory.
        private static VRTextureBounds_t _bounds;
        private static IntPtr _submitCallback;
        private static IntPtr _nativeData;   // [Texture_t left][Texture_t right][VRTextureBounds_t]
        private static bool _submitReady;
        private static IntPtr _codeMem;

        public static bool Init()
        {
            try
            {
                RegisterNativeResolver();
                // SteamVR, when it is running, as always. Otherwise any other OpenXR runtime with a headset on.
                if (!SteamVRRunning()) return StartOpenXR();
                if (!StartOpenVR()) return false;
                Compositor.SetTrackingSpace(ETrackingUniverseOrigin.TrackingUniverseStanding);
                SetUpEyes(out uint w, out uint h);

                bool flip = VRConfig.FlipSubmitVertical.Value;
                _bounds = new VRTextureBounds_t { uMin = 0, uMax = 1, vMin = flip ? 1 : 0, vMax = flip ? 0 : 1 };

                if (!BuildNativeSubmit())
                {
                    OpenVR.Shutdown();
                    return false;
                }

                Active = true;
                ModLog.Msg($"[VR] OpenVR ready. Eye target {EyeWidth}x{EyeHeight} (recommended {w}x{h}).");
                return true;
            }
            catch (Exception e)
            {
                ModLog.Error($"[VR] Failed to initialise OpenVR: {e}");
                return false;
            }
        }

        /// <summary>Without SteamVR: an OpenXR runtime (Virtual Desktop, Meta Quest Link, ...) with a headset ready. False: flat.</summary>
        private static bool StartOpenXR()
        {
            if (!VRConfig.UseOpenXR.Value) { ModLog.Warning("[VR] SteamVR is not running and OpenXR is turned off - starting the game without VR."); return false; }
            if (!VRXr.TryOpen()) { ModLog.Warning("[VR] SteamVR is not running and no other VR runtime has a headset ready - starting the game without VR."); return false; }
            OpenXR = true;
            float scale = Mathf.Clamp(VRConfig.RenderScale.Value, 0.4f, 2.0f);
            EyeWidth = (uint)Mathf.Max(256, Mathf.RoundToInt(VRXr.RecommendedWidth * scale));
            EyeHeight = (uint)Mathf.Max(256, Mathf.RoundToInt(VRXr.RecommendedHeight * scale));
            // Until the headset reports its lenses (its first frame): a typical view, eyes 63 mm apart.
            _lL = _rL = -1.05f; _lR = _rR = 1.05f; _lT = _rT = -1.05f; _lB = _rB = 1.05f;
            LeftEyeOffset = new Vector3(-0.0315f, 0f, 0f); RightEyeOffset = new Vector3(0.0315f, 0f, 0f);
            Active = true;
            ModLog.Msg($"[VR] OpenXR ready ({VRXr.RuntimeName}). Eye target {EyeWidth}x{EyeHeight}.");
            return true;
        }

        /// <summary>Connects to SteamVR, only when it is already running with a headset on. False: play flat.</summary>
        private static bool StartOpenVR()
        {
            // Starting OpenVR launches SteamVR when it is not running. Only use VR when it already is.
            if (!SteamVRRunning())
            {
                ModLog.Warning("[VR] SteamVR is not running - starting the game without VR.");
                return false;
            }

            if (!OpenVR.IsRuntimeInstalled())
            {
                ModLog.Warning("[VR] SteamVR runtime not installed - running flat.");
                return false;
            }
            if (!OpenVR.IsHmdPresent())
            {
                ModLog.Warning("[VR] No headset detected - running flat.");
                return false;
            }

            var err = EVRInitError.None;
            Hmd = OpenVR.Init(ref err, EVRApplicationType.VRApplication_Scene);
            if (err != EVRInitError.None || Hmd == null)
            {
                ModLog.Error($"[VR] OpenVR init failed: {err}");
                return false;
            }
            Compositor = OpenVR.Compositor;
            if (Compositor == null)
            {
                ModLog.Error("[VR] OpenVR compositor unavailable.");
                OpenVR.Shutdown();
                return false;
            }
            if (!WaitForHeadset())
            {
                // SteamVR is installed and may even be running, but no headset is on: play the normal game.
                ModLog.Warning("[VR] SteamVR has no headset connected - starting the game without VR.");
                OpenVR.Shutdown();
                Hmd = null;
                Compositor = null;
                return false;
            }
            return true;
        }

        /// <summary>Each eye's picture size (the headset's recommendation times Render Scale), lens and placement.</summary>
        private static void SetUpEyes(out uint w, out uint h)
        {
            w = 0; h = 0;
            Hmd.GetRecommendedRenderTargetSize(ref w, ref h);
            float scale = Mathf.Clamp(VRConfig.RenderScale.Value, 0.4f, 2.0f);
            EyeWidth = (uint)Mathf.Max(256, Mathf.RoundToInt(w * scale));
            EyeHeight = (uint)Mathf.Max(256, Mathf.RoundToInt(h * scale));

            Hmd.GetProjectionRaw(EVREye.Eye_Left, ref _lL, ref _lR, ref _lT, ref _lB);
            Hmd.GetProjectionRaw(EVREye.Eye_Right, ref _rL, ref _rR, ref _rT, ref _rB);
            RefreshEyeTransforms();
            ReadTimingProperties();
            ModLog.Msg($"[VR] Projection L({_lL:F3},{_lR:F3},{_lT:F3},{_lB:F3}) R({_rL:F3},{_rR:F3},{_rT:F3},{_rB:F3}) IPD {(RightEyeOffset - LeftEyeOffset).magnitude * 1000f:F1}mm");
        }

        [DllImport("kernel32.dll", CharSet = CharSet.Unicode)]
        private static extern IntPtr GetModuleHandleW(string name);
        [DllImport("kernel32.dll", CharSet = CharSet.Ansi)]
        private static extern IntPtr GetProcAddress(IntPtr module, string name);

        /// <summary>Running under Wine (Proton on Linux): its ntdll has a function Windows' does not.</summary>
        internal static bool UnderWine
        {
            get
            {
                try { var nt = GetModuleHandleW("ntdll.dll"); return nt != IntPtr.Zero && GetProcAddress(nt, "wine_get_version") != IntPtr.Zero; }
                catch { return false; }
            }
        }

        /// <summary>
        /// Under Proton, SteamVR runs as a Linux program, which Wine's own process list does not show. Wine maps the
        /// Linux file system to Z:, so its process list is read from there: each /proc/&lt;id&gt;/comm names a program.
        /// Null when it can't be read.
        /// </summary>
        private static bool? LinuxSteamVRRunning()
        {
            try
            {
                const string proc = @"Z:\proc";
                if (!Directory.Exists(proc)) return null;
                bool any = false;
                foreach (var dir in Directory.EnumerateDirectories(proc))
                {
                    string id = Path.GetFileName(dir);
                    if (id.Length == 0 || !char.IsDigit(id[0])) continue;
                    string name;
                    try { name = File.ReadAllText(Path.Combine(dir, "comm")).Trim(); } catch { continue; }
                    any = true;
                    if (name == "vrserver" || name == "vrmonitor" || name == "vrcompositor") return true;
                }
                return any ? false : null;
            }
            catch { return null; }
        }

        /// <summary>SteamVR's server process is up (it runs whenever SteamVR is open).</summary>
        private static bool SteamVRRunning()
        {
            if (UnderWine)
            {
                var linux = LinuxSteamVRRunning();
                ModLog.Msg($"[VR] Running under Proton: SteamVR {(linux == true ? "is running" : linux == false ? "is not running" : "can't be looked for, so it is tried")}.");
                if (linux.HasValue) return linux.Value;
                return true; // the headset check after it still decides: no headset, no VR
            }
            try
            {
                foreach (var name in new[] { "vrserver", "vrmonitor" })
                {
                    var found = System.Diagnostics.Process.GetProcessesByName(name);
                    bool any = found.Length > 0;
                    foreach (var p in found) p.Dispose();
                    if (any) return true;
                }
                return false;
            }
            catch (Exception e)
            {
                ModLog.Warning($"[VR] Could not check for SteamVR ({e.Message}); assuming it is not running.");
                return false;
            }
        }

        private const float HeadsetWaitSeconds = 6f;

        /// <summary>
        /// SteamVR reports a headset as present whenever one has ever been set up, and starting it brings SteamVR up
        /// even with the headset switched off. Only a headset that is actually connected counts. A wireless one can
        /// take a few seconds to join after SteamVR starts, so it gets a short wait.
        /// </summary>
        private static bool WaitForHeadset()
        {
            var until = DateTime.UtcNow.AddSeconds(HeadsetWaitSeconds);
            while (true)
            {
                try
                {
                    if (Hmd.IsTrackedDeviceConnected(OpenVR.k_unTrackedDeviceIndex_Hmd)
                        && Hmd.GetTrackedDeviceClass(OpenVR.k_unTrackedDeviceIndex_Hmd) == ETrackedDeviceClass.HMD)
                        return true;
                }
                catch { /* keep waiting */ }
                if (DateTime.UtcNow >= until) return false;
                System.Threading.Thread.Sleep(100);
            }
        }

        /// <param name="processExit">At quit the render thread may still be inside the native stub (WaitGetPoses),
        /// so OpenVR is left for SteamVR to clean up when the process ends.</param>
        public static void Shutdown(bool processExit = false)
        {
            if (!Active) return;
            Active = false;
            _submitReady = false;
            if (OpenXR) { if (!processExit) VRXr.Close(); return; }
            if (processExit) return;
            GL.Flush();
            try { OpenVR.Shutdown(); } catch { /* ignored */ }
        }

        private static void RegisterNativeResolver()
        {
            System.Runtime.InteropServices.NativeLibrary.SetDllImportResolver(typeof(OpenVR).Assembly, (name, asm, path) =>
            {
                string file;
                if (name.StartsWith("openvr_api", StringComparison.OrdinalIgnoreCase)) file = "openvr_api.dll";
                else if (name.StartsWith("bendyvr_xr", StringComparison.OrdinalIgnoreCase)) file = "bendyvr_xr.dll";
                else return IntPtr.Zero;
                string[] candidates =
                {
                    Path.Combine(ModPaths.Plugin, file),
                    Path.Combine(ModPaths.GameRoot, file),
                };
                foreach (var c in candidates)
                    if (File.Exists(c) && System.Runtime.InteropServices.NativeLibrary.TryLoad(c, out var h)) return h;
                return IntPtr.Zero;
            });
        }

        public static void RefreshEyeTransforms()
        {
            if (OpenXR) return; // read with every frame's poses
            ToUnity(Hmd.GetEyeToHeadTransform(EVREye.Eye_Left), out LeftEyeOffset, out LeftEyeRotation);
            ToUnity(Hmd.GetEyeToHeadTransform(EVREye.Eye_Right), out RightEyeOffset, out RightEyeRotation);
        }

        // Pose prediction on the main thread. WaitGetPoses (render thread) paces the frames; the pose for the frame
        // being built is predicted from the vsync clock, which is consistent every frame (no judder).
        private static readonly TrackedDevicePose_t[] PredictedPose = new TrackedDevicePose_t[1];
        private static float _frameDuration = 1f / 90f, _vsyncToPhotons = 0.011f;

        private static HmdMatrix34_t _lastPose = new HmdMatrix34_t { m0 = 1, m5 = 1, m10 = 1 };

        /// <summary>Seconds from now until the frame being built reaches the display.</summary>
        public static float PredictedSeconds { get; private set; }

        private static void ReadTimingProperties()
        {
            var e = ETrackedPropertyError.TrackedProp_Success;
            float hz = Hmd.GetFloatTrackedDeviceProperty(OpenVR.k_unTrackedDeviceIndex_Hmd, ETrackedDeviceProperty.Prop_DisplayFrequency_Float, ref e);
            if (e == ETrackedPropertyError.TrackedProp_Success && hz > 20f) _frameDuration = 1f / hz;
            e = ETrackedPropertyError.TrackedProp_Success;
            float v = Hmd.GetFloatTrackedDeviceProperty(OpenVR.k_unTrackedDeviceIndex_Hmd, ETrackedDeviceProperty.Prop_SecondsFromVsyncToPhotons_Float, ref e);
            if (e == ETrackedPropertyError.TrackedProp_Success && v >= 0f && v < 0.1f) _vsyncToPhotons = v;
            ModLog.Msg($"[VR] Display {1f / _frameDuration:F0} Hz, vsync to photons {_vsyncToPhotons * 1000f:F1} ms.");
        }

        /// <summary>True when SteamVR moved the play space this frame (the user pressed recenter).</summary>
        public static bool PollRecenter()
        {
            if (OpenXR) return VRXr.Poll();
            var ev = new VREvent_t();
            uint size = (uint)Marshal.SizeOf<VREvent_t>();
            bool recentered = false;
            while (Hmd.PollNextEvent(ref ev, size))
            {
                var type = (EVREventType)ev.eventType;
                if (type == EVREventType.VREvent_ChaperoneUniverseHasChanged || type == EVREventType.VREvent_ChaperoneDataHasChanged
                    || type == EVREventType.VREvent_SeatedZeroPoseReset || type == EVREventType.VREvent_StandingZeroPoseReset)
                    recentered = true;
            }
            return recentered;
        }

        /// <summary>Predicts the HMD pose for the frame the main thread is about to build.</summary>
        public static void WaitGetPoses()
        {
            if (OpenXR) { LocateOpenXR(); return; }
            float since = 0; ulong frame = 0;
            if (!Hmd.GetTimeSinceLastVsync(ref since, ref frame)) since = 0;
            // The main thread runs one frame ahead of the render thread, so this frame is shown two vsyncs out.
            float frames = Mathf.Clamp(VRConfig.PredictionFrames.Value, 0f, 4f);
            PredictedSeconds = Mathf.Clamp(_frameDuration * frames - since + _vsyncToPhotons, 0f, 0.1f);
            Hmd.GetDeviceToAbsoluteTrackingPose(ETrackingUniverseOrigin.TrackingUniverseStanding, PredictedSeconds, PredictedPose);
            var hmd = PredictedPose[0];
            HeadValid = hmd.bPoseIsValid;
            if (HeadValid)
            {
                _lastPose = hmd.mDeviceToAbsoluteTracking;
                ToUnity(_lastPose, out HeadPosition, out HeadRotation);
            }
            StoreFramePose(_lastPose);
        }

        private static void LocateOpenXR()
        {
            float frames = Mathf.Clamp(VRConfig.PredictionFrames.Value, 0f, 4f);
            VRXr.WaitFrame(); // the runtime's next frame: everything below is located for its display time
            if (VRXr.Locate(frames, out var hp, out var hr, out var lp, out var lr, out var rp, out var rr, out var lt, out var rt, out float hz))
            {
                HeadValid = true;
                HeadPosition = hp; HeadRotation = hr;
                var inv = Quaternion.Inverse(hr);
                LeftEyeOffset = inv * (lp - hp); LeftEyeRotation = inv * lr;
                RightEyeOffset = inv * (rp - hp); RightEyeRotation = inv * rr;
                if (Mathf.Abs(lt.x - _lL) + Mathf.Abs(lt.y - _lR) + Mathf.Abs(lt.z - _lT) + Mathf.Abs(lt.w - _lB)
                  + Mathf.Abs(rt.x - _rL) + Mathf.Abs(rt.y - _rR) + Mathf.Abs(rt.z - _rT) + Mathf.Abs(rt.w - _rB) > 1e-3f)
                {
                    _lL = lt.x; _lR = lt.y; _lT = lt.z; _lB = lt.w;
                    _rL = rt.x; _rR = rt.y; _rT = rt.z; _rB = rt.w;
                    _projNear = -1f; // rebuilt for the new lenses
                    ModLog.Msg($"[VR] OpenXR lenses L({_lL:F3},{_lR:F3},{_lT:F3},{_lB:F3}) R({_rL:F3},{_rR:F3},{_rT:F3},{_rB:F3}) IPD {(RightEyeOffset - LeftEyeOffset).magnitude * 1000f:F1}mm");
                }
                if (hz > 20f) _frameDuration = 1f / hz;
            }
            else HeadValid = false;
            PredictedSeconds = _frameDuration * frames;
            _slot = (_slot + 1) & (SlotCount - 1);
            VRXr.StoreSlot(_slot);
        }

        public static void EnsureProjection(float near, float far)
        {
            if (Mathf.Approximately(near, _projNear) && Mathf.Approximately(far, _projFar)) return;
            _projNear = near; _projFar = far;
            // Built from the lens tangents: OpenVR's own matrix has a different depth range from the one Unity expects,
            // and deferred lighting reads that depth back to work out where every lit surface is.
            LeftProjection = BuildProjection(_lL, _lR, _lT, _lB, near, far);
            RightProjection = BuildProjection(_rL, _rR, _rT, _rB, near, far);
            if (!_projLogged && !OpenXR)
            {
                _projLogged = true;
                var runtime = ToUnity(Hmd.GetProjectionMatrix(EVREye.Eye_Left, near, far));
            }
        }

        // Valve's ComposeProjection: raw tangents (top is usually negative) -> GL-style matrix, which is what
        // Unity's Camera.projectionMatrix expects.
        private static Matrix4x4 BuildProjection(float l, float r, float t, float b, float n, float f)
        {
            var m = new Matrix4x4();
            m.m00 = 2f / (r - l);
            m.m02 = (r + l) / (r - l);
            m.m11 = 2f / (b - t);
            m.m12 = (b + t) / (b - t);
            m.m22 = -(f + n) / (f - n);
            m.m23 = -(2f * f * n) / (f - n);
            m.m32 = -1f;
            return m;
        }

        private const int SlotCount = 8;
        private static int _texSize, _poseOffset, _slot;

        [DllImport("kernel32.dll", SetLastError = true)]
        private static extern IntPtr VirtualAlloc(IntPtr addr, UIntPtr size, uint type, uint protect);
        [DllImport("kernel32.dll", SetLastError = true)]
        private static extern bool VirtualProtect(IntPtr addr, UIntPtr size, uint newProtect, out uint oldProtect);
        [DllImport("kernel32.dll")]
        private static extern bool FlushInstructionCache(IntPtr process, IntPtr addr, UIntPtr size);
        [DllImport("kernel32.dll")]
        private static extern IntPtr GetCurrentProcess();

        private static bool BuildNativeSubmit()
        {
            try
            {
                var e = EVRInitError.None;
                IntPtr table = OpenVRInterop.GetGenericInterface("FnTable:" + OpenVR.IVRCompositor_Version, ref e);
                if (table == IntPtr.Zero || e != EVRInitError.None)
                {
                    ModLog.Error($"[VR] Compositor FnTable unavailable: {e}");
                    return false;
                }
                // Each FnTable field is one native function pointer, in declaration order.
                IntPtr submit = Marshal.ReadIntPtr(table, (int)Marshal.OffsetOf<IVRCompositor>(nameof(IVRCompositor.Submit)));
                IntPtr handoff = Marshal.ReadIntPtr(table, (int)Marshal.OffsetOf<IVRCompositor>(nameof(IVRCompositor.PostPresentHandoff)));
                IntPtr wait = Marshal.ReadIntPtr(table, (int)Marshal.OffsetOf<IVRCompositor>(nameof(IVRCompositor.WaitGetPoses)));
                if (submit == IntPtr.Zero || handoff == IntPtr.Zero || wait == IntPtr.Zero) return false;

                int poseSize = Marshal.SizeOf<TrackedDevicePose_t>();
                _poseValidOffset = (int)Marshal.OffsetOf<TrackedDevicePose_t>(nameof(TrackedDevicePose_t.bPoseIsValid));
                _poseBuf = Marshal.AllocHGlobal(poseSize);
                for (int i = 0; i < poseSize; i++) Marshal.WriteByte(_poseBuf, i, 0);

                // One slot per queued frame: [left VRTextureWithPose_t][right VRTextureWithPose_t]. The plugin event id
                // selects the slot, so the render thread submits the pose that frame was really rendered with.
                _texSize = Marshal.SizeOf<VRTextureWithPose_t>();
                _poseOffset = (int)Marshal.OffsetOf<VRTextureWithPose_t>(nameof(VRTextureWithPose_t.mDeviceToAbsoluteTracking));
                int slotBytes = _texSize * 2;
                int total = SlotCount * slotBytes + 16;
                _nativeData = Marshal.AllocHGlobal(total);
                for (int i = 0; i < total; i++) Marshal.WriteByte(_nativeData, i, 0);
                IntPtr boundsPtr = _nativeData + SlotCount * slotBytes;
                Marshal.StructureToPtr(_bounds, boundsPtr, false);
                long bounds = (long)boundsPtr;

                var code = new System.Collections.Generic.List<byte>(160);
                void Imm64(long v) { for (int i = 0; i < 8; i++) code.Add((byte)(v >> (i * 8))); }
                void Imm32(int v) { for (int i = 0; i < 4; i++) code.Add((byte)(v >> (i * 8))); }
                void Submit(byte eye)
                {
                    code.AddRange(new byte[] { 0xB9, eye, 0, 0, 0 });               // mov ecx, eye
                    if (eye == 0) code.AddRange(new byte[] { 0x48, 0x89, 0xDA });   // mov rdx, rbx
                    else { code.AddRange(new byte[] { 0x48, 0x8D, 0x93 }); Imm32(_texSize); } // lea rdx, [rbx + right]
                    code.AddRange(new byte[] { 0x49, 0xB8 }); Imm64(bounds);        // mov r8, &bounds
                    code.AddRange(new byte[] { 0x41, 0xB9, 8, 0, 0, 0 });           // mov r9d, Submit_TextureWithPose
                    code.AddRange(new byte[] { 0x48, 0xB8 }); Imm64((long)submit);
                    code.AddRange(new byte[] { 0xFF, 0xD0 });                       // call rax
                }
                code.Add(0x53);                                                 // push rbx
                code.AddRange(new byte[] { 0x48, 0x83, 0xEC, 0x20 });           // sub rsp, 32
                code.AddRange(new byte[] { 0x89, 0xC8 });                       // mov eax, ecx (event id)
                code.AddRange(new byte[] { 0x83, 0xE0, (byte)(SlotCount - 1) }); // and eax, slot mask
                code.AddRange(new byte[] { 0x69, 0xC0 }); Imm32(slotBytes);     // imul eax, eax, slotBytes
                code.AddRange(new byte[] { 0x48, 0xBB }); Imm64((long)_nativeData); // mov rbx, slots
                code.AddRange(new byte[] { 0x48, 0x01, 0xC3 });                 // add rbx, rax
                Submit(0);
                Submit(1);
                code.AddRange(new byte[] { 0x48, 0xB8 }); Imm64((long)handoff);
                code.AddRange(new byte[] { 0xFF, 0xD0 });                       // call PostPresentHandoff
                // WaitGetPoses(renderPoses = &hmdPose, 1, gamePoses = null, 0): blocks until the next frame is due.
                code.AddRange(new byte[] { 0x48, 0xB9 }); Imm64((long)_poseBuf); // mov rcx, &pose
                code.AddRange(new byte[] { 0xBA, 1, 0, 0, 0 });                 // mov edx, 1
                code.AddRange(new byte[] { 0x4D, 0x31, 0xC0 });                 // xor r8, r8
                code.AddRange(new byte[] { 0x45, 0x31, 0xC9 });                 // xor r9d, r9d
                code.AddRange(new byte[] { 0x48, 0xB8 }); Imm64((long)wait);
                code.AddRange(new byte[] { 0xFF, 0xD0 });                       // call WaitGetPoses
                code.AddRange(new byte[] { 0x48, 0x83, 0xC4, 0x20 });           // add rsp, 32
                code.Add(0x5B);                                                 // pop rbx
                code.Add(0xC3);                                                 // ret

                var size = (UIntPtr)4096;
                IntPtr mem = VirtualAlloc(IntPtr.Zero, size, 0x3000 /*COMMIT|RESERVE*/, 0x04 /*READWRITE*/);
                if (mem == IntPtr.Zero) return false;
                Marshal.Copy(code.ToArray(), 0, mem, code.Count);
                VirtualProtect(mem, size, 0x20 /*EXECUTE_READ*/, out _);
                FlushInstructionCache(GetCurrentProcess(), mem, size);
                _submitCallback = mem;
                _codeMem = mem;
                return true;
            }
            catch (Exception ex)
            {
                ModLog.Error($"[VR] Failed to build native submit: {ex}");
                return false;
            }
        }

        /// <summary>Called on the main thread once per eye texture (re)creation.</summary>
        private static RenderTexture _xrLeft, _xrRight, _xrFlipL, _xrFlipR;

        public static void SetEyeTextures(RenderTexture left, RenderTexture right)
        {
            if (OpenXR)
            {
                _xrLeft = left; _xrRight = right;
                if (!VRXr.Start(left, EyeWidth, EyeHeight)) return;
                // OpenXR takes the picture as it is stored, which is upside down for it (SteamVR is told to flip it).
                if (VRConfig.FlipSubmitVertical.Value)
                {
                    _xrFlipL ??= MakeFlip("BendyVR_LeftEyeOut");
                    _xrFlipR ??= MakeFlip("BendyVR_RightEyeOut");
                    VRXr.SetTextures(_xrFlipL, _xrFlipR);
                }
                else VRXr.SetTextures(left, right);
                _submitReady = true;
                return;
            }
            if (_nativeData == IntPtr.Zero) return;
            IntPtr l = left.GetNativeTexturePtr(), r = right.GetNativeTexturePtr();
            for (int i = 0; i < SlotCount; i++)
            {
                IntPtr slot = _nativeData + i * _texSize * 2;
                WriteTexture(slot, l);
                WriteTexture(slot + _texSize, r);
            }
            _submitReady = l != IntPtr.Zero && r != IntPtr.Zero;
        }

        private static RenderTexture MakeFlip(string name)
        {
            var rt = new RenderTexture((int)EyeWidth, (int)EyeHeight, 0, RenderTextureFormat.ARGB32, RenderTextureReadWrite.Default)
            {
                name = name, useMipMap = false, hideFlags = HideFlags.DontUnloadUnusedAsset,
            };
            rt.Create();
            UnityEngine.Object.DontDestroyOnLoad(rt);
            return rt;
        }

        private static void WriteTexture(IntPtr at, IntPtr handle)
        {
            Marshal.WriteIntPtr(at, handle);
            Marshal.WriteInt32(at, 8, (int)ETextureType.DirectX);
            // This game renders in gamma space; SteamVR must be told so rather than left to guess from the texture.
            Marshal.WriteInt32(at, 12, (int)(QualitySettings.activeColorSpace == ColorSpace.Gamma ? EColorSpace.Gamma : EColorSpace.Auto));
        }

        /// <summary>Records the head pose this frame renders with, so the compositor reprojects from the right pose.</summary>
        private static unsafe void StoreFramePose(in HmdMatrix34_t m)
        {
            if (OpenXR) return;
            if (_nativeData == IntPtr.Zero) return;
            _slot = (_slot + 1) & (SlotCount - 1);
            byte* slot = (byte*)_nativeData + _slot * _texSize * 2;
            for (int eye = 0; eye < 2; eye++)
            {
                float* f = (float*)(slot + eye * _texSize + _poseOffset);
                f[0] = m.m0; f[1] = m.m1; f[2] = m.m2; f[3] = m.m3;
                f[4] = m.m4; f[5] = m.m5; f[6] = m.m6; f[7] = m.m7;
                f[8] = m.m8; f[9] = m.m9; f[10] = m.m10; f[11] = m.m11;
            }
        }

        /// <summary>Queues submission on Unity's render thread, after the eye renders already queued this frame.</summary>
        public static void QueueSubmit()
        {
            if (!Active || !_submitReady) return;
            if (OpenXR)
            {
                if (_xrFlipL != null)
                {
                    Graphics.Blit(_xrLeft, _xrFlipL, new Vector2(1f, -1f), new Vector2(0f, 1f));
                    Graphics.Blit(_xrRight, _xrFlipR, new Vector2(1f, -1f), new Vector2(0f, 1f));
                }
                GL.IssuePluginEvent(VRXr.RenderEvent, _slot);
                return;
            }
            GL.IssuePluginEvent(_submitCallback, _slot);
        }

        private static float _fadeAlpha, _fadeTime, _fadeR, _fadeG, _fadeB;
        public static float FadeAlpha => _fadeAlpha;

        /// <summary>The compositor's fade covers everything, so a chapter title takes the fade over while it is up.</summary>
        public static void ReleaseFadeToTitle()
        {
            if (Active) Compositor?.FadeToColor(0f, 0, 0, 0, 0f, false);
            VRUI.SetVeil(0f, 0, 0, 0, 0f);
            VRUI.SetTitleBackdrop(0f, _fadeR, _fadeG, _fadeB, _fadeAlpha);
        }

        public static void TakeFadeBackFromTitle()
        {
            if (Active) Compositor?.FadeToColor(0f, _fadeR, _fadeG, _fadeB, _fadeAlpha, false);
            VRUI.SetVeil(0f, _fadeR, _fadeG, _fadeB, _fadeAlpha);
            _subsOverFade = false; // looked at again next frame
        }

        public static void Fade(float seconds, float alpha) => FadeColor(seconds, 0, 0, 0, alpha);

        /// <summary>Startup: black until the loading screen or menu stage, so the skipped logo never shows.</summary>
        public static bool HoldBlack { get; private set; }
        private static float _holdSince;

        public static void BeginStartupBlack() => BeginStartupBlack(0f, false);

        /// <summary>
        /// Quitting to the menu: black from the moment it is confirmed until the menu stands in its room again. The game
        /// restarts on the way and showed its menu floating in an empty void for a while.
        /// </summary>
        public static void BeginQuitBlack()
        {
            if (HoldBlack && _untilMenu) return;
            BeginStartupBlack(0.3f, true);
            ModLog.Msg("[VR] Quitting to the menu: black until it is staged.");
        }

        private static bool _untilMenu;

        private static void BeginStartupBlack(float seconds, bool untilMenu)
        {
            if (!Active) return;
            _untilMenu = untilMenu || (HoldBlack && _untilMenu);
            Compositor?.FadeToColor(seconds, 0, 0, 0, 1f, false);
            VRUI.SetVeil(seconds, 0, 0, 0, 1f);
            _subsOverFade = false;
            _fadeAlpha = 1f; _fadeTime = Time.unscaledTime;
            HoldBlack = true;
            _holdSince = Time.unscaledTime;
        }

        public static void EndStartupBlack(string why)
        {
            if (!HoldBlack) return;
            if (_untilMenu && why == "loading screen") return; // on the way to the menu: not yet
            HoldBlack = false;
            _untilMenu = false;
            float a = 0;
            try
            {
                var gm = GameManager.Instance;
                if (gm != null) a = Mathf.Max(BlockerAlpha(gm.m_ScreenBlockerController), BlockerAlpha(gm.m_ScreenWhiteBlockerController));
            }
            catch { a = 0; }
            if (a < 0.5f) Fade(0.4f, 0f);
        }

        /// <summary>Every few seconds: never stay black forever if neither release event happens.</summary>
        public static void CheckStartupBlackTimeout()
        {
            if (HoldBlack && Time.unscaledTime - _holdSince > 45f) { _untilMenu = false; EndStartupBlack("timeout"); }
        }

        private static bool _pending;
        private static float _pendingAt, _pendingSeconds, _pendingR, _pendingG, _pendingB, _pendingAlpha;

        /// <summary>
        /// A fade the game starts after a delay (its screen blockers take one): the headset waits too. Fading at once
        /// cut cutscenes to black early, such as Alice appearing behind the glass.
        /// </summary>
        /// <summary>For tests: every fade asked for, in order.</summary>
        internal static System.Collections.Generic.List<string> FadeTrace;

        public static void FadeColorAfter(float delay, float seconds, float r, float g, float b, float alpha)
        {
            FadeTrace?.Add($"{Time.time:F2} asked: to {alpha:F0} over {seconds:F2} s after {delay:F2} s");
            if (delay <= 0.01f) { FadeColor(seconds, r, g, b, alpha); return; }
            _pending = true;
            _pendingAt = Time.time + delay; // the game's tweens run on game time
            _pendingSeconds = seconds; _pendingR = r; _pendingG = g; _pendingB = b; _pendingAlpha = alpha;
        }

        // While a subtitle is up over a dark screen, the dark is the in-game veil only: SteamVR's fade covers everything,
        // the subtitles too, and they must stay readable (the menu panel draws over the veil).
        private static bool _subsOverFade;

        private static void KeepSubtitlesSeen()
        {
            if (!Active || Compositor == null) return;
            bool want = _fadeAlpha > 0.05f && !VRUI.TitleShowing && VRUI.SubtitleShowing;
            if (want == _subsOverFade) return;
            _subsOverFade = want;
            if (want) Compositor?.FadeToColor(0.15f, 0, 0, 0, 0f, false);
            else if (!VRUI.TitleShowing) Compositor?.FadeToColor(0.15f, _fadeR, _fadeG, _fadeB, _fadeAlpha, false);
        }

        /// <summary>Per frame: starts a delayed fade when its moment comes.</summary>
        public static void UpdatePendingFade()
        {
            KeepSubtitlesSeen();
            if (!_pending || Time.time < _pendingAt) return;
            _pending = false;
            ApplyFade(_pendingSeconds, _pendingR, _pendingG, _pendingB, _pendingAlpha);
        }

        public static bool DebugPendingFade => _pending;

        public static void FadeColor(float seconds, float r, float g, float b, float alpha)
        {
            _pending = false; // a newer fade replaces one still waiting
            ApplyFade(seconds, r, g, b, alpha);
        }

        private static void ApplyFade(float seconds, float r, float g, float b, float alpha)
        {
            FadeTrace?.Add($"{Time.time:F2} applied: to {alpha:F0} over {seconds:F2} s (title up={VRUI.TitleShowing}, startup hold={HoldBlack})");
            if (!Active) return;
            if (HoldBlack && alpha < 1f) return; // the startup hold decides when to fade in
            _fadeR = r; _fadeG = g; _fadeB = b;
            _fadeAlpha = alpha;
            _fadeTime = Time.unscaledTime;
            if (VRUI.TitleShowing) VRUI.SetTitleBackdrop(seconds, r, g, b, alpha);
            else
            {
                if (!_subsOverFade) Compositor?.FadeToColor(seconds, r, g, b, alpha, false);
                VRUI.SetVeil(seconds, r, g, b, alpha);
            }
        }

        /// <summary>
        /// Safety net (every few seconds, and when a blocker is disabled): if the headset is faded out but neither game blocker is
        /// actually showing any more, fade back in. Stops a missed HideScreenBlocker from leaving you in the dark.
        /// </summary>
        public static void SyncFadeWithBlockers()
        {
            if (!Active || _fadeAlpha < 0.01f || HoldBlack || BendyVR.Patches.IntroSkip.Pending) return;
            if (Time.unscaledTime - _fadeTime < 2.5f) return; // a fade tween may still be ramping up
            float a;
            try
            {
                var gm = GameManager.Instance;
                if (gm == null) return;
                a = Mathf.Max(BlockerAlpha(gm.m_ScreenBlockerController), BlockerAlpha(gm.m_ScreenWhiteBlockerController));
            }
            catch { return; }
            if (a < 0.05f)
            {
                Fade(0.3f, 0f);
            }
        }

        private static float BlockerAlpha(ScreenBlockerController c)
        {
            if (c == null) return 0;
            var g = c.m_Blocker;
            if (g == null || !((Component)g).gameObject.activeInHierarchy) return 0;
            return g.alpha;
        }

        // ---- Conversion helpers (OpenVR right-handed -> Unity left-handed: mirror Z) ----

        public static void ToUnity(HmdMatrix34_t p, out Vector3 pos, out Quaternion rot)
        {
            pos = new Vector3(p.m3, p.m7, -p.m11);
            var forward = new Vector3(-p.m2, -p.m6, p.m10);
            var up = new Vector3(p.m1, p.m5, -p.m9);
            rot = forward.sqrMagnitude > 0f ? Quaternion.LookRotation(forward, up) : Quaternion.identity;
        }

        public static Matrix4x4 ToUnity(HmdMatrix44_t p)
        {
            var m = new Matrix4x4();
            m.m00 = p.m0; m.m01 = p.m1; m.m02 = p.m2; m.m03 = p.m3;
            m.m10 = p.m4; m.m11 = p.m5; m.m12 = p.m6; m.m13 = p.m7;
            m.m20 = p.m8; m.m21 = p.m9; m.m22 = p.m10; m.m23 = p.m11;
            m.m30 = p.m12; m.m31 = p.m13; m.m32 = p.m14; m.m33 = p.m15;
            return m;
        }

        [MethodImpl(MethodImplOptions.AggressiveInlining)]
        public static Vector3 ToUnity(HmdVector4_t v) => new Vector3(v.v0, v.v1, -v.v2);

        [MethodImpl(MethodImplOptions.AggressiveInlining)]
        public static Quaternion ToUnity(HmdQuaternionf_t q) => new Quaternion(-q.x, -q.y, q.z, q.w);
    }
}
