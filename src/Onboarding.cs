using System;
using System.Collections.Generic;
using System.Diagnostics;
using System.Drawing;
using System.IO;
using System.Linq;
using System.Runtime.InteropServices;
using System.Windows.Forms;

namespace Fluxform
{
    internal sealed partial class Portal
    {
        private bool onboardingScheduled;

        private void ScheduleFirstTransformationOnboarding()
        {
            if (testRun || onboardingCompleted || onboardingSkipped || onboardingScheduled) return;
            onboardingScheduled = true;
            var delay = new Timer { Interval = 50 };
            delay.Tick += (s, e) => {
                if (closing) { delay.Stop(); delay.Dispose(); return; }
                delay.Stop(); delay.Dispose();
                if (!onboardingCompleted && !onboardingSkipped) ShowFirstTransformationWizard(false);
            };
            delay.Start();
        }

        private void ShowFirstTransformationWizard(bool replay)
        {
            if (replay)
            {
                onboardingCompleted = false;
                onboardingSkipped = false;
                Remember();
            }
            using (var wizard = new FirstTransformationWizard(this))
                if (wizard.ShowDialog(this) != DialogResult.OK || replay || closing) return;

            var invite = new TourInvitation(ShowFeatureTour);
            invite.Show(this);
        }

        private sealed class TourInvitation : Form
        {
            private readonly Timer timeout = new Timer { Interval = 4000 };
            protected override bool ShowWithoutActivation { get { return true; } }

            internal TourInvitation(Action startTour)
            {
                FormBorderStyle = FormBorderStyle.None;
                StartPosition = FormStartPosition.Manual;
                AutoScaleMode = AutoScaleMode.None;
                ShowInTaskbar = false;
                DoubleBuffered = true;
                BackColor = Ui.Obsidian;
                Text = "FLUXFORM • Guided interface tour";
                ClientSize = new Size(Ui.S(330), Ui.S(144));
                using (var path = Ui.Rounded(ClientRectangle, Ui.S(14))) Region = new Region(path);
                var start = new FluxButton { Text = "Start tour", Kind = FluxButtonKind.Primary,
                    TrailingIcon = FluxIcon.ChevronRight, BackColor = BackColor };
                var dismiss = new FluxButton { Text = "Not now", Kind = FluxButtonKind.Ghost, BackColor = BackColor };
                start.SetBounds(Ui.S(183), Ui.S(91), Ui.S(129), Ui.S(36));
                dismiss.SetBounds(Ui.S(16), Ui.S(91), Ui.S(94), Ui.S(36));
                Controls.AddRange(new Control[] { start, dismiss });
                AcceptButton = start;
                CancelButton = dismiss;
                dismiss.Click += delegate { Close(); };
                start.Click += delegate {
                    timeout.Stop();
                    Close();
                    startTour();
                };
                timeout.Tick += delegate { Close(); };
                Shown += delegate { timeout.Start(); };
                Disposed += delegate { timeout.Dispose(); };
            }

            protected override void OnLoad(EventArgs e)
            {
                base.OnLoad(e);
                Rectangle app = Owner.Bounds;
                Rectangle work = Screen.FromRectangle(app).WorkingArea;
                int gap = Ui.S(12);
                int x = Math.Max(work.Left, Math.Min(app.Right - Width, work.Right - Width));
                int y = Math.Max(work.Top, Math.Min(app.Bottom - Height, work.Bottom - Height));
                foreach (Point point in new[] {
                    new Point(app.Right + gap, y), new Point(app.Left - Width - gap, y),
                    new Point(x, app.Bottom + gap), new Point(x, app.Top - Height - gap) })
                {
                    if (!work.Contains(new Rectangle(point, Size))) continue;
                    Location = point;
                    return;
                }
                // A maximized window can leave space only on another display.
                foreach (Screen screen in Screen.AllScreens)
                {
                    Rectangle area = screen.WorkingArea;
                    var corner = new Rectangle(area.Right - Width - gap, area.Bottom - Height - gap, Width, Height);
                    if (!area.Contains(corner) || corner.IntersectsWith(app)) continue;
                    Location = corner.Location;
                    return;
                }
                Location = new Point(work.Right - Width - gap, work.Bottom - Height - gap);
            }

            protected override void OnPaint(PaintEventArgs e)
            {
                base.OnPaint(e);
                var g = e.Graphics;
                g.SmoothingMode = System.Drawing.Drawing2D.SmoothingMode.AntiAlias;
                using (var path = Ui.Rounded(new Rectangle(0, 0, Width - 1, Height - 1), Ui.S(14)))
                    Ui.StrokePath(g, path, Ui.Blend(Ui.Structure, Ui.Cyan, .45), 1);
                FluxIcons.Draw(g, FluxIcon.Studio, new Rectangle(Ui.S(18), Ui.S(16), Ui.S(19), Ui.S(19)), Ui.Cyan);
                TextRenderer.DrawText(g, "FLUXFORM   /   SETUP COMPLETE", Ui.SmallStrong,
                    new Point(Ui.S(43), Ui.S(17)), Ui.Cyan);
                TextRenderer.DrawText(g, "Take the guided interface tour?", Ui.DialogTitle,
                    new Point(Ui.S(16), Ui.S(42)), Ui.Spectral);
                TextRenderer.DrawText(g, "10 steps  ·  Replay anytime from Help", Ui.Small,
                    new Point(Ui.S(17), Ui.S(67)), Ui.Muted);
            }
        }

        private sealed class FirstTransformationWizard : Form
        {
            private readonly Portal owner;
            private int step;
            private string cameraSignature = "";
            private string stateSignature = "";
            private int cameraDiscoverySerial;
            private readonly Panel content = new Panel();
            private readonly FluxButton back, skip;
            internal readonly FluxButton next;
            private readonly Label stepLabel, statusLine;
            private readonly StepRail rail = new StepRail();
            private readonly Timer watch = new Timer { Interval = 250 };
            private readonly long startedQpc = System.Diagnostics.Stopwatch.GetTimestamp();
            private readonly List<FluxButton> presetButtons = new List<FluxButton>();

            private static readonly string[] StepNames = {
                "Welcome", "Environment", "Models", "Camera", "Appearance", "Virtual camera"
            };

            [StructLayout(LayoutKind.Sequential, CharSet = CharSet.Auto)]
            private sealed class MemoryStatus
            {
                public int Length = Marshal.SizeOf(typeof(MemoryStatus));
                public int MemoryLoad;
                public ulong TotalPhysical;
                public ulong AvailablePhysical;
                public ulong TotalPageFile;
                public ulong AvailablePageFile;
                public ulong TotalVirtual;
                public ulong AvailableVirtual;
                public ulong AvailableExtendedVirtual;
            }

            [DllImport("kernel32.dll", CharSet = CharSet.Auto, SetLastError = true)]
            private static extern bool GlobalMemoryStatusEx(MemoryStatus status);

            private static string PhysicalMemorySummary()
            {
                var status = new MemoryStatus();
                if (!GlobalMemoryStatusEx(status)) return "Unavailable";
                return (status.AvailablePhysical / 1073741824.0).ToString("F1") + " GiB available of " +
                    (status.TotalPhysical / 1073741824.0).ToString("F1") + " GiB";
            }

            public FirstTransformationWizard(Portal owner)
            {
                this.owner = owner;
                FormBorderStyle = FormBorderStyle.None;
                Text = "FLUXFORM  /  FIRST TRANSFORMATION";
                Width = Ui.S(690);
                Height = Ui.S(660);
                StartPosition = FormStartPosition.CenterParent;
                WindowMotion.Enter(this);
                MaximizeBox = false;
                MinimizeBox = false;
                BackColor = Ui.Void;
                ForeColor = Ui.Spectral;
                Font = Ui.Body;
                BrandAssets.Apply(this);
                KeyPreview = true;

                var header = new Panel { Dock = DockStyle.Top, Height = Ui.S(84), BackColor = Ui.Obsidian };
                header.Paint += (s, e) => {
                    using (var brush = new System.Drawing.Drawing2D.LinearGradientBrush(header.ClientRectangle,
                        Ui.Blend(Ui.Obsidian, Ui.Corruption, .07), Ui.Obsidian, 90f))
                        e.Graphics.FillRectangle(brush, header.ClientRectangle);
                    using (var brush = new SolidBrush(Ui.Structure))
                        e.Graphics.FillRectangle(brush, 0, header.Height - 1, header.Width, 1);
                    using (var pen = new Pen(Ui.Gold, 1.3f)) {
                        e.Graphics.DrawLine(pen, 0, header.Height - 1, Ui.S(96), header.Height - 1);
                        e.Graphics.DrawLine(pen, Ui.S(96), header.Height - 1, Ui.S(108), header.Height - 7);
                    }
                    int logoSize = Ui.S(34);
                    BrandAssets.DrawLogo(e.Graphics, new Rectangle(header.Width - Ui.S(60) - logoSize, Ui.S(14), logoSize, logoSize));
                };
                var title = new Label { Text = "YOUR APPEARANCE. YOUR RULES.", Left = Ui.S(22), Top = Ui.S(11),
                    Width = Ui.S(520), Height = Ui.S(26), Font = Ui.Heading, ForeColor = Ui.Spectral, UseMnemonic = false, BackColor = Ui.Obsidian };
                stepLabel = new Label { Text = "", Left = Ui.S(23), Top = Ui.S(39), Width = Ui.S(520), Height = Ui.S(16),
                    Font = Ui.SmallStrong, ForeColor = Ui.GoldDim, UseMnemonic = false, BackColor = Ui.Obsidian };
                rail.SetBounds(Ui.S(22), Ui.S(63), Ui.S(560), Ui.S(9));
                rail.Count = StepNames.Length;
                rail.BackColor = Ui.Obsidian;
                rail.Anchor = AnchorStyles.Left | AnchorStyles.Top;
                header.Controls.Add(title);
                header.Controls.Add(stepLabel);
                header.Controls.Add(rail);
                header.Resize += (s, e) => {
                    rail.Width = Math.Max(Ui.S(120), header.Width - Ui.S(44) - Ui.S(56));
                };
                WizardChrome.Frame(this, header, title, stepLabel);
                Controls.Add(header);

                content.Dock = DockStyle.Fill;
                content.BackColor = Ui.Void;
                Controls.Add(content);

                var footer = new Panel { Dock = DockStyle.Bottom, Height = Ui.S(66), BackColor = Ui.Obsidian };
                footer.Paint += (s, e) => {
                    using (var brush = new SolidBrush(Ui.Structure))
                        e.Graphics.FillRectangle(brush, 0, 0, footer.Width, 1);
                };
                statusLine = new Label { Text = "", Left = Ui.S(18), Top = Ui.S(9), Width = Ui.S(470), Height = Ui.S(18),
                    Font = Ui.Small, ForeColor = Ui.Muted, AutoEllipsis = true, UseMnemonic = false, BackColor = Ui.Obsidian };
                skip = new FluxButton { Text = "Skip setup", Kind = FluxButtonKind.Ghost,
                    Left = Ui.S(18), Top = Ui.S(28), Width = Ui.S(106), Height = Ui.S(30), BackColor = Ui.Obsidian };
                back = new FluxButton { Text = "Back", Kind = FluxButtonKind.Secondary,
                    Width = Ui.S(82), Height = Ui.S(30), BackColor = Ui.Obsidian };
                next = new FluxButton { Text = "Begin", Kind = FluxButtonKind.Primary,
                    Width = Ui.S(132), Height = Ui.S(30), BackColor = Ui.Obsidian };
                Action layoutFooter = () => {
                    next.Left = footer.Width - Ui.S(18) - next.Width;
                    back.Left = next.Left - Ui.S(10) - back.Width;
                    next.Top = back.Top = Ui.S(28);
                };
                layoutFooter();
                footer.Resize += (s, e) => layoutFooter();
                skip.Click += (s, e) => SkipSetup();
                back.Click += (s, e) => { if (step > 0) GoToStep(step - 1); };
                next.Click += (s, e) => Advance();
                footer.Controls.Add(statusLine);
                footer.Controls.Add(skip);
                footer.Controls.Add(back);
                footer.Controls.Add(next);
                Controls.Add(footer);
                Controls.SetChildIndex(content, 0);
                Controls.SetChildIndex(footer, 1);
                Controls.SetChildIndex(header, 2);

                watch.Tick += (s, e) => UpdateState();
                watch.Start();
                FormClosed += (s, e) => { watch.Stop(); watch.Dispose(); };
                KeyDown += (s, e) => {
                    if (e.KeyCode == Keys.Escape) { SkipSetup(); return; }
                    if (e.KeyCode == Keys.Enter && next.Enabled && !EnterIsClaimed()) { Advance(); e.SuppressKeyPress = true; }
                };
                Shown += (s, e) => { next.Focus(); };
                BuildStep();
            }

            // Enter advances the wizard only while focus is nowhere that
            // consumes the key itself — buttons click, text boxes accept,
            // dropdowns open and the portrait cards toggle their selection.
            private bool EnterIsClaimed()
            {
                Control active = ActiveControl;
                while (active is ContainerControl && ((ContainerControl)active).ActiveControl != null)
                    active = ((ContainerControl)active).ActiveControl;
                return active is Button || active is TextBox || active is FluxDropdown || active is Panel;
            }

            private void GoToStep(int target)
            {
                step = Math.Max(0, Math.Min(StepNames.Length - 1, target));
                BuildStep();
                if (!next.IsDisposed) next.Focus();
            }

            private void SkipSetup()
            {
                owner.onboardingSkipped = true;
                owner.Remember();
                DialogResult = DialogResult.Cancel;
                Close();
            }

            private void Complete()
            {
                owner.onboardingCompleted = true;
                owner.onboardingSkipped = false;
                owner.Remember();
                double seconds = (System.Diagnostics.Stopwatch.GetTimestamp() - startedQpc) /
                    (double)System.Diagnostics.Stopwatch.Frequency;
                owner.SetStatus("First Transformation completed in " + seconds.ToString("F0") + " seconds.", false);
                DialogResult = DialogResult.OK;
                Close();
            }

            // Leaving the wizard to fix something in the main window (the
            // dependency center, the output workspace) neither completes nor
            // skips setup: the guided path simply resumes on the next launch.
            private void CloseToWorkspace(string workspace)
            {
                DialogResult = DialogResult.Cancel;
                Close();
                owner.Navigate(workspace);
            }

            private void ClearContent()
            {
                while (content.Controls.Count != 0) content.Controls[0].Dispose();
                presetButtons.Clear();
            }

            private int PadX() { return Ui.S(24); }
            private int Cw() { return Math.Max(Ui.S(200), content.Width - Ui.S(48)); }

            // Positions and sizes arriving here are 96-DPI layout constants;
            // the helpers scale them once so every step stays proportional
            // under UI scale instead of clipping scaled fonts in fixed boxes.
            private Label AddText(string text, int top, int height, Font font, Color color, int left = 0, int width = 0)
            {
                var label = new Label { Text = text, Left = PadX() + Ui.S(left), Top = Ui.S(top),
                    Width = width <= 0 ? Cw() - Ui.S(left) : Ui.S(width),
                    Height = Ui.S(height), Font = font, ForeColor = color, UseMnemonic = false, BackColor = Ui.Void };
                content.Controls.Add(label);
                return label;
            }

            private FluxButton AddAction(string text, int left, int top, int width, FluxButtonKind kind, Action action)
            {
                var button = new FluxButton { Text = text, Left = PadX() + Ui.S(left), Top = Ui.S(top), Width = Ui.S(width), Height = Ui.S(34),
                    Kind = kind, Font = Ui.ButtonSmall, BackColor = Ui.Void };
                button.Click += (s, e) => action();
                content.Controls.Add(button);
                return button;
            }

            private WizardRow AddRow(int top, int height, string title, string detail, FluxIcon icon, Color accent)
            {
                var row = new WizardRow { Left = PadX(), Top = Ui.S(top), Width = Cw(), Height = Ui.S(height),
                    Title = title, Detail = detail, Icon = icon, Accent = accent };
                row.AccessibleName = title + (string.IsNullOrEmpty(detail) ? "" : ": " + detail);
                content.Controls.Add(row);
                return row;
            }

            private WizardNote AddNote(string text, int top, int height, FluxIcon icon, Color accent)
            {
                var note = new WizardNote { Left = PadX(), Top = Ui.S(top), Width = Cw(), Height = Ui.S(height),
                    Caption = text, Icon = icon, Accent = accent };
                content.Controls.Add(note);
                return note;
            }

            private void BuildStep()
            {
                WizardStepTransition.Change(content, rail.Current, step, RebuildStep);
            }

            private void RebuildStep()
            {
                ClearContent();
                stepLabel.Text = "STEP " + (step + 1) + " OF " + StepNames.Length + "  •  " + StepNames[step].ToUpperInvariant();
                rail.Current = step;
                back.Enabled = step > 0;
                skip.Visible = step < StepNames.Length - 1;
                next.Enabled = true;
                next.Text = step == 0 ? "Begin" : step == StepNames.Length - 1 ? "Finish" : "Continue";
                statusLine.ForeColor = Ui.Muted;
                statusLine.Text = "";

                if (step == 0) BuildWelcome();
                else if (step == 1) BuildEnvironment();
                else if (step == 2) BuildModels();
                else if (step == 3) BuildCamera();
                else if (step == 4) BuildAppearance();
                else BuildVirtualCamera();
                UpdateState();
            }

            // ---------------------------------------------------------- pages

            private void BuildWelcome()
            {
                int artW = Ui.S(164);
                int artLeft = PadX() + Cw() - artW;
                var art = new Panel { Left = artLeft, Top = Ui.S(16), Width = artW, Height = Ui.S(164), BackColor = Ui.Void };
                art.Paint += (s, e) => {
                    using (var path = Ui.Rounded(new Rectangle(0, 0, art.Width - 1, art.Height - 1), Ui.S(12)))
                    {
                        var state = e.Graphics.Save();
                        e.Graphics.SetClip(path);
                        BrandAssets.DrawArtwork(e.Graphics, art.ClientRectangle);
                        e.Graphics.Restore(state);
                        Ui.StrokePath(e.Graphics, path, Ui.Blend(Ui.Structure, Ui.Gold, .3), 1.2f);
                    }
                };
                content.Controls.Add(art);

                int leftWidth = Cw() - Ui.S(164) - Ui.S(18);
                // Copy heights are measured, never guessed: the welcome page is
                // the first thing a new operator sees and clipped text here is
                // the cheapest possible broken promise.
                string headingText = "Create and explore your digital identity\nin real time.";
                int headingH = MeasureCopyHeight(headingText, Ui.Heading, leftWidth) + Ui.S(4);
                AddTextPixelsTop(headingText, Ui.S(18), headingH, Ui.Heading, Ui.Spectral, leftWidth);
                string bodyText = "Set up your first live transformation. No cloud account needed.\r\n\r\nCamera frames, previews and settings stay on this device unless you export them.";
                int bodyY = Ui.S(18) + headingH + Ui.S(10);
                int bodyH = MeasureCopyHeight(bodyText, Ui.Body, leftWidth) + Ui.S(4);
                AddTextPixelsTop(bodyText, bodyY, bodyH, Ui.Body, Ui.Muted, leftWidth);
                int captionY = bodyY + bodyH + Ui.S(16);
                AddTextTop("WHAT WE WILL DO", captionY, Ui.S(18), Ui.SmallStrong, Ui.GoldDim);
                string[] titles = {
                    "Check the environment",
                    "Install or verify the models",
                    "Choose a camera",
                    "Choose an appearance",
                    "Connect Discord or OBS"
                };
                string[] details = {
                    "Validate the portable runtime, GPU and capture endpoints",
                    "Hash-verified SimSwap, ArcFace and restoration checkpoints",
                    "Pick the capture device and a starting mode",
                    "A source you own or have clear consent to use",
                    "Window capture or the FLUXFORM Camera driver"
                };
                int rowY = captionY + Ui.S(24);
                for (int i = 0; i < titles.Length; i++)
                {
                    var row = new WizardRow { Left = PadX(), Top = rowY, Width = Cw(), Height = Ui.S(34),
                        Number = i + 1, Accent = Ui.Gold, Title = titles[i], Detail = details[i] };
                    content.Controls.Add(row);
                    rowY += Ui.S(34) + Ui.S(6);
                }
                var pill = new WizardPill { Left = PadX(), Top = rowY + Ui.S(4), Width = Cw(), Height = Ui.S(26),
                    Caption = "Skip anytime. All controls are available in Studio.",
                    Icon = FluxIcon.Info, Accent = Ui.Cyan };
                content.Controls.Add(pill);
            }

            private static int MeasureCopyHeight(string text, Font font, int width)
            {
                return TextRenderer.MeasureText(text, font, new Size(Math.Max(40, width), 4000),
                    TextFormatFlags.WordBreak | TextFormatFlags.NoPrefix).Height;
            }

            // Measured-copy variants of the fixed-96-DPI helpers: positions
            // arrive as final scaled pixels because they depend on content
            // that was itself measured at runtime.
            private Label AddTextPixelsTop(string text, int topScaled, int heightScaled, Font font, Color color, int pixelWidth)
            {
                var label = new Label { Text = text, Left = PadX(), Top = topScaled,
                    Width = Math.Max(Ui.S(60), pixelWidth), Height = heightScaled, Font = font,
                    ForeColor = color, UseMnemonic = false, BackColor = Ui.Void };
                content.Controls.Add(label);
                return label;
            }

            private Label AddTextTop(string text, int topScaled, int heightScaled, Font font, Color color)
            {
                var label = new Label { Text = text, Left = PadX(), Top = topScaled,
                    Width = Cw(), Height = heightScaled, Font = font, ForeColor = color,
                    UseMnemonic = false, BackColor = Ui.Void };
                content.Controls.Add(label);
                return label;
            }

            // Variant taking an already-computed pixel width - used where a
            // column shares the row with fixed-size artwork.
            private void BuildEnvironment()
            {
                AddText("Environment discovery", 14, 28, Ui.Heading, Ui.Spectral);
                AddText("FLUXFORM verifies the private runtime, camera endpoints, NVIDIA inventory and model dependencies before asking you to start. Detection is not the same as verified compatibility; validation messages below are authoritative.", 44, 52, Ui.Body, Ui.Muted);

                bool runtimeOk = owner.validationHealthy;
                int camCount = owner.cameras.Count;
                int virtualCount = owner.cameras.Count(c => c.Class == "virtual");
                int rowY = 104;
                AddRow(rowY, 38, "Portable runtime", runtimeOk ? "Validated" : "Not fully validated yet",
                    runtimeOk ? FluxIcon.Check : FluxIcon.Warning, runtimeOk ? Ui.Success : Ui.Warning);
                rowY += 44;
                AddRow(rowY, 38, "Cameras", owner.querying ? "Discovery running…" :
                        camCount == 0 ? "None discovered yet" : camCount + " endpoint(s) discovered",
                    FluxIcon.Camera, owner.querying ? Ui.Gold : camCount == 0 ? Ui.Warning : Ui.Cyan);
                rowY += 44;
                AddRow(rowY, 38, "Virtual camera endpoints", virtualCount + " detected",
                    FluxIcon.Output, Ui.Muted);
                rowY += 44;
                bool gpuKnown = !string.IsNullOrEmpty(owner.gpu) && owner.gpu.IndexOf("Run camera discovery", StringComparison.OrdinalIgnoreCase) < 0;
                AddRow(rowY, 38, "GPU", string.IsNullOrEmpty(owner.gpu) ? "Not inventoried" : owner.gpu,
                    FluxIcon.Performance, gpuKnown ? Ui.Cyan : Ui.Muted);
                rowY += 44;
                AddRow(rowY, 38, "Memory", PhysicalMemorySummary(), FluxIcon.Info, Ui.Muted);

                var run = AddAction(owner.querying ? "Discovery running…" :
                    owner.initialDiscoveryAttempted && !owner.initialDiscoverySucceeded ? "Run discovery" : "Run discovery again",
                    0, 330, 168, FluxButtonKind.Accent, () => { if (!owner.querying && owner.engine == null) owner.Query(false); });
                run.Enabled = !owner.querying && owner.engine == null;
                AddAction("Runtime diagnostics", 178, 330, 164, FluxButtonKind.Secondary,
                    () => owner.Details("Portable runtime diagnostics", owner.lastPortableReport));
                AddNote("If validation fails, use Settings → About → Validate portable runtime or Repair portable runtime — or re-extract the complete portable package. The wizard never claims transformation success before a real transformed frame exists.",
                    376, 64, FluxIcon.Warning, Ui.Warning);
                stateSignature = EnvironmentSignature();
            }

            private string EnvironmentSignature()
            {
                return owner.querying + "|" + owner.validationHealthy + "|" + owner.cameras.Count + "|" +
                    owner.cameras.Count(c => c.Class == "virtual") + "|" + (owner.gpu ?? "");
            }

            private void BuildModels()
            {
                AddText("Visual model setup", 14, 28, Ui.Heading, Ui.Spectral);
                AddText("FLUXFORM needs verified SimSwap and ArcFace checkpoints before transformation. First-run setup downloads the official artifacts, verifies their pinned SHA-256 bytes and installs them locally.", 44, 48, Ui.Body, Ui.Muted);

                bool coreReady = Dependencies.CoreVisualReady(owner.root);
                bool restorationImplementation = Dependencies.RestorationImplementationPresent(owner.root);
                bool restorationReady = Dependencies.RestorationReady(owner.root);
                bool ready = owner.VisualDependenciesReady();
                string status = !coreReady ? "Core visual checkpoints missing" :
                    !restorationImplementation ? "Core checkpoints installed · neural restoration unavailable" :
                    restorationReady ? "Visual and restoration dependencies installed" :
                    "Core checkpoints installed · restoration artifacts missing";
                AddRow(100, 40, "Overall status", status, ready ? FluxIcon.Check : FluxIcon.Warning,
                    ready ? Ui.Success : Ui.Warning);

                int rowY = 150;
                foreach (var entry in Dependencies.Entries.Where(d => d.Engine == "visual" && d.Required))
                {
                    var state = Dependencies.QuickState(owner.root, entry);
                    string detail;
                    FluxIcon icon;
                    Color accent;
                    if (state == DependencyState.Installed || state == DependencyState.Verified)
                    { detail = "Installed"; icon = FluxIcon.Check; accent = Ui.Success; }
                    else if (state == DependencyState.SizeMismatch)
                    { detail = "Size mismatch — re-import"; icon = FluxIcon.Error; accent = Ui.Error; }
                    else if (state == DependencyState.HashMismatch)
                    { detail = "Hash mismatch — re-import"; icon = FluxIcon.Error; accent = Ui.Error; }
                    else
                    { detail = "Missing"; icon = FluxIcon.Warning; accent = Ui.Warning; }
                    if (entry.Id == "gpen-restoration" && !restorationImplementation)
                    { detail = "Implementation not installed — acquired by first-run setup"; icon = FluxIcon.Warning; accent = Ui.Warning; }
                    AddRow(rowY, 32, entry.Name.Split('(')[0].Trim(), detail, icon, accent);
                    rowY += 37;
                }

                bool running = owner.firstRunSetupRunning;
                var setup = AddAction(running ? "Model setup running…" : ready ? "Re-verify / reinstall models" : "Set up models",
                    0, 300, 176, ready ? FluxButtonKind.Secondary : FluxButtonKind.Primary, owner.LaunchFirstRunSetup);
                setup.Enabled = !running;
                AddAction("Dependency center", 186, 300, 168, FluxButtonKind.Secondary, () => CloseToWorkspace("Advanced"));

                string guidance = !restorationImplementation
                    ? "First-run setup acquires the upstream GPEN restoration provider on your behalf, hash-verified against pinned upstream bytes; FLUXFORM never redistributes it. If setup is skipped or incomplete, FLUXFORM can continue in a clearly labelled degraded SimSwap-only mode without neural restoration. These are non-commercial research artifacts — use them within their upstream license terms."
                    : !restorationReady
                    ? "The restoration provider is present but required GPEN artifacts are missing. Re-run first-run setup or import them from the dependency center before transformation; the provider remains fail-closed when incomplete."
                    : "The full restoration provider is present. Normal visual transformation is available once a camera and a face source are selected. Checkpoints are non-commercial research artifacts — use them within their upstream license terms.";
                AddNote(guidance, 346, 92, ready ? FluxIcon.Check : FluxIcon.Info, ready ? Ui.Success : Ui.Warning);
                stateSignature = ModelsSignature();
            }

            private string ModelsSignature()
            {
                return owner.firstRunSetupRunning + "|" + Dependencies.CoreVisualReady(owner.root) + "|" +
                    Dependencies.RestorationReady(owner.root) + "|" + Dependencies.RestorationImplementationPresent(owner.root);
            }

            private void BuildCamera()
            {
                AddText("Camera setup", 14, 28, Ui.Heading, Ui.Spectral);
                AddText("Choose a physical camera. Its actual capture mode may differ from your request.", 44, 48, Ui.Body, Ui.Muted);

                var box = new FluxDropdown { Left = PadX(), Top = Ui.S(104), Width = Cw(), AccessibleName = "First transformation camera" };
                foreach (var item in owner.cameras) box.Items.Add(item);
                box.SelectedItem = owner.camera;
                owner.ConfigureCameraPicker(box);
                box.SelectionChangeCommitted += (s, e) => {
                    owner.camera = box.SelectedItem as Portal.CameraChoice;
                    owner.lastCameraId = owner.camera == null ? null : owner.camera.Id;
                    owner.lastCameraBackend = owner.camera == null ? null : owner.camera.Backend;
                    owner.Remember();
                    UpdateState();
                };
                content.Controls.Add(box);
                cameraSignature = string.Join("|", owner.cameras.Select(c => c.Id + "@" + c.Backend + "@" + c.Name).ToArray());
                cameraDiscoverySerial = owner.cameraDiscoverySerial;

                AddText("CAPTURE REQUEST", 146, 16, Ui.SmallStrong, Ui.GoldDim);
                int gap = 8;
                int buttonW = (Cw() - Ui.S(gap * 3)) / 4;
                var presets = new[] {
                    new KeyValuePair<string, Action>("Balanced 720p30", () => SetPreset("Balanced", 1280, 720, 30)),
                    new KeyValuePair<string, Action>("Performance 720p60", () => SetPreset("Performance", 1280, 720, 60)),
                    new KeyValuePair<string, Action>("Quality 1080p30", () => SetPreset("Quality", 1920, 1080, 30)),
                    new KeyValuePair<string, Action>("Custom", () => SelectCustomPreset())
                };
                for (int i = 0; i < presets.Length; i++)
                {
                    var local = presets[i];
                    bool active = local.Key == "Custom" ? owner.preset == "Custom" :
                        owner.preset == local.Key.Split(' ')[0];
                    var button = new FluxButton { Text = local.Key, Left = PadX() + i * (buttonW + Ui.S(gap)), Top = Ui.S(166),
                        Width = buttonW, Height = Ui.S(34), Kind = active ? FluxButtonKind.Primary : FluxButtonKind.Secondary,
                        Font = Ui.ButtonSmall, BackColor = Ui.Void };
                    button.Click += (s, e) => { local.Value(); SyncPresetButtons(); };
                    presetButtons.Add(button);
                    content.Controls.Add(button);
                }

                var customPanel = new Panel { Left = PadX(), Top = Ui.S(210), Width = Cw(), Height = Ui.S(44), BackColor = Ui.Void,
                    Visible = owner.preset == "Custom" };
                // Copy the marshal-by-reference owner's capture fields into
                // locals once: the boxes only need the values at construction.
                int captureWidth = owner.width, captureHeight = owner.height, captureFps = owner.fps;
                var widthBox = new FluxTextBox { Left = Ui.S(2), Top = Ui.S(8), Width = Ui.S(74), Height = Ui.S(24), Text = captureWidth.ToString(),
                    BackColor = Ui.Carbon, ForeColor = Ui.Spectral, BorderStyle = BorderStyle.None,
                    CueBanner = "Width", AccessibleName = "Custom capture width" };
                var heightBox = new FluxTextBox { Left = Ui.S(84), Top = Ui.S(8), Width = Ui.S(74), Height = Ui.S(24), Text = captureHeight.ToString(),
                    BackColor = Ui.Carbon, ForeColor = Ui.Spectral, BorderStyle = BorderStyle.None,
                    CueBanner = "Height", AccessibleName = "Custom capture height" };
                var fpsBox = new FluxTextBox { Left = Ui.S(166), Top = Ui.S(8), Width = Ui.S(58), Height = Ui.S(24), Text = captureFps.ToString(),
                    BackColor = Ui.Carbon, ForeColor = Ui.Spectral, BorderStyle = BorderStyle.None,
                    CueBanner = "FPS", AccessibleName = "Custom capture frame rate" };
                var applyCustom = new FluxButton { Text = "Apply custom", Left = Ui.S(234), Top = Ui.S(5), Width = Ui.S(116), Height = Ui.S(32),
                    Kind = FluxButtonKind.Accent, Font = Ui.ButtonSmall, BackColor = Ui.Void, AccessibleName = "Apply custom capture mode" };
                var customHint = new Label { Text = "320-1920 × 240-1080, 1-60 FPS", Left = Ui.S(360), Top = Ui.S(11), Width = Ui.S(190), Height = Ui.S(20),
                    Font = Ui.Small, ForeColor = Ui.Muted, BackColor = Ui.Void, UseMnemonic = false };
                applyCustom.Click += (s, e) => ApplyCustomCapture(widthBox.Text, heightBox.Text, fpsBox.Text);
                foreach (var input in new[] { widthBox, heightBox, fpsBox })
                {
                    int x = input.Left;
                    customPanel.Controls.Add(new FluxInputWell(input) { Left = x, Top = Ui.S(3), Width = input.Width });
                }
                customPanel.Controls.Add(applyCustom); customPanel.Controls.Add(customHint);
                content.Controls.Add(customPanel);
                customPanel.Tag = "custom";
                cameraCustomPanel = customPanel;

                var rediscover = AddAction(owner.querying ? "Discovering…" : "Rediscover cameras", 0, 266, 158,
                    FluxButtonKind.Secondary, () => { if (!owner.querying && owner.engine == null) owner.Query(false); });
                rediscover.Enabled = !owner.querying && owner.engine == null;
                AddText(owner.cameras.Count == 0 ?
                    "No endpoints yet. Connect or unlock the camera, then rediscover." :
                    "The requested mode is negotiated with the driver; the studio shows what was actually granted.",
                    272, 34, Ui.Small, Ui.Muted, 168);
                AddNote("Windows camera permission or device conflicts can produce access errors. Close other camera applications and verify Windows privacy settings if discovery or capture fails.",
                    318, 58, FluxIcon.Warning, Ui.Warning);
            }

            private Panel cameraCustomPanel;

            private void SyncPresetButtons()
            {
                for (int i = 0; i < presetButtons.Count; i++)
                {
                    string key = presetButtons[i].Text;
                    bool active = key == "Custom" ? owner.preset == "Custom" : owner.preset == key.Split(' ')[0];
                    presetButtons[i].Kind = active ? FluxButtonKind.Primary : FluxButtonKind.Secondary;
                    presetButtons[i].Invalidate();
                }
                if (cameraCustomPanel != null && !cameraCustomPanel.IsDisposed)
                    cameraCustomPanel.Visible = owner.preset == "Custom";
            }

            private void SelectCustomPreset()
            {
                owner.preset = "Custom";
                owner.Remember();
                statusLine.ForeColor = Ui.Muted;
                statusLine.Text = "Custom capture selected. Apply width, height and frame rate.";
            }

            private void SetPreset(string name, int w, int h, int rate)
            {
                owner.preset = name;
                owner.width = w;
                owner.height = h;
                owner.fps = rate;
                owner.Remember();
                statusLine.ForeColor = Ui.Muted;
                statusLine.Text = name + " capture request selected.";
            }

            private void ApplyCustomCapture(string widthText, string heightText, string fpsText)
            {
                int w, h, rate;
                if (!int.TryParse(widthText, out w) || !int.TryParse(heightText, out h) || !int.TryParse(fpsText, out rate) ||
                    w < 320 || w > 1920 || h < 240 || h > 1080 || rate < 1 || rate > 60)
                {
                    statusLine.ForeColor = Ui.Warning;
                    statusLine.Text = "Custom mode requires width 320-1920, height 240-1080 and 1-60 FPS.";
                    return;
                }
                owner.preset = "Custom";
                owner.width = w; owner.height = h; owner.fps = rate;
                owner.Remember();
                statusLine.ForeColor = Ui.Cyan;
                statusLine.Text = "Custom capture request selected: " + w + "×" + h + " at " + rate + " FPS.";
            }

            private void BuildAppearance()
            {
                AddText("Choose your first appearance", 14, 28, Ui.Heading, Ui.Spectral);
                AddText("The included starter collection contains " + GenesisCatalog.Definitions.Length +
                    " synthetic portraits ready to use. Use only imagery you own or have clear consent to transform.", 44, 44, Ui.Body, Ui.Muted);

                bool hasAvatar = !string.IsNullOrEmpty(owner.avatar);
                bool avatarExists = hasAvatar && File.Exists(owner.avatar);
                AddText("Current source: " + (!hasAvatar ? "none selected" : PrettySourceName(owner.avatar)),
                    94, 18, Ui.SmallStrong, !hasAvatar ? Ui.Warning : avatarExists ? Ui.Cyan : Ui.Warning);

                int count = GenesisCatalog.Definitions.Length;
                int cardGap = Ui.S(10);
                int cardW = (Cw() - cardGap * (count - 1)) / count;
                int cardH = Ui.S(158);
                int top = Ui.S(122);
                foreach (var definition in GenesisCatalog.Definitions)
                {
                    var local = definition;
                    int index = Array.IndexOf(GenesisCatalog.Definitions, definition);
                    string path = IdentityStore.ResolveReference(owner.root, local.AssetReference);
                    bool exists = File.Exists(path);
                    var card = new Panel { Left = PadX() + index * (cardW + cardGap), Top = top, Width = cardW, Height = cardH,
                        BackColor = Ui.Void, Cursor = exists ? Cursors.Hand : Cursors.Default, TabStop = exists,
                        AccessibleRole = AccessibleRole.PushButton,
                        AccessibleName = exists ? "Use " + local.DisplayName + " as the first appearance" : local.DisplayName + " is missing" };
                    Action select = () => {
                        if (!exists) return;
                        owner.avatar = path;
                        owner.Remember();
                        card.Focus();
                        UpdateState();
                        foreach (Control control in content.Controls) control.Invalidate();
                        var currentLabel = content.Controls.OfType<Label>().FirstOrDefault(l => l.Text.StartsWith("Current source:", StringComparison.Ordinal));
                        if (currentLabel != null)
                        {
                            currentLabel.Text = "Current source: " + PrettySourceName(owner.avatar);
                            currentLabel.ForeColor = Ui.Cyan;
                        }
                    };
                    card.Click += (s2, e2) => select();
                    card.KeyDown += (s2, e2) => {
                        if (e2.KeyCode == Keys.Enter || e2.KeyCode == Keys.Space) { select(); e2.SuppressKeyPress = true; }
                    };
                    card.Paint += (s2, e2) => {
                        var g = e2.Graphics;
                        g.SmoothingMode = System.Drawing.Drawing2D.SmoothingMode.AntiAlias;
                        bool selected = exists && !string.IsNullOrEmpty(owner.avatar) &&
                            string.Equals(owner.avatar, path, StringComparison.OrdinalIgnoreCase);
                        var bounds = new Rectangle(0, 0, card.Width - 1, card.Height - 1);
                        using (var shape = Ui.Rounded(bounds, Ui.S(9)))
                        {
                            Ui.FillPath(g, shape, selected ? Ui.Blend(Ui.CarbonRaised, Ui.Gold, .12) : Ui.Carbon);
                            int thumbW = card.Width - Ui.S(24);
                            int thumbH = card.Height - Ui.S(50);
                            var image = exists ? owner.PortraitThumb(path, new Size(thumbW, thumbH)) : null;
                            if (image != null)
                            {
                                int ix = (card.Width - image.Width) / 2;
                                g.DrawImage(image, new Rectangle(ix, Ui.S(10), image.Width, image.Height));
                            }
                            else
                            {
                                FluxIcons.Draw(g, exists ? FluxIcon.Person : FluxIcon.Warning,
                                    new Rectangle((card.Width - Ui.S(30)) / 2, Ui.S(30), Ui.S(30), Ui.S(30)),
                                    exists ? Ui.Muted : Ui.Warning, Ui.S(1.6f));
                            }
                            Ui.StrokePath(g, shape, selected ? Ui.Gold : card.Focused ? Ui.CyanDim : Ui.StructureSoft, selected ? 1.8f : 1f);
                        }
                        if (selected)
                        {
                            int badge = Ui.S(20);
                            var badgeRect = new Rectangle(card.Width - badge - Ui.S(7), Ui.S(7), badge, badge);
                            using (var badgeShape = Ui.Rounded(badgeRect, badge / 2))
                            {
                                Ui.FillPath(g, badgeShape, Ui.Gold);
                            }
                            FluxIcons.Draw(g, FluxIcon.Check, new Rectangle(badgeRect.X + Ui.S(3), badgeRect.Y + Ui.S(3),
                                badgeRect.Width - Ui.S(6), badgeRect.Height - Ui.S(6)), Ui.Ink, Math.Max(1.4f, Ui.S(1.5f)));
                        }
                        TextRenderer.DrawText(g, exists ? local.DisplayName : local.DisplayName + " — missing", Ui.SmallStrong,
                            new Rectangle(0, card.Height - Ui.S(30), card.Width, Ui.S(20)), !exists ? Ui.Warning : selected ? Ui.Gold : Ui.Spectral,
                            TextFormatFlags.HorizontalCenter | TextFormatFlags.NoPrefix);
                    };
                    card.Enabled = exists;
                    content.Controls.Add(card);
                }

                AddAction("Import consented image", 0, 292, 190, FluxButtonKind.Secondary, () => {
                    owner.ChooseConsentedAvatar();
                    UpdateState();
                    foreach (Control control in content.Controls) control.Invalidate();
                    var currentLabel = content.Controls.OfType<Label>().FirstOrDefault(l => l.Text.StartsWith("Current source:", StringComparison.Ordinal));
                    if (currentLabel != null && !string.IsNullOrEmpty(owner.avatar))
                    {
                        currentLabel.Text = "Current source: " + PrettySourceName(owner.avatar);
                        currentLabel.ForeColor = Ui.Cyan;
                    }
                });
                AddNote("Responsible use: disclose transformed video when sharing, and never use FLUXFORM to impersonate or deceive. Import only imagery you own or have documented consent to transform.",
                    338, 62, FluxIcon.Shield, Ui.Gold);
            }

            private static string PrettySourceName(string path)
            {
                string file = Path.GetFileNameWithoutExtension(path) ?? "";
                var genesis = GenesisCatalog.Definitions.FirstOrDefault(d =>
                    string.Equals(Path.GetFileNameWithoutExtension(d.FileName), file, StringComparison.OrdinalIgnoreCase));
                return genesis != null ? genesis.DisplayName + "  ·  Starter collection" : file;
            }

            private void BuildVirtualCamera()
            {
                AddText("Connect Discord or OBS", 14, 28, Ui.Heading, Ui.Spectral);
                AddText("FLUXFORM exposes a dedicated clean-output window containing verified transformed frames or black. The application does not claim invisible automatic integration; receivers connect deliberately.", 44, 50, Ui.Body, Ui.Muted);

                bool driver = VirtualCameraProbe.DriverInstalled;
                bool enabled = owner.virtualCameraEnabled;
                string driverState = !driver ? "Driver not installed — install it once (elevated) in Settings → Clean output" :
                    enabled ? "Driver installed · FLUXFORM Camera device enabled" :
                    "Driver installed · device disabled — enable it in Settings → Clean output";
                AddRow(102, 38, "FLUXFORM Camera driver", driverState,
                    driver ? enabled ? FluxIcon.Check : FluxIcon.Info : FluxIcon.Warning,
                    driver ? enabled ? Ui.Success : Ui.Cyan : Ui.Warning);

                int half = (Cw() - Ui.S(10)) / 2;
                var obs = new WizardTextPanel { Left = PadX(), Top = Ui.S(152), Width = half, Height = Ui.S(152),
                    Heading = "OBS", Accent = Ui.Cyan, Icon = FluxIcon.Output,
                    Body = "1. Open the FLUXFORM Clean Output window.\r\n2. In OBS, add a Window Capture source.\r\n3. Select the FLUXFORM Clean Output window.\r\n4. Crop or resize in OBS if needed, then use the OBS Virtual Camera if desired." };
                content.Controls.Add(obs);
                var discord = new WizardTextPanel { Left = PadX() + half + Ui.S(10), Top = Ui.S(152), Width = half, Height = Ui.S(152),
                    Heading = "DISCORD", Accent = Ui.Gold, Icon = FluxIcon.Voice,
                    Body = "Select FLUXFORM Camera when the driver is installed and enabled; otherwise use OBS's virtual camera. If the receiver shows black, confirm FLUXFORM is transforming and the chosen output route is active." };
                content.Controls.Add(discord);

                AddNote("Output honesty: the default Adaptive Live policy shows the unmodified camera only while no face is detected in frame; the explicit Live Camera opt-in can show it during any tracking loss. Ctrl+B is a deliberate comparison view, Ctrl+M is the privacy cut.",
                    314, 60, FluxIcon.Shield, Ui.Cyan);
                AddAction("Open clean output", 0, 384, 168, FluxButtonKind.Accent, () => owner.OpenOutput());
                AddAction("Output workspace", 178, 384, 162, FluxButtonKind.Secondary, () => CloseToWorkspace("Output"));
            }

            // ---------------------------------------------------------- state

            private void UpdateState()
            {
                if (IsDisposed) return;
                if (step == 1)
                {
                    if (stateSignature != EnvironmentSignature()) { BuildStep(); return; }
                    statusLine.Text = owner.querying ? "Discovery running…" : owner.validationHealthy ? "Runtime validated." : "Validation incomplete — continue only if you understand the warning.";
                }
                else if (step == 2)
                {
                    if (stateSignature != ModelsSignature()) { BuildStep(); return; }
                    statusLine.Text = owner.firstRunSetupRunning ? "Model setup running…" :
                        !Dependencies.CoreVisualReady(owner.root) ? "Core visual checkpoints missing." :
                        owner.VisualDependenciesDegraded() ? "Ready for degraded SimSwap mode — neural restoration unavailable." :
                        owner.VisualDependenciesReady() ? "Visual and restoration dependencies ready." :
                        "Restoration artifacts missing — open the dependency center.";
                }
                else if (step == 3)
                {
                    string signature = string.Join("|", owner.cameras.Select(c => c.Id + "@" + c.Backend + "@" + c.Name).ToArray());
                    if (signature != cameraSignature || cameraDiscoverySerial != owner.cameraDiscoverySerial) { BuildStep(); return; }
                    statusLine.Text = owner.querying ? "Camera discovery running…" : owner.camera == null ? "No camera selected." : "Selected: " + owner.camera.Name;
                }
                else if (step == 4)
                {
                    statusLine.Text = string.IsNullOrEmpty(owner.avatar) ? "Choose a source before camera transformation." : "Source selected: " + Path.GetFileName(owner.avatar);
                }
                else if (step == StepNames.Length - 1)
                {
                    statusLine.Text = "Finish when the receiver workflow is understood.";
                }
            }

            private void Advance()
            {
                if (step == StepNames.Length - 1)
                {
                    Complete();
                    return;
                }
                if (step == 3 && owner.camera == null && owner.cameras.Count != 0)
                {
                    owner.camera = owner.cameras.FirstOrDefault(c => c.Class == "physical") ?? owner.cameras.FirstOrDefault();
                    if (owner.camera != null)
                    {
                        owner.lastCameraId = owner.camera.Id;
                        owner.lastCameraBackend = owner.camera.Backend;
                        owner.Remember();
                    }
                }
                if (step == 4 && string.IsNullOrEmpty(owner.avatar))
                {
                    statusLine.ForeColor = Ui.Warning;
                    statusLine.Text = "Choose a GENESIS portrait or import a consented image first.";
                    return;
                }
                GoToStep(step + 1);
            }
        }

        private sealed class TourStep
        {
            internal readonly string Workspace, Section, Title, ActionLine, Body, TipLabel, Tip;
            internal readonly FluxIcon Icon;
            internal readonly Color Color;

            internal TourStep(string workspace, string section, string title, FluxIcon icon, int rgb,
                string actionLine, string body, string tipLabel, string tip)
            {
                Workspace = workspace;
                Section = section;
                Title = title;
                Icon = icon;
                Color = System.Drawing.Color.FromArgb(255, System.Drawing.Color.FromArgb(rgb));
                ActionLine = actionLine;
                Body = body;
                TipLabel = tipLabel;
                Tip = tip;
            }
        }

        private sealed class InterfaceTour : FluxWindow
        {
            private readonly TourStep[] steps = {
                new TourStep("Studio", "STUDIO", "Your live identity", FluxIcon.Studio, 0x68E4FF,
                    "Choose a *camera* and a *face source* or saved identity.", "Select *Start camera* and watch the status as tracking begins.",
                    "PREVIEW  /  OUTPUT", "Studio shows your preview. Open *Clean Output* for the window you can share."),
                new TourStep("Avatars", "EDIT LOOK", "Choose a face source", FluxIcon.Avatars, 0xBC9BFF,
                    "Pick a *gallery portrait* or import your own photo.", "Use a photo you have permission to use as your replacement face.",
                    "TRY IT", "Explore the controls with a built-in *GENESIS* portrait."),
                new TourStep("Refinement", "EDIT LOOK", "Refine facial features", FluxIcon.Refinement, 0x77E3D2,
                    "Choose a *facial region* and adjust one slider.", "Enter an exact value or select *Undo* to restore your previous look.",
                    "ANATOMY PREVIEW", "With the camera off, *Anatomy* highlights the area each control affects. Open *All parameters* for the full set."),
                new TourStep("Makeup", "EDIT LOOK", "Layer your makeup", FluxIcon.Makeup, 0xFF93CC,
                    "Choose a *built-in look* and adjust its intensity.", "*Makeup* applies makeup as the final layer of your look.",
                    "BEFORE  /  AFTER", "Toggle *Makeup* to compare looks with the same facial adjustments."),
                new TourStep("Identities", "IDENTITIES", "Save and switch looks", FluxIcon.Profiles, 0xFFC583,
                    "Save your look as an *identity*.", "Select a wardrobe card to inspect its portrait and settings.",
                    "SWITCHING LOOKS", "Select *Use identity* to apply the look. You can update it later."),
                new TourStep("Voice", "VOICE", "Set up your voice", FluxIcon.Voice, 0x89BCFF,
                    "Install the optional *Voice* add-on and choose a model.", "Use the *setup wizard* to select devices and check audio levels.",
                    "MONITORING", "Use headphones for monitoring. Turn off *Synthetic test source* before starting a microphone session."),
                new TourStep("Performance", "SETTINGS", "Read performance", FluxIcon.Performance, 0x83E7B4,
                    "Start a session to check *frame rate* and *latency*.", "Find the processing stage that takes the most time per frame.",
                    "TUNING WITH TEMPO", "Try one *TEMPO* suggestion, then compare frame timings."),
                new TourStep("Output", "SETTINGS", "Share clean output", FluxIcon.Output, 0xFFA988,
                    "Open *Clean Output* and select *Window Capture* in OBS.", "Choose an *output policy* for tracking loss and camera stalls.",
                    "PRIVACY", "*Adaptive Live* can show raw video if detection misses a face. Choose *Strict* to black out on tracking loss."),
                new TourStep("Capture", "SETTINGS", "Check your camera", FluxIcon.Camera, 0x70DFFF,
                    "Select a camera and open *View advertised modes*.", "Check the supported resolutions and frame rates before you start.",
                    "CAPTURE DETAILS", "*Requested* shows your choice. *Negotiated* shows the mode your camera opened after capture started."),
                new TourStep("About", "SETTINGS", "Keep FLUXFORM ready", FluxIcon.Settings, 0xC19CFF,
                    "Review your version and verify the *portable runtime*.", "Open *diagnostics* for setup issues or review your update preferences.",
                    "REPLAY THE TOUR", "Open *Help* and choose *Guided interface tour* to revisit these workspaces.")
            };

            private readonly Action<string> navigate;
            private readonly FluxButton back, next;
            private int index;

            internal InterfaceTour(Action<string> navigate)
            {
                this.navigate = navigate;
                Text = "FLUXFORM  /  INTERFACE TOUR";
                Resizable = false;
                AutoScaleMode = AutoScaleMode.None;
                ClientSize = new Size(Ui.S(594), Ui.S(422));
                back = new FluxButton { Text = "Back", Icon = FluxIcon.Back, Kind = FluxButtonKind.Secondary,
                    TextAlignCenteredWithIcon = true, BackColor = Ui.Obsidian, Bounds = Box(342, 362, 100, 38) };
                next = new FluxButton { Text = "Next", TrailingIcon = FluxIcon.ChevronRight, Kind = FluxButtonKind.Primary,
                    BackColor = Ui.Obsidian, Bounds = Box(452, 362, 118, 38) };
                var exit = new FluxButton { Text = "Exit tour", Kind = FluxButtonKind.Ghost,
                    BackColor = Ui.Obsidian, Bounds = Box(24, 362, 92, 38) };
                Controls.AddRange(new Control[] { back, next, exit });
                back.Click += delegate { ShowStep(index - 1); };
                next.Click += delegate { if (index == steps.Length - 1) Close(); else ShowStep(index + 1); };
                exit.Click += delegate { Close(); };
                AcceptButton = next;
                Shown += delegate { ShowStep(0); next.Focus(); };
            }

            private static Rectangle Box(int x, int y, int w, int h)
            {
                return new Rectangle(Ui.S(x), Ui.S(y), Ui.S(w), Ui.S(h));
            }

            private void ShowStep(int position)
            {
                index = position;
                var step = steps[index];
                Accent = Prism.HighContrast ? Ui.Spectral : step.Color;
                Emblem = step.Icon;
                back.Enabled = index > 0;
                bool last = index == steps.Length - 1;
                next.Text = last ? "Finish" : "Next";
                next.TrailingIcon = last ? FluxIcon.Check : FluxIcon.ChevronRight;
                AccessibleDescription = string.Join(" ", step.Section, step.Title, step.ActionLine, step.Body, step.TipLabel, step.Tip).Replace("*", "");
                Invalidate();
                navigate(step.Workspace);
            }

            protected override bool ProcessCmdKey(ref Message msg, Keys keyData)
            {
                if (keyData == Keys.Right) { next.PerformClick(); return true; }
                if (keyData == Keys.Left) { if (back.Enabled) back.PerformClick(); return true; }
                return base.ProcessCmdKey(ref msg, keyData);
            }

            // Asterisks mark controls and terms. Keep each highlighted phrase
            // together and measure with the same GDI flags used for drawing.
            private void DrawCopy(Graphics g, string copy, Rectangle area, Font normal, Font strong, Color ink)
            {
                const TextFormatFlags flags = TextFormatFlags.NoPrefix | TextFormatFlags.NoPadding | TextFormatFlags.SingleLine;
                int x = area.Left, y = area.Top;
                int lineHeight = Math.Max(normal.Height, strong.Height) + Ui.S(3);
                int space = TextRenderer.MeasureText(g, " ", normal, Size.Empty, flags).Width;
                bool gap = false, highlight = false;
                foreach (string part in copy.Split('*'))
                {
                    Font font = highlight ? strong : normal;
                    string[] words = highlight ? new[] { part } : part.Split(' ');
                    foreach (string word in words)
                    {
                        if (word.Length != 0)
                        {
                            int width = TextRenderer.MeasureText(g, word, font, Size.Empty, flags).Width;
                            if (gap && x != area.Left) x += space;
                            if (x + width > area.Right && x > area.Left)
                            {
                                x = area.Left;
                                y += lineHeight;
                            }
                            TextRenderer.DrawText(g, word, font, new Point(x, y), highlight ? Accent : ink, flags);
                            x += width;
                        }
                        gap = !highlight;
                    }
                    gap = part.EndsWith(" ", StringComparison.Ordinal);
                    highlight = !highlight;
                }
            }

            protected override void OnPaint(PaintEventArgs e)
            {
                base.OnPaint(e);
                var g = e.Graphics;
                var step = steps[index];
                var banner = Box(24, 53, 546, 106);
                using (var path = Ui.Rounded(banner, Ui.S(13)))
                {
                    var saved = g.Save();
                    g.SetClip(path);
                    if (!Prism.HighContrast)
                    {
                        BrandAssets.DrawArtwork(g, Box(262, 53, 308, 106));
                        Color ink = Ui.Blend(Ui.Obsidian, Accent, .09);
                        using (var brush = new System.Drawing.Drawing2D.LinearGradientBrush(banner, ink, Color.FromArgb(0, ink), 0f))
                        {
                            brush.Blend = new System.Drawing.Drawing2D.Blend {
                                Positions = new[] { 0f, .46f, .77f, 1f }, Factors = new[] { 0f, 0f, .83f, .94f } };
                            g.FillRectangle(brush, banner);
                        }
                    }
                    g.Restore(saved);
                    Ui.StrokePath(g, path, Ui.Blend(Ui.Structure, Accent, .38), 1);
                }
                const TextFormatFlags plain = TextFormatFlags.NoPrefix | TextFormatFlags.NoPadding;
                TextRenderer.DrawText(g, step.Section, Ui.SmallStrong, Box(46, 75, 290, 21), Accent, plain);
                TextRenderer.DrawText(g, step.Title, Ui.Heading, Box(45, 99, 330, 36), Ui.Spectral, plain);
                TextRenderer.DrawText(g, (index + 1).ToString("00") + " / " + steps.Length, Ui.Mono,
                    Box(24, 173, 74, 20), Accent, plain | TextFormatFlags.VerticalCenter);
                for (int i = 0; i < steps.Length; i++)
                {
                    using (var segment = Ui.Rounded(Box(95 + i * 48, 181, 43, 5), Ui.S(2)))
                        Ui.FillPath(g, segment, i <= index ? Accent : Ui.Blend(Ui.Structure, Ui.Spectral, .1));
                }
                DrawCopy(g, step.ActionLine, Box(27, 204, 540, 26), Ui.Subhead, Ui.Subhead, Ui.Spectral);
                DrawCopy(g, step.Body, Box(27, 232, 540, 24), Ui.Body, Ui.BodyStrong, Ui.Blend(Ui.Muted, Ui.Spectral, .48));
                using (var tip = Ui.Rounded(Box(24, 265, 546, 82), Ui.S(11)))
                {
                    Ui.FillPath(g, tip, Ui.Blend(Ui.Obsidian, Accent, .07));
                    Ui.StrokePath(g, tip, Ui.Blend(Ui.Structure, Accent, .23), 1);
                }
                FluxIcons.Draw(g, step.Workspace == "Output" ? FluxIcon.Shield : FluxIcon.Info, Box(39, 277, 18, 18), Accent);
                TextRenderer.DrawText(g, step.TipLabel, Ui.SmallStrong, Box(66, 277, 475, 20), Accent, plain);
                DrawCopy(g, step.Tip, Box(66, 299, 486, 44), Ui.Body, Ui.BodyStrong, Ui.Spectral);
            }
        }

        private void ShowFeatureTour()
        {
            using (var tour = new InterfaceTour(Navigate)) tour.ShowDialog(this);
        }

        private void DrawHelp()
        {
            SectionBlock("Help and recovery");
            TextBlock("Start with your first transformation, then explore the controls.", Ui.Muted);
            Add("Replay first-run guide", () => ShowFirstTransformationWizard(true)).Kind = FluxButtonKind.Primary;
            Add("Guided interface tour", ShowFeatureTour).Kind = FluxButtonKind.Accent;
            Add("Troubleshooting summary", () => Details("Troubleshooting", RenderTroubleshooting()));
            Add("Open README", () => OpenTextDocument("FLUXFORM README", Path.Combine(root, "README.txt")));
            Add("Third-party notices", () => OpenTextDocument("Third-party notices", Path.Combine(root, "THIRD-PARTY.txt")));
            Add("Session diagnostics", OpenSessionDiagnostics);
            SectionBlock("Support");
            var site = Add("deffy.me", () => Process.Start(new ProcessStartInfo("https://deffy.me") { UseShellExecute = true }));
            site.Kind = FluxButtonKind.Primary;
            site.Icon = FluxIcon.External;
            site.TextAlignCenteredWithIcon = true;
            site.HoverForeColor = Ui.Spectral;
            site.AccessibleName = "Open deffy.me in your browser";
            TextBlock("Version " + Version + ". Use consented input, disclose transformed media, and keep identity exports under your control.", Ui.Muted, 8);
        }

        private void OpenTextDocument(string title, string path)
        {
            try
            {
                if (!File.Exists(path)) throw new FileNotFoundException("The document is missing. Re-extract the complete portable package.", path);
                Details(title, File.ReadAllText(path));
            }
            catch (Exception error)
            {
                if (!(error is IOException || error is UnauthorizedAccessException)) throw;
                SetStatus(error.Message, true);
            }
        }

        private string RenderTroubleshooting()
        {
            var lines = new List<string>();
            lines.Add("FLUXFORM troubleshooting — verified local state");
            lines.Add("");
            lines.Add("Portable runtime: " + (validationHealthy ? "validated" : "not validated"));
            lines.Add("Camera endpoints discovered: " + cameras.Count);
            lines.Add("Selected camera: " + (camera == null ? "none" : camera.Name + " / " + camera.Backend));
            lines.Add("GPU inventory: " + gpu);
            lines.Add("Engine state: " + (engine == null ? "stopped" : session.Text));
            lines.Add("Active identity: " + ActiveIdentityName());
            lines.Add("");
            lines.Add("COMMON RECOVERY");
            lines.Add("• Black output is the privacy-safe fallback. It means a verified fresh transformed frame is unavailable; it is not proof of capture failure by itself.");
            lines.Add("• If the camera cannot open, close other camera applications, check Windows camera privacy permission and rediscover endpoints.");
            lines.Add("• If validation fails, open Settings → About → Validate portable runtime or Repair portable runtime. Re-extract the complete package when files are missing.");
            lines.Add("• If OBS shows black, open FLUXFORM Clean Output, confirm a live transformation exists, then verify the OBS Window Capture source selection.");
            lines.Add("• If an identity is missing assets, restore its source image or import a portable copy with embedded assets.");
            lines.Add("• The output policy decides what receivers see during tracking loss: Adaptive Live (default) stays live only while no face is detected; Persistent holds the last verified frame indefinitely; the explicit Live Camera opt-in can reveal the unmodified camera. Ctrl+M is the privacy cut from anywhere.");
            lines.Add("• Long-running performance evidence is available in Performance and Session diagnostics; TEMPO explains measured bottlenecks and never changes tuning automatically.");
            return string.Join("\r\n", lines);
        }

        private void DrawHelpSurface()
        {
            SurfaceHeading("Help and guided discovery", "Replay setup, take a tour or get help.");
            SurfaceCard("FIRST TRANSFORMATION", onboardingCompleted ? "Completed. Replay is available at any time." : onboardingSkipped ? "Skipped. Replay whenever you want the guided path." : "Not completed yet.", Ui.Gold);
            SurfaceCard("INTERFACE TOUR", "Walk through the main workspaces, from camera setup to clean output.", Ui.Cyan);
            SurfaceCard("DIRECTOR CUES", "Assign saved identities in the Identities card menu. The Studio cue rail is collapsed by default; use Cues in the measured Studio footer to show it. Ctrl+Shift+1 through Ctrl+Shift+8 fire assigned cues even while it is hidden, through the same verified privacy transition as the wardrobe.", Ui.Gold);
            SurfaceCard("STUDIO LAYOUT", "Your look sits on the left and the live result on the right. Ctrl+Shift+L collapses or restores the inspector for the current UI session without changing the identity; the footer privacy switch and Ctrl+M invoke the same privacy cut.", Ui.Cyan);
            SurfaceCard("VOICE SETUP", "Voice is a separately installed add-on. Once the add-on is correctly installed, the Voice page offers a measured setup wizard — endpoints, honest readiness checks and room levels. Without the add-on the camera studio is unaffected.", Ui.Gold);
            SurfaceCard("PRIVACY", "FLUXFORM is local-first. Camera frames, identity previews and appearance configuration are not uploaded by Identity or the help system. Ctrl+M is the privacy cut: black output and silent voice together.", Ui.Success);
            SurfaceCard("ACCESSIBILITY", "Keyboard navigation, visible focus states, readable contrast, non-color status text and restrained motion are design constraints. WinForms does not expose every modern accessibility primitive; remaining limitations are documented rather than hidden.", Ui.Rupture);
        }
    }
}
