using System;
using System.Collections.Generic;
using System.Drawing;
using System.Globalization;
using System.Linq;
using System.Windows.Forms;

namespace Fluxform
{
    // FLUX//HYBRATRIX — the fourth Your look module.  This step delivers the
    // software lighting surface: a full-frame treatment of the finished image
    // with its own bypass and a momentary Compare.  Camera hardware controls
    // are a separate plane and are not offered here yet.
    internal sealed partial class Portal
    {
        private const string EditHybratrix = "HYBRATRIX";
        private const string HybratrixPresetGroup = "hybratrix";
        private static readonly string[] HybratrixAxes = { "hybratrix_brightness", "hybratrix_warmth", "hybratrix_contrast" };
        private LookPillar hybratrixRow;
        private FluxButton hybratrixCompare;

        private static ParamDef[] HybratrixTargets()
        {
            return Registry.Subsystem("hybratrix").Select(Registry.Get).ToArray();
        }

        private bool HybratrixEnabled()
        {
            return Profiles.GetBool(geometry, "hybratrix_lighting_enabled");
        }

        private bool HybratrixNeutral()
        {
            return HybratrixAxes.All(id => Profiles.GetInt(geometry, id) == 0);
        }

        // Plain-language state for the Studio row and editor header.
        private string HybratrixValue()
        {
            if (!HybratrixEnabled()) return "Bypassed";
            if (HybratrixNeutral()) return "Neutral";
            string preset = DetectSubsystemPreset(HybratrixPresetGroup);
            int strength = HybratrixAxes.Max(id => Math.Abs(Profiles.GetInt(geometry, id)));
            return (preset == "Custom" ? "Custom" : preset) + " · " + strength.ToString(CultureInfo.InvariantCulture) + "%";
        }

        private void HybratrixRefreshRow()
        {
            if (hybratrixRow == null) return;
            bool enabled = HybratrixEnabled();
            bool neutral = !enabled || HybratrixNeutral();
            string value = !enabled ? "Off" : HybratrixNeutral() ? "On · neutral" : HybratrixValue();
            string detail = !enabled ? "Values retained" :
                HybratrixNeutral() ? "Enabled, no visible light" : "Lighting · whole frame";
            hybratrixRow.SetContent("Lighting", value, detail,
                neutral ? Ui.Muted : Ui.Cyan, Ui.Faint, enabled && !HybratrixNeutral());
            hybratrixRow.Selected = editor == EditHybratrix;
            updatingLookToggles = true;
            hybratrixRow.Toggle.Checked = HybratrixEnabled();
            updatingLookToggles = false;
            hybratrixRow.Invalidate();
        }

        // Momentary Compare: while held, the engine bypasses only HYBRATRIX
        // lighting.  Face transformation, refinement and makeup are untouched.
        private void SetHybratrixCompare(bool held)
        {
            if (engine == null || synthetic) return;
            engine.Apply(geometry, false, null, null, false, null, held);
            SetStatus(held ? "Comparing without HYBRATRIX lighting" : "HYBRATRIX lighting restored", false);
        }

        private void DrawHybratrixStudio()
        {
            hybratrixAdjusting = false;
            hybratrixRedrawPending = false;
            InspectorTitle("Lighting", "HYBRATRIX shapes the finished frame in software. Hardware controls change the physical camera and are separate.");
            TextBlock("Physical camera", Ui.Muted, 8);
            DrawHybratrixCamera();
            TextBlock("Software lighting", Ui.Muted, 8);
            bool on = HybratrixEnabled();
            string state = !on ? "Bypassed. Your values are kept and nothing is processed." :
                HybratrixNeutral() ? "Neutral. Nothing is processed, so there is no processing cost." :
                "Active on the whole frame: " + HybratrixValue() + ".";
            TextBlock(state, on && !HybratrixNeutral() ? Ui.Cyan : Ui.Muted, 9);
            TextBlock("Scope: the entire finished frame, including the background. Your camera's own settings are not changed here.", Ui.Muted, 8);

            var presets = new FlowLayoutPanel { Width = RowWidth, Height = Ui.S(48), BackColor = Prism.Panel, WrapContents = false,
                Margin = new Padding(0, Ui.S(6), 0, Ui.S(4)) };
            string[] names = Registry.PresetNames(HybratrixPresetGroup);
            int presetWidth = Math.Max(Ui.S(84), (RowWidth - Ui.S(8) * Math.Max(0, names.Length - 1)) / Math.Max(1, names.Length));
            foreach (string name in names)
            {
                string preset = name;
                var button = new FluxButton { Text = preset, Kind = FluxButtonKind.Secondary, BackColor = Prism.Panel,
                    Width = presetWidth, Height = Ui.S(40), Margin = new Padding(0, 0, Ui.S(8), 0),
                    AccessibleName = "Apply " + preset + " lighting preset" };
                button.Click += (s, e) => ApplySubsystemPreset(HybratrixPresetGroup, preset);
                hints.SetToolTip(button, "Apply " + preset + " as one undoable edit.");
                presets.Controls.Add(button);
            }
            right.Controls.Add(presets);

            right.Controls.Add(BuildParamControl(Registry.Get("hybratrix_lighting_enabled"), true));
            foreach (string id in HybratrixAxes)
                right.Controls.Add(BuildParamControl(Registry.Get(id), true));

            hybratrixCompare = new FluxButton { Text = "Hold to compare", Icon = FluxIcon.Search, Kind = FluxButtonKind.Secondary,
                BackColor = Prism.Panel, Width = RowWidth, Height = Ui.S(44), TextAlignCenteredWithIcon = true,
                TabStop = true, AccessibleName = "Hold to compare without HYBRATRIX lighting" };
            hybratrixCompare.Enabled = engine != null && !synthetic && !HybratrixNeutral() && on;
            hybratrixCompare.MouseDown += (s, e) => { if (e.Button == MouseButtons.Left) SetHybratrixCompare(true); };
            hybratrixCompare.MouseUp += (s, e) => SetHybratrixCompare(false);
            hybratrixCompare.LostFocus += (s, e) => SetHybratrixCompare(false);
            hybratrixCompare.KeyDown += (s, e) => {
                if ((e.KeyCode == Keys.Space || e.KeyCode == Keys.Enter) && !e.Alt) { SetHybratrixCompare(true); e.SuppressKeyPress = true; }
            };
            hybratrixCompare.KeyUp += (s, e) => {
                if (e.KeyCode == Keys.Space || e.KeyCode == Keys.Enter) SetHybratrixCompare(false);
            };
            hints.SetToolTip(hybratrixCompare, "Hold to see the frame without HYBRATRIX lighting. Release or move focus away to restore it. Needs a running camera.");
            right.Controls.Add(hybratrixCompare);
            TextBlock(engine == null ? "Start the camera to compare." : "Hold Space or Enter, or the button, to compare. Releasing restores your treatment.", Ui.Muted, 8);
        }
    }
}
