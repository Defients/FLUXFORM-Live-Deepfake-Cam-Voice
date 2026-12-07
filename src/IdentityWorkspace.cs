using System;
using System.Collections.Generic;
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
        private string activeIdentityFile, activeIdentityAvatar;
        private IdentityRecord activeIdentity;
        private bool identityApplyPending, identityAvatarChangePending;
        private bool identityVisualTransitionActive, identityPreviewTransitionActive;
        private bool identityAvatarTransitionOutputHeld, identityAvatarTransitionPreviewHeld;
        private long identityAvatarTransitionQpc;
        private int identityAvatarTransitionRevision, identityAvatarTransitionAvatarGeneration;
        private int identityTargetAvatarGeneration, identityMeasurementInitialRevision;
        private long identityApplyStartedQpc;
        private string identityApplyKind = "configuration-only";
        private string identityMeasurementInitialRejection;
        private IdentityRecord identityRollbackRecord;
        private string identityRollbackPath, identityRollbackAvatar, identityRollbackActiveFile, identityRollbackCurrentAvatar;
        private Dictionary<string, object> identityRollbackGeometry, identityRollbackSaved;
        private decimal identityRollbackGpen;
        private string identityRollbackMakeup;
        private IdentityVoice identityRollbackVoice;
        private bool identityRollbackAcousticAuthored;
        private IdentityAcoustics identityRollbackAcoustics;
        private readonly Dictionary<string, double> identitySwitchLatencies = new Dictionary<string, double>(StringComparer.Ordinal) {
            { "configuration-only", -1 }, { "makeup-only", -1 }, { "face-model", -1 }, { "full-identity", -1 }
        };
        private string identitySearch = "";
        private string identitySort = "modified";
        private bool restoreIdentitySearchFocus;
        private readonly Dictionary<string, Image> identityPreviewCache = new Dictionary<string, Image>(StringComparer.OrdinalIgnoreCase);

        private string ActiveIdentityName()
        {
            if (activeIdentity != null) return activeIdentity.Name;
            return activeFile == null ? "Unsaved / neutral" : Path.GetFileNameWithoutExtension(activeFile);
        }

        private bool IdentityOperationInProgress()
        {
            return identityApplyPending;
        }

        private void TryIdentity(Action action)
        {
            try { action(); }
            catch (Exception error)
            {
                if (!(error is IOException || error is UnauthorizedAccessException ||
                      error is FormatException || error is ArgumentException || error is InvalidDataException ||
                      error is FileNotFoundException || error is InvalidOperationException ||
                      error is TimeoutException)) throw;
                if (testRun) throw;
                FluxDialog.Show(this, "Identity operation failed", error.Message,
                    "No partial identity configuration was applied.", FluxIcon.Warning,
                    new FluxDialog.ActionSpec { Text = "OK", Kind = FluxButtonKind.Primary, Default = true });
            }
        }

        private void RequireVoiceAssets(IdentityVoice voice)
        {
            if (voice == null) return;
            var probe = new IdentityRecord { Voice = voice };
            var missing = IdentityStore.MissingVoiceAssets(root, probe);
            if (missing.Count != 0)
                throw new InvalidDataException("Voice assets are missing: " + string.Join("; ", missing.ToArray()));
        }

        private string PromptIdentityName(string title, string initial, bool offerCapture, bool offerVoice,
            out bool capturePreview, out bool includeVoice)
        {
            capturePreview = false;
            includeVoice = false;
            int optionRows = (offerCapture ? 1 : 0) + (offerVoice ? 1 : 0);
            int buttonTop = 118 + optionRows * 32;
            int formHeight = buttonTop + 82;
            using (var form = new Form {
                Text = title, Width = 470, Height = formHeight,
                StartPosition = FormStartPosition.CenterParent, BackColor = Ui.Obsidian,
                ForeColor = Ui.Spectral, Font = Ui.Body, FormBorderStyle = FormBorderStyle.FixedDialog,
                MaximizeBox = false, MinimizeBox = false, KeyPreview = true })
            {
                BrandAssets.Apply(form);
                var heading = new Label { Text = "IDENTITY NAME", Left = 18, Top = 15, Width = 410, Height = 18,
                    Font = Ui.SmallStrong, ForeColor = Ui.Gold, UseMnemonic = false };
                var input = new TextBox { Text = initial ?? "", Left = 18, Top = 39, Width = 410, Height = 28,
                    BackColor = Ui.Carbon, ForeColor = Ui.Spectral, BorderStyle = BorderStyle.FixedSingle,
                    Font = Ui.Body, AccessibleName = "Identity name" };
                var note = new Label { Text = "Use a recognizable wardrobe name. Existing identities are never overwritten silently.",
                    Left = 18, Top = 73, Width = 410, Height = 34, Font = Ui.Small, ForeColor = Ui.Muted,
                    UseMnemonic = false };
                var capture = new CheckBox { Text = "Capture the current live transformed output as the identity preview",
                    Left = 18, Top = 108, Width = 410, Height = 30, Checked = offerCapture,
                    Enabled = offerCapture, ForeColor = Ui.Spectral, BackColor = Ui.Obsidian,
                    Font = Ui.Small, AccessibleName = "Capture transformed identity preview" };
                var voice = new CheckBox { Text = "Include VOXTRIX voice settings (references the local model; never copies it)",
                    Left = 18, Top = 108 + (offerCapture ? 32 : 0), Width = 410, Height = 30, Checked = offerVoice,
                    Enabled = offerVoice, ForeColor = Ui.Spectral, BackColor = Ui.Obsidian,
                    Font = Ui.Small, AccessibleName = "Include voice conversion settings" };
                var save = new FluxButton { Text = "Save identity", Icon = FluxIcon.Save, Kind = FluxButtonKind.Primary,
                    Left = 174, Top = buttonTop, Width = 138, Height = 32 };
                var cancel = new FluxButton { Text = "Cancel", Kind = FluxButtonKind.Ghost,
                    Left = 320, Top = buttonTop, Width = 108, Height = 32 };
                string result = null;
                bool captureChosen = false;
                bool voiceChosen = false;
                save.Click += (s, e) => {
                    try
                    {
                        result = IdentityStore.NormalizeName(input.Text);
                        captureChosen = offerCapture && capture.Checked;
                        voiceChosen = offerVoice && voice.Checked;
                        form.DialogResult = DialogResult.OK;
                        form.Close();
                    }
                    catch (FormatException error)
                    {
                        SetStatus(error.Message, true);
                        input.Focus();
                        input.SelectAll();
                    }
                };
                cancel.Click += (s, e) => { form.DialogResult = DialogResult.Cancel; form.Close(); };
                input.KeyDown += (s, e) => {
                    if (e.KeyCode == Keys.Enter) { save.PerformClick(); e.SuppressKeyPress = true; }
                };
                form.KeyDown += (s, e) => { if (e.KeyCode == Keys.Escape) cancel.PerformClick(); };
                form.Controls.Add(heading);
                form.Controls.Add(input);
                form.Controls.Add(note);
                if (offerCapture) form.Controls.Add(capture);
                if (offerVoice) form.Controls.Add(voice);
                form.Controls.Add(save);
                form.Controls.Add(cancel);
                form.AcceptButton = save;
                form.CancelButton = cancel;
                form.Shown += (s, e) => { input.Focus(); input.SelectAll(); };
                if (form.ShowDialog(this) == DialogResult.OK)
                {
                    capturePreview = captureChosen;
                    includeVoice = voiceChosen;
                    return result;
                }
                return null;
            }
        }

        private void MarkIdentitySaved(IdentityRecord record, string path)
        {
            activeIdentity = record.Clone();
            activeIdentityFile = path;
            activeIdentityAvatar = IdentityStore.ResolveAvatar(root, record);
            activeFile = null;
            saved = Profiles.Clone(geometry);
            Remember();
            Title();
            RefreshContextChips();
        }

        private void UpdateActiveIdentityMetadata(IdentityRecord record, string path)
        {
            activeIdentity = record.Clone();
            activeIdentityFile = path;
            activeIdentityAvatar = IdentityStore.ResolveAvatar(root, record);
            Remember();
            Title();
            RefreshContextChips();
        }

        private void RestoreIdentityPreference(string path)
        {
            try
            {
                if (!File.Exists(path)) throw new FileNotFoundException("The last identity file is missing.", path);
                string identityFolder = Path.GetFullPath(IdentityStore.Folder(root)).TrimEnd(Path.DirectorySeparatorChar) + Path.DirectorySeparatorChar;
                if (!Path.GetFullPath(path).StartsWith(identityFolder, StringComparison.OrdinalIgnoreCase))
                    throw new FormatException("The last identity must be inside the portable identities folder.");
                var record = IdentityStore.Load(path, root);
                geometry = Profiles.Clone(record.Appearance);
                saved = Profiles.Clone(geometry);
                object blend;
                if (geometry.TryGetValue("gpen_strength", out blend) && blend != null)
                    gpen = (decimal)Convert.ToDouble(blend, CultureInfo.InvariantCulture);
                activeIdentity = record.Clone();
                activeIdentityFile = path;
                activeIdentityAvatar = IdentityStore.ResolveAvatar(root, record);
                activeFile = null;
                avatar = activeIdentityAvatar;
                selectedCosmetrixLook = record.MakeupPreset;
                var missing = IdentityStore.MissingAssets(root, record);
                if (missing.Count != 0)
                    SetStatus("Last identity restored with missing assets: " + string.Join("; ", missing.ToArray()), true);
            }
            catch (Exception error)
            {
                if (!(error is IOException || error is UnauthorizedAccessException ||
                      error is FormatException || error is ArgumentException)) throw;
                SetStatus("Last identity could not be opened. " + error.Message, true);
            }
        }

        // Idempotent: writes only identities that do not exist yet.  Existing
        // user-owned identities, edits and preferences are never overwritten.
        private void SeedGenesisIdentities(bool restoreDeleted)
        {
            int created;
            var errors = GenesisCatalog.Seed(root, restoreDeleted, out created);
            if (errors.Count != 0) SetStatus("Included identities could not be fully restored. " + string.Join(" ", errors.ToArray()), true);
            else if (restoreDeleted) SetStatus(created == 0 ? "All included GENESIS identities are already in your wardrobe." :
                "Restored " + created + " included GENESIS " + (created == 1 ? "identity." : "identities."), false);
        }

        // ÆON is the introductory face source for fresh installations.  Selecting
        // it never starts the camera; it only supplies the face for later transformation.
        private string IntroductoryFacePath()
        {
            return IdentityStore.ResolveReference(root, GenesisCatalog.Definitions[0].AssetReference);
        }

        private bool CanCaptureIdentityPreview()
        {
            return engine != null && preview.Frame != null && System.Diagnostics.Stopwatch.GetTimestamp() < frameUntil;
        }

        private bool BeginIdentityPreviewCapture(IdentityRecord record)
        {
            if (!CanCaptureIdentityPreview()) return false;
            Bitmap sourceCopy;
            try { sourceCopy = new Bitmap(preview.Frame); }
            catch (Exception) { return false; }
            string target = Path.Combine(IdentityStore.PreviewFolder(root), "preview-" + record.Id + ".png");
            record.PreviewReference = IdentityStore.PortableReference(root, target);
            string recordName = record.Name;
            Task.Run(() => {
                try
                {
                    using (sourceCopy)
                    using (var thumbnail = new Bitmap(320, 200, System.Drawing.Imaging.PixelFormat.Format24bppRgb))
                    {
                        using (var graphics = Graphics.FromImage(thumbnail))
                        {
                            graphics.Clear(Ui.Void);
                            graphics.InterpolationMode = System.Drawing.Drawing2D.InterpolationMode.HighQualityBicubic;
                            graphics.SmoothingMode = System.Drawing.Drawing2D.SmoothingMode.HighQuality;
                            double scale = Math.Min(320.0 / sourceCopy.Width, 200.0 / sourceCopy.Height);
                            int width = Math.Max(1, (int)Math.Round(sourceCopy.Width * scale));
                            int height = Math.Max(1, (int)Math.Round(sourceCopy.Height * scale));
                            graphics.DrawImage(sourceCopy, (320 - width) / 2, (200 - height) / 2, width, height);
                        }
                        byte[] bytes;
                        using (var encoded = new MemoryStream())
                        {
                            thumbnail.Save(encoded, System.Drawing.Imaging.ImageFormat.Png);
                            bytes = encoded.ToArray();
                        }
                        IdentityStore.WriteAtomicBytes(target, bytes);
                    }
                    if (!closing)
                        BeginInvoke(new Action(() => {
                            SetStatus("Captured transformed preview for " + recordName + ".", false);
                            if (page == "Identities") Navigate(page);
                        }));
                }
                catch (Exception)
                {
                    if (!closing)
                        BeginInvoke(new Action(() => SetStatus("Could not write the identity preview image.", true)));
                }
            });
            return true;
        }

        private void CapturePreviewFor(IdentityRecord record, string path)
        {
            TryIdentity(() => {
                if (!BeginIdentityPreviewCapture(record))
                {
                    SetStatus("Start a live transformation before capturing an identity preview.", true);
                    return;
                }
                string savedPath = IdentityStore.Save(root, record);
                if (activeIdentity != null && activeIdentity.Id == record.Id) UpdateActiveIdentityMetadata(record, savedPath);
                Navigate(page);
            });
        }

        private void RemovePreviewFor(IdentityRecord record, string path)
        {
            int choice = FluxDialog.Show(this, "Remove identity preview",
                "Remove the saved transformed-output preview for " + record.Name + "?",
                "The identity configuration and source image remain unchanged.",
                FluxIcon.Warning,
                new FluxDialog.ActionSpec { Text = "Remove preview", Kind = FluxButtonKind.Danger, Default = true },
                new FluxDialog.ActionSpec { Text = "Cancel", Kind = FluxButtonKind.Ghost, Cancel = true });
            if (choice != 0) return;
            TryIdentity(() => {
                string preview = IdentityStore.ResolvePreview(root, record);
                if (!string.IsNullOrEmpty(preview) && File.Exists(preview)) File.Delete(preview);
                record.PreviewReference = null;
                string savedPath = IdentityStore.Save(root, record);
                if (activeIdentity != null && activeIdentity.Id == record.Id) UpdateActiveIdentityMetadata(record, savedPath);
                Navigate(page);
            });
        }

        private void SaveIdentityAs()
        {
            bool capture, includeVoice;
            var voiceState = VoiceCaptureState(true);
            string name = PromptIdentityName("Save FLUX//IDENTITY", activeIdentity == null ? "New identity" : activeIdentity.Name + " variation",
                CanCaptureIdentityPreview(), voiceState != null, out capture, out includeVoice);
            if (name == null) return;
            TryIdentity(() => {
                var record = IdentityStore.Create(name, geometry, IdentityStore.PortableReference(root, avatar), selectedCosmetrixLook,
                    includeVoice ? voiceState : null);
                if (voiceAcousticAuthored) record.Acoustics = VoiceCaptureAcoustics();
                RequireVoiceAssets(record.Voice);
                if (capture && !BeginIdentityPreviewCapture(record))
                    throw new InvalidOperationException("The live transformed frame became unavailable before capture.");
                string path = IdentityStore.Save(root, record);
                MarkIdentitySaved(record, path);
                SetStatus("Identity saved — " + name, false);
                Navigate(page);
            });
        }

        private void SaveCurrentAppearance()
        {
            if (activeIdentity != null) UpdateActiveIdentity();
            else SaveIdentityAs();
        }

        private void UpdateActiveIdentity()
        {
            if (activeIdentity == null) { SaveIdentityAs(); return; }
            TryIdentity(() => {
                var updated = activeIdentity.Clone();
                updated.Appearance = Profiles.Clone(geometry);
                updated.AvatarReference = IdentityStore.PortableReference(root, avatar);
                updated.MakeupPreset = selectedCosmetrixLook;
                var currentVoice = VoiceCaptureState(true);
                if (voiceAcousticAuthored) updated.Acoustics = VoiceCaptureAcoustics();
                else if (updated.Acoustics != null) updated.Acoustics = updated.Acoustics.Clone();
                if (currentVoice != null && updated.Voice != null)
                {
                    RequireVoiceAssets(currentVoice);
                    updated.Voice = currentVoice;
                }
                else if (currentVoice != null && updated.Voice == null)
                {
                    int voiceChoice = FluxDialog.Show(this, "Add voice to identity",
                        "Include the current VOXTRIX voice settings in " + updated.Name + "?",
                        "The identity will reference the selected local model and conversion settings. The model file itself is never copied or embedded.",
                        FluxIcon.Save,
                        new FluxDialog.ActionSpec { Text = "Add voice", Kind = FluxButtonKind.Primary, Default = true },
                        new FluxDialog.ActionSpec { Text = "Keep visual-only", Kind = FluxButtonKind.Secondary },
                        new FluxDialog.ActionSpec { Text = "Cancel update", Kind = FluxButtonKind.Ghost, Cancel = true });
                    if (voiceChoice == 2) return;
                    if (voiceChoice == 0)
                    {
                        RequireVoiceAssets(currentVoice);
                        updated.Voice = currentVoice;
                    }
                }
                string path = IdentityStore.Save(root, updated);
                MarkIdentitySaved(updated, path);
                SetStatus("Identity updated — " + updated.Name, false);
                Navigate(page);
            });
        }

        private string IdentitySwitchKind(bool avatarChanged, bool cosmeticChanged, bool nonCosmeticChanged)
        {
            if (avatarChanged) return cosmeticChanged || nonCosmeticChanged ? "full-identity" : "face-model";
            if (cosmeticChanged && !nonCosmeticChanged) return "makeup-only";
            return "configuration-only";
        }

        private void CaptureIdentityRollbackState()
        {
            identityRollbackRecord = activeIdentity == null ? null : activeIdentity.Clone();
            identityRollbackPath = activeIdentityFile;
            identityRollbackAvatar = activeIdentityAvatar;
            identityRollbackActiveFile = activeFile;
            identityRollbackCurrentAvatar = avatar;
            identityRollbackGeometry = Profiles.Clone(geometry);
            identityRollbackSaved = Profiles.Clone(saved);
            identityRollbackGpen = gpen;
            identityRollbackMakeup = selectedCosmetrixLook;
            identityRollbackVoice = VoiceCaptureState(false);
            identityRollbackAcousticAuthored = voiceAcousticAuthored;
            identityRollbackAcoustics = VoiceCaptureAcoustics();
        }

        private void ClearIdentityRollbackState()
        {
            identityRollbackRecord = null;
            identityRollbackPath = identityRollbackAvatar = identityRollbackActiveFile = identityRollbackCurrentAvatar = null;
            identityRollbackGeometry = identityRollbackSaved = null;
            identityRollbackMakeup = null;
            identityRollbackVoice = null;
            identityRollbackAcousticAuthored = false;
            identityRollbackAcoustics = null;
        }

        private void BeginIdentityMeasurement(string kind, bool avatarChange)
        {
            identityApplyKind = kind;
            identityMeasurementInitialRejection = engine == null ? null : engine.LastRejectedCommand;
            identityAvatarChangePending = avatarChange && engine != null && !synthetic;
            identityTargetAvatarGeneration = identityAvatarChangePending && engine != null ? engine.ExpectedAvatarGeneration + 1 : 0;
            identityMeasurementInitialRevision = engine == null ? 0 : engine.RequestedRevision;
            if (engine == null)
            {
                identitySwitchLatencies[kind] = 0.0;
                identityApplyPending = false;
                return;
            }
            identityApplyPending = true;
            identityApplyStartedQpc = System.Diagnostics.Stopwatch.GetTimestamp();
        }

        private void UpdateIdentityMeasurement()
        {
            if (!identityApplyPending) return;
            if (engine == null)
            {
                identityApplyPending = false;
                identityAvatarChangePending = false;
                ClearIdentityRollbackState();
                return;
            }
            long now = System.Diagnostics.Stopwatch.GetTimestamp();
            string rejection = engine.LastRejectedCommand;
            bool rejected = rejection != null && rejection != identityMeasurementInitialRejection;
            if (rejected)
            {
                RollbackIdentitySwitch("The engine reported a problem with those settings.", rejection);
                return;
            }
            bool revisionDone = !applying && engine.RequestedRevision > identityMeasurementInitialRevision &&
                engine.AppliedRevision >= engine.RequestedRevision;
            bool avatarDone = !identityAvatarChangePending || engine.AppliedAvatarGeneration >= identityTargetAvatarGeneration;
            if (revisionDone && avatarDone)
            {
                double latency = (now - identityApplyStartedQpc) * 1000.0 / System.Diagnostics.Stopwatch.Frequency;
                identitySwitchLatencies[identityApplyKind] = latency;
                identityApplyPending = false;
                identityAvatarChangePending = false;
                ClearIdentityRollbackState();
                SetStatus("Identity active — " + identityApplyKind + " switch " + latency.ToString("F0", CultureInfo.InvariantCulture) + " ms", false);
                return;
            }
            if ((now - identityApplyStartedQpc) * 1000.0 / System.Diagnostics.Stopwatch.Frequency > 45000)
                RollbackIdentitySwitch("Identity switch acknowledgment timed out.");
        }

        private void RollbackIdentitySwitch(string reason)
        {
            RollbackIdentitySwitch(reason, null);
        }

        private void RollbackIdentitySwitch(string reason, string technicalDetail)
        {
            bool avatarWasPending = identityAvatarChangePending;
            identityApplyPending = false;
            identityAvatarChangePending = false;
            if (identityRollbackGeometry != null)
            {
                geometry = Profiles.Clone(identityRollbackGeometry);
                saved = Profiles.Clone(identityRollbackSaved);
                gpen = identityRollbackGpen;
                selectedCosmetrixLook = identityRollbackMakeup;
                activeIdentity = identityRollbackRecord == null ? null : identityRollbackRecord.Clone();
                activeIdentityFile = identityRollbackPath;
                activeIdentityAvatar = identityRollbackAvatar;
                activeFile = identityRollbackActiveFile;
                avatar = identityRollbackCurrentAvatar;
                string voiceRollbackError = null;
                try { VoiceApplyIdentityState(identityRollbackVoice); }
                catch (Exception voiceError) { voiceRollbackError = voiceError.Message; }
                try { VoiceRestoreAcousticRollback(identityRollbackAcousticAuthored, identityRollbackAcoustics); }
                catch (Exception) { }
                Remember();
                Title();
                RefreshContextChips();
                if (engine != null)
                {
                    if (avatarWasPending && !synthetic && !string.IsNullOrEmpty(avatar)) SwitchAvatarLive(avatar);
                    else Changed();
                }
                SetStatus("That identity could not be applied, so your previous identity was restored. Output stayed private. " + reason +
                    (voiceRollbackError == null ? "" : " Voice rollback failed: " + voiceRollbackError), true, technicalDetail);
                Navigate(page);
            }
            else SetStatus(reason + " Output remains privacy-safe.", true);
            ClearIdentityRollbackState();
        }

        private void ApplyIdentityRecord(IdentityRecord record, string path, bool bypassDraftGuard)
        {
            if (record == null) return;
            if (IdentityOperationInProgress())
            {
                SetStatus("An identity switch is already in progress. Wait for its acknowledgment before switching again.", true);
                return;
            }
            if (!bypassDraftGuard && !ConfirmDraft("Apply this identity and replace the unsaved active appearance?",
                "Save & apply", "Apply without saving")) return;
            TryIdentity(() => {
                string resolvedAvatar = IdentityStore.ResolveAvatar(root, record);
                var missing = IdentityStore.MissingAssets(root, record);
                var missingVoice = IdentityStore.MissingVoiceAssets(root, record);
                bool avatarMissing = !string.IsNullOrEmpty(record.AvatarReference) &&
                    (string.IsNullOrEmpty(resolvedAvatar) || !File.Exists(resolvedAvatar));
                if (avatarMissing)
                {
                    FluxDialog.Show(this, "Identity assets missing",
                        "The source image required by " + record.Name + " is missing.",
                        string.Join("\r\n", missing.ToArray()) + "\r\n\r\nRestore the asset or import a portable copy before applying this identity.",
                        FluxIcon.Warning,
                        new FluxDialog.ActionSpec { Text = "OK", Kind = FluxButtonKind.Primary, Default = true });
                    return;
                }
                if (missingVoice.Count != 0)
                {
                    FluxDialog.Show(this, "Identity voice assets missing",
                        "The voice model or retrieval index required by " + record.Name + " is missing.",
                        string.Join("\r\n", missingVoice.ToArray()) + "\r\n\r\nVoice models are external user data and are never embedded in identity exports. Relink the file through Edit before applying this complete identity.",
                        FluxIcon.Warning,
                        new FluxDialog.ActionSpec { Text = "OK", Kind = FluxButtonKind.Primary, Default = true });
                    return;
                }

                bool avatarChanged = !string.Equals(avatar ?? "", resolvedAvatar ?? "", StringComparison.OrdinalIgnoreCase);
                bool cosmeticChanged = false, nonCosmeticChanged = false;
                var cosmetic = new HashSet<string>(CosmeticIds(), StringComparer.Ordinal);
                foreach (var parameter in Registry.Params)
                {
                    object beforeValue, afterValue;
                    geometry.TryGetValue(parameter.Id, out beforeValue);
                    record.Appearance.TryGetValue(parameter.Id, out afterValue);
                    if (object.Equals(beforeValue ?? parameter.Neutral, afterValue ?? parameter.Neutral)) continue;
                    if (cosmetic.Contains(parameter.Id)) cosmeticChanged = true;
                    else nonCosmeticChanged = true;
                }
                string kind = IdentitySwitchKind(avatarChanged, cosmeticChanged, nonCosmeticChanged);
                CaptureIdentityRollbackState();
                if (record.Voice != null) VoiceApplyIdentityState(record.Voice);
                if (record.Acoustics != null) VoiceApplyAcousticIdentity(record.Acoustics);
                var before = Profiles.Clone(geometry);
                geometry = Profiles.Clone(record.Appearance);
                RecordAppearanceSnapshot(before, geometry);
                object blend;
                if (geometry.TryGetValue("gpen_strength", out blend) && blend != null)
                    gpen = (decimal)Convert.ToDouble(blend, CultureInfo.InvariantCulture);
                selectedCosmetrixLook = record.MakeupPreset;
                if (engine == null && record.PreferredWidth != null && record.PreferredHeight != null && record.PreferredFps != null)
                {
                    width = record.PreferredWidth.Value;
                    height = record.PreferredHeight.Value;
                    fps = record.PreferredFps.Value;
                    preset = "Custom";
                }

                activeIdentity = record.Clone();
                activeIdentityFile = path;
                activeIdentityAvatar = resolvedAvatar;
                activeFile = null;
                saved = Profiles.Clone(geometry);
                BeginIdentityMeasurement(kind, avatarChanged);
                avatar = resolvedAvatar;
                Remember();
                Title();

                if (engine != null && !synthetic && avatarChanged)
                {
                    SetStatus("Switching identity — loading the replacement source safely.", false);
                    SwitchAvatarLive(resolvedAvatar);
                }
                else if (engine != null)
                {
                    SetStatus("Applying identity configuration…", false);
                    Changed();
                }
                else
                {
                    Clear("Identity ready · camera standby");
                }
                Navigate(page);
            });
        }

        private void RevertActiveIdentity()
        {
            if (activeIdentity == null) return;
            ApplyIdentityRecord(activeIdentity, activeIdentityFile, true);
        }

        private void RenameIdentity(IdentityRecord record, string path)
        {
            bool unused, unusedVoice;
            string name = PromptIdentityName("Rename identity", record.Name, false, false, out unused, out unusedVoice);
            if (name == null) return;
            TryIdentity(() => {
                var renamed = record.Clone();
                renamed.Name = name;
                string savedPath = IdentityStore.Save(root, renamed);
                if (activeIdentity != null && activeIdentity.Id == renamed.Id) UpdateActiveIdentityMetadata(renamed, savedPath);
                SetStatus("Identity renamed — " + name, false);
                Navigate(page);
            });
        }

        private void RelinkIdentityAvatar(IdentityRecord record, string path)
        {
            using (var dialog = new OpenFileDialog {
                Title = "Relink a source image you have consent to use",
                Filter = "Images|*.png;*.jpg;*.jpeg;*.webp;*.bmp",
                CheckFileExists = true,
                RestoreDirectory = true })
            {
                if (dialog.ShowDialog(this) != DialogResult.OK) return;
                TryIdentity(() => {
                    var relinked = record.Clone();
                    relinked.AvatarReference = IdentityStore.PortableReference(root, ImportAvatarToLibrary(dialog.FileName));
                    string savedPath = IdentityStore.Save(root, relinked);
                    if (activeIdentity != null && activeIdentity.Id == relinked.Id)
                    {
                        activeIdentity = relinked.Clone();
                        activeIdentityFile = savedPath;
                        activeIdentityAvatar = IdentityStore.ResolveAvatar(root, relinked);
                        Remember();
                    }
                    SetStatus("Identity source relinked — " + relinked.Name, false);
                    Navigate(page);
                });
            }
        }

        private void UpdateRelinkedIdentity(IdentityRecord relinked, string status)
        {
            string savedPath = IdentityStore.Save(root, relinked);
            if (activeIdentity != null && activeIdentity.Id == relinked.Id)
                UpdateActiveIdentityMetadata(relinked, savedPath);
            SetStatus(status, false);
            Navigate(page);
        }

        private void RelinkIdentityVoiceModel(IdentityRecord record, string path)
        {
            if (record.Voice == null) return;
            using (var dialog = new OpenFileDialog {
                Title = "Relink the local RVC voice model",
                Filter = "RVC voice model (*.pth)|*.pth",
                CheckFileExists = true,
                RestoreDirectory = true })
            {
                if (dialog.ShowDialog(this) != DialogResult.OK) return;
                TryIdentity(() => {
                    var relinked = record.Clone();
                    relinked.Voice.ModelReference = IdentityStore.PortableReference(root, dialog.FileName);
                    UpdateRelinkedIdentity(relinked, "Identity voice model relinked — " + relinked.Name);
                });
            }
        }

        private void RelinkIdentityVoiceIndex(IdentityRecord record, string path)
        {
            if (record.Voice == null) return;
            int choice = FluxDialog.Show(this, "Repair voice retrieval index",
                "Relink the retrieval index or remove retrieval from this identity?",
                "Voice models and indexes remain external user data; relinking never copies them. Clearing the index disables retrieval influence for this identity.",
                FluxIcon.Warning,
                new FluxDialog.ActionSpec { Text = "Relink index", Kind = FluxButtonKind.Primary, Default = true },
                new FluxDialog.ActionSpec { Text = "Clear index", Kind = FluxButtonKind.Secondary },
                new FluxDialog.ActionSpec { Text = "Cancel", Kind = FluxButtonKind.Ghost, Cancel = true });
            if (choice == 2) return;
            if (choice == 1)
            {
                TryIdentity(() => {
                    var relinked = record.Clone();
                    relinked.Voice.IndexReference = null;
                    relinked.Voice.IndexRate = 0.0;
                    UpdateRelinkedIdentity(relinked, "Identity retrieval index cleared — " + relinked.Name);
                });
                return;
            }
            using (var dialog = new OpenFileDialog {
                Title = "Relink the voice retrieval index",
                Filter = "Retrieval index (*.index)|*.index",
                CheckFileExists = true,
                RestoreDirectory = true })
            {
                if (dialog.ShowDialog(this) != DialogResult.OK) return;
                TryIdentity(() => {
                    var relinked = record.Clone();
                    relinked.Voice.IndexReference = IdentityStore.PortableReference(root, dialog.FileName);
                    UpdateRelinkedIdentity(relinked, "Identity retrieval index relinked — " + relinked.Name);
                });
            }
        }

        private void RemoveIdentityVoice(IdentityRecord record, string path)
        {
            if (record.Voice == null) return;
            int choice = FluxDialog.Show(this, "Remove voice from identity",
                "Remove VOXTRIX voice settings from " + record.Name + "?",
                "The identity becomes visual-only and schema-compatible with older voiceless readers. This does not delete the external voice model and does not stop conversion if it is already running.",
                FluxIcon.Warning,
                new FluxDialog.ActionSpec { Text = "Remove voice", Kind = FluxButtonKind.Danger, Default = true },
                new FluxDialog.ActionSpec { Text = "Cancel", Kind = FluxButtonKind.Ghost, Cancel = true });
            if (choice != 0) return;
            TryIdentity(() => {
                var updated = record.Clone();
                updated.Voice = null;
                UpdateRelinkedIdentity(updated, "Voice settings removed — " + updated.Name);
            });
        }

        private void DuplicateIdentity(IdentityRecord record)
        {
            bool unused, unusedVoice;
            string name = PromptIdentityName("Duplicate identity", record.Name + " copy", false, false, out unused, out unusedVoice);
            if (name == null) return;
            TryIdentity(() => {
                var copy = IdentityStore.Duplicate(record, name);
                string savedPath = IdentityStore.Save(root, copy);
                SetStatus("Identity duplicated — " + name, false);
                int applyChoice = FluxDialog.Show(this, "Identity duplicated", name,
                    "Apply the duplicate now?", FluxIcon.Check,
                    new FluxDialog.ActionSpec { Text = "Apply duplicate", Kind = FluxButtonKind.Primary, Default = true,
                        Icon = FluxIcon.Check },
                    new FluxDialog.ActionSpec { Text = "Keep in wardrobe", Kind = FluxButtonKind.Secondary });
                if (applyChoice == 0) ApplyIdentityRecord(copy, savedPath, false);
                else Navigate(page);
            });
        }

        private bool DeleteIdentity(IdentityRecord record, string path)
        {
            int choice = FluxDialog.Show(this, "Delete identity",
                "Delete " + record.Name + " from the local identity wardrobe?",
                "The identity JSON and its generated preview are removed. Source images in the faces library are not deleted.",
                FluxIcon.Warning,
                new FluxDialog.ActionSpec { Text = "Delete identity", Kind = FluxButtonKind.Danger, Default = true },
                new FluxDialog.ActionSpec { Text = "Cancel", Kind = FluxButtonKind.Ghost, Cancel = true });
            if (choice != 0) return false;
            bool deleted = false;
            TryIdentity(() => {
                if (File.Exists(path)) File.Delete(path);
                string preview = IdentityStore.ResolvePreview(root, record);
                string previewFolder = Path.GetFullPath(IdentityStore.PreviewFolder(root)).TrimEnd(Path.DirectorySeparatorChar) + Path.DirectorySeparatorChar;
                if (!string.IsNullOrEmpty(preview) && File.Exists(preview) &&
                    Path.GetFullPath(preview).StartsWith(previewFolder, StringComparison.OrdinalIgnoreCase))
                    File.Delete(preview);
                if (activeIdentity != null && activeIdentity.Id == record.Id)
                {
                    activeIdentity = null;
                    activeIdentityFile = null;
                    activeIdentityAvatar = null;
                    Remember();
                }
                deleted = true;
                SetStatus("Identity deleted — " + record.Name, false);
                Navigate(page);
            });
            return deleted;
        }

        private void ExportIdentity(IdentityRecord record)
        {
            int choice = FluxDialog.Show(this, "Export identity",
                "Choose how portable this identity export should be.",
                "Configuration-only exports reference local assets. Portable exports explicitly embed the source image and transformed preview when present. Voice models are never embedded or copied; voice-aware exports retain local references that may need relinking. Never share imagery or voice references you do not have consent to redistribute.",
                FluxIcon.Save,
                new FluxDialog.ActionSpec { Text = "Portable copy", Kind = FluxButtonKind.Primary, Icon = FluxIcon.Save, Default = true },
                new FluxDialog.ActionSpec { Text = "Configuration only", Kind = FluxButtonKind.Secondary },
                new FluxDialog.ActionSpec { Text = "Cancel", Kind = FluxButtonKind.Ghost, Cancel = true });
            if (choice == 2) return;
            using (var dialog = new SaveFileDialog {
                Title = "Export FLUX//IDENTITY",
                Filter = "FLUXFORM identity JSON (*.json)|*.json",
                FileName = record.Name + ".json",
                RestoreDirectory = true,
                InitialDirectory = Directory.Exists(IdentityStore.Folder(root)) ? IdentityStore.Folder(root) : root })
            {
                if (dialog.ShowDialog(this) != DialogResult.OK) return;
                TryIdentity(() => {
                    IdentityStore.Export(root, record, dialog.FileName, choice == 0, choice == 0);
                    SetStatus("Identity exported — " + Path.GetFileName(dialog.FileName), false);
                });
            }
        }

        private void ImportIdentity()
        {
            using (var dialog = new OpenFileDialog {
                Title = "Import FLUX//IDENTITY",
                Filter = "FLUXFORM identity JSON (*.json)|*.json",
                CheckFileExists = true,
                RestoreDirectory = true,
                InitialDirectory = Directory.Exists(IdentityStore.Folder(root)) ? IdentityStore.Folder(root) : root })
            {
                if (dialog.ShowDialog(this) != DialogResult.OK) return;
                TryIdentity(() => {
                    string savedPath;
                    var imported = IdentityStore.Import(root, dialog.FileName, out savedPath);
                    var importMissing = IdentityStore.MissingAssets(root, imported);
            importMissing.AddRange(IdentityStore.MissingVoiceAssets(root, imported));
                    int choice = FluxDialog.Show(this, "Identity imported", imported.Name,
                        "The identity was validated and added to the local wardrobe." +
                        (importMissing.Count == 0 ? " Apply it now?" :
                        "\r\n\r\nMissing assets:\r\n" + string.Join("\r\n", importMissing.ToArray()) +
                        "\r\n\r\nIt can be kept in the wardrobe and repaired through Edit → Relink source image / voice model."),
                        importMissing.Count == 0 ? FluxIcon.Check : FluxIcon.Warning,
                        new FluxDialog.ActionSpec { Text = "Apply identity", Kind = FluxButtonKind.Primary, Icon = FluxIcon.Check, Default = true },
                        new FluxDialog.ActionSpec { Text = "Keep in wardrobe", Kind = FluxButtonKind.Secondary });
                    if (choice == 0) ApplyIdentityRecord(imported, savedPath, false);
                    else Navigate(page);
                });
            }
        }

        private void ImportLegacyProfileAsIdentity()
        {
            using (var dialog = new OpenFileDialog {
                Title = "Import legacy appearance profile as an identity",
                Filter = "PORTAL appearance profile (*.json)|*.json",
                CheckFileExists = true,
                RestoreDirectory = true,
                InitialDirectory = Directory.Exists(ProfilesFolder) ? ProfilesFolder : root })
            {
                if (dialog.ShowDialog(this) != DialogResult.OK) return;
                bool unused, unusedVoice;
                string name = PromptIdentityName("Name imported identity", Path.GetFileNameWithoutExtension(dialog.FileName), false, false, out unused, out unusedVoice);
                if (name == null) return;
                TryIdentity(() => {
                    var values = Profiles.Load(dialog.FileName);
                    var record = IdentityStore.Create(name, values, IdentityStore.PortableReference(root, avatar), selectedCosmetrixLook, null);
                    string savedPath = IdentityStore.Save(root, record);
                    SetStatus("Legacy profile converted into identity — " + name, false);
                    ApplyIdentityRecord(record, savedPath, false);
                });
            }
        }

        private IdentityLibraryEntry FindEntry(IdentityRecord record, string path)
        {
            foreach (var entry in IdentityStore.List(root))
                if (entry.Valid && (entry.Record.Id == record.Id || string.Equals(entry.Path, path, StringComparison.OrdinalIgnoreCase)))
                    return entry;
            return null;
        }

        private void ShowIdentityEditor(IdentityLibraryEntry entry)
        {
            if (entry == null || !entry.Valid) return;
            var record = entry.Record;
            const int contentWidth = 544, buttonWidth = 264, fullWidth = 536;
            const int formWidth = 600, bandHeight = 44;
            var hints = Ui.SharedTooltip();
            using (var form = new Form {
                Text = "FLUX//IDENTITY  /  " + record.Name, Width = formWidth,
                StartPosition = FormStartPosition.CenterParent, BackColor = Ui.Obsidian,
                ForeColor = Ui.Spectral, Font = Ui.Body, FormBorderStyle = FormBorderStyle.None,
                ShowInTaskbar = false, KeyPreview = true })
            {
                BrandAssets.Apply(form);

                // Borderless pop-out chrome consistent with FluxDialog: a void
                // title band with the gold icon plate, structure separator and a
                // ghost close button; the band drags the window.
                var band = new Panel { Left = 1, Top = 1, Width = formWidth - 2, Height = bandHeight, BackColor = Ui.Void };
                band.Paint += (s, e) => {
                    using (var brush = new SolidBrush(Ui.Void))
                        e.Graphics.FillRectangle(brush, band.ClientRectangle);
                    using (var brush = new SolidBrush(Ui.StructureSoft))
                        e.Graphics.FillRectangle(brush, 0, band.Height - 1, band.Width, 1);
                    e.Graphics.SmoothingMode = System.Drawing.Drawing2D.SmoothingMode.AntiAlias;
                    using (var path = Ui.CutPanel(new Rectangle(12, 12, 19, 19), 5)) {
                        Ui.FillPath(e.Graphics, path, Ui.Carbon);
                        Ui.StrokePath(e.Graphics, path, Ui.Gold, 1.1f);
                    }
                    FluxIcons.Draw(e.Graphics, FluxIcon.Profiles, new Rectangle(16, 16, 11, 11), Ui.Cyan, 1.4f);
                };
                var bandTitle = new Label { Text = "FLUX//IDENTITY  /  " + record.Name, Font = Ui.DialogTitle,
                    ForeColor = Ui.Gold, Left = 42, Top = 0, Width = formWidth - 130, Height = bandHeight,
                    TextAlign = ContentAlignment.MiddleLeft, UseMnemonic = false, BackColor = Ui.Void, AutoEllipsis = true };
                var bandClose = new FluxButton { Icon = FluxIcon.Close, IconOnly = true, Kind = FluxButtonKind.Ghost,
                    Width = 30, Height = 26, Left = formWidth - 40, Top = 9, BackColor = Ui.Void, AccessibleName = "Close identity details" };
                bandClose.Click += (s, e) => form.Close();
                band.Controls.Add(bandTitle);
                band.Controls.Add(bandClose);
                bool bandDragging = false;
                Point bandDragOrigin = Point.Empty, bandDragStart = Point.Empty;
                MouseEventHandler dragDown = (s, e) => {
                    if (e.Button != MouseButtons.Left) return;
                    bandDragging = true; bandDragOrigin = Cursor.Position; bandDragStart = form.Location;
                };
                MouseEventHandler dragMove = (s, e) => {
                    if (!bandDragging) return;
                    var pos = Cursor.Position;
                    form.Location = new Point(bandDragStart.X + pos.X - bandDragOrigin.X, bandDragStart.Y + pos.Y - bandDragOrigin.Y);
                };
                MouseEventHandler dragUp = (s, e) => bandDragging = false;
                foreach (var surface in new Control[] { band, bandTitle })
                {
                    surface.MouseDown += dragDown;
                    surface.MouseMove += dragMove;
                    surface.MouseUp += dragUp;
                }

                // No scrollbar anywhere: the content is measured after layout and
                // the window is sized to fit it exactly (see below).
                var panel = new FlowLayoutPanel { Left = 1, Top = 1 + bandHeight, Width = formWidth - 2, Height = 10,
                    FlowDirection = FlowDirection.TopDown, WrapContents = false,
                    Padding = new Padding(27, 16, 27, 0), BackColor = Ui.Obsidian };
                form.Controls.Add(panel);
                form.Controls.Add(band);
                band.BringToFront();

                panel.Controls.Add(new Label { Text = record.Name, Width = contentWidth, Height = 34, Font = Ui.Heading,
                    ForeColor = Ui.Spectral, UseMnemonic = false, Margin = new Padding(0, 0, 0, 0) });
                panel.Controls.Add(new Label { Text = "Created  " + record.CreatedUtc + "   •   Modified  " + record.ModifiedUtc,
                    Width = contentWidth, Height = 20, Font = Ui.Small, ForeColor = Ui.Muted, UseMnemonic = false,
                    Margin = new Padding(0, 0, 0, 0) });

                Func<string, Label> kicker = text => {
                    var label = new Label { Text = text, Width = contentWidth, Height = 20, Font = Ui.Section,
                        ForeColor = Ui.Cyan, UseMnemonic = false, Margin = new Padding(0, 16, 0, 6) };
                    panel.Controls.Add(label);
                    return label;
                };

                var facts = new TableLayoutPanel { Width = contentWidth, AutoSize = true, ColumnCount = 2,
                    Margin = new Padding(0, 14, 0, 0), Padding = new Padding(14, 10, 14, 10), BackColor = Ui.Carbon };
                facts.ColumnStyles.Add(new ColumnStyle(SizeType.Absolute, 96));
                facts.ColumnStyles.Add(new ColumnStyle(SizeType.Absolute, 420));
                Action<string, string, Color, string> fact = (key, value, color, tip) => {
                    int row = facts.RowCount++;
                    facts.RowStyles.Add(new RowStyle(SizeType.Absolute, 24));
                    facts.Controls.Add(new Label { Text = key, Dock = DockStyle.Fill, Font = Ui.Small, ForeColor = Ui.Muted,
                        UseMnemonic = false, TextAlign = ContentAlignment.MiddleLeft }, 0, row);
                    var valueLabel = new Label { Text = value, Dock = DockStyle.Fill, Font = Ui.Body, ForeColor = color,
                        UseMnemonic = false, AutoEllipsis = true, TextAlign = ContentAlignment.MiddleLeft };
                    hints.SetToolTip(valueLabel, tip);
                    facts.Controls.Add(valueLabel, 1, row);
                };
                string avatarPath = IdentityStore.ResolveAvatar(root, record);
                var missing = IdentityStore.MissingAssets(root, record);
                var missingVoice = IdentityStore.MissingVoiceAssets(root, record);
                string previewPath = IdentityStore.ResolvePreview(root, record);
                bool hasPreview = File.Exists(previewPath ?? "");
                bool cosmetrix = Profiles.GetBool(record.Appearance, "cosmetrix_enabled");
                string voiceSummary = record.Voice == null ? "visual-only / voice unmanaged" :
                    Path.GetFileName(IdentityStore.ResolveReference(root, record.Voice.ModelReference) ?? record.Voice.ModelReference) +
                    "  •  pitch " + record.Voice.Pitch.ToString("0.0", CultureInfo.InvariantCulture) +
                    "  •  block " + record.Voice.BlockMs.ToString("0", CultureInfo.InvariantCulture) + " ms";
                fact("Source", avatarPath == null ? "camera-only / no source image" : Path.GetFileName(avatarPath),
                    avatarPath == null ? Ui.Muted : Ui.Spectral, avatarPath ?? "camera-only / no source image");
                fact("Makeup", (cosmetrix ? record.MakeupPreset : "disabled") + "   •   " +
                    LibraryProfileModifiedCount(record.Appearance) + " controls modified", cosmetrix ? Ui.Spectral : Ui.Muted, record.MakeupPreset);
                fact("Voice", voiceSummary, record.Voice == null ? Ui.Muted : Ui.Spectral, voiceSummary);
                fact("Preview", hasPreview ? "Captured" : "Not captured", hasPreview ? Ui.Success : Ui.Muted, previewPath ?? "No transformed preview");
                panel.Controls.Add(facts);

                var allMissing = new List<string>(missing);
                allMissing.AddRange(missingVoice);
                if (allMissing.Count != 0)
                {
                    kicker("NEEDS ATTENTION").ForeColor = Ui.Warning;
                    panel.Controls.Add(new Label { Text = string.Join("\r\n", allMissing.ToArray()), AutoSize = true,
                        MaximumSize = new Size(contentWidth, 0), Font = Ui.Small, ForeColor = Ui.Warning, UseMnemonic = false });
                }

                Action closeRefresh = () => { form.Close(); };
                Func<FlowLayoutPanel> grid = () => {
                    var flow = new FlowLayoutPanel { Width = contentWidth, AutoSize = true, WrapContents = true,
                        Margin = new Padding(0), Padding = new Padding(0), BackColor = Ui.Obsidian };
                    panel.Controls.Add(flow);
                    return flow;
                };
                Action<Control, string, FluxIcon, FluxButtonKind, bool, Action> add = (host, text, icon, kind, full, action) => {
                    var button = new FluxButton { Text = text, Icon = icon, Kind = kind, Width = full ? fullWidth : buttonWidth,
                        Height = 34, Margin = new Padding(0, 0, 8, 8), Font = Ui.ButtonSmall, TextAlignCenteredWithIcon = true };
                    button.Click += (s, e) => action();
                    host.Controls.Add(button);
                };

                kicker("USE");
                add(panel, "Apply identity", FluxIcon.Check, FluxButtonKind.Primary, true, () => { closeRefresh(); ApplyIdentityRecord(record, entry.Path, false); });

                kicker("MODIFY");
                var modify = grid();
                add(modify, "Rename identity", FluxIcon.Pencil, FluxButtonKind.Secondary, false, () => { RenameIdentity(record, entry.Path); closeRefresh(); });
                add(modify, "Duplicate identity", FluxIcon.Plus, FluxButtonKind.Secondary, false, () => { DuplicateIdentity(record); closeRefresh(); });
                add(modify, "Relink source image", FluxIcon.Route, FluxButtonKind.Secondary, false, () => { RelinkIdentityAvatar(record, entry.Path); closeRefresh(); });
                if (record.Voice != null)
                    add(modify, "Relink voice model", FluxIcon.Voice, FluxButtonKind.Secondary, false, () => { RelinkIdentityVoiceModel(record, entry.Path); closeRefresh(); });
                if (record.Voice != null && !string.IsNullOrEmpty(record.Voice.IndexReference))
                    add(modify, "Relink / clear voice index", FluxIcon.Voice, FluxButtonKind.Secondary, false, () => { RelinkIdentityVoiceIndex(record, entry.Path); closeRefresh(); });
                if (record.Voice != null)
                    add(modify, "Remove voice settings", FluxIcon.Undo, FluxButtonKind.Secondary, false, () => { RemoveIdentityVoice(record, entry.Path); closeRefresh(); });

                kicker("PREVIEW & SHARE");
                var share = grid();
                add(share, hasPreview ? "Recapture transformed preview" : "Capture transformed preview", FluxIcon.Capture, FluxButtonKind.Accent, false,
                    () => { CapturePreviewFor(record, entry.Path); closeRefresh(); });
                add(share, "Remove preview", FluxIcon.Undo, FluxButtonKind.Secondary, false, () => { RemovePreviewFor(record, entry.Path); closeRefresh(); });
                add(share, "Export identity", FluxIcon.Save, FluxButtonKind.Secondary, false, () => { ExportIdentity(record); closeRefresh(); });

                kicker("DANGER ZONE").ForeColor = Ui.Error;
                add(panel, "Delete identity", FluxIcon.Warning, FluxButtonKind.Danger, true, () => { if (DeleteIdentity(record, entry.Path)) closeRefresh(); });

                // Exact-fit height: managed layout runs before the handle exists,
                // so the real bottom edge of the content is already final here —
                // including any DPI-enforced button growth.  Sizing the window to
                // that measurement is what guarantees no scrollbar is ever needed.
                panel.PerformLayout();
                int bottom = 0;
                foreach (Control child in panel.Controls) bottom = Math.Max(bottom, child.Bottom);
                panel.Height = bottom + 16;
                form.Height = 1 + bandHeight + panel.Height + 1;
                form.Paint += (s, e) => {
                    using (var pen = new Pen(Ui.Structure, 1))
                        e.Graphics.DrawRectangle(pen, 0, 0, form.Width - 1, form.Height - 1);
                    using (var pen = new Pen(Ui.GoldDim, 1))
                        e.Graphics.DrawLine(pen, 1, 1, 46, 1);
                };
                form.KeyDown += (s, e) => { if (e.KeyCode == Keys.Escape) form.Close(); };
                form.ShowDialog(this);
            }
        }

        private void DrawIdentities()
        {
            SectionBlock("FLUX//IDENTITY");
            TextBlock(ActiveIdentityName() + (Dirty ? "  •  unsaved changes" : ""), Dirty ? Ui.Gold : Ui.Cyan);
            TextBlock("A complete identity preserves the source reference, transformation and refinement parameters, makeup state, preset metadata, optional VOXTRIX voice settings and its authentic transformed-output preview. Camera hardware, audio endpoints and machine preferences remain global; voice model files are referenced, never embedded.", Ui.Muted, 8);
            Add("Save identity as new", SaveIdentityAs).Kind = FluxButtonKind.Primary;
            Add("Update active identity", UpdateActiveIdentity, activeIdentity != null && Dirty).Kind = FluxButtonKind.Accent;
            Add("Revert to active identity", RevertActiveIdentity, activeIdentity != null && Dirty);
            Add("Capture / recapture transformed preview", () => {
                if (activeIdentity != null) CapturePreviewFor(activeIdentity, activeIdentityFile);
            }, activeIdentity != null && CanCaptureIdentityPreview());
            Add("Import identity", ImportIdentity);
            Add("Export active identity", () => { if (activeIdentity != null) ExportIdentity(activeIdentity); }, activeIdentity != null);
            Add("Edit active identity", () => {
                var entry = activeIdentity == null ? null : FindEntry(activeIdentity, activeIdentityFile);
                if (entry != null) ShowIdentityEditor(entry);
            }, activeIdentity != null);
            SectionBlock("Migration and legacy profiles");
            Add("Import legacy profile as identity", ImportLegacyProfileAsIdentity);
            Add("Save current appearance as legacy profile", SaveProfile);
            Add("Load legacy appearance profile", () => LoadProfile(false));
            TextBlock("Legacy schema v1/v2 profiles remain readable. They contain appearance parameters only; converting one creates a visual identity using the current source reference. Save a new identity after selecting a voice model to add VOXTRIX state.", Ui.Muted, 8);
        }

        // Cache membership, not ownership: visible PictureBox controls hold the
        // same references across paints, so an evicted entry must never be
        // disposed here — finalization reclaims it once the last card rebuild
        // drops the reference.  (Disposing on eviction broke every repainted
        // card beyond the cap in wardrobes with more than 48 distinct previews.)
        private void CacheIdentityPreview(string key, Image image)
        {
            if (identityPreviewCache.Count >= 48)
            {
                string first = new List<string>(identityPreviewCache.Keys)[0];
                identityPreviewCache.Remove(first);
            }
            identityPreviewCache[key] = image;
        }

        private Image PlaceholderIdentityImage(string key, string initials, FluxIcon icon, Color accent)
        {
            Image existing;
            if (identityPreviewCache.TryGetValue(key, out existing)) return existing;
            var image = new Bitmap(164, 104);
            using (var graphics = Graphics.FromImage(image))
            {
                graphics.Clear(Ui.Void);
                using (var brush = new SolidBrush(Ui.Blend(Ui.Carbon, Ui.Void, .35)))
                    graphics.FillRectangle(brush, 0, 0, 164, 104);
                using (var pen = new Pen(Ui.StructureSoft))
                    graphics.DrawRectangle(pen, 0, 0, 163, 103);
                FluxIcons.Draw(graphics, icon, new Rectangle(66, 20, 32, 32), accent, 1.7f);
                using (var brush = new SolidBrush(accent))
                using (var format = new StringFormat { Alignment = StringAlignment.Center })
                    graphics.DrawString(initials ?? "ID", Ui.SmallStrong, brush, new RectangleF(0, 62, 164, 22), format);
            }
            CacheIdentityPreview(key, image);
            return image;
        }

        private Image IdentityPreviewImage(IdentityLibraryEntry entry)
        {
            if (!entry.Valid)
                return PlaceholderIdentityImage("invalid|" + entry.Path, "ERR", FluxIcon.Warning, Ui.Error);
            var record = entry.Record;
            string preview = IdentityStore.ResolvePreview(root, record);
            if (string.IsNullOrEmpty(preview) || !File.Exists(preview))
            {
                string initials = record.Name.Length == 0 ? "ID" : record.Name.Substring(0, Math.Min(2, record.Name.Length)).ToUpperInvariant();
                return PlaceholderIdentityImage("empty|" + record.Id, initials, FluxIcon.Profiles, Ui.Muted);
            }
            string key = preview + "|" + File.GetLastWriteTimeUtc(preview).Ticks.ToString(CultureInfo.InvariantCulture);
            Image cached;
            if (identityPreviewCache.TryGetValue(key, out cached)) return cached;
            try
            {
                using (var stream = new FileStream(preview, FileMode.Open, FileAccess.Read, FileShare.ReadWrite))
                using (var source = Image.FromStream(stream))
                {
                    var image = new Bitmap(164, 104);
                    using (var graphics = Graphics.FromImage(image))
                    {
                        graphics.Clear(Ui.Void);
                        graphics.InterpolationMode = System.Drawing.Drawing2D.InterpolationMode.HighQualityBicubic;
                        double scale = Math.Min(164.0 / source.Width, 104.0 / source.Height);
                        int width = Math.Max(1, (int)(source.Width * scale));
                        int height = Math.Max(1, (int)(source.Height * scale));
                        graphics.DrawImage(source, (164 - width) / 2, (104 - height) / 2, width, height);
                    }
                    CacheIdentityPreview(key, image);
                    return image;
                }
            }
            catch (Exception)
            {
                return PlaceholderIdentityImage("broken|" + key, "ERR", FluxIcon.Warning, Ui.Warning);
            }
        }

        private void DrawIdentitySurface()
        {
            SurfaceHeading("FLUX//IDENTITY", "A personal wardrobe of complete personas. Select a card to restore its source reference, transformation parameters, refinement state, makeup configuration and—when present—VOXTRIX voice conversion settings.");
            int surfaceWidth = SurfaceWidth();
            var tools = new Panel { Width = surfaceWidth, Height = 78, Margin = new Padding(0, 0, 0, 10), BackColor = Ui.Obsidian };
            var save = new FluxButton { Text = "Save identity", Icon = FluxIcon.Save, Kind = FluxButtonKind.Primary,
                Left = 0, Top = 3, Width = 126, Height = 32, AccessibleName = "Save current appearance as identity" };
            save.Click += (s, e) => SaveIdentityAs();
            var import = new FluxButton { Text = "Import", Icon = FluxIcon.External, Kind = FluxButtonKind.Secondary,
                Left = 132, Top = 3, Width = 92, Height = 32, AccessibleName = "Import identity" };
            import.Click += (s, e) => ImportIdentity();
            var searchLabel = new Label { Text = "SEARCH", Left = 0, Top = 47, Width = 52, Height = 18,
                Font = Ui.MonoSmall, ForeColor = Ui.Faint, UseMnemonic = false, BackColor = Ui.Obsidian };
            var search = new TextBox { Left = 54, Top = 43, Width = Math.Max(70, tools.Width - 212),
                Text = identitySearch, BackColor = Ui.Carbon, ForeColor = Ui.Spectral,
                BorderStyle = BorderStyle.FixedSingle, Font = Ui.Small, AccessibleName = "Search identities" };
            var sort = new FluxDropdown { Left = tools.Width - 150, Top = 41, Width = 146,
                AccessibleName = "Sort identities" };
            sort.Items.Add("modified");
            sort.Items.Add("name");
            sort.SelectedItem = identitySort;
            sort.SelectionChangeCommitted += (s, e) => { identitySort = (string)sort.SelectedItem; RenderWorkspaceSurface("Identities"); };
            var searchClock = new Timer { Interval = 280 };
            searchClock.Tick += (s, e) => {
                searchClock.Stop();
                if (identitySearch == search.Text) { restoreIdentitySearchFocus = true; RenderWorkspaceSurface("Identities"); }
            };
            search.TextChanged += (s, e) => { identitySearch = search.Text; searchClock.Stop(); searchClock.Start(); };
            search.KeyDown += (s, e) => {
                if (e.KeyCode == Keys.Enter) { searchClock.Stop(); restoreIdentitySearchFocus = true; RenderWorkspaceSurface("Identities"); e.SuppressKeyPress = true; }
            };
            tools.Disposed += (s, e) => { searchClock.Stop(); searchClock.Dispose(); };
            tools.Resize += (s, e) => {
                search.Width = Math.Max(70, tools.Width - 212);
                sort.Left = tools.Width - 150;
            };
            hints.SetToolTip(search, "Filter identities by name.");
            hints.SetToolTip(sort, "Sort by modification time or alphabetically.");
            tools.Controls.Add(save);
            tools.Controls.Add(import);
            tools.Controls.Add(searchLabel);
            tools.Controls.Add(search);
            tools.Controls.Add(sort);
            workspaceContent.Controls.Add(tools);
            if (restoreIdentitySearchFocus)
            {
                restoreIdentitySearchFocus = false;
                search.Focus();
                search.SelectionStart = search.TextLength;
            }

            var entries = IdentityStore.List(root);
            IEnumerable<IdentityLibraryEntry> filtered = entries;
            if (!string.IsNullOrWhiteSpace(identitySearch))
                filtered = filtered.Where(entry => entry.Valid && entry.Record.Name.IndexOf(identitySearch.Trim(), StringComparison.OrdinalIgnoreCase) >= 0 ||
                    !entry.Valid && Path.GetFileName(entry.Path).IndexOf(identitySearch.Trim(), StringComparison.OrdinalIgnoreCase) >= 0);
            var ordered = filtered.OrderByDescending(entry => activeIdentity != null && entry.Valid && entry.Record.Id == activeIdentity.Id);
            ordered = identitySort == "name"
                ? ordered.ThenBy(entry => entry.Valid ? entry.Record.Name : Path.GetFileName(entry.Path), StringComparer.OrdinalIgnoreCase)
                : ordered.ThenByDescending(entry => { try { return File.GetLastWriteTimeUtc(entry.Path).Ticks; } catch (Exception) { return 0L; } });
            var shown = ordered.ToList();
            if (shown.Count == 0)
            {
                SurfaceCard(string.IsNullOrWhiteSpace(identitySearch) ? "YOUR IDENTITY WARDROBE IS EMPTY" : "NO MATCHING IDENTITIES",
                    string.IsNullOrWhiteSpace(identitySearch) ?
                    "Configure an appearance, then save it as a complete identity. The first card you create becomes a one-click return point." :
                    "No local identity name matches the current filter.", Ui.Warning);
                var create = new FluxButton { Text = "Create first identity", Icon = FluxIcon.Save,
                    Kind = FluxButtonKind.Primary, Width = 190, Height = 34, Margin = new Padding(0, 0, 0, 12) };
                create.Click += (s, e) => SaveIdentityAs();
                workspaceContent.Controls.Add(create);
                return;
            }

            int columns = surfaceWidth >= 520 ? 2 : 1;
            int cardWidth = Math.Max(230, (surfaceWidth - (columns - 1) * 10) / columns);
            int rows = (shown.Count + columns - 1) / columns;
            var grid = new TableLayoutPanel { Width = surfaceWidth, Height = rows * 218,
                ColumnCount = columns, Margin = new Padding(0, 0, 0, 8), BackColor = Ui.Obsidian };
            for (int c = 0; c < columns; c++) grid.ColumnStyles.Add(new ColumnStyle(SizeType.Percent, 100f / columns));
            for (int i = 0; i < shown.Count; i++)
            {
                var entry = shown[i];
                var record = entry.Record;
                bool valid = entry.Valid;
                bool active = valid && activeIdentity != null && record.Id == activeIdentity.Id;
                var missing = valid ? IdentityStore.MissingAssets(root, record) : new List<string>();
                var missingVoice = valid ? IdentityStore.MissingVoiceAssets(root, record) : new List<string>();
                var card = new SelectablePanel { Width = cardWidth, Height = 208, Margin = new Padding(0, 0, 9, 9),
                    BackColor = active ? Ui.CarbonRaised : Ui.Carbon,
                    Cursor = valid ? Cursors.Hand : Cursors.No,
                    AccessibleName = valid ? record.Name + " identity" : Path.GetFileName(entry.Path) + " invalid identity" };
                int imageX = Math.Max(10, (cardWidth - 164) / 2);
                var picture = new PictureBox { Left = imageX, Top = 9, Width = 164, Height = 104,
                    SizeMode = PictureBoxSizeMode.Zoom, Image = IdentityPreviewImage(entry), BackColor = Ui.Void };
                string titleText = valid ? record.Name : Path.GetFileNameWithoutExtension(entry.Path);
                var title = new Label { Text = titleText, Left = 10, Top = 119, Width = cardWidth - 20, Height = 20,
                    Font = active ? Ui.BodyStrong : Ui.Body, ForeColor = active ? Ui.Gold : valid ? Ui.Spectral : Ui.Error,
                    AutoEllipsis = true, UseMnemonic = false, TextAlign = ContentAlignment.MiddleCenter };
                string detail;
                if (!valid) detail = "Invalid identity document";
                else
                {
                    string source = string.IsNullOrEmpty(record.AvatarReference) ? "camera-only" : Path.GetFileName(record.AvatarReference);
                    string makeup = Profiles.GetBool(record.Appearance, "cosmetrix_enabled") ? record.MakeupPreset : "makeup off";
                    string voice = record.Voice == null ? "visual-only" :
                        "voice " + Path.GetFileNameWithoutExtension(record.Voice.ModelReference ?? "");
                    detail = source + "  •  " + makeup + "  •  " + voice;
                }
                var meta = new Label { Text = detail, Left = 10, Top = 140, Width = cardWidth - 20, Height = 17,
                    Font = Ui.Small, ForeColor = valid ? Ui.Muted : Ui.Error, AutoEllipsis = true,
                    UseMnemonic = false, TextAlign = ContentAlignment.MiddleCenter };
                string badgeText = active ? "ACTIVE" : !valid ? "INVALID" :
                    missing.Count != 0 && missingVoice.Count != 0 ? "ASSETS MISSING" :
                    missing.Count != 0 ? "SOURCE MISSING" : missingVoice.Count != 0 ? "VOICE MISSING" : "READY";
                Color badgeColor = active ? Ui.Gold : !valid || missing.Count != 0 || missingVoice.Count != 0 ? Ui.Warning : Ui.Cyan;
                var badge = new Label { Text = badgeText, Left = 10, Top = 158, Width = cardWidth - 20, Height = 16,
                    Font = Ui.MonoSmall, ForeColor = badgeColor, AutoEllipsis = true, UseMnemonic = false,
                    TextAlign = ContentAlignment.MiddleCenter };
                var apply = new FluxButton { Text = "Apply", Kind = FluxButtonKind.Primary,
                    Left = Math.Max(10, cardWidth / 2 - 76), Top = 176, Width = 72, Height = 25,
                    Font = Ui.ButtonSmall, Enabled = valid && missing.Count == 0 && missingVoice.Count == 0 && !IdentityOperationInProgress(),
                    AccessibleName = "Apply " + titleText };
                var edit = new FluxButton { Text = "Edit", Kind = FluxButtonKind.Secondary,
                    Left = Math.Max(88, cardWidth / 2 + 4), Top = 176, Width = 72, Height = 25,
                    Font = Ui.ButtonSmall, Enabled = valid, AccessibleName = "Edit " + titleText };
                card.Controls.Add(picture);
                card.Controls.Add(title);
                card.Controls.Add(meta);
                card.Controls.Add(badge);
                if (valid)
                {
                    card.Controls.Add(apply);
                    card.Controls.Add(edit);
                    var localEntry = entry;
                    EventHandler choose = (s, e) => ApplyIdentityRecord(localEntry.Record, localEntry.Path, false);
                    card.Click += choose;
                    picture.Click += choose;
                    title.Click += choose;
                    meta.Click += choose;
                    badge.Click += choose;
                    apply.Click += (s, e) => ApplyIdentityRecord(localEntry.Record, localEntry.Path, false);
                    edit.Click += (s, e) => ShowIdentityEditor(localEntry);
                    var tooltipMissing = new List<string>(missing);
                    tooltipMissing.AddRange(missingVoice);
                    string tooltip = valid ? record.Name + "\r\n" + detail +
                        (tooltipMissing.Count == 0 ? "" : "\r\nMissing: " + string.Join("; ", tooltipMissing.ToArray())) : entry.Error;
                    hints.SetToolTip(card, tooltip);
                    hints.SetToolTip(picture, string.IsNullOrEmpty(record.PreviewReference) ?
                        "No transformed preview captured yet. Use Edit → Capture transformed preview while live output is active." :
                        "Captured from real transformed output.");
                }
                card.Paint += (s, e) => {
                    using (var pen = new Pen(active ? Ui.Gold : card.Focused ? Ui.Cyan : Ui.Structure, active ? 1.8f : 1f))
                        e.Graphics.DrawRectangle(pen, 0, 0, card.Width - 1, card.Height - 1);
                };
                grid.Controls.Add(card, i % columns, i / columns);
            }
            workspaceContent.Controls.Add(grid);
            var summary = new Label { Text = shown.Count + " identit" + (shown.Count == 1 ? "y" : "ies") +
                "  •  configuration, makeup-only, face-model and full switching latency appear in FLUXSCOPE telemetry after use.",
                Font = Ui.Small, ForeColor = Ui.Faint, Width = surfaceWidth, Height = 34,
                Margin = new Padding(0, 0, 0, 10), UseMnemonic = false };
            workspaceContent.Controls.Add(summary);
        }
    }
}
