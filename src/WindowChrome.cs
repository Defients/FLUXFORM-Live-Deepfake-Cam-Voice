using System;
using System.Collections.Generic;
using System.Drawing;
using System.Runtime.InteropServices;
using System.Windows.Forms;

namespace Fluxform
{
    // CORRUPTURE custom window chrome.  The portal replaces the stock caption
    // with the themed command header: dragging, minimize, maximize/restore,
    // close, resize edges, snap, shake and taskbar behavior all remain native
    // because the implementation works through WM_NCHITTEST rather than manual
    // mouse bookkeeping.
    //
    // Hit-test architecture — the one subtle piece.  WM_NCHITTEST is delivered
    // to the deepest child window under the cursor, and docked children cover
    // essentially the whole portal, so overriding the message on the form alone
    // would never fire.  It also never travels the message queue — it is sent
    // synchronously inside input processing — so an IMessageFilter cannot see
    // it at all.  The reliable channel is the hit-test contract itself: any
    // inert surface (panel, label, display-only instrument) is subclassed with
    // a NativeWindow hook that answers HTTRANSPARENT when — and only when —
    // the cursor sits inside the caption band or a resize grab zone.  Windows
    // then continues hit-testing underneath, the chain of inert containers
    // falls through one level at a time, and the message finally reaches the
    // portal's own surface where WndProc computes the real frame code.
    // Interactive controls (buttons, sliders, scroll tracks, text input) are
    // never hooked, so they keep their input untouched; everything else in
    // those zones behaves as window frame, exactly like a native caption.
    // Workspace rebuilds constantly create and destroy controls, so hook
    // coverage is maintained by a throttled Application.Idle sweep rather
    // than a one-time scan.
    internal sealed partial class Portal
    {
        private const int WmNcHitTest = 0x84;
        private const int WmNcMouseMove = 0xA0;
        private const int WmNcMouseLeave = 0x2A2;
        private const int WmGetMinMaxInfo = 0x24;
        private const int HtClient = 1;
        private const int HtCaption = 2;
        private const int HtLeft = 10;
        private const int HtRight = 11;
        private const int HtTop = 12;
        private const int HtTopLeft = 13;
        private const int HtTopRight = 14;
        private const int HtBottom = 15;
        private const int HtBottomLeft = 16;
        private const int HtBottomRight = 17;
        private const int ResizeGrab = 6;

        private readonly Dictionary<Control, ChromeTransparencyHook> chromeHooks =
            new Dictionary<Control, ChromeTransparencyHook>();
        private bool chromeIdleWired;
        private DateTime chromeScanDue = DateTime.MinValue;
        private CaptionButtonStrip captionButtons;
        private bool brandCaptionHover;

        [StructLayout(LayoutKind.Sequential)]
        private struct NativePoint { public int X, Y; }

        [StructLayout(LayoutKind.Sequential)]
        private struct MinMaxInfo
        {
            public NativePoint Reserved, MaxSize, MaxPosition, MinTrackSize, MaxTrackSize;
        }

        [StructLayout(LayoutKind.Sequential)]
        private struct NativeRect { public int Left, Top, Right, Bottom; }

        [StructLayout(LayoutKind.Sequential)]
        private struct MonitorInfo
        {
            public int Size;
            public NativeRect Monitor, Work;
            public int Flags;
        }

        [StructLayout(LayoutKind.Sequential)]
        private struct MouseTracking
        {
            public int Size, Flags;
            public IntPtr Window;
            public int HoverTime;
        }

        [DllImport("user32.dll")]
        private static extern bool TrackMouseEvent(ref MouseTracking tracking);

        [DllImport("user32.dll")]
        private static extern IntPtr MonitorFromWindow(IntPtr hwnd, int flags);

        [DllImport("user32.dll", CharSet = CharSet.Auto)]
        private static extern bool GetMonitorInfo(IntPtr monitor, ref MonitorInfo info);

        // CS_DROPSHADOW restores the soft window shadow that borderless
        // windows otherwise lose — important separation on dark desktops.
        // WS_EX_COMPOSITED paints the whole control tree bottom-to-top through
        // one memory bitmap instead of letting every child erase-then-paint in
        // separate passes: scrolling a dense column (the voice tuning sheet is
        // the worst) otherwise flashes each row as it enters the viewport.
        // Every surface in the portal is owner-drawn GDI — there is no video
        // overlay or hardware child — so compositing only changes how painting
        // is sequenced, never what is painted.
        protected override CreateParams CreateParams
        {
            get
            {
                const int CsDropShadow = 0x00020000;
                const int WsExComposited = 0x02000000;
                var parameters = base.CreateParams;
                parameters.ClassStyle |= CsDropShadow;
                // Let Studio paint its video child independently. Keep local
                // buffering and inspector composition. Read once per HWND.
                if (Environment.GetEnvironmentVariable("FLUXFORM_STOCK_PAINT") == "1")
                    parameters.ExStyle |= WsExComposited;
                return parameters;
            }
        }

        private void InstallWindowChrome()
        {
            RefreshChromeHooks();
            if (!chromeIdleWired)
            {
                chromeIdleWired = true;
                Application.Idle += ChromeIdleSweep;
            }
        }

        private void UninstallWindowChrome()
        {
            if (chromeIdleWired)
            {
                chromeIdleWired = false;
                Application.Idle -= ChromeIdleSweep;
            }
            foreach (var hook in chromeHooks.Values) hook.Release();
            chromeHooks.Clear();
        }

        // Hook coverage ages as workspaces rebuild their control trees.  Idle
        // sweeps are cheap (a few hundred controls) and throttled so the cost
        // never shows up in input latency.
        private void ChromeIdleSweep(object sender, EventArgs e)
        {
            if (IsDisposed || !IsHandleCreated) return;
            if (DateTime.UtcNow < chromeScanDue) return;
            chromeScanDue = DateTime.UtcNow.AddMilliseconds(350);
            RefreshChromeHooks();
        }

        private void RefreshChromeHooks()
        {
            var dead = new List<Control>();
            foreach (var pair in chromeHooks)
                if (pair.Key.IsDisposed || !pair.Key.IsHandleCreated) dead.Add(pair.Key);
            foreach (var control in dead)
            {
                chromeHooks[control].Release();
                chromeHooks.Remove(control);
            }
            ScanChromeHooks(this);
        }

        private void ScanChromeHooks(Control root)
        {
            foreach (Control child in root.Controls)
            {
                if (!child.IsDisposed && IsInertSurface(child) && child.IsHandleCreated &&
                    !chromeHooks.ContainsKey(child))
                    chromeHooks.Add(child, new ChromeTransparencyHook(this, child));
                ScanChromeHooks(child);
            }
        }

        // The caption band is the command header itself: use the real control
        // bottom so the draggable zone always matches the scaled header height
        // rather than a 96-DPI constant.  The resize grab is a layout constant
        // like every other pixel measurement, so it follows Ui scale too.
        private bool CaptionHitZone(Point client)
        {
            int band = header != null && !header.IsDisposed ? header.Bottom : Ui.S(60);
            return client.Y >= 0 && client.Y < band;
        }

        private bool EdgeHitZone(Point client, out int hit)
        {
            hit = 0;
            if (WindowState == FormWindowState.Maximized) return false;
            int grab = Ui.S(ResizeGrab);
            bool left = client.X >= 0 && client.X < grab;
            bool rightEdge = client.X < ClientSize.Width && client.X >= ClientSize.Width - grab;
            bool top = client.Y >= 0 && client.Y < grab;
            bool bottom = client.Y < ClientSize.Height && client.Y >= ClientSize.Height - grab;
            if (top && left) hit = HtTopLeft;
            else if (top && rightEdge) hit = HtTopRight;
            else if (bottom && left) hit = HtBottomLeft;
            else if (bottom && rightEdge) hit = HtBottomRight;
            else if (left) hit = HtLeft;
            else if (rightEdge) hit = HtRight;
            else if (top) hit = HtTop;
            else if (bottom) hit = HtBottom;
            return hit != 0;
        }

        // Returns 0 when the point falls outside every custom chrome zone and
        // default processing should proceed.
        private int HitTestChrome(Point client)
        {
            int edge;
            if (EdgeHitZone(client, out edge)) return edge;
            if (CaptionHitZone(client)) return HtCaption;
            return 0;
        }

        private static Point UnpackScreenPoint(IntPtr lparam)
        {
            long packed = lparam.ToInt64();
            return new Point(unchecked((short)(packed & 0xFFFF)), unchecked((short)((packed >> 16) & 0xFFFF)));
        }

        protected override void WndProc(ref Message m)
        {
            // The brand is now part of the native caption, so its child HWND
            // no longer receives client mouse-enter/leave events. Preserve the
            // existing glow through native non-client hover notifications.
            if (m.Msg == WmNcMouseMove && brandMark != null && !brandMark.IsDisposed)
            {
                bool over = m.WParam.ToInt64() == HtCaption && brandMark.Visible &&
                    brandMark.RectangleToScreen(brandMark.ClientRectangle).Contains(UnpackScreenPoint(m.LParam));
                if (over != brandCaptionHover)
                {
                    brandCaptionHover = over;
                    brandMark.SetCaptionHover(over);
                    if (over)
                    {
                        const int TmeLeave = 0x2, TmeNonClient = 0x10;
                        var tracking = new MouseTracking { Size = Marshal.SizeOf(typeof(MouseTracking)),
                            Flags = TmeLeave | TmeNonClient, Window = Handle };
                        TrackMouseEvent(ref tracking);
                    }
                }
            }
            else if (m.Msg == WmNcMouseLeave && brandCaptionHover)
            {
                brandCaptionHover = false;
                if (brandMark != null && !brandMark.IsDisposed) brandMark.SetCaptionHover(false);
            }
            if (m.Msg == WmGetMinMaxInfo)
            {
                base.WndProc(ref m);
                ConstrainMaximizedBounds(m.LParam);
                return;
            }
            if (m.Msg == WmNcHitTest && IsHandleCreated)
            {
                int hit = HitTestChrome(PointToClient(UnpackScreenPoint(m.LParam)));
                if (hit != 0)
                {
                    m.Result = new IntPtr(hit);
                    return;
                }
            }
            base.WndProc(ref m);
        }

        // Borderless maximized windows otherwise cover the taskbar; constrain
        // the maximize rectangle to the monitor work area.  base runs first so
        // MinimumSize-derived track bounds survive.
        private void ConstrainMaximizedBounds(IntPtr lparam)
        {
            if (lparam == IntPtr.Zero) return;
            if (testRun)
            {
                var testBounds = (MinMaxInfo)Marshal.PtrToStructure(lparam, typeof(MinMaxInfo));
                testBounds.MaxTrackSize.X = testBounds.MaxTrackSize.Y = 8192;
                Marshal.StructureToPtr(testBounds, lparam, false);
                return;
            }
            var monitor = MonitorFromWindow(Handle, 2);
            if (monitor == IntPtr.Zero) return;
            var info = new MonitorInfo { Size = Marshal.SizeOf(typeof(MonitorInfo)) };
            if (!GetMonitorInfo(monitor, ref info)) return;
            var limits = (MinMaxInfo)Marshal.PtrToStructure(lparam, typeof(MinMaxInfo));
            limits.MaxPosition.X = info.Work.Left - info.Monitor.Left;
            limits.MaxPosition.Y = info.Work.Top - info.Monitor.Top;
            limits.MaxSize.X = info.Work.Right - info.Work.Left;
            limits.MaxSize.Y = info.Work.Bottom - info.Work.Top;
            if (limits.MaxTrackSize.X == 0 || limits.MaxTrackSize.X > limits.MaxSize.X)
                limits.MaxTrackSize.X = limits.MaxSize.X;
            if (limits.MaxTrackSize.Y == 0 || limits.MaxTrackSize.Y > limits.MaxSize.Y)
                limits.MaxTrackSize.Y = limits.MaxSize.Y;
            Marshal.StructureToPtr(limits, lparam, false);
        }

        private void ToggleMaximized()
        {
            WindowState = WindowState == FormWindowState.Maximized ? FormWindowState.Normal : FormWindowState.Maximized;
        }

        // The 1 px rim exposed by the form padding is the window edge: a
        // structure hairline with a short gold weld at the top-left, matching
        // the angular cut language of the interior panels.
        protected override void OnPaint(PaintEventArgs e)
        {
            base.OnPaint(e);
            using (var pen = new Pen(Ui.Structure, 1))
                e.Graphics.DrawRectangle(pen, 0, 0, Width - 1, Height - 1);
            using (var pen = new Pen(Ui.GoldDim, 1))
            {
                e.Graphics.DrawLine(pen, 0, 0, 34, 0);
                e.Graphics.DrawLine(pen, 0, 0, 0, 20);
            }
        }

        protected override void Dispose(bool disposing)
        {
            if (disposing) UninstallWindowChrome();
            base.Dispose(disposing);
        }

        // Display-only surfaces and inert containers forward their caption /
        // edge input to the window frame.  Anything interactive — buttons,
        // sliders, scroll tracks, text input, splitters, dropdown surfaces —
        // is absent here on purpose and keeps its input.
        internal static bool IsInertSurface(Control control)
        {
            if (control == null) return false;
            return control is Panel || control is Label ||
                control is TableLayoutPanel || control is FlowLayoutPanel ||
                control is Sparkline || control is BrandMark ||
                control is MetricCard || control is VideoSurface;
        }

        // Subclasses one inert control.  Inside chrome zones the control
        // reports itself transparent so hit-testing falls through towards the
        // portal surface; anywhere else the message passes down the chain
        // untouched.  The hook follows handle recreation and releases itself
        // when the control's handle is destroyed.
        private sealed class ChromeTransparencyHook : NativeWindow
        {
            private const int HtTransparent = -1;
            private readonly Portal owner;
            private readonly Control target;

            public ChromeTransparencyHook(Portal owner, Control target)
            {
                this.owner = owner;
                this.target = target;
                target.HandleCreated += OnTargetHandleCreated;
                target.HandleDestroyed += OnTargetHandleDestroyed;
                if (target.IsHandleCreated) AssignHandle(target.Handle);
            }

            private void OnTargetHandleCreated(object sender, EventArgs e)
            {
                if (Handle == IntPtr.Zero && target.IsHandleCreated)
                    AssignHandle(target.Handle);
            }

            private void OnTargetHandleDestroyed(object sender, EventArgs e)
            {
                if (Handle != IntPtr.Zero) ReleaseHandle();
            }

            public void Release()
            {
                target.HandleCreated -= OnTargetHandleCreated;
                target.HandleDestroyed -= OnTargetHandleDestroyed;
                if (Handle != IntPtr.Zero) ReleaseHandle();
            }

            protected override void WndProc(ref Message m)
            {
                if (m.Msg == WmNcHitTest && !owner.IsDisposed && owner.IsHandleCreated)
                {
                    var client = owner.PointToClient(UnpackScreenPoint(m.LParam));
                    int ignored;
                    if (owner.CaptionHitZone(client) || owner.EdgeHitZone(client, out ignored))
                    {
                        m.Result = new IntPtr(HtTransparent);
                        return;
                    }
                }
                base.WndProc(ref m);
            }
        }
    }
}
