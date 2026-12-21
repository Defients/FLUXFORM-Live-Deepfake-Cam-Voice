using System;
using System.Collections.Generic;
using System.Drawing;
using System.Globalization;
using System.IO;
using System.Linq;
using System.Text;
using System.Web.Script.Serialization;
using System.Windows.Forms;

namespace Fluxform
{
    internal sealed partial class Portal
    {
        private string selectedCosmetrixLook = "Bare";

        private static string[] CosmeticIds()
        {
            return Registry.Subsystem("cosmetrix");
        }

        private Dictionary<string, object> CosmeticValues()
        {
            var values = new Dictionary<string, object>(StringComparer.Ordinal);
            foreach (string id in CosmeticIds())
                values[id] = Profiles.Get(geometry, id);
            return values;
        }

        private void ApplyCosmeticValues(Dictionary<string, object> values, bool snapshot)
        {
            var before = Profiles.Clone(geometry);
            foreach (string id in CosmeticIds())
                Profiles.Set(geometry, id, values.ContainsKey(id) ? values[id] : Registry.Get(id).Neutral);
            if (snapshot) RecordAppearanceSnapshot(before, geometry);
            Changed();
            Navigate(page);
        }

        private void ApplyCosmetrixLook(string name)
        {
            if (string.IsNullOrEmpty(name) || name == "Custom") return;
            Dictionary<string, object> values = null;
            string customPath = CustomCosmetrixLookPath(name);
            if (customPath != null)
            {
                try { values = DecodeCosmeticLook(customPath); }
                catch (Exception error)
                {
                    FluxDialog.Show(this, "Saved look rejected", error.Message,
                        "The saved look file is malformed or was written by an incompatible version.", FluxIcon.Warning,
                        new FluxDialog.ActionSpec { Text = "OK", Kind = FluxButtonKind.Primary, Default = true });
                    return;
                }
            }
            else
            {
                values = Registry.PresetValues("cosmetrix", name);
            }
            if (values == null) return;
            selectedCosmetrixLook = name;
            ApplyCosmeticValues(values, true);
        }

        // ---------- saved look library (settings/looks/) ----------

        private string CosmeticLooksFolder { get { return Path.Combine(root, "settings", "looks"); } }

        private static readonly System.Text.RegularExpressions.Regex LookNamePattern =
            new System.Text.RegularExpressions.Regex(@"^[^<>:""/\\|?*\x00-\x1f]{1,80}$", System.Text.RegularExpressions.RegexOptions.Compiled);

        internal static string NormalizeLookName(string name)
        {
            string value = (name ?? "").Trim();
            if (!LookNamePattern.IsMatch(value) || value == "." || value == "..")
                throw new FormatException("Look names must be 1-80 characters and must not contain control characters or any of < > : \" / \\ | ? *.");
            if (string.Equals(value, "Custom", StringComparison.OrdinalIgnoreCase))
                throw new FormatException("'Custom' is reserved — it describes manual edits that match no saved look.");
            if (Registry.PresetNames("cosmetrix").Any(p => string.Equals(p, value, StringComparison.OrdinalIgnoreCase)))
                throw new FormatException("'" + value + "' is a built-in look name. Choose a distinct name so the library stays unambiguous.");
            return value;
        }

        internal static string LookFileName(string name)
        {
            var chars = name.Trim().Select(c => Path.GetInvalidFileNameChars().Contains(c) ? '-' : c).ToArray();
            return new string(chars) + ".fluxlook.json";
        }

        // Returns the full path when a valid saved look file exists for the
        // name (matched case-insensitively), otherwise null.
        private string CustomCosmetrixLookPath(string name)
        {
            string folder = CosmeticLooksFolder;
            if (!Directory.Exists(folder)) return null;
            string wanted = LookFileName(name);
            foreach (string file in Directory.GetFiles(folder, "*.fluxlook.json"))
                if (string.Equals(Path.GetFileName(file), wanted, StringComparison.OrdinalIgnoreCase))
                    return file;
            return null;
        }

        internal List<string> CustomCosmetrixLooks()
        {
            var names = new List<string>();
            string folder = CosmeticLooksFolder;
            if (!Directory.Exists(folder)) return names;
            foreach (string file in Directory.GetFiles(folder, "*.fluxlook.json"))
            {
                string name = Path.GetFileNameWithoutExtension(file);
                if (name.EndsWith(".fluxlook", StringComparison.OrdinalIgnoreCase))
                    name = name.Substring(0, name.Length - ".fluxlook".Length);
                if (name.Length != 0 && !names.Contains(name, StringComparer.OrdinalIgnoreCase)) names.Add(name);
            }
            names.Sort(StringComparer.OrdinalIgnoreCase);
            return names;
        }

        // Honest look detection: compares every cosmetic parameter against each
        // built-in preset and saved look (missing keys are neutral).  Returns
        // "Custom" when the live state matches nothing — manual edits never
        // masquerade as the last-applied preset.
        internal string DetectCosmetrixLook()
        {
            var current = CosmeticValues();
            Func<Dictionary<string, object>, bool> matches = values => {
                if (values == null) return false;
                foreach (string id in CosmeticIds())
                {
                    var p = Registry.Get(id);
                    object expected = p.Coerce(values.ContainsKey(id) ? values[id] : p.Neutral);
                    if (!object.Equals(p.Coerce(current[id]), expected)) return false;
                }
                return true;
            };
            foreach (string name in Registry.PresetNames("cosmetrix"))
                if (matches(Registry.PresetValues("cosmetrix", name))) return name;
            foreach (string name in CustomCosmetrixLooks())
            {
                string path = CustomCosmetrixLookPath(name);
                if (path == null) continue;
                try { if (matches(DecodeCosmeticLook(path))) return name; }
                catch { }
            }
            return "Custom";
        }

        private string PromptLookName(string title, string initial)
        {
            using (var form = new FluxInputDialog(title, "Look name",
                "Saved looks live in settings/looks inside the portable folder. They store cosmetic parameters and appear beside the built-in presets.",
                initial, "Save look", NormalizeLookName))
                return form.ShowDialog(this) == DialogResult.OK ? form.Result : null;
        }

        internal bool WriteCosmetrixLookFile(string name, string path)
        {
            var payload = new Dictionary<string, object>(StringComparer.Ordinal);
            payload["schema_version"] = 1;
            payload["kind"] = "fluxform-cosmetrix-look";
            payload["name"] = name;
            payload["exported_utc"] = DateTime.UtcNow.ToString("yyyy-MM-ddTHH:mm:ssZ", CultureInfo.InvariantCulture);
            payload["values"] = CosmeticValues();
            Directory.CreateDirectory(Path.GetDirectoryName(path));
            string temporary = path + ".tmp";
            File.WriteAllText(temporary, new JavaScriptSerializer().Serialize(payload), Encoding.UTF8);
            if (File.Exists(path)) File.Copy(path, path + ".bak", true);
            File.Copy(temporary, path, true);
            File.Delete(temporary);
            return true;
        }

        private void SaveCosmetrixLook()
        {
            string name = PromptLookName("Save cosmetic look", selectedCosmetrixLook == "Custom" ? "My look" : selectedCosmetrixLook + " variation");
            if (name == null) return;
            string path = Path.Combine(CosmeticLooksFolder, LookFileName(name));
            if (File.Exists(path))
            {
                int choice = FluxDialog.Show(this, "Replace saved look",
                    "A saved look named '" + name + "' already exists. Replace it with the current cosmetic settings?",
                    "The previous file is backed up next to it as .bak.",
                    FluxIcon.Warning,
                    new FluxDialog.ActionSpec { Text = "Replace", Kind = FluxButtonKind.Danger, Icon = FluxIcon.Save, Default = true },
                    new FluxDialog.ActionSpec { Text = "Cancel", Kind = FluxButtonKind.Ghost, Cancel = true });
                if (choice != 0) return;
            }
            try
            {
                WriteCosmetrixLookFile(name, path);
                selectedCosmetrixLook = name;
                SetStatus("Cosmetic look saved — " + name, false);
                Navigate(page);
            }
            catch (Exception error)
            {
                FluxDialog.Show(this, "Could not save look", error.Message,
                    "The current cosmetic settings were not changed.", FluxIcon.Warning,
                    new FluxDialog.ActionSpec { Text = "OK", Kind = FluxButtonKind.Primary, Default = true });
            }
        }

        private void DeleteCosmetrixLook(string name)
        {
            int choice = FluxDialog.Show(this, "Delete saved look",
                "Delete the saved look '" + name + "'?",
                "Only the settings/looks file is removed. The current live cosmetic settings are not changed, and built-in looks are never affected.",
                FluxIcon.Warning,
                new FluxDialog.ActionSpec { Text = "Delete look", Kind = FluxButtonKind.Danger, Icon = FluxIcon.Reset, Default = true },
                new FluxDialog.ActionSpec { Text = "Cancel", Kind = FluxButtonKind.Ghost, Cancel = true });
            if (choice != 0) return;
            string path = CustomCosmetrixLookPath(name);
            try
            {
                if (path != null) File.Delete(path);
                if (string.Equals(selectedCosmetrixLook, name, StringComparison.Ordinal)) selectedCosmetrixLook = "Custom";
                SetStatus("Saved look deleted — " + name, false);
                Navigate(page);
            }
            catch (Exception error)
            {
                FluxDialog.Show(this, "Could not delete look", error.Message,
                    "The saved look file could not be removed.", FluxIcon.Warning,
                    new FluxDialog.ActionSpec { Text = "OK", Kind = FluxButtonKind.Primary, Default = true });
            }
        }

        private void ResetCosmetrix()
        {
            int choice = FluxDialog.Show(this, "Reset cosmetics",
                "Return every Makeup control to neutral?",
                "Face swap, morphology, restoration, camera and output settings are not affected. The reset is one undoable edit.",
                FluxIcon.Reset,
                new FluxDialog.ActionSpec { Text = "Reset cosmetics", Kind = FluxButtonKind.Danger, Icon = FluxIcon.Reset, Default = true },
                new FluxDialog.ActionSpec { Text = "Cancel", Kind = FluxButtonKind.Ghost, Cancel = true });
            if (choice != 0) return;
            var values = CosmeticIds().ToDictionary(id => id, id => Registry.Get(id).Neutral, StringComparer.Ordinal);
            ApplyCosmeticValues(values, true);
        }

        private static Dictionary<string, object> DecodeCosmeticLook(string path)
        {
            var serializer = new JavaScriptSerializer();
            var doc = serializer.Deserialize<Dictionary<string, object>>(File.ReadAllText(path, Encoding.UTF8));
            if (doc == null) throw new FormatException("The cosmetic look is not a JSON object.");
            object version;
            if (!doc.TryGetValue("schema_version", out version) || Convert.ToInt32(version, CultureInfo.InvariantCulture) != 1)
                throw new FormatException("Unsupported cosmetic look schema version.");
            object kind;
            if (!doc.TryGetValue("kind", out kind) || (string)kind != "fluxform-cosmetrix-look")
                throw new FormatException("This file is not a FLUXFORM cosmetic look.");
            object raw;
            if (!doc.TryGetValue("values", out raw)) throw new FormatException("The cosmetic look has no values object.");
            var table = raw as Dictionary<string, object>;
            if (table == null) throw new FormatException("The cosmetic look values are malformed.");
            var valid = new HashSet<string>(CosmeticIds(), StringComparer.Ordinal);
            var values = new Dictionary<string, object>(StringComparer.Ordinal);
            foreach (var pair in table)
            {
                if (!valid.Contains(pair.Key))
                    throw new FormatException("Unsupported cosmetic parameter '" + pair.Key + "'.");
                values[pair.Key] = Registry.Get(pair.Key).Coerce(pair.Value);
            }
            return values;
        }

        private void ExportCosmeticLook()
        {
            using (var dialog = new FluxPathDialog(FluxPathDialog.Purpose.Save) {
                Title = "Export cosmetic look",
                Filter = "FLUXFORM cosmetic look (*.fluxlook.json)|*.fluxlook.json|JSON (*.json)|*.json",
                FileName = selectedCosmetrixLook.Replace(' ', '-') + ".fluxlook.json",
                InitialDirectory = Directory.Exists(ProfilesFolder) ? ProfilesFolder : root })
            {
                if (dialog.ShowDialog(this) != DialogResult.OK) return;
                var payload = new Dictionary<string, object>(StringComparer.Ordinal);
                payload["schema_version"] = 1;
                payload["kind"] = "fluxform-cosmetrix-look";
                payload["name"] = Path.GetFileNameWithoutExtension(dialog.FileName);
                payload["exported_utc"] = DateTime.UtcNow.ToString("yyyy-MM-ddTHH:mm:ssZ", CultureInfo.InvariantCulture);
                payload["values"] = CosmeticValues();
                string target = dialog.FileName;
                string temporary = target + ".tmp";
                File.WriteAllText(temporary, new JavaScriptSerializer().Serialize(payload), Encoding.UTF8);
                if (File.Exists(target)) File.Copy(target, target + ".bak", true);
                File.Copy(temporary, target, true);
                File.Delete(temporary);
                FluxDialog.Show(this, "Cosmetic look exported", Path.GetFileName(target),
                    "The file contains cosmetic parameters only and can be shared independently of appearance profiles.", FluxIcon.Check,
                    new FluxDialog.ActionSpec { Text = "OK", Kind = FluxButtonKind.Primary, Default = true });
            }
        }

        private void ImportCosmeticLook()
        {
            using (var dialog = new FluxPathDialog(FluxPathDialog.Purpose.Open) {
                Title = "Import cosmetic look",
                Filter = "FLUXFORM cosmetic look (*.fluxlook.json;*.json)|*.fluxlook.json;*.json",
                InitialDirectory = Directory.Exists(ProfilesFolder) ? ProfilesFolder : root })
            {
                if (dialog.ShowDialog(this) != DialogResult.OK) return;
                try
                {
                    var values = DecodeCosmeticLook(dialog.FileName);
                    ApplyCosmeticValues(values, true);
                    selectedCosmetrixLook = Path.GetFileNameWithoutExtension(dialog.FileName);
                }
                catch (Exception error)
                {
                    FluxDialog.Show(this, "Cosmetic look rejected", error.Message,
                        "Malformed or unsupported values were not applied.", FluxIcon.Warning,
                        new FluxDialog.ActionSpec { Text = "OK", Kind = FluxButtonKind.Primary, Default = true });
                }
            }
        }

        private Label makeupState;
        private Label makeupWarning;
        private void RefreshMakeupState()
        {
            if (makeupState == null || makeupState.IsDisposed) return;
            bool active = Profiles.GetBool(geometry, "cosmetrix_enabled");
            bool swap = Profiles.GetBool(geometry, "cosmetrix_identity_swap");
            string effective = EffectiveStage("cosmetrix");
            makeupState.Text = !active ? "Off" : engine == null ? "Ready" : effective == null ? "Starting…" :
                effective == "bypass" ? "Waiting for face" : effective == "camera-only" ? "On camera" : "On transformed face";
            makeupState.ForeColor = active && engine != null && effective != null && effective != "bypass" ? Ui.Cyan : Ui.Muted;
            makeupWarning.Visible = !swap;
        }

        private void DrawCosmetrixHeader()
        {
            makeupState = LookHeading("Makeup", FluxIcon.Makeup, masterId: "cosmetrix_enabled");
            hints.SetToolTip(makeupState, "Turning makeup off keeps your preset and colors.");
            var panel = new Panel { Width = RowWidth, Height = Ui.S(44), Tag = "reflow_row",
                Margin = Padding.Empty, BackColor = Prism.Panel };
            var lookLabel = new Label { Text = "Preset", Left = Ui.S(8), Width = Ui.S(56),
                Height = panel.Height, TextAlign = ContentAlignment.MiddleLeft, Font = Ui.SmallStrong, ForeColor = Ui.Muted };
            var looks = new FluxDropdown { AccessibleName = "Cosmetic look preset" };
            looks.Items.Add("Custom");
            var builtInLooks = Registry.PresetNames("cosmetrix");
            looks.OptionLabel = item => Array.IndexOf(builtInLooks, (string)item) >= 0
                ? FluxDropdown.OptionCaption((string)item) : (string)item;
            foreach (string name in builtInLooks) looks.Items.Add(name);
            foreach (string name in CustomCosmetrixLooks()) looks.Items.Add(name);
            string detected = DetectCosmetrixLook();
            looks.SelectedItem = looks.Items.Contains(detected) ? detected : "Custom";
            looks.SelectionChangeCommitted += (s, e) => ApplyCosmetrixLook((string)looks.SelectedItem);
            panel.Controls.AddRange(new Control[] { lookLabel, looks });
            Action arrange = () => {
                looks.SetBounds(lookLabel.Right + Ui.S(8), Ui.S(6), panel.Width - lookLabel.Right - Ui.S(12), Ui.S(32));
            };
            panel.Resize += (s, e) => arrange();
            arrange();
            right.Controls.Add(panel);
            var save = new FluxButton { Text = "Save look", Icon = FluxIcon.Save,
                Kind = FluxButtonKind.Secondary, AccessibleName = "Save cosmetic look" };
            save.Click += (s, e) => SaveCosmetrixLook();
            var reset = new FluxButton { Text = "Reset", Icon = FluxIcon.Reset,
                Kind = FluxButtonKind.Ghost, AccessibleName = "Reset cosmetics" };
            reset.Click += (s, e) => ResetCosmetrix();
            var export = new FluxButton { Text = "Export", Kind = FluxButtonKind.Ghost, AccessibleName = "Export cosmetic look" };
            export.Click += (s, e) => ExportCosmeticLook();
            var import = new FluxButton { Text = "Import", Kind = FluxButtonKind.Ghost, AccessibleName = "Import cosmetic look" };
            import.Click += (s, e) => ImportCosmeticLook();
            LookActions(save, reset, import, export);
            makeupWarning = new Label { Text = "Identity Swap is off. Camera-only makeup shows your real face.",
                Font = Ui.BodyStrong, ForeColor = Ui.Warning, UseMnemonic = false, AutoSize = true,
                MaximumSize = new Size(RowWidth - Ui.S(8), 0), Margin = new Padding(Ui.S(4)) };
            right.Controls.Add(makeupWarning);
            RefreshMakeupState();
            ObserveLookEdits(panel, RefreshMakeupState);
            hints.SetToolTip(looks, "Presets change makeup only. 'Custom' means no preset matches your edits.");
            hints.SetToolTip(save, "Save the current cosmetic settings as a named look in settings/looks.");
        }

        private void DrawMakeup()
        {
            var swapParam = Registry.Get("cosmetrix_identity_swap");
            var swap = BuildParamControl(swapParam, Live(swapParam));
            SpectrixAttachParameter(swap, swapParam.Id);
            right.Controls.Add(swap);
            var note = new Label { Text = "Turning this off shows your real face.", Font = Ui.Small,
                ForeColor = Ui.Muted, UseMnemonic = false, AutoSize = true, Margin = new Padding(Ui.S(8), 0, 0, Ui.S(4)),
                MaximumSize = new Size(RowWidth - Ui.S(8), 0) };
            right.Controls.Add(note);
            Action refresh = () => note.Visible = Profiles.GetBool(geometry, "cosmetrix_identity_swap");
            refresh();
            ObserveLookEdits(note, refresh);
            foreach (string group in Registry.GroupNames("Skin").Where(g => g.StartsWith("COSMETRIX ", StringComparison.Ordinal)))
                AddRefinementSection(MakeupSectionName("Complexion", group), Registry.ForGroup("Skin", group), null);
            foreach (string group in Registry.GroupNames("Lips").Where(g => g.StartsWith("COSMETRIX ", StringComparison.Ordinal)))
                AddRefinementSection(MakeupSectionName("Lips", group), Registry.ForGroup("Lips", group), null);
            foreach (string group in Registry.GroupNames("Eyes").Where(g => g.StartsWith("COSMETRIX ", StringComparison.Ordinal)))
                AddRefinementSection(MakeupSectionName("Eyes", group), Registry.ForGroup("Eyes", group), null);
        }

        // "COSMETRIX Blush" -> "Complexion · Blush", but "COSMETRIX Complexion"
        // -> "Complexion": the family prefix is dropped when it would duplicate.
        private static string MakeupSectionName(string family, string group)
        {
            string feature = group.Substring("COSMETRIX ".Length);
            return feature.Equals(family, StringComparison.OrdinalIgnoreCase) ? family : family + " · " + feature;
        }

    }
}
