using System;
using System.Collections.Generic;
using System.IO;
using System.IO.Compression;
using System.Net.Http;
using System.Text.Json;
using System.Text.RegularExpressions;
using System.Threading.Tasks;

namespace BendyVR
{
    /// <summary>
    /// Updates the mod from its GitHub releases. At start (off the main thread) it reads the newest release's tag; if
    /// that version is higher than this one, it downloads the release's "Update-Files" zip and puts its files in the
    /// game folder, ready for the next launch. The files in use (the mod's own DLLs) are moved aside rather than
    /// overwritten, and removed on the next start. Turned off in the VR settings ("Mod Auto-Updater").
    /// </summary>
    internal static class VRUpdater
    {
        public const string Version = "1.1";
        private const string LatestRelease = "https://api.github.com/repos/Minibattle/Bendy-and-the-Ink-Machine-VR/releases/latest";
        private const string AssetPrefix = "Update-Files";
        private const string OldSuffix = ".bendyvr-old";
        private const string NewSuffix = ".bendyvr-new";

        /// <summary>Set once an update has been put in place: the version it brings (shown in the menu).</summary>
        public static volatile string Installed;
        private static bool _told;

        private static string Root => Path.GetFullPath(ModPaths.GameRoot);
        private static string OldList => Path.Combine(ModPaths.Data, "update_old_files.txt");

        public static void Start()
        {
            RemoveOldFiles();
            if (!VRConfig.AutoUpdate.Value) { ModLog.Msg("[Update] Auto-update is off."); return; }
            Task.Run(async () =>
            {
                try { await CheckAndInstall(); }
                catch (Exception e) { ModLog.Warning($"[Update] Could not check for an update: {e.Message}"); }
            });
        }

        /// <summary>Main thread, once the menu is up: says an update was installed.</summary>
        public static void TellIfInstalled()
        {
            if (_told || Installed == null) return;
            _told = true;
            try { GameManager.Instance?.ShowSubtitles($"BendyVR {Installed} installed. Restart the game to use it.", 10f); }
            catch { /* the message is in the log as well */ }
        }

        private static async Task CheckAndInstall()
        {
            using var http = new HttpClient { Timeout = TimeSpan.FromSeconds(30) };
            http.DefaultRequestHeaders.UserAgent.ParseAdd("BendyVR-Updater");
            http.DefaultRequestHeaders.Accept.ParseAdd("application/vnd.github+json");

            using var res = await http.GetAsync(LatestRelease);
            if (res.StatusCode == System.Net.HttpStatusCode.NotFound) { ModLog.Msg("[Update] No release published yet (or the repository is private)."); return; }
            if (!res.IsSuccessStatusCode) { ModLog.Warning($"[Update] GitHub answered {(int)res.StatusCode}."); return; }

            using var doc = JsonDocument.Parse(await res.Content.ReadAsStringAsync());
            var rel = doc.RootElement;
            string tag = rel.TryGetProperty("tag_name", out var t) ? t.GetString() ?? "" : "";
            var latest = Parse(tag);
            var current = Parse(Version);
            if (latest == null) { ModLog.Warning($"[Update] The newest release's tag '{tag}' has no version number."); return; }
            if (latest.CompareTo(current) <= 0) { ModLog.Msg($"[Update] Up to date ({Version}; newest release {tag})."); return; }

            string url = null, name = null;
            if (rel.TryGetProperty("assets", out var assets))
                foreach (var a in assets.EnumerateArray())
                {
                    string n = a.TryGetProperty("name", out var an) ? an.GetString() ?? "" : "";
                    if (n.StartsWith(AssetPrefix, StringComparison.OrdinalIgnoreCase) && n.EndsWith(".zip", StringComparison.OrdinalIgnoreCase))
                    { url = a.GetProperty("browser_download_url").GetString(); name = n; break; }
                }
            if (url == null) { ModLog.Warning($"[Update] Release {tag} has no {AssetPrefix}.zip."); return; }

            ModLog.Msg($"[Update] {tag} is newer than {Version}: downloading {name}.");
            string zip = Path.Combine(Path.GetTempPath(), $"BendyVR-{Guid.NewGuid():N}.zip");
            try
            {
                using (var dl = await http.GetAsync(url))
                {
                    dl.EnsureSuccessStatusCode();
                    await using var fs = File.Create(zip);
                    await dl.Content.CopyToAsync(fs);
                }
                int n = Install(zip);
                Installed = tag;
                ModLog.Msg($"[Update] {tag} installed ({n} files). It takes effect when the game is restarted.");
            }
            finally { try { File.Delete(zip); } catch { } }
        }

        /// <summary>"v1.2", "1.2.0", "BendyVR 1.2" and the like, padded so 1.2 equals 1.2.0.</summary>
        private static System.Version Parse(string s)
        {
            var m = Regex.Match(s ?? "", @"\d+(\.\d+){0,3}");
            if (!m.Success) return null;
            var p = new List<int>();
            foreach (var x in m.Value.Split('.')) p.Add(int.Parse(x));
            while (p.Count < 4) p.Add(0);
            return new System.Version(p[0], p[1], p[2], p[3]);
        }

        /// <summary>Unpacks every file next to where it goes, then swaps them all in. Settings are never replaced.</summary>
        private static int Install(string zip)
        {
            string root = Root.TrimEnd(Path.DirectorySeparatorChar) + Path.DirectorySeparatorChar;
            string config = Path.Combine(root, "BepInEx", "config") + Path.DirectorySeparatorChar;
            var staged = new List<string>();
            using (var archive = ZipFile.OpenRead(zip))
            {
                foreach (var e in archive.Entries)
                {
                    if (string.IsNullOrEmpty(e.Name)) continue; // a folder
                    string dest = Path.GetFullPath(Path.Combine(root, e.FullName));
                    if (!dest.StartsWith(root, StringComparison.OrdinalIgnoreCase)) throw new InvalidDataException($"'{e.FullName}' would go outside the game folder.");
                    if (dest.StartsWith(config, StringComparison.OrdinalIgnoreCase)) continue; // the player's settings stay
                    Directory.CreateDirectory(Path.GetDirectoryName(dest));
                    e.ExtractToFile(dest + NewSuffix, true);
                    staged.Add(dest);
                }
            }
            var old = new List<string>();
            foreach (var dest in staged)
            {
                if (File.Exists(dest))
                {
                    try { File.Delete(dest); }
                    catch
                    {
                        // In use (the mod's own DLLs): a file in use can still be renamed, and goes on the next start.
                        string aside = dest + OldSuffix;
                        if (File.Exists(aside)) try { File.Delete(aside); } catch { aside = dest + "." + Guid.NewGuid().ToString("N") + OldSuffix; }
                        File.Move(dest, aside);
                        old.Add(aside);
                    }
                }
                File.Move(dest + NewSuffix, dest);
            }
            if (old.Count > 0) File.AppendAllLines(OldList, old);
            return staged.Count;
        }

        private static void RemoveOldFiles()
        {
            try
            {
                if (!File.Exists(OldList)) return;
                var left = new List<string>();
                foreach (var f in File.ReadAllLines(OldList))
                {
                    if (string.IsNullOrWhiteSpace(f) || !f.EndsWith(OldSuffix)) continue;
                    try { if (File.Exists(f)) File.Delete(f); } catch { left.Add(f); }
                }
                if (left.Count > 0) File.WriteAllLines(OldList, left); else File.Delete(OldList);
            }
            catch (Exception e) { ModLog.Warning($"[Update] Old files: {e.Message}"); }
        }
    }
}
