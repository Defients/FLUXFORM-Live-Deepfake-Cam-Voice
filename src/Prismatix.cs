using System;
using System.Collections.Generic;
using System.Drawing;
using System.Drawing.Drawing2D;
using System.Drawing.Imaging;
using System.Globalization;
using System.Windows.Forms;

namespace Fluxform
{
    // PRISMATIX IV — THE LIVING STUDIO presentation primitives.
    //
    // Rendering rules inherited from CORRUPTURE II: no Transparent backgrounds,
    // every control fills its client rectangle first, and geometry is computed
    // from the current size (scaled through Ui.S) rather than accumulated
    // offsets.  Additional PRISMATIX IV rules:
    //   * one selected-tab treatment everywhere (graphite pill, champagne
    //     hairline and a short gold underline);
    //   * cyan is reserved for genuine live signal, crimson for anatomy or an
    //     explicitly labelled fault, gold for the one primary action;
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
        public static readonly Font Wordmark = Ui.DisplayFont("Segoe UI Semibold", 13f, FontStyle.Regular);
        public static readonly Font WordmarkSub = Ui.DisplayFont("Segoe UI", 6.8f, FontStyle.Regular);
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
        public static void PaintPanel(Graphics g, Rectangle bounds, Color parentBack, int radius, int seed, bool raised, bool lit)
        {
            using (var brush = new SolidBrush(parentBack)) g.FillRectangle(brush, bounds);
            if (bounds.Width < 4 || bounds.Height < 4) return;
            g.SmoothingMode = SmoothingMode.AntiAlias;
            var shape = new Rectangle(bounds.X, bounds.Y, bounds.Width - 1, bounds.Height - 1);
            Color fill = HighContrast ? SystemColors.Window : raised ? PanelRaised : Panel;
            using (var path = Ui.Rounded(shape, radius))
            {
                Ui.FillPath(g, path, fill);
                if (!HighContrast)
                {
                    var state = g.Save();
                    g.SetClip(path);
                    Materials.PaintSurface(g, shape, raised ? MaterialKind.CarbonPanel : MaterialKind.Alloy, seed);
                    Materials.PaintAmbient(g, shape, raised);
                    if (shape.Width > 0 && shape.Height > 0)
                        using (var shade = new LinearGradientBrush(shape,
                            Color.FromArgb(9, Ui.Spectral), Color.FromArgb(13, Ui.Ink), 90f))
                            g.FillRectangle(shade, shape);
                    g.Restore(state);
                }
                Ui.StrokePath(g, path, HighContrast ? SystemColors.WindowText : Edge, 1);
                if (lit && !HighContrast)
                {
                    int inset = Math.Max(radius, Ui.S(18));
                    var top = new Rectangle(shape.X + inset, shape.Y, Math.Max(2, shape.Width - inset * 2), 1);
                    using (var pen = new LinearGradientBrush(new Rectangle(top.X, 0, top.Width, 2),
                        Color.FromArgb(0, EdgeLight), Color.FromArgb(0, EdgeLight), 0f))
                    {
                        var blend = new ColorBlend(3) {
                            Colors = new[] { Color.FromArgb(0, EdgeLight), Color.FromArgb(170, EdgeLight), Color.FromArgb(0, EdgeLight) },
                            Positions = new[] { 0f, .5f, 1f } };
                        pen.InterpolationColors = blend;
                        g.FillRectangle(pen, top);
                        g.FillRectangle(pen, new Rectangle(top.X, shape.Bottom, top.Width, 1));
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
                using (var fill = new LinearGradientBrush(bounds, Ui.Blend(PanelRaised, Ui.Gold, .10), Ui.Blend(Panel, Ui.Gold, .04), 90f))
                    g.FillPath(fill, path);
                Ui.StrokePath(g, path, Ui.Blend(Ui.GoldDim, Ui.Gold, .55), 1.1f);
            }
            int underline = Math.Min(bounds.Width / 2, Ui.S(44));
            var bar = new Rectangle(bounds.X + (bounds.Width - underline) / 2, bounds.Bottom + Ui.S(3), underline, Math.Max(2, Ui.S(2)));
            using (var brush = new LinearGradientBrush(new Rectangle(bar.X, bar.Y, bar.Width, bar.Height + 1),
                Color.FromArgb(0, Ui.Gold), Color.FromArgb(0, Ui.Gold), 0f))
            {
                brush.InterpolationColors = new ColorBlend(3) {
                    Colors = new[] { Color.FromArgb(0, Ui.Gold), Ui.Gold, Color.FromArgb(0, Ui.Gold) },
                    Positions = new[] { 0f, .5f, 1f } };
                g.FillRectangle(brush, bar);
            }
        }

        public static void FocusRing(Graphics g, Rectangle bounds)
        {
            using (var halo = new Pen(HighContrast ? SystemColors.Highlight : Ui.WithAlpha(Ui.Cyan, 62), Math.Max(2f, Ui.S(2.6f))))
                g.DrawRectangle(halo, Rectangle.Inflate(bounds, 1, 1));
            using (var pen = new Pen(HighContrast ? SystemColors.Highlight : Ui.WithAlpha(Ui.Cyan, 185), Math.Max(1f, Ui.S(1.2f))))
                g.DrawRectangle(pen, bounds);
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
            Prism.PaintPanel(e.Graphics, ClientRectangle, parent, Radius, Seed, false, Lit);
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
            Prism.PaintPanel(graphics, ClientRectangle, parent, Radius, Seed, false, Lit);
            graphics.Restore(state);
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
        public PrismTabStyle Style = PrismTabStyle.Destination;
        public event EventHandler SelectedIndexChanged;
        public event Action<int> ItemHovered;
        public event Action<int> ItemFocused;
        public bool Stretch;

        public PrismTabs()
        {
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
                Math.Min(Height - Ui.S(8), Style == PrismTabStyle.Chips ? Ui.S(32) : Ui.S(36));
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
                int rowHeight = Ui.S(32), rowGap = Ui.S(6), y = Math.Max(0, Ui.S(5));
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
            for (int i = 0; i < items.Count; i++)
            {
                int w = ItemWidth(items[i]);
                bounds.Add(new Rectangle(x, top, w, height));
                x += w + gap;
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
            return rows * Ui.S(32) + (rows - 1) * Ui.S(6) + Ui.S(10);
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
                else if (isHot)
                    using (var path = Ui.Rounded(r, Math.Max(4, r.Height / 4)))
                        Ui.FillPath(g, path, Ui.Blend(BackColor, Ui.Spectral, .05));
                Color fore = Prism.HighContrast ? (isSelected ? SystemColors.HighlightText : SystemColors.ControlText) :
                    isSelected ? Ui.Gold : isHot ? Prism.Text : Ui.Blend(Ui.Muted, Prism.Text, .25);
                var item = items[i];
                int x = r.X + (Style == PrismTabStyle.Chips ? Ui.S(14) : Ui.S(22));
                int contentWidth = ItemWidth(item) - (Style == PrismTabStyle.Chips ? Ui.S(28) : Ui.S(44));
                x = r.X + Math.Max(Ui.S(6), (r.Width - contentWidth) / 2);
                if (item.Icon != FluxIcon.None)
                {
                    int icon = Ui.S(18);
                    FluxIcons.Draw(g, item.Icon, new Rectangle(x, r.Y + (r.Height - icon) / 2, icon, icon), fore, Math.Max(1.5f, Ui.S(1.5f)));
                    x += icon + Ui.S(8);
                }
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
        private System.Windows.Forms.Timer spinnerClock;
        public bool Framed = true;

        public StatusChip()
        {
            SetStyle(ControlStyles.UserPaint | ControlStyles.AllPaintingInWmPaint |
                ControlStyles.OptimizedDoubleBuffer | ControlStyles.ResizeRedraw, true);
            BackColor = Ui.Void;
            Font = Ui.BodyStrong;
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

        // The busy spinner only turns while the chip is visible and continuous
        // motion is allowed; reduced/static motion draws a still arc.
        private void SyncSpinner()
        {
            bool run = tone == PrismTone.Busy && Visible && Motion.AtmosphereEnabled && !IsDisposed;
            if (run && spinnerClock == null)
            {
                spinnerClock = new System.Windows.Forms.Timer { Interval = 40 };
                spinnerClock.Tick += (s, e) => { spinnerAngle = (spinnerAngle + 12) % 360; Invalidate(); };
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
                case PrismTone.Busy: return Ui.Gold;
                case PrismTone.Warning: return Ui.Warning;
                case PrismTone.Fault: return Ui.Error;
                default: return Ui.Muted;
            }
        }

        public int PreferredWidthFor(string text)
        {
            return TextRenderer.MeasureText(text ?? "", Font).Width + Ui.S(Framed ? 40 : 22);
        }

        protected override void OnTextChanged(EventArgs e) { Invalidate(); base.OnTextChanged(e); }

        protected override void OnPaint(PaintEventArgs e)
        {
            var g = e.Graphics;
            using (var brush = new SolidBrush(BackColor)) g.FillRectangle(brush, ClientRectangle);
            g.SmoothingMode = SmoothingMode.AntiAlias;
            Color color = ToneColor(tone);
            var frame = new Rectangle(0, 0, Width - 1, Height - 1);
            if (Framed)
                using (var path = Ui.Rounded(frame, Math.Max(4, Height / 3)))
                {
                    Ui.FillPath(g, path, Ui.Blend(Ui.Ink, color, tone == PrismTone.Idle ? .04 : .09));
                    Ui.StrokePath(g, path, Ui.Blend(Prism.Edge, color, tone == PrismTone.Idle ? .1 : .35), 1);
                }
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
                Toggle.Size = new Size(Ui.S(48), Ui.S(28));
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
            int plateW = Ui.S(62), plateH = Ui.S(34);
            if (CompactMetrics)
            {
                var chevron = ChevronBounds();
                return new Rectangle(chevron.X - Ui.S(7) - plateW,
                    Math.Max(Ui.S(3), (Height - plateH) / 2), plateW, plateH);
            }
            return new Rectangle(Width - Ui.S(12) - plateW,
                Math.Max(Ui.S(4), Height - Ui.S(10) - plateH), plateW, plateH);
        }

        protected override void OnLayout(LayoutEventArgs e)
        {
            base.OnLayout(e);
            if (Toggle != null)
            {
                var plate = TogglePlateBounds();
                Toggle.BackColor = ToggleWellColor();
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
            using (var brush = new SolidBrush(BackColor)) g.FillRectangle(brush, ClientRectangle);
            if (Width < 8 || Height < 8) return;
            g.SmoothingMode = SmoothingMode.AntiAlias;
            g.PixelOffsetMode = PixelOffsetMode.HighQuality;

            double hoverAmount = motion.HoverValue;
            double pressAmount = motion.PressValue;
            double selectAmount = motion.SelectValue;
            bool active = ActiveEmphasis();
            Color accent = AccentColor();
            if (!Enabled) accent = Ui.Faint;
            var frame = new Rectangle(0, 0, Width - 1, Height - 1);

            using (var path = Ui.Rounded(frame, Ui.S(12)))
            {
                if (Prism.HighContrast)
                {
                    Ui.FillPath(g, path, Enabled ? SystemColors.Control : SystemColors.ControlLight);
                }
                else
                {
                    var state = g.Save();
                    g.SetClip(path);
                    Materials.PaintSurface(g, frame, MaterialKind.CarbonPanel, 311 + (int)kind * 19);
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

        private void PaintToggleWell(Graphics g, Color accent, double hoverAmount)
        {
            if (Toggle == null) return;
            var plate = TogglePlateBounds();
            using (var path = Ui.Rounded(plate, plate.Height / 2))
            {
                Ui.FillPath(g, path, ToggleWellColor());
                Color edge = !Toggle.Enabled ? Ui.Blend(Prism.Edge, Ui.Ink, .18) :
                    Ui.Blend(Prism.Edge, accent, Toggle.Checked ? .38 : .10 + .12 * hoverAmount);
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
            bool occupied, bool active, bool missing, bool voiceManaged, bool pending)
        {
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
            using (var brush = new SolidBrush(BackColor)) g.FillRectangle(brush, ClientRectangle);
            g.SmoothingMode = SmoothingMode.AntiAlias;
            var frame = new Rectangle(1, 1, Math.Max(1, Width - 3), Math.Max(1, Height - 3));
            Color fill = !Occupied ? Ui.Blend(Prism.Panel, Ui.Carbon, .45) :
                Active ? Ui.Blend(Prism.PanelRaised, Ui.Cyan, .10) :
                Missing ? Ui.Blend(Prism.PanelRaised, Ui.Warning, .08) : Prism.PanelRaised;
            Color edge = Active ? Ui.Cyan : Missing ? Ui.Warning : hover || Focused ? Ui.Blend(Prism.Edge, Ui.Gold, .45) : Prism.Edge;
            if (pressed) fill = Ui.Blend(fill, Ui.Ink, .18);
            if (SystemInformation.HighContrast)
            {
                fill = Active ? SystemColors.Highlight : SystemColors.Control;
                edge = SystemColors.ControlText;
            }
            using (var path = Ui.Rounded(frame, Ui.S(8)))
            {
                Ui.FillPath(g, path, fill);
                Ui.StrokePath(g, path, edge, Active ? 1.6f : 1f);
            }
            if (Active)
                using (var brush = new SolidBrush(Ui.Cyan))
                    g.FillRectangle(brush, frame.X + Ui.S(8), frame.Y, Math.Max(Ui.S(18), frame.Width - Ui.S(16)), Math.Max(2, Ui.S(2)));

            int slotSize = Ui.S(22);
            var slotRect = new Rectangle(frame.X + Ui.S(7), frame.Y + Ui.S(7), slotSize, slotSize);
            using (var path = Ui.Rounded(slotRect, Ui.S(5)))
            {
                Ui.FillPath(g, path, Active ? Ui.Cyan : Ui.Blend(Prism.Panel, Ui.Gold, Occupied ? .16 : .07));
                Ui.StrokePath(g, path, Ui.Blend(edge, Prism.Panel, .25), 1f);
            }
            Color slotColor = SystemInformation.HighContrast ? (Active ? SystemColors.HighlightText : SystemColors.ControlText) :
                Active ? Ui.Ink : Occupied ? Ui.Gold : Ui.Muted;
            TextRenderer.DrawText(g, Slot.ToString(System.Globalization.CultureInfo.InvariantCulture), Ui.SmallStrong, slotRect, slotColor,
                TextFormatFlags.HorizontalCenter | TextFormatFlags.VerticalCenter | TextFormatFlags.NoPrefix);
            int textLeft = slotRect.Right + Ui.S(7);
            int textReserve = (VoiceManaged ? Ui.S(19) : 0) + (Pending ? Ui.S(14) : 0);
            int textWidth = Math.Max(8, frame.Right - textLeft - Ui.S(6) - textReserve);
            Color titleColor = SystemInformation.HighContrast ? (Active ? SystemColors.HighlightText : SystemColors.ControlText) :
                !Occupied ? Ui.Faint : Missing ? Ui.Warning : Prism.Text;
            TextRenderer.DrawText(g, Title, Ui.SmallStrong, new Rectangle(textLeft, frame.Y + Ui.S(5), textWidth, Ui.S(20)), titleColor,
                TextFormatFlags.Left | TextFormatFlags.VerticalCenter | TextFormatFlags.NoPrefix | TextFormatFlags.EndEllipsis);
            Color detailColor = SystemInformation.HighContrast ? (Active ? SystemColors.HighlightText : SystemColors.ControlText) :
                Missing ? Ui.Warning : VoiceManaged ? Ui.Cyan : Ui.Muted;
            TextRenderer.DrawText(g, Detail, Ui.Small, new Rectangle(textLeft, frame.Y + Ui.S(25), textWidth, Math.Max(Ui.S(14), frame.Bottom - frame.Y - Ui.S(27))), detailColor,
                TextFormatFlags.Left | TextFormatFlags.VerticalCenter | TextFormatFlags.NoPrefix | TextFormatFlags.EndEllipsis);
            if (VoiceManaged)
            {
                int icon = Ui.S(13);
                FluxIcons.Draw(g, FluxIcon.Microphone, new Rectangle(frame.Right - icon - Ui.S(6), frame.Y + Ui.S(6), icon, icon), Ui.Cyan, Math.Max(1.2f, Ui.S(1.2f)));
            }
            if (Pending)
                TextRenderer.DrawText(g, "…", Ui.SmallStrong, new Rectangle(frame.Right - Ui.S(18), frame.Bottom - Ui.S(20), Ui.S(14), Ui.S(16)), Ui.Gold,
                    TextFormatFlags.HorizontalCenter | TextFormatFlags.VerticalCenter | TextFormatFlags.NoPrefix);
            if (Focused) Prism.FocusRing(g, new Rectangle(frame.X + 1, frame.Y + 1, frame.Width - 2, frame.Height - 2));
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
        public bool Active, Chosen, Invalid;
        public Func<Size, Image> ImageProvider;
        public string Initials = "";
        private bool hover, menuHover;
        public event EventHandler Chosen2;     // selected (click or keyboard focus) — browsing only
        public event EventHandler Invoked;     // explicit activation (click or Enter)
        public event EventHandler MenuRequested;

        public PortraitCard()
        {
            SetStyle(ControlStyles.UserPaint | ControlStyles.AllPaintingInWmPaint |
                ControlStyles.OptimizedDoubleBuffer | ControlStyles.ResizeRedraw | ControlStyles.Selectable, true);
            TabStop = true;
            BackColor = Ui.Void;
            Cursor = Cursors.Hand;
            AccessibleRole = AccessibleRole.ListItem;
        }

        private Rectangle MenuBounds()
        {
            int size = Ui.S(30);
            return new Rectangle(Width - size - Ui.S(10), Height - Ui.S(46) + (Ui.S(46) - size) / 2 - Ui.S(2), size, size);
        }

        protected override void OnMouseMove(MouseEventArgs e)
        {
            bool overMenu = MenuBounds().Contains(e.Location);
            if (overMenu != menuHover) { menuHover = overMenu; Invalidate(); }
            base.OnMouseMove(e);
        }

        protected override void OnMouseEnter(EventArgs e) { hover = true; Invalidate(); base.OnMouseEnter(e); }
        protected override void OnMouseLeave(EventArgs e) { hover = menuHover = false; Invalidate(); base.OnMouseLeave(e); }
        protected override void OnGotFocus(EventArgs e) { Invalidate(); Raise(Chosen2); base.OnGotFocus(e); }
        protected override void OnLostFocus(EventArgs e) { Invalidate(); base.OnLostFocus(e); }

        private void Raise(EventHandler handler) { if (handler != null) handler(this, EventArgs.Empty); }

        protected override void OnMouseUp(MouseEventArgs e)
        {
            if (e.Button == MouseButtons.Right || e.Button == MouseButtons.Left && MenuBounds().Contains(e.Location))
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
            return key == Keys.Apps || base.IsInputKey(keyData);
        }

        protected override void OnKeyDown(KeyEventArgs e)
        {
            if (e.KeyCode == Keys.Apps || e.KeyCode == Keys.F10 && e.Shift) { Raise(MenuRequested); e.Handled = true; }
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
            int footer = Ui.S(46);
            using (var path = Ui.Rounded(frame, radius))
            {
                Ui.FillPath(g, path, Prism.Panel);
                var state = g.Save();
                g.SetClip(path);
                var art = new Rectangle(frame.X, frame.Y, frame.Width, frame.Height - footer);
                Image image = ImageProvider == null ? null : ImageProvider(art.Size);
                if (image != null)
                {
                    // Portrait crop: fill the art area, favour the upper face.
                    double scale = Math.Max(art.Width / (double)image.Width, art.Height / (double)image.Height);
                    int w = (int)Math.Ceiling(image.Width * scale), h = (int)Math.Ceiling(image.Height * scale);
                    int x = art.X + (art.Width - w) / 2, y = art.Y + Math.Min(0, (art.Height - h) / 3);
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
                var foot = new Rectangle(frame.X, frame.Bottom - footer, frame.Width, footer);
                using (var brush = new LinearGradientBrush(new Rectangle(foot.X, foot.Y - Ui.S(20), foot.Width, footer + Ui.S(20)),
                    Color.FromArgb(0, Prism.Panel), Color.FromArgb(242, Prism.Panel), 90f))
                    g.FillRectangle(brush, new Rectangle(foot.X, foot.Y - Ui.S(20), foot.Width, footer + Ui.S(20)));
                g.Restore(state);
                Color stroke = Active ? Ui.Blend(Ui.GoldDim, Ui.Gold, .72) : Chosen ? Ui.Blend(Ui.Gold, Prism.Text, .35) : hover ? Ui.Blend(Prism.Edge, Prism.Text, .25) : Prism.Edge;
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
            int nameTop = frame.Bottom - footer + (hasBadge ? Ui.S(3) : Ui.S(10));
            TextRenderer.DrawText(g, Title, Prism.Name, new Rectangle(textLeft, nameTop, Math.Max(1, textRight - textLeft), Ui.S(24)),
                Invalid ? Ui.Error : Prism.Text, TextFormatFlags.Left | TextFormatFlags.NoPrefix | TextFormatFlags.EndEllipsis);
            if (hasBadge)
            {
                Color tone = StatusChip.ToneColor(BadgeTone);
                int dot = Ui.S(8);
                int by = nameTop + Ui.S(26);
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
            var menu = MenuBounds();
            if (menuHover)
                using (var path = Ui.Rounded(menu, Ui.S(6)))
                    Ui.FillPath(g, path, Ui.Blend(Prism.Panel, Ui.Spectral, .08));
            FluxIcons.Draw(g, FluxIcon.More, Rectangle.Inflate(menu, -Ui.S(6), -Ui.S(6)), menuHover ? Ui.Gold : Prism.Quiet);
            if (Focused) Prism.FocusRing(g, Rectangle.Inflate(frame, -Ui.S(4), -Ui.S(4)));
        }
    }

    // ---------------- audio ----------------

    // Two measured RMS envelopes (microphone and converted voice) on a dBFS
    // graticule.  Telemetry provides per-block RMS levels only, so this is a
    // level history — never a synthesized waveform.  Silence renders as a
    // floor line; an idle engine renders an explicit idle state.
    internal sealed class LevelHistory : Control
    {
        private const double FloorDb = -60.0;
        private readonly double[] input, output;
        private int head, count;
        private bool active;
        public string IdleText = "Conversion stopped — no signal is measured";

        public LevelHistory(int capacity)
        {
            input = new double[Math.Max(32, capacity)];
            output = new double[input.Length];
            SetStyle(ControlStyles.UserPaint | ControlStyles.AllPaintingInWmPaint |
                ControlStyles.OptimizedDoubleBuffer | ControlStyles.ResizeRedraw, true);
            BackColor = Ui.Ink;
            AccessibleRole = AccessibleRole.Graphic;
            AccessibleName = "Microphone and converted voice level history";
        }

        public void Push(double inputDb, double outputDb)
        {
            input[head] = Clamp(inputDb);
            output[head] = Clamp(outputDb);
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
            var g = e.Graphics;
            using (var brush = new SolidBrush(BackColor)) g.FillRectangle(brush, ClientRectangle);
            g.SmoothingMode = SmoothingMode.AntiAlias;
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
            if (!active || count < 2)
            {
                TextRenderer.DrawText(g, active ? "Waiting for the first measured block…" : IdleText, Ui.Small, plot, Ui.Faint,
                    TextFormatFlags.HorizontalCenter | TextFormatFlags.VerticalCenter | TextFormatFlags.NoPrefix | TextFormatFlags.WordBreak);
                return;
            }
            DrawSeries(g, plot, output, Ui.Rupture);
            DrawSeries(g, plot, input, Ui.Cyan);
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
            int icon = Ui.S(18);
            FluxIcons.Draw(g, Icon, new Rectangle(Ui.S(10), (Height - icon) / 2, icon, icon), Prism.Quiet);
            int label = Ui.S(150);
            TextRenderer.DrawText(g, Caption, Ui.Body, new Rectangle(Ui.S(38), 0, label - Ui.S(40), Height), Prism.Text,
                TextFormatFlags.VerticalCenter | TextFormatFlags.Left | TextFormatFlags.NoPrefix | TextFormatFlags.EndEllipsis);
            int readout = Ui.S(70);
            var bar = new Rectangle(label, (Height - Ui.S(14)) / 2, Math.Max(10, Width - label - readout - Ui.S(10)), Ui.S(14));
            int segments = Math.Max(10, bar.Width / Ui.S(7));
            double seg = bar.Width / (double)segments;
            double level = active ? Math.Max(0, Math.Min(1, (displayDb + 60) / 60.0)) : 0;
            g.SmoothingMode = SmoothingMode.AntiAlias;
            for (int i = 0; i < segments; i++)
            {
                double t = (i + .5) / segments;
                bool lit = t <= level;
                Color color = t > .9 ? Ui.Error : t > .75 ? Ui.Gold : fill;
                Color paint = lit ? color : active ? Ui.Blend(BackColor, color, .075) : Ui.Blend(BackColor, Ui.Muted, .035);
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
    internal sealed class BrandMark : Control
    {
        private Bitmap cache;
        private string subline = "REAL-TIME IDENTITY STUDIO";

        public BrandMark()
        {
            SetStyle(ControlStyles.UserPaint | ControlStyles.AllPaintingInWmPaint |
                ControlStyles.OptimizedDoubleBuffer | ControlStyles.ResizeRedraw, true);
            BackColor = Ui.Void;
            AccessibleRole = AccessibleRole.Graphic;
            AccessibleName = "FLUXFORM";
        }

        public string Subline
        {
            get { return subline; }
            set { if (subline != value) { subline = value; Drop(); Invalidate(); } }
        }

        public bool Compact;

        public int PreferredWidth()
        {
            int mark = Ui.S(40);
            if (Compact) return mark + Ui.S(10);
            int word = DisplayText.Measure("FLUXFORM", Prism.Wordmark, Ui.S(5));
            int sub = DisplayText.Measure(subline, Prism.WordmarkSub, Ui.S(2));
            return mark + Ui.S(26) + Math.Max(word, sub) + Ui.S(12);
        }

        private void Drop() { if (cache != null) { cache.Dispose(); cache = null; } }

        protected override void OnResize(EventArgs e) { Drop(); base.OnResize(e); }

        protected override void Dispose(bool disposing) { if (disposing) Drop(); base.Dispose(disposing); }

        protected override void OnPaint(PaintEventArgs e)
        {
            if (Width <= 0 || Height <= 0) return;
            if (cache == null)
            {
                cache = new Bitmap(Width, Height, PixelFormat.Format32bppPArgb);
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
                        DisplayText.Draw(g, "FLUXFORM", Prism.Wordmark, new Rectangle(x, Height / 2 - Ui.S(19), Width - x, Ui.S(24)), Prism.Warm, Ui.S(5), false);
                        DisplayText.Draw(g, subline, Prism.WordmarkSub, new Rectangle(x + 1, Height / 2 + Ui.S(5), Width - x, Ui.S(14)), Ui.Muted, Ui.S(2), false);
                    }
                }
            }
            e.Graphics.DrawImageUnscaled(cache, 0, 0);
        }
    }
}
