using System;
using System.Drawing;
using System.Windows.Forms;

namespace Fluxform
{
    internal sealed partial class Portal
    {
        private bool blemishPickArmed;
        private Point blemishPickHover = new Point(-1, -1);
        private Point blemishClickMarker = new Point(-1, -1);
        private long blemishClickMarkerUntil;
        private bool blemishClickMarkerRemove;
        private long blemishOverlayPaints;
        private Label blemishTelemetryLabel;
        private Control blemishMasterNotice;
        private FluxButton blemishMarkButton, blemishClearButton;

        private void InitializeBlemishPicking()
        {
            preview.MouseMove += (s, e) => {
                if (!blemishPickArmed) return;
                blemishPickHover = e.Location;
                preview.Invalidate();
            };
            preview.MouseLeave += (s, e) => {
                blemishPickHover = new Point(-1, -1);
                if (blemishPickArmed) preview.Invalidate();
            };
            preview.MouseUp += BlemishPreviewMouseUp;
            preview.Paint += BlemishPreviewPaint;
        }

        private bool BlemishManualCapable()
        {
            // Mirrors the engine gate: marks drain only while the Makeup master
            // is on and blemish removal is in a manual-capable mode.
            return Profiles.GetBool(geometry, "cosmetrix_enabled") &&
                Profiles.GetBool(geometry, "complexion_blemish_enabled") &&
                Profiles.GetString(geometry, "complexion_blemish_mode") != "automatic";
        }

        private bool BlemishLiveFrameReady()
        {
            return engine != null && !synthetic && preview.Frame != null &&
                !preview.IsHeldFrame && !preview.IsPassthroughFrame &&
                System.Diagnostics.Stopwatch.GetTimestamp() < preview.FrameUntil;
        }

        private void SetBlemishPickArmed(bool armed)
        {
            blemishPickArmed = armed;
            preview.SplitDragEnabled = !armed;
            preview.Cursor = armed ? Cursors.Cross : Cursors.Default;
            if (!armed) blemishPickHover = new Point(-1, -1);
            preview.Invalidate();
            UpdateBlemishControlState();
        }

        private void UpdateBlemishControlState()
        {
            if (blemishPickArmed && (engine == null || synthetic || preview.Frame == null))
                SetBlemishPickArmed(false);
            bool live = BlemishLiveFrameReady();
            bool manual = BlemishManualCapable();
            if (blemishMarkButton != null && !blemishMarkButton.IsDisposed)
            {
                blemishMarkButton.Enabled = manual && live;
                blemishMarkButton.Text = blemishPickArmed ? "Exit mark mode" : "Mark blemishes";
                blemishMarkButton.Kind = blemishPickArmed ? FluxButtonKind.Accent : FluxButtonKind.Secondary;
                hints.SetToolTip(blemishMarkButton, !manual ? "Enable Makeup and blemish removal, and choose hybrid or manual mode." :
                    !live ? "Start a live verified transformation before marking blemishes." :
                    "Click a blemish in Studio to mark it. Right-click to remove the nearest mark.");
                blemishMarkButton.Invalidate();
            }
            if (blemishClearButton != null && !blemishClearButton.IsDisposed)
                blemishClearButton.Enabled = engine != null && !synthetic;
            if (blemishMasterNotice != null && !blemishMasterNotice.IsDisposed)
                blemishMasterNotice.Visible = !Profiles.GetBool(geometry, "cosmetrix_enabled");
        }

        private void BlemishPreviewMouseUp(object sender, MouseEventArgs e)
        {
            if (!blemishPickArmed || (e.Button != MouseButtons.Left && e.Button != MouseButtons.Right))
                return;
            if (!BlemishLiveFrameReady())
            {
                SetStatus("Blemish marking requires a live verified frame.", true);
                return;
            }
            double x, y;
            if (!preview.TryClientToFrame(e.Location, out x, out y))
                return;
            if (engine == null) return;
            blemishClickMarker = e.Location;
            blemishClickMarkerRemove = e.Button == MouseButtons.Right;
            blemishClickMarkerUntil = System.Diagnostics.Stopwatch.GetTimestamp() +
                System.Diagnostics.Stopwatch.Frequency * 900 / 1000;
            if (e.Button == MouseButtons.Left)
            {
                engine.SendBlemishAction("add", x, y);
                SetStatus("Manual blemish mark sent", false);
            }
            else
            {
                engine.SendBlemishAction("remove_nearest", x, y);
                SetStatus("Remove nearest blemish mark sent", false);
            }
            preview.Invalidate();
        }

        private float BlemishBrushClientRadius()
        {
            object value;
            double radius = 8.0;
            if (metrics != null && metrics.TryGetValue("dermatrix_brush_radius_px", out value) && value != null)
            {
                try { radius = Convert.ToDouble(value, System.Globalization.CultureInfo.InvariantCulture); }
                catch { radius = 8.0; }
            }
            if (double.IsNaN(radius) || double.IsInfinity(radius) || radius < 2.0) radius = 8.0;
            if (preview.Frame == null) return (float)Math.Min(80.0, radius);
            float scale = preview.NativeSize ? 1 : Math.Min((float)preview.Width / preview.Frame.Width,
                (float)preview.Height / preview.Frame.Height);
            return (float)Math.Max(3.0, Math.Min(90.0, radius * scale));
        }

        private void BlemishPreviewPaint(object sender, PaintEventArgs e)
        {
            if (!blemishPickArmed) return;
            blemishOverlayPaints++;
            var g = e.Graphics;
            g.SmoothingMode = System.Drawing.Drawing2D.SmoothingMode.AntiAlias;
            int panelWidth = Math.Min(570, preview.Width - 24);
            using (var brush = new SolidBrush(Color.FromArgb(178, 0, 0, 0)))
                g.FillRectangle(brush, 12, 12, panelWidth, 58);
            using (var brush = new SolidBrush(Ui.Cyan))
                g.DrawString("Blemish mark mode  •  ring shows brush size  •  left-click add  •  right-click remove  •  Esc exits",
                    Ui.MonoSmall, brush, 20, 20);
            using (var brush = new SolidBrush(Ui.Gold))
                g.DrawString(BlemishTelemetryText(), Ui.MonoSmall, brush, 20, 39);
            if (blemishPickHover.X >= 0)
            {
                float brushRadius = BlemishBrushClientRadius();
                int cross = Math.Max(23, (int)Math.Ceiling(brushRadius + 9.0f));
                using (var backing = new Pen(Color.FromArgb(220, 0, 0, 0), 4.2f))
                {
                    g.DrawEllipse(backing, blemishPickHover.X - brushRadius, blemishPickHover.Y - brushRadius,
                        brushRadius * 2, brushRadius * 2);
                    g.DrawLine(backing, blemishPickHover.X - cross, blemishPickHover.Y, blemishPickHover.X - 6, blemishPickHover.Y);
                    g.DrawLine(backing, blemishPickHover.X + 6, blemishPickHover.Y, blemishPickHover.X + cross, blemishPickHover.Y);
                    g.DrawLine(backing, blemishPickHover.X, blemishPickHover.Y - cross, blemishPickHover.X, blemishPickHover.Y - 6);
                    g.DrawLine(backing, blemishPickHover.X, blemishPickHover.Y + 6, blemishPickHover.X, blemishPickHover.Y + cross);
                }
                using (var pen = new Pen(Ui.Cyan, 1.8f))
                {
                    g.DrawEllipse(pen, blemishPickHover.X - brushRadius, blemishPickHover.Y - brushRadius,
                        brushRadius * 2, brushRadius * 2);
                    g.DrawEllipse(pen, blemishPickHover.X - 5, blemishPickHover.Y - 5, 10, 10);
                    g.DrawLine(pen, blemishPickHover.X - cross, blemishPickHover.Y, blemishPickHover.X - 6, blemishPickHover.Y);
                    g.DrawLine(pen, blemishPickHover.X + 6, blemishPickHover.Y, blemishPickHover.X + cross, blemishPickHover.Y);
                    g.DrawLine(pen, blemishPickHover.X, blemishPickHover.Y - cross, blemishPickHover.X, blemishPickHover.Y - 6);
                    g.DrawLine(pen, blemishPickHover.X, blemishPickHover.Y + 6, blemishPickHover.X, blemishPickHover.Y + cross);
                }
            }
            if (blemishClickMarker.X >= 0 && System.Diagnostics.Stopwatch.GetTimestamp() < blemishClickMarkerUntil)
            {
                Color color = blemishClickMarkerRemove ? Ui.Error : Ui.Gold;
                using (var backing = new Pen(Color.FromArgb(220, 0, 0, 0), 5.0f))
                    g.DrawEllipse(backing, blemishClickMarker.X - 19, blemishClickMarker.Y - 19, 38, 38);
                using (var pen = new Pen(color, 2.4f))
                    g.DrawEllipse(pen, blemishClickMarker.X - 19, blemishClickMarker.Y - 19, 38, 38);
            }
        }

        private void UpdateBlemishTelemetrySurface()
        {
            UpdateBlemishControlState();
            if (blemishTelemetryLabel == null || blemishTelemetryLabel.IsDisposed) return;
            blemishTelemetryLabel.Text = BlemishTelemetryText();
        }

        private string BlemishTelemetryText()
        {
            if (metrics == null) return "Start the camera to mark blemishes.";
            object manual, auto, action, inpainted;
            string manualText = metrics.TryGetValue("dermatrix_manual_targets", out manual) && manual != null ?
                Convert.ToString(manual, System.Globalization.CultureInfo.InvariantCulture) : "0";
            string autoText = metrics.TryGetValue("dermatrix_auto_targets", out auto) && auto != null ?
                Convert.ToString(auto, System.Globalization.CultureInfo.InvariantCulture) : "0";
            string inpaintedText = metrics.TryGetValue("dermatrix_manual_inpainted", out inpainted) && inpainted != null ?
                Convert.ToString(inpainted, System.Globalization.CultureInfo.InvariantCulture) : "0";
            string actionText = metrics.TryGetValue("dermatrix_last_action", out action) && action != null ?
                Convert.ToString(action, System.Globalization.CultureInfo.InvariantCulture) : "No clicks yet";
            return "Manual " + manualText + "  ·  Auto " + autoText +
                "  ·  Painting " + inpaintedText + "  •  " + actionText;
        }

        private void AddBlemishManualControls()
        {
            var section = new FluxSection("Manual marks") { Width = Math.Max(250, RowWidth - 4),
                Margin = new Padding(0, 0, 0, 7), Expanded = true };
            bool live = BlemishLiveFrameReady();
            bool manual = BlemishManualCapable();
            var gateRow = new Panel { Width = section.Width - 8, Height = Ui.S(32),
                Margin = new Padding(0, 0, 0, 6), BackColor = Ui.Carbon };
            var gateJump = new FluxButton { Text = "Open Makeup", Icon = FluxIcon.Makeup,
                Kind = FluxButtonKind.Ghost, Width = Ui.S(118), Height = Ui.S(24),
                BackColor = Ui.Obsidian, AccessibleName = "Open the Makeup tab" };
            gateJump.Click += (s, e) => Navigate("Makeup");
            gateJump.Top = (gateRow.Height - gateJump.Height) / 2;
            var gateLabel = new Label { Text = "Makeup is off.",
                Font = Ui.Small, ForeColor = Ui.Gold, UseMnemonic = false,
                Location = new Point(Ui.S(8), 0), Height = Ui.S(32), Width = gateRow.Width - gateJump.Width - Ui.S(18),
                TextAlign = ContentAlignment.MiddleLeft };
            hints.SetToolTip(gateJump, "Blemish removal renders inside the Makeup pipeline; the Makeup master enables it.");
            hints.SetToolTip(gateLabel, "Enable the Makeup master under Edit look › Makeup to use blemish removal.");
            Action arrangeGate = () => {
                gateJump.Left = gateRow.Width - gateJump.Width - Ui.S(6);
                gateLabel.Width = Math.Max(1, gateJump.Left - Ui.S(12));
            };
            gateRow.Resize += (s, e) => arrangeGate();
            arrangeGate();
            gateRow.Controls.Add(gateLabel);
            gateRow.Controls.Add(gateJump);
            blemishMasterNotice = gateRow;
            section.Body.Controls.Add(gateRow);
            var mark = new FluxButton { Text = blemishPickArmed ? "Exit mark mode" : "Mark blemishes",
                Icon = FluxIcon.Studio, Kind = blemishPickArmed ? FluxButtonKind.Accent : FluxButtonKind.Secondary,
                Width = Ui.S(160), Height = Ui.S(32), Margin = Padding.Empty, BackColor = Ui.Obsidian,
                Enabled = manual && live, AccessibleName = "Mark blemishes on live preview" };
            hints.SetToolTip(mark, !manual ? "Enable blemish removal and choose hybrid or manual mode." :
                !live ? "Start a live verified transformation before marking blemishes." :
                "Click a blemish in Studio to mark it. Right-click to remove the nearest mark.");
            mark.Click += (s, e) => SetBlemishPickArmed(!blemishPickArmed);
            var clear = new FluxButton { Text = "Clear marks", Icon = FluxIcon.Reset,
                Kind = FluxButtonKind.Ghost, Width = Ui.S(132), Height = Ui.S(32),
                Margin = Padding.Empty, BackColor = Ui.Obsidian,
                Enabled = engine != null && !synthetic, AccessibleName = "Clear manual blemish marks" };
            hints.SetToolTip(clear, "Delete every machine-local manual blemish target. Automatic detection state is not exported or persisted.");
            clear.Click += (s, e) => {
                if (engine != null)
                {
                    engine.SendBlemishAction("clear_manual");
                    SetStatus("Clear manual blemish marks sent", false);
                }
            };
            blemishMarkButton = mark;
            blemishClearButton = clear;
            var actions = new FlowLayoutPanel { Width = section.Width - Ui.S(8), BackColor = Ui.Obsidian,
                WrapContents = true, Margin = new Padding(0, 0, 0, Ui.S(4)) };
            actions.Controls.AddRange(new Control[] { mark, clear });
            var note = new Label { Text = BlemishTelemetryText(), Font = Ui.Small, ForeColor = Ui.Muted,
                AutoSize = true, Margin = new Padding(Ui.S(6)), UseMnemonic = false };
            blemishTelemetryLabel = note;
            var privacy = new Label { Text = "Marks stay on this device, separate for each identity. Exports omit them.",
                Font = Ui.Small, ForeColor = Ui.Muted, AutoSize = true, Margin = new Padding(Ui.S(6)), UseMnemonic = false };
            hints.SetToolTip(privacy, "Unsaved looks share one set of marks. Automatic removal avoids freckles and beauty marks.");
            Action arrange = () => {
                actions.Height = mark.Height * (actions.Width < mark.Width + clear.Width ? 2 : 1);
                note.MaximumSize = privacy.MaximumSize = new Size(Math.Max(1, actions.Width - Ui.S(12)), 0);
            };
            actions.Resize += (s, e) => arrange();
            arrange();
            section.Body.Controls.AddRange(new Control[] { actions, note, privacy });
            right.Controls.Add(section);
            UpdateBlemishControlState();
        }
    }
}
