using System;
using System.Collections.Generic;
using System.Drawing;
using System.Globalization;
using System.IO;
using System.Linq;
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
        // Ambient passthrough is session-only state by deliberate design:
        // it narrows the fail-closed voice guarantee to the classifier's
        // accuracy, so it is never written into identity documents — an
        // identity apply can never silently weaken voice protection on a
        // machine. Mirrors the OutputPolicy precedent (also session-only).
        private bool voiceAmbientPassthrough;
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
        // Program output level in percent, applied at the engine fan-out like
        // output_mute — it keeps working in every resonant mode, including the
        // conversion bypass where the acoustic chain's own output gain is not
        // evaluated.
        private double voiceOutputVolume = 90.0;
        private bool voiceCodecPreview;
        private string voiceAcousticPreset = "";
        private Dictionary<string, object> voiceAcousticChain;
        private bool voiceDevicesQueried, voiceQueryingDevices;
        private bool voiceAudioStarted;
        private bool voiceSyncClicksActive;
        // Audit-watcher baselines. The watcher records TRANSITIONS of the
        // session states that decide what sound leaves the machine; first
        // observation only primes the baseline so restoring a preference at
        // startup is not logged as an operator action.
        private bool voiceAuditPrimed;
        private bool auditAmbient, auditMute, auditMonitor, auditMonitorMute, auditCodec, auditGateOpen;
        private long auditRestarts = -1;
        private string auditNeuralState = "";
        private bool voicePrewarmEnabled = true;
        private bool voicePrewarmRequested;
        private string voicePrewarmLastSkip;
        private bool voicePrepBusy;
        private DateTime voicePrepStarted;
        private VoxtrixHost.Telemetry voiceTelemetry;
        private System.Windows.Forms.Timer voiceTimer;
        private int voiceStripRefreshTicks;
        private Label voiceStateValue, voiceNeuralValue, voicePerfValue, voiceHealthValue;
        private bool voiceUpdatingControls;
        private readonly System.Collections.Generic.List<Control> voiceRestartControls = new System.Collections.Generic.List<Control>();
        private readonly System.Collections.Generic.List<Control> voiceDeviceControls = new System.Collections.Generic.List<Control>();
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
            public string IndexChoice; // null = automatic, empty = explicitly off, otherwise absolute path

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

        private bool voiceIdentityPair;

        private static bool ValidVoiceIndex(string path)
        {
            if (string.IsNullOrEmpty(path) || !File.Exists(path)) return false;
            try
            {
                var f = new FileInfo(path);
                return f.Extension.Equals(".index", StringComparison.OrdinalIgnoreCase) && f.Length > 0 && f.Length <= 1073741824L;
            }
            catch (IOException) { return false; }
            catch (UnauthorizedAccessException) { return false; }
        }

        private static string ResolveVoiceIndex(VoiceModelEntry entry)
        {
            if (entry == null) return null;
            var path = entry.IndexChoice ?? Path.ChangeExtension(entry.ModelPath, ".index");
            return ValidVoiceIndex(path) ? path : null;
        }

        private string VoiceIndexDescription(VoiceModelEntry entry)
        {
            if (entry == null) return "Choose a model first";
            if (entry.IndexChoice == "") return "Off";
            var path = ResolveVoiceIndex(entry);
            if (entry.IndexChoice == null) return "Automatic - " + (path == null ? "no match" : Path.GetFileName(path));
            return (path == null ? "Missing or invalid - " : "Assigned - ") + Path.GetFileName(entry.IndexChoice);
        }

        // Keep the old strict MRU schema readable by earlier builds. The companion
        // map is saved in the same atomic XML transaction and evicted with its row.
        private string VoiceIndexMap()
        {
            var pairs = new List<string>();
            foreach (var e in voiceModelHistory)
                if (e.IndexChoice != null) pairs.Add(VoiceModelJsonEscape(PortablePath(e.ModelPath)) + ":" + VoiceModelJsonEscape(PortablePath(e.IndexChoice)));
            return "{" + string.Join(",", pairs) + "}";
        }

        private void RestoreVoiceIndexes(Dictionary<string,string> values)
        {
            string raw;
            int current = VoiceModelIndex(voiceModelPath);
            voiceIdentityPair = values.TryGetValue("voice_identity_pair", out raw) && raw == "true";
            if (values.TryGetValue("voice_indexes", out raw))
            {
                var pairs = Profiles.ReadStrictJson(raw, "voice_indexes") as Dictionary<string,object>;
                if (pairs == null || pairs.Count > VoiceModelHistoryLimit) throw new FormatException("Invalid voice index map.");
                foreach (var pair in pairs)
                {
                    string reference = pair.Value as string;
                    if (reference == null || reference.Length > 32767 || VoiceReferenceTraverses(reference) || VoiceReferenceTraverses(pair.Key))
                        throw new FormatException("Invalid retrieval index reference.");
                    int i = VoiceModelIndex(LoadPath(pair.Key));
                    if (i >= 0) voiceModelHistory[i].IndexChoice = LoadPath(reference) ?? "";
                }
            }
            else if (current >= 0 && values.ContainsKey("voice_index"))
                voiceModelHistory[current].IndexChoice = voiceIndexPath ?? "";
            if (current < 0) voiceIndexPath = null;
            else if (!voiceIdentityPair) voiceIndexPath = ResolveVoiceIndex(voiceModelHistory[current]);
        }

        private void SelectVoicePair(string model)
        {
            var entry = RememberVoiceModel(model);
            var resolved = ResolveVoiceIndex(entry);
            voiceIndexPath = resolved;
            voiceModelPath = entry == null ? null : entry.ModelPath;
            voiceIdentityPair = false;
            voicePrewarmRequested = false;
        }

        private void EditVoiceIndex(VoiceModelEntry entry, string choice)
        {
            if (entry == null) return;
            if (choice == "choose")
            {
                using (var dialog = new FluxPathDialog(FluxPathDialog.Purpose.Open) { Filter = "Retrieval index (*.index)|*.index", Title = "Choose retrieval index" })
                {
                    if (dialog.ShowDialog(this) != DialogResult.OK) return;
                    choice = Path.GetFullPath(dialog.FileName);
                    if (!ValidVoiceIndex(choice)) { SetStatus("Choose a readable, non-empty .index file up to 1 GB.", true); return; }
                }
            }
            bool current = VoicePathEqual(entry.ModelPath, voiceModelPath);
            string prior = entry.IndexChoice, priorIndex = voiceIndexPath;
            bool priorOverride = voiceIdentityPair;
            entry.IndexChoice = choice;
            if (current) { voiceIndexPath = ResolveVoiceIndex(entry); voiceIdentityPair = false; voicePrewarmRequested = false; }
            if (!SaveVoicePreferences())
            {
                entry.IndexChoice = prior; voiceIndexPath = priorIndex; voiceIdentityPair = priorOverride;
                return;
            }
            Title();
            if (current && voiceTuningContent != null && !voiceTuningContent.IsDisposed) RebuildVoiceTuning(false);
            SetStatus("Retrieval index: " + VoiceIndexDescription(entry) +
                (current && VoiceConversionRunning() ? ". Restart conversion to use this change." : ""), false);
        }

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

            string oldChoice = entry.IndexChoice, oldModel = voiceModelPath;
            var oldRows = voiceModelHistory.ToArray();
            var oldIndex = ResolveVoiceIndex(entry);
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
                

                if (entry.IndexChoice == null) entry.IndexChoice = oldIndex ?? "";
                entry.ModelPath = target;
                if (VoicePathEqual(voiceModelPath, source)) voiceModelPath = target;
                RememberVoiceModel(target);
                if (!SaveVoicePreferences()) throw new IOException("Unable to save the renamed model.");
                
            }
            catch (Exception error)
            {
                entry.ModelPath = source; entry.IndexChoice = oldChoice; voiceModelPath = oldModel;
                voiceModelHistory.Clear(); voiceModelHistory.AddRange(oldRows);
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
            foreach (var pending in metadataUpdates) UpdateActiveIdentityMetadata(pending.Key, pending.Value);
            VoiceAudit.Log("model_file_renamed", "from", Path.GetFileNameWithoutExtension(source),
                "to", stem, "identities_migrated", rewritten.Count);
            Title(); RefreshContextChips();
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
        private string VoiceBundledModel { get { return VoiceFirstExisting(VoiceRoot, Path.Combine("voices", "deffy", "deffy.pth"), Path.Combine("bundled", "deffy", "deffy.pth")); } }
        private string VoiceBundledIndex { get { return VoiceFirstExisting(VoiceRoot, Path.Combine("voices", "deffy", "deffy.index"), Path.Combine("bundled", "deffy", "deffy.index")); } }

        // The designated starter voice is payload content, not user state.  It is
        // only a fallback for an unconfigured installation; a saved user model
        // always wins, and selecting another model replaces it normally.
        private void VoiceApplyBundledDefault()
        {
            if (!string.IsNullOrEmpty(voiceModelPath)) return;
            string model = VoiceBundledModel;
            if (!File.Exists(model)) return;
            SelectVoicePair(model);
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
                return "The Voice folder is present but addon.json is missing. Install the complete matching add-on archive rather than copying individual files.";
            var addon = VoiceAddonDocument();
            if (addon == null || addon.ContainsKey("malformed"))
                return "Voice addon.json is missing or malformed. Reinstall the optional voice add-on.";
            object kind, layout, compatible;
            if (!addon.TryGetValue("kind", out kind) || !string.Equals(Convert.ToString(kind), "fluxform-voxtrix-addon", StringComparison.Ordinal))
                return "Voice addon.json does not identify a FLUXFORM voice add-on. Reinstall the optional voice add-on.";
            if (!addon.TryGetValue("layout", out layout) || !string.Equals(Convert.ToString(layout), "voxtrix-portable-v1", StringComparison.Ordinal))
                return "This voice add-on uses an unsupported layout. Install the add-on built for FLUXFORM " + Version + ".";
            // MODULATRIX changes servicing only. Allow the exact predecessor descriptor,
            // never a version range or arbitrary add-on claiming the same protocol.
            // The 2.0.1->2.0.2 delta touches no voice-protocol surface (chronotrix
            // render pipeline and host UI only), so the pinned 2.0.0 descriptor
            // remains honest for 2.0.2; a genuine protocol change must retire this pin.
            bool declared = addon.TryGetValue("compatible_portal_version", out compatible);
            bool prior = false;
            // 2.1.5 retains the 2.1.0 voice protocol. Admit the exact developer-staged
            // 2.0.2 descriptor in addition to the shipped 2.0.0 payload.
            if (Version == "2.1.5" && declared && Convert.ToString(compatible) == "2.0.2")
            {
                try { prior = MatchesPin(Path.Combine(VoiceRoot,"addon.json"),
                    "BA18AC02D0206B3E42BC8185452537253E322A1EF9F651A39E6559CA53BBB2D5"); }
                catch (IOException) { }
                catch (UnauthorizedAccessException) { }
            }
            if ((Version == "2.0.1" || Version == "2.0.2" || Version == "2.1.5") && declared && Convert.ToString(compatible) == "2.0.0")
            {
                try { prior = MatchesPin(Path.Combine(VoiceRoot,"addon.json"),
                    "0D01FB91C8E2EA12B500F57F4C0C259EAAF642179506DFF604F2B2DA415598A5"); }
                catch (IOException) { }
                catch (UnauthorizedAccessException) { }
            }
            if (!prior && (!declared || !string.Equals(Convert.ToString(compatible), Version, StringComparison.OrdinalIgnoreCase)))
                return "This voice add-on is incompatible with FLUXFORM " + Version + ". Install the add-on released for the same application version.";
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
                SetVoiceSyncClicksActive(false);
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
                if (voxtrix != null) { voxtrix.Dispose(); voiceSyncClicksActive = false; }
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

        // In-process sync starting point: the video delay that matches the
        // measured voice path (conversion latency + the operator's voice
        // delay).  Starting point only — OBS, Discord and receiver encode
        // latency are outside anything this process can measure, so the sync
        // clicks remain the final authority.  Isolated as pure arithmetic for
        // the authoring-test proof.
        private static int VoiceSuggestedVideoDelayMs(double latencyMs, double outputDelayMs)
        {
            return Math.Max(0, Math.Min(5000, (int)Math.Round(latencyMs + outputDelayMs)));
        }

        private void VoiceSuggestVideoDelay()
        {
            VoxtrixHost.Telemetry t = voiceTelemetry;
            if (t == null || !t.NeuralActive || t.VoiceLatencyMs < 0.0)
            {
                SetStatus("Voice latency is not measured yet. Start voice conversion and wait for the first converted blocks.", false);
                return;
            }
            int suggested = VoiceSuggestedVideoDelayMs(t.VoiceLatencyMs, voiceOutputDelayMs);
            CleanOutputHost.VideoDelayMs = suggested;
            Remember();
            SetStatus("In-process starting point applied — video delay " + suggested.ToString(CultureInfo.InvariantCulture) +
                " ms ≈ voice latency " + t.VoiceLatencyMs.ToString("0", CultureInfo.InvariantCulture) +
                " ms + voice delay " + voiceOutputDelayMs.ToString("0", CultureInfo.InvariantCulture) +
                " ms. Receiver encode latency (OBS, Discord) is outside this measurement — confirm with sync-test clicks.", false);
        }

        // Records transitions of the protection-relevant session states plus
        // the facts only telemetry can prove (the ambient gate physically
        // opening, worker restarts, conversion readiness/failure). Runs on
        // the UI thread from the marshalled telemetry callback, so the field
        // reads here are the same ones the surface paints — the audit trail
        // can never claim a state the operator was not shown.
        private void VoiceAuditObserve(VoxtrixHost.Telemetry t)
        {
            if (!voiceAuditPrimed)
            {
                voiceAuditPrimed = true;
                auditAmbient = voiceAmbientPassthrough;
                auditMute = voiceOutputMute;
                auditMonitor = voiceMonitorEnabled;
                auditMonitorMute = voiceMonitorMuted;
                auditCodec = voiceCodecPreview;
                auditGateOpen = t.AmbientOpen;
                auditRestarts = t.WorkerRestarts;
                auditNeuralState = t.NeuralState;
                if (voiceAmbientPassthrough) VoiceAudit.Log("ambient_armed", "restored", true);
                return;
            }
            if (voiceAmbientPassthrough != auditAmbient)
            {
                auditAmbient = voiceAmbientPassthrough;
                VoiceAudit.Log(auditAmbient ? "ambient_armed" : "ambient_disarmed");
            }
            if (voiceOutputMute != auditMute)
            {
                auditMute = voiceOutputMute;
                VoiceAudit.Log(auditMute ? "output_mute_on" : "output_mute_off");
            }
            if (voiceMonitorEnabled != auditMonitor)
            {
                auditMonitor = voiceMonitorEnabled;
                VoiceAudit.Log(auditMonitor ? "monitor_on" : "monitor_off");
            }
            if (voiceMonitorMuted != auditMonitorMute)
            {
                auditMonitorMute = voiceMonitorMuted;
                VoiceAudit.Log(auditMonitorMute ? "monitor_mute_on" : "monitor_mute_off");
            }
            if (voiceCodecPreview != auditCodec)
            {
                auditCodec = voiceCodecPreview;
                VoiceAudit.Log(auditCodec ? "codec_preview_on" : "codec_preview_off");
            }
            if (t.AmbientOpen != auditGateOpen)
            {
                auditGateOpen = t.AmbientOpen;
                // This is the single most important line in the log: exactly
                // when raw, unconverted room sound began or stopped being on
                // the wire, as measured by the host — not as intended by the UI.
                VoiceAudit.Log(auditGateOpen ? "ambient_gate_open" : "ambient_gate_closed",
                    "speech_prob", Math.Round(t.AmbientProb, 3));
            }
            if (t.WorkerRestarts != auditRestarts)
            {
                auditRestarts = t.WorkerRestarts;
                VoiceAudit.Log("worker_restart", "count", t.WorkerRestarts);
            }
            if (t.NeuralState != auditNeuralState)
            {
                string previous = auditNeuralState;
                auditNeuralState = t.NeuralState;
                if (t.NeuralState == "ready") VoiceAudit.Log("conversion_ready");
                else if (t.NeuralState == "failed") VoiceAudit.Log("conversion_failed", "error", t.EngineError ?? "");
                else if (t.NeuralState == "starting" && previous == "ready") VoiceAudit.Log("conversion_reloading");
            }
        }

        private void VoiceRefreshTelemetry()
        {
            VoxtrixHost.Telemetry t = voiceTelemetry;
            if (t == null) return;
            VoiceAuditObserve(t);
            VoicePrepareRuntimeObserve(t);
            if (voicePrewarmRequested && t.PrewarmState == "none" && !t.PrewarmAdopted) voicePrewarmRequested = false;
            if (!t.Running && voiceSyncClicksActive) SetVoiceSyncClicksActive(false);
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
                string ambientNote = VoiceProgramMutedEffective || t.OutputMute ? "  •  program output muted" :
                    t.Running && t.AmbientEnabled && t.AmbientOpen && !voiceSynthetic
                    ? "  •  AMBIENT PASSTHROUGH LIVE — real room sound on the wire"
                    : t.AmbientEnabled ? "  •  ambient passthrough armed" : "";
                voiceNeuralValue.Text = !t.NeuralActive ? "Conversion inactive." :
                    t.NeuralState == "ready" ? "Converting  •  neural worker ready" + ambientNote :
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
            {
                string health = t.NeuralUnderruns + " output underruns  •  " +
                    t.InputOverflows + " input overflows  •  " + t.WorkerRestarts + " worker restarts  •  fail-closed " +
                    (t.FailClosed ? "enforced" : "OFFLINE");
                var delayHost = output;
                if (delayHost != null && CleanOutputHost.VideoDelayMs > 0)
                    health += "\nclean delay queue " + delayHost.DelayQueuedFrames + " frames / " +
                        (delayHost.DelayQueuedBytes / (1024.0 * 1024.0)).ToString("0", CultureInfo.InvariantCulture) +
                        " MiB  •  " + delayHost.DelayDroppedFrames + " dropped";
                voiceHealthValue.Text = health;
            }
            UpdateVoiceInteractivity(t.Running);
            VoiceStudioTelemetry(t, true);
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
                    if (voiceAudioStarted)
                    {
                        bool hostGone = voxtrix == null || !voxtrix.IsRunning;
                        voiceStripRefreshTicks++;
                        // Telemetry silence and process death are presentation
                        // facts too.  The strip remains passive — this is the
                        // existing session timer re-evaluating state, not the
                        // control polling or starting a host.
                        if (hostGone || voiceStripRefreshTicks >= 5)
                        {
                            voiceStripRefreshTicks = 0;
                            if (destination == DestVoice && (hostGone || voiceTelemetry != null &&
                                (DateTime.UtcNow - voiceTelemetry.ReceivedUtc).TotalSeconds > 2))
                                VoiceStudioTelemetry(voiceTelemetry);
                            else RefreshVoiceStrip();
                        }
                    }
                    else voiceStripRefreshTicks = 0;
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
                F0Method = 0,
                AmbientPassthrough = voiceAmbientPassthrough
            };
        }

        private string VoiceNativeProblem()
        {
            string addonProblem = VoiceAddonProblem();
            if (addonProblem != null) return addonProblem;
            if (!File.Exists(VoiceHostExe)) return "The Voice native host is incomplete or missing: " + VoiceHostExe + ". Reinstall the optional voice add-on.";
            return null;
        }

        private string VoiceNeuralProblem()
        {
            if (!File.Exists(VoicePython)) return "The isolated Voice Python runtime is missing or not portable: " + VoicePython + ". Acoustic presence can still run. Reinstall the optional voice add-on for conversion.";
            if (!File.Exists(VoiceWorker)) return "The Voice inference worker is missing: " + VoiceWorker + ". Acoustic presence can still run. Reinstall the optional voice add-on for conversion.";
            if (!File.Exists(Path.Combine(VoiceRoot, "worker", "model_security.py")))
                return "The Voice worker fileset is incomplete: model_security.py is missing. Acoustic presence can still run.";
            if (!Directory.Exists(VoiceCore)) return "The vendored RVC core is missing: " + VoiceCore + ". Acoustic presence can still run. Reinstall the optional voice add-on for conversion.";
            if (!File.Exists(Path.Combine(VoiceCore, "assets", "hubert_base", "pytorch_model.bin")))
                return "The Voice HuBERT/ContentVec extraction asset is missing. Acoustic presence can still run. Reinstall the optional voice add-on for conversion.";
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
                SetStatus("The Voice model helper is already running.", false);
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
                    "Could not open the Voice model helper. " + error.Message, true);
                return;
            }
            catch (Exception error)
            {
                SetStatus("Could not open the Voice model helper. " + error.Message, true);
                return;
            }
            voiceModelHelperRunning = true;
            if (voiceNextAction != null) voiceNextAction.Enabled = false;
            SetStatus("Voice model helper opened with administrator rights. It verifies the RMVPE bytes and SHA-256.", false);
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
            bool live = VoiceConversionRunning() && voxtrix != null;
            return VoicePathEqual(live ? voxtrix.ConfiguredModel : voiceModelPath, model)
                && VoicePathEqual(live ? voxtrix.ConfiguredIndex : voiceIndexPath, index) &&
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
                F0Method = 0,
                // not part of the identity document: the current session
                // value carries through every identity apply unchanged
                AmbientPassthrough = voiceAmbientPassthrough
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
            voiceIdentityPair = true;
            voicePrewarmRequested = false;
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
                SyncVoiceTuningControls();
                SyncVoiceProfileSelection();
                RefreshVoicePresenceState();
            }
            catch (Exception error)
            {
                SetStatus("Acoustic profile was not applied. " + error.Message, true);
                SyncVoiceProfileSelection();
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

        private sealed class VoiceUserPresetEntry
        {
            public string Name;
            public string Path;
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

        private List<VoiceUserPresetEntry> VoiceUserPresets()
        {
            var entries = new List<VoiceUserPresetEntry>();
            string folder = AcousticPresetFolder();
            if (!Directory.Exists(folder)) return entries;
            var names = new HashSet<string>(StringComparer.OrdinalIgnoreCase);
            foreach (string file in Directory.GetFiles(folder, "*.json", SearchOption.TopDirectoryOnly).OrderBy(f => f, StringComparer.OrdinalIgnoreCase))
            {
                string name = null;
                try
                {
                    var doc = new JavaScriptSerializer().Deserialize<Dictionary<string, object>>(File.ReadAllText(file));
                    object raw;
                    if (doc != null && doc.TryGetValue("name", out raw)) name = SanitizePresetName(Convert.ToString(raw, CultureInfo.InvariantCulture));
                }
                catch (Exception) { }
                if (name == null) name = SanitizePresetName(Path.GetFileNameWithoutExtension(file));
                if (name == null || names.Contains(name)) continue;
                names.Add(name);
                entries.Add(new VoiceUserPresetEntry { Name = name, Path = file });
            }
            return entries;
        }

        private static bool VoiceFactoryPresetName(string text)
        {
            foreach (string reserved in new[] {
                "Custom", "flux-neutral", "flux-conversation", "flux-broadcast", "flux-close-warm",
                "Natural", "Conversation", "Broadcast", "Close / warm", "Natural Presence", "Casual Headset",
                "Lived-In Room", "Warm Broadcast", "Across the Room" })
                if (string.Equals(text, reserved, StringComparison.OrdinalIgnoreCase)) return true;
            return text.StartsWith("flux-", StringComparison.OrdinalIgnoreCase);
        }

        private string NormalizeVoicePresetNameForSave(string value)
        {
            string raw = (value ?? "").Trim();
            string text = SanitizePresetName(value);
            if (text == null || !string.Equals(raw, text, StringComparison.Ordinal))
                throw new FormatException("Preset names must be 1-64 letters, numbers, spaces, hyphens or underscores.");
            if (VoiceModelReservedStem.IsMatch(text))
                throw new FormatException("'" + text + "' is reserved by Windows. Choose a different preset name.");
            if (string.Equals(text, "Custom", StringComparison.OrdinalIgnoreCase) || VoiceFactoryPresetName(text))
                throw new FormatException("Choose a name that does not belong to a built-in speech profile.");
            string path = Path.Combine(AcousticPresetFolder(), text + ".json");
            if (File.Exists(path))
                throw new FormatException("A preset named " + text + " already exists. Choose another name.");
            foreach (var entry in VoiceUserPresets())
                if (string.Equals(entry.Name, text, StringComparison.OrdinalIgnoreCase))
                    throw new FormatException("A preset named " + text + " already exists. Choose another name.");
            return text;
        }

        private void VoiceSaveUserPreset()
        {
            if (voiceAcousticChain == null)
            {
                SetStatus("Edit presence once before saving a preset.", true);
                return;
            }
            string suggested = "Custom " + DateTime.Now.ToString("HHmmss", CultureInfo.InvariantCulture);
            string name = PromptVoiceModelText("Save acoustic preset", "Preset name",
                "Letters, numbers, spaces, hyphens and underscores only. Device routing is not included.",
                suggested, "Save preset", NormalizeVoicePresetNameForSave);
            if (name == null) return;
            VoiceSaveUserPresetNamed(name);
        }

        private bool VoiceSaveUserPresetNamed(string name)
        {
            try
            {
                if (voiceAcousticChain == null)
                    throw new InvalidOperationException("Edit presence once before saving a preset.");
                name = NormalizeVoicePresetNameForSave(name);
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
                try
                {
                    File.WriteAllText(temp, new JavaScriptSerializer().Serialize(document));
                    if (File.Exists(path)) File.Replace(temp, path, null);
                    else File.Move(temp, path);
                }
                catch
                {
                    try { if (File.Exists(temp)) File.Delete(temp); } catch (Exception) { }
                    throw;
                }
                voiceAcousticPreset = name;
                Remember();
                SetStatus("Saved acoustic preset " + name + ". Device routing was not included.", false);
                RefreshVoicePresenceState();
                RebuildVoiceTuning(false);
                return true;
            }
            catch (Exception error)
            {
                SetStatus("Preset was not saved. " + error.Message, true);
                return false;
            }
        }

        private void VoiceRemoveUserPreset(VoiceUserPresetEntry entry)
        {
            try
            {
                if (!VoiceUserPresets().Any(item => item.Path == entry.Path && item.Name == entry.Name))
                    throw new IOException("The saved preset has changed. Reopen Voice tuning.");
                string removed = Path.Combine(AcousticPresetFolder(), "removed");
                Directory.CreateDirectory(removed);
                string archived = Path.Combine(removed, Path.GetFileName(entry.Path));
                if (File.Exists(archived))
                    archived = Path.Combine(removed, Guid.NewGuid().ToString("N") + ".json");
                File.Move(entry.Path, archived);
            }
            catch (Exception error)
            {
                SetStatus("Could not remove preset. " + error.Message, true);
                return;
            }
            if (string.Equals(voiceAcousticPreset, entry.Name, StringComparison.OrdinalIgnoreCase))
            {
                voiceAcousticPreset = "";
                Remember();
                RefreshVoicePresenceState();
            }
            RebuildVoiceTuning(false);
            SetStatus("Removed " + entry.Name + ". Current voice settings retained.", false);
        }

        private void VoiceApplyUserPreset(VoiceUserPresetEntry entry)
        {
            if (entry == null) return;
            try
            {
                var preset = new JavaScriptSerializer().Deserialize<Dictionary<string, object>>(File.ReadAllText(entry.Path));
                if (preset == null) throw new FormatException("The preset is not a JSON object.");
                Dictionary<string, object> response;
                lock (voiceHostLock)
                {
                    VoiceEnsureHost();
                    if (!voxtrixHandshakeDone) { voxtrix.Handshake(); voxtrixHandshakeDone = true; }
                    response = voxtrix.ApplyAcousticPreset(preset);
                }
                VoiceRememberAcoustic(response, entry.Name);
                SetStatus("Acoustic preset applied — " + entry.Name + ". Device routing was left unchanged.", false);
                SyncVoiceTuningControls();
                SyncVoiceProfileSelection();
            }
            catch (Exception error)
            {
                SetStatus("Acoustic preset was not applied. " + error.Message, true);
                SyncVoiceProfileSelection();
            }
        }

        private void VoiceImportUserPreset()
        {
            using (var dialog = new FluxPathDialog(FluxPathDialog.Purpose.Open) { Filter = "Acoustic preset (*.json)|*.json|All files (*.*)|*.*", Title = "Import a DEFREAL v2 or FLUXFORM acoustic preset" })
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
                    SyncVoiceTuningControls();
                    SyncVoiceProfileSelection();
                    RefreshVoicePresenceState();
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

        private void VoiceRememberAcoustic(Dictionary<string, object> response, string preset, bool adoptMode = false)
        {
            if (response != null && response.ContainsKey("desired") && response["desired"] is Dictionary<string, object>)
                voiceAcousticChain = (Dictionary<string, object>)response["desired"];
            voiceAcousticAuthored = voiceAcousticChain != null;
            if (preset != null) voiceAcousticPreset = preset;
            if (adoptMode && response != null && response.ContainsKey("mode"))
            {
                string mode = Convert.ToString(response["mode"]);
                if (mode == "legacy" || mode == "acoustic" || mode == "conversion" || mode == "resonance")
                    voiceResonantMode = mode;
            }
            Remember();
        }

        // Program silence has two independent owners: the operator's own mute
        // preference (persisted, identity-visible) and the privacy cut
        // (momentary, session-scoped).  Only the effective value may ever reach
        // the engine fan-out; the stored preference is never rewritten by a
        // cut, so releasing the cut restores exactly what the operator chose.
        private bool VoiceProgramMutedEffective { get { return voiceOutputMute || privacyCut; } }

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
                { "output_mute", VoiceProgramMutedEffective },
                { "output_volume", voiceOutputVolume / 100.0 }
            };
            var sessionResponse = voxtrix.SetAcoustic(session);
            if (voiceAcousticAuthored) VoiceRememberAcoustic(sessionResponse, null, true);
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
            // Application semantics are conditional: a key absent from the
            // authored chain means "not authored — leave the live preference
            // alone".  Capture must mirror that exactly; injecting the live
            // value for a key the chain does not carry makes the canonical
            // comparison diverge for every identity saved before the key
            // existed, permanently dirty from the moment it is applied.
            if (snapshot.Chain.ContainsKey("noise_suppress"))
                snapshot.Chain["noise_suppress"] = voiceNoiseSuppress;
            if (snapshot.Chain.ContainsKey("echo_cancel"))
                snapshot.Chain["echo_cancel"] = voiceEchoCancel;
            if (snapshot.Chain.ContainsKey("output_delay_ms"))
                snapshot.Chain["output_delay_ms"] = voiceOutputDelayMs;
            if (snapshot.Chain.ContainsKey("output_mute"))
                snapshot.Chain["output_mute"] = voiceOutputMute;
            if (snapshot.Chain.ContainsKey("output_volume"))
                snapshot.Chain["output_volume"] = voiceOutputVolume / 100.0;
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
            if (voiceAcousticChain.ContainsKey("output_volume"))
                voiceOutputVolume = Math.Max(0.0, Math.Min(100.0,
                    Convert.ToDouble(voiceAcousticChain["output_volume"], CultureInfo.InvariantCulture) * 100.0));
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

        // A start failure after StartAudio has already succeeded must not
        // leave an invisible microphone path running behind a presenter that
        // believes the session never began.  Abort through the same host
        // command and then clear the shell-owned lifecycle bit.
        private void VoiceAbandonPartialAudioStart()
        {
            try
            {
                lock (voiceHostLock)
                {
                    if (voxtrix != null && voxtrix.IsRunning) voxtrix.StopAudio();
                    voiceAudioStarted = false;
                }
            }
            catch (Exception) { voiceAudioStarted = false; }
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
                    if (voiceMonitorEnabled && !voiceSynthetic)
                    {
                        try { voxtrix.SetMonitor(true, voiceMonitorDevice, voiceMonitorGainDb, voiceMonitorMuted); }
                        catch (InvalidOperationException) { /* surfaced in telemetry/status on next refresh */ }
                    }
                }
                VoiceEnsureTimer();
                CompleteTip("voice");
                VoiceAudit.Log("acoustic_start",
                    "synthetic", voiceSynthetic,
                    "input_device", voiceInputDevice ?? "default",
                    "output_device", voiceOutputDevice ?? "default");
                SetStatus(voiceSynthetic
                    ? "Acoustic presence is running on the synthetic source. No voice model is loaded."
                    : "Acoustic presence is starting. The microphone is processed without voice conversion.", false);
                VoiceRefreshTelemetry();
            }
            catch (Exception error)
            {
                VoiceAbandonPartialAudioStart();
                VoiceAudit.Log("acoustic_start_failed", "error", error.Message);
                SetStatus("Acoustic presence could not start. " + error.Message, true);
            }
        }

        // Prepare-pass validation: drives the real preparation end-to-end against
        // a supplied model and asserts the observer state machine — worker reaches
        // ready, the session is stopped afterwards, nothing is left running, and
        // the audit log carries both boundary events. Reuses the exact driving
        // path conversion uses, so host-protocol health is covered by --voice-test.
        private async Task VoicePrepareTest(string modelPath, string resultPath)
        {
            var result = new Dictionary<string, object>();
            try
            {
                result["harness"] = "voice-prepare-test";
                if (!string.IsNullOrEmpty(modelPath) && File.Exists(modelPath)) voiceModelPath = modelPath;
                if (string.IsNullOrEmpty(voiceModelPath) || !File.Exists(voiceModelPath))
                    throw new InvalidOperationException("no voice model available for preparation test");
                string auditDir = Path.Combine(root, "diagnostics", "voice-audit");
                if (Directory.Exists(auditDir)) Directory.Delete(auditDir, true);
                VoicePrepareRuntime();
                if (!voicePrepBusy) throw new InvalidOperationException("preparation did not arm");
                var deadline = DateTime.UtcNow.AddMinutes(4);
                while (voicePrepBusy && DateTime.UtcNow < deadline)
                    await Task.Delay(500);
                if (voicePrepBusy) throw new InvalidOperationException("preparation never completed within four minutes");
                result["reached_ready"] = true;
                // IsRunning tracks the persistent host PROCESS, which correctly
                // outlives any single audio session — the product truth is the
                // engine state: ownership flag cleared synchronously by the
                // observer, then telemetry confirms the engine stopped.
                if (voiceAudioStarted) throw new InvalidOperationException("ownership flag left set after preparation");
                await Task.Delay(2500); // telemetry cycle settles the stopped state
                if (voiceTelemetry != null && voiceTelemetry.Running)
                    throw new InvalidOperationException("audio engine still running after preparation");
                result["session_stopped"] = true;
                var rowList = new System.Collections.Generic.List<string>();
                if (Directory.Exists(auditDir))
                    foreach (string f in Directory.GetFiles(auditDir, "voice-audit-*"))
                    {
                        using (var auditStream = new FileStream(f, FileMode.Open, FileAccess.Read, FileShare.ReadWrite))
                        using (var auditReader = new StreamReader(auditStream))
                        {
                            string row;
                            while ((row = auditReader.ReadLine()) != null) rowList.Add(row);
                        }
                    }
                string[] rows = rowList.ToArray();
                bool started = rows.Any(r => r.Contains("runtime_prepare_start"));
                bool ended = rows.Any(r => r.Contains("\"runtime_prepare_end\"") || r.Contains("runtime_prepare_end"));
                if (!started || !ended) throw new InvalidOperationException("audit boundary events missing (start=" + started + ", end=" + ended + ")");
                result["audit_events_valid"] = true;
                result["status"] = "passed";
            }
            catch (Exception ex)
            {
                result["status"] = "failed";
                result["error"] = ex.ToString();
            }
            try { File.WriteAllText(resultPath, new System.Web.Script.Serialization.JavaScriptSerializer().Serialize(result)); } catch (Exception) { }
            Application.Exit();
        }

        // Prewarm adoption validation: drives the REAL product paths end-to-end —
        // MaybePrewarmVoice exactly as the surface entry fires it, then a synthetic
        // conversion start — asserting the parked worker reaches ready, the session
        // adopts the park (wire proof: telemetry prewarm.adopted), the adopted
        // session itself reaches neural ready, and stop clears the honesty flag.
        private async Task VoicePrewarmTest(string modelPath, string resultPath)
        {
            var result = new System.Collections.Generic.Dictionary<string, object>();
            try
            {
                result["harness"] = "voice-prewarm-test";
                voicePrewarmEnabled = true;
                voiceSynthetic = true;
                if (!string.IsNullOrEmpty(modelPath) && File.Exists(modelPath)) voiceModelPath = modelPath;
                if (string.IsNullOrEmpty(voiceModelPath) || !File.Exists(voiceModelPath))
                    throw new InvalidOperationException("no voice model available for prewarm test");

                MaybePrewarmVoice();
                if (!voicePrewarmRequested) throw new InvalidOperationException("prewarm did not arm: " + (voicePrewarmLastSkip ?? "no reason recorded"));
                var deadline = DateTime.UtcNow.AddMinutes(4);
                while ((voiceTelemetry == null || voiceTelemetry.PrewarmState != "ready") && DateTime.UtcNow < deadline)
                {
                    if (voiceTelemetry != null && voiceTelemetry.PrewarmState == "failed")
                        throw new InvalidOperationException("parked worker failed to load");
                    await Task.Delay(500);
                }
                if (voiceTelemetry == null || voiceTelemetry.PrewarmState != "ready")
                    throw new InvalidOperationException("parked worker never reached ready within four minutes");
                result["park_reached_ready"] = true;

                VoiceStartConversion();
                deadline = DateTime.UtcNow.AddMinutes(1);
                bool adopted = false, sessionReady = false;
                while (DateTime.UtcNow < deadline)
                {
                    if (voiceTelemetry != null)
                    {
                        if (voiceTelemetry.PrewarmAdopted) adopted = true;
                        if (voiceTelemetry.NeuralState == "ready") sessionReady = true;
                        if (adopted && sessionReady) break;
                    }
                    await Task.Delay(300);
                }
                if (!adopted) throw new InvalidOperationException("session did not adopt the parked link");
                result["adoption_proven"] = true;
                if (!sessionReady) throw new InvalidOperationException("adopted session never reached neural ready");
                result["session_ready"] = true;

                VoiceStopConversion();
                await Task.Delay(1500);
                if (voiceTelemetry != null && voiceTelemetry.PrewarmAdopted)
                    throw new InvalidOperationException("adoption honesty flag not cleared at stop");
                result["honesty_flag_cleared"] = true;
                result["status"] = "passed";
            }
            catch (Exception ex)
            {
                result["status"] = "failed";
                result["error"] = ex.ToString();
                try { VoiceStopConversion(); } catch (Exception) { }
            }
            try { File.WriteAllText(resultPath, new System.Web.Script.Serialization.JavaScriptSerializer().Serialize(result)); } catch (Exception) { }
            Application.Exit();
        }

        // Anticipatory prewarm trigger: entering the voice surface with a
        // complete runtime and a chosen model parks the neural link so the
        // multi-second worker load is paid during natural operator dwell time
        // instead of after Start. Opt-out through the test menu; the host
        // evicts the park after ten idle minutes so memory/GPU is never held
        // indefinitely. Fires at most once per surface visit — re-armed when
        // the park is consumed or evicted.
        private bool RefreshIndexForStart()
        {
            if (voiceIdentityPair) return string.IsNullOrEmpty(voiceIndexPath) || ValidVoiceIndex(voiceIndexPath);
            int i = VoiceModelIndex(voiceModelPath);
            if (i < 0) return string.IsNullOrEmpty(voiceIndexPath) || ValidVoiceIndex(voiceIndexPath);
            var row = voiceModelHistory[i];
            var resolved = ResolveVoiceIndex(row);
            if (!VoicePathEqual(voiceIndexPath, resolved)) voicePrewarmRequested = false;
            voiceIndexPath = resolved;
            return string.IsNullOrEmpty(row.IndexChoice) || resolved != null;
        }

        private void MaybePrewarmVoice()
        {
            if (!VoiceConversionRunning() && !RefreshIndexForStart()) { voicePrewarmLastSkip = "index-unavailable"; return; }
            if (renderActiveId != null) { voicePrewarmLastSkip = "render-active"; return; }
            if (!voicePrewarmEnabled || voicePrewarmRequested) { voicePrewarmLastSkip = "disabled-or-armed"; return; }
            if (VoiceConversionRunning() || voicePrepBusy) { voicePrewarmLastSkip = "session-busy"; return; }
            if (string.IsNullOrEmpty(voiceModelPath) || !File.Exists(voiceModelPath)) { voicePrewarmLastSkip = "no-model"; return; }
            string runtimeProblem = VoiceRuntimeProblem(), nativeProblem = VoiceNativeProblem();
            if (runtimeProblem != null || nativeProblem != null) { voicePrewarmLastSkip = "runtime:" + (nativeProblem ?? "") + "|" + (runtimeProblem ?? ""); return; }
            try
            {
                lock (voiceHostLock)
                {
                    VoiceEnsureHost();
                    if (!voxtrixHandshakeDone)
                    {
                        voxtrix.Handshake();
                        voxtrixHandshakeDone = true;
                    }
                    voxtrix.Configure(VoicePython, VoiceWorker, VoiceCore, voiceModelPath,
                        voiceIndexPath, VoiceCurrentParams(), voiceBlockMs, voiceCrossfadeMs, voiceExtraMs, 1337,
                        voiceLatencyBlocks);
                    voxtrix.Prewarm();
                }
                voicePrewarmRequested = true;
                // Park progress must be visible even if no session ever starts:
                // telemetry polling is timer-driven, and nothing else guarantees
                // the timer is alive at surface-entry time.
                VoiceEnsureTimer();
                VoiceAudit.Log("prewarm_requested", "model", Path.GetFileNameWithoutExtension(voiceModelPath ?? ""));
            }
            catch (Exception error) { voicePrewarmLastSkip = "error:" + error.Message; /* prewarm is an optimization — never a hard failure surface */ }
        }

        // One-time voice runtime preparation (P2-D, staged): drives a synthetic
        // neural session through the full worker load — interpreter, imports,
        // checkpoint validation, model load, CUDA init, prewarm — then stops it.
        // The worker exits, but OS antivirus scan cache and python bytecode cache
        // persist, converting every future cold start (minutes on a fresh install)
        // into the warm floor (~13 s measured). It does NOT keep anything resident:
        // the honest per-session load cost remains, staged and visible. Synthetic
        // mode means no microphone and no output device are ever touched.
        private void VoicePrepareRuntime()
        {
            if (RenderYieldForLive(VoicePrepareRuntime)) return;
            if (voicePrepBusy) { SetStatus("Voice runtime preparation is already running.", false); return; }
            if (VoiceConversionRunning()) { SetStatus("Stop conversion before preparing the voice runtime.", true); return; }
            if (string.IsNullOrEmpty(voiceModelPath) || !File.Exists(voiceModelPath))
            {
                SetStatus("Choose a voice model (.pth) before preparing the voice runtime.", true);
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
                    VoicePushChain();
                    voxtrix.Configure(VoicePython, VoiceWorker, VoiceCore, voiceModelPath,
                        voiceIndexPath, VoiceCurrentParams(), voiceBlockMs, voiceCrossfadeMs, voiceExtraMs, 1337,
                        voiceLatencyBlocks);
                    voxtrix.StartAudio(true, null, null);
                    voiceAudioStarted = true;
                }
                voicePrepBusy = true;
                voicePrepStarted = DateTime.UtcNow;
                VoiceEnsureTimer();
                VoiceAudit.Log("runtime_prepare_start",
                    "model", Path.GetFileNameWithoutExtension(voiceModelPath ?? ""));
                SetStatus("Preparing the voice runtime — the model loads once on the synthetic validation source so future starts skip first-run scanning. No microphone is used; nothing is audible or recorded.", false);
            }
            catch (Exception error)
            {
                VoiceAudit.Log("runtime_prepare_failed", "error", error.Message);
                SetStatus("Voice runtime preparation could not start. " + error.Message, true);
            }
        }

        private void VoicePrepareRuntimeObserve(VoxtrixHost.Telemetry t)
        {
            if (!voicePrepBusy) return;
            string outcome = null;
            if (t.NeuralState == "ready") outcome = "ready";
            else if (t.NeuralState == "failed" || t.EngineState == "Failed") outcome = "failed";
            else if (!t.Running || t.NeuralState == "stopped") outcome = "abandoned";
            else if ((DateTime.UtcNow - voicePrepStarted).TotalMinutes >= 6) outcome = "timeout";
            if (outcome == null) return;
            voicePrepBusy = false;
            double elapsed = (DateTime.UtcNow - voicePrepStarted).TotalSeconds;
            try
            {
                lock (voiceHostLock)
                {
                    if (voxtrix != null && voxtrix.IsRunning) voxtrix.StopAudio();
                    voiceAudioStarted = false;
                }
            }
            catch (Exception) { }
            VoiceAudit.Log("runtime_prepare_end", "outcome", outcome, "elapsed_s", Math.Round(elapsed, 1));
            if (outcome == "ready")
                SetStatus(string.Format("Voice runtime prepared in {0:0} s. Future voice starts on this machine skip first-run scanning; each session still loads the model honestly, with progress shown.", elapsed), false);
            else if (outcome == "failed")
                SetStatus("Voice runtime preparation failed — the worker could not load the model. Conversion will surface the same problem; check the voice runtime and model file.", true);
            else if (outcome == "abandoned")
                SetStatus("Voice runtime preparation ended before completion.", false);
            else
                SetStatus("Voice runtime preparation timed out — the load is taking longer than six minutes. The session was stopped; nothing is left running.", true);
        }

        private void VoiceStartConversion()
        {
            if (RenderYieldForLive(VoiceStartConversion)) return;
            VoiceApplyBundledDefault();
            if (!RefreshIndexForStart())
            {
                SetStatus("Retrieval index unavailable. Choose a valid index or clear it in model options.", true);
                return;
            }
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
                CompleteTip("voice");
                VoiceAudit.Log("conversion_start",
                    "mode", voiceResonantMode,
                    "synthetic", voiceSynthetic,
                    "model", Path.GetFileNameWithoutExtension(voiceModelPath ?? ""),
                    "indexed", !string.IsNullOrEmpty(voiceIndexPath),
                    "block_ms", voiceBlockMs,
                    "ambient_armed", voiceAmbientPassthrough,
                    "input_device", voiceInputDevice ?? "default",
                    "output_device", voiceOutputDevice ?? "default");
                SetStatus(voiceSynthetic
                    ? "Voice conversion running on the synthetic validation source."
                    : "Voice conversion starting on the selected audio endpoints.", false);
                VoiceRefreshTelemetry();
            }
            catch (Exception error)
            {
                VoiceAbandonPartialAudioStart();
                VoiceAudit.Log("conversion_start_failed", "error", error.Message);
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
                    SetVoiceSyncClicksActive(false);
                }
                VoiceAudit.Log("conversion_stop", "mode", voiceResonantMode);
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
                        { "output_mute", VoiceProgramMutedEffective },
                        { "output_volume", voiceOutputVolume / 100.0 }
                    };
                    var sessionResponse = voxtrix.SetAcoustic(session);
                    if (voiceAcousticAuthored) VoiceRememberAcoustic(sessionResponse, null, true);
                }
            }
            catch (Exception) { /* surfaced at next telemetry/state render */ }
        }

        private void VoiceApplyMonitor()
        {
            Remember();
            if (voiceSynthetic || voiceTelemetry == null || voiceTelemetry.Mode != "realtime") return;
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
                string testIndex = testModel == null ? null : ResolveVoiceIndex(new VoiceModelEntry { ModelPath = testModel });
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
                    voiceOutputVolume = 90.0;
                    // The harness contract is the synthetic realtime source.  Keep
                    // the product-visible mode in sync with the direct host start;
                    // identity restart paths otherwise correctly use the persisted
                    // mode and would attempt to open physical devices.
                    voiceSynthetic = true;
                    voxtrix.Configure(VoicePython, VoiceWorker, VoiceCore, testModel,
                        testIndex, VoiceCurrentParams(), voiceBlockMs, voiceCrossfadeMs, voiceExtraMs, 1337, voiceLatencyBlocks);
                    voxtrix.StartAudio(true, null, null);
                    voiceAudioStarted = true;
                    VoiceEnsureTimer();
                    result["synthetic_started"] = true;
                    result["configured_pair_matches"] = VoicePathEqual(testModel, voxtrix.ConfiguredModel) && VoicePathEqual(testIndex, voxtrix.ConfiguredIndex);
                    result["configured_with_index"] = !string.IsNullOrEmpty(voxtrix.ConfiguredIndex);
                    if (!(bool)result["configured_pair_matches"]) throw new InvalidOperationException("Configured voice pair mismatch.");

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
                    var liveRecord = IdentityStore.Create("Voice live identity validation", Profiles.Neutral(), null, "Bare", liveVoice);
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
                    var restartRecord = IdentityStore.Create("Voice restart identity validation", Profiles.Neutral(), null, "Bare", restartVoice);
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
                    var idleRecord = IdentityStore.Create("Voice idle identity validation", Profiles.Neutral(), null, "Bare", idleVoice);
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
        // ------------------------------------------------------------------
        // Phase-1 measurement harnesses. These measure, never fix: their job
        // is honest evidence about endpoints, endurance, and model cost.
        // ------------------------------------------------------------------

        // Real-device validation matrix: asks the host to open every endpoint
        // it can enumerate and records the exact outcome per device. No audio
        // content is captured — the probe opens and closes streams only.
        private async Task VoiceDeviceMatrixTest(string resultPath)
        {
            var result = new Dictionary<string, object>();
            string tempRoot = Path.Combine(Path.GetTempPath(), "fluxform-devmatrix-" + Guid.NewGuid().ToString("N"));
            try
            {
                Environment.SetEnvironmentVariable("FLUXFORM_IDENTITY_STATE_ROOT", tempRoot);
                Directory.CreateDirectory(tempRoot);
                result["harness"] = "voice-device-matrix";
                if (!File.Exists(VoiceHostExe))
                {
                    result["status"] = "failed";
                    result["error"] = "voxtrix-host.exe is not built in this tree";
                }
                else
                {
                    VoiceEnsureHost();
                    voxtrix.Handshake();
                    var ack = voxtrix.Command(new Dictionary<string, object> { { "cmd", "probe_devices" } }, 90000);
                    object rowsObj;
                    var rows = new System.Collections.Generic.List<Dictionary<string, object>>();
                    if (ack.TryGetValue("devices", out rowsObj) && rowsObj is System.Collections.IEnumerable)
                        foreach (object row in (System.Collections.IEnumerable)rowsObj)
                        {
                            var d = row as Dictionary<string, object>;
                            if (d != null) rows.Add(d);
                        }
                    if (rows.Count == 0) throw new InvalidOperationException("Probe returned no endpoint rows.");
                    int inputsOk = 0, inputsDenied = 0, inputsTotal = 0, outputsOk = 0, outputsTotal = 0, timeouts = 0;
                    foreach (var row in rows)
                    {
                        bool input = Convert.ToString(row["direction"]) == "input";
                        bool opened = row["opened"] is bool && (bool)row["opened"];
                        string error = Convert.ToString(row["error"]);
                        if (input) inputsTotal++; else outputsTotal++;
                        if (opened) { if (input) inputsOk++; else outputsOk++; }
                        if (input && error.IndexOf("Access is denied", StringComparison.OrdinalIgnoreCase) >= 0) inputsDenied++;
                        if (error.IndexOf("timed out", StringComparison.OrdinalIgnoreCase) >= 0) timeouts++;
                    }
                    result["devices"] = rows;
                    result["inputs_opened"] = inputsOk;
                    result["inputs_total"] = inputsTotal;
                    result["outputs_opened"] = outputsOk;
                    result["outputs_total"] = outputsTotal;
                    result["probe_timeouts"] = timeouts;
                    if (inputsTotal > 0 && inputsDenied == inputsTotal)
                        result["privacy_note"] = "Every input endpoint was denied access. On Windows this is the machine-level microphone privacy gate (Settings > Privacy > Microphone > desktop apps); no application-side change can override it.";
                    else if (inputsOk == 0 && inputsTotal > 0)
                        result["privacy_note"] = "No input endpoint opened; conversion cannot start on this machine until at least one capture device is usable.";
                    result["status"] = "passed";
                }
            }
            catch (Exception ex)
            {
                result["status"] = "failed";
                result["error"] = ex.ToString();
            }
            try { VoiceShutdown(); } catch (Exception) { }
            try { File.WriteAllText(resultPath, new JavaScriptSerializer().Serialize(result)); } catch (Exception) { }
            Application.Exit();
            await Task.CompletedTask;
        }

        // Long-run soak: holds a synthetic acoustic session for a bounded
        // duration (env FLUXFORM_VOICE_SOAK_MINUTES, default 2 for harness
        // validation; operators set higher for real endurance runs) and samples
        // telemetry plus process memory so slow degradation — growth, rising
        // p99, accumulating drops — becomes visible in the result JSON.
        private async Task VoiceSoakTest(string resultPath)
        {
            var result = new Dictionary<string, object>();
            string tempRoot = Path.Combine(Path.GetTempPath(), "fluxform-soak-" + Guid.NewGuid().ToString("N"));
            try
            {
                Environment.SetEnvironmentVariable("FLUXFORM_IDENTITY_STATE_ROOT", tempRoot);
                Directory.CreateDirectory(tempRoot);
                result["harness"] = "voice-soak";
                int minutes = 2;
                string envMinutes = Environment.GetEnvironmentVariable("FLUXFORM_VOICE_SOAK_MINUTES");
                if (!string.IsNullOrEmpty(envMinutes)) int.TryParse(envMinutes, out minutes);
                minutes = Math.Max(1, Math.Min(720, minutes));
                result["duration_minutes"] = minutes;
                if (!File.Exists(VoiceHostExe))
                {
                    result["status"] = "failed";
                    result["error"] = "voxtrix-host.exe is not built in this tree";
                }
                else
                {
                    VoiceEnsureHost();
                    voxtrix.Handshake();
                    voxtrix.StartAudio(true, true, null, null);
                    voiceAudioStarted = true;
                    var samples = new System.Collections.Generic.List<Dictionary<string, object>>();
                    var start = DateTime.UtcNow;
                    long firstHostMemory = -1, lastHostMemory = -1;
                    long firstShellMemory = System.Diagnostics.Process.GetCurrentProcess().WorkingSet64;
                    long lastTruthSamples = 0;
                    double maxTotalP99Us = 0;
                    while ((DateTime.UtcNow - start).TotalMinutes < minutes)
                    {
                        await Task.Delay(5000);
                        voxtrix.RequestTelemetry();
                        await Task.Delay(250);
                        if (voiceTelemetry == null) continue;
                        long hostMemory = -1;
                        try
                        {
                            var hosts = System.Diagnostics.Process.GetProcessesByName("voxtrix-host");
                            if (hosts.Length > 0) hostMemory = hosts[0].WorkingSet64;
                        }
                        catch (Exception) { }
                        if (firstHostMemory < 0) firstHostMemory = hostMemory;
                        lastHostMemory = hostMemory;
                        var truth = voiceTelemetry.Truth;
                        double totalP99 = truth != null && truth.Timings.Length > 7 ? truth.Timings[7].P99Us : 0;
                        long truthSamples = truth != null && truth.Timings.Length > 7 ? (long)truth.Timings[7].Samples : 0;
                        if (totalP99 > maxTotalP99Us) maxTotalP99Us = totalP99;
                        lastTruthSamples = truthSamples;
                        if (samples.Count < 180)
                            samples.Add(new Dictionary<string, object> {
                                { "elapsed_s", (DateTime.UtcNow - start).TotalSeconds },
                                { "output_rms_db", voiceTelemetry.OutputRmsDb },
                                { "proc_avg_us", voiceTelemetry.ProcAvgUs },
                                { "total_p99_us", totalP99 },
                                { "host_memory_bytes", hostMemory },
                            });
                    }
                    if (lastTruthSamples == 0) throw new InvalidOperationException("Soak produced no pump activity.");
                    result["samples"] = samples;
                    result["truth_total_samples_final"] = lastTruthSamples;
                    result["max_total_p99_us"] = maxTotalP99Us;
                    result["host_memory_first_bytes"] = firstHostMemory;
                    result["host_memory_final_bytes"] = lastHostMemory;
                    result["host_memory_growth_bytes"] = firstHostMemory > 0 && lastHostMemory > 0 ? lastHostMemory - firstHostMemory : 0;
                    result["shell_memory_growth_bytes"] = System.Diagnostics.Process.GetCurrentProcess().WorkingSet64 - firstShellMemory;
                    voxtrix.StopAudio();
                    voiceAudioStarted = false;
                    result["status"] = "passed";
                }
            }
            catch (Exception ex)
            {
                result["status"] = "failed";
                result["error"] = ex.ToString();
            }
            try { VoiceShutdown(); } catch (Exception) { }
            try { File.WriteAllText(resultPath, new JavaScriptSerializer().Serialize(result)); } catch (Exception) { }
            Application.Exit();
            await Task.CompletedTask;
        }

        // Model health benchmark. The scoring arithmetic is pure and validated
        // in-process on every run; the live conversion measurement only runs
        // when a model path is supplied, since nothing honest can be measured
        // without one.
        internal static double[] VoiceBenchSummarize(double[] inferenceUs)
        {
            if (inferenceUs == null || inferenceUs.Length == 0) return new double[] { -1, -1, -1 };
            var sorted = (double[])inferenceUs.Clone();
            Array.Sort(sorted);
            double sum = 0;
            foreach (double v in sorted) sum += v;
            int p95idx = Math.Min(sorted.Length - 1, (int)Math.Ceiling(sorted.Length * 0.95) - 1);
            return new double[] { sum / sorted.Length, sorted[p95idx], sorted[sorted.Length - 1] };
        }


        private async Task VoiceAuditStressTest(string resultPath)
        {
            string tempRoot = Path.Combine(Path.GetTempPath(), "fluxform-audit-stress-" + Guid.NewGuid().ToString("N"));
            var result = VoiceAudit.StressTest(tempRoot);
            result["harness"] = "voice-audit-stress";
            try { File.WriteAllText(resultPath, new JavaScriptSerializer().Serialize(result)); } catch (Exception) { }
            Application.Exit();
            await Task.CompletedTask;
        }

        private async Task VoiceModelBenchTest(string modelPath, string resultPath)
        {
            var result = new Dictionary<string, object>();
            string stage = "init";
            string tempRoot = Path.Combine(Path.GetTempPath(), "fluxform-voicebench-" + Guid.NewGuid().ToString("N"));
            try
            {
                Environment.SetEnvironmentVariable("FLUXFORM_IDENTITY_STATE_ROOT", tempRoot);
                Directory.CreateDirectory(tempRoot);
                result["harness"] = "voice-model-bench";
                // Pure scoring validation: known input, known percentile shape.
                var check = VoiceBenchSummarize(new double[] { 10, 20, 30, 40, 50, 60, 70, 80, 90, 100, 110, 120, 130, 140, 150, 160, 170, 180, 190, 200 });
                if (Math.Abs(check[0] - 105.0) > 0.001 || check[1] != 190 || check[2] != 200)
                    throw new InvalidOperationException("Bench scoring arithmetic is wrong.");
                result["scoring_arithmetic_validated"] = true;
                if (string.IsNullOrEmpty(modelPath) || !File.Exists(modelPath))
                {
                    result["status"] = "skipped";
                    result["skip_reason"] = "no voice model supplied; supply a .pth path to measure live conversion cost";
                }
                else if (!File.Exists(VoiceHostExe))
                {
                    result["status"] = "failed";
                    result["error"] = "voxtrix-host.exe is not built in this tree";
                }
                else
                {
                    stage = "host-start";
                    VoiceEnsureHost();
                    stage = "handshake";
                    voxtrix.Handshake();
                    stage = "configure";
                    voxtrix.Configure(VoicePython, VoiceWorker, VoiceCore, modelPath, "",
                        VoiceCurrentParams(), 130.0, 80.0, 2000.0, 1337, 2);
                    stage = "start-audio";
                    voxtrix.StartAudio(true, null, null);
                    voiceAudioStarted = true;
                    var inference = new System.Collections.Generic.List<double>();
                    var readyDeadline = DateTime.UtcNow.AddMinutes(8);
                    bool ready = false;
                    while (DateTime.UtcNow < readyDeadline)
                    {
                        await Task.Delay(2000);
                        voxtrix.RequestTelemetry();
                        await Task.Delay(300);
                        var waitingTelemetry = voiceTelemetry;
                        if (waitingTelemetry != null && waitingTelemetry.NeuralState == "ready") { ready = true; break; }
                        if (waitingTelemetry != null && waitingTelemetry.NeuralState == "failed") throw new InvalidOperationException("Neural worker failed: " + waitingTelemetry.EngineError);
                    }
                    if (!ready) throw new InvalidOperationException("Neural worker did not become ready within the deadline.");
                    stage = "measure";
                    long underrunsAtMeasureStart = voiceTelemetry == null ? 0 : voiceTelemetry.NeuralUnderruns;
                    var measureStart = DateTime.UtcNow;
                    while ((DateTime.UtcNow - measureStart).TotalSeconds < 30)
                    {
                        await Task.Delay(2000);
                        voxtrix.RequestTelemetry();
                        await Task.Delay(300);
                        var sampleTelemetry = voiceTelemetry;
                        if (sampleTelemetry != null && sampleTelemetry.NeuralInferMs > 0)
                            inference.Add(sampleTelemetry.NeuralInferMs * 1000.0);
                    }
                    if (inference.Count < 3) throw new InvalidOperationException("Too few inference samples for a benchmark.");
                    var summary = VoiceBenchSummarize(inference.ToArray());
                    result["model"] = Path.GetFileName(modelPath);
                    result["sample_count"] = inference.Count;
                    result["inference_mean_us"] = summary[0];
                    result["inference_p95_us"] = summary[1];
                    result["inference_max_us"] = summary[2];
                    var finalTelemetry = voiceTelemetry;
                    result["voice_latency_ms"] = finalTelemetry == null ? -1.0 : finalTelemetry.VoiceLatencyMs;
                    long underrunsAtMeasureEnd = finalTelemetry == null ? underrunsAtMeasureStart : finalTelemetry.NeuralUnderruns;
                    result["output_underruns_at_measure_start"] = underrunsAtMeasureStart;
                    result["output_underruns_at_measure_end"] = underrunsAtMeasureEnd;
                    result["output_underruns_delta"] = underrunsAtMeasureEnd - underrunsAtMeasureStart;
                    stage = "stop-audio";
                    if (voxtrix != null) voxtrix.StopAudio();
                    voiceAudioStarted = false;
                    result["status"] = "passed";
                }
            }
            catch (Exception ex)
            {
                result["status"] = "failed";
                result["failure_stage"] = stage;
                result["error"] = stage + ": " + ex;
            }
            try { VoiceShutdown(); } catch (Exception) { }
            try { File.WriteAllText(resultPath, new JavaScriptSerializer().Serialize(result)); } catch (Exception) { }
            Application.Exit();
            await Task.CompletedTask;
        }

        // Wire-latency measurement through a real loopback path (physical
        // cable or virtual-cable routing). Device names come from
        // FLUXFORM_LOOPBACK_OUTPUT / FLUXFORM_LOOPBACK_INPUT because endpoint
        // topology is machine-local; absent configuration is an honest skip,
        // never a synthesized measurement.
        private async Task VoiceLoopbackTest(string resultPath)
        {
            var result = new Dictionary<string, object>();
            string tempRoot = Path.Combine(Path.GetTempPath(), "fluxform-loopback-" + Guid.NewGuid().ToString("N"));
            try
            {
                Environment.SetEnvironmentVariable("FLUXFORM_IDENTITY_STATE_ROOT", tempRoot);
                Directory.CreateDirectory(tempRoot);
                result["harness"] = "voice-loopback";
                string outputName = Environment.GetEnvironmentVariable("FLUXFORM_LOOPBACK_OUTPUT");
                string inputName = Environment.GetEnvironmentVariable("FLUXFORM_LOOPBACK_INPUT");
                if (string.IsNullOrEmpty(outputName) || string.IsNullOrEmpty(inputName))
                {
                    result["status"] = "skipped";
                    result["skip_reason"] = "set FLUXFORM_LOOPBACK_OUTPUT and FLUXFORM_LOOPBACK_INPUT to endpoint names forming a loopback path";
                }
                else if (!File.Exists(VoiceHostExe))
                {
                    result["status"] = "failed";
                    result["error"] = "voxtrix-host.exe is not built in this tree";
                }
                else
                {
                    VoiceEnsureHost();
                    voxtrix.Handshake();
                    var ack = voxtrix.Command(new Dictionary<string, object> {
                        { "cmd", "measure_loopback" },
                        { "output_device", outputName },
                        { "input_device", inputName },
                        { "duration_ms", 4000 },
                    }, 30000);
                    foreach (var kv in ack) if (kv.Key != "type" && kv.Key != "cmd") result[kv.Key] = kv.Value;
                    int matched = Convert.ToInt32(result.ContainsKey("clicks_matched") ? result["clicks_matched"] : 0);
                    int emitted = Convert.ToInt32(result.ContainsKey("clicks_emitted") ? result["clicks_emitted"] : 0);
                    if (emitted == 0) throw new InvalidOperationException("No clicks were emitted — output path never ran.");
                    if (matched == 0) throw new InvalidOperationException("Clicks were emitted but none returned — the loopback path is open or the input is not listening to the output.");
                    double median = Convert.ToDouble(result["latency_median_ms"]);
                    if (median < 0 || median > 900) throw new InvalidOperationException("Implausible wire latency " + median + " ms — measurement logic is broken.");
                    result["status"] = "passed";
                }
            }
            catch (Exception ex)
            {
                result["status"] = "failed";
                result["error"] = ex.ToString();
            }
            try { VoiceShutdown(); } catch (Exception) { }
            try { File.WriteAllText(resultPath, new JavaScriptSerializer().Serialize(result)); } catch (Exception) { }
            Application.Exit();
            await Task.CompletedTask;
        }

        // Deterministic speech-like fixture for calibration validation:
        // harmonic bursts with syllable envelopes over a low noise floor.
        // Not speech — just enough structure for level/dynamics analysis.
        private static string VoiceCalibWriteFixture(string directory)
        {
            int rate = 48000, seconds = 10;
            var random = new Random(42);
            int total = rate * seconds;
            var pcm = new short[total];
            var bursts = new System.Collections.Generic.List<double[]>();
            double t = 0;
            while (t < seconds - 0.5)
            {
                double on = 0.28 + random.NextDouble() * 0.08;
                double f0 = new[] { 110.0, 130.0, 150.0 }[random.Next(3)];
                bursts.Add(new[] { t, t + on, f0 });
                t += on + 0.18 + random.NextDouble() * 0.06;
                if (random.NextDouble() < 0.12) t += 0.5;
            }
            for (int k = 0; k < total; k++)
            {
                double x = (double)k / rate;
                double v = (random.NextDouble() * 2 - 1) * 0.0008;
                foreach (var b in bursts)
                {
                    if (x < b[0] || x > b[1]) continue;
                    double u = (x - b[0]) / (b[1] - b[0]);
                    double env = Math.Pow(Math.Sin(Math.PI * Math.Min(1.0, Math.Max(0.0, u))), 1.5);
                    double ph = 2 * Math.PI * b[2] * x;
                    v += env * 0.20 * (0.9 * Math.Sin(ph) + 0.5 * Math.Sin(2 * ph + 0.4)
                        + 0.28 * Math.Sin(3 * ph + 1.1) + 0.16 * Math.Sin(4 * ph + 2.0));
                }
                pcm[k] = (short)(Math.Max(-1.0, Math.Min(1.0, v)) * 32767);
            }
            string path = Path.Combine(directory, "calib-fixture.wav");
            using (var writer = new BinaryWriter(File.Create(path)))
            {
                int dataLen = pcm.Length * 2;
                writer.Write(System.Text.Encoding.ASCII.GetBytes("RIFF"));
                writer.Write(36 + dataLen);
                writer.Write(System.Text.Encoding.ASCII.GetBytes("WAVEfmt "));
                writer.Write(16); writer.Write((short)1); writer.Write((short)1);
                writer.Write(rate); writer.Write(rate * 2); writer.Write((short)2); writer.Write((short)16);
                writer.Write(System.Text.Encoding.ASCII.GetBytes("data"));
                writer.Write(dataLen);
                foreach (short sample in pcm) writer.Write(sample);
            }
            return path;
        }

        // Calibration end-to-end validation: WAV import path, result shape,
        // preview extraction, and the apply round-trip through the validated
        // acoustic patch channel. No microphone or engine session needed —
        // import is engine-independent by design.
        private async Task CalibrationTest(string resultPath)
        {
            var result = new Dictionary<string, object>();
            string tempRoot = Path.Combine(Path.GetTempPath(), "fluxform-calib-" + Guid.NewGuid().ToString("N"));
            try
            {
                Environment.SetEnvironmentVariable("FLUXFORM_IDENTITY_STATE_ROOT", tempRoot);
                Directory.CreateDirectory(tempRoot);
                result["harness"] = "calibration-test";
                if (!File.Exists(VoiceHostExe))
                {
                    result["status"] = "failed";
                    result["error"] = "voxtrix-host.exe is not built in this tree";
                }
                else
                {
                    string fixture = VoiceCalibWriteFixture(tempRoot);
                    VoiceEnsureHost();
                    voxtrix.Handshake();
                    voxtrix.CalibrateImport(fixture);
                    result["import_accepted"] = true;
                    var deadline = DateTime.UtcNow.AddMinutes(4);
                    string state = "idle";
                    Dictionary<string, object> calib = null;
                    while (DateTime.UtcNow < deadline)
                    {
                        await Task.Delay(1500);
                        voxtrix.RequestTelemetry();
                        await Task.Delay(300);
                        if (voiceTelemetry == null) continue;
                        state = voiceTelemetry.CalibState;
                        if (state == "ready") { calib = voiceTelemetry.CalibResult; break; }
                        if (state == "error") throw new InvalidOperationException("Calibration errored: " + voiceTelemetry.CalibError);
                    }
                    if (calib == null) throw new InvalidOperationException("Calibration did not finish within the deadline (last state: " + state + ").");
                    object lvObj;
                    if (!calib.TryGetValue("levels", out lvObj) || !(lvObj is Dictionary<string, object>))
                        throw new InvalidOperationException("Result carried no levels.");
                    var lv = (Dictionary<string, object>)lvObj;
                    double lufs = Convert.ToDouble(lv["integrated_lufs"]);
                    double activity = Convert.ToDouble(lv["activity_pct"]);
                    if (lufs < -60 || lufs > 0) throw new InvalidOperationException("Implausible loudness " + lufs);
                    if (activity < 20) throw new InvalidOperationException("Fixture activity measured too low: " + activity);
                    result["integrated_lufs"] = lufs;
                    result["activity_pct"] = activity;
                    object scoresObj;
                    int scores = 0;
                    if (calib.TryGetValue("scores", out scoresObj) && scoresObj is System.Collections.IEnumerable)
                        foreach (object unused in (System.Collections.IEnumerable)scoresObj) scores++;
                    if (scores != 5) throw new InvalidOperationException("Expected 5 scored candidates, got " + scores);
                    result["candidates_scored"] = scores;

                    // Preview extraction: host writes the files, shell reads
                    // them back — the wire never carries sample data.
                    for (int i = 0; i < 4; i++)
                    {
                        string previewPath = Path.Combine(tempRoot, "preview-" + i + ".wav");
                        var ack = voxtrix.CalibratePreview(i, previewPath);
                        if (!File.Exists(previewPath)) throw new InvalidOperationException("Preview " + i + " was not written.");
                        using (var reader = new BinaryReader(File.OpenRead(previewPath)))
                        {
                            if (reader.ReadBytes(4).Length != 4) throw new InvalidOperationException("Preview truncated.");
                        }
                        string head = System.Text.Encoding.ASCII.GetString(File.ReadAllBytes(previewPath), 0, 4);
                        if (head != "RIFF") throw new InvalidOperationException("Preview " + i + " is not a WAV.");
                        if (new FileInfo(previewPath).Length < 100000) throw new InvalidOperationException("Preview " + i + " too small.");
                    }
                    result["previews_valid"] = 4;

                    // Apply round-trip: the minimal chain is always present,
                    // so the apply path is validated independently of whether
                    // the fixture produced a recommendation.
                    object minimalObj;
                    if (!calib.TryGetValue("minimal", out minimalObj) || !(minimalObj is Dictionary<string, object>))
                        throw new InvalidOperationException("Result carried no minimal mastering chain.");
                    long revisionBefore = voiceTelemetry != null ? voiceTelemetry.ChainRevision : -1;
                    var applyAck = voxtrix.SetAcoustic(new Dictionary<string, object> { { "sonitrix", minimalObj } });
                    object desiredObj;
                    if (!applyAck.TryGetValue("desired", out desiredObj) || !(desiredObj is Dictionary<string, object>))
                        throw new InvalidOperationException("Apply ack carried no desired chain.");
                    var desired = (Dictionary<string, object>)desiredObj;
                    object sonitrixObj;
                    if (!desired.TryGetValue("sonitrix", out sonitrixObj) || !(sonitrixObj is Dictionary<string, object>))
                        throw new InvalidOperationException("Applied chain has no sonitrix mastering state.");
                    var sonitrix = (Dictionary<string, object>)sonitrixObj;
                    object enabledObj;
                    if (!sonitrix.TryGetValue("enabled", out enabledObj) || !(enabledObj is bool) || !(bool)enabledObj)
                        throw new InvalidOperationException("Applied mastering did not land enabled.");
                    result["apply_roundtrip"] = true;
                    result["recommendation_present"] = calib.ContainsKey("recommendation") && calib["recommendation"] != null;

                    // Offline A/B rehearsal: render the fixture through the
                    // current chain and verify the comparison artifacts.
                    string abDir = Path.Combine(tempRoot, "ab");
                    var abAck = voxtrix.RenderAb(fixture, abDir);
                    if (abAck == null || !abAck.ContainsKey("report"))
                        throw new InvalidOperationException("render_ab returned no report.");
                    foreach (string name in new[] { "ab_a_original.wav", "ab_b_processed.wav", "ab_b_matched.wav" })
                    {
                        string abPath = Path.Combine(abDir, name);
                        if (!File.Exists(abPath)) throw new InvalidOperationException("Missing A/B artifact " + name);
                        if (new FileInfo(abPath).Length < 100000) throw new InvalidOperationException("A/B artifact too small: " + name);
                        if (System.Text.Encoding.ASCII.GetString(File.ReadAllBytes(abPath), 0, 4) != "RIFF")
                            throw new InvalidOperationException("A/B artifact is not a WAV: " + name);
                    }
                    result["ab_rehearsal_valid"] = true;

                    // Cancel path: a second import followed by cancel leaves
                    // no half-applied state.
                    voxtrix.CalibrateImport(fixture);
                    await Task.Delay(1200);
                    voxtrix.CalibrateCancel();
                    await Task.Delay(600);
                    voxtrix.RequestTelemetry();
                    await Task.Delay(300);
                    if (voiceTelemetry != null && voiceTelemetry.CalibState == "evaluating")
                        throw new InvalidOperationException("Cancel did not stop evaluation.");
                    result["cancel_clean"] = true;
                    result["status"] = "passed";
                }
            }
            catch (Exception ex)
            {
                result["status"] = "failed";
                result["error"] = ex.ToString();
            }
            try { VoiceShutdown(); } catch (Exception) { }
            try { File.WriteAllText(resultPath, new JavaScriptSerializer().Serialize(result)); } catch (Exception) { }
            Application.Exit();
            await Task.CompletedTask;
        }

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
                    // SIGNALTRUTH: the production pump feeds the stage meters and
                    // timing histograms in synthetic mode exactly as in realtime,
                    // so this surface is validated here without hardware. The raw
                    // stage (post-resample input) and the total tick timer must
                    // both carry samples once the pump has run.
                    var truth = voiceTelemetry.Truth;
                    if (truth == null) throw new InvalidOperationException("Telemetry carried no signaltruth snapshot.");
                    if (truth.Stages.Length != 9) throw new InvalidOperationException("Signaltruth stage count changed without a client update.");
                    if (truth.Timings.Length != 9) throw new InvalidOperationException("Signaltruth timer count changed without a client update.");
                    if (truth.Stages[1].Samples == 0) throw new InvalidOperationException("Signaltruth raw stage carried no samples in a running synthetic session.");
                    if (truth.Timings[7].Samples == 0) throw new InvalidOperationException("Signaltruth total timer carried no samples in a running synthetic session.");
                    result["signaltruth_raw_samples"] = truth.Stages[1].Samples;
                    result["signaltruth_endpoint_rms_db"] = truth.Stages[5].RmsDb;
                    result["signaltruth_total_p50_us"] = truth.Timings[7].P50Us;
                    result["signaltruth_validated"] = true;

                    // Visual evidence of the SIGNALTRUTH panel itself, captured
                    // while the synthetic session is still running so the rows
                    // carry measured values rather than the idle presentation.
                    if (!sheetOpen) ToggleSheet();
                    voiceTuningSimple = false;
                    RebuildVoiceTuning(false);
                    await Task.Delay(250);
                    if (voiceTruth != null && !voiceTruth.IsDisposed)
                        voiceTuningScroll.ScrollTo(Math.Max(0, voiceTruth.Top - Ui.S(30)));
                    await Task.Delay(250);
                    result["signaltruth_shot"] = ResonanceShot(Path.Combine(shotDir, "voice-signaltruth.png"));
                    voiceTuningSimple = true;
                    RebuildVoiceTuning(false);

                    // Privacy-cut reset regression: ending the visual session
                    // clears the session cut, but the native voice host owns
                    // the actual mute bit.  The reset path must push that
                    // cleared state or the UI and the transmitted audio diverge.
                    double unmutedRms = voiceTelemetry.OutputRmsDb;
                    if (unmutedRms <= -60)
                        throw new InvalidOperationException("Synthetic acoustic output was not audible before the privacy-cut reset proof.");
                    privacyCut = true;
                    VoiceApplyLive();
                    await Task.Delay(500);
                    voxtrix.RequestTelemetry();
                    await Task.Delay(300);
                    double cutRms = voiceTelemetry.OutputRmsDb;
                    if (cutRms > -60)
                        throw new InvalidOperationException("Privacy cut left audible synthetic voice output at " + cutRms + " dB.");
                    if (!voiceOutputChip.Text.StartsWith("Privacy cut", StringComparison.Ordinal) ||
                        !voiceChip.Text.Contains("Ctrl+M") || voiceRouteLive)
                        throw new InvalidOperationException("Voice Studio reported delivery during a privacy cut.");
                    result["privacy_cut_ui"] = voiceOutputChip.Text;
                    ResetPrivacyCutForVisualSessionStop();
                    await Task.Delay(500);
                    voxtrix.RequestTelemetry();
                    await Task.Delay(300);
                    double resetRms = voiceTelemetry.OutputRmsDb;
                    if (privacyCut || resetRms <= -60)
                        throw new InvalidOperationException("Visual-session privacy-cut reset did not restore synthetic voice output (rms " + resetRms + " dB).");
                    result["privacy_cut_output_rms_db"] = cutRms;
                    result["privacy_cut_reset_output_rms_db"] = resetRms;
                    result["privacy_cut_reset_validated"] = true;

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

                    voiceOutputMute = true;
                    privacyCut = false;
                    voiceSynthetic = true;
                    VoiceStartAcoustic();
                    if (!voiceAudioStarted) throw new InvalidOperationException("Pre-start muted acoustic session did not start.");
                    await Task.Delay(700);
                    voxtrix.RequestTelemetry();
                    await Task.Delay(300);
                    if (voiceTelemetry == null || !voiceTelemetry.OutputMute || voiceTelemetry.OutputRmsDb > -60)
                        throw new InvalidOperationException("Pre-start output mute was not effective in the synthetic acoustic session.");
                    if (voiceOutputChip.Text != "Program output muted" || voiceRouteLive)
                        throw new InvalidOperationException("Muted voice was presented as active output.");
                    result["prestart_mute_ui"] = voiceOutputChip.Text;
                    result["prestart_mute_output_rms_db"] = voiceTelemetry.OutputRmsDb;
                    voiceOutputMute = false;
                    VoiceApplyLive();
                    await Task.Delay(500);
                    voxtrix.RequestTelemetry();
                    await Task.Delay(300);
                    if (voiceTelemetry == null || voiceTelemetry.OutputMute || voiceTelemetry.OutputRmsDb <= -60)
                        throw new InvalidOperationException("Synthetic acoustic output did not recover after clearing the pre-start mute.");
                    voxtrix.StopAudio();
                    voiceAudioStarted = false;
                    result["prestart_mute_validated"] = true;

                    privacyCut = true;
                    VoiceStartAcoustic();
                    if (!voiceAudioStarted) throw new InvalidOperationException("Pre-start privacy-cut acoustic session did not start.");
                    await Task.Delay(700);
                    voxtrix.RequestTelemetry();
                    await Task.Delay(300);
                    if (voiceTelemetry == null || !voiceTelemetry.OutputMute || voiceTelemetry.OutputRmsDb > -60)
                        throw new InvalidOperationException("Pre-start privacy cut was not effective in the synthetic acoustic session.");
                    result["prestart_privacy_cut_output_rms_db"] = voiceTelemetry.OutputRmsDb;
                    ResetPrivacyCutForVisualSessionStop();
                    await Task.Delay(500);
                    voxtrix.RequestTelemetry();
                    await Task.Delay(300);
                    if (voiceTelemetry == null || voiceTelemetry.OutputMute || voiceTelemetry.OutputRmsDb <= -60)
                        throw new InvalidOperationException("Synthetic acoustic output did not recover after the pre-start privacy-cut reset.");
                    voxtrix.StopAudio();
                    voiceAudioStarted = false;
                    result["prestart_privacy_cut_validated"] = true;

                    // Privacy audit log integration proof: the watcher must
                    // record operator-visible protection transitions exactly
                    // as telemetry observes them. Two mute toggles are driven
                    // here purely so the log has a known sequence to assert.
                    voiceOutputMute = true;
                    voxtrix.RequestTelemetry();
                    await Task.Delay(500);
                    voiceOutputMute = false;
                    voxtrix.RequestTelemetry();
                    await Task.Delay(500);
                    string auditDir = VoiceAudit.DirectoryPath;
                    string pidTag = "-" + System.Diagnostics.Process.GetCurrentProcess().Id.ToString(CultureInfo.InvariantCulture) + ".jsonl";
                    string auditFile = null;
                    if (auditDir != null && Directory.Exists(auditDir))
                        foreach (string candidate in Directory.GetFiles(auditDir, "voice-audit-*" + pidTag))
                            auditFile = candidate;
                    if (auditFile == null) throw new InvalidOperationException("Voice audit log was not written for this session.");
                    // The writer is still open in this process. Windows sharing
                    // is bidirectional: the reader's own share mode must permit
                    // the writer's access too, so FileShare.ReadWrite is
                    // required even though only lines are read.
                    string[] auditLines;
                    using (var auditStream = new FileStream(auditFile, FileMode.Open, FileAccess.Read, FileShare.ReadWrite))
                    using (var auditReader = new StreamReader(auditStream))
                    {
                        var rows = new System.Collections.Generic.List<string>();
                        string row;
                        while ((row = auditReader.ReadLine()) != null) rows.Add(row);
                        auditLines = rows.ToArray();
                    }
                    bool muteOn = false, muteOff = false, opened = false, cutReset = false;
                    int onAt = -1, offAt = -1;
                    for (int lineIndex = 0; lineIndex < auditLines.Length; lineIndex++)
                    {
                        if (auditLines[lineIndex].Contains("\"ev\":\"log_opened\"")) opened = true;
                        if (auditLines[lineIndex].Contains("\"ev\":\"output_mute_on\"")) { muteOn = true; if (onAt < 0) onAt = lineIndex; }
                        if (auditLines[lineIndex].Contains("\"ev\":\"output_mute_off\"")) { muteOff = true; if (offAt < 0) offAt = lineIndex; }
                        if (auditLines[lineIndex].Contains("\"ev\":\"privacy_cut_reset\"")) cutReset = true;
                    }
                    if (!opened) throw new InvalidOperationException("Voice audit log is missing its schema header.");
                    if (!muteOn || !muteOff || onAt >= offAt)
                        throw new InvalidOperationException("Voice audit watcher did not record the mute transition sequence in order.");
                    if (!cutReset)
                        throw new InvalidOperationException("Voice audit log did not record the visual-session privacy-cut reset.");
                    result["audit_log_validated"] = true;
                    result["audit_log_events"] = auditLines.Length;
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
                    voiceSyncClicksActive = false;
                }
            }
            catch (Exception) { }
            VoiceAudit.Log("session_end");
            VoiceAudit.Close();
        }

        // Card variant whose body label is returned so telemetry can update it
        // in place (SurfaceCard captures immutable body text by design).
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
                VoiceAudit.Log("tap_capture_started", "tap", tap);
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
                        continue;
                    }
                    if (status.State == "saved")
                    {
                        string saved = string.IsNullOrEmpty(status.Detail) ? path : status.Detail;
                        VoiceAudit.Log("tap_capture_saved", "tap", tap);
                        SetStatus(label + " saved locally. Original and converted WAVs can be compared without exposing the original to the transmission endpoint.", false);
                        return;
                    }
                    string detail = string.IsNullOrEmpty(status.Detail) ? status.State : status.Detail;
                    SetStatus(label + " did not complete: " + detail, true);
                    return;
                }
                SetStatus(label + " timed out while recording.", true);
            }
            catch (Exception error)
            {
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
    }
}
