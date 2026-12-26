using System;
using System.Collections.Generic;
using System.Diagnostics;
using System.Drawing;
using System.Drawing.Drawing2D;
using System.Globalization;
using System.IO;
using System.Linq;
using System.Windows.Forms;

namespace Fluxform
{
    // PRISMATIX IV Studio: the live image owns the window, "Your look" sits
    // beside it, camera and output actions sit below.
    //
    // Session presentation precedence (highest first).  Every surface — the
    // preview chip, the standby viewport, the header indicator and action
    // availability — is derived from this one evaluation:
    //   1. Fault        engine == null and the last session ended with an error
    //   2. Standby      engine == null (prerequisites named in order: runtime,
    //                   camera, face source; otherwise "Camera off · ready")
    //   3. Cut          privacy cut: output black and voice silenced, preview alive
    //   4. Starting     engine running, no verified frame yet in this session
    //   5. Switching    identity transition veil active
    //   6. Applying     strict apply barrier or camera-comparison boundary in flight
    //   7. Waiting      worker reports the camera is reconnecting / stale
    //   8. ManualCamera fresh operator-held unmodified-camera comparison frame
    //   9. Live         fresh, verified transformed frame (demo labelled)
    //  10. Passthrough  Live Camera policy or zero-face adaptive camera frame
    //  11. Holding      verified frame held under the output policy
    //  12. Blocked      no face / identity rejected / neutral look
    // Only the current Engine instance is ever polled; Stop() detaches the
    // previous instance before disposal, so late packets from an earlier
    // session cannot reach this presenter.
    internal sealed partial class Portal
    {
        private const int DirectorCueCount = 8;
        private PrismPanel lookPanel, studioBar;
        private FluxLabel lookSheetTitle;
        private Panel previewHeader, previewBody;
        private PrismPanel cueDeck;
        private CueDeckTitlePlate cueDeckTitle;
        private FluxButton cueDeckToggle;
        private bool directorCuesExpanded;
        private readonly CueTile[] cueTiles = new CueTile[DirectorCueCount];
        private readonly string[] directorCueIds = new string[DirectorCueCount];
        private List<IdentityLibraryEntry> directorEntriesCache;
        private string directorEntriesSignature = "";
        private StatusChip previewChip;
        private FluxButton fitButton, splitCompareButton;
        private FlowLayoutPanel standbyActions;
        private IdentityPlate identityPlate;
        private LookPillar faceRow, refineRow, makeupRow;
        private FluxButton editLookButton;
        private PrismSelect cameraSelect;
        private FluxButton outputButton, outputMenuButton, sessionButton, lookButton, lookClose, lookCollapse;
        private StudioMetricReadout captureMetric, transformMetric;
        private PrivacyCutControl privacyCutControl;
        private VoiceStudioStrip voiceStrip;
        private FluxScrollView lookScroll;
        private FluxLabel faceSourceHeading;
        private bool lookInspectorCollapsed;
        private bool voiceStripShown;
        private Label studioMeta;
        private TransformPaceAssessment transformPace;
        private Pen metaPen;
        private Pen EdgePen() { return metaPen ?? (metaPen = new Pen(Prism.Edge)); }
        private string presentationKey;
        private bool sessionDegraded;
        private string presentedDestination;
        private bool presentedVoice, presentedStrip, presentedStop, presentedVoiceMuted;
        private SessionFault lastSessionFault;
        private bool faultDetailsOpen;
        private int sessionSerial;
        private bool sessionHadFrame;
        private bool updatingLookToggles;
        private long waitingSince;
        private bool manualCameraBypass;
        private bool splitCompareArmed;
        private double splitComparePosition = .5;
        private ToolStripMenuItem splitCompareItem;

        private sealed class SessionFault
        {
            public string Message, Device;
            public int Serial;
        }

        private enum SessionPhase { Fault, Standby, Starting, Switching, Applying, Waiting, Live, Holding, Passthrough, ManualCamera, Blocked, Cut }

        private sealed class SessionView
        {
            public SessionPhase Phase;
            public StudioChecks? Checks;
            public string Chip = "", Title = "", Detail = "", Context = "";
            public PrismTone Tone;
            public FluxIcon Icon = FluxIcon.Studio;
            public readonly List<KeyValuePair<string, Action>> Actions = new List<KeyValuePair<string, Action>>();
            public string Key()
            {
                if (Phase == SessionPhase.Live) return Chip;
                return Phase + "|" + Chip + "|" + Title + "|" + Detail + "|" + Context + "|" + Tone + "|" + Checks + "|" +
                    string.Join(",", Actions.Select(a => a.Key).ToArray());
            }
        }

        // Compact header plate inside the expanded FLUX//DIRECTOR rail.  It is
        // owner-drawn so the title can sit in the panel material rather than
        // on a rectangular label patch, and the eight-slot ledger remains
        // visible even when every cue is empty.
        private sealed class CueDeckTitlePlate : Button
        {
            public int AssignedCount;
            public int AssignedMask;
            public int ActiveSlot;

            public CueDeckTitlePlate()
            {
                SetStyle(ControlStyles.UserPaint | ControlStyles.AllPaintingInWmPaint |
                    ControlStyles.OptimizedDoubleBuffer | ControlStyles.ResizeRedraw, true);
                BackColor = Prism.Panel;
                FlatStyle = FlatStyle.Flat;
                FlatAppearance.BorderSize = 0;
                Cursor = Cursors.Hand;
                AccessibleRole = AccessibleRole.PushButton;
                AccessibleDescription = "Collapse the director cue rail and return its space to the preview.";
            }

            protected override void OnPaint(PaintEventArgs e)
            {
                var g = e.Graphics;
                var material = Parent as PrismPanel;
                if (material != null) material.PaintBackdrop(g, this);
                else using (var brush = new SolidBrush(BackColor)) g.FillRectangle(brush, ClientRectangle);
                g.SmoothingMode = SmoothingMode.AntiAlias;
                int icon = Ui.S(12);
                FluxIcons.Draw(g, FluxIcon.ChevronDown, new Rectangle(0, (Height - icon) / 2, icon, icon), Ui.Muted, Math.Max(1.2f, Ui.S(1.2f)));
                var textRect = new Rectangle(icon + Ui.S(7), 0, Math.Max(8, Width - icon - Ui.S(7)), Height);
                TextRenderer.DrawText(g, "DIRECTOR", Ui.SmallStrong, textRect,
                    SystemInformation.HighContrast ? SystemColors.ControlText : Ui.Muted,
                    TextFormatFlags.Left | TextFormatFlags.VerticalCenter | TextFormatFlags.NoPrefix);
                if (Focused && ShowFocusCues) ControlPaint.DrawFocusRectangle(g, ClientRectangle);
                AccessibleName = "Collapse director cues, " + AssignedCount.ToString(CultureInfo.InvariantCulture) +
                    " of " + DirectorCueCount.ToString(CultureInfo.InvariantCulture) + " assigned" +
                    (ActiveSlot > 0 ? ", cue " + ActiveSlot.ToString(CultureInfo.InvariantCulture) + " active" : "");
            }
        }

        // ---------------- construction ----------------

        private void BuildPreviewCard()
        {
            previewCard = new PrismPanel { Matte = true, Radius = Ui.S(14), Seed = 41, Padding = new Padding(Ui.S(10), Ui.S(6), Ui.S(10), Ui.S(10)) };
            previewHeader = new Panel { Dock = DockStyle.Top, Height = Ui.S(44), BackColor = Prism.Panel };
            previewChip = new StatusChip { BackColor = Prism.Panel, Font = Ui.BodyStrong, Framed = false, AccessibleName = "Camera state" };
            previewChip.Set("Camera off", PrismTone.Idle);
            previewTitle = new Label { Text = "LIVE TRANSFORM", Font = Ui.SmallStrong, ForeColor = Ui.Cyan, BackColor = Prism.Panel,
                AutoSize = false, TextAlign = ContentAlignment.MiddleLeft, UseMnemonic = false, Visible = false };
            previewTitle.TextChanged += (s, e) => { previewTitle.Visible = false; LayoutPreviewHeader(); };
            previewMeta = new Label { Text = "Fit to frame", Font = Ui.Small, ForeColor = Ui.Muted, BackColor = Prism.Panel,
                AutoSize = false, TextAlign = ContentAlignment.MiddleRight, UseMnemonic = false, AutoEllipsis = true };
            splitCompareButton = new FluxButton { Pill = true, Icon = FluxIcon.Split, IconOnly = true, Kind = FluxButtonKind.Secondary,
                BackColor = Prism.Panel, Enabled = false, AccessibleName = "Split raw and transformed preview" };
            splitCompareButton.Click += (s, e) => ToggleSplitCompare();
            hints.SetToolTip(splitCompareButton, "Compare synchronized raw input and transformed output side by side. Drag the vertical divider in the preview; the clean output shows the same split without a divider.");
            screenshotButton = new FluxButton { Pill = true, Icon = FluxIcon.Camera, IconOnly = true, Kind = FluxButtonKind.Secondary,
                BackColor = Prism.Panel, AccessibleName = "Save screenshot (Ctrl+Shift+S)" };
            screenshotButton.Click += (s, e) => SaveLiveScreenshot();
            hints.SetToolTip(screenshotButton, "Save the current transformed frame at full resolution as a PNG (Ctrl+Shift+S). Overlays are never included.");
            fitButton = new FluxButton { Pill = true, Icon = FluxIcon.Fullscreen, IconOnly = true, Kind = FluxButtonKind.Secondary,
                BackColor = Prism.Panel, AccessibleName = "Switch preview between fit and native size" };
            fitButton.Click += (s, e) => { preview.NativeSize = !preview.NativeSize; preview.Invalidate(); RefreshContextChips(); };
            hints.SetToolTip(fitButton, "Fit shows the whole frame; native size shows 1:1 pixels. Neither changes the clean output.");
            previewHeader.Controls.Add(previewChip);
            previewHeader.Controls.Add(previewTitle);
            previewHeader.Controls.Add(previewMeta);
            previewHeader.Controls.Add(splitCompareButton);
            previewHeader.Controls.Add(screenshotButton);
            previewHeader.Controls.Add(fitButton);
            previewHeader.Resize += (s, e) => LayoutPreviewHeader();

            previewBody = new FluxPanel { Dock = DockStyle.Fill, BackColor = Ui.Ink, Margin = new Padding(0), Padding = new Padding(1) };
            previewBody.Paint += PaintViewportChrome;
            // VideoSurface remains the sole owner of media frames; SpectrixSurface
            // is editor-only anatomy shown in the same chrome when offline
            // Refinement inspection is eligible.
            spectrixSurface = new SpectrixSurface { Dock = DockStyle.Fill, BackColor = Ui.Obsidian,
                Visible = false, AccessibleName = "Anatomy anatomical inspection viewport" };
            standbyActions = new FlowLayoutPanel { AutoSize = true, AutoSizeMode = AutoSizeMode.GrowAndShrink, BackColor = Ui.Ink,
                WrapContents = false, FlowDirection = FlowDirection.LeftToRight, Visible = false, Margin = new Padding(0) };
            previewBody.Controls.Add(standbyActions);
            previewBody.Controls.Add(preview);
            previewBody.Controls.Add(spectrixSurface);
            previewBody.Resize += (s, e) => PlaceStandbyActions();
            standbyActions.SizeChanged += (s, e) => PlaceStandbyActions();
            preview.VisibleChanged += (s, e) => {
                RefreshSessionPresentation();
                SyncStandbyActions();
            };
            preview.SplitPositionChanged += position => {
                splitComparePosition = position;
                if (output != null) output.SetSplitPosition(position);
            };
            preview.MouseUp += (s, e) => {
                if (e.Button == MouseButtons.Left && preview.SplitDragInProgress)
                {
                    splitComparePosition = preview.SplitPosition;
                    Remember();
                }
            };
            InitializeBlemishPicking();
            previewCard.Controls.Add(previewBody);
            previewCard.Controls.Add(previewHeader);
            body.Controls.Add(previewCard);
        }

        private void LayoutPreviewHeader()
        {
            if (previewHeader == null) return;
            int h = previewHeader.Height, b = Ui.S(34);
            int right = previewHeader.Width - Ui.S(8);
            bool actions = engine != null || !SpectrixViewportActive;
            fitButton.Visible = screenshotButton.Visible = splitCompareButton.Visible = actions;
            fitButton.SetBounds(right - b, (h - b) / 2, b, b);
            screenshotButton.SetBounds(fitButton.Left - b - Ui.S(6), (h - b) / 2, b, b);
            splitCompareButton.SetBounds(screenshotButton.Left - b - Ui.S(6), (h - b) / 2, b, b);
            int chipW = Math.Min(previewHeader.Width / 2, previewChip.PreferredWidthFor(previewChip.Text));
            previewChip.SetBounds(Ui.S(6), (h - Ui.S(30)) / 2, chipW, Ui.S(30));
            int x = previewChip.Right + Ui.S(12);
            if (previewTitle.Visible)
            {
                previewTitle.SetBounds(x, 0, Ui.S(130), h);
                x = previewTitle.Right + Ui.S(6);
            }
            previewMeta.SetBounds(x, 0, Math.Max(10, (actions ? splitCompareButton.Left : right) - Ui.S(10) - x), h);
        }

        private void PaintViewportChrome(object sender, PaintEventArgs e)
        {
            var g = e.Graphics;
            g.SmoothingMode = SmoothingMode.AntiAlias;
            var outer = new Rectangle(0, 0, previewBody.Width - 1, previewBody.Height - 1);
            using (var pen = new Pen(Ui.Blend(Prism.Edge, Ui.Ink, .12), 1))
                g.DrawRectangle(pen, outer);
            using (var pen = new Pen(Ui.WithAlpha(Ui.Spectral, 18), 1))
                g.DrawLine(pen, 1, 1, outer.Right - 1, 1);
            using (var pen = new Pen(Ui.WithAlpha(Ui.Corruption, 24), 1))
                g.DrawLine(pen, 1, outer.Bottom - 1, outer.Right - 1, outer.Bottom - 1);
            using (var brush = new LinearGradientBrush(new Rectangle(0, 0, Math.Max(2, previewBody.Width), 2),
                Color.FromArgb(0, Ui.Cyan), Color.FromArgb(0, Ui.Cyan), 0f))
            {
                brush.InterpolationColors = new ColorBlend(3) {
                    Colors = new[] { Color.FromArgb(0, Ui.Cyan), Color.FromArgb(34, Ui.Cyan), Color.FromArgb(0, Ui.Cyan) },
                    Positions = new[] { 0f, .5f, 1f } };
                g.FillRectangle(brush, 0, 0, Math.Max(2, previewBody.Width), 1);
            }
        }

        private void SyncStandbyActions()
        {
            if (standbyActions == null || standbyActions.IsDisposed) return;
            // Effective visibility is false during construction and while other
            // destinations own the viewport. Reconcile even for identical copy.
            bool show = standbyActions.Controls.Count > 0 && preview.Visible;
            standbyActions.Visible = show;
            if (show) standbyActions.BringToFront();
            PlaceStandbyActions();
        }

        private void PlaceStandbyActions()
        {
            if (standbyActions == null || previewBody == null) return;
            preview.StandbyActionHeight = standbyActions.Controls.Count == 0 ? 0 : standbyActions.Height;
            standbyActions.Location = new Point(Math.Max(0, (previewBody.Width - standbyActions.Width) / 2),
                preview.Top + preview.StandbyActionTop);
        }

        private void BuildDirectorPanel()
        {
            cueDeck = new PrismPanel { Seed = 71, Radius = Ui.S(12), AccessibleName = "Studio cue deck" };
            cueDeckTitle = new CueDeckTitlePlate { Text = "DIRECTOR" };
            cueDeckTitle.Click += (s, e) => SetDirectorCuesExpanded(false);
            hints.SetToolTip(cueDeckTitle, "Collapse director cues. Assigned cues remain live while the rail is hidden.");
            cueDeck.Controls.Add(cueDeckTitle);
            for (int cueIndex = 0; cueIndex < DirectorCueCount; cueIndex++)
            {
                int localSlot = cueIndex;
                var tile = new CueTile { BackColor = Prism.Panel };
                tile.Activated += (s, e) => ActivateDirectorCue(localSlot);
                tile.MenuRequested += (s, e) => ShowDirectorCueMenu(localSlot, tile);
                hints.SetToolTip(tile, "Right-click to assign a saved identity. Cues use the same verified switch as Identities.");
                cueTiles[cueIndex] = tile;
                cueDeck.Controls.Add(tile);
            }
            cueDeck.Resize += (s, e) => LayoutCueDeck();
            body.Controls.Add(cueDeck);
        }

        private void BuildVoiceStrip()
        {
            voiceStrip = new VoiceStudioStrip { AccessibleName = "Voice status. Opens Voice." };
            voiceStrip.OpenVoiceRequested += (s, e) => GoDestination(DestVoice);
            voiceStrip.MuteRequested += (s, e) => ToggleVoiceOutputMute();
            hints.SetToolTip(voiceStrip, "Current operator voice session. Activate to open Voice.");
            hints.SetToolTip(voiceStrip.MuteButton, "Mute or unmute program voice output through the same path as Voice. Privacy cut silence cannot be released here.");
            body.Controls.Add(voiceStrip);
        }

        private string VoiceStripModelName()
        {
            if (string.IsNullOrEmpty(voiceModelPath)) return "";
            int index = VoiceModelIndex(voiceModelPath);
            if (index >= 0)
            {
                var entry = voiceModelHistory[index];
                if (!string.IsNullOrEmpty(entry.Nickname)) return entry.Nickname;
                return entry.Stem;
            }
            string stem = Path.GetFileNameWithoutExtension(voiceModelPath);
            return string.IsNullOrEmpty(stem) ? "" : stem;
        }

        private sealed class VoiceStripFacts
        {
            public bool AudioStarted, Synthetic, PrepBusy, HostRunning, OutputMute, PrivacyCut;
            public string ResonantMode = "", Model = "";
            public VoxtrixHost.Telemetry Telemetry;
            public DateTime UtcNow = DateTime.UtcNow;
        }

        // Derive the Studio voice row from operator intent plus the existing
        // telemetry object.  Prewarm/background preparation is deliberately not
        // sufficient: the row represents a requested operator audio session.
        private bool BuildVoiceStripPresentation(out VoiceStudioStrip.Presentation presentation)
        {
            var facts = new VoiceStripFacts {
                AudioStarted = voiceAudioStarted,
                Synthetic = voiceSynthetic,
                PrepBusy = voicePrepBusy,
                HostRunning = voxtrix != null && voxtrix.IsRunning,
                OutputMute = voiceOutputMute,
                PrivacyCut = privacyCut,
                ResonantMode = voiceResonantMode,
                Model = VoiceStripModelName(),
                Telemetry = voiceTelemetry,
                UtcNow = DateTime.UtcNow
            };
            return BuildVoiceStripPresentation(facts, out presentation);
        }

        private static bool BuildVoiceStripPresentation(VoiceStripFacts facts, out VoiceStudioStrip.Presentation presentation)
        {
            presentation = null;
            // Synthetic test audio is harness/developer infrastructure, not an
            // operator voice session.  It must not reserve Studio space even
            // while the native host is exercising the same lifecycle.
            // Runtime preparation also exercises a synthetic worker session,
            // but it is background maintenance rather than an operator audio
            // session.  Prewarm never reaches StartAudio; preparation does,
            // so its explicit busy state is part of the visibility boundary.
            if (!facts.AudioStarted || facts.Synthetic || facts.PrepBusy) return false;
            bool hostRunning = facts.HostRunning;
            var t = facts.Telemetry;
            bool telemetryFresh = t != null && (facts.UtcNow - t.ReceivedUtc).TotalSeconds <= 2.0;
            bool running = hostRunning && t != null && t.Running;
            bool failed = !hostRunning || t != null && (t.EngineState == "Failed" || !string.IsNullOrEmpty(t.EngineError) || t.NeuralState == "failed");
            bool acoustic = facts.ResonantMode == "acoustic";
            bool conversionReady = running && !acoustic && t.NeuralActive && t.NeuralState == "ready";
            bool effectiveMute = facts.OutputMute || facts.PrivacyCut || (running && t.OutputMute);
            bool ambientArmed = running && telemetryFresh && t.AmbientEnabled;
            bool ambientOpen = ambientArmed && t.AmbientOpen && !effectiveMute;

            var view = new VoiceStudioStrip.Presentation();
            view.Failure = failed;
            view.Stale = !failed && !telemetryFresh && running;
            view.Muted = facts.OutputMute || (!facts.PrivacyCut && running && t.OutputMute);
            view.PrivacyCut = facts.PrivacyCut;
            view.AmbientOpen = ambientOpen;
            view.AmbientArmed = ambientArmed;
            view.Model = facts.Model;
            view.InputAvailable = running && telemetryFresh;
            view.OutputAvailable = running && telemetryFresh && (acoustic || conversionReady) && !effectiveMute;
            if (view.InputAvailable)
            {
                view.InputDb = t.InputRmsDb;
                view.InputPeakDb = t.InputPeakDb;
            }
            if (view.OutputAvailable)
            {
                view.OutputDb = t.OutputRmsDb;
                view.OutputPeakDb = t.OutputPeakDb;
            }
            if (running && telemetryFresh && t.VoiceLatencyMs >= 0) view.LatencyMs = t.VoiceLatencyMs;

            if (!hostRunning) view.Status = "Voice host disconnected — silent";
            else if (failed) view.Status = "Voice failed — output silent";
            else if (facts.PrivacyCut) view.Status = ambientArmed ? "Privacy cut — room audio suppressed" : "Privacy cut — voice silent";
            else if (effectiveMute) view.Status = ambientArmed ? "Muted — room audio suppressed" : "Muted — output silent";
            else if (ambientOpen) view.Status = "Real room audio passing";
            else if (!running)
            {
                view.Status = facts.AudioStarted ? "Starting — output silent" : "Voice stopped";
                view.Stale = false;
            }
            else if (view.Stale) view.Status = "Voice telemetry stale";
            else if (acoustic) view.Status = ambientArmed ? "Acoustic processing — ambient armed" : "Acoustic processing";
            else if (conversionReady) view.Status = ambientArmed ? "Voice converting — ambient armed" : "Voice converting";
            else if (t.NeuralLoadStep > 0)
                view.Status = "Loading voice " + t.NeuralLoadStep.ToString(CultureInfo.InvariantCulture) + "/" +
                    Math.Max(1, t.NeuralLoadSteps).ToString(CultureInfo.InvariantCulture) + " — silent";
            else view.Status = "Loading voice — output silent";

            presentation = view;
            return true;
        }

        // Telemetry ticks update the presenter in place.  Layout is structural
        // only: visibility changes reflow the Studio; level changes never do.
        private void RefreshVoiceStrip()
        {
            if (voiceStrip == null || voiceStrip.IsDisposed) return;
            VoiceStudioStrip.Presentation presentation;
            bool show = BuildVoiceStripPresentation(out presentation);
            if (show) voiceStrip.SetPresentation(presentation);
            if (show != voiceStripShown)
            {
                voiceStripShown = show;
                LayoutShell();
            }
            else if (show) voiceStrip.Invalidate();
        }

        // Reference-height density for the inspector.  The generated art is a
        // 640 px-tall composition; at 990 px the same visual relationships need
        // taller rows and gaps rather than a dead middle.  Density is measured
        // in logical pixels so physical DPI and FLUXFORM_UI_SCALE do not double
        // the effect.  Short windows clamp instead of shrinking below usable
        // hit areas, and FluxScrollView owns any remaining overflow.
        private float LookInspectorDensity()
        {
            if (lookPanel == null || lookPanel.Height <= 0 || Ui.Scale <= 0) return 1f;
            float logicalHeight = lookPanel.Height / Ui.Scale;
            // Keep inspector modules crisp and scan-readable instead of inflating
            // rows into hollow capsules on tall monitors; spare height rests calmly
            // above Edit look.
            return Math.Max(.90f, Math.Min(1.12f, logicalHeight / 560f));
        }

        // Render the edge as one opaque frame. Blending directly onto sibling
        // windows let their independent repaints erase or compound the fade.
        private sealed class LookScrollFade : Control
        {
            private readonly FluxScrollView view;

            [System.Runtime.InteropServices.DllImport("gdi32.dll")]
            private static extern bool SetViewportOrgEx(IntPtr dc, int x, int y, out Point previous);

            public LookScrollFade(FluxScrollView view)
            {
                this.view = view;
                TabStop = false;
                SetStyle(ControlStyles.UserPaint | ControlStyles.ResizeRedraw |
                    ControlStyles.Opaque | ControlStyles.AllPaintingInWmPaint |
                    ControlStyles.OptimizedDoubleBuffer, true);
                view.Content.LocationChanged += RefreshEdge;
                view.Content.SizeChanged += RefreshEdge;
                view.Content.Layout += RefreshEdge;
                view.Resize += RefreshEdge;
                WatchRows(view.Content);
            }

            private void WatchRows(Control row)
            {
                row.Invalidated -= RowInvalidated;
                row.Invalidated += RowInvalidated;
                row.ControlAdded -= RowAdded;
                row.ControlAdded += RowAdded;
                foreach (Control child in row.Controls) WatchRows(child);
            }

            private void RowAdded(object sender, ControlEventArgs e)
            {
                WatchRows(e.Control);
            }

            private void RowInvalidated(object sender, InvalidateEventArgs e)
            {
                if (!Visible || IsDisposed) return;
                Rectangle area = e.InvalidRect;
                Control row = (Control)sender;
                while (row != null && row != view)
                {
                    area.Offset(row.Location);
                    row = row.Parent;
                }
                if (row == view && Bounds.IntersectsWith(area)) Invalidate();
            }

            private void RefreshEdge(object sender, EventArgs e)
            {
                Visible = !Prism.HighContrast && view.Content.Bottom + 8 > view.Height;
                if (Visible) Invalidate();
            }

            protected override void WndProc(ref Message m)
            {
                if (m.Msg == 0x84) { m.Result = new IntPtr(-1); return; } // HTTRANSPARENT
                base.WndProc(ref m);
            }

            protected override void OnPaintBackground(PaintEventArgs e) { }

            protected override void OnPaint(PaintEventArgs e)
            {
                int remaining = view.Content.Bottom - view.Height + 8;
                if (Width <= 0 || Height <= 0) return;
                // WM_PRINT draws only into this control's back buffer. Shift the
                // origin so the visible strip lines up with the real controls.
                const int wmPrint = 0x0317;
                const int printFlags = 0x02 | 0x04 | 0x08 | 0x10; // nonclient, client, erase, children
                IntPtr dc = e.Graphics.GetHdc();
                try
                {
                    Point previous;
                    SetViewportOrgEx(dc, view.Content.Left - Left, view.Content.Top - Top, out previous);
                    try { SendMessage(view.Content.Handle, wmPrint, dc, (IntPtr)printFlags); }
                    finally { SetViewportOrgEx(dc, previous.X, previous.Y, out previous); }
                }
                finally { e.Graphics.ReleaseHdc(dc); }
                if (remaining <= 0 || Prism.HighContrast) return;
                int alpha = Math.Min(255, 255 * remaining / Math.Max(1, Height / 2));
                // The lower titanium finish is darker than its base swatch.
                Color finish = Color.FromArgb(11, 10, 20);
                using (var fade = new LinearGradientBrush(ClientRectangle,
                    Color.FromArgb(0, finish), Color.FromArgb(alpha, finish), 90f))
                {
                    fade.Blend = new Blend {
                        Positions = new[] { 0f, .18f, .38f, .62f, 1f },
                        Factors = new[] { 0f, .13f, .64f, .99f, 1f }
                    };
                    e.Graphics.FillRectangle(fade, ClientRectangle);
                }
            }
        }

        private LookScrollFade lookFade;

        private void BuildLookPanel()
        {
            Color lookTone = Materials.BaseTone(MaterialKind.BrushedPanel);
            lookPanel = new PrismPanel { CompositeChildren = true, Seed = 67, BackColor = lookTone, Radius = Ui.S(14),
                Material = MaterialKind.BrushedPanel };
            var title = new FluxLabel { Text = "Your look", Font = Prism.Display, ForeColor = Prism.Text, BackColor = lookTone,
                TextAlign = ContentAlignment.MiddleLeft, Anchor = AnchorStyles.None, AutoSize = false };
            lookSheetTitle = title;
            lookClose = new FluxButton { Text = "Close", Kind = FluxButtonKind.Ghost, BackColor = lookTone,
                AccessibleName = "Close your look", Visible = false, Anchor = AnchorStyles.None };
            lookClose.Click += (s, e) => { if (sheetOpen) ToggleSheet(); };
            hints.SetToolTip(lookClose, "Close this sheet. Nothing is saved or discarded; the session keeps the current look.");
            lookCollapse = new FluxButton { Icon = FluxIcon.Collapse, IconOnly = true, Kind = FluxButtonKind.Ghost,
                IconSize = 15, BackColor = lookTone, AccessibleName = "Hide your look panel (Ctrl+Shift+L)", Visible = false, Anchor = AnchorStyles.None };
            lookCollapse.Click += (s, e) => SetLookInspectorCollapsed(true);
            hints.SetToolTip(lookCollapse, "Hide Your look for this UI session. The footer Look button or Ctrl+Shift+L brings it back; no session setting changes.");

            lookScroll = new FluxScrollView { BackColor = lookTone, InheritBackdrop = true };
            lookScroll.Content.BackColor = lookTone;
            lookFade = new LookScrollFade(lookScroll);
            lookScroll.Controls.Add(lookFade);
            lookFade.BringToFront();
            identityPlate = new IdentityPlate { AccessibleName = "Active identity", BackColor = lookTone };
            identityPlate.Activated += (s, e) => ShowIdentityMenu(identityPlate, new Point(0, identityPlate.Height));
            hints.SetToolTip(identityPlate, "Switch or save a look. Manage saved looks in Identities.");
            faceSourceHeading = new FluxLabel { Text = "Face source", Font = Ui.SmallStrong, ForeColor = Ui.Muted,
                BackColor = lookTone, TextAlign = ContentAlignment.MiddleLeft, AutoSize = false };
            faceRow = new LookPillar(false, LookPillarKind.FaceSource) { Icon = FluxIcon.Avatars, BackColor = lookTone };
            faceRow.Activated += (s, e) => Navigate("Avatars");
            hints.SetToolTip(faceRow, "Change the replacement image in Edit look › Face source.");
            refineRow = new LookPillar(true, LookPillarKind.Refinement) { Icon = FluxIcon.Refinement, BackColor = lookTone };
            refineRow.Activated += (s, e) => Navigate("Refinement");
            refineRow.Toggle.AccessibleName = "Refinement on or off";
            refineRow.Toggle.CheckedChanged += (s, e) => {
                if (updatingLookToggles) return;
                // One honest switch for every refinement pass: NEOTRIX geometry
                // and post-swap refinement share a master state from the user's
                // point of view, so both registry masters move together as one
                // atomic undoable edit.
                SetRefinementMasterEnabled(refineRow.Toggle.Checked);
            };
            hints.SetToolTip(refineRow.Toggle, "Turn all shape, eye, lip and skin refinement on or off. Your values are kept.");
            hints.SetToolTip(refineRow, "Adjust facial features and skin in Edit look › Refinement.");
            makeupRow = new LookPillar(true, LookPillarKind.Makeup) { Icon = FluxIcon.Makeup, BackColor = lookTone };
            makeupRow.Activated += (s, e) => Navigate("Makeup");
            makeupRow.Toggle.AccessibleName = "Makeup on or off";
            makeupRow.Toggle.CheckedChanged += (s, e) => {
                if (updatingLookToggles) return;
                ParamChanged("cosmetrix_enabled", makeupRow.Toggle.Checked);
                RefreshContextChips();
            };
            hints.SetToolTip(makeupRow.Toggle, "Turn makeup on or off. Your preset and hand-tuned colors are kept.");
            hints.SetToolTip(makeupRow, "Makeup presets, colors and features. Opens Edit look › Makeup.");
            hybratrixRow = new LookPillar(true, LookPillarKind.Hybratrix) { Icon = FluxIcon.Sun, BackColor = lookTone };
            hybratrixRow.Activated += (s, e) => Navigate(EditHybratrix);
            hybratrixRow.Toggle.AccessibleName = "Lighting on or off";
            hybratrixRow.Toggle.CheckedChanged += (s, e) => {
                if (updatingLookToggles) return;
                ParamChanged("hybratrix_lighting_enabled", hybratrixRow.Toggle.Checked);
                RefreshContextChips();
            };
            hints.SetToolTip(hybratrixRow.Toggle, "Turn Software lighting on or off. Your values are kept.");
            hints.SetToolTip(hybratrixRow, "Adjust full-frame lighting in Edit look › Lighting.");
            editLookButton = new FluxButton { Pill = true, Text = "Edit look", Icon = FluxIcon.Refinement, TrailingIcon = FluxIcon.ChevronRight,
                Kind = FluxButtonKind.Primary, BackColor = lookTone, Font = Prism.TabStrong,
                TextAlignCenteredWithIcon = true, AccessibleName = "Edit look (Ctrl+E)" };
            editLookButton.Click += (s, e) => Navigate(editor == null ? "Refinement" : EditorPage(editor));
            hints.SetToolTip(editLookButton, "Edit face source, refinement and makeup beside the preview (Ctrl+E).");

            int pad = Ui.S(16);
            var quickSection = BuildSymmetrixQuickSection(lookTone);
            var compareSection = BuildSymmetrixCompareSection(lookTone);
            identityPlate.Margin = new Padding(pad, Ui.S(2), 0, Ui.S(12));
            faceSourceHeading.Margin = new Padding(pad, Ui.S(2), 0, Ui.S(5));
            faceRow.Margin = new Padding(pad, 0, 0, Ui.S(12));
            quickSection.Margin = new Padding(pad, 0, 0, Ui.S(15));
            refineRow.Margin = new Padding(pad, 0, 0, Ui.S(10));
            makeupRow.Margin = new Padding(pad, 0, 0, Ui.S(10));
            hybratrixRow.Margin = new Padding(pad, 0, 0, Ui.S(10));
            compareSection.Margin = new Padding(pad, 0, 0, Ui.S(8));
            foreach (Control c in new Control[] { identityPlate, faceSourceHeading, faceRow, quickSection, refineRow, makeupRow, hybratrixRow, compareSection })
                lookScroll.Content.Controls.Add(c);
            foreach (Control c in new Control[] { title, lookClose, lookCollapse, lookScroll, editLookButton })
                lookPanel.Controls.Add(c);
            lookPanel.Resize += (s, e) => LayoutLookPanelContent();
            lookPanel.Paint += (s, e) => {
                int left = Ui.S(16), right = Math.Max(left + 2, lookPanel.Width - Ui.S(20));
                int w = right - left;
                Color line = Ui.Blend(Prism.Edge, Ui.GoldDim, .20);
                using (var brush = new LinearGradientBrush(new Rectangle(left, Ui.S(52), w, 2),
                    Color.FromArgb(0, line), Color.FromArgb(0, line), 0f))
                {
                    brush.InterpolationColors = new ColorBlend(3) {
                        Colors = new[] { Color.FromArgb(0, line), Color.FromArgb(135, line), Color.FromArgb(0, line) },
                        Positions = new[] { 0f, .5f, 1f } };
                    e.Graphics.FillRectangle(brush, left, Ui.S(52), w, 1);
                }
            };
            body.Controls.Add(lookPanel);
        }

        private void LayoutLookPanelContent()
        {
            if (lookPanel == null || lookPanel.IsDisposed || lookScroll == null || lookScroll.IsDisposed) return;
            LayoutLookSheetHeader();
            float density = LookInspectorDensity();
            Func<float, int> dd = value => Math.Max(1, (int)Math.Round(value * Ui.Scale * density));
            int innerPad = Ui.S(16);
            int scrollTop = Ui.S(60);
            int buttonH = dd(44);
            int rowW = Math.Max(Ui.S(190), lookPanel.Width - innerPad - Math.Max(innerPad, Ui.S(20)));
            editLookButton.SetBounds(innerPad, lookPanel.Height - dd(16) - buttonH, rowW, buttonH);
            lookScroll.SetBounds(0, scrollTop, lookPanel.Width,
                Math.Max(Ui.S(40), editLookButton.Top - dd(12) - scrollTop));
            int fadeHeight = Math.Min(Ui.S(96), lookScroll.Height / 3);
            lookFade.SetBounds(innerPad, lookScroll.Height - fadeHeight,
                Math.Max(1, lookScroll.ContentWidth - innerPad), fadeHeight);
            rowW = Math.Max(Ui.S(190), lookScroll.ContentWidth - innerPad);
            editLookButton.Width = Math.Max(Ui.S(120), rowW);
            identityPlate.Size = new Size(rowW, dd(68));
            faceSourceHeading.Size = new Size(rowW, dd(20));
            faceRow.Size = new Size(rowW, dd(54));
            LayoutSymmetrixInspector(rowW);
            if (lookScroll.Content.Controls.Contains(refineRow))
            {
                foreach (Control c in lookScroll.Content.Controls)
                    if (c.Width != rowW && (c == symmetrixQuickSection || c == symmetrixCompareSection))
                        c.Width = rowW;
            }
            foreach (var row in new[] { refineRow, makeupRow, hybratrixRow })
                row.Size = new Size(rowW, dd(58));
            int identityGap = dd(8), faceHeadingGap = dd(4), faceGap = dd(8),
                quickGap = dd(6) + Math.Max(1, Ui.S(1)) + dd(8), refineGap = dd(8), makeupGap = dd(8), hybratrixGap = dd(8);
            int quickH = symmetrixQuickSection == null ? 0 : symmetrixQuickSection.Height;
            int compareH = symmetrixCompareSection == null ? 0 : symmetrixCompareSection.Height;
            int baseExtent = lookScroll.Content.Padding.Bottom +
                identityPlate.Height + dd(4) + identityGap +
                faceSourceHeading.Height + dd(2) + faceHeadingGap +
                faceRow.Height + faceGap +
                quickH + quickGap +
                refineRow.Height + refineGap +
                makeupRow.Height + makeupGap +
                hybratrixRow.Height + hybratrixGap +
                compareH + dd(8);
            int spare = lookScroll.Height - baseExtent;
            if (spare > Ui.S(56))
            {
                int gentle = Math.Min(Ui.S(64), (int)Math.Round(spare * .34));
                identityGap += gentle / 3;
                faceGap += gentle / 3;
                quickGap += gentle / 3;
            }
            identityPlate.Margin = new Padding(innerPad, dd(4), 0, identityGap);
            faceSourceHeading.Margin = new Padding(innerPad, dd(2), 0, faceHeadingGap);
            faceRow.Margin = new Padding(innerPad, 0, 0, faceGap);
            if (symmetrixQuickSection != null) symmetrixQuickSection.Margin = new Padding(innerPad, 0, 0, quickGap);
            refineRow.Margin = new Padding(innerPad, 0, 0, refineGap);
            makeupRow.Margin = new Padding(innerPad, 0, 0, makeupGap);
            hybratrixRow.Margin = new Padding(innerPad, 0, 0, hybratrixGap);
            if (symmetrixCompareSection != null) symmetrixCompareSection.Margin = new Padding(innerPad, 0, 0, dd(8));
            lookScroll.FitContent();
        }

        // The sheet title is absolutely positioned. A Top|Left anchor was
        // letting the layout engine keep an earlier full-width label, which
        // then sat under the dismiss control.
        private void LayoutLookSheetHeader()
        {
            if (lookPanel == null || lookSheetTitle == null) return;
            int pad = Ui.S(16);
            PlaceSheetDismiss(lookClose, lookPanel);
            bool compactSheet = lookClose != null && lookClose.Visible;
            if (lookCollapse != null)
            {
                lookCollapse.Visible = !compactSheet && !compactLayout;
                int collapseSize = Ui.S(32);
                var collapseBounds = new Rectangle(Math.Max(pad, lookPanel.ClientSize.Width - Ui.S(20) - collapseSize),
                    Ui.S(13), collapseSize, collapseSize);
                if (lookCollapse.Bounds != collapseBounds) lookCollapse.Bounds = collapseBounds;
                if (lookCollapse.Visible) lookCollapse.BringToFront();
            }
            int rightReserve = pad;
            if (compactSheet && lookClose.Visible) rightReserve = Math.Max(rightReserve, lookPanel.ClientSize.Width - lookClose.Left + Ui.S(6));
            else if (lookCollapse != null && lookCollapse.Visible) rightReserve = Math.Max(rightReserve, lookPanel.ClientSize.Width - lookCollapse.Left + Ui.S(6));
            var bounds = new Rectangle(pad, Ui.S(10), Math.Max(Ui.S(90), lookPanel.ClientSize.Width - pad - rightReserve), Ui.S(38));
            if (lookSheetTitle.Anchor != AnchorStyles.None) lookSheetTitle.Anchor = AnchorStyles.None;
            if (lookSheetTitle.Bounds != bounds) lookSheetTitle.Bounds = bounds;
        }

        private void BuildStudioBar()
        {
            studioBar = new PrismPanel { Seed = 53 };
            cameraSelect = new PrismSelect { Icon = FluxIcon.Camera, AccessibleName = "Camera", AccessiblePrefix = "Camera" };
            cameraSelect.Click += (s, e) => ShowCameraMenu();
            hints.SetToolTip(cameraSelect, "Find cameras, view device details or try the demo.");
            captureMetric = new StudioMetricReadout { AccessibleName = "Capture rate unavailable" };
            transformMetric = new StudioMetricReadout { AccessibleName = "Transform rate unavailable" };
            hints.SetToolTip(captureMetric, "Measured camera frames per second. A dash means no fresh measurement; stalled means frames stopped arriving.");
            hints.SetToolTip(transformMetric, "Measured unique transformed frames per second. This is not a count of repeated or held presentations.");
            privacyCutControl = new PrivacyCutControl();
            privacyCutControl.Activated += (s, e) => TogglePrivacyCut();
            hints.SetToolTip(privacyCutControl, "Privacy cut (Ctrl+M): black the clean output and silence program voice immediately without stopping the workers.");
            cueDeckToggle = new FluxButton { Pill = true, Text = "Cues", Icon = FluxIcon.ChevronUp, Kind = FluxButtonKind.Secondary,
                BackColor = Prism.Panel, TextAlignCenteredWithIcon = true, AccessibleName = "Expand director cue rail" };
            cueDeckToggle.Click += (s, e) => SetDirectorCuesExpanded(!directorCuesExpanded);
            outputButton = new FluxButton { Pill = true, Text = "Open clean output", Icon = FluxIcon.External, Kind = FluxButtonKind.Outline,
                BackColor = Prism.Panel, TextAlignCenteredWithIcon = true, AccessibleName = "Open clean output window" };
            outputButton.Click += (s, e) => { OpenOutput(); RefreshContextChips(); };
            hints.SetToolTip(outputButton, "Opens a separate window with only the transformed video — capture it in OBS or share it in a call. The preview stays here.");
            outputMenuButton = new FluxButton { Pill = true, Icon = FluxIcon.More, IconOnly = true, Kind = FluxButtonKind.Ghost,
                BackColor = Prism.Panel, AccessibleName = "Clean output options" };
            outputMenuButton.Click += (s, e) => ShowOutputMenu();
            hints.SetToolTip(outputMenuButton, "Close the output window, preview display options and output settings.");
            sessionButton = new FluxButton { Pill = true, Text = "Start camera", Icon = FluxIcon.Play, Kind = FluxButtonKind.Primary,
                BackColor = Prism.Panel, Font = Prism.TabStrong, TextAlignCenteredWithIcon = true, AccessibleName = "Start camera (Ctrl+Enter)" };
            sessionButton.Click += (s, e) => ToggleCamera();
            lookButton = new FluxButton { Pill = true, Text = "Your look", Icon = FluxIcon.Pencil, Kind = FluxButtonKind.Secondary,
                BackColor = Prism.Panel, TextAlignCenteredWithIcon = true, AccessibleName = "Show your look panel", Visible = false };
            lookButton.Click += (s, e) => { if (compactLayout) ToggleSheet(); else SetLookInspectorCollapsed(false); };
            // Meta text is painted by the bar itself so it sits on the panel
            // material; the hidden label carries the accessible value.
            studioMeta = new Label { Visible = false, AccessibleName = "Capture, transformation and output state" };
            foreach (Control c in new Control[] { cameraSelect, cueDeckToggle, captureMetric, transformMetric, outputButton, outputMenuButton, privacyCutControl, sessionButton, lookButton, studioMeta })
                studioBar.Controls.Add(c);
            studioBar.Resize += (s, e) => LayoutStudioBar();
            studioBar.Paint += (s, e) => {
                using (var pen = new Pen(Ui.Blend(Prism.Edge, Prism.Panel, .22)))
                    foreach (Control control in new Control[] { captureMetric, outputButton, privacyCutControl, sessionButton })
                        if (control != null && control.Visible)
                            e.Graphics.DrawLine(pen, control.Left - Ui.S(7), Ui.S(17), control.Left - Ui.S(7), studioBar.Height - Ui.S(17));
            };
            body.Controls.Add(studioBar);
        }

        private static bool TransformPaceActive(TransformPaceAssessment assessment)
        {
            return assessment != null && (assessment.State == TransformPaceState.Steady ||
                assessment.State == TransformPaceState.Uneven || assessment.State == TransformPaceState.Underperforming);
        }

        private static Color TransformPaceColor(TransformPaceAssessment assessment)
        {
            if (assessment == null) return Ui.Muted;
            if (assessment.State == TransformPaceState.Steady) return Ui.Success;
            if (assessment.State == TransformPaceState.Uneven) return Ui.Warning;
            if (assessment.State == TransformPaceState.Underperforming) return Ui.Error;
            return Ui.Muted;
        }

        private bool transformReadoutStalled, transformReadoutUnknown;

        private bool TransformMetaStalled()
        {
            return transformReadoutStalled;
        }

        private bool TransformMetaUnknown()
        {
            return transformReadoutUnknown;
        }

        private string TransformPaceAccessibility()
        {
            if (TransformMetaStalled()) return ". Transform rate is stalled.";
            if (TransformMetaUnknown()) return "";
            if (!TransformPaceActive(transformPace)) return "";
            string target = transformPace.TargetFps > 0 ?
                " its " + transformPace.TargetFps.ToString("0.##", CultureInfo.InvariantCulture) + " fps target" : " target";
            if (transformPace.State == TransformPaceState.Steady)
                return ". Transform rate is steady near" + target + ".";
            if (transformPace.State == TransformPaceState.Uneven)
                return ". Transform rate is uneven or below" + target + ".";
            return ". Transform rate is persistently below" + target + ".";
        }

        private void UpdateDirectorCueToggle()
        {
            if (cueDeckToggle == null) return;
            bool caption = !compactLayout && studioBar != null && studioBar.Width >= Ui.S(1320);
            cueDeckToggle.Text = caption ? "Cues" : "";
            cueDeckToggle.IconOnly = !caption;
            cueDeckToggle.Icon = directorCuesExpanded ? FluxIcon.ChevronDown : FluxIcon.ChevronRight;
            cueDeckToggle.AccessibleName = directorCuesExpanded ? "Collapse director cue rail" : "Expand director cue rail";
            cueDeckToggle.AccessibleDescription = directorCuesExpanded ?
                "The Studio cue rail is expanded. Activate to hide it and return vertical space to the preview." :
                "The Studio cue rail is collapsed. Activate to show the eight identity cue tiles.";
            hints.SetToolTip(cueDeckToggle, directorCuesExpanded ?
                "Collapse the Studio cue rail and return its vertical space to the preview. Assigned cues remain live with Ctrl+Shift+1 through Ctrl+Shift+8." :
                "Expand the Studio cue rail. Assigned cues remain live with Ctrl+Shift+1 through Ctrl+Shift+8 while the rail is hidden.");
            cueDeckToggle.Invalidate();
        }

        private void SetDirectorCuesExpanded(bool expanded)
        {
            if (directorCuesExpanded == expanded)
            {
                UpdateDirectorCueToggle();
                return;
            }
            if (!expanded && cueDeck != null && cueDeck.ContainsFocus &&
                cueDeckToggle != null && !cueDeckToggle.IsDisposed && cueDeckToggle.Visible)
                cueDeckToggle.Focus();
            directorCuesExpanded = expanded;
            Remember();
            if (expanded) RefreshDirectorCues();
            UpdateDirectorCueToggle();
            LayoutShell();
        }

        private void LayoutStudioBar()
        {
            if (studioBar == null) return;
            int h = studioBar.Height, pad = Ui.S(14);
            bool compact = compactLayout;
            bool showLook = compact || lookInspectorCollapsed;
            lookButton.Visible = showLook;
            lookButton.Text = compact || studioBar.Width < Ui.S(1120) ? "Look" : "Your look";
            // Desktop-width footers remain the single operator strip shown in
            // the BLACK AMETHYST reference.  Compact shells (narrow OR short)
            // use two lines because the Look control re-enters the footer and
            // vertical space is already scarce; at 1024 px the flexible camera
            // selector still has well over its minimum width in one line.
            bool twoLine = compact;
            bool cueCaption = !compact && !twoLine && studioBar.Width >= Ui.S(1320);
            int cueW = cueCaption ? Ui.S(82) : Ui.S(42);
            int captureW = StudioMetricReadout.PreferredWidth(false);
            int transformW = StudioMetricReadout.PreferredWidth(true);
            bool referenceSqueeze = !twoLine && studioBar.Width < Ui.S(1100);
            int menuW = referenceSqueeze ? Ui.S(30) : Ui.S(34);
            int gap = twoLine ? Ui.S(6) : referenceSqueeze ? Ui.S(4) : Ui.S(8);

            if (!twoLine)
            {
                int ch = Math.Min(Ui.S(44), Math.Max(Ui.S(34), h - Ui.S(22)));
                int y = (h - ch) / 2;
                bool narrow = studioBar.Width < Ui.S(1320);
                int outW = referenceSqueeze ? Ui.S(120) : narrow ? Ui.S(124) : Ui.S(190);
                int sessionW = referenceSqueeze ? Ui.S(143) : narrow ? Ui.S(150) : Ui.S(166);
                int privacyW = referenceSqueeze ? Ui.S(140) : narrow ? Ui.S(150) : Ui.S(216);
                int lookW = showLook ? Math.Max(Ui.S(88), TextRenderer.MeasureText(lookButton.Text, lookButton.Font).Width + Ui.S(46)) : 0;
                int controls = 7 + (showLook ? 1 : 0);
                int fixedW = pad * 2 + cueW + captureW + transformW + outW + menuW + privacyW + sessionW + lookW + gap * (controls - 1);
                int cameraW = Math.Max(Ui.S(108), Math.Min(narrow ? Ui.S(280) : Ui.S(340), studioBar.Width - fixedW));
                fixedW += cameraW;
                int extra = Math.Max(0, studioBar.Width - fixedW);
                int spacing = gap + Math.Min(Ui.S(20), extra / Math.Max(1, controls));
                int x = pad;
                if (showLook)
                {
                    lookButton.SetBounds(x, y, lookW, ch);
                    x = lookButton.Right + spacing;
                }
                cameraSelect.SetBounds(x, y, cameraW, ch);
                x = cameraSelect.Right + spacing;
                cueDeckToggle.SetBounds(x, y, cueW, ch);
                x = cueDeckToggle.Right + spacing;
                captureMetric.SetBounds(x, y, captureW, ch);
                x = captureMetric.Right + spacing;
                transformMetric.SetBounds(x, y, transformW, ch);
                x = transformMetric.Right + spacing;
                outputButton.SetBounds(x, y, outW, ch);
                outputMenuButton.SetBounds(outputButton.Right + Ui.S(2), y, menuW, ch);
                x = outputMenuButton.Right + spacing;
                privacyCutControl.SetBounds(x, y, privacyW, ch);
                x = privacyCutControl.Right + spacing;
                sessionButton.SetBounds(x, y, sessionW, ch);
                lookButton.TabIndex = 19;
                cameraSelect.TabIndex = 20;
                cueDeckToggle.TabIndex = 21;
                outputButton.TabIndex = 22;
                outputMenuButton.TabIndex = 23;
                privacyCutControl.TabIndex = 24;
                sessionButton.TabIndex = 25;
            }
            else
            {
                int ch = Ui.S(30);
                int y1 = Ui.S(5);
                int y2 = h - Ui.S(5) - ch;
                int sessionW = Ui.S(150);
                int outW = Ui.S(124);
                int lookW = showLook ? Ui.S(82) : 0;
                int fixedTop = pad * 2 + lookW + cueW + outW + menuW + sessionW + gap * 4;
                int cameraW = Math.Max(Ui.S(92), studioBar.Width - fixedTop);
                int x = pad;
                if (showLook)
                {
                    lookButton.SetBounds(x, y1, lookW, ch);
                    x = lookButton.Right + gap;
                }
                cameraSelect.SetBounds(x, y1, cameraW, ch);
                x = cameraSelect.Right + gap;
                cueDeckToggle.SetBounds(x, y1, cueW, ch);
                x = cueDeckToggle.Right + gap;
                outputButton.SetBounds(x, y1, outW, ch);
                outputMenuButton.SetBounds(outputButton.Right + Ui.S(2), y1, menuW, ch);
                sessionButton.SetBounds(studioBar.Width - pad - sessionW, y1, sessionW, ch);
                captureMetric.SetBounds(pad, y2, captureW, ch);
                transformMetric.SetBounds(captureMetric.Right + Ui.S(16), y2, transformW, ch);
                int privacyW = Ui.S(150);
                privacyCutControl.SetBounds(studioBar.Width - pad - privacyW, y2, privacyW, ch);
                lookButton.TabIndex = 19;
                cameraSelect.TabIndex = 20;
                cueDeckToggle.TabIndex = 21;
                outputButton.TabIndex = 22;
                outputMenuButton.TabIndex = 23;
                privacyCutControl.TabIndex = 24;
                sessionButton.TabIndex = 25;
            }
            studioBar.AccessibleName = "Studio actions. " + studioMeta.Text + TransformPaceAccessibility();
            UpdateDirectorCueToggle();
            studioBar.Invalidate();
        }

        // ---------------- actions ----------------

        // Deliberate desktop collapse is session-local presentation state.  It
        // never writes preferences, never changes the active look, and restores
        // focus to the same footer affordance that reopened the inspector.
        private void SetLookInspectorCollapsed(bool collapsed)
        {
            if (compactLayout)
            {
                if (!collapsed && !sheetOpen) ToggleSheet();
                else if (collapsed && sheetOpen) ToggleSheet();
                return;
            }
            if (lookInspectorCollapsed == collapsed) return;
            lookInspectorCollapsed = collapsed;
            LayoutShell();
            if (collapsed)
            {
                if (lookButton != null && lookButton.Visible) lookButton.Focus();
            }
            else if (lookPanel != null && lookPanel.Visible)
            {
                if (lookCollapse != null && lookCollapse.Visible) lookCollapse.Focus();
                else lookPanel.SelectNextControl(lookPanel, true, true, true, false);
            }
        }

        private enum SessionPrimaryKind { Stop, Finding, Runtime, Restoration, Camera, Face, Start }

        // The transport button names the single thing that can happen next.
        // Ctrl+Enter uses the same route.  A disabled or rejected session is
        // never labelled as if transformation had started.
        private SessionPrimaryKind SessionPrimary()
        {
            if (engine != null) return SessionPrimaryKind.Stop;
            if (querying) return SessionPrimaryKind.Finding;
            if (!VisualDependenciesReady())
                return Dependencies.CoreVisualReady(root) ? SessionPrimaryKind.Restoration : SessionPrimaryKind.Runtime;
            if (camera == null) return SessionPrimaryKind.Camera;
            if (string.IsNullOrEmpty(avatar) || !File.Exists(avatar)) return SessionPrimaryKind.Face;
            return SessionPrimaryKind.Start;
        }

        private void ApplySessionPrimary(FluxButton button)
        {
            if (button == null) return;
            string text, tip;
            FluxIcon icon;
            FluxButtonKind style;
            bool enabled = true;
            switch (SessionPrimary())
            {
                case SessionPrimaryKind.Stop:
                    text = "Stop camera";
                    tip = "Stops the camera. Preview and clean output turn black; your look is kept.";
                    icon = FluxIcon.Stop;
                    style = FluxButtonKind.Primary;
                    break;
                case SessionPrimaryKind.Finding:
                    text = FindingCamerasLabel("Finding cameras");
                    tip = "Looking for cameras.";
                    icon = FluxIcon.Camera;
                    style = FluxButtonKind.Secondary;
                    enabled = false;
                    break;
                case SessionPrimaryKind.Runtime:
                    text = "Set up models";
                    tip = "Required core visual checkpoints are missing. First-run setup downloads and verifies the official SimSwap artifacts.";
                    icon = FluxIcon.Warning;
                    style = FluxButtonKind.Outline;
                    break;
                case SessionPrimaryKind.Restoration:
                    text = "Fix restoration";
                    tip = "The restoration provider is present but its required GPEN artifacts are missing. Re-run first-run setup or open the dependency center to import them.";
                    icon = FluxIcon.Warning;
                    style = FluxButtonKind.Outline;
                    break;
                case SessionPrimaryKind.Camera:
                    text = "Choose camera";
                    tip = "A camera is required before transformation can start.";
                    icon = FluxIcon.Camera;
                    style = FluxButtonKind.Primary;
                    break;
                case SessionPrimaryKind.Face:
                    text = "Choose face";
                    tip = "A face source you have permission to use is required before transformation can start.";
                    icon = FluxIcon.Avatars;
                    style = FluxButtonKind.Primary;
                    break;
                default:
                    bool degraded = !Dependencies.RestorationImplementationPresent(root);
                    text = degraded ? "Start degraded" : "Start camera";
                    tip = degraded ?
                        "Starts " + camera.Name + " without neural restoration. Run first-run setup to acquire the upstream restoration provider and restore full quality." :
                        "Starts " + camera.Name + " with your current look.";
                    icon = degraded ? FluxIcon.Warning : FluxIcon.Play;
                    style = FluxButtonKind.Primary;
                    break;
            }
            tip += " Ctrl+Enter does the same thing.";
            if (button.Text == text && button.Icon == icon && button.Kind == style &&
                button.Enabled == enabled && hints.GetToolTip(button) == tip) return;
            button.Text = text;
            button.Icon = icon;
            button.Kind = style;
            button.Enabled = enabled;
            button.AccessibleName = text + " (Ctrl+Enter)";
            hints.SetToolTip(button, tip);
            button.Invalidate();
        }

        private void InvokeSessionPrimary()
        {
            switch (SessionPrimary())
            {
                case SessionPrimaryKind.Stop: UserStopCamera(); break;
                case SessionPrimaryKind.Finding: break;
                case SessionPrimaryKind.Runtime: LaunchFirstRunSetup(); break;
                case SessionPrimaryKind.Restoration: Navigate("Advanced"); break;
                case SessionPrimaryKind.Camera: ShowCameraMenu(); break;
                case SessionPrimaryKind.Face: Navigate("Avatars"); break;
                default: Start(false); break;
            }
        }

        private void ToggleCamera()
        {
            InvokeSessionPrimary();
        }

        private bool PreviewFramesFresh()
        {
            return preview != null && preview.Frame != null && Stopwatch.GetTimestamp() < preview.FrameUntil;
        }

        private void ToggleTransformationBypass()
        {
            if (engine == null)
            {
                SetStatus("Start the camera before comparing with the unmodified camera image.", false);
                return;
            }
            if (synthetic || replayWorker != null)
            {
                SetStatus("Camera comparison is unavailable because this session is not using a real camera.", false);
                return;
            }
            bool target = !manualCameraBypass;
            if (target)
            {
                InvalidateSymmetrixCompare(SymmetrixCompareInvalidationReason.PassthroughOrManualCamera);
                if (splitCompareArmed) SetSplitCompare(false, false);
            }
            manualCameraBypass = target;
            Clear(target ? "Applying camera comparison" : "Restoring transformation");
            engine.Apply(geometry, true, gpen, null, false, target);
            RefreshContextChips();
        }

        // ---------------- privacy cut ----------------
        // The panic control Stop() cannot be: black the clean output and
        // silence program voice together, then bring both back, without
        // disposing the visual worker (minutes of model reload) or the voice
        // host.  Operator state in the same family as comparison-armed: local,
        // explicit, session-scoped (Stop resets it) and strictly darker than
        // every other state — it can only ever remove frames and audio, never
        // add them.  The picture returns only on the next verified frame after
        // release, voice through the existing fail-closed program-mute path.
        private bool privacyCut;

        internal bool PrivacyCutActive { get { return privacyCut; } }

        // Clean-output suppression has two independent owners: the apply-barrier
        // debounce window and the privacy cut.  The engine flag is therefore
        // always computed from both causes rather than assigned by either one —
        // a barrier dispatch racing a cut release can neither strand the output
        // suppressed nor reopen it while the other owner still needs it dark.
        private void RefreshCleanOutputSuppression()
        {
            if (engine != null) engine.SetCleanOutputSuppressed(applyBarrier || privacyCut);
            if (monitor != null) monitor.Gates(privacyCut, engine != null && applyBarrier);
        }

        private void TogglePrivacyCut()
        {
            if (engine == null && !VoiceConversionRunning())
            {
                SetStatus("Nothing is live yet — start the camera or voice conversion before cutting output.", false);
                return;
            }
            privacyCut = !privacyCut;
            // Close admission before clearing. Otherwise a reader can put a
            // frame in the new epoch while ClearImmediate waits for the STA.
            RefreshCleanOutputSuppression();
            if (privacyCut && output != null)
                output.ClearImmediate(ProgramOutputBlackReason.PrivacyCut);
            if (privacyCut)
            {
                InvalidateSymmetrixCompare(SymmetrixCompareInvalidationReason.PrivacyInterlock);
                // A panic cut whose release could re-expose raw camera video
                // is no panic cut at all: the comparison states that can carry
                // unmodified input do not survive engagement.  Release then
                // returns nothing but verified frames under any policy.
                if (splitCompareArmed) SetSplitCompare(false, false);
                if (manualCameraBypass)
                {
                    manualCameraBypass = false;
                    if (engine != null) engine.Apply(geometry, true, gpen, null, false, false);
                }
            }
            // Program voice follows through the fail-closed mute path; the
            // operator's own mute preference is never rewritten by the cut.
            VoiceApplyLive();
            if (destination == DestVoice) VoiceStudioTelemetry(voiceTelemetry);
            VoiceAudit.Log(privacyCut ? "privacy_cut_engaged" : "privacy_cut_released",
                "voice_running", VoiceConversionRunning());
            SetStatus(privacyCut
                ? "Privacy cut — receivers see black and hear silence. Ctrl+M brings the show back."
                : "Privacy cut released — the picture returns on the next verified frame.", false);
            RefreshSessionPresentation();
            RefreshContextChips();
            // The strip derives effective silence directly from the cut flag;
            // panic-state presentation cannot wait for the next telemetry callback.
            RefreshVoiceStrip();
        }

        // Split comparison.  Unlike Ctrl+B this does not replace the transformed
        // stream; it asks the worker for a synchronized raw reference copy that
        // the preview and the clean output composite beside the transformed frame.
        private void ToggleSplitCompare()
        {
            if (engine == null)
            {
                SetStatus("Start the camera before using split comparison.", false);
                return;
            }
            if (synthetic)
            {
                SetStatus("Split comparison needs camera input; the generated demo has no raw camera video.", false);
                return;
            }
            if (manualCameraBypass)
            {
                SetStatus("Restore the transformation before using split comparison.", false);
                return;
            }
            SetSplitCompare(!splitCompareArmed, true);
        }

        private void SetSplitCompare(bool target, bool notify)
        {
            if (splitCompareArmed == target && preview.SplitCompareEnabled == target) return;
            if (target) InvalidateSymmetrixCompare(SymmetrixCompareInvalidationReason.PassthroughOrManualCamera);
            splitCompareArmed = target;
            preview.SplitPosition = splitComparePosition;
            if (output != null) output.SetSplitPosition(splitComparePosition);
            preview.SplitCompareEnabled = target;
            if (engine != null)
                engine.Apply(geometry, false, gpen, null, false, manualCameraBypass, null, target);
            if (target) ShowFirstTip("split_preview", "Split shows raw camera input on the left. While it is on, the clean output shows the same split, so receivers can see raw video. Turn it off before going live.", splitCompareButton);
            else if (notify) CompleteTip("split_preview");
            if (notify) SetStatus(target ?
                "Split comparison enabled — drag the divider in the preview. Raw input is shown in the preview and clean output." :
                "Split comparison disabled", false);
            preview.Invalidate();
            RefreshContextChips();
        }

        private void DisarmSplitCompareForSessionChange()
        {
            InvalidateSymmetrixCompare(SymmetrixCompareInvalidationReason.EngineSessionChange);
            splitCompareArmed = false;
            if (preview != null) preview.SplitCompareEnabled = false;
        }

        private void RefreshSplitCompareButton()
        {
            if (splitCompareButton == null || splitCompareButton.IsDisposed) return;
            splitCompareButton.Enabled = engine != null && !synthetic && !manualCameraBypass;
            splitCompareButton.Selected = splitCompareArmed;
            splitCompareButton.AccessibleName = splitCompareArmed ?
                "Hide split raw and transformed preview" : "Split raw and transformed preview";
            splitCompareButton.Invalidate();
        }

        private void UserStartCamera()
        {
            if (camera == null)
            {
                RefreshSessionPresentation();
                ShowCameraMenu();
                return;
            }
            Start(false);
        }

        private void UserStopCamera()
        {
            lastSessionFault = null;
            faultDetailsOpen = false;
            Stop();
            RefreshContextChips();
        }

        // Camera endpoint pickers share one backend split: MSMF first, DSHOW
        // second, any unexpected backend appended.  Used by the Studio bar
        // drop-up, Settings › Camera and the first-run wizard.
        private static readonly string[] CameraBackendOrder = { "msmf", "dshow" };

        private static string CameraBackendOf(object item)
        {
            var choice = item as CameraChoice;
            return choice == null ? "" : choice.Backend;
        }

        private static string CameraBackendTitle(string key)
        {
            return key == "msmf" ? "MSMF" : key == "dshow" ? "DSHOW" : key.ToUpperInvariant();
        }

        private static string CameraRowText(object item)
        {
            var choice = item as CameraChoice;
            return choice == null ? "" : choice.Name + (choice.Class == "virtual" ? "  ·  virtual" : "");
        }

        private void ConfigureCameraPicker(FluxDropdown box)
        {
            box.ItemGroup = CameraBackendOf;
            box.GroupOrder = CameraBackendOrder;
            box.GroupTitle = CameraBackendTitle;
            box.ItemText = CameraRowText;
            box.GroupEmptyText = key => querying ? "Looking for cameras…" :
                "No " + CameraBackendTitle(key) + " endpoints discovered.";
            box.GroupEmptyBusy = key => querying;
            box.PopupTipText = FirstRunTip(TipCameraBackend,
                "Try MSMF (Media Foundation) first. Switch to DirectShow if your camera needs it.");
            box.PopupTipSatisfied = item => {
                var choice = item as CameraChoice;
                return choice != null && string.Equals(choice.Backend, "msmf", StringComparison.OrdinalIgnoreCase);
            };
            box.PopupTipShown += (s, e) => MarkTipSeen(TipCameraBackend);
        }

        // Camera picker width is deliberate evidence-bearing arithmetic:
        // measure the real endpoint captions, give the row its padding and
        // accessory/check zone, then clamp to the monitor work area.  The
        // closed selector may ellipsize; the popup itself must remain useful.
        private static int CameraPickerWidth(int longestEndpointTextWidth, int anchorWidth, int workAreaWidth)
        {
            int width = Math.Max(anchorWidth, Ui.S(320));
            if (longestEndpointTextWidth > 0)
                width = Math.Max(width, Math.Min(Math.Max(Ui.S(240), workAreaWidth - Ui.S(12)),
                    longestEndpointTextWidth + Ui.S(54)));
            return width;
        }

        private void ShowCameraMenu()
        {
            bool canChange = engine == null && !querying;
            int longestEndpoint = 0;
            foreach (var endpoint in cameras)
                longestEndpoint = Math.Max(longestEndpoint, TextRenderer.MeasureText(endpoint.ToString(), Ui.Body).Width);
            var picker = new FluxDropdown { Width = CameraPickerWidth(longestEndpoint, cameraSelect.Width,
                Screen.FromControl(cameraSelect).WorkingArea.Width),
                AccessibleName = "Camera endpoint" };
            foreach (var item in cameras) picker.Items.Add(item);
            picker.SelectedItem = camera;
            ConfigureCameraPicker(picker);
            picker.ItemSelectable = c => canChange;
            picker.FooterActions.Add(new PickerAction { Text = "Find cameras", Enabled = canChange,
                Run = () => Query(false) });
            picker.FooterActions.Add(new PickerAction { Text = "Camera details…",
                Run = () => Navigate("Capture") });
            picker.FooterActions.Add(new PickerAction { Text = "Try the demo (generated input, no camera)",
                Enabled = engine == null && !querying, Run = () => Start(true) });
            picker.SelectionChangeCommitted += (s, e) => SelectCamera(picker.SelectedItem as CameraChoice);
            picker.PopupClosed += (s, e) => {
                picker.Dispose();
                if (!cameraSelect.IsDisposed) cameraSelect.Focus();
            };
            picker.OpenPopupAt(cameraSelect, true);
        }

        private void ShowOutputMenu()
        {
            var menu = new ContextMenuStrip();
            bool open = output != null && output.IsOpen;
            var show = new ToolStripMenuItem(open ? "Bring clean output to front" : "Open clean output");
            show.Click += (s, e) => { OpenOutput(); RefreshContextChips(); };
            menu.Items.Add(show);
            var close = new ToolStripMenuItem("Close clean output") { Enabled = open };
            close.Click += (s, e) => { if (output != null) output.CloseWindow(); BeginInvoke(new Action(RefreshContextChips)); };
            menu.Items.Add(close);
            menu.Items.Add(new ToolStripSeparator());
            var mirror = new ToolStripMenuItem("Mirror preview") { Checked = preview.Mirror, ToolTipText = "Mirrors only this preview, never the clean output." };
            mirror.Click += (s, e) => { preview.Mirror = !preview.Mirror; preview.Invalidate(); };
            menu.Items.Add(mirror);
            splitCompareItem = new ToolStripMenuItem(splitCompareArmed ? "Hide split comparison" : "Split raw / transformed preview") {
                Checked = splitCompareArmed,
                Enabled = engine != null && !manualCameraBypass && !synthetic,
                ToolTipText = "Shows synchronized raw input beside the transformed image in the preview and clean output. Drag the divider in the preview." };
            splitCompareItem.Click += (s, e) => ToggleSplitCompare();
            menu.Items.Add(splitCompareItem);
            var compare = new ToolStripMenuItem((manualCameraBypass ? "Restore transformation" : "Compare with unmodified camera") + "  (Ctrl+B)") {
                Checked = manualCameraBypass,
                Enabled = engine != null && !synthetic && replayWorker == null,
                ToolTipText = "Shows the unmodified camera image in the preview and clean output until toggled off." };
            compare.Click += (s, e) => ToggleTransformationBypass();
            menu.Items.Add(compare);
            var cut = new ToolStripMenuItem((privacyCut ? "Resume output" : "Privacy cut — black output, silence voice") + "  (Ctrl+M)") {
                Checked = privacyCut,
                Enabled = engine != null || VoiceConversionRunning(),
                ToolTipText = "Blacks the clean output and silences program voice without stopping the engine or voice host. The picture returns on the next verified frame after release." };
            cut.Click += (s, e) => TogglePrivacyCut();
            menu.Items.Add(cut);
            var native = new ToolStripMenuItem("Native-size preview") { Checked = preview.NativeSize };
            native.Click += (s, e) => { preview.NativeSize = !preview.NativeSize; preview.Invalidate(); RefreshContextChips(); };
            menu.Items.Add(native);
            menu.Items.Add(new ToolStripSeparator());
            var settings = new ToolStripMenuItem("Output settings…");
            settings.Click += (s, e) => Navigate("Output");
            menu.Items.Add(settings);
            Ui.StyleMenu(menu);
            menu.Closed += (s, e) => BeginInvoke(new Action(() => { menu.Dispose(); if (!outputMenuButton.IsDisposed) outputMenuButton.Focus(); }));
            menu.Show(outputMenuButton, new Point(0, -menu.PreferredSize.Height - Ui.S(4)));
        }

        private void ShowIdentityMenu(Control anchor, Point at)
        {
            var menu = new ContextMenuStrip();
            menu.Items.Add(new ToolStripMenuItem("Switch identity") { Enabled = false });
            var entries = IdentityStore.List(root).Where(x => x.Valid)
                .OrderByDescending(x => { try { return File.GetLastWriteTimeUtc(x.Path).Ticks; } catch (Exception) { return 0L; } })
                .Take(12).ToList();
            if (entries.Count == 0) menu.Items.Add(new ToolStripMenuItem("No saved identities yet") { Enabled = false });
            foreach (var entry in entries)
            {
                var local = entry;
                bool active = activeIdentity != null && entry.Record.Id == activeIdentity.Id;
                var missing = IdentityStore.MissingAssets(root, entry.Record).Count + IdentityStore.MissingVoiceAssets(root, entry.Record).Count;
                var item = new ToolStripMenuItem(entry.Record.Name + (missing != 0 ? "  —  files missing" : "")) {
                    Checked = active, Enabled = !active && missing == 0 && !IdentityOperationInProgress() };
                item.Click += (s, e) => ApplyIdentityRecord(local.Record, local.Path, false);
                menu.Items.Add(item);
            }
            menu.Items.Add(new ToolStripSeparator());
            if (activeIdentity != null)
            {
                var update = new ToolStripMenuItem("Update “" + activeIdentity.Name + "”") { Enabled = Dirty };
                update.Click += (s, e) => UpdateActiveIdentity();
                menu.Items.Add(update);
                var revert = new ToolStripMenuItem("Revert unsaved changes") { Enabled = Dirty };
                revert.Click += (s, e) => RevertActiveIdentity();
                menu.Items.Add(revert);
            }
            var saveNew = new ToolStripMenuItem("Save as new identity…");
            saveNew.Click += (s, e) => SaveIdentityAs();
            menu.Items.Add(saveNew);
            var manage = new ToolStripMenuItem("Manage identities…");
            manage.Click += (s, e) => Navigate("Identities");
            menu.Items.Add(manage);
            Ui.StyleMenu(menu);
            menu.Closed += (s, e) => BeginInvoke(new Action(() => { menu.Dispose(); if (!anchor.IsDisposed) anchor.Focus(); }));
            menu.Show(anchor, at);
        }

        // ---------------- FLUX//DIRECTOR cues ----------------

        private void LayoutCueDeck()
        {
            if (cueDeck == null) return;
            bool compact = cueDeck.Height < Ui.S(100);
            bool twoRows = !compact && cueDeck.Width < Ui.S(430);
            int pad = Ui.S(compact || twoRows ? 8 : 12);
            int gap = Ui.S(compact || twoRows ? 5 : 8);
            cueDeckTitle.Visible = !compact && !twoRows;
            cueDeckTitle.SetBounds(pad, Ui.S(5), Math.Min(Ui.S(150), Math.Max(Ui.S(90), cueDeck.Width / 4)), Ui.S(20));
            int top = compact || twoRows ? Ui.S(8) : cueDeckTitle.Bottom + Ui.S(5);
            int rows = twoRows ? 2 : 1;
            int columns = DirectorCueCount / rows;
            // Divide at the edges so rounding never leaves a gap after the last cue.
            int span = Math.Max(columns, cueDeck.Width - 2 * pad + gap);
            int height = Math.Max(1, (cueDeck.Height - top - Ui.S(8) - gap * (rows - 1)) / rows);
            for (int i = 0; i < cueTiles.Length; i++)
            {
                int col = i % columns;
                int left = col * span / columns;
                int right = (col + 1) * span / columns - gap;
                cueTiles[i].SetBounds(pad + left, top + i / columns * (height + gap), Math.Max(1, right - left), height);
            }
        }

        private static bool DirectorIdentityId(string value)
        {
            Guid parsed;
            return !string.IsNullOrEmpty(value) && Guid.TryParse(value, out parsed);
        }

        private string SerializeDirectorCues()
        {
            bool any = false;
            for (int i = 0; i < directorCueIds.Length; i++) if (!string.IsNullOrEmpty(directorCueIds[i])) any = true;
            return any ? string.Join(",", directorCueIds.Select(x => x ?? "").ToArray()) : "";
        }

        private void ParseDirectorCues(string value)
        {
            Array.Clear(directorCueIds, 0, directorCueIds.Length);
            if (string.IsNullOrWhiteSpace(value)) return;
            var parts = value.Split(',');
            if (parts.Length > DirectorCueCount)
                throw new FormatException("Preferences identity_cues may contain at most " + DirectorCueCount + " cue slots.");
            for (int i = 0; i < parts.Length; i++)
            {
                string item = parts[i].Trim();
                if (item.Length == 0) continue;
                if (!DirectorIdentityId(item))
                    throw new FormatException("Preferences identity_cues contains an invalid identity GUID.");
                Guid normalized = Guid.Parse(item);
                directorCueIds[i] = normalized.ToString("D");
            }
        }

        private int DirectorCueSlotFor(string identityId)
        {
            if (string.IsNullOrEmpty(identityId)) return -1;
            for (int i = 0; i < directorCueIds.Length; i++)
                if (string.Equals(directorCueIds[i], identityId, StringComparison.OrdinalIgnoreCase)) return i;
            return -1;
        }

        private List<IdentityLibraryEntry> DirectorEntries()
        {
            string folder = IdentityStore.Folder(root);
            string signature = "";
            try
            {
                if (Directory.Exists(folder))
                {
                    var files = Directory.GetFiles(folder, "*.json", SearchOption.TopDirectoryOnly);
                    Array.Sort(files, StringComparer.OrdinalIgnoreCase);
                    var parts = new List<string>();
                    foreach (string file in files)
                    {
                        try
                        {
                            var info = new FileInfo(file);
                            parts.Add(info.Name + ":" + info.Length.ToString(CultureInfo.InvariantCulture) + ":" + info.LastWriteTimeUtc.Ticks.ToString(CultureInfo.InvariantCulture));
                        }
                        catch (Exception) { parts.Add(Path.GetFileName(file) + ":unreadable"); }
                    }
                    signature = string.Join("|", parts.ToArray());
                }
            }
            catch (Exception) { signature = ""; }
            if (directorEntriesCache == null || signature != directorEntriesSignature)
            {
                directorEntriesCache = IdentityStore.List(root);
                directorEntriesSignature = signature;
            }
            return directorEntriesCache;
        }

        private IdentityLibraryEntry DirectorCueEntry(int slot, List<IdentityLibraryEntry> entries)
        {
            if (slot < 0 || slot >= DirectorCueCount || entries == null || !DirectorIdentityId(directorCueIds[slot])) return null;
            return entries.FirstOrDefault(x => x.Valid && string.Equals(x.Record.Id, directorCueIds[slot], StringComparison.OrdinalIgnoreCase));
        }

        private bool DirectorCueMissingAssets(IdentityLibraryEntry entry)
        {
            return entry == null || !entry.Valid ||
                IdentityStore.MissingAssets(root, entry.Record).Count != 0 ||
                IdentityStore.MissingVoiceAssets(root, entry.Record).Count != 0;
        }

        private void RefreshDirectorCues()
        {
            if (cueDeck == null) return;
            List<IdentityLibraryEntry> entries;
            try { entries = DirectorEntries(); }
            catch (Exception) { entries = new List<IdentityLibraryEntry>(); }
            bool anyAssigned = false;
            int assignedCount = 0, assignedMask = 0, activeSlot = 0;
            bool pending = IdentityOperationInProgress();
            for (int i = 0; i < DirectorCueCount; i++)
            {
                string id = directorCueIds[i];
                bool occupied = DirectorIdentityId(id);
                if (occupied) { anyAssigned = true; assignedCount++; assignedMask |= 1 << i; }
                var entry = DirectorCueEntry(i, entries);
                bool missingReference = occupied && entry == null;
                bool missingAssets = entry != null && DirectorCueMissingAssets(entry);
                bool active = occupied && activeIdentity != null && string.Equals(id, activeIdentity.Id, StringComparison.OrdinalIgnoreCase);
                if (active) activeSlot = i + 1;
            string title = !occupied ? "" : entry != null ? entry.Record.Name : "Missing";
            string detail = !occupied ? "" : missingReference ? "No identity file" :
                missingAssets ? "Files missing" : active ? "Active" : entry.Record.Voice != null ? "Voice + look" : "Look";
                string shortcut = "Ctrl+Shift+" + (i + 1).ToString(CultureInfo.InvariantCulture);
                IdentityLibraryEntry cueEntry = entry;
                cueTiles[i].SetCue(i + 1, title, detail, shortcut,
                    occupied, active, missingReference || missingAssets, entry != null && entry.Record.Voice != null, active && pending,
                    cueEntry == null ? null : (Func<Size, Image>)(size => IdentityThumb(cueEntry.Record, size)));
                string tipName = occupied ? title : "Available";
                string tipDetail = occupied ? detail : "Assign a saved identity from its Identities card menu.";
                hints.SetToolTip(cueTiles[i], "Director cue " + (i + 1).ToString(CultureInfo.InvariantCulture) + " — " + tipName +
                    "\n" + tipDetail + ". " + shortcut + " fires the cue through the verified wardrobe transition.\nRight-click for assignment, editing or clearing.");
            }
            cueDeckTitle.Text = "DIRECTOR";
            cueDeckTitle.AssignedCount = assignedCount;
            cueDeckTitle.AssignedMask = assignedMask;
            cueDeckTitle.ActiveSlot = activeSlot;
            cueDeckTitle.Invalidate();
            cueDeck.AccessibleDescription = anyAssigned ?
                "Eight live identity cues. Ctrl+Shift+1 through Ctrl+Shift+8 apply assigned identities." :
                "Empty cue deck. Assign identities from the Identities card menu.";
        }

        private void AssignIdentityToCue(IdentityRecord record, int slot)
        {
            if (record == null || slot < 0 || slot >= DirectorCueCount) return;
            directorCueIds[slot] = record.Id;
            Remember();
            RefreshDirectorCues();
            SetStatus("Director cue " + (slot + 1).ToString(CultureInfo.InvariantCulture) + " assigned — " + record.Name, false);
        }

        private void ClearDirectorCue(int slot)
        {
            if (slot < 0 || slot >= DirectorCueCount || !DirectorIdentityId(directorCueIds[slot])) return;
            directorCueIds[slot] = null;
            Remember();
            RefreshDirectorCues();
            SetStatus("Director cue " + (slot + 1).ToString(CultureInfo.InvariantCulture) + " cleared.", false);
        }

        private void ActivateDirectorCue(int slot)
        {
            if (slot < 0 || slot >= DirectorCueCount) return;
            if (!DirectorIdentityId(directorCueIds[slot]))
            {
                SetStatus("Director cue " + (slot + 1).ToString(CultureInfo.InvariantCulture) + " is empty. Assign a saved identity from its Identities card menu.", false);
                return;
            }
            var entries = DirectorEntries();
            var entry = DirectorCueEntry(slot, entries);
            if (entry == null)
            {
                SetStatus("Director cue " + (slot + 1).ToString(CultureInfo.InvariantCulture) + " references an identity file that no longer exists. Clear or reassign it.", true);
                RefreshDirectorCues();
                return;
            }
            if (DirectorCueMissingAssets(entry))
            {
                SetStatus("Director cue " + (slot + 1).ToString(CultureInfo.InvariantCulture) + " cannot apply “" + entry.Record.Name + "” because required files are missing. Relink them in Identities.", true);
                return;
            }
            if (activeIdentity != null && string.Equals(activeIdentity.Id, entry.Record.Id, StringComparison.OrdinalIgnoreCase) && !Dirty)
            {
                SetStatus("Director cue " + (slot + 1).ToString(CultureInfo.InvariantCulture) + " is already active — " + entry.Record.Name, false);
                return;
            }
            if (IdentityOperationInProgress())
            {
                SetStatus("Another identity switch is still being applied. Wait for it to finish before firing a cue.", true);
                return;
            }
            ApplyIdentityRecord(entry.Record, entry.Path, false);
        }

        private void ShowDirectorCueMenu(int slot, Control anchor)
        {
            if (slot < 0 || slot >= DirectorCueCount || anchor == null) return;
            var menu = new ContextMenuStrip();
            var entries = DirectorEntries();
            var entry = DirectorCueEntry(slot, entries);
            bool occupied = DirectorIdentityId(directorCueIds[slot]);
            menu.Items.Add(new ToolStripMenuItem("Director cue " + (slot + 1).ToString(CultureInfo.InvariantCulture)) { Enabled = false });
            var fire = new ToolStripMenuItem(entry != null ? "Apply “" + entry.Record.Name + "”" : "Apply cue") {
                Enabled = entry != null && !DirectorCueMissingAssets(entry) && !IdentityOperationInProgress() };
            fire.Click += (s, e) => ActivateDirectorCue(slot);
            menu.Items.Add(fire);
            var assignActive = new ToolStripMenuItem("Assign active identity here") {
                Enabled = activeIdentity != null && !Dirty && (!occupied || !string.Equals(directorCueIds[slot], activeIdentity.Id, StringComparison.OrdinalIgnoreCase)),
                ToolTipText = "Assigns the saved identity document. Save or update the active identity first when it has unsaved edits." };
            assignActive.Click += (s, e) => { if (activeIdentity != null) AssignIdentityToCue(activeIdentity, slot); };
            menu.Items.Add(assignActive);
            var assignSaved = new ToolStripMenuItem("Assign saved identity");
            var assignable = entries.Where(x => x.Valid).OrderBy(x => x.Record.Name, StringComparer.CurrentCultureIgnoreCase).Take(12).ToList();
            if (assignable.Count == 0) assignSaved.Enabled = false;
            foreach (var candidate in assignable)
            {
                var localCandidate = candidate;
                string candidateText = localCandidate.Record.Name;
                if (DirectorCueSlotFor(localCandidate.Record.Id) == slot) candidateText += "  (assigned)";
                var candidateItem = new ToolStripMenuItem(candidateText);
                candidateItem.Click += (s, e) => AssignIdentityToCue(localCandidate.Record, slot);
                assignSaved.DropDownItems.Add(candidateItem);
            }
            if (entries.Count(x => x.Valid) > assignable.Count)
            {
                var more = new ToolStripMenuItem("More in Identities…");
                more.Click += (s, e) => Navigate("Identities");
                assignSaved.DropDownItems.Add(new ToolStripSeparator());
                assignSaved.DropDownItems.Add(more);
            }
            menu.Items.Add(assignSaved);
            if (entry != null)
            {
                var edit = new ToolStripMenuItem("Edit identity details…");
                edit.Click += (s, e) => { Navigate("Identities"); SelectWardrobeEntry(entry.Path); ShowIdentityEditor(entry); RefreshWardrobe(); };
                menu.Items.Add(edit);
            }
            var clear = new ToolStripMenuItem("Clear cue") { Enabled = occupied };
            clear.Click += (s, e) => ClearDirectorCue(slot);
            menu.Items.Add(clear);
            menu.Items.Add(new ToolStripSeparator());
            var manage = new ToolStripMenuItem("Open Identities");
            manage.Click += (s, e) => Navigate("Identities");
            menu.Items.Add(manage);
            Ui.StyleMenu(menu);
            menu.Closed += (s, e) => BeginInvoke(new Action(() => { menu.Dispose(); if (!anchor.IsDisposed) anchor.Focus(); }));
            menu.Show(anchor, new Point(0, anchor.Height));
        }

        // ---------------- refresh ----------------

        private string CameraName()
        {
            return camera == null ? null : camera.Name;
        }

        internal void SetRefinementMasterEnabled(bool enabled)
        {
            bool curNeo = Profiles.GetBool(geometry, "neotrix_enabled");
            bool curRef = Profiles.GetBool(geometry, "refinement_enabled");
            if (curNeo == enabled && curRef == enabled) return;
            var before = Profiles.Clone(geometry);
            Profiles.Set(geometry, "neotrix_enabled", enabled);
            Profiles.Set(geometry, "refinement_enabled", enabled);
            RecordAppearanceSnapshot(before, geometry);
            Changed();
            RefreshContextChips();
            if (destination == DestStudio && editor == EditRefinement) Navigate("Refinement");
        }

        private static bool IsRefinementMasterSwitch(string id)
        {
            return id == "neotrix_enabled" || id == "refinement_enabled";
        }

        private int ModifiedRefinementCount()
        {
            var cosmetic = new HashSet<string>(CosmeticIds(), StringComparer.Ordinal);
            int count = 0;
            foreach (var p in Registry.Params)
                if (!cosmetic.Contains(p.Id) && !IsRefinementMasterSwitch(p.Id) && IsParameterModified(p)) count++;
            return count;
        }

        private void RefreshLookPanel()
        {
            if (editor == EditMakeup) RefreshMakeupState();
            if (editor == EditHybratrix) RefreshLightingCompare();
            if (lookPanel == null) return;
            bool hasFaceSelection = !string.IsNullOrEmpty(avatar);
            bool hasFace = hasFaceSelection && File.Exists(avatar);
            string identityName = activeIdentity != null ? activeIdentity.Name : "Unsaved look";
            string sub = IdentityOperationInProgress() ? "Applying…" :
                activeIdentity != null ? (Dirty ? "Unsaved identity edits" : "Identity saved") :
                Dirty ? "Not an identity yet" : "Choose or save an identity";
            identityPlate.Set(identityName, sub, Dirty || IdentityOperationInProgress() ? Ui.Warning : Ui.Muted,
                hasFace ? avatar : null, this);

            string faceValue = !hasFaceSelection ? "Choose a face" : Path.GetFileNameWithoutExtension(avatar);
            string faceDetail = !hasFaceSelection ? "No reference selected" :
                !hasFace ? "File unavailable" : "Change reference image";
            faceRow.Owner = this;
            faceRow.FacePath = null; // Identity plate already owns the same portrait.
            faceRow.SetContent("Face source", faceValue, faceDetail,
                !hasFaceSelection ? Ui.Warning : !hasFace ? Ui.Warning : Ui.Muted,
                !hasFace ? Ui.Warning : Ui.Faint, hasFace);

            int modified = ModifiedRefinementCount();
            bool refineOn = Profiles.GetBool(geometry, "neotrix_enabled") && Profiles.GetBool(geometry, "refinement_enabled");
            string refineValue = !refineOn ? "Off" : modified == 0 ? "On · neutral" :
                "Shaping · " + modified;
            refineRow.SetContent("Refinement", refineValue,
                !refineOn ? "Values retained" : modified == 0 ? "Enabled, no visible change" : "Facial sculpting",
                !refineOn ? Ui.Faint : modified == 0 ? Ui.Muted : Ui.GoldDim, Ui.Faint, refineOn && modified != 0);

            bool makeupOn = Profiles.GetBool(geometry, "cosmetrix_enabled");
            bool cameraOnly = makeupOn && !Profiles.GetBool(geometry, "cosmetrix_identity_swap");
            string effective = EffectiveStage("cosmetrix");
            bool makeupWaiting = makeupOn && engine != null && effective == "bypass";
            string makeupValue = !makeupOn ? "Off" :
                (selectedCosmetrixLook ?? "Custom") + (cameraOnly ? " · camera only" : "");
            string makeupDetail = !makeupOn ? "Settings retained" :
                cameraOnly ? "No face replacement" :
                makeupWaiting ? "Not applied yet" : "Color and features";
            makeupRow.SetContent("Makeup", makeupValue, makeupDetail,
                makeupOn ? Ui.Muted : Ui.Faint,
                cameraOnly ? Ui.Warning : makeupWaiting ? Ui.Warning : Ui.Faint, makeupOn);

            faceRow.Selected = editor == EditFace;
            refineRow.Selected = editor == EditRefinement;
            makeupRow.Selected = editor == EditMakeup;
            HybratrixRefreshRow();
            updatingLookToggles = true;
            refineRow.Toggle.Checked = refineOn;
            makeupRow.Toggle.Checked = makeupOn;
            makeupRow.Toggle.Enabled = !(synthetic && engine != null && Registry.Get("cosmetrix_enabled").ReplaceOnly);
            updatingLookToggles = false;
            refineRow.Invalidate();
            makeupRow.Invalidate();
            RefreshSymmetrixQuickControls();
            RefreshDirectorCues();
        }

        // Effective worker stage state ("active", "bypass", ...) or null when
        // no worker has reported one for the current session.
        private string EffectiveStage(string key)
        {
            if (engine == null) return null;
            var config = engine.LastEffectiveConfig;
            object stages, value;
            if (config == null || !config.TryGetValue("stages", out stages)) return null;
            var map = stages as Dictionary<string, object>;
            return map != null && map.TryGetValue(key, out value) && value != null ? Convert.ToString(value, CultureInfo.InvariantCulture) : null;
        }

        // The busy ellipsis cycles 0-3 trailing dots on queryDotsClock — but
        // only on the central standby title, where the query is the focus.
        // Chrome surfaces (camera dropdown, start button) keep a static
        // ellipsis so motion stays deliberate; Static motion keeps it too.
        private string FindingCamerasLabel(string stem, bool animate = false)
        {
            return animate && Motion.InteractionEnabled ? stem + new string('.', queryDots) : stem + "…";
        }

        private void TickQueryDots()
        {
            if (!querying || !Motion.InteractionEnabled)
            {
                queryDotsClock.Stop();
                queryDots = 0;
                RefreshStudioBar();
                RefreshSessionPresentation();
                return;
            }
            queryDots = (queryDots + 1) % 4;
            RefreshStudioBar();
            RefreshSessionPresentation();
        }

        private void RefreshStudioBar()
        {
            if (studioBar == null) return;
            string name = CameraName();
            cameraSelect.Caption = name == null ? (querying ? FindingCamerasLabel("Finding cameras") : "Choose camera") : "Camera · " + name;
            cameraSelect.Attention = name == null && !querying;
            cameraSelect.Invalidate();

            bool running = engine != null;
            transformPace = running ? TransformPaceAnalyzer.Analyze(metricHistory, fps) : null;
            ApplySessionPrimary(sessionButton);

            string captureText = "Capture —";
            Color captureColor = Ui.Muted;
            string transformText = "Transform —";
            Color transformColor = Ui.Muted;
            int transformEmphasis = 0;
            string mode;
            if (running)
            {
                string resolution = metrics != null && metrics.ContainsKey("capture_height") && metrics["capture_height"] != null ?
                    TextMetric("capture_height") + "p" : height + "p requested";
                string capture = Metric("capture");
                string transform = TransformFpsMetric();
                // A requested or last-known rate must not keep reading as live
                // throughput after frames have stopped arriving.
                bool fresh = PreviewFramesFresh();
                bool stalled = sessionHadFrame && !fresh;
                transformReadoutStalled = stalled;
                transformReadoutUnknown = !stalled && transform == "—";
                captureText = stalled ? "Capture stalled" : capture == "—" ? "Capture —" : "Capture " + capture + " fps";
                transformText = stalled ? "Transform stalled" : transform == "—" ? "Transform —" : "Transform " + transform + " fps";
                captureColor = stalled ? Ui.Error : capture == "—" ? Ui.Muted : Ui.Success;
                bool unknown = transform == "—";
                transformColor = stalled ? Ui.Error : unknown ? Ui.Muted : TransformPaceColor(transformPace);
                if (stalled) transformEmphasis = 2;
                else if (!unknown && transformPace != null)
                    transformEmphasis = transformPace.State == TransformPaceState.Uneven ? 1 :
                        transformPace.State == TransformPaceState.Underperforming ? 2 : 0;
                mode = resolution + "   |   " + captureText + "   |   " + transformText;
            }
            else
            {
                transformReadoutStalled = false;
                transformReadoutUnknown = true;
                mode = height + "p · " + fps + " fps requested";
                captureText = "Capture " + fps.ToString(CultureInfo.InvariantCulture) + " fps requested";
                transformText = "Transform —";
                captureColor = Ui.Muted;
                transformColor = Ui.Muted;
            }

            captureMetric.SetValue(captureText, captureColor, 0);
            transformMetric.SetValue(transformText, transformColor, transformEmphasis);
            hints.SetToolTip(captureMetric, engine == null ? "Actual FPS appears after capture starts." : "Measured camera capture frames per second.");
            hints.SetToolTip(transformMetric, "Measured unique transformed frames per second." + TransformPaceAccessibility());

            bool open = output != null && output.IsOpen;
            string outputState;
            if (!open) outputState = "Output closed";
            else if (privacyCut) outputState = "Output black · privacy cut";
            else if (applyBarrier) outputState = "Output black · appearance changing";
            else if (!output.HasFrame) outputState = "Output open · black";
            else if (output.IsHeldFrame) outputState = "Output open · held frame";
            else outputState = "Output open · live";
            bool narrow = studioBar.Width < Ui.S(1320);
            if (!open) outputButton.Text = narrow ? "Open output" : "Open clean output";
            else if (narrow)
                outputButton.Text = privacyCut || applyBarrier || !output.HasFrame ? "Output black" :
                    output.IsHeldFrame ? "Output held" : "Output live";
            else
                outputButton.Text = privacyCut ? "Clean output black · cut" :
                    applyBarrier ? "Clean output black" :
                    !output.HasFrame ? "Clean output black" :
                    output.IsHeldFrame ? "Clean output held" : "Clean output live";
            outputButton.Kind = open ? FluxButtonKind.Secondary : FluxButtonKind.Outline;
            outputButton.AccessibleName = (!open ? "Open clean output window" : "Bring clean output window to front") + ". " + outputState + ".";
            privacyCutControl.Cut = privacyCut;
            privacyCutControl.Enabled = engine != null || VoiceConversionRunning();
            studioMeta.Text = mode + "   |   " + outputState + (privacyCut ? "   |   Privacy cut on" : "");
            LayoutStudioBar();
        }

        // ---------------- presenter ----------------

        // Names the refusal honestly for the status line: each holdable worker
        // state maps to the cause the operator can act on.  "Tracking lost"
        // stays the face-visibility word; the generic unverified state is
        // pipeline health, not face presence; multiple faces is its own cause
        // because the corrective action (the second person steps out) differs
        // from every other hold.
        private static string HoldCauseText(string state)
        {
            if (HoldableState.IsCameraStall(state)) return "Camera stalled";
            if (state == "Multiple faces in frame") return "Multiple faces";
            if (state == "No verified face replacement") return "Replacement unverified";
            return "Tracking lost";
        }

        // The holding chip pairing for HoldCauseText.  Kept as a pure function
        // of the worker reason so the deterministic reason-to-chip table is
        // testable without a camera, an engine or a frame.
        private static string HoldingChipText(string holdReason)
        {
            if (HoldableState.IsCameraStall(holdReason)) return "Camera stalled · holding last frame";
            if (holdReason == "Multiple faces in frame") return "Multiple faces · holding last frame";
            if (holdReason == "No verified face replacement") return "Replacement unverified · holding last frame";
            return "Face lost · holding last frame";
        }

        private static string HoldingDetailText(string holdReason)
        {
            if (holdReason == "Multiple faces in frame")
                return "Multiple faces detected. Holding until one face can be verified.";
            if (holdReason == "No verified face replacement")
                return "Can’t verify the transformation. Restart the camera if this continues.";
            if (holdReason == "Tracking lost")
                return "The face is not being tracked. Face the camera in even light; the live transformation resumes automatically.";
            if (HoldableState.IsCameraStall(holdReason))
                return "Fresh frames are not arriving from the camera. Receivers keep the last verified transformation; the session resumes automatically when frames return.";
            return null;
        }

        private SessionView EvaluateSession()
        {
            var view = new SessionView();
            string cameraLabel = CameraName() ?? "camera";
            string caption = preview.Caption ?? "";
            if (engine == null)
            {
                if (lastSessionFault != null)
                {
                    view.Phase = SessionPhase.Fault;
                    view.Tone = PrismTone.Fault;
                    view.Icon = FluxIcon.Error;
                    view.Chip = "Camera stopped";
                    view.Title = "Camera stopped" + (lastSessionFault.Device == null ? "" : ": " + lastSessionFault.Device);
                    view.Detail = FriendlyFault(lastSessionFault.Message) + (faultDetailsOpen ? "\n" + lastSessionFault.Message : "");
                    view.Actions.Add(new KeyValuePair<string, Action>("Retry", () => { lastSessionFault = null; UserStartCamera(); }));
                    view.Actions.Add(new KeyValuePair<string, Action>("Change camera", ShowCameraMenu));
                    view.Actions.Add(new KeyValuePair<string, Action>(faultDetailsOpen ? "Hide details" : "Technical details",
                        () => { faultDetailsOpen = !faultDetailsOpen; RefreshSessionPresentation(); }));
                    return view;
                }
                view.Phase = SessionPhase.Standby;
                view.Tone = PrismTone.Idle;
                view.Chip = "Camera off";
                bool core = Dependencies.CoreVisualReady(root);
                bool degraded = !Dependencies.RestorationImplementationPresent(root);
                bool ready = core && (degraded || Dependencies.RestorationReady(root));
                bool faceAvailable = !string.IsNullOrEmpty(avatar) && File.Exists(avatar);
                view.Checks = (ready ? StudioChecks.Models : StudioChecks.None) |
                    (camera != null ? StudioChecks.Camera : StudioChecks.None) |
                    (faceAvailable ? StudioChecks.Face : StudioChecks.None);
                if (!core)
                {
                    view.Icon = FluxIcon.Warning;
                    view.Title = "Set up face transformation";
                    view.Detail = "Download and verify the required SimSwap models. Your camera stays off during setup.";
                    view.Actions.Add(new KeyValuePair<string, Action>("Set up models", LaunchFirstRunSetup));
                }
                else if (!ready)
                {
                    view.Icon = FluxIcon.Warning;
                    view.Title = "Finish setting up restoration";
                    view.Detail = "GPEN is installed but its model files are missing. Import the required files before starting the camera.";
                    view.Actions.Add(new KeyValuePair<string, Action>("Open dependency center", () => Navigate("Advanced")));
                }
                else if (camera == null)
                {
                    view.Icon = degraded ? FluxIcon.Warning : FluxIcon.Camera;
                    view.Title = (querying ? FindingCamerasLabel("Looking for cameras", true) : "Choose a camera") +
                        (degraded ? " · degraded mode" : "");
                    view.Detail = (querying ? "This takes a few seconds." : cameras.Count == 0 ?
                        "Find a camera to preview your look. Clean output stays separate." : cameras.Count + " camera" + (cameras.Count == 1 ? " is" : "s are") + " available.") +
                        (degraded ? " Neural restoration is unavailable." : "");
                    if (!querying)
                    {
                        if (cameras.Count != 0) view.Actions.Add(new KeyValuePair<string, Action>("Choose camera", ShowCameraMenu));
                        view.Actions.Add(new KeyValuePair<string, Action>("Find cameras", () => Query(false)));
                    }
                    if (degraded) view.Actions.Add(new KeyValuePair<string, Action>("Restoration status", () => Navigate("Advanced")));
                }
                else if (!faceAvailable)
                {
                    view.Icon = degraded ? FluxIcon.Warning : FluxIcon.Avatars;
                    view.Title = degraded ? "Choose a face source · degraded mode" : "Choose a face source";
                    view.Detail = (string.IsNullOrEmpty(avatar) ? "Pick a face image you have permission to use." :
                        "The saved face image is missing: " + Path.GetFileName(avatar)) +
                        (degraded ? " Neural restoration is unavailable." : "");
                    view.Actions.Add(new KeyValuePair<string, Action>("Choose face", () => Navigate("Avatars")));
                    view.Actions.Add(new KeyValuePair<string, Action>("Browse identities", () => BrowseWardrobe(null, false)));
                    if (degraded) view.Actions.Add(new KeyValuePair<string, Action>("Restoration status", () => Navigate("Advanced")));
                }
                else
                {
                    view.Icon = degraded ? FluxIcon.Warning : view.Icon;
                    view.Title = degraded ? "Ready · degraded" : "Ready to preview";
                    view.Context = cameraLabel + "  ·  " + (activeIdentity != null ? activeIdentity.Name : Path.GetFileNameWithoutExtension(avatar));
                    view.Detail = degraded ?
                        "SimSwap will run without neural restoration. You can install the restoration models in setup." :
                        "Use Ctrl+Enter to start or stop the camera.";
                    if (!querying) view.Actions.Add(new KeyValuePair<string, Action>(degraded ? "Start degraded" : "Start camera",
                        () => { if (engine == null) InvokeSessionPrimary(); }));
                    if (degraded) view.Actions.Add(new KeyValuePair<string, Action>("Restoration status", () => Navigate("Advanced")));
                }
                return view;
            }
            if (privacyCut)
            {
                // The darkest intentional state outranks every session detail:
                // receivers are on black and silence no matter what the
                // pipeline underneath is doing, and the one fact the operator
                // needs is the way back.
                view.Phase = SessionPhase.Cut;
                view.Tone = PrismTone.Warning;
                view.Icon = FluxIcon.Warning;
                view.Chip = "Privacy cut · output black";
                view.Title = "Privacy cut";
                view.Detail = "Receivers see black and hear silence. Your preview keeps running so you can frame the return. Press Ctrl+M to resume.";
                view.Actions.Add(new KeyValuePair<string, Action>("Resume output (Ctrl+M)", TogglePrivacyCut));
                return view;
            }
            bool fresh = preview.Frame != null && Stopwatch.GetTimestamp() < preview.FrameUntil;
            if (!sessionHadFrame && !fresh)
            {
                view.Phase = SessionPhase.Starting;
                view.Tone = PrismTone.Busy;
                view.Icon = FluxIcon.Camera;
                view.Chip = synthetic ? "Starting demo…" : "Starting camera…";
                view.Title = synthetic ? "Starting the demo" : "Starting " + cameraLabel;
                view.Detail = caption.IndexOf("CAMTRIX", StringComparison.OrdinalIgnoreCase) >= 0 ? "Models ready · opening the camera." :
                    "Loading models. Preview and output stay black until the first verified frame.";
                return view;
            }
            if (identityVisualTransitionActive || preview.IsIdentityTransitionActive)
            {
                view.Phase = SessionPhase.Switching;
                view.Tone = PrismTone.Busy;
                view.Chip = "Switching identity…";
                view.Title = "Switching identity";
                view.Detail = "Holding the blurred previous look until the new identity is verified.";
                return view;
            }
            if (applying)
            {
                view.Phase = SessionPhase.Applying;
                view.Tone = PrismTone.Busy;
                view.Chip = "Applying look…";
                view.Title = "Applying look";
                view.Detail = "Output is black until the new look is verified.";
                return view;
            }
            bool cameraBoundary = caption.IndexOf("Applying camera comparison", StringComparison.OrdinalIgnoreCase) >= 0 ||
                caption.IndexOf("Restoring transformation", StringComparison.OrdinalIgnoreCase) >= 0;
            if (!fresh && cameraBoundary)
            {
                view.Phase = SessionPhase.Applying;
                view.Tone = PrismTone.Busy;
                view.Chip = manualCameraBypass ? "Showing camera…" : "Restoring transformation…";
                view.Title = view.Chip.TrimEnd('…');
                view.Detail = "Output is black until the next privacy-boundary frame arrives.";
                return view;
            }
            bool waiting = !fresh && (caption.IndexOf("Waiting for CAMTRIX", StringComparison.OrdinalIgnoreCase) >= 0 ||
                caption.IndexOf("Stale camera", StringComparison.OrdinalIgnoreCase) >= 0 ||
                caption.IndexOf("fresh frame", StringComparison.OrdinalIgnoreCase) >= 0);
            if (!waiting) waitingSince = 0;
            if (waiting)
            {
                long now = Stopwatch.GetTimestamp();
                if (waitingSince == 0) waitingSince = now;
                bool prolonged = (now - waitingSince) > Stopwatch.Frequency * 8;
                view.Phase = SessionPhase.Waiting;
                view.Tone = prolonged ? PrismTone.Warning : PrismTone.Busy;
                view.Icon = FluxIcon.Camera;
                view.Chip = prolonged ? cameraLabel + " disconnected?" : "Waiting for " + cameraLabel + "…";
                view.Title = prolonged ? "No frames from " + cameraLabel : "Waiting for " + cameraLabel;
                view.Detail = (prolonged ? "Check the cable or the app that provides this camera. " : "The camera stopped sending frames. ") +
                    "Your identity is kept; the preview resumes automatically when frames return." +
                    (faultDetailsOpen ? Environment.NewLine + "Worker state: " + caption : "");
                if (prolonged)
                    view.Actions.Add(new KeyValuePair<string, Action>("Change camera", () => { UserStopCamera(); ShowCameraMenu(); }));
                view.Actions.Add(new KeyValuePair<string, Action>("Stop camera", UserStopCamera));
                view.Actions.Add(new KeyValuePair<string, Action>(faultDetailsOpen ? "Hide details" : "Technical details",
                    () => { faultDetailsOpen = !faultDetailsOpen; RefreshSessionPresentation(); }));
                return view;
            }
            if (fresh && preview.IsManualCameraFrame)
            {
                view.Phase = SessionPhase.ManualCamera;
                view.Tone = PrismTone.Warning;
                view.Chip = "Camera only · comparison";
                return view;
            }
            if (fresh && !preview.IsHeldFrame && !preview.IsPassthroughFrame)
            {
                view.Phase = SessionPhase.Live;
                view.Tone = PrismTone.Live;
                view.Chip = synthetic ? "Demo · generated input" : replayWorker != null ? "Transforming · replay input" :
                    sessionDegraded ? "Transforming · degraded" : "Transforming";
                return view;
            }
            if (fresh && preview.IsPassthroughFrame)
            {
                view.Phase = SessionPhase.Passthrough;
                view.Tone = PrismTone.Warning;
                // Only the adaptive policy proves zero faces before passing the
                // camera through; the passthrough policy leaks on any tracking
                // loss, so a face may well be visible and the chip must not
                // claim otherwise.
                view.Chip = outputPolicy == OutputPolicy.Adaptive
                    ? "Camera only · no face found" : "Camera only · passthrough";
                return view;
            }
            if (fresh && preview.IsHeldFrame)
            {
                bool cameraStall = HoldableState.IsCameraStall(holdReason);
                view.Phase = SessionPhase.Holding;
                view.Tone = PrismTone.Warning;
                view.Chip = HoldingChipText(holdReason);
                view.Title = view.Chip;
                string holdDetail = HoldingDetailText(holdReason);
                if (holdDetail != null) view.Detail = holdDetail;
                if (cameraStall && heldSince != 0 &&
                    Stopwatch.GetTimestamp() - heldSince > Stopwatch.Frequency * 8)
                {
                    view.Chip = cameraLabel + " disconnected?";
                    view.Title = "No frames from " + cameraLabel;
                    view.Detail = "Check the cable or the app that provides this camera. Receivers keep seeing the last verified transformation; the live transformation resumes automatically when frames return.";
                    view.Actions.Add(new KeyValuePair<string, Action>("Change camera", () => { UserStopCamera(); ShowCameraMenu(); }));
                    view.Actions.Add(new KeyValuePair<string, Action>("Stop camera", UserStopCamera));
                }
                return view;
            }
            view.Phase = SessionPhase.Blocked;
            view.Tone = PrismTone.Warning;
            view.Icon = FluxIcon.Warning;
            if (caption.IndexOf("Avatar switch failed", StringComparison.OrdinalIgnoreCase) >= 0)
            {
                view.Tone = PrismTone.Fault;
                view.Icon = FluxIcon.Error;
                view.Chip = "Identity switch failed";
                view.Title = "That face could not be used";
                view.Detail = "Output stays black. Choose another face source or switch back to a saved identity.";
                view.Actions.Add(new KeyValuePair<string, Action>("Choose face", () => Navigate("Avatars")));
            }
            else if (caption.IndexOf("Adjust geometry", StringComparison.OrdinalIgnoreCase) >= 0)
            {
                view.Chip = "Nothing to transform";
                view.Title = "Nothing to transform";
                view.Detail = "Adjust a refinement to see the demo effect.";
            }
            else
            {
                view.Chip = "No face detected";
                view.Title = "No face detected";
                view.Detail = "Face the camera in even light. Output stays black until verification.";
            }
            return view;
        }

        private static string FriendlyFault(string message)
        {
            string text = message ?? "";
            if (text.IndexOf("0x80070005", StringComparison.OrdinalIgnoreCase) >= 0 || text.IndexOf("access", StringComparison.OrdinalIgnoreCase) >= 0)
                return "Windows denied camera access. Check Settings › Privacy › Camera, or close other apps using it.";
            if (text.IndexOf("interrupt", StringComparison.OrdinalIgnoreCase) >= 0 || text.IndexOf("disconnect", StringComparison.OrdinalIgnoreCase) >= 0 ||
                text.IndexOf("camera", StringComparison.OrdinalIgnoreCase) >= 0)
                return "The camera disconnected or stopped responding. Reconnect it, then retry or choose another camera.";
            if (text.IndexOf("exited", StringComparison.OrdinalIgnoreCase) >= 0)
                return "The transformation engine stopped unexpectedly. Retry; if it repeats, export diagnostics from Settings › Runtime.";
            return "The session ended. Retry, or choose another camera.";
        }

        // Applies the evaluated view to every surface.  Called from state
        // transitions and from Poll() — the key comparison keeps the per-frame
        // path to one string build when nothing changed.
        private void RefreshSessionPresentation()
        {
            if (!shellBuilt || previewChip == null) return;
            var view = EvaluateSession();
            string key = view.Key();
            bool voiceRunning = VoiceConversionRunning();
            bool showStop = engine != null && (destination != DestStudio || compactLayout && editor != null);
            bool voiceMuted = voiceRunning && VoiceProgramMutedEffective;
            if (key == presentationKey && destination == presentedDestination && voiceRunning == presentedVoice &&
                presentedStrip == voiceStripShown && presentedStop == showStop && presentedVoiceMuted == voiceMuted) return;
            presentationKey = key;
            presentedDestination = destination;
            presentedVoice = voiceRunning;
            presentedVoiceMuted = voiceMuted;
            presentedStrip = voiceStripShown;
            presentedStop = showStop;
            ApplySessionPrimary(sessionButton);
            if (brandMark != null)
                brandMark.SetFluxState(view.Phase == SessionPhase.Live ? FluxBrandState.Live :
                    view.Phase == SessionPhase.Starting || view.Phase == SessionPhase.Switching ||
                    view.Phase == SessionPhase.Applying || view.Phase == SessionPhase.Waiting ?
                    FluxBrandState.Initializing : FluxBrandState.Standby);
            previewChip.Set(view.Chip, view.Tone);
            LayoutPreviewHeader();
            bool showStandby = view.Title.Length != 0;
            preview.StandbyTitle = showStandby ? view.Title : null;
            preview.StandbyContext = view.Context.Length == 0 ? null : view.Context;
            preview.StandbyDetail = view.Detail;
            preview.StandbyAccent = StatusChip.ToneColor(view.Tone == PrismTone.Idle ? PrismTone.Busy : view.Tone);
            preview.StandbyIcon = view.Icon;
            preview.SetupChecks = view.Checks;
            preview.AccessibleDescription = view.Chip + ". " + view.Title + " " + view.Context + " " + view.Detail;
            preview.Invalidate();
            standbyActions.SuspendLayout();
            while (standbyActions.Controls.Count != 0) standbyActions.Controls[0].Dispose();
            bool first = true;
            foreach (var action in view.Actions)
            {
                var act = action.Value;
                var button = new FluxButton { Text = action.Key, Kind = first ? FluxButtonKind.Primary : FluxButtonKind.Secondary,
                    BackColor = Ui.Ink, Height = Ui.S(40), Margin = new Padding(Ui.S(5), 0, Ui.S(5), 0),
                    Pill = true, AccessibleName = action.Key,
                    TabIndex = first ? 1 : 2,
                    Width = TextRenderer.MeasureText(action.Key, Ui.Button).Width + Ui.S(40) };
                button.Click += (s, e) => act();
                standbyActions.Controls.Add(button);
                first = false;
            }
            standbyActions.ResumeLayout(true);
            SyncStandbyActions();

            bool sessionVisible = engine != null || view.Phase == SessionPhase.Fault;
            headerSession.Set(view.Chip, view.Tone);
            headerSession.Visible = sessionVisible && destination != DestStudio;
            headerStop.Visible = showStop;
            headerVoice.Set(voiceMuted ? "Voice muted" : voiceRunning ? "Voice active" : "Voice stopped",
                voiceMuted ? PrismTone.Warning : voiceRunning ? PrismTone.Live : PrismTone.Idle);
            headerVoice.Visible = voiceRunning && destination != DestVoice && !(destination == DestStudio && voiceStripShown);
            LayoutHeader();
        }

        // Session-transition hooks (called from Studio.cs lifecycle code).
        private void OnSessionStarted()
        {
            sessionSerial++;
            sessionHadFrame = false;
            lastSessionFault = null;
            faultDetailsOpen = false;
            presentationKey = null;
        }

        private void OnSessionFault(string message)
        {
            lastSessionFault = new SessionFault { Message = message, Device = CameraName(), Serial = sessionSerial };
            presentationKey = null;
        }
    }

    // Plain measured footer readout.  Unlike the former painted meta string this
    // control owns an explicit measured region; it is intentionally not a button,
    // carries no chevron, and exposes the same text to accessibility.
    internal sealed class StudioMetricReadout : Control
    {
        private string valueText = "—";
        private Color valueColor = Ui.Muted;
        private int emphasis;

        public StudioMetricReadout()
        {
            SetStyle(ControlStyles.UserPaint | ControlStyles.AllPaintingInWmPaint |
                ControlStyles.OptimizedDoubleBuffer | ControlStyles.ResizeRedraw, true);
            BackColor = Prism.Panel;
            AccessibleRole = AccessibleRole.StaticText;
            TabStop = false;
        }

        public void SetValue(string text, Color color, int emphasisLevel)
        {
            text = string.IsNullOrEmpty(text) ? "—" : text;
            if (valueText == text && valueColor == color && emphasis == emphasisLevel) return;
            valueText = text;
            valueColor = color;
            emphasis = emphasisLevel;
            AccessibleName = valueText;
            Invalidate();
        }

        public static int PreferredWidth(bool transform)
        {
            string sample = transform ? "Transform 120.0 fps" : "Capture 120 fps requested";
            int stalled = TextRenderer.MeasureText("Transform stalled", Ui.SmallStrong).Width;
            int normal = TextRenderer.MeasureText(sample, Ui.SmallStrong).Width;
            return Math.Max(normal, stalled) + Ui.S(10);
        }

        protected override void OnPaint(PaintEventArgs e)
        {
            var g = e.Graphics;
            var material = Parent as PrismPanel;
            if (material != null) material.PaintBackdrop(g, this);
            else using (var brush = new SolidBrush(BackColor)) g.FillRectangle(brush, ClientRectangle);
            Color color = SystemInformation.HighContrast ? (Enabled ? SystemColors.ControlText : SystemColors.GrayText) :
                Enabled ? valueColor : Ui.Faint;
            // Grayscale antialiasing keeps neutral glyph edges neutral on
            // ClearType displays as well as in captured telemetry evidence.
            g.TextRenderingHint = System.Drawing.Text.TextRenderingHint.AntiAliasGridFit;
            int split = valueText.IndexOf(' ');
            if (split > 0 && split < valueText.Length - 1)
            {
                string label = valueText.Substring(0, split);
                string number = valueText.Substring(split + 1);
                const TextFormatFlags flags = TextFormatFlags.NoPadding | TextFormatFlags.SingleLine |
                    TextFormatFlags.VerticalCenter | TextFormatFlags.NoPrefix;
                var size = new Size(int.MaxValue, Height);
                int labelW = TextRenderer.MeasureText(g, label, Ui.Small, size, flags).Width;
                int numberW = TextRenderer.MeasureText(g, number, Ui.SmallStrong, size, flags).Width;
                int inset = Ui.S(4);
                int badgeX = inset + labelW + Ui.S(8);
                int available = Width - badgeX - Ui.S(2);
                int badgeW = Math.Min(available, numberW + Ui.S(16));
                bool contrast = SystemInformation.HighContrast;
                // Keep the caption on the neutral token. Brightening it causes
                // red subpixel fringes even when the metric has no reading.
                Color caption = contrast || !Enabled ? color : Ui.Muted;
                if (badgeW < numberW || Height < Ui.SmallStrong.Height + Ui.S(4))
                {
                    TextRenderer.DrawText(g, valueText, Ui.SmallStrong, ClientRectangle, color, flags | TextFormatFlags.EndEllipsis);
                }
                else
                {
                    int h = Math.Min(Height - 2, Ui.SmallStrong.Height + Ui.S(10));
                    var badge = new Rectangle(badgeX, (Height - h) / 2, badgeW, h);
                    if (!contrast)
                    {
                        var state = g.Save();
                        g.SmoothingMode = System.Drawing.Drawing2D.SmoothingMode.AntiAlias;
                        using (var path = Ui.Rounded(badge, Ui.S(7)))
                        using (var fill = new SolidBrush(Color.FromArgb(22, color)))
                        using (var edge = new Pen(Color.FromArgb(52, color)))
                        {
                            g.FillPath(fill, path);
                            g.DrawPath(edge, path);
                        }
                        g.Restore(state);
                    }
                    TextRenderer.DrawText(g, label, Ui.Small, new Rectangle(inset, 0, labelW + 2, Height), caption, flags);
                    TextRenderer.DrawText(g, number, Ui.SmallStrong, badge, color, flags | TextFormatFlags.HorizontalCenter);
                }
            }
            else
                TextRenderer.DrawText(g, valueText, Ui.SmallStrong, new Rectangle(0, 0, Width, Height), color,
                    TextFormatFlags.Left | TextFormatFlags.VerticalCenter | TextFormatFlags.NoPrefix | TextFormatFlags.EndEllipsis);
            if (emphasis > 0 && Enabled)
            {
                int y = Height / 2 + Ui.S(9);
                using (var pen = new Pen(Ui.Blend(Prism.Panel, color, .82), Math.Max(1, Ui.S(1))))
                {
                    if (emphasis == 1)
                    {
                        for (int x = 0; x < Math.Min(Width, Ui.S(44)); x += Ui.S(7))
                            g.DrawLine(pen, x, y, Math.Min(x + Ui.S(4), Width), y);
                    }
                    else
                    {
                        g.DrawLine(pen, 0, y, Math.Min(Width, Ui.S(44)), y);
                        g.DrawLine(pen, 0, y + Ui.S(2), Math.Min(Width, Ui.S(44)), y + Ui.S(2));
                    }
                }
            }
        }
    }

    // Direct privacy-cut switch.  This is a single keyboard-focusable check
    // control whose activation routes to TogglePrivacyCut through the owner;
    // the visual switch is state, not a second command path.
    internal sealed class PrivacyCutControl : Control
    {
        private bool cut;
        private bool hover;
        public event EventHandler Activated;

        public PrivacyCutControl()
        {
            SetStyle(ControlStyles.UserPaint | ControlStyles.AllPaintingInWmPaint |
                ControlStyles.OptimizedDoubleBuffer | ControlStyles.ResizeRedraw | ControlStyles.Selectable, true);
            BackColor = Prism.Panel;
            TabStop = true;
            Cursor = Cursors.Hand;
            AccessibleRole = AccessibleRole.CheckButton;
            Size = new Size(Ui.S(158), Ui.S(42));
            UpdateAccessibility();
        }

        public bool Cut
        {
            get { return cut; }
            set
            {
                if (cut == value) return;
                cut = value;
                UpdateAccessibility();
                Invalidate();
            }
        }

        private void UpdateAccessibility()
        {
            AccessibleName = cut ? "Privacy cut on" : "Privacy cut off";
            AccessibleDescription = "Activate to " + (cut ? "release" : "engage") +
                " the privacy cut. Ctrl+M invokes the same command. Engaging blacks clean output and silences program voice immediately.";
        }

        internal static string Caption(bool cut, int width)
        {
            string state = cut ? "ON" : "OFF";
            return width < Ui.S(174) ? "Cut " + state : "Privacy cut " + state;
        }

        internal static int TextChromeWidth()
        {
            return Ui.S(8) + Ui.S(18) + Ui.S(6) + Ui.S(6) + Ui.S(30) + Ui.S(8);
        }

        private void Fire()
        {
            if (!Enabled) return;
            var handler = Activated;
            if (handler != null) handler(this, EventArgs.Empty);
        }

        protected override void OnMouseEnter(EventArgs e) { hover = true; Invalidate(); base.OnMouseEnter(e); }
        protected override void OnMouseLeave(EventArgs e) { hover = false; Invalidate(); base.OnMouseLeave(e); }
        protected override void OnClick(EventArgs e) { Fire(); base.OnClick(e); }
        protected override void OnKeyDown(KeyEventArgs e)
        {
            if (e.KeyCode == Keys.Space || e.KeyCode == Keys.Enter)
            {
                Fire();
                e.SuppressKeyPress = true;
                e.Handled = true;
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
            var material = Parent as PrismPanel;
            if (material != null) material.PaintBackdrop(g, this);
            else using (var brush = new SolidBrush(BackColor)) g.FillRectangle(brush, ClientRectangle);
            var frame = new Rectangle(0, 0, Width - 1, Height - 1);
            bool highContrast = SystemInformation.HighContrast;
            Color accent = highContrast ? SystemColors.ControlText : cut ? Ui.Error : Ui.Muted;
            Color fill = highContrast ? (Enabled ? SystemColors.Control : SystemColors.ControlLight) :
                !Enabled ? Ui.Carbon : cut ? Ui.Blend(Ui.Carbon, Ui.Error, .20) :
                Ui.Blend(Ui.Carbon, Ui.Spectral, hover ? .045 : .018);
            using (var path = Ui.Rounded(frame, Ui.S(8)))
            {
                if (highContrast) Ui.FillPath(g, path, fill);
                else using (var brush = new LinearGradientBrush(frame, Ui.Blend(fill, Color.White, hover ? .035 : .015),
                    Ui.Blend(fill, Ui.Ink, .10), 90f))
                    g.FillPath(brush, path);
                Ui.StrokePath(g, path, highContrast ? SystemColors.ControlText :
                    !Enabled ? Ui.StructureSoft : Ui.Blend(Prism.Edge, accent, cut ? .66 : hover ? .42 : .24), cut ? 1.35f : 1f);
            }
            int iconSize = Ui.S(18);
            int x = Ui.S(8);
            Color iconColor = highContrast ? (Enabled ? SystemColors.ControlText : SystemColors.GrayText) : !Enabled ? Ui.Faint : cut ? Ui.Error : Ui.GoldDim;
            FluxIcons.Draw(g, FluxIcon.Shield, new Rectangle(x, (Height - iconSize) / 2, iconSize, iconSize), iconColor, Math.Max(1.5f, Ui.S(1.5f)));
            x += iconSize + Ui.S(6);
            int switchW = Ui.S(30), switchH = Ui.S(18);
            var sw = new Rectangle(Width - Ui.S(8) - switchW, (Height - switchH) / 2, switchW, switchH);
            string caption = Caption(cut, Width);
            TextRenderer.DrawText(g, caption, Ui.SmallStrong,
                new Rectangle(x, 0, Math.Max(4, sw.X - Ui.S(6) - x), Height), highContrast ? (Enabled ? SystemColors.ControlText : SystemColors.GrayText) : !Enabled ? Ui.Faint : cut ? Ui.Error : Prism.Text,
                TextFormatFlags.Left | TextFormatFlags.VerticalCenter | TextFormatFlags.NoPrefix | TextFormatFlags.EndEllipsis);
            Color track = highContrast ? SystemColors.ControlDark : !Enabled ? Ui.Carbon : cut ? Ui.Error : Ui.StructureSoft;
            using (var path = Ui.Rounded(sw, sw.Height / 2))
            {
                Ui.FillPath(g, path, track);
                Ui.StrokePath(g, path, Ui.Blend(track, Color.White, cut ? .18 : .08), 1f);
            }
            int knob = sw.Height - Ui.S(6);
            int kx = cut ? sw.Right - knob - Ui.S(3) : sw.Left + Ui.S(3);
            using (var brush = new SolidBrush(highContrast ? SystemColors.ControlText : !Enabled ? Ui.Faint : Color.White))
                g.FillEllipse(brush, kx, sw.Y + Ui.S(3), knob, knob);
            if (Focused) Prism.FocusRing(g, Rectangle.Inflate(frame, -Ui.S(2), -Ui.S(2)));
        }
    }

    // Compact operator-voice presentation for Studio.  It is strictly a
    // presenter: production code fills this snapshot from existing telemetry
    // and lifecycle state, and this control never starts or queries a host.
    internal sealed class VoiceStudioStrip : Control
    {
        internal sealed class Presentation
        {
            public string Status = "";
            public string Model = "";
            public bool Failure;
            public bool Stale;
            public bool Muted;
            public bool PrivacyCut;
            public bool AmbientOpen;
            public bool AmbientArmed;
            public bool InputAvailable;
            public bool OutputAvailable;
            public double InputDb = -100.0;
            public double OutputDb = -100.0;
            public double InputPeakDb = -100.0;
            public double OutputPeakDb = -100.0;
            public double LatencyMs = -1.0;
        }

        private Presentation presentation = new Presentation();
        private readonly FluxButton muteButton;
        private bool hover;
        public event EventHandler OpenVoiceRequested;
        public event EventHandler MuteRequested;

        public VoiceStudioStrip()
        {
            SetStyle(ControlStyles.UserPaint | ControlStyles.AllPaintingInWmPaint |
                ControlStyles.OptimizedDoubleBuffer | ControlStyles.ResizeRedraw | ControlStyles.Selectable, true);
            BackColor = Prism.Panel;
            TabStop = true;
            Cursor = Cursors.Hand;
            AccessibleRole = AccessibleRole.PushButton;
            muteButton = new FluxButton { Text = "Mute", Icon = FluxIcon.Microphone, Kind = FluxButtonKind.Secondary,
                BackColor = Prism.Panel, TextAlignCenteredWithIcon = true, AccessibleName = "Mute program voice output" };
            muteButton.Click += (s, e) => {
                var handler = MuteRequested;
                if (handler != null) handler(this, EventArgs.Empty);
            };
            Controls.Add(muteButton);
            UpdateAccessibility();
        }

        internal Presentation Current { get { return presentation; } }
        internal FluxButton MuteButton { get { return muteButton; } }

        internal void SetPresentation(Presentation value)
        {
            presentation = value ?? new Presentation();
            bool effectiveMute = presentation.Muted || presentation.PrivacyCut;
            muteButton.Text = effectiveMute ? "Muted" : "Mute";
            muteButton.Kind = effectiveMute ? FluxButtonKind.Primary : FluxButtonKind.Secondary;
            muteButton.Enabled = Enabled && !presentation.PrivacyCut;
            muteButton.AccessibleName = effectiveMute ? "Unmute program voice output" : "Mute program voice output";
            muteButton.AccessibleDescription = presentation.PrivacyCut ?
                "Program voice is already silenced by the privacy cut. Release the privacy cut with Ctrl+M or the footer switch." :
                "Uses the same program mute path as the Voice workspace; monitoring and saved acoustic settings are independent.";
            UpdateAccessibility();
            Invalidate();
        }

        private void UpdateAccessibility()
        {
            string latency = presentation.LatencyMs >= 0 ? ", estimated voice latency " +
                presentation.LatencyMs.ToString("0", CultureInfo.InvariantCulture) + " milliseconds" : "";
            string levels = (presentation.InputAvailable ? ", input " + presentation.InputDb.ToString("0.0", CultureInfo.InvariantCulture) + " dBFS" : ", input level unavailable") +
                (presentation.OutputAvailable ? ", output " + presentation.OutputDb.ToString("0.0", CultureInfo.InvariantCulture) + " dBFS" : ", output level unavailable");
            string ambient = presentation.AmbientOpen ? ", real room audio passing" :
                presentation.AmbientArmed && (presentation.Muted || presentation.PrivacyCut) ? ", ambient passthrough suppressed" :
                presentation.AmbientArmed ? ", ambient passthrough armed" : "";
            AccessibleName = "Voice status: " + (presentation.Status.Length == 0 ? "unknown" : presentation.Status) +
                (presentation.Model.Length == 0 ? "" : ", model " + presentation.Model) + latency + levels + ambient + ". Opens Voice.";
        }

        protected override void OnLayout(LayoutEventArgs e)
        {
            base.OnLayout(e);
            int h = Math.Max(Ui.S(24), Math.Min(Height - Ui.S(14), Ui.S(36)));
            int w = Math.Max(Ui.S(76), Ui.S(88));
            muteButton.SetBounds(Width - Ui.S(12) - w, (Height - h) / 2, w, h);
        }

        protected override void OnMouseEnter(EventArgs e) { hover = true; Invalidate(); base.OnMouseEnter(e); }
        protected override void OnMouseLeave(EventArgs e) { hover = false; Invalidate(); base.OnMouseLeave(e); }
        protected override void OnGotFocus(EventArgs e) { Invalidate(); base.OnGotFocus(e); }
        protected override void OnLostFocus(EventArgs e) { Invalidate(); base.OnLostFocus(e); }
        protected override void OnEnabledChanged(EventArgs e) { muteButton.Enabled = Enabled && !presentation.PrivacyCut; Invalidate(); base.OnEnabledChanged(e); }

        protected override void OnClick(EventArgs e)
        {
            var handler = OpenVoiceRequested;
            if (handler != null) handler(this, EventArgs.Empty);
            base.OnClick(e);
        }

        protected override void OnKeyDown(KeyEventArgs e)
        {
            if (e.KeyCode == Keys.Enter || e.KeyCode == Keys.Space)
            {
                var handler = OpenVoiceRequested;
                if (handler != null) handler(this, EventArgs.Empty);
                e.SuppressKeyPress = true;
                e.Handled = true;
            }
            base.OnKeyDown(e);
        }

        private static double MeterLevel(double db)
        {
            if (double.IsNaN(db) || double.IsInfinity(db)) return 0;
            return Math.Max(0, Math.Min(1, (Math.Max(-90, Math.Min(0, db)) + 60) / 60.0));
        }

        private void PaintMeter(Graphics g, Rectangle bounds, string label, bool available, double db, double peakDb)
        {
            int labelW = Math.Max(Ui.S(42), TextRenderer.MeasureText(label, Ui.Small).Width + Ui.S(5));
            TextRenderer.DrawText(g, label, Ui.Small, new Rectangle(bounds.X, bounds.Y, labelW, bounds.Height), SystemInformation.HighContrast ? SystemColors.ControlText : Ui.Muted,
                TextFormatFlags.Left | TextFormatFlags.VerticalCenter | TextFormatFlags.NoPrefix);
            var bar = new Rectangle(bounds.X + labelW, bounds.Y + (bounds.Height - Ui.S(14)) / 2,
                Math.Max(Ui.S(24), bounds.Width - labelW), Ui.S(14));
            int segments = Math.Max(8, bar.Width / Ui.S(6));
            double step = bar.Width / (double)segments;
            double level = available ? MeterLevel(db) : 0;
            for (int i = 0; i < segments; i++)
            {
                double t = (i + .5) / segments;
                bool lit = available && t <= level;
                Color hot = SystemInformation.HighContrast ? SystemColors.Highlight :
                    t > .90 ? Ui.Error : t > .75 ? Ui.Warning : Ui.Gold;
                Color color = SystemInformation.HighContrast ? (lit ? SystemColors.Highlight : SystemColors.ControlDark) :
                    lit ? hot : available ? Ui.Blend(Prism.Panel, hot, .11) : Ui.Blend(Prism.Panel, Ui.Muted, .045);
                int x = bar.X + (int)Math.Round(i * step);
                using (var path = Ui.Rounded(new Rectangle(x, bar.Y, Math.Max(2, (int)step - Ui.S(2)), bar.Height), Ui.S(2)))
                    Ui.FillPath(g, path, color);
            }
            if (available && peakDb > -59.5)
            {
                int px = bar.X + (int)Math.Round(MeterLevel(peakDb) * bar.Width);
                using (var pen = new Pen(SystemInformation.HighContrast ? SystemColors.ControlText : Prism.Text, Math.Max(1f, Ui.S(1f))))
                    g.DrawLine(pen, px, bar.Y - Ui.S(1), px, bar.Bottom + Ui.S(1));
            }
        }

        protected override void OnPaint(PaintEventArgs e)
        {
            var g = e.Graphics;
            g.SmoothingMode = SmoothingMode.AntiAlias;
            var material = Parent as PrismPanel;
            if (material != null) material.PaintBackdrop(g, this);
            else using (var brush = new SolidBrush(BackColor)) g.FillRectangle(brush, ClientRectangle);
            var frame = new Rectangle(0, 0, Width - 1, Height - 1);
            bool ambient = presentation.AmbientOpen && !presentation.Muted && !presentation.PrivacyCut;
            bool audibleLive = !presentation.Failure && !presentation.PrivacyCut && !presentation.Muted &&
                (ambient || presentation.OutputAvailable);
            Color stateColor = presentation.Failure || presentation.PrivacyCut ? Ui.Error :
                ambient ? Ui.Warning : presentation.Muted ? Ui.Muted :
                presentation.Stale ? Ui.Warning : audibleLive ? Ui.Success : Ui.Warning;
            bool highContrast = SystemInformation.HighContrast;
            if (highContrast) stateColor = SystemColors.ControlText;
            using (var path = Ui.Rounded(frame, Ui.S(9)))
            {
                if (highContrast) Ui.FillPath(g, path, SystemColors.Control);
                else
                {
                    Color fill = Ui.Blend(Prism.Panel, presentation.Failure ? Ui.Error : ambient ? Ui.Warning : Ui.Gold,
                        presentation.Failure ? .075 : ambient ? .055 : hover ? .050 : .026);
                    using (var brush = new LinearGradientBrush(frame, Ui.Blend(fill, Color.White, .018), Ui.Blend(fill, Ui.Ink, .10), 90f))
                        g.FillPath(brush, path);
                }
                Ui.StrokePath(g, path, highContrast ? SystemColors.ControlText :
                    Ui.Blend(Prism.Edge, stateColor, presentation.Failure || ambient ? .42 : .18 + .10 * (hover ? 1 : 0)), 1f);
            }

            int pad = Ui.S(13);
            int x = pad;
            int brandIcon = Ui.S(20);
            FluxIcons.Draw(g, FluxIcon.Wave, new Rectangle(x, (Height - brandIcon) / 2, brandIcon, brandIcon), Ui.GoldDim, Math.Max(1.5f, Ui.S(1.5f)));
            x += brandIcon + Ui.S(7);
            TextRenderer.DrawText(g, "Voice", Ui.SmallStrong, new Rectangle(x, 0, Ui.S(72), Height), highContrast ? SystemColors.ControlText : Prism.Text,
                TextFormatFlags.Left | TextFormatFlags.VerticalCenter | TextFormatFlags.NoPrefix);
            x += Ui.S(76);
            using (var brush = new SolidBrush(stateColor))
                g.FillEllipse(brush, x, Height / 2 - Ui.S(4), Ui.S(8), Ui.S(8));
            x += Ui.S(13);

            int right = muteButton.Visible ? muteButton.Left - Ui.S(12) : Width - pad;
            string status = presentation.Status.Length == 0 ? "Voice state unknown" : presentation.Status;
            // State and the mute action outrank every optional readout.  The
            // caption receives first allocation and is ellipsized before it can
            // ever approach the button; model, meters and latency then yield in
            // that order as width tightens.
            int maxStatusW = Math.Max(Ui.S(42), right - x - Ui.S(8));
            int statusW = Math.Min(Math.Min(Ui.S(260), maxStatusW),
                TextRenderer.MeasureText(status, Ui.SmallStrong).Width + Ui.S(4));
            TextRenderer.DrawText(g, status, Ui.SmallStrong, new Rectangle(x, 0, statusW, Height), stateColor,
                TextFormatFlags.Left | TextFormatFlags.VerticalCenter | TextFormatFlags.NoPrefix | TextFormatFlags.EndEllipsis);
            x += statusW + Ui.S(11);

            bool showLatency = right - x > Ui.S(430);
            bool showModel = presentation.Model.Length != 0 && right - x > Ui.S(330);
            if (showModel)
            {
                int modelW = Math.Min(Ui.S(145), Math.Max(Ui.S(58), TextRenderer.MeasureText(presentation.Model, Ui.Small).Width + Ui.S(4)));
                TextRenderer.DrawText(g, presentation.Model, Ui.Small, new Rectangle(x, 0, modelW, Height), highContrast ? SystemColors.ControlText : Prism.Text,
                    TextFormatFlags.Left | TextFormatFlags.VerticalCenter | TextFormatFlags.NoPrefix | TextFormatFlags.EndEllipsis);
                x += modelW + Ui.S(12);
            }
            string latencyText = "Est. latency  " + (presentation.LatencyMs >= 0 ? presentation.LatencyMs.ToString("0", CultureInfo.InvariantCulture) : "—") + " ms";
            int latencyW = showLatency ? Math.Max(Ui.S(112), TextRenderer.MeasureText(latencyText, Ui.Small).Width + Ui.S(8)) : 0;
            int meterSpace = Math.Max(0, right - x - latencyW - Ui.S(12));
            if (showLatency && meterSpace < Ui.S(148))
            {
                // Meters are operationally more important than the latency
                // estimate; drop latency first and re-measure before folding
                // the level pair away.
                showLatency = false;
                latencyW = 0;
                meterSpace = Math.Max(0, right - x - Ui.S(12));
            }
            bool showMeters = meterSpace >= Ui.S(148);
            int meterW = showMeters ? Math.Max(Ui.S(56), Math.Min(Ui.S(122), (meterSpace - Ui.S(12)) / 2)) : 0;
            if (showMeters)
            {
                PaintMeter(g, new Rectangle(x, 0, meterW, Height), "INPUT", presentation.InputAvailable,
                    presentation.InputDb, presentation.InputPeakDb);
                x += meterW + Ui.S(12);
                PaintMeter(g, new Rectangle(x, 0, meterW, Height), "OUTPUT", presentation.OutputAvailable,
                    presentation.OutputDb, presentation.OutputPeakDb);
                x += meterW + Ui.S(12);
            }
            if (showLatency && x + latencyW <= right)
            {
                TextRenderer.DrawText(g, latencyText, Ui.Small, new Rectangle(x, 0, latencyW, Height), highContrast ? SystemColors.ControlText : Ui.Muted,
                    TextFormatFlags.Left | TextFormatFlags.VerticalCenter | TextFormatFlags.NoPrefix | TextFormatFlags.EndEllipsis);
            }
            if (ambient)
            {
                using (var pen = new Pen(Ui.Warning, Math.Max(1f, Ui.S(1f))))
                    g.DrawLine(pen, pad, frame.Bottom - Ui.S(2), Math.Min(right, pad + Ui.S(260)), frame.Bottom - Ui.S(2));
            }
            if (Focused) Prism.FocusRing(g, Rectangle.Inflate(frame, -Ui.S(2), -Ui.S(2)));
        }
    }

    // Camera selector: icon, caption and a trailing chevron.
    internal sealed class PrismSelect : FluxButton
    {
        public string Caption = "";
        public string AccessiblePrefix = "Selection";
        public bool Attention;

        public PrismSelect()
        {
            Kind = FluxButtonKind.Secondary;
            BackColor = Prism.Panel;
        }

        protected override void OnPaint(PaintEventArgs e)
        {
            Text = "";
            base.OnPaint(e);
            var g = e.Graphics;
            int left = Ui.S(14) + IconSize + Ui.S(10);
            int chevron = Ui.S(14);
            DrawMarqueeText(g, Caption, Font, new Rectangle(left, 0, Width - left - chevron - Ui.S(16), Height),
                Attention ? Ui.Warning : Enabled ? Prism.Text : Ui.Faint,
                TextFormatFlags.VerticalCenter | TextFormatFlags.Left | TextFormatFlags.NoPrefix | TextFormatFlags.EndEllipsis);
            FluxIcons.Draw(g, FluxIcon.ChevronDown, new Rectangle(Width - chevron - Ui.S(12), (Height - chevron) / 2, chevron, chevron), Ui.Muted);
            AccessibleName = AccessiblePrefix + ": " + Caption;
        }
    }

    // Active identity plate in "Your look": portrait, name, state and a
    // chevron that opens the quick switcher.  One focus stop.
    internal sealed class IdentityPlate : Control
    {
        private string name = "", sub = "", facePath;
        private Color subColor = Ui.Muted;
        private readonly MotionChannels motion;
        private Portal owner;
        public event EventHandler Activated;

        public IdentityPlate()
        {
            SetStyle(ControlStyles.UserPaint | ControlStyles.AllPaintingInWmPaint |
                ControlStyles.OptimizedDoubleBuffer | ControlStyles.ResizeRedraw | ControlStyles.Selectable, true);
            TabStop = true;
            BackColor = Prism.Panel;
            Cursor = Cursors.Hand;
            AccessibleRole = AccessibleRole.ButtonDropDown;
            motion = new MotionChannels(this);
        }

        internal void Set(string identity, string state, Color stateColor, string face, Portal host)
        {
            name = identity ?? "";
            sub = state ?? "";
            subColor = stateColor;
            facePath = face;
            owner = host;
            AccessibleName = "Identity: " + name + ", " + sub + ". Opens the identity switcher.";
            OverflowTip.Set(this, string.IsNullOrEmpty(sub) ? name : name + "\n" + sub);
            Invalidate();
        }

        protected override void OnMouseEnter(EventArgs e) { motion.Hover.To(1, Motion.HoverMs); Invalidate(); base.OnMouseEnter(e); }
        protected override void OnMouseLeave(EventArgs e) { motion.Hover.To(0, Motion.HoverMs); motion.Press.To(0, Motion.PressMs); Invalidate(); base.OnMouseLeave(e); }
        protected override void OnMouseDown(MouseEventArgs e) { if (e.Button == MouseButtons.Left) motion.Press.To(1, Motion.PressMs); base.OnMouseDown(e); }
        protected override void OnGotFocus(EventArgs e) { Invalidate(); base.OnGotFocus(e); }
        protected override void OnLostFocus(EventArgs e) { Invalidate(); base.OnLostFocus(e); }

        private void Fire() { var h = Activated; if (h != null) h(this, EventArgs.Empty); }

        protected override void OnMouseUp(MouseEventArgs e)
        {
            motion.Press.To(0, Motion.PressMs);
            if (e.Button == MouseButtons.Left) Fire();
            base.OnMouseUp(e);
        }

        protected override void OnKeyDown(KeyEventArgs e)
        {
            if (e.KeyCode == Keys.Enter || e.KeyCode == Keys.Space || e.KeyCode == Keys.Down && e.Alt) { Fire(); e.Handled = true; }
            base.OnKeyDown(e);
        }

        protected override void OnPaint(PaintEventArgs e)
        {
            var g = e.Graphics;
            // Show the real ancestor material through the rounded corners instead
            // of a flat square of BackColor (even when hosted in FluxScrollView).
            if (!PrismPanel.PaintAncestorBackdrop(g, this))
                using (var brush = new SolidBrush(BackColor)) g.FillRectangle(brush, ClientRectangle);
            g.SmoothingMode = SmoothingMode.AntiAlias;
            var frame = new Rectangle(0, 0, Width - 1, Height - 1);
            double hoverAmount = motion.HoverValue;
            double pressAmount = motion.PressValue;
            using (var path = Materials.MachinedEdge(frame, Ui.S(10)))
            {
                if (!Prism.HighContrast)
                {
                    var materialState = g.Save();
                    g.SetClip(path);
                    Materials.PaintSatinButton(g, frame, false);
                    using (var brush = new LinearGradientBrush(frame,
                        Color.FromArgb((int)(10 + 15 * hoverAmount), Ui.Spectral),
                        Color.FromArgb((int)(10 + 12 * pressAmount), Ui.Ink), 72f))
                        g.FillRectangle(brush, frame);
                    Materials.PaintGlow(g, frame, Ui.Gold, (int)(5 + 10 * hoverAmount), .20, .18, .48, .70);
                    g.Restore(materialState);
                }
                else Ui.FillPath(g, path, SystemColors.Control);
                Ui.StrokePath(g, path, Prism.HighContrast ? SystemColors.ControlText :
                    Ui.Blend(Prism.Edge, Ui.Gold, .16 + .28 * hoverAmount), 1.1f);
                if (!Prism.HighContrast)
                {
                    var spine = new Rectangle(frame.X + Ui.S(3), frame.Y + Ui.S(9),
                        Math.Max(2, Ui.S(2)), Math.Max(1, frame.Height - Ui.S(18)));
                    using (var spineBrush = new LinearGradientBrush(spine,
                        Color.FromArgb(34, Ui.Gold), Color.FromArgb((int)(82 + 40 * hoverAmount), Ui.Gold), 90f))
                    using (var spinePath = Ui.Rounded(spine, 2))
                        g.FillPath(spineBrush, spinePath);
                }
            }
            int thumb = Math.Min(Ui.S(52), Math.Max(Ui.S(38), Height - Ui.S(16)));
            var art = new Rectangle(Ui.S(10), (Height - thumb) / 2, thumb, thumb);
            Image image = owner == null || facePath == null ? null : owner.PortraitThumb(facePath, art.Size);
            using (var path = Ui.Rounded(art, Ui.S(9)))
            {
                if (image != null)
                {
                    var state = g.Save();
                    g.SetClip(path);
                    g.InterpolationMode = InterpolationMode.HighQualityBicubic;
                    g.DrawImage(image, art);
                    g.Restore(state);
                }
                else
                {
                    Ui.FillPath(g, path, Prism.Panel);
                    FluxIcons.Draw(g, FluxIcon.Person, Rectangle.Inflate(art, -thumb / 4, -thumb / 4), Ui.Faint);
                }
                Ui.StrokePath(g, path, image != null ? Ui.Blend(Ui.GoldDim, Ui.Gold, .45 + .22 * hoverAmount) : Prism.Edge, 1.15f);
            }
            int x = art.Right + Ui.S(10);
            int disclosureSize = Ui.S(22);
            var disclosure = new Rectangle(Width - Ui.S(8) - disclosureSize,
                (Height - disclosureSize) / 2, disclosureSize, disclosureSize);
            int w = Math.Max(8, disclosure.X - Ui.S(4) - x);
            int nameH = Ui.S(21), subH = Ui.S(17);
            int textY = Math.Max(Ui.S(4), (Height - nameH - subH) / 2);
            TextRenderer.DrawText(g, Prism.Ellipsize(name, Prism.Name, w), Prism.Name, new Rectangle(x, textY, w, nameH), Prism.Text,
                TextFormatFlags.Left | TextFormatFlags.VerticalCenter | TextFormatFlags.NoPrefix);
            int subY = textY + nameH + Ui.S(1);
            int dot = Math.Max(Ui.S(5), 5);
            using (var dotBrush = new SolidBrush(Color.FromArgb(subColor.A, subColor)))
                g.FillEllipse(dotBrush, x, subY + (subH - dot) / 2 + 1, dot, dot);
            TextRenderer.DrawText(g, sub, Ui.Small, new Rectangle(x + dot + Ui.S(5), subY,
                Math.Max(8, w - dot - Ui.S(5)), subH), subColor,
                TextFormatFlags.Left | TextFormatFlags.VerticalCenter | TextFormatFlags.NoPrefix | TextFormatFlags.EndEllipsis);
            bool hot = hoverAmount > .30 || Focused;
            if (hot)
                using (var disclosurePath = Ui.Rounded(disclosure, disclosure.Width / 2))
                {
                    Ui.FillPath(g, disclosurePath, Ui.Blend(Ui.Carbon, Ui.Gold, .16));
                    Ui.StrokePath(g, disclosurePath, Ui.Blend(Prism.Edge, Ui.Gold, .48), 1f);
                }
            int chevron = Ui.S(14);
            FluxIcons.Draw(g, FluxIcon.ChevronDown,
                new Rectangle(disclosure.X + (disclosure.Width - chevron) / 2,
                    disclosure.Y + (disclosure.Height - chevron) / 2, chevron, chevron),
                hot ? Ui.GoldDim : Ui.Blend(Ui.Muted, Ui.Spectral, .18), Math.Max(1.6f, Ui.S(1.6f)));
            if (Focused) Prism.FocusRing(g, Rectangle.Inflate(frame, -Ui.S(3), -Ui.S(3)));
        }
    }
}
