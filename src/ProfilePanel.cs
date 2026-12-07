using System;
using System.Collections.Generic;
using System.IO;
using System.Linq;
using System.Windows.Forms;

namespace Fluxform
{
    internal sealed partial class Portal
    {
        private string ProfilesFolder { get { return Path.Combine(root, "profiles"); } }
        private bool Dirty
        {
            get
            {
                bool parametersChanged = !Profiles.Equal(saved, geometry);
                if (activeIdentity == null) return parametersChanged;
                bool voiceChanged = activeIdentity.Voice != null &&
                    !activeIdentity.Voice.ConfigurationEquals(VoiceCaptureState(true));
                var acousticsNow = VoiceCaptureAcoustics();
                bool acousticChanged = (activeIdentity.Acoustics == null) != (acousticsNow == null) ||
                    (activeIdentity.Acoustics != null && !activeIdentity.Acoustics.Same(acousticsNow));
                return parametersChanged || voiceChanged || acousticChanged ||
                    !string.Equals(avatar ?? "", activeIdentityAvatar ?? "", StringComparison.OrdinalIgnoreCase);
            }
        }

        private void Title()
        {
            Text = "FLUXFORM  /  PORTAL" + (Dirty ? "  •  Unsaved appearance" : "");
            QueueRecovery();
        }

        // Three-way unsaved-draft resolution on the themed dialog shell.
        // Save persists through the normal profile path; when the save is
        // abandoned (no target chosen) the whole action is cancelled rather
        // than silently discarding.  Discard proceeds without saving.
        private bool ConfirmDraft(string message, string saveText, string discardText)
        {
            if (!Dirty) return true;
            int choice = FluxDialog.Show(this, "Unsaved appearance", message,
                "The active appearance holds adjustments that are not written to a profile.",
                FluxIcon.Save,
                new FluxDialog.ActionSpec { Text = saveText, Kind = FluxButtonKind.Primary, Icon = FluxIcon.Save, Default = true },
                new FluxDialog.ActionSpec { Text = discardText, Kind = FluxButtonKind.Danger },
                new FluxDialog.ActionSpec { Text = "Cancel", Kind = FluxButtonKind.Ghost, Cancel = true });
            if (choice == 0)
            {
                SaveCurrentAppearance();
                if (!Dirty) return true;
                SetStatus("Save abandoned — the action was cancelled and the draft is unchanged.", true);
                return false;
            }
            return choice == 1;
        }

        private void DrawProfiles()
        {
            TextBlock((activeFile == null ? "Untitled" : Path.GetFileNameWithoutExtension(activeFile)) +
                (Dirty ? " • Unsaved changes" : ""), Dirty ? Theme.Gold : Theme.Ash);
            Add("New neutral profile", () => TryProfile(() => SetProfile(Profiles.Neutral(), null), true));
            Add("Save profile", SaveProfile).Kind = FluxButtonKind.Accent;
            Add("Load profile", () => LoadProfile(false));
            Add("Import profile", () => LoadProfile(true));
            Add("Import UNLEASHED profile", ImportUnleashed);
            Add("Export current appearance", () => CopyProfile(false));
            Add("Duplicate as profile", () => CopyProfile(true));
            Add("Rename active profile", RenameProfile, activeFile != null);
            Add("Delete active saved profile", DeleteProfile, activeFile != null).Kind = FluxButtonKind.Danger;
            Add("Revert to saved", () => SetProfile(saved, activeFile), Dirty);
            Add("Reset current geometry", () => { geometry = Profiles.Neutral(); Changed(); Navigate(page); });
            Toggle("Keep a private recovery draft", recordDraft, KeepDraft);
            Add("Recover last draft", RecoverDraft, File.Exists(DraftPath));
            TextBlock("Profiles contain appearance strengths. Camera and output controls stay separate.", Theme.Ash);
        }

        private void TryProfile(Action action, bool replacingDraft = false)
        {
            if (replacingDraft && !ConfirmDraft("Replace the unsaved appearance settings?",
                "Save & replace", "Replace without saving")) return;
            try { action(); }
            catch (Exception error)
            {
                if (!(error is IOException || error is UnauthorizedAccessException ||
                error is FormatException || error is ArgumentException)) throw;
                MessageBox.Show(this, error.Message, "Appearance profile", MessageBoxButtons.OK, MessageBoxIcon.Error);
            }
        }

        private string ProfilePath(bool save, bool managed, string title)
        {
            if (managed) Directory.CreateDirectory(ProfilesFolder);
            using (FileDialog dialog = save ? (FileDialog)new SaveFileDialog { AddExtension = true, DefaultExt = "json" } :
                new OpenFileDialog { CheckFileExists = true })
            {
                dialog.Filter = "PORTAL appearance profile|*.json";
                dialog.Title = title;
                dialog.RestoreDirectory = true;
                if (managed) dialog.InitialDirectory = ProfilesFolder;
                if (dialog.ShowDialog(this) != DialogResult.OK) return null;
                if (managed && !string.Equals(Path.GetDirectoryName(dialog.FileName), ProfilesFolder,
                    StringComparison.OrdinalIgnoreCase))
                    throw new FormatException("Choose a file directly inside the portable profiles folder. Use Import or Export for other folders.");
                return dialog.FileName;
            }
        }

        private void SetProfile(Dictionary<string, object> values, string file, bool imported = false)
        {
            ClearAppearanceHistory();
            geometry = new Dictionary<string, object>(values, StringComparer.Ordinal);
            saved = imported ? Profiles.Neutral() : new Dictionary<string, object>(values, StringComparer.Ordinal);
            // gpen_strength is shared with Performance — keep the live decimal in sync.
            object blend;
            if (values.TryGetValue("gpen_strength", out blend) && blend != null)
                gpen = (decimal)Convert.ToDouble(blend, System.Globalization.CultureInfo.InvariantCulture);
            activeFile = file;
            activeIdentity = null;
            activeIdentityFile = null;
            activeIdentityAvatar = null;
            Remember();
            Changed();
            Navigate(page);
        }

        // Semantic UNLEASHED importer: reads the DOT checkout's live
        // personalized-start, OCULATRIX and AESTHETRIX configs plus the
        // run_unleashed.bat launch tokens into the active unsaved profile.
        private void ImportUnleashed()
        {
            TryProfile(() => {
                string fallback = Path.GetFullPath(Path.Combine(source, "..", ".."));
                string dotRoot = fallback;
                using (var dialog = new FolderBrowserDialog {
                    Description = "Select the DOT root that holds the UNLEASHED configs",
                    ShowNewFolderButton = false,
                    SelectedPath = Directory.Exists(fallback) ? fallback : "" })
                    if (dialog.ShowDialog(this) != DialogResult.OK) return;
                    else dotRoot = dialog.SelectedPath;
                var imported = Profiles.ImportUnleashed(dotRoot);
                SetProfile(imported.Values, null, true);
                Details("UNLEASHED import summary", imported.Summary.Render());
            }, true);
        }

        private void SaveProfile()
        {
            TryProfile(() => {
                string target = activeFile ?? ProfilePath(true, true, "Save profile");
                if (target == null) return;
                Profiles.Save(target, geometry, true);
                SetProfile(geometry, target);
            });
        }

        private void LoadProfile(bool external)
        {
            TryProfile(() => {
                string target = ProfilePath(false, !external, external ? "Import profile" : "Load profile");
                if (target != null) SetProfile(Profiles.Load(target), external ? null : target, external);
            }, true);
        }

        private void CopyProfile(bool duplicate)
        {
            TryProfile(() => {
                string target = ProfilePath(true, duplicate, duplicate ? "Duplicate profile" : "Export appearance");
                if (target == null) return;
                Profiles.Save(target, geometry, !duplicate);
                if (duplicate) SetProfile(geometry, target);
            });
        }

        private void RenameProfile()
        {
            TryProfile(() => {
                string target = ProfilePath(true, true, "Rename profile to a new name");
                if (target == null || string.Equals(target, activeFile, StringComparison.OrdinalIgnoreCase)) return;
                File.Move(activeFile, target);
                activeFile = target;
                Remember();
                Navigate(page);
            });
        }

        private void DeleteProfile()
        {
            if (MessageBox.Show(this, "Delete " + Path.GetFileName(activeFile) + "?", "Delete profile",
                MessageBoxButtons.OKCancel, MessageBoxIcon.Warning) != DialogResult.OK) return;
            TryProfile(() => {
                File.Delete(activeFile);
                SetProfile(geometry, null, true);
            });
        }

        private readonly Timer recoveryTimer = new Timer { Interval = 700 };
        private bool recordDraft;
        private string DraftPath { get { return Path.Combine(root, "settings", "appearance-recovery.json"); } }

        private void KeepDraft(bool enable)
        {
            recordDraft = enable;
            if (enable) QueueRecovery();
            else recoveryTimer.Stop();
        }

        private void QueueRecovery()
        {
            recoveryTimer.Stop();
            if (!recordDraft) return;
            recoveryTimer.Tick -= WriteRecovery;
            recoveryTimer.Tick += WriteRecovery;
            recoveryTimer.Start();
        }

        private void WriteRecovery(object sender, EventArgs args)
        {
            recoveryTimer.Stop();
            if (!recordDraft) return;
            try
            {
                if (!Dirty)
                {
                    if (File.Exists(DraftPath)) File.Delete(DraftPath);
                    return;
                }
                Directory.CreateDirectory(Path.GetDirectoryName(DraftPath));
                Profiles.Save(DraftPath, geometry, true);
            }
            catch (Exception error)
            {
                if (!(error is IOException || error is UnauthorizedAccessException)) throw;
                recordDraft = false;
                SetStatus("Could not write an appearance recovery draft in this folder.", true);
            }
        }

        private void RecoverDraft()
        {
            TryProfile(() => SetProfile(Profiles.Load(DraftPath), null, true), true);
        }
    }
}
