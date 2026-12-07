using System;
using System.Collections.Generic;
using System.Globalization;
using System.Linq;
using System.Windows.Forms;

namespace Fluxform
{
    // FLUX//HYBRATRIX AutoTUNE: a user-triggered, one-shot calibration.  The
    // analysis samples the physical camera's own input through the control helper,
    // so it never reads a processed virtual feed.  Analysis itself writes nothing.
    // A proposal becomes a hardware change only through Try adjustment, which
    // snapshots the current value and automatic mode first and keeps the change
    // until the user chooses Keep or Revert.
    internal sealed partial class Portal
    {
        private const double AutotuneSeconds = 3.0;
        private bool autotuneBusy;
        private string autotuneOp;
        private Dictionary<string, object> autotuneResult;
        private string autotuneNote;
        private AutotuneTrial autotuneTrial;

        private sealed class AutotuneTrial
        {
            public string Property, Reason, Stage, Write, Outcome;
            public int PreviousValue;
            public bool PreviousAuto;
            public long Requested;
            public bool RequestedAuto;
            public Dictionary<string, object> Before, After;
        }

        private static double AutotuneNumber(object value) { return Convert.ToDouble(value, CultureInfo.InvariantCulture); }
        private static string AutotuneText(object value) { return Convert.ToString(value, CultureInfo.InvariantCulture); }
        private static Dictionary<string, object> AutotuneDict(object value) { return (Dictionary<string, object>)value; }
        private static string Percent(double fraction) { return (fraction * 100).ToString("0.0", CultureInfo.InvariantCulture) + "%"; }

        private void ClearAutotune()
        {
            autotuneBusy = false;
            autotuneOp = null;
            autotuneResult = null;
            autotuneTrial = null;
        }

        private void HybratrixAnalyze()
        {
            if (hardware == null || hardwareCaps == null || autotuneBusy || autotuneTrial != null) return;
            autotuneBusy = true;
            autotuneResult = null;
            autotuneNote = "Analyzing about " + AutotuneSeconds.ToString("0", CultureInfo.InvariantCulture) +
                " seconds of the physical camera's own input. Analysis does not write to the camera.";
            autotuneOp = hardware.Submit("autotune", new Dictionary<string, object> { { "seconds", AutotuneSeconds } });
            if (autotuneOp == null) { autotuneBusy = false; autotuneNote = "The control helper stopped. Read the controls again."; CloseHardware(); }
            RedrawHybratrix();
        }

        private void HandleAutotune(Dictionary<string, object> body)
        {
            autotuneBusy = false;
            string status = AutotuneText(body["status"]);
            if (autotuneTrial != null && autotuneTrial.Stage == "sampling")
            {
                CompleteTrialSample(body, status);
                return;
            }
            if (status != "ok")
            {
                autotuneResult = null;
                autotuneNote = AutotuneFailure(status, body);
                return;
            }
            autotuneResult = body;
            autotuneNote = null;
        }

        // Capture-start failures mean another application probably owns the input;
        // say so rather than surfacing a driver code.
        private static string AutotuneFailure(string status, Dictionary<string, object> body)
        {
            string reason = body.ContainsKey("reason") ? AutotuneText(body["reason"]) : status;
            if (status == "cancelled") return "Analysis was cancelled. Nothing was written.";
            if (status == "inconclusive") return "Analysis was inconclusive: " + reason + ". Nothing was written.";
            if (reason.IndexOf("Run failed", StringComparison.Ordinal) >= 0 ||
                reason.IndexOf("ReadSample", StringComparison.Ordinal) >= 0 ||
                reason.IndexOf("BindToObject", StringComparison.Ordinal) >= 0)
                return "The camera could not start capturing. Another application, such as Camo or Snap Camera, may own the physical input. Close it and analyze again. Nothing was written.";
            return "Analysis could not run: " + reason + ". Nothing was written.";
        }

        private void HybratrixTry(Dictionary<string, object> proposal)
        {
            if (autotuneResult == null || hardware == null || autotuneTrial != null || hardwareCaps == null) return;
            string property = AutotuneText(proposal["property"]);
            Dictionary<string, object> current;
            if (!hardwareCaps.TryGetValue(property, out current)) return;
            HybratrixFlushWrites();
            autotuneTrial = new AutotuneTrial {
                Property = property, Reason = AutotuneText(proposal["reason"]), Stage = "writing",
                PreviousValue = (int)AutotuneNumber(current["value"]),
                PreviousAuto = current.ContainsKey("auto_active") && (bool)current["auto_active"],
                Requested = (long)AutotuneNumber(proposal["value"]),
                RequestedAuto = (bool)proposal["auto"],
                Before = autotuneResult };
            var write = new Dictionary<string, object> { { "value", autotuneTrial.Requested }, { "auto", autotuneTrial.RequestedAuto } };
            autotuneNote = "Trying " + PropertyLabel(property) + " once. Keep or revert when the measurement appears.";
            HybratrixSubmit("set", new Dictionary<string, object> { { "writes", new Dictionary<string, object> { { property, write } } } });
        }

        // Called when the single trial write has been answered.
        private void HandleTrialWrite(Dictionary<string, object> body, string status)
        {
            if (status != "ok")
            {
                autotuneTrial = null;
                autotuneNote = "Not applied: " + (body.ContainsKey("reason") ? AutotuneText(body["reason"]) : status) + ". Nothing changed.";
                hardware.Submit("enumerate", null);
                RedrawHybratrix();
                return;
            }
            autotuneTrial.Write = SummarizeTrialWrite(body["results"]);
            autotuneTrial.Stage = "sampling";
            autotuneBusy = true;
            hardware.Submit("enumerate", null);
            autotuneOp = hardware.Submit("autotune", new Dictionary<string, object> { { "seconds", AutotuneSeconds } });
            autotuneNote = autotuneTrial.Write + " Measuring the result…";
            RedrawHybratrix();
        }

        private static string SummarizeTrialWrite(object results)
        {
            foreach (var item in (System.Collections.IEnumerable)results)
            {
                var row = AutotuneDict(item);
                string status = AutotuneText(row["status"]);
                string label = PropertyLabel(AutotuneText(row["property"]));
                if (status == "confirmed") return label + " confirmed at " + AutotuneText(row["readback"]) + ".";
                if (status == "clamped") return label + " clamped: the driver reports " + AutotuneText(row["readback"]) +
                    " after requesting " + AutotuneText(row["requested"]) + ".";
                return label + " was not applied: " + (row.ContainsKey("reason") ? AutotuneText(row["reason"]) : status) + ".";
            }
            return "No change was reported.";
        }

        private void CompleteTrialSample(Dictionary<string, object> body, string status)
        {
            var trial = autotuneTrial;
            trial.Stage = "decision";
            if (status != "ok")
            {
                trial.After = null;
                trial.Outcome = "The result could not be measured (" + AutotuneFailure(status, body) +
                    " You can keep the change or revert it.";
                autotuneNote = trial.Outcome;
                return;
            }
            trial.After = body;
            trial.Outcome = CompareTrial(trial.Before, body);
            autotuneNote = trial.Write + " " + trial.Outcome;
        }

        // Plain-language before/after.  Improvement means fewer clipped or crushed
        // pixels in the analyzed window; frame delivery is reported separately.
        private static string CompareTrial(Dictionary<string, object> before, Dictionary<string, object> after)
        {
            var b = AutotuneDict(before["statistics"]);
            var a = AutotuneDict(after["statistics"]);
            double clipB = AutotuneNumber(b["clip_fraction_max"]), clipA = AutotuneNumber(a["clip_fraction_max"]);
            double crushB = AutotuneNumber(b["crush_fraction_max"]), crushA = AutotuneNumber(a["crush_fraction_max"]);
            double fpsB = AutotuneNumber(AutotuneDict(before["cadence"])["delivered_fps"]);
            double fpsA = AutotuneNumber(AutotuneDict(after["cadence"])["delivered_fps"]);
            bool improved = clipA < clipB - .005 || crushA < crushB - .005;
            string verdict = !improved
                ? "No measurable improvement in the analyzed frames. Revert is suggested."
                : fpsA < fpsB * .9
                    ? "Brightness improved, but frame delivery fell by more than 10%. Keep only if that trade is acceptable."
                    : "Improved without a material frame-rate cost.";
            return verdict + " Highlight clipping " + Percent(clipB) + " → " + Percent(clipA) +
                ", shadow crush " + Percent(crushB) + " → " + Percent(crushA) +
                ", delivered " + fpsB.ToString("0.0", CultureInfo.InvariantCulture) + " → " +
                fpsA.ToString("0.0", CultureInfo.InvariantCulture) + " fps.";
        }

        private void HybratrixKeep()
        {
            if (autotuneTrial == null || autotuneTrial.Stage != "decision") return;
            autotuneNote = "Kept " + PropertyLabel(autotuneTrial.Property) + ". " + autotuneTrial.Write;
            autotuneResult = autotuneTrial.After ?? autotuneResult;
            autotuneTrial = null;
            RedrawHybratrix();
        }

        private void HybratrixRevert()
        {
            if (autotuneTrial == null || autotuneTrial.Stage != "decision") return;
            autotuneTrial.Stage = "reverting";
            var state = new Dictionary<string, object> { { "value", autotuneTrial.PreviousValue },
                { "flags", autotuneTrial.PreviousAuto ? 1 : 2 } };
            autotuneNote = "Reverting " + PropertyLabel(autotuneTrial.Property) + " to its previous setting…";
            HybratrixSubmit("restore", new Dictionary<string, object> {
                { "snapshot", new Dictionary<string, object> { { autotuneTrial.Property, state } } } });
        }

        private void HandleTrialRevert(Dictionary<string, object> body, string status)
        {
            string property = autotuneTrial.Property;
            autotuneTrial = null;
            autotuneResult = null;
            autotuneNote = status == "ok"
                ? "Reverted " + PropertyLabel(property) + ". " + SummarizeTrialWrite(body["results"])
                : "The revert was not confirmed: " + (body.ContainsKey("reason") ? AutotuneText(body["reason"]) : status) +
                  ". Read the controls to check the value.";
            hardware.Submit("enumerate", null);
            RedrawHybratrix();
        }

        // Before a device is released, put back an unconfirmed trial change and
        // wait briefly for the helper to answer.  Returns the outcome text.
        private string RevertTrialBeforeRelease()
        {
            if (autotuneTrial == null || hardware == null) return null;
            if (autotuneTrial.Stage == "writing" || autotuneTrial.Stage == "sampling" || autotuneTrial.Stage == "decision")
            {
                var state = new Dictionary<string, object> { { "value", autotuneTrial.PreviousValue },
                    { "flags", autotuneTrial.PreviousAuto ? 1 : 2 } };
                string id = hardware.Submit("restore", new Dictionary<string, object> {
                    { "snapshot", new Dictionary<string, object> { { autotuneTrial.Property, state } } } });
                if (id != null && hardware.WaitFor(id, 4000))
                    return "Reverted " + PropertyLabel(autotuneTrial.Property) + " before the camera was released.";
                return "Could not confirm the revert of " + PropertyLabel(autotuneTrial.Property) +
                    " before the camera was released. Read the camera controls to check its value.";
            }
            return null;
        }

        private void DrawAutotune(CameraChoice target)
        {
            TextBlock("AUTOTUNE — one-shot calibration", Ui.Muted, 8);
            var analyze = new FluxButton {
                Text = autotuneBusy ? "Analyzing…" : "Analyze camera",
                Icon = FluxIcon.Refinement, Kind = FluxButtonKind.Secondary, BackColor = Prism.Panel,
                Width = RowWidth, Height = Ui.S(40), TextAlignCenteredWithIcon = true,
                Enabled = !autotuneBusy && autotuneTrial == null && !hardwareReading,
                AccessibleName = "Analyze camera with AutoTUNE" };
            analyze.Click += (s, e) => HybratrixAnalyze();
            hints.SetToolTip(analyze, "Samples about 3 seconds of this camera's own input and proposes bounded changes. Analysis never writes; a change happens only when you choose Try adjustment.");
            right.Controls.Add(analyze);
            if (autotuneNote != null) TextBlock(autotuneNote, Ui.Muted, 8);
            if (autotuneResult != null) DrawAutotuneResult(target);
            if (autotuneTrial != null) DrawAutotuneTrial();
        }

        private void DrawAutotuneResult(CameraChoice target)
        {
            var r = autotuneResult;
            var stats = AutotuneDict(r["statistics"]);
            var cadence = AutotuneDict(r["cadence"]);
            var mode = AutotuneDict(cadence["mode"]);
            TextBlock("Analyzed: " + target.Name + " raw input, " + AutotuneText(mode["width"]) + "×" + AutotuneText(mode["height"]) +
                ", " + AutotuneText(cadence["frames"]) + " frames in " + AutotuneNumber(cadence["seconds"]).ToString("0.0", CultureInfo.InvariantCulture) +
                " s (" + AutotuneNumber(cadence["delivered_fps"]).ToString("0.0", CultureInfo.InvariantCulture) + " fps delivered). " +
                "Taken before any virtual feed or FLUXFORM processing.", Ui.Muted, 8);
            foreach (var finding in (System.Collections.IEnumerable)r["findings"])
            {
                var item = AutotuneDict(finding);
                TextBlock(AutotuneText(item["summary"]), Prism.Text, 8);
                TextBlock(AutotuneText(item["detail"]), Ui.Muted, 8);
            }
            TextBlock("Mean luminance " + AutotuneNumber(stats["mean_luminance"]).ToString("0", CultureInfo.InvariantCulture) +
                " · median " + AutotuneText(stats["median_luminance"]) +
                " · worst clipped " + Percent(AutotuneNumber(stats["clip_fraction_max"])) +
                " · worst crushed " + Percent(AutotuneNumber(stats["crush_fraction_max"])), Ui.Muted, 8);
            var proposals = (System.Collections.IEnumerable)r["proposals"];
            bool any = false;
            foreach (var item in proposals)
            {
                any = true;
                var p = AutotuneDict(item);
                string name = AutotuneText(p["property"]);
                TextBlock("Proposed: " + PropertyLabel(name) + " → " + AutotuneText(p["value"]) +
                    (AutotuneDict(item).ContainsKey("auto") && (bool)p["auto"] ? " (automatic)" : "") +
                    ". " + AutotuneText(p["reason"]) + ".", Prism.Text, 8);
                var tryButton = new FluxButton { Text = "Try adjustment", Kind = FluxButtonKind.Primary, BackColor = Prism.Panel,
                    Width = RowWidth, Height = Ui.S(40), Enabled = autotuneTrial == null && !hardwareReading,
                    AccessibleName = "Try adjustment: " + PropertyLabel(name) };
                var captured = p;
                tryButton.Click += (s, e) => HybratrixTry(captured);
                hints.SetToolTip(tryButton, "Writes this one change, measures the result, then waits for you to keep or revert it.");
                right.Controls.Add(tryButton);
            }
            if (!any) TextBlock("No adjustment is proposed. The findings describe the scene; nothing needs changing.", Ui.Muted, 8);
        }

        private void DrawAutotuneTrial()
        {
            var trial = autotuneTrial;
            if (trial.Stage != "decision")
            {
                TextBlock(trial.Stage == "reverting" ? "Reverting…" : "Measuring…", Ui.Muted, 8);
                return;
            }
            var keep = new FluxButton { Text = "Keep", Kind = FluxButtonKind.Primary, BackColor = Prism.Panel,
                Width = RowWidth, Height = Ui.S(40), AccessibleName = "Keep the trial adjustment" };
            keep.Click += (s, e) => HybratrixKeep();
            var revert = new FluxButton { Text = "Revert", Kind = FluxButtonKind.Secondary, BackColor = Prism.Panel,
                Width = RowWidth, Height = Ui.S(40), AccessibleName = "Revert the trial adjustment" };
            revert.Click += (s, e) => HybratrixRevert();
            hints.SetToolTip(revert, "Restores the value and automatic/manual state recorded before this trial.");
            right.Controls.Add(keep);
            right.Controls.Add(revert);
        }
    }
}
