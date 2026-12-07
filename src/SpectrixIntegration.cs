using System;
using System.Collections.Generic;
using System.Drawing;
using System.Globalization;
using System.Linq;
using System.Windows.Forms;

namespace Fluxform
{
    // SPECTRIX interaction controller: semantic hover/focus routing, priority
    // resolution, offline surface hosting and the application preference.  This
    // partial contains no frame access and sends no engine commands.
    internal sealed partial class Portal
    {
        private sealed class SpectrixCategoryTarget
        {
            public string Key;
            public string Label;
            public string[] ParameterIds;
            public string[] Regions;
            public string Accuracy;
        }

        private bool spectrixEnabled = true;
        private bool spectrixVisualLiveRequested;
        private SpectrixSurface spectrixSurface;
        private Timer spectrixResolveClock;
        private string spectrixHoverParameter;
        private string spectrixFocusParameter;
        private string spectrixAdjustmentParameter;
        private string spectrixHoverCategory;
        private string spectrixFocusCategory;
        private readonly Dictionary<string, SpectrixCategoryTarget> spectrixCategories =
            new Dictionary<string, SpectrixCategoryTarget>(StringComparer.Ordinal);

        private bool SpectrixSuppressed
        {
            get { return spectrixVisualLiveRequested || engine != null; }
        }

        private bool SpectrixViewportActive
        {
            get
            {
                return page == "Refinement" && spectrixEnabled && !SpectrixSuppressed &&
                    spectrixSurface != null && !spectrixSurface.IsDisposed && SpectrixCatalog.Available;
            }
        }

        private void SpectrixUpdateViewportMode()
        {
            if (spectrixSurface == null || spectrixSurface.IsDisposed) return;
            bool active = SpectrixViewportActive;
            spectrixSurface.Visible = active;
            preview.Visible = !active;
            screenshotButton.Enabled = !active;
            previewTitle.Text = active ? "FLUX//SPECTRIX" : "LIVE TRANSFORM";
            previewTitle.ForeColor = active ? Ui.SpectrixCrimson : Ui.Cyan;
            if (active) previewMeta.Text = "canonical anatomy  •  offline inspection";
        }

        private void SpectrixEnsureClock()
        {
            if (spectrixResolveClock != null) return;
            spectrixResolveClock = new Timer { Interval = 42 };
            spectrixResolveClock.Tick += (s, e) => {
                spectrixResolveClock.Stop();
                SpectrixResolve();
            };
        }

        private void SpectrixScheduleResolve()
        {
            if (closing || IsDisposed) return;
            SpectrixEnsureClock();
            spectrixResolveClock.Stop();
            spectrixResolveClock.Start();
        }

        private void SpectrixParameterEnter(string id)
        {
            spectrixHoverParameter = id;
            if (spectrixResolveClock != null) spectrixResolveClock.Stop();
            SpectrixResolve();
        }

        private void SpectrixParameterLeave(string id)
        {
            if (spectrixHoverParameter == id) spectrixHoverParameter = null;
            if (spectrixFocusParameter == id && !SpectrixControlTreeFocused(id)) spectrixFocusParameter = null;
            SpectrixScheduleResolve();
        }

        private bool SpectrixControlTreeFocused(Control control)
        {
            if (control == null || control.IsDisposed) return false;
            if (control.Focused) return true;
            foreach (Control child in control.Controls)
                if (SpectrixControlTreeFocused(child)) return true;
            return false;
        }

        private bool SpectrixControlTreeFocused(string id)
        {
            // Focus leave is deliberately conservative: hover/category state is
            // cheap to restore, and this fallback avoids stale focus ownership
            // after a filtered/search reconstruction.
            Control active = ActiveControl;
            return active != null && active.Focused;
        }

        private void SpectrixAttachParameter(Control control, string id)
        {
            SpectrixAttachParameter(control, id, control as PrecisionControl);
        }

        private void SpectrixAttachParameter(Control control, string id, PrecisionControl precision)
        {
            control.MouseEnter += (s, e) => {
                if (precision != null) precision.SpectrixLinked = true;
                SpectrixParameterEnter(id);
            };
            control.MouseLeave += (s, e) => {
                if (precision != null && spectrixAdjustmentParameter != id) precision.SpectrixLinked = false;
                SpectrixParameterLeave(id);
            };
            control.GotFocus += (s, e) => {
                if (precision != null) precision.SpectrixLinked = true;
                spectrixFocusParameter = id;
                SpectrixResolve();
            };
            control.LostFocus += (s, e) => {
                if (precision != null) precision.SpectrixLinked = false;
                if (spectrixFocusParameter == id) spectrixFocusParameter = null;
                SpectrixScheduleResolve();
            };
            var slider = control as FluxSlider;
            if (slider != null)
            {
                slider.AdjustmentStarted += (s, e) => {
                    spectrixAdjustmentParameter = id;
                    SpectrixResolve();
                };
                slider.AdjustmentEnded += (s, e) => {
                    if (spectrixAdjustmentParameter == id) spectrixAdjustmentParameter = null;
                    SpectrixScheduleResolve();
                };
            }
            foreach (Control child in control.Controls)
                SpectrixAttachParameter(child, id, precision);
        }

        private void SpectrixWireCategory(FluxSection section, string title, IEnumerable<ParamDef> rows)
        {
            var ids = rows.Select(p => p.Id).OrderBy(x => x, StringComparer.Ordinal).ToArray();
            if (ids.Length == 0) return;
            string key = string.Join("|", ids);
            var target = new SpectrixCategoryTarget {
                Key = key,
                Label = title,
                ParameterIds = ids,
                Regions = SpectrixCatalog.UnionRegions(ids),
                Accuracy = SpectrixCatalog.AccuracySummary(ids)
            };
            spectrixCategories[key] = target;
            section.HeaderHoverEntered += (s, e) => {
                spectrixHoverCategory = key;
                if (spectrixResolveClock != null) spectrixResolveClock.Stop();
                SpectrixResolve();
            };
            section.HeaderHoverLeft += (s, e) => {
                if (spectrixHoverCategory == key) spectrixHoverCategory = null;
                SpectrixScheduleResolve();
            };
            // Header keyboard focus intentionally shares category priority so
            // collapsed sections remain inspectable without a pointer.
            section.HeaderFocusEntered += (s, e) => {
                spectrixFocusCategory = key;
                SpectrixResolve();
            };
            section.HeaderFocusLeft += (s, e) => {
                if (spectrixFocusCategory == key) spectrixFocusCategory = null;
                SpectrixScheduleResolve();
            };
        }

        private void SpectrixClearInteraction()
        {
            spectrixHoverParameter = spectrixFocusParameter = spectrixAdjustmentParameter = null;
            spectrixHoverCategory = spectrixFocusCategory = null;
            spectrixCategories.Clear();
            if (spectrixResolveClock != null) spectrixResolveClock.Stop();
        }

        private SpectrixInfluence SpectrixActiveParameterInfluence(out string parameterId)
        {
            parameterId = spectrixAdjustmentParameter ?? spectrixHoverParameter ?? spectrixFocusParameter;
            return parameterId == null ? null : SpectrixCatalog.For(parameterId);
        }

        private void SpectrixShowParameter(string id)
        {
            var influence = SpectrixCatalog.For(id);
            if (influence == null || spectrixSurface == null) return;
            ParamDef definition;
            string label = Registry.TryGet(id, out definition) ? definition.Label : id;
            spectrixSurface.Show(false, id, label, influence.Explanation,
                influence.Classification, influence.Accuracy, influence.Regions);
        }

        private void SpectrixShowCategory(string key)
        {
            SpectrixCategoryTarget target;
            if (!spectrixCategories.TryGetValue(key, out target) || spectrixSurface == null) return;
            int spatial = target.ParameterIds.Select(SpectrixCatalog.For).Count(x => x != null && x.Regions.Length != 0);
            string explanation = "Combined canonical influence of " + target.ParameterIds.Length + " controls in " + target.Label +
                ". " + spatial + " have localized or facial geometry; filtering never redefines category membership.";
            spectrixSurface.Show(true, key, target.Label, explanation,
                "regional geometry", target.Accuracy, target.Regions);
        }

        private void SpectrixResolve()
        {
            if (spectrixSurface == null || spectrixSurface.IsDisposed) return;
            SpectrixUpdateViewportMode();
            bool suppressed = SpectrixSuppressed;
            spectrixSurface.SetSuspended(suppressed);
            if (suppressed) return;
            if (!spectrixEnabled)
            {
                spectrixSurface.SetPreferenceDisabled();
                return;
            }
            if (!SpectrixCatalog.Available)
            {
                spectrixSurface.SetUnavailable("SPECTRIX influence registry failed validation: " + SpectrixCatalog.LoadError);
                return;
            }
            // Deterministic directive priority: active adjustment, hovered
            // parameter, hovered category, keyboard-focused parameter, neutral.
            // Category keyboard focus shares the category tier so collapsed
            // sections remain inspectable without a pointer.
            if (spectrixAdjustmentParameter != null && SpectrixCatalog.For(spectrixAdjustmentParameter) != null)
            {
                SpectrixShowParameter(spectrixAdjustmentParameter);
                return;
            }
            if (spectrixHoverParameter != null && SpectrixCatalog.For(spectrixHoverParameter) != null)
            {
                SpectrixShowParameter(spectrixHoverParameter);
                return;
            }
            string category = spectrixHoverCategory ?? spectrixFocusCategory;
            if (category != null && spectrixCategories.ContainsKey(category))
            {
                SpectrixShowCategory(category);
                return;
            }
            if (spectrixFocusParameter != null && SpectrixCatalog.For(spectrixFocusParameter) != null)
            {
                SpectrixShowParameter(spectrixFocusParameter);
                return;
            }
            spectrixSurface.ClearInfluence();
        }

        private void SpectrixEndLiveRequest()
        {
            spectrixVisualLiveRequested = false;
            SpectrixClearInteraction();
            SpectrixResolve();
        }

        private void DrawSpectrixPreference()
        {
            var panel = new Panel { Width = Math.Max(250, RowWidth - 4), Height = 58,
                Margin = new Padding(0, 0, 0, 7), BackColor = Ui.Obsidian };
            var label = new Label { Text = "SPECTRIX — Anatomical Awareness", Left = 1, Top = 8,
                Width = panel.Width - 58, Height = 21, Font = Ui.Subhead, ForeColor = Ui.Spectral,
                UseMnemonic = false, AutoEllipsis = true, BackColor = Ui.Obsidian };
            var detail = new Label { Text = "Offline inspection only — never live output.", Left = 1, Top = 30,
                Width = panel.Width - 58, Height = 18, Font = Ui.Small, ForeColor = Ui.Muted,
                UseMnemonic = false, AutoEllipsis = true, BackColor = Ui.Obsidian };
            var toggle = new FluxToggle { Left = panel.Width - 43, Top = 14, Checked = spectrixEnabled,
                AccessibleName = "SPECTRIX anatomical awareness" };
            hints.SetToolTip(toggle, "Hover a refinement control to see its anatomical influence. SPECTRIX is available while offline and never appears in live output.");
            toggle.CheckedChanged += (s, e) => {
                spectrixEnabled = toggle.Checked;
                Remember();
                SpectrixResolve();
            };
            panel.Controls.Add(label);
            panel.Controls.Add(detail);
            panel.Controls.Add(toggle);
            panel.Resize += (s, e) => {
                label.Width = detail.Width = panel.Width - 58;
                toggle.Left = panel.Width - 43;
            };
            right.Controls.Add(panel);
        }

        private bool IsRefinementWorkspace(string name)
        {
            return name == "Refinement";
        }

    }
}
