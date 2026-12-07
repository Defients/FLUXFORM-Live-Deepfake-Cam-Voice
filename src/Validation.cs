using System;
using System.Collections.Generic;
using System.Diagnostics;
using System.Drawing;
using System.Globalization;
using System.IO;
using System.Linq;
using System.Threading.Tasks;
using System.Windows.Forms;
using System.Web.Script.Serialization;

namespace Fluxform
{
    internal sealed partial class Portal
    {
        [System.Runtime.InteropServices.DllImport("user32.dll")]
        private static extern IntPtr SendMessage(IntPtr hWnd, int message, IntPtr wParam, IntPtr lParam);

        private static IntPtr MouseLParam(Point point)
        {
            return (IntPtr)((point.Y << 16) | (point.X & 0xffff));
        }

        private static void SendMouseClick(Control control, Point point, bool rightButton)
        {
            int down = rightButton ? 0x0204 : 0x0201;
            int up = rightButton ? 0x0205 : 0x0202;
            IntPtr lparam = MouseLParam(point);
            SendMessage(control.Handle, down, (IntPtr)(rightButton ? 2 : 1), lparam);
            SendMessage(control.Handle, up, IntPtr.Zero, lparam);
        }

        private Point PreviewClientFromFrame(double normalizedX, double normalizedY)
        {
            var frame = preview.Frame;
            float scale = preview.NativeSize ? 1 : Math.Min((float)preview.Width / frame.Width,
                (float)preview.Height / frame.Height);
            int w = Math.Max(1, (int)(frame.Width * scale)), h = Math.Max(1, (int)(frame.Height * scale));
            int left = (preview.Width - w) / 2, top = (preview.Height - h) / 2;
            float frameX = (float)(normalizedX * frame.Width);
            if (preview.Mirror) frameX = frame.Width - 1 - frameX;
            return new Point(left + (int)(frameX / frame.Width * w),
                top + (int)(normalizedY * frame.Height / frame.Height * h));
        }

        // Diagnostic scan for failing measurements: mean delta over the whole
        // frame plus the normalized location of the strongest 22px-region change.
        // Distinguishes "healing happened somewhere unexpected" (mapping fault)
        // from "healing never became visible" (propagation/timing fault).
        private static string BitmapDifferenceScan(Bitmap before, Bitmap after)
        {
            double total = 0;
            long count = 0;
            double best = 0;
            int bestX = 0, bestY = 0;
            int step = Math.Max(1, before.Width / 160);
            for (int y = 0; y < before.Height; y += step)
                for (int x = 0; x < before.Width; x += step)
                {
                    var a = before.GetPixel(x, y);
                    var b = after.GetPixel(x, y);
                    double d = (Math.Abs(a.R - b.R) + Math.Abs(a.G - b.G) + Math.Abs(a.B - b.B)) / 3.0;
                    total += d;
                    count++;
                    if (d > best) { best = d; bestX = x; bestY = y; }
                }
            return "whole-frame mean " + (count == 0 ? 0 : total / count).ToString("0.000", CultureInfo.InvariantCulture) +
                ", strongest single-pixel change " + best.ToString("0.0", CultureInfo.InvariantCulture) +
                " at normalized (" + (bestX / (double)before.Width).ToString("0.000", CultureInfo.InvariantCulture) +
                ", " + (bestY / (double)before.Height).ToString("0.000", CultureInfo.InvariantCulture) + ")";
        }

        private static double MeanBitmapDifference(Bitmap before, Bitmap after, double normalizedX, double normalizedY, int radius)
        {
            int cx = (int)Math.Round(normalizedX * (before.Width - 1));
            int cy = (int)Math.Round(normalizedY * (before.Height - 1));
            int x0 = Math.Max(0, cx - radius), x1 = Math.Min(before.Width - 1, cx + radius);
            int y0 = Math.Max(0, cy - radius), y1 = Math.Min(before.Height - 1, cy + radius);
            double total = 0;
            int count = 0;
            for (int y = y0; y <= y1; y++)
                for (int x = x0; x <= x1; x++)
                {
                    var a = before.GetPixel(x, y);
                    var b = after.GetPixel(x, y);
                    total += (Math.Abs(a.R - b.R) + Math.Abs(a.G - b.G) + Math.Abs(a.B - b.B)) / 3.0;
                    count++;
                }
            return count == 0 ? 0 : total / count;
        }

        private async Task Alpha1Test(string testPython, string testSource, string result)
        {
            try
            {
                var cases = new List<string>();
                python = testPython;
                source = testSource;

                ShmSelfTest.Run();
                cases.Add("in-process shm ring: happy path, supersede, bad magic/stride/dims, " +
                    "stale generation, bad avatar, missing provenance, policy-gated passthrough provenance, torn payload, " +
                    "writing state, abandoned mutex, pool drain");

                // Live synthetic session over shared memory.
                geometry = Profiles.Neutral();
                geometry["jaw_width"] = -32;
                Start(true);
                await Until(() => preview.Frame != null && metricsUpdates >= 3, 15000, "shm telemetry");
                cases.Add("shm live transport");
                var shmRow = new Dictionary<string, object>(metrics);
                if (!"shm".Equals(Convert.ToString(shmRow["transport_mode"])))
                    throw new InvalidOperationException("Expected shm transport, got " +
                        Convert.ToString(shmRow["transport_mode"]));
                AssertTransformedFpsVisible(shmRow);
                cases.Add("synthetic transformed-fps telemetry + labeled studio rates");
                foreach (var row in metricHistory)
                {
                    if (Convert.ToInt32(row["wire_invalid"]) != 0)
                        throw new InvalidOperationException("SHM frames rejected as invalid.");
                    if (Convert.ToInt32(row["display_decode_failed"]) != 0)
                        throw new InvalidOperationException("Display decode failures during SHM.");
                }
                if (shmRow["shm_copy_mean_ms"] == null)
                    throw new InvalidOperationException("Missing shm_copy_mean_ms telemetry.");
                if (shmRow["bitmap_update_mean_ms"] == null || shmRow["gdi_objects"] == null ||
                    shmRow["managed_mib"] == null || shmRow["working_set_mib"] == null)
                    throw new InvalidOperationException("Missing bitmap/memory/GDI telemetry.");
                cases.Add("shm + bitmap/GC/GDI telemetry");

                OpenOutput();
                await Until(() => cleanFps > 0, 5000, "clean shm output");
                cases.Add("dedicated STA clean output");

                // Synthetic tracking loss -> full-pixel black scan -> recovery.
                await Until(() => preview.Caption == "Synthetic tracking loss" && !output.HasFrame,
                    15000, "tracking loss blackout");
                AssertBlackOutput();
                cases.Add("full-pixel blackout scan");
                await Until(() => preview.Frame != null && output.HasFrame, 8000, "shm recovery");

                // Adversarial: freeze the Studio UI thread for 450 ms inside the
                // ~4.3 s live window that just restarted at recovery; the clean
                // output must keep painting live frames on its own STA thread.
                long paintsBefore = output.TotalUniquePaints;
                System.Threading.Thread.Sleep(450);
                if (!output.HasFrame)
                    throw new InvalidOperationException("Clean output dropped during Studio UI congestion.");
                if (output.TotalUniquePaints <= paintsBefore + 3)
                    throw new InvalidOperationException("Clean output stalled during Studio UI congestion: " +
                        paintsBefore + " -> " + output.TotalUniquePaints);
                cases.Add("clean output survives 450 ms Studio UI freeze");
                Stop();
                if (preview.Frame != null || (output != null && output.HasFrame))
                    throw new InvalidOperationException("Stop retained a frame.");
                cases.Add("shm session stop + black");

                // Forced JPEG fallback: full provenance/QPC validation still applies.
                Environment.SetEnvironmentVariable("FLUXFORM_NO_SHM", "1");
                Dictionary<string, object> jpegRow;
                try
                {
                    Start(true);
                    await Until(() => preview.Frame != null && metricsUpdates >= 2, 15000,
                        "jpeg fallback telemetry");
                    jpegRow = new Dictionary<string, object>(metrics);
                    if (!"jpeg_fallback".Equals(Convert.ToString(jpegRow["transport_mode"])))
                        throw new InvalidOperationException("Expected jpeg_fallback, got " +
                            Convert.ToString(jpegRow["transport_mode"]));
                    if (jpegRow["transport_fallback_reason"] == null)
                        throw new InvalidOperationException("Missing transport_fallback_reason.");
                    foreach (var row in metricHistory)
                        if (Convert.ToInt32(row["wire_invalid"]) != 0)
                            throw new InvalidOperationException("JPEG fallback frames rejected.");
                    Stop();
                }
                finally { Environment.SetEnvironmentVariable("FLUXFORM_NO_SHM", null); }
                cases.Add("jpeg fallback transport + provenance");
                AssertBlackOutput();
                cases.Add("post-stop blackout");

                File.WriteAllText(result, new JavaScriptSerializer { MaxJsonLength = int.MaxValue }.Serialize(new {
                    result = "passed", cases, shm_metrics = shmRow, jpeg_metrics = jpegRow,
                    metric_history = metricHistory }));
            }
            catch (Exception exception)
            {
                File.WriteAllText(result, exception.ToString() + "\r\n" + status.Text + "\r\n" +
                    (engine == null ? "" : engine.DiagnosticTail()));
                Environment.ExitCode = 2;
            }
            finally { Close(); }
        }

        private async Task TestHeartlink(string[] args)
        {
            string result = args[7];
            try
            {
                python = args[1];
                source = args[2];
                rc3 = args[3];
                replayWorker = args[4];
                avatar = args[5];
                replayTarget = args[6];
                lastCameraId = "cam-" + new string('0', 24);
                lastCameraBackend = "msmf";
                testPrefsFile = Path.Combine(Path.GetTempPath(), "portal-check-" + Guid.NewGuid().ToString("N") + ".xml");
                try
                {
                    preset = "Performance";
                    fps = 60;
                    gpen = 37.5m;
                    spectrixEnabled = false;
                    Remember();
                    Remember();
                    File.WriteAllText(testPrefsFile, "<incomplete");
                    fps = 30;
                    spectrixEnabled = true;
                    RestorePreferences();
                    if (fps != 60 || gpen != 37.5m || spectrixEnabled ||
                        !string.Equals(Path.GetFullPath(avatar), Path.GetFullPath(args[5]), StringComparison.OrdinalIgnoreCase) ||
                        lastCameraBackend != "msmf")
                        throw new InvalidOperationException("Failed to recover persisted preferences: fps=" + fps +
                            " gpen=" + gpen + " spectrix=" + spectrixEnabled + " avatar=" + avatar +
                            " expected=" + args[5] + " backend=" + lastCameraBackend);
                }
                finally
                {
                    File.Delete(testPrefsFile);
                    File.Delete(testPrefsFile + ".bak");
                    testPrefsFile = null;
                }
                var serializer = new JavaScriptSerializer();
                for (int size = 0; size <= 2; size++)
                {
                    string rows = string.Join(",", System.Linq.Enumerable.Repeat("{}", size));
                    string errors = string.Join(",", System.Linq.Enumerable.Repeat("\"msmf\"", size));
                    var data = serializer.Deserialize<Dictionary<string, object>>(
                        "{\"formats\":[" + rows + "],\"devices\":[" + rows + "],\"backend_errors\":[" + errors + "]}");
                    if (QueryItems<Dictionary<string, object>>(data, "formats").Length != size ||
                        QueryItems<Dictionary<string, object>>(data, "devices").Length != size ||
                        QueryItems<string>(data, "backend_errors").Length != size)
                        throw new InvalidOperationException("JSON collection regression.");
                }
                string offlineWorker = replayWorker;
                string offlineTarget = replayTarget;
                replayWorker = replayTarget = null;
                Query(false);
                await Until(() => !querying, 15000, "camera discovery");
                int physical = cameras.FindAll(c => c.Class == "physical").Count;
                int virtualEndpoints = cameras.FindAll(c => c.Class == "virtual").Count;
                if (physical + virtualEndpoints == 0)
                    throw new InvalidOperationException("Camera inventory unavailable: " + status.Text);
                replayWorker = offlineWorker;
                replayTarget = offlineTarget;
                camera = new CameraChoice { Id = lastCameraId, Backend = lastCameraBackend, Name = "Generated replay" };
                OpenOutput();
                AssertBlackOutput();
                // Exercise the required live-start barrier while an offline
                // anatomical influence is actively displayed. The first clean
                // output assertions below therefore prove both immediate
                // suppression and absence of editor graphics from output.
                spectrixEnabled = true;
                Navigate("Refinement");
                SpectrixParameterEnter("eye_fx_outer_tilt");
                SpectrixResolve();
                if (spectrixSurface.State != SpectrixPresentationState.ParameterInfluence)
                    throw new InvalidOperationException("SPECTRIX validation precondition was not active.");
                Start(false);
                if (!spectrixSurface.Suspended)
                    throw new InvalidOperationException("SPECTRIX did not suspend before live processing began.");
                await Until(() => preview.Frame != null && output.HasFrame, 65000, "SimSwap GUI frame");
                foreach (string tab in new[] { "Appearance", "Eyes", "Camera", "Profiles", "Performance", "Output", "Advanced", "Studio" })
                {
                    Navigate(tab);
                    if (applying || !output.HasFrame)
                        throw new InvalidOperationException("Tab cleared the output: " + tab);
                }
                geometry["jaw_width"] = -25;
                geometry["look_warmth"] = 20;
                geometry["eye_fx_width"] = 25;
                Changed();
                // α2: replace-mode edits are soft revisions — zero blackout.
                if (applying || preview.Frame == null || !output.HasFrame)
                    throw new InvalidOperationException("Soft appearance edit blacked the output.");
                await Until(() => preview.Frame != null && metricsUpdates >= 3, 7000, "live appearance revision");
                // The strict toggle restores the α1 immediate-blackout barrier.
                strictApplyBlackout = true;
                geometry["jaw_width"] = -30;
                Changed();
                AssertBlackOutput();
                strictApplyBlackout = false;
                await Until(() => preview.Frame != null && output.HasFrame, 7000, "strict barrier recovery");

                var baselineIdentity = IdentityStore.Create("HEARTLINK validation baseline", geometry,
                    IdentityStore.PortableReference(root, avatar), selectedCosmetrixLook, null);
                if (!BeginIdentityPreviewCapture(baselineIdentity))
                    throw new InvalidOperationException("Could not capture the validation identity preview.");
                string baselineIdentityPath = IdentityStore.Save(root, baselineIdentity);
                MarkIdentitySaved(baselineIdentity, baselineIdentityPath);
                await Until(() => File.Exists(IdentityStore.ResolvePreview(root, baselineIdentity)),
                    5000, "identity preview write");
                bool baselineMakeup = Profiles.GetBool(geometry, "cosmetrix_enabled");
                int revisionBeforeMakeup = engine.RequestedRevision;
                geometry["cosmetrix_enabled"] = !baselineMakeup;
                Changed();
                await Until(() => engine.RequestedRevision > revisionBeforeMakeup &&
                    engine.AppliedRevision >= engine.RequestedRevision, 7000, "makeup identity revision");
                var makeupVariant = IdentityStore.Create("HEARTLINK validation makeup variant", geometry,
                    IdentityStore.PortableReference(root, avatar), selectedCosmetrixLook, null);
                string makeupVariantPath = IdentityStore.Save(root, makeupVariant);
                ApplyIdentityRecord(baselineIdentity, baselineIdentityPath, true);
                await Until(() => !identityApplyPending, 10000, "makeup-only identity switch");
                if (Profiles.GetBool(geometry, "cosmetrix_enabled") != baselineMakeup ||
                    identitySwitchLatencies["makeup-only"] < 0)
                    throw new InvalidOperationException("Makeup-only identity switching did not restore and measure correctly.");
                geometry["jaw_width"] = -27;
                ApplyIdentityRecord(makeupVariant, makeupVariantPath, true);
                await Until(() => !identityApplyPending, 10000, "configuration identity switch");
                if (Profiles.GetInt(geometry, "jaw_width") != Profiles.GetInt(makeupVariant.Appearance, "jaw_width") ||
                    identitySwitchLatencies["configuration-only"] < 0)
                    throw new InvalidOperationException("Configuration identity switching did not restore and measure correctly.");
                ApplyIdentityRecord(baselineIdentity, baselineIdentityPath, true);
                await Until(() => !identityApplyPending, 10000, "baseline identity restoration");
                await Until(() => status.Text.Contains("holding last") && output.HasFrame,
                    14000, "short tracking-loss hold");
                await Until(() => preview.Caption == "Tracking lost" && !output.HasFrame, 2000, "no-face blackout");
                AssertBlackOutput();
                await Until(() => preview.Caption == "Waiting for CAMTRIX" && !output.HasFrame, 4000, "disconnect blackout");
                AssertBlackOutput();
                await Until(() => preview.Frame != null && output.HasFrame, 7000, "reconnect output");
                int count = metricsUpdates;
                await Until(() => metricsUpdates >= count + 2, 5000, "post-recovery telemetry");
                var measured = new Dictionary<string, object>(metrics);
                if (measured["gpen_mean"] == null || measured["ocular_mean"] == null ||
                    !Convert.ToBoolean(measured["ocular_active"]))
                    throw new InvalidOperationException("GPEN or OCULATRIX stage telemetry was missing.");
                using (var rendered = new System.Drawing.Bitmap(preview.Width, preview.Height))
                    preview.DrawToBitmap(rendered, preview.ClientRectangle);
                double accepted = guiFps, delivery = cleanFps, decoded = decodeMs, transfer = transferMs;
                double age = studioAgeMs, paint = preview.LastPaintMs;
                engine.TerminateForValidation();
                await Until(() => engine == null, 5000, "worker termination");
                AssertBlackOutput();
                File.WriteAllText(result, new JavaScriptSerializer { MaxJsonLength = int.MaxValue }.Serialize(new {
                    result = "passed", input = "procedural avatar and generated replay",
                    cases = new[] { "start via FLUXFORM.exe", "preference backup recovery", "startup black",
                        "SPECTRIX live-start suppression",
                        "SimSwap clean window", "soft appearance edit zero-blackout",
                        "strict appearance blackout", "identity preview capture", "makeup-only identity switch",
                        "configuration identity switch", "baseline identity restoration", "face occlusion blackout",
                        "simulated disconnect and recovery", "worker termination black" },
                    physical_endpoints = physical, virtual_endpoints = virtualEndpoints, metrics = measured, metric_history = metricHistory,
                    studio_fps = accepted, clean_window_fps = delivery,
                    last_decode_ms = decoded, last_transfer_ms = transfer, last_end_to_end_ms = age, last_paint_ms = paint }));
            }
            catch (Exception exception)
            {
                File.WriteAllText(result, exception.ToString() + "\r\n" + status.Text + "\r\n" +
                    (engine == null ? "" : engine.DiagnosticTail()));
                Environment.ExitCode = 2;
            }
            finally { Close(); }
        }

        private string MetricText(string key)
        {
            object value;
            return metrics != null && metrics.TryGetValue(key, out value) && value != null
                ? Convert.ToString(value, System.Globalization.CultureInfo.InvariantCulture) : "null";
        }

        private string ContinuitySnapshot(string label)
        {
            long now = Stopwatch.GetTimestamp();
            double previewRemaining = preview.Frame == null ? 0 :
                (preview.FrameUntil - now) * 1000.0 / Stopwatch.Frequency;
            double outputRemaining = output == null || !output.HasFrame ? 0 :
                (output.FrameUntil - now) * 1000.0 / Stopwatch.Frequency;
            return label +
                ": preview_frame=" + (preview.Frame != null) +
                " preview_seq=" + preview.FrameSequence +
                " preview_gen=" + preview.FrameGeneration +
                " preview_deadline_ms=" + previewRemaining.ToString("F1", System.Globalization.CultureInfo.InvariantCulture) +
                " output_frame=" + (output != null && output.HasFrame) +
                " output_seq=" + (output == null ? -1 : output.FrameSequence) +
                " output_gen=" + (output == null ? -1 : output.FrameGeneration) +
                " output_deadline_ms=" + outputRemaining.ToString("F1", System.Globalization.CultureInfo.InvariantCulture) +
                " identity_transition=" + identityVisualTransitionActive +
                " preview_transition=" + preview.IsIdentityTransitionActive +
                " output_transition=" + (output != null && output.IsIdentityTransitionActive) +
                " applying=" + applying +
                " engine_state=" + (engine == null ? "null" : engine.State) +
                " engine_error=" + (engine == null ? "null" : engine.Error) +
                " requested_rev=" + (engine == null ? -1 : engine.RequestedRevision) +
                " applied_rev=" + (engine == null ? -1 : engine.AppliedRevision) +
                " min_rev=" + (engine == null ? -1 : engine.MinAcceptedRevision) +
                " expected_avatar=" + (engine == null ? -1 : engine.ExpectedAvatarGeneration) +
                " applied_avatar=" + (engine == null ? -1 : engine.AppliedAvatarGeneration) +
                " last_rev_latency_ms=" + (engine == null || engine.LastRevisionLatencyMs == null ? "null" :
                    engine.LastRevisionLatencyMs.Value.ToString("F1", System.Globalization.CultureInfo.InvariantCulture)) +
                " wire_received_fps=" + MetricText("wire_received_fps") +
                " wire_accepted_fps=" + MetricText("wire_accepted_fps") +
                " wire_expired=" + MetricText("wire_expired") +
                " wire_revision_skips=" + MetricText("wire_revision_skips") +
                " wire_invalid=" + MetricText("wire_invalid") +
                " wire_overwritten=" + MetricText("wire_overwritten") +
                " wire_pool_empty=" + MetricText("wire_pool_empty") +
                " wire_interval_p99_ms=" + MetricText("wire_interval_p99_ms") +
                " capture_fps=" + MetricText("capture") +
                " processed_fps=" + MetricText("processed");
        }

        private void AssertTransformedFpsVisible(Dictionary<string, object> row)
        {
            if (row == null || !row.ContainsKey("transformed_fps") || row["transformed_fps"] == null ||
                Convert.ToDouble(row["transformed_fps"], CultureInfo.InvariantCulture) <= 0 ||
                Math.Abs(Convert.ToDouble(row["processed"], CultureInfo.InvariantCulture) -
                    Convert.ToDouble(row["transformed_fps"], CultureInfo.InvariantCulture)) > .01)
                throw new InvalidOperationException("Telemetry does not expose transformed_fps as the exact processed-rate alias.");
            if (studioMeta.Text.IndexOf("Capture ", StringComparison.Ordinal) < 0 ||
                studioMeta.Text.IndexOf("Transform ", StringComparison.Ordinal) < 0)
                throw new InvalidOperationException("Studio chrome does not label capture and transformation FPS separately: " + studioMeta.Text);
        }

        private void AssertIdentityBlurHoldStarted(string label)
        {
            if (!identityAvatarTransitionOutputHeld || !identityAvatarTransitionPreviewHeld)
                throw new InvalidOperationException(ContinuitySnapshot(label));
        }

        private void AssertIdentityBlurHold(string label)
        {
            if (!identityVisualTransitionActive || !preview.IsIdentityTransitionActive ||
                output == null || !output.HasFrame || !output.IsIdentityTransitionActive)
                throw new InvalidOperationException(ContinuitySnapshot(label));
            int nonBlack;
            if (output.IsEntirelyBlack(out nonBlack))
                throw new InvalidOperationException(ContinuitySnapshot(label + " (veil was black)"));
        }

        private async Task<bool> UntilIdentityTransitionComplete(int timeout, string label)
        {
            bool fadeObserved = false;
            await Until(() => {
                if (preview.IsIdentityTransitionFading ||
                    (output != null && output.IsIdentityTransitionFading)) fadeObserved = true;
                return !preview.IsIdentityTransitionActive &&
                    (output == null || !output.IsIdentityTransitionActive);
            }, timeout, label);
            return fadeObserved;
        }

        private int MetricInt(string key)
        {
            object value;
            return metrics != null && metrics.TryGetValue(key, out value) && value != null
                ? Convert.ToInt32(value) : -1;
        }

        private double MetricDouble(string key)
        {
            object value;
            return metrics != null && metrics.TryGetValue(key, out value) && value != null
                ? Convert.ToDouble(value) : double.NaN;
        }

        private string blemishDiagnostic;

        private async Task BlemishUiTest(string[] args)
        {
            string result = args[7];
            try
            {
                python = args[1];
                source = args[2];
                rc3 = args[3];
                replayWorker = args[4];
                avatar = args[5];
                replayTarget = args[6];
                lastCameraId = "cam-" + new string('0', 24);
                lastCameraBackend = "msmf";
                var cases = new List<string>();
                camera = new CameraChoice { Id = lastCameraId, Backend = lastCameraBackend,
                    Name = "Generated replay" };
                OpenOutput();
                AssertBlackOutput();
                Start(false);
                await Until(() => preview.Frame != null && output != null && output.HasFrame, 65000,
                    "live replacement output for blemish UI test");
                cases.Add("live non-synthetic replacement established");

                geometry["cosmetrix_enabled"] = true;
                geometry["complexion_blemish_enabled"] = true;
                geometry["complexion_blemish_mode"] = "manual";
                geometry["complexion_blemish_strength"] = 80.0;
                geometry["complexion_blemish_texture"] = 90.0;
                geometry["complexion_blemish_brush_size"] = 100.0;
                Changed();
                await Until(() => engine.AppliedRevision >= engine.RequestedRevision &&
                    MetricInt("dermatrix_active") == 1, 10000, "DERMATRIX manual configuration");
                cases.Add("manual DERMATRIX configuration applied");

                // Validate the controls in the normal All refinement page, the same
                // surface shown in the user report rather than a test-only page name.
                // PRISMATIX IV: the full parameter list lives under the All
                // parameters disclosure of Edit look › Refinement.
                refinementAllOpen = true;
                Navigate("Refinement");
                await Until(() => blemishMarkButton != null && !blemishMarkButton.IsDisposed,
                    3000, "manual controls in general refinement view");
                UpdateBlemishControlState();
                await Until(() => blemishMarkButton.Enabled, 6000,
                    "Mark blemishes enablement after the soft-revision continuity hold");
                if (blemishClearButton == null || !blemishClearButton.Enabled)
                    throw new InvalidOperationException("Clear marks is unavailable in the live session.");
                cases.Add("manual controls visible and live-enabled in general Refinement view");

                long overlayBefore = blemishOverlayPaints;
                SendMessage(blemishMarkButton.Handle, 0x00F5, IntPtr.Zero, IntPtr.Zero);
                await Until(() => blemishPickArmed, 2000, "mark-mode button activation");
                if (preview.Cursor != Cursors.Cross)
                    throw new InvalidOperationException("Arming mark mode did not expose the crosshair cursor.");
                await Until(() => blemishOverlayPaints > overlayBefore, 3000,
                    "mark-mode overlay paint");
                cases.Add("real button mouse message arms mark mode and paints the reticle overlay");

                Point target = PreviewClientFromFrame(0.44, 0.56);
                int revision = engine.RequestedRevision;
                long pixelSequence = preview.FrameSequence;
                double clickDelta = 0;
                var deltaSeries = new List<string>();
                using (var before = (Bitmap)preview.Frame.Clone())
                {
                    SendMouseClick(preview, target, false);
                    await Until(() => engine.AppliedRevision > revision, 6000, "left-click blemish acknowledgement");
                    await Until(() => MetricInt("dermatrix_manual_targets") >= 1, 9000,
                        "left-click manual target telemetry");
                    // Progressive observation: the healing render propagates through
                    // the pipeline at machine-dependent latency.  Measure at multiple
                    // same-phase checkpoints — the pass threshold never moves, the
                    // observation window acknowledges CPU-scale inference.  The series
                    // itself is evidence: a rising curve proves propagation latency,
                    // a flat zero series proves structural absence.
                    foreach (int checkpoint in new[] { 36, 72, 108, 144 })
                    {
                        await Until(() => preview.Frame != null &&
                            preview.FrameSequence >= pixelSequence + checkpoint &&
                            (preview.FrameSequence - pixelSequence) % 9 == 0, 14000,
                            "same-phase healed preview frame +" + checkpoint);
                        using (var after = (Bitmap)preview.Frame.Clone())
                        {
                            double delta = MeanBitmapDifference(before, after, 0.44, 0.56, 22);
                            deltaSeries.Add("+" + checkpoint + ":" + delta.ToString("0.000", CultureInfo.InvariantCulture));
                            if (delta > clickDelta)
                            {
                                clickDelta = delta;
                                if (clickDelta >= 2.0) break;
                            }
                            if (checkpoint == 144 && clickDelta < 2.0)
                            {
                                blemishDiagnostic = BitmapDifferenceScan(before, after);
                                // Frame evidence: the exact bitmaps under measurement,
                                // saved beside the result so the face position versus
                                // the click position can be inspected directly.
                                try
                                {
                                    string dumpDir = System.IO.Path.GetDirectoryName(result);
                                    before.Save(System.IO.Path.Combine(dumpDir, "blemish-before.png"));
                                    after.Save(System.IO.Path.Combine(dumpDir, "blemish-after.png"));
                                    blemishDiagnostic += " — frames saved";
                                }
                                catch { }
                            }
                        }
                    }
                }
                if (clickDelta < 2.0)
                    throw new InvalidOperationException("Preview click produced no measurable healed-pixel difference: " + clickDelta +
                        " — series " + string.Join(" ", deltaSeries.ToArray()) +
                        (blemishDiagnostic == null ? "" : " — " + blemishDiagnostic));
                cases.Add("Studio-preview left mouse message adds a manual target with measured visible healing (series " +
                    string.Join(" ", deltaSeries.ToArray()) + ")");

                revision = engine.RequestedRevision;
                SendMouseClick(preview, target, true);
                await Until(() => engine.AppliedRevision > revision, 6000, "right-click blemish acknowledgement");
                await Until(() => MetricInt("dermatrix_manual_targets") == 0, 9000,
                    "right-click manual removal telemetry");
                cases.Add("Studio-preview right mouse message removes the nearest target");

                revision = engine.RequestedRevision;
                SendMouseClick(preview, target, false);
                await Until(() => engine.AppliedRevision > revision, 6000, "re-add blemish acknowledgement");
                await Until(() => MetricInt("dermatrix_manual_targets") >= 1, 9000,
                    "re-add manual target telemetry");
                revision = engine.RequestedRevision;
                SendMessage(blemishClearButton.Handle, 0x00F5, IntPtr.Zero, IntPtr.Zero);
                await Until(() => engine.AppliedRevision > revision, 6000, "clear blemish acknowledgement");
                await Until(() => MetricInt("dermatrix_manual_targets") == 0, 9000,
                    "clear manual target telemetry");
                cases.Add("Clear marks button clears the machine-local target set");

                SendMessage(blemishMarkButton.Handle, 0x00F5, IntPtr.Zero, IntPtr.Zero);
                await Until(() => !blemishPickArmed, 2000, "mark-mode button deactivation");
                cases.Add("mark mode exits cleanly");

                File.WriteAllText(result, new JavaScriptSerializer { MaxJsonLength = int.MaxValue }.Serialize(new {
                    result = "passed", cases,
                    click_roi_delta = clickDelta,
                    manual_targets = MetricInt("dermatrix_manual_targets"),
                    last_action = metrics != null && metrics.ContainsKey("dermatrix_last_action") ? metrics["dermatrix_last_action"] : null,
                    metrics }));
            }
            catch (Exception exception)
            {
                File.WriteAllText(result, exception.ToString() + "\r\n" + status.Text + "\r\n" +
                    (engine == null ? "" : engine.DiagnosticTail()));
                Environment.ExitCode = 2;
            }
            finally { Close(); }
        }

        private async Task Alpha2Test(string[] args)
        {
            string result = args[7];
            string avatar2 = args[6];
            try
            {
                python = args[1];
                source = args[2];
                rc3 = args[3];
                replayWorker = args[4];
                avatar = args[5];
                replayTarget = args[6];
                lastCameraId = "cam-" + new string('0', 24);
                lastCameraBackend = "msmf";
                // Repeated 1.2 s occlusion windows from t = 35 s drive the
                // output-policy phase; phases 1-4 finish well before then.
                var spans = new List<string>();
                for (int at = 35; at <= 105; at += 5)
                    spans.Add("[" + at + "," + (at + 1.2).ToString("F1",
                        System.Globalization.CultureInfo.InvariantCulture) + "]");
                Environment.SetEnvironmentVariable("FLUXFORM_REPLAY_PLAN",
                    "{\"windows\":[" + string.Join(",", spans) + "],\"duration\":115}");
                var anomalies = new List<string>();
                var cases = new List<string>();
                var freshnessEvidence = new Dictionary<string, object>();
                camera = new CameraChoice { Id = lastCameraId, Backend = lastCameraBackend, Name = "Generated replay" };
                OpenOutput();
                AssertBlackOutput();
                Start(false);
                int workerPid = engine.ProcessId;
                await Until(() => preview.Frame != null && output.HasFrame, 65000, "SimSwap GUI frame");
                await Until(() => metrics != null && metrics.ContainsKey("stabilizer_resets"),
                    12000, "alpha2 worker telemetry");
                cases.Add("alpha2 telemetry surface");
                await Until(() => preview.Frame != null && output.HasFrame &&
                    metrics != null && metrics.ContainsKey("wire_accepted_fps") &&
                    Convert.ToDouble(metrics["wire_accepted_fps"]) >= 5.0,
                    15000, "stable live stream before soft sculpting");
                await Task.Delay(500);
                if (preview.Frame == null || !output.HasFrame)
                    throw new InvalidOperationException(ContinuitySnapshot("Live stream did not remain stable before soft sculpting"));
                cases.Add("stable live stream established before soft sculpting");

                // 1 — soft live sculpting: zero blackout, zero command-caused
                // stabilizer resets. Transient detector misses legitimately
                // reset the stabilizer via neotrix.prepare, so resets are
                // attributed against the tracking counters the worker reports.
                int baseResets = MetricInt("stabilizer_resets");
                int baseLosses = MetricInt("neotrix_tracking_loss") +
                    MetricInt("neotrix_unsupported_tracking") + MetricInt("neotrix_capture_session_resets");
                if (baseResets < 0 || baseLosses < 0)
                    throw new InvalidOperationException("Missing stabilizer/tracking telemetry.");
                for (int i = 0; i < 5; i++)
                {
                    geometry["jaw_width"] = -20 - i * 3;
                    geometry["look_warmth"] = 10 + i * 4;
                    geometry["eye_fx_width"] = 15 + i * 2;
                    Changed();
                    if (applying)
                        throw new InvalidOperationException("Soft edit raised the applying barrier.");
                    await Task.Delay(300);
                    if (preview.Frame == null || !output.HasFrame)
                        throw new InvalidOperationException(ContinuitySnapshot("Soft live sculpting blacked the output"));
                }
                int requestedBeforeBurst = engine.RequestedRevision;
                for (int i = 0; i < 10; i++)
                {
                    geometry["jaw_width"] = -40 - i;
                    Changed();
                    await Task.Delay(12);
                }
                await Until(() => engine.AppliedRevision >= engine.RequestedRevision, 3000,
                    "soft revision catch-up");
                if (engine.RequestedRevision - requestedBeforeBurst > 3)
                    anomalies.Add("applyClock dispatched " +
                        (engine.RequestedRevision - requestedBeforeBurst) + " revisions in one drag burst");
                if (engine.LastRevisionLatencyMs == null)
                    throw new InvalidOperationException("No revision acknowledgment latency was recorded.");
                double latency = engine.LastRevisionLatencyMs.Value;
                if (latency >= 300)
                    anomalies.Add("soft revision latency " + latency.ToString("F1") + " ms >= 300 ms");
                await Task.Delay(1400);
                int resetDelta = MetricInt("stabilizer_resets") - baseResets;
                int lossDelta = MetricInt("neotrix_tracking_loss") +
                    MetricInt("neotrix_unsupported_tracking") + MetricInt("neotrix_capture_session_resets") - baseLosses;
                if (resetDelta > lossDelta)
                    throw new InvalidOperationException("Soft revisions reset the temporal stabilizer: " +
                        resetDelta + " resets vs " + lossDelta + " tracking events.");
                if (resetDelta > 0)
                    anomalies.Add(resetDelta + " tracking-driven stabilizer reset(s) during the soft phase");
                cases.Add("soft live sculpting: zero blackout, " + resetDelta +
                    " stabilizer resets (" + lossDelta + " tracking events), applied latency " +
                    latency.ToString("F1") + " ms");

                // 2 — continuous GPEN precision, live hot-reload, residency benchmark.
                int residentBefore = MetricInt("residency_resident_returned");
                gpen = 42.37m;
                applyBarrier = false;
                applyClock.Stop();
                applyClock.Start();
                await Until(() => MetricDouble("gpen_strength_applied") == 42.37, 8000,
                    "GPEN 42.37 hot-reload");
                await Until(() => MetricInt("residency_consecutive_passes") >= 8 &&
                    MetricInt("residency_resident_returned") > residentBefore, 12000,
                    "GPEN residency return");
                cases.Add("GPEN 42.37 live hot-reload + residency return");
                int auditsBefore = MetricInt("residency_audit_calls");
                // Ten rapid slider steps in ~120 ms must coalesce into a single dispatch.
                for (int i = 0; i < 10; i++)
                {
                    gpen = 60m + i;
                    applyBarrier = false;
                    applyClock.Stop();
                    applyClock.Start();
                    await Task.Delay(12);
                }
                gpen = 71.25m;
                applyClock.Stop();
                applyClock.Start();
                await Until(() => MetricDouble("gpen_strength_applied") == 71.25, 8000,
                    "GPEN 71.25 hot-reload");
                await Until(() => MetricInt("residency_consecutive_passes") >= 8, 12000,
                    "residency return after drag");
                int auditDelta = MetricInt("residency_audit_calls") - auditsBefore;
                if (auditDelta > 16)
                    throw new InvalidOperationException("GPEN drag thrashed the parity audit: " +
                        auditDelta + " audit calls for one coalesced change.");
                cases.Add("GPEN drag coalesced to 71.25: " + auditDelta + " audit calls (one cycle)");

                // 3 — live avatar hot-swap, failure, recovery, rapid convergence.
                // SwitchAvatarLive updates the saved avatar field as a side
                // effect, so keep the original path for the recovery legs.
                string recoveryAvatar = avatar;
                var fullValues = Profiles.Clone(geometry);
                fullValues["look_warmth"] = Profiles.GetInt(geometry, "look_warmth") == 17 ? 19 : 17;
                var fullIdentity = IdentityStore.Create("Alpha identity full switch", fullValues,
                    IdentityStore.PortableReference(root, avatar2), selectedCosmetrixLook, null);
                string fullIdentityPath = IdentityStore.Save(root, fullIdentity);
                ApplyIdentityRecord(fullIdentity, fullIdentityPath, true);
                AssertIdentityBlurHoldStarted("Identity avatar transition did not install the blurred hold at dispatch");
                await Until(() => !identityApplyPending && engine.AppliedAvatarGeneration == engine.ExpectedAvatarGeneration &&
                    output.HasFrame, 40000, "live full identity switch");
                if (!await UntilIdentityTransitionComplete(6000, "full identity transition fade completion"))
                    throw new InvalidOperationException("Full identity switch completed without a visible crossfade.");
                double switchMs = identitySwitchLatencies["full-identity"];
                if (switchMs < 0) throw new InvalidOperationException("Full identity switching latency was not measured.");
                if (engine.ProcessId != workerPid)
                    throw new InvalidOperationException("Avatar switch restarted the worker.");
                cases.Add("live full identity hot-swap in " + switchMs.ToString("F0") +
                    " ms (generation " + engine.AppliedAvatarGeneration + ", same PID)");

                SwitchAvatarLive(Path.Combine(root, "no-such-avatar-ff.png"));
                AssertIdentityBlurHoldStarted("Missing-avatar switch did not retain the blurred hold at dispatch");
                await Until(() => engine.LastRejectedCommand != null, 6000, "missing-file rejection");
                await Task.Delay(1500);
                AssertIdentityBlurHold("Missing-avatar rejection cleared the persistent blurred hold");
                cases.Add("missing avatar rejected, blurred hold persisted");

                string blank = Path.Combine(Path.GetTempPath(),
                    "ff-blank-" + Guid.NewGuid().ToString("N") + ".png");
                try
                {
                    using (var bmp = new System.Drawing.Bitmap(640, 640))
                    {
                        using (var graphics = System.Drawing.Graphics.FromImage(bmp))
                            graphics.Clear(System.Drawing.Color.FromArgb(96, 110, 104));
                        bmp.Save(blank, System.Drawing.Imaging.ImageFormat.Png);
                    }
                    SwitchAvatarLive(blank);
                    AssertIdentityBlurHoldStarted("Faceless-avatar switch did not retain the blurred hold at dispatch");
                    await Task.Delay(2500);
                    AssertIdentityBlurHold("Faceless-avatar rejection cleared the persistent blurred hold");
                    if (engine.LastRejectedCommand == null)
                        anomalies.Add("faceless avatar produced no explicit rejection ack.");
                    cases.Add("faceless avatar rejected, blurred hold persisted");
                }
                finally { try { File.Delete(blank); } catch (IOException) { } }

                var recoveryIdentity = IdentityStore.Create("Alpha identity face recovery", Profiles.Clone(geometry),
                    IdentityStore.PortableReference(root, recoveryAvatar), selectedCosmetrixLook, null);
                string recoveryIdentityPath = IdentityStore.Save(root, recoveryIdentity);
                ApplyIdentityRecord(recoveryIdentity, recoveryIdentityPath, true);
                await Until(() => !identityApplyPending && engine.AppliedAvatarGeneration == engine.ExpectedAvatarGeneration &&
                    output.HasFrame, 40000, "avatar recovery");
                if (!await UntilIdentityTransitionComplete(6000, "recovery identity transition fade completion"))
                    throw new InvalidOperationException("Identity recovery completed without a visible crossfade.");
                if (identitySwitchLatencies["face-model"] < 0)
                    throw new InvalidOperationException("Face-model identity switching latency was not measured.");
                cases.Add("face-model identity recovery after rejections in " +
                    identitySwitchLatencies["face-model"].ToString("F0") + " ms");

                engine.Apply(geometry, true, null, avatar2);
                engine.Apply(geometry, true, null, recoveryAvatar);
                await Until(() => engine.AppliedAvatarGeneration == engine.ExpectedAvatarGeneration &&
                    output.HasFrame, 40000, "rapid avatar convergence");
                cases.Add("rapid successive avatar switches converged to generation " +
                    engine.AppliedAvatarGeneration);

                // 4 — malformed / out-of-range commands reject, never kill the worker.
                var malformed = new Dictionary<string, object> {
                    { "kind", "soft" },
                    { "geometry", new Dictionary<string, object> { { "jaw_width", 999 } } } };
                int rejectedRev = engine.SendCommandForTest(malformed);
                if (rejectedRev < 0)
                    throw new InvalidOperationException("Could not dispatch the test command.");
                await Until(() => engine.LastRejectedCommand != null, 6000, "out-of-range rejection");
                if (engine.AppliedRevision >= rejectedRev)
                    anomalies.Add("a rejected command reported as applied.");
                if (preview.Frame == null || !output.HasFrame)
                    throw new InvalidOperationException("A rejected command disrupted the stream.");
                engine.SendCommandForTest(new Dictionary<string, object> {
                    { "kind", "soft" },
                    { "geometry", new Dictionary<string, object> { { "not_a_control", 5 } } } });
                await Task.Delay(500);
                engine.Apply(geometry, false, null, null);
                await Until(() => engine.AppliedRevision >= engine.RequestedRevision, 5000,
                    "post-rejection apply");
                if (engine.ProcessId != workerPid)
                    throw new InvalidOperationException("Malformed commands killed the worker.");
                cases.Add("invalid commands rejected, stream uninterrupted");

                // Soft revisions must not become a freshness-policy bypass.
                // In Strict and Balanced the last verified frame may continue
                // only to its existing capture+300 ms deadline; no extension
                // or held-marking is permitted.  Continuity and Persistent are
                // tested below as the explicit relaxation policies.
                var savedSoftPolicy = outputPolicy;
                outputPolicy = OutputPolicy.Balanced;
                long softBalancedDeadline = frameUntil;
                bool softBalancedHeld = preview.IsHeldFrame;
                HoldSoftRevisionOutput();
                bool balancedSoftUnextended = frameUntil == softBalancedDeadline &&
                    preview.FrameUntil == softBalancedDeadline && preview.IsHeldFrame == softBalancedHeld;
                outputPolicy = OutputPolicy.Strict;
                long softStrictDeadline = frameUntil;
                bool softStrictHeld = preview.IsHeldFrame;
                HoldSoftRevisionOutput();
                bool strictSoftUnextended = frameUntil == softStrictDeadline &&
                    preview.FrameUntil == softStrictDeadline && preview.IsHeldFrame == softStrictHeld;
                outputPolicy = savedSoftPolicy;
                if (!balancedSoftUnextended || !strictSoftUnextended)
                    throw new InvalidOperationException("Soft revision extended Strict/Balanced freshness deadline: balanced=" +
                        balancedSoftUnextended + " strict=" + strictSoftUnextended);
                cases.Add("soft revisions do not extend Strict/Balanced capture+300 ms deadlines");

                // 5 — all four output policies against scheduled occlusions.
                ApplyOutputPolicy(OutputPolicy.Strict, continuityHoldMs);
                await Until(() => preview.Caption == "Tracking lost" ||
                    preview.Caption == "No verified face replacement", 45000, "strict tracking loss");
                AssertBlackOutput();
                if (preview.IsHeldFrame || output.IsHeldFrame)
                    throw new InvalidOperationException("Strict policy held a frame.");
                cases.Add("strict policy: immediate blackout, zero hold frames");
                await Until(() => preview.Frame != null && output.HasFrame, 10000, "strict recovery");

                ApplyOutputPolicy(OutputPolicy.Balanced, continuityHoldMs);
                await Until(() => preview.IsHeldFrame || status.Text.Contains("holding last"),
                    45000, "balanced hold");
                long balancedHoldObservedQpc = Stopwatch.GetTimestamp();
                long balancedOriginalDeadlineQpc = preview.FrameUntil;
                double balancedRemainingMs = (balancedOriginalDeadlineQpc - balancedHoldObservedQpc) *
                    1000.0 / Stopwatch.Frequency;
                if (balancedRemainingMs <= 0 || balancedRemainingMs > 301)
                    throw new InvalidOperationException("Balanced hold did not begin inside the original capture+300 ms deadline; remaining=" +
                        balancedRemainingMs.ToString("F1", System.Globalization.CultureInfo.InvariantCulture));
                long balancedUnique = output.TotalUniquePaints;
                int uniqueObserveMs = Math.Max(30, Math.Min(140, (int)balancedRemainingMs - 5));
                await Task.Delay(uniqueObserveMs);
                long balancedUniqueAfter = output.TotalUniquePaints;
                bool heldUniqueStable = balancedUniqueAfter == balancedUnique;
                if (!heldUniqueStable)
                    anomalies.Add("held frames counted toward unique clean paints.");
                await Until(() => preview.Frame == null && !output.HasFrame &&
                    (preview.Caption == "Tracking lost" || preview.Caption == "No verified face replacement"),
                    3000, "balanced original capture deadline");
                long balancedClearedQpc = Stopwatch.GetTimestamp();
                double balancedClearErrorMs = (balancedClearedQpc - balancedOriginalDeadlineQpc) *
                    1000.0 / Stopwatch.Frequency;
                if (balancedClearErrorMs < -20 || balancedClearErrorMs > 140)
                    throw new InvalidOperationException("Balanced output did not clear at the original frame deadline; error=" +
                        balancedClearErrorMs.ToString("F1", System.Globalization.CultureInfo.InvariantCulture) + " ms");
                AssertBlackOutput();
                freshnessEvidence["balanced_hold"] = new {
                    remaining_to_original_deadline_ms = balancedRemainingMs,
                    clear_error_ms = balancedClearErrorMs,
                    held_unique_stable = heldUniqueStable,
                    unique_observe_ms = uniqueObserveMs,
                    tolerance_ms = "+140/-20" };
                cases.Add("balanced policy measured: held only until original capture+300 ms deadline (" +
                    balancedRemainingMs.ToString("F1") + " ms remaining, clear error " +
                    balancedClearErrorMs.ToString("F1") + " ms), excluded from unique FPS");
                await Until(() => preview.Frame != null && output.HasFrame, 10000, "balanced recovery");

                ApplyOutputPolicy(OutputPolicy.Continuity, 750);
                await Until(() => preview.IsHeldFrame, 45000, "continuity hold");
                long holdStarted = Stopwatch.GetTimestamp();
                if (!output.IsHeldFrame)
                    anomalies.Add("clean output did not mark the continuity-held frame.");
                await Until(() => !output.HasFrame, 3000, "continuity hold expiry");
                double heldMs = (Stopwatch.GetTimestamp() - holdStarted) * 1000.0 / Stopwatch.Frequency;
                AssertBlackOutput();
                if (heldMs < 400 || heldMs > 1500)
                    anomalies.Add("continuity hold ran " + heldMs.ToString("F0") +
                        " ms against a 750 ms target.");
                cases.Add("continuity policy: held " + heldMs.ToString("F0") +
                    " ms (IsHeldFrame), then black");
                await Until(() => preview.Frame != null && output.HasFrame && !preview.IsHeldFrame,
                    10000, "continuity recovery");

                ApplyOutputPolicy(OutputPolicy.Persistent, continuityHoldMs);
                await Until(() => preview.IsHeldFrame && frameUntil == long.MaxValue &&
                    preview.FrameUntil == long.MaxValue, 45000, "persistent unbounded hold");
                if (frameUntil != long.MaxValue || preview.FrameUntil != long.MaxValue)
                    throw new InvalidOperationException("Persistent policy did not install an unbounded verified-frame hold.");
                await Task.Delay(550);
                if (preview.Frame == null || !output.HasFrame)
                    throw new InvalidOperationException("Persistent policy blacked a verified frame during tracking loss.");
                if (!preview.IsHeldFrame || !output.IsHeldFrame)
                    throw new InvalidOperationException("Persistent verified-frame hold ended before the synthetic occlusion ended.");
                if (frameUntil != long.MaxValue || preview.FrameUntil != long.MaxValue)
                    throw new InvalidOperationException("Persistent verified-frame hold expired.");
                cases.Add("persistent policy: verified frame survived beyond the capture+300 ms deadline");
                await Until(() => preview.Frame != null && output.HasFrame && !preview.IsHeldFrame,
                    10000, "persistent recovery");

                ApplyOutputPolicy(OutputPolicy.Passthrough, continuityHoldMs);
                await Until(() => engine.AppliedRevision >= engine.RequestedRevision &&
                    "passthrough".Equals(Convert.ToString(EffectiveValue(metrics, "output_policy"))),
                    8000, "live camera worker policy acknowledgement");
                await Until(() => preview.Frame != null && output.HasFrame &&
                    preview.IsPassthroughFrame && output.IsPassthroughFrame,
                    45000, "live camera passthrough during tracking loss");
                if (preview.IsHeldFrame || output.IsHeldFrame)
                    throw new InvalidOperationException("Live Camera passthrough was incorrectly marked as a held frame.");
                long passthroughSequence = preview.FrameSequence;
                long passthroughPaints = output.TotalUniquePaints;
                await Task.Delay(450);
                if (preview.FrameSequence <= passthroughSequence)
                    throw new InvalidOperationException("Live Camera output did not advance frame sequence: " +
                        passthroughSequence + " -> " + preview.FrameSequence);
                if (output.TotalUniquePaints <= passthroughPaints)
                    throw new InvalidOperationException("Live Camera clean output did not keep painting fresh frames.");
                if (!status.Text.Contains("Live camera passthrough"))
                    anomalies.Add("local Studio status did not disclose live-camera passthrough.");
                cases.Add("live camera policy: fresh unmodified passthrough frames during tracking loss, no held-frame marking");
                ApplyOutputPolicy(OutputPolicy.Strict, continuityHoldMs);
                await Until(() => preview.Frame == null && !output.HasFrame &&
                    (preview.Caption == "Tracking lost" || preview.Caption == "No verified face replacement"),
                    3000, "strict blackout after live camera");
                AssertBlackOutput();
                cases.Add("switching away from Live Camera blacks active passthrough output");

                // Hard invalidation mid-hold must black both outputs immediately.
                ApplyOutputPolicy(OutputPolicy.Persistent, continuityHoldMs);
                await Until(() => preview.Frame != null && output.HasFrame, 10000, "persistent restart for invalidation");
                await Until(() => preview.IsHeldFrame, 45000, "persistent re-hold for invalidation");
                engine.TerminateForValidation();
                await Until(() => engine == null, 8000, "worker termination");
                AssertBlackOutput();
                cases.Add("hard invalidation (worker termination) broke the persistent hold");

                var measured = new Dictionary<string, object>(metrics ?? new Dictionary<string, object>());
                File.WriteAllText(result, new JavaScriptSerializer { MaxJsonLength = int.MaxValue }.Serialize(new {
                    result = "passed", cases, anomalies,
                    avatar_switch_ms = switchMs, soft_revision_latency_ms = latency,
                    freshness_evidence = freshnessEvidence,
                    gpen_audit_calls_after_drag = auditDelta, continuity_held_ms = heldMs,
                    worker_pid = workerPid, metrics = measured, metric_history = metricHistory }));
            }
            catch (Exception exception)
            {
                File.WriteAllText(result, exception.ToString() + "\r\n" + status.Text + "\r\n" +
                    (engine == null ? "" : engine.DiagnosticTail()) + "\r\nFRAME_TRACE\r\n" +
                    (engine == null ? "" : engine.FrameTraceTail()));
                Environment.ExitCode = 2;
            }
            finally
            {
                Environment.SetEnvironmentVariable("FLUXFORM_REPLAY_PLAN", null);
                Close();
            }
        }

        private static object EffectiveStage(Dictionary<string, object> metrics, string stage)
        {
            object effective, stages, value;
            if (metrics == null || !metrics.TryGetValue("effective_config", out effective) || effective == null)
                return null;
            var config = effective as Dictionary<string, object>;
            if (config == null || !config.TryGetValue("stages", out stages)) return null;
            var table = stages as Dictionary<string, object>;
            return table != null && table.TryGetValue(stage, out value) ? value : null;
        }

        private static object EffectiveValue(Dictionary<string, object> metrics, string key)
        {
            object effective, values, value;
            if (metrics == null || !metrics.TryGetValue("effective_config", out effective) || effective == null)
                return null;
            var config = effective as Dictionary<string, object>;
            if (config == null || !config.TryGetValue("values", out values)) return null;
            var table = values as Dictionary<string, object>;
            return table != null && table.TryGetValue(key, out value) ? value : null;
        }

        private void AssertStage(Dictionary<string, object> metrics, string stage, string expected)
        {
            object actual = EffectiveStage(metrics, stage);
            if (!expected.Equals(Convert.ToString(actual)))
                throw new InvalidOperationException("effective_config stage '" + stage + "' was " +
                    Convert.ToString(actual) + ", expected " + expected);
        }

        // Focused end-to-end regression for the identity-switch visual veil.
        // Unlike the broad alpha2 suite it reaches the hot-swap path without
        // first depending on marginal soft-sculpting freshness jitter, while
        // still using the real worker, SHM stream, Studio preview and clean
        // output STA presenter.
        private async Task IdentityTransitionTest(string[] args)
        {
            string result = args[7];
            string avatar2 = args[6];
            try
            {
                python = args[1];
                source = args[2];
                rc3 = args[3];
                replayWorker = args[4];
                avatar = args[5];
                replayTarget = args[6];
                lastCameraId = "cam-" + new string('0', 24);
                lastCameraBackend = "msmf";
                Environment.SetEnvironmentVariable("FLUXFORM_REPLAY_PLAN",
                    "{\"windows\":[],\"duration\":35}");
                var anomalies = new List<string>();
                var cases = new List<string>();
                camera = new CameraChoice { Id = lastCameraId, Backend = lastCameraBackend, Name = "Generated replay" };
                OpenOutput();
                AssertBlackOutput();
                Start(false);
                await Until(() => {
                    long now = Stopwatch.GetTimestamp();
                    return preview.Frame != null && output.HasFrame &&
                        !preview.IsPassthroughFrame && !output.IsPassthroughFrame &&
                        preview.FrameUntil > now && output.FrameUntil > now;
                }, 65000, "identity transition initial transformed frame");
                cases.Add("stable transformed frame established");
                // Strict mode is the important regression: identity hot-swap is
                // the deliberate exception to its ordinary immediate-black
                // tracking/fault behavior, while stop and non-switch barriers
                // must still fail closed.
                ApplyOutputPolicy(OutputPolicy.Strict, continuityHoldMs);

                string recoveryAvatar = avatar;
                var fullValues = Profiles.Clone(geometry);
                fullValues["look_warmth"] = Profiles.GetInt(geometry, "look_warmth") == 17 ? 19 : 17;
                var fullIdentity = IdentityStore.Create("Identity transition full switch", fullValues,
                    IdentityStore.PortableReference(root, avatar2), selectedCosmetrixLook, null);
                string fullIdentityPath = IdentityStore.Save(root, fullIdentity);
                ApplyIdentityRecord(fullIdentity, fullIdentityPath, true);
                AssertIdentityBlurHoldStarted("full switch did not install the blurred hold");
                await Until(() => !identityApplyPending &&
                    engine.AppliedAvatarGeneration == engine.ExpectedAvatarGeneration && output.HasFrame,
                    40000, "full switch acknowledgment");
                if (!await UntilIdentityTransitionComplete(6000, "full switch fade completion"))
                    throw new InvalidOperationException("Full switch completed without a visible crossfade.");
                if (preview.Frame == null || !output.HasFrame)
                    throw new InvalidOperationException(ContinuitySnapshot("Full switch ended without live output"));
                cases.Add("full identity switch held blur and crossfaded into generation " +
                    engine.AppliedAvatarGeneration);

                SwitchAvatarLive(Path.Combine(root, "no-such-avatar-ff.png"));
                AssertIdentityBlurHoldStarted("missing-file switch did not install the blurred hold");
                await Until(() => engine.LastRejectedCommand != null, 6000, "missing-file rejection");
                await Task.Delay(1200);
                AssertIdentityBlurHold("missing-file rejection did not preserve the blurred hold");
                cases.Add("rejected missing-file identity retained the blurred hold");

                string blank = Path.Combine(Path.GetTempPath(),
                    "ff-blank-" + Guid.NewGuid().ToString("N") + ".png");
                try
                {
                    using (var bmp = new System.Drawing.Bitmap(640, 640))
                    {
                        using (var graphics = System.Drawing.Graphics.FromImage(bmp))
                            graphics.Clear(System.Drawing.Color.FromArgb(96, 110, 104));
                        bmp.Save(blank, System.Drawing.Imaging.ImageFormat.Png);
                    }
                    SwitchAvatarLive(blank);
                    AssertIdentityBlurHoldStarted("faceless switch did not install the blurred hold");
                    await Task.Delay(1800);
                    AssertIdentityBlurHold("faceless rejection did not preserve the blurred hold");
                    if (engine.LastRejectedCommand == null)
                        anomalies.Add("faceless avatar produced no explicit rejection ack.");
                    cases.Add("rejected faceless identity retained the blurred hold");
                }
                finally { try { File.Delete(blank); } catch (IOException) { } }

                var recoveryIdentity = IdentityStore.Create("Identity transition recovery", Profiles.Clone(geometry),
                    IdentityStore.PortableReference(root, recoveryAvatar), selectedCosmetrixLook, null);
                string recoveryIdentityPath = IdentityStore.Save(root, recoveryIdentity);
                AssignIdentityToCue(recoveryIdentity, 0);
                ActivateDirectorCue(0);
                AssertIdentityBlurHoldStarted("director cue recovery switch did not preserve the blurred hold");
                await Until(() => !identityApplyPending &&
                    engine.AppliedAvatarGeneration == engine.ExpectedAvatarGeneration && output.HasFrame,
                    40000, "recovery acknowledgment");
                if (!await UntilIdentityTransitionComplete(6000, "recovery fade completion"))
                    throw new InvalidOperationException("Identity recovery completed without a visible crossfade.");
                cases.Add("director cue recovery crossfaded out of the persistent rejection hold");

                Stop();
                AssertBlackOutput();
                cases.Add("explicit stop still failed closed to black");
                var measured = new Dictionary<string, object>(metrics ?? new Dictionary<string, object>());
                File.WriteAllText(result, new JavaScriptSerializer { MaxJsonLength = int.MaxValue }.Serialize(new {
                    result = "passed", cases, anomalies,
                    metrics = measured, metric_history = metricHistory }));
            }
            catch (Exception exception)
            {
                File.WriteAllText(result, exception.ToString() + "\r\n" + status.Text + "\r\n" +
                    (engine == null ? "" : engine.DiagnosticTail()) + "\r\nFRAME_TRACE\r\n" +
                    (engine == null ? "" : engine.FrameTraceTail()));
                Environment.ExitCode = 2;
            }
            finally
            {
                Environment.SetEnvironmentVariable("FLUXFORM_REPLAY_PLAN", null);
                Close();
            }
        }

        // 0.3.0-a3 — AESTHETRIX synthesis: single registry, schema v2 profiles,
        // semantic UNLEASHED import and the full live control surface.
        private static void InvokeVideoMouse(VideoSurface surface, string method, MouseEventArgs args)
        {
            var target = typeof(VideoSurface).GetMethod(method,
                System.Reflection.BindingFlags.NonPublic | System.Reflection.BindingFlags.Instance);
            if (target == null) throw new InvalidOperationException("VideoSurface input method missing: " + method);
            target.Invoke(surface, new object[] { args });
        }

        private static void PaintVideoSurface(VideoSurface surface, Bitmap target)
        {
            using (var graphics = Graphics.FromImage(target))
            using (var args = new PaintEventArgs(graphics, new Rectangle(0, 0, target.Width, target.Height)))
            {
                var method = typeof(VideoSurface).GetMethod("OnPaint",
                    System.Reflection.BindingFlags.NonPublic | System.Reflection.BindingFlags.Instance);
                if (method == null) throw new InvalidOperationException("VideoSurface paint method missing.");
                method.Invoke(surface, new object[] { args });
            }
        }

        // Voice model load progress: the chip's fraction clamps to 0..1 and
        // any negative/NaN value hides the track; the busy spinner never runs
        // while the chip is hidden.
        private void ValidateVoiceLoadProgress(List<string> cases)
        {
            using (var chip = new StatusChip())
            {
                chip.Progress = 2;
                if (chip.Progress != 1) throw new InvalidOperationException("StatusChip progress did not clamp to 1.");
                chip.Progress = -5;
                if (chip.Progress != -1) throw new InvalidOperationException("StatusChip negative progress did not hide the track.");
                chip.Progress = double.NaN;
                if (chip.Progress != -1) throw new InvalidOperationException("StatusChip NaN progress did not hide the track.");
                chip.Progress = .5;
                chip.Set("Loading voice model", PrismTone.Busy);
                if (chip.Progress != .5) throw new InvalidOperationException("StatusChip progress was reset by a tone change.");
            }
            cases.Add("voice load progress: StatusChip fraction clamps, hides on negative/NaN, survives busy tone changes");
        }

        // Split-comparison state machine and compositing geometry.  The probe
        // uses native-size frames so the left/right pixel assertions are exact
        // and independent of DPI scaling or interpolation.
        private void ValidateSplitCompareAuthoring(List<string> cases)
        {
            using (var surface = new VideoSurface {
                    Width = 160, Height = 90, NativeSize = true, SplitCompareEnabled = true })
            {
                byte[] transformedBytes = new byte[160 * 90 * 3], rawBytes = new byte[160 * 90 * 3];
                for (int i = 0; i < transformedBytes.Length; i += 3)
                {
                    transformedBytes[i] = 0; transformedBytes[i + 1] = 255; transformedBytes[i + 2] = 0;
                    rawBytes[i] = 0; rawBytes[i + 1] = 0; rawBytes[i + 2] = 255;
                }
                var transformed = surface.BeginUpdate(160, 90);
                var raw = surface.BeginReferenceUpdate(160, 90);
                VideoSurface.FillBitmap(transformed, transformedBytes, 160, 90, 480);
                VideoSurface.FillBitmap(raw, rawBytes, 160, 90, 480);
                surface.CommitFrame(10, 2, false, long.MaxValue);
                if (!surface.HasSplitReference)
                    throw new InvalidOperationException("Split reference did not pair with its transformed frame.");

                surface.SplitPosition = .5;
                using (var pixels = new Bitmap(160, 90))
                {
                    PaintVideoSurface(surface, pixels);
                    Color left = pixels.GetPixel(20, 45), right = pixels.GetPixel(140, 45);
                    if (left.R < 200 || left.G > 30 || left.B > 30)
                        throw new InvalidOperationException("Split left side did not render the raw reference.");
                    if (right.G < 200 || right.R > 30 || right.B > 30)
                        throw new InvalidOperationException("Split right side did not render the transformed frame.");
                }

                InvokeVideoMouse(surface, "OnMouseDown", new MouseEventArgs(MouseButtons.Left, 1, 80, 45, 0));
                if (!surface.SplitDragInProgress)
                    throw new InvalidOperationException("Split divider did not capture a drag.");
                InvokeVideoMouse(surface, "OnMouseMove", new MouseEventArgs(MouseButtons.Left, 1, 120, 45, 0));
                if (Math.Abs(surface.SplitPosition - .75) > .001)
                    throw new InvalidOperationException("Split divider drag produced " + surface.SplitPosition.ToString(CultureInfo.InvariantCulture) + ", expected 0.75.");
                InvokeVideoMouse(surface, "OnMouseUp", new MouseEventArgs(MouseButtons.Left, 1, 120, 45, 0));
                if (surface.SplitDragInProgress)
                    throw new InvalidOperationException("Split divider drag did not end on mouse-up.");
                InvokeVideoMouse(surface, "OnMouseMove", new MouseEventArgs(MouseButtons.None, 0, 120, 45, 0));
                surface.StepSplitFade(1);
                if (surface.SplitOverlayAlpha < .99)
                    throw new InvalidOperationException("Divider did not reveal at the pointer.");
                surface.SplitPosition = .05;
                InvokeVideoMouse(surface, "OnMouseMove", new MouseEventArgs(MouseButtons.None, 0, 150, 45, 0));
                surface.StepSplitFade(1);
                if (Math.Abs(surface.SplitOverlayAlpha - .5) > .03)
                    throw new InvalidOperationException("Divider fade-out was not about two seconds: alpha " + surface.SplitOverlayAlpha.ToString(CultureInfo.InvariantCulture) + " after one second.");
                surface.StepSplitFade(1);
                if (surface.SplitOverlayAlpha > .01)
                    throw new InvalidOperationException("Divider did not fully fade after the pointer left its proximity band.");

                surface.SplitPosition = 1.5;
                if (Math.Abs(surface.SplitPosition - .95) > .001)
                    throw new InvalidOperationException("Split position did not clamp to the upper drag bound.");
                surface.SplitPosition = .5;
                surface.Mirror = true;
                using (var pixels = new Bitmap(160, 90))
                {
                    PaintVideoSurface(surface, pixels);
                    Color left = pixels.GetPixel(20, 45), right = pixels.GetPixel(140, 45);
                    if (left.R < 200 || right.G < 200)
                        throw new InvalidOperationException("Mirrored split comparison did not preserve raw-left/transformed-right regions.");
                }
                surface.Mirror = false;

                var next = surface.BeginUpdate(160, 90);
                VideoSurface.FillBitmap(next, transformedBytes, 160, 90, 480);
                surface.CommitFrame(11, 2, false, long.MaxValue);
                if (surface.HasSplitReference)
                    throw new InvalidOperationException("A transformed frame without a same-capture reference retained a stale split reference.");

                surface.SplitCompareEnabled = false;
                using (var pixels = new Bitmap(160, 90))
                {
                    PaintVideoSurface(surface, pixels);
                    Color left = pixels.GetPixel(20, 45);
                    if (left.G < 200 || left.R > 30)
                        throw new InvalidOperationException("Disabling split comparison did not restore full-frame transformed rendering.");
                }
                cases.Add("split comparison: same-capture pairing, raw/transformed compositing, drag bounds, mirror behavior and stale-reference rejection verified");
            }
        }

        // Deterministic refinement-authoring invariants: atomic master switch,
        // subsystem preset application/detection and the saved-look library.
        // Runs in-process against the real Portal state machine; geometry state
        // and undo history are restored afterwards.  Shared by --alpha3-test
        // (which continues into the live GPU session) and the lightweight
        // --authoring-test harness that needs no camera, engine or GPU.
        private void ValidateRefinementAuthoring(List<string> cases)
        {
            var geometryBackup = Profiles.Clone(geometry);
            try
            {
                geometry = Profiles.Neutral();
                ClearAppearanceHistory();
                SetRefinementMasterEnabled(false);
                if (Profiles.GetBool(geometry, "neotrix_enabled") || Profiles.GetBool(geometry, "refinement_enabled"))
                    throw new InvalidOperationException("Refinement master switch did not disable both masters.");
                if (undoStack.Count != 1)
                    throw new InvalidOperationException("Refinement master switch was not one undoable edit, undo depth " + undoStack.Count + ".");
                if (!UndoAppearance() || !Profiles.GetBool(geometry, "neotrix_enabled") || !Profiles.GetBool(geometry, "refinement_enabled"))
                    throw new InvalidOperationException("One undo did not restore both refinement masters.");
                if (!RedoAppearance() || Profiles.GetBool(geometry, "neotrix_enabled") || Profiles.GetBool(geometry, "refinement_enabled"))
                    throw new InvalidOperationException("One redo did not re-disable both refinement masters.");
                UndoAppearance();
                cases.Add("refinement master switch: both masters move as one atomic undo/redo edit");

                ClearAppearanceHistory();
                if (!ApplySubsystemPreset("neotrix", "conservative"))
                    throw new InvalidOperationException("NEOTRIX conservative preset did not apply.");
                if (Profiles.GetInt(geometry, "eye_width") != 9 || Profiles.GetInt(geometry, "jaw_width") != -10 ||
                    Profiles.GetInt(geometry, "chin_length") != -9)
                    throw new InvalidOperationException("NEOTRIX conservative preset values did not land.");
                if (!string.Equals(DetectSubsystemPreset("neotrix"), "conservative", StringComparison.Ordinal))
                    throw new InvalidOperationException("Preset detection did not recognise conservative, got " + DetectSubsystemPreset("neotrix") + ".");
                if (undoStack.Count != 1)
                    throw new InvalidOperationException("Subsystem preset was not one undoable edit, undo depth " + undoStack.Count + ".");
                ParamChanged("eye_width", 11);
                if (!string.Equals(DetectSubsystemPreset("neotrix"), "Custom", StringComparison.Ordinal))
                    throw new InvalidOperationException("Manual tweak did not degrade preset detection to Custom.");
                UndoAppearance();
                if (!string.Equals(DetectSubsystemPreset("neotrix"), "conservative", StringComparison.Ordinal))
                    throw new InvalidOperationException("Undoing the manual tweak did not restore conservative detection.");
                UndoAppearance();
                if (Profiles.GetInt(geometry, "jaw_width") != 0 || Profiles.GetInt(geometry, "eye_width") != 0)
                    throw new InvalidOperationException("One undo did not revert the whole preset batch to neutral.");
                cases.Add("subsystem presets: apply/detect/Custom degradation/single-step undo verified");

                ClearAppearanceHistory();
                if (!ApplySubsystemPreset("fluxshadow", "Soft") || Profiles.GetInt(geometry, "fluxshadow_strength") != 60 ||
                    !string.Equals(DetectSubsystemPreset("fluxshadow"), "Soft", StringComparison.Ordinal))
                    throw new InvalidOperationException("fluxshadow scalar preset apply/detect failed.");
                if (!ApplySubsystemPreset("color_match", "Subtle") ||
                    !string.Equals(Profiles.GetString(geometry, "color_match_mode"), "subtle", StringComparison.Ordinal) ||
                    Profiles.GetInt(geometry, "color_match_strength") != 40 ||
                    !string.Equals(DetectSubsystemPreset("color_match"), "Subtle", StringComparison.Ordinal))
                    throw new InvalidOperationException("color_match scalar preset apply/detect failed (incl. strength auto-raise).");
                cases.Add("scalar presets: fluxshadow + color match apply/detect verified");

                // A subsystem preset applied while the refinement master is off
                // must restore the master — otherwise the engine gates the whole
                // path and the preset silently does nothing.
                ClearAppearanceHistory();
                Profiles.Set(geometry, "refinement_enabled", false);
                Profiles.Set(geometry, "liptrix_enabled", false);
                if (!ApplySubsystemPreset("liptrix", "natural"))
                    throw new InvalidOperationException("LIPTRIX natural preset did not apply.");
                if (!Profiles.GetBool(geometry, "liptrix_enabled") || !Profiles.GetBool(geometry, "refinement_enabled"))
                    throw new InvalidOperationException("LIPTRIX preset did not restore the switches its effect requires.");
                if (undoStack.Count != 1)
                    throw new InvalidOperationException("LIPTRIX preset with switch restoration was not one undoable edit.");
                UndoAppearance();
                if (Profiles.GetBool(geometry, "liptrix_enabled") || Profiles.GetBool(geometry, "refinement_enabled"))
                    throw new InvalidOperationException("One undo did not restore the pre-preset switch state.");
                cases.Add("subsystem presets restore the refinement master their effect requires, undoable in one step");

                ClearAppearanceHistory();
                ApplyCosmetrixLook("Natural");
                if (!string.Equals(DetectCosmetrixLook(), "Natural", StringComparison.Ordinal))
                    throw new InvalidOperationException("Built-in look detection failed, got " + DetectCosmetrixLook() + ".");
                if (undoStack.Count != 1)
                    throw new InvalidOperationException("Cosmetic look apply was not one undoable edit.");
                int tweaked = Profiles.GetInt(geometry, "complexion_foundation_intensity") + 5;
                ParamChanged("complexion_foundation_intensity", Math.Min(100, tweaked));
                if (!string.Equals(DetectCosmetrixLook(), "Custom", StringComparison.Ordinal))
                    throw new InvalidOperationException("Cosmetic tweak did not degrade look detection to Custom.");
                string probeName = "Alpha3Probe";
                string probePath = Path.Combine(CosmeticLooksFolder, LookFileName(probeName));
                try
                {
                    WriteCosmetrixLookFile(probeName, probePath);
                    if (!File.Exists(probePath) || !CustomCosmetrixLooks().Contains(probeName))
                        throw new InvalidOperationException("Saved look did not appear in the library.");
                    if (!string.Equals(DetectCosmetrixLook(), probeName, StringComparison.Ordinal))
                        throw new InvalidOperationException("Saved look was not detected as current, got " + DetectCosmetrixLook() + ".");
                    ApplyCosmetrixLook("Bare");
                    if (!string.Equals(DetectCosmetrixLook(), "Bare", StringComparison.Ordinal))
                        throw new InvalidOperationException("Bare look detection failed after leaving the saved look.");
                    ApplyCosmetrixLook(probeName);
                    if (Profiles.GetInt(geometry, "complexion_foundation_intensity") != Math.Min(100, tweaked))
                        throw new InvalidOperationException("Re-applying the saved look did not restore its values. Expected " +
                            Math.Min(100, tweaked).ToString(CultureInfo.InvariantCulture) + ", got " +
                            Profiles.GetInt(geometry, "complexion_foundation_intensity").ToString(CultureInfo.InvariantCulture) + ".");
                    if (!string.Equals(DetectCosmetrixLook(), probeName, StringComparison.Ordinal))
                        throw new InvalidOperationException("Re-applied saved look was not detected.");
                    cases.Add("saved cosmetic looks: write/list/detect/apply round trip in settings/looks");
                }
                finally
                {
                    if (File.Exists(probePath)) File.Delete(probePath);
                    string backup = probePath + ".bak";
                    if (File.Exists(backup)) File.Delete(backup);
                }
                if (CustomCosmetrixLooks().Contains("Alpha3Probe"))
                    throw new InvalidOperationException("Probe look file was not cleaned up.");
            }
            finally
            {
                geometry = geometryBackup;
                ClearAppearanceHistory();
            }
        }

        private static Dictionary<string, object> TempoWindowStage(double mean, double p95, int count)
        {
            return new Dictionary<string, object> { { "n", count }, { "mean", mean }, { "p95", p95 } };
        }

        private static Dictionary<string, object> TempoMetrics(double capture, double transformed,
            double processing, double p95, Dictionary<string, object> stages)
        {
            return new Dictionary<string, object> {
                { "capture", capture }, { "transformed_fps", transformed },
                { "mean", processing }, { "processing_p95", p95 },
                { "display_age_p95_ms", processing + 18.0 },
                { "stage_window_ms", stages }
            };
        }

        // FLUX//TEMPO deterministic authoring validation.  These fixtures prove
        // rule selection and the action boundary without a camera or GPU: analysis
        // is read-only, while a deliberate Apply click is one ordinary undoable edit.
        private void ValidateTempoAuthoring(List<string> cases)
        {
            var geometryBackup = Profiles.Clone(geometry);
            try
            {
                geometry = Profiles.Neutral();
                ClearAppearanceHistory();
                Profiles.Set(geometry, "oculatrix_enabled", true);
                Profiles.Set(geometry, "philtrix_enabled", true);
                Profiles.Set(geometry, "liptrix_enabled", true);
                Profiles.Set(geometry, "midline_enabled", true);
                var beforeAnalysis = Profiles.Clone(geometry);
                var refinementStages = new Dictionary<string, object> {
                    { "processing", TempoWindowStage(50.0, 58.0, 30) },
                    { "mouth_landmarks_warp", TempoWindowStage(13.0, 14.5, 30) },
                    { "ocular", TempoWindowStage(4.7, 5.8, 30) },
                    { "gpen_crop", TempoWindowStage(17.0, 27.0, 30) },
                    { "simswap", TempoWindowStage(1.1, 1.8, 30) }
                };
                var analysis = TempoAnalyzer.Analyze(TempoMetrics(30.0, 14.0, 50.0, 58.0, refinementStages), 30, geometry);
                if (analysis.Health != TempoHealth.Critical && analysis.Health != TempoHealth.Strained)
                    throw new InvalidOperationException("Refinement-dominant fixture was not classified as strained/critical.");
                if (!analysis.Advice.Any(a => a.Id == "disable-ocular") || !analysis.Advice.Any(a => a.Id == "tune-mouth") ||
                    !analysis.Advice.Any(a => a.Id == "tune-restoration"))
                    throw new InvalidOperationException("Refinement-dominant TEMPO advice was not selected.");
                if (Profiles.GetBool(geometry, "oculatrix_enabled") != Profiles.GetBool(beforeAnalysis, "oculatrix_enabled") ||
                    Profiles.GetBool(geometry, "philtrix_enabled") != Profiles.GetBool(beforeAnalysis, "philtrix_enabled"))
                    throw new InvalidOperationException("TEMPO analysis mutated appearance state.");
                cases.Add("TEMPO analysis: refinement-dominant telemetry selects ocular/mouth/restoration advice and mutates nothing");

                ClearAppearanceHistory();
                var ocularAdvice = analysis.Advice.First(a => a.Id == "disable-ocular");
                ApplyTempoAdvice(ocularAdvice);
                if (Profiles.GetBool(geometry, "oculatrix_enabled"))
                    throw new InvalidOperationException("TEMPO Apply did not disable OCULATRIX.");
                if (undoStack.Count != 1)
                    throw new InvalidOperationException("TEMPO Apply was not exactly one undoable edit, depth " + undoStack.Count + ".");
                if (!UndoAppearance() || !Profiles.GetBool(geometry, "oculatrix_enabled"))
                    throw new InvalidOperationException("Undo did not restore the pre-TEMPO OCULATRIX state.");
                cases.Add("TEMPO action: deliberate Apply routes through registry/undo as one reversible edit");

                var restorationStages = new Dictionary<string, object> {
                    { "processing", TempoWindowStage(36.0, 43.0, 30) },
                    { "gpen_crop", TempoWindowStage(18.0, 27.0, 30) },
                    { "mouth_landmarks_warp", TempoWindowStage(1.0, 1.2, 30) },
                    { "simswap", TempoWindowStage(1.1, 1.8, 30) }
                };
                Profiles.Set(geometry, "oculatrix_enabled", false);
                analysis = TempoAnalyzer.Analyze(TempoMetrics(30.0, 18.0, 36.0, 43.0, restorationStages), 30, geometry);
                if (!analysis.Advice.Any(a => a.Id == "tune-restoration"))
                    throw new InvalidOperationException("Restoration-dominant fixture did not select restoration advice.");
                cases.Add("TEMPO analysis: restoration-dominant telemetry selects restoration guidance");

                var noisyStages = new Dictionary<string, object> {
                    { "processing", TempoWindowStage(18.0, 22.0, 30) },
                    { "mouth_landmarks_warp", TempoWindowStage(10.0, 12.0, 30) },
                    { "ocular", TempoWindowStage(5.0, 6.0, 30) }
                };
                analysis = TempoAnalyzer.Analyze(TempoMetrics(20.0, 19.5, 18.0, 22.0, noisyStages), 30, geometry);
                if (analysis.Health != TempoHealth.CameraBound || analysis.Advice.Any(a => a.Id != "inspect-capture"))
                    throw new InvalidOperationException("Camera-bound telemetry produced false processor advice.");
                cases.Add("TEMPO analysis: camera-bound windows do not blame refinement or restoration");

                geometry = Profiles.Neutral();
                Profiles.Set(geometry, "cosmetrix_enabled", true);
                var cosmetic = TempoMetrics(30.0, 18.0, 31.0, 36.0, new Dictionary<string, object> {
                    { "processing", TempoWindowStage(31.0, 36.0, 30) },
                    { "simswap", TempoWindowStage(1.1, 1.8, 30) }
                });
                cosmetic["cosmetrix_mean"] = 3.2;
                cosmetic["cosmetrix_p95"] = 4.4;
                analysis = TempoAnalyzer.Analyze(cosmetic, 30, geometry);
                if (!analysis.Advice.Any(a => a.Id == "tune-cosmetrix"))
                    throw new InvalidOperationException("COSMETRIX-cost fixture did not select makeup advice.");
                cases.Add("TEMPO analysis: COSMETRIX cost selects makeup/blemish guidance");

                analysis = TempoAnalyzer.Analyze(new Dictionary<string, object>(), 30, geometry);
                if (analysis.Health != TempoHealth.Unavailable || analysis.Advice.Count != 0)
                    throw new InvalidOperationException("Missing telemetry did not remain honestly unavailable.");
                cases.Add("TEMPO honesty: missing telemetry is unavailable and produces no invented advice");
            }
            finally
            {
                geometry = geometryBackup;
                ClearAppearanceHistory();
            }
        }

        // FLUX//DIRECTOR deterministic authoring validation.  This exercises the
        // real cue assignment/persistence/activation state machine without a
        // camera or engine; live output privacy remains covered by the identity
        // transition harness, which uses the same ApplyIdentityRecord barrier.
        private void ValidateDirectorAuthoring(List<string> cases)
        {
            var geometryBackup = Profiles.Clone(geometry);
            var savedBackup = Profiles.Clone(saved);
            var activeBackup = activeIdentity == null ? null : activeIdentity.Clone();
            string activeFileBackup = activeIdentityFile, activeAvatarBackup = activeIdentityAvatar;
            string avatarBackup = avatar, legacyFileBackup = activeFile;
            var voiceBackup = VoiceCaptureState(false);
            string prefsBackup = testPrefsFile;
            bool cuesExpandedBackup = directorCuesExpanded;
            var cueBackup = new string[DirectorCueCount];
            Array.Copy(directorCueIds, cueBackup, DirectorCueCount);
            string probeImage = Path.Combine(IdentityStore.FaceLibraryFolder(root), "director-authoring-" + Guid.NewGuid().ToString("N") + ".png");
            string probeVoice = Path.Combine(IdentityStore.FaceLibraryFolder(root), "director-authoring-" + Guid.NewGuid().ToString("N") + ".pth");
            string probeIndex = Path.Combine(IdentityStore.FaceLibraryFolder(root), "director-authoring-" + Guid.NewGuid().ToString("N") + ".index");
            string pathA = null, pathB = null, probePrefs = null;
            try
            {
                Array.Clear(directorCueIds, 0, DirectorCueCount);
                try { ParseDirectorCues("not-a-guid"); throw new InvalidOperationException("Malformed director cue preferences were accepted."); }
                catch (FormatException) { }
                Array.Clear(directorCueIds, 0, DirectorCueCount);

                Directory.CreateDirectory(Path.GetDirectoryName(probeImage));
                using (var probeBitmap = new Bitmap(4, 4))
                {
                    using (var probeGraphics = Graphics.FromImage(probeBitmap))
                        probeGraphics.Clear(Color.FromArgb(120, 132, 128));
                    probeBitmap.Save(probeImage, System.Drawing.Imaging.ImageFormat.Png);
                }
                File.WriteAllText(probeVoice, "director validation voice model placeholder");
                File.WriteAllText(probeIndex, "director validation index placeholder");
                var appearanceA = Profiles.Neutral();
                appearanceA["jaw_width"] = -18;
                var voiceA = new IdentityVoice {
                    ModelReference = IdentityStore.PortableReference(root, probeVoice),
                    IndexReference = IdentityStore.PortableReference(root, probeIndex),
                    Pitch = 2.0, Formant = 0.5, IndexRate = 0.4
                };
                var recordA = IdentityStore.Create("Director probe A", appearanceA,
                    IdentityStore.PortableReference(root, probeImage), "Bare", voiceA);
                pathA = IdentityStore.Save(root, recordA);
                var appearanceB = Profiles.Neutral();
                appearanceB["jaw_width"] = 20;
                var recordB = IdentityStore.Create("Director probe B", appearanceB,
                    IdentityStore.PortableReference(root, probeImage), "Bare", null);
                pathB = IdentityStore.Save(root, recordB);

                geometry = Profiles.Neutral();
                saved = Profiles.Clone(geometry);
                activeIdentity = null;
                activeIdentityFile = activeIdentityAvatar = avatar = activeFile = null;
                ClearAppearanceHistory();
                AssignIdentityToCue(recordA, 0);
                AssignIdentityToCue(recordB, 3);
                if (!string.Equals(directorCueIds[0], recordA.Id, StringComparison.OrdinalIgnoreCase) ||
                    !string.Equals(directorCueIds[3], recordB.Id, StringComparison.OrdinalIgnoreCase))
                    throw new InvalidOperationException("Director cue assignment did not retain stable identity GUIDs.");
                cases.Add("director cues: two saved visual/vocal identities assigned to stable slots");

                probePrefs = Path.Combine(Path.GetTempPath(), "fluxform-director-" + Guid.NewGuid().ToString("N") + ".xml");
                testPrefsFile = probePrefs;
                directorCuesExpanded = true;
                Remember();
                Remember();
                Array.Clear(directorCueIds, 0, DirectorCueCount);
                directorCuesExpanded = false;
                RestorePreferences();
                if (!string.Equals(directorCueIds[0], recordA.Id, StringComparison.OrdinalIgnoreCase) ||
                    !string.Equals(directorCueIds[3], recordB.Id, StringComparison.OrdinalIgnoreCase))
                    throw new InvalidOperationException("Director cue preferences did not round trip.");
                if (!directorCuesExpanded)
                    throw new InvalidOperationException("Expanded director cue rail preference did not round trip.");
                directorCuesExpanded = false;
                Remember();
                directorCuesExpanded = true;
                RestorePreferences();
                if (directorCuesExpanded)
                    throw new InvalidOperationException("Collapsed director cue rail preference did not round trip.");
                cases.Add("director cue persistence: portable preferences round trip strict GUIDs and the cue-rail expansion state in both directions");

                ValidateDirectorCueRailLayout(cases);
                if (directorCuesExpanded || cueDeck.Visible)
                    throw new InvalidOperationException("Director cue activation coverage is not running with the rail collapsed.");

                ActivateDirectorCue(0);
                if (activeIdentity == null || activeIdentity.Id != recordA.Id ||
                    Profiles.GetInt(geometry, "jaw_width") != -18 || voicePitch != 2.0 || voiceIndexRate != 0.4)
                    throw new InvalidOperationException("Firing director cue 1 did not apply the complete visual/vocal identity offline.");
                cases.Add("director cue activation with rail collapsed: complete visual+vocal identity applies through ApplyIdentityRecord");

                ActivateDirectorCue(3);
                if (activeIdentity == null || activeIdentity.Id != recordB.Id || Profiles.GetInt(geometry, "jaw_width") != 20)
                    throw new InvalidOperationException("Firing director cue 4 did not switch the visual identity.");
                cases.Add("director cue activation with rail collapsed: instant visual-only switch uses the same wardrobe path");

                File.Delete(probeVoice);
                ActivateDirectorCue(0);
                if (activeIdentity == null || activeIdentity.Id != recordB.Id || Profiles.GetInt(geometry, "jaw_width") != 20)
                    throw new InvalidOperationException("A cue with missing voice assets mutated the active identity.");
                cases.Add("director cue safety: missing voice assets refuse activation without mutating the active look");

                Array.Clear(directorCueIds, 0, DirectorCueCount);
                directorCueIds[1] = Guid.NewGuid().ToString("D");
                ActivateDirectorCue(1);
                if (activeIdentity == null || activeIdentity.Id != recordB.Id || Profiles.GetInt(geometry, "jaw_width") != 20)
                    throw new InvalidOperationException("A dangling cue reference mutated the active identity.");
                cases.Add("director cue safety: dangling identity references fail closed in the UI state machine");

                ClearDirectorCue(1);
                if (!string.IsNullOrEmpty(directorCueIds[1]))
                    throw new InvalidOperationException("Clearing a director cue did not empty the slot.");
                cases.Add("director cue management: clear slot leaves a deliberately empty cue");
            }
            finally
            {
                geometry = geometryBackup;
                saved = savedBackup;
                activeIdentity = activeBackup;
                activeIdentityFile = activeFileBackup;
                activeIdentityAvatar = activeAvatarBackup;
                avatar = avatarBackup;
                activeFile = legacyFileBackup;
                Array.Copy(cueBackup, directorCueIds, DirectorCueCount);
                directorCuesExpanded = cuesExpandedBackup;
                testPrefsFile = prefsBackup;
                VoiceApplyIdentityState(voiceBackup);
                foreach (string file in new[] { probeImage, probeVoice, probeIndex, pathA, pathB, probePrefs,
                        probePrefs == null ? null : probePrefs + ".bak" })
                    if (!string.IsNullOrEmpty(file) && File.Exists(file))
                        try { File.Delete(file); } catch (Exception) { }
                ClearAppearanceHistory();
            }
        }

        private void ValidateDirectorCueRailLayout(List<string> cases)
        {
            Navigate("Studio");
            directorCuesExpanded = false;
            UpdateDirectorCueToggle();
            LayoutShell();
            if (!cueDeckToggle.Visible) throw new InvalidOperationException("Director cue rail toggle is not visible in the Studio action bar.");
            if (cueDeck.Visible) throw new InvalidOperationException("Director cue rail is visible in its default collapsed state.");
            if (!studioBar.ClientRectangle.Contains(cueDeckToggle.Bounds) ||
                cueDeckToggle.Bounds.IntersectsWith(identitySelect.Bounds) || cueDeckToggle.Bounds.IntersectsWith(outputButton.Bounds))
                throw new InvalidOperationException("Director cue rail toggle is clipped by or overlaps neighboring Studio controls.");
            int collapsedPreviewHeight = previewCard.Height;
            int collapsedBarTop = studioBar.Top;

            cueDeckToggle.PerformClick();
            LayoutShell();
            if (!directorCuesExpanded) throw new InvalidOperationException("Production cue-rail toggle did not expand the rail.");
            if (!cueDeck.Visible) throw new InvalidOperationException("Expanded director cue rail did not become visible.");
            int railHeight = compactLayout ? Ui.S(64) : Ui.S(78);
            int railGap = Ui.S(12);
            if (cueDeck.Height != railHeight)
                throw new InvalidOperationException("Expanded director cue rail height is " + cueDeck.Height + ", expected " + railHeight + ".");
            if (studioBar.Top != collapsedBarTop || cueDeck.Bottom + railGap != studioBar.Top ||
                previewCard.Bottom + railGap != cueDeck.Top)
                throw new InvalidOperationException("Expanded director cue rail is not seated with the intended layout gaps.");
            int expandedPreviewHeight = previewCard.Height;
            if (collapsedPreviewHeight - expandedPreviewHeight != railHeight + railGap)
                throw new InvalidOperationException("Collapsing the director cue rail does not reclaim rail height plus its layout gap.");

            cueTiles[0].Focus();
            if (!cueDeck.ContainsFocus) throw new InvalidOperationException("Could not place focus inside the expanded director cue rail for collapse validation.");
            cueDeckToggle.PerformClick();
            LayoutShell();
            if (directorCuesExpanded) throw new InvalidOperationException("Production cue-rail toggle did not collapse the rail.");
            if (cueDeck.Visible) throw new InvalidOperationException("Collapsed director cue rail remains visible.");
            if (cueDeck.ContainsFocus) throw new InvalidOperationException("Collapsing the director cue rail stranded focus inside a hidden control.");
            if (previewCard.Height != collapsedPreviewHeight)
                throw new InvalidOperationException("Collapsing the director cue rail did not restore the preview height.");
            cases.Add("director cue rail: collapsed default hides the deck, expansion seats it above the action bar, collapse reclaims rail height plus gap and moves focus");

            Size clientBackup = ClientSize;
            try
            {
                ClientSize = new Size(Ui.S(900), Ui.S(700));
                Navigate("Studio");
                LayoutShell();
                if (!compactLayout) throw new InvalidOperationException("Compact cue-rail validation did not enter the compact Studio layout.");
                if (!cueDeckToggle.Visible || !cueDeckToggle.IconOnly || cueDeckToggle.Text.Length != 0)
                    throw new InvalidOperationException("Compact cue-rail toggle is not the intended visible icon-only control.");
                if (!lookButton.Visible || lookButton.Right > studioBar.Width - Ui.S(16) ||
                    cueDeckToggle.Right > studioBar.Width - Ui.S(16))
                    throw new InvalidOperationException("Compact Studio action bar clips the cue-rail toggle or look control.");
                if (cueDeck.Visible) throw new InvalidOperationException("Compact director cue rail is visible while collapsed.");
                cueDeckToggle.PerformClick();
                LayoutShell();
                if (!cueDeck.Visible || cueDeck.Height != Ui.S(64))
                    throw new InvalidOperationException("Compact expanded director cue rail is missing or has the wrong height.");
                cueDeckToggle.PerformClick();
                LayoutShell();
                if (directorCuesExpanded || cueDeck.Visible)
                    throw new InvalidOperationException("Compact director cue rail did not collapse again.");
                cases.Add("director cue rail compact geometry: icon-only toggle and all Studio actions remain contained, rail expands and collapses");
            }
            finally
            {
                directorCuesExpanded = false;
                UpdateDirectorCueToggle();
                ClientSize = clientBackup;
                Navigate("Studio");
                LayoutShell();
            }
        }

        // Toast notifications must remain evidence overlays, never layout
        // participants: showing one may not move the studio or cover its controls.
        private void ValidateNoticeOverlay(List<string> cases)
        {
            bool cuesExpandedBackup = directorCuesExpanded;
            directorCuesExpanded = true;
            UpdateDirectorCueToggle();
            Navigate("Studio");
            LayoutShell();
            var cueBefore = cueDeck.Bounds;
            var barBefore = studioBar.Bounds;
            var previewBefore = previewCard.Bounds;
            var lookBefore = lookPanel.Bounds;
            try
            {
                ShowNotice("Director cue 1 is empty. Assign a saved identity from its Identities card menu.", false);
                LayoutShell();
                if (!notice.Visible) throw new InvalidOperationException("Studio notice did not become visible.");
                if (cueDeck.Bounds != cueBefore || studioBar.Bounds != barBefore ||
                    previewCard.Bounds != previewBefore || lookPanel.Bounds != lookBefore)
                    throw new InvalidOperationException("Showing a notice reflowed the Studio layout.");
                if (notice.Bounds.IntersectsWith(cueDeck.Bounds) || notice.Bounds.IntersectsWith(studioBar.Bounds) ||
                    notice.Bounds.IntersectsWith(lookPanel.Bounds))
                    throw new InvalidOperationException("Studio notice overlaps the cue deck, action bar or look panel.");
                if (!previewCard.Bounds.Contains(notice.Bounds))
                    throw new InvalidOperationException("Studio notice is not contained inside the preview surface.");
                cases.Add("notice overlay: floating toast preserves studio layout and stays inside the preview surface");
            }
            finally
            {
                notice.Dismiss();
                directorCuesExpanded = cuesExpandedBackup;
                UpdateDirectorCueToggle();
                LayoutShell();
            }
        }

        // Lightweight deterministic harness: no camera, engine, GPU or replay
        // fixtures.  Validates the complete refinement-authoring state machine
        // in seconds on any machine.
        private async Task AuthoringTest(string result)
        {
            try
            {
                var cases = new List<string>();
                await Task.Delay(50);
                foreach (Font font in new[] { Ui.Heading, Ui.Section, Ui.Tab, Ui.TabStrong, Ui.Subhead, Ui.DialogTitle,
                        Prism.Display, Prism.Title, Prism.Tab, Prism.TabStrong, Prism.Wordmark })
                    if (!string.Equals(font.FontFamily.Name, "Creature Display", StringComparison.Ordinal))
                        throw new InvalidOperationException("Display typography did not resolve to Creature Display: " + font.FontFamily.Name + ".");
                if (string.Equals(Ui.Body.FontFamily.Name, "Creature Display", StringComparison.Ordinal) ||
                    string.Equals(Ui.BodyStrong.FontFamily.Name, "Creature Display", StringComparison.Ordinal) ||
                    string.Equals(Ui.Mono.FontFamily.Name, "Creature Display", StringComparison.Ordinal) ||
                    string.Equals(Ui.Button.FontFamily.Name, "Creature Display", StringComparison.Ordinal) ||
                    string.Equals(Ui.ButtonSmall.FontFamily.Name, "Creature Display", StringComparison.Ordinal) ||
                    string.Equals(Ui.SmallStrong.FontFamily.Name, "Creature Display", StringComparison.Ordinal) ||
                    string.Equals(Prism.Name.FontFamily.Name, "Creature Display", StringComparison.Ordinal))
                    throw new InvalidOperationException("Body, control or technical typography incorrectly resolved to Creature Display.");
                using (var bitmap = new Bitmap(180, 48))
                using (var graphics = Graphics.FromImage(bitmap))
                {
                    Size measured = TextRenderer.MeasureText(graphics, "FLUXFORM", Ui.Tab);
                    if (measured.Width <= 0 || measured.Height <= 0)
                        throw new InvalidOperationException("Creature Display GDI measurement returned an empty extent.");
                    TextRenderer.DrawText(graphics, "FLUXFORM", Ui.Tab, new Rectangle(0, 0, bitmap.Width, bitmap.Height),
                        Ui.Spectral, TextFormatFlags.NoPrefix);
                }
                cases.Add("creature display typography: private GDI/GDI+ font resolves for display and navigation tokens; body, controls and mono remain exempt");
                ValidateNoticeOverlay(cases);
                ValidateSplitCompareAuthoring(cases);
                ValidateVoiceLoadProgress(cases);
                ValidateRefinementAuthoring(cases);
                ValidateDirectorAuthoring(cases);
                ValidateTempoAuthoring(cases);
                ValidateCameraTips(cases);
                ValidateGenesisIdentities(cases);
                // Registry invariants that anchor the authoring surface.
                if (Registry.Params.Length != 155)
                    throw new InvalidOperationException("Registry holds " + Registry.Params.Length + " parameters, expected 155.");
                foreach (string id in new[] { "neotrix_enabled", "refinement_enabled", "midline_enabled",
                        "oculatrix_enabled", "philtrix_enabled", "liptrix_enabled", "crease_enabled", "gpen_enabled" })
                {
                    ParamDef switchDef;
                    if (!Registry.TryGet(id, out switchDef) || switchDef.Type != "bool" ||
                        !object.Equals(switchDef.Neutral, true))
                        throw new InvalidOperationException("Execution switch " + id + " missing or not a true-neutral bool.");
                }
                cases.Add("registry: 155 parameters, all 8 execution switches true-neutral bools");
                File.WriteAllText(result, new JavaScriptSerializer { MaxJsonLength = int.MaxValue }.Serialize(new {
                    result = "passed", cases }));
            }
            catch (Exception exception)
            {
                File.WriteAllText(result, exception.ToString());
                Environment.ExitCode = 2;
            }
            finally { Close(); }
            await Task.CompletedTask;
        }

        // FLUX//GENESIS seeding: verified portraits, exactly-once seeding, respected
        // user deletion, explicit restoration and canonical identity records.
        private void ValidateGenesisIdentities(List<string> cases)
        {
            string assetError = GenesisCatalog.VerifyAssets(root);
            if (assetError != null) throw new InvalidOperationException(assetError);
            int created;
            if (GenesisCatalog.Seed(root, false, out created).Count != 0 || created != 4)
                throw new InvalidOperationException("First GENESIS seed did not create exactly four identities (created " + created + ").");
            var seeded = IdentityStore.List(root).Where(x => x.Valid && GenesisCatalog.IsBundled(x.Record.Id)).ToList();
            if (seeded.Count != 4 || GenesisCatalog.Rank(seeded.First(x => x.Record.Name == "ÆON").Record.Id) != 0)
                throw new InvalidOperationException("GENESIS collection did not list as four identities with ÆON first.");
            foreach (var definition in GenesisCatalog.Definitions)
            {
                var entry = seeded.FirstOrDefault(x => string.Equals(x.Record.Id, definition.Id, StringComparison.OrdinalIgnoreCase));
                if (entry == null || entry.Record.Name != definition.DisplayName || entry.Record.MakeupPreset != "Bare" ||
                    entry.Record.Voice != null || entry.Record.AvatarReference != definition.AssetReference ||
                    entry.Record.PreviewReference != null || !Profiles.GetBool(entry.Record.Appearance, "neotrix_enabled") ||
                    Profiles.GetBool(entry.Record.Appearance, "cosmetrix_enabled"))
                    throw new InvalidOperationException("GENESIS identity " + definition.DisplayName + " is not canonical.");
            }
            if (GenesisCatalog.Seed(root, false, out created).Count != 0 || created != 0)
                throw new InvalidOperationException("Repeated GENESIS seeding created duplicates.");
            string aeonPath = IdentityStore.PathFor(IdentityStore.StateRoot(root), GenesisCatalog.Definitions[0].Id);
            File.Delete(aeonPath);
            if (GenesisCatalog.Seed(root, false, out created).Count != 0 || created != 0 || File.Exists(aeonPath))
                throw new InvalidOperationException("A deliberately deleted GENESIS identity was resurrected.");
            if (GenesisCatalog.Seed(root, true, out created).Count != 0 || created != 1 || !File.Exists(aeonPath))
                throw new InvalidOperationException("Explicit GENESIS restoration did not recreate the deleted identity.");
            cases.Add("genesis identities: four verified portraits seed exactly once, ÆON leads, re-seeding is idempotent, deleted identities stay deleted until explicitly restored, records are canonical (neutral, Bare, no voice)");
        }

        // Camera picker backend split + first-run tips: deterministic, no
        // camera, engine or GPU required.  Pins the MSMF→DSHOW tab ordering,
        // the once-only tip lifecycle and the tips preference round trip.
        private void ValidateCameraTips(List<string> cases)
        {
            if (!tipsEnabled || seenTips.Count != 0)
                throw new InvalidOperationException("Tips must default to enabled with nothing seen.");
            if (FirstRunTip(TipCameraBackend, "sample") == null)
                throw new InvalidOperationException("FirstRunTip suppressed before the first show.");
            MarkTipSeen(TipCameraBackend);
            if (FirstRunTip(TipCameraBackend, "sample") != null)
                throw new InvalidOperationException("FirstRunTip re-offered a seen tip.");
            tipsEnabled = false;
            if (FirstRunTip("other_tip", "sample") != null)
                throw new InvalidOperationException("FirstRunTip ignored the disabled preference.");
            tipsEnabled = true;
            seenTips.Clear();

            var picker = new FluxDropdown {
                ItemGroup = CameraBackendOf, GroupOrder = CameraBackendOrder, GroupTitle = CameraBackendTitle };
            picker.Items.Add(new CameraChoice { Id = "cam-" + new string('0', 24), Backend = "dshow", Name = "d", Class = "physical" });
            picker.Items.Add(new CameraChoice { Id = "cam-" + new string('1', 24), Backend = "msmf", Name = "m", Class = "physical" });
            var grouped = picker.GroupedItems();
            if (grouped.Count != 2 || grouped[0].Key != "msmf" || grouped[1].Key != "dshow" ||
                grouped[0].Value.Count != 1 || grouped[1].Value.Count != 1 ||
                grouped[0].Value[0] != picker.Items[1])
                throw new InvalidOperationException("Camera backend grouping order is wrong.");
            picker.Items.Add(new CameraChoice { Id = "cam-" + new string('2', 24), Backend = "v4l2", Name = "x", Class = "physical" });
            grouped = picker.GroupedItems();
            if (grouped.Count != 3 || grouped[2].Key != "v4l2" || CameraBackendTitle("msmf") != "MSMF")
                throw new InvalidOperationException("Unexpected backend did not append after the fixed order.");
            picker.Dispose();

            // Live popup proof: the detached Studio-style picker composes the
            // tip banner, backend tabs, filtered rows and footer actions in one
            // real topmost window — same path ShowCameraMenu drives.
            var probe = new FluxDropdown { Width = Ui.S(320), AccessibleName = "Probe camera endpoint" };
            probe.Items.Add(new CameraChoice { Id = "cam-" + new string('0', 24), Backend = "dshow", Name = "d", Class = "physical" });
            probe.Items.Add(new CameraChoice { Id = "cam-" + new string('1', 24), Backend = "msmf", Name = "m", Class = "physical" });
            probe.ItemGroup = CameraBackendOf;
            probe.GroupOrder = CameraBackendOrder;
            probe.GroupTitle = CameraBackendTitle;
            bool tipFired = false;
            probe.PopupTipText = "probe tip";
            probe.PopupTipShown += (s, e) => tipFired = true;
            bool footerRan = false;
            bool closedFired = false;
            probe.FooterActions.Add(new PickerAction { Text = "Probe action", Run = () => footerRan = true });
            probe.PopupClosed += (s, e) => closedFired = true;
            Form popup = null;
            try
            {
                probe.OpenPopupAt(cameraSelect, true);
                popup = Application.OpenForms.Cast<Form>().FirstOrDefault(
                    f => f != this && f.TopMost && f.FormBorderStyle == FormBorderStyle.None &&
                        f.Controls.OfType<ListBox>().Any());
                if (popup == null) throw new InvalidOperationException("Camera picker popup did not open.");
                var tabs = popup.Controls.OfType<FluxSegmented>().FirstOrDefault();
                var rows = popup.Controls.OfType<ListBox>().FirstOrDefault();
                if (tabs == null || rows == null)
                    throw new InvalidOperationException("Camera picker popup is missing its tab strip or row list.");
                // The first-run tip is a separate floating window anchored to
                // the popup — it must never consume space inside the picker.
                if (!popup.OwnedForms.OfType<FluxTipBubble>().Any() || !tipFired)
                    throw new InvalidOperationException("First-run tip bubble did not render beside the popup or did not fire PopupTipShown.");
                if (tabs.SelectedIndex != 0 || rows.Items.Count != 2 || rows.Items[0] != probe.Items[1] ||
                    !(rows.Items[1] is PickerAction))
                    throw new InvalidOperationException("MSMF tab did not show the filtered device plus footer action.");
                tabs.SelectedIndex = 1;
                if (rows.Items.Count != 2 || rows.Items[0] != probe.Items[0])
                    throw new InvalidOperationException("DSHOW tab did not refilter the device list.");
                // Drive the footer row with a real Enter key message — the
                // commit path must close the popup and run the action.
                tabs.SelectedIndex = 0;
                rows.SelectedIndex = 1;
                SendMessage(rows.Handle, 0x0100, (IntPtr)(int)Keys.Enter, IntPtr.Zero); // WM_KEYDOWN
                if (!footerRan || !closedFired)
                    throw new InvalidOperationException("Enter on a footer action did not run it and close the popup.");
            }
            finally
            {
                if (popup != null && !popup.IsDisposed) popup.Close();
                probe.Dispose();
            }

            string previousPrefs = testPrefsFile;
            testPrefsFile = Path.Combine(Path.GetTempPath(), "portal-tips-" + Guid.NewGuid().ToString("N") + ".xml");
            try
            {
                tipsEnabled = false;
                seenTips.Add(TipCameraBackend);
                Remember();
                tipsEnabled = true;
                seenTips.Clear();
                RestorePreferences();
                if (tipsEnabled || seenTips.Count != 1 || !seenTips.Contains(TipCameraBackend))
                    throw new InvalidOperationException("Tips preference round trip failed.");
                string xml = File.ReadAllText(testPrefsFile);
                xml = xml.Replace("<tips_enabled>false</tips_enabled>", "")
                         .Replace("<tips_seen>camera_backend</tips_seen>", "");
                File.WriteAllText(testPrefsFile, xml);
                tipsEnabled = true;
                seenTips.Clear();
                preset = "Performance";
                RestorePreferences();
                if (!tipsEnabled || seenTips.Count != 0)
                    throw new InvalidOperationException("Legacy preferences did not restore tips defaults.");
                if (preset != "Balanced")
                    throw new InvalidOperationException("Legacy preferences file did not parse.");
            }
            finally
            {
                File.Delete(testPrefsFile);
                File.Delete(testPrefsFile + ".bak");
                testPrefsFile = previousPrefs;
                tipsEnabled = true;
                seenTips.Clear();
                preset = "Balanced";
            }
            cases.Add("camera picker: MSMF/DSHOW tab ordering, first-run tip once-only lifecycle, tips preference round trip + legacy defaults");
        }

        private async Task Alpha3Test(string[] args)
        {
            string result = args[7];
            try
            {
                python = args[1];
                source = args[2];
                rc3 = args[3];
                replayWorker = args[4];
                avatar = args[5];
                replayTarget = args[6];
                var cases = new List<string>();
                var anomalies = new List<string>();

                // 1 — registry: exact counts and non-zero neutrals.
                if (Registry.Params.Length != 155)
                    throw new InvalidOperationException("Registry holds " + Registry.Params.Length +
                        " parameters, expected 155.");
                if (Registry.Subsystem("neotrix_geometry").Length != 19 ||
                    Profiles.Eyes.Length != 37 || Registry.Subsystem("philtrix").Length != 5 ||
                    Registry.Subsystem("liptrix").Length != 6 || Registry.Subsystem("neotrix_complexion").Length != 8 ||
                    Registry.Subsystem("cosmetrix").Length != 53 ||
                    Registry.Subsystem("dermatrix").Length != 6)
                    throw new InvalidOperationException("Registry parameter group counts are wrong.");
                if (!object.Equals(Registry.Get("neotrix_strength").Neutral, 100) ||
                    !object.Equals(Registry.Get("neotrix_pose_adaptation").Neutral, true) ||
                    !object.Equals(Registry.Get("neotrix_geometry_stage").Neutral, "post") ||
                    !object.Equals(Registry.Get("eye_fx_strength").Neutral, 100) ||
                    !object.Equals(Registry.Get("eye_fx_ring_width").Neutral, 40) ||
                    !object.Equals(Registry.Get("eye_fx_ring_softness").Neutral, 60) ||
                    !object.Equals(Registry.Get("eye_fx_left_gain").Neutral, 100) ||
                    !object.Equals(Registry.Get("eye_fx_iris_color").Neutral, "#75928e") ||
                    !object.Equals(Registry.Get("color_match_mode").Neutral, "off") ||
                    !object.Equals(Registry.Get("gpen_strength").Neutral, 70.0) ||
                    !object.Equals(Registry.Get("complexion_blemish_enabled").Neutral, false) ||
                    !object.Equals(Registry.Get("complexion_blemish_mode").Neutral, "hybrid"))
                    throw new InvalidOperationException("Registry neutral defaults are wrong.");
                SpectrixCatalog.Validate();
                SpectrixGeometry.ValidateFixture();
                cases.Add("registry: 155 parameters, exact group counts and non-zero neutrals");
                cases.Add("spectrix: companion registry covers all 155 controls and canonical anatomy fixtures resolve");

                // 1b — deterministic refinement-authoring invariants: atomic master
                // switch, preset application/detection and the saved-look library.
                ValidateRefinementAuthoring(cases);

                // 2 — profile schema v1 compatibility + v2 precision round trip.
                var neutral = Profiles.Load(Path.Combine(root, "profiles", "Neutral.json"));
                if (Profiles.GetInt(neutral, "neotrix_strength") != 100 ||
                    Profiles.GetInt(neutral, "eye_fx_ring_width") != 40 ||
                    Profiles.GetString(neutral, "color_match_mode") != "off" ||
                    Profiles.GetBool(neutral, "cosmetrix_enabled") ||
                    !Profiles.GetBool(neutral, "cosmetrix_identity_swap"))
                    throw new InvalidOperationException("v1 Neutral.json did not yield registry neutrals.");
                foreach (string invalid in new[] { "{\"schema_version\":1,\"eye_width\":100.5}",
                    "{\"schema_version\":1,\"schema_version\":1}", "{\"eye_width\":1}",
                    "{\"schema_version\":1,\"eye_width\":101}", "{\"schema_version\":1,}" })
                {
                    try { Profiles.Parse(invalid); }
                    catch (FormatException) { continue; }
                    throw new InvalidOperationException("Accepted invalid v1 profile: " + invalid);
                }
                var round = Profiles.Neutral();
                round["jaw_width"] = -64;
                round["philtrum_soften"] = 56.0;
                round["lip_corner_lift"] = -6.25;
                round["neotrix_pose_adaptation"] = false;
                round["color_match_mode"] = "adaptive";
                round["eye_fx_iris_color"] = "#400080";
                round["gpen_strength"] = 71.25;
                var parsed = Profiles.Parse(Profiles.Format(round));
                if (!Profiles.Equal(round, parsed))
                    throw new InvalidOperationException("Schema v2 round trip lost precision.");
                if (Profiles.GetDouble(parsed, "lip_corner_lift") != -6.25 ||
                    Profiles.GetInt(parsed, "jaw_width") != -64 ||
                    Profiles.GetString(parsed, "eye_fx_iris_color") != "#400080" ||
                    Profiles.GetBool(parsed, "neotrix_pose_adaptation"))
                    throw new InvalidOperationException("Schema v2 values did not survive the round trip.");
                foreach (string invalid in new[] {
                    "{\"schema_version\":2,\"jaw_width\":1,\"jaw_width\":2}",
                    "{\"schema_version\":2,\"eye_fx_iris_color\":\"red\"}",
                    "{\"schema_version\":2,\"philtrum_shorten\":101}",
                    "{\"schema_version\":2,\"color_match_mode\":\"loud\"}",
                    "{\"schema_version\":2,\"unknown_control\":1}",
                    "{\"schema_version\":2,\"jaw_width\":1,}",
                    "{\"schema_version\":3,\"jaw_width\":1}" })
                {
                    try { Profiles.Parse(invalid); }
                    catch (FormatException) { continue; }
                    throw new InvalidOperationException("Accepted invalid v2 profile: " + invalid);
                }
                cases.Add("profile schema v1 compatibility + v2 exact round trip & rejection suite");

                // 3 — semantic UNLEASHED import from the reference DOT checkout.
                string dotRoot = ReferenceDotRoot();
                var imported = Profiles.ImportUnleashed(dotRoot);
                var iv = imported.Values;
                Action<string, object> expect = (key, wanted) => {
                    object actual;
                    if (!iv.TryGetValue(key, out actual) || !object.Equals(actual, wanted))
                        throw new InvalidOperationException("UNLEASHED import '" + key + "' was " +
                            Convert.ToString(actual) + ", expected " + wanted);
                };
                expect("neotrix_strength", 85);
                expect("neotrix_geometry_stage", "post");
                expect("jaw_width", -60);
                expect("chin_length", -85);
                expect("look_uniformity", 60);
                expect("eye_fx_strength", 67);
                expect("eye_fx_upper_lash", 90);
                expect("eye_fx_almond", 32);
                expect("eye_fx_iris_color", "#400080");
                expect("gpen_strength", 70.0);
                expect("crease_smooth", 0.0);
                expect("midline_align", 0.0);
                expect("fluxshadow_strength", 0);
                if (imported.Summary.Applied.Count == 0 || imported.Summary.Sources.Count == 0)
                    throw new InvalidOperationException("UNLEASHED import summary was empty.");
                cases.Add("semantic UNLEASHED import: " + imported.Summary.Applied.Count +
                    " applied, " + imported.Summary.Unsupported.Count + " unsupported recorded");

                // 4 — live CUDA replace session: every AESTHETRIX subsystem at once.
                lastCameraId = "cam-" + new string('0', 24);
                lastCameraBackend = "msmf";
                camera = new CameraChoice { Id = lastCameraId, Backend = lastCameraBackend, Name = "Generated replay" };
                SetProfile(imported.Values, null, true);
                OpenOutput();
                AssertBlackOutput();
                Start(false);
                await Until(() => preview.Frame != null && output.HasFrame, 65000, "SimSwap GUI frame");
                await Until(() => metrics != null && metrics.ContainsKey("effective_config"),
                    12000, "effective_config telemetry");
                cases.Add("live replace session + effective_config surface");

                geometry["philtrum_shorten"] = 50.0;
                geometry["lip_upper_fullness"] = 40.0;
                geometry["crease_smooth"] = 65.0;
                geometry["midline_align"] = 50.0;
                geometry["fluxshadow_strength"] = 60;
                geometry["color_match_mode"] = "subtle";
                geometry["color_match_strength"] = 40;
                Changed();
                if (applying)
                    throw new InvalidOperationException("AESTHETRIX activation raised the applying barrier.");
                await Until(() => engine.AppliedRevision >= engine.RequestedRevision, 8000,
                    "AESTHETRIX activation acknowledgment");
                await Until(() => "subtle".Equals(Convert.ToString(EffectiveStage(metrics, "color_match"))) &&
                    "host_color_match".Equals(Convert.ToString(EffectiveStage(metrics, "gpen_residency"))),
                    12000, "color-match residency route");
                AssertStage(metrics, "ocular", "active");
                AssertStage(metrics, "philtrix", "active");
                AssertStage(metrics, "liptrix", "active");
                AssertStage(metrics, "crease_smooth", "active");
                AssertStage(metrics, "midline_align", "active");
                AssertStage(metrics, "fluxshadow", "soft");
                AssertStage(metrics, "color_match", "subtle");
                AssertStage(metrics, "gpen_residency", "host_color_match");
                cases.Add("effective_config acknowledged every active stage incl. host_color_match");

                await Until(() => MetricInt("shadow_calls") > 0 &&
                    MetricInt("pre_crease_calls") > 0 &&
                    MetricInt("neotrix_geometry_frames") > 0 &&
                    MetricInt("neotrix_appearance_frames") > 0 &&
                    metrics["mouth_warp_mean"] != null &&
                    Convert.ToBoolean(metrics["ocular_active"]),
                    15000, "FLUXSCOPE stage execution proof");
                cases.Add("FLUXSCOPE: shadow_calls/pre_crease/mouth warp/geometry/appearance frames all > 0");

                geometry["color_match_mode"] = "off";
                Changed();
                await Until(() => "off".Equals(Convert.ToString(EffectiveStage(metrics, "color_match"))) &&
                    ("resident".Equals(Convert.ToString(EffectiveStage(metrics, "gpen_residency"))) ||
                     "auditing".Equals(Convert.ToString(EffectiveStage(metrics, "gpen_residency")))),
                    15000, "residency return after color match off");
                cases.Add("color match off -> residency returned cleanly");
                // The color-mode revision is intentionally fail-closed.  Stage
                // telemetry can acknowledge before the first replacement frame
                // has been composed on slower replay machines; wait for that
                // legitimate fresh frame before asserting navigation stability.
                await Until(() => preview.Frame != null && output.HasFrame,
                    10000, "fresh frame after color match off");

                foreach (string tab in new[] { "Appearance", "Eyes", "Lips", "Skin", "Profiles" })
                {
                    Navigate(tab);
                    await Task.Delay(60);
                    if (applying || !output.HasFrame)
                        throw new InvalidOperationException("Tab disrupted the session: " + tab);
                }
                cases.Add("Appearance/Eyes/Lips/Skin/Profiles tabs navigate live, zero crashes");

                engine.TerminateForValidation();
                await Until(() => engine == null, 8000, "worker termination");
                AssertBlackOutput();
                var measured = new Dictionary<string, object>(metrics ?? new Dictionary<string, object>());
                File.WriteAllText(result, new JavaScriptSerializer { MaxJsonLength = int.MaxValue }.Serialize(new {
                    result = "passed", cases, anomalies, import_summary = imported.Summary.Render(),
                    metrics = measured, metric_history = metricHistory }));
            }
            catch (Exception exception)
            {
                File.WriteAllText(result, exception.ToString() + "\r\n" + status.Text + "\r\n" +
                    (engine == null ? "" : engine.DiagnosticTail()));
                Environment.ExitCode = 2;
            }
            finally { Close(); }
        }

        private static string ReferenceDotRoot()
        {
            var root = Environment.GetEnvironmentVariable("FLUXFORM_DOT_ROOT");
            if (string.IsNullOrEmpty(root) || !Directory.Exists(root))
                throw new InvalidOperationException(
                    "UNLEASHED reference root requires FLUXFORM_DOT_ROOT (an audited DOT checkout).");
            return root;
        }

        private static string SystemMaskHex(int cpus)
        {
            if (cpus <= 0) return null;
            return "0x" + (cpus >= 63 ? -1L : (1L << cpus) - 1).ToString("X");
        }

        private void AssertScheduler(string priority, string affinityMask, string composite)
        {
            if (!priority.Equals(Convert.ToString(metrics["priority_effective"])) ||
                (affinityMask != null &&
                 !affinityMask.Equals(Convert.ToString(metrics["affinity_effective_hex"]))) ||
                !composite.Equals(Convert.ToString(metrics["composite_effective"])))
                throw new InvalidOperationException("Scheduler/compositor telemetry: " +
                    metrics["priority_effective"] + " " + metrics["affinity_effective_hex"] +
                    " " + metrics["composite_effective"]);
        }

        private async Task BetaTest(string[] args)
        {
            string result = args[7];
            try
            {
                python = args[1];
                source = args[2];
                rc3 = args[3];
                replayWorker = args[4];
                avatar = args[5];
                replayTarget = args[6];
                var cases = new List<string>();
                var anomalies = new List<string>();

                // 1 — realtime is rejected at the engine layer; the GUI combo
                // whitelist can never produce it.
                var probe = new Process { StartInfo = new ProcessStartInfo {
                    FileName = python,
                    Arguments = "-c \"import sys; sys.path.insert(0, '" +
                        Path.Combine(root, "engine").Replace("\\", "\\\\") +
                        "'); import heartlink; heartlink.apply_scheduler('realtime', 'os')\"",
                    UseShellExecute = false, CreateNoWindow = true,
                    RedirectStandardOutput = true, RedirectStandardError = true } };
                probe.Start();
                string probeError = probe.StandardError.ReadToEnd();
                probe.WaitForExit(30000);
                if (probe.ExitCode == 0 || !probeError.Contains("rejected"))
                    throw new InvalidOperationException("apply_scheduler did not reject 'realtime'.");
                cases.Add("realtime priority rejected at the engine layer");

                lastCameraId = "cam-" + new string('0', 24);
                lastCameraBackend = "msmf";
                camera = new CameraChoice { Id = lastCameraId, Backend = lastCameraBackend,
                    Name = "Generated replay" };
                // One bounded occlusion proves loss and recovery; leaving it
                // periodic would make the later diagnostics assertion sample an
                // intentional blackout rather than a navigation-caused interruption.
                var spans = new List<string>();
                spans.Add("[25,26.2]");
                Environment.SetEnvironmentVariable("FLUXFORM_REPLAY_PLAN",
                    "{\"windows\":[" + string.Join(",", spans) + "],\"duration\":300}");

                // 2 — Balanced at 720p60: normal priority, OS-managed affinity,
                // full compositor.
                width = 1280; height = 720; fps = 60;
                schedulerProfile = "Balanced"; schedulerPriority = "normal"; schedulerAffinity = "os";
                compositorMode = "full";
                SetProfile(Profiles.Neutral(), null, true);
                OpenOutput();
                AssertBlackOutput();
                Start(false);
                await Until(() => preview.Frame != null && output.HasFrame, 65000,
                    "Balanced session frame");
                await Until(() => metrics != null && metrics.ContainsKey("priority_effective") &&
                    metrics["priority_effective"] != null && MetricDouble("sent") > 0 &&
                    MetricDouble("transformed_fps") > 0 && MetricInt("output_width") == 1280 &&
                    MetricInt("output_height") == 720 && MetricDouble("worker_cpu_percent") >= 0 &&
                    MetricDouble("gui_cpu_percent") >= 0,
                    18000, "scheduler telemetry");
                int cpus = MetricInt("logical_cpus");
                AssertScheduler("normal", SystemMaskHex(cpus), "full");
                var missingFields = new List<string>();
                foreach (var key in new[] { "age50", "detection_mean", "shm_slot_bytes",
                        "display_age_p95_ms", "simswap_mean", "output_width", "output_height",
                        "requested_output_width", "inference_size", "transformed_fps",
                        "worker_cpu_percent", "worker_cpu_cores", "worker_working_set_mib",
                        "gui_cpu_percent", "gui_cpu_cores", "roi_calls", "full_fallback_calls",
                        "roi_pixels", "full_pixels", "roi_shape_buckets" })
                    if (!metrics.ContainsKey(key) || metrics[key] == null) missingFields.Add(key);
                if (missingFields.Count > 0 || MetricInt("process_handles") <= 0)
                    throw new InvalidOperationException("Expanded telemetry fields missing: " +
                        string.Join(", ", missingFields));
                if (Math.Abs(MetricDouble("processed") - MetricDouble("transformed_fps")) > .01)
                    throw new InvalidOperationException("transformed_fps is not an exact alias of unique processed fps.");
                if (MetricInt("inference_size") != 224)
                    throw new InvalidOperationException("inference_size does not report opt.crop_size=224.");
                cases.Add("Balanced 720p60: normal/" + metrics["affinity_effective_hex"] +
                    " + full composite on " + cpus + " logical CPUs, corrected telemetry live");

                Stop();
                await Until(() => engine == null && !querying, 20000, "Balanced stop");

                // 3 — UNLEASHED Parity + roi_bucket at 720p60 under edge motion
                // with simultaneous cosmetic stages, occlusion and recovery.
                schedulerProfile = "UNLEASHED Parity"; schedulerPriority = "high";
                schedulerAffinity = "unleashed";
                compositorMode = "roi_bucket";
                replayEdgeMotion = true;
                SetProfile(Profiles.Neutral(), null, true);
                Start(false);
                await Until(() => preview.Frame != null && output.HasFrame, 65000,
                    "Parity session frame");
                await Until(() => metrics != null && metrics["priority_effective"] != null &&
                    metrics["logical_cpus"] != null, 15000, "Parity scheduler telemetry");
                cpus = MetricInt("logical_cpus");
                string unleashedMask = cpus <= 0 ? null : "0x" +
                    Math.Min(0xFFFFL, (1L << Math.Min(cpus, 16)) - 1).ToString("X");
                AssertScheduler("high", unleashedMask, "roi_bucket");
                cases.Add("UNLEASHED Parity 720p60: high/" + metrics["affinity_effective_hex"] +
                    " + roi_bucket verified");

                geometry["philtrum_shorten"] = 45.0;
                geometry["lip_upper_fullness"] = 35.0;
                geometry["eye_fx_almond"] = 30;
                geometry["crease_smooth"] = 40.0;
                Changed();
                await Until(() => engine.AppliedRevision >= engine.RequestedRevision, 8000,
                    "edge-motion cosmetic apply");
                await Until(() => MetricInt("pre_crease_calls") > 0 &&
                    MetricDouble("ocular_mean") >= 0 && MetricDouble("mouth_warp_mean") >= 0 &&
                    "active".Equals(Convert.ToString(EffectiveStage(metrics, "philtrix"))) &&
                    "active".Equals(Convert.ToString(EffectiveStage(metrics, "liptrix"))) &&
                    "active".Equals(Convert.ToString(EffectiveStage(metrics, "ocular"))),
                    15000, "cosmetic stages under edge motion");
                if (MetricInt("roi_calls") <= 0 || MetricDouble("roi_pixel_ratio") <= 0 ||
                    MetricDouble("roi_pixel_ratio") >= 1 || MetricInt("roi_pixels") >= MetricInt("full_pixels"))
                    throw new InvalidOperationException("roi_bucket counters do not prove reduced compositor work: calls=" +
                        MetricInt("roi_calls") + " ratio=" + metrics["roi_pixel_ratio"]);
                cases.Add("PHILTRIX/LIPTRIX/OCULATRIX/crease active; real ocular stage and roi counters verified");

                await Until(() => preview.Frame == null, 90000, "edge-motion tracking loss");
                AssertBlackOutput();
                await Until(() => preview.Frame != null && output.HasFrame, 20000,
                    "edge-motion recovery");
                if (MetricInt("wire_invalid") != 0)
                    throw new InvalidOperationException("Wire invalid frames under edge motion.");
                cases.Add("edge-motion occlusion + recovery clean, zero wire-invalid frames");

                // 4 — modeless Session diagnostics while streaming.
                OpenSessionDiagnostics();
                await Task.Delay(2200);
                if (diagForm == null || diagForm.IsDisposed)
                    throw new InvalidOperationException("Session diagnostics window did not open.");
                bool sections = false;
                foreach (System.Windows.Forms.Control control in diagForm.Controls)
                {
                    var box = control as System.Windows.Forms.TextBox;
                    if (box != null && box.Text.Contains("THROUGHPUT") &&
                        box.Text.Contains("RESOURCES & EXECUTION PROFILE"))
                        sections = true;
                }
                if (!sections)
                    throw new InvalidOperationException("Session diagnostics sections missing.");
                foreach (string tab in new[] { "Appearance", "Eyes", "Lips", "Skin", "Camera" })
                {
                    Navigate(tab);
                    await Task.Delay(50);
                    if (applying || !output.HasFrame)
                        throw new InvalidOperationException(ContinuitySnapshot("Diagnostics window disrupted the session"));
                }
                if (diagForm.Modal)
                    throw new InvalidOperationException("Session diagnostics window is modal.");
                cases.Add("Session diagnostics modeless, live 1 Hz, navigation + Clean Output unaffected");
                diagForm.Close();

                Stop();
                await Until(() => engine == null && !querying, 20000, "Parity stop");

                // 5 — 1080p30 + roi_bucket: SHM slot auto-sizing, zero overflow.
                width = 1920; height = 1080; fps = 30;
                schedulerProfile = "Balanced"; schedulerPriority = "normal"; schedulerAffinity = "os";
                replayEdgeMotion = false;
                SetProfile(Profiles.Neutral(), null, true);
                Start(false);
                await Until(() => preview.Frame != null && output.HasFrame, 65000,
                    "1080p session frame");
                await Until(() => metrics != null && metrics["shm_slot_bytes"] != null &&
                    metrics["transport_mode"] != null && MetricInt("output_width") == 1920 &&
                    MetricInt("output_height") == 1080, 25000, "1080p telemetry");
                if (MetricInt("output_width") != 1920 || MetricInt("output_height") != 1080 ||
                    MetricInt("shm_slot_bytes") != 6220800)
                    throw new InvalidOperationException("1080p slot sizing wrong: " +
                        metrics["output_width"] + "x" + metrics["output_height"] + " @ " +
                        metrics["shm_slot_bytes"]);
                if (!"shm".Equals(Convert.ToString(metrics["transport_mode"])) ||
                    MetricInt("wire_invalid") != 0 || MetricInt("shm_drops") != 0)
                    throw new InvalidOperationException("1080p transport degraded: " +
                        metrics["transport_mode"] + " invalid=" + metrics["wire_invalid"]);
                AssertScheduler("normal", null, "roi_bucket");
                cases.Add("1080p30 roi_bucket: 6,220,800 B payload slots (6,220,864 B/slot with header), " +
                    "shm transport, zero invalid/dropped frames");
                if (metrics["gpu_percent"] == null)
                    anomalies.Add("GPU utilisation sample unavailable (NVML absent) — gpu_percent null");

                engine.TerminateForValidation();
                await Until(() => engine == null, 8000, "worker termination");
                AssertBlackOutput();
                var measured = new Dictionary<string, object>(metrics ?? new Dictionary<string, object>());
                File.WriteAllText(result, new JavaScriptSerializer { MaxJsonLength = int.MaxValue }.Serialize(new {
                    result = "passed", cases, anomalies, metrics = measured,
                    metric_history = metricHistory }));
            }
            catch (Exception exception)
            {
                File.WriteAllText(result, exception.ToString() + "\r\n" + status.Text + "\r\n" +
                    (engine == null ? "" : engine.DiagnosticTail()) + "\r\nFRAME_TRACE\r\n" +
                    (engine == null ? "" : engine.FrameTraceTail()));
                Environment.ExitCode = 2;
            }
            finally { Close(); }
        }

        private static int BenchInt(string name, int fallback)
        {
            string value = Environment.GetEnvironmentVariable(name);
            int parsed;
            return value != null && int.TryParse(value, out parsed) ? parsed : fallback;
        }

        private async Task BenchmarkRun(string[] args)
        {
            // Configured by FLUXFORM_BENCH_* environment variables so
            // benchmark_parity.py can drive matched A/B sessions against the
            // real GUI transport, paint and resource paths.
            string result = args[7];
            try
            {
                python = args[1];
                source = args[2];
                rc3 = args[3];
                replayWorker = args[4];
                avatar = args[5];
                replayTarget = args[6];
                width = BenchInt("FLUXFORM_BENCH_WIDTH", 1280);
                height = BenchInt("FLUXFORM_BENCH_HEIGHT", 720);
                fps = BenchInt("FLUXFORM_BENCH_FPS", 60);
                preset = "Custom";
                schedulerProfile = Environment.GetEnvironmentVariable("FLUXFORM_BENCH_PROFILE") ?? "Balanced";
                schedulerPriority = Environment.GetEnvironmentVariable("FLUXFORM_BENCH_PRIORITY") ?? "normal";
                schedulerAffinity = Environment.GetEnvironmentVariable("FLUXFORM_BENCH_AFFINITY") ?? "os";
                compositorMode = Environment.GetEnvironmentVariable("FLUXFORM_BENCH_COMPOSITE") ?? "full";
                replayEdgeMotion = Environment.GetEnvironmentVariable("FLUXFORM_BENCH_EDGE") == "1";
                // Benchmark evidence streams to NDJSON; metricHistory remains
                // bounded exactly as it is in normal interactive sessions.
                int warmup = BenchInt("FLUXFORM_BENCH_WARMUP", 5);
                int duration = BenchInt("FLUXFORM_BENCH_DURATION", 12);
                Environment.SetEnvironmentVariable("FLUXFORM_REPLAY_PLAN",
                    "{\"duration\":" + (warmup + duration + 240) + "}");
                lastCameraId = "cam-" + new string('0', 24);
                lastCameraBackend = "msmf";
                camera = new CameraChoice { Id = lastCameraId, Backend = lastCameraBackend,
                    Name = "Generated replay" };
                gpen = 70;
                if (Environment.GetEnvironmentVariable("FLUXFORM_BENCH_UNLEASHED") == "1")
                {
                    var imported = Profiles.ImportUnleashed(ReferenceDotRoot());
                    SetProfile(imported.Values, null, true);
                }
                else
                    SetProfile(Profiles.Neutral(), null, true);
                OpenOutput();
                output.CloseGuard = true;
                AssertBlackOutput();
                metricHistory.Clear();
                benchmarkActive = true;
                string partialPath = result + ".rows.ndjson";
                try { File.Delete(partialPath); } catch (IOException) { }
                var rowSerializer = new JavaScriptSerializer { MaxJsonLength = int.MaxValue };
                var streamSync = new object();
                int streamedRows = 0;
                string streamError = null;
                long readyQpc = 0, firstFrameQpc = 0, activeStartQpc = 0, activeEndQpc = 0;
                using (var partial = new StreamWriter(partialPath, false))
                {
                    Action<string> mark = label => {
                        lock (streamSync)
                        {
                            try
                            {
                                partial.WriteLine(rowSerializer.Serialize(new {
                                    type = label, qpc = Stopwatch.GetTimestamp(),
                                    unix_ms = DateTimeOffset.UtcNow.ToUnixTimeMilliseconds() }));
                                partial.Flush();
                            }
                            catch (Exception error) { if (streamError == null) streamError = error.ToString(); }
                        }
                    };
                    Action<Dictionary<string, object>> sink = row => {
                        lock (streamSync)
                        {
                            // Benchmark evidence must never compromise the production
                            // GUI.  A synchronization/IO fault is recorded in the compact
                            // result instead of escaping through the UI poll timer.
                            try
                            {
                                partial.WriteLine(rowSerializer.Serialize(new {
                                    type = "row", streamed_index = streamedRows, row }));
                                streamedRows++;
                                partial.Flush();
                            }
                            catch (Exception error) { if (streamError == null) streamError = error.ToString(); }
                        }
                    };
                    MetricRowCreated += sink;
                    try
                    {
                        partial.WriteLine(rowSerializer.Serialize(new {
                            type = "header", width, height, fps, warmup, duration,
                            schedulerPriority, schedulerAffinity, compositorMode,
                            replayEdgeMotion, gpen, qpcFrequency = Stopwatch.Frequency,
                            format = "one JSON object per line; row events are authoritative full-fidelity telemetry" }));
                        partial.Flush();
                        mark("session_starting");
                        Start(false);
                        await Until(() => preview.Frame != null && output.HasFrame, 90000,
                            "benchmark session frame");
                        firstFrameQpc = Stopwatch.GetTimestamp();
                        mark("first_frame");
                        readyQpc = firstFrameQpc;
                        await Task.Delay(warmup * 1000);
                        activeStartQpc = Stopwatch.GetTimestamp();
                        mark("active_start");
                        for (int elapsed = 0; elapsed < duration; elapsed++)
                        {
                            await Task.Delay(1000);
                            if ((elapsed + 1) % 60 == 0)
                            {
                                int completedSeconds = elapsed + 1;
                                lock (streamSync)
                                {
                                    try
                                    {
                                        partial.WriteLine(rowSerializer.Serialize(new {
                                            type = "active_progress", elapsed_s = completedSeconds,
                                            qpc = Stopwatch.GetTimestamp(),
                                            unix_ms = DateTimeOffset.UtcNow.ToUnixTimeMilliseconds() }));
                                        partial.Flush();
                                    }
                                    catch (Exception error) { if (streamError == null) streamError = error.ToString(); }
                                }
                            }
                        }
                        mark("active_delay_complete");
                        activeEndQpc = Stopwatch.GetTimestamp();
                        mark("active_end");
                    }
                    finally { MetricRowCreated -= sink; }
                }
                if (engine != null) engine.TerminateForValidation();
                await Until(() => engine == null, 10000, "benchmark stop");
                File.WriteAllText(result, new JavaScriptSerializer { MaxJsonLength = int.MaxValue }.Serialize(new {
                    result = "passed",
                    config = new { width, height, fps, schedulerPriority, schedulerAffinity,
                        compositorMode, warmup, duration, replayEdgeMotion, gpen,
                        readyQpc, firstFrameQpc, activeStartQpc, activeEndQpc,
                        qpcFrequency = Stopwatch.Frequency,
                        rows_ndjson = partialPath, streamed_rows = streamedRows,
                        active_window_rule = "NDJSON row events are authoritative; select rows whose telemetry_qpc endpoint lies inside [activeStartQpc, activeEndQpc] using the active_start/active_end markers" },
                    rows_embedded = false,
                    stream_error = streamError,
                    compact_metadata_only = true }));
            }
            catch (Exception exception)
            {
                File.WriteAllText(result, new JavaScriptSerializer { MaxJsonLength = int.MaxValue }.Serialize(new {
                    result = "failed",
                    error = exception.ToString(),
                    status = status.Text,
                    diagnostic_tail = engine == null ? "" : engine.DiagnosticTail() }));
                Environment.ExitCode = 2;
            }
            finally { benchmarkActive = false; Close(); }
        }
    }
}
