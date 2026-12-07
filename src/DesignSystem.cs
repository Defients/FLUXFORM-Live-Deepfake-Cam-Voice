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

        // Display typography factory.  Creature Display ships only in Regular;
        // it is already a display-weight face, so strong hierarchy is carried
        // by size/color/state rather than synthesized bold.  If loading fails,
        // callers receive their prior Segoe family and requested style.
        public static Font DisplayFont(string fallbackFamily, float points, FontStyle fallbackStyle)
        {
            FontFamily creature = CreatureFonts.Family;
            if (creature != null)
                return new Font(creature, points * SimulatedScale, FontStyle.Regular, GraphicsUnit.Point);
            return F(fallbackFamily, points, fallbackStyle);
        }

        // CORRUPTURE — Lustrous Obsidian semantic foundation.  PRISMATIX VI
        // keeps the neutral axis in warm graphite mineral tones: obsidian,
        // blackened alloy, smoked glass, champagne metal, restrained identity
        // violet and operational cyan.  Elevation levels:
        //   L0 Void       — foundational shell
        //   L1 Obsidian   — primary workspace surfaces
        //   L2 Alloy/Carbon — structural surfaces and standard interactive areas
        //   L3 ScarGlass  — elevated inspectors, selected objects, dialogs
        //   L4            — floating overlays (rendered as deepest scar glass)
        public static readonly Color Void = Color.FromArgb(12, 12, 18);        // #0C0C12 foundational obsidian
        public static readonly Color Obsidian = Color.FromArgb(16, 16, 23);   // #101017 primary workspace surface
        public static readonly Color Alloy = Color.FromArgb(25, 24, 33);      // blackened alloy structure
        public static readonly Color Carbon = Color.FromArgb(33, 31, 43);     // #211F2B graphite content surface
        public static readonly Color CarbonRaised = Color.FromArgb(43, 40, 54);
        public static readonly Color ScarGlass = Color.FromArgb(47, 43, 60);  // smoked graphite-violet glass
        public static readonly Color ScarDeep = Color.FromArgb(34, 31, 43);   // scar glass recessed depth
        // Structure is a panel seam, not the sole boundary of an interactive
        // control.  Interactive edges (slider wells, focus, buttons) carry
        // their own higher-contrast strokes.  Measured 2026-12-07 against
        // Carbon #211F2B: Structure ≈ 2.4:1, recorded as a seam exception.
        public static readonly Color Structure = Color.FromArgb(92, 86, 104);
        public static readonly Color StructureSoft = Color.FromArgb(72, 66, 84);
        public static readonly Color Gold = Color.FromArgb(184, 155, 106);    // #B89B6A champagne metal
        // GoldDim is meaningful text and focus metal.  #B09266 is ≥4.5:1 on
        // Scar Glass, the lightest common surface it is drawn on.
        public static readonly Color GoldDim = Color.FromArgb(176, 146, 102);
        public static readonly Color Cyan = Color.FromArgb(104, 201, 211);    // #68C9D3 operational cyan
        public static readonly Color CyanDim = Color.FromArgb(44, 100, 108);
        public static readonly Color Corruption = Color.FromArgb(121, 80, 201); // #7950C9 restrained identity violet
        public static readonly Color Rupture = Color.FromArgb(176, 148, 220); // violet text, ≥4.5:1 on Scar Glass
        public static readonly Color FluxViolet = Color.FromArgb(168, 85, 247);
        public static readonly Color FluxHighlight = Color.FromArgb(226, 181, 255);
        public static readonly Color FluxDepth = Color.FromArgb(121, 40, 216);
        public static readonly Color FluxBloom = Color.FromArgb(147, 51, 234);
        public static readonly Color Spectral = Color.FromArgb(232, 228, 224); // #E8E4E0 platinum foreground
        public static readonly Color Muted = Color.FromArgb(172, 166, 184);    // supporting text, ≥5.8:1 on Scar Glass
        // Faint is the quietest color still allowed for meaningful text.
        // #9E96AA is ≥4.5:1 on Scar Glass.  Do not use it for disabled-only
        // decoration; Decor is the resting non-text chrome color.
        public static readonly Color Faint = Color.FromArgb(158, 150, 170);
        public static readonly Color Decor = Color.FromArgb(132, 124, 148);
        public static readonly Color Success = Color.FromArgb(84, 214, 176);
        public static readonly Color Warning = Color.FromArgb(233, 174, 98);   // #E9AE62 amber — pending/warning, distinct from gold primary
        public static readonly Color Error = Color.FromArgb(239, 113, 136);
        // SPECTRIX anatomical influence crimson — a semantic editor-inspection
        // accent distinct from destructive/error chrome while remaining inside
        // the CORRUPTURE red-violet family.
        public static readonly Color SpectrixCrimson = Color.FromArgb(224, 91, 121);  // #E05B79 spectral crimson
        public static readonly Color Ink = Color.FromArgb(7, 7, 11);

        // Typography scale.  Creature Display carries titles, tabs and action
        // captions; Segoe UI remains the body/input face. Consolas is reserved
        // for genuinely technical readouts (hex masks, telemetry numerics).
        // Role scale.  Display faces carry brand and headings.  Segoe carries
        // anything a user must read to operate the instrument.  Consolas is
        // technical metadata only.  Supporting text stays within one step of
        // body so density never drops back to an 8 pt engineering label.
        public static readonly Font Brand = DisplayFont("Segoe UI", 17f, FontStyle.Bold);          // product wordmark
        public static readonly Font BrandSub = DisplayFont("Segoe UI", 8.2f, FontStyle.Bold);      // decorative signature
        public static readonly Font Heading = DisplayFont("Segoe UI Semibold", 15f, FontStyle.Regular); // destination title
        public static readonly Font Section = DisplayFont("Segoe UI Semibold", 10.5f, FontStyle.Regular); // section heading
        public static readonly Font Subhead = DisplayFont("Segoe UI Semibold", 11f, FontStyle.Regular);   // subsection
        public static readonly Font DialogTitle = DisplayFont("Segoe UI Semibold", 12f, FontStyle.Regular);
        public static readonly Font Button = F("Segoe UI", 9.5f, FontStyle.Regular);
        public static readonly Font ButtonSmall = F("Segoe UI", 9f, FontStyle.Regular);
        public static readonly Font Tab = DisplayFont("Segoe UI", 9.5f, FontStyle.Regular);
        public static readonly Font TabStrong = DisplayFont("Segoe UI Semibold", 9.5f, FontStyle.Regular);
        public static readonly Font InputLarge = F("Segoe UI", 15f, FontStyle.Regular);
        public static readonly Font Body = F("Segoe UI", 9.75f, FontStyle.Regular);                 // primary body
        public static readonly Font BodyStrong = F("Segoe UI Semibold", 9.75f, FontStyle.Regular);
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

        public static void StyleMenu(ToolStrip strip)
        {
            strip.Renderer = new ToolStripProfessionalRenderer(new MenuColors());
            strip.BackColor = Ui.Carbon;
            strip.ForeColor = Ui.Spectral;
            strip.Font = Ui.Body;
            strip.Padding = new Padding(3);
            foreach (ToolStripItem item in strip.Items)
            {
                item.ForeColor = Ui.Spectral;
                item.Font = Ui.Body;
                item.Padding = new Padding(6, 4, 6, 4);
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
        private const int TooltipWrapWidth = 270;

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
                foreach (string piece in paragraph.Split(new[] { ' ' }, StringSplitOptions.RemoveEmptyEntries))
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
                var lines = LayoutTooltip(text, Ui.S(TooltipWrapWidth), out width, out lineHeight);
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
                var lines = LayoutTooltip(e.ToolTipText, Ui.S(TooltipWrapWidth), out width, out lineHeight);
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

    internal enum FluxIcon
    {
        None, Studio, Avatars, Refinement, Makeup, Capture, Profiles, Performance, Output,
        Settings, ChevronDown, ChevronUp, ChevronRight, Collapse, Expand, Play, Stop, Demo,
        Clean, Save, Search, Star, Reset, Info, Warning, Error, Check, Camera,
        External, Close, Command, Maximize, Minimize, Restore, Voice,
        Pencil, Undo, Redo, More, Plus, Back, Help, Fullscreen, Person, Microphone, Wave, Route, Split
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
                        for (int row = 0; row < 3; row++)
                        {
                            int yy = y + 4 + row * 5;
                            graphics.DrawLine(pen, x + 2, yy, x + w - 2, yy);
                            int knob = row == 0 ? x + w / 3 : row == 1 ? x + 2 * w / 3 : cx;
                            graphics.FillEllipse(brush, knob - 2, yy - 2, 5, 5);
                        }
                        break;
                    case FluxIcon.Makeup:
                        graphics.DrawArc(pen, x + 3, y + 4, w - 6, h - 5, 20, 140);
                        graphics.DrawArc(pen, x + 3, y + 4, w - 6, h - 5, 200, 140);
                        graphics.DrawLine(pen, x + 4, cy + 1, x + w - 4, cy + 1);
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
                    case FluxIcon.ChevronDown:
                        graphics.DrawLines(pen, new[] { new Point(x + 4, y + 6), new Point(cx, y + h - 5), new Point(x + w - 4, y + 6) });
                        break;
                    case FluxIcon.ChevronUp:
                        graphics.DrawLines(pen, new[] { new Point(x + 4, y + h - 5), new Point(cx, y + 5), new Point(x + w - 4, y + h - 5) });
                        break;
                    case FluxIcon.ChevronRight:
                        graphics.DrawLines(pen, new[] { new Point(x + 6, y + 4), new Point(x + w - 5, cy), new Point(x + 6, y + h - 4) });
                        break;
                    case FluxIcon.Collapse:
                        graphics.DrawLines(pen, new[] { new Point(x + w - 5, y + 3), new Point(x + 4, cy), new Point(x + w - 5, y + h - 3) });
                        break;
                    case FluxIcon.Expand:
                        graphics.DrawLines(pen, new[] { new Point(x + 5, y + 3), new Point(x + w - 4, cy), new Point(x + 5, y + h - 3) });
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
        private bool hover, pressed;
        private readonly MotionChannels motion;
        // Slow caption marquee: while hovered or focused, a caption wider than
        // its box scrolls in a continuous loop instead of staying ellipsized.
        // Its own light clock only exists while it is actually rolling.
        private Timer marqueeClock;
        private int marqueeOrigin = -1;
        private bool marqueeActive;
        private const double MarqueePixelsPerSecond = 30.0;
        private FluxButtonKind kind = FluxButtonKind.Secondary;
        public FluxButtonKind Kind { get { return kind; } set { if (kind == value) return; kind = value; Invalidate(); } }
        private FluxIcon icon = FluxIcon.None;
        public FluxIcon Icon { get { return icon; } set { if (icon == value) return; icon = value; Invalidate(); } }
        private bool iconOnly;
        public bool IconOnly { get { return iconOnly; } set { if (iconOnly == value) return; iconOnly = value; Invalidate(); } }
        private bool selected;
        public bool Selected { get { return selected; } set { if (selected == value) return; selected = value; Invalidate(); } }
        private Color? hoverFore;
        public Color? HoverForeColor { get { return hoverFore; } set { if (hoverFore == value) return; hoverFore = value; Invalidate(); } }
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
        protected override void OnEnabledChanged(EventArgs e) { Invalidate(); base.OnEnabledChanged(e); }

        protected override void Dispose(bool disposing)
        {
            if (disposing && marqueeClock != null) marqueeClock.Dispose();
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
            bool rolling = full > box.Width && (hover || Focused) && Enabled && Motion.InteractionEnabled;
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
                back = Ui.Gold; fore = Ui.Ink; border = Ui.Gold;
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
                // gold when active); untouched ghosts stay subdued.
                back = BackColor;
                fore = ForeColor == Ui.Spectral ? Ui.Muted : ForeColor;
                border = back;
            }
            else if (Kind == FluxButtonKind.Nav)
            {
                back = Selected ? Ui.CarbonRaised : BackColor;
                fore = Selected ? Ui.Gold : Ui.Muted;
                border = back;
            }
            else if (Kind == FluxButtonKind.Outline)
            {
                back = Ui.On(Ui.Carbon, Ui.Gold, .07); fore = Ui.Gold; border = Ui.Blend(Ui.GoldDim, Ui.Gold, .45);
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
            else
                using (var brush = new SolidBrush(baseSurface))
                    g.FillRectangle(brush, ClientRectangle);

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
                if (hover && Enabled)
                    using (var path = Ui.Rounded(bounds, Ui.Radius))
                        Ui.FillPath(g, path, back);
            }
            else
            {
                using (var path = Ui.Rounded(bounds, Ui.Radius))
                {
                    if (Kind == FluxButtonKind.Primary && Enabled && !SystemInformation.HighContrast)
                    {
                        // Surgical gold: a specular metallic ramp keyed off the
                        // interpolated interaction color so press/hover still read.
                        using (var brush = Materials.GoldSpecular(ClientRectangle, true))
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
                    if (Enabled && !pressed && Height > 8)
                        using (var pen = new Pen(Ui.Blend(back, Color.White,
                            Kind == FluxButtonKind.Primary ? .12 : .055), 1))
                            g.DrawLine(pen, Ui.Radius + 2, 1, Math.Max(Ui.Radius + 2, Width - Ui.Radius - 3), 1);
                }
            }

            int x = Ui.S(Kind == FluxButtonKind.Nav ? 16 : 11);
            if (Icon != FluxIcon.None)
            {
                var iconRect = IconOnly ? new Rectangle((Width - iconSize) / 2, (Height - iconSize) / 2, iconSize, iconSize)
                    : new Rectangle(x - 1, (Height - iconSize) / 2, iconSize, iconSize);
                if (!IconOnly && Kind != FluxButtonKind.Nav && TextAlignCenteredWithIcon)
                {
                    // Icon + caption are centered as one group, matching the
                    // reference action buttons.
                    int textWidth = TextRenderer.MeasureText(Text ?? "", Font).Width;
                    int group = iconSize + Ui.S(6) + textWidth;
                    int start = Math.Max(Ui.S(8), (Width - group) / 2);
                    iconRect.X = start;
                    x = start;
                }
                FluxIcons.Draw(g, Icon, iconRect, fore, Math.Max(1.6f, 1.6f * Ui.Scale));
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
                int textRight = Width - 5;
                if (Icon != FluxIcon.None && TextAlignCenteredWithIcon && Kind != FluxButtonKind.Nav)
                {
                    flags = (flags & ~TextFormatFlags.HorizontalCenter) | TextFormatFlags.Left;
                }
                DrawMarqueeText(g, Text, Font, new Rectangle(textLeft, 0,
                    Math.Max(1, textRight - textLeft), Height), fore, flags);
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
            Size = new Size(36, 20);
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
            using (var brush = new SolidBrush(BackColor))
                g.FillRectangle(brush, ClientRectangle);
            var track = new Rectangle(1, 2, Width - 2, Height - 4);
            double posT = position.Value;
            double hoverT = hoverGlow.Value;
            Color fill;
            if (!Enabled) fill = Ui.Carbon;
            else
            {
                Color off = Ui.Blend(Ui.StructureSoft, Ui.Structure, hoverT);
                Color on = Ui.On(BackColor, Ui.Cyan, .38 + .12 * hoverT);
                fill = Ui.Blend(off, on, posT);
            }
            Color edgeOff = Ui.Structure, edgeOn = Ui.Cyan;
            Color edge = !Enabled ? Ui.StructureSoft : Ui.Blend(edgeOff, edgeOn, posT);
            using (var path = Ui.Rounded(track, track.Height / 2))
            {
                Ui.FillPath(g, path, fill);
                Ui.StrokePath(g, path, edge, 1);
            }
            int knob = track.Height - 5;
            int xOff = track.Left + 3, xOn = track.Right - knob - 3;
            int x = xOff + (int)Math.Round((xOn - xOff) * posT);
            Color knobColor = !Enabled ? Ui.Faint : Ui.Blend(Ui.Spectral, Ui.Cyan, .24 * posT);
            using (var brush = new SolidBrush(knobColor))
                g.FillEllipse(brush, x, track.Top + 2, knob + 1, knob + 1);
            if (Focused) Prism.FocusRing(g, new Rectangle(0, 0, Width - 1, Height - 1));
        }
    }

    internal sealed class FluxSlider : Control
    {
        private double minimum, maximum = 100, value;
        private bool dragging;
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
                double coerced = Math.Max(minimum, Math.Min(maximum, value));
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
            Step = 1;
            Accent = Ui.Gold;
            Cursor = Cursors.Hand;
            hoverGlow = new MotionChannel(this);
        }

        protected override AccessibleObject CreateAccessibilityInstance()
        {
            return new SliderAccessibleObject(this);
        }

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
                if (e.Clicks >= 2)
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

        protected override void OnKeyDown(KeyEventArgs e)
        {
            double step = e.Shift ? Step / 10.0 : Step;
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
            double glowT = Math.Max(hoverGlow.Value, dragging ? 1 : 0);
            int hx = left + (int)Math.Round(span * valueFraction);
            int radius = (int)Math.Round(Ui.S(8) + glowT * Ui.S(1.5f));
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

    internal class FluxTextBox : TextBox
    {
        private const int EM_SETCUEBANNER = 0x1501;
        private string cueBanner = "";

        [System.Runtime.InteropServices.DllImport("user32.dll", CharSet = System.Runtime.InteropServices.CharSet.Unicode)]
        private static extern IntPtr SendMessage(IntPtr hWnd, int message, IntPtr wParam, string lParam);

        public string CueBanner
        {
            get { return cueBanner; }
            set
            {
                cueBanner = value ?? "";
                if (IsHandleCreated) ApplyCueBanner();
            }
        }

        protected override void OnHandleCreated(EventArgs e)
        {
            base.OnHandleCreated(e);
            ApplyCueBanner();
        }

        private void ApplyCueBanner()
        {
            if (!string.IsNullOrEmpty(cueBanner))
                SendMessage(Handle, EM_SETCUEBANNER, new IntPtr(1), cueBanner);
        }
    }

    internal sealed class FluxComboBox : ComboBox
    {
        public FluxComboBox()
        {
            DropDownStyle = ComboBoxStyle.DropDownList;
            DrawMode = DrawMode.OwnerDrawFixed;
            FlatStyle = FlatStyle.Flat;
            BackColor = Ui.Carbon;
            ForeColor = Ui.Spectral;
            Font = Ui.Body;
            ItemHeight = 24;
        }

        protected override void OnDrawItem(DrawItemEventArgs e)
        {
            if (e.Index < 0) return;
            bool selected = (e.State & DrawItemState.Selected) == DrawItemState.Selected;
            Color back = selected ? Ui.CarbonRaised : Ui.Carbon;
            Color fore = Enabled ? (selected ? Ui.Gold : Ui.Spectral) : Ui.Faint;
            using (var brush = new SolidBrush(back)) e.Graphics.FillRectangle(brush, e.Bounds);
            TextRenderer.DrawText(e.Graphics, GetItemText(Items[e.Index]), Font, e.Bounds,
                fore, TextFormatFlags.Left | TextFormatFlags.VerticalCenter | TextFormatFlags.NoPrefix);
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

    // Fully owner-drawn dropdown: the native ComboBox arrow button and disabled
    // closed state cannot be themed reliably in WinForms, so selection uses a
    // borderless topmost popup with identical dark rendering.  Optional
    // grouping renders a FluxSegmented tab strip that filters the list —
    // camera endpoints use it to split MSMF from DSHOW backends — and an
    // optional first-run tip floats beside the popup as a FluxTipBubble.
    internal sealed class FluxDropdown : UserControl
    {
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

        // Maximum visible popup rows (items plus footer actions) before the
        // list scrolls.  Nine preserves the historical picker geometry; the
        // voice-model library uses five.
        public int MaxPopupRows { get; set; }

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
            set { selected = value; Invalidate(); }
        }

        public int SelectedIndex
        {
            get { return selected == null ? -1 : Items.IndexOf(selected); }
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

        private string DisplayText()
        {
            if (selected != null) return selected.ToString();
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
            Color fill = !Enabled ? BackColor : Ui.Blend(Ui.Carbon, Ui.CarbonRaised, hoverT);
            using (var path = Ui.Rounded(bounds, Ui.Radius))
            {
                Ui.FillPath(g, path, fill);
                Color edge = Focused ? Ui.CyanDim : hoverT > .01 && Enabled ?
                    Ui.Blend(Ui.Structure, Ui.Spectral, .18 * hoverT) : Ui.Structure;
                Ui.StrokePath(g, path, edge, 1);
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
        public void OpenPopupAt(Control anchor, bool openUpward)
        {
            if (!Enabled || anchor == null) return;
            var groups = GroupedItems();
            if (Items.Count == 0 && FooterActions.Count == 0 && groups.Count == 0) return;
            int rowHeight = Ui.S(27), frame = Ui.S(1);
            int width = Math.Max(Width, Ui.S(150)) + frame * 2;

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
            var list = new ListBox {
                DrawMode = DrawMode.OwnerDrawFixed, ItemHeight = rowHeight, IntegralHeight = false,
                BackColor = Ui.Carbon, ForeColor = Ui.Spectral, Font = Ui.Body,
                BorderStyle = BorderStyle.None, AccessibleName = AccessibleName
            };
            int footerStart = -1;
            Action<int> refill = gi => {
                list.Items.Clear();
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
                using (var brush = new SolidBrush(hot && !(row is PlaceholderRow) ? Ui.CarbonRaised : Ui.Carbon))
                    args.Graphics.FillRectangle(brush, args.Bounds);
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
                        !action.Enabled ? Ui.Faint : hot ? Ui.Gold : Ui.Muted, flags);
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
                    using (var brush = new SolidBrush(Ui.Gold))
                        args.Graphics.FillRectangle(brush, args.Bounds.Left, args.Bounds.Top + Ui.S(4), Math.Max(1, Ui.S(2)), args.Bounds.Height - Ui.S(8));
                bool accessory = RowHasAccessory(row);
                Rectangle accessoryRect = Rectangle.Empty;
                if (accessory) accessoryRect = ItemAccessoryBounds(args.Bounds);
                // Trailing reservation: the historical 14 covers the check at
                // the row edge; accessory rows also reserve the gear strip
                // plus the check zone relocated to the strip's left.
                bounds.Width -= Ui.S(14) + (accessory ? accessoryRect.Width + Ui.S(8) : 0);
                TextRenderer.DrawText(args.Graphics, ItemText == null ? row.ToString() : ItemText(row), Ui.Body,
                    bounds, !selectable ? Ui.Faint : hot ? Ui.Gold : Ui.Spectral, flags);
                if (accessory)
                {
                    int gearSize = Math.Min(Ui.S(18), args.Bounds.Height - Ui.S(6));
                    var gearRect = new Rectangle(accessoryRect.Left + (accessoryRect.Width - gearSize) / 2,
                        accessoryRect.Top + (accessoryRect.Height - gearSize) / 2, gearSize, gearSize);
                    FluxIcons.Draw(args.Graphics, FluxIcon.Settings, gearRect,
                        !selectable ? Ui.Faint : hot ? Ui.Gold : Ui.Muted, Math.Max(1.2f, Ui.S(1.2f)));
                }
                int checkRight = accessory ? accessoryRect.Left - Ui.S(4) : args.Bounds.Right;
                if (object.Equals(row, selected))
                    FluxIcons.Draw(args.Graphics, FluxIcon.Check,
                        new Rectangle(checkRight - Ui.S(18), args.Bounds.Top + (args.Bounds.Height - Ui.S(10)) / 2,
                            Ui.S(10), Ui.S(10)), Ui.Gold, 1.6f);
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
                selected = row;
                Invalidate();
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
                var bubble = FluxTipBubble.ShowBeside(form, PopupTipText);
                form.FormClosed += (s, a) => { if (!bubble.IsDisposed) bubble.Close(); };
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
        }
    }

    // Floating closeable tip card that appears beside the element it describes
    // — never inside it.  Implemented as a borderless owned window that cannot
    // take activation, so hovering or dismissing it does not collapse the
    // picker it annotates; the owning popup's lifetime governs it.
    internal sealed class FluxTipBubble : Form
    {
        private enum PointerSide { Left, Right, Top, Bottom }

        private readonly string text;
        private PointerSide pointer = PointerSide.Left;
        private readonly int tail;
        private Rectangle closeLink;
        private bool closeHot;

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
            // Text column: icon column S(28) + text + close column S(27)
            // inset plus its S(8) gap = S(63) of chrome around the text.
            int cardWidth = textWidth + Ui.S(63);
            int textHeight = TextRenderer.MeasureText(text, Ui.Small,
                new Size(textWidth, 800), TextFormatFlags.WordBreak | TextFormatFlags.NoPrefix).Height;
            int cardHeight = Math.Max(Ui.S(38), textHeight + Ui.S(15));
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
            if (closeHot) { closeHot = false; Invalidate(); }
            base.OnMouseLeave(e);
        }

        public event Action Dismissed;

        protected override void OnMouseClick(MouseEventArgs e)
        {
            if (closeLink.Contains(e.Location))
            {
                Close();
                var dismissed = Dismissed;
                if (dismissed != null) dismissed();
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
            closeLink = new Rectangle(card.Right - Ui.S(27), card.Y + Ui.S(7), Ui.S(18), Ui.S(18));
            TextRenderer.DrawText(g, text, Ui.Small,
                new Rectangle(card.X + Ui.S(28), card.Y + Ui.S(8),
                    Math.Max(Ui.S(20), closeLink.Left - Ui.S(8) - card.X - Ui.S(28)),
                    card.Height - Ui.S(15)),
                Ui.Spectral, TextFormatFlags.WordBreak | TextFormatFlags.NoPrefix);
            if (closeHot)
                using (var path = Ui.Rounded(closeLink, Ui.S(5)))
                {
                    Ui.FillPath(g, path, Ui.Blend(Ui.CarbonRaised, Ui.Spectral, .09));
                    Ui.StrokePath(g, path, Ui.Blend(Ui.Structure, Ui.Spectral, .22), 1f);
                }
            FluxIcons.Draw(g, FluxIcon.Close,
                Rectangle.Inflate(closeLink, -Ui.S(3), -Ui.S(3)),
                closeHot ? Ui.Spectral : Ui.Muted, 1.4f);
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
        private readonly Label caption = new Label();
        private readonly TextBox editor = new TextBox();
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
        private double minimum, maximum;
        private double current;
        private bool editing;
        private bool invalidEntry;
        private bool favoriteVisible;
        private bool spectrixLinked;
        private readonly int editorWidth;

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
            double neutralValue, int valuePrecision, string description)
        {
            ParameterKey = key;
            minimum = min; maximum = max; neutral = neutralValue; precision = valuePrecision; current = value;
            SetStyle(ControlStyles.OptimizedDoubleBuffer | ControlStyles.AllPaintingInWmPaint |
                ControlStyles.UserPaint | ControlStyles.ResizeRedraw, true);
            Height = Ui.S(min < 0 && max > 0 ? 60 : 50);
            Width = Ui.S(320);
            BackColor = Ui.Obsidian;
            // The numeric editor is sized to the widest endpoint the range can
            // actually display, plus caret padding — never a fixed wide box.
            int widest = Math.Max(
                TextRenderer.MeasureText(Ui.FormatNumber(min, valuePrecision), Ui.Value).Width,
                TextRenderer.MeasureText(Ui.FormatNumber(max, valuePrecision), Ui.Value).Width);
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
            tips.SetToolTip(editor, description + "  Type a value, then press Enter.  Values are clamped to the supported range.  Arrow keys adjust; Shift uses fine increments.");
            tips.SetToolTip(reset, "Reset " + label + " to " + Ui.FormatNumber(neutral, precision) + ".");
            tips.SetToolTip(favorite, "Add or remove " + label + " in Favorites.");
            tips.SetToolTip(caption, description);

            slider.ValueChanged += (s, e) => Apply(slider.Value, false);
            slider.AdjustmentStarted += (s, e) => {
                var portal = FindForm() as Portal;
                if (portal != null) portal.ShowSliderResetTip(slider);
                var started = AdjustmentStarted;
                if (started != null) started(this, e);
            };
            slider.AdjustmentEnded += (s, e) => { var ended = AdjustmentEnded; if (ended != null) ended(this, e); };
            slider.ResetRequested += (s, e) => Apply(neutral, true);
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
            Apply(parsed, true);
        }

        private void Apply(double value, bool commit)
        {
            if (syncing) return;
            invalidEntry = false;
            value = Math.Max(minimum, Math.Min(maximum, value));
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
            syncing = true;
            try
            {
                current = value;
                slider.Value = value;
                editor.Text = Ui.FormatNumber(value, precision);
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
            caption.ForeColor = differs ? Ui.Gold : Ui.Spectral;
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
        private bool hover;
        private string baseTitle;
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

        public int ModifiedCount
        {
            set
            {
                count.Visible = value > 0;
                count.Text = value.ToString(CultureInfo.InvariantCulture);
            }
        }

        public FluxSection(string name)
        {
            SetStyle(ControlStyles.OptimizedDoubleBuffer | ControlStyles.AllPaintingInWmPaint |
                ControlStyles.UserPaint | ControlStyles.ResizeRedraw, true);
            BackColor = Ui.Obsidian;
            Width = 320;
            header.Height = 36;
            header.Dock = DockStyle.Top;
            header.Cursor = Cursors.Hand;
            header.BackColor = BackColor;
            title.AutoSize = false;
            title.Dock = DockStyle.Fill;
            title.Font = Ui.Section;
            title.ForeColor = Ui.Gold;
            title.TextAlign = ContentAlignment.MiddleLeft;
            title.Padding = new Padding(4, 0, 0, 0);
            title.BackColor = BackColor;
            title.UseMnemonic = false;
            count.AutoSize = false;
            count.Dock = DockStyle.Right;
            count.Width = 34;
            count.Font = Ui.MonoSmall;
            count.ForeColor = Ui.Cyan;
            count.TextAlign = ContentAlignment.MiddleRight;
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
            header.KeyDown += (s, e) => {
                if (e.KeyCode == Keys.Space || e.KeyCode == Keys.Enter)
                {
                    Expanded = !Expanded;
                    e.SuppressKeyPress = true;
                }
            };
            header.GotFocus += (s, e) => { header.Invalidate(); var entered = HeaderFocusEntered; if (entered != null) entered(this, EventArgs.Empty); };
            header.LostFocus += (s, e) => { header.Invalidate(); var left = HeaderFocusLeft; if (left != null) left(this, EventArgs.Empty); };
            header.MouseEnter += (s, e) => { hover = true; header.Invalidate(); var entered = HeaderHoverEntered; if (entered != null) entered(this, EventArgs.Empty); };
            // Child labels are part of the same semantic header hit target.
            title.MouseEnter += (s, e) => { hover = true; header.Invalidate(); var entered = HeaderHoverEntered; if (entered != null) entered(this, EventArgs.Empty); };
            count.MouseEnter += (s, e) => { hover = true; header.Invalidate(); var entered = HeaderHoverEntered; if (entered != null) entered(this, EventArgs.Empty); };
            EventHandler childLeave = (s, e) => {
                if (header.ClientRectangle.Contains(header.PointToClient(MousePosition))) return;
                hover = false; header.Invalidate();
                var left = HeaderHoverLeft; if (left != null) left(this, EventArgs.Empty);
            };
            header.MouseLeave += childLeave;
            title.MouseLeave += childLeave;
            count.MouseLeave += childLeave;
            header.Paint += HeaderPaint;
            UpdateExpansion();
        }

        private void HeaderPaint(object sender, PaintEventArgs e)
        {
            using (var brush = new SolidBrush(hover ? Ui.Carbon : BackColor))
                e.Graphics.FillRectangle(brush, header.ClientRectangle);
            var rect = new Rectangle(header.Width - 22, 10, 15, 15);
            FluxIcons.Draw(e.Graphics, expanded ? FluxIcon.ChevronDown : FluxIcon.ChevronRight, rect,
                hover ? Ui.Spectral : Ui.Muted);
            using (var pen = new Pen(Ui.StructureSoft, 1))
                e.Graphics.DrawLine(pen, 0, header.Height - 1, header.Width, header.Height - 1);
            if (header.Focused) Prism.FocusRing(e.Graphics, new Rectangle(2, 2, header.Width - 5, header.Height - 5));
        }

        private void UpdateExpansion()
        {
            Body.Visible = expanded;
            Height = expanded ? header.Height + Math.Max(0, Body.Height) + 1 : header.Height;
            header.Invalidate();
            var changed = ExpansionChanged;
            if (changed != null) changed(this, EventArgs.Empty);
        }

        protected override void OnLayout(LayoutEventArgs e)
        {
            base.OnLayout(e);
            if (Body == null || header == null) return;
            Body.Width = Width;
            if (expanded) Height = header.Height + Body.Height + 1;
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
                if (Owner != null) Owner.TrackMouse(e.Y);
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

        private void WheelScroll(int delta)
        {
            int lines = SystemInformation.MouseWheelScrollLines;
            double pixels;
            if (lines < 0) pixels = -delta / 120.0 * Height * .85;
            else pixels = -delta / 120.0 * Math.Max(1, lines) * 15.0;
            pixels += wheelCarry;
            int whole = (int)Math.Round(pixels);
            wheelCarry = pixels - whole;
            if (whole != 0) ScrollBy(whole);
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
            int max = Math.Max(0, Content.Height - Height + 8);
            int next = Math.Max(0, Math.Min(max, position));
            scrollPosition = next;
            if (Content.Top != -scrollPosition) Content.Top = -scrollPosition;
            track.Invalidate();
        }

        public void ResetScroll()
        {
            scrollPosition = 0;
            Content.Top = 0;
            track.Invalidate();
        }

        private void TrackMouse(int y)
        {
            int max = Math.Max(0, ContentExtent() - Height + 8);
            if (max <= 0) return;
            int thumb = ThumbHeight();
            double fraction = Math.Max(0, Math.Min(1, (y - thumb / 2.0) / Math.Max(1, Height - thumb)));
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
                scrollPosition = max;
                Content.Top = -scrollPosition;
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
            TextRenderer.DrawText(g, Title.ToUpperInvariant(), Ui.SmallStrong,
                new Rectangle(13, 8, Width - 20, 17), Ui.Muted, TextFormatFlags.NoPrefix | TextFormatFlags.EndEllipsis);
            TextRenderer.DrawText(g, Value, Ui.Heading,
                new Rectangle(13, 24, Width - 20, 31), Accent, TextFormatFlags.NoPrefix | TextFormatFlags.EndEllipsis);
            if (!string.IsNullOrEmpty(Detail))
                TextRenderer.DrawText(g, Detail, Ui.Small,
                    new Rectangle(13, 56, Width - 20, 17), Ui.Muted, TextFormatFlags.NoPrefix | TextFormatFlags.EndEllipsis);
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

        public bool Maximized
        {
            get { return maximized; }
            set { maximized = value; Invalidate(); }
        }

        public CaptionButtonStrip()
        {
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
            if (segment != hot) { hot = segment; Invalidate(); }
            base.OnMouseMove(e);
        }

        protected override void OnMouseLeave(EventArgs e)
        {
            hot = -1;
            pressedSegment = -1;
            Invalidate();
            base.OnMouseLeave(e);
        }

        protected override void OnMouseDown(MouseEventArgs e)
        {
            if (e.Button == MouseButtons.Left)
            {
                pressedSegment = SegmentAt(e.X);
                Invalidate();
            }
            base.OnMouseDown(e);
        }

        protected override void OnMouseUp(MouseEventArgs e)
        {
            int segment = pressedSegment;
            pressedSegment = -1;
            Invalidate();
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
                if (hot == i)
                {
                    Color wash = closing
                        ? pressedSegment == i ? Ui.Blend(Ui.Error, Ui.Ink, .3) : Ui.Blend(Ui.Error, Ui.Ink, .12)
                        : pressedSegment == i ? Ui.Blend(BackColor, Ui.Spectral, .2) : Ui.Blend(BackColor, Ui.Spectral, .1);
                    using (var brush = new SolidBrush(wash))
                        g.FillRectangle(brush, bounds);
                }
                var icon = i == 0 ? FluxIcon.Minimize : i == 1 ? (maximized ? FluxIcon.Restore : FluxIcon.Maximize) : FluxIcon.Close;
                Color glyph = !Enabled ? Ui.Faint : closing && hot == i ? Color.FromArgb(255, 235, 240) :
                    hot == i ? Ui.Spectral : Ui.Muted;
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
    internal sealed class FluxDialog : Form
    {
        public int Result { get; private set; }
        private int cancelIndex = -1, defaultIndex = -1;
        private Point dragOrigin;
        private bool dragging;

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
            Result = -1;
            FormBorderStyle = FormBorderStyle.None;
            StartPosition = FormStartPosition.CenterParent;
            ShowInTaskbar = false;
            BackColor = Ui.Obsidian;
            ForeColor = Ui.Spectral;
            Font = Ui.Body;
            BrandAssets.Apply(this);
            KeyPreview = true;
            Padding = new Padding(1);
            Width = 472;

            int contentWidth = Width - 2 - 52;
            int messageHeight = TextRenderer.MeasureText(message, Ui.BodyStrong,
                new Size(contentWidth, 2000), TextFormatFlags.WordBreak | TextFormatFlags.NoPrefix).Height;
            int detailHeight = string.IsNullOrEmpty(detail) ? 0 :
                TextRenderer.MeasureText(detail, Ui.Small, new Size(contentWidth, 2000),
                TextFormatFlags.WordBreak | TextFormatFlags.NoPrefix).Height + 6;
            Height = 1 + 44 + 14 + messageHeight + detailHeight + 20 + 36 + 16 + 1;

            var titleBand = new Panel { Left = 1, Top = 1, Width = Width - 2, Height = 44, BackColor = Ui.Void };
            titleBand.Paint += (s, e) => {
                using (var brush = new SolidBrush(Ui.Void))
                    e.Graphics.FillRectangle(brush, titleBand.ClientRectangle);
                using (var brush = new SolidBrush(Ui.StructureSoft))
                    e.Graphics.FillRectangle(brush, 0, titleBand.Height - 1, titleBand.Width, 1);
                e.Graphics.SmoothingMode = SmoothingMode.AntiAlias;
                using (var path = Ui.CutPanel(new Rectangle(12, 12, 19, 19), 5)) {
                    Ui.FillPath(e.Graphics, path, Ui.Carbon);
                    Ui.StrokePath(e.Graphics, path, Ui.Gold, 1.1f);
                }
                FluxIcons.Draw(e.Graphics, icon == FluxIcon.None ? FluxIcon.Info : icon,
                    new Rectangle(16, 16, 11, 11), icon == FluxIcon.Warning || icon == FluxIcon.Error ? Ui.Gold : Ui.Cyan, 1.4f);
            };
            var titleLabel = new Label { Text = title, Font = Ui.DialogTitle, ForeColor = Ui.Gold,
                Left = 42, Top = 0, Width = Width - 130, Height = 44, TextAlign = ContentAlignment.MiddleLeft,
                UseMnemonic = false, BackColor = Ui.Void, AutoEllipsis = true };
            var close = new FluxButton { Icon = FluxIcon.Close, IconOnly = true, Kind = FluxButtonKind.Ghost,
                Width = 30, Height = 26, Left = Width - 40, Top = 9, BackColor = Ui.Void, AccessibleName = "Dismiss dialog" };
            close.Click += (s, e) => { Result = cancelIndex; Close(); };
            titleBand.Controls.Add(titleLabel);
            titleBand.Controls.Add(close);

            int textTop = 1 + 44 + 12;
            var messageLabel = new Label { Text = message, Font = Ui.BodyStrong, ForeColor = Ui.Spectral,
                Left = 27, Top = textTop, Width = contentWidth, Height = messageHeight + 2,
                UseMnemonic = false, BackColor = Ui.Obsidian };
            Controls.Add(messageLabel);
            int bodyBottom = textTop + messageHeight + 2;
            if (!string.IsNullOrEmpty(detail))
            {
                var detailLabel = new Label { Text = detail, Font = Ui.Small, ForeColor = Ui.Muted,
                    Left = 27, Top = bodyBottom + 5, Width = contentWidth, Height = detailHeight,
                    UseMnemonic = false, BackColor = Ui.Obsidian };
                Controls.Add(detailLabel);
                bodyBottom += detailHeight + 5;
            }

            var bar = new FlowLayoutPanel { FlowDirection = FlowDirection.RightToLeft, WrapContents = false,
                Left = 1, Top = Height - 36 - 16 - 1, Width = Width - 2, Height = 36 + 16,
                BackColor = Ui.Obsidian, Padding = new Padding(0, 8, 18, 0) };
            // RightToLeft placement: the first action added lands at the right
            // edge, so iterate in reverse to keep primary emphasis rightmost.
            for (int i = actions.Length - 1; i >= 0; i--)
            {
                var spec = actions[i];
                int index = i;
                var button = new FluxButton { Text = spec.Text, Kind = spec.Kind, Icon = spec.Icon,
                    Height = 32, Margin = new Padding(8, 4, 0, 0),
                    Width = Math.Max(96, TextRenderer.MeasureText(spec.Text, Ui.Button).Width + (spec.Icon == FluxIcon.None ? 30 : 52)) };
                button.Click += (s, e) => { Result = index; Close(); };
                bar.Controls.Add(button);
                if (spec.Cancel) cancelIndex = index;
                if (spec.Default) defaultIndex = index;
            }
            if (defaultIndex < 0) defaultIndex = 0;
            Controls.Add(bar);
            Controls.Add(titleBand);
            titleBand.BringToFront();

            Point dragStart = Point.Empty;
            MouseEventHandler dragDown = (s, e) => {
                if (e.Button != MouseButtons.Left) return;
                dragging = true;
                dragOrigin = MousePosition;
                dragStart = Location;
            };
            MouseEventHandler dragMove = (s, e) => {
                if (!dragging) return;
                var pos = MousePosition;
                Location = new Point(dragStart.X + pos.X - dragOrigin.X, dragStart.Y + pos.Y - dragOrigin.Y);
            };
            MouseEventHandler dragUp = (s, e) => dragging = false;
            foreach (var surface in new Control[] { titleBand, titleLabel })
            {
                surface.MouseDown += dragDown;
                surface.MouseMove += dragMove;
                surface.MouseUp += dragUp;
            }
            Paint += (s, e) => {
                using (var pen = new Pen(Ui.Structure, 1))
                    e.Graphics.DrawRectangle(pen, 0, 0, Width - 1, Height - 1);
                using (var pen = new Pen(Ui.GoldDim, 1))
                    e.Graphics.DrawLine(pen, 1, 1, 46, 1);
            };
        }

        protected override void OnKeyDown(KeyEventArgs e)
        {
            if (e.KeyCode == Keys.Escape)
            {
                Result = cancelIndex;
                Close();
                e.Handled = true;
                return;
            }
            if (e.KeyCode == Keys.Enter && defaultIndex >= 0 && !(ActiveControl is FluxButton))
            {
                Result = defaultIndex;
                Close();
                e.Handled = true;
                return;
            }
            base.OnKeyDown(e);
        }
    }

    // Framed read-only text window shared by the document viewer, session
    // diagnostics and the effective-config inspector.  The content reads from
    // a padded dark surface with a mono readout and a themed action row —
    // the same clean window language as FLUXFORM Clean Output: brand icon,
    // immersive dark caption, no stock-white chrome.
    internal sealed class FluxTextWindow : Form
    {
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
            Content = new TextBox { Text = text, ReadOnly = true, Multiline = true,
                ScrollBars = ScrollBars.Vertical, Dock = DockStyle.Fill,
                BackColor = Ui.Obsidian, ForeColor = Ui.Spectral,
                BorderStyle = BorderStyle.None, Font = Ui.Mono,
                AccessibleName = title };
            pad.Controls.Add(Content);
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
