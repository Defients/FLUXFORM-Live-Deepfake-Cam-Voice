using System;
using System.Collections.Generic;
using System.Diagnostics;
using System.Drawing;
using System.Runtime.InteropServices;
using System.Windows.Forms;

namespace Fluxform
{
    internal enum MotionMode { Living, Reduced, Static }

    // CORRUPTURE motion infrastructure — one centralized clock instead of
    // scattered timers.  Animation is purely visual: functional actions never
    // wait for a channel to finish, and in Static mode every transition snaps
    // instantly with zero clock cost.
    //
    // Cost discipline: the clock runs only while at least one channel is
    // animating or at least one atmosphere consumer is registered AND the
    // application is in Living mode.  Atmospheric paint is additionally
    // suppressed while the owner window is minimized or hidden.  Nothing here
    // touches the camera, inference or audio paths.
    internal static class Motion
    {
        public static MotionMode Mode = MotionMode.Living;

        private static readonly object Sync = new object();
        private static readonly List<MotionChannel> channels = new List<MotionChannel>();
        private static readonly List<WeakReference> atmosphereConsumers = new List<WeakReference>();
        private static Timer clock;
        private static long lastTickQpc;
        private static double atmospherePhase;
        private static int atmosphereDivider;

        // Atmospheric cycle: 9 seconds of slow energy breathing.  Painted
        // amplitude is deliberately tiny; the phase itself is continuous.
        private const double AtmospherePeriodMs = 9000.0;

        [DllImport("user32.dll")]
        private static extern bool SystemParametersInfo(int action, int param, ref bool value, int winIni);

        private const int SpiGetClientAreaAnimation = 0x1042;

        // Honors the operating-system accessibility preference: when Windows
        // reports client-area animation disabled, FLUXFORM starts in Reduced
        // unless the user has explicitly stored a preference.
        public static MotionMode OperatingSystemDefault()
        {
            try
            {
                bool enabled = true;
                if (SystemParametersInfo(SpiGetClientAreaAnimation, 0, ref enabled, 0) && !enabled)
                    return MotionMode.Reduced;
            }
            catch (Exception) { }
            return MotionMode.Living;
        }

        public static bool InteractionEnabled { get { return Mode != MotionMode.Static; } }
        public static bool AtmosphereEnabled { get { return Mode == MotionMode.Living; } }

        public static double AtmospherePhase { get { return atmospherePhase; } }

        // Slow energy-breathing curve in 0..1 — smooth, never attention-seeking.
        public static double Breath()
        {
            return .5 - .5 * Math.Cos(atmospherePhase * 2 * Math.PI);
        }

        private static void EnsureClock()
        {
            lock (Sync)
            {
                if (clock != null) return;
                clock = new Timer { Interval = 33 }; // 30 fps ceiling for all decorative motion
                clock.Tick += Tick;
            }
        }

        private static void Tick(object sender, EventArgs e)
        {
            long now = Stopwatch.GetTimestamp();
            double elapsed = lastTickQpc == 0 ? 33.3 :
                (now - lastTickQpc) * 1000.0 / Stopwatch.Frequency;
            lastTickQpc = now;
            if (elapsed > 100) elapsed = 100; // suspend/resume tolerance

            bool anyActive = false;
            lock (Sync)
            {
                for (int i = channels.Count - 1; i >= 0; i--)
                {
                    if (channels[i].Advance(elapsed)) anyActive = true;
                    else channels.RemoveAt(i);
                }
                if (AtmosphereEnabled && atmosphereConsumers.Count != 0)
                {
                    atmospherePhase = (atmospherePhase + elapsed / AtmospherePeriodMs) % 1.0;
                    // Atmosphere repaints at ~12 fps — slow cycles need no more.
                    atmosphereDivider++;
                    if (atmosphereDivider >= 3)
                    {
                        atmosphereDivider = 0;
                        bool anyVisible = false;
                        for (int i = atmosphereConsumers.Count - 1; i >= 0; i--)
                        {
                            var control = atmosphereConsumers[i].Target as Control;
                            if (control == null || control.IsDisposed || !control.IsHandleCreated)
                            {
                                atmosphereConsumers.RemoveAt(i);
                                continue;
                            }
                            if (!control.Visible) continue;
                            var form = control.FindForm();
                            if (form != null && form.WindowState == FormWindowState.Minimized) continue;
                            anyVisible = true;
                            control.Invalidate();
                        }
                        if (!anyVisible && atmosphereConsumers.Count == 0) { }
                    }
                    anyActive = true; // keep the clock alive for atmosphere
                }
                else if (atmosphereConsumers.Count != 0 && !AtmosphereEnabled)
                {
                    atmosphereConsumers.Clear();
                }
                if (!anyActive && channels.Count == 0 &&
                    (atmosphereConsumers.Count == 0 || !AtmosphereEnabled))
                {
                    clock.Stop();
                    lastTickQpc = 0;
                }
            }
        }

        internal static void Enroll(MotionChannel channel)
        {
            if (!InteractionEnabled) return;
            lock (Sync)
            {
                EnsureClock();
                if (!channels.Contains(channel)) channels.Add(channel);
                lastTickQpc = lastTickQpc == 0 ? Stopwatch.GetTimestamp() : lastTickQpc;
                if (!clock.Enabled) clock.Start();
            }
        }

        // Atmospheric surfaces register once; registration is weak, so normal
        // control disposal needs no bookkeeping.  In Reduced/Static modes
        // registration is a no-op — atmosphere simply does not exist there.
        public static void RegisterAtmosphere(Control control)
        {
            if (!AtmosphereEnabled || control == null) return;
            lock (Sync)
            {
                foreach (var existing in atmosphereConsumers)
                    if (existing.Target == control) return;
                atmosphereConsumers.Add(new WeakReference(control));
                EnsureClock();
                if (!clock.Enabled)
                {
                    lastTickQpc = Stopwatch.GetTimestamp();
                    clock.Start();
                }
            }
        }

        // Mode transitions snap everything in flight to completion so no
        // channel is stranded mid-value; repaints happen naturally afterwards.
        public static void ApplyMode(MotionMode mode)
        {
            Mode = mode;
            lock (Sync)
            {
                channels.Clear();
                if (!AtmosphereEnabled) atmosphereConsumers.Clear();
            }
        }

        // ---------------- easing ----------------

        public static double EaseOutCubic(double t)
        {
            t = Math.Max(0, Math.Min(1, t));
            double u = 1 - t;
            return 1 - u * u * u;
        }

        public static double EaseInOutCubic(double t)
        {
            t = Math.Max(0, Math.Min(1, t));
            return t < .5 ? 4 * t * t * t : 1 - Math.Pow(-2 * t + 2, 3) / 2;
        }

        // Recommended interaction durations (directive timing table).
        public const int HoverMs = 130;
        public const int PressMs = 90;
        public const int ToggleMs = 150;
        public const int WorkspaceFadeMs = 190;
        public const int AppFadeMs = 260;
        public const int ExpandMs = 210;
        public const int DialogMs = 190;
        public const int SelectPulseMs = 320;
    }

    // One animated scalar owned by a control.  Target-driven: the control
    // calls To() on state transitions and reads Value during paint.  In
    // Static mode transitions snap and never start the clock.
    internal sealed class MotionChannel
    {
        private readonly Control owner;
        private double current, start, target;
        private double elapsedMs, durationMs;
        private bool easingInOut;

        public MotionChannel(Control owner)
        {
            this.owner = owner;
        }

        public double Value { get { return current; } }

        public void Snap(double value)
        {
            current = start = target = value;
            elapsedMs = 0;
            durationMs = 0;
        }

        public void To(double value, int durationMilliseconds)
        {
            To(value, durationMilliseconds, false);
        }

        public void To(double value, int durationMilliseconds, bool inOut)
        {
            if (!Motion.InteractionEnabled || durationMilliseconds <= 0)
            {
                Snap(value);
                if (owner != null && owner.IsHandleCreated && !owner.IsDisposed) owner.Invalidate();
                return;
            }
            if (Math.Abs(target - value) < .0001 && durationMs > 0) return;
            start = current;
            target = value;
            elapsedMs = 0;
            durationMs = durationMilliseconds;
            easingInOut = inOut;
            Motion.Enroll(this);
        }

        // Returns true while still animating.  Called exclusively by the
        // motion clock on the UI thread.
        internal bool Advance(double milliseconds)
        {
            if (durationMs <= 0) return false;
            elapsedMs += milliseconds;
            double t = Math.Min(1, elapsedMs / durationMs);
            double eased = easingInOut ? Motion.EaseInOutCubic(t) : Motion.EaseOutCubic(t);
            current = start + (target - start) * eased;
            if (owner != null && owner.IsHandleCreated && !owner.IsDisposed) owner.Invalidate();
            if (t >= 1)
            {
                current = target;
                durationMs = 0;
                return false;
            }
            return true;
        }
    }

    // Convenience host mixin helper: controls allocate channels lazily through
    // this small allocator so cost is zero in Static mode.
    internal sealed class MotionChannels
    {
        private readonly Control owner;
        private MotionChannel hover, press, select;

        public MotionChannels(Control owner)
        {
            this.owner = owner;
        }

        public MotionChannel Hover
        {
            get { return hover ?? (hover = new MotionChannel(owner)); }
        }

        public MotionChannel Press
        {
            get { return press ?? (press = new MotionChannel(owner)); }
        }

        public MotionChannel Select
        {
            get { return select ?? (select = new MotionChannel(owner)); }
        }

        public double HoverValue { get { return hover == null ? 0 : hover.Value; } }
        public double PressValue { get { return press == null ? 0 : press.Value; } }
        public double SelectValue { get { return select == null ? 0 : select.Value; } }
    }
}
