using System;
using System.Collections.Generic;
using System.Diagnostics;
using System.Globalization;
using System.IO;
using System.Text;
using System.Text.RegularExpressions;
using System.Threading;
using System.Threading.Tasks;
using System.Web.Script.Serialization;

namespace Fluxform
{
    // Differentiated output policies for transient tracking loss. Strict
    // blacks out immediately; Balanced holds only inside the frame's own 300 ms
    // capture deadline; Continuity explicitly relaxes that invariant up to
    // continuityHoldMs for the last verified frame only. Persistent is the
    // explicit unbounded opt-in: it retains that same verified frame until
    // tracking recovers or a hard invalidation clears it. Passthrough is the
    // explicit live-camera opt-in: fresh unmodified camera frames continue only
    // while both worker and shell policy allow them.
    // Adaptive is the hybrid opt-in: the worker passes fresh unmodified camera
    // frames through only while its per-frame detector proves zero faces in frame
    // (and only after one verified transformation has proven the detector alive);
    // a detected-but-unverified face falls back to the same unbounded verified-frame
    // hold as Persistent, and hard invalidation still clears.  Its residual leak
    // surface — detector false negatives — is narrower than Passthrough's, which
    // passes the camera during any tracking loss regardless of face presence.
    internal enum OutputPolicy { Strict, Balanced, Continuity, Persistent, Passthrough, Adaptive }

    // Holdable worker states: the single authoritative classification shared
    // by the Engine reader thread, Engine.SetOutputPolicy and the Studio hold
    // path.  A state on this list means the last verified frame may be held
    // under the active output policy instead of blacking immediately; anything
    // else is a hard black.  Keeping one list is what makes "a missing hold
    // list turns a Persistent hold into a black" structurally impossible —
    // the worker-side refusal reasons ("Multiple faces in frame" joins the
    // generic unverified state) are classification-only and never relax what
    // counts as a verified frame.
    internal static class HoldableState
    {
        internal static readonly string[] All = {
            "Tracking lost", "No verified face replacement", "Multiple faces in frame",
            "Stale camera frame", "Waiting for CAMTRIX" };

        internal static bool Is(string state)
        {
            for (int i = 0; i < All.Length; i++)
                if (All[i] == state) return true;
            return false;
        }

        internal static bool IsCameraStall(string state)
        {
            return state == "Stale camera frame" || state == "Waiting for CAMTRIX";
        }
    }

    internal static class MetricMath
    {
        public static double? Mean(List<double> values)
        {
            if (values.Count == 0) return null;
            double total = 0;
            foreach (double value in values) total += value;
            return total / values.Count;
        }

        public static double? Percentile(List<double> values, double percentile)
        {
            if (values.Count == 0) return null;
            var ordered = new List<double>(values);
            ordered.Sort();
            double point = (ordered.Count - 1) * percentile / 100.0;
            int low = (int)point;
            int high = (int)Math.Ceiling(point);
            return ordered[low] + (ordered[high] - ordered[low]) * (point - low);
        }
    }

    internal sealed class Engine : IDisposable
    {
        private static readonly long UnixStopwatchBase = DateTime.UtcNow.Ticks - 621355968000000000L -
            (long)(Stopwatch.GetTimestamp() * (double)TimeSpan.TicksPerSecond / Stopwatch.Frequency);
        private readonly Process child;
        private readonly string mode, scratch;
        private readonly ShmRing shm;
        private readonly FrameBufferPool framePool;
        private readonly object sync = new object();
        private readonly Queue<string> diagnosticTail = new Queue<string>();
        private readonly Queue<Dictionary<string, object>> frameTrace = new Queue<Dictionary<string, object>>();
        private readonly Task reader;
        private readonly List<double> wireIntervals = new List<double>(), transferAges = new List<double>();
        private readonly List<double> shmCopyTimes = new List<double>();
        private readonly uint requiredProvenance;
        private bool exited;
        private string error;
        private string state = "Starting engine";
        private Frame pending;
        private Dictionary<string, object> metrics;
        private Dictionary<string, object> query;
        private int wireFrames, wireAccepted, wireOverwritten, wireExpired, wireRevision, wireInvalid, wirePoolEmpty;
        private long lastWireReceived, wireSince = Stopwatch.GetTimestamp();
        private long lastAcceptedSeq;
        private PooledFrame pendingSplitReference;
        private long pendingSplitReferenceCaptureQpc;
        private byte[] pendingSplitReferenceJpeg;
        private long pendingSplitReferenceJpegCaptureQpc;
        private int activeGeneration;
        private int requestedRevision, minAcceptedRevision, barrierRevision;
        private int expectedAvatarGeneration, appliedRevision, appliedAvatarGeneration;
        private string lastResetKind, lastRejectedCommand;
        private double? lastRevisionLatencyMs, appliedGpenStrength;
        private Dictionary<string, object> lastEffectiveConfig;
        private readonly Dictionary<int, long> dispatchQpc = new Dictionary<int, long>();
        private volatile OutputPolicy outputPolicy = OutputPolicy.Adaptive;
        private volatile int continuityHoldMs = 750;
        // The local identity id whose blemish map the worker should edit.
        // Volatile shell state read at dispatch time; null keys the legacy
        // shared store (the unsaved look).
        private volatile string identityKey;
        public string IdentityKey { set { identityKey = value; } }
        private long trackingHoldSince;
        private volatile CleanOutputHost cleanOutput;
        private volatile bool cleanSuppressed;
        private volatile bool stopRequested;
        private volatile bool preserveAvatarTransitionOutput;
        private long cleanLegacySeq;

        // The clean output is fed directly from the reader thread so the
        // Studio UI thread can never starve it; suppression covers the apply
        // debounce window before the new revision reaches the wire.
        public void AttachCleanOutput(CleanOutputHost host) { cleanOutput = host; }
        public void SetCleanOutputSuppressed(bool suppressed)
        {
            // All three reader deliveries run under sync. Drain an in-flight
            // admission before the caller retires the clean queue and epoch.
            lock (sync) cleanSuppressed = suppressed;
        }

        private void DeliverClean(long sequence, int generation, int revision, uint avatarGeneration,
                                  long deadlineQpc, long captureQpc,
                                  byte[] bgr, int frameWidth, int frameHeight, int frameStride,
                                  byte[] jpeg, int jpegOffset, PooledFrame pooled, bool passthrough,
                                  bool manualCamera = false, byte[] referenceBgr = null, byte[] referenceJpeg = null)
        {
            var host = cleanOutput;
            if (host == null || cleanSuppressed || (!host.IsOpen && !host.HasProgramOutputSinks)) return;
            if (outputPolicy == OutputPolicy.Persistent || outputPolicy == OutputPolicy.Adaptive) deadlineQpc = long.MaxValue;
            if (pooled != null) pooled.AddRef();
            host.PresentFrame(new OutputFrame {
                Bgr = bgr, JpegBytes = jpeg, JpegOffset = jpegOffset, ReferenceBgr = referenceBgr, ReferenceJpeg = referenceJpeg,
                Width = frameWidth, Height = frameHeight, Stride = frameStride,
                Sequence = sequence, Generation = generation, Revision = revision, AvatarGeneration = avatarGeneration,
                Held = false, Passthrough = passthrough, ManualCamera = manualCamera,
                DeadlineQpc = deadlineQpc, CaptureQpc = captureQpc,
                Release = pooled == null ? (Action)null : pooled.Release
            });
        }

        public sealed class Frame
        {
            public byte[] Payload;          // legacy kind=1 packet (<dq + JPEG)
            public byte[] Jpeg;             // kind=7 JPEG bytes (no header)
            public PooledFrame Pooled;      // kind=6 verified BGR24 or kind=7 carrier
            public PooledFrame Reference;   // optional same-capture raw-input sideband (SHM)
            public byte[] ReferenceJpeg;    // optional same-capture raw-input sideband (JPEG fallback)
            public long Sequence;
            public int Generation;
            public long Received;
            public uint Provenance;
            public double Age, TransferAge;

            public void ReleasePooled()
            {
                if (Pooled != null) { Pooled.Release(); Pooled = null; }
                if (Reference != null) { Reference.Release(); Reference = null; }
            }
        }

        public sealed class Snapshot
        {
            public Frame NewFrame;
            public bool Black;
            public bool Exited;
            public string Error;
            public string State;
            public Dictionary<string, object> Metrics;
            public Dictionary<string, object> Query;
        }

        public sealed class WireStats
        {
            public int Frames, Accepted, Overwritten, Expired, Revision, Invalid, PoolEmpty;
            public double ElapsedSeconds, Fps, AcceptedFps;
            public double? IntervalMean, IntervalP95, IntervalP99, TransferMean, TransferP95, TransferP99;
            public double? ShmCopyMean;
        }

        private static long UnixTime100ns(long timestamp)
        {
            return UnixStopwatchBase + (long)(timestamp * (double)TimeSpan.TicksPerSecond / Stopwatch.Frequency);
        }

        public WireStats ConsumeWireStats()
        {
            lock (sync)
            {
                long now = Stopwatch.GetTimestamp();
                double elapsed = Math.Max(.001, (now - wireSince) / (double)Stopwatch.Frequency);
                var result = new WireStats {
                    Frames = wireFrames, Accepted = wireAccepted, Overwritten = wireOverwritten,
                    Expired = wireExpired, Revision = wireRevision, Invalid = wireInvalid,
                    PoolEmpty = wirePoolEmpty,
                    ElapsedSeconds = elapsed, Fps = wireFrames / elapsed, AcceptedFps = wireAccepted / elapsed,
                    IntervalMean = MetricMath.Mean(wireIntervals), IntervalP95 = MetricMath.Percentile(wireIntervals, 95),
                    IntervalP99 = MetricMath.Percentile(wireIntervals, 99), TransferMean = MetricMath.Mean(transferAges),
                    TransferP95 = MetricMath.Percentile(transferAges, 95), TransferP99 = MetricMath.Percentile(transferAges, 99),
                    ShmCopyMean = MetricMath.Mean(shmCopyTimes)
                };
                wireFrames = wireAccepted = wireOverwritten = wireExpired = wireRevision = wireInvalid = wirePoolEmpty = 0;
                wireIntervals.Clear();
                transferAges.Clear();
                shmCopyTimes.Clear();
                wireSince = now;
                return result;
            }
        }

        public Engine(string root, string python, string worker, string mode, string source,
                      int width, int height, int fps, string device, string backend, string rc3, string avatar, decimal gpen, string replayTarget = null,
                      string priority = "normal", string affinity = "os", string composite = "full", bool edgeMotion = false)
        {
            if (!File.Exists(python))
                throw new FileNotFoundException("Choose an existing Python executable in Advanced.");
            if (!Directory.Exists(source))
                throw new DirectoryNotFoundException("Choose the existing DOT package folder (src\\dot) in Advanced.");
            if (!File.Exists(worker))
                throw new FileNotFoundException("The camera worker is missing. Extract the entire folder.");
            var start = new ProcessStartInfo {
                FileName = python, WorkingDirectory = root,
                Arguments = "-I -B -u " + Join(worker, mode, "--source", source, "--width",
                    Number(width), "--height", Number(height), "--fps", Number(fps), "--backend", backend),
                UseShellExecute = false, CreateNoWindow = true, RedirectStandardInput = true,
                RedirectStandardOutput = true, RedirectStandardError = true
            };
            foreach (string key in new[] { "PYTHONPATH", "PYTHONHOME", "DOT_FLUXSCOPE_REPORT" })
                start.EnvironmentVariables.Remove(key);
            string envRoot = Path.GetDirectoryName(python);
            start.EnvironmentVariables["PATH"] = Path.Combine(envRoot, "Library", "bin") + ";" +
                envRoot + ";" + start.EnvironmentVariables["PATH"];

            if (!string.IsNullOrEmpty(device))
                start.Arguments += " " + Join("--device", device);
            if (mode == "replace" || mode == "engine-probe" || mode == "portable-check" || mode == "portable-repair")
            {
                if (!Directory.Exists(rc3))
                    throw new DirectoryNotFoundException("Choose the audited FLUXREFINE RC3 folder in Advanced.");
                start.Arguments += " " + Join("--rc3", rc3);
                if (mode == "replace" || mode == "engine-probe")
                {
                    scratch = Path.Combine(Path.GetTempPath(), "fluxform-heartlink-" + Guid.NewGuid().ToString("N"));
                    Directory.CreateDirectory(scratch);
                    start.Arguments += " " + Join("--gpen", gpen.ToString(CultureInfo.InvariantCulture), "--session-dir", scratch);
                    if (!string.IsNullOrEmpty(avatar))
                        start.Arguments += " " + Join("--avatar", avatar);
                }
            }
            if (mode == "replace" || mode == "synthetic")
            {
                requiredProvenance = mode == "synthetic"
                    ? ShmProtocol.ProvSyntheticRequired : ShmProtocol.ProvReplaceRequired;
                expectedAvatarGeneration = mode == "synthetic" ? 0 : 1;
                if (Environment.GetEnvironmentVariable("FLUXFORM_NO_SHM") == "1")
                    start.Arguments += " " + Join("--protocol-version", "2", "--no-shm");
                else
                {
                    shm = new ShmRing();
                    shm.Create(width, height);
                    framePool = new FrameBufferPool(ShmProtocol.SlotCount + 2, shm.SlotPayloadBytes);
                    start.Arguments += " " + Join("--shm-name", shm.MapName, "--shm-mutex", shm.MutexName,
                        "--shm-slot-bytes", Number(shm.SlotPayloadBytes), "--protocol-version", "2");
                }
            }
            if (replayTarget != null)
                start.Arguments += " " + Join("--replay-target", replayTarget, "--worker-library", Path.Combine(root, "engine")) +
                    (edgeMotion ? " --edge-motion" : "");
            start.Arguments += " " + Join("--priority", priority, "--affinity", affinity, "--composite", composite,
                "--overlap", "ahead");
            this.mode = mode;
            child = new Process { StartInfo = start };
            try
            {
                if (!child.Start())
                    throw new InvalidOperationException("The engine process did not start.");
                child.ErrorDataReceived += ReadDiagnostic;
                child.BeginErrorReadLine();
                reader = Task.Run((Action)Read);
            }
            catch
            {
                try { if (!child.HasExited) child.Kill(); }
                catch (InvalidOperationException) { }
                child.Dispose();
                RemoveScratch();
                throw;
            }
        }

        private string lastDiagnostic;

        private void ReadDiagnostic(object sender, DataReceivedEventArgs args)
        {
            if (string.IsNullOrWhiteSpace(args.Data)) return;
            lock (diagnosticTail)
            {
                // Consecutive repeats (detector-miss spam) collapse to one
                // entry so the small tail keeps the meaningful lines.
                if (args.Data == lastDiagnostic) return;
                lastDiagnostic = args.Data;
                if (diagnosticTail.Count == 40) diagnosticTail.Dequeue();
                diagnosticTail.Enqueue(args.Data);
            }
        }

        internal string DiagnosticTail()
        {
            lock (diagnosticTail) return string.Join("\r\n", diagnosticTail.ToArray());
        }

        private void TraceFrame(string eventName, long sequence, int revision, int generation,
                                uint avatarGeneration, double ageMs, string detail)
        {
            lock (sync)
            {
                if (frameTrace.Count >= 180) frameTrace.Dequeue();
                frameTrace.Enqueue(new Dictionary<string, object> {
                    { "utc", DateTime.UtcNow.ToString("yyyy-MM-dd'T'HH:mm:ss.fff'Z'") },
                    { "qpc", Stopwatch.GetTimestamp() }, { "event", eventName },
                    { "sequence", sequence }, { "revision", revision }, { "generation", generation },
                    { "avatar_generation", avatarGeneration }, { "age_ms", ageMs }, { "detail", detail }
                });
            }
        }

        internal string FrameTraceTail()
        {
            lock (sync) return new JavaScriptSerializer().Serialize(frameTrace.ToArray());
        }

        private static string Number(int value) { return value.ToString(CultureInfo.InvariantCulture); }

        internal static string Join(params string[] args)
        {
            return string.Join(" ", Array.ConvertAll(args, arg => "\"" +
                Regex.Replace(arg, "(\\\\*)(\"|$)", match =>
                    new string('\\', 2 * match.Groups[1].Length) +
                    (match.Groups[2].Length == 0 ? "" : "\\\"")) + "\""));
        }

        public string State { get { lock (sync) return state; } }
        public string Error { get { lock (sync) return error; } }
        public int RequestedRevision { get { lock (sync) return requestedRevision; } }
        public int AppliedRevision { get { lock (sync) return appliedRevision; } }
        public int MinAcceptedRevision { get { lock (sync) return minAcceptedRevision; } }
        public int ExpectedAvatarGeneration { get { lock (sync) return expectedAvatarGeneration; } }
        public int AppliedAvatarGeneration { get { lock (sync) return appliedAvatarGeneration; } }
        public string LastResetKind { get { lock (sync) return lastResetKind; } }
        public double? LastRevisionLatencyMs { get { lock (sync) return lastRevisionLatencyMs; } }
        public string LastRejectedCommand { get { lock (sync) return lastRejectedCommand; } }
        public double? AppliedGpenStrength { get { lock (sync) return appliedGpenStrength; } }
        public Dictionary<string, object> LastEffectiveConfig { get { lock (sync) return lastEffectiveConfig; } }
        public int ProcessId { get { return child.Id; } }

        public void SetOutputPolicy(OutputPolicy policy, int holdMs)
        {
            outputPolicy = policy;
            continuityHoldMs = Math.Max(0, Math.Min(1500, holdMs));
            string current;
            long holdSince;
            lock (sync) { current = state; holdSince = trackingHoldSince; }
            if (!HoldableState.Is(current)) return;
            var host = cleanOutput;
            if (host == null || !host.HasProgramFrame) return;
            if (policy == OutputPolicy.Strict || policy == OutputPolicy.Balanced || policy == OutputPolicy.Passthrough)
                host.ClearImmediate();
            else if (policy == OutputPolicy.Continuity)
            {
                long basis = holdSince != 0 ? holdSince : Stopwatch.GetTimestamp();
                long until = basis + continuityHoldMs * Stopwatch.Frequency / 1000;
                if (until <= Stopwatch.GetTimestamp()) host.ClearImmediate();
                else host.HoldUntil(until);
            }
            else
                host.HoldUntil(long.MaxValue);
        }

        public void Apply(Dictionary<string, object> values) { Apply(values, true, null, null); }

        // Revisioned blemish interaction command. It is intentionally soft:
        // marking or clearing a target never creates a privacy barrier or
        // interrupts verified output, but ordering and acknowledgements still
        // use the same monotonic command stream as appearance edits.
        public void SendBlemishAction(string op, double? x = null, double? y = null)
        {
            int number;
            lock (sync)
            {
                if (exited) return;
                number = ++requestedRevision;
                dispatchQpc[number] = Stopwatch.GetTimestamp();
                if (dispatchQpc.Count > 64) dispatchQpc.Clear();
            }
            var action = new Dictionary<string, object> { { "op", op } };
            if (x != null) action["x"] = x.Value;
            if (y != null) action["y"] = y.Value;
            var command = new Dictionary<string, object> {
                { "revision", number }, { "kind", "soft" },
                { "geometry", new Dictionary<string, object>() },
                { "output_policy", outputPolicy.ToString().ToLowerInvariant() },
                { "blemish_action", action } };
            string blemishKey = identityKey;
            if (blemishKey != null) command["identity_key"] = blemishKey;
            try
            {
                child.StandardInput.WriteLine(new JavaScriptSerializer().Serialize(command));
                child.StandardInput.Flush();
            }
            catch (IOException)
            {
                lock (sync) { error = "The engine stopped accepting commands."; ClearPending(); }
            }
        }

        // Atomic configuration transaction. Soft revisions update appearance
        // with zero blackout; barrier revisions (and any avatar hot-swap, which
        // always forces a barrier) retire every pre-barrier frame.  The shell
        // may replace the visible frame with an explicitly blurred identity
        // veil before invoking such a barrier; that derivative is presentation
        // state only and does not weaken the wire-level rejection boundary.
        public void Apply(Dictionary<string, object> values, bool barrier, decimal? gpen = null, string avatarPath = null,
                          bool preserveAvatarOutput = false, bool? cameraBypass = null, bool? lightingBypass = null,
                          bool? splitCompare = null)
        {
            if (mode == "synthetic")
            {
                var basic = new Dictionary<string, object>();
                foreach (var key in Profiles.Geometry) basic.Add(key, values[key]);
                values = basic;
            }
            if (avatarPath != null) barrier = true;
            int number, avatarGen;
            bool clearClean;
            lock (sync)
            {
                if (exited)
                    return;
                number = ++requestedRevision;
                if (avatarPath != null) expectedAvatarGeneration++;
                avatarGen = expectedAvatarGeneration;
                clearClean = barrier;
                if (avatarPath != null) preserveAvatarTransitionOutput = preserveAvatarOutput;
                else if (barrier) preserveAvatarTransitionOutput = false;
                if (barrier)
                {
                    barrierRevision = number;
                    minAcceptedRevision = number;
                    ClearPending();
                    state = avatarPath != null ? "Switching avatar" : "Applying appearance";
                    TraceFrame("barrier", 0, number, activeGeneration, (uint)avatarGen, 0, state);
                    if (clearClean && !(avatarPath != null && preserveAvatarOutput))
                    {
                        var host = cleanOutput;
                        if (host != null) host.ClearImmediate(ProgramOutputBlackReason.ApplyBarrier);
                    }
                }
                dispatchQpc[number] = Stopwatch.GetTimestamp();
                if (dispatchQpc.Count > 64) dispatchQpc.Clear();
            }
            var command = new Dictionary<string, object> {
                { "revision", number }, { "kind", barrier ? "barrier" : "soft" },
                { "geometry", values }, { "output_policy", outputPolicy.ToString().ToLowerInvariant() } };
            string identityKeyValue = identityKey;
            if (identityKeyValue != null) command["identity_key"] = identityKeyValue;
            if (gpen != null) command["gpen"] = (double)gpen.Value;
            if (cameraBypass != null) command["camera_bypass"] = cameraBypass.Value;
            if (lightingBypass != null) command["lighting_bypass"] = lightingBypass.Value;
            if (splitCompare != null) command["split_compare"] = splitCompare.Value;
            if (avatarPath != null)
            {
                command["avatar"] = avatarPath;
                command["avatar_generation"] = avatarGen;
            }
            try
            {
                child.StandardInput.WriteLine(new JavaScriptSerializer().Serialize(command));
                child.StandardInput.Flush();
            }
            catch (IOException)
            {
                lock (sync) { error = "The engine stopped accepting commands."; ClearPending(); }
            }
        }

        // Test hook: dispatch an arbitrary command body (the suite forces the
        // revision to stay strictly monotonic so rejections never wedge the
        // command stream).
        internal int SendCommandForTest(Dictionary<string, object> command)
        {
            int number;
            lock (sync)
            {
                if (exited) return -1;
                number = ++requestedRevision;
                command["revision"] = number;
                dispatchQpc[number] = Stopwatch.GetTimestamp();
            }
            try
            {
                child.StandardInput.WriteLine(new JavaScriptSerializer().Serialize(command));
                child.StandardInput.Flush();
                return number;
            }
            catch (IOException) { return -1; }
        }

        // kind=8 command acknowledgment — parsed inside the sync lock.
        private void UpdateAck(Dictionary<string, object> json, long received)
        {
            object value;
            if (json.TryGetValue("applied_revision", out value) && value != null)
                appliedRevision = Convert.ToInt32(value);
            if (json.TryGetValue("avatar_generation", out value) && value != null)
                appliedAvatarGeneration = Convert.ToInt32(value);
            if (json.TryGetValue("reset_kind", out value) && value != null)
                lastResetKind = Convert.ToString(value);
            long dispatch;
            if (json.TryGetValue("requested_revision", out value) && value != null &&
                dispatchQpc.TryGetValue(Convert.ToInt32(value), out dispatch))
            {
                lastRevisionLatencyMs = (received - dispatch) * 1000.0 / Stopwatch.Frequency;
                dispatchQpc.Remove(Convert.ToInt32(value));
            }
            if (json.TryGetValue("gpen_strength", out value) && value != null)
                appliedGpenStrength = Convert.ToDouble(value, CultureInfo.InvariantCulture);
            if (json.TryGetValue("effective_config", out value) && value != null)
                lastEffectiveConfig = value as Dictionary<string, object>;
            lastRejectedCommand = "rejected".Equals(Convert.ToString(json["status"]))
                ? Convert.ToString(json["error"]) : null;
        }

        private void ClearPending()
        {
            if (pending != null) { pending.ReleasePooled(); pending = null; }
            if (pendingSplitReference != null) { pendingSplitReference.Release(); pendingSplitReference = null; }
            pendingSplitReferenceJpeg = null;
        }

        public event Action FrameReady;

        public Snapshot Poll()
        {
            lock (sync)
            {
                var result = new Snapshot {
                    NewFrame = pending, State = state, Black = state != "Live" || error != null || exited,
                    Error = error, Exited = exited, Metrics = metrics, Query = query
                };
                pending = null;
                return result;
            }
        }

        private void Read()
        {
            try
            {
                var serializer = new JavaScriptSerializer();
                using (var input = new BinaryReader(child.StandardOutput.BaseStream))
                {
                    while (true)
                    {
                        byte kind = input.ReadByte();
                        int packetRevision = input.ReadInt32();
                        int count = input.ReadInt32();
                        if (count < 0 || count > 6 * 1024 * 1024)
                            throw new InvalidDataException("Invalid worker packet length.");
                        byte[] bytes = input.ReadBytes(count);
                        if (bytes.Length != count)
                            throw new EndOfStreamException();
                        long received = Stopwatch.GetTimestamp();
                        bool cleanClear = false, cleanHold = false;
                        var cleanClearReason = ProgramOutputBlackReason.OutputInvalidated;
                        long cleanHoldUntil = 0;
                        lock (sync)
                        {
                            if (kind == 1)
                            {
                                if (count < 20)
                                    throw new InvalidDataException("Invalid transformed frame.");
                                double transferAge = (UnixTime100ns(received) -
                                    BitConverter.ToInt64(bytes, 8)) / (double)TimeSpan.TicksPerMillisecond;
                                double age = BitConverter.ToDouble(bytes, 0) + Math.Max(0, transferAge);
                                wireFrames++;
                                if (lastWireReceived != 0)
                                    wireIntervals.Add((received - lastWireReceived) * 1000.0 / Stopwatch.Frequency);
                                lastWireReceived = received;
                                transferAges.Add(transferAge);
                                if (transferAge < -10)
                                {
                                    wireInvalid++;
                                    continue;
                                }
                                if (packetRevision < minAcceptedRevision || packetRevision > requestedRevision)
                                {
                                    wireRevision++;
                                    continue;
                                }
                                if (!(age >= 0 && age < 300))
                                {
                                    wireExpired++;
                                    continue;
                                }
                                if (packetRevision > minAcceptedRevision)
                                    minAcceptedRevision = packetRevision;
                                wireAccepted++;
                                if (pending != null)
                                {
                                    pending.ReleasePooled();
                                    wireOverwritten++;
                                }
                                pending = new Frame { Payload = bytes, Age = age, Received = received, TransferAge = transferAge };
                                state = "Live";
                                trackingHoldSince = 0;
                                preserveAvatarTransitionOutput = false;
                                DeliverClean(++cleanLegacySeq, 0, packetRevision, (uint)expectedAvatarGeneration,
                                    received + (long)((300.0 - age) * Stopwatch.Frequency / 1000.0),
                                    received - (long)(age * Stopwatch.Frequency / 1000.0),
                                    null, 0, 0, 0, bytes, 16, null, false, false);
                                var notify = FrameReady;
                                if (notify != null) notify();
                                continue;
                            }
                            if (kind == 6)
                            {
                                if (count != ShmProtocol.NotifyBytes || shm == null || framePool == null)
                                {
                                    wireInvalid++;
                                    continue;
                                }
                                uint slotIndex = BitConverter.ToUInt32(bytes, 0);
                                uint writeSeq = BitConverter.ToUInt32(bytes, 4);
                                long frameSequence = BitConverter.ToInt64(bytes, 8);
                                int generation = BitConverter.ToInt32(bytes, 16);
                                uint avatarGeneration = BitConverter.ToUInt32(bytes, 20);
                                long publishQpc = BitConverter.ToInt64(bytes, 24);
                                long captureQpc = BitConverter.ToInt64(bytes, 32);
                                double shmTransfer = (received - publishQpc) * 1000.0 / Stopwatch.Frequency;
                                double shmAge = (received - captureQpc) * 1000.0 / Stopwatch.Frequency;
                                wireFrames++;
                                if (lastWireReceived != 0)
                                    wireIntervals.Add((received - lastWireReceived) * 1000.0 / Stopwatch.Frequency);
                                lastWireReceived = received;
                                transferAges.Add(shmTransfer);
                                if (shmTransfer < -10.0 || slotIndex >= ShmProtocol.SlotCount)
                                {
                                    wireInvalid++;
                                    TraceFrame("wire-invalid", frameSequence, packetRevision, generation, avatarGeneration, shmAge,
                                        "bad transfer timestamp or slot");
                                    continue;
                                }
                                if (packetRevision < minAcceptedRevision || packetRevision > requestedRevision)
                                {
                                    wireRevision++;
                                    TraceFrame("wire-revision", frameSequence, packetRevision, generation, avatarGeneration, shmAge,
                                        "accepted range " + minAcceptedRevision + ".." + requestedRevision);
                                    continue;
                                }
                                if (avatarGeneration != expectedAvatarGeneration)
                                {
                                    wireInvalid++;
                                    TraceFrame("wire-invalid", frameSequence, packetRevision, generation, avatarGeneration, shmAge,
                                        "avatar generation mismatch, expected " + expectedAvatarGeneration);
                                    continue;
                                }
                                if (!(shmAge >= 0 && shmAge < 300.0))
                                {
                                    wireExpired++;
                                    TraceFrame("wire-expired", frameSequence, packetRevision, generation, avatarGeneration, shmAge,
                                        "capture age outside 0..300 ms");
                                    continue;
                                }
                                if (generation < activeGeneration)
                                {
                                    wireInvalid++;
                                    TraceFrame("wire-invalid", frameSequence, packetRevision, generation, avatarGeneration, shmAge,
                                        "stale generation, active " + activeGeneration);
                                    continue;
                                }
                                if (generation > activeGeneration)
                                {
                                    activeGeneration = generation;
                                    lastAcceptedSeq = 0;
                                }
                                if (frameSequence <= lastAcceptedSeq)
                                {
                                    wireInvalid++;
                                    TraceFrame("wire-invalid", frameSequence, packetRevision, generation, avatarGeneration, shmAge,
                                        "non-increasing sequence");
                                    continue;
                                }
                                PooledFrame frame = framePool.Rent();
                                if (frame == null)
                                {
                                    wirePoolEmpty++;
                                    TraceFrame("wire-pool-empty", frameSequence, packetRevision, generation, avatarGeneration, shmAge,
                                        "frame pool exhausted");
                                    continue;
                                }
                                double copyMs;
                                var slotResult = shm.ReadSlot((int)slotIndex, writeSeq, frameSequence,
                                    packetRevision, generation, avatarGeneration, requiredProvenance,
                                    frame, out copyMs, outputPolicy == OutputPolicy.Passthrough || outputPolicy == OutputPolicy.Adaptive);
                                if (slotResult == SlotReadResult.Abandoned)
                                {
                                    framePool.Return(frame);
                                    error = "Shared-memory synchronization failed.";
                                    break;
                                }
                                if (slotResult == SlotReadResult.Busy || slotResult == SlotReadResult.Overwritten)
                                {
                                    framePool.Return(frame);
                                    wireOverwritten++;
                                    TraceFrame("wire-overwritten", frameSequence, packetRevision, generation, avatarGeneration, shmAge,
                                        slotResult.ToString());
                                    continue;
                                }
                                if (slotResult != SlotReadResult.Accepted)
                                {
                                    framePool.Return(frame);
                                    wireInvalid++;
                                    continue;
                                }
                                if (packetRevision > minAcceptedRevision)
                                    minAcceptedRevision = packetRevision;
                                wireAccepted++;
                                TraceFrame("wire-accepted", frameSequence, packetRevision, generation, avatarGeneration, shmAge,
                                    "copy " + copyMs.ToString("F2", CultureInfo.InvariantCulture) + " ms");
                                shmCopyTimes.Add(copyMs);
                                bool splitReference = (frame.Provenance & ShmProtocol.ProvSplitReference) != 0;
                                if (splitReference)
                                {
                                    // Sideband frames intentionally share the capture sequence
                                    // with their transformed pair.  They are not output frames,
                                    // so they neither advance lastAcceptedSeq nor enter the
                                    // latest-frame display slot; capture QPC is the pairing key.
                                    if (pendingSplitReference != null) pendingSplitReference.Release();
                                    pendingSplitReference = frame;
                                    pendingSplitReferenceCaptureQpc = captureQpc;
                                    continue;
                                }
                                PooledFrame pairedReference = null;
                                if (pendingSplitReference != null)
                                {
                                    if (pendingSplitReferenceCaptureQpc == captureQpc)
                                        pairedReference = pendingSplitReference;
                                    else
                                        pendingSplitReference.Release();
                                    pendingSplitReference = null;
                                }
                                byte[] pairedReferenceBgr = null;
                                if (pairedReference != null && pairedReference.Width == frame.Width &&
                                    pairedReference.Height == frame.Height && pairedReference.Stride == frame.Stride)
                                {
                                    int referenceLength = pairedReference.Stride * pairedReference.Height;
                                    pairedReferenceBgr = new byte[referenceLength];
                                    Buffer.BlockCopy(pairedReference.Data, 0, pairedReferenceBgr, 0, referenceLength);
                                }
                                lastAcceptedSeq = frameSequence;
                                if (pending != null)
                                {
                                    pending.ReleasePooled();
                                    wireOverwritten++;
                                }
                                pending = new Frame { Pooled = frame, Reference = pairedReference,
                                    Sequence = frameSequence, Generation = generation,
                                    Provenance = frame.Provenance, Age = shmAge, Received = received, TransferAge = shmTransfer };
                                state = "Live";
                                trackingHoldSince = 0;
                                preserveAvatarTransitionOutput = false;
                                DeliverClean(frameSequence, generation, packetRevision, avatarGeneration,
                                    received + (long)((300.0 - shmAge) * Stopwatch.Frequency / 1000.0), captureQpc,
                                    frame.Data, frame.Width, frame.Height, frame.Stride, null, 0, frame,
                                    (frame.Provenance & ShmProtocol.ProvTrackingPassthrough) != 0,
                                    (frame.Provenance & ShmProtocol.ProvManualCamera) != 0, pairedReferenceBgr);
                                var notify6 = FrameReady;
                                if (notify6 != null) notify6();
                                continue;
                            }
                            if (kind == 7)
                            {
                                if (count < ShmProtocol.JpegHeaderBytes + 20)
                                {
                                    wireInvalid++;
                                    continue;
                                }
                                long jpegSequence = BitConverter.ToInt64(bytes, 0);
                                int jpegGeneration = BitConverter.ToInt32(bytes, 8);
                                uint jpegAvatar = BitConverter.ToUInt32(bytes, 12);
                                long jpegPublish = BitConverter.ToInt64(bytes, 16);
                                long jpegCapture = BitConverter.ToInt64(bytes, 24);
                                uint jpegProvenance = BitConverter.ToUInt32(bytes, 32);
                                double jpegTransfer = (received - jpegPublish) * 1000.0 / Stopwatch.Frequency;
                                double jpegAge = (received - jpegCapture) * 1000.0 / Stopwatch.Frequency;
                                wireFrames++;
                                if (lastWireReceived != 0)
                                    wireIntervals.Add((received - lastWireReceived) * 1000.0 / Stopwatch.Frequency);
                                lastWireReceived = received;
                                transferAges.Add(jpegTransfer);
                                if (jpegTransfer < -10.0)
                                {
                                    wireInvalid++;
                                    continue;
                                }
                                if (packetRevision < minAcceptedRevision || packetRevision > requestedRevision)
                                {
                                    wireRevision++;
                                    continue;
                                }
                                if (jpegAvatar != expectedAvatarGeneration)
                                {
                                    wireInvalid++;
                                    continue;
                                }
                                if (!(jpegAge >= 0 && jpegAge < 300.0))
                                {
                                    wireExpired++;
                                    continue;
                                }
                                if (jpegGeneration < activeGeneration)
                                {
                                    wireInvalid++;
                                    continue;
                                }
                                if (jpegGeneration > activeGeneration)
                                {
                                    activeGeneration = jpegGeneration;
                                    lastAcceptedSeq = 0;
                                }
                                if (jpegSequence <= lastAcceptedSeq)
                                {
                                    wireInvalid++;
                                    continue;
                                }
                                if (!ShmProtocol.ProvenanceAccepted(jpegProvenance, requiredProvenance,
                                    outputPolicy == OutputPolicy.Passthrough || outputPolicy == OutputPolicy.Adaptive))
                                {
                                    wireInvalid++;
                                    continue;
                                }
                                var jpeg = new byte[count - ShmProtocol.JpegHeaderBytes];
                                Buffer.BlockCopy(bytes, ShmProtocol.JpegHeaderBytes, jpeg, 0, jpeg.Length);
                                if ((jpegProvenance & ShmProtocol.ProvSplitReference) != 0)
                                {
                                    // JPEG fallback uses the same ordering as SHM: the sideband
                                    // precedes its transformed pair and is matched by capture QPC.
                                    pendingSplitReferenceJpeg = jpeg;
                                    pendingSplitReferenceJpegCaptureQpc = jpegCapture;
                                    wireAccepted++;
                                    continue;
                                }
                                if (packetRevision > minAcceptedRevision)
                                    minAcceptedRevision = packetRevision;
                                wireAccepted++;
                                lastAcceptedSeq = jpegSequence;
                                if (pending != null)
                                {
                                    pending.ReleasePooled();
                                    wireOverwritten++;
                                }
                                byte[] pairedReferenceJpeg = null;
                                if (pendingSplitReferenceJpeg != null)
                                {
                                    if (pendingSplitReferenceJpegCaptureQpc == jpegCapture)
                                        pairedReferenceJpeg = pendingSplitReferenceJpeg;
                                    pendingSplitReferenceJpeg = null;
                                }
                                pending = new Frame { Jpeg = jpeg, ReferenceJpeg = pairedReferenceJpeg,
                                    Sequence = jpegSequence, Generation = jpegGeneration,
                                    Provenance = jpegProvenance, Age = jpegAge, Received = received, TransferAge = jpegTransfer };
                                state = "Live";
                                trackingHoldSince = 0;
                                preserveAvatarTransitionOutput = false;
                                DeliverClean(jpegSequence, jpegGeneration, packetRevision, jpegAvatar,
                                    received + (long)((300.0 - jpegAge) * Stopwatch.Frequency / 1000.0), jpegCapture,
                                    null, 0, 0, 0, bytes, ShmProtocol.JpegHeaderBytes, null,
                                    (jpegProvenance & ShmProtocol.ProvTrackingPassthrough) != 0,
                                    (jpegProvenance & ShmProtocol.ProvManualCamera) != 0, null, pairedReferenceJpeg);
                                var notify7 = FrameReady;
                                if (notify7 != null) notify7();
                                continue;
                            }
                            // kind=8 acknowledgments are accepted regardless of
                            // packetRevision (rejections may echo an older rev).
                            if (kind != 3 && kind != 5 && kind != 8 && packetRevision != requestedRevision)
                                continue;
                            var json = serializer.Deserialize<Dictionary<string, object>>(Encoding.UTF8.GetString(bytes));
                            switch (kind)
                            {
                                case 2:
                                    ClearPending();
                                    state = (string)json["state"];
                                    bool holdableState = HoldableState.Is(state);
                                    if (holdableState)
                                    {
                                        if (trackingHoldSince == 0) trackingHoldSince = received;
                                    }
                                    else trackingHoldSince = 0;
                                    if (state != "Live") lastWireReceived = 0;
                                    // During an avatar/identity transition the shell has replaced the
                                    // last transformed frame with a deliberately blurred veil.  Worker
                                    // state packets (including a rejected or hung switch) must not clear
                                    // or re-deadline that veil; only a verified post-switch frame ends it.
                                    bool preserveIdentityVeil = preserveAvatarTransitionOutput;
                                    if (!preserveIdentityVeil)
                                    {
                                        var transitionHost = cleanOutput;
                                        // With a nonzero video delay the first verified frame can
                                        // already have arrived on the wire while still waiting for
                                        // presentation.  The veil remains authoritative until that
                                        // frame has actually reached the clean-output surface.
                                        preserveIdentityVeil = transitionHost != null &&
                                            transitionHost.IsIdentityHoldGateActive;
                                    }
                                    if (!preserveIdentityVeil)
                                    {
                                        if (state != "Live" && !holdableState)
                                            cleanClear = true;
                                        else if (state != "Live" && (outputPolicy == OutputPolicy.Strict ||
                                            outputPolicy == OutputPolicy.Passthrough))
                                            cleanClear = true;
                                        else if (state != "Live" &&
                                            (outputPolicy == OutputPolicy.Continuity || outputPolicy == OutputPolicy.Persistent ||
                                            outputPolicy == OutputPolicy.Adaptive))
                                        {
                                            cleanHold = true;
                                            cleanHoldUntil = outputPolicy == OutputPolicy.Persistent || outputPolicy == OutputPolicy.Adaptive ? long.MaxValue :
                                                trackingHoldSince + continuityHoldMs * Stopwatch.Frequency / 1000;
                                        }
                                    }
                                    break;
                                case 3: ClearPending(); error = (string)json["error"]; cleanClear = true; cleanClearReason = ProgramOutputBlackReason.WorkerError; break;
                                case 4: metrics = json; break;
                                case 5: query = json; break;
                                case 8: UpdateAck(json, received); break;
                                default: throw new InvalidDataException("Unknown worker packet.");
                            }
                        }
                        if (cleanClear)
                        {
                            var host = cleanOutput;
                            if (host != null) host.ClearImmediate(cleanClearReason);
                        }
                        if (cleanHold)
                        {
                            var host = cleanOutput;
                            if (host != null)
                                host.HoldUntil(cleanHoldUntil);
                        }
                    }
                }
            }
            catch (EndOfStreamException) { }
            catch (Exception)
            {
                lock (sync) { error = "The engine connection failed."; }
            }
            finally
            {
                lock (sync) { exited = true; ClearPending(); }
                var host = cleanOutput;
                if (host != null) host.ClearImmediate(stopRequested ? ProgramOutputBlackReason.ExplicitStop : ProgramOutputBlackReason.WorkerDeath);
            }
        }

        internal void TerminateForValidation() { child.Kill(); }

        private void RemoveScratch()
        {
            if (scratch == null) return;
            string parent = Path.GetFullPath(Path.GetTempPath()).TrimEnd(Path.DirectorySeparatorChar);
            string target = Path.GetFullPath(scratch);
            if (!string.Equals(Path.GetDirectoryName(target), parent, StringComparison.OrdinalIgnoreCase) ||
                !Regex.IsMatch(Path.GetFileName(target), "^fluxform-heartlink-[0-9a-f]{32}$"))
                throw new InvalidOperationException("Invalid FLUXFORM session directory.");
            try { Directory.Delete(target, true); }
            catch (IOException) { }
            catch (UnauthorizedAccessException) { }
        }

        public void Dispose()
        {
            stopRequested = true;
            try
            {
                if (!child.HasExited)
                {
                    try
                    {
                        child.StandardInput.WriteLine("{\"stop\":true}");
                        child.StandardInput.Close();
                    }
                    catch (IOException) { }
                    if (!child.WaitForExit(2400))
                    {
                        try { child.Kill(); }
                        catch (InvalidOperationException) { }
                        child.WaitForExit(1000);
                    }
                }
                reader.Wait(500);
            }
            finally
            {
                child.Dispose();
                RemoveScratch();
                if (shm != null) shm.Dispose();
                lock (sync) ClearPending();
            }
        }
    }
}
