using System;
using System.Collections.Generic;
using System.Globalization;
using System.IO;
using System.Linq;
using System.Text;
using System.Windows.Forms;
using System.Xml;

namespace Fluxform
{
    internal sealed partial class Portal
    {
        private string rc3, avatar, lastCameraId, lastCameraBackend;
        private decimal gpen = 70;
        private string testPrefsFile;
        private string PrefsFile { get { return testPrefsFile ?? Path.Combine(root, "settings", "heartlink.xml"); } }
        private bool automaticDiscovery;
        private bool virtualCameraEnabled;
        private bool onboardingCompleted, onboardingSkipped;
        private bool voiceSetupCompleted, voiceSetupSkipped;

        private string PortablePath(string value)
        {
            if (string.IsNullOrEmpty(value)) return "";
            if (value.StartsWith(root, StringComparison.OrdinalIgnoreCase))
                return value.Substring(root.Length);
            return value;
        }

        private string LoadPath(string value)
        {
            if (string.IsNullOrEmpty(value)) return null;
            return Path.GetFullPath(Path.IsPathRooted(value) ? value : Path.Combine(root, value));
        }

        private void Remember() { SaveVoicePreferences(); }

        private bool SaveVoicePreferences()
        {
            if (testRun && testPrefsFile == null) return true;
            // Invariant: the active voice model is always present in the recent
            // library.  Enforcement lives here so every voiceModelPath write
            // funnel — including future ones — is covered without reordering
            // entries that are already recorded.
            if (!string.IsNullOrEmpty(voiceModelPath) && VoiceModelIndex(voiceModelPath) < 0)
                RememberVoiceModel(voiceModelPath);
            var values = new Dictionary<string, string> {
                { "python", PortablePath(python) }, { "source", PortablePath(source) }, { "rc3", PortablePath(rc3) },
                { "avatar", PortablePath(avatar) }, { "profile", PortablePath(activeFile) },
                { "identity", PortablePath(activeIdentityFile) },
                { "camera", lastCameraId ?? "" }, { "backend", lastCameraBackend ?? "" }, { "preset", preset },
                { "hardware_target", hardwareTargetId ?? "" },
                { "width", width.ToString(CultureInfo.InvariantCulture) }, { "height", height.ToString(CultureInfo.InvariantCulture) },
                { "fps", fps.ToString(CultureInfo.InvariantCulture) }, { "gpen", gpen.ToString(CultureInfo.InvariantCulture) },
                { "output_policy", outputPolicy.ToString() },
                { "continuity_hold_ms", continuityHoldMs.ToString(CultureInfo.InvariantCulture) },
                { "scheduler_profile", schedulerProfile },
                { "scheduler_priority", schedulerPriority },
                { "scheduler_affinity", schedulerAffinity },
                { "compositor_mode", compositorMode },
                { "motion_mode", Motion.Mode.ToString() },
                { "nav_collapsed", navCollapsed ? "true" : "false" },
                { "inspector_width", inspectorWidth.ToString(CultureInfo.InvariantCulture) },
                { "inspector_visible", inspectorVisible ? "true" : "false" },
                { "favorite_params", string.Join(",", favoriteParams.OrderBy(x => x, StringComparer.Ordinal)) },
                { "refinement_filter", refinementFilter },
                { "spectrix_enabled", spectrixEnabled ? "true" : "false" },
                { "collapsed_refinement_sections", string.Join(",", collapsedRefinementSections.OrderBy(x => x, StringComparer.Ordinal)) },
                { "onboarding_completed", onboardingCompleted ? "true" : "false" },
                { "voice_setup_completed", voiceSetupCompleted ? "true" : "false" },
                { "voice_setup_skipped", voiceSetupSkipped ? "true" : "false" },
                { "onboarding_skipped", onboardingSkipped ? "true" : "false" },
                { "voice_model", PortablePath(voiceModelPath) }, { "voice_index", PortablePath(voiceIndexPath) },
                { "voice_model_history", SerializeVoiceModelHistory() },
                { "voice_indexes", VoiceIndexMap() }, { "voice_identity_pair", voiceIdentityPair ? "true" : "false" },
                { "virtual_camera", virtualCameraEnabled ? "true" : "false" },
                { "voice_pitch", voicePitch.ToString(CultureInfo.InvariantCulture) },
                { "voice_formant", voiceFormant.ToString(CultureInfo.InvariantCulture) },
                { "voice_index_rate", voiceIndexRate.ToString(CultureInfo.InvariantCulture) },
                { "voice_rms_mix", voiceRmsMix.ToString(CultureInfo.InvariantCulture) },
                { "voice_synthetic", voiceSynthetic ? "true" : "false" },
                { "voice_input_device", voiceInputDevice ?? "" }, { "voice_output_device", voiceOutputDevice ?? "" },
                { "voice_monitor", voiceMonitorEnabled ? "true" : "false" },
                { "voice_monitor_device", voiceMonitorDevice ?? "" },
                { "voice_monitor_gain_db", voiceMonitorGainDb.ToString(CultureInfo.InvariantCulture) },
                { "voice_monitor_muted", voiceMonitorMuted ? "true" : "false" },
                { "voice_echo_cancel", voiceEchoCancel ? "true" : "false" },
                { "voice_noise_suppress", voiceNoiseSuppress ? "true" : "false" },
                { "voice_ambient_passthrough", voiceAmbientPassthrough ? "true" : "false" },
                { "voice_prewarm", voicePrewarmEnabled ? "1" : "0" },
                { "voice_output_delay_ms", voiceOutputDelayMs.ToString(CultureInfo.InvariantCulture) },
                { "voice_resonant_mode", voiceResonantMode ?? "legacy" },
                { "voice_acoustic_authored", voiceAcousticAuthored ? "true" : "false" },
                { "voice_output_mute", voiceOutputMute ? "true" : "false" },
                { "voice_output_volume", voiceOutputVolume.ToString(CultureInfo.InvariantCulture) },
                { "voice_codec_preview", voiceCodecPreview ? "true" : "false" },
                { "voice_tuning_detail", voiceTuningSimple ? "simple" : "advanced" },
                { "voice_presence_expanded", voicePresenceExpanded ? "true" : "false" },
                { "voice_acoustic_preset", voiceAcousticPreset ?? "" },
                { "voice_acoustic_json", voiceAcousticAuthored && voiceAcousticChain != null ? new System.Web.Script.Serialization.JavaScriptSerializer().Serialize(voiceAcousticChain) : "" },
                { "video_delay_ms", CleanOutputHost.VideoDelayMs.ToString(CultureInfo.InvariantCulture) },
                { "clean_output_bounds", FormatOutputBounds() },
                { "voice_block_ms", voiceBlockMs.ToString(CultureInfo.InvariantCulture) },
                { "voice_crossfade_ms", voiceCrossfadeMs.ToString(CultureInfo.InvariantCulture) },
                { "voice_extra_ms", voiceExtraMs.ToString(CultureInfo.InvariantCulture) },
                { "voice_latency_blocks", voiceLatencyBlocks.ToString(CultureInfo.InvariantCulture) },
                { "identity_cues", SerializeDirectorCues() },
                { "identity_sort", identitySort },
                { "identity_favorites", string.Join(",", favoriteIdentities.OrderBy(x => x, StringComparer.OrdinalIgnoreCase)) },
                { "director_cues_expanded", directorCuesExpanded ? "true" : "false" },
                { "split_compare_position", splitComparePosition.ToString("0.###", CultureInfo.InvariantCulture) },
                { "update_check_auto", updateCheckAutomatic ? "true" : "false" },
                { "symmetrix_pins", symmetrixPinsPreferencePresent ? (symmetrixPinsPreference ?? "") : "" },
                { "symmetrix_quick_expanded", symmetrixQuickExpanded ? "true" : "false" },
                { "tips_enabled", tipsEnabled ? "true" : "false" },
                { "tips_seen", string.Join(",", seenTips.OrderBy(x => x, StringComparer.Ordinal)) }
            };
            string temp = null;
            try
            {
                string path = PrefsFile;
                Directory.CreateDirectory(Path.GetDirectoryName(path));
                temp = path + "." + Guid.NewGuid().ToString("N") + ".tmp";
                using (var stream = new FileStream(temp, FileMode.CreateNew, FileAccess.Write, FileShare.None))
                {
                    using (var writer = XmlWriter.Create(stream, new XmlWriterSettings {
                        Encoding = new UTF8Encoding(false), Indent = true }))
                    {
                        writer.WriteStartElement("heartlink");
                        writer.WriteAttributeString("version", "1");
                        foreach (var pair in values) writer.WriteElementString(pair.Key, pair.Value);
                        writer.WriteEndElement();
                    }
                    stream.Flush(true);
                }
                if (File.Exists(path)) File.Replace(temp, path, path + ".bak");
                else File.Move(temp, path);
                return true;
            }
            catch (Exception error)
            {
                if (!(error is IOException || error is UnauthorizedAccessException)) throw;
                SetStatus("Could not save preferences. Check the settings folder permissions.", true);
                return false;
            }
            finally { if (temp != null) { try { File.Delete(temp); } catch (IOException) { } catch (UnauthorizedAccessException) { } } }
        }

        private static int PreferenceNumber(Dictionary<string, string> values, string name, int min, int max)
        {
            int result;
            string value;
            if (!values.TryGetValue(name, out value) || !int.TryParse(value, NumberStyles.None,
                CultureInfo.InvariantCulture, out result) || result < min || result > max)
                throw new FormatException("Preferences " + name + " received '" + value +
                    "'. Expected an integer from " + min + " to " + max + ".");
            return result;
        }

        // "x,y,width,height" invariant-culture serialization for the remembered
        // clean-output placement.  Machine-local cosmetic state in the same
        // class as the inspector width: malformed content is ignored rather
        // than rejecting the whole preference file.
        private static string FormatOutputBounds()
        {
            int x, y, width, height;
            if (!CleanOutputHost.TryGetSavedBounds(out x, out y, out width, out height)) return "";
            return string.Join(",", new[] {
                x.ToString(CultureInfo.InvariantCulture), y.ToString(CultureInfo.InvariantCulture),
                width.ToString(CultureInfo.InvariantCulture), height.ToString(CultureInfo.InvariantCulture) });
        }

        internal static bool ParseOutputBounds(string text, out int x, out int y, out int width, out int height)
        {
            x = y = width = height = 0;
            if (string.IsNullOrEmpty(text)) return false;
            string[] parts = text.Split(',');
            if (parts.Length != 4) return false;
            int[] numbers = new int[4];
            for (int i = 0; i < 4; i++)
                if (!int.TryParse(parts[i], NumberStyles.AllowLeadingSign, CultureInfo.InvariantCulture, out numbers[i]))
                    return false;
            if (numbers[2] <= 0 || numbers[3] <= 0) return false;
            x = numbers[0]; y = numbers[1]; width = numbers[2]; height = numbers[3];
            return true;
        }

        private void ReadPreferences(string path)
        {
            var document = new XmlDocument { XmlResolver = null };
            using (var reader = XmlReader.Create(path, new XmlReaderSettings {
                DtdProcessing = DtdProcessing.Prohibit, MaxCharactersInDocument = 65536 }))
                document.Load(reader);
            var node = document.DocumentElement;
            if (node == null || node.Name != "heartlink" || node.GetAttribute("version") != "1")
                throw new FormatException("Preferences version must be 1.");
            var values = new Dictionary<string, string>(StringComparer.Ordinal);
            foreach (XmlNode child in node.ChildNodes)
            {
                if (child.NodeType != XmlNodeType.Element) continue;
                if (values.ContainsKey(child.Name) || child.ChildNodes.Cast<XmlNode>().Any(n => n.NodeType == XmlNodeType.Element))
                    throw new FormatException("Invalid or duplicate preference '" + child.Name + "'.");
                values.Add(child.Name, child.InnerText);
            }
            string selected = values["preset"];
            string backend = values["backend"], id = values["camera"];
            if (!new[] { "Performance", "Balanced", "Quality", "Fidelity", "Custom" }.Contains(selected) ||
                !new[] { "", "msmf", "dshow" }.Contains(backend) ||
                id.Length > 0 && !System.Text.RegularExpressions.Regex.IsMatch(id, "^cam-[0-9a-f]{24}$"))
                throw new FormatException("Invalid saved capture preset or camera.");
            if (selected == "Fidelity") selected = "Quality";
            int w = PreferenceNumber(values, "width", 320, 1920);
            int h = PreferenceNumber(values, "height", 240, 1080);
            int rate = PreferenceNumber(values, "fps", 1, 60);
            decimal restoration;
            string savedBlend = values["gpen"];
            if (!decimal.TryParse(savedBlend, NumberStyles.AllowDecimalPoint, CultureInfo.InvariantCulture, out restoration) ||
                restoration < 0 || restoration > 100)
                throw new FormatException("Preferences gpen must be a percentage from 0 to 100.");
            // v1 files predate these elements — absent means the defaults.
            string savedPolicy;
            OutputPolicy parsedPolicy = OutputPolicy.Adaptive;
            if (values.TryGetValue("output_policy", out savedPolicy) &&
                (!Enum.TryParse(savedPolicy, out parsedPolicy) || !Enum.IsDefined(typeof(OutputPolicy), parsedPolicy)))
                throw new FormatException("Preferences output_policy must be Strict, Balanced, Continuity, Persistent, Passthrough or Adaptive.");
            int savedHold = 750;
            string holdText;
            if (values.TryGetValue("continuity_hold_ms", out holdText) &&
                (!int.TryParse(holdText, NumberStyles.None, CultureInfo.InvariantCulture, out savedHold) ||
                savedHold < 0 || savedHold > 1500))
                throw new FormatException("Preferences continuity_hold_ms must be an integer from 0 to 1500.");
            string savedSchedulerProfile, savedPriority, savedAffinity, savedComposite;
            if (values.TryGetValue("scheduler_profile", out savedSchedulerProfile) &&
                !new[] { "Balanced", "Accelerated", "UNLEASHED Parity", "Custom" }.Contains(savedSchedulerProfile))
                throw new FormatException("Preferences scheduler_profile must be Balanced, Accelerated, UNLEASHED Parity or Custom.");
            if (values.TryGetValue("scheduler_priority", out savedPriority) &&
                !new[] { "normal", "above_normal", "high" }.Contains(savedPriority))
                throw new FormatException("Preferences scheduler_priority must be normal, above_normal or high.");
            if (values.TryGetValue("scheduler_affinity", out savedAffinity) &&
                !System.Text.RegularExpressions.Regex.IsMatch(savedAffinity, "^(os|unleashed|first_8|first_16|0x[0-9A-Fa-f]+)$"))
                throw new FormatException("Preferences scheduler_affinity must be os, unleashed, first_8, first_16 or a hex mask.");
            if (values.TryGetValue("compositor_mode", out savedComposite) &&
                !new[] { "full", "roi_bucket" }.Contains(savedComposite))
                throw new FormatException("Preferences compositor_mode must be full or roi_bucket.");
            string savedMotion;
            MotionMode parsedMotion = Motion.OperatingSystemDefault();
            if (values.TryGetValue("motion_mode", out savedMotion) &&
                (!Enum.TryParse(savedMotion, out parsedMotion) || !Enum.IsDefined(typeof(MotionMode), parsedMotion)))
                throw new FormatException("Preferences motion_mode must be Living, Reduced or Static.");
            // v1 files predate VOXTRIX — absent voice elements mean the defaults.
            string voiceText;
            double savedPitch = 0, savedFormant = 0, savedIndexRate = 0, savedRmsMix = 0.5;
            if (values.TryGetValue("voice_pitch", out voiceText) &&
                (!double.TryParse(voiceText, NumberStyles.AllowDecimalPoint | NumberStyles.AllowLeadingSign,
                    CultureInfo.InvariantCulture, out savedPitch) || savedPitch < -24 || savedPitch > 24))
                throw new FormatException("Preferences voice_pitch must be semitones from -24 to 24.");
            if (values.TryGetValue("voice_formant", out voiceText) &&
                (!double.TryParse(voiceText, NumberStyles.AllowDecimalPoint | NumberStyles.AllowLeadingSign,
                    CultureInfo.InvariantCulture, out savedFormant) || savedFormant < -4 || savedFormant > 4))
                throw new FormatException("Preferences voice_formant must be from -4 to 4.");
            if (values.TryGetValue("voice_index_rate", out voiceText) &&
                (!double.TryParse(voiceText, NumberStyles.AllowDecimalPoint | NumberStyles.AllowLeadingSign,
                    CultureInfo.InvariantCulture, out savedIndexRate) || savedIndexRate < 0 || savedIndexRate > 1))
                throw new FormatException("Preferences voice_index_rate must be from 0 to 1.");
            if (values.TryGetValue("voice_rms_mix", out voiceText) &&
                (!double.TryParse(voiceText, NumberStyles.AllowDecimalPoint | NumberStyles.AllowLeadingSign,
                    CultureInfo.InvariantCulture, out savedRmsMix) || savedRmsMix < 0 || savedRmsMix > 1))
                throw new FormatException("Preferences voice_rms_mix must be from 0 to 1.");
            voicePitch = savedPitch; voiceFormant = savedFormant; voiceIndexRate = savedIndexRate; voiceRmsMix = savedRmsMix;
            if (values.TryGetValue("voice_model", out voiceText)) voiceModelPath = LoadPath(voiceText);
            if (values.TryGetValue("voice_index", out voiceText)) voiceIndexPath = LoadPath(voiceText);
            // v1/v2 preference files predate the voice-model library — absent
            // means an empty library seeded from the singular voice_model so
            // existing users immediately see their previous model.
            if (values.TryGetValue("voice_model_history", out voiceText))
                LoadVoiceModelHistory(voiceText);
            else voiceModelHistory.Clear();
            if (!string.IsNullOrEmpty(voiceModelPath) && VoiceModelIndex(voiceModelPath) < 0)
                RememberVoiceModel(voiceModelPath);
            RestoreVoiceIndexes(values);
            if (values.TryGetValue("voice_synthetic", out voiceText)) voiceSynthetic = voiceText != "false";
            double savedMonGain = -12, savedDelay = 0, savedBlock = 130, savedCrossfade = 80, savedExtra = 2000, savedOutVolume = 90;
            int savedLatencyBlocks = 2;
            if (values.TryGetValue("voice_monitor_gain_db", out voiceText) &&
                (!double.TryParse(voiceText, NumberStyles.AllowDecimalPoint | NumberStyles.AllowLeadingSign,
                    CultureInfo.InvariantCulture, out savedMonGain) || savedMonGain < -40 || savedMonGain > 0))
                throw new FormatException("Preferences voice_monitor_gain_db must be dB from -40 to 0.");
            // v1/v2 preference files predate the output level — absent means the 90% default.
            if (values.TryGetValue("voice_output_volume", out voiceText) &&
                (!double.TryParse(voiceText, NumberStyles.AllowDecimalPoint | NumberStyles.AllowLeadingSign,
                    CultureInfo.InvariantCulture, out savedOutVolume) || savedOutVolume < 0 || savedOutVolume > 100))
                throw new FormatException("Preferences voice_output_volume must be a percentage from 0 to 100.");
            if (values.TryGetValue("voice_output_delay_ms", out voiceText) &&
                (!double.TryParse(voiceText, NumberStyles.AllowDecimalPoint | NumberStyles.AllowLeadingSign,
                    CultureInfo.InvariantCulture, out savedDelay) || savedDelay < 0 || savedDelay > 2000))
                throw new FormatException("Preferences voice_output_delay_ms must be milliseconds from 0 to 2000.");
            if (values.TryGetValue("voice_block_ms", out voiceText) &&
                (!double.TryParse(voiceText, NumberStyles.AllowDecimalPoint | NumberStyles.AllowLeadingSign,
                    CultureInfo.InvariantCulture, out savedBlock) || savedBlock < 40 || savedBlock > 250))
                throw new FormatException("Preferences voice_block_ms must be milliseconds from 40 to 250.");
            if (values.TryGetValue("voice_crossfade_ms", out voiceText) &&
                (!double.TryParse(voiceText, NumberStyles.AllowDecimalPoint | NumberStyles.AllowLeadingSign,
                    CultureInfo.InvariantCulture, out savedCrossfade) || savedCrossfade < 20 || savedCrossfade > 120))
                throw new FormatException("Preferences voice_crossfade_ms must be milliseconds from 20 to 120.");
            if (values.TryGetValue("voice_extra_ms", out voiceText) &&
                (!double.TryParse(voiceText, NumberStyles.AllowDecimalPoint | NumberStyles.AllowLeadingSign,
                    CultureInfo.InvariantCulture, out savedExtra) || savedExtra < 250 || savedExtra > 4000))
                throw new FormatException("Preferences voice_extra_ms must be milliseconds from 250 to 4000.");
            if (values.TryGetValue("voice_latency_blocks", out voiceText) &&
                (!int.TryParse(voiceText, NumberStyles.None, CultureInfo.InvariantCulture, out savedLatencyBlocks) ||
                savedLatencyBlocks < 1 || savedLatencyBlocks > 4))
                throw new FormatException("Preferences voice_latency_blocks must be an integer from 1 to 4.");
            double savedVideo;
            if (values.TryGetValue("video_delay_ms", out voiceText) &&
                double.TryParse(voiceText, NumberStyles.AllowDecimalPoint | NumberStyles.AllowLeadingSign,
                    CultureInfo.InvariantCulture, out savedVideo) && savedVideo >= 0 && savedVideo <= 5000)
                CleanOutputHost.VideoDelayMs = (int)savedVideo;
            // v1 files predate clean-output placement — absent means the
            // centered 960×540 default in MakeWindow.
            string savedBounds;
            if (values.TryGetValue("clean_output_bounds", out savedBounds))
            {
                int boundsX, boundsY, boundsWidth, boundsHeight;
                if (ParseOutputBounds(savedBounds, out boundsX, out boundsY, out boundsWidth, out boundsHeight))
                    CleanOutputHost.SetSavedBounds(boundsX, boundsY, boundsWidth, boundsHeight);
            }
            voiceMonitorGainDb = savedMonGain; voiceOutputDelayMs = savedDelay; voiceOutputVolume = savedOutVolume;
            voiceBlockMs = savedBlock; voiceCrossfadeMs = savedCrossfade; voiceExtraMs = savedExtra;
            voiceLatencyBlocks = savedLatencyBlocks;
            if (values.TryGetValue("voice_input_device", out voiceText)) voiceInputDevice = voiceText.Length == 0 ? null : voiceText;
            if (values.TryGetValue("voice_output_device", out voiceText)) voiceOutputDevice = voiceText.Length == 0 ? null : voiceText;
            if (values.TryGetValue("voice_monitor_device", out voiceText)) voiceMonitorDevice = voiceText.Length == 0 ? null : voiceText;
            if (values.TryGetValue("voice_monitor", out voiceText)) voiceMonitorEnabled = voiceText == "true";
            if (values.TryGetValue("voice_monitor_muted", out voiceText)) voiceMonitorMuted = voiceText == "true";
            if (values.TryGetValue("voice_echo_cancel", out voiceText)) voiceEchoCancel = voiceText == "true";
            if (values.TryGetValue("voice_noise_suppress", out voiceText)) voiceNoiseSuppress = voiceText == "true";
            if (values.TryGetValue("voice_ambient_passthrough", out voiceText)) voiceAmbientPassthrough = voiceText == "true";
            if (values.TryGetValue("voice_prewarm", out voiceText)) voicePrewarmEnabled = voiceText != "0";
            if (values.TryGetValue("voice_resonant_mode", out voiceText) && voiceText.Length != 0)
            {
                if (voiceText != "legacy" && voiceText != "acoustic" && voiceText != "conversion" && voiceText != "resonance")
                    throw new FormatException("Preferences voice_resonant_mode is not a supported mode.");
                voiceResonantMode = voiceText;
            }
            if (values.TryGetValue("voice_output_mute", out voiceText)) voiceOutputMute = voiceText == "true";
            if (values.TryGetValue("voice_codec_preview", out voiceText)) voiceCodecPreview = voiceText == "true";
            // Older preference files predate the detail split — absent means simple.
            if (values.TryGetValue("voice_tuning_detail", out voiceText))
            {
                if (voiceText != "simple" && voiceText != "advanced")
                    throw new FormatException("Preferences voice_tuning_detail must be simple or advanced.");
                voiceTuningSimple = voiceText == "simple";
            }
            if (values.TryGetValue("voice_presence_expanded", out voiceText)) voicePresenceExpanded = voiceText == "true";
            if (values.TryGetValue("voice_acoustic_preset", out voiceText)) voiceAcousticPreset = voiceText;
            if (values.TryGetValue("voice_acoustic_authored", out voiceText)) voiceAcousticAuthored = voiceText == "true";
            if (values.TryGetValue("voice_acoustic_json", out voiceText) && voiceText.Length != 0)
            {
                var chain = new System.Web.Script.Serialization.JavaScriptSerializer().Deserialize<Dictionary<string, object>>(voiceText);
                if (chain == null) throw new FormatException("Preferences voice_acoustic_json must be an object.");
                voiceAcousticChain = chain;
                voiceAcousticAuthored = true;
            }
            string savedPython = LoadPath(values["python"]), savedSource = LoadPath(values["source"]);
            string savedRc3 = LoadPath(values["rc3"]), savedAvatar = LoadPath(values["avatar"]);
            string savedProfile = LoadPath(values["profile"]);
            string savedIdentity = values.ContainsKey("identity") ? LoadPath(values["identity"]) : null;
            string onboardingText;
            bool hasCompleted = values.TryGetValue("onboarding_completed", out onboardingText);
            if (hasCompleted) onboardingCompleted = onboardingText == "true";
            bool hasSkipped = values.TryGetValue("onboarding_skipped", out onboardingText);
            if (hasSkipped) onboardingSkipped = onboardingText == "true";
            string voiceSetupText;
            if (values.TryGetValue("voice_setup_completed", out voiceSetupText)) voiceSetupCompleted = voiceSetupText == "true";
            if (values.TryGetValue("voice_setup_skipped", out voiceSetupText)) voiceSetupSkipped = voiceSetupText == "true";
            if (!hasCompleted && !hasSkipped && (!string.IsNullOrEmpty(savedIdentity) || !string.IsNullOrEmpty(savedProfile) || !string.IsNullOrEmpty(values["camera"])))
                onboardingCompleted = true;
            width = w; height = h; fps = rate; gpen = restoration; preset = selected;
            outputPolicy = parsedPolicy; continuityHoldMs = savedHold;
            if (values.ContainsKey("scheduler_profile")) schedulerProfile = savedSchedulerProfile;
            if (values.ContainsKey("scheduler_priority")) schedulerPriority = savedPriority;
            if (values.ContainsKey("scheduler_affinity")) schedulerAffinity = savedAffinity;
            if (values.ContainsKey("compositor_mode")) compositorMode = savedComposite;
            Motion.ApplyMode(parsedMotion);
            string uiText;
            if (values.TryGetValue("nav_collapsed", out uiText)) navCollapsed = uiText == "true";
            if (values.TryGetValue("inspector_visible", out uiText)) inspectorVisible = uiText != "false";
            if (values.TryGetValue("inspector_width", out uiText))
            {
                int savedInspectorWidth;
                if (int.TryParse(uiText, NumberStyles.None, CultureInfo.InvariantCulture, out savedInspectorWidth))
                    inspectorWidth = Math.Max(320, Math.Min(560, savedInspectorWidth));
            }
            favoriteParams.Clear();
            if (values.TryGetValue("favorite_params", out uiText))
                foreach (string item in uiText.Split(','))
                {
                    ParamDef favoriteDefinition;
                    if (!string.IsNullOrWhiteSpace(item) && Registry.TryGet(item, out favoriteDefinition)) favoriteParams.Add(item);
                }
            if (values.TryGetValue("refinement_filter", out uiText) &&
                (uiText == "all" || uiText == "favorites" || uiText == "modified"))
                refinementFilter = uiText;
            if (values.TryGetValue("identity_cues", out uiText)) ParseDirectorCues(uiText);
            identitySort = values.TryGetValue("identity_sort", out uiText) && uiText == "name" ? "name" : "modified";
            favoriteIdentities.Clear();
            if (values.TryGetValue("identity_favorites", out uiText))
                foreach (var item in uiText.Split(','))
                {
                    Guid favoriteId;
                    if (Guid.TryParse(item, out favoriteId)) favoriteIdentities.Add(favoriteId.ToString("D"));
                }
            directorCuesExpanded = values.TryGetValue("director_cues_expanded", out uiText) && uiText == "true";
            virtualCameraEnabled = values.TryGetValue("virtual_camera", out uiText) && uiText == "true";
            VirtualCameraProbe.PreferenceEnabled = virtualCameraEnabled;
            if (values.TryGetValue("split_compare_position", out uiText))
            {
                double savedSplitPosition;
                if (!double.TryParse(uiText, NumberStyles.AllowDecimalPoint | NumberStyles.AllowLeadingSign,
                        CultureInfo.InvariantCulture, out savedSplitPosition) ||
                    savedSplitPosition < .05 || savedSplitPosition > .95)
                    throw new FormatException("Preferences split_compare_position must be a fraction from 0.05 to 0.95.");
                splitComparePosition = savedSplitPosition;
            }
            // v1/v2 preference files predate SPECTRIX — absent means the feature default (enabled).
            if (values.TryGetValue("spectrix_enabled", out uiText))
                spectrixEnabled = uiText != "false";
            collapsedRefinementSections.Clear();
            if (values.TryGetValue("collapsed_refinement_sections", out uiText))
                foreach (string item in uiText.Split(','))
                    if (!string.IsNullOrWhiteSpace(item) && item.Length <= 96)
                        collapsedRefinementSections.Add(item);
            if (values.TryGetValue("update_check_auto", out uiText))
                updateCheckAutomatic = uiText != "false";
            string symmetrixPinsText;
            symmetrixPinsPreferencePresent = values.TryGetValue("symmetrix_pins", out symmetrixPinsText) &&
                !string.IsNullOrEmpty(symmetrixPinsText);
            symmetrixPinsPreference = symmetrixPinsPreferencePresent ? symmetrixPinsText : null;
            symmetrixPinLayout = null;
            if (values.TryGetValue("symmetrix_quick_expanded", out uiText))
                symmetrixQuickExpanded = uiText != "false";
            // v1/v2 preference files predate first-run tips — absent means the
            // feature default (tips shown).
            if (values.TryGetValue("tips_enabled", out uiText))
                tipsEnabled = uiText != "false";
            seenTips.Clear();
            if (values.TryGetValue("tips_seen", out uiText))
                foreach (string item in uiText.Split(','))
                    if (!string.IsNullOrWhiteSpace(item) && item.Length <= 48 &&
                        System.Text.RegularExpressions.Regex.IsMatch(item, "^[a-z0-9_]+$"))
                        seenTips.Add(item);
            lastCameraId = id; lastCameraBackend = backend;
            // Optional and stable: older preference files simply have no target.
            string hardwareId;
            if (values.TryGetValue("hardware_target", out hardwareId) &&
                System.Text.RegularExpressions.Regex.IsMatch(hardwareId ?? "", "^(cam-[0-9a-f]{24})?$"))
                hardwareTargetId = string.IsNullOrEmpty(hardwareId) ? null : hardwareId;
            python = savedPython ?? python; source = savedSource ?? source; rc3 = savedRc3 ?? rc3;
            avatar = savedAvatar;
            if (savedProfile != null)
            {
                try
                {
                    if (!string.Equals(Path.GetDirectoryName(savedProfile), ProfilesFolder, StringComparison.OrdinalIgnoreCase))
                        throw new FormatException("The last profile must be inside the portable profiles folder.");
                    geometry = Profiles.Load(savedProfile);
                    saved = Profiles.Clone(geometry);
                    activeFile = savedProfile;
                }
                catch (Exception error)
                {
                    SetStatus("Last appearance profile could not be opened. " + error.Message, true);
                }
            }
            if (savedIdentity != null) RestoreIdentityPreference(savedIdentity);
            automaticDiscovery = File.Exists(python) && Directory.Exists(source) && Directory.Exists(rc3) && !string.IsNullOrEmpty(id);
        }

        private void RestorePreferences()
        {
            string path = PrefsFile;
            if (!File.Exists(path) && !File.Exists(path + ".bak")) return;
            try { ReadPreferences(path); }
            catch (Exception error)
            {
                try
                {
                    ReadPreferences(path + ".bak");
                    SetStatus("Recovered the prior preferences.", false);
                }
                catch (Exception)
                {
                    SetStatus("Could not load saved preferences. " + error.Message, true);
                }
            }
        }

        // One-time first-run tips: each tip renders once per id while "Show
        // tips" is on; ids are persisted in tips_seen.
        private string FirstRunTip(string id, string text)
        {
            return tipsEnabled && !seenTips.Contains(id) ? text : null;
        }

        private void MarkTipSeen(string id)
        {
            if (seenTips.Add(id)) Remember();
        }

        // A page tip counts as seen once the user closes it or completes the
        // action it teaches; replacing it with another tip leaves it unseen so
        // it appears again later.
        private void ShowFirstTip(string id, string text, Control anchor)
        {
            if (testRun || anchor == null || !anchor.Visible) return;
            string tip = FirstRunTip(id, text);
            if (tip == null) return;
            if (activeTip != null && !activeTip.IsDisposed) activeTip.Close();
            activeTip = FluxTipBubble.ShowAt(this, anchor.RectangleToScreen(anchor.ClientRectangle), tip);
            activeTipId = id;
            pendingTips.Add(id);
            var shownTip = activeTip;
            activeTip.Dismissed += () => {
                pendingTips.Remove(id);
                MarkTipSeen(id);
                if (ReferenceEquals(activeTip, shownTip))
                {
                    activeTip = null;
                    activeTipId = null;
                }
            };
        }

        private void CompleteTip(string id)
        {
            if (string.IsNullOrEmpty(id) || !pendingTips.Contains(id)) return;
            if (activeTip != null && !activeTip.IsDisposed && string.Equals(activeTipId, id, StringComparison.Ordinal))
            {
                activeTip.FadeOutAndClose();
                return;
            }
            pendingTips.Remove(id);
            MarkTipSeen(id);
        }

        internal void CompleteSliderResetTip()
        {
            CompleteTip(TipSliderReset);
        }

        internal void CompleteRefinementOverrangeTip()
        {
            CompleteTip("refinement_overrange");
        }

        internal void ShowSliderResetTip(Control anchor)
        {
            ShowFirstTip(TipSliderReset, "Double-click a slider to return it to neutral.", anchor);
        }

        // "Show tips" governs the dismissible first-run teaching bubbles.  Hover
        // help is persistent control documentation and remains available even
        // after those bubbles are disabled.
        private void RetirePageTips()
        {
            var old = activeTip;
            activeTip = null;
            activeTipId = null;
            pendingTips.Clear();
            if (old != null && !old.IsDisposed) old.Close();
        }

        private void ApplyTipsPreference()
        {
            if (!tipsEnabled) RetirePageTips();
            hints.Active = true;
            Ui.SharedTooltip().Active = true;
        }


        // Copies a consented source image into the curated faces library so it
        // remains a permanent gallery entry regardless of later selections.
        private string ImportAvatarToLibrary(string path)
        {
            try
            {
                string rootFull = Path.GetFullPath(root).TrimEnd(Path.DirectorySeparatorChar) + Path.DirectorySeparatorChar;
                if (Path.GetFullPath(path).StartsWith(rootFull, StringComparison.OrdinalIgnoreCase))
                    return path;
                string library = IdentityStore.FaceLibraryFolder(root);
                Directory.CreateDirectory(library);
                string name = Path.GetFileName(path);
                string target = Path.Combine(library, name);
                int suffix = 1;
                while (File.Exists(target) &&
                    !string.Equals(Path.GetFullPath(target), Path.GetFullPath(path), StringComparison.OrdinalIgnoreCase))
                {
                    target = Path.Combine(library, Path.GetFileNameWithoutExtension(name) +
                        "-" + suffix.ToString(CultureInfo.InvariantCulture) + Path.GetExtension(name));
                    suffix++;
                }
                if (!File.Exists(target)) File.Copy(path, target);
                return target;
            }
            catch (Exception)
            {
                return path;
            }
        }

        private void ChooseConsentedAvatar()
        {
            using (var dialog = new FluxPathDialog(FluxPathDialog.Purpose.Open) {
                Title = "Choose an avatar image you have consent to use",
                Filter = "Images|*.png;*.jpg;*.jpeg;*.webp;*.bmp" })
                if (dialog.ShowDialog(this) == DialogResult.OK)
                {
                    string chosen = ImportAvatarToLibrary(dialog.FileName);
                    if (engine != null && !synthetic)
                    {
                        // Live hot-swap: hard privacy barrier, dispatched
                        // immediately without restarting the worker.
                        SwitchAvatarLive(chosen);
                        Navigate(page);
                    }
                    else
                    {
                        avatar = chosen;
                        Clear("Avatar selected · camera standby");
                        Remember();
                        Navigate(page);
                    }
                }
        }

    }
}
