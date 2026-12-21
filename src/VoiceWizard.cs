using System;
using System.Drawing;
using System.Globalization;
using System.IO;
using System.Linq;
using System.Threading.Tasks;
using System.Windows.Forms;

namespace Fluxform
{
    internal sealed partial class Portal
    {
        // Voice setup entry points. The wizard is offered explicitly from the
        // voice surface and auto-offered once when the voice tab first opens
        // with neither completion nor skip recorded — never modally repeated.
        // It exists only when the VOXTRIX add-on is genuinely installed and
        // the native host is present: below that line the voice surface's own
        // installation guidance owns the conversation, and a modal wizard
        // opening over it would be noise pretending to be help.
        private bool voiceWizardOffered;

        private void MaybeOfferVoiceWizard()
        {
            if (testRun || voiceWizardOffered || voiceSetupCompleted || voiceSetupSkipped) return;
            if (!string.IsNullOrEmpty(voiceInputDevice) || !string.IsNullOrEmpty(voiceOutputDevice)) return;
            if (VoiceNativeProblem() != null) return;
            voiceWizardOffered = true;
            // Deferred past the navigation that triggered it: opening a modal
            // dialog mid-surface-build would re-enter the layout engine.
            BeginInvoke((Action)(() => { if (!IsDisposed) ShowFirstVoiceWizard(true); }));
        }

        private void ShowFirstVoiceWizard(bool automatic)
        {
            string problem = VoiceNativeProblem();
            if (problem != null)
            {
                SetStatus("Voice setup needs the voice add-on correctly installed first. " + problem, true);
                return;
            }
            using (var wizard = new FirstVoiceWizard(this))
                wizard.ShowDialog(this);
        }

        private sealed class FirstVoiceWizard : Form
        {
            private readonly Portal owner;
            private int step;
            private readonly Panel content = new Panel();
            private readonly FluxButton back, next, skip;
            private readonly Label stepLabel, statusLine;
            private readonly StepRail rail = new StepRail();
            private readonly Timer watch = new Timer { Interval = 400 };

            // Device selections (ids; null/empty = system default).
            private string inputId, outputId;
            private FluxDropdown inputBox, outputBox;
            private string deviceSignature = "";

            // Level measurement state machine: idle -> quiet -> speech ->
            // done/failed. Runs against a muted acoustic session the wizard
            // owns; nothing audible can escape because output_mute is patched
            // before start and the engine is always stopped after.
            private string measurePhase = "idle";
            private double measurePhaseStart;
            private readonly System.Collections.Generic.List<double> quietSamples = new System.Collections.Generic.List<double>();
            private readonly System.Collections.Generic.List<double> speechSamples = new System.Collections.Generic.List<double>();
            private bool engineOwnedByWizard;
            private double noiseFloorDb = -100, speechLevelDb = -100;
            private Label measureStatus;
            private FluxButton measureButton;
            private Panel measureMeter;
            private double wizardClock;

            private static readonly string[] StepNames = {
                "Welcome", "Devices", "Readiness", "Room levels", "Finish"
            };

            public FirstVoiceWizard(Portal owner)
            {
                this.owner = owner;
                inputId = owner.voiceInputDevice;
                outputId = owner.voiceOutputDevice;
                FormBorderStyle = FormBorderStyle.None;
                Text = "FLUXFORM  /  VOICE SETUP";
                Width = Ui.S(660);
                Height = Ui.S(620);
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
                var title = new Label { Text = "YOUR VOICE. MEASURED, NOT GUESSED.", Left = Ui.S(22), Top = Ui.S(11),
                    Width = Ui.S(520), Height = Ui.S(26), Font = Ui.Heading, ForeColor = Ui.Spectral, UseMnemonic = false, BackColor = Ui.Obsidian };
                stepLabel = new Label { Text = "", Left = Ui.S(23), Top = Ui.S(39), Width = Ui.S(520), Height = Ui.S(16),
                    Font = Ui.SmallStrong, ForeColor = Ui.GoldDim, UseMnemonic = false, BackColor = Ui.Obsidian };
                rail.SetBounds(Ui.S(22), Ui.S(63), Ui.S(520), Ui.S(9));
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
                statusLine = new Label { Text = "", Left = Ui.S(18), Top = Ui.S(9), Width = Ui.S(430), Height = Ui.S(18),
                    Font = Ui.Small, ForeColor = Ui.Muted, AutoEllipsis = true, UseMnemonic = false, BackColor = Ui.Obsidian };
                skip = new FluxButton { Text = "Skip setup", Kind = FluxButtonKind.Ghost,
                    Left = Ui.S(18), Top = Ui.S(28), Width = Ui.S(106), Height = Ui.S(30), BackColor = Ui.Obsidian };
                back = new FluxButton { Text = "Back", Kind = FluxButtonKind.Secondary,
                    Width = Ui.S(82), Height = Ui.S(30), BackColor = Ui.Obsidian };
                next = new FluxButton { Text = "Begin", Kind = FluxButtonKind.Primary,
                    Width = Ui.S(112), Height = Ui.S(30), BackColor = Ui.Obsidian };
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

                watch.Tick += (s, e) => { TickMeasure(); PollDevices(); };
                watch.Start();
                FormClosed += (s, e) => { watch.Stop(); watch.Dispose(); CleanupMeasurement(); };
                KeyDown += (s, e) => {
                    if (e.KeyCode == Keys.Escape) { SkipSetup(); return; }
                    if (e.KeyCode == Keys.Enter && next.Enabled && !EnterIsClaimed()) { Advance(); e.SuppressKeyPress = true; }
                };
                Shown += (s, e) => { next.Focus(); };
                BuildStep();
            }

            // Enter advances only while focus is nowhere that consumes the key
            // itself — buttons click and dropdowns open their popup.
            private bool EnterIsClaimed()
            {
                Control active = ActiveControl;
                while (active is ContainerControl && ((ContainerControl)active).ActiveControl != null)
                    active = ((ContainerControl)active).ActiveControl;
                return active is Button || active is TextBox || active is FluxDropdown;
            }

            private void GoToStep(int target)
            {
                // Leaving the levels step abandons any in-flight measurement:
                // the muted session belongs to that page and never outlives it.
                if (step == 3 && target != 3 && measurePhase != "idle" && measurePhase != "done")
                    CancelMeasurement();
                step = Math.Max(0, Math.Min(StepNames.Length - 1, target));
                BuildStep();
                if (!next.IsDisposed) next.Focus();
            }

            private void SkipSetup()
            {
                owner.voiceSetupSkipped = true;
                owner.Remember();
                DialogResult = DialogResult.Cancel;
                Close();
            }

            private void Complete()
            {
                owner.voiceSetupCompleted = true;
                owner.voiceSetupSkipped = false;
                owner.Remember();
                owner.SetStatus("Voice setup complete. The sync clicks remain the final authority before any show.", false);
                DialogResult = DialogResult.OK;
                Close();
            }

            private void ClearContent()
            {
                while (content.Controls.Count != 0) content.Controls[0].Dispose();
                inputBox = null; outputBox = null;
                measureStatus = null; measureButton = null; measureMeter = null;
            }

            private int PadX() { return Ui.S(24); }
            private int Cw() { return Math.Max(Ui.S(200), content.Width - Ui.S(48)); }

            private Label AddText(string text, int top, int height, Font font, Color color, int left = 0)
            {
                var label = new Label { Text = text, Left = PadX() + Ui.S(left), Top = Ui.S(top),
                    Width = Cw() - Ui.S(left), Height = Ui.S(height), Font = font, ForeColor = color,
                    UseMnemonic = false, BackColor = Ui.Void };
                content.Controls.Add(label);
                return label;
            }

            private Label AddTextPixels(string text, int top, int height, Font font, Color color, int pixelWidth)
            {
                var label = new Label { Text = text, Left = PadX(), Top = Ui.S(top),
                    Width = Math.Max(Ui.S(60), pixelWidth), Height = Ui.S(height), Font = font,
                    ForeColor = color, UseMnemonic = false, BackColor = Ui.Void };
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

            // Scaled-pixel variants: the flowing readiness page measures its
            // content first, so positions arrive already scaled.
            private Label AddTextPx(string text, int topScaled, int height, Font font, Color color, int left = 0)
            {
                var label = new Label { Text = text, Left = PadX() + Ui.S(left), Top = topScaled,
                    Width = Cw() - Ui.S(left), Height = Ui.S(height), Font = font, ForeColor = color,
                    UseMnemonic = false, BackColor = Ui.Void };
                content.Controls.Add(label);
                return label;
            }

            private FluxButton AddActionPx(string text, int left, int topScaled, int width, FluxButtonKind kind, Action action)
            {
                var button = new FluxButton { Text = text, Left = PadX() + Ui.S(left), Top = topScaled, Width = Ui.S(width), Height = Ui.S(34),
                    Kind = kind, Font = Ui.ButtonSmall, BackColor = Ui.Void };
                button.Click += (s, e) => action();
                content.Controls.Add(button);
                return button;
            }

            private WizardRow AddRowPx(int topScaled, int heightScaled, string title, string detail, FluxIcon icon, Color accent)
            {
                var row = new WizardRow { Left = PadX(), Top = topScaled, Width = Cw(), Height = heightScaled,
                    Title = title, Detail = detail, Icon = icon, Accent = accent };
                row.AccessibleName = title + (string.IsNullOrEmpty(detail) ? "" : ": " + detail);
                content.Controls.Add(row);
                return row;
            }

            private WizardNote AddNotePx(string text, int topScaled, int heightScaled, FluxIcon icon, Color accent)
            {
                var note = new WizardNote { Left = PadX(), Top = topScaled, Width = Cw(), Height = heightScaled,
                    Caption = text, Icon = icon, Accent = accent };
                content.Controls.Add(note);
                return note;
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

            private void Advance()
            {
                if (step == 1) CommitDevices();
                if (step < StepNames.Length - 1) GoToStep(step + 1);
                else Complete();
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
                next.Text = step == StepNames.Length - 1 ? "Finish" : step == 0 ? "Begin" : "Continue";
                statusLine.ForeColor = Ui.Muted;
                statusLine.Text = "";
                switch (step)
                {
                    case 0: BuildWelcome(); break;
                    case 1: BuildDevices(); break;
                    case 2: BuildReadiness(); break;
                    case 3: BuildLevels(); break;
                    case 4: BuildFinish(); break;
                }
            }

            // ----------------------------------------------------------- steps

            private void BuildWelcome()
            {
                int emSize = Ui.S(132);
                var emblem = new WizardEmblem { Left = PadX() + Cw() - emSize, Top = Ui.S(22), Width = emSize, Height = emSize,
                    Icon = FluxIcon.Voice, Accent = Ui.Gold };
                content.Controls.Add(emblem);

                int leftWidth = Cw() - emSize - Ui.S(18);
                AddTextPixels("Check your microphone and voice model.", 20, 52, Ui.Heading, Ui.Spectral, leftWidth);
                AddTextPixels("Choose a microphone, voice model and output. Setup checks the runtime and measures room noise.",
                    82, 92, Ui.Body, Ui.Muted, leftWidth);

                AddText("WHAT WE WILL DO", 196, 18, Ui.SmallStrong, Ui.GoldDim);
                string[] titles = {
                    "Choose the endpoints",
                    "Verify the conversion runtime",
                    "Measure the room",
                    "Finish with honest next steps"
                };
                string[] details = {
                    "The microphone captured privately and the converted-voice destination",
                    "Native host, neural chain, pitch model and voice model — checked, not assumed",
                    "Noise floor and speech level through a fully muted session",
                    "Sync clicks and calibration — the tools the wizard cannot replace"
                };
                int rowY = 222;
                for (int i = 0; i < titles.Length; i++)
                {
                    var row = new WizardRow { Left = PadX(), Top = Ui.S(rowY), Width = Cw(), Height = Ui.S(36),
                        Number = i + 1, Accent = Ui.Gold, Title = titles[i], Detail = details[i] };
                    content.Controls.Add(row);
                    rowY += 36 + 6;
                }
                var pill = new WizardPill { Left = PadX(), Top = Ui.S(392), Width = Cw(), Height = Ui.S(26),
                    Caption = "No audio is recorded, uploaded or kept. The same controls live in the voice studio.",
                    Icon = FluxIcon.Shield, Accent = Ui.Success };
                content.Controls.Add(pill);
            }

            private void BuildDevices()
            {
                AddText("Endpoints", 14, 28, Ui.Heading, Ui.Spectral);
                AddText("Choose the endpoints your voice uses. The microphone is captured privately; the output is where listeners receive the converted voice — usually a virtual cable that Discord or OBS picks up.",
                    44, 52, Ui.Body, Ui.Muted);
                if (!owner.voiceDevicesQueried && !owner.voiceQueryingDevices) owner.VoiceQueryDevices();

                AddText("MICROPHONE", 106, 16, Ui.SmallStrong, Ui.GoldDim);
                inputBox = DeviceDropdown(126, owner.voiceInputs, inputId, "Microphone");
                AddText("OUTPUT — CONVERTED VOICE DESTINATION", 168, 16, Ui.SmallStrong, Ui.GoldDim);
                outputBox = DeviceDropdown(188, owner.voiceOutputs, outputId, "Output");
                deviceSignature = DeviceSignature();

                var feedback = AddNote("Possible feedback loop. Send output to a virtual cable’s playback end and use its recording end in Discord or OBS.",
                    232, 58, FluxIcon.Warning, Ui.Rupture);
                feedback.Visible = false;
                EventHandler check = (s, e) => {
                    string mic = SelectedDeviceName(inputBox);
                    string outp = SelectedDeviceName(outputBox);
                    feedback.Visible = mic.Length != 0 && outp.Length != 0 && ShareAudioToken(mic, outp);
                };
                inputBox.SelectionChangeCommitted += check;
                outputBox.SelectionChangeCommitted += check;
                inputBox.SelectionChangeCommitted += (s, e) => { inputId = SelectedDeviceId(inputBox, owner.voiceInputs); };
                outputBox.SelectionChangeCommitted += (s, e) => { outputId = SelectedDeviceId(outputBox, owner.voiceOutputs); };
                check(null, EventArgs.Empty);

                var refresh = AddAction(owner.voiceQueryingDevices ? "Enumerating…" : "Refresh device list", 0, 296, 158,
                    FluxButtonKind.Secondary, () => {
                        if (!owner.voiceQueryingDevices) owner.VoiceQueryDevices();
                        statusLine.Text = "Enumerating endpoints — probing takes a few seconds.";
                    });
                refresh.Enabled = !owner.voiceQueryingDevices;
                AddText("If you hear your own converted voice in headphones during the levels step, the output is feeding back — pick a virtual cable instead.",
                    300, 36, Ui.Small, Ui.Muted, 170);
                AddNote("The safe pattern: output goes to the virtual cable's playback end; Discord or OBS listens on its recording end. Enumeration probes every endpoint and takes a few seconds.",
                    348, 52, FluxIcon.Route, Ui.Cyan);
            }

            private string DeviceSignature()
            {
                return owner.voiceDevicesQueried + "|" + owner.voiceQueryingDevices + "|" +
                    string.Join(",", owner.voiceInputs.Select(d => d.Id).ToArray()) + "|" +
                    string.Join(",", owner.voiceOutputs.Select(d => d.Id).ToArray());
            }

            // Device enumeration is asynchronous; when results land the page
            // rebuilds once so the dropdowns show real endpoints rather than a
            // stale empty list the user has to refresh by hand.
            private void PollDevices()
            {
                if (step != 1 || IsDisposed) return;
                if (DeviceSignature() == deviceSignature) return;
                BuildStep();
            }

            private static bool ShareAudioToken(string a, string b)
            {
                // Crude but honest overlap heuristic: shared multi-character
                // tokens outside a generic stoplist. Virtual cables deliberately
                // pair "CABLE Input"/"CABLE Output" names, which SHOULD warn.
                var stop = new[] { "vb-audio", "virtual", "cable", "audio", "usb", "the", "and" };
                var tokA = a.ToLowerInvariant().Split(new[] { ' ', '(', ')', '-', '_', ',' }, StringSplitOptions.RemoveEmptyEntries);
                var tokB = b.ToLowerInvariant().Split(new[] { ' ', '(', ')', '-', '_', ',' }, StringSplitOptions.RemoveEmptyEntries);
                foreach (string x in tokA)
                {
                    if (x.Length < 4 || stop.Contains(x)) continue;
                    foreach (string y in tokB)
                        if (x == y) return true;
                }
                return false;
            }

            private FluxDropdown DeviceDropdown(int top, VoxtrixHost.DeviceInfo[] devices, string selectedId, string accessible)
            {
                var box = new FluxDropdown { Left = PadX(), Top = Ui.S(top), Width = Cw(), Height = Ui.S(30),
                    AccessibleName = accessible, BackColor = Ui.Void };
                var defaultItem = new VoxtrixHost.DeviceInfo { Id = "", Name = "System default" };
                box.Items.Add(defaultItem);
                object selected = defaultItem;
                foreach (var device in devices ?? new VoxtrixHost.DeviceInfo[0])
                {
                    box.Items.Add(device);
                    if (!string.IsNullOrEmpty(selectedId) && device.Id == selectedId) selected = device;
                }
                box.SelectedItem = selected;
                content.Controls.Add(box);
                return box;
            }

            private static string SelectedDeviceName(FluxDropdown box)
            {
                var device = box == null ? null : box.SelectedItem as VoxtrixHost.DeviceInfo;
                return device == null || string.IsNullOrEmpty(device.Id) ? "" : device.Name ?? "";
            }

            private static string SelectedDeviceId(FluxDropdown box, VoxtrixHost.DeviceInfo[] devices)
            {
                var device = box == null ? null : box.SelectedItem as VoxtrixHost.DeviceInfo;
                if (device == null || string.IsNullOrEmpty(device.Id)) return null;
                return device.Id;
            }

            private void CommitDevices()
            {
                inputId = SelectedDeviceId(inputBox, owner.voiceInputs);
                outputId = SelectedDeviceId(outputBox, owner.voiceOutputs);
                owner.voiceInputDevice = inputId;
                owner.voiceOutputDevice = outputId;
                owner.Remember();
            }

            private void BuildReadiness()
            {
                owner.VoiceApplyBundledDefault();
                AddText("Runtime readiness", 14, 28, Ui.Heading, Ui.Spectral);
                AddText("Check for missing components and see how to fix them.",
                    44, 40, Ui.Body, Ui.Muted);

                string nativeProblem = owner.VoiceNativeProblem();
                string neuralProblem = owner.VoiceNeuralProblem();
                bool modelOk = !string.IsNullOrEmpty(owner.voiceModelPath) && File.Exists(owner.voiceModelPath);

                // Rows size themselves to their measured detail text: problem
                // strings carry real recovery guidance and clipping them would
                // hide exactly the instruction the operator needs.
                int detailWidth = Math.Max(Ui.S(120), Cw() - Ui.S(78));
                Func<string, int> rowHeightFor = detail => {
                    int detailH = TextRenderer.MeasureText(detail ?? "", Ui.Small, new Size(detailWidth, 2000),
                        TextFormatFlags.WordBreak | TextFormatFlags.NoPrefix).Height;
                    return Math.Max(Ui.S(42), Ui.S(28) + detailH);
                };
                int rowY = Ui.S(94);
                string nativeDetail = nativeProblem ?? "Present and responsive";
                int h = rowHeightFor(nativeDetail);
                AddRowPx(rowY, h, "Native audio host", nativeDetail,
                    nativeProblem == null ? FluxIcon.Check : FluxIcon.Error, nativeProblem == null ? Ui.Success : Ui.Error);
                rowY += h + Ui.S(8);
                string neuralDetail = neuralProblem ?? "Python, worker, extraction and pitch assets present";
                h = rowHeightFor(neuralDetail);
                AddRowPx(rowY, h, "Neural conversion runtime", neuralDetail,
                    neuralProblem == null ? FluxIcon.Check : FluxIcon.Warning, neuralProblem == null ? Ui.Success : Ui.Warning);
                rowY += h + Ui.S(8);
                string modelDetail = modelOk ? Path.GetFileName(owner.voiceModelPath) + " selected" :
                    "None selected — the voice studio can choose the bundled starter voice or your own .pth";
                h = rowHeightFor(modelDetail);
                AddRowPx(rowY, h, "Voice model", modelDetail,
                    modelOk ? FluxIcon.Check : FluxIcon.Warning, modelOk ? Ui.Success : Ui.Warning);
                rowY += h + Ui.S(12);

                bool rmvpeMissing = neuralProblem != null && neuralProblem.IndexOf("RMVPE", StringComparison.OrdinalIgnoreCase) >= 0;
                bool helperExists = File.Exists(owner.VoiceModelHelper);
                if (rmvpeMissing && helperExists)
                {
                    AddActionPx("Get voice models", 0, rowY, 168, FluxButtonKind.Primary, () => owner.VoiceLaunchModelHelper());
                    AddTextPx("Opens the pinned, hash-verified helper with administrator approval.",
                        rowY + Ui.S(6), 30, Ui.Small, Ui.Muted, 180);
                    rowY += Ui.S(44);
                }
                else if (rmvpeMissing)
                {
                    AddNotePx("The RMVPE pitch model is missing and the model helper is unavailable — reinstall the complete voice add-on.",
                        rowY, Ui.S(44), FluxIcon.Warning, Ui.Warning);
                    rowY += Ui.S(52);
                }

                AddNotePx("Missing pieces do not block acoustic presence (the non-converting chain). Conversion itself fails closed: without a complete runtime the output is silence, never your raw microphone.",
                    rowY, Ui.S(56), FluxIcon.Shield, Ui.Cyan);
                rowY += Ui.S(66);

                bool runtimeReady = nativeProblem == null && neuralProblem == null;
                bool canPrepare = runtimeReady && modelOk;
                var prepare = AddActionPx("Prepare voice runtime now", 0, rowY, 196, FluxButtonKind.Accent, () => {
                    owner.VoicePrepareRuntime();
                    statusLine.Text = "Preparation running in the background — you can finish the wizard while it works.";
                });
                prepare.Enabled = canPrepare && !owner.voicePrepBusy;
                AddTextPx(!runtimeReady ? "Available once the runtime above is complete." :
                    !modelOk ? "Select a voice model in the voice studio first." :
                    "Optional once per install. Load the model without a microphone to speed up future starts.",
                    rowY + Ui.S(4), 52, Ui.Small, Ui.Muted, 208);
            }

            private void BuildLevels()
            {
                AddText("Room levels", 14, 28, Ui.Heading, Ui.Spectral);
                AddText("Stay silent for 4 seconds, then speak at performance volume for 4 seconds.",
                    44, 52, Ui.Body, Ui.Muted);

                measureButton = AddAction(measurePhase == "quiet" || measurePhase == "speech" ? "Measuring…" :
                    measurePhase == "done" ? "Measure again" : "Measure my room",
                    0, 108, 172, FluxButtonKind.Primary, () => BeginMeasurement());
                measureButton.Enabled = measurePhase != "quiet" && measurePhase != "speech";

                measureMeter = new Panel { Left = PadX(), Top = Ui.S(156), Width = Cw(), Height = Ui.S(10), BackColor = Ui.Void };
                measureMeter.Paint += PaintMeasureMeter;
                content.Controls.Add(measureMeter);

                measureStatus = new Label { Text = measurePhase == "quiet" || measurePhase == "speech" ? "Measurement running…" :
                        "Measurement is muted and never recorded. The engine stops afterward.",
                    Left = PadX(), Top = Ui.S(176), Width = Cw(), Height = Ui.S(34),
                    Font = Ui.Small, ForeColor = Ui.Muted, UseMnemonic = false, BackColor = Ui.Void };
                content.Controls.Add(measureStatus);

                if (measurePhase == "done") PaintMeasureResults();
                else
                {
                    var pill = new WizardPill { Left = PadX(), Top = Ui.S(388), Width = Cw(), Height = Ui.S(26),
                        Caption = "Meter readings are discarded immediately.",
                        Icon = FluxIcon.Shield, Accent = Ui.Success };
                    content.Controls.Add(pill);
                }
            }

            private void PaintMeasureMeter(object s, PaintEventArgs e)
            {
                var panel = (Panel)s;
                var g = e.Graphics;
                g.SmoothingMode = System.Drawing.Drawing2D.SmoothingMode.AntiAlias;
                var bounds = new Rectangle(0, 0, panel.Width - 1, panel.Height - 1);
                using (var path = Ui.Rounded(bounds, bounds.Height / 2))
                {
                    Ui.FillPath(g, path, Ui.Carbon);
                    Ui.StrokePath(g, path, Ui.StructureSoft, 1f);
                    if (measurePhase == "quiet" || measurePhase == "speech")
                    {
                        double elapsed = wizardClock - measurePhaseStart;
                        double fraction = Math.Min(1.0, Math.Max(0.0, elapsed / 4.0));
                        double total = measurePhase == "quiet" ? fraction / 2.0 : 0.5 + fraction / 2.0;
                        int fillW = Math.Max(bounds.Height, (int)(bounds.Width * total));
                        var fill = new Rectangle(0, 0, Math.Min(bounds.Width, fillW), bounds.Height);
                        using (var fillPath = Ui.Rounded(fill, bounds.Height / 2))
                        using (var brush = new System.Drawing.Drawing2D.LinearGradientBrush(fill, Ui.Gold, Ui.FluxHighlight, 0f))
                            g.FillPath(brush, fillPath);
                    }
                    else if (measurePhase == "done")
                    {
                        using (var fillPath = Ui.Rounded(bounds, bounds.Height / 2))
                        using (var brush = new System.Drawing.Drawing2D.LinearGradientBrush(bounds, Ui.Gold, Ui.Success, 0f))
                            g.FillPath(brush, fillPath);
                    }
                }
                // Midpoint marker: quiet pass left, speech pass right.
                using (var brush = new SolidBrush(Ui.Blend(Ui.Spectral, Ui.Void, .3)))
                    g.FillRectangle(brush, panel.Width / 2, 0, 1, panel.Height);
            }

            private void PaintMeasureResults()
            {
                string noiseVerdict = noiseFloorDb < -50 ? "a quiet room — noise suppression can stay light"
                    : noiseFloorDb < -35 ? "a moderate noise floor — the chain's noise suppression will earn its cost"
                    : "a loud room — treat noise suppression as essential and consider treating the room first";
                string speechVerdict = speechLevelDb > -35 && speechLevelDb < -12 ? "a healthy performance level"
                    : speechLevelDb <= -35 ? "quiet — move closer to the microphone or raise input gain"
                    : speechLevelDb >= -6 && speechLevelDb < 0 ? "hot — risk of clipping on loud passages; back off slightly"
                    : speechLevelDb >= 0 ? "clipping territory — lower input gain before anything else"
                    : "within range";
                Color noiseTone = noiseFloorDb < -50 ? Ui.Success : noiseFloorDb < -35 ? Ui.Cyan : Ui.Warning;
                Color speechTone = speechLevelDb > -35 && speechLevelDb < -12 ? Ui.Success :
                    speechLevelDb >= -6 || speechLevelDb <= -35 ? Ui.Warning : Ui.Cyan;
                AddRow(218, 46, "Noise floor  ·  " + noiseFloorDb.ToString("0", CultureInfo.InvariantCulture) + " dB RMS",
                    noiseVerdict, FluxIcon.Wave, noiseTone);
                AddRow(272, 46, "Speech level  ·  " + speechLevelDb.ToString("0", CultureInfo.InvariantCulture) + " dB RMS",
                    speechVerdict, FluxIcon.Microphone, speechTone);
                var pill = new WizardPill { Left = PadX(), Top = Ui.S(388), Width = Cw(), Height = Ui.S(26),
                    Caption = "Meter statistics only — no audio was recorded or kept.",
                    Icon = FluxIcon.Shield, Accent = Ui.Success };
                content.Controls.Add(pill);
            }

            private void BuildFinish()
            {
                string mic = string.IsNullOrEmpty(owner.voiceInputDevice) ? "System default microphone" : DeviceDisplayName(owner.voiceInputs, owner.voiceInputDevice);
                string outp = string.IsNullOrEmpty(owner.voiceOutputDevice) ? "System default output" : DeviceDisplayName(owner.voiceOutputs, owner.voiceOutputDevice);

                int emSize = Ui.S(96);
                var emblem = new WizardEmblem { Left = PadX() + Cw() - emSize, Top = Ui.S(18), Width = emSize, Height = emSize,
                    Icon = FluxIcon.Check, Accent = Ui.Success };
                content.Controls.Add(emblem);
                AddTextPixels("Setup is complete.", 24, 40, Ui.Heading, Ui.Spectral, Cw() - emSize - Ui.S(18));
                AddTextPixels("Devices saved. Complete these two checks before your first show.",
                    72, 44, Ui.Body, Ui.Muted, Cw() - emSize - Ui.S(18));

                int rowY = 132;
                AddRow(rowY, 34, "Microphone", mic, FluxIcon.Microphone, Ui.Cyan);
                rowY += 40;
                AddRow(rowY, 34, "Output", outp, FluxIcon.Route, Ui.Cyan);
                rowY += 40;
                bool measured = noiseFloorDb > -99;
                AddRow(rowY, 34, "Room levels", measured ?
                        "Noise floor " + noiseFloorDb.ToString("0", CultureInfo.InvariantCulture) + " dB · speech " +
                        speechLevelDb.ToString("0", CultureInfo.InvariantCulture) + " dB" :
                        "Not measured — the levels step remains available any time",
                    measured ? FluxIcon.Check : FluxIcon.Info, measured ? Ui.Success : Ui.Muted);

                var sync = new WizardTextPanel { Left = PadX(), Top = Ui.S(262), Width = (Cw() - Ui.S(10)) / 2, Height = Ui.S(132),
                    Heading = "SYNC CLICKS", Accent = Ui.Gold, Icon = FluxIcon.Play,
                    Body = "Setup can’t measure streaming delay. Check sync with the Voice Studio clicks before every show." };
                content.Controls.Add(sync);
                var calib = new WizardTextPanel { Left = PadX() + (Cw() - Ui.S(10)) / 2 + Ui.S(10), Top = Ui.S(262), Width = (Cw() - Ui.S(10)) / 2, Height = Ui.S(132),
                    Heading = "CALIBRATION", Accent = Ui.Cyan, Icon = FluxIcon.Wave,
                    Body = "Measure your voice once and let the acoustic chain tune itself for codec transmission. Import a rehearsal recording or record live in the tuning sheet." };
                content.Controls.Add(calib);
            }

            private static string DeviceDisplayName(VoxtrixHost.DeviceInfo[] devices, string id)
            {
                var found = (devices ?? new VoxtrixHost.DeviceInfo[0]).FirstOrDefault(d => d.Id == id);
                return found == null ? "Selected device" : found.Name;
            }

            // --------------------------------------------- measurement machine

            private void BeginMeasurement()
            {
                if (owner.VoiceConversionRunning())
                {
                    if (measureStatus != null) measureStatus.Text = "Voice conversion is already running — stop it first so the measurement owns the capture path.";
                    return;
                }
                if (owner.VoiceNativeProblem() != null)
                {
                    if (measureStatus != null) measureStatus.Text = "The native host is missing; measurement is impossible. Reinstall the voice add-on.";
                    return;
                }
                try
                {
                    owner.VoiceEnsureHost();
                    owner.voxtrix.Handshake();
                    owner.voxtrix.SetAcoustic(new System.Collections.Generic.Dictionary<string, object> { { "output_mute", true } });
                    owner.voxtrix.StartAudio(false, true, inputId, outputId);
                    engineOwnedByWizard = true;
                    quietSamples.Clear();
                    speechSamples.Clear();
                    measurePhase = "quiet";
                    measurePhaseStart = wizardClock;
                    if (measureButton != null) measureButton.Enabled = false;
                    if (measureStatus != null) measureStatus.Text = "Stay quiet for four seconds — measuring the room's noise floor…";
                    if (measureMeter != null) measureMeter.Invalidate();
                }
                catch (Exception ex)
                {
                    if (measureStatus != null) measureStatus.Text = "Measurement could not start: " + ex.Message;
                    CleanupMeasurement();
                }
            }

            private void CancelMeasurement()
            {
                measurePhase = "idle";
                quietSamples.Clear();
                speechSamples.Clear();
                CleanupMeasurement();
            }

            private void TickMeasure()
            {
                wizardClock += watch.Interval / 1000.0;
                if (measurePhase != "quiet" && measurePhase != "speech") return;
                try { owner.voxtrix.RequestTelemetry(); } catch (Exception) { }
                var t = owner.voiceTelemetry;
                if (t != null && t.InputRmsDb > -99)
                {
                    if (measurePhase == "quiet") quietSamples.Add(t.InputRmsDb);
                    else speechSamples.Add(t.InputRmsDb);
                }
                if (measureMeter != null && !measureMeter.IsDisposed) measureMeter.Invalidate();
                double elapsed = wizardClock - measurePhaseStart;
                if (measurePhase == "quiet" && elapsed >= 4.0)
                {
                    measurePhase = "speech";
                    measurePhaseStart = wizardClock;
                    if (measureStatus != null && !measureStatus.IsDisposed)
                        measureStatus.Text = "Now speak at performance volume for four seconds — counting aloud is fine…";
                }
                else if (measurePhase == "speech" && elapsed >= 4.0)
                {
                    noiseFloorDb = Median(quietSamples, -100);
                    speechLevelDb = Percentile(speechSamples, 0.8, -100);
                    measurePhase = "done";
                    CleanupMeasurement();
                    // Rebuild the page so the verdict rows render; the machine
                    // is idle now, so nothing the rebuild discards was live.
                    if (step == 3 && !IsDisposed) BuildStep();
                }
            }

            private static double Median(System.Collections.Generic.List<double> values, double fallback)
            {
                if (values.Count == 0) return fallback;
                var sorted = values.OrderBy(v => v).ToArray();
                return sorted[sorted.Length / 2];
            }

            private static double Percentile(System.Collections.Generic.List<double> values, double q, double fallback)
            {
                if (values.Count == 0) return fallback;
                var sorted = values.OrderBy(v => v).ToArray();
                return sorted[Math.Min(sorted.Length - 1, (int)(sorted.Length * q))];
            }

            private void CleanupMeasurement()
            {
                if (!engineOwnedByWizard) return;
                engineOwnedByWizard = false;
                try { owner.voxtrix.StopAudio(); } catch (Exception) { }
                try { owner.voxtrix.SetAcoustic(new System.Collections.Generic.Dictionary<string, object> { { "output_mute", false } }); } catch (Exception) { }
            }

            // Harness-visible internals: the wizard logic is validated by
            // driving steps in-process without the modal loop.
            internal int TestStep { get { return step; } }
            internal void TestAdvance() { Advance(); }
            internal void TestSelectDevices(int inputIndex, int outputIndex)
            {
                if (inputBox != null && inputIndex < inputBox.Items.Count)
                {
                    inputBox.SelectedItem = inputBox.Items[inputIndex];
                    inputId = SelectedDeviceId(inputBox, owner.voiceInputs);
                }
                if (outputBox != null && outputIndex < outputBox.Items.Count)
                {
                    outputBox.SelectedItem = outputBox.Items[outputIndex];
                    outputId = SelectedDeviceId(outputBox, owner.voiceOutputs);
                }
            }
            internal static double TestMedian(System.Collections.Generic.List<double> v, double fb) { return Median(v, fb); }
            internal static double TestPercentile(System.Collections.Generic.List<double> v, double q, double fb) { return Percentile(v, q, fb); }
        }

        // Voice-wizard validation: step machine transitions, device-commit
        // persistence, completion flags, and the measurement statistics —
        // everything except the hardware-dependent live capture pass, which
        // honestly cannot be validated without a microphone and a voice.
        private async Task VoiceWizardTest(string resultPath)
        {
            var result = new System.Collections.Generic.Dictionary<string, object>();
            string tempRoot = System.IO.Path.Combine(System.IO.Path.GetTempPath(), "fluxform-vwiz-" + Guid.NewGuid().ToString("N"));
            try
            {
                Environment.SetEnvironmentVariable("FLUXFORM_IDENTITY_STATE_ROOT", tempRoot);
                System.IO.Directory.CreateDirectory(tempRoot);
                testPrefsFile = Path.Combine(tempRoot, "prefs.xml");
                result["harness"] = "voice-wizard-test";

                // Statistics validators first — pure arithmetic, exact answers.
                var sample = new System.Collections.Generic.List<double> { -40, -60, -50, -55, -45 };
                if (FirstVoiceWizard.TestMedian(sample, 0) != -50) throw new InvalidOperationException("Median arithmetic wrong.");
                var empty = new System.Collections.Generic.List<double>();
                if (FirstVoiceWizard.TestMedian(empty, -100) != -100) throw new InvalidOperationException("Median fallback wrong.");
                if (FirstVoiceWizard.TestPercentile(sample, 0.8, 0) != -40) throw new InvalidOperationException("Percentile arithmetic wrong.");
                result["statistics_validated"] = true;

                voiceSetupCompleted = false;
                voiceSetupSkipped = false;
                using (var wizard = new FirstVoiceWizard(this))
                {
                    wizard.Show();
                    await Task.Delay(400);
                    if (wizard.TestStep != 0) throw new InvalidOperationException("Wizard did not start at welcome.");
                    string shotDir = Path.Combine(Path.GetDirectoryName(resultPath), "voice-wizard-shots");
                    Directory.CreateDirectory(shotDir);
                    var steps = new System.Collections.Generic.List<string>();
                    foreach (string stage in new[] { "welcome", "devices", "readiness", "levels", "finish" })
                    {
                        string shot = Path.Combine(shotDir, "wizard-" + stage + ".png");
                        CaptureHandle(wizard.Handle, shot);
                        steps.Add(shot);
                        if (wizard.TestStep == 1) wizard.TestSelectDevices(0, 0);
                        if (wizard.TestStep < 4) wizard.TestAdvance();
                        await Task.Delay(Motion.AnatomicalMs + 80);
                    }
                    result["step_shots"] = steps;
                    wizard.TestAdvance(); // presses Finish on the final step
                    if (!voiceSetupCompleted) throw new InvalidOperationException("Completion flag not set after full walk.");
                    result["step_machine_valid"] = true;
                }
                // Preference round trip: completed state must survive a save.
                Remember();
                string prefs = File.ReadAllText(testPrefsFile);
                if (!prefs.Contains("voice_setup_completed")) throw new InvalidOperationException("Completion flag not persisted.");
                result["completion_persisted"] = true;
                result["status"] = "passed";
            }
            catch (Exception ex)
            {
                result["status"] = "failed";
                result["error"] = ex.ToString();
            }
            try { File.WriteAllText(resultPath, new System.Web.Script.Serialization.JavaScriptSerializer().Serialize(result)); } catch (Exception) { }
            Application.Exit();
            await Task.CompletedTask;
        }
    }
}
