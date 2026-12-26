using System;
using System.Collections.Generic;
using System.Diagnostics;
using System.Drawing;
using System.Drawing.Drawing2D;
using System.Linq;
using System.Windows.Forms;

namespace Fluxform
{
    // PRISMATIX IV shell: three persistent destinations (Studio, Identities,
    // Voice), Settings and command search in fixed utility positions, and a
    // deterministic layout engine.  Every legacy workspace name remains a
    // navigation alias so keyboard commands, tours and validation entry points
    // keep reaching the same capability (see docs/prismatix4/ACTION-MAP.md).
    //
    // Navigation is presentation only: it never starts a device, applies an
    // identity, discards edits, restarts a worker or interrupts output.
    internal sealed partial class Portal
    {
        private const string DestStudio = "Studio", DestIdentities = "Identities", DestVoice = "Voice", DestSettings = "Settings";
        private const string DestRender = "Render Studio";
        private const string EditFace = "Face source", EditRefinement = "Refinement", EditMakeup = "Makeup";
        // EditHybratrix is declared in HybratrixWorkspace.cs.

        private Panel header, body;
        private BrandMark brandMark;
        private PrismTabs destinationTabs;
        private FluxButton searchButton, helpButton, settingsButton;
        private StatusChip headerSession, headerVoice;
        private FluxButton headerStop;
        private string destination = DestStudio;
        private string editor;              // null = Studio overview; otherwise the Edit look editor
        private string settingsSection = "Camera";
        private bool compactLayout, sheetOpen, editShowsPreview, placingSheetDismiss;
        private Panel sheetScrim;
        private bool shellBuilt;
        private Panel settingsNav;
        private readonly List<FluxButton> settingsNavButtons = new List<FluxButton>();
        private NoticeToast notice;
        private Label inspectorHeading;

        private static readonly string[] SettingsSections = { "Camera", "Clean output", "Performance", "Interface", "Components", "Sharing", "Help", "About" };

        private sealed class WorkspaceItem
        {
            public string Name, Description;
            public FluxIcon Icon;
        }

        // Command-palette and audit inventory.  Names are the user-facing
        // routes; Navigate() resolves each to its PRISMATIX IV location.
        private static readonly WorkspaceItem[] Workspaces = {
            new WorkspaceItem { Name = "Studio", Icon = FluxIcon.Studio, Description = "Live camera, your look and clean output" },
            new WorkspaceItem { Name = DestRender, Icon = FluxIcon.Output, Description = "Render and export local video" },
            new WorkspaceItem { Name = "Identities", Icon = FluxIcon.Profiles, Description = "Saved identities: browse, use, update, import and export" },
            new WorkspaceItem { Name = "Voice", Icon = FluxIcon.Voice, Description = "Voice microphone → voice model → output" },
            new WorkspaceItem { Name = "Avatars", Icon = FluxIcon.Avatars, Description = "Edit look › Face source" },
            new WorkspaceItem { Name = "Refinement", Icon = FluxIcon.Refinement, Description = "Edit look › Refinement with Anatomy" },
            new WorkspaceItem { Name = "Makeup", Icon = FluxIcon.Makeup, Description = "Edit look › Makeup presets and customization" },
            new WorkspaceItem { Name = "Capture", Icon = FluxIcon.Capture, Description = "Settings › Camera details: backend, modes, discovery" },
            new WorkspaceItem { Name = "Output", Icon = FluxIcon.Output, Description = "Settings › Clean output policy and window" },
            new WorkspaceItem { Name = "Performance", Icon = FluxIcon.Performance, Description = "Settings › Performance profile and telemetry" },
            new WorkspaceItem { Name = "Settings", Icon = FluxIcon.Settings, Description = "Settings › last visited section" },
            new WorkspaceItem { Name = "Interface", Icon = FluxIcon.Settings, Description = "Settings > motion, tips and layout" },
            new WorkspaceItem { Name = "About", Icon = FluxIcon.Info, Description = "Settings › About: version, runtime, dependencies and diagnostics" },
            new WorkspaceItem { Name = "Components", Icon = FluxIcon.Settings, Description = "Settings › Manage optional components" },
            new WorkspaceItem { Name = "Sharing", Icon = FluxIcon.Settings, Description = "Settings › Peer sharing" },
            new WorkspaceItem { Name = "HYBRATRIX", Icon = FluxIcon.Sun, Description = "Edit look › Lighting and camera controls" },
            new WorkspaceItem { Name = "Help", Icon = FluxIcon.Info, Description = "Settings › Help, first-run guide, tour and demo" }
        };

        // Inspector rows are built before the viewport reaches its final size
        // (navigation constructs, layout assigns widths afterwards).  Whenever the
        // viewport size actually changes, sections and precision rows re-measure
        // against the live width instead of keeping their construction-time guess —
        // this is what lets compact stacked editors fill the wide canvas.
        private void ReflowInspectorWidths()
        {
            if (right == null || right.IsDisposed || closing) return;
            int width = Math.Max(250, RowWidth - 4);
            foreach (Control control in right.Controls)
            {
                // Region-studio rows are added directly to the inspector flow at
                // creation-time RowWidth; they must track the live width exactly
                // like section-embedded rows.  Parameter grids keep their own
                // column arithmetic so a resize does not snap them back to one
                // stretched column.
                if (Equals(control.Tag, "param_grid") || Equals(control.Tag, "switch_grid")) { LayoutParamGrid(control); continue; }
                if (control is PrecisionControl || Equals(control.Tag, "reflow_row")) { control.Width = RowWidth; continue; }
                if (destination == DestSettings && control is FluxButton)
                    control.Width = Math.Min(RowWidth - Ui.S(10), Math.Max(Ui.S(148), TextRenderer.MeasureText(control.Text, Ui.Button).Width + Ui.S(52)));
                else if (editor == EditHybratrix && control is FluxButton) control.Width = RowWidth - control.Margin.Horizontal;
                if (editor != null && control is Label && control.MaximumSize.Width > 0)
                    control.MaximumSize = new Size(RowWidth - Ui.S(8), 0);
                var section = control as FluxSection;
                if (section == null) continue;
                section.Width = width;
                foreach (Control child in section.Body.Controls)
                    if (child is PrecisionControl || child is Panel) child.Width = width - 4;
            }
        }

        // Exact arithmetic from the real layout chain: scroll viewport minus the
        // permanent track reservation minus the content padding.  Measured live
        // when the viewport is sized so rows use the full usable width without
        // ever clipping into the track.
        private void LayoutParamGrid(Control grid)
        {
            if (grid == null) return;
            bool switches = Equals(grid.Tag, "switch_grid");
            int gap = Ui.S(8);
            int cols = switches ? Math.Max(1, Math.Min(grid.Controls.Count, (RowWidth + gap) / Ui.S(266)))
                : RowWidth >= Ui.S(920) && grid.Controls.Count > 1 ? 2 : 1;
            int colW = (RowWidth + gap) / cols - gap;
            grid.Width = RowWidth;
            int y = 0, col = 0, rowH = 0;
            foreach (Control child in grid.Controls)
            {
                child.SetBounds(col * (colW + gap), y, colW, child.Height);
                rowH = Math.Max(rowH, child.Height);
                if (++col == cols)
                {
                    y += rowH + Ui.S(2);
                    col = 0;
                    rowH = 0;
                }
            }
            if (col != 0) y += rowH;
            grid.Height = Math.Max(Ui.S(8), y);
        }

        private int RowWidth
        {
            get
            {
                int padding = right == null ? Ui.S(30) : right.Padding.Horizontal;
                if (rightScroll != null && rightScroll.Width > Ui.S(40))
                    return Math.Max(Ui.S(220), rightScroll.Width - Ui.S(20) - padding - Ui.S(2));
                int host = inspectorPanel != null && inspectorPanel.Width > 0 ? inspectorPanel.Width - Ui.S(4) : Ui.S(inspectorWidth);
                return Math.Max(Ui.S(220), host - Ui.S(20) - padding - Ui.S(2));
            }
        }

        // ---------------- construction ----------------

        private void BuildShell()
        {
            SuspendLayout();
            header = new FluxPanel { Dock = DockStyle.Top, Height = Ui.S(72), BackColor = Ui.Void };
            header.Paint += HeaderPaint;
            ClientSizeChanged += delegate { header.Height = Ui.S(ShortStudioWindow ? 48 : 72); };
            header.Height = Ui.S(ShortStudioWindow ? 48 : 72);
            body = new FluxPanel { Dock = DockStyle.Fill, BackColor = Ui.Void };
            body.Paint += (s, e) => PaintShellLight(body, e.Graphics);
            body.Resize += (s, e) => LayoutShell();
            Controls.Add(body);
            Controls.Add(header);

            brandMark = new BrandMark { BackColor = Color.Transparent };
            header.Controls.Add(brandMark);
            destinationTabs = new PrismTabs { Style = PrismTabStyle.Destination, BackColor = Color.Transparent,
                AccessibleName = "Destinations" };
            var destinations = new List<PrismTabs.Item> {
                new PrismTabs.Item { Text = "Studio", Icon = FluxIcon.Camera, Description = "Camera, your look and clean output (Ctrl+1)" },
                new PrismTabs.Item { Text = "Identities", Icon = FluxIcon.Profiles, Description = "Saved identities (Ctrl+2)" },
                new PrismTabs.Item { Text = "Voice", Icon = FluxIcon.Voice, Description = "Voice conversion (Ctrl+3)" }
            };
            if (RenderStudioAvailable)
                destinations.Add(new PrismTabs.Item { Text = DestRender, Icon = FluxIcon.Output, Description = "Offline video render queue (Ctrl+4)" });
            destinationTabs.SetItems(destinations.ToArray());
            destinationTabs.SelectedIndexChanged += (s, e) => GoDestination(destinationTabs.SelectedText);
            header.Controls.Add(destinationTabs);

            headerSession = new StatusChip { BackColor = Ui.Void, Visible = false, Cursor = Cursors.Hand, Font = Ui.SmallStrong };
            headerSession.Click += (s, e) => GoDestination(DestStudio);
            hints.SetToolTip(headerSession, "Camera session state. Click to return to Studio.");
            headerStop = new FluxButton { Icon = FluxIcon.Stop, IconOnly = true, Kind = FluxButtonKind.Ghost, BackColor = Ui.Void,
                Visible = false, AccessibleName = "Stop camera" };
            headerStop.Click += (s, e) => UserStopCamera();
            hints.SetToolTip(headerStop, "Stop camera (Ctrl+Enter). Preview and clean output turn black.");
            headerVoice = new StatusChip { BackColor = Ui.Void, Visible = false, Cursor = Cursors.Hand, Font = Ui.SmallStrong };
            headerVoice.Click += (s, e) => GoDestination(DestVoice);
            hints.SetToolTip(headerVoice, "Voice conversion state. Click to open Voice.");
            header.Controls.Add(headerSession);
            header.Controls.Add(headerStop);
            header.Controls.Add(headerVoice);

            searchButton = new FluxButton { Icon = FluxIcon.Search, IconOnly = true, Kind = FluxButtonKind.Ghost, BackColor = Ui.Void, RestingPlate = true, HoverForeColor = Ui.Gold,
                AccessibleName = "Search commands and settings (Ctrl+K)" };
            searchButton.Click += (s, e) => OpenCommandPalette();
            hints.SetToolTip(searchButton, "Search commands, destinations and exact parameters (Ctrl+K).");
            helpButton = new FluxButton { Icon = FluxIcon.Help, IconOnly = true, Kind = FluxButtonKind.Ghost, BackColor = Ui.Void, RestingPlate = true, HoverForeColor = Ui.Gold,
                AccessibleName = "Help (F1)" };
            helpButton.Click += (s, e) => Navigate("Help");
            hints.SetToolTip(helpButton, "Help, first-run guide, feature tour and the optional demo (F1).");
            settingsButton = new FluxButton { Icon = FluxIcon.Settings, IconOnly = true, Kind = FluxButtonKind.Ghost, BackColor = Ui.Void, RestingPlate = true, HoverForeColor = Ui.Gold,
                AccessibleName = "Settings (Ctrl+,)" };
            settingsButton.Click += (s, e) => Navigate("Settings");
            hints.SetToolTip(settingsButton, "Settings: camera details, clean output, performance, runtime and diagnostics (Ctrl+,).");
            captionButtons = new CaptionButtonStrip { BackColor = Ui.Void, AccessibleName = "Window controls" };
            captionButtons.MinimizeRequested += (s, e) => WindowState = FormWindowState.Minimized;
            captionButtons.MaximizeToggleRequested += (s, e) => ToggleMaximized();
            captionButtons.CloseRequested += (s, e) => Close();
            foreach (Control c in new Control[] { searchButton, helpButton, settingsButton, captionButtons }) header.Controls.Add(c);
            header.Resize += (s, e) => LayoutHeader();
            Resize += (s, e) => { if (captionButtons != null) captionButtons.Maximized = WindowState == FormWindowState.Maximized; };

            // Hidden carriers retained for state ownership and validation.
            session = new Label { Text = "OFFLINE", Visible = false };
            status = new Label { Text = "Camera standby", Visible = false, AutoSize = false };
            diag = new Label { Text = "", Visible = false };
            Controls.Add(session);
            Controls.Add(status);
            Controls.Add(diag);

            BuildPreviewCard();
            BuildLookPanel();
            BuildDirectorPanel();
            BuildVoiceStrip();
            BuildStudioBar();
            BuildEditChrome();
            BuildInspectorHost();
            BuildWorkspaceCanvas();
            BuildSettingsNav();
            BuildWardrobe();
            BuildVoiceStudio();
            notice = new NoticeToast { Visible = false };
            notice.Dismissed += (s, e) => {
                if (closing) return;
                if (noticeQueue.Count > 0)
                {
                    QueuedNotice next = noticeQueue.Dequeue();
                    notice.DestinationTag = next.Tag;
                    notice.Show(next.Text, next.Error, next.Detail);
                }
                LayoutShell();
            };
            body.Controls.Add(notice);
            // Modal scrim for compact floating sheets: an opaque pre-blended dim
            // layer that makes the sheet read as intentional focus rather than
            // accidental occlusion of the stage beneath it.
            sheetScrim = new Panel { Visible = false, BackColor = Ui.Blend(Ui.Void, Color.Black, .62) };
            sheetScrim.Click += (s, e) => { if (sheetOpen) ToggleSheet(); };
            body.Controls.Add(sheetScrim);

            shellBuilt = true;
            Shown += (s, e) => { FitToWorkingArea(); LayoutShell(); };
            ResumeLayout(false);
        }

        // A first launch on a 1280×720 display at 150% would otherwise open
        // larger than the screen; fit the restored bounds to the work area.
        private void FitToWorkingArea()
        {
            if (WindowState != FormWindowState.Normal) return;
            var area = Screen.FromControl(this).WorkingArea;
            int w = Math.Min(Width, area.Width), h = Math.Min(Height, area.Height);
            if (w != Width || h != Height || !area.Contains(Bounds))
                Bounds = new Rectangle(area.Left + Math.Max(0, (area.Width - w) / 2), area.Top + Math.Max(0, (area.Height - h) / 2), w, h);
        }

        [System.Runtime.InteropServices.DllImport("user32.dll", EntryPoint = "SetWindowPos")]
        private static extern bool SetAuditBounds(IntPtr window, IntPtr after, int x, int y, int w, int h, uint flags);

        private void PlaceOnPrimary(int width, int height)
        {
            var area = Screen.PrimaryScreen.WorkingArea;
            if (testRun) foreach (var screen in Screen.AllScreens) if (screen.WorkingArea.Width > area.Width) area = screen.WorkingArea;
            int w = testRun ? width : Math.Max(1, Math.Min(width, area.Width));
            int h = testRun ? height : Math.Max(1, Math.Min(height, area.Height));
            StartPosition = FormStartPosition.Manual;
            Bounds = new Rectangle(
                area.Left + Math.Max(0, (area.Width - w) / 2),
                area.Top + Math.Max(0, (area.Height - h) / 2),
                w, h);
            if (testRun && IsHandleCreated)
            {
                // WinForms applies the primary monitor's track limit even on
                // a different screen. Size the real audit HWND before capture.
                SetAuditBounds(Handle, IntPtr.Zero, Left, Top, width, height, 0x14);
                PerformLayout();
            }
        }

        private void BuildInspectorHost()
        {
            inspectorPanel = new PrismPanel { CompositeChildren = true, Matte = true, Radius = Ui.S(14), Seed = 71, Padding = new Padding(Ui.S(2), Ui.S(8), Ui.S(2), Ui.S(6)) };
            inspectorHeading = new Label { Dock = DockStyle.Top, Height = Ui.S(48), Font = Prism.Display, ForeColor = Prism.Text,
                BackColor = Prism.Panel, Padding = new Padding(Ui.S(14), 0, 0, 0), TextAlign = ContentAlignment.MiddleLeft,
                UseMnemonic = false, AutoEllipsis = true, Visible = false };
            rightScroll = new FluxScrollView { InheritBackdrop = true, Dock = DockStyle.Fill, BackColor = Prism.Panel };
            rightScroll.Resize += (s, e) => ReflowInspectorWidths();
            right = rightScroll.Content;
            right.BackColor = Prism.Panel;
            right.Padding = new Padding(Ui.S(14), Ui.S(6), Ui.S(16), Ui.S(10));
            inspectorPanel.Controls.Add(rightScroll);
            inspectorPanel.Controls.Add(inspectorHeading);
            body.Controls.Add(inspectorPanel);
        }

        private void BuildWorkspaceCanvas()
        {
            workspaceCanvas = new PrismPanel { CompositeChildren = true, Matte = true, Radius = Ui.S(14), Seed = 31, Padding = new Padding(Ui.S(2)) };
            var scroll = new FluxScrollView { InheritBackdrop = true, Dock = DockStyle.Fill, BackColor = Prism.Panel };
            workspaceContent = scroll.Content;
            workspaceContent.BackColor = Prism.Panel;
            workspaceContent.Padding = new Padding(Ui.S(16), Ui.S(14), Ui.S(16), Ui.S(14));
            workspaceCanvas.Controls.Add(scroll);
            body.Controls.Add(workspaceCanvas);
            workspaceResizeClock.Tick += (s, e) => {
                workspaceResizeClock.Stop();
                if (!closing && workspaceCanvas.Visible) RenderWorkspaceSurface(page);
            };
        }

        private void BuildSettingsNav()
        {
            settingsNav = new PrismPanel { CompositeChildren = true, Matte = true, Radius = Ui.S(14), Seed = 23, Padding = new Padding(Ui.S(10), Ui.S(14), Ui.S(10), Ui.S(10)) };
            var title = new Label { Text = "Settings", Font = Prism.Display, ForeColor = Prism.Text, BackColor = Prism.Panel,
                Dock = DockStyle.Top, Height = Ui.S(46), UseMnemonic = false, Padding = new Padding(Ui.S(6), 0, 0, 0),
                TextAlign = ContentAlignment.MiddleLeft };
            var list = new FlowLayoutPanel { Dock = DockStyle.Fill, FlowDirection = FlowDirection.TopDown, WrapContents = false, AutoScroll = true,
                BackColor = Prism.Panel };
            var icons = new Dictionary<string, FluxIcon> {
                { "Camera", FluxIcon.Camera }, { "Clean output", FluxIcon.Output },
                { "Performance", FluxIcon.Performance }, { "Interface", FluxIcon.Settings }, { "Components", FluxIcon.Settings }, { "Sharing", FluxIcon.Settings }, { "Help", FluxIcon.Help }, { "About", FluxIcon.Info } };
            var iconTints = new Dictionary<string, Color> {
                { "Camera", Color.FromArgb(116, 175, 184) }, { "Clean output", Color.FromArgb(161, 147, 198) },
                { "Performance", Color.FromArgb(199, 160, 103) }, { "Interface", Ui.Gold }, { "Components", Ui.Gold }, { "Sharing", Color.FromArgb(116, 169, 139) },
                { "Help", Color.FromArgb(126, 153, 197) }, { "About", Color.FromArgb(184, 137, 158) } };
            var descriptions = new Dictionary<string, string> {
                { "Camera", "Camera details: backend, advertised formats, requested and negotiated mode, discovery" },
                { "Clean output", "Clean output window, output policy and preview display options" },
                { "Performance", "Performance profile, capture preset, scheduler and live telemetry" },
                { "Interface", "Motion, layout and first-use guidance" },
                { "Components", "Install, check and manage optional features" },
                { "Sharing", "Peer-assisted release distribution, cache, helper lifecycle and upload controls" },
                { "Help", "First-run guide, feature tour, demo, troubleshooting" },
                { "About", "Version, runtime, model dependencies, diagnostics and licenses" } };
            foreach (string section in SettingsSections)
            {
                string local = section;
                var button = new FluxButton { Text = section, Icon = icons[section], Kind = FluxButtonKind.Nav, BackColor = Prism.Panel,
                    Height = Ui.S(42), Width = Ui.S(180), Margin = new Padding(0, 0, 0, Ui.S(3)),
                    Font = Ui.SettingsNavText, UppercaseCaption = true, IconTint = iconTints[section], IconSize = 19,
                    AccessibleName = section + " settings", AccessibleDescription = descriptions[section] };
                button.Click += (s, e) => Navigate(SectionPage(local));
                hints.SetToolTip(button, descriptions[section]);
                settingsNavButtons.Add(button);
                list.Controls.Add(button);
            }
            var back = new FluxButton { Text = "Back to Studio", Icon = FluxIcon.Back, Kind = FluxButtonKind.Ghost, BackColor = Prism.Panel,
                Dock = DockStyle.Bottom, Height = Ui.S(42), AccessibleName = "Back to Studio",
                Font = Ui.SettingsNavText, UppercaseCaption = true, IconTint = Color.FromArgb(177, 160, 124),
                TextAlignCenteredWithIcon = true };
            back.Click += (s, e) => GoDestination(DestStudio);
            settingsNav.Controls.Add(list);
            settingsNav.Controls.Add(title);
            settingsNav.Controls.Add(back);
            list.ClientSizeChanged += (s, e) => {
                int row = Math.Min(Ui.S(42), Math.Max(Ui.S(30), list.ClientSize.Height / Math.Max(1, settingsNavButtons.Count) - Ui.S(3)));
                list.SuspendLayout();
                try
                {
                    foreach (var b in settingsNavButtons) b.Size = new Size(Math.Max(Ui.S(60), list.ClientSize.Width - Ui.S(2)), row);
                }
                finally { list.ResumeLayout(true); }
            };
            body.Controls.Add(settingsNav);
        }

        private static string SectionPage(string section)
        {
            switch (section)
            {
                case "Camera": return "Capture";
                case "Clean output": return "Output";
                case "Interface": return "Interface";
                case "Performance": return "Performance";
                case "Components": return "Components";
                case "Sharing": return "Sharing";
                case "Help": return "Help";
                default: return "About";
            }
        }

        // ---------------- header ----------------

        private static void PaintShellLight(Control surface, Graphics g)
        {
            if (!Motion.AtmosphereEnabled) return;
            Motion.RegisterAtmosphere(surface);
            double angle = Motion.AtmospherePhase * 2 * Math.PI;
            Materials.PaintGlow(g, surface.ClientRectangle, Ui.Corruption, 32,
                .68 + .16 * Math.Sin(angle), surface.Dock == DockStyle.Top ? .95 : 0, .46, 1.12);
            Materials.PaintGlow(g, surface.ClientRectangle, Prism.EdgeLight, 16,
                .19 + .09 * Math.Cos(angle), .48, .33, .84);
        }

        private void HeaderPaint(object sender, PaintEventArgs e)
        {
            var g = e.Graphics;
            Materials.PaintSurface(g, header.ClientRectangle, MaterialKind.Obsidian, 11);
            Materials.PaintAmbient(g, header.ClientRectangle, false);
            using (var brush = new LinearGradientBrush(header.ClientRectangle, Color.FromArgb(112, Ui.Void), Color.FromArgb(194, Ui.Void), 90f))
                g.FillRectangle(brush, header.ClientRectangle);
            PaintShellLight(header, g);
            int y = header.Height - 1;
            using (var brush = new SolidBrush(Ui.StructureSoft)) g.FillRectangle(brush, 0, y, header.Width, 1);
            // Violet edge-light along the foot, strongest beneath the tabs.
            var glow = new Rectangle(0, y, header.Width, 1);
            using (var brush = new LinearGradientBrush(new Rectangle(0, y, Math.Max(2, header.Width), 2), Color.Transparent, Color.Transparent, 0f))
            {
                brush.InterpolationColors = new ColorBlend(3) {
                    Colors = new[] { Color.FromArgb(0, Prism.EdgeLight), Color.FromArgb(150, Prism.EdgeLight), Color.FromArgb(0, Prism.EdgeLight) },
                    Positions = new[] { 0f, .5f, 1f } };
                g.FillRectangle(brush, glow);
            }
            if (destinationTabs != null && settingsButton != null)
            {
                int x1 = destinationTabs.Left - Ui.S(10), x2 = settingsButton.Left - Ui.S(8);
                using (var pen = new Pen(Ui.StructureSoft))
                {
                    if (!compactLayout) g.DrawLine(pen, x1, Ui.S(16), x1, header.Height - Ui.S(16));
                    g.DrawLine(pen, captionButtons.Left - Ui.S(10), Ui.S(16), captionButtons.Left - Ui.S(10), header.Height - Ui.S(16));
                }
            }
        }

        private void LayoutHeader()
        {
            if (header == null || captionButtons == null) return;
            int h = header.Height;
            int capW = Ui.S(138), capH = Ui.S(32);
            captionButtons.SetBounds(header.Width - capW - Ui.S(10), (h - capH) / 2, capW, capH);
            int icon = Ui.S(36);
            int x = captionButtons.Left - Ui.S(20) - icon;
            settingsButton.SetBounds(x, (h - icon) / 2, icon, icon);
            x -= icon + Ui.S(4);
            helpButton.SetBounds(x, (h - icon) / 2, icon, icon);
            x -= icon + Ui.S(4);
            searchButton.SetBounds(x, (h - icon) / 2, icon, icon);
            int utilitiesLeft = x - Ui.S(8);

            // The wordmark remains viable through the reference 1024 px layout:
            // PrismTabs first absorbs the missing width in its generous padding
            // before any caption is compressed.  Below roughly 980 px the icon
            // lockup is the honest density choice.
            bool narrow = header.Width < Ui.S(980);
            destinationTabs.ForceDenseIcons = narrow;
            brandMark.Compact = narrow;
            int brandWidth = brandMark.PreferredWidth();
            brandMark.SetBounds(Ui.S(10), 0, brandWidth, h - Ui.S(3));

            // Session indicators sit just left of the utilities.
            int chipH = Ui.S(28);
            int right = utilitiesLeft;
            if (headerVoice.Visible)
            {
                int w = Math.Min(Ui.S(200), headerVoice.PreferredWidthFor(headerVoice.Text));
                headerVoice.SetBounds(right - w, (h - chipH) / 2, w, chipH);
                right -= w + Ui.S(8);
            }
            if (headerStop.Visible)
            {
                headerStop.SetBounds(right - icon, (h - icon) / 2, icon, icon);
                right -= icon + Ui.S(2);
            }
            if (headerSession.Visible)
            {
                int w = Math.Min(Ui.S(240), headerSession.PreferredWidthFor(headerSession.Text));
                headerSession.SetBounds(right - w, (h - chipH) / 2, w, chipH);
                right -= w + Ui.S(8);
            }

            int tabsWidth = destinationTabs.PreferredWidth() + Ui.S(16);
            int left = brandMark.Right + Ui.S(12);
            int center = (header.Width - tabsWidth) / 2;
            int tabsX = Math.Max(left, Math.Min(center, right - tabsWidth));
            destinationTabs.SetBounds(tabsX, 0, Math.Max(Ui.S(120), Math.Min(tabsWidth, right - tabsX)), h - Ui.S(3));
            header.Invalidate();
        }

        // ---------------- layout engine ----------------

        private void LayoutShell()
        {
            if (!shellBuilt || body == null || closing) return;
            body.SuspendLayout();
            try { LayoutShellCore(); }
            finally { body.ResumeLayout(false); }
            // Re-apply after the layout transaction. A Top|Left anchor was
            // pinning these controls to the sheet origin, so the caption sat
            // in the rounded corner. Anchor None is set before the move.
            LayoutLookSheetHeader();
            PlaceSheetDismiss(voiceTuneClose, voiceTuning);
            SyncSheetTitleReserve(voiceTuning, voiceTuneClose);
            LayoutHeader();
        }

        // Header dismiss control for a compact sheet. The rectangle is inset
        // past the panel radius and sized to the caption, so "Close" is a
        // control in the header rather than clipped text on the corner.
        private bool TrySheetDismissBounds(FluxButton close, Control host, out Rectangle bounds)
        {
            bounds = Rectangle.Empty;
            if (close == null || host == null || !close.Visible) return false;
            if (host.ClientSize.Width < Ui.S(80) || host.ClientSize.Height < Ui.S(40)) return false;
            var panel = host as PrismPanel;
            int radius = panel != null ? panel.Radius : Ui.S(10);
            int inset = Math.Max(Ui.S(14), radius + Ui.S(8));
            int textW = TextRenderer.MeasureText(close.Text ?? "", close.Font,
                new Size(int.MaxValue, int.MaxValue),
                TextFormatFlags.NoPadding | TextFormatFlags.NoPrefix | TextFormatFlags.SingleLine).Width;
            int width = Math.Max(Ui.S(88), textW + Ui.S(28));
            int height = Math.Max(Ui.S(34), (close.Font != null ? close.Font.Height : Ui.S(16)) + Ui.S(12));
            int limit = host.ClientSize.Width - inset * 2;
            if (width > limit) width = Math.Max(Ui.S(48), limit);
            int y = Math.Max(inset, (Ui.S(58) - height) / 2);
            int x = Math.Max(inset, host.ClientSize.Width - inset - width);
            bounds = new Rectangle(x, y, width, height);
            return true;
        }

        private void PlaceSheetDismiss(FluxButton close, Control host)
        {
            if (placingSheetDismiss) return;
            Rectangle bounds;
            if (!TrySheetDismissBounds(close, host, out bounds)) return;
            if (close.Anchor != AnchorStyles.None) close.Anchor = AnchorStyles.None;
            if (close.Bounds == bounds) return;
            placingSheetDismiss = true;
            try
            {
                close.Bounds = bounds;
                close.BringToFront();
            }
            finally { placingSheetDismiss = false; }
        }

        // A docked sheet title keeps a right pad only while the dismiss
        // control is actually showing. The wide voice column has no Close.
        private void SyncSheetTitleReserve(Control host, FluxButton close)
        {
            if (host == null) return;
            Rectangle dismiss;
            int reserve = TrySheetDismissBounds(close, host, out dismiss)
                ? Math.Max(Ui.S(16), host.ClientSize.Width - dismiss.Left + Ui.S(8))
                : Ui.S(16);
            foreach (Control child in host.Controls)
            {
                var label = child as Label;
                if (label == null || label.Dock != DockStyle.Top) continue;
                if (label.Padding.Right == reserve) continue;
                label.Padding = new Padding(label.Padding.Left, label.Padding.Top, reserve, label.Padding.Bottom);
            }
        }

        private bool ShortStudioWindow { get { return ClientSize.Height < Ui.S(540); } }

        private void LayoutShellCore()
        {
            // Keep the full set of controls at minimum height, including the
            // preview when both live strips and the two-line footer are open.
            bool shortWindow = ShortStudioWindow;
            int pad = Ui.S(shortWindow ? 8 : 14), gap = Ui.S(shortWindow ? 5 : 12);
            int topMargin = Ui.S(shortWindow ? 6 : 12), bottomMargin = shortWindow ? topMargin : pad;
            var r = new Rectangle(pad, topMargin, Math.Max(10, body.Width - pad * 2), Math.Max(10, body.Height - topMargin - bottomMargin));
            previewHeader.Height = Ui.S(shortWindow ? 36 : 44);
            previewCard.Padding = shortWindow ? new Padding(Ui.S(6), Ui.S(2), Ui.S(6), Ui.S(6)) :
                new Padding(Ui.S(10), Ui.S(6), Ui.S(10), Ui.S(10));
            // Notices are floating overlays: they never participate in layout,
            // so a transient result cannot compress or reflow the studio beneath it.
            bool wasCompact = compactLayout;
            compactLayout = body.Width < Ui.S(1000) || body.Height < Ui.S(500);
            if (!compactLayout) sheetOpen = false;
            bool editing = destination == DestStudio && editor != null;
            if (lookClose != null) lookClose.Visible = compactLayout && sheetOpen && destination == DestStudio && !editing;
            if (voiceTuneClose != null) voiceTuneClose.Visible = compactLayout && sheetOpen && destination == DestVoice;
            Rectangle sheetHost = Rectangle.Empty;

            var visible = new HashSet<Control>();
            Action<Control, Rectangle> place = (control, bounds) => {
                if (control == null) return;
                control.Bounds = bounds;
                visible.Add(control);
            };
            int barH = compactLayout ? Ui.S(58) : Ui.S(66);

            if (destination == DestStudio && !editing)
            {
                bool twoLineFooter = compactLayout;
                int studioBarH = twoLineFooter ? Ui.S(80) : Ui.S(76);
                var bar = new Rectangle(r.X, r.Bottom - studioBarH, r.Width, studioBarH);
                place(studioBar, bar);
                int cueH = compactLayout ? Ui.S(72) : Ui.S(110);
                int voiceH = compactLayout ? Ui.S(56) : Ui.S(64);
                Rectangle stage = new Rectangle(r.X, r.Y, r.Width, bar.Top - gap - r.Y);

                int lookW = Math.Max(Ui.S(300), Math.Min(Ui.S(400), r.Width * 24 / 100));
                bool inspectorVisible = !compactLayout && !lookInspectorCollapsed;
                Rectangle rightColumn = stage;
                if (inspectorVisible)
                {
                    place(lookPanel, new Rectangle(stage.X, stage.Y, lookW, stage.Height));
                    rightColumn = new Rectangle(stage.X + lookW + gap, stage.Y,
                        Math.Max(Ui.S(180), stage.Width - lookW - gap), stage.Height);
                }

                if (compactLayout && rightColumn.Width < Ui.S(430)) cueH = Ui.S(112);
                int rowsBottom = bar.Top - gap;
                if (voiceStripShown)
                {
                    place(voiceStrip, new Rectangle(rightColumn.X, rowsBottom - voiceH, rightColumn.Width, voiceH));
                    rowsBottom -= voiceH + gap;
                }
                if (directorCuesExpanded)
                {
                    place(cueDeck, new Rectangle(rightColumn.X, rowsBottom - cueH, rightColumn.Width, cueH));
                    rowsBottom -= cueH + gap;
                }
                place(previewCard, new Rectangle(rightColumn.X, rightColumn.Y,
                    rightColumn.Width, Math.Max(Ui.S(80), rowsBottom - rightColumn.Y)));

                if (compactLayout && sheetOpen)
                {
                    int sheetW = Math.Min(lookW, Math.Max(Ui.S(220), stage.Width - Ui.S(24)));
                    // Compact Your look opens from the left, matching the
                    // desktop inspector's position and preserving the subject side.
                    place(lookPanel, new Rectangle(stage.X, stage.Y, sheetW, stage.Height));
                    sheetHost = stage;
                }
                LayoutStudioBar();
            }
            else if (editing)
            {
                int headH = Ui.S(50);
                place(editHeader, new Rectangle(r.X, r.Y, r.Width, headH));
                int editBarH = compactLayout ? Ui.S(62) : Ui.S(76);
                var bar = new Rectangle(r.X, r.Bottom - editBarH, r.Width, editBarH);
                place(editBar, bar);
                var stage = new Rectangle(r.X, r.Y + headH + Ui.S(8), r.Width, bar.Top - gap - (r.Y + headH + Ui.S(8)));
                int inspectorW = Math.Max(Ui.S(380), Math.Min(Ui.S(760), stage.Width * 48 / 100));
                if (!compactLayout)
                {
                    // Editors keep the same left-to-right mental model as Studio:
                    // controls on the left, the subject/result on the right.
                    place(inspectorPanel, new Rectangle(stage.X, stage.Y, inspectorW, stage.Height));
                    place(previewCard, new Rectangle(stage.X + inspectorW + gap, stage.Y,
                        Math.Max(Ui.S(180), stage.Width - inspectorW - gap), stage.Height));
                }
                else if (editShowsPreview) place(previewCard, stage);
                else place(inspectorPanel, stage);
                LayoutEditChrome();
            }
            else if (destination == DestIdentities)
            {
                int wardrobeBarH = compactLayout ? Ui.S(70) : Ui.S(84);
                int trayInset = compactLayout ? Ui.S(6) : Ui.S(12);
                var bar = new Rectangle(r.X + trayInset, r.Bottom - wardrobeBarH - Ui.S(3),
                    Math.Max(Ui.S(160), r.Width - trayInset * 2), wardrobeBarH - Ui.S(6));
                place(wardrobeBar, bar);
                place(wardrobeMain, new Rectangle(r.X, r.Y, r.Width, bar.Top - gap - r.Y));
                LayoutWardrobe();
            }
            else if (destination == DestVoice)
            {
                var bar = new Rectangle(r.X, r.Bottom - barH, r.Width, barH);
                place(voiceBar, bar);
                var stage = new Rectangle(r.X, r.Y, r.Width, bar.Top - gap - r.Y);
                int tuneW = Ui.S(340);
                // Without the add-on there is nothing to tune; the studio
                // takes the full width instead of framing an empty column.
                bool tune = VoiceRuntimeProblem() == null;
                if (!compactLayout)
                {
                    if (tune)
                    {
                        place(voiceStudio, new Rectangle(stage.X, stage.Y, stage.Width - tuneW - gap, stage.Height));
                        place(voiceTuning, new Rectangle(stage.Right - tuneW, stage.Y, tuneW, stage.Height));
                    }
                    else place(voiceStudio, stage);
                }
                else
                {
                    place(voiceStudio, stage);
                    if (tune && sheetOpen)
                    {
                        int sheetW = Math.Min(tuneW, Math.Max(Ui.S(220), stage.Width - Ui.S(24)));
                        place(voiceTuning, new Rectangle(stage.Right - sheetW, stage.Y, sheetW, stage.Height));
                        sheetHost = stage;
                    }
                }
                LayoutVoiceStudio();
            }
            else if (destination == DestRender) place(renderSurface, r);
            else
            {
                int navW = compactLayout ? Ui.S(170) : Ui.S(214);
                place(settingsNav, new Rectangle(r.X, r.Y, navW, r.Height));
                var rest = new Rectangle(r.X + navW + gap, r.Y, r.Width - navW - gap, r.Height);
                // Section-adaptive geometry: control-dense sections (the dependency
                // center, About) give the inspector primary width instead of cramping
                // it beside decorative canvas space; surface-led sections keep the
                // balanced split.  When width runs out the canvas yields entirely
                // rather than trapping controls in a narrow strip.
                bool denseInspector = settingsSection == "About" || page == "Settings";
                bool reading = settingsSection == "Camera" || settingsSection == "Clean output" || settingsSection == "Help";
                bool instrument = settingsSection == "Performance";
                int inspectorW;
                int canvasW;
                if (reading)
                {
                    // Reading sections keep a composed pair.  Leftover stage
                    // width stays unframed instead of stretching every button.
                    int maxCanvas = Ui.S(640);
                    int maxInspector = Ui.S(480);
                    canvasW = Math.Min(maxCanvas, Math.Max(Ui.S(240), (rest.Width - gap) * 56 / 100));
                    inspectorW = Math.Min(maxInspector, Math.Max(Ui.S(240), rest.Width - gap - canvasW));
                    if (canvasW + inspectorW + gap > rest.Width)
                    {
                        inspectorW = Math.Max(Ui.S(200), rest.Width - gap - canvasW);
                        if (canvasW + inspectorW + gap > rest.Width)
                            canvasW = Math.Max(Ui.S(180), rest.Width - gap - inspectorW);
                    }
                }
                else if (instrument)
                {
                    inspectorW = Math.Max(Ui.S(280), Math.Min(Ui.S(360), rest.Width * 30 / 100));
                    canvasW = rest.Width - inspectorW - gap;
                }
                else if (denseInspector)
                {
                    inspectorW = Math.Max(Ui.S(340), Math.Min(Ui.S(620), rest.Width * 56 / 100));
                    canvasW = rest.Width - inspectorW - gap;
                }
                else
                {
                    inspectorW = Math.Max(Ui.S(300), Math.Min(Ui.S(460), rest.Width * 42 / 100));
                    canvasW = rest.Width - inspectorW - gap;
                }
                bool hideCanvas = denseInspector && canvasW < Ui.S(240);
                if (hideCanvas)
                {
                    inspectorW = rest.Width;
                    workspaceCanvas.Visible = false;
                    place(inspectorPanel, rest);
                }
                else
                {
                    workspaceCanvas.Visible = true;
                    int canvasH = rest.Height;
                    int inspectorH = rest.Height;
                    int inspectorX = rest.Right - inspectorW;
                    if (reading)
                    {
                        // Keep the summary and the controls adjacent.  Size each
                        // frame to its content so the unused stage stays unframed.
                        inspectorX = rest.X + canvasW + gap;
                        if (workspaceContent != null)
                            canvasH = Math.Min(rest.Height, Math.Max(Ui.S(260), workspaceContent.Height + Ui.S(40)));
                        if (right != null)
                            inspectorH = Math.Min(rest.Height, Math.Max(Ui.S(260), right.Height + Ui.S(72)));
                    }
                    place(workspaceCanvas, new Rectangle(rest.X, rest.Y, canvasW, canvasH));
                    place(inspectorPanel, new Rectangle(inspectorX, rest.Y, inspectorW, inspectorH));
                }
            }

            foreach (Control control in new Control[] { previewCard, lookPanel, cueDeck, voiceStrip, studioBar, editHeader, editBar, inspectorPanel,
                workspaceCanvas, settingsNav, wardrobeMain, wardrobeBar, voiceStudio, voiceTuning, voiceBar, renderSurface })
                if (control != null) control.Visible = visible.Contains(control);
            // Compact sheets float above the stage they cover.
            if (compactLayout && sheetOpen && sheetScrim != null && sheetHost.Width > 0)
            {
                sheetScrim.Bounds = sheetHost;
                sheetScrim.Visible = true;
                sheetScrim.BringToFront();
                if (lookPanel.Visible) lookPanel.BringToFront();
                if (voiceTuning.Visible) voiceTuning.BringToFront();
            }
            else if (sheetScrim != null) sheetScrim.Visible = false;
            if (notice != null && notice.Visible)
            {
                Control host = previewCard.Visible ? previewCard :
                    wardrobeMain != null && wardrobeMain.Visible ? wardrobeMain :
                    voiceStudio != null && voiceStudio.Visible ? voiceStudio :
                    workspaceCanvas.Visible ? workspaceCanvas :
                    inspectorPanel.Visible ? inspectorPanel : null;
                int hostX = host != null ? host.Left : r.X;
                int hostTop = host != null ? host.Top : r.Y;
                int hostW = host != null ? host.Width : r.Width;
                int hostBottom = host != null ? host.Bottom : r.Bottom;
                int widthLimit = Math.Max(Ui.S(180), hostW - Ui.S(24));
                int w = Math.Min(Ui.S(420), widthLimit);
                w = Math.Min(w, r.Width);
                int h = Math.Min(notice.PreferredHeight(w), Math.Max(Ui.S(56), r.Height - Ui.S(16)));
                int x = hostX + Math.Max(0, hostW - w - Ui.S(12));
                x = Math.Max(r.X, Math.Min(x, r.Right - w));
                // Studio keeps the toast inside the preview, clear of transport.
                // Voice keeps it off the measured plot, the route and the meters.
                // Reading settings use the unused lower field instead of the summary.
                int topInset = host == previewCard ? Ui.S(54) :
                    host == wardrobeMain ? Ui.S(72) : Ui.S(12);
                int y = hostTop + topInset;
                bool readingSettings = destination == DestSettings && host == workspaceCanvas &&
                    (settingsSection == "Camera" || settingsSection == "Clean output" || settingsSection == "Help");
                if (readingSettings)
                {
                    x = hostX + Ui.S(16);
                    y = hostBottom - h - Ui.S(16);
                }
                else if (host == voiceStudio)
                {
                    // The measured plot, route and transport stay clear.  When
                    // tuning is open the toast uses the bottom of that column.
                    if (voiceTuning != null && voiceTuning.Visible)
                    {
                        w = Math.Min(w, Math.Max(Ui.S(180), voiceTuning.Width - Ui.S(20)));
                        h = Math.Min(notice.PreferredHeight(w), Math.Max(Ui.S(64), voiceTuning.Height / 3));
                        x = voiceTuning.Left + Ui.S(10);
                        y = voiceTuning.Bottom - h - Ui.S(12);
                    }
                    else if (voiceHeader != null)
                    {
                        // Tuning is closed.  Keep the toast inside the header band
                        // so it cannot cover the measured plot.
                        w = Math.Min(Ui.S(300), Math.Max(Ui.S(160), voiceStudio.Width / 3));
                        h = Math.Max(Ui.S(28), Math.Min(notice.PreferredHeight(w), Math.Max(Ui.S(28), voiceHeader.Height - Ui.S(4))));
                        x = voiceStudio.Left + voiceHeader.Left + Math.Max(0, voiceHeader.Width - w - Ui.S(8));
                        y = voiceStudio.Top + voiceHeader.Top + Math.Max(0, (voiceHeader.Height - h) / 2);
                    }
                }
                else if (host == wardrobeMain && wardrobeScroll != null && wardrobeGrid != null)
                {
                    int gridRight = wardrobeMain.Left + wardrobeScroll.Left + wardrobeScroll.Content.Left + wardrobeGrid.Left + wardrobeGrid.Width;
                    int freeRight = wardrobeMain.Right - gridRight;
                    if (freeRight > w + Ui.S(20))
                    {
                        x = gridRight + Ui.S(8);
                        y = wardrobeMain.Top + wardrobeScroll.Top + Ui.S(8);
                    }
                }
                int clampLeft = hostX, clampTop = hostTop, clampW = hostW, clampBottom = hostBottom;
                if (host == voiceStudio && voiceTuning != null && voiceTuning.Visible)
                {
                    clampLeft = voiceTuning.Left;
                    clampTop = voiceTuning.Top;
                    clampW = voiceTuning.Width;
                    clampBottom = voiceTuning.Bottom;
                }
                int maxY = Math.Max(clampTop + Ui.S(4), clampBottom - h - Ui.S(8));
                y = Math.Max(clampTop + Ui.S(4), Math.Min(y, maxY));
                x = Math.Max(clampLeft, Math.Min(x, clampLeft + Math.Max(0, clampW - w)));
                notice.SetBounds(x, y, w, h);
                notice.BringToFront();
            }
            if (wasCompact != compactLayout && shellBuilt) RefreshContextChips();
            ReflowInspectorWidths();
        }

        private void ToggleSheet()
        {
            sheetOpen = !sheetOpen;
            LayoutShell();
            if (sheetOpen)
            {
                Control target = destination == DestVoice ? (Control)voiceTuning : lookPanel;
                target.SelectNextControl(target, true, true, true, false);
            }
            else if (studioBar.Visible && lookButton != null) lookButton.Focus();
            else if (voiceBar.Visible && voiceTuningButton != null) voiceTuningButton.Focus();
        }

        // ---------------- navigation ----------------

        private string CanonicalPage(string name)
        {
            switch (name)
            {
                case "Appearance":
                case "Eyes":
                case "Skin":
                case "Lips":
                    refinementFocus = name;
                    return "Refinement";
                case "Camera": return "Capture";
                case "Profiles": return "Identities";
                case "Advanced":
                case "About":
                case "Runtime": return "Settings";
                default:
                    if (name != "Refinement") refinementFocus = null;
                    return name;
            }
        }

        private void GoDestination(string name)
        {
            if (name == DestStudio) Navigate(editor == null ? "Studio" : EditorPage(editor));
            else if (name == DestIdentities) Navigate("Identities");
            else if (name == DestVoice) Navigate("Voice");
            else if (name == DestRender)
            {
                if (RenderStudioAvailable) Navigate(DestRender);
                else SetStatus("Render Studio is not included in this consumer build.", false);
            }
            else Navigate("Settings");
        }

        private static string EditorPage(string editorName)
        {
            return editorName == EditFace ? "Avatars" : editorName == EditMakeup ? "Makeup" :
                editorName == EditHybratrix || editorName == "Lighting" ? "HYBRATRIX" : "Refinement";
        }

        private void DismissForeignNotice()
        {
            if (noticeQueue.Count != 0)
            {
                var keep = new Queue<QueuedNotice>();
                foreach (QueuedNotice queued in noticeQueue)
                    if (queued.Tag == null || queued.Tag == destination) keep.Enqueue(queued);
                noticeQueue.Clear();
                foreach (QueuedNotice queued in keep) noticeQueue.Enqueue(queued);
            }
            if (notice != null && notice.Visible && notice.DestinationTag != null && notice.DestinationTag != destination)
                notice.Dismiss();
        }

        private void Navigate(string name)
        {
            if (!shellBuilt) return;
            string previousSection = settingsSection;
            string requested = name;
            if (requested == "Refinement" && page == "Refinement" && refinementFocus != null)
                requested = refinementFocus;
            if (requested == "Settings")
                requested = SectionPage(settingsSection);
            name = CanonicalPage(requested);
            if (name == DestRender && !RenderStudioAvailable)
            {
                SetStatus("Render Studio is not included in this consumer build.", false);
                name = "Studio";
            }
            if (name == "Settings") settingsSection = "About";
            bool focusInTabs = destinationTabs.Focused;
            string previousDestination = destination;
            string previousPage = page;
            page = name;
            switch (name)
            {
                case "Studio": destination = DestStudio; editor = null; break;
                case "Avatars": destination = DestStudio; editor = EditFace; break;
                case "Refinement": destination = DestStudio; editor = EditRefinement; break;
                case "Makeup": destination = DestStudio; editor = EditMakeup; break;
                case "HYBRATRIX": destination = DestStudio; editor = EditHybratrix; break;
                case "Identities": destination = DestIdentities; break;
                case "Voice": destination = DestVoice; break;
                case DestRender: destination = DestRender; break;
                case "Capture": destination = DestSettings; settingsSection = "Camera"; break;
                case "Output": destination = DestSettings; settingsSection = "Clean output"; break;
                case "Interface": destination = DestSettings; settingsSection = "Interface"; break;
                case "Performance": destination = DestSettings; settingsSection = "Performance"; break;
                case "Components": destination = DestSettings; settingsSection = "Components"; break;
                case "Sharing": destination = DestSettings; settingsSection = "Sharing"; break;
                case "Help": destination = DestSettings; settingsSection = "Help"; break;
                default: destination = DestSettings; page = "Settings"; break;
            }
            if (previousDestination != destination) { sheetOpen = false; DismissForeignNotice(); }
            destinationTabs.SelectedIndex = destination == DestStudio ? 0 : destination == DestIdentities ? 1 :
                destination == DestVoice ? 2 : destination == DestRender ? 3 : -1;
            foreach (var button in settingsNavButtons)
            {
                button.Selected = destination == DestSettings && button.Text == settingsSection;
                button.Invalidate();
            }
            settingsButton.Selected = destination == DestSettings;
            settingsButton.Kind = destination == DestSettings ? FluxButtonKind.Nav : FluxButtonKind.Ghost;
            settingsButton.Invalidate();

            // Navigation rebuilds surfaces in place; without a veil the half-torn
            // composition paints strip by strip over the stale preview.  Capture
            // the departing surface now so it can dissolve over the arrival
            // instead.  Harnesses and reduced-motion modes keep the instant cut.
            Bitmap transitionFrom = null;
            bool navigationChanged = previousPage != page || previousDestination != destination;
            long transitionPixels = body == null ? 0 : (long)Math.Max(0, body.Width) * Math.Max(0, body.Height);
            // Full-window bitmaps compete with a live transform and grow with
            // the window.  Skip them while the engine is running or the body
            // exceeds roughly 1600×1000.  The state change itself is immediate.
            bool skipDissolve = engine != null || transitionPixels > 1600L * 1000L;
            string skipReason = engine != null ? "live session" : transitionPixels > 1600L * 1000L ? "window above 1.6 megapixels" : "";
            var dissolveWatch = Stopwatch.StartNew();
            if (Visible && !closing && !testRun && Motion.InteractionEnabled && body.Width > 0 &&
                navigationChanged && !skipDissolve)
            {
                transitionFrom = new Bitmap(Math.Max(1, body.Width), Math.Max(1, body.Height));
                body.DrawToBitmap(transitionFrom, new Rectangle(0, 0, body.Width, body.Height));
            }
            else if (navigationChanged && !testRun && Motion.InteractionEnabled)
                Motion.NoteDissolve(0, transitionPixels, true, skipReason);

            // Reconstruction invalidates every hover/focus owner; clear the
            // semantic interaction state before disposing those controls.
            SpectrixClearInteraction();
            LayoutShell();
            right.SuspendLayout();
            while (right.Controls.Count != 0)
                right.Controls[0].Dispose();
            if (previousDestination != destination || previousPage != page || previousSection != settingsSection)
                rightScroll.ResetScroll();
            inspectorHeading.Visible = destination == DestSettings;
            inspectorHeading.Text = settingsSection == "Camera" ? "Camera controls" :
                settingsSection == "Clean output" ? "Output controls" : settingsSection;
            switch (page)
            {
                case "Avatars": DrawFaceSourceEditor(); break;
                case "Refinement": DrawRefinementStudio(refinementFocus); break;
                case "Makeup": DrawMakeupStudio(); break;
                case "HYBRATRIX": DrawHybratrixStudio(); break;
                case "Capture": DrawCamera(); break;
                case "Interface": DrawInterfaceSettings(); break;
                case "Performance": DrawPerformance(); break;
                case "Components": DrawComponents(); break;
                case "Sharing": DrawSharing(); break;
                case "Output": DrawOutput(); break;
                case "Settings": DrawSettingsWorkspace(requested); break;
                case "Help": DrawHelp(); break;
            }
            right.ResumeLayout(true);
            RenderWorkspaceSurface(page);
            if (destination == DestIdentities) RefreshWardrobe();
            if (destination == DestVoice) RefreshVoiceStudio();
            if (destination == DestRender) EnterRenderStudio();
            RefreshEditChrome();
            LayoutShell();
            ShowPageTip();
            if (transitionFrom != null)
            {
                try
                {
                    // The arrival surface is already fully composed: capture it
                    // without a paint round-trip, then let the veil dissolve the
                    // departure over it.  Everything before the next paint is
                    // hidden behind the veil, so no half-built frame can show.
                    var transitionTo = new Bitmap(Math.Max(1, body.Width), Math.Max(1, body.Height));
                    body.DrawToBitmap(transitionTo, new Rectangle(0, 0, body.Width, body.Height));
                    dissolveWatch.Stop();
                    Motion.NoteDissolve(dissolveWatch.ElapsedMilliseconds, transitionPixels, false, "captured");
                    var transition = new WorkspaceTransition(transitionFrom, transitionTo) {
                        Bounds = new Rectangle(0, 0, body.Width, body.Height) };
                    body.Controls.Add(transition);
                    transition.BringToFront();
                    // Floating layers live above the page surface, not inside it.
                    if (sheetScrim != null && sheetScrim.Visible) sheetScrim.BringToFront();
                    if (notice != null && notice.Visible) notice.BringToFront();
                }
                catch { transitionFrom.Dispose(); }
            }
            SpectrixUpdateViewportMode();
            RefreshContextChips();
            if (focusInTabs && destinationTabs.Visible) destinationTabs.Focus();
        }

        private void ShowPageTip()
        {
            if (destination == DestIdentities)
                ShowFirstTip("identities", "Identities are saved looks you can switch between live. Relinking a voice model or index only points to your files; nothing is copied.", wardrobeMain);
            else if (destination == DestVoice)
            {
                ShowFirstTip("voice", "Voice is optional. The camera studio never depends on it, and if conversion fails the microphone stays silent rather than passing through raw audio.", voiceStudio);
                MaybeOfferVoiceWizard();
                MaybePrewarmVoice();
            }
            else if (page == "Refinement")
                ShowFirstTip("refinement_overrange", "Exact numeric entry can exceed the slider on supported sculpting controls, up to the documented extended ceiling. Extreme presets use the same bounded path.", rightScroll);
            else if (page == "Output")
                ShowFirstTip("adaptive_live", "Adaptive Live keeps zero-face video live, while face-present uncertainty still holds the last verified frame. Persistent remains available when any live-camera reveal is unacceptable.", rightScroll);
            else if (page == "Performance")
                ShowFirstTip("performance", "TEMPO turns measured stage costs into plain-language, reversible guidance; the interface never invents unavailable telemetry.", rightScroll);
        }

        private void RenderWorkspaceSurface(string name)
        {
            workspaceContent.SuspendLayout();
            try
            {
                bool reuseCapture = name == "Capture" && cameraSummary != null && !cameraSummary.IsDisposed;
                bool reuseSettings = runtimeSummary != null && !runtimeSummary.IsDisposed && settingsSummaryPage == name
                    && runtimeSummary.Width == SurfaceWidth();
                if (destination != DestSettings || !(reuseCapture || reuseSettings))
                    while (workspaceContent.Controls.Count != 0)
                        workspaceContent.Controls[0].Dispose();
                if (destination != DestSettings) return;
                switch (name)
                {
                    case "Capture": DrawCaptureSurface(); break;
                    case "Performance": DrawPerformanceSurface(); break;
                    case "Output": DrawOutputSurface(); break;
                    case "Help": DrawHelpSurface(); break;
                    default: DrawSettingsSurface(); break;
                }
            }
            finally { workspaceContent.ResumeLayout(true); }
        }

        // Shared refresh of every context surface from authoritative state.
        // Cheap and idempotent; called after navigation, edits and session
        // transitions (never per frame).
        private void RefreshContextChips()
        {
            if (!shellBuilt) return;
            RefreshLookPanel();
            RefreshStudioBar();
            RefreshEditChrome();
            RefreshSessionPresentation();
            RefreshSplitCompareButton();
            if (destination == DestIdentities) RefreshWardrobeSelection();
            if (previewMeta != null)
            {
                string previewMode = SpectrixViewportActive && engine != null ? "Anatomy preview" : SpectrixViewportActive ? "Anatomy preview  •  camera off" :
                    preview.NativeSize ? "Native size" : "Fit to frame";
                if (splitCompareArmed) previewMode += "  •  split raw/transformed";
                previewMeta.Text = previewMode;
                LayoutPreviewHeader();
            }
            // Session lifecycle exits are numerous; the strip derives its
            // visibility centrally here as well as on telemetry, so no stop or
            // failure path can strand a stale operator-voice row.
            RefreshVoiceStrip();
        }

        // ---------------- keyboard ----------------

        protected override bool ProcessCmdKey(ref Message msg, Keys keyData)
        {
            if (keyData == Keys.Escape)
            {
                if (blemishPickArmed) { SetBlemishPickArmed(false); return true; }
                if (notice != null && notice.Visible && notice.ContainsFocus) { notice.Dismiss(); return true; }
                if (compactLayout && sheetOpen) { ToggleSheet(); return true; }
                if (destination == DestStudio && editor != null && !(ActiveControl is TextBox)) { Navigate("Studio"); return true; }
            }
            Keys cueKey = keyData & Keys.KeyCode;
            if ((keyData & Keys.Modifiers) == (Keys.Control | Keys.Shift) && !(ActiveControl is TextBox))
            {
                int cueSlot = -1;
                if (cueKey >= Keys.D1 && cueKey <= Keys.D8) cueSlot = (int)(cueKey - Keys.D1);
                else if (cueKey >= Keys.NumPad1 && cueKey <= Keys.NumPad8) cueSlot = (int)(cueKey - Keys.NumPad1);
                if (cueSlot >= 0 && cueSlot < DirectorCueCount)
                {
                    ActivateDirectorCue(cueSlot);
                    return true;
                }
            }
            if (keyData == (Keys.Control | Keys.F) && destination == DestIdentities)
            {
                wardrobeSearch.Focus();
                wardrobeSearch.SelectAll();
                return true;
            }
            if (keyData == (Keys.Control | Keys.K)) { OpenCommandPalette(); return true; }
            if (keyData == (Keys.Control | Keys.D1)) { GoDestination(DestStudio); return true; }
            if (keyData == (Keys.Control | Keys.D2)) { GoDestination(DestIdentities); return true; }
            if (keyData == (Keys.Control | Keys.D3)) { GoDestination(DestVoice); return true; }
            if (keyData == (Keys.Control | Keys.D4)) { GoDestination(DestRender); return true; }
            if (keyData == (Keys.Control | Keys.Oemcomma)) { Navigate("Settings"); return true; }
            if (keyData == Keys.F1) { Navigate("Help"); return true; }
            if (keyData == (Keys.Control | Keys.E)) { Navigate(editor == null ? "Refinement" : EditorPage(editor)); return true; }
            if (keyData == (Keys.Control | Keys.Shift | Keys.L) && destination == DestStudio && editor == null && !(ActiveControl is TextBox))
            {
                SetLookInspectorCollapsed(compactLayout ? sheetOpen : !lookInspectorCollapsed);
                return true;
            }
            if (keyData == (Keys.Control | Keys.Enter)) { ToggleCamera(); return true; }
            if (keyData == (Keys.Control | Keys.B) && !(ActiveControl is TextBox)) { ToggleTransformationBypass(); return true; }
            if (keyData == (Keys.Control | Keys.M)) { TogglePrivacyCut(); return true; }
            if (keyData == (Keys.Control | Keys.Shift | Keys.S)) { SaveLiveScreenshot(); return true; }
            if (keyData == (Keys.Control | Keys.Z) && !(ActiveControl is TextBox))
            {
                if (UndoAppearance()) return true;
            }
            if ((keyData == (Keys.Control | Keys.Y) || keyData == (Keys.Control | Keys.Shift | Keys.Z)) && !(ActiveControl is TextBox))
            {
                if (RedoAppearance()) return true;
            }
            return base.ProcessCmdKey(ref msg, keyData);
        }

        // ---------------- notices ----------------

        private bool inSessionPoll;
        private struct QueuedNotice
        {
            public string Text;
            public bool Error;
            public string Detail;
            public string Tag;
        }
        private readonly Queue<QueuedNotice> noticeQueue = new Queue<QueuedNotice>();
        private static readonly string[] SessionStatePrefixes = {
            "Camera standby", "Starting engine", "Transformed output", "Generated input", "Applying appearance",
            "Updating appearance", "Switching identity", "Live camera passthrough", "Live camera — no face", "Tracking lost", "Waiting for",
            "Expired transformed", "Applying identity configuration", "Unreadable transformed", "No verified",
            "Synthetic tracking", "Adjust geometry", "Models and avatar", "Stale camera", "Portable runtime validated",
            "Camera stalled", "Multiple faces", "Replacement unverified",
            "Identity ready · camera standby", "Avatar selected · camera standby" };

        // Result and recovery messages surface as a dismissible floating notice.
        // High-frequency session state (frame freshness, holds) belongs to the
        // session presenter and never toasts.
        private void ShowNotice(string text, bool error)
        {
            ShowNotice(text, error, null);
        }

        // Technical detail travels separately from the plain-language message:
        // the operator reads what happened, and can copy the exact engine text
        // for support without it dominating the notice.
        private void ShowNotice(string text, bool error, string detail)
        {
            if (notice == null || closing || string.IsNullOrEmpty(text)) return;
            if (!error)
                foreach (string prefix in SessionStatePrefixes)
                    if (text.StartsWith(prefix, StringComparison.Ordinal)) return;
            // Voice endpoint enumeration can complete after the operator has
            // already left Voice.  That asynchronous result belongs to the Voice
            // destination; do not let it occlude unrelated Settings or Studio work.
            if (!error && destination != DestVoice &&
                text.StartsWith("Voice endpoints:", StringComparison.Ordinal)) return;
            var item = new QueuedNotice { Text = text, Error = error, Detail = detail, Tag = destination };
            if (notice.Visible)
            {
                if (string.Equals(notice.Text, text, StringComparison.Ordinal)) return;
                if (error && !notice.IsError)
                {
                    if (noticeQueue.Count < 3)
                        noticeQueue.Enqueue(new QueuedNotice { Text = notice.Text, Error = false, Detail = null, Tag = notice.DestinationTag });
                    notice.DestinationTag = item.Tag;
                    notice.Show(item.Text, item.Error, item.Detail);
                    LayoutShell();
                    return;
                }
                if (noticeQueue.Count < 3) noticeQueue.Enqueue(item);
                return;
            }
            notice.DestinationTag = item.Tag;
            notice.Show(item.Text, item.Error, item.Detail);
            LayoutShell();
        }
    }

    // Dismissible single-message floating notice.  Confirmations fade after a
    // short dwell and problems dwell longer.  Keyboard reachable.
    internal sealed class NoticeToast : Control
    {
        internal readonly MotionChannel Entrance;
        private Bitmap previous;
        private readonly Timer dwell = new Timer();
        private readonly Timer progress = new Timer();
        private bool error;
        private string detail;
        private Rectangle detailLink;
        private Rectangle closeLink;
        private bool detailCopied;
        private bool closeHot, detailHot;
        private DateTime shownUtc;
        private int dwellMilliseconds;
        // Notices are scoped to the destination that raised them: a Voice device
        // enumeration never leaks into Studio or Identities, and navigating away
        // dismisses rather than occluding unrelated work.
        public string DestinationTag;
        public event EventHandler Dismissed;

        public NoticeToast()
        {
            SetStyle(ControlStyles.UserPaint | ControlStyles.AllPaintingInWmPaint |
                ControlStyles.OptimizedDoubleBuffer | ControlStyles.ResizeRedraw | ControlStyles.Selectable, true);
            BackColor = Ui.Void;
            TabStop = true;
            Cursor = Cursors.Hand;
            AccessibleRole = AccessibleRole.Alert;
            Entrance = new MotionChannel(this);
            Entrance.Completed += RetirePrevious;
            dwell.Tick += (s, e) => Dismiss(true);
            progress.Interval = 80;
            progress.Tick += (s, e) => { if (Visible) Invalidate(); };
        }

        public bool IsError { get { return error; } }

        protected override void OnResize(EventArgs e)
        {
            base.OnResize(e);
            if (Width <= 0 || Height <= 0) return;
            using (var path = Ui.Rounded(new Rectangle(0, 0, Width, Height), Ui.S(12)))
                Region = new Region(path);
        }

        public void Show(string text, bool isError)
        {
            Show(text, isError, null);
        }

        public void Show(string text, bool isError, string technicalDetail)
        {
            if (Visible && IsHandleCreated && Motion.InteractionEnabled && Width > 0 && Height > 0)
            {
                var snapshot = new Bitmap(Width, Height);
                DrawToBitmap(snapshot, ClientRectangle);
                RetirePrevious();
                previous = snapshot;
            }
            Text = text;
            error = isError;
            detail = string.IsNullOrEmpty(technicalDetail) ? null : technicalDetail;
            detailCopied = false;
            closeHot = false;
            detailHot = false;
            shownUtc = DateTime.UtcNow;
            dwellMilliseconds = isError ? 16000 : 5200;
            AccessibleName = (isError ? "Problem: " : "Notice: ") + text +
                (detail == null ? "" : "  Technical details can be copied from this notice.");
            Visible = true;
            Entrance.Snap(0);
            Entrance.To(1, Motion.DialogMs);
            dwell.Stop();
            dwell.Interval = dwellMilliseconds;
            dwell.Start();
            progress.Stop();
            progress.Start();
            Invalidate();
            AccessibilityNotifyClients(AccessibleEvents.NameChange, -1);
        }

        private void RetirePrevious()
        {
            if (previous != null) { previous.Dispose(); previous = null; }
        }

        public void Dismiss(bool animate = false)
        {
            dwell.Stop();
            progress.Stop();
            if (!Visible) return;
            if (animate) ClosingSurface.Fade(this, FindForm(), 1);
            Entrance.Snap(0);
            RetirePrevious();
            Visible = false;
            var handler = Dismissed;
            if (handler != null) handler(this, EventArgs.Empty);
        }

        private int MessageWidth(int width)
        {
            return Math.Max(Ui.S(80), width - Ui.S(104));
        }

        public int PreferredHeight(int width)
        {
            var size = TextRenderer.MeasureText(Text ?? "", Ui.Body, new Size(MessageWidth(width), 400),
                TextFormatFlags.WordBreak | TextFormatFlags.NoPrefix);
            int extra = detail == null ? 0 : Ui.S(22);
            int height = Ui.S(29) + size.Height + Ui.S(10) + extra + Ui.S(5);
            // No ceiling: the toast always grows to fit its full message —
            // clipping only happens when the host region itself is shorter.
            return Math.Max(Ui.S(64), height);
        }

        private double RemainingFraction()
        {
            if (dwellMilliseconds <= 0) return 0;
            double elapsed = (DateTime.UtcNow - shownUtc).TotalMilliseconds;
            return Math.Max(0, Math.Min(1, 1 - elapsed / dwellMilliseconds));
        }

        protected override void OnMouseMove(MouseEventArgs e)
        {
            bool overClose = closeLink.Contains(e.Location);
            bool overDetail = detail != null && detailLink.Contains(e.Location);
            if (overClose != closeHot || overDetail != detailHot)
            {
                closeHot = overClose;
                detailHot = overDetail;
                Invalidate();
            }
            base.OnMouseMove(e);
        }

        protected override void OnMouseLeave(EventArgs e)
        {
            if (closeHot || detailHot)
            {
                closeHot = false;
                detailHot = false;
                Invalidate();
            }
            base.OnMouseLeave(e);
        }

        protected override void OnMouseDown(MouseEventArgs e)
        {
            if (detail != null && detailLink.Contains(e.Location))
            {
                try { Clipboard.SetText(detail); } catch { }
                detailCopied = true;
                Invalidate();
                base.OnMouseDown(e);
                return;
            }
            base.OnMouseDown(e);
        }

        protected override void OnClick(EventArgs e)
        {
            if (detail != null && detailLink.Contains(PointToClient(Cursor.Position))) return;
            Dismiss(true);
            base.OnClick(e);
        }

        protected override void OnKeyDown(KeyEventArgs e)
        {
            if (e.KeyCode == Keys.Enter || e.KeyCode == Keys.Space || e.KeyCode == Keys.Escape) { Dismiss(e.KeyCode != Keys.Escape); e.Handled = true; }
            base.OnKeyDown(e);
        }

        protected override void Dispose(bool disposing)
        {
            if (disposing)
            {
                RetirePrevious();
                dwell.Dispose();
                progress.Dispose();
            }
            base.Dispose(disposing);
        }

        protected override void OnPaint(PaintEventArgs e)
        {
            var g = e.Graphics;
            if (Entrance.Value >= 1 || Width < 1 || Height < 1) { PaintCard(g); return; }
            g.Clear(BackColor);
            if (previous != null) g.DrawImageUnscaled(previous, 0, 0);
            using (var card = new Bitmap(Width, Height))
            using (var attributes = new System.Drawing.Imaging.ImageAttributes())
            {
                using (var canvas = Graphics.FromImage(card)) PaintCard(canvas);
                attributes.SetColorMatrix(new System.Drawing.Imaging.ColorMatrix { Matrix33 = (float)Entrance.Value });
                int dy = (int)Math.Round((1 - Entrance.Value) * Ui.S(10));
                g.DrawImage(card, new Rectangle(0, dy, Width, Height), 0, 0, Width, Height, GraphicsUnit.Pixel, attributes);
                detailLink.Offset(0, dy);
                closeLink.Offset(0, dy);
            }
        }

        private void PaintCard(Graphics g)
        {
            bool highContrast = Prism.HighContrast;
            Color accent = error ? Ui.Error : Ui.Gold;
            Color textColor = highContrast ? SystemColors.WindowText : Prism.Text;
            Color quietColor = highContrast ? SystemColors.GrayText : Ui.Muted;

            if (highContrast)
                using (var brush = new SolidBrush(SystemColors.Window)) g.FillRectangle(brush, ClientRectangle);
            else
            {
                // Level-4 floating surface: deepest scar glass with mineral grain,
                // a restrained accent bloom and an opaque depth gradient inside
                // the card rather than a simulated transparent drop shadow.
                Materials.PaintSurface(g, ClientRectangle, MaterialKind.ScarGlass, error ? 91 : 90);
                using (var shade = new LinearGradientBrush(ClientRectangle,
                    Color.FromArgb(16, Ui.Spectral), Color.FromArgb(58, Ui.Ink), 58f))
                    g.FillRectangle(shade, ClientRectangle);
                Materials.PaintGlow(g, ClientRectangle, accent, error ? 18 : 12, .05, .02, .46, .82);
                Materials.PaintGlow(g, ClientRectangle, Ui.Corruption, 14, .96, .08, .38, .76);
                using (var brush = new SolidBrush(Color.FromArgb(34, Ui.Ink)))
                    g.FillRectangle(brush, 0, Math.Max(0, Height - Ui.S(5)), Width, Ui.S(5));
            }

            g.SmoothingMode = SmoothingMode.AntiAlias;
            int railWidth = Math.Max(3, Ui.S(3));
            if (!highContrast)
            {
                var rail = new Rectangle(0, 0, railWidth, Height);
                using (var brush = new LinearGradientBrush(rail,
                    Ui.Blend(accent, Color.White, .14), Ui.Blend(accent, Ui.Ink, .30), 90f))
                    g.FillRectangle(brush, rail);
            }

            int closeSize = Ui.S(24);
            closeLink = new Rectangle(Width - closeSize - Ui.S(10), Ui.S(10), closeSize, closeSize);
            int textX = Ui.S(56);
            int textWidth = Math.Max(Ui.S(60), closeLink.Left - Ui.S(10) - textX);
            int emblemSize = Ui.S(28);
            var emblem = new Rectangle(Ui.S(15), Ui.S(14), emblemSize, emblemSize);
            using (var path = Ui.CutPanel(emblem, Ui.S(7)))
            {
                Ui.FillPath(g, path, highContrast ? SystemColors.Window : Ui.Blend(Ui.ScarDeep, accent, .16));
                Ui.StrokePath(g, path, highContrast ? SystemColors.WindowText : Ui.Blend(Ui.Structure, accent, .58), 1f);
            }
            int icon = Ui.S(16);
            FluxIcons.Draw(g, error ? FluxIcon.Warning : FluxIcon.Info,
                new Rectangle(emblem.X + (emblem.Width - icon) / 2, emblem.Y + (emblem.Height - icon) / 2, icon, icon),
                highContrast ? textColor : accent, Math.Max(1.4f, Ui.S(1.5f)));

            string heading = error ? "PROBLEM" : "NOTICE";
            DisplayText.Draw(g, heading, Ui.SmallStrong,
                new Rectangle(textX, Ui.S(10), textWidth, Ui.S(14)),
                highContrast ? textColor : error ? accent : Ui.GoldDim, 1, false);

            int messageY = Ui.S(27);
            int detailReserve = detail == null ? 0 : Ui.S(22);
            int bottomReserve = Ui.S(10) + detailReserve;
            var messageRect = new Rectangle(textX, messageY, textWidth,
                Math.Max(Ui.S(14), Height - messageY - bottomReserve));
            TextRenderer.DrawText(g, Text ?? "", Ui.Body, messageRect, textColor,
                TextFormatFlags.WordBreak | TextFormatFlags.NoPrefix | TextFormatFlags.EndEllipsis);

            if (detail != null)
            {
                string action = detailCopied ? "Technical details copied" : "Copy technical details";
                var size = TextRenderer.MeasureText(action, Ui.Small);
                detailLink = new Rectangle(textX, Height - Ui.S(25), size.Width + Ui.S(8), Ui.S(17));
                Color linkColor = detailCopied ? Ui.Success : detailHot ? Ui.Spectral : Ui.Cyan;
                if (highContrast) linkColor = SystemColors.HotTrack;
                TextRenderer.DrawText(g, action, Ui.Small, detailLink, linkColor,
                    TextFormatFlags.Left | TextFormatFlags.VerticalCenter | TextFormatFlags.NoPrefix);
                if (detailHot && !detailCopied)
                    using (var pen = new Pen(linkColor, 1f))
                        g.DrawLine(pen, detailLink.Left, detailLink.Bottom - 2, detailLink.Left + size.Width, detailLink.Bottom - 2);
            }
            else detailLink = Rectangle.Empty;

            if (closeHot && !highContrast)
                using (var path = Ui.Rounded(closeLink, Ui.S(5)))
                {
                    Ui.FillPath(g, path, Ui.Blend(Ui.ScarDeep, Ui.Spectral, .09));
                    Ui.StrokePath(g, path, Ui.Blend(Ui.Structure, Ui.Spectral, .20), 1f);
                }
            int closeIcon = Ui.S(18);
            FluxIcons.Draw(g, FluxIcon.Close,
                new Rectangle(closeLink.X + (closeLink.Width - closeIcon) / 2,
                    closeLink.Y + (closeLink.Height - closeIcon) / 2, closeIcon, closeIcon),
                closeHot ? textColor : quietColor, Math.Max(1.3f, Ui.S(1.4f)));

            if (!highContrast)
            {
                int progressHeight = Math.Max(2, Ui.S(2));
                var track = new Rectangle(Ui.S(14), Height - progressHeight - 1,
                    Math.Max(1, Width - Ui.S(28)), progressHeight);
                using (var brush = new SolidBrush(Ui.Blend(Ui.StructureSoft, Ui.Ink, .35)))
                    g.FillRectangle(brush, track);
                int fillWidth = (int)Math.Round(track.Width * RemainingFraction());
                if (fillWidth > 0)
                    using (var brush = new SolidBrush(Ui.Blend(accent, Color.White, .08)))
                        g.FillRectangle(brush, track.X, track.Y, fillWidth, track.Height);

                var topLine = new Rectangle(Ui.S(14), 0, Math.Max(2, Width - Ui.S(28)), 1);
                using (var brush = new LinearGradientBrush(new Rectangle(topLine.X, 0, topLine.Width, 2),
                    Color.FromArgb(0, accent), Color.FromArgb(0, accent), 0f))
                {
                    brush.InterpolationColors = new ColorBlend(3) {
                        Colors = new[] { Color.FromArgb(0, accent), Color.FromArgb(145, Ui.Blend(accent, Color.White, .12)), Color.FromArgb(0, accent) },
                        Positions = new[] { 0f, .5f, 1f } };
                    g.FillRectangle(brush, topLine);
                }
                using (var path = Ui.Rounded(new Rectangle(0, 0, Width - 1, Height - 1), Ui.S(12)))
                    Ui.StrokePath(g, path, Ui.Blend(Prism.Edge, accent, error ? .42 : .30), 1f);
            }
            else using (var path = Ui.Rounded(new Rectangle(0, 0, Width - 1, Height - 1), Ui.S(12)))
                Ui.StrokePath(g, path, SystemColors.WindowText, 1f);

            if (Focused) Prism.FocusRing(g, new Rectangle(Ui.S(2), Ui.S(2), Width - Ui.S(5), Height - Ui.S(5)));
        }
    }

    // Opaque dissolve veil between workspace compositions.  It covers the
    // content region with the departing snapshot, then crossfades to the
    // arrival snapshot on a wall-clock envelope so the in-between rebuild can
    // never paint torn.  Self-removing; a mid-fade resize or re-navigation
    // snaps the veil to completion rather than stranding it.
    internal sealed class WorkspaceTransition : Control
    {
        private readonly MotionChannel progress;
        private Image before, after;
        private bool finishing;

        public WorkspaceTransition(Image oldImage, Image newImage)
        {
            SetStyle(ControlStyles.UserPaint | ControlStyles.AllPaintingInWmPaint |
                ControlStyles.OptimizedDoubleBuffer | ControlStyles.Opaque, true);
            BackColor = Ui.Void;
            before = oldImage;
            after = newImage;
            progress = new MotionChannel(this);
            progress.Completed += Finish;
        }

        private Control host;
        private void HostResized(object sender, EventArgs e) { Finish(); }
        protected override void OnParentChanged(EventArgs e)
        {
            if (host != null) host.Resize -= HostResized;
            base.OnParentChanged(e);
            host = Parent;
            if (host == null) return;
            host.Resize += HostResized;
            progress.To(1, Motion.WorkspaceFadeMs, true);
        }

        protected override void WndProc(ref Message m)
        {
            if (m.Msg == 0x84) { m.Result = new IntPtr(-1); return; }
            base.WndProc(ref m);
        }

        private void Finish()
        {
            if (finishing) return;
            finishing = true;
            var parent = Parent;
            if (parent != null) parent.Controls.Remove(this);
            Dispose();
        }

        protected override void OnResize(EventArgs e)
        {
            base.OnResize(e);
            if (after != null && (Width != after.Width || Height != after.Height)) Finish();
        }

        protected override void OnPaint(PaintEventArgs e)
        {
            var g = e.Graphics;
            if (after != null)
                g.DrawImage(after, new Rectangle(0, 0, Width, Height));
            else
                g.Clear(BackColor);
            double remaining = 1.0 - progress.Value;
            if (before != null && remaining > 0)
            {
                var matrix = new System.Drawing.Imaging.ColorMatrix { Matrix33 = (float)remaining };
                using (var attributes = new System.Drawing.Imaging.ImageAttributes())
                {
                    attributes.SetColorMatrix(matrix);
                    g.DrawImage(before, new Rectangle(0, 0, Width, Height),
                        0, 0, before.Width, before.Height, GraphicsUnit.Pixel, attributes);
                }
            }
            base.OnPaint(e);
        }

        protected override void Dispose(bool disposing)
        {
            if (disposing)
            {
                if (host != null) host.Resize -= HostResized;
                if (before != null) before.Dispose();
                if (after != null) after.Dispose();
                before = null;
                after = null;
            }
            base.Dispose(disposing);
        }
    }

}
