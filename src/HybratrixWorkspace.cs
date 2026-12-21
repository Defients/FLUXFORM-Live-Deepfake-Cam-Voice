using System;
using System.Collections.Generic;
using System.Drawing;
using System.Globalization;
using System.Linq;
using System.Windows.Forms;

namespace Fluxform
{
    // Software lighting edits the finished frame. Camera hardware actions
    // below it always target the selected physical device separately.
    internal sealed partial class Portal
    {
        private const string EditHybratrix = "HYBRATRIX";
        private const string HybratrixPresetGroup = "hybratrix";
        private static readonly string[] HybratrixAxes = { "hybratrix_brightness", "hybratrix_warmth", "hybratrix_contrast", "hybratrix_face_harmony", "hybratrix_natural_detail" };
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
                HybratrixNeutral() ? "Enabled, no visible light" : "Lighting and skin";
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
            SetStatus(held ? "Comparing without lighting" : "lighting restored", false);
        }

        private void RefreshLightingCompare()
        {
            if (hybratrixCompare == null || hybratrixCompare.IsDisposed) return;
            hybratrixCompare.Text = engine == null ? "Start camera to compare" : "Hold to compare";
            hybratrixCompare.Enabled = engine != null && !synthetic && !HybratrixNeutral() && HybratrixEnabled();
        }

        private void DrawHybratrixStudio()
        {
            hybratrixAdjusting = false;
            hybratrixRedrawPending = false;
            var status = LookHeading("Lighting", FluxIcon.Sun, masterId: "hybratrix_lighting_enabled");
            hints.SetToolTip(status, "Software lighting leaves camera settings unchanged. Bypass keeps your values.");
            var presets = new List<FluxButton>();
            string[] names = Registry.PresetNames(HybratrixPresetGroup);
            foreach (string name in names)
            {
                string preset = name;
                var button = new FluxButton { Text = preset, Kind = FluxButtonKind.Secondary, BackColor = Prism.Panel,
                    AccessibleName = "Apply " + preset + " lighting preset" };
                button.Click += (s, e) => ApplySubsystemPreset(HybratrixPresetGroup, preset);
                hints.SetToolTip(button, "Apply " + preset + " as one undoable edit.");
                presets.Add(button);
            }
            if (presets.Count != 0) LookActions(presets.ToArray());
            foreach (string id in HybratrixAxes)
            {
                if (id == "hybratrix_face_harmony")
                    LookHeading("Skin", FluxIcon.Person, "Tracked replacement only");
                right.Controls.Add(BuildParamControl(Registry.Get(id), true));
            }

            hybratrixCompare = new FluxButton { Icon = FluxIcon.Split, Kind = FluxButtonKind.Secondary,
                BackColor = Prism.Panel, Width = RowWidth, Height = Ui.S(44), TextAlignCenteredWithIcon = true,
                TabStop = true, AccessibleName = "Hold to compare without lighting" };
            Action refresh = () => {
                status.Text = HybratrixValue();
                status.ForeColor = HybratrixEnabled() && !HybratrixNeutral() ? Ui.GoldDim : Ui.Muted;
                RefreshLightingCompare();
            };
            ObserveLookEdits(status, refresh);
            refresh();
            hybratrixCompare.MouseDown += (s, e) => { if (e.Button == MouseButtons.Left) SetHybratrixCompare(true); };
            hybratrixCompare.MouseUp += (s, e) => SetHybratrixCompare(false);
            hybratrixCompare.LostFocus += (s, e) => SetHybratrixCompare(false);
            hybratrixCompare.KeyDown += (s, e) => {
                if ((e.KeyCode == Keys.Space || e.KeyCode == Keys.Enter) && !e.Alt) { SetHybratrixCompare(true); e.SuppressKeyPress = true; }
            };
            hybratrixCompare.KeyUp += (s, e) => {
                if (e.KeyCode == Keys.Space || e.KeyCode == Keys.Enter) SetHybratrixCompare(false);
            };
            hints.SetToolTip(hybratrixCompare, "With the camera running, hold to hide lighting. Release or move focus to restore it.");
            right.Controls.Add(hybratrixCompare);
            LookHeading("Camera hardware", FluxIcon.Camera);
            DrawHybratrixCamera();
        }
    }
}
