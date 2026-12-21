using System;
using System.Collections.Generic;
using System.Diagnostics;
using System.Drawing;
using System.IO;
using System.IO.Compression;
using System.Net;
using System.Runtime.InteropServices;
using System.Security.AccessControl;
using System.Security.Cryptography;
using System.Security.Principal;
using System.Text;
using System.Text.RegularExpressions;
using System.Threading;
using System.Web.Script.Serialization;
using System.Windows.Forms;
using Microsoft.Win32;

namespace Fluxform.Acquisition
{
    internal static class Program
    {
        internal const int ExitSuccess = 0;
        internal const int ExitError = 1;
        internal const int ExitCancelled = 2;
        internal const int ExitUsage = 64;

        [STAThread]
        internal static int Main(string[] args)
        {
            ServicePointManager.SecurityProtocol = ServicePointManager.SecurityProtocol | (SecurityProtocolType)3072;
            ServicePointManager.DefaultConnectionLimit = 8;

            if (args.Length > 0 && args[0] == "--service-component")
                return AcquisitionEngine.ServiceMain(args);

            InstallOptions options;
            try
            {
                options = InstallOptions.Parse(args);
            }
            catch (Exception error)
            {
                Output("error: " + error.Message);
                Output(InstallOptions.Usage());
                return ExitUsage;
            }

            if (options.ShowHelp)
            {
                Output(InstallOptions.Usage());
                return ExitSuccess;
            }

            if (string.IsNullOrWhiteSpace(options.InstallRoot))
            {
                Output("error: --install-root is required");
                return ExitUsage;
            }

            if (!options.Uninstall && string.IsNullOrWhiteSpace(options.ManifestSource))
            {
                Output("error: --manifest is required");
                Output(InstallOptions.Usage());
                return ExitUsage;
            }

            if (options.Quiet)
            {
                return RunQuiet(options);
            }

            Application.EnableVisualStyles();
            Application.SetCompatibleTextRenderingDefault(false);
            using (var form = new ProgressForm(options))
            {
                return form.RunModal();
            }
        }

        private static int RunQuiet(InstallOptions options)
        {
            string resultPath = InstallOptions.ResolveResultPath(options);
            CancellationFlag cancellation = null;
            AcquisitionEngine engine = null;
            try
            {
                cancellation = new CancellationFlag(options.CancelFile, options.OperationId);
                engine = new AcquisitionEngine(cancellation);
                engine.Log += delegate(string line) { Output(line); };
                engine.Progress += delegate(AcquisitionProgress progress) { WriteProgress(options.ProgressJson, progress); };
                WriteProgress(options.ProgressJson, new AcquisitionProgress { Phase = "Preparing verified acquisition", Detail = options.Uninstall ? "Preparing removal" : "Validating release manifest", Fraction = 0, BytesDone = 0, BytesTotal = 0 });
                if (options.Uninstall)
                {
                    engine.Uninstall(options);
                }
                else
                {
                    var manifest = AcquisitionManifest.Load(options.ManifestSource, options, engine.LogWriter());
                    engine.Install(manifest, options);
                }
                WriteResult(resultPath, new ResultReport
                {
                    Success = true,
                    Cancelled = false,
                    Error = null,
                    InstallRoot = options.InstallRoot,
                    Operation = options.Uninstall ? "uninstall" : "install",
                    Components = engine.CompletedComponents(),
                    BytesDownloaded = engine.BytesDownloaded,
                    FilesExtracted = engine.FilesExtracted,
                    FinishedUtc = DateTime.UtcNow.ToString("o")
                });
                return ExitSuccess;
            }
            catch (OperationCanceledException)
            {
                WriteProgress(options.ProgressJson, new AcquisitionProgress { Phase = "Cancelling", Detail = "Cancellation requested; acquisition stopped at a safe boundary", Fraction = 0, BytesDone = 0, BytesTotal = 0 });
                bool deleteRequested = cancellation != null && cancellation.DeleteInstallRootRequested;
                bool deleted = deleteRequested && engine != null && engine.DeleteCancelledInstallation(options.InstallRoot);
                if (!deleted || !IsUnderDirectory(resultPath, options.InstallRoot))
                {
                    WriteResult(resultPath, new ResultReport
                    {
                        Success = false,
                        Cancelled = true,
                        Error = deleteRequested ? (deleted ? "cancelled; partial installation deleted" : "cancelled; partial installation deletion failed") : "cancelled",
                        InstallRoot = options.InstallRoot,
                        Operation = options.Uninstall ? "uninstall" : "install",
                        FinishedUtc = DateTime.UtcNow.ToString("o")
                    });
                }
                return ExitCancelled;
            }
            catch (Exception error)
            {
                Output("error: " + error.Message);
                WriteResult(resultPath, new ResultReport
                {
                    Success = false,
                    Cancelled = false,
                    Error = error.Message,
                    InstallRoot = options.InstallRoot,
                    Operation = options.Uninstall ? "uninstall" : "install",
                    FinishedUtc = DateTime.UtcNow.ToString("o")
                });
                return ExitError;
            }
        }

        internal static void Output(string text)
        {
#if CONSOLE
            Console.Out.WriteLine(text);
#endif
        }

        internal static void WriteProgress(string path, AcquisitionProgress progress)
        {
            if (string.IsNullOrWhiteSpace(path) || progress == null) return;
            try
            {
                string parent = Path.GetDirectoryName(Path.GetFullPath(path));
                if (!string.IsNullOrEmpty(parent)) Directory.CreateDirectory(parent);
                var record = new ProgressReport
                {
                    Schema = "fluxform-acquisition-progress-v1",
                    Phase = progress.Phase,
                    Detail = progress.Detail,
                    Fraction = progress.Fraction,
                    BytesDone = progress.BytesDone,
                    BytesTotal = progress.BytesTotal,
                    UpdatedUtc = DateTime.UtcNow.ToString("o")
                };
                string temporary = path + ".tmp";
                File.WriteAllText(temporary, new JavaScriptSerializer().Serialize(record) + Environment.NewLine, new UTF8Encoding(false));
                if (File.Exists(path)) File.Delete(path);
                File.Move(temporary, path);
            }
            catch (IOException) { }
            catch (UnauthorizedAccessException) { }
        }

        private static bool IsUnderDirectory(string path, string root)
        {
            if (string.IsNullOrWhiteSpace(path) || string.IsNullOrWhiteSpace(root)) return false;
            try
            {
                string full = Path.GetFullPath(path).TrimEnd(Path.DirectorySeparatorChar, Path.AltDirectorySeparatorChar);
                string basePath = Path.GetFullPath(root).TrimEnd(Path.DirectorySeparatorChar, Path.AltDirectorySeparatorChar) + Path.DirectorySeparatorChar;
                return full.StartsWith(basePath, StringComparison.OrdinalIgnoreCase);
            }
            catch { return false; }
        }

        internal static void WriteResult(string path, ResultReport report)
        {
            if (string.IsNullOrWhiteSpace(path)) return;
            try
            {
                string parent = Path.GetDirectoryName(Path.GetFullPath(path));
                if (!string.IsNullOrEmpty(parent)) Directory.CreateDirectory(parent);
                var serializer = new JavaScriptSerializer();
                string temporary = path + ".tmp";
                File.WriteAllText(temporary, serializer.Serialize(report) + Environment.NewLine, new UTF8Encoding(false));
                if (File.Exists(path)) File.Delete(path);
                File.Move(temporary, path);
            }
            catch (IOException) { }
            catch (UnauthorizedAccessException) { }
        }
    }

    internal sealed class ProgressReport
    {
        public string Schema;
        public string Phase;
        public string Detail;
        public double Fraction;
        public long BytesDone;
        public long BytesTotal;
        public string UpdatedUtc;
    }

    internal sealed class ResultReport
    {
        public bool Success;
        public bool Cancelled;
        public string Error;
        public string InstallRoot;
        public string Operation;
        public List<string> Components = new List<string>();
        public long BytesDownloaded;
        public long FilesExtracted;
        public string FinishedUtc;
    }

    internal sealed class InstallOptions
    {
        public string ManifestSource;
        public string InstallRoot = Path.Combine(Environment.GetFolderPath(Environment.SpecialFolder.ProgramFiles), "FLUXFORM");
        public string TargetAppRoot;
        public int WaitForExitPid;
        public bool PreserveComponents;
        public bool SkipRegistration;
        public bool SkipDriverRegistration;
        public string ResultJson;
        public string ProgressJson;
        public string CancelFile;
        public string OperationId = "";
        public string LogPath;
        public bool Quiet;
        public bool Uninstall;
        public bool RemoveUserData;
        public bool KeepCache;
        public bool KeepBackup;
        public bool ShowHelp;
        public string TorrentTransportPolicy = "";
        public string SharingPolicy = "";
        public string SharingBackgroundPolicy = "";
        public string SharingLogonPolicy = "";
        public string SharingUploadKiBps = "";
        public string VoicePolicy = "";
        public string RenderPolicy = "";
        public string VcamPolicy = "";
        public readonly HashSet<string> SelectedComponents = new HashSet<string>(StringComparer.OrdinalIgnoreCase);
        public readonly HashSet<string> SkippedComponents = new HashSet<string>(StringComparer.OrdinalIgnoreCase);

        public static string ResolveResultPath(InstallOptions options)
        {
            if (!string.IsNullOrWhiteSpace(options.ResultJson)) return options.ResultJson;
            if (!string.IsNullOrWhiteSpace(options.InstallRoot)) return Path.Combine(options.InstallRoot, "install-result.json");
            return null;
        }

        public static InstallOptions Parse(string[] args)
        {
            var result = new InstallOptions();
            for (int index = 0; index < args.Length; index++)
            {
                string arg = args[index];
                string value;
                switch (arg)
                {
                    case "--manifest": result.ManifestSource = RequiredValue(args, ref index, arg); break;
                    case "--install-root": result.InstallRoot = RequiredValue(args, ref index, arg); break;
                    case "--target-app-root": result.TargetAppRoot = RequiredValue(args, ref index, arg); break;
                    case "--wait-for-exit-pid":
                        value = RequiredValue(args, ref index, arg);
                        if (!int.TryParse(value, out result.WaitForExitPid) || result.WaitForExitPid <= 0)
                            throw new ArgumentException("--wait-for-exit-pid must be a positive process id");
                        break;
                    case "--preserve-components": result.PreserveComponents = true; break;
                    case "--skip-registration": result.SkipRegistration = true; break;
                    case "--skip-driver-registration": result.SkipDriverRegistration = true; break;
                    case "--result-json": result.ResultJson = RequiredValue(args, ref index, arg); break;
                    case "--progress-json": result.ProgressJson = RequiredValue(args, ref index, arg); break;
                    case "--cancel-file": result.CancelFile = RequiredValue(args, ref index, arg); break;
                    case "--operation-id": result.OperationId = RequiredValue(args, ref index, arg); break;
                    case "--log": result.LogPath = RequiredValue(args, ref index, arg); break;
                    case "--select": value = RequiredValue(args, ref index, arg); result.SelectedComponents.Add(value); break;
                    case "--skip": value = RequiredValue(args, ref index, arg); result.SkippedComponents.Add(value); break;
                    case "--include-voice": result.SelectedComponents.Add("voice"); break;
                    case "--exclude-voice": result.SkippedComponents.Add("voice"); break;
                    case "--quiet": result.Quiet = true; break;
                    case "--progress-ui": result.Quiet = false; break;
                    case "--uninstall": result.Uninstall = true; break;
                    case "--remove-user-data": result.RemoveUserData = true; break;
                    case "--keep-cache": result.KeepCache = true; break;
                    case "--keep-backup": result.KeepBackup = true; break;
                    case "--torrent-transport": result.TorrentTransportPolicy = PolicyValue(args, ref index, arg); break;
                    case "--sharing": result.SharingPolicy = PolicyValue(args, ref index, arg); break;
                    case "--sharing-background": result.SharingBackgroundPolicy = PolicyValue(args, ref index, arg); break;
                    case "--sharing-logon": result.SharingLogonPolicy = PolicyValue(args, ref index, arg); break;
                    case "--sharing-upload-kbps": result.SharingUploadKiBps = RequiredValue(args, ref index, arg); break;
                    case "--voice-policy": result.VoicePolicy = PolicyValue(args, ref index, arg); break;
                    case "--render-policy": result.RenderPolicy = PolicyValue(args, ref index, arg); break;
                    case "--vcam-policy": result.VcamPolicy = PolicyValue(args, ref index, arg); break;
                    case "--help":
                    case "-h":
                    case "/?": result.ShowHelp = true; break;
                    default: throw new ArgumentException("unknown argument: " + arg);
                }
            }
            if (!string.IsNullOrWhiteSpace(result.InstallRoot)) result.InstallRoot = Path.GetFullPath(Environment.ExpandEnvironmentVariables(result.InstallRoot));
            if (!string.IsNullOrWhiteSpace(result.TargetAppRoot)) result.TargetAppRoot = Path.GetFullPath(Environment.ExpandEnvironmentVariables(result.TargetAppRoot));
            return result;
        }

        private static string RequiredValue(string[] args, ref int index, string name)
        {
            if (index + 1 >= args.Length) throw new ArgumentException(name + " requires a value");
            index++;
            return args[index];
        }

        private static string PolicyValue(string[] args, ref int index, string name)
        {
            string value = RequiredValue(args, ref index, name);
            if (value == "") return value;
            if (!StringComparer.OrdinalIgnoreCase.Equals(value, "on") && !StringComparer.OrdinalIgnoreCase.Equals(value, "off"))
                throw new ArgumentException(name + " must be on, off, or an empty quoted value");
            return value.ToLowerInvariant();
        }

        public static string Usage()
        {
            return string.Join(Environment.NewLine, new[]
            {
                "FLUXFORM acquisition engine",
                "",
                "Install:",
                "  FLUXFORM.Acquisition.exe --manifest <https-url-or-file> --install-root <dir> [options]",
                "",
                "Options:",
                "  --quiet                  run without a progress window",
                "  --progress-ui            show the progress window",
                "  --select <component>     include an optional component, normally voice",
                "  --skip <component>       exclude an optional component",
                "  --include-voice          shorthand for --select voice",
                "  --exclude-voice          shorthand for --skip voice",
                "  --keep-cache             retain verified payload parts after installation",
                "  --keep-backup            retain the replaced application tree after upgrade",
                "  --target-app-root <dir>  exact payload root for in-place portable updates",
                "  --wait-for-exit-pid <n>  wait for the owning application process to exit",
                "  --skip-registration      omit registry/shortcut recording for portable updates",
                "  --skip-driver-registration  do not rerun optional camera-driver registration",
                "  --result-json <path>     write a machine-readable completion report",
                "  --progress-json <path>   write live machine-readable progress records",
                "  --cancel-file <path>     cancel cooperatively when this file appears",
                "  --operation-id <id>      ignore stale cancellation requests from earlier operations",
                "  --log <path>             write a plain-text acquisition log",
                "",
                "Uninstall:",
                "  FLUXFORM.Acquisition.exe --uninstall --install-root <dir> [--remove-user-data] [--quiet]",
                "",
                "Exit codes: 0 success, 1 error, 2 cancelled, 64 usage error."
            });
        }
    }

    internal sealed class CancellationFlag
    {
        private volatile bool cancelled;
        private readonly string cancelFile;
        private readonly string expectedOperationId;
        public CancellationFlag() : this(null, null) { }
        public CancellationFlag(string cancelFile) : this(cancelFile, null) { }
        public CancellationFlag(string cancelFile, string expectedOperationId) { this.cancelFile = cancelFile; this.expectedOperationId = expectedOperationId; }
        public bool IsCancellationRequested
        {
            get
            {
                if (!cancelled && !string.IsNullOrWhiteSpace(cancelFile) && File.Exists(cancelFile) && RequestMatchesOperation()) cancelled = true;
                return cancelled;
            }
        }
        private bool RequestMatchesOperation()
        {
            if (string.IsNullOrWhiteSpace(expectedOperationId)) return true;
            try
            {
                var data = new JavaScriptSerializer().Deserialize<Dictionary<string, object>>(File.ReadAllText(cancelFile));
                object value;
                return data != null && data.TryGetValue("operation_id", out value) && string.Equals(Convert.ToString(value), expectedOperationId, StringComparison.Ordinal);
            }
            catch { return false; }
        }
        public bool DeleteInstallRootRequested
        {
            get
            {
                if (!IsCancellationRequested || string.IsNullOrWhiteSpace(cancelFile)) return false;
                try
                {
                    string text = File.ReadAllText(cancelFile);
                    if (text.IndexOf("delete-install-root", StringComparison.OrdinalIgnoreCase) >= 0) return true;
                    var data = new JavaScriptSerializer().Deserialize<Dictionary<string, object>>(text);
                    object value;
                    return data != null && data.TryGetValue("delete_install_root", out value) && value is bool && (bool)value;
                }
                catch { return false; }
            }
        }
        public void Cancel() { cancelled = true; }
        public void ThrowIfCancellationRequested()
        {
            if (IsCancellationRequested) throw new OperationCanceledException();
        }
    }

    internal sealed class AcquisitionProgress
    {
        public string Phase;
        public string Detail;
        public double Fraction;
        public long BytesDone;
        public long BytesTotal;
    }

    internal sealed class Mirror
    {
        public string Id;
        public string BaseUrl;
    }

    internal sealed class ReleasePart
    {
        public string Name;
        public long Bytes;
        public string Sha256;
    }

    internal sealed class ReleaseComponent
    {
        public string Id;
        public string Label;
        public bool Required;
        public bool DefaultSelected;
        public string ArchiveName;
        public long ArchiveBytes;
        public string ArchiveSha256;
        public long UncompressedBytes;
        public long FileCount;
        public readonly List<ReleasePart> Parts = new List<ReleasePart>();
    }

    internal sealed class AcquisitionManifest
    {
        public string Version;
        public string BuildId;
        public string ArchiveRoot = "FLUXFORM/";
        public string Executable = "FLUXFORM.exe";
        public readonly List<Mirror> Mirrors = new List<Mirror>();
        public readonly List<ReleaseComponent> Components = new List<ReleaseComponent>();
        public bool BitTorrentEnabled;
        public string SourceJson;

        private static readonly Regex Sha256Pattern = new Regex("^[0-9a-fA-F]{64}$");
        private static readonly Regex IdPattern = new Regex("^[a-z0-9][a-z0-9-]*$");
        private static readonly Regex NamePattern = new Regex("^[A-Za-z0-9][A-Za-z0-9._ -]*$");

        public static AcquisitionManifest Load(string source, InstallOptions options, Action<string> log)
        {
            #if LOCAL_OFFLINE
            string text = Offline.Manifest();
#else
            string text = ManifestTransport.ReadManifestText(source, options, log);
#endif
            var result = Parse(text);
            result.SourceJson = text;
            return result;
        }

        public static AcquisitionManifest Parse(string json)
        {
            var serializer = new JavaScriptSerializer { MaxJsonLength = 16 * 1024 * 1024 };
            var root = serializer.Deserialize<Dictionary<string, object>>(json);
            if (root == null) throw new InvalidDataException("Acquisition manifest is not a JSON object.");
            if (IntField(root, "schema_version", true) != 1) throw new InvalidDataException("Unsupported acquisition manifest schema.");
            if (StringField(root, "kind", true) != "fluxform-acquisition-manifest") throw new InvalidDataException("Not a FLUXFORM acquisition manifest.");

            var result = new AcquisitionManifest();
            var product = ObjectField(root, "product", true);
            result.Version = StringField(product, "version", true);
            result.BuildId = StringField(product, "build_id", false);

            var install = ObjectField(root, "install", false);
            if (install != null)
            {
                result.ArchiveRoot = StringField(install, "archive_root", false);
                result.Executable = StringField(install, "executable", false);
            }
            if (string.IsNullOrWhiteSpace(result.ArchiveRoot)) result.ArchiveRoot = "FLUXFORM/";
            result.ArchiveRoot = result.ArchiveRoot.Replace('\\', '/');
            if (!result.ArchiveRoot.EndsWith("/", StringComparison.Ordinal)) result.ArchiveRoot += "/";
            if (string.IsNullOrWhiteSpace(result.Executable)) result.Executable = "FLUXFORM.exe";

            object mirrorsObj;
            if (!root.TryGetValue("mirrors", out mirrorsObj) || !(mirrorsObj is System.Collections.IEnumerable))
                throw new InvalidDataException("Acquisition manifest has no mirrors.");
            foreach (object item in (System.Collections.IEnumerable)mirrorsObj)
            {
                var row = item as Dictionary<string, object>;
                if (row == null) continue;
                var mirror = new Mirror
                {
                    Id = StringField(row, "id", false),
                    BaseUrl = StringField(row, "base_url", true)
                };
                if (string.IsNullOrWhiteSpace(mirror.Id)) mirror.Id = "mirror-" + (result.Mirrors.Count + 1).ToString();
                if (!mirror.BaseUrl.EndsWith("/", StringComparison.Ordinal)) mirror.BaseUrl += "/";
                ValidateRemoteBase(mirror.BaseUrl);
                result.Mirrors.Add(mirror);
            }
            if (result.Mirrors.Count == 0) throw new InvalidDataException("Acquisition manifest has no usable mirrors.");

            object componentsObj;
            if (!root.TryGetValue("components", out componentsObj) || !(componentsObj is System.Collections.IEnumerable))
                throw new InvalidDataException("Acquisition manifest has no components.");
            var partNames = new HashSet<string>(StringComparer.OrdinalIgnoreCase);
            foreach (object item in (System.Collections.IEnumerable)componentsObj)
            {
                var row = item as Dictionary<string, object>;
                if (row == null) continue;
                var component = new ReleaseComponent
                {
                    Id = StringField(row, "id", true).ToLowerInvariant(),
                    Label = StringField(row, "label", false),
                    Required = BoolField(row, "required", false),
                    DefaultSelected = BoolField(row, "default_selected", false)
                };
                if (!IdPattern.IsMatch(component.Id)) throw new InvalidDataException("Invalid component id: " + component.Id);
                if (string.IsNullOrWhiteSpace(component.Label)) component.Label = component.Id;
                var archive = ObjectField(row, "archive", true);
                component.ArchiveName = ValidateFileName(StringField(archive, "name", true), "archive.name");
                component.ArchiveBytes = IntField(archive, "bytes", true);
                component.ArchiveSha256 = ValidateHash(StringField(archive, "sha256", true), "archive.sha256");
                component.UncompressedBytes = IntField(archive, "uncompressed_bytes", false);
                component.FileCount = IntField(archive, "file_count", false);

                object partsObj;
                if (!row.TryGetValue("parts", out partsObj) || !(partsObj is System.Collections.IEnumerable))
                    throw new InvalidDataException("Component has no parts: " + component.Id);
                long partTotal = 0;
                foreach (object partItem in (System.Collections.IEnumerable)partsObj)
                {
                    var partRow = partItem as Dictionary<string, object>;
                    if (partRow == null) continue;
                    var part = new ReleasePart
                    {
                        Name = ValidateFileName(StringField(partRow, "name", true), "part.name"),
                        Bytes = IntField(partRow, "bytes", true),
                        Sha256 = ValidateHash(StringField(partRow, "sha256", true), "part.sha256")
                    };
                    if (part.Bytes <= 0) throw new InvalidDataException("Part byte count must be positive: " + part.Name);
                    if (!partNames.Add(part.Name)) throw new InvalidDataException("Two components use the same part file name: " + part.Name);
                    partTotal += part.Bytes;
                    component.Parts.Add(part);
                }
                if (component.Parts.Count == 0) throw new InvalidDataException("Component has no usable parts: " + component.Id);
                if (partTotal != component.ArchiveBytes)
                    throw new InvalidDataException("Part byte total does not match archive byte count for " + component.Id);
                result.Components.Add(component);
            }
            object transportsObj;
            if (root.TryGetValue("transports", out transportsObj))
            {
                var transports = transportsObj as Dictionary<string, object>;
                object btObj;
                if (transports != null && transports.TryGetValue("bittorrent", out btObj))
                {
                    var bt = btObj as Dictionary<string, object>;
                    if (bt != null && BoolField(bt, "enabled", false))
                    {
                        var torrentComponents = ObjectField(bt, "components", true);
                        foreach (var component in result.Components)
                        {
                            object rowObj;
                            if (!torrentComponents.TryGetValue(component.Id, out rowObj))
                                throw new InvalidDataException("BitTorrent metadata is missing for component " + component.Id);
                            var torrentRow = rowObj as Dictionary<string, object>;
                            if (torrentRow == null || string.IsNullOrWhiteSpace(StringField(torrentRow, "torrent_base64", true)) ||
                                StringField(torrentRow, "torrent_sha256", true).Length != 64)
                                throw new InvalidDataException("Invalid BitTorrent metadata for component " + component.Id);
                        }
                        result.BitTorrentEnabled = true;
                    }
                }
            }
            if (result.Components.Count == 0) throw new InvalidDataException("Acquisition manifest has no usable components.");
            bool anyRequired = false;
            foreach (var component in result.Components) anyRequired |= component.Required;
            if (!anyRequired) throw new InvalidDataException("Acquisition manifest has no required component.");
            return result;
        }

        public List<ReleaseComponent> SelectedComponents(InstallOptions options)
        {
            var selected = new List<ReleaseComponent>();
            foreach (var component in Components)
            {
                bool include = component.Required || component.DefaultSelected;
                if (component.Id == "voice" && options.VoicePolicy == "on") include = true;
                if (component.Id == "voice" && options.VoicePolicy == "off") include = false;
                if (component.Id == "vcam" && options.VcamPolicy == "on") include = true;
                if (component.Id == "vcam" && options.VcamPolicy == "off") include = false;
                if (options.SelectedComponents.Contains(component.Id)) include = true;
                if (options.SkippedComponents.Contains(component.Id)) include = false;
                if (component.Required && options.SkippedComponents.Contains(component.Id))
                    throw new InvalidOperationException("Required component cannot be skipped: " + component.Id);
                if (include) selected.Add(component);
            }
            if (selected.Count == 0) throw new InvalidOperationException("No payload components were selected.");
            return selected;
        }

        internal static void ValidateRemoteBase(string value)
        {
            Uri uri;
            if (!Uri.TryCreate(value, UriKind.Absolute, out uri)) throw new InvalidDataException("Invalid mirror URL: " + value);
            if (!ManifestTransport.IsAllowedUri(uri)) throw new InvalidDataException("Mirror URL must be HTTPS or loopback HTTP: " + value);
        }

        internal static string ValidateFileName(string value, string field)
        {
            if (string.IsNullOrWhiteSpace(value) || !NamePattern.IsMatch(value) || value.IndexOf('/') >= 0 || value.IndexOf('\\') >= 0 || value.IndexOf(':') >= 0)
                throw new InvalidDataException(field + " is not a safe release file name: " + value);
            return value;
        }

        internal static string ValidateHash(string value, string field)
        {
            if (string.IsNullOrWhiteSpace(value) || !Sha256Pattern.IsMatch(value))
                throw new InvalidDataException(field + " must be a SHA-256 hex string");
            return value.ToLowerInvariant();
        }

        internal static string StringField(Dictionary<string, object> row, string name, bool required)
        {
            object value;
            if (row == null || !row.TryGetValue(name, out value) || value == null)
            {
                if (required) throw new InvalidDataException("Missing required manifest field: " + name);
                return "";
            }
            return Convert.ToString(value);
        }

        internal static long IntField(Dictionary<string, object> row, string name, bool required)
        {
            object value;
            if (row == null || !row.TryGetValue(name, out value) || value == null)
            {
                if (required) throw new InvalidDataException("Missing required manifest field: " + name);
                return 0;
            }
            try { return Convert.ToInt64(value); }
            catch (FormatException) { throw new InvalidDataException("Manifest field is not an integer: " + name); }
            catch (InvalidCastException) { throw new InvalidDataException("Manifest field is not an integer: " + name); }
            catch (OverflowException) { throw new InvalidDataException("Manifest field is out of range: " + name); }
        }

        internal static bool BoolField(Dictionary<string, object> row, string name, bool required)
        {
            object value;
            if (row == null || !row.TryGetValue(name, out value) || value == null)
            {
                if (required) throw new InvalidDataException("Missing required manifest field: " + name);
                return false;
            }
            if (value is bool) return (bool)value;
            bool result;
            if (bool.TryParse(Convert.ToString(value), out result)) return result;
            throw new InvalidDataException("Manifest field is not boolean: " + name);
        }

        internal static Dictionary<string, object> ObjectField(Dictionary<string, object> row, string name, bool required)
        {
            object value;
            if (row == null || !row.TryGetValue(name, out value) || value == null)
            {
                if (required) throw new InvalidDataException("Missing required manifest object: " + name);
                return null;
            }
            var result = value as Dictionary<string, object>;
            if (result == null) throw new InvalidDataException("Manifest field is not an object: " + name);
            return result;
        }
    }

    internal static class ManifestTransport
    {
        public static string ReadManifestText(string source, InstallOptions options, Action<string> log)
        {
            if (string.IsNullOrWhiteSpace(source)) throw new InvalidDataException("Manifest source is empty.");
            source = Environment.ExpandEnvironmentVariables(source);
            if (File.Exists(source))
            {
                if (log != null) log("Reading acquisition manifest " + source);
                return File.ReadAllText(source, Encoding.UTF8);
            }

            Uri uri;
            if (!Uri.TryCreate(source, UriKind.Absolute, out uri)) throw new InvalidDataException("Manifest is neither an existing file nor an absolute URL: " + source);
            if (!IsAllowedUri(uri)) throw new InvalidDataException("Manifest URL must be HTTPS or loopback HTTP.");
            if (uri.Scheme == "file")
            {
                string local = uri.LocalPath;
                if (!File.Exists(local)) throw new FileNotFoundException("Manifest file missing", local);
                if (log != null) log("Reading acquisition manifest " + local);
                return File.ReadAllText(local, Encoding.UTF8);
            }

            if (log != null) log("Downloading acquisition manifest " + uri);
            using (var response = GetValidatedResponse(uri, 0))
            {
                if (response.StatusCode != HttpStatusCode.OK) throw new InvalidDataException("Manifest download returned HTTP " + (int)response.StatusCode);
                using (var input = response.GetResponseStream())
                using (var memory = new MemoryStream())
                {
                    var buffer = new byte[16384];
                    int read;
                    while ((read = input.Read(buffer, 0, buffer.Length)) != 0)
                    {
                        memory.Write(buffer, 0, read);
                        if (memory.Length > 8 * 1024 * 1024) throw new InvalidDataException("Acquisition manifest is too large.");
                    }
                    return Encoding.UTF8.GetString(memory.ToArray());
                }
            }
        }

        public static HttpWebResponse GetValidatedResponse(Uri uri, long position)
        {
            Uri current = uri;
            for (int redirectCount = 0; redirectCount <= 8; redirectCount++)
            {
                if (!IsAllowedUri(current)) throw new InvalidDataException("Download URL must be HTTPS or loopback HTTP: " + current);
                var request = (HttpWebRequest)WebRequest.Create(current);
                request.UserAgent = "FLUXFORM-Acquisition/1.0";
                request.AllowAutoRedirect = false;
                request.Timeout = 30000;
                request.ReadWriteTimeout = 30000;
                if (position > 0) request.AddRange(position);
                HttpWebResponse response;
                try
                {
                    response = (HttpWebResponse)request.GetResponse();
                }
                catch (WebException error)
                {
                    var errorResponse = error.Response as HttpWebResponse;
                    if (errorResponse != null) errorResponse.Close();
                    throw;
                }
                int status = (int)response.StatusCode;
                bool redirect = status == 301 || status == 302 || status == 303 || status == 307 || status == 308;
                if (!redirect)
                {
                    ValidateFinalUri(response.ResponseUri);
                    return response;
                }
                string location = response.Headers["Location"];
                response.Close();
                if (string.IsNullOrWhiteSpace(location)) throw new InvalidDataException("HTTP redirect did not include a Location header.");
                Uri next = new Uri(current, location);
                if (!IsAllowedUri(next)) throw new InvalidDataException("Download redirected to a non-HTTPS endpoint: " + next);
                current = next;
            }
            throw new InvalidDataException("Download exceeded the redirect limit.");
        }

        public static bool IsAllowedUri(Uri uri)
        {
            if (uri == null) return false;
            if (uri.Scheme == Uri.UriSchemeHttps || uri.Scheme == Uri.UriSchemeFile) return true;
            if (uri.Scheme != Uri.UriSchemeHttp) return false;
            string host = (uri.Host ?? "").ToLowerInvariant();
            return host == "localhost" || host == "127.0.0.1" || host == "::1" || host.EndsWith(".localhost", StringComparison.Ordinal);
        }

        public static void ValidateFinalUri(Uri uri)
        {
            if (!IsAllowedUri(uri)) throw new InvalidDataException("Download redirected to a non-HTTPS endpoint: " + uri);
        }
    }


    internal sealed class TorrentSharingState
    {
        public bool Enabled;
        public bool ContinueAfterExit;
        public bool StartAtLogon;
        public int UploadLimitKiBps;
        public bool ExistingFile;

        public static string SettingsPath(string installRoot)
        {
            return Path.Combine(installRoot, "app", "settings", "torrent-sharing.json");
        }

        public static TorrentSharingState Load(string installRoot)
        {
            var result = new TorrentSharingState();
            string path = SettingsPath(installRoot);
            if (!File.Exists(path)) return result;
            result.ExistingFile = true;
            try
            {
                var serializer = new JavaScriptSerializer();
                var row = serializer.Deserialize<Dictionary<string, object>>(File.ReadAllText(path, Encoding.UTF8));
                object value;
                if (row.TryGetValue("enabled", out value)) result.Enabled = Convert.ToBoolean(value);
                if (row.TryGetValue("continue_after_exit", out value)) result.ContinueAfterExit = Convert.ToBoolean(value);
                if (row.TryGetValue("start_at_logon", out value)) result.StartAtLogon = Convert.ToBoolean(value);
                if (row.TryGetValue("upload_limit_kibps", out value)) result.UploadLimitKiBps = Math.Max(0, Convert.ToInt32(value));
            }
            catch (Exception) { return new TorrentSharingState(); }
            return result;
        }

        private static bool Decide(string policy, bool fallback)
        {
            if (policy == "on") return true;
            if (policy == "off") return false;
            return fallback;
        }

        public static TorrentSharingState Resolve(string installRoot, InstallOptions options)
        {
            var existing = Load(installRoot);
            var result = new TorrentSharingState
            {
                ExistingFile = existing.ExistingFile,
                Enabled = Decide(options.SharingPolicy, existing.Enabled),
                ContinueAfterExit = Decide(options.SharingBackgroundPolicy, existing.ContinueAfterExit),
                StartAtLogon = Decide(options.SharingLogonPolicy, existing.StartAtLogon),
                UploadLimitKiBps = existing.UploadLimitKiBps
            };
            if (!string.IsNullOrWhiteSpace(options.SharingUploadKiBps))
            {
                int parsed;
                if (!int.TryParse(options.SharingUploadKiBps, out parsed) || parsed < 0 || parsed > 1024 * 1024)
                    throw new ArgumentException("--sharing-upload-kbps must be an integer from 0 through 1048576");
                result.UploadLimitKiBps = parsed;
            }
            if (!result.Enabled)
            {
                result.ContinueAfterExit = false;
                result.StartAtLogon = false;
            }
            return result;
        }

        public void Save(string installRoot)
        {
            string path = SettingsPath(installRoot);
            Directory.CreateDirectory(Path.GetDirectoryName(path));
            var row = new Dictionary<string, object>
            {
                { "schema_version", 1 },
                { "kind", "fluxform-torrent-sharing-settings" },
                { "enabled", Enabled },
                { "continue_after_exit", ContinueAfterExit },
                { "start_at_logon", StartAtLogon },
                { "upload_limit_kibps", UploadLimitKiBps },
                { "consent_version", "sharing-v1" },
                { "updated_utc", DateTime.UtcNow.ToString("o") }
            };
            var serializer = new JavaScriptSerializer();
            string temporary = path + ".tmp";
            File.WriteAllText(temporary, serializer.Serialize(row) + Environment.NewLine, new UTF8Encoding(false));
            if (File.Exists(path)) File.Delete(path);
            File.Move(temporary, path);
        }
    }

    internal sealed partial class AcquisitionEngine
    {
        private readonly CancellationFlag cancellation;
        private readonly List<string> completedComponents = new List<string>();
        private long bytesDownloaded;
        private long filesExtracted;
        private string logPath;

        public event Action<string> Log;
        public event Action<AcquisitionProgress> Progress;

        public long BytesDownloaded { get { return bytesDownloaded; } }
        public long FilesExtracted { get { return filesExtracted; } }

        public AcquisitionEngine(CancellationFlag cancellation)
        {
            this.cancellation = cancellation ?? new CancellationFlag();
        }

        private static string TargetApp(InstallOptions options)
        {
            return string.IsNullOrWhiteSpace(options.TargetAppRoot) ?
                Path.Combine(options.InstallRoot, "app") : options.TargetAppRoot;
        }

        public Action<string> LogWriter()
        {
            return WriteLog;
        }

        public List<string> CompletedComponents()
        {
            return new List<string>(completedComponents);
        }

        public void Install(AcquisitionManifest manifest, InstallOptions options)
        {
            ValidateInstallRoot(options.InstallRoot);
            Directory.CreateDirectory(options.InstallRoot);
            using (MaintenanceLock(options.InstallRoot))
            {
                RecoverComponent(options.InstallRoot);
                InstallLocked(manifest, options);
            }
        }

        private void InstallLocked(AcquisitionManifest manifest, InstallOptions options)
        {
            ValidateInstallRoot(options.InstallRoot);
            string targetAppRoot = TargetApp(options);
            ValidateInstallRoot(targetAppRoot);
            if (!StringComparer.OrdinalIgnoreCase.Equals(manifest.ArchiveRoot, "FLUXFORM/"))
                throw new InvalidDataException("Unsupported acquisition archive root: " + manifest.ArchiveRoot);
            logPath = string.IsNullOrWhiteSpace(options.LogPath) ? Path.Combine(options.InstallRoot, "install.log") : options.LogPath;
            Directory.CreateDirectory(options.InstallRoot);
            WriteLog("FLUXFORM acquisition started");
            WriteLog("Install root: " + options.InstallRoot);
            WriteLog("Target application root: " + targetAppRoot);
            RecoverInterruptedSwap(targetAppRoot);
            StopSharingHelper(options.InstallRoot);
            WaitForOwningProcess(options.WaitForExitPid);
            var sharing = TorrentSharingState.Resolve(options.InstallRoot, options);
            bool useTorrent = options.TorrentTransportPolicy == "on";
            if (options.TorrentTransportPolicy == "off") useTorrent = false;
            WriteLog("BitTorrent transport policy: " + (useTorrent ? "enabled" : "disabled") + "; post-install seeding: " + (sharing.Enabled ? "enabled" : "disabled"));

            if (options.PreserveComponents) RestoreSelection(options, targetAppRoot);
            var selected = manifest.SelectedComponents(options);
            long compressedTotal = 0;
            long uncompressedTotal = 0;
            var selectedNames = new List<string>();
            foreach (var component in selected)
            {
                compressedTotal += component.ArchiveBytes;
                uncompressedTotal += component.UncompressedBytes;
                selectedNames.Add(component.Id);
            }
            WriteLog("Selected components: " + string.Join(", ", selectedNames.ToArray()));
            bool installRender = options.RenderPolicy == "on" ||
                (options.RenderPolicy == "" && File.Exists(Path.Combine(targetAppRoot,"chronotrix","managed.version")));
            long upgradeBytes = installRender ? 300L * 1024 * 1024 : 0;
            string existingApp = targetAppRoot;
            if (Directory.Exists(existingApp))
            {
                long existingBytes = DirectorySize(existingApp);
                long preservedBytes = EstimatePreservedUserBytes(existingApp);
                upgradeBytes += preservedBytes;
                WriteLog("Upgrade space estimate: existing tree " + FormatBytes(existingBytes) + ", preserved state copy " + FormatBytes(preservedBytes));
            }
            CheckDiskSpace(options.InstallRoot, compressedTotal + uncompressedTotal + upgradeBytes + 256L * 1024 * 1024);

            string cacheRoot = Path.Combine(options.InstallRoot, "download-cache");
            string torrentStateRoot = Path.Combine(options.InstallRoot, "torrent-state");
            string stagingRoot = Path.Combine(options.InstallRoot, ".staging-" + Guid.NewGuid().ToString("N"));
            string stagingApp = Path.Combine(stagingRoot, "app");
            Directory.CreateDirectory(cacheRoot);
            Directory.CreateDirectory(stagingApp);

            var extractedNames = new HashSet<string>(StringComparer.OrdinalIgnoreCase);
            long downloadBase = 0;
            long extractBase = 0;
            bool installCompleted = false;
            try
            {
                var componentPartPaths = new Dictionary<string, List<string>>(StringComparer.OrdinalIgnoreCase);
                bool torrentAcquired = false;
                if (useTorrent) torrentAcquired = TryAcquireWithTorrent(manifest, selected, options.InstallRoot, cacheRoot, torrentStateRoot, compressedTotal);
                foreach (var component in selected)
                {
                    var paths = new List<string>();
                    foreach (var part in component.Parts)
                    {
                        cancellation.ThrowIfCancellationRequested();
                        string destination = Path.Combine(cacheRoot, part.Name);
                        if (!torrentAcquired)
                        {
                            WriteLog("Acquiring " + component.Label + " (" + FormatBytes(component.ArchiveBytes) + " compressed)");
                            DownloadPart(manifest.Mirrors, part, destination, downloadBase, compressedTotal);
                            downloadBase += part.Bytes;
                        }
                        paths.Add(destination);
                    }
                    componentPartPaths[component.Id] = paths;
                }

                foreach (var component in selected)
                {
                    cancellation.ThrowIfCancellationRequested();
                    VerifyComponentArchive(component, componentPartPaths[component.Id]);
                    WriteLog("Extracting " + component.Label + " (" + FormatBytes(component.UncompressedBytes) + " uncompressed)");
                    ExtractComponent(component, componentPartPaths[component.Id], stagingApp, extractedNames, extractBase, uncompressedTotal);
                    extractBase += component.UncompressedBytes;
                    completedComponents.Add(component.Id);
                }

                if (installRender && !completedComponents.Contains("render"))
                {
                    RenderDelivery.Stage(Path.Combine(stagingApp,"chronotrix"),Path.Combine(cacheRoot,"render"),
                        delegate(string message) { WriteLog(message); Report("Render Studio",message,0.96,compressedTotal,compressedTotal); },
                        cancellation.ThrowIfCancellationRequested);
                    completedComponents.Add("render");
                }
                string targetApp = targetAppRoot;
                if (Directory.Exists(targetApp))
                {
                    WriteLog("Preserving user-controlled state from the existing installation");
                    PreserveUserState(targetApp, stagingApp);
                }

                cancellation.ThrowIfCancellationRequested();
                Report("Finalizing installation", "Replacing the application tree", 0.97, compressedTotal, compressedTotal);
                EnsureApplicationClosed(targetApp);
                MoveInstallationIntoPlace(stagingApp, targetApp, options);
                if (!options.SkipDriverRegistration && completedComponents.Contains("vcam"))
                    TryRegisterVcamDriver(targetApp);
                GrantUserStateAccess(targetApp);
                if (!options.SkipRegistration)
                {
                    if (!SharingRemoved(options.InstallRoot)) CopySharingRuntime(options.InstallRoot);
                    PersistAcquisitionManifest(manifest, options.InstallRoot);
                    sharing.Save(options.InstallRoot);
                    if (!sharing.Enabled) SyncSharingFirewallRule(options.InstallRoot, false);
                    TryDeleteFile(Path.Combine(torrentStateRoot, "stop.request"));
                    WriteInstallState(manifest, selected, options);
                    InstallStandaloneAcquisitionCopy(options.InstallRoot);
                    CreateStartMenuShortcut(targetApp);
                }
                Report("Installation complete", "FLUXFORM is ready", 1.0, compressedTotal, compressedTotal);
                WriteLog("FLUXFORM acquisition completed successfully");
                installCompleted = true;
            }
            catch (Exception error)
            {
                WriteLog("error: " + error.Message);
                throw;
            }
            finally
            {
                try
                {
                    if (Directory.Exists(stagingRoot)) Directory.Delete(stagingRoot, true);
                }
                catch (IOException) { }
                catch (UnauthorizedAccessException) { }

                if (!options.KeepCache && !sharing.Enabled && installCompleted)
                {
                    try
                    {
                        if (Directory.Exists(cacheRoot)) Directory.Delete(cacheRoot, true);
                        WriteLog("Download cache removed; use --keep-cache to retain verified payload parts.");
                    }
                    catch (IOException) { WriteLog("Download cache cleanup was incomplete."); }
                    catch (UnauthorizedAccessException) { WriteLog("Download cache cleanup was denied."); }
                }
                else if (options.KeepCache || sharing.Enabled)
                {
                    WriteLog("Verified payload cache retained at " + cacheRoot);
                }
                else if (!installCompleted)
                {
                    WriteLog("Download cache retained for resume after the incomplete installation.");
                }
            }
        }

        public void Uninstall(InstallOptions options)
        {
            ValidateInstallRoot(options.InstallRoot);
            Directory.CreateDirectory(options.InstallRoot);
            using (MaintenanceLock(options.InstallRoot))
            {
                RecoverComponent(options.InstallRoot);
                UninstallLocked(options);
            }
        }

        private void UninstallLocked(InstallOptions options)
        {
            ValidateInstallRoot(options.InstallRoot);
            logPath = string.IsNullOrWhiteSpace(options.LogPath) ? Path.Combine(options.InstallRoot, "uninstall.log") : options.LogPath;
            WriteLog("FLUXFORM uninstall started");
            StopSharingHelper(options.InstallRoot);
            string app = Path.Combine(options.InstallRoot, "app");
            if (Directory.Exists(app))
            {
                if (options.RemoveUserData)
                {
                    WriteLog("Removing application tree including user-controlled data");
                    Directory.Delete(app, true);
                }
                else
                {
                    WriteLog("Removing application payload while preserving user-controlled data");
                    bool preserved = DeleteApplicationSelectively(app, "");
                    if (!preserved)
                    {
                        try { Directory.Delete(app, false); }
                        catch (IOException) { }
                    }
                }
            }

            SyncSharingFirewallRule(options.InstallRoot, false);
            try
            {
                using (var runKey = Registry.CurrentUser.OpenSubKey(@"Software\Microsoft\Windows\CurrentVersion\Run", true))
                {
                    if (runKey != null && Convert.ToString(runKey.GetValue("FLUXFORM Sharing")).StartsWith(
                        "\"" + Path.Combine(options.InstallRoot,"sharing-runtime","FLUXFORM.Seeder.exe") + "\"",StringComparison.OrdinalIgnoreCase))
                        runKey.DeleteValue("FLUXFORM Sharing", false);
                }
            }
            catch (IOException) { }
            catch (UnauthorizedAccessException) { }
            catch (ArgumentException) { }
            string torrentState = Path.Combine(options.InstallRoot, "torrent-state");
            if (Directory.Exists(torrentState)) Directory.Delete(torrentState, true);
            string sharingRuntime = Path.Combine(options.InstallRoot, "sharing-runtime");
            if (Directory.Exists(sharingRuntime)) Directory.Delete(sharingRuntime, true);
            TryDeleteFile(Path.Combine(options.InstallRoot, "acquisition-manifest.json"));
            string cache = Path.Combine(options.InstallRoot, "download-cache");
            if (Directory.Exists(cache)) Directory.Delete(cache, true);
            foreach (string staging in Directory.GetDirectories(options.InstallRoot, ".staging-*"))
            {
                try { Directory.Delete(staging, true); }
                catch (IOException) { }
                catch (UnauthorizedAccessException) { }
            }
            TryDeleteFile(Path.Combine(options.InstallRoot, "install-state.json"));
            TryDeleteFile(Path.Combine(options.InstallRoot, "FLUXFORM.Acquisition.exe"));
            RemoveStartMenuShortcut();
            DeleteInstallStateValues(Registry.LocalMachine);
            DeleteInstallStateValues(Registry.CurrentUser);
            WriteLog("FLUXFORM uninstall completed");
        }

        private string FindSeederExecutable(string installRoot)
        {
            string acquisitionDir = Path.GetDirectoryName(typeof(Program).Assembly.Location);
            string adjacent = Path.Combine(acquisitionDir, "sharing-runtime", "FLUXFORM.Seeder.exe");
            if (File.Exists(adjacent)) return adjacent;
            string installed = Path.Combine(installRoot, "sharing-runtime", "FLUXFORM.Seeder.exe");
            if (File.Exists(installed)) return installed;
            return null;
        }

        private static string QuoteArg(string value)
        {
            return "\"" + value.Replace("\\", "\\\\").Replace("\"", "\\\"") + "\"";
        }

        private bool TryAcquireWithTorrent(AcquisitionManifest manifest, List<ReleaseComponent> selected, string installRoot, string cacheRoot, string stateRoot, long compressedTotal)
        {
            if (!manifest.BitTorrentEnabled)
            {
                WriteLog("BitTorrent transport is not enabled by this acquisition manifest; using HTTP.");
                return false;
            }
            string seeder = FindSeederExecutable(installRoot);
            if (seeder == null)
            {
                WriteLog("BitTorrent sharing runtime is unavailable; falling back to HTTP.");
                return false;
            }
            Directory.CreateDirectory(stateRoot);
            string helperManifest = Path.Combine(stateRoot, "acquisition-manifest.json");
            File.WriteAllText(helperManifest, manifest.SourceJson, new UTF8Encoding(false));
            var ids = new List<string>();
            foreach (var component in selected)
            {
                ids.Add(component.Id);
                foreach (var part in component.Parts) TryDeleteFile(Path.Combine(cacheRoot, part.Name + ".downloading"));
            }
            string arguments = "--mode acquire --manifest " + QuoteArg(helperManifest) +
                " --cache " + QuoteArg(cacheRoot) + " --state " + QuoteArg(stateRoot) +
                " --components " + QuoteArg(string.Join(",", ids.ToArray()));
            WriteLog("Starting hybrid BitTorrent/web-seed acquisition");
            var start = new ProcessStartInfo
            {
                FileName = seeder,
                Arguments = arguments,
                UseShellExecute = false,
                RedirectStandardOutput = true,
                RedirectStandardError = true,
                CreateNoWindow = true,
                WorkingDirectory = Path.GetDirectoryName(seeder)
            };
            var serializer = new JavaScriptSerializer { MaxJsonLength = 4 * 1024 * 1024 };
            using (var process = new Process { StartInfo = start })
            {
                process.OutputDataReceived += delegate(object sender, DataReceivedEventArgs line)
                {
                    if (string.IsNullOrWhiteSpace(line.Data)) return;
                    try
                    {
                        var row = serializer.Deserialize<Dictionary<string, object>>(line.Data);
                        object value;
                        long done = 0;
                        if (row.TryGetValue("cache_bytes", out value)) done = Convert.ToInt64(value);
                        string state = row.ContainsKey("state") ? Convert.ToString(row["state"]) : "downloading";
                        double fraction = compressedTotal <= 0 ? 0 : 0.65 * done / (double)compressedTotal;
                        Report("Downloading release payload", "BitTorrent/web-seed " + state + " — " + FormatBytes(done) + " of " + FormatBytes(compressedTotal), fraction, done, compressedTotal);
                    }
                    catch (Exception) { }
                };
                process.ErrorDataReceived += delegate(object sender, DataReceivedEventArgs line)
                {
                    if (!string.IsNullOrWhiteSpace(line.Data)) WriteLog("torrent helper: " + line.Data);
                };
                try
                {
                    if (!process.Start()) throw new InvalidOperationException("torrent helper did not start");
                    process.BeginOutputReadLine();
                    process.BeginErrorReadLine();
                    while (!process.WaitForExit(250))
                    {
                        if (cancellation.IsCancellationRequested)
                        {
                            try { process.Kill(); } catch (InvalidOperationException) { }
                            cancellation.ThrowIfCancellationRequested();
                        }
                    }
                    process.WaitForExit();
                }
                catch (OperationCanceledException) { throw; }
                catch (Exception error)
                {
                    WriteLog("BitTorrent acquisition could not start: " + error.Message);
                    return false;
                }
                if (process.ExitCode != 0)
                {
                    WriteLog("BitTorrent acquisition failed with exit code " + process.ExitCode + "; falling back to HTTP.");
                    return false;
                }
            }
            foreach (var component in selected)
            {
                foreach (var part in component.Parts)
                {
                    if (!VerifyCompletedPart(part, Path.Combine(cacheRoot, part.Name)))
                    {
                        WriteLog("BitTorrent payload verification incomplete for " + part.Name + "; falling back to HTTP.");
                        return false;
                    }
                }
            }
            bytesDownloaded += compressedTotal;
            WriteLog("Hybrid BitTorrent/web-seed acquisition completed");
            return true;
        }

        private void CopySharingRuntime(string installRoot)
        {
            string seeder = FindSeederExecutable(installRoot);
            if (seeder == null) return;
            string source = Path.GetDirectoryName(seeder);
            string target = Path.Combine(installRoot, "sharing-runtime");
            if (StringComparer.OrdinalIgnoreCase.Equals(Path.GetFullPath(source), Path.GetFullPath(target))) return;
            WriteLog("Installing BitTorrent sharing runtime");
            CopyDirectory(source, target);
        }

        private void SyncSharingFirewallRule(string installRoot, bool enabled)
        {
            // Registering the program-scoped inbound allowance while elevated
            // means the sharing helper never triggers the interactive Windows
            // Firewall prompt when it starts listening. The rule is removed on
            // uninstall and whenever sharing resolves to disabled.
            const string ruleName = "FLUXFORM Sharing";
            string seeder = Path.Combine(installRoot, "sharing-runtime", "FLUXFORM.Seeder.exe");
            try { RunNetsh("advfirewall firewall delete rule name=\"" + ruleName + "\" program=\"" + seeder + "\""); }
            catch (Exception error) { WriteLog("Could not remove stale sharing firewall rule: " + error.Message); }
            if (!enabled || !File.Exists(seeder)) return;
            try
            {
                RunNetsh("advfirewall firewall add rule name=\"" + ruleName + "\" dir=in action=allow program=\"" + seeder + "\" enable=yes");
                WriteLog("Registered inbound firewall allowance for the sharing helper.");
            }
            catch (Exception error) { WriteLog("Could not register sharing firewall rule: " + error.Message); }
        }

        private static void RunNetsh(string arguments)
        {
            var start = new ProcessStartInfo
            {
                FileName = Path.Combine(Environment.SystemDirectory,"netsh.exe"),
                Arguments = arguments,
                UseShellExecute = false,
                CreateNoWindow = true,
                RedirectStandardOutput = true,
                RedirectStandardError = true
            };
            using (var process = Process.Start(start))
            {
                process.WaitForExit(15000);
            }
        }

        private void PersistAcquisitionManifest(AcquisitionManifest manifest, string installRoot)
        {
            try
            {
                string path = Path.Combine(installRoot, "acquisition-manifest.json");
                string temporary = path + ".tmp";
                File.WriteAllText(temporary, manifest.SourceJson, new UTF8Encoding(false));
                if (File.Exists(path)) File.Delete(path);
                File.Move(temporary, path);
            }
            catch (IOException error) { WriteLog("Could not persist acquisition manifest for seeding: " + error.Message); }
            catch (UnauthorizedAccessException error) { WriteLog("Could not persist acquisition manifest for seeding: " + error.Message); }
        }

        private void StopSharingHelper(string installRoot)
        {
            string expected=Path.Combine(installRoot,"sharing-runtime","FLUXFORM.Seeder.exe");
            foreach (var process in Process.GetProcessesByName("FLUXFORM.Seeder"))
            using (process)
            {
                try {
                    if (!String.Equals(process.MainModule.FileName,expected,StringComparison.OrdinalIgnoreCase)) continue;
                    foreach (string path in new[] { Path.Combine(installRoot,"torrent-state"), ComponentLayout.UserState(installRoot) })
                    {
                        if (!Directory.Exists(path) || (File.GetAttributes(path)&FileAttributes.ReparsePoint)!=0) continue;
                        if (IsAdministrator() && path==ComponentLayout.UserState(installRoot)) continue;
                        File.WriteAllText(Path.Combine(path,"stop.request"), DateTime.UtcNow.ToString("o"),Encoding.ASCII);
                    }
                    if (!process.WaitForExit(5000))
                        throw new IOException("Stop sharing in FLUXFORM before servicing this installation.");
                } catch (InvalidOperationException) { /* exited during inspection */ }
            }
        }

        private void DownloadPart(List<Mirror> mirrors, ReleasePart part, string destination, long downloadBase, long downloadTotal, bool trustCompletedLength = false)
        {
            if (trustCompletedLength && File.Exists(destination) && new FileInfo(destination).Length == part.Bytes) {
                WriteLog("Using cached " + part.Name + " pending payload-level verification");
                return;
            }
            if (VerifyCompletedPart(part, destination)) return;
            string temporary = destination + ".downloading";
            Exception lastError = null;
            foreach (var mirror in mirrors)
            {
                for (int attempt = 1; attempt <= 2; attempt++)
                {
                    cancellation.ThrowIfCancellationRequested();
                    try
                    {
                        Uri uri = BuildPartUri(mirror.BaseUrl, part.Name);
                        WriteLog("Downloading " + part.Name + " from " + mirror.Id + (attempt > 1 ? " (retry)" : ""));
                        DownloadPartFrom(uri, part, temporary, destination, downloadBase, downloadTotal);
                        return;
                    }
                    catch (OperationCanceledException) { throw; }
                    catch (Exception error)
                    {
                        lastError = error;
                        WriteLog("download attempt failed for " + part.Name + ": " + error.Message);
                        try
                        {
                            if (File.Exists(temporary) && new FileInfo(temporary).Length > part.Bytes) File.Delete(temporary);
                        }
                        catch (IOException) { }
                        catch (UnauthorizedAccessException) { }
                        if (attempt < 2) Thread.Sleep(1000);
                    }
                }
            }
            throw new InvalidOperationException("Could not download and verify " + part.Name + (lastError == null ? "" : ": " + lastError.Message));
        }

        private void DownloadPartFrom(Uri uri, ReleasePart part, string temporary, string destination, long downloadBase, long downloadTotal)
        {
            if (!ManifestTransport.IsAllowedUri(uri)) throw new InvalidDataException("Part URL must be HTTPS or loopback HTTP: " + uri);
            long position = 0;
            if (File.Exists(temporary))
            {
                position = new FileInfo(temporary).Length;
                if (position > part.Bytes)
                {
                    File.Delete(temporary);
                    position = 0;
                }
                else if (position == part.Bytes)
                {
                    WriteLog("Validating previously completed temporary part " + part.Name);
                    ValidateTemporaryAndPromote(part, temporary, destination);
                    return;
                }
            }

            if (uri.Scheme == Uri.UriSchemeFile)
            {
                using (var input = new FileStream(uri.LocalPath, FileMode.Open, FileAccess.Read, FileShare.Read))
                {
                    CopyDownloadContent(input, position, part, temporary, downloadBase, downloadTotal);
                }
            }
            else
            {
                using (var response = ManifestTransport.GetValidatedResponse(uri, position))
                {
                    bool partial = response.StatusCode == HttpStatusCode.PartialContent;
                    if (!partial && response.StatusCode != HttpStatusCode.OK)
                        throw new InvalidDataException("HTTP " + (int)response.StatusCode + " while downloading " + part.Name);
                    if (position > 0 && !partial) position = 0;
                    using (var input = response.GetResponseStream())
                    {
                        CopyDownloadContent(input, position, part, temporary, downloadBase, downloadTotal);
                    }
                }
            }
            ValidateTemporaryAndPromote(part, temporary, destination);
        }

        private void CopyDownloadContent(Stream input, long position, ReleasePart part, string temporary, long downloadBase, long downloadTotal)
        {
            if (input.CanSeek) input.Position = position;
            var watch = Stopwatch.StartNew();
            long lastReportTicks = 0;
            using (var output = new FileStream(temporary, position == 0 ? FileMode.Create : FileMode.Open, FileAccess.Write, FileShare.None))
            {
                output.Seek(position, SeekOrigin.Begin);
                var buffer = new byte[1024 * 1024];
                while (position < part.Bytes)
                {
                    cancellation.ThrowIfCancellationRequested();
                    int wanted = (int)Math.Min(buffer.Length, part.Bytes - position);
                    int read = input.Read(buffer, 0, wanted);
                    if (read <= 0) throw new EndOfStreamException("Connection ended before " + part.Name + " was complete.");
                    output.Write(buffer, 0, read);
                    position += read;
                    long now = watch.ElapsedMilliseconds;
                    if (now - lastReportTicks >= 250 || position == part.Bytes)
                    {
                        lastReportTicks = now;
                        double fraction = downloadTotal <= 0 ? 0 : (0.65 * (downloadBase + position) / (double)downloadTotal);
                        string speed = FormatBytes((long)(position / Math.Max(0.001, watch.Elapsed.TotalSeconds))) + "/s";
                        Report("Downloading release payload", part.Name + " — " + FormatBytes(position) + " of " + FormatBytes(part.Bytes) + " at " + speed,
                            fraction, downloadBase + position, downloadTotal);
                    }
                }
            }
        }

        private bool VerifyCompletedPart(ReleasePart part, string destination)
        {
            if (!File.Exists(destination)) return false;
            long length = new FileInfo(destination).Length;
            if (length != part.Bytes)
            {
                WriteLog("Discarding completed cache entry with wrong size: " + part.Name);
                File.Delete(destination);
                return false;
            }
            WriteLog("Verifying cached " + part.Name);
            string digest = Sha256File(destination);
            if (!StringComparer.OrdinalIgnoreCase.Equals(digest, part.Sha256))
            {
                WriteLog("Discarding completed cache entry with wrong SHA-256: " + part.Name);
                File.Delete(destination);
                return false;
            }
            WriteLog("Using verified cached " + part.Name);
            return true;
        }

        private void ValidateTemporaryAndPromote(ReleasePart part, string temporary, string destination)
        {
            if (!File.Exists(temporary)) throw new FileNotFoundException("Temporary download missing", temporary);
            long length = new FileInfo(temporary).Length;
            if (length != part.Bytes) throw new InvalidDataException(part.Name + " byte count mismatch: expected " + part.Bytes + ", received " + length);
            WriteLog("Verifying SHA-256 for " + part.Name);
            string digest = Sha256File(temporary);
            if (!StringComparer.OrdinalIgnoreCase.Equals(digest, part.Sha256))
            {
                try { File.Delete(temporary); }
                catch (IOException) { }
                throw new InvalidDataException(part.Name + " SHA-256 mismatch. Expected " + part.Sha256 + ", received " + digest);
            }
            if (File.Exists(destination)) File.Delete(destination);
            File.Move(temporary, destination);
            bytesDownloaded += part.Bytes;
            WriteLog("Verified " + part.Name);
        }

        private void VerifyComponentArchive(ReleaseComponent component, List<string> partPaths)
        {
            if (partPaths.Count != component.Parts.Count)
                throw new InvalidDataException("Component part list is incomplete for " + component.Id);
            for (int index = 0; index < partPaths.Count; index++)
            {
                long length = new FileInfo(partPaths[index]).Length;
                if (length != component.Parts[index].Bytes)
                    throw new InvalidDataException("Verified part length changed before extraction: " + component.Parts[index].Name);
            }
            WriteLog("Verifying assembled archive proof for " + component.Label);
            using (var hash = SHA256.Create())
            {
                using (var crypto = new CryptoStream(Stream.Null, hash, CryptoStreamMode.Write))
                {
                    var buffer = new byte[1024 * 1024];
                    foreach (string path in partPaths)
                    {
                        using (var input = new FileStream(path, FileMode.Open, FileAccess.Read, FileShare.Read))
                        {
                            int read;
                            while ((read = input.Read(buffer, 0, buffer.Length)) != 0)
                            {
                                cancellation.ThrowIfCancellationRequested();
                                crypto.Write(buffer, 0, read);
                            }
                        }
                    }
                    crypto.FlushFinalBlock();
                }
                string digest = BitConverter.ToString(hash.Hash).Replace("-", "").ToLowerInvariant();
                if (!StringComparer.OrdinalIgnoreCase.Equals(digest, component.ArchiveSha256))
                    throw new InvalidDataException(component.ArchiveName + " assembled archive SHA-256 mismatch. Expected " + component.ArchiveSha256 + ", received " + digest);
            }
            WriteLog("Verified assembled archive proof for " + component.ArchiveName);
        }

        private void TryRegisterVcamDriver(string targetApp)
        {
            try
            {
                string script = Path.Combine(targetApp, "vcam", "Install-Vcam.ps1");
                if (!File.Exists(script)) { WriteLog("vcam payload present but Install-Vcam.ps1 missing; skipping driver registration"); return; }
                WriteLog("Registering FLUXFORM Camera driver (one-time elevated step)");
                var start = new System.Diagnostics.ProcessStartInfo("powershell.exe",
                    "-NoProfile -ExecutionPolicy Bypass -File \"" + script + "\"");
                start.UseShellExecute = false;
                start.CreateNoWindow = true;
                var process = System.Diagnostics.Process.Start(start);
                if (process == null) { WriteLog("driver registration did not start"); return; }
                process.WaitForExit(120000);
                WriteLog(process.ExitCode == 0 ?
                    "FLUXFORM Camera driver registered" :
                    "driver registration returned " + process.ExitCode + " — the camera can be installed later from FLUXFORM Settings");
            }
            catch (Exception error) { WriteLog("driver registration skipped: " + error.Message); }
        }

        private void ExtractComponent(ReleaseComponent component, List<string> partPaths, string stagingApp, HashSet<string> extractedNames, long extractBase, long extractTotal)
        {
            using (var input = new ConcatenatedReadStream(partPaths))
            using (var archive = new ZipArchive(input, ZipArchiveMode.Read, false))
            {
                long extractedBytes = 0;
                foreach (var entry in archive.Entries)
                {
                    cancellation.ThrowIfCancellationRequested();
                    string normalized = entry.FullName.Replace('\\', '/');
                    if (!normalized.StartsWith(componentArchiveRoot(component), StringComparison.OrdinalIgnoreCase))
                    {
                        continue;
                    }
                    string relative = normalized.Substring(componentArchiveRoot(component).Length);
                    if (string.IsNullOrEmpty(relative)) continue;
                    if (component.UncompressedBytes > 0 && entry.Length > component.UncompressedBytes - extractedBytes) throw new InvalidDataException("Archive exceeds declared expanded size.");
                    string destination = SafeDestination(stagingApp, relative.TrimEnd('/'));
                    if (normalized.EndsWith("/", StringComparison.Ordinal))
                    {
                        Directory.CreateDirectory(destination);
                        continue;
                    }
                    if (!extractedNames.Add(relative))
                        throw new InvalidDataException("Release payloads contain duplicate file entry: " + relative);
                    string parent = Path.GetDirectoryName(destination);
                    if (!string.IsNullOrEmpty(parent)) Directory.CreateDirectory(parent);
                    var watch = Stopwatch.StartNew();
                    long lastReportTicks = 0;
                    using (var entryInput = entry.Open())
                    using (var output = new FileStream(destination, FileMode.CreateNew, FileAccess.Write, FileShare.None))
                    {
                        var buffer = new byte[1024 * 1024];
                        int read;
                        while ((read = entryInput.Read(buffer, 0, buffer.Length)) != 0)
                        {
                            cancellation.ThrowIfCancellationRequested();
                            output.Write(buffer, 0, read);
                            extractedBytes += read;
                            long now = watch.ElapsedMilliseconds;
                            if (now - lastReportTicks >= 250)
                            {
                                lastReportTicks = now;
                                double fraction = extractTotal <= 0 ? 0.65 : 0.65 + (0.30 * (extractBase + extractedBytes) / (double)extractTotal);
                                Report("Extracting release payload", relative,
                                    fraction, extractBase + extractedBytes, extractTotal);
                            }
                        }
                    }
                    try { File.SetLastWriteTimeUtc(destination, entry.LastWriteTime.UtcDateTime); }
                    catch (IOException) { }
                    filesExtracted++;
                }
                WriteLog("Extracted " + component.Label + " (" + FormatBytes(extractedBytes) + ")");
            }
        }

        private string componentArchiveRoot(ReleaseComponent component)
        {
            return "FLUXFORM/";
        }

        private static string SafeDestination(string root, string relative)
        {
            string normalized = relative.Replace('\\', '/');
            if (normalized.StartsWith("/", StringComparison.Ordinal) || normalized.IndexOf(':') >= 0)
                throw new InvalidDataException("Unsafe archive path: " + relative);
            string[] pieces = normalized.Split('/');
            foreach (string piece in pieces)
            {
                if (string.IsNullOrEmpty(piece) || piece == "." || piece == ".." || piece.EndsWith(".", StringComparison.Ordinal) ||
                    piece.EndsWith(" ", StringComparison.Ordinal) || piece.IndexOfAny(Path.GetInvalidFileNameChars()) >= 0)
                    throw new InvalidDataException("Unsafe archive path: " + relative);
            }
            string combined = Path.GetFullPath(Path.Combine(root, normalized.Replace('/', Path.DirectorySeparatorChar)));
            string rootFull = Path.GetFullPath(root).TrimEnd(Path.DirectorySeparatorChar, Path.AltDirectorySeparatorChar) + Path.DirectorySeparatorChar;
            if (!combined.StartsWith(rootFull, StringComparison.OrdinalIgnoreCase))
                throw new InvalidDataException("Archive path escapes the extraction root: " + relative);
            return combined;
        }

        private static long DirectorySize(string root)
        {
            long total = 0;
            if (!Directory.Exists(root)) return 0;
            var pending = new Stack<string>();
            pending.Push(root);
            while (pending.Count != 0)
            {
                string current = pending.Pop();
                string[] files;
                string[] directories;
                try
                {
                    files = Directory.GetFiles(current);
                    directories = Directory.GetDirectories(current);
                }
                catch (IOException) { continue; }
                catch (UnauthorizedAccessException) { continue; }
                foreach (string file in files)
                {
                    try { total += new FileInfo(file).Length; }
                    catch (IOException) { }
                    catch (UnauthorizedAccessException) { }
                }
                foreach (string directory in directories) pending.Push(directory);
            }
            return total;
        }

        private static long EstimatePreservedUserBytes(string app)
        {
            long total = 0;
            foreach (string name in new[] { "settings", "identities", "faces", "recordings", "diagnostics", "voxtrix/voices", "chronotrix/jobs" })
            {
                total += DirectorySize(Path.Combine(app, name));
            }
            string profiles = Path.Combine(app, "profiles");
            if (Directory.Exists(profiles))
            {
                foreach (string file in Directory.GetFiles(profiles, "*.json", SearchOption.TopDirectoryOnly))
                {
                    if (StringComparer.OrdinalIgnoreCase.Equals(Path.GetFileName(file), "Neutral.json")) continue;
                    try { total += new FileInfo(file).Length; }
                    catch (IOException) { }
                    catch (UnauthorizedAccessException) { }
                }
            }
            total += DirectorySize(Path.Combine(app, "voxtrix", "worker", "rvc_core", "assets", "rmvpe"));
            total += DirectorySize(Path.Combine(app, "vendor", "dot", "saved_models"));
            string gpenEstimate = Path.Combine(app, "vendor", "dot", "src", "dot", "gpen");
            foreach (string file in new[] { "__init__.py", "__init_paths.py", "align_faces.py", "face_enhancement.py" })
            {
                string path = Path.Combine(gpenEstimate, file);
                if (File.Exists(path))
                {
                    try { total += new FileInfo(path).Length; }
                    catch (IOException) { }
                    catch (UnauthorizedAccessException) { }
                }
            }
            total += DirectorySize(Path.Combine(gpenEstimate, "face_model"));
            foreach (string entry in Directory.GetFileSystemEntries(app, "voxtrix.backup-*"))
            {
                if (Directory.Exists(entry)) total += DirectorySize(entry);
                else
                {
                    try { total += new FileInfo(entry).Length; }
                    catch (IOException) { }
                    catch (UnauthorizedAccessException) { }
                }
            }
            return total;
        }

        private void PreserveUserState(string oldApp, string stagingApp)
        {
            foreach (string name in new[] { "settings", "identities", "faces", "recordings", "diagnostics", "voxtrix/voices", "chronotrix/jobs" })
            {
                string source = Path.Combine(oldApp, name);
                if (Directory.Exists(source)) CopyDirectory(source, Path.Combine(stagingApp, name));
            }

            string profiles = Path.Combine(oldApp, "profiles");
            if (Directory.Exists(profiles))
            {
                foreach (string file in Directory.GetFiles(profiles, "*.json", SearchOption.TopDirectoryOnly))
                {
                    if (StringComparer.OrdinalIgnoreCase.Equals(Path.GetFileName(file), "Neutral.json")) continue;
                    string target = Path.Combine(stagingApp, "profiles", Path.GetFileName(file));
                    Directory.CreateDirectory(Path.GetDirectoryName(target));
                    File.Copy(file, target, true);
                }
            }

            string rmvpe = Path.Combine(oldApp, "voxtrix", "worker", "rvc_core", "assets", "rmvpe");
            if (Directory.Exists(rmvpe)) CopyDirectory(rmvpe, Path.Combine(stagingApp, "voxtrix", "worker", "rvc_core", "assets", "rmvpe"));

            // User-acquired checkpoints and restoration provider files survive
            // upgrades/reinstalls — the payload never ships them, so dropping
            // them would force a re-download or silently degrade the install.
            string savedModels = Path.Combine(oldApp, "vendor", "dot", "saved_models");
            if (Directory.Exists(savedModels)) CopyDirectory(savedModels, Path.Combine(stagingApp, "vendor", "dot", "saved_models"));

            string gpenSource = Path.Combine(oldApp, "vendor", "dot", "src", "dot", "gpen");
            string gpenTarget = Path.Combine(stagingApp, "vendor", "dot", "src", "dot", "gpen");
            foreach (string file in new[] { "__init__.py", "__init_paths.py", "align_faces.py", "face_enhancement.py" })
            {
                string path = Path.Combine(gpenSource, file);
                if (File.Exists(path))
                {
                    Directory.CreateDirectory(gpenTarget);
                    File.Copy(path, Path.Combine(gpenTarget, file), true);
                }
            }
            string faceModel = Path.Combine(gpenSource, "face_model");
            if (Directory.Exists(faceModel)) CopyDirectory(faceModel, Path.Combine(gpenTarget, "face_model"));

            foreach (string entry in Directory.GetFileSystemEntries(oldApp, "voxtrix.backup-*"))
            {
                string target = Path.Combine(stagingApp, Path.GetFileName(entry));
                if (Directory.Exists(entry)) CopyDirectory(entry, target);
                else File.Copy(entry, target, true);
            }
        }

        private static void CopyDirectory(string source, string destination)
        {
            Directory.CreateDirectory(destination);
            foreach (string file in Directory.GetFiles(source))
            {
                File.Copy(file, Path.Combine(destination, Path.GetFileName(file)), true);
            }
            foreach (string directory in Directory.GetDirectories(source))
            {
                CopyDirectory(directory, Path.Combine(destination, Path.GetFileName(directory)));
            }
        }

        private static void EnsureApplicationClosed(string targetApp)
        {
            string executable = Path.Combine(targetApp, "FLUXFORM.exe");
            if (!File.Exists(executable)) return;
            try
            {
                using (new FileStream(executable, FileMode.Open, FileAccess.ReadWrite, FileShare.None)) { }
            }
            catch (IOException)
            {
                throw new InvalidOperationException("FLUXFORM appears to be running from the target installation. Close FLUXFORM and try again.");
            }
            catch (UnauthorizedAccessException)
            {
                throw new InvalidOperationException("FLUXFORM appears to be running from the target installation. Close FLUXFORM and try again.");
            }
        }

        private void MoveInstallationIntoPlace(string stagingApp, string targetApp, InstallOptions options)
        {
            string backup = null;
            if (File.Exists(targetApp)) throw new IOException("Installation target is a file, not a directory: " + targetApp);
            if (Directory.Exists(targetApp))
            {
                string normalizedTarget = targetApp.TrimEnd(Path.DirectorySeparatorChar, Path.AltDirectorySeparatorChar);
                string targetParent = Directory.GetParent(normalizedTarget).FullName;
                backup = Path.Combine(targetParent, Path.GetFileName(normalizedTarget) + ".backup-" + DateTime.UtcNow.ToString("yyyyMMdd-HHmmss") + "-" + Guid.NewGuid().ToString("N").Substring(0, 8));
                WriteLog("Moving existing application tree aside");
                Directory.Move(targetApp, backup);
            }
            try
            {
                Directory.Move(stagingApp, targetApp);
            }
            catch
            {
                if (backup != null && Directory.Exists(backup) && !Directory.Exists(targetApp))
                {
                    try { Directory.Move(backup, targetApp); }
                    catch (IOException) { }
                    catch (UnauthorizedAccessException) { }
                }
                throw;
            }

            if (backup != null)
            {
                if (options.KeepBackup)
                {
                    WriteLog("Previous application tree retained at " + backup);
                }
                else
                {
                    WriteLog("Removing replaced application tree");
                    try
                    {
                        Directory.Delete(backup, true);
                    }
                    catch (IOException)
                    {
                        WriteLog("Replaced application tree could not be fully removed and was retained at " + backup);
                    }
                    catch (UnauthorizedAccessException)
                    {
                        WriteLog("Replaced application tree could not be fully removed and was retained at " + backup);
                    }
                }
            }
        }

        private void RecoverInterruptedSwap(string targetApp)
        {
            string normalized = targetApp.TrimEnd(Path.DirectorySeparatorChar, Path.AltDirectorySeparatorChar);
            if (Directory.Exists(normalized)) return;
            var parentInfo = Directory.GetParent(normalized);
            if (parentInfo == null || !parentInfo.Exists) return;
            string parent = parentInfo.FullName;
            string prefix = Path.GetFileName(normalized) + ".backup-";
            string newest = null;
            DateTime stamp = DateTime.MinValue;
            foreach (string candidate in Directory.GetDirectories(parent, prefix + "*"))
            {
                DateTime write = Directory.GetLastWriteTimeUtc(candidate);
                if (write >= stamp)
                {
                    stamp = write;
                    newest = candidate;
                }
            }
            if (newest != null)
            {
                WriteLog("Recovering interrupted installation swap");
                Directory.Move(newest, normalized);
            }
        }

        private void WaitForOwningProcess(int pid)
        {
            if (pid <= 0) return;
            Report("Preparing verified acquisition", "Waiting for FLUXFORM to close", 0, 0, 0);
            WriteLog("Waiting for owning FLUXFORM process " + pid + " to exit");
            var deadline = DateTime.UtcNow.AddMinutes(2);
            while (DateTime.UtcNow < deadline)
            {
                cancellation.ThrowIfCancellationRequested();
                try
                {
                    using (var process = Process.GetProcessById(pid))
                    {
                        if (process.WaitForExit(1000)) return;
                    }
                }
                catch (ArgumentException) { return; }
                catch (InvalidOperationException) { return; }
            }
            throw new InvalidOperationException("FLUXFORM did not close within two minutes; update was not applied.");
        }

        private void InstallStandaloneAcquisitionCopy(string installRoot)
        {
            try
            {
                string packaged = Path.Combine(installRoot, "app", "updater", "FLUXFORM.Updater.exe");
                string source = File.Exists(packaged) ? packaged : typeof(Program).Assembly.Location;
                string target = Path.Combine(installRoot, "FLUXFORM.Acquisition.exe");
                if (string.Equals(Path.GetFullPath(source), Path.GetFullPath(target), StringComparison.OrdinalIgnoreCase)) return;
                File.Copy(source, target, true);
                WriteLog("Installed standalone acquisition update helper");
            }
            catch (Exception error)
            {
                WriteLog("standalone update helper copy skipped: " + error.Message);
            }
        }

        private void WriteInstallState(AcquisitionManifest manifest, List<ReleaseComponent> selected, InstallOptions options)
        {
            var rows = new List<Dictionary<string, object>>();
            foreach (var component in selected)
            {
                rows.Add(new Dictionary<string, object>
                {
                    { "id", component.Id },
                    { "archive", component.ArchiveName },
                    { "sha256", component.ArchiveSha256 },
                    { "bytes", component.ArchiveBytes },
                    { "uncompressed_bytes", component.UncompressedBytes }
                });
            }
            var state = new Dictionary<string, object>
            {
                { "schema_version", 1 },
                { "kind", "fluxform-install-state" },
                { "render_installed", File.Exists(Path.Combine(TargetApp(options),"chronotrix","managed.version")) },
                { "sharing_installed", File.Exists(Path.Combine(options.InstallRoot,"sharing-runtime","FLUXFORM.Seeder.exe")) },
                { "installed_utc", DateTime.UtcNow.ToString("o") },
                { "product_version", manifest.Version },
                { "build_id", manifest.BuildId },
                { "install_root", options.InstallRoot },
                { "layout", IsAdministrator() ? "machine-portable-v1" : "per-user-portable-v1" },
                { "components", rows }
            };
            string path = Path.Combine(options.InstallRoot, "install-state.json");
            var serializer = new JavaScriptSerializer();
            if (File.Exists(path)) {
                var prior=serializer.Deserialize<Dictionary<string,object>>(File.ReadAllText(path));
                foreach (var item in prior)
                    if (!state.ContainsKey(item.Key) && !item.Key.EndsWith("_ownership",StringComparison.Ordinal) &&
                        !item.Key.EndsWith("_removed",StringComparison.Ordinal) && !item.Key.EndsWith("_installed",StringComparison.Ordinal))
                        state[item.Key]=item.Value;
                state["sharing_removed"]=SharingRemoved(options.InstallRoot);
            }
            ComponentLayout.Atomic(path,serializer.Serialize(state)+Environment.NewLine);

            var stateRoot = IsAdministrator() ? Registry.LocalMachine : Registry.CurrentUser;
            if (!TryWriteInstallStateValues(stateRoot, options.InstallRoot, manifest.Version))
                throw new InvalidOperationException("Could not record installed state in the registry.");
        }

        private void GrantUserStateAccess(string appRoot)
        {
            if (!IsAdministrator()) return;
            string fullApp = Path.GetFullPath(appRoot).TrimEnd(Path.DirectorySeparatorChar, Path.AltDirectorySeparatorChar) + Path.DirectorySeparatorChar;
            string programFiles = Path.GetFullPath(Environment.GetFolderPath(Environment.SpecialFolder.ProgramFiles)).TrimEnd(Path.DirectorySeparatorChar, Path.AltDirectorySeparatorChar) + Path.DirectorySeparatorChar;
            if (!fullApp.StartsWith(programFiles, StringComparison.OrdinalIgnoreCase)) return;
            var users = new SecurityIdentifier(WellKnownSidType.BuiltinUsersSid, null);
            foreach (string relative in new[] { "settings", "identities", "faces", "recordings", "diagnostics", "profiles", Path.Combine("voxtrix", "voices"), Path.Combine("chronotrix", "jobs") })
            {
                string path = Path.Combine(appRoot, relative);
                Directory.CreateDirectory(path);
                var directory = new DirectoryInfo(path);
                DirectorySecurity security = directory.GetAccessControl();
                var rule = new FileSystemAccessRule(users, FileSystemRights.Modify | FileSystemRights.Synchronize,
                    InheritanceFlags.ContainerInherit | InheritanceFlags.ObjectInherit,
                    PropagationFlags.None, AccessControlType.Allow);
                bool modified;
                security.ModifyAccessRule(AccessControlModification.Add, rule, out modified);
                if (modified) directory.SetAccessControl(security);
            }
            WriteLog("Granted user write access to FLUXFORM state directories beneath Program Files");
        }

        private static bool TryWriteInstallStateValues(RegistryKey root, string installRoot, string version)
        {
            try
            {
                using (var key = root.CreateSubKey(@"Software\FLUXFORM"))
                {
                    if (key == null) return false;
                    key.SetValue("InstallState", 1, RegistryValueKind.DWord);
                    key.SetValue("InstallRoot", installRoot, RegistryValueKind.String);
                    key.SetValue("Version", version ?? "", RegistryValueKind.String);
                    return true;
                }
            }
            catch (UnauthorizedAccessException) { return false; }
            catch (System.Security.SecurityException) { return false; }
        }

        private static void DeleteInstallStateValues(RegistryKey root)
        {
            try
            {
                using (var key = root.OpenSubKey(@"Software\FLUXFORM", true))
                {
                    if (key == null) return;
                    key.DeleteValue("InstallState", false);
                    key.DeleteValue("InstallRoot", false);
                    key.DeleteValue("Version", false);
                }
            }
            catch (UnauthorizedAccessException) { }
            catch (System.Security.SecurityException) { }
        }

        private static bool IsAdministrator()
        {
            try
            {
                var identity = WindowsIdentity.GetCurrent();
                return identity != null && new WindowsPrincipal(identity).IsInRole(WindowsBuiltInRole.Administrator);
            }
            catch { return false; }
        }

        private static string StartMenuProgramsFolder()
        {
            if (IsAdministrator())
            {
                string common = Environment.GetFolderPath(Environment.SpecialFolder.CommonPrograms);
                if (!string.IsNullOrWhiteSpace(common)) return common;
            }
            return Environment.GetFolderPath(Environment.SpecialFolder.Programs);
        }

        private void CreateStartMenuShortcut(string targetApp)
        {
            object shell = null;
            object link = null;
            try
            {
                string programs = StartMenuProgramsFolder();
                string folder = Path.Combine(programs, "FLUXFORM");
                Directory.CreateDirectory(folder);
                string executable = Path.Combine(targetApp, "FLUXFORM.exe");
                string shortcut = Path.Combine(folder, "FLUXFORM.lnk");
                Type shellType = Type.GetTypeFromProgID("WScript.Shell");
                shell = Activator.CreateInstance(shellType);
                link = shellType.InvokeMember("CreateShortcut", System.Reflection.BindingFlags.InvokeMethod, null, shell, new object[] { shortcut });
                Type linkType = link.GetType();
                linkType.InvokeMember("TargetPath", System.Reflection.BindingFlags.SetProperty, null, link, new object[] { executable });
                linkType.InvokeMember("WorkingDirectory", System.Reflection.BindingFlags.SetProperty, null, link, new object[] { targetApp });
                linkType.InvokeMember("IconLocation", System.Reflection.BindingFlags.SetProperty, null, link, new object[] { executable + ",0" });
                linkType.InvokeMember("Description", System.Reflection.BindingFlags.SetProperty, null, link, new object[] { "FLUXFORM local-first identity studio" });
                linkType.InvokeMember("Save", System.Reflection.BindingFlags.InvokeMethod, null, link, null);
                WriteLog("Start Menu shortcut created at " + shortcut);
            }
            catch (Exception error)
            {
                WriteLog("Start Menu shortcut creation was nonfatal but failed: " + error.Message);
            }
            finally
            {
                if (link != null) Marshal.FinalReleaseComObject(link);
                if (shell != null) Marshal.FinalReleaseComObject(shell);
            }
        }

        private void RemoveStartMenuShortcut()
        {
            try
            {
                foreach (string programs in new[] { Environment.GetFolderPath(Environment.SpecialFolder.CommonPrograms), Environment.GetFolderPath(Environment.SpecialFolder.Programs) })
                {
                    if (string.IsNullOrWhiteSpace(programs)) continue;
                    string folder = Path.Combine(programs, "FLUXFORM");
                    TryDeleteFile(Path.Combine(folder, "FLUXFORM.lnk"));
                    TryDeleteFile(Path.Combine(folder, "Uninstall FLUXFORM.lnk"));
                    if (Directory.Exists(folder) && Directory.GetFileSystemEntries(folder).Length == 0) Directory.Delete(folder);
                }
            }
            catch (IOException) { }
            catch (UnauthorizedAccessException) { }
        }

        private bool DeleteApplicationSelectively(string path, string relative)
        {
            bool preserved = false;
            foreach (string file in Directory.GetFiles(path))
            {
                string rel = CombineRelative(relative, Path.GetFileName(file));
                if (IsPreservedFile(rel)) preserved = true;
                else File.Delete(file);
            }
            foreach (string directory in Directory.GetDirectories(path))
            {
                string rel = CombineRelative(relative, Path.GetFileName(directory));
                if (IsFullyPreservedDirectory(rel))
                {
                    preserved = true;
                    continue;
                }
                bool childPreserved = DeleteApplicationSelectively(directory, rel);
                if (childPreserved)
                {
                    preserved = true;
                }
                else
                {
                    try { Directory.Delete(directory, false); }
                    catch (IOException) { preserved = true; }
                }
            }
            return preserved;
        }

        private static string CombineRelative(string parent, string name)
        {
            return string.IsNullOrEmpty(parent) ? name : parent + "/" + name;
        }

        private static bool IsPreservedFile(string rel)
        {
            string value = rel.Replace('\\', '/');
            if (StartsWithTopStateDirectory(value)) return true;
            if (value.StartsWith("voxtrix.backup-", StringComparison.OrdinalIgnoreCase)) return true;
            if (value.StartsWith("voxtrix/worker/rvc_core/assets/rmvpe/", StringComparison.OrdinalIgnoreCase)) return true;
            if (value.StartsWith("vendor/dot/saved_models/", StringComparison.OrdinalIgnoreCase)) return true;
            if (StringComparer.OrdinalIgnoreCase.Equals(value, "vendor/dot/src/dot/gpen/__init__.py") ||
                StringComparer.OrdinalIgnoreCase.Equals(value, "vendor/dot/src/dot/gpen/__init_paths.py") ||
                StringComparer.OrdinalIgnoreCase.Equals(value, "vendor/dot/src/dot/gpen/align_faces.py") ||
                StringComparer.OrdinalIgnoreCase.Equals(value, "vendor/dot/src/dot/gpen/face_enhancement.py") ||
                value.StartsWith("vendor/dot/src/dot/gpen/face_model/", StringComparison.OrdinalIgnoreCase)) return true;
            if (value.StartsWith("profiles/", StringComparison.OrdinalIgnoreCase) &&
                value.EndsWith(".json", StringComparison.OrdinalIgnoreCase) &&
                value.IndexOf('/', "profiles/".Length) < 0 &&
                !StringComparer.OrdinalIgnoreCase.Equals(Path.GetFileName(value), "Neutral.json")) return true;
            return false;
        }

        private static bool IsFullyPreservedDirectory(string rel)
        {
            string value = rel.Replace('\\', '/').TrimEnd('/');
            foreach (string name in new[] { "settings", "identities", "faces", "recordings", "diagnostics", "voxtrix/voices", "chronotrix/jobs" })
            {
                if (StringComparer.OrdinalIgnoreCase.Equals(value, name) || value.StartsWith(name + "/", StringComparison.OrdinalIgnoreCase)) return true;
            }
            if (value.StartsWith("voxtrix.backup-", StringComparison.OrdinalIgnoreCase)) return true;
            if (StringComparer.OrdinalIgnoreCase.Equals(value, "voxtrix/worker/rvc_core/assets/rmvpe") ||
                value.StartsWith("voxtrix/worker/rvc_core/assets/rmvpe/", StringComparison.OrdinalIgnoreCase)) return true;
            if (StringComparer.OrdinalIgnoreCase.Equals(value, "vendor/dot/saved_models") ||
                value.StartsWith("vendor/dot/saved_models/", StringComparison.OrdinalIgnoreCase)) return true;
            if (StringComparer.OrdinalIgnoreCase.Equals(value, "vendor/dot/src/dot/gpen/face_model") ||
                value.StartsWith("vendor/dot/src/dot/gpen/face_model/", StringComparison.OrdinalIgnoreCase)) return true;
            return false;
        }

        private static bool StartsWithTopStateDirectory(string rel)
        {
            foreach (string name in new[] { "settings", "identities", "faces", "recordings", "diagnostics", "voxtrix/voices", "chronotrix/jobs" })
            {
                if (rel.StartsWith(name + "/", StringComparison.OrdinalIgnoreCase)) return true;
            }
            return false;
        }

        private static void ValidateInstallRoot(string root)
        {
            if (string.IsNullOrWhiteSpace(root)) throw new InvalidOperationException("Install root is empty.");
            string full = Path.GetFullPath(root).TrimEnd(Path.DirectorySeparatorChar, Path.AltDirectorySeparatorChar);
            if (full.Length < 8) throw new InvalidOperationException("Refusing a dangerously short install root: " + full);
            string windows = Environment.GetFolderPath(Environment.SpecialFolder.Windows).TrimEnd(Path.DirectorySeparatorChar, Path.AltDirectorySeparatorChar);
            if (full.StartsWith(windows, StringComparison.OrdinalIgnoreCase)) throw new InvalidOperationException("Refusing to install beneath the Windows directory.");
            string system32 = Path.Combine(windows, "System32");
            if (full.StartsWith(system32, StringComparison.OrdinalIgnoreCase)) throw new InvalidOperationException("Refusing to install beneath System32.");
        }

        public bool DeleteCancelledInstallation(string root)
        {
            ValidateInstallRoot(root);
            string full = Path.GetFullPath(root);
            WriteLog("Cancellation requested: deleting partial installation root " + full);
            StopSharingHelper(full);
            try
            {
                if (Directory.Exists(full)) Directory.Delete(full, true);
                return !Directory.Exists(full);
            }
            catch (Exception error)
            {
                WriteLog("Partial installation removal failed: " + error.Message);
                return false;
            }
        }

        private void CheckDiskSpace(string root, long requiredBytes)
        {
            string pathRoot = Path.GetPathRoot(Path.GetFullPath(root));
            var drive = new DriveInfo(pathRoot);
            if (drive.AvailableFreeSpace < requiredBytes)
                throw new InvalidOperationException("Insufficient free space. Approximately " + FormatBytes(requiredBytes) + " is required during installation; " + FormatBytes(drive.AvailableFreeSpace) + " is available.");
            WriteLog("Free space check: " + FormatBytes(drive.AvailableFreeSpace) + " available, " + FormatBytes(requiredBytes) + " required during installation");
        }

        private static Uri BuildPartUri(string baseUrl, string name)
        {
            var baseUri = new Uri(baseUrl, UriKind.Absolute);
            return new Uri(baseUri, Uri.EscapeDataString(name));
        }

        internal static string Sha256File(string path)
        {
            using (var hash = SHA256.Create())
            using (var stream = new FileStream(path, FileMode.Open, FileAccess.Read, FileShare.Read))
            {
                return BitConverter.ToString(hash.ComputeHash(stream)).Replace("-", "").ToLowerInvariant();
            }
        }

        internal static string FormatBytes(long bytes)
        {
            string[] units = { "B", "KiB", "MiB", "GiB", "TiB" };
            double value = bytes;
            int unit = 0;
            while (value >= 1024 && unit < units.Length - 1)
            {
                value /= 1024;
                unit++;
            }
            return value.ToString(unit == 0 ? "0" : "0.0") + " " + units[unit];
        }

        internal static string FormatBytes(double bytes)
        {
            return FormatBytes((long)bytes);
        }

        private void Report(string phase, string detail, double fraction, long done, long total)
        {
            var handler = Progress;
            if (handler == null) return;
            if (double.IsNaN(fraction) || fraction < 0) fraction = 0;
            if (fraction > 1) fraction = 1;
            handler(new AcquisitionProgress { Phase = phase, Detail = detail, Fraction = fraction, BytesDone = done, BytesTotal = total });
        }

        private void WriteLog(string line)
        {
            string stamped = DateTime.UtcNow.ToString("yyyy-MM-ddTHH:mm:ssZ") + " " + line;
            var handler = Log;
            if (handler != null) handler(stamped);
            if (!string.IsNullOrWhiteSpace(logPath))
            {
                try
                {
                    string parent = Path.GetDirectoryName(Path.GetFullPath(logPath));
                    if (!string.IsNullOrEmpty(parent)) Directory.CreateDirectory(parent);
                    File.AppendAllText(logPath, stamped + Environment.NewLine, new UTF8Encoding(false));
                }
                catch (IOException) { }
                catch (UnauthorizedAccessException) { }
            }
        }

        private static void TryDeleteFile(string path)
        {
            try { if (File.Exists(path)) File.Delete(path); }
            catch (IOException) { }
            catch (UnauthorizedAccessException) { }
        }
    }

    internal sealed class ConcatenatedReadStream : Stream
    {
        private readonly FileStream[] streams;
        private readonly long[] lengths;
        private readonly long[] offsets;
        private readonly long length;
        private long position;

        public ConcatenatedReadStream(IList<string> paths)
        {
            if (paths == null || paths.Count == 0) throw new ArgumentException("at least one input stream is required");
            streams = new FileStream[paths.Count];
            lengths = new long[paths.Count];
            offsets = new long[paths.Count];
            long total = 0;
            try
            {
                for (int index = 0; index < paths.Count; index++)
                {
                    streams[index] = new FileStream(paths[index], FileMode.Open, FileAccess.Read, FileShare.Read);
                    lengths[index] = streams[index].Length;
                    offsets[index] = total;
                    total += lengths[index];
                }
                length = total;
            }
            catch
            {
                Dispose();
                throw;
            }
        }

        public override bool CanRead { get { return true; } }
        public override bool CanSeek { get { return true; } }
        public override bool CanWrite { get { return false; } }
        public override long Length { get { return length; } }
        public override long Position
        {
            get { return position; }
            set
            {
                if (value < 0 || value > length) throw new ArgumentOutOfRangeException("value");
                position = value;
            }
        }

        public override void Flush() { }

        public override long Seek(long offset, SeekOrigin origin)
        {
            long target;
            if (origin == SeekOrigin.Begin) target = offset;
            else if (origin == SeekOrigin.Current) target = position + offset;
            else target = length + offset;
            Position = target;
            return position;
        }

        public override int Read(byte[] buffer, int offset, int count)
        {
            if (buffer == null) throw new ArgumentNullException("buffer");
            if (offset < 0 || count < 0 || offset + count > buffer.Length) throw new ArgumentOutOfRangeException("offset");
            if (position >= length || count == 0) return 0;
            int totalRead = 0;
            while (count > 0 && position < length)
            {
                int index = PartIndex(position);
                long within = position - offsets[index];
                long remaining = lengths[index] - within;
                int wanted = (int)Math.Min(count, remaining);
                var stream = streams[index];
                if (stream.Position != within) stream.Position = within;
                int read = stream.Read(buffer, offset, wanted);
                if (read <= 0) break;
                position += read;
                offset += read;
                count -= read;
                totalRead += read;
            }
            return totalRead;
        }

        private int PartIndex(long absolute)
        {
            for (int index = streams.Length - 1; index >= 0; index--)
            {
                if (absolute >= offsets[index]) return index;
            }
            return 0;
        }

        public override void SetLength(long value) { throw new NotSupportedException(); }
        public override void Write(byte[] buffer, int offset, int count) { throw new NotSupportedException(); }

        protected override void Dispose(bool disposing)
        {
            if (disposing && streams != null)
            {
                foreach (var stream in streams)
                {
                    if (stream != null) stream.Dispose();
                }
            }
            base.Dispose(disposing);
        }
    }

    internal sealed class ProgressForm : Form
    {
        private readonly InstallOptions options;
        private readonly CancellationFlag cancellation;
        private readonly Label title;
        private readonly Label detail;
        private readonly ProgressBar bar;
        private readonly TextBox logBox;
        private readonly Button cancelButton;
        private Thread worker;
        private int exitCode = Program.ExitError;
        private bool finished;

        public ProgressForm(InstallOptions options)
        {
            this.options = options;
            cancellation = new CancellationFlag(options.CancelFile, options.OperationId);
            Text = options.Uninstall ? "FLUXFORM Uninstall" : "FLUXFORM Setup";
            Width = 640;
            Height = 390;
            MinimumSize = new Size(560, 330);
            StartPosition = FormStartPosition.CenterScreen;
            FormBorderStyle = FormBorderStyle.Sizable;
            MaximizeBox = false;

            title = new Label
            {
                Left = 18,
                Top = 16,
                Width = 580,
                Height = 24,
                Anchor = AnchorStyles.Left | AnchorStyles.Right | AnchorStyles.Top,
                Font = new Font(Font.FontFamily, 10.5f, FontStyle.Bold),
                Text = options.Uninstall ? "Preparing uninstall" : "Preparing installation"
            };
            detail = new Label
            {
                Left = 18,
                Top = 43,
                Width = 580,
                Height = 22,
                Anchor = AnchorStyles.Left | AnchorStyles.Right | AnchorStyles.Top,
                Text = "Starting…"
            };
            bar = new ProgressBar
            {
                Left = 18,
                Top = 72,
                Width = 580,
                Height = 20,
                Anchor = AnchorStyles.Left | AnchorStyles.Right | AnchorStyles.Top,
                Minimum = 0,
                Maximum = 1000
            };
            logBox = new TextBox
            {
                Left = 18,
                Top = 104,
                Width = 580,
                Height = 185,
                Anchor = AnchorStyles.Left | AnchorStyles.Right | AnchorStyles.Top | AnchorStyles.Bottom,
                Multiline = true,
                ReadOnly = true,
                ScrollBars = ScrollBars.Vertical,
                Font = new Font(FontFamily.GenericMonospace, 8.5f)
            };
            cancelButton = new Button
            {
                Left = 500,
                Top = 300,
                Width = 98,
                Height = 30,
                Anchor = AnchorStyles.Right | AnchorStyles.Bottom,
                Text = "Cancel"
            };
            cancelButton.Click += delegate { CancelPressed(); };
            Controls.Add(title);
            Controls.Add(detail);
            Controls.Add(bar);
            Controls.Add(logBox);
            Controls.Add(cancelButton);
        }

        public int RunModal()
        {
            ShowDialog();
            return exitCode;
        }

        protected override void OnShown(EventArgs e)
        {
            base.OnShown(e);
            worker = new Thread(Work);
            worker.IsBackground = true;
            worker.Start();
        }

        private void Work()
        {
            try
            {
                var engine = new AcquisitionEngine(cancellation);
                engine.Log += delegate(string line) { AppendLog(line); };
                engine.Progress += delegate(AcquisitionProgress progress) { Program.WriteProgress(options.ProgressJson, progress); UpdateProgress(progress); };
                if (options.Uninstall)
                {
                    engine.Uninstall(options);
                }
                else
                {
                    var manifest = AcquisitionManifest.Load(options.ManifestSource, options, engine.LogWriter());
                    engine.Install(manifest, options);
                }
                exitCode = Program.ExitSuccess;
                BeginInvoke(new Action(delegate { Close(); }));
            }
            catch (OperationCanceledException)
            {
                exitCode = Program.ExitCancelled;
                BeginInvoke(new Action(delegate { ShowTerminalState("Operation cancelled", "The operation was cancelled. Partial downloads may be resumed by running setup again."); }));
            }
            catch (Exception error)
            {
                exitCode = Program.ExitError;
                string message = error.Message;
                BeginInvoke(new Action(delegate { ShowTerminalState("Setup could not complete", message); }));
            }
            finally
            {
                string resultPath = InstallOptions.ResolveResultPath(options);
                Program.WriteResult(resultPath, new ResultReport
                {
                    Success = exitCode == Program.ExitSuccess,
                    Cancelled = exitCode == Program.ExitCancelled,
                    Error = exitCode == Program.ExitSuccess ? null : (exitCode == Program.ExitCancelled ? "cancelled" : "see install.log"),
                    InstallRoot = options.InstallRoot,
                    Operation = options.Uninstall ? "uninstall" : "install",
                    FinishedUtc = DateTime.UtcNow.ToString("o")
                });
            }
        }

        private void AppendLog(string line)
        {
            if (IsDisposed) return;
            try
            {
                BeginInvoke(new Action(delegate
                {
                    if (logBox.TextLength > 128 * 1024) logBox.Text = logBox.Text.Substring(logBox.TextLength - 96 * 1024);
                    logBox.AppendText(line + Environment.NewLine);
                }));
            }
            catch (ObjectDisposedException) { }
            catch (InvalidOperationException) { }
        }

        private void UpdateProgress(AcquisitionProgress progress)
        {
            if (IsDisposed) return;
            try
            {
                BeginInvoke(new Action(delegate
                {
                    title.Text = progress.Phase;
                    detail.Text = progress.Detail;
                    bar.Value = Math.Max(bar.Minimum, Math.Min(bar.Maximum, (int)(progress.Fraction * bar.Maximum)));
                }));
            }
            catch (ObjectDisposedException) { }
            catch (InvalidOperationException) { }
        }

        private void ShowTerminalState(string heading, string message)
        {
            finished = true;
            title.Text = heading;
            detail.Text = message;
            cancelButton.Text = "Close";
            cancelButton.Enabled = true;
        }

        private void CancelPressed()
        {
            if (finished)
            {
                Close();
                return;
            }
            cancellation.Cancel();
            cancelButton.Enabled = false;
            detail.Text = "Cancelling…";
        }

        protected override void OnFormClosing(FormClosingEventArgs e)
        {
            if (!finished && exitCode == Program.ExitError && worker != null && worker.IsAlive)
            {
                cancellation.Cancel();
            }
            base.OnFormClosing(e);
        }
    }
}
