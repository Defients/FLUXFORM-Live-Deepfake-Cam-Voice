using System;
using System.Threading.Tasks;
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
        private FluxLabel voiceTitle, voiceSubtitle;
        private StatusChip voiceChip, voiceOutputChip;
        private bool voiceLoadTipShown;
        private LevelHistory voiceHistory;
        private PrismMeter voiceMicMeter, voiceOutMeter;
        // Previous cumulative block counters for the passthrough-intensity
        // delta computation; -1 = no baseline yet (first sample after start).
        private long voicePrevBlocks = -1, voicePrevPassed = -1;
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
        private FluxLabel voiceRouteWarning, voiceMasterLabel;
        private FluxButton voiceModeLegacy, voiceModeAcoustic, voiceModeConversion, voiceModeResonance, voiceMuteButton, voicePresenceToggle;
        private FluxButton voiceSyncClicksButton, voiceStopClicksButton;
        private FluxToggle voiceMasterToggle;
        private VoiceTruthView voiceTruth;
        private Label voiceCalibStatus, voiceCalibResult;
        private FluxButton voiceCalibRecord, voiceCalibImportBtn, voiceCalibCancelBtn, voiceCalibApplyBtn;
        private readonly System.Collections.Generic.List<FluxButton> voiceCalibPreviewBtns = new System.Collections.Generic.List<FluxButton>();
        private System.Media.SoundPlayer voiceCalibPlayer;
        private const string VoiceBrowseItem = "Choose model file…";

        // One owner for the operator program-mute action.  The Voice workspace
        // button and the Studio strip both use this exact path so audit, live
        // application and all presenter state stay synchronized.
        private void ToggleVoiceOutputMute()
        {
            voiceOutputMute = !voiceOutputMute;
            VoiceApplyLive();
            RefreshVoiceStudio();
            RefreshVoiceStrip();
        }

        private static FluxPanel VoiceBand(Color surface, int radius = 24, bool framed = false)
        {
            var band = new FluxPanel { BackColor = surface };
            band.Paint += (sender, e) => {
                if (band.Width < 2 || band.Height < 2) return;
                var g = e.Graphics;
                // Cover every corner pixel before antialiasing the curved surface.
                g.SmoothingMode = SmoothingMode.None;
                using (var background = new SolidBrush(Prism.Panel))
                    g.FillRectangle(background, band.ClientRectangle);
                g.SmoothingMode = SmoothingMode.AntiAlias;
                var plate = framed ? new Rectangle(0, 0, band.Width - 1, band.Height - 1) : band.ClientRectangle;
                using (var path = Ui.Rounded(plate, Math.Min(Ui.S(radius), band.Height / 2)))
                {
                    Ui.FillPath(g, path, surface);
                    if (framed) Ui.StrokePath(g, path, Prism.HighContrast ? SystemColors.WindowText : Ui.Blend(surface, Prism.Edge, .55), 1f);
                }
            };
            return band;
        }

        private void BuildVoiceStudio()
        {
            voiceStudio = new PrismPanel { Matte = true, Lit = false, Borderless = true, Radius = Ui.S(22) };
            voiceHeader = VoiceBand(Ui.Carbon, 14, true);
            voiceTitle = new FluxLabel { UseLocalFill = true, Text = "Voice studio", Font = Prism.Display, ForeColor = Prism.Text, BackColor = voiceHeader.BackColor,
                TextAlign = ContentAlignment.MiddleLeft };
            voiceSubtitle = new FluxLabel { UseLocalFill = true, Text = "Local real-time voice conversion · independent of the camera", Font = Ui.Small, ForeColor = Prism.Quiet,
                BackColor = voiceHeader.BackColor, TextAlign = ContentAlignment.MiddleLeft };
            voiceChip = new StatusChip { BackColor = voiceHeader.BackColor, Framed = false, Font = Ui.BodyStrong, AccessibleName = "Voice conversion state" };
            voiceChip.TextChanged += (s, e) => { if (!IsDisposed && IsHandleCreated) BeginInvoke((Action)LayoutVoiceStudio); };
            voiceHeader.Controls.Add(voiceTitle);
            voiceHeader.Controls.Add(voiceSubtitle);
            voiceHeader.Controls.Add(voiceChip);
            voiceHistory = new LevelHistory(150) { BackColor = Prism.Panel };
            voiceMicMeter = new PrismMeter(Ui.Cyan) { Caption = "Microphone", Icon = FluxIcon.Microphone, AccessibleName = "Microphone level" };
            voiceOutMeter = new PrismMeter(Ui.Rupture) { Caption = "Converted voice", Icon = FluxIcon.Wave, AccessibleName = "Converted voice level" };
            hints.SetToolTip(voiceHistory, "Measured RMS level per conversion block (dBFS). Gold bands mark stretches where raw, unconverted room sound was passed to the output — width is duration, and a live episode shows its elapsed seconds. A floor line means silence; idle means conversion is stopped.");
            voiceRoute = VoiceBand(Ui.Carbon);
            voiceRoute.Paint += VoiceRoutePaint;
            voiceMicBox = new FluxDropdown { Pill = true, BackColor = voiceRoute.BackColor, AccessibleName = "Microphone" };
            voiceMicBox.SelectionChangeCommitted += (s, e) => {
                var d = voiceMicBox.SelectedItem as VoxtrixHost.DeviceInfo;
                voiceInputDevice = d == null || d.Id.Length == 0 ? null : d.Id;
                Remember();
                RefreshVoiceStudio();
            };
            voiceModelBox = new FluxDropdown { Pill = true, BackColor = voiceRoute.BackColor, AccessibleName = "Voice model",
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
            voiceOutBox = new FluxDropdown { Pill = true, BackColor = voiceRoute.BackColor, AccessibleName = "Voice output device" };
            voiceOutBox.SelectionChangeCommitted += (s, e) => {
                var d = voiceOutBox.SelectedItem as VoxtrixHost.DeviceInfo;
                voiceOutputDevice = d == null || d.Id.Length == 0 ? null : d.Id;
                Remember();
                RefreshVoiceStudio();
            };
            hints.SetToolTip(voiceMicBox, "The microphone Voice listens to.");
            hints.SetToolTip(voiceModelBox, "Choose an authorized RVC .pth model. The default voice is deffy.");
            hints.SetToolTip(voiceOutBox, "Send voice to a virtual cable input. In Discord or OBS, use the cable output as your microphone.");
            voiceRoute.Controls.Add(voiceMicBox);
            voiceRoute.Controls.Add(voiceModelBox);
            voiceRoute.Controls.Add(voiceOutBox);
            voiceRoute.Resize += (s, e) => LayoutVoiceRoute();

            voicePresence = VoiceBand(Ui.Carbon, 12, true);
            voicePresence.Paint += (s, e) => {
                if (voiceMuteButton == null || voiceModeLegacy == null || voiceMuteButton.Top != voiceModeLegacy.Top ||
                    voiceModeLegacy.Left <= voiceMuteButton.Right) return;
                int dividerX = (voiceMuteButton.Right + voiceModeLegacy.Left) / 2;
                using (var divider = new Pen(Ui.Blend(voicePresence.BackColor, Prism.Edge, .7)))
                    e.Graphics.DrawLine(divider, dividerX, voiceMuteButton.Top + Ui.S(5), dividerX, voiceMuteButton.Bottom - Ui.S(5));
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
            AdjacentTip.Attach(voiceMasterToggle, "Acoustic master. On applies presence. Off is a dry acoustic bypass of the processed voice, not a raw-microphone leak.");
            voiceMuteButton = new FluxButton { Text = "Mute", Kind = FluxButtonKind.Secondary, BackColor = Prism.Panel, AccessibleName = "Mute voice output" };
            voiceMuteButton.Click += (s, e) => ToggleVoiceOutputMute();
            hints.SetToolTip(voiceMuteButton, "Silences the voice output and the monitor. Stop also clears the room tail.");
            voicePresenceToggle = new FluxButton { Icon = FluxIcon.ChevronRight, IconOnly = true, Kind = FluxButtonKind.Ghost,
                BackColor = Prism.Panel, AccessibleName = "Expand voice mode and presence controls" };
            voiceMasterLabel = new FluxLabel { UseLocalFill = true, Text = "Acoustic master", Font = Ui.SmallStrong, ForeColor = Ui.Muted,
                BackColor = Prism.Panel, TextAlign = System.Drawing.ContentAlignment.MiddleLeft };
            voicePresenceToggle.Click += (s, e) => {
                voicePresenceExpanded = !voicePresenceExpanded;
                if (!voicePresenceExpanded && voicePresence.ContainsFocus) voicePresenceToggle.Focus();
                Remember(); RefreshVoiceStudio();
            };
            hints.SetToolTip(voicePresenceToggle, "Show or hide the voice mode and acoustic controls.");
            voiceRouteWarning = new FluxLabel { UseLocalFill = true, Text = "", Font = Ui.Small, ForeColor = Ui.Warning, BackColor = Prism.Panel,
                TextAlign = ContentAlignment.MiddleLeft };
            foreach (Control c in new Control[] { voiceModeLegacy, voiceModeAcoustic, voiceModeConversion, voiceModeResonance, voiceMasterToggle, voiceMuteButton, voiceRouteWarning, voiceMasterLabel })
            {
                c.BackColor = voicePresence.BackColor;
                voicePresence.Controls.Add(c);
            }
            voicePresence.Resize += (s, e) => LayoutVoicePresence();

            voiceNext = VoiceBand(Ui.CarbonRaised);
            voiceNextAction = new FluxButton { Pill = true, Kind = FluxButtonKind.Ghost, BackColor = voiceNext.BackColor, TextAlignCenteredWithIcon = true };
            voiceNextAction.Click += (s, e) => { if (voiceNextHandler != null) voiceNextHandler(); };
            voiceNext.Controls.Add(voiceNextAction);
            voiceNext.Paint += (s, e) => {
                e.Graphics.SmoothingMode = SmoothingMode.AntiAlias;
                int icon = Ui.S(19);
                FluxIcons.Draw(e.Graphics, FluxIcon.Info, new Rectangle(Ui.S(16), (voiceNext.Height - icon) / 2, icon, icon), Ui.Gold, Math.Max(1.5f, Ui.S(1.5f)));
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

            voiceTuning = new PrismPanel { CompositeChildren = true, Matte = true, Lit = false, Borderless = true, Radius = Ui.S(22) };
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
            voiceTuning.Padding = new Padding(Ui.S(7), Ui.S(8), Ui.S(7), Ui.S(8));
            voiceTuning.Controls.Add(voiceTuningScroll);
            voiceTuning.Controls.Add(tuneTitle);
            voiceTuning.Controls.Add(voiceTuneClose);
            voiceTuning.Resize += (s, e) => {
                PlaceSheetDismiss(voiceTuneClose, voiceTuning);
                SyncSheetTitleReserve(voiceTuning, voiceTuneClose);
            };
            body.Controls.Add(voiceTuning);

            voiceBar = new PrismPanel { Matte = true, Lit = false, Borderless = true, Radius = Ui.S(22) };
            voiceTestButton = new FluxButton { Pill = true, Text = "Test my voice", Icon = FluxIcon.Play, Kind = FluxButtonKind.Secondary, BackColor = Prism.Panel,
                TextAlignCenteredWithIcon = true, AccessibleName = "Test my voice: monitoring and local A/B recording" };
            voiceTestButton.Click += (s, e) => ShowVoiceTestMenu();
            hints.SetToolTip(voiceTestButton, "Monitor on headphones or save 5-second original and converted WAVs locally. Neither goes to program output.");
            voiceSessionButton = new FluxButton { Pill = true, Text = "Start conversion", Icon = FluxIcon.Play, Kind = FluxButtonKind.Primary, BackColor = Prism.Panel,
                Font = Prism.TabStrong, TextAlignCenteredWithIcon = true, AccessibleName = "Start voice conversion" };
            voiceSessionButton.Click += (s, e) => {
                if (VoiceConversionRunning()) VoiceStopConversion();
                else if (voiceResonantMode == "acoustic") VoiceStartAcoustic();
                else VoiceStartConversion();
                RefreshVoiceStudio();
                RefreshSessionPresentation();
            };
            voiceTuningButton = new FluxButton { Pill = true, Text = "Tuning", Icon = FluxIcon.Refinement, Kind = FluxButtonKind.Secondary, BackColor = Prism.Panel,
                TextAlignCenteredWithIcon = true, Visible = false, AccessibleName = "Show voice tuning" };
            voiceTuningButton.Click += (s, e) => ToggleSheet();
            voiceOutputChip = new StatusChip { BackColor = Prism.Panel, Framed = false, Font = Ui.BodyStrong, AccessibleName = "Voice output state" };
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
            int headerPad = Ui.S(tight ? 18 : 22), verticalPad = Ui.S(tight ? 8 : 12);
            int textGap = Ui.S(2), stackGap = Ui.S(7), chipH = Ui.S(tight ? 28 : 32);
            int titleH = Math.Max(Ui.S(24), TextRenderer.MeasureText(voiceTitle.Text, voiceTitle.Font).Height + Ui.S(2));
            int innerW = Math.Max(1, w - headerPad * 2);
            int chipPreferred = voiceChip.PreferredWidthFor(voiceChip.Text) + Ui.S(4);
            int chipLimit = Math.Max(Ui.S(150), innerW - (stackedHeader ? 0 : Ui.S(260)));
            int chipW = Math.Min(Math.Max(Ui.S(170), chipPreferred), Math.Min(Ui.S(390), chipLimit));
            chipW = Math.Min(chipW, innerW);
            int textW = stackedHeader ? innerW : Math.Max(1, innerW - chipW - Ui.S(16));
            int subtitleW = Math.Min(textW, Ui.S(470));
            int subH = WrappedTextHeight(voiceSubtitle.Text, voiceSubtitle.Font, subtitleW, Ui.S(18)) + Ui.S(1);
            int textH = titleH + textGap + subH;
            int headerH = verticalPad * 2 + (stackedHeader ? textH + stackGap + chipH : Math.Max(textH, chipH));
            voiceHeader.SetBounds(pad, Ui.S(8), w, headerH);
            int textTop = stackedHeader ? verticalPad : (headerH - textH) / 2;
            voiceTitle.SetBounds(headerPad, textTop, Math.Min(textW, Ui.S(240)), titleH);
            voiceSubtitle.SetBounds(headerPad, voiceTitle.Bottom + textGap, subtitleW, subH);
            if (stackedHeader)
            {
                voiceChip.SetBounds(headerPad, voiceSubtitle.Bottom + stackGap, chipW, chipH);
            }
            else
            {
                voiceChip.SetBounds(voiceHeader.Width - headerPad - chipW, (headerH - chipH) / 2, chipW, chipH);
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
            int presenceH = voicePresenceExpanded ? VoicePresenceGeometry(w, 0, false) : 0;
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
            presenceH = voicePresenceExpanded ? Math.Max(presenceH, share * presenceH / weight) : 0;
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
            int nonRoute = meterH + presenceH + nextH + gapUse * gapCount;
            int routeRoom = stackBottom - (y + historyH + nonRoute);
            if (routeRoom < Ui.S(74))
            {
                int give = Math.Min(Ui.S(74) - Math.Max(0, routeRoom), Math.Max(0, historyH - Ui.S(56)));
                historyH -= give;
            }
            voiceHistory.SetBounds(pad, y, w, historyH);
            int cursor = y + historyH + gapUse;
            int seat = Ui.S(30);
            int meterGap = w >= Ui.S(800) ? Ui.S(36) : Ui.S(12);
            int meterWidth = (w - seat - meterGap) / 2;
            voicePresenceToggle.SetBounds(pad, cursor + Math.Max(0, (meterH - Ui.S(24)) / 2), Ui.S(24), Ui.S(24));
            voiceMicMeter.SetBounds(pad + seat, cursor, meterWidth, meterH);
            voiceOutMeter.SetBounds(voiceMicMeter.Right + meterGap, cursor, meterWidth, meterH);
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
            string tip = mode == "acoustic" ? "Process the microphone with no voice model and no Python worker. Choose Acoustic again to return to Current." :
                mode == "conversion" ? "Voice conversion with acoustic processing bypassed. A model failure stays silent." :
                mode == "resonance" ? "Voice conversion plus acoustic presence." :
                "Leave the chain as it is today until you author presence.";
            hints.SetToolTip(button, tip);
            return button;
        }

        private void VoiceChooseMode(string mode)
        {
            // Acoustic is the only mode presented as an on/off presence
            // treatment: choosing the active Acoustic button leaves that mode
            // for the neutral Current state instead of being a silent no-op.
            if (mode == voiceResonantMode)
            {
                if (mode != "acoustic") return;
                mode = "legacy";
            }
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

        // The acoustic/mute group and equal-width mode buttons fill the band.
        // Reserve a warning seat only when populated; wrap it below when its
        // full text cannot fit comfortably. Narrow layouts stack the groups.
        private void LayoutVoicePresence()
        {
            if (voicePresence == null || voiceMasterLabel == null || voiceRouteWarning == null) return;
            VoicePresenceGeometry(voicePresence.Width, voicePresence.Height, true);
        }

        private int VoicePresenceGeometry(int width, int height, bool apply)
        {
            var modes = new[] { voiceModeLegacy, voiceModeAcoustic, voiceModeConversion, voiceModeResonance };
            int inset = Ui.S(14), vertical = Ui.S(8), rowH = Ui.S(32), gap = Ui.S(6), groupGap = Ui.S(18);
            int inner = Math.Max(1, width - inset * 2);
            int labelW = Math.Max(Ui.S(100), TextRenderer.MeasureText(voiceMasterLabel.Text, voiceMasterLabel.Font).Width);
            int toggleW = Ui.S(36), muteW = Math.Max(Ui.S(72), TextRenderer.MeasureText("Muted", voiceMuteButton.Font).Width + Ui.S(14));
            int leftW = labelW + Ui.S(5) + toggleW + Ui.S(10) + muteW;
            int modeMin = Math.Max(Ui.S(72), modes.Max(b => TextRenderer.MeasureText(b.Text, b.Font).Width) + Ui.S(12));
            bool stacked = inner < leftW + groupGap + modeMin * 4 + gap * 3;
            int modeZone = stacked ? inner : Math.Max(1, inner - leftW - groupGap);
            string warning = voiceRouteWarning.Text ?? "";
            bool hasWarning = warning.Length != 0;
            int warningW = Math.Min(Ui.S(250), Math.Max(0, modeZone - modeMin * 4 - gap * 3 - groupGap));
            bool inlineWarning = hasWarning && !stacked && warningW >= Ui.S(120) &&
                WrappedTextHeight(warning, voiceRouteWarning.Font, warningW, 0) <= rowH;
            if (inlineWarning) modeZone -= warningW + groupGap;
            int warningH = hasWarning && !inlineWarning ? WrappedTextHeight(warning, voiceRouteWarning.Font, inner, Ui.S(18)) + Ui.S(2) : 0;
            int preferred = vertical * 2 + rowH + (stacked ? gap + rowH : 0) + (warningH > 0 ? gap + warningH : 0);
            if (!apply) return preferred;
            int top = Math.Max(0, (height - preferred) / 2) + vertical;
            voiceMasterLabel.SetBounds(inset, top, labelW, rowH);
            voiceMasterToggle.SetBounds(voiceMasterLabel.Right + Ui.S(5), top + (rowH - Ui.S(20)) / 2, toggleW, Ui.S(20));
            voiceMuteButton.SetBounds(voiceMasterToggle.Right + Ui.S(10), top, muteW, rowH);
            int modeX = stacked ? inset : voiceMuteButton.Right + groupGap;
            int modeY = top + (stacked ? rowH + gap : 0);
            int net = Math.Max(4, modeZone - gap * 3);
            for (int i = 0; i < modes.Length; i++)
            {
                int a = net * i / 4, b = net * (i + 1) / 4;
                modes[i].Visible = true;
                modes[i].SetBounds(modeX + a + gap * i, modeY, b - a, rowH);
            }
            if (inlineWarning) voiceRouteWarning.SetBounds(modeX + modeZone + groupGap, top, warningW, rowH);
            else if (hasWarning) voiceRouteWarning.SetBounds(inset, modeY + rowH + gap, inner, warningH);
            else voiceRouteWarning.SetBounds(0, 0, 0, 0);
            voiceRouteWarning.Visible = hasWarning;
            return preferred;
        }

        private string VoiceFeedbackWarning()
        {
            if (string.Equals(voiceInputDevice ?? "", voiceOutputDevice ?? "", StringComparison.OrdinalIgnoreCase))
                return "Input and output match. Use a virtual cable for output and headphones to monitor.";
            return null;
        }

        // Speech profiles has custom rounded chrome. Painting it through a
        // plain FlowLayoutPanel exposed the rectangular background erase before
        // its Paint handler redrew the rounded plate, especially while scrolling.
        private sealed class SpeechProfileCard : FlowLayoutPanel
        {
            public SpeechProfileCard()
            {
                SetStyle(ControlStyles.UserPaint | ControlStyles.AllPaintingInWmPaint |
                    ControlStyles.OptimizedDoubleBuffer | ControlStyles.ResizeRedraw, true);
                DoubleBuffered = true;
            }

            internal bool BufferedPaint { get { return GetStyle(ControlStyles.UserPaint | ControlStyles.AllPaintingInWmPaint | ControlStyles.OptimizedDoubleBuffer); } }

            protected override void OnPaintBackground(PaintEventArgs e) { }

            protected override void OnPaint(PaintEventArgs e)
            {
                var g = e.Graphics;
                using (var brush = new SolidBrush(Prism.Panel)) g.FillRectangle(brush, ClientRectangle);
                if (Width > 1 && Height > 1)
                {
                    g.SmoothingMode = SmoothingMode.AntiAlias;
                    using (var path = Ui.Rounded(new Rectangle(0, 0, Width - 1, Height - 1), Ui.S(10)))
                    {
                        Ui.FillPath(g, path, BackColor);
                        Ui.StrokePath(g, path, Ui.Blend(Prism.Edge, Ui.Ink, .15), 1);
                    }
                }
                base.OnPaint(e);
            }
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
            var row = new SpeechProfileCard { Width = TuningWidth, AutoSize = true, AutoSizeMode = AutoSizeMode.GrowAndShrink,
                BackColor = cardFill, WrapContents = true, Margin = new Padding(0, Ui.S(4), 0, Ui.S(4)),
                Padding = new Padding(pad, Ui.S(8), padRight, Ui.S(4)) };
            row.Controls.Add(new Label { Text = "Speech profiles", Font = Ui.Small, ForeColor = Ui.Muted, BackColor = cardFill,
                AutoSize = false, Width = displayW - Ui.S(2), Height = Ui.S(18), UseMnemonic = false,
                TextAlign = ContentAlignment.MiddleLeft, Margin = new Padding(Ui.S(2), 0, 0, Ui.S(4)) });
            Action<string, string, VoiceUserPresetEntry> add = (label, id, userEntry) => {
                bool active = string.Equals(voiceAcousticPreset ?? "", id ?? "", StringComparison.OrdinalIgnoreCase);
                var button = new FluxButton { Text = label, Kind = active ? FluxButtonKind.Primary : FluxButtonKind.Secondary,
                    BackColor = cardFill, Font = Ui.ButtonSmall, Width = cellW, Height = Ui.S(34), Margin = new Padding(0, 0, gap, gap),
                    HoverForeColor = Ui.Gold, Tag = id, AccessibleName = "Apply acoustic profile " + label };
                if (userEntry == null) button.Click += (s, e) => VoiceApplyNamedProfile(id);
                else
                {
                    button.Click += (s, e) => VoiceApplyUserPreset(userEntry);
                    var menu = new ContextMenuStrip();
                    menu.Items.Add(new ToolStripMenuItem(userEntry.Name) { Enabled = false });
                    menu.Items.Add(new ToolStripSeparator());
                    menu.Items.Add("Remove preset", null, (s, e) => VoiceRemoveUserPreset(userEntry));
                    Ui.StyleMenu(menu);
                    button.ContextMenuStrip = menu;
                    button.Disposed += (s, e) => menu.Dispose();
                }
                hints.SetToolTip(button, userEntry != null ? "Apply your saved preset. Right-click to remove it." :
                    id.StartsWith("flux-", StringComparison.Ordinal)
                    ? "FLUXFORM speech profile. Ambience stays off."
                    : "DEFREAL factory preset. Values come from the native preset table.");
                row.Controls.Add(button);
            };
            add("Natural", "flux-neutral", null);
            add("Conversation", "flux-conversation", null);
            add("Broadcast", "flux-broadcast", null);
            add("Close / warm", "flux-close-warm", null);
            add("Natural Presence", "Natural Presence", null);
            add("Casual Headset", "Casual Headset", null);
            add("Lived-In Room", "Lived-In Room", null);
            add("Warm Broadcast", "Warm Broadcast", null);
            add("Across the Room", "Across the Room", null);
            foreach (var userPreset in VoiceUserPresets())
            {
                string caption = VoiceFactoryPresetName(userPreset.Name) ? "Custom · " + userPreset.Name : userPreset.Name;
                add(caption, userPreset.Name, userPreset);
            }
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
                    SyncVoiceTuningControls();
                    SyncVoiceProfileSelection();
                    RefreshVoicePresenceState();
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
            int y = Math.Max(Ui.S(28), (voiceRoute.Height - h + Ui.S(30)) / 2);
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
            var labels = new[] { "Microphone", "Voice model", "Output" };
            var icons = new[] { FluxIcon.Microphone, FluxIcon.Person, FluxIcon.Wave };
            var boxes = new Control[] { voiceMicBox, voiceModelBox, voiceOutBox };
            bool live = voiceRouteLive;
            for (int i = 0; i < 3; i++)
            {
                var box = boxes[i];
                int icon = Ui.S(20);
                int labelTop = box.Top - Ui.S(30);
                FluxIcons.Draw(g, icons[i], new Rectangle(box.Left + Ui.S(2), labelTop + Ui.S(4), icon, icon), Ui.Gold, Math.Max(1.5f, Ui.S(1.5f)));
                TextRenderer.DrawText(g, labels[i], Ui.BodyStrong, new Rectangle(box.Left + icon + Ui.S(10), labelTop, box.Width, Ui.S(28)), Prism.Text,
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
        // Short honest label for a not-ready voice path. The voxtrix folder
        // can exist while the installation is version-incompatible, missing
        // its manifest, missing the native host, or missing only some neural
        // assets — none of those states is "not installed", and the chip,
        // level history and button tooltips must not flatten them into it.
        private string VoiceNotReadyLabel(bool acoustic)
        {
            if (!Directory.Exists(VoiceRoot))
                return VoiceUsingDeveloperOverride ? "Add-on override path missing" : "Add-on not installed";
            string native = VoiceNativeProblem();
            if (native != null)
            {
                if (native.IndexOf("incompatible", StringComparison.OrdinalIgnoreCase) >= 0) return "Add-on incompatible";
                if (native.IndexOf("layout", StringComparison.OrdinalIgnoreCase) >= 0) return "Add-on layout unsupported";
                if (native.IndexOf("native host", StringComparison.OrdinalIgnoreCase) >= 0) return "Native host missing";
                return "Add-on incomplete";
            }
            if (!acoustic)
            {
                string neural = VoiceNeuralProblem();
                if (neural != null)
                {
                    if (neural.IndexOf("RMVPE", StringComparison.OrdinalIgnoreCase) >= 0) return "Pitch model missing";
                    if (neural.IndexOf("HuBERT", StringComparison.OrdinalIgnoreCase) >= 0) return "Extraction asset missing";
                    return "Neural runtime incomplete";
                }
            }
            return "Voice runtime not ready";
        }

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
                    action = helper ? "Get voice models" : "Use acoustic mode";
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
            using (var dialog = new FluxPathDialog(FluxPathDialog.Purpose.Open) { Filter = "RVC voice model (*.pth)|*.pth|All files (*.*)|*.*",
                Title = "Choose a voice model you are authorized to use" })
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
            SelectVoicePair(path);
            Remember(); Title(); RefreshContextChips();
            VoiceAudit.Log("model_selected", "model", Path.GetFileNameWithoutExtension(path ?? ""),
                "conversion_running", VoiceConversionRunning());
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
            menu.Items.Add(new ToolStripMenuItem("Index: " + VoiceIndexDescription(entry)) { Enabled = false });
            menu.Items.Add("Choose retrieval index...", null, (s, e) => EditVoiceIndex(entry, "choose"));
            menu.Items.Add("Clear retrieval index", null, (s, e) => EditVoiceIndex(entry, ""));
            menu.Items.Add("Automatic retrieval index", null, (s, e) => EditVoiceIndex(entry, null));
            menu.Items.Add(new ToolStripSeparator());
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
            using (var form = new FluxInputDialog(title, heading, note, initial, action, normalize))
                return form.ShowDialog(this) == DialogResult.OK ? form.Result : null;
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
                SelectVoicePair(null);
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
            bool managed = !VoiceUsingDeveloperOverride && ComponentLayout.IsServiceRoot(ComponentLayout.Managed(root)) &&
                File.Exists(Path.Combine(root, "updater", "FLUXFORM.Updater.exe"));
            var folder = new FluxButton { Text = "Open FLUXFORM folder", Icon = FluxIcon.External, Kind = FluxButtonKind.Outline, BackColor = Prism.Panel,
                Width = Ui.S(210), Height = Ui.S(40), TextAlignCenteredWithIcon = true };
            if (managed)
            {
                folder.Text = "Manage components";
                folder.Icon = FluxIcon.Settings;
                folder.Kind = FluxButtonKind.Primary;
            }
            folder.Click += (s, e) => {
                if (managed) { Navigate("Components"); return; }
                try { System.Diagnostics.Process.Start("explorer.exe", "\"" + root.TrimEnd('\\') + "\""); }
                catch (Exception error) { SetStatus("Could not open the folder. " + error.Message, true); }
            };
            hints.SetToolTip(folder, managed ? "Review Voice Conversion in Settings › Components. Opening the page makes no changes." :
                "Extract the matching add-on so the voxtrix folder sits beside engine, then choose Check again.");
            var recheck = new FluxButton { Text = "Check again", Icon = FluxIcon.Reset, Kind = FluxButtonKind.Secondary, BackColor = Prism.Panel,
                Width = Ui.S(145), Height = Ui.S(40), TextAlignCenteredWithIcon = true };
            recheck.Click += (s, e) => { voiceSetupKey = null; RefreshVoiceStudio(); };
            var surface = new VoiceSetupSurface(folder, recheck) {
                Problem = problem, AddOnAbsent = absent, ManagedInstall = managed, VersionText = Version, BackColor = Prism.Panel };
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

        private void RefreshVoicePresenceState()
        {
            if (voiceModeLegacy == null) return;
            bool updating = voiceUpdatingControls;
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
            string warning = feedback ?? (namedPreset ? voiceAcousticPreset : "");
            bool warningChanged = voiceRouteWarning.Text != warning;
            if (warningChanged) voiceRouteWarning.Text = warning;
            voiceRouteWarning.ForeColor = feedback != null ? Ui.Warning : Ui.Muted;
            voiceRouteWarning.Visible = feedback != null || namedPreset;
            voiceUpdatingControls = updating;
            UpdateVoiceSyncClickPresentation();
            if (warningChanged && voicePresenceExpanded && voicePresence.Visible) LayoutVoiceStudio();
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
                bool modelAction = action == "Get voice models";
                voiceNextAction.Kind = modelAction ? FluxButtonKind.Primary : FluxButtonKind.Ghost;
                voiceNextAction.Icon = modelAction ? FluxIcon.External : FluxIcon.None;
                voiceNextAction.Enabled = !voiceModelHelperRunning;
                hints.SetToolTip(voiceNextAction, modelAction ?
                    "Opens GET-VOXTRIX-MODELS.cmd with administrator approval, downloads the pinned RMVPE weight, and verifies its bytes and SHA-256." : "");
                voiceNextHandler = handler;
                voiceUpdatingControls = true;
                RefreshVoicePresenceState();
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
        private void VoiceStudioTelemetry(VoxtrixHost.Telemetry t, bool received = false)
        {
            if (voiceStudio == null || voiceStudio.IsDisposed) return;
            if (voiceTruth != null && !voiceTruth.IsDisposed) voiceTruth.SetTelemetry(t);
            VoiceCalibRefresh(t);
            bool acoustic = voiceResonantMode == "acoustic";
            bool addonReady = acoustic ? VoiceNativeProblem() == null : VoiceRuntimeProblem() == null;
            bool startedByUs = VoiceConversionRunning();
            bool running = startedByUs && t != null && t.Running;
            bool stale = running && (DateTime.UtcNow - t.ReceivedUtc).TotalSeconds > 2;
            bool muted = VoiceProgramMutedEffective || (running && t.OutputMute);
            bool failed = startedByUs && t != null && (t.EngineState == "Failed" || !string.IsNullOrEmpty(t.EngineError) || t.NeuralState == "failed");
            bool outputLive = running && !stale && !failed && !muted && (acoustic || (t.NeuralActive && t.NeuralState == "ready"));
            double resonance = VoiceResonanceActivity(addonReady, running, startedByUs, t);
            voiceChip.ResonanceActivity = resonance;
            voiceHistory.ResonanceActivity = resonance;
            string outputName = string.IsNullOrEmpty(voiceOutputDevice) ? "system default output" :
                (voiceOutputs.FirstOrDefault(d => d.Id == voiceOutputDevice) ?? new VoxtrixHost.DeviceInfo { Name = "selected output" }).Name;
            if (running && !stale)
            {
                // Passthrough intensity = the measured fraction of this
                // telemetry interval's processed blocks that carried raw room
                // sound. converted_blocks counts EVERY worker-processed
                // block, so passed/converted is a true time fraction; counter
                // resets on conversion restart yield negative deltas and are
                // simply re-baselined.
                double passIntensity = 0.0;
                if (voicePrevBlocks >= 0)
                {
                    long dBlocks = t.NeuralBlocks - voicePrevBlocks;
                    long dPassed = t.AmbientPassedBlocks - voicePrevPassed;
                    if (dBlocks > 0 && dPassed > 0)
                        passIntensity = Math.Min(1.0, (double)dPassed / dBlocks);
                }
                if (received)
                {
                    voicePrevBlocks = t.NeuralBlocks;
                    voicePrevPassed = t.AmbientPassedBlocks;
                    voiceHistory.Push(t.InputRmsDb, outputLive ? t.OutputRmsDb : -90, outputLive ? passIntensity : 0);
                    voiceMicMeter.SetLevel(t.InputRmsDb);
                    if (outputLive) voiceOutMeter.SetLevel(t.OutputRmsDb);
                }
                if (!outputLive) voiceOutMeter.Idle();
                voiceOutMeter.AccessibleName = outputLive && t.OutputPeakDb > -0.5 ? "Output level, clipping" : "Converted voice level";
            }
            else
            {
                voiceOutMeter.AccessibleName = "Converted voice level";
                voiceHistory.IdleText = stale ? "Waiting for fresh voice levels" : !addonReady ? VoiceNotReadyLabel(acoustic) + " — no signal is measured" : "Conversion stopped — no signal is measured";
                voiceHistory.Idle();
                voicePrevBlocks = voicePrevPassed = -1;
                voiceMicMeter.Idle();
                voiceOutMeter.Idle();
            }
            string chip; PrismTone tone;
            double loadFraction = -1;
            if (!addonReady) { chip = VoiceNotReadyLabel(acoustic); tone = PrismTone.Warning; }
            else if (startedByUs && privacyCut) { chip = "Privacy cut · Ctrl+M to resume"; tone = PrismTone.Warning; }
            else if (failed) { chip = "Conversion failed — output is silent"; tone = PrismTone.Fault; }
            else if (stale) { chip = "Voice telemetry stale"; tone = PrismTone.Warning; }
            else if (running && muted) { chip = "Muted — output is silent"; tone = PrismTone.Idle; }
            else if (outputLive && t.AmbientEnabled && t.AmbientOpen && !voiceSynthetic)
            { chip = "Ambient passthrough live"; tone = PrismTone.Warning; }
            else if (acoustic && running) { chip = voiceSynthetic ? "Acoustic · synthetic source" : "Acoustic live"; tone = PrismTone.Live; }
            else if (outputLive) { chip = voiceSynthetic ? "Converting · synthetic test source" : "Conversion active"; tone = PrismTone.Live; CompleteTip("voice_model_load"); }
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
                    ShowFirstTip("voice_model_load", "First load may take several minutes. Restarting starts over. Output stays silent until ready.", voiceChip);
                }
            }
            else if (startedByUs) { chip = acoustic ? "Starting acoustics…" : "Starting conversion…"; tone = PrismTone.Busy; }
            else if (!acoustic && t != null && t.PrewarmState == "ready")
            { chip = "Voice model preloaded — conversion skips the load wait"; tone = PrismTone.Idle; }
            else if (!acoustic && t != null && t.PrewarmState == "loading")
            {
                int pstep = t.PrewarmLoadStep, psteps = Math.Max(1, t.NeuralLoadSteps);
                chip = pstep > 0 ? "Preloading voice model in background · step " + pstep + " of " + psteps :
                    "Preloading voice model in background";
                tone = PrismTone.Busy;
                if (pstep > 0) loadFraction = Math.Min(1.0, (double)pstep / psteps);
            }
            else { chip = acoustic ? "Acoustics stopped" : "Conversion stopped"; tone = PrismTone.Idle; }
            voiceChip.Set(chip, tone);
            voiceChip.Progress = loadFraction;

            string outText; PrismTone outTone;
            if (!addonReady) { outText = "Voice output unavailable"; outTone = PrismTone.Idle; }
            else if (startedByUs && privacyCut) { outText = "Privacy cut · output silent"; outTone = PrismTone.Warning; }
            else if (failed) { outText = "Conversion failed · output silent"; outTone = PrismTone.Fault; }
            else if (stale) { outText = "Output status unknown"; outTone = PrismTone.Warning; }
            else if (startedByUs && muted) { outText = "Program output muted"; outTone = PrismTone.Idle; }
            else if (acoustic && running)
            {
                string clip = t.OutputPeakDb > -0.5 ? " · output peak is clipping" : "";
                outText = (voiceSynthetic ? "Synthetic acoustic source" : "Delivering processed microphone to " + outputName) + clip;
                outTone = voiceSynthetic ? PrismTone.Busy : PrismTone.Live;
            }
            else if (outputLive)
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
                !addonReady ? VoiceNotReadyLabel(acoustic) + " — resolve the voice runtime first." :
                acoustic ? "Processes the microphone with no voice model." :
                !canStart ? "Choose a voice model first." :
                "Starts converting your microphone into the selected model on " + outputName + ".");
            voiceTestButton.Enabled = addonReady;
            bool routeLive = outputLive && !acoustic;
            if (routeLive != voiceRouteLive)
            {
                voiceRouteLive = routeLive;
                voiceRoute.Invalidate();
            }
            if (headerVoice != null)
            {
                bool converting = VoiceConversionRunning();
                bool stripCarriesVoice = destination == DestStudio && voiceStripShown;
                if (headerVoice.Visible != (converting && destination != DestVoice && !stripCarriesVoice)) RefreshSessionPresentation();
            }
            RefreshVoiceStrip();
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
            menu.Items.Add(new ToolStripSeparator());
            var prewarmToggle = new ToolStripMenuItem("Preload voice model in background") { Checked = voicePrewarmEnabled,
                ToolTipText = "When the voice studio opens, the model loads in the background so conversion starts without the wait. Uses memory and GPU while parked; the host releases it after ten idle minutes." };
            prewarmToggle.Click += (s, e) => { voicePrewarmEnabled = !voicePrewarmEnabled; Remember(); RefreshVoiceStudio(); };
            menu.Items.Add(prewarmToggle);
            string wizardGate = VoiceNativeProblem();
            var wizard = new ToolStripMenuItem("Voice setup wizard…") {
                Enabled = wizardGate == null,
                ToolTipText = wizardGate == null ?
                    "Check devices, runtime, room noise and speech levels." :
                    "Available once the voice add-on is correctly installed. " + wizardGate };
            wizard.Click += (s, e) => ShowFirstVoiceWizard(false);
            menu.Items.Add(wizard);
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

        private void SyncVoiceProfileSelection()
        {
            if (voiceTuningContent == null || voiceTuningContent.IsDisposed) return;
            Action<Control> scan = null;
            scan = parent => {
                foreach (Control child in parent.Controls)
                {
                    var button = child as FluxButton;
                    if (button != null && button.AccessibleName != null &&
                        button.AccessibleName.StartsWith("Apply acoustic profile ", StringComparison.Ordinal))
                    {
                        string id = button.Tag as string ?? "";
                        bool active = string.Equals(voiceAcousticPreset ?? "", id, StringComparison.OrdinalIgnoreCase);
                        var wanted = active ? FluxButtonKind.Primary : FluxButtonKind.Secondary;
                        if (button.Kind != wanted) button.Kind = wanted;
                        if (button.Selected != active) button.Selected = active;
                    }
                    scan(child);
                }
            };
            scan(voiceTuningContent);
        }

        private double VoiceTuningParameterValue(string key)
        {
            switch (key)
            {
                case "voice_output_volume": return voiceOutputVolume;
                case "voice_pitch": return voicePitch;
                case "voice_formant": return voiceFormant;
                case "voice_index_rate": return voiceIndexRate;
                case "voice_rms_mix": return voiceRmsMix;
                case "voice_block_ms": return voiceBlockMs;
                case "voice_crossfade_ms": return voiceCrossfadeMs;
                case "voice_extra_ms": return voiceExtraMs;
                case "voice_latency_blocks": return voiceLatencyBlocks;
                case "voice_output_delay_ms": return voiceOutputDelayMs;
                case "video_delay_ms": return CleanOutputHost.VideoDelayMs;
                case "voice_monitor_gain": return voiceMonitorGainDb;
                case "voice_realism": return VoiceChainNumber("", "realism", 0);
                case "voice_master_amount": return VoiceChainNumber("", "master_amount", 1);
                case "voice_input_gain": return VoiceChainNumber("", "input_gain_db", 0);
                case "voice_output_gain": return VoiceChainNumber("", "output_gain_db", 0);
                case "voice_mic_color": return VoiceChainNumber("micprint", "color_amount", 1);
                case "voice_mic_compression": return VoiceChainNumber("micprint", "compression", 0);
                case "voice_human_compression": return VoiceChainNumber("humanize", "compression", 0.35);
                case "voice_human_wander": return VoiceChainNumber("humanize", "wander", 0.25);
                case "voice_distance": return VoiceChainNumber("proximity", "manual_distance_m", 0.35);
                case "voice_angle": return VoiceChainNumber("proximity", "manual_angle_deg", 0);
                case "voice_direct_trim": return VoiceChainNumber("proximity", "direct_trim_db", 0);
                case "voice_room_coupling": return VoiceChainNumber("proximity", "room_coupling", 0.8);
                case "voice_room_level": return VoiceChainNumber("roomspace", "level", 0.5);
                case "voice_room_tail": return VoiceChainNumber("roomspace", "tail_level", 0.5);
                case "voice_room_decay": return VoiceChainNumber("roomspace", "decay_scale", 1);
                case "voice_motion_activity": return VoiceChainNumber("motion", "activity", 0.35);
                case "voice_motion_range": return VoiceChainNumber("motion", "range", 0.7);
                case "voice_sonitrix_intensity": return VoiceChainNumber("sonitrix", "intensity", 1);
                default: return double.NaN;
            }
        }

        private bool VoiceTuningToggleValue(string key)
        {
            switch (key)
            {
                case "voice_monitor_enabled": return voiceMonitorEnabled;
                case "voice_monitor_muted": return voiceMonitorMuted;
                case "voice_noise_suppress": return voiceNoiseSuppress;
                case "voice_echo_cancel": return voiceEchoCancel;
                case "voice_ambient_passthrough": return voiceAmbientPassthrough;
                case "voice_codec_preview": return voiceCodecPreview;
                case "voice_motion_enabled": return VoiceChainFlag("motion", "enabled", true);
                case "voice_sonitrix_enabled": return VoiceChainFlag("sonitrix", "enabled", false);
                case "voice_ambience_enabled": return VoiceChainFlag("ambience", "enabled", true);
                case "voice_synthetic": return voiceSynthetic;
                default: return false;
            }
        }

        // Refresh control values in place after a profile/preset is applied.
        // Rebuilding the sheet here recreates dozens of native windows and is
        // visible as a flicker; the controls already know how to update silently.
        private void SyncVoiceTuningControls()
        {
            if (voiceTuningContent == null || voiceTuningContent.IsDisposed) return;
            bool updating = voiceUpdatingControls;
            voiceUpdatingControls = true;
            try
            {
                Action<Control> scan = null;
                scan = parent => {
                    foreach (Control child in parent.Controls)
                    {
                        var precision = child as PrecisionControl;
                        if (precision != null)
                        {
                            double value = VoiceTuningParameterValue(precision.ParameterKey);
                            if (!double.IsNaN(value)) precision.SetValueSilently(value);
                        }
                        var toggle = child as FluxToggle;
                        if (toggle != null)
                        {
                            string key = toggle.Tag as string;
                            if (!string.IsNullOrEmpty(key)) toggle.Checked = VoiceTuningToggleValue(key);
                        }
                        scan(child);
                    }
                };
                scan(voiceTuningContent);
            }
            finally { voiceUpdatingControls = updating; }
        }

        private void SetVoiceSyncClicksActive(bool active)
        {
            voiceSyncClicksActive = active;
            UpdateVoiceSyncClickPresentation();
        }

        private void UpdateVoiceSyncClickPresentation()
        {
            if (voiceSyncClicksButton == null || voiceSyncClicksButton.IsDisposed) return;
            voiceSyncClicksButton.Kind = voiceSyncClicksActive ? FluxButtonKind.Accent : FluxButtonKind.Secondary;
            voiceSyncClicksButton.AccessibleName = voiceSyncClicksActive ?
                "Sync-test clicks, currently repeating once per second" : "Start sync-test clicks";
            if (voiceStopClicksButton != null && !voiceStopClicksButton.IsDisposed)
            {
                voiceStopClicksButton.AttentionPulse = voiceSyncClicksActive;
                voiceStopClicksButton.AccessibleName = voiceSyncClicksActive ? "Stop the repeating sync-test clicks" : "Stop sync-test clicks";
            }
        }

        private void VoiceTuningHeading(string text)
        {
            voiceTuningContent.Controls.Add(new Label { Text = text, Font = Ui.Subhead, ForeColor = Ui.Gold, BackColor = Prism.Panel,
                AutoSize = false, Width = TuningWidth, Height = Ui.S(30), UseMnemonic = false, Margin = new Padding(0, Ui.S(10), 0, Ui.S(2)),
                TextAlign = ContentAlignment.BottomLeft });
        }

        private void VoiceTuningToggle(string label, string detail, bool value, Action<bool> change, bool enabled, string key = null)
        {
            int textWidth = Math.Max(Ui.S(120), TuningWidth - Ui.S(56));
            int subHeight = Math.Max(Ui.S(22), WrappedTextHeight(detail, Ui.Small, textWidth, Ui.S(22)) + Ui.S(2));
            var row = new Panel { Width = TuningWidth, Height = Ui.S(32) + subHeight + Ui.S(8), BackColor = Prism.Panel, Margin = new Padding(0, 0, 0, Ui.S(4)) };
            var text = new Label { Text = label, Font = Ui.Body, ForeColor = Prism.Text, BackColor = Prism.Panel, UseMnemonic = false,
                AutoSize = false, Left = 0, Top = Ui.S(6), Height = Ui.S(22), Width = textWidth };
            var sub = new Label { Text = detail, Font = Ui.Small, ForeColor = Ui.Muted, BackColor = Prism.Panel, UseMnemonic = false,
                AutoSize = false, Left = 0, Top = Ui.S(30), Height = subHeight, Width = textWidth };
            var toggle = new FluxToggle { Checked = value, BackColor = Prism.Panel, AccessibleName = label + ". " + detail, Enabled = enabled, Tag = key };
            toggle.Size = new Size(Ui.S(36), Ui.S(20));
            toggle.Location = new Point(row.Width - toggle.Width - Ui.S(4), Ui.S(10));
            toggle.CheckedChanged += (s, e) => { if (!voiceUpdatingControls) change(toggle.Checked); };
            AdjacentTip.Attach(toggle, detail);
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
            add("Advanced", false, "Adjust presence, color, space, motion, streaming and expert settings.");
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
            voiceTruth = null;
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
            VoiceParam("voice_output_volume", "Output volume (%)", 0, 100, voiceOutputVolume, 90, 0,
                "Level of the converted voice on the output and the monitor. Applies live.",
                v => { voiceOutputVolume = v; VoiceApplyLive(); }, false);
            if (voiceSynthetic)
                VoiceTuningToggle("Synthetic test source", running
                    ? "Test audio is silent. Stop the session to switch to microphone input."
                    : "Turn off to use your microphone and hear the converted voice on your next start.",
                    true, v => { voiceSynthetic = v; Remember(); RefreshVoiceStudio(); }, !running, "voice_synthetic");
            VoiceTuningToggle("Hear myself (monitoring)", voiceSynthetic
                ? "Saved for your next microphone session. Use headphones to avoid feedback."
                : "Plays your converted voice on the monitor output. Use headphones to avoid feedback.",
                voiceMonitorEnabled, v => { voiceMonitorEnabled = v; VoiceApplyMonitor(); }, true, "voice_monitor_enabled");
            VoiceTuningToggle("Mute monitoring", "Silences your headphones while monitoring is on. You can set this before enabling monitoring.",
                voiceMonitorMuted, v => { voiceMonitorMuted = v; VoiceApplyMonitor(); }, true, "voice_monitor_muted");
            VoiceTuningHeading("Routing");
            string routingGuidance = "Microphone → FLUXFORM → virtual-cable playback endpoint. In Discord, choose that cable's recording endpoint as the input. Listen on headphones, not on the same device as the microphone. Codec preview, when enabled, is monitor-only and is not Discord's processor.";
            voiceTuningContent.Controls.Add(new Label {
                Text = routingGuidance,
                Font = Ui.Small, ForeColor = Ui.Muted, BackColor = Prism.Panel, AutoSize = false, Width = TuningWidth,
                Height = WrappedTextHeight(routingGuidance, Ui.Small, TuningWidth, Ui.S(40)) + Ui.S(4),
                UseMnemonic = false, Margin = new Padding(0, 0, 0, Ui.S(4)) });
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
                voiceNoiseSuppress, v => { voiceNoiseSuppress = v; VoiceApplyLive(); }, true, "voice_noise_suppress");
            VoiceTuningToggle("Echo cancellation", "Only needed when speakers play near the mic. Realtime mode.",
                voiceEchoCancel, v => { voiceEchoCancel = v; VoiceApplyLive(); }, true, "voice_echo_cancel");
            VoiceTuningToggle("Ambient passthrough", "Passes room sounds unconverted. Brief whispers or steady humming may reveal your real voice.",
                voiceAmbientPassthrough, v => { voiceAmbientPassthrough = v; VoiceApplyLive(); }, true, "voice_ambient_passthrough");
            VoiceTuningToggle("Codec preview on monitor", "Isolated local Opus audition at 64 kbps mono. It does not enter the transmitted output.",
                voiceCodecPreview, v => { voiceCodecPreview = v; Remember(); try { lock (voiceHostLock) { if (voxtrix != null && voxtrix.IsRunning) voxtrix.SetCodecPreview(v, 64, true); } } catch (Exception error) { SetStatus(error.Message, true); } }, true, "voice_codec_preview");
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
                "HUMANIZE compression amount. Voice is a separate later stage.",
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
                VoiceChainFlag("motion", "enabled", true), v => VoicePatchGroup("motion", "enabled", v), true, "voice_motion_enabled");
            VoiceParam("voice_motion_activity", "Activity", 0, 1, VoiceChainNumber("motion", "activity", 0.35), 0.2, 2,
                "How often the simulated position changes.",
                v => VoicePatchGroup("motion", "activity", v), false);
            VoiceParam("voice_motion_range", "Range", 0, 1, VoiceChainNumber("motion", "range", 0.7), 0.5, 2,
                "How far those moves reach.",
                v => VoicePatchGroup("motion", "range", v), false);
            VoiceTuningHeading("Stream tuning");
            VoiceTuningToggle("Voice mastering", "Six-band EQ, compression, de-essing and peak protection. Independent of the acoustic master.",
                VoiceChainFlag("sonitrix", "enabled", false), v => VoicePatchGroup("sonitrix", "enabled", v), true, "voice_sonitrix_enabled");
            VoiceParam("voice_sonitrix_intensity", "Mastering intensity", 0, 1, VoiceChainNumber("sonitrix", "intensity", 1), 1, 2,
                "How strongly the selected mastering profile acts.",
                v => VoicePatchGroup("sonitrix", "intensity", v), false);
            VoiceSonitrixProfiles();
            VoiceTuningToggle("Ambience", "Optional tonal floor. Off for calls. This does not prove a real room.",
                VoiceChainFlag("ambience", "enabled", true), v => VoicePatchGroup("ambience", "enabled", v), true, "voice_ambience_enabled");
            VoiceTuningHeading("Test source");
            VoiceTuningToggle("Synthetic test source", "Feeds a generated tone through conversion. Uses no microphone and plays nothing.",
                voiceSynthetic, v => { voiceSynthetic = v; Remember(); RefreshVoiceStudio(); }, !running, "voice_synthetic");
        }

        private void DrawVoiceAdvanced(bool running)
        {
            VoiceTuningHeading("Retrieval index (optional)");
            var index = new FlowLayoutPanel { Width = TuningWidth, Height = Ui.S(40), BackColor = Prism.Panel, WrapContents = false };
            int active = VoiceModelIndex(voiceModelPath);
            var entry = active < 0 ? null : voiceModelHistory[active];
            string summary = voiceIdentityPair ? "Identity - " + (Path.GetFileName(voiceIndexPath) ?? "Off") : VoiceIndexDescription(entry);
            if (running && voxtrix != null && !VoicePathEqual(voxtrix.ConfiguredIndex, voiceIndexPath))
                summary = "Restart to apply - " + summary;
            var choose = new FluxButton { MarqueeEnabled = true, Text = summary, AccessibleName = "Choose retrieval index: " + summary,
                Kind = FluxButtonKind.Secondary, BackColor = Prism.Panel, Width = TuningWidth - Ui.S(82), Height = Ui.S(34), Enabled = entry != null };
            hints.SetToolTip(choose, summary + ". Choose a file here or select Automatic in model options.");
            choose.Click += (s, e) => EditVoiceIndex(entry, "choose");
            var clear = new FluxButton { Text = "Clear", Kind = FluxButtonKind.Ghost, BackColor = Prism.Panel, Width = Ui.S(68), Height = Ui.S(34), Enabled = entry != null };
            clear.Click += (s, e) => EditVoiceIndex(entry, "");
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
                "Delay voice to match video. Monitoring stays immediate.",
                v => { voiceOutputDelayMs = v; VoiceApplyLive(); }, false);
            VoiceParam("video_delay_ms", "Clean output video delay (ms)", 0, 5000, CleanOutputHost.VideoDelayMs, 0, 0,
                "Delays only the clean output video when the voice path is slower. Memory use grows with delay; beyond the bounded queue, oldest frames drop and the diagnostics line shows the effective queue.",
                v => { CleanOutputHost.VideoDelayMs = (int)Math.Round(v); Remember(); }, false);
            VoiceParam("voice_monitor_gain", "Monitor level (dB)", -40, 0, voiceMonitorGainDb, -12, 0,
                "Volume of Hear myself. Keep it low to avoid feedback.", v => { voiceMonitorGainDb = v; VoiceApplyMonitor(); }, false);
            voiceUpdatingControls = false;
            var sync = new FlowLayoutPanel { Width = TuningWidth, Height = Ui.S(84), BackColor = Prism.Panel, WrapContents = true };
            voiceSyncClicksButton = new FluxButton { Text = "Sync-test clicks", Kind = FluxButtonKind.Secondary, BackColor = Prism.Panel, Width = Ui.S(150), Height = Ui.S(34),
                AccessibleName = "Start sync-test clicks" };
            voiceSyncClicksButton.Click += (s, e) => {
                try
                {
                    lock (voiceHostLock) { VoiceEnsureHost(); voxtrix.SyncClick(true); }
                    SetVoiceSyncClicksActive(true);
                    SetStatus("Sync clicks: one burst per second through the voice output.", false);
                }
                catch (Exception error)
                {
                    SetVoiceSyncClicksActive(false);
                    SetStatus("Sync clicks unavailable. " + error.Message, true);
                }
            };
            voiceStopClicksButton = new FluxButton { Text = "Stop clicks", Kind = FluxButtonKind.Ghost, BackColor = Prism.Panel, Width = Ui.S(110), Height = Ui.S(34),
                AccessibleName = "Stop sync-test clicks" };
            voiceStopClicksButton.Click += (s, e) => StopSyncClicks();
            sync.Controls.Add(voiceSyncClicksButton);
            sync.Controls.Add(voiceStopClicksButton);
            var suggestSync = new FluxButton { Text = "Suggest video delay", Kind = FluxButtonKind.Secondary, BackColor = Prism.Panel, Width = Ui.S(160), Height = Ui.S(34),
                AccessibleName = "Suggest the in-process video delay from the measured voice latency" };
            suggestSync.Click += (s, e) => VoiceSuggestVideoDelay();
            hints.SetToolTip(suggestSync, "Sets the clean-output video delay to the measured voice latency plus your voice delay. In-process starting point only — receiver encode latency (OBS, Discord) is not included, so confirm with the sync-test clicks.");
            sync.Controls.Add(suggestSync);
            UpdateVoiceSyncClickPresentation();
            voiceTuningContent.Controls.Add(sync);

            BuildVoiceCalibrationSection(running);
            VoiceProfileRow();

            VoiceTuningHeading("Diagnostics");
            voiceStateValue = VoiceDiagLabel("Voice engine idle.");
            voiceNeuralValue = VoiceDiagLabel("Conversion inactive.");
            voicePerfValue = VoiceDiagLabel("—");
            voiceHealthValue = VoiceDiagLabel("—");
            var refresh = new FluxButton { Text = voiceDevicesQueried ? "Refresh audio devices" : "Find audio devices", Kind = FluxButtonKind.Secondary,
                BackColor = Prism.Panel, Width = TuningWidth, Height = Ui.S(36), Enabled = !running };
            refresh.Click += (s, e) => VoiceQueryDevices();
            voiceTuningContent.Controls.Add(refresh);
            voiceTruth = new VoiceTruthView { Width = TuningWidth, Margin = new Padding(0, Ui.S(8), 0, Ui.S(4)) };
            voiceTruth.Height = voiceTruth.PreferredHeight();
            hints.SetToolTip(voiceTruth, "Live levels and timings. A dash means no samples. Capture and device need hardware, monitor needs Hear myself, and remote needs codec preview.");
            voiceTuningContent.Controls.Add(voiceTruth);
            voiceTruth.SetTelemetry(voiceTelemetry);
            VoiceRefreshTelemetry();
        }

        // ------------------------------------------------------------------
        // Calibration wizard. Surfaces the native calibration engine: record
        // or import a speech reference, let the native evaluator measure
        // levels and codec-score mastering candidates, audition the
        // loudness-matched previews, then apply the recommendation through
        // the same validated acoustic patch path as every other chain edit.
        // ------------------------------------------------------------------

        private void BuildVoiceCalibrationSection(bool running)
        {
            VoiceTuningHeading("Calibration");
            var explainer = new Label {
                Text = "Record speech or import a WAV to tune your voice for streaming.",
                Font = Ui.Small, ForeColor = Ui.Muted, BackColor = Prism.Panel, AutoSize = false,
                Width = TuningWidth, Height = Ui.S(32), UseMnemonic = false, Margin = new Padding(0, 0, 0, Ui.S(4)) };
            explainer.Height = TextRenderer.MeasureText(explainer.Text, explainer.Font,
                new Size(Math.Max(1, explainer.Width - Ui.S(6)), int.MaxValue),
                TextFormatFlags.WordBreak | TextFormatFlags.NoPrefix).Height + Ui.S(6);
            voiceTuningContent.Controls.Add(explainer);

            bool realtime = running && !voiceSynthetic;
            string state = voiceTelemetry != null ? voiceTelemetry.CalibState : "idle";
            bool busy = state == "recording" || state == "importing" || state == "evaluating";

            var row = new FlowLayoutPanel { FlowDirection = FlowDirection.LeftToRight, WrapContents = true,
                AutoSizeMode = AutoSizeMode.GrowAndShrink, MaximumSize = new Size(TuningWidth, 0),
                AutoSize = true, BackColor = Prism.Panel, Margin = new Padding(0, 0, 0, Ui.S(4)) };
            voiceCalibRecord = new FluxButton { Text = "Record 90 s", Kind = FluxButtonKind.Secondary, BackColor = Prism.Panel,
                Width = Ui.S(96), Height = Ui.S(32), Enabled = realtime && !busy, Margin = new Padding(0, 0, Ui.S(6), 0),
                AccessibleName = "Record a live calibration reference" };
            hints.SetToolTip(voiceCalibRecord, realtime
                ? "Captures the calibrated input path while you speak naturally. Nothing is stored beyond the analysis; the capture never leaves the machine."
                : "Live recording needs the voice engine running on real hardware. You can still import a WAV.");
            voiceCalibRecord.Click += (s, e) => VoiceCalibrateRecord();
            voiceCalibImportBtn = new FluxButton { Text = "Import WAV", Kind = FluxButtonKind.Secondary, BackColor = Prism.Panel,
                Width = Ui.S(96), Height = Ui.S(32), Enabled = !busy, Margin = new Padding(0, 0, Ui.S(6), 0),
                AccessibleName = "Import a WAV calibration reference" };
            hints.SetToolTip(voiceCalibImportBtn, "Mono or stereo WAV up to 120 seconds. Speech representative of how you perform — analysis and rendering happen locally.");
            voiceCalibImportBtn.Click += (s, e) => VoiceCalibrateImport();
            voiceCalibCancelBtn = new FluxButton { Text = "Cancel", Kind = FluxButtonKind.Ghost, BackColor = Prism.Panel,
                Width = Ui.S(70), Height = Ui.S(32), Enabled = busy, AccessibleName = "Cancel calibration" };
            voiceCalibCancelBtn.Click += (s, e) => VoiceCalibrateCancel();
            row.Controls.Add(voiceCalibRecord);
            row.Controls.Add(voiceCalibImportBtn);
            row.Controls.Add(voiceCalibCancelBtn);
            voiceTuningContent.Controls.Add(row);

            voiceCalibStatus = new Label { Text = "", Font = Ui.Small, ForeColor = Ui.Spectral, BackColor = Prism.Panel,
                AutoSize = false, Width = TuningWidth, Height = Ui.S(18), UseMnemonic = false, Margin = new Padding(0, 0, 0, Ui.S(2)) };
            voiceTuningContent.Controls.Add(voiceCalibStatus);
            voiceCalibResult = new Label { Text = "", Font = Ui.Small, ForeColor = Ui.Muted, BackColor = Prism.Panel,
                AutoSize = false, Width = TuningWidth, Height = Ui.S(92), UseMnemonic = false, Margin = new Padding(0, 0, 0, Ui.S(4)) };
            voiceCalibResult.Visible = false;
            voiceCalibResult.TextChanged += delegate { voiceCalibResult.Visible = voiceCalibResult.Text.Length > 0; };
            voiceTuningContent.Controls.Add(voiceCalibResult);

            var previewRow = new FlowLayoutPanel { FlowDirection = FlowDirection.LeftToRight, WrapContents = true,
                AutoSizeMode = AutoSizeMode.GrowAndShrink, MaximumSize = new Size(TuningWidth, 0),
                AutoSize = true, BackColor = Prism.Panel, Margin = new Padding(0, 0, 0, Ui.S(4)) };
            voiceCalibPreviewBtns.Clear();
            string[] names = { "A original", "B calibrated", "C orig codec", "D calib codec" };
            string[] tips = {
                "The reference excerpt exactly as captured, loudness-matched for a fair comparison.",
                "The excerpt through the recommended mastering — the same loudness, so differences are character, not volume.",
                "The original through the codec roundtrip: what listeners receive today.",
                "The calibrated version through the codec roundtrip: what listeners would receive.",
            };
            for (int i = 0; i < 4; i++)
            {
                int index = i;
                var btn = new FluxButton { Text = names[i], Kind = FluxButtonKind.Ghost, BackColor = Prism.Panel,
                    Width = TextRenderer.MeasureText(names[i], Ui.Button).Width + Ui.S(30), Height = Ui.S(32), Enabled = false, Margin = new Padding(0, 0, Ui.S(4), Ui.S(4)),
                    AccessibleName = "Play calibration preview " + names[i] };
                hints.SetToolTip(btn, tips[i]);
                btn.Click += (s, e) => VoiceCalibPlay(index);
                voiceCalibPreviewBtns.Add(btn);
                previewRow.Controls.Add(btn);
            }
            voiceTuningContent.Controls.Add(previewRow);

            var abHeading = new Label { Text = "Test a recording with your current settings offline.",
                Font = Ui.Small, ForeColor = Ui.Muted, BackColor = Prism.Panel, AutoSize = false,
                Width = TuningWidth, Height = Ui.S(30), UseMnemonic = false, Margin = new Padding(0, Ui.S(6), 0, Ui.S(2)) };
            abHeading.Height = TextRenderer.MeasureText(abHeading.Text, abHeading.Font, new Size(TuningWidth - Ui.S(8), int.MaxValue),
                TextFormatFlags.NoPrefix | TextFormatFlags.WordBreak).Height + Ui.S(5);
            voiceTuningContent.Controls.Add(abHeading);
            var abRow = new FlowLayoutPanel { FlowDirection = FlowDirection.LeftToRight, WrapContents = true,
                MaximumSize = new Size(TuningWidth, 0), AutoSizeMode = AutoSizeMode.GrowAndShrink,
                AutoSize = true, BackColor = Prism.Panel, Margin = new Padding(0, 0, 0, Ui.S(2)) };
            var abRender = new FluxButton { Text = "Choose WAV…", Kind = FluxButtonKind.Secondary, BackColor = Prism.Panel,
                Width = Ui.S(100), Height = Ui.S(30), Margin = new Padding(0, 0, Ui.S(5), 0),
                AccessibleName = "Render an offline A/B comparison" };
            hints.SetToolTip(abRender, "Renders the recording dry and through the current acoustic chain, level-matched, entirely offline. Files stay on this machine.");
            abRender.Click += (s, e) => VoiceRenderAb();
            abRow.Controls.Add(abRender);
            string[] abNames = { "A original", "B processed", "B matched" };
            string[] abFiles = { "ab_a_original.wav", "ab_b_processed.wav", "ab_b_matched.wav" };
            string[] abTips = {
                "The reference through the bypassed chain — the honest dry baseline.",
                "The reference through the current chain at its own level.",
                "The processed render level-matched to the original — differences are character, not volume.",
            };
            for (int i = 0; i < 3; i++)
            {
                string file = abFiles[i];
                var btn = new FluxButton { Text = abNames[i], Kind = FluxButtonKind.Ghost, BackColor = Prism.Panel,
                    Width = TextRenderer.MeasureText(abNames[i], Ui.Button).Width + Ui.S(36), Height = Ui.S(32), Margin = new Padding(0, 0, Ui.S(4), Ui.S(4)),
                    AccessibleName = "Play " + abNames[i] };
                hints.SetToolTip(btn, abTips[i]);
                btn.Click += (s, e) => VoiceAbPlay(file);
                abRow.Controls.Add(btn);
            }
            voiceTuningContent.Controls.Add(abRow);

            voiceCalibApplyBtn = new FluxButton { Text = "Apply recommendation", Kind = FluxButtonKind.Primary, BackColor = Prism.Panel,
                Width = TuningWidth, Height = Ui.S(34), Enabled = false, Margin = new Padding(0, 0, 0, Ui.S(8)),
                AccessibleName = "Apply the calibration recommendation to the acoustic chain" };
            hints.SetToolTip(voiceCalibApplyBtn, "Writes the recommended mastering into the acoustic chain through the validated preset path — undoable like every acoustic edit, never automatic.");
            voiceCalibApplyBtn.Click += (s, e) => VoiceCalibApply();
            voiceTuningContent.Controls.Add(voiceCalibApplyBtn);
            VoiceCalibRefresh(voiceTelemetry);
        }

        private void VoiceCalibrateRecord()
        {
            try
            {
                VoiceEnsureHost();
                voxtrix.CalibrateStart(90);
                SetStatus("Recording a calibration reference — speak naturally for the full capture.", false);
            }
            catch (Exception ex) { SetStatus("Calibration could not start: " + ex.Message, true); }
        }

        private void VoiceCalibrateImport()
        {
            using (var dialog = new FluxPathDialog(FluxPathDialog.Purpose.Open) {
                Filter = "WAV files (*.wav)|*.wav",
                Title = "Choose a calibration reference recording" })
            {
                if (dialog.ShowDialog(this) != DialogResult.OK) return;
                try
                {
                    VoiceEnsureHost();
                    voxtrix.CalibrateImport(dialog.FileName);
                    SetStatus("Analyzing the calibration reference…", false);
                }
                catch (Exception ex) { SetStatus("Calibration import failed: " + ex.Message, true); }
            }
        }

        private void VoiceCalibrateCancel()
        {
            try { voxtrix.CalibrateCancel(); } catch (Exception) { }
        }

        private void VoiceCalibPlay(int index)
        {
            try
            {
                string dir = Path.Combine(Path.GetTempPath(), "fluxform-calib-previews");
                Directory.CreateDirectory(dir);
                string path = Path.Combine(dir, "preview-" + index + ".wav");
                voxtrix.CalibratePreview(index, path);
                if (voiceCalibPlayer != null) { voiceCalibPlayer.Stop(); voiceCalibPlayer.Dispose(); }
                voiceCalibPlayer = new System.Media.SoundPlayer(path);
                voiceCalibPlayer.Play();
            }
            catch (Exception ex) { SetStatus("Preview unavailable: " + ex.Message, true); }
        }

        private void VoiceCalibApply()
        {
            if (voiceTelemetry == null || voiceTelemetry.CalibResult == null) return;
            object recObj;
            if (!voiceTelemetry.CalibResult.TryGetValue("recommendation", out recObj) || recObj == null)
            {
                SetStatus("The evaluation made no recommendation — the current chain already measures within tolerance of the best candidate.", false);
                return;
            }
            var recommendation = recObj as Dictionary<string, object>;
            if (recommendation == null) return;
            try
            {
                var ack = voxtrix.SetAcoustic(new Dictionary<string, object> { { "sonitrix", recommendation } });
                VoiceAudit.Log("calibration_applied");
                SetStatus("Calibration applied to the acoustic chain. Audition it live before relying on it.", false);
                RebuildVoiceTuning(false);
            }
            catch (Exception ex) { SetStatus("Apply failed: " + ex.Message, true); }
        }

        private string VoiceAbDirectory
        {
            get { return Path.Combine(Path.GetTempPath(), "fluxform-ab-rehearsal"); }
        }

        private async void VoiceRenderAb()
        {
            using (var dialog = new FluxPathDialog(FluxPathDialog.Purpose.Open) {
                Filter = "WAV files (*.wav)|*.wav",
                Title = "Choose a reference recording for A/B rehearsal" })
            {
                if (dialog.ShowDialog(this) != DialogResult.OK) return;
                string input = dialog.FileName;
                SetStatus("Rendering the A/B comparison offline…", false);
                try
                {
                    VoiceEnsureHost();
                    await Task.Run(() => voxtrix.RenderAb(input, VoiceAbDirectory));
                    SetStatus("A/B rehearsal ready — audition the renders below.", false);
                }
                catch (Exception ex) { SetStatus("A/B render failed: " + ex.Message, true); }
            }
        }

        private void VoiceAbPlay(string file)
        {
            try
            {
                string path = Path.Combine(VoiceAbDirectory, file);
                if (!File.Exists(path))
                {
                    SetStatus("No rehearsal rendered yet — choose a reference WAV first.", true);
                    return;
                }
                if (voiceCalibPlayer != null) { voiceCalibPlayer.Stop(); voiceCalibPlayer.Dispose(); }
                voiceCalibPlayer = new System.Media.SoundPlayer(path);
                voiceCalibPlayer.Play();
            }
            catch (Exception ex) { SetStatus("Playback failed: " + ex.Message, true); }
        }

        private void VoiceCalibRefresh(VoxtrixHost.Telemetry t)
        {
            if (voiceCalibStatus == null || voiceCalibStatus.IsDisposed) return;
            string state = t != null ? t.CalibState : "idle";
            bool busy = state == "recording" || state == "importing" || state == "evaluating";
            bool ready = state == "ready";
            switch (state)
            {
                case "recording":
                    voiceCalibStatus.Text = "Recording — speak naturally… " + t.CalibCapturedS.ToString("0") + " / " + t.CalibTargetS.ToString("0") + " s";
                    break;
                case "importing": voiceCalibStatus.Text = "Importing reference…"; break;
                case "evaluating": voiceCalibStatus.Text = "Measuring levels and rendering codec comparisons…"; break;
                case "ready": voiceCalibStatus.Text = "Analysis complete — audition the previews before applying."; break;
                case "cancelled": voiceCalibStatus.Text = "Calibration cancelled."; break;
                case "error": voiceCalibStatus.Text = "Calibration failed"; break;
                default: voiceCalibStatus.Text = "No calibration session this run."; break;
            }
            if (state == "error" && !string.IsNullOrEmpty(t.CalibError))
                voiceCalibStatus.Text = "Calibration: " + t.CalibError;

            bool runningRealtime = VoiceConversionRunning() && !voiceSynthetic;
            if (voiceCalibRecord != null && !voiceCalibRecord.IsDisposed) voiceCalibRecord.Enabled = runningRealtime && !busy;
            if (voiceCalibImportBtn != null && !voiceCalibImportBtn.IsDisposed) voiceCalibImportBtn.Enabled = !busy;
            if (voiceCalibCancelBtn != null && !voiceCalibCancelBtn.IsDisposed) voiceCalibCancelBtn.Enabled = busy;
            foreach (var btn in voiceCalibPreviewBtns)
                if (!btn.IsDisposed) btn.Enabled = ready;

            bool hasRecommendation = false;
            if (ready && t.CalibResult != null)
            {
                object recObj;
                hasRecommendation = t.CalibResult.TryGetValue("recommendation", out recObj) && recObj != null;
                voiceCalibResult.Text = VoiceCalibSummaryText(t.CalibResult, hasRecommendation);
            }
            else if (!ready)
            {
                voiceCalibResult.Text = "";
            }
            if (voiceCalibApplyBtn != null && !voiceCalibApplyBtn.IsDisposed) voiceCalibApplyBtn.Enabled = ready && hasRecommendation;
        }

        private static string VoiceCalibSummaryText(Dictionary<string, object> result, bool hasRecommendation)
        {
            object lvObj;
            var lines = new System.Collections.Generic.List<string>();
            if (result.TryGetValue("levels", out lvObj) && lvObj is Dictionary<string, object>)
            {
                var lv = (Dictionary<string, object>)lvObj;
                lines.Add("Loudness " + VoiceCalibFmt(lv, "integrated_lufs", "0.0") + " LU · peak " + VoiceCalibFmt(lv, "sample_peak_db", "0.0") +
                    " dB · noise floor " + VoiceCalibFmt(lv, "noise_p10_db", "0") + " dB");
                lines.Add("Speech activity " + VoiceCalibFmt(lv, "activity_pct", "0") + "% · true peak " + VoiceCalibFmt(lv, "true_peak_dbtp", "0.0") + " dBTP");
            }
            object scoresObj;
            if (result.TryGetValue("scores", out scoresObj) && scoresObj is System.Collections.IEnumerable)
            {
                int count = 0;
                foreach (object unused in (System.Collections.IEnumerable)scoresObj) count++;
                lines.Add(count + " mastering candidates scored against four codec bitrates.");
            }
            lines.Add(hasRecommendation
                ? "A mastering recommendation measured better than the current chain across the codec sweep."
                : "No recommendation: the current chain already measures within tolerance of the best candidate.");
            object secsObj;
            if (result.TryGetValue("preview_seconds", out secsObj))
                lines.Add("Previews are loudness-matched " + Convert.ToDouble(secsObj).ToString("0") + " s excerpts — differences are character, not volume.");
            return string.Join(Environment.NewLine, lines);
        }

        private static string VoiceCalibFmt(Dictionary<string, object> d, string key, string fmt)
        {
            object v;
            if (!d.TryGetValue(key, out v) || v == null) return "—";
            double value;
            try { value = Convert.ToDouble(v); } catch (Exception) { return "—"; }
            return value.ToString(fmt, CultureInfo.InvariantCulture);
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
        public bool AddOnAbsent = true, ManagedInstall;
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
            if (height < Ui.S(260))
            {
                // A compact Voice window cannot honestly present two complete
                // instruction cards plus actions.  Collapse to one wide concise
                // guidance card rather than letting buttons overpaint the copy.
                hero = new Rectangle(pad, pad, width, height);
                steps = Rectangle.Empty;
                return;
            }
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
            bool compact = steps.IsEmpty;
            int pad = compact ? Ui.S(12) : Ui.S(22), gap = Ui.S(10), buttonH = compact ? Ui.S(32) : Ui.S(40);
            int available = Math.Max(Ui.S(120), hero.Width - pad * 2);
            int folderW = Math.Min(Ui.S(210), Math.Max(Ui.S(150), hero.Width * (compact ? 30 : 42) / 100));
            int recheckW = Math.Min(Ui.S(145), Math.Max(Ui.S(105), hero.Width * (compact ? 20 : 28) / 100));
            if (folderW + recheckW + gap > available)
            {
                folderW = Math.Max(Ui.S(125), available * 59 / 100);
                recheckW = Math.Max(Ui.S(88), available - folderW - gap);
            }
            folderButton.Text = ManagedInstall ? (folderW < Ui.S(194) ? "Components" : "Manage components") :
                (folderW < Ui.S(196) ? "Open folder" : "Open FLUXFORM folder");
            recheckButton.Text = recheckW < Ui.S(124) ? "Recheck" : "Check again";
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
            return "No optional Voice runtime was found in this FLUXFORM installation.";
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
            bool compact = bounds.Height < Ui.S(220);
            int pad = compact ? Ui.S(12) : Ui.S(22);
            int emblemSize = 0;
            int textX = bounds.X + pad;
            int textW = Math.Max(Ui.S(130), bounds.Width - pad * 2 - emblemSize - Ui.S(14));
            int contentBottom = bounds.Bottom - pad - (compact ? Ui.S(32) : Ui.S(40)) - (compact ? Ui.S(8) : Ui.S(14));
            int y = bounds.Y + pad;
            DisplayText.Draw(g, "VOXTRIX", Ui.Section, new Rectangle(textX, y, bounds.Width - pad * 2, Ui.S(18)), Ui.GoldDim, Ui.S(2), false);
            y += compact ? Ui.S(20) : Ui.S(25);
            string title = AddOnAbsent ? "Add voice conversion" : "Check your voice installation";
            int titleW = bounds.Width - pad * 2;
            Font titleFont = compact ? Ui.Subhead : Ui.Heading;
            int titleH = MeasureHeight(g, title, titleFont, titleW, compact ? Ui.S(20) : Ui.S(24));
            TextRenderer.DrawText(g, title, titleFont, new Rectangle(textX, y, titleW, titleH), Ui.Spectral,
                TextFormatFlags.Left | TextFormatFlags.WordBreak | TextFormatFlags.NoPrefix);
            y += titleH + (compact ? Ui.S(5) : Ui.S(8));
            string detail = ManagedInstall
                ? "Open Components to install or repair Voice Conversion for this PC. Review the changes before approving them."
                : AddOnAbsent ? "Use the matching VOXTRIX add-on to convert your voice locally. A starter voice is included."
                : "The voice runtime is incomplete or incompatible. Reinstall the matching add-on, then check again.";
            int detailH = MeasureHeight(g, detail, compact ? Ui.Small : Ui.Body, textW, compact ? Ui.S(16) : Ui.S(34));
            if (compact)
            {
                TextRenderer.DrawText(g, detail, Ui.Small, new Rectangle(textX, y, textW, Math.Max(Ui.S(16), contentBottom - y)), Ui.Muted,
                    TextFormatFlags.Left | TextFormatFlags.WordBreak | TextFormatFlags.NoPrefix | TextFormatFlags.EndEllipsis);
                return;
            }
            TextRenderer.DrawText(g, detail, Ui.Body, new Rectangle(textX, y, textW, detailH), Ui.Muted,
                TextFormatFlags.Left | TextFormatFlags.WordBreak | TextFormatFlags.NoPrefix);
            y += detailH + Ui.S(12);
            // The box sizes to the measured problem text and yields only to
            // the space actually left in the card: an arbitrary fixed cap was
            // ellipsizing multi-line incompatibility reasons at UI scale.
            int stateMax = Math.Max(Ui.S(50), contentBottom - y);
            int stateH = Math.Min(stateMax, Math.Max(Ui.S(50), MeasureHeight(g, DetectedState(), Ui.Small, textW - Ui.S(24), Ui.S(16)) + Ui.S(30)));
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
                    "Local processing", "Choose the starter voice or a model you have permission to use.");
                y += used + Ui.S(7);
                if (y + Ui.S(34) <= contentBottom)
                    PaintFeature(g, new Rectangle(textX, y, textW, Ui.S(40)), FluxIcon.Studio,
                        "Independent controls", "Start and stop conversion even when the camera is off.");
            }
            // BLACK AMETHYST empty states are operational guidance, not a
            // second instrumental viewport; the former orbital emblem is gone.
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
            using (var path = Ui.Rounded(badgeRect, Ui.S(7)))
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
            TextRenderer.DrawText(g, "Three steps to enable Voice", Ui.Heading, new Rectangle(x, y, width, Ui.S(25)), Ui.Spectral,
                TextFormatFlags.Left | TextFormatFlags.VerticalCenter | TextFormatFlags.NoPrefix | TextFormatFlags.EndEllipsis);
            y += Ui.S(29);
            string edition = ManagedInstall ? "Installed for this PC · Windows approval required" : string.IsNullOrEmpty(VersionText) ? "Use the matching add-on archive." : "Use the add-on built for FLUXFORM " + VersionText + ".";
            int editionH = MeasureHeight(g, edition, Ui.Small, width, Ui.S(15));
            TextRenderer.DrawText(g, edition, Ui.Small, new Rectangle(x, y, width, editionH), Ui.Muted,
                TextFormatFlags.Left | TextFormatFlags.WordBreak | TextFormatFlags.NoPrefix);
            y += editionH + Ui.S(10);
            bool assurance = bounds.Height >= Ui.S(365);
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
                if (ManagedInstall)
                {
                    extractDetail = "Open Settings › Components.";
                    mergeDetail = "Choose Install or Repair for Voice Conversion.";
                    verifyDetail = "Approve, close FLUXFORM and reopen after setup.";
                }
                int total = rowH * 3 + rowGap * 2;
                y += Math.Min(Ui.S(18), Math.Max(0, (rowsHeight - total) / 2));
                PaintStep(g, new Rectangle(x, y, width, rowH), 1, ManagedInstall ? "Review components" : "Extract the matching archive", extractDetail);
                PaintStep(g, new Rectangle(x, y + rowH + rowGap, width, rowH), 2, ManagedInstall ? "Select Voice Conversion" : "Merge it into FLUXFORM", mergeDetail);
                PaintStep(g, new Rectangle(x, y + (rowH + rowGap) * 2, width, rowH), 3, ManagedInstall ? "Finish setup" : "Verify the runtime", verifyDetail);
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
            if (!steps.IsEmpty) PaintSteps(g, steps);
            base.OnPaint(e);
        }
    }

    // SIGNALTRUTH readout: measured per-stage signal levels and pipeline
    // timing percentiles from the native pump, mirrored onto the tuning
    // sheet. Everything drawn here is measured telemetry — never synthesized.
    // Inactive stages read "—" rather than vanishing, so the operator can
    // tell "stage silent because unused" apart from "row missing". The view
    // is passive: no audio waits on it and it never touches host state.
    internal sealed class VoiceTruthView : Control
    {
        private VoxtrixHost.Telemetry telemetry;

        public VoiceTruthView()
        {
            SetStyle(ControlStyles.UserPaint | ControlStyles.AllPaintingInWmPaint |
                ControlStyles.OptimizedDoubleBuffer | ControlStyles.ResizeRedraw, true);
            BackColor = Prism.Panel;
            AccessibleRole = AccessibleRole.Pane;
            AccessibleName = "Signal truth diagnostics. No measurements yet.";
        }

        public int PreferredHeight()
        {
            int row = RowHeight;
            // card padding + two section captions + two header rows +
            // 9 stage rows + 9 timer rows + section gap + two footer lines
            return Ui.S(12) + Ui.S(18) + row * 10 + Ui.S(8) + Ui.S(18) + row * 10 + Ui.S(6) + Ui.S(30) + Ui.S(8);
        }

        private int RowHeight { get { return Math.Max(Ui.S(14), TextRenderer.MeasureText("Mg", Ui.Small).Height + Ui.S(1)); } }

        public void SetTelemetry(VoxtrixHost.Telemetry t)
        {
            telemetry = t;
            AccessibleName = "Signal truth diagnostics. " + SummaryText();
            if (!IsDisposed) Invalidate();
        }

        private string SummaryText()
        {
            var truth = telemetry == null ? null : telemetry.Truth;
            if (truth == null || truth.Stages.Length == 0) return "No measurements yet — start the voice engine.";
            var total = TimerAt(7);
            var endpoint = StageAt(5);
            return "Endpoint " + Db(endpoint == null ? -120.0 : endpoint.RmsDb) + " RMS, total pipeline " +
                (total == null || total.Samples == 0 ? "untimed" : total.P50Us + " microseconds typical") + ".";
        }

        private VoxtrixHost.TruthStage StageAt(int i)
        {
            var truth = telemetry == null ? null : telemetry.Truth;
            return truth != null && i < truth.Stages.Length ? truth.Stages[i] : null;
        }

        private VoxtrixHost.TruthTiming TimerAt(int i)
        {
            var truth = telemetry == null ? null : telemetry.Truth;
            return truth != null && i < truth.Timings.Length ? truth.Timings[i] : null;
        }

        private static string Db(double v)
        {
            return v <= -119.9 ? "—" : v.ToString("0.0", CultureInfo.InvariantCulture);
        }

        private static string Micros(long us)
        {
            if (us <= 0) return "—";
            if (us < 1000) return us.ToString(CultureInfo.InvariantCulture) + "µs";
            if (us < 10000) return (us / 1000.0).ToString("0.0", CultureInfo.InvariantCulture) + "ms";
            return (us / 1000).ToString(CultureInfo.InvariantCulture) + "ms";
        }

        private static int ColumnX(Rectangle bounds, int index)
        {
            // name column takes 30%, three value columns share the rest
            int name = bounds.Width * 30 / 100;
            int each = (bounds.Width - name) / 3;
            return index == 0 ? bounds.X : bounds.X + name + each * (index - 1);
        }

        private void PaintHeaderRow(Graphics g, Rectangle row, string a, string b, string c, string d)
        {
            for (int i = 0; i < 4; i++)
            {
                string text = i == 0 ? a : i == 1 ? b : i == 2 ? c : d;
                var cell = new Rectangle(ColumnX(row, i), row.Y, i == 0 ? row.Width * 30 / 100 : (row.Width - row.Width * 30 / 100) / 3, row.Height);
                TextRenderer.DrawText(g, text, Ui.Small, cell, Ui.Muted,
                    (i == 0 ? TextFormatFlags.Left : TextFormatFlags.Right) | TextFormatFlags.VerticalCenter | TextFormatFlags.NoPrefix);
            }
        }

        private void PaintRow(Graphics g, Rectangle row, string name, string v1, string v2, string v3, Color valueColor, bool dim)
        {
            Color nameColor = dim ? Ui.Muted : Prism.Text;
            Color values = dim ? Ui.Muted : valueColor;
            for (int i = 0; i < 4; i++)
            {
                string text = i == 0 ? name : i == 1 ? v1 : i == 2 ? v2 : v3;
                var cell = new Rectangle(ColumnX(row, i), row.Y, i == 0 ? row.Width * 30 / 100 : (row.Width - row.Width * 30 / 100) / 3 - Ui.S(4), row.Height);
                TextRenderer.DrawText(g, text, Ui.Small, cell, i == 0 ? nameColor : (i == 3 ? valueColor : values),
                    (i == 0 ? TextFormatFlags.Left : TextFormatFlags.Right) | TextFormatFlags.VerticalCenter | TextFormatFlags.NoPrefix | TextFormatFlags.EndEllipsis);
            }
        }

        protected override void OnPaint(PaintEventArgs e)
        {
            var g = e.Graphics;
            using (var brush = new SolidBrush(BackColor))
                g.FillRectangle(brush, ClientRectangle);
            g.SmoothingMode = SmoothingMode.AntiAlias;
            var card = new Rectangle(0, 0, Width - 1, Height - 1);
            using (var path = Ui.Rounded(card, Ui.S(8)))
            {
                Ui.FillPath(g, path, Ui.Blend(Prism.PanelRaised, Ui.Cyan, .03));
                Ui.StrokePath(g, path, Ui.Blend(Prism.Edge, Ui.Cyan, .14), 1);
            }
            var truth = telemetry == null ? null : telemetry.Truth;
            int pad = Ui.S(10);
            var inner = new Rectangle(pad, Ui.S(6), Math.Max(20, Width - pad * 2), Height - Ui.S(12));
            int rowH = RowHeight;
            int y = inner.Y + Ui.S(4);
            if (truth == null)
            {
                TextRenderer.DrawText(g, "Start voice processing to see levels and timings by stage.",
                    Ui.Small, new Rectangle(inner.X, y, inner.Width, inner.Height - Ui.S(8)), Ui.Muted,
                    TextFormatFlags.Left | TextFormatFlags.WordBreak | TextFormatFlags.NoPrefix);
                base.OnPaint(e);
                return;
            }
            var names = VoxtrixHost.TruthSnapshot.StageNames;
            DisplayText.Draw(g, "SIGNAL PATH · DBFS", Ui.Section, new Rectangle(inner.X, y, inner.Width, Ui.S(14)), Ui.Cyan, Ui.S(1), false);
            y += Ui.S(18);
            PaintHeaderRow(g, new Rectangle(inner.X, y, inner.Width, rowH), "stage", "rms", "peak", "clip");
            y += rowH;
            for (int i = 0; i < names.Length; i++)
            {
                var stage = StageAt(i);
                bool active = stage != null && stage.Samples > 0;
                string clip = !active ? "—" :
                    stage.Nonfinite > 0 ? "nan!" :
                    stage.OverRange > 0 ? stage.OverRange.ToString(CultureInfo.InvariantCulture) : "·";
                Color clipColor = !active ? Ui.Muted :
                    stage.Nonfinite > 0 ? Ui.Rupture :
                    stage.OverRange > 0 ? Ui.Warning : Ui.Muted;
                var rowRect = new Rectangle(inner.X, y, inner.Width, rowH);
                PaintRow(g, rowRect, names[i], active ? Db(stage.RmsDb) : "—", active ? Db(stage.PeakDb) : "—", clip, clipColor, !active);
                y += rowH;
            }
            y += Ui.S(8);
            var timers = VoxtrixHost.TruthSnapshot.TimerNames;
            DisplayText.Draw(g, "PIPELINE TIMING", Ui.Section, new Rectangle(inner.X, y, inner.Width, Ui.S(14)), Ui.Cyan, Ui.S(1), false);
            y += Ui.S(18);
            PaintHeaderRow(g, new Rectangle(inner.X, y, inner.Width, rowH), "stage", "p50", "p95", "max");
            y += rowH;
            for (int i = 0; i < timers.Length; i++)
            {
                var timing = TimerAt(i);
                bool active = timing != null && timing.Samples > 0;
                bool hot = active && timing.MaxUs > 5000 && i != 8; // scheduling gap is expected to be milliseconds
                PaintRow(g, new Rectangle(inner.X, y, inner.Width, rowH), timers[i],
                    active ? Micros(timing.P50Us) : "—", active ? Micros(timing.P95Us) : "—", active ? Micros(timing.MaxUs) : "—",
                    hot ? Ui.Gold : Prism.Text, !active);
                y += rowH;
            }
            y += Ui.S(6);
            string drops = "drops  main " + truth.MainStagingDrops.ToString(CultureInfo.InvariantCulture) +
                " · mon " + truth.MonitorStagingDrops.ToString(CultureInfo.InvariantCulture) +
                " · cmd " + truth.CommandDrops.ToString(CultureInfo.InvariantCulture) +
                "    fmt  " + truth.InputFormat + "/" + truth.OutputFormat + "/" + truth.MonitorFormat;
            TextRenderer.DrawText(g, drops, Ui.Small, new Rectangle(inner.X, y, inner.Width, Ui.S(14)), Ui.Muted,
                TextFormatFlags.Left | TextFormatFlags.VerticalCenter | TextFormatFlags.NoPrefix | TextFormatFlags.EndEllipsis);
            y += Ui.S(15);
            string gains = "gain red.  comp " + truth.CompressorDb.ToString("0.0", CultureInfo.InvariantCulture) +
                " · de-ess " + truth.DeesserDb.ToString("0.0", CultureInfo.InvariantCulture) +
                " · guard " + truth.GuardDb.ToString("0.0", CultureInfo.InvariantCulture) + " dB";
            TextRenderer.DrawText(g, gains, Ui.Small, new Rectangle(inner.X, y, inner.Width, Ui.S(14)), Ui.Muted,
                TextFormatFlags.Left | TextFormatFlags.VerticalCenter | TextFormatFlags.NoPrefix | TextFormatFlags.EndEllipsis);
            base.OnPaint(e);
        }
    }
}
