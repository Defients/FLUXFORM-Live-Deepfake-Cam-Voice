using System;
using System.Diagnostics;
using System.Drawing;
using System.Drawing.Imaging;
using System.IO;
using System.Runtime.InteropServices;
using System.Threading;
using System.Windows.Forms;
using Timer = System.Windows.Forms.Timer;

namespace Fluxform
{
    // A display frame handed to the Clean Output STA host. Exactly one of Bgr
    // or Bitmap carries pixels; Release returns pooled storage after the copy.
    internal sealed class OutputFrame
    {
        public byte[] Bgr;
        public byte[] JpegBytes;
        public int JpegOffset;
        public Bitmap Bitmap;
        public byte[] ReferenceBgr, ReferenceJpeg;
        public int Width, Height, Stride;
        public long Sequence;
        public int Generation;
        public int Revision;
        public uint AvatarGeneration;
        public bool Held;
        public bool Passthrough;
        public bool ManualCamera;
        public long DeadlineQpc;
        public long CaptureQpc;
        public long PresentEpoch;
        public Action Release;
    }

    // Hosts "FLUXFORM Clean Output" on a dedicated STA UI thread so it is
    // completely unowned by and decoupled from the Portal window: navigation,
    // dialogs, drags and Studio congestion cannot freeze or black out the
    // clean surface.
    internal sealed class CleanOutputHost : IDisposable
    {
        private readonly Thread thread;
        private readonly ManualResetEventSlim created = new ManualResetEventSlim();
        private Form window;
        private VideoSurface surface;
        private readonly Bitmap[] pool = new Bitmap[2], referencePool = new Bitmap[2];
        private int backIndex;
        private Timer deadlineTimer;
        private volatile bool alive, windowOpen;
        private volatile bool hasFrame, heldFrame, closeGuard;
        private int programmaticClose;
        private int frameGeneration;
        private long frameUntil, frameSequence;
        private readonly object presentSync = new object();
        private long clearEpoch;
        private volatile bool identityHoldActive;
        private int identityHoldRevision;
        private uint identityHoldAvatarGeneration;
        // Video delay: frames can be held back so the transformed video aligns
        // with a slower converted-voice path (or the reverse, when voice delay
        // is zero). Static so the value survives host recreation and can be
        // driven from any surface without plumbing. Delayed frames hold real
        // memory (jpeg/bgr buffers): cost scales with delay x fps x frame size.
        private static int videoDelayMs;
        private readonly System.Collections.Generic.Queue<OutputFrame> delayQueue = new System.Collections.Generic.Queue<OutputFrame>();
        private readonly System.Collections.Generic.Queue<long> delayDue = new System.Collections.Generic.Queue<long>();

        public static int VideoDelayMs
        {
            get { return System.Threading.Volatile.Read(ref videoDelayMs); }
            set { System.Threading.Volatile.Write(ref videoDelayMs, value < 0 ? 0 : value > 5000 ? 5000 : value); }
        }
        private readonly System.Collections.Generic.List<double> presentAges = new System.Collections.Generic.List<double>();
        private OutputFrame pendingFrame;
        private int presentPosted;
        private long cleanAccepted, totalUniquePaints;

        public event Action WindowClosed;

        private IntPtr windowHandle;
        // Native handle for evidence capture only (PrintWindow); never used
        // for cross-thread control access.
        public IntPtr WindowHandle { get { return windowOpen ? windowHandle : IntPtr.Zero; } }
        public bool IsAlive { get { return alive; } }
        public bool IsOpen { get { return windowOpen; } }
        // Validation/benchmark sessions can pin the output window open so an
        // accidental desktop close cannot silently invalidate a long run.
        public bool CloseGuard { get { return closeGuard; } set { closeGuard = value; } }
        public bool HasFrame { get { return hasFrame && windowOpen; } }
        public long FrameSequence { get { return Interlocked.Read(ref frameSequence); } }
        public int FrameGeneration { get { return frameGeneration; } }
        public long FrameUntil { get { return Interlocked.Read(ref frameUntil); } }
        public long TotalUniquePaints { get { return Interlocked.Read(ref totalUniquePaints); } }
        public bool IsHeldFrame { get { return HasFrame && surface != null && surface.IsHeldFrame; } }
        public bool IsPassthroughFrame { get { return HasFrame && surface != null && surface.IsPassthroughFrame; } }
        public bool IsManualCameraFrame { get { return HasFrame && surface != null && surface.IsManualCameraFrame; } }
        public bool IsIdentityHoldGateActive { get { return identityHoldActive; } }
        public bool IsIdentityTransitionActive { get { return HasFrame && surface != null && surface.IsIdentityTransitionActive; } }
        public bool IsIdentityTransitionFading { get { return HasFrame && surface != null && surface.IsIdentityTransitionFading; } }

        public CleanOutputHost()
        {
            thread = new Thread(Run) { IsBackground = true, Name = "FLUXFORM-CLEAN-OUTPUT" };
            thread.SetApartmentState(ApartmentState.STA);
            thread.Start();
            created.Wait();
        }

        private void Run()
        {
            alive = true;
            window = MakeWindow();
            created.Set();
            Application.Run();
            alive = false;
        }

        private Form MakeWindow()
        {
            if (deadlineTimer != null) deadlineTimer.Stop();
            var form = new Form {
                Text = "FLUXFORM Clean Output", ClientSize = new Size(960, 540),
                BackColor = Color.Black, StartPosition = FormStartPosition.CenterScreen, KeyPreview = true
            };
            BrandAssets.Apply(form);
            form.HandleCreated += (s, e) => { windowHandle = form.Handle; ApplyDarkChrome(form); };
            surface = new VideoSurface { Dock = DockStyle.Fill, AccessibleName = "Clean transformed output" };
            surface.SplitCompareEnabled = true;
            surface.SplitDragEnabled = false;
            surface.SplitOverlayVisible = false;
            surface.UniquePainted += () => Interlocked.Increment(ref totalUniquePaints);
            form.Controls.Add(surface);
            surface.DoubleClick += (s, e) => Fullscreen(form, form.FormBorderStyle != FormBorderStyle.None);
            form.KeyDown += (s, e) => { if (e.KeyCode == Keys.Escape) Fullscreen(form, false); };
            form.FormClosing += (s, e) => {
                if (closeGuard && Interlocked.CompareExchange(ref programmaticClose, 0, 0) == 0)
                    e.Cancel = true;
            };
            form.FormClosed += (s, e) => {
                windowOpen = false;
                hasFrame = false;
                Interlocked.Exchange(ref frameSequence, -1);
                var notify = WindowClosed;
                if (notify != null) notify();
            };
            deadlineTimer = new Timer { Interval = 15 };
            deadlineTimer.Tick += (s, e) => {
                Interlocked.Increment(ref staTicks);
                FlushDelayed();
                if (hasFrame && Stopwatch.GetTimestamp() >= Interlocked.Read(ref frameUntil))
                    ClearLocal();
            };
            deadlineTimer.Start();
            var handle = form.Handle;   // create the HWND now so cross-thread Invoke works before Show
            return form;
        }

        private long staTicks, staQueueDepth;
        public long StaTicks { get { return Interlocked.Read(ref staTicks); } }
        public long StaQueueDepth { get { return Interlocked.Read(ref staQueueDepth); } }

        private static void Fullscreen(Form form, bool full)
        {
            form.FormBorderStyle = full ? FormBorderStyle.None : FormBorderStyle.Sizable;
            form.WindowState = full ? FormWindowState.Maximized : FormWindowState.Normal;
            if (!full) ApplyDarkChrome(form);
        }

        // Native dark caption only.  The client area stays a black video
        // surface; no custom non-client pixels are drawn into the frame.
        [System.Runtime.InteropServices.DllImport("dwmapi.dll")]
        private static extern int DwmSetWindowAttribute(IntPtr hwnd, int attribute, ref int value, int size);

        private static void ApplyDarkChrome(Form form)
        {
            if (form == null || !form.IsHandleCreated) return;
            try
            {
                int dark = 1;
                DwmSetWindowAttribute(form.Handle, 20, ref dark, 4);
                DwmSetWindowAttribute(form.Handle, 19, ref dark, 4);
                int caption = ColorTranslator.ToWin32(Color.FromArgb(12, 12, 18));
                int text = ColorTranslator.ToWin32(Color.FromArgb(232, 228, 224));
                DwmSetWindowAttribute(form.Handle, 35, ref caption, 4);
                DwmSetWindowAttribute(form.Handle, 36, ref text, 4);
                DwmSetWindowAttribute(form.Handle, 34, ref caption, 4);
            }
            catch (Exception) { }
        }

        private void InvokeSta(Action action)
        {
            var form = window;
            if (!alive || form == null || form.IsDisposed || !form.IsHandleCreated) return;
            try { form.BeginInvoke(action); }
            catch (InvalidOperationException) { }
        }

        private object InvokeStaSync(Func<object> action)
        {
            var form = window;
            if (!alive || form == null || form.IsDisposed || !form.IsHandleCreated) return null;
            try { return form.Invoke(action); }
            catch (InvalidOperationException error) { lastStaError = error; return null; }
        }

        private volatile Exception lastStaError;
        public Exception LastStaError { get { return lastStaError; } }

        public void Show()
        {
            InvokeSta(() => {
                if (window == null || window.IsDisposed) window = MakeWindow();
                windowOpen = true;
                if (!window.Visible) window.Show();
                else window.Activate();
            });
        }

        private void EnsurePool(int width, int height)
        {
            for (int i = 0; i < pool.Length; i++)
                if (pool[i] == null || pool[i].Width != width || pool[i].Height != height)
                {
                    if (pool[i] != null) pool[i].Dispose();
                    pool[i] = new Bitmap(width, height, PixelFormat.Format24bppRgb);
                }
        }

        private Bitmap ReferenceBuffer(int width, int height)
        {
            int i = backIndex;
            if (referencePool[i] == null || referencePool[i].Width != width || referencePool[i].Height != height)
            {
                if (referencePool[i] != null) referencePool[i].Dispose();
                referencePool[i] = new Bitmap(width, height, PixelFormat.Format24bppRgb);
            }
            return referencePool[i];
        }

        private static long OutputFrameBytes(OutputFrame frame)
        {
            return (frame.Bgr != null ? frame.Bgr.Length : frame.JpegBytes != null ? frame.JpegBytes.Length : 0) +
                (frame.ReferenceBgr != null ? frame.ReferenceBgr.Length : frame.ReferenceJpeg != null ? frame.ReferenceJpeg.Length : 0);
        }

        // Retire every frame accepted before a presentation epoch boundary.
        // Unlike ClearImmediate this helper does not touch the already visible
        // surface; identity transitions use it to prevent pre-swap queued frames
        // from overwriting the blurred hold.
        private void RetireQueuedFrames()
        {
            OutputFrame stale;
            var retired = new System.Collections.Generic.List<OutputFrame>();
            lock (presentSync)
            {
                stale = pendingFrame;
                pendingFrame = null;
                if (stale != null) Interlocked.Decrement(ref staQueueDepth);
                while (delayQueue.Count > 0)
                {
                    retired.Add(delayQueue.Dequeue());
                    delayDue.Dequeue();
                }
                delayQueuedBytes = 0;
            }
            if (stale != null)
            {
                var release = stale.Release;
                if (release != null) release();
            }
            foreach (var queued in retired)
            {
                var release = queued.Release;
                if (release != null) release();
            }
        }

        // Starts the stream-facing half of an identity transition on the STA
        // thread.  The revision/avatar-generation gate is installed before the
        // shell dispatches the avatar command, so pre-swap frames cannot race
        // in underneath the veil; only the new identity can end the hold.
        public bool BeginIdentityBlurHold(int minimumRevision, uint targetAvatarGeneration)
        {
            var result = InvokeStaSync(() => {
                if (!windowOpen || surface == null || !hasFrame || surface.IsPassthroughFrame)
                    return (object)false;
                identityHoldRevision = minimumRevision;
                identityHoldAvatarGeneration = targetAvatarGeneration;
                identityHoldActive = true;
                Interlocked.Increment(ref clearEpoch);
                RetireQueuedFrames();
                if (!surface.BeginIdentityBlurHold())
                {
                    identityHoldActive = false;
                    ClearLocal();
                    return (object)false;
                }
                hasFrame = true;
                heldFrame = true;
                Interlocked.Exchange(ref frameUntil, long.MaxValue);
                return (object)true;
            });
            return result is bool && (bool)result;
        }

        private void ClearLocal()
        {
            hasFrame = false;
            heldFrame = false;
            identityHoldActive = false;
            Interlocked.Exchange(ref frameSequence, -1);
            surface.ClearSurface();
            foreach (var bitmap in pool) if (bitmap != null) VideoSurface.ZeroBitmap(bitmap);
        }

        // Called from any thread (the engine reader thread feeds this directly,
        // bypassing the Portal UI thread entirely). Frames coalesce into a
        // single pending slot — strict latest-frame-wins with queue depth 0..1 —
        // so STA congestion can never build an unbounded frame backlog.
        public void PresentFrame(OutputFrame frame)
        {
            frame.PresentEpoch = Interlocked.Read(ref clearEpoch);
            int delay = VideoDelayMs;
            if (delay <= 0 || !alive || !windowOpen)
            {
                PresentFrameNow(frame);
                return;
            }
            // Detach pooled storage before queueing: a delayed frame would
            // otherwise hold a shared pool buffer hostage for the whole delay,
            // and half a dozen queued frames exhaust the pool and silently
            // stall the shared-memory wire. JPEG payloads are already private.
            if (frame.Bgr != null && frame.Release != null)
            {
                int length = frame.Stride * frame.Height;
                if (length > 0 && length <= frame.Bgr.Length)
                {
                    var copy = new byte[length];
                    Buffer.BlockCopy(frame.Bgr, 0, copy, 0, length);
                    frame.Bgr = copy;
                    var detach = frame.Release;
                    frame.Release = null;
                    detach();
                }
            }
            long delayTicks = (long)(delay * 0.001 * Stopwatch.Frequency);
            // The freshness deadline is capture-derived; deliberate presentation
            // lag must not count against it, or any delay beyond ~300 ms would
            // present frames already expired and the output would sit black.
            // The deadline stays bounded: capture + configured delay + 300 ms.
            if (frame.DeadlineQpc < long.MaxValue - delayTicks)
                frame.DeadlineQpc += delayTicks;
            long due = Stopwatch.GetTimestamp() + delayTicks;
            long frameBytes = OutputFrameBytes(frame);
            lock (presentSync)
            {
                delayQueue.Enqueue(frame);
                delayDue.Enqueue(due);
                delayQueuedBytes += frameBytes;
                // Bound memory by count AND bytes: raw frames are multi-megabyte
                // payloads, so a long delay at a large capture resolution must
                // degrade to frame drops rather than memory exhaustion. 1 GiB
                // covers the full 5 s slider range at 1080p30 with headroom.
                while (delayQueue.Count > 240 || delayQueuedBytes > DelayQueueByteBudget)
                {
                    var stale = delayQueue.Dequeue();
                    delayDue.Dequeue();
                    delayQueuedBytes -= OutputFrameBytes(stale);
                    var rel = stale.Release;
                    if (rel != null) rel();
                }
            }
        }

        private const long DelayQueueByteBudget = 1L << 30;
        private long delayQueuedBytes;

        private void FlushDelayed()
        {
            long now = Stopwatch.GetTimestamp();
            while (true)
            {
                OutputFrame frame = null;
                lock (presentSync)
                {
                    if (delayQueue.Count == 0 || delayDue.Peek() > now) break;
                    frame = delayQueue.Dequeue();
                    delayDue.Dequeue();
                    delayQueuedBytes -= OutputFrameBytes(frame);
                }
                if (frame != null) PresentFrameNow(frame);
            }
        }

        private void PresentFrameNow(OutputFrame frame)
        {
            if (frame.PresentEpoch != Interlocked.Read(ref clearEpoch))
            {
                var staleRelease = frame.Release;
                if (staleRelease != null) staleRelease();
                return;
            }
            if (identityHoldActive)
            {
                bool transitionFrame = frame.Revision >= identityHoldRevision &&
                    frame.AvatarGeneration >= identityHoldAvatarGeneration;
                if (!transitionFrame)
                {
                    var preSwapRelease = frame.Release;
                    if (preSwapRelease != null) preSwapRelease();
                    return;
                }
                // The first frame carrying the barrier revision and target
                // avatar generation is the completed transformation.  After it
                // is accepted the hold gate opens; VideoSurface owns the short
                // visual fade and subsequent frames update normally.
                identityHoldActive = false;
            }
            Interlocked.Exchange(ref frameUntil, frame.DeadlineQpc);
            Interlocked.Exchange(ref frameSequence, frame.Sequence);
            frameGeneration = frame.Generation;
            heldFrame = frame.Held;
            if (!alive || !windowOpen)
            {
                var release = frame.Release;
                if (release != null) release();
                return;
            }
            OutputFrame superseded;
            lock (presentSync)
            {
                superseded = pendingFrame;
                pendingFrame = frame;
                if (superseded == null) Interlocked.Increment(ref staQueueDepth);
            }
            if (superseded != null)
            {
                var release = superseded.Release;
                if (release != null) release();
            }
            var form = window;
            if (form == null || Interlocked.Exchange(ref presentPosted, 1) != 0) return;
            try { form.BeginInvoke((Action)DrainPending); }
            catch (InvalidOperationException)
            {
                Interlocked.Exchange(ref presentPosted, 0);
                OutputFrame stale;
                lock (presentSync)
                {
                    stale = pendingFrame;
                    pendingFrame = null;
                    if (stale != null) Interlocked.Decrement(ref staQueueDepth);
                }
                if (stale != null)
                {
                    var release = stale.Release;
                    if (release != null) release();
                }
            }
        }

        private void DrainPending()
        {
            Interlocked.Exchange(ref presentPosted, 0);
            OutputFrame frame;
            lock (presentSync)
            {
                frame = pendingFrame;
                pendingFrame = null;
                if (frame != null) Interlocked.Decrement(ref staQueueDepth);
            }
            if (frame != null) ApplyFrame(frame);
        }

        private void ApplyFrame(OutputFrame frame)
        {
            try
            {
                if (frame.PresentEpoch != Interlocked.Read(ref clearEpoch)) return;
                if (!windowOpen || window == null || window.IsDisposed) return;
                Bitmap decoded = null;
                if (frame.JpegBytes != null)
                {
                    try
                    {
                        var bytes = new MemoryStream(frame.JpegBytes, frame.JpegOffset,
                            frame.JpegBytes.Length - frame.JpegOffset);
                        decoded = (Bitmap)Image.FromStream(bytes);
                    }
                    catch (Exception error)
                    {
                        if (!(error is ArgumentException || error is OutOfMemoryException)) throw;
                        return;
                    }
                }
                EnsurePool(decoded != null ? decoded.Width : frame.Width,
                    decoded != null ? decoded.Height : frame.Height);
                var back = pool[backIndex];
                if (frame.Bgr != null)
                    VideoSurface.FillBitmap(back, frame.Bgr, frame.Width, frame.Height, frame.Stride);
                else if (decoded != null)
                {
                    try { VideoSurface.FillBitmapFrom(back, decoded); }
                    finally { decoded.Dispose(); }
                }
                else
                    VideoSurface.FillBitmapFrom(back, frame.Bitmap);
                surface.Frame = back;
                surface.MarkFrameBitmapCurrent();
                surface.FrameSequence = frame.Sequence;
                surface.CaptureQpc = frame.CaptureQpc;
                surface.FrameGeneration = frame.Generation;
                surface.IsHeldFrame = frame.Held;
                surface.IsPassthroughFrame = frame.Passthrough;
                surface.IsManualCameraFrame = frame.ManualCamera;
                surface.SetSplitReference(SplitReference(frame, back), frame.Sequence, frame.Generation);
                surface.FrameUntil = frame.DeadlineQpc;
                surface.StartIdentityTransitionIfPending();
                backIndex ^= 1;
                hasFrame = true;
                Interlocked.Increment(ref cleanAccepted);
                if (frame.CaptureQpc != 0)
                    presentAges.Add((Stopwatch.GetTimestamp() - frame.CaptureQpc) * 1000.0 / Stopwatch.Frequency);
                surface.Invalidate();
                // Present promptly rather than adding another desktop paint-cycle delay;
                // the work is identical, but capture-to-visible latency is lower.
                surface.Update();
            }
            finally
            {
                var release = frame.Release;
                if (release != null) release();
            }
        }

        private Bitmap SplitReference(OutputFrame frame, Bitmap back)
        {
            if (frame.ReferenceBgr != null)
            {
                var reference = ReferenceBuffer(back.Width, back.Height);
                VideoSurface.FillBitmap(reference, frame.ReferenceBgr, back.Width, back.Height, frame.Stride);
                return reference;
            }
            if (frame.ReferenceJpeg == null) return null;
            using (var image = (Bitmap)Image.FromStream(new MemoryStream(frame.ReferenceJpeg)))
            {
                if (image.Width != back.Width || image.Height != back.Height) return null;
                var reference = ReferenceBuffer(back.Width, back.Height);
                VideoSurface.FillBitmapFrom(reference, image);
                return reference;
            }
        }

        public void SetSplitPosition(double position)
        {
            InvokeSta(() => surface.SplitPosition = position);
        }

        internal double SplitPositionForValidation
        {
            get
            {
                var result = InvokeStaSync(() => (object)(surface == null ? -1.0 : surface.SplitPosition));
                return result is double ? (double)result : -1.0;
            }
        }

        public long ConsumeAcceptedCount()
        {
            return Interlocked.Exchange(ref cleanAccepted, 0);
        }

        public void HoldUntil(long deadlineQpc)
        {
            Interlocked.Exchange(ref frameUntil, deadlineQpc);
            heldFrame = true;
            InvokeSta(() => {
                surface.IsHeldFrame = true;
                surface.SetSplitReference(null, 0, 0);
                surface.FrameUntil = deadlineQpc;
            });
        }

        public void ClearImmediate()
        {
            Interlocked.Increment(ref clearEpoch);
            hasFrame = false;
            heldFrame = false;
            identityHoldActive = false;
            Interlocked.Exchange(ref frameSequence, -1);
            // A privacy clear must retire every frame accepted before it,
            // including frames still sitting in the video-delay queue: they
            // were all captured before the event that triggered the clear, so
            // letting them present afterwards would reopen the output the
            // barrier just closed. The engine serializes acceptance and
            // barrier revisions through one lock, so nothing newer can be
            // caught by this drain.
            RetireQueuedFrames();
            InvokeStaSync(() => {
                ClearLocal();
                surface.Update();
                return null;
            });
        }

        public bool IsEntirelyBlack(out int nonBlackPixels)
        {
            nonBlackPixels = -1;
            var result = InvokeStaSync(() => {
                using (var shot = new Bitmap(Math.Max(1, surface.Width), Math.Max(1, surface.Height)))
                {
                    surface.DrawToBitmap(shot, surface.ClientRectangle);
                    return (object)CountNonBlack(shot);
                }
            });
            if (result == null)
                throw new InvalidOperationException("Clean-output STA scan failed (alive=" +
                    alive + ", open=" + windowOpen + ").", lastStaError);
            nonBlackPixels = (int)result;
            return nonBlackPixels == 0;
        }

        private static int CountNonBlack(Bitmap bitmap)
        {
            var area = new Rectangle(0, 0, bitmap.Width, bitmap.Height);
            var data = bitmap.LockBits(area, ImageLockMode.ReadOnly, PixelFormat.Format24bppRgb);
            int count = 0;
            try
            {
                var row = new byte[bitmap.Width * 3];
                for (int y = 0; y < bitmap.Height; y++)
                {
                    Marshal.Copy(data.Scan0 + y * data.Stride, row, 0, row.Length);
                    for (int i = 0; i < row.Length; i++)
                        if (row[i] != 0) count++;
                }
            }
            finally { bitmap.UnlockBits(data); }
            return count;
        }

        public PaintStats ConsumePaintStats()
        {
            var result = InvokeStaSync(() => {
                var stats = surface.ConsumePaintStats();
                stats.PresentAgeMean = MetricMath.Mean(presentAges);
                stats.PresentAgeP95 = MetricMath.Percentile(presentAges, 95);
                stats.PresentAgeP99 = MetricMath.Percentile(presentAges, 99);
                presentAges.Clear();
                return (object)stats;
            });
            return result as PaintStats;
        }

        public void ResizeClient(int width, int height)
        {
            InvokeSta(() => { if (window != null && !window.IsDisposed) window.ClientSize = new Size(width, height); });
        }

        public void CloseWindow()
        {
            Interlocked.Exchange(ref programmaticClose, 1);
            InvokeSta(() => {
                try { if (window != null && !window.IsDisposed) window.Close(); }
                finally { Interlocked.Exchange(ref programmaticClose, 0); }
            });
        }

        public void Dispose()
        {
            var form = window;
            if (form == null) return;
            try
            {
                if (Thread.CurrentThread == thread)
                {
                    if (deadlineTimer != null) deadlineTimer.Stop();
                    foreach (var bitmap in pool) if (bitmap != null) bitmap.Dispose();
                    Application.ExitThread();
                }
                else if (alive && !form.IsDisposed && form.IsHandleCreated)
                {
                    form.Invoke((Action)(() => {
                        if (deadlineTimer != null) deadlineTimer.Stop();
                        foreach (var bitmap in pool) if (bitmap != null) bitmap.Dispose();
                        Application.ExitThread();
                    }));
                    thread.Join(2000);
                }
            }
            catch (ObjectDisposedException) { }
            catch (InvalidOperationException) { }
        }
    }
}
