using System;
using System.Collections.Generic;
using System.Drawing;
using System.Globalization;
using System.IO;
using System.Linq;
using System.Windows.Forms;

namespace Fluxform
{
    // Studio › Edit look: Face source, Refinement and Makeup as contextual
    // editors beside the one authoritative viewport.  Opening an editor never
    // writes a value; every control is built from the current geometry and
    // the parameter registry (ranges, neutral points, units, availability).
    internal sealed partial class Portal
    {
        private Panel editHeader;
        private PrismTabs editTabs;
        private FluxButton editBack, editViewToggle;
        private PrismPanel editBar;
        private FluxButton undoButton, redoButton, resetButton, saveIdentityButton, editSessionButton;
        private StatusChip editDirty;
        private string refinementRegion = "Face shape";
        private bool refinementAllOpen;
        private bool restoreRefinementSearchFocus;

        private sealed class RegionPresetSpec
        {
            public string Group, Label;
            public RegionPresetSpec(string group, string label) { Group = group; Label = label; }
        }

        private sealed class RegionSpec
        {
            public string Name, Detail, Focus;
            public string[] Ids;
            public string[] SwitchIds = new string[0];
            public RegionPresetSpec[] Presets = new RegionPresetSpec[0];
        }

        // Curated first controls, subsystem presets and hard execution switches
        // per region.  Every id must exist in the live registry; absent ids are
        // skipped rather than invented.
        private static readonly RegionSpec[] Regions = {
            new RegionSpec { Name = "Face shape", Focus = "Appearance", Detail = "Jaw, chin and forehead proportions.",
                Ids = new[] { "jaw_width", "jaw_taper", "chin_length", "chin_width", "forehead" },
                SwitchIds = new[] { "neotrix_enabled", "refinement_enabled", "midline_enabled" },
                Presets = new[] { new RegionPresetSpec("neotrix", "Face shape preset") } },
            new RegionSpec { Name = "Eyes", Focus = "Eyes", Detail = "Eye size, spacing and brow shape.",
                Ids = new[] { "eye_width", "eye_height", "eye_spacing", "eyebrow_geometry", "eye_fx_iris_size" },
                SwitchIds = new[] { "oculatrix_enabled" },
                Presets = new[] { new RegionPresetSpec("ocular", "Eye preset") } },
            new RegionSpec { Name = "Nose", Focus = "Appearance", Detail = "Nose and midface structure.",
                Ids = new[] { "nose_width", "nose_length", "midface_compression", "cheek_volume" },
                SwitchIds = new[] { "neotrix_enabled" },
                Presets = new[] { new RegionPresetSpec("neotrix", "Nose preset") } },
            new RegionSpec { Name = "Lips", Focus = "Lips", Detail = "Lip width, fullness and corners.",
                Ids = new[] { "lip_width", "lip_upper_fullness", "lip_lower_fullness", "lip_corner_lift", "philtrum_shorten" },
                SwitchIds = new[] { "liptrix_enabled", "philtrix_enabled", "crease_enabled" },
                Presets = new[] {
                    new RegionPresetSpec("liptrix", "Lip preset"),
                    new RegionPresetSpec("philtrix", "Philtrum preset") } },
            new RegionSpec { Name = "Skin", Focus = "Skin", Detail = "Tone, evenness and face restoration.",
                Ids = new[] { "look_brightness", "look_uniformity", "look_warmth", "look_redness", "gpen_strength" },
                SwitchIds = new[] { "gpen_enabled" },
                Presets = new[] {
                    new RegionPresetSpec("fluxshadow", "Shadow preset"),
                    new RegionPresetSpec("color_match", "Color match") } }
        };

        private static ParamDef[] SubsystemPresetTargets(string group)
        {
            switch (group)
            {
                case "neotrix":
                    return Registry.Subsystem("neotrix_geometry")
                        .Concat(Registry.Subsystem("neotrix_complexion"))
                        .Select(Registry.Get).ToArray();
                case "ocular":
                    return Registry.ForTab("Eyes")
                        .Where(p => p.Group != "Master" && !p.Group.StartsWith("COSMETRIX ", StringComparison.Ordinal))
                        .ToArray();
                case "philtrix":
                    return Registry.Subsystem("philtrix")
                        .Where(id => id != "philtrix_enabled")
                        .Select(Registry.Get).ToArray();
                case "liptrix":
                    return Registry.Subsystem("liptrix")
                        .Where(id => id != "liptrix_enabled")
                        .Select(Registry.Get).ToArray();
                case "fluxshadow":
                    return new[] { Registry.Get("fluxshadow_strength") };
                case "color_match":
                    return new[] { Registry.Get("color_match_mode"), Registry.Get("color_match_strength") };
                case "hybratrix":
                    return HybratrixTargets();
                default:
                    return new ParamDef[0];
            }
        }

        internal string DetectSubsystemPreset(string group)
        {
            if (group == "fluxshadow")
            {
                int current = Profiles.GetInt(geometry, "fluxshadow_strength");
                foreach (string name in Registry.PresetNames("fluxshadow"))
                {
                    object scalar = Registry.PresetScalar("fluxshadow", name);
                    if (scalar != null && Convert.ToInt32(scalar, CultureInfo.InvariantCulture) == current)
                        return name;
                }
                return "Custom";
            }
            if (group == "color_match")
            {
                string current = Profiles.GetString(geometry, "color_match_mode");
                foreach (string name in Registry.PresetNames("color_match"))
                {
                    object scalar = Registry.PresetScalar("color_match", name);
                    if (scalar != null && string.Equals(Convert.ToString(scalar, CultureInfo.InvariantCulture), current, StringComparison.Ordinal))
                        return name;
                }
                return "Custom";
            }
            var targets = SubsystemPresetTargets(group);
            if (targets.Length == 0) return "Custom";
            foreach (string name in Registry.PresetNames(group))
            {
                if (name == "Custom") continue;
                var values = Registry.PresetValues(group, name);
                if (values == null) continue;
                bool match = true;
                foreach (var p in targets)
                {
                    object expected = p.Coerce(values.ContainsKey(p.Id) ? values[p.Id] : p.Neutral);
                    if (!object.Equals(Profiles.Get(geometry, p.Id), expected)) { match = false; break; }
                }
                if (match) return name;
            }
            return "Custom";
        }

        internal bool ApplySubsystemPreset(string group, string name)
        {
            if (string.IsNullOrEmpty(name) || name == "Custom") return false;
            if (group == "fluxshadow")
            {
                object scalar = Registry.PresetScalar("fluxshadow", name);
                if (scalar == null) return false;
                ParamChanged("fluxshadow_strength", Convert.ToInt32(scalar, CultureInfo.InvariantCulture));
                Navigate(page);
                return true;
            }
            if (group == "color_match")
            {
                object scalar = Registry.PresetScalar("color_match", name);
                if (scalar == null) return false;
                string mode = Convert.ToString(scalar, CultureInfo.InvariantCulture);
                var before = Profiles.Clone(geometry);
                Profiles.Set(geometry, "color_match_mode", mode);
                if (mode != "off" && Profiles.GetInt(geometry, "color_match_strength") == 0)
                    Profiles.Set(geometry, "color_match_strength", 40);
                RecordAppearanceSnapshot(before, geometry);
                Changed();
                Navigate(page);
                return true;
            }
            var values = Registry.PresetValues(group, name);
            var targets = SubsystemPresetTargets(group);
            if (values == null || targets.Length == 0) return false;
            var snapshotBefore = Profiles.Clone(geometry);
            foreach (var p in targets)
                Profiles.Set(geometry, p.Id, values.ContainsKey(p.Id) ? values[p.Id] : p.Neutral);
            if (name != "off" && name != "neutral")
            {
                string enableKey = group == "neotrix" ? "neotrix_enabled" :
                    group == "ocular" ? "oculatrix_enabled" :
                    group == "philtrix" ? "philtrix_enabled" :
                    group == "liptrix" ? "liptrix_enabled" : null;
                ParamDef switchDef;
                if (enableKey != null && Registry.TryGet(enableKey, out switchDef))
                    Profiles.Set(geometry, enableKey, true);
                // OCULATRIX/PHILTRIX/LIPTRIX are gated by the refinement master
                // in addition to their own switch (engine effective_config:
                // active requires refine_on AND the subsystem switch).  Applying
                // a non-neutral preset is an explicit authoring intent, so the
                // refinement master is restored as part of the same undoable
                // edit — the preset must never silently do nothing.
                if (group == "ocular" || group == "philtrix" || group == "liptrix")
                    Profiles.Set(geometry, "refinement_enabled", true);
            }
            SyncGpenFromGeometry();
            RecordAppearanceSnapshot(snapshotBefore, geometry);
            Changed();
            Navigate(page);
            return true;
        }

        private static string[] RegionAllParameterIds(RegionSpec region)
        {
            var ids = new List<string>(region.Ids);
            if (region.SwitchIds != null) ids.AddRange(region.SwitchIds);
            if (region.Presets != null)
                foreach (var preset in region.Presets)
                    ids.AddRange(SubsystemPresetTargets(preset.Group).Select(p => p.Id));
            return ids.Where(id => { ParamDef p; return Registry.TryGet(id, out p); })
                .Distinct(StringComparer.Ordinal).ToArray();
        }

        private RegionSpec CurrentRegion()
        {
            return Regions.FirstOrDefault(r => r.Name == refinementRegion) ?? Regions[0];
        }

        private static Color EditActionSurface()
        {
            return Prism.HighContrast ? SystemColors.Control : Ui.Carbon;
        }

        // ---------------- chrome ----------------

        private void BuildEditChrome()
        {
            editHeader = new Panel { BackColor = Ui.Void };
            editBack = new FluxButton { Text = "Studio", Icon = FluxIcon.Back, Kind = FluxButtonKind.Ghost, BackColor = Ui.Void,
                TextAlignCenteredWithIcon = true, AccessibleName = "Back to Studio (Esc)" };
            editBack.Click += (s, e) => Navigate("Studio");
            hints.SetToolTip(editBack, "Return to the Studio overview (Esc). Edits are kept.");
            editTabs = new PrismTabs { Style = PrismTabStyle.Segments, Stretch = true, BackColor = Ui.Void, AccessibleName = "Edit look editors" };
            editTabs.SetItems(
                new PrismTabs.Item { Text = EditFace, Icon = FluxIcon.Camera, Description = "The face image used for transformation" },
                new PrismTabs.Item { Text = EditRefinement, Icon = FluxIcon.Refinement, Description = "Face shape, eyes, nose, lips and skin" },
                new PrismTabs.Item { Text = EditMakeup, Icon = FluxIcon.Makeup, Description = "Makeup presets, colors and features" },
                new PrismTabs.Item { Text = "Lighting", Icon = FluxIcon.Wave, Description = "HYBRATRIX software lighting for the finished frame" });
            editTabs.SelectedIndexChanged += (s, e) => Navigate(EditorPage(editTabs.SelectedText));
            editViewToggle = new FluxButton { Text = "Preview", Icon = FluxIcon.Camera, Kind = FluxButtonKind.Secondary, BackColor = Ui.Void,
                TextAlignCenteredWithIcon = true, Visible = false, AccessibleName = "Show preview" };
            editViewToggle.Click += (s, e) => { editShowsPreview = !editShowsPreview; RefreshEditChrome(); LayoutShell(); };
            editHeader.Controls.Add(editBack);
            editHeader.Controls.Add(editTabs);
            editHeader.Controls.Add(editViewToggle);
            editHeader.Paint += (s, e) => {
                if (compactLayout) return;
                int x = editBack.Right + Ui.S(10);
                TextRenderer.DrawText(e.Graphics, "Edit look  ›  ", Prism.Tab, new Rectangle(x, 0, Ui.S(110), editHeader.Height), Ui.Muted,
                    TextFormatFlags.VerticalCenter | TextFormatFlags.Left | TextFormatFlags.NoPrefix);
                int w = TextRenderer.MeasureText("Edit look  ›  ", Prism.Tab).Width;
                TextRenderer.DrawText(e.Graphics, editor ?? "", Prism.TabStrong, new Rectangle(x + w, 0, Ui.S(160), editHeader.Height), Ui.Gold,
                    TextFormatFlags.VerticalCenter | TextFormatFlags.Left | TextFormatFlags.NoPrefix);
            };
            body.Controls.Add(editHeader);

            editBar = new PrismPanel { Seed = 59 };
            undoButton = new FluxButton { Text = "Undo", Icon = FluxIcon.Undo, Kind = FluxButtonKind.Ghost, BackColor = EditActionSurface(),
                TextAlignCenteredWithIcon = true, AccessibleName = "Undo (Ctrl+Z)" };
            undoButton.Click += (s, e) => UndoAppearance();
            hints.SetToolTip(undoButton, "Undo the most recent appearance edit (Ctrl+Z).");
            redoButton = new FluxButton { Text = "Redo", Icon = FluxIcon.Redo, Kind = FluxButtonKind.Ghost, BackColor = EditActionSurface(),
                TextAlignCenteredWithIcon = true, AccessibleName = "Redo (Ctrl+Y)" };
            redoButton.Click += (s, e) => RedoAppearance();
            hints.SetToolTip(redoButton, "Reapply the most recently undone appearance edit (Ctrl+Y).");
            resetButton = new FluxButton { Text = "Reset", Icon = FluxIcon.Reset, Kind = FluxButtonKind.Ghost, BackColor = EditActionSurface(),
                TextAlignCenteredWithIcon = true, AccessibleName = "Reset options" };
            resetButton.Click += (s, e) => ShowResetMenu();
            hints.SetToolTip(resetButton, "Choose what to reset: this region, all refinement, or makeup. Every reset can be undone.");
            editDirty = new StatusChip { BackColor = Prism.Panel, Font = Ui.Small, Framed = true, AccessibleName = "Appearance edit state" };
            saveIdentityButton = new FluxButton { Text = "Save identity", Icon = FluxIcon.Save, Kind = FluxButtonKind.Outline,
                BackColor = Prism.Panel, Font = Prism.Tab, TextAlignCenteredWithIcon = true, AccessibleName = "Save identity" };
            saveIdentityButton.Click += (s, e) => ShowSaveMenu(saveIdentityButton);
            editSessionButton = new FluxButton { Text = "Start camera", Icon = FluxIcon.Play, Kind = FluxButtonKind.Primary,
                BackColor = Prism.Panel, Font = Prism.TabStrong, TextAlignCenteredWithIcon = true, AccessibleName = "Start camera (Ctrl+Enter)" };
            editSessionButton.Click += (s, e) => ToggleCamera();
            foreach (Control c in new Control[] { undoButton, redoButton, resetButton, editDirty, saveIdentityButton, editSessionButton })
                editBar.Controls.Add(c);
            editBar.Resize += (s, e) => LayoutEditBar();
            editBar.Paint += (s, e) => {
                if (undoButton.Width <= 0 || redoButton.Width <= 0 || resetButton.Width <= 0) return;
                int inset = Math.Max(2, Ui.S(3));
                var group = new Rectangle(undoButton.Left - inset, undoButton.Top - inset,
                    resetButton.Right - undoButton.Left + inset * 2, undoButton.Height + inset * 2);
                if (group.Width < 8 || group.Height < 8) return;
                e.Graphics.SmoothingMode = System.Drawing.Drawing2D.SmoothingMode.AntiAlias;
                Color surface = EditActionSurface();
                using (var path = Ui.Rounded(group, Math.Min(Ui.S(10), group.Height / 2)))
                {
                    Ui.FillPath(e.Graphics, path, surface);
                    Ui.StrokePath(e.Graphics, path, Prism.HighContrast ? SystemColors.ControlText : Ui.Blend(Ui.StructureSoft, Prism.Edge, .45), 1);
                }
                using (var pen = new Pen(Ui.Blend(surface, Ui.Spectral, .07), 1))
                    e.Graphics.DrawLine(pen, group.X + Ui.S(10), group.Y + 1, group.Right - Ui.S(10), group.Y + 1);
                int seam = Math.Max(1, Ui.S(1));
                using (var brush = new SolidBrush(Prism.HighContrast ? SystemColors.ControlText : Ui.Blend(surface, Ui.Ink, .48)))
                {
                    e.Graphics.FillRectangle(brush, redoButton.Left - seam, group.Y + Ui.S(8), seam, group.Height - Ui.S(16));
                    e.Graphics.FillRectangle(brush, resetButton.Left - seam, group.Y + Ui.S(8), seam, group.Height - Ui.S(16));
                }
            };
            body.Controls.Add(editBar);
        }

        private void LayoutEditChrome()
        {
            if (editHeader == null) return;
            int h = editHeader.Height;
            editBack.SetBounds(0, (h - Ui.S(38)) / 2, Ui.S(104), Ui.S(38));
            int tabsLeft = compactLayout ? editBack.Right + Ui.S(8) : editBack.Right + Ui.S(10) +
                TextRenderer.MeasureText("Edit look  ›  ", Prism.Tab).Width + Ui.S(130);
            editViewToggle.Visible = compactLayout;
            int toggleW = compactLayout ? Ui.S(118) : 0;
            if (compactLayout) editViewToggle.SetBounds(editHeader.Width - toggleW, (h - Ui.S(38)) / 2, toggleW, Ui.S(38));
            int tabsRight = editHeader.Width - (compactLayout ? toggleW + Ui.S(8) : 0);
            int width = Math.Min(Ui.S(600), tabsRight - tabsLeft);
            editTabs.SetBounds(tabsRight - width, 0, Math.Max(Ui.S(200), width), h);
            editHeader.Invalidate();
            LayoutEditBar();
        }

        private void LayoutEditBar()
        {
            if (editBar == null) return;
            int h = editBar.Height, pad = Ui.S(12), ch = Ui.S(compactLayout ? 38 : 40), y = (h - ch) / 2;
            int inset = Math.Max(2, Ui.S(3)), seam = Math.Max(1, Ui.S(1));
            bool iconsOnly = editBar.Width < Ui.S(920);
            if (undoButton.IconOnly != iconsOnly) { undoButton.IconOnly = iconsOnly; undoButton.Invalidate(); }
            if (redoButton.IconOnly != iconsOnly) { redoButton.IconOnly = iconsOnly; redoButton.Invalidate(); }
            int undoW = iconsOnly ? Ui.S(40) : Ui.S(84), redoW = undoW, resetW = iconsOnly ? Ui.S(92) : Ui.S(94);
            int innerH = ch - inset * 2;
            undoButton.SetBounds(pad + inset, y + inset, undoW, innerH);
            redoButton.SetBounds(undoButton.Right + seam, y + inset, redoW, innerH);
            resetButton.SetBounds(redoButton.Right + seam, y + inset, resetW, innerH);
            int sessionW = Ui.S(compactLayout ? 146 : 168);
            editSessionButton.SetBounds(editBar.Width - pad - sessionW, y, sessionW, ch);
            int saveW = Ui.S(compactLayout ? 146 : 168);
            saveIdentityButton.SetBounds(editSessionButton.Left - Ui.S(10) - saveW, y, saveW, ch);
            int left = resetButton.Right + inset + Ui.S(16);
            int right = saveIdentityButton.Left - Ui.S(16);
            int available = right - left;
            int chipH = Ui.S(compactLayout ? 26 : 28);
            int desired = editDirty.PreferredWidthFor(editDirty.Text);
            int chipW = Math.Min(available, desired);
            bool show = available >= Ui.S(96) && chipW >= Ui.S(76) && !string.IsNullOrEmpty(editDirty.Text);
            editDirty.Visible = show;
            if (show)
            {
                int chipX = right - chipW;
                editDirty.SetBounds(chipX, (h - chipH) / 2, chipW, chipH);
            }
            editBar.Invalidate();
        }

        private void RefreshEditChrome()
        {
            if (editTabs == null) return;
            if (editor != null)
            {
                int index = editor == EditFace ? 0 : editor == EditRefinement ? 1 : editor == EditMakeup ? 2 : 3;
                if (editTabs.SelectedIndex != index) editTabs.SelectedIndex = index;
            }
            undoButton.Enabled = undoStack.Count != 0;
            redoButton.Enabled = redoStack.Count != 0;
            int changes = undoStack.Count;
            string editState = activeIdentity == null ? "Not an identity yet" : Dirty ? "Unsaved identity edits" : "Identity saved";
            editDirty.Set(editState, Dirty || activeIdentity == null ? PrismTone.Busy : PrismTone.Idle);
            editDirty.AccessibleName = activeIdentity == null ?
                "Current look is not saved as an identity" :
                Dirty ? "Unsaved edits to identity " + activeIdentity.Name : "Identity " + activeIdentity.Name + " is saved";
            hints.SetToolTip(editDirty, activeIdentity == null ?
                "This look is not an identity yet. Save as new identity stores the face source, refinement, makeup and optional voice." :
                Dirty ? "These edits are not written to the identity yet. Save identity updates " + activeIdentity.Name + " in place." :
                "The current appearance matches the saved identity. New identity stores a separate copy.");
            saveIdentityButton.Text = activeIdentity != null && Dirty ? "Save identity" : "New identity";
            saveIdentityButton.AccessibleName = activeIdentity != null && Dirty ?
                "Save identity " + activeIdentity.Name : "Save as new identity";
            hints.SetToolTip(saveIdentityButton, activeIdentity == null ?
                "Save the current look as a new identity. Nothing is overwritten." :
                Dirty ? "Update the saved identity " + activeIdentity.Name + ", or save a new identity from the menu." :
                "The identity is already saved. Open the menu to save a new identity.");
            ApplySessionPrimary(editSessionButton);
            editViewToggle.Text = editShowsPreview ? "Controls" : "Preview";
            editViewToggle.Icon = editShowsPreview ? FluxIcon.Refinement : FluxIcon.Camera;
            editViewToggle.AccessibleName = editShowsPreview ? "Show editing controls" : "Show preview";
            editViewToggle.Invalidate();
            LayoutEditBar();
            editHeader.Invalidate();
        }

        private void ShowResetMenu()
        {
            var menu = new ContextMenuStrip();
            var region = CurrentRegion();
            var regionIds = RegionAllParameterIds(region);
            int regionModified = regionIds.Count(id => IsParameterModified(Registry.Get(id)));
            var resetRegion = new ToolStripMenuItem("Reset " + region.Name + " controls (" + regionModified + " changed)") {
                Enabled = regionModified != 0 && editor == EditRefinement };
            resetRegion.Click += (s, e) => {
                var before = Profiles.Clone(geometry);
                foreach (string id in regionIds) Profiles.Set(geometry, id, Registry.Get(id).Neutral);
                SyncGpenFromGeometry();
                RecordAppearanceSnapshot(before, geometry);
                Changed();
                Navigate(page);
            };
            menu.Items.Add(resetRegion);
            var all = new ToolStripMenuItem("Reset all refinement…");
            all.Click += (s, e) => ResetAllRefinement();
            menu.Items.Add(all);
            var makeup = new ToolStripMenuItem("Reset makeup…");
            makeup.Click += (s, e) => ResetCosmetrix();
            menu.Items.Add(makeup);
            if (activeIdentity != null)
            {
                menu.Items.Add(new ToolStripSeparator());
                var revert = new ToolStripMenuItem("Revert to saved “" + activeIdentity.Name + "”") { Enabled = Dirty };
                revert.Click += (s, e) => RevertActiveIdentity();
                menu.Items.Add(revert);
            }
            Ui.StyleMenu(menu);
            menu.Closed += (s, e) => BeginInvoke(new Action(() => { menu.Dispose(); if (!resetButton.IsDisposed) resetButton.Focus(); }));
            menu.Show(resetButton, new Point(0, -menu.PreferredSize.Height - Ui.S(4)));
        }

        private void ShowSaveMenu(Control anchor)
        {
            if (activeIdentity == null) { SaveIdentityAs(); return; }
            var menu = new ContextMenuStrip();
            var update = new ToolStripMenuItem("Update “" + activeIdentity.Name + "”") { Enabled = Dirty };
            update.Click += (s, e) => UpdateActiveIdentity();
            menu.Items.Add(update);
            var saveNew = new ToolStripMenuItem("Save as new identity…");
            saveNew.Click += (s, e) => SaveIdentityAs();
            menu.Items.Add(saveNew);
            Ui.StyleMenu(menu);
            menu.Closed += (s, e) => BeginInvoke(new Action(() => { menu.Dispose(); if (!anchor.IsDisposed) anchor.Focus(); }));
            menu.Show(anchor, new Point(0, -menu.PreferredSize.Height - Ui.S(4)));
        }

        private void SyncGpenFromGeometry()
        {
            object blend;
            if (geometry.TryGetValue("gpen_strength", out blend) && blend != null)
                gpen = (decimal)Convert.ToDouble(blend, CultureInfo.InvariantCulture);
        }

        // ---------------- shared inspector pieces ----------------

        private Label InspectorTitle(string text, string detail)
        {
            var title = new Label { Text = text, Font = Prism.Display, ForeColor = Prism.Text, BackColor = Prism.Panel,
                AutoSize = false, Width = RowWidth, Height = Ui.S(38), UseMnemonic = false, Margin = new Padding(0, Ui.S(4), 0, 0),
                TextAlign = ContentAlignment.MiddleLeft };
            right.Controls.Add(title);
            if (!string.IsNullOrEmpty(detail))
            {
                var note = new Label { Text = detail, Font = Ui.Small, ForeColor = Ui.Muted, BackColor = Prism.Panel, UseMnemonic = false,
                    AutoSize = false, Width = RowWidth, Margin = new Padding(0, 0, 0, Ui.S(10)) };
                note.Height = WrappedTextHeight(detail, Ui.Small, RowWidth, Ui.S(18)) + Ui.S(2);
                right.Controls.Add(note);
            }
            return title;
        }

        private Control ToggleRow(string label, string detail, bool value, Action<bool> change, string accessible)
        {
            var row = new Panel { Width = RowWidth, Height = Ui.S(string.IsNullOrEmpty(detail) ? 46 : 60), BackColor = Prism.Panel,
                Margin = new Padding(0, 0, 0, Ui.S(4)) };
            var text = new Label { Text = label, Font = Ui.Body, ForeColor = Prism.Text, BackColor = Prism.Panel, UseMnemonic = false,
                AutoSize = false, Left = 0, Top = Ui.S(8), Height = Ui.S(22) };
            var sub = new Label { Text = detail ?? "", Font = Ui.Small, ForeColor = Ui.Muted, BackColor = Prism.Panel, UseMnemonic = false,
                AutoSize = false, Left = 0, Top = Ui.S(31), Height = Ui.S(20), AutoEllipsis = true };
            var toggle = new FluxToggle { Checked = value, BackColor = Prism.Panel, AccessibleName = accessible ?? label };
            toggle.Size = new Size(Ui.S(36), Ui.S(20));
            toggle.CheckedChanged += (s, e) => change(toggle.Checked);
            row.Controls.Add(text);
            row.Controls.Add(sub);
            row.Controls.Add(toggle);
            Action arrange = () => {
                toggle.Location = new Point(row.Width - toggle.Width - Ui.S(4), Ui.S(10));
                text.Width = sub.Width = row.Width - toggle.Width - Ui.S(16);
            };
            row.Resize += (s, e) => arrange();
            arrange();
            right.Controls.Add(row);
            return row;
        }

        // ---------------- Face source ----------------

        private List<string> FaceLibraryFiles()
        {
            var files = new List<string>();
            Action<string> scan = folder => {
                if (!Directory.Exists(folder)) return;
                foreach (string pattern in new[] { "*.png", "*.jpg", "*.jpeg", "*.webp", "*.bmp" })
                    try { files.AddRange(Directory.GetFiles(folder, pattern)); } catch (Exception) { }
            };
            scan(IdentityStore.FaceLibraryFolder(root));
            scan(IdentityStore.ImportedFaceFolder(root));
            scan(Path.Combine(root, "assets"));
            scan(Path.Combine(root, "assets", "identities", "genesis"));
            var list = files.Distinct(StringComparer.OrdinalIgnoreCase)
                .Where(f => !Path.GetFileName(f).StartsWith("ff-icon", StringComparison.OrdinalIgnoreCase))
                .OrderBy(f => Path.GetFileName(f), StringComparer.OrdinalIgnoreCase).Take(60).ToList();
            if (!string.IsNullOrEmpty(avatar) && File.Exists(avatar) && !list.Contains(avatar, StringComparer.OrdinalIgnoreCase))
                list.Insert(0, avatar);
            return list;
        }

        private void DrawFaceSourceEditor()
        {
            InspectorTitle("Face source", "The face image FLUXFORM transforms you into. Use only images you have permission to use.");
            bool hasFace = !string.IsNullOrEmpty(avatar) && File.Exists(avatar);
            var current = new PortraitCard { Width = Math.Min(RowWidth, Ui.S(420)), Height = Ui.S(248), Margin = new Padding(0, 0, 0, Ui.S(10)),
                BackColor = Prism.Panel, Active = hasFace, Title = hasFace ? Path.GetFileNameWithoutExtension(avatar) : "No face chosen",
                Badge = hasFace ? (engine != null ? "In use" : "Selected") : "Choose a face to transform",
                BadgeTone = hasFace ? PrismTone.Live : PrismTone.Warning, Initials = "?",
                AccessibleName = hasFace ? "Current face source " + Path.GetFileName(avatar) : "No face source chosen" };
            string facePath = hasFace ? avatar : null;
            current.ImageProvider = size => facePath == null ? null : PortraitThumb(facePath, size);
            current.MenuRequested += (s, e) => ShowFaceMenu(current, facePath);
            right.Controls.Add(current);
            var actions = new FlowLayoutPanel { Width = RowWidth, Height = Ui.S(46), BackColor = Prism.Panel, WrapContents = false,
                Margin = new Padding(0, 0, 0, Ui.S(8)) };
            var choose = new FluxButton { Text = "Choose face image…", Icon = FluxIcon.Avatars, Kind = hasFace ? FluxButtonKind.Secondary : FluxButtonKind.Outline,
                BackColor = Prism.Panel, Width = Ui.S(200), Height = Ui.S(40), TextAlignCenteredWithIcon = true,
                Enabled = !synthetic && !querying, AccessibleName = "Choose face image" };
            choose.Click += (s, e) => ChooseConsentedAvatar();
            hints.SetToolTip(choose, synthetic ? "Unavailable during the demo." : "Import an image into your local face library and use it.");
            actions.Controls.Add(choose);
            right.Controls.Add(actions);

            var files = FaceLibraryFiles();
            var heading = new Label { Text = "Face library  ·  " + files.Count, Font = Ui.Subhead, ForeColor = Prism.Text, BackColor = Prism.Panel,
                AutoSize = false, Width = RowWidth, Height = Ui.S(28), UseMnemonic = false, Margin = new Padding(0, Ui.S(6), 0, Ui.S(4)) };
            right.Controls.Add(heading);
            if (files.Count == 0)
            {
                TextBlock("No face images yet. Choose an image above; it is copied into the local faces folder.", Ui.Muted, 9);
                return;
            }
            var grid = new FlowLayoutPanel { Width = RowWidth, BackColor = Prism.Panel, WrapContents = true,
                FlowDirection = FlowDirection.LeftToRight, Margin = new Padding(0) };
            int minCard = Ui.S(176);
            int columns = Math.Max(1, Math.Min(files.Count, Math.Max(1, RowWidth / minCard)));
            int cardW = (RowWidth - columns * Ui.S(8)) / columns, cardH = cardW * 5 / 4 + Ui.S(48);
            foreach (string file in files)
            {
                string local = file;
                bool active = string.Equals(file, avatar, StringComparison.OrdinalIgnoreCase);
                var card = new PortraitCard { Width = cardW, Height = cardH, Margin = new Padding(0, 0, Ui.S(8), Ui.S(8)),
                    BackColor = Prism.Panel, Title = Path.GetFileNameWithoutExtension(file), Active = active,
                    Badge = active ? "Current" : "", BadgeTone = PrismTone.Live,
                    Initials = Path.GetFileName(file).Substring(0, 1).ToUpperInvariant(),
                    AccessibleName = Path.GetFileNameWithoutExtension(file) + (active ? ", current face" : ", press Enter or click to use") };
                card.ImageProvider = size => PortraitThumb(local, size);
                card.Invoked += (s, e) => { if (!active && !synthetic) ChooseGalleryAvatar(local); };
                card.MenuRequested += (s, e) => ShowFaceMenu(card, local);
                hints.SetToolTip(card, active ? "Current face source." : synthetic ? "Unavailable during the demo." :
                    "Use " + Path.GetFileName(file) + (engine != null ? " — switches live with a blurred hold" : ""));
                grid.Controls.Add(card);
            }
            int rows = (files.Count + columns - 1) / columns;
            grid.Height = rows * (cardH + Ui.S(6));
            right.Controls.Add(grid);
        }

        private void ShowFaceMenu(Control anchor, string path)
        {
            var menu = new ContextMenuStrip();
            if (path != null)
            {
                var use = new ToolStripMenuItem("Use this face") {
                    Enabled = !string.Equals(path, avatar, StringComparison.OrdinalIgnoreCase) && !synthetic };
                use.Click += (s, e) => ChooseGalleryAvatar(path);
                menu.Items.Add(use);
                var remove = new ToolStripMenuItem("Remove from face library…") { Enabled = GalleryIdentityRemovable(path) };
                remove.Click += (s, e) => RemoveGalleryIdentity(path);
                menu.Items.Add(remove);
            }
            var forget = new ToolStripMenuItem("Forget current face") { Enabled = avatar != null && engine == null && !querying };
            forget.Click += (s, e) => { avatar = null; Remember(); Navigate(page); };
            menu.Items.Add(forget);
            var choose = new ToolStripMenuItem("Choose face image…") { Enabled = !synthetic && !querying };
            choose.Click += (s, e) => ChooseConsentedAvatar();
            menu.Items.Add(choose);
            Ui.StyleMenu(menu);
            menu.Closed += (s, e) => BeginInvoke(new Action(() => { menu.Dispose(); if (!anchor.IsDisposed) anchor.Focus(); }));
            var card = anchor as PortraitCard;
            menu.Show(anchor, card != null ? card.MenuAnchor() : new Point(0, anchor.Height));
        }

        // ---------------- Refinement ----------------

        private void DrawRefinementStudio(string focus)
        {
            var region = CurrentRegion();
            bool searching = refinementSearch.Length != 0;

            // Parameter search is one streamlined bar above the region chips —
            // it scopes the whole inspector rather than living at the bottom
            // of every tab.  The All parameters disclosure seats at its right
            // edge because both controls own the full-registry surface.
            var bar = new Panel { Width = RowWidth, Height = Ui.S(52), BackColor = Prism.Panel,
                Margin = new Padding(0, 0, 0, Ui.S(6)) };
            var expand = new FluxButton { Text = "All parameters", Icon = refinementAllOpen ? FluxIcon.ChevronDown : FluxIcon.ChevronRight,
                Kind = FluxButtonKind.Secondary, BackColor = Prism.Panel, Height = Ui.S(36), Width = Ui.S(168),
                AccessibleName = refinementAllOpen ? "Collapse all parameters" : "Expand all parameters (" + Registry.Params.Length + ")" };
            expand.Click += (s, e) => { refinementAllOpen = !refinementAllOpen; Remember(); Navigate("Refinement"); };
            hints.SetToolTip(expand, "Every refinement control with exact entry, favorites, modified filter and per-section resets.");
            var search = new FluxTextBox { Text = refinementSearch, BorderStyle = BorderStyle.None,
                BackColor = Ui.Carbon, ForeColor = Prism.Text, Font = Ui.Body,
                AccessibleName = "Search parameters", CueBanner = "Search parameters" };
            var field = new Panel { BackColor = Prism.Panel };
            field.Paint += (s, e) => {
                var r = new Rectangle(0, 0, field.Width - 1, field.Height - 1);
                using (var path = Ui.Rounded(r, Ui.S(8)))
                {
                    Ui.FillPath(e.Graphics, path, Ui.Carbon);
                    Ui.StrokePath(e.Graphics, path, search.Focused ? Ui.GoldDim : Ui.StructureSoft, 1f);
                }
                FluxIcons.Draw(e.Graphics, FluxIcon.Search,
                    new Rectangle(r.X + Ui.S(10), r.Y + (r.Height - Ui.S(16)) / 2, Ui.S(16), Ui.S(16)), Ui.Muted);
            };
            search.Enter += (s, e) => field.Invalidate();
            search.Leave += (s, e) => field.Invalidate();
            var searchClock = new Timer { Interval = 320 };
            searchClock.Tick += (s, e) => {
                searchClock.Stop();
                if (!search.IsDisposed && refinementSearch == search.Text)
                {
                    if (search.Text.Length != 0) refinementAllOpen = true;
                    restoreRefinementSearchFocus = true;
                    Navigate("Refinement");
                }
            };
            search.TextChanged += (s, e) => { refinementSearch = search.Text; searchClock.Stop(); searchClock.Start(); };
            search.KeyDown += (s, e) => {
                if (e.KeyCode == Keys.Enter) { searchClock.Stop(); refinementAllOpen = true; restoreRefinementSearchFocus = true; Navigate("Refinement"); e.SuppressKeyPress = true; }
                else if (e.KeyCode == Keys.Escape && search.Text.Length != 0) { search.Text = ""; e.SuppressKeyPress = true; }
            };
            bar.Disposed += (s, e) => { searchClock.Stop(); searchClock.Dispose(); };
            hints.SetToolTip(search, "Find any parameter by name, id, group or subsystem. Searching never changes values.");
            field.Controls.Add(search);
            bar.Controls.Add(field);
            bar.Controls.Add(expand);
            Action arrangeBar = () => {
                expand.SetBounds(Math.Max(Ui.S(4), bar.Width - expand.Width - Ui.S(4)), Ui.S(8), expand.Width, Ui.S(36));
                field.SetBounds(Ui.S(4), Ui.S(8), Math.Max(Ui.S(60), expand.Left - Ui.S(10) - Ui.S(4)), Ui.S(36));
                search.SetBounds(Ui.S(34), Math.Max(Ui.S(2), (field.Height - search.Height) / 2),
                    Math.Max(Ui.S(40), field.Width - Ui.S(42)), search.Height);
            };
            bar.Resize += (s, e) => arrangeBar();
            arrangeBar();
            right.Controls.Add(bar);

            if (searching)
            {
                int matches = Registry.Params.Count(p => ParameterMatches(p, refinementSearch));
                string crumb = matches == 0 ?
                    "No parameters match \u201c" + refinementSearch + "\u201d. Searching never changes values." :
                    matches + (matches == 1 ? " result" : " results") + " for \u201c" + refinementSearch +
                    "\u201d across all parameters. Clear the search to return to " + region.Name + ".";
                var crumbRow = new Panel { Width = RowWidth, Height = Ui.S(34), BackColor = Prism.Panel, Margin = new Padding(0, 0, 0, Ui.S(6)) };
                var crumbLabel = new Label { Text = crumb, Font = Ui.Small, ForeColor = matches == 0 ? Ui.Warning : Ui.Muted,
                    BackColor = Prism.Panel, AutoSize = false, UseMnemonic = false, TextAlign = ContentAlignment.MiddleLeft };
                var clear = new FluxButton { Text = "Clear", Kind = FluxButtonKind.Ghost, Icon = FluxIcon.Close,
                    BackColor = Prism.Panel, Height = Ui.S(26), Width = Ui.S(84), AccessibleName = "Clear parameter search" };
                clear.Click += (s2, e2) => { refinementSearch = ""; Navigate("Refinement"); };
                crumbRow.Controls.Add(crumbLabel);
                crumbRow.Controls.Add(clear);
                Action arrangeCrumb = () => {
                    clear.SetBounds(Math.Max(Ui.S(40), crumbRow.Width - clear.Width - Ui.S(2)), Ui.S(4), clear.Width, Ui.S(26));
                    crumbLabel.SetBounds(Ui.S(2), 0, Math.Max(Ui.S(40), clear.Left - Ui.S(8)), crumbRow.Height);
                };
                crumbRow.Resize += (s2, e2) => arrangeCrumb();
                arrangeCrumb();
                right.Controls.Add(crumbRow);
            }

            var chips = new PrismTabs { Style = PrismTabStyle.Chips, Width = RowWidth, Height = Ui.S(44), BackColor = Prism.Panel,
                Margin = new Padding(0, 0, 0, Ui.S(6)), AccessibleName = "Refinement region" };
            chips.SetItems(Regions.Select(r => new PrismTabs.Item { Text = r.Name, Description = r.Detail }).ToArray());
            chips.Height = chips.PreferredHeight(RowWidth);
            chips.SelectedIndex = Array.IndexOf(Regions, region);
            chips.SelectedIndexChanged += (s, e) => {
                refinementRegion = chips.SelectedText;
                Remember();
                Navigate("Refinement");
                FocusRegionChips();
            };
            // Hovering or keyboard-focusing a region identifies it in SPECTRIX.
            Action<int> showRegion = index => {
                if (index < 0) { spectrixHoverCategory = null; SpectrixScheduleResolve(); return; }
                string key = SpectrixRegionCategory(Regions[index]);
                spectrixHoverCategory = key;
                if (spectrixResolveClock != null) spectrixResolveClock.Stop();
                SpectrixResolve();
            };
            chips.ItemHovered += showRegion;
            chips.ItemFocused += showRegion;
            right.Controls.Add(chips);

            if (!searching)
            {
                var allRegionIds = RegionAllParameterIds(region);
                int modified = allRegionIds.Count(id => IsParameterModified(Registry.Get(id)));
                InspectorTitle(region.Name, region.Detail + (modified == 0 ? "" : "  " + modified + " changed from neutral."));
                DrawRegionPresetsAndSwitches(region);
                var grid = new Panel { Width = RowWidth, BackColor = Prism.Panel, Margin = new Padding(0, 0, 0, Ui.S(4)), Tag = "param_grid" };
                foreach (string id in region.Ids)
                {
                    ParamDef p;
                    if (!Registry.TryGet(id, out p)) continue;
                    var control = BuildParamControl(p, Live(p));
                    SpectrixAttachParameter(control, p.Id);
                    grid.Controls.Add(control);
                }
                LayoutParamGrid(grid);
                right.Controls.Add(grid);
                if (region.Name == "Skin" && !refinementAllOpen && focus == null)
                {
                    bool rendered = AddRefinementSection("DERMATRIX Blemish Removal",
                        Registry.ForGroup("Skin", "DERMATRIX Blemish Removal"), null);
                    if (rendered) AddBlemishManualControls();
                }
            }

            // A legacy area route (Appearance/Eyes/Lips/Skin) opens the full
            // list filtered to that area without changing the saved disclosure.
            if (refinementAllOpen || refinementSearch.Length != 0 || focus != null)
                DrawRefinement(refinementFocus);

            ToggleRow("Show anatomy", "Highlights the region a control affects while the camera is off. SPECTRIX stays out of the output.",
                spectrixEnabled, value => { spectrixEnabled = value; Remember(); SpectrixResolve(); }, "Show anatomy");

            if (restoreRefinementSearchFocus)
            {
                restoreRefinementSearchFocus = false;
                BeginInvoke(new Action(() => {
                    if (search.IsDisposed) return;
                    search.Focus();
                    search.SelectionStart = search.TextLength;
                }));
            }
        }

        private void FocusRegionChips()
        {
            foreach (Control control in right.Controls)
                if (control is PrismTabs) { control.Focus(); return; }
        }

        private void DrawRegionPresetsAndSwitches(RegionSpec region)
        {
            if (region.Presets != null && region.Presets.Length != 0)
            {
                foreach (var preset in region.Presets)
                {
                    var localPreset = preset;
                    var targets = SubsystemPresetTargets(localPreset.Group);
                    var targetIds = targets.Select(p => p.Id).OrderBy(x => x, StringComparer.Ordinal).ToArray();
                    string catKey = "preset|" + localPreset.Group;
                    if (targetIds.Length != 0)
                    {
                        spectrixCategories[catKey] = new SpectrixCategoryTarget {
                            Key = catKey, Label = localPreset.Label, ParameterIds = targetIds,
                            Regions = SpectrixCatalog.UnionRegions(targetIds),
                            Accuracy = SpectrixCatalog.AccuracySummary(targetIds) };
                    }
                    var row = new Panel { Width = RowWidth, Height = Ui.S(38), BackColor = Prism.Panel,
                        Margin = new Padding(0, Ui.S(2), 0, Ui.S(3)), Tag = "reflow_row" };
                    int labelW = Ui.S(128);
                    var label = new Label { Text = localPreset.Label, Font = Ui.SmallStrong, ForeColor = Ui.Muted,
                        BackColor = Prism.Panel, AutoSize = false, Left = Ui.S(2), Top = Ui.S(8),
                        Width = labelW, Height = Ui.S(22), UseMnemonic = false, AutoEllipsis = true };
                    var box = new FluxDropdown { Left = labelW + Ui.S(6), Top = Ui.S(4),
                        Width = Math.Max(Ui.S(120), row.Width - labelW - Ui.S(10)),
                        Enabled = !synthetic || targets.Any(p => !p.ReplaceOnly),
                        AccessibleName = localPreset.Label };
                    var names = Registry.PresetNames(localPreset.Group).ToList();
                    string current = DetectSubsystemPreset(localPreset.Group);
                    if (current == "Custom" && !names.Contains("Custom")) names.Insert(0, "Custom");
                    foreach (string item in names) box.Items.Add(item);
                    box.SelectedItem = current;
                    box.SelectionChangeCommitted += (s, e) => ApplySubsystemPreset(localPreset.Group, (string)box.SelectedItem);
                    hints.SetToolTip(box, "Apply a verified " + localPreset.Label + " as one undoable edit.");
                    if (targetIds.Length != 0)
                    {
                        EventHandler enter = (s, e) => {
                            spectrixHoverCategory = catKey;
                            if (spectrixResolveClock != null) spectrixResolveClock.Stop();
                            SpectrixResolve();
                        };
                        EventHandler leave = (s, e) => {
                            if (spectrixHoverCategory == catKey) spectrixHoverCategory = null;
                            SpectrixScheduleResolve();
                        };
                        row.MouseEnter += enter; row.MouseLeave += leave;
                        label.MouseEnter += enter; label.MouseLeave += leave;
                        box.MouseEnter += enter; box.MouseLeave += leave;
                        box.GotFocus += (s, e) => { spectrixFocusCategory = catKey; SpectrixResolve(); };
                        box.LostFocus += (s, e) => { if (spectrixFocusCategory == catKey) spectrixFocusCategory = null; SpectrixScheduleResolve(); };
                    }
                    row.Controls.Add(label);
                    row.Controls.Add(box);
                    row.Resize += (s, e) => box.Width = Math.Max(Ui.S(120), row.Width - labelW - Ui.S(10));
                    right.Controls.Add(row);
                }
            }
            if (region.SwitchIds != null && region.SwitchIds.Length != 0)
            {
                foreach (string switchId in region.SwitchIds)
                {
                    ParamDef p;
                    if (!Registry.TryGet(switchId, out p)) continue;
                    var control = BuildParamControl(p, Live(p));
                    control.Width = RowWidth;
                    control.Tag = "reflow_row";
                    SpectrixAttachParameter(control, p.Id);
                    right.Controls.Add(control);
                }
            }
        }

        // Registers a SPECTRIX category for a region's curated controls so the
        // chip hover/focus shows the union of their mapped anatomy.
        private string SpectrixRegionCategory(RegionSpec region)
        {
            var ids = RegionAllParameterIds(region)
                .OrderBy(x => x, StringComparer.Ordinal).ToArray();
            string key = "region|" + region.Name;
            spectrixCategories[key] = new SpectrixCategoryTarget {
                Key = key, Label = region.Name, ParameterIds = ids,
                Regions = SpectrixCatalog.UnionRegions(ids), Accuracy = SpectrixCatalog.AccuracySummary(ids) };
            return key;
        }

        // ---------------- Makeup ----------------

        private bool makeupCustomizeOpen;

        private void DrawMakeupStudio()
        {
            InspectorTitle("Makeup", "Choose a preset and turn makeup on or off. Customize opens colors, intensity and per-feature controls.");
            right.Controls.Add(MakeCosmetrixHeader());
            bool swap = Profiles.GetBool(geometry, "cosmetrix_identity_swap");
            bool active = Profiles.GetBool(geometry, "cosmetrix_enabled");
            string effective = EffectiveStage("cosmetrix");
            string state = !active ? "Makeup is off. Your preset and colors are kept." :
                engine == null ? "Configured — applied when the camera starts." :
                effective == null ? "Waiting for the engine to confirm makeup." :
                effective == "bypass" ? "Configured, but not applied yet (no tracked face)." :
                effective == "camera-only" ? "Active on your original camera image (camera-only)." : "Active on the transformed face.";
            TextBlock(state, active ? Ui.Cyan : Ui.Muted, 9);
            if (!swap)
                TextBlock("Camera-only makeup is on: face replacement is off and your real camera image is shown. Turn on Identity Swap in Customize › Pipeline to transform again.", Ui.Warning, 8);
            var row = new FlowLayoutPanel { Width = RowWidth, Height = Ui.S(48), BackColor = Prism.Panel, WrapContents = false,
                Margin = new Padding(0, Ui.S(6), 0, Ui.S(4)) };
            var customize = new FluxButton { Text = "Customize", Icon = makeupCustomizeOpen ? FluxIcon.ChevronDown : FluxIcon.ChevronRight,
                Kind = FluxButtonKind.Secondary, BackColor = Prism.Panel, Width = Ui.S(150), Height = Ui.S(40),
                AccessibleName = makeupCustomizeOpen ? "Collapse makeup customization" : "Customize makeup colors and features" };
            customize.Click += (s, e) => { makeupCustomizeOpen = !makeupCustomizeOpen; Navigate("Makeup"); };
            var skin = new FluxButton { Text = "Skin & blemishes", Icon = FluxIcon.Refinement, Kind = FluxButtonKind.Ghost,
                BackColor = Prism.Panel, Width = Ui.S(170), Height = Ui.S(40), AccessibleName = "Open skin and blemish editing" };
            skin.Click += (s, e) => { refinementRegion = "Skin"; Navigate("Refinement"); };
            hints.SetToolTip(skin, "Complexion and DERMATRIX blemish removal live in Refinement › Skin.");
            row.Controls.Add(customize);
            row.Controls.Add(skin);
            right.Controls.Add(row);
            if (makeupCustomizeOpen) DrawMakeup(false);
        }
    }
}
