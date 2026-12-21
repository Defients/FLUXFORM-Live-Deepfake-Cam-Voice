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
