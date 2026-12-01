using System;
using System.Collections.Generic;
using System.Globalization;
using System.IO;
using System.Runtime.InteropServices;
using System.Text.Json;
using BepInEx.Unity.IL2CPP.Hook;
using Il2CppInterop.Runtime;
using UnityEngine;

namespace BendyVR.Settings
{
    /// <summary>
    /// While the mod runs, the game's settings (Unity's PlayerPrefs) live in a file of the mod's own,
    /// BepInEx/config/BendyVR/BendyVR_Settings.json. Unity's own PlayerPrefs functions are hooked where the engine
    /// implements them, so every write the game makes lands in that file whichever of its code makes it, and the
    /// flat-screen settings are never written at all. A setting not yet changed in VR is read from the flat game's
    /// (unless VR has a default of its own). Options that make no sense in a headset read as off.
    /// </summary>
    internal static class VRPrefs
    {
        private static string FilePath => Path.Combine(ModPaths.Data, BendyVR.DevDump.Enabled ? "BendyVR_Settings_test.json" : "BendyVR_Settings.json");
        private static string OldGraphicsPath => Path.Combine(ModPaths.Data, BendyVR.DevDump.Enabled ? "BendyVR_Graphics_test.json" : "BendyVR_Graphics.json");

        private static readonly Dictionary<string, string> Values = new Dictionary<string, string>(StringComparer.Ordinal);
        private static readonly HashSet<string> Deleted = new HashSet<string>(StringComparer.Ordinal); // deleted in VR: read as missing
        private static readonly Dictionary<string, string> Defaults = new Dictionary<string, string>(StringComparer.Ordinal);
        private static readonly HashSet<string> ForcedOff = new HashSet<string>(StringComparer.Ordinal);
        private static bool _initialised, _dirty;

        public static string QualityKey { get; private set; }

        /// <summary>Before the game reads its settings: from the plugin's start.</summary>
        public static void Init()
        {
            if (_initialised) return;
            _initialised = true;

            string K(Func<string> get, string fallback)
            {
                try { var v = get(); return string.IsNullOrEmpty(v) ? fallback : v; } catch { return fallback; }
            }

            QualityKey = K(() => PlayerPrefsConstants.QUALITY, "QUALITY");
            // VR's own starting values, where the flat one would not suit a headset.
            Defaults[K(() => PlayerPrefsConstants.BLOOM, "BLOOM")] = "1";
            Defaults[K(() => PlayerPrefsConstants.VOLUMETRIC_LIGHT, "VOLUMETRIC_LIGHT")] = "1";
            Defaults[K(() => PlayerPrefsConstants.AMBIENT_OCCLUSION, "AMBIENT_OCCLUSION")] = "1";
            Defaults[K(() => PlayerPrefsConstants.GRAIN, "GRAIN")] = "0";
            Defaults[K(() => PlayerPrefsConstants.FILM_GRAIN, "FILM_GRAIN")] = "0";
            Defaults[K(() => PlayerPrefsConstants.FOG, "FOG")] = "1";
            Defaults[K(() => PlayerPrefsConstants.SHADOWS, "SHADOWS")] = "1";
            Defaults[K(() => PlayerPrefsConstants.DUST_PARTICLES, "DUST_PARTICLES")] = "1";
            Defaults[K(() => PlayerPrefsConstants.TOGGLE_RUN, "TOGGLE_RUN")] = "1"; // clicking the stick to run suits VR better

            ForcedOff.Add(K(() => PlayerPrefsConstants.CROSSHAIR, "CROSSHAIR"));
            ForcedOff.Add(K(() => PlayerPrefsConstants.VIEW_BOBBING, "VIEW_BOBBING"));
            ForcedOff.Add(K(() => PlayerPrefsConstants.VIEW_SWAYING, "VIEW_SWAYING"));
            ForcedOff.Add(K(() => PlayerPrefsConstants.MOTION_BLUR, "MOTION_BLUR"));
            ForcedOff.Add(K(() => PlayerPrefsConstants.DOF, "DOF"));
            ForcedOff.Add(K(() => PlayerPrefsConstants.ANTI_ALIASING, "ANTI_ALIASING")); // the eyes use MSAA; temporal AA smears between them
            ForcedOff.Add(K(() => PlayerPrefsConstants.V_SYNC, "V_SYNC")); // the compositor paces frames

            try { _flatQuality = QualitySettings.GetQualityLevel(); } catch { }
            Load();
            Hook();
        }

        private static int _flatQuality = -1;

        /// <summary>
        /// On quit: Unity itself remembers the quality level the game ends on and starts the next launch with it,
        /// mod or no mod. The level the flat game started with is put back first, so that is what it remembers.
        /// </summary>
        public static void LeaveFlatQuality()
        {
            try { if (_flatQuality >= 0 && QualitySettings.GetQualityLevel() != _flatQuality) QualitySettings.SetQualityLevel(_flatQuality, false); }
            catch { /* quitting */ }
        }

        // ------------------------------------------------------------------ the file

        private static void Load()
        {
            try
            {
                var path = File.Exists(FilePath) ? FilePath : OldGraphicsPath; // the earlier graphics-only file carries over
                if (!File.Exists(path)) return;
                var dict = JsonSerializer.Deserialize<Dictionary<string, string>>(File.ReadAllText(path));
                if (dict == null) return;
                foreach (var kv in dict)
                {
                    if (kv.Key.StartsWith("-")) Deleted.Add(kv.Key.Substring(1));
                    else Values[kv.Key] = kv.Value;
                }
                if (path != FilePath) _dirty = true;
                ModLog.Msg($"[VR] VR settings: {Values.Count} values from {path}");
            }
            catch (Exception e) { ModLog.Warning($"[VR] Could not read the VR settings, using defaults: {e.Message}"); }
        }

        /// <summary>Written when the game saves its settings, and on quit.</summary>
        public static void Flush()
        {
            if (!_dirty || !_initialised) return;
            try
            {
                var all = new Dictionary<string, string>(Values, StringComparer.Ordinal);
                foreach (var k in Deleted) all["-" + k] = "";
                File.WriteAllText(FilePath, JsonSerializer.Serialize(all, new JsonSerializerOptions { WriteIndented = true }));
                _dirty = false;
            }
            catch (Exception e) { ModLog.Warning($"[VR] Could not save the VR settings: {e.Message}"); }
        }

        // ------------------------------------------------------------------ reading and writing (also for the mod's own options)

        private static bool TryGet(string key, out string value)
        {
            value = null;
            if (key == null) return false;
            if (ForcedOff.Contains(key)) { value = "0"; return true; }
            if (Values.TryGetValue(key, out value)) return true;
            if (Deleted.Contains(key)) return false;
            if (Defaults.TryGetValue(key, out value)) return true;
            if (key == QualityKey) { value = MediumQualityIndex().ToString(CultureInfo.InvariantCulture); return true; }
            return false;
        }

        public static void Set(string key, string value)
        {
            if (key == null || ForcedOff.Contains(key)) return;
            Deleted.Remove(key);
            if (Values.TryGetValue(key, out var old) && old == value) return;
            Values[key] = value;
            _dirty = true;
        }

        public static void Set(string key, int value) => Set(key, value.ToString(CultureInfo.InvariantCulture));

        public static int GetInt(string key, Func<int> fallback) =>
            TryGet(key, out var s) ? ParseInt(s, 0) : fallback();

        public static int MediumQualityIndex()
        {
            try
            {
                var names = QualitySettings.names;
                for (int i = 0; i < names.Length; i++)
                    if (names[i] != null && names[i].IndexOf("medium", StringComparison.OrdinalIgnoreCase) >= 0) return i;
                return Mathf.Clamp(names.Length / 2, 0, Mathf.Max(0, names.Length - 1));
            }
            catch { return 1; }
        }

        private static int ParseInt(string s, int fallback)
        {
            if (int.TryParse(s, NumberStyles.Integer, CultureInfo.InvariantCulture, out var i)) return i;
            if (float.TryParse(s, NumberStyles.Float, CultureInfo.InvariantCulture, out var f)) return (int)f;
            return fallback;
        }

        private static float ParseFloat(string s, float fallback) =>
            float.TryParse(s, NumberStyles.Float, CultureInfo.InvariantCulture, out var f) ? f : fallback;

        // ------------------------------------------------------------------ Unity's PlayerPrefs, hooked in the engine

        [UnmanagedFunctionPointer(CallingConvention.Cdecl)] [return: MarshalAs(UnmanagedType.U1)] private delegate bool SetIntFn(IntPtr key, int value);
        [UnmanagedFunctionPointer(CallingConvention.Cdecl)] [return: MarshalAs(UnmanagedType.U1)] private delegate bool SetFloatFn(IntPtr key, float value);
        [UnmanagedFunctionPointer(CallingConvention.Cdecl)] [return: MarshalAs(UnmanagedType.U1)] private delegate bool SetStringFn(IntPtr key, IntPtr value);
        [UnmanagedFunctionPointer(CallingConvention.Cdecl)] private delegate int GetIntFn(IntPtr key, int fallback);
        [UnmanagedFunctionPointer(CallingConvention.Cdecl)] private delegate float GetFloatFn(IntPtr key, float fallback);
        [UnmanagedFunctionPointer(CallingConvention.Cdecl)] private delegate IntPtr GetStringFn(IntPtr key, IntPtr fallback);
        [UnmanagedFunctionPointer(CallingConvention.Cdecl)] [return: MarshalAs(UnmanagedType.U1)] private delegate bool HasKeyFn(IntPtr key);
        [UnmanagedFunctionPointer(CallingConvention.Cdecl)] private delegate void KeyFn(IntPtr key);
        [UnmanagedFunctionPointer(CallingConvention.Cdecl)] private delegate void VoidFn();

        // Kept alive for as long as the hooks are in: the engine calls straight into them.
        private static readonly List<object> Keep = new List<object>();
        private static GetIntFn _getInt;
        private static GetFloatFn _getFloat;
        private static GetStringFn _getString;
        private static HasKeyFn _hasKey;

        private static void Hook()
        {
            int ok = 0;
            ok += Detour<SetIntFn>("UnityEngine.PlayerPrefs::TrySetInt(System.String,System.Int32)", (k, v) => { Set(Str(k), v.ToString(CultureInfo.InvariantCulture)); return true; }, out _);
            ok += Detour<SetFloatFn>("UnityEngine.PlayerPrefs::TrySetFloat(System.String,System.Single)", (k, v) => { Set(Str(k), v.ToString("R", CultureInfo.InvariantCulture)); return true; }, out _);
            ok += Detour<SetStringFn>("UnityEngine.PlayerPrefs::TrySetSetString(System.String,System.String)", (k, v) => { Set(Str(k), Str(v) ?? ""); return true; }, out _);
            ok += Detour<GetIntFn>("UnityEngine.PlayerPrefs::GetInt(System.String,System.Int32)", (k, d) => TryGet(Str(k), out var s) ? ParseInt(s, d) : _getInt(k, d), out _getInt);
            ok += Detour<GetFloatFn>("UnityEngine.PlayerPrefs::GetFloat(System.String,System.Single)", (k, d) => TryGet(Str(k), out var s) ? ParseFloat(s, d) : _getFloat(k, d), out _getFloat);
            ok += Detour<GetStringFn>("UnityEngine.PlayerPrefs::GetString(System.String,System.String)", (k, d) => TryGet(Str(k), out var s) ? IL2CPP.ManagedStringToIl2Cpp(s) : _getString(k, d), out _getString);
            ok += Detour<HasKeyFn>("UnityEngine.PlayerPrefs::HasKey(System.String)", k => { var key = Str(k); return TryGet(key, out _) || (!Deleted.Contains(key) && _hasKey(k)); }, out _hasKey);
            ok += Detour<KeyFn>("UnityEngine.PlayerPrefs::DeleteKey(System.String)", k => { var key = Str(k); if (key == null) return; Values.Remove(key); Deleted.Add(key); _dirty = true; }, out _);
            ok += Detour<VoidFn>("UnityEngine.PlayerPrefs::DeleteAll()", () => { Values.Clear(); _dirty = true; }, out _);
            ok += Detour<VoidFn>("UnityEngine.PlayerPrefs::Save()", Flush, out _);
            ModLog.Msg($"[VR] Settings go to the VR settings file ({ok} of 10 PlayerPrefs functions hooked).");
        }

        private static string Str(IntPtr s) => s == IntPtr.Zero ? null : IL2CPP.Il2CppStringToManaged(s);

        private static int Detour<T>(string name, T to, out T original) where T : Delegate
        {
            original = null;
            try
            {
                var at = IL2CPP.il2cpp_resolve_icall(name);
                if (at == IntPtr.Zero) { ModLog.Warning($"[VR] Not found: {name}"); return 0; }
                Keep.Add(to);
                Keep.Add(INativeDetour.CreateAndApply(at, to, out original));
                return 1;
            }
            catch (Exception e) { ModLog.Warning($"[VR] Could not hook {name}: {e.Message}"); return 0; }
        }
    }
}
