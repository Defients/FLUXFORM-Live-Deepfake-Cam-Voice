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
            return ComponentLayout.Managed(root) ?? Path.GetFullPath(root);
        }

        private string SharingStateRoot()
        {
            return ComponentLayout.UserState(SharingInstallRoot());
        }

        private string SharingSettingsPath()
        {
            return Path.Combine(SharingStateRoot(), "torrent-sharing.json");
        }

        private SharingSettings LoadSharingSettings()
        {
            return ReadSharingSettings(SharingSettingsPath());
        }

        private static SharingSettings ReadSharingSettings(string path)
        {
            var result = new SharingSettings();
            try
            {
                if (!File.Exists(path) || new FileInfo(path).Length>32768) return result;
                var row = SharingJson.Deserialize<Dictionary<string, object>>(File.ReadAllText(path));
                object value;
                if (!row.TryGetValue("consent_version",out value) || !Object.Equals(value,"sharing-v1")) return result;
                if (row.TryGetValue("enabled", out value)) result.Enabled = true.Equals(value);
                if (row.TryGetValue("continue_after_exit", out value)) result.ContinueAfterExit = Convert.ToBoolean(value);
                if (row.TryGetValue("start_at_logon", out value)) result.StartAtLogon = Convert.ToBoolean(value);
                if (row.TryGetValue("upload_limit_kibps", out value)) result.UploadLimitKiBps = Math.Max(0, Convert.ToInt32(value));
            }
            catch { return new SharingSettings(); }
            if (result.UploadLimitKiBps > 1048576) return new SharingSettings();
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
            ComponentLayout.Atomic(path, SharingJson.Serialize(row) + Environment.NewLine);
        }

        private void ReviewSetupSharing(SharingSettings choices)
        {
            string note="Allow uploads of verified public release files? Peers can see your IP address.\n\n"+
                "Continue after exit: "+(choices.ContinueAfterExit?"Yes":"No")+
                "\nStart at Windows sign-in: "+(choices.StartAtLogon?"Yes":"No")+
                "\nUpload limit: "+(choices.UploadLimitKiBps==0?"Unlimited":choices.UploadLimitKiBps+" KiB/s");
            if (testRun || FluxDialog.Show(this,"Confirm sharing for this account","Allow uploads of verified public release files?",note,FluxIcon.Info,
                new FluxDialog.ActionSpec { Text="Allow uploads", Kind=FluxButtonKind.Primary },
                new FluxDialog.ActionSpec { Text="Not now", Kind=FluxButtonKind.Ghost, Cancel=true, Default=true })!=0) return;
            try { SaveSharingSettings(choices); ApplySharingState(); }
            catch (Exception e) { sharingNotice=e.Message; }
            Navigate("Sharing");
        }

        private string sharingNotice;
        private string SharingProblem()
        {
            string home = ComponentLayout.Managed(root);
            if (home == null) return "Managed installation not confirmed. Check setup or use the installed copy.";
            string problem=ComponentLayout.SharingMetadataProblem(home);
            if (problem!=null) return problem;
            foreach (string name in new[] { "FLUXFORM.Seeder.exe", "MonoTorrent.dll", "MonoTorrent.Client.dll" })
                if (!File.Exists(Path.Combine(home,"sharing-runtime",name))) return "Sharing needs " + name + ". Open Components to repair it.";
            return null;
        }

        private bool SharingAvailable()
        {
            return SharingProblem() == null;
        }

        private bool SharingHelperRunning()
        {
            try
            {
                string pidPath = Path.Combine(SharingStateRoot(), "seeder.pid");
                if (!File.Exists(pidPath)) return false;
                int pid;
                if (!int.TryParse(File.ReadAllText(pidPath), out pid)) return false;
                using (var process = Process.GetProcessById(pid)) return !process.HasExited &&
                    String.Equals(process.MainModule.FileName, Path.Combine(SharingInstallRoot(), "sharing-runtime", "FLUXFORM.Seeder.exe"), StringComparison.OrdinalIgnoreCase) &&
                    process.StartTime.ToUniversalTime() <= File.GetLastWriteTimeUtc(pidPath);
            }
            catch { return false; }
        }

        private void StopSharingHelper()
        {
            try
            {
                string state = SharingStateRoot();
                if (!Directory.Exists(state)) return;
                File.WriteAllText(Path.Combine(state, "stop.request"), DateTime.UtcNow.ToString("o"));
            }
            catch (Exception e) { sharingNotice = e.Message; }
        }

        private void ApplySharingState()
        {
            if (testRun || ComponentLayout.Managed(root) == null) return;
            sharingNotice = null;
            var state = LoadSharingSettings();
            if (!File.Exists(SharingSettingsPath())) return;
            if (state.Enabled && SharingAvailable())
            {
                try {
                    foreach (var pair in InstalledPins()) {
                        if (pair.Key.Contains("\\")) continue;
                        if (!MatchesPin(Path.Combine(SharingInstallRoot(),"sharing-runtime",pair.Key),pair.Value))
                            throw new InvalidDataException("Sharing runtime differs from this build. Repair it in Components.");
                    }
                } catch (Exception e) { sharingNotice=e.Message; StopSharingHelper(); return; }
            }
            try
            {
                using (var key = Microsoft.Win32.Registry.CurrentUser.CreateSubKey(@"Software\Microsoft\Windows\CurrentVersion\Run"))
                {
                    if (key != null)
                    {
                        string prior = key.GetValue("FLUXFORM Sharing") as string;
                        string owned = "\"" + Path.Combine(SharingInstallRoot(), "sharing-runtime", "FLUXFORM.Seeder.exe") + "\"";
                        if (prior != null && !prior.StartsWith(owned,StringComparison.OrdinalIgnoreCase))
                            sharingNotice = "Another installation owns the Windows startup entry.";
                        else if (state.Enabled && state.StartAtLogon && SharingAvailable())
                        {
                            string exe = Path.Combine(SharingInstallRoot(), "sharing-runtime", "FLUXFORM.Seeder.exe");
                            string args = " --mode seed --manifest \"" + Path.Combine(SharingInstallRoot(), "acquisition-manifest.json") + "\" --cache \"" + Path.Combine(SharingInstallRoot(), "download-cache") + "\" --state \"" + SharingStateRoot() + "\" --install-root \"" + SharingInstallRoot() + "\" --autostart";
                            key.SetValue("FLUXFORM Sharing", "\"" + exe + "\"" + args);
                        }
                        else key.DeleteValue("FLUXFORM Sharing", false);
                    }
                }
            }
            catch (Exception e) { sharingNotice = e.Message; }

            if (!state.Enabled || !SharingAvailable()) { StopSharingHelper(); return; }
            if (SharingHelperRunning()) return;
            try
            {
                string install = SharingInstallRoot();
                string stop = Path.Combine(SharingStateRoot(), "stop.request");
                if (File.Exists(stop)) File.Delete(stop);
                string exe = Path.Combine(install, "sharing-runtime", "FLUXFORM.Seeder.exe");
                string args = "--mode seed --manifest \"" + Path.Combine(install, "acquisition-manifest.json") +
                    "\" --cache \"" + Path.Combine(install, "download-cache") + "\" --state \"" + SharingStateRoot() +
                    "\" --install-root \"" + install + "\" --parent-pid " + Process.GetCurrentProcess().Id;
                Process.Start(new ProcessStartInfo { FileName = exe, Arguments = args, UseShellExecute = false, CreateNoWindow = true, WorkingDirectory = Path.GetDirectoryName(exe) });
            }
            catch (Exception e) { sharingNotice = e.Message; }
        }

        private void SharingClose()
        {
            var state = LoadSharingSettings();
            if (!testRun && (!state.Enabled || !state.ContinueAfterExit)) StopSharingHelper();
        }

        private long DirectoryBytes(string path)
        {
            long total = 0;
            if (!Directory.Exists(path)) return 0;
            try { foreach (string file in Directory.GetFiles(path, "*", SearchOption.TopDirectoryOnly)) total += new FileInfo(file).Length; } catch { }
            return total;
        }

        private string SharingStatusText()
        {
            try
            {
                string path = Path.Combine(SharingStateRoot(), "status.json");
                if (File.Exists(path))
                {
                    var row = SharingJson.Deserialize<Dictionary<string, object>>(File.ReadAllText(path));
                    if (row.ContainsKey("state")) {
                        string status = Convert.ToString(row["state"]);
                        if (status == "no verified cache") return status;
                        if (SharingHelperRunning()) return DateTime.UtcNow - File.GetLastWriteTimeUtc(path) < TimeSpan.FromSeconds(30) ? status : "waiting for fresh status";
                    }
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
            if (!available) TextBlock(SharingProblem(), Theme.Gold);
            if (sharingNotice != null) TextBlock(sharingNotice, Theme.Gold);
            if (!File.Exists(SharingSettingsPath()) && (File.Exists(Path.Combine(root,"settings","torrent-sharing.json")) ||
                File.Exists(Path.Combine(root,"app","settings","torrent-sharing.json"))))
            {
                var legacy=ReadSharingSettings(Path.Combine(root,"settings","torrent-sharing.json"));
                bool nested=File.Exists(Path.Combine(root,"app","settings","torrent-sharing.json"));
                if (nested) TextBlock("Multiple settings locations found. Sharing is paused. Choose your preferences below.",Theme.Gold);
                else if (legacy.Enabled) {
                    TextBlock("Setup requested sharing. Confirm your choices for this Windows account.",Theme.Gold);
                    Add("Review setup choices",()=>ReviewSetupSharing(legacy),available);
                }
            }
            Add("Manage components", () => Navigate("Components"));

            FluxToggle master = SharingToggle("Enable peer-assisted release distribution", state.Enabled, available || state.Enabled);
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
            TextBlock("Status: " + SharingStatusText() + "  /  cache " + FormatSharingBytes(cacheBytes), Theme.Cyan);
            TextBlock("Cache: " + Path.Combine(install, "download-cache"), Theme.Ash, 8);
            Add("Restart sharing helper", async () => {
                StopSharingHelper();
                for (int n = 0; n < 50 && SharingHelperRunning(); n++) await System.Threading.Tasks.Task.Delay(200);
                if (IsDisposed) return;
                if (SharingHelperRunning()) sharingNotice = "Still stopping. Recheck before restarting.";
                else if (LoadSharingSettings().Enabled) ApplySharingState();
                if (page == "Sharing") Navigate(page);
            }, available && state.Enabled);
            Add("Recheck status", () => Navigate("Sharing"));
            Add("Open sharing cache folder", () => { Directory.CreateDirectory(Path.Combine(install, "download-cache")); Process.Start(Path.Combine(install, "download-cache")); }, Directory.Exists(Path.Combine(install, "download-cache")));
            Add("Clear sharing cache", () => {
                if (SharingHelperRunning() || FluxDialog.Show(this,"Sharing","Remove cached release archives?","Future repairs may need to download them again.",FluxIcon.Warning, new FluxDialog.ActionSpec { Text="Remove", Kind=FluxButtonKind.Danger }, new FluxDialog.ActionSpec { Text="Cancel", Kind=FluxButtonKind.Ghost, Cancel=true, Default=true }) != 0) return;
                try {
                    foreach (string file in Directory.GetFiles(Path.Combine(install, "download-cache")))
                        if (System.Text.RegularExpressions.Regex.IsMatch(Path.GetFileName(file), @"\AFLUXFORM-(Portable|VCam-Addon|VOXTRIX-Addon)-Win64\.zip(\.part[0-9]+)?\z")) File.Delete(file);
                } catch (Exception e) { sharingNotice = e.Message; }
                Navigate(page);
            }, available && !state.Enabled && Directory.Exists(Path.Combine(install, "download-cache")));
            if (state.Enabled) TextBlock("Turn sharing off before clearing its cache; this prevents the helper from immediately downloading the payload again.", Theme.Ash, 8);

            EventHandler save = delegate
            {
                state.Enabled = master.Checked;
                state.ContinueAfterExit = background.Checked;
                state.StartAtLogon = logon.Checked;
                state.UploadLimitKiBps = values[Math.Max(0, rates.SelectedIndex)];
                if (!state.Enabled) { state.ContinueAfterExit = false; state.StartAtLogon = false; }
                try { SaveSharingSettings(state); }
                catch (Exception error) { sharingNotice = error.Message; BeginInvoke(new Action(() => Navigate(page))); return; }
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

        private static string FormatSharingBytes(long bytes)
        {
            string[] units = { "B", "KiB", "MiB", "GiB" };
            double value = bytes; int unit = 0;
            while (value >= 1024 && unit < units.Length - 1) { value /= 1024; unit++; }
            return value.ToString("0.0") + " " + units[unit];
        }
    }
}

