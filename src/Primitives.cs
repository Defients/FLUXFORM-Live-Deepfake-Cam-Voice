// PRISMATIX III — LIVING OBSIDIAN
// Shared primitives for the material/motion design language.  These compose
// the CORRUPTURE instrument vocabulary: letterspaced display text, material
// panels, engine state pills, segmented level meters, signal waveforms,
// routing paths, and designed empty states.
using System;
using System.Drawing;
using System.Drawing.Drawing2D;
using System.Windows.Forms;

namespace Fluxform
{
    // Letterspaced text drawing for display typography.  TextRenderer has no
    // tracking control, so glyphs are positioned manually; used sparingly for
    // workspace titles and brand moments, never for body copy.
    internal static class DisplayText
    {
        public static int Measure(string text, Font font, int tracking)
        {
            if (string.IsNullOrEmpty(text)) return 0;
            int width = 0;
            foreach (char c in text)
                width += TextRenderer.MeasureText(c.ToString(), font, new Size(200, 200),
                    TextFormatFlags.NoPadding | TextFormatFlags.NoPrefix).Width + tracking;
            return Math.Max(0, width - tracking);
        }

        public static void Draw(Graphics graphics, string text, Font font, Rectangle bounds,
            Color color, int tracking, bool centered)
        {
            if (string.IsNullOrEmpty(text)) return;
            int total = Measure(text, font, tracking);
            int x = centered ? bounds.Left + Math.Max(0, (bounds.Width - total) / 2) : bounds.Left;
            int maxRight = bounds.Right;
            foreach (char c in text)
            {
                string glyph = c.ToString();
                int gw = TextRenderer.MeasureText(glyph, font, new Size(200, 200),
                    TextFormatFlags.NoPadding | TextFormatFlags.NoPrefix).Width;
                if (x + gw > maxRight) break;
                TextRenderer.DrawText(graphics, glyph, font, new Rectangle(x, bounds.Top, gw + 8, bounds.Height),
                    color, TextFormatFlags.NoPrefix | TextFormatFlags.NoPadding | TextFormatFlags.VerticalCenter);
                x += gw + tracking;
            }
        }
    }

    // A panel whose background is a CORRUPTURE material: opaque base, mineral
    // grain, optional sparse fractures with localized violet illumination
    // breathing in Living mode.  Atmosphere registration is automatic when
    // FractureIllumination is enabled and cost-free in Reduced/Static modes.
    internal class MaterialPanel : Panel
    {
        public MaterialKind Material = MaterialKind.Obsidian;
        public int MaterialSeed = 1;
        public bool Fractures;
        public bool FractureIllumination;
        public int AngularCut;

        public MaterialPanel()
        {
            SetStyle(ControlStyles.OptimizedDoubleBuffer | ControlStyles.AllPaintingInWmPaint |
                ControlStyles.ResizeRedraw, true);
            DoubleBuffered = true;
        }

        protected override void OnVisibleChanged(EventArgs e)
        {
            base.OnVisibleChanged(e);
            if (Visible && FractureIllumination) Motion.RegisterAtmosphere(this);
        }

        protected override void OnPaintBackground(PaintEventArgs e)
        {
            var bounds = ClientRectangle;
            if (AngularCut > 0)
            {
                using (var fill = new SolidBrush(Parent != null && Parent.BackColor.A == 255 ? Parent.BackColor : Ui.Void))
                    e.Graphics.FillRectangle(fill, bounds);
                using (var path = Ui.CutPanel(new Rectangle(0, 0, bounds.Width - 1, bounds.Height - 1), AngularCut))
                {
                    var state = e.Graphics.Save();
                    e.Graphics.SetClip(path);
                    Materials.PaintSurface(e.Graphics, bounds, Material, MaterialSeed);
                    e.Graphics.Restore(state);
                }
            }
            else Materials.PaintSurface(e.Graphics, bounds, Material, MaterialSeed);
            if (Fractures)
            {
                double illumination = FractureIllumination && Motion.AtmosphereEnabled ? Motion.Breath() : 0;
                Materials.PaintFractures(e.Graphics, bounds, MaterialSeed, illumination);
            }
        }
    }

    // Engine state pill — the dual VISION/VOICE operational indicators in the
    // header.  Live engines pulse gently in Living mode; states remain
    // non-color-only through the label text.
    internal sealed class EnginePill : Control
    {
        private string label = "VISION";
        private string state = "OFFLINE";
        private bool live;

        public EnginePill()
        {
            SetStyle(ControlStyles.UserPaint | ControlStyles.AllPaintingInWmPaint |
                ControlStyles.OptimizedDoubleBuffer | ControlStyles.ResizeRedraw, true);
            Size = new Size(104, 26);
            BackColor = Ui.Void;
        }

        public string Label { get { return label; } set { label = value ?? ""; Invalidate(); } }
        public string State { get { return state; } set { state = value ?? ""; Invalidate(); } }
        public bool Live
        {
            get { return live; }
            set
            {
                if (live == value) return;
                live = value;
                if (value && Visible) Motion.RegisterAtmosphere(this);
                Invalidate();
            }
        }

        protected override void OnVisibleChanged(EventArgs e)
        {
            base.OnVisibleChanged(e);
            if (Visible && live) Motion.RegisterAtmosphere(this);
        }

        protected override void OnPaint(PaintEventArgs e)
        {
            var g = e.Graphics;
            g.SmoothingMode = SmoothingMode.AntiAlias;
            using (var brush = new SolidBrush(BackColor))
                g.FillRectangle(brush, ClientRectangle);
            var bounds = new Rectangle(0, 0, Width - 1, Height - 1);
            bool fault = state.IndexOf("FAIL", StringComparison.OrdinalIgnoreCase) >= 0 ||
                state.IndexOf("ERROR", StringComparison.OrdinalIgnoreCase) >= 0;
            Color accent = !live ? Ui.Faint : fault ? Ui.Error : Ui.Cyan;
            using (var path = Ui.Rounded(bounds, bounds.Height / 2))
            {
                Ui.FillPath(g, path, Ui.Blend(Ui.Alloy, Ui.Carbon, .4));
                Ui.StrokePath(g, path, live ? Ui.Blend(Ui.Structure, accent, .45) : Ui.StructureSoft, 1);
            }
            double pulse = live && Motion.AtmosphereEnabled ? .55 + .45 * Motion.Breath() : 1;
            Color dot = live ? Ui.Blend(Ui.Alloy, accent, pulse) : Ui.Faint;
            using (var brush = new SolidBrush(dot))
                g.FillEllipse(brush, 10, Height / 2 - 3, 6, 6);
            TextRenderer.DrawText(g, label, Ui.MonoSmall, new Rectangle(20, 0, 44, Height),
                live ? accent : Ui.Faint, TextFormatFlags.VerticalCenter | TextFormatFlags.NoPrefix | TextFormatFlags.NoPadding);
            TextRenderer.DrawText(g, state, Ui.MonoSmall, new Rectangle(58, 0, Math.Max(20, Width - 62), Height),
                Ui.Muted, TextFormatFlags.VerticalCenter | TextFormatFlags.NoPrefix | TextFormatFlags.EndEllipsis);
        }
    }

    // Segmented horizontal audio level meter in the instrument language:
    // etched segments, cyan fill warming to gold then crimson at the clip
    // edge, honest idle floor.  Data-driven exclusively — never fabricated.
    internal sealed class LevelMeter : Control
    {
        private double levelDb = -90;
        private double displayed = -90;
        private bool active;
        private readonly Color fill, hot, clip;

        public LevelMeter(Color fillColor, Color hotColor, Color clipColor)
        {
            fill = fillColor; hot = hotColor; clip = clipColor;
            SetStyle(ControlStyles.UserPaint | ControlStyles.AllPaintingInWmPaint |
                ControlStyles.OptimizedDoubleBuffer | ControlStyles.ResizeRedraw, true);
            Height = 18;
            BackColor = Ui.Obsidian;
        }

        public void SetLevel(double dbfs)
        {
            active = true;
            levelDb = Math.Max(-90, Math.Min(0, dbfs));
            Invalidate();
        }

        public void Idle()
        {
            active = false;
            levelDb = -90;
            Invalidate();
        }

        protected override void OnPaint(PaintEventArgs e)
        {
            var g = e.Graphics;
            using (var brush = new SolidBrush(BackColor))
                g.FillRectangle(brush, ClientRectangle);
            var inner = new Rectangle(1, 3, Width - 2, Height - 6);
            using (var brush = new SolidBrush(Ui.Blend(BackColor, Ui.Ink, .35)))
                g.FillRectangle(brush, inner);
            // Ballistic smoothing toward the measured value: fast attack,
            // slower release — the meter feels physical without inventing data.
            double target = active ? levelDb : -90;
            displayed = target > displayed ? target : displayed + (target - displayed) * .28;
            double fraction = Math.Max(0, Math.Min(1, (displayed + 60) / 60.0));
            int segments = Math.Max(12, inner.Width / 9);
            double segWidth = inner.Width / (double)segments;
            for (int i = 0; i < segments; i++)
            {
                double segStart = i / (double)segments;
                if (segStart >= fraction) break;
                double t = i / (double)segments;
                Color color = t < .62 ? fill : t < .85 ? hot : clip;
                if (!active) color = Ui.Blend(BackColor, color, .25);
                int x = inner.Left + (int)Math.Round(i * segWidth);
                using (var brush = new SolidBrush(color))
                    g.FillRectangle(brush, x, inner.Top, Math.Max(1, (int)segWidth - 2), inner.Height);
            }
            // Etched segment separators survive over the fill.
            using (var pen = new Pen(BackColor, 1))
                for (int i = 1; i < segments; i++)
                {
                    int x = inner.Left + (int)Math.Round(i * segWidth);
                    g.DrawLine(pen, x, inner.Top, x, inner.Bottom);
                }
            using (var pen = new Pen(Ui.StructureSoft, 1))
                g.DrawRectangle(pen, 0, 2, Width - 1, Height - 4);
        }
    }

    // Rolling signal waveform visualization.  Samples are real measured RMS
    // levels pushed by the owning workspace; the control simply renders
    // history — flatline honesty when the engine is idle.
    internal sealed class SignalWaveform : Control
    {
        private readonly double[] samples;
        private int head, count;
        private bool active;

        public SignalWaveform(int capacity)
        {
            samples = new double[Math.Max(16, capacity)];
            SetStyle(ControlStyles.UserPaint | ControlStyles.AllPaintingInWmPaint |
                ControlStyles.OptimizedDoubleBuffer | ControlStyles.ResizeRedraw, true);
            BackColor = Ui.Obsidian;
        }

        public void Push(double level01)
        {
            samples[head] = Math.Max(0, Math.Min(1, level01));
            head = (head + 1) % samples.Length;
            count = Math.Min(count + 1, samples.Length);
            active = true;
            Invalidate();
        }

        public void Idle()
        {
            active = false;
            count = 0;
            head = 0;
            Invalidate();
        }

        protected override void OnPaint(PaintEventArgs e)
        {
            var g = e.Graphics;
            using (var brush = new SolidBrush(BackColor))
                g.FillRectangle(brush, ClientRectangle);
            g.SmoothingMode = SmoothingMode.AntiAlias;
            var inner = new Rectangle(8, 6, Width - 16, Height - 12);
            if (inner.Width < 20 || inner.Height < 10) return;
            // Instrument graticule: faint etched centerline and quarter marks.
            int cy = inner.Top + inner.Height / 2;
            using (var pen = new Pen(Ui.StructureSoft, 1))
                g.DrawLine(pen, inner.Left, cy, inner.Right, cy);
            using (var pen = new Pen(Ui.Blend(BackColor, Ui.StructureSoft, .5), 1))
            {
                g.DrawLine(pen, inner.Left, inner.Top + inner.Height / 4, inner.Right, inner.Top + inner.Height / 4);
                g.DrawLine(pen, inner.Left, inner.Bottom - inner.Height / 4, inner.Right, inner.Bottom - inner.Height / 4);
            }
            if (count < 2)
            {
                if (!active)
                    TextRenderer.DrawText(g, "signal idle", Ui.MonoSmall, inner, Ui.Faint,
                        TextFormatFlags.HorizontalCenter | TextFormatFlags.VerticalCenter | TextFormatFlags.NoPrefix);
                return;
            }
            int bars = Math.Min(count, inner.Width / 3);
            double step = inner.Width / (double)bars;
            for (int i = 0; i < bars; i++)
            {
                int sourceIndex = (head - count + (count - bars + i) + samples.Length * 2) % samples.Length;
                double amplitude = samples[sourceIndex];
                int half = Math.Max(1, (int)Math.Round(amplitude * inner.Height / 2.0));
                int x = inner.Left + (int)Math.Round(i * step);
                // Violet energy with occasional gold sparkle at peaks — the
                // CORRUPTURE signal language.
                Color color = amplitude > .86 ? Ui.Gold : Ui.Blend(Ui.Corruption, Ui.Rupture, amplitude * .5);
                using (var brush = new SolidBrush(color))
                    g.FillRectangle(brush, x, cy - half, Math.Max(1, (int)step - 1), half * 2);
            }
        }
    }

    // Conceptual routing path — MICROPHONE, VOXTRIX, OUTPUT nodes joined by
    // illuminated channels.  Illumination reflects actual engine state passed
    // in by the owner; an inactive chain renders dark and honest.
    internal sealed class RoutingPath : Control
    {
        private string[] nodes = { "MICROPHONE", "VOXTRIX", "OUTPUT" };
        private int activeStage;
        private bool converting;

        public RoutingPath()
        {
            SetStyle(ControlStyles.UserPaint | ControlStyles.AllPaintingInWmPaint |
                ControlStyles.OptimizedDoubleBuffer | ControlStyles.ResizeRedraw, true);
            BackColor = Ui.Obsidian;
        }

        public void SetNodes(params string[] labels)
        {
            if (labels != null && labels.Length >= 2) nodes = labels;
            Invalidate();
        }

        public void SetState(bool engineConverting, int stage)
        {
            converting = engineConverting;
            activeStage = Math.Max(0, Math.Min(nodes.Length, stage));
            if (converting) Motion.RegisterAtmosphere(this);
            Invalidate();
        }

        protected override void OnVisibleChanged(EventArgs e)
        {
            base.OnVisibleChanged(e);
            if (Visible && converting) Motion.RegisterAtmosphere(this);
        }

        protected override void OnPaint(PaintEventArgs e)
        {
            var g = e.Graphics;
            g.SmoothingMode = SmoothingMode.AntiAlias;
            using (var brush = new SolidBrush(BackColor))
                g.FillRectangle(brush, ClientRectangle);
            int n = nodes.Length;
            if (n == 0 || Width < 80) return;
            int cy = Height / 2;
            int margin = 14;
            int nodeWidth = Math.Min(118, (Width - margin * 2 - (n - 1) * 44) / n);
            if (nodeWidth < 40) return;
            int total = nodeWidth * n + (n - 1) * 44;
            int x = (Width - total) / 2;
            double breath = converting && Motion.AtmosphereEnabled ? .5 + .5 * Motion.Breath() : 1;
            for (int i = 0; i < n; i++)
            {
                bool lit = converting && i < activeStage;
                var box = new Rectangle(x, cy - 15, nodeWidth, 30);
                using (var path = Ui.CutPanel(box, 7))
                {
                    Ui.FillPath(g, path, lit ? Ui.Blend(Ui.Carbon, Ui.Corruption, .16 * breath + .08) : Ui.Carbon);
                    Ui.StrokePath(g, path, lit ? Ui.Blend(Ui.Structure, Ui.Corruption, .5) : Ui.StructureSoft, 1);
                }
                TextRenderer.DrawText(g, nodes[i], Ui.MonoSmall, box,
                    lit ? Ui.Rupture : Ui.Faint, TextFormatFlags.HorizontalCenter | TextFormatFlags.VerticalCenter | TextFormatFlags.NoPrefix | TextFormatFlags.EndEllipsis);
                if (i < n - 1)
                {
                    int x1 = x + nodeWidth + 4, x2 = x + nodeWidth + 40;
                    bool channelLit = converting && i + 1 < activeStage;
                    Color channel = channelLit ? Ui.Blend(Ui.StructureSoft, Ui.Corruption, .45 + .35 * breath) : Ui.StructureSoft;
                    using (var pen = new Pen(channel, channelLit ? 1.6f : 1f))
                        g.DrawLine(pen, x1, cy, x2, cy);
                    using (var brush = new SolidBrush(channel))
                        g.FillPolygon(brush, new[] { new Point(x2, cy), new Point(x2 - 5, cy - 3), new Point(x2 - 5, cy + 3) });
                }
                x += nodeWidth + 44;
            }
        }
    }

    // Designed empty state — emblem, title, guidance and an optional action.
    // An empty library must read as an intentional place, not a broken page.
    internal sealed class EmptyState : Control
    {
        public FluxIcon Emblem = FluxIcon.Info;
        public string Title = "Nothing here yet";
        public string Detail = "";
        public Color Accent = Ui.Gold;

        public EmptyState()
        {
            SetStyle(ControlStyles.UserPaint | ControlStyles.AllPaintingInWmPaint |
                ControlStyles.OptimizedDoubleBuffer | ControlStyles.ResizeRedraw, true);
            BackColor = Ui.Obsidian;
        }

        protected override void OnPaint(PaintEventArgs e)
        {
            var g = e.Graphics;
            g.SmoothingMode = SmoothingMode.AntiAlias;
            using (var brush = new SolidBrush(BackColor))
                g.FillRectangle(brush, ClientRectangle);

            int cardW = Math.Min(Math.Max(Ui.S(220), Width - Ui.S(48)), Ui.S(560));
            int padX = Ui.S(28), padY = Ui.S(22);
            int textW = Math.Max(Ui.S(120), cardW - padX * 2);
            int emblemSize = Ui.S(56), titleH = Ui.S(30);
            Size detailSize = Size.Empty;
            if (!string.IsNullOrEmpty(Detail))
                detailSize = TextRenderer.MeasureText(g, Detail, Ui.Body, new Size(textW, 1000),
                    TextFormatFlags.WordBreak | TextFormatFlags.NoPrefix);
            int detailH = string.IsNullOrEmpty(Detail) ? 0 : detailSize.Height + Ui.S(2);
            int cardH = padY * 2 + emblemSize + Ui.S(12) + titleH + (detailH == 0 ? 0 : Ui.S(6) + detailH);
            int maxH = Math.Max(Ui.S(150), Height - Ui.S(24));
            if (cardH > maxH)
            {
                detailH = Math.Max(0, maxH - (padY * 2 + emblemSize + Ui.S(12) + titleH + Ui.S(6)));
                cardH = maxH;
            }
            int x = Math.Max(Ui.S(8), (Width - cardW) / 2);
            int y = Math.Max(Ui.S(10), (Height - cardH) / 2);
            var card = new Rectangle(x, y, Math.Min(cardW, Width - x - Ui.S(8)), Math.Min(cardH, Height - y - Ui.S(8)));
            Materials.PaintGlow(g, ClientRectangle, Accent, 18, .5, .5, .36, .40);
            using (var path = Ui.Rounded(card, Ui.S(14)))
            {
                using (var brush = new LinearGradientBrush(card,
                    Ui.Blend(Prism.PanelRaised, Accent, .045), Ui.Blend(Prism.Panel, Ui.Ink, .10), 90f))
                    g.FillPath(brush, path);
                Ui.StrokePath(g, path, Ui.Blend(Prism.Edge, Accent, .20), 1.2f);
            }
            int lineW = Math.Min(Ui.S(150), Math.Max(Ui.S(48), card.Width / 3));
            using (var brush = new LinearGradientBrush(new Rectangle(card.X + (card.Width - lineW) / 2, card.Y, lineW, 2),
                Color.FromArgb(0, Accent), Color.FromArgb(0, Accent), 0f))
            {
                brush.InterpolationColors = new ColorBlend(3) {
                    Colors = new[] { Color.FromArgb(0, Accent), Color.FromArgb(170, Accent), Color.FromArgb(0, Accent) },
                    Positions = new[] { 0f, .5f, 1f } };
                g.FillRectangle(brush, card.X + (card.Width - lineW) / 2, card.Y, lineW, 1);
            }

            int cx = card.X + card.Width / 2;
            int cy = card.Y + padY + emblemSize / 2;
            var emblem = new Rectangle(cx - emblemSize / 2, cy - emblemSize / 2, emblemSize, emblemSize);
            using (var path = Ui.CutPanel(emblem, Ui.S(11)))
            {
                Materials.PaintScarGlassFill(g, path, emblem, false);
                Ui.StrokePath(g, path, Ui.Blend(Ui.Structure, Accent, .34), 1);
            }
            int icon = Ui.S(26);
            FluxIcons.Draw(g, Emblem, new Rectangle(cx - icon / 2, cy - icon / 2, icon, icon), Accent, Math.Max(1.7f, Ui.S(1.8f)));
            int titleY = emblem.Bottom + Ui.S(12);
            TextRenderer.DrawText(g, Title, Ui.Heading, new Rectangle(card.X + padX, titleY, card.Width - padX * 2, titleH),
                Ui.Spectral, TextFormatFlags.HorizontalCenter | TextFormatFlags.NoPrefix | TextFormatFlags.EndEllipsis);
            if (detailH > 0)
                TextRenderer.DrawText(g, Detail, Ui.Body,
                    new Rectangle(card.X + padX, titleY + titleH + Ui.S(6), card.Width - padX * 2, detailH),
                    Ui.Muted, TextFormatFlags.HorizontalCenter | TextFormatFlags.WordBreak | TextFormatFlags.NoPrefix);
        }
    }
}
