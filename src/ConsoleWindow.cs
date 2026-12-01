using System;
using System.IO;
using System.Text.RegularExpressions;

namespace BendyVR
{
    /// <summary>BepInEx's console window, off unless asked for: its own setting is switched to match, from the next launch.</summary>
    internal static class ConsoleWindow
    {
        public static void Apply(bool show)
        {
            try
            {
                var path = Path.Combine(BepInEx.Paths.ConfigPath, "BepInEx.cfg");
                if (!File.Exists(path)) return;
                var text = File.ReadAllText(path);
                var updated = Regex.Replace(text, @"(?ms)(^\[Logging\.Console\].*?^\s*Enabled\s*=\s*)(true|false)", "${1}" + (show ? "true" : "false"));
                if (updated != text) File.WriteAllText(path, updated);
            }
            catch (Exception e) { ModLog.Warning($"Console setting: {e.Message}"); }
        }
    }
}
