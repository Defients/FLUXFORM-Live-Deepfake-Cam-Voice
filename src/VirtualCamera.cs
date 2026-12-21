using System;
using System.Collections.Generic;
using System.Diagnostics;
using System.Drawing;
using System.Drawing.Imaging;
using System.IO;
using System.IO.MemoryMappedFiles;
using System.Threading;

namespace Fluxform
{
    internal static class VcamDiag
    {
        private static readonly object sync = new object();
        private static string path;
        internal static void Log(string message)
        {
            try
            {
                lock (sync)
                {
                    if (path == null)
                        path = Path.Combine(Environment.GetFolderPath(Environment.SpecialFolder.CommonApplicationData),
                            "FLUXFORM", "vcam", "diag.log");
                    File.AppendAllText(path, DateTime.Now.ToString("HH:mm:ss.fff") + " " + message + "\r\n");
                }
            }
            catch (Exception) { }
        }
    }

    internal static class VirtualCameraProbe
    {
        // The Settings toggle is the product activation path; the environment
        // variable remains a development/harness override only.
        internal static bool PreferenceEnabled;

        internal static bool Enabled
        {
            get
            {
                if (PreferenceEnabled) return true;
                string value = Environment.GetEnvironmentVariable("FLUXFORM_VCAM");
                return string.Equals(value, "1", StringComparison.OrdinalIgnoreCase) ||
                    string.Equals(value, "true", StringComparison.OrdinalIgnoreCase);
            }
        }

        // Driver installation is the one-time elevated step: the HKLM COM
        // registration of the media source class.  Detection is read-only and
        // unelevated; absence means the toggle cannot produce a camera yet.
        internal static bool DriverInstalled
        {
            get
            {
                try
                {
                    using (var key = Microsoft.Win32.Registry.ClassesRoot.OpenSubKey(
                        @"CLSID\{16fa6ed9-fbc6-4ded-81eb-93f6d1f71437}\InprocServer32"))
                        return key != null;
                }
                catch (Exception) { return false; }
            }
        }

    }

    internal sealed class VirtualCameraTransport : IDisposable
    {
        private const uint Magic = 0x43564646;
        private const uint Version = 1;
        private const int HeaderBytes = 128;
        private const uint StateEmpty = 0;
        private const uint StateLive = 1;
        private const uint StateBlack = 2;
        private FileStream file;
        private MemoryMappedFile mapping;
        private MemoryMappedViewAccessor view;
        private long sequence;
        private readonly int width, height, fpsNumerator, fpsDenominator;
        private readonly long capacity;

        internal VirtualCameraTransport(int width, int height, int fpsNumerator, int fpsDenominator)
        {
            this.width = width;
            this.height = height;
            this.fpsNumerator = Math.Max(1, fpsNumerator);
            this.fpsDenominator = Math.Max(1, fpsDenominator);
            capacity = HeaderBytes + (long)width * 3 * height;
        }

        internal static string PathForCurrentMachine()
        {
            string overridePath = Environment.GetEnvironmentVariable("FLUXFORM_VCAM_TRANSPORT");
            if (!string.IsNullOrWhiteSpace(overridePath)) return overridePath;
            return Path.Combine(Environment.GetFolderPath(Environment.SpecialFolder.CommonApplicationData),
                "FLUXFORM", "vcam", "transport.bin");
        }

        internal bool Open()
        {
            if (view != null) return true;
            string path = PathForCurrentMachine();
            Directory.CreateDirectory(Path.GetDirectoryName(path));
            // OpenOrCreate mirrors the native writer: FileMode.Create truncates the file,
            // which fails with ERROR_USER_MAPPED_FILE while any receiver-side reader holds
            // it mapped, silently bricking the transport until every consumer disappears.
            file = new FileStream(path, FileMode.OpenOrCreate, FileAccess.ReadWrite,
                FileShare.ReadWrite | FileShare.Delete);
            if (file.Length < capacity) file.SetLength(capacity);
            mapping = MemoryMappedFile.CreateFromFile(file, null, capacity,
                MemoryMappedFileAccess.ReadWrite, HandleInheritability.None, true);
            view = mapping.CreateViewAccessor(0, capacity, MemoryMappedFileAccess.ReadWrite);
            view.Write(8, Magic);
            view.Write(12, Version);
            view.Write(16, StateEmpty);
            view.Write(20, (uint)width);
            view.Write(24, (uint)height);
            view.Write(28, (uint)(width * 3));
            view.Write(32, (uint)fpsNumerator);
            view.Write(36, (uint)fpsDenominator);
            long frequency = Stopwatch.Frequency;
            view.Write(64, (long)frequency);
            view.Write(72, (uint)Process.GetCurrentProcess().Id);
            view.Write(80, (long)(width * 3 * height));
            Heartbeat();
            return true;
        }

        internal int Width { get { return width; } }
        internal int Height { get { return height; } }

        internal bool Matches(int frameWidth, int frameHeight)
        {
            return frameWidth == width && frameHeight == height;
        }

        internal void Heartbeat()
        {
            if (view == null) return;
            view.Write(56, Stopwatch.GetTimestamp());
            view.Write(72, (uint)Process.GetCurrentProcess().Id);
        }

        private void BeginWrite(long writeSequence)
        {
            view.Write(0, writeSequence);
            view.Write(96, writeSequence);
            Thread.MemoryBarrier();
        }

        private void EndWrite(long writeSequence)
        {
            Thread.MemoryBarrier();
            view.Write(96, writeSequence + 1);
            view.Write(0, writeSequence + 1);
            sequence = writeSequence + 1;
        }

        internal void WriteBgr24(byte[] packed, long frameSequence, uint flags)
        {
            if (view == null || packed == null || packed.Length != width * 3 * height) return;
            long writeSequence = sequence + 1;
            BeginWrite(writeSequence);
            view.Write(16, StateLive);
            view.Write(40, frameSequence);
            view.Write(48, Stopwatch.GetTimestamp());
            view.Write(76, flags);
            view.Write(80, (long)packed.Length);
            view.WriteArray(HeaderBytes, packed, 0, packed.Length);
            Heartbeat();
            EndWrite(writeSequence);
        }

        internal void WriteBlack()
        {
            if (view == null) return;
            long writeSequence = sequence + 1;
            BeginWrite(writeSequence);
            view.Write(16, StateBlack);
            Heartbeat();
            EndWrite(writeSequence);
        }

        public void Dispose()
        {
            try { WriteBlack(); } catch (Exception) { }
            if (view != null) { view.Dispose(); view = null; }
            if (mapping != null) { mapping.Dispose(); mapping = null; }
            if (file != null) { file.Dispose(); file = null; }
        }
    }

    internal sealed class VirtualCameraOutputSink : IProgramOutputSink, IDisposable
    {
        private readonly object sync = new object();
        private readonly object hostSync = new object();
        private readonly Queue<ProgramOutputEvent> pending = new Queue<ProgramOutputEvent>();
        private readonly AutoResetEvent signal = new AutoResetEvent(false);
        private readonly ManualResetEvent hostStop = new ManualResetEvent(false);
        private readonly Thread worker, heartbeat;
        private volatile bool stopping;
        private VirtualCameraTransport transport;
        private bool dropLogged;
        private bool overloadDropLogged;
        private VirtualCameraHost host;
        private bool hostActive;
        private bool hostStartInProgress;
        private Thread hostThread;
        private long nextHostAttemptQpc;
        private long pendingPayloadBytes;
        private long droppedFrames;
        private volatile string failure, transportFailure;
        private long nextTransportAttemptQpc;

        // Live camera output must not become a memory accumulator when a
        // receiver stalls or the composition cost exceeds real time.  The
        // count cap bounds control latency; the byte cap bounds the worst case
        // at large resolutions.  Ordinary frames are dropped oldest-first so
        // black/veil control ordering survives overload.
        private const int PendingFrameLimit = 240;
        private const long PendingPayloadByteBudget = 256L * 1024 * 1024;

        // Canonical composition state.  The device must emit exactly what the
        // clean output emits, so split comparison and identity-transition
        // veils are composed here with the shared OutputComposition helpers
        // rather than treated as errors.
        private enum CompositionState { Normal, BlurHold, Fading }
        private CompositionState composition = CompositionState.Normal;
        private byte[] lastSharpPacked;
        private int lastSharpWidth, lastSharpHeight;
        private bool lastSharpPassthrough, lastSharpManualCamera;
        private byte[] blurPacked;
        private int blurWidth, blurHeight;
        private long fadeStartedQpc;
        private byte[] fadeLatestPacked;

        internal string Failure { get { return transportFailure ?? failure; } }

        internal VirtualCameraOutputSink()
        {
            VcamDiag.Log("vcam sink constructed");
            worker = new Thread(WriteLoop);
            worker.IsBackground = true;
            worker.Name = "FLUXFORM virtual camera writer";
            worker.Start();
            heartbeat = new Thread(HeartbeatLoop);
            heartbeat.IsBackground = true;
            heartbeat.Priority = ThreadPriority.AboveNormal;
            heartbeat.Name = "FLUXFORM virtual camera heartbeat";
            heartbeat.Start();
        }

        public void OnProgramOutputEvent(ProgramOutputEvent outputEvent)
        {
            if (outputEvent == null || stopping) return;
            lock (sync)
            {
                if (outputEvent.Kind == ProgramOutputEventKind.Black)
                {
                    // Black is a protection event, not stream content.  It must
                    // overtake every queued frame immediately rather than wait
                    // behind a full live-video backlog.
                    pending.Clear();
                    pendingPayloadBytes = 0;
                    pending.Enqueue(outputEvent);
                }
                else
                {
                    pending.Enqueue(outputEvent);
                    if (outputEvent.Kind == ProgramOutputEventKind.Present)
                        pendingPayloadBytes += EventPayloadBytes(outputEvent);
                    TrimPendingLocked();
                }
            }
            signal.Set();
        }

        private static long EventPayloadBytes(ProgramOutputEvent outputEvent)
        {
            if (outputEvent == null || outputEvent.Kind != ProgramOutputEventKind.Present) return 0;
            long bytes = outputEvent.Payload == null ? 0 : outputEvent.Payload.LongLength;
            if (outputEvent.Reference != null) bytes += outputEvent.Reference.LongLength;
            return bytes;
        }

        private void TrimPendingLocked()
        {
            while (pending.Count > PendingFrameLimit || pendingPayloadBytes > PendingPayloadByteBudget)
            {
                ProgramOutputEvent stale = null;
                if (pending.Count != 0 && pending.Peek().Kind == ProgramOutputEventKind.Present)
                {
                    stale = pending.Dequeue();
                }
                else
                {
                    // A black or veil control is at the head.  Preserve that
                    // ordering and remove the oldest ordinary frame behind it;
                    // if no ordinary frame remains, the backlog is control-only
                    // and already bounded in practice.
                    var events = pending.ToArray();
                    int remove = -1;
                    for (int i = 0; i < events.Length; i++)
                        if (events[i].Kind == ProgramOutputEventKind.Present) { remove = i; break; }
                    if (remove < 0) break;
                    stale = events[remove];
                    pending.Clear();
                    for (int i = 0; i < events.Length; i++)
                        if (i != remove) pending.Enqueue(events[i]);
                }
                if (stale == null) break;
                pendingPayloadBytes -= EventPayloadBytes(stale);
                if (pendingPayloadBytes < 0) pendingPayloadBytes = 0;
                droppedFrames++;
                if (!overloadDropLogged)
                {
                    overloadDropLogged = true;
                    VcamDiag.Log("vcam overload drop seq=" + stale.Sequence + " queued_bytes=" + pendingPayloadBytes +
                        " dropped_total=" + droppedFrames);
                }
            }
        }

        private void HeartbeatLoop()
        {
            while (!stopping)
            {
                try
                {
                    var current = transport;
                    if (current != null) current.Heartbeat();
                }
                catch (Exception) { }
                Thread.Sleep(100);
            }
        }

        private void WriteLoop()
        {
            while (!stopping)
            {
                // While a crossfade is in progress the alpha advances on the
                // wall clock even if no new frame arrives, exactly like the
                // paint-driven fade in the clean output window.
                signal.WaitOne(composition == CompositionState.Fading ? 33 : 250);
                for (;;)
                {
                    ProgramOutputEvent outputEvent = null;
                    lock (sync)
                    {
                        if (pending.Count != 0)
                        {
                            outputEvent = pending.Dequeue();
                            pendingPayloadBytes -= EventPayloadBytes(outputEvent);
                            if (pendingPayloadBytes < 0) pendingPayloadBytes = 0;
                        }
                    }
                    if (outputEvent == null) break;
                    try { WriteEvent(outputEvent); }
                    catch (Exception error) { failure = error.Message; }
                }
                if (composition == CompositionState.Fading)
                {
                    try { WriteFadeFrame(); }
                    catch (Exception error) { failure = error.Message; }
                }
            }
            try { if (transport != null) transport.WriteBlack(); } catch (Exception) { }
        }

        private void WriteEvent(ProgramOutputEvent outputEvent)
        {
            if (outputEvent.Kind == ProgramOutputEventKind.Black)
            {
                composition = CompositionState.Normal;
                blurPacked = null;
                fadeLatestPacked = null;
                lastSharpPacked = null;
                if (transport != null) transport.WriteBlack();
                return;
            }
            if (outputEvent.Kind == ProgramOutputEventKind.IdentityBlurBegin)
            {
                BeginBlurVeil();
                return;
            }
            if (outputEvent.Kind != ProgramOutputEventKind.Present) return;
            byte[] packed = PackedBgr(outputEvent);
            if (packed == null)
            {
                if (!dropLogged)
                {
                    dropLogged = true;
                    VcamDiag.Log("vcam first-drop kind=" + outputEvent.Kind + " format=" + outputEvent.PayloadFormat +
                        " payload=" + (outputEvent.Payload == null ? -1 : outputEvent.Payload.Length) +
                        " dims=" + outputEvent.Width + "x" + outputEvent.Height + " stride=" + outputEvent.Stride);
                }
                return;
            }
            bool openingTransport = transport == null;
            if (openingTransport)
            {
                long now = Stopwatch.GetTimestamp();
                if (now < nextTransportAttemptQpc) return;
                int fps = 30;
                int.TryParse(Environment.GetEnvironmentVariable("FLUXFORM_VCAM_FPS"), out fps);
                if (fps <= 0) fps = 30;
                var candidate = new VirtualCameraTransport(outputEvent.Width, outputEvent.Height, fps, 1);
                try { candidate.Open(); }
                catch (Exception error)
                {
                    // A transport file this session cannot write (for example one left
                    // behind by an elevated install) must be reported, not silently
                    // swallowed: every frame would otherwise vanish into a black stream.
                    candidate.Dispose();
                    transportFailure = "Camera transport unavailable: " + error.Message + " — run Repair/update camera driver (elevated).";
                    nextTransportAttemptQpc = now + 2L * Stopwatch.Frequency;
                    VcamDiag.Log("vcam transport-open failed dims=" + outputEvent.Width + "x" + outputEvent.Height + " error=" + error.Message);
                    return;
                }
                transport = candidate;
                transportFailure = null;
                VcamDiag.Log("vcam first-frame dims=" + outputEvent.Width + "x" + outputEvent.Height + " seq=" + outputEvent.Sequence);
                VcamDiag.Log("vcam transport-open ok");
            }
            // Host creation is retried on later frames.  Driver installation,
            // Frame Server recovery and Windows-version capability are all
            // asynchronous facts outside this sink; one early failure must not
            // pin the camera off for the rest of the FLUXFORM session.
            StartHostProcess();
            if (!transport.Matches(outputEvent.Width, outputEvent.Height))
            {
                transport.WriteBlack();
                return;
            }
            uint flags = 0;
            if (outputEvent.Held) flags |= 1;
            if (outputEvent.Passthrough) flags |= 2;
            if (outputEvent.ManualCamera) flags |= 4;

            // Veil derivation must see the pure transformation, never the
            // split composition: the window blurs surface.Frame, which is
            // always the transformed image before any paint-time composition.
            lastSharpPacked = packed;
            lastSharpWidth = outputEvent.Width;
            lastSharpHeight = outputEvent.Height;
            lastSharpPassthrough = outputEvent.Passthrough;
            lastSharpManualCamera = outputEvent.ManualCamera;

            // Split comparison: raw reference columns left of the boundary,
            // transformation right of it — exactly the clean-output semantics
            // at native resolution, without the Studio-only overlay chrome.
            byte[] reference = PackedReference(outputEvent);
            if (reference != null)
            {
                var split = new byte[outputEvent.Width * 3 * outputEvent.Height];
                OutputComposition.ComposeSplitBgr24(packed, outputEvent.Width * 3,
                    reference, outputEvent.Width * 3, outputEvent.Width, outputEvent.Height,
                    outputEvent.SplitPosition, split);
                packed = split;
            }

            if (composition == CompositionState.Normal)
            {
                transport.WriteBgr24(packed, outputEvent.Sequence, flags);
                return;
            }

            // The first frame after a blur veil begins the crossfade; later
            // frames continue it.  The revision gate upstream guarantees this
            // frame belongs to the new identity.  The fade composites the
            // pure transformation — never the split composition — because the
            // window suppresses split painting while a transition exists.
            // Without a derivable veil there is nothing to fade from, so the
            // frame appears instantly exactly like the hard-barrier window.
            if (composition == CompositionState.BlurHold)
            {
                if (blurPacked == null)
                {
                    composition = CompositionState.Normal;
                    transport.WriteBgr24(packed, outputEvent.Sequence, flags);
                    return;
                }
                fadeLatestPacked = lastSharpPacked;
                composition = CompositionState.Fading;
                fadeStartedQpc = Stopwatch.GetTimestamp();
            }
            else if (composition == CompositionState.Fading)
                fadeLatestPacked = lastSharpPacked;
            WriteFadeFrame();
        }

        private void BeginBlurVeil()
        {
            composition = CompositionState.BlurHold;
            fadeLatestPacked = null;
            blurPacked = null;
            blurWidth = blurHeight = 0;
            // Raw passthrough/manual imagery is never veil-eligible; without a
            // transformed frame the hold presents black, matching the hard
            // barrier the clean output takes in the same situation.
            if (lastSharpPacked != null && !lastSharpPassthrough && !lastSharpManualCamera)
            {
                using (var sharp = new Bitmap(lastSharpWidth, lastSharpHeight, PixelFormat.Format24bppRgb))
                {
                    OutputComposition.FillBitmap24(sharp, lastSharpPacked, lastSharpWidth, lastSharpHeight);
                    using (var blurred = OutputComposition.CreateBlurredBitmap(sharp))
                        blurPacked = OutputComposition.BitmapToPackedBgr24(blurred);
                }
                blurWidth = lastSharpWidth;
                blurHeight = lastSharpHeight;
            }
            WriteVeilFrame();
        }

        private void WriteVeilFrame()
        {
            if (transport == null) return;
            if (blurPacked != null && transport.Matches(blurWidth, blurHeight))
                transport.WriteBgr24(blurPacked, -1, 1);
            else
                transport.WriteBlack();
        }

        private void WriteFadeFrame()
        {
            if (transport == null || composition != CompositionState.Fading) return;
            int duration = OutputComposition.IdentityFadeMilliseconds();
            double progress = OutputComposition.IdentityFadeProgress(fadeStartedQpc, Stopwatch.GetTimestamp(), duration);
            if (progress >= 1.0 || fadeLatestPacked == null)
            {
                composition = CompositionState.Normal;
                blurPacked = null;
                if (fadeLatestPacked != null)
                    transport.WriteBgr24(fadeLatestPacked, -1, 0);
                return;
            }
            float alpha = OutputComposition.IdentityFadeAlpha(progress);
            int width = transport.Width, height = transport.Height;
            if (blurPacked == null || blurWidth != width || blurHeight != height ||
                fadeLatestPacked.Length != width * 3 * height)
            {
                transport.WriteBgr24(fadeLatestPacked, -1, 0);
                return;
            }
            var composite = new byte[width * 3 * height];
            OutputComposition.CompositeFadeBgr24(blurPacked, fadeLatestPacked, width, height, alpha, composite);
            transport.WriteBgr24(composite, -1, 1);
        }

        private static byte[] PackedReference(ProgramOutputEvent outputEvent)
        {
            if (outputEvent.ReferenceFormat == ProgramOutputPayloadFormat.Bgr24 && outputEvent.Reference != null)
            {
                int row = outputEvent.Width * 3;
                int required = row * outputEvent.Height;
                if (outputEvent.Stride == row && outputEvent.Reference.Length >= required)
                {
                    var exact = new byte[required];
                    Buffer.BlockCopy(outputEvent.Reference, 0, exact, 0, required);
                    return exact;
                }
                if (outputEvent.Stride >= row && outputEvent.Reference.Length >= outputEvent.Stride * outputEvent.Height)
                {
                    var packed = new byte[required];
                    for (int y = 0; y < outputEvent.Height; y++)
                        Buffer.BlockCopy(outputEvent.Reference, y * outputEvent.Stride, packed, y * row, row);
                    return packed;
                }
                return null;
            }
            if (outputEvent.ReferenceFormat == ProgramOutputPayloadFormat.Jpeg && outputEvent.Reference != null)
                return DecodeJpeg(outputEvent.Reference, 0, outputEvent.Reference.Length);
            return null;
        }

        private static byte[] PackedBgr(ProgramOutputEvent outputEvent)
        {
            if (outputEvent.PayloadFormat == ProgramOutputPayloadFormat.Bgr24 && outputEvent.Payload != null)
            {
                int row = outputEvent.Width * 3;
                int required = row * outputEvent.Height;
                if (outputEvent.Stride == row && outputEvent.Payload.Length == required)
                    return outputEvent.Payload;   // already an immutable packed snapshot — no copy
                if (outputEvent.Stride == row && outputEvent.Payload.Length > required)
                {
                    var exact = new byte[required];
                    Buffer.BlockCopy(outputEvent.Payload, 0, exact, 0, required);
                    return exact;
                }
                if (outputEvent.Stride >= row && outputEvent.Payload.Length >= outputEvent.Stride * outputEvent.Height)
                {
                    var packed = new byte[required];
                    for (int y = 0; y < outputEvent.Height; y++)
                        Buffer.BlockCopy(outputEvent.Payload, y * outputEvent.Stride, packed, y * row, row);
                    return packed;
                }
            }
            if (outputEvent.PayloadFormat == ProgramOutputPayloadFormat.Jpeg && outputEvent.Payload != null)
                return DecodeJpeg(outputEvent.Payload, outputEvent.JpegOffset, outputEvent.Payload.Length - outputEvent.JpegOffset);
            return null;
        }

        private static byte[] DecodeJpeg(byte[] jpeg, int offset, int count)
        {
            if (offset < 0 || count <= 0 || offset + count > jpeg.Length) return null;
            using (var stream = new MemoryStream(jpeg, offset, count))
            using (var decoded = (Bitmap)Image.FromStream(stream))
            using (var target = new Bitmap(decoded.Width, decoded.Height, PixelFormat.Format24bppRgb))
            {
                VideoSurface.FillBitmapFrom(target, decoded);
                Rectangle area = new Rectangle(0, 0, target.Width, target.Height);
                BitmapData data = target.LockBits(area, ImageLockMode.ReadOnly, PixelFormat.Format24bppRgb);
                try
                {
                    int row = target.Width * 3;
                    var packed = new byte[row * target.Height];
                    for (int y = 0; y < target.Height; y++)
                        System.Runtime.InteropServices.Marshal.Copy(data.Scan0 + y * data.Stride, packed, y * row, row);
                    return packed;
                }
                finally { target.UnlockBits(data); }
            }
        }

        private void HostStartLoop()
        {
            VirtualCameraHost candidate = null;
            bool started = false;
            string error = null;
            try
            {
                candidate = new VirtualCameraHost();
                started = candidate.Start();
                if (!started) error = candidate.Failure;
            }
            catch (Exception startError) { error = startError.Message; }
            bool keep = false;
            lock (hostSync)
            {
                hostStartInProgress = false;
                if (started && !stopping)
                {
                    host = candidate;
                    hostActive = true;
                    failure = null;
                    keep = true;
                }
                else
                {
                    hostActive = false;
                    if (!started)
                        failure = string.IsNullOrEmpty(error) ? "Virtual camera host did not start." : error;
                }
            }
            if (!keep)
            {
                if (started)
                {
                    try { candidate.Stop(); } catch (Exception) { }
                }
                VcamDiag.Log("vcam host-start failure=" + (failure ?? "none"));
                lock (hostSync)
                    if (ReferenceEquals(hostThread, Thread.CurrentThread)) hostThread = null;
                return;
            }
            VcamDiag.Log("vcam host-start ok");
            try { hostStop.WaitOne(); } catch (Exception) { }
            lock (hostSync)
            {
                if (ReferenceEquals(host, candidate)) host = null;
                hostActive = false;
            }
            try { candidate.Stop(); } catch (Exception) { }
            lock (hostSync)
                if (ReferenceEquals(hostThread, Thread.CurrentThread)) hostThread = null;
        }

        private void StartHostProcess()
        {
            // In-process hosting: the session camera is owned by FLUXFORM.exe
            // itself, so process death invalidates the device in Frame Server
            // and no orphan camera-owner process can exist.  The transport is
            // already open when this runs — the media source probes the format
            // exactly once at activation, so creation must never precede the
            // first valid transport frame geometry.  Failed starts are retried
            // at a low cadence: installing the driver while FLUXFORM is already
            // live is an expected path, and a transient Frame Server failure
            // must not require an application restart.
            long now = Stopwatch.GetTimestamp();
            lock (hostSync)
            {
                if (hostActive || hostStartInProgress || stopping) return;
                if (now < nextHostAttemptQpc) return;
                nextHostAttemptQpc = now + 2L * Stopwatch.Frequency;
                hostStartInProgress = true;
            }
            Thread starter = new Thread(HostStartLoop);
            starter.IsBackground = true;
            starter.Name = "FLUXFORM virtual camera host";
            lock (hostSync) hostThread = starter;
            try { starter.Start(); }
            catch (Exception)
            {
                lock (hostSync)
                {
                    if (ReferenceEquals(hostThread, starter)) hostThread = null;
                    hostStartInProgress = false;
                }
                throw;
            }
        }

        public void Dispose()
        {
            stopping = true;
            signal.Set();
            try { if (!worker.Join(1000)) worker.Abort(); } catch (Exception) { }
            try { if (transport != null) transport.Dispose(); } catch (Exception) { }
            Thread stopThread;
            lock (hostSync) stopThread = hostThread;
            try { hostStop.Set(); } catch (Exception) { }
            bool stopped = stopThread == null || !stopThread.IsAlive;
            if (!stopped)
            {
                try { stopped = stopThread.Join(1500); } catch (Exception) { }
            }
            if (stopped)
            {
                try { hostStop.Dispose(); } catch (Exception) { }
            }
            signal.Dispose();
        }
    }
}
