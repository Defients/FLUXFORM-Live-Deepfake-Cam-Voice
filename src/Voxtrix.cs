using System;
using System.Collections.Generic;
using System.Diagnostics;
using System.IO;
using System.Text;
using System.Threading;
using System.Threading.Tasks;
using System.Web.Script.Serialization;

namespace Fluxform
{
    // VOXTRIX voice-conversion host client (ADR-002).
    //
    // The shell owns exactly one native process, voxtrix-host.exe, and speaks
    // JSON-lines over stdin/stdout. Audio never crosses this channel: only
    // lifecycle, voice parameters, and telemetry. The native side is fail-closed
    // — any conversion failure produces silence rather than raw microphone
    // passthrough — and this client mirrors that contract: callers must treat
    // any host death as "voice output silent" and never attempt their own
    // audio fallback.
    internal sealed class VoxtrixHost : IDisposable
    {
        public const int ProtocolVersion = 1;

        internal sealed class VoiceParams
        {
            public double Pitch = 0.0;
            public double Formant = 0.0;
            public double IndexRate = 0.0;
            public double RmsMix = 0.5;
            public double Threshold = -60.0;
            public int F0Method = 0;
        }

        internal sealed class Telemetry
        {
            public bool Running;
            public string Mode = "idle";
            public string EngineState = "unknown";
            public string EngineError;
            public bool NeuralActive;
            public string NeuralState = "inactive";
            public double NeuralInferMs;
            public long NeuralBlocks;
            public long NeuralUnderruns;
            public int NeuralLoadStep;
            public int NeuralLoadSteps = 6;
            public string NeuralLoadDetail = "";
            public long InputOverflows;
            public long OutputUnderflows;
            public bool FailClosed = true;
            public double InputRmsDb = -100.0;
            public double OutputRmsDb = -100.0;
            public double InputPeakDb = -100.0;
            public double OutputPeakDb = -100.0;
            public double ProcAvgUs;
            public double OutputDelayMs;
            public bool NoiseSuppress;
            public string ResonantMode = "legacy";
            public bool AcousticBypass;
            public bool OutputMute;
            public long ChainRevision;
            public double Realism = 0.5;
            public double Wet;
            public bool CodecPreview;
            public bool MonitorEnabled;
            public bool MonitorMuted;
            public double VoiceLatencyMs = -1.0; // -1 = unavailable (not ready)
            public long WorkerRestarts;
            public DateTime ReceivedUtc = DateTime.UtcNow;
        }

        private readonly JavaScriptSerializer json = new JavaScriptSerializer();
        private readonly object writeLock = new object();
        private readonly object pendingLock = new object();
        private readonly Dictionary<string, Action<Dictionary<string, object>>> pending =
            new Dictionary<string, Action<Dictionary<string, object>>>(StringComparer.OrdinalIgnoreCase);
        private readonly List<string> diagnosticTail = new List<string>();
        private Process child;
        private Task reader;
        private volatile bool stopping;
        private string lastDiagnostic;

        public event Action<Telemetry> TelemetryReceived;

        public bool IsRunning
        {
            get { return child != null && !child.HasExited; }
        }

        public string[] Diagnostics
        {
            get { lock (diagnosticTail) return diagnosticTail.ToArray(); }
        }

        // Launch the host process. Mirrors Engine.cs conventions: no shell,
        // hidden window, redirected stdio, stderr captured into a small tail.
        public void Start(string hostExePath)
        {
            if (IsRunning) throw new InvalidOperationException("VOXTRIX host already running.");
            if (!File.Exists(hostExePath)) throw new FileNotFoundException("voxtrix-host.exe not found.", hostExePath);
            stopping = false;
            ProcessStartInfo start = new ProcessStartInfo
            {
                FileName = hostExePath,
                WorkingDirectory = Path.GetDirectoryName(hostExePath),
                UseShellExecute = false,
                CreateNoWindow = true,
                RedirectStandardInput = true,
                RedirectStandardOutput = true,
                RedirectStandardError = true
            };
            child = new Process { StartInfo = start, EnableRaisingEvents = true };
            try
            {
                if (!child.Start())
                    throw new InvalidOperationException("The VOXTRIX host process did not start.");
                child.ErrorDataReceived += ReadDiagnostic;
                child.BeginErrorReadLine();
                reader = Task.Run((Action)Read);
            }
            catch
            {
                try { if (!child.HasExited) child.Kill(); }
                catch (InvalidOperationException) { }
                child.Dispose();
                child = null;
                throw;
            }
        }

        private void ReadDiagnostic(object sender, DataReceivedEventArgs args)
        {
            if (string.IsNullOrWhiteSpace(args.Data)) return;
            if (args.Data == lastDiagnostic) return;
            lastDiagnostic = args.Data;
            lock (diagnosticTail)
            {
                if (diagnosticTail.Count == 40) diagnosticTail.RemoveAt(0);
                diagnosticTail.Add(args.Data);
            }
        }

        private void Read()
        {
            // Dispose nulls the child field; capture it once so the read loop
            // can never dereference null while a concurrent Dispose unwinds.
            var process = child;
            if (process == null) return;
            try
            {
                string line;
                while (!stopping && (line = process.StandardOutput.ReadLine()) != null)
                {
                    Dictionary<string, object> message;
                    try
                    {
                        message = json.Deserialize<Dictionary<string, object> >(line);
                    }
                    catch (ArgumentException) { continue; }
                    catch (InvalidOperationException) { continue; }
                    if (message == null) continue;
                    string type = message.ContainsKey("type") ? Convert.ToString(message["type"]) : "";
                    if (type == "telemetry")
                    {
                        Action<Telemetry> handler = TelemetryReceived;
                        if (handler != null) handler(ParseTelemetry(message));
                        continue;
                    }
                    string cmd = message.ContainsKey("cmd") ? Convert.ToString(message["cmd"]) : "";
                    Action<Dictionary<string, object> > waiter = null;
                    lock (pendingLock)
                    {
                        if (cmd.Length != 0 && pending.TryGetValue(cmd, out waiter))
                            pending.Remove(cmd);
                    }
                    if (waiter != null) waiter(message);
                }
            }
            catch (InvalidOperationException) { }
            catch (IOException) { }
        }

        private static Telemetry ParseTelemetry(Dictionary<string, object> m)
        {
            Telemetry t = new Telemetry();
            if (m.ContainsKey("running")) t.Running = Convert.ToBoolean(m["running"]);
            if (m.ContainsKey("mode")) t.Mode = Convert.ToString(m["mode"]);
            if (m.ContainsKey("engine_state")) t.EngineState = Convert.ToString(m["engine_state"]);
            if (m.ContainsKey("engine_error") && m["engine_error"] != null) t.EngineError = Convert.ToString(m["engine_error"]);
            if (m.ContainsKey("input_overflows")) t.InputOverflows = Convert.ToInt64(m["input_overflows"]);
            if (m.ContainsKey("output_underflows")) t.OutputUnderflows = Convert.ToInt64(m["output_underflows"]);
            if (m.ContainsKey("fail_closed")) t.FailClosed = Convert.ToBoolean(m["fail_closed"]);
            if (m.ContainsKey("neural") && m["neural"] is Dictionary<string, object>)
            {
                Dictionary<string, object> n = (Dictionary<string, object>)m["neural"];
                if (n.ContainsKey("active")) t.NeuralActive = Convert.ToBoolean(n["active"]);
                if (n.ContainsKey("state_text")) t.NeuralState = Convert.ToString(n["state_text"]);
                if (n.ContainsKey("infer_ms")) t.NeuralInferMs = Convert.ToDouble(n["infer_ms"]);
                if (n.ContainsKey("converted_blocks")) t.NeuralBlocks = Convert.ToInt64(n["converted_blocks"]);
                if (n.ContainsKey("output_underruns")) t.NeuralUnderruns = Convert.ToInt64(n["output_underruns"]);
                if (n.ContainsKey("load_step")) t.NeuralLoadStep = Convert.ToInt32(n["load_step"]);
                if (n.ContainsKey("load_steps")) t.NeuralLoadSteps = Math.Max(1, Convert.ToInt32(n["load_steps"]));
                if (n.ContainsKey("load_detail") && n["load_detail"] != null) t.NeuralLoadDetail = Convert.ToString(n["load_detail"]);
            }
            if (m.ContainsKey("input_rms_db")) t.InputRmsDb = Convert.ToDouble(m["input_rms_db"]);
            if (m.ContainsKey("output_rms_db")) t.OutputRmsDb = Convert.ToDouble(m["output_rms_db"]);
            if (m.ContainsKey("input_peak_db")) t.InputPeakDb = Convert.ToDouble(m["input_peak_db"]);
            if (m.ContainsKey("output_peak_db")) t.OutputPeakDb = Convert.ToDouble(m["output_peak_db"]);
            if (m.ContainsKey("proc_avg_us")) t.ProcAvgUs = Convert.ToDouble(m["proc_avg_us"]);
            if (m.ContainsKey("output_delay_ms")) t.OutputDelayMs = Convert.ToDouble(m["output_delay_ms"]);
            if (m.ContainsKey("noise_suppress")) t.NoiseSuppress = Convert.ToBoolean(m["noise_suppress"]);
            if (m.ContainsKey("resonant_mode")) t.ResonantMode = Convert.ToString(m["resonant_mode"]);
            if (m.ContainsKey("acoustic_bypass")) t.AcousticBypass = Convert.ToBoolean(m["acoustic_bypass"]);
            if (m.ContainsKey("output_mute")) t.OutputMute = Convert.ToBoolean(m["output_mute"]);
            if (m.ContainsKey("chain_revision")) t.ChainRevision = Convert.ToInt64(m["chain_revision"]);
            if (m.ContainsKey("realism")) t.Realism = Convert.ToDouble(m["realism"]);
            if (m.ContainsKey("wet")) t.Wet = Convert.ToDouble(m["wet"]);
            if (m.ContainsKey("codec_preview")) t.CodecPreview = Convert.ToBoolean(m["codec_preview"]);
            if (m.ContainsKey("worker_restarts")) t.WorkerRestarts = Convert.ToInt64(m["worker_restarts"]);
            if (m.ContainsKey("voice_latency_ms") && m["voice_latency_ms"] != null)
                t.VoiceLatencyMs = Convert.ToDouble(m["voice_latency_ms"]);
            if (m.ContainsKey("monitor") && m["monitor"] is Dictionary<string, object>)
            {
                Dictionary<string, object> mon = (Dictionary<string, object>)m["monitor"];
                if (mon.ContainsKey("enabled")) t.MonitorEnabled = Convert.ToBoolean(mon["enabled"]);
                if (mon.ContainsKey("muted")) t.MonitorMuted = Convert.ToBoolean(mon["muted"]);
            }
            return t;
        }

        private void Send(Dictionary<string, object> message)
        {
            if (!IsRunning) throw new InvalidOperationException("VOXTRIX host is not running.");
            lock (writeLock)
            {
                child.StandardInput.WriteLine(json.Serialize(message));
                child.StandardInput.Flush();
            }
        }

        // Send a command and wait for its ack/error with a bounded timeout.
        // Throws on protocol error or timeout so callers fail visibly.
        public Dictionary<string, object> Command(Dictionary<string, object> message, int timeoutMs)
        {
            string cmd = Convert.ToString(message["cmd"]);
            ManualResetEventSlim done = new ManualResetEventSlim(false);
            Dictionary<string, object> result = null;
            lock (pendingLock)
            {
                if (pending.ContainsKey(cmd))
                    throw new InvalidOperationException("Command already in flight: " + cmd);
                pending[cmd] = delegate(Dictionary<string, object> response)
                {
                    result = response;
                    done.Set();
                };
            }
            try
            {
                Send(message);
                if (!done.Wait(timeoutMs))
                    throw new TimeoutException("VOXTRIX host did not answer '" + cmd + "' within " + timeoutMs + " ms.");
                string type = result.ContainsKey("type") ? Convert.ToString(result["type"]) : "";
                if (type == "error")
                    throw new InvalidOperationException("VOXTRIX host rejected '" + cmd + "': " +
                        (result.ContainsKey("message") ? Convert.ToString(result["message"]) : "unknown"));
                return result;
            }
            finally
            {
                lock (pendingLock) pending.Remove(cmd);
            }
        }

        private static Dictionary<string, object> NewCommand(string cmd)
        {
            Dictionary<string, object> m = new Dictionary<string, object>();
            m["cmd"] = cmd;
            return m;
        }

        public void Handshake()
        {
            Dictionary<string, object> m = NewCommand("handshake");
            m["protocol_version"] = ProtocolVersion;
            Command(m, 10000);
        }

        public void Ping()
        {
            Send(NewCommand("ping"));
        }

        // Configure the neural conversion path. Paths must point at the isolated
        // Python 3.12 runtime, the vendored worker, the vendored rvc_core tree,
        // and the selected voice model (the reviewed bundled starter or a user file).
        public void Configure(string python, string worker, string core, string model,
            string index, VoiceParams voice, double blockMs, double crossfadeMs, double extraMs, int seed,
            int latencyBlocks = 2)
        {
            Dictionary<string, object> m = NewCommand("configure");
            m["python"] = python;
            m["worker"] = worker;
            m["core"] = core;
            m["model"] = model;
            m["index"] = index ?? "";
            m["pitch"] = voice.Pitch;
            m["formant"] = voice.Formant;
            m["index_rate"] = voice.IndexRate;
            m["rms_mix"] = voice.RmsMix;
            m["threshold"] = voice.Threshold;
            m["f0_method"] = voice.F0Method;
            m["block_ms"] = blockMs;
            m["crossfade_ms"] = crossfadeMs;
            m["extra_ms"] = extraMs;
            m["seed"] = seed;
            m["latency_blocks"] = latencyBlocks;
            Command(m, 10000);
        }

        // synthetic=true runs the production pump and neural conversion against a
        // generated voice-like source with no physical devices; used for validation
        // where capture endpoints are unavailable.
        public void StartAudio(bool synthetic, string inputDevice, string outputDevice)
        {
            StartAudio(synthetic, false, inputDevice, outputDevice);
        }

        // acousticOnly starts the native chain without a Python worker or model.
        // It is an explicit choice. Neural failure never falls through to this path.
        public void StartAudio(bool synthetic, bool acousticOnly, string inputDevice, string outputDevice)
        {
            Dictionary<string, object> m = NewCommand("start");
            m["synthetic"] = synthetic;
            m["acoustic_only"] = acousticOnly;
            if (!string.IsNullOrEmpty(inputDevice)) m["input_device"] = inputDevice;
            if (!string.IsNullOrEmpty(outputDevice)) m["output_device"] = outputDevice;
            Command(m, 30000);
        }

        public void StopAudio()
        {
            Command(NewCommand("stop"), 15000);
        }

        // Live retune: applies at the next conversion block boundary, no restart.
        public void SetVoice(VoiceParams voice)
        {
            Dictionary<string, object> m = NewCommand("set_voice");
            m["pitch"] = voice.Pitch;
            m["formant"] = voice.Formant;
            m["index_rate"] = voice.IndexRate;
            m["rms_mix"] = voice.RmsMix;
            m["threshold"] = voice.Threshold;
            m["f0_method"] = voice.F0Method;
            Command(m, 5000);
        }

        internal sealed class DeviceInfo
        {
            public string Id = "";
            public string Name = "";
            public bool IsDefault;
            public override string ToString() { return Name + (IsDefault ? "  (system default)" : ""); }
        }

        internal sealed class TapStatus
        {
            public string State = "idle";
            public long Frames;
            public string Detail;
        }

        // Enumerate audio endpoints through the native host. Read-only query —
        // works even where capture endpoints are access-denied.
        public void ListDevices(out DeviceInfo[] inputs, out DeviceInfo[] outputs)
        {
            Dictionary<string, object> response = Command(NewCommand("list_devices"), 10000);
            inputs = ParseDevices(response, "inputs");
            outputs = ParseDevices(response, "outputs");
        }

        private static DeviceInfo[] ParseDevices(Dictionary<string, object> response, string key)
        {
            var list = new System.Collections.Generic.List<DeviceInfo>();
            if (!response.ContainsKey(key)) return list.ToArray();
            // JavaScriptSerializer yields System.Collections.ArrayList for JSON
            // arrays, never object[] — a typed cast here silently drops every row.
            System.Collections.IEnumerable rows = response[key] as System.Collections.IEnumerable;
            if (rows == null) return list.ToArray();
            foreach (object row in rows)
            {
                Dictionary<string, object> d = row as Dictionary<string, object>;
                if (d == null) continue;
                var info = new DeviceInfo();
                if (d.ContainsKey("id")) info.Id = Convert.ToString(d["id"]);
                if (d.ContainsKey("name")) info.Name = Convert.ToString(d["name"]);
                if (d.ContainsKey("is_default")) info.IsDefault = Convert.ToBoolean(d["is_default"]);
                list.Add(info);
            }
            return list.ToArray();
        }

        // Partial input-conditioning/alignment update. Null leaves the value unchanged.
        public void SetChain(bool? noiseSuppress, double? outputDelayMs, bool? echoCancel)
        {
            Dictionary<string, object> m = NewCommand("set_chain");
            if (noiseSuppress.HasValue) m["noise_suppress"] = noiseSuppress.Value;
            if (outputDelayMs.HasValue) m["output_delay_ms"] = outputDelayMs.Value;
            if (echoCancel.HasValue) m["echo_cancel"] = echoCancel.Value;
            Command(m, 5000);
        }

        // Partial acoustic contract update. The host validates before publish and
        // returns the accepted revision plus desired, published and effective state.
        public Dictionary<string, object> SetAcoustic(Dictionary<string, object> patch)
        {
            Dictionary<string, object> m = NewCommand("set_chain");
            if (patch != null)
                foreach (var pair in patch) m[pair.Key] = pair.Value;
            return Command(m, 5000);
        }

        public Dictionary<string, object> GetChain()
        {
            return Command(NewCommand("get_chain"), 5000);
        }

        public Dictionary<string, object> ApplyAcousticProfile(string id)
        {
            Dictionary<string, object> m = NewCommand("apply_profile");
            m["id"] = id;
            return Command(m, 5000);
        }

        public Dictionary<string, object> ApplyAcousticPreset(Dictionary<string, object> preset)
        {
            Dictionary<string, object> m = NewCommand("apply_preset");
            m["preset"] = preset;
            return Command(m, 5000);
        }

        public Dictionary<string, object> ValidateAcousticPreset(Dictionary<string, object> preset)
        {
            Dictionary<string, object> m = NewCommand("validate_preset");
            m["preset"] = preset;
            return Command(m, 5000);
        }

        public Dictionary<string, object> ResetAcoustics()
        {
            return Command(NewCommand("reset_acoustics"), 5000);
        }

        // Isolated Opus audition. The host copies monitor PCM; transmit is unchanged.
        public void SetCodecPreview(bool enabled, int bitrate, bool mono)
        {
            Dictionary<string, object> m = NewCommand("set_preview");
            m["enabled"] = enabled;
            m["bitrate"] = bitrate;
            m["mono"] = mono;
            m["tap"] = enabled ? "remote" : "direct";
            m["spectrum"] = false;
            Command(m, 5000);
        }

        // Monitor branch (hear the converted voice on a second output).
        // Realtime mode only — the host rejects it while synthetic.
        public void SetMonitor(bool enabled, string device, double gainDb, bool muted)
        {
            Dictionary<string, object> m = NewCommand("set_monitor");
            m["enabled"] = enabled;
            if (!string.IsNullOrEmpty(device)) m["device"] = device;
            m["gain_db"] = gainDb;
            m["muted"] = muted;
            Command(m, 5000);
        }

        // Sync-test click train: one sharp burst per second through the main
        // output, upstream of the alignment delay. Realtime mode only.
        public void SyncClick(bool armed)
        {
            Dictionary<string, object> m = NewCommand("sync_click");
            m["enabled"] = armed;
            Command(m, 5000);
        }

        // Start a bounded five-second local A/B capture. Use "raw" for the
        // isolated original microphone signal and "endpoint" for the converted
        // transmission endpoint. The comparison signal never enters the
        // transmission path; it is only written to the selected local WAV.
        public void StartTap(string tap, string path)
        {
            Dictionary<string, object> m = NewCommand("start_tap");
            m["tap"] = tap;
            m["path"] = path;
            Command(m, 5000);
        }

        public void CancelTap()
        {
            Command(NewCommand("cancel_tap"), 5000);
        }

        public TapStatus GetTapStatus()
        {
            Dictionary<string, object> response = Command(NewCommand("tap_status"), 5000);
            var status = new TapStatus();
            if (response.ContainsKey("state")) status.State = Convert.ToString(response["state"]);
            if (response.ContainsKey("frames")) status.Frames = Convert.ToInt64(response["frames"]);
            if (response.ContainsKey("detail") && response["detail"] != null) status.Detail = Convert.ToString(response["detail"]);
            return status;
        }

        public void RequestTelemetry()
        {
            Send(NewCommand("get_telemetry"));
        }

        public void Dispose()
        {
            stopping = true;
            Process snapshot = child;
            if (snapshot != null && !snapshot.HasExited)
            {
                try
                {
                    Dictionary<string, object> m = NewCommand("shutdown");
                    Send(m);
                    if (!snapshot.WaitForExit(8000))
                        snapshot.Kill();
                }
                catch (InvalidOperationException) { }
                catch (IOException) { }
            }
            child = null;
            if (snapshot != null) snapshot.Dispose();
        }
    }
}
