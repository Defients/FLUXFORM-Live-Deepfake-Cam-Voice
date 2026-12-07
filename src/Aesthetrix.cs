using System;
using System.Collections.Generic;
using System.Drawing;
using System.Globalization;
using System.Linq;
using System.Windows.Forms;

namespace Fluxform
{
    internal sealed partial class Portal
    {
        // Shared CORRUPTURE control builders. Every setter writes through the
        // registry so UI values always land in their declared domain.
        private void ParamChanged(string key, object value)
        {
            object before = Profiles.Get(geometry, key);
            object coerced = Registry.Get(key).Coerce(value);
            RecordAppearanceEdit(key, before, coerced);
            Profiles.Set(geometry, key, coerced);
            if (key == "gpen_strength")
                gpen = (decimal)Convert.ToDouble(coerced, System.Globalization.CultureInfo.InvariantCulture);
            Changed();
            if (key.StartsWith("complexion_blemish", StringComparison.Ordinal) || key == "cosmetrix_enabled")
                UpdateBlemishControlState();
        }

        private bool Live(ParamDef p)
        {
            return !(synthetic && engine != null && p.ReplaceOnly);
        }

        // GPEN-256 blend — shared live state between Skin and Performance.
        private void DrawGpenBlend()
        {
            var control = new PrecisionControl("gpen_strength", "GPEN-256 blend (%)",
                0, 100, (double)gpen, 70, 2,
                "Restoration blend. Hot-reloads live without an engine restart; routes through the same debounced revision path as appearance edits.") {
                Width = Math.Max(240, RowWidth - 12) };
            control.SetControlEnabled(!synthetic);
            control.ValueCommitted += (key, number) => {
                decimal value = (decimal)number;
                gpen = value;
                geometry["gpen_strength"] = (double)value;
                Remember();
                Title();
                if (engine != null)
                {
                    applyBarrier = applyBarrier || synthetic || strictApplyBlackout;
                    applyClock.Stop();
                    applyClock.Start();
                }
            };
            right.Controls.Add(control);
        }

        // ---------------- Effective Configuration Inspector ----------------

        private Form inspector, diagForm;

        private string InspectorValue(Dictionary<string, object> map, string key)
        {
            object value;
            return map != null && map.TryGetValue(key, out value) && value != null
                ? Convert.ToString(value, CultureInfo.InvariantCulture) : "—";
        }

        private string RenderEffectiveConfig()
        {
            var lines = new List<string>();
            lines.Add("FLUXFORM HEARTLINK  •  effective configuration");
            lines.Add("");
            if (engine == null)
            {
                lines.Add("No live engine. Start the camera or the synthetic demo.");
                lines.Add("");
                lines.Add("Restart-required parameters:");
                lines.Add("  Resolution  " + width + " × " + height);
                lines.Add("  Frame rate  " + fps + " FPS");
                lines.Add("  Scheduler   " + schedulerProfile + "  (" + schedulerPriority +
                          " / " + schedulerAffinity + ")");
                lines.Add("  Compositor  " + compositorMode);
            }
            else
            {
                var applied = metrics != null
                    ? metrics["effective_config"] as Dictionary<string, object> : null;
                var acked = engine.LastEffectiveConfig;
                var effective = applied ?? acked;
                lines.Add("Requested revision        " + engine.RequestedRevision);
                lines.Add("Applied revision          " + engine.AppliedRevision +
                          (applied != null ? "  (telemetry " + InspectorValue(applied, "applied_revision") + ")" : ""));
                lines.Add("Avatar generation         expected " + engine.ExpectedAvatarGeneration +
                          "  applied " + engine.AppliedAvatarGeneration);
                lines.Add("Pending apply             " + (applying ? "barrier" : "none (soft)"));
                lines.Add("Last reset kind           " + (engine.LastResetKind ?? "—"));
                lines.Add("Last rejected command     " + (engine.LastRejectedCommand ?? "—"));
                lines.Add("");
                if (effective == null)
                {
                    lines.Add("Waiting for the first effective configuration snapshot…");
                }
                else
                {
                    var stages = effective["stages"] as Dictionary<string, object>;
                    var values = effective["values"] as Dictionary<string, object>;
                    lines.Add("STAGES");
                    if (stages != null)
                        foreach (var pair in stages)
                        {
                            if (pair.Key == "deferred_stages") continue;
                            lines.Add("  " + pair.Key.PadRight(22) + InspectorValue(stages, pair.Key));
                        }
                    lines.Add("");
                    lines.Add("APPLIED VALUES (non-neutral + key scalars, UI units)");
                    if (values != null)
                    {
                        foreach (var pair in values)
                        {
                            object requested;
                            geometry.TryGetValue(pair.Key, out requested);
                            string requestText = requested == null ? "—" :
                                Convert.ToString(requested, CultureInfo.InvariantCulture);
                            string appliedText = Convert.ToString(pair.Value, CultureInfo.InvariantCulture);
                            lines.Add("  " + pair.Key.PadRight(28) +
                                "req " + requestText.PadRight(10) + "applied " + appliedText);
                        }
                    }
                    lines.Add("");
                    lines.Add("Restart-required parameters:");
                    lines.Add("  Resolution  " + width + " × " + height);
                    lines.Add("  Frame rate  " + fps + " FPS");
                    lines.Add("  Scheduler   " + schedulerProfile + "  (" + schedulerPriority +
                              " / " + schedulerAffinity + ")");
                    lines.Add("  Compositor  " + compositorMode);
                    if (stages != null && stages["deferred_stages"] is object[])
                    {
                        lines.Add("");
                        lines.Add("Deferred stages:");
                        foreach (var stage in (object[])stages["deferred_stages"])
                            lines.Add("  " + stage);
                    }
                }
            }
            return string.Join("\r\n", lines);
        }

        private void OpenEffectiveConfigInspector()
        {
            if (inspector != null && !inspector.IsDisposed) { inspector.Activate(); return; }
            var form = new Form { Text = "FLUXFORM  /  EFFECTIVE CONFIG", Width = 720, Height = 620,
                BackColor = Theme.Obsidian, ForeColor = Theme.Ivory, StartPosition = FormStartPosition.CenterScreen,
                Font = new Font("Segoe UI", 9) };
            BrandAssets.Apply(form);
            var text = new TextBox { Multiline = true, ReadOnly = true, Dock = DockStyle.Fill,
                ScrollBars = ScrollBars.Vertical, BackColor = Theme.Glass, ForeColor = Theme.Ivory,
                Font = new Font("Consolas", 9), BorderStyle = BorderStyle.None,
                Text = RenderEffectiveConfig() };
            var clock = new Timer { Interval = 1000 };
            clock.Tick += (s, e) => text.Text = RenderEffectiveConfig();
            form.Controls.Add(text);
            form.FormClosed += (s, e) => { clock.Stop(); clock.Dispose(); if (inspector == form) inspector = null; };
            inspector = form;
            clock.Start();
            form.Show(this);
        }
    }
}
