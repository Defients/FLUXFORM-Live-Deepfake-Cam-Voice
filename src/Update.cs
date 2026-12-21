using System;
using System.Collections.Generic;
using System.ComponentModel;
using System.Diagnostics;
using System.Globalization;
using System.IO;
using System.Net;
using System.Text;
using System.Text.RegularExpressions;
using System.Threading.Tasks;
using System.Web.Script.Serialization;
using System.Windows.Forms;

namespace Fluxform
{
    internal sealed class UpdateReleaseInfo
    {
        public string Version = "";
        public string BuildId = "";
        public string ManifestUrl = "";
        public long CompressedBytes;
        public readonly Dictionary<string, long> ComponentBytes = new Dictionary<string, long>(StringComparer.OrdinalIgnoreCase);
        public readonly Dictionary<string, long> ComponentExtractedBytes = new Dictionary<string, long>(StringComparer.OrdinalIgnoreCase);

        public long BytesForCurrentComponents(bool voice, bool vcam)
        {
            long total = 0;
            foreach (var pair in ComponentBytes)
            {
                if (pair.Key == "core" || (voice && pair.Key == "voice") || (vcam && pair.Key == "vcam")) total += pair.Value;
            }
            return total;
        }

        public long ExtractedBytesForCurrentComponents(bool voice, bool vcam)
        {
            long total = 0;
            foreach (var pair in ComponentExtractedBytes)
            {
                if (pair.Key == "core" || (voice && pair.Key == "voice") || (vcam && pair.Key == "vcam")) total += pair.Value;
            }
            return total;
        }

        internal static UpdateReleaseInfo Parse(string json, string manifestUrl)
        {
            var serializer = new JavaScriptSerializer { MaxJsonLength = 16 * 1024 * 1024 };
            var root = serializer.Deserialize<Dictionary<string, object>>(json);
            if (root == null) throw new InvalidDataException("Update manifest is not a JSON object.");
            object value;
            if (!root.TryGetValue("schema_version", out value) || Convert.ToInt32(value) != 1)
                throw new InvalidDataException("Unsupported update manifest schema.");
            if (!root.TryGetValue("kind", out value) || Convert.ToString(value) != "fluxform-acquisition-manifest")
                throw new InvalidDataException("Release metadata is not a FLUXFORM acquisition manifest.");
            var product = RequiredObject(root, "product");
            var result = new UpdateReleaseInfo {
                Version = RequiredString(product, "version"),
                BuildId = OptionalString(product, "build_id"),
                ManifestUrl = manifestUrl
            };
            if (string.IsNullOrWhiteSpace(result.Version)) throw new InvalidDataException("Update manifest has an empty product version.");
            object mirrors;
            if (!root.TryGetValue("mirrors", out mirrors) || !(mirrors is System.Collections.IEnumerable) ||
                !((System.Collections.IEnumerable)mirrors).GetEnumerator().MoveNext())
                throw new InvalidDataException("Update manifest has no payload mirrors.");
            object components;
            if (!root.TryGetValue("components", out components) || !(components is System.Collections.IEnumerable))
                throw new InvalidDataException("Update manifest has no payload components.");
            bool core = false;
            foreach (object item in (System.Collections.IEnumerable)components)
            {
                var row = item as Dictionary<string, object>;
                if (row == null) continue;
                string id = RequiredString(row, "id").ToLowerInvariant();
                var archive = RequiredObject(row, "archive");
                long bytes = Convert.ToInt64(archive["bytes"]);
                result.ComponentBytes[id] = bytes;
                object uncompressed;
                result.ComponentExtractedBytes[id] = archive.TryGetValue("uncompressed_bytes", out uncompressed) ? Convert.ToInt64(uncompressed) : bytes;
                result.CompressedBytes += bytes;
                if (id == "core") core = true;
            }
            if (!core) throw new InvalidDataException("Update manifest does not carry the required core component.");
            return result;
        }

        private static Dictionary<string, object> RequiredObject(Dictionary<string, object> row, string name)
        {
            object value;
            if (row == null || !row.TryGetValue(name, out value)) throw new InvalidDataException("Update manifest is missing " + name + ".");
            var result = value as Dictionary<string, object>;
            if (result == null) throw new InvalidDataException("Update manifest field is not an object: " + name);
            return result;
        }

        private static string RequiredString(Dictionary<string, object> row, string name)
        {
            object value;
            if (row == null || !row.TryGetValue(name, out value) || value == null)
                throw new InvalidDataException("Update manifest is missing " + name + ".");
            return Convert.ToString(value);
        }

        private static string OptionalString(Dictionary<string, object> row, string name)
        {
            object value;
            return row != null && row.TryGetValue(name, out value) && value != null ? Convert.ToString(value) : "";
        }

        internal static UpdateReleaseInfo Download(string url)
        {
            string text = DownloadText(url, 8 * 1024 * 1024);
            return Parse(text, url);
        }

        private static string DownloadText(string url, int maximumBytes)
        {
            ServicePointManager.SecurityProtocol = ServicePointManager.SecurityProtocol | (SecurityProtocolType)3072;
            Uri current;
            if (!Uri.TryCreate(url, UriKind.Absolute, out current)) throw new InvalidDataException("Update metadata URL is invalid.");
            for (int redirects = 0; redirects <= 8; redirects++)
            {
                if (!AllowedUri(current)) throw new InvalidDataException("Update metadata URL must be HTTPS (or loopback HTTP in tests).");
                var request = (HttpWebRequest)WebRequest.Create(current);
                request.UserAgent = "FLUXFORM-UpdateCheck/1.0";
                request.AllowAutoRedirect = false;
                request.Timeout = 15000;
                request.ReadWriteTimeout = 15000;
                using (var response = (HttpWebResponse)request.GetResponse())
                {
                    int status = (int)response.StatusCode;
                    if (status >= 300 && status <= 399)
                    {
                        string location = response.Headers["Location"];
                        if (string.IsNullOrWhiteSpace(location)) throw new InvalidDataException("Update metadata redirect had no location.");
                        current = new Uri(current, location);
                        continue;
                    }
                    if (status != 200) throw new InvalidDataException("Update metadata returned HTTP " + status + ".");
                    if (!AllowedUri(response.ResponseUri)) throw new InvalidDataException("Update metadata redirected to a non-HTTPS endpoint.");
                    using (var input = response.GetResponseStream())
                    using (var memory = new MemoryStream())
                    {
                        var buffer = new byte[8192];
                        int read;
                        while ((read = input.Read(buffer, 0, buffer.Length)) != 0)
                        {
                            memory.Write(buffer, 0, read);
                            if (memory.Length > maximumBytes) throw new InvalidDataException("Update metadata is unexpectedly large.");
                        }
                        return Encoding.UTF8.GetString(memory.ToArray());
                    }
                }
            }
            throw new InvalidDataException("Update metadata exceeded the redirect limit.");
        }

        private static bool AllowedUri(Uri uri)
        {
            if (uri == null) return false;
            if (uri.Scheme == Uri.UriSchemeHttps) return true;
            if (uri.Scheme != Uri.UriSchemeHttp) return false;
            string host = (uri.Host ?? "").ToLowerInvariant();
            return host == "localhost" || host == "127.0.0.1" || host == "::1" || host.EndsWith(".localhost", StringComparison.Ordinal);
        }
    }

    internal static class UpdateVersions
    {
        private static readonly Regex VersionPattern = new Regex(@"^v?([0-9]+(?:\.[0-9]+){0,3})([-+][0-9A-Za-z.-]+)?$", RegexOptions.Compiled);

        internal static int Compare(string left, string right)
        {
            int[] a, b;
            bool aPre, bPre;
            if (!TryParse(left, out a, out aPre) || !TryParse(right, out b, out bPre)) return string.CompareOrdinal(left, right);
            for (int index = 0; index < 4; index++)
                if (a[index] != b[index]) return a[index].CompareTo(b[index]);
            if (aPre && bPre)
            {
                var x = VersionPattern.Match(left.Trim()).Groups[2].Value.Substring(1).Split('.');
                var y = VersionPattern.Match(right.Trim()).Groups[2].Value.Substring(1).Split('.');
                for (int i = 0; i < Math.Min(x.Length, y.Length); i++)
                {
                    bool xn = Regex.IsMatch(x[i], "^[0-9]+$"), yn = Regex.IsMatch(y[i], "^[0-9]+$");
                    if (xn != yn) return xn ? -1 : 1;
                    if (xn && x[i].Length != y[i].Length) return x[i].Length.CompareTo(y[i].Length);
                    int cmp = string.CompareOrdinal(x[i], y[i]);
                    if (cmp != 0) return cmp;
                }
                return x.Length.CompareTo(y.Length);
            }
            if (aPre == bPre) return 0;
            return aPre ? -1 : 1;
        }

        internal static bool IsNewer(string candidate, string current)
        {
            return Compare(candidate, current) > 0;
        }

        private static bool TryParse(string text, out int[] numbers, out bool prerelease)
        {
            numbers = new int[4];
            prerelease = false;
            if (string.IsNullOrWhiteSpace(text)) return false;
            var match = VersionPattern.Match(text.Trim());
            if (!match.Success) return false;
            string[] pieces = match.Groups[1].Value.Split('.');
            for (int index = 0; index < pieces.Length; index++)
                if (!int.TryParse(pieces[index], NumberStyles.None, CultureInfo.InvariantCulture, out numbers[index])) return false;
            prerelease = match.Groups[2].Value.StartsWith("-", StringComparison.Ordinal);
            return true;
        }
    }

    internal sealed class UpdateLaunchPlan
    {
        public string HelperPath = "";
        public string Arguments = "";
        public string WorkingDirectory = "";
        public bool RequiresElevation;
        public bool PortableLayout;
    }

    internal sealed partial class Portal
    {
        private const string StableUpdateManifestUrl = "https://github.com/Defients/FLUXFORM-Live-Deepfake-Cam-Voice/releases/latest/download/fluxform-acquisition-manifest.json";
        private bool updateCheckAutomatic = true;
        private bool updateCheckInProgress, updateAutomaticAttempted, updateLaunchInProgress, updateCloseApproved;
        private UpdateReleaseInfo updateAvailable;
        private string updateStatusText = "Update check has not run yet.";
        private DateTime? updateCheckedUtc;

        private static string UpdateManifestEndpoint()
        {
            string overrideUrl = Environment.GetEnvironmentVariable("FLUXFORM_UPDATE_MANIFEST");
            return string.IsNullOrWhiteSpace(overrideUrl) ? StableUpdateManifestUrl : overrideUrl;
        }

        private async void BeginUpdateCheck(bool interactive)
        {
            if (updateCheckInProgress || updateLaunchInProgress || closing) return;
            updateCheckInProgress = true;
            updateStatusText = interactive ? "Checking for updates…" : "Checking for updates in the background…";
            if (interactive || page == "Settings") Navigate(page);
            try
            {
                string endpoint = UpdateManifestEndpoint();
                var release = await Task.Run(() => UpdateReleaseInfo.Download(endpoint));
                if (closing) return;
                updateCheckedUtc = DateTime.UtcNow;
                if (UpdateVersions.IsNewer(release.Version, Version))
                {
                    updateAvailable = release;
                    updateStatusText = "FLUXFORM " + release.Version + " is available. Installed version: " + Version + ".";
                    ShowNotice("FLUXFORM " + release.Version + " is available. Open Settings → About to update.", false);
                }
                else
                {
                    updateAvailable = null;
                    updateStatusText = "FLUXFORM is up to date (release " + release.Version + ", installed " + Version + ").";
                    if (interactive) ShowNotice("FLUXFORM is up to date.", false);
                }
            }
            catch (Exception error)
            {
                if (!closing)
                {
                    updateStatusText = "Update check failed. The application was not changed.";
                    if (interactive) ShowNotice("Update check failed.", true, error.Message);
                }
            }
            finally
            {
                updateCheckInProgress = false;
                if (!closing && (interactive || page == "Settings")) Navigate(page);
            }
        }

        private void BeginAutomaticUpdateCheck()
        {
            if (!updateCheckAutomatic || updateAutomaticAttempted || testRun) return;
            updateAutomaticAttempted = true;
            BeginUpdateCheck(false);
        }

        private static string TrimDirectory(string path)
        {
            return Path.GetFullPath(path).TrimEnd(Path.DirectorySeparatorChar, Path.AltDirectorySeparatorChar);
        }

        private static bool DirectoryWritable(string path)
        {
            try
            {
                Directory.CreateDirectory(path);
                string probe = Path.Combine(path, ".fluxform-write-" + Guid.NewGuid().ToString("N"));
                using (new FileStream(probe, FileMode.CreateNew, FileAccess.Write, FileShare.None)) { }
                File.Delete(probe);
                return true;
            }
            catch (IOException) { return false; }
            catch (UnauthorizedAccessException) { return false; }
        }

        private bool DetectInstalledLayout(out string installRoot)
        {
            installRoot = null;
            string appRoot = TrimDirectory(root);
            var parent = Directory.GetParent(appRoot);
            if (parent == null || !string.Equals(Path.GetFileName(appRoot), "app", StringComparison.OrdinalIgnoreCase)) return false;
            if (File.Exists(Path.Combine(parent.FullName, "install-state.json")) ||
                File.Exists(Path.Combine(parent.FullName, "FLUXFORM.Acquisition.exe")))
            {
                installRoot = parent.FullName;
                return true;
            }
            return false;
        }

        private void DetectUpdateComponents(out bool voice, out bool vcam)
        {
            voice = Directory.Exists(Path.Combine(root, "voxtrix"));
            vcam = Directory.Exists(Path.Combine(root, "vcam"));
            string installRoot;
            if (!DetectInstalledLayout(out installRoot)) return;
            try
            {
                string statePath = Path.Combine(installRoot, "install-state.json");
                if (!File.Exists(statePath)) return;
                var serializer = new JavaScriptSerializer { MaxJsonLength = 1024 * 1024 };
                var state = serializer.Deserialize<Dictionary<string, object>>(File.ReadAllText(statePath));
                object rows;
                if (state == null || !state.TryGetValue("components", out rows) || !(rows is System.Collections.IEnumerable)) return;
                bool recordedVoice = false, recordedVcam = false;
                foreach (object item in (System.Collections.IEnumerable)rows)
                {
                    var row = item as Dictionary<string, object>;
                    if (row == null) continue;
                    object id;
                    if (!row.TryGetValue("id", out id) || id == null) continue;
                    if (string.Equals(Convert.ToString(id), "voice", StringComparison.OrdinalIgnoreCase)) recordedVoice = true;
                    if (string.Equals(Convert.ToString(id), "vcam", StringComparison.OrdinalIgnoreCase)) recordedVcam = true;
                }
                voice = recordedVoice;
                vcam = recordedVcam;
            }
            catch (Exception)
            {
            }
        }

        internal UpdateLaunchPlan BuildUpdateLaunchPlan(UpdateReleaseInfo release, bool includeVoice, bool includeVcam, int ownerPid)
        {
            if (release == null) throw new InvalidOperationException("No verified update release is selected.");
            string appRoot = TrimDirectory(root), installRoot;
            bool installed = DetectInstalledLayout(out installRoot);
            string resultRoot, targetArgsRoot = null, workspace = null, helper;
            if (installed)
            {
                resultRoot = installRoot;
                helper = Path.Combine(installRoot, "FLUXFORM.Acquisition.exe");
                if (!File.Exists(helper))
                    throw new FileNotFoundException("The protected update helper is missing beside this installation. Run the v" + release.Version + " installer once to repair it; future updates can then run in place.", helper);
            }
            else
            {
                var parent = Directory.GetParent(appRoot);
                if (parent == null) throw new InvalidOperationException("The portable application root has no parent directory.");
                if (!DirectoryWritable(appRoot) || !DirectoryWritable(parent.FullName))
                    throw new UnauthorizedAccessException("This portable tree is not writable by the current user. Move it to a user-writable folder or update it with the release installer.");
                workspace = appRoot + ".update-work";
                resultRoot = workspace;
                targetArgsRoot = appRoot;
                string bundled = Path.Combine(appRoot, "updater", "FLUXFORM.Updater.exe");
                if (!File.Exists(bundled))
                    throw new FileNotFoundException("The portable update helper is missing from updater\\FLUXFORM.Updater.exe. Re-extract or install the complete release once; future updates can then run in place.", bundled);
                string helperDirectory = Path.Combine(Path.GetTempPath(), "fluxform-update-" + Guid.NewGuid().ToString("N"));
                Directory.CreateDirectory(helperDirectory);
                helper = Path.Combine(helperDirectory, "FLUXFORM.Updater.exe");
                File.Copy(bundled, helper, true);
            }

            Directory.CreateDirectory(resultRoot);
            var args = new List<string>();
            Add(args, "--manifest", release.ManifestUrl);
            Add(args, "--install-root", installed ? installRoot : resultRoot);
            if (targetArgsRoot != null) Add(args, "--target-app-root", targetArgsRoot);
            Add(args, "--result-json", Path.Combine(resultRoot, "update-result.json"));
            Add(args, "--progress-json", Path.Combine(resultRoot, "update-progress.json"));
            Add(args, "--log", Path.Combine(resultRoot, "update.log"));
            Add(args, "--wait-for-exit-pid", ownerPid.ToString(CultureInfo.InvariantCulture));
            Add(args, "--voice-policy", includeVoice ? "on" : "off");
            Add(args, "--vcam-policy", includeVcam ? "on" : "off");
            args.Add("--skip-driver-registration");
            if (!installed)
            {
                args.Add("--skip-registration");
                Add(args, "--sharing", "off");
                Add(args, "--torrent-transport", "off");
            }
            return new UpdateLaunchPlan {
                HelperPath = helper,
                Arguments = Engine.Join(args.ToArray()),
                WorkingDirectory = Path.GetDirectoryName(helper),
                RequiresElevation = installed,
                PortableLayout = !installed
            };
        }

        private static void Add(List<string> args, string name, string value)
        {
            args.Add(name);
            args.Add(value);
        }

        private void BeginUpdateInstall()
        {
            if (updateAvailable == null || updateLaunchInProgress) return;
            var release = updateAvailable;
            bool voice, vcam;
            DetectUpdateComponents(out voice, out vcam);
            long bytes = release.BytesForCurrentComponents(voice, vcam);
            string size = bytes > 0 ? FormatBytes(bytes) : "the verified release payload";
            long extracted = release.ExtractedBytesForCurrentComponents(voice, vcam);
            string space = bytes > 0 && extracted > 0 ? FormatBytes(bytes + extracted + 256L * 1024 * 1024) : "additional temporary free space";
            int confirm = FluxDialog.Show(this, "Update FLUXFORM",
                "Install FLUXFORM " + release.Version + " in place?",
                "FLUXFORM will close. The separate acquisition engine downloads " + size +
                " over HTTPS and may need about " + space + " of temporary free space before cache cleanup. It verifies every part and the assembled archive with SHA-256, then replaces application files while preserving settings, identities, faces, recordings, diagnostics, profiles and user-acquired models. Machine-wide installations require one UAC consent. The update is never installed automatically without this confirmation.",
                FluxIcon.Save,
                new FluxDialog.ActionSpec { Text = "Update now", Kind = FluxButtonKind.Primary, Icon = FluxIcon.Save, Default = true },
                new FluxDialog.ActionSpec { Text = "Not now", Kind = FluxButtonKind.Ghost, Cancel = true });
            if (confirm != 0) return;
            if (!ConfirmDraft("FLUXFORM must close to update. Save the unsaved active appearance first?",
                "Save & update", "Update without saving")) return;
            try
            {
                updateLaunchInProgress = true;
                var plan = BuildUpdateLaunchPlan(release, voice, vcam, Process.GetCurrentProcess().Id);
                var start = new ProcessStartInfo {
                    FileName = plan.HelperPath,
                    Arguments = plan.Arguments,
                    WorkingDirectory = plan.WorkingDirectory,
                    UseShellExecute = true
                };
                if (plan.RequiresElevation) start.Verb = "runas";
                var child = Process.Start(start);
                if (child == null) throw new InvalidOperationException("The update helper did not start.");
                child.Dispose();
                updateCloseApproved = true;
                updateStatusText = "Update helper launched. FLUXFORM is closing so the verified update can replace application files.";
                var closer = new Timer { Interval = 250 };
                closer.Tick += (s, e) => { closer.Stop(); closer.Dispose(); Close(); };
                closer.Start();
            }
            catch (Win32Exception error)
            {
                updateLaunchInProgress = false;
                updateCloseApproved = false;
                updateStatusText = error.NativeErrorCode == 1223 ?
                    "Update cancelled before it started. The application was not changed." :
                    "The update helper could not start. The application was not changed.";
                ShowNotice(updateStatusText, true, error.Message);
            }
            catch (Exception error)
            {
                updateLaunchInProgress = false;
                updateCloseApproved = false;
                updateStatusText = "The update helper could not start. The application was not changed.";
                ShowNotice(updateStatusText, true, error.Message);
            }
            finally
            {
                if (!closing) Navigate(page);
            }
        }

        private static string FormatBytes(long bytes)
        {
            string[] units = { "B", "KiB", "MiB", "GiB", "TiB" };
            double value = bytes;
            int unit = 0;
            while (value >= 1024 && unit < units.Length - 1) { value /= 1024; unit++; }
            return value.ToString(unit == 0 ? "0" : "0.0", CultureInfo.InvariantCulture) + " " + units[unit];
        }

        internal static void ValidateUpdateLogic()
        {
            if (!UpdateVersions.IsNewer("2.0.0-rc.1", "1.1.3") || !UpdateVersions.IsNewer("2.0.0-rc.10", "2.0.0-rc.2") ||
                !UpdateVersions.IsNewer("2.0.0", "2.0.0-rc.1") || UpdateVersions.IsNewer("2.0.0-rc.1", "2.0.0") ||
                !UpdateVersions.IsNewer("1.1.0", "1.0.5") || UpdateVersions.IsNewer("1.0.5", "1.1.0") ||
                !UpdateVersions.IsNewer("1.10.0", "1.9.9") || !UpdateVersions.IsNewer("1.1.0", "1.1.0-beta"))
                throw new InvalidOperationException("Update version ordering regression.");
            string json = new JavaScriptSerializer().Serialize(new Dictionary<string, object> {
                { "schema_version", 1 }, { "kind", "fluxform-acquisition-manifest" },
                { "product", new Dictionary<string, object> { { "version", "1.1.0" }, { "build_id", "test" } } },
                { "mirrors", new object[] { new Dictionary<string, object> { { "base_url", "https://example.invalid/" } } } },
                { "components", new object[] {
                    new Dictionary<string, object> { { "id", "core" }, { "archive", new Dictionary<string, object> { { "bytes", 100 }, { "uncompressed_bytes", 180 } } } },
                    new Dictionary<string, object> { { "id", "voice" }, { "archive", new Dictionary<string, object> { { "bytes", 40 }, { "uncompressed_bytes", 70 } } } }
                } }
            });
            var parsed = UpdateReleaseInfo.Parse(json, "https://example.invalid/manifest.json");
            if (parsed.Version != "1.1.0" || parsed.BytesForCurrentComponents(true, false) != 140 ||
                parsed.BytesForCurrentComponents(false, false) != 100 ||
                parsed.ExtractedBytesForCurrentComponents(true, false) != 250)
                throw new InvalidOperationException("Update manifest parsing or component accounting regression.");
        }
    }
}
