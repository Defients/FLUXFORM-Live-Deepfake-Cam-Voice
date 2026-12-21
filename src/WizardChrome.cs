using System;
using System.Drawing;
using System.Drawing.Drawing2D;
using System.Windows.Forms;

namespace Fluxform
{
    // Guided-setup chrome shared by the First Transformation and Voice Setup
    // wizards.  The two windows are the first surfaces a new operator ever
    // sees, so they render the full BLACK AMETHYST vocabulary instead of bare
    // text on void: elevated rounded cards, crown sheens, icon-backed status
    // rows and a segmented progress rail.  Rendering rules match the rest of
    // the portal: no Transparent backgrounds, every control fills its client
    // rectangle first, and all geometry is scaled through Ui.S.
    internal static class WizardChrome
    {
        internal static void Frame(Form form, Panel header, Label title, Label step)
        {
            // WinForms can report the previous non-client insets until handle creation.
            EventHandler fit = delegate {
                if (form.ClientSize.Width < 16 || form.ClientSize.Height < 16) return;
                using (var path = Ui.Rounded(form.ClientRectangle, Ui.S(14))) form.Region = new Region(path);
            };
            form.Load += fit;
            form.ClientSizeChanged += fit;
            var close = new FluxButton { Icon = FluxIcon.Close, IconOnly = true, Kind = FluxButtonKind.Ghost,
                Left = header.Width - Ui.S(46), Top = Ui.S(11), Width = Ui.S(32), Height = Ui.S(32),
                AccessibleName = "Close setup", BackColor = header.BackColor, Anchor = AnchorStyles.Top | AnchorStyles.Right };
            close.Click += delegate { form.Close(); };
            header.Controls.Add(close);
            header.Resize += delegate {
                close.Left = header.Width - Ui.S(46);
                title.Width = step.Width = Math.Max(Ui.S(80), header.Width - Ui.S(130));
            };
            Point origin = Point.Empty;
            foreach (Control c in new Control[] { header, title, step })
            {
                c.MouseDown += (s, e) => { origin = new Point(Cursor.Position.X - form.Left, Cursor.Position.Y - form.Top); };
                c.MouseMove += (s, e) => {
                    if (c.Capture && e.Button == MouseButtons.Left)
                        form.Location = new Point(Cursor.Position.X - origin.X, Cursor.Position.Y - origin.Y);
                };
            }
        }

        public static int MeasureHeight(Graphics g, string text, Font font, int width, int minimum)
        {
            if (string.IsNullOrEmpty(text)) return 0;
            Size measured = TextRenderer.MeasureText(g, text, font, new Size(Math.Max(20, width), 2000),
                TextFormatFlags.WordBreak | TextFormatFlags.NoPrefix);
            return Math.Max(minimum, measured.Height);
        }

        // Rounded elevated card face: quiet amethyst-tinted gradient, hairline
        // edge and the single centered crown sheen used across Prismatix IX.
        // The caller fills the backdrop first; only the card interior is drawn.
        public static void PaintCardFace(Graphics g, Rectangle bounds, Color accent)
        {
            if (bounds.Width < 8 || bounds.Height < 8) return;
            g.SmoothingMode = SmoothingMode.AntiAlias;
            using (var path = Ui.Rounded(bounds, Ui.S(12)))
            {
                using (var brush = new LinearGradientBrush(bounds,
                    Ui.Blend(Ui.Carbon, accent, .045), Ui.Blend(Ui.Obsidian, Ui.Ink, .10), 90f))
                    g.FillPath(brush, path);
                Ui.StrokePath(g, path, Ui.Blend(Ui.Structure, accent, .16), 1f);
            }
            int lineW = Math.Min(Ui.S(140), Math.Max(Ui.S(40), bounds.Width / 3));
            using (var brush = new LinearGradientBrush(new Rectangle(bounds.X + (bounds.Width - lineW) / 2, bounds.Y, lineW, 2),
                Color.FromArgb(0, accent), Color.FromArgb(0, accent), 0f))
            {
                brush.InterpolationColors = new ColorBlend(3) {
                    Colors = new[] { Color.FromArgb(0, accent), Color.FromArgb(120, accent), Color.FromArgb(0, accent) },
                    Positions = new[] { 0f, .5f, 1f } };
                g.FillRectangle(brush, bounds.X + (bounds.Width - lineW) / 2, bounds.Y, lineW, 1);
            }
        }
    }

    // Elevated card container.  Children are positioned manually inside; the
    // panel itself only renders the rounded face over the flat window void.
    internal sealed class WizardCard : Panel
    {
        public Color Accent = Ui.Gold;

        public WizardCard()
        {
            SetStyle(ControlStyles.UserPaint | ControlStyles.AllPaintingInWmPaint |
                ControlStyles.OptimizedDoubleBuffer | ControlStyles.ResizeRedraw, true);
            BackColor = Ui.Void;
        }

        protected override void OnPaintBackground(PaintEventArgs e)
        {
            // Intentionally blank: OnPaint fills everything, avoiding the
            // double-fill flicker of the default background erase.
        }

        protected override void OnPaint(PaintEventArgs e)
        {
            using (var brush = new SolidBrush(BackColor))
                e.Graphics.FillRectangle(brush, ClientRectangle);
            WizardChrome.PaintCardFace(e.Graphics, new Rectangle(0, 0, Width - 1, Height - 1), Accent);
        }
    }

    // A short-lived, hit-test transparent layer confined to the content panel.
    // A second navigation samples the painted composite, even before WM_PAINT.
    internal sealed class WizardStepTransition : Control
    {
        private Bitmap outgoing, incoming;
        private readonly int direction;
        internal readonly MotionChannel Phase;
        internal bool Retired { get { return outgoing == null && incoming == null; } }

        private WizardStepTransition(Bitmap from, Bitmap to, int sign)
        {
            SetStyle(ControlStyles.UserPaint | ControlStyles.OptimizedDoubleBuffer |
                ControlStyles.AllPaintingInWmPaint | ControlStyles.Opaque, true);
            TabStop = false;
            outgoing = from;
            incoming = to;
            direction = sign;
            Phase = new MotionChannel(this);
            Phase.Completed += Dispose;
        }

        private static Bitmap CaptureContent(Control panel)
        {
            Bitmap frame = null;
            try
            {
                frame = new Bitmap(panel.ClientSize.Width, panel.ClientSize.Height);
                foreach (Control child in panel.Controls)
                {
                    var active = child as WizardStepTransition;
                    if (active == null || active.Retired) continue;
                    using (var graphics = Graphics.FromImage(frame)) active.Compose(graphics);
                    return frame;
                }
                panel.DrawToBitmap(frame, panel.ClientRectangle);
                return frame;
            }
            catch (Exception)
            {
                // A native child may refuse WM_PRINT. Navigation still commits.
                if (frame != null) frame.Dispose();
                return null;
            }
        }

        internal static WizardStepTransition Change(Panel panel, int previous, int next, Action rebuild)
        {
            Bitmap from = null, to = null;
            try
            {
                if (Motion.InteractionEnabled && previous != next && panel.Visible &&
                    panel.IsHandleCreated && panel.Width > 0 && panel.Height > 0)
                    from = CaptureContent(panel);
                panel.SuspendLayout();
                try { rebuild(); }
                finally { panel.ResumeLayout(true); }
                if (from == null || panel.IsDisposed || panel.ClientSize != from.Size) return null;
                to = CaptureContent(panel);
                if (to == null) return null;
                var layer = new WizardStepTransition(from, to, Math.Sign(next - previous)) {
                    Bounds = panel.ClientRectangle, BackColor = panel.BackColor };
                from = to = null;
                panel.Controls.Add(layer);
                layer.BringToFront();
                layer.Phase.To(1, Motion.WorkspaceFadeMs, true);
                return layer;
            }
            finally
            {
                if (from != null) from.Dispose();
                if (to != null) to.Dispose();
            }
        }

        protected override void WndProc(ref Message m)
        {
            if (m.Msg == 0x84) { m.Result = new IntPtr(-1); return; } // HTTRANSPARENT
            base.WndProc(ref m);
        }

        private void Compose(Graphics g)
        {
            g.Clear(BackColor);
            if (Retired) return;
            double t = Phase.Value;
            int travel = direction * Math.Min(Ui.S(24), Width / 12);
            g.DrawImageUnscaled(incoming, (int)Math.Round((1 - t) * travel), 0);
            using (var attributes = new System.Drawing.Imaging.ImageAttributes())
            {
                attributes.SetColorMatrix(new System.Drawing.Imaging.ColorMatrix { Matrix33 = (float)(1 - t) });
                g.DrawImage(outgoing, new Rectangle(-(int)Math.Round(t * travel), 0, Width, Height),
                    0, 0, Width, Height, GraphicsUnit.Pixel, attributes);
            }
        }

        protected override void OnPaint(PaintEventArgs e) { Compose(e.Graphics); }
        protected override void Dispose(bool disposing)
        {
            if (disposing && !Retired)
            {
                outgoing.Dispose();
                incoming.Dispose();
                outgoing = incoming = null;
            }
            base.Dispose(disposing);
        }
    }

    // Segmented progress rail: one pill per wizard step.  Completed steps are
    // amethyst, the current step carries the bright highlight, upcoming steps
    // stay as quiet structure.  Paired everywhere with the textual
    // "STEP x OF y · NAME" caption, never color alone.
    internal sealed class StepRail : Control
    {
        internal readonly MotionChannel Position, Settle;
        private int completed = -1;
        private int count = 6;
        private int current;

        public int Count
        {
            get { return count; }
            set { count = Math.Max(1, value); Invalidate(); }
        }

        public int Current
        {
            get { return current; }
            set
            {
                int next = Math.Max(0, Math.Min(count - 1, value));
                if (next == current) return;
                completed = next > current ? current : -1;
                current = next;
                Position.To(current, IsHandleCreated && Visible ? Motion.WorkspaceFadeMs : 0, true);
                Settle.Snap(0);
                Settle.To(1, completed >= 0 && Position.Active ? Motion.AnatomicalMs : 0, true);
            }
        }

        public StepRail()
        {
            Position = new MotionChannel(this);
            Settle = new MotionChannel(this);
            SetStyle(ControlStyles.UserPaint | ControlStyles.AllPaintingInWmPaint |
                ControlStyles.OptimizedDoubleBuffer | ControlStyles.ResizeRedraw, true);
            BackColor = Ui.Obsidian;
            TabStop = false;
        }

        protected override void OnPaint(PaintEventArgs e)
        {
            var g = e.Graphics;
            g.SmoothingMode = SmoothingMode.AntiAlias;
            using (var brush = new SolidBrush(BackColor))
                g.FillRectangle(brush, ClientRectangle);
            int gap = Ui.S(7);
            int segH = Math.Max(Ui.S(4), Math.Min(Ui.S(5), Height - Ui.S(4)));
            int y = (Height - segH) / 2;
            int segW = Math.Max(Ui.S(8), (Width - gap * (count - 1)) / count);
            for (int i = 0; i < count; i++)
            {
                int x = i * (segW + gap);
                var rect = new Rectangle(x, y, Math.Min(segW, Width - x), segH);
                if (rect.Width <= 0) break;
                double distance = Position.Value - i;
                Color fill = Ui.Blend(Ui.StructureSoft, Ui.Gold, Math.Max(0, Math.Min(1, distance)));
                if (i == completed) fill = Ui.Blend(fill, Ui.Spectral, .32 * Math.Sin(Math.PI * Settle.Value));
                using (var path = Ui.Rounded(rect, segH / 2)) Ui.FillPath(g, path, fill);
            }
            var active = new Rectangle((int)Math.Round(Position.Value * (segW + gap)), y, segW, segH);
            using (var path = Ui.Rounded(active, segH / 2))
            using (var brush = new LinearGradientBrush(active, Ui.Gold, Ui.FluxHighlight, 0f))
            {
                g.FillPath(brush, path);
                Ui.StrokePath(g, path, Ui.Blend(Ui.FluxHighlight, Ui.Spectral, .3), 1f);
            }
        }
    }

    // Icon-backed status row: a semantic accent (Success/Warning/Error/Cyan or
    // amethyst) drives the fill tint, edge, icon and state text so severity
    // reads at a glance while the caption stays textual.  Title strong on the
    // first line, detail wrapped beneath it; with no detail the title centers.
    internal sealed class WizardRow : Control
    {
        public FluxIcon Icon = FluxIcon.Info;
        public Color Accent = Ui.Gold;
        public string Title = "";
        public string Detail = "";
        public Color DetailColor = Color.Empty;
        public bool Filled = true;
        // Positive values replace the glyph with a numbered sequence badge —
        // wizard step tiles read as an ordered path rather than a status list.
        public int Number;

        public WizardRow()
        {
            SetStyle(ControlStyles.UserPaint | ControlStyles.AllPaintingInWmPaint |
                ControlStyles.OptimizedDoubleBuffer | ControlStyles.ResizeRedraw, true);
            BackColor = Ui.Void;
            TabStop = false;
            AccessibleRole = AccessibleRole.StaticText;
        }

        public void Set(string title, string detail, FluxIcon icon, Color accent)
        {
            Title = title ?? "";
            Detail = detail ?? "";
            Icon = icon;
            Accent = accent;
            DetailColor = Color.Empty;
            Invalidate();
        }

        protected override void OnPaint(PaintEventArgs e)
        {
            var g = e.Graphics;
            g.SmoothingMode = SmoothingMode.AntiAlias;
            using (var brush = new SolidBrush(BackColor))
                g.FillRectangle(brush, ClientRectangle);
            var bounds = new Rectangle(0, 0, Width - 1, Height - 1);
            if (Filled)
                using (var path = Ui.Rounded(bounds, Ui.S(9)))
                {
                    Ui.FillPath(g, path, Ui.Blend(Ui.Carbon, Accent, .05));
                    Ui.StrokePath(g, path, Ui.Blend(Ui.Structure, Accent, .22), 1f);
                }
            int pad = Ui.S(11);
            int icon = Ui.S(18);
            int iy = Math.Max(Ui.S(4), (Height - icon) / 2);
            if (Number > 0)
            {
                int badge = Ui.S(22);
                int by = Math.Max(Ui.S(4), (Height - badge) / 2);
                var badgeRect = new Rectangle(pad, by, badge, badge);
                using (var path = Ui.Rounded(badgeRect, Ui.S(6)))
                {
                    Ui.FillPath(g, path, Ui.Blend(Ui.ScarDeep, Accent, .16));
                    Ui.StrokePath(g, path, Ui.Blend(Ui.Structure, Accent, .4), 1f);
                }
                TextRenderer.DrawText(g, Number.ToString(System.Globalization.CultureInfo.InvariantCulture), Ui.SmallStrong,
                    badgeRect, Accent == Ui.Gold ? Ui.GoldDim : Accent, TextFormatFlags.HorizontalCenter | TextFormatFlags.VerticalCenter | TextFormatFlags.NoPrefix);
                icon = badge;
            }
            else
            {
                FluxIcons.Draw(g, Icon, new Rectangle(pad, iy, icon, icon),
                    Accent, Math.Max(1.4f, Ui.S(1.5f)));
            }
            int tx = pad + icon + Ui.S(10);
            int tw = Math.Max(20, Width - tx - pad);
            Color detailTone = DetailColor.IsEmpty ? Accent : DetailColor;
            if (detailTone == Ui.Gold) detailTone = Ui.GoldDim;
            if (string.IsNullOrEmpty(Detail))
            {
                TextRenderer.DrawText(g, Title, Ui.SmallStrong, new Rectangle(tx, 0, tw, Height), Ui.Spectral,
                    TextFormatFlags.Left | TextFormatFlags.VerticalCenter | TextFormatFlags.NoPrefix | TextFormatFlags.EndEllipsis);
                return;
            }
            // Title and detail are vertically centered as one measured block:
            // the detail's real wrapped height participates so multi-line
            // problem text never overflows the row's bottom edge, and short
            // rows still center a single-line pair instead of clipping it.
            int titleH = Ui.S(15);
            int detailH = TextRenderer.MeasureText(g, Detail, Ui.Small, new Size(tw, 2000),
                TextFormatFlags.WordBreak | TextFormatFlags.NoPrefix).Height;
            int blockH = titleH + detailH;
            int titleY = Math.Max(Ui.S(2), (Height - blockH) / 2);
            TextRenderer.DrawText(g, Title, Ui.SmallStrong, new Rectangle(tx, titleY, tw, titleH), Ui.Spectral,
                TextFormatFlags.Left | TextFormatFlags.VerticalCenter | TextFormatFlags.NoPrefix | TextFormatFlags.EndEllipsis);
            int detailY = titleY + titleH;
            TextRenderer.DrawText(g, Detail, Ui.Small, new Rectangle(tx, detailY, tw, Math.Max(Ui.S(12), Height - detailY - Ui.S(2))),
                detailTone, TextFormatFlags.Left | TextFormatFlags.WordBreak | TextFormatFlags.NoPrefix | TextFormatFlags.EndEllipsis);
        }
    }

    // Small assurance pill: icon plus single-line text inside a softly tinted
    // rounded shell.  Used for honesty/assurance statements ("no audio is
    // recorded", "everything stays on this machine").
    internal sealed class WizardPill : Control
    {
        public FluxIcon Icon = FluxIcon.Check;
        public Color Accent = Ui.Success;
        public string Caption = "";

        public WizardPill()
        {
            SetStyle(ControlStyles.UserPaint | ControlStyles.AllPaintingInWmPaint |
                ControlStyles.OptimizedDoubleBuffer | ControlStyles.ResizeRedraw, true);
            BackColor = Ui.Void;
            TabStop = false;
            AccessibleRole = AccessibleRole.StaticText;
        }

        public void Set(string caption, FluxIcon icon, Color accent)
        {
            Caption = caption ?? "";
            Icon = icon;
            Accent = accent;
            Invalidate();
        }

        protected override void OnPaint(PaintEventArgs e)
        {
            var g = e.Graphics;
            g.SmoothingMode = SmoothingMode.AntiAlias;
            using (var brush = new SolidBrush(BackColor))
                g.FillRectangle(brush, ClientRectangle);
            var bounds = new Rectangle(0, 0, Width - 1, Height - 1);
            using (var path = Ui.Rounded(bounds, Height / 2))
            {
                Ui.FillPath(g, path, Ui.Blend(Ui.Carbon, Accent, .08));
                Ui.StrokePath(g, path, Ui.Blend(Ui.Structure, Accent, .3), 1f);
            }
            int icon = Ui.S(15);
            int iy = Math.Max(1, (Height - icon) / 2);
            int ix = Ui.S(12);
            FluxIcons.Draw(g, Icon, new Rectangle(ix, iy, icon, icon), Accent, Math.Max(1.3f, Ui.S(1.4f)));
            int tx = ix + icon + Ui.S(8);
            TextRenderer.DrawText(g, Caption, Ui.Small, new Rectangle(tx, 0, Math.Max(20, Width - tx - Ui.S(10)), Height),
                Ui.Blend(Ui.Muted, Accent, .35), TextFormatFlags.Left | TextFormatFlags.VerticalCenter |
                TextFormatFlags.NoPrefix | TextFormatFlags.EndEllipsis);
        }
    }

    // Tinted notice: icon plus wrapped multiline copy inside a quiet rounded
    // shell.  The honesty layer of the wizards — warnings, disclosures and
    // recovery guidance render here rather than as bare floating text.
    internal sealed class WizardNote : Control
    {
        public FluxIcon Icon = FluxIcon.Info;
        public Color Accent = Ui.Warning;
        public string Caption = "";

        public WizardNote()
        {
            SetStyle(ControlStyles.UserPaint | ControlStyles.AllPaintingInWmPaint |
                ControlStyles.OptimizedDoubleBuffer | ControlStyles.ResizeRedraw, true);
            BackColor = Ui.Void;
            TabStop = false;
            AccessibleRole = AccessibleRole.StaticText;
        }

        public void Set(string caption, FluxIcon icon, Color accent)
        {
            Caption = caption ?? "";
            Icon = icon;
            Accent = accent;
            Invalidate();
        }

        protected override void OnPaint(PaintEventArgs e)
        {
            var g = e.Graphics;
            g.SmoothingMode = SmoothingMode.AntiAlias;
            using (var brush = new SolidBrush(BackColor))
                g.FillRectangle(brush, ClientRectangle);
            var bounds = new Rectangle(0, 0, Width - 1, Height - 1);
            using (var path = Ui.Rounded(bounds, Ui.S(9)))
            {
                Ui.FillPath(g, path, Ui.Blend(Ui.Carbon, Accent, .055));
                Ui.StrokePath(g, path, Ui.Blend(Ui.Structure, Accent, .26), 1f);
            }
            int pad = Ui.S(11);
            int icon = Ui.S(17);
            int iy = Math.Max(Ui.S(6), (Height - icon) / 2);
            FluxIcons.Draw(g, Icon, new Rectangle(pad, iy, icon, icon), Accent, Math.Max(1.4f, Ui.S(1.5f)));
            int tx = pad + icon + Ui.S(10);
            TextRenderer.DrawText(g, Caption, Ui.Small,
                new Rectangle(tx, Ui.S(4), Math.Max(20, Width - tx - pad), Math.Max(Ui.S(14), Height - Ui.S(8))),
                Ui.Blend(Ui.Muted, Ui.Spectral, .3), TextFormatFlags.Left | TextFormatFlags.VerticalCenter |
                TextFormatFlags.WordBreak | TextFormatFlags.NoPrefix | TextFormatFlags.EndEllipsis);
        }
    }

    // Elevated card carrying a small eyebrow heading and wrapped body copy —
    // the instructional card pattern (OBS / Discord setup, policy disclosure)
    // drawn entirely owner-painted so text never sits on a mismatched plate.
    internal sealed class WizardTextPanel : Control
    {
        public Color Accent = Ui.Gold;
        public string Heading = "";
        public string Body = "";
        public FluxIcon Icon = FluxIcon.None;

        public WizardTextPanel()
        {
            SetStyle(ControlStyles.UserPaint | ControlStyles.AllPaintingInWmPaint |
                ControlStyles.OptimizedDoubleBuffer | ControlStyles.ResizeRedraw, true);
            BackColor = Ui.Void;
            TabStop = false;
            AccessibleRole = AccessibleRole.StaticText;
        }

        protected override void OnPaint(PaintEventArgs e)
        {
            var g = e.Graphics;
            using (var brush = new SolidBrush(BackColor))
                g.FillRectangle(brush, ClientRectangle);
            var bounds = new Rectangle(0, 0, Width - 1, Height - 1);
            WizardChrome.PaintCardFace(g, bounds, Accent);
            int pad = Ui.S(14);
            int x = bounds.X + pad, y = bounds.Y + Ui.S(10);
            int width = Math.Max(20, bounds.Width - pad * 2);
            if (Icon != FluxIcon.None)
            {
                int icon = Ui.S(16);
                FluxIcons.Draw(g, Icon, new Rectangle(x, y + Ui.S(1), icon, icon), Accent, Math.Max(1.3f, Ui.S(1.4f)));
                x += icon + Ui.S(8);
                width = Math.Max(20, bounds.Right - pad - x);
            }
            int headH = Ui.S(15);
            DisplayText.Draw(g, Heading, Ui.SmallStrong, new Rectangle(x, y, width, headH), Accent == Ui.Gold ? Ui.GoldDim : Accent, Ui.S(1), false);
            y += headH + Ui.S(5);
            TextRenderer.DrawText(g, Body, Ui.Small,
                new Rectangle(bounds.X + pad, y, Math.Max(20, bounds.Width - pad * 2), Math.Max(Ui.S(14), bounds.Bottom - Ui.S(9) - y)),
                Ui.Muted, TextFormatFlags.Left | TextFormatFlags.WordBreak | TextFormatFlags.NoPrefix | TextFormatFlags.EndEllipsis);
        }
    }

    // Scar-glass emblem with a centered glyph — the quiet brand mark used on
    // wizard welcome pages where no photographic artwork exists.
    internal sealed class WizardEmblem : Control
    {
        public FluxIcon Icon = FluxIcon.Voice;
        public Color Accent = Ui.Gold;

        public WizardEmblem()
        {
            SetStyle(ControlStyles.UserPaint | ControlStyles.AllPaintingInWmPaint |
                ControlStyles.OptimizedDoubleBuffer | ControlStyles.ResizeRedraw, true);
            BackColor = Ui.Void;
            TabStop = false;
        }

        protected override void OnPaint(PaintEventArgs e)
        {
            var g = e.Graphics;
            g.SmoothingMode = SmoothingMode.AntiAlias;
            using (var brush = new SolidBrush(BackColor))
                g.FillRectangle(brush, ClientRectangle);
            int size = Math.Min(Width, Height) - Ui.S(8);
            if (size < 8) return;
            int cx = Width / 2, cy = Height / 2;
            for (int ring = 0; ring < 2; ring++)
            {
                int diameter = size + Ui.S(14) + ring * Ui.S(20);
                using (var pen = new Pen(Color.FromArgb(20 + ring * 8, Accent), Math.Max(1f, Ui.S(1f))))
                    g.DrawEllipse(pen, cx - diameter / 2, cy - diameter / 2, diameter, diameter);
            }
            var emblem = new Rectangle(cx - size / 2, cy - size / 2, size, size);
            using (var path = Ui.CutPanel(emblem, Ui.S(11)))
            {
                Materials.PaintScarGlassFill(g, path, emblem, false);
                Ui.StrokePath(g, path, Ui.Blend(Ui.Structure, Accent, .42), 1.1f);
            }
            int icon = Math.Max(Ui.S(20), size * 42 / 100);
            FluxIcons.Draw(g, Icon, new Rectangle(cx - icon / 2, cy - icon / 2, icon, icon), Accent, Math.Max(1.7f, Ui.S(1.8f)));
        }
    }
}
