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
            var star = new FluxButton { Icon = FluxIcon.Star, IconOnly = true,
                Kind = FluxButtonKind.Ghost, Width = 20, Height = 20,
                ForeColor = favoriteParams.Contains(p.Id) ? Ui.Gold : Ui.Faint,
                HoverForeColor = Ui.GoldDim,
                BackColor = Ui.Obsidian, AccessibleName = "Toggle favorite for " + p.Label };
            hints.SetToolTip(star, "Add or remove " + p.Label + " in Favorites.");
            star.Click += (s, e) => {
                bool starred;
                if (favoriteParams.Contains(p.Id)) { favoriteParams.Remove(p.Id); starred = false; }
                else { favoriteParams.Add(p.Id); starred = true; }
                star.ForeColor = starred ? Ui.Gold : Ui.Faint;
                star.Invalidate();
                Remember();
            };
            return star;
        }

        private FluxButton BuildSmallResetButton(ParamDef p)
        {
            var reset = new FluxButton { Icon = FluxIcon.Reset, IconOnly = true,
                Kind = FluxButtonKind.Ghost, Width = 20, Height = 20,
                BackColor = Ui.Obsidian, AccessibleName = "Reset " + p.Label };
            hints.SetToolTip(reset, "Reset " + p.Label + " to neutral.");
            reset.Click += (s, e) => ParamChanged(p.Id, p.Neutral);
            return reset;
        }

        private Control BuildBoolParam(ParamDef p, bool enabled)
        {
            var panel = new Panel { Width = Math.Max(250, RowWidth - 4), Height = 48,
                BackColor = Ui.Obsidian, Margin = new Padding(0, 0, 0, 3) };
            var label = new Label { Text = FunctionalLabel(p), Font = Ui.Body, ForeColor = Ui.Spectral,
                Left = 2, Top = 12, Width = panel.Width - 104, Height = 23, UseMnemonic = false, AutoEllipsis = true };
            var toggle = new FluxToggle { Left = panel.Width - 43, Top = 13, Checked = Profiles.GetBool(geometry, p.Id),
                Enabled = enabled, AccessibleName = FunctionalLabel(p) };
            if (!string.Equals(FunctionalLabel(p), p.Label, StringComparison.Ordinal))
                hints.SetToolTip(label, p.Label);
            var reset = BuildSmallResetButton(p);
            var star = BuildSmallFavoriteButton(p);
            reset.Enabled = enabled;
            star.Enabled = enabled;
            Action syncModified = () => {
                bool modified = IsParameterModified(p);
                label.ForeColor = modified ? Ui.Gold : Ui.Spectral;
                reset.Visible = modified;
            };
            toggle.CheckedChanged += (s, e) => { ParamChanged(p.Id, toggle.Checked); syncModified(); };
            reset.Click += (s, e) => syncModified();
            hints.SetToolTip(toggle, p.Description);
            panel.Controls.Add(label);
            panel.Controls.Add(toggle);
            panel.Controls.Add(reset);
            panel.Controls.Add(star);
            panel.Resize += (s, e) => {
                label.Width = panel.Width - 104;
                toggle.Left = panel.Width - 43;
                reset.SetBounds(panel.Width - 68, 14, 20, 20);
                star.SetBounds(panel.Width - 91, 14, 20, 20);
            };
            syncModified();
            return panel;
        }

        private Control BuildEnumParam(ParamDef p, bool enabled)
        {
            var panel = new Panel { Width = Math.Max(250, RowWidth - 4), Height = 62,
                BackColor = Ui.Obsidian, Margin = new Padding(0, 0, 0, 3) };
            var label = new Label { Text = p.Label, Font = Ui.Body, ForeColor = Ui.Spectral,
                Left = 2, Top = 2, Width = panel.Width - 8, Height = 21, UseMnemonic = false };
            var box = new FluxDropdown { Left = 2, Top = 27, Width = Math.Max(150, panel.Width - 82),
                Enabled = enabled, AccessibleName = p.Label };
            var reset = BuildSmallResetButton(p);
            var star = BuildSmallFavoriteButton(p);
            reset.Enabled = enabled;
            star.Enabled = enabled;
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
            hints.SetToolTip(box, p.Description);
            panel.Controls.Add(label);
            panel.Controls.Add(box);
            panel.Controls.Add(reset);
            panel.Controls.Add(star);
            panel.Resize += (s, e) => {
                label.Width = panel.Width - 8;
                box.Width = Math.Max(150, panel.Width - 82);
                reset.SetBounds(panel.Width - 48, 30, 20, 20);
                star.SetBounds(panel.Width - 25, 30, 20, 20);
            };
            syncModified();
            return panel;
        }

        private Control BuildColorParam(ParamDef p, bool enabled)
        {
            var panel = new Panel { Width = Math.Max(250, RowWidth - 4), Height = 62,
                BackColor = Ui.Obsidian, Margin = new Padding(0, 0, 0, 3) };
            string hex = Profiles.GetString(geometry, p.Id);
            var label = new Label { Text = p.Label, Font = Ui.Body, ForeColor = Ui.Spectral,
                Left = 2, Top = 2, Width = panel.Width - 8, Height = 21, UseMnemonic = false };
            var swatch = new Panel { Left = 2, Top = 28, Width = 30, Height = 23,
                BackColor = ColorTranslator.FromHtml(hex) };
            var text = new TextBox { Left = 40, Top = 28, Width = 86, Text = hex,
                BackColor = Ui.Carbon, ForeColor = Ui.Spectral, BorderStyle = BorderStyle.FixedSingle,
                Font = Ui.MonoSmall, Enabled = enabled, AccessibleName = p.Label + " hex" };
            var pick = new FluxButton { Text = "Pick", Left = 134, Top = 26, Width = 58, Height = 25, Enabled = enabled };
            var reset = BuildSmallResetButton(p);
            var star = BuildSmallFavoriteButton(p);
            reset.Enabled = enabled;
            star.Enabled = enabled;
            pick.Click += (s, e) => {
                using (var dialog = new ColorDialog { Color = swatch.BackColor, FullOpen = true })
                    if (dialog.ShowDialog(this) == DialogResult.OK)
                        text.Text = string.Format("#{0:x2}{1:x2}{2:x2}", dialog.Color.R, dialog.Color.G, dialog.Color.B);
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
            hints.SetToolTip(text, p.Description + " Enter #RRGGBB.");
            panel.Controls.Add(label);
            panel.Controls.Add(swatch);
            panel.Controls.Add(text);
            panel.Controls.Add(pick);
            panel.Controls.Add(reset);
            panel.Controls.Add(star);
            panel.Resize += (s, e) => {
                reset.SetBounds(panel.Width - 48, 28, 20, 20);
                star.SetBounds(panel.Width - 25, 28, 20, 20);
            };
            syncModified();
            return panel;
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
                default: return p.Label;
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
                    p.Type == "int" ? 0 : Math.Max(1, p.Precision), p.Description) {
                    Width = Math.Max(250, RowWidth - 24)
                };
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
                inner.Width = Math.Max(250, RowWidth - 4);
                inner.Margin = new Padding(0, 0, 0, Ui.S(6));
            }
            return inner;
        }

        private bool ParameterMatches(ParamDef p, string needle)
        {
            if (string.IsNullOrWhiteSpace(needle)) return true;
            return p.Label.IndexOf(needle, StringComparison.OrdinalIgnoreCase) >= 0 ||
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
            var list = allRows.Where(ParameterVisible).ToArray();
            if (list.Length == 0) return false;
            var section = new FluxSection(title) { Width = Math.Max(250, RowWidth - 4),
                Margin = new Padding(0, 0, 0, 7) };
            int modified = ModifiedIn(allRows);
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
            }
            if (!string.IsNullOrEmpty(description))
            {
                var note = new Label { Text = description, Font = Ui.Small, ForeColor = Ui.Muted,
                    Width = section.Width - 8, Height = 28, Margin = new Padding(0, 0, 0, 5), UseMnemonic = false };
                section.Body.Controls.Add(note);
            }
            string resetTitle = "Reset " + title;
            var reset = new FluxButton { Text = resetTitle, Icon = FluxIcon.Reset,
                Kind = FluxButtonKind.Ghost,
                Width = TextRenderer.MeasureText(resetTitle, Ui.Button).Width + 58,
                Height = 27, Margin = new Padding(0, 0, 0, 4),
                BackColor = Ui.Obsidian, Enabled = modified != 0 };
            hints.SetToolTip(reset, modified == 0 ? title + " is already at neutral." :
                "Reset every control in " + title + " to neutral as one undoable edit.");
            reset.Click += (s, e) => {
                var before = Profiles.Clone(geometry);
                foreach (var p in allRows)
                    Profiles.Set(geometry, p.Id, p.Neutral);
                RecordAppearanceSnapshot(before, geometry);
                Changed();
                Navigate(page);
            };
            section.Body.Controls.Add(reset);
            right.Controls.Add(section);
            return true;
        }

        private FluxButton RefinementAction(string text, int width, Action action, bool enabled, string tip)
        {
            var button = new FluxButton { Text = text, Width = width, Height = 27,
                Kind = FluxButtonKind.Secondary, Font = Ui.ButtonSmall, Enabled = enabled,
                Margin = new Padding(0, 0, 5, 0), BackColor = Ui.Obsidian };
            button.Click += (s, e) => action();
            hints.SetToolTip(button, tip);
            return button;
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

        private void DrawRefinementContext()
        {
            var panel = new Panel { Width = Math.Max(250, RowWidth - 4), Height = 66,
                Margin = new Padding(0, 0, 0, 7), BackColor = Ui.Obsidian };
            string profile = activeFile == null ? "Unsaved / neutral" : Path.GetFileNameWithoutExtension(activeFile);
            var caption = new Label { Text = profile + (Dirty ? "  •  unsaved changes" : ""),
                Font = Ui.SmallStrong, ForeColor = Dirty ? Ui.Gold : Ui.Muted,
                Left = 1, Top = 1, Width = panel.Width - 2, Height = 20,
                AutoEllipsis = true, UseMnemonic = false, BackColor = Ui.Obsidian };
            panel.Controls.Add(caption);
            var save = RefinementAction("Save", 55, SaveProfile, true,
                "Save the active appearance profile.");
            var undo = RefinementAction("Undo", 56, () => UndoAppearance(), undoStack.Count != 0,
                "Undo the last appearance edit (Ctrl+Z).");
            var redo = RefinementAction("Redo", 56, () => RedoAppearance(), redoStack.Count != 0,
                "Redo the next appearance edit (Ctrl+Y).");
            var reset = RefinementAction("Reset", 58, ResetAllRefinement, true,
                "Return every refinement control to neutral after confirmation.");
            save.Left = 0; save.Top = 31;
            undo.Left = 61; undo.Top = 31;
            redo.Left = 123; redo.Top = 31;
            reset.Left = 185; reset.Top = 31;
            panel.Controls.Add(save);
            panel.Controls.Add(undo);
            panel.Controls.Add(redo);
            panel.Controls.Add(reset);
            panel.Resize += (s, e) => caption.Width = Math.Max(80, panel.Width - 2);
            right.Controls.Add(panel);
        }

        // embedded: shown under Edit look › Refinement › All parameters, where
        // the region header owns search and the edit bar owns save/undo/reset.
        private void DrawRefinement(string focus, bool embedded = false)
        {
            if (!embedded) DrawSpectrixPreference();
            var areas = new FluxSegmented { Width = Math.Max(250, RowWidth - 4), Height = 31,
                Margin = new Padding(0, 0, 0, 7), BackColor = Ui.Obsidian, Accent = Ui.Rupture,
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
            if (!embedded) {

            var searchPanel = new Panel { Width = Math.Max(250, RowWidth - 4), Height = 40,
                Margin = new Padding(0, 0, 0, 7), BackColor = Ui.Obsidian };
            var search = new TextBox { Left = 28, Top = 5, Width = searchPanel.Width - 30,
                Text = refinementSearch, BackColor = Ui.Carbon, ForeColor = Ui.Spectral,
                BorderStyle = BorderStyle.FixedSingle, Font = Ui.Body, AccessibleName = "Search refinement parameters" };
            searchPanel.Paint += (s, e) => FluxIcons.Draw(e.Graphics, FluxIcon.Search,
                new Rectangle(4, 9, 17, 17), Ui.Muted);
            var searchClock = new Timer { Interval = 320 };
            searchClock.Tick += (timerSender, timerArgs) => {
                searchClock.Stop();
                if (!search.IsDisposed && refinementSearch == search.Text) Navigate(page);
            };
            search.TextChanged += (s, e) => {
                refinementSearch = search.Text;
                searchClock.Stop();
                searchClock.Start();
            };
            search.KeyDown += (s, e) => {
                if (e.KeyCode == Keys.Enter) { searchClock.Stop(); Navigate(page); e.SuppressKeyPress = true; }
            };
            searchPanel.Disposed += (s, e) => { searchClock.Stop(); searchClock.Dispose(); };
            hints.SetToolTip(search, "Search labels, identifiers, groups and subsystems. Searching never changes values.");
            searchPanel.Controls.Add(search);
            searchPanel.Resize += (s, e) => search.Width = searchPanel.Width - 30;
            right.Controls.Add(searchPanel);
            }

            int favoriteCount = Registry.Params.Count(p => favoriteParams.Contains(p.Id));
            int modifiedCount = Registry.Params.Count(IsParameterModified);
            var modes = new FluxSegmented { Width = Math.Max(250, RowWidth - 4), Height = 31,
                Margin = new Padding(0, 0, 0, 7), BackColor = Ui.Obsidian, Accent = Ui.Rupture,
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
            hints.SetToolTip(modes, "Choose whether the inspector shows all controls, starred favorites, or only values different from neutral. Arrow keys move between modes.");
            right.Controls.Add(modes);

            if (!embedded) DrawRefinementContext();
            TextBlock("Gold labels mark values different from neutral. Click a number to type an exact value.", Ui.Muted, 8);

            int contentBefore = right.Controls.Count;
            if (focus == "Appearance" || focus == null)
            {
                AddRefinementSection("Master", Registry.ForGroup("Appearance", "Master"),
                    "Global NEOTRIX strength, Pose Guard, geometry stage and midline alignment.");
                AddRefinementSection("Structure", Registry.ForGroup("Appearance", "Jaw & Chin"),
                    "Facial proportions, jaw, chin, forehead and temple geometry.");
                AddRefinementSection("Nose & Midface", Registry.ForGroup("Appearance", "Midface & Nose"),
                    "Nose, cheek and midface structure.");
                AddRefinementSection("Geometry Eyes", Registry.ForGroup("Appearance", "Upper Face & Eyes"),
                    "NEOTRIX eye and brow geometry. OCULATRIX optical refinement follows below.");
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
                    "No favorite controls match. Star a parameter or return to All." :
                    refinementFilter == "modified" ?
                    "No modified controls match. Values are currently at neutral for this view." :
                    "No refinement controls match the current search.";
                TextBlock(message, Ui.Faint, 9);
            }
        }

        private void DrawSettingsWorkspace(string requested)
        {
            SectionBlock("Workspace");
            Add("Reset layout preferences", () => {
                refinementRegion = "Face shape";
                refinementAllOpen = false;
                settingsSection = "Camera";
                collapsedRefinementSections.Clear();
                Remember();
                SetStatus("Layout preferences reset.", false);
            });
            Add("Replay first-run guide", () => ShowFirstTransformationWizard(true));
            Toggle("Show tips", tipsEnabled, v => { tipsEnabled = v; ApplyTipsPreference(); Remember(); });
            TextBlock("Tips explain a feature the first time you meet it — like the camera backend guidance in the capture picker. Turning tips off also hides hover hints on controls.", Theme.Ash);
            var refreshTips = Add("Refresh tips", () => {
                seenTips.Clear();
                Remember();
                SetStatus("Tips refreshed — each one will appear again the first time you reach its feature.", false);
                Navigate(requested);
            }, seenTips.Count > 0);
            hints.SetToolTip(refreshTips, seenTips.Count > 0 ? "Show every tip again the next time you reach its feature." :
                "Available after you close a tip.");
            SectionBlock("Runtime & diagnostics");
            DrawAdvanced();
            SectionBlock("About FLUXFORM");
            DrawAbout();
        }
    }
}
