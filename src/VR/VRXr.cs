using System;
using System.Collections.Generic;
using System.IO;
using System.Runtime.InteropServices;
using System.Text;
using Microsoft.Win32;
using UnityEngine;

namespace BendyVR.VR
{
    /// <summary>
    /// Headsets run without SteamVR, through OpenXR: Virtual Desktop's own runtime (VDXR), Meta Quest over Link or Air
    /// Link (the Meta Horizon / Oculus runtime), Windows Mixed Reality, Pimax and others. The work is done by the native
    /// plugin bendyvr_xr.dll (native/bendyvr_xr.c); this side picks the runtime and turns its poses into the mod's.
    /// SteamVR, when it is running, is still used as before: this is for when it is not.
    /// </summary>
    internal static class VRXr
    {
        private const string Native = "bendyvr_xr";

        [DllImport(Native, CharSet = CharSet.Unicode)] private static extern int bxr_open(string loaderPath, string runtimeJson, [Out] byte[] runtimeName, int nameLen, [Out] byte[] systemName, int sysLen);
        [DllImport(Native)] private static extern void bxr_close();
        [DllImport(Native)] private static extern void bxr_view_size(out uint w, out uint h);
        [DllImport(Native)] private static extern int bxr_start(IntPtr anyTexture, uint w, uint h, out int floorKind);
        [DllImport(Native)] private static extern void bxr_set_textures(IntPtr left, IntPtr right);
        [DllImport(Native)] private static extern int bxr_poll();
        [DllImport(Native)] private static extern int bxr_wait_frame();
        [DllImport(Native)] private static extern long bxr_locate(float framesAhead, [Out] float[] result);
        [DllImport(Native)] private static extern void bxr_store_slot(int slot, [In] float[] eyes);
        [DllImport(Native)] private static extern int bxr_input(long time, [Out] XrHand[] hands);
        [DllImport(Native)] private static extern void bxr_haptic(int hand, float seconds, float frequency, float amplitude);
        [DllImport(Native)] private static extern IntPtr bxr_render_event();
        [DllImport(Native, CharSet = CharSet.Ansi)] private static extern int bxr_take_log(StringBuilder buf, int len);

        [StructLayout(LayoutKind.Sequential)]
        internal struct XrHand
        {
            public float Trigger, Grip, StickX, StickY;
            public int Primary, Secondary, Menu, StickClick, ThumbTouch, TriggerTouch, PoseValid, VelocityValid;
            public float Qx, Qy, Qz, Qw, Px, Py, Pz;
            public float Vx, Vy, Vz;
        }

        public static bool Open { get; private set; }
        public static bool Started { get; private set; }
        public static string RuntimeName { get; private set; } = "";
        public static uint RecommendedWidth, RecommendedHeight;
        public static IntPtr RenderEvent { get; private set; }

        /// <summary>Head-level spaces put the origin at your eyes: the floor is this far below.</summary>
        private static float _floorLift;

        private static readonly float[] Located = new float[32];
        private static readonly float[] SlotEyes = new float[22];
        public static readonly XrHand[] Hands = new XrHand[2];
        public static long PoseTime { get; private set; }
        public static bool Focused { get; private set; }
        private static bool _exitLogged;

        /// <summary>Tries each runtime that could have a headset on, SteamVR's excepted. True with a headset found.</summary>
        public static bool TryOpen()
        {
            string loader = Path.Combine(ModPaths.Plugin, "openxr_loader.dll");
            if (!File.Exists(loader)) { ModLog.Warning("[VR] OpenXR: openxr_loader.dll is missing from the mod's folder."); return false; }
            foreach (var (json, why) in Candidates())
            {
                var nameBuf = new byte[128];
                var systemBuf = new byte[256];
                int r;
                try { r = bxr_open(loader, json, nameBuf, nameBuf.Length, systemBuf, systemBuf.Length); }
                catch (Exception e) { ModLog.Warning($"[VR] OpenXR plugin could not run: {e.Message}"); return false; }
                FlushLog();
                string name = Text(nameBuf), system = Text(systemBuf);
                if (r == 0)
                {
                    RuntimeName = name;
                    bxr_view_size(out RecommendedWidth, out RecommendedHeight);
                    RenderEvent = bxr_render_event();
                    Open = true;
                    ModLog.Msg($"[VR] OpenXR: {RuntimeName} ({why}) with headset '{system}', {RecommendedWidth}x{RecommendedHeight} per eye recommended.");
                    return true;
                }
                ModLog.Msg($"[VR] OpenXR: {(name.Length > 0 ? name : json ?? "the system runtime")} ({why}) has no headset ready ({r}).");
                bxr_close();
            }
            return false;
        }

        /// <summary>The runtimes worth trying, best first: (runtime json, or null for the system's own; why it is tried).</summary>
        private static IEnumerable<(string, string)> Candidates()
        {
            var seen = new HashSet<string>(StringComparer.OrdinalIgnoreCase);
            // A launcher (Virtual Desktop's games list, for one) can name the runtime for this game alone.
            string env = Environment.GetEnvironmentVariable("XR_RUNTIME_JSON");
            if (!string.IsNullOrEmpty(env) && File.Exists(env) && !IsSteamVR(env) && seen.Add(env)) yield return (env, "chosen by the launcher");

            string vd = VirtualDesktopRuntime();
            if (vd != null && seen.Add(vd)) yield return (vd, "Virtual Desktop is streaming");

            string active = ActiveRuntime();
            if (active != null && !IsSteamVR(active) && seen.Add(active)) yield return (active, "the system's OpenXR runtime");
            else if (active != null && IsSteamVR(active)) ModLog.Msg("[VR] OpenXR: the system runtime is SteamVR's, which is not running: not started.");

            if (Running("OVRServer_x64"))
                foreach (var meta in AvailableRuntimes())
                    if (meta.IndexOf("oculus_openxr", StringComparison.OrdinalIgnoreCase) >= 0 && File.Exists(meta) && seen.Add(meta))
                        yield return (meta, "the Meta Quest Link app is running");
        }

        private static bool IsSteamVR(string json) => json.IndexOf("steamxr", StringComparison.OrdinalIgnoreCase) >= 0
                                                     || json.IndexOf(@"\SteamVR\", StringComparison.OrdinalIgnoreCase) >= 0;

        private static string ActiveRuntime()
        {
            try
            {
                using var k = Registry.LocalMachine.OpenSubKey(@"SOFTWARE\Khronos\OpenXR\1");
                var v = k?.GetValue("ActiveRuntime") as string;
                return string.IsNullOrEmpty(v) ? null : Environment.ExpandEnvironmentVariables(v);
            }
            catch { return null; }
        }

        private static IEnumerable<string> AvailableRuntimes()
        {
            string[] names = Array.Empty<string>();
            try
            {
                using var k = Registry.LocalMachine.OpenSubKey(@"SOFTWARE\Khronos\OpenXR\1\AvailableRuntimes");
                if (k != null) names = k.GetValueNames();
            }
            catch { }
            return names;
        }

        /// <summary>Virtual Desktop's streamer running, and its OpenXR runtime beside it.</summary>
        private static string VirtualDesktopRuntime()
        {
            try
            {
                foreach (var p in System.Diagnostics.Process.GetProcesses())
                {
                    string n;
                    try { n = p.ProcessName; } catch { p.Dispose(); continue; }
                    if (n.IndexOf("VirtualDesktop.Streamer", StringComparison.OrdinalIgnoreCase) < 0) { p.Dispose(); continue; }
                    string dir = null;
                    try { dir = Path.GetDirectoryName(p.MainModule.FileName); } catch { }
                    p.Dispose();
                    foreach (var d in new[] { dir, @"C:\Program Files\Virtual Desktop Streamer" })
                    {
                        if (d == null) continue;
                        var xr = Path.Combine(d, "OpenXR");
                        if (!Directory.Exists(xr)) continue;
                        foreach (var f in Directory.GetFiles(xr, "*.json"))
                            if (Path.GetFileName(f).IndexOf("openxr", StringComparison.OrdinalIgnoreCase) >= 0) return f;
                    }
                    ModLog.Msg("[VR] OpenXR: Virtual Desktop is running but its OpenXR runtime (VDXR) was not found beside it.");
                    return null;
                }
            }
            catch { }
            return null;
        }

        private static bool Running(string name)
        {
            try { var f = System.Diagnostics.Process.GetProcessesByName(name); bool any = f.Length > 0; foreach (var p in f) p.Dispose(); return any; }
            catch { return false; }
        }

        /// <summary>The session, on the device Unity draws with (found from one of its textures).</summary>
        public static bool Start(RenderTexture anyEye, uint w, uint h)
        {
            if (!Open || Started) return Started;
            int r = bxr_start(anyEye.GetNativeTexturePtr(), w, h, out int floor);
            FlushLog();
            if (r != 0) { ModLog.Error($"[VR] OpenXR session could not start ({r})."); return false; }
            // A head-level space (no floor known): put the floor your eye height below where you started.
            _floorLift = floor == 2 ? VRConfig.PlayerEyeHeight.Value : 0f;
            ModLog.Msg($"[VR] OpenXR session: {(floor == 3 ? "play area floor" : floor == 2 ? "no floor from the headset; floor set by your eye height" : "floor level")}.");
            Started = true;
            return true;
        }

        public static void SetTextures(RenderTexture left, RenderTexture right) =>
            bxr_set_textures(left != null ? left.GetNativeTexturePtr() : IntPtr.Zero, right != null ? right.GetNativeTexturePtr() : IntPtr.Zero);

        /// <summary>Per frame: the runtime's news. Returns true when the play space was recentred.</summary>
        public static bool Poll()
        {
            if (!Started) return false;
            int f = bxr_poll();
            FlushLog();
            Focused = (f & 4) != 0;
            if ((f & 16) != 0 && !_exitLogged) { _exitLogged = true; ModLog.Warning("[VR] OpenXR: the runtime is closing the session (headset or runtime gone)."); }
            return (f & 8) != 0;
        }

        /// <summary>
        /// Waits for the runtime's next frame (this paces the game, as SteamVR's wait does on its side). The head, eyes
        /// and hands are then located for that frame's own display time, and it is submitted with that same time.
        /// </summary>
        public static void WaitFrame()
        {
            if (!Started) return;
            try { bxr_wait_frame(); } catch { }
            FlushLog();
        }

        /// <summary>Head and eyes for the frame about to be built. False until the runtime has started showing frames.</summary>
        public static bool Locate(float framesAhead, out Vector3 headPos, out Quaternion headRot,
            out Vector3 leftPos, out Quaternion leftRot, out Vector3 rightPos, out Quaternion rightRot, out Vector4 leftTan, out Vector4 rightTan, out float hz)
        {
            headPos = leftPos = rightPos = Vector3.zero;
            headRot = leftRot = rightRot = Quaternion.identity;
            leftTan = rightTan = Vector4.zero;
            hz = 0f;
            if (!Started) return false;
            PoseTime = bxr_locate(framesAhead, Located);
            hz = Located[31];
            if (PoseTime == 0 || Located[7] < 0.5f || Located[30] < 0.5f) return false;
            ToUnity(Located, 0, out headPos, out headRot);
            ToUnity(Located, 8, out leftPos, out leftRot);
            ToUnity(Located, 19, out rightPos, out rightRot);
            leftTan = Tangents(Located, 15);
            rightTan = Tangents(Located, 26);
            Array.Copy(Located, 8, SlotEyes, 0, 22);
            return true;
        }

        /// <summary>The eyes the queued frame was drawn with go with it to the headset.</summary>
        public static void StoreSlot(int slot) { if (Started) bxr_store_slot(slot, SlotEyes); }

        /// <summary>Both controllers, read for the poses' time. False without input (not focused).</summary>
        public static bool ReadInput()
        {
            if (!Started) return false;
            return bxr_input(PoseTime, Hands) == 0;
        }

        public static void Haptic(Hand hand, float seconds, float frequency, float amplitude)
        {
            if (Started) bxr_haptic((int)hand, seconds, frequency, amplitude);
        }

        public static void Close()
        {
            if (!Open) return;
            try { bxr_close(); } catch { }
            Open = Started = false;
        }

        // ---- OpenXR's axes are SteamVR's (right-handed, -Z forward): the same mirror into Unity.

        private static void ToUnity(float[] a, int i, out Vector3 pos, out Quaternion rot)
        {
            rot = new Quaternion(-a[i], -a[i + 1], a[i + 2], a[i + 3]);
            pos = new Vector3(a[i + 4], a[i + 5] + _floorLift, -a[i + 6]);
        }

        public static void HandToUnity(in XrHand h, out Vector3 pos, out Quaternion rot)
        {
            rot = new Quaternion(-h.Qx, -h.Qy, h.Qz, h.Qw);
            pos = new Vector3(h.Px, h.Py + _floorLift, -h.Pz);
        }

        /// <summary>Lens edges as SteamVR gives them: left, right, top (negative is up), bottom.</summary>
        private static Vector4 Tangents(float[] a, int i) =>
            new Vector4(Mathf.Tan(a[i]), Mathf.Tan(a[i + 1]), -Mathf.Tan(a[i + 2]), -Mathf.Tan(a[i + 3]));

        private static string Text(byte[] b)
        {
            int n = Array.IndexOf(b, (byte)0);
            return Encoding.UTF8.GetString(b, 0, n < 0 ? b.Length : n);
        }

        private static readonly StringBuilder LogBuf = new StringBuilder(8192);

        private static void FlushLog()
        {
            try
            {
                LogBuf.Clear();
                if (bxr_take_log(LogBuf, LogBuf.Capacity) <= 0) return;
                foreach (var line in LogBuf.ToString().Split('\n'))
                    if (line.Length > 0) ModLog.Msg("[VR] OpenXR: " + line);
            }
            catch { }
        }
    }
}
