using System;
using System.Collections.Generic;
using System.Drawing;
using System.Drawing.Drawing2D;
using System.Globalization;
using System.IO;
using System.Linq;
using System.Windows.Forms;

namespace Fluxform
{
    // Voice destination (VOXTRIX).  Self-sufficient: reachable with the camera
    // off and with the optional runtime absent.  Shows only the next missing
    // requirement, then the resolved microphone → model → output route with
    // measured level feedback.  Telemetry delivers per-block RMS levels, so
    // the display is a level history and level meters — never a synthesized
    // waveform.  All host calls reuse the existing fail-closed handlers;
    // starting, stopping or navigating here never touches the camera engine.
    internal sealed partial class Portal
    {
        private PrismPanel voiceStudio, voiceTuning, voiceBar;
        private Panel voiceHeader;
        private Label voiceTitle, voiceSubtitle;
        private StatusChip voiceChip, voiceOutputChip;
        private bool voiceLoadTipShown;
        private LevelHistory voiceHistory;
        private PrismMeter voiceMicMeter, voiceOutMeter;
        private Panel voiceRoute, voiceSetup, voiceNext;
        private string voiceNextMessage = "";
        private FluxButton voiceNextAction;
        private FluxDropdown voiceMicBox, voiceModelBox, voiceOutBox;
        private FluxButton voiceSessionButton, voiceTestButton, voiceTuningButton;
        private FluxScrollView voiceTuningScroll;
        private FlowLayoutPanel voiceTuningContent;
        private bool voiceAdvancedOpen;
        private bool voiceRouteLive;
        private string voiceSetupKey;
        private Action voiceNextHandler;
        private const string VoiceBrowseItem = "Choose model file…";

        private void BuildVoiceStudio()
        {
            voiceStudio = new PrismPanel { Seed = 97 };
            Color headerFill = Ui.Blend(Prism.Panel, Ui.Ink, .16);
            voiceHeader = new FluxPanel { BackColor = Prism.Panel };
            voiceHeader.Paint += (s, e) => {
                using (var brush = new SolidBrush(Prism.Panel))
                    e.Graphics.FillRectangle(brush, voiceHeader.ClientRectangle);
                e.Graphics.SmoothingMode = SmoothingMode.AntiAlias;
                using (var path = Ui.Rounded(new Rectangle(0, 0, voiceHeader.Width - 1, voiceHeader.Height - 1), Ui.S(10)))
                {
                    Ui.FillPath(e.Graphics, path, headerFill);
                    Ui.StrokePath(e.Graphics, path, Ui.Blend(Prism.Edge, Ui.Ink, .18), 1);
                }
            };
            voiceTitle = new Label { Text = "Voice studio", Font = Prism.Display, ForeColor = Prism.Text, BackColor = headerFill,
                AutoSize = false, TextAlign = ContentAlignment.MiddleLeft, UseMnemonic = false };
            voiceSubtitle = new Label { Text = "Local real-time voice conversion · independent of the camera", Font = Ui.Small, ForeColor = Prism.Quiet,
                BackColor = headerFill, AutoSize = false, TextAlign = ContentAlignment.MiddleLeft, UseMnemonic = false };
            voiceChip = new StatusChip { BackColor = headerFill, Framed = true, Font = Ui.BodyStrong, AccessibleName = "Voice conversion state" };
            voiceChip.TextChanged += (s, e) => { if (!IsDisposed && IsHandleCreated) BeginInvoke((Action)LayoutVoiceStudio); };
            voiceHeader.Controls.Add(voiceTitle);
            voiceHeader.Controls.Add(voiceSubtitle);
            voiceHeader.Controls.Add(voiceChip);
            voiceHistory = new LevelHistory(150) { BackColor = Ui.Ink };
            voiceMicMeter = new PrismMeter(Ui.Cyan) { Caption = "Microphone", Icon = FluxIcon.Microphone, AccessibleName = "Microphone level" };
            voiceOutMeter = new PrismMeter(Ui.Rupture) { Caption = "Converted voice", Icon = FluxIcon.Wave, AccessibleName = "Converted voice level" };
            hints.SetToolTip(voiceHistory, "Measured RMS level per conversion block (dBFS). A floor line means silence; idle means conversion is stopped.");
            voiceRoute = new FluxPanel { BackColor = Prism.Panel };
            voiceRoute.Paint += VoiceRoutePaint;
            voiceMicBox = new FluxDropdown { AccessibleName = "Microphone" };
            voiceMicBox.SelectionChangeCommitted += (s, e) => {
                var d = voiceMicBox.SelectedItem as VoxtrixHost.DeviceInfo;
                voiceInputDevice = d == null || d.Id.Length == 0 ? null : d.Id;
                Remember();
                RefreshVoiceStudio();
            };
            voiceModelBox = new FluxDropdown { AccessibleName = "Voice model" };
            voiceModelBox.SelectionChangeCommitted += (s, e) => {
                if (Convert.ToString(voiceModelBox.SelectedItem) == VoiceBrowseItem) VoiceBrowseModel();
                RefreshVoiceStudio();
            };
            voiceOutBox = new FluxDropdown { AccessibleName = "Voice output device" };
            voiceOutBox.SelectionChangeCommitted += (s, e) => {
                var d = voiceOutBox.SelectedItem as VoxtrixHost.DeviceInfo;
                voiceOutputDevice = d == null || d.Id.Length == 0 ? null : d.Id;
                Remember();
                RefreshVoiceStudio();
            };
            hints.SetToolTip(voiceMicBox, "The microphone VOXTRIX listens to.");
            hints.SetToolTip(voiceModelBox, "A user-supplied RVC voice model (.pth) you are authorized to use. Models are never bundled.");
            hints.SetToolTip(voiceOutBox, "Where the converted voice goes. Pick a virtual cable input (for example VB-CABLE) and select its other end as the microphone in Discord or OBS.");
            voiceRoute.Controls.Add(voiceMicBox);
            voiceRoute.Controls.Add(voiceModelBox);
            voiceRoute.Controls.Add(voiceOutBox);
            voiceRoute.Resize += (s, e) => LayoutVoiceRoute();

            voiceNext = new FluxPanel { BackColor = Prism.Panel };
            voiceNextAction = new FluxButton { Kind = FluxButtonKind.Outline, BackColor = Prism.Panel, TextAlignCenteredWithIcon = true };
            voiceNextAction.Click += (s, e) => { if (voiceNextHandler != null) voiceNextHandler(); };
            voiceNext.Controls.Add(voiceNextAction);
            voiceNext.Paint += (s, e) => {
                e.Graphics.SmoothingMode = SmoothingMode.AntiAlias;
                using (var path = Ui.Rounded(new Rectangle(0, 0, voiceNext.Width - 1, voiceNext.Height - 1), Ui.S(8)))
                {
                    Ui.FillPath(e.Graphics, path, Ui.Blend(Prism.Panel, Ui.Gold, .05));
                    Ui.StrokePath(e.Graphics, path, Ui.Blend(Prism.Edge, Ui.Gold, .35), 1);
                }
                int icon = Ui.S(19);
                FluxIcons.Draw(e.Graphics, FluxIcon.Info, new Rectangle(Ui.S(16), (voiceNext.Height - icon) / 2, icon, icon), Ui.Gold, Math.Max(1.5f, Ui.S(1.5f)));
                // The message is drawn in the same centered band as the icon so
                // its baseline can never drift from the rounded rect.
                int right = voiceNextAction.Visible ? voiceNextAction.Left - Ui.S(12) : voiceNext.Width - Ui.S(16);
                TextRenderer.DrawText(e.Graphics, voiceNextMessage, Ui.Body,
                    new Rectangle(Ui.S(46), 0, Math.Max(10, right - Ui.S(46)), voiceNext.Height), Prism.Text,
                    TextFormatFlags.VerticalCenter | TextFormatFlags.Left | TextFormatFlags.EndEllipsis | TextFormatFlags.NoPrefix);
            };
            voiceNext.Resize += (s, e) => {
                int bw = Math.Min(Ui.S(190), Math.Max(Ui.S(130), voiceNext.Width / 3));
                voiceNextAction.SetBounds(voiceNext.Width - bw - Ui.S(10), (voiceNext.Height - Ui.S(36)) / 2, bw, Ui.S(36));
            };

            voiceSetup = new FluxPanel { BackColor = Prism.Panel };
            foreach (Control c in new Control[] { voiceHeader, voiceHistory, voiceMicMeter, voiceOutMeter, voiceNext, voiceRoute, voiceSetup })
                voiceStudio.Controls.Add(c);
            voiceStudio.Resize += (s, e) => LayoutVoiceStudio();
            body.Controls.Add(voiceStudio);

            voiceTuning = new PrismPanel { Seed = 101 };
            var tuneTitle = new Label { Text = "Voice tuning", Font = Prism.Display, ForeColor = Prism.Text, BackColor = Prism.Panel,
                Dock = DockStyle.Top, Height = Ui.S(58), Padding = new Padding(Ui.S(16), Ui.S(8), 0, 0), UseMnemonic = false,
                TextAlign = ContentAlignment.MiddleLeft };
            voiceTuningScroll = new FluxScrollView { Dock = DockStyle.Fill, BackColor = Prism.Panel };
            voiceTuningContent = voiceTuningScroll.Content;
            voiceTuningContent.BackColor = Prism.Panel;
            voiceTuningContent.Padding = new Padding(Ui.S(14), Ui.S(4), Ui.S(14), Ui.S(10));
            voiceTuning.Padding = new Padding(Ui.S(2), Ui.S(4), Ui.S(2), Ui.S(6));
            voiceTuning.Controls.Add(voiceTuningScroll);
            voiceTuning.Controls.Add(tuneTitle);
            body.Controls.Add(voiceTuning);

            voiceBar = new PrismPanel { Seed = 103 };
            voiceTestButton = new FluxButton { Text = "Test my voice", Icon = FluxIcon.Play, Kind = FluxButtonKind.Secondary, BackColor = Prism.Panel,
                TextAlignCenteredWithIcon = true, AccessibleName = "Test my voice: monitoring and local A/B recording" };
            voiceTestButton.Click += (s, e) => ShowVoiceTestMenu();
            hints.SetToolTip(voiceTestButton, "Hear yourself on headphones, or record five-second original and converted WAVs locally. Nothing here is sent to the output device.");
            voiceSessionButton = new FluxButton { Text = "Start conversion", Icon = FluxIcon.Play, Kind = FluxButtonKind.Primary, BackColor = Prism.Panel,
                Font = Prism.TabStrong, TextAlignCenteredWithIcon = true, AccessibleName = "Start voice conversion" };
            voiceSessionButton.Click += (s, e) => {
                if (VoiceConversionRunning()) VoiceStopConversion(); else VoiceStartConversion();
                RefreshVoiceStudio();
                RefreshSessionPresentation();
            };
            voiceTuningButton = new FluxButton { Text = "Tuning", Icon = FluxIcon.Refinement, Kind = FluxButtonKind.Secondary, BackColor = Prism.Panel,
                TextAlignCenteredWithIcon = true, Visible = false, AccessibleName = "Show voice tuning" };
            voiceTuningButton.Click += (s, e) => ToggleSheet();
            voiceOutputChip = new StatusChip { BackColor = Prism.Panel, Framed = true, Font = Ui.BodyStrong, AccessibleName = "Voice output state" };
            voiceOutputChip.TextChanged += (s, e) => { if (!IsDisposed && IsHandleCreated) BeginInvoke((Action)LayoutVoiceBar); };
            foreach (Control c in new Control[] { voiceTestButton, voiceSessionButton, voiceTuningButton, voiceOutputChip })
                voiceBar.Controls.Add(c);
            voiceBar.Resize += (s, e) => LayoutVoiceBar();
            body.Controls.Add(voiceBar);
        }

        private void LayoutVoiceStudio()
        {
            if (voiceStudio == null) return;
            int pad = Ui.S(20), w = voiceStudio.Width - pad * 2;
            bool stackedHeader = voiceStudio.Width < Ui.S(650);
            int headerPad = Ui.S(14);
            int headerH = stackedHeader ? Ui.S(86) : Ui.S(56);
            voiceHeader.SetBounds(pad, Ui.S(8), w, headerH);
            int innerW = Math.Max(Ui.S(100), w - headerPad * 2);
            int chipPreferred = voiceChip.PreferredWidthFor(voiceChip.Text) + Ui.S(4);
            int chipLimit = Math.Max(Ui.S(150), innerW - (stackedHeader ? 0 : Ui.S(260)));
            int chipW = Math.Min(Math.Max(Ui.S(170), chipPreferred), Math.Min(Ui.S(390), chipLimit));
            chipW = Math.Min(chipW, innerW);
            if (stackedHeader)
            {
                voiceTitle.SetBounds(headerPad, Ui.S(4), Math.Min(innerW, Ui.S(220)), Ui.S(28));
                voiceSubtitle.SetBounds(headerPad, voiceTitle.Bottom - Ui.S(1), Math.Min(innerW, Ui.S(430)), Ui.S(19));
                voiceChip.SetBounds(headerPad, Ui.S(52), chipW, Ui.S(30));
            }
            else
            {
                voiceChip.SetBounds(voiceHeader.Width - headerPad - chipW, (headerH - Ui.S(32)) / 2, chipW, Ui.S(32));
                int titleW = Math.Max(Ui.S(160), voiceChip.Left - headerPad - Ui.S(12));
                voiceTitle.SetBounds(headerPad, Ui.S(4), Math.Min(titleW, Ui.S(220)), Ui.S(28));
                voiceSubtitle.SetBounds(headerPad, voiceTitle.Bottom - Ui.S(1), Math.Min(titleW, Ui.S(430)), Ui.S(19));
            }
            int y = voiceHeader.Bottom + Ui.S(12);
            bool setup = voiceSetup.Visible;
            if (setup)
            {
                voiceSetup.SetBounds(pad, y, w, Math.Max(Ui.S(80), voiceStudio.Height - y - pad));
                LayoutVoiceSetup();
                return;
            }
            int routeH = Ui.S(106), meterH = Ui.S(36), nextH = voiceNext.Visible ? Ui.S(58) : 0;
            int bottom = voiceStudio.Height - pad;
            voiceRoute.SetBounds(pad, bottom - routeH, w, routeH);
            bottom = voiceRoute.Top - Ui.S(12);
            if (voiceNext.Visible)
            {
                voiceNext.SetBounds(pad, bottom - nextH, w, nextH);
                bottom = voiceNext.Top - Ui.S(12);
            }
            voiceOutMeter.SetBounds(pad, bottom - meterH, w, meterH);
            voiceMicMeter.SetBounds(pad, voiceOutMeter.Top - meterH - Ui.S(4), w, meterH);
            voiceHistory.SetBounds(pad, y, w, Math.Max(Ui.S(60), voiceMicMeter.Top - Ui.S(12) - y));
            LayoutVoiceRoute();
        }

        private void LayoutVoiceRoute()
        {
            if (voiceRoute == null) return;
            int gap = Ui.S(46), col = (voiceRoute.Width - Ui.S(32) - gap * 2) / 3;
            int y = Ui.S(52), h = Ui.S(36);
            voiceMicBox.SetBounds(Ui.S(16), y, col, h);
            voiceModelBox.SetBounds(voiceMicBox.Right + gap, y, col, h);
            voiceOutBox.SetBounds(voiceModelBox.Right + gap, y, col, h);
            voiceRoute.Invalidate();
        }

        private void LayoutVoiceBar()
        {
            if (voiceBar == null) return;
            bool narrow = voiceBar.Width < Ui.S(900);
            int h = voiceBar.Height, pad = Ui.S(16), ch = Ui.S(narrow ? 40 : 44), y = (h - ch) / 2;
            voiceTuningButton.Visible = compactLayout;
            int testW = Ui.S(narrow ? 150 : 180);
            int sessionW = Ui.S(narrow ? 200 : 230);
            int tuneW = compactLayout ? Ui.S(narrow ? 96 : 110) : 0;
            int chipW = Math.Max(Ui.S(170), voiceOutputChip.PreferredWidthFor(voiceOutputChip.Text) + Ui.S(4));
            chipW = Math.Min(chipW, Ui.S(340));
            int leftX = pad + testW + Ui.S(12);
            int rightX = voiceBar.Width - pad - chipW - (compactLayout ? tuneW + Ui.S(12) : 0);
            int available = rightX - Ui.S(12) - leftX;
            if (available < sessionW)
            {
                int reduction = Math.Min(sessionW - available, Math.Max(0, chipW - Ui.S(140)));
                chipW -= reduction;
                rightX = voiceBar.Width - pad - chipW - (compactLayout ? tuneW + Ui.S(12) : 0);
                available = rightX - Ui.S(12) - leftX;
            }
            sessionW = Math.Min(sessionW, Math.Max(Ui.S(110), available));
            int idealX = (voiceBar.Width - sessionW) / 2;
            int sessionX = Math.Max(leftX, Math.Min(idealX, rightX - Ui.S(12) - sessionW));
            voiceTestButton.SetBounds(pad, y, testW, ch);
            voiceSessionButton.SetBounds(sessionX, y, sessionW, ch);
            int chipX = voiceBar.Width - pad - chipW;
            if (compactLayout)
                voiceTuningButton.SetBounds(chipX - Ui.S(12) - tuneW, y, tuneW, ch);
            voiceOutputChip.SetBounds(chipX, (h - Ui.S(30)) / 2, chipW, Ui.S(30));
        }

        private void VoiceRoutePaint(object sender, PaintEventArgs e)
        {
            var g = e.Graphics;
            g.SmoothingMode = SmoothingMode.AntiAlias;
            using (var path = Ui.Rounded(new Rectangle(0, 0, voiceRoute.Width - 1, voiceRoute.Height - 1), Ui.S(10)))
            {
                Ui.FillPath(g, path, Prism.PanelRaised);
                Ui.StrokePath(g, path, Prism.Edge, 1);
            }
            var labels = new[] { "Microphone", "Voice model", "Output" };
            var icons = new[] { FluxIcon.Microphone, FluxIcon.Person, FluxIcon.Wave };
            var boxes = new Control[] { voiceMicBox, voiceModelBox, voiceOutBox };
            bool live = VoiceConversionRunning() && voiceTelemetry != null && voiceTelemetry.NeuralActive && voiceTelemetry.NeuralState == "ready";
            for (int i = 0; i < 3; i++)
            {
                var box = boxes[i];
                int icon = Ui.S(20);
                FluxIcons.Draw(g, icons[i], new Rectangle(box.Left + Ui.S(2), Ui.S(12), icon, icon), Ui.Gold, Math.Max(1.5f, Ui.S(1.5f)));
                TextRenderer.DrawText(g, labels[i], Ui.BodyStrong, new Rectangle(box.Left + icon + Ui.S(10), Ui.S(8), box.Width, Ui.S(28)), Prism.Text,
                    TextFormatFlags.VerticalCenter | TextFormatFlags.Left | TextFormatFlags.NoPrefix);
                if (i < 2)
                {
                    int ax = box.Right + Ui.S(12), ay = box.Top + box.Height / 2, len = Ui.S(22);
                    Color arrow = live ? Ui.Cyan : Ui.GoldDim;
                    using (var pen = new Pen(arrow, Math.Max(1.6f, Ui.S(1.6f))) { EndCap = LineCap.Round, StartCap = LineCap.Round })
                    {
                        g.DrawLine(pen, ax, ay, ax + len, ay);
                        g.DrawLine(pen, ax + len, ay, ax + len - Ui.S(6), ay - Ui.S(5));
                        g.DrawLine(pen, ax + len, ay, ax + len - Ui.S(6), ay + Ui.S(5));
                    }
                }
            }
        }

        // ---------------- setup path ----------------

        // Next missing requirement only, in the order FIRST RESONANCE uses.
        private void VoiceNextRequirement(out string text, out string action, out Action handler)
        {
            text = action = null;
            handler = null;
            if (string.IsNullOrEmpty(voiceModelPath) || !File.Exists(voiceModelPath))
            {
                text = string.IsNullOrEmpty(voiceModelPath) ? "Next: choose a voice model (.pth) you are authorized to use." :
                    "The voice model file is missing: " + Path.GetFileName(voiceModelPath);
                action = "Choose model file…";
                handler = VoiceBrowseModel;
            }
            else if (!voiceDevicesQueried)
            {
                text = voiceQueryingDevices ? "Looking for microphones and outputs…" : "Next: find your microphone and output devices.";
                action = voiceQueryingDevices ? null : "Find audio devices";
                handler = VoiceQueryDevices;
            }
            else if (string.IsNullOrEmpty(voiceOutputDevice))
            {
                text = "Next: choose where the converted voice goes. The system default plays it on your speakers; pick a virtual cable to send it into a call.";
                action = "Choose output";
                handler = () => voiceOutBox.Focus();
            }
            else if (!voiceSynthetic && VoiceDeviceMissing(voiceOutputs, voiceOutputDevice))
            {
                text = "The selected output device is not connected. Reconnect it or choose another output.";
                action = "Find audio devices";
                handler = VoiceQueryDevices;
            }
            else if (!voiceSynthetic && !string.IsNullOrEmpty(voiceInputDevice) && VoiceDeviceMissing(voiceInputs, voiceInputDevice))
            {
                text = "The selected microphone is not connected. Reconnect it or choose another microphone.";
                action = "Find audio devices";
                handler = VoiceQueryDevices;
            }
        }

        private static bool VoiceDeviceMissing(VoxtrixHost.DeviceInfo[] list, string id)
        {
            return list != null && list.Length != 0 && !list.Any(d => d.Id == id);
        }

        private void VoiceBrowseModel()
        {
            using (var dialog = new OpenFileDialog { Filter = "RVC voice model (*.pth)|*.pth|All files (*.*)|*.*",
                Title = "Choose a voice model you are authorized to use", RestoreDirectory = true })
            {
                if (dialog.ShowDialog(this) != DialogResult.OK) return;
                voiceModelPath = dialog.FileName;
                Remember(); Title(); RefreshContextChips();
                SetStatus("Voice model selected — " + Path.GetFileName(voiceModelPath) + (VoiceConversionRunning() ? ". Restart conversion to load it." : "."), false);
            }
            RefreshVoiceStudio();
        }

        private void LayoutVoiceSetup()
        {
            foreach (Control c in voiceSetup.Controls)
                if (c is VoiceSetupSurface) c.SetBounds(0, 0, voiceSetup.Width, voiceSetup.Height);
        }

        private void BuildVoiceSetup(string problem)
        {
            string key = problem ?? "";
            if (key == voiceSetupKey) return;
            voiceSetupKey = key;
            while (voiceSetup.Controls.Count != 0) voiceSetup.Controls[0].Dispose();
            bool absent = !Directory.Exists(VoiceRoot);
            var folder = new FluxButton { Text = "Open FLUXFORM folder", Icon = FluxIcon.External, Kind = FluxButtonKind.Outline, BackColor = Prism.Panel,
                Width = Ui.S(210), Height = Ui.S(40), TextAlignCenteredWithIcon = true };
            folder.Click += (s, e) => {
                try { System.Diagnostics.Process.Start("explorer.exe", "\"" + root.TrimEnd('\\') + "\""); }
                catch (Exception error) { SetStatus("Could not open the folder. " + error.Message, true); }
            };
            hints.SetToolTip(folder, "Extract the matching FLUXFORM-VOXTRIX-Addon-Win64.zip here so the voxtrix folder merges, then choose Check again.");
            var recheck = new FluxButton { Text = "Check again", Icon = FluxIcon.Reset, Kind = FluxButtonKind.Secondary, BackColor = Prism.Panel,
                Width = Ui.S(145), Height = Ui.S(40), TextAlignCenteredWithIcon = true };
            recheck.Click += (s, e) => { voiceSetupKey = null; RefreshVoiceStudio(); };
            var surface = new VoiceSetupSurface(folder, recheck) {
                Problem = problem, AddOnAbsent = absent, VersionText = Version, BackColor = Prism.Panel };
            voiceSetup.Controls.Add(surface);
            LayoutVoiceSetup();
        }

        // ---------------- refresh ----------------

        private void FillDeviceBox(FluxDropdown box, VoxtrixHost.DeviceInfo[] list, string selectedId)
        {
            box.Items.Clear();
            var defaultItem = new VoxtrixHost.DeviceInfo { Id = "", Name = "System default" };
            box.Items.Add(defaultItem);
            object selected = defaultItem;
            foreach (var device in list ?? new VoxtrixHost.DeviceInfo[0])
            {
                box.Items.Add(device);
                if (!string.IsNullOrEmpty(selectedId) && device.Id == selectedId) selected = device;
            }
            if (!string.IsNullOrEmpty(selectedId) && selected == defaultItem)
            {
                // Keep a valid saved selection visible even while its device is
                // unplugged; it is never silently replaced.
                var missing = new VoxtrixHost.DeviceInfo { Id = selectedId, Name = "Not connected (" + Prism.Ellipsize(selectedId, Ui.Small, Ui.S(140)) + ")" };
                box.Items.Add(missing);
                selected = missing;
            }
            box.SelectedItem = selected;
            box.Invalidate();
        }

        private void RefreshVoiceStudio()
        {
            if (voiceStudio == null) return;
            string problem = VoiceRuntimeProblem();
            bool setup = problem != null;
            voiceSetup.Visible = setup;
            foreach (Control c in new Control[] { voiceHistory, voiceMicMeter, voiceOutMeter, voiceRoute })
                c.Visible = !setup;
            if (setup) voiceNext.Visible = false;
            if (setup) BuildVoiceSetup(problem);
            else
            {
                voiceSetupKey = null;
                if (!voiceDevicesQueried && !voiceQueryingDevices) VoiceQueryDevices();
                bool running = VoiceConversionRunning();
                FillDeviceBox(voiceMicBox, voiceInputs, voiceInputDevice);
                FillDeviceBox(voiceOutBox, voiceOutputs, voiceOutputDevice);
                voiceModelBox.Items.Clear();
                bool hasModel = !string.IsNullOrEmpty(voiceModelPath);
                if (hasModel)
                    voiceModelBox.Items.Add(Path.GetFileNameWithoutExtension(voiceModelPath) + (File.Exists(voiceModelPath) ? "" : "  (missing)"));
                voiceModelBox.Items.Add(VoiceBrowseItem);
                voiceModelBox.SelectedItem = voiceModelBox.Items[0];
                voiceMicBox.Enabled = voiceOutBox.Enabled = !running && !voiceSynthetic;
                voiceModelBox.Enabled = !running;
                string next, action;
                Action handler;
                VoiceNextRequirement(out next, out action, out handler);
                voiceNext.Visible = next != null;
                voiceNextMessage = next ?? "";
                voiceNext.Invalidate();
                voiceNextAction.Visible = action != null;
                voiceNextAction.Text = action ?? "";
                voiceNextHandler = handler;
            }
            RebuildVoiceTuning(setup);
            VoiceStudioTelemetry(voiceTelemetry);
            LayoutVoiceStudio();
            LayoutVoiceBar();
        }

        // Mirrors measured telemetry onto the voice surfaces.  Runs on the UI
        // thread from the existing marshalled telemetry callback; audio
        // processing never waits on it.
        private void VoiceStudioTelemetry(VoxtrixHost.Telemetry t)
        {
            if (voiceStudio == null || voiceStudio.IsDisposed) return;
            bool addonReady = VoiceRuntimeProblem() == null;
            bool running = VoiceConversionRunning() && t != null && t.Running;
            bool startedByUs = VoiceConversionRunning();
            string outputName = string.IsNullOrEmpty(voiceOutputDevice) ? "system default output" :
                (voiceOutputs.FirstOrDefault(d => d.Id == voiceOutputDevice) ?? new VoxtrixHost.DeviceInfo { Name = "selected output" }).Name;
            if (running)
            {
                voiceHistory.Push(t.InputRmsDb, t.OutputRmsDb);
                voiceMicMeter.SetLevel(t.InputRmsDb);
                if (t.NeuralActive && t.NeuralState == "ready") voiceOutMeter.SetLevel(t.OutputRmsDb); else voiceOutMeter.Idle();
            }
            else
            {
                voiceHistory.IdleText = !addonReady ? "Voice add-on not installed" : "Conversion stopped — no signal is measured";
                voiceHistory.Idle();
                voiceMicMeter.Idle();
                voiceOutMeter.Idle();
            }
            string chip; PrismTone tone;
            double loadFraction = -1;
            if (!addonReady) { chip = "Add-on not installed"; tone = PrismTone.Warning; }
            else if (t != null && (t.EngineState == "Failed" || !string.IsNullOrEmpty(t.EngineError)) && startedByUs)
            { chip = "Conversion failed — output is silent"; tone = PrismTone.Fault; }
            else if (running && t.NeuralState == "failed") { chip = "Conversion failed — output is silent"; tone = PrismTone.Fault; }
            else if (running && t.NeuralState == "ready") { chip = voiceSynthetic ? "Converting · synthetic test source" : "Conversion active"; tone = PrismTone.Live; }
            else if (running)
            {
                int step = t.NeuralLoadStep, steps = Math.Max(1, t.NeuralLoadSteps);
                chip = step > 0 ? "Loading voice model · step " + step + " of " + steps + " — output is silent" :
                    "Loading voice model — output is silent";
                tone = PrismTone.Busy;
                if (step > 0) loadFraction = Math.Min(1.0, (double)step / steps);
                if (!voiceLoadTipShown && destination == DestVoice && voiceChip.Visible)
                {
                    voiceLoadTipShown = true;
                    ShowFirstTip("voice_model_load", "The first time a voice model loads it can take a while. Output stays silent until the model is ready; the bar under this status shows which stage is running.", voiceChip);
                }
            }
            else if (startedByUs) { chip = "Starting conversion…"; tone = PrismTone.Busy; }
            else { chip = "Conversion stopped"; tone = PrismTone.Idle; }
            voiceChip.Set(chip, tone);
            voiceChip.Progress = loadFraction;

            string outText; PrismTone outTone;
            if (!addonReady) { outText = "Voice output unavailable"; outTone = PrismTone.Idle; }
            else if (running && t.NeuralState == "ready")
            {
                outText = voiceSynthetic ? "Synthetic source · nothing is sent to devices" : "Delivering to " + outputName +
                    (voiceMonitorEnabled ? voiceMonitorMuted ? " · monitoring muted" : " · monitoring on" : "") +
                    (voiceTapBusy ? " · recording locally" : "");
                outTone = voiceSynthetic ? PrismTone.Busy : PrismTone.Live;
            }
            else if (running || startedByUs) { outText = "Output silent until the model is ready"; outTone = PrismTone.Busy; }
            else
            {
                string next, action; Action handler;
                VoiceNextRequirement(out next, out action, out handler);
                outText = next == null ? "Output ready · " + outputName : "Not ready";
                outTone = next == null ? PrismTone.Idle : PrismTone.Warning;
            }
            if (voiceTapBusy) { outText = "Recording a local test clip · " + outText; outTone = PrismTone.Busy; }
            voiceOutputChip.Set(outText, outTone);

            bool canStart = addonReady && !string.IsNullOrEmpty(voiceModelPath) && File.Exists(voiceModelPath);
            voiceSessionButton.Text = startedByUs ? "Stop conversion" : "Start conversion";
            voiceSessionButton.Icon = startedByUs ? FluxIcon.Stop : FluxIcon.Play;
            voiceSessionButton.Kind = startedByUs || !canStart ? FluxButtonKind.Secondary : FluxButtonKind.Primary;
            voiceSessionButton.Enabled = startedByUs || canStart;
            voiceSessionButton.AccessibleName = startedByUs ? "Stop voice conversion" : "Start voice conversion";
            hints.SetToolTip(voiceSessionButton, startedByUs ? "Stops conversion. The output goes silent; the camera is not affected." :
                !addonReady ? "Install the optional voice add-on first." : !canStart ? "Choose a voice model first." :
                "Starts converting your microphone into the selected model on " + outputName + ".");
            voiceSessionButton.Invalidate();
            voiceTestButton.Enabled = addonReady;
            bool routeLive = VoiceConversionRunning() && t != null && t.NeuralActive && t.NeuralState == "ready";
            if (routeLive != voiceRouteLive)
            {
                voiceRouteLive = routeLive;
                voiceRoute.Invalidate();
            }
            if (headerVoice != null)
            {
                bool converting = VoiceConversionRunning();
                if (headerVoice.Visible != (converting && destination != DestVoice)) RefreshSessionPresentation();
            }
        }

        private void ShowVoiceTestMenu()
        {
            var menu = new ContextMenuStrip();
            bool running = VoiceConversionRunning();
            bool realtime = running && !voiceSynthetic;
            var monitor = new ToolStripMenuItem("Hear myself (monitor on headphones)") { Checked = voiceMonitorEnabled, Enabled = !voiceSynthetic,
                ToolTipText = "Plays your converted voice on the monitor device. Use headphones to avoid feedback." };
            monitor.Click += (s, e) => { voiceMonitorEnabled = !voiceMonitorEnabled; VoiceApplyMonitor(); RefreshVoiceStudio(); };
            menu.Items.Add(monitor);
            var monitorDevice = new ToolStripMenuItem("Monitor device");
            var defaultDevice = new ToolStripMenuItem("System default") { Checked = string.IsNullOrEmpty(voiceMonitorDevice) };
            defaultDevice.Click += (s, e) => { voiceMonitorDevice = null; VoiceApplyMonitor(); };
            monitorDevice.DropDownItems.Add(defaultDevice);
            foreach (var device in voiceOutputs)
            {
                var local = device;
                var item = new ToolStripMenuItem(device.ToString()) { Checked = device.Id == voiceMonitorDevice };
                item.Click += (s, e) => { voiceMonitorDevice = local.Id; VoiceApplyMonitor(); };
                monitorDevice.DropDownItems.Add(item);
            }
            menu.Items.Add(monitorDevice);
            var monitorMute = new ToolStripMenuItem("Mute monitoring") { Checked = voiceMonitorMuted,
                Enabled = !voiceSynthetic && voiceMonitorEnabled,
                ToolTipText = "Silences the monitor output without disabling monitoring or restarting its stream." };
            monitorMute.Click += (s, e) => { voiceMonitorMuted = !voiceMonitorMuted; VoiceApplyMonitor(); RefreshVoiceStudio(); };
            menu.Items.Add(monitorMute);
            menu.Items.Add(new ToolStripSeparator());
            var raw = new ToolStripMenuItem("Record 5 s of my original voice") { Enabled = realtime && !voiceTapBusy,
                ToolTipText = realtime ? "Saved locally under recordings; never sent to the output." : "Start realtime conversion first." };
            raw.Click += (s, e) => { VoiceStartTap("raw", "Original comparison capture"); RefreshVoiceStudio(); };
            menu.Items.Add(raw);
            var converted = new ToolStripMenuItem("Record 5 s of the converted voice") { Enabled = realtime && !voiceTapBusy,
                ToolTipText = realtime ? "Records exactly what the output device receives, saved locally." : "Start realtime conversion first." };
            converted.Click += (s, e) => { VoiceStartTap("endpoint", "Converted endpoint capture"); RefreshVoiceStudio(); };
            menu.Items.Add(converted);
            var cancel = new ToolStripMenuItem("Cancel recording") { Enabled = voiceTapBusy };
            cancel.Click += (s, e) => VoiceCancelTap();
            menu.Items.Add(cancel);
            var folder = new ToolStripMenuItem("Open recordings folder");
            folder.Click += (s, e) => {
                try { string dir = Path.Combine(root, "recordings"); Directory.CreateDirectory(dir); System.Diagnostics.Process.Start("explorer.exe", "\"" + dir + "\""); }
                catch (Exception error) { SetStatus("Could not open the recordings folder. " + error.Message, true); }
            };
            menu.Items.Add(folder);
            Ui.StyleMenu(menu);
            menu.Closed += (s, e) => BeginInvoke(new Action(() => { menu.Dispose(); if (!voiceTestButton.IsDisposed) voiceTestButton.Focus(); }));
            menu.Show(voiceTestButton, new Point(0, -menu.PreferredSize.Height - Ui.S(4)));
        }

        // ---------------- tuning ----------------

        private int TuningWidth { get { return Math.Max(Ui.S(220), voiceTuningScroll.ContentWidth - voiceTuningContent.Padding.Horizontal - Ui.S(4)); } }

        private PrecisionControl VoiceParam(string key, string label, double min, double max, double value, double neutral, int precision,
            string description, Action<double> commit, bool restartOnly)
        {
            var control = new PrecisionControl(key, label, min, max, value, neutral, precision, description) {
                Width = TuningWidth, Margin = new Padding(0, 0, 0, Ui.S(2)) };
            control.ValueCommitted += (k, number) => commit(number);
            if (restartOnly) voiceRestartControls.Add(control);
            voiceTuningContent.Controls.Add(control);
            return control;
        }

        private void VoiceTuningHeading(string text)
        {
            voiceTuningContent.Controls.Add(new Label { Text = text, Font = Ui.Subhead, ForeColor = Ui.Gold, BackColor = Prism.Panel,
                AutoSize = false, Width = TuningWidth, Height = Ui.S(30), UseMnemonic = false, Margin = new Padding(0, Ui.S(10), 0, Ui.S(2)),
                TextAlign = ContentAlignment.BottomLeft });
        }

        private void VoiceTuningToggle(string label, string detail, bool value, Action<bool> change, bool enabled)
        {
            var row = new Panel { Width = TuningWidth, Height = Ui.S(74), BackColor = Prism.Panel, Margin = new Padding(0, 0, 0, Ui.S(4)) };
            var text = new Label { Text = label, Font = Ui.Body, ForeColor = Prism.Text, BackColor = Prism.Panel, UseMnemonic = false,
                AutoSize = false, Left = 0, Top = Ui.S(6), Height = Ui.S(22), Width = row.Width - Ui.S(56) };
            var sub = new Label { Text = detail, Font = Ui.Small, ForeColor = Ui.Muted, BackColor = Prism.Panel, UseMnemonic = false,
                AutoSize = false, Left = 0, Top = Ui.S(29), Height = Ui.S(40), Width = row.Width - Ui.S(56), AutoEllipsis = true };
            var toggle = new FluxToggle { Checked = value, BackColor = Prism.Panel, AccessibleName = label, Enabled = enabled };
            toggle.Size = new Size(Ui.S(36), Ui.S(20));
            toggle.Location = new Point(row.Width - toggle.Width - Ui.S(4), Ui.S(10));
            toggle.CheckedChanged += (s, e) => change(toggle.Checked);
            hints.SetToolTip(toggle, detail);
            row.Controls.Add(text);
            row.Controls.Add(sub);
            row.Controls.Add(toggle);
            voiceTuningContent.Controls.Add(row);
        }

        private void RebuildVoiceTuning(bool setup)
        {
            int scroll = 0;
            voiceTuningContent.SuspendLayout();
            while (voiceTuningContent.Controls.Count != 0) voiceTuningContent.Controls[0].Dispose();
            voiceRestartControls.Clear();
            voiceDeviceControls.Clear();
            if (setup)
            {
                voiceTuningContent.Controls.Add(new Label { Text = "Tuning appears once the voice add-on is installed.", Font = Ui.Body,
                    ForeColor = Ui.Muted, BackColor = Prism.Panel, AutoSize = false, Width = TuningWidth, Height = Ui.S(48), UseMnemonic = false });
                voiceTuningContent.ResumeLayout(true);
                return;
            }
            bool running = VoiceConversionRunning();
            voiceUpdatingControls = true;
            VoiceParam("voice_pitch", "Pitch (semitones)", -24, 24, voicePitch, 0, 1,
                "Shifts your pitch in semitones. Applies at the next block without restarting.", v => { voicePitch = v; VoiceApplyLive(); }, false);
            VoiceParam("voice_formant", "Formant shift", -4, 4, voiceFormant, 0, 1,
                "Changes timbre (vocal tract size) without changing pitch. Applies live.", v => { voiceFormant = v; VoiceApplyLive(); }, false);
            VoiceParam("voice_index_rate", "Retrieval influence", 0, 1, voiceIndexRate, 0, 2,
                "How strongly the optional index file shapes timbre. 0 disables retrieval (fastest). Needs an index file in Advanced.",
                v => { voiceIndexRate = v; VoiceApplyLive(); }, false);
            VoiceParam("voice_rms_mix", "Loudness preservation", 0, 1, voiceRmsMix, 0.5, 2,
                "0 follows the converted voice's loudness; higher values keep more of your own dynamics. Applies live.",
                v => { voiceRmsMix = v; VoiceApplyLive(); }, false);
            voiceUpdatingControls = false;
            VoiceTuningToggle("Noise suppression", "Removes steady background noise before conversion. Applies live.",
                voiceNoiseSuppress, v => { voiceNoiseSuppress = v; VoiceApplyLive(); }, true);
            VoiceTuningToggle("Echo cancellation", "Only needed when speakers play near the mic. Realtime mode.",
                voiceEchoCancel, v => { voiceEchoCancel = v; VoiceApplyLive(); }, true);
            VoiceTuningToggle("Hear myself (monitoring)", "Plays your converted voice on the monitor output. Use headphones to avoid feedback. Applies live; realtime mode only.",
                voiceMonitorEnabled, v => { voiceMonitorEnabled = v; VoiceApplyMonitor(); RebuildVoiceTuning(false); }, !voiceSynthetic);
            VoiceTuningToggle("Mute monitoring", "Silences the monitor output while monitoring stays on, so it unmutes without restarting the stream.",
                voiceMonitorMuted, v => { voiceMonitorMuted = v; VoiceApplyMonitor(); }, voiceMonitorEnabled && !voiceSynthetic);

            var advanced = new FluxButton { Text = "Advanced settings", Icon = voiceAdvancedOpen ? FluxIcon.ChevronDown : FluxIcon.ChevronRight,
                Kind = FluxButtonKind.Secondary, BackColor = Prism.Panel, Width = TuningWidth, Height = Ui.S(44), Margin = new Padding(0, Ui.S(10), 0, Ui.S(4)),
                AccessibleName = voiceAdvancedOpen ? "Collapse advanced voice settings" : "Expand advanced voice settings" };
            advanced.Click += (s, e) => { voiceAdvancedOpen = !voiceAdvancedOpen; RebuildVoiceTuning(false); };
            hints.SetToolTip(advanced, "Latency and quality geometry, voice/video sync, retrieval index, monitor level, test source and diagnostics.");
            voiceTuningContent.Controls.Add(advanced);
            if (voiceAdvancedOpen) DrawVoiceAdvanced(running);
            voiceTuningContent.ResumeLayout(true);
            UpdateVoiceInteractivity(running);
            voiceTuningScroll.ScrollTo(scroll);
        }

        private void DrawVoiceAdvanced(bool running)
        {
            VoiceTuningHeading("Latency and quality  ·  applies on (re)start");
            var presets = new FlowLayoutPanel { Width = TuningWidth, Height = Ui.S(40), BackColor = Prism.Panel, WrapContents = false, Margin = new Padding(0, 0, 0, Ui.S(4)) };
            Action<string, double, double, double, int> preset = (label, blk, cf, extra, latency) => {
                var b = new FluxButton { Text = label, Kind = FluxButtonKind.Secondary, BackColor = Prism.Panel, Font = Ui.ButtonSmall,
                    Width = (TuningWidth - Ui.S(12)) / 3, Height = Ui.S(34), Margin = new Padding(0, 0, Ui.S(4), 0) };
                b.Click += (s, e) => {
                    voiceBlockMs = blk; voiceCrossfadeMs = cf; voiceExtraMs = extra; voiceLatencyBlocks = latency;
                    Remember(); Title();
                    SetStatus("Voice preset “" + label + "” takes effect when conversion (re)starts.", false);
                    RebuildVoiceTuning(false);
                };
                voiceRestartControls.Add(b);
                presets.Controls.Add(b);
            };
            preset("Low latency", 60, 40, 250, 1);
            preset("Balanced", 130, 80, 1000, 2);
            preset("High quality", 170, 100, 2750, 2);
            voiceTuningContent.Controls.Add(presets);
            voiceUpdatingControls = true;
            VoiceParam("voice_block_ms", "Block length (ms)", 40, 250, voiceBlockMs, 130, 0,
                "Main latency driver; the engine rounds to 10 ms frames. Smaller is faster but thinner.", v => { voiceBlockMs = v; Remember(); Title(); }, true);
            VoiceParam("voice_crossfade_ms", "Crossfade (ms)", 20, 120, voiceCrossfadeMs, 80, 0,
                "Smooths joins between blocks.", v => { voiceCrossfadeMs = v; Remember(); Title(); }, true);
            VoiceParam("voice_extra_ms", "Extra context (ms)", 250, 4000, voiceExtraMs, 2000, 0,
                "Past audio the model sees per block. Larger improves timbre but costs GPU time.", v => { voiceExtraMs = v; Remember(); Title(); }, true);
            VoiceParam("voice_latency_blocks", "Output prebuffer (blocks)", 1, 4, voiceLatencyBlocks, 2, 0,
                "Silence buffered ahead of output to absorb inference time.", v => { voiceLatencyBlocks = (int)Math.Round(v); Remember(); Title(); }, true);
            VoiceTuningHeading("Voice and video sync  ·  live");
            VoiceParam("voice_output_delay_ms", "Voice delay (ms)", 0, 2000, voiceOutputDelayMs, 0, 0,
                "Delays the converted voice so it lines up with the transformed video. Monitoring stays immediate.",
                v => { voiceOutputDelayMs = v; VoiceApplyLive(); }, false);
            VoiceParam("video_delay_ms", "Clean output video delay (ms)", 0, 5000, CleanOutputHost.VideoDelayMs, 0, 0,
                "Delays only the clean output video when the voice path is slower. Memory use grows with delay.",
                v => { CleanOutputHost.VideoDelayMs = (int)Math.Round(v); Remember(); }, false);
            VoiceParam("voice_monitor_gain", "Monitor level (dB)", -40, 0, voiceMonitorGainDb, -12, 0,
                "Volume of Hear myself. Keep it low to avoid feedback.", v => { voiceMonitorGainDb = v; VoiceApplyMonitor(); }, false);
            voiceUpdatingControls = false;
            var sync = new FlowLayoutPanel { Width = TuningWidth, Height = Ui.S(40), BackColor = Prism.Panel, WrapContents = false };
            var clicks = new FluxButton { Text = "Sync-test clicks", Kind = FluxButtonKind.Secondary, BackColor = Prism.Panel, Width = Ui.S(150), Height = Ui.S(34) };
            clicks.Click += (s, e) => {
                try { lock (voiceHostLock) { VoiceEnsureHost(); voxtrix.SyncClick(true); } SetStatus("Sync clicks: one burst per second through the voice output.", false); }
                catch (Exception error) { SetStatus("Sync clicks unavailable. " + error.Message, true); }
            };
            var stopClicks = new FluxButton { Text = "Stop clicks", Kind = FluxButtonKind.Ghost, BackColor = Prism.Panel, Width = Ui.S(110), Height = Ui.S(34) };
            stopClicks.Click += (s, e) => { try { lock (voiceHostLock) { if (voxtrix != null && voxtrix.IsRunning) voxtrix.SyncClick(false); } } catch (Exception) { } };
            sync.Controls.Add(clicks);
            sync.Controls.Add(stopClicks);
            voiceTuningContent.Controls.Add(sync);

            VoiceTuningHeading("Retrieval index (optional)");
            var index = new FlowLayoutPanel { Width = TuningWidth, Height = Ui.S(40), BackColor = Prism.Panel, WrapContents = false };
            var choose = new FluxButton { Text = string.IsNullOrEmpty(voiceIndexPath) ? "Choose index…" : Path.GetFileName(voiceIndexPath),
                Kind = FluxButtonKind.Secondary, BackColor = Prism.Panel, Width = TuningWidth - Ui.S(100), Height = Ui.S(34) };
            choose.Click += (s, e) => {
                using (var dialog = new OpenFileDialog { Filter = "Retrieval index (*.index)|*.index|All files (*.*)|*.*", Title = "Choose a retrieval index (optional)" })
                    if (dialog.ShowDialog(this) == DialogResult.OK) { voiceIndexPath = dialog.FileName; Remember(); Title(); RebuildVoiceTuning(false); }
            };
            var clear = new FluxButton { Text = "Clear", Kind = FluxButtonKind.Ghost, BackColor = Prism.Panel, Width = Ui.S(90), Height = Ui.S(34),
                Enabled = !string.IsNullOrEmpty(voiceIndexPath) };
            clear.Click += (s, e) => { voiceIndexPath = null; Remember(); Title(); RebuildVoiceTuning(false); };
            voiceRestartControls.Add(choose);
            voiceRestartControls.Add(clear);
            index.Controls.Add(choose);
            index.Controls.Add(clear);
            voiceTuningContent.Controls.Add(index);

            VoiceTuningHeading("Test source");
            VoiceTuningToggle("Synthetic test source", "Feeds a generated tone through conversion. Uses no microphone and plays nothing.",
                voiceSynthetic, v => { voiceSynthetic = v; Remember(); RefreshVoiceStudio(); }, !running);
            VoiceTuningHeading("Diagnostics");
            voiceStateValue = VoiceDiagLabel("Voice engine idle.");
            voiceNeuralValue = VoiceDiagLabel("Conversion inactive.");
            voicePerfValue = VoiceDiagLabel("—");
            voiceHealthValue = VoiceDiagLabel("—");
            var refresh = new FluxButton { Text = voiceDevicesQueried ? "Refresh audio devices" : "Find audio devices", Kind = FluxButtonKind.Secondary,
                BackColor = Prism.Panel, Width = TuningWidth, Height = Ui.S(36), Enabled = !running };
            refresh.Click += (s, e) => VoiceQueryDevices();
            voiceTuningContent.Controls.Add(refresh);
            VoiceRefreshTelemetry();
        }

        private Label VoiceDiagLabel(string text)
        {
            var label = new Label { Text = text, Font = Ui.Small, ForeColor = Ui.Muted, BackColor = Prism.Panel, AutoSize = false,
                Width = TuningWidth, Height = Ui.S(36), UseMnemonic = false, Margin = new Padding(0, 0, 0, Ui.S(2)) };
            voiceTuningContent.Controls.Add(label);
            return label;
        }
    }

    internal sealed class VoiceSetupSurface : Control
    {
        private readonly FluxButton folderButton, recheckButton;
        public string Problem = "";
        public bool AddOnAbsent = true;
        public string VersionText = "";

        public VoiceSetupSurface(FluxButton folder, FluxButton recheck)
        {
            SetStyle(ControlStyles.UserPaint | ControlStyles.AllPaintingInWmPaint |
                ControlStyles.OptimizedDoubleBuffer | ControlStyles.ResizeRedraw, true);
            BackColor = Prism.Panel;
            AccessibleRole = AccessibleRole.Pane;
            AccessibleName = "Voice add-on installation guidance";
            folderButton = folder;
            recheckButton = recheck;
            Controls.Add(folderButton);
            Controls.Add(recheckButton);
        }

        protected override void OnLayout(LayoutEventArgs e)
        {
            base.OnLayout(e);
            LayoutButtons();
        }

        protected override void OnResize(EventArgs e)
        {
            base.OnResize(e);
            Invalidate();
        }

        private void Regions(out Rectangle hero, out Rectangle steps)
        {
            int pad = Ui.S(16), gap = Ui.S(16);
            int width = Math.Max(10, Width - pad * 2), height = Math.Max(10, Height - pad * 2);
            bool stack = width < Ui.S(540);
            if (!stack)
            {
                int heroW = Math.Max(Ui.S(300), width * 57 / 100);
                heroW = Math.Min(heroW, width - Ui.S(250) - gap);
                if (heroW < Ui.S(220)) heroW = Math.Max(Ui.S(180), width / 2);
                hero = new Rectangle(pad, pad, heroW, height);
                steps = new Rectangle(hero.Right + gap, pad, Math.Max(10, width - heroW - gap), height);
            }
            else
            {
                int heroH = Math.Max(Ui.S(190), height * 56 / 100);
                heroH = Math.Min(heroH, height - Ui.S(120) - gap);
                if (heroH < Ui.S(130)) heroH = Math.Max(Ui.S(100), height / 2);
                hero = new Rectangle(pad, pad, width, heroH);
                steps = new Rectangle(pad, hero.Bottom + gap, width, Math.Max(10, height - heroH - gap));
            }
        }

        private void LayoutButtons()
        {
            if (folderButton == null || recheckButton == null) return;
            Rectangle hero, steps;
            Regions(out hero, out steps);
            int pad = Ui.S(22), gap = Ui.S(10), buttonH = Ui.S(40);
            int available = Math.Max(Ui.S(120), hero.Width - pad * 2);
            int folderW = Math.Min(Ui.S(210), Math.Max(Ui.S(150), hero.Width * 42 / 100));
            int recheckW = Math.Min(Ui.S(145), Math.Max(Ui.S(105), hero.Width * 28 / 100));
            if (folderW + recheckW + gap > available)
            {
                folderW = Math.Max(Ui.S(125), available * 59 / 100);
                recheckW = Math.Max(Ui.S(88), available - folderW - gap);
            }
            int y = hero.Bottom - pad - buttonH;
            folderButton.SetBounds(hero.X + pad, y, folderW, buttonH);
            recheckButton.SetBounds(folderButton.Right + gap, y, recheckW, buttonH);
        }

        private static int MeasureHeight(Graphics g, string text, Font font, int width, int minimum)
        {
            if (string.IsNullOrEmpty(text)) return 0;
            Size measured = TextRenderer.MeasureText(g, text, font, new Size(Math.Max(20, width), 2000),
                TextFormatFlags.WordBreak | TextFormatFlags.NoPrefix);
            return Math.Max(minimum, measured.Height);
        }

        private static void PaintCard(Graphics g, Rectangle bounds, Color accent)
        {
            if (bounds.Width < 8 || bounds.Height < 8) return;
            Materials.PaintGlow(g, bounds, accent, 11, .88, .04, .54, .46);
            using (var path = Ui.Rounded(bounds, Ui.S(14)))
            {
                using (var brush = new LinearGradientBrush(bounds,
                    Ui.Blend(Prism.PanelRaised, accent, .045), Ui.Blend(Prism.Panel, Ui.Ink, .10), 90f))
                    g.FillPath(brush, path);
                Ui.StrokePath(g, path, Ui.Blend(Prism.Edge, accent, .18), 1.1f);
            }
            int lineW = Math.Min(Ui.S(150), Math.Max(Ui.S(44), bounds.Width / 3));
            using (var brush = new LinearGradientBrush(new Rectangle(bounds.X + (bounds.Width - lineW) / 2, bounds.Y, lineW, 2),
                Color.FromArgb(0, accent), Color.FromArgb(0, accent), 0f))
            {
                brush.InterpolationColors = new ColorBlend(3) {
                    Colors = new[] { Color.FromArgb(0, accent), Color.FromArgb(145, accent), Color.FromArgb(0, accent) },
                    Positions = new[] { 0f, .5f, 1f } };
                g.FillRectangle(brush, bounds.X + (bounds.Width - lineW) / 2, bounds.Y, lineW, 1);
            }
        }

        private static void PaintEmblem(Graphics g, Rectangle bounds, int size, int centerY)
        {
            int cx = bounds.Right - Ui.S(22) - size / 2;
            int cy = centerY;
            var state = g.Save();
            g.SetClip(bounds);
            for (int ring = 0; ring < 3; ring++)
            {
                int diameter = size + ring * Ui.S(22);
                using (var pen = new Pen(Color.FromArgb(22 + ring * 9, Ui.Corruption), Math.Max(1f, Ui.S(1f))))
                    g.DrawEllipse(pen, cx - diameter / 2, cy - diameter / 2, diameter, diameter);
            }
            using (var pen = new Pen(Color.FromArgb(72, Ui.Gold), Math.Max(1.2f, Ui.S(1.2f))))
            {
                int arc = size + Ui.S(10);
                g.DrawArc(pen, cx - arc / 2, cy - arc / 2, arc, arc, -54, 108);
                g.DrawArc(pen, cx - arc / 2, cy - arc / 2, arc, arc, 126, 108);
            }
            int core = Math.Max(Ui.S(54), size * 58 / 100);
            var emblem = new Rectangle(cx - core / 2, cy - core / 2, core, core);
            using (var path = Ui.CutPanel(emblem, Ui.S(11)))
            {
                Materials.PaintScarGlassFill(g, path, emblem, false);
                Ui.StrokePath(g, path, Ui.Blend(Ui.Structure, Ui.Gold, .42), 1.1f);
            }
            int icon = Math.Max(Ui.S(24), core * 42 / 100);
            FluxIcons.Draw(g, FluxIcon.Voice, new Rectangle(cx - icon / 2, cy - icon / 2, icon, icon), Ui.Gold, Math.Max(1.7f, Ui.S(1.8f)));
            using (var brush = new SolidBrush(Ui.Gold))
            {
                g.FillEllipse(brush, cx - Ui.S(2), cy - size / 2 - Ui.S(12), Ui.S(4), Ui.S(4));
                g.FillEllipse(brush, cx - Ui.S(2), cy + size / 2 + Ui.S(8), Ui.S(4), Ui.S(4));
            }
            g.Restore(state);
        }

        private string DetectedState()
        {
            if (!AddOnAbsent) return Problem ?? "";
            if (!string.IsNullOrEmpty(Problem) && Problem.IndexOf("FLUXFORM_VOXTRIX_ROOT", StringComparison.OrdinalIgnoreCase) >= 0)
                return Problem;
            return "No optional VOXTRIX runtime was found in this FLUXFORM installation.";
        }

        private static int PaintFeature(Graphics g, Rectangle bounds, FluxIcon icon, string title, string detail)
        {
            int iconSize = Ui.S(18);
            FluxIcons.Draw(g, icon, new Rectangle(bounds.X, bounds.Y + Ui.S(2), iconSize, iconSize), Ui.Gold, Math.Max(1.4f, Ui.S(1.5f)));
            int x = bounds.X + iconSize + Ui.S(10), width = Math.Max(20, bounds.Width - iconSize - Ui.S(10));
            TextRenderer.DrawText(g, title, Ui.SmallStrong, new Rectangle(x, bounds.Y, width, Ui.S(17)), Prism.Text,
                TextFormatFlags.Left | TextFormatFlags.VerticalCenter | TextFormatFlags.NoPrefix | TextFormatFlags.EndEllipsis);
            int detailH = MeasureHeight(g, detail, Ui.Small, width, Ui.S(14));
            TextRenderer.DrawText(g, detail, Ui.Small, new Rectangle(x, bounds.Y + Ui.S(18), width, detailH), Ui.Muted,
                TextFormatFlags.Left | TextFormatFlags.WordBreak | TextFormatFlags.NoPrefix);
            return Ui.S(18) + detailH;
        }

        private void PaintHero(Graphics g, Rectangle bounds)
        {
            PaintCard(g, bounds, Ui.Gold);
            int pad = Ui.S(22);
            int emblemSize = Math.Max(Ui.S(92), Math.Min(Ui.S(164), bounds.Width * 31 / 100));
            int textX = bounds.X + pad;
            int textW = Math.Max(Ui.S(130), bounds.Width - pad * 2 - emblemSize - Ui.S(14));
            int contentBottom = bounds.Bottom - pad - Ui.S(40) - Ui.S(14);
            int y = bounds.Y + pad;
            DisplayText.Draw(g, "VOXTRIX ADD-ON", Ui.Section, new Rectangle(textX, y, bounds.Width - pad * 2, Ui.S(18)), Ui.Gold, Ui.S(2), false);
            y += Ui.S(25);
            string title = AddOnAbsent ? "Voice conversion, when you're ready" : "VOXTRIX needs a clean reinstall";
            int titleW = bounds.Width - pad * 2;
            int titleH = MeasureHeight(g, title, Ui.Heading, titleW, Ui.S(24));
            TextRenderer.DrawText(g, title, Ui.Heading, new Rectangle(textX, y, titleW, titleH), Ui.Spectral,
                TextFormatFlags.Left | TextFormatFlags.WordBreak | TextFormatFlags.NoPrefix);
            y += titleH + Ui.S(8);
            string detail = AddOnAbsent
                ? "Install the optional add-on to convert your voice locally in real time. Voice models remain user-supplied, and FLUXFORM never requires a cloud account."
                : "The voice runtime is present but incomplete or incompatible. Reinstall the matching add-on archive to restore the local conversion chain.";
            int detailH = MeasureHeight(g, detail, Ui.Body, textW, Ui.S(34));
            TextRenderer.DrawText(g, detail, Ui.Body, new Rectangle(textX, y, textW, detailH), Ui.Muted,
                TextFormatFlags.Left | TextFormatFlags.WordBreak | TextFormatFlags.NoPrefix);
            y += detailH + Ui.S(12);
            int stateH = Math.Min(Ui.S(76), Math.Max(Ui.S(50), MeasureHeight(g, DetectedState(), Ui.Small, textW - Ui.S(24), Ui.S(16)) + Ui.S(30)));
            if (y + stateH <= contentBottom)
            {
                var stateBox = new Rectangle(textX, y, textW, stateH);
                using (var path = Ui.Rounded(stateBox, Ui.S(8)))
                {
                    Ui.FillPath(g, path, Ui.Blend(Prism.PanelRaised, AddOnAbsent ? Ui.Gold : Ui.Warning, .055));
                    Ui.StrokePath(g, path, Ui.Blend(Prism.Edge, AddOnAbsent ? Ui.Gold : Ui.Warning, .28), 1);
                }
                TextRenderer.DrawText(g, "DETECTED STATE", Ui.Section, new Rectangle(stateBox.X + Ui.S(12), stateBox.Y + Ui.S(7), stateBox.Width - Ui.S(24), Ui.S(14)),
                    Ui.Gold, TextFormatFlags.Left | TextFormatFlags.VerticalCenter | TextFormatFlags.NoPrefix);
                TextRenderer.DrawText(g, DetectedState(), Ui.Small, new Rectangle(stateBox.X + Ui.S(12), stateBox.Y + Ui.S(24), stateBox.Width - Ui.S(24), stateBox.Height - Ui.S(30)),
                    Ui.Muted, TextFormatFlags.Left | TextFormatFlags.WordBreak | TextFormatFlags.NoPrefix | TextFormatFlags.EndEllipsis);
                y = stateBox.Bottom + Ui.S(12);
            }
            if (y + Ui.S(54) <= contentBottom)
            {
                int used = PaintFeature(g, new Rectangle(textX, y, textW, Ui.S(48)), FluxIcon.Route,
                    "Local voice chain", "Conversion is designed to run inside this portable installation.");
                y += used + Ui.S(7);
                if (y + Ui.S(34) <= contentBottom)
                    PaintFeature(g, new Rectangle(textX, y, textW, Ui.S(40)), FluxIcon.Studio,
                        "Video stays independent", "Video tools keep working without voice.");
            }
            int emblemCenter = bounds.Y + pad + Math.Max(Ui.S(70), (contentBottom - bounds.Y - pad) * 47 / 100);
            PaintEmblem(g, bounds, emblemSize, emblemCenter);
        }

        private static void PaintStep(Graphics g, Rectangle bounds, int number, string title, string detail)
        {
            using (var path = Ui.Rounded(bounds, Ui.S(8)))
            {
                Ui.FillPath(g, path, Ui.Blend(Prism.PanelRaised, Ui.Corruption, .035));
                Ui.StrokePath(g, path, Ui.Blend(Prism.Edge, Ui.Corruption, .12), 1);
            }
            int badge = Ui.S(29);
            var badgeRect = new Rectangle(bounds.X + Ui.S(10), bounds.Y + (bounds.Height - badge) / 2, badge, badge);
            using (var path = Ui.CutPanel(badgeRect, Ui.S(6)))
            {
                Ui.FillPath(g, path, Ui.Blend(Ui.ScarDeep, Ui.Gold, .16));
                Ui.StrokePath(g, path, Ui.Blend(Ui.GoldDim, Ui.Gold, .35), 1);
            }
            TextRenderer.DrawText(g, number.ToString(CultureInfo.InvariantCulture), Ui.SmallStrong, badgeRect, Ui.Gold,
                TextFormatFlags.HorizontalCenter | TextFormatFlags.VerticalCenter | TextFormatFlags.NoPrefix);
            int x = badgeRect.Right + Ui.S(12), width = Math.Max(20, bounds.Width - (x - bounds.X) - Ui.S(10));
            TextRenderer.DrawText(g, title, Ui.Subhead, new Rectangle(x, bounds.Y + Ui.S(6), width, Ui.S(18)), Prism.Text,
                TextFormatFlags.Left | TextFormatFlags.VerticalCenter | TextFormatFlags.NoPrefix | TextFormatFlags.EndEllipsis);
            TextRenderer.DrawText(g, detail, Ui.Small, new Rectangle(x, bounds.Y + Ui.S(25), width, Math.Max(Ui.S(12), bounds.Height - Ui.S(30))), Ui.Muted,
                TextFormatFlags.Left | TextFormatFlags.WordBreak | TextFormatFlags.NoPrefix | TextFormatFlags.EndEllipsis);
        }

        private void PaintSteps(Graphics g, Rectangle bounds)
        {
            PaintCard(g, bounds, Ui.Corruption);
            int pad = Ui.S(20);
            int x = bounds.X + pad, width = Math.Max(40, bounds.Width - pad * 2);
            int y = bounds.Y + pad;
            DisplayText.Draw(g, "INSTALLATION PATH", Ui.Section, new Rectangle(x, y, width, Ui.S(17)), Ui.Rupture, Ui.S(2), false);
            y += Ui.S(23);
            TextRenderer.DrawText(g, "Three steps to enable VOXTRIX", Ui.Heading, new Rectangle(x, y, width, Ui.S(25)), Ui.Spectral,
                TextFormatFlags.Left | TextFormatFlags.VerticalCenter | TextFormatFlags.NoPrefix | TextFormatFlags.EndEllipsis);
            y += Ui.S(29);
            string edition = string.IsNullOrEmpty(VersionText) ? "Use the matching add-on archive." : "Use the add-on built for FLUXFORM " + VersionText + ".";
            int editionH = MeasureHeight(g, edition, Ui.Small, width, Ui.S(15));
            TextRenderer.DrawText(g, edition, Ui.Small, new Rectangle(x, y, width, editionH), Ui.Muted,
                TextFormatFlags.Left | TextFormatFlags.WordBreak | TextFormatFlags.NoPrefix);
            y += editionH + Ui.S(10);
            bool assurance = bounds.Height >= Ui.S(285);
            int rowGap = Ui.S(8);
            int rowsBottom = bounds.Bottom - pad - (assurance ? Ui.S(62) : 0);
            int rowsHeight = Math.Max(0, rowsBottom - y);
            int rowH = Math.Min(Ui.S(68), (rowsHeight - rowGap * 2) / 3);
            if (rowH >= Ui.S(40))
            {
                bool compactSteps = rowH < Ui.S(56);
                string extractDetail = compactSteps ? "Use the archive for this FLUXFORM version." :
                    "Open FLUXFORM-VOXTRIX-Addon-Win64.zip for this application version.";
                string mergeDetail = compactSteps ? "Merge voxtrix beside engine and runtime." :
                    "Open the FLUXFORM folder, then merge the add-on so voxtrix lands beside engine and runtime.";
                string verifyDetail = compactSteps ? "Check again; the route appears after validation." :
                    "Choose Check again. The microphone, model and output route appear when validation passes.";
                int total = rowH * 3 + rowGap * 2;
                y += Math.Max(0, (rowsHeight - total) / 2);
                PaintStep(g, new Rectangle(x, y, width, rowH), 1, "Extract the matching archive", extractDetail);
                PaintStep(g, new Rectangle(x, y + rowH + rowGap, width, rowH), 2, "Merge it into FLUXFORM", mergeDetail);
                PaintStep(g, new Rectangle(x, y + (rowH + rowGap) * 2, width, rowH), 3, "Verify the runtime", verifyDetail);
            }
            if (assurance)
            {
                var box = new Rectangle(x, bounds.Bottom - pad - Ui.S(50), width, Ui.S(50));
                using (var path = Ui.Rounded(box, Ui.S(9)))
                {
                    Ui.FillPath(g, path, Ui.Blend(Prism.PanelRaised, Ui.Success, .045));
                    Ui.StrokePath(g, path, Ui.Blend(Prism.Edge, Ui.Success, .22), 1);
                }
                int icon = Ui.S(19);
                FluxIcons.Draw(g, FluxIcon.Check, new Rectangle(box.X + Ui.S(11), box.Y + (box.Height - icon) / 2, icon, icon), Ui.Success, Math.Max(1.5f, Ui.S(1.5f)));
                int tx = box.X + Ui.S(40);
                TextRenderer.DrawText(g, "Camera studio unaffected", Ui.SmallStrong, new Rectangle(tx, box.Y + Ui.S(6), box.Width - (tx - box.X) - Ui.S(8), Ui.S(17)),
                    Prism.Text, TextFormatFlags.Left | TextFormatFlags.VerticalCenter | TextFormatFlags.NoPrefix | TextFormatFlags.EndEllipsis);
                TextRenderer.DrawText(g, "Video features remain available while voice is offline.", Ui.Small,
                    new Rectangle(tx, box.Y + Ui.S(25), box.Width - (tx - box.X) - Ui.S(8), Ui.S(18)), Ui.Muted,
                    TextFormatFlags.Left | TextFormatFlags.VerticalCenter | TextFormatFlags.NoPrefix | TextFormatFlags.EndEllipsis);
            }
        }

        protected override void OnPaint(PaintEventArgs e)
        {
            var g = e.Graphics;
            g.SmoothingMode = SmoothingMode.AntiAlias;
            using (var brush = new SolidBrush(BackColor))
                g.FillRectangle(brush, ClientRectangle);
            Rectangle hero, steps;
            Regions(out hero, out steps);
            PaintHero(g, hero);
            PaintSteps(g, steps);
            base.OnPaint(e);
        }
    }
}
