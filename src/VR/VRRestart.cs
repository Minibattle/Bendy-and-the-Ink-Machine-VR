using System;
using System.Diagnostics;
using System.IO;
using System.Text;
using UnityEngine;

namespace BendyVR.VR
{
    /// <summary>
    /// After the game is finished, going on past the credits restarts the whole game instead of going back to the title.
    /// The game's own way back (its "Reset" scene) leaves things broken in VR, the hands' look among them. The game is
    /// started again once this one has closed, with the same arguments, and the mod's black screen covers the gap.
    /// </summary>
    internal static class VRRestart
    {
        /// <summary>The apartment (the game's very end) was reached this session.</summary>
        public static bool GameFinished { get; set; }
        private static bool _started;

        /// <summary>Per scene load: the game resetting to its title after the end restarts instead.</summary>
        public static bool OnSceneLoaded(string scene)
        {
            if (!GameFinished || _started || scene != "Reset") return false;
            _started = true;
            try
            {
                string exe = Environment.ProcessPath;
                if (string.IsNullOrEmpty(exe) || !File.Exists(exe)) { ModLog.Warning("[VR] Restart after the ending: the game's exe was not found; going to the title instead."); return false; }
                string script = WriteScript(exe);
                var info = new ProcessStartInfo("cmd.exe", $"/c \"\"{script}\"\"")
                {
                    UseShellExecute = false,
                    CreateNoWindow = true,
                    WorkingDirectory = Path.GetDirectoryName(exe),
                };
                Process.Start(info);
                ModLog.Msg("[VR] The game is finished: restarting it rather than going back to the title.");
                VRSystem.BeginQuitBlack();
                Application.Quit();
                return true;
            }
            catch (Exception e)
            {
                ModLog.Warning($"[VR] Restart after the ending: {e.Message}; going to the title instead.");
                return false;
            }
        }

        /// <summary>
        /// A small batch file: waits for this game to close (at most about 30 s, and at least 3 s), then starts it again
        /// from its own folder. It runs under Windows and under Proton's own cmd alike.
        /// </summary>
        private static string WriteScript(string exe)
        {
            int pid = Process.GetCurrentProcess().Id;
            var args = new StringBuilder();
            var all = Environment.GetCommandLineArgs();
            for (int i = 1; i < all.Length; i++) args.Append(" \"").Append(all[i].Replace("\"", "")).Append('"');
            string dir = Path.GetDirectoryName(exe);
            var sb = new StringBuilder();
            sb.AppendLine("@echo off");
            sb.AppendLine("ping -n 4 127.0.0.1 >nul");
            sb.AppendLine("set n=0");
            sb.AppendLine(":wait");
            sb.AppendLine($"tasklist /FI \"PID eq {pid}\" 2>nul | find \"{pid}\" >nul || goto go");
            sb.AppendLine("set /a n+=1");
            sb.AppendLine("if %n% geq 30 goto go");
            sb.AppendLine("ping -n 2 127.0.0.1 >nul");
            sb.AppendLine("goto wait");
            sb.AppendLine(":go");
            sb.AppendLine($"start \"\" /D \"{dir}\" \"{exe}\"{args}");
            string path = Path.Combine(Path.GetTempPath(), "BendyVR_restart.cmd");
            File.WriteAllText(path, sb.ToString());
            return path;
        }

        /// <summary>For tests: the script that would be run, without running it.</summary>
        internal static string DebugScript() => File.ReadAllText(WriteScript(Environment.ProcessPath ?? "game.exe"));
    }
}
