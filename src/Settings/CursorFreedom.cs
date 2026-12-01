using System;
using System.Collections.Generic;
using System.Runtime.InteropServices;
using BepInEx.Unity.IL2CPP.Hook;
using Il2CppInterop.Runtime;
using UnityEngine;

namespace BendyVR.Settings
{
    /// <summary>
    /// The desktop mouse belongs to the player in VR: nothing may lock it to the game window or hide it. The game sets
    /// both from all over (menus, the look code, pausing), so Unity's own two setters are switched off at the engine:
    /// the cursor is left free and showing once, and stays so.
    /// </summary>
    internal static class CursorFreedom
    {
        [UnmanagedFunctionPointer(CallingConvention.Cdecl)] private delegate void SetLockFn(int mode);
        [UnmanagedFunctionPointer(CallingConvention.Cdecl)] private delegate void SetVisibleFn([MarshalAs(UnmanagedType.U1)] bool visible);

        private static readonly List<object> Keep = new List<object>(); // the engine calls straight into these
        private static bool _done;

        public static void Install()
        {
            if (_done) return;
            _done = true;
            try { Cursor.lockState = CursorLockMode.None; Cursor.visible = true; } catch { }
            int ok = 0;
            ok += Detour<SetLockFn>("UnityEngine.Cursor::set_lockState(UnityEngine.CursorLockMode)", _ => { });
            ok += Detour<SetVisibleFn>("UnityEngine.Cursor::set_visible(System.Boolean)", _ => { });
            ModLog.Msg($"[VR] The mouse cursor is left alone: never locked or hidden ({ok} of 2 setters switched off).");
        }

        private static int Detour<T>(string name, T to) where T : Delegate
        {
            try
            {
                var at = IL2CPP.il2cpp_resolve_icall(name);
                if (at == IntPtr.Zero) { ModLog.Warning($"[VR] Not found: {name}"); return 0; }
                Keep.Add(to);
                Keep.Add(INativeDetour.CreateAndApply(at, to, out T _));
                return 1;
            }
            catch (Exception e) { ModLog.Warning($"[VR] Could not hook {name}: {e.Message}"); return 0; }
        }
    }
}
