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
        private FluxButton voiceSessionButton, voiceTestButton, voiceTuningButton, voiceTuneClose;
        private FluxScrollView voiceTuningScroll;
        private FlowLayoutPanel voiceTuningContent;
        private int voiceTuningBuiltWidth = -1;
        private bool voiceTuningSetup, voiceTuningRebuilding;
        private bool voiceAdvancedOpen;
        // The tuning sheet ships two detail levels.  Simple is the default and
        // keeps the conversion essentials — pitch, timbre, monitoring and the
        // noise gates — on one short column; Advanced restores the full
        // acoustic authoring surface underneath them.
        private bool voiceTuningSimple = true;
        // The presence bar rides collapsed: one line carrying mode, presence
        // amount, the master and mute — the mode switch and its second row
        // unfold on demand, like the director cue rail.
        private bool voicePresenceExpanded;
        private bool voiceRouteLive;
        private string voiceSetupKey;
        private Action voiceNextHandler;
        private Panel voicePresence;
        private Label voiceRouteWarning, voiceMasterLabel;
        private FluxButton voiceModeLegacy, voiceModeAcoustic, voiceModeConversion, voiceModeResonance, voiceMuteButton, voicePresenceToggle;
        private FluxToggle voiceMasterToggle;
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
            voiceModelBox = new FluxDropdown { AccessibleName = "Voice model",
                MaxPopupRows = 5, PlaceholderText = VoiceBrowseItem };
            voiceModelBox.ItemSelectable = item => item is VoiceModelEntry;
            voiceModelBox.ItemHasAccessory = item => item is VoiceModelEntry;
            voiceModelBox.ItemAccessoryInvoked += row => {
                var accessoryEntry = row as VoiceModelEntry;
                if (accessoryEntry != null) ShowVoiceModelMenu(accessoryEntry);
            };
            voiceModelBox.FooterActions.Add(new PickerAction { Text = VoiceBrowseItem, Run = VoiceBrowseModel });
            voiceModelBox.SelectionChangeCommitted += (s, e) => {
                var chosen = voiceModelBox.SelectedItem as VoiceModelEntry;
                if (chosen != null) VoiceSelectModel(chosen.ModelPath);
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
            hints.SetToolTip(voiceModelBox, "The bundled deffy starter voice is used when nothing is configured. Choose an authorized RVC .pth model to replace it.");
            hints.SetToolTip(voiceOutBox, "Where the converted voice goes. Pick a virtual cable input (for example VB-CABLE) and select its other end as the microphone in Discord or OBS.");
            voiceRoute.Controls.Add(voiceMicBox);
            voiceRoute.Controls.Add(voiceModelBox);
            voiceRoute.Controls.Add(voiceOutBox);
            voiceRoute.Resize += (s, e) => LayoutVoiceRoute();

            voicePresence = new FluxPanel { BackColor = Prism.Panel };
            voicePresence.Paint += (s, e) => {
                e.Graphics.SmoothingMode = SmoothingMode.AntiAlias;
                using (var path = Ui.Rounded(new Rectangle(0, 0, voicePresence.Width - 1, voicePresence.Height - 1), Ui.S(8)))
                {
                    Ui.FillPath(e.Graphics, path, Ui.Blend(Prism.Panel, Ui.FluxViolet, .08));
                    Ui.StrokePath(e.Graphics, path, Ui.Blend(Prism.Edge, Ui.FluxViolet, .55), 1);
                }
            };
            voiceModeLegacy = VoiceModeButton("Current", "legacy");
            voiceModeAcoustic = VoiceModeButton("Acoustic", "acoustic");
            voiceModeConversion = VoiceModeButton("Convert", "conversion");
            voiceModeResonance = VoiceModeButton("Resonance", "resonance");
            voiceMasterToggle = new FluxToggle { AccessibleName = "Acoustic master. On processes presence. Off bypasses the acoustic chain without passing the raw microphone around conversion." };
            voiceMasterToggle.CheckedChanged += (s, e) => {
                if (voiceUpdatingControls) return;
                VoiceEditAcoustic(VoiceAcousticPatch("bypass", !voiceMasterToggle.Checked), "Custom");
            };
            hints.SetToolTip(voiceMasterToggle, "Acoustic master. On applies presence. Off is a dry acoustic bypass of the processed voice, not a raw-microphone leak.");
            voiceMuteButton = new FluxButton { Text = "Mute", Kind = FluxButtonKind.Secondary, BackColor = Prism.Panel, AccessibleName = "Mute voice output" };
            voiceMuteButton.Click += (s, e) => { voiceOutputMute = !voiceOutputMute; VoiceApplyLive(); RefreshVoiceStudio(); };
            hints.SetToolTip(voiceMuteButton, "Silences the voice output and the monitor. Stop also clears the room tail.");
            voicePresenceToggle = new FluxButton { Icon = FluxIcon.ChevronRight, IconOnly = true, Kind = FluxButtonKind.Ghost,
                BackColor = Prism.Panel, AccessibleName = "Expand voice mode and presence controls" };
            voiceMasterLabel = new Label { Text = "Acoustic master:", Font = Ui.Small, ForeColor = Ui.Muted,
                BackColor = Color.Transparent, AutoSize = false, UseMnemonic = false,
                TextAlign = System.Drawing.ContentAlignment.MiddleRight };
            voicePresenceToggle.Click += (s, e) => {
                voicePresenceExpanded = !voicePresenceExpanded;
                if (!voicePresenceExpanded && voicePresence.ContainsFocus) voicePresenceToggle.Focus();
                Remember(); RefreshVoiceStudio();
            };
            hints.SetToolTip(voicePresenceToggle, "Show or hide the voice mode switch and the acoustic master. Collapsed hides the whole strip.");
            voiceRouteWarning = new Label { Text = "", Font = Ui.Small, ForeColor = Ui.Gold, BackColor = Color.Transparent, AutoSize = false, UseMnemonic = false };
            foreach (Control c in new Control[] { voiceModeLegacy, voiceModeAcoustic, voiceModeConversion, voiceModeResonance, voiceMasterToggle, voiceMuteButton, voiceRouteWarning, voiceMasterLabel })
                voicePresence.Controls.Add(c);
            voicePresence.Resize += (s, e) => LayoutVoicePresence();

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
            foreach (Control c in new Control[] { voiceHeader, voiceHistory, voiceMicMeter, voiceOutMeter, voiceNext, voicePresence, voiceRoute, voiceSetup, voicePresenceToggle })
                voiceStudio.Controls.Add(c);
            voiceStudio.Resize += (s, e) => LayoutVoiceStudio();
            body.Controls.Add(voiceStudio);

            voiceTuning = new PrismPanel { Seed = 101 };
            var tuneTitle = new Label { Text = "Voice tuning", Font = Prism.Display, ForeColor = Prism.Text, BackColor = Prism.Panel,
                Dock = DockStyle.Top, Height = Ui.S(58), Padding = new Padding(Ui.S(16), Ui.S(8), Ui.S(88), 0), UseMnemonic = false,
                TextAlign = ContentAlignment.MiddleLeft };
            voiceTuneClose = new FluxButton { Text = "Close", Kind = FluxButtonKind.Ghost, BackColor = Prism.Panel,
                AccessibleName = "Close voice tuning", Visible = false, Anchor = AnchorStyles.None };
            voiceTuneClose.Click += (s, e) => { if (sheetOpen) ToggleSheet(); };
            hints.SetToolTip(voiceTuneClose, "Close voice tuning. Conversion and the current settings stay as they are.");
            voiceTuningScroll = new FluxScrollView { Dock = DockStyle.Fill, BackColor = Prism.Panel };
            voiceTuningScroll.Resize += (s, e) => VoiceTuningResized();
            voiceTuningContent = voiceTuningScroll.Content;
            voiceTuningContent.BackColor = Prism.Panel;
            voiceTuningContent.Padding = new Padding(Ui.S(14), Ui.S(4), Ui.S(14), Ui.S(10));
            voiceTuning.Padding = new Padding(Ui.S(2), Ui.S(4), Ui.S(2), Ui.S(6));
            voiceTuning.Controls.Add(voiceTuningScroll);
            voiceTuning.Controls.Add(tuneTitle);
            voiceTuning.Controls.Add(voiceTuneClose);
            voiceTuning.Resize += (s, e) => {
                PlaceSheetDismiss(voiceTuneClose, voiceTuning);
                SyncSheetTitleReserve(voiceTuning, voiceTuneClose);
            };
            body.Controls.Add(voiceTuning);

            voiceBar = new PrismPanel { Seed = 103 };
            voiceTestButton = new FluxButton { Text = "Test my voice", Icon = FluxIcon.Play, Kind = FluxButtonKind.Secondary, BackColor = Prism.Panel,
                TextAlignCenteredWithIcon = true, AccessibleName = "Test my voice: monitoring and local A/B recording" };
            voiceTestButton.Click += (s, e) => ShowVoiceTestMenu();
            hints.SetToolTip(voiceTestButton, "Hear yourself on headphones, or record five-second original and converted WAVs locally. Nothing here is sent to the output device.");
            voiceSessionButton = new FluxButton { Text = "Start conversion", Icon = FluxIcon.Play, Kind = FluxButtonKind.Primary, BackColor = Prism.Panel,
                Font = Prism.TabStrong, TextAlignCenteredWithIcon = true, AccessibleName = "Start voice conversion" };
            voiceSessionButton.Click += (s, e) => {
                if (VoiceConversionRunning()) VoiceStopConversion();
                else if (voiceResonantMode == "acoustic") VoiceStartAcoustic();
                else VoiceStartConversion();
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
            bool tight = voiceStudio.Height < Ui.S(760);
            int headerPad = Ui.S(14);
            int titleH = Math.Max(Ui.S(24), TextRenderer.MeasureText(voiceTitle.Text, voiceTitle.Font).Height + Ui.S(4));
            int subH = tight ? Ui.S(16) : Ui.S(19);
            int stackedH = Ui.S(4) + titleH + Ui.S(2) + Ui.S(16) + Ui.S(4) + Ui.S(30) + Ui.S(4);
            int headerH = stackedHeader ? Math.Max(Ui.S(78), stackedH)
                : Math.Max(tight ? Ui.S(44) : Ui.S(56), (tight ? Ui.S(1) : Ui.S(4)) + titleH + Ui.S(2) + subH + Ui.S(4));
            voiceHeader.SetBounds(pad, Ui.S(8), w, headerH);
            int innerW = Math.Max(Ui.S(100), w - headerPad * 2);
            int chipPreferred = voiceChip.PreferredWidthFor(voiceChip.Text) + Ui.S(4);
            int chipLimit = Math.Max(Ui.S(150), innerW - (stackedHeader ? 0 : Ui.S(260)));
            int chipW = Math.Min(Math.Max(Ui.S(170), chipPreferred), Math.Min(Ui.S(390), chipLimit));
            chipW = Math.Min(chipW, innerW);
            if (stackedHeader)
            {
                voiceTitle.SetBounds(headerPad, Ui.S(4), Math.Min(innerW, Ui.S(220)), titleH);
                voiceSubtitle.SetBounds(headerPad, voiceTitle.Bottom + Ui.S(2), Math.Min(innerW, Ui.S(430)), Ui.S(16));
                voiceChip.SetBounds(headerPad, Ui.S(52), chipW, Ui.S(30));
            }
            else
            {
                int chipH = tight ? Ui.S(28) : Ui.S(32);
                voiceChip.SetBounds(voiceHeader.Width - headerPad - chipW, (headerH - chipH) / 2, chipW, chipH);
                int titleW = Math.Max(Ui.S(160), voiceChip.Left - headerPad - Ui.S(12));
                voiceTitle.SetBounds(headerPad, tight ? Ui.S(1) : Ui.S(4), Math.Min(titleW, Ui.S(220)), titleH);
                voiceSubtitle.SetBounds(headerPad, voiceTitle.Bottom + Ui.S(2), Math.Min(titleW, Ui.S(430)), subH);
            }
            int y = voiceHeader.Bottom + (tight ? Ui.S(6) : Ui.S(12));
            bool setup = voiceSetup.Visible;
            if (setup)
            {
                voiceSetup.SetBounds(pad, y, w, Math.Max(Ui.S(80), voiceStudio.Height - y - pad));
                LayoutVoiceSetup();
                return;
            }
            // The measured history is reserved first.  Chrome is fitted into
            // whatever remains, so a short window cannot paint the route over the plot.
            int routeH = tight ? Ui.S(90) : Ui.S(106);
            int meterH = tight ? Ui.S(30) : Ui.S(36);
            int nextH = voiceNext.Visible ? (tight ? Ui.S(50) : Ui.S(58)) : 0;
            int presenceH = voicePresenceExpanded ? Ui.S(44) : 0;
            int gap = tight ? Ui.S(4) : Ui.S(8);
            int stackBottom = voiceStudio.Height - pad;
            int available = Math.Max(1, stackBottom - y);
            int gapCount = 2 + (voiceNext.Visible ? 1 : 0) + (voicePresenceExpanded ? 1 : 0);
            int preferred = routeH + presenceH + nextH + meterH + gap * gapCount;
            int minHistory = Ui.S(tight ? 120 : 168);
            int historyH = available >= preferred + Ui.S(80) ? available - preferred
                : Math.Max(Ui.S(72), Math.Min(minHistory, available * 46 / 100));
            int band = Math.Max(1, available - historyH);
            int gapUse = Math.Max(2, Math.Min(gap, band / 16));
            int share = Math.Max(1, band - gapUse * gapCount);
            int weight = Math.Max(1, routeH + presenceH + nextH + meterH);
            routeH = Math.Max(Ui.S(36), share * routeH / weight);
            presenceH = voicePresenceExpanded ? Math.Max(Ui.S(36), share * presenceH / weight) : 0;
            meterH = Math.Max(Ui.S(18), share * meterH / weight);
            if (voiceNext.Visible) nextH = Math.Max(Ui.S(28), share * nextH / weight);
            int used = routeH + presenceH + nextH + meterH + gapUse * gapCount;
            if (used > band)
            {
                int overflow = used - band;
                int give = Math.Min(overflow, Math.Max(0, historyH - Ui.S(64)));
                historyH -= give;
                band += give;
                overflow -= give;
                if (overflow > 0 && voiceNext.Visible)
                {
                    int cut = Math.Min(overflow, Math.Max(0, nextH - Ui.S(24)));
                    nextH -= cut;
                }
            }
            int nonRoute = meterH + presenceH + nextH + gapUse * (voiceNext.Visible ? 3 : 2);
            int routeRoom = stackBottom - (y + historyH + nonRoute);
            if (routeRoom < Ui.S(74))
            {
                int give = Math.Min(Ui.S(74) - Math.Max(0, routeRoom), Math.Max(0, historyH - Ui.S(56)));
                historyH -= give;
            }
            voiceHistory.SetBounds(pad, y, w, historyH);
            int cursor = y + historyH + gapUse;
            int seat = Ui.S(30);
            voicePresenceToggle.SetBounds(pad, cursor + Math.Max(0, (meterH - Ui.S(24)) / 2), Ui.S(24), Ui.S(24));
            if (tight)
            {
                int meterGap = Ui.S(8);
                int col = Math.Max(Ui.S(80), (w - meterGap) / 2);
                voiceMicMeter.SetBounds(pad + seat, cursor, Math.Max(Ui.S(60), col - seat), meterH);
                voiceOutMeter.SetBounds(pad + col + meterGap, cursor, Math.Max(Ui.S(80), w - col - meterGap), meterH);
            }
            else
            {
                voiceMicMeter.SetBounds(pad + seat, cursor, Math.Max(Ui.S(60), w - seat), meterH);
                voiceOutMeter.SetBounds(pad, cursor + meterH + gapUse, w, meterH);
                cursor += meterH + gapUse;
            }
            cursor += meterH + gapUse;
            if (voiceNext.Visible)
            {
                voiceNext.SetBounds(pad, cursor, w, nextH);
                cursor += nextH + gapUse;
            }
            if (voicePresenceExpanded)
            {
                voicePresence.SetBounds(pad, cursor, w, presenceH);
                cursor += presenceH + gapUse;
            }
            voiceRoute.SetBounds(pad, cursor, w, Math.Max(Ui.S(28), stackBottom - cursor));
            LayoutVoiceRoute();
            LayoutVoicePresence();
        }

        private FluxButton VoiceModeButton(string text, string mode)
        {
            var button = new FluxButton { Text = text, Kind = FluxButtonKind.Secondary, BackColor = Prism.Panel, Font = Ui.ButtonSmall,
                AccessibleName = text + " voice mode" };
            button.Click += (s, e) => VoiceChooseMode(mode);
            string tip = mode == "acoustic" ? "Process the microphone with no voice model and no Python worker." :
                mode == "conversion" ? "Voice conversion with acoustic processing bypassed. A model failure stays silent." :
                mode == "resonance" ? "Voice conversion plus acoustic presence." :
                "Leave the chain as it is today until you author presence.";
            hints.SetToolTip(button, tip);
            return button;
        }

        private void VoiceChooseMode(string mode)
        {
            if (mode == voiceResonantMode) return;
            bool crossing = VoiceConversionRunning() && ((mode == "acoustic") != (voiceResonantMode == "acoustic"));
            voiceResonantMode = mode;
            Remember();
            if (crossing)
            {
                VoiceStopConversion();
                if (mode == "acoustic") VoiceStartAcoustic();
                else VoiceStartConversion();
            }
            else VoiceApplyLive();
            RefreshVoiceStudio();
            RefreshSessionPresentation();
        }

        // A single row: Acoustic master tag + toggle and Mute hold the left
        // seats, the four-way mode switch fills the middle, and the routing
        // warning keeps whatever width remains on the right.  Collapsed hides
        // the strip outright — the chevron on the meter line brings it back.
        private void LayoutVoicePresence()
        {
            if (voicePresence == null) return;
            int rowH = Ui.S(30);
            int y = Math.Max(Ui.S(3), (voicePresence.Height - rowH) / 2);
            int labelW = Ui.S(112), toggleW = Ui.S(36), muteW = Ui.S(64);
            int x = Ui.S(10);
            voiceMasterLabel.SetBounds(x, y, labelW, rowH);
            voiceMasterToggle.Size = new Size(toggleW, Ui.S(20));
            voiceMasterToggle.Location = new Point(x + labelW + Ui.S(4), y + (rowH - Ui.S(20)) / 2);
            voiceMuteButton.SetBounds(voiceMasterToggle.Right + Ui.S(10), y, muteW, rowH);
            x = voiceMuteButton.Right + Ui.S(8);
            int warnW = Math.Max(Ui.S(40), Math.Min(Ui.S(190), voicePresence.Width - x - Ui.S(280) - Ui.S(12)));
            int zoneW = Math.Max(Ui.S(120), voicePresence.Width - Ui.S(12) - warnW - Ui.S(8) - x);
            int gap = Ui.S(6);
            int buttonW = Math.Max(Ui.S(56), (zoneW - gap * 3) / 4);
            foreach (var button in new[] { voiceModeLegacy, voiceModeAcoustic, voiceModeConversion, voiceModeResonance })
            {
                if (button == null) continue;
                button.Visible = true;
                button.SetBounds(x, y, buttonW, rowH);
                x += buttonW + gap;
            }
            voiceRouteWarning.SetBounds(x + Ui.S(4), y, Math.Max(Ui.S(40), voicePresence.Width - Ui.S(12) - x - Ui.S(4)), rowH);
        }

        private string VoiceFeedbackWarning()
        {
            if (string.Equals(voiceInputDevice ?? "", voiceOutputDevice ?? "", StringComparison.OrdinalIgnoreCase))
                return "Input and output match. Use a virtual cable for output and headphones to monitor.";
            return null;
        }

        private void VoiceProfileRow()
        {
            int gap = Ui.S(6), pad = Ui.S(8);
            int padRight = Math.Max(0, pad - gap);
            int inner = Math.Max(Ui.S(160), TuningWidth);
            // The chips sit on an inset card, so the column width derives from
            // the flow area inside the card padding, not the sheet edge.  Two
            // columns are the standing rhythm; a narrower sheet lets a long
            // caption ellipsize and marquee rather than collapsing the grid.
            int displayW = inner - pad - padRight;
            int cellW = displayW / 2 - gap;
            bool two = cellW >= Ui.S(76);
            if (!two) cellW = displayW;
            int widestAction = 0;
            foreach (string label in new[] { "Save preset", "Import JSON" })
                widestAction = Math.Max(widestAction, TextRenderer.MeasureText(label, Ui.ButtonSmall).Width);
            bool actionIcons = two && widestAction + Ui.S(36) <= cellW;
            Color cardFill = Ui.Blend(Prism.Panel, Prism.PanelRaised, .55);
            var row = new FlowLayoutPanel { Width = TuningWidth, AutoSize = true, AutoSizeMode = AutoSizeMode.GrowAndShrink,
                BackColor = cardFill, WrapContents = true, Margin = new Padding(0, Ui.S(4), 0, Ui.S(4)),
                Padding = new Padding(pad, Ui.S(8), padRight, Ui.S(4)) };
            row.Paint += (s, e) => {
                e.Graphics.SmoothingMode = SmoothingMode.AntiAlias;
                using (var brush = new SolidBrush(Prism.Panel))
                    e.Graphics.FillRectangle(brush, row.ClientRectangle);
                using (var path = Ui.Rounded(new Rectangle(0, 0, row.Width - 1, row.Height - 1), Ui.S(10)))
                {
                    Ui.FillPath(e.Graphics, path, cardFill);
                    Ui.StrokePath(e.Graphics, path, Ui.Blend(Prism.Edge, Ui.Ink, .15), 1);
                }
            };
            row.Controls.Add(new Label { Text = "Speech profiles", Font = Ui.Small, ForeColor = Ui.Muted, BackColor = cardFill,
                AutoSize = false, Width = displayW - Ui.S(2), Height = Ui.S(18), UseMnemonic = false,
                TextAlign = ContentAlignment.MiddleLeft, Margin = new Padding(Ui.S(2), 0, 0, Ui.S(4)) });
            Action<string, string> add = (label, id) => {
                var button = new FluxButton { Text = label, Kind = FluxButtonKind.Secondary, BackColor = cardFill, Font = Ui.ButtonSmall,
                    Width = cellW, Height = Ui.S(34), Margin = new Padding(0, 0, gap, gap), HoverForeColor = Ui.Gold,
                    AccessibleName = "Apply acoustic profile " + label };
                button.Click += (s, e) => VoiceApplyNamedProfile(id);
                hints.SetToolTip(button, id.StartsWith("flux-", StringComparison.Ordinal)
                    ? "FLUXFORM speech profile. Ambience stays off."
                    : "DEFREAL factory preset. Values come from the native preset table.");
                row.Controls.Add(button);
            };
            add("Natural", "flux-neutral");
            add("Conversation", "flux-conversation");
            add("Broadcast", "flux-broadcast");
            add("Close / warm", "flux-close-warm");
            add("Natural Presence", "Natural Presence");
            add("Casual Headset", "Casual Headset");
            add("Lived-In Room", "Lived-In Room");
            add("Warm Broadcast", "Warm Broadcast");
            add("Across the Room", "Across the Room");
            row.Controls.Add(new Panel { Width = displayW - Ui.S(4), Height = 1, BackColor = Ui.Blend(Prism.Edge, Ui.Ink, .3),
                Margin = new Padding(Ui.S(2), Ui.S(2), 0, Ui.S(7)) });
            Action<string, FluxIcon, string, Action> action = (label, icon, tip, run) => {
                var button = new FluxButton { Text = label, Kind = FluxButtonKind.Secondary, BackColor = cardFill, Font = Ui.ButtonSmall,
                    Width = cellW, Height = Ui.S(32), Margin = new Padding(0, 0, gap, gap), AccessibleName = label };
                if (actionIcons) { button.Icon = icon; button.IconSize = 15; button.TextAlignCenteredWithIcon = true; }
                button.Click += (s, e) => run();
                hints.SetToolTip(button, tip);
                row.Controls.Add(button);
            };
            action("Save preset", FluxIcon.Save, "Store the current acoustic chain as a named user preset.", VoiceSaveUserPreset);
            action("Import JSON", FluxIcon.External, "Load an acoustic preset from a JSON file.", VoiceImportUserPreset);
            var reset = new FluxButton { Text = "Reset", Icon = FluxIcon.Reset, IconSize = 15, TextAlignCenteredWithIcon = true,
                Kind = FluxButtonKind.Ghost, BackColor = cardFill, Font = Ui.ButtonSmall,
                Width = displayW, Height = Ui.S(30), Margin = new Padding(0, 0, 0, Ui.S(4)),
                AccessibleName = "Reset acoustic chain to the engine default" };
            reset.Click += (s, e) => {
                try
                {
                    Dictionary<string, object> response;
                    lock (voiceHostLock)
                    {
                        VoiceEnsureHost();
                        if (!voxtrixHandshakeDone) { voxtrix.Handshake(); voxtrixHandshakeDone = true; }
                        response = voxtrix.ResetAcoustics();
                    }
                    VoiceRememberAcoustic(response, "");
                    SetStatus("Acoustic chain reset to the engine default. Routing was left unchanged.", false);
                    RefreshVoiceStudio();
                }
                catch (Exception error) { SetStatus("Reset failed. " + error.Message, true); }
            };
            hints.SetToolTip(reset, "Return the acoustic chain to the engine default. Routing stays unchanged.");
            row.Controls.Add(reset);
            voiceTuningContent.Controls.Add(row);
        }

        private void VoiceSonitrixProfiles()
        {
            var row = new FlowLayoutPanel { Width = TuningWidth, Height = Ui.S(40), BackColor = Prism.Panel, WrapContents = false };
            Action<string, string, bool, double, double> add = (label, profile, dynamics, ratio, deess) => {
                var button = new FluxButton { Text = label, Kind = FluxButtonKind.Secondary, BackColor = Prism.Panel, Font = Ui.ButtonSmall,
                    Width = (TuningWidth - Ui.S(12)) / 3, Height = Ui.S(32), Margin = new Padding(0, 0, Ui.S(4), 0),
                    AccessibleName = label + " stream tuning" };
                button.Click += (s, e) => VoiceEditAcoustic(new Dictionary<string, object> {
                    { "sonitrix", new Dictionary<string, object> {
                        { "profile", profile },
                        { "enabled", true },
                        { "protection", true },
                        { "compressor", new Dictionary<string, object> { { "enabled", dynamics }, { "ratio", ratio } } },
                        { "deesser", new Dictionary<string, object> { { "enabled", dynamics }, { "max_db", deess } } }
                    } }
                }, "Custom");
                row.Controls.Add(button);
            };
            add("Preserve", "preserve", false, 1.5, 2);
            add("Balance", "balance", true, 1.5, 2);
            add("Resilient", "resilient", true, 1.8, 3);
            voiceTuningContent.Controls.Add(row);
        }

        private void VoicePatchGroup(string group, string field, object value)
        {
            Dictionary<string, object> patch = string.IsNullOrEmpty(group)
                ? VoiceAcousticPatch(field, value)
                : new Dictionary<string, object> { { group, new Dictionary<string, object> { { field, value } } } };
            VoiceEditAcoustic(patch, "Custom");
        }

        private void LayoutVoiceRoute()
        {
            if (voiceRoute == null) return;
            int gap = Ui.S(46), col = (voiceRoute.Width - Ui.S(32) - gap * 2) / 3;
            int h = Math.Min(Ui.S(36), Math.Max(Ui.S(28), voiceRoute.Height - Ui.S(40)));
            int y = Math.Max(Ui.S(28), voiceRoute.Height - h - Ui.S(8));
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
            VoiceApplyBundledDefault();
            if (voiceResonantMode != "acoustic")
            {
                string neural = VoiceNeuralProblem();
                if (VoiceNativeProblem() == null && neural != null)
                {
                    text = neural;
                    bool helper = neural == VoiceRmvpeMissingProblem && File.Exists(VoiceModelHelper);
                    action = helper ? "Get VOXTRIX models" : "Use acoustic mode";
                    if (helper) handler = VoiceLaunchModelHelper;
                    else handler = () => VoiceChooseMode("acoustic");
                    return;
                }
            }
            if (voiceResonantMode != "acoustic" && (string.IsNullOrEmpty(voiceModelPath) || !File.Exists(voiceModelPath)))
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
                text = voiceResonantMode == "acoustic" ? "Next: choose the output device." : "Next: choose the converted-voice output.";
                action = "Choose output";
                handler = () => { voiceOutBox.Focus(); voiceOutBox.OpenPopupAt(voiceOutBox, false); };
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
                VoiceSelectModel(dialog.FileName);
            }
            RefreshVoiceStudio();
        }

        // Shared selection funnel for browse picks and library rows: records
        // the model at the front of the recent library and persists.
        private void VoiceSelectModel(string path)
        {
            voiceModelPath = path;
            RememberVoiceModel(path);
            Remember(); Title(); RefreshContextChips();
            SetStatus("Voice model selected — " + Path.GetFileName(path) +
                (VoiceConversionRunning() ? ". Restart conversion to load it." : "."), false);
        }

        // The picker rows are the bounded recent-model library itself; the
        // current selection mirrors voiceModelPath, and the browse action
        // lives in the popup footer rather than posing as a model row.
        private void FillVoiceModelBox()
        {
            if (!string.IsNullOrEmpty(voiceModelPath) && VoiceModelIndex(voiceModelPath) < 0)
                RememberVoiceModel(voiceModelPath);
            voiceModelBox.Items.Clear();
            if (voiceModelHistory.Count == 0)
                voiceModelBox.Items.Add("No voice models used yet — choose a model file below.");
            else
                foreach (var entry in voiceModelHistory) voiceModelBox.Items.Add(entry);
            object row = null;
            int current = VoiceModelIndex(voiceModelPath);
            if (current >= 0) row = voiceModelHistory[current];
            voiceModelBox.SelectedItem = row;
            voiceModelBox.Invalidate();
        }

        // ---------------- per-row gear menu ----------------

        private void ShowVoiceModelMenu(VoiceModelEntry entry)
        {
            var menu = new ContextMenuStrip();
            bool exists = File.Exists(entry.ModelPath);
            bool running = VoiceConversionRunning();
            bool bundled = entry.IsBundled;
            var nickname = new ToolStripMenuItem("Rename display nickname…") {
                ToolTipText = "A display-only label. The file on disk is never modified." };
            nickname.Click += (s, e) => VoiceRenameModelNickname(entry);
            menu.Items.Add(nickname);
            var clearNickname = new ToolStripMenuItem("Clear display nickname") { Enabled = !string.IsNullOrEmpty(entry.Nickname) };
            clearNickname.Click += (s, e) => {
                entry.Nickname = null;
                Remember();
                RefreshVoiceStudio();
                SetStatus("Voice model nickname cleared — " + entry.Stem, false);
            };
            menu.Items.Add(clearNickname);
            menu.Items.Add(new ToolStripSeparator());
            var renameFile = new ToolStripMenuItem("Rename model file…") {
                Enabled = exists && !running && !bundled,
                ToolTipText = !exists ? "The file is missing." :
                    running ? "Stop voice conversion before renaming the model file." :
                    bundled ? "The bundled starter voice is application content and cannot be renamed." :
                    "Renames the real .pth file on disk and updates saved identities that reference it." };
            renameFile.Click += (s, e) => VoiceRenameModelFileFlow(entry);
            menu.Items.Add(renameFile);
            var reveal = new ToolStripMenuItem("Reveal in Explorer") { Enabled = exists };
            reveal.Click += (s, e) => {
                try { System.Diagnostics.Process.Start("explorer.exe", "/select,\"" + entry.ModelPath + "\""); }
                catch (Exception error) { SetStatus("Could not reveal the model file. " + error.Message, true); }
            };
            menu.Items.Add(reveal);
            var copy = new ToolStripMenuItem("Copy full path");
            copy.Click += (s, e) => {
                try { Clipboard.SetText(entry.ModelPath); SetStatus("Voice model path copied.", false); }
                catch (Exception error) { SetStatus("Could not copy the path. " + error.Message, true); }
            };
            menu.Items.Add(copy);
            menu.Items.Add(new ToolStripSeparator());
            var remove = new ToolStripMenuItem("Remove from history") {
                Enabled = !bundled,
                ToolTipText = bundled ? "The bundled starter remains available as the unconfigured fallback." :
                    "Only removes the library entry — the file itself is never deleted." };
            remove.Click += (s, e) => VoiceRemoveModelFromHistory(entry);
            menu.Items.Add(remove);
            Ui.StyleMenu(menu);
            menu.Closed += (s, e) => BeginInvoke(new Action(() => { menu.Dispose(); if (!voiceModelBox.IsDisposed) voiceModelBox.Focus(); }));
            menu.Show(voiceModelBox, new Point(0, -menu.PreferredSize.Height - Ui.S(4)));
        }

        // Compact themed single-value prompt following the identity-name dialog
        // idioms: Enter commits, Escape cancels, validation errors stay inside
        // the dialog instead of closing it.
        private string PromptVoiceModelText(string title, string heading, string note, string initial,
            string action, Func<string, string> normalize)
        {
            int buttonTop = 126;
            using (var form = new Form {
                Text = title, Width = 470, Height = buttonTop + 82,
                StartPosition = FormStartPosition.CenterParent, BackColor = Ui.Obsidian,
                ForeColor = Ui.Spectral, Font = Ui.Body, FormBorderStyle = FormBorderStyle.FixedDialog,
                MaximizeBox = false, MinimizeBox = false, KeyPreview = true })
            {
                BrandAssets.Apply(form);
                var caption = new Label { Text = heading, Left = 18, Top = 15, Width = 410, Height = 18,
                    Font = Ui.SmallStrong, ForeColor = Ui.Gold, UseMnemonic = false };
                var input = new TextBox { Text = initial ?? "", Left = 18, Top = 39, Width = 410, Height = 28,
                    BackColor = Ui.Carbon, ForeColor = Ui.Spectral, BorderStyle = BorderStyle.FixedSingle,
                    Font = Ui.Body, AccessibleName = heading };
                var noteLabel = new Label { Text = note, Left = 18, Top = 72, Width = 410, Height = 30,
                    Font = Ui.Small, ForeColor = Ui.Muted, UseMnemonic = false };
                var errorLabel = new Label { Text = "", Left = 18, Top = 104, Width = 410, Height = 18,
                    Font = Ui.Small, ForeColor = Ui.Rupture, UseMnemonic = false };
                var accept = new FluxButton { Text = action, Icon = FluxIcon.Check, Kind = FluxButtonKind.Primary,
                    Left = 174, Top = buttonTop, Width = 138, Height = 32 };
                var cancel = new FluxButton { Text = "Cancel", Kind = FluxButtonKind.Ghost,
                    Left = 320, Top = buttonTop, Width = 108, Height = 32 };
                string result = null;
                accept.Click += (s, e) => {
                    try
                    {
                        result = normalize(input.Text);
                        form.DialogResult = DialogResult.OK;
                        form.Close();
                    }
                    catch (FormatException error)
                    {
                        errorLabel.Text = error.Message;
                        input.Focus();
                        input.SelectAll();
                    }
                };
                cancel.Click += (s, e) => { form.DialogResult = DialogResult.Cancel; form.Close(); };
                input.KeyDown += (s, e) => {
                    if (e.KeyCode == Keys.Enter) { accept.PerformClick(); e.SuppressKeyPress = true; }
                };
                form.KeyDown += (s, e) => { if (e.KeyCode == Keys.Escape) cancel.PerformClick(); };
                form.Controls.Add(caption);
                form.Controls.Add(input);
                form.Controls.Add(noteLabel);
                form.Controls.Add(errorLabel);
                form.Controls.Add(accept);
                form.Controls.Add(cancel);
                form.AcceptButton = accept;
                form.CancelButton = cancel;
                form.Shown += (s, e) => { input.Focus(); input.SelectAll(); };
                return form.ShowDialog(this) == DialogResult.OK ? result : null;
            }
        }

        private void VoiceRenameModelNickname(VoiceModelEntry entry)
        {
            string result = PromptVoiceModelText("Rename display nickname", "DISPLAY NICKNAME",
                "A nickname only changes how this model appears in FLUXFORM. The file on disk is never modified.",
                entry.Nickname ?? entry.Stem, "Save nickname", NormalizeVoiceModelNickname);
            if (result == null) return;
            entry.Nickname = result;
            Remember();
            RefreshVoiceStudio();
            SetStatus("Voice model nickname saved — " + result, false);
        }

        private void VoiceRemoveModelFromHistory(VoiceModelEntry entry)
        {
            if (VoicePathEqual(entry.ModelPath, voiceModelPath))
            {
                int choice = FluxDialog.Show(this, "Remove voice model from history",
                    entry.Stem + " is the currently selected voice model.",
                    "Removing it from the recent library also clears the current selection; when the bundled starter voice is installed it becomes the fallback. The file itself is never deleted; you can choose it again at any time.",
                    FluxIcon.Warning,
                    new FluxDialog.ActionSpec { Text = "Remove", Kind = FluxButtonKind.Danger, Default = true },
                    new FluxDialog.ActionSpec { Text = "Cancel", Kind = FluxButtonKind.Ghost, Cancel = true });
                if (choice != 0) return;
                voiceModelPath = null;
            }
            voiceModelHistory.Remove(entry);
            Remember(); Title(); RefreshContextChips();
            RefreshVoiceStudio();
            SetStatus("Removed from voice model history — " + entry.Stem, false);
        }

        // UI wrapper for the guarded on-disk rename: prompt, disclose the
        // consequences, then run the migrating rename engine.
        private void VoiceRenameModelFileFlow(VoiceModelEntry entry)
        {
            string stem = PromptVoiceModelText("Rename model file", "NEW FILE NAME",
                "This renames the real file on disk. The .pth extension is added automatically.",
                entry.Stem, "Rename", NormalizeVoiceModelFileStem);
            if (stem == null) return;
            string source = Path.GetFullPath(entry.ModelPath);
            int references = VoiceIdentitiesUsingModel(source).Count;
            string companion = Path.Combine(Path.GetDirectoryName(source),
                Path.GetFileNameWithoutExtension(source) + ".index");
            string detail = Path.GetFileName(source) + " becomes " + stem + ".pth on disk.";
            if (references != 0)
                detail += references == 1 ?
                    "  1 saved identity references it — FLUXFORM rewrites the reference to the new name." :
                    "  " + references + " saved identities reference it — FLUXFORM rewrites the references to the new name.";
            if (File.Exists(companion))
                detail += "  The matching retrieval index " + Path.GetFileName(companion) +
                    " is not renamed; if it belongs to this model, rename or relink it separately.";
            int choice = FluxDialog.Show(this, "Rename voice model file",
                "Rename the real model file on disk?", detail, FluxIcon.Warning,
                new FluxDialog.ActionSpec { Text = "Rename file", Kind = FluxButtonKind.Danger, Default = true },
                new FluxDialog.ActionSpec { Text = "Cancel", Kind = FluxButtonKind.Ghost, Cancel = true });
            if (choice != 0) return;
            try
            {
                RenameVoiceModelFile(entry, stem);
                RefreshVoiceStudio();
                SetStatus("Voice model file renamed — " + stem + ".pth", false);
            }
            catch (Exception error)
            {
                if (!(error is IOException || error is UnauthorizedAccessException ||
                      error is FormatException || error is ArgumentException ||
                      error is FileNotFoundException || error is InvalidOperationException)) throw;
                if (testRun) throw;
                FluxDialog.Show(this, "Voice model rename failed", error.Message,
                    "Nothing was left partially renamed unless the message says the rollback was incomplete.", FluxIcon.Warning,
                    new FluxDialog.ActionSpec { Text = "OK", Kind = FluxButtonKind.Primary, Default = true });
                RefreshVoiceStudio();
            }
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
            VoiceApplyBundledDefault();
            string problem = VoiceNativeProblem();
            bool setup = problem != null;
            voiceSetup.Visible = setup;
            foreach (Control c in new Control[] { voiceHistory, voiceMicMeter, voiceOutMeter, voicePresence, voiceRoute, voicePresenceToggle })
                c.Visible = !setup;
            voicePresence.Visible = !setup && voicePresenceExpanded;
            if (setup) voiceNext.Visible = false;
            if (setup) BuildVoiceSetup(problem);
            else
            {
                voiceSetupKey = null;
                if (!voiceDevicesQueried && !voiceQueryingDevices) VoiceQueryDevices();
                bool running = VoiceConversionRunning();
                FillDeviceBox(voiceMicBox, voiceInputs, voiceInputDevice);
                FillDeviceBox(voiceOutBox, voiceOutputs, voiceOutputDevice);
                FillVoiceModelBox();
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
                bool modelAction = action == "Get VOXTRIX models";
                voiceNextAction.Kind = modelAction ? FluxButtonKind.Primary : FluxButtonKind.Outline;
                voiceNextAction.Icon = modelAction ? FluxIcon.External : FluxIcon.None;
                voiceNextAction.Enabled = !voiceModelHelperRunning;
                hints.SetToolTip(voiceNextAction, modelAction ?
                    "Opens GET-VOXTRIX-MODELS.cmd with administrator approval, downloads the pinned RMVPE weight, and verifies its bytes and SHA-256." : "");
                voiceNextHandler = handler;
                voiceUpdatingControls = true;
                string mode = voiceResonantMode ?? "legacy";
                voiceModeLegacy.Kind = mode == "legacy" ? FluxButtonKind.Primary : FluxButtonKind.Secondary;
                voiceModeAcoustic.Kind = mode == "acoustic" ? FluxButtonKind.Primary : FluxButtonKind.Secondary;
                voiceModeConversion.Kind = mode == "conversion" ? FluxButtonKind.Primary : FluxButtonKind.Secondary;
                voiceModeResonance.Kind = mode == "resonance" ? FluxButtonKind.Primary : FluxButtonKind.Secondary;
                voiceMasterToggle.Checked = voiceAcousticChain != null && !VoiceChainFlag("", "bypass", false);
                voicePresenceToggle.Icon = voicePresenceExpanded ? FluxIcon.ChevronDown : FluxIcon.ChevronRight;
                voicePresenceToggle.AccessibleName = voicePresenceExpanded ? "Collapse voice mode and presence controls" : "Expand voice mode and presence controls";
                voiceMuteButton.Text = voiceOutputMute ? "Muted" : "Mute";
                voiceMuteButton.Kind = voiceOutputMute ? FluxButtonKind.Primary : FluxButtonKind.Secondary;
                string feedback = VoiceFeedbackWarning();
                bool namedPreset = !string.IsNullOrEmpty(voiceAcousticPreset) && voiceAcousticPreset != "Custom";
                voiceRouteWarning.Text = feedback ?? (namedPreset ? voiceAcousticPreset : "");
                voiceRouteWarning.Visible = feedback != null || namedPreset;
                voiceUpdatingControls = false;
            }
            RebuildVoiceTuning(setup);
            VoiceStudioTelemetry(voiceTelemetry);
            LayoutVoiceStudio();
            LayoutVoiceBar();
        }

        // Vocal resonance activity is state feedback, never signal data.  The
        // stopped state keeps a quiet chamber; each neural-load step energizes
        // it slightly; ready, failure and unavailable runtime hide it entirely.
        private static double VoiceResonanceActivity(bool addonReady, bool running, bool startedByUs, VoxtrixHost.Telemetry t)
        {
            if (!addonReady) return 0;
            bool failed = startedByUs && t != null &&
                (t.EngineState == "Failed" || !string.IsNullOrEmpty(t.EngineError) || t.NeuralState == "failed");
            if (failed) return 0;
            if (running && t != null && t.NeuralState == "ready") return 0;
            if (running)
            {
                int steps = Math.Max(1, t.NeuralLoadSteps);
                if (t.NeuralLoadStep > 0)
                    return .34 + .52 * Math.Min(1.0, t.NeuralLoadStep / (double)steps);
                return .34;
            }
            if (startedByUs) return .30;
            return .18;
        }

        // Mirrors measured telemetry onto the voice surfaces.  Runs on the UI
        // thread from the existing marshalled telemetry callback; audio
        // processing never waits on it.
        private void VoiceStudioTelemetry(VoxtrixHost.Telemetry t)
        {
            if (voiceStudio == null || voiceStudio.IsDisposed) return;
            bool acoustic = voiceResonantMode == "acoustic";
            bool addonReady = acoustic ? VoiceNativeProblem() == null : VoiceRuntimeProblem() == null;
            bool running = VoiceConversionRunning() && t != null && t.Running;
            bool startedByUs = VoiceConversionRunning();
            double resonance = VoiceResonanceActivity(addonReady, running, startedByUs, t);
            voiceChip.ResonanceActivity = resonance;
            voiceHistory.ResonanceActivity = resonance;
            string outputName = string.IsNullOrEmpty(voiceOutputDevice) ? "system default output" :
                (voiceOutputs.FirstOrDefault(d => d.Id == voiceOutputDevice) ?? new VoxtrixHost.DeviceInfo { Name = "selected output" }).Name;
            if (running)
            {
                voiceHistory.Push(t.InputRmsDb, t.OutputRmsDb);
                voiceMicMeter.SetLevel(t.InputRmsDb);
                bool outputLive = acoustic || (t.NeuralActive && t.NeuralState == "ready");
                if (outputLive) voiceOutMeter.SetLevel(t.OutputRmsDb); else voiceOutMeter.Idle();
                if (outputLive && t.OutputPeakDb > -0.5)
                    voiceOutMeter.AccessibleName = "Output level, clipping";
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
            if (!addonReady) { chip = acoustic ? "Native host missing" : "Add-on not installed"; tone = PrismTone.Warning; }
            else if (acoustic && running && voiceOutputMute) { chip = "Muted — output is silent"; tone = PrismTone.Idle; }
            else if (acoustic && running) { chip = voiceSynthetic ? "Acoustic · synthetic source" : "Acoustic live"; tone = PrismTone.Live; }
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
                    ShowFirstTip("voice_model_load", "The first time a voice model loads it can take several minutes — later loads are much faster. The stages advance as it progresses, so let it finish: stopping and restarting conversion starts the load over from zero. Output stays silent until the model is ready.", voiceChip);
                }
            }
            else if (startedByUs) { chip = acoustic ? "Starting acoustics…" : "Starting conversion…"; tone = PrismTone.Busy; }
            else { chip = acoustic ? "Acoustics stopped" : "Conversion stopped"; tone = PrismTone.Idle; }
            voiceChip.Set(chip, tone);
            voiceChip.Progress = loadFraction;

            string outText; PrismTone outTone;
            if (!addonReady) { outText = "Voice output unavailable"; outTone = PrismTone.Idle; }
            else if (acoustic && running)
            {
                string clip = t.OutputPeakDb > -0.5 ? " · output peak is clipping" : "";
                outText = (voiceOutputMute ? "Muted" : voiceSynthetic ? "Synthetic acoustic source" : "Delivering processed microphone to " + outputName) + clip;
                outTone = voiceOutputMute ? PrismTone.Idle : PrismTone.Live;
            }
            else if (running && t.NeuralState == "ready")
            {
                outText = voiceSynthetic ? "Synthetic source · nothing is sent to devices" : "Delivering to " + outputName +
                    (voiceMonitorEnabled ? voiceMonitorMuted ? " · monitoring muted" : " · monitoring on" : "") +
                    (voiceTapBusy ? " · recording locally" : "");
                outTone = voiceSynthetic ? PrismTone.Busy : PrismTone.Live;
            }
            else if (running || startedByUs) { outText = acoustic ? "Acoustic output is starting" : "Output silent until the model is ready"; outTone = PrismTone.Busy; }
            else
            {
                string next, action; Action handler;
                VoiceNextRequirement(out next, out action, out handler);
                outText = next == null ? "Output ready · " + outputName : "Not ready";
                outTone = next == null ? PrismTone.Idle : PrismTone.Warning;
            }
            if (voiceTapBusy) { outText = "Recording a local test clip · " + outText; outTone = PrismTone.Busy; }
            voiceOutputChip.Set(outText, outTone);

            bool modelReady = !string.IsNullOrEmpty(voiceModelPath) && File.Exists(voiceModelPath);
            bool canStart = acoustic ? addonReady : addonReady && modelReady;
            string startLabel = acoustic ? "Start acoustics" : "Start conversion";
            string stopLabel = acoustic ? "Stop acoustics" : "Stop conversion";
            voiceSessionButton.Text = startedByUs ? stopLabel : startLabel;
            voiceSessionButton.Icon = startedByUs ? FluxIcon.Stop : FluxIcon.Play;
            voiceSessionButton.Kind = startedByUs || !canStart ? FluxButtonKind.Secondary : FluxButtonKind.Primary;
            voiceSessionButton.Enabled = startedByUs || canStart;
            voiceSessionButton.AccessibleName = startedByUs ? stopLabel : startLabel;
            hints.SetToolTip(voiceSessionButton, startedByUs ? "Stops the voice path. Output goes silent and the camera is not affected." :
                !addonReady ? "Install the optional voice add-on first." :
                acoustic ? "Processes the microphone with no voice model." :
                !canStart ? "Choose a voice model first." :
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

        // Every tuning control is absolutely sized from TuningWidth at build
        // time, so the sheet must be rebuilt when the scroll view's width
        // actually changes: the first build can land on the narrow floor while
        // the destination is still being laid out, and later window resizes
        // change the available column.
        private void VoiceTuningResized()
        {
            if (voiceTuningRebuilding || voiceTuningScroll == null || voiceTuningScroll.IsDisposed) return;
            if (voiceTuningScroll.ContentWidth == voiceTuningBuiltWidth) return;
            voiceTuningRebuilding = true;
            try { RebuildVoiceTuning(voiceTuningSetup); }
            finally { voiceTuningRebuilding = false; }
        }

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
            int textWidth = Math.Max(Ui.S(120), TuningWidth - Ui.S(56));
            int subHeight = Math.Max(Ui.S(22), WrappedTextHeight(detail, Ui.Small, textWidth, Ui.S(22)) + Ui.S(2));
            var row = new Panel { Width = TuningWidth, Height = Ui.S(32) + subHeight + Ui.S(8), BackColor = Prism.Panel, Margin = new Padding(0, 0, 0, Ui.S(4)) };
            var text = new Label { Text = label, Font = Ui.Body, ForeColor = Prism.Text, BackColor = Prism.Panel, UseMnemonic = false,
                AutoSize = false, Left = 0, Top = Ui.S(6), Height = Ui.S(22), Width = textWidth };
            var sub = new Label { Text = detail, Font = Ui.Small, ForeColor = Ui.Muted, BackColor = Prism.Panel, UseMnemonic = false,
                AutoSize = false, Left = 0, Top = Ui.S(30), Height = subHeight, Width = textWidth };
            var toggle = new FluxToggle { Checked = value, BackColor = Prism.Panel, AccessibleName = label + ". " + detail, Enabled = enabled };
            toggle.Size = new Size(Ui.S(36), Ui.S(20));
            toggle.Location = new Point(row.Width - toggle.Width - Ui.S(4), Ui.S(10));
            toggle.CheckedChanged += (s, e) => change(toggle.Checked);
            hints.SetToolTip(toggle, detail);
            hints.SetToolTip(sub, detail);
            row.Controls.Add(text);
            row.Controls.Add(sub);
            row.Controls.Add(toggle);
            voiceTuningContent.Controls.Add(row);
        }

        // Segmented Simple/Advanced switch pinned to the top of the sheet in
        // both detail levels, so the way back is always visible at the same
        // scroll-independent position.
        private void VoiceDetailSwitch()
        {
            int gap = Ui.S(6);
            var row = new FlowLayoutPanel { Width = TuningWidth, Height = Ui.S(38), BackColor = Prism.Panel,
                WrapContents = false, Margin = new Padding(0, Ui.S(2), 0, Ui.S(2)) };
            int width = Math.Max(Ui.S(60), (TuningWidth - gap) / 2);
            Action<string, bool, string> add = (label, simple, tip) => {
                bool active = voiceTuningSimple == simple;
                var button = new FluxButton { Text = label, Kind = active ? FluxButtonKind.Primary : FluxButtonKind.Secondary,
                    BackColor = Prism.Panel, Font = Ui.ButtonSmall, Width = width, Height = Ui.S(32),
                    Margin = new Padding(0, 0, gap, 0), AccessibleName = "Voice tuning detail: " + label };
                button.Click += (s, e) => {
                    if (voiceTuningSimple == simple) return;
                    voiceTuningSimple = simple;
                    Remember();
                    RebuildVoiceTuning(false);
                };
                hints.SetToolTip(button, tip);
                row.Controls.Add(button);
            };
            add("Simple", true, "Conversion essentials only: pitch, timbre, monitoring and noise controls.");
            add("Advanced", false, "The acoustic authoring surface: presence, color, space, motion, stream tuning and expert settings. The Simple essentials stay in Simple.");
            voiceTuningContent.Controls.Add(row);
        }

        private void RebuildVoiceTuning(bool setup)
        {
            voiceTuningSetup = setup;
            voiceTuningBuiltWidth = voiceTuningScroll.ContentWidth;
            int scroll = Math.Max(0, -voiceTuningContent.Top);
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
            VoiceDetailSwitch();
            if (!voiceTuningSimple)
            {
                DrawVoiceAdvanced(running);
                VoiceProfileRow();
                var advanced = new FluxButton { Text = "Expert settings", Icon = voiceAdvancedOpen ? FluxIcon.ChevronDown : FluxIcon.ChevronRight,
                    Kind = FluxButtonKind.Secondary, BackColor = Prism.Panel, Width = TuningWidth, Height = Ui.S(44), Margin = new Padding(0, Ui.S(10), 0, Ui.S(4)),
                    AccessibleName = voiceAdvancedOpen ? "Collapse expert voice settings" : "Expand expert voice settings" };
                advanced.Click += (s, e) => { voiceAdvancedOpen = !voiceAdvancedOpen; RebuildVoiceTuning(false); };
                hints.SetToolTip(advanced, "Acoustic authoring: presence, color, space, motion and stream tuning, plus the synthetic test source.");
                voiceTuningContent.Controls.Add(advanced);
                if (voiceAdvancedOpen) DrawVoiceAuthoring(running);
            }
            if (voiceTuningSimple)
            {
            VoiceTuningHeading("Routing");
            string routingGuidance = "Microphone → FLUXFORM → virtual-cable playback endpoint. In Discord, choose that cable's recording endpoint as the input. Listen on headphones, not on the same device as the microphone. Codec preview, when enabled, is monitor-only and is not Discord's processor.";
            voiceTuningContent.Controls.Add(new Label {
                Text = routingGuidance,
                Font = Ui.Small, ForeColor = Ui.Muted, BackColor = Prism.Panel, AutoSize = false, Width = TuningWidth,
                Height = WrappedTextHeight(routingGuidance, Ui.Small, TuningWidth, Ui.S(40)) + Ui.S(4),
                UseMnemonic = false, Margin = new Padding(0, 0, 0, Ui.S(4)) });
            VoiceTuningToggle("Codec preview on monitor", "Isolated local Opus audition at 64 kbps mono. It does not enter the transmitted output.",
                voiceCodecPreview, v => { voiceCodecPreview = v; Remember(); try { lock (voiceHostLock) { if (voxtrix != null && voxtrix.IsRunning) voxtrix.SetCodecPreview(v, 64, true); } } catch (Exception error) { SetStatus(error.Message, true); } }, true);
            VoiceTuningHeading("Conversion");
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
            }
            voiceUpdatingControls = false;

            voiceTuningContent.ResumeLayout(true);
            Action restoreVoiceScroll = () => { voiceTuningScroll.FitContent(); voiceTuningScroll.ScrollTo(scroll); };
            restoreVoiceScroll();
            if (voiceTuningScroll.IsHandleCreated) voiceTuningScroll.BeginInvoke(restoreVoiceScroll);
            UpdateVoiceInteractivity(running);
        }

        // Expert-settings payload: the acoustic authoring sections and the
        // synthetic test source.  The always-visible surface above carries the
        // retrieval index, latency/quality geometry, voice/video sync and
        // diagnostics instead.
        private void DrawVoiceAuthoring(bool running)
        {
            VoiceTuningHeading("Presence");
            VoiceParam("voice_realism", "Natural presence", 0, 1, VoiceChainNumber("", "realism", 0.5), 0.5, 2,
                "REALISM macro, 0 to 1. Zero is dry. Your module values are the ceiling; the macro blends toward them.",
                v => VoicePatchGroup("", "realism", v), false);
            VoiceParam("voice_master_amount", "Master mix", 0, 1, VoiceChainNumber("", "master_amount", 1), 1, 2,
                "Scales the acoustic wet mix after the realism macro.",
                v => VoicePatchGroup("", "master_amount", v), false);
            VoiceParam("voice_input_gain", "Input gain (dB)", -30, 30, VoiceChainNumber("", "input_gain_db", 0), 0, 1,
                "Trim before the acoustic chain.",
                v => VoicePatchGroup("", "input_gain_db", v), false);
            VoiceParam("voice_output_gain", "Output gain (dB)", -30, 12, VoiceChainNumber("", "output_gain_db", 0), 0, 1,
                "Trim after the acoustic chain and before the safety limiter.",
                v => VoicePatchGroup("", "output_gain_db", v), false);
            VoiceTuningHeading("Color");
            VoiceParam("voice_mic_color", "Mic color", 0, 1, VoiceChainNumber("micprint", "color_amount", 1), 1, 2,
                "Scales MICPRINT coloration. The realism macro still sets the ceiling.",
                v => VoicePatchGroup("micprint", "color_amount", v), false);
            VoiceParam("voice_mic_compression", "Mic compression", 0, 1, VoiceChainNumber("micprint", "compression", 0), 0, 2,
                "Gentle microphone-path compression, 0 to 1.",
                v => VoicePatchGroup("micprint", "compression", v), false);
            VoiceParam("voice_human_compression", "Dynamics", 0, 1, VoiceChainNumber("humanize", "compression", 0.35), 0.35, 2,
                "HUMANIZE compression amount. SONITRIX is a separate later stage.",
                v => VoicePatchGroup("humanize", "compression", v), false);
            VoiceParam("voice_human_wander", "Level wander", 0, 1, VoiceChainNumber("humanize", "wander", 0.25), 0.25, 2,
                "Slow level variation. Keep this low for calls.",
                v => VoicePatchGroup("humanize", "wander", v), false);
            VoiceTuningHeading("Space  ·  simulated perspective");
            VoiceParam("voice_distance", "Distance (m)", 0.1, 3, VoiceChainNumber("proximity", "manual_distance_m", 0.35), 0.35, 2,
                "Simulated distance from the microphone. This is not a physical measurement.",
                v => { VoicePatchGroup("proximity", "mode", "manual"); VoicePatchGroup("proximity", "manual_distance_m", v); }, false);
            VoiceParam("voice_angle", "Angle (degrees)", -90, 90, VoiceChainNumber("proximity", "manual_angle_deg", 0), 0, 0,
                "Simulated off-axis angle.",
                v => VoicePatchGroup("proximity", "manual_angle_deg", v), false);
            VoiceParam("voice_direct_trim", "Direct trim (dB)", -18, 12, VoiceChainNumber("proximity", "direct_trim_db", 0), 0, 1,
                "Fixed gain on the direct path.",
                v => VoicePatchGroup("proximity", "direct_trim_db", v), false);
            VoiceParam("voice_room_coupling", "Room coupling", 0, 1, VoiceChainNumber("proximity", "room_coupling", 0.8), 0.8, 2,
                "How strongly distance feeds the room send.",
                v => VoicePatchGroup("proximity", "room_coupling", v), false);
            VoiceParam("voice_room_level", "Room level", 0, 1, VoiceChainNumber("roomspace", "level", 0.5), 0.35, 2,
                "Early reflections and tail. Keep this low for calls.",
                v => VoicePatchGroup("roomspace", "level", v), false);
            VoiceParam("voice_room_tail", "Tail", 0, 1, VoiceChainNumber("roomspace", "tail_level", 0.5), 0.4, 2,
                "Late reflection level. Mute and stop clear the tail.",
                v => VoicePatchGroup("roomspace", "tail_level", v), false);
            VoiceParam("voice_room_decay", "Decay scale", 0.5, 2, VoiceChainNumber("roomspace", "decay_scale", 1), 1, 2,
                "Scales the room's decay time.",
                v => VoicePatchGroup("roomspace", "decay_scale", v), false);
            VoiceTuningHeading("Motion");
            VoiceTuningToggle("Natural motion", "Subtle seeded movement. Off keeps the simulated position still.",
                VoiceChainFlag("motion", "enabled", true), v => VoicePatchGroup("motion", "enabled", v), true);
            VoiceParam("voice_motion_activity", "Activity", 0, 1, VoiceChainNumber("motion", "activity", 0.35), 0.2, 2,
                "How often the simulated position changes.",
                v => VoicePatchGroup("motion", "activity", v), false);
            VoiceParam("voice_motion_range", "Range", 0, 1, VoiceChainNumber("motion", "range", 0.7), 0.5, 2,
                "How far those moves reach.",
                v => VoicePatchGroup("motion", "range", v), false);
            VoiceTuningHeading("Stream tuning");
            VoiceTuningToggle("SONITRIX mastering", "Six-band EQ, compression, de-essing and peak protection. Independent of the acoustic master.",
                VoiceChainFlag("sonitrix", "enabled", false), v => VoicePatchGroup("sonitrix", "enabled", v), true);
            VoiceParam("voice_sonitrix_intensity", "Mastering intensity", 0, 1, VoiceChainNumber("sonitrix", "intensity", 1), 1, 2,
                "How strongly the selected mastering profile acts.",
                v => VoicePatchGroup("sonitrix", "intensity", v), false);
            VoiceSonitrixProfiles();
            VoiceTuningToggle("Ambience", "Optional tonal floor. Off for calls. This does not prove a real room.",
                VoiceChainFlag("ambience", "enabled", true), v => VoicePatchGroup("ambience", "enabled", v), true);
            VoiceTuningHeading("Test source");
            VoiceTuningToggle("Synthetic test source", "Feeds a generated tone through conversion. Uses no microphone and plays nothing.",
                voiceSynthetic, v => { voiceSynthetic = v; Remember(); RefreshVoiceStudio(); }, !running);
        }

        private void DrawVoiceAdvanced(bool running)
        {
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

            VoiceTuningHeading("Latency and quality  ·  applies on (re)start");
            var presets = new FlowLayoutPanel { Width = TuningWidth, AutoSize = true, AutoSizeMode = AutoSizeMode.GrowAndShrink,
                BackColor = Prism.Panel, WrapContents = true, Margin = new Padding(0, 0, 0, Ui.S(4)) };
            int presetGap = Ui.S(4);
            int presetWidest = Ui.S(88);
            foreach (string label in new[] { "Low latency", "Balanced", "High quality" })
                presetWidest = Math.Max(presetWidest, TextRenderer.MeasureText(label, Ui.ButtonSmall).Width + Ui.S(20));
            int presetCols = presetWidest * 3 + presetGap * 2 <= TuningWidth ? 3 : (presetWidest * 2 + presetGap <= TuningWidth ? 2 : 1);
            int presetW = presetCols == 1 ? TuningWidth : Math.Max(presetWidest, (TuningWidth - presetGap * (presetCols - 1)) / presetCols);
            Action<string, double, double, double, int> preset = (label, blk, cf, extra, latency) => {
                var b = new FluxButton { Text = label, Kind = FluxButtonKind.Secondary, BackColor = Prism.Panel, Font = Ui.ButtonSmall,
                    Width = presetW, Height = Ui.S(34), Margin = new Padding(0, 0, presetGap, presetGap) };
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
            stopClicks.Click += (s, e) => StopSyncClicks();
            sync.Controls.Add(clicks);
            sync.Controls.Add(stopClicks);
            voiceTuningContent.Controls.Add(sync);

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
                ? "Install the optional add-on to convert your voice locally in real time. It includes the deffy starter voice; you can replace it with an authorized model."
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
