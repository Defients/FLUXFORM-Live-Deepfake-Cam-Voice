using System;
using System.Collections.Generic;
using System.Diagnostics;
using System.Drawing;
using System.Drawing.Drawing2D;
using System.Drawing.Imaging;
using System.Globalization;
using System.IO;
using System.Linq;
using System.Runtime.InteropServices;
using System.Threading.Tasks;
using System.Web.Script.Serialization;
using System.Windows.Forms;

namespace Fluxform
{
    internal static class Program
    {
        [STAThread]
        static void Main(string[] args)
        {
            if (args.Length == 3 && args[0] == "--chronotrix-identity")
            {
                try { RenderIdentity.Write(AppDomain.CurrentDomain.BaseDirectory, args[1], args[2]); }
                catch (Exception) { Environment.ExitCode = 2; }
                return;
            }
            // Regression and evidence harnesses never write fixtures into the
            // consumer identity library: their identity state is redirected to a
            // fresh isolated tree, while bundled application assets stay in place.
            if (args.Length != 0 && args[0].StartsWith("--", StringComparison.Ordinal) &&
                string.IsNullOrWhiteSpace(Environment.GetEnvironmentVariable("FLUXFORM_IDENTITY_STATE_ROOT")))
                Environment.SetEnvironmentVariable("FLUXFORM_IDENTITY_STATE_ROOT",
                    Path.Combine(Path.GetTempPath(), "fluxform-test-state", Guid.NewGuid().ToString("N")));
            Application.EnableVisualStyles();
            Application.SetCompatibleTextRenderingDefault(false);
            Application.Run(new Portal(args));
        }
    }

    // Legacy token names retained for the existing partial classes.  They are
    // aliases, not a competing palette; all new work should use Ui directly.
    internal static class Theme
    {
        public static readonly Color Obsidian = Ui.Void;
        public static readonly Color Glass = Ui.Obsidian;
        public static readonly Color Graphite = Ui.Carbon;
        public static readonly Color Alloy = Ui.Structure;
        public static readonly Color Gold = Ui.Gold;
        public static readonly Color Violet = Ui.Rupture;
        public static readonly Color Cyan = Ui.Cyan;
        public static readonly Color Crimson = Ui.Error;
        public static readonly Color Ivory = Ui.Spectral;
        public static readonly Color Ash = Ui.Muted;
    }

    internal sealed class PaintStats
    {
        public int Total, Unique, Held;
        public double? IntervalMean, IntervalP95, IntervalP99, CostMean, CostP95, CostP99, AgeMean, AgeP95, AgeP99,
            PresentAgeMean, PresentAgeP95, PresentAgeP99;
    }

    [Flags]
    internal enum StudioChecks { None = 0, Models = 1, Camera = 2, Face = 4 }

    internal sealed class VideoSurface : Control
    {
        public Bitmap Frame;
        public long FrameUntil;
        public long FrameSequence = -1;
        public long CaptureQpc;
        public int FrameGeneration;
        public bool IsHeldFrame;
        public bool IsPassthroughFrame;
        public bool IsManualCameraFrame;
        private bool bitmapCurrent;
        private Bitmap referenceFrame;
        private long referenceFrameSequence = -1;
        private int referenceFrameGeneration;
        private bool referencePending;
        private bool splitCompareEnabled, splitDragEnabled = true, splitDragging;
        public bool SplitOverlayVisible = true;
        private double splitPosition = .5;
        private int splitMouseX = -1;
        private double splitAlpha;
        private long splitFadeStamp;
        private readonly System.Windows.Forms.Timer splitFadeClock = new System.Windows.Forms.Timer { Interval = 16 };
        public double LastPaintMs { get; private set; }
        public bool Mirror, NativeSize, Studio;
        public string Caption = "Camera standby";
        // PRISMATIX IV presenter-owned standby copy.  When StandbyTitle is set
        // the empty state shows exactly what the session presenter derived.
        public string StandbyTitle, StandbyDetail, StandbyContext;
        public StudioChecks? SetupChecks;
        public int StandbyActionHeight;
        public Color StandbyAccent = Ui.Gold;
        public FluxIcon StandbyIcon = FluxIcon.Studio;

        private readonly List<double> paintIntervals = new List<double>(), paintCosts = new List<double>(), paintAges = new List<double>();
        private readonly Bitmap[] pool = new Bitmap[2], referencePool = new Bitmap[2];
        private int backIndex;
        private int totalWindow, uniqueWindow, heldWindow;
        private long lastPaintedSequence = -1;
        private int lastPaintedGeneration;
        private long lastUniquePaint;
        private Bitmap identityTransitionBlur;
        private bool identityTransitionWaiting;
        private bool identityTransitionFading;
        private bool identityTransitionFadePainted;
        private long identityTransitionStarted;
        public bool IsIdentityTransitionActive { get { return identityTransitionBlur != null; } }
        public bool IsIdentityTransitionFading { get { return identityTransitionFading; } }
        // Latched by the paint path itself: validation can prove a fast hot-swap
        // really produced a blended frame even when the worker acknowledgement
        // arrives only after the short fade has already completed.
        public bool IdentityTransitionFadePainted { get { return identityTransitionFadePainted; } }

        // Fires on every unique, non-held paint so hosts can prove the surface
        // kept advancing while the owning UI thread was stalled.
        public event Action UniquePainted;

        public VideoSurface()
        {
            DoubleBuffered = true;
            ResizeRedraw = true;
            BackColor = Color.Black;
            splitFadeClock.Tick += (s, a) => {
                long now = Stopwatch.GetTimestamp();
                StepSplitFade((now - splitFadeStamp) / (double)Stopwatch.Frequency);
                splitFadeStamp = now;
            };
        }

        public double SplitOverlayAlpha { get { return splitAlpha; } }

        // Divider visibility follows pointer proximity: fully opaque while
        // dragging or on the line, fading to nothing beyond the far radius.
        private double SplitProximityTarget()
        {
            if (splitDragging) return 1;
            if (splitMouseX < 0) return 0;
            var area = FrameDestination();
            if (area.Width < 8) return 0;
            double distance = Math.Abs(splitMouseX - SplitDividerX(area));
            double near = Ui.S(16), far = Ui.S(110);
            return Math.Max(0, Math.Min(1, (far - distance) / (far - near)));
        }

        private void UpdateSplitFade()
        {
            if (!splitCompareEnabled) return;
            if (Math.Abs(SplitProximityTarget() - splitAlpha) <= .001 || splitFadeClock.Enabled) return;
            splitFadeStamp = Stopwatch.GetTimestamp();
            splitFadeClock.Start();
        }

        // Brightens quickly on approach and fades out over about two seconds
        // once the pointer leaves the divider's proximity band.
        internal void StepSplitFade(double seconds)
        {
            double target = SplitProximityTarget();
            bool rising = target > splitAlpha;
            double next = rising ? Math.Min(target, splitAlpha + 8.0 * seconds) : Math.Max(target, splitAlpha - .5 * seconds);
            if (Math.Abs(next - splitAlpha) > .0001) { splitAlpha = next; Invalidate(); }
            if (Math.Abs(target - splitAlpha) <= .001)
            {
                splitAlpha = target;
                splitFadeClock.Stop();
            }
        }

        public bool SplitCompareEnabled
        {
            get { return splitCompareEnabled; }
            set
            {
                if (splitCompareEnabled == value) return;
                splitCompareEnabled = value;
                if (!value) { EndSplitDrag(); splitAlpha = 0; splitFadeClock.Stop(); }
                Invalidate();
                UpdateSplitFade();
            }
        }

        public bool SplitDragEnabled
        {
            get { return splitDragEnabled; }
            set
            {
                splitDragEnabled = value;
                if (!value) EndSplitDrag();
            }
        }

        public bool SplitDragInProgress { get { return splitDragging; } }

        public event Action<double> SplitPositionChanged;

        public double SplitPosition
        {
            get { return splitPosition; }
            set
            {
                double clamped = Math.Max(.05, Math.Min(.95, value));
                if (Math.Abs(splitPosition - clamped) < .0001) return;
                splitPosition = clamped;
                var changed = SplitPositionChanged;
                if (changed != null) changed(splitPosition);
                Invalidate();
                UpdateSplitFade();
            }
        }

        public bool HasSplitReference
        {
            get
            {
                return referenceFrame != null && Frame != null &&
                    referenceFrameSequence == FrameSequence && referenceFrameGeneration == FrameGeneration &&
                    referenceFrame.Width == Frame.Width && referenceFrame.Height == Frame.Height;
            }
        }

        public void SetSplitReference(Bitmap reference, long sequence, int generation)
        {
            referenceFrame = reference;
            referenceFrameSequence = reference == null ? -1 : sequence;
            referenceFrameGeneration = reference == null ? 0 : generation;
        }

        private bool SplitPaintingActive()
        {
            return splitCompareEnabled && HasSplitReference && identityTransitionBlur == null;
        }

        private void RecordPaint()
        {
            long finished = Stopwatch.GetTimestamp();
            totalWindow++;
            if (IsHeldFrame) { heldWindow++; return; }
            if (FrameSequence == lastPaintedSequence && FrameGeneration == lastPaintedGeneration) return;
            uniqueWindow++;
            var painted = UniquePainted;
            if (painted != null) painted();
            if (lastUniquePaint != 0)
                paintIntervals.Add((finished - lastUniquePaint) * 1000.0 / Stopwatch.Frequency);
            lastUniquePaint = finished;
            paintCosts.Add(LastPaintMs);
            if (CaptureQpc != 0)
                paintAges.Add((finished - CaptureQpc) * 1000.0 / Stopwatch.Frequency);
            lastPaintedSequence = FrameSequence;
            lastPaintedGeneration = FrameGeneration;
        }

        public PaintStats ConsumePaintStats()
        {
            var result = new PaintStats {
                Total = totalWindow, Unique = uniqueWindow, Held = heldWindow,
                IntervalMean = MetricMath.Mean(paintIntervals), IntervalP95 = MetricMath.Percentile(paintIntervals, 95),
                IntervalP99 = MetricMath.Percentile(paintIntervals, 99), CostMean = MetricMath.Mean(paintCosts),
                CostP95 = MetricMath.Percentile(paintCosts, 95), CostP99 = MetricMath.Percentile(paintCosts, 99),
                AgeMean = MetricMath.Mean(paintAges), AgeP95 = MetricMath.Percentile(paintAges, 95),
                AgeP99 = MetricMath.Percentile(paintAges, 99)
            };
            totalWindow = uniqueWindow = heldWindow = 0;
            paintIntervals.Clear();
            paintCosts.Clear();
            paintAges.Clear();
            return result;
        }

        // Avatar/identity hot-swaps use a derivative of the last already
        // visible transformed frame as a loading veil.  The hold is deliberately
        // unbounded: selection failure must never expose a stale sharp frame or
        // flash black while the user is converging on a working identity.  Raw
        // passthrough imagery is never eligible for this treatment.
        internal bool BeginIdentityBlurHold()
        {
            if (!bitmapCurrent || Frame == null || IsPassthroughFrame || IsManualCameraFrame ||
                Stopwatch.GetTimestamp() >= FrameUntil) return false;
            Bitmap blurred;
            try { blurred = CreateBlurredBitmap(Frame); }
            catch (OutOfMemoryException) { return false; }
            var previous = identityTransitionBlur;
            referenceFrame = null;
            referenceFrameSequence = -1;
            referencePending = false;
            identityTransitionBlur = blurred;
            identityTransitionWaiting = true;
            identityTransitionFading = false;
            identityTransitionFadePainted = false;
            Frame = blurred;
            bitmapCurrent = true;
            IsHeldFrame = true;
            FrameUntil = long.MaxValue;
            Invalidate();
            // The barrier is dispatched immediately after this method returns;
            // present the derivative synchronously so even a very fast switch
            // cannot leave the sharp pre-swap frame visible throughout loading.
            Update();
            if (previous != null) previous.Dispose();
            return true;
        }

        private static Bitmap CreateBlurredBitmap(Bitmap source)
        {
            // Canonical composition lives in OutputComposition so the window
            // veil and any program-output sink veil are the same pixels.
            return OutputComposition.CreateBlurredBitmap(source);
        }

        private void ClearIdentityTransition()
        {
            identityTransitionWaiting = false;
            identityTransitionFading = false;
            if (identityTransitionBlur != null)
            {
                identityTransitionBlur.Dispose();
                identityTransitionBlur = null;
            }
        }

        internal void StartIdentityTransitionIfPending()
        {
            if (!identityTransitionWaiting || identityTransitionBlur == null) return;
            identityTransitionWaiting = false;
            identityTransitionFading = true;
            identityTransitionStarted = Stopwatch.GetTimestamp();
            IsHeldFrame = true;
        }

        private static int IdentityFadeMilliseconds()
        {
            return OutputComposition.IdentityFadeMilliseconds();
        }

        // Two reusable Format24bppRgb surfaces: the caller fills the back
        // buffer, CommitFrame swaps it front, and Clear zeroes both.
        public Bitmap BeginUpdate(int width, int height)
        {
            referencePending = false;
            for (int i = 0; i < pool.Length; i++)
                if (pool[i] == null || pool[i].Width != width || pool[i].Height != height)
                {
                    if (pool[i] != null) pool[i].Dispose();
                    pool[i] = new Bitmap(width, height, PixelFormat.Format24bppRgb);
                }
            return pool[backIndex];
        }

        // Optional same-capture camera reference used only by the Studio split
        // comparison.  It shares the main buffer swap generation so a reference
        // can never be paired with a later transformed frame.
        public Bitmap BeginReferenceUpdate(int width, int height)
        {
            int i = backIndex;
            if (referencePool[i] == null || referencePool[i].Width != width || referencePool[i].Height != height)
            {
                if (referencePool[i] != null) referencePool[i].Dispose();
                referencePool[i] = new Bitmap(width, height, PixelFormat.Format24bppRgb);
            }
            referencePending = true;
            return referencePool[i];
        }

        internal void MarkFrameBitmapCurrent()
        {
            bitmapCurrent = true;
        }

        public void CommitFrame(long sequence, int generation, bool held, long deadlineQpc)
        {
            Frame = pool[backIndex];
            referenceFrame = referencePending ? referencePool[backIndex] : null;
            referenceFrameSequence = referencePending ? sequence : -1;
            referenceFrameGeneration = referencePending ? generation : 0;
            referencePending = false;
            bitmapCurrent = true;
            backIndex ^= 1;
            FrameSequence = sequence;
            FrameGeneration = generation;
            IsHeldFrame = held;
            FrameUntil = deadlineQpc;
            StartIdentityTransitionIfPending();
            Invalidate();
        }

        // Metadata-only commit used while the owning window is minimized: skip
        // the LockBits copy entirely but keep sequence, hold and expiry state
        // consistent so paints resume correctly after a restore.
        public void CommitFrameMeta(long sequence, int generation, bool held, long deadlineQpc)
        {
            bitmapCurrent = false;
            referenceFrame = null;
            referenceFrameSequence = -1;
            referencePending = false;
            FrameSequence = sequence;
            FrameGeneration = generation;
            IsHeldFrame = held;
            FrameUntil = deadlineQpc;
        }

        public void ClearSurface()
        {
            Frame = null;
            bitmapCurrent = false;
            FrameSequence = -1;
            CaptureQpc = 0;
            IsHeldFrame = false;
            IsPassthroughFrame = false;
            IsManualCameraFrame = false;
            referenceFrame = null;
            referenceFrameSequence = -1;
            referencePending = false;
            lastPaintedSequence = -1;
            ClearIdentityTransition();
            foreach (var bitmap in pool) if (bitmap != null) ZeroBitmap(bitmap);
            foreach (var bitmap in referencePool) if (bitmap != null) ZeroBitmap(bitmap);
            Invalidate();
        }

        // Called on the owning UI thread; copy pixels rather than GUI paint.
        internal Bitmap CloneFreshFrame(long captureDeadlineQpc)
        {
            if (!bitmapCurrent || Frame == null || IsHeldFrame ||
                Stopwatch.GetTimestamp() >= Math.Min(FrameUntil, captureDeadlineQpc)) return null;
            return Frame.Clone(new Rectangle(0, 0, Frame.Width, Frame.Height), Frame.PixelFormat);
        }

        private static byte[] zeroRow;

        internal static void ZeroBitmap(Bitmap bitmap)
        {
            var area = new Rectangle(0, 0, bitmap.Width, bitmap.Height);
            var data = bitmap.LockBits(area, ImageLockMode.WriteOnly, PixelFormat.Format24bppRgb);
            try
            {
                int rowBytes = Math.Abs(data.Stride);
                if (zeroRow == null || zeroRow.Length < rowBytes)
                    zeroRow = new byte[rowBytes];
                for (int y = 0; y < bitmap.Height; y++)
                    Marshal.Copy(zeroRow, 0, data.Scan0 + y * data.Stride, rowBytes);
            }
            finally { bitmap.UnlockBits(data); }
        }

        // Contiguous BGR24 into a Format24bppRgb target (GDI+ 24bpp memory is
        // B,G,R byte order, matching the shared-memory wire format exactly).
        internal static void FillBitmap(Bitmap target, byte[] bgr, int width, int height, int stride)
        {
            var area = new Rectangle(0, 0, width, height);
            var data = target.LockBits(area, ImageLockMode.WriteOnly, PixelFormat.Format24bppRgb);
            try
            {
                if (data.Stride == stride)
                    Marshal.Copy(bgr, 0, data.Scan0, stride * height);
                else
                    for (int y = 0; y < height; y++)
                        Marshal.Copy(bgr, y * stride, data.Scan0 + y * data.Stride, width * 3);
            }
            finally { target.UnlockBits(data); }
        }

        internal static void FillBitmapFrom(Bitmap target, Bitmap source)
        {
            if (source.PixelFormat == PixelFormat.Format24bppRgb)
            {
                var area = new Rectangle(0, 0, source.Width, source.Height);
                var from = source.LockBits(area, ImageLockMode.ReadOnly, PixelFormat.Format24bppRgb);
                var to = target.LockBits(area, ImageLockMode.WriteOnly, PixelFormat.Format24bppRgb);
                try
                {
                    int rowBytes = source.Width * 3;
                    var row = new byte[rowBytes];
                    for (int y = 0; y < source.Height; y++)
                    {
                        Marshal.Copy(from.Scan0 + y * from.Stride, row, 0, rowBytes);
                        Marshal.Copy(row, 0, to.Scan0 + y * to.Stride, rowBytes);
                    }
                }
                finally { source.UnlockBits(from); target.UnlockBits(to); }
                return;
            }
            using (var graphics = Graphics.FromImage(target))
                graphics.DrawImageUnscaled(source, 0, 0);
        }

        // Inverse of the exact centered/fit/mirrored transform used by OnPaint.
        // Returning normalized coordinates keeps click commands independent of
        // capture resolution and preview size.
        public bool TryClientToFrame(Point client, out double normalizedX, out double normalizedY)
        {
            normalizedX = normalizedY = 0;
            if (Frame == null || Stopwatch.GetTimestamp() >= FrameUntil) return false;
            float scale = NativeSize ? 1 : Math.Min((float)Width / Frame.Width, (float)Height / Frame.Height);
            int w = Math.Max(1, (int)(Frame.Width * scale)), h = Math.Max(1, (int)(Frame.Height * scale));
            int left = (Width - w) / 2, top = (Height - h) / 2;
            if (client.X < left || client.X >= left + w || client.Y < top || client.Y >= top + h) return false;
            float frameX = (client.X - left) / (float)w * Frame.Width;
            float frameY = (client.Y - top) / (float)h * Frame.Height;
            if (Mirror) frameX = Frame.Width - 1 - frameX;
            normalizedX = Math.Max(0.0, Math.Min(1.0, frameX / Frame.Width));
            normalizedY = Math.Max(0.0, Math.Min(1.0, frameY / Frame.Height));
            return true;
        }

        protected override void Dispose(bool disposing)
        {
            if (disposing)
            {
                ClearIdentityTransition();
                foreach (var bitmap in pool) if (bitmap != null) bitmap.Dispose();
                foreach (var bitmap in referencePool) if (bitmap != null) bitmap.Dispose();
                splitFadeClock.Dispose();
            }
            base.Dispose(disposing);
        }

        private void DrawFrameBitmap(Graphics graphics, Bitmap image, int x, int y, int width, int height, float alpha)
        {
            if (alpha <= 0.001f) return;
            if (!Mirror && width == image.Width && height == image.Height && alpha >= .999f)
            {
                graphics.DrawImageUnscaled(image, x, y);
                return;
            }
            var destination = Mirror ? new[] { new Point(x + width, y), new Point(x, y), new Point(x + width, y + height) }
                : new[] { new Point(x, y), new Point(x + width, y), new Point(x, y + height) };
            if (alpha >= .999f)
            {
                graphics.DrawImage(image, destination);
                return;
            }
            var matrix = new ColorMatrix();
            matrix.Matrix33 = alpha;
            using (var attributes = new ImageAttributes())
            {
                attributes.SetColorMatrix(matrix, ColorMatrixFlag.Default, ColorAdjustType.Bitmap);
                graphics.DrawImage(image, destination, new Rectangle(0, 0, image.Width, image.Height),
                    GraphicsUnit.Pixel, attributes);
            }
        }

        private Rectangle FrameDestination()
        {
            if (Frame == null) return Rectangle.Empty;
            float scale = NativeSize ? 1 : Math.Min((float)Width / Frame.Width, (float)Height / Frame.Height);
            int w = Math.Max(1, (int)(Frame.Width * scale)), h = Math.Max(1, (int)(Frame.Height * scale));
            return new Rectangle((Width - w) / 2, (Height - h) / 2, w, h);
        }

        private static void DrawImageSegment(Graphics graphics, Bitmap image, RectangleF source, RectangleF destination, bool mirror)
        {
            if (source.Width <= 0 || source.Height <= 0 || destination.Width <= 0 || destination.Height <= 0) return;
            var points = mirror ?
                new[] { new PointF(destination.Right, destination.Top), new PointF(destination.Left, destination.Top), new PointF(destination.Right, destination.Bottom) } :
                new[] { new PointF(destination.Left, destination.Top), new PointF(destination.Right, destination.Top), new PointF(destination.Left, destination.Bottom) };
            graphics.DrawImage(image, points, source, GraphicsUnit.Pixel);
        }

        private void DrawSplitComparison(Graphics graphics, int x, int y, int width, int height)
        {
            float fraction = (float)splitPosition;
            float rawWidth = width * fraction, transformedWidth = width - rawWidth;
            var left = new RectangleF(x, y, rawWidth, height);
            var right = new RectangleF(x + rawWidth, y, transformedWidth, height);
            float referenceWidth = referenceFrame.Width, transformedSourceWidth = Frame.Width;
            RectangleF referenceSource, transformedSource;
            if (!Mirror)
            {
                referenceSource = new RectangleF(0, 0, referenceWidth * fraction, referenceFrame.Height);
                transformedSource = new RectangleF(transformedSourceWidth * fraction, 0,
                    transformedSourceWidth * (1 - fraction), Frame.Height);
            }
            else
            {
                referenceSource = new RectangleF(referenceWidth * (1 - fraction), 0,
                    referenceWidth * fraction, referenceFrame.Height);
                transformedSource = new RectangleF(0, 0, transformedSourceWidth * (1 - fraction), Frame.Height);
            }
            DrawImageSegment(graphics, referenceFrame, referenceSource, left, Mirror);
            DrawImageSegment(graphics, Frame, transformedSource, right, Mirror);
        }

        private void DrawSplitOverlay(Graphics graphics, int x, int y, int width, int height)
        {
            int splitX = x + (int)Math.Round(width * splitPosition);
            int fade = (int)Math.Round(255 * splitAlpha);
            if (fade <= 0) fade = 0;
            using (var backing = new Pen(Color.FromArgb(190 * fade / 255, 0, 0, 0), Math.Max(3f, Ui.S(4f))))
                graphics.DrawLine(backing, splitX, y, splitX, y + height);
            using (var line = new Pen(Color.FromArgb(fade, Ui.Cyan), Math.Max(1.2f, Ui.S(1.5f))))
                graphics.DrawLine(line, splitX, y, splitX, y + height);

            // In narrow/short surfaces the decorative handle would cover the
            // comparison itself; keep the functional divider and omit chrome.
            if (width < Ui.S(150) || height < Ui.S(70)) return;

            int handleW = Math.Max(9, Ui.S(11)), handleH = Math.Max(34, Ui.S(48));
            var handle = new Rectangle(splitX - handleW / 2, y + height / 2 - handleH / 2, handleW, handleH);
            using (var path = Ui.Rounded(handle, handleW / 2))
            {
                Ui.FillPath(graphics, path, Color.FromArgb(212 * fade / 255, 8, 12, 18));
                Ui.StrokePath(graphics, path, Color.FromArgb(fade, Ui.Blend(Ui.Cyan, Ui.Spectral, .25)), 1.1f);
            }
            using (var grip = new Pen(Color.FromArgb(fade, Ui.Cyan), 1f))
                for (int i = -1; i <= 1; i++)
                    graphics.DrawLine(grip, splitX + i * 3, handle.Top + Ui.S(10), splitX + i * 3, handle.Bottom - Ui.S(10));

            Size rawSize = TextRenderer.MeasureText("RAW", Ui.MonoSmall);
            Size transformedSize = TextRenderer.MeasureText("TRANSFORMED", Ui.MonoSmall);
            using (var brush = new SolidBrush(Color.FromArgb(150, 0, 0, 0)))
            {
                graphics.FillRectangle(brush, x + Ui.S(8), y + Ui.S(8), rawSize.Width + Ui.S(10), rawSize.Height + Ui.S(5));
                graphics.FillRectangle(brush, x + width - transformedSize.Width - Ui.S(18), y + Ui.S(8),
                    transformedSize.Width + Ui.S(10), transformedSize.Height + Ui.S(5));
            }
            TextRenderer.DrawText(graphics, "RAW", Ui.MonoSmall,
                new Rectangle(x + Ui.S(13), y + Ui.S(10), rawSize.Width + Ui.S(4), rawSize.Height + Ui.S(3)), Ui.Cyan,
                TextFormatFlags.NoPrefix | TextFormatFlags.NoPadding);
            TextRenderer.DrawText(graphics, "TRANSFORMED", Ui.MonoSmall,
                new Rectangle(x + width - transformedSize.Width - Ui.S(13), y + Ui.S(10), transformedSize.Width + Ui.S(4), rawSize.Height + Ui.S(3)),
                Ui.Spectral, TextFormatFlags.NoPrefix | TextFormatFlags.NoPadding);
        }

        private int SplitDividerX(Rectangle area)
        {
            return area.Left + (int)Math.Round(area.Width * splitPosition);
        }

        private bool HitSplitDivider(Point client)
        {
            if (!splitDragEnabled || !SplitPaintingActive()) return false;
            var area = FrameDestination();
            if (area.Width < 8 || client.Y < area.Top || client.Y > area.Bottom) return false;
            return Math.Abs(client.X - SplitDividerX(area)) <= Math.Max(7, Ui.S(9));
        }

        private void UpdateSplitPosition(int clientX)
        {
            var area = FrameDestination();
            if (area.Width < 8) return;
            SplitPosition = (clientX - area.Left) / (double)area.Width;
        }

        private void EndSplitDrag()
        {
            if (!splitDragging) return;
            splitDragging = false;
            Capture = false;
            if (Cursor == Cursors.SizeWE) Cursor = Cursors.Default;
            UpdateSplitFade();
        }

        protected override void OnMouseDown(MouseEventArgs e)
        {
            base.OnMouseDown(e);
            if (e.Button != MouseButtons.Left || !HitSplitDivider(e.Location)) return;
            splitDragging = true;
            Capture = true;
            UpdateSplitPosition(e.X);
        }

        protected override void OnMouseMove(MouseEventArgs e)
        {
            base.OnMouseMove(e);
            splitMouseX = e.X;
            UpdateSplitFade();
            if (splitDragging)
            {
                UpdateSplitPosition(e.X);
                Cursor = Cursors.SizeWE;
            }
            else if (HitSplitDivider(e.Location)) Cursor = Cursors.SizeWE;
            else if (Cursor == Cursors.SizeWE) Cursor = Cursors.Default;
        }

        protected override void OnMouseUp(MouseEventArgs e)
        {
            base.OnMouseUp(e);
            if (e.Button == MouseButtons.Left) EndSplitDrag();
        }

        protected override void OnMouseLeave(EventArgs e)
        {
            base.OnMouseLeave(e);
            splitMouseX = -1;
            UpdateSplitFade();
            if (!splitDragging && Cursor == Cursors.SizeWE) Cursor = Cursors.Default;
        }

        protected override void OnPaint(PaintEventArgs e)
        {
            long now = Stopwatch.GetTimestamp();
            if (Frame != null && now < FrameUntil)
            {
                long started = now;
                float scale = NativeSize ? 1 : Math.Min((float)Width / Frame.Width, (float)Height / Frame.Height);
                int w = (int)(Frame.Width * scale), h = (int)(Frame.Height * scale);
                int x = (Width - w) / 2, y = (Height - h) / 2;
                e.Graphics.InterpolationMode = InterpolationMode.Bilinear;

                bool fading = identityTransitionFading && identityTransitionBlur != null;
                float newFrameAlpha = 1f;
                if (fading)
                {
                    int duration = IdentityFadeMilliseconds();
                    double progress = duration <= 0 ? 1.0 :
                        (now - identityTransitionStarted) * 1000.0 / Stopwatch.Frequency / duration;
                    if (progress >= 1.0)
                    {
                        ClearIdentityTransition();
                        IsHeldFrame = false;
                        fading = false;
                    }
                    else
                        newFrameAlpha = (float)Math.Max(0.0, Math.Min(1.0, Motion.EaseInOutCubic(progress)));
                }

                if (fading)
                {
                    identityTransitionFadePainted = true;
                    DrawFrameBitmap(e.Graphics, identityTransitionBlur, x, y, w, h, 1f);
                    DrawFrameBitmap(e.Graphics, Frame, x, y, w, h, newFrameAlpha);
                    // The fade is paint-driven so it advances even when the first
                    // post-switch frame is followed by a temporary frame gap.
                    Invalidate();
                }
                else if (SplitPaintingActive())
                {
                    DrawSplitComparison(e.Graphics, x, y, w, h);
                    if (SplitOverlayVisible) DrawSplitOverlay(e.Graphics, x, y, w, h);
                }
                else
                    DrawFrameBitmap(e.Graphics, Frame, x, y, w, h, 1f);

                LastPaintMs = (Stopwatch.GetTimestamp() - started) * 1000.0 / Stopwatch.Frequency;
                RecordPaint();
                base.OnPaint(e);
                return;
            }

            if (Studio && Width > Ui.S(80) && Height > Ui.S(46))
                DrawStudioEmptyState(e.Graphics);
            base.OnPaint(e);
        }

        // Preview-only composition. The controls and the painted copy share
        // vertical geometry so neither covers the other on a short viewport.
        internal int StandbyActionTop
        {
            get { return Math.Max(0, Math.Min(Height - StandbyActionHeight - Ui.S(10), Height / 2 + Ui.S(86))); }
        }

        private void DrawSetupChecks(Graphics g, int y)
        {
            string[] labels = { "Models", "Camera", "Face source" };
            int diameter = Ui.S(23), gap = Ui.S(8), join = Ui.S(48);
            int[] widths = labels.Select(label => TextRenderer.MeasureText(label, Ui.SmallStrong).Width + diameter + gap).ToArray();
            int total = widths.Sum() + join * 2;
            if (Width < total + Ui.S(22)) return;
            int x = (Width - total) / 2;
            bool next = true;
            for (int i = 0; i < labels.Length; i++)
            {
                bool done = ((int)SetupChecks.Value & (1 << i)) != 0;
                Color tone = done ? Ui.Success : next ? Ui.GoldDim : Ui.Muted;
                var circle = new Rectangle(x, y, diameter, diameter);
                using (var fill = new SolidBrush(Ui.Blend(Ui.Ink, tone, done || next ? .17 : .06))) g.FillEllipse(fill, circle);
                using (var pen = new Pen(Ui.Blend(Ui.Ink, tone, done || next ? .85 : .48))) g.DrawEllipse(pen, circle);
                if (done) FluxIcons.Draw(g, FluxIcon.Check, Rectangle.Inflate(circle, -Ui.S(3), -Ui.S(3)), tone, Ui.S(1.7f));
                else TextRenderer.DrawText(g, (i + 1).ToString(CultureInfo.InvariantCulture), Ui.SmallStrong, circle, tone,
                    TextFormatFlags.HorizontalCenter | TextFormatFlags.VerticalCenter | TextFormatFlags.NoPadding);
                TextRenderer.DrawText(g, labels[i], Ui.SmallStrong, new Rectangle(circle.Right + gap, y, widths[i] - diameter - gap, diameter),
                    done ? Ui.Spectral : tone, TextFormatFlags.NoPrefix | TextFormatFlags.VerticalCenter | TextFormatFlags.SingleLine);
                if (!done) next = false;
                x += widths[i];
                if (i < 2)
                    using (var pen = new Pen(done ? Ui.CyanDim : Ui.Structure))
                        g.DrawLine(pen, x + gap, y + diameter / 2, x + join - gap, y + diameter / 2);
                x += join;
            }
        }

        private void DrawPresenterStandby(Graphics g)
        {
            int cx = Width / 2;
            int bottom = StandbyActionHeight > 0 ? StandbyActionTop - Ui.S(12) : Height - Ui.S(8);
            bool roomy = bottom >= Ui.S(234);
            bool checks = SetupChecks.HasValue && bottom >= Ui.S(175);
            int icon = roomy ? Ui.S(74) : bottom >= Ui.S(149) && !checks ? Ui.S(44) : 0;
            int contextH = !string.IsNullOrEmpty(StandbyContext) && bottom > Ui.S(106) ? Ui.S(24) : 0;
            int titleH = Ui.S(33);
            int textW = Math.Max(1, Math.Min(Ui.S(540), Width - Ui.S(42)));
            int detailH = string.IsNullOrEmpty(StandbyDetail) ? 0 :
                Math.Min(Ui.S(66), TextRenderer.MeasureText(StandbyDetail, Ui.Body, new Size(textW, 1000),
                    TextFormatFlags.NoPrefix | TextFormatFlags.WordBreak).Height + Ui.S(3));
            int stepH = checks ? Ui.S(46) : 0;
            int iconH = icon > 0 ? icon + Ui.S(15) : 0;
            int textH = stepH + titleH + contextH + detailH;
            if (textH + iconH > bottom - Ui.S(4)) iconH = icon = 0;
            int blockH = textH + iconH;
            int top = Math.Max(Ui.S(4), Math.Min(bottom - blockH, (Height - blockH - StandbyActionHeight - Ui.S(18)) / 2));

            if (!Prism.HighContrast && roomy)
            {
                int span = Math.Min(Width - Ui.S(24), Ui.S(700));
                Materials.PaintGlow(g, new Rectangle(cx - span / 2, top + stepH - Ui.S(90), span, Ui.S(246)),
                    Ui.FluxBloom, 42, .5, .5, .50, .50);
                // Camera registration marks stay entirely inside the idle viewport.
                int inset = Ui.S(24), arm = Ui.S(16);
                using (var mark = new Pen(Ui.Blend(Ui.Structure, Ui.GoldDim, .28), Ui.S(1.3f)))
                    foreach (int dx in new[] { -1, 1 })
                        foreach (int dy in new[] { -1, 1 })
                        {
                            int x = dx == 1 ? inset : Width - inset;
                            int y = dy == 1 ? inset : Height - inset;
                            g.DrawLines(mark, new[] { new Point(x + dx * arm, y), new Point(x, y), new Point(x, y + dy * arm) });
                        }
            }
            if (checks) DrawSetupChecks(g, top);
            top += stepH;
            if (icon > 0)
            {
                var emblem = new Rectangle(cx - icon / 2, top, icon, icon);
                Color accent = SetupChecks.HasValue && StandbyIcon != FluxIcon.Warning ? Ui.GoldDim : StandbyAccent;
                using (var fill = new SolidBrush(Ui.Blend(Ui.Carbon, accent, .08))) g.FillEllipse(fill, emblem);
                using (var rim = new Pen(Ui.Blend(Ui.Structure, accent, .48), Ui.S(1.3f))) g.DrawEllipse(rim, emblem);
                if (StandbyIcon == FluxIcon.Studio)
                    BrandAssets.DrawLogo(g, Rectangle.Inflate(emblem, -icon / 6, -icon / 6));
                else FluxIcons.Draw(g, StandbyIcon, Rectangle.Inflate(emblem, -icon / 4, -icon / 4), accent, Ui.S(2f));
            }
            top += iconH;
            const TextFormatFlags center = TextFormatFlags.HorizontalCenter | TextFormatFlags.NoPrefix | TextFormatFlags.EndEllipsis;
            TextRenderer.DrawText(g, StandbyTitle, Ui.Heading, new Rectangle(Ui.S(16), top, Width - Ui.S(32), titleH),
                Prism.Text, center | TextFormatFlags.SingleLine);
            top += titleH;
            if (contextH > 0)
                TextRenderer.DrawText(g, StandbyContext, Ui.BodyStrong, new Rectangle(Ui.S(16), top, Width - Ui.S(32), contextH),
                    Ui.GoldDim, center | TextFormatFlags.SingleLine);
            top += contextH;
            if (detailH > 0 && bottom - top >= Ui.Body.Height)
                TextRenderer.DrawText(g, StandbyDetail, Ui.Body, new Rectangle(cx - textW / 2, top, textW, bottom - top),
                    Ui.Muted, center | TextFormatFlags.WordBreak);
        }

        private void DrawStudioEmptyState(Graphics graphics)
        {
            graphics.SmoothingMode = SmoothingMode.AntiAlias;
            using (var brush = new SolidBrush(Ui.Ink))
                graphics.FillRectangle(brush, ClientRectangle);
            using (var brush = new LinearGradientBrush(ClientRectangle,
                Ui.Blend(Ui.Ink, Ui.Carbon, .18), Ui.Ink, 90f))
                graphics.FillRectangle(brush, ClientRectangle);

            if (StandbyTitle != null)
            {
                DrawPresenterStandby(graphics);
                return;
            }
            int cx = Width / 2;
            int cy = Height / 2 - 30;
            var emblem = new Rectangle(cx - 30, cy - 30, 60, 60);
            string title = Caption == null || Caption.Length == 0 ? "Camera standby" : Caption;
            string state = title.ToLowerInvariant();
            string detail = "FLUXFORM is ready when a verified source and identity are available.";
            Color accent = Ui.Gold;
            FluxIcon icon = FluxIcon.Studio;
            if (state.IndexOf("tracking", StringComparison.Ordinal) >= 0 ||
                state.IndexOf("no verified face", StringComparison.Ordinal) >= 0)
            {
                detail = "Face tracking is unavailable. The preview remains fail-closed; verified output resumes automatically when tracking recovers.";
                accent = Ui.Warning;
                icon = FluxIcon.Warning;
            }
            else if (state.IndexOf("waiting", StringComparison.Ordinal) >= 0 ||
                state.IndexOf("starting", StringComparison.Ordinal) >= 0 ||
                state.IndexOf("camtrix", StringComparison.Ordinal) >= 0)
            {
                detail = "Capture is initializing or reconnecting. Unverified imagery is never substituted while the engine bridge is unavailable.";
                accent = Ui.Cyan;
                icon = FluxIcon.Camera;
            }
            else if (state.IndexOf("adjust geometry", StringComparison.Ordinal) >= 0)
            {
                detail = "The active appearance is neutral. Adjust any refinement control away from neutral to enable transformed output.";
                accent = Ui.Rupture;
                icon = FluxIcon.Refinement;
            }
            else if (state.IndexOf("error", StringComparison.Ordinal) >= 0 ||
                state.IndexOf("failed", StringComparison.Ordinal) >= 0 ||
                state.IndexOf("disconnect", StringComparison.Ordinal) >= 0)
            {
                detail = "The session requires attention. Output is black by design until a verified transformed frame is available again.";
                accent = Ui.Error;
                icon = FluxIcon.Error;
            }
            using (var emblemPath = Ui.Rounded(emblem, Ui.S(12)))
            {
                Ui.FillPath(graphics, emblemPath, Ui.Blend(Ui.Carbon, accent, .055));
                Ui.StrokePath(graphics, emblemPath, Ui.Blend(Ui.Structure, accent, .34), 1);
            }
            if (icon == FluxIcon.Studio)
                BrandAssets.DrawLogo(graphics, new Rectangle(cx - 23, cy - 23, 46, 46));
            else
                FluxIcons.Draw(graphics, icon, new Rectangle(cx - 13, cy - 13, 26, 26), accent, 1.8f);

            TextRenderer.DrawText(graphics, title, Ui.Subhead,
                new Rectangle(32, cy + 36, Width - 64, 24), Ui.Spectral,
                TextFormatFlags.HorizontalCenter | TextFormatFlags.NoPrefix | TextFormatFlags.EndEllipsis);
            TextRenderer.DrawText(graphics, detail,
                Ui.Small, new Rectangle(40, cy + 60, Width - 80, 40), Ui.Muted,
                TextFormatFlags.HorizontalCenter | TextFormatFlags.WordBreak | TextFormatFlags.NoPrefix);
        }
    }

    internal sealed partial class Portal : Form
    {
        private const string Version = "2.1.5";
        private readonly string root = AppDomain.CurrentDomain.BaseDirectory;

        // Shell regions (PRISMATIX IV).  right remains a FlowLayoutPanel because
        // the existing editor partials compose into it; the shell decides where
        // its host is shown.  Construction lives in Shell.cs.
        private FlowLayoutPanel right;
        private FluxScrollView rightScroll;
        private Panel inspectorPanel, workspaceCanvas, previewCard;
        private FlowLayoutPanel workspaceContent;
        private Label status, diag, session;
        private Label previewMeta, previewTitle;
        private FluxButton screenshotButton;
        private readonly VideoSurface preview = new VideoSurface { Dock = DockStyle.Fill, Studio = true,
            AccessibleName = "Transformed preview" };
        private readonly Timer clock = new Timer { Interval = 25 };
        private readonly Timer applyClock = new Timer { Interval = 140 };
        private readonly Timer workspaceResizeClock = new Timer { Interval = 180 };
        private readonly Timer queryDotsClock = new Timer { Interval = 420 };
        private readonly ToolTip hints = Ui.SharedTooltip();
        private Dictionary<string, object> geometry = Profiles.Neutral(), saved = Profiles.Neutral();
        private string source, python, activeFile, page = "Studio", preset = "Balanced";
        private string refinementFocus;
        private string gpu = "Run camera discovery for NVIDIA information.";
        private string cameraNote = "The portable runtime validates automatically, then discovers cameras.";
        private int width = 1280, height = 720, fps = 30;
        private int guiFrames, cleanFrames;
        private double guiFps, cleanFps;
        private readonly List<double> displayIntervals = new List<double>(), decodeTimes = new List<double>();
        private readonly List<double> bitmapUpdateTimes = new List<double>();
        private readonly List<double> displayAges = new List<double>();
        private int displayExpired, displayDecodeFailed;
        private long lastDisplayFrame;
        private long statsSince, frameUntil, lastCaptureDeadline;
        private Dictionary<string, object> metrics;
        private readonly List<Dictionary<string, object>> metricHistory = new List<Dictionary<string, object>>();
        private bool synthetic, closing, applying, testRun, benchmarkActive;
        private bool exitFadeActive, exitFadeComplete;
        private bool queryingValue;
        private int queryDots;

        // While a discovery/validation query runs, the "Finding cameras" busy
        // labels cycle their trailing dots on queryDotsClock.  Static motion
        // mode leaves a plain ellipsis instead.
        private bool querying
        {
            get { return queryingValue; }
            set
            {
                if (queryingValue == value) return;
                queryingValue = value;
                queryDots = 0;
                if (value && Motion.InteractionEnabled) queryDotsClock.Start();
                else queryDotsClock.Stop();
            }
        }
        private bool strictApplyBlackout, applyBarrier;
        private OutputPolicy outputPolicy = OutputPolicy.Adaptive;
        private int continuityHoldMs = 750;
        private string schedulerProfile = "Balanced";
        private string schedulerPriority = "normal";
        private string schedulerAffinity = "os";
        private string compositorMode = "full";
        private Engine engine, probe;
        private CleanOutputHost output;
        private VirtualCameraOutputSink virtualCameraSink;

        private void InstallVirtualCameraDriver()
        {
            // The one-time elevated step.  Elevation is explicit (runas verb —
            // the user consents at the UAC prompt), the script performs the
            // Frame Server copy-window restart proven necessary for a loaded
            // DLL, and the settings surface refreshes detection afterwards.
            string script = Path.Combine(root, "vcam", "Install-Vcam.ps1");
            if (!File.Exists(script))
            {
                FluxDialog.Inform(this, "FLUXFORM", "The virtual camera add-on is not present in this tree.", FluxIcon.Info);
                return;
            }
            try
            {
                var start = new ProcessStartInfo("powershell.exe",
                    "-NoProfile -ExecutionPolicy Bypass -File \"" + script + "\"");
                start.Verb = "runas";
                start.UseShellExecute = true;
                var process = Process.Start(start);
                if (process == null) return;
                process.WaitForExit();
                BeginInvoke(new Action(() => Navigate(page)));
            }
            catch (System.ComponentModel.Win32Exception) { /* user canceled the UAC prompt */ }
        }

        private void ApplyVirtualCameraToggle()
        {
            if (VirtualCameraProbe.Enabled && output == null) OpenOutput(false);
            var host = output;
            if (host == null) return;
            if (VirtualCameraProbe.Enabled)
            {
                if (virtualCameraSink == null) virtualCameraSink = new VirtualCameraOutputSink();
                host.AddProgramOutputSink(virtualCameraSink);
            }
            else if (virtualCameraSink != null)
            {
                var sink = virtualCameraSink;
                virtualCameraSink = null;
                host.RemoveProgramOutputSink(sink);
                // Disposing the sink writes black and removes the session
                // camera.  Merely detaching it would leave the last frame
                // frozen in receiver applications even though the operator
                // turned the device off.
                sink.Dispose();
                if (!host.IsOpen && !host.HasProgramOutputSinks)
                {
                    // Once the hidden window has no remaining byte-oriented
                    // consumer it has no reason to keep its STA thread and
                    // deadline timer alive.
                    if (ReferenceEquals(output, host)) output = null;
                    if (engine != null) engine.AttachCleanOutput(null);
                    host.Dispose();
                }
            }
        }
        private readonly List<CameraChoice> cameras = new List<CameraChoice>();
        private CameraChoice camera;
        private int inspectorWidth = 392;
        private bool navCollapsed, inspectorVisible = true;
        private bool tipsEnabled = true;
        private readonly HashSet<string> seenTips = new HashSet<string>(StringComparer.Ordinal);
        private const string TipCameraBackend = "camera_backend";
        private const string TipSliderReset = "slider_reset";
        private FluxTipBubble activeTip;
        private string activeTipId;
        private readonly HashSet<string> pendingTips = new HashSet<string>(StringComparer.Ordinal);

        private sealed class CameraChoice
        {
            public string Id, Name, Backend, Class;
            public override string ToString() { return Name + " / " + Backend.ToUpperInvariant() + " / " + Class; }
        }

        public Portal(string[] args)
        {
            SetStyle(ControlStyles.OptimizedDoubleBuffer | ControlStyles.AllPaintingInWmPaint, true);
            Text = "FLUXFORM   /   " + Version + "   /   WINDOWS x64";
            Font = Ui.Body;
            BrandAssets.Apply(this);
            AutoScaleMode = AutoScaleMode.Dpi;
            StartPosition = FormStartPosition.CenterScreen;
            // CORRUPTURE custom chrome: the command header doubles as the
            // caption, so the stock title bar is removed entirely.  The 1 px
            // padding leaves a rim the form paints as the window edge.
            FormBorderStyle = FormBorderStyle.None;
            Padding = new Padding(1);
            BackColor = Ui.Void;
            ClientSize = new Size(Ui.S(1440), Ui.S(860));
            MinimumSize = new Size(Ui.S(760), Ui.S(420));
            BackColor = Ui.Void;
            ForeColor = Ui.Spectral;
            KeyPreview = true;
            InstallWindowChrome();
            Motion.ApplyMode(Motion.OperatingSystemDefault());
            string motionOverride = Environment.GetEnvironmentVariable("FLUXFORM_MOTION_MODE");
            MotionMode requestedMotion;
            if (!string.IsNullOrWhiteSpace(motionOverride) && Enum.TryParse(motionOverride, true, out requestedMotion) &&
                Enum.IsDefined(typeof(MotionMode), requestedMotion))
                Motion.ApplyMode(requestedMotion);
            python = Path.Combine(root, "runtime", "python.exe");
            source = Path.Combine(root, "vendor", "dot", "src", "dot");
            VoiceAudit.Configure(root, Version);

            BuildShell();

            clock.Tick += (s, e) => Poll();
            applyClock.Tick += (s, e) => {
                applyClock.Stop();
                if (engine != null)
                {
                    // Soft revisions keep preview and clean output live; a
                    // barrier releases the clean-output suppression applied in
                    // Changed().  Extend the bounded continuity hold at the
                    // actual dispatch instant, not merely when the debounced
                    // edit was first made.
                    bool barrierDispatch = applyBarrier;
                    if (!barrierDispatch) HoldSoftRevisionOutput();
                    engine.Apply(geometry, barrierDispatch, gpen);
                    applyBarrier = false;
                    // Suppression is recomputed from its owners (barrier
                    // debounce, privacy cut) rather than cleared outright, so
                    // a cut held across this dispatch stays dark.
                    RefreshCleanOutputSuppression();
                }
                applying = false;
            };
            queryDotsClock.Tick += (s, e) => TickQueryDots();
            testRun = args.Length == 4 && (args[0] == "--observatory-test" || args[0] == "--test" || args[0] == "--alpha1-test" || args[0] == "--render-test") ||
                      args.Length == 8 && (args[0] == "--heartlink-test" || args[0] == "--alpha2-test" ||
                      args[0] == "--alpha3-test" || args[0] == "--beta-test" ||
                      args[0] == "--identity-transition-test" ||
                      args[0] == "--blemish-ui-test" || args[0] == "--benchmark-run" || args[0] == "--studio-tour") ||
                      args.Length == 3 && (args[0] == "--visual-audit" || args[0] == "--voice-test" || args[0] == "--spectrix-audit" ||
                      args[0] == "--voice-model-bench") ||
                      args.Length == 2 && (args[0] == "--authoring-test" || args[0] == "--resonance-test" ||
                      args[0] == "--voice-device-matrix" || args[0] == "--voice-soak" || args[0] == "--voice-loopback" || args[0] == "--voice-audit-stress" ||
                      args[0] == "--voice-wizard-test" ||
                      args[0] == "--voice-prepare-test" ||
                      args[0] == "--voice-prewarm-test" ||
                      args[0] == "--studio-resource-test" ||
                      args[0] == "--calibration-test");
            rc3 = Path.Combine(root, "vendor", "fluxrefine", "rc3");
            if (testRun)
            {
                var primary = Screen.PrimaryScreen.WorkingArea;
                foreach (var screen in Screen.AllScreens)
                    if (screen.WorkingArea.Width > primary.Width) primary = screen.WorkingArea;
                StartPosition = FormStartPosition.Manual;
                Location = new Point(primary.Left + 48, primary.Top + 48);
            }
            if (!testRun)
            {
                SeedGenesisIdentities(false);
                RestorePreferences();
                ApplyTipsPreference();
                ApplySharingState();
                Shown += (s, e) => RunStartupValidation();
                if (Motion.InteractionEnabled)
                {
                    // The first shown frame is already fully composed behind a
                    // transparent window; the envelope reveals it rather than
                    // flashing a half-built shell.
                    Opacity = 0;
                    Shown += (s, e) => BeginAppFadeIn();
                }
            }
            clock.Start();
            Navigate("Studio");
            if (VirtualCameraProbe.Enabled) OpenOutput(false);
            Buttons();
            FormClosing += ClosePortal;
            if (testRun && args[0] == "--observatory-test")
                Shown += async (s, e) => { python=args[1]; source=args[2]; await ObservatoryTest(args[3]); };
            else if (args.Length == 4 && args[0] == "--test")
            {
                testRun = true;
                Shown += async (s, e) => await Test(args[1], args[2], args[3]);
            }
            else if (args.Length == 4 && args[0] == "--alpha1-test")
            {
                testRun = true;
                Shown += async (s, e) => await Alpha1Test(args[1], args[2], args[3]);
            }
            else if (testRun && args[0] == "--alpha2-test")
                Shown += async (s, e) => await Alpha2Test(args);
            else if (testRun && args[0] == "--identity-transition-test")
                Shown += async (s, e) => await IdentityTransitionTest(args);
            else if (testRun && args[0] == "--alpha3-test")
                Shown += async (s, e) => await Alpha3Test(args);
            else if (testRun && args[0] == "--blemish-ui-test")
                Shown += async (s, e) => await BlemishUiTest(args);
            else if (testRun && args[0] == "--beta-test")
                Shown += async (s, e) => await BetaTest(args);
            else if (testRun && args[0] == "--studio-tour")
                Shown += async (s, e) => await StudioTour(args);
            else if (testRun && args[0] == "--benchmark-run")
                Shown += async (s, e) => await BenchmarkRun(args);
            else if (testRun && args[0] == "--render-test")
                Shown += async (s, e) => await RenderStudioTest(args[1], args[2], args[3]);
            else if (args.Length == 3 && args[0] == "--visual-audit")
                Shown += async (s, e) => await VisualAudit(args[1], args[2]);
            else if (args.Length == 3 && args[0] == "--spectrix-audit")
                Shown += async (s, e) => await SpectrixAudit(args[1], args[2]);
            else if (args.Length == 2 && args[0] == "--authoring-test")
                Shown += async (s, e) => await AuthoringTest(args[1]);
            else if (args.Length == 2 && args[0] == "--resonance-test")
                Shown += async (s, e) => await ResonanceTest(args[1]);
            else if (args.Length == 3 && args[0] == "--voice-test")
                Shown += async (s, e) => await VoiceTest(args[1], args[2]);
            else if (args.Length == 2 && args[0] == "--voice-device-matrix")
                Shown += async (s, e) => await VoiceDeviceMatrixTest(args[1]);
            else if (args.Length == 2 && args[0] == "--voice-soak")
                Shown += async (s, e) => await VoiceSoakTest(args[1]);
            else if (args.Length == 2 && args[0] == "--voice-loopback")
                Shown += async (s, e) => await VoiceLoopbackTest(args[1]);
            else if (args.Length == 2 && args[0] == "--voice-audit-stress")
                Shown += async (s, e) => await VoiceAuditStressTest(args[1]);
            else if (args.Length == 2 && args[0] == "--studio-resource-test")
                Shown += async (s, e) => await StudioResourceTest(args[1]);
            else if (args.Length == 2 && args[0] == "--calibration-test")
                Shown += async (s, e) => await CalibrationTest(args[1]);
            else if (args.Length == 2 && args[0] == "--voice-wizard-test")
                Shown += async (s, e) => await VoiceWizardTest(args[1]);
            else if (args.Length == 3 && args[0] == "--voice-prepare-test")
                Shown += async (s, e) => await VoicePrepareTest(args[1], args[2]);
            else if (args.Length == 3 && args[0] == "--voice-prewarm-test")
                Shown += async (s, e) => await VoicePrewarmTest(args[1], args[2]);
            else if (args.Length == 3 && args[0] == "--voice-model-bench")
                Shown += async (s, e) => await VoiceModelBenchTest(args[1], args[2]);
            else if (testRun)
                Shown += async (s, e) => await TestHeartlink(args);
            ResumeLayout(true);
        }

        private static Label TextLabel(string text, Color color, int size)
        {
            Font font = size >= 15 ? Ui.Heading : size >= 10 ? Ui.Body : Ui.Small;
            return new Label { Text = text, AutoSize = true, Font = font,
                ForeColor = color, UseMnemonic = false, Margin = new Padding(0, 2, 0, 6) };
        }

        private static Label TextLabel(string text, Color color)
        {
            return TextLabel(text, color, 10);
        }

        private static FluxButton ActionButton(string title, Action action, int width)
        {
            var button = new FluxButton { Text = title, Width = width, Height = 32,
                Kind = FluxButtonKind.Secondary, Margin = new Padding(0, 3, 6, 6) };
            button.Click += (s, e) => action();
            return button;
        }

        private void TextBlock(string text, Color color, int size)
        {
            var label = TextLabel(text, color, size);
            label.MaximumSize = new Size(Math.Max(180, RowWidth - 8), 0);
            right.Controls.Add(label);
        }

        private void TextBlock(string text, Color color)
        {
            TextBlock(text, color, 10);
        }

        private void SectionBlock(string text)
        {
            var label = TextLabel(text, Ui.Gold, 9);
            label.Font = Ui.Subhead;
            label.MaximumSize = new Size(Math.Max(180, RowWidth - 8), 0);
            label.Margin = new Padding(0, 8, 0, 5);
            right.Controls.Add(label);
        }

        private FluxButton Add(string text, Action action, bool enabled)
        {
            var button = ActionButton(text, action, Math.Max(180, RowWidth - 10));
            button.Enabled = enabled;
            if (destination == DestSettings)
            {
                button.Width = Math.Min(RowWidth - Ui.S(10), Math.Max(Ui.S(148), TextRenderer.MeasureText(text, Ui.Button).Width + Ui.S(52)));
                button.MaximumSize = new Size(button.Width, 0);
                button.Height = Ui.S(36);
                button.MarqueeEnabled = false;
            }
            right.Controls.Add(button);
            return button;
        }

        private FluxButton Add(string text, Action action)
        {
            return Add(text, action, true);
        }

    }
}
