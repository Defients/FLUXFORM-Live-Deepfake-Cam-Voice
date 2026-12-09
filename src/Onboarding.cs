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
        private void ScheduleFirstTransformationOnboarding()
        {
            if (testRun || onboardingCompleted || onboardingSkipped) return;
            var delay = new Timer { Interval = 1400 };
            delay.Tick += (s, e) => {
                if (closing) { delay.Stop(); delay.Dispose(); return; }
                if (querying) return;
                delay.Stop();
                delay.Dispose();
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
                wizard.ShowDialog(this);
        }

        private sealed class FirstTransformationWizard : Form
        {
            private readonly Portal owner;
            private int step;
            private bool useSynthetic;
            private readonly Panel content = new Panel();
            private readonly FluxButton back, next, skip;
            private readonly Label stepLabel, statusLine;
            private readonly Timer watch = new Timer { Interval = 250 };
            private readonly long startedQpc = System.Diagnostics.Stopwatch.GetTimestamp();

            private static readonly string[] StepNames = {
                "Welcome", "Environment", "Models", "Camera", "Appearance", "First transformation", "First identity", "Virtual camera"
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
                if (!GlobalMemoryStatusEx(status)) return "Memory: unavailable";
                return "Memory: " + (status.AvailablePhysical / 1073741824.0).ToString("F1") + " GiB available of " +
                    (status.TotalPhysical / 1073741824.0).ToString("F1") + " GiB";
            }

            public FirstTransformationWizard(Portal owner)
            {
                this.owner = owner;
                Text = "FLUXFORM  /  FIRST TRANSFORMATION";
                Width = 690;
                Height = 660;
                StartPosition = FormStartPosition.CenterParent;
                FormBorderStyle = FormBorderStyle.FixedDialog;
                MaximizeBox = false;
                MinimizeBox = false;
                BackColor = Ui.Void;
                ForeColor = Ui.Spectral;
                Font = Ui.Body;
                BrandAssets.Apply(this);
                KeyPreview = true;

                var header = new Panel { Dock = DockStyle.Top, Height = 78, BackColor = Ui.Obsidian };
                header.Paint += (s, e) => {
                    using (var brush = new SolidBrush(Ui.Structure))
                        e.Graphics.FillRectangle(brush, 0, header.Height - 1, header.Width, 1);
                    using (var pen = new Pen(Ui.Gold, 1.3f)) {
                        e.Graphics.DrawLine(pen, 0, header.Height - 1, 96, header.Height - 1);
                        e.Graphics.DrawLine(pen, 96, header.Height - 1, 108, header.Height - 7);
                    }
                };
                var title = new Label { Text = "YOUR APPEARANCE. YOUR RULES.", Left = 22, Top = 13,
                    Width = 570, Height = 28, Font = Ui.Heading, ForeColor = Ui.Spectral, UseMnemonic = false };
                stepLabel = new Label { Text = "", Left = 23, Top = 45, Width = 570, Height = 18,
                    Font = Ui.SmallStrong, ForeColor = Ui.Gold, UseMnemonic = false };
                var logo = new Panel { Left = 608, Top = 17, Width = 44, Height = 44, BackColor = Ui.Obsidian };
                logo.Paint += (s, e) => BrandAssets.DrawLogo(e.Graphics, new Rectangle(4, 4, 36, 36));
                header.Controls.Add(title);
                header.Controls.Add(stepLabel);
                header.Controls.Add(logo);
                Controls.Add(header);

                content.Dock = DockStyle.Fill;
                content.BackColor = Ui.Void;
                content.Padding = new Padding(24, 18, 24, 12);
                Controls.Add(content);

                var footer = new Panel { Dock = DockStyle.Bottom, Height = 66, BackColor = Ui.Obsidian };
                footer.Paint += (s, e) => {
                    using (var brush = new SolidBrush(Ui.Structure))
                        e.Graphics.FillRectangle(brush, 0, 0, footer.Width, 1);
                };
                statusLine = new Label { Text = "", Left = 18, Top = 9, Width = 430, Height = 18,
                    Font = Ui.Small, ForeColor = Ui.Muted, AutoEllipsis = true, UseMnemonic = false };
                skip = new FluxButton { Text = "Skip setup", Kind = FluxButtonKind.Ghost,
                    Left = 18, Top = 28, Width = 106, Height = 30 };
                back = new FluxButton { Text = "Back", Kind = FluxButtonKind.Secondary,
                    Left = 430, Top = 28, Width = 82, Height = 30 };
                next = new FluxButton { Text = "Begin", Kind = FluxButtonKind.Primary,
                    Left = 520, Top = 28, Width = 132, Height = 30 };
                skip.Click += (s, e) => SkipSetup();
                back.Click += (s, e) => { if (step > 0) { step--; BuildStep(); } };
                next.Click += (s, e) => Advance();
                footer.Controls.Add(statusLine);
                footer.Controls.Add(skip);
                footer.Controls.Add(back);
                footer.Controls.Add(next);
                Controls.Add(footer);
                Controls.SetChildIndex(footer, 0);
                Controls.SetChildIndex(content, 1);
                Controls.SetChildIndex(header, 2);

                watch.Tick += (s, e) => UpdateState();
                watch.Start();
                FormClosed += (s, e) => { watch.Stop(); watch.Dispose(); };
                KeyDown += (s, e) => {
                    if (e.KeyCode == Keys.Escape) SkipSetup();
                    else if (e.KeyCode == Keys.Enter && next.Enabled) { Advance(); e.SuppressKeyPress = true; }
                };
                BuildStep();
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

            private void ClearContent()
            {
                while (content.Controls.Count != 0) content.Controls[0].Dispose();
            }

            private Label AddText(string text, int top, int height, Font font, Color color, int left = 24, int width = 0)
            {
                var label = new Label { Text = text, Left = left, Top = top, Width = width <= 0 ? content.Width - 48 : width,
                    Height = height, Font = font, ForeColor = color, UseMnemonic = false, BackColor = Ui.Void };
                content.Controls.Add(label);
                return label;
            }

            private FluxButton AddAction(string text, int left, int top, int width, FluxButtonKind kind, Action action)
            {
                var button = new FluxButton { Text = text, Left = left, Top = top, Width = width, Height = 34,
                    Kind = kind, Font = Ui.ButtonSmall };
                button.Click += (s, e) => action();
                content.Controls.Add(button);
                return button;
            }

            private void BuildStep()
            {
                ClearContent();
                stepLabel.Text = "STEP " + (step + 1) + " OF " + StepNames.Length + "  •  " + StepNames[step].ToUpperInvariant();
                back.Enabled = step > 0;
                skip.Visible = step == 0 || step < 5;
                next.Enabled = true;
                next.Text = step == 0 ? "Begin" : step == StepNames.Length - 1 ? "Finish" : "Continue";
                statusLine.Text = "";

                if (step == 0) BuildWelcome();
                else if (step == 1) BuildEnvironment();
                else if (step == 2) BuildModels();
                else if (step == 3) BuildCamera();
                else if (step == 4) BuildAppearance();
                else if (step == 5) BuildTransformation();
                else if (step == 6) BuildIdentity();
                else BuildVirtualCamera();
                UpdateState();
            }

            private void BuildWelcome()
            {
                var art = new Panel { Left = 486, Top = 18, Width = 164, Height = 164, BackColor = Ui.Carbon };
                art.Paint += (s, e) => {
                    using (var path = Ui.CutPanel(new Rectangle(0, 0, art.Width - 1, art.Height - 1), 14))
                    {
                        var state = e.Graphics.Save();
                        e.Graphics.SetClip(path);
                        BrandAssets.DrawArtwork(e.Graphics, art.ClientRectangle);
                        e.Graphics.Restore(state);
                        Ui.StrokePath(e.Graphics, path, Ui.Structure, 1);
                    }
                };
                content.Controls.Add(art);
                AddText("Create and explore your digital identity in real time.", 24, 60, Ui.Heading, Ui.Spectral, 24, 450);
                AddText("FLUXFORM turns your camera into a locally processed, real-time transformation studio. This short setup focuses on one outcome: your first successful live transformation.\r\n\r\nNo cloud account is required. Camera frames, identity previews and appearance settings remain on this machine unless you deliberately export them.", 94, 134, Ui.Body, Ui.Muted, 24, 430);
                AddText("WHAT WE WILL DO", 240, 20, Ui.SmallStrong, Ui.Gold);
                AddText("1. Check the portable engine and model dependencies\r\n2. Install or verify core visual checkpoints\r\n3. Choose a camera and a source appearance you are allowed to use\r\n4. Activate live transformation\r\n5. Save the result as your first FLUX//IDENTITY\r\n6. Connect the clean output to Discord or OBS", 266, 122, Ui.Body, Ui.Cyan);
                AddText("You can skip setup at any time. Experienced users retain direct access to every advanced control.", 404, 40, Ui.Small, Ui.Muted);
            }

            private void BuildEnvironment()
            {
                AddText("Environment discovery", 20, 30, Ui.Heading, Ui.Spectral);
                AddText("FLUXFORM verifies the private runtime, camera endpoints, NVIDIA inventory and model dependencies before asking you to start. Detection is not the same as verified compatibility; validation messages below are authoritative.", 58, 58, Ui.Body, Ui.Muted);
                string runtime = owner.validationHealthy ? "Portable runtime: validated" : "Portable runtime: not fully validated yet";
                string cams = owner.cameras.Count == 0 ? "Cameras: not discovered yet" : "Cameras: " + owner.cameras.Count + " endpoint(s) discovered";
                string gpu = string.IsNullOrEmpty(owner.gpu) ? "GPU: not inventoried" : "GPU: " + owner.gpu;
                string virtualCameras = "Virtual camera endpoints: " + owner.cameras.Count(c => c.Class == "virtual") + " detected";
                AddText(runtime + "\r\n" + cams + "\r\n" + virtualCameras + "\r\n" + gpu + "\r\n" + PhysicalMemorySummary(), 126, 108, Ui.Body,
                    owner.validationHealthy ? Ui.Cyan : Ui.Warning);
                AddAction("Run discovery", 24, 238, 150, FluxButtonKind.Accent, () => { if (!owner.querying && owner.engine == null) owner.Query(false); });
                AddAction("Runtime diagnostics", 184, 238, 170, FluxButtonKind.Secondary, () => owner.Details("Portable runtime diagnostics", owner.lastPortableReport));
                AddText("If validation fails, use Settings → Portable runtime repair or re-extract the complete portable package. The wizard will not claim transformation success until a real transformed frame is produced.", 294, 82, Ui.Small, Ui.Muted);
            }

            private void BuildModels()
            {
                AddText("Visual model setup", 20, 30, Ui.Heading, Ui.Spectral);
                AddText("FLUXFORM needs verified SimSwap and ArcFace checkpoints before transformation. First-run setup downloads the official artifacts, verifies their pinned SHA-256 bytes and installs them locally.", 58, 64, Ui.Body, Ui.Muted);
                bool coreReady = Dependencies.CoreVisualReady(owner.root);
                bool restorationImplementation = Dependencies.RestorationImplementationPresent(owner.root);
                bool restorationReady = Dependencies.RestorationReady(owner.root);
                string status = !coreReady ? "Core visual checkpoints: missing" :
                    !restorationImplementation ? "Core visual checkpoints: installed · neural restoration unavailable" :
                    restorationReady ? "Visual and restoration dependencies: installed" :
                    "Core checkpoints installed · restoration artifacts missing";
                AddText(status, 134, 28, Ui.Body, coreReady ? Ui.Cyan : Ui.Warning);
                AddAction(owner.firstRunSetupRunning ? "Model setup running…" : "Set up models", 24, 188, 178,
                    FluxButtonKind.Primary, owner.LaunchFirstRunSetup).Enabled = !owner.firstRunSetupRunning;
                AddAction("Dependency center", 214, 188, 178, FluxButtonKind.Secondary, () => owner.Navigate("Advanced"));
                if (!restorationImplementation)
                    AddText("First-run setup acquires the upstream GPEN restoration provider on your behalf, hash-verified against pinned upstream bytes; FLUXFORM never redistributes it. If setup is skipped or incomplete, FLUXFORM can continue in a clearly labelled degraded SimSwap-only mode without neural restoration.", 244, 116, Ui.Small, Ui.Warning);
                else if (!restorationReady)
                    AddText("The restoration provider is present but required GPEN artifacts are missing. Re-run first-run setup or import them from the dependency center before transformation; this provider remains fail-closed when incomplete.", 244, 104, Ui.Small, Ui.Warning);
                else
                    AddText("The full restoration provider is present. Normal visual transformation is available once camera and face source are selected.", 244, 80, Ui.Small, Ui.Cyan);
            }

            private void BuildCamera()
            {
                AddText("Camera setup", 20, 30, Ui.Heading, Ui.Spectral);
                AddText("Choose the physical camera you want FLUXFORM to use. The requested mode is a starting recommendation, not a promise that the hardware negotiated it.", 56, 52, Ui.Body, Ui.Muted);
                var box = new FluxDropdown { Left = 24, Top = 124, Width = 590, AccessibleName = "First transformation camera" };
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
                AddAction("Rediscover cameras", 24, 172, 164, FluxButtonKind.Secondary, () => { if (!owner.querying && owner.engine == null) owner.Query(false); });
                AddAction("Balanced 720p30", 198, 172, 150, FluxButtonKind.Accent, () => SetPreset("Balanced", 1280, 720, 30));
                AddAction("Performance 720p60", 358, 172, 172, FluxButtonKind.Secondary, () => SetPreset("Performance", 1280, 720, 60));
                AddText("Recommended starting point: Balanced 720p30. Choose 60 FPS only when the camera advertises that mode.", 222, 46, Ui.Small, Ui.Muted);
                AddAction("No usable camera — use synthetic demo", 24, 286, 278, FluxButtonKind.Secondary, () => {
                    useSynthetic = true;
                    step = 4;
                    BuildStep();
                });
                AddText("Windows camera permission or device conflicts can produce access errors. Close other camera applications and verify Windows privacy settings if discovery or capture fails.", 340, 70, Ui.Small, Ui.Warning);
            }

            private void SetPreset(string name, int w, int h, int rate)
            {
                owner.preset = name;
                owner.width = w;
                owner.height = h;
                owner.fps = rate;
                owner.Remember();
                statusLine.Text = name + " capture request selected.";
            }

            private void BuildAppearance()
            {
                AddText("Choose your first appearance", 20, 30, Ui.Heading, Ui.Spectral);
                AddText("ÆON, from the included FLUX//GENESIS collection, is a synthetic portrait ready to use. Use only imagery you own or have clear consent to transform.", 56, 52, Ui.Body, Ui.Muted);
                string introductory = owner.IntroductoryFacePath();
                bool introductoryExists = File.Exists(introductory);
                AddText("Current source: " + (string.IsNullOrEmpty(owner.avatar) ? "none selected" : Path.GetFileNameWithoutExtension(owner.avatar)), 116, 44, Ui.Small,
                    string.IsNullOrEmpty(owner.avatar) ? Ui.Warning : Ui.Cyan);
                AddAction("Use ÆON", 24, 178, 200, FluxButtonKind.Accent, () => {
                    owner.avatar = introductory;
                    owner.Remember();
                    UpdateState();
                }).Enabled = introductoryExists;
                AddAction("Import consented image", 234, 178, 190, FluxButtonKind.Secondary, () => {
                    owner.ChooseConsentedAvatar();
                    UpdateState();
                });
                AddText("If no suitable image is bundled, import a consented portrait now. You can also disable Identity Swap later in Makeup for explicit camera-only cosmetics, but the guided first transformation uses the verified replacement path.", 236, 82, Ui.Small, Ui.Muted);
                AddText("Responsible use: disclose transformed video when sharing and never use FLUXFORM to impersonate or deceive.", 334, 48, Ui.Small, Ui.Gold);
            }

            private void BuildTransformation()
            {
                AddText("Activate your first transformation", 18, 32, Ui.Heading, Ui.Spectral);
                AddText("This is the moment the pipeline must prove itself. FLUXFORM waits for a valid transformed output frame; a camera connection or loaded model alone is not success.", 56, 56, Ui.Body, Ui.Muted);
                AddAction(useSynthetic ? "Start synthetic demo" : "Start camera transformation", 24, 150, 240,
                    FluxButtonKind.Primary, () => owner.Start(useSynthetic));
                AddAction("Open clean output", 274, 150, 168, FluxButtonKind.Secondary, () => owner.OpenOutput());
                AddText("States you may see:", 210, 20, Ui.SmallStrong, Ui.Gold);
                AddText("CAMERA STARTING — capture and models are initializing\r\nSIMSWAP / TRANSFORMING — verified transformed frames are active\r\nTracking lost — output holds briefly or goes black according to policy\r\nBLACK OUTPUT — privacy-safe fallback, not a transformed frame", 236, 104, Ui.Small, Ui.Muted);
                AddText("When the preview becomes live, continue to save it as an identity.", 356, 40, Ui.Small, Ui.Cyan);
            }

            private void BuildIdentity()
            {
                AddText("Preserve this appearance", 20, 30, Ui.Heading, Ui.Spectral);
                AddText("FLUX//IDENTITY stores the complete appearance — source reference, transformation parameters, refinement, makeup state and an optional authentic transformed-output preview — so you can return with one click.", 56, 70, Ui.Body, Ui.Muted);
                AddText("Current identity: " + owner.ActiveIdentityName(), 132, 28, Ui.Body, Ui.Cyan);
                AddAction("Save first identity", 24, 178, 188, FluxButtonKind.Primary, () => {
                    owner.SaveIdentityAs();
                    UpdateState();
                });
                AddAction("Open identity wardrobe", 224, 178, 198, FluxButtonKind.Secondary, () => owner.Navigate("Identities"));
                AddText("Identity creation is valuable but optional. You can use FLUXFORM without saving anything.", 240, 46, Ui.Small, Ui.Muted);
            }

            private void BuildVirtualCamera()
            {
                AddText("Connect Discord or OBS", 20, 30, Ui.Heading, Ui.Spectral);
                AddText("FLUXFORM exposes a dedicated clean-output window containing verified transformed frames or black. Ctrl+B is a deliberate unmodified-camera comparison with explicit provenance; the separate Live Camera policy can show unmodified camera video during tracking loss. The application does not claim invisible automatic integration; receivers connect deliberately.", 56, 58, Ui.Body, Ui.Muted);
                AddText("OBS", 128, 18, Ui.SmallStrong, Ui.Gold);
                AddText("1. Open FLUXFORM Clean Output.\r\n2. In OBS, add Window Capture.\r\n3. Select the FLUXFORM Clean Output window.\r\n4. Crop or resize in OBS if needed, then use OBS Virtual Camera if desired.", 152, 92, Ui.Body, Ui.Cyan);
                AddText("DISCORD", 252, 18, Ui.SmallStrong, Ui.Gold);
                AddText("Select the virtual camera exposed by OBS (or another receiver) in Discord's camera settings. If the receiver shows black, confirm FLUXFORM is transforming and the clean-output window is open.", 276, 62, Ui.Body, Ui.Muted);
                AddAction("Open clean output", 24, 350, 168, FluxButtonKind.Accent, () => owner.OpenOutput());
                AddAction("Output workspace", 202, 350, 160, FluxButtonKind.Secondary, () => owner.Navigate("Output"));
            }

            private void UpdateState()
            {
                if (IsDisposed) return;
                if (step == 1)
                {
                    statusLine.Text = owner.querying ? "Discovery running…" : owner.validationHealthy ? "Runtime validated." : "Validation incomplete — continue only if you understand the warning.";
                }
                else if (step == 2)
                {
                    statusLine.Text = owner.firstRunSetupRunning ? "Model setup running…" :
                        !Dependencies.CoreVisualReady(owner.root) ? "Core visual checkpoints missing." :
                        owner.VisualDependenciesDegraded() ? "Ready for degraded SimSwap mode — neural restoration unavailable." :
                        owner.VisualDependenciesReady() ? "Visual and restoration dependencies ready." :
                        "Restoration artifacts missing — open the dependency center.";
                }
                else if (step == 3)
                {
                    statusLine.Text = owner.querying ? "Camera discovery running…" : owner.camera == null ? "No camera selected." : "Selected: " + owner.camera.Name;
                }
                else if (step == 4)
                {
                    statusLine.Text = string.IsNullOrEmpty(owner.avatar) ? "Choose a source before camera transformation." : "Source selected: " + Path.GetFileName(owner.avatar);
                }
                else if (step == 5)
                {
                    bool live = owner.preview.Frame != null && owner.engine != null;
                    statusLine.Text = live ? "Verified transformation active." : owner.engine == null ? "Transformation not started." : owner.session.Text;
                    if (live) statusLine.ForeColor = Ui.Cyan;
                    else statusLine.ForeColor = Ui.Muted;
                }
                else if (step == 6)
                {
                    statusLine.Text = owner.activeIdentity == null ? "No identity saved yet — optional." : "Identity ready: " + owner.activeIdentity.Name;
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
                if (step == 3 && !useSynthetic && owner.camera == null && owner.cameras.Count != 0)
                {
                    owner.camera = owner.cameras.FirstOrDefault(c => c.Class == "physical") ?? owner.cameras.FirstOrDefault();
                    if (owner.camera != null)
                    {
                        owner.lastCameraId = owner.camera.Id;
                        owner.lastCameraBackend = owner.camera.Backend;
                        owner.Remember();
                    }
                }
                if (step == 4 && !useSynthetic && string.IsNullOrEmpty(owner.avatar))
                {
                    statusLine.Text = "Choose ÆON from the included collection or import a consented image first.";
                    statusLine.ForeColor = Ui.Warning;
                    return;
                }
                step++;
                BuildStep();
            }
        }

        private sealed class TourStep
        {
            public string Workspace, Title, Body;
        }

        private void ShowFeatureTour()
        {
            var steps = new[] {
                new TourStep { Workspace = "Studio", Title = "Studio — your live identity", Body = "The studio is the large live view. Choose a camera (the capture device) and a face source or identity (the transformation reference), then Start camera. The state chip always says what is real: standby, starting, transforming, face lost or reconnecting. Open clean output sends the receiver-safe image to its own window; the preview in the studio is never the clean output." },
                new TourStep { Workspace = "Avatars", Title = "Edit look › Face source", Body = "The face source is the image FLUXFORM transforms you into. Import only images you have consent to use. This is a transformation reference, not a complete identity." },
                new TourStep { Workspace = "Refinement", Title = "Edit look › Refinement", Body = "Regional controls adjust the transformation while live; exact values, neutral points and undo are always available. FLUX//SPECTRIX draws the anatomical region a control affects — offline only, never in your output. All parameters exposes the complete registry for power users." },
                new TourStep { Workspace = "Makeup", Title = "Edit look › Makeup", Body = "COSMETRIX makeup is a final layer over the transformation. Built-in looks are local and free; disabling Makeup bypasses the cosmetic renderer entirely." },
                new TourStep { Workspace = "Identities", Title = "Identities — the wardrobe", Body = "Save complete looks as identities and browse them here. Selecting a card only inspects it; Use identity applies it, with a visible transition the output survives gracefully. Active identities can be updated in place." },
                new TourStep { Workspace = "Voice", Title = "Voice — optional conversion studio", Body = "VOXTRIX converts your microphone through a voice model you supply to an output you choose. The camera studio never depends on it. Failure here is silent by design: raw microphone audio is never passed through." },
                new TourStep { Workspace = "Performance", Title = "Settings › Performance", Body = "Measured throughput, latency, negotiated capture mode, frame timing and resource use. TEMPO turns measured stage costs into plain-language, reversible guidance; the interface never invents unavailable telemetry." },
                new TourStep { Workspace = "Output", Title = "Settings › Clean output", Body = "Output policy controls what receivers see during tracking loss: strict black, bounded hold, continuity or passthrough. Connect the clean output window to OBS with Window Capture." },
                new TourStep { Workspace = "Capture", Title = "Settings › Camera", Body = "Requested and negotiated capture modes are intentionally separate. Inspect advertised modes before choosing high-rate capture." },
                new TourStep { Workspace = "About", Title = "Settings › About", Body = "Validate or repair the portable runtime, inspect diagnostics and review licensing. Everything stays local." }
            };
            using (var form = new Form {
                Text = "FLUXFORM  /  INTERFACE TOUR", Width = 560, Height = 360,
                StartPosition = FormStartPosition.CenterParent, BackColor = Ui.Obsidian,
                ForeColor = Ui.Spectral, Font = Ui.Body, FormBorderStyle = FormBorderStyle.FixedDialog,
                MaximizeBox = false, MinimizeBox = false, KeyPreview = true })
            {
                BrandAssets.Apply(form);
                int index = 0;
                var title = new Label { Left = 22, Top = 18, Width = 495, Height = 32, Font = Ui.Heading,
                    ForeColor = Ui.Spectral, UseMnemonic = false };
                var count = new Label { Left = 22, Top = 52, Width = 495, Height = 18, Font = Ui.SmallStrong,
                    ForeColor = Ui.Gold, UseMnemonic = false };
                var body = new Label { Left = 22, Top = 82, Width = 495, Height = 164, Font = Ui.Body,
                    ForeColor = Ui.Muted, UseMnemonic = false };
                var back = new FluxButton { Text = "Back", Left = 270, Top = 276, Width = 82, Height = 32,
                    Kind = FluxButtonKind.Secondary };
                var next = new FluxButton { Text = "Next", Left = 360, Top = 276, Width = 90, Height = 32,
                    Kind = FluxButtonKind.Primary };
                var close = new FluxButton { Text = "Close", Left = 458, Top = 276, Width = 76, Height = 32,
                    Kind = FluxButtonKind.Ghost };
                Action render = () => {
                    var step = steps[index];
                    title.Text = step.Title;
                    count.Text = (index + 1) + " / " + steps.Length + "  •  " + step.Workspace.ToUpperInvariant();
                    body.Text = step.Body + "\r\n\r\nThe main window has navigated to the matching workspace. This tour uses semantic navigation rather than fragile screen coordinates.";
                    back.Enabled = index > 0;
                    next.Text = index == steps.Length - 1 ? "Finish" : "Next";
                    Navigate(step.Workspace);
                };
                back.Click += (s, e) => { if (index > 0) { index--; render(); } };
                next.Click += (s, e) => {
                    if (index == steps.Length - 1) form.Close();
                    else { index++; render(); }
                };
                close.Click += (s, e) => form.Close();
                form.Controls.Add(title); form.Controls.Add(count); form.Controls.Add(body);
                form.Controls.Add(back); form.Controls.Add(next); form.Controls.Add(close);
                form.Shown += (s, e) => render();
                form.KeyDown += (s, e) => {
                    if (e.KeyCode == Keys.Escape) form.Close();
                    else if (e.KeyCode == Keys.Right && next.Enabled) next.PerformClick();
                    else if (e.KeyCode == Keys.Left && back.Enabled) back.PerformClick();
                };
                form.ShowDialog(this);
            }
        }

        private void DrawHelp()
        {
            SectionBlock("Help and recovery");
            TextBlock("Guidance is task-oriented: reach a working transformation first, then discover depth progressively.", Ui.Muted);
            Add("Replay First Transformation", () => ShowFirstTransformationWizard(true)).Kind = FluxButtonKind.Primary;
            Add("Guided interface tour", ShowFeatureTour).Kind = FluxButtonKind.Accent;
            Add("Troubleshooting summary", () => Details("Troubleshooting", RenderTroubleshooting()));
            Add("Open README", () => OpenTextDocument("FLUXFORM README", Path.Combine(root, "README.txt")));
            Add("Third-party notices", () => OpenTextDocument("Third-party notices", Path.Combine(root, "THIRD-PARTY.txt")));
            Add("Session diagnostics", OpenSessionDiagnostics);
            SectionBlock("Support");
            Add("deffy.me", () => Process.Start(new ProcessStartInfo("https://deffy.me") { UseShellExecute = true }));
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
            lines.Add("• If validation fails, open Settings → Validate portable runtime or Repair portable runtime. Re-extract the complete package when files are missing.");
            lines.Add("• If OBS shows black, open FLUXFORM Clean Output, confirm a live transformation exists, then verify the OBS Window Capture source selection.");
            lines.Add("• If an identity is missing assets, restore its source image or import a portable copy with embedded assets.");
            lines.Add("• Long-running performance evidence is available in Performance and Session diagnostics; TEMPO explains measured bottlenecks and never changes tuning automatically.");
            return string.Join("\r\n", lines);
        }

        private void DrawHelpSurface()
        {
            SurfaceHeading("Help and guided discovery", "Replay setup, tour the interface, open troubleshooting guidance and reach verified support resources without exposing implementation jargon to first-time users.");
            SurfaceCard("FIRST TRANSFORMATION", onboardingCompleted ? "Completed. Replay is available at any time." : onboardingSkipped ? "Skipped. Replay whenever you want the guided path." : "Not completed yet.", Ui.Gold);
            SurfaceCard("INTERFACE TOUR", "A semantic walkthrough across Studio, Capture, Avatars, Refinement, Makeup, Identities, Performance, Output and Settings. It navigates real workspaces rather than relying on fragile pixel coordinates.", Ui.Cyan);
            SurfaceCard("DIRECTOR CUES", "Assign saved identities in the Identities card menu. The Studio cue rail is collapsed by default; use the Cues control in the Studio action bar to show it. Ctrl+Shift+1 through Ctrl+Shift+8 fire assigned cues even while it is hidden, through the same verified privacy transition as the wardrobe.", Ui.Gold);
            SurfaceCard("PRIVACY", "FLUXFORM is local-first. Camera frames, identity previews and appearance configuration are not uploaded by FLUX//IDENTITY or the help system.", Ui.Success);
            SurfaceCard("ACCESSIBILITY", "Keyboard navigation, visible focus states, readable contrast, non-color status text and restrained motion are design constraints. WinForms does not expose every modern accessibility primitive; remaining limitations are documented rather than hidden.", Ui.Rupture);
        }
    }
}
