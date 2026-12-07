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
            double energy = .34 + .66 * activity;
            phase = PositiveModulo(phase);
            double turn = phase * Math.PI * 2;
            double pulse = .5 - .5 * Math.Cos(turn);
            double counterPulse = .5 + .5 * Math.Sin(turn * 2 + .7);
            double cx = bounds.Left + bounds.Width * .5;
            double cy = bounds.Top + bounds.Height * .49;
            double baseRx = Math.Min(bounds.Width * .30, bounds.Height * 1.18);
            double baseRy = Math.Min(bounds.Height * .40, bounds.Width * .105);
            double grow = .86 + .14 * activity + .025 * pulse * activity;
            double rx = Math.Max(20, baseRx * grow);
            double ry = Math.Max(12, baseRy * grow);

            Materials.PaintGlow(graphics, bounds, Ui.Corruption,
                Alpha(18 + 44 * energy + 11 * pulse * energy), .5, .49, .31, .43);
            Materials.PaintGlow(graphics, bounds, Ui.Cyan,
                Alpha(7 + 22 * energy + 6 * counterPulse * energy), .46, .49, .16, .25);

            // Resonance rings: concentric, instrument-like ellipses.  The outer
            // ring warms toward champagne as prewarming advances, while staying
            // well below text luminance.
            for (int ring = 0; ring < 3; ring++)
            {
                double scale = .43 + ring * .20 + .035 * pulse * energy;
                double warmth = Math.Max(0, activity - .42) * .85 + ring * .08;
                Color color = Blend3(Ui.Corruption, Ui.Cyan, Ui.Gold, .24 + warmth);
                int alpha = Alpha((34 + 56 * energy) * (1.0 - ring * .16));
                using (var pen = new Pen(Color.FromArgb(alpha, color), Math.Max(1f, Ui.S(1.05f))))
                {
                    pen.StartCap = LineCap.Round;
                    pen.EndCap = LineCap.Round;
                    graphics.DrawEllipse(pen,
                        (float)(cx - rx * scale), (float)(cy - ry * scale),
                        (float)(rx * scale * 2), (float)(ry * scale * 2));
                }
            }

            // Sparse harmonic motes ride the largest ring.  They orbit slowly;
            // their depth controls both size and alpha, giving a vocal-chamber
            // sense of volume without particles ever reading as signal samples.
            int motes = 4 + (int)Math.Round(activity * 8.0);
            for (int i = 0; i < motes; i++)
            {
                double angle = turn * (.72 + .28 * activity) + i * Math.PI * 2 / motes;
                double depth = .5 + .5 * Math.Sin(angle + 1.15);
                double x = cx + Math.Cos(angle) * rx * .76;
                double y = cy + Math.Sin(angle) * ry * .76;
                float size = (float)(Ui.S(1.6f) + Ui.S(2.7f) * depth * energy);
                Color color = Blend3(Ui.Corruption, Ui.Cyan, Ui.Gold, .28 + .46 * depth * activity);
                using (var brush = new SolidBrush(Color.FromArgb(Alpha((42 + 88 * energy) * (.35 + .65 * depth)), color)))
                    graphics.FillEllipse(brush, (float)x - size / 2, (float)y - size / 2, size, size);
            }

            // Mirrored vocal-fold aperture: the recognizably vocal center of
            // the ornament.  It breathes only a few pixels and never flashes.
            float apertureW = (float)Math.Min(bounds.Width * .24, Ui.S(168f));
            float apertureH = (float)(Ui.S(9f) + Ui.S(15f) * energy + Ui.S(3f) * pulse * energy);
            var left = new PointF((float)(cx - apertureW / 2), (float)cy);
            var right = new PointF((float)(cx + apertureW / 2), (float)cy);
            var upperA = new PointF((float)(cx - apertureW * .20), (float)(cy - apertureH));
            var upperB = new PointF((float)(cx + apertureW * .20), (float)(cy - apertureH));
            var lowerA = new PointF((float)(cx - apertureW * .20), (float)(cy + apertureH));
            var lowerB = new PointF((float)(cx + apertureW * .20), (float)(cy + apertureH));
            Color apertureColor = Blend3(Ui.Cyan, Ui.Rupture, Ui.Gold, Math.Max(0, activity - .35) * .55);
            using (var aperture = new GraphicsPath())
            {
                aperture.AddBezier(left, upperA, upperB, right);
                aperture.AddBezier(right, lowerB, lowerA, left);
                aperture.CloseFigure();
                using (var brush = new PathGradientBrush(aperture))
                {
                    brush.CenterColor = Color.FromArgb(Alpha(10 + 30 * energy), apertureColor);
                    brush.SurroundColors = new[] { Color.FromArgb(0, apertureColor) };
                    graphics.FillPath(brush, aperture);
                }
            }
            using (var glowPen = new Pen(Color.FromArgb(Alpha(24 + 48 * energy), apertureColor), Math.Max(2f, Ui.S(3.5f))))
            {
                glowPen.LineJoin = LineJoin.Round;
                graphics.DrawBezier(glowPen, left, upperA, upperB, right);
                graphics.DrawBezier(glowPen, left, lowerA, lowerB, right);
            }
            using (var corePen = new Pen(Color.FromArgb(Alpha(75 + 95 * energy), apertureColor), Math.Max(1.2f, Ui.S(1.35f))))
            {
                corePen.LineJoin = LineJoin.Round;
                graphics.DrawBezier(corePen, left, upperA, upperB, right);
                graphics.DrawBezier(corePen, left, lowerA, lowerB, right);
            }

            // Tiny vertical formant filaments inside the aperture.  They are
            // localized ornament marks, not samples on the measured dB graticule.
            for (int filament = -2; filament <= 2; filament++)
            {
                double local = .5 + .5 * Math.Sin(turn * 2 + filament * .83);
                float x = (float)(cx + filament * apertureW / 7.0);
                float half = (float)(apertureH * (.18 + .22 * energy + .14 * local * energy));
                using (var pen = new Pen(Color.FromArgb(Alpha(38 + 74 * energy * (.35 + .65 * local)), Ui.Cyan), Math.Max(1f, Ui.S(1f))))
                {
                    pen.StartCap = LineCap.Round;
                    pen.EndCap = LineCap.Round;
                    graphics.DrawLine(pen, x, (float)cy - half, x, (float)cy + half);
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
            double energy = .42 + .58 * activity;
            phase = PositiveModulo(phase);
            using (var clipPath = Ui.Rounded(frame, Math.Max(4, frame.Height / 3)))
            {
                var state = graphics.Save();
                graphics.SetClip(clipPath, CombineMode.Intersect);

                int centerAlpha = Alpha(16 + 36 * energy);
                using (var brush = new LinearGradientBrush(frame,
                    Color.FromArgb(0, Ui.Cyan), Color.FromArgb(0, Ui.Gold), 0f))
                {
                    var blend = new ColorBlend();
                    blend.Positions = new[] { 0f, .46f, .64f, 1f };
                    blend.Colors = new[] {
                        Color.FromArgb(0, Ui.Cyan),
                        Color.FromArgb(centerAlpha, Ui.Corruption),
                        Color.FromArgb(Alpha(9 + 24 * energy), toneColor),
                        Color.FromArgb(0, Ui.Gold)
                    };
                    brush.InterpolationColors = blend;
                    graphics.FillRectangle(brush, frame);
                }

                double cx = frame.Left + frame.Width * .53;
                double cy = frame.Top + frame.Height * .53;
                float apertureW = Math.Min(frame.Width * .34f, Ui.S(72f));
                float apertureH = Math.Max(3f, frame.Height * (.18f + .16f * (float)energy));
                using (var pen = new Pen(Color.FromArgb(Alpha(28 + 52 * energy), Ui.Cyan), Math.Max(1f, Ui.S(1f))))
                {
                    graphics.DrawEllipse(pen,
                        (float)(cx - apertureW / 2), (float)(cy - apertureH / 2),
                        apertureW, apertureH);
                }

                DrawChipRibbon(graphics, frame, Ui.Cyan, energy, phase, 0f, 1.0);
                DrawChipRibbon(graphics, frame, Ui.Rupture, energy * .88, phase + .31, -Ui.S(1.2f), 1.35);
                if (activity > .45)
                    DrawChipRibbon(graphics, frame, Ui.Gold, energy * (activity - .45) * .9, phase + .58, Ui.S(1.3f), .82);

                int motes = 3 + (int)Math.Round(activity * 4.0);
                double turn = phase * Math.PI * 2;
                for (int i = 0; i < motes; i++)
                {
                    double t = motes == 1 ? .5 : i / (double)(motes - 1);
                    double drift = Math.Sin(turn + i * 1.7) * (1.5 + 2.5 * energy);
                    float x = (float)(frame.Left + frame.Width * (.18 + .64 * t) + drift);
                    float y = (float)(cy + Math.Cos(turn * 1.4 + i) * frame.Height * (.10 + .08 * energy));
                    float size = (float)(Ui.S(1.3f) + Ui.S(1.5f) * energy * (.5 + .5 * Math.Sin(turn + i)));
                    Color color = Blend3(Ui.Corruption, Ui.Cyan, toneColor, .30 + .35 * t);
                    using (var brush = new SolidBrush(Color.FromArgb(Alpha(32 + 68 * energy), color)))
                        graphics.FillEllipse(brush, x - size / 2, y - size / 2, size, size);
                }
                graphics.Restore(state);
            }
        }

        private static void DrawChipRibbon(Graphics graphics, Rectangle frame, Color color, double activity,
            double phase, float verticalBias, double frequency)
        {
            activity = ClampActivity(activity);
            if (activity <= 0) return;
            int inset = Ui.S(12);
            int width = Math.Max(10, frame.Width - inset * 2);
            int step = Math.Max(5, width / 28);
            int count = width / step + 1;
            var points = new PointF[count];
            float mid = frame.Top + frame.Height * .53f + verticalBias;
            float amplitude = Ui.S(1.4f) + Ui.S(3.8f) * (float)activity;
            double turn = phase * Math.PI * 2;
            for (int i = 0; i < count; i++)
            {
                float x = frame.Left + inset + i * step;
                double normalized = width == 0 ? 0 : (x - frame.Left - inset) / (double)width;
                double wave = Math.Sin(normalized * Math.PI * 2 * (1.4 + frequency) + turn * (1.1 + .35 * frequency));
                double harmonic = Math.Sin(normalized * Math.PI * 2 * (3.2 + frequency) - turn * 1.7) * .34;
                points[i] = new PointF(x, mid + (float)((wave + harmonic) * amplitude));
            }
            using (var pen = new Pen(Color.FromArgb(Alpha(25 + 55 * activity), color), Math.Max(1f, Ui.S(1f))))
            {
                pen.LineJoin = LineJoin.Round;
                graphics.DrawLines(pen, points);
            }
        }
    }
}
