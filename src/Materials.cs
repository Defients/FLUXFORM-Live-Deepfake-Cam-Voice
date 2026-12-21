using System;
using System.Collections.Generic;
using System.Drawing;
using System.Drawing.Drawing2D;
using System.Drawing.Imaging;

namespace Fluxform
{
    // CORRUPTURE — Living Obsidian material system.
    //
    // Materials are procedural, seeded and cached inside the process: no
    // external texture assets, no licensing surface, no per-frame generation.
    // Every paint entry point honors the LUXTRIX rendering rules — callers
    // always receive deterministic, fully opaque composition because the base
    // fill happens before any overlay modulation inside the same paint pass.
    //
    // Cost discipline: grain is a tiny tileable noise bitmap drawn through a
    // cached TextureBrush (one GDI brush fill per panel).  Fractures are a
    // handful of seeded 1 px vector strokes.  Neither is ever generated per
    // camera frame; tiles are built once per process and shared.
    internal enum MaterialKind
    {
        Obsidian,       // foundational near-black mineral surface
        Alloy,          // blackened structural metal (nav, chrome, framing)
        ScarGlass,      // elevated smoked violet glass (inspectors, cards, dialogs)
        CarbonPanel,    // satin-ceramic elevated surface (recessed content areas)
        BrushedPanel       // anodized titanium — the Your look sheet only
    }

    internal static class Materials
    {
        private static readonly object Sync = new object();
        private static Bitmap grainTile, brushTile, ceramicTile, titaniumTile;
        private static TextureBrush grainBrushObsidian, grainBrushAlloy, grainBrushScar, grainBrushCarbon, ceramicBrush, grainBrushTitanium;
        private static readonly List<int> fractureOrder = new List<int>();
        private const int FractureCacheLimit = 48;

        // ---------------- deterministic noise ----------------

        private static int Hash(int seed, int x, int y)
        {
            unchecked
            {
                uint h = (uint)seed;
                h = h * 1664525u + (uint)x + 1013904223u;
                h = h * 1664525u + (uint)y + 1013904223u;
                h ^= h >> 13;
                h *= 1103515245u;
                h ^= h >> 16;
                return (int)(h & 0x7FFFFFFF);
            }
        }

        // Smooth value noise: bilinear interpolation of an 8 px lattice.
        private static double Noise(int seed, double x, double y)
        {
            int x0 = (int)Math.Floor(x / 8.0), y0 = (int)Math.Floor(y / 8.0);
            double fx = x / 8.0 - x0, fy = y / 8.0 - y0;
            fx = fx * fx * (3 - 2 * fx);
            fy = fy * fy * (3 - 2 * fy);
            double a = Hash(seed, x0, y0) % 256 / 255.0;
            double b = Hash(seed, x0 + 1, y0) % 256 / 255.0;
            double c = Hash(seed, x0, y0 + 1) % 256 / 255.0;
            double d = Hash(seed, x0 + 1, y0 + 1) % 256 / 255.0;
            return a + (b - a) * fx + (c - a) * fy + (a - b - c + d) * fx * fy;
        }

        // Tileable grain: the lattice wraps at the tile edge so TextureBrush
        // tiling never shows a seam.
        private static Bitmap BuildGrainTile()
        {
            const int size = 128;
            var bitmap = new Bitmap(size, size, PixelFormat.Format24bppRgb);
            var area = new Rectangle(0, 0, size, size);
            var data = bitmap.LockBits(area, ImageLockMode.WriteOnly, PixelFormat.Format24bppRgb);
            try
            {
                int stride = data.Stride;
                var row = new byte[stride];
                for (int y = 0; y < size; y++)
                {
                    for (int x = 0; x < size; x++)
                    {
                        // Wrap-around sampling keeps opposite edges continuous.
                        double xw = x % size, yw = y % size;
                        double n1 = Noise(77, xw, yw);
                        double n2 = Noise(191, xw * 2.13 % size, yw * 2.13 % size);
                        double blend = n1 * .65 + n2 * .35;
                        // Wide enough to read as mineral grain in a still screenshot,
                        // still a modulation of the base rather than a texture asset.
                        int v = 128 + (int)Math.Round((blend - .5) * 36.0);
                        v = Math.Max(0, Math.Min(255, v));
                        row[x * 3] = (byte)v;
                        row[x * 3 + 1] = (byte)v;
                        row[x * 3 + 2] = (byte)v;
                    }
                    System.Runtime.InteropServices.Marshal.Copy(row, 0, data.Scan0 + y * stride, stride);
                }
            }
            finally { bitmap.UnlockBits(data); }
            return bitmap;
        }

        private static Bitmap BuildBrushTile()
        {
            const int size = 96;
            var bitmap = new Bitmap(size, size, PixelFormat.Format24bppRgb);
            var area = new Rectangle(0, 0, size, size);
            var data = bitmap.LockBits(area, ImageLockMode.WriteOnly, PixelFormat.Format24bppRgb);
            try
            {
                int stride = data.Stride;
                var row = new byte[stride];
                for (int y = 0; y < size; y++)
                {
                    for (int x = 0; x < size; x++)
                    {
                        // Liquid-obsidian micrograin: deliberately almost flat.
                        // Visible patterning is painted per panel below as broad
                        // aurora sheen; this tile only prevents banding in the
                        // underlying dark finish and never reads as scales/skin.
                        double low = Noise(311, (x * .71) % size, (y * .71) % size) - .5;
                        double fine = (Noise(419, x * 1.7 % size, y * 1.7 % size) - .5) * .42;
                        double tone = low * .30 + fine;
                        int v = 128 + (int)Math.Round(tone * 10.0);
                        v = Math.Max(0, Math.Min(255, v));
                        row[x * 3] = (byte)v;
                        row[x * 3 + 1] = (byte)v;
                        row[x * 3 + 2] = (byte)v;
                    }
                    System.Runtime.InteropServices.Marshal.Copy(row, 0, data.Scan0 + y * stride, stride);
                }
            }
            finally { bitmap.UnlockBits(data); }
            return bitmap;
        }

        // Satin-ceramic microfluting for basic elevated fills.  The structure
        // is unidirectional and irregular — machined ceramic rather than woven
        // fabric, skin, or the retired horizontal brushed metal.  Integer
        // frequency keeps the tile edgeless; amplitude stays restrained so the
        // texture supports text instead of competing with it.
        private static Bitmap BuildCeramicTile()
        {
            const int size = 96;
            var bitmap = new Bitmap(size, size, PixelFormat.Format24bppRgb);
            var area = new Rectangle(0, 0, size, size);
            var data = bitmap.LockBits(area, ImageLockMode.WriteOnly, PixelFormat.Format24bppRgb);
            try
            {
                int stride = data.Stride;
                var row = new byte[stride];
                for (int y = 0; y < size; y++)
                {
                    for (int x = 0; x < size; x++)
                    {
                        double u = x / (double)size;
                        double low = Noise(523, (x * .53) % size, (y * .53) % size) - .5;
                        double fine = Noise(641, (x * 1.31) % size, (y * 1.31) % size) - .5;
                        double warp = low * .16 + fine * .035;
                        double vpos = y / (double)size;
                        double wave = Math.Sin(Math.PI * 2 * (6 * u + vpos + warp));
                        double detail = Math.Sin(Math.PI * 2 * (17 * u - 2 * vpos + .39 + warp * .5));
                        // Widely spaced satin flutes with a faint secondary
                        // machining line.  Multiple integer frequencies avoid
                        // the uniform corduroy rhythm of a single stripe while
                        // remaining perfectly tileable.
                        double crest = Math.Pow(1.0 - Math.Abs(wave), 2.8) * .78 +
                            Math.Pow(1.0 - Math.Abs(detail), 4.5) * .22 - .43;
                        double cloudy = low * .24 + fine * .12;
                        double tone = crest * .72 + cloudy;
                        int v = 128 + (int)Math.Round(tone * 18.0);
                        v = Math.Max(0, Math.Min(255, v));
                        row[x * 3] = (byte)v;
                        row[x * 3 + 1] = (byte)v;
                        row[x * 3 + 2] = (byte)v;
                    }
                    System.Runtime.InteropServices.Marshal.Copy(row, 0, data.Scan0 + y * stride, stride);
                }
            }
            finally { bitmap.UnlockBits(data); }
            return bitmap;
        }

        // Horizontal machining marks. Circular moving averages avoid seams
        // and give individual cuts different lengths without a repeating stripe.
        private static Bitmap BuildTitaniumTile()
        {
            const int width = 512, height = 256;
            var bitmap = new Bitmap(width, height, PixelFormat.Format24bppRgb);
            var data = bitmap.LockBits(new Rectangle(0, 0, width, height), ImageLockMode.WriteOnly, bitmap.PixelFormat);
            try
            {
                var random = new Random(733);
                var samples = new double[width];
                var row = new byte[data.Stride];
                for (int y = 0; y < height; y++)
                {
                    for (int x = 0; x < width; x++) samples[x] = random.NextDouble() - .5;
                    double fine = 0, broad = 0;
                    for (int x = -64; x < width; x++)
                    {
                        double point = samples[(x + width) % width];
                        fine += point - samples[(x + width - 9) % width];
                        broad += point - samples[(x + width - 64) % width];
                        if (x < 0) continue;
                        double cut = 3 * point + 2.4 * fine + 1.25 * broad;
                        int value = 128 + (int)Math.Round(cut * (cut < 0 ? 4 : 1));
                        row[x * 3] = row[x * 3 + 1] = row[x * 3 + 2] = (byte)Math.Max(0, Math.Min(255, value));
                    }
                    System.Runtime.InteropServices.Marshal.Copy(row, 0, data.Scan0 + y * data.Stride, data.Stride);
                }
            }
            finally { bitmap.UnlockBits(data); }
            return bitmap;
        }

        // Combined modulation tile: pixels brighter than mid-gray become white
        // specks at proportional alpha; darker pixels become black specks.
        // Painted over the opaque base in the same pass, the composition is
        // fully deterministic.
        private static Bitmap BuildModulationBitmap(Bitmap tile, double strength)
        {
            int w = tile.Width, h = tile.Height;
            var output = new Bitmap(w, h, PixelFormat.Format32bppArgb);
            var source = tile.LockBits(new Rectangle(0, 0, w, h), ImageLockMode.ReadOnly, PixelFormat.Format24bppRgb);
            var target = output.LockBits(new Rectangle(0, 0, w, h), ImageLockMode.WriteOnly, PixelFormat.Format32bppArgb);
            try
            {
                int strideS = source.Stride, strideT = target.Stride;
                var rowS = new byte[strideS];
                var rowT = new byte[strideT];
                for (int y = 0; y < h; y++)
                {
                    System.Runtime.InteropServices.Marshal.Copy(source.Scan0 + y * strideS, rowS, 0, strideS);
                    for (int x = 0; x < w; x++)
                    {
                        int v = rowS[x * 3];
                        int delta = v - 128;
                        int alpha = (int)Math.Round(Math.Abs(delta) * strength);
                        alpha = Math.Max(0, Math.Min(255, alpha));
                        bool lift = delta >= 0;
                        rowT[x * 4] = lift ? (byte)255 : (byte)0;
                        rowT[x * 4 + 1] = lift ? (byte)255 : (byte)0;
                        rowT[x * 4 + 2] = lift ? (byte)255 : (byte)0;
                        rowT[x * 4 + 3] = (byte)alpha;
                    }
                    System.Runtime.InteropServices.Marshal.Copy(rowT, 0, target.Scan0 + y * strideT, strideT);
                }
            }
            finally
            {
                tile.UnlockBits(source);
                output.UnlockBits(target);
            }
            return output;
        }

        private static void EnsureTiles()
        {
            lock (Sync)
            {
                if (grainTile == null) grainTile = BuildGrainTile();
                if (brushTile == null) brushTile = BuildBrushTile();
                if (ceramicTile == null) ceramicTile = BuildCeramicTile();
                if (titaniumTile == null) titaniumTile = BuildTitaniumTile();
                if (grainBrushObsidian == null)
                    grainBrushObsidian = new TextureBrush(BuildModulationBitmap(grainTile, .62), WrapMode.Tile);
                if (grainBrushAlloy == null)
                    grainBrushAlloy = new TextureBrush(BuildModulationBitmap(brushTile, .56), WrapMode.Tile);
                if (grainBrushScar == null)
                    grainBrushScar = new TextureBrush(BuildModulationBitmap(grainTile, .48), WrapMode.Tile);
                if (grainBrushCarbon == null)
                    grainBrushCarbon = new TextureBrush(BuildModulationBitmap(ceramicTile, .58), WrapMode.Tile);
                if (ceramicBrush == null)
                    ceramicBrush = new TextureBrush(BuildModulationBitmap(ceramicTile, .62), WrapMode.Tile);
                if (grainBrushTitanium == null)
                    grainBrushTitanium = new TextureBrush(BuildModulationBitmap(titaniumTile, .19), WrapMode.Tile);
            }
        }

        // ---------------- fracture geometry ----------------

        // Seeded sparse fracture sets.  Coordinates are normalized 0..1 so one
        // set scales to any panel size.  Each set is a handful of polylines;
        // generation is cheap and the results are cached per seed.
        private static readonly Dictionary<int, PointF[][]> normalizedCache = new Dictionary<int, PointF[][]>();

        private static PointF[][] CachedFractures(int seed, int lines)
        {
            int key = seed * 31 + lines;
            lock (Sync)
            {
                PointF[][] cached;
                if (normalizedCache.TryGetValue(key, out cached)) return cached;
            }
            var generated = GenerateFractures(seed, lines);
            lock (Sync)
            {
                if (!normalizedCache.ContainsKey(key))
                {
                    normalizedCache[key] = generated;
                    fractureOrder.Add(key);
                    if (fractureOrder.Count > FractureCacheLimit)
                    {
                        int oldest = fractureOrder[0];
                        fractureOrder.RemoveAt(0);
                        normalizedCache.Remove(oldest);
                    }
                }
                else generated = normalizedCache[key];
            }
            return generated;
        }

        private static PointF[][] GenerateFractures(int seed, int desiredLines)
        {
            var lines = new List<PointF[]>();
            var random = new Random(seed * 7919 + 13);
            int count = Math.Max(2, desiredLines);
            for (int line = 0; line < count; line++)
            {
                // Fractures enter from one edge and terminate inside the panel —
                // mineral fracture, not spider-web noise.
                int edge = random.Next(4);
                double sx = edge == 1 ? .985 : edge == 3 ? .015 : .1 + random.NextDouble() * .8;
                double sy = edge == 0 ? .015 : edge == 2 ? .985 : .1 + random.NextDouble() * .8;
                double angle = edge == 0 ? Math.PI / 2 : edge == 2 ? -Math.PI / 2 : edge == 1 ? Math.PI : 0;
                angle += (random.NextDouble() - .5) * 1.1;
                var points = new List<PointF> { new PointF((float)sx, (float)sy) };
                double x = sx, y = sy;
                int segments = 2 + random.Next(3);
                double stepBase = .06 + random.NextDouble() * .09;
                for (int segment = 0; segment < segments; segment++)
                {
                    angle += (random.NextDouble() - .5) * .9;
                    double length = stepBase * (.5 + random.NextDouble());
                    x += Math.Cos(angle) * length;
                    y += Math.Sin(angle) * length;
                    if (x < .01 || x > .99 || y < .01 || y > .99) break;
                    points.Add(new PointF((float)x, (float)y));
                }
                if (points.Count > 1) lines.Add(points.ToArray());
            }
            return lines.ToArray();
        }

        // ---------------- base tones ----------------

        public static Color BaseTone(MaterialKind kind)
        {
            switch (kind)
            {
                case MaterialKind.Obsidian: return Ui.Void;
                case MaterialKind.Alloy: return Ui.Obsidian;
                case MaterialKind.ScarGlass: return Ui.ScarGlass;
                // Smoked violet-carbon: brighter than the workspace surface so
                // the Your look sheet reads as its own material.  Flat child
                // fills (labels, plates) carry this same tone to stay seamless.
                case MaterialKind.BrushedPanel: return Ui.Blend(Ui.Obsidian, Ui.ScarGlass, .45);
                default: return Ui.Carbon;
            }
        }

        private static TextureBrush GrainFor(MaterialKind kind)
        {
            EnsureTiles();
            switch (kind)
            {
                case MaterialKind.Alloy: return grainBrushAlloy;
                case MaterialKind.ScarGlass: return grainBrushScar;
                case MaterialKind.CarbonPanel: return grainBrushCarbon;
                case MaterialKind.BrushedPanel: return grainBrushTitanium;
                default: return grainBrushObsidian;
            }
        }

        // ---------------- public painting API ----------------

        // Shared treatment for simple elevated fills that historically were
        // flat color.  Ui.FillPath calls this selectively for opaque dark
        // surfaces; accents, transparent overlays, tiny glyphs and bright
        // semantic fills remain flat.  One cached texture fill keeps the cost
        // bounded even when hover animation repaints a control.
        public static void PaintBasicFillTexture(Graphics graphics, GraphicsPath path, Color color)
        {
            if (graphics == null || path == null || color.A < 250 || Prism.HighContrast) return;
            int luminance = (color.R * 299 + color.G * 587 + color.B * 114) / 1000;
            if (luminance > 72) return;
            RectangleF raw = path.GetBounds();
            if (raw.Width < 42 || raw.Height < 20) return;
            EnsureTiles();
            if (ceramicBrush == null) return;
            var bounds = Rectangle.Ceiling(raw);
            bounds.Inflate(1, 1);
            var state = graphics.Save();
            graphics.SetClip(path);
            Color lift = Ui.Blend(color, Ui.Spectral, .16);
            using (var wash = new LinearGradientBrush(bounds,
                Color.FromArgb(11, lift), Color.FromArgb(12, Ui.Ink), 90f))
            {
                wash.InterpolationColors = new ColorBlend(3) {
                    Colors = new[] { Color.FromArgb(11, lift), Color.FromArgb(2, lift), Color.FromArgb(12, Ui.Ink) },
                    Positions = new[] { 0f, .46f, 1f } };
                graphics.FillRectangle(wash, bounds);
            }
            graphics.FillRectangle(ceramicBrush, bounds);
            graphics.Restore(state);
        }

        public static void PaintGlow(Graphics graphics, Rectangle bounds, Color color, int alpha, double centerX, double centerY, double radiusX, double radiusY)
        {
            if (graphics == null || bounds.Width < 8 || bounds.Height < 8 || alpha <= 0) return;
            double cx = bounds.Left + bounds.Width * centerX;
            double cy = bounds.Top + bounds.Height * centerY;
            double rx = Math.Max(8, bounds.Width * radiusX);
            double ry = Math.Max(8, bounds.Height * radiusY);
            var ellipse = new RectangleF((float)(cx - rx), (float)(cy - ry), (float)(rx * 2), (float)(ry * 2));
            using (var path = new GraphicsPath())
            {
                path.AddEllipse(ellipse);
                using (var brush = new PathGradientBrush(path))
                {
                    brush.CenterColor = Color.FromArgb(Math.Min(255, alpha), color);
                    brush.SurroundColors = new[] { Color.FromArgb(0, color) };
                    graphics.FillEllipse(brush, ellipse);
                }
            }
        }

        public static void PaintAmbient(Graphics graphics, Rectangle bounds, bool raised)
        {
            if (graphics == null || bounds.Width < 80 || bounds.Height < 44) return;
            int violet = raised ? 14 : 9;
            PaintGlow(graphics, bounds, Ui.Corruption, violet, .88, .02, .42, .48);
        }

        // Chamfer opposing corners, leaving flat edges for the text and controls.
        internal static GraphicsPath MachinedEdge(Rectangle r, int cut)
        {
            int c = Math.Max(0, Math.Min(cut, Math.Min(r.Width, r.Height) / 2));
            var path = new GraphicsPath();
            path.AddPolygon(new[] { new Point(r.Left, r.Top), new Point(r.Right - c, r.Top),
                new Point(r.Right, r.Top + c), new Point(r.Right, r.Bottom),
                new Point(r.Left + c, r.Bottom), new Point(r.Left, r.Bottom - c) });
            return path;
        }

        private static void PaintTitanium(Graphics g, Rectangle bounds)
        {
            using (var sheen = new LinearGradientBrush(bounds, Color.Black, Color.Black, 14f))
            {
                sheen.InterpolationColors = new ColorBlend(6) {
                    Positions = new[] { 0f, .18f, .42f, .68f, .82f, 1f },
                    Colors = new[] {
                        Color.FromArgb(12,10,19), Color.FromArgb(31,19,46), Color.FromArgb(11,10,18),
                        Color.FromArgb(8,9,16), Color.FromArgb(16,26,41), Color.FromArgb(10,9,18)
                    }
                };
                g.FillRectangle(sheen, bounds);
            }
            // Restrict the micrograin to the cool reflection on the right.
            g.FillRectangle(GrainFor(MaterialKind.BrushedPanel), bounds);
            using (var mask = new LinearGradientBrush(bounds, Color.Black, Color.Transparent, 14f))
            {
                mask.InterpolationColors = new ColorBlend(4) {
                    Positions = new[] { 0f, .32f, .66f, 1f },
                    Colors = new[] { Color.FromArgb(20,13,31), Color.FromArgb(15,11,24),
                        Color.FromArgb(210,8,9,16), Color.FromArgb(0,8,9,16) }
                };
                g.FillRectangle(mask, bounds);
            }
        }

        // Two-over-two carbon twill. The tile stays at native pixel size so
        // resizing a row never stretches the fibres or shifts their phase.
        private static TextureBrush satinWeave;
        private static TextureBrush SatinWeave()
        {
            if (satinWeave != null) return satinWeave;
            using (var tile = new Bitmap(12, 12, PixelFormat.Format32bppArgb))
            {
                for (int y = 0; y < 12; y++)
                    for (int x = 0; x < 12; x++)
                    {
                        bool warp = ((x / 3 + y / 3) % 4) < 2;
                        int fibre = (warp ? x : y) % 3;
                        int light = warp ? 15 : 7;
                        tile.SetPixel(x, y, fibre == 2 ? Color.FromArgb(35, 2, 1, 9) :
                            Color.FromArgb(fibre == 0 ? light : light / 3, 177, 180, 226));
                    }
                satinWeave = new TextureBrush(tile, WrapMode.Tile);
            }
            return satinWeave;
        }

        internal static void PaintSatinButton(Graphics g, Rectangle bounds, bool primary)
        {
            using (var face = new LinearGradientBrush(bounds, Color.Black, Color.Black, 90f))
            {
                face.InterpolationColors = new ColorBlend(4) {
                    Positions = new[] { 0f, .08f, .68f, 1f },
                    Colors = primary ? new[] {
                        Color.FromArgb(100,73,146), Color.FromArgb(70,47,116),
                        Color.FromArgb(43,29,75), Color.FromArgb(30,22,55)
                    } : new[] {
                        Color.FromArgb(43,40,58), Color.FromArgb(26,24,38),
                        Color.FromArgb(14,13,23), Color.FromArgb(9,9,16)
                    }
                };
                g.FillRectangle(face, bounds);
            }
            g.FillRectangle(SatinWeave(), bounds);
            // Keep a quiet field behind the captions, exposing the weave at the ends.
            Color veil = primary ? Color.FromArgb(57,36,96) : Color.FromArgb(17,16,27);
            using (var shade = new LinearGradientBrush(bounds, veil, veil, 0f))
            {
                shade.InterpolationColors = new ColorBlend(5) {
                    Positions = new[] { 0f, .23f, .47f, .78f, 1f },
                    Colors = new[] { Color.FromArgb(42, veil), Color.FromArgb(176, veil),
                        Color.FromArgb(171, veil), Color.FromArgb(30, veil), Color.FromArgb(12, 100, 140, 216) }
                };
                g.FillRectangle(shade, bounds);
            }
        }

        // Fills bounds with the material: opaque base, mineral/alloy grain,
        // then optional sparse fractures.  Edge treatment is deliberately NOT
        // included — edges belong to the owning panel's geometry (cut corners,
        // rounded silhouettes) and are stroked by the caller.
        public static void PaintSurface(Graphics graphics, Rectangle bounds, MaterialKind kind, int seed)
        {
            if (kind == MaterialKind.BrushedPanel && bounds.Width > 1 && bounds.Height > 1)
            {
                PaintTitanium(graphics, bounds);
                return;
            }
            using (var brush = new SolidBrush(BaseTone(kind)))
                graphics.FillRectangle(brush, bounds);
            var grain = GrainFor(kind);
            if (grain != null) graphics.FillRectangle(grain, bounds);
            if (kind == MaterialKind.Alloy && bounds.Width > 40 && bounds.Height > 24)
            {
                // Liquid black chrome: broad, panel-scale aurora ribbons and
                // soft corner luminescence.  Unlike a repeated weave, these are
                // seeded to the panel geometry and read as polished depth rather
                // than a printed texture.  Alphas stay low so text contrast is
                // unchanged.
                var random = new Random(seed * 97 + 311);
                using (var aurora = new LinearGradientBrush(bounds,
                    Color.FromArgb(5, Ui.Corruption), Color.FromArgb(7, Ui.Cyan), 32f))
                    graphics.FillRectangle(aurora, bounds);
                PaintGlow(graphics, bounds, Ui.Corruption, 9, .90, .02, .50, .58);
                PaintGlow(graphics, bounds, Ui.Cyan, 5, .06, .96, .42, .52);
                // BLACK AMETHYST restraint: broad aurora ribbons belong only
                // to thin chrome strips, where they read as edge illumination.
                // Large work surfaces stay clean so empty states, text and the
                // subject never compete with decorative diagonal material.
                if (bounds.Height <= Ui.S(120))
                {
                    int ribbons = bounds.Width > 500 ? 2 : 1;
                    for (int ribbon = 0; ribbon < ribbons; ribbon++)
                    {
                        double start = .02 + random.NextDouble() * .30;
                        double drift = .16 + random.NextDouble() * .22;
                        float x0 = bounds.Left + (float)(bounds.Width * start);
                        float x1 = bounds.Left + (float)(bounds.Width * (start + drift));
                        float x2 = bounds.Left + (float)(bounds.Width * (start + drift * 1.65));
                        float x3 = bounds.Left + (float)(bounds.Width * (start + drift * 2.35));
                        float y0 = bounds.Bottom + bounds.Height * .18f;
                        float y1 = bounds.Top + bounds.Height * (.48f + (float)random.NextDouble() * .18f);
                        float y2 = bounds.Bottom - bounds.Height * (.04f + (float)random.NextDouble() * .16f);
                        float y3 = bounds.Top - bounds.Height * .18f;
                        Color tone = ribbon == 1 ? Ui.Cyan : Ui.Corruption;
                        int alpha = ribbon == 1 ? 3 : 4;
                        float ribbonWidth = Math.Max(Ui.S(8), Math.Min(Ui.S(30),
                            bounds.Height * (ribbon == 1 ? .10f : .14f)));
                        using (var pen = new Pen(Color.FromArgb(alpha, tone), ribbonWidth))
                            graphics.DrawBezier(pen, x0, y0, x1, y1, x2, y2, x3, y3);
                        using (var glint = new Pen(Color.FromArgb(alpha + 3, tone), 1f))
                            graphics.DrawBezier(glint, x0, y0, x1, y1, x2, y2, x3, y3);
                    }
                    using (var pen = new Pen(Color.FromArgb(6, Ui.Gold), 1f))
                        graphics.DrawLine(pen, bounds.Left - bounds.Height / 3, bounds.Bottom,
                            bounds.Right + bounds.Height / 3, bounds.Top);
                }
            }
            // A short crown highlight makes adjacent panels separable in a
            // still frame.  One line, no extra bitmap, no timer.
            if (bounds.Width > 24)
                using (var pen = new Pen(Ui.Blend(BaseTone(kind), Ui.Spectral, kind == MaterialKind.ScarGlass ? .22 : .14), 1f))
                    graphics.DrawLine(pen, bounds.Left + 10, bounds.Top + 1, bounds.Right - 10, bounds.Top + 1);
        }

        // Sparse fracture overlay in a restrained tone.  Where illumination is
        // non-zero (0..1, driven by the motion system in Living mode) exactly
        // one fracture per panel carries a violet trace — localized energy,
        // never a purple flood.
        public static void PaintFractures(Graphics graphics, Rectangle bounds, int seed, double illumination)
        {
            var lines = CachedFractures(seed, bounds.Width > 700 ? 4 : 3);
            if (lines.Length == 0) return;
            Color tone = Ui.Blend(BaseTone(MaterialKind.Obsidian), Ui.Spectral, .11);
            using (var pen = new Pen(tone, 1f))
            {
                for (int i = 0; i < lines.Length; i++)
                {
                    var scaled = Scale(lines[i], bounds);
                    if (scaled.Length > 1) graphics.DrawLines(pen, scaled);
                }
            }
            if (illumination > .001 && lines.Length > 0)
            {
                double energy = Math.Min(1, illumination);
                Color trace = Ui.Blend(BaseTone(MaterialKind.Obsidian), Ui.Corruption, .10 + .24 * energy);
                using (var pen = new Pen(trace, 1f))
                {
                    var scaled = Scale(lines[0], bounds);
                    if (scaled.Length > 1) graphics.DrawLines(pen, scaled);
                }
            }
        }

        private static PointF[] Scale(PointF[] normalized, Rectangle bounds)
        {
            var points = new PointF[normalized.Length];
            for (int i = 0; i < normalized.Length; i++)
                points[i] = new PointF(bounds.Left + normalized[i].X * bounds.Width,
                    bounds.Top + normalized[i].Y * bounds.Height);
            return points;
        }

        // Scar Glass elevation treatment: violet-tinted depth, diagonal sheen,
        // fine edge highlight.  Fills the given path completely; caller strokes.
        public static void PaintScarGlassFill(Graphics graphics, GraphicsPath path, Rectangle bounds, bool hot)
        {
            using (var brush = new SolidBrush(Ui.ScarGlass))
                graphics.FillPath(brush, path);
            var state = graphics.Save();
            graphics.SetClip(path);
            graphics.FillRectangle(GrainFor(MaterialKind.ScarGlass), bounds);
            // Smoked depth: darker toward the bottom-right, lifted toward the
            // top-left — the glass reads as a solid material, not flat paint.
            using (var brush = new LinearGradientBrush(bounds,
                Ui.Blend(Ui.ScarGlass, Ui.Spectral, hot ? .075 : .05),
                Ui.Blend(Ui.ScarGlass, Ui.Ink, .22), 55f))
                graphics.FillRectangle(brush, bounds);
            graphics.Restore(state);
        }

        // Surgical gold metallic stroke/fill helper: a three-stop specular
        // ramp that reads as illuminated metal inlay rather than flat paint.
        // Brightest stop of the primary-action metallic ramp.  Accessibility
        // validation uses this same color rather than a copied constant so a
        // future material edit cannot silently invalidate the contrast proof.
        internal static Color GoldSpecularBrightest { get { return Ui.Blend(Ui.Gold, Ui.Ink, .17); } }

        public static Brush GoldSpecular(Rectangle bounds, bool vertical)
        {
            var blend = new ColorBlend(4);
            blend.Colors = new[] {
                Ui.Blend(Ui.Gold, Ui.Ink, .30),
                GoldSpecularBrightest,
                Ui.Blend(Ui.Gold, Ui.Ink, .31),
                Ui.Blend(Ui.Gold, Ui.Ink, .48) };
            blend.Positions = new[] { 0f, .24f, .64f, 1f };
            var brush = new LinearGradientBrush(bounds, Ui.Gold, Ui.Gold,
                vertical ? 90f : 0f);
            brush.InterpolationColors = blend;
            return brush;
        }

        // Disposal is process-lifetime: tiles are tiny (128×128) and shared.
        // Nothing here is ever allocated per frame or per paint.
    }
}
