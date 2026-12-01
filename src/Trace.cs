using System;
using System.Collections.Generic;
using System.Diagnostics;
using System.IO;
using System.Threading;

namespace BendyVR
{
    /// <summary>
    /// Crash and hang breadcrumbs.
    /// Always on (cheap): each step records its label in a small in-memory ring. A background watchdog writes that
    /// ring to UserData/BendyVR_hang.log if the main thread stops reaching steps for 10 seconds.
    /// Optional (empty file UserData/BendyVR_trace): the first few hits of each label are also written straight
    /// to disk, so the last line of UserData/BendyVR_trace.log shows where a native crash hit.
    /// </summary>
    internal static class Trace
    {
        public static readonly bool On =
            File.Exists(Path.Combine(ModPaths.Data, "BendyVR_trace"));

        private const int RingSize = 64;
        private static readonly string[] Ring = new string[RingSize];
        private static readonly long[] RingTicks = new long[RingSize];
        private static int _ringPos;
        private static long _lastTick;
        private static readonly Stopwatch Clock = Stopwatch.StartNew();

        private static FileStream _fs;
        private static readonly Dictionary<string, int> Hits = new Dictionary<string, int>();
        private static Thread _watchdog;
        private static bool _reported;

        // ---- frame time breakdown: the time between two steps belongs to the earlier one
        private const double ReportSeconds = 10;
        private static readonly Dictionary<string, long> Spent = new Dictionary<string, long>();
        private static string _lastLabel;
        private static long _lastStepTicks, _reportStart, _frameStart, _worstFrame;
        private static int _frames;

        private static void Account(string label)
        {
            long ticks = Clock.ElapsedTicks;
            if (_lastLabel != null)
            {
                Spent.TryGetValue(_lastLabel, out long had);
                Spent[_lastLabel] = had + (ticks - _lastStepTicks);
            }
            _lastLabel = label;
            _lastStepTicks = ticks;

            if (label != "late: begin") return;
            if (_frameStart != 0) _worstFrame = Math.Max(_worstFrame, ticks - _frameStart);
            _frameStart = ticks;
            _frames++;
            if (_reportStart == 0) { _reportStart = ticks; return; }
            double seconds = (ticks - _reportStart) / (double)Stopwatch.Frequency;
            if (seconds < ReportSeconds) return;

            double msPerTick = 1000.0 / Stopwatch.Frequency;
            var parts = new List<KeyValuePair<string, long>>(Spent);
            parts.Sort((a, b) => b.Value.CompareTo(a.Value));
            var sb = new System.Text.StringBuilder();
            for (int k = 0; k < parts.Count && k < 10; k++)
                sb.Append($"{parts[k].Key} {parts[k].Value * msPerTick / _frames:F2}, ");
            ModLog.Msg($"[VR] Frame time {seconds * 1000.0 / _frames:F1} ms average, {_worstFrame * msPerTick:F1} worst, over {_frames} frames. Per frame: {sb}");
            Spent.Clear();
            _frames = 0;
            _worstFrame = 0;
            _reportStart = ticks;
        }

        public static void Step(string label)
        {
            if (On) Account(label); // the frame time report: only with tracing on
            long now = Clock.ElapsedMilliseconds;
            int i = _ringPos;
            Ring[i] = label;
            RingTicks[i] = now;
            _ringPos = (i + 1) % RingSize;
            Volatile.Write(ref _lastTick, now);
            if (_reported) _reported = false;

            if (!On) return;
            Hits.TryGetValue(label, out int n);
            if (n >= 3) return;
            Hits[label] = n + 1;
            try
            {
                _fs ??= new FileStream(Path.Combine(ModPaths.Data, "BendyVR_trace.log"),
                    FileMode.Create, FileAccess.Write, FileShare.Read, 1, FileOptions.WriteThrough);
                var b = System.Text.Encoding.UTF8.GetBytes($"{DateTime.Now:HH:mm:ss.fff} [{Environment.CurrentManagedThreadId}] {label}\n");
                _fs.Write(b, 0, b.Length);
                _fs.Flush(true);
            }
            catch { /* ignore */ }
        }

        public static void StartWatchdog()
        {
            if (_watchdog != null) return;
            _watchdog = new Thread(Watch) { IsBackground = true, Name = "BendyVR watchdog", Priority = ThreadPriority.BelowNormal };
            _watchdog.Start();
        }

        private static void Watch()
        {
            while (true)
            {
                Thread.Sleep(2000);
                long last = Volatile.Read(ref _lastTick);
                if (last == 0 || _reported) continue;
                long stalled = Clock.ElapsedMilliseconds - last;
                if (stalled < 10000) continue;
                _reported = true;
                try
                {
                    var lines = new List<string> { $"{DateTime.Now:HH:mm:ss} main thread has not progressed for {stalled / 1000}s. Last steps (oldest first):" };
                    int start = _ringPos;
                    for (int k = 0; k < RingSize; k++)
                    {
                        int idx = (start + k) % RingSize;
                        if (Ring[idx] == null) continue;
                        lines.Add($"  -{(Clock.ElapsedMilliseconds - RingTicks[idx]) / 1000.0:F1}s  {Ring[idx]}");
                    }
                    File.WriteAllLines(Path.Combine(ModPaths.Data, "BendyVR_hang.log"), lines);
                    ModLog.Warning($"[VR] Main thread stalled for {stalled / 1000}s after '{Ring[(start + RingSize - 1) % RingSize]}'. Details in UserData/BendyVR_hang.log");
                }
                catch { /* ignore */ }
            }
        }
    }
}
