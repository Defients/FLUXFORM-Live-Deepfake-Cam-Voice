using System;
using System.Diagnostics;
using System.Drawing;
using System.Drawing.Drawing2D;
using System.Drawing.Imaging;

namespace Fluxform
{
    // Native-resolution composition helpers shared by the clean-output window
    // and program-output sinks.  The virtual camera device must emit exactly
    // the pixels the clean output shows, so these operations are the single
    // canonical definition; neither consumer may fork them.
    internal static class OutputComposition
    {
        internal const int IdentityBlurFactor = 16;
        internal const int IdentityFadeLivingMs = 320;
        internal const int IdentityFadeReducedMs = 180;

        internal static int IdentityFadeMilliseconds()
        {
            if (Motion.Mode == MotionMode.Static) return 0;
            return Motion.Mode == MotionMode.Reduced ? IdentityFadeReducedMs : IdentityFadeLivingMs;
        }

        internal static double IdentityFadeProgress(long startedQpc, long nowQpc, int durationMs)
        {
            if (durationMs <= 0) return 1.0;
            return (nowQpc - startedQpc) * 1000.0 / Stopwatch.Frequency / durationMs;
        }

        internal static float IdentityFadeAlpha(double progress)
        {
            return (float)Math.Max(0.0, Math.Min(1.0, Motion.EaseInOutCubic(progress)));
        }

        // Derivative veil used while an identity/avatar hot-swap converges:
        // heavy downscale-then-upscale destruction of the last transformed
        // frame.  Extracted verbatim from the original VideoSurface helper so
        // window veils and device veils are the same pixels for the same input.
        internal static Bitmap CreateBlurredBitmap(Bitmap source)
        {
            int smallWidth = Math.Max(1, source.Width / IdentityBlurFactor);
            int smallHeight = Math.Max(1, source.Height / IdentityBlurFactor);
            using (var small = new Bitmap(smallWidth, smallHeight, PixelFormat.Format24bppRgb))
            {
                using (var graphics = Graphics.FromImage(small))
                {
                    graphics.InterpolationMode = InterpolationMode.HighQualityBicubic;
                    graphics.PixelOffsetMode = PixelOffsetMode.HighQuality;
                    graphics.DrawImage(source, new Rectangle(0, 0, smallWidth, smallHeight),
                        new Rectangle(0, 0, source.Width, source.Height), GraphicsUnit.Pixel);
                }
                var blurred = new Bitmap(source.Width, source.Height, PixelFormat.Format24bppRgb);
                try
                {
                    using (var graphics = Graphics.FromImage(blurred))
                    {
                        graphics.InterpolationMode = InterpolationMode.HighQualityBicubic;
                        graphics.PixelOffsetMode = PixelOffsetMode.HighQuality;
                        graphics.DrawImage(small, new Rectangle(-1, -1, source.Width + 2, source.Height + 2),
                            new Rectangle(0, 0, small.Width, small.Height), GraphicsUnit.Pixel);
                    }
                    return blurred;
                }
                catch
                {
                    blurred.Dispose();
                    throw;
                }
            }
        }

        // Split comparison at native resolution: columns left of the boundary
        // are the raw camera reference, columns at/after it the transformation.
        // The Studio divider line and RAW/TRANSFORMED chrome are deliberately
        // absent — they are operator overlay, not program video.  The boundary
        // rounding matches the window's divider position rounding exactly.
        internal static int SplitBoundaryX(int width, double fraction)
        {
            return Math.Max(0, Math.Min(width, (int)Math.Round(width * fraction)));
        }

        internal static void ComposeSplitBgr24(byte[] transformed, int transformedStride,
            byte[] reference, int referenceStride, int width, int height, double fraction, byte[] output)
        {
            int boundary = SplitBoundaryX(width, fraction) * 3;
            int rowBytes = width * 3;
            for (int y = 0; y < height; y++)
            {
                int row = y * transformedStride;
                int refRow = y * referenceStride;
                int outRow = y * rowBytes;
                for (int x = 0; x < boundary; x++) output[outRow + x] = reference[refRow + x];
                for (int x = boundary; x < rowBytes; x++) output[outRow + x] = transformed[row + x];
            }
        }

        // Identity crossfade composite at native resolution: the blurred veil
        // at full opacity with the incoming transformation alpha-blended over
        // it, using the same GDI+ ColorMatrix path the window paints with.
        internal static void CompositeFadeBgr24(byte[] blur, byte[] frame, int width, int height, float alpha, byte[] output)
        {
            using (var blurBitmap = new Bitmap(width, height, PixelFormat.Format24bppRgb))
            using (var frameBitmap = new Bitmap(width, height, PixelFormat.Format24bppRgb))
            using (var target = new Bitmap(width, height, PixelFormat.Format24bppRgb))
            {
                FillBitmap24(blurBitmap, blur, width, height);
                FillBitmap24(frameBitmap, frame, width, height);
                using (var graphics = Graphics.FromImage(target))
                {
                    graphics.DrawImageUnscaled(blurBitmap, 0, 0);
                    if (alpha > 0.001f)
                    {
                        var matrix = new ColorMatrix();
                        matrix.Matrix33 = alpha;
                        using (var attributes = new ImageAttributes())
                        {
                            attributes.SetColorMatrix(matrix, ColorMatrixFlag.Default, ColorAdjustType.Bitmap);
                            var points = new[] { new Point(0, 0), new Point(width, 0), new Point(0, height) };
                            graphics.DrawImage(frameBitmap, points, new Rectangle(0, 0, width, height),
                                GraphicsUnit.Pixel, attributes);
                        }
                    }
                }
                ReadBitmap24(target, output, width, height);
            }
        }

        internal static void FillBitmap24(Bitmap target, byte[] bgr, int width, int height)
        {
            var area = new Rectangle(0, 0, width, height);
            var data = target.LockBits(area, ImageLockMode.WriteOnly, PixelFormat.Format24bppRgb);
            try
            {
                int rowBytes = width * 3;
                for (int y = 0; y < height; y++)
                    System.Runtime.InteropServices.Marshal.Copy(bgr, y * rowBytes, data.Scan0 + y * data.Stride, rowBytes);
            }
            finally { target.UnlockBits(data); }
        }

        internal static void ReadBitmap24(Bitmap source, byte[] output, int width, int height)
        {
            var area = new Rectangle(0, 0, width, height);
            var data = source.LockBits(area, ImageLockMode.ReadOnly, PixelFormat.Format24bppRgb);
            try
            {
                int rowBytes = width * 3;
                for (int y = 0; y < height; y++)
                    System.Runtime.InteropServices.Marshal.Copy(data.Scan0 + y * data.Stride, output, y * rowBytes, rowBytes);
            }
            finally { source.UnlockBits(data); }
        }

        internal static byte[] BitmapToPackedBgr24(Bitmap source)
        {
            var packed = new byte[source.Width * 3 * source.Height];
            ReadBitmap24(source, packed, source.Width, source.Height);
            return packed;
        }
    }
}
