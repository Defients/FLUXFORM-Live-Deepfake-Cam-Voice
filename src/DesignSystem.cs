using System;
using System.Collections.Generic;
using System.Drawing;
using System.Drawing.Drawing2D;
using System.Drawing.Text;
using System.Globalization;
using System.IO;
using System.Linq;
using System.Reflection;
using System.Text.RegularExpressions;
using System.Windows.Forms;

namespace Fluxform
{
    // CORRUPTURE II design tokens — LUXTRIX revision.  Every component in this
    // file observes three rendering rules that eliminate the artifact class
    // seen in the first PRISMATIX pass:
    //   1. No control ever uses BackColor Transparent.  Transparent composition
    //      in WinForms samples the parent's BackColor rather than its custom-
    //      painted pixels, which produced ghost copies and mismatched regions.
    //   2. Every custom control fills its entire client rectangle before
    //      drawing foreground geometry, so nothing depends on erasure order.
    //   3. Interactive geometry is computed from real measurements in OnLayout
    //      with no overlap by construction.
    internal static class Ui
    {
        // PRISMATIX IV layout scale.  The process is system-DPI aware, so point
        // fonts already follow the real display scale while pixel constants do
        // not.  S() converts a 96-DPI layout constant to device pixels.  The
        // optional FLUXFORM_UI_SCALE factor is a labelled *simulation* used for
        // compact-window/DPI layout evidence on 100% displays; it multiplies
        // both the layout constants and the font point sizes.
        public static readonly float SimulatedScale = ReadSimulatedScale();
        public static readonly float DeviceScale = ReadDeviceScale();
        public static readonly float Scale = DeviceScale * SimulatedScale;
        public static bool ScaleSimulated { get { return Math.Abs(SimulatedScale - 1f) > .001f; } }

        public static int S(int pixels) { return (int)Math.Round(pixels * Scale); }
        public static float S(float pixels) { return pixels * Scale; }

        private static float ReadSimulatedScale()
        {
            string text = Environment.GetEnvironmentVariable("FLUXFORM_UI_SCALE");
            float value;
            if (string.IsNullOrWhiteSpace(text) || !float.TryParse(text, NumberStyles.Float, CultureInfo.InvariantCulture, out value))
                return 1f;
            return Math.Max(1f, Math.Min(2.5f, value));
        }

        private static float ReadDeviceScale()
        {
            try
            {
                using (var graphics = Graphics.FromHwnd(IntPtr.Zero))
                    return Math.Max(1f, graphics.DpiX / 96f);
            }
            catch (Exception) { return 1f; }
        }

        // Creature Display is a private process font, not a machine install.  Both
        // registrations are deliberate: PrivateFontCollection serves GDI+, while
        // AddFontMemResourceEx lets the GDI TextRenderer path used by WinForms
        // resolve the same family.  The allocation intentionally lives for the
        // process lifetime because AddMemoryFont does not copy the font bytes.
        private static class CreatureFonts
        {
            private static readonly object Sync = new object();
            private static bool attempted;
            private static FontFamily family;
            private static PrivateFontCollection collection;
            private static IntPtr memory;
            private static IntPtr gdiHandle;

            [System.Runtime.InteropServices.DllImport("gdi32.dll")]
            private static extern IntPtr AddFontMemResourceEx(IntPtr pbFont, uint cbFont, IntPtr pdv, ref uint pcFonts);

            public static FontFamily Family
            {
                get
                {
                    EnsureLoaded();
                    return family;
                }
            }

            private static void EnsureLoaded()
            {
                if (attempted) return;
                lock (Sync)
                {
                    if (attempted) return;
                    attempted = true;
                    try
                    {
                        byte[] bytes = ReadFontBytes();
                        if (bytes == null || bytes.Length == 0) return;
                        memory = System.Runtime.InteropServices.Marshal.AllocCoTaskMem(bytes.Length);
                        System.Runtime.InteropServices.Marshal.Copy(bytes, 0, memory, bytes.Length);
                        uint count = 0;
                        gdiHandle = AddFontMemResourceEx(memory, (uint)bytes.Length, IntPtr.Zero, ref count);
                        collection = new PrivateFontCollection();
                        collection.AddMemoryFont(memory, bytes.Length);
                        if (gdiHandle != IntPtr.Zero && count != 0 && collection.Families.Length != 0)
                            family = collection.Families[0];
                    }
                    catch (Exception)
                    {
                        family = null;
                    }
                }
            }

            private static byte[] ReadFontBytes()
            {
                try
                {
                    Stream resource = Assembly.GetExecutingAssembly().GetManifestResourceStream("Fluxform.Resources.creature.ttf");
                    if (resource != null)
                        using (resource)
                        using (var copy = new MemoryStream())
                        {
                            resource.CopyTo(copy);
                            return copy.ToArray();
                        }
                }
                catch (Exception) { }
                try
                {
                    string path = Path.Combine(AppDomain.CurrentDomain.BaseDirectory, "assets", "fonts", "creature.ttf");
                    if (File.Exists(path)) return File.ReadAllBytes(path);
                }
                catch (Exception) { }
                return null;
            }
        }

        private static Font F(string family, float points, FontStyle style)
        {
            return new Font(family, points * SimulatedScale, style, GraphicsUnit.Point);
        }

        // BLACK AMETHYST typography boundary: display roles outside the
        // wordmark use the legible existing UI families.  Creature Display is
        // reserved for the official FLUXFORM wordmark treatment only.
        public static Font DisplayFont(string fallbackFamily, float points, FontStyle fallbackStyle)
        {
            return F(fallbackFamily, points, fallbackStyle);
        }

        // Official wordmark factory.  Creature Display ships only in Regular;
        // it is already a display-weight face.  If loading fails, the prior
        // Segoe fallback preserves a usable header rather than failing chrome.
        public static Font BrandDisplayFont(string fallbackFamily, float points, FontStyle fallbackStyle)
        {
            FontFamily creature = CreatureFonts.Family;
            if (creature != null)
                return new Font(creature, points * SimulatedScale, FontStyle.Regular, GraphicsUnit.Point);
            return F(fallbackFamily, points, fallbackStyle);
        }

        // PRISMATIX IX — BLACK AMETHYST semantic foundation.  The neutral axis
        // is deep violet-black mineral rather than warm graphite: controlled
        // panel elevation, amethyst action accents, operational teal, retained
        // amber/error semantics and no champagne-metal control vocabulary.
        // Legacy token names such as Gold remain only to avoid a disruptive
        // cross-tree rename; their values are the Black Amethyst tokens.
        // Elevation levels:
        //   L0 Void       — foundational shell
        //   L1 Obsidian   — primary workspace surfaces
        //   L2 Alloy/Carbon — structural surfaces and standard interactive areas
        //   L3 ScarGlass  — elevated inspectors, selected objects, dialogs
        //   L4            — floating overlays (rendered as deepest scar glass)
        public static readonly Color Void = Color.FromArgb(12, 9, 18);          // #0C0912 Black Amethyst window foundation
        public static readonly Color Obsidian = Color.FromArgb(21, 16, 30);    // #15101E primary panel surface
        public static readonly Color Alloy = Color.FromArgb(24, 18, 34);       // quiet blackened plum structure
        public static readonly Color Carbon = Color.FromArgb(33, 24, 45);      // #21182D raised interactive surface
        public static readonly Color CarbonRaised = Color.FromArgb(45, 33, 62);
        public static readonly Color ScarGlass = Color.FromArgb(42, 31, 58);   // elevated black-amethyst glass
        public static readonly Color ScarDeep = Color.FromArgb(28, 21, 40);    // scar glass recessed depth
        // Structure is a panel seam, not the sole boundary of an interactive
        // control.  Interactive edges (slider wells, focus, buttons) carry
        // their own higher-contrast strokes.  Measured 2026-12-07 against
        // Carbon #211F2B: Structure ≈ 2.4:1, recorded as a seam exception.
        public static readonly Color Structure = Color.FromArgb(57, 43, 77);   // #392B4D decorative panel separation
        public static readonly Color StructureSoft = Color.FromArgb(43, 32, 60);
        public static readonly Color Gold = Color.FromArgb(148, 86, 232);      // #9456E8 amethyst action accent (legacy token name)
        // GoldDim is meaningful highlight text and focus emphasis.  #C6A0FF is
        // high-contrast on Scar Glass, the lightest common surface it is drawn on.
        public static readonly Color GoldDim = Color.FromArgb(198, 160, 255);  // #C6A0FF fine highlight (legacy token name)
        public static readonly Color Cyan = Color.FromArgb(104, 201, 211);    // #68C9D3 operational cyan
        public static readonly Color CyanDim = Color.FromArgb(44, 100, 108);
        public static readonly Color Corruption = Color.FromArgb(148, 86, 232);  // #9456E8 amethyst identity accent
        public static readonly Color Rupture = Color.FromArgb(198, 160, 255);  // #C6A0FF violet text
        public static readonly Color FluxViolet = Color.FromArgb(148, 86, 232);
        public static readonly Color FluxHighlight = Color.FromArgb(198, 160, 255);
        public static readonly Color FluxDepth = Color.FromArgb(91, 42, 174);
        public static readonly Color FluxBloom = Color.FromArgb(148, 86, 232);
        public static readonly Color Spectral = Color.FromArgb(240, 234, 248); // #F0EAF8 primary text
        public static readonly Color Muted = Color.FromArgb(163, 154, 175);    // #A39AAF secondary text
        // Faint is the quietest color still allowed for meaningful text.
        // #9E96AA is ≥4.5:1 on Scar Glass.  Do not use it for disabled-only
        // decoration; Decor is the resting non-text chrome color.
        public static readonly Color Faint = Color.FromArgb(158, 150, 170);
        public static readonly Color Decor = Color.FromArgb(132, 124, 148);
        public static readonly Color Success = Color.FromArgb(84, 214, 176);
        public static readonly Color Warning = Color.FromArgb(233, 174, 98);   // #E9AE62 amber — pending/warning, distinct from the amethyst primary
        public static readonly Color Error = Color.FromArgb(239, 113, 136);
        // SPECTRIX anatomical influence crimson — a semantic editor-inspection
        // accent distinct from destructive/error chrome while remaining inside
        // the violet-red semantic family.
        public static readonly Color SpectrixCrimson = Color.FromArgb(224, 91, 121);  // #E05B79 spectral crimson
        public static readonly Color Ink = Color.FromArgb(7, 7, 11);

        // Typography scale.  Creature Display is reserved for the official
        // wordmark/subtitle only; headings, tabs, actions and inputs use the
        // legible UI faces below.  Consolas is reserved for genuinely technical
        // readouts (hex masks, telemetry numerics).  Supporting text stays
        // within one step of body so density never drops back to an 8 pt
        // engineering label.
        public static readonly Font Brand = DisplayFont("Segoe UI", 17f, FontStyle.Bold);          // product wordmark
        public static readonly Font BrandSub = DisplayFont("Segoe UI", 8.2f, FontStyle.Bold);      // decorative signature
        public static readonly Font Heading = DisplayFont("Segoe UI Semibold", 15f, FontStyle.Regular); // destination title
        public static readonly Font Section = DisplayFont("Segoe UI Semibold", 10.5f, FontStyle.Regular); // legacy compact section heading
        public static readonly Font SectionLarge = DisplayFont("Segoe UI Semibold", 11.6f, FontStyle.Regular); // centered inspector section heading
        public static readonly Font Subhead = DisplayFont("Segoe UI Semibold", 11f, FontStyle.Regular);   // subsection
        public static readonly Font DialogTitle = DisplayFont("Segoe UI Semibold", 12f, FontStyle.Regular);
        public static readonly Font Button = F("Segoe UI", 9.5f, FontStyle.Regular);
        public static readonly Font ButtonSmall = F("Segoe UI", 9f, FontStyle.Regular);
        public static readonly Font Tab = DisplayFont("Segoe UI", 9.5f, FontStyle.Regular);
        public static readonly Font TabStrong = DisplayFont("Segoe UI Semibold", 9.5f, FontStyle.Regular);
        public static readonly Font InputLarge = F("Segoe UI", 15f, FontStyle.Regular);
        public static readonly Font Body = F("Segoe UI", 9.75f, FontStyle.Regular);                 // primary body
        public static readonly Font BodyStrong = F("Segoe UI Semibold", 9.75f, FontStyle.Regular);
        public static readonly Font SettingsNavText = F("Bahnschrift SemiCondensed", 12f, FontStyle.Bold);
        public static readonly Font NavText = DisplayFont("Segoe UI Semibold", 10.5f, FontStyle.Regular);
        public static readonly Font Small = F("Segoe UI", 9.15f, FontStyle.Regular);                // supporting text
        public static readonly Font SmallStrong = F("Segoe UI Semibold", 9.15f, FontStyle.Regular); // control label
        public static readonly Font Mono = F("Consolas", 9.25f, FontStyle.Regular);                 // numeric value
        public static readonly Font MonoSmall = F("Consolas", 8.75f, FontStyle.Regular);            // technical metadata
        public static readonly Font Value = F("Segoe UI", 10f, FontStyle.Regular);

        public const int Space1 = 4;
        public const int Space2 = 8;
        public const int Space3 = 12;
        public const int Space4 = 16;
        public const int Space5 = 24;
        public const int Space6 = 32;
        public const int ControlHeight = 32;
        public const int Radius = 7;

        public static GraphicsPath Rounded(Rectangle bounds, int radius)
        {
            var path = new GraphicsPath();
            if (radius <= 0 || bounds.Width <= 0 || bounds.Height <= 0)
            {
                path.AddRectangle(bounds);
                return path;
            }
            int d = Math.Min(Math.Min(bounds.Width, bounds.Height), radius * 2);
            path.AddArc(bounds.Left, bounds.Top, d, d, 180, 90);
            path.AddArc(bounds.Right - d, bounds.Top, d, d, 270, 90);
            path.AddArc(bounds.Right - d, bounds.Bottom - d, d, d, 0, 90);
            path.AddArc(bounds.Left, bounds.Bottom - d, d, d, 90, 90);
            path.CloseFigure();
            return path;
        }

        // CORRUPTURE panels use one restrained angular cut rather than rounded
        // decoration everywhere.  This path is used for important containers.
        public static GraphicsPath CutPanel(Rectangle bounds, int cut)
        {
            var path = new GraphicsPath();
            cut = Math.Min(cut, Math.Min(bounds.Width, bounds.Height) / 3);
            path.AddLine(bounds.Left, bounds.Top, bounds.Right - cut, bounds.Top);
            path.AddLine(bounds.Right, bounds.Top + cut, bounds.Right, bounds.Bottom);
            path.AddLine(bounds.Right, bounds.Bottom, bounds.Left + cut, bounds.Bottom);
            path.AddLine(bounds.Left, bounds.Bottom - cut, bounds.Left, bounds.Top);
            path.CloseFigure();
            return path;
        }

        public static void FillPath(Graphics graphics, GraphicsPath path, Color color)
        {
            using (var brush = new SolidBrush(color)) graphics.FillPath(brush, path);
            Materials.PaintBasicFillTexture(graphics, path, color);
        }

        public static void StrokePath(Graphics graphics, GraphicsPath path, Color color, float width)
        {
            using (var pen = new Pen(color, width)) graphics.DrawPath(pen, path);
        }

        public static Color WithAlpha(Color color, int alpha)
        {
            return Color.FromArgb(Math.Max(0, Math.Min(255, alpha)), color.R, color.G, color.B);
        }

        // Pre-blended opaque equivalent of an alpha overlay on a known surface.
        // Custom controls must use this instead of translucent fills wherever
        // the underlying surface is fixed, so no composition depends on what
        // was previously painted underneath.
        public static Color On(Color surface, Color overlay, double amount)
        {
            return Blend(surface, overlay, amount);
        }

        public static Color Blend(Color a, Color b, double amount)
        {
            amount = Math.Max(0, Math.Min(1, amount));
            return Color.FromArgb(
                (int)(a.R + (b.R - a.R) * amount),
                (int)(a.G + (b.G - a.G) * amount),
                (int)(a.B + (b.B - a.B) * amount));
        }

        public static string FormatNumber(double value, int precision)
        {
            return value.ToString("F" + precision, CultureInfo.InvariantCulture);
        }

        // ---- shared dark rendering for native menu strips and tooltips ----

        internal sealed class MenuColors : ProfessionalColorTable
        {
            public override Color MenuBorder { get { return Ui.Structure; } }
            public override Color MenuItemBorder { get { return Ui.Structure; } }
            public override Color MenuItemSelected { get { return Ui.CarbonRaised; } }
            public override Color MenuItemSelectedGradientBegin { get { return Ui.CarbonRaised; } }
            public override Color MenuItemSelectedGradientEnd { get { return Ui.CarbonRaised; } }
            public override Color MenuStripGradientBegin { get { return Ui.Carbon; } }
            public override Color MenuStripGradientEnd { get { return Ui.Carbon; } }
            public override Color ToolStripDropDownBackground { get { return Ui.Carbon; } }
            public override Color ImageMarginGradientBegin { get { return Ui.Carbon; } }
            public override Color ImageMarginGradientMiddle { get { return Ui.Carbon; } }
            public override Color ImageMarginGradientEnd { get { return Ui.Carbon; } }
            public override Color SeparatorDark { get { return Ui.StructureSoft; } }
            public override Color SeparatorLight { get { return Ui.StructureSoft; } }
            public override Color OverflowButtonGradientBegin { get { return Ui.Carbon; } }
            public override Color OverflowButtonGradientMiddle { get { return Ui.Carbon; } }
            public override Color OverflowButtonGradientEnd { get { return Ui.Carbon; } }
        }

        private sealed class AmethystMenuRenderer : ToolStripProfessionalRenderer
        {
            private readonly Dictionary<ToolStripItem, MotionChannel> highlights = new Dictionary<ToolStripItem, MotionChannel>();
            public AmethystMenuRenderer() : base(new MenuColors()) { RoundedEdges = false; }

            protected override void OnRenderMenuItemBackground(ToolStripItemRenderEventArgs e)
            {
                MotionChannel glow;
                if (!highlights.TryGetValue(e.Item, out glow))
                    highlights[e.Item] = glow = new MotionChannel(e.ToolStrip);
                double target = e.Item.Enabled && e.Item.Selected ? 1 : 0;
                if (glow.Target != target) glow.To(target, Motion.HoverMs);
                var rect = new Rectangle(1, 1, e.Item.Width - 2, e.Item.Height - 2);
                e.Graphics.SmoothingMode = SmoothingMode.AntiAlias;
                using (var path = Rounded(rect, S(6)))
                    FillPath(e.Graphics, path, Blend(Carbon, CarbonRaised, glow.Value));
            }

            protected override void OnRenderItemText(ToolStripItemTextRenderEventArgs e)
            {
                e.TextColor = !e.Item.Enabled ? Muted : e.Item.Selected ? GoldDim : e.Item.ForeColor;
                base.OnRenderItemText(e);
            }
        }

        public static void StyleMenu(ToolStrip strip)
        {
            strip.Renderer = new AmethystMenuRenderer();
            var popup = strip as ToolStripDropDownMenu;
            if (popup != null)
            {
                popup.ShowImageMargin = strip.Items.Cast<ToolStripItem>().Any(i => i.Image != null);
                popup.ShowCheckMargin = strip.Items.OfType<ToolStripMenuItem>().Any(i => i.Checked || i.CheckOnClick);
            }
            strip.BackColor = Ui.Carbon;
            strip.ForeColor = Ui.Spectral;
            strip.Font = Ui.Body;
            strip.Padding = new Padding(3);
            foreach (ToolStripItem item in strip.Items)
            {
                item.ForeColor = Regex.IsMatch(item.Text ?? "", @"^&?(Delete|Remove|Clear|Reset|Stop|Discard|Forget|Cancel job)\b", RegexOptions.IgnoreCase) ? GoldDim : Spectral;
                var menuItem = item as ToolStripMenuItem;
                if (menuItem != null && menuItem.HasDropDownItems) StyleMenu(menuItem.DropDown);
                item.Font = Ui.Body;
                item.Padding = new Padding(S(7), S(5), S(7), S(5));
            }
        }

        private sealed class TooltipWord
        {
            public string Text;
            public Color Color;
            public int Width;
            public bool LeadingSpace;
        }

        private static readonly string[] TooltipActionTerms = {
            "add", "apply", "assign", "choose", "clear", "click", "close", "copy", "delete",
            "disable", "double-click", "drag", "enable", "enter", "export", "favorite", "favorites",
            "import", "neutral", "open", "remove", "reset", "restart", "save", "search", "select",
            "start", "stop", "type", "use" };
        private static readonly string[] TooltipCautionTerms = {
            "black", "cannot", "fail", "failed", "missing", "never", "required", "silence",
            "silent", "unavailable", "without" };

        internal static string ParameterCopy(string text)
        {
            if (string.IsNullOrEmpty(text)) return text;
            return text.Replace("COSMETRIX", "Makeup").Replace("NEOTRIX", "Face shape").Replace("HYBRATRIX", "Lighting")
                .Replace("DERMATRIX", "Blemish").Replace("OCULATRIX", "Eyes").Replace("PHILTRIX", "Philtrum")
                .Replace("LIPTRIX", "Lip shape").Replace("SPECTRIX", "Anatomy");
        }

        private static string NormalizeTooltipText(string text)
        {
            if (string.IsNullOrEmpty(text)) return "";
            string normalized = text.Replace("\r\n", "\n").Replace('\r', '\n');
            string[] lines = normalized.Split('\n');
            for (int i = 0; i < lines.Length; i++)
            {
                lines[i] = Regex.Replace(lines[i].Trim(), @"[ \t]+", " ");
                lines[i] = Regex.Replace(lines[i], @"\s+([,.;:])", "$1");
            }
            return string.Join("\n", lines).Trim();
        }

        private static bool TooltipTerm(string word, string[] terms)
        {
            string key = word.Trim(' ', '\t', '.', ',', ';', ':', '(', ')', '[', ']', '“', '”', '"').ToLowerInvariant();
            return Array.IndexOf(terms, key) >= 0;
        }

        private static Color TooltipWordColor(string word)
        {
            string bare = word.Trim(' ', '\t', '.', ',', ';', ':', '(', ')', '[', ']', '“', '”', '"');
            string lower = bare.ToLowerInvariant();
            if (lower.StartsWith("ctrl+", StringComparison.Ordinal) || lower.StartsWith("alt+", StringComparison.Ordinal) ||
                lower.StartsWith("shift+", StringComparison.Ordinal) || lower == "enter" || lower == "escape" || lower == "esc" ||
                lower == "space" || lower == "tab" || lower == "double-click" || lower == "right-click" ||
                Regex.IsMatch(bare, @"^F(?:[1-9]|1[0-2])$"))
                return Ui.Cyan;
            if (TooltipTerm(word, TooltipCautionTerms)) return Ui.Warning;
            if (TooltipTerm(word, TooltipActionTerms)) return Ui.Gold;
            if (lower.EndsWith(".pth", StringComparison.Ordinal) || lower.EndsWith(".index", StringComparison.Ordinal) ||
                lower.EndsWith(".wav", StringComparison.Ordinal) || lower.EndsWith(".json", StringComparison.Ordinal) ||
                lower.EndsWith(".xml", StringComparison.Ordinal) || lower.EndsWith(".exe", StringComparison.Ordinal) ||
                lower == "#rrggbb")
                return Ui.Rupture;
            if (bare.Length >= 2 && bare.Length <= 12 && bare == bare.ToUpperInvariant() && bare.Any(char.IsLetter))
                return Ui.Rupture;
            return Ui.Spectral;
        }

        private static int MeasureTooltipWord(string word)
        {
            return TextRenderer.MeasureText(word, Ui.Small, new Size(int.MaxValue, int.MaxValue),
                TextFormatFlags.NoPadding | TextFormatFlags.NoPrefix | TextFormatFlags.SingleLine).Width;
        }

        private static int MeasureTooltipLine(List<TooltipWord> line)
        {
            int width = 0, index = 0;
            while (index < line.Count)
            {
                int end = index + 1;
                string run = (line[index].LeadingSpace ? " " : "") + line[index].Text;
                while (end < line.Count && line[end].Color == line[index].Color)
                {
                    run += (line[end].LeadingSpace ? " " : "") + line[end].Text;
                    end++;
                }
                width += MeasureTooltipWord(run);
                index = end;
            }
            return width;
        }

        // Popup sizes the tooltip and Draw paints it; both must wrap at the
        // same width or the paint pass re-breaks lines the box cannot hold.
        private static int HelpWidth(string text)
        {
            int cap = text != null && text.Length > 280 ? 560 : text != null && text.Length > 85 ? 500 : 410;
            return Math.Max(40, Math.Min(Ui.S(cap), Screen.FromPoint(Cursor.Position).WorkingArea.Width - Ui.S(48)));
        }

        private static IEnumerable<string> TooltipPieces(string paragraph, int maxWidth)
        {
            foreach (var token in paragraph.Split(new[] { ' ' }, StringSplitOptions.RemoveEmptyEntries))
            {
                string rest = token;
                while (rest.Length > 1 && MeasureTooltipWord(rest) > maxWidth)
                {
                    int lo = 1, hi = rest.Length;
                    while (hi > lo + 1)
                    {
                        int mid = (lo + hi) / 2;
                        if (MeasureTooltipWord(rest.Substring(0, mid)) > maxWidth) hi = mid;
                        else lo = mid;
                    }
                    if (char.IsHighSurrogate(rest[lo-1])) lo++;
                    yield return rest.Substring(0, lo);
                    rest = rest.Substring(lo);
                }
                if (rest.Length > 0) yield return rest;
            }
        }

        private static List<List<TooltipWord>> LayoutTooltip(string text, int maxWidth, out int width, out int lineHeight)
        {
            var lines = new List<List<TooltipWord>>();
            width = 0;
            lineHeight = TextRenderer.MeasureText("Ag", Ui.Small, new Size(int.MaxValue, int.MaxValue),
                TextFormatFlags.NoPadding | TextFormatFlags.NoPrefix | TextFormatFlags.SingleLine).Height + 3;
            int space = MeasureTooltipWord(" ");
            foreach (string paragraph in NormalizeTooltipText(text).Split('\n'))
            {
                var line = new List<TooltipWord>();
                int used = 0;
                foreach (string piece in TooltipPieces(paragraph, maxWidth))
                {
                    var item = new TooltipWord { Text = piece, Color = TooltipWordColor(piece),
                        Width = MeasureTooltipWord(piece), LeadingSpace = line.Count != 0 };
                    int additional = (line.Count == 0 ? 0 : space) + item.Width;
                    if (line.Count != 0 && used + additional > maxWidth)
                    {
                        lines.Add(line);
                        line = new List<TooltipWord>();
                        used = 0;
                        additional = item.Width;
                        item.LeadingSpace = false;
                    }
                    line.Add(item);
                    used += additional;
                }
                if (line.Count != 0 || lines.Count == 0) lines.Add(line);
            }
            foreach (var line in lines) width = Math.Max(width, MeasureTooltipLine(line));
            return lines;
        }

        // Exact owner-drawn tooltip dimensions, using the same wrapping pass as
        // the Popup/Draw pair.  Manual placement needs this measurement before
        // the native tooltip window exists.
        internal static Size MeasureTooltipSize(string text)
        {
            int width, lineHeight;
            var lines = LayoutTooltip(text, HelpWidth(text), out width, out lineHeight);
            return new Size(width + Ui.S(25), lines.Count * lineHeight + Ui.S(15));
        }

        // Owner-drawn tooltip chrome: the native yellow balloon has no place in
        // CORRUPTURE.  Attach the returned tooltip normally; all drawing is
        // handled here.
        private static ToolTip sharedTooltip;

        // One shared tooltip for the entire application.  The first LUXTRIX
        // build created a native tooltip window per precision control — 84
        // extra windows during inspector construction, blocking the UI thread
        // long enough for live output frames to expire (alpha3 regression).
        public static ToolTip SharedTooltip()
        {
            if (sharedTooltip != null) return sharedTooltip;
            sharedTooltip = ThemedTooltip();
            return sharedTooltip;
        }

        public static ToolTip ThemedTooltip()
        {
            var tip = new ToolTip { OwnerDraw = true, BackColor = Ui.Carbon, ForeColor = Ui.Spectral };
            tip.Popup += (s, e) => {
                string text = tip.GetToolTip(e.AssociatedControl);
                int width, lineHeight;
                var lines = LayoutTooltip(text, HelpWidth(text), out width, out lineHeight);
                e.ToolTipSize = new Size(width + Ui.S(25), lines.Count * lineHeight + Ui.S(15));
            };
            tip.Draw += (s, e) => {
                e.Graphics.SmoothingMode = SmoothingMode.AntiAlias;
                var bounds = new Rectangle(e.Bounds.X, e.Bounds.Y, e.Bounds.Width - 1, e.Bounds.Height - 1);
                using (var path = Ui.Rounded(bounds, 4))
                {
                    using (var brush = new LinearGradientBrush(bounds, Ui.Blend(Ui.CarbonRaised, Ui.Spectral, .035), Ui.CarbonRaised, 90f))
                        e.Graphics.FillPath(brush, path);
                    Ui.StrokePath(e.Graphics, path, Ui.Blend(Ui.Structure, Ui.GoldDim, .18), 1f);
                }
                using (var accent = new LinearGradientBrush(new Rectangle(e.Bounds.X + 4, e.Bounds.Y + 5, 2, e.Bounds.Height - 10),
                    Ui.GoldDim, Ui.Corruption, 90f))
                    e.Graphics.FillRectangle(accent, e.Bounds.X + 4, e.Bounds.Y + 5, 2, e.Bounds.Height - 10);
                int width, lineHeight;
                var lines = LayoutTooltip(e.ToolTipText, HelpWidth(e.ToolTipText), out width, out lineHeight);
                int y = e.Bounds.Y + Ui.S(7);
                foreach (var line in lines)
                {
                    int x = e.Bounds.X + Ui.S(12);
                    int index = 0;
                    while (index < line.Count)
                    {
                        int end = index + 1;
                        string run = (line[index].LeadingSpace ? " " : "") + line[index].Text;
                        while (end < line.Count && line[end].Color == line[index].Color)
                        {
                            run += (line[end].LeadingSpace ? " " : "") + line[end].Text;
                            end++;
                        }
                        int runWidth = MeasureTooltipWord(run);
                        TextRenderer.DrawText(e.Graphics, run, Ui.Small,
                            new Rectangle(x, y, runWidth + 2, lineHeight), line[index].Color,
                            TextFormatFlags.NoPadding | TextFormatFlags.NoPrefix | TextFormatFlags.SingleLine);
                        x += runWidth;
                        index = end;
                    }
                    y += lineHeight;
                }
            };
            return tip;
        }
    }

    // Manually positioned themed tooltip for very small affordances such as
    // toggle switches.  Native automatic placement can throw a wide tooltip far
    // from its owner near a screen edge; this keeps the same themed tooltip
    // visually adjacent above/below the switch, with side placement as fallback.
    internal static class AdjacentTip
    {
        private sealed class Attachment
        {
            public Control Control;
            public string Text;
            public bool Hovering;
            public bool Pending;
            public int EnteredTick;
        }

        private static readonly object Sync = new object();
        private static readonly List<Attachment> Attachments = new List<Attachment>();
        private static Timer clock;

        public static void Attach(Control control, string text)
        {
            if (control == null || string.IsNullOrEmpty(text)) return;
            var attachment = new Attachment { Control = control, Text = text };
            lock (Sync) Attachments.Add(attachment);
            control.MouseEnter += delegate
            {
                attachment.Hovering = true;
                attachment.Pending = true;
                attachment.EnteredTick = Environment.TickCount;
                EnsureClock();
            };
            control.MouseLeave += delegate
            {
                attachment.Hovering = false;
                attachment.Pending = false;
                Hide(attachment);
            };
            control.MouseDown += delegate { attachment.Pending = false; Hide(attachment); };
            control.VisibleChanged += delegate
            {
                if (!control.Visible) { attachment.Pending = false; Hide(attachment); }
            };
            control.Disposed += delegate
            {
                attachment.Pending = false;
                Hide(attachment);
                lock (Sync) Attachments.Remove(attachment);
            };
        }

        private static void EnsureClock()
        {
            lock (Sync)
            {
                if (clock == null)
                {
                    clock = new Timer { Interval = 80 };
                    clock.Tick += Tick;
                }
                if (!clock.Enabled) clock.Start();
            }
        }

        private static void Tick(object sender, EventArgs e)
        {
            List<Attachment> snapshot;
            lock (Sync) snapshot = new List<Attachment>(Attachments);
            bool pending = false;
            foreach (var attachment in snapshot)
            {
                var control = attachment.Control;
                if (control == null || control.IsDisposed)
                {
                    lock (Sync) Attachments.Remove(attachment);
                    continue;
                }
                if (!attachment.Pending) continue;
                if (!attachment.Hovering || !control.Visible) { attachment.Pending = false; continue; }
                if (Environment.TickCount - attachment.EnteredTick < 420) { pending = true; continue; }
                attachment.Pending = false;
                Show(attachment);
            }
            lock (Sync)
            {
                foreach (var attachment in Attachments)
                    if (attachment.Pending) pending = true;
                if (!pending && clock != null) clock.Stop();
            }
        }

        private static int Clamp(int value, int minimum, int maximum)
        {
            if (maximum < minimum) return minimum;
            return Math.Max(minimum, Math.Min(maximum, value));
        }

        private static void Show(Attachment attachment)
        {
            var control = attachment.Control;
            if (control == null || control.IsDisposed || !control.Visible || !control.IsHandleCreated) return;
            Size size = Ui.MeasureTooltipSize(attachment.Text);
            Point origin;
            try { origin = control.PointToScreen(Point.Empty); }
            catch (InvalidOperationException) { return; }
            Rectangle area = Screen.FromControl(control).WorkingArea;
            int gap = Ui.S(8);
            int x = origin.X + control.Width - size.Width;
            int aboveY = origin.Y - size.Height - gap;
            int belowY = origin.Y + control.Height + gap;
            int y;
            if (aboveY >= area.Y + 4) y = aboveY;
            else if (belowY + size.Height <= area.Bottom - 4) y = belowY;
            else
            {
                int leftX = origin.X - size.Width - gap;
                int rightX = origin.X + control.Width + gap;
                if (leftX >= area.X + 4) x = leftX;
                else if (rightX + size.Width <= area.Right - 4) x = rightX;
                y = origin.Y + (control.Height - size.Height) / 2;
            }
            x = Clamp(x, area.X + 4, area.Right - size.Width - 4);
            y = Clamp(y, area.Y + 4, area.Bottom - size.Height - 4);
            try { Ui.SharedTooltip().Show(attachment.Text, control, x - origin.X, y - origin.Y, 8000); }
            catch (Exception) { }
        }

        private static void Hide(Attachment attachment)
        {
            if (attachment == null || attachment.Control == null) return;
            try { Ui.SharedTooltip().Hide(attachment.Control); }
            catch (Exception) { }
        }
    }

    internal static class BrandAssets
    {
        private static readonly object Sync = new object();
        private static bool logoAttempted, artworkAttempted, iconAttempted;
        private static Bitmap logo, artwork;
        private static Icon windowIcon;
        private static MemoryStream iconStream;

        public static Bitmap Logo
        {
            get
            {
                if (!logoAttempted)
                    lock (Sync)
                        if (!logoAttempted)
                        {
                            logo = LoadBitmap("Fluxform.Resources.ff-icon.png", "ff-icon.png");
                            logoAttempted = true;
                        }
                return logo;
            }
        }

        public static Bitmap Artwork
        {
            get
            {
                if (!artworkAttempted)
                    lock (Sync)
                        if (!artworkAttempted)
                        {
                            artwork = LoadBitmap("Fluxform.Resources.ff-icon_bg.png", "ff-icon_bg.png");
                            artworkAttempted = true;
                        }
                return artwork;
            }
        }

        public static Icon WindowIcon
        {
            get
            {
                if (!iconAttempted)
                    lock (Sync)
                        if (!iconAttempted)
                        {
                            windowIcon = LoadWindowIcon();
                            iconAttempted = true;
                        }
                return windowIcon;
            }
        }

        private static Bitmap LoadBitmap(string resourceName, string assetName)
        {
            try
            {
                Stream resource = Assembly.GetExecutingAssembly().GetManifestResourceStream(resourceName);
                if (resource != null)
                    using (resource)
                    using (var image = Image.FromStream(resource))
                        return new Bitmap(image);
            }
            catch (Exception) { }
            try
            {
                string path = Path.Combine(AppDomain.CurrentDomain.BaseDirectory, "assets", assetName);
                if (File.Exists(path))
                    using (var image = Image.FromFile(path))
                        return new Bitmap(image);
            }
            catch (Exception) { }
            return null;
        }

        private static Icon LoadWindowIcon()
        {
            try
            {
                Stream resource = Assembly.GetExecutingAssembly().GetManifestResourceStream("Fluxform.Resources.ff-icon.ico");
                if (resource != null)
                    using (resource)
                    {
                        var bytes = new byte[(int)resource.Length];
                        int offset = 0;
                        while (offset < bytes.Length)
                        {
                            int read = resource.Read(bytes, offset, bytes.Length - offset);
                            if (read <= 0) break;
                            offset += read;
                        }
                        if (offset == bytes.Length)
                        {
                            iconStream = new MemoryStream(bytes, false);
                            return new Icon(iconStream);
                        }
                    }
            }
            catch (Exception) { }
            try
            {
                string path = Path.Combine(AppDomain.CurrentDomain.BaseDirectory, "assets", "ff-icon.ico");
                if (File.Exists(path)) return new Icon(path);
            }
            catch (Exception) { }
            try
            {
                return Icon.ExtractAssociatedIcon(Application.ExecutablePath);
            }
            catch (Exception) { }
            return null;
        }

        public static void Apply(Form form)
        {
            if (form == null) return;
            if (WindowIcon != null) form.Icon = WindowIcon;
            // Immersive dark caption in the product palette — the same
            // treatment the Clean Output window gets.  Borderless surfaces
            // (Portal, FluxDialog, popups) draw their own chrome, so the DWM
            // attributes are inert there and framed windows pick them up at
            // handle creation.
            if (form.IsHandleCreated) DarkCaption(form);
            else form.HandleCreated += (s, e) => DarkCaption(form);
        }

        [System.Runtime.InteropServices.DllImport("dwmapi.dll")]
        private static extern int DwmSetWindowAttribute(IntPtr hwnd, int attribute, ref int value, int size);

        private static void DarkCaption(Form form)
        {
            try
            {
                int dark = 1;
                DwmSetWindowAttribute(form.Handle, 20, ref dark, 4);
                DwmSetWindowAttribute(form.Handle, 19, ref dark, 4);
                int caption = ColorTranslator.ToWin32(Ui.Void);
                int text = ColorTranslator.ToWin32(Ui.Spectral);
                DwmSetWindowAttribute(form.Handle, 35, ref caption, 4);
                DwmSetWindowAttribute(form.Handle, 36, ref text, 4);
                DwmSetWindowAttribute(form.Handle, 34, ref caption, 4);
            }
            catch (Exception) { }
        }

        public static void DrawLogo(Graphics graphics, Rectangle bounds)
        {
            if (graphics == null || bounds.Width <= 0 || bounds.Height <= 0) return;
            var image = Logo;
            if (image == null)
            {
                TextRenderer.DrawText(graphics, "FF", Ui.SmallStrong, bounds, Ui.Rupture,
                    TextFormatFlags.HorizontalCenter | TextFormatFlags.VerticalCenter | TextFormatFlags.NoPrefix);
                return;
            }
            var state = graphics.Save();
            graphics.InterpolationMode = InterpolationMode.HighQualityBicubic;
            graphics.PixelOffsetMode = PixelOffsetMode.HighQuality;
            graphics.CompositingQuality = CompositingQuality.HighQuality;
            double scale = Math.Min(bounds.Width / (double)image.Width, bounds.Height / (double)image.Height);
            int width = Math.Max(1, (int)Math.Round(image.Width * scale));
            int height = Math.Max(1, (int)Math.Round(image.Height * scale));
            var destination = new Rectangle(bounds.Left + (bounds.Width - width) / 2,
                bounds.Top + (bounds.Height - height) / 2, width, height);
            graphics.DrawImage(image, destination);
            graphics.Restore(state);
        }

        public static void DrawArtwork(Graphics graphics, Rectangle bounds)
        {
            if (graphics == null || bounds.Width <= 0 || bounds.Height <= 0) return;
            var image = Artwork;
            if (image == null)
            {
                using (var brush = new LinearGradientBrush(bounds, Ui.Carbon, Ui.Void, 35f))
                    graphics.FillRectangle(brush, bounds);
                return;
            }
            float sourceWidth = image.Width;
            float sourceHeight = image.Height;
            double targetAspect = bounds.Width / (double)bounds.Height;
            double sourceAspect = image.Width / (double)image.Height;
            float sourceX = 0, sourceY = 0;
            if (sourceAspect > targetAspect)
            {
                sourceWidth = (float)(image.Height * targetAspect);
                sourceX = (image.Width - sourceWidth) / 2f;
            }
            else
            {
                sourceHeight = (float)(image.Width / targetAspect);
                sourceY = (image.Height - sourceHeight) / 2f;
            }
            var state = graphics.Save();
            graphics.InterpolationMode = InterpolationMode.HighQualityBicubic;
            graphics.PixelOffsetMode = PixelOffsetMode.HighQuality;
            graphics.CompositingQuality = CompositingQuality.HighQuality;
            graphics.DrawImage(image, new RectangleF(bounds.Left, bounds.Top, bounds.Width, bounds.Height),
                new RectangleF(sourceX, sourceY, sourceWidth, sourceHeight), GraphicsUnit.Pixel);
            graphics.Restore(state);
        }
    }

    internal class FluxPanel : Panel
    {
        public FluxPanel()
        {
            SetStyle(ControlStyles.OptimizedDoubleBuffer | ControlStyles.AllPaintingInWmPaint |
                ControlStyles.ResizeRedraw, true);
            DoubleBuffered = true;
        }
    }

    // Owner-drawn static text.  A WinForms Label with a transparent BackColor
    // samples the parent's flat background color rather than the pixels a
    // custom-painted parent actually produced, so text over material panels
    // or rounded header plates sat on a mismatched rectangle.  This control
    // instead fills its client rectangle from the real backdrop — the parent
    // PrismPanel's material when there is one, otherwise its own opaque
    // BackColor — and then draws the text itself.
    internal class FluxLabel : Control
    {
        internal bool UseLocalFill;
        private ContentAlignment textAlign = ContentAlignment.MiddleLeft;

        public FluxLabel()
        {
            SetStyle(ControlStyles.UserPaint | ControlStyles.AllPaintingInWmPaint |
                ControlStyles.OptimizedDoubleBuffer | ControlStyles.ResizeRedraw, true);
            AccessibleRole = AccessibleRole.StaticText;
            TabStop = false;
        }

        public ContentAlignment TextAlign
        {
            get { return textAlign; }
            set { textAlign = value; Invalidate(); }
        }

        public override string Text
        {
            get { return base.Text; }
            set { base.Text = value; Invalidate(); }
        }

        private TextFormatFlags FormatFlags()
        {
            var flags = TextFormatFlags.NoPrefix | TextFormatFlags.WordBreak;
            switch (textAlign)
            {
                case ContentAlignment.TopCenter:
                case ContentAlignment.MiddleCenter:
                case ContentAlignment.BottomCenter:
                    flags |= TextFormatFlags.HorizontalCenter; break;
                case ContentAlignment.TopRight:
                case ContentAlignment.MiddleRight:
                case ContentAlignment.BottomRight:
                    flags |= TextFormatFlags.Right; break;
            }
            switch (textAlign)
            {
                case ContentAlignment.TopLeft:
                case ContentAlignment.TopCenter:
                case ContentAlignment.TopRight:
                    flags |= TextFormatFlags.Top; break;
                case ContentAlignment.BottomLeft:
                case ContentAlignment.BottomCenter:
                case ContentAlignment.BottomRight:
                    flags |= TextFormatFlags.Bottom; break;
                default:
                    flags |= TextFormatFlags.VerticalCenter; break;
            }
            return flags;
        }

        protected override void OnPaint(PaintEventArgs e)
        {
            var g = e.Graphics;
            if (UseLocalFill || !PrismPanel.PaintAncestorBackdrop(g, this))
                using (var brush = new SolidBrush(BackColor.A == 255 ? BackColor : Ui.Obsidian))
                    g.FillRectangle(brush, ClientRectangle);
            if (string.IsNullOrEmpty(Text)) return;
            TextRenderer.DrawText(g, Text, Font, ClientRectangle,
                Enabled ? ForeColor : SystemColors.GrayText, FormatFlags());
        }
    }

    internal enum FluxIcon
    {
        None, Studio, Avatars, Refinement, Makeup, Capture, Profiles, Performance, Output,
        Settings, ChevronDown, ChevronUp, ChevronRight, Collapse, Expand, Play, Stop, Demo,
        Clean, Save, Search, Star, Reset, Info, Warning, Error, Check, Camera,
        External, Close, Command, Maximize, Minimize, Restore, Voice,
        Pencil, Undo, Redo, More, Plus, Back, Help, Fullscreen, Person, Microphone, Wave, Route, Split, Shield, Sun, Pause
    }

    internal static class FluxIcons
    {
        public static void Draw(Graphics graphics, FluxIcon icon, Rectangle bounds, Color color, float width = 1.6f)
        {
            if (icon == FluxIcon.None) return;
            var state = graphics.Save();
            graphics.SmoothingMode = SmoothingMode.AntiAlias;
            graphics.PixelOffsetMode = PixelOffsetMode.HighQuality;
            using (var pen = new Pen(color, width) { StartCap = LineCap.Round, EndCap = LineCap.Round })
            using (var brush = new SolidBrush(color))
            {
                int x = bounds.Left, y = bounds.Top, w = bounds.Width, h = bounds.Height;
                int cx = x + w / 2, cy = y + h / 2;
                Rectangle inset = new Rectangle(x + 2, y + 2, Math.Max(1, w - 4), Math.Max(1, h - 4));
                switch (icon)
                {
                    case FluxIcon.Studio:
                        graphics.DrawPolygon(pen, new[] {
                            new Point(cx, y + 1), new Point(x + w - 2, cy),
                            new Point(cx, y + h - 1), new Point(x + 1, cy) });
                        graphics.DrawLine(pen, cx - 4, cy, cx + 4, cy);
                        graphics.DrawLine(pen, cx, cy - 4, cx, cy + 4);
                        break;
                    case FluxIcon.Avatars:
                        graphics.DrawEllipse(pen, cx - 4, y + 2, 8, 8);
                        graphics.DrawArc(pen, x + 3, y + 11, w - 6, h - 4, 200, 140);
                        break;
                    case FluxIcon.Refinement:
                    {
                        // Sculpted concave four-point star with a crisp secondary
                        // sparkle — scales proportionally at every row-icon size.
                        float s = Math.Min(w, h);
                        float ox = x + (w - s) * .5f, oy = y + (h - s) * .5f;
                        float sx = ox + s * .42f, sy = oy + s * .53f, r = s * .36f, k = s * .075f;
                        using (var star = new GraphicsPath())
                        {
                            star.AddBezier(sx, sy - r, sx + k, sy - k, sx + k, sy - k, sx + r, sy);
                            star.AddBezier(sx + r, sy, sx + k, sy + k, sx + k, sy + k, sx, sy + r);
                            star.AddBezier(sx, sy + r, sx - k, sy + k, sx - k, sy + k, sx - r, sy);
                            star.AddBezier(sx - r, sy, sx - k, sy - k, sx - k, sy - k, sx, sy - r);
                            star.CloseFigure();
                            graphics.DrawPath(pen, star);
                        }
                        float mx = ox + s * .78f, my = oy + s * .24f, mr = s * .14f;
                        graphics.DrawLine(pen, mx, my - mr, mx, my + mr);
                        graphics.DrawLine(pen, mx - mr, my, mx + mr, my);
                        break;
                    }
                    case FluxIcon.Makeup:
                        // Lips: a cupid-bow upper contour, a fuller lower
                        // contour and the center seam.  At row-icon size this
                        // remains recognizable where the retired two-arc mark
                        // collapsed into a circle with a minus sign.
                        graphics.DrawBezier(pen, new Point(x + 3, cy), new Point(x + w / 4, y + 3), new Point(x + w / 3, y + 3), new Point(cx, cy - 1));
                        graphics.DrawBezier(pen, new Point(cx, cy - 1), new Point(x + w - w / 3, y + 3), new Point(x + w - w / 4, y + 3), new Point(x + w - 3, cy));
                        graphics.DrawBezier(pen, new Point(x + 3, cy), new Point(x + w / 3, y + h - 2), new Point(x + w - w / 3, y + h - 2), new Point(x + w - 3, cy));
                        graphics.DrawBezier(pen, new Point(x + 4, cy + 1), new Point(cx - 3, cy + 3), new Point(cx + 3, cy + 3), new Point(x + w - 4, cy + 1));
                        break;
                    case FluxIcon.Voice:
                        graphics.DrawRectangle(pen, cx - 3, inset.Top + 1, 6, 8);
                        graphics.DrawArc(pen, cx - 6, inset.Top + 3, 12, 9, 0, 180);
                        graphics.DrawLine(pen, cx, inset.Top + 12, cx, inset.Bottom - 2);
                        graphics.DrawLine(pen, cx - 4, inset.Bottom - 2, cx + 4, inset.Bottom - 2);
                        break;
                    case FluxIcon.Capture:
                    case FluxIcon.Camera:
                        graphics.DrawRectangle(pen, inset.Left, inset.Top + 3, inset.Width, inset.Height - 3);
                        graphics.DrawLine(pen, inset.Left + 3, inset.Top + 3, inset.Left + 5, inset.Top);
                        graphics.DrawLine(pen, inset.Left + 5, inset.Top, inset.Left + 10, inset.Top);
                        graphics.DrawLine(pen, inset.Left + 10, inset.Top, inset.Left + 12, inset.Top + 3);
                        graphics.DrawEllipse(pen, cx - 4, cy - 3, 8, 8);
                        break;
                    case FluxIcon.Profiles:
                        graphics.DrawRectangle(pen, x + 5, y + 2, w - 8, h - 5);
                        graphics.DrawRectangle(pen, x + 3, y + 4, w - 8, h - 5);
                        graphics.DrawLine(pen, x + 7, y + 8, x + w - 6, y + 8);
                        graphics.DrawLine(pen, x + 7, y + 12, x + w - 8, y + 12);
                        break;
                    case FluxIcon.Performance:
                        graphics.DrawLine(pen, x + 2, y + h - 3, x + w - 2, y + h - 3);
                        graphics.DrawLines(pen, new[] {
                            new Point(x + 2, y + h - 5), new Point(x + 6, y + h - 8),
                            new Point(x + 9, y + 7), new Point(x + 12, y + 10),
                            new Point(x + w - 2, y + 3) });
                        break;
                    case FluxIcon.Output:
                        graphics.DrawRectangle(pen, x + 3, y + 3, w - 6, h - 6);
                        graphics.DrawLine(pen, cx, cy, x + w - 3, cy);
                        graphics.DrawLine(pen, x + w - 6, cy - 3, x + w - 3, cy);
                        graphics.DrawLine(pen, x + w - 6, cy + 3, x + w - 3, cy);
                        break;
                    case FluxIcon.Settings:
                        graphics.DrawEllipse(pen, cx - 5, cy - 5, 10, 10);
                        for (int i = 0; i < 8; i++)
                        {
                            double angle = i * Math.PI / 4;
                            int x1 = cx + (int)Math.Round(Math.Cos(angle) * 6);
                            int y1 = cy + (int)Math.Round(Math.Sin(angle) * 6);
                            int x2 = cx + (int)Math.Round(Math.Cos(angle) * 8);
                            int y2 = cy + (int)Math.Round(Math.Sin(angle) * 8);
                            graphics.DrawLine(pen, x1, y1, x2, y2);
                        }
                        break;
                    case FluxIcon.Sun:
                    {
                        float s = Math.Min(w, h);
                        float fcx = x + w * .5f, fcy = y + h * .5f;
                        float inner = s * .21f;
                        graphics.DrawEllipse(pen, fcx - inner, fcy - inner, inner * 2f, inner * 2f);
                        for (int i = 0; i < 8; i++)
                        {
                            double angle = i * Math.PI / 4;
                            float r1 = s * .33f, r2 = s * .46f;
                            graphics.DrawLine(pen,
                                fcx + (float)(Math.Cos(angle) * r1), fcy + (float)(Math.Sin(angle) * r1),
                                fcx + (float)(Math.Cos(angle) * r2), fcy + (float)(Math.Sin(angle) * r2));
                        }
                        break;
                    }
                    case FluxIcon.Shield:
                    {
                        var shield = new[] {
                            new PointF(cx, y + h * .08f), new PointF(x + w * .82f, y + h * .22f),
                            new PointF(x + w * .78f, y + h * .58f), new PointF(cx, y + h * .92f),
                            new PointF(x + w * .22f, y + h * .58f), new PointF(x + w * .18f, y + h * .22f) };
                        graphics.DrawPolygon(pen, shield);
                        graphics.DrawLine(pen, x + w * .37f, y + h * .48f, x + w * .47f, y + h * .60f);
                        graphics.DrawLine(pen, x + w * .47f, y + h * .60f, x + w * .66f, y + h * .36f);
                        break;
                    }
                    case FluxIcon.ChevronDown:
                    {
                        float fcx = x + w * .5f, fcy = y + h * .5f;
                        float dx = w * .28f, dy = h * .16f;
                        graphics.DrawLines(pen, new[] { new PointF(fcx - dx, fcy - dy), new PointF(fcx, fcy + dy), new PointF(fcx + dx, fcy - dy) });
                        break;
                    }
                    case FluxIcon.ChevronUp:
                    {
                        float fcx = x + w * .5f, fcy = y + h * .5f;
                        float dx = w * .28f, dy = h * .16f;
                        graphics.DrawLines(pen, new[] { new PointF(fcx - dx, fcy + dy), new PointF(fcx, fcy - dy), new PointF(fcx + dx, fcy + dy) });
                        break;
                    }
                    case FluxIcon.ChevronRight:
                    {
                        float fcx = x + w * .5f, fcy = y + h * .5f;
                        float dx = w * .16f, dy = h * .28f;
                        graphics.DrawLines(pen, new[] { new PointF(fcx - dx, fcy - dy), new PointF(fcx + dx, fcy), new PointF(fcx - dx, fcy + dy) });
                        break;
                    }
                    case FluxIcon.Collapse:
                    {
                        float fcx = x + w * .5f, fcy = y + h * .5f;
                        float dx = w * .18f, dy = h * .30f;
                        graphics.DrawLines(pen, new[] { new PointF(fcx + dx, fcy - dy), new PointF(fcx - dx, fcy), new PointF(fcx + dx, fcy + dy) });
                        break;
                    }
                    case FluxIcon.Expand:
                    {
                        float fcx = x + w * .5f, fcy = y + h * .5f;
                        float dx = w * .18f, dy = h * .30f;
                        graphics.DrawLines(pen, new[] { new PointF(fcx - dx, fcy - dy), new PointF(fcx + dx, fcy), new PointF(fcx - dx, fcy + dy) });
                        break;
                    }
                    case FluxIcon.Pause:
                        graphics.DrawLine(pen, cx - w / 6, y + h / 6, cx - w / 6, y + h - h / 6);
                        graphics.DrawLine(pen, cx + w / 6, y + h / 6, cx + w / 6, y + h - h / 6);
                        break;
                    case FluxIcon.Play:
                        using (var fill = new SolidBrush(color))
                            graphics.FillPolygon(fill, new[] { new Point(x + 5, y + 3), new Point(x + w - 3, cy), new Point(x + 5, y + h - 3) });
                        break;
                    case FluxIcon.Stop:
                        graphics.FillRectangle(brush, x + 4, y + 4, w - 8, h - 8);
                        break;
                    case FluxIcon.Demo:
                        graphics.DrawEllipse(pen, x + 4, y + 4, w - 8, h - 8);
                        graphics.DrawLine(pen, cx, y + 2, cx, y + 5);
                        graphics.DrawLine(pen, cx, y + h - 5, cx, y + h - 2);
                        graphics.DrawLine(pen, x + 2, cy, x + 5, cy);
                        graphics.DrawLine(pen, x + w - 5, cy, x + w - 2, cy);
                        break;
                    case FluxIcon.Clean:
                        graphics.DrawRectangle(pen, x + 3, y + 4, w - 6, h - 8);
                        graphics.DrawLine(pen, x + 5, y + 7, x + w - 5, y + 7);
                        graphics.DrawLine(pen, x + 5, y + h - 6, x + w - 7, y + h - 6);
                        break;
                    case FluxIcon.Save:
                        graphics.DrawRectangle(pen, x + 4, y + 3, w - 8, h - 6);
                        graphics.DrawRectangle(pen, x + 7, y + 3, w - 14, 5);
                        graphics.DrawRectangle(pen, x + 7, y + h - 8, w - 14, 5);
                        break;
                    case FluxIcon.Search:
                        graphics.DrawEllipse(pen, x + 3, y + 3, w - 8, h - 8);
                        graphics.DrawLine(pen, x + w - 6, y + h - 6, x + w - 2, y + h - 2);
                        break;
                    case FluxIcon.Star:
                        var points = new Point[10];
                        for (int i = 0; i < 10; i++)
                        {
                            double angle = -Math.PI / 2 + i * Math.PI / 5;
                            double radius = i % 2 == 0 ? 7 : 3;
                            points[i] = new Point(cx + (int)Math.Round(Math.Cos(angle) * radius),
                                cy + (int)Math.Round(Math.Sin(angle) * radius));
                        }
                        graphics.DrawPolygon(pen, points);
                        break;
                    case FluxIcon.Reset:
                        graphics.DrawArc(pen, x + 4, y + 4, w - 8, h - 8, 40, 285);
                        graphics.DrawLine(pen, x + 4, cy - 3, x + 4, y + 3);
                        graphics.DrawLine(pen, x + 4, y + 3, x + 8, y + 4);
                        break;
                    case FluxIcon.Info:
                        graphics.DrawEllipse(pen, x + 3, y + 3, w - 6, h - 6);
                        graphics.DrawLine(pen, cx, cy, cx, y + h - 5);
                        graphics.FillEllipse(brush, cx - 1, y + 5, 3, 3);
                        break;
                    case FluxIcon.Warning:
                        graphics.DrawPolygon(pen, new[] { new Point(cx, y + 2), new Point(x + w - 2, y + h - 3), new Point(x + 2, y + h - 3) });
                        graphics.DrawLine(pen, cx, y + 7, cx, y + h - 8);
                        graphics.FillEllipse(brush, cx - 1, y + h - 6, 3, 3);
                        break;
                    case FluxIcon.Error:
                    case FluxIcon.Pencil:
                        graphics.DrawPolygon(pen, new[] {
                            new PointF(x + w * .18f, y + h * .82f), new PointF(x + w * .24f, y + h * .60f),
                            new PointF(x + w * .66f, y + h * .18f), new PointF(x + w * .82f, y + h * .34f),
                            new PointF(x + w * .40f, y + h * .76f) });
                        graphics.DrawLine(pen, x + w * .58f, y + h * .26f, x + w * .74f, y + h * .42f);
                        break;
                    case FluxIcon.Undo:
                    case FluxIcon.Redo:
                    {
                        bool redo = icon == FluxIcon.Redo;
                        var arc = new RectangleF(x + w * .22f, y + h * .28f, w * .58f, h * .52f);
                        graphics.DrawArc(pen, arc, redo ? 200 : -20, redo ? 250 : -250);
                        float ax = redo ? x + w * .74f : x + w * .26f, ay = y + h * .30f;
                        float dir = redo ? 1 : -1;
                        graphics.DrawLine(pen, ax, ay, ax - dir * w * .16f, ay - h * .06f);
                        graphics.DrawLine(pen, ax, ay, ax - dir * w * .06f, ay + h * .16f);
                        break;
                    }
                    case FluxIcon.More:
                    {
                        float r = Math.Max(1.4f, w * .07f);
                        for (int i = -1; i <= 1; i++)
                            graphics.FillEllipse(brush, cx + i * w * .26f - r, cy - r, r * 2, r * 2);
                        break;
                    }
                    case FluxIcon.Plus:
                        graphics.DrawLine(pen, cx, y + h * .2f, cx, y + h * .8f);
                        graphics.DrawLine(pen, x + w * .2f, cy, x + w * .8f, cy);
                        break;
                    case FluxIcon.Back:
                        graphics.DrawLines(pen, new[] { new PointF(x + w * .62f, y + h * .2f),
                            new PointF(x + w * .34f, cy), new PointF(x + w * .62f, y + h * .8f) });
                        break;
                    case FluxIcon.Help:
                        graphics.DrawEllipse(pen, x + w * .12f, y + h * .12f, w * .76f, h * .76f);
                        graphics.DrawArc(pen, x + w * .37f, y + h * .28f, w * .26f, h * .22f, 180, 230);
                        graphics.DrawLine(pen, cx, y + h * .50f, cx, y + h * .58f);
                        graphics.FillEllipse(brush, cx - w * .05f, y + h * .66f, w * .1f, h * .1f);
                        break;
                    case FluxIcon.Fullscreen:
                    {
                        float a = w * .2f, b = w * .8f, l = w * .2f;
                        graphics.DrawLines(pen, new[] { new PointF(x + a, y + a + l), new PointF(x + a, y + a), new PointF(x + a + l, y + a) });
                        graphics.DrawLines(pen, new[] { new PointF(x + b - l, y + a), new PointF(x + b, y + a), new PointF(x + b, y + a + l) });
                        graphics.DrawLines(pen, new[] { new PointF(x + b, y + b - l), new PointF(x + b, y + b), new PointF(x + b - l, y + b) });
                        graphics.DrawLines(pen, new[] { new PointF(x + a + l, y + b), new PointF(x + a, y + b), new PointF(x + a, y + b - l) });
                        break;
                    }
                    case FluxIcon.Person:
                        graphics.DrawEllipse(pen, x + w * .34f, y + h * .14f, w * .32f, h * .32f);
                        graphics.DrawArc(pen, x + w * .16f, y + h * .54f, w * .68f, h * .62f, 180, 180);
                        break;
                    case FluxIcon.Microphone:
                        graphics.DrawArc(pen, x + w * .36f, y + h * .1f, w * .28f, h * .22f, 180, 180);
                        graphics.DrawLine(pen, x + w * .36f, y + h * .21f, x + w * .36f, y + h * .48f);
                        graphics.DrawLine(pen, x + w * .64f, y + h * .21f, x + w * .64f, y + h * .48f);
                        graphics.DrawArc(pen, x + w * .36f, y + h * .37f, w * .28f, h * .22f, 0, 180);
                        graphics.DrawArc(pen, x + w * .24f, y + h * .30f, w * .52f, h * .38f, 0, 180);
                        graphics.DrawLine(pen, cx, y + h * .68f, cx, y + h * .86f);
                        graphics.DrawLine(pen, x + w * .36f, y + h * .86f, x + w * .64f, y + h * .86f);
                        break;
                    case FluxIcon.Wave:
                    {
                        float[] heights = { .22f, .48f, .74f, .40f, .62f, .30f };
                        for (int i = 0; i < heights.Length; i++)
                        {
                            float xx = x + w * (.16f + i * .136f), hh = h * heights[i];
                            graphics.DrawLine(pen, xx, cy - hh / 2, xx, cy + hh / 2);
                        }
                        break;
                    }
                    case FluxIcon.Route:
                        graphics.DrawLine(pen, x + w * .14f, cy, x + w * .78f, cy);
                        graphics.DrawLines(pen, new[] { new PointF(x + w * .62f, y + h * .32f),
                            new PointF(x + w * .82f, cy), new PointF(x + w * .62f, y + h * .68f) });
                        break;
                    case FluxIcon.Split:
                        graphics.DrawRectangle(pen, x + 3, y + 4, w - 6, h - 8);
                        graphics.DrawLine(pen, cx, y + 4, cx, y + h - 4);
                        graphics.DrawLine(pen, x + 6, cy, cx - 3, cy);
                        graphics.DrawLine(pen, cx + 3, cy, x + w - 6, cy);
                        break;
                    case FluxIcon.Close:
                        graphics.DrawLine(pen, x + 5, y + 5, x + w - 5, y + h - 5);
                        graphics.DrawLine(pen, x + w - 5, y + 5, x + 5, y + h - 5);
                        break;
                    case FluxIcon.Check:
                        graphics.DrawLines(pen, new[] { new Point(x + 3, cy), new Point(cx - 1, y + h - 5), new Point(x + w - 3, y + 4) });
                        break;
                    case FluxIcon.External:
                        graphics.DrawRectangle(pen, x + 3, y + 5, w - 8, h - 8);
                        graphics.DrawLine(pen, cx, cy, x + w - 3, y + 3);
                        graphics.DrawLine(pen, x + w - 7, y + 3, x + w - 3, y + 3);
                        graphics.DrawLine(pen, x + w - 3, y + 3, x + w - 3, y + 7);
                        break;
                    case FluxIcon.Command:
                        graphics.DrawEllipse(pen, x + 3, y + 3, w - 7, h - 7);
                        graphics.DrawLine(pen, x + w - 6, y + h - 6, x + w - 2, y + h - 2);
                        break;
                    case FluxIcon.Maximize:
                        graphics.DrawRectangle(pen, x + 4, y + 4, w - 8, h - 8);
                        graphics.DrawLine(pen, x + 4, y + 7, x + w - 4, y + 7);
                        break;
                    case FluxIcon.Minimize:
                        graphics.DrawLine(pen, x + 4, y + h - 5, x + w - 4, y + h - 5);
                        break;
                    case FluxIcon.Restore:
                        graphics.DrawRectangle(pen, x + 4, y + 7, w - 11, h - 11);
                        graphics.DrawLine(pen, x + 7, y + 7, x + 7, y + 4);
                        graphics.DrawLine(pen, x + 7, y + 4, x + w - 4, y + 4);
                        graphics.DrawLine(pen, x + w - 4, y + 4, x + w - 4, y + h - 7);
                        graphics.DrawLine(pen, x + w - 4, y + h - 7, x + w - 7, y + h - 7);
                        break;
                }
            }
            graphics.Restore(state);
        }
    }

    internal enum FluxButtonKind { Secondary, Primary, Accent, Danger, Ghost, Nav, Outline }

    internal class FluxButton : Button
    {
        public bool Pill;
        private bool hover, pressed;
        private readonly MotionChannels motion;
        // Slow caption marquee: while hovered or focused, a caption wider than
        // its box scrolls in a continuous loop instead of staying ellipsized.
        // Its own light clock only exists while it is actually rolling.
        private Timer marqueeClock;
        private int marqueeOrigin = -1;
        private bool marqueeActive;
        private const double MarqueePixelsPerSecond = 30.0;
        internal bool MarqueeEnabled;
        internal bool ReturnGlow;
        private Timer attentionClock;
        private int attentionOrigin = -1;
        private bool attentionPulse;
        public const int AttentionPulsePeriodMilliseconds = 2500;
        private FluxButtonKind kind = FluxButtonKind.Secondary;
        public FluxButtonKind Kind { get { return kind; } set { if (kind == value) return; kind = value; Invalidate(); } }
        private FluxIcon icon = FluxIcon.None;
        public FluxIcon Icon { get { return icon; } set { if (icon == value) return; icon = value; Invalidate(); } }
        internal Color? IconTint { get; set; }
        internal bool UppercaseCaption { get; set; }
        private FluxIcon trailingIcon = FluxIcon.None;
        public FluxIcon TrailingIcon { get { return trailingIcon; } set { if (trailingIcon == value) return; trailingIcon = value; Invalidate(); } }
        private bool iconOnly;
        public bool IconOnly { get { return iconOnly; } set { if (iconOnly == value) return; iconOnly = value; Invalidate(); } }
        private bool selected;
        public bool Selected { get { return selected; } set { if (selected == value) return; selected = value; Invalidate(); } }
        private bool restingPlate;
        // Quiet icon buttons can opt into a permanent instrument plate. The
        // shape is therefore stable between rest and hover; hover only relights it.
        internal bool InheritBackdrop;
        public bool RestingPlate { get { return restingPlate; } set { if (restingPlate == value) return; restingPlate = value; Invalidate(); } }
        private Color? hoverFore;
        public Color? HoverForeColor { get { return hoverFore; } set { if (hoverFore == value) return; hoverFore = value; Invalidate(); } }
        // Rare continuous attention pulse for operator actions that must remain
        // discoverable.  The clock exists only while the pulse is active and
        // clearing the property stops it immediately rather than completing a cycle.
        public bool AttentionPulse
        {
            get { return attentionPulse; }
            set
            {
                if (attentionPulse == value) return;
                attentionPulse = value;
                attentionOrigin = value ? Environment.TickCount : -1;
                SyncAttentionClock();
                Invalidate();
            }
        }
        // PRISMATIX IV actions center icon and caption together; legacy
        // buttons keep their left-anchored icon unless they opt in.
        private bool centerWithIcon;
        public bool TextAlignCenteredWithIcon { get { return centerWithIcon; } set { if (centerWithIcon == value) return; centerWithIcon = value; Invalidate(); } }
        private int iconSize = Ui.S(17);
        public int IconSize
        {
            get { return iconSize; }
            set { iconSize = Math.Max(10, Ui.S(value)); Invalidate(); }
        }

        // Legacy builders assign 96-DPI heights after construction; never let
        // a scaled font be clipped by such a constant.
        protected override void SetBoundsCore(int x, int y, int width, int height, BoundsSpecified specified)
        {
            if ((specified & BoundsSpecified.Height) != 0 && Font != null && Ui.Scale > 1.01f)
                height = Math.Max(height, Font.Height + Ui.S(8));
            base.SetBoundsCore(x, y, width, height, specified);
        }

        public FluxButton()
        {
            SetStyle(ControlStyles.UserPaint | ControlStyles.AllPaintingInWmPaint |
                ControlStyles.OptimizedDoubleBuffer | ControlStyles.ResizeRedraw, true);
            FlatStyle = FlatStyle.Flat;
            FlatAppearance.BorderSize = 0;
            BackColor = Ui.Carbon;
            ForeColor = Ui.Spectral;
            Font = Ui.Button;
            Height = Ui.ControlHeight;
            UseMnemonic = false;
            Kind = FluxButtonKind.Secondary;
            Icon = FluxIcon.None;
            Cursor = Cursors.Hand;
            motion = new MotionChannels(this);
        }

        protected override void OnMouseEnter(EventArgs e) { hover = true; motion.Hover.To(1, Motion.HoverMs); Invalidate(); base.OnMouseEnter(e); }
        protected override void OnMouseLeave(EventArgs e) { hover = false; pressed = false; StopMarquee(); motion.Hover.To(0, Motion.HoverMs); motion.Press.To(0, Motion.PressMs); Invalidate(); base.OnMouseLeave(e); }
        protected override void OnMouseDown(MouseEventArgs e) { if (e.Button == MouseButtons.Left) { pressed = true; motion.Press.To(1, Motion.PressMs); } Invalidate(); base.OnMouseDown(e); }
        protected override void OnMouseUp(MouseEventArgs e) { pressed = false; motion.Press.To(0, Motion.PressMs); Invalidate(); base.OnMouseUp(e); }
        protected override void OnGotFocus(EventArgs e) { Invalidate(); base.OnGotFocus(e); }
        protected override void OnLostFocus(EventArgs e) { StopMarquee(); Invalidate(); base.OnLostFocus(e); }
        protected override void OnEnabledChanged(EventArgs e) { SyncAttentionClock(); Invalidate(); base.OnEnabledChanged(e); }
        protected override void OnVisibleChanged(EventArgs e) { SyncAttentionClock(); Invalidate(); base.OnVisibleChanged(e); }

        private void SyncAttentionClock()
        {
            bool run = attentionPulse && Visible && Enabled && Motion.InteractionEnabled && !IsDisposed;
            if (run && attentionClock == null)
            {
                attentionClock = new Timer { Interval = 40 };
                attentionClock.Tick += (sender, args) => {
                    if (!attentionPulse || !Visible || !Enabled || !Motion.InteractionEnabled || IsDisposed)
                    {
                        attentionClock.Stop();
                        Invalidate();
                        return;
                    }
                    Invalidate();
                };
            }
            if (attentionClock != null)
            {
                if (run && !attentionClock.Enabled) attentionClock.Start();
                else if (!run && attentionClock.Enabled) attentionClock.Stop();
            }
        }

        protected override void Dispose(bool disposing)
        {
            if (disposing)
            {
                if (marqueeClock != null) marqueeClock.Dispose();
                if (attentionClock != null) attentionClock.Dispose();
            }
            base.Dispose(disposing);
        }

        private void StartMarquee()
        {
            if (marqueeClock == null)
            {
                marqueeClock = new Timer { Interval = 40 };
                marqueeClock.Tick += (s, a) => {
                    if (marqueeActive && Visible && !IsDisposed) Invalidate();
                    else marqueeClock.Stop();
                };
            }
            if (!marqueeActive) { marqueeActive = true; marqueeOrigin = Environment.TickCount; }
            if (!marqueeClock.Enabled) marqueeClock.Start();
        }

        private void StopMarquee()
        {
            marqueeActive = false;
            marqueeOrigin = -1;
            if (marqueeClock != null) marqueeClock.Stop();
        }

        // Single-line caption paint: ellipsized at rest; while hovered or
        // focused and wider than its box, the caption loops slowly left so the
        // whole text can be read.  Static motion mode never rolls.
        protected int DrawMarqueeText(Graphics g, string text, Font font, Rectangle box,
            Color fore, TextFormatFlags flags)
        {
            int full = TextRenderer.MeasureText(g, text ?? "", font,
                new Size(int.MaxValue, box.Height),
                TextFormatFlags.NoPrefix | TextFormatFlags.SingleLine).Width;
            bool rolling = MarqueeEnabled && full > box.Width && (hover || Focused) && Enabled && Motion.InteractionEnabled;
            if (!rolling)
            {
                StopMarquee();
                TextRenderer.DrawText(g, text, font, box, fore, flags);
                return full;
            }
            StartMarquee();
            int cycle = full + Ui.S(38);
            int elapsed = Environment.TickCount - marqueeOrigin;
            int offset = (int)(elapsed * MarqueePixelsPerSecond * Ui.Scale / 1000.0) % cycle;
            var draw = (flags & ~(TextFormatFlags.HorizontalCenter | TextFormatFlags.EndEllipsis)) |
                TextFormatFlags.Left;
            var track = new Rectangle(box.X - offset, box.Y, full + Ui.S(2), box.Height);
            var state = g.Save();
            g.SetClip(box, CombineMode.Intersect);
            TextRenderer.DrawText(g, text, font, track, fore, draw);
            TextRenderer.DrawText(g, text, font,
                new Rectangle(track.X + cycle, box.Y, track.Width, box.Height), fore, draw);
            g.Restore(state);
            return full;
        }

        // Base-state colors before interaction interpolation.  Every returned
        // color is opaque; interaction states are produced by continuous
        // pre-blended interpolation driven by the motion channels, so rendering
        // never depends on what was painted underneath.
        private void BaseColors(out Color back, out Color fore, out Color border)
        {
            back = Ui.Carbon;
            fore = Ui.Spectral;
            border = Ui.Blend(Ui.Structure, Ui.Cyan, .35);
            if (Kind == FluxButtonKind.Primary)
            {
                back = Ui.Gold; fore = Color.White; border = Ui.Blend(Ui.Gold, Ui.FluxHighlight, .28);
            }
            else if (Kind == FluxButtonKind.Accent)
            {
                back = Ui.On(Ui.Carbon, Ui.Cyan, .12); fore = Ui.Cyan; border = Ui.CyanDim;
            }
            else if (Kind == FluxButtonKind.Danger)
            {
                back = Ui.On(Ui.Carbon, Ui.Error, .13); fore = Ui.Error; border = Ui.Blend(Ui.Carbon, Ui.Error, .45);
            }
            else if (Kind == FluxButtonKind.Ghost)
            {
                // Honor an explicitly assigned ForeColor (favorite stars tint
                // gold when active); untouched ghosts stay subdued. Resting-plate
                // ghosts receive a very quiet elevation so their silhouette is
                // present before the pointer arrives.
                back = RestingPlate ? Ui.Blend(BackColor, Ui.CarbonRaised, .72) : BackColor;
                fore = ForeColor == Ui.Spectral ? Ui.Muted : ForeColor;
                border = RestingPlate ? Ui.Blend(BackColor, Ui.StructureSoft, .72) : back;
            }
            else if (Kind == FluxButtonKind.Nav)
            {
                back = Selected ? Ui.CarbonRaised : BackColor;
                fore = Selected ? Ui.GoldDim : Ui.Muted;
                border = back;
            }
            else if (Kind == FluxButtonKind.Outline)
            {
                back = Ui.On(Ui.Carbon, Ui.Gold, .07); fore = Ui.GoldDim; border = Ui.Blend(Ui.GoldDim, Ui.Gold, .45);
            }
            if (!Enabled)
            {
                back = Kind == FluxButtonKind.Nav || Kind == FluxButtonKind.Ghost ? BackColor : Ui.Carbon;
                fore = Ui.Faint;
                border = Kind == FluxButtonKind.Nav || Kind == FluxButtonKind.Ghost ? back : Ui.StructureSoft;
            }
            if (SystemInformation.HighContrast)
            {
                bool emphasized = Kind == FluxButtonKind.Primary || Selected;
                back = emphasized && Enabled ? SystemColors.Highlight : SystemColors.Control;
                fore = !Enabled ? SystemColors.GrayText : emphasized ? SystemColors.HighlightText : SystemColors.ControlText;
                border = SystemColors.ControlText;
            }
        }

        private void Colors(out Color back, out Color fore, out Color border)
        {
            BaseColors(out back, out fore, out border);
            if (!Enabled || SystemInformation.HighContrast) return;
            double hoverT = motion.HoverValue;
            double pressT = motion.PressValue;
            if (hoverT > .001)
            {
                double hoverAmount = Kind == FluxButtonKind.Primary ? .08 :
                    Kind == FluxButtonKind.Nav ? (Selected ? .04 : .075) :
                    Kind == FluxButtonKind.Ghost ? .05 : .07;
                Color hoverBack = Kind == FluxButtonKind.Primary ? Ui.Blend(back, Color.White, hoverAmount) :
                    Ui.Blend(back, Ui.Spectral, hoverAmount);
                back = Ui.Blend(back, hoverBack, hoverT);
                if (HoverForeColor.HasValue)
                    fore = Ui.Blend(fore, HoverForeColor.Value, hoverT);
                else if (Kind == FluxButtonKind.Nav || (Kind == FluxButtonKind.Ghost && fore == Ui.Muted))
                {
                    Color lit = Ui.Spectral;
                    fore = Color.FromArgb(
                        (int)(fore.R + (lit.R - fore.R) * hoverT),
                        (int)(fore.G + (lit.G - fore.G) * hoverT),
                        (int)(fore.B + (lit.B - fore.B) * hoverT));
                }
            }
            if (pressT > .001)
            {
                Color pressBack = Kind == FluxButtonKind.Primary ? Ui.Blend(back, Ui.Ink, .16) : Ui.Blend(back, Ui.Ink, .22);
                back = Ui.Blend(back, pressBack, pressT);
            }
        }

        protected override void OnPaint(PaintEventArgs e)
        {
            var g = e.Graphics;
            g.SmoothingMode = SmoothingMode.AntiAlias;
            Color back, fore, border;
            Colors(out back, out fore, out border);
            var bounds = new Rectangle(0, 0, Width - 1, Height - 1);

            // Rule 2: the full client rectangle is always filled first.  The
            // rounded silhouette then sits on a known surface, so the corner
            // pixels are deliberate rather than residue.
            Color baseSurface = Kind == FluxButtonKind.Nav || Kind == FluxButtonKind.Ghost ? BackColor :
                Parent != null && Parent.BackColor.A == 255 ? Parent.BackColor : Ui.Obsidian;
            var backdrop = Parent as PrismPanel;
            if (backdrop != null)
                backdrop.PaintBackdrop(g, this);
            else if (!InheritBackdrop || !PrismPanel.PaintAncestorBackdrop(g, this))
                using (var brush = new SolidBrush(baseSurface))
                    g.FillRectangle(brush, ClientRectangle);

            if (ReturnGlow && Motion.AtmosphereEnabled && !Prism.HighContrast && Visible)
            {
                Motion.RegisterAtmosphere(this);
                Materials.PaintGlow(g, ClientRectangle, Ui.Gold, (int)(36 + 18 * Math.Sin(Motion.AtmospherePhase * Math.PI * 2)), .42, .5, .62, .84);
            }
            int buttonRadius = Pill ? Math.Min(bounds.Width, bounds.Height) / 2 : Ui.Radius;
            if (Kind == FluxButtonKind.Nav)
            {
                // Hover is driven by the eased motion channel so the plate,
                // hairline and inlay preview fade in and out together instead
                // of popping on enter and vanishing on leave.
                // Icon-only Nav buttons (the header Settings glyph) are small
                // squares: use symmetric insets so the plate centers on the
                // client area.
                var navBounds = IconOnly
                    ? new Rectangle(2, 2, Math.Max(1, Width - 5), Math.Max(1, Height - 5))
                    : new Rectangle(3, 2, Math.Max(1, Width - 7), Math.Max(1, Height - 5));
                double hoverT = Enabled && !SystemInformation.HighContrast ? motion.HoverValue : 0;
                if (Selected || hoverT > .001)
                    using (var path = Ui.Rounded(navBounds, Math.Min(Ui.Radius, Math.Max(2, navBounds.Height / 2))))
                    {
                        using (var brush = new LinearGradientBrush(navBounds,
                            Ui.Blend(back, Color.White, Selected ? .035 : .03 * hoverT), Ui.Blend(back, Ui.Ink, Selected ? .06 : .04 * hoverT), 90f))
                            g.FillPath(brush, path);
                        Color edge = Selected ? Ui.Blend(back, Ui.Gold, .16 + .12 * hoverT) :
                            Ui.Blend(BackColor, Ui.Spectral, .13 * hoverT);
                        Ui.StrokePath(g, path, edge, 1);
                    }
                // The selection inlay is list-row chrome: on icon-only buttons
                // it would paint a stray gold sliver across the centered glyph.
                int inlayH = Math.Max(1, Height - 16);
                if (Selected && !IconOnly)
                {
                    // Precision gold inlay: metallic specular strip, not flat paint.
                    var accent = new Rectangle(7, 8, 3, inlayH);
                    using (var path = Ui.Rounded(accent, 2))
                    using (var brush = Materials.GoldSpecular(accent, true))
                        g.FillPath(brush, path);
                }
                else if (!IconOnly && hoverT > .001)
                {
                    // Hover previews the selection inlay: a muted gold sliver
                    // that grows from the row's center.
                    int h = Math.Max(2, (int)(inlayH * (.35 + .4 * hoverT)));
                    var accent = new Rectangle(7, (Height - h) / 2, 3, h);
                    using (var path = Ui.Rounded(accent, 2))
                        Ui.FillPath(g, path, Ui.Blend(back, Ui.GoldDim, .9 * hoverT));
                }
            }
            else if (Kind == FluxButtonKind.Ghost)
            {
                if ((hover || RestingPlate) && Enabled)
                    using (var path = Ui.Rounded(bounds, buttonRadius))
                    {
                        Ui.FillPath(g, path, back);
                        if (RestingPlate)
                        {
                            Color plateEdge = hover ? Ui.Blend(border, Ui.GoldDim, .34) : border;
                            Ui.StrokePath(g, path, plateEdge, hover ? 1.15f : .8f);
                            if (!SystemInformation.HighContrast)
                                Materials.PaintGlow(g, bounds, Ui.Gold, hover ? 13 : 5, .28, .12, .58, .62);
                        }
                    }
            }
            else
            {
                bool metal = !Pill && backdrop != null && backdrop.Material == MaterialKind.BrushedPanel && !SystemInformation.HighContrast;
                using (var path = metal ? Materials.MachinedEdge(bounds, Ui.S(9)) : Ui.Rounded(bounds, buttonRadius))
                {
                    if (Kind == FluxButtonKind.Primary && Enabled && !SystemInformation.HighContrast)
                    {
                        // Surgical gold: a specular metallic ramp keyed off the
                        // interpolated interaction color so press/hover still read.
                        if (metal)
                        {
                            var state = g.Save();
                            g.SetClip(path, CombineMode.Intersect);
                            Materials.PaintSatinButton(g, ClientRectangle, true);
                            g.Restore(state);
                        }
                        else using (var brush = Materials.GoldSpecular(ClientRectangle, true))
                            g.FillPath(brush, path);
                        double darken = motion.PressValue;
                        double lift = motion.HoverValue * (1 - darken);
                        if (darken > .001)
                            using (var shade = new SolidBrush(Ui.WithAlpha(Ui.Ink, (int)(48 * darken))))
                                g.FillPath(shade, path);
                        else if (lift > .001)
                            using (var shade = new SolidBrush(Ui.WithAlpha(Color.White, (int)(16 * lift))))
                                g.FillPath(shade, path);
                    }
                    else if (Kind != FluxButtonKind.Primary && Kind != FluxButtonKind.Nav && back.A == 255)
                    {
                        using (var brush = new LinearGradientBrush(bounds,
                            Ui.Blend(back, Color.White, .032), Ui.Blend(back, Ui.Ink, .105), 90f))
                            g.FillPath(brush, path);
                    }
                    else Ui.FillPath(g, path, back);
                    Color edge = hover && Enabled && border != back ?
                        Ui.Blend(border, Kind == FluxButtonKind.Primary ? Color.White : fore, .16) : border;
                    if (edge != back) Ui.StrokePath(g, path, edge, 1);
                    if (!Pill && !metal && Enabled && !pressed && Height > 8)
                        using (var pen = new Pen(Ui.Blend(back, Color.White,
                            Kind == FluxButtonKind.Primary ? .12 : .055), 1))
                            g.DrawLine(pen, buttonRadius + 2, 1, Math.Max(buttonRadius + 2, Width - buttonRadius - 3), 1);
                }
            }

            if (attentionPulse && Enabled)
            {
                int origin = attentionOrigin < 0 ? Environment.TickCount : attentionOrigin;
                int elapsed = Environment.TickCount - origin;
                double phase = (elapsed % AttentionPulsePeriodMilliseconds) / (double)AttentionPulsePeriodMilliseconds;
                double wave = .5 - .5 * Math.Cos(phase * Math.PI * 2);
                using (var pulsePath = Ui.Rounded(bounds, buttonRadius))
                {
                    using (var wash = new SolidBrush(Ui.WithAlpha(Ui.Gold, 3 + (int)(7 * wave))))
                        g.FillPath(wash, pulsePath);
                    using (var pen = new Pen(Ui.WithAlpha(Ui.Gold, 15 + (int)(30 * wave)), Math.Max(1.1f, Ui.S(1.2f))))
                        g.DrawPath(pen, pulsePath);
                }
            }

            string caption = UppercaseCaption ? Text.ToUpperInvariant() : Text;
            int x = Ui.S(Kind == FluxButtonKind.Nav ? 16 : 11);
            if (Icon != FluxIcon.None)
            {
                var iconRect = IconOnly ? new Rectangle((Width - iconSize) / 2, (Height - iconSize) / 2, iconSize, iconSize)
                    : new Rectangle(x - 1, (Height - iconSize) / 2, iconSize, iconSize);
                if (!IconOnly && Kind != FluxButtonKind.Nav && TextAlignCenteredWithIcon)
                {
                    // Icon + caption are centered as one group, matching the
                    // reference action buttons.
                    int textWidth = TextRenderer.MeasureText(caption ?? "", Font).Width;
                    int group = iconSize + Ui.S(6) + textWidth;
                    int start = Math.Max(Ui.S(8), (Width - group) / 2);
                    iconRect.X = start;
                    x = start;
                }
                Color iconColor = Enabled && !SystemInformation.HighContrast && IconTint.HasValue
                    ? Ui.Blend(fore, IconTint.Value, .65) : fore;
                FluxIcons.Draw(g, Icon, iconRect, iconColor, Math.Max(1.6f, 1.6f * Ui.Scale));
                x += iconSize + Ui.S(6);
            }
            if (!IconOnly)
            {
                var flags = TextFormatFlags.VerticalCenter | TextFormatFlags.NoPrefix |
                    TextFormatFlags.EndEllipsis;
                flags |= Kind == FluxButtonKind.Nav ? TextFormatFlags.Left : TextFormatFlags.HorizontalCenter;
                // Narrow captionless buttons keep only a whisper of side chrome;
                // the previous 15 px allowance ellipsized even the word "Reset"
                // at the widths the rows assign.
                int textLeft = Icon == FluxIcon.None ? 4 : x;
                int textRight = TrailingIcon != FluxIcon.None ? Width - Ui.S(28) : Width - 5;
                if (Icon != FluxIcon.None && TextAlignCenteredWithIcon && Kind != FluxButtonKind.Nav)
                {
                    flags = (flags & ~TextFormatFlags.HorizontalCenter) | TextFormatFlags.Left;
                }
                DrawMarqueeText(g, caption, Font, new Rectangle(textLeft, 0,
                    Math.Max(1, textRight - textLeft), Height), fore, flags);
            }
            if (!IconOnly && TrailingIcon != FluxIcon.None)
            {
                int tSize = Math.Max(Ui.S(12), Math.Min(Ui.S(15), Height / 3));
                var tRect = new Rectangle(Width - Ui.S(14) - tSize, (Height - tSize) / 2, tSize, tSize);
                Color tColor = Enabled ? Ui.WithAlpha(fore, 215) : fore;
                FluxIcons.Draw(g, TrailingIcon, tRect, tColor, Math.Max(1.5f, 1.5f * Ui.Scale));
            }
            if (Focused && Enabled)
                Prism.FocusRing(g, IconOnly
                    ? new Rectangle(2, 3, Width - 5, Height - 7)
                    : new Rectangle(3, 3, Width - 7, Height - 7));
        }
    }

    internal sealed class FluxToggle : Control
    {
        private bool checkedState;
        private readonly MotionChannel position;
        private readonly MotionChannel hoverGlow;
        public event EventHandler CheckedChanged;
        public bool Checked
        {
            get { return checkedState; }
            set
            {
                if (checkedState == value) return;
                checkedState = value;
                position.To(value ? 1 : 0, Motion.ToggleMs, true);
                Invalidate();
                var changed = CheckedChanged;
                if (changed != null) changed(this, EventArgs.Empty);
            }
        }

        public FluxToggle()
        {
            SetStyle(ControlStyles.UserPaint | ControlStyles.AllPaintingInWmPaint |
                ControlStyles.OptimizedDoubleBuffer | ControlStyles.Selectable, true);
            Size = new Size(Ui.S(36), Ui.S(20));
            BackColor = Ui.Obsidian;
            TabStop = true;
            Cursor = Cursors.Hand;
            position = new MotionChannel(this);
            hoverGlow = new MotionChannel(this);
        }

        protected override void OnClick(EventArgs e)
        {
            if (Enabled) Checked = !Checked;
            base.OnClick(e);
        }

        protected override void OnKeyDown(KeyEventArgs e)
        {
            if (e.KeyCode == Keys.Space || e.KeyCode == Keys.Enter)
            {
                Checked = !Checked;
                e.SuppressKeyPress = true;
            }
            base.OnKeyDown(e);
        }

        protected override void OnMouseEnter(EventArgs e) { hoverGlow.To(1, Motion.HoverMs); Invalidate(); base.OnMouseEnter(e); }
        protected override void OnMouseLeave(EventArgs e) { hoverGlow.To(0, Motion.HoverMs); Invalidate(); base.OnMouseLeave(e); }

        protected override void OnPaint(PaintEventArgs e)
        {
            var g = e.Graphics;
            g.SmoothingMode = SmoothingMode.AntiAlias;
            var host = Parent as LookPillar;
            if (host != null)
                host.PaintChildBackdrop(g, this);
            else
                using (var brush = new SolidBrush(BackColor))
                    g.FillRectangle(brush, ClientRectangle);
            var track = new Rectangle(1, 1, Width - 3, Height - 3);
            double posT = position.Value;
            double hoverT = hoverGlow.Value;
            Color fill;
            if (!Enabled) fill = Ui.Carbon;
            else
            {
                Color off = Ui.Blend(Ui.StructureSoft, Ui.Structure, .28 + .42 * hoverT);
                Color on = Ui.Blend(Ui.Gold, Ui.FluxHighlight, .06 + .10 * hoverT);
                fill = Ui.Blend(off, on, posT);
            }
            Color edgeOff = Ui.Blend(Ui.Structure, Ui.Spectral, .08 + .10 * hoverT);
            Color edgeOn = Ui.Blend(Ui.FluxHighlight, Ui.Gold, .20);
            Color edge = !Enabled ? Ui.StructureSoft : Ui.Blend(edgeOff, edgeOn, posT);
            using (var path = Ui.Rounded(track, track.Height / 2))
            {
                Ui.FillPath(g, path, fill);
                if (Enabled && posT > .05 && !Prism.HighContrast)
                    using (var sheen = new LinearGradientBrush(track,
                        Color.FromArgb((int)(42 * posT), Color.White),
                        Color.FromArgb((int)(28 * posT), Ui.Ink), 90f))
                        g.FillPath(sheen, path);
                Ui.StrokePath(g, path, edge, 1f);
            }
            int knob = track.Height - 4;
            int xOff = track.Left + 2, xOn = track.Right - knob - 2;
            int x = xOff + (int)Math.Round((xOn - xOff) * posT);
            int y = track.Top + 2;
            if (Enabled && !Prism.HighContrast)
                using (var shadow = new SolidBrush(Color.FromArgb(62, Ui.Ink)))
                    g.FillEllipse(shadow, x, y + 1, knob, knob);
            Color knobColor = !Enabled ? Ui.Faint : Ui.Blend(Color.FromArgb(245, 242, 250), Color.White, posT);
            using (var brush = new SolidBrush(knobColor))
                g.FillEllipse(brush, x, y, knob, knob);
            if (Focused) Prism.FocusRing(g, new Rectangle(0, 0, Width - 1, Height - 1));
        }
    }

    internal sealed class FluxSlider : Control
    {
        private double minimum, maximum = 100, value;
        private bool dragging;
        public bool WholeFrames;
        private readonly MotionChannel press;
        private readonly MotionChannel hoverGlow;
        public event EventHandler ValueChanged;
        // Fired when the user double-clicks the slider surface.  Hosts with a
        // domain-neutral value (PrecisionControl) subscribe and apply their
        // own neutral; without a subscriber the slider falls back to zero
        // clamped into range, matching the signed-center resting position.
        public event EventHandler ResetRequested;
        // SPECTRIX uses these purely semantic adjustment notifications to hold
        // the inspected region stable during drag/keyboard edits.  They carry no
        // parameter values and never alter command behavior.
        public event EventHandler AdjustmentStarted;
        public event EventHandler AdjustmentEnded;
        public double Step { get; set; }
        public bool Signed { get; set; }
        public Color Accent { get; set; }
        public bool MouseWheelAdjust { get; set; }

        public double Minimum
        {
            get { return minimum; }
            set { minimum = value; CoerceValue(); Invalidate(); }
        }
        public double Maximum
        {
            get { return maximum; }
            set { maximum = value; CoerceValue(); Invalidate(); }
        }
        public double Value
        {
            get { return value; }
            set
            {
                double coerced = Math.Max(minimum, Math.Min(maximum, WholeFrames ? Math.Round(value) : value));
                if (Math.Abs(this.value - coerced) < .0000001) return;
                this.value = coerced;
                Invalidate();
                var changed = ValueChanged;
                if (changed != null) changed(this, EventArgs.Empty);
            }
        }

        public FluxSlider()
        {
            SetStyle(ControlStyles.UserPaint | ControlStyles.AllPaintingInWmPaint |
                ControlStyles.OptimizedDoubleBuffer | ControlStyles.Selectable, true);
            Height = Ui.S(28);
            BackColor = Ui.Obsidian;
            TabStop = true;
            AccessibleRole = AccessibleRole.Slider;
            press = new MotionChannel(this);
            Step = 1;
            Accent = Ui.Gold;
            Cursor = Cursors.Hand;
            hoverGlow = new MotionChannel(this);
        }

        protected override AccessibleObject CreateAccessibilityInstance()
        {
            return new SliderAccessibleObject(this);
        }

        internal bool RestorationFlare;
        private sealed class SliderAccessibleObject : ControlAccessibleObject
        {
            private readonly FluxSlider slider;
            public SliderAccessibleObject(FluxSlider owner) : base(owner) { slider = owner; }
            public override AccessibleRole Role { get { return AccessibleRole.Slider; } }
            public override string Name { get { return string.IsNullOrEmpty(slider.AccessibleName) ? "Slider" : slider.AccessibleName; } }
            public override string Value
            {
                get { return slider.Value.ToString("0.###", CultureInfo.InvariantCulture); }
            }
            public override string DefaultAction { get { return "Adjust"; } }
        }

        private void CoerceValue() { value = Math.Max(minimum, Math.Min(maximum, value)); }
        private double Fraction(double number)
        {
            double span = maximum - minimum;
            return span <= 0 ? 0 : (number - minimum) / span;
        }

        private void SetFromX(int x)
        {
            int left = Ui.S(12), right = Width - Ui.S(12);
            double fraction = Math.Max(0, Math.Min(1, (x - left) / (double)Math.Max(1, right - left)));
            Value = minimum + (maximum - minimum) * fraction;
        }

        protected override void OnMouseDown(MouseEventArgs e)
        {
            if (e.Button == MouseButtons.Left && Enabled)
            {
                if (e.Clicks >= 2 && !WholeFrames)
                {
                    // The second click of a double-click must not re-jump the
                    // value to the pointer position; it resets instead.
                    dragging = false;
                    Capture = false;
                    var reset = ResetRequested;
                    if (reset != null) reset(this, EventArgs.Empty);
                    else Value = Math.Max(minimum, Math.Min(maximum, 0));
                    base.OnMouseDown(e);
                    return;
                }
                Focus();
                dragging = true;
                press.To(1, Motion.PressMs);
                Capture = true;
                var started = AdjustmentStarted;
                if (started != null) started(this, EventArgs.Empty);
                SetFromX(e.X);
            }
            base.OnMouseDown(e);
        }

        protected override void OnMouseMove(MouseEventArgs e)
        {
            if (dragging && Enabled) SetFromX(e.X);
            base.OnMouseMove(e);
        }

        protected override void OnMouseUp(MouseEventArgs e)
        {
            if (e.Button == MouseButtons.Left)
            {
                bool wasDragging = dragging;
                press.To(0, Motion.PressMs);
                dragging = false;
                Capture = false;
                if (wasDragging)
                {
                    var ended = AdjustmentEnded;
                    if (ended != null) ended(this, EventArgs.Empty);
                }
            }
            base.OnMouseUp(e);
        }

        protected override void OnMouseEnter(EventArgs e) { hoverGlow.To(1, Motion.HoverMs); Invalidate(); base.OnMouseEnter(e); }
        protected override void OnMouseLeave(EventArgs e) { hoverGlow.To(0, Motion.HoverMs); Invalidate(); base.OnMouseLeave(e); }

        protected override void OnMouseWheel(MouseEventArgs e)
        {
            if (MouseWheelAdjust && Enabled)
            {
                Value += (e.Delta > 0 ? Step : -Step);
                ((HandledMouseEventArgs)e).Handled = true;
            }
            base.OnMouseWheel(e);
        }

        protected override bool IsInputKey(Keys keyData)
        {
            Keys key = keyData & Keys.KeyCode;
            return (WholeFrames && key >= Keys.PageUp && key <= Keys.Down) || base.IsInputKey(keyData);
        }
        protected override void OnMouseCaptureChanged(EventArgs e)
        {
            if (!Capture && dragging) { dragging = false; press.To(0, Motion.PressMs); }
            base.OnMouseCaptureChanged(e);
        }
        protected override void OnKeyDown(KeyEventArgs e)
        {
            double step = e.Shift && !WholeFrames ? Step / 10.0 : Step;
            bool adjusting = e.KeyCode == Keys.Left || e.KeyCode == Keys.Down || e.KeyCode == Keys.Right || e.KeyCode == Keys.Up ||
                e.KeyCode == Keys.PageDown || e.KeyCode == Keys.PageUp || e.KeyCode == Keys.Home || e.KeyCode == Keys.End;
            if (adjusting)
            {
                var started = AdjustmentStarted;
                if (started != null) started(this, EventArgs.Empty);
            }
            if (e.KeyCode == Keys.Left || e.KeyCode == Keys.Down) { Value -= step; e.SuppressKeyPress = true; }
            else if (e.KeyCode == Keys.Right || e.KeyCode == Keys.Up) { Value += step; e.SuppressKeyPress = true; }
            else if (e.KeyCode == Keys.PageDown) { Value -= Step * 10; e.SuppressKeyPress = true; }
            else if (e.KeyCode == Keys.PageUp) { Value += Step * 10; e.SuppressKeyPress = true; }
            else if (e.KeyCode == Keys.Home) { Value = minimum; e.SuppressKeyPress = true; }
            else if (e.KeyCode == Keys.End) { Value = maximum; e.SuppressKeyPress = true; }
            base.OnKeyDown(e);
        }

        protected override void OnKeyUp(KeyEventArgs e)
        {
            var ended = AdjustmentEnded;
            if (ended != null) ended(this, EventArgs.Empty);
            base.OnKeyUp(e);
        }

        protected override void OnPaint(PaintEventArgs e)
        {
            var g = e.Graphics;
            g.SmoothingMode = SmoothingMode.AntiAlias;
            using (var brush = new SolidBrush(BackColor))
                g.FillRectangle(brush, ClientRectangle);
            int cy = Height / 2;
            int left = Ui.S(12), right = Width - Ui.S(12);
            int span = Math.Max(1, right - left);
            int rail = Math.Max(5, Ui.S(6));
            bool contrast = Prism.HighContrast;

            if (RestorationFlare && Enabled && !contrast && span > 2)
            {
                // A soft violet halo follows the restoration amount.
                float focus = left + span * (float)((Value - Minimum) / Math.Max(.001, Maximum - Minimum));
                using (var halo = new GraphicsPath())
                {
                    halo.AddEllipse(focus - span * .48f, cy - Height * .52f, span * .96f, Height * 1.04f);
                    using (var glow = new PathGradientBrush(halo))
                    {
                        glow.CenterColor = Color.FromArgb(170, 159, 96, 255);
                        glow.SurroundColors = new[] { Color.FromArgb(0, 112, 65, 212) };
                        g.FillPath(glow, halo);
                    }
                }
            }
            // Recessed well versus a filled selection.  The resting track is
            // darker than the surface so the control reads as something you
            // can grab, not as a progress decoration.
            var track = new Rectangle(left, cy - rail / 2, span, rail);
            using (var path = Ui.Rounded(track, rail / 2))
            {
                if (contrast)
                    using (var brush = new SolidBrush(SystemColors.Window))
                        g.FillPath(brush, path);
                else
                    using (var brush = new LinearGradientBrush(track, Ui.Ink, Ui.Blend(Ui.Ink, Ui.Carbon, .55), 90f))
                        g.FillPath(brush, path);
                Ui.StrokePath(g, path, contrast ? SystemColors.WindowText : Enabled ? Ui.Blend(Ui.Structure, Ui.Spectral, .28) : Ui.StructureSoft, 1f);
            }

            double startFraction = Signed && minimum < 0 && maximum > 0 ? Fraction(0) : 0;
            double valueFraction = Fraction(value);
            int sx = left + (int)Math.Round(span * Math.Min(startFraction, valueFraction));
            int ex = left + (int)Math.Round(span * Math.Max(startFraction, valueFraction));
            bool atNeutral = Signed && minimum < 0 && maximum > 0 && Math.Abs(value) < .000001;
            if (!atNeutral && ex - sx > 0)
            {
                var active = new Rectangle(sx, cy - rail / 2, ex - sx, rail);
                using (var path = Ui.Rounded(active, rail / 2))
                {
                    if (!Enabled) Ui.FillPath(g, path, Ui.Structure);
                    else if (contrast)
                        using (var brush = new SolidBrush(SystemColors.Highlight))
                            g.FillPath(brush, path);
                    else
                        using (var brush = new LinearGradientBrush(active,
                            Ui.Blend(Accent, Ui.Ink, .25), Ui.Blend(Accent, Color.White, .18), 90f))
                            g.FillPath(brush, path);
                }
            }
            if (Signed && minimum < 0 && maximum > 0)
            {
                int zero = left + (int)Math.Round(span * Fraction(0));
                int tick = Ui.S(7);
                using (var pen = new Pen(contrast ? SystemColors.WindowText : Ui.Gold, Math.Max(1.4f, Ui.S(1.4f))))
                    g.DrawLine(pen, zero, cy - tick, zero, cy + tick);
            }

            // Instrument thumb: a metal rim, an accent body, and a center
            // mark.  Hover and drag enlarge it; keyboard focus keeps the
            // shared focus ring.  Disabled thumbs stay drawn, not hollow.
            double glowT = Math.Max(hoverGlow.Value, press.Value);
            int hx = left + (int)Math.Round(span * valueFraction);
            int radius = (int)Math.Round(Ui.S(8) + glowT * Ui.S(1.5f) - press.Value * Ui.S(1));
            if (glowT > .01 && Enabled && !contrast)
                using (var glow = new SolidBrush(Ui.WithAlpha(Accent, (int)(48 * glowT))))
                    g.FillEllipse(glow, hx - radius - 4, cy - radius - 4, (radius + 4) * 2, (radius + 4) * 2);
            using (var brush = new SolidBrush(Color.FromArgb(110, 0, 0, 0)))
                g.FillEllipse(brush, hx - radius + Ui.S(1), cy - radius + Ui.S(2), radius * 2, radius * 2);
            Color body = !Enabled ? Ui.Structure : contrast ? SystemColors.Highlight : Accent;
            Color rim = !Enabled ? Ui.Faint : contrast ? SystemColors.HighlightText : Ui.Spectral;
            using (var brush = new SolidBrush(rim))
                g.FillEllipse(brush, hx - radius, cy - radius, radius * 2, radius * 2);
            int inset = Math.Max(2, Ui.S(2));
            using (var brush = new SolidBrush(body))
                g.FillEllipse(brush, hx - radius + inset, cy - radius + inset, radius * 2 - inset * 2, radius * 2 - inset * 2);
            int pupil = Math.Max(3, Ui.S(3));
            using (var brush = new SolidBrush(contrast ? SystemColors.HighlightText : Enabled ? Ui.Ink : Ui.Faint))
                g.FillEllipse(brush, hx - pupil / 2, cy - pupil / 2, pupil, pupil);
            if (Focused) Prism.FocusRing(g, new Rectangle(1, 1, Width - 3, Height - 3));
        }
    }

    internal class FluxInputWell : FluxPanel
    {
        internal readonly FluxTextBox Input;
        private readonly MotionChannel focus;
        protected virtual int Reserve { get { return Input != null && Input.Multiline ? Ui.S(10) : 0; } }
        private bool movingThumb;
        private int wheelDelta;
        internal bool ScrollDocument(int delta)
        {
            if (!Input.Multiline || !Input.ReadOnly || !Input.IsHandleCreated) return false;
            wheelDelta += delta;
            int ticks = wheelDelta / 120;
            wheelDelta %= 120;
            int step = SystemInformation.MouseWheelScrollLines;
            if (step < 0) step = Math.Max(1, Input.ClientSize.Height / LinePitch - 1);
            if (ticks != 0 && step != 0)
            {
                SendMessage(Input.Handle, 0xB6, IntPtr.Zero, new IntPtr(-ticks * step));
                Invalidate();
            }
            return true;
        }

        protected override void WndProc(ref Message m)
        {
            if (m.Msg == 0x20A && Input != null && ScrollDocument((short)(m.WParam.ToInt64() >> 16))) return;
            base.WndProc(ref m);
        }

        // EDIT retains text selection, keyboard navigation and IME handling.
        // Its wrapped display lines drive the thin, draggable scroll indicator.
        [System.Runtime.InteropServices.DllImport("user32.dll")]
        private static extern IntPtr SendMessage(IntPtr hwnd, int message, IntPtr wParam, IntPtr lParam);

        // Use the GDI line pitch so the well ends at a full line and
        // thumb travel accounts for exactly the visible rows.
        private int LinePitch
        {
            get
            {
                return Math.Max(1, TextRenderer.MeasureText("Ag", Input.Font, Size.Empty,
                    TextFormatFlags.NoPadding | TextFormatFlags.SingleLine).Height);
            }
        }
        private int Lines(int message)
        {
            return SendMessage(Input.Handle, message, IntPtr.Zero, IntPtr.Zero).ToInt32();
        }
        private void ScrollIndicator(Graphics g, int pointerY)
        {
            if (!Input.Multiline || !Input.IsHandleCreated || Input.Height <= 0) return;
            int visible = Math.Max(1, Input.ClientSize.Height / LinePitch);
            int lines = Lines(0xBA); // EM_GETLINECOUNT, including word wrap
            if (lines <= visible) return;
            int first = Lines(0xCE); // EM_GETFIRSTVISIBLELINE
            int size = Math.Min(Input.Height, Math.Max(Ui.S(14), Input.Height * visible / lines));
            int travel = Input.Height - size;
            if (g == null)
            {
                double fraction = Math.Max(0, Math.Min(1, (pointerY - Input.Top - size / 2.0) / Math.Max(1, travel)));
                int delta = (int)Math.Round(fraction * (lines - visible)) - first;
                SendMessage(Input.Handle, 0xB6, IntPtr.Zero, new IntPtr(delta)); // EM_LINESCROLL
                return;
            }
            int y = Input.Top + Math.Min(travel, (int)Math.Round(travel * (double)first / (lines - visible)));
            using (var path = Ui.Rounded(new Rectangle(Width - Ui.S(11), y, Ui.S(4), size), Ui.S(2)))
                Ui.FillPath(g, path, Ui.Blend(Ui.Structure, Ui.Muted, movingThumb ? .65 : .36));
        }
        protected override void OnMouseDown(MouseEventArgs e)
        {
            base.OnMouseDown(e);
            movingThumb = Input.Multiline && e.X > Input.Right && e.Button == MouseButtons.Left;
            if (movingThumb) { Input.Focus(); ScrollIndicator(null, e.Y); }
        }
        protected override void OnMouseMove(MouseEventArgs e)
        {
            if (movingThumb && Capture) ScrollIndicator(null, e.Y);
            base.OnMouseMove(e);
        }
        protected override void OnMouseCaptureChanged(EventArgs e)
        {
            if (!Capture) { movingThumb = false; Invalidate(); }
            base.OnMouseCaptureChanged(e);
        }
        internal FluxInputWell(FluxTextBox input)
        {
            Input = input;
            focus = new MotionChannel(this);
            input.BorderStyle = BorderStyle.None;
            input.Dock = DockStyle.None;
            input.BackColor = Ui.Carbon;
            input.ForeColor = Ui.Spectral;
            input.Enter += delegate { focus.To(1, Motion.HoverMs); };
            input.Leave += delegate { focus.To(0, Motion.HoverMs); };
            Height = Math.Max(Ui.S(30), input.PreferredHeight + Ui.S(10));
            Width = input.Width;
            BackColor = Ui.Obsidian;
            Controls.Add(input);
            Click += delegate { Input.Focus(); };
        }
        protected override void OnLayout(LayoutEventArgs e)
        {
            base.OnLayout(e);
            if (Input == null) return;
            int px = Ui.S(7);
            int h = Input.PreferredHeight;
            if (Input.Multiline)
            {
                int available = Math.Max(1, Height - Ui.S(8)), pitch = LinePitch;
                h = available < pitch ? available : available - available % pitch;
            }
            Input.SetBounds(px, (Height - h) / 2, Math.Max(1, Width - px * 2 - Reserve), h);
        }
        protected override void OnPaint(PaintEventArgs e)
        {
            e.Graphics.Clear(Parent == null ? BackColor : Parent.BackColor);
            if (Width < 4 || Height < 4) return;
            e.Graphics.SmoothingMode = SmoothingMode.AntiAlias;
            using (var well = Ui.Rounded(new Rectangle(0, 0, Width - 1, Height - 1), Ui.S(7)))
            {
                Ui.FillPath(e.Graphics, well, Ui.Carbon);
                Ui.StrokePath(e.Graphics, well, Ui.Blend(Ui.Structure, Ui.Gold, focus.Value), 1);
            }
            ScrollIndicator(e.Graphics, 0);
        }
    }

    internal sealed class FluxNumberBox : FluxInputWell
    {
        private decimal number;
        private int places, carry;
        private bool pending;
        private readonly MotionChannel up, down;
        private decimal minimum, maximum = 100;
        internal decimal Increment = 1;
        internal decimal Minimum
        {
            get { return minimum; }
            set { minimum = value; maximum = Math.Max(value, maximum); Value = number; }
        }
        internal decimal Maximum
        {
            get { return maximum; }
            set { maximum = value; minimum = Math.Min(minimum, value); Value = number; }
        }
        protected override int Reserve { get { return Ui.S(18); } }
        internal event EventHandler ValueChanged;
        internal int DecimalPlaces { get { return places; } set { places = value; Format(); } }
        internal decimal Value
        {
            get { Commit(); return number; }
            set
            {
                decimal next = Math.Max(Minimum, Math.Min(Maximum, value));
                bool changed = next != number;
                number = next;
                Format();
                if (changed && ValueChanged != null) ValueChanged(this, EventArgs.Empty);
            }
        }
        internal FluxNumberBox() : base(new FluxTextBox { Font = Ui.Body, TextAlign = HorizontalAlignment.Right })
        {
            up = new MotionChannel(this);
            down = new MotionChannel(this);
            AccessibleRole = AccessibleRole.SpinButton;
            Input.TextChanged += delegate { pending = true; };
            Input.PreviewKeyDown += (s, e) => { if (e.KeyCode == Keys.Up || e.KeyCode == Keys.Down) e.IsInputKey = true; };
            Input.Leave += delegate { Commit(); };
            Input.KeyDown += (s, e) => {
                if (e.KeyCode == Keys.Up || e.KeyCode == Keys.Down)
                    StepBy(e.KeyCode == Keys.Up ? 1 : -1);
                else if (e.KeyCode == Keys.Enter) Commit();
                else return;
                e.SuppressKeyPress = true;
            };
            Input.MouseWheel += (s, e) => Wheel(e);
            Format();
        }
        protected override void OnHandleCreated(EventArgs e)
        {
            base.OnHandleCreated(e);
            Input.AccessibleName = AccessibleName;
        }
        private void Format()
        {
            Input.Text = number.ToString("F" + places, CultureInfo.CurrentCulture);
            pending = false;
        }
        internal void Commit()
        {
            if (!pending) return;
            decimal parsed;
            if (decimal.TryParse(Input.Text, NumberStyles.Number, CultureInfo.CurrentCulture, out parsed)) Value = parsed;
            else Format();
        }
        internal void StepBy(int count) { Value = Value + count * Increment; }
        internal void Wheel(MouseEventArgs e)
        {
            var handled = e as HandledMouseEventArgs;
            if (handled != null) handled.Handled = true;
            carry += e.Delta;
            if (Math.Abs(carry) >= 120) { StepBy(carry / 120); carry %= 120; }
        }
        protected override void OnMouseWheel(MouseEventArgs e) { Wheel(e); base.OnMouseWheel(e); }
        protected override void OnMouseDown(MouseEventArgs e)
        {
            base.OnMouseDown(e);
            Input.Focus();
            if (e.Button == MouseButtons.Left && e.X >= Width - Reserve - Ui.S(3)) StepBy(e.Y < Height / 2 ? 1 : -1);
        }
        protected override void OnMouseMove(MouseEventArgs e)
        {
            bool over = e.X >= Width - Reserve - Ui.S(3);
            up.To(over && e.Y < Height / 2 ? 1 : 0, Motion.HoverMs);
            down.To(over && e.Y >= Height / 2 ? 1 : 0, Motion.HoverMs);
            base.OnMouseMove(e);
        }
        protected override void OnMouseLeave(EventArgs e)
        {
            up.To(0, Motion.HoverMs);
            down.To(0, Motion.HoverMs);
            base.OnMouseLeave(e);
        }
        protected override void OnPaint(PaintEventArgs e)
        {
            base.OnPaint(e);
            int size = Math.Min(Height / 2, Ui.S(12));
            var r = new Rectangle(Width - Reserve, Height / 4 - size / 2, size, size);
            FluxIcons.Draw(e.Graphics, FluxIcon.ChevronUp, r, Ui.Blend(Ui.Muted, Ui.Gold, up.Value));
            r.Offset(0, Height / 2);
            FluxIcons.Draw(e.Graphics, FluxIcon.ChevronDown, r, Ui.Blend(Ui.Muted, Ui.Gold, down.Value));
        }
    }

    internal sealed class FluxToggleRow : FluxPanel
    {
        internal readonly FluxToggle Switch = new FluxToggle();
        internal bool Checked { get { return Switch.Checked; } set { Switch.Checked = value; } }
        internal FluxToggleRow()
        {
            BackColor = Ui.Obsidian;
            Font = Ui.Body;
            ForeColor = Ui.Spectral;
            Cursor = Cursors.Hand;
            Height = Ui.S(28);
            Margin = Padding.Empty;
            Switch.AccessibleRole = AccessibleRole.CheckButton;
            Controls.Add(Switch);
            TextChanged += delegate { Switch.AccessibleName = Text; Invalidate(); };
        }
        protected override void OnLayout(LayoutEventArgs e)
        {
            base.OnLayout(e);
            if (Switch != null) Switch.Location = new Point(Ui.S(2), (Height - Switch.Height) / 2);
        }
        protected override void OnClick(EventArgs e)
        {
            if (Enabled) { Switch.Focus(); Checked = !Checked; }
            base.OnClick(e);
        }
        protected override void OnPaint(PaintEventArgs e)
        {
            e.Graphics.Clear(BackColor);
            int x = Switch.Right + Ui.S(8);
            TextRenderer.DrawText(e.Graphics, Text, Font, new Rectangle(x, 0, Math.Max(1, Width - x), Height),
                Enabled ? ForeColor : Ui.Muted, TextFormatFlags.WordBreak | TextFormatFlags.VerticalCenter | TextFormatFlags.NoPrefix);
        }
    }

    // Window controls are outside the docking rectangle. The caption remains
    // draggable, and resizable tools retain native edge and corner hit tests.
    internal class FluxWindow : Form
    {
        internal Color Accent = Ui.Gold;
        internal FluxIcon Emblem = FluxIcon.Output;
        internal bool Resizable = true;
        private readonly FluxButton close;
        internal FluxWindow()
        {
            SetStyle(ControlStyles.ResizeRedraw | ControlStyles.OptimizedDoubleBuffer, true);
            FormBorderStyle = FormBorderStyle.None;
            ShowInTaskbar = false;
            StartPosition = FormStartPosition.CenterParent;
            BackColor = Ui.Obsidian;
            ForeColor = Ui.Spectral;
            Padding = new Padding(Ui.S(10), Ui.S(50), Ui.S(10), Ui.S(10));
            close = new FluxButton { Icon = FluxIcon.Close, IconOnly = true, Kind = FluxButtonKind.Ghost,
                Size = new Size(Ui.S(32), Ui.S(30)), AccessibleName = "Close", BackColor = Ui.Obsidian };
            close.Click += delegate { Close(); };
            Controls.Add(close);
            WindowMotion.Enter(this);
            BrandAssets.Apply(this);
        }
        protected override void OnResize(EventArgs e)
        {
            base.OnResize(e);
            if (close == null || Width < 12 || Height < 12) return;
            close.Location = new Point(Width - Ui.S(47), Ui.S(9));
            using (var path = Ui.Rounded(ClientRectangle, Ui.S(14))) Region = new Region(path);
        }
        protected override void WndProc(ref Message m)
        {
            base.WndProc(ref m);
            if (m.Msg != 0x84 || m.Result != new IntPtr(1)) return;
            Point p = PointToClient(new Point(unchecked((int)m.LParam.ToInt64())));
            int edge = Resizable ? Ui.S(7) : 0;
            int x = p.X < edge ? -1 : p.X >= Width - edge ? 1 : 0;
            int y = p.Y < edge ? -1 : p.Y >= Height - edge ? 1 : 0;
            int hit = y < 0 ? 12 + (x < 0 ? 1 : x > 0 ? 2 : 0) :
                y > 0 ? 15 + (x < 0 ? 1 : x > 0 ? 2 : 0) : x < 0 ? 10 : x > 0 ? 11 : p.Y < Padding.Top ? 2 : 1;
            m.Result = new IntPtr(hit);
        }
        protected override bool ProcessCmdKey(ref Message msg, Keys keyData)
        {
            if (keyData == Keys.Escape) { Close(); return true; }
            return base.ProcessCmdKey(ref msg, keyData);
        }
        protected override void OnPaint(PaintEventArgs e)
        {
            base.OnPaint(e);
            var g = e.Graphics;
            g.Clear(BackColor);
            g.SmoothingMode = SmoothingMode.AntiAlias;
            using (var path = Ui.Rounded(new Rectangle(0, 0, Width - 1, Height - 1), Ui.S(14)))
            {
                Ui.StrokePath(g, path, Ui.Blend(Ui.Structure, Accent, .32), 1);
                using (var pen = new Pen(Accent, Ui.S(3))) g.DrawLine(pen, 2, Ui.S(18), 2, Height - Ui.S(18));
            }
            FluxIcons.Draw(g, Emblem, new Rectangle(Ui.S(20), Ui.S(15), Ui.S(19), Ui.S(19)), Accent);
            TextRenderer.DrawText(g, Text, Ui.DialogTitle, new Rectangle(Ui.S(48), 0, Width - Ui.S(104), Ui.S(49)), Ui.Spectral,
                TextFormatFlags.VerticalCenter | TextFormatFlags.NoPrefix | TextFormatFlags.EndEllipsis);
        }
    }

    internal class FluxTextBox : TextBox
    {
        private string cueBanner = "";
        private bool composing;
        public string CueBanner
        {
            get { return cueBanner; }
            set { string next = value ?? ""; if (next != cueBanner) { cueBanner = next; Invalidate(); } }
        }

        protected override void OnTextChanged(EventArgs e)
        {
            base.OnTextChanged(e);
            if (!string.IsNullOrEmpty(cueBanner)) Invalidate();
        }

        protected override void WndProc(ref Message m)
        {
            if (m.Msg == 0x20A && Parent is FluxInputWell && ((FluxInputWell)Parent).ScrollDocument((short)(m.WParam.ToInt64() >> 16))) return;
            const int PaintClient = 0x000F, PrintClient = 0x0318, ImeStart = 0x010D, ImeEnd = 0x010E;
            if (m.Msg == ImeStart || m.Msg == ImeEnd)
            {
                composing = m.Msg == ImeStart;
                Invalidate();
            }
            base.WndProc(ref m);
            // Native cue text uses the Windows gray-text color even on a dark
            // edit surface. Leave caret, selection, IME and the value to EDIT.
            if ((m.Msg == PaintClient || m.Msg == PrintClient) && !composing && IsHandleCreated &&
                !string.IsNullOrEmpty(cueBanner) && TextLength == 0)
            {
                using (var g = m.WParam == IntPtr.Zero ? CreateGraphics() : Graphics.FromHdc(m.WParam))
                {
                    var bounds = ClientRectangle;
                    bounds.Inflate(-Ui.S(2), 0);
                    TextRenderer.DrawText(g, cueBanner, Font, bounds, Ui.Muted, BackColor,
                        TextFormatFlags.NoPrefix | TextFormatFlags.NoPadding | TextFormatFlags.SingleLine |
                        TextFormatFlags.VerticalCenter | TextFormatFlags.EndEllipsis);
                }
            }
            if (Multiline && Parent is FluxInputWell && (m.Msg == 0x20A || m.Msg == 0x115 ||
                m.Msg == 0xB6 || m.Msg == 0x100 || m.Msg == 0x102 || m.Msg == 0xC || m.Msg == 0x302 ||
                m.Msg == 0x300 || m.Msg == 0x303 || m.Msg == 0x304))
                Parent.Invalidate();
        }

    }

    // Action row appended below a picker's item list — the camera menu's
    // "Find cameras" / "Camera details…" / demo entries live here.
    internal sealed class PickerAction
    {
        public string Text;
        public Action Run;
        public bool Enabled = true;
        public override string ToString() { return Text; }
    }

    // Dismissal and activation are synchronous. Only the inert pixels fade.
    internal sealed class ClosingSurface : Form
    {
        protected override bool ShowWithoutActivation { get { return true; } }
        protected override CreateParams CreateParams
        {
            get
            {
                var cp = base.CreateParams;
                cp.ExStyle |= 0x08000000 | 0x20; // no activation, pass hit tests through
                return cp;
            }
        }
        private Bitmap frame;
        internal static void Fade(Control source, Form owner, double opacity)
        {
            if (!Motion.InteractionEnabled || !source.Visible || source.Width < 1 || source.Height < 1 ||
                owner == null || owner.IsDisposed || !owner.Visible || opacity <= 0) return;
            var copy = new ClosingSurface { FormBorderStyle = FormBorderStyle.None, ShowInTaskbar = false,
                StartPosition = FormStartPosition.Manual, Bounds = source.RectangleToScreen(source.ClientRectangle),
                BackColor = Ui.Void, Opacity = opacity, Enabled = false };
            try
            {
                copy.frame = new Bitmap(source.Width, source.Height);
                source.DrawToBitmap(copy.frame, source.ClientRectangle);
                if (source.Region != null) copy.Region = source.Region.Clone();
                int y = copy.Top;
                var phase = new MotionChannel(copy);
                phase.ValueChanged += delegate {
                    copy.Top = y + (int)Math.Round(Ui.S(6) * phase.Value);
                    copy.Opacity = opacity * (1 - phase.Value);
                };
                phase.Completed += copy.Dispose;
                copy.Show(owner);
                phase.To(1, Motion.DialogMs);
            }
            catch (Exception) { copy.Dispose(); }
        }
        protected override void OnPaint(PaintEventArgs e)
        {
            e.Graphics.Clear(BackColor);
            if (frame != null) e.Graphics.DrawImageUnscaled(frame, 0, 0);
        }
        protected override void Dispose(bool disposing)
        {
            if (disposing && frame != null) { frame.Dispose(); frame = null; }
            base.Dispose(disposing);
        }
    }

    internal static class WindowMotion
    {
        // Load runs after StartPosition is resolved, before the first visible paint.
        internal static MotionChannel Enter(Form form)
        {
            var phase = new MotionChannel(form);
            form.Load += delegate {
                int top = form.Top;
                int offset = Math.Max(0, Math.Min(Ui.S(8), Screen.FromControl(form).WorkingArea.Bottom - form.Bottom));
                phase.ValueChanged += delegate {
                    form.Top = top + (int)Math.Round(offset * (1 - phase.Value));
                    form.Opacity = .04 + .96 * phase.Value;
                };
                if (Motion.InteractionEnabled) phase.Snap(0);
                phase.To(1, Motion.DialogMs);
            };
            return phase;
        }
    }

    // Reusable fixed-height rows. The scroll strip never changes the native
    // client width, so drawing, accessory hit testing and keyboard paging agree.
    internal sealed class FluxList : Control
    {
        internal readonly List<object> Items = new List<object>();
        private int heightPerRow = Ui.S(34);
        internal int ItemHeight
        {
            get { return heightPerRow; }
            set { heightPerRow = Math.Max(1, value); Reveal(); Invalidate(); }
        }
        internal int ContentWidth { get { return RowWidth; } }
        internal event DrawItemEventHandler DrawItem;
        internal event EventHandler SelectedIndexChanged;
        internal Func<object, string> Display;
        private int index = -1, top, hot = -1, cooling = -1;
        private readonly MotionChannel hover, leave;
        private string prefix = "";
        private int typed;
        private bool dragging;
        internal FluxList()
        {
            SetStyle(ControlStyles.UserPaint | ControlStyles.AllPaintingInWmPaint | ControlStyles.OptimizedDoubleBuffer |
                ControlStyles.ResizeRedraw | ControlStyles.Selectable, true);
            AccessibleRole = AccessibleRole.List;
            TabStop = true;
            BackColor = Ui.Carbon;
            ForeColor = Ui.Spectral;
            Font = Ui.Body;
            hover = new MotionChannel(this);
            leave = new MotionChannel(this);
        }
        protected override AccessibleObject CreateAccessibilityInstance() { return new ListAccessibility(this); }
        private sealed class ListAccessibility : ControlAccessibleObject
        {
            private readonly FluxList list;
            internal ListAccessibility(FluxList owner) : base(owner) { list = owner; }
            public override int GetChildCount() { return list.Items.Count; }
            public override AccessibleObject GetChild(int i)
            {
                return i < 0 || i >= list.Items.Count ? null : new RowAccessibility(list, i);
            }
            public override AccessibleObject GetSelected() { return GetChild(list.SelectedIndex); }
            public override AccessibleObject GetFocused() { return list.Focused ? GetSelected() : null; }
        }
        private sealed class RowAccessibility : AccessibleObject
        {
            private readonly FluxList list;
            private readonly int index;
            internal RowAccessibility(FluxList owner, int i) { list = owner; index = i; }
            public override AccessibleObject Parent { get { return list.AccessibilityObject; } }
            public override AccessibleRole Role { get { return AccessibleRole.ListItem; } }
            public override string Name
            {
                get
                {
                    if (index >= list.Items.Count) return "";
                    object row = list.Items[index];
                    return list.Display == null ? row.ToString() : list.Display(row);
                }
                set { }
            }
            public override Rectangle Bounds
            {
                get { return list.RectangleToScreen(Rectangle.Intersect(list.ClientRectangle, list.GetItemRectangle(index))); }
            }
            public override AccessibleStates State
            {
                get
                {
                    var state = AccessibleStates.Selectable | AccessibleStates.Focusable;
                    if (list.SelectedIndex == index)
                    {
                        state |= AccessibleStates.Selected;
                        if (list.Focused) state |= AccessibleStates.Focused;
                    }
                    if (!list.ClientRectangle.IntersectsWith(list.GetItemRectangle(index))) state |= AccessibleStates.Offscreen;
                    return state;
                }
            }
            public override void Select(AccessibleSelection flags)
            {
                if ((flags & AccessibleSelection.TakeFocus) != 0) list.Focus();
                if ((flags & AccessibleSelection.TakeSelection) != 0) list.SelectedIndex = index;
            }
        }
        private int Page { get { return Math.Max(1, ClientSize.Height / ItemHeight); } }
        private int MaxTop { get { return Math.Max(0, Items.Count - Page); } }
        private int RowWidth { get { return Width - (MaxTop > 0 ? Ui.S(11) : 0); } }
        internal object SelectedItem { get { return SelectedIndex < 0 ? null : Items[index]; } }
        internal int SelectedIndex
        {
            get { return index < Items.Count ? index : -1; }
            set
            {
                int old = index;
                index = value < 0 || value >= Items.Count ? -1 : value;
                Reveal();
                Invalidate();
                if (index == old) return;
                if (SelectedIndexChanged != null) SelectedIndexChanged(this, EventArgs.Empty);
                if (IsHandleCreated) AccessibilityNotifyClients(AccessibleEvents.Selection, index);
            }
        }
        internal void ClearItems()
        {
            Items.Clear();
            index = hot = cooling = -1;
            top = 0;
            prefix = "";
            Invalidate();
        }
        private void Reveal()
        {
            if (Items == null) return;
            top = Math.Min(top, MaxTop);
            if (index >= 0) top = Math.Max(index - Page + 1, Math.Min(index, top));
        }
        protected override void OnResize(EventArgs e) { base.OnResize(e); if (ItemHeight > 0) Reveal(); }
        internal Rectangle GetItemRectangle(int i) { return new Rectangle(0, (i - top) * ItemHeight, RowWidth, ItemHeight); }
        internal int IndexFromPoint(Point p)
        {
            int hit = top + p.Y / ItemHeight;
            return ClientRectangle.Contains(p) && p.X < RowWidth && hit < Items.Count ? hit : -1;
        }
        private void Track(int y)
        {
            top = Math.Max(0, Math.Min(MaxTop, (int)Math.Round(MaxTop * (y - Thumb / 2.0) / Math.Max(1, Height - Thumb))));
            Invalidate();
        }
        private int Thumb { get { return Math.Min(Height, Math.Max(Ui.S(22), Height * Page / Math.Max(1, Items.Count))); } }
        private void Highlight(int next)
        {
            if (hot == next) return;
            cooling = hot;
            leave.Snap(hover.Value);
            leave.To(0, Motion.HoverMs);
            hot = next;
            hover.Snap(0);
            hover.To(1, Motion.HoverMs);
        }
        protected override void OnMouseMove(MouseEventArgs e)
        {
            if (dragging) Track(e.Y);
            else Highlight(IndexFromPoint(e.Location));
            base.OnMouseMove(e);
        }
        protected override void OnMouseLeave(EventArgs e) { Highlight(-1); base.OnMouseLeave(e); }
        protected override void OnMouseDown(MouseEventArgs e)
        {
            Focus();
            dragging = e.X >= RowWidth && e.Button == MouseButtons.Left;
            if (dragging) Track(e.Y);
            else if (IndexFromPoint(e.Location) >= 0) SelectedIndex = IndexFromPoint(e.Location);
            base.OnMouseDown(e);
        }
        protected override void OnMouseClick(MouseEventArgs e)
        {
            if (!dragging && IndexFromPoint(e.Location) >= 0) base.OnMouseClick(e);
        }
        protected override void OnMouseUp(MouseEventArgs e) { dragging = false; base.OnMouseUp(e); }
        protected override void OnMouseWheel(MouseEventArgs e)
        {
            top = Math.Max(0, Math.Min(MaxTop, top - Math.Sign(e.Delta) * Math.Min(3, Page)));
            Highlight(IndexFromPoint(e.Location));
            Invalidate();
            var handled = e as HandledMouseEventArgs;
            if (handled != null) handled.Handled = true;
            base.OnMouseWheel(e);
        }
        protected override bool IsInputKey(Keys data)
        {
            var key = data & Keys.KeyCode;
            return key == Keys.Enter || (key >= Keys.PageUp && key <= Keys.Down) || base.IsInputKey(data);
        }
        protected override void OnKeyDown(KeyEventArgs e)
        {
            base.OnKeyDown(e);
            if (e.Handled || Items.Count == 0) return;
            int next = index;
            switch (e.KeyCode)
            {
                case Keys.Up: next--; break;
                case Keys.Down: next++; break;
                case Keys.PageUp: next -= Page; break;
                case Keys.PageDown: next += Page; break;
                case Keys.Home: next = 0; break;
                case Keys.End: next = Items.Count - 1; break;
                default: return;
            }
            SelectedIndex = Math.Max(0, Math.Min(Items.Count - 1, next));
            e.Handled = true;
        }
        protected override void OnKeyPress(KeyPressEventArgs e)
        {
            base.OnKeyPress(e);
            if (char.IsControl(e.KeyChar)) return;
            int now = Environment.TickCount;
            if (unchecked(now - typed) > 850 || (prefix.Length == 1 &&
                char.ToUpperInvariant(prefix[0]) == char.ToUpperInvariant(e.KeyChar))) prefix = "";
            typed = now;
            prefix += e.KeyChar;
            for (int n = 0; n < Items.Count; n++)
            {
                int i = (Math.Max(0, index + (prefix.Length == 1 ? 1 : 0)) + n) % Items.Count;
                string caption = Display == null ? Items[i].ToString() : Display(Items[i]);
                if (caption != null && caption.StartsWith(prefix, StringComparison.CurrentCultureIgnoreCase))
                { SelectedIndex = i; break; }
            }
            e.Handled = true;
        }
        protected override void OnPaint(PaintEventArgs e)
        {
            var g = e.Graphics;
            g.Clear(BackColor);
            g.SmoothingMode = SmoothingMode.AntiAlias;
            top = Math.Min(top, MaxTop);
            for (int i = top; i < Items.Count && i <= top + Page; i++)
            {
                var r = GetItemRectangle(i);
                if (r.Y >= Height || r.Width < 8) break;
                double t = i == hot ? hover.Value : i == cooling ? leave.Value : 0;
                if (i == index || t > 0)
                    using (var path = Ui.Rounded(Rectangle.Inflate(r, -Ui.S(3), -1), Ui.S(7)))
                    {
                        Ui.FillPath(g, path, Ui.Blend(i == index ? Ui.CarbonRaised : BackColor, Ui.Spectral, .055 * t));
                        if (i == index) Ui.StrokePath(g, path, Ui.Blend(Ui.Structure, Ui.Gold, .44), 1);
                    }
                if (DrawItem != null)
                    DrawItem(this, new DrawItemEventArgs(g, Font, r, i, i == index ? DrawItemState.Selected : DrawItemState.None));
                else TextRenderer.DrawText(g, Items[i].ToString(), Font, Rectangle.Inflate(r, -Ui.S(9), 0),
                    i == index ? Ui.GoldDim : ForeColor, TextFormatFlags.VerticalCenter | TextFormatFlags.NoPrefix | TextFormatFlags.EndEllipsis);
            }
            if (MaxTop > 0)
            {
                int y = (Height - Thumb) * top / MaxTop;
                using (var path = Ui.Rounded(new Rectangle(RowWidth + Ui.S(3), y, Ui.S(5), Thumb), Ui.S(2)))
                    Ui.FillPath(g, path, Ui.Blend(Ui.Structure, Ui.Muted, .32));
            }
            base.OnPaint(e);
        }
    }

    // Fully owner-drawn dropdown: the native ComboBox arrow button and disabled
    // closed state cannot be themed reliably in WinForms, so selection uses a
    // borderless topmost popup with identical dark rendering.  Optional
    // grouping renders a FluxSegmented tab strip that filters the list —
    // camera endpoints use it to split MSMF from DSHOW backends — and an
    // optional first-run tip floats beside the popup as a FluxTipBubble.
    internal sealed class FluxDropdown : UserControl
    {
        public bool Pill;
        private sealed class PlaceholderRow
        {
            public string Text;
            public Func<bool> Busy;
            public override string ToString() { return Text; }
        }

        public readonly List<object> Items = new List<object>();
        public readonly List<PickerAction> FooterActions = new List<PickerAction>();
        private object selected;
        private readonly MotionChannel hoverGlow;

        public event EventHandler SelectionChangeCommitted;
        // ComboBox-compatible notification for surfaces migrated off native
        // combo boxes.  It fires only when the selected row identity changes;
        // SelectionChangeCommitted remains the user-commit signal.
        public event EventHandler SelectedIndexChanged;
        public event EventHandler PopupTipShown;
        public event EventHandler PopupClosed;
        public event Action<object> ItemAccessoryInvoked;

        public Func<object, string> ItemGroup { get; set; }
        public string[] GroupOrder { get; set; }
        public Func<string, string> GroupTitle { get; set; }
        public Func<string, string> GroupEmptyText { get; set; }
        public Func<string, bool> GroupEmptyBusy { get; set; }
        public Func<object, string> ItemText { get; set; }
        public Func<object, bool> ItemSelectable { get; set; }
        public string PopupTipText { get; set; }
        public Func<object, bool> PopupTipSatisfied { get; set; }

        // Maximum visible popup rows (items plus footer actions) before the
        // list scrolls.  Nine preserves the historical picker geometry; the
        // voice-model library uses five.
        public int MaxPopupRows { get; set; }
        internal int PopupMinimumWidth;

        // Painted inside the closed control when nothing is selected, so a
        // browse-style hint never has to occupy a fake item row.
        public string PlaceholderText { get; set; }

        // Rows opting in here render a trailing gear accessory.  Activating
        // it never commits the row: the popup closes and ItemAccessoryInvoked
        // is raised instead (mouse hit-test, right-click, or F2/Shift+F10/Apps
        // on the highlighted row).
        public Func<object, bool> ItemHasAccessory { get; set; }

        // Busy placeholder dots: a single group of '.' in a darker gray that
        // fades out and back in while the group reports busy.  Wall-clock
        // phased — the popup list registers as an atmosphere consumer for the
        // repaint cadence only, so Reduced/Static motion renders them static.
        private const double BusyDotsPeriodMs = 1600.0;
        private static readonly Color BusyDotColor = Ui.Blend(Ui.Faint, Ui.Carbon, .55);

        private static double BusyDotsPulse()
        {
            double phase = (Environment.TickCount & int.MaxValue) % BusyDotsPeriodMs / BusyDotsPeriodMs;
            return .5 - .5 * Math.Cos(phase * 2 * Math.PI);
        }

        public object SelectedItem
        {
            get { return selected; }
            set
            {
                if (object.Equals(selected, value)) return;
                selected = value;
                Invalidate();
                var changed = SelectedIndexChanged;
                if (changed != null) changed(this, EventArgs.Empty);
            }
        }

        public int SelectedIndex
        {
            get { return selected == null ? -1 : Items.IndexOf(selected); }
            set { SelectedItem = value >= 0 && value < Items.Count ? Items[value] : null; }
        }

        public FluxDropdown()
        {
            SetStyle(ControlStyles.OptimizedDoubleBuffer | ControlStyles.AllPaintingInWmPaint |
                ControlStyles.UserPaint | ControlStyles.Selectable, true);
            Height = Ui.S(30);
            Width = Ui.S(220);
            BackColor = Ui.Obsidian;
            Font = Ui.Body;
            TabStop = true;
            Cursor = Cursors.Hand;
            hoverGlow = new MotionChannel(this);
            MaxPopupRows = 9;
        }

        // Display only. Selection, persistence and engine commands retain the original key.
        public Func<object, string> OptionLabel { get; set; }

        internal static string OptionCaption(object item)
        {
            string key = (string)item;
            if (string.IsNullOrEmpty(key)) return key;
            if (key == "os") return "OS";
            if (key == "roi_bucket") return "ROI bucket";
            string text = key.Replace('_', ' ');
            return char.ToUpperInvariant(text[0]) + text.Substring(1);
        }

        private string Caption(object item)
        {
            return OptionLabel != null ? OptionLabel(item) : item.ToString();
        }

        private string DisplayText()
        {
            if (selected != null) return Caption(selected);
            return PlaceholderText ?? "";
        }

        protected override void OnPaint(PaintEventArgs e)
        {
            var g = e.Graphics;
            g.SmoothingMode = SmoothingMode.AntiAlias;
            using (var brush = new SolidBrush(BackColor))
                g.FillRectangle(brush, ClientRectangle);
            var bounds = new Rectangle(0, 0, Width - 1, Height - 1);
            double hoverT = hoverGlow.Value;
            Color fill = !Enabled ? BackColor : Ui.Blend(Pill ? Ui.Obsidian : Ui.Carbon, Ui.CarbonRaised, hoverT);
            using (var path = Ui.Rounded(bounds, Pill ? bounds.Height / 2 : Ui.Radius))
            {
                Ui.FillPath(g, path, fill);
                Color edge = Focused ? Ui.CyanDim : hoverT > .01 && Enabled ?
                    Ui.Blend(Ui.Structure, Ui.Spectral, .18 * hoverT) : Ui.Structure;
                if (!Pill || Focused || hoverT > .01 || Prism.HighContrast) Ui.StrokePath(g, path, edge, 1);
            }
            Color text = Enabled ? (selected == null ? Ui.Faint : Ui.Spectral) : Ui.Faint;
            TextRenderer.DrawText(g, DisplayText(), Font,
                new Rectangle(Ui.S(10), 0, Width - Ui.S(34), Height), text,
                TextFormatFlags.Left | TextFormatFlags.VerticalCenter | TextFormatFlags.NoPrefix | TextFormatFlags.EndEllipsis);
            int cx = Width - Ui.S(17), cy = Height / 2;
            using (var brush = new SolidBrush(Enabled ? Ui.Blend(Ui.Muted, Ui.Gold, hoverT) : Ui.Faint))
                g.FillPolygon(brush, new[] {
                    new Point(cx - Ui.S(4), cy - Ui.S(2)), new Point(cx + Ui.S(4), cy - Ui.S(2)), new Point(cx, cy + Ui.S(3)) });
        }

        protected override void OnMouseEnter(EventArgs e) { hoverGlow.To(1, Motion.HoverMs); Invalidate(); base.OnMouseEnter(e); }
        protected override void OnMouseLeave(EventArgs e) { hoverGlow.To(0, Motion.HoverMs); Invalidate(); base.OnMouseLeave(e); }

        protected override void OnMouseClick(MouseEventArgs e)
        {
            Focus();
            OpenDropDown();
            base.OnMouseClick(e);
        }

        protected override void OnKeyDown(KeyEventArgs e)
        {
            if (e.KeyCode == Keys.Enter || e.KeyCode == Keys.Space || e.KeyCode == Keys.Down)
            {
                OpenDropDown();
                e.Handled = true;
            }
            base.OnKeyDown(e);
        }

        // Ordered group buckets: GroupOrder entries always appear (empty tabs
        // keep the backend structure visible); unlisted keys append in
        // encounter order.
        internal List<KeyValuePair<string, List<object>>> GroupedItems()
        {
            var groups = new List<KeyValuePair<string, List<object>>>();
            if (ItemGroup == null) return groups;
            var index = new Dictionary<string, List<object>>(StringComparer.Ordinal);
            if (GroupOrder != null)
                foreach (string key in GroupOrder)
                    if (!string.IsNullOrEmpty(key) && !index.ContainsKey(key))
                    {
                        var bucket = new List<object>();
                        index[key] = bucket;
                        groups.Add(new KeyValuePair<string, List<object>>(key, bucket));
                    }
            foreach (var item in Items)
            {
                string key = ItemGroup(item) ?? "";
                List<object> bucket;
                if (!index.TryGetValue(key, out bucket))
                {
                    bucket = new List<object>();
                    index[key] = bucket;
                    groups.Add(new KeyValuePair<string, List<object>>(key, bucket));
                }
                bucket.Add(item);
            }
            return groups;
        }

        private string GroupCaption(string key)
        {
            return GroupTitle == null ? key.ToUpperInvariant() : GroupTitle(key);
        }

        private void OpenDropDown()
        {
            OpenPopupAt(this, false);
        }

        // Trailing full-height strip of a popup row reserved for the gear
        // accessory.  Shared by rendering and hit-testing so the two can
        // never drift apart; validation drives the same rectangle.
        internal static Rectangle ItemAccessoryBounds(Rectangle rowBounds)
        {
            int strip = Ui.S(28);
            return new Rectangle(rowBounds.Right - strip, rowBounds.Top, strip, rowBounds.Height);
        }

        private bool RowHasAccessory(object row)
        {
            return ItemHasAccessory != null && row != null &&
                !(row is PickerAction) && !(row is PlaceholderRow) && ItemHasAccessory(row);
        }

        // Shared popup builder for the closed control (downward) and detached
        // pickers such as the Studio bar camera menu (upward).  When an
        // optional first-run tip is configured it floats beside the popup as a
        // FluxTipBubble rather than consuming space inside the picker.
        internal MotionChannel PopupEntrance { get; private set; }
        public Form OpenPopupAt(Control anchor, bool openUpward)
        {
            if (!Enabled || anchor == null) return null;
            var groups = GroupedItems();
            if (Items.Count == 0 && FooterActions.Count == 0 && groups.Count == 0) return null;
            int rowHeight = Ui.S(27), frame = Ui.S(1);
            int width = Math.Max(PopupMinimumWidth, Math.Max(Width, Ui.S(150))) + frame * 2;

            int activeGroup = 0;
            if (ItemGroup != null && selected != null && groups.Count != 0)
            {
                string wanted = ItemGroup(selected) ?? "";
                for (int i = 0; i < groups.Count; i++)
                    if (string.Equals(groups[i].Key, wanted, StringComparison.Ordinal)) { activeGroup = i; break; }
            }
            bool tabbed = ItemGroup != null && groups.Count != 0;
            int deviceRows = !tabbed ? Items.Count : Math.Max(1, groups[activeGroup].Value.Count);
            int listHeight = Math.Max(1, Math.Min(Math.Max(1, MaxPopupRows), deviceRows + FooterActions.Count)) * rowHeight;
            int tabsHeight = tabbed ? Ui.S(36) : 0;

            var form = new Form {
                FormBorderStyle = FormBorderStyle.None, ShowInTaskbar = false, TopMost = true,
                StartPosition = FormStartPosition.Manual, BackColor = Ui.Structure,
                Width = width, Height = frame * 2 + tabsHeight + listHeight, KeyPreview = true
            };
            FluxTipBubble tipBubble = null;
            PopupEntrance = WindowMotion.Enter(form);
            var list = new FluxList { ItemHeight = rowHeight, AccessibleName = AccessibleName,
                Display = row => row is PickerAction ? ((PickerAction)row).Text :
                    row is PlaceholderRow || ItemText == null ? Caption(row) : ItemText(row) };
            int footerStart = -1;
            Action<int> refill = gi => {
                list.ClearItems();
                if (tabbed)
                {
                    var bucket = groups[gi].Value;
                    if (bucket.Count == 0)
                    {
                        string emptyKey = groups[gi].Key;
                        list.Items.Add(new PlaceholderRow { Text = GroupEmptyText == null ?
                            "No entries." : GroupEmptyText(emptyKey),
                            Busy = () => GroupEmptyBusy != null && GroupEmptyBusy(emptyKey) });
                    }
                    else
                        foreach (var item in bucket) list.Items.Add(item);
                }
                else
                    foreach (var item in Items) list.Items.Add(item);
                footerStart = list.Items.Count;
                foreach (var action in FooterActions) list.Items.Add(action);
            };
            refill(activeGroup);
            int index = selected == null ? -1 : list.Items.IndexOf(selected);
            if (index >= 0) list.SelectedIndex = index;

            int anchorEdge = 0;
            bool pinnedAbove = false;
            FluxSegmented tabs = null;
            Action relayout = () => {
                int y = frame;
                if (tabs != null) { tabs.SetBounds(frame + Ui.S(5), y + Ui.S(3), form.Width - frame * 2 - Ui.S(10), Ui.S(30)); y += tabsHeight; }
                list.SetBounds(frame, y, form.Width - frame * 2, listHeight);
                form.Height = y + listHeight + frame;
                if (pinnedAbove) form.Top = anchorEdge - form.Height;
            };

            if (tabbed)
            {
                tabs = new FluxSegmented { BackColor = Ui.Carbon, Accent = Ui.Gold,
                    AccessibleName = (AccessibleName ?? "Items") + " category" };
                tabs.SetItems(groups.Select(g => GroupCaption(g.Key)));
                tabs.SelectedIndex = activeGroup;
                tabs.SelectedIndexChanged += (s, a) => {
                    refill(tabs.SelectedIndex);
                    list.SelectedIndex = -1;
                };
                form.Controls.Add(tabs);
            }

            list.DrawItem += (s, args) => {
                if (args.Index < 0) return;
                object row = list.Items[args.Index];
                bool hot = (args.State & DrawItemState.Selected) == DrawItemState.Selected;
                var action = row as PickerAction;
                var bounds = new Rectangle(args.Bounds.Left + Ui.S(10), args.Bounds.Top,
                    args.Bounds.Width - Ui.S(14), args.Bounds.Height);
                var flags = TextFormatFlags.Left | TextFormatFlags.VerticalCenter |
                    TextFormatFlags.NoPrefix | TextFormatFlags.EndEllipsis;
                if (action != null)
                {
                    if (args.Index == footerStart)
                        using (var pen = new Pen(Ui.Structure))
                            args.Graphics.DrawLine(pen, args.Bounds.Left + Ui.S(8), args.Bounds.Top,
                                args.Bounds.Right - Ui.S(8), args.Bounds.Top);
                    TextRenderer.DrawText(args.Graphics, action.Text, Ui.Body, bounds,
                        !action.Enabled ? Ui.Faint : hot ? Ui.GoldDim : Ui.Muted, flags);
                    return;
                }
                if (row is PlaceholderRow)
                {
                    var placeholder = (PlaceholderRow)row;
                    string text = row.ToString();
                    if (placeholder.Busy == null || !placeholder.Busy() ||
                        !text.EndsWith("…", StringComparison.Ordinal))
                    {
                        TextRenderer.DrawText(args.Graphics, text, Ui.Small, bounds, Ui.Faint, flags);
                        return;
                    }
                    string stem = text.Substring(0, text.Length - 1);
                    TextRenderer.DrawText(args.Graphics, stem, Ui.Small, bounds, Ui.Faint, flags);
                    int stemW = TextRenderer.MeasureText(args.Graphics, stem, Ui.Small,
                        new Size(bounds.Width, bounds.Height), flags).Width;
                    double fade = Motion.AtmosphereEnabled ? .12 + .88 * BusyDotsPulse() : 1.0;
                    var dotFlags = TextFormatFlags.Left | TextFormatFlags.VerticalCenter | TextFormatFlags.NoPrefix;
                    TextRenderer.DrawText(args.Graphics, "...", Ui.Small,
                        new Rectangle(bounds.Left + stemW, bounds.Top, Math.Max(0, bounds.Width - stemW), bounds.Height),
                        Ui.On(Ui.Carbon, BusyDotColor, fade), dotFlags);
                    return;
                }
                bool selectable = ItemSelectable == null || ItemSelectable(row);
                if (hot && selectable)
                    using (var brush = new SolidBrush(Ui.GoldDim))
                        args.Graphics.FillRectangle(brush, args.Bounds.Left, args.Bounds.Top + Ui.S(4), Math.Max(1, Ui.S(2)), args.Bounds.Height - Ui.S(8));
                bool accessory = RowHasAccessory(row);
                Rectangle accessoryRect = Rectangle.Empty;
                if (accessory) accessoryRect = ItemAccessoryBounds(args.Bounds);
                // Trailing reservation: the historical 14 covers the check at
                // the row edge; accessory rows also reserve the gear strip
                // plus the check zone relocated to the strip's left.
                bounds.Width -= Ui.S(14) + (accessory ? accessoryRect.Width + Ui.S(8) : 0);
                TextRenderer.DrawText(args.Graphics, ItemText == null ? Caption(row) : ItemText(row), Ui.Body,
                    bounds, !selectable ? Ui.Faint : hot ? Ui.GoldDim : Ui.Spectral, flags);
                if (accessory)
                {
                    int gearSize = Math.Min(Ui.S(18), args.Bounds.Height - Ui.S(6));
                    var gearRect = new Rectangle(accessoryRect.Left + (accessoryRect.Width - gearSize) / 2,
                        accessoryRect.Top + (accessoryRect.Height - gearSize) / 2, gearSize, gearSize);
                    FluxIcons.Draw(args.Graphics, FluxIcon.Settings, gearRect,
                        !selectable ? Ui.Faint : hot ? Ui.GoldDim : Ui.Muted, Math.Max(1.2f, Ui.S(1.2f)));
                }
                int checkRight = accessory ? accessoryRect.Left - Ui.S(4) : args.Bounds.Right;
                if (object.Equals(row, selected))
                    FluxIcons.Draw(args.Graphics, FluxIcon.Check,
                        new Rectangle(checkRight - Ui.S(18), args.Bounds.Top + (args.Bounds.Height - Ui.S(10)) / 2,
                            Ui.S(10), Ui.S(10)), Ui.GoldDim, 1.6f);
            };
            Action commit = () => {
                int i = list.SelectedIndex;
                if (i < 0) return;
                object row = list.Items[i];
                var action = row as PickerAction;
                if (action != null)
                {
                    if (!action.Enabled) return;
                    form.Close();
                    action.Run();
                    return;
                }
                if (row is PlaceholderRow) return;
                if (ItemSelectable != null && !ItemSelectable(row)) return;
                if (PopupTipSatisfied != null && PopupTipSatisfied(row) &&
                    tipBubble != null && !tipBubble.IsDisposed)
                    tipBubble.FadeOutAndCloseDetached(anchor.FindForm());
                SelectedItem = row;
                var committed = SelectionChangeCommitted;
                if (committed != null) committed(this, EventArgs.Empty);
                form.Close();
            };
            Action<object> invokeAccessory = row => {
                if (!RowHasAccessory(row)) return;
                form.Close();
                var invoked = ItemAccessoryInvoked;
                if (invoked != null) invoked(row);
            };
            list.MouseClick += (s, args) => {
                // The gear strip is an action surface, not a selection: hit-test
                // it before commit so clicking it never selects the row.  A
                // right-click anywhere on an accessory row means the same menu.
                int hit = list.IndexFromPoint(args.Location);
                if (hit >= 0)
                {
                    object hitRow = list.Items[hit];
                    if (RowHasAccessory(hitRow) &&
                        (args.Button == MouseButtons.Right || ItemAccessoryBounds(list.GetItemRectangle(hit)).Contains(args.Location)))
                    {
                        invokeAccessory(hitRow);
                        return;
                    }
                }
                commit();
            };
            list.KeyDown += (s, args) => {
                if (args.KeyCode == Keys.Enter) { commit(); args.Handled = true; }
                else if (args.KeyCode == Keys.Escape) form.Close();
                else if ((args.KeyCode == Keys.F2 || args.KeyCode == Keys.Apps ||
                        (args.KeyCode == Keys.F10 && args.Shift)) && list.SelectedIndex >= 0 &&
                        RowHasAccessory(list.Items[list.SelectedIndex]))
                {
                    invokeAccessory(list.Items[list.SelectedIndex]);
                    args.Handled = true;
                }
                else if (tabs != null && args.KeyCode == Keys.Left && tabs.SelectedIndex > 0) { tabs.SelectedIndex--; args.Handled = true; }
                else if (tabs != null && args.KeyCode == Keys.Right && tabs.SelectedIndex < groups.Count - 1) { tabs.SelectedIndex++; args.Handled = true; }
            };
            form.KeyDown += (s, args) => { if (args.KeyCode == Keys.Escape) form.Close(); };
            form.Deactivate += (s, args) => { if (!form.Disposing && !form.IsDisposed) form.Close(); };
            form.FormClosed += (s, args) => {
                var closed = PopupClosed;
                if (closed != null) closed(this, EventArgs.Empty);
            };
            form.Controls.Add(list);

            // Placement: the requested direction wins; flip when it would clip
            // the work area, else clamp inside it.
            var area = Screen.FromControl(anchor).WorkingArea;
            if (form.Width > area.Width) form.Width = width = area.Width;
            int belowTop = anchor.PointToScreen(new Point(0, anchor.Height + Ui.S(2))).Y;
            int aboveBottom = anchor.PointToScreen(new Point(0, -Ui.S(4))).Y;
            bool upward = openUpward;
            if (upward && aboveBottom - form.Height < area.Top && belowTop + form.Height <= area.Bottom) upward = false;
            if (!upward && belowTop + form.Height > area.Bottom && aboveBottom - form.Height >= area.Top) upward = true;
            pinnedAbove = upward;
            anchorEdge = upward ? aboveBottom : belowTop;
            form.Left = Math.Max(area.Left, Math.Min(anchor.PointToScreen(Point.Empty).X - frame,
                Math.Max(area.Left, area.Right - width)));
            relayout();
            if (!upward) form.Top = Math.Max(area.Top, Math.Min(anchorEdge, Math.Max(area.Top, area.Bottom - form.Height)));
            // First-run tips float beside the popup — never inside it — as a
            // closeable card anchored to the element they describe.  The tip
            // handle is created before the popup shows: creating it activates
            // that window, and the popup closes when it deactivates.
            if (!string.IsNullOrEmpty(PopupTipText))
            {
                tipBubble = FluxTipBubble.ShowBeside(form, PopupTipText);
                form.FormClosed += (s, a) => {
                    if (!tipBubble.IsDisposed && !tipBubble.FadeOutInProgress) tipBubble.Close();
                };
                var shown = PopupTipShown;
                if (shown != null) shown(this, EventArgs.Empty);
            }
            form.Show();
            // Busy-capable placeholders repaint on the atmosphere clock for
            // the dot fade; the weak registration dies with the popup.
            foreach (var item in list.Items)
            {
                var busy = item as PlaceholderRow;
                if (busy != null && busy.Busy != null)
                {
                    Motion.RegisterAtmosphere(list);
                    break;
                }
            }
            list.Focus();
            return form;
        }
    }

    // Floating closeable tip card that appears beside the element it describes
    // — never inside it.  Implemented as a borderless owned window that cannot
    // take activation, so hovering or dismissing it does not collapse the
    // picker it annotates; the owning popup's lifetime governs it unless a
    // completed action detaches it for the fade-out.
    internal sealed class FluxTipBubble : Form
    {
        private enum PointerSide { Left, Right, Top, Bottom }

        private readonly string text;
        private PointerSide pointer = PointerSide.Left;
        private readonly int tail;
        private Rectangle closeLink;
        private bool closeHot;
        private Timer fadeClock;
        private bool dismissalNotified;
        internal bool FadeOutInProgress { get; private set; }

        // Never activate: the owning picker keeps keyboard focus and its
        // deactivate-to-close behavior is not triggered by the tip.
        protected override bool ShowWithoutActivation { get { return true; } }

        private FluxTipBubble(string tipText)
        {
            text = tipText;
            FormBorderStyle = FormBorderStyle.None;
            ShowInTaskbar = false;
            StartPosition = FormStartPosition.Manual;
            BackColor = Ui.CarbonRaised;
            AccessibleName = "Tip: " + tipText;
            tail = Ui.S(7);
            int textWidth = Ui.S(226);
            // Text column: icon column S(28) + text + close column S(34)
            // inset plus its S(8) gap = S(70) of chrome around the text.
            int cardWidth = textWidth + Ui.S(82);
            int textHeight = TextRenderer.MeasureText(text, Ui.Small,
                new Size(textWidth, 800), TextFormatFlags.WordBreak | TextFormatFlags.NoPrefix).Height;
            int cardHeight = Math.Max(Ui.S(42), textHeight + Ui.S(15));
            // Tail room is reserved on every edge so the pointer can face any
            // direction; the Region confines the window to card + pointer.
            Width = cardWidth + tail * 2;
            Height = cardHeight + tail * 2;
        }

        private Rectangle CardRect()
        {
            return new Rectangle(tail, tail, Width - tail * 2, Height - tail * 2);
        }

        private Point NotchAnchor()
        {
            var card = CardRect();
            switch (pointer)
            {
                case PointerSide.Left: return new Point(0, card.Y + Math.Min(card.Height - Ui.S(18), Ui.S(22)));
                case PointerSide.Right: return new Point(Width - 1, card.Y + Math.Min(card.Height - Ui.S(18), Ui.S(22)));
                case PointerSide.Top: return new Point(card.X + Math.Min(card.Width - Ui.S(30), Ui.S(30)), 0);
                default: return new Point(card.X + Math.Min(card.Width - Ui.S(30), Ui.S(30)), Height - 1);
            }
        }

        private Point[] TailTriangle()
        {
            var apex = NotchAnchor();
            int half = Ui.S(5);
            switch (pointer)
            {
                case PointerSide.Left:
                    return new[] { apex, new Point(tail, apex.Y - half), new Point(tail, apex.Y + half) };
                case PointerSide.Right:
                    return new[] { apex, new Point(Width - 1 - tail, apex.Y - half), new Point(Width - 1 - tail, apex.Y + half) };
                case PointerSide.Top:
                    return new[] { apex, new Point(apex.X - half, tail), new Point(apex.X + half, tail) };
                default:
                    return new[] { apex, new Point(apex.X - half, Height - 1 - tail), new Point(apex.X + half, Height - 1 - tail) };
            }
        }

        protected override void OnResize(EventArgs e)
        {
            base.OnResize(e);
            ApplyRegion();
        }

        private void ApplyRegion()
        {
            if (Width <= 0 || Height <= 0) return;
            using (var path = Ui.Rounded(CardRect(), Ui.S(10)))
            {
                path.AddPolygon(TailTriangle());
                Region = new Region(path);
            }
        }

        public static FluxTipBubble ShowBeside(Form target, string tipText)
        {
            return ShowAt(target, target.Bounds, tipText);
        }

        // subject is in screen coordinates; the owner keeps the tip above and
        // closes it with the owner, without TopMost (which would activate the tip).
        public static FluxTipBubble ShowAt(Form owner, Rectangle subject, string tipText)
        {
            var bubble = new FluxTipBubble(tipText) { Owner = owner };
            var area = Screen.FromRectangle(subject).WorkingArea;
            int gap = Ui.S(3);
            // The pointer aims at the row nearest the subject's top edge —
            // for a tabbed picker that is the tab strip the tip describes.
            int aimY = subject.Top + Ui.S(18);
            int aimX = subject.Left + Ui.S(24);
            Point at;
            if (subject.Right + gap + bubble.Width <= area.Right)
            {
                bubble.pointer = PointerSide.Left;
                at = new Point(subject.Right + gap, aimY - bubble.NotchAnchor().Y);
            }
            else if (subject.Left - gap - bubble.Width >= area.Left)
            {
                bubble.pointer = PointerSide.Right;
                at = new Point(subject.Left - gap - bubble.Width, aimY - bubble.NotchAnchor().Y);
            }
            else if (subject.Top - gap - bubble.Height >= area.Top)
            {
                bubble.pointer = PointerSide.Bottom;
                at = new Point(aimX - bubble.NotchAnchor().X, subject.Top - gap - bubble.Height);
            }
            else
            {
                bubble.pointer = PointerSide.Top;
                at = new Point(aimX - bubble.NotchAnchor().X, subject.Bottom + gap);
            }
            bubble.ApplyRegion();
            bubble.Location = new Point(
                Math.Max(area.Left, Math.Min(at.X, Math.Max(area.Left, area.Right - bubble.Width))),
                Math.Max(area.Top, Math.Min(at.Y, Math.Max(area.Top, area.Bottom - bubble.Height))));
            bubble.Show();
            bubble.StartReading();
            return bubble;
        }

        protected override void OnMouseMove(MouseEventArgs e)
        {
            bool hot = closeLink.Contains(e.Location);
            if (hot != closeHot) { closeHot = hot; Invalidate(); }
            Cursor = hot ? Cursors.Hand : Cursors.Default;
            base.OnMouseMove(e);
        }

        protected override void OnMouseLeave(EventArgs e)
        {
            lastRead = life.ElapsedMilliseconds;
            hovering = false;
            if (closeHot) { closeHot = false; Invalidate(); }
            base.OnMouseLeave(e);
        }

        public event Action Dismissed;

        public void FadeOutAndClose()
        {
            BeginFadeOut(false, null);
        }

        public void FadeOutAndCloseDetached(Form fadeOwner)
        {
            BeginFadeOut(true, fadeOwner);
        }

        private readonly System.Diagnostics.Stopwatch life = new System.Diagnostics.Stopwatch();
        private long lastRead, readMs, fadeStart;
        private double fadeFrom;
        private bool expired, hovering, transferring;

        [System.Runtime.InteropServices.DllImport("user32.dll")]
        private static extern IntPtr GetWindow(IntPtr window, uint relation);

        private bool SafeOwner(Form target)
        {
            if (target == null || !target.Visible || !target.TopLevel || !IsHandleCreated) return false;
            var seen = new System.Collections.Generic.HashSet<Form>();
            for (Form f = target; f != null; f = f.Owner)
                if (f == this || f.IsDisposed || f.Disposing || !f.IsHandleCreated || f.Parent != null || !seen.Add(f)) return false;
            var windows = new System.Collections.Generic.HashSet<IntPtr>();
            for (IntPtr p = target.Handle; p != IntPtr.Zero; p = GetWindow(p, 4))
                if (p == Handle || !windows.Add(p)) return false;
            return true;
        }

        private void StartReading()
        {
            if (IsDisposed || Disposing) return;
            life.Start();
            fadeClock = new Timer { Interval = 100 };
            fadeClock.Tick += Advance;
            fadeClock.Start();
        }

        protected override void OnMouseEnter(EventArgs e)
        {
            Advance(this, e);
            hovering = true;
            base.OnMouseEnter(e);
        }

        private void Advance(object sender, EventArgs e)
        {
            AdvanceTo(life.ElapsedMilliseconds);
        }

        internal void AdvanceTo(long now)
        {
            if (IsDisposed || Disposing || transferring || fadeClock == null) return;
            if (!FadeOutInProgress)
            {
                if (!hovering) readMs += Math.Max(0, now - lastRead);
                lastRead = now;
                if (readMs < 10000) return;
                expired = FadeOutInProgress = true;
                fadeFrom = Opacity;
                fadeStart = now - (readMs - 10000);
                fadeClock.Interval = 16;
            }
            int duration = !Motion.InteractionEnabled ? 0 : expired && Motion.Mode == MotionMode.Living ? 2000 :
                Motion.Mode == MotionMode.Reduced ? (int)(Motion.DialogMs * .55) : Motion.DialogMs;
            double p = duration <= 0 ? 1 : Math.Max(0, Math.Min(1, (now - fadeStart) / (double)duration));
            if (p < 1) { Opacity = fadeFrom * (1 - Motion.EaseInOutCubic(p)); return; }
            StopFadeClock();
            NotifyDismissed();
            if (!IsDisposed && !Disposing) Close();
        }

        private void BeginFadeOut(bool detachFromOwner, Form fadeOwner)
        {
            if (IsDisposed || Disposing || transferring) return;
            transferring = true;
            try
            {
                bool retire = false;
                if (detachFromOwner && (Owner != fadeOwner || fadeOwner == null))
                {
                    // WinForms rejects direct reassignment to an existing ancestor.
                    // Break the old edge first, without yielding to the message loop.
                    if (!SafeOwner(fadeOwner)) retire = true;
                    else
                    {
                        Owner = null;
                        if (SafeOwner(fadeOwner)) Owner = fadeOwner;
                        else retire = true;
                    }
                }
                if (!FadeOutInProgress || expired)
                {
                    expired = false;
                    FadeOutInProgress = true;
                    fadeFrom = Opacity;
                    fadeStart = life.ElapsedMilliseconds;
                    if (fadeClock != null) fadeClock.Interval = 15;
                }
                NotifyDismissed();
                if (!IsDisposed && !Disposing && (retire || !Motion.InteractionEnabled || fadeClock == null || Opacity <= 0)) Close();
            }
            finally { transferring = false; }
        }

        protected override void Dispose(bool disposing)
        {
            if (disposing) { StopFadeClock(); Dismissed = null; }
            base.Dispose(disposing);
        }

        private void NotifyDismissed()
        {
            if (dismissalNotified) return;
            dismissalNotified = true;
            var dismissed = Dismissed;
            if (dismissed != null) dismissed();
        }

        private void StopFadeClock()
        {
            if (fadeClock == null) return;
            var clock = fadeClock;
            fadeClock = null;
            clock.Stop();
            clock.Tick -= Advance;
            clock.Dispose();
        }

        protected override void OnFormClosed(FormClosedEventArgs e)
        {
            StopFadeClock();
            base.OnFormClosed(e);
        }

        protected override void OnMouseClick(MouseEventArgs e)
        {
            if (closeLink.Contains(e.Location))
            {
                FadeOutAndClose();
                return;
            }
            base.OnMouseClick(e);
        }

        protected override void OnPaint(PaintEventArgs e)
        {
            var g = e.Graphics;
            g.SmoothingMode = SmoothingMode.AntiAlias;
            var card = CardRect();
            Color edge = Ui.Blend(Ui.Structure, Ui.Gold, .30);
            using (var path = Ui.Rounded(card, Ui.S(10)))
            {
                Ui.FillPath(g, path, Ui.CarbonRaised);
                using (var brush = new LinearGradientBrush(card,
                    Ui.WithAlpha(Ui.Spectral, 10), Ui.WithAlpha(Ui.Ink, 42), 58f))
                    g.FillPath(brush, path);
                Ui.StrokePath(g, path, edge, 1f);
            }
            var tri = TailTriangle();
            using (var brush = new SolidBrush(Ui.CarbonRaised))
                g.FillPolygon(brush, tri);
            using (var pen = new Pen(edge, 1f))
            {
                g.DrawLine(pen, tri[0], tri[1]);
                g.DrawLine(pen, tri[0], tri[2]);
            }
            // Accent rail sits on the edge opposite the pointer.
            int railX = pointer == PointerSide.Left ? card.Right - Ui.S(8) : card.X + Ui.S(5);
            using (var path = Ui.Rounded(new Rectangle(railX, card.Y + Ui.S(10),
                Ui.S(3), Math.Max(Ui.S(8), card.Height - Ui.S(20))), Ui.S(2)))
                Ui.FillPath(g, path, Ui.Gold);
            int icon = Ui.S(13);
            FluxIcons.Draw(g, FluxIcon.Info,
                new Rectangle(card.X + Ui.S(10), card.Y + Ui.S(9), icon, icon), Ui.Gold, 1.4f);
            closeLink = new Rectangle(card.Right - Ui.S(46), card.Y + Ui.S(6), Ui.S(30), Ui.S(30));
            TextRenderer.DrawText(g, text, Ui.Small,
                new Rectangle(card.X + Ui.S(28), card.Y + Ui.S(8),
                    Math.Max(Ui.S(20), closeLink.Left - Ui.S(8) - card.X - Ui.S(28)),
                    card.Height - Ui.S(15)),
                Ui.Spectral, TextFormatFlags.WordBreak | TextFormatFlags.NoPrefix);
            using (var path = Ui.Rounded(closeLink, Ui.S(6)))
            {
                Ui.FillPath(g, path, closeHot ? Ui.Blend(Ui.CarbonRaised, Ui.Gold, .16) : Ui.Blend(Ui.CarbonRaised, Ui.Spectral, .065));
                Ui.StrokePath(g, path, closeHot ? Ui.GoldDim : Ui.Blend(Ui.Structure, Ui.Spectral, .24), closeHot ? 1.25f : .9f);
            }
            FluxIcons.Draw(g, FluxIcon.Close,
                Rectangle.Inflate(closeLink, -Ui.S(5), -Ui.S(5)),
                closeHot ? Ui.Spectral : Ui.GoldDim, 1.7f);
        }
    }

    // Compact segmented choice control used for mutually exclusive filtering
    // modes.  It is deliberately keyboard-operable and owner-drawn rather than
    // a row of unrelated buttons, so the control reads as one logical choice.
    internal sealed class FluxSegmented : Control
    {
        private readonly List<string> items = new List<string>();
        private readonly MotionChannel selectionMotion;
        private int selectionFromIndex;
        private int selectedIndex;
        private int hot = -1;
        public event EventHandler SelectedIndexChanged;
        public Color Accent { get; set; }

        public FluxSegmented()
        {
            SetStyle(ControlStyles.UserPaint | ControlStyles.AllPaintingInWmPaint |
                ControlStyles.OptimizedDoubleBuffer | ControlStyles.ResizeRedraw | ControlStyles.Selectable, true);
            BackColor = Ui.Obsidian;
            Font = Ui.SmallStrong;
            Height = 32;
            Width = 280;
            TabStop = true;
            Cursor = Cursors.Hand;
            Accent = Ui.Cyan;
            selectionMotion = new MotionChannel(this);
            selectionMotion.Snap(1);
        }

        public int SelectedIndex
        {
            get { return selectedIndex; }
            set
            {
                int next = Math.Max(0, Math.Min(items.Count - 1, value));
                if (selectedIndex == next) return;
                selectionFromIndex = selectionMotion.Value < .999 ?
                    (int)Math.Round(selectionFromIndex + (selectedIndex - selectionFromIndex) * selectionMotion.Value) : selectedIndex;
                selectedIndex = next;
                selectionMotion.Snap(0);
                selectionMotion.To(1, Motion.ToggleMs, true);
                Invalidate();
                var changed = SelectedIndexChanged;
                if (changed != null) changed(this, EventArgs.Empty);
            }
        }

        public string SelectedText
        {
            get { return selectedIndex >= 0 && selectedIndex < items.Count ? items[selectedIndex] : ""; }
        }

        public void SetItems(IEnumerable<string> labels)
        {
            items.Clear();
            if (labels != null) items.AddRange(labels);
            if (selectedIndex >= items.Count) selectedIndex = Math.Max(0, items.Count - 1);
            Invalidate();
        }

        private int SegmentAt(int x)
        {
            if (items.Count == 0 || x < 1 || x >= Width - 1) return -1;
            int segmentWidth = Math.Max(1, (Width - 2) / items.Count);
            int index = (x - 1) / segmentWidth;
            return Math.Max(0, Math.Min(items.Count - 1, index));
        }

        protected override void OnMouseMove(MouseEventArgs e)
        {
            int next = SegmentAt(e.X);
            if (next != hot) { hot = next; Invalidate(); }
            base.OnMouseMove(e);
        }

        protected override void OnMouseLeave(EventArgs e)
        {
            hot = -1;
            Invalidate();
            base.OnMouseLeave(e);
        }

        protected override void OnMouseDown(MouseEventArgs e)
        {
            if (e.Button == MouseButtons.Left && Enabled)
            {
                Focus();
                int hit = SegmentAt(e.X);
                if (hit >= 0) SelectedIndex = hit;
            }
            base.OnMouseDown(e);
        }

        protected override void OnKeyDown(KeyEventArgs e)
        {
            if (items.Count != 0)
            {
                if (e.KeyCode == Keys.Left) { SelectedIndex = Math.Max(0, selectedIndex - 1); e.SuppressKeyPress = true; }
                else if (e.KeyCode == Keys.Right) { SelectedIndex = Math.Min(items.Count - 1, selectedIndex + 1); e.SuppressKeyPress = true; }
                else if (e.KeyCode == Keys.Home) { SelectedIndex = 0; e.SuppressKeyPress = true; }
                else if (e.KeyCode == Keys.End) { SelectedIndex = items.Count - 1; e.SuppressKeyPress = true; }
            }
            base.OnKeyDown(e);
        }

        protected override void OnGotFocus(EventArgs e) { Invalidate(); base.OnGotFocus(e); }
        protected override void OnLostFocus(EventArgs e) { Invalidate(); base.OnLostFocus(e); }
        protected override void OnEnabledChanged(EventArgs e) { Invalidate(); base.OnEnabledChanged(e); }

        protected override void OnPaint(PaintEventArgs e)
        {
            var g = e.Graphics;
            g.SmoothingMode = SmoothingMode.AntiAlias;
            using (var brush = new SolidBrush(BackColor))
                g.FillRectangle(brush, ClientRectangle);
            var outer = new Rectangle(0, 0, Width - 1, Height - 1);
            using (var path = Ui.Rounded(outer, Ui.Radius))
            {
                Ui.FillPath(g, path, Enabled ? Ui.Carbon : Ui.Obsidian);
                Ui.StrokePath(g, path, Focused ? Ui.CyanDim : Ui.StructureSoft, 1);
            }
            if (items.Count == 0) return;
            int segmentWidth = Math.Max(1, (Width - 2) / items.Count);
            double visualIndex = selectionFromIndex + (selectedIndex - selectionFromIndex) * selectionMotion.Value;
            int visualLeft = 1 + (int)Math.Round(visualIndex * segmentWidth);
            int lastLeft = 1 + (items.Count - 1) * segmentWidth;
            int visualWidth = Width - 1 - lastLeft;
            var indicator = new Rectangle(visualLeft, 1, Math.Max(1, visualWidth - 1), Height - 2);
            using (var brush = new SolidBrush(Ui.CarbonRaised))
                g.FillRectangle(brush, indicator);
            using (var brush = new SolidBrush(Accent))
                g.FillRectangle(brush, indicator.Left + Ui.S(8), indicator.Bottom - Ui.S(2), Math.Max(Ui.S(4), indicator.Width - Ui.S(16)), Math.Max(1, Ui.S(2)));
            for (int i = 0; i < items.Count; i++)
            {
                int left = 1 + i * segmentWidth;
                int width = i == items.Count - 1 ? Width - 1 - left : segmentWidth;
                var bounds = new Rectangle(left, 1, Math.Max(1, width - 1), Height - 2);
                bool active = i == selectedIndex;
                if (!active && hot == i && Enabled)
                {
                    using (var brush = new SolidBrush(Ui.Blend(Ui.Carbon, Ui.Spectral, .045)))
                        g.FillRectangle(brush, bounds);
                }
                Color foreground = !Enabled ? Ui.Faint : active ? Accent : hot == i ? Ui.Spectral : Ui.Muted;
                TextRenderer.DrawText(g, items[i], Font, bounds, foreground,
                    TextFormatFlags.HorizontalCenter | TextFormatFlags.VerticalCenter |
                    TextFormatFlags.NoPrefix | TextFormatFlags.EndEllipsis);
                if (i != 0)
                    using (var pen = new Pen(Ui.StructureSoft, 1))
                        g.DrawLine(pen, bounds.Left, Ui.S(7), bounds.Left, Height - Ui.S(8));
            }
            if (Focused && Enabled) Prism.FocusRing(g, new Rectangle(2, 2, Width - 5, Height - 5));
        }
    }

    // CORRUPTURE precision control — the heart of the Refinement inspector.
    // One row of label/affordances/value above a thin instrument slider.
    // Geometry is computed deterministically in OnLayout: the value editor
    // owns the right edge, reset and favorite sit immediately before it, and
    // the label takes whatever remains.  Nothing overlaps by construction.
    internal sealed class PrecisionControl : UserControl
    {
        private sealed class ParameterCaption : Label
        {
            protected override void OnPaint(PaintEventArgs e)
            {
                if (Enabled || SystemInformation.HighContrast) { base.OnPaint(e); return; }
                e.Graphics.Clear(BackColor);
                TextRenderer.DrawText(e.Graphics, Text, Font, ClientRectangle, Ui.Muted,
                    TextFormatFlags.SingleLine | TextFormatFlags.VerticalCenter | TextFormatFlags.NoPrefix | TextFormatFlags.EndEllipsis);
            }
        }
        private readonly Label caption = new ParameterCaption();
        private readonly FluxTextBox editor = new FluxTextBox();
        private readonly FluxButton reset = new FluxButton();
        private readonly FluxButton favorite = new FluxButton();
        private readonly FluxSlider slider = new FluxSlider();
        private readonly Label directionLow = new Label();
        private readonly Label directionNeutral = new Label();
        private readonly Label directionHigh = new Label();
        private readonly ToolTip tips = Ui.SharedTooltip();
        private bool syncing;
        private double neutral;
        private int precision;
        private double minimum, maximum, entryMinimum, entryMaximum;
        private double current;
        private bool editing;
        private bool invalidEntry;
        private bool favoriteVisible;
        private bool spectrixLinked;
        private readonly int editorWidth;

        // Edit look uses a single aligned rail per parameter where space permits.
        // At narrow widths keep the full rail below the caption. Standard ±100
        // ranges already have a center tick and exact bounds in the tooltip.
        private bool lookRow;
        internal void UseLookLayout()
        {
            lookRow = true;
            favorite.IconSize = 14;
            reset.IconSize = 15;
            directionLow.Visible = directionNeutral.Visible = directionHigh.Visible = false;
            UpdateModified();
            LayoutAffordances();
        }

        public bool SpectrixLinked
        {
            get { return spectrixLinked; }
            set
            {
                if (spectrixLinked == value) return;
                spectrixLinked = value;
                Invalidate();
            }
        }

        public string ParameterKey { get; private set; }
        public event Action<string, double> ValueCommitted;
        public event EventHandler AdjustmentStarted;
        public event EventHandler AdjustmentEnded;
        public event Action<string, bool> FavoriteToggled;

        public bool Favorite
        {
            get { return favoriteVisible; }
            set
            {
                favoriteVisible = value;
                RefreshFavoriteChrome(favorite.Focused);
                LayoutAffordances();
                Invalidate();
            }
        }

        // Resting stars stay quiet so a long list is not a field of icons.
        // Hover, keyboard focus, the context menu and a saved favorite all
        // reveal the action without requiring the pointer.
        private void RefreshFavoriteChrome(bool hot)
        {
            if (favorite == null) return;
            favorite.ForeColor = favoriteVisible || hot ? Ui.Gold : Ui.Decor;
            favorite.AccessibleName = (favoriteVisible ? "Remove favorite for " : "Add favorite for ") + caption.Text;
        }

        private Color EditorFill()
        {
            return Ui.Blend(BackColor, Ui.Spectral, editing ? .070 : .035);
        }

        public PrecisionControl(string key, string label, double min, double max, double value,
            double neutralValue, int valuePrecision, string description, double entryMin = double.NaN,
            double entryMax = double.NaN)
        {
            ParameterKey = key;
            minimum = min; maximum = max; neutral = neutralValue; precision = valuePrecision; current = value;
            entryMinimum = double.IsNaN(entryMin) ? min : entryMin;
            entryMaximum = double.IsNaN(entryMax) ? max : entryMax;
            SetStyle(ControlStyles.OptimizedDoubleBuffer | ControlStyles.AllPaintingInWmPaint |
                ControlStyles.UserPaint | ControlStyles.ResizeRedraw, true);
            Height = Ui.S(min < 0 && max > 0 ? 60 : 50);
            Width = Ui.S(320);
            BackColor = Ui.Obsidian;
            // The numeric editor is sized to the widest endpoint the range can
            // actually display, plus caret padding — never a fixed wide box.
            int widest = Math.Max(
                TextRenderer.MeasureText(Ui.FormatNumber(entryMinimum, valuePrecision), Ui.Value).Width,
                TextRenderer.MeasureText(Ui.FormatNumber(entryMaximum, valuePrecision), Ui.Value).Width);
            editorWidth = Math.Max(Ui.S(34), Math.Min(Ui.S(84), widest + Ui.S(16)));

            caption.Text = label;
            caption.Font = Ui.Body;
            caption.ForeColor = Ui.Spectral;
            caption.AutoSize = false;
            caption.AutoEllipsis = true;
            caption.TextAlign = ContentAlignment.MiddleLeft;
            caption.UseMnemonic = false;
            caption.BackColor = BackColor;

            editor.BorderStyle = BorderStyle.None;
            editor.BackColor = EditorFill();
            editor.ForeColor = Ui.Spectral;
            editor.Font = Ui.Value;
            editor.TextAlign = HorizontalAlignment.Center;
            editor.Text = Ui.FormatNumber(value, precision);
            editor.AccessibleName = label + " numeric value";

            reset.Icon = FluxIcon.Reset;
            reset.IconOnly = true;
            reset.Kind = FluxButtonKind.Ghost;
            reset.Width = Ui.S(24);
            reset.Height = Ui.S(24);
            reset.Font = Ui.Small;
            reset.AccessibleName = "Reset " + label;
            reset.BackColor = BackColor;

            favorite.Icon = FluxIcon.Star;
            favorite.IconOnly = true;
            favorite.Kind = FluxButtonKind.Ghost;
            favorite.Width = Ui.S(24);
            favorite.Height = Ui.S(24);
            favorite.ForeColor = Ui.Decor;
            favorite.HoverForeColor = Ui.Gold;
            favorite.AccessibleName = "Toggle favorite for " + label;
            favorite.BackColor = BackColor;

            slider.RestorationFlare = key == "gpen_strength";
            slider.Minimum = min;
            slider.Maximum = max;
            slider.Value = value;
            slider.Step = precision == 0 ? 1 : Math.Pow(10, -precision);
            slider.Signed = min < 0;
            slider.Accent = min < 0 ? Ui.Rupture : Ui.Gold;
            slider.BackColor = BackColor;
            slider.AccessibleName = label + " slider";

            directionLow.Text = Ui.FormatNumber(min, precision);
            directionLow.Font = Ui.MonoSmall;
            directionLow.ForeColor = Ui.Faint;
            directionLow.BackColor = BackColor;
            directionLow.TextAlign = ContentAlignment.MiddleLeft;
            directionLow.UseMnemonic = false;
            directionNeutral.Text = "";
            directionNeutral.Font = Ui.MonoSmall;
            directionNeutral.ForeColor = Ui.Faint;
            directionNeutral.BackColor = BackColor;
            directionNeutral.TextAlign = ContentAlignment.MiddleCenter;
            directionNeutral.UseMnemonic = false;
            directionHigh.Text = Ui.FormatNumber(max, precision);
            directionHigh.Font = Ui.MonoSmall;
            directionHigh.ForeColor = Ui.Faint;
            directionHigh.BackColor = BackColor;
            directionHigh.TextAlign = ContentAlignment.MiddleRight;
            directionHigh.UseMnemonic = false;
            bool bidirectional = min < 0 && max > 0;
            directionLow.Visible = directionNeutral.Visible = directionHigh.Visible = bidirectional;

            Controls.Add(caption);
            Controls.Add(editor);
            Controls.Add(reset);
            Controls.Add(favorite);
            Controls.Add(slider);
            Controls.Add(directionLow);
            Controls.Add(directionNeutral);
            Controls.Add(directionHigh);

            string directionText = min < 0 && max > 0 ?
                "\nNegative values move below neutral; positive values move above neutral." : "";
            tips.SetToolTip(slider, description + "\nRange: " + Ui.FormatNumber(min, precision) +
                " to " + Ui.FormatNumber(max, precision) + directionText + "\nMouse wheel: inactive.");
            tips.SetToolTip(editor, description + "  Type a value, then press Enter. Slider positions use the normal range. Manual entry is applied up to " + Ui.FormatNumber(entryMaximum, precision) + " where the engine supports extended entry. Arrow keys adjust; Shift uses fine increments.");
            tips.SetToolTip(reset, "Reset " + label + " to " + Ui.FormatNumber(neutral, precision) + ".");
            tips.SetToolTip(favorite, "Favorite");
            tips.SetToolTip(caption, description);

            slider.ValueChanged += (s, e) => Apply(slider.Value, false);
            slider.AdjustmentStarted += (s, e) => {
                var portal = FindForm() as Portal;
                if (portal != null) portal.ShowSliderResetTip(slider);
                var started = AdjustmentStarted;
                if (started != null) started(this, e);
            };
            slider.AdjustmentEnded += (s, e) => { var ended = AdjustmentEnded; if (ended != null) ended(this, e); };
            slider.ResetRequested += (s, e) => {
                var portal = FindForm() as Portal;
                if (portal != null) portal.CompleteSliderResetTip();
                Apply(neutral, true);
            };
            reset.Click += (s, e) => Apply(neutral, true);
            favorite.Click += (s, e) => {
                var toggled = FavoriteToggled;
                if (toggled != null) toggled(ParameterKey, !favoriteVisible);
            };
            editor.KeyDown += EditorKey;
            editor.TextChanged += (s, e) => { if (!syncing) { invalidEntry = false; Invalidate(); } };
            editor.Leave += (s, e) => CommitEditor();
            editor.GotFocus += (s, e) => { editing = true; editor.BackColor = EditorFill(); Invalidate(); };
            editor.LostFocus += (s, e) => { editing = false; editor.BackColor = EditorFill(); Invalidate(); };
            caption.MouseDoubleClick += (s, e) => Apply(neutral, true);
            var menu = new ContextMenuStrip();
            menu.Items.Add("Reset to neutral", null, (s, e) => Apply(neutral, true));
            menu.Items.Add("Copy value", null, (s, e) => Clipboard.SetText(editor.Text));
            menu.Items.Add("Toggle favorite", null, (s, e) => {
                var toggled = FavoriteToggled;
                if (toggled != null) toggled(ParameterKey, !favoriteVisible);
            });
            Ui.StyleMenu(menu);
            favorite.MouseEnter += (s, e) => RefreshFavoriteChrome(true);
            favorite.MouseLeave += (s, e) => RefreshFavoriteChrome(false);
            favorite.GotFocus += (s, e) => RefreshFavoriteChrome(true);
            favorite.LostFocus += (s, e) => RefreshFavoriteChrome(false);
            ContextMenuStrip = menu;
            UpdateModified();
        }

        private void EditorKey(object sender, KeyEventArgs e)
        {
            double step = precision == 0 ? 1 : Math.Pow(10, -precision);
            if (e.Shift) step /= 10;
            if (e.KeyCode == Keys.Enter)
            {
                CommitEditor();
                e.SuppressKeyPress = true;
            }
            else if (e.KeyCode == Keys.Escape)
            {
                syncing = true;
                editor.Text = Ui.FormatNumber(current, precision);
                syncing = false;
                e.SuppressKeyPress = true;
            }
            else if (e.KeyCode == Keys.Up) { Apply(current + step, true); e.SuppressKeyPress = true; }
            else if (e.KeyCode == Keys.Down) { Apply(current - step, true); e.SuppressKeyPress = true; }
        }

        private void CommitEditor()
        {
            if (syncing || !editing) return;
            double parsed;
            if (!double.TryParse(editor.Text, NumberStyles.Float, CultureInfo.InvariantCulture, out parsed) &&
                !double.TryParse(editor.Text, NumberStyles.Float, CultureInfo.CurrentCulture, out parsed))
            {
                syncing = true;
                editor.Text = Ui.FormatNumber(current, precision);
                syncing = false;
                invalidEntry = true;
                Invalidate();
                return;
            }
            invalidEntry = false;
            bool overrangeEntry = (entryMinimum < minimum && parsed < minimum) ||
                (entryMaximum > maximum && parsed > maximum);
            if (overrangeEntry)
            {
                var portal = FindForm() as Portal;
                if (portal != null) portal.CompleteRefinementOverrangeTip();
            }
            Apply(parsed, true);
        }

        private void Apply(double value, bool commit)
        {
            if (syncing) return;
            invalidEntry = false;
            value = Math.Max(entryMinimum, Math.Min(entryMaximum, value));
            value = Math.Round(value, precision, MidpointRounding.AwayFromZero);
            syncing = true;
            try
            {
                current = value;
                if (Math.Abs(slider.Value - value) > .000001) slider.Value = value;
                if (!editing || commit) editor.Text = Ui.FormatNumber(value, precision);
            }
            finally { syncing = false; }
            UpdateModified();
            var committed = ValueCommitted;
            if (committed != null) committed(ParameterKey, value);
        }

        public void SetValueSilently(double value)
        {
            string formatted = Ui.FormatNumber(value, precision);
            if (current == value && editor.Text == formatted) return;
            syncing = true;
            try
            {
                current = value;
                slider.Value = value;
                editor.Text = formatted;
            }
            finally { syncing = false; }
            UpdateModified();
        }

        public void SetControlEnabled(bool enabled)
        {
            Enabled = enabled;
            editor.Enabled = enabled;
            reset.Enabled = enabled;
            favorite.Enabled = enabled;
            slider.Enabled = enabled;
        }

        private void UpdateModified()
        {
            bool differs = Math.Abs(current - neutral) > Math.Pow(10, -precision) / 2;
            caption.ForeColor = differs ? Ui.GoldDim : Ui.Spectral;
            if (lookRow)
            {
                editor.ForeColor = !differs ? Ui.Spectral : current > neutral ? Ui.GoldDim : Ui.Cyan;
                if (reset.Visible != differs) reset.Visible = differs;
            }
            slider.Accent = !differs ? Ui.Muted : current > neutral ? Ui.Gold : Ui.Cyan;
        }

        private bool IsModified()
        {
            return Math.Abs(current - neutral) > Math.Pow(10, -precision) / 2;
        }

        private void LayoutAffordances()
        {
            if (caption.IsDisposed) return;
            int margin = Ui.S(8);
            int rowHeight = Ui.S(26);
            // The value chip is sized once per range so it is never wider than
            // the values it can hold.  Nothing overlaps by construction.
            int hit = Ui.S(22);
            bool showReset = IsModified();
            if (lookRow)
            {
                bool inline = Width >= Ui.S(450);
                bool endpoints = minimum < 0 && maximum > 0 && (minimum != -100 || maximum != 100);
                int foot = endpoints ? Ui.S(16) : 0;
                int targetH = Ui.S(inline ? 42 : 56) + foot;
                if (Height != targetH) Height = targetH;
                int center = Ui.S(inline ? 21 : 15);
                favorite.SetBounds(Width - margin - hit, center - hit / 2, hit, hit);
                int chip = Math.Max(Ui.S(48), editorWidth);
                editor.SetBounds(favorite.Left - Ui.S(8) - chip, center - editor.PreferredHeight / 2, chip, editor.PreferredHeight);
                reset.SetBounds(editor.Left - Ui.S(7) - hit, center - hit / 2, hit, hit);
                reset.Visible = showReset;
                int labelW = inline ? Ui.S(166) : (showReset ? reset.Left : editor.Left - Ui.S(6)) - margin;
                caption.SetBounds(margin, center - rowHeight / 2, Math.Max(Ui.S(40), labelW), rowHeight);
                int x = inline ? caption.Right : margin;
                int endX = inline ? reset.Left - Ui.S(3) : Width - margin;
                slider.SetBounds(x, inline ? Ui.S(7) : Ui.S(29), Math.Max(Ui.S(40), endX - x), Ui.S(inline ? 28 : 26));
                if (endpoints)
                {
                    int w = slider.Width / 2 - Ui.S(8);
                    directionLow.SetBounds(x + Ui.S(8), Height - foot, w, foot);
                    directionHigh.SetBounds(endX - w - Ui.S(8), Height - foot, w, foot);
                    directionLow.Visible = directionHigh.Visible = true;
                }
                return;
            }
            // Right-hand columns: the favorite star is the outermost column so
            // stars align down the inspector; the value chip sits against it;
            // reset appears before the chip only when the value differs from
            // neutral.  The caption owns everything to the left.
            favorite.SetBounds(Width - margin - hit, Ui.S(2), hit, rowHeight - Ui.S(4));
            editor.SetBounds(favorite.Left - Ui.S(6) - editorWidth, Ui.S(3), editorWidth, rowHeight - Ui.S(4));
            int leftEdge = editor.Left - Ui.S(6);
            if (showReset)
            {
                reset.SetBounds(leftEdge - hit, Ui.S(2), hit, rowHeight - Ui.S(4));
                reset.Visible = true;
                leftEdge = reset.Left - Ui.S(2);
            }
            else reset.Visible = false;
            caption.SetBounds(margin, 0, Math.Max(Ui.S(40), leftEdge - margin), rowHeight);
            bool bidirectional = minimum < 0 && maximum > 0;
            int directionHeight = bidirectional ? Ui.S(12) : 0;
            int sliderTop = rowHeight + Ui.S(2);
            int sliderHeight = Math.Max(Ui.S(16), Height - sliderTop - directionHeight);
            slider.SetBounds(margin - 1, sliderTop, Math.Max(Ui.S(40), Width - margin * 2 + 2), sliderHeight);
            if (bidirectional)
            {
                // Endpoint captions hug the track: flush to the row's bottom
                // edge and aligned with the rail's visual ends (the slider
                // insets its rail Ui.S(10) inside its own bounds).
                int inset = Ui.S(9);
                int y = Height - directionHeight;
                int end = Math.Max(Ui.S(40), (Width - margin * 2) / 4);
                directionLow.SetBounds(margin + inset, y, end, directionHeight);
                directionNeutral.SetBounds(0, y, 0, 0);
                directionHigh.SetBounds(Width - margin - end - inset, y, end, directionHeight);
            }
        }

        protected override void OnLayout(LayoutEventArgs e)
        {
            base.OnLayout(e);
            LayoutAffordances();
        }

        protected override void OnPaint(PaintEventArgs e)
        {
            using (var brush = new SolidBrush(BackColor))
                e.Graphics.FillRectangle(brush, ClientRectangle);
            if (lookRow)
                using (var line = new Pen(Color.FromArgb(84, Ui.StructureSoft)))
                    e.Graphics.DrawLine(line, Ui.S(8), Height - 1, Width - Ui.S(8), Height - 1);
            // The numeric value is a real editor, not a readout.  A quiet
            // baseline makes direct entry discoverable; gold denotes keyboard
            // focus and crimson marks input that could not be parsed.
            Color underline = invalidEntry ? Ui.Error : editing ? Ui.GoldDim : Ui.StructureSoft;
            var editorFrame = new Rectangle(editor.Left - Ui.S(3), editor.Top - Ui.S(1), editor.Width + Ui.S(6), editor.Height + Ui.S(2));
            using (var path = Ui.Rounded(editorFrame, Ui.S(6)))
            {
                Ui.FillPath(e.Graphics, path, EditorFill());
                Ui.StrokePath(e.Graphics, path, underline, invalidEntry || editing ? 1.3f : 1f);
            }
            if (spectrixLinked)
            {
                // Region-linked highlight: two designer brackets flank the row.
                int top = Ui.S(3), bottom = Height - Ui.S(4), arm = Ui.S(4), inset = Ui.S(2), farX = Width - 1 - inset;
                using (var pen = new Pen(Color.FromArgb(170, Ui.SpectrixCrimson), Math.Max(1f, Ui.S(1f))))
                {
                    e.Graphics.DrawLines(pen, new[] { new Point(inset + arm, top), new Point(inset, top),
                        new Point(inset, bottom), new Point(inset + arm, bottom) });
                    e.Graphics.DrawLines(pen, new[] { new Point(farX - arm, top), new Point(farX, top),
                        new Point(farX, bottom), new Point(farX - arm, bottom) });
                }
            }
        }

        protected override void OnBackColorChanged(EventArgs e)
        {
            base.OnBackColorChanged(e);
            if (caption == null) return;
            caption.BackColor = BackColor;
            editor.BackColor = EditorFill();
            reset.BackColor = BackColor;
            favorite.BackColor = BackColor;
            slider.BackColor = BackColor;
            directionLow.BackColor = BackColor;
            directionNeutral.BackColor = BackColor;
            directionHigh.BackColor = BackColor;
        }

        public void RefreshAffordances()
        {
            UpdateModified();
            LayoutAffordances();
        }
    }

    internal sealed class FluxSection : UserControl
    {
        private sealed class SectionHeader : Control
        {
            public SectionHeader()
            {
                SetStyle(ControlStyles.OptimizedDoubleBuffer | ControlStyles.AllPaintingInWmPaint |
                    ControlStyles.UserPaint | ControlStyles.Selectable, true);
                TabStop = true;
                Cursor = Cursors.Hand;
            }
        }

        private readonly Label title = new Label();
        private readonly Label count = new Label();
        private readonly SectionHeader header = new SectionHeader();
        private bool expanded = true;
        private readonly MotionChannel hover, disclosure;
        private bool changing;
        internal MotionChannel Disclosure { get { return disclosure; } }
        private string baseTitle;
        private int totalCount;
        private int modifiedCount;
        public readonly FlowLayoutPanel Body;
        public event EventHandler ExpansionChanged;
        public event EventHandler HeaderHoverEntered;
        public event EventHandler HeaderHoverLeft;
        public event EventHandler HeaderFocusEntered;
        public event EventHandler HeaderFocusLeft;

        public bool Expanded
        {
            get { return expanded; }
            set { if (expanded == value) return; expanded = value; UpdateExpansion(); }
        }

        public string Title
        {
            get { return baseTitle; }
            set { baseTitle = value; title.Text = value; }
        }

        internal string DisplayTitle
        {
            get { return title.Text; }
            set { title.Text = value; LayoutHeaderText(); }
        }

        public int ModifiedCount
        {
            set { modifiedCount = Math.Max(0, value); UpdateCountBadge(); }
        }

        public int ItemCount
        {
            set { totalCount = Math.Max(0, value); UpdateCountBadge(); }
        }

        private void UpdateCountBadge()
        {
            count.Visible = totalCount > 0;
            count.Text = modifiedCount > 0 ?
                modifiedCount.ToString(CultureInfo.InvariantCulture) + "/" + totalCount.ToString(CultureInfo.InvariantCulture) :
                totalCount.ToString(CultureInfo.InvariantCulture);
            count.ForeColor = modifiedCount > 0 ? Ui.GoldDim : Ui.Cyan;
            count.AccessibleName = modifiedCount > 0 ?
                modifiedCount + " of " + totalCount + " parameters modified" : totalCount + " parameters";
            LayoutHeaderText();
        }

        public FluxSection(string name)
        {
            SetStyle(ControlStyles.OptimizedDoubleBuffer | ControlStyles.AllPaintingInWmPaint |
                ControlStyles.UserPaint | ControlStyles.ResizeRedraw, true);
            BackColor = Ui.Obsidian;
            Width = 320;
            hover = new MotionChannel(header);
            hover.ValueChanged += delegate { title.BackColor = count.BackColor = Ui.Blend(BackColor, Ui.Carbon, hover.Value); };
            disclosure = new MotionChannel(this);
            disclosure.ValueChanged += delegate { Height = (int)Math.Round(disclosure.Value); };
            disclosure.Completed += delegate {
                changing = false;
                Body.Visible = expanded;
                Height = TargetHeight;
            };
            header.Height = Ui.S(42);
            header.Dock = DockStyle.Top;
            header.Cursor = Cursors.Hand;
            header.BackColor = BackColor;
            title.AutoSize = false;
            title.Font = Ui.Section;
            title.AutoEllipsis = true;
            title.ForeColor = Ui.GoldDim;
            title.TextAlign = ContentAlignment.MiddleCenter;
            title.Padding = new Padding(0);
            title.BackColor = BackColor;
            title.UseMnemonic = false;
            count.AutoSize = false;
            count.Font = Ui.SmallStrong;
            count.ForeColor = Ui.Cyan;
            count.TextAlign = ContentAlignment.MiddleLeft;
            count.Visible = false;
            count.BackColor = BackColor;
            count.UseMnemonic = false;
            header.Controls.Add(title);
            header.Controls.Add(count);
            Body = new FlowLayoutPanel {
                Dock = DockStyle.Top,
                FlowDirection = FlowDirection.TopDown,
                WrapContents = false,
                AutoSize = true,
                AutoSizeMode = AutoSizeMode.GrowAndShrink,
                Margin = new Padding(0),
                Padding = new Padding(0, 0, 0, 6),
                BackColor = BackColor
            };
            Controls.Add(Body);
            Controls.Add(header);
            Title = name;
            header.Click += (s, e) => { header.Focus(); Expanded = !Expanded; };
            title.Click += (s, e) => { header.Focus(); Expanded = !Expanded; };
            count.Click += (s, e) => { header.Focus(); Expanded = !Expanded; };
            header.KeyDown += (s, e) => {
                if (e.KeyCode == Keys.Space || e.KeyCode == Keys.Enter)
                {
                    Expanded = !Expanded;
                    e.SuppressKeyPress = true;
                }
            };
            header.GotFocus += (s, e) => { header.Invalidate(); var entered = HeaderFocusEntered; if (entered != null) entered(this, EventArgs.Empty); };
            header.LostFocus += (s, e) => { header.Invalidate(); var left = HeaderFocusLeft; if (left != null) left(this, EventArgs.Empty); };
            header.MouseEnter += (s, e) => { hover.To(1, Motion.HoverMs); var entered = HeaderHoverEntered; if (entered != null) entered(this, EventArgs.Empty); };
            // Child labels are part of the same semantic header hit target.
            title.MouseEnter += (s, e) => { hover.To(1, Motion.HoverMs); var entered = HeaderHoverEntered; if (entered != null) entered(this, EventArgs.Empty); };
            count.MouseEnter += (s, e) => { hover.To(1, Motion.HoverMs); var entered = HeaderHoverEntered; if (entered != null) entered(this, EventArgs.Empty); };
            EventHandler childLeave = (s, e) => {
                if (header.ClientRectangle.Contains(header.PointToClient(MousePosition))) return;
                hover.To(0, Motion.HoverMs);
                var left = HeaderHoverLeft; if (left != null) left(this, EventArgs.Empty);
            };
            header.MouseLeave += childLeave;
            title.MouseLeave += childLeave;
            count.MouseLeave += childLeave;
            header.Paint += HeaderPaint;
            header.Resize += (s, e) => LayoutHeaderText();
            LayoutHeaderText();
            UpdateExpansion();
        }

        internal void SetHeaderTip(ToolTip tips, string text)
        {
            tips.SetToolTip(header, text);
            tips.SetToolTip(title, text);
            tips.SetToolTip(count, "Modified controls / total controls");
        }

        private FluxButton sectionReset;
        internal void AddReset(FluxButton button)
        {
            sectionReset = button;
            header.Controls.Add(button);
            LayoutHeaderText();
        }

        private void LayoutHeaderText()
        {
            if (title.IsDisposed || count.IsDisposed || header.Width <= 0) return;
            int chevronReserve = Ui.S(34);
            if (sectionReset != null)
                sectionReset.SetBounds(Ui.S(4), (header.Height - Ui.S(28)) / 2, Ui.S(28), Ui.S(28));
            int available = Math.Max(Ui.S(60), header.Width - chevronReserve * 2);
            var titleSize = TextRenderer.MeasureText(title.Text ?? "", title.Font);
            // Layout keys off totalCount, not count.Visible: Visible is
            // ambient and reads false until every ancestor is shown, which
            // stranded the badge at a stale position on pre-show passes.
            int countWidth = 0;
            if (totalCount > 0)
            {
                var countSize = TextRenderer.MeasureText(count.Text ?? "", count.Font);
                countWidth = countSize.Width + Ui.S(12);
            }
            int titleWidth = Math.Min(available - countWidth, titleSize.Width + Ui.S(8));
            if (titleWidth < Ui.S(42)) titleWidth = Math.Max(Ui.S(42), available - countWidth);
            int total = Math.Min(available, titleWidth + countWidth);
            int left = Math.Max(Ui.S(4), (header.Width - total) / 2);
            // Label fills stop above the section rail: opaque child surfaces
            // must never clip the divider.  Optical text center is preserved.
            int labelHeight = Math.Max(Ui.S(20), header.Height - Ui.S(9));
            int labelTop = (header.Height - labelHeight) / 2;
            title.SetBounds(left, labelTop, Math.Max(Ui.S(30), titleWidth), labelHeight);
            if (totalCount > 0)
                count.SetBounds(title.Right + Ui.S(5), labelTop, Math.Max(Ui.S(24), countWidth - Ui.S(8)), labelHeight);
        }

        private void HeaderPaint(object sender, PaintEventArgs e)
        {
            using (var brush = new SolidBrush(Ui.Blend(BackColor, Ui.Carbon, hover.Value)))
                e.Graphics.FillRectangle(brush, header.ClientRectangle);
            var rect = new Rectangle(header.Width - Ui.S(25), (header.Height - Ui.S(15)) / 2, Ui.S(15), Ui.S(15));
            FluxIcons.Draw(e.Graphics, expanded ? FluxIcon.ChevronDown : FluxIcon.ChevronRight, rect,
                Ui.Blend(Ui.Muted, Ui.Spectral, hover.Value));
            // CORRUPTURE section rail: the seam fades in from the margins and
            // peaks beneath the title — gold under the text, violet toward the
            // chevron.  A designed divider rather than a flat box border.
            int railY = header.Height - 1;
            var rail = new Rectangle(Ui.S(10), railY, Math.Max(2, header.Width - Ui.S(20)), 1);
            Color crestWarm = Ui.Blend(Ui.StructureSoft, Ui.GoldDim, .34 + .18 * hover.Value);
            Color crestCool = Ui.Blend(Ui.StructureSoft, Ui.Corruption, .30 + .16 * hover.Value);
            using (var railBrush = new LinearGradientBrush(new Rectangle(rail.X, railY, rail.Width, 2),
                Color.FromArgb(0, Ui.StructureSoft), Color.FromArgb(0, Ui.StructureSoft), 0f))
            {
                railBrush.InterpolationColors = new ColorBlend(4) {
                    Colors = new[] { Color.FromArgb(0, Ui.StructureSoft), crestWarm, crestCool, Color.FromArgb(0, Ui.StructureSoft) },
                    Positions = new[] { 0f, .44f, .58f, 1f } };
                e.Graphics.FillRectangle(railBrush, rail);
            }
            if (header.Focused) Prism.FocusRing(e.Graphics, new Rectangle(2, 2, header.Width - 5, header.Height - 5));
        }

        private int TargetHeight { get { return header.Height + (expanded ? Body.Height + 1 : 0); } }

        private void UpdateExpansion()
        {
            changing = true;
            int from = Height;
            if (expanded) { Body.Visible = true; Body.PerformLayout(); }
            disclosure.Snap(from);
            disclosure.To(TargetHeight, Visible && IsHandleCreated && from != TargetHeight ? Motion.ExpandMs : 0, true);
            header.Invalidate();
            var changed = ExpansionChanged;
            if (changed != null) changed(this, EventArgs.Empty);
        }

        protected override void OnLayout(LayoutEventArgs e)
        {
            base.OnLayout(e);
            if (Body == null || header == null) return;
            Body.Width = Width;
            if (!changing && expanded) Height = TargetHeight;
        }

        protected override void OnPaint(PaintEventArgs e)
        {
            using (var brush = new SolidBrush(BackColor))
                e.Graphics.FillRectangle(brush, ClientRectangle);
        }
    }

    internal sealed class FluxScrollView : Control
    {
        public readonly FlowLayoutPanel Content;
        private readonly ScrollTrack track;
        private int scrollPosition;
        internal readonly MotionChannel ScrollMotion;
        public bool InheritBackdrop;

        private sealed class ScrollTrack : Control
        {
            public FluxScrollView Owner;
            public bool Hot;
            public ScrollTrack()
            {
                SetStyle(ControlStyles.UserPaint | ControlStyles.AllPaintingInWmPaint | ControlStyles.OptimizedDoubleBuffer, true);
                Width = Ui.S(10);
                BackColor = Ui.Obsidian;
                Cursor = Cursors.Default;
            }
            protected override void OnMouseEnter(EventArgs e) { Hot = true; Invalidate(); base.OnMouseEnter(e); }
            protected override void OnMouseLeave(EventArgs e) { Hot = false; Invalidate(); base.OnMouseLeave(e); }
            protected override void OnPaint(PaintEventArgs e)
            {
                if (Owner == null || !Owner.InheritBackdrop || !PrismPanel.PaintAncestorBackdrop(e.Graphics, this))
                    using (var brush = new SolidBrush(Owner == null ? BackColor : Owner.BackColor))
                        e.Graphics.FillRectangle(brush, ClientRectangle);
                if (Owner == null) return;
                Owner.DrawTrack(e.Graphics, ClientRectangle, Hot || pressed);
            }
            private bool pressed;
            protected override void OnMouseDown(MouseEventArgs e)
            {
                pressed = true;
                Invalidate();
                if (Owner != null && e.Button == MouseButtons.Left) Owner.TrackMouse(e.Y, true);
                base.OnMouseDown(e);
            }
            protected override void OnMouseUp(MouseEventArgs e)
            {
                pressed = false;
                Invalidate();
                base.OnMouseUp(e);
            }
            protected override void OnMouseMove(MouseEventArgs e)
            {
                if (e.Button == MouseButtons.Left && Owner != null) Owner.TrackMouse(e.Y);
                base.OnMouseMove(e);
            }
        }

        public FluxScrollView()
        {
            ScrollMotion = new MotionChannel(this);
            ScrollMotion.ValueChanged += delegate { PlaceContent((int)Math.Round(ScrollMotion.Value)); };
            SetStyle(ControlStyles.OptimizedDoubleBuffer | ControlStyles.AllPaintingInWmPaint | ControlStyles.UserPaint, true);
            BackColor = Ui.Obsidian;
            Content = new ContentPanel {
                FlowDirection = FlowDirection.TopDown,
                WrapContents = false,
                Margin = new Padding(0),
                Padding = new Padding(0, 0, 0, 10),
                BackColor = Ui.Obsidian
            };
            track = new ScrollTrack { Owner = this };
            Controls.Add(Content);
            Controls.Add(track);
            Content.ControlAdded += HookWheel;
            Content.ControlRemoved += (s, e) => UpdateScroll();
            Content.Layout += (s, e) => UpdateScroll();
            AttachWheel(Content);
        }

        // The flow layout arranges children correctly even when the panel's own
        // height is wrong, but Win32 clips child windows at the parent's client
        // edge — so a content panel whose height ever falls behind its arranged
        // rows makes the trailing rows impossible to scroll into view at all.
        // The scroll view therefore owns the content height outright: the
        // extent is measured from arranged child bottoms plus the bottom
        // padding, never from AutoSize bookkeeping that can go stale while
        // children are added under suspension.
        //
        // The measurement must happen *after* the layout engine runs: the
        // public Layout event fires before the engine has finished placing the
        // rows it just added, which is exactly the stale-measure trap that
        // shorted this panel before.  SyncContentHeight is invoked from the
        // content panel's own OnLayout override — by the time base.OnLayout
        // returns, every child position is final.
        private sealed class ContentPanel : FlowLayoutPanel
        {
            public ContentPanel()
            {
                SetStyle(ControlStyles.AllPaintingInWmPaint | ControlStyles.OptimizedDoubleBuffer, true);
            }
            protected override void OnPaintBackground(PaintEventArgs e)
            {
                var owner = Parent as FluxScrollView;
                if (owner != null && owner.InheritBackdrop && PrismPanel.PaintAncestorBackdrop(e.Graphics, this))
                    return;
                base.OnPaintBackground(e);
            }
            protected override void OnLayout(LayoutEventArgs e)
            {
                base.OnLayout(e);
                var owner = Parent as FluxScrollView;
                if (owner != null) owner.SyncContentHeight();
            }
        }

        private bool fittingContent;

        private int ContentExtent()
        {
            int extent = 0;
            foreach (Control child in Content.Controls)
                extent = Math.Max(extent, child.Bottom + child.Margin.Bottom);
            return extent + Content.Padding.Bottom;
        }

        private void SyncContentHeight()
        {
            if (fittingContent) return;
            fittingContent = true;
            try
            {
                int extent = Math.Max(ContentExtent(), 1);
                if (Content.Height != extent) Content.Height = extent;
            }
            finally { fittingContent = false; }
        }

        public void FitContent()
        {
            SyncContentHeight();
            UpdateScroll();
        }

        public int ContentWidth { get { return Math.Max(Ui.S(80), Width - Ui.S(20)); } }

        private void HookWheel(object sender, ControlEventArgs args)
        {
            AttachWheel(args.Control);
            UpdateScroll();
        }

        // Recursive wheel wiring is required because FlowLayoutPanel is a
        // ScrollableControl and swallows wheel messages before they can bubble
        // to this view.  Every attachment first unsubscribes: the tree wiring
        // fires once per control addition, and children added deep in the
        // hierarchy would otherwise accumulate duplicate subscriptions on the
        // same control — each duplicate scrolled the panel again per notch,
        // which is why one wheel step used to jump several rows at once.
        // Because the handler instance is always this view's own method, the
        // subtract-then-add pair is idempotent on every control.
        private void AttachWheel(Control control)
        {
            control.MouseWheel -= ChildWheel;
            control.MouseWheel += ChildWheel;
            control.ControlAdded -= ChildControlAdded;
            control.ControlAdded += ChildControlAdded;
            foreach (Control child in control.Controls) AttachWheel(child);
        }

        private void ChildControlAdded(object sender, ControlEventArgs args)
        {
            AttachWheel(args.Control);
        }

        // Wheel input travels up the parent chain when left unhandled, and
        // every ancestor in the content tree carries this same handler — one
        // notch used to scroll once per nesting level, which is why the panel
        // jumped so far.  Marking the event handled stops the propagation, and
        // the increment itself now follows the system line-scroll setting at
        // a deliberate line height rather than half a notch per step.
        private double wheelCarry;

        internal void WheelScroll(int delta)
        {
            int lines = SystemInformation.MouseWheelScrollLines;
            double pixels;
            if (lines < 0) pixels = -delta / 120.0 * Height * .85;
            else pixels = -delta / 120.0 * Math.Max(1, lines) * 15.0;
            pixels += wheelCarry;
            int whole = (int)Math.Round(pixels);
            wheelCarry = pixels - whole;
            if (whole == 0) return;
            int origin = ScrollMotion.Active ? (int)ScrollMotion.Target : scrollPosition;
            int goal = Math.Max(0, Math.Min(Content.Height - Height + 8, origin + whole));
            if (goal != origin) ScrollMotion.To(goal, 100);
        }

        private void ChildWheel(object sender, MouseEventArgs e)
        {
            var handled = e as HandledMouseEventArgs;
            if (handled != null) handled.Handled = true;
            WheelScroll(e.Delta);
        }

        protected override void OnMouseWheel(MouseEventArgs e)
        {
            WheelScroll(e.Delta);
            ((HandledMouseEventArgs)e).Handled = true;
            base.OnMouseWheel(e);
        }

        public void ScrollBy(int delta)
        {
            ScrollTo(scrollPosition + delta);
        }

        public void ScrollTo(int position)
        {
            ScrollMotion.Snap(Math.Max(0, Math.Min(Content.Height - Height + 8, position)));
        }

        private void PlaceContent(int position)
        {
            int max = Math.Max(0, Content.Height - Height + 8);
            int next = Math.Max(0, Math.Min(max, position));
            scrollPosition = next;
            if (Content.Top != -scrollPosition) Content.Top = -scrollPosition;
            track.Invalidate();
        }

        public void ResetScroll() { wheelCarry = 0; ScrollTo(0); }

        private double thumbOffset;
        private void TrackMouse(int y, bool begin = false)
        {
            int max = Math.Max(0, ContentExtent() - Height + 8);
            if (max <= 0) return;
            int thumb = ThumbHeight();
            int travel = Math.Max(1, Height - thumb);
            if (begin)
            {
                ScrollTo(scrollPosition);
                double top = travel * (scrollPosition / (double)max);
                // Preserve the grab point, including subpixel position on long lists.
                thumbOffset = y - top;
                if (y >= Math.Round(top) && y < Math.Round(top) + thumb) return;
                thumbOffset = thumb / 2.0;
            }
            double fraction = Math.Max(0, Math.Min(1, (y - thumbOffset) / travel));
            ScrollTo((int)Math.Round(fraction * max));
        }

        private int ThumbHeight()
        {
            int extent = ContentExtent();
            if (extent <= 0) return Height;
            return Math.Max(28, (int)Math.Round(Height * Math.Min(1.0, Height / (double)extent)));
        }

        private void DrawTrack(Graphics graphics, Rectangle bounds, bool hot)
        {
            int max = Math.Max(0, ContentExtent() - Height + 8);
            if (max <= 0) return;
            graphics.SmoothingMode = SmoothingMode.AntiAlias;
            // Whisper-quiet rail, present only as a positional cue.
            using (var brush = new SolidBrush(Ui.StructureSoft))
                graphics.FillRectangle(brush, 4, 2, 1, bounds.Height - 4);
            int thumb = ThumbHeight();
            int y = (int)Math.Round((bounds.Height - thumb) * (scrollPosition / (double)max));
            Color thumbColor = hot ? Ui.Blend(Ui.Structure, Ui.Muted, .35) : Ui.Blend(Ui.StructureSoft, Ui.Structure, .55);
            using (var path = Ui.Rounded(new Rectangle(2, y, 5, thumb), 2))
                Ui.FillPath(graphics, path, thumbColor);
        }

        private void UpdateScroll()
        {
            int max = Math.Max(0, Content.Height - Height + 8);
            if (scrollPosition > max)
            {
                ScrollTo(max);
            }
            track.Visible = max > 0;
            track.Invalidate();
        }

        protected override void OnLayout(LayoutEventArgs e)
        {
            base.OnLayout(e);
            track.SetBounds(Width - Ui.S(9), 0, Ui.S(9), Height);
            Content.SetBounds(0, Content.Top, ContentWidth, Math.Max(Content.Height, 1));
            UpdateScroll();
        }

        protected override void OnPaint(PaintEventArgs e)
        {
            if (InheritBackdrop && PrismPanel.PaintAncestorBackdrop(e.Graphics, this))
                return;
            using (var brush = new SolidBrush(BackColor))
                e.Graphics.FillRectangle(brush, ClientRectangle);
        }
    }

    internal sealed class Sparkline : Control
    {
        private readonly Queue<double> samples = new Queue<double>();
        private readonly int capacity;
        public double? Minimum { get; set; }
        public double? Maximum { get; set; }
        public Color Accent { get; set; }
        public string EmptyText { get; set; }

        public Sparkline(int capacity)
        {
            this.capacity = Math.Max(8, capacity);
            SetStyle(ControlStyles.UserPaint | ControlStyles.AllPaintingInWmPaint |
                ControlStyles.OptimizedDoubleBuffer | ControlStyles.ResizeRedraw, true);
            Accent = Ui.Cyan;
            EmptyText = "awaiting telemetry";
            Height = 34;
            BackColor = Ui.Carbon;
        }

        public void ClearSamples()
        {
            samples.Clear();
            Invalidate();
        }

        public void Add(double? value)
        {
            if (value == null || double.IsNaN(value.Value) || double.IsInfinity(value.Value)) return;
            while (samples.Count >= capacity) samples.Dequeue();
            samples.Enqueue(value.Value);
            Invalidate();
        }

        protected override void OnPaint(PaintEventArgs e)
        {
            var g = e.Graphics;
            g.SmoothingMode = SmoothingMode.AntiAlias;
            using (var brush = new SolidBrush(Ui.Carbon))
                g.FillRectangle(brush, ClientRectangle);
            using (var pen = new Pen(Ui.StructureSoft))
                g.DrawRectangle(pen, 0, 0, Width - 1, Height - 1);
            if (samples.Count < 2)
            {
                TextRenderer.DrawText(g, EmptyText, Ui.Small, ClientRectangle, Ui.Faint,
                    TextFormatFlags.HorizontalCenter | TextFormatFlags.VerticalCenter | TextFormatFlags.NoPrefix);
                return;
            }
            var values = samples.ToArray();
            double low = Minimum ?? values.Min();
            double high = Maximum ?? values.Max();
            if (Math.Abs(high - low) < .0001) { high = low + 1; }
            var points = new Point[values.Length];
            for (int i = 0; i < values.Length; i++)
            {
                int x = 3 + (int)Math.Round((Width - 7) * i / (double)(values.Length - 1));
                double fraction = (values[i] - low) / (high - low);
                int y = Height - 4 - (int)Math.Round((Height - 9) * fraction);
                points[i] = new Point(x, y);
            }
            using (var pen = new Pen(Accent, 1.6f) { LineJoin = LineJoin.Round })
                g.DrawLines(pen, points);
            using (var brush = new SolidBrush(Accent))
                g.FillEllipse(brush, points[points.Length - 1].X - 2, points[points.Length - 1].Y - 2, 4, 4);
        }
    }


    internal sealed class MetricCard : Control
    {
        public string Title { get; set; }
        public string Value { get; set; }
        public string Detail { get; set; }
        public Color Accent { get; set; }

        public MetricCard()
        {
            SetStyle(ControlStyles.UserPaint | ControlStyles.AllPaintingInWmPaint |
                ControlStyles.OptimizedDoubleBuffer | ControlStyles.ResizeRedraw, true);
            Accent = Ui.Cyan;
            Height = 82;
            Title = "METRIC";
            Value = "—";
            Detail = "";
            BackColor = Ui.Obsidian;
        }

        protected override void OnPaint(PaintEventArgs e)
        {
            var g = e.Graphics;
            g.SmoothingMode = SmoothingMode.AntiAlias;
            using (var brush = new SolidBrush(BackColor))
                g.FillRectangle(brush, ClientRectangle);
            using (var path = Ui.CutPanel(new Rectangle(0, 0, Width - 1, Height - 1), 9))
            {
                Ui.FillPath(g, path, Ui.Carbon);
                Ui.StrokePath(g, path, Ui.Structure, 1);
            }
            using (var brush = new SolidBrush(Accent)) g.FillRectangle(brush, 0, 0, 3, Height - 1);
            const TextFormatFlags flags = TextFormatFlags.NoPrefix | TextFormatFlags.SingleLine | TextFormatFlags.EndEllipsis;
            int w = Math.Max(1, Width - 20), y = 8;
            int titleH = Ui.SmallStrong.Height + 2, numberH = Ui.Heading.Height + 3;
            TextRenderer.DrawText(g, Title.ToUpperInvariant(), Ui.SmallStrong,
                new Rectangle(13, y, w, titleH), Ui.Muted, flags);
            TextRenderer.DrawText(g, Value, Ui.Heading, new Rectangle(13, y + titleH, w, numberH), Accent, flags);
            if (!string.IsNullOrEmpty(Detail))
                TextRenderer.DrawText(g, Detail, Ui.Small,
                    new Rectangle(13, y + titleH + numberH, w, Ui.Small.Height + 2), Ui.Muted, flags);
        }
    }

    // Window caption controls for the custom chrome: minimize, maximize or
    // restore, and close, rendered as one composed strip so spacing, hover
    // and press geometry stay consistent.  The close segment carries the
    // destructive red wash familiar from native windows, pre-blended onto
    // the CORRUPTURE surface.
    internal sealed class CaptionButtonStrip : Control
    {
        public event EventHandler MinimizeRequested;
        public event EventHandler MaximizeToggleRequested;
        public event EventHandler CloseRequested;
        private bool maximized;
        private int hot = -1, pressedSegment = -1;
        private readonly MotionChannels[] segments = new MotionChannels[3];
        private void AnimateSegments()
        {
            for (int i = 0; i < segments.Length; i++)
            {
                segments[i].Hover.To(i == hot ? 1 : 0, Motion.HoverMs);
                segments[i].Press.To(i == pressedSegment ? 1 : 0, Motion.PressMs);
            }
        }

        public bool Maximized
        {
            get { return maximized; }
            set { maximized = value; Invalidate(); }
        }

        public CaptionButtonStrip()
        {
            for (int i = 0; i < segments.Length; i++) segments[i] = new MotionChannels(this);
            SetStyle(ControlStyles.UserPaint | ControlStyles.AllPaintingInWmPaint |
                ControlStyles.OptimizedDoubleBuffer | ControlStyles.ResizeRedraw, true);
            BackColor = Ui.Void;
            Width = 126;
            Height = 30;
        }

        private int SegmentWidth { get { return Math.Max(30, Width / 3); } }

        private int SegmentAt(int x)
        {
            int seg = SegmentWidth;
            if (x < 0 || x >= seg * 3) return -1;
            return x / seg;
        }

        protected override void OnLayout(LayoutEventArgs e)
        {
            base.OnLayout(e);
            Width = SegmentWidth * 3;
        }

        protected override void OnMouseMove(MouseEventArgs e)
        {
            int segment = SegmentAt(e.X);
            if (segment != hot) { hot = segment; AnimateSegments(); }
            base.OnMouseMove(e);
        }

        protected override void OnMouseLeave(EventArgs e)
        {
            hot = -1;
            pressedSegment = -1;
            AnimateSegments();
            base.OnMouseLeave(e);
        }

        protected override void OnMouseDown(MouseEventArgs e)
        {
            if (e.Button == MouseButtons.Left)
            {
                pressedSegment = SegmentAt(e.X);
                AnimateSegments();
            }
            base.OnMouseDown(e);
        }

        protected override void OnMouseUp(MouseEventArgs e)
        {
            int segment = pressedSegment;
            pressedSegment = -1;
            AnimateSegments();
            if (e.Button == MouseButtons.Left && segment >= 0 && segment == SegmentAt(e.X))
            {
                if (segment == 0) { var fire = MinimizeRequested; if (fire != null) fire(this, EventArgs.Empty); }
                else if (segment == 1) { var fire = MaximizeToggleRequested; if (fire != null) fire(this, EventArgs.Empty); }
                else { var fire = CloseRequested; if (fire != null) fire(this, EventArgs.Empty); }
            }
            base.OnMouseUp(e);
        }

        protected override void OnPaint(PaintEventArgs e)
        {
            var g = e.Graphics;
            g.SmoothingMode = SmoothingMode.AntiAlias;
            using (var brush = new SolidBrush(BackColor))
                g.FillRectangle(brush, ClientRectangle);
            int seg = SegmentWidth;
            for (int i = 0; i < 3; i++)
            {
                var bounds = new Rectangle(i * seg, 0, seg, Height);
                bool closing = i == 2;
                double h = segments[i].HoverValue, p = segments[i].PressValue;
                Color wash = Ui.Blend(BackColor, closing ? Ui.Error : Ui.Spectral,
                    closing ? h * (.55 + .15 * p) : h * (.10 + .10 * p));
                using (var brush = new SolidBrush(wash)) g.FillRectangle(brush, bounds);
                var icon = i == 0 ? FluxIcon.Minimize : i == 1 ? (maximized ? FluxIcon.Restore : FluxIcon.Maximize) : FluxIcon.Close;
                Color glyph = !Enabled ? Ui.Faint : Ui.Blend(Ui.Muted, closing ? Color.White : Ui.Spectral, h);
                int box = 15;
                FluxIcons.Draw(g, icon, new Rectangle(bounds.X + (seg - box) / 2, (Height - box) / 2, box, box), glyph, 1.3f);
            }
            using (var pen = new Pen(Ui.StructureSoft, 1))
            {
                g.DrawLine(pen, seg, 7, seg, Height - 7);
                g.DrawLine(pen, seg * 2, 7, seg * 2, Height - 7);
            }
        }
    }

    // Themed modal dialog shell for CORRUPTURE.  Native MessageBox chrome is
    // the one remaining stock-white surface in the application; this shell
    // renders the window border, title band, icon accent and action row in
    // the same visual language as the rest of the portal.
    internal sealed class FluxDialog : FluxWindow
    {
        public int Result { get; private set; }
        private int cancelIndex = -1, defaultIndex = -1;
        public sealed class ActionSpec
        {
            public string Text;
            public FluxButtonKind Kind = FluxButtonKind.Secondary;
            public FluxIcon Icon = FluxIcon.None;
            public bool Cancel, Default;
        }

        // Returns the index of the chosen action, or cancelIndex / -1 when dismissed.
        public static int Show(IWin32Window owner, string title, string message, string detail, FluxIcon icon, params ActionSpec[] actions)
        {
            using (var dialog = new FluxDialog(title, message, detail, icon, actions))
            {
                dialog.ShowDialog(owner);
                return dialog.Result;
            }
        }

        private FluxDialog(string title, string message, string detail, FluxIcon icon, ActionSpec[] actions)
        {
            Text = title;
            Resizable = false;
            Emblem = icon == FluxIcon.None ? FluxIcon.Info : icon;
            Accent = icon == FluxIcon.Warning ? Ui.Warning : icon == FluxIcon.Error ? Ui.Error :
                actions.Length > 1 ? Ui.GoldDim : Ui.Cyan;
            int pad = Ui.S(24), gap = Ui.S(8);
            var widths = actions.Select(a => Math.Max(Ui.S(96), TextRenderer.MeasureText(a.Text, Ui.Button).Width +
                Ui.S(a.Icon == FluxIcon.None ? 34 : 56))).ToArray();
            Width = Math.Max(Ui.S(478), widths.Sum() + gap * actions.Length + 2 * pad);
            int w = Width - 2 * pad, top = Padding.Top + gap;
            foreach (bool main in new[] { true, false })
            {
                string copy = main ? message : detail;
                if (string.IsNullOrEmpty(copy)) continue;
                var font = main ? Ui.BodyStrong : Ui.Small;
                int h = TextRenderer.MeasureText(copy, font, new Size(w, 4000),
                    TextFormatFlags.WordBreak | TextFormatFlags.NoPrefix).Height + Ui.S(3);
                Controls.Add(new Label { Text = copy, Left = pad, Top = top, Width = w, Height = h,
                    Font = font, ForeColor = main ? Ui.Spectral : Ui.Muted, UseMnemonic = false });
                top += h + gap;
            }
            top += Ui.S(14);
            int right = Width - pad;
            for (int i = 0; i < actions.Length; i++)
            {
                var spec = actions[i];
                int index = i;
                right -= widths[i];
                var button = new FluxButton { Text = spec.Text, Kind = spec.Kind, Icon = spec.Icon, Left = right,
                    Top = top, Height = Ui.S(36), Width = widths[i], TabIndex = i };
                button.Click += delegate { Result = index; DialogResult = DialogResult.OK; };
                Controls.Add(button);
                if (spec.Cancel) { cancelIndex = i; CancelButton = button; }
                if (spec.Default || i == 0) { defaultIndex = i; AcceptButton = button; }
                right -= gap;
            }
            Height = top + Ui.S(56);
            Result = cancelIndex;
            Shown += delegate { if (defaultIndex >= 0) ((Control)AcceptButton).Focus(); };
        }

        internal static void Inform(IWin32Window owner, string title, string message, FluxIcon icon)
        {
            Show(owner, title, message, null, icon, new ActionSpec { Text = "OK", Kind = FluxButtonKind.Primary, Default = true });
        }
    }

    internal sealed class FluxInputDialog : FluxWindow
    {
        internal readonly FluxTextBox Input;
        internal readonly Label Error;
        internal string Result { get; private set; }
        private readonly Func<string, string> normalize;
        internal FluxInputDialog(string title, string heading, string note, string initial,
            string action, Func<string, string> validate, params FluxToggleRow[] options)
        {
            Text = title;
            Resizable = false;
            Emblem = FluxIcon.Pencil;
            normalize = validate;
            Width = Ui.S(512);
            int pad = Ui.S(24), w = Width - 2 * pad;
            Controls.Add(new Label { Text = heading, Font = Ui.SmallStrong, ForeColor = Ui.GoldDim,
                Left = pad, Top = Padding.Top, Width = w, Height = Ui.S(20), UseMnemonic = false });
            Input = new FluxTextBox { Text = initial ?? "", AccessibleName = heading, Font = Ui.Body };
            var field = new FluxInputWell(Input) { Left = pad, Top = Padding.Top + Ui.S(23), Width = w, Height = Ui.S(36) };
            Controls.Add(field);
            int y = field.Bottom + Ui.S(8);
            int noteHeight = TextRenderer.MeasureText(note, Ui.Small, new Size(w, 1200),
                TextFormatFlags.WordBreak | TextFormatFlags.NoPrefix).Height + Ui.S(6);
            Controls.Add(new Label { Text = note, Font = Ui.Small, ForeColor = Ui.Muted, Left = pad,
                Top = y, Width = w, Height = noteHeight, UseMnemonic = false });
            y += noteHeight;
            foreach (var row in options)
            {
                if (row == null) continue;
                row.SetBounds(pad, y, w, Math.Max(Ui.S(32), TextRenderer.MeasureText(row.Text, row.Font,
                    new Size(w - Ui.S(48), 500), TextFormatFlags.WordBreak | TextFormatFlags.NoPrefix).Height + Ui.S(8)));
                Controls.Add(row);
                y = row.Bottom;
            }
            Error = new Label { Left = pad, Top = y + Ui.S(4), Height = Ui.S(36), Width = w,
                Font = Ui.Small, ForeColor = Ui.Error, UseMnemonic = false, AccessibleRole = AccessibleRole.Alert };
            Controls.Add(Error);
            int buttonWidth = Math.Max(Ui.S(140), TextRenderer.MeasureText(action, Ui.Button).Width + Ui.S(56));
            var accept = new FluxButton { Text = action, Kind = FluxButtonKind.Primary, Icon = FluxIcon.Check,
                Left = Width - pad - buttonWidth, Width = buttonWidth, Top = Error.Bottom + Ui.S(4), Height = Ui.S(36) };
            var cancel = new FluxButton { Text = "Cancel", Kind = FluxButtonKind.Ghost, Left = accept.Left - Ui.S(112),
                Width = Ui.S(104), Height = accept.Height, Top = accept.Top, DialogResult = DialogResult.Cancel };
            accept.Click += delegate { if (TryCommit()) DialogResult = DialogResult.OK; };
            Controls.AddRange(new Control[] { cancel, accept });
            AcceptButton = accept;
            CancelButton = cancel;
            Height = accept.Bottom + Ui.S(20);
            Shown += delegate { Input.Focus(); Input.SelectAll(); };
        }
        internal bool TryCommit()
        {
            try
            {
                Result = normalize(Input.Text);
                Error.Text = "";
                return true;
            }
            catch (FormatException error)
            {
                Result = null;
                Error.Text = error.Message;
                Input.Focus();
                Input.SelectAll();
                return false;
            }
        }
    }

    // Path selection stays read-only. Only the caller performs an import,
    // export or overwrite, after its normal validation and consent checks.
    internal sealed class FluxPathDialog : FluxWindow
    {
        internal enum Purpose { Open, Save, Folder }
        private readonly Purpose purpose;
        internal string Filter = "All files|*.*", InitialDirectory, FileName, DefaultExt;
        internal string SelectedPath, Title, Description;
        internal bool OverwritePrompt = true, AddExtension = true;
        private readonly FluxTextBox location, name;
        private readonly FluxDropdown types, places;
        private readonly FluxList rows;
        private readonly Label status;
        private string current;
        private bool loading;
        internal bool Ready { get { return !loading && current != null && current == location.Text; } }
        private int revision;
        private string[] filters;
        private static string lastFolder;

        private sealed class Entry
        {
            internal string Path, Name;
            internal bool Folder;
            public override string ToString() { return Name; }
        }

        internal FluxPathDialog(Purpose mode)
        {
            purpose = mode;
            Emblem = mode == Purpose.Save ? FluxIcon.Save : FluxIcon.External;
            Size = new Size(Ui.S(740), Ui.S(510));
            MinimumSize = new Size(Ui.S(580), Ui.S(380));
            var top = new TableLayoutPanel { Dock = DockStyle.Top, Height = Ui.S(44), ColumnCount = 4, RowCount = 1 };
            top.ColumnStyles.Add(new ColumnStyle(SizeType.Absolute, Ui.S(166)));
            top.ColumnStyles.Add(new ColumnStyle(SizeType.Absolute, Ui.S(50)));
            top.ColumnStyles.Add(new ColumnStyle(SizeType.Percent, 100));
            top.ColumnStyles.Add(new ColumnStyle(SizeType.Absolute, Ui.S(64)));
            places = new FluxDropdown { Dock = DockStyle.Fill, AccessibleName = "Locations", PlaceholderText = "Locations" };
            var homes = new Dictionary<string, string>();
            homes["Desktop"] = Environment.GetFolderPath(Environment.SpecialFolder.DesktopDirectory);
            homes["Documents"] = Environment.GetFolderPath(Environment.SpecialFolder.MyDocuments);
            homes["Downloads"] = Path.Combine(Environment.GetFolderPath(Environment.SpecialFolder.UserProfile), "Downloads");
            homes["Pictures"] = Environment.GetFolderPath(Environment.SpecialFolder.MyPictures);
            homes["Videos"] = Environment.GetFolderPath(Environment.SpecialFolder.MyVideos);
            foreach (string drive in Environment.GetLogicalDrives()) homes[drive] = drive;
            foreach (var place in homes.Keys) places.Items.Add(place);
            places.SelectionChangeCommitted += delegate {
                string key = places.SelectedItem as string;
                if (key != null) Browse(homes[key]);
                places.SelectedIndex = -1;
            };
            top.Controls.Add(places, 0, 0);
            var up = new FluxButton { Icon = FluxIcon.ChevronUp, IconOnly = true, Dock = DockStyle.Fill, AccessibleName = "Parent folder" };
            up.Click += delegate { if (current != null) Browse(Path.Combine(current, "..")); };
            top.Controls.Add(up, 1, 0);
            location = new FluxTextBox { Font = Ui.Body, AccessibleName = "Folder path" };
            top.Controls.Add(new FluxInputWell(location) { Dock = DockStyle.Fill }, 2, 0);
            var go = new FluxButton { Text = "Go", Dock = DockStyle.Fill };
            go.Click += delegate { Browse(location.Text); };
            top.Controls.Add(go, 3, 0);
            location.KeyDown += (s, e) => {
                if (e.KeyCode == Keys.Enter) { Browse(location.Text); e.SuppressKeyPress = true; }
            };
            rows = new FluxList { Dock = DockStyle.Fill, AccessibleName = "Folders and files", Display = item => item.ToString() };
            rows.DrawItem += (s, e) => {
                var entry = (Entry)rows.Items[e.Index];
                var r = e.Bounds;
                if (entry.Folder) FluxIcons.Draw(e.Graphics, FluxIcon.ChevronRight,
                    new Rectangle(Ui.S(12), r.Y + (r.Height - Ui.S(14)) / 2, Ui.S(14), Ui.S(14)), Ui.GoldDim);
                r.X += Ui.S(36);
                r.Width -= Ui.S(48);
                TextRenderer.DrawText(e.Graphics, entry.Name, entry.Folder ? Ui.BodyStrong : Ui.Body, r,
                    entry.Folder ? Ui.GoldDim : Ui.Spectral, TextFormatFlags.VerticalCenter | TextFormatFlags.NoPrefix | TextFormatFlags.EndEllipsis);
            };
            var bottom = new TableLayoutPanel { Dock = DockStyle.Bottom, Height = Ui.S(86), ColumnCount = 3, RowCount = 2 };
            bottom.ColumnStyles.Add(new ColumnStyle(SizeType.Percent, 100));
            bottom.ColumnStyles.Add(new ColumnStyle(SizeType.Absolute, Ui.S(106)));
            bottom.ColumnStyles.Add(new ColumnStyle(SizeType.Absolute, Ui.S(135)));
            bottom.RowStyles.Add(new RowStyle(SizeType.Percent, 50));
            bottom.RowStyles.Add(new RowStyle(SizeType.Percent, 50));
            status = new Label { Dock = DockStyle.Fill, TextAlign = ContentAlignment.MiddleLeft, Font = Ui.Small,
                ForeColor = Ui.Muted, UseMnemonic = false, AutoEllipsis = true };
            var options = new TableLayoutPanel { Dock = DockStyle.Fill, Margin = Padding.Empty, ColumnCount = 2, RowCount = 1 };
            options.ColumnStyles.Add(new ColumnStyle(SizeType.Absolute, Ui.S(160)));
            options.ColumnStyles.Add(new ColumnStyle(SizeType.Percent, 100));
            var windows = new FluxButton { Text = "Windows dialog", Icon = FluxIcon.External,
                TextAlignCenteredWithIcon = true, Kind = FluxButtonKind.Secondary, Dock = DockStyle.Fill };
            windows.Click += delegate { ShowWindowsPicker(); };
            options.Controls.Add(windows, 0, 0);
            options.Controls.Add(status, 1, 0);
            bottom.Controls.Add(options, 0, 0);
            types = new FluxDropdown { Dock = DockStyle.Fill, AccessibleName = "File type", Visible = mode != Purpose.Folder };
            bottom.Controls.Add(types, 1, 0);
            bottom.SetColumnSpan(types, 2);
            name = new FluxTextBox { Font = Ui.Body, AccessibleName = mode == Purpose.Folder ? "Folder" : "File name" };
            bottom.Controls.Add(new FluxInputWell(name) { Dock = DockStyle.Fill }, 0, 1);
            var cancel = new FluxButton { Text = "Cancel", Kind = FluxButtonKind.Ghost, Dock = DockStyle.Fill, DialogResult = DialogResult.Cancel };
            var accept = new FluxButton { Text = mode == Purpose.Save ? "Save" : mode == Purpose.Folder ? "Select folder" : "Open",
                Kind = FluxButtonKind.Primary, Dock = DockStyle.Fill };
            bottom.Controls.Add(cancel, 1, 1);
            bottom.Controls.Add(accept, 2, 1);
            CancelButton = cancel;
            AcceptButton = accept;
            accept.Click += delegate { Choose(); };
            rows.SelectedIndexChanged += delegate {
                var selected = rows.SelectedItem as Entry;
                if (selected != null && (!selected.Folder || purpose == Purpose.Folder)) name.Text = selected.Name;
            };
            rows.DoubleClick += delegate { Visit(); };
            rows.KeyDown += (s, e) => {
                if (e.KeyCode == Keys.Enter) { Visit(); e.SuppressKeyPress = true; }
                if (e.KeyCode == Keys.Back) { up.PerformClick(); e.SuppressKeyPress = true; }
            };
            Controls.Add(rows);
            Controls.Add(top);
            Controls.Add(bottom);
            Load += delegate {
                Text = Title ?? Description ?? (mode == Purpose.Save ? "Save file" : "Open file");
                filters = Filter.Split('|');
                for (int i = 0; i + 1 < filters.Length; i += 2) types.Items.Add(filters[i]);
                types.SelectedIndex = 0;
                types.SelectedIndexChanged += delegate { if (current != null) Browse(current); };
                name.Text = FileName ?? "";
                Browse(SelectedPath ?? InitialDirectory ?? lastFolder ?? homes["Documents"]);
            };
            Shown += delegate { name.Focus(); name.SelectAll(); };
        }

        private void Visit()
        {
            var selected = rows.SelectedItem as Entry;
            if (selected == null) return;
            if (selected.Folder) Browse(selected.Path);
            else { name.Text = selected.Name; Choose(); }
        }

        private void Fail(string message) { status.ForeColor = Ui.Error; status.Text = message; }
        private string[] Patterns { get { return filters[types.SelectedIndex * 2 + 1].Split(';'); } }

        private async void Browse(string path)
        {
            int request = ++revision;
            loading = true;
            try
            {
                path = Environment.ExpandEnvironmentVariables(path.Trim().Trim('"'));
                if (path.Length == 0) path = Environment.GetFolderPath(Environment.SpecialFolder.UserProfile);
                path = Path.GetFullPath(Path.Combine(current ?? Environment.CurrentDirectory, path));
                var patterns = Patterns.Select(p => new Regex("^" + Regex.Escape(p == "*.*" ? "*" : p)
                    .Replace("\\*", ".*").Replace("\\?", ".") + "$", RegexOptions.IgnoreCase)).ToArray();
                status.ForeColor = Ui.Muted;
                status.Text = "Opening folder…";
                location.Text = path;
                rows.ClearItems();
                var entries = await System.Threading.Tasks.Task.Run(() => {
                    var info = new DirectoryInfo(path);
                    IEnumerable<FileSystemInfo> children = purpose == Purpose.Folder ?
                        (IEnumerable<FileSystemInfo>)info.EnumerateDirectories() : info.EnumerateFileSystemInfos();
                    return children.Select(f => new Entry { Name = f.Name, Path = f.FullName, Folder = f is DirectoryInfo })
                        .Where(f => f.Folder || patterns.Any(p => p.IsMatch(f.Name)))
                        .OrderByDescending(f => f.Folder).ThenBy(f => f.Name, StringComparer.CurrentCultureIgnoreCase).ToArray();
                });
                if (IsDisposed || request != revision) return;
                current = path;
                if (purpose == Purpose.Folder) name.Text = path;
                else if (purpose == Purpose.Open && !string.IsNullOrEmpty(name.Text) && name.Text != FileName) name.Clear();
                rows.Items.AddRange(entries);
                rows.Invalidate();
                status.Text = entries.Length == 0 ? "No matching items" : entries.Length + " items";
            }
            catch (Exception error) { if (!IsDisposed && request == revision) Fail(error.Message); }
            finally { if (request == revision) loading = false; }
        }

        private void ShowWindowsPicker()
        {
            try
            {
                string folder = loading ? location.Text : current ?? location.Text;
                if (purpose == Purpose.Folder)
                {
                    using (var picker = new FolderBrowserDialog {
                        Description = Description ?? Title ?? "Select folder", ShowNewFolderButton = false,
                        SelectedPath = Path.Combine(folder, name.Text) })
                    {
                        if (picker.ShowDialog(this) == DialogResult.OK) CommitPath(picker.SelectedPath);
                    }
                    return;
                }
                using (FileDialog picker = purpose == Purpose.Open
                    ? (FileDialog)new OpenFileDialog { CheckFileExists = true }
                    : new SaveFileDialog { OverwritePrompt = false })
                {
                    picker.Title = Text;
                    picker.InitialDirectory = folder;
                    picker.FileName = name.Text;
                    picker.Filter = Filter;
                    picker.FilterIndex = types.SelectedIndex + 1;
                    picker.DefaultExt = DefaultExt ?? "";
                    picker.AddExtension = AddExtension;
                    picker.RestoreDirectory = true;
                    if (picker.ShowDialog(this) == DialogResult.OK)
                        CommitPath(picker.FileName, true);
                }
            }
            catch (Exception error) { Fail(error.Message); }
        }

        private void Choose()
        {
            try
            {
                if (loading) return;
                if (!Ready) { Browse(location.Text); return; }
                string leaf = name.Text.Trim().Trim('"');
                if (leaf.Length == 0) { Fail("Enter a name or select an item."); return; }
                CommitPath(Path.GetFullPath(Path.Combine(current, leaf)));
            }
            catch (Exception error) { Fail(error.Message); }
        }

        private void CommitPath(string path, bool extensionHandled = false)
        {
            if (purpose == Purpose.Folder)
            {
                if (!Directory.Exists(path)) { Fail("Choose an existing folder."); return; }
                SelectedPath = path;
            }
            else
            {
                if (Directory.Exists(path)) { Browse(path); return; }
                if (!extensionHandled && AddExtension && !Path.HasExtension(path) && (purpose == Purpose.Save || !File.Exists(path)))
                {
                    string extension = DefaultExt ?? Patterns[0].TrimStart('*', '.');
                    if (extension.Length > 0 && extension.IndexOf('*') < 0) path += "." + extension;
                }
                if (!Directory.Exists(Path.GetDirectoryName(path)) || Path.GetFileName(path).IndexOfAny(Path.GetInvalidFileNameChars()) >= 0 ||
                    Directory.Exists(path) || Regex.IsMatch(Path.GetFileName(path), @"^(CON|PRN|AUX|NUL|COM[1-9]|LPT[1-9])(\.|$)", RegexOptions.IgnoreCase))
                { Fail("Choose a valid file name in an existing folder."); return; }
                if (purpose == Purpose.Open && !File.Exists(path)) { Fail("Choose an existing file."); return; }
                if (purpose == Purpose.Save && OverwritePrompt && File.Exists(path) &&
                    FluxDialog.Show(this, "Replace file?", path, "The existing file will be overwritten.", FluxIcon.Warning,
                        new FluxDialog.ActionSpec { Text = "Replace", Kind = FluxButtonKind.Danger },
                        new FluxDialog.ActionSpec { Text = "Cancel", Cancel = true, Default = true }) != 0) return;
                FileName = path;
            }
            lastFolder = purpose == Purpose.Folder ? path : Path.GetDirectoryName(path);
            DialogResult = DialogResult.OK;
        }
    }

    internal sealed class FluxColorDialog : FluxWindow
    {
        internal Color SelectedColor { get; private set; }
        internal FluxColorDialog(Color initial)
        {
            Text = "Choose color";
            Resizable = false;
            Emblem = FluxIcon.Makeup;
            Size = new Size(Ui.S(450), Ui.S(258));
            var swatch = new FluxPanel { Left = Ui.S(22), Top = Ui.S(60), Width = Ui.S(68), Height = Ui.S(106) };
            var values = new[] { (int)initial.R, (int)initial.G, (int)initial.B };
            var hex = new FluxTextBox { Font = Ui.MonoSmall, AccessibleName = "Hex color" };
            var apply = new FluxButton { Text = "Use color", Kind = FluxButtonKind.Primary, Left = Ui.S(300),
                Top = Ui.S(198), Width = Ui.S(128), Height = Ui.S(36), DialogResult = DialogResult.OK };
            var cancel = new FluxButton { Text = "Cancel", Kind = FluxButtonKind.Ghost, Left = Ui.S(190),
                Top = apply.Top, Width = Ui.S(100), Height = apply.Height, DialogResult = DialogResult.Cancel };
            var sliders = new FluxSlider[3];
            var inputs = new FluxNumberBox[3];
            bool syncing = false;
            Action<bool> refresh = updateHex => {
                syncing = true;
                SelectedColor = Color.FromArgb(values[0], values[1], values[2]);
                swatch.BackColor = SelectedColor;
                if (updateHex) hex.Text = ColorTranslator.ToHtml(SelectedColor);
                for (int i = 0; i < 3; i++) { sliders[i].Value = values[i]; inputs[i].Value = values[i]; }
                apply.Enabled = true;
                syncing = false;
            };
            for (int i = 0; i < 3; i++)
            {
                int channel = i, top = Ui.S(56 + i * 41);
                string name = new[] { "Red", "Green", "Blue" }[i];
                var slider = sliders[i] = new FluxSlider { Left = Ui.S(106), Width = Ui.S(230), Top = top,
                    Maximum = 255, WholeFrames = true, AccessibleName = name, Accent = new[] { Ui.Error, Ui.Success, Ui.Cyan }[i] };
                var box = inputs[i] = new FluxNumberBox { Maximum = 255, Left = Ui.S(344), Top = top, Width = Ui.S(80), AccessibleName = name };
                slider.ValueChanged += delegate { if (!syncing) { values[channel] = (int)slider.Value; refresh(true); } };
                box.ValueChanged += delegate { if (!syncing) { values[channel] = (int)box.Value; refresh(true); } };
                Controls.AddRange(new Control[] { slider, box });
            }
            hex.TextChanged += delegate {
                if (syncing) return;
                apply.Enabled = Regex.IsMatch(hex.Text, "^#[0-9a-fA-F]{6}$");
                if (!apply.Enabled) return;
                Color c = ColorTranslator.FromHtml(hex.Text);
                values[0] = c.R; values[1] = c.G; values[2] = c.B;
                refresh(false);
            };
            Controls.AddRange(new Control[] { swatch, new FluxInputWell(hex) { Left = Ui.S(22), Width = Ui.S(116), Top = apply.Top }, apply, cancel });
            AcceptButton = apply;
            CancelButton = cancel;
            refresh(true);
        }
    }

    // Framed read-only text window shared by the document viewer, session
    // diagnostics and the effective-config inspector.  The content reads from
    // a padded dark surface with a mono readout and a themed action row —
    // the same clean window language as FLUXFORM Clean Output: brand icon,
    // immersive dark caption, no stock-white chrome.
    internal sealed class FluxTextWindow : FluxWindow, IMessageFilter
    {
        protected override void OnShown(EventArgs e)
        {
            base.OnShown(e);
            Application.AddMessageFilter(this);
        }
        protected override void Dispose(bool disposing)
        {
            if (disposing) Application.RemoveMessageFilter(this);
            base.Dispose(disposing);
        }
        public bool PreFilterMessage(ref Message m)
        {
            if (m.Msg != 0x20A || !Visible || !Enabled || Form.ActiveForm != this) return false;
            var well = Content.Parent as FluxInputWell;
            return well != null && well.ClientRectangle.Contains(well.PointToClient(Cursor.Position))
                && well.ScrollDocument((short)(m.WParam.ToInt64() >> 16));
        }
        public readonly TextBox Content;
        private readonly FlowLayoutPanel actions;

        public FluxTextWindow(string title, string text)
        {
            Text = title;
            BackColor = Ui.Void;
            ForeColor = Ui.Spectral;
            Font = Ui.Body;
            StartPosition = FormStartPosition.CenterParent;
            MinimizeBox = false;
            KeyPreview = true;
            BrandAssets.Apply(this);
            var pad = new Panel { Dock = DockStyle.Fill, BackColor = Ui.Void,
                Padding = new Padding(14, 12, 14, 12) };
            Content = new FluxTextBox { Text = text, ReadOnly = true, Multiline = true,
                Dock = DockStyle.Fill,
                BackColor = Ui.Obsidian, ForeColor = Ui.Spectral,
                BorderStyle = BorderStyle.None, Font = Ui.Mono,
                AccessibleName = title };
            pad.Controls.Add(new FluxInputWell((FluxTextBox)Content) { Dock = DockStyle.Fill });
            Controls.Add(pad);
            actions = new FlowLayoutPanel { Dock = DockStyle.Bottom, Height = 46,
                FlowDirection = FlowDirection.RightToLeft, WrapContents = false,
                BackColor = Ui.Void, Padding = new Padding(14, 7, 14, 0), Visible = false };
            Controls.Add(actions);
        }

        // The action row flows right-to-left: add actions in reverse reading
        // order so the last-added button lands leftmost, matching FluxDialog.
        public FluxButton AddAction(string text, Action action, FluxButtonKind kind = FluxButtonKind.Secondary)
        {
            actions.Visible = true;
            var button = new FluxButton { Text = text, Kind = kind, Height = 32,
                Margin = new Padding(8, 0, 0, 0),
                Width = Math.Max(96, TextRenderer.MeasureText(text, Ui.Button).Width + 30) };
            button.Click += (s, e) => action();
            actions.Controls.Add(button);
            return button;
        }

        public FluxButton AddCloseAction()
        {
            return AddAction("Close", Close, FluxButtonKind.Ghost);
        }

        protected override void OnKeyDown(KeyEventArgs e)
        {
            if (e.KeyCode == Keys.Escape)
            {
                Close();
                e.Handled = true;
                return;
            }
            base.OnKeyDown(e);
        }
    }

}
