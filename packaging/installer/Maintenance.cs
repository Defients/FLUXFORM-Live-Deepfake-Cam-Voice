using System;
using System.Collections;
using System.Collections.Generic;
using System.Diagnostics;
using System.IO;
using System.IO.Compression;
using System.Reflection;
using System.Security.Cryptography;
using System.Text;
using System.Threading;
using System.Threading.Tasks;
using System.Web.Script.Serialization;
using System.Windows.Forms;

namespace Fluxform.Acquisition
{
    internal sealed partial class AcquisitionEngine
    {
        private const string Pending = "component-pending.json";
        private static JavaScriptSerializer Serializer()
        {
            return new JavaScriptSerializer { MaxJsonLength = 16777216 };
        }

        private static FileStream MaintenanceLock(string home)
        {
            return new FileStream(Path.Combine(home,".fluxform-maintenance.lock"),FileMode.OpenOrCreate,
                FileAccess.ReadWrite,FileShare.None,4096,FileOptions.DeleteOnClose);
        }

        internal static void RestoreSelection(InstallOptions options,string app)
        {
            if (ComponentLayout.Managed(app)==null)
                throw new InvalidDataException("Cannot confirm installed components. Check the installation receipt before repair.");
            var row=Serializer().Deserialize<Dictionary<string,object>>(File.ReadAllText(Path.Combine(options.InstallRoot,"install-state.json")));
            var recorded=new HashSet<string>(StringComparer.OrdinalIgnoreCase);
            foreach (Dictionary<string,object> component in (IEnumerable)row["components"])
                recorded.Add((string)component["id"]);
            options.VoicePolicy=recorded.Contains("voice") || File.Exists(Path.Combine(app,"voxtrix","addon.json")) ? "on":"off";
            options.VcamPolicy=recorded.Contains("vcam") || File.Exists(Path.Combine(app,"vcam","native","FluxformVcamSource.dll")) ? "on":"off";
            options.RenderPolicy=recorded.Contains("render") || File.Exists(Path.Combine(app,"chronotrix","managed.version")) ||
                (row.ContainsKey("render_installed") && true.Equals(row["render_installed"])) ? "on":"off";
        }

        private static bool SharingRemoved(string home)
        {
            string file = Path.Combine(home,"install-state.json");
            if (!File.Exists(file)) return false;
            object value;
            return Serializer().Deserialize<Dictionary<string,object>>(File.ReadAllText(file))
                .TryGetValue("sharing_removed",out value) && true.Equals(value);
        }

        internal static int ServiceMain(string[] args)
        {
            if (args.Length != 3 || Array.IndexOf(new[]{"voice","vcam","render","sharing"},args[1]) < 0 ||
                Array.IndexOf(new[]{"install","repair","remove"},args[2]) < 0) return 64;
            Application.EnableVisualStyles();
            int result = 1;
            using (var dialog = new Form { Text="FLUXFORM  /  Components", Width=550, Height=205,
                StartPosition=FormStartPosition.CenterScreen, MaximizeBox=false, FormBorderStyle=FormBorderStyle.FixedDialog,
                BackColor=System.Drawing.Color.FromArgb(24,19,34), ForeColor=System.Drawing.Color.WhiteSmoke })
            {
                var text = new Label { Dock=DockStyle.Fill, Padding=new Padding(20), Text="Checking installation…" };
                var cancel = new Button { Dock=DockStyle.Bottom, Height=38, Text="Cancel", FlatStyle=FlatStyle.Flat };
                dialog.Controls.Add(text);
                dialog.Controls.Add(cancel);
                var flag = new CancellationFlag();
                var engine = new AcquisitionEngine(flag);
                bool done = false;
                cancel.Click += delegate { if (done) dialog.Close(); else flag.Cancel(); };
                dialog.FormClosing += delegate(object sender, FormClosingEventArgs e) { if (!done) { flag.Cancel(); e.Cancel=true; } };
                dialog.Shown += async delegate {
                    IProgress<string> progress = new Progress<string>(s => {
                        if (done) return;
                        text.Text=s;
                        if (s.StartsWith("Committing",StringComparison.Ordinal)) cancel.Enabled=false;
                    });
                    engine.Log += progress.Report;
                    var watch=Stopwatch.StartNew();
                    engine.Progress += step => {
                        if (watch.ElapsedMilliseconds < 250 || step.BytesTotal<=0) return;
                        watch.Restart();
                        progress.Report(step.Phase+"   /   "+FormatBytes(step.BytesDone)+" of "+FormatBytes(step.BytesTotal));
                    };
                    try {
                        await Task.Run(() => engine.Service(args[1],args[2],progress));
                        result=0;
                        text.Text = args[1]=="vcam" && args[2]!="remove" ?
                            "Camera files staged. Check driver registration in Camera settings." :
                            "Component files updated. Reopen FLUXFORM to check readiness.";
                    }
                    catch (OperationCanceledException) { text.Text="Cancelled before commit."; result=2; }
                    catch (Exception e) { text.Text="Maintenance stopped. " + e.Message; }
                    done=true;
                    cancel.Text="Close";
                    cancel.Enabled=true;
                };
                Application.Run(dialog);
            }
            return result;
        }

        private void Service(string id, string action, IProgress<string> progress)
        {
            string home=Path.Combine(Environment.GetFolderPath(Environment.SpecialFolder.ProgramFiles),"FLUXFORM");
            string app=Path.Combine(home,"app");
            string helperVersion = Assembly.GetExecutingAssembly().GetName().Version.ToString();
            if (!IsAdministrator() || ComponentLayout.Managed(app)==null ||
                !String.Equals(Assembly.GetExecutingAssembly().Location, Path.Combine(app,"updater","FLUXFORM.Updater.exe"),StringComparison.OrdinalIgnoreCase) ||
                FileVersionInfo.GetVersionInfo(Path.Combine(app,"FLUXFORM.exe")).FileVersion!=helperVersion)
                throw new InvalidOperationException("Use the matching installed FLUXFORM setup (" + helperVersion + ").");
            using (MaintenanceLock(home))
            {
                progress.Report("Close FLUXFORM normally to continue. Save your work first.");
                for (int i=0;;i++) {
                    cancellation.ThrowIfCancellationRequested();
                    try { EnsureApplicationClosed(app); break; }
                    catch (InvalidOperationException) { if (i>=300) throw; System.Threading.Thread.Sleep(400); }
                }
                if (Process.GetProcessesByName("FLUXFORM.Seeder").Length!=0 ||
                    Process.GetProcessesByName("voxtrix-host").Length!=0)
                    throw new InvalidOperationException("Stop sharing and voice before changing components.");
                RecoverComponent(home);
                Maintain(home,id,action,progress);
            }
        }

        // Only exact, catalogued release bytes are eligible. Never execute downloaded scripts here.
        private static ReleaseComponent PinnedAddon(string id)
        {
            bool voice=id=="voice";
            if (!voice && id!="vcam") throw new InvalidDataException("Unknown add-on.");
            var item=new ReleaseComponent {
                Id=id, Label=voice?"VOXTRIX":"Virtual Camera",
                ArchiveName=voice?"FLUXFORM-VOXTRIX-Addon-Win64.zip":"FLUXFORM-VCam-Addon-Win64.zip",
                ArchiveBytes=voice?4797851391L:326322L, UncompressedBytes=voice?6295282862L:685826L,
                ArchiveSha256=voice?"b27a3f5bff09f5b0dc0c0c31295fa8097388f9ee39b98f9c9e34f6d2ef84f1a6":"a1d54b1cb8fd4bf2a4dd3309d729a636521957eee2e5fcca61ad741468fc7b9d"
            };
            if (voice) {
                string[] hashes={"e9d21f3006808c4ebe6657c13c29172a022395dd48cbcad519cc5be2dc7c57d7",
                    "b68af0188a14cb87e0be5a3abc00647b21660ed2d07028b52b7ab10d5bd66d46",
                    "b5ebed256b8b7e8c679ce890ba08c9799644971862538913c06baa833d563b7c"};
                for (int i=0;i<3;i++) item.Parts.Add(new ReleasePart { Name=item.ArchiveName+".part00"+(i+1),
                    Sha256=hashes[i],Bytes=i==2?997851391:1900000000 });
            } else item.Parts.Add(new ReleasePart { Name=item.ArchiveName,Sha256=item.ArchiveSha256,Bytes=item.ArchiveBytes });
            return item;
        }

        private static string Prefix(string id)
        {
            switch (id) {
                case "sharing": return "sharing-runtime/";
                case "voice": return "app/voxtrix/";
                case "vcam": return "app/vcam/";
                case "render": return "app/chronotrix/";
                default: throw new InvalidDataException("Unknown component.");
            }
        }

        private static string CheckedPath(string home,string relative)
        {
            string path=SafeDestination(home,relative);
            for (string p=path; !String.Equals(p,home,StringComparison.OrdinalIgnoreCase); p=Path.GetDirectoryName(p)) {
                if (String.IsNullOrEmpty(p)) throw new InvalidDataException("Invalid component path.");
                try {
                    if ((File.GetAttributes(p)&FileAttributes.ReparsePoint)!=0)
                        throw new InvalidDataException("Linked component paths are not supported.");
                } catch (FileNotFoundException) { } catch (DirectoryNotFoundException) { }
            }
            return path;
        }

        private const long VoiceCatalogBytes = 4748719L;
        private const string VoiceCatalogSha256 = "d42187719bfa82f4347e9806d79e1d83cd13b571a8fbb350431ac7d743e47a9a";

        private sealed class VoiceCatalogEntry
        {
            internal string CatalogPath;
            internal string ArchiveEntry;
            internal string OwnedPath;
            internal long Bytes;
            internal string Sha256;
        }

        private static string ValidateCatalogRelativePath(string value)
        {
            if (String.IsNullOrWhiteSpace(value)) throw new InvalidDataException("Invalid VOXTRIX catalog path.");
            string normalized = value.Replace('\\','/');
            if (normalized.StartsWith("/", StringComparison.Ordinal) || normalized.IndexOf(':') >= 0)
                throw new InvalidDataException("Unsafe VOXTRIX catalog path: " + value);
            foreach (string piece in normalized.Split('/'))
                if (String.IsNullOrEmpty(piece) || piece == "." || piece == ".." ||
                    piece.EndsWith(".", StringComparison.Ordinal) || piece.EndsWith(" ", StringComparison.Ordinal) ||
                    piece.IndexOfAny(Path.GetInvalidFileNameChars()) >= 0)
                    throw new InvalidDataException("Unsafe VOXTRIX catalog path: " + value);
            return normalized;
        }

        private static VoiceCatalogEntry VoiceEntry(string path, long bytes, string sha256)
        {
            string normalized = ValidateCatalogRelativePath(path);
            string owned = "app/voxtrix/" + normalized;
            if (normalized.StartsWith("voices/", StringComparison.OrdinalIgnoreCase))
                owned = "app/voxtrix/bundled/" + normalized.Substring("voices/".Length);
            return new VoiceCatalogEntry {
                CatalogPath = normalized,
                ArchiveEntry = "voxtrix/" + normalized,
                OwnedPath = owned,
                Bytes = bytes,
                Sha256 = sha256
            };
        }

        private static List<VoiceCatalogEntry> ParseVoiceCatalog(string text)
        {
            var row = Serializer().Deserialize<Dictionary<string, object>>(text);
            object value;
            if (!row.TryGetValue("schema_version", out value) || Convert.ToInt32(value) != 1 ||
                !row.TryGetValue("kind", out value) || (string)value != "fluxform-voxtrix-addon" ||
                !row.TryGetValue("layout", out value) || (string)value != "voxtrix-portable-v1" ||
                !row.TryGetValue("build_id", out value) || (string)value != "win64-2.0.0")
                throw new InvalidDataException("Unsupported VOXTRIX file catalog.");
            if (!row.TryGetValue("file_count", out value)) throw new InvalidDataException("VOXTRIX catalog count missing.");
            int declaredCount = Convert.ToInt32(value);
            if (!row.TryGetValue("total_bytes", out value)) throw new InvalidDataException("VOXTRIX catalog byte count missing.");
            long declaredBytes = Convert.ToInt64(value);
            if (!row.TryGetValue("files", out value)) throw new InvalidDataException("VOXTRIX catalog files missing.");
            var files = value as IEnumerable;
            if (files == null) throw new InvalidDataException("Invalid VOXTRIX catalog files.");
            var result = new List<VoiceCatalogEntry>();
            var archiveNames = new HashSet<string>(StringComparer.OrdinalIgnoreCase);
            var ownedNames = new HashSet<string>(StringComparer.OrdinalIgnoreCase);
            long total = 0;
            foreach (object item in files) {
                var file = item as Dictionary<string, object>;
                if (file == null) throw new InvalidDataException("Invalid VOXTRIX catalog row.");
                object pathValue, sizeValue, hashValue;
                if (!file.TryGetValue("path", out pathValue) || !file.TryGetValue("size", out sizeValue) || !file.TryGetValue("sha256", out hashValue))
                    throw new InvalidDataException("Incomplete VOXTRIX catalog row.");
                long bytes = Convert.ToInt64(sizeValue);
                if (bytes < 0) throw new InvalidDataException("Invalid VOXTRIX catalog byte count.");
                var entry = VoiceEntry(Convert.ToString(pathValue), bytes, AcquisitionManifest.ValidateHash(Convert.ToString(hashValue), "voxtrix catalog sha256"));
                if (!archiveNames.Add(entry.ArchiveEntry) || !ownedNames.Add(entry.OwnedPath))
                    throw new InvalidDataException("Duplicate VOXTRIX catalog path.");
                total += bytes;
                result.Add(entry);
            }
            if (result.Count != declaredCount || total != declaredBytes)
                throw new InvalidDataException("VOXTRIX catalog totals do not match its file rows.");
            var manifest = VoiceEntry("addon-manifest.json", VoiceCatalogBytes, VoiceCatalogSha256);
            if (!ownedNames.Add(manifest.OwnedPath)) throw new InvalidDataException("Duplicate VOXTRIX catalog manifest.");
            result.Insert(0, manifest);
            return result;
        }

        private static bool TryLoadInstalledVoiceCatalog(string home, out List<VoiceCatalogEntry> catalog)
        {
            catalog = null;
            string path = CheckedPath(home, "app/voxtrix/addon-manifest.json");
            if (!File.Exists(path) || new FileInfo(path).Length != VoiceCatalogBytes ||
                !StringComparer.OrdinalIgnoreCase.Equals(ComponentLayout.Digest(path), VoiceCatalogSha256)) return false;
            catalog = ParseVoiceCatalog(File.ReadAllText(path));
            return true;
        }

        private List<VoiceCatalogEntry> ReadVoiceCatalog(List<string> partPaths)
        {
            using (var input = new ConcatenatedReadStream(partPaths))
            using (var archive = new ZipArchive(input, ZipArchiveMode.Read, false)) {
                ZipArchiveEntry manifest = null;
                foreach (var entry in archive.Entries) {
                    string normalized = entry.FullName.Replace('\\','/');
                    if (!String.Equals(normalized, "FLUXFORM/voxtrix/addon-manifest.json", StringComparison.OrdinalIgnoreCase)) continue;
                    if (manifest != null) throw new InvalidDataException("Duplicate VOXTRIX catalog in release archive.");
                    manifest = entry;
                }
                if (manifest == null) throw new InvalidDataException("VOXTRIX catalog missing from release archive.");
                if (manifest.Length != VoiceCatalogBytes) throw new InvalidDataException("VOXTRIX catalog byte count mismatch.");
                byte[] bytes;
                using (var entryInput = manifest.Open())
                using (var memory = new MemoryStream()) {
                    entryInput.CopyTo(memory);
                    bytes = memory.ToArray();
                }
                if (bytes.LongLength != VoiceCatalogBytes) throw new InvalidDataException("Could not read the complete VOXTRIX catalog.");
                string digest;
                using (var hash = SHA256.Create()) digest = BitConverter.ToString(hash.ComputeHash(bytes)).Replace("-", "").ToLowerInvariant();
                if (!StringComparer.OrdinalIgnoreCase.Equals(digest, VoiceCatalogSha256))
                    throw new InvalidDataException("VOXTRIX catalog SHA-256 mismatch.");
                WriteLog("Verified VOXTRIX file catalog");
                return ParseVoiceCatalog(Encoding.UTF8.GetString(bytes));
            }
        }

        private static long VoiceBytes(IEnumerable<VoiceCatalogEntry> entries)
        {
            long total = 0;
            foreach (var entry in entries) total += entry.Bytes;
            return total;
        }

        private List<VoiceCatalogEntry> ScanVoiceChanges(string home, List<VoiceCatalogEntry> catalog, IProgress<string> progress)
        {
            var mismatches = new VoiceCatalogEntry[catalog.Count];
            int scanned = 0;
            int workers = Math.Max(2, Math.Min(4, Environment.ProcessorCount / 2));
            try {
                Parallel.For(0, catalog.Count, new ParallelOptions { MaxDegreeOfParallelism = workers }, index => {
                    cancellation.ThrowIfCancellationRequested();
                    var entry = catalog[index];
                    var current = new FileInfo(CheckedPath(home, entry.OwnedPath));
                    if (!current.Exists || current.Length != entry.Bytes ||
                        !StringComparer.OrdinalIgnoreCase.Equals(ComponentLayout.Digest(current.FullName), entry.Sha256))
                        mismatches[index] = entry;
                    int done = Interlocked.Increment(ref scanned);
                    if (done % 500 == 0) progress.Report("Checking VOXTRIX files   /   " + done + " of " + catalog.Count);
                });
            } catch (AggregateException error) {
                throw error.GetBaseException();
            }
            var changed = new List<VoiceCatalogEntry>();
            foreach (var entry in mismatches) if (entry != null) changed.Add(entry);
            WriteLog("VOXTRIX catalog scan: " + changed.Count + " changed of " + catalog.Count + " owned files");
            return changed;
        }

        private List<string> AcquirePinnedParts(ReleaseComponent addon, string home, string cache, long extractionBytes)
        {
            var paths = new List<string>();
            Directory.CreateDirectory(cache);
            long missing = 0;
            foreach (var part in addon.Parts) {
                string file = CheckedPath(cache, part.Name);
                CheckedPath(cache, part.Name + ".downloading");
                if (!File.Exists(file) || new FileInfo(file).Length != part.Bytes) missing += part.Bytes;
                paths.Add(file);
            }
            CheckDiskSpace(home, missing + Math.Min(addon.UncompressedBytes, extractionBytes) + 67108864);
            long offset = 0;
            var sources = new List<Mirror> {
                new Mirror { Id = "release", BaseUrl = "https://github.com/Defients/FLUXFORM-Live-Deepfake-Cam-Voice/releases/download/v2.0.2/" },
                new Mirror { Id = "release-v2.0.0", BaseUrl = "https://github.com/Defients/FLUXFORM-Live-Deepfake-Cam-Voice/releases/download/v2.0.0/" }
            };
            foreach (var part in addon.Parts) {
                DownloadPart(sources, part, Path.Combine(cache, part.Name), offset, addon.ArchiveBytes, addon.Id=="voice");
                offset += part.Bytes;
            }
            return paths;
        }

        private void ExtractVoiceFiles(List<string> partPaths, string stage, List<VoiceCatalogEntry> wanted)
        {
            var selected = new Dictionary<string, VoiceCatalogEntry>(StringComparer.OrdinalIgnoreCase);
            foreach (var entry in wanted)
                if (!selected.ContainsKey(entry.ArchiveEntry)) selected.Add(entry.ArchiveEntry, entry);
            if (selected.Count != wanted.Count) throw new InvalidDataException("Duplicate VOXTRIX repair selection.");
            long total = VoiceBytes(wanted);
            long extracted = 0;
            int count = 0;
            var finished = new HashSet<string>(StringComparer.OrdinalIgnoreCase);
            using (var fileHash = SHA256.Create())
            using (var input = new ConcatenatedReadStream(partPaths))
            using (var archive = new ZipArchive(input, ZipArchiveMode.Read, false)) {
                foreach (var zipEntry in archive.Entries) {
                    cancellation.ThrowIfCancellationRequested();
                    string normalized = zipEntry.FullName.Replace('\\','/');
                    if (!normalized.StartsWith("FLUXFORM/voxtrix/", StringComparison.OrdinalIgnoreCase)) continue;
                    string archiveRelative = normalized.Substring("FLUXFORM/".Length);
                    VoiceCatalogEntry item;
                    if (!selected.TryGetValue(archiveRelative, out item)) continue;
                    if (!finished.Add(archiveRelative)) throw new InvalidDataException("Duplicate VOXTRIX archive entry: " + archiveRelative);
                    if (zipEntry.Length != item.Bytes) throw new InvalidDataException("VOXTRIX archive entry byte count mismatch: " + archiveRelative);
                    string destination = CheckedPath(stage, item.OwnedPath);
                    Directory.CreateDirectory(Path.GetDirectoryName(destination));
                    long written = 0;
                    var watch = Stopwatch.StartNew();
                    long lastReportTicks = 0;
                    using (var entryInput = zipEntry.Open())
                    using (var output = new FileStream(destination, FileMode.CreateNew, FileAccess.Write, FileShare.None)) {
                        var buffer = new byte[1024 * 1024];
                        int read;
                        fileHash.Initialize();
                        while (written <= item.Bytes) {
                            int wantedBytes = (int)Math.Min(buffer.Length, item.Bytes - written + 1);
                            if (wantedBytes <= 0) break;
                            read = entryInput.Read(buffer, 0, wantedBytes);
                            if (read == 0) break;
                            cancellation.ThrowIfCancellationRequested();
                            if (written + read > item.Bytes) throw new InvalidDataException("VOXTRIX archive entry exceeds its catalog byte count: " + archiveRelative);
                            fileHash.TransformBlock(buffer, 0, read, buffer, 0);
                            output.Write(buffer, 0, read);
                            written += read;
                            long now = watch.ElapsedMilliseconds;
                            if (now - lastReportTicks >= 250) {
                                lastReportTicks = now;
                                Report("Extracting changed VOXTRIX files", item.OwnedPath, 0.65 + (0.30 * (extracted + written) / (double)Math.Max(1, total)), extracted + written, total);
                            }
                        }
                        fileHash.TransformFinalBlock(new byte[0], 0, 0);
                    }
                    if (written != item.Bytes) throw new InvalidDataException("Incomplete VOXTRIX extraction: " + archiveRelative);
                    string extractedDigest = BitConverter.ToString(fileHash.Hash).Replace("-", "").ToLowerInvariant();
                    if (!StringComparer.OrdinalIgnoreCase.Equals(extractedDigest, item.Sha256))
                        throw new InvalidDataException("VOXTRIX extracted file SHA-256 mismatch: " + archiveRelative);
                    try { File.SetLastWriteTimeUtc(destination, zipEntry.LastWriteTime.UtcDateTime); }
                    catch (IOException) { }
                    extracted += written;
                    count++;
                }
            }
            if (count != selected.Count) throw new InvalidDataException("VOXTRIX release archive is missing selected repair files.");
            WriteLog("Extracted " + count + " changed VOXTRIX files (" + FormatBytes(extracted) + ")");
        }

        private void SweepStagingDebris(string home)
        {
            string liveToken = null;
            string journal = Path.Combine(home, Pending);
            if (File.Exists(journal)) {
                try {
                    var data = Serializer().Deserialize<Dictionary<string, object>>(File.ReadAllText(journal));
                    object tokenValue;
                    if (data.TryGetValue("token", out tokenValue)) liveToken = ".component-" + tokenValue;
                } catch (Exception) { liveToken = ".component-"; }
            }
            foreach (string dir in Directory.GetDirectories(home, ".component-*")) {
                string name = Path.GetFileName(dir);
                if (liveToken != null && String.Equals(name, liveToken, StringComparison.OrdinalIgnoreCase)) continue;
                if (!System.Text.RegularExpressions.Regex.IsMatch(name, @"\A\.component-[0-9a-fA-F]{32}\z")) continue;
                try {
                    Directory.Delete(dir, true);
                    WriteLog("Swept orphaned component staging: " + name);
                } catch (IOException) { WriteLog("Orphaned component staging cleanup deferred: " + name); }
                catch (UnauthorizedAccessException) { WriteLog("Orphaned component staging cleanup needs attention: " + name); }
            }
        }

        private void Maintain(string home,string id,string action,IProgress<string> progress)
        {
            SweepStagingDebris(home);
            bool remove=action=="remove";
            string statePath=CheckedPath(home,"install-state.json");
            var state=Serializer().Deserialize<Dictionary<string,object>>(File.ReadAllText(statePath));
            string token=Guid.NewGuid().ToString("N");
            string work=CheckedPath(home,".component-"+token);
            string stage=Path.Combine(work,"new");
            string prefix=Prefix(id);
            string cache=CheckedPath(home,"download-cache");
            var names=new List<string>();
            string ownership="component-"+id+".files";
            string ownershipPath=CheckedPath(home,ownership);
            ReleaseComponent addon=null;
            List<VoiceCatalogEntry> voiceChanged=null;
            if (id=="vcam" && remove) {
                using (var key=Microsoft.Win32.Registry.ClassesRoot.OpenSubKey(@"CLSID\{16fa6ed9-fbc6-4ded-81eb-93f6d1f71437}\InprocServer32"))
                    if (key!=null) throw new InvalidOperationException("Camera still registered. Review ownership and unregister it first.");
            }
            Directory.CreateDirectory(stage);
            try {
                object previous;
                if (remove && state.TryGetValue(id+"_ownership",out previous) && File.Exists(ownershipPath) &&
                    ComponentLayout.Digest(ownershipPath)==(string)previous) {
                    names.AddRange(File.ReadAllLines(ownershipPath));
                } else if (id=="sharing") {
                    var assembly=Assembly.GetExecutingAssembly();
                    foreach (string name in assembly.GetManifestResourceNames()) {
                        if (!name.StartsWith("Sharing/",StringComparison.Ordinal)) continue;
                        string relative=prefix+name.Substring(8);
                        names.Add(relative);
                        if (remove) continue;
                        string dest=CheckedPath(stage,relative);
                        Directory.CreateDirectory(Path.GetDirectoryName(dest));
                        using (var input=assembly.GetManifestResourceStream(name))
                        using (var output=File.Open(dest,FileMode.CreateNew)) input.CopyTo(output);
                    }
                } else if (id=="render") {
                    if (remove) throw new InvalidOperationException("Legacy Render ownership is unknown. Repair once before removal.");
                    CheckDiskSpace(home,400L*1024*1024);
                    RenderDelivery.Stage(CheckedPath(stage,"app/chronotrix"),CheckedPath(cache,"render"),progress.Report,cancellation.ThrowIfCancellationRequested);
                    foreach (string file in Directory.GetFiles(stage,"*",SearchOption.AllDirectories))
                        names.Add(file.Substring(stage.Length+1).Replace('\\','/'));
                } else if (id=="voice") {
                    addon=PinnedAddon(id);
                    if (remove) {
                        List<VoiceCatalogEntry> removalCatalog;
                        if (!TryLoadInstalledVoiceCatalog(home,out removalCatalog))
                            throw new InvalidOperationException("Voice ownership is unknown. Repair once before removal.");
                        foreach (var entry in removalCatalog) names.Add(entry.OwnedPath);
                    } else {
                        List<VoiceCatalogEntry> catalog;
                        List<VoiceCatalogEntry> changed;
                        if (TryLoadInstalledVoiceCatalog(home,out catalog)) {
                            progress.Report("Checking VOXTRIX files. Please wait…");
                            changed=ScanVoiceChanges(home,catalog,progress);
                            if (changed.Count!=0) {
                                var partPaths=AcquirePinnedParts(addon,home,cache,VoiceBytes(changed));
                                ExtractVoiceFiles(partPaths,stage,changed);
                            } else WriteLog("VOXTRIX already matches the pinned release catalog.");
                        } else {
                            var partPaths=AcquirePinnedParts(addon,home,cache,addon.UncompressedBytes);
                            catalog=ReadVoiceCatalog(partPaths);
                            progress.Report("Checking VOXTRIX files. Please wait…");
                            changed=ScanVoiceChanges(home,catalog,progress);
                            ExtractVoiceFiles(partPaths,stage,changed);
                        }
                        foreach (var entry in catalog) names.Add(entry.OwnedPath);
                        voiceChanged=changed;
                    }
                } else {
                    addon=PinnedAddon(id);
                    if (remove) {
                        names.Add("app/vcam/native/FluxformVcamSource.dll");
                        names.Add("app/vcam/native/FluxformVcamCtl.exe");
                        names.Add("app/vcam/Install-Vcam.ps1");
                        names.Add("app/vcam/Uninstall-Vcam.ps1");
                    } else {
                        var paths=AcquirePinnedParts(addon,home,cache,addon.UncompressedBytes);
                        var entries=new HashSet<string>(StringComparer.OrdinalIgnoreCase);
                        ExtractComponent(addon,paths,Path.Combine(stage,"app"),entries,0,addon.UncompressedBytes);
                        foreach (string relative in entries) names.Add("app/"+relative);
                    }
                }
                if (names.Count==0) throw new InvalidDataException("No owned files found.");
                var owned=new List<string>();
                foreach (string name in names) {
                    if (!name.StartsWith(prefix,StringComparison.OrdinalIgnoreCase)) throw new InvalidDataException("Unexpected component file.");
                    if (name.StartsWith("app/voxtrix/voices/",StringComparison.OrdinalIgnoreCase) ||
                        name.StartsWith("app/chronotrix/jobs/",StringComparison.OrdinalIgnoreCase)) continue;
                    // Public core deliberately omits chronotrix. The six embedded
                    // workers are part of RenderDelivery alongside the interpreter.
                    if (id=="render" && !name.StartsWith(prefix+"runtime/",StringComparison.Ordinal) &&
                        name!=prefix+"managed.version" && !name.EndsWith(".py",StringComparison.Ordinal))
                        throw new InvalidDataException("Unexpected Render Studio file.");
                    if (id!="voice" || remove) CheckedPath(home,name);
                    owned.Add(name);
                }
                if (id=="voice" || id=="vcam") {
                    var rows=new List<object>();
                    foreach (Dictionary<string,object> row in (IEnumerable)state["components"])
                        if ((string)row["id"]!=id) rows.Add(row);
                    if (!remove) rows.Add(new { id=id,archive=addon.ArchiveName,sha256=addon.ArchiveSha256,bytes=addon.ArchiveBytes,uncompressed_bytes=addon.UncompressedBytes });
                    state["components"]=rows;
                }
                state[id+"_installed"]=!remove;
                state[id+"_removed"]=remove;
                bool ownershipChanged=!remove;
                if (remove) state.Remove(id+"_ownership");
                else {
                    var text=new StringBuilder();
                    foreach (string name in owned) text.AppendLine(name);
                    byte[] ownershipData=Encoding.UTF8.GetBytes(text.ToString());
                    string ownershipDigest;
                    using (var hash=SHA256.Create()) ownershipDigest=BitConverter.ToString(hash.ComputeHash(ownershipData)).Replace("-","").ToLowerInvariant();
                    state[id+"_ownership"]=ownershipDigest;
                    ownershipChanged=!File.Exists(ownershipPath) || new FileInfo(ownershipPath).Length!=ownershipData.LongLength ||
                        !StringComparer.OrdinalIgnoreCase.Equals(ComponentLayout.Digest(ownershipPath),ownershipDigest);
                    if (ownershipChanged) File.WriteAllBytes(Path.Combine(stage,ownership),ownershipData);
                }
                var changes=new List<string>();
                if (!remove && id=="voice" && voiceChanged!=null) {
                    foreach (var entry in voiceChanged) {
                        var staged=new FileInfo(CheckedPath(stage,entry.OwnedPath));
                        if (!staged.Exists || staged.Length!=entry.Bytes) throw new InvalidDataException("Incomplete VOXTRIX repair staging.");
                        changes.Add(entry.OwnedPath);
                    }
                } else {
                    int scanned=0;
                    foreach (string relative in owned) {
                        cancellation.ThrowIfCancellationRequested();
                        if (++scanned % 500==0) progress.Report("Checking component files   /   "+scanned+" of "+owned.Count);
                        var current=new FileInfo(CheckedPath(home,relative));
                        if (remove) {
                            if (current.Exists) changes.Add(relative);
                            continue;
                        }
                        var staged=new FileInfo(CheckedPath(stage,relative));
                        if (!staged.Exists) throw new InvalidDataException("Incomplete component staging.");
                        if (!current.Exists || current.Length!=staged.Length || ComponentLayout.Digest(current.FullName)!=ComponentLayout.Digest(staged.FullName))
                            changes.Add(relative);
                    }
                }
                if (ownershipChanged) changes.Add(ownership);
                state["last_component_transaction"]=token;
                File.WriteAllText(Path.Combine(stage,"install-state.json"),Serializer().Serialize(state));
                cancellation.ThrowIfCancellationRequested();
                WriteLog("Change analysis complete: " + changes.Count + " of " + owned.Count + " owned files differ.");
                progress.Report("Committing component files. Please wait…");
                CommitComponent(home,token,changes,remove);
            } finally {
                if (!File.Exists(Path.Combine(home,Pending)) && Directory.Exists(work)) {
                    var cleanup=Stopwatch.StartNew();
                    try { Directory.Delete(work,true); WriteLog("Staging cleanup complete (" + cleanup.ElapsedMilliseconds + " ms)."); }
                    catch (IOException) { WriteLog("Staging cleanup deferred."); }
                    catch (UnauthorizedAccessException) { WriteLog("Staging cleanup needs attention."); }
                }
            }
        }

        // An old file is moved first. A missing backup for a previously existing file
        // means that entry was never reached or was already restored.
        private void CommitComponent(string home,string token,List<string> files,bool remove)
        {
            var all=new List<string>(files) { "install-state.json" };
            var folders=new HashSet<string>(StringComparer.OrdinalIgnoreCase);
            var existed=new Dictionary<string,bool>(StringComparer.OrdinalIgnoreCase);
            string work=CheckedPath(home,".component-"+token);
            var phase=Stopwatch.StartNew();
            WriteLog("Committing " + all.Count + " component entries" + (remove?" (removal)":"") + ".");
            foreach (string file in all) existed.Add(file,File.Exists(CheckedPath(home,file)));
            string journal=Path.Combine(home,Pending);
            ComponentLayout.Atomic(journal,Serializer().Serialize(new { token=token, existed=existed }));
            WriteLog("Commit journal written (" + phase.ElapsedMilliseconds + " ms).");
            phase.Restart();
            var backupFolders=new HashSet<string>(StringComparer.OrdinalIgnoreCase);
            try {
                foreach (string file in all) {
                    string dest=CheckedPath(home,file);
                    string backup=CheckedPath(work,"old/"+file);
                    if (file=="install-state.json" && existed[file]) {
                        if (backupFolders.Add(Path.GetDirectoryName(backup))) Directory.CreateDirectory(Path.GetDirectoryName(backup));
                        File.Replace(CheckedPath(work,"new/"+file),dest,backup);
                        continue;
                    }
                    if (existed[file]) {
                        if (backupFolders.Add(Path.GetDirectoryName(backup))) Directory.CreateDirectory(Path.GetDirectoryName(backup));
                        File.Move(dest,backup);
                    }
                    if (remove && file!="install-state.json") continue;
                    if (folders.Add(Path.GetDirectoryName(dest))) Directory.CreateDirectory(Path.GetDirectoryName(dest));
                    File.Move(CheckedPath(work,"new/"+file),dest);
                }
                WriteLog("Component file moves complete (" + phase.ElapsedMilliseconds + " ms).");
                File.Delete(journal);
            } catch {
                RecoverComponent(home);
                throw;
            }
        }

        private static void RecoverComponent(string home)
        {
            home=Path.GetFullPath(home).TrimEnd(Path.DirectorySeparatorChar);
            string journal=Path.Combine(home,Pending);
            if (!File.Exists(journal)) return;
            if (IsAdministrator() && !ComponentLayout.IsServiceRoot(home))
                throw new InvalidDataException("Unexpected recovery request outside the managed installation.");
            var data=Serializer().Deserialize<Dictionary<string,object>>(File.ReadAllText(journal));
            string token=Guid.ParseExact((string)data["token"],"N").ToString("N");
            string work=CheckedPath(home,".component-"+token);
            if (!Directory.Exists(work)) throw new InvalidDataException("Component recovery needs its original backup.");
            foreach (var item in (Dictionary<string,object>)data["existed"]) {
                if (!System.Text.RegularExpressions.Regex.IsMatch(item.Key,@"\A(install-state\.json|component-(voice|render|sharing|vcam)\.files|sharing-runtime/[^:]+|app/(vcam|voxtrix|chronotrix)/[^:]+)\z"))
                    throw new InvalidDataException("Invalid component journal.");
                string dest=CheckedPath(home,item.Key);
                string old=CheckedPath(work,"old/"+item.Key);
                if ((bool)item.Value && !File.Exists(old)) continue;
                if (File.Exists(old) && File.Exists(dest)) File.Replace(old,dest,null);
                else if (File.Exists(old)) File.Move(old,dest);
                else if (File.Exists(dest)) File.Delete(dest);
            }
            File.Delete(journal);
        }
    }
}
