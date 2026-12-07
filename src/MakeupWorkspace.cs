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
            using (var form = new Form {
                Text = title, Width = 470, Height = 216,
                StartPosition = FormStartPosition.CenterParent, BackColor = Ui.Obsidian,
                ForeColor = Ui.Spectral, Font = Ui.Body, FormBorderStyle = FormBorderStyle.FixedDialog,
                MaximizeBox = false, MinimizeBox = false, KeyPreview = true })
            {
                BrandAssets.Apply(form);
                var heading = new Label { Text = "LOOK NAME", Left = 18, Top = 15, Width = 410, Height = 18,
                    Font = Ui.SmallStrong, ForeColor = Ui.Gold, UseMnemonic = false };
                var input = new TextBox { Text = initial ?? "", Left = 18, Top = 39, Width = 410, Height = 28,
                    BackColor = Ui.Carbon, ForeColor = Ui.Spectral, BorderStyle = BorderStyle.FixedSingle,
                    Font = Ui.Body, AccessibleName = "Look name" };
                var note = new Label { Text = "Saved looks live in settings/looks inside the portable folder, travel with cosmetic parameters only, and appear beside the built-in presets.",
                    Left = 18, Top = 73, Width = 410, Height = 48, Font = Ui.Small, ForeColor = Ui.Muted,
                    UseMnemonic = false };
                var save = new FluxButton { Text = "Save look", Icon = FluxIcon.Save, Kind = FluxButtonKind.Primary,
                    Left = 174, Top = 128, Width = 138, Height = 32 };
                var cancel = new FluxButton { Text = "Cancel", Kind = FluxButtonKind.Ghost,
                    Left = 320, Top = 128, Width = 108, Height = 32 };
                string result = null;
                save.Click += (s, e) => {
                    try
                    {
                        result = NormalizeLookName(input.Text);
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
                form.Controls.Add(save);
                form.Controls.Add(cancel);
                form.AcceptButton = save;
                form.CancelButton = cancel;
                form.Shown += (s, e) => { input.Focus(); input.SelectAll(); };
                return form.ShowDialog(this) == DialogResult.OK ? result : null;
            }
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
                "Return every COSMETRIX control to neutral?",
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
            using (var dialog = new SaveFileDialog {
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
            using (var dialog = new OpenFileDialog {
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

        private Panel MakeCosmetrixHeader()
        {
            var panel = new Panel { Width = Math.Max(250, RowWidth - 4), Height = Ui.S(196),
                Margin = new Padding(0, 0, 0, 8), BackColor = Ui.Obsidian };
            var title = new Label { Text = "COSMETRIX LIVE LOOK", Left = 1, Top = 3,
                Width = panel.Width - 2, Height = 20, Font = Ui.SmallStrong, ForeColor = Ui.Gold,
                UseMnemonic = false, BackColor = Ui.Obsidian };
            var master = new FluxToggle { Left = panel.Width - 43, Top = 30,
                Checked = Profiles.GetBool(geometry, "cosmetrix_enabled"), AccessibleName = "Makeup master enable" };
            var masterLabel = new Label { Text = "Makeup", Left = 2, Top = 31, Width = 140,
                Height = 22, Font = Ui.Body, ForeColor = Ui.Spectral, UseMnemonic = false, BackColor = Ui.Obsidian };
            master.CheckedChanged += (s, e) => ParamChanged("cosmetrix_enabled", master.Checked);
            var lookLabel = new Label { Text = "Look preset", Left = 2, Top = 63, Width = 82,
                Height = 23, Font = Ui.Small, ForeColor = Ui.Muted, BackColor = Ui.Obsidian };
            var looks = new FluxDropdown { Left = 86, Top = 60, Width = Math.Max(130, panel.Width - 90),
                AccessibleName = "Cosmetic look preset" };
            looks.Items.Add("Custom");
            foreach (string name in Registry.PresetNames("cosmetrix")) looks.Items.Add(name);
            foreach (string name in CustomCosmetrixLooks()) looks.Items.Add(name);
            string detected = DetectCosmetrixLook();
            looks.SelectedItem = looks.Items.Contains(detected) ? detected : "Custom";
            looks.SelectionChangeCommitted += (s, e) => ApplyCosmetrixLook((string)looks.SelectedItem);
            // All geometry scales: at high DPI the row reflows instead of
            // truncating, and the explanation wraps to measured height.
            int actionW = Ui.S(104), saveW = Ui.S(104), resetW = Ui.S(140), rowH = Ui.S(30), gap = Ui.S(6);
            int row1Top = Ui.S(94), row2Top = row1Top + rowH + gap;
            var save = new FluxButton { Text = "Save look", Icon = FluxIcon.Save,
                Kind = FluxButtonKind.Secondary, Left = 1, Top = row1Top, Width = saveW, Height = rowH,
                Font = Ui.ButtonSmall, BackColor = Ui.Obsidian, AccessibleName = "Save cosmetic look" };
            save.Click += (s, e) => SaveCosmetrixLook();
            var reset = new FluxButton { Text = "Reset cosmetics", Icon = FluxIcon.Reset,
                Kind = FluxButtonKind.Ghost, Left = 1 + saveW + gap, Top = row1Top, Width = resetW, Height = rowH,
                Font = Ui.ButtonSmall, BackColor = Ui.Obsidian, AccessibleName = "Reset cosmetics" };
            reset.Click += (s, e) => ResetCosmetrix();
            var export = new FluxButton { Text = "Export", Icon = FluxIcon.Save,
                Kind = FluxButtonKind.Ghost, Left = Ui.S(149), Top = row2Top, Width = actionW, Height = rowH,
                Font = Ui.ButtonSmall, BackColor = Ui.Obsidian, AccessibleName = "Export cosmetic look" };
            export.Click += (s, e) => ExportCosmeticLook();
            var import = new FluxButton { Text = "Import", Icon = FluxIcon.Save,
                Kind = FluxButtonKind.Ghost, Left = Ui.S(236), Top = row2Top, Width = actionW, Height = rowH,
                Font = Ui.ButtonSmall, BackColor = Ui.Obsidian, AccessibleName = "Import cosmetic look" };
            import.Click += (s, e) => ImportCosmeticLook();
            var note = new Label { Text = "Changes hot-reload into the live engine. Disable Identity Swap for explicit camera-only makeup.",
                Left = 2, Top = row2Top + rowH + gap, Width = panel.Width - 4, Font = Ui.Small, AutoSize = true,
                MaximumSize = new Size(Math.Max(Ui.S(120), panel.Width - 4), 0),
                ForeColor = Ui.Muted, UseMnemonic = false, BackColor = Ui.Obsidian };
            panel.Controls.Add(title); panel.Controls.Add(masterLabel); panel.Controls.Add(master);
            panel.Controls.Add(lookLabel); panel.Controls.Add(looks);
            panel.Controls.Add(save); panel.Controls.Add(reset);
            panel.Controls.Add(export); panel.Controls.Add(import); panel.Controls.Add(note);
            Action layoutActions = () => {
                master.Left = panel.Width - Ui.S(43);
                looks.Width = Math.Max(Ui.S(130), panel.Width - Ui.S(90));
                // Right-anchor Export/Import; fixed-width Save/Reset stay
                // left-aligned so nothing overlaps at any inspector width.
                import.Left = panel.Width - actionW - Ui.S(4);
                export.Left = import.Left - actionW - gap;
                note.MaximumSize = new Size(Math.Max(Ui.S(120), panel.Width - 4), 0);
                note.Width = panel.Width - 4;
                panel.Height = note.Bottom + Ui.S(8);
            };
            panel.Resize += (s, e) => layoutActions();
            // Resize fires only on width changes; the panel's initial width is
            // assigned before the handler exists, so run the anchor pass once.
            layoutActions();
            hints.SetToolTip(master, "Master COSMETRIX bypass. Off restores the underlying pipeline exactly.");
            hints.SetToolTip(looks, "Apply a coherent cosmetic look without touching unrelated camera, morphology or restoration settings. 'Custom' means manual edits match no built-in or saved look.");
            hints.SetToolTip(save, "Save the current cosmetic settings as a named look in settings/looks.");
            return panel;
        }

        private void DrawMakeup(bool withHeader = true)
        {
            if (withHeader) right.Controls.Add(MakeCosmetrixHeader());
            AddRefinementSection("Pipeline", Registry.ForGroup("Appearance", "Makeup"),
                "Master enable and explicit camera-only makeup mode. Identity Swap remains enabled by default.");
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

        private int ActiveCosmeticEffectCount()
        {
            int count = 0;
            foreach (string id in CosmeticIds())
            {
                if (!id.EndsWith("_enabled", StringComparison.Ordinal) || id == "cosmetrix_enabled" ||
                    id == "cosmetrix_identity_swap") continue;
                if (Profiles.GetBool(geometry, id)) count++;
            }
            if (Profiles.GetInt(geometry, "complexion_redness_reduction") != 0) count++;
            return count;
        }

        private void DrawMakeupSurface()
        {
            SurfaceHeading("Makeup design surface", "COSMETRIX is a final-geometry cosmetic compositor. It reuses the live facial mesh, renders locally, and never sends facial imagery off the machine.");
            bool active = Profiles.GetBool(geometry, "cosmetrix_enabled");
            bool swap = Profiles.GetBool(geometry, "cosmetrix_identity_swap");
            string detectedLook = DetectCosmetrixLook();
            SurfaceCard("PIPELINE MODE", !active ? "Bypassed — underlying output is unchanged." :
                swap ? "Identity replacement + cosmetics" : "Explicit camera-only makeup", active ? Ui.Cyan : Ui.Muted);
            SurfaceCard("ACTIVE EFFECTS", ActiveCosmeticEffectCount() + " cosmetic effect groups enabled\nLook: " + detectedLook,
                ActiveCosmeticEffectCount() == 0 ? Ui.Muted : Ui.Gold);
            SurfaceCard("TRACKING BEHAVIOR", "Low-confidence geometry fades cosmetics immediately and recovers over a short envelope. Mouth interiors, teeth and eye apertures are protected.", Ui.Rupture);
            SurfaceCard("COMPARISON", "Use the master Makeup toggle in the inspector for a live before/after comparison. FLUXFORM intentionally keeps one authoritative preview rather than adding a competing video surface.", Ui.Cyan);

            var heading = new Label { Text = "LOOK PRESETS", Font = Ui.SmallStrong, ForeColor = Ui.Muted,
                Width = SurfaceWidth(), Height = 22, Margin = new Padding(0, 2, 0, 5), UseMnemonic = false };
            workspaceContent.Controls.Add(heading);
            foreach (string name in Registry.PresetNames("cosmetrix"))
                workspaceContent.Controls.Add(MakeLookRow(name, false, detectedLook));
            var saved = CustomCosmetrixLooks();
            if (saved.Count != 0)
            {
                var savedHeading = new Label { Text = "SAVED LOOKS  ·  settings/looks", Font = Ui.SmallStrong, ForeColor = Ui.Muted,
                    Width = SurfaceWidth(), Height = 22, Margin = new Padding(0, 6, 0, 5), UseMnemonic = false };
                workspaceContent.Controls.Add(savedHeading);
                foreach (string name in saved)
                    workspaceContent.Controls.Add(MakeLookRow(name, true, detectedLook));
            }
        }

        private SelectablePanel MakeLookRow(string name, bool custom, string detectedLook)
        {
            string local = name;
            bool selected = string.Equals(local, detectedLook, StringComparison.Ordinal);
            var row = new SelectablePanel { Width = SurfaceWidth(), Height = 50,
                Margin = new Padding(0, 0, 0, 6), BackColor = selected ? Ui.CarbonRaised : Ui.Carbon,
                Cursor = Cursors.Hand, AccessibleName = local + (custom ? " saved cosmetic look" : " cosmetic look") };
            int titleWidth = row.Width - 96 - (custom ? Ui.S(88) : 0);
            var title = new Label { Text = local, Left = 13, Top = 8, Width = titleWidth,
                Height = 20, Font = Ui.BodyStrong, ForeColor = selected ? Ui.Gold : Ui.Spectral,
                UseMnemonic = false, BackColor = row.BackColor, AutoEllipsis = true };
            row.Controls.Add(title);
            Label delete = null;
            if (custom)
            {
                var badge = new Label { Text = "SAVED", Left = 13, Top = 29, Width = 60,
                    Height = 15, Font = Ui.MonoSmall, ForeColor = Ui.Cyan, UseMnemonic = false, BackColor = row.BackColor };
                row.Controls.Add(badge);
                delete = new Label { Text = "DELETE", Left = row.Width - 128, Top = 9, Width = 52,
                    Height = 17, Font = Ui.MonoSmall, ForeColor = Ui.Rupture, TextAlign = ContentAlignment.MiddleRight,
                    UseMnemonic = false, BackColor = row.BackColor, Cursor = Cursors.Hand, AccessibleName = "Delete " + local };
                delete.Click += (s, e) => DeleteCosmetrixLook(local);
                row.Controls.Add(delete);
            }
            var action = new Label { Text = "APPLY", Left = row.Width - 70, Top = 9, Width = 52,
                Height = 17, Font = Ui.MonoSmall, ForeColor = Ui.Cyan, TextAlign = ContentAlignment.MiddleRight,
                UseMnemonic = false, BackColor = row.BackColor };
            row.Controls.Add(action);
            row.Paint += (s, e) => {
                using (var pen = new Pen(selected ? Ui.Gold : Ui.Structure, selected ? 1.5f : 1f))
                    e.Graphics.DrawRectangle(pen, 0, 0, row.Width - 1, row.Height - 1);
            };
            row.Click += (s, e) => ApplyCosmetrixLook(local);
            title.Click += (s, e) => ApplyCosmetrixLook(local);
            action.Click += (s, e) => ApplyCosmetrixLook(local);
            row.Resize += (s, e) => {
                action.Left = row.Width - 70;
                title.Width = row.Width - 96 - (custom ? Ui.S(88) : 0);
                if (delete != null) delete.Left = row.Width - 128;
            };
            return row;
        }
    }
}
