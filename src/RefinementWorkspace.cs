using System;
using System.Collections.Generic;
using System.Drawing;
using System.Globalization;
using System.IO;
using System.Linq;
using System.Windows.Forms;

namespace Fluxform
{
    internal sealed partial class Portal
    {
        private string refinementSearch = "";
        private string refinementFilter = "all";
        private readonly HashSet<string> favoriteParams = new HashSet<string>(StringComparer.Ordinal);
        private readonly HashSet<string> collapsedRefinementSections = new HashSet<string>(StringComparer.Ordinal);

        private FluxButton BuildSmallFavoriteButton(ParamDef p)
        {
            var star = new FluxButton { Icon = FluxIcon.Star, IconOnly = true, IconSize = 14,
                Kind = FluxButtonKind.Ghost, Width = Ui.S(20), Height = Ui.S(20),
                ForeColor = favoriteParams.Contains(p.Id) ? Ui.Gold : Ui.Decor,
                HoverForeColor = Ui.GoldDim,
                BackColor = Ui.Obsidian, AccessibleName = "Toggle favorite for " + p.Label };
            hints.SetToolTip(star, "Favorite");
            star.Click += (s, e) => {
                bool starred;
                if (favoriteParams.Contains(p.Id)) { favoriteParams.Remove(p.Id); starred = false; }
                else { favoriteParams.Add(p.Id); starred = true; }
                star.ForeColor = starred ? Ui.Gold : Ui.Decor;
                star.Invalidate();
                Remember();
            };
            return star;
        }

        private FluxButton BuildSmallResetButton(ParamDef p)
        {
            var reset = new FluxButton { Icon = FluxIcon.Reset, IconOnly = true, IconSize = 15,
                Kind = FluxButtonKind.Ghost, Width = Ui.S(20), Height = Ui.S(20),
                BackColor = Ui.Obsidian, AccessibleName = "Reset " + p.Label };
            hints.SetToolTip(reset, "Reset " + p.Label + " to neutral.");
            reset.Click += (s, e) => ParamChanged(p.Id, p.Neutral);
            return reset;
        }

        private Control BuildBoolParam(ParamDef p, bool enabled, bool inHeading = false)
        {
            var panel = new Panel { Width = RowWidth, Height = Ui.S(36), BackColor = Prism.Panel,
                Margin = new Padding(0, 0, 0, Ui.S(2)), Tag = "reflow_row" };
            var label = new Label { Text = FunctionalLabel(p), Visible = !inHeading, Font = Ui.Body, ForeColor = Ui.Spectral,
                TextAlign = ContentAlignment.MiddleLeft, UseMnemonic = false, AutoEllipsis = true };
            var toggle = new FluxToggle { Checked = Profiles.GetBool(geometry, p.Id),
                Enabled = enabled, AccessibleName = FunctionalLabel(p) };
            hints.SetToolTip(label, p.Label + " · " + Ui.ParameterCopy(p.Description));
            var reset = BuildSmallResetButton(p);
            var star = BuildSmallFavoriteButton(p);
            reset.Enabled = enabled;
            star.Enabled = enabled;
            Action syncModified = () => {
                bool modified = IsParameterModified(p);
                label.ForeColor = modified ? Ui.Gold : Ui.Spectral;
                reset.Visible = modified;
            };
            toggle.CheckedChanged += (s, e) => {
                if (Profiles.GetBool(geometry, p.Id) != toggle.Checked) ParamChanged(p.Id, toggle.Checked);
                syncModified();
            };
            reset.Click += (s, e) => {
                if (!toggle.IsDisposed) toggle.Checked = Profiles.GetBool(geometry, p.Id);
                syncModified();
            };
            hints.SetToolTip(toggle, Ui.ParameterCopy(p.Description));
            panel.Controls.Add(label);
            panel.Controls.Add(toggle);
            panel.Controls.Add(reset);
            panel.Controls.Add(star);
            Action arrange = () => {
                int mid = panel.Height / 2;
                star.SetBounds(panel.Width - Ui.S(30), mid - Ui.S(11), Ui.S(22), Ui.S(22));
                toggle.Location = new Point(star.Left - Ui.S(14) - toggle.Width, mid - toggle.Height / 2);
                reset.SetBounds(toggle.Left - Ui.S(34), mid - Ui.S(11), Ui.S(22), Ui.S(22));
                label.SetBounds(Ui.S(8), 0, Math.Max(Ui.S(40), reset.Left - Ui.S(10)), panel.Height);
            };
            panel.Resize += (s, e) => arrange();
            arrange();
            syncModified();
            return panel;
        }

        private Control BuildEnumParam(ParamDef p, bool enabled)
        {
            var panel = new Panel { Width = RowWidth, Height = Ui.S(44),
                BackColor = Ui.Obsidian, Margin = new Padding(0, 0, 0, Ui.S(3)) };
            var label = new Label { Text = p.Label, Font = Ui.Body, ForeColor = Ui.Spectral,
                TextAlign = ContentAlignment.MiddleLeft, AutoEllipsis = true, UseMnemonic = false };
            var box = new FluxDropdown { Left = Ui.S(2), Top = Ui.S(27), Width = Math.Max(Ui.S(150), panel.Width - Ui.S(82)),
                Enabled = enabled, AccessibleName = p.Label };
            var reset = BuildSmallResetButton(p);
            var star = BuildSmallFavoriteButton(p);
            reset.Enabled = enabled;
            star.Enabled = enabled;
            box.OptionLabel = FluxDropdown.OptionCaption;
            box.Items.AddRange(p.Options.Select(o => (object)o).ToArray());
            box.SelectedItem = Profiles.GetString(geometry, p.Id);
            Action syncModified = () => {
                bool modified = IsParameterModified(p);
                label.ForeColor = modified ? Ui.Gold : Ui.Spectral;
                reset.Visible = modified;
            };
            box.SelectionChangeCommitted += (s, e) => { ParamChanged(p.Id, (string)box.SelectedItem); syncModified(); };
            reset.Click += (s, e) => {
                box.SelectedItem = Convert.ToString(p.Neutral, CultureInfo.InvariantCulture);
                syncModified();
            };
            hints.SetToolTip(box, Ui.ParameterCopy(p.Description));
            panel.Controls.Add(label);
            panel.Controls.Add(box);
            panel.Controls.Add(reset);
            panel.Controls.Add(star);
            LayoutChoiceRow(panel, label, reset, star, (x, y, w) =>
                box.SetBounds(x, y, w, Ui.S(30)));
            syncModified();
            return panel;
        }

        private Control BuildColorParam(ParamDef p, bool enabled)
        {
            var panel = new Panel { Width = RowWidth, Height = Ui.S(44),
                BackColor = Ui.Obsidian, Margin = new Padding(0, 0, 0, Ui.S(3)) };
            string hex = Profiles.GetString(geometry, p.Id);
            var label = new Label { Text = p.Label, Font = Ui.Body, ForeColor = Ui.Spectral,
                TextAlign = ContentAlignment.MiddleLeft, AutoEllipsis = true, UseMnemonic = false };
            var swatch = new FluxPanel { Left = Ui.S(2), Top = Ui.S(28), Width = Ui.S(30), Height = Ui.S(23),
                BackColor = ColorTranslator.FromHtml(hex) };
            var text = new FluxTextBox { Left = Ui.S(40), Top = Ui.S(28), Width = Ui.S(86), Text = hex,
                BackColor = Ui.Carbon, ForeColor = Ui.Spectral, BorderStyle = BorderStyle.None,
                Font = Ui.MonoSmall, Enabled = enabled, AccessibleName = p.Label + " hex" };
            var pick = new FluxButton { Text = "Pick", Left = Ui.S(134), Top = Ui.S(26), Width = Ui.S(58), Height = Ui.S(25), Enabled = enabled };
            var reset = BuildSmallResetButton(p);
            var star = BuildSmallFavoriteButton(p);
            reset.Enabled = enabled;
            star.Enabled = enabled;
            pick.Click += (s, e) => {
                using (var dialog = new FluxColorDialog(swatch.BackColor))
                    if (dialog.ShowDialog(this) == DialogResult.OK)
                        text.Text = string.Format("#{0:x2}{1:x2}{2:x2}", dialog.SelectedColor.R, dialog.SelectedColor.G, dialog.SelectedColor.B);
            };
            Action syncModified = () => {
                bool modified = IsParameterModified(p);
                label.ForeColor = modified ? Ui.Gold : Ui.Spectral;
                reset.Visible = modified;
            };
            text.TextChanged += (s, e) => {
                string value = text.Text.Trim();
                if (!System.Text.RegularExpressions.Regex.IsMatch(value, "^#[0-9a-fA-F]{6}$")) return;
                swatch.BackColor = ColorTranslator.FromHtml(value);
                if (Profiles.GetString(geometry, p.Id) != value.ToLowerInvariant()) ParamChanged(p.Id, value);
                syncModified();
            };
            reset.Click += (s, e) => {
                text.Text = Convert.ToString(p.Neutral, CultureInfo.InvariantCulture);
                syncModified();
            };
            hints.SetToolTip(text, Ui.ParameterCopy(p.Description) + " Enter #RRGGBB.");
            panel.Controls.Add(label);
            panel.Controls.Add(swatch);
            var well = new FluxInputWell(text) { Width = Ui.S(88) };
            panel.Controls.Add(well);
            pick.Kind = FluxButtonKind.Secondary;
            pick.AccessibleName = "Choose " + p.Label;
            swatch.Cursor = enabled ? Cursors.Hand : Cursors.Default;
            swatch.Click += (s, e) => { if (enabled) pick.PerformClick(); };
            hints.SetToolTip(swatch, "Choose " + p.Label);
            swatch.Paint += (s, e) => {
                var g = e.Graphics;
                g.Clear(Prism.Panel);
                g.SmoothingMode = System.Drawing.Drawing2D.SmoothingMode.AntiAlias;
                using (var brush = new SolidBrush(swatch.BackColor))
                using (var pen = new Pen(Ui.Blend(swatch.BackColor, Ui.Spectral, .38)))
                {
                    g.FillEllipse(brush, 1, 1, swatch.Width - 3, swatch.Height - 3);
                    g.DrawEllipse(pen, 1, 1, swatch.Width - 3, swatch.Height - 3);
                }
            };
            panel.Controls.Add(pick);
            panel.Controls.Add(reset);
            panel.Controls.Add(star);
            LayoutChoiceRow(panel, label, reset, star, (x, y, w) => {
                swatch.SetBounds(x, y + Ui.S(2), Ui.S(26), Ui.S(26));
                well.SetBounds(swatch.Right + Ui.S(6), y, Ui.S(88), Ui.S(30));
                pick.SetBounds(well.Right + Ui.S(6), y, Math.Min(Ui.S(76), w - Ui.S(126)), Ui.S(30));
            });
            syncModified();
            return panel;
        }

        private static void LayoutChoiceRow(Panel panel, Label label, FluxButton reset, FluxButton star,
            Action<int, int, int> place)
        {
            Action arrange = () => {
                bool inline = panel.Width >= Ui.S(450);
                panel.Height = Ui.S(inline ? 44 : 66);
                int y = Ui.S(inline ? 7 : 30);
                star.SetBounds(panel.Width - Ui.S(30), y + Ui.S(4), Ui.S(22), Ui.S(22));
                reset.SetBounds(star.Left - Ui.S(26), star.Top, star.Width, star.Height);
                int x = Ui.S(inline ? 174 : 8);
                label.SetBounds(Ui.S(8), Ui.S(2), inline ? Ui.S(162) : panel.Width - Ui.S(16), Ui.S(inline ? 40 : 26));
                place(x, y, Math.Max(Ui.S(166), reset.Left - x - Ui.S(6)));
            };
            panel.Resize += (s, e) => arrange();
            arrange();
        }

        // User-facing names for execution switches.  Persisted ids and registry
        // labels stay unchanged so search, presets and the engine keep working.
        private static string FunctionalLabel(ParamDef p)
        {
            switch (p.Id)
            {
                case "neotrix_enabled": return "Face shape";
                case "refinement_enabled": return "Anatomical refinement";
                case "midline_enabled": return "Center line";
                case "oculatrix_enabled": return "Eye adjustments";
                case "liptrix_enabled": return "Lip shape";
                case "philtrix_enabled": return "Philtrum";
                case "crease_enabled": return "Smile lines";
                case "gpen_enabled": return "Face restoration";
                case "hybratrix_lighting_enabled": return "Lighting";
                case "hybratrix_brightness": return "Brightness";
                case "hybratrix_warmth": return "Warmth";
                case "hybratrix_contrast": return "Contrast";
                case "gpen_strength": return "Restoration blend";
                case "fluxshadow_strength": return "Shadow strength";
                case "eyebrow_geometry": return "Brow shape";
                case "eye_fx_strength": return "Eye strength";
                case "neotrix_strength": return "Shape strength";
                default: return Ui.ParameterCopy(p.Label);
            }
        }

        private Control BuildParamControl(ParamDef p, bool enabled)
        {
            Control inner;
            if (p.Type == "int" || p.Type == "decimal")
            {
                double neutral = Convert.ToDouble(p.Neutral, CultureInfo.InvariantCulture);
                double value = p.Type == "int" ? Profiles.GetInt(geometry, p.Id) : Profiles.GetDouble(geometry, p.Id);
                var precision = new PrecisionControl(p.Id, FunctionalLabel(p), p.Min, p.Max, value, neutral,
                    p.Type == "int" ? 0 : Math.Max(1, p.Precision), Ui.ParameterCopy(p.Description), p.EntryMin, p.EntryMax) {
                    Width = Math.Max(Ui.S(250), RowWidth - Ui.S(24))
                };
                precision.UseLookLayout();
                precision.ValueCommitted += (key, number) =>
                    ParamChanged(key, p.Type == "int" ? (object)(int)Math.Round(number) : (object)number);
                precision.SetControlEnabled(enabled);
                inner = precision;
            }
            else if (p.Type == "bool") inner = BuildBoolParam(p, enabled);
            else if (p.Type == "enum") inner = BuildEnumParam(p, enabled);
            else inner = BuildColorParam(p, enabled);

            if (inner is PrecisionControl)
            {
                var precisionControl = (PrecisionControl)inner;
                precisionControl.Favorite = favoriteParams.Contains(p.Id);
                precisionControl.FavoriteToggled += (key, starred) => {
                    if (starred) favoriteParams.Add(key); else favoriteParams.Remove(key);
                    Remember();
                    precisionControl.Favorite = starred;
                };
                inner.Width = Math.Max(Ui.S(250), RowWidth - Ui.S(4));
                inner.Margin = new Padding(0, 0, 0, Ui.S(2));
            }
            return inner;
        }

        private bool ParameterMatches(ParamDef p, string needle)
        {
            if (string.IsNullOrWhiteSpace(needle)) return true;
            return FunctionalLabel(p).IndexOf(needle, StringComparison.OrdinalIgnoreCase) >= 0 ||
                p.Label.IndexOf(needle, StringComparison.OrdinalIgnoreCase) >= 0 ||
                p.Id.IndexOf(needle, StringComparison.OrdinalIgnoreCase) >= 0 ||
                p.Group.IndexOf(needle, StringComparison.OrdinalIgnoreCase) >= 0 ||
                p.Subsystem.IndexOf(needle, StringComparison.OrdinalIgnoreCase) >= 0;
        }

        private bool IsParameterModified(ParamDef p)
        {
            return !object.Equals(Profiles.Get(geometry, p.Id), p.Neutral);
        }

        private int ModifiedIn(IEnumerable<ParamDef> rows)
        {
            int count = 0;
            foreach (var p in rows)
                if (IsParameterModified(p)) count++;
            return count;
        }

        private bool ParameterVisible(ParamDef p)
        {
            if (!ParameterMatches(p, refinementSearch)) return false;
            if (refinementFilter == "favorites" && !favoriteParams.Contains(p.Id)) return false;
            if (refinementFilter == "modified" && !IsParameterModified(p)) return false;
            return true;
        }

        private static int RefinementFilterIndex(string filter)
        {
            return filter == "favorites" ? 1 : filter == "modified" ? 2 : 0;
        }

        private static string RefinementFilterName(int index)
        {
            return index == 1 ? "favorites" : index == 2 ? "modified" : "all";
        }

        private bool AddRefinementSection(string title, IEnumerable<ParamDef> rows, string description)
        {
            var allRows = rows.ToArray();
            // Search and filters belong to the expanded refinement browser.
            var list = editor == EditRefinement && (refinementAllOpen || refinementSearch.Length != 0 || refinementFocus != null)
                ? allRows.Where(ParameterVisible).ToArray() : allRows;
            if (list.Length == 0) return false;
            var section = new FluxSection(title) { Width = Math.Max(Ui.S(250), RowWidth - Ui.S(4)),
                Margin = new Padding(0, 0, 0, Ui.S(7)) };
            // Keep the original title as the stored disclosure and SPECTRIX key.
            section.AccessibleName = Ui.ParameterCopy(title);
            section.DisplayTitle = title == "Geometry Eyes" ? "Eye shape" :
                title == "OCULATRIX Master" ? "Eye effects" :
                title == "OCULATRIX Morph" ? "Eyes · Contour" :
                title == "PHILTRIX" ? "Philtrum" : title == "LIPTRIX" ? "Lip shape" :
                title == "DERMATRIX Blemish Removal" ? "Blemish removal" :
                Ui.ParameterCopy(title).Replace("OCULATRIX ", "Eyes · ");
            int modified = ModifiedIn(allRows);
            section.ItemCount = allRows.Length;
            section.ModifiedCount = modified;
            section.Expanded = !collapsedRefinementSections.Contains(title);
            section.ExpansionChanged += (s, e) => {
                if (section.Expanded) collapsedRefinementSections.Remove(title);
                else collapsedRefinementSections.Add(title);
                Remember();
            };
            SpectrixWireCategory(section, title, allRows);
            foreach (var p in list)
            {
                var control = BuildParamControl(p, Live(p));
                control.Width = section.Width - 4;
                SpectrixAttachParameter(control, p.Id);
                section.Body.Controls.Add(control);
                string why;
                if (refinementFilter == "favorites" && favoriteParams.Contains(p.Id) && SymmetrixPinCatalog.EligibleParameter(p, out why))
                {
                    string id = SymmetrixPinCatalog.RegistryPin(p.Id);
                    var pin = new FluxButton { Width = Ui.S(128), Height = Ui.S(30), Kind = FluxButtonKind.Outline,
                        Margin = new Padding(Ui.S(6), 0, 0, Ui.S(8)), BackColor = Ui.Obsidian };
                    Action update = () => {
                        bool set = SymmetrixPins().Pins.Contains(id);
                        pin.Text = set ? "\u2713 Pinned" : "Add to pins";
                        pin.AccessibleName = pin.Text + " - " + p.Label;
                        pin.Enabled = !set;
                    };
                    pin.Click += (sender, args) => AddSymmetrixPin(id, pin);
                    pinLayoutChanged += update;
                    pin.Disposed += delegate { pinLayoutChanged -= update; };
                    update();
                    section.Body.Controls.Add(pin);
                }
            }
            if (!string.IsNullOrEmpty(description)) section.SetHeaderTip(hints, description);
            var reset = new FluxButton { AccessibleName = "Reset " + title, Icon = FluxIcon.Reset,
                IconOnly = true, Kind = FluxButtonKind.Ghost, BackColor = Ui.Obsidian, Enabled = modified != 0, Visible = modified != 0 };
            hints.SetToolTip(reset, "Reset " + title + " to neutral. You can undo this.");
            Action refresh = () => {
                int count = ModifiedIn(allRows);
                if (count == modified) return;
                modified = count;
                section.ModifiedCount = count;
                reset.Visible = reset.Enabled = count != 0;
            };
            ObserveLookEdits(section, refresh);
            reset.Click += (s, e) => ResetParameterGroup(allRows);
            section.AddReset(reset);
            right.Controls.Add(section);
            return true;
        }

        private void ResetParameterGroup(IEnumerable<ParamDef> rows)
        {
            var before = Profiles.Clone(geometry);
            foreach (var p in rows) Profiles.Set(geometry, p.Id, p.Neutral);
            RecordAppearanceSnapshot(before, geometry);
            Changed();
            Navigate(page);
        }

        private void ResetAllRefinement()
        {
            int choice = FluxDialog.Show(this, "Reset refinement",
                "Return every refinement control to neutral?",
                "This affects the active unsaved appearance, not the stored profile file. The reset is one undoable edit.",
                FluxIcon.Reset,
                new FluxDialog.ActionSpec { Text = "Reset all", Kind = FluxButtonKind.Danger, Icon = FluxIcon.Reset, Default = true },
                new FluxDialog.ActionSpec { Text = "Cancel", Kind = FluxButtonKind.Ghost, Cancel = true });
            if (choice != 0) return;
            var before = Profiles.Clone(geometry);
            foreach (var p in Registry.Params)
                Profiles.Set(geometry, p.Id, p.Neutral);
            object blend;
            if (geometry.TryGetValue("gpen_strength", out blend) && blend != null)
                gpen = (decimal)Convert.ToDouble(blend, CultureInfo.InvariantCulture);
            RecordAppearanceSnapshot(before, geometry);
            Changed();
            Navigate(page);
        }

        // Shown under Edit look › Refinement › All parameters, where the region
        // bar owns search and the edit bar owns save/undo/reset.
        private void DrawRefinement(string focus)
        {
            var areas = new FluxSegmented { Tag = "reflow_row", Width = Math.Max(Ui.S(250), RowWidth - Ui.S(4)), Height = Ui.S(31),
                Margin = new Padding(0, 0, 0, Ui.S(7)), BackColor = Ui.Obsidian, Accent = Ui.Rupture,
                AccessibleName = "Refinement area" };
            areas.SetItems(new[] { "All", "Appearance", "Eyes", "Skin", "Lips" });
            int selectedArea = 0;
            if (focus == "Appearance") selectedArea = 1;
            else if (focus == "Eyes") selectedArea = 2;
            else if (focus == "Skin") selectedArea = 3;
            else if (focus == "Lips") selectedArea = 4;
            areas.SelectedIndex = selectedArea;
            areas.SelectedIndexChanged += (s, e) => {
                string target = "Refinement";
                if (areas.SelectedIndex == 1) target = "Appearance";
                else if (areas.SelectedIndex == 2) target = "Eyes";
                else if (areas.SelectedIndex == 3) target = "Skin";
                else if (areas.SelectedIndex == 4) target = "Lips";
                if (target == "Refinement") refinementFocus = null;
                Navigate(target);
            };
            hints.SetToolTip(areas, "Choose the refinement area. Arrow keys move between areas.");
            right.Controls.Add(areas);

            int favoriteCount = Registry.Params.Count(p => favoriteParams.Contains(p.Id));
            int modifiedCount = Registry.Params.Count(IsParameterModified);
            var modes = new FluxSegmented { Tag = "reflow_row", Width = Math.Max(Ui.S(250), RowWidth - Ui.S(4)), Height = Ui.S(31),
                Margin = new Padding(0, 0, 0, Ui.S(7)), BackColor = Ui.Obsidian, Accent = Ui.Rupture,
                AccessibleName = "Refinement parameter filter" };
            modes.SetItems(new[] {
                "All  " + Registry.Params.Length,
                "Favorites  " + favoriteCount,
                "Modified  " + modifiedCount
            });
            modes.SelectedIndex = RefinementFilterIndex(refinementFilter);
            modes.SelectedIndexChanged += (s, e) => {
                refinementFilter = RefinementFilterName(modes.SelectedIndex);
                Remember();
                Navigate(page);
            };
            right.Controls.Add(modes);

            hints.SetToolTip(modes, "Gold is above neutral, cyan below. Click a number for exact entry.");

            int contentBefore = right.Controls.Count;
            if (focus == "Appearance" || focus == null)
            {
                AddRefinementSection("Master", Registry.ForGroup("Appearance", "Master"),
                    "Global Face shape strength, Pose Guard, geometry stage and midline alignment.");
                AddRefinementSection("Structure", Registry.ForGroup("Appearance", "Jaw & Chin"),
                    "Facial proportions, jaw, chin, forehead and temple geometry.");
                AddRefinementSection("Nose & Midface", Registry.ForGroup("Appearance", "Midface & Nose"),
                    "Nose, cheek and midface structure.");
                AddRefinementSection("Geometry Eyes", Registry.ForGroup("Appearance", "Upper Face & Eyes"),
                    "Face shape eye and brow geometry. Eye effects optical refinement follows below.");
            }
            if (focus == "Eyes" || focus == null)
            {
                foreach (string group in Registry.GroupNames("Eyes").Where(g => !g.StartsWith("COSMETRIX ", StringComparison.Ordinal)))
                    AddRefinementSection(group == "Master" ? "OCULATRIX Master" : "OCULATRIX " + group,
                        Registry.ForGroup("Eyes", group), group == "Master" ? "Global optical strength and iris color." : null);
            }
            if (focus == "Lips" || focus == null)
            {
                foreach (string group in Registry.GroupNames("Lips").Where(g => !g.StartsWith("COSMETRIX ", StringComparison.Ordinal)))
                    AddRefinementSection(group == "Perioral" ? "Mouth & Perioral" : group,
                        Registry.ForGroup("Lips", group), group == "PHILTRIX" ? "Philtrum shape, width and shadow refinement." :
                        group == "LIPTRIX" ? "Lip width, fullness, cupid definition and corner positioning." : null);
            }
            if (focus == "Skin" || focus == null)
            {
                foreach (string group in Registry.GroupNames("Skin").Where(g => !g.StartsWith("COSMETRIX ", StringComparison.Ordinal)))
                {
                    bool rendered = AddRefinementSection(group == "Complexion" ? "Skin & Complexion" : group,
                        Registry.ForGroup("Skin", group), group == "Restoration" ? "GPEN restoration blend is shared with Performance." : null);
                    if (rendered && group == "DERMATRIX Blemish Removal") AddBlemishManualControls();
                }
            }
            if (right.Controls.Count == contentBefore)
            {
                string message = refinementFilter == "favorites" ?
                    "No favorites here. Star a control to add it." :
                    refinementFilter == "modified" ?
                    "No edits here." :
                    "No matching controls.";
                TextBlock(message, Ui.Faint, 9);
            }
        }

        private void DrawInterfaceSettings()
        {
            TextBlock("Interface motion", Theme.Gold);
            var motion = Combo("Interface motion");
            motion.Items.AddRange(new object[] { "Living", "Reduced", "Static" });
            motion.SelectedItem = Motion.Mode.ToString();
            Action<MotionMode> setMotion = mode => {
                if (Motion.Mode == mode) return;
                Motion.ApplyMode(mode);
                motion.SelectedItem = mode.ToString();
                RenderWorkspaceSurface("Interface");
                Invalidate(true);
                Remember();
            };
            motion.SelectionChangeCommitted += (s, e) => {
                MotionMode selectedMotion;
                if (Enum.TryParse((string)motion.SelectedItem, out selectedMotion))
                {
                    setMotion(selectedMotion);
                }
            };
            SectionBlock("Layout and guidance");
            Add("Reset layout preferences", () => {
                refinementRegion = "Face shape";
                refinementAllOpen = false;
                settingsSection = "Camera";
                collapsedRefinementSections.Clear();
                Remember();
                SetStatus("Layout preferences reset.", false);
            });

            Toggle("Show tips", tipsEnabled, v => { tipsEnabled = v; ApplyTipsPreference(); Remember(); RenderWorkspaceSurface("Interface"); });
            TextBlock("Show first-use guidance as you explore new tools.", Theme.Ash);
            var refreshTips = Add("Refresh tips", () => {
                RetirePageTips();
                seenTips.Clear();
                Remember();
                SetStatus("Tips refreshed — each one will appear again the first time you reach its feature.", false);
                Navigate("Interface");
            }, seenTips.Count > 0);
            hints.SetToolTip(refreshTips, seenTips.Count > 0 ? "Show every tip again the next time you reach its feature." :
                "Available after you close a tip.");
        }

        private void DrawSettingsWorkspace(string requested)
        {
            SectionBlock("Updates");
            DrawUpdateSettings();
            SectionBlock("Runtime & diagnostics");
            DrawAdvanced();
            DrawAbout();
        }
    }
}
