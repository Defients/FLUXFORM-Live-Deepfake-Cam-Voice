using System;
using System.Drawing;
using System.Drawing.Drawing2D;

namespace Fluxform
{
    // VOXTRIX vocal resonance — a state-driven ornament for the dormant and
    // loading voice path.  It is deliberately radial/aperture geometry rather
    // than a rolling signal trace: measured RMS remains the only waveform-like
    // data in the Voice studio.  All geometry is procedural GDI+ and uses the
    // established CORRUPTURE palette; no bitmap is generated per frame.
    internal static class VocalResonance
    {
        private const double PeriodMs = 5200.0;
        private const double FrozenPhase = .17;
        public const int FadeMilliseconds = 3000;

        public static double ClampActivity(double activity)
        {
            if (double.IsNaN(activity) || double.IsInfinity(activity) || activity < 0) return 0;
            return Math.Min(1, activity);
        }

        // One wall-clock phase shared by the header chip and history surface.
        // Reduced/Static motion receives a fixed, compositionally balanced frame.
        public static double Phase()
        {
            if (!Motion.AtmosphereEnabled) return FrozenPhase;
            return ((Environment.TickCount & int.MaxValue) % PeriodMs) / PeriodMs;
        }

        private static int Alpha(double alpha)
        {
            return Math.Max(0, Math.Min(255, (int)Math.Round(alpha)));
        }

        private static Color Blend3(Color first, Color second, Color third, double amount)
        {
            amount = Math.Max(0, Math.Min(1, amount));
            return amount < .5 ? Ui.Blend(first, second, amount * 2) : Ui.Blend(second, third, (amount - .5) * 2);
        }

        private static double PositiveModulo(double value)
        {
            double result = value % 1.0;
            return result < 0 ? result + 1.0 : result;
        }

        // Wide resonance chamber for the level-history surface.  The caller
        // supplies the measured plot bounds; the ornament remains centered and
        // localized so axes, legends and measured traces stay visually primary.
        public static void PaintWide(Graphics graphics, Rectangle bounds, double activity, double phase)
        {
            activity = ClampActivity(activity);
            if (graphics == null || activity <= 0 || bounds.Width < 80 || bounds.Height < 48) return;
            double turn = PositiveModulo(phase) * Math.PI * 2;
            double energy = .42 + .58 * activity;
            double opacity = Math.Min(1, activity / .18);
            double cx = bounds.Left + bounds.Width * .5;
            double cy = bounds.Top + bounds.Height * .5;
            double breath = 1 - .045 * Math.Cos(turn);
            double rx = Math.Min(bounds.Width * .39, bounds.Height * 2.1) * (.82 + .14 * activity);
            double ry = Math.Min(bounds.Height * .39, bounds.Width * .13) * breath;
            Materials.PaintGlow(graphics, bounds, Ui.Corruption, Alpha(100 * energy * opacity), .56, .5, .34, .47);
            Materials.PaintGlow(graphics, bounds, Ui.Cyan, Alpha(72 * energy * opacity), .43, .5, .23, .36);

            // Both edges of the folded annulus share the same angular samples.
            // Interpolate the silk threads between them, with a travelling twist.
            int segments = Math.Max(96, Math.Min(320, (int)rx));
            var inner = new PointF[segments];
            var outer = new PointF[segments];
            var thread = new PointF[segments];
            for (int i = 0; i < segments; i++)
            {
                double angle = i * Math.PI * 2 / segments;
                double x = Math.Cos(angle), y = Math.Sin(angle);
                double fold = Math.Sin(3 * angle - turn);
                double tilt = Math.Cos(2 * angle + turn);
                inner[i] = new PointF((float)(cx + rx * x * (.39 + .08 * tilt)),
                    (float)(cy + ry * (.32 * y + .20 * fold + .10 * x)));
                outer[i] = new PointF((float)(cx + rx * x * (.91 + .075 * fold)),
                    (float)(cy + ry * (.78 * y + .24 * tilt - .16 * x)));
            }

            int layers = Math.Max(10, Math.Min(26, (int)(ry * .52)));
            using (var silk = new LinearGradientBrush(new PointF((float)(cx - rx), 0),
                new PointF((float)(cx + rx), 0), Ui.Cyan, Ui.Rupture))
            {
                var colors = new ColorBlend {
                    Positions = new[] { 0f, .22f, .48f, .76f, 1f },
                    Colors = new Color[5]
                };
                for (int layer = 0; layer <= layers; layer++)
                {
                    double t = layer / (double)layers;
                    double bow = .26 * Math.Sin(t * Math.PI);
                    for (int i = 0; i < segments; i++)
                    {
                        double dx = outer[i].X - inner[i].X;
                        double dy = outer[i].Y - inner[i].Y;
                        thread[i] = new PointF((float)(inner[i].X + t * dx - bow * dy * rx / ry),
                            (float)(inner[i].Y + t * dy + bow * dx * ry / rx));
                    }
                    bool rim = layer == 0 || layer == layers;
                    double sheen = .5 + .5 * Math.Cos(t * Math.PI * 2 - turn);
                    int alpha = Alpha(opacity * (rim ? 108 + 90 * energy : 18 + 42 * energy + 34 * sheen));
                    colors.Colors[0] = Color.FromArgb(alpha, Ui.Cyan);
                    colors.Colors[1] = Color.FromArgb(alpha, 104, 241, 255);
                    colors.Colors[2] = Color.FromArgb(alpha, 150, 167, 255);
                    colors.Colors[3] = Color.FromArgb(alpha, Ui.Rupture);
                    colors.Colors[4] = Color.FromArgb(alpha, Ui.Corruption);
                    silk.InterpolationColors = colors;
                    using (var pen = new Pen(silk, Ui.S(rim ? 1.25f : .85f)) { LineJoin = LineJoin.Round })
                        graphics.DrawPolygon(pen, thread);
                }
            }

            // Pin lights slide continuously around the contour, including the seam.
            for (int i = 0; i < 6; i++)
            {
                double position = PositiveModulo(phase + i / 6.0) * segments;
                int index = (int)position;
                PointF start = outer[index], end = outer[(index + 1) % segments];
                float x = start.X + (end.X - start.X) * (float)(position - index);
                float y = start.Y + (end.Y - start.Y) * (float)(position - index);
                float radius = Ui.S((float)(.95 + .5 * energy + .32 * Math.Sin(turn + i * 2)));
                Color tint = Ui.Blend(Ui.Cyan, Ui.Rupture, (x - cx + rx) / (2 * rx));
                using (var halo = new SolidBrush(Color.FromArgb(Alpha(34 * opacity), tint)))
                using (var light = new SolidBrush(Color.FromArgb(Alpha(215 * opacity), Ui.Blend(tint, Color.White, .65))))
                {
                    graphics.FillEllipse(halo, x - radius * 3, y - radius * 3, radius * 6, radius * 6);
                    graphics.FillEllipse(light, x - radius, y - radius, radius * 2, radius * 2);
                }
            }
        }

        // Compact clipped ribbon for the Voice header chip.  This surface is a
        // status indicator rather than a measurement instrument, so a miniature
        // ribbon is unambiguous state ornamentation and remains behind the text.
        public static void PaintChip(Graphics graphics, Rectangle frame, double activity, double phase, Color toneColor)
        {
            activity = ClampActivity(activity);
            if (graphics == null || activity <= 0 || frame.Width < 48 || frame.Height < 18) return;
            double energy = (.42 + .58 * activity) * Math.Min(1, activity / .18);
            phase = PositiveModulo(phase);
            using (var clipPath = Ui.Rounded(frame, Math.Max(4, frame.Height / 3)))
            {
                var state = graphics.Save();
                graphics.SetClip(clipPath, CombineMode.Intersect);

                int centerAlpha = Alpha(48 * energy);
                using (var brush = new LinearGradientBrush(frame,
                    Color.FromArgb(0, Ui.Cyan), Color.FromArgb(0, Ui.Gold), 0f))
                {
                    var blend = new ColorBlend();
                    blend.Positions = new[] { 0f, .46f, .64f, 1f };
                    blend.Colors = new[] {
                        Color.FromArgb(0, Ui.Cyan),
                        Color.FromArgb(centerAlpha, Ui.Corruption),
                        Color.FromArgb(Alpha(32 * energy), toneColor),
                        Color.FromArgb(0, Ui.Gold)
                    };
                    brush.InterpolationColors = blend;
                    graphics.FillRectangle(brush, frame);
                }

                // Keep the text lane clear and echo the chamber along the lower rim.
                double turn = phase * Math.PI * 2;
                float y = frame.Bottom - Ui.S(3f);
                float span = frame.Width * .32f;
                float center = frame.Left + frame.Width * .5f;
                float lift = frame.Height * .12f;
                for (int i = 0; i < 5; i++)
                {
                    double t = i / 4.0;
                    float offset = (float)(lift * Math.Sin(turn + t * Math.PI));
                    Color tint = Blend3(Ui.Cyan, Ui.Rupture, toneColor, t);
                    using (var pen = new Pen(Color.FromArgb(Alpha(78 * energy), tint), Ui.S(.9f)))
                        graphics.DrawBezier(pen, center - span, y, center - span * .3f, y - lift + offset,
                            center + span * .3f, y - lift - offset, center + span, y);
                }
                graphics.Restore(state);
            }
        }
    }
}
