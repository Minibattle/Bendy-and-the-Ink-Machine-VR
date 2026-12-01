using System;
using System.Collections;
using System.Collections.Generic;
using System.IO;
using BepInEx;
using BepInEx.Logging;
using UnityEngine;

namespace BendyVR
{
    /// <summary>The mod's log, written to BepInEx's LogOutput.log.</summary>
    internal static class ModLog
    {
        internal static ManualLogSource Source;
        public static void Msg(string s) => Source?.LogMessage(s);
        public static void Warning(string s) => Source?.LogWarning(s);
        public static void Error(string s) => Source?.LogError(s);
    }

    /// <summary>Where the mod keeps its files.</summary>
    internal static class ModPaths
    {
        /// <summary>BepInEx/config/BendyVR: graphics settings, controller bindings, test files.</summary>
        public static string Data
        {
            get
            {
                var d = Path.Combine(Paths.ConfigPath, "BendyVR");
                Directory.CreateDirectory(d);
                return d;
            }
        }

        public static string GameRoot => Paths.GameRootPath;
        public static string Plugin => Path.GetDirectoryName(typeof(ModPaths).Assembly.Location) ?? Paths.PluginPath;
    }

    /// <summary>
    /// The mod's per-frame hooks, on a component of its own (BepInEx has no update callbacks), and a small coroutine
    /// runner for plain C# iterators: null waits a frame, a nested iterator runs to its end first,
    /// WaitForSecondsRealtime waits that long.
    /// </summary>
    public class ModRunner : MonoBehaviour
    {
        public ModRunner(IntPtr ptr) : base(ptr) { }

        private static readonly List<Stack<IEnumerator>> Running = new List<Stack<IEnumerator>>();
        private static readonly List<float> WaitUntil = new List<float>();

        public static void Start(IEnumerator routine)
        {
            var s = new Stack<IEnumerator>();
            s.Push(routine);
            Running.Add(s);
            WaitUntil.Add(0f);
        }

        private void Update()
        {
            BendyVRMod.OnUpdate();
            for (int i = Running.Count - 1; i >= 0; i--)
            {
                if (Time.realtimeSinceStartup < WaitUntil[i]) continue;
                var s = Running[i];
                try
                {
                    while (s.Count > 0)
                    {
                        var top = s.Peek();
                        if (!top.MoveNext()) { s.Pop(); continue; }
                        var y = top.Current;
                        if (y is IEnumerator nested) { s.Push(nested); continue; }
                        if (y is WaitForSecondsRealtime w) WaitUntil[i] = Time.realtimeSinceStartup + w.waitTime;
                        break;
                    }
                }
                catch (Exception e) { ModLog.Error($"Coroutine: {e}"); s.Clear(); }
                if (s.Count == 0) { Running.RemoveAt(i); WaitUntil.RemoveAt(i); }
            }
        }

        private void FixedUpdate() => BendyVRMod.OnFixedUpdate();
        private void LateUpdate() => BendyVRMod.OnLateUpdate();
        private void OnApplicationQuit() => BendyVRMod.OnApplicationQuit();
    }
}
