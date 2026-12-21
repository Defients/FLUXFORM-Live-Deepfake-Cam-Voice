using System;
using System.Drawing;
using System.Windows.Forms;

namespace Fluxform
{
    // Local-only authored-before/after comparison surface.  It renders the
    // frozen reference through SymmetrixCompareController's paint-only API and
    // renders the current side solely from immutable program-output events.
    // Neither bitmap is exposed to callers or routed into program output.
    internal sealed class SymmetrixComparePanel : UserControl
    {
        private sealed class CompareStage : Control
        {
            private readonly SymmetrixComparePanel owner;

            public CompareStage(SymmetrixComparePanel owner)
            {
                this.owner = owner;
                SetStyle(ControlStyles.OptimizedDoubleBuffer | ControlStyles.AllPaintingInWmPaint |
                    ControlStyles.UserPaint | ControlStyles.ResizeRedraw, true);
                BackColor = Color.Black;
                Cursor = Cursors.Hand;
                TabStop = true;
                AccessibleRole = AccessibleRole.Graphic;
                AccessibleName = "Before and after transformed output comparison";
            }

            protected override void OnMouseDown(MouseEventArgs e)
            {
                if (e.Button == MouseButtons.Left)
                {
                    Focus();
                    owner.draggingDivider = true;
                    Capture = true;
                    owner.SetDividerFromX(this, e.X);
                }
                base.OnMouseDown(e);
            }

            protected override void OnMouseMove(MouseEventArgs e)
            {
                if (owner.draggingDivider) owner.SetDividerFromX(this, e.X);
                base.OnMouseMove(e);
            }

            protected override void OnMouseUp(MouseEventArgs e)
            {
                if (e.Button == MouseButtons.Left)
                {
                    owner.draggingDivider = false;
                    Capture = false;
                }
                base.OnMouseUp(e);
            }

            protected override void OnGotFocus(System.EventArgs e)
            {
                Invalidate();
                base.OnGotFocus(e);
            }

            protected override void OnLostFocus(System.EventArgs e)
            {
                Invalidate();
                base.OnLostFocus(e);
            }

            protected override void OnKeyDown(KeyEventArgs e)
            {
                if (e.KeyCode == Keys.Left || e.KeyCode == Keys.Right)
                {
                    owner.dividerPosition = Math.Max(.08, Math.Min(.92,
                        owner.dividerPosition + (e.KeyCode == Keys.Left ? -.025 : .025)));
                    Invalidate();
                    e.SuppressKeyPress = true;
                }
                base.OnKeyDown(e);
            }

            protected override void OnPaint(PaintEventArgs e)
            {
                owner.PaintStage(this, e.Graphics);
                base.OnPaint(e);
            }
        }

        private readonly SymmetrixCompareController controller;
        private readonly Func<ProgramOutputEvent> currentEventProvider;
        private readonly CompareStage stage;
        private readonly FluxButton captureButton = new FluxButton();
        private readonly FluxButton compareButton = new FluxButton();
        private readonly FluxButton clearButton = new FluxButton();
        private readonly Label status = new Label();
        private readonly Timer refreshClock = new Timer { Interval = 33 };
        private Bitmap currentCache;
        private long currentCacheSequence = -1;
        private string currentCacheHash = "";
        private bool draggingDivider;
        private double dividerPosition = .5;
        private bool holding, hasReference;
        private string statusText = "Set a before reference from verified output.";
        private Form deactivatedForm;

        public event EventHandler CaptureRequested;
        public event EventHandler CompareStartRequested;
        public event EventHandler CompareEndRequested;
        public event EventHandler ClearRequested;

        public SymmetrixComparePanel(SymmetrixCompareController controller, Func<ProgramOutputEvent> currentEventProvider)
        {
            if (controller == null) throw new ArgumentNullException("controller");
            if (currentEventProvider == null) throw new ArgumentNullException("currentEventProvider");
            this.controller = controller;
            this.currentEventProvider = currentEventProvider;
            SetStyle(ControlStyles.OptimizedDoubleBuffer | ControlStyles.AllPaintingInWmPaint |
                ControlStyles.UserPaint | ControlStyles.ResizeRedraw, true);
            BackColor = Ui.Obsidian;

            captureButton.Text = "Set before";
            captureButton.Icon = FluxIcon.Camera;
            captureButton.Kind = FluxButtonKind.Secondary;
            captureButton.BackColor = BackColor;
            captureButton.AccessibleName = "Capture the current verified transformed output as the before reference";
            captureButton.Click += (s, e) => Raise(CaptureRequested);

            compareButton.Text = "Compare";
            compareButton.Icon = FluxIcon.Split;
            compareButton.Kind = FluxButtonKind.Primary;
            compareButton.BackColor = BackColor;
            compareButton.AccessibleName = "Hold to compare the before and current transformed outputs side by side";
            compareButton.MouseDown += (s, e) => { if (e.Button == MouseButtons.Left) RequestCompareHold(true); };
            compareButton.MouseUp += (s, e) => { if (e.Button == MouseButtons.Left) RequestCompareHold(false); };
            compareButton.KeyDown += (s, e) => {
                if (e.KeyCode == Keys.Space || e.KeyCode == Keys.Enter) { RequestCompareHold(true); e.SuppressKeyPress = true; }
                else if (e.KeyCode == Keys.Escape) { RequestCompareHold(false); e.SuppressKeyPress = true; }
            };
            compareButton.KeyUp += (s, e) => {
                if (e.KeyCode == Keys.Space || e.KeyCode == Keys.Enter) { RequestCompareHold(false); e.SuppressKeyPress = true; }
            };
            compareButton.LostFocus += (s, e) => RequestCompareHold(false);
            compareButton.MouseCaptureChanged += (s, e) => { if (!compareButton.Capture) RequestCompareHold(false); };

            clearButton.Icon = FluxIcon.Close;
            clearButton.IconOnly = true;
            clearButton.Kind = FluxButtonKind.Ghost;
            clearButton.BackColor = BackColor;
            clearButton.AccessibleName = "Release the before comparison reference";
            clearButton.Click += (s, e) => Raise(ClearRequested);

            var tips = Ui.SharedTooltip();
            tips.SetToolTip(captureButton, "Capture one bounded in-memory still from a fresh verified transformed frame. Slider edits remain normal live edits.");
            tips.SetToolTip(compareButton, "Hold to compare. The frozen Before image is local preview only and is never sent to Clean Output or any sink. Release mouse or keyboard focus to return to the live preview.");
            tips.SetToolTip(clearButton, "Release the frozen local Before reference.");

            stage = new CompareStage(this);
            status.Font = Ui.Small;
            status.ForeColor = Ui.Muted;
            status.BackColor = BackColor;
            status.AutoEllipsis = true;
            status.UseMnemonic = false;

            Controls.Add(stage);
            Controls.Add(status);
            Controls.Add(captureButton);
            Controls.Add(compareButton);
            Controls.Add(clearButton);
            // Size last: assigning bounds raises OnLayout, which positions every
            // child — the stage must exist before the first layout pass.
            Width = Ui.S(320);
            Height = Ui.S(238);
            refreshClock.Tick += (s, e) => { if (holding) { UpdateChrome(); stage.Invalidate(); } };
            VisibleChanged += (s, e) => SyncClock();
            UpdateChrome();
        }

        private void RequestCompareHold(bool start)
        {
            if (start)
            {
                if (!holding) Raise(CompareStartRequested);
            }
            else if (holding || controller.Holding) Raise(CompareEndRequested);
        }

        private void AttachDeactivation(Form form)
        {
            if (ReferenceEquals(deactivatedForm, form)) return;
            if (deactivatedForm != null) deactivatedForm.Deactivate -= FormDeactivated;
            deactivatedForm = form;
            if (deactivatedForm != null) deactivatedForm.Deactivate += FormDeactivated;
        }

        private void FormDeactivated(object sender, EventArgs e)
        {
            RequestCompareHold(false);
        }

        protected override void OnParentChanged(EventArgs e)
        {
            base.OnParentChanged(e);
            AttachDeactivation(FindForm());
        }

        private void Raise(EventHandler handler)
        {
            if (handler != null) handler(this, EventArgs.Empty);
        }

        public void SetCompareState(bool referencePresent, bool active, string text)
        {
            hasReference = referencePresent;
            holding = active;
            statusText = text ?? "";
            UpdateChrome();
            SyncClock();
            stage.Invalidate();
        }

        private void UpdateChrome()
        {
            compareButton.Selected = holding;
            compareButton.Enabled = hasReference;
            captureButton.Enabled = !holding;
            clearButton.Enabled = hasReference && !holding;
            captureButton.Text = hasReference ? "Recapture" : "Set before";
            string age = "";
            if (hasReference && controller.ReferenceCapturedAtQpc > 0)
            {
                double seconds = Math.Max(0, (System.Diagnostics.Stopwatch.GetTimestamp() - controller.ReferenceCapturedAtQpc) /
                    (double)System.Diagnostics.Stopwatch.Frequency);
                // The suffix is non-breaking inside itself so it wraps onto the
                // second status line as one unit instead of stranding a widow
                // word; the status copy already names the capture, so "captured"
                // is not repeated here.
                string span = seconds < 2 ? "just now" : seconds < 90 ?
                    ((int)seconds).ToString(System.Globalization.CultureInfo.InvariantCulture) + " s ago" :
                    ((int)(seconds / 60)).ToString(System.Globalization.CultureInfo.InvariantCulture) + " min ago";
                age = " · " + span.Replace(" ", " ");
            }
            status.Text = statusText + age;
            status.ForeColor = holding ? Ui.Gold : hasReference ? Ui.Cyan : Ui.Muted;
            if (captureButton.Width > 0) LayoutStatusAndStage(Ui.S(6));
        }

        private void SyncClock()
        {
            if (holding && Visible && !IsDisposed) refreshClock.Start();
            else refreshClock.Stop();
        }

        private void SetDividerFromX(Control surface, int x)
        {
            dividerPosition = Math.Max(.08, Math.Min(.92, x / (double)Math.Max(1, surface.Width)));
            surface.Invalidate();
        }

        private static Bitmap DecodeEventBitmap(ProgramOutputEvent outputEvent)
        {
            if (outputEvent == null || outputEvent.Payload == null || outputEvent.Width <= 0 || outputEvent.Height <= 0) return null;
            if (outputEvent.PayloadFormat == ProgramOutputPayloadFormat.Jpeg)
            {
                int offset = Math.Max(0, Math.Min(outputEvent.JpegOffset, outputEvent.Payload.Length - 1));
                using (var stream = new System.IO.MemoryStream(outputEvent.Payload, offset, outputEvent.Payload.Length - offset))
                    return new Bitmap(stream);
            }
            if (outputEvent.PayloadFormat != ProgramOutputPayloadFormat.Bgr24) return null;
            int rowBytes = outputEvent.Width * 3;
            int stride = Math.Max(rowBytes, outputEvent.Stride);
            if ((long)stride * outputEvent.Height > outputEvent.Payload.Length) return null;
            var bitmap = new Bitmap(outputEvent.Width, outputEvent.Height, System.Drawing.Imaging.PixelFormat.Format24bppRgb);
            var area = new Rectangle(0, 0, outputEvent.Width, outputEvent.Height);
            var data = bitmap.LockBits(area, System.Drawing.Imaging.ImageLockMode.WriteOnly,
                System.Drawing.Imaging.PixelFormat.Format24bppRgb);
            try
            {
                for (int y = 0; y < outputEvent.Height; y++)
                    System.Runtime.InteropServices.Marshal.Copy(outputEvent.Payload, y * stride,
                        data.Scan0 + y * data.Stride, rowBytes);
            }
            finally { bitmap.UnlockBits(data); }
            return bitmap;
        }

        private Bitmap CurrentBitmap()
        {
            var outputEvent = currentEventProvider();
            if (outputEvent == null || outputEvent.Kind != ProgramOutputEventKind.Present ||
                outputEvent.Held || outputEvent.Passthrough || outputEvent.ManualCamera) return null;
            if (currentCache != null && currentCacheSequence == outputEvent.Sequence &&
                currentCacheHash == outputEvent.PayloadHash) return currentCache;
            Bitmap decoded;
            try { decoded = DecodeEventBitmap(outputEvent); }
            catch (ArgumentException) { return null; }
            catch (System.IO.InvalidDataException) { return null; }
            catch (System.Runtime.InteropServices.ExternalException) { return null; }
            if (decoded == null) return null;
            if (currentCache != null) currentCache.Dispose();
            currentCache = decoded;
            currentCacheSequence = outputEvent.Sequence;
            currentCacheHash = outputEvent.PayloadHash ?? "";
            return currentCache;
        }

        private static Rectangle Fit(Rectangle bounds, int width, int height)
        {
            if (width <= 0 || height <= 0 || bounds.Width <= 0 || bounds.Height <= 0) return bounds;
            double scale = Math.Min(bounds.Width / (double)width, bounds.Height / (double)height);
            int w = Math.Max(1, (int)Math.Round(width * scale));
            int h = Math.Max(1, (int)Math.Round(height * scale));
            return new Rectangle(bounds.X + (bounds.Width - w) / 2, bounds.Y + (bounds.Height - h) / 2, w, h);
        }

        private void PaintStage(Control surface, Graphics g)
        {
            g.SmoothingMode = System.Drawing.Drawing2D.SmoothingMode.AntiAlias;
            using (var brush = new SolidBrush(Color.Black))
                g.FillRectangle(brush, surface.ClientRectangle);
            var area = surface.ClientRectangle;
            if (!holding || !controller.Holding)
            {
                PaintIdleStage(g, area);
                PaintStageFrame(g, area, false, surface.Focused);
                return;
            }

            // The comparison itself clips to the stage's rounded interior so
            // the frozen reference, the live after and the divider all read as
            // one instrument rather than paint over the frame hairline.
            int inset = Ui.S(1);
            var interior = new Rectangle(area.X + inset, area.Y + inset,
                Math.Max(4, area.Width - inset * 2), Math.Max(4, area.Height - inset * 2));
            var clipState = g.Save();
            using (var clipPath = Ui.Rounded(new Rectangle(interior.X, interior.Y, interior.Width - 1, interior.Height - 1), Ui.S(7)))
                g.SetClip(clipPath, System.Drawing.Drawing2D.CombineMode.Intersect);

            int divider = interior.Left + (int)Math.Round(interior.Width * dividerPosition);
            var left = new Rectangle(interior.Left, interior.Top, Math.Max(0, divider - interior.Left), interior.Height);
            var right = new Rectangle(divider, interior.Top, Math.Max(0, interior.Right - divider), interior.Height);
            if (left.Width > 4)
            {
                var beforeTarget = Fit(left, controller.ReferenceWidth, controller.ReferenceHeight);
                controller.DrawFrozenReference(g, beforeTarget, false);
            }
            var current = CurrentBitmap();
            if (current != null && right.Width > 4)
            {
                var afterTarget = Fit(right, current.Width, current.Height);
                g.InterpolationMode = System.Drawing.Drawing2D.InterpolationMode.Bilinear;
                g.DrawImage(current, afterTarget, new Rectangle(0, 0, current.Width, current.Height), GraphicsUnit.Pixel);
            }
            else if (right.Width > 4)
            {
                using (var brush = new SolidBrush(Ui.Muted))
                using (var format = new StringFormat { Alignment = StringAlignment.Center, LineAlignment = StringAlignment.Center })
                    g.DrawString("waiting for verified output", Ui.MonoSmall, brush, right, format);
            }
            g.Restore(clipState);

            // Divider: amethyst line with a center grip so the drag affordance
            // is discoverable instead of implied.
            using (var pen = new Pen(Ui.Gold, Math.Max(1.2f, Ui.S(1.2f))))
                g.DrawLine(pen, divider, interior.Top, divider, interior.Bottom);
            int gripW = Ui.S(12), gripH = Ui.S(30);
            var grip = new Rectangle(divider - gripW / 2, interior.Top + (interior.Height - gripH) / 2, gripW, gripH);
            using (var path = Ui.Rounded(grip, gripW / 2))
            {
                Ui.FillPath(g, path, Ui.Blend(Ui.Carbon, Ui.Gold, .3));
                Ui.StrokePath(g, path, Ui.Blend(Ui.Gold, Ui.Spectral, .25), 1f);
            }
            using (var pen = new Pen(Ui.Blend(Ui.Gold, Ui.Spectral, .4), Math.Max(1f, Ui.S(1f))))
            {
                int gy = grip.Y + grip.Height / 2;
                g.DrawLine(pen, grip.X + Ui.S(4), gy - Ui.S(5), grip.X + Ui.S(4), gy + Ui.S(5));
                g.DrawLine(pen, grip.Right - Ui.S(4), gy - Ui.S(5), grip.Right - Ui.S(4), gy + Ui.S(5));
            }
            DrawStageTag(g, interior, true, "BEFORE", Ui.Cyan);
            DrawStageTag(g, interior, false, "AFTER", Ui.Gold);
            PaintStageFrame(g, area, true, surface.Focused);
        }

        // Hairline rounded frame drawn over the stage edges — the difference
        // between a raw black rectangle and an instrument panel.
        private static void PaintStageFrame(Graphics g, Rectangle area, bool live, bool focused)
        {
            var bounds = new Rectangle(area.X, area.Y, area.Width - 1, area.Height - 1);
            Color edge = live ? Ui.Blend(Ui.Structure, Ui.Gold, .45) : Ui.StructureSoft;
            using (var path = Ui.Rounded(bounds, Ui.S(8)))
                Ui.StrokePath(g, path, edge, 1f);
            if (focused)
                using (var path = Ui.Rounded(bounds, Ui.S(8)))
                    Ui.StrokePath(g, path, Ui.Blend(edge, Ui.Cyan, .55), 1.6f);
        }

        // The non-comparing stage is an honest empty state, not a void: what
        // this instrument is for, what happens next, and the privacy boundary
        // — wrapped inside the narrow inspector width rather than ellipsized.
        private void PaintIdleStage(Graphics g, Rectangle area)
        {
            int width = Math.Min(area.Width - Ui.S(28), Ui.S(250));
            if (width < Ui.S(80)) return;
            string title = hasReference ? "Before reference captured" : "No before reference yet";
            string guidance = hasReference ?
                "Hold Compare for a live side-by-side view. Drag the divider to adjust." :
                "Set before captures one verified still. It stays on this machine — preview only, never sent to output.";
            var titleSize = TextRenderer.MeasureText(g, title, Ui.SmallStrong, new Size(width, 1000),
                TextFormatFlags.WordBreak | TextFormatFlags.NoPrefix);
            var guidanceSize = TextRenderer.MeasureText(g, guidance, Ui.Small, new Size(width, 1000),
                TextFormatFlags.WordBreak | TextFormatFlags.NoPrefix);
            int icon = Ui.S(26);
            int contentH = icon + Ui.S(10) + titleSize.Height + Ui.S(5) + guidanceSize.Height;
            int x = area.X + (area.Width - width) / 2;
            int y = area.Y + Math.Max(Ui.S(8), (area.Height - contentH) / 2);
            int cx = area.X + area.Width / 2;
            Color accent = hasReference ? Ui.Cyan : Ui.Gold;
            using (var pen = new Pen(Color.FromArgb(46, accent), Math.Max(1f, Ui.S(1f))))
                g.DrawEllipse(pen, cx - icon / 2 - Ui.S(7), y - Ui.S(7), icon + Ui.S(14), icon + Ui.S(14));
            FluxIcons.Draw(g, hasReference ? FluxIcon.Camera : FluxIcon.Split,
                new Rectangle(cx - icon / 2, y, icon, icon), Ui.Blend(accent, Ui.Muted, .25), Math.Max(1.5f, Ui.S(1.6f)));
            y += icon + Ui.S(10);
            TextRenderer.DrawText(g, title, Ui.SmallStrong, new Rectangle(x, y, width, titleSize.Height), Ui.Spectral,
                TextFormatFlags.HorizontalCenter | TextFormatFlags.WordBreak | TextFormatFlags.NoPrefix);
            y += titleSize.Height + Ui.S(5);
            TextRenderer.DrawText(g, guidance, Ui.Small, new Rectangle(x, y, width, guidanceSize.Height), Ui.Muted,
                TextFormatFlags.HorizontalCenter | TextFormatFlags.WordBreak | TextFormatFlags.NoPrefix);
        }

        private static void DrawStageTag(Graphics g, Rectangle interior, bool left, string text, Color color)
        {
            int tracking = Ui.S(1);
            int width = DisplayText.Measure(text, Ui.MonoSmall, tracking) + Ui.S(12);
            var bounds = new Rectangle(
                left ? interior.Left + Ui.S(6) : interior.Right - Ui.S(6) - width,
                interior.Top + Ui.S(6), width, Ui.S(17));
            using (var path = Ui.Rounded(bounds, Ui.S(4)))
            {
                Ui.FillPath(g, path, Color.FromArgb(200, 12, 9, 18));
                Ui.StrokePath(g, path, Ui.Blend(Ui.Structure, color, .35), 1f);
            }
            DisplayText.Draw(g, text, Ui.MonoSmall, bounds, color, tracking, true);
        }

        protected override void OnLayout(LayoutEventArgs e)
        {
            base.OnLayout(e);
            int margin = Ui.S(6);
            int buttonHeight = Ui.S(28);
            int clearWidth = Ui.S(28);
            int half = (Width - margin * 4 - clearWidth) / 2;
            captureButton.SetBounds(margin, margin, half, buttonHeight);
            compareButton.SetBounds(captureButton.Right + margin, margin, half, buttonHeight);
            clearButton.SetBounds(compareButton.Right + margin, margin, clearWidth, buttonHeight);
            LayoutStatusAndStage(margin);
        }

        // Refusal reasons are the most important text this surface carries
        // ("Demo and synthetic input cannot be used..."), so the status line
        // measures and wraps to two lines rather than ellipsizing mid-reason;
        // the stage yields the extra height only when a wrap actually needs it.
        // This runs from UpdateChrome as well as OnLayout: changing a label's
        // Text does not raise layout, so capture and refusal statuses would
        // otherwise keep the height measured for whatever text came before.
        private void LayoutStatusAndStage(int margin)
        {
            int statusW = Math.Max(Ui.S(80), Width - margin * 2);
            const TextFormatFlags flags = TextFormatFlags.WordBreak | TextFormatFlags.NoPrefix;
            // Line height is measured, not assumed: a hardcoded two-line cap one
            // pixel short of the font's real line height clips the second line
            // straight back into an ellipsis — the failure this row exists to prevent.
            int lineH = Math.Max(Ui.S(15), TextRenderer.MeasureText("Mg", status.Font,
                new Size(1000, 1000), flags).Height);
            int statusH = lineH;
            if (!string.IsNullOrEmpty(status.Text))
            {
                var measured = TextRenderer.MeasureText(status.Text, status.Font, new Size(statusW, 1000), flags);
                statusH = Math.Min(lineH * 2 + Ui.S(1), Math.Max(statusH, measured.Height + Ui.S(1)));
            }
            status.SetBounds(margin, captureButton.Bottom + Ui.S(3), statusW, statusH);
            stage.SetBounds(0, status.Bottom + Ui.S(4), Width, Math.Max(Ui.S(80), Height - status.Bottom - Ui.S(4)));
        }

        protected override void Dispose(bool disposing)
        {
            if (disposing)
            {
                if (controller.Holding) controller.EndHold();
                if (deactivatedForm != null) deactivatedForm.Deactivate -= FormDeactivated;
                deactivatedForm = null;
                refreshClock.Stop();
                refreshClock.Dispose();
                if (currentCache != null) currentCache.Dispose();
                currentCache = null;
            }
            base.Dispose(disposing);
        }
    }
}
