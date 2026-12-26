using System;
using System.Collections.Generic;
using System.Diagnostics;
using System.Drawing;
using System.Drawing.Drawing2D;
using System.Drawing.Imaging;
using System.Globalization;
using System.Runtime.InteropServices;
using System.Windows.Forms;

namespace Fluxform
{
    // PRISMATIX IV — THE LIVING STUDIO presentation primitives.
    //
    // Rendering rules inherited from CORRUPTURE II: no Transparent backgrounds,
    // every control fills its client rectangle first, and geometry is computed
    // from the current size (scaled through Ui.S) rather than accumulated
    // offsets.  Additional PRISMATIX IV rules:
    //   * one selected-tab treatment everywhere (a darkened amethyst pill,
    //     violet hairline and restrained crown sheen);
    //   * operational teal is reserved for genuine live signal, crimson for
    //     anatomy or an explicitly labelled fault, amethyst for primary action;
    //   * every state is paired with text and shape, never color alone.
    internal static class Prism
    {
        // Panel tones equal the Alloy/Carbon material bases so legacy rows
        // painted with Ui.Obsidian sit seamlessly on PRISMATIX panels.
        public static readonly Color Panel = Ui.Obsidian;
        public static readonly Color PanelRaised = Ui.Carbon;
        public static readonly Color Edge = Ui.Structure;
        public static readonly Color EdgeLight = Ui.Corruption;
        public static readonly Color Warm = Ui.Spectral;

        public static readonly Font Display = Ui.DisplayFont("Segoe UI Semilight", 17f, FontStyle.Regular);
        public static readonly Font Title = Ui.DisplayFont("Segoe UI Semibold", 12f, FontStyle.Regular);
        public static readonly Font Tab = Ui.DisplayFont("Segoe UI", 10.5f, FontStyle.Regular);
        public static readonly Font TabStrong = Ui.DisplayFont("Segoe UI Semibold", 10.5f, FontStyle.Regular);
        public static readonly Font Wordmark = Ui.BrandDisplayFont("Segoe UI Semibold", 13f, FontStyle.Regular);
        public static readonly Font WordmarkSub = Ui.BrandDisplayFont("Segoe UI", 8f, FontStyle.Regular);
        public static readonly Font Name = Font("Segoe UI Semibold", 12.7f, FontStyle.Regular);

        private static Font Font(string family, float points, FontStyle style)
        {
            return new Font(family, points * Ui.SimulatedScale, style, GraphicsUnit.Point);
        }

        public static bool HighContrast { get { return SystemInformation.HighContrast; } }

        public static Color Text { get { return HighContrast ? SystemColors.WindowText : Warm; } }
        public static Color Quiet { get { return HighContrast ? SystemColors.GrayText : Ui.Muted; } }

        // Graphite panel with a whisper of grain, a hairline edge and a
        // restrained violet edge-light along the crown and foot.
        public static void PaintPanel(Graphics g, Rectangle bounds, Color parentBack, int radius, int seed, bool raised, bool lit, MaterialKind? material = null, bool matte = false, bool borderless = false)
        {
            if (parentBack.A != 0)
                using (var brush = new SolidBrush(parentBack)) g.FillRectangle(brush, bounds);
            if (bounds.Width < 4 || bounds.Height < 4) return;
            g.SmoothingMode = SmoothingMode.AntiAlias;
            var shape = new Rectangle(bounds.X, bounds.Y, bounds.Width - 1, bounds.Height - 1);
            Color fill = HighContrast ? SystemColors.Window : raised ? PanelRaised : Panel;
            using (var path = material == MaterialKind.BrushedPanel ? Materials.MachinedEdge(shape, radius) : Ui.Rounded(shape, radius))
            {
                Ui.FillPath(g, path, fill);
                if (!HighContrast && !matte)
                {
                    var state = g.Save();
                    g.SetClip(path);
                    Materials.PaintSurface(g, shape, material ?? (raised ? MaterialKind.CarbonPanel : MaterialKind.Alloy), seed);
                    Materials.PaintAmbient(g, shape, raised);
                    if (shape.Width > 0 && shape.Height > 0)
                        using (var shade = new LinearGradientBrush(shape,
                            Color.FromArgb(9, Ui.Spectral), Color.FromArgb(13, Ui.Ink), 90f))
                            g.FillRectangle(shade, shape);
                    g.Restore(state);
                }
                if (!borderless || HighContrast) Ui.StrokePath(g, path, HighContrast ? SystemColors.WindowText : Edge, 1);
                if (lit && !HighContrast)
                {
                    // Black Amethyst keeps container chrome quiet: one short crown
                    // sheen only.  A continuous violet perimeter made every panel
                    // read as selected and is intentionally not reproduced.
                    int inset = Math.Max(radius, Ui.S(18));
                    var top = new Rectangle(shape.X + inset, shape.Y, Math.Max(2, shape.Width - inset * 2), 1);
                    using (var pen = new LinearGradientBrush(new Rectangle(top.X, 0, top.Width, 2),
                        Color.FromArgb(0, EdgeLight), Color.FromArgb(0, EdgeLight), 0f))
                    {
                        var blend = new ColorBlend(3) {
                            Colors = new[] { Color.FromArgb(0, EdgeLight), Color.FromArgb(72, EdgeLight), Color.FromArgb(0, EdgeLight) },
                            Positions = new[] { 0f, .5f, 1f } };
                        pen.InterpolationColors = blend;
                        g.FillRectangle(pen, top);
                    }
                }
            }
        }

        public static void PaintSelectedPill(Graphics g, Rectangle bounds, bool focused)
        {
            g.SmoothingMode = SmoothingMode.AntiAlias;
            using (var path = Ui.Rounded(bounds, Math.Max(4, bounds.Height / 4)))
            {
                if (HighContrast)
                {
                    Ui.FillPath(g, path, SystemColors.Highlight);
                    return;
                }
                // Black Amethyst selection is a filled violet pill.  The accent
                // is darkened enough that ordinary-size white label text keeps
                // the 4.5:1 contrast floor; the bright token remains in the edge
                // and icon treatment rather than behind the text.
                using (var fill = new LinearGradientBrush(bounds,
                    Ui.Blend(Ui.Gold, Ui.Ink, .24), Ui.Blend(Ui.Gold, Ui.Ink, .42), 90f))
                    g.FillPath(fill, path);
                Ui.StrokePath(g, path, Ui.Blend(Ui.GoldDim, Ui.Gold, .35), 1f);
                using (var top = new Pen(Ui.WithAlpha(Ui.FluxHighlight, 76), 1f))
                    g.DrawLine(top, bounds.X + Ui.S(8), bounds.Y + 1, bounds.Right - Ui.S(8), bounds.Y + 1);
            }
        }

        public static void FocusRing(Graphics g, Rectangle bounds)
        {
            using (var halo = new Pen(HighContrast ? SystemColors.Highlight : Ui.WithAlpha(Ui.FluxHighlight, 70), Math.Max(2f, Ui.S(2.6f))))
                using (var outer = Ui.Rounded(Rectangle.Inflate(bounds, 1, 1), Ui.S(6))) g.DrawPath(halo, outer);
            using (var pen = new Pen(HighContrast ? SystemColors.Highlight : Ui.WithAlpha(Ui.FluxHighlight, 205), Math.Max(1f, Ui.S(1.2f))))
                using (var inner = Ui.Rounded(bounds, Ui.S(5))) g.DrawPath(pen, inner);
        }

        public static string Ellipsize(string text, Font font, int width)
        {
            if (string.IsNullOrEmpty(text) || width <= 0) return "";
            if (TextRenderer.MeasureText(text, font).Width <= width) return text;
            int low = 0, high = text.Length;
            while (low < high)
            {
                int mid = (low + high + 1) / 2;
                if (TextRenderer.MeasureText(text.Substring(0, mid) + "…", font).Width <= width) low = mid;
                else high = mid - 1;
            }
            return low <= 0 ? "…" : text.Substring(0, low) + "…";
        }
    }

    // Panel host for composed regions.  Paints the graphite material itself so
    // children sit on an opaque, known color (Prism.Panel).
    internal class PrismPanel : Panel
    {
        public int Radius = 10;
        public int Seed = 17;
        public bool Lit = true;
        // Standard WinForms children inherit a single background colour.
        // Keep their panel and every nested backdrop on that same finish.
        public bool Matte;
        public bool Borderless;
        // Optional bespoke material; unset means the standard Alloy/CarbonPanel
        // selection by elevation.  Set once at construction.
        public MaterialKind? Material;

        // Buffer the child controls together on inspector surfaces. Live
        // preview and meter surfaces keep their independent paint cadence.
        internal bool CompositeChildren { get; set; }

        protected override CreateParams CreateParams
        {
            get
            {
                const int WsExComposited = 0x02000000;
                var parameters = base.CreateParams;
                if (CompositeChildren) parameters.ExStyle |= WsExComposited;
                return parameters;
            }
        }

        public PrismPanel()
        {
            SetStyle(ControlStyles.UserPaint | ControlStyles.AllPaintingInWmPaint |
                ControlStyles.OptimizedDoubleBuffer | ControlStyles.ResizeRedraw, true);
            BackColor = Prism.Panel;
            Radius = Ui.S(10);
        }

        protected override void OnPaintBackground(PaintEventArgs e) { }

        protected override void OnPaint(PaintEventArgs e)
        {
            Color parent = Parent != null ? Parent.BackColor : Ui.Void;
            // The shell glow extends into the four corners outside the rim.
            // Replay only those pixels, in shell coordinates.
            if (Matte && Parent is FluxPanel && Width > 2 * Radius && Height > 2 * Radius)
            {
                var g = e.Graphics;
                var state = g.Save();
                int inset = Radius + 1;
                g.ExcludeClip(new Rectangle(inset, 0, Width - 2 * inset, Height));
                g.ExcludeClip(new Rectangle(0, inset, Width, Height - 2 * inset));
                g.TranslateTransform(-Left, -Top);
                using (var args = new PaintEventArgs(g, Bounds))
                {
                    InvokePaintBackground(Parent, args);
                    InvokePaint(Parent, args);
                }
                g.Restore(state);
                parent = Color.Transparent;
            }
            Prism.PaintPanel(e.Graphics, ClientRectangle, parent, Radius, Seed, false, Lit, Material, Matte, Borderless);
            base.OnPaint(e);
        }

        // Paints this panel's material behind a child so the child's corners
        // show the real surface instead of a flat square of the parent color.
        public void PaintBackdrop(Graphics graphics, Control child)
        {
            var state = graphics.Save();
            graphics.SetClip(new Rectangle(0, 0, child.Width, child.Height));
            graphics.TranslateTransform(-child.Left, -child.Top);
            Color parent = Parent != null ? Parent.BackColor : Ui.Void;
            Prism.PaintPanel(graphics, ClientRectangle, parent, Radius, Seed, false, Lit, Material, Matte, Borderless);
            graphics.Restore(state);
        }

        // Walks up past intermediate layout containers (for example FluxScrollView
        // and its FlowLayoutPanel) so nested controls can show the real material
        // of their owning PrismPanel instead of a flat rectangle seam.
        public static bool PaintAncestorBackdrop(Graphics graphics, Control child)
        {
            if (graphics == null || child == null) return false;
            int offsetX = 0, offsetY = 0;
            Control current = child;
            while (current.Parent != null)
            {
                offsetX += current.Left;
                offsetY += current.Top;
                current = current.Parent;
                var panel = current as PrismPanel;
                if (panel != null)
                {
                    var state = graphics.Save();
                    graphics.SetClip(new Rectangle(0, 0, child.Width, child.Height));
                    graphics.TranslateTransform(-offsetX, -offsetY);
                    Color parent = panel.Parent != null ? panel.Parent.BackColor : Ui.Void;
                    Prism.PaintPanel(graphics, panel.ClientRectangle, parent, panel.Radius, panel.Seed, false, panel.Lit, panel.Material, panel.Matte, panel.Borderless);
                    graphics.Restore(state);
                    return true;
                }
            }
            return false;
        }
    }

    // ---------------- tabs ----------------

    internal enum PrismTabStyle { Destination, Segments, Chips }

    // One tab control for the top destinations, the Edit look editors and the
    // refinement regions.  Keyboard: Left/Right/Home/End move and activate;
    // the control is a single tab stop exposing PageTab children to UIA.
    internal sealed class PrismTabs : Control
    {
        public sealed class Item
        {
            public string Text;
            public FluxIcon Icon;
            public string Description;
        }

        private readonly List<Item> items = new List<Item>();
        private readonly List<Rectangle> bounds = new List<Rectangle>();
        private readonly MotionChannel selectionMotion;
        private Rectangle selectionFrom, selectionTo;
        private int selected, hot = -1;
        private bool denseIcons, forceDenseIcons;
        public PrismTabStyle Style = PrismTabStyle.Destination;
        public event EventHandler SelectedIndexChanged;
        public event Action<int> ItemHovered;
        public event Action<int> ItemFocused;
        private bool stretch;
        public bool Stretch
        {
            get { return stretch; }
            set { if (stretch != value) { stretch = value; Layout2(); Invalidate(); } }
        }

        public PrismTabs()
        {
            SetStyle(ControlStyles.SupportsTransparentBackColor, true);
            SetStyle(ControlStyles.UserPaint | ControlStyles.AllPaintingInWmPaint |
                ControlStyles.OptimizedDoubleBuffer | ControlStyles.ResizeRedraw | ControlStyles.Selectable, true);
            TabStop = true;
            BackColor = Ui.Void;
            Cursor = Cursors.Hand;
            selectionMotion = new MotionChannel(this);
            selectionMotion.Snap(1);
            AccessibleRole = AccessibleRole.PageTabList;
        }

        public int Count { get { return items.Count; } }
        public bool DenseIcons { get { return denseIcons; } }
        public bool ForceDenseIcons
        {
            get { return forceDenseIcons; }
            set
            {
                if (forceDenseIcons == value) return;
                forceDenseIcons = value;
                Layout2();
                Invalidate();
            }
        }
        public string TextAt(int index) { return index >= 0 && index < items.Count ? items[index].Text : null; }

        public void SetItems(params Item[] values)
        {
            items.Clear();
            items.AddRange(values);
            if (selected >= items.Count) selected = 0;
            Layout2();
            Invalidate();
        }

        public int SelectedIndex
        {
            get { return selected; }
            set { SetSelected(value, false); }
        }

        public string SelectedText { get { return TextAt(selected); } }

        // Programmatic activation through the same path as a click.
        public void Activate(int index) { SetSelected(index, true); }

        private void SetSelected(int index, bool raise)
        {
            if (index < -1 || index >= items.Count) return;
            if (index == selected) { Invalidate(); return; }
            Rectangle from = CurrentSelectionBounds();
            Rectangle to = index >= 0 && index < bounds.Count ? bounds[index] : Rectangle.Empty;
            selected = index;
            if (!from.IsEmpty && !to.IsEmpty)
            {
                selectionFrom = from;
                selectionTo = to;
                selectionMotion.Snap(0);
                selectionMotion.To(1, Motion.ToggleMs, true);
            }
            else selectionMotion.Snap(1);
            Invalidate();
            if (raise)
            {
                var handler = SelectedIndexChanged;
                if (handler != null) handler(this, EventArgs.Empty);
            }
            AccessibilityNotifyClients(AccessibleEvents.Selection, Math.Max(0, index));
        }

        private Font ItemFont(bool strong)
        {
            return Style == PrismTabStyle.Destination ? (strong ? Prism.TabStrong : Prism.Tab) :
                Style == PrismTabStyle.Segments ? (strong ? Ui.TabStrong : Ui.Tab) : Ui.Tab;
        }

        public int PreferredWidth()
        {
            int total = 0;
            foreach (var item in items) total += ItemWidth(item) + Gap();
            return Math.Max(0, total - Gap());
        }

        public bool RegionIcons;
        private static void RegionSymbol(Graphics g, string label, Rectangle r, Color ink)
        {
            var state = g.Save();
            g.TranslateTransform(r.X + r.Width / 2f - Ui.S(10), r.Y + Ui.S(5));
            g.ScaleTransform((float)Ui.Scale, (float)Ui.Scale);
            using (var p = new Pen(ink, 1.45f))
            {
                p.StartCap = p.EndCap = System.Drawing.Drawing2D.LineCap.Round;
                if (label == "Eyes")
                {
                    g.DrawBezier(p, 1,10,6,2,14,2,19,10);
                    g.DrawBezier(p, 1,10,6,18,14,18,19,10);
                    g.DrawEllipse(p,7,7,6,6);
                }
                else if (label == "Nose")
                {
                    g.DrawBezier(p,10,2,10,10,3,13,8,15);
                    g.DrawBezier(p,8,15,16,18,18,14,15,12);
                }
                else if (label == "Lips")
                {
                    g.DrawBeziers(p, new[] {new Point(1,10),new Point(7,7),new Point(7,4),new Point(10,7),new Point(13,4),new Point(14,7),new Point(19,10)});
                    g.DrawBezier(p,1,10,5,17,15,17,19,10);
                    g.DrawLine(p,2,10,18,10);
                }
                else if (label == "Skin")
                {
                    g.DrawArc(p,2,2,16,16,-25,280);
                    g.DrawLine(p,14,1,14,8); g.DrawLine(p,11,4,17,4);
                    g.DrawEllipse(p,6,8,2,2); g.DrawEllipse(p,10,12,2,2);
                }
                else
                {
                    g.DrawBezier(p,3,8,3,0,17,0,17,8);
                    g.DrawBezier(p,3,8,4,22,16,22,17,8);
                }
            }
            g.Restore(state);
        }

        private int Gap() { return Style == PrismTabStyle.Chips ? Ui.S(8) : Style == PrismTabStyle.Segments ? Ui.S(6) : Ui.S(14); }

        private int ItemWidth(Item item)
        {
            int text = TextRenderer.MeasureText(item.Text ?? "", ItemFont(true)).Width;
            int icon = item.Icon == FluxIcon.None ? 0 : Ui.S(18) + Ui.S(8);
            int pad = Style == PrismTabStyle.Chips ? Ui.S(14) : Ui.S(22);
            return text + icon + pad * 2;
        }

        private void Layout2()
        {
            bounds.Clear();
            if (items.Count == 0) return;
            int gap = Gap();
            int height = Style == PrismTabStyle.Destination ? Math.Min(Height - Ui.S(10), Ui.S(36)) :
                Math.Min(Height - Ui.S(8), Style == PrismTabStyle.Chips ? Ui.S(RegionIcons ? 52 : 32) : Ui.S(36));
            int top = (Height - height) / 2 - (Style == PrismTabStyle.Destination ? Ui.S(2) : Ui.S(2));
            if (Stretch)
            {
                int each = (Width - gap * (items.Count - 1)) / items.Count;
                for (int i = 0; i < items.Count; i++)
                    bounds.Add(new Rectangle(i * (each + gap), top, each, height));
                return;
            }
            int total = PreferredWidth();
            int x = Style == PrismTabStyle.Chips ? 0 : Math.Max(0, (Width - total) / 2);
            if (Style == PrismTabStyle.Chips)
            {
                // Category chips wrap onto additional rows rather than clipping: every
                // region stays reachable at high DPI and narrow widths.
                int rowHeight = Ui.S(RegionIcons ? 52 : 32), rowGap = Ui.S(6), y = Math.Max(0, Ui.S(5));
                for (int i = 0; i < items.Count; i++)
                {
                    int w = ItemWidth(items[i]);
                    if (x > 0 && x + w > Width) { y += rowHeight + rowGap; x = 0; }
                    if (w > Width) w = Math.Max(Ui.S(40), Width);
                    bounds.Add(new Rectangle(x, y, w, rowHeight));
                    x += w + gap;
                }
                return;
            }
            int gapUse = gap;
            var widths = new int[items.Count];
            int itemTotal = 0;
            for (int i = 0; i < items.Count; i++)
            {
                widths[i] = ItemWidth(items[i]);
                itemTotal += widths[i];
            }
            bool compressed = items.Count > 0 && itemTotal + gap * (items.Count - 1) > Width;
            denseIcons = false;
            bool canUseDenseIcons = Style == PrismTabStyle.Destination;
            if (canUseDenseIcons)
                foreach (var item in items) canUseDenseIcons &= item.Icon != FluxIcon.None;
            if (canUseDenseIcons && forceDenseIcons)
            {
                // Width alone is inventory-dependent: a consumer build has one
                // fewer destination and can sometimes fit three full captions
                // where a development build cannot. Compact chrome must still
                // use the same stable icon language in both inventories.
                compressed = true;
                denseIcons = true;
                gapUse = Ui.S(6);
                int denseWidth = Ui.S(44);
                int denseTotal = denseWidth * items.Count + gapUse * (items.Count - 1);
                x = Math.Max(0, (Width - denseTotal) / 2);
                for (int i = 0; i < widths.Length; i++) widths[i] = denseWidth;
            }
            else if (compressed)
            {
                int minimumGap = Ui.S(6);
                int overflow = itemTotal + gapUse * (items.Count - 1) - Width;
                int reduction = items.Count > 1 ? (int)Math.Ceiling(overflow / (double)(items.Count - 1)) : 0;
                gapUse = Math.Max(minimumGap, gapUse - reduction);
                int available = Math.Max(0, Width - gapUse * (items.Count - 1));
                if (available >= itemTotal)
                {
                    x = Math.Max(0, (Width - (itemTotal + gapUse * (items.Count - 1))) / 2);
                }
                else
                {
                    double scale = available / (double)Math.Max(1, itemTotal);
                    if (canUseDenseIcons && scale < .75)
                    {
                        // Compact chrome should not present a row of meaningless
                        // one-word fragments.  Every destination already has a
                        // recognizable icon and a UIA page-tab name, so narrow
                        // headers switch as a set to full-hit-area icon tabs.
                        denseIcons = true;
                        gapUse = minimumGap;
                        int denseWidth = Ui.S(44);
                        int denseTotal = denseWidth * items.Count + gapUse * (items.Count - 1);
                        x = Math.Max(0, (Width - denseTotal) / 2);
                        for (int i = 0; i < widths.Length; i++) widths[i] = denseWidth;
                    }
                    else
                    {
                        int assigned = 0;
                        for (int i = 0; i < widths.Length; i++)
                        {
                            int original = widths[i];
                            widths[i] = Math.Min(original, Math.Max(Ui.S(42), (int)Math.Floor(original * scale)));
                            assigned += widths[i];
                        }
                        int spare = available - assigned;
                        while (spare > 0)
                        {
                            bool progressed = false;
                            for (int i = 0; i < widths.Length && spare > 0; i++)
                            {
                                if (widths[i] >= ItemWidth(items[i])) continue;
                                widths[i]++;
                                spare--;
                                progressed = true;
                            }
                            if (!progressed) break;
                        }
                        x = 0;
                    }
                }
            }
            for (int i = 0; i < items.Count; i++)
            {
                int w = compressed ? widths[i] : ItemWidth(items[i]);
                bounds.Add(new Rectangle(x, top, w, height));
                x += w + (compressed ? gapUse : gap);
            }
        }

        // Height required to present every chip without clipping at the given width.
        public int PreferredHeight(int width)
        {
            if (items.Count == 0) return 0;
            if (Style != PrismTabStyle.Chips || width <= 0) return Ui.S(44);
            int gap = Gap(), x = 0, rows = 1;
            foreach (var item in items)
            {
                int w = ItemWidth(item);
                if (x > 0 && x + w > width) { rows++; x = 0; }
                x += Math.Min(w, Math.Max(Ui.S(40), width)) + gap;
            }
            return rows * Ui.S(RegionIcons ? 52 : 32) + (rows - 1) * Ui.S(6) + Ui.S(10);
        }

        protected override void OnResize(EventArgs e) { Layout2(); selectionMotion.Snap(1); base.OnResize(e); }

        private Rectangle CurrentSelectionBounds()
        {
            if (selected >= 0 && selected < bounds.Count)
            {
                var target = bounds[selected];
                if (selectionMotion.Value < .999 && !selectionFrom.IsEmpty && !selectionTo.IsEmpty)
                {
                    double t = selectionMotion.Value;
                    return new Rectangle(
                        selectionFrom.X + (int)Math.Round((selectionTo.X - selectionFrom.X) * t),
                        selectionFrom.Y + (int)Math.Round((selectionTo.Y - selectionFrom.Y) * t),
                        selectionFrom.Width + (int)Math.Round((selectionTo.Width - selectionFrom.Width) * t),
                        selectionFrom.Height + (int)Math.Round((selectionTo.Height - selectionFrom.Height) * t));
                }
                return target;
            }
            return Rectangle.Empty;
        }

        private int HitTest(Point point)
        {
            for (int i = 0; i < bounds.Count; i++) if (bounds[i].Contains(point)) return i;
            return -1;
        }

        protected override void OnMouseMove(MouseEventArgs e)
        {
            int index = HitTest(e.Location);
            if (index != hot)
            {
                hot = index;
                Invalidate();
                var handler = ItemHovered;
                if (handler != null) handler(index);
            }
            base.OnMouseMove(e);
        }

        protected override void OnMouseLeave(EventArgs e)
        {
            if (hot != -1)
            {
                hot = -1;
                Invalidate();
                var handler = ItemHovered;
                if (handler != null) handler(-1);
            }
            base.OnMouseLeave(e);
        }

        protected override void OnMouseDown(MouseEventArgs e)
        {
            if (e.Button == MouseButtons.Left)
            {
                int index = HitTest(e.Location);
                if (index >= 0) { Focus(); SetSelected(index, true); }
            }
            base.OnMouseDown(e);
        }

        protected override bool IsInputKey(Keys keyData)
        {
            var key = keyData & Keys.KeyCode;
            return key == Keys.Left || key == Keys.Right || key == Keys.Home || key == Keys.End || base.IsInputKey(keyData);
        }

        protected override void OnKeyDown(KeyEventArgs e)
        {
            int target = selected;
            if (e.KeyCode == Keys.Left) target = Math.Max(0, selected - 1);
            else if (e.KeyCode == Keys.Right) target = Math.Min(items.Count - 1, selected + 1);
            else if (e.KeyCode == Keys.Home) target = 0;
            else if (e.KeyCode == Keys.End) target = items.Count - 1;
            if (target != selected)
            {
                SetSelected(target, true);
                var handler = ItemFocused;
                if (handler != null) handler(target);
                e.Handled = true;
            }
            base.OnKeyDown(e);
        }

        protected override void OnGotFocus(EventArgs e)
        {
            Invalidate();
            var handler = ItemFocused;
            if (handler != null) handler(selected);
            base.OnGotFocus(e);
        }

        protected override void OnLostFocus(EventArgs e)
        {
            Invalidate();
            var handler = ItemFocused;
            if (handler != null) handler(-1);
            base.OnLostFocus(e);
        }

        protected override void OnPaint(PaintEventArgs e)
        {
            var g = e.Graphics;
            using (var brush = new SolidBrush(BackColor)) g.FillRectangle(brush, ClientRectangle);
            g.SmoothingMode = SmoothingMode.AntiAlias;
            var selectionBounds = CurrentSelectionBounds();
            if (!selectionBounds.IsEmpty) Prism.PaintSelectedPill(g, selectionBounds, Focused);
            for (int i = 0; i < items.Count && i < bounds.Count; i++)
            {
                var r = bounds[i];
                bool isSelected = i == selected, isHot = i == hot;
                if (!isSelected && Style != PrismTabStyle.Destination)
                {
                    using (var path = Ui.Rounded(r, Math.Max(4, r.Height / 4)))
                    {
                        Ui.FillPath(g, path, isHot ? Ui.Blend(Prism.Panel, Ui.Spectral, .06) : Prism.Panel);
                        Ui.StrokePath(g, path, Prism.Edge, 1);
                    }
                }
                else if (!isSelected && isHot)
                {
                    // Destination tabs are transparent over the shell header.
                    // Color.Transparent has white RGB channels; blending it as
                    // an opaque color produced a white plate under the caption.
                    // Never paint hover over the selected amethyst pill either.
                    Color surface = BackColor.A == 255 ? BackColor :
                        Parent != null && Parent.BackColor.A == 255 ? Parent.BackColor : Ui.Void;
                    using (var path = Ui.Rounded(r, Math.Max(4, r.Height / 4)))
                        Ui.FillPath(g, path, Prism.HighContrast ? SystemColors.Control : Ui.Blend(surface, Ui.Spectral, .09));
                }
                Color fore = Prism.HighContrast ? (isSelected ? SystemColors.HighlightText : SystemColors.ControlText) :
                    isSelected ? Color.White : isHot ? Prism.Text : Ui.Blend(Ui.Muted, Prism.Text, .25);
                var item = items[i];
                int x = r.X + (Style == PrismTabStyle.Chips ? Ui.S(14) : Ui.S(22));
                int contentWidth = denseIcons ? Ui.S(18) :
                    ItemWidth(item) - (Style == PrismTabStyle.Chips ? Ui.S(28) : Ui.S(44));
                x = r.X + Math.Max(Ui.S(6), (r.Width - contentWidth) / 2);
                if (item.Icon != FluxIcon.None)
                {
                    int icon = Ui.S(18);
                    FluxIcons.Draw(g, item.Icon, new Rectangle(x, r.Y + (r.Height - icon) / 2, icon, icon), fore, Math.Max(1.5f, Ui.S(1.5f)));
                    x += icon + Ui.S(8);
                }
                if (RegionIcons)
                {
                    RegionSymbol(g, item.Text, r, fore);
                    TextRenderer.DrawText(g, item.Text, ItemFont(isSelected), new Rectangle(r.X, r.Y + Ui.S(23), r.Width, r.Height - Ui.S(23)), fore, TextFormatFlags.HorizontalCenter | TextFormatFlags.VerticalCenter | TextFormatFlags.NoPrefix);
                }
                else if (!denseIcons)
                TextRenderer.DrawText(g, item.Text, ItemFont(isSelected), new Rectangle(x, r.Y, Math.Max(1, r.Right - x - Ui.S(4)), r.Height), fore,
                        TextFormatFlags.VerticalCenter | TextFormatFlags.Left | TextFormatFlags.NoPrefix | TextFormatFlags.EndEllipsis);
                if (Focused && isSelected) Prism.FocusRing(g, Rectangle.Inflate(r, -Ui.S(3), -Ui.S(3)));
            }
        }

        protected override AccessibleObject CreateAccessibilityInstance() { return new TabsAccessible(this); }

        private sealed class TabsAccessible : ControlAccessibleObject
        {
            private readonly PrismTabs owner;
            public TabsAccessible(PrismTabs owner) : base(owner) { this.owner = owner; }
            public override AccessibleRole Role { get { return AccessibleRole.PageTabList; } }
            public override int GetChildCount() { return owner.items.Count; }
            public override AccessibleObject GetChild(int index) { return new TabAccessible(owner, index); }
        }

        private sealed class TabAccessible : AccessibleObject
        {
            private readonly PrismTabs owner;
            private readonly int index;
            public TabAccessible(PrismTabs owner, int index) { this.owner = owner; this.index = index; }
            public override string Name { get { return owner.TextAt(index); } }
            public override string Description { get { return owner.items[index].Description; } }
            public override AccessibleRole Role { get { return AccessibleRole.PageTab; } }
            public override AccessibleObject Parent { get { return owner.AccessibilityObject; } }
            public override AccessibleStates State
            {
                get
                {
                    var state = AccessibleStates.Selectable | AccessibleStates.Focusable;
                    if (index == owner.selected) state |= AccessibleStates.Selected;
                    return state;
                }
            }
            public override string DefaultAction { get { return "Switch"; } }
            public override void DoDefaultAction() { owner.SetSelected(index, true); }
            public override Rectangle Bounds
            {
                get { return index < owner.bounds.Count ? owner.RectangleToScreen(owner.bounds[index]) : Rectangle.Empty; }
            }
        }
    }

    // ---------------- status ----------------

    internal enum PrismTone { Idle, Live, Busy, Warning, Fault }

    internal sealed class StatusChip : Control
    {
        private PrismTone tone;
        private double progress = -1;
        private double spinnerAngle;
        private double resonanceActivity;
        private readonly MotionChannel resonanceChannel;
        private System.Windows.Forms.Timer spinnerClock;
        public bool Framed = true;

        public StatusChip()
        {
            SetStyle(ControlStyles.UserPaint | ControlStyles.AllPaintingInWmPaint |
                ControlStyles.OptimizedDoubleBuffer | ControlStyles.ResizeRedraw, true);
            BackColor = Ui.Void;
            Font = Ui.BodyStrong;
            resonanceChannel = new MotionChannel(this);
            AccessibleRole = AccessibleRole.StaticText;
        }

        public PrismTone Tone
        {
            get { return tone; }
            set { if (tone != value) { tone = value; SyncSpinner(); Invalidate(); } }
        }

        // 0..1 known fraction shown as a thin track along the bottom edge; any
        // negative value hides it.
        public double Progress
        {
            get { return progress; }
            set
            {
                double next = double.IsNaN(value) || value < 0 ? -1 : Math.Min(1, value);
                if (progress == next) return;
                progress = next;
                Invalidate();
            }
        }

        // Optional state-driven resonance layer.  Zero is the default for every
        // status chip; only the Voice studio opts in.  Presence transitions
        // take three seconds, while stage-to-stage intensity changes stay quick.
        public double ResonanceActivity
        {
            get { return resonanceActivity; }
            set
            {
                double next = VocalResonance.ClampActivity(value);
                if (resonanceActivity == next) return;
                bool wasPresent = resonanceActivity > 0;
                resonanceActivity = next;
                int duration = next <= 0 || !wasPresent ? VocalResonance.FadeMilliseconds : Motion.SelectPulseMs;
                resonanceChannel.To(next, duration, true);
                SyncSpinner();
                Invalidate();
            }
        }

        public double ResonanceRenderedActivity { get { return resonanceChannel.Value; } }

        public void Set(string text, PrismTone value)
        {
            if (Text == text && tone == value) return;
            Text = text;
            tone = value;
            AccessibleName = text;
            if (tone == PrismTone.Live) Motion.RegisterAtmosphere(this);
            SyncSpinner();
            Invalidate();
        }

        // The decoration clock serves the busy spinner and any opted-in
        // resonance layer.  It runs only while the chip is visible and
        // continuous atmosphere motion is allowed; reduced/static motion draws
        // the same composition frozen.
        private void SyncSpinner()
        {
            bool run = (tone == PrismTone.Busy || resonanceActivity > 0 || resonanceChannel.Value > 0) &&
                Visible && Motion.AtmosphereEnabled && !IsDisposed;
            if (run && spinnerClock == null)
            {
                spinnerClock = new System.Windows.Forms.Timer { Interval = 40 };
                spinnerClock.Tick += (s, e) => {
                    if (!Motion.AtmosphereEnabled || !Visible)
                    {
                        spinnerClock.Enabled = false;
                        Invalidate();
                        return;
                    }
                    spinnerAngle = (spinnerAngle + 12) % 360;
                    Invalidate();
                };
            }
            if (spinnerClock != null) spinnerClock.Enabled = run;
        }

        protected override void OnVisibleChanged(EventArgs e) { SyncSpinner(); base.OnVisibleChanged(e); }

        protected override void Dispose(bool disposing)
        {
            if (disposing && spinnerClock != null) spinnerClock.Dispose();
            base.Dispose(disposing);
        }

        private void DrawBusyRing(Graphics g, Rectangle ring, Color color)
        {
            using (var track = new Pen(Ui.WithAlpha(color, 64), Math.Max(1.4f, Ui.S(1.4f))))
                g.DrawEllipse(track, ring);
            using (var arc = new Pen(color, Math.Max(1.8f, Ui.S(1.8f))))
                g.DrawArc(arc, ring, (float)spinnerAngle, 110f);
        }

        private void DrawProgressTrack(Graphics g, Color color)
        {
            var track = new Rectangle(Ui.S(10), Height - Ui.S(5), Math.Max(1, Width - Ui.S(20)), Math.Max(1, Ui.S(2)));
            using (var brush = new SolidBrush(Ui.WithAlpha(color, 56)))
                g.FillRectangle(brush, track);
            using (var brush = new SolidBrush(color))
                g.FillRectangle(brush, new Rectangle(track.X, track.Y, (int)Math.Round(track.Width * progress), track.Height));
        }

        public static Color ToneColor(PrismTone tone)
        {
            switch (tone)
            {
                case PrismTone.Live: return Ui.Cyan;
                case PrismTone.Busy: return Ui.Warning;
                case PrismTone.Warning: return Ui.Warning;
                case PrismTone.Fault: return Ui.Error;
                default: return Ui.Muted;
            }
        }

        public int PreferredWidthFor(string text)
        {
            return TextRenderer.MeasureText(text ?? "", Font).Width + Ui.S(Framed ? 40 : 34);
        }

        protected override void OnTextChanged(EventArgs e) { Invalidate(); base.OnTextChanged(e); }

        protected override void OnPaint(PaintEventArgs e)
        {
            SyncSpinner();
            double resonance = resonanceChannel.Value;
            var g = e.Graphics;
            if (!(Parent is PrismPanel) || !PrismPanel.PaintAncestorBackdrop(g, this))
                using (var brush = new SolidBrush(BackColor)) g.FillRectangle(brush, ClientRectangle);
            g.SmoothingMode = SmoothingMode.AntiAlias;
            Color color = ToneColor(tone);
            var frame = new Rectangle(0, 0, Width - 1, Height - 1);
            if (Framed)
                using (var path = Ui.Rounded(frame, Math.Max(4, Height / 3)))
                {
                    Ui.FillPath(g, path, Ui.Blend(Ui.Ink, color, tone == PrismTone.Idle ? .04 : .09));
                    if (resonance > .001)
                        VocalResonance.PaintChip(g, frame, resonance, VocalResonance.Phase(), color);
                    Ui.StrokePath(g, path, Ui.Blend(Prism.Edge, color, tone == PrismTone.Idle ? .1 : .35), 1);
                }
            else if (resonance > .001)
                VocalResonance.PaintChip(g, frame, resonance, VocalResonance.Phase(), color);
            int dot = Ui.S(9);
            int dx = Framed ? Ui.S(12) : Ui.S(2);
            var dotRect = new Rectangle(dx, (Height - dot) / 2, dot, dot);
            // Shape encodes state for color-independent reading: filled dot =
            // live, ring = idle, diamond = warning/busy, square = fault.
            using (var brush = new SolidBrush(color))
            using (var pen = new Pen(color, Math.Max(1.4f, Ui.S(1.4f))))
            {
                if (tone == PrismTone.Live)
                {
                    int glowAlpha = Motion.AtmosphereEnabled ? 44 + (int)(24 * Motion.Breath()) : 52;
                    using (var glow = new SolidBrush(Ui.WithAlpha(color, glowAlpha)))
                        g.FillEllipse(glow, Rectangle.Inflate(dotRect, Ui.S(3), Ui.S(3)));
                    g.FillEllipse(brush, dotRect);
                }
                else if (tone == PrismTone.Idle) g.DrawEllipse(pen, dotRect);
                else if (tone == PrismTone.Fault) g.FillRectangle(brush, Rectangle.Inflate(dotRect, -1, -1));
                else if (tone == PrismTone.Busy) DrawBusyRing(g, Rectangle.Inflate(dotRect, -1, -1), color);
                else
                    g.FillPolygon(brush, new[] {
                        new Point(dotRect.X + dot / 2, dotRect.Y), new Point(dotRect.Right, dotRect.Y + dot / 2),
                        new Point(dotRect.X + dot / 2, dotRect.Bottom), new Point(dotRect.X, dotRect.Y + dot / 2) });
            }
            if (progress >= 0) DrawProgressTrack(g, color);
            int textX = dotRect.Right + Ui.S(9);
            TextRenderer.DrawText(g, Text, Font, new Rectangle(textX, 0, Math.Max(1, Width - textX - Ui.S(8)), Height),
                tone == PrismTone.Idle ? Prism.Quiet : Prism.Text,
                TextFormatFlags.VerticalCenter | TextFormatFlags.Left | TextFormatFlags.NoPrefix | TextFormatFlags.EndEllipsis);
        }
    }

    // ---------------- FLUX//TRIAD pillar module ----------------

    internal enum LookPillarKind { FaceSource, Refinement, Makeup, Hybratrix }

    // A Your-look pillar: a purpose-built module with a large instrumental
    // motif, prominent state typography, an optional real quick toggle and a
    // distinct disclosure target.  The module surface and the toggle remain
    // separate tab stops so opening an editor and changing enablement never
    // share one keystroke or one accidental click target.
    internal sealed class LookPillar : Control
    {
        private static readonly Color MakeupRose = Color.FromArgb(202, 116, 164);

        public FluxIcon Icon;
        public string Title = "";
        public string Value = "";
        public string Detail = "";
        public Color ValueColor = Ui.Muted;
        public Color DetailColor = Ui.Faint;
        public bool Emphasized;
        public string FacePath;
        public Portal Owner;
        public readonly FluxToggle Toggle;
        private readonly LookPillarKind kind;
        private readonly MotionChannels motion;
        private bool selected;
        public event EventHandler Activated;

        public LookPillar(bool withToggle, LookPillarKind pillarKind)
        {
            kind = pillarKind;
            SetStyle(ControlStyles.UserPaint | ControlStyles.AllPaintingInWmPaint |
                ControlStyles.OptimizedDoubleBuffer | ControlStyles.ResizeRedraw | ControlStyles.Selectable, true);
            TabStop = true;
            BackColor = Prism.Panel;
            Cursor = Cursors.Hand;
            AccessibleRole = AccessibleRole.PushButton;
            motion = new MotionChannels(this);
            if (withToggle)
            {
                Toggle = new FluxToggle { BackColor = ToggleWellColor() };
                Toggle.Size = new Size(Ui.S(40), Ui.S(22));
                Controls.Add(Toggle);
            }
        }

        public bool Selected
        {
            get { return selected; }
            set
            {
                if (selected == value) return;
                selected = value;
                motion.Select.To(value ? 1 : 0, Motion.ToggleMs, true);
                UpdateAccessibleText();
                Invalidate();
            }
        }

        public void SetContent(string title, string value, Color valueColor)
        {
            SetContent(title, value, "", valueColor, Ui.Faint, false);
        }

        public void SetContent(string title, string value, string detail, Color valueColor, Color detailColor, bool emphasized)
        {
            Title = title ?? "";
            Value = value ?? "";
            Detail = detail ?? "";
            ValueColor = valueColor;
            DetailColor = detailColor;
            Emphasized = emphasized;
            UpdateAccessibleText();
            string tip = Title;
            if (Value.Length != 0) tip += "\n" + Value;
            if (Detail.Length != 0) tip += "\n" + Detail;
            OverflowTip.Set(this, tip);
            Invalidate();
        }

        private void UpdateAccessibleText()
        {
            string state = Toggle != null ? (Toggle.Checked ? ", on" : ", off") : "";
            AccessibleName = Title + (Value.Length == 0 ? "" : ", " + Value) +
                (Detail.Length == 0 ? "" : ", " + Detail) + state + (Selected ? ", selected" : "");
            AccessibleDescription = "Activate to open the " + Title + " editor." +
                (Toggle != null ? " The separate quick switch changes enablement without opening the editor." : "");
        }

        private bool CompactMetrics { get { return Height < Ui.S(76); } }
        private bool SpaciousMetrics { get { return Height >= Ui.S(124); } }

        private static Color ToggleWellColor()
        {
            return Ui.Blend(Prism.Panel, Ui.Ink, .30);
        }

        private Rectangle ArtBounds()
        {
            int padX = CompactMetrics ? Ui.S(10) : Ui.S(12);
            int target = CompactMetrics ? Ui.S(42) : SpaciousMetrics ? Ui.S(70) : Ui.S(58);
            int slack = CompactMetrics ? Ui.S(14) : Ui.S(24);
            int size = Math.Min(target, Math.Max(Ui.S(28), Height - slack));
            size = Math.Min(size, Math.Max(Ui.S(24), Width - Ui.S(120)));
            return new Rectangle(padX, Math.Max(Ui.S(5), (Height - size) / 2), size, size);
        }

        private Rectangle ChevronBounds()
        {
            int size = CompactMetrics ? Ui.S(24) : Ui.S(28);
            int x = Width - Ui.S(10) - size;
            int y = CompactMetrics ? (Height - size) / 2 : Ui.S(10);
            return new Rectangle(x, y, size, size);
        }

        private Rectangle TogglePlateBounds()
        {
            if (Toggle == null) return Rectangle.Empty;
            int plateW = CompactMetrics ? Ui.S(46) : Ui.S(62), plateH = CompactMetrics ? Ui.S(28) : Ui.S(34);
            if (CompactMetrics)
            {
                var chevron = ChevronBounds();
                return new Rectangle(chevron.X - Ui.S(6) - plateW,
                    Math.Max(Ui.S(3), (Height - plateH) / 2), plateW, plateH);
            }
            return new Rectangle(Width - Ui.S(12) - plateW,
                Math.Max(Ui.S(4), Height - Ui.S(10) - plateH), plateW, plateH);
        }

        internal void PaintChildBackdrop(Graphics g, Control child)
        {
            if (Prism.HighContrast)
            {
                using (var brush = new SolidBrush(Enabled ? SystemColors.Control : SystemColors.ControlLight))
                    g.FillRectangle(brush, child.ClientRectangle);
                return;
            }
            var state = g.Save();
            g.SetClip(new Rectangle(0, 0, child.Width, child.Height));
            g.TranslateTransform(-child.Left, -child.Top);
            if (CompactMetrics) PaintCompactCardSurface(g, new Rectangle(0, 0, Width - 1, Height - 1), false);
            else PaintToggleWell(g, AccentColor(), motion.HoverValue);
            g.Restore(state);
        }

        protected override void OnLayout(LayoutEventArgs e)
        {
            base.OnLayout(e);
            if (Toggle != null)
            {
                var plate = TogglePlateBounds();
                Toggle.BackColor = CompactMetrics ? Ui.Blend(Ui.Carbon, Ui.Ink, .16) : ToggleWellColor();
                Toggle.SetBounds(plate.X + (plate.Width - Toggle.Width) / 2,
                    plate.Y + (plate.Height - Toggle.Height) / 2, Toggle.Width, Toggle.Height);
            }
        }

        protected override void OnEnabledChanged(EventArgs e)
        {
            Invalidate();
            base.OnEnabledChanged(e);
        }

        protected override void OnMouseEnter(EventArgs e) { motion.Hover.To(1, Motion.HoverMs); Invalidate(); base.OnMouseEnter(e); }
        protected override void OnMouseLeave(EventArgs e) { motion.Hover.To(0, Motion.HoverMs); motion.Press.To(0, Motion.PressMs); Invalidate(); base.OnMouseLeave(e); }
        protected override void OnMouseDown(MouseEventArgs e) { if (e.Button == MouseButtons.Left && Enabled) motion.Press.To(1, Motion.PressMs); base.OnMouseDown(e); }
        protected override void OnGotFocus(EventArgs e) { Invalidate(); base.OnGotFocus(e); }
        protected override void OnLostFocus(EventArgs e) { Invalidate(); base.OnLostFocus(e); }

        public void PerformActivate() { Fire(); }

        private void Fire()
        {
            if (!Enabled) return;
            var handler = Activated;
            if (handler != null) handler(this, EventArgs.Empty);
        }

        protected override void OnMouseUp(MouseEventArgs e)
        {
            motion.Press.To(0, Motion.PressMs);
            bool toggleZone = Toggle != null && TogglePlateBounds().Contains(e.Location);
            if (e.Button == MouseButtons.Left && ClientRectangle.Contains(e.Location) && !toggleZone) Fire();
            base.OnMouseUp(e);
        }

        protected override void OnKeyDown(KeyEventArgs e)
        {
            if (e.KeyCode == Keys.Enter || e.KeyCode == Keys.Space) { Fire(); e.Handled = true; e.SuppressKeyPress = true; }
            base.OnKeyDown(e);
        }

        private bool ActiveEmphasis()
        {
            return Emphasized || Toggle != null && Toggle.Checked;
        }

        private Color AccentColor()
        {
            bool active = ActiveEmphasis();
            switch (kind)
            {
                case LookPillarKind.FaceSource:
                    return Ui.Gold;
                case LookPillarKind.Refinement:
                    return active ? Ui.Cyan : Ui.Blend(Ui.CyanDim, Ui.Muted, .34);
                case LookPillarKind.Makeup:
                    return active ? MakeupRose : Ui.Blend(MakeupRose, Ui.Faint, .38);
                case LookPillarKind.Hybratrix:
                    return active ? Ui.Spectral : Ui.Blend(Ui.Spectral, Ui.Faint, .38);
                default:
                    return Ui.Gold;
            }
        }

        protected override void OnPaint(PaintEventArgs e)
        {
            var g = e.Graphics;
            // Same rule as FluxButton: on a material panel the client's corners
            // must show the real surface, not a flat square of BackColor.
            if (!PrismPanel.PaintAncestorBackdrop(g, this))
                using (var brush = new SolidBrush(BackColor)) g.FillRectangle(brush, ClientRectangle);
            if (Width < 8 || Height < 8) return;
            g.SmoothingMode = SmoothingMode.AntiAlias;
            if (CompactMetrics)
            {
                PaintCompactRow(g);
                return;
            }
            g.PixelOffsetMode = PixelOffsetMode.HighQuality;

            double hoverAmount = motion.HoverValue;
            double pressAmount = motion.PressValue;
            double selectAmount = motion.SelectValue;
            bool active = ActiveEmphasis();
            Color accent = AccentColor();
            if (!Enabled) accent = Ui.Faint;
            var frame = new Rectangle(0, 0, Width - 1, Height - 1);

            using (var path = Materials.MachinedEdge(frame, Ui.S(9)))
            {
                if (Prism.HighContrast)
                {
                    Ui.FillPath(g, path, Enabled ? SystemColors.Control : SystemColors.ControlLight);
                }
                else
                {
                    var state = g.Save();
                    g.SetClip(path);
                    Materials.PaintSatinButton(g, frame, false);
                    int lift = (int)(12 + 12 * hoverAmount + (active ? 5 : 0));
                    int depth = (int)(20 + 12 * pressAmount - 5 * hoverAmount);
                    using (var brush = new LinearGradientBrush(frame,
                        Color.FromArgb(Math.Max(0, lift), Ui.Spectral), Color.FromArgb(Math.Max(0, depth), Ui.Ink), 62f))
                        g.FillRectangle(brush, frame);
                    int glow = active ? 10 : 5;
                    glow += (int)(10 * hoverAmount + 6 * selectAmount);
                    if (glow > 0 && Enabled)
                        Materials.PaintGlow(g, frame, accent, glow, .16, .10, .52, .62);
                    g.Restore(state);
                }
                Color edge = Prism.HighContrast ? SystemColors.ControlText :
                    !Enabled ? Ui.Blend(Prism.Edge, Ui.Ink, .22) :
                    Ui.Blend(Prism.Edge, accent, .16 + .24 * hoverAmount + (active ? .16 : 0) + .18 * selectAmount);
                Ui.StrokePath(g, path, edge, active || selectAmount > .2 ? 1.25f : 1f);

                if (!Prism.HighContrast)
                {
                    // Precision crown illumination: a short center-weighted hairline,
                    // not a decorative neon frame.
                    int inset = Math.Max(Ui.S(28), Width / 5);
                    int alpha = Enabled ? (int)(42 + 62 * hoverAmount + (active ? 34 : 0) + 28 * selectAmount) : 24;
                    var crown = new Rectangle(frame.X + inset, frame.Y, Math.Max(2, frame.Width - inset * 2), 1);
                    using (var brush = new LinearGradientBrush(new Rectangle(crown.X, crown.Y, crown.Width, 2),
                        Color.FromArgb(0, accent), Color.FromArgb(0, accent), 0f))
                    {
                        brush.InterpolationColors = new ColorBlend(3) {
                            Colors = new[] { Color.FromArgb(0, accent), Color.FromArgb(alpha, accent), Color.FromArgb(0, accent) },
                            Positions = new[] { 0f, .5f, 1f } };
                        g.FillRectangle(brush, crown);
                    }

                    // A narrow material inlay is the selected/enabled spatial cue.
                    var inlay = new Rectangle(frame.X + Ui.S(5), frame.Y + Ui.S(10),
                        Math.Max(2, Ui.S(2)), Math.Max(1, frame.Height - Ui.S(20)));
                    using (var brush = new LinearGradientBrush(inlay,
                        Color.FromArgb((int)(28 + 42 * selectAmount), accent),
                        Color.FromArgb((int)((active ? 104 : 54) + 52 * hoverAmount), accent), 90f))
                    using (var strip = Ui.Rounded(inlay, 2))
                        g.FillPath(brush, strip);
                }
            }

            var art = ArtBounds();
            PaintArtWell(g, art, accent, active, hoverAmount);
            var artState = g.Save();
            g.SetClip(Rectangle.Inflate(art, -2, -2));
            switch (kind)
            {
                case LookPillarKind.FaceSource: PaintFaceMotif(g, art, accent, active); break;
                case LookPillarKind.Refinement: PaintRefinementMotif(g, art, accent, active); break;
                case LookPillarKind.Makeup: PaintMakeupMotif(g, art, accent, active); break;
                case LookPillarKind.Hybratrix: PaintHybratrixMotif(g, art, accent, active); break;
            }
            g.Restore(artState);

            PaintToggleWell(g, accent, hoverAmount);
            PaintDisclosure(g, accent, hoverAmount);
            PaintText(g);

            if (Focused) Prism.FocusRing(g, Rectangle.Inflate(frame, -Ui.S(3), -Ui.S(3)));
        }

        private void PaintCompactCardSurface(Graphics g, Rectangle frame, bool drawEdgeAndSpine)
        {
            double hoverAmount = motion.HoverValue;
            double pressAmount = motion.PressValue;
            double selectAmount = motion.SelectValue;
            bool active = ActiveEmphasis();
            Color accent = Enabled ? AccentColor() : Ui.Faint;
            using (var path = Materials.MachinedEdge(frame, Ui.S(9)))
            {
                var materialState = g.Save();
                g.SetClip(path);
                Materials.PaintSatinButton(g, frame, false);
                using (var brush = new LinearGradientBrush(frame,
                    Color.FromArgb((int)(14 + 18 * hoverAmount + (active ? 4 : 0)), Ui.Spectral),
                    Color.FromArgb((int)(18 + 18 * pressAmount), Ui.Ink), 78f))
                    g.FillRectangle(brush, frame);
                int glowAlpha = (int)((active ? 11 : 4) + 12 * hoverAmount + 8 * selectAmount);
                if (glowAlpha > 0 && Enabled)
                    Materials.PaintGlow(g, frame, accent, glowAlpha, .16, .22, .48, .72);
                g.Restore(materialState);
                if (!drawEdgeAndSpine) return;
                Color edge = !Enabled ? Ui.StructureSoft :
                    Ui.Blend(Prism.Edge, accent, .14 + .22 * hoverAmount + .28 * selectAmount + (active ? .10 : 0));
                Ui.StrokePath(g, path, edge, active || selectAmount > .2 ? 1.15f : 1f);

                // Quiet left accent inlay gives the column depth without noisy frames.
                int spineAlpha = !Enabled ? 18 : (int)((active ? 92 : 30) + 32 * hoverAmount + 32 * selectAmount);
                if (active || hoverAmount > .15 || selectAmount > .15)
                {
                    var spine = new Rectangle(frame.X + Ui.S(2), frame.Y + Ui.S(10),
                        Math.Max(2, Ui.S(2)), Math.Max(1, frame.Height - Ui.S(20)));
                    using (var spineBrush = new LinearGradientBrush(spine,
                        Color.FromArgb(Math.Max(0, spineAlpha - 30), accent),
                        Color.FromArgb(spineAlpha, accent), 90f))
                    using (var spinePath = Ui.Rounded(spine, 2))
                        g.FillPath(spineBrush, spinePath);
                }
            }
        }

        // PRISMATIX IX compact inspector row: one recognizable icon or the real
        // face thumbnail, label plus truthful state, independent switch and a
        // navigation chevron.  The large instrumental motifs remain available
        // only to legacy spacious layouts; the production Studio rows use this
        // quiet, scan-readable form.
        private void PaintCompactRow(Graphics g)
        {
            double hoverAmount = motion.HoverValue;
            double selectAmount = motion.SelectValue;
            bool active = ActiveEmphasis();
            Color accent = AccentColor();
            if (!Enabled) accent = Ui.Faint;
            var frame = new Rectangle(0, 0, Width - 1, Height - 1);
            if (Prism.HighContrast)
            {
                using (var path = Materials.MachinedEdge(frame, Ui.S(9)))
                {
                    Ui.FillPath(g, path, Enabled ? SystemColors.Control : SystemColors.ControlLight);
                    Ui.StrokePath(g, path, SystemColors.ControlText, 1f);
                }
            }
            else PaintCompactCardSurface(g, frame, true);

            int iconBox = Math.Min(Ui.S(38), Math.Max(Ui.S(30), Height - Ui.S(16)));
            var art = new Rectangle(Ui.S(11), (Height - iconBox) / 2, iconBox, iconBox);
            bool drewPortrait = false;
            if (kind == LookPillarKind.FaceSource && Owner != null && !string.IsNullOrEmpty(FacePath))
            {
                Image image = Owner.PortraitThumb(FacePath, art.Size);
                if (image != null)
                {
                    using (var clip = Ui.Rounded(art, Ui.S(8)))
                    {
                        var state = g.Save();
                        g.SetClip(clip);
                        g.InterpolationMode = InterpolationMode.HighQualityBicubic;
                        g.DrawImage(image, art);
                        g.Restore(state);
                        Ui.StrokePath(g, clip, Ui.Blend(Prism.Edge, Ui.GoldDim, .38 + .20 * hoverAmount), 1.1f);
                    }
                    drewPortrait = true;
                }
            }
            if (!drewPortrait)
            {
                // Soft inset icon seat: crisp silhouette without heavy nested borders.
                using (var wellPath = Ui.Rounded(art, Ui.S(8)))
                {
                    Color wellFill = Ui.Blend(Ui.Carbon, accent, active ? .12 : .04 + .03 * hoverAmount);
                    using (var wellBrush = new LinearGradientBrush(art,
                        Ui.Blend(wellFill, Ui.Spectral, .045), Ui.Blend(wellFill, Ui.Ink, .14), 70f))
                        g.FillPath(wellBrush, wellPath);
                    Ui.StrokePath(g, wellPath, Ui.Blend(Prism.Edge, accent, active ? .32 : .14 + .12 * hoverAmount), 1f);
                }
                int glyph = Math.Max(Ui.S(19), iconBox - Ui.S(14));
                Color glyphColor = Enabled ? Ui.Blend(Ui.Muted, accent, active ? .72 : .42 + .18 * hoverAmount) : Ui.Faint;
                FluxIcons.Draw(g, Icon, new Rectangle(art.X + (art.Width - glyph) / 2, art.Y + (art.Height - glyph) / 2, glyph, glyph),
                    glyphColor, Math.Max(1.45f, Ui.S(1.45f)));
            }

            // Compact rows seat the FluxToggle directly on the card surface
            // without a redundant concentric dark pill ring around it.
            var chevron = ChevronBounds();
            bool hot = hoverAmount > .25 || Focused;
            if (hot)
                using (var halo = Ui.Rounded(chevron, chevron.Width / 2))
                {
                    Ui.FillPath(g, halo, Ui.Blend(Ui.Carbon, accent, .14));
                    Ui.StrokePath(g, halo, Ui.Blend(Prism.Edge, accent, .36), 1f);
                }
            int chevronGlyph = Ui.S(13);
            FluxIcons.Draw(g, FluxIcon.ChevronRight,
                new Rectangle(chevron.X + (chevron.Width - chevronGlyph) / 2,
                    chevron.Y + (chevron.Height - chevronGlyph) / 2, chevronGlyph, chevronGlyph),
                hot ? Ui.GoldDim : Ui.Blend(Ui.Muted, Ui.Spectral, .18), Math.Max(1.55f, Ui.S(1.55f)));

            int x = art.Right + Ui.S(12);
            int right = Toggle != null ? TogglePlateBounds().X - Ui.S(6) : chevron.X - Ui.S(6);
            int textW = Math.Max(8, right - x);
            if (kind == LookPillarKind.FaceSource)
            {
                string face = Value.Length == 0 ? Title : Value;
                if (Detail.Length == 0)
                {
                    TextRenderer.DrawText(g, face, Ui.BodyStrong, new Rectangle(x, 0, textW, Height), Enabled ? Prism.Text : Ui.Faint,
                        TextFormatFlags.Left | TextFormatFlags.VerticalCenter | TextFormatFlags.NoPrefix | TextFormatFlags.EndEllipsis);
                }
                else
                {
                    int nameH = Ui.S(19), detailH = Ui.S(16);
                    int y = Math.Max(Ui.S(3), (Height - nameH - detailH) / 2);
                    TextRenderer.DrawText(g, face, Ui.BodyStrong, new Rectangle(x, y, textW, nameH), Enabled ? Prism.Text : Ui.Faint,
                        TextFormatFlags.Left | TextFormatFlags.VerticalCenter | TextFormatFlags.NoPrefix | TextFormatFlags.EndEllipsis);
                    TextRenderer.DrawText(g, Detail, Ui.Small, new Rectangle(x, y + nameH, textW, detailH), Enabled ? DetailColor : Ui.Faint,
                        TextFormatFlags.Left | TextFormatFlags.VerticalCenter | TextFormatFlags.NoPrefix | TextFormatFlags.EndEllipsis);
                }
            }
            else
            {
                int titleH = Ui.S(19), valueH = Ui.S(17);
                int total = titleH + valueH;
                int y = Math.Max(Ui.S(3), (Height - total) / 2);
                TextRenderer.DrawText(g, Title, Ui.BodyStrong, new Rectangle(x, y, textW, titleH), Enabled ? Prism.Text : Ui.Faint,
                    TextFormatFlags.Left | TextFormatFlags.VerticalCenter | TextFormatFlags.NoPrefix | TextFormatFlags.EndEllipsis);
                TextRenderer.DrawText(g, Value, Ui.Small, new Rectangle(x, y + titleH, textW, valueH), Enabled ? ValueColor : Ui.Faint,
                    TextFormatFlags.Left | TextFormatFlags.VerticalCenter | TextFormatFlags.NoPrefix | TextFormatFlags.EndEllipsis);
            }
            if (Focused) Prism.FocusRing(g, Rectangle.Inflate(frame, -Ui.S(2), -Ui.S(2)));
        }

        private void PaintToggleWell(Graphics g, Color accent, double hoverAmount)
        {
            if (Toggle == null) return;
            var plate = TogglePlateBounds();
            using (var path = Ui.Rounded(plate, plate.Height / 2))
            {
                // Compact rows keep the real switch visually primary.  The
                // plate is a close, low-contrast seat rather than a second
                // black pill nested around the control.
                Color fill = CompactMetrics ? Ui.Blend(Ui.Carbon, Ui.Ink, .16) : ToggleWellColor();
                Ui.FillPath(g, path, fill);
                Color edge = !Toggle.Enabled ? Ui.Blend(Prism.Edge, Ui.Ink, .18) :
                    Ui.Blend(Prism.Edge, accent, Toggle.Checked ? .42 : .14 + .14 * hoverAmount);
                Ui.StrokePath(g, path, edge, 1f);
            }
        }

        private void PaintDisclosure(Graphics g, Color accent, double hoverAmount)
        {
            var box = ChevronBounds();
            bool hot = hoverAmount > .25 || Focused;
            using (var path = Ui.Rounded(box, box.Width / 2))
            {
                Ui.FillPath(g, path, Ui.Blend(Prism.Panel, hot ? accent : Ui.Carbon, hot ? .12 : .38));
                Ui.StrokePath(g, path, Ui.Blend(Prism.Edge, accent, hot ? .48 : .16), 1f);
            }
            int icon = Math.Max(Ui.S(12), box.Width - Ui.S(12));
            FluxIcons.Draw(g, FluxIcon.ChevronRight,
                new Rectangle(box.X + (box.Width - icon) / 2, box.Y + (box.Height - icon) / 2, icon, icon),
                hot ? accent : Ui.Muted, Math.Max(1.5f, Ui.S(1.5f)));
        }

        private void PaintText(Graphics g)
        {
            var art = ArtBounds();
            int x = art.Right + (CompactMetrics ? Ui.S(10) : Ui.S(14));
            var chevron = ChevronBounds();
            int titleH = CompactMetrics ? Ui.S(21) : Ui.S(24);
            int valueH = CompactMetrics ? Ui.S(18) : Ui.S(21);
            int detailH = Ui.S(17);
            int gap1 = CompactMetrics ? Ui.S(1) : Ui.S(3);
            int gap2 = CompactMetrics ? 0 : SpaciousMetrics ? Ui.S(5) : Ui.S(3);
            bool detailVisible = !CompactMetrics && Detail.Length != 0;
            int contentH = titleH + valueH + gap1 + gap2 + (CompactMetrics ? 0 : detailH);
            int y = Math.Max(Ui.S(6), (Height - contentH) / 2);
            int mainRight = chevron.X - Ui.S(8);
            int mainWidth = Math.Max(8, mainRight - x);
            Color titleColor = Enabled ? Prism.Text : Ui.Faint;
            Color valueColor = Enabled ? ValueColor : Ui.Faint;
            TextRenderer.DrawText(g, Title, CompactMetrics ? Ui.Subhead : Prism.Title,
                new Rectangle(x, y, mainWidth, titleH), titleColor,
                TextFormatFlags.Left | TextFormatFlags.VerticalCenter | TextFormatFlags.NoPrefix | TextFormatFlags.EndEllipsis);
            y += titleH + gap1;
            TextRenderer.DrawText(g, Value, Ui.BodyStrong,
                new Rectangle(x, y, mainWidth, valueH), valueColor,
                TextFormatFlags.Left | TextFormatFlags.VerticalCenter | TextFormatFlags.NoPrefix | TextFormatFlags.EndEllipsis);
            if (!detailVisible) return;
            y += valueH + gap2;
            int detailRight = Width - Ui.S(13);
            if (Toggle != null)
            {
                var plate = TogglePlateBounds();
                detailRight = Math.Min(detailRight, plate.X - Ui.S(8));
            }
            TextRenderer.DrawText(g, Detail, Ui.Small,
                new Rectangle(x, y, Math.Max(8, detailRight - x), detailH), Enabled ? DetailColor : Ui.Faint,
                TextFormatFlags.Left | TextFormatFlags.VerticalCenter | TextFormatFlags.NoPrefix | TextFormatFlags.EndEllipsis);
        }

        private static PointF Pt(Rectangle bounds, float x, float y)
        {
            return new PointF(bounds.Left + bounds.Width * x, bounds.Top + bounds.Height * y);
        }

        private static PointF[] Pts(Rectangle bounds, params float[] coordinates)
        {
            var points = new PointF[coordinates.Length / 2];
            for (int i = 0; i < points.Length; i++)
                points[i] = Pt(bounds, coordinates[i * 2], coordinates[i * 2 + 1]);
            return points;
        }

        private void PaintArtWell(Graphics g, Rectangle art, Color accent, bool active, double hoverAmount)
        {
            using (var path = Ui.Rounded(art, Math.Max(Ui.S(8), art.Width / 5)))
            {
                if (Prism.HighContrast)
                {
                    Ui.FillPath(g, path, SystemColors.Control);
                    Ui.StrokePath(g, path, SystemColors.ControlText, 1f);
                    return;
                }
                using (var brush = new LinearGradientBrush(art,
                    Ui.Blend(Ui.Ink, Ui.Carbon, .42 + .10 * hoverAmount),
                    Ui.Blend(Ui.Obsidian, Ui.Ink, .46), 58f))
                    g.FillPath(brush, path);
                var state = g.Save();
                g.SetClip(path);
                Materials.PaintGlow(g, art, accent, active ? 13 : 7, .68, .24, .58, .56);
                g.Restore(state);
                Ui.StrokePath(g, path, Ui.Blend(Prism.Edge, accent, active ? .44 : .22 + .18 * hoverAmount), 1.05f);
            }
        }

        private static void PaintFaceMotif(Graphics g, Rectangle art, Color accent, bool active)
        {
            // Holographic portrait scan: the cranial oval is reconstructed from
            // horizontal depth slices rather than drawn as a literal face, with
            // offset projection echoes around the boundary.  Abstract scan
            // geometry keeps the motif instrumental instead of a stock glyph.
            float line = Math.Max(1.1f, Ui.S(1.25f));
            int mainAlpha = active ? 164 : 116;
            var oval = new RectangleF(
                art.Left + art.Width * .28f, art.Top + art.Height * .09f,
                art.Width * .44f, art.Height * .76f);
            using (var main = new Pen(Color.FromArgb(mainAlpha, accent), line) { StartCap = LineCap.Round, EndCap = LineCap.Round })
            using (var echo = new Pen(Color.FromArgb(active ? 52 : 34, accent), Math.Max(1f, line - .3f)) { StartCap = LineCap.Round, EndCap = LineCap.Round })
            {
                for (int layer = -1; layer <= 1; layer++)
                {
                    var pen = layer == 0 ? main : echo;
                    float offset = layer * art.Width * .028f;
                    g.DrawEllipse(pen, oval.X + offset, oval.Y, oval.Width, oval.Height);
                }
                var state = g.Save();
                using (var clip = new GraphicsPath())
                {
                    clip.AddEllipse(oval);
                    g.SetClip(clip, CombineMode.Intersect);
                    using (var axis = new Pen(Color.FromArgb(active ? 40 : 26, accent), Math.Max(1f, line - .4f)))
                        g.DrawLine(axis, oval.X + oval.Width / 2, oval.Y - 2,
                            oval.X + oval.Width / 2, oval.Bottom + 2);
                    const int slices = 7;
                    for (int i = 0; i < slices; i++)
                    {
                        float t = (i + 1f) / (slices + 1f);
                        float y = oval.Top + oval.Height * t;
                        float bend = oval.Height * .055f * (float)Math.Sin(t * Math.PI);
                        // The scan focus brightens toward the vertical middle of
                        // the face; peripheral slices recede like a fading pass.
                        double focus = Math.Sin(t * Math.PI);
                        int alpha = (int)((active ? 66 : 44) + (active ? 96 : 62) * focus);
                        using (var slice = new Pen(Color.FromArgb(alpha, accent), Math.Max(1f, line - .25f)) {
                            StartCap = LineCap.Round, EndCap = LineCap.Round })
                            g.DrawBezier(slice,
                                art.Left - 2, y,
                                oval.X + oval.Width * .5f, y + bend * 2,
                                oval.X + oval.Width * .5f, y + bend * 2,
                                art.Right + 2, y);
                    }
                }
                g.Restore(state);
                // Scan registration ticks beneath the portrait: the measurement
                // baseline of the reference capture.
                using (var tick = new Pen(Color.FromArgb(active ? 88 : 52, accent), Math.Max(1f, line - .3f)) {
                    StartCap = LineCap.Round, EndCap = LineCap.Round })
                {
                    float baseY = art.Top + art.Height * .92f;
                    float cx = art.Left + art.Width * .5f;
                    g.DrawLine(tick, cx - art.Width * .13f, baseY, cx + art.Width * .13f, baseY);
                    g.DrawLine(tick, cx, baseY - art.Height * .045f, cx, baseY);
                }
            }
        }

        private static void PaintRefinementMotif(Graphics g, Rectangle art, Color accent, bool active)
        {
            float line = Math.Max(1f, Ui.S(1.1f));
            int alpha = active ? 138 : 82;
            var nodes = Pts(art,
                .50f, .12f,  .29f, .28f,  .71f, .28f,
                .37f, .45f,  .63f, .45f,  .50f, .56f,
                .31f, .68f,  .69f, .68f,  .50f, .86f);
            int[,] edges = {
                {0,1},{0,2},{1,3},{2,4},{3,5},{4,5},{3,6},{4,7},
                {1,6},{2,7},{6,8},{7,8},{6,7},{3,4},{5,8},{0,5} };
            using (var pen = new Pen(Color.FromArgb(alpha, accent), line) { StartCap = LineCap.Round, EndCap = LineCap.Round })
            {
                for (int i = 0; i < edges.GetLength(0); i++)
                {
                    PointF a = nodes[edges[i, 0]], b = nodes[edges[i, 1]];
                    g.DrawLine(pen, a, b);
                }
            }
            using (var brush = new SolidBrush(Color.FromArgb(active ? 172 : 96, accent)))
                foreach (PointF node in nodes)
                {
                    float size = Math.Max(2.2f, art.Width * .038f);
                    g.FillEllipse(brush, node.X - size / 2, node.Y - size / 2, size, size);
                }
            using (var reticle = new Pen(Color.FromArgb(active ? 84 : 42, accent), Math.Max(1f, line)))
            {
                float x1 = art.Left + art.Width * .17f, x2 = art.Left + art.Width * .83f;
                float y1 = art.Top + art.Height * .08f, y2 = art.Top + art.Height * .92f;
                float tick = art.Width * .10f;
                g.DrawLines(reticle, new[] { new PointF(x1, y1 + tick), new PointF(x1, y1), new PointF(x1 + tick, y1) });
                g.DrawLines(reticle, new[] { new PointF(x2 - tick, y1), new PointF(x2, y1), new PointF(x2, y1 + tick) });
                g.DrawLines(reticle, new[] { new PointF(x1, y2 - tick), new PointF(x1, y2), new PointF(x1 + tick, y2) });
                g.DrawLines(reticle, new[] { new PointF(x2 - tick, y2), new PointF(x2, y2), new PointF(x2, y2 - tick) });
            }
        }

        // HYBRATRIX: a static lens, a single beam split into a fan of light
        // rays.  Vector material only; it never animates.
        private static void PaintHybratrixMotif(Graphics g, Rectangle art, Color accent, bool active)
        {
            float stroke = Math.Max(1.5f, art.Width * .03f);
            using (var lens = new Pen(Color.FromArgb(active ? 92 : 44, accent), stroke))
            using (var ray = new Pen(Color.FromArgb(active ? 64 : 30, Ui.Spectral), stroke * .7f) { StartCap = LineCap.Round, EndCap = LineCap.Round })
            {
                g.DrawLine(lens, Pt(art, .30f, .18f), Pt(art, .30f, .82f));
                g.DrawLine(lens, Pt(art, .30f, .50f), Pt(art, .48f, .50f));
                for (int i = 0; i < 5; i++)
                {
                    float t = .30f + i * .10f;
                    g.DrawLine(ray, Pt(art, .52f, .50f), Pt(art, .82f, t + .02f));
                }
            }
        }

        private static void PaintMakeupMotif(Graphics g, Rectangle art, Color accent, bool active)
        {
            // Pigment gestures sit behind the lip contour: violet, rose and a
            // single champagne undertone.  They are static vector material, not
            // decorative animation.
            float swashWidth = Math.Max(2f, art.Width * .055f);
            using (var rose = new Pen(Color.FromArgb(active ? 58 : 34, accent), swashWidth) { StartCap = LineCap.Round, EndCap = LineCap.Round })
            using (var violet = new Pen(Color.FromArgb(active ? 48 : 28, Ui.Corruption), swashWidth * .82f) { StartCap = LineCap.Round, EndCap = LineCap.Round })
            using (var champagne = new Pen(Color.FromArgb(active ? 42 : 24, Ui.Gold), swashWidth * .62f) { StartCap = LineCap.Round, EndCap = LineCap.Round })
            {
                g.DrawBezier(rose, Pt(art, .20f, .34f), Pt(art, .38f, .18f), Pt(art, .58f, .22f), Pt(art, .80f, .12f));
                g.DrawBezier(violet, Pt(art, .18f, .46f), Pt(art, .39f, .30f), Pt(art, .58f, .35f), Pt(art, .82f, .25f));
                g.DrawBezier(champagne, Pt(art, .24f, .78f), Pt(art, .42f, .86f), Pt(art, .58f, .82f), Pt(art, .76f, .68f));
            }

            using (var lips = new GraphicsPath())
            {
                PointF left = Pt(art, .25f, .53f), right = Pt(art, .75f, .53f);
                lips.StartFigure();
                lips.AddBezier(left, Pt(art, .36f, .43f), Pt(art, .44f, .41f), Pt(art, .50f, .48f));
                lips.AddBezier(Pt(art, .50f, .48f), Pt(art, .56f, .41f), Pt(art, .64f, .43f), right);
                lips.AddBezier(right, Pt(art, .65f, .71f), Pt(art, .39f, .73f), left);
                lips.CloseFigure();
                using (var fill = new SolidBrush(Color.FromArgb(active ? 30 : 15, accent)))
                    g.FillPath(fill, lips);
                using (var pen = new Pen(Color.FromArgb(active ? 164 : 102, accent), Math.Max(1.2f, Ui.S(1.25f))) {
                    StartCap = LineCap.Round, EndCap = LineCap.Round, LineJoin = LineJoin.Round })
                    g.DrawPath(pen, lips);
                using (var pen = new Pen(Color.FromArgb(active ? 96 : 54, Ui.Gold), Math.Max(1f, Ui.S(1f))))
                    g.DrawBezier(pen, left, Pt(art, .40f, .57f), Pt(art, .60f, .57f), right);
            }
        }
    }

    // ---------------- director cue tile ----------------

    // FLUX//DIRECTOR cue tile.  This is deliberately a control rather than a
    // native button: the tile carries slot, identity, voice and fault state in
    // one glance while remaining keyboard-focusable and menu-accessible.
    internal sealed class CueTile : Control
    {
        public int Slot;
        public string Title = "";
        public string Detail = "";
        public string Shortcut = "";
        public bool Occupied, Active, Missing, VoiceManaged, Pending;
        public Func<Size, Image> ImageProvider;
        private bool hover, pressed;
        public event EventHandler Activated;
        public event EventHandler MenuRequested;

        public CueTile()
        {
            SetStyle(ControlStyles.UserPaint | ControlStyles.AllPaintingInWmPaint |
                ControlStyles.OptimizedDoubleBuffer | ControlStyles.ResizeRedraw | ControlStyles.Selectable, true);
            TabStop = true;
            BackColor = Prism.Panel;
            Cursor = Cursors.Hand;
            AccessibleRole = AccessibleRole.PushButton;
        }

        public void SetCue(int slot, string title, string detail, string shortcut,
            bool occupied, bool active, bool missing, bool voiceManaged, bool pending,
            Func<Size, Image> imageProvider)
        {
            ImageProvider = imageProvider;
            Slot = slot;
            Title = title ?? "";
            Detail = detail ?? "";
            Shortcut = shortcut ?? "";
            Occupied = occupied;
            Active = active;
            Missing = missing;
            VoiceManaged = voiceManaged;
            Pending = pending;
            AccessibleName = "Director cue " + slot + (Title.Length == 0 ? ", empty" : ", " + Title) +
                (Active ? ", active" : "") + (Missing ? ", missing files" : "") +
                (VoiceManaged ? ", voice managed" : "") + (Shortcut.Length == 0 ? "" : ", " + Shortcut);
            Invalidate();
        }

        private void Raise(EventHandler handler)
        {
            if (handler != null) handler(this, EventArgs.Empty);
        }

        protected override void OnMouseEnter(EventArgs e) { hover = true; Invalidate(); base.OnMouseEnter(e); }
        protected override void OnMouseLeave(EventArgs e) { hover = false; pressed = false; Invalidate(); base.OnMouseLeave(e); }
        protected override void OnMouseDown(MouseEventArgs e) { if (e.Button == MouseButtons.Left) pressed = true; Invalidate(); base.OnMouseDown(e); }
        protected override void OnGotFocus(EventArgs e) { Invalidate(); base.OnGotFocus(e); }
        protected override void OnLostFocus(EventArgs e) { Invalidate(); base.OnLostFocus(e); }

        protected override void OnMouseUp(MouseEventArgs e)
        {
            pressed = false;
            if (e.Button == MouseButtons.Right)
            {
                Focus();
                Raise(MenuRequested);
            }
            else if (e.Button == MouseButtons.Left && ClientRectangle.Contains(e.Location))
            {
                Focus();
                Raise(Activated);
            }
            Invalidate();
            base.OnMouseUp(e);
        }

        protected override bool IsInputKey(Keys keyData)
        {
            var key = keyData & Keys.KeyCode;
            return key == Keys.Apps || base.IsInputKey(keyData);
        }

        protected override void OnKeyDown(KeyEventArgs e)
        {
            if (e.KeyCode == Keys.Apps || e.KeyCode == Keys.F10 && e.Shift)
            {
                Raise(MenuRequested);
                e.Handled = true;
            }
            else if (e.KeyCode == Keys.Enter || e.KeyCode == Keys.Space)
            {
                Raise(Activated);
                e.Handled = true;
                e.SuppressKeyPress = true;
            }
            base.OnKeyDown(e);
        }

        protected override void OnPaint(PaintEventArgs e)
        {
            var g = e.Graphics;
            var material = Parent as PrismPanel;
            if (material != null) material.PaintBackdrop(g, this);
            else g.Clear(BackColor);
            if (Width < 4 || Height < 4) return;
            g.SmoothingMode = SmoothingMode.AntiAlias;
            var frame = new Rectangle(1, 1, Width - 3, Height - 3);
            bool highContrast = SystemInformation.HighContrast;
            Color fill = !Occupied ? Ui.Blend(Prism.Panel, Ui.Ink, .16) :
                Active ? Ui.Blend(Prism.PanelRaised, Ui.Gold, .12) :
                Missing ? Ui.Blend(Prism.PanelRaised, Ui.Warning, .09) : Prism.PanelRaised;
            Color edge = highContrast ? SystemColors.ControlText :
                Active ? Ui.GoldDim : Missing ? Ui.Warning :
                hover || Focused ? Ui.Blend(Prism.Edge, Ui.Gold, .48) :
                Occupied ? Ui.Blend(Prism.Edge, Ui.Gold, .10) : Ui.Blend(Prism.Edge, Prism.Panel, .35);
            if (pressed) fill = Ui.Blend(fill, Ui.Ink, .18);
            using (var path = Ui.Rounded(frame, Ui.S(8)))
            {
                Ui.FillPath(g, path, fill);
                Image image = null;
                if (Occupied && !highContrast && ImageProvider != null)
                {
                    int side = Math.Max(16, Height * 2);
                    image = ImageProvider(new Size(side, side));
                }
                if (image != null)
                {
                    var state = g.Save();
                    g.SetClip(path, CombineMode.Intersect);
                    // Limit the portrait crop even on ultrawide decks. Feather the
                    // sides into the card so wide slots keep the whole face in view.
                    double scale = Math.Max(Math.Min(Width, Height * 1.2) / image.Width, Height / (double)image.Height);
                    int w = (int)Math.Ceiling(image.Width * scale);
                    int h = (int)Math.Ceiling(image.Height * scale);
                    g.InterpolationMode = InterpolationMode.HighQualityBicubic;
                    g.PixelOffsetMode = PixelOffsetMode.HighQuality;
                    var portrait = new Rectangle((Width - w) / 2, (Height - h) / 2, w, h);
                    g.DrawImage(image, portrait);
                    if (portrait.Width < Width)
                    {
                        Color clear = Color.FromArgb(0, fill);
                        using (var sides = new LinearGradientBrush(portrait, fill, fill, 0f))
                        {
                            sides.InterpolationColors = new ColorBlend(4) {
                                Positions = new[] { 0f, .22f, .78f, 1f },
                                Colors = new[] { fill, clear, clear, fill }
                            };
                            g.FillRectangle(sides, portrait);
                        }
                    }
                    Color ink = Color.FromArgb(9, 6, 19);
                    using (var fade = new LinearGradientBrush(ClientRectangle, ink, ink, 90f))
                    {
                        fade.InterpolationColors = new ColorBlend(5) {
                            Positions = new[] { 0f, .32f, .48f, .78f, 1f },
                            Colors = new[] { Color.FromArgb(184, ink), Color.FromArgb(20, ink),
                                Color.FromArgb(6, ink), Color.FromArgb(172, ink), Color.FromArgb(250, ink) }
                        };
                        g.FillRectangle(fade, ClientRectangle);
                    }
                    if (pressed)
                        using (var tint = new SolidBrush(Color.FromArgb(55, ink))) g.FillRectangle(tint, frame);
                    g.Restore(state);
                }
                using (var pen = new Pen(edge, Active ? 1.8f : 1f))
                {
                    if (!Occupied && !hover && !Focused) pen.DashStyle = DashStyle.Dash;
                    g.DrawPath(pen, path);
                }
            }

            bool small = Height < Ui.S(60) || Width < Ui.S(72);
            int inset = Ui.S(small ? 3 : 5);
            int badge = Ui.S(small ? 16 : 20);
            var number = new Rectangle(frame.Left + inset, frame.Top + inset, badge, badge);
            if (Occupied)
            {
                using (var plate = Ui.Rounded(number, Ui.S(5)))
                    Ui.FillPath(g, plate, highContrast ? SystemColors.Control : Active ? Ui.Gold : Color.FromArgb(190, Ui.Ink));
                if (VoiceManaged)
                {
                    var mic = new Rectangle(frame.Right - inset - badge, number.Top, badge, badge);
                    using (var plate = Ui.Rounded(mic, Ui.S(5)))
                        Ui.FillPath(g, plate, highContrast ? SystemColors.Control : Color.FromArgb(206, Ui.Ink));
                    FluxIcons.Draw(g, FluxIcon.Microphone, Rectangle.Inflate(mic, -1, -1),
                        highContrast ? SystemColors.ControlText : Ui.Cyan, Math.Max(1.2f, Ui.S(1.3f)));
                }
                Font font = small ? Ui.SmallStrong : Ui.BodyStrong;
                var caption = new Rectangle(inset, Height - font.Height - inset, Width - 2 * inset, font.Height);
                Color text = highContrast ? SystemColors.ControlText : Missing ? Ui.Warning : Color.White;
                TextRenderer.DrawText(g, Title, font, caption, text, TextFormatFlags.HorizontalCenter |
                    TextFormatFlags.VerticalCenter | TextFormatFlags.SingleLine | TextFormatFlags.EndEllipsis |
                    TextFormatFlags.NoPrefix | TextFormatFlags.NoPadding);
            }
            else
            {
                int half = Ui.S(small ? 6 : 8);
                using (var pen = new Pen(hover || Focused ? Ui.GoldDim : Ui.Muted, Math.Max(1.5f, Ui.S(1.5f))))
                {
                    int cx = Width / 2, cy = Height / 2;
                    g.DrawLine(pen, cx - half, cy, cx + half, cy);
                    g.DrawLine(pen, cx, cy - half, cx, cy + half);
                }
            }
            Color slotColor = highContrast ? SystemColors.ControlText : Occupied ? Color.White : Ui.Gold;
            TextRenderer.DrawText(g, Slot.ToString(CultureInfo.InvariantCulture), Ui.SmallStrong, number, slotColor,
                TextFormatFlags.HorizontalCenter | TextFormatFlags.VerticalCenter | TextFormatFlags.NoPadding);
            if (Missing || Pending)
            {
                int dot = Ui.S(7);
                using (var brush = new SolidBrush(Missing ? Ui.Warning : Ui.Cyan))
                    g.FillEllipse(brush, (Width - dot) / 2, number.Top + (badge - dot) / 2, dot, dot);
            }
            if (Focused) Prism.FocusRing(g, Rectangle.Inflate(frame, -Ui.S(1), -Ui.S(1)));
        }
    }

    // Hover inspection for values the layout cannot fully paint.  The accessible
    // name remains the authoritative full string; the tip is the pointer path.
    internal static class OverflowTip
    {
        private static ToolTip tip;

        public static void Set(Control control, string text)
        {
            if (control == null) return;
            if (tip == null)
                tip = new ToolTip { ShowAlways = true, InitialDelay = 480, AutoPopDelay = 8000, ReshowDelay = 200 };
            tip.SetToolTip(control, string.IsNullOrWhiteSpace(text) ? null : text);
        }
    }

    // ---------------- portrait card ----------------

    // Owner-drawn identity card.  Images are borrowed from an owner-managed
    // bounded cache at paint time, so evicting/disposing a cached thumbnail
    // can never leave a card holding a dead GDI+ object.
    internal sealed class PortraitCard : Control
    {
        public string Title = "";
        public string Detail = "";
        public string Badge = "";
        public PrismTone BadgeTone = PrismTone.Idle;
        public bool Active, Chosen, Invalid, Favorite;
        public event EventHandler FavoriteRequested;
        public Func<Size, Image> ImageProvider;
        public string Initials = "";
        private readonly MotionChannels visual;
        private readonly MotionChannel menuHover;
        public event EventHandler Chosen2;     // selected (click or keyboard focus) — browsing only
        public event EventHandler Invoked;     // explicit activation (click or Enter)
        public event EventHandler MenuRequested;

        public PortraitCard()
        {
            visual = new MotionChannels(this);
            menuHover = new MotionChannel(this);
            SetStyle(ControlStyles.UserPaint | ControlStyles.AllPaintingInWmPaint |
                ControlStyles.OptimizedDoubleBuffer | ControlStyles.ResizeRedraw | ControlStyles.Selectable, true);
            TabStop = true;
            BackColor = Ui.Void;
            Cursor = Cursors.Hand;
            AccessibleRole = AccessibleRole.ListItem;
        }

        private Rectangle FavoriteBounds()
        {
            return new Rectangle(Width - Ui.S(47), Ui.S(13), Ui.S(34), Ui.S(34));
        }

        private Rectangle MenuBounds()
        {
            int size = Ui.S(30);
            int footer = Ui.S(62);
            return new Rectangle(Width - size - Ui.S(10), Height - footer + (footer - size) / 2 - Ui.S(2), size, size);
        }

        protected override void OnMouseMove(MouseEventArgs e)
        {
            bool overMenu = MenuBounds().Contains(e.Location);
            if ((menuHover.Target > 0) != overMenu) menuHover.To(overMenu ? 1 : 0, Motion.HoverMs);
            base.OnMouseMove(e);
        }

        protected override void OnMouseEnter(EventArgs e) { visual.Hover.To(1, Motion.HoverMs); base.OnMouseEnter(e); }
        protected override void OnMouseLeave(EventArgs e) { visual.Hover.To(0, Motion.HoverMs); menuHover.To(0, Motion.HoverMs); base.OnMouseLeave(e); }
        protected override void OnMouseDown(MouseEventArgs e)
        {
            if (e.Button == MouseButtons.Left) visual.Press.To(1, Motion.PressMs);
            base.OnMouseDown(e);
        }
        protected override void OnMouseCaptureChanged(EventArgs e)
        {
            if (!Capture) visual.Press.To(0, Motion.PressMs);
            base.OnMouseCaptureChanged(e);
        }
        protected override void OnGotFocus(EventArgs e) { Invalidate(); Raise(Chosen2); base.OnGotFocus(e); }
        protected override void OnLostFocus(EventArgs e) { Invalidate(); base.OnLostFocus(e); }

        private void Raise(EventHandler handler) { if (handler != null) handler(this, EventArgs.Empty); }

        protected override void OnMouseUp(MouseEventArgs e)
        {
            visual.Press.To(0, Motion.PressMs);
            if (!Invalid && e.Button == MouseButtons.Left && FavoriteBounds().Contains(e.Location))
            {
                Focus();
                Raise(FavoriteRequested);
            }
            else if (e.Button == MouseButtons.Right || e.Button == MouseButtons.Left && MenuBounds().Contains(e.Location))
            {
                Focus();
                Raise(MenuRequested);
            }
            else if (e.Button == MouseButtons.Left && ClientRectangle.Contains(e.Location))
            {
                Focus();
                Raise(Chosen2);
                Raise(Invoked);
            }
            base.OnMouseUp(e);
        }

        protected override bool IsInputKey(Keys keyData)
        {
            var key = keyData & Keys.KeyCode;
            return key == Keys.Apps || key == Keys.Up || key == Keys.Down || key == Keys.Left ||
                key == Keys.Right || key == Keys.Home || key == Keys.End || base.IsInputKey(keyData);
        }

        protected override void OnKeyDown(KeyEventArgs e)
        {
            if (e.KeyData == Keys.F && !Invalid) { Raise(FavoriteRequested); e.SuppressKeyPress = true; }
            else if (e.KeyCode == Keys.Apps || e.KeyCode == Keys.F10 && e.Shift) { Raise(MenuRequested); e.Handled = true; }
            else if (e.KeyCode == Keys.Enter || e.KeyCode == Keys.Space) { Raise(Invoked); e.Handled = true; e.SuppressKeyPress = true; }
            base.OnKeyDown(e);
        }

        public Point MenuAnchor() { var m = MenuBounds(); return new Point(m.Left, m.Bottom); }

        protected override void OnPaint(PaintEventArgs e)
        {
            var g = e.Graphics;
            using (var brush = new SolidBrush(BackColor)) g.FillRectangle(brush, ClientRectangle);
            g.SmoothingMode = SmoothingMode.AntiAlias;
            g.InterpolationMode = InterpolationMode.HighQualityBicubic;
            int radius = Ui.S(12);
            var frame = new Rectangle(Ui.S(3), Ui.S(3), Width - Ui.S(7), Height - Ui.S(7));
            frame.Offset(0, -(int)Math.Round(Ui.S(2) * visual.HoverValue));
            int inset = (int)Math.Round(Math.Min(Width, Height) * .014 * visual.PressValue);
            frame.Inflate(-inset, -inset);
            int footer = Ui.S(62);
            using (var path = Ui.Rounded(frame, radius))
            {
                Ui.FillPath(g, path, Prism.Panel);
                var state = g.Save();
                g.SetClip(path);
                var art = new Rectangle(frame.X, frame.Y, frame.Width, frame.Height);
                Image image = ImageProvider == null ? null : ImageProvider(art.Size);
                if (image != null)
                {
                    // Cover crop biased to the facial mass.  A square headshot
                    // keeps forehead through chin; the lower scrim carries the name.
                    double scale = Math.Max(art.Width / (double)image.Width, art.Height / (double)image.Height);
                    int w = (int)Math.Ceiling(image.Width * scale), h = (int)Math.Ceiling(image.Height * scale);
                    int overflowY = Math.Max(0, h - art.Height);
                    int x = art.X + (art.Width - w) / 2;
                    int y = art.Y - (int)Math.Round(overflowY * 0.36);
                    g.DrawImage(image, new Rectangle(x, y, w, h));
                }
                else
                {
                    // Deliberate neutral placeholder: graphite field, quiet bust
                    // silhouette and initials.  Never a fabricated portrait.
                    using (var brush = new LinearGradientBrush(art, Ui.Blend(Prism.PanelRaised, Ui.Corruption, .08), Prism.Panel, 90f))
                        g.FillRectangle(brush, art);
                    int head = Math.Min(art.Width, art.Height) / 4;
                    var headRect = new Rectangle(art.X + (art.Width - head) / 2, art.Y + art.Height / 2 - head, head, head);
                    using (var pen = new Pen(Ui.Blend(Prism.Edge, Ui.Spectral, .18), Math.Max(1.5f, Ui.S(1.5f))))
                    {
                        g.DrawEllipse(pen, headRect);
                        g.DrawArc(pen, art.X + art.Width / 2 - head, headRect.Bottom + Ui.S(6), head * 2, head * 2, 200, 140);
                    }
                    TextRenderer.DrawText(g, Initials, Prism.Title, new Rectangle(art.X, headRect.Bottom + head, art.Width, Ui.S(26)),
                        Ui.Faint, TextFormatFlags.HorizontalCenter | TextFormatFlags.NoPrefix);
                }
                int scrim = Math.Min(art.Height, footer + Ui.S(34));
                var foot = new Rectangle(frame.X, frame.Bottom - scrim, frame.Width, scrim);
                using (var brush = new LinearGradientBrush(foot, Color.FromArgb(0, Prism.Panel), Color.FromArgb(236, Prism.Panel), 90f))
                {
                    brush.InterpolationColors = new ColorBlend(3) {
                        Colors = new[] { Color.FromArgb(0, Prism.Panel), Color.FromArgb(212, Prism.Panel), Color.FromArgb(242, Prism.Panel) },
                        Positions = new[] { 0f, .36f, 1f } };
                    g.FillRectangle(brush, foot);
                }
                g.Restore(state);
                Color stroke = Active ? Ui.Blend(Ui.GoldDim, Ui.Gold, .72) : Chosen ? Ui.Blend(Ui.Gold, Prism.Text, .35) : Ui.Blend(Prism.Edge, Prism.Text, .30 * visual.HoverValue);
                if (visual.HoverValue > 0 && !Prism.HighContrast)
                    using (var edge = new Pen(Ui.WithAlpha(Ui.GoldDim, (int)(34 * visual.HoverValue)), Ui.S(4f)))
                        g.DrawPath(edge, path);
                Ui.StrokePath(g, path, stroke, Active ? Math.Max(1.3f, Ui.S(1.3f)) : Chosen ? Math.Max(1.2f, Ui.S(1.2f)) : 1f);
                if (Active)
                {
                    using (var glow = new Pen(Ui.WithAlpha(Ui.Gold, 28), Math.Max(3.5f, Ui.S(4f))))
                        g.DrawPath(glow, path);
                    var sheenRect = new Rectangle(frame.X + Ui.S(18), frame.Y + 1, Math.Max(2, frame.Width - Ui.S(36)), 1);
                    using (var sheen = new LinearGradientBrush(new Rectangle(sheenRect.X, sheenRect.Y, sheenRect.Width, 2),
                        Color.FromArgb(0, Ui.Gold), Color.FromArgb(0, Ui.Gold), 0f))
                    {
                        sheen.InterpolationColors = new ColorBlend(3) {
                            Colors = new[] { Color.FromArgb(0, Ui.Gold), Color.FromArgb(150, Ui.Blend(Ui.Gold, Color.White, .18)), Color.FromArgb(0, Ui.Gold) },
                            Positions = new[] { 0f, .5f, 1f } };
                        g.FillRectangle(sheen, sheenRect);
                    }
                }
            }
            int textLeft = frame.X + Ui.S(14);
            int textRight = MenuBounds().Left - Ui.S(4);
            bool hasBadge = !string.IsNullOrEmpty(Badge);
            int nameTop = frame.Bottom - footer + Ui.S(2);
            int nameWidth = Math.Max(1, textRight - textLeft);
            string shown = Title ?? "";
            Font nameFont = Prism.Name;
            int available = hasBadge ? Ui.S(33) : footer - Ui.S(8);
            bool wrap = TextRenderer.MeasureText(shown, nameFont).Width > nameWidth;
            if (wrap && 2 * nameFont.Height > available) nameFont = Ui.SmallStrong;
            var flags = TextFormatFlags.Left | TextFormatFlags.NoPrefix | TextFormatFlags.EndEllipsis;
            flags |= wrap && 2 * nameFont.Height <= available ? TextFormatFlags.WordBreak : TextFormatFlags.SingleLine;
            TextRenderer.DrawText(g, shown, nameFont, new Rectangle(textLeft, nameTop, nameWidth, available),
                Invalid ? Ui.Error : Prism.Text, flags);
            if (hasBadge)
            {
                Color tone = StatusChip.ToneColor(BadgeTone);
                int dot = Ui.S(8);
                int by = nameTop + Ui.S(34);
                using (var brush = new SolidBrush(tone))
                {
                    if (BadgeTone == PrismTone.Live) g.FillEllipse(brush, textLeft, by + Ui.S(4), dot, dot);
                    else if (BadgeTone == PrismTone.Idle)
                        using (var pen = new Pen(tone, 1.4f)) g.DrawEllipse(pen, textLeft, by + Ui.S(4), dot, dot);
                    else g.FillRectangle(brush, textLeft, by + Ui.S(4), dot, dot);
                }
                TextRenderer.DrawText(g, Badge, Ui.SmallStrong, new Rectangle(textLeft + dot + Ui.S(6), by, Math.Max(1, textRight - textLeft - dot), Ui.S(17)),
                    tone, TextFormatFlags.Left | TextFormatFlags.NoPrefix | TextFormatFlags.EndEllipsis);
            }
            if (!Invalid)
            {
                var star = FavoriteBounds();
                using (var path = Ui.Rounded(star, star.Width / 2))
                {
                    Ui.FillPath(g, path, Favorite ? Ui.GoldDim : Color.FromArgb(186, Ui.Ink));
                    Ui.StrokePath(g, path, Favorite ? Ui.Spectral : Ui.WithAlpha(Ui.Spectral, 85), 1f);
                }
                FluxIcons.Draw(g, FluxIcon.Star, Rectangle.Inflate(star, -Ui.S(7), -Ui.S(7)),
                    Favorite ? Ui.Void : Ui.Spectral, Ui.S(Favorite ? 2.1f : 1.4f));
                if (Favorite)
                    using (var brush = new SolidBrush(Ui.Void))
                        g.FillEllipse(brush, star.Left + star.Width / 2 - 3, star.Top + star.Height / 2 - 3, 6, 6);
            }
            var menu = MenuBounds();
            if (menuHover.Value > 0)
                using (var path = Ui.Rounded(menu, Ui.S(6)))
                    Ui.FillPath(g, path, Ui.Blend(Prism.Panel, Ui.Spectral, .08 * menuHover.Value));
            FluxIcons.Draw(g, FluxIcon.More, Rectangle.Inflate(menu, -Ui.S(6), -Ui.S(6)), Ui.Blend(Prism.Quiet, Ui.GoldDim, menuHover.Value));
            if (Focused) Prism.FocusRing(g, Rectangle.Inflate(frame, -Ui.S(4), -Ui.S(4)));
        }
    }

    // ---------------- audio ----------------

    // Two measured RMS envelopes (microphone and converted voice) on a dBFS
    // graticule.  Telemetry provides per-block RMS levels only, so this is a
    // level history — never a synthesized waveform.  Silence renders as a
    // floor line; an idle engine renders an explicit idle state.  The optional
    // resonance layer is radial state ornamentation beneath those measurements,
    // not signal data.
    internal sealed class LevelHistory : Control
    {
        private const double FloorDb = -60.0;
        private readonly double[] input, output;
        private readonly float[] pass;
        private int head, count;
        private bool active;
        // Wall-clock seconds each pushed sample represents — set by the
        // caller's telemetry cadence so passthrough episodes can be captioned
        // with a truthful duration.
        public double SampleSeconds = 0.2;
        private double resonanceActivity;
        private readonly MotionChannel resonanceChannel;
        private System.Windows.Forms.Timer resonanceClock;
        public string IdleText = "Conversion stopped — no signal is measured";

        public LevelHistory(int capacity)
        {
            input = new double[Math.Max(32, capacity)];
            output = new double[input.Length];
            pass = new float[input.Length];
            SetStyle(ControlStyles.UserPaint | ControlStyles.AllPaintingInWmPaint |
                ControlStyles.OptimizedDoubleBuffer | ControlStyles.ResizeRedraw, true);
            BackColor = Ui.Ink;
            AccessibleRole = AccessibleRole.Graphic;
            AccessibleName = "Microphone and converted voice level history";
            resonanceChannel = new MotionChannel(this);
        }

        // Optional voice-state resonance.  The default zero keeps this control
        // purely instrumental for any other consumer; presence transitions use
        // the same three-second fade as the coordinated header chip.
        public double ResonanceActivity
        {
            get { return resonanceActivity; }
            set
            {
                double next = VocalResonance.ClampActivity(value);
                if (resonanceActivity == next) return;
                bool wasPresent = resonanceActivity > 0;
                resonanceActivity = next;
                int duration = next <= 0 || !wasPresent ? VocalResonance.FadeMilliseconds : Motion.SelectPulseMs;
                resonanceChannel.To(next, duration, true);
                SyncResonanceClock();
                Invalidate();
            }
        }

        public double ResonanceRenderedActivity { get { return resonanceChannel.Value; } }

        private void SyncResonanceClock()
        {
            bool run = (resonanceActivity > 0 || resonanceChannel.Value > 0) &&
                Visible && Motion.AtmosphereEnabled && !IsDisposed;
            if (run && resonanceClock == null)
            {
                resonanceClock = new System.Windows.Forms.Timer { Interval = 30 };
                resonanceClock.Tick += (s, e) => {
                    if (!Motion.AtmosphereEnabled || !Visible)
                    {
                        resonanceClock.Enabled = false;
                        Invalidate();
                        return;
                    }
                    Invalidate();
                };
            }
            if (resonanceClock != null) resonanceClock.Enabled = run;
        }

        protected override void OnVisibleChanged(EventArgs e) { SyncResonanceClock(); base.OnVisibleChanged(e); }

        protected override void Dispose(bool disposing)
        {
            if (disposing && resonanceClock != null) resonanceClock.Dispose();
            base.Dispose(disposing);
        }

        // passthrough: fraction of this sample's interval in which raw,
        // unconverted room sound was on the wire (0..1) — measured from
        // per-block counters, never inferred from the level data.
        public void Push(double inputDb, double outputDb, double passthrough = 0.0)
        {
            input[head] = Clamp(inputDb);
            output[head] = Clamp(outputDb);
            pass[head] = (float)Math.Max(0.0, Math.Min(1.0, passthrough));
            head = (head + 1) % input.Length;
            count = Math.Min(count + 1, input.Length);
            active = true;
            Invalidate();
        }

        public void Idle()
        {
            if (!active && count == 0) return;
            active = false;
            count = head = 0;
            Invalidate();
        }

        private static double Clamp(double db)
        {
            if (double.IsNaN(db) || double.IsInfinity(db)) return FloorDb;
            return Math.Max(FloorDb, Math.Min(0.0, db));
        }

        protected override void OnPaint(PaintEventArgs e)
        {
            SyncResonanceClock();
            double resonance = resonanceChannel.Value;
            var g = e.Graphics;
            using (var brush = new SolidBrush(BackColor)) g.FillRectangle(brush, ClientRectangle);
            g.SmoothingMode = SmoothingMode.AntiAlias;
            if (Width > 2 && Height > 2)
                using (var well = Ui.Rounded(ClientRectangle, Math.Min(Ui.S(26), Height / 2)))
                    Ui.FillPath(g, well, Prism.HighContrast ? SystemColors.Window : Ui.Ink);
            int axis = Ui.S(54);
            var plot = new Rectangle(Ui.S(12), Ui.S(30), Math.Max(10, Width - axis - Ui.S(18)), Math.Max(10, Height - Ui.S(42)));
            using (var pen = new Pen(Ui.Blend(BackColor, Prism.Edge, .55), 1))
            using (var dash = new Pen(Ui.Blend(BackColor, Prism.Edge, .45), 1) { DashStyle = DashStyle.Dot })
            {
                foreach (double db in new[] { 0.0, -12.0, -24.0, -36.0, -48.0, -60.0 })
                {
                    int y = YFor(db, plot);
                    g.DrawLine(db == 0.0 || db == -60.0 ? pen : dash, plot.Left, y, plot.Right, y);
                    TextRenderer.DrawText(g, db == 0.0 ? "0 dB" : db.ToString("0", System.Globalization.CultureInfo.InvariantCulture) + " dB",
                        Ui.Small, new Rectangle(plot.Right + Ui.S(6), y - Ui.S(9), axis, Ui.S(18)), Ui.Faint,
                        TextFormatFlags.Left | TextFormatFlags.VerticalCenter | TextFormatFlags.NoPrefix);
                }
            }
            int legendY = Ui.S(8);
            DrawLegend(g, Ui.S(14), legendY, Ui.Cyan, "Microphone");
            DrawLegend(g, Ui.S(14) + Ui.S(150), legendY, Ui.Rupture, "Converted voice");
            DrawLegend(g, Ui.S(14) + Ui.S(330), legendY, Ui.Gold, "Passthrough");
            bool waiting = !active || count < 2;
            int captionHeight = Math.Min(plot.Height, Ui.S(30));
            int captionWidth = plot.Width;
            if (resonance > .001)
            {
                var chamber = new Rectangle(plot.Left, plot.Top + captionHeight, plot.Width, plot.Height - captionHeight);
                if (chamber.Height < 48 && plot.Width >= Ui.S(560))
                {
                    int side = Math.Min(plot.Width / 3, Ui.S(240));
                    captionWidth -= side;
                    chamber = new Rectangle(plot.Right - side, plot.Top, side, plot.Height);
                }
                VocalResonance.PaintWide(g, chamber, resonance, VocalResonance.Phase());
            }
            if (waiting)
            {
                TextRenderer.DrawText(g, active ? "Waiting for the first measured block…" : IdleText, Ui.DialogTitle,
                    new Rectangle(plot.Left, plot.Top + Ui.S(4), captionWidth, Ui.S(30)), Ui.Muted,
                    TextFormatFlags.HorizontalCenter | TextFormatFlags.Top | TextFormatFlags.NoPrefix | TextFormatFlags.WordBreak);
                return;
            }
            DrawPassthroughBands(g, plot);
            DrawSeries(g, plot, output, Ui.Rupture);
            DrawSeries(g, plot, input, Ui.Cyan);
        }

        // A slim gold strip along the plot's bottom edge marks exactly the
        // samples in which raw room sound was on the wire — deliberately kept
        // a few pixels tall so it informs without competing with the level
        // series. Run width IS duration on the uniform time axis; the
        // currently-live episode additionally gets a numeric duration caption
        // so the operator can always answer "how long has my real room sound
        // been audible?"
        private void DrawPassthroughBands(Graphics g, Rectangle plot)
        {
            int points = Math.Min(count, input.Length);
            if (points < 1) return;
            float colW = plot.Width / (float)(input.Length - 1);
            float x0 = plot.Left + (input.Length - points) * colW;
            int liveRun = 0;
            for (int i = points - 1; i >= 0; i--)
            {
                int idx = (head - points + i + pass.Length) % pass.Length;
                if (pass[idx] > 0.001f) liveRun++; else break;
            }
            int runStart = -1;
            for (int i = 0; i <= points; i++)
            {
                float intensity = 0f;
                if (i < points)
                {
                    int idx = (head - points + i + pass.Length) % pass.Length;
                    intensity = pass[idx];
                }
                if (intensity > 0.001f && runStart < 0) runStart = i;
                if (runStart >= 0 && (intensity <= 0.001f || i == points))
                {
                    int runEnd = i - 1;
                    float alpha = 0f;
                    for (int k = runStart; k <= runEnd; k++)
                    {
                        int idx = (head - points + k + pass.Length) % pass.Length;
                        alpha = Math.Max(alpha, pass[idx]);
                    }
                    float bx = x0 + runStart * colW;
                    float bw = Math.Max(1.5f, (runEnd - runStart + 1) * colW);
                    using (var brush = new SolidBrush(Color.FromArgb((int)(150 + 80 * alpha), Ui.Gold)))
                        g.FillRectangle(brush, bx, plot.Bottom - Math.Max(3, Ui.S(4)), bw, Math.Max(3, Ui.S(4)));
                    runStart = -1;
                }
            }
            if (liveRun > 0)
            {
                double seconds = liveRun * SampleSeconds;
                string caption = "passing room sound unconverted · " +
                    (seconds >= 10 ? seconds.ToString("0") : seconds.ToString("0.0")) + " s";
                var size = TextRenderer.MeasureText(caption, Ui.Small);
                var box = new Rectangle(plot.Right - size.Width - Ui.S(14), plot.Top + Ui.S(4), size.Width + Ui.S(10), size.Height + Ui.S(4));
                using (var brush = new SolidBrush(Color.FromArgb(210, Ui.Ink)))
                    g.FillRectangle(brush, box);
                using (var pen = new Pen(Ui.Gold, 1))
                    g.DrawRectangle(pen, box);
                TextRenderer.DrawText(g, caption, Ui.Small, box, Ui.Gold,
                    TextFormatFlags.HorizontalCenter | TextFormatFlags.VerticalCenter | TextFormatFlags.NoPrefix);
            }
        }

        private void DrawLegend(Graphics g, int x, int y, Color color, string text)
        {
            using (var pen = new Pen(color, Math.Max(2f, Ui.S(2.5f))))
                g.DrawLine(pen, x, y + Ui.S(9), x + Ui.S(22), y + Ui.S(9));
            TextRenderer.DrawText(g, text, Ui.Small, new Point(x + Ui.S(28), y + Ui.S(1)), Ui.Muted, TextFormatFlags.NoPrefix);
        }

        private static int YFor(double db, Rectangle plot)
        {
            double t = (db - FloorDb) / (0.0 - FloorDb);
            return plot.Bottom - (int)Math.Round(t * plot.Height);
        }

        private void DrawSeries(Graphics g, Rectangle plot, double[] series, Color color)
        {
            int points = Math.Min(count, input.Length);
            if (points < 2) return;
            var line = new PointF[points];
            for (int i = 0; i < points; i++)
            {
                int index = (head - points + i + series.Length) % series.Length;
                float x = plot.Left + (float)i / (series.Length - 1) * plot.Width + (series.Length - points) * plot.Width / (float)(series.Length - 1);
                line[i] = new PointF(x, YFor(series[index], plot));
            }
            var fill = new PointF[points + 2];
            Array.Copy(line, fill, points);
            fill[points] = new PointF(line[points - 1].X, plot.Bottom);
            fill[points + 1] = new PointF(line[0].X, plot.Bottom);
            using (var brush = new LinearGradientBrush(plot, Color.FromArgb(70, color), Color.FromArgb(0, color), 90f))
                g.FillPolygon(brush, fill);
            using (var halo = new Pen(Color.FromArgb(32, color), Ui.S(5f)) { LineJoin = LineJoin.Round })
                g.DrawLines(halo, line);
            using (var pen = new Pen(color, Math.Max(1.6f, Ui.S(1.8f))) { LineJoin = LineJoin.Round })
                g.DrawLines(pen, line);
        }
    }

    // Segmented level meter with a numeric dBFS readout.  Driven only by
    // measured telemetry; Idle() renders the unavailable state explicitly.
    internal sealed class PrismMeter : Control
    {
        private double displayDb = -90, peakDb = -90;
        private bool active;
        private readonly Color fill;
        public string Caption = "";
        public FluxIcon Icon;

        public PrismMeter(Color fill)
        {
            this.fill = fill;
            SetStyle(ControlStyles.UserPaint | ControlStyles.AllPaintingInWmPaint |
                ControlStyles.OptimizedDoubleBuffer | ControlStyles.ResizeRedraw, true);
            BackColor = Prism.Panel;
            AccessibleRole = AccessibleRole.Indicator;
        }

        public void SetLevel(double db)
        {
            double value = double.IsNaN(db) || double.IsInfinity(db) ? -90 : Math.Max(-90, Math.Min(0, db));
            displayDb = value > displayDb ? value : Math.Max(value, displayDb - 6);
            peakDb = value >= peakDb ? value : Math.Max(-90, peakDb - 1.5);
            active = true;
            AccessibleDescription = displayDb.ToString("0.0", System.Globalization.CultureInfo.InvariantCulture) + " dBFS";
            Invalidate();
        }

        public void Idle()
        {
            if (!active) return;
            active = false;
            displayDb = peakDb = -90;
            AccessibleDescription = "no signal measured";
            Invalidate();
        }

        protected override void OnPaint(PaintEventArgs e)
        {
            var g = e.Graphics;
            using (var brush = new SolidBrush(BackColor)) g.FillRectangle(brush, ClientRectangle);
            bool compact = Width < Ui.S(310);
            int icon = Ui.S(18);
            FluxIcons.Draw(g, Icon, new Rectangle(Ui.S(6), (Height - icon) / 2, icon, icon), fill);
            int label = Width < Ui.S(226) ? Ui.S(32) : compact ? Ui.S(104) : Ui.S(154);
            if (label > Ui.S(32))
                TextRenderer.DrawText(g, compact ? (Icon == FluxIcon.Microphone ? "Mic" : "Converted") : Caption,
                    compact ? Ui.Small : Ui.Body, new Rectangle(Ui.S(32), 0, label - Ui.S(34), Height), Prism.Text,
                    TextFormatFlags.VerticalCenter | TextFormatFlags.Left | TextFormatFlags.NoPrefix | TextFormatFlags.EndEllipsis);
            int readout = Ui.S(70);
            var bar = new Rectangle(label, (Height - Ui.S(12)) / 2, Math.Max(10, Width - label - readout - Ui.S(10)), Ui.S(12));
            int segments = Math.Max(10, bar.Width / Ui.S(7));
            double seg = bar.Width / (double)segments;
            double level = active ? Math.Max(0, Math.Min(1, (displayDb + 60) / 60.0)) : 0;
            g.SmoothingMode = SmoothingMode.AntiAlias;
            for (int i = 0; i < segments; i++)
            {
                double t = (i + .5) / segments;
                bool lit = t <= level;
                Color color = t > .9 ? Ui.Error : t > .75 ? Ui.Warning : fill;
                Color paint = lit ? color : active ? Ui.Blend(BackColor, color, .075) : Ui.Blend(BackColor, Ui.Muted, .12);
                int x = bar.X + (int)Math.Round(i * seg);
                using (var path = Ui.Rounded(new Rectangle(x, bar.Y, Math.Max(2, (int)seg - Ui.S(2)), bar.Height), Ui.S(2)))
                    Ui.FillPath(g, path, paint);
            }
            if (active && peakDb > -59.5)
            {
                int px = bar.X + (int)Math.Round(Math.Max(0, Math.Min(1, (peakDb + 60) / 60.0)) * bar.Width);
                using (var pen = new Pen(Prism.Text, Math.Max(1.5f, Ui.S(1.5f))))
                    g.DrawLine(pen, px, bar.Y - Ui.S(2), px, bar.Bottom + Ui.S(2));
            }
            string text = !active ? "—" : displayDb <= -59.5 ? "silence" :
                displayDb.ToString("0.0", System.Globalization.CultureInfo.InvariantCulture) + " dB";
            TextRenderer.DrawText(g, text, Ui.Small, new Rectangle(Width - readout - Ui.S(6), 0, readout, Height),
                active ? Prism.Text : Ui.Faint, TextFormatFlags.VerticalCenter | TextFormatFlags.Right | TextFormatFlags.NoPrefix);
        }
    }

    // ---------------- brand ----------------

    // Emblem + letterspaced wordmark, rendered once per size into a cached
    // bitmap; the header never re-measures glyphs on repaint.
    internal enum FluxBrandState { Standby, Initializing, Live }

    internal sealed class BrandMark : Control
    {
        private const string Word = "FLUXFORM";
        private const int XIndex = 3;
        private const double BreathPeriodMs = 6000.0;
        private const double ShimmerDurationMs = 820.0;
        private static readonly TextFormatFlags MeasureFlags = TextFormatFlags.NoPadding | TextFormatFlags.NoPrefix;
        private static readonly TextFormatFlags DrawFlags = MeasureFlags | TextFormatFlags.VerticalCenter;

        private Bitmap cache, xBody, xBloom, xShimmer;
        private GraphicsPath xPath;
        private Region xClipRegion;
        private Rectangle xAssetBounds;
        private bool compact;
        private FluxBrandState fluxState = FluxBrandState.Standby;
        private readonly MotionChannel activation, hover;
        private readonly ColorMatrix drawMatrix = new ColorMatrix();
        private readonly ImageAttributes drawAttributes = new ImageAttributes();
        private double activationShimmerMs = -1, nextShimmerMs = -1, shimmerIntervalMs = 15000.0;
        private int shimmerCycle;

        public BrandMark()
        {
            SetStyle(ControlStyles.SupportsTransparentBackColor, true);
            SetStyle(ControlStyles.UserPaint | ControlStyles.AllPaintingInWmPaint |
                ControlStyles.OptimizedDoubleBuffer | ControlStyles.ResizeRedraw, true);
            BackColor = Ui.Void;
            AccessibleRole = AccessibleRole.Graphic;
            AccessibleName = "FLUXFORM";
            activation = new MotionChannel(this);
            hover = new MotionChannel(this);
            activation.Snap(0);
            hover.Snap(0);
        }

        public bool Compact
        {
            get { return compact; }
            set { if (compact != value) { compact = value; Drop(); Invalidate(); } }
        }

        internal bool ChromaticAssetsReady
        {
            get
            {
                EnsureCache();
                return xBody != null && xBloom != null && xPath != null && xClipRegion != null;
            }
        }

        internal Rectangle ChromaticAssetBounds
        {
            get { EnsureCache(); return xAssetBounds; }
        }

        internal double ActivationEnergy { get { return activation.Value; } }

        internal void SetFluxState(FluxBrandState state)
        {
            if (fluxState == state) return;
            FluxBrandState previous = fluxState;
            fluxState = state;
            double target = state == FluxBrandState.Live ? 1.0 : state == FluxBrandState.Initializing ? .55 : 0.0;
            activation.To(target, Motion.AtmosphereEnabled ? 420 : 0, true);
            if (state == FluxBrandState.Live && previous != FluxBrandState.Live && Motion.AtmosphereEnabled)
                activationShimmerMs = NowMilliseconds();
            Invalidate();
        }

        public int PreferredWidth()
        {
            int mark = Ui.S(40);
            if (Compact) return mark + Ui.S(10);
            int word = DisplayText.Measure(Word, Prism.Wordmark, Ui.S(5));
            return mark + Ui.S(26) + word + Ui.S(12);
        }

        private void Drop()
        {
            if (cache != null) { cache.Dispose(); cache = null; }
            if (xBody != null) { xBody.Dispose(); xBody = null; }
            if (xBloom != null) { xBloom.Dispose(); xBloom = null; }
            if (xShimmer != null) { xShimmer.Dispose(); xShimmer = null; }
            if (xPath != null) { xPath.Dispose(); xPath = null; }
            if (xClipRegion != null) { xClipRegion.Dispose(); xClipRegion = null; }
            xAssetBounds = Rectangle.Empty;
        }

        protected override void OnResize(EventArgs e) { Drop(); base.OnResize(e); }

        protected override void Dispose(bool disposing)
        {
            if (disposing)
            {
                Drop();
                drawAttributes.Dispose();
            }
            base.Dispose(disposing);
        }

        protected override void OnVisibleChanged(EventArgs e)
        {
            base.OnVisibleChanged(e);
            if (Visible) Motion.RegisterAtmosphere(this);
        }

        protected override void OnMouseEnter(EventArgs e)
        {
            base.OnMouseEnter(e);
            SetCaptionHover(true);
        }

        protected override void OnMouseLeave(EventArgs e)
        {
            base.OnMouseLeave(e);
            SetCaptionHover(false);
        }

        internal void SetCaptionHover(bool over)
        {
            hover.To(over ? 1.0 : 0.0, Motion.AtmosphereEnabled ? 180 : 0);
        }

        private static double NowMilliseconds()
        {
            return Stopwatch.GetTimestamp() * 1000.0 / Stopwatch.Frequency;
        }

        private static void SetBitmapResolution(Bitmap bitmap)
        {
            float dpi = 96f * Ui.DeviceScale;
            bitmap.SetResolution(dpi, dpi);
        }

        private static int MeasureGlyph(char glyph)
        {
            return TextRenderer.MeasureText(glyph.ToString(), Prism.Wordmark, new Size(200, 200), MeasureFlags).Width;
        }

        private void EnsureCache()
        {
            if (cache != null || Width <= 0 || Height <= 0) return;
            cache = new Bitmap(Width, Height, PixelFormat.Format32bppPArgb);
            SetBitmapResolution(cache);
            Rectangle xCell = Rectangle.Empty;
            using (var g = Graphics.FromImage(cache))
            {
                g.Clear(BackColor);
                g.SmoothingMode = SmoothingMode.AntiAlias;
                g.InterpolationMode = InterpolationMode.HighQualityBicubic;
                int mark = Ui.S(38);
                BrandAssets.DrawLogo(g, new Rectangle(Ui.S(6), (Height - mark) / 2, mark, mark));
                if (!Compact)
                {
                    int x = Ui.S(6) + mark + Ui.S(12);
                    using (var pen = new Pen(Prism.Edge, 1))
                        g.DrawLine(pen, x, Height / 2 - Ui.S(15), x, Height / 2 + Ui.S(15));
                    x += Ui.S(14);
                    var wordBounds = new Rectangle(x, Height / 2 - Ui.S(12), Width - x, Ui.S(24));
                    int cursor = wordBounds.Left;
                    int tracking = Ui.S(5);
                    for (int i = 0; i < Word.Length; i++)
                    {
                        string glyph = Word[i].ToString();
                        int gw = MeasureGlyph(Word[i]);
                        if (cursor + gw > wordBounds.Right) break;
                        var cell = new Rectangle(cursor, wordBounds.Top, gw + 8, wordBounds.Height);
                        if (i == XIndex) xCell = cell;
                        else TextRenderer.DrawText(g, glyph, Prism.Wordmark, cell, Prism.Warm, DrawFlags);
                        cursor += gw + tracking;
                    }
                }
            }
            if (!Compact && xCell.Width > 0) BuildXAssets(xCell);
        }

        private static Rectangle MeasureTextInk(Rectangle cell)
        {
            int pad = 6;
            using (var probe = new Bitmap(cell.Width + pad * 2, cell.Height + pad * 2, PixelFormat.Format32bppArgb))
            {
                SetBitmapResolution(probe);
                using (var g = Graphics.FromImage(probe))
                {
                    g.Clear(Color.Black);
                    TextRenderer.DrawText(g, "X", Prism.Wordmark, new Rectangle(pad, pad, cell.Width, cell.Height), Color.White, DrawFlags);
                }
                int minX = probe.Width, minY = probe.Height, maxX = -1, maxY = -1;
                for (int y = 0; y < probe.Height; y++)
                    for (int x = 0; x < probe.Width; x++)
                    {
                        Color pixel = probe.GetPixel(x, y);
                        if (pixel.R <= 18 && pixel.G <= 18 && pixel.B <= 18) continue;
                        if (x < minX) minX = x;
                        if (y < minY) minY = y;
                        if (x > maxX) maxX = x;
                        if (y > maxY) maxY = y;
                    }
                if (maxX < minX || maxY < minY)
                    return new Rectangle(cell.Width / 2, cell.Height / 2, 1, 1);
                return new Rectangle(minX - pad, minY - pad, maxX - minX + 1, maxY - minY + 1);
            }
        }

        private static GraphicsPath CreateXPath(Rectangle desiredInk)
        {
            var path = new GraphicsPath();
            float dpi = 96f * Ui.DeviceScale;
            float emSize = Prism.Wordmark.Size * dpi / 72f;
            using (var format = (StringFormat)StringFormat.GenericTypographic.Clone())
            {
                format.Alignment = StringAlignment.Near;
                format.LineAlignment = StringAlignment.Near;
                path.AddString("X", Prism.Wordmark.FontFamily, (int)Prism.Wordmark.Style, emSize, PointF.Empty, format);
            }
            RectangleF raw = path.GetBounds();
            if (raw.Width <= .01f || raw.Height <= .01f || desiredInk.Width <= 0 || desiredInk.Height <= 0)
            {
                path.Dispose();
                return null;
            }
            float sx = desiredInk.Width / raw.Width;
            float sy = desiredInk.Height / raw.Height;
            if (float.IsNaN(sx) || float.IsInfinity(sx) || sx < .55f || sx > 1.8f) sx = 1f;
            if (float.IsNaN(sy) || float.IsInfinity(sy) || sy < .55f || sy > 1.8f) sy = 1f;
            float tx = desiredInk.X - raw.X * sx;
            float ty = desiredInk.Y - raw.Y * sy;
            using (var matrix = new Matrix(sx, 0f, 0f, sy, tx, ty))
                path.Transform(matrix);
            return path;
        }

        private void BuildXAssets(Rectangle cell)
        {
            int padX = Math.Max(6, Ui.S(7));
            int padY = Math.Max(5, Ui.S(6));
            xAssetBounds = new Rectangle(cell.X - padX, cell.Y - padY, cell.Width + padX * 2, cell.Height + padY * 2);
            Rectangle ink = MeasureTextInk(cell);
            var desiredInk = new Rectangle(ink.X + padX, ink.Y + padY, ink.Width, ink.Height);
            xPath = CreateXPath(desiredInk);
            if (xPath == null) return;
            xClipRegion = new Region(xPath);
            xClipRegion.Translate(xAssetBounds.Left, xAssetBounds.Top);
            BuildXBody();
            BuildXBloom();
            BuildXShimmer();
        }

        private void BuildXBody()
        {
            xBody = new Bitmap(xAssetBounds.Width, xAssetBounds.Height, PixelFormat.Format32bppPArgb);
            SetBitmapResolution(xBody);
            using (var g = Graphics.FromImage(xBody))
            {
                g.Clear(Color.Transparent);
                g.SmoothingMode = SmoothingMode.AntiAlias;
                RectangleF bounds = xPath.GetBounds();
                RectangleF gradientBounds = bounds;
                gradientBounds.Inflate(1.5f, 1.5f);
                using (var gradient = new LinearGradientBrush(gradientBounds, Ui.FluxHighlight, Ui.FluxDepth, 135f))
                {
                    gradient.InterpolationColors = new ColorBlend(3) {
                        Colors = new[] { Ui.FluxHighlight, Ui.FluxViolet, Ui.FluxDepth },
                        Positions = new[] { 0f, .45f, 1f } };
                    g.FillPath(gradient, xPath);
                }

                var clip = g.Save();
                g.SetClip(xPath, CombineMode.Intersect);
                g.TranslateTransform(bounds.Left + bounds.Width * .34f, bounds.Top + bounds.Height * .20f);
                g.RotateTransform(-28f);
                float thickness = Math.Max(2.2f, Ui.S(2.8f));
                var band = new RectangleF(-bounds.Width * 2f, -thickness / 2f, bounds.Width * 4f, thickness);
                using (var sheen = new LinearGradientBrush(band, Color.FromArgb(0, Ui.FluxHighlight), Color.FromArgb(0, Ui.FluxHighlight), 90f))
                {
                    sheen.InterpolationColors = new ColorBlend(3) {
                        Colors = new[] { Color.FromArgb(0, Ui.FluxHighlight), Color.FromArgb(42, Ui.FluxHighlight), Color.FromArgb(0, Ui.FluxHighlight) },
                        Positions = new[] { 0f, .5f, 1f } };
                    g.FillRectangle(sheen, band);
                }
                g.Restore(clip);
            }
        }

        private void BuildXBloom()
        {
            using (var mask = new Bitmap(xAssetBounds.Width, xAssetBounds.Height, PixelFormat.Format32bppArgb))
            {
                SetBitmapResolution(mask);
                using (var g = Graphics.FromImage(mask))
                {
                    g.Clear(Color.Transparent);
                    g.SmoothingMode = SmoothingMode.AntiAlias;
                    using (var brush = new SolidBrush(Color.White))
                        g.FillPath(brush, xPath);
                }
                int radius = Math.Max(3, (int)Math.Round(Ui.S(4.2f)));
                xBloom = BuildBloom(mask, radius, Ui.FluxBloom);
            }
        }

        private void BuildXShimmer()
        {
            int width = Math.Max(12, xAssetBounds.Width * 3);
            int height = Math.Max(4, xAssetBounds.Height);
            xShimmer = new Bitmap(width, height, PixelFormat.Format32bppArgb);
            SetBitmapResolution(xShimmer);
            using (var g = Graphics.FromImage(xShimmer))
            {
                g.Clear(Color.Transparent);
                g.SmoothingMode = SmoothingMode.AntiAlias;
                g.TranslateTransform(width / 2f, height / 2f);
                g.RotateTransform(-24f);
                float thickness = Math.Max(3f, Ui.S(4f));
                var band = new RectangleF(-width, -thickness / 2f, width * 2f, thickness);
                Color specular = Ui.Blend(Ui.FluxHighlight, Color.White, .28);
                using (var brush = new LinearGradientBrush(band, Color.FromArgb(0, specular), Color.FromArgb(0, specular), 90f))
                {
                    brush.InterpolationColors = new ColorBlend(3) {
                        Colors = new[] { Color.FromArgb(0, specular), Color.FromArgb(220, specular), Color.FromArgb(0, specular) },
                        Positions = new[] { 0f, .5f, 1f } };
                    g.FillRectangle(brush, band);
                }
            }
        }

        private static byte[] ReadAlphaChannel(Bitmap bitmap)
        {
            int width = bitmap.Width, height = bitmap.Height;
            var area = new Rectangle(0, 0, width, height);
            BitmapData data = bitmap.LockBits(area, ImageLockMode.ReadOnly, PixelFormat.Format32bppArgb);
            try
            {
                int stride = Math.Abs(data.Stride);
                byte[] scan = new byte[stride * height];
                Marshal.Copy(data.Scan0, scan, 0, scan.Length);
                byte[] alpha = new byte[width * height];
                for (int y = 0; y < height; y++)
                    for (int x = 0; x < width; x++)
                        alpha[y * width + x] = scan[y * stride + x * 4 + 3];
                return alpha;
            }
            finally { bitmap.UnlockBits(data); }
        }

        private static void BoxBlurAlpha(byte[] source, byte[] destination, int width, int height, int radius, bool horizontal)
        {
            int divisor = radius * 2 + 1;
            for (int y = 0; y < height; y++)
                for (int x = 0; x < width; x++)
                {
                    int sum = 0;
                    for (int k = -radius; k <= radius; k++)
                    {
                        if (horizontal)
                        {
                            int xx = x + k;
                            if (xx >= 0 && xx < width) sum += source[y * width + xx];
                        }
                        else
                        {
                            int yy = y + k;
                            if (yy >= 0 && yy < height) sum += source[yy * width + x];
                        }
                    }
                    destination[y * width + x] = (byte)(sum / divisor);
                }
        }

        private static Bitmap BuildBloom(Bitmap mask, int radius, Color color)
        {
            int width = mask.Width, height = mask.Height;
            byte[] current = ReadAlphaChannel(mask);
            for (int iteration = 0; iteration < 2; iteration++)
            {
                byte[] horizontal = new byte[current.Length];
                byte[] vertical = new byte[current.Length];
                BoxBlurAlpha(current, horizontal, width, height, radius, true);
                BoxBlurAlpha(horizontal, vertical, width, height, radius, false);
                current = vertical;
            }
            var bloom = new Bitmap(width, height, PixelFormat.Format32bppArgb);
            SetBitmapResolution(bloom);
            var area = new Rectangle(0, 0, width, height);
            BitmapData data = bloom.LockBits(area, ImageLockMode.WriteOnly, PixelFormat.Format32bppArgb);
            try
            {
                int stride = Math.Abs(data.Stride);
                byte[] scan = new byte[stride * height];
                for (int y = 0; y < height; y++)
                    for (int x = 0; x < width; x++)
                    {
                        int alpha = Math.Min(255, (int)Math.Round(current[y * width + x] * 1.55));
                        int offset = y * stride + x * 4;
                        scan[offset] = color.B;
                        scan[offset + 1] = color.G;
                        scan[offset + 2] = color.R;
                        scan[offset + 3] = (byte)alpha;
                    }
                Marshal.Copy(scan, 0, data.Scan0, scan.Length);
            }
            finally { bloom.UnlockBits(data); }
            return bloom;
        }

        private void DrawImageAdjusted(Graphics graphics, Bitmap image, Rectangle destination, float alpha, float brightness)
        {
            if (image == null || destination.Width <= 0 || destination.Height <= 0 || alpha <= .001f) return;
            drawMatrix.Matrix00 = brightness;
            drawMatrix.Matrix11 = brightness;
            drawMatrix.Matrix22 = brightness;
            drawMatrix.Matrix33 = alpha;
            drawAttributes.SetColorMatrix(drawMatrix, ColorMatrixFlag.Default, ColorAdjustType.Bitmap);
            graphics.DrawImage(image, destination, 0, 0, image.Width, image.Height, GraphicsUnit.Pixel, drawAttributes);
        }

        private double ShimmerProgress(double now)
        {
            if (!Motion.AtmosphereEnabled) return -1;
            if (activationShimmerMs >= 0)
            {
                double activationProgress = (now - activationShimmerMs) / 920.0;
                if (activationProgress <= 1.0) return activationProgress;
                activationShimmerMs = -1;
            }
            if (nextShimmerMs < 0)
            {
                nextShimmerMs = now + 6800.0;
                shimmerIntervalMs = 15000.0;
            }
            if (now < nextShimmerMs) return -1;
            double progress = (now - nextShimmerMs) / ShimmerDurationMs;
            if (progress <= 1.0) return progress;
            do
            {
                shimmerCycle++;
                shimmerIntervalMs = 12000.0 + (shimmerCycle % 6) * 1000.0;
                nextShimmerMs += shimmerIntervalMs;
            }
            while (nextShimmerMs + ShimmerDurationMs < now);
            return -1;
        }

        protected override void OnPaint(PaintEventArgs e)
        {
            if (Width <= 0 || Height <= 0) return;
            EnsureCache();
            if (cache == null) return;
            if (Motion.AtmosphereEnabled) Motion.RegisterAtmosphere(this);
            e.Graphics.DrawImage(cache, 0, 0, cache.Width, cache.Height);
            if (Compact || xBody == null || xBloom == null) return;

            double now = NowMilliseconds();
            double activationAmount = activation.Value;
            double hoverAmount = hover.Value;
            // The glyph breathes on the shared atmosphere clock.  Reduced and
            // Static modes hold a still violet X; the surrounding wordmark does not move.
            double breath = Motion.AtmosphereEnabled ? Motion.Breath() : .5;
            double signedBreath = (breath - .5) * 2.0;
            double breathAmplitude = .035 + .085 * activationAmount;
            double breathOffset = signedBreath * breathAmplitude;
            double bloomAmount = .34 + .30 * activationAmount + .08 * hoverAmount + breathOffset;
            bloomAmount = Math.Max(.20, Math.Min(.88, bloomAmount));
            float brightness = (float)Math.Max(.96, Math.Min(1.12,
                1.0 + .035 * activationAmount + .025 * hoverAmount + breathOffset * .35));

            DrawImageAdjusted(e.Graphics, xBloom, xAssetBounds, (float)bloomAmount, 1f);
            DrawImageAdjusted(e.Graphics, xBody, xAssetBounds, 1f, brightness);

            double shimmer = ShimmerProgress(now);
            if (shimmer >= 0.0 && xShimmer != null && xClipRegion != null)
            {
                double envelope = Math.Sin(Math.Max(0.0, Math.Min(1.0, shimmer)) * Math.PI);
                float shimmerAlpha = (float)((.26 + .42 * activationAmount + .06 * hoverAmount) * envelope);
                if (shimmerAlpha > .003f)
                {
                    float travel = xAssetBounds.Width * 2f;
                    float localX = -xShimmer.Width / 2f - xAssetBounds.Width / 2f + (float)shimmer * travel;
                    var state = e.Graphics.Save();
                    e.Graphics.SetClip(xClipRegion, CombineMode.Intersect);
                    DrawImageAdjusted(e.Graphics, xShimmer,
                        new Rectangle((int)Math.Round(xAssetBounds.Left + localX), xAssetBounds.Top, xShimmer.Width, xShimmer.Height),
                        shimmerAlpha, 1f);
                    e.Graphics.Restore(state);
                }
            }
        }
    }
}
