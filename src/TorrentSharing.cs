using System;
using System.Collections.Generic;
using System.Diagnostics;
using System.Drawing;
using System.IO;
using System.Web.Script.Serialization;
using System.Windows.Forms;

namespace Fluxform
{
    internal sealed partial class Portal
    {
        private sealed class SharingSettings
        {
            public bool Enabled, ContinueAfterExit, StartAtLogon;
            public int UploadLimitKiBps;
        }

        private static JavaScriptSerializer SharingJson = new JavaScriptSerializer();

        private string SharingInstallRoot()
        {
            string full = Path.GetFullPath(root);
            if (StringComparer.OrdinalIgnoreCase.Equals(new DirectoryInfo(full).Name, "app"))
                return Directory.GetParent(full).FullName;
            return full;
        }

        private string SharingSettingsPath()
        {
            return Path.Combine(SharingInstallRoot(), "app", "settings", "torrent-sharing.json");
        }

        private SharingSettings LoadSharingSettings()
        {
            var result = new SharingSettings();
            try
            {
                string path = SharingSettingsPath();
                if (!File.Exists(path)) return result;
                var row = SharingJson.Deserialize<Dictionary<string, object>>(File.ReadAllText(path));
                object value;
                if (row.TryGetValue("enabled", out value)) result.Enabled = Convert.ToBoolean(value);
                if (row.TryGetValue("continue_after_exit", out value)) result.ContinueAfterExit = Convert.ToBoolean(value);
                if (row.TryGetValue("start_at_logon", out value)) result.StartAtLogon = Convert.ToBoolean(value);
                if (row.TryGetValue("upload_limit_kibps", out value)) result.UploadLimitKiBps = Math.Max(0, Convert.ToInt32(value));
            }
            catch { }
            return result;
        }

        private void SaveSharingSettings(SharingSettings state)
        {
            string path = SharingSettingsPath();
            Directory.CreateDirectory(Path.GetDirectoryName(path));
            var row = new Dictionary<string, object> {
                { "schema_version", 1 }, { "kind", "fluxform-torrent-sharing-settings" },
                { "enabled", state.Enabled }, { "continue_after_exit", state.ContinueAfterExit },
                { "start_at_logon", state.StartAtLogon }, { "upload_limit_kibps", state.UploadLimitKiBps },
                { "consent_version", "sharing-v1" }, { "updated_utc", DateTime.UtcNow.ToString("o") }
            };
            string temporary = path + ".tmp";
            File.WriteAllText(temporary, SharingJson.Serialize(row) + Environment.NewLine);
            if (File.Exists(path)) File.Delete(path);
            File.Move(temporary, path);
        }

        private bool SharingAvailable()
        {
            string install = SharingInstallRoot();
            return File.Exists(Path.Combine(install, "sharing-runtime", "FLUXFORM.Seeder.exe")) &&
                   File.Exists(Path.Combine(install, "acquisition-manifest.json"));
        }

        private bool SharingHelperRunning()
        {
            try
            {
                string pidPath = Path.Combine(SharingInstallRoot(), "torrent-state", "seeder.pid");
                if (!File.Exists(pidPath)) return false;
                int pid;
                if (!int.TryParse(File.ReadAllText(pidPath), out pid)) return false;
                using (var process = Process.GetProcessById(pid)) return !process.HasExited;
            }
            catch { return false; }
        }

        private void StopSharingHelper()
        {
            try
            {
                string state = Path.Combine(SharingInstallRoot(), "torrent-state");
                Directory.CreateDirectory(state);
                File.WriteAllText(Path.Combine(state, "stop.request"), DateTime.UtcNow.ToString("o"));
            }
            catch { }
        }

        private void ApplySharingState()
        {
            if (testRun) return;
            var state = LoadSharingSettings();
            try
            {
                using (var key = Microsoft.Win32.Registry.CurrentUser.OpenSubKey(@"Software\Microsoft\Windows\CurrentVersion\Run", true))
                {
                    if (key != null)
                    {
                        if (state.Enabled && state.StartAtLogon)
                        {
                            string exe = Path.Combine(SharingInstallRoot(), "sharing-runtime", "FLUXFORM.Seeder.exe");
                            string args = " --mode seed --manifest \"" + Path.Combine(SharingInstallRoot(), "acquisition-manifest.json") + "\" --cache \"" + Path.Combine(SharingInstallRoot(), "download-cache") + "\" --state \"" + Path.Combine(SharingInstallRoot(), "torrent-state") + "\" --install-root \"" + SharingInstallRoot() + "\" --autostart";
                            key.SetValue("FLUXFORM Sharing", "\"" + exe + "\"" + args);
                        }
                        else key.DeleteValue("FLUXFORM Sharing", false);
                    }
                }
            }
            catch { }

            if (!state.Enabled || !SharingAvailable()) { StopSharingHelper(); return; }
            if (SharingHelperRunning()) return;
            try
            {
                string install = SharingInstallRoot();
                string stop = Path.Combine(install, "torrent-state", "stop.request");
                if (File.Exists(stop)) File.Delete(stop);
                string exe = Path.Combine(install, "sharing-runtime", "FLUXFORM.Seeder.exe");
                string args = "--mode seed --manifest \"" + Path.Combine(install, "acquisition-manifest.json") +
                    "\" --cache \"" + Path.Combine(install, "download-cache") + "\" --state \"" + Path.Combine(install, "torrent-state") +
                    "\" --install-root \"" + install + "\" --parent-pid " + Process.GetCurrentProcess().Id;
                Process.Start(new ProcessStartInfo { FileName = exe, Arguments = args, UseShellExecute = false, CreateNoWindow = true, WorkingDirectory = Path.GetDirectoryName(exe) });
            }
            catch { }
        }

        private void SharingClose()
        {
            var state = LoadSharingSettings();
            if (!state.Enabled || !state.ContinueAfterExit) StopSharingHelper();
        }

        private static long SharingCacheBytes()
        {
            return 0;
        }

        private long DirectoryBytes(string path)
        {
            long total = 0;
            if (!Directory.Exists(path)) return 0;
            try { foreach (string file in Directory.GetFiles(path, "*", SearchOption.AllDirectories)) total += new FileInfo(file).Length; } catch { }
            return total;
        }

        private string SharingStatusText()
        {
            try
            {
                string path = Path.Combine(SharingInstallRoot(), "torrent-state", "status.json");
                if (File.Exists(path))
                {
                    var row = SharingJson.Deserialize<Dictionary<string, object>>(File.ReadAllText(path));
                    if (row.ContainsKey("state")) return Convert.ToString(row["state"]);
                }
            }
            catch { }
            return SharingHelperRunning() ? "running" : "not running";
        }

        private void DrawSharing()
        {
            var state = LoadSharingSettings();
            bool available = SharingAvailable();
            TextBlock("Peer-assisted release distribution", Theme.Gold);
            TextBlock("FLUXFORM can use BitTorrent to obtain public release payload parts and share those exact verified parts with other users. Peers can see your IP address. Sharing uses upload bandwidth and can retain several GiB of release files. Settings, identities, faces, voice data, recordings, diagnostics and other user data are never included.", Theme.Ash);
            if (!available) TextBlock("Sharing is unavailable in this portable/development tree because the installer-managed sharing runtime or acquisition manifest is absent. Core FLUXFORM is unaffected.", Theme.Gold);

            FluxToggle master = SharingToggle("Enable peer-assisted release distribution", state.Enabled, available);
            FluxToggle background = SharingToggle("Continue sharing after FLUXFORM exits", state.ContinueAfterExit, available && state.Enabled);
            FluxToggle logon = SharingToggle("Start sharing helper at Windows logon", state.StartAtLogon, available && state.Enabled);

            TextBlock("Upload rate limit", Theme.Gold);
            var rates = Combo("Upload rate limit");
            object[] labels = { "Unlimited", "256 KiB/s", "512 KiB/s", "1 MiB/s", "2 MiB/s", "5 MiB/s" };
            int[] values = { 0, 256, 512, 1024, 2048, 5120 };
            rates.Items.AddRange(labels);
            int selected = 0;
            for (int i = 0; i < values.Length; i++) if (values[i] == state.UploadLimitKiBps) selected = i;
            rates.SelectedItem = labels[selected];
            rates.Enabled = available && state.Enabled;

            string install = SharingInstallRoot();
            long cacheBytes = DirectoryBytes(Path.Combine(install, "download-cache"));
            TextBlock("Status: " + SharingStatusText() + " · cache " + FormatSharingBytes(cacheBytes), Theme.Cyan);
            TextBlock("Cache: " + Path.Combine(install, "download-cache"), Theme.Ash, 8);
            Add("Restart sharing helper", () => { StopSharingHelper(); System.Threading.Thread.Sleep(700); ApplySharingState(); Navigate(page); }, available && state.Enabled);
            Add("Open sharing cache folder", () => { Directory.CreateDirectory(Path.Combine(install, "download-cache")); Process.Start(Path.Combine(install, "download-cache")); }, Directory.Exists(Path.Combine(install, "download-cache")));
            Add("Clear sharing cache", () => {
                foreach (string file in Directory.GetFiles(Path.Combine(install, "download-cache"))) TryDeleteSharingFile(file);
                Navigate(page);
            }, !state.Enabled && Directory.Exists(Path.Combine(install, "download-cache")));
            if (state.Enabled) TextBlock("Turn sharing off before clearing its cache; this prevents the helper from immediately downloading the payload again.", Theme.Ash, 8);

            EventHandler save = delegate
            {
                state.Enabled = master.Checked;
                state.ContinueAfterExit = background.Checked;
                state.StartAtLogon = logon.Checked;
                state.UploadLimitKiBps = values[Math.Max(0, rates.SelectedIndex)];
                if (!state.Enabled) { state.ContinueAfterExit = false; state.StartAtLogon = false; }
                SaveSharingSettings(state);
                ApplySharingState();
                BeginInvoke(new Action(() => Navigate(page)));
            };
            master.CheckedChanged += save;
            background.CheckedChanged += save;
            logon.CheckedChanged += save;
            rates.SelectionChangeCommitted += (s, e) => save(s, e);
        }

        private FluxToggle SharingToggle(string label, bool value, bool enabled)
        {
            TextBlock(label, Theme.Ivory);
            var toggle = new FluxToggle { Checked = value, Enabled = enabled, AccessibleName = label, Width = 44, Height = 24 };
            right.Controls.Add(toggle);
            return toggle;
        }

        private static void TryDeleteSharingFile(string file)
        {
            try { File.Delete(file); } catch { }
        }

        private static string FormatSharingBytes(long bytes)
        {
            string[] units = { "B", "KiB", "MiB", "GiB" };
            double value = bytes; int unit = 0;
            while (value >= 1024 && unit < units.Length - 1) { value /= 1024; unit++; }
            return value.ToString("0.0") + " " + units[unit];
        }
    }
}

