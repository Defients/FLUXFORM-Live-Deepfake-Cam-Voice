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
    //   3. Starting     engine running, no verified frame yet in this session
    //   4. Switching    identity transition veil active
    //   5. Applying     strict apply barrier in flight
    //   6. Waiting      worker reports the camera is reconnecting / stale
    //   7. Live         fresh, verified transformed frame (demo labelled)
    //   8. Holding      verified frame held under the output policy
    //   9. Passthrough  explicit Live Camera policy showing the camera frame
    //  10. Blocked      no face / identity rejected / neutral look
    // Only the current Engine instance is ever polled; Stop() detaches the
    // previous instance before disposal, so late packets from an earlier
    // session cannot reach this presenter.
    internal sealed partial class Portal
    {
        private const int DirectorCueCount = 8;
        private PrismPanel lookPanel, studioBar;
        private Label lookSheetTitle;
        private Panel previewHeader, previewBody;
        private PrismPanel cueDeck;
        private Label cueDeckTitle;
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
        private PrismSelect cameraSelect, identitySelect;
        private FluxButton outputButton, outputMenuButton, sessionButton, lookButton, lookClose;
        private Label studioMeta;
        private Rectangle studioMetaBounds;
        private TransformPaceAssessment transformPace;
        private Pen metaPen;
        private Pen pen2Fix() { return metaPen ?? (metaPen = new Pen(Prism.Edge)); }
        private string presentationKey;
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

        private enum SessionPhase { Fault, Standby, Starting, Switching, Applying, Waiting, Live, Holding, Passthrough, ManualCamera, Blocked }

        private sealed class SessionView
        {
            public SessionPhase Phase;
            public string Chip = "", Title = "", Detail = "", Context = "";
            public PrismTone Tone;
            public FluxIcon Icon = FluxIcon.Studio;
            public readonly List<KeyValuePair<string, Action>> Actions = new List<KeyValuePair<string, Action>>();
            public string Key()
            {
                return Phase + "|" + Chip + "|" + Title + "|" + Detail + "|" + Context + "|" + Tone + "|" + string.Join(",", Actions.Select(a => a.Key).ToArray());
            }
        }

        // ---------------- construction ----------------

        private void BuildPreviewCard()
        {
            previewCard = new PrismPanel { Seed = 41, Padding = new Padding(Ui.S(10), Ui.S(6), Ui.S(10), Ui.S(10)) };
            previewHeader = new Panel { Dock = DockStyle.Top, Height = Ui.S(44), BackColor = Prism.Panel };
            previewChip = new StatusChip { BackColor = Prism.Panel, Font = Ui.BodyStrong, AccessibleName = "Camera state" };
            previewChip.Set("Camera off", PrismTone.Idle);
            previewTitle = new Label { Text = "LIVE TRANSFORM", Font = Ui.SmallStrong, ForeColor = Ui.Cyan, BackColor = Prism.Panel,
                AutoSize = false, TextAlign = ContentAlignment.MiddleLeft, UseMnemonic = false, Visible = false };
            previewTitle.TextChanged += (s, e) => { previewTitle.Visible = previewTitle.Text == "FLUX//SPECTRIX"; LayoutPreviewHeader(); };
            previewMeta = new Label { Text = "Fit to frame", Font = Ui.Small, ForeColor = Ui.Muted, BackColor = Prism.Panel,
                AutoSize = false, TextAlign = ContentAlignment.MiddleRight, UseMnemonic = false, AutoEllipsis = true };
            splitCompareButton = new FluxButton { Icon = FluxIcon.Split, IconOnly = true, Kind = FluxButtonKind.Secondary,
                BackColor = Prism.Panel, Enabled = false, AccessibleName = "Split raw and transformed preview" };
            splitCompareButton.Click += (s, e) => ToggleSplitCompare();
            hints.SetToolTip(splitCompareButton, "Compare synchronized raw input and transformed output side by side. Drag the vertical divider in the preview; the clean output shows the same split without a divider.");
            screenshotButton = new FluxButton { Icon = FluxIcon.Camera, IconOnly = true, Kind = FluxButtonKind.Secondary,
                BackColor = Prism.Panel, AccessibleName = "Save screenshot (Ctrl+Shift+S)" };
            screenshotButton.Click += (s, e) => SaveLiveScreenshot();
            hints.SetToolTip(screenshotButton, "Save the current transformed frame at full resolution as a PNG (Ctrl+Shift+S). Overlays are never included.");
            fitButton = new FluxButton { Icon = FluxIcon.Fullscreen, IconOnly = true, Kind = FluxButtonKind.Secondary,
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

            previewBody = new Panel { Dock = DockStyle.Fill, BackColor = Ui.Ink, Margin = new Padding(0), Padding = new Padding(1) };
            previewBody.Paint += PaintViewportChrome;
            // VideoSurface remains the sole owner of media frames; SpectrixSurface
            // is editor-only anatomy shown in the same chrome when offline
            // Refinement inspection is eligible.
            spectrixSurface = new SpectrixSurface { Dock = DockStyle.Fill, BackColor = Ui.Obsidian,
                Visible = false, AccessibleName = "SPECTRIX anatomical inspection viewport" };
            standbyActions = new FlowLayoutPanel { AutoSize = true, AutoSizeMode = AutoSizeMode.GrowAndShrink, BackColor = Color.Black,
                WrapContents = false, FlowDirection = FlowDirection.LeftToRight, Visible = false, Margin = new Padding(0) };
            previewBody.Controls.Add(standbyActions);
            previewBody.Controls.Add(preview);
            previewBody.Controls.Add(spectrixSurface);
            previewBody.Resize += (s, e) => PlaceStandbyActions();
            standbyActions.SizeChanged += (s, e) => PlaceStandbyActions();
            preview.VisibleChanged += (s, e) => RefreshSessionPresentation();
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
            previewMeta.SetBounds(x, 0, Math.Max(10, splitCompareButton.Left - Ui.S(10) - x), h);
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

        private void PlaceStandbyActions()
        {
            if (standbyActions == null || previewBody == null) return;
            int y = previewBody.Height / 2 + Ui.S(118);
            standbyActions.Location = new Point(Math.Max(0, (previewBody.Width - standbyActions.Width) / 2),
                Math.Min(Math.Max(Ui.S(24), previewBody.Height - standbyActions.Height - Ui.S(16)), y));
        }

        private void BuildDirectorPanel()
        {
            cueDeck = new PrismPanel { Seed = 71, AccessibleName = "FLUX//DIRECTOR cue deck" };
            cueDeckTitle = new Label { Text = "Cues", Font = Ui.SmallStrong, ForeColor = Ui.Muted, BackColor = Prism.Panel,
                UseMnemonic = false, AutoSize = false, TextAlign = ContentAlignment.MiddleLeft };
            cueDeck.Controls.Add(cueDeckTitle);
            for (int cueIndex = 0; cueIndex < DirectorCueCount; cueIndex++)
            {
                int localSlot = cueIndex;
                var tile = new CueTile { BackColor = Prism.Panel };
                tile.Activated += (s, e) => ActivateDirectorCue(localSlot);
                tile.MenuRequested += (s, e) => ShowDirectorCueMenu(localSlot, tile);
                hints.SetToolTip(tile, "Director cues apply saved identities through the same verified privacy transition as the wardrobe. Right-click for assignment.");
                cueTiles[cueIndex] = tile;
                cueDeck.Controls.Add(tile);
            }
            cueDeck.Resize += (s, e) => LayoutCueDeck();
            body.Controls.Add(cueDeck);
        }

        private void BuildLookPanel()
        {
            lookPanel = new PrismPanel { Seed = 67 };
            var title = new Label { Text = "Your look", Font = Prism.Display, ForeColor = Prism.Text, BackColor = Prism.Panel,
                UseMnemonic = false, AutoSize = false, TextAlign = ContentAlignment.MiddleLeft, Anchor = AnchorStyles.None };
            lookSheetTitle = title;
            lookClose = new FluxButton { Text = "Close", Kind = FluxButtonKind.Ghost, BackColor = Prism.Panel,
                AccessibleName = "Close your look", Visible = false, Anchor = AnchorStyles.None };
            lookClose.Click += (s, e) => { if (sheetOpen) ToggleSheet(); };
            hints.SetToolTip(lookClose, "Close this sheet. Nothing is saved or discarded; the session keeps the current look.");
            identityPlate = new IdentityPlate { AccessibleName = "Active identity" };
            identityPlate.Activated += (s, e) => ShowIdentityMenu(identityPlate, new Point(0, identityPlate.Height));
            hints.SetToolTip(identityPlate, "Switch to a saved identity, or save this look. Management lives in Identities.");
            faceRow = new LookPillar(false, LookPillarKind.FaceSource) { Icon = FluxIcon.Avatars };
            faceRow.Activated += (s, e) => Navigate("Avatars");
            hints.SetToolTip(faceRow, "The face image FLUXFORM transforms you into. Opens Edit look › Face source.");
            refineRow = new LookPillar(true, LookPillarKind.Refinement) { Icon = FluxIcon.Refinement };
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
            hints.SetToolTip(refineRow, "Face shape, eyes, nose, lips and skin adjustments. Opens Edit look › Refinement.");
            makeupRow = new LookPillar(true, LookPillarKind.Makeup) { Icon = FluxIcon.Makeup };
            makeupRow.Activated += (s, e) => Navigate("Makeup");
            makeupRow.Toggle.AccessibleName = "Makeup on or off";
            makeupRow.Toggle.CheckedChanged += (s, e) => {
                if (updatingLookToggles) return;
                ParamChanged("cosmetrix_enabled", makeupRow.Toggle.Checked);
                RefreshContextChips();
            };
            hints.SetToolTip(makeupRow.Toggle, "Turn makeup on or off. Your preset and hand-tuned colors are kept.");
            hints.SetToolTip(makeupRow, "Makeup presets, colors and features. Opens Edit look › Makeup.");
            hybratrixRow = new LookPillar(true, LookPillarKind.Hybratrix) { Icon = FluxIcon.Wave };
            hybratrixRow.Activated += (s, e) => Navigate(EditHybratrix);
            hybratrixRow.Toggle.AccessibleName = "Lighting on or off";
            hybratrixRow.Toggle.CheckedChanged += (s, e) => {
                if (updatingLookToggles) return;
                ParamChanged("hybratrix_lighting_enabled", hybratrixRow.Toggle.Checked);
                RefreshContextChips();
            };
            hints.SetToolTip(hybratrixRow.Toggle, "Turn HYBRATRIX software lighting on or off. Your values are kept.");
            hints.SetToolTip(hybratrixRow, "Camera & effects: full-frame software lighting. Opens Edit look › HYBRATRIX.");
            editLookButton = new FluxButton { Text = "Edit look", Icon = FluxIcon.Pencil, Kind = FluxButtonKind.Outline,
                BackColor = Prism.Panel, Font = Prism.Tab, TextAlignCenteredWithIcon = true, AccessibleName = "Edit look (Ctrl+E)" };
            editLookButton.Click += (s, e) => Navigate(editor == null ? "Refinement" : EditorPage(editor));
            hints.SetToolTip(editLookButton, "Open face source, refinement and makeup editors beside the live preview (Ctrl+E).");
            foreach (Control c in new Control[] { title, lookClose, identityPlate, faceRow, refineRow, makeupRow, hybratrixRow, editLookButton })
                lookPanel.Controls.Add(c);
            lookPanel.Resize += (s, e) => {
                LayoutLookSheetHeader();
                int pad = Ui.S(16), w = lookPanel.Width - pad * 2;
                int buttonH = Ui.S(46);
                editLookButton.SetBounds(pad, lookPanel.Height - pad - buttonH, w, buttonH);
                // Tight inspectors give up identity-plate height before the
                // pillars are squeezed below a legible module size.
                int plateH = Ui.S(92);
                if (editLookButton.Top - Ui.S(12) - (Ui.S(66) + plateH + Ui.S(14)) < Ui.S(230)) plateH = Ui.S(64);
                identityPlate.SetBounds(pad, Ui.S(66), w, plateH);

                // FLUX//TRIAD adaptive allocation: the three pillars claim a
                // deliberate majority of the intermediate inspector volume at
                // reference sizes, while compact windows retain smaller but
                // complete representations.  Extra vertical air is balanced
                // above and below the triad rather than filled with decoration.
                int moduleTop = identityPlate.Bottom + Ui.S(14);
                int moduleBottom = editLookButton.Top - Ui.S(12);
                int available = Math.Max(0, moduleBottom - moduleTop);
                int gap = available < Ui.S(310) ? Ui.S(8) : Ui.S(12);
                // Four modules since HYBRATRIX joined Your look.
                const int modules = 4;
                int desired = (int)Math.Round((available * .82 - gap * (modules - 1)) / (double)modules);
                int minimum = available < Ui.S(210) ? Ui.S(36) : available < Ui.S(310) ? Ui.S(48) : Ui.S(64);
                int moduleH = Math.Max(minimum, Math.Min(Ui.S(164), desired));
                if (moduleH * modules + gap * (modules - 1) > available)
                {
                    if (available < Ui.S(150)) gap = Ui.S(4);
                    moduleH = Math.Max(1, (available - gap * (modules - 1)) / modules);
                }
                int clusterH = moduleH * modules + gap * (modules - 1);
                int y = moduleTop + Math.Max(0, (available - clusterH) / 2);
                foreach (var row in new[] { faceRow, refineRow, makeupRow, hybratrixRow })
                {
                    row.SetBounds(pad, y, w, moduleH);
                    y += moduleH + gap;
                }
            };
            lookPanel.Paint += (s, e) => {
                int pad = Ui.S(16);
                using (var brush = new LinearGradientBrush(new Rectangle(pad, Ui.S(56), Ui.S(160), 2), Ui.Gold, Color.FromArgb(0, Ui.Gold), 0f))
                    e.Graphics.FillRectangle(brush, pad, Ui.S(56), Ui.S(160), 1);
            };
            body.Controls.Add(lookPanel);
        }

        // The sheet title is absolutely positioned. A Top|Left anchor was
        // letting the layout engine keep an earlier full-width label, which
        // then sat under the dismiss control.
        private void LayoutLookSheetHeader()
        {
            if (lookPanel == null || lookSheetTitle == null) return;
            int pad = Ui.S(16);
            int inner = Math.Max(0, lookPanel.ClientSize.Width - pad * 2);
            Rectangle dismiss;
            int reserved = TrySheetDismissBounds(lookClose, lookPanel, out dismiss)
                ? Math.Max(0, lookPanel.ClientSize.Width - dismiss.Left - pad + Ui.S(8)) : 0;
            PlaceSheetDismiss(lookClose, lookPanel);
            int titleW = inner - reserved;
            if (titleW < 1) titleW = Math.Max(1, inner);
            var bounds = new Rectangle(pad, Ui.S(14), titleW, Ui.S(40));
            if (lookSheetTitle.Anchor != AnchorStyles.None) lookSheetTitle.Anchor = AnchorStyles.None;
            if (lookSheetTitle.Bounds != bounds) lookSheetTitle.Bounds = bounds;
        }

        private void BuildStudioBar()
        {
            studioBar = new PrismPanel { Seed = 53 };
            cameraSelect = new PrismSelect { Icon = FluxIcon.Camera, AccessibleName = "Camera", AccessiblePrefix = "Camera" };
            cameraSelect.Click += (s, e) => ShowCameraMenu();
            identitySelect = new PrismSelect { Icon = FluxIcon.Person, AccessibleName = "Identity", AccessiblePrefix = "Identity" };
            identitySelect.Click += (s, e) => ShowIdentityMenu(identitySelect, new Point(0, identitySelect.Height));
            hints.SetToolTip(identitySelect, "The transformation reference: a saved identity or the unsaved look. Full management lives in Identities.");
            hints.SetToolTip(cameraSelect, "Capture device. Also: find cameras, camera details and the demo input.");
            cueDeckToggle = new FluxButton { Text = "Cues", Icon = FluxIcon.ChevronUp, Kind = FluxButtonKind.Secondary,
                BackColor = Prism.Panel, TextAlignCenteredWithIcon = true, AccessibleName = "Expand director cue rail" };
            cueDeckToggle.Click += (s, e) => SetDirectorCuesExpanded(!directorCuesExpanded);
            outputButton = new FluxButton { Text = "Open clean output", Icon = FluxIcon.External, Kind = FluxButtonKind.Outline,
                BackColor = Prism.Panel, TextAlignCenteredWithIcon = true, AccessibleName = "Open clean output window" };
            outputButton.Click += (s, e) => { OpenOutput(); RefreshContextChips(); };
            hints.SetToolTip(outputButton, "Opens a separate window with only the transformed video — capture it in OBS or share it in a call. The preview stays here.");
            outputMenuButton = new FluxButton { Icon = FluxIcon.ChevronDown, IconOnly = true, Kind = FluxButtonKind.Ghost,
                BackColor = Prism.Panel, AccessibleName = "Clean output options" };
            outputMenuButton.Click += (s, e) => ShowOutputMenu();
            hints.SetToolTip(outputMenuButton, "Close the output window, preview display options and output settings.");
            sessionButton = new FluxButton { Text = "Start camera", Icon = FluxIcon.Play, Kind = FluxButtonKind.Primary,
                BackColor = Prism.Panel, Font = Prism.TabStrong, TextAlignCenteredWithIcon = true, AccessibleName = "Start camera (Ctrl+Enter)" };
            sessionButton.Click += (s, e) => ToggleCamera();
            lookButton = new FluxButton { Text = "Your look", Icon = FluxIcon.Pencil, Kind = FluxButtonKind.Secondary,
                BackColor = Prism.Panel, TextAlignCenteredWithIcon = true, AccessibleName = "Show your look panel", Visible = false };
            lookButton.Click += (s, e) => ToggleSheet();
            // Meta text is painted by the bar itself so it sits on the panel
            // material; the hidden label carries the accessible value.
            studioMeta = new Label { Visible = false, AccessibleName = "Capture, transformation and output state" };
            foreach (Control c in new Control[] { cameraSelect, identitySelect, cueDeckToggle, outputButton, outputMenuButton, sessionButton, lookButton, studioMeta })
                studioBar.Controls.Add(c);
            studioBar.Resize += (s, e) => LayoutStudioBar();
            studioBar.Paint += (s, e) => {
                using (var pen = new Pen(Prism.Edge))
                    if (outputButton.Visible) e.Graphics.DrawLine(pen, outputButton.Left - Ui.S(12), Ui.S(16), outputButton.Left - Ui.S(12), studioBar.Height - Ui.S(16));
                PaintStudioMeta(e.Graphics);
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

        private bool TransformMetaStalled()
        {
            return studioMeta != null && studioMeta.Text != null &&
                studioMeta.Text.IndexOf("Transform stalled", StringComparison.Ordinal) >= 0;
        }

        private bool TransformMetaUnknown()
        {
            return studioMeta != null && studioMeta.Text != null &&
                studioMeta.Text.IndexOf("Transform —", StringComparison.Ordinal) >= 0;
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

        private void PaintStudioMeta(Graphics graphics)
        {
            if (studioMetaBounds.Width <= Ui.S(90)) return;
            var parts = (studioMeta.Text ?? "").Split('|');
            int x = studioMetaBounds.Right;
            for (int i = parts.Length - 1; i >= 0; i--)
            {
                string part = parts[i].Trim();
                Size measured = TextRenderer.MeasureText(part, Ui.Small);
                int w = measured.Width;
                if (x - w < studioMetaBounds.Left) break;
                bool live = part.IndexOf("live", StringComparison.Ordinal) >= 0;
                bool transformPart = part.StartsWith("Transform ", StringComparison.Ordinal);
                bool transformStalled = part.Equals("Transform stalled", StringComparison.Ordinal);
                bool transformUnknown = part.Equals("Transform —", StringComparison.Ordinal);
                Color paceColor = transformStalled ? Ui.Error :
                    transformUnknown ? Ui.Muted : TransformPaceColor(transformPace);
                Color color = i == parts.Length - 1 && live ? Ui.Cyan :
                    transformPart ? paceColor : Ui.Muted;
                TextRenderer.DrawText(graphics, part, Ui.Small, new Rectangle(x - w, 0, w, studioBar.Height),
                    color, TextFormatFlags.VerticalCenter | TextFormatFlags.NoPrefix);
                if (transformPart && !transformUnknown && (transformStalled || TransformPaceActive(transformPace)))
                {
                    int markWidth = Math.Min(Ui.S(20), Math.Max(Ui.S(10), w / 3));
                    int markX = x - w + Math.Max(0, (w - markWidth) / 2);
                    int markY = Math.Min(studioBar.Height - Ui.S(5), (studioBar.Height + measured.Height) / 2 + Ui.S(2));
                    using (var pen = new Pen(Ui.Blend(Prism.Panel, color, .72), Math.Max(1, Ui.S(1))))
                    {
                        if (!transformStalled && transformPace != null && transformPace.State == TransformPaceState.Uneven)
                        {
                            int endX = markX + markWidth, segment = Ui.S(4), gap = Ui.S(3);
                            for (int segmentX = markX; segmentX < endX; segmentX += segment + gap)
                                graphics.DrawLine(pen, segmentX, markY, Math.Min(segmentX + segment, endX), markY);
                        }
                        else
                        {
                            graphics.DrawLine(pen, markX, markY, markX + markWidth, markY);
                            if (transformStalled || (transformPace != null && transformPace.State == TransformPaceState.Underperforming))
                                graphics.DrawLine(pen, markX, markY + Ui.S(2), markX + markWidth, markY + Ui.S(2));
                        }
                    }
                }
                x -= w;
                if (i > 0)
                {
                    x -= Ui.S(14);
                    graphics.DrawLine(pen2Fix(), x, Ui.S(24), x, studioBar.Height - Ui.S(24));
                    x -= Ui.S(14);
                }
            }
        }

        private void UpdateDirectorCueToggle()
        {
            if (cueDeckToggle == null) return;
            bool caption = !compactLayout && studioBar != null && studioBar.Width >= Ui.S(1160);
            cueDeckToggle.Text = caption ? "Cues" : "";
            cueDeckToggle.IconOnly = !caption;
            cueDeckToggle.Icon = directorCuesExpanded ? FluxIcon.ChevronDown : FluxIcon.ChevronUp;
            cueDeckToggle.AccessibleName = directorCuesExpanded ? "Collapse director cue rail" : "Expand director cue rail";
            cueDeckToggle.AccessibleDescription = directorCuesExpanded ?
                "The FLUX//DIRECTOR cue rail is expanded. Activate to hide it and return vertical space to the preview." :
                "The FLUX//DIRECTOR cue rail is collapsed. Activate to show the eight identity cue tiles.";
            hints.SetToolTip(cueDeckToggle, directorCuesExpanded ?
                "Collapse the FLUX//DIRECTOR cue rail and return its vertical space to the preview. Assigned cues remain live with Ctrl+Shift+1 through Ctrl+Shift+8." :
                "Expand the FLUX//DIRECTOR cue rail. Assigned cues remain live with Ctrl+Shift+1 through Ctrl+Shift+8 while the rail is hidden.");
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
            int h = studioBar.Height, pad = Ui.S(16), ch = Ui.S(42);
            int y = (h - ch) / 2;
            bool compact = compactLayout;
            lookButton.Visible = compact;
            bool tight = compact || studioBar.Width < Ui.S(1100);
            int selectGap = tight ? Ui.S(8) : Ui.S(16);
            int cueLeadGap = tight ? Ui.S(2) : Ui.S(4);
            int cueTrailGap = tight ? Ui.S(10) : Ui.S(24);
            int trailingGap = tight ? Ui.S(8) : Ui.S(12);
            bool cueCaption = !compact && studioBar.Width >= Ui.S(1160);
            int cueW = cueCaption ? Ui.S(86) : Ui.S(42);
            int menuW = Ui.S(30);
            int cameraW, identityW, outW, sessionW, lookW = 0;
            if (compact)
            {
                int desiredCameraW = Ui.S(190), desiredIdentityW = Ui.S(150), desiredOutW = Ui.S(150),
                    desiredSessionW = Ui.S(150), desiredLookW = Ui.S(122);
                int desiredVariableW = desiredCameraW + desiredIdentityW + desiredOutW + desiredSessionW + desiredLookW;
                int fixedW = pad * 2 + selectGap + cueLeadGap + cueW + cueTrailGap + Ui.S(2) + menuW + trailingGap * 3;
                double fit = Math.Min(1.0, Math.Max(0, studioBar.Width - fixedW) / (double)Math.Max(1, desiredVariableW));
                cameraW = Math.Max(Ui.S(112), (int)Math.Floor(desiredCameraW * fit));
                identityW = Math.Max(Ui.S(96), (int)Math.Floor(desiredIdentityW * fit));
                outW = Math.Max(Ui.S(104), (int)Math.Floor(desiredOutW * fit));
                sessionW = Math.Max(Ui.S(112), (int)Math.Floor(desiredSessionW * fit));
                lookW = Math.Max(Ui.S(92), (int)Math.Floor(desiredLookW * fit));
            }
            else
            {
                cameraW = Math.Max(Ui.S(240), Math.Min(Ui.S(310), studioBar.Width - Ui.S(850)));
                identityW = Ui.S(240);
                outW = Ui.S(196);
                sessionW = Ui.S(176);
            }
            int x = pad;
            cameraSelect.SetBounds(x, y, cameraW, ch);
            x = cameraSelect.Right + selectGap;
            identitySelect.SetBounds(x, y, identityW, ch);
            cueDeckToggle.SetBounds(identitySelect.Right + cueLeadGap, y, cueW, ch);
            x = cueDeckToggle.Right + cueTrailGap;
            outputButton.Text = compact ? (output != null && output.IsOpen ? "Output open" : "Clean output") :
                output != null && output.IsOpen ? "Clean output open" : "Open clean output";
            outputButton.SetBounds(x, y, outW, ch);
            outputMenuButton.SetBounds(outputButton.Right + Ui.S(2), y, menuW, ch);
            x = outputMenuButton.Right + trailingGap;
            sessionButton.SetBounds(x, y, sessionW, ch);
            cameraSelect.TabIndex = 20;
            identitySelect.TabIndex = 21;
            cueDeckToggle.TabIndex = 22;
            outputButton.TabIndex = 23;
            outputMenuButton.TabIndex = 24;
            sessionButton.TabIndex = 25;
            lookButton.TabIndex = 26;
            x = sessionButton.Right + trailingGap;
            if (compact)
            {
                lookButton.SetBounds(x, y, lookW, ch);
                x = lookButton.Right + trailingGap;
            }
            studioMetaBounds = new Rectangle(x, 0, Math.Max(0, studioBar.Width - pad - x), h);
            studioBar.AccessibleName = "Studio actions. " + studioMeta.Text + TransformPaceAccessibility();
            UpdateDirectorCueToggle();
            studioBar.Invalidate();
        }

        // ---------------- actions ----------------

        private enum SessionPrimaryKind { Stop, Finding, Runtime, Restoration, Camera, Face, Start }

        // The transport button names the single thing that can happen next.
        // Ctrl+Enter uses the same route.  A disabled or rejected session is
        // never labelled as if transformation had started.
        private SessionPrimaryKind SessionPrimary()
        {
            if (engine != null) return SessionPrimaryKind.Stop;
            if (querying) return SessionPrimaryKind.Finding;
            if (!Dependencies.CoreVisualReady(root)) return SessionPrimaryKind.Runtime;
            if (!VisualDependenciesReady()) return SessionPrimaryKind.Restoration;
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
                    style = FluxButtonKind.Secondary;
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
                    tip = "The restoration provider is present but its required GPEN artifacts are missing. Open the dependency center to import them.";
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
                    bool degraded = VisualDependenciesDegraded();
                    text = degraded ? "Start degraded" : "Start camera";
                    tip = degraded ?
                        "Starts " + camera.Name + " without neural restoration. The GPEN implementation is absent from this build; use a full build with a qualified restoration provider to restore full quality." :
                        "Starts " + camera.Name + " with your current look.";
                    icon = degraded ? FluxIcon.Warning : FluxIcon.Play;
                    style = FluxButtonKind.Primary;
                    break;
            }
            button.Text = text;
            button.Icon = icon;
            button.Kind = style;
            button.Enabled = enabled;
            button.AccessibleName = text + " (Ctrl+Enter)";
            hints.SetToolTip(button, tip + " Ctrl+Enter does the same thing.");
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
            if (target && splitCompareArmed) SetSplitCompare(false, false);
            manualCameraBypass = target;
            Clear(target ? "Applying camera comparison" : "Restoring transformation");
            engine.Apply(geometry, true, gpen, null, false, target);
            RefreshContextChips();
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
            splitCompareArmed = target;
            preview.SplitPosition = splitComparePosition;
            if (output != null) output.SetSplitPosition(splitComparePosition);
            preview.SplitCompareEnabled = target;
            if (engine != null)
                engine.Apply(geometry, false, gpen, null, false, manualCameraBypass, null, target);
            if (target) ShowFirstTip("split_preview", "Split shows raw camera input on the left. While it is on, the clean output shows the same split, so receivers can see raw video. Turn it off before going live.", splitCompareButton);
            if (notify) SetStatus(target ?
                "Split comparison enabled — drag the divider in the preview. Raw input is shown in the preview and clean output." :
                "Split comparison disabled", false);
            preview.Invalidate();
            RefreshContextChips();
        }

        private void DisarmSplitCompareForSessionChange()
        {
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
                "MSMF (Media Foundation) is the most modern capture backend and generally the better choice. DirectShow remains for devices that need it.");
            box.PopupTipShown += (s, e) => MarkTipSeen(TipCameraBackend);
        }

        private void ShowCameraMenu()
        {
            bool canChange = engine == null && !querying;
            var picker = new FluxDropdown { Width = Math.Max(cameraSelect.Width, Ui.S(320)),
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
            int pad = Ui.S(10), gap = Ui.S(6);
            int titleW = Math.Min(Ui.S(112), Math.Max(Ui.S(72), cueDeck.Width / 9));
            cueDeckTitle.SetBounds(pad, pad, titleW, Math.Max(0, cueDeck.Height - pad * 2));
            int x = pad + titleW + gap;
            int gridW = Math.Max(0, cueDeck.Width - x - pad);
            int tileW = Math.Max(Ui.S(42), (gridW - gap * (DirectorCueCount - 1)) / DirectorCueCount);
            int tileH = Math.Max(Ui.S(42), cueDeck.Height - pad * 2);
            for (int i = 0; i < cueTiles.Length; i++)
                cueTiles[i].SetBounds(x + i * (tileW + gap), pad, tileW, tileH);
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
            bool pending = IdentityOperationInProgress();
            for (int i = 0; i < DirectorCueCount; i++)
            {
                string id = directorCueIds[i];
                bool occupied = DirectorIdentityId(id);
                if (occupied) anyAssigned = true;
                var entry = DirectorCueEntry(i, entries);
                bool missingReference = occupied && entry == null;
                bool missingAssets = entry != null && DirectorCueMissingAssets(entry);
                bool active = occupied && activeIdentity != null && string.Equals(id, activeIdentity.Id, StringComparison.OrdinalIgnoreCase);
            string title = !occupied ? "" : entry != null ? entry.Record.Name : "Missing";
            string detail = !occupied ? "" : missingReference ? "No identity file" :
                missingAssets ? "Files missing" : active ? "Active" : entry.Record.Voice != null ? "Voice + look" : "Look";
                string shortcut = "Ctrl+Shift+" + (i + 1).ToString(CultureInfo.InvariantCulture);
                cueTiles[i].SetCue(i + 1, title, detail, shortcut,
                    occupied, active, missingReference || missingAssets, entry != null && entry.Record.Voice != null, active && pending);
                string tipName = occupied ? title : "Available";
                string tipDetail = occupied ? detail : "Assign a saved identity from its Identities card menu.";
                hints.SetToolTip(cueTiles[i], "Director cue " + (i + 1).ToString(CultureInfo.InvariantCulture) + " — " + tipName +
                    "\n" + tipDetail + ". " + shortcut + " fires the cue through the verified wardrobe transition.\nRight-click for assignment, editing or clearing.");
            }
            cueDeckTitle.Text = "Cues";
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
            if (lookPanel == null) return;
            bool hasFaceSelection = !string.IsNullOrEmpty(avatar);
            bool hasFace = hasFaceSelection && File.Exists(avatar);
            string identityName = activeIdentity != null ? activeIdentity.Name : "Unsaved look";
            string sub = IdentityOperationInProgress() ? "Applying…" :
                activeIdentity != null ? (Dirty ? "Unsaved identity edits" : "Identity saved") :
                Dirty ? "Not an identity yet" : "Choose or save an identity";
            identityPlate.Set(identityName, sub, Dirty || IdentityOperationInProgress() ? Ui.Gold : Ui.Muted,
                hasFace ? avatar : null, this);

            string faceValue = !hasFaceSelection ? "Choose a face" : Path.GetFileNameWithoutExtension(avatar);
            string faceDetail = !hasFaceSelection ? "No reference selected" :
                !hasFace ? "File unavailable" : "Transformation reference";
            faceRow.SetContent("Face source", faceValue, faceDetail,
                !hasFaceSelection ? Ui.Gold : !hasFace ? Ui.Warning : Ui.Muted,
                !hasFace ? (!hasFaceSelection ? Ui.Gold : Ui.Warning) : Ui.Faint, hasFace);

            int modified = ModifiedRefinementCount();
            bool refineOn = Profiles.GetBool(geometry, "neotrix_enabled") && Profiles.GetBool(geometry, "refinement_enabled");
            string refineValue = !refineOn ? "Off" : modified == 0 ? "On · neutral" :
                "Shaping · " + modified;
            refineRow.SetContent("Refinement", refineValue,
                !refineOn ? "Values retained" : modified == 0 ? "Enabled, no visible change" : "Facial sculpting",
                !refineOn ? Ui.Faint : modified == 0 ? Ui.Muted : Ui.Gold, Ui.Faint, refineOn && modified != 0);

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
                cameraOnly ? Ui.Warning : makeupWaiting ? Ui.Gold : Ui.Faint, makeupOn);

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
            identitySelect.Caption = activeIdentity != null ? "Identity · " + activeIdentity.Name :
                avatar != null ? "Unsaved look" : "No face source";
            identitySelect.Attention = avatar == null;
            identitySelect.Invalidate();
            bool running = engine != null;
            transformPace = running ? TransformPaceAnalyzer.Analyze(metricHistory, fps) : null;
            ApplySessionPrimary(sessionButton);
            bool open = output != null && output.IsOpen;
            outputButton.Kind = open ? FluxButtonKind.Secondary : FluxButtonKind.Outline;
            outputButton.Invalidate();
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
                string captureText = stalled ? "Capture stalled" : capture == "—" ? "Capture —" : "Capture " + capture + " fps";
                string transformText = stalled ? "Transform stalled" : transform == "—" ? "Transform —" : "Transform " + transform + " fps";
                mode = resolution + "   |   " + captureText + "   |   " + transformText;
            }
            else
                mode = height + "p · " + fps + " fps requested";
            string outputState = !open ? "Output closed" : output.HasFrame ? "Output open · live" : "Output open · black";
            studioMeta.Text = mode + "   |   " + outputState;
            LayoutStudioBar();
        }

        // ---------------- presenter ----------------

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
                if (!Dependencies.CoreVisualReady(root))
                {
                    view.Icon = FluxIcon.Warning;
                    view.Title = "Model files are not installed";
                    view.Detail = "Required core visual checkpoints are missing. First-run setup can download and verify the official SimSwap artifacts automatically.";
                    view.Actions.Add(new KeyValuePair<string, Action>("Set up models", LaunchFirstRunSetup));
                }
                else if (!VisualDependenciesReady())
                {
                    view.Icon = FluxIcon.Warning;
                    view.Title = "Restoration artifacts are missing";
                    view.Detail = "The GPEN restoration implementation is present, but required provider artifacts are not installed. Import them in the dependency center before starting transformation.";
                    view.Actions.Add(new KeyValuePair<string, Action>("Open dependency center", () => Navigate("Advanced")));
                }
                else if (camera == null)
                {
                    bool degraded = VisualDependenciesDegraded();
                    view.Icon = degraded ? FluxIcon.Warning : FluxIcon.Camera;
                    view.Title = (querying ? FindingCamerasLabel("Looking for cameras", true) : "Choose a camera") +
                        (degraded ? " · degraded mode" : "");
                    view.Detail = (querying ? "This takes a few seconds." : cameras.Count == 0 ?
                        "No capture device is selected yet." : cameras.Count + " camera" + (cameras.Count == 1 ? " is" : "s are") + " available.") +
                        (degraded ? " Neural restoration is unavailable because the GPEN implementation is not part of this build." : "");
                    if (!querying)
                    {
                        if (cameras.Count != 0) view.Actions.Add(new KeyValuePair<string, Action>("Choose camera", ShowCameraMenu));
                        view.Actions.Add(new KeyValuePair<string, Action>("Find cameras", () => Query(false)));
                    }
                    if (degraded) view.Actions.Add(new KeyValuePair<string, Action>("Restoration status", () => Navigate("Advanced")));
                }
                else if (string.IsNullOrEmpty(avatar) || !File.Exists(avatar))
                {
                    bool degraded = VisualDependenciesDegraded();
                    view.Icon = degraded ? FluxIcon.Warning : FluxIcon.Avatars;
                    view.Title = degraded ? "Choose a face source · degraded mode" : "Choose a face source";
                    view.Detail = (string.IsNullOrEmpty(avatar) ? "Pick a face image you have permission to use." :
                        "The saved face image is missing: " + Path.GetFileName(avatar)) +
                        (degraded ? " Neural restoration is unavailable because the GPEN implementation is not part of this build." : "");
                    view.Actions.Add(new KeyValuePair<string, Action>("Choose face", () => Navigate("Avatars")));
                    if (degraded) view.Actions.Add(new KeyValuePair<string, Action>("Restoration status", () => Navigate("Advanced")));
                }
                else
                {
                    bool degraded = VisualDependenciesDegraded();
                    view.Icon = degraded ? FluxIcon.Warning : view.Icon;
                    view.Title = degraded ? "Ready · degraded" : "Ready";
                    view.Context = cameraLabel + "  ·  " + (activeIdentity != null ? activeIdentity.Name : Path.GetFileNameWithoutExtension(avatar));
                    view.Detail = degraded ?
                        "Start the camera to run SimSwap without neural restoration. The permission-restricted GPEN implementation is absent; use a build with a qualified restoration provider to restore full quality." :
                        "Start the camera to see your transformed preview here.";
                    if (degraded) view.Actions.Add(new KeyValuePair<string, Action>("Restoration status", () => Navigate("Advanced")));
                }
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
                    "Loading models. The preview and clean output stay black until the first verified frame.";
                return view;
            }
            if (identityVisualTransitionActive || preview.IsIdentityTransitionActive)
            {
                view.Phase = SessionPhase.Switching;
                view.Tone = PrismTone.Busy;
                view.Chip = "Switching identity…";
                view.Title = "Switching identity";
                view.Detail = "Holding a blurred copy of the previous look until the new identity is verified.";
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
                    VisualDependenciesDegraded() ? "Transforming · degraded" : "Transforming";
                return view;
            }
            if (fresh && preview.IsPassthroughFrame)
            {
                view.Phase = SessionPhase.Passthrough;
                view.Tone = PrismTone.Warning;
                view.Chip = "Camera only · no face found";
                return view;
            }
            if (fresh && preview.IsHeldFrame)
            {
                view.Phase = SessionPhase.Holding;
                view.Tone = PrismTone.Warning;
                view.Chip = "Face lost · holding last frame";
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
                view.Detail = "Every adjustment is neutral. Change a refinement value to see output in the demo.";
            }
            else
            {
                view.Chip = "No face detected";
                view.Title = "No face detected";
                view.Detail = "Face the camera in even light. Output stays black until a verified transformation resumes.";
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
            ApplySessionPrimary(sessionButton);
            if (brandMark != null)
                brandMark.SetFluxState(view.Phase == SessionPhase.Live ? FluxBrandState.Live :
                    view.Phase == SessionPhase.Starting || view.Phase == SessionPhase.Switching ||
                    view.Phase == SessionPhase.Applying || view.Phase == SessionPhase.Waiting ?
                    FluxBrandState.Initializing : FluxBrandState.Standby);
            string key = view.Key();
            if (key == presentationKey) return;
            presentationKey = key;
            previewChip.Set(view.Chip, view.Tone);
            LayoutPreviewHeader();
            bool showStandby = view.Title.Length != 0;
            preview.StandbyTitle = showStandby ? view.Title : null;
            preview.StandbyContext = view.Context.Length == 0 ? null : view.Context;
            preview.StandbyDetail = view.Detail;
            preview.StandbyAccent = StatusChip.ToneColor(view.Tone == PrismTone.Idle ? PrismTone.Busy : view.Tone);
            preview.StandbyIcon = view.Icon;
            preview.Invalidate();
            standbyActions.SuspendLayout();
            while (standbyActions.Controls.Count != 0) standbyActions.Controls[0].Dispose();
            bool first = true;
            foreach (var action in view.Actions)
            {
                var act = action.Value;
                var button = new FluxButton { Text = action.Key, Kind = first ? FluxButtonKind.Primary : FluxButtonKind.Secondary,
                    BackColor = Color.Black, Height = Ui.S(38), Margin = new Padding(Ui.S(5), 0, Ui.S(5), 0),
                    TabIndex = first ? 1 : 2,
                    Width = TextRenderer.MeasureText(action.Key, Ui.Button).Width + Ui.S(40) };
                button.Click += (s, e) => act();
                standbyActions.Controls.Add(button);
                first = false;
            }
            standbyActions.ResumeLayout(true);
            standbyActions.Visible = view.Actions.Count != 0 && preview.Visible;
            if (standbyActions.Visible) standbyActions.BringToFront();
            PlaceStandbyActions();

            bool sessionVisible = engine != null || view.Phase == SessionPhase.Fault;
            headerSession.Set(view.Chip, view.Tone);
            headerSession.Visible = sessionVisible && destination != DestStudio;
            headerStop.Visible = engine != null && (destination != DestStudio || compactLayout && editor != null);
            bool voiceRunning = VoiceConversionRunning();
            headerVoice.Set(voiceRunning ? "Voice converting" : "Voice stopped", voiceRunning ? PrismTone.Live : PrismTone.Idle);
            headerVoice.Visible = voiceRunning && destination != DestVoice;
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
                Attention ? Ui.Gold : Enabled ? Prism.Text : Ui.Faint,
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
            using (var brush = new SolidBrush(BackColor)) g.FillRectangle(brush, ClientRectangle);
            g.SmoothingMode = SmoothingMode.AntiAlias;
            var frame = new Rectangle(0, 0, Width - 1, Height - 1);
            double hoverAmount = motion.HoverValue;
            double pressAmount = motion.PressValue;
            using (var path = Ui.Rounded(frame, Ui.S(10)))
            {
                using (var brush = new LinearGradientBrush(frame,
                    Ui.Blend(Prism.PanelRaised, Ui.Spectral, .035 + .035 * hoverAmount),
                    Ui.Blend(Prism.PanelRaised, Ui.Ink, .13 - .07 * hoverAmount + .05 * pressAmount), 62f))
                    g.FillPath(brush, path);
                Materials.PaintGlow(g, frame, Ui.Corruption, 9 + (int)(8 * hoverAmount), .88, .04, .38, .55);
                Ui.StrokePath(g, path, Ui.Blend(Prism.Edge, Ui.Gold, .08 + .2 * hoverAmount), 1);
                var inlay = new Rectangle(Ui.S(4), Ui.S(9), Math.Max(2, Ui.S(2)), Math.Max(1, Height - Ui.S(18)));
                using (var strip = Ui.Rounded(inlay, 2))
                using (var brush = new LinearGradientBrush(inlay,
                    Ui.WithAlpha(Ui.GoldDim, 70), Ui.WithAlpha(Ui.Blend(Ui.Gold, Color.White, .10), 118), 90f))
                {
                    var state = g.Save();
                    g.SetClip(path, CombineMode.Intersect);
                    g.FillPath(brush, strip);
                    g.Restore(state);
                }
            }
            int thumb = Height - Ui.S(22);
            var art = new Rectangle(Ui.S(12), (Height - thumb) / 2, thumb, thumb);
            Image image = owner == null || facePath == null ? null : owner.PortraitThumb(facePath, art.Size);
            using (var path = Ui.Rounded(art, Ui.S(8)))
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
                Ui.StrokePath(g, path, image != null ? Ui.Blend(Ui.GoldDim, Ui.Gold, .42 + .25 * hoverAmount) : Prism.Edge, 1.2f);
            }
            int x = art.Right + Ui.S(14);
            int chevron = Ui.S(16);
            int w = Width - x - chevron - Ui.S(22);
            TextRenderer.DrawText(g, Prism.Ellipsize(name, Prism.Name, w), Prism.Name, new Rectangle(x, Height / 2 - Ui.S(26), w, Ui.S(30)), Prism.Text,
                TextFormatFlags.Left | TextFormatFlags.Bottom | TextFormatFlags.NoPrefix);
            TextRenderer.DrawText(g, sub, Ui.Small, new Rectangle(x, Height / 2 + Ui.S(6), w, Ui.S(20)), subColor,
                TextFormatFlags.Left | TextFormatFlags.Top | TextFormatFlags.NoPrefix | TextFormatFlags.EndEllipsis);
            FluxIcons.Draw(g, FluxIcon.ChevronDown, new Rectangle(Width - chevron - Ui.S(14), (Height - chevron) / 2, chevron, chevron),
                hoverAmount > .35 || Focused ? Ui.Gold : Ui.Muted, Math.Max(1.6f, Ui.S(1.6f)));
            if (Focused) Prism.FocusRing(g, Rectangle.Inflate(frame, -Ui.S(3), -Ui.S(3)));
        }
    }
}
