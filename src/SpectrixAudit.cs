using System;
using System.Collections.Generic;
using System.Diagnostics;
using System.Drawing;
using System.Drawing.Imaging;
using System.Globalization;
using System.IO;
using System.Reflection;
using System.Linq;
using System.Threading.Tasks;
using System.Web.Script.Serialization;
using System.Windows.Forms;

namespace Fluxform
{
    internal sealed partial class Portal
    {
        // Deterministic offline qualification harness.  It exercises semantic
        // interaction priority without requiring a camera, inference process,
        // identity image or mouse movement outside the application window.
        private async Task SpectrixAudit(string outputFolder, string sizeSpec)
        {
            var results = new List<object>();
            var failures = new List<string>();
            Action<string, bool, string> check = (name, condition, detail) => {
                results.Add(new Dictionary<string, object> {
                    { "name", name }, { "pass", condition }, { "detail", detail ?? "" } });
                if (!condition) failures.Add(name);
            };
            try
            {
                Directory.CreateDirectory(outputFolder);
                int requestedWidth = 1600, requestedHeight = 900;
                var parts = (sizeSpec ?? "").ToLowerInvariant().Split('x');
                if (parts.Length == 2)
                {
                    int.TryParse(parts[0], out requestedWidth);
                    int.TryParse(parts[1], out requestedHeight);
                }
                ClientSize = new Size(Math.Max(1100, requestedWidth), Math.Max(700, requestedHeight));
                spectrixEnabled = true;
                spectrixVisualLiveRequested = false;
                SpectrixCatalog.Validate();
                SpectrixGeometry.ValidateFixture();
                check("catalog validation", true, Registry.Params.Length + "/" + Registry.Params.Length + " semantic entries, region references and registry metadata");
                // PRISMATIX IV: category sections live under Edit look ›
                // Refinement › All parameters; the audit opens that disclosure.
                refinementAllOpen = true;
                Navigate("Refinement");
                await Task.Delay(240);
                check("refinement surface hosted", spectrixSurface != null && !spectrixSurface.IsDisposed && spectrixSurface.Visible,
                    spectrixSurface == null ? "missing" : spectrixSurface.State.ToString());
                check("unified viewport owns offline refinement", !preview.Visible && !workspaceCanvas.Visible && !screenshotButton.Enabled,
                    "preview=" + preview.Visible + " workspace=" + workspaceCanvas.Visible + " screenshot=" + screenshotButton.Enabled);

                Func<string, string> capture = label => {
                    string file = Path.Combine(outputFolder, "spectrix-" + label + ".png");
                    using (var bitmap = new Bitmap(ClientSize.Width, ClientSize.Height))
                    {
                        DrawToBitmap(bitmap, new Rectangle(0, 0, bitmap.Width, bitmap.Height));
                        bitmap.Save(file, ImageFormat.Png);
                    }
                    return file;
                };
                var files = new Dictionary<string, object>();
                // Park the physical pointer over the inspection surface before
                // semantic cases so an arbitrary pre-existing pointer position
                // cannot legitimately win interaction priority.
                Cursor.Position = spectrixSurface.PointToScreen(new Point(spectrixSurface.Width / 2, spectrixSurface.Height / 2));
                await Task.Delay(150);
                files["ready"] = capture("ready");

                SpectrixParameterEnter("eye_fx_outer_tilt");
                await Task.Delay(190);
                check("outer tilt semantic target", spectrixSurface.TargetKey == "parameter:eye_fx_outer_tilt" &&
                    spectrixSurface.State == SpectrixPresentationState.ParameterInfluence &&
                    spectrixSurface.Regions.SequenceEqual(new[] { "outer_canthus" }),
                    spectrixSurface.TargetKey + " / " + spectrixSurface.State + " / amount=" + spectrixSurface.VisualAmount.ToString("0.00"));
                files["outer_tilt"] = capture("outer-tilt");

                SpectrixParameterLeave("eye_fx_outer_tilt");
                SpectrixParameterEnter("eye_fx_inner_tilt");
                await Task.Delay(190);
                check("inner tilt distinct target", spectrixSurface.TargetKey == "parameter:eye_fx_inner_tilt" &&
                    spectrixSurface.Regions.SequenceEqual(new[] { "inner_canthus" }), spectrixSurface.TargetKey);
                files["inner_tilt"] = capture("inner-tilt");

                // Event-level pointer/focus wiring: a searched row must resolve to the
                // same canonical influence as the unfiltered row, nested child
                // traversal must not reset it, blank space must clear it, and a
                // collapsed header must still expose category anatomy.
                string geometryBeforeHover = Profiles.Format(geometry);
                refinementSearch = "outer tilt";
                Navigate("Refinement");
                await Task.Delay(240);
                var outerControl = FindDescendant<PrecisionControl>(right, x => x.ParameterKey == "eye_fx_outer_tilt");
                check("search result row wiring present", outerControl != null, outerControl == null ? "missing" : "found");
                if (outerControl != null)
                {
                    RaiseMouse(outerControl, "OnMouseEnter");
                    await Task.Delay(130);
                    check("row hover resolves searched parameter", spectrixSurface.TargetKey == "parameter:eye_fx_outer_tilt",
                        spectrixSurface.TargetKey);
                    var slider = FindDescendant<FluxSlider>(outerControl, x => true);
                    if (slider != null)
                    {
                        RaiseMouse(outerControl, "OnMouseLeave");
                        RaiseMouse(slider, "OnMouseEnter");
                        await Task.Delay(70);
                        check("nested child traversal stable", spectrixSurface.TargetKey == "parameter:eye_fx_outer_tilt",
                            spectrixSurface.TargetKey);
                        slider.Focus();
                        await Task.Delay(70);
                        check("keyboard focus retains parameter", spectrixSurface.TargetKey == "parameter:eye_fx_outer_tilt",
                            spectrixSurface.TargetKey);
                    }
                    check("hover never mutates transformation settings", Profiles.Format(geometry) == geometryBeforeHover, "profile snapshot comparison");
                    spectrixSurface.Focus();
                    RaiseMouse(slider, "OnMouseLeave");
                    RaiseMouse(outerControl, "OnMouseLeave");
                    await Task.Delay(180);
                    check("blank-space transition clears influence", spectrixSurface.TargetKey.Length == 0,
                        spectrixSurface.TargetKey + "/" + spectrixSurface.State +
                        " hover=" + (spectrixHoverParameter ?? "-") + " focus=" + (spectrixFocusParameter ?? "-") +
                        " active=" + (ActiveControl == null ? "-" : ActiveControl.GetType().Name));

                    var morphSection = FindDescendant<FluxSection>(right, x => x.Title == "OCULATRIX Morph");
                    if (morphSection != null)
                    {
                        morphSection.Expanded = false;
                        await Task.Delay(80);
                        var title = FindDescendant<Label>(morphSection, x => x.Text == "OCULATRIX Morph");
                        check("category title hit target present", title != null, title == null ? "missing" : "found");
                        if (title != null) RaiseMouse(title, "OnMouseEnter");
                        await Task.Delay(130);
                        check("collapsed category header hover", spectrixSurface.State == SpectrixPresentationState.CategoryInfluence,
                            spectrixSurface.State.ToString());
                        if (title != null) RaiseMouse(title, "OnMouseLeave");
                        await Task.Delay(120);
                    }
                    else check("collapsed category header hover", false, "section missing");
                }
                refinementSearch = "";
                Navigate("Refinement");
                await Task.Delay(160);

                spectrixAdjustmentParameter = "eye_fx_outer_tilt";
                SpectrixParameterEnter("eye_fx_upper_open");
                SpectrixResolve();
                check("active adjustment priority", spectrixSurface.TargetKey == "parameter:eye_fx_outer_tilt", spectrixSurface.TargetKey);
                spectrixAdjustmentParameter = null;
                SpectrixResolve();
                check("adjustment lock release returns hover", spectrixSurface.TargetKey == "parameter:eye_fx_upper_open", spectrixSurface.TargetKey);
                SpectrixParameterLeave("eye_fx_upper_open");
                await Task.Delay(80);

                string morphCategory = spectrixCategories.Values
                    .Where(x => x.ParameterIds.Contains("eye_fx_outer_tilt") && x.ParameterIds.Contains("eye_fx_lower_curve"))
                    .OrderBy(x => x.ParameterIds.Length).Select(x => x.Key).FirstOrDefault();
                check("morph category membership discoverable", morphCategory != null, morphCategory ?? "none");
                if (morphCategory != null)
                {
                    spectrixHoverCategory = morphCategory;
                    SpectrixResolve();
                    await Task.Delay(190);
                    check("category union target", spectrixSurface.State == SpectrixPresentationState.CategoryInfluence &&
                        spectrixSurface.Regions.Contains("outer_canthus") && spectrixSurface.Regions.Contains("inner_canthus") &&
                        spectrixSurface.Regions.Contains("upper_eyelid") && spectrixSurface.Regions.Contains("lower_eyelid"),
                        string.Join(",", spectrixSurface.Regions));
                    files["category_morph"] = capture("category-morph");
                    spectrixHoverCategory = null;
                }

                // Representative subsystem evidence captures.
                foreach (var item in new[] {
                    Tuple.Create("eye_width", "neotrix-eye-width"),
                    Tuple.Create("lip_cupid_definition", "lip-cupid"),
                    Tuple.Create("lip_upper_fullness", "lip-upper"),
                    Tuple.Create("philtrum_shorten", "philtrum"),
                    Tuple.Create("chin_width", "chin-width"),
                    Tuple.Create("jaw_width", "jaw-width"),
                    Tuple.Create("complexion_contour_intensity", "cosmetic-contour"),
                    Tuple.Create("complexion_blemish_enabled", "dermatrix-domain") })
                {
                    SpectrixParameterEnter(item.Item1);
                    await Task.Delay(120);
                    files[item.Item2] = capture(item.Item2);
                }
                SpectrixParameterLeave("complexion_blemish_enabled");
                await Task.Delay(70);

                SpectrixParameterEnter("color_match_mode");
                await Task.Delay(160);
                check("non-spatial honest state", spectrixSurface.State == SpectrixPresentationState.NoLocalInfluence &&
                    spectrixSurface.Regions.Length == 0, spectrixSurface.State.ToString());
                files["nonspatial"] = capture("nonspatial");
                SpectrixParameterLeave("color_match_mode");

                spectrixVisualLiveRequested = true;
                SpectrixResolve();
                await Task.Delay(80);
                check("live request immediate suspension", spectrixSurface.Suspended &&
                    spectrixSurface.State == SpectrixPresentationState.SuspendedLive &&
                    spectrixSurface.Regions.Length == 0, spectrixSurface.State.ToString());
                files["suspended"] = capture("suspended-live");
                spectrixVisualLiveRequested = false;
                SpectrixResolve();
                await Task.Delay(80);
                check("offline recovery after suspension", !spectrixSurface.Suspended, spectrixSurface.State.ToString());

                spectrixEnabled = false;
                SpectrixResolve();
                await Task.Delay(80);
                check("preference disabled restores standby viewport", !spectrixSurface.Visible && preview.Visible && screenshotButton.Enabled,
                    "surface=" + spectrixSurface.Visible + " preview=" + preview.Visible);
                spectrixEnabled = true;
                SpectrixResolve();
                await Task.Delay(80);
                check("preference re-enabled restores anatomical viewport", spectrixSurface.Visible && !preview.Visible && !screenshotButton.Enabled,
                    "surface=" + spectrixSurface.Visible + " preview=" + preview.Visible);

                var samples = new List<double>();
                for (int i = 0; i < 160; i++)
                {
                    long started = Stopwatch.GetTimestamp();
                    var paths = SpectrixGeometry.PathsFor(SpectrixCatalog.For("eye_fx_outer_tilt").Regions);
                    foreach (var path in paths) path.Dispose();
                    samples.Add((Stopwatch.GetTimestamp() - started) * 1000.0 / Stopwatch.Frequency);
                }
                samples.Sort();
                double p95 = samples[(int)Math.Ceiling(samples.Count * .95) - 1];
                double mean = samples.Average();
                check("cached influence resolution under 5 ms p95", p95 < 5.0,
                    "mean " + mean.ToString("0.000", CultureInfo.InvariantCulture) + " ms, p95 " +
                    p95.ToString("0.000", CultureInfo.InvariantCulture) + " ms");

                double paintP95, paintMean, influencePaintP95, influencePaintMean;
                double controlPaintP95, controlPaintMean, overlayCostP95, overlayCostMean;
                Func<List<double>, double> percentile95 = values => values[(int)Math.Ceiling(values.Count * .95) - 1];
                using (var paintBitmap = new Bitmap(Math.Max(1, spectrixSurface.Width), Math.Max(1, spectrixSurface.Height)))
                {
                    Func<double> samplePaintOnce = () => {
                        long paintStarted = Stopwatch.GetTimestamp();
                        spectrixSurface.DrawToBitmap(paintBitmap, new Rectangle(0, 0, paintBitmap.Width, paintBitmap.Height));
                        return (Stopwatch.GetTimestamp() - paintStarted) * 1000.0 / Stopwatch.Frequency;
                    };
                    Func<List<double>> samplePaint = () => {
                        var values = new List<double>();
                        for (int i = 0; i < 30; i++) values.Add(samplePaintOnce());
                        values.Sort();
                        return values;
                    };

                    var paintSamples = samplePaint();
                    paintP95 = percentile95(paintSamples);
                    paintMean = paintSamples.Average();

                    // The ready-state blit alone does not cover the crimson overlay
                    // path.  Measure the heavier category union as well, alternating
                    // adjacent control/influence paints so machine noise does not
                    // masquerade as renderer cost.  The audit harness drives the
                    // motion channel directly only after the real interaction path
                    // has already produced the category target.
                    spectrixHoverCategory = morphCategory;
                    SpectrixResolve();
                    await Task.Delay(190);
                    check("paint stress target active", spectrixSurface.State == SpectrixPresentationState.CategoryInfluence &&
                        spectrixSurface.VisualAmount > .95, spectrixSurface.State + " amount=" + spectrixSurface.VisualAmount.ToString("0.00"));

                    var visibilityField = typeof(SpectrixSurface).GetField("visibility", BindingFlags.Instance | BindingFlags.NonPublic);
                    var visibilityChannel = visibilityField.GetValue(spectrixSurface);
                    var snap = visibilityChannel.GetType().GetMethod("Snap");
                    Action<double> setAmount = value => snap.Invoke(visibilityChannel, new object[] { value });
                    setAmount(0); samplePaintOnce();
                    setAmount(1); samplePaintOnce();
                    var controlPaintSamples = new List<double>();
                    var influencePaintSamples = new List<double>();
                    var overlayCostSamples = new List<double>();
                    for (int i = 0; i < 30; i++)
                    {
                        setAmount(0);
                        double controlPaint = samplePaintOnce();
                        setAmount(1);
                        double influencePaint = samplePaintOnce();
                        controlPaintSamples.Add(controlPaint);
                        influencePaintSamples.Add(influencePaint);
                        overlayCostSamples.Add(influencePaint - controlPaint);
                    }
                    controlPaintSamples.Sort();
                    influencePaintSamples.Sort();
                    overlayCostSamples.Sort();
                    influencePaintP95 = percentile95(influencePaintSamples);
                    influencePaintMean = influencePaintSamples.Average();
                    controlPaintP95 = percentile95(controlPaintSamples);
                    controlPaintMean = controlPaintSamples.Average();
                    overlayCostP95 = percentile95(overlayCostSamples);
                    overlayCostMean = overlayCostSamples.Average();
                    spectrixHoverCategory = null;
                    SpectrixResolve();
                }

                File.WriteAllText(Path.Combine(outputFolder, "spectrix-audit.json"),
                    new JavaScriptSerializer().Serialize(new Dictionary<string, object> {
                        { "result", failures.Count == 0 ? "pass" : "fail" },
                        { "checks", results },
                        { "files", files },
                        { "performance", new Dictionary<string, object> {
                            { "cached_resolution_mean_ms", mean }, { "cached_resolution_p95_ms", p95 },
                            { "target_p95_ms", 5.0 }, { "surface_paint_mean_ms", paintMean },
                            { "surface_paint_p95_ms", paintP95 }, { "surface_paint_samples", 30 },
                            { "surface_paint_influence_mean_ms", influencePaintMean },
                            { "surface_paint_influence_p95_ms", influencePaintP95 },
                            { "surface_paint_influence_samples", 30 },
                            { "surface_paint_influence_control_mean_ms", controlPaintMean },
                            { "surface_paint_influence_control_p95_ms", controlPaintP95 },
                            { "surface_paint_overlay_cost_mean_ms", overlayCostMean },
                            { "surface_paint_overlay_cost_p95_ms", overlayCostP95 } } },
                        { "coverage", new Dictionary<string, object> {
                            { "parameters", Registry.Params.Length },
                            { "derived", Registry.Params.Count(p => SpectrixCatalog.For(p.Id).Accuracy == "derived") },
                            { "approximation", Registry.Params.Count(p => SpectrixCatalog.For(p.Id).Accuracy == "approximation") },
                            { "conditional", Registry.Params.Count(p => SpectrixCatalog.For(p.Id).Accuracy == "conditional") },
                            { "non_spatial", Registry.Params.Count(p => SpectrixCatalog.For(p.Id).Accuracy == "non-spatial") } } }
                    }));
                Environment.ExitCode = failures.Count == 0 ? 0 : 2;
            }
            catch (Exception error)
            {
                File.WriteAllText(Path.Combine(outputFolder, "spectrix-audit-error.txt"), error.ToString());
                Environment.ExitCode = 2;
            }
            finally { Close(); }
        }

        private static T FindDescendant<T>(Control root, Func<T, bool> predicate) where T : Control
        {
            foreach (Control child in root.Controls)
            {
                var typed = child as T;
                if (typed != null && predicate(typed)) return typed;
                var nested = FindDescendant(child, predicate);
                if (nested != null) return nested;
            }
            return null;
        }

        private static void RaiseMouse(Control control, string method)
        {
            if (control == null || control.IsDisposed) return;
            var info = typeof(Control).GetMethod(method, BindingFlags.Instance | BindingFlags.NonPublic);
            if (info != null) info.Invoke(control, new object[] { EventArgs.Empty });
        }
    }
}
