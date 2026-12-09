using System;
using System.Collections.Generic;
using System.Drawing;
using System.Globalization;
using System.IO;
using System.Text;
using System.Threading.Tasks;
using System.Web.Script.Serialization;
using System.Windows.Forms;

namespace Fluxform
{
    // VOXTRIX voice workspace — the voice conversion command surface.
    //
    // Lifecycle contract (ADR-002): the shell owns one voxtrix-host process;
    // conversion failure is fail-closed (silence, never raw passthrough);
    // live retune applies at conversion block boundaries without restart.
    internal sealed partial class Portal
    {
        private VoxtrixHost voxtrix;
        private bool voxtrixHandshakeDone;
        private bool voiceModelHelperRunning;
        private const string VoiceRmvpeMissingProblem = "RMVPE pitch model missing.";
        // All host access serializes through this lock: the device query runs on a
        // background thread while conversion control stays on the UI thread, and the
        // client correlates responses by command name — concurrent use could dispose
        // a live process or collide same-name commands. Commands are millisecond-fast,
        // so contention is negligible. lock() is reentrant per-thread, so nested
        // ensure+use sequences are safe.
        private readonly object voiceHostLock = new object();
        private string voiceModelPath, voiceIndexPath;
        private double voicePitch, voiceFormant, voiceIndexRate, voiceRmsMix = 0.5;
        // Realtime is the primary path: it is the only mode that produces
        // audible output on actual devices. The synthetic source is a
        // diagnostic generator for validating the conversion chain itself.
        private bool voiceSynthetic = false;
        // devices: null/empty id = system default
        private string voiceInputDevice, voiceOutputDevice, voiceMonitorDevice;
        private bool voiceNoiseSuppress;
        private bool voiceEchoCancel;
        private bool voiceMonitorEnabled, voiceMonitorMuted;
        private double voiceMonitorGainDb = -12.0;
        // quality: configure-time conversion geometry (restart-required)
        private double voiceBlockMs = 130.0, voiceCrossfadeMs = 80.0, voiceExtraMs = 2000.0;
        private int voiceLatencyBlocks = 2;
        // sync: user alignment delay for voice/video lip-sync, live-adjustable
        private double voiceOutputDelayMs;
        // legacy keeps the historical engine default until the user authors acoustics.
        private string voiceResonantMode = "legacy";
        private bool voiceAcousticAuthored;
        private bool voiceOutputMute;
        private bool voiceCodecPreview;
        private string voiceAcousticPreset = "";
        private Dictionary<string, object> voiceAcousticChain;
        private bool voiceDevicesQueried, voiceQueryingDevices;
        private bool voiceAudioStarted;
        private VoxtrixHost.Telemetry voiceTelemetry;
        private System.Windows.Forms.Timer voiceTimer;
        private Label voiceStateValue, voiceNeuralValue, voicePerfValue, voiceHealthValue;
        private bool voiceUpdatingControls;
        private LevelMeter voiceInputMeter, voiceOutputMeter;
        private FluxButton voiceStartButton, voiceStopButton;
        private SignalWaveform voiceWaveIn, voiceWaveOut;
        private RoutingPath voiceRouting;
        private readonly System.Collections.Generic.List<Control> voiceRestartControls = new System.Collections.Generic.List<Control>();
        private readonly System.Collections.Generic.List<Control> voiceDeviceControls = new System.Collections.Generic.List<Control>();
        private Label voiceBusyHint;
        private Label voiceTapStatus;
        private bool voiceTapBusy;

        // ---------------- recent voice-model library ----------------

        // One entry in the bounded most-recently-used voice-model library shown
        // in the Voice studio picker.  Nickname is a display-only alias; the
        // underlying file stem always stays visible beside it so the model
        // remains identifiable.
        private sealed class VoiceModelEntry
        {
            public string ModelPath;
            public string Nickname;
            public bool IsBundled;

            public string Stem
            {
                get
                {
                    string stem = Path.GetFileNameWithoutExtension(ModelPath ?? "");
                    return string.IsNullOrEmpty(stem) ? (ModelPath ?? "") : stem;
                }
            }

            public override string ToString()
            {
                string text = string.IsNullOrEmpty(Nickname) ? Stem : Nickname + "  ·  " + Stem;
                if (IsBundled) text += "  (bundled starter)";
                return File.Exists(ModelPath) ? text : text + "  (missing)";
            }
        }

        private const int VoiceModelHistoryLimit = 12;
        private readonly List<VoiceModelEntry> voiceModelHistory = new List<VoiceModelEntry>();

        private int VoiceModelIndex(string path)
        {
            if (string.IsNullOrEmpty(path)) return -1;
            for (int i = 0; i < voiceModelHistory.Count; i++)
                if (VoicePathEqual(voiceModelHistory[i].ModelPath, path)) return i;
            return -1;
        }

        // Moves a model to the front of the recent library, preserving its
        // nickname across re-selection, and trims to the bounded depth.  Every
        // voiceModelPath write funnel feeds here so the library honestly
        // records what the user actually used.
        private VoiceModelEntry RememberVoiceModel(string path)
        {
            if (string.IsNullOrEmpty(path)) return null;
            string full = Path.GetFullPath(path);
            int existing = VoiceModelIndex(full);
            VoiceModelEntry entry;
            if (existing >= 0)
            {
                entry = voiceModelHistory[existing];
                voiceModelHistory.RemoveAt(existing);
                entry.ModelPath = full;
            }
            else entry = new VoiceModelEntry { ModelPath = full };
            entry.IsBundled = VoicePathEqual(full, VoiceBundledModel);
            voiceModelHistory.Insert(0, entry);
            // A guarded file rename can legitimately land on a path a stale
            // missing entry already occupies: collapse those duplicates so the
            // library never shows the same file twice.
            for (int i = voiceModelHistory.Count - 1; i >= 1; i--)
                if (VoicePathEqual(voiceModelHistory[i].ModelPath, entry.ModelPath))
                    voiceModelHistory.RemoveAt(i);
            while (voiceModelHistory.Count > VoiceModelHistoryLimit)
                voiceModelHistory.RemoveAt(voiceModelHistory.Count - 1);
            return entry;
        }

        private static readonly System.Text.RegularExpressions.Regex VoiceModelNicknamePattern =
            new System.Text.RegularExpressions.Regex(@"^[^<>\x00-\x1f]{1,80}$",
                System.Text.RegularExpressions.RegexOptions.Compiled);

        private static string NormalizeVoiceModelNickname(string value)
        {
            string text = (value ?? "").Trim();
            if (!VoiceModelNicknamePattern.IsMatch(text))
                throw new FormatException("Voice model nicknames must be 1-80 characters and must not contain control characters or '<' or '>'.");
            return text;
        }

        private static readonly System.Text.RegularExpressions.Regex VoiceModelReservedStem =
            new System.Text.RegularExpressions.Regex(@"^(con|prn|aux|nul|com[1-9]|lpt[1-9])$",
                System.Text.RegularExpressions.RegexOptions.Compiled | System.Text.RegularExpressions.RegexOptions.IgnoreCase);

        // Validates a user-entered stem for a real on-disk rename.  A trailing
        // ".pth" the user typed is stripped — the extension is forced by the
        // rename itself, never doubled or replaced with something else.
        private static string NormalizeVoiceModelFileStem(string value)
        {
            string text = (value ?? "").Trim();
            if (text.EndsWith(".pth", StringComparison.OrdinalIgnoreCase))
                text = text.Substring(0, text.Length - 4).TrimEnd();
            if (text.Length == 0 || text.Length > 120)
                throw new FormatException("Voice model file names must be 1-120 characters.");
            if (text.IndexOfAny(Path.GetInvalidFileNameChars()) >= 0)
                throw new FormatException("Voice model file names must not contain \\ / : * ? \" < > | or control characters.");
            if (text.EndsWith(".", StringComparison.Ordinal))
                throw new FormatException("Voice model file names must not end with a dot.");
            if (VoiceModelReservedStem.IsMatch(text))
                throw new FormatException("'" + text + "' is reserved by Windows. Choose a different file name.");
            return text;
        }

        // The library persists as one strict JSON array inside the private
        // heartlink.xml preference document: [{"path":"…","label":"…"},…]
        // MRU-first.  Paths use the same portable-reference convention as the
        // singular voice_model preference so the portable tree stays relocatable.
        private static string VoiceModelJsonEscape(string value)
        {
            var text = new System.Text.StringBuilder(value.Length + 2);
            text.Append('"');
            foreach (char c in value)
            {
                switch (c)
                {
                    case '"': text.Append("\\\""); break;
                    case '\\': text.Append("\\\\"); break;
                    case '\b': text.Append("\\b"); break;
                    case '\f': text.Append("\\f"); break;
                    case '\n': text.Append("\\n"); break;
                    case '\r': text.Append("\\r"); break;
                    case '\t': text.Append("\\t"); break;
                    default:
                        if (c < ' ') text.Append("\\u").Append(((int)c).ToString("x4", CultureInfo.InvariantCulture));
                        else text.Append(c);
                        break;
                }
            }
            text.Append('"');
            return text.ToString();
        }

        private string SerializeVoiceModelHistory()
        {
            if (voiceModelHistory.Count == 0) return "";
            var output = new System.Text.StringBuilder(256);
            output.Append('[');
            for (int i = 0; i < voiceModelHistory.Count; i++)
            {
                var entry = voiceModelHistory[i];
                if (i != 0) output.Append(',');
                output.Append("{\"path\":").Append(VoiceModelJsonEscape(PortablePath(entry.ModelPath)));
                if (!string.IsNullOrEmpty(entry.Nickname))
                    output.Append(",\"label\":").Append(VoiceModelJsonEscape(entry.Nickname));
                output.Append('}');
            }
            output.Append(']');
            return output.ToString();
        }

        private static bool VoiceReferenceTraverses(string reference)
        {
            foreach (string part in reference.Split(Path.DirectorySeparatorChar, Path.AltDirectorySeparatorChar))
                if (part == "..") return true;
            return false;
        }

        // Strictly decodes the persisted library.  Anything malformed throws
        // FormatException so the preference loader's existing backup recovery
        // engages instead of silently dropping or trusting the state.
        private void LoadVoiceModelHistory(string encoded)
        {
            voiceModelHistory.Clear();
            if (string.IsNullOrEmpty(encoded)) return;
            if (encoded.Length > 24576)
                throw new FormatException("Preferences voice_model_history is larger than the bounded library can hold.");
            var rows = Profiles.ReadStrictJson(encoded, "preferences voice_model_history") as object[];
            if (rows == null)
                throw new FormatException("Preferences voice_model_history must be a JSON array.");
            if (rows.Length > VoiceModelHistoryLimit)
                throw new FormatException("Preferences voice_model_history is limited to " + VoiceModelHistoryLimit + " entries.");
            foreach (object row in rows)
            {
                var members = row as Dictionary<string, object>;
                if (members == null)
                    throw new FormatException("Preferences voice_model_history entries must be JSON objects.");
                foreach (var pair in members)
                    if (pair.Key != "path" && pair.Key != "label")
                        throw new FormatException("Preferences voice_model_history received an unsupported key '" + pair.Key + "'.");
                object pathValue, labelValue;
                if (!members.TryGetValue("path", out pathValue) || !(pathValue is string))
                    throw new FormatException("Preferences voice_model_history entries require a string path.");
                string reference = (string)pathValue;
                if (reference.Length == 0 || reference.Length > 1024 || reference.IndexOf('\0') >= 0)
                    throw new FormatException("Preferences voice_model_history path is not a valid local reference.");
                if (!Path.IsPathRooted(reference) && VoiceReferenceTraverses(reference))
                    throw new FormatException("Preferences voice_model_history must not traverse outside the portable application directory.");
                string label = null;
                if (members.TryGetValue("label", out labelValue))
                {
                    if (!(labelValue is string))
                        throw new FormatException("Preferences voice_model_history labels must be strings.");
                    label = NormalizeVoiceModelNickname((string)labelValue);
                }
                string resolved = LoadPath(reference);
                if (string.IsNullOrEmpty(resolved) || VoiceModelIndex(resolved) >= 0) continue;
                voiceModelHistory.Add(new VoiceModelEntry { ModelPath = resolved, Nickname = label,
                    IsBundled = VoicePathEqual(resolved, VoiceBundledModel) });
            }
        }

        // ---------------- guarded real file rename ----------------

        // Saved identities whose voice configuration references this model
        // file.  Enumeration is deterministic and skips unreadable documents
        // the same way the wardrobe does.
        private List<IdentityLibraryEntry> VoiceIdentitiesUsingModel(string sourcePath)
        {
            var result = new List<IdentityLibraryEntry>();
            if (string.IsNullOrEmpty(sourcePath)) return result;
            foreach (var entry in IdentityStore.List(root))
            {
                if (!entry.Valid || entry.Record.Voice == null) continue;
                string resolved = IdentityStore.ResolveReference(root, entry.Record.Voice.ModelReference);
                if (!string.IsNullOrEmpty(resolved) && VoicePathEqual(resolved, sourcePath)) result.Add(entry);
            }
            return result;
        }

        // Windows cannot always perform a case-only rename in one step, so
        // those move through a temporary sibling.  A crash between the two
        // moves leaves the obviously-named temporary file rather than data loss.
        private static void MoveVoiceModelFile(string from, string to, bool caseOnly)
        {
            if (!caseOnly) { File.Move(from, to); return; }
            string temp = Path.Combine(Path.GetDirectoryName(from), ".fluxform-rename-" + Guid.NewGuid().ToString("N") + ".tmp");
            File.Move(from, temp);
            try { File.Move(temp, to); }
            catch
            {
                try { File.Move(temp, from); } catch { }
                throw;
            }
        }

        // Renames the real .pth file on disk and migrates every saved identity
        // reference to the new name.  Ordering minimizes the corruption window:
        // the file moves first, then each identity document is rewritten through
        // the existing atomic save path.  Any failure restores the original
        // identity bytes and moves the file back before surfacing; in-memory
        // active-identity metadata is only touched once every write has
        // succeeded.  A companion .index sharing the old stem is deliberately
        // left alone — the warning dialog discloses that pairing consequence.
        private void RenameVoiceModelFile(VoiceModelEntry entry, string newStem)
        {
            string stem = NormalizeVoiceModelFileStem(newStem);
            string source = Path.GetFullPath(entry.ModelPath);
            if (!File.Exists(source))
                throw new FileNotFoundException("The voice model file is missing.", source);
            if (VoiceConversionRunning())
                throw new InvalidOperationException("Stop voice conversion before renaming the model file.");
            if (VoicePathEqual(source, VoiceBundledModel))
                throw new InvalidOperationException("The bundled starter voice is application content and cannot be renamed. Choose a copy of it instead.");
            string directory = Path.GetDirectoryName(source);
            string target = Path.Combine(directory, stem + ".pth");
            if (string.Equals(source, target, StringComparison.Ordinal))
                throw new FormatException("That is already the model's file name.");
            bool caseOnly = string.Equals(source, target, StringComparison.OrdinalIgnoreCase) &&
                !string.Equals(source, target, StringComparison.Ordinal);
            if (!caseOnly && File.Exists(target))
                throw new IOException("A file named " + stem + ".pth already exists in that folder.");
            if (target.Length >= 260)
                throw new FormatException("The renamed path would exceed the Windows path length limit. Choose a shorter name.");

            var affected = VoiceIdentitiesUsingModel(source);
            var originals = new Dictionary<string, byte[]>(StringComparer.OrdinalIgnoreCase);
            foreach (var item in affected) originals[item.Path] = File.ReadAllBytes(item.Path);

            bool moved = false;
            var rewritten = new List<IdentityLibraryEntry>();
            var metadataUpdates = new List<KeyValuePair<IdentityRecord, string>>();
            try
            {
                MoveVoiceModelFile(source, target, caseOnly);
                moved = true;

                foreach (var item in affected)
                {
                    var updated = item.Record.Clone();
                    updated.Voice.ModelReference = IdentityStore.PortableReference(root, target);
                    string savedPath = IdentityStore.Save(root, updated);
                    rewritten.Add(item);
                    if (activeIdentity != null && activeIdentity.Id == updated.Id)
                        metadataUpdates.Add(new KeyValuePair<IdentityRecord, string>(updated, savedPath));
                }
                foreach (var pending in metadataUpdates)
                    UpdateActiveIdentityMetadata(pending.Key, pending.Value);

                entry.ModelPath = target;
                if (VoicePathEqual(voiceModelPath, source)) voiceModelPath = target;
                RememberVoiceModel(target);
                Remember(); Title(); RefreshContextChips();
            }
            catch (Exception error)
            {
                string rollbackProblem = null;
                foreach (var item in rewritten)
                {
                    byte[] originalBytes;
                    if (originals.TryGetValue(item.Path, out originalBytes))
                    {
                        try { IdentityStore.WriteAtomicBytes(item.Path, originalBytes); }
                        catch (Exception rollbackError) { rollbackProblem = rollbackError.Message; }
                    }
                }
                if (moved)
                {
                    try { MoveVoiceModelFile(target, source, caseOnly); }
                    catch (Exception rollbackError) { rollbackProblem = rollbackError.Message; }
                }
                if (rollbackProblem != null)
                    throw new InvalidOperationException(error.Message +
                        "  The rollback was incomplete (" + rollbackProblem +
                        ") — the model file or its identity references may need manual repair.", error);
                throw;
            }
        }

        // Voice runtime resolution is package-local. Released builds never
        // borrow files by walking through the development checkout. An explicit
        // FLUXFORM_VOXTRIX_ROOT override remains available for engineering and
        // is reported as such in validation evidence.
        private string VoiceOverrideRoot
        {
            get
            {
                string value = Environment.GetEnvironmentVariable("FLUXFORM_VOXTRIX_ROOT");
                return string.IsNullOrWhiteSpace(value) ? null : Path.GetFullPath(value);
            }
        }

        private bool VoiceUsingDeveloperOverride { get { return VoiceOverrideRoot != null; } }
        private string VoiceRoot { get { return VoiceOverrideRoot ?? Path.Combine(root, "voxtrix"); } }

        private static string VoiceFirstExisting(string voiceRoot, params string[] relativePaths)
        {
            foreach (string relative in relativePaths)
            {
                string candidate = Path.GetFullPath(Path.Combine(voiceRoot, relative));
                if (File.Exists(candidate) || Directory.Exists(candidate)) return candidate;
            }
            return Path.GetFullPath(Path.Combine(voiceRoot, relativePaths[0]));
        }

        private string VoiceHostExe
        {
            get
            {
                return VoiceFirstExisting(VoiceRoot,
                    Path.Combine("host", "voxtrix-host.exe"),
                    Path.Combine("native", "target", "release", "voxtrix-host.exe"),
                    Path.Combine("native", "target", "debug", "voxtrix-host.exe"));
            }
        }
        private string VoicePython
        {
            get
            {
                return VoiceFirstExisting(VoiceRoot,
                    Path.Combine("runtime", "python.exe"),
                    Path.Combine("runtime-dev", "Scripts", "python.exe"));
            }
        }
        private string VoiceWorker { get { return VoiceFirstExisting(VoiceRoot, Path.Combine("worker", "rvc_worker.py")); } }
        private string VoiceCore { get { return VoiceFirstExisting(VoiceRoot, Path.Combine("worker", "rvc_core")); } }
        private string VoiceModelHelper { get { return Path.Combine(VoiceRoot, "GET-VOXTRIX-MODELS.cmd"); } }
        private string VoiceBundledModel { get { return VoiceFirstExisting(VoiceRoot, Path.Combine("voices", "deffy", "deffy.pth")); } }
        private string VoiceBundledIndex { get { return VoiceFirstExisting(VoiceRoot, Path.Combine("voices", "deffy", "deffy.index")); } }

        // The designated starter voice is payload content, not user state.  It is
        // only a fallback for an unconfigured installation; a saved user model
        // always wins, and selecting another model replaces it normally.
        private void VoiceApplyBundledDefault()
        {
            if (!string.IsNullOrEmpty(voiceModelPath)) return;
            string model = VoiceBundledModel;
            if (!File.Exists(model)) return;
            voiceModelPath = model;
            RememberVoiceModel(model);
            string index = VoiceBundledIndex;
            voiceIndexPath = File.Exists(index) ? index : null;
        }

        private Dictionary<string, object> VoiceAddonDocument()
        {
            string path = Path.Combine(VoiceRoot, "addon.json");
            if (!File.Exists(path)) return null;
            try
            {
                return new JavaScriptSerializer().Deserialize<Dictionary<string, object>>(File.ReadAllText(path));
            }
            catch (Exception)
            {
                return new Dictionary<string, object> { { "malformed", true } };
            }
        }

        private string VoiceAddonProblem()
        {
            if (!Directory.Exists(VoiceRoot))
            {
                return VoiceUsingDeveloperOverride
                    ? "The explicit FLUXFORM_VOXTRIX_ROOT development override does not exist: " + VoiceRoot
                    : "The optional VOXTRIX add-on is not installed. Extract the matching FLUXFORM-VOXTRIX-Addon-Win64.zip into the same parent folder as the base FLUXFORM zip so the FLUXFORM directories merge, then restart FLUXFORM.";
            }
            if (VoiceUsingDeveloperOverride) return null;
            if (!File.Exists(Path.Combine(VoiceRoot, "addon.json")))
                return "The VOXTRIX folder is present but addon.json is missing. Install the complete matching add-on archive rather than copying individual files.";
            var addon = VoiceAddonDocument();
            if (addon == null || addon.ContainsKey("malformed"))
                return "VOXTRIX addon.json is missing or malformed. Reinstall the optional voice add-on.";
            object kind, layout, compatible;
            if (!addon.TryGetValue("kind", out kind) || !string.Equals(Convert.ToString(kind), "fluxform-voxtrix-addon", StringComparison.Ordinal))
                return "VOXTRIX addon.json does not identify a FLUXFORM voice add-on. Reinstall the optional voice add-on.";
            if (!addon.TryGetValue("layout", out layout) || !string.Equals(Convert.ToString(layout), "voxtrix-portable-v1", StringComparison.Ordinal))
                return "This VOXTRIX add-on uses an unsupported layout. Install the add-on built for FLUXFORM " + Version + ".";
            if (!addon.TryGetValue("compatible_portal_version", out compatible) ||
                !string.Equals(Convert.ToString(compatible), Version, StringComparison.OrdinalIgnoreCase))
                return "This VOXTRIX add-on is incompatible with FLUXFORM " + Version + ". Install the add-on released for the same application version.";
            return null;
        }

        private Dictionary<string, object> VoiceRuntimeEvidence()
        {
            return new Dictionary<string, object> {
                { "voice_root", VoiceRoot },
                { "developer_override", VoiceUsingDeveloperOverride },
                { "developer_override_environment", VoiceUsingDeveloperOverride ? "FLUXFORM_VOXTRIX_ROOT" : null },
                { "host", VoiceHostExe },
                { "python", VoicePython },
                { "worker", VoiceWorker },
                { "model_helper", VoiceModelHelper },
                { "core", VoiceCore },
                { "default_voice_model", VoiceBundledModel },
                { "default_voice_index", VoiceBundledIndex },
                { "addon_problem", VoiceAddonProblem() },
                { "runtime_problem", VoiceRuntimeProblem() }
            };
        }

        // Stop is fail-visible: a swallowed exception left the burst running
        // with no status, which reads as a successful stop.
        private void StopSyncClicks()
        {
            try
            {
                bool running;
                lock (voiceHostLock)
                {
                    running = voxtrix != null && voxtrix.IsRunning;
                    if (running) voxtrix.SyncClick(false);
                }
                SetStatus(running ? "Sync clicks stopped." : "Sync clicks are not running.", false);
            }
            catch (Exception error)
            {
                SetStatus("Could not stop sync clicks. They may still be running. " + error.Message, true);
            }
        }

        private void VoiceEnsureHost()
        {
            lock (voiceHostLock)
            {
                if (voxtrix != null && voxtrix.IsRunning) return;
                if (voxtrix != null) { voxtrix.Dispose(); }
                voxtrix = new VoxtrixHost();
                voxtrix.TelemetryReceived += VoiceTelemetryArrived;
                voxtrix.Start(VoiceHostExe);
                voxtrixHandshakeDone = false;
            }
        }

        // Enumerate endpoints through the native host. Runs off the UI thread;
        // the host process is lightweight (no model loads until configure).
        private async void VoiceQueryDevices()
        {
            if (voiceQueryingDevices) return;
            voiceQueryingDevices = true;
            SetStatus("Enumerating audio endpoints - this probes every device and takes a few seconds.", false);
            try
            {
                await Task.Run(delegate
                {
                    lock (voiceHostLock)
                    {
                        VoiceEnsureHost();
                        if (!voxtrixHandshakeDone)
                        {
                            voxtrix.Handshake();
                            voxtrixHandshakeDone = true;
                        }
                        VoxtrixHost.DeviceInfo[] ins, outs;
                        voxtrix.ListDevices(out ins, out outs);
                        voiceInputs = ins;
                        voiceOutputs = outs;
                        voiceDevicesQueried = true;
                    }
                });
                if (!IsDisposed) BeginInvoke((Action)(() =>
                {
                    if (destination == DestVoice) RefreshVoiceStudio();
                    SetStatus("Voice endpoints: " + voiceInputs.Length + " inputs, " + voiceOutputs.Length +
                        " outputs. Pick the microphone and the virtual cable your receiver hears.", false);
                }));
            }
            catch (Exception error)
            {
                if (!IsDisposed) BeginInvoke((Action)(() =>
                    SetStatus("Voice device enumeration failed. " + error.Message, true)));
            }
            finally { voiceQueryingDevices = false; }
        }

        private VoxtrixHost.DeviceInfo[] voiceInputs = new VoxtrixHost.DeviceInfo[0];
        private VoxtrixHost.DeviceInfo[] voiceOutputs = new VoxtrixHost.DeviceInfo[0];

        private void VoiceTelemetryArrived(VoxtrixHost.Telemetry telemetry)
        {
            voiceTelemetry = telemetry;
            if (IsDisposed) return;
            try
            {
                BeginInvoke((Action)VoiceRefreshTelemetry);
            }
            catch (InvalidOperationException) { }
        }

        private void VoiceRefreshTelemetry()
        {
            VoxtrixHost.Telemetry t = voiceTelemetry;
            if (t == null) return;
            if (voiceStateValue != null && !voiceStateValue.IsDisposed)
            {
                string state = t.Running
                    ? t.Mode + " engine running  •  " + t.EngineState
                    : t.EngineState == "Failed" || !string.IsNullOrEmpty(t.EngineError)
                        ? "ENGINE NOT RUNNING  •  " + t.EngineState
                        : "Voice engine idle.";
                if (!string.IsNullOrEmpty(t.EngineError)) state += "\n" + t.EngineError;
                voiceStateValue.Text = state;
            }
            if (voiceNeuralValue != null && !voiceNeuralValue.IsDisposed)
            {
                string loadDetail = t.NeuralLoadDetail ?? "";
                int detailPipe = loadDetail.IndexOf('|');
                if (detailPipe >= 0 && detailPipe + 1 < loadDetail.Length) loadDetail = loadDetail.Substring(detailPipe + 1).Trim();
                voiceNeuralValue.Text = !t.NeuralActive ? "Conversion inactive." :
                    t.NeuralState == "ready" ? "Converting  •  neural worker ready" :
                    t.NeuralState == "starting" ? (t.NeuralLoadStep > 0 ?
                        "Model loading, stage " + t.NeuralLoadStep + " of " + t.NeuralLoadSteps +
                            (loadDetail.Length > 0 ? " — " + loadDetail : "") + " — voice path silent (fail-closed)" :
                        "Model loading — voice path silent (fail-closed)") :
                    t.NeuralState == "failed" ? "CONVERSION FAILED — output silent (fail-closed)" :
                    t.NeuralState;
            }
            if (voicePerfValue != null && !voicePerfValue.IsDisposed)
            {
                string levels = "in " + t.InputRmsDb.ToString("0.0", CultureInfo.InvariantCulture) + " dBFS  •  out " +
                    t.OutputRmsDb.ToString("0.0", CultureInfo.InvariantCulture) + " dBFS";
                string latency = t.VoiceLatencyMs >= 0.0
                    ? "  •  est. voice latency ≈ " + t.VoiceLatencyMs.ToString("0", CultureInfo.InvariantCulture) + " ms"
                    : "";
                voicePerfValue.Text = (!t.NeuralActive ? "—" :
                    t.NeuralInferMs.ToString("0.0", CultureInfo.InvariantCulture) + " ms inference per block  •  " +
                    t.NeuralBlocks + " blocks converted") + "\n" + levels + latency;
            }
            if (voiceHealthValue != null && !voiceHealthValue.IsDisposed)
                voiceHealthValue.Text = t.NeuralUnderruns + " output underruns  •  " +
                    t.InputOverflows + " input overflows  •  " + t.WorkerRestarts + " worker restarts  •  fail-closed " +
                    (t.FailClosed ? "enforced" : "OFFLINE");
            if (voiceInputMeter != null && !voiceInputMeter.IsDisposed)
            {
                if (t.Running) voiceInputMeter.SetLevel(t.InputRmsDb); else voiceInputMeter.Idle();
            }
            if (voiceOutputMeter != null && !voiceOutputMeter.IsDisposed)
            {
                if (t.Running) voiceOutputMeter.SetLevel(t.OutputRmsDb); else voiceOutputMeter.Idle();
            }
            if (voiceWaveIn != null && !voiceWaveIn.IsDisposed)
            {
                if (t.Running) voiceWaveIn.Push((Math.Max(-60, t.InputRmsDb) + 60) / 60.0); else voiceWaveIn.Idle();
            }
            if (voiceWaveOut != null && !voiceWaveOut.IsDisposed)
            {
                if (t.Running) voiceWaveOut.Push((Math.Max(-60, t.OutputRmsDb) + 60) / 60.0); else voiceWaveOut.Idle();
            }
            if (voiceRouting != null && !voiceRouting.IsDisposed)
                voiceRouting.SetState(t.Running, !t.Running ? 0 : t.NeuralActive ? 3 : 1);
            if (voiceStartButton != null && !voiceStartButton.IsDisposed)
                voiceStartButton.Enabled = !t.Running;
            UpdateVoiceInteractivity(t.Running);
            if (voiceStopButton != null && !voiceStopButton.IsDisposed)
            {
                voiceStopButton.Enabled = t.Running;
                voiceStopButton.Kind = t.Running ? FluxButtonKind.Danger : FluxButtonKind.Ghost;
                voiceStopButton.Invalidate();
            }
            VoiceStudioTelemetry(t);
        }

        private static string VoiceBusyText(bool running)
        {
            return running
                ? "converting - tone, conditioning, sync and monitor adjust LIVE; model, devices and geometry are locked until stop"
                : "idle - every setting adjustable; meters stay at the floor until conversion starts";
        }

        private void UpdateVoiceInteractivity(bool running)
        {
            bool configureTime = !running;
            foreach (var c in voiceRestartControls)
            {
                if (c != null && !c.IsDisposed) c.Enabled = configureTime;
            }
            foreach (var c in voiceDeviceControls)
            {
                if (c != null && !c.IsDisposed) c.Enabled = configureTime && !voiceSynthetic;
            }
            if (voiceBusyHint != null && !voiceBusyHint.IsDisposed)
                voiceBusyHint.Text = VoiceBusyText(running);
        }

        private void VoiceEnsureTimer()
        {
            if (voiceTimer != null) return;
            voiceTimer = new System.Windows.Forms.Timer { Interval = 200 };
            voiceTimer.Tick += delegate
            {
                try
                {
                    // Never let a slow device query or restart freeze the UI timer;
                    // skipping one 200 ms telemetry poll is cheaper than blocking
                    // the shell.  When the lock is acquired, host access remains
                    // serialized with every command path.
                    if (System.Threading.Monitor.TryEnter(voiceHostLock))
                    {
                        try
                        {
                            if (voxtrix != null && voxtrix.IsRunning) voxtrix.RequestTelemetry();
                        }
                        finally { System.Threading.Monitor.Exit(voiceHostLock); }
                    }
                }
                catch (InvalidOperationException) { }
            };
            voiceTimer.Start();
        }

        private VoxtrixHost.VoiceParams VoiceCurrentParams()
        {
            return new VoxtrixHost.VoiceParams
            {
                Pitch = voicePitch,
                Formant = voiceFormant,
                IndexRate = voiceIndexRate,
                RmsMix = voiceRmsMix,
                Threshold = -60.0,
                F0Method = 0
            };
        }

        private string VoiceNativeProblem()
        {
            string addonProblem = VoiceAddonProblem();
            if (addonProblem != null) return addonProblem;
            if (!File.Exists(VoiceHostExe)) return "The VOXTRIX native host is incomplete or missing: " + VoiceHostExe + ". Reinstall the optional voice add-on.";
            return null;
        }

        private string VoiceNeuralProblem()
        {
            if (!File.Exists(VoicePython)) return "The isolated VOXTRIX Python runtime is missing or not portable: " + VoicePython + ". Acoustic presence can still run. Reinstall the optional voice add-on for conversion.";
            if (!File.Exists(VoiceWorker)) return "The VOXTRIX inference worker is missing: " + VoiceWorker + ". Acoustic presence can still run. Reinstall the optional voice add-on for conversion.";
            if (!File.Exists(Path.Combine(VoiceRoot, "worker", "model_security.py")))
                return "The VOXTRIX worker fileset is incomplete: model_security.py is missing. Acoustic presence can still run.";
            if (!Directory.Exists(VoiceCore)) return "The vendored RVC core is missing: " + VoiceCore + ". Acoustic presence can still run. Reinstall the optional voice add-on for conversion.";
            if (!File.Exists(Path.Combine(VoiceCore, "assets", "hubert_base", "pytorch_model.bin")))
                return "The VOXTRIX HuBERT/ContentVec extraction asset is missing. Acoustic presence can still run. Reinstall the optional voice add-on for conversion.";
            if (!File.Exists(Path.Combine(VoiceCore, "assets", "rmvpe", "rmvpe.pt")))
            {
                if (!File.Exists(Path.Combine(VoiceRoot, "worker", "model_assets.py")) || !File.Exists(VoiceModelHelper))
                    return "RMVPE pitch model missing; model helper unavailable.";
                return VoiceRmvpeMissingProblem;
            }
            return null;
        }

        private string VoiceRuntimeProblem()
        {
            string native = VoiceNativeProblem();
            if (native != null) return native;
            string neural = VoiceNeuralProblem();
            if (neural != null) return neural;
            return null;
        }

        private void VoiceLaunchModelHelper()
        {
            if (voiceModelHelperRunning)
            {
                SetStatus("The VOXTRIX model helper is already running.", false);
                return;
            }
            string helper = VoiceModelHelper;
            if (!File.Exists(helper))
            {
                SetStatus("GET-VOXTRIX-MODELS.cmd is missing. Reinstall the optional voice add-on.", true);
                return;
            }
            System.Diagnostics.Process process = null;
            try
            {
                process = System.Diagnostics.Process.Start(new System.Diagnostics.ProcessStartInfo {
                    FileName = "cmd.exe",
                    Arguments = "/c \"\"" + helper + "\"\"",
                    WorkingDirectory = Path.GetDirectoryName(helper),
                    UseShellExecute = true,
                    Verb = "runas"
                });
            }
            catch (System.ComponentModel.Win32Exception error)
            {
                SetStatus(error.NativeErrorCode == 1223 ?
                    "Administrator approval was cancelled; the RMVPE download did not start." :
                    "Could not open the VOXTRIX model helper. " + error.Message, true);
                return;
            }
            catch (Exception error)
            {
                SetStatus("Could not open the VOXTRIX model helper. " + error.Message, true);
                return;
            }
            voiceModelHelperRunning = true;
            if (voiceNextAction != null) voiceNextAction.Enabled = false;
            SetStatus("VOXTRIX model helper opened with administrator rights. It verifies the RMVPE bytes and SHA-256.", false);
            if (process == null)
            {
                voiceModelHelperRunning = false;
                if (voiceNextAction != null) voiceNextAction.Enabled = true;
                return;
            }
            System.Threading.Tasks.Task.Run(delegate {
                try { process.WaitForExit(); } catch (Exception) { }
                try { process.Dispose(); } catch (Exception) { }
                try
                {
                    BeginInvoke((Action)(() => {
                        voiceModelHelperRunning = false;
                        RefreshVoiceStudio();
                    }));
                }
                catch (Exception) { voiceModelHelperRunning = false; }
            });
        }

        private bool VoiceConversionRunning()
        {
            // The shell owns the only host control channel, so its start/stop
            // state is more immediate than asynchronous telemetry.  This avoids
            // treating a just-started or just-restarted conversion as idle while
            // the next telemetry row is still in flight.
            return voiceAudioStarted && voxtrix != null && voxtrix.IsRunning;
        }

        // Captures the complete shell-side voice configuration.  When
        // managedOnly is true, a model-less state is represented as null so a
        // voiceless wardrobe identity remains voice-unmanaged rather than
        // inventing an empty voice document.
        private IdentityVoice VoiceCaptureState(bool managedOnly)
        {
            if (managedOnly && string.IsNullOrEmpty(voiceModelPath)) return null;
            return new IdentityVoice {
                ModelReference = string.IsNullOrEmpty(voiceModelPath) ? null : IdentityStore.PortableReference(root, voiceModelPath),
                IndexReference = string.IsNullOrEmpty(voiceIndexPath) ? null : IdentityStore.PortableReference(root, voiceIndexPath),
                Pitch = voicePitch,
                Formant = voiceFormant,
                IndexRate = voiceIndexRate,
                RmsMix = voiceRmsMix,
                BlockMs = voiceBlockMs,
                CrossfadeMs = voiceCrossfadeMs,
                ExtraMs = voiceExtraMs,
                LatencyBlocks = voiceLatencyBlocks,
                NoiseSuppress = voiceNoiseSuppress,
                EchoCancel = voiceEchoCancel,
                OutputDelayMs = voiceOutputDelayMs
            };
        }

        private static bool VoicePathEqual(string left, string right)
        {
            return string.Equals((left ?? "").Replace("/", "\\"),
                (right ?? "").Replace("/", "\\"), StringComparison.OrdinalIgnoreCase);
        }

        private bool VoiceRestartStateMatches(IdentityVoice state, string model, string index)
        {
            return VoicePathEqual(voiceModelPath, model) && VoicePathEqual(voiceIndexPath, index) &&
                voiceBlockMs == state.BlockMs && voiceCrossfadeMs == state.CrossfadeMs &&
                voiceExtraMs == state.ExtraMs && voiceLatencyBlocks == state.LatencyBlocks;
        }

        // Restores voice configuration as part of identity application.  This
        // deliberately never starts an idle microphone path.  If conversion is
        // already running, live-safe fields retune in place; model/index or
        // conversion-geometry changes restart through the same fail-closed host
        // sequence used by the Voice workspace.
        private void VoiceApplyIdentityState(IdentityVoice state)
        {
            if (state == null) return;
            string model = IdentityStore.ResolveReference(root, state.ModelReference);
            string index = IdentityStore.ResolveReference(root, state.IndexReference);
            if (!string.IsNullOrEmpty(state.ModelReference) &&
                (string.IsNullOrEmpty(model) || !File.Exists(model)))
                throw new FileNotFoundException("The identity voice model is missing.", model ?? state.ModelReference);
            if (!string.IsNullOrEmpty(state.IndexReference) &&
                (string.IsNullOrEmpty(index) || !File.Exists(index)))
                throw new FileNotFoundException("The identity voice retrieval index is missing.", index ?? state.IndexReference);

            var targetParams = new VoxtrixHost.VoiceParams {
                Pitch = state.Pitch,
                Formant = state.Formant,
                IndexRate = state.IndexRate,
                RmsMix = state.RmsMix,
                Threshold = -60.0,
                F0Method = 0
            };
            bool restartMatches = VoiceRestartStateMatches(state, model, index);
            bool wasRunning = VoiceConversionRunning();
            bool restartRequired = wasRunning && !restartMatches;
            if (wasRunning)
            {
                lock (voiceHostLock)
                {
                    if (voxtrix != null && voxtrix.IsRunning)
                    {
                        if (restartRequired)
                        {
                            voxtrix.StopAudio();
                            if (!string.IsNullOrEmpty(model))
                            {
                                voxtrix.Configure(VoicePython, VoiceWorker, VoiceCore, model,
                                    index, targetParams, state.BlockMs, state.CrossfadeMs, state.ExtraMs, 1337,
                                    state.LatencyBlocks);
                                voxtrix.StartAudio(voiceSynthetic,
                                    string.IsNullOrEmpty(voiceInputDevice) ? null : voiceInputDevice,
                                    string.IsNullOrEmpty(voiceOutputDevice) ? null : voiceOutputDevice);
                                voiceAudioStarted = true;
                            }
                            else voiceAudioStarted = false;
                        }
                        else
                        {
                            voxtrix.SetVoice(targetParams);
                        }
                        if (!string.IsNullOrEmpty(model))
                            voxtrix.SetChain(state.NoiseSuppress, state.OutputDelayMs, state.EchoCancel);
                        if (!string.IsNullOrEmpty(model) && voiceMonitorEnabled && !voiceSynthetic)
                        {
                            try { voxtrix.SetMonitor(true, voiceMonitorDevice, voiceMonitorGainDb, voiceMonitorMuted); }
                            catch (InvalidOperationException) { }
                        }
                    }
                }
            }

            voiceModelPath = model;
            if (!string.IsNullOrEmpty(model)) RememberVoiceModel(model);
            voiceIndexPath = index;
            voicePitch = state.Pitch;
            voiceFormant = state.Formant;
            voiceIndexRate = state.IndexRate;
            voiceRmsMix = state.RmsMix;
            voiceBlockMs = state.BlockMs;
            voiceCrossfadeMs = state.CrossfadeMs;
            voiceExtraMs = state.ExtraMs;
            voiceLatencyBlocks = state.LatencyBlocks;
            voiceNoiseSuppress = state.NoiseSuppress;
            voiceEchoCancel = state.EchoCancel;
            voiceOutputDelayMs = state.OutputDelayMs;
            Remember();
            Title();
            RefreshContextChips();
        }

        private Dictionary<string, object> VoiceAcousticPatch(string key, object value)
        {
            return new Dictionary<string, object> { { key, value } };
        }

        private void VoiceEditAcoustic(Dictionary<string, object> patch, string preset)
        {
            if (patch == null || patch.Count == 0) return;
            try
            {
                Dictionary<string, object> response;
                lock (voiceHostLock)
                {
                    VoiceEnsureHost();
                    if (!voxtrixHandshakeDone)
                    {
                        voxtrix.Handshake();
                        voxtrixHandshakeDone = true;
                    }
                    response = voxtrix.SetAcoustic(patch);
                }
                VoiceRememberAcoustic(response, preset);
                string note = "Acoustic change applied.";
                if (response != null && response.ContainsKey("clamped") && response["clamped"] is System.Collections.ICollection &&
                    ((System.Collections.ICollection)response["clamped"]).Count > 0)
                    note = "Acoustic change applied. Some values were clamped to the supported range.";
                SetStatus(note, false);
            }
            catch (Exception error)
            {
                SetStatus("Acoustic change was not applied. " + error.Message, true);
                RefreshVoiceStudio();
            }
        }

        private void VoiceApplyNamedProfile(string id)
        {
            try
            {
                Dictionary<string, object> response;
                lock (voiceHostLock)
                {
                    VoiceEnsureHost();
                    if (!voxtrixHandshakeDone)
                    {
                        voxtrix.Handshake();
                        voxtrixHandshakeDone = true;
                    }
                    response = voxtrix.ApplyAcousticProfile(id);
                }
                VoiceRememberAcoustic(response, id);
                SetStatus("Acoustic profile applied — " + id + ". Device routing was left unchanged.", false);
                RefreshVoiceStudio();
            }
            catch (Exception error)
            {
                SetStatus("Acoustic profile was not applied. " + error.Message, true);
            }
        }

        private double VoiceChainNumber(string group, string field, double fallback)
        {
            Dictionary<string, object> doc = voiceAcousticChain;
            if (!string.IsNullOrEmpty(group))
            {
                object child;
                if (doc == null || !doc.TryGetValue(group, out child) || !(child is Dictionary<string, object>)) return fallback;
                doc = (Dictionary<string, object>)child;
            }
            object value;
            if (doc == null || !doc.TryGetValue(field, out value) || value == null || value is bool) return fallback;
            try { return Convert.ToDouble(value, CultureInfo.InvariantCulture); }
            catch (Exception) { return fallback; }
        }

        private string AcousticPresetFolder()
        {
            if (testRun) return Path.Combine(Path.GetTempPath(), "fluxform-resonance-presets");
            return Path.Combine(root, "settings", "acoustic-presets");
        }

        private static string SanitizePresetName(string name)
        {
            if (string.IsNullOrWhiteSpace(name)) return null;
            var cleaned = new StringBuilder();
            foreach (char c in name.Trim())
            {
                if (char.IsLetterOrDigit(c) || c == ' ' || c == '-' || c == '_') cleaned.Append(c);
            }
            string text = cleaned.ToString().Trim();
            if (text.Length == 0 || text.Length > 64) return null;
            return text;
        }

        private void VoiceSaveUserPreset()
        {
            if (voiceAcousticChain == null)
            {
                SetStatus("Edit presence once before saving a preset.", true);
                return;
            }
            string name = SanitizePresetName(voiceAcousticPreset);
            if (string.IsNullOrEmpty(name) || name.StartsWith("flux-", StringComparison.Ordinal) || name.IndexOf(' ') < 0 && name.Length < 3)
                name = "Custom " + DateTime.Now.ToString("HHmmss", CultureInfo.InvariantCulture);
            name = SanitizePresetName(name);
            var document = new Dictionary<string, object>(voiceAcousticChain, StringComparer.Ordinal);
            document["version"] = 2;
            document["name"] = name;
            document["description"] = "FLUXFORM user acoustic preset";
            document["factory"] = false;
            document["program_bypass"] = false;
            string folder = AcousticPresetFolder();
            Directory.CreateDirectory(folder);
            string path = Path.Combine(folder, name + ".json");
            string temp = path + "." + Guid.NewGuid().ToString("N") + ".tmp";
            File.WriteAllText(temp, new JavaScriptSerializer().Serialize(document));
            if (File.Exists(path)) File.Replace(temp, path, null);
            else File.Move(temp, path);
            voiceAcousticPreset = name;
            Remember();
            SetStatus("Saved acoustic preset " + name + " in settings/acoustic-presets. Routing was not included.", false);
        }

        private void VoiceImportUserPreset()
        {
            using (var dialog = new OpenFileDialog { Filter = "Acoustic preset (*.json)|*.json|All files (*.*)|*.*", Title = "Import a DEFREAL v2 or FLUXFORM acoustic preset" })
            {
                if (dialog.ShowDialog(this) != DialogResult.OK) return;
                Dictionary<string, object> preset;
                try { preset = new JavaScriptSerializer().Deserialize<Dictionary<string, object>>(File.ReadAllText(dialog.FileName)); }
                catch (Exception error) { SetStatus("That preset could not be read. " + error.Message, true); return; }
                if (preset == null) { SetStatus("That preset is not a JSON object.", true); return; }
                try
                {
                    Dictionary<string, object> preview;
                    lock (voiceHostLock)
                    {
                        VoiceEnsureHost();
                        if (!voxtrixHandshakeDone) { voxtrix.Handshake(); voxtrixHandshakeDone = true; }
                        preview = voxtrix.ValidateAcousticPreset(preset);
                    }
                    string unsupported = "All recognized fields can be applied. The source file was not modified.";
                    if (preview.ContainsKey("unsupported") && preview["unsupported"] != null)
                        unsupported = "Unsupported fields left behind: " + preview["unsupported"] + ". The source file was not modified.";
                    int choice = FluxDialog.Show(this, "Import acoustic preset",
                        "Import " + (preview.ContainsKey("name") ? Convert.ToString(preview["name"]) : "preset") + "?",
                        unsupported, FluxIcon.Info,
                        new FluxDialog.ActionSpec { Text = "Apply", Kind = FluxButtonKind.Primary, Default = true },
                        new FluxDialog.ActionSpec { Text = "Cancel", Kind = FluxButtonKind.Ghost, Cancel = true });
                    if (choice != 0) return;
                    Dictionary<string, object> applied;
                    lock (voiceHostLock) { applied = voxtrix.ApplyAcousticPreset(preset); }
                    VoiceRememberAcoustic(applied, preview.ContainsKey("name") ? Convert.ToString(preview["name"]) : "Custom");
                    SetStatus("Preset applied. Device routing was left unchanged.", false);
                    RefreshVoiceStudio();
                }
                catch (Exception error)
                {
                    SetStatus("Preset was not applied. " + error.Message, true);
                }
            }
        }

        private bool VoiceChainFlag(string group, string field, bool fallback)
        {
            Dictionary<string, object> doc = voiceAcousticChain;
            if (!string.IsNullOrEmpty(group))
            {
                object child;
                if (doc == null || !doc.TryGetValue(group, out child) || !(child is Dictionary<string, object>)) return fallback;
                doc = (Dictionary<string, object>)child;
            }
            object value;
            if (doc == null || !doc.TryGetValue(field, out value) || !(value is bool)) return fallback;
            return (bool)value;
        }

        private void VoiceRememberAcoustic(Dictionary<string, object> response, string preset)
        {
            if (response != null && response.ContainsKey("desired") && response["desired"] is Dictionary<string, object>)
                voiceAcousticChain = (Dictionary<string, object>)response["desired"];
            voiceAcousticAuthored = voiceAcousticChain != null;
            if (preset != null) voiceAcousticPreset = preset;
            if (response != null && response.ContainsKey("mode"))
            {
                string mode = Convert.ToString(response["mode"]);
                if (mode == "legacy" || mode == "acoustic" || mode == "conversion" || mode == "resonance")
                    voiceResonantMode = mode;
            }
            Remember();
        }

        private void VoicePushChain()
        {
            VoiceEnsureHost();
            if (!voxtrixHandshakeDone)
            {
                voxtrix.Handshake();
                voxtrixHandshakeDone = true;
            }
            if (voiceAcousticAuthored && voiceAcousticChain != null)
                VoiceRememberAcoustic(voxtrix.SetAcoustic(voiceAcousticChain), null);
            var session = new Dictionary<string, object> {
                { "resonant_mode", voiceResonantMode ?? "legacy" },
                { "noise_suppress", voiceNoiseSuppress },
                { "echo_cancel", voiceEchoCancel },
                { "output_delay_ms", voiceOutputDelayMs },
                { "output_mute", voiceOutputMute }
            };
            var sessionResponse = voxtrix.SetAcoustic(session);
            if (voiceAcousticAuthored) VoiceRememberAcoustic(sessionResponse, null);
            if (voiceCodecPreview)
                voxtrix.SetCodecPreview(true, 64, true);
        }

        private IdentityAcoustics VoiceCaptureAcoustics()
        {
            if (!voiceAcousticAuthored || voiceAcousticChain == null) return null;
            var snapshot = new IdentityAcoustics {
                Contract = 1,
                Mode = string.IsNullOrEmpty(voiceResonantMode) ? "legacy" : voiceResonantMode,
                Preset = string.IsNullOrEmpty(voiceAcousticPreset) ? null : voiceAcousticPreset,
                Chain = voiceAcousticChain
            }.Clone();
            snapshot.Chain["noise_suppress"] = voiceNoiseSuppress;
            snapshot.Chain["echo_cancel"] = voiceEchoCancel;
            snapshot.Chain["output_delay_ms"] = voiceOutputDelayMs;
            snapshot.Chain["output_mute"] = voiceOutputMute;
            snapshot.Chain["program_bypass"] = false;
            return snapshot;
        }

        private void VoiceApplyAcousticIdentity(IdentityAcoustics state)
        {
            if (state == null || state.Chain == null) return;
            string previousMode = voiceResonantMode;
            bool wasRunning = VoiceConversionRunning();
            voiceResonantMode = state.Mode ?? "legacy";
            voiceAcousticPreset = state.Preset ?? "";
            voiceAcousticChain = state.Clone().Chain;
            voiceAcousticAuthored = true;
            if (voiceAcousticChain.ContainsKey("noise_suppress") && voiceAcousticChain["noise_suppress"] is bool)
                voiceNoiseSuppress = (bool)voiceAcousticChain["noise_suppress"];
            if (voiceAcousticChain.ContainsKey("echo_cancel") && voiceAcousticChain["echo_cancel"] is bool)
                voiceEchoCancel = (bool)voiceAcousticChain["echo_cancel"];
            if (voiceAcousticChain.ContainsKey("output_delay_ms"))
                voiceOutputDelayMs = Convert.ToDouble(voiceAcousticChain["output_delay_ms"], CultureInfo.InvariantCulture);
            if (voiceAcousticChain.ContainsKey("output_mute") && voiceAcousticChain["output_mute"] is bool)
                voiceOutputMute = (bool)voiceAcousticChain["output_mute"];
            bool enteringAcoustic = voiceResonantMode == "acoustic" && previousMode != "acoustic";
            bool leavingAcoustic = previousMode == "acoustic" && voiceResonantMode != "acoustic";
            lock (voiceHostLock)
            {
                if (wasRunning && voxtrix != null && voxtrix.IsRunning)
                {
                    if (enteringAcoustic)
                    {
                        voxtrix.StopAudio();
                        voiceAudioStarted = false;
                        VoicePushChain();
                        voxtrix.StartAudio(voiceSynthetic, true,
                            string.IsNullOrEmpty(voiceInputDevice) ? null : voiceInputDevice,
                            string.IsNullOrEmpty(voiceOutputDevice) ? null : voiceOutputDevice);
                        voiceAudioStarted = true;
                    }
                    else if (leavingAcoustic)
                    {
                        voxtrix.StopAudio();
                        voiceAudioStarted = false;
                        VoicePushChain();
                    }
                    else VoicePushChain();
                }
            }
            Remember();
            Title();
            RefreshContextChips();
        }

        private void VoiceRestoreAcousticRollback(bool authored, IdentityAcoustics state)
        {
            if (!authored || state == null)
            {
                voiceAcousticAuthored = false;
                voiceAcousticChain = null;
                voiceAcousticPreset = "";
                voiceResonantMode = "legacy";
                voiceOutputMute = false;
                if (VoiceConversionRunning())
                {
                    try
                    {
                        lock (voiceHostLock)
                        {
                            if (voxtrix != null && voxtrix.IsRunning) voxtrix.ResetAcoustics();
                        }
                    }
                    catch (Exception) { }
                }
                Remember();
                return;
            }
            VoiceApplyAcousticIdentity(state);
        }

        private void VoiceStartAcoustic()
        {
            string native = VoiceNativeProblem();
            if (native != null)
            {
                SetStatus(native, true);
                return;
            }
            voiceResonantMode = "acoustic";
            try
            {
                lock (voiceHostLock)
                {
                    VoicePushChain();
                    voxtrix.StartAudio(voiceSynthetic, true,
                        string.IsNullOrEmpty(voiceInputDevice) ? null : voiceInputDevice,
                        string.IsNullOrEmpty(voiceOutputDevice) ? null : voiceOutputDevice);
                    voiceAudioStarted = true;
                }
                VoiceEnsureTimer();
                SetStatus(voiceSynthetic
                    ? "Acoustic presence is running on the synthetic source. No voice model is loaded."
                    : "Acoustic presence is starting. The microphone is processed without voice conversion.", false);
                VoiceRefreshTelemetry();
            }
            catch (Exception error)
            {
                voiceAudioStarted = false;
                SetStatus("Acoustic presence could not start. " + error.Message, true);
            }
        }

        private void VoiceStartConversion()
        {
            VoiceApplyBundledDefault();
            if (string.IsNullOrEmpty(voiceModelPath) || !File.Exists(voiceModelPath))
            {
                SetStatus("Choose a voice model (.pth) before starting conversion.", true);
                return;
            }
            string runtimeProblem = VoiceRuntimeProblem();
            if (runtimeProblem != null)
            {
                SetStatus("Voice runtime is incomplete. " + runtimeProblem, true);
                return;
            }
            try
            {
                lock (voiceHostLock)
                {
                    if (voiceResonantMode == "acoustic")
                        voiceResonantMode = voiceAcousticAuthored ? "resonance" : "legacy";
                    VoicePushChain();
                    voxtrix.Configure(VoicePython, VoiceWorker, VoiceCore, voiceModelPath,
                        voiceIndexPath, VoiceCurrentParams(), voiceBlockMs, voiceCrossfadeMs, voiceExtraMs, 1337,
                        voiceLatencyBlocks);
                    voxtrix.StartAudio(voiceSynthetic,
                        string.IsNullOrEmpty(voiceInputDevice) ? null : voiceInputDevice,
                        string.IsNullOrEmpty(voiceOutputDevice) ? null : voiceOutputDevice);
                    voiceAudioStarted = true;
                    voxtrix.SetChain(voiceNoiseSuppress, voiceOutputDelayMs, voiceEchoCancel);
                    if (voiceMonitorEnabled && !voiceSynthetic)
                    {
                        try { voxtrix.SetMonitor(true, voiceMonitorDevice, voiceMonitorGainDb, voiceMonitorMuted); }
                        catch (InvalidOperationException) { /* surfaced in telemetry/status on next refresh */ }
                    }
                }
                VoiceEnsureTimer();
                SetStatus(voiceSynthetic
                    ? "Voice conversion running on the synthetic validation source."
                    : "Voice conversion starting on the selected audio endpoints.", false);
                VoiceRefreshTelemetry();
            }
            catch (Exception error)
            {
                SetStatus("Voice conversion could not start. " + error.Message, true);
            }
        }

        private void VoiceStopConversion()
        {
            try
            {
                lock (voiceHostLock)
                {
                    if (voxtrix != null && voxtrix.IsRunning) voxtrix.StopAudio();
                    voiceAudioStarted = false;
                }
                SetStatus("Voice conversion stopped.", false);
            }
            catch (Exception error)
            {
                SetStatus("Voice stop failed. " + error.Message, true);
            }
            VoiceRefreshTelemetry();
        }

        private void VoiceApplyLive()
        {
            if (voiceUpdatingControls) return;
            Remember();
            Title();
            RefreshContextChips();
            try
            {
                lock (voiceHostLock)
                {
                    if (voxtrix == null || !voxtrix.IsRunning) return;
                    voxtrix.SetVoice(VoiceCurrentParams());
                    var session = new Dictionary<string, object> {
                        { "resonant_mode", voiceResonantMode ?? "legacy" },
                        { "noise_suppress", voiceNoiseSuppress },
                        { "echo_cancel", voiceEchoCancel },
                        { "output_delay_ms", voiceOutputDelayMs },
                        { "output_mute", voiceOutputMute }
                    };
                    var sessionResponse = voxtrix.SetAcoustic(session);
                    if (voiceAcousticAuthored) VoiceRememberAcoustic(sessionResponse, null);
                }
            }
            catch (Exception) { /* surfaced at next telemetry/state render */ }
        }

        private void VoiceApplyMonitor()
        {
            Remember();
            if (voiceTelemetry == null || voiceTelemetry.Mode != "realtime") return;
            try
            {
                lock (voiceHostLock)
                {
                    if (voxtrix == null || !voxtrix.IsRunning) return;
                    voxtrix.SetMonitor(voiceMonitorEnabled, voiceMonitorDevice, voiceMonitorGainDb, voiceMonitorMuted);
                }
            }
            catch (Exception) { /* host rejects monitor outside realtime; state retried at start */ }
        }

        // --voice-test <model-or-empty> <result-json>: headless validation of the
        // complete UX wiring chain — surface render, host protocol, conversion
        // lifecycle, voice-aware identity schema, live identity retune and
        // configure-time identity restart — against the synthetic realtime source.
        private async Task VoiceTest(string model, string resultPath)
        {
            var result = new Dictionary<string, object>();
            string tempIdentityRoot = Path.Combine(Path.GetTempPath(), "fluxform-voice-identity-" + Guid.NewGuid().ToString("N"));
            try
            {
                Navigate("Voice");
                result["surface_rendered"] = true;
                await Task.Delay(500);
                string runtimeProblem = VoiceRuntimeProblem();
                if (runtimeProblem != null) throw new FileNotFoundException(runtimeProblem);
                VoiceEnsureHost();
                voxtrix.Handshake();
                voxtrixHandshakeDone = true;
                result["handshake"] = true;
                result["runtime_resolution"] = VoiceRuntimeEvidence();
                string testModel = !string.IsNullOrEmpty(model) && File.Exists(model) ? model : null;
                string testIndex = null;
                if (testModel == null)
                {
                    VoiceApplyBundledDefault();
                    testModel = voiceModelPath;
                    testIndex = voiceIndexPath;
                    result["bundled_default_selected"] = VoicePathEqual(testModel, VoiceBundledModel);
                }
                if (!string.IsNullOrEmpty(testModel) && File.Exists(testModel))
                {
                    Directory.CreateDirectory(tempIdentityRoot);
                    voiceModelPath = testModel;
                    voiceIndexPath = testIndex;
                    voicePitch = 0.0;
                    voiceFormant = 0.0;
                    voiceIndexRate = 0.0;
                    voiceRmsMix = 0.5;
                    voiceBlockMs = 130.0;
                    voiceCrossfadeMs = 80.0;
                    voiceExtraMs = 2000.0;
                    voiceLatencyBlocks = 2;
                    voiceNoiseSuppress = false;
                    voiceEchoCancel = false;
                    voiceOutputDelayMs = 0.0;
                    voxtrix.Configure(VoicePython, VoiceWorker, VoiceCore, testModel,
                        testIndex, VoiceCurrentParams(), voiceBlockMs, voiceCrossfadeMs, voiceExtraMs, 1337, voiceLatencyBlocks);
                    voxtrix.StartAudio(true, null, null);
                    voiceAudioStarted = true;
                    VoiceEnsureTimer();
                    result["synthetic_started"] = true;

                    Func<int, Task<bool>> waitReady = async delegate(int seconds)
                    {
                        DateTime deadline = DateTime.UtcNow.AddSeconds(seconds);
                        while (DateTime.UtcNow < deadline)
                        {
                            await Task.Delay(1200);
                            try { voxtrix.RequestTelemetry(); } catch (InvalidOperationException) { }
                            if (voiceTelemetry != null && voiceTelemetry.NeuralState == "ready") return true;
                            if (voiceTelemetry != null && voiceTelemetry.NeuralState == "failed") return false;
                        }
                        return false;
                    };

                    // first load on a cold install tree legitimately takes
                    // several minutes (torch import, CUDA init, RMVPE load);
                    // the host now waits for real progress rather than killing
                    // slow workers, so the harness must be at least as patient.
                    bool ready = await waitReady(600);
                    result["neural_ready"] = ready;
                    await Task.Delay(3500);
                    try { voxtrix.RequestTelemetry(); } catch (InvalidOperationException) { }
                    await Task.Delay(700);
                    long initialBlocks = voiceTelemetry == null ? 0 : voiceTelemetry.NeuralBlocks;
                    result["converted_blocks"] = initialBlocks;
                    result["infer_ms"] = voiceTelemetry == null ? 0.0 : voiceTelemetry.NeuralInferMs;

                    // Voice-aware schema round trip, then a live-only persona
                    // retune through the real wardrobe application path.
                    var liveVoice = VoiceCaptureState(true);
                    liveVoice.Pitch = 5.0;
                    liveVoice.RmsMix = 0.65;
                    liveVoice.OutputDelayMs = 30.0;
                    var liveRecord = IdentityStore.Create("VOXTRIX live identity validation", Profiles.Neutral(), null, "Bare", liveVoice);
                    string livePath = IdentityStore.Save(tempIdentityRoot, liveRecord);
                    var liveLoaded = IdentityStore.Load(livePath, tempIdentityRoot);
                    result["identity_schema_round_trip"] = liveLoaded.Voice != null && liveLoaded.Voice.ConfigurationEquals(liveRecord.Voice);
                    ApplyIdentityRecord(liveLoaded, livePath, true);
                    result["live_identity_applied"] = voicePitch == 5.0 && voiceRmsMix == 0.65 && voiceOutputDelayMs == 30.0;
                    await Task.Delay(1600);
                    try { voxtrix.RequestTelemetry(); } catch (InvalidOperationException) { }
                    await Task.Delay(600);
                    long afterLive = voiceTelemetry == null ? 0 : voiceTelemetry.NeuralBlocks;
                    result["blocks_after_live_identity"] = afterLive;
                    result["conversion_survived_live_identity"] = afterLive > initialBlocks;

                    // Configure-time persona geometry restarts the already-running
                    // voice path through stop → configure → start.  Model reload is
                    // asynchronous and remains fail-closed until the worker is ready.
                    var restartVoice = VoiceCaptureState(true);
                    restartVoice.BlockMs = 60.0;
                    restartVoice.CrossfadeMs = 40.0;
                    restartVoice.ExtraMs = 250.0;
                    restartVoice.LatencyBlocks = 1;
                    var restartRecord = IdentityStore.Create("VOXTRIX restart identity validation", Profiles.Neutral(), null, "Bare", restartVoice);
                    string restartPath = IdentityStore.Save(tempIdentityRoot, restartRecord);
                    var restartLoaded = IdentityStore.Load(restartPath, tempIdentityRoot);
                    ApplyIdentityRecord(restartLoaded, restartPath, true);
                    result["restart_identity_applied"] = voiceBlockMs == 60.0 && voiceCrossfadeMs == 40.0 &&
                        voiceExtraMs == 250.0 && voiceLatencyBlocks == 1;
                    bool restartReady = await waitReady(300);
                    result["restart_neural_ready"] = restartReady;
                    try { voxtrix.RequestTelemetry(); } catch (InvalidOperationException) { }
                    await Task.Delay(500);
                    long restartFirst = voiceTelemetry == null ? 0 : voiceTelemetry.NeuralBlocks;
                    await Task.Delay(2200);
                    try { voxtrix.RequestTelemetry(); } catch (InvalidOperationException) { }
                    await Task.Delay(600);
                    long restartSecond = voiceTelemetry == null ? 0 : voiceTelemetry.NeuralBlocks;
                    result["restart_blocks_before"] = restartFirst;
                    result["restart_blocks_after"] = restartSecond;
                    result["conversion_survived_restart_identity"] = restartSecond > restartFirst;

                    voxtrix.StopAudio();
                    voiceAudioStarted = false;
                    result["stopped"] = true;

                    // Privacy contract: applying voice state to an idle shell restores
                    // configuration only; it must not reopen capture or restart audio.
                    var idleVoice = VoiceCaptureState(true);
                    idleVoice.Pitch = 2.0;
                    var idleRecord = IdentityStore.Create("VOXTRIX idle identity validation", Profiles.Neutral(), null, "Bare", idleVoice);
                    string idlePath = IdentityStore.Save(tempIdentityRoot, idleRecord);
                    var idleLoaded = IdentityStore.Load(idlePath, tempIdentityRoot);
                    ApplyIdentityRecord(idleLoaded, idlePath, true);
                    result["idle_identity_applied"] = voicePitch == 2.0;
                    result["idle_apply_did_not_start_audio"] = !VoiceConversionRunning();
                    bool passed = ready && initialBlocks >= 3 &&
                        Convert.ToBoolean(result["identity_schema_round_trip"]) &&
                        Convert.ToBoolean(result["live_identity_applied"]) &&
                        Convert.ToBoolean(result["conversion_survived_live_identity"]) &&
                        Convert.ToBoolean(result["restart_identity_applied"]) && restartReady &&
                        Convert.ToBoolean(result["conversion_survived_restart_identity"]) &&
                        Convert.ToBoolean(result["idle_identity_applied"]) &&
                        Convert.ToBoolean(result["idle_apply_did_not_start_audio"]);
                    result["status"] = passed ? "passed" : "failed";
                }
                else
                {
                    result["status"] = "passed";
                    result["note"] = "surface+protocol only; no model supplied";
                }
            }
            catch (Exception error)
            {
                result["status"] = "failed";
                result["error"] = error.GetType().Name + ": " + error.Message;
            }
            try { VoiceShutdown(); } catch (Exception) { }
            try { if (Directory.Exists(tempIdentityRoot)) Directory.Delete(tempIdentityRoot, true); } catch (Exception) { }
            try
            {
                Directory.CreateDirectory(Path.GetDirectoryName(resultPath));
                File.WriteAllText(resultPath, new JavaScriptSerializer().Serialize(result));
            }
            catch (Exception) { }
            Application.Exit();
        }

        // --resonance-test <result-json>: identity acoustics, native contract, and
        // in-process voice-surface evidence. Synthetic audio only. No microphone
        // is opened and no remote client is contacted.
        private async Task ResonanceTest(string resultPath)
        {
            var result = new Dictionary<string, object>();
            string tempRoot = Path.Combine(Path.GetTempPath(), "fluxform-resonance-" + Guid.NewGuid().ToString("N"));
            string shotDir = Path.Combine(Path.GetDirectoryName(resultPath), "resonance-shots");
            try
            {
                Environment.SetEnvironmentVariable("FLUXFORM_IDENTITY_STATE_ROOT", tempRoot);
                Directory.CreateDirectory(tempRoot);
                Directory.CreateDirectory(shotDir);
                var plain = IdentityStore.Create("Resonance Plain", Profiles.Neutral(), null, "Custom", null);
                string plainPath = IdentityStore.Save(root, plain);
                string plainText = File.ReadAllText(plainPath);
                var plainLoaded = IdentityStore.Load(plainPath, root);
                if (plainLoaded.Acoustics != null) throw new InvalidOperationException("A new identity without acoustics stored an acoustic snapshot.");
                if (!plainText.Contains("\"schema_version\": 1")) throw new InvalidOperationException("Visual identity schema changed.");
                result["legacy_identity_untouched"] = true;

                var chain = new Dictionary<string, object> {
                    { "realism", 0.42 },
                    { "master_amount", 0.8 },
                    { "bypass", false },
                    { "program_bypass", false },
                    { "ambience", new Dictionary<string, object> { { "enabled", false }, { "texture", "none" } } }
                };
                var acousticIdentity = IdentityStore.Create("Resonance Acoustic", Profiles.Neutral(), null, "Custom", null);
                acousticIdentity.Acoustics = new IdentityAcoustics { Contract = 1, Mode = "acoustic", Preset = "flux-conversation", Chain = chain };
                string acousticPath = IdentityStore.Save(root, acousticIdentity);
                string acousticText = File.ReadAllText(acousticPath);
                var acousticLoaded = IdentityStore.Load(acousticPath, root);
                if (acousticLoaded.Acoustics == null || acousticLoaded.Acoustics.Mode != "acoustic")
                    throw new InvalidOperationException("Acoustic identity did not round-trip.");
                if (!acousticText.Contains("\"schema_version\": 3")) throw new InvalidOperationException("Acoustic identity was not schema 3.");
                if (!acousticLoaded.Acoustics.Same(acousticIdentity.Acoustics)) throw new InvalidOperationException("Acoustic snapshot was not stable.");
                result["acoustic_identity_roundtrip"] = true;

                acousticIdentity.Acoustics.Chain["program_bypass"] = true;
                try
                {
                    IdentityStore.Save(root, acousticIdentity);
                    throw new InvalidOperationException("Identity save accepted a raw program bypass.");
                }
                catch (FormatException)
                {
                    result["raw_bypass_rejected_by_identity"] = true;
                }

                PlaceOnPrimary(1920, 1080);
                await Task.Delay(300);
                Navigate("Voice");
                await Task.Delay(400);
                RefreshVoiceStudio();
                result["main_shot"] = ResonanceShot(Path.Combine(shotDir, "voice-main.png"));
                if (!sheetOpen) ToggleSheet();
                voiceAdvancedOpen = true;
                RebuildVoiceTuning(VoiceNativeProblem() != null);
                voiceTuningScroll.ScrollTo(100000);
                await Task.Delay(200);
                result["advanced_shot"] = ResonanceShot(Path.Combine(shotDir, "voice-advanced.png"));
                BuildVoiceSetup("Simulated missing native host. This frame is a presentation check; the installed runtime was not removed.");
                voiceSetup.Visible = true;
                voicePresence.Visible = false;
                LayoutVoiceStudio();
                await Task.Delay(100);
                result["missing_runtime_shot"] = ResonanceShot(Path.Combine(shotDir, "voice-missing-runtime-simulated.png"));
                result["screenshot_method"] = "PrintWindow of the window placed on the primary display";
                RefreshVoiceStudio();

                if (!File.Exists(VoiceHostExe))
                {
                    result["live_audio"] = "blocked";
                    result["live_reason"] = "voxtrix-host.exe is not built in this tree";
                }
                else
                {
                    VoiceEnsureHost();
                    voxtrix.Handshake();
                    bool rejected = false;
                    try { voxtrix.SetAcoustic(new Dictionary<string, object> { { "program_bypass", true } }); }
                    catch (InvalidOperationException) { rejected = true; }
                    if (!rejected) throw new InvalidOperationException("Host accepted program_bypass.");
                    var clamped = voxtrix.SetAcoustic(new Dictionary<string, object> { { "realism", 4.0 } });
                    var desired = clamped["desired"] as Dictionary<string, object>;
                    if (desired == null || Math.Abs(Convert.ToDouble(desired["realism"]) - 1.0) > 0.0001)
                        throw new InvalidOperationException("Host did not clamp realism to 1.");
                    result["host_clamped_realism"] = true;
                    var profile = voxtrix.ApplyAcousticProfile("flux-conversation");
                    var profileDesired = profile["desired"] as Dictionary<string, object>;
                    var ambience = profileDesired == null ? null : profileDesired["ambience"] as Dictionary<string, object>;
                    if (ambience == null || !(ambience["enabled"] is bool) || (bool)ambience["enabled"])
                        throw new InvalidOperationException("Conversation profile enabled ambience.");
                    result["conversation_ambience_off"] = true;
                    voxtrix.StartAudio(true, true, null, null);
                    voiceAudioStarted = true;
                    await Task.Delay(1200);
                    voxtrix.RequestTelemetry();
                    await Task.Delay(400);
                    if (voiceTelemetry == null || voiceTelemetry.Mode != "synthetic" || voiceTelemetry.ResonantMode != "acoustic")
                        throw new InvalidOperationException("Acoustic synthetic session did not report acoustic mode.");
                    if (voiceTelemetry.NeuralActive) throw new InvalidOperationException("Acoustic-only started a neural worker.");
                    result["acoustic_only_synthetic"] = true;
                    result["input_rms_db"] = voiceTelemetry.InputRmsDb;
                    result["output_rms_db"] = voiceTelemetry.OutputRmsDb;
                    result["proc_avg_us"] = voiceTelemetry.ProcAvgUs;
                    voxtrix.SetAcoustic(new Dictionary<string, object> { { "output_mute", true } });
                    await Task.Delay(500);
                    voxtrix.RequestTelemetry();
                    await Task.Delay(300);
                    result["muted_output_rms_db"] = voiceTelemetry.OutputRmsDb;
                    if (voiceTelemetry.OutputRmsDb > -60)
                        throw new InvalidOperationException("Mute left audible output at " + voiceTelemetry.OutputRmsDb + " dB.");
                    voxtrix.StopAudio();
                    voiceAudioStarted = false;
                    result["live_audio"] = "synthetic-pass";
                    result["hardware_note"] = "No physical device, virtual cable, or remote client was opened.";
                }
                result["status"] = "passed";
            }
            catch (Exception error)
            {
                result["status"] = "failed";
                result["error"] = error.GetType().Name + ": " + error.Message;
            }
            try { VoiceShutdown(); } catch (Exception) { }
            try { if (Directory.Exists(tempRoot)) Directory.Delete(tempRoot, true); } catch (Exception) { }
            try
            {
                Directory.CreateDirectory(Path.GetDirectoryName(resultPath));
                File.WriteAllText(resultPath, new JavaScriptSerializer().Serialize(result));
            }
            catch (Exception) { }
            Application.Exit();
        }

        private string ResonanceShot(string path)
        {
            CaptureHandle(Handle, path);
            return path;
        }

        // Shutdown hook called from ClosePortal. Fail-closed: disposing the host
        // ends conversion; the shell never attempts its own audio fallback.
        private void VoiceShutdown()
        {
            try
            {
                if (voiceTimer != null) { voiceTimer.Stop(); voiceTimer.Dispose(); voiceTimer = null; }
                lock (voiceHostLock)
                {
                    if (voxtrix != null) { voxtrix.Dispose(); voxtrix = null; }
                    voiceAudioStarted = false;
                }
            }
            catch (Exception) { }
        }

        // Card variant whose body label is returned so telemetry can update it
        // in place (SurfaceCard captures immutable body text by design).
        private Label VoiceCard(string title, string initialBody, Color accent)
        {
            Color fill = Ui.Blend(Ui.Carbon, Ui.CarbonRaised, .42);
            var card = new Panel { Width = SurfaceWidth(), Height = 92, Margin = new Padding(0, 0, 0, 10),
                BackColor = Ui.Obsidian };
            var heading = new Label { Text = title, Font = Ui.Subhead, ForeColor = accent,
                AutoEllipsis = true, UseMnemonic = false, BackColor = fill };
            var text = new Label { Text = initialBody, Font = Ui.Small, ForeColor = Ui.Muted,
                UseMnemonic = false, BackColor = fill };
            bool arranging = false;
            Action arrange = () => {
                if (arranging) return;
                arranging = true;
                try
                {
                    int innerWidth = Math.Max(80, card.Width - 30);
                    heading.SetBounds(16, 11, innerWidth, 22);
                    int bodyHeight = WrappedTextHeight(text.Text, Ui.Small, innerWidth, 16);
                    text.SetBounds(16, 37, innerWidth, bodyHeight + 3);
                    card.Height = Math.Max(82, 37 + bodyHeight + 17);
                }
                finally { arranging = false; }
            };
            text.TextChanged += (s, e) => arrange();
            card.Resize += (s, e) => arrange();
            card.Paint += (s, e) => {
                using (var path = Ui.Rounded(new Rectangle(0, 0, card.Width - 1, card.Height - 1), 9)) {
                    Ui.FillPath(e.Graphics, path, fill);
                    var state = e.Graphics.Save();
                    e.Graphics.SetClip(path);
                    using (var brush = new SolidBrush(accent))
                        e.Graphics.FillRectangle(brush, 0, 0, 3, card.Height - 1);
                    e.Graphics.Restore(state);
                    Ui.StrokePath(e.Graphics, path, Ui.Structure, 1);
                }
            };
            card.Controls.Add(heading);
            card.Controls.Add(text);
            workspaceContent.Controls.Add(card);
            arrange();
            return text;
        }

        private Control VoiceRow(int height)
        {
            var row = new Panel { Width = SurfaceWidth(), Height = height, Margin = new Padding(0, 0, 0, 8),
                BackColor = Color.Transparent };
            workspaceContent.Controls.Add(row);
            return row;
        }

        // Bounded local A/B capture. The raw tap is a comparison-only copy of
        // the original microphone signal; the endpoint tap is the exact signal
        // sent onward. Neither capture changes routing or creates passthrough.
        private async void VoiceStartTap(string tap, string label)
        {
            if (voiceTapBusy)
            {
                SetStatus("A local A/B capture is already recording. Wait for it to finish or cancel it.", true);
                return;
            }
            if (!VoiceConversionRunning() || voiceSynthetic)
            {
                SetStatus("Start realtime voice conversion before recording a local A/B comparison. Synthetic mode has no device endpoint.", true);
                return;
            }
            string directory = Path.Combine(root, "recordings");
            string path = Path.Combine(directory, DateTime.UtcNow.ToString("yyyyMMdd-HHmmss") + "-" + tap + ".wav");
            voiceTapBusy = true;
            try
            {
                Directory.CreateDirectory(directory);
                if (voiceTapStatus != null)
                    voiceTapStatus.Text = label + " recording for five seconds -> " + path;
                SetStatus(label + " recording for five seconds.", false);
                await Task.Run(delegate
                {
                    lock (voiceHostLock)
                    {
                        VoiceEnsureHost();
                        voxtrix.StartTap(tap, path);
                    }
                });
                DateTime deadline = DateTime.UtcNow.AddSeconds(14);
                while (DateTime.UtcNow < deadline)
                {
                    await Task.Delay(500);
                    var status = await Task.Run(delegate {
                        lock (voiceHostLock)
                        {
                            if (voxtrix == null || !voxtrix.IsRunning)
                                return new VoxtrixHost.TapStatus { State = "failed", Detail = "Voice conversion stopped." };
                            return voxtrix.GetTapStatus();
                        }
                    });
                    if (status.State == "recording")
                    {
                        if (voiceTapStatus != null)
                            voiceTapStatus.Text = label + " recording: " + (status.Frames / 48000.0).ToString("0.0") + " / 5.0 s -> " + path;
                        continue;
                    }
                    if (status.State == "saved")
                    {
                        string saved = string.IsNullOrEmpty(status.Detail) ? path : status.Detail;
                        if (voiceTapStatus != null)
                            voiceTapStatus.Text = label + " saved: " + saved;
                        SetStatus(label + " saved locally. Original and converted WAVs can be compared without exposing the original to the transmission endpoint.", false);
                        return;
                    }
                    string detail = string.IsNullOrEmpty(status.Detail) ? status.State : status.Detail;
                    if (voiceTapStatus != null) voiceTapStatus.Text = label + " did not complete: " + detail;
                    SetStatus(label + " did not complete: " + detail, true);
                    return;
                }
                if (voiceTapStatus != null) voiceTapStatus.Text = label + " timed out while recording.";
                SetStatus(label + " timed out while recording.", true);
            }
            catch (Exception error)
            {
                if (voiceTapStatus != null) voiceTapStatus.Text = label + " unavailable: " + error.Message;
                SetStatus(label + " unavailable: " + error.Message, true);
            }
            finally
            {
                voiceTapBusy = false;
            }
        }

        private void VoiceCancelTap()
        {
            try
            {
                lock (voiceHostLock)
                {
                    VoiceEnsureHost();
                    voxtrix.CancelTap();
                }
                if (voiceTapStatus != null) voiceTapStatus.Text = "Local A/B capture cancelled.";
                SetStatus("Local A/B capture cancelled.", false);
            }
            catch (Exception error)
            {
                SetStatus("Could not cancel local A/B capture: " + error.Message, true);
            }
        }

        // Owner-drawn horizontal dBFS level meter. Fed exclusively by engine
        // telemetry (never synthesizes values): the displayed level rises
        // instantly to the measured value and falls with a fast meter-like
        // release; the peak marker holds and decays slowly. Scale -60..0 dB.
        private sealed class VoiceMeter : Control
        {
            private const double FloorDb = -60.0;
            private double targetDb = FloorDb, displayDb = FloorDb, peakDb = FloorDb;
            private readonly Color fill, hot, clip;

            public VoiceMeter(Color fill, Color hot, Color clip)
            {
                this.fill = fill; this.hot = hot; this.clip = clip;
                SetStyle(ControlStyles.UserPaint | ControlStyles.AllPaintingInWmPaint |
                    ControlStyles.OptimizedDoubleBuffer | ControlStyles.ResizeRedraw, true);
                BackColor = Ui.Carbon;
                Height = 14;
            }

            public void SetLevel(double db)
            {
                targetDb = double.IsNaN(db) || double.IsInfinity(db) ? FloorDb : Math.Max(FloorDb, Math.Min(0.0, db));
                // instant attack, fast release per update step; peak decays slower
                displayDb = targetDb > displayDb ? targetDb : Math.Max(targetDb, displayDb - 4.0);
                peakDb = targetDb >= peakDb ? targetDb : Math.Max(FloorDb, peakDb - 1.2);
                Invalidate();
            }

            public void Idle()
            {
                targetDb = FloorDb;
                displayDb = Math.Max(FloorDb, displayDb - 4.0);
                peakDb = Math.Max(FloorDb, peakDb - 1.2);
                Invalidate();
            }

            private int Xfor(double db, int width)
            {
                double frac = (Math.Max(FloorDb, Math.Min(0.0, db)) - FloorDb) / (0.0 - FloorDb);
                return (int)Math.Round(frac * Math.Max(1, width - 1));
            }

            protected override void OnPaint(PaintEventArgs e)
            {
                var g = e.Graphics;
                using (var brush = new SolidBrush(BackColor))
                    g.FillRectangle(brush, ClientRectangle);
                int w = Width, h = Height;
                int barTop = 3, barHeight = Math.Max(4, h - 6);
                // zone boundaries in pixels: -20 dB and -6 dB
                int x20 = Xfor(-20, w), x6 = Xfor(-6, w);
                int level = Xfor(displayDb, w);
                using (var zone = new SolidBrush(Ui.Blend(Ui.Carbon, fill, .18)))
                    g.FillRectangle(zone, 0, barTop, Math.Max(1, x20), barHeight);
                using (var zone = new SolidBrush(Ui.Blend(Ui.Carbon, hot, .16)))
                    g.FillRectangle(zone, x20, barTop, Math.Max(1, x6 - x20), barHeight);
                using (var zone = new SolidBrush(Ui.Blend(Ui.Carbon, clip, .16)))
                    g.FillRectangle(zone, x6, barTop, Math.Max(1, w - x6), barHeight);
                // measured fill, colored by where the level currently sits
                if (level > 0)
                {
                    Color c = displayDb > -6 ? clip : displayDb > -20 ? hot : fill;
                    using (var brush = new SolidBrush(c))
                        g.FillRectangle(brush, 0, barTop, level, barHeight);
                }
                // peak-hold tick
                int pk = Xfor(peakDb, w);
                if (peakDb > FloorDb + 0.5)
                {
                    using (var pen = new Pen(Ui.Spectral, 2))
                        g.DrawLine(pen, pk, barTop - 1, pk, barTop + barHeight + 1);
                }
            }
        }

        private void DrawVoiceSurface()
        {
            SurfaceHeading("Voice conversion",
                "VOXTRIX neural voice conversion. The conversion path is fail-closed: any failure produces silence, never raw microphone passthrough. Model files are user data and are security-preflighted inside the isolated worker.");

            // --- VOXTRIX RESONANCE hero: the audio-first instrument zone ---
            // Waveform, meterbridge, transport and routing claim the top of
            // the surface; configuration follows beneath.  Every instrument
            // is telemetry-driven — silence and flatlines are honest states.
            bool heroRunning = voiceTelemetry != null && voiceTelemetry.Running;
            var hero = new MaterialPanel { Material = MaterialKind.ScarGlass, MaterialSeed = 7,
                Fractures = true, FractureIllumination = true, AngularCut = 14,
                Width = SurfaceWidth(), Height = 252, Margin = new Padding(0, 0, 0, 14) };
            hero.Paint += (s, e) => {
                DisplayText.Draw(e.Graphics, "VOXTRIX RESONANCE", Ui.Section,
                    new Rectangle(18, 12, Math.Max(80, hero.Width - 36), 22), Ui.Gold, 4, false);
                using (var pen = new Pen(Ui.GoldDim, 1))
                    e.Graphics.DrawLine(pen, 18, 36, Math.Min(hero.Width - 20, 214), 36);
            };
            Func<string, int, Label> heroTag = delegate(string text, int top)
            {
                var tag = new Label { Text = text, Font = Ui.MonoSmall, ForeColor = Ui.Faint,
                    BackColor = Ui.ScarGlass, Left = 18, Top = top + 14, Width = 34, Height = 16, UseMnemonic = false };
                hero.Controls.Add(tag);
                return tag;
            };
            voiceWaveIn = new SignalWaveform(220) { BackColor = Ui.Ink };
            voiceWaveOut = new SignalWaveform(220) { BackColor = Ui.Ink };
            voiceInputMeter = new LevelMeter(Ui.Cyan, Ui.Gold, Ui.Error) { BackColor = Ui.Ink };
            voiceOutputMeter = new LevelMeter(Ui.Rupture, Ui.Gold, Ui.Error) { BackColor = Ui.Ink };
            heroTag("IN", 44);
            heroTag("OUT", 102);
            hero.Controls.Add(voiceWaveIn);
            hero.Controls.Add(voiceWaveOut);
            hero.Controls.Add(voiceInputMeter);
            hero.Controls.Add(voiceOutputMeter);
            hints.SetToolTip(voiceWaveIn, "Captured input signal history — measured RMS energy per engine block. Flatline means the engine hears nothing.");
            hints.SetToolTip(voiceWaveOut, "Converted output signal history — the voice the receiver hears. Gold crests mark near-clip peaks.");
            voiceStartButton = new FluxButton { Text = "Start conversion", Kind = FluxButtonKind.Primary,
                Width = 158, Height = 34, Enabled = !heroRunning };
            voiceStopButton = new FluxButton { Text = "Stop", Kind = heroRunning ? FluxButtonKind.Danger : FluxButtonKind.Ghost,
                Width = 96, Height = 34, Enabled = heroRunning };
            voiceStartButton.Click += delegate { VoiceStartConversion(); Navigate("Voice"); };
            voiceStopButton.Click += delegate { VoiceStopConversion(); Navigate("Voice"); };
            hero.Controls.Add(voiceStartButton);
            hero.Controls.Add(voiceStopButton);
            voiceBusyHint = new Label { Font = Ui.Small, ForeColor = Ui.Faint, UseMnemonic = false,
                BackColor = Ui.ScarGlass, Text = VoiceBusyText(heroRunning), AutoEllipsis = true };
            hero.Controls.Add(voiceBusyHint);
            voiceRouting = new RoutingPath { BackColor = Ui.ScarGlass };
            voiceRouting.SetNodes("MICROPHONE", "VOXTRIX", "OUTPUT");
            hints.SetToolTip(voiceRouting, "Signal chain illumination follows the live engine state: capture, conversion, render. A dark chain is an idle chain.");
            hero.Controls.Add(voiceRouting);
            Action arrangeHero = () => {
                int w = hero.Width;
                int span = Math.Max(140, w - 78);
                voiceWaveIn.SetBounds(58, 44, span, 36);
                voiceInputMeter.SetBounds(58, 82, span, 12);
                voiceWaveOut.SetBounds(58, 102, span, 36);
                voiceOutputMeter.SetBounds(58, 140, span, 12);
                voiceStartButton.SetBounds(18, 164, 158, 34);
                voiceStopButton.SetBounds(184, 164, 96, 34);
                voiceBusyHint.SetBounds(292, 164, Math.Max(40, w - 310), 34);
                voiceRouting.SetBounds(14, 206, Math.Max(120, w - 28), 38);
            };
            hero.Resize += (s, e) => arrangeHero();
            arrangeHero();
            workspaceContent.Controls.Add(hero);

            string addonState = VoiceRuntimeProblem();
            VoiceCard("VOXTRIX ADD-ON", addonState ??
                "Optional voice runtime detected. Host, isolated Python, worker and inference assets resolve inside " + VoiceRoot +
                (VoiceUsingDeveloperOverride ? " through the explicit FLUXFORM_VOXTRIX_ROOT development override." : "."),
                addonState == null ? Ui.Cyan : Ui.Warning);
            voiceStartButton.Enabled = voiceStartButton.Enabled && addonState == null;

            string resonanceChecklist =
                (addonState == null ? "[x] Optional voice runtime detected\n" : "[ ] Install or repair the optional VOXTRIX add-on\n") +
                (!string.IsNullOrEmpty(voiceModelPath) && File.Exists(voiceModelPath) ? "[x] RVC voice model selected\n" : "[ ] Use the bundled starter voice or choose an authorized .pth model\n") +
                (voiceDevicesQueried ? "[x] Audio endpoints discovered\n" : "[ ] Discover devices, then select your microphone\n") +
                (!string.IsNullOrEmpty(voiceOutputDevice) ? "[x] Transmission output selected\n" : "[ ] Select the virtual cable input as FLUXFORM voice output\n") +
                "In Discord choose the matching virtual cable output as the microphone. Enable Hear myself on headphones to verify conversion locally, then use LOCAL A/B RECORDING to compare original and converted WAVs before joining a call.";
            VoiceCard("FIRST RESONANCE", resonanceChecklist, Ui.Gold);

            // --- runtime state cards (updated in place by telemetry) ---
            voiceStateValue = VoiceCard("ENGINE STATE", "Voice engine idle.", Ui.Cyan);
            voiceNeuralValue = VoiceCard("CONVERSION", "Conversion inactive.", Ui.Muted);
            voicePerfValue = VoiceCard("PERFORMANCE", "—", Ui.Gold);
            voiceHealthValue = VoiceCard("HEALTH", "—", Ui.Rupture);

            // --- model selection ---
            var modelHeading = new Label { Text = "VOICE MODEL", Font = Ui.SmallStrong, ForeColor = Ui.Muted,
                Width = SurfaceWidth(), Height = 20, Margin = new Padding(0, 2, 0, 4), UseMnemonic = false };
            workspaceContent.Controls.Add(modelHeading);
            voiceRestartControls.Clear();
            voiceDeviceControls.Clear();
            var modelRow = VoiceRow(34);
            var modelBox = new TextBox { Left = 0, Top = 4, Width = modelRow.Width - 240,
                Font = Ui.Body, BackColor = Ui.Carbon, ForeColor = Ui.Spectral, BorderStyle = BorderStyle.FixedSingle,
                Text = voiceModelPath ?? "" };
            modelBox.Anchor = AnchorStyles.Left | AnchorStyles.Right | AnchorStyles.Top;
            var browse = new FluxButton { Text = "Model…", Kind = FluxButtonKind.Secondary,
                Left = modelRow.Width - 230, Top = 2, Width = 96, Height = 28 };
            var browseIndex = new FluxButton { Text = "Index…", Kind = FluxButtonKind.Ghost,
                Left = modelRow.Width - 130, Top = 2, Width = 96, Height = 28 };
            var clearIndex = new FluxButton { Text = "×", Kind = FluxButtonKind.Ghost,
                Left = modelRow.Width - 32, Top = 2, Width = 30, Height = 28,
                Enabled = !string.IsNullOrEmpty(voiceIndexPath) };
            browse.Click += delegate
            {
                using (var dialog = new OpenFileDialog {
                    Filter = "RVC voice model (*.pth)|*.pth|All files (*.*)|*.*",
                    Title = "Choose a voice model" })
                {
                    if (dialog.ShowDialog(this) == DialogResult.OK)
                    {
                        voiceModelPath = dialog.FileName;
                        modelBox.Text = voiceModelPath;
                        Remember(); Title(); RefreshContextChips();
                    }
                }
            };
            browseIndex.Click += delegate
            {
                using (var dialog = new OpenFileDialog {
                    Filter = "Retrieval index (*.index)|*.index|All files (*.*)|*.*",
                    Title = "Choose a retrieval index (optional)" })
                {
                    if (dialog.ShowDialog(this) == DialogResult.OK)
                    {
                        voiceIndexPath = dialog.FileName;
                        Remember(); Title(); RefreshContextChips();
                        clearIndex.Enabled = true;
                        hints.SetToolTip(browseIndex, "Retrieval index: " + voiceIndexPath + "  -  use × to clear it.");
                        SetStatus("Retrieval index selected. Restart conversion to apply.", false);
                    }
                }
            };
            modelBox.TextChanged += delegate { voiceModelPath = modelBox.Text; Remember(); Title(); RefreshContextChips(); };
            clearIndex.Click += delegate
            {
                voiceIndexPath = null;
                Remember(); Title(); RefreshContextChips();
                clearIndex.Enabled = false;
                hints.SetToolTip(browseIndex, "Optional retrieval index for timbre detail. Leave empty for the fastest path. No index set.");
                SetStatus("Retrieval index cleared - retrieval is off. Restart conversion to apply.", false);
            };
            modelRow.Controls.Add(modelBox);
            modelRow.Controls.Add(browse);
            modelRow.Controls.Add(browseIndex);
            modelRow.Controls.Add(clearIndex);
            voiceRestartControls.Add(modelBox);
            voiceRestartControls.Add(browse);
            voiceRestartControls.Add(browseIndex);
            voiceRestartControls.Add(clearIndex);
            hints.SetToolTip(modelBox, "Path to the selected RVC v2 voice model (.pth). The bundled deffy starter voice is used when nothing is configured; user-supplied models remain local data.");
            hints.SetToolTip(browseIndex, string.IsNullOrEmpty(voiceIndexPath)
                ? "Optional retrieval index for timbre detail. Leave empty for the fastest path. No index set."
                : "Retrieval index: " + voiceIndexPath + "  -  use × to clear it.");
            hints.SetToolTip(clearIndex, "Clear the retrieval index (voices without an index file need this).");

            // --- devices: capture + render endpoint selection ---
            var deviceHeading = new Label { Text = voiceSynthetic
                    ? "DEVICES  -  IGNORED while the synthetic source is on (toggle at the bottom)"
                    : "DEVICES", Font = Ui.SmallStrong,
                ForeColor = voiceSynthetic ? Ui.Warning : Ui.Muted,
                Width = SurfaceWidth(), Height = 20, Margin = new Padding(0, 4, 0, 4), UseMnemonic = false };
            workspaceContent.Controls.Add(deviceHeading);

            Func<VoxtrixHost.DeviceInfo[], string, FluxDropdown> makeDeviceBox = delegate(VoxtrixHost.DeviceInfo[] list, string selectedId)
            {
                var box = new FluxDropdown { Width = 400, AccessibleName = "Voice audio endpoint" };
                var defaultItem = new VoxtrixHost.DeviceInfo { Id = "", Name = "System default" };
                box.Items.Add(defaultItem);
                box.SelectedItem = defaultItem;
                foreach (var d in list)
                {
                    box.Items.Add(d);
                    if (!string.IsNullOrEmpty(selectedId) && d.Id == selectedId) box.SelectedItem = d;
                }
                return box;
            };

            var inputRow = VoiceRow(34);
            var inputLabel = new Label { Text = "Microphone / input", Left = 0, Top = 7, Width = 150, Height = 20,
                Font = Ui.Small, ForeColor = Ui.Muted, UseMnemonic = false };
            var inputBox = makeDeviceBox(voiceInputs, voiceInputDevice);
            inputBox.Left = 154; inputBox.Top = 2;
            inputBox.AccessibleName = "Voice input device";
            inputBox.Enabled = !voiceSynthetic;
            inputBox.SelectionChangeCommitted += delegate
            {
                var d = inputBox.SelectedItem as VoxtrixHost.DeviceInfo;
                voiceInputDevice = d == null ? null : (d.Id.Length == 0 ? null : d.Id);
                Remember();
            };
            voiceDeviceControls.Add(inputBox);
            var refreshDevices = new FluxButton { Text = voiceDevicesQueried ? "Refresh devices" : "Discover devices",
                Kind = FluxButtonKind.Secondary, Left = 562, Top = 2, Width = 132, Height = 28 };
            refreshDevices.Click += delegate { VoiceQueryDevices(); };
            inputRow.Controls.Add(inputLabel);
            inputRow.Controls.Add(inputBox);
            inputRow.Controls.Add(refreshDevices);
            hints.SetToolTip(inputBox, "Capture endpoint for realtime conversion. Virtual-cable inputs also appear here.");


            var outputRow = VoiceRow(34);
            var outputLabel = new Label { Text = "Voice output", Left = 0, Top = 7, Width = 150, Height = 20,
                Font = Ui.Small, ForeColor = Ui.Muted, UseMnemonic = false };
            var outputBox = makeDeviceBox(voiceOutputs, voiceOutputDevice);
            outputBox.Left = 154; outputBox.Top = 2;
            outputBox.AccessibleName = "Voice output device";
            outputBox.Enabled = !voiceSynthetic;
            outputBox.SelectionChangeCommitted += delegate
            {
                var d = outputBox.SelectedItem as VoxtrixHost.DeviceInfo;
                voiceOutputDevice = d == null ? null : (d.Id.Length == 0 ? null : d.Id);
                Remember();
            };
            voiceDeviceControls.Add(outputBox);
            outputRow.Controls.Add(outputLabel);
            outputRow.Controls.Add(outputBox);
            hints.SetToolTip(outputBox,
                "Where the converted voice is rendered. Choose your virtual cable (e.g. VB-CABLE Input) to transmit into Discord/OBS.");

            if (!voiceDevicesQueried && !voiceQueryingDevices) VoiceQueryDevices();

            // --- input conditioning: noise suppression + monitor ---
            var condHeading = new Label { Text = "INPUT CONDITIONING", Font = Ui.SmallStrong, ForeColor = Ui.Muted,
                Width = SurfaceWidth(), Height = 20, Margin = new Padding(0, 4, 0, 4), UseMnemonic = false };
            workspaceContent.Controls.Add(condHeading);

            var nsRow = VoiceRow(28);
            var nsBox = new CheckBox { Left = 0, Top = 3, Width = nsRow.Width - 8, Height = 22,
                Text = "Noise suppression (neural, RNNoise - cleans the microphone signal before conversion)",
                Font = Ui.Small, ForeColor = Ui.Spectral, Checked = voiceNoiseSuppress, UseMnemonic = false };
            nsBox.CheckedChanged += delegate
            {
                voiceNoiseSuppress = nsBox.Checked;
                VoiceApplyLive();
            };
            nsRow.Controls.Add(nsBox);
            hints.SetToolTip(nsBox,
                "Recurrent-network suppression of stationary noise (fans, hum, room noise) applied at 48 kHz before the voice model hears it. Live-toggleable; improves conversion quality in noisy rooms.");

            var aecRow = VoiceRow(28);
            var aecBox = new CheckBox { Left = 0, Top = 3, Width = aecRow.Width - 8, Height = 22,
                Text = "Echo cancellation (stops speaker playback of your converted voice feeding back into the mic)",
                Font = Ui.Small, ForeColor = Ui.Spectral, Checked = voiceEchoCancel, UseMnemonic = false };
            aecBox.CheckedChanged += delegate
            {
                voiceEchoCancel = aecBox.Checked;
                VoiceApplyLive();
            };
            aecRow.Controls.Add(aecBox);
            hints.SetToolTip(aecBox,
                "Adaptive (NLMS) echo canceller: uses the actual converted output as reference and subtracts its echo from the microphone before conversion. Only needed when output or monitor audio plays through speakers near the mic - with headphones or pure virtual-cable routing there is no echo to cancel. Large sync delays beyond ~170 ms reduce effectiveness. Live-toggleable; realtime mode only.");

            var monRow = VoiceRow(34);
            var monBox = new CheckBox { Left = 0, Top = 6, Width = 240, Height = 22,
                Text = "Hear myself (monitor converted voice)",
                Font = Ui.Small, ForeColor = Ui.Spectral, Checked = voiceMonitorEnabled,
                Enabled = !voiceSynthetic, UseMnemonic = false };
            monBox.CheckedChanged += delegate
            {
                voiceMonitorEnabled = monBox.Checked;
                VoiceApplyMonitor();
            };
            var monDevBox = makeDeviceBox(voiceOutputs, voiceMonitorDevice);
            monDevBox.Left = 248; monDevBox.Top = 2; monDevBox.Width = 300;
            monDevBox.AccessibleName = "Monitor output device";
            monDevBox.SelectionChangeCommitted += delegate
            {
                var d = monDevBox.SelectedItem as VoxtrixHost.DeviceInfo;
                voiceMonitorDevice = d == null ? null : (d.Id.Length == 0 ? null : d.Id);
                VoiceApplyMonitor();
            };
            voiceDeviceControls.Add(monDevBox);
            monRow.Controls.Add(monBox);
            monRow.Controls.Add(monDevBox);
            hints.SetToolTip(monBox,
                voiceSynthetic
                    ? "Unavailable with the synthetic source: synthetic mode renders nothing to any device. Turn the synthetic source off (bottom of this page) to monitor."
                    : "Sidetone monitoring: hear your own converted voice on a second output. Headphones strongly recommended - speakers feed back into the microphone. Realtime mode only.");
            hints.SetToolTip(monDevBox, "Monitor render endpoint - independent of the main voice output.");

            voiceUpdatingControls = true;
            var monGain = new PrecisionControl("voice_monitor_gain", "Monitor level (dB)",
                -40, 0, voiceMonitorGainDb, -12, 0,
                "Monitor branch gain. Live-adjustable. Keep low enough to avoid feedback.") {
                Width = Math.Max(240, SurfaceWidth() - 12) };
            monGain.ValueCommitted += delegate(string key, double number)
            {
                voiceMonitorGainDb = number;
                VoiceApplyMonitor();
            };
            workspaceContent.Controls.Add(monGain);
            voiceUpdatingControls = false;

            // --- local original/converted comparison capture ---
            var abHeading = new Label { Text = "LOCAL A/B RECORDING", Font = Ui.SmallStrong, ForeColor = Ui.Muted,
                Width = SurfaceWidth(), Height = 20, Margin = new Padding(0, 4, 0, 4), UseMnemonic = false };
            workspaceContent.Controls.Add(abHeading);
            var abRow = VoiceRow(34);
            var rawTap = new FluxButton { Text = "Capture 5s original", Kind = FluxButtonKind.Secondary,
                Left = 0, Top = 2, Width = 170, Height = 28, Enabled = !voiceSynthetic };
            var endpointTap = new FluxButton { Text = "Capture 5s converted", Kind = FluxButtonKind.Secondary,
                Left = 178, Top = 2, Width = 178, Height = 28, Enabled = !voiceSynthetic };
            var cancelTap = new FluxButton { Text = "Cancel", Kind = FluxButtonKind.Ghost,
                Left = 364, Top = 2, Width = 78, Height = 28, Enabled = !voiceSynthetic };
            rawTap.Click += delegate { VoiceStartTap("raw", "Original comparison capture"); };
            endpointTap.Click += delegate { VoiceStartTap("endpoint", "Converted endpoint capture"); };
            cancelTap.Click += delegate { VoiceCancelTap(); };
            abRow.Controls.Add(rawTap);
            abRow.Controls.Add(endpointTap);
            abRow.Controls.Add(cancelTap);
            hints.SetToolTip(rawTap,
                "Records five seconds of the original microphone signal to a local WAV for comparison only. This branch is isolated and is never transmitted.");
            hints.SetToolTip(endpointTap,
                "Records five seconds of the exact converted transmission endpoint to a local WAV. Compare it with the original capture before joining a call.");
            var abStatusRow = VoiceRow(34);
            voiceTapStatus = new Label { Left = 0, Top = 6, Width = abStatusRow.Width - 8, Height = 24,
                Font = Ui.Small, ForeColor = Ui.Muted, UseMnemonic = false, AutoEllipsis = true,
                Text = voiceSynthetic
                    ? "Local A/B capture requires realtime mode. Turn the synthetic source off to record device audio."
                    : "No local A/B capture yet. WAV files are saved under the portable recordings folder." };
            abStatusRow.Controls.Add(voiceTapStatus);

            // --- quality: configure-time conversion geometry ---
            var qualityHeading = new Label { Text = "QUALITY / LATENCY GEOMETRY", Font = Ui.SmallStrong, ForeColor = Ui.Muted,
                Width = SurfaceWidth(), Height = 20, Margin = new Padding(0, 4, 0, 4), UseMnemonic = false };
            workspaceContent.Controls.Add(qualityHeading);

            var presetRow = VoiceRow(34);
            Func<string, int, double, double, double, int, FluxButton> MakePreset = delegate(string label, int left, double blk, double cf, double extra, int latency)
            {
                var b = new FluxButton { Text = label, Kind = FluxButtonKind.Secondary,
                    Left = left, Top = 2, Width = 132, Height = 28 };
                b.Click += delegate
                {
                    voiceBlockMs = blk; voiceCrossfadeMs = cf; voiceExtraMs = extra; voiceLatencyBlocks = latency;
                    Remember(); Title(); RefreshContextChips();
                    Navigate("Voice");
                    SetStatus("Quality preset '" + label + "' applied - takes effect when conversion (re)starts.", false);
                };
                return b;
            };
            var presetLow = MakePreset("Low latency", 0, 60, 40, 250, 1);
            var presetBalanced = MakePreset("Balanced", 140, 130, 80, 1000, 2);
            var presetHigh = MakePreset("High quality", 280, 170, 100, 2750, 2);
            presetRow.Controls.Add(presetLow);
            presetRow.Controls.Add(presetBalanced);
            presetRow.Controls.Add(presetHigh);
            voiceRestartControls.Add(presetLow);
            voiceRestartControls.Add(presetBalanced);
            voiceRestartControls.Add(presetHigh);
            var qualityNote = new Label { Left = 424, Top = 7, Width = presetRow.Width - 424, Height = 20,
                Text = "applies on (re)start", Font = Ui.Small, ForeColor = Ui.Muted, UseMnemonic = false };
            presetRow.Controls.Add(qualityNote);

            voiceUpdatingControls = true;
            var blockControl = new PrecisionControl("voice_block_ms", "Chunk (block, ms)",
                40, 250, voiceBlockMs, 130, 0,
                "Conversion block length - the main latency driver. Requested value; the engine quantizes to 10 ms frames. Smaller = lower latency, more CPU, thinner quality.") {
                Width = Math.Max(240, SurfaceWidth() - 12) };
            blockControl.ValueCommitted += delegate(string key, double number) { voiceBlockMs = number; Remember(); Title(); RefreshContextChips(); };
            voiceRestartControls.Add(blockControl);
            workspaceContent.Controls.Add(blockControl);

            var crossControl = new PrecisionControl("voice_crossfade_ms", "Crossfade (ms)",
                20, 120, voiceCrossfadeMs, 80, 0,
                "SOLA crossfade length smoothing block boundaries. Longer = smoother joins, slightly more latency smearing.") {
                Width = Math.Max(240, SurfaceWidth() - 12) };
            crossControl.ValueCommitted += delegate(string key, double number) { voiceCrossfadeMs = number; Remember(); Title(); RefreshContextChips(); };
            voiceRestartControls.Add(crossControl);
            workspaceContent.Controls.Add(crossControl);

            var extraControl = new PrecisionControl("voice_extra_ms", "Extra context (ms)",
                250, 4000, voiceExtraMs, 2000, 0,
                "How much past audio the model sees per block - the quality driver. Larger = better timbre, much more GPU per block.") {
                Width = Math.Max(240, SurfaceWidth() - 12) };
            extraControl.ValueCommitted += delegate(string key, double number) { voiceExtraMs = number; Remember(); Title(); RefreshContextChips(); };
            voiceRestartControls.Add(extraControl);
            workspaceContent.Controls.Add(extraControl);

            var latencyControl = new PrecisionControl("voice_latency_blocks", "Output prebuffer (blocks)",
                1, 4, voiceLatencyBlocks, 2, 0,
                "Silence prebuffer covering inference+scheduling time. 2 mirrors the proven bridge behavior; 1 trades protection for latency.") {
                Width = Math.Max(240, SurfaceWidth() - 12) };
            latencyControl.ValueCommitted += delegate(string key, double number) { voiceLatencyBlocks = (int)Math.Round(number); Remember(); Title(); RefreshContextChips(); };
            voiceRestartControls.Add(latencyControl);
            workspaceContent.Controls.Add(latencyControl);
            voiceUpdatingControls = false;

            // --- sync: voice/video alignment ---
            var syncHeading = new Label { Text = "VOICE / VIDEO SYNC  -  live", Font = Ui.SmallStrong, ForeColor = Ui.Muted,
                Width = SurfaceWidth(), Height = 20, Margin = new Padding(0, 4, 0, 4), UseMnemonic = false };
            workspaceContent.Controls.Add(syncHeading);

            voiceUpdatingControls = true;
            var delayControl = new PrecisionControl("voice_output_delay_ms", "Voice delay (ms)",
                0, 2000, voiceOutputDelayMs, 0, 0,
                "Extra delay added to the converted voice output so it aligns with the transformed video. Live-adjustable, click-free. Applies to the main output only - monitoring stays immediate.") {
                Width = Math.Max(240, SurfaceWidth() - 12) };
            delayControl.ValueCommitted += delegate(string key, double number)
            {
                voiceOutputDelayMs = number;
                VoiceApplyLive();
            };
            workspaceContent.Controls.Add(delayControl);

            var videoDelayControl = new PrecisionControl("video_delay_ms", "Video delay (ms)",
                0, 5000, CleanOutputHost.VideoDelayMs, 0, 0,
                "Delays the transformed VIDEO on the clean output so it aligns with the converted voice. Use this when the voice path is the fast one; use voice delay when video is faster. Live-adjustable. Holds real frames in memory - cost scales with delay. Preview stays immediate; only the clean output is delayed.") {
                Width = Math.Max(240, SurfaceWidth() - 12) };
            videoDelayControl.ValueCommitted += delegate(string key, double number)
            {
                CleanOutputHost.VideoDelayMs = (int)Math.Round(number);
                Remember();
            };
            workspaceContent.Controls.Add(videoDelayControl);
            voiceUpdatingControls = false;

            var syncRow = VoiceRow(34);
            var clickButton = new FluxButton { Text = "Sync-test clicks", Kind = FluxButtonKind.Secondary,
                Left = 0, Top = 2, Width = 150, Height = 28 };
            clickButton.Click += delegate
            {
                try
                {
                    lock (voiceHostLock)
                    {
                        VoiceEnsureHost();
                        voxtrix.SyncClick(true);
                    }
                    SetStatus("Sync clicks running - one burst per second through the voice output. Stop clicks when done.", false);
                }
                catch (Exception error) { SetStatus("Sync clicks unavailable. " + error.Message, true); }
            };
            var clickStop = new FluxButton { Text = "Stop clicks", Kind = FluxButtonKind.Ghost,
                Left = 158, Top = 2, Width = 100, Height = 28 };
            clickStop.Click += delegate { StopSyncClicks(); };
            var syncHint = new Label { Left = 268, Top = 7, Width = syncRow.Width - 268, Height = 20,
                Text = "clicks pass through the delay slider - realtime mode only",
                Font = Ui.Small, ForeColor = Ui.Muted, UseMnemonic = false };
            syncRow.Controls.Add(clickButton);
            syncRow.Controls.Add(clickStop);
            syncRow.Controls.Add(syncHint);

            SurfaceCard("HOW TO ALIGN",
                "Best method - the clap test: start conversion and your video, open what the receiver sees (Discord preview or OBS), and clap once on camera. The visual clap and the voice clap arrive offset by exactly your pipeline skew. Raise the voice delay until they coincide.\r\n\r\nAssisted method: enable sync-test clicks - a sharp burst every second through the voice path (shifted by the delay slider). Compare against the video rhythm at the receiver and adjust. The measured conversion-path latency estimate in PERFORMANCE is the lower bound before any video-side delay.",
                Ui.Cyan);

            // --- voice parameters (live retune) ---
            var paramHeading = new Label { Text = "VOICE", Font = Ui.SmallStrong, ForeColor = Ui.Muted,
                Width = SurfaceWidth(), Height = 20, Margin = new Padding(0, 4, 0, 4), UseMnemonic = false };
            workspaceContent.Controls.Add(paramHeading);

            voiceUpdatingControls = true;
            var pitchControl = new PrecisionControl("voice_pitch", "Pitch (semitones)",
                -24, 24, voicePitch, 0, 1,
                "Pitch shift in semitones. Applies live at the next conversion block without a restart.") {
                Width = Math.Max(240, SurfaceWidth() - 12) };
            pitchControl.ValueCommitted += delegate(string key, double number)
            {
                voicePitch = number;
                VoiceApplyLive();
            };
            workspaceContent.Controls.Add(pitchControl);

            var formantControl = new PrecisionControl("voice_formant", "Formant shift",
                -4, 4, voiceFormant, 0, 1,
                "Formant (timbre scaling) shift. Applies live at the next conversion block without a restart.") {
                Width = Math.Max(240, SurfaceWidth() - 12) };
            formantControl.ValueCommitted += delegate(string key, double number)
            {
                voiceFormant = number;
                VoiceApplyLive();
            };
            workspaceContent.Controls.Add(formantControl);

            var indexControl = new PrecisionControl("voice_index_rate", "Retrieval influence",
                0, 1, voiceIndexRate, 0, 2,
                "Timbre retrieval blending — requires an index file. 0 disables retrieval for the fastest path.") {
                Width = Math.Max(240, SurfaceWidth() - 12) };
            indexControl.ValueCommitted += delegate(string key, double number)
            {
                voiceIndexRate = number;
                VoiceApplyLive();
            };
            workspaceContent.Controls.Add(indexControl);

            var rmsControl = new PrecisionControl("voice_rms_mix", "Original loudness preservation",
                0, 1, voiceRmsMix, 0.5, 2,
                "RMS envelope blending. 0 follows the converted voice exactly; higher values preserve more of the input loudness dynamics. Applies live at the next conversion block.") {
                Width = Math.Max(240, SurfaceWidth() - 12) };
            rmsControl.ValueCommitted += delegate(string key, double number)
            {
                voiceRmsMix = number;
                VoiceApplyLive();
            };
            workspaceContent.Controls.Add(rmsControl);
            voiceUpdatingControls = false;

            // --- source + transport controls ---
            var sourceRow = VoiceRow(30);
            var syntheticBox = new CheckBox { Left = 0, Top = 4, Width = sourceRow.Width - 8, Height = 22,
                Text = "SYNTHETIC validation source — generated tone, ignores the devices above, renders nothing you can hear",
                Font = Ui.Small, ForeColor = voiceSynthetic ? Ui.Warning : Ui.Gold, Checked = voiceSynthetic, UseMnemonic = false };
            syntheticBox.CheckedChanged += delegate { voiceSynthetic = syntheticBox.Checked; Remember(); Navigate("Voice"); };
            sourceRow.Controls.Add(syntheticBox);
            hints.SetToolTip(syntheticBox,
                "Diagnostic mode: a generated voice-like tone (with deliberate gaps) feeds the conversion chain in memory. It validates the engine end-to-end without hardware, but no microphone is captured and no sound reaches speakers, headphones or cables. Leave OFF for real use.");

            UpdateVoiceInteractivity(heroRunning);

            SurfaceCard("ROUTING",
                "For transmission into Discord/OBS: install a virtual audio cable (e.g. VB-CABLE), choose it as the voice output above, then select the cable's microphone end in the receiver. Realtime device capture is validated on user hardware - the development sandbox cannot exercise capture endpoints, so verify with the synthetic source first and confirm levels in PERFORMANCE when going live.",
                Ui.Cyan);
            VoiceRefreshTelemetry();
        }
    }
}
