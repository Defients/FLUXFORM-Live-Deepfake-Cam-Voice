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
                bool acousticChanged = activeIdentity.Acoustics != null &&
                    !activeIdentity.Acoustics.Same(VoiceCaptureAcoustics());
                return parametersChanged || voiceChanged || acousticChanged ||
                    !string.Equals(avatar ?? "", activeIdentityAvatar ?? "", StringComparison.OrdinalIgnoreCase);
            }
        }

        private void Title()
        {
            Text = "FLUXFORM" + (Dirty ? "  •  Unsaved appearance" : "");
        }

        // Three-way unsaved-draft resolution on the themed dialog shell.
        // Save persists through the normal profile path; when the save is
        // abandoned (no target chosen) the whole action is cancelled rather
        // than silently discarding.  Discard proceeds without saving.
        // Diagnostic: names the exact divergence behind an unsaved-draft prompt
        // so structural false-dirty bugs are identifiable in one close cycle.
        private string DirtyDiagnostics()
        {
            var lines = new List<string>();
            foreach (var p in Registry.Params)
            {
                object av, bv;
                saved.TryGetValue(p.Id, out av);
                geometry.TryGetValue(p.Id, out bv);
                object an = av ?? p.Neutral, bn = bv ?? p.Neutral;
                if (!object.Equals(an, bn))
                    lines.Add(p.Id + ": saved=" + (an == null ? "null" : an + "(" + an.GetType().Name + ")") +
                        " current=" + (bn == null ? "null" : bn + "(" + bn.GetType().Name + ")"));
            }
            if (activeIdentity != null)
            {
                lines.Add("identity: avatar '" + (avatar ?? "") + "' vs identity-avatar '" + (activeIdentityAvatar ?? "") + "'");
                lines.Add("voice-eq=" + (activeIdentity.Voice == null ? "null-voice" :
                    activeIdentity.Voice.ConfigurationEquals(VoiceCaptureState(true)).ToString()) +
                    " acoustic-eq=" + (activeIdentity.Acoustics == null ? "null-acoustic" :
                    activeIdentity.Acoustics.Same(VoiceCaptureAcoustics()).ToString()));
            }
            return string.Join("\n", lines);
        }

        private bool ConfirmDraft(string message, string saveText, string discardText)
        {
            if (!Dirty) return true;
            try { File.AppendAllText(Path.Combine(Path.GetTempPath(), "fluxform-dirty-diff.log"),
                DateTime.Now.ToString("HH:mm:ss") + "\n" + DirtyDiagnostics() + "\n\n"); } catch (Exception) { }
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

    }
}
