using System;
using System.Collections.Generic;
using System.Drawing;
using System.Globalization;
using System.IO;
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
                { "core", VoiceCore },
                { "addon_problem", VoiceAddonProblem() },
                { "runtime_problem", VoiceRuntimeProblem() }
            };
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
                voiceNeuralValue.Text = !t.NeuralActive ? "Conversion inactive." :
                    t.NeuralState == "ready" ? "Converting  •  neural worker ready" :
                    t.NeuralState == "starting" ? (t.NeuralLoadStep > 0 ?
                        "Model loading, stage " + t.NeuralLoadStep + " of " + t.NeuralLoadSteps + " — voice path silent (fail-closed)" :
                        "Model loading — voice path silent (fail-closed)") :
                    t.NeuralState == "failed" ? "CONVERSION FAILED — output silent (fail-closed)" :
                    t.NeuralState;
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
                if (voxtrix != null && voxtrix.IsRunning)
                {
                    try { voxtrix.RequestTelemetry(); } catch (InvalidOperationException) { }
                }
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

        private string VoiceRuntimeProblem()
        {
            string addonProblem = VoiceAddonProblem();
            if (addonProblem != null) return addonProblem;
            if (!File.Exists(VoiceHostExe)) return "The VOXTRIX native host is incomplete or missing: " + VoiceHostExe + ". Reinstall the optional voice add-on.";
            if (!File.Exists(VoicePython)) return "The isolated VOXTRIX Python runtime is missing or not portable: " + VoicePython + ". Reinstall the optional voice add-on.";
            if (!File.Exists(VoiceWorker)) return "The VOXTRIX inference worker is missing: " + VoiceWorker + ". Reinstall the optional voice add-on.";
            if (!File.Exists(Path.Combine(VoiceRoot, "worker", "model_security.py")))
                return "The VOXTRIX worker fileset is incomplete: model_security.py is missing. Reinstall the complete optional voice add-on.";
            if (!Directory.Exists(VoiceCore)) return "The vendored RVC core is missing: " + VoiceCore + ". Reinstall the optional voice add-on.";
            if (!File.Exists(Path.Combine(VoiceCore, "assets", "hubert_base", "pytorch_model.bin")) ||
                !File.Exists(Path.Combine(VoiceCore, "assets", "rmvpe", "rmvpe.pt")))
                return "The VOXTRIX voice inference assets are incomplete. HuBERT and RMVPE assets must come from the matching optional add-on.";
            return null;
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

        private void VoiceStartConversion()
        {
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
                    VoiceEnsureHost();
                    if (!voxtrixHandshakeDone)
                    {
                        voxtrix.Handshake();
                        voxtrixHandshakeDone = true;
                    }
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
                    voxtrix.SetChain(voiceNoiseSuppress, voiceOutputDelayMs, voiceEchoCancel);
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
                if (!string.IsNullOrEmpty(model) && File.Exists(model))
                {
                    Directory.CreateDirectory(tempIdentityRoot);
                    voiceModelPath = model;
                    voiceIndexPath = null;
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
                    voxtrix.Configure(VoicePython, VoiceWorker, VoiceCore, model,
                        null, VoiceCurrentParams(), voiceBlockMs, voiceCrossfadeMs, voiceExtraMs, 1337, voiceLatencyBlocks);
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

                    bool ready = await waitReady(150);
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
                    bool restartReady = await waitReady(150);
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
                    var status = await Task.Run(delegate { return voxtrix.GetTapStatus(); });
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
                (!string.IsNullOrEmpty(voiceModelPath) && File.Exists(voiceModelPath) ? "[x] Authorized RVC model selected\n" : "[ ] Choose an authorized user-supplied .pth model\n") +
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
            hints.SetToolTip(modelBox, "Path to a user-supplied RVC v2 voice model (.pth). Models are never bundled with FLUXFORM.");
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
            clickStop.Click += delegate
            {
                try
                {
                    lock (voiceHostLock)
                    {
                        if (voxtrix != null && voxtrix.IsRunning) voxtrix.SyncClick(false);
                    }
                }
                catch (Exception) { }
            };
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
