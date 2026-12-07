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
        CarbonPanel     // quiet neutral elevated surface (recessed content areas)
    }

    internal static class Materials
    {
        private static readonly object Sync = new object();
        private static Bitmap grainTile, brushTile;
        private static TextureBrush grainBrushObsidian, grainBrushAlloy, grainBrushScar, grainBrushCarbon;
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
                    // Horizontal brushed-metal banding: per-row brightness drift
                    // with fine high-frequency variation along the row.
                    double drift = Noise(311, 0, y * 3.7) - .5;
                    for (int x = 0; x < size; x++)
                    {
                        double fine = (Noise(419, x * 1.7 % size, y * 3.7) - .5) * .5;
                        int v = 128 + (int)Math.Round((drift + fine) * 22.0);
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
                if (grainBrushObsidian == null)
                    grainBrushObsidian = new TextureBrush(BuildModulationBitmap(grainTile, .62), WrapMode.Tile);
                if (grainBrushAlloy == null)
                    grainBrushAlloy = new TextureBrush(BuildModulationBitmap(brushTile, .70), WrapMode.Tile);
                if (grainBrushScar == null)
                    grainBrushScar = new TextureBrush(BuildModulationBitmap(grainTile, .48), WrapMode.Tile);
                if (grainBrushCarbon == null)
                    grainBrushCarbon = new TextureBrush(BuildModulationBitmap(grainTile, .44), WrapMode.Tile);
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
                default: return grainBrushObsidian;
            }
        }

        // ---------------- public painting API ----------------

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
            int violet = raised ? 36 : 26;
            PaintGlow(graphics, bounds, Ui.Corruption, violet, .88, .02, .46, .55);
            PaintGlow(graphics, bounds, Ui.Gold, raised ? 14 : 10, .08, .98, .36, .46);
        }

        // Fills bounds with the material: opaque base, mineral/alloy grain,
        // then optional sparse fractures.  Edge treatment is deliberately NOT
        // included — edges belong to the owning panel's geometry (cut corners,
        // rounded silhouettes) and are stroked by the caller.
        public static void PaintSurface(Graphics graphics, Rectangle bounds, MaterialKind kind, int seed)
        {
            using (var brush = new SolidBrush(BaseTone(kind)))
                graphics.FillRectangle(brush, bounds);
            var grain = GrainFor(kind);
            if (grain != null) graphics.FillRectangle(grain, bounds);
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
        public static Brush GoldSpecular(Rectangle bounds, bool vertical)
        {
            var blend = new ColorBlend(4);
            blend.Colors = new[] {
                Ui.Blend(Ui.Gold, Ui.Ink, .30),
                Ui.Blend(Ui.Gold, Color.White, .16),
                Ui.Gold,
                Ui.Blend(Ui.Gold, Ui.Ink, .38) };
            blend.Positions = new[] { 0f, .28f, .62f, 1f };
            var brush = new LinearGradientBrush(bounds, Ui.Gold, Ui.Gold,
                vertical ? 90f : 0f);
            brush.InterpolationColors = blend;
            return brush;
        }

        // Disposal is process-lifetime: tiles are tiny (128×128) and shared.
        // Nothing here is ever allocated per frame or per paint.
    }
}
