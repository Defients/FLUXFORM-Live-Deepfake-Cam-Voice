using System;
using System.Collections.Generic;
using System.Diagnostics;
using System.Drawing;
using System.Drawing.Drawing2D;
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
            string trigger = Path.Combine(Path.GetTempPath(), "hold-" + Guid.NewGuid().ToString("N"));
            // The edits and their acknowledgments have variable duration.
            // Begin the loss fixture only after a verified baseline is visible.
            Environment.SetEnvironmentVariable("FLUXFORM_REPLAY_PLAN",
                new JavaScriptSerializer().Serialize(new { trigger, blank_start = 0.5,
                    blank_end = 1.9, disconnect_end = 2.9, duration = 75 }));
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
                // This session validates the fail-closed blackout mechanics
                // (bounded hold expiry, disconnect blackout).  Those are
                // Balanced-semantics behaviors; pin the policy explicitly so
                // the harness is independent of the product default.
                ApplyOutputPolicy(OutputPolicy.Balanced, continuityHoldMs);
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
                await Until(() => preview.Frame != null && output.HasFrame && !preview.IsHeldFrame &&
                    !identityVisualTransitionActive, 7000, "verified frame before short loss");
                File.WriteAllText(trigger, "ready");
                await Until(() => status.Text.Contains("holding last") && output.HasFrame,
                    14000, "short tracking-loss hold");
                await Until(() => preview.Caption == "Tracking lost" && !output.HasFrame, 2000, "no-face blackout");
                AssertBlackOutput();
                await Until(() => preview.Caption == "Waiting for CAMTRIX" && !output.HasFrame, 4000, "disconnect blackout");
                AssertBlackOutput();
                await Until(() => preview.Frame != null && output.HasFrame, 7000, "reconnect output");
                int count = metricsUpdates;
                await Until(() => metricsUpdates >= count + 2, 5000, "post-recovery telemetry");

                // Privacy cut in-process state proof: with a video delay deep
                // enough to hold queued frames, engaging the cut must leave the
                // clean output frameless almost at once — if the delay queue
                // were not retired, playback would visibly continue for the
                // full delay.  The worker is never disposed, and release
                // returns output on verified frames only.
                CleanOutputHost.VideoDelayMs = 1200;
                await Until(() => output.HasFrame, 5000, "frames flowing before privacy cut");
                var cutEngine = engine;
                TogglePrivacyCut();
                await Until(() => !output.HasFrame, 2000, "privacy cut retired the delay queue");
                if (!privacyCut || !ReferenceEquals(engine, cutEngine))
                    throw new InvalidOperationException("Privacy cut disturbed the visual worker.");
                if (!previewChip.Text.StartsWith("Privacy cut", StringComparison.Ordinal))
                    throw new InvalidOperationException("Privacy cut was not named in the session chip: " + previewChip.Text);
                AssertBlackOutput();
                TogglePrivacyCut();
                await Until(() => preview.Frame != null && output.HasFrame, 7000, "verified frame after privacy cut release");
                if (privacyCut) throw new InvalidOperationException("Privacy cut did not release.");
                CleanOutputHost.VideoDelayMs = 0;

                var measured = new Dictionary<string, object>(metrics);
                if (measured["gpen_mean"] == null || measured["ocular_mean"] == null ||
                    !Convert.ToBoolean(measured["ocular_active"]))
                    throw new InvalidOperationException("GPEN or OCULATRIX stage telemetry was missing.");
                using (var rendered = new System.Drawing.Bitmap(preview.Width, preview.Height))
                    preview.DrawToBitmap(rendered, preview.ClientRectangle);
                double accepted = guiFps, delivery = cleanFps, decoded = decodeMs, transfer = transferMs;
                double age = studioAgeMs, paint = preview.LastPaintMs;
                var terminating = engine;
                engine.TerminateForValidation();
                // Warm restart: proven death is answered with a bounded relaunch
                // in place.  The wire proof is unchanged — output is black with
                // no held frame from the moment of death, and the first frame
                // allowed back is the relaunched worker's first verified frame.
                await Until(() => !ReferenceEquals(engine, terminating), 8000, "worker termination");
                AssertBlackOutput();
                await Until(() => engine != null, 8000, "warm restart relaunch after proven death");
                AssertBlackOutput();
                await Until(() => preview.Frame != null && output.HasFrame, 45000, "verified frame after warm restart");
                File.WriteAllText(result, new JavaScriptSerializer { MaxJsonLength = int.MaxValue }.Serialize(new {
                    result = "passed", input = "procedural avatar and generated replay",
                    cases = new[] { "start via FLUXFORM.exe", "preference backup recovery", "startup black",
                        "SPECTRIX live-start suppression",
                        "SimSwap clean window", "soft appearance edit zero-blackout",
                        "strict appearance blackout", "identity preview capture", "makeup-only identity switch",
                        "configuration identity switch", "baseline identity restoration", "face occlusion blackout",
                        "simulated disconnect and recovery", "privacy cut retired delay queue and kept the worker alive",
                        "privacy cut release returned verified frames", "worker termination black",
                        "warm restart relaunch", "black until first verified frame after relaunch" },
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
            finally
            {
                Environment.SetEnvironmentVariable("FLUXFORM_REPLAY_PLAN", null);
                File.Delete(trigger);
                Close();
            }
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
                if (preview.IsIdentityTransitionFading || preview.IdentityTransitionFadePainted ||
                    (output != null && output.IsIdentityTransitionFading) ||
                    (output != null && output.SurfaceIdentityTransitionFadePainted)) fadeObserved = true;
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

        // Observe the two actual UI transitions, independent of the test
        // continuation's place in the Windows message queue.
        private bool measureBalanced;
        private long measuredHoldAt, measuredHoldDeadline, measuredClearAt, measuredHoldSequence;
        private long measuredUniqueAtHold, measuredUniqueAtClear;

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
                // Force a Studio scheduling miss after independent delivery.
                long beforeLate = preview.FrameSequence;
                long lateNow = Stopwatch.GetTimestamp();
                Display(new Engine.Frame { Sequence = beforeLate + 1, Generation = preview.FrameGeneration,
                    Received = lateNow, Age = 301, Provenance = ShmProtocol.ProvReplaceRequired }, lateNow);
                if (!output.HasFrame || !preview.IsHeldFrame || preview.FrameSequence != beforeLate ||
                    preview.Frame == null || preview.FrameUntil != long.MaxValue)
                    throw new InvalidOperationException(ContinuitySnapshot("Expired Studio packet disturbed verified delivery"));
                await Until(() => preview.FrameSequence > beforeLate && !preview.IsHeldFrame && output.HasFrame,
                    5000, "fresh replacement after late callback");
                cases.Add("late Studio packet rejected, independent Adaptive delivery retained and fresh frame resumed");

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
                measureBalanced = true;
                await Until(() => measuredHoldAt != 0, 45000, "balanced hold");
                long balancedHoldObservedQpc = measuredHoldAt;
                long balancedOriginalDeadlineQpc = measuredHoldDeadline;
                double balancedRemainingMs = (balancedOriginalDeadlineQpc - balancedHoldObservedQpc) *
                    1000.0 / Stopwatch.Frequency;
                if (balancedRemainingMs <= 0 || balancedRemainingMs > 301)
                    throw new InvalidOperationException("Balanced hold did not begin inside the original capture+300 ms deadline; remaining=" +
                        balancedRemainingMs.ToString("F1", System.Globalization.CultureInfo.InvariantCulture));
                await Until(() => measuredClearAt != 0 && preview.Frame == null && !output.HasFrame &&
                    (preview.Caption == "Tracking lost" || preview.Caption == "No verified face replacement"),
                    3000, "balanced original capture deadline");
                measureBalanced = false;
                long balancedClearedQpc = measuredClearAt;
                double uniqueObserveMs = (balancedClearedQpc - measuredHoldAt) * 1000.0 / Stopwatch.Frequency;
                bool heldUniqueStable = measuredUniqueAtHold == measuredUniqueAtClear;
                if (!heldUniqueStable)
                    throw new InvalidOperationException("Unique clean paint count advanced during the measured hold.");
                double balancedClearErrorMs = (balancedClearedQpc - balancedOriginalDeadlineQpc) *
                    1000.0 / Stopwatch.Frequency;
                if (balancedClearErrorMs < -20 || balancedClearErrorMs > 140)
                    throw new InvalidOperationException("Balanced output did not clear at the original frame deadline; error=" +
                        balancedClearErrorMs.ToString("F1", System.Globalization.CultureInfo.InvariantCulture) + " ms");
                AssertBlackOutput();
                freshnessEvidence["balanced_hold"] = new {
                    sequence = measuredHoldSequence, hold_qpc = measuredHoldAt, deadline_qpc = measuredHoldDeadline,
                    cleared_qpc = measuredClearAt, observed_after_ms = (Stopwatch.GetTimestamp() - measuredClearAt) * 1000.0 / Stopwatch.Frequency,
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

                ApplyOutputPolicy(OutputPolicy.Adaptive, continuityHoldMs);
                await Until(() => engine.AppliedRevision >= engine.RequestedRevision &&
                    "adaptive".Equals(Convert.ToString(EffectiveValue(metrics, "output_policy"))),
                    8000, "adaptive worker policy acknowledgement");
                // The replay occlusion windows are uniform zero-face frames, so a
                // correctly gated adaptive policy passes live camera frames through
                // them exactly like the explicit Live Camera policy does.  The
                // face-present, detection-unknown and unproven-startup gates are
                // pinned by the worker-side negative tests in verify_shm_protocol.py.
                await Until(() => preview.Frame != null && output.HasFrame &&
                    preview.IsPassthroughFrame && output.IsPassthroughFrame,
                    45000, "adaptive live output during zero-face occlusion");
                if (preview.IsHeldFrame || output.IsHeldFrame)
                    throw new InvalidOperationException("Adaptive Live output was incorrectly marked as a held frame.");
                long adaptiveSequence = preview.FrameSequence;
                long adaptivePaints = output.TotalUniquePaints;
                await Task.Delay(450);
                if (preview.FrameSequence <= adaptiveSequence)
                    throw new InvalidOperationException("Adaptive Live output did not advance frame sequence: " +
                        adaptiveSequence + " -> " + preview.FrameSequence);
                if (output.TotalUniquePaints <= adaptivePaints)
                    throw new InvalidOperationException("Adaptive Live clean output did not keep painting fresh frames.");
                if (!status.Text.Contains("no face in frame"))
                    anomalies.Add("local Studio status did not disclose adaptive live-camera output.");
                cases.Add("adaptive policy: live zero-face passthrough during occlusion, sequence advancing, no held-frame marking");
                await Until(() => preview.Frame != null && output.HasFrame && !preview.IsPassthroughFrame,
                    10000, "adaptive recovery to transformation");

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
                var terminatingEngine = engine;
                engine.TerminateForValidation();
                // Warm restart relaunches in place, so death is observed as the
                // engine reference changing (or null when the budget is spent);
                // output is black either way — the hold never survives death.
                await Until(() => !ReferenceEquals(engine, terminatingEngine), 8000, "worker termination");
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

        private static double StageWindowMean(Dictionary<string, object> metrics, string stage)
        {
            object windowed, rowValue, mean;
            if (metrics == null || !metrics.TryGetValue("stage_window_ms", out windowed) || windowed == null)
                return double.NaN;
            var rows = windowed as Dictionary<string, object>;
            if (rows == null || !rows.TryGetValue(stage, out rowValue)) return double.NaN;
            var row = rowValue as Dictionary<string, object>;
            return row != null && row.TryGetValue("mean", out mean) && mean != null
                ? Convert.ToDouble(mean) : double.NaN;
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
                    "{\"windows\":[],\"duration\":120}");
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
                // The direct rejected switches above intentionally leave the
                // attempted invalid source in the editor draft (that draft
                // protection is product behavior).  The cue-routing proof must
                // not deadlock behind its unrelated three-way draft prompt, so
                // after the rejection-hold proof restore the source that the
                // engine is actually still transforming with — the active valid
                // identity source.  This is test-state bookkeeping only; the
                // worker and output are untouched.
                if (!string.Equals(avatar ?? "", activeIdentityAvatar ?? "", StringComparison.OrdinalIgnoreCase))
                {
                    avatar = activeIdentityAvatar;
                    Title();
                }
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

        private static double RelativeLuminance(Color color)
        {
            Func<double, double> channel = value => {
                value /= 255.0;
                return value <= .04045 ? value / 12.92 : Math.Pow((value + .055) / 1.055, 2.4);
            };
            return .2126 * channel(color.R) + .7152 * channel(color.G) + .0722 * channel(color.B);
        }

        private static double ContrastRatio(Color foreground, Color background)
        {
            double first = RelativeLuminance(foreground), second = RelativeLuminance(background);
            if (first < second) { double swap = first; first = second; second = swap; }
            return (first + .05) / (second + .05);
        }

        private void ValidateAccessibilityContrast(List<string> cases)
        {
            var checks = new List<Tuple<string, Color, Color>>();
            foreach (Color surface in new[] { Ui.Obsidian, Ui.Carbon, Ui.CarbonRaised, Ui.ScarGlass, Prism.Panel, Prism.PanelRaised })
            {
                checks.Add(Tuple.Create("primary text", Ui.Spectral, surface));
                checks.Add(Tuple.Create("secondary text", Ui.Muted, surface));
                checks.Add(Tuple.Create("gold control text", Ui.GoldDim, surface));
            }
            foreach (Color surface in new[] { Prism.Panel, Prism.PanelRaised })
            {
                checks.Add(Tuple.Create("cyan status text", Ui.Cyan, surface));
                checks.Add(Tuple.Create("warning status text", Ui.Warning, surface));
                checks.Add(Tuple.Create("error status text", Ui.Error, surface));
            }
            foreach (Color surface in new[] { Ui.Blend(Ui.CarbonRaised, Ui.Spectral, .055),
                Ui.Blend(Ui.ScarDeep, Ui.Spectral, .08), Ui.Blend(Ui.CarbonRaised, Ui.Gold, .055), Ui.CarbonRaised })
                foreach (Color text in new[] { Ui.GoldDim, Ui.Muted, Ui.Spectral, Ui.Faint })
                    checks.Add(Tuple.Create("picker, menu, section, palette and queue foreground", text, surface));
            foreach (var state in new[] { "running", "queued", "failed", "paused", "completed", "canceled" })
            {
                var tone = RenderTone(state);
                checks.Add(Tuple.Create(state + " status", tone, Ui.Blend(Ui.ScarDeep, tone, .09)));
            }
            checks.Add(Tuple.Create("wizard instruction", Ui.GoldDim, Ui.Blend(Ui.Carbon, Ui.Gold, .05)));
            checks.Add(Tuple.Create("wizard badge", Ui.GoldDim, Ui.Blend(Ui.ScarDeep, Ui.Gold, .16)));
            checks.Add(Tuple.Create("dialog input", Ui.Spectral, Ui.Carbon));
            checks.Add(Tuple.Create("empty input hint", Ui.Muted, Ui.Carbon));
            checks.Add(Tuple.Create("inline error", Ui.Error, Ui.Obsidian));
            checks.Add(Tuple.Create("caption close", Color.White, Ui.Blend(Ui.Void, Ui.Error, .70)));
            foreach (var check in checks)
            {
                double ratio = ContrastRatio(check.Item2, check.Item3);
                if (ratio < 4.5)
                    throw new InvalidOperationException(check.Item1 + " contrast is only " + ratio.ToString("0.00", CultureInfo.InvariantCulture) +
                        ":1 on #" + check.Item3.R.ToString("X2", CultureInfo.InvariantCulture) + check.Item3.G.ToString("X2", CultureInfo.InvariantCulture) +
                        check.Item3.B.ToString("X2", CultureInfo.InvariantCulture) + ".");
            }
            // Primary actions paint white on the metallic ramp's brightest stop;
            // include the strongest hover lift so the proof covers interaction,
            // not only the resting gradient.
            Color brightestHover = Ui.Blend(Materials.GoldSpecularBrightest, Color.White, 16.0 / 255.0);
            double primary = ContrastRatio(Color.White, brightestHover);
            if (primary < 4.5)
                throw new InvalidOperationException("White primary-action text contrast is only " +
                    primary.ToString("0.00", CultureInfo.InvariantCulture) + ":1 on the brightest hover stop.");
            cases.Add("accessibility contrast: primary/secondary/status text and white primary-action text retain at least 4.5:1 contrast on their dark surfaces");
        }

        private static void PolishProof(bool pass, string name, List<string> cases)
        {
            if (!pass) throw new InvalidOperationException(name);
            cases.Add(name);
        }

        private void ValidatePolishMotion(List<string> cases)
        {
            MotionMode prior = Motion.Mode;
            try
            {
                Motion.ApplyMode(MotionMode.Living);
                using (var host = new Form { ShowInTaskbar = false, ClientSize = new Size(480, 390), BackColor = Ui.Void })
                {
                    var section = new FluxSection("Disclosure");
                    section.Body.Controls.Add(new Panel { Size = new Size(260, 100) });
                    var content = new Panel { Bounds = new Rectangle(0, 170, 240, 110), BackColor = Ui.Void };
                    var rail = new StepRail { Bounds = new Rectangle(0, 290, 240, 15) };
                    var scroll = new FluxScrollView { Bounds = new Rectangle(340, 0, 120, 90) };
                    scroll.Content.Controls.Add(new Panel { Size = new Size(70, 2500) });
                    var toast = new NoticeToast { Bounds = new Rectangle(0, 310, 310, 76), Visible = false };
                    var picker = new FluxDropdown { Left = 250, Top = 180, MaxPopupRows = 3 };
                    picker.Items.AddRange(new object[] { "First", "Second", "Third", "Fourth" });
                    host.Controls.AddRange(new Control[] { section, content, rail, scroll, toast, picker });
                    host.Show(this);
                    host.PerformLayout();
                    int full = section.Height;
                    section.Expanded = false;
                    section.Disclosure.Advance(80);
                    int middle = section.Height;
                    PolishProof(section.Body.Visible && middle < full && middle > section.Disclosure.Target,
                        "FluxSection clips its visible body at an intermediate closing height", cases);
                    section.Expanded = true;
                    bool continuous = section.Height == middle;
                    section.Disclosure.Complete();
                    PolishProof(continuous && section.Height == full && section.Body.Visible,
                        "FluxSection reverses without a jump and returns to measured height", cases);
                    section.Expanded = false;
                    section.Disclosure.Complete();
                    PolishProof(!section.Body.Visible && section.Height == section.Disclosure.Target,
                        "FluxSection retires its body only after collapse", cases);
                    Motion.ApplyMode(MotionMode.Reduced);
                    section.Expanded = true;
                    section.Disclosure.Advance(Motion.ExpandMs * .55 - 1);
                    bool shortened = section.Disclosure.Active;
                    section.Disclosure.Advance(2);
                    PolishProof(shortened && !section.Disclosure.Active && section.Height == full,
                        "Reduced disclosure duration is 55 percent of Living", cases);
                    Motion.ApplyMode(MotionMode.Living);
                    Action<Color> fill = color => {
                        while (content.Controls.Count > 0) content.Controls[0].Dispose();
                        content.Controls.Add(new Panel { BackColor = color, Dock = DockStyle.Fill });
                    };
                    fill(Color.Red);
                    var forward = WizardStepTransition.Change(content, 0, 1, () => { fill(Color.Blue); rail.Current = 1; });
                    if (forward == null) throw new InvalidOperationException("No outgoing wizard composite.");
                    forward.Phase.Advance(105);
                    rail.Position.Advance(105);
                    using (var image = new Bitmap(content.Width, content.Height))
                    {
                        forward.DrawToBitmap(image, content.ClientRectangle);
                        Color mix = image.GetPixel(100, 50);
                        PolishProof(mix.R > 0 && mix.B > 0 && rail.Position.Value > 0 && rail.Position.Value < 1,
                            "Wizard crossfade and segmented rail both reach intermediate states", cases);
                        var reverse = WizardStepTransition.Change(content, 1, 0, () => { fill(Color.Red); rail.Current = 0; });
                        reverse.DrawToBitmap(image, content.ClientRectangle);
                        PolishProof(image.GetPixel(100, 50) == mix && forward.Retired,
                            "Wizard reversal restarts at the current composite and releases prior bitmaps", cases);
                        reverse.Phase.Complete();
                        rail.Position.Complete();
                        rail.Settle.Complete();
                        PolishProof(reverse.Retired && content.Controls.Count == 1 && content.Controls[0].Bounds == content.ClientRectangle &&
                            rail.Position.Value == 0 && rail.Settle.Value == 1, "Wizard settles to the exact layout and rail endpoint", cases);
                    }
                    scroll.FitContent();
                    scroll.ScrollTo(3);
                    for (int i = 0; i < 4; i++) scroll.WheelScroll(-30);
                    scroll.ScrollMotion.Advance(42);
                    int lines = SystemInformation.MouseWheelScrollLines;
                    int final = Math.Min(scroll.Content.Height - scroll.Height + 8, 3 + (int)Math.Round(lines < 0 ? scroll.Height * .85 : Math.Max(1, lines) * 15));
                    bool moved = scroll.Content.Top < -3 && scroll.Content.Top > -final;
                    scroll.ScrollMotion.Complete();
                    PolishProof(moved && scroll.Content.Top == -final, "Fractional wheel deltas accumulate against the exact scroll target", cases);
                    scroll.WheelScroll(-120);
                    scroll.ScrollTo(17);
                    scroll.ScrollMotion.Complete();
                    PolishProof(scroll.Content.Top == -17, "ScrollTo cancels in-flight wheel motion synchronously", cases);
                    toast.Show("Saved", false);
                    toast.Entrance.Advance(45);
                    bool entered = toast.Entrance.Value > 0 && toast.Entrance.Value < 1;
                    toast.Show("Retry", true);
                    toast.Entrance.Complete();
                    toast.Dismiss();
                    PolishProof(entered && toast.IsError && !toast.Visible && !toast.Entrance.Active,
                        "Notice enters, accepts error preemption and supports immediate dismissal", cases);
                    var popup = picker.OpenPopupAt(picker, false);
                    if (popup == null || !popup.Visible) throw new InvalidOperationException("Overflow picker failed to open.");
                    bool active = picker.PopupEntrance.Active;
                    picker.PopupEntrance.Complete();
                    popup.Close();
                    PolishProof(active && picker.PopupEntrance.Value == 1 && popup.IsDisposed,
                        "Overflow dropdown entrance settles and dismissal is synchronous", cases);
                    using (var palette = (PaletteSurface)BuildCommandPaletteForm())
                    {
                        palette.Show(this);
                        bool opened = palette.Entrance.Active;
                        palette.Entrance.Complete();
                        bool arrived = palette.Opacity == 1;
                        SendMessage(palette.SearchBox.Handle, 0x0100, (IntPtr)(int)Keys.Escape, IntPtr.Zero);
                        PolishProof(opened && arrived && !palette.Visible, "Palette settles and Escape dismisses immediately", cases);
                    }
                    Motion.ApplyMode(MotionMode.Static);
                    section.Expanded = false;
                    var snap = WizardStepTransition.Change(content, 0, 1, () => { fill(Color.Blue); rail.Current = 1; });
                    scroll.ScrollTo(0);
                    scroll.WheelScroll(-120);
                    toast.Show("Saved", false);
                    var staticPopup = picker.OpenPopupAt(picker, false);
                    if (staticPopup == null || !staticPopup.Visible) throw new InvalidOperationException("Overflow picker failed to open.");
                    PolishProof(!section.Body.Visible && !section.Disclosure.Active && snap == null && rail.Position.Value == 1 &&
                        !rail.Position.Active && !scroll.ScrollMotion.Active && scroll.Content.Top < 0 && toast.Entrance.Value == 1 &&
                        picker.PopupEntrance.Value == 1 && !picker.PopupEntrance.Active,
                        "Static snaps disclosure, wizard, progress rail, wheel, toast and picker", cases);
                    staticPopup.Close();
                    using (var palette = (PaletteSurface)BuildCommandPaletteForm())
                    {
                        palette.Show(this);
                        PolishProof(!palette.Entrance.Active && palette.Opacity == 1, "Static palette appears without a fade", cases);
                    }
                }
            }
            finally { Motion.ApplyMode(prior); }
        }

        private async Task ValidatePolishInputs(List<string> cases)
        {
            using (var frame = new FluxNumberBox { Minimum = 1, Maximum = 60000 })
                PolishProof(frame.Value == 1 && frame.Input.Text == "1", "Raising the minimum initializes source frame one", cases);
            using (var box = new FluxNumberBox { Minimum = 0, Maximum = 99.9m, DecimalPlaces = 1, Increment = .5m, Value = 50m })
            {
                int notifications = 0;
                box.ValueChanged += delegate { notifications++; };
                box.StepBy(1);
                box.StepBy(-1);
                box.Wheel(new MouseEventArgs(MouseButtons.None, 0, 0, 0, 60));
                box.Wheel(new MouseEventArgs(MouseButtons.None, 0, 0, 0, 60));
                PolishProof(box.Value == 50.5m && notifications == 3, "Number box preserves decimal increments and high resolution wheel input", cases);
                box.Input.Text = "bad";
                box.Commit();
                bool reverted = box.Value == 50.5m;
                box.Input.Text = "120";
                box.Commit();
                PolishProof(reverted && box.Value == 99.9m && notifications == 4, "Number box rejects invalid text and clamps typed commits", cases);
            }
            using (var slider = new FluxSlider { WholeFrames = true, Maximum = 30001 })
            {
                slider.Value = 23456.78;
                bool rounded = slider.Value == 23457;
                slider.Value = 40000;
                PolishProof(rounded && slider.Value == 30001, "Comparison slider uses integral frames and reaches its last frame", cases);
            }
            var toggle = new FluxToggleRow { Text = "Optional", Checked = true };
            using (var prompt = new FluxInputDialog("Save", "Identity name", "Test", "", "Save", IdentityStore.NormalizeName, toggle))
            {
                prompt.Show(this);
                bool invalid = !prompt.TryCommit() && prompt.Error.Text.Length > 0 && prompt.Visible;
                SendMessage(toggle.Switch.Handle, 0x0100, (IntPtr)(int)Keys.Space, IntPtr.Zero);
                prompt.Input.Text = "Name";
                PolishProof(invalid && prompt.TryCommit() && prompt.Error.Text.Length == 0 && prompt.Result == "Name" && !toggle.Checked,
                    "Prompt retains invalid drafts, handles keyboard toggles and accepts a corrected name", cases);
            }
            using (var color = new FluxColorDialog(Color.FromArgb(40, 55, 225)))
                PolishProof(color.SelectedColor.ToArgb() == Color.FromArgb(40, 55, 225).ToArgb(), "RGB picker preserves input bytes", cases);
            string folder = Path.Combine(Path.GetTempPath(), "fluxform-selection-" + Guid.NewGuid().ToString("N"));
            Directory.CreateDirectory(folder);
            string existing = Path.Combine(folder, "example.json");
            try
            {
                File.WriteAllText(existing, "{}");
                foreach (var mode in new[] { FluxPathDialog.Purpose.Open, FluxPathDialog.Purpose.Save, FluxPathDialog.Purpose.Folder })
                using (var dialog = new FluxPathDialog(mode) { InitialDirectory = folder, FileName = mode == FluxPathDialog.Purpose.Open ? "example.json" : "fresh", Filter = "JSON|*.json" })
                {
                    dialog.Show(this);
                    for (int i = 0; !dialog.Ready && i < 100; i++) await Task.Delay(20);
                    if (!dialog.Ready) throw new IOException("Path browser did not open the fixture folder.");
                    ((FluxButton)dialog.AcceptButton).PerformClick();
                    string actual = mode == FluxPathDialog.Purpose.Folder ? dialog.SelectedPath : dialog.FileName;
                    string expected = mode == FluxPathDialog.Purpose.Folder ? folder : mode == FluxPathDialog.Purpose.Open ? existing : Path.Combine(folder, "fresh.json");
                    PolishProof(dialog.DialogResult == DialogResult.OK && actual == expected && !File.Exists(Path.Combine(folder, "fresh.json")),
                        "Path picker validates " + mode + " without writing the selected path", cases);
                }
                using (var dialog = new FluxPathDialog(FluxPathDialog.Purpose.Save) { InitialDirectory = folder, FileName = existing })
                {
                    dialog.Show(this);
                    for (int i = 0; !dialog.Ready && i < 100; i++) await Task.Delay(20);
                    bool confirmed = false;
                    dialog.BeginInvoke(new Action(() => {
                        var question = Application.OpenForms.OfType<FluxDialog>().FirstOrDefault();
                        if (question != null) { confirmed = true; question.Close(); }
                    }));
                    ((FluxButton)dialog.AcceptButton).PerformClick();
                    PolishProof(confirmed && dialog.DialogResult != DialogResult.OK && File.ReadAllText(existing) == "{}",
                        "Canceling overwrite keeps the picker open and preserves the original file", cases);
                }
            }
            finally { File.Delete(existing); Directory.Delete(folder); }
        }

        private void ValidateMotionModeCompletion(List<string> cases)
        {
            MotionMode backup = Motion.Mode;
            using (var owner = new Control())
            {
                try
                {
                    Motion.ApplyMode(MotionMode.Living);
                    var channel = new MotionChannel(owner);
                    channel.Snap(0);
                    channel.To(1.0, 1000);
                    channel.Advance(100);
                    if (channel.Value <= 0.0 || channel.Value >= 1.0)
                        throw new InvalidOperationException("Motion channel did not enter an intermediate state for the mode-transition probe.");
                    Motion.ApplyMode(MotionMode.Static);
                    if (Math.Abs(channel.Value - 1.0) > .001)
                        throw new InvalidOperationException("Motion mode transition stranded a channel at " + channel.Value.ToString(CultureInfo.InvariantCulture) + ".");
                    channel.To(.35, 1000);
                    if (Math.Abs(channel.Value - .35) > .001)
                        throw new InvalidOperationException("Static motion mode did not snap a new transition immediately.");
                    Motion.ApplyMode(MotionMode.Reduced);
                    var reduced = new MotionChannel(owner);
                    reduced.Snap(0);
                    reduced.To(1.0, 1000);
                    reduced.Advance(600);
                    if (Math.Abs(reduced.Value - 1.0) > .001)
                        throw new InvalidOperationException("Reduced motion did not materially shorten a transition.");
                    Motion.ApplyMode(MotionMode.Living);
                    var living = new MotionChannel(owner);
                    living.Snap(0);
                    living.To(1.0, 1000);
                    living.Advance(600);
                    if (living.Value >= .999)
                        throw new InvalidOperationException("Living motion comparison unexpectedly completed inside the reduced-motion probe window.");
                    cases.Add("interface motion: mode transitions complete in-flight channels, Reduced materially shortens transitions and Static mode snaps without a decorative clock");
                }
                finally
                {
                    Motion.ApplyMode(backup);
                }
            }
        }

        private static void PaintBrandMark(BrandMark surface, Bitmap target)
        {
            using (var graphics = Graphics.FromImage(target))
            using (var args = new PaintEventArgs(graphics, new Rectangle(0, 0, target.Width, target.Height)))
            {
                var method = typeof(BrandMark).GetMethod("OnPaint",
                    System.Reflection.BindingFlags.NonPublic | System.Reflection.BindingFlags.Instance);
                if (method == null) throw new InvalidOperationException("BrandMark paint method missing.");
                method.Invoke(surface, new object[] { args });
            }
        }

        private static void PaintStatusChip(StatusChip surface, Bitmap target)
        {
            using (var graphics = Graphics.FromImage(target))
            using (var args = new PaintEventArgs(graphics, new Rectangle(0, 0, target.Width, target.Height)))
            {
                var method = typeof(StatusChip).GetMethod("OnPaint",
                    System.Reflection.BindingFlags.NonPublic | System.Reflection.BindingFlags.Instance);
                if (method == null) throw new InvalidOperationException("StatusChip paint method missing.");
                method.Invoke(surface, new object[] { args });
            }
        }

        private static int CountVocalResonancePixels(Bitmap bitmap)
        {
            int count = 0;
            for (int y = 0; y < bitmap.Height; y++)
                for (int x = 0; x < bitmap.Width; x++)
                {
                    Color pixel = bitmap.GetPixel(x, y);
                    int max = Math.Max(pixel.R, Math.Max(pixel.G, pixel.B));
                    int min = Math.Min(pixel.R, Math.Min(pixel.G, pixel.B));
                    if (max - min < 10) continue;
                    bool cyan = pixel.G > pixel.R + 5 && pixel.B > pixel.R + 5;
                    bool violet = pixel.B > pixel.G + 5 && pixel.R > pixel.G + 2;
                    bool gold = pixel.R > pixel.B + 6 && pixel.G > pixel.B + 2;
                    if (cyan || violet || gold) count++;
                }
            return count;
        }

        private static int RenderWideVocalResonanceCount(double activity)
        {
            using (var bitmap = new Bitmap(240, 130))
            using (var graphics = Graphics.FromImage(bitmap))
            {
                graphics.Clear(Ui.Ink);
                graphics.SmoothingMode = SmoothingMode.AntiAlias;
                VocalResonance.PaintWide(graphics, new Rectangle(8, 8, 224, 114), activity, .27);
                return CountVocalResonancePixels(bitmap);
            }
        }

        private static int CountPixelDifferences(Bitmap first, Bitmap second)
        {
            if (first.Width != second.Width || first.Height != second.Height)
                throw new InvalidOperationException("Bitmap comparison dimensions differ.");
            int count = 0;
            for (int y = 0; y < first.Height; y++)
                for (int x = 0; x < first.Width; x++)
                {
                    Color a = first.GetPixel(x, y), b = second.GetPixel(x, y);
                    if (Math.Abs(a.R - b.R) + Math.Abs(a.G - b.G) + Math.Abs(a.B - b.B) > 3) count++;
                }
            return count;
        }

        private void ValidateChromaticBrand(List<string> cases)
        {
            if (Ui.FluxViolet != Color.FromArgb(148, 86, 232) || Ui.FluxHighlight != Color.FromArgb(198, 160, 255) ||
                Ui.FluxDepth != Color.FromArgb(91, 42, 174) || Ui.FluxBloom != Color.FromArgb(148, 86, 232))
                throw new InvalidOperationException("FLUX chromatic brand tokens do not match their canonical hex values.");
            using (var mark = new BrandMark { Width = Ui.S(360), Height = Ui.S(60), BackColor = Ui.Void })
            {
                mark.SetFluxState(FluxBrandState.Live);
                long started = Stopwatch.GetTimestamp();
                while (mark.ActivationEnergy < .999 &&
                    (Stopwatch.GetTimestamp() - started) * 1000.0 / Stopwatch.Frequency < 900)
                {
                    Application.DoEvents();
                    System.Threading.Thread.Sleep(15);
                }
                if (mark.ActivationEnergy < .999)
                    throw new InvalidOperationException("Living X activation did not reach the live state.");
                if (!mark.ChromaticAssetsReady)
                    throw new InvalidOperationException("Living X chromatic body, bloom or clip assets were not cached.");
                using (var pixels = new Bitmap(mark.Width, mark.Height))
                {
                    PaintBrandMark(mark, pixels);
                    var bounds = mark.ChromaticAssetBounds;
                    int violet = 0, highlight = 0, midtone = 0;
                    for (int y = Math.Max(0, bounds.Top); y < Math.Min(pixels.Height, bounds.Bottom); y++)
                        for (int x = Math.Max(0, bounds.Left); x < Math.Min(pixels.Width, bounds.Right); x++)
                        {
                            Color pixel = pixels.GetPixel(x, y);
                            if (pixel.B > 180 && pixel.R > 100 && pixel.G < 170 && pixel.B > pixel.R + 20) violet++;
                            if (pixel.R > 175 && pixel.G > 90 && pixel.B > 220) highlight++;
                            if (pixel.R > 90 && pixel.R < 175 && pixel.G < 115 && pixel.B > 150) midtone++;
                        }
                    if (violet < 20 || highlight < 4 || midtone < 12)
                        throw new InvalidOperationException("Living X did not render a violet gradient with crystalline highlight.");
                }
                mark.SetFluxState(FluxBrandState.Standby);
                started = Stopwatch.GetTimestamp();
                while (mark.ActivationEnergy > .001 &&
                    (Stopwatch.GetTimestamp() - started) * 1000.0 / Stopwatch.Frequency < 900)
                {
                    Application.DoEvents();
                    System.Threading.Thread.Sleep(15);
                }
                if (mark.ActivationEnergy > .001)
                    throw new InvalidOperationException("Living X did not return smoothly to standby.");
            }
            cases.Add("chromatic brand: canonical violet tokens, cached X body/bloom assets, gradient highlight and live/standby activation transition verified");
        }

        // Voice model load progress and vocal resonance: progress fraction and
        // activity both clamp deterministically; load stages increase energy;
        // ready/failure hide the ornament; the static-motion paint path is
        // verified by pixel evidence rather than visual inspection alone.
        private void ValidateVoiceLoadProgress(List<string> cases)
        {
            MotionMode motionBackup = Motion.Mode;
            try
            {
                Motion.ApplyMode(MotionMode.Static);
                if (VocalResonance.FadeMilliseconds != 3000)
                    throw new InvalidOperationException("Vocal resonance presence fade is not three seconds.");
                using (var chip = new StatusChip { Width = 260, Height = 32, BackColor = Ui.Ink })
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

                    chip.ResonanceActivity = 1.4;
                    if (chip.ResonanceActivity != 1 || chip.ResonanceRenderedActivity != 1)
                        throw new InvalidOperationException("StatusChip resonance activity did not clamp and render at 1 in Static motion.");
                    int resonanceDifference;
                    using (var litPixels = new Bitmap(chip.Width, chip.Height))
                    using (var hiddenPixels = new Bitmap(chip.Width, chip.Height))
                    {
                        PaintStatusChip(chip, litPixels);
                        chip.ResonanceActivity = 0;
                        if (chip.ResonanceRenderedActivity != 0)
                            throw new InvalidOperationException("StatusChip resonance did not hide immediately at zero activity.");
                        PaintStatusChip(chip, hiddenPixels);
                        resonanceDifference = CountPixelDifferences(litPixels, hiddenPixels);
                    }
                    if (resonanceDifference < 20)
                        throw new InvalidOperationException("StatusChip resonance did not visibly change the chip paint output; differing pixels=" + resonanceDifference + ".");
                }

                double idle = VoiceResonanceActivity(true, false, false, null);
                double starting = VoiceResonanceActivity(true, false, true, null);
                var telemetry = new VoxtrixHost.Telemetry { Running = true, NeuralActive = true, NeuralState = "starting", NeuralLoadSteps = 6 };
                telemetry.NeuralLoadStep = 1;
                double stage1 = VoiceResonanceActivity(true, true, true, telemetry);
                telemetry.NeuralLoadStep = 2;
                double stage2 = VoiceResonanceActivity(true, true, true, telemetry);
                telemetry.NeuralLoadStep = 3;
                double stage3 = VoiceResonanceActivity(true, true, true, telemetry);
                if (!(idle > 0 && idle < starting && starting < stage1 && stage1 < stage2 && stage2 < stage3))
                    throw new InvalidOperationException("Vocal resonance activity is not monotonic from stopped through neural-load stages.");
                telemetry.NeuralLoadStep = 6;
                telemetry.NeuralState = "ready";
                if (VoiceResonanceActivity(true, true, true, telemetry) != 0)
                    throw new InvalidOperationException("Vocal resonance did not hide when the neural worker became ready.");
                telemetry.NeuralState = "failed";
                if (VoiceResonanceActivity(true, true, true, telemetry) != 0)
                    throw new InvalidOperationException("Vocal resonance did not hide for a neural failure.");
                if (VoiceResonanceActivity(false, false, false, null) != 0)
                    throw new InvalidOperationException("Vocal resonance did not hide when the voice add-on is unavailable.");

                int zeroPixels = RenderWideVocalResonanceCount(0);
                int idlePixels = RenderWideVocalResonanceCount(idle);
                int stage3Pixels = RenderWideVocalResonanceCount(stage3);
                if (zeroPixels != 0 || idlePixels < 8 || stage3Pixels <= idlePixels)
                    throw new InvalidOperationException("Wide vocal resonance pixel evidence regressed: zero=" + zeroPixels +
                        ", idle=" + idlePixels + ", stage3=" + stage3Pixels + ".");
            }
            finally
            {
                Motion.ApplyMode(motionBackup);
            }
            cases.Add("voice load progress and vocal resonance: progress clamps, stopped/start/stage activity is monotonic, ready/failure/unavailable hide, chip and wide ornament render deterministic chromatic pixels in Static motion");
        }

        private void ValidateTooltipPresentation(List<string> cases)
        {
            bool tipsBackup = tipsEnabled;
            try
            {
                tipsEnabled = false;
                ApplyTipsPreference();
                if (!hints.Active) throw new InvalidOperationException("Hover help was disabled with first-run tips.");
                var layout = typeof(Ui).GetMethod("LayoutTooltip",
                    System.Reflection.BindingFlags.NonPublic | System.Reflection.BindingFlags.Static);
                if (layout == null) throw new InvalidOperationException("Tooltip layout renderer is missing.");
                object[] args = new object[] { "Reset  neutral with Ctrl+K; never remove file.index.", 240, null, null };
                var lines = (System.Collections.IList)layout.Invoke(null, args);
                if (lines.Count == 0 || (int)args[2] <= 0 || (int)args[3] <= 0)
                    throw new InvalidOperationException("Tooltip layout did not measure a readable surface.");
                bool gold = false, cyan = false, warning = false, violet = false;
                foreach (System.Collections.IList line in lines)
                    foreach (object word in line)
                    {
                        Color color = (Color)word.GetType().GetField("Color").GetValue(word);
                        gold |= color == Ui.Gold;
                        cyan |= color == Ui.Cyan;
                        warning |= color == Ui.Warning;
                        violet |= color == Ui.Rupture;
                    }
                if (!gold || !cyan || !warning || !violet)
                    throw new InvalidOperationException("Tooltip semantic color emphasis is incomplete.");
                cases.Add("tooltips: hover help survives first-run tip preference; normalized layout colorizes actions, shortcuts, cautions and file types");
            }
            finally
            {
                tipsEnabled = tipsBackup;
                ApplyTipsPreference();
            }
        }

        private void ValidateVoiceTuningScrollPersistence(List<string> cases)
        {
            Size sizeBackup = ClientSize;
            bool advancedBackup = voiceAdvancedOpen;
            bool simpleBackup = voiceTuningSimple;
            bool presenceBackup = voicePresenceExpanded;
            string tuningModel = voiceModelPath;
            string indexBackup = voiceIndexPath;
            bool devicesQueriedBackup = voiceDevicesQueried;
            string voiceRootBackup = Environment.GetEnvironmentVariable("FLUXFORM_VOXTRIX_ROOT");
            string voiceFixture = Path.Combine(Path.GetTempPath(), "fluxform-authoring-voxtrix");
            try
            {
                Directory.CreateDirectory(Path.Combine(voiceFixture, "host"));
                Directory.CreateDirectory(Path.Combine(voiceFixture, "runtime"));
                Directory.CreateDirectory(Path.Combine(voiceFixture, "worker", "rvc_core", "assets", "hubert_base"));
                Directory.CreateDirectory(Path.Combine(voiceFixture, "worker", "rvc_core", "assets", "rmvpe"));
                File.WriteAllText(Path.Combine(voiceFixture, "host", "voxtrix-host.exe"), "authoring fixture");
                File.WriteAllText(Path.Combine(voiceFixture, "runtime", "python.exe"), "authoring fixture");
                File.WriteAllText(Path.Combine(voiceFixture, "worker", "rvc_worker.py"), "# authoring fixture");
                File.WriteAllText(Path.Combine(voiceFixture, "worker", "model_security.py"), "# authoring fixture");
                File.WriteAllText(Path.Combine(voiceFixture, "worker", "model_assets.py"), "# authoring fixture");
                File.WriteAllText(Path.Combine(voiceFixture, "GET-VOXTRIX-MODELS.cmd"), "@echo off\r\nrem authoring fixture\r\n");
                File.WriteAllText(Path.Combine(voiceFixture, "worker", "rvc_core", "assets", "hubert_base", "pytorch_model.bin"), "fixture");
                string rmvpeFixture = Path.Combine(voiceFixture, "worker", "rvc_core", "assets", "rmvpe", "rmvpe.pt");
                File.WriteAllText(rmvpeFixture, "fixture");
                Environment.SetEnvironmentVariable("FLUXFORM_VOXTRIX_ROOT", voiceFixture);
                File.Delete(rmvpeFixture);
                string rmvpeNext, rmvpeAction;
                Action rmvpeHandler;
                VoiceNextRequirement(out rmvpeNext, out rmvpeAction, out rmvpeHandler);
                if (rmvpeNext != VoiceRmvpeMissingProblem || rmvpeAction != "Get voice models" || rmvpeHandler == null)
                    throw new InvalidOperationException("Missing RMVPE did not offer the elevated VOXTRIX model helper. message=" +
                        (rmvpeNext ?? "<null>") + " action=" + (rmvpeAction ?? "<null>"));
                if (rmvpeNext.Length > 40)
                    throw new InvalidOperationException("Missing-RMVPE warning regressed into a long operational explanation.");
                File.WriteAllText(rmvpeFixture, "fixture");
                cases.Add("voice RMVPE warning: concise missing-model message exposes the verified model helper action");
                ClientSize = new Size(Ui.S(1200), Ui.S(650));
                // The intentionally corrupt add-on fixture proves missing-model
                // copy only; it is not executable.  Layout coverage below must
                // not turn that fixture into a real endpoint probe.
                voiceDevicesQueried = true;
                Navigate("Voice");
                voiceTuningSimple = false;
                voiceAdvancedOpen = true;
                SelectVoicePair(Path.Combine(voiceFixture, "authoring-probe.pth"));
                voiceIndexPath = Path.Combine(root, "authoring-probe.index");
                RebuildVoiceTuning(false);
                LayoutShell();
                voiceTuning.SetBounds(0, 0, Ui.S(340), Ui.S(600));
                voiceTuning.Visible = true;
                Application.DoEvents();
                int maxScroll = Math.Max(0, voiceTuningContent.Height - voiceTuningScroll.Height + 8);
                if (maxScroll < 40)
                {
                    int probeBottom = 0;
                    foreach (Control probe in voiceTuningContent.Controls) probeBottom = Math.Max(probeBottom, probe.Bottom);
                    throw new InvalidOperationException("Expanded voice tuning did not produce a scrollable advanced panel. contentH=" +
                        voiceTuningContent.Height + " viewH=" + voiceTuningScroll.Height + " rows=" + voiceTuningContent.Controls.Count +
                        " lastBottom=" + probeBottom + " simple=" + voiceTuningSimple + " advancedOpen=" + voiceAdvancedOpen +
                        " tuneVisible=" + voiceTuning.Visible + " tuneW=" + voiceTuning.Width + " x" + voiceTuning.Height);
                }
                int target = Math.Min(160, maxScroll);
                int arrangedBottom = 0;
                foreach (Control probe in voiceTuningContent.Controls) arrangedBottom = Math.Max(arrangedBottom, probe.Bottom);
                voiceTuningScroll.ScrollTo(target);
                int before = voiceTuningContent.Top;
                if (before != -target) throw new InvalidOperationException("Voice tuning scroll did not reach the requested position. target=" + target +
                    " top=" + before + " contentH=" + voiceTuningContent.Height + " extentBottom=" + arrangedBottom + " viewH=" + voiceTuningScroll.Height);
                RebuildVoiceTuning(false);
                Application.DoEvents();
                if (voiceTuningContent.Top != before)
                    throw new InvalidOperationException("Voice tuning rebuild reset the right-side scroll position.");
                var clearButton = voiceTuningContent.Controls.OfType<FlowLayoutPanel>()
                    .SelectMany(row => row.Controls.OfType<FluxButton>())
                    .FirstOrDefault(button => button.Text == "Clear");
                if (clearButton == null || !clearButton.Enabled)
                    throw new InvalidOperationException("Voice tuning clear-index button was not available for the scroll regression.");
                voiceTuning.SetBounds(0, 0, Ui.S(340), Ui.S(600));
                voiceTuning.Visible = true;
                clearButton.PerformClick();
                if (voiceIndexPath != null || voiceTuningContent.Top != before)
                    throw new InvalidOperationException("Clearing the voice index reset the right-side scroll position: index=" +
                        (voiceIndexPath ?? "<null>") + ", top=" + voiceTuningContent.Top + ", expected=" + before + ".");
                cases.Add("voice tuning: index add/clear and advanced rebuild preserve right-panel scroll position");

                // Bottom reachability: the content panel must own every arranged
                // row (Win32 clips child windows at its client edge), and the
                // maximum scroll position must land the final row fully inside
                // the viewport — the regression that hid Mute monitoring and
                // the expert expander no matter how far the user scrolled.
                Application.DoEvents();
                int lastBottom = 0;
                foreach (Control probe in voiceTuningContent.Controls)
                    if (probe.Visible) lastBottom = Math.Max(lastBottom, probe.Bottom);
                if (voiceTuningContent.Height < lastBottom)
                    throw new InvalidOperationException("Voice tuning content height " + voiceTuningContent.Height +
                        " is shorter than its last arranged row at " + lastBottom + "; trailing rows are clipped out of existence.");
                int fullScroll = Math.Max(0, voiceTuningContent.Height - voiceTuningScroll.Height + 8);
                voiceTuningScroll.ScrollTo(fullScroll);
                if (voiceTuningContent.Top != -fullScroll)
                    throw new InvalidOperationException("Voice tuning scroll cannot reach the bottom row.");
                if (voiceTuningContent.Top + lastBottom > voiceTuningScroll.Height)
                    throw new InvalidOperationException("Voice tuning bottom row stays below the viewport at maximum scroll.");
                cases.Add("voice tuning: content height owns every row and maximum scroll reveals the final control");

                // Detail-level split: Simple keeps the conversion essentials and
                // drops the acoustic authoring sections and the expert expander;
                // Advanced restores them.  The switch itself must be the first
                // row in both levels so the way back never scrolls away.
                voiceTuningSimple = true;
                RebuildVoiceTuning(false);
                Application.DoEvents();
                // The routing guidance must be tall enough for its wrapped text —
                // a fixed-height label clipped the paragraph mid-sentence.
                foreach (Control probe in voiceTuningContent.Controls)
                {
                    var probeLabel = probe as Label;
                    if (probeLabel != null && probeLabel.Text != null && probeLabel.Text.Contains("virtual-cable") &&
                        probeLabel.Height < WrappedTextHeight(probeLabel.Text, probeLabel.Font, probeLabel.Width, 10))
                        throw new InvalidOperationException("Voice tuning routing guidance is shorter than its wrapped text.");
                }
                cases.Add("voice tuning: routing guidance height fits the full wrapped paragraph");
                bool sawPresence = false, sawConversion = false, sawExpert = false, sawMonitor = false, sawRouting = false;
                Action<Control> scan = null;
                scan = parent => {
                    foreach (Control child in parent.Controls)
                    {
                        var label = child as Label;
                        if (label != null)
                        {
                            if (label.Text == "Presence") sawPresence = true;
                            if (label.Text == "Conversion") sawConversion = true;
                            if (label.Text == "Routing") sawRouting = true;
                            if (label.Text == "Hear myself (monitoring)") sawMonitor = true;
                        }
                        var button = child as FluxButton;
                        if (button != null && button.Text == "Expert settings") sawExpert = true;
                        scan(child);
                    }
                };
                scan(voiceTuningContent);
                if (sawPresence) throw new InvalidOperationException("Simple voice tuning still shows the acoustic Presence section.");
                if (sawExpert) throw new InvalidOperationException("Simple voice tuning still shows the expert expander.");
                if (!sawConversion || !sawMonitor) throw new InvalidOperationException("Simple voice tuning lost the conversion essentials.");
                var switchRow = voiceTuningContent.Controls.OfType<FlowLayoutPanel>().FirstOrDefault();
                if (switchRow == null || !switchRow.Controls.OfType<FluxButton>().Any(button => button.Text == "Simple"))
                    throw new InvalidOperationException("Voice tuning detail switch is not the first row.");
                if (!sawRouting) throw new InvalidOperationException("Simple voice tuning lost the routing section.");
                // The output level control sits above the Routing heading —
                // regression pin for the requested simple-page layout.
                int volumeAt = -1, routingAt = -1, monitorAt = -1, muteAt = -1, codecAt = -1;
                for (int i = 0; i < voiceTuningContent.Controls.Count; i++)
                {
                    var probeParam = voiceTuningContent.Controls[i] as PrecisionControl;
                    if (probeParam != null && probeParam.ParameterKey == "voice_output_volume" && volumeAt < 0) volumeAt = i;
                    var probeLabel = voiceTuningContent.Controls[i] as Label;
                    if (probeLabel != null && probeLabel.Text == "Routing" && routingAt < 0) routingAt = i;
                    foreach (Control inner in voiceTuningContent.Controls[i].Controls)
                    {
                        var innerLabel = inner as Label;
                        if (innerLabel == null) continue;
                        if (innerLabel.Text == "Hear myself (monitoring)" && monitorAt < 0) monitorAt = i;
                        else if (innerLabel.Text == "Mute monitoring" && muteAt < 0) muteAt = i;
                        else if (innerLabel.Text == "Codec preview on monitor" && codecAt < 0) codecAt = i;
                    }
                }
                if (volumeAt < 0) throw new InvalidOperationException("Simple voice tuning lost the output volume control.");
                if (routingAt < 0 || volumeAt > routingAt)
                    throw new InvalidOperationException("Simple voice tuning output volume must sit above the Routing heading.");
                cases.Add("voice tuning: simple output volume sits above the routing section");
                // Monitoring lives directly under the output level; codec
                // preview anchors the bottom of the sheet.
                if (monitorAt < 0 || muteAt < 0 || monitorAt <= volumeAt || muteAt != monitorAt + 1 || routingAt <= muteAt)
                    throw new InvalidOperationException("Simple voice tuning monitoring pair must sit between output volume and the Routing heading. " +
                        "volume=" + volumeAt + " monitor=" + monitorAt + " mute=" + muteAt + " routing=" + routingAt);
                if (codecAt != voiceTuningContent.Controls.Count - 1)
                    throw new InvalidOperationException("Simple voice tuning codec preview must be the last row. codec=" + codecAt +
                        " rows=" + voiceTuningContent.Controls.Count);
                cases.Add("voice tuning: monitoring pair sits under output volume, codec preview anchors the bottom");
                bool previousSource = voiceSynthetic, previousMonitor = voiceMonitorEnabled, previousMute = voiceMonitorMuted;
                try
                {
                    voiceSynthetic = true;
                    voiceMonitorEnabled = voiceMonitorMuted = false;
                    RebuildVoiceTuning(false);
                    var switches = voiceTuningContent.Controls.Cast<Control>()
                        .SelectMany(row => row.Controls.OfType<FluxToggle>()).ToList();
                    var monitorSwitch = switches.Single(item => Equals(item.Tag, "voice_monitor_enabled"));
                    var muteSwitch = switches.Single(item => Equals(item.Tag, "voice_monitor_muted"));
                    var sourceSwitch = switches.Single(item => Equals(item.Tag, "voice_synthetic"));
                    if (!monitorSwitch.Enabled || !muteSwitch.Enabled || !sourceSwitch.Enabled || !sourceSwitch.Checked)
                        throw new InvalidOperationException("Simple tuning cannot configure monitoring during synthetic setup.");
                    muteSwitch.Checked = true;
                    monitorSwitch.Checked = true;
                    if (!voiceMonitorMuted || !voiceMonitorEnabled || !voiceSynthetic)
                        throw new InvalidOperationException("Monitoring edits failed to preserve synthetic input.");
                    cases.Add("Simple tuning exposes synthetic input and accepts mute and monitoring edits independently");
                }
                finally
                {
                    voiceSynthetic = previousSource;
                    voiceMonitorEnabled = previousMonitor;
                    voiceMonitorMuted = previousMute;
                }
                voiceTuningSimple = false;
                RebuildVoiceTuning(false);
                Application.DoEvents();
                sawPresence = false; sawExpert = false; sawConversion = false; sawMonitor = false; sawRouting = false;
                scan(voiceTuningContent);
                if (!sawPresence || !sawExpert) throw new InvalidOperationException("Advanced voice tuning did not restore the full surface.");
                if (sawConversion || sawMonitor || sawRouting)
                    throw new InvalidOperationException("Advanced voice tuning duplicates the Simple essentials.");
                // Advanced order: the former expert payload is always visible
                // with the retrieval index first, speech profiles sit just
                // below it outside the expander, and the acoustic authoring
                // sections plus the test source live under Expert settings.
                Func<Control, string> signature = null;
                signature = control => {
                    var label = control as Label;
                    if (label != null && !string.IsNullOrEmpty(label.Text)) return label.Text;
                    var button = control as FluxButton;
                    if (button != null && !string.IsNullOrEmpty(button.Text)) return button.Text;
                    foreach (Control child in control.Controls)
                    {
                        string inner = signature(child);
                        if (inner != null) return inner;
                    }
                    return null;
                };
                int calibAt = -1, diagAt = -1, indexAt = -1, profilesAt = -1, expertAt = -1, presenceAt = -1, testSourceAt = -1;
                for (int i = 0; i < voiceTuningContent.Controls.Count; i++)
                {
                    string mark = signature(voiceTuningContent.Controls[i]);
                    if (mark == "Retrieval index (optional)" && indexAt < 0) indexAt = i;
                    if (mark == "Calibration") calibAt = i;
                    if (mark == "Diagnostics") diagAt = i;
                    if (mark == "Speech profiles" && profilesAt < 0) profilesAt = i;
                    if (mark == "Expert settings" && expertAt < 0) expertAt = i;
                    if (mark == "Presence" && presenceAt < 0) presenceAt = i;
                    if (mark == "Test source" && testSourceAt < 0) testSourceAt = i;
                }
                if (indexAt <= 0 || calibAt <= indexAt || profilesAt <= calibAt || diagAt <= profilesAt || expertAt <= diagAt || presenceAt < expertAt || testSourceAt < presenceAt)
                    throw new InvalidOperationException("Advanced voice tuning order is wrong: expected retrieval index, always-visible core, speech profiles, expert expander, authoring, test source. " +
                        "index=" + indexAt + " profiles=" + profilesAt + " expert=" + expertAt + " presence=" + presenceAt + " test=" + testSourceAt);
                cases.Add("voice tuning: simple detail keeps conversion essentials, advanced replaces them with the acoustic surface");

                // Presence bar collapse: the default compact row keeps the
                // master and mute within reach while folding the mode switch
                // away; expanding restores the full two-row authoring strip.
                voicePresenceExpanded = false;
                RefreshVoiceStudio();
                Application.DoEvents();
                if (voicePresence.Visible)
                    throw new InvalidOperationException("Collapsed voice presence strip is still visible.");
                if (!voicePresenceToggle.Visible)
                    throw new InvalidOperationException("Collapsed voice presence lost its expand affordance on the meter line.");
                if (voiceModeConversion.Visible || voiceModeAcoustic.Visible || voiceModeLegacy.Visible || voiceModeResonance.Visible)
                    throw new InvalidOperationException("Collapsed voice presence bar still shows the mode switch.");
                voicePresenceExpanded = true;
                RefreshVoiceStudio();
                Application.DoEvents();
                if (!voicePresence.Visible || !voiceModeConversion.Visible || !voiceModeAcoustic.Visible ||
                    !voiceModeLegacy.Visible || !voiceModeResonance.Visible)
                    throw new InvalidOperationException("Expanded voice presence bar did not restore the mode switch.");
                if (Math.Abs(voiceModeLegacy.Top - voiceModeAcoustic.Top) > Ui.S(2) ||
                    Math.Abs(voiceModeAcoustic.Top - voiceModeConversion.Top) > Ui.S(2) ||
                    Math.Abs(voiceModeConversion.Top - voiceModeResonance.Top) > Ui.S(2) ||
                    Math.Abs(voiceMuteButton.Top - voiceModeResonance.Top) > Ui.S(4))
                    throw new InvalidOperationException("Expanded voice presence controls are not seated on a single row.");
                if (voiceMuteButton.Right + Ui.S(4) > voiceModeLegacy.Left || !voiceMasterLabel.Visible)
                    throw new InvalidOperationException("Expanded voice presence does not seat the master tag, toggle and mute left of the switch.");
                if (voiceModeResonance.Right + Ui.S(4) > voicePresence.Right)
                    throw new InvalidOperationException("Expanded voice mode switch overflows the presence bar.");
                string warningBackup = voiceRouteWarning.Text;
                Size presenceSizeBackup = voicePresence.Size;
                try
                {
                    voiceRouteWarning.Text = "";
                    LayoutVoiceStudio();
                    if (voiceRouteWarning.Visible || voicePresence.Width - voiceModeResonance.Right != Ui.S(14))
                        throw new InvalidOperationException("Voice mode group does not reclaim the unused warning seat.");
                    var modes = new[] { voiceModeLegacy, voiceModeAcoustic, voiceModeConversion, voiceModeResonance };
                    if (modes.Max(b => b.Width) - modes.Min(b => b.Width) > 1)
                        throw new InvalidOperationException("Voice mode buttons are not evenly distributed.");
                    voiceRouteWarning.Text = "Input and output match. Use a virtual cable for output and headphones to monitor.";
                    int compactWidth = Ui.S(480);
                    voicePresence.Size = new Size(compactWidth, VoicePresenceGeometry(compactWidth, 0, false));
                    LayoutVoicePresence();
                    if (!voiceRouteWarning.Visible || voiceRouteWarning.Top <= voiceModeResonance.Bottom ||
                        voiceModeLegacy.Top <= voiceMuteButton.Bottom || !voicePresence.ClientRectangle.Contains(voiceRouteWarning.Bounds) ||
                        modes.Any(b => !voicePresence.ClientRectangle.Contains(b.Bounds)))
                        throw new InvalidOperationException("Compact voice mode band clips the stacked controls or routing warning.");
                }
                finally { voiceRouteWarning.Text = warningBackup; voicePresence.Size = presenceSizeBackup; LayoutVoiceStudio(); }
                cases.Add("voice mode strip: equal-width modes reclaim empty warning space and compact layout preserves the complete routing warning");
                voicePresenceExpanded = false;
                RefreshVoiceStudio();
                cases.Add("voice presence: collapsed shows only the meter-line expand button; expanded seats master tag, toggle and mute left of the switch");

                // Speech-profile selection is an in-place visual state change.
                // It must neither rebuild the tuning sheet nor lose the active
                // gold treatment when another profile becomes current.
                Func<string, FluxButton> profileButton = caption =>
                {
                    FluxButton found = null;
                    Action<Control> find = null;
                    find = parent => {
                        foreach (Control child in parent.Controls)
                        {
                            var probeButton = child as FluxButton;
                            if (probeButton != null && probeButton.Text == caption &&
                                probeButton.AccessibleName != null && probeButton.AccessibleName.StartsWith("Apply acoustic profile ", StringComparison.Ordinal))
                                found = probeButton;
                            find(child);
                        }
                    };
                    find(voiceTuningContent);
                    return found;
                };
                var conversationButton = profileButton("Conversation");
                var broadcastButton = profileButton("Broadcast");
                if (conversationButton == null || broadcastButton == null)
                    throw new InvalidOperationException("Speech profile buttons were not available for selection-state validation.");
                Control firstRow = voiceTuningContent.Controls[0];
                int rowCount = voiceTuningContent.Controls.Count;
                string presetBackup = voiceAcousticPreset;
                voiceAcousticPreset = "flux-conversation";
                SyncVoiceProfileSelection();
                if (conversationButton.Kind != FluxButtonKind.Primary || broadcastButton.Kind == FluxButtonKind.Primary ||
                    !ReferenceEquals(firstRow, voiceTuningContent.Controls[0]) || voiceTuningContent.Controls.Count != rowCount)
                    throw new InvalidOperationException("Speech profile selection either missed the active state or rebuilt the tuning sheet.");
                voiceAcousticPreset = "flux-broadcast";
                SyncVoiceProfileSelection();
                if (broadcastButton.Kind != FluxButtonKind.Primary || conversationButton.Kind == FluxButtonKind.Primary)
                    throw new InvalidOperationException("Speech profile selection did not move exclusively to the newly selected profile.");
                voiceAcousticPreset = presetBackup;
                SyncVoiceProfileSelection();
                cases.Add("speech profiles: active selection stays highlighted and updates in place without rebuilding the tuning sheet");
                var speechCard = conversationButton.Parent as SpeechProfileCard;
                if (speechCard == null || !speechCard.BufferedPaint || !ReferenceEquals(speechCard, broadcastButton.Parent))
                    throw new InvalidOperationException("Speech profiles does not use one buffered, owner-painted outer container.");
                int cardInvalidations = 0;
                InvalidateEventHandler countCardInvalidations = delegate { cardInvalidations++; };
                speechCard.Invalidated += countCardInvalidations;
                try
                {
                    Rectangle cardBounds = speechCard.Bounds;
                    for (int refresh = 0; refresh < 30; refresh++)
                    {
                        SyncVoiceProfileSelection();
                        if (speechCard.Bounds != cardBounds || !ReferenceEquals(conversationButton.Parent, speechCard))
                            throw new InvalidOperationException("Idle speech-profile selection refresh moved or replaced the card.");
                    }
                    if (cardInvalidations != 0) throw new InvalidOperationException("Unchanged speech-profile refresh invalidated its outer card.");
                    using (var renderedCard = new Bitmap(speechCard.Width, speechCard.Height))
                    {
                        speechCard.DrawToBitmap(renderedCard, speechCard.ClientRectangle);
                        if (renderedCard.GetPixel(0, 0).ToArgb() != Prism.Panel.ToArgb() ||
                            renderedCard.GetPixel(Ui.S(4), speechCard.Height / 2).ToArgb() != speechCard.BackColor.ToArgb())
                            throw new InvalidOperationException("Speech-profile rounded card did not paint its corner and inner surface as a single composition.");
                    }
                }
                finally { speechCard.Invalidated -= countCardInvalidations; }
                cases.Add("speech profiles: rounded outer card uses buffered painting and stays stable across 30 unchanged selection refreshes");

                // Save-preset validation and enumeration use the real atomic
                // writer, with a randomized name so repeated validation runs cannot collide.
                string probePreset = "Probe " + Guid.NewGuid().ToString("N").Substring(0, 8);
                string probePath = Path.Combine(AcousticPresetFolder(), probePreset + ".json");
                var chainBackup = voiceAcousticChain;
                bool authoredBackup = voiceAcousticAuthored;
                presetBackup = voiceAcousticPreset;
                voiceAcousticChain = new Dictionary<string, object> { { "master_amount", 0.8 }, { "bypass", false }, { "program_bypass", false } };
                voiceAcousticAuthored = true;
                try
                {
                    if (!VoiceSaveUserPresetNamed(probePreset) || !File.Exists(probePath))
                        throw new InvalidOperationException("Saving a valid acoustic preset did not write its JSON file.");
                    var savedButton = profileButton(probePreset);
                    if (savedButton == null || savedButton.Kind != FluxButtonKind.Primary || voiceAcousticPreset != probePreset)
                        throw new InvalidOperationException("A newly saved acoustic preset did not appear selected in the speech-profile list.");
                    Func<string, bool> rejected = candidate => {
                        try { NormalizeVoicePresetNameForSave(candidate); return false; }
                        catch (FormatException) { return true; }
                    };
                    if (!rejected("") || !rejected("!!!") || !rejected("Conversation") || !rejected(probePreset))
                        throw new InvalidOperationException("Preset-name validation missed empty, invalid, reserved or duplicate names.");
                    cases.Add("speech profiles: named user preset saves atomically, appears selected, and rejects empty/reserved/duplicate names");
                    var menu = savedButton.ContextMenuStrip;
                    if (menu == null || profileButton("Conversation").ContextMenuStrip != null)
                        throw new InvalidOperationException("Preset removal must be available only on saved profiles.");
                    var activeChain = voiceAcousticChain;
                    menu.Items.Cast<ToolStripItem>().Single(item => item.Text == "Remove preset").PerformClick();
                    if (File.Exists(probePath) || !File.Exists(Path.Combine(AcousticPresetFolder(), "removed", probePreset + ".json")) ||
                        profileButton(probePreset) != null || voiceAcousticPreset != "" || !ReferenceEquals(activeChain, voiceAcousticChain))
                        throw new InvalidOperationException("Removing the selected preset failed to retire its chip or preserve the active chain.");
                    cases.Add("Custom preset context menu archives the saved file and preserves active voice settings");
                }
                finally
                {
                    try { if (File.Exists(probePath)) File.Delete(probePath); } catch (Exception) { }
                    File.Delete(Path.Combine(AcousticPresetFolder(), "removed", probePreset + ".json"));
                    voiceAcousticChain = chainBackup;
                    voiceAcousticAuthored = authoredBackup;
                    voiceAcousticPreset = presetBackup;
                }

                // The stop affordance pulses only while the local armed state is
                // active; disarming must terminate the continuous clock immediately.
                if (voiceStopClicksButton == null || voiceSyncClicksButton == null)
                    throw new InvalidOperationException("Sync-click controls were not captured for pulse validation.");
                SetVoiceSyncClicksActive(true);
                if (!voiceStopClicksButton.AttentionPulse || voiceSyncClicksButton.Kind != FluxButtonKind.Accent ||
                    FluxButton.AttentionPulsePeriodMilliseconds != 2500)
                    throw new InvalidOperationException("Sync-click armed state did not start the subtle 2.5 second stop pulse.");
                SetVoiceSyncClicksActive(false);
                if (voiceStopClicksButton.AttentionPulse || voiceSyncClicksButton.Kind == FluxButtonKind.Accent)
                    throw new InvalidOperationException("Sync-click pulse did not stop immediately when disarmed.");
                cases.Add("sync clicks: stop affordance pulses on a subtle 2.5 second loop only while clicks are armed");

                // Acoustic is the presence-treatment mode that can be switched
                // back off by pressing its active button; other modes remain explicit choices.
                string modeBackup = voiceResonantMode;
                voiceResonantMode = "resonance";
                VoiceRememberAcoustic(new Dictionary<string, object> { { "mode", "acoustic" } }, null);
                if (voiceResonantMode != "resonance")
                    throw new InvalidOperationException("A chain-only acoustic response unexpectedly overrode the selected voice mode.");
                VoiceRememberAcoustic(new Dictionary<string, object> { { "mode", "acoustic" } }, null, true);
                if (voiceResonantMode != "acoustic")
                    throw new InvalidOperationException("A session acoustic response did not confirm its authoritative mode.");
                voiceResonantMode = "acoustic";
                VoiceChooseMode("acoustic");
                if (voiceResonantMode != "legacy")
                    throw new InvalidOperationException("Choosing the active Acoustic mode did not turn it back off.");
                voiceResonantMode = modeBackup;
                RefreshVoicePresenceState();
                cases.Add("voice modes: active Acoustic can be switched back off and visual state follows the authoritative mode");

                voiceTuningScroll.ScrollTo(0);
            }
            finally
            {
                voiceTuningSimple = simpleBackup;
                voiceAdvancedOpen = advancedBackup;
                voicePresenceExpanded = presenceBackup;
                voiceModelPath = tuningModel;
                voiceIndexPath = indexBackup;
                voiceDevicesQueried = devicesQueriedBackup;
                Environment.SetEnvironmentVariable("FLUXFORM_VOXTRIX_ROOT", voiceRootBackup);
                ClientSize = sizeBackup;
                Navigate("Voice");
                LayoutShell();
            }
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

                int positionEvents = 0;
                double observedPosition = -1;
                surface.SplitPositionChanged += position => { positionEvents++; observedPosition = position; };
                InvokeVideoMouse(surface, "OnMouseDown", new MouseEventArgs(MouseButtons.Left, 1, 80, 45, 0));
                if (!surface.SplitDragInProgress)
                    throw new InvalidOperationException("Split divider did not capture a drag.");
                InvokeVideoMouse(surface, "OnMouseMove", new MouseEventArgs(MouseButtons.Left, 1, 120, 45, 0));
                if (Math.Abs(surface.SplitPosition - .75) > .001)
                    throw new InvalidOperationException("Split divider drag produced " + surface.SplitPosition.ToString(CultureInfo.InvariantCulture) + ", expected 0.75.");
                if (positionEvents == 0 || Math.Abs(observedPosition - .75) > .001)
                    throw new InvalidOperationException("Split position did not propagate while the divider was still captured.");
                InvokeVideoMouse(surface, "OnMouseUp", new MouseEventArgs(MouseButtons.Left, 1, 120, 45, 0));
                if (surface.SplitDragInProgress)
                    throw new InvalidOperationException("Split divider drag did not end on mouse-up.");
                InvokeVideoMouse(surface, "OnMouseMove", new MouseEventArgs(MouseButtons.None, 0, 120, 45, 0));
                surface.StepSplitFade(1);
                if (surface.SplitOverlayAlpha < .99)
                    throw new InvalidOperationException("Divider did not reveal at the pointer.");
                surface.SplitPosition = .05;
                // The far radius scales with the UI. A fixed x=150 stays inside
                // that radius once the simulated scale pushes it past the probe.
                int dividerX = (int)Math.Round(surface.Width * 0.05);
                int outsideBand = dividerX + Ui.S(110) + 8;
                InvokeVideoMouse(surface, "OnMouseMove", new MouseEventArgs(MouseButtons.None, 0, outsideBand, 45, 0));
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

                double studioPositionBefore = splitComparePosition;
                preview.SplitPosition = .62;
                if (Math.Abs(splitComparePosition - .62) > .001)
                    throw new InvalidOperationException("Studio split position did not update before drag release.");
                preview.SplitPosition = studioPositionBefore;
                cases.Add("split comparison: same-capture pairing, raw/transformed compositing, live drag propagation, drag bounds, mirror behavior and stale-reference rejection verified");
            }
        }

        private void ValidateSymmetrixSectionTransitions(List<string> cases)
        {
            MotionMode motionBackup = Motion.Mode;
            bool quickBackup = symmetrixQuickExpanded;
            bool customizeBackup = symmetrixQuickCustomizeOpen;
            bool compareBackup = symmetrixCompareExpanded;
            try
            {
                if (symmetrixQuickSection == null || symmetrixQuickSection.IsDisposed ||
                    symmetrixCompareSection == null || symmetrixCompareSection.IsDisposed ||
                    symmetrixQuickToggle == null || symmetrixCompareToggle == null)
                    throw new InvalidOperationException("Studio SYMMETRIX sections are missing their transition controls.");

                Motion.ApplyMode(MotionMode.Living);
                symmetrixQuickExpanded = true;
                using (var viewport = new FluxScrollView { Size = new Size(180, 120) })
                using (var frame = new Bitmap(120, 60))
                {
                    var fade = new LookScrollFade(viewport) { Bounds = new Rectangle(0, 60, 120, 60) };
                    viewport.Controls.Add(fade);
                    fade.BringToFront();
                    viewport.Content.Controls.Add(new Panel { Size = new Size(140, 90), Margin = Padding.Empty, BackColor = Color.Red });
                    viewport.Content.Controls.Add(new Panel { Size = new Size(140, 180), Margin = Padding.Empty, BackColor = Color.Lime });
                    viewport.CreateControl();
                    viewport.FitContent();
                    for (int pass = 0; pass < 4; pass++)
                    {
                        viewport.ScrollTo(pass % 2 == 0 ? 0 : 50);
                        fade.DrawToBitmap(frame, fade.ClientRectangle);
                        Color top = frame.GetPixel(40, 5), bottom = frame.GetPixel(40, 55);
                        if ((pass % 2 == 0 ? top.R : top.G) < 210 || bottom.G > 50)
                            throw new InvalidOperationException("Unexpected scroll fade pixels " + top + " / " + bottom);
                    }
                    cases.Add("Inspector fade follows alternating rows and darkens the lower edge on repeated repaints");
                }
                symmetrixQuickCustomizeOpen = false;
                symmetrixCompareExpanded = false;
                symmetrixQuickHeightAnimating = false;
                symmetrixCompareHeightAnimating = false;
                symmetrixQuickBodyHeight = -1;
                symmetrixCompareBodyHeight = -1;
                if (symmetrixQuickCustomizeButton != null) symmetrixQuickCustomizeButton.Text = "Pins";
                RebuildSymmetrixQuickPins(false);
                ApplySymmetrixSectionVisibility();
                LayoutLookPanelContent();

                int headerHeight = Ui.S(26);
                int quickBaseHeight = symmetrixQuickSection.Height;
                int quickBodyTarget = SymmetrixQuickTargetBodyHeight();
                if (quickBodyTarget <= 0 || quickBaseHeight != headerHeight + quickBodyTarget)
                    throw new InvalidOperationException("Quick adjustments did not establish its expanded body height before the transition probe.");
                if (symmetrixQuickBodyHost.Top != headerHeight)
                    throw new InvalidOperationException("Quick adjustments body is not docked below its header.");

                int headerInvalidations = 0;
                InvalidateEventHandler countRepaints = delegate { headerInvalidations++; };
                symmetrixQuickHeader.CreateControl();
                symmetrixQuickHeader.Invalidated += countRepaints;
                try
                {
                    symmetrixQuickHeader.Invalidate();
                    if (headerInvalidations == 0) throw new InvalidOperationException("Header repaint probe is inactive.");
                    headerInvalidations = 0;
                    int lowerEdge = symmetrixQuickSection.Bottom, nextRow = refineRow.Top;
                    for (int refresh = 0; refresh < 30; refresh++)
                    {
                        RefreshSymmetrixQuickControls();
                        if (symmetrixQuickSection.Bottom != lowerEdge || refineRow.Top != nextRow ||
                            refineRow.Top != symmetrixQuickSection.Bottom + symmetrixQuickSection.Margin.Bottom + refineRow.Margin.Top)
                            throw new InvalidOperationException("Quick adjustments lower spacing changed during idle refresh.");
                    }
                    cases.Add("Quick adjustments lower edge and refinement spacing stay stable during idle refresh");
                    if (headerInvalidations != 0) throw new InvalidOperationException("Idle Quick adjustments refresh invalidated the header.");
                    cases.Add("Quick adjustments header stays stable across 30 unchanged refreshes");
                }
                finally { symmetrixQuickHeader.Invalidated -= countRepaints; }

                symmetrixQuickCustomizeButton.PerformClick();
                if (!symmetrixQuickHeightAnimating || symmetrixQuickHeightChannel == null)
                    throw new InvalidOperationException("Opening quick-adjustment customization did not start a height transition.");
                int doneCaptionWidth = TextRenderer.MeasureText("Done", symmetrixQuickCustomizeButton.Font,
                    new Size(int.MaxValue, symmetrixQuickCustomizeButton.Height), TextFormatFlags.NoPrefix | TextFormatFlags.SingleLine).Width;
                if (symmetrixQuickCustomizeButton.Text != "Done" || symmetrixQuickCustomizeButton.MarqueeEnabled ||
                    doneCaptionWidth > symmetrixQuickCustomizeButton.Width - 9 ||
                    !symmetrixQuickHeader.ClientRectangle.Contains(symmetrixQuickCustomizeButton.Bounds))
                    throw new InvalidOperationException("Quick-adjustment Done caption is not fully contained with marquee disabled.");
                cases.Add("Quick adjustments Done button fits its static caption without marquee");
                symmetrixQuickHeightChannel.Advance(60);
                int customizeMidHeight = symmetrixQuickSection.Height;
                if (customizeMidHeight <= quickBaseHeight)
                    throw new InvalidOperationException("Quick-adjustment customization did not reveal any intermediate height.");
                symmetrixQuickHeightChannel.Advance(500);
                int customizeHeight = symmetrixQuickSection.Height;
                if (symmetrixQuickHeightAnimating || customizeHeight <= quickBaseHeight)
                    throw new InvalidOperationException("Quick-adjustment customization did not finish at a taller height.");
                if (symmetrixQuickPinsHost.Bottom > symmetrixQuickPickerHost.Top)
                    throw new InvalidOperationException("Quick-adjustment customization is not ordered below its pinned controls.");
                symmetrixQuickCustomizeButton.PerformClick();
                symmetrixQuickHeightChannel.Advance(60);
                if (symmetrixQuickSection.Height >= customizeHeight || symmetrixQuickSection.Height <= quickBaseHeight)
                    throw new InvalidOperationException("Closing quick-adjustment customization did not shrink through an intermediate height.");
                if (!symmetrixQuickPickerHost.Visible || symmetrixQuickPickerHost.Controls.Count == 0 || symmetrixQuickPickerHost.Height == 0)
                    throw new InvalidOperationException("Closing quick-adjustment customization hid its content before the shrink completed.");
                symmetrixQuickHeightChannel.Advance(500);
                if (symmetrixQuickSection.Height != quickBaseHeight)
                    throw new InvalidOperationException("Closing quick-adjustment customization did not restore the pin-only height.");
                if (symmetrixQuickPickerHost.Visible || symmetrixQuickPickerHost.Controls.Count != 0 || symmetrixQuickPickerHost.Height != 0)
                    throw new InvalidOperationException("Quick-adjustment customization remained alive after its close transition completed.");

                int compareTopBeforeQuickCollapse = symmetrixCompareSection.Top;
                symmetrixQuickToggle.PerformClick();
                if (!symmetrixQuickHeightAnimating || symmetrixQuickHeightChannel == null)
                    throw new InvalidOperationException("Collapsing quick adjustments did not start a height transition.");
                symmetrixQuickHeightChannel.Advance(60);
                int quickCollapseMidHeight = symmetrixQuickSection.Height;
                if (quickCollapseMidHeight >= quickBaseHeight || quickCollapseMidHeight <= headerHeight)
                    throw new InvalidOperationException("Quick adjustments did not collapse through a strictly intermediate height.");
                if (symmetrixCompareSection.Top >= compareTopBeforeQuickCollapse)
                    throw new InvalidOperationException("The rows below quick adjustments did not travel upward during its collapse.");
                symmetrixQuickHeightChannel.Advance(500);
                if (symmetrixQuickHeightAnimating || symmetrixQuickSection.Height != headerHeight ||
                    symmetrixQuickBodyHost.Visible)
                    throw new InvalidOperationException("Quick adjustments did not finish collapsing to its header with the body hidden.");

                symmetrixQuickToggle.PerformClick();
                symmetrixQuickHeightChannel.Advance(60);
                int quickExpandMidHeight = symmetrixQuickSection.Height;
                if (!symmetrixQuickBodyHost.Visible || quickExpandMidHeight <= headerHeight || quickExpandMidHeight >= quickBaseHeight)
                    throw new InvalidOperationException("Quick adjustments did not expand through a visible intermediate body.");
                symmetrixQuickHeightChannel.Advance(500);
                if (symmetrixQuickSection.Height != quickBaseHeight)
                    throw new InvalidOperationException("Quick adjustments did not return to its exact expanded height.");

                symmetrixQuickToggle.PerformClick();
                symmetrixQuickHeightChannel.Advance(60);
                int reverseStartHeight = symmetrixQuickSection.Height;
                symmetrixQuickToggle.PerformClick();
                if (symmetrixQuickSection.Height != reverseStartHeight)
                    throw new InvalidOperationException("Reversing the quick-adjustments transition snapped the section height.");
                symmetrixQuickHeightChannel.Advance(500);
                if (symmetrixQuickSection.Height != quickBaseHeight)
                    throw new InvalidOperationException("A reversed quick-adjustments transition did not settle expanded.");

                Motion.ApplyMode(MotionMode.Static);
                symmetrixQuickToggle.PerformClick();
                if (symmetrixQuickHeightAnimating || symmetrixQuickSection.Height != headerHeight || symmetrixQuickBodyHost.Visible)
                    throw new InvalidOperationException("Static motion mode did not snap quick adjustments closed.");
                Motion.ApplyMode(MotionMode.Living);
                symmetrixQuickCustomizeButton.PerformClick();
                if (!symmetrixQuickHeightAnimating)
                    throw new InvalidOperationException("Opening customization from the collapsed section did not start expansion.");
                symmetrixQuickHeightChannel.Advance(500);
                int collapsedCustomizeHeight = symmetrixQuickSection.Height;
                if (!symmetrixQuickExpanded || !symmetrixQuickCustomizeOpen || collapsedCustomizeHeight <= quickBaseHeight)
                    throw new InvalidOperationException("Opening customization while collapsed did not expand both the pins and picker bodies.");
                symmetrixQuickCustomizeButton.PerformClick();
                symmetrixQuickHeightChannel.Advance(500);
                if (symmetrixQuickSection.Height != quickBaseHeight)
                    throw new InvalidOperationException("Closing customization after a collapsed start did not restore the base expanded height.");

                symmetrixQuickCustomizeButton.PerformClick();
                symmetrixQuickHeightChannel.Advance(500);
                Motion.ApplyMode(MotionMode.Static);
                symmetrixQuickCustomizeButton.PerformClick();
                if (symmetrixQuickSection.Height != quickBaseHeight || symmetrixQuickPickerHost.Controls.Count != 0 ||
                    symmetrixQuickPickerHost.Height != 0)
                    throw new InvalidOperationException("Static motion mode did not close quick-adjustment customization and retire its picker immediately.");
                Motion.ApplyMode(MotionMode.Living);

                int compareCollapsedHeight = symmetrixCompareSection.Height;
                if (compareCollapsedHeight != headerHeight)
                    throw new InvalidOperationException("Before / After did not start at its collapsed header height.");
                symmetrixCompareToggle.PerformClick();
                if (!symmetrixCompareHeightAnimating || symmetrixCompareHeightChannel == null || symmetrixComparePanel == null)
                    throw new InvalidOperationException("Expanding Before / After did not build its panel and start a height transition.");
                symmetrixCompareHeightChannel.Advance(60);
                int compareExpandedTarget = headerHeight + Ui.S(224) + Ui.S(4);
                int compareMidHeight = symmetrixCompareSection.Height;
                if (!symmetrixCompareBodyHost.Visible || compareMidHeight <= compareCollapsedHeight || compareMidHeight >= compareExpandedTarget)
                    throw new InvalidOperationException("Before / After did not expand through a visible intermediate height.");
                symmetrixCompareHeightChannel.Advance(500);
                if (symmetrixCompareHeightAnimating || symmetrixCompareSection.Height != compareExpandedTarget)
                    throw new InvalidOperationException("Before / After did not settle at its exact expanded height.");
                symmetrixCompareToggle.PerformClick();
                symmetrixCompareHeightChannel.Advance(60);
                if (symmetrixCompareSection.Height >= compareExpandedTarget || symmetrixCompareSection.Height <= compareCollapsedHeight)
                    throw new InvalidOperationException("Before / After did not collapse through an intermediate height.");
                symmetrixCompareHeightChannel.Advance(500);
                if (symmetrixCompareHeightAnimating || symmetrixCompareSection.Height != compareCollapsedHeight ||
                    symmetrixCompareBodyHost.Visible)
                    throw new InvalidOperationException("Before / After did not finish collapsing to its header with the body hidden.");

                cases.Add("SYMMETRIX inspector disclosure: Quick adjustments and Before / After expand, collapse, retarget and customize through eased intermediate heights; Static mode snaps and rows below travel smoothly");
            }
            finally
            {
                Motion.ApplyMode(motionBackup);
                symmetrixQuickExpanded = quickBackup;
                symmetrixQuickCustomizeOpen = customizeBackup;
                symmetrixCompareExpanded = compareBackup;
                symmetrixQuickHeightAnimating = false;
                symmetrixCompareHeightAnimating = false;
                symmetrixQuickBodyHeight = -1;
                symmetrixCompareBodyHeight = -1;
                if (symmetrixQuickCustomizeButton != null)
                    symmetrixQuickCustomizeButton.Text = symmetrixQuickCustomizeOpen ? "Done" : "Pins";
                ApplySymmetrixSectionVisibility();
                RebuildSymmetrixQuickPins(false);
                LayoutLookPanelContent();
            }
        }

        private void ValidateFirstRunSetupLaunch(List<string> cases)
        {
            string python = Path.Combine(root, "runtime", "python.exe");
            if (!File.Exists(python))
                throw new InvalidOperationException("Portable Python is missing; first-run setup launch cannot be validated.");
            string probeRoot = Path.Combine(Path.GetTempPath(), "fluxform argv probe " + Guid.NewGuid().ToString("N"));
            try
            {
                Directory.CreateDirectory(probeRoot);
                string stateDir = Path.Combine(probeRoot, "state");
                Directory.CreateDirectory(stateDir);
                string probeScript = Path.Combine(probeRoot, "probe.py");
                string statusPath = Path.Combine(stateDir, "first-run-setup.json");
                string argvPath = statusPath + ".argv.json";
                File.WriteAllText(probeScript,
                    "import json,sys\n" +
                    "status=sys.argv[sys.argv.index('--status-json')+1]\n" +
                    "with open(status+'.argv.json','w') as target:\n" +
                    "    json.dump(sys.argv[1:],target)\n");
                string setupRoot = probeRoot + Path.DirectorySeparatorChar;
                var start = new ProcessStartInfo {
                    FileName = python,
                    Arguments = FirstRunSetupArguments(probeScript, setupRoot, statusPath),
                    WorkingDirectory = probeRoot,
                    UseShellExecute = false,
                    CreateNoWindow = true,
                    RedirectStandardOutput = true,
                    RedirectStandardError = true
                };
                string output = "", error = "";
                int exitCode = -1;
                using (var process = Process.Start(start))
                {
                    if (!process.WaitForExit(10000))
                    {
                        try { process.Kill(); } catch (Exception) { }
                        throw new InvalidOperationException("First-run setup argument probe did not finish.");
                    }
                    output = process.StandardOutput.ReadToEnd();
                    error = process.StandardError.ReadToEnd();
                    exitCode = process.ExitCode;
                }
                if (exitCode != 0)
                    throw new InvalidOperationException("First-run setup argument probe exited " + exitCode + ": " + error + output);
                if (!File.Exists(argvPath))
                    throw new InvalidOperationException("First-run setup argument probe did not receive a usable --status-json argument.");
                var arguments = new JavaScriptSerializer().Deserialize<List<string>>(File.ReadAllText(argvPath));
                var expected = new List<string> { "--root", setupRoot, "--status-json", statusPath };
                if (arguments == null || arguments.Count != expected.Count)
                    throw new InvalidOperationException("First-run setup argument probe received an unexpected argument count.");
                for (int index = 0; index < expected.Count; index++)
                    if (!string.Equals(arguments[index], expected[index], StringComparison.Ordinal))
                        throw new InvalidOperationException("First-run setup argument " + index + " was corrupted: got '" +
                            arguments[index] + "', expected '" + expected[index] + "'.");
                cases.Add("first-run setup launch: Windows quoting preserves spaces, the trailing-backslash install root and the status path");
            }
            finally
            {
                try { if (Directory.Exists(probeRoot)) Directory.Delete(probeRoot, true); }
                catch (IOException) { }
                catch (UnauthorizedAccessException) { }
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
                if (!ApplySubsystemPreset("neotrix_face", "extreme_sculpted") ||
                    Profiles.GetInt(geometry, "jaw_width") != -85 || Profiles.GetInt(geometry, "cheek_contour") != 65 ||
                    !string.Equals(DetectSubsystemPreset("neotrix_face"), "extreme_sculpted", StringComparison.Ordinal))
                    throw new InvalidOperationException("Extended face-shape preset apply/detect failed.");
                if (!ApplySubsystemPreset("neotrix_nose", "extreme_narrow") ||
                    Profiles.GetInt(geometry, "nose_width") != -120 || Profiles.GetInt(geometry, "midface_compression") != 36 ||
                    !string.Equals(DetectSubsystemPreset("neotrix_nose"), "extreme_narrow", StringComparison.Ordinal))
                    throw new InvalidOperationException("Extended nose preset apply/detect failed.");
                object noseBefore = Profiles.Get(geometry, "nose_width");
                ParamChanged("nose_width", 150);
                if (Profiles.GetInt(geometry, "nose_width") != 150)
                    throw new InvalidOperationException("Manual extended-entry coercion did not retain 150 for nose_width, got " + Profiles.Get(geometry, "nose_width") + ".");
                UndoAppearance();
                if (!Equals(Profiles.Get(geometry, "nose_width"), noseBefore))
                    throw new InvalidOperationException("Undo after extended manual entry did not restore the prior nose width.");
                cases.Add("extended sculpting: extreme face/nose presets and 200%-ceiling manual entry apply, detect and undo");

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

        private static Dictionary<string, object> TransformPaceRow(double transformed)
        {
            return new Dictionary<string, object> {
                { "transformed_fps", transformed }, { "processed", transformed },
                { "capture", transformed }
            };
        }

        private static List<Dictionary<string, object>> TransformPaceRows(params double[] values)
        {
            var rows = new List<Dictionary<string, object>>();
            foreach (double value in values) rows.Add(TransformPaceRow(value));
            return rows;
        }

        private static void StampTransformPaceRows(List<Dictionary<string, object>> rows, params double[] unixMs)
        {
            if (rows.Count != unixMs.Length) throw new InvalidOperationException("Transform pace timestamp fixture length mismatch.");
            for (int i = 0; i < rows.Count; i++) rows[i]["telemetry_unix_ms"] = unixMs[i];
        }

        private static void AssertTransformPace(TransformPaceAssessment assessment, TransformPaceState expected, string label)
        {
            if (assessment.State != expected)
                throw new InvalidOperationException(label + " classified as " + assessment.State + ", expected " + expected + ".");
        }

        private static int CountGreenishTextPixels(Bitmap bitmap, int left, int right)
        {
            int count = 0;
            int bottom = Math.Min(bitmap.Height, bitmap.Height / 2 + 3);
            left = Math.Max(0, left);
            right = Math.Min(bitmap.Width, right);
            for (int y = 0; y < bottom; y++)
                for (int x = left; x < right; x++)
                {
                    Color pixel = bitmap.GetPixel(x, y);
                    if (pixel.G > 150 && pixel.G > pixel.R + 50 && pixel.G > pixel.B + 10) count++;
                }
            return count;
        }

        private static int CountReddishTextPixels(Bitmap bitmap)
        {
            int count = 0;
            int bottom = Math.Min(bitmap.Height, bitmap.Height / 2 + 3);
            for (int y = 0; y < bottom; y++)
                for (int x = 0; x < bitmap.Width; x++)
                {
                    Color pixel = bitmap.GetPixel(x, y);
                    if (pixel.R > 150 && pixel.R > pixel.G + 50 && pixel.R > pixel.B + 30) count++;
                }
            return count;
        }

        private static int CountPixelDifferences(Bitmap first, Bitmap second, int left, int top, int right, int bottom)
        {
            if (first.Width != second.Width || first.Height != second.Height)
                throw new InvalidOperationException("Bitmap comparison dimensions differ.");
            int count = 0;
            left = Math.Max(0, left);
            top = Math.Max(0, top);
            right = Math.Min(first.Width, right);
            bottom = Math.Min(first.Height, bottom);
            for (int y = top; y < bottom; y++)
                for (int x = left; x < right; x++)
                {
                    Color a = first.GetPixel(x, y), b = second.GetPixel(x, y);
                    if (Math.Abs(a.R - b.R) + Math.Abs(a.G - b.G) + Math.Abs(a.B - b.B) > 3) count++;
                }
            return count;
        }

        // Studio footer Transform-rate color validation.  The analyzer fixtures
        // are measured-window semantics only; the paint probe proves the semantic
        // color reaches the real custom footer rendering path without needing a
        // camera, worker or GPU.
        private void ValidateTransformPaceAuthoring(List<string> cases)
        {
            var historyBackup = new List<Dictionary<string, object>>(metricHistory);
            string metaTextBackup = studioMeta == null ? null : studioMeta.Text;
            TransformPaceAssessment paceBackup = transformPace;
            try
            {
                AssertTransformPace(TransformPaceAnalyzer.Analyze(new List<Dictionary<string, object>>(), 30),
                    TransformPaceState.Unavailable, "missing telemetry window");
                var steadyRows = TransformPaceRows(29.7, 30.1, 29.9, 30.0);
                var steady = TransformPaceAnalyzer.Analyze(steadyRows, 30);
                AssertTransformPace(steady, TransformPaceState.Steady, "stable 30 fps window");
                if (TransformPaceColor(steady) != Ui.Success)
                    throw new InvalidOperationException("Steady Transform pace does not use the healthy operational teal color.");

                var uneven = TransformPaceAnalyzer.Analyze(TransformPaceRows(29.8, 21.5, 29.6, 22.0), 30);
                AssertTransformPace(uneven, TransformPaceState.Uneven, "intermittent dip window");
                if (TransformPaceColor(uneven) != Ui.Warning)
                    throw new InvalidOperationException("Uneven Transform pace does not use the warning color.");

                var under = TransformPaceAnalyzer.Analyze(TransformPaceRows(12.0, 12.4, 11.8, 12.1), 60);
                AssertTransformPace(under, TransformPaceState.Underperforming, "sustained low 60 fps window");
                if (TransformPaceColor(under) != Ui.Error)
                    throw new InvalidOperationException("Underperforming Transform pace does not use the error color.");

                var warming = TransformPaceAnalyzer.Analyze(TransformPaceRows(0.0, 0.0, 29.8), 30);
                AssertTransformPace(warming, TransformPaceState.Warming, "startup zero-prefix window");
                if (warming.Samples != 1 || TransformPaceColor(warming) != Ui.Muted)
                    throw new InvalidOperationException("Startup zero rows were not ignored before the first positive transform sample.");

                var legacyRows = TransformPaceRows(29.7, 30.1, 29.9, 30.0);
                foreach (var row in legacyRows) row.Remove("transformed_fps");
                AssertTransformPace(TransformPaceAnalyzer.Analyze(legacyRows, 30), TransformPaceState.Steady,
                    "legacy processed-alias window");

                var negotiatedRows = TransformPaceRows(29.7, 30.1, 29.9, 30.0);
                foreach (var row in negotiatedRows) row["capture_negotiated"] = 30.0;
                var negotiated = TransformPaceAnalyzer.Analyze(negotiatedRows, 60);
                AssertTransformPace(negotiated, TransformPaceState.Steady, "negotiated 30 fps cap inside a 60 fps request");
                if (Math.Abs(negotiated.TargetFps - 30.0) > .01)
                    throw new InvalidOperationException("Transform pace did not cap its target at the negotiated rate: " + negotiated.TargetFps + ".");

                var pacingRows = TransformPaceRows(29.7, 30.1, 29.9, 30.0);
                pacingRows[pacingRows.Count - 1]["send_interval_mean"] = 33.0;
                pacingRows[pacingRows.Count - 1]["send_interval_p95"] = 55.0;
                pacingRows[pacingRows.Count - 1]["send_interval_p99"] = 61.0;
                var pacing = TransformPaceAnalyzer.Analyze(pacingRows, 30);
                AssertTransformPace(pacing, TransformPaceState.Uneven, "frame-pacing tail window");
                if (!pacing.PacingUneven)
                    throw new InvalidOperationException("Frame-pacing evidence was not retained in the assessment.");

                var continuousRows = TransformPaceRows(29.7, 30.1, 29.9, 30.0);
                StampTransformPaceRows(continuousRows, 1000.0, 2000.0, 4200.0, 5400.0);
                AssertTransformPace(TransformPaceAnalyzer.Analyze(continuousRows, 30), TransformPaceState.Steady,
                    "ordinary telemetry interval jitter");

                var gapRows = TransformPaceRows(29.7, 30.1, 29.9, 30.0);
                StampTransformPaceRows(gapRows, 1000.0, 2000.0, 3000.0, 14000.0);
                var gap = TransformPaceAnalyzer.Analyze(gapRows, 30);
                AssertTransformPace(gap, TransformPaceState.Warming, "telemetry discontinuity boundary");
                if (gap.Samples != 1)
                    throw new InvalidOperationException("Telemetry discontinuity retained stale pre-gap pace samples.");

                var postGapZeroRows = TransformPaceRows(29.7, 30.1, 0.0, 0.0, 0.0);
                StampTransformPaceRows(postGapZeroRows, 1000.0, 2000.0, 14000.0, 15000.0, 16000.0);
                AssertTransformPace(TransformPaceAnalyzer.Analyze(postGapZeroRows, 30), TransformPaceState.Underperforming,
                    "post-gap measured zero window");

                foreach (string key in new[] { "identity_transition_active", "manual_camera_active", "live_camera_active", "held_active" })
                {
                    var suppressedRows = TransformPaceRows(29.7, 30.1, 29.9, 30.0);
                    suppressedRows[suppressedRows.Count - 1][key] = true;
                    AssertTransformPace(TransformPaceAnalyzer.Analyze(suppressedRows, 30), TransformPaceState.Unavailable,
                        key + " current row");
                    suppressedRows.Add(TransformPaceRow(29.9));
                    AssertTransformPace(TransformPaceAnalyzer.Analyze(suppressedRows, 30), TransformPaceState.Warming,
                        key + " fresh-window boundary");
                }

                if (studioMeta == null || studioBar == null || captureMetric == null || transformMetric == null)
                    throw new InvalidOperationException("Studio measured footer readouts are unavailable.");

                RefreshStudioBar();
                if (captureMetric.AccessibleName == null || captureMetric.AccessibleName.IndexOf("requested", StringComparison.Ordinal) < 0)
                    throw new InvalidOperationException("The pre-start capture readout does not label its requested mode honestly.");
                if (transformMetric.TabStop || transformMetric.AccessibleRole != AccessibleRole.StaticText)
                    throw new InvalidOperationException("The Transform readout is interactive or lacks static-text accessibility semantics.");

                Func<string, Color, int, Bitmap> renderReadout = (text, color, emphasis) => {
                    using (var probe = new StudioMetricReadout {
                        Width = StudioMetricReadout.PreferredWidth(true), Height = Ui.S(44), BackColor = Prism.Panel })
                    {
                        probe.SetValue(text, color, emphasis);
                        var rendered = new Bitmap(probe.Width, probe.Height);
                        probe.DrawToBitmap(rendered, new Rectangle(0, 0, probe.Width, probe.Height));
                        return rendered;
                    }
                };

                using (var steadyBitmap = renderReadout("Transform 30.0 fps", TransformPaceColor(steady), 0))
                {
                    if (CountGreenishTextPixels(steadyBitmap, 0, steadyBitmap.Width) < 8)
                        throw new InvalidOperationException("Studio metric readout did not render healthy Transform pace in operational teal.");
                }
                using (var warningPlain = renderReadout("Transform 24.0 fps", Ui.Warning, 0))
                using (var warningDashed = renderReadout("Transform 24.0 fps", Ui.Warning, 1))
                using (var warningSevere = renderReadout("Transform 24.0 fps", Ui.Error, 2))
                {
                    int unevenMark = CountPixelDifferences(warningPlain, warningDashed, 0, 0, warningPlain.Width, warningPlain.Height);
                    int underMark = CountPixelDifferences(warningPlain, warningSevere, 0, 0, warningPlain.Width, warningPlain.Height);
                    int shapeDifference = CountPixelDifferences(warningDashed, warningSevere, 0, 0, warningPlain.Width, warningPlain.Height);
                    if (unevenMark < 4 || underMark < 4 || shapeDifference < 2)
                        throw new InvalidOperationException("Transform readout non-color warning shapes are missing or indistinguishable: uneven " +
                            unevenMark + ", severe " + underMark + ", difference " + shapeDifference + ".");
                }

                bool stalledBackup = transformReadoutStalled, unknownBackup = transformReadoutUnknown;
                try
                {
                    using (var stalledBitmap = renderReadout("Transform stalled", Ui.Error, 2))
                    {
                        if (CountGreenishTextPixels(stalledBitmap, 0, stalledBitmap.Width) != 0)
                            throw new InvalidOperationException("A stalled Transform readout kept stale healthy pace evidence.");
                        if (CountReddishTextPixels(stalledBitmap) < 8)
                            throw new InvalidOperationException("A stalled Transform readout did not render with severe-performance color.");
                    }
                    transformReadoutStalled = true;
                    transformReadoutUnknown = false;
                    transformPace = steady;
                    if (TransformPaceAccessibility().IndexOf("stalled", StringComparison.Ordinal) < 0)
                        throw new InvalidOperationException("A stalled Transform readout is missing stalled accessibility text.");

                    using (var unavailableBitmap = renderReadout("Transform —", Ui.Muted, 0))
                    {
                        if (CountGreenishTextPixels(unavailableBitmap, 0, unavailableBitmap.Width) != 0 ||
                            CountReddishTextPixels(unavailableBitmap) != 0)
                            throw new InvalidOperationException("An unavailable Transform readout carried invented semantic pace color.");
                    }
                    transformReadoutStalled = false;
                    transformReadoutUnknown = true;
                    if (TransformPaceAccessibility().Length != 0)
                        throw new InvalidOperationException("An unavailable Transform readout reported invented pace accessibility state.");
                }
                finally
                {
                    transformReadoutStalled = stalledBackup;
                    transformReadoutUnknown = unknownBackup;
                }
                cases.Add("Transform footer pace: measured steady-teal/uneven/underperforming windows, negotiated cap, startup and transition neutrality, requested/stalled/unavailable honesty, non-color warning shapes and explicit readout accessibility verified");
            }
            finally
            {
                metricHistory.Clear();
                foreach (var row in historyBackup) metricHistory.Add(row);
                if (studioMeta != null) studioMeta.Text = metaTextBackup;
                transformPace = paceBackup;
                RefreshStudioBar();
            }
        }

        private static VoxtrixHost.Telemetry VoiceTelemetryProbe(bool running = true, bool neuralReady = false)
        {
            return new VoxtrixHost.Telemetry {
                Running = running,
                Mode = running ? "convert" : "idle",
                EngineState = running ? "Running" : "Stopped",
                NeuralActive = neuralReady,
                NeuralState = neuralReady ? "ready" : "loading",
                NeuralLoadStep = neuralReady ? 0 : 2,
                NeuralLoadSteps = 6,
                InputRmsDb = -18.0,
                InputPeakDb = -7.0,
                OutputRmsDb = -21.0,
                OutputPeakDb = -9.0,
                VoiceLatencyMs = neuralReady ? 84.0 : -1.0,
                ReceivedUtc = DateTime.UtcNow
            };
        }

        private static VoiceStudioStrip.Presentation VoiceStripPresentationProbe(VoxtrixHost.Telemetry telemetry,
            bool hostRunning = true, bool outputMute = false, bool privacy = false, string resonantMode = "legacy",
            bool audioStarted = true, bool synthetic = false, bool prepBusy = false)
        {
            var facts = new VoiceStripFacts {
                AudioStarted = audioStarted,
                Synthetic = synthetic,
                PrepBusy = prepBusy,
                HostRunning = hostRunning,
                OutputMute = outputMute,
                PrivacyCut = privacy,
                ResonantMode = resonantMode,
                Model = "Deffy",
                Telemetry = telemetry,
                UtcNow = DateTime.UtcNow
            };
            VoiceStudioStrip.Presentation presentation;
            return BuildVoiceStripPresentation(facts, out presentation) ? presentation : null;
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
                for (int assignSlot = 0; assignSlot < DirectorCueCount; assignSlot++)
                    AssignIdentityToCue(assignSlot % 2 == 0 ? recordA : recordB, assignSlot);
                if (!string.Equals(directorCueIds[0], recordA.Id, StringComparison.OrdinalIgnoreCase) ||
                    !string.Equals(directorCueIds[3], recordB.Id, StringComparison.OrdinalIgnoreCase))
                    throw new InvalidOperationException("Director cue assignment did not retain stable identity GUIDs.");
                for (int assignedSlot = 0; assignedSlot < DirectorCueCount; assignedSlot++)
                {
                    string expectedAssigned = assignedSlot % 2 == 0 ? recordA.Id : recordB.Id;
                    if (!string.Equals(directorCueIds[assignedSlot], expectedAssigned, StringComparison.OrdinalIgnoreCase))
                        throw new InvalidOperationException("Director cue " + (assignedSlot + 1) + " did not retain its assigned identity GUID.");
                }
                cases.Add("director cues: all eight slots retain stable assigned identity GUIDs, including complete and visual-only identities");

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

                virtualCameraEnabled = true;
                Remember();
                virtualCameraEnabled = false;
                VirtualCameraProbe.PreferenceEnabled = false;
                RestorePreferences();
                if (!virtualCameraEnabled || !VirtualCameraProbe.PreferenceEnabled)
                    throw new InvalidOperationException("Virtual camera preference did not round trip enabled or failed to arm the probe.");
                virtualCameraEnabled = false;
                Remember();
                virtualCameraEnabled = true;
                RestorePreferences();
                if (virtualCameraEnabled || VirtualCameraProbe.PreferenceEnabled)
                    throw new InvalidOperationException("Virtual camera preference did not round trip disabled.");
                cases.Add("virtual camera activation: strict portable preference round trip in both directions arming the product probe");

                ValidateDirectorCueRailLayout(cases);
                ValidateFinalFacet(cases);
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

                // Cover every numbered operator path, not only the two slots used
                // by the focused complete/visual-only probes above.  The active
                // identity is B here and even slots hold A while odd slots hold B,
                // so slots 1→8 in order each perform a real alternating wardrobe
                // application rather than an already-active no-op.
                for (int slot = 0; slot < DirectorCueCount; slot++)
                {
                    var expectedRecord = slot % 2 == 0 ? recordA : recordB;
                    int expectedJaw = slot % 2 == 0 ? -18 : 20;
                    ActivateDirectorCue(slot);
                    if (activeIdentity == null || activeIdentity.Id != expectedRecord.Id ||
                        Profiles.GetInt(geometry, "jaw_width") != expectedJaw)
                        throw new InvalidOperationException("Director cue " + (slot + 1) + " did not apply its assigned identity through the production cue path.");
                }
                cases.Add("director cue activation: all eight numbered cue paths apply their assigned identities through the production activation guard");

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
                string emptyActiveId = activeIdentity == null ? null : activeIdentity.Id;
                int emptyJaw = Profiles.GetInt(geometry, "jaw_width");
                ActivateDirectorCue(1);
                if ((activeIdentity == null ? null : activeIdentity.Id) != emptyActiveId ||
                    Profiles.GetInt(geometry, "jaw_width") != emptyJaw)
                    throw new InvalidOperationException("An empty director cue mutated the active identity.");
                cases.Add("director cue management: clear slot leaves a deliberately empty cue and empty activation refuses without mutation");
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
                cueDeckToggle.Bounds.IntersectsWith(cameraSelect.Bounds) || cueDeckToggle.Bounds.IntersectsWith(outputButton.Bounds))
                throw new InvalidOperationException("Director cue rail toggle is clipped by or overlaps neighboring Studio controls.");
            int collapsedPreviewHeight = previewCard.Height;
            int collapsedBarTop = studioBar.Top;

            cueDeckToggle.PerformClick();
            LayoutShell();
            if (!directorCuesExpanded) throw new InvalidOperationException("Production cue-rail toggle did not expand the rail.");
            if (!cueDeck.Visible) throw new InvalidOperationException("Expanded director cue rail did not become visible.");
            int railHeight = compactLayout ? Ui.S(72) : Ui.S(110);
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
            if (cueDeck.Left != previewCard.Left || cueDeck.Width != previewCard.Width)
                throw new InvalidOperationException("Director cue rail does not share the live-result column geometry.");
            cases.Add("director cue rail: collapsed default hides the deck, expansion seats it in the result column above the footer, collapse reclaims rail height plus gap and moves focus");

            bool voiceBackup = voiceStripShown;
            bool inspectorBackup = lookInspectorCollapsed;
            Size referenceClientBackup = ClientSize;
            try
            {
                ClientSize = new Size(Ui.S(1584), Ui.S(990));
                PerformLayout();
                Navigate("Studio");
                directorCuesExpanded = true;
                voiceStripShown = true;
                lookInspectorCollapsed = false;
                UpdateDirectorCueToggle();
                LayoutShell();
                Func<int, double> logical = px => px / Ui.Scale;
                if (logical(header.Height) < 68 || logical(header.Height) > 74)
                    throw new InvalidOperationException("Reference composition header height is outside 68–74 logical px: " + logical(header.Height) + ".");
                if (Math.Abs(logical(lookPanel.Width) - 372) > 8)
                    throw new InvalidOperationException("Reference composition Your look width is not the intended approximately 372 logical px: " + logical(lookPanel.Width) + " client " + ClientSize + " body " + body.Size + " scale " + Ui.Scale);
                if (Math.Abs(logical(previewCard.Width) - 1170) > 10)
                    throw new InvalidOperationException("Reference composition preview width is not the intended approximately 1170 logical px: " + logical(previewCard.Width) + ".");
                if (lookPanel.Top != previewCard.Top || lookPanel.Bottom != previewCard.Bottom + Ui.S(110) + Ui.S(12) + Ui.S(64) + Ui.S(12))
                    throw new InvalidOperationException("Reference composition inspector and right-column extent are not aligned through the adaptive rows.");
                if (logical(studioBar.Height) < 72 || logical(studioBar.Height) > 80)
                    throw new InvalidOperationException("Reference composition footer height is outside 72–80 logical px: " + logical(studioBar.Height) + ".");
                if (logical(cueDeck.Height) < 104 || logical(cueDeck.Height) > 116 || logical(voiceStrip.Height) < 58 || logical(voiceStrip.Height) > 68)
                    throw new InvalidOperationException("Reference composition DIRECTOR/VOXTRIX row heights escape their target bands.");
                cases.Add("reference composition: 1584×990 header, inspector, preview, DIRECTOR, VOXTRIX and footer land inside their measured target relationships");
                int headerCollapsePreview = previewCard.Height;
                if (!cueDeckTitle.Visible) throw new InvalidOperationException("Expanded director rail has no visible collapse header.");
                cueDeckTitle.Focus();
                cueDeckTitle.PerformClick();
                if (directorCuesExpanded || cueDeck.Visible || cueDeck.ContainsFocus ||
                    previewCard.Height != headerCollapsePreview + Ui.S(110) + Ui.S(12) ||
                    !voiceStrip.Visible || cueDeckToggle.Icon != FluxIcon.ChevronRight)
                    throw new InvalidOperationException("Director header collapse did not restore preview space, focus and footer state while preserving VOXTRIX.");
                cueDeckToggle.PerformClick();
                if (!directorCuesExpanded || !cueDeck.Visible)
                    throw new InvalidOperationException("Footer could not reopen the director rail after header collapse.");
                cases.Add("director header: chevron and title collapse the rail using the shared action, preserve the voice row, and allow footer reopening");
            }
            finally
            {
                ClientSize = referenceClientBackup;
                Navigate("Studio");
                LayoutShell();
            }
            try
            {
                foreach (bool cues in new[] { false, true })
                    foreach (bool voice in new[] { false, true })
                    {
                        directorCuesExpanded = cues;
                        voiceStripShown = voice;
                        lookInspectorCollapsed = false;
                        UpdateDirectorCueToggle();
                        LayoutShell();
                        if (cueDeck.Visible != cues || voiceStrip.Visible != voice)
                            throw new InvalidOperationException("Independent Studio rows do not match requested visibility: cues=" + cues + ", voice=" + voice + ".");
                        int bottom = studioBar.Top - Ui.S(12);
                        if (voice)
                        {
                            if (voiceStrip.Bottom != bottom || voiceStrip.Left != previewCard.Left || voiceStrip.Width != previewCard.Width)
                                throw new InvalidOperationException("VOXTRIX row is not seated at the foot of the result column.");
                            bottom = voiceStrip.Top - Ui.S(12);
                        }
                        if (cues)
                        {
                            if (cueDeck.Bottom != bottom || cueDeck.Left != previewCard.Left || cueDeck.Width != previewCard.Width)
                                throw new InvalidOperationException("DIRECTOR row is not seated above the next Studio row.");
                            bottom = cueDeck.Top - Ui.S(12);
                        }
                        if (previewCard.Bottom != bottom)
                            throw new InvalidOperationException("Preview does not reclaim or yield exact vertical space for row combination cues=" + cues + ", voice=" + voice + ".");
                    }

                voiceStripShown = false;
                directorCuesExpanded = false;
                lookInspectorCollapsed = false;
                LayoutShell();
                int openPreviewWidth = previewCard.Width;
                SetLookInspectorCollapsed(true);
                if (!lookInspectorCollapsed || lookPanel.Visible || !lookButton.Visible)
                    throw new InvalidOperationException("Your look collapse did not hide the desktop inspector and expose its footer restore control.");
                if (previewCard.Width <= openPreviewWidth || previewCard.Left != lookPanel.Left)
                    throw new InvalidOperationException("Your look collapse did not return the inspector width to the live result.");
                if (privacyCutControl.Bounds.IntersectsWith(outputMenuButton.Bounds) ||
                    privacyCutControl.Bounds.IntersectsWith(sessionButton.Bounds) ||
                    !studioBar.ClientRectangle.Contains(privacyCutControl.Bounds))
                    throw new InvalidOperationException("Privacy-cut control is clipped by or overlaps neighboring footer controls.");
                var footerControls = new Control[] { lookButton, cameraSelect, cueDeckToggle, captureMetric, transformMetric,
                    outputButton, outputMenuButton, privacyCutControl, sessionButton };
                foreach (Control control in footerControls)
                {
                    if (control == null || !control.Visible) continue;
                    if (!studioBar.ClientRectangle.Contains(control.Bounds))
                        throw new InvalidOperationException("Studio footer control escapes its measured region: " + control.Name + " " + control.Bounds + ".");
                    foreach (Control other in footerControls)
                    {
                        if (other == null || ReferenceEquals(control, other) || !other.Visible) continue;
                        if (control.Bounds.IntersectsWith(other.Bounds))
                            throw new InvalidOperationException("Studio footer controls overlap: " + control.Bounds + " vs " + other.Bounds + ".");
                    }
                }
                if (captureMetric.Width != StudioMetricReadout.PreferredWidth(false) ||
                    transformMetric.Width != StudioMetricReadout.PreferredWidth(true))
                    throw new InvalidOperationException("Studio measured-rate regions are not reserved at their stable explicit widths.");

                int[] expectedTabOrder = { 19, 20, 21, 22, 23, 24, 25 };
                Control[] keyboardOrder = { lookButton, cameraSelect, cueDeckToggle, outputButton,
                    outputMenuButton, privacyCutControl, sessionButton };
                for (int tabIndex = 0; tabIndex < keyboardOrder.Length; tabIndex++)
                {
                    if (!keyboardOrder[tabIndex].TabStop || keyboardOrder[tabIndex].TabIndex != expectedTabOrder[tabIndex])
                        throw new InvalidOperationException("Studio footer keyboard focus does not follow its visible order at " + keyboardOrder[tabIndex].GetType().Name + ".");
                    if (string.IsNullOrWhiteSpace(keyboardOrder[tabIndex].AccessibleName))
                        throw new InvalidOperationException("Studio footer keyboard control lacks an accessible name: " + keyboardOrder[tabIndex].GetType().Name + ".");
                }
                foreach (Control control in new Control[] { cameraSelect, cueDeckToggle, outputButton, outputMenuButton, privacyCutControl })
                    if (string.IsNullOrWhiteSpace(hints.GetToolTip(control)))
                        throw new InvalidOperationException("Studio footer control lacks operator tooltip text: " + control.GetType().Name + ".");

                string captionBackup = cameraSelect.Caption;
                try
                {
                    cameraSelect.Caption = "Camera · Extremely long laboratory capture device — Ünïcødé optical chain 88-channel reference";
                    using (var bitmap = new Bitmap(Math.Max(1, cameraSelect.Width), Math.Max(1, cameraSelect.Height)))
                        cameraSelect.DrawToBitmap(bitmap, new Rectangle(Point.Empty, bitmap.Size));
                    if (cameraSelect.AccessibleName != "Camera: " + cameraSelect.Caption)
                        throw new InvalidOperationException("A long camera name is not preserved in the selector accessibility name.");
                    if (!studioBar.ClientRectangle.Contains(cameraSelect.Bounds))
                        throw new InvalidOperationException("A long camera name changed the measured camera selector region.");
                }
                finally
                {
                    cameraSelect.Caption = captionBackup;
                    cameraSelect.Invalidate();
                }

                int privacyKeyActivations = 0;
                EventHandler privacyHandler = (sender, args) => privacyKeyActivations++;
                privacyCutControl.Activated += privacyHandler;
                bool privacyEnabledBackup = privacyCutControl.Enabled;
                privacyCutControl.Enabled = true;
                try
                {
                    var keyDown = typeof(PrivacyCutControl).GetMethod("OnKeyDown",
                        System.Reflection.BindingFlags.Instance | System.Reflection.BindingFlags.NonPublic);
                    if (keyDown == null) throw new InvalidOperationException("Privacy-cut keyboard handler is missing.");
                    keyDown.Invoke(privacyCutControl, new object[] { new KeyEventArgs(Keys.Space) });
                    keyDown.Invoke(privacyCutControl, new object[] { new KeyEventArgs(Keys.Enter) });
                    if (privacyKeyActivations != 2)
                        throw new InvalidOperationException("Privacy cut does not activate from both Space and Enter.");
                    if (string.IsNullOrWhiteSpace(privacyCutControl.AccessibleName) ||
                        string.IsNullOrWhiteSpace(privacyCutControl.AccessibleDescription))
                        throw new InvalidOperationException("Privacy cut does not expose state-specific accessible text.");
                }
                finally
                {
                    privacyCutControl.Enabled = privacyEnabledBackup;
                    privacyCutControl.Activated -= privacyHandler;
                }
                cases.Add("studio footer accessibility: visual-order tab stops, full long-device accessibility, control tooltips and Space/Enter privacy-cut activation");

                Message keyboardMessage = new Message();
                if (!ProcessCmdKey(ref keyboardMessage, Keys.Control | Keys.D2) || destination != DestIdentities)
                    throw new InvalidOperationException("Ctrl+2 keyboard routing does not reach Identities.");
                if (!ProcessCmdKey(ref keyboardMessage, Keys.Control | Keys.D3) || destination != DestVoice)
                    throw new InvalidOperationException("Ctrl+3 keyboard routing does not reach Voice.");
                if (!ProcessCmdKey(ref keyboardMessage, Keys.Control | Keys.D1) || destination != DestStudio)
                    throw new InvalidOperationException("Ctrl+1 keyboard routing does not return to Studio.");
                if (!ProcessCmdKey(ref keyboardMessage, Keys.Control | Keys.Shift | Keys.L) || lookInspectorCollapsed)
                    throw new InvalidOperationException("Ctrl+Shift+L does not restore the collapsed inspector.");
                if (!ProcessCmdKey(ref keyboardMessage, Keys.Control | Keys.Shift | Keys.L) || !lookInspectorCollapsed)
                    throw new InvalidOperationException("Ctrl+Shift+L does not collapse the inspector again.");
                bool privacyBeforeKeys = privacyCut;
                if (!ProcessCmdKey(ref keyboardMessage, Keys.Control | Keys.M) || privacyCut != privacyBeforeKeys)
                    throw new InvalidOperationException("Ctrl+M keyboard routing changed state while no protected output was live.");
                cases.Add("studio keyboard pass: destination routing, inspector collapse/restore and idle privacy-cut refusal work without pointer input");
                SetLookInspectorCollapsed(false);
                if (lookInspectorCollapsed || !lookPanel.Visible)
                    throw new InvalidOperationException("Your look footer restore did not reopen the inspector.");

                var voiceView = new VoiceStudioStrip.Presentation {
                    Status = "Voice converting", Model = "Deffy", InputAvailable = true, OutputAvailable = true,
                    InputDb = -18, OutputDb = -21, InputPeakDb = -7, OutputPeakDb = -9, LatencyMs = -1 };
                voiceStrip.SetPresentation(voiceView);
                if (voiceStrip.MuteButton.Text != "Mute" || voiceStrip.AccessibleName.IndexOf("Deffy", StringComparison.Ordinal) < 0)
                    throw new InvalidOperationException("VOXTRIX strip presenter does not expose the active model and mutable state.");
                voiceStrip.SetPresentation(new VoiceStudioStrip.Presentation {
                    Status = "Privacy cut — voice silent", Model = "Deffy", PrivacyCut = true, Muted = false, LatencyMs = 84 });
                if (voiceStrip.MuteButton.Enabled || voiceStrip.MuteButton.Text != "Muted" ||
                    voiceStrip.AccessibleName.IndexOf("84", StringComparison.Ordinal) < 0)
                    throw new InvalidOperationException("VOXTRIX strip privacy-cut presentation does not disable UI-only release or expose measured latency.");

                bool audioBackup = voiceAudioStarted, prepBackup = voicePrepBusy, syntheticBackup = voiceSynthetic;
                try
                {
                    VoiceStudioStrip.Presentation derived;
                    voiceAudioStarted = true;
                    voicePrepBusy = true;
                    voiceSynthetic = false;
                    if (BuildVoiceStripPresentation(out derived))
                        throw new InvalidOperationException("Runtime preparation incorrectly reserves the operator VOXTRIX strip.");
                    voicePrepBusy = false;
                    voiceSynthetic = true;
                    if (BuildVoiceStripPresentation(out derived))
                        throw new InvalidOperationException("A synthetic validation session incorrectly reserves the operator VOXTRIX strip.");
                    voiceSynthetic = false;
                    // Host aliveness is ambient state: a version-compatible
                    // install leaves a real persistent host running from the
                    // earlier device query.  Model the lost host explicitly —
                    // a VoxtrixHost that never started — under the host lock so
                    // a concurrent VoiceEnsureHost cannot revive it mid-assert.
                    lock (voiceHostLock)
                    {
                        var hostBackup = voxtrix;
                        voxtrix = new VoxtrixHost();
                        try
                        {
                            if (!BuildVoiceStripPresentation(out derived) || derived == null || !derived.Failure)
                                throw new InvalidOperationException("A requested real session that loses its host does not remain visible as a failure.");
                        }
                        finally { voxtrix = hostBackup; }
                    }
                }
                finally
                {
                    voiceAudioStarted = audioBackup;
                    voicePrepBusy = prepBackup;
                    voiceSynthetic = syntheticBackup;
                }

                var loading = VoiceStripPresentationProbe(VoiceTelemetryProbe());
                if (loading == null || !loading.Status.StartsWith("Loading voice 2/6", StringComparison.Ordinal) ||
                    !loading.InputAvailable || loading.OutputAvailable || loading.Failure || loading.Stale)
                    throw new InvalidOperationException("VOXTRIX loading derivation does not keep the strip visible with input metering while output remains silent.");
                var convertingTelemetry = VoiceTelemetryProbe(true, true);
                var converting = VoiceStripPresentationProbe(convertingTelemetry);
                if (converting == null || converting.Status != "Voice converting" || !converting.InputAvailable ||
                    !converting.OutputAvailable || Math.Abs(converting.LatencyMs - 84.0) > .01 || converting.Model != "Deffy")
                    throw new InvalidOperationException("VOXTRIX ready derivation does not expose converting state, meters, model and measured latency.");
                var acoustic = VoiceStripPresentationProbe(convertingTelemetry, resonantMode: "acoustic");
                if (acoustic == null || acoustic.Status != "Acoustic processing" || !acoustic.OutputAvailable)
                    throw new InvalidOperationException("VOXTRIX acoustic derivation incorrectly hides a ready acoustic output meter.");
                var muted = VoiceStripPresentationProbe(convertingTelemetry, outputMute: true);
                if (muted == null || muted.Status != "Muted — output silent" || !muted.Muted ||
                    !muted.InputAvailable || muted.OutputAvailable)
                    throw new InvalidOperationException("VOXTRIX mute derivation does not preserve input metering while honestly suppressing output.");
                convertingTelemetry.OutputMute = true;
                var hostMute = VoiceStripPresentationProbe(convertingTelemetry);
                convertingTelemetry.OutputMute = false;
                if (hostMute == null || !hostMute.Muted || hostMute.OutputAvailable || hostMute.Status != "Muted — output silent")
                    throw new InvalidOperationException("VOXTRIX ignored a mute reported by the host.");
                cases.Add("Voice strip honors host mute while the local toggle is off");
                var privacy = VoiceStripPresentationProbe(convertingTelemetry, privacy: true);
                if (privacy == null || privacy.Status != "Privacy cut — voice silent" || !privacy.PrivacyCut ||
                    !privacy.InputAvailable || privacy.OutputAvailable)
                    throw new InvalidOperationException("VOXTRIX privacy-cut derivation does not preserve truthful input state while suppressing output.");
                convertingTelemetry.AmbientEnabled = true;
                convertingTelemetry.AmbientOpen = true;
                var ambient = VoiceStripPresentationProbe(convertingTelemetry);
                if (ambient == null || ambient.Status != "Real room audio passing" || !ambient.AmbientOpen || !ambient.AmbientArmed)
                    throw new InvalidOperationException("VOXTRIX ambient derivation does not expose open raw-room-audio passage explicitly.");
                var ambientMuted = VoiceStripPresentationProbe(convertingTelemetry, outputMute: true);
                if (ambientMuted == null || ambientMuted.AmbientOpen || ambientMuted.Status != "Muted — room audio suppressed")
                    throw new InvalidOperationException("VOXTRIX mute derivation does not close and relabel ambient passthrough.");
                var staleTelemetry = VoiceTelemetryProbe(true, true);
                staleTelemetry.ReceivedUtc = DateTime.UtcNow.AddSeconds(-5);
                var stale = VoiceStripPresentationProbe(staleTelemetry);
                if (stale == null || !stale.Stale || stale.InputAvailable || stale.OutputAvailable ||
                    stale.LatencyMs >= 0 || stale.Status != "Voice telemetry stale")
                    throw new InvalidOperationException("VOXTRIX stale telemetry derivation still presents live meters or latency.");
                var failedTelemetry = VoiceTelemetryProbe(true, true);
                failedTelemetry.NeuralState = "failed";
                var failed = VoiceStripPresentationProbe(failedTelemetry);
                if (failed == null || !failed.Failure || failed.OutputAvailable || failed.Status != "Voice failed — output silent")
                    throw new InvalidOperationException("VOXTRIX failure derivation does not remain visible as a silent fault.");
                var disconnected = VoiceStripPresentationProbe(convertingTelemetry, hostRunning: false);
                if (disconnected == null || !disconnected.Failure || disconnected.Status != "Voice host disconnected — silent")
                    throw new InvalidOperationException("VOXTRIX host-loss derivation does not remain visible as a disconnect fault.");
                var starting = VoiceStripPresentationProbe(null);
                if (starting == null || starting.Failure || starting.Stale || starting.OutputAvailable || starting.Status != "Starting — output silent")
                    throw new InvalidOperationException("VOXTRIX startup without telemetry is not represented as a silent start rather than a fault.");
                if (VoiceStripPresentationProbe(convertingTelemetry, audioStarted: false) != null ||
                    VoiceStripPresentationProbe(convertingTelemetry, synthetic: true) != null ||
                    VoiceStripPresentationProbe(convertingTelemetry, prepBusy: true) != null)
                    throw new InvalidOperationException("VOXTRIX visibility boundary does not hide intentional-stop, synthetic and preparation sessions.");

                bool prewarmBackup = voicePrewarmRequested;
                var hostIdsBefore = Process.GetProcessesByName("voxtrix-host").Select(process => process.Id).OrderBy(id => id).ToArray();
                try
                {
                    voicePrewarmRequested = true;
                    voiceAudioStarted = false;
                    voiceSynthetic = false;
                    voicePrepBusy = false;
                    RefreshVoiceStrip();
                    LayoutShell();
                    if (voiceStripShown || voiceStrip.Visible)
                        throw new InvalidOperationException("Prewarm without an operator audio session reserves the VOXTRIX strip.");
                    int hiddenPreviewHeight = previewCard.Height;

                    voiceAudioStarted = true;
                    voicePrepBusy = true;
                    RefreshVoiceStrip();
                    LayoutShell();
                    if (voiceStripShown || voiceStrip.Visible)
                        throw new InvalidOperationException("Runtime preparation reserves Studio space through RefreshVoiceStrip.");
                    voicePrepBusy = false;
                    voiceSynthetic = true;
                    RefreshVoiceStrip();
                    LayoutShell();
                    if (voiceStripShown || voiceStrip.Visible)
                        throw new InvalidOperationException("A synthetic voice session reserves Studio space through RefreshVoiceStrip.");

                    voiceSynthetic = false;
                    RefreshVoiceStrip();
                    LayoutShell();
                    if (!voiceStripShown || !voiceStrip.Visible || previewCard.Height >= hiddenPreviewHeight)
                        throw new InvalidOperationException("An operator voice session does not reveal the strip and yield exact preview space.");
                    int shownPreviewHeight = previewCard.Height;
                    RefreshVoiceStrip();
                    RefreshVoiceStrip();
                    if (previewCard.Height != shownPreviewHeight)
                        throw new InvalidOperationException("Ordinary voice presentation refreshes restructured the Studio instead of invalidating in place.");

                    voiceAudioStarted = false;
                    RefreshVoiceStrip();
                    LayoutShell();
                    if (voiceStripShown || voiceStrip.Visible || previewCard.Height < hiddenPreviewHeight)
                        throw new InvalidOperationException("Voice session end does not clear the strip and return preview space.");
                    var hostIdsAfter = Process.GetProcessesByName("voxtrix-host").Select(process => process.Id).OrderBy(id => id).ToArray();
                    if (hostIdsAfter.Any(id => !hostIdsBefore.Contains(id)))
                        throw new InvalidOperationException("Voice-strip lifecycle validation started a voxtrix-host process.");
                    cases.Add("voice strip lifecycle: prewarm, preparation and synthetic sessions never reserve Studio space; operator start/end reflow once; refresh never starts a host");
                }
                finally
                {
                    voicePrewarmRequested = prewarmBackup;
                    voiceAudioStarted = audioBackup;
                    voicePrepBusy = prepBackup;
                    voiceSynthetic = syntheticBackup;
                    RefreshVoiceStrip();
                }
                cases.Add("studio row composition: all four cue/voice visibility combinations reflow exactly, inspector collapse returns width, footer privacy hit area is independent, voice presenter states remain truthful and preparation/synthetic sessions stay hidden");
            }
            finally
            {
                voiceStripShown = voiceBackup;
                lookInspectorCollapsed = inspectorBackup;
                directorCuesExpanded = false;
                UpdateDirectorCueToggle();
                LayoutShell();
            }

            Size wideClientBackup = ClientSize;
            try
            {
                ClientSize = new Size(Ui.S(1280), Ui.S(720));
                PerformLayout();
                Navigate("Studio");
                lookInspectorCollapsed = false;
                LayoutShell();
                RefreshStudioBar();
                if (!cueDeckToggle.IconOnly || cueDeckToggle.Text.Length != 0)
                    throw new InvalidOperationException("The 1280 px footer reserves icon-only cue geometry but the toggle still paints a caption.");
                Func<FluxButton, bool> centeredCaptionFits = button => {
                    if (string.IsNullOrEmpty(button.Text) || button.IconOnly) return true;
                    int textWidth = TextRenderer.MeasureText(button.Text, button.Font).Width;
                    int iconWidth = button.Icon == FluxIcon.None ? 0 : Ui.S(17) + Ui.S(6);
                    int group = iconWidth + textWidth;
                    int start = Math.Max(Ui.S(8), (button.Width - group) / 2);
                    int textLeft = button.Icon == FluxIcon.None ? Ui.S(4) : start + iconWidth;
                    int textRight = button.Width - Ui.S(5);
                    return textWidth + Ui.S(2) <= textRight - textLeft;
                };
                foreach (FluxButton button in new[] { outputButton, sessionButton })
                    if (!centeredCaptionFits(button))
                        throw new InvalidOperationException("Footer action caption does not fit its reserved 1280 px region: \"" + button.Text + "\" in " + button.Width + " px.");
                string privacyCaption = PrivacyCutControl.Caption(false, privacyCutControl.Width);
                int privacyText = TextRenderer.MeasureText(privacyCaption, Ui.SmallStrong).Width;
                if (privacyText + Ui.S(2) > privacyCutControl.Width - PrivacyCutControl.TextChromeWidth())
                    throw new InvalidOperationException("Privacy-cut caption does not fit its reserved 1280 px region: \"" + privacyCaption + "\" in " + privacyCutControl.Width + " px.");
                if (cameraSelect.Width < Ui.S(260))
                    throw new InvalidOperationException("The 1280 px footer does not preserve a useful flexible camera selector: " + cameraSelect.Width + " px.");
                cases.Add("studio footer adaptive geometry: 1280 px icon-only cue threshold, action captions, privacy state and flexible camera selector fit measured regions without overlap");

                ClientSize = new Size(Ui.S(1024), Ui.S(768));
                Navigate("Studio");
                LayoutShell();
                RefreshStudioBar();
                if (compactLayout) throw new InvalidOperationException("1024×768 footer validation unexpectedly entered the compact shell.");
                if (Math.Abs(captureMetric.Top - cameraSelect.Top) > Ui.S(2) ||
                    Math.Abs(transformMetric.Top - cameraSelect.Top) > Ui.S(2))
                    throw new InvalidOperationException("1024×768 does not keep the footer rates in the single reference operator strip.");
                if (captureMetric.Width != StudioMetricReadout.PreferredWidth(false) ||
                    transformMetric.Width != StudioMetricReadout.PreferredWidth(true))
                    throw new InvalidOperationException("1024×768 rate regions lost their stable measured widths.");
                if (cameraSelect.Width < Ui.S(140))
                    throw new InvalidOperationException("1024×768 does not preserve a useful flexible camera selector: " + cameraSelect.Width + " px.");
                foreach (FluxButton button in new[] { outputButton, sessionButton })
                    if (!centeredCaptionFits(button))
                    {
                        int measuredText = TextRenderer.MeasureText(button.Text, button.Font).Width;
                        int measuredIcon = button.Icon == FluxIcon.None ? 0 : Ui.S(17) + Ui.S(6);
                        throw new InvalidOperationException("1024×768 footer action caption does not fit: \"" + button.Text + "\" in " + button.Width +
                            " px (text " + measuredText + " px, icon group " + measuredIcon + " px, font " + button.Font.Size.ToString("0.##", CultureInfo.InvariantCulture) + " pt).");
                    }
                string compactPrivacyCaption = PrivacyCutControl.Caption(false, privacyCutControl.Width);
                int compactPrivacyText = TextRenderer.MeasureText(compactPrivacyCaption, Ui.SmallStrong).Width;
                if (compactPrivacyText + Ui.S(2) > privacyCutControl.Width - PrivacyCutControl.TextChromeWidth())
                    throw new InvalidOperationException("1024×768 privacy-cut caption does not fit: \"" + compactPrivacyCaption + "\" in " + privacyCutControl.Width + " px.");
                foreach (Control control in new Control[] { cameraSelect, cueDeckToggle, captureMetric, transformMetric,
                        outputButton, outputMenuButton, privacyCutControl, sessionButton })
                {
                    if (!studioBar.ClientRectangle.Contains(control.Bounds))
                        throw new InvalidOperationException("1024×768 footer control escapes its measured region: " + control.Bounds + ".");
                    foreach (Control other in new Control[] { cameraSelect, cueDeckToggle, captureMetric, transformMetric,
                            outputButton, outputMenuButton, privacyCutControl, sessionButton })
                        if (!ReferenceEquals(control, other) && control.Bounds.IntersectsWith(other.Bounds))
                            throw new InvalidOperationException("1024×768 footer controls overlap: " + control.Bounds + " vs " + other.Bounds + ".");
                }
                cases.Add("studio footer reference-width geometry: 1024×768 keeps one operator strip with stable measured rates, useful camera width and readable action/privacy captions");
            }
            finally
            {
                ClientSize = wideClientBackup;
                Navigate("Studio");
                LayoutShell();
            }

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
                foreach (Control control in new Control[] { lookButton, cameraSelect, cueDeckToggle, captureMetric, transformMetric,
                        outputButton, outputMenuButton, privacyCutControl, sessionButton })
                {
                    if (control == null || !control.Visible) continue;
                    if (!studioBar.ClientRectangle.Contains(control.Bounds))
                        throw new InvalidOperationException("Compact Studio footer control escapes the measured footer: " + control.Bounds + ".");
                    foreach (Control other in new Control[] { lookButton, cameraSelect, cueDeckToggle, captureMetric, transformMetric,
                            outputButton, outputMenuButton, privacyCutControl, sessionButton })
                    {
                        if (other == null || ReferenceEquals(control, other) || !other.Visible) continue;
                        if (control.Bounds.IntersectsWith(other.Bounds))
                            throw new InvalidOperationException("Compact Studio footer controls overlap: " + control.Bounds + " vs " + other.Bounds + ".");
                    }
                }
                if (captureMetric.Top < cameraSelect.Bottom)
                    throw new InvalidOperationException("Compact two-line footer rate row overlaps the action row.");
                cueDeckToggle.PerformClick();
                LayoutShell();
                if (!cueDeck.Visible || cueDeck.Height != Ui.S(72))
                    throw new InvalidOperationException("Compact expanded director cue rail is missing or has the wrong height.");
                for (int tileIndex = 0; tileIndex < cueTiles.Length; tileIndex++)
                {
                    if (!cueTiles[tileIndex].Visible || !cueDeck.ClientRectangle.Contains(cueTiles[tileIndex].Bounds))
                        throw new InvalidOperationException("Compact director cue tile " + (tileIndex + 1) + " is clipped by the rail.");
                    if (tileIndex > 0 && cueTiles[tileIndex].Bounds.IntersectsWith(cueTiles[tileIndex - 1].Bounds))
                        throw new InvalidOperationException("Compact director cue tiles overlap.");
                }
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

            try
            {
                ClientSize = new Size(Ui.S(1024), Ui.S(640));
                Navigate("Studio");
                LayoutShell();
                if (brandMark.Compact || destinationTabs.DenseIcons)
                    throw new InvalidOperationException("Reference-width header hides the wordmark or densifies destination captions unnecessarily (brandCompact=" + brandMark.Compact +
                        ", dense=" + destinationTabs.DenseIcons + ", brand=" + brandMark.Bounds + "/" + brandMark.PreferredWidth() +
                        ", tabs=" + destinationTabs.Bounds + "/" + destinationTabs.PreferredWidth() + ", search=" + searchButton.Bounds + ").");
                if (brandMark.Right + Ui.S(8) > destinationTabs.Left || destinationTabs.Right + Ui.S(8) > searchButton.Left)
                    throw new InvalidOperationException("Reference-width header brand, destinations and utilities overlap: brand " + brandMark.Bounds +
                        ", tabs " + destinationTabs.Bounds + ", search " + searchButton.Bounds + ".");
                cases.Add("reference header: 1024 px keeps the FLUXFORM wordmark, full destination captions and separated utility controls");
                ValidateDestinationHoverColors(cases);

                ClientSize = new Size(Ui.S(760), Ui.S(420));
                Navigate("Studio");
                LayoutShell();
                if (!compactLayout || !destinationTabs.DenseIcons || destinationTabs.TextAt(0) != "Studio")
                    throw new InvalidOperationException("Minimum-width header destinations did not switch to accessible dense icon tabs.");
                cases.Add("compact header: minimum-width destinations switch to full-hit-area icon tabs while retaining their accessible page-tab names");
            }
            finally
            {
                ClientSize = clientBackup;
                Navigate("Studio");
                LayoutShell();
            }
        }

        private void ValidateDestinationHoverColors(List<string> cases)
        {
            if (Prism.HighContrast) return;
            var tabs = destinationTabs;
            int selected = tabs.SelectedIndex;
            if (selected < 0 || tabs.Count < 2) throw new InvalidOperationException("Destination hover test has no selected and inactive tab.");
            int inactive = selected == 0 ? 1 : 0;
            Rectangle activeBounds = tabs.RectangleToClient(tabs.AccessibilityObject.GetChild(selected).Bounds);
            Rectangle inactiveBounds = tabs.RectangleToClient(tabs.AccessibilityObject.GetChild(inactive).Bounds);
            // Probe the plate above its caption/icon, including when the
            // reference-width header squeezes those toward the outer edges.
            Point activePixel = new Point(activeBounds.Left + activeBounds.Width / 2, activeBounds.Top + Ui.S(6));
            Point inactivePixel = new Point(inactiveBounds.Left + inactiveBounds.Width / 2, inactiveBounds.Top + Ui.S(6));
            Func<Point, Color> sample = point => {
                using (var bitmap = new Bitmap(tabs.Width, tabs.Height))
                {
                    tabs.DrawToBitmap(bitmap, tabs.ClientRectangle);
                    return bitmap.GetPixel(point.X, point.Y);
                }
            };
            try
            {
                SendMessage(tabs.Handle, 0x02A3, IntPtr.Zero, IntPtr.Zero); // WM_MOUSELEAVE
                Color activeRest = sample(activePixel);
                SendMessage(tabs.Handle, 0x0200, IntPtr.Zero, MouseLParam(activePixel)); // WM_MOUSEMOVE
                Color activeHot = sample(activePixel);
                if (activeHot.ToArgb() != activeRest.ToArgb() || activeHot.GetBrightness() >= .65f)
                    throw new InvalidOperationException("Hover repainted the selected destination pill: " + activeRest + " -> " + activeHot + ".");
                SendMessage(tabs.Handle, 0x0200, IntPtr.Zero, MouseLParam(inactivePixel));
                Color inactiveHot = sample(inactivePixel);
                if (inactiveHot.GetBrightness() >= .35f || tabs.SelectedIndex != selected)
                    throw new InvalidOperationException("Inactive destination hover is too bright or changes the selected tab: " + inactiveHot + ".");
                cases.Add("destination tab hover: transparent header produces a dark hover plate and selected amethyst color remains unchanged");
            }
            finally { SendMessage(tabs.Handle, 0x02A3, IntPtr.Zero, IntPtr.Zero); }
        }

        // PRISMATIX VII quality floor: the transport names the real next step,
        // the compact sheet cannot cover it, face names keep a readable width,
        // and voice guidance is allowed to wrap.
        private void ValidateFinalFacet(List<string> cases)
        {
            Navigate("Studio");
            LayoutShell();
            RefreshSessionPresentation();
            if (camera == null && !querying && VisualDependenciesReady())
            {
                if (sessionButton.Text != "Choose camera")
                    throw new InvalidOperationException("Standby transport reads \"" + sessionButton.Text + "\" while no camera is selected.");
                if (standbyActions == null || standbyActions.Controls.Count == 0)
                    throw new InvalidOperationException("Standby viewport has no action. Title: " + (preview.StandbyTitle ?? ""));
                if (!preview.Visible || !standbyActions.Visible)
                    throw new InvalidOperationException("Standby actions did not appear when the Studio viewport became visible.");
                if (standbyActions.Controls[0].TabIndex >= sessionButton.TabIndex)
                    throw new InvalidOperationException("Standby action is not ahead of the transport button in tab order.");
                cases.Add("session primary: missing camera is named on the transport and in the viewport");
            }
            else cases.Add("session primary: missing-camera copy covered when discovery is idle; this fixture already had a camera, a running query, or a runtime block");
            Size backup = ClientSize;
            try
            {
                ClientSize = new Size(Ui.S(900), Ui.S(700));
                Navigate("Studio");
                LayoutShell();
                if (!compactLayout) throw new InvalidOperationException("Final-facet sheet check did not enter the compact layout.");
                if (!sheetOpen) ToggleSheet();
                LayoutShell();
                if (!sheetOpen || lookClose == null || !lookClose.Visible)
                    throw new InvalidOperationException("Compact look sheet has no visible Close control.");
                RequireSheetDismissClear(lookClose, lookPanel, "Look");
                if (identityPlate != null)
                {
                    Point plateOrigin = lookPanel.PointToClient(identityPlate.Parent.PointToScreen(identityPlate.Location));
                    var plateInSheet = new Rectangle(plateOrigin, identityPlate.Size);
                    if (lookClose.Bounds.IntersectsWith(plateInSheet))
                        throw new InvalidOperationException("Close overlaps the identity plate.");
                }
                foreach (Control child in lookPanel.Controls)
                {
                    var label = child as Label;
                    if (label != null && label.Visible && label.Bounds.IntersectsWith(lookClose.Bounds))
                        throw new InvalidOperationException("Close overlaps the look title.");
                }
                if (sheetScrim == null || !sheetScrim.Visible || sheetScrim.Bounds.IntersectsWith(studioBar.Bounds))
                    throw new InvalidOperationException("Compact look sheet scrim covers the session transport.");
                if (lookPanel.Bounds.IntersectsWith(studioBar.Bounds))
                    throw new InvalidOperationException("Compact look sheet covers the session transport.");
                lookClose.PerformClick();
                if (sheetOpen) throw new InvalidOperationException("Close did not dismiss the look sheet.");
                cases.Add("compact look sheet: Close sits inset from the corner, fits its caption, dismisses the sheet, and the transport stays outside the scrim");
            }
            finally
            {
                if (sheetOpen) ToggleSheet();
                ClientSize = backup;
                Navigate("Studio");
                LayoutShell();
            }

            Navigate("Avatars");
            LayoutShell();
            int narrow = 0;
            Action<Control> walk = null;
            walk = parent => {
                if (parent == null) return;
                foreach (Control child in parent.Controls)
                {
                    var card = child as PortraitCard;
                    if (card != null && card.Width < Ui.S(150)) narrow++;
                    walk(child);
                }
            };
            walk(right);
            if (narrow != 0)
                throw new InvalidOperationException(narrow + " face-source card(s) are narrower than a readable name.");
            cases.Add("face source: cards stay wide enough to tell similar names apart");

            Navigate("Voice");
            LayoutShell();
            bool sawGuidance = false;
            Action<Control> voices = null;
            voices = parent => {
                if (parent == null) return;
                foreach (Control child in parent.Controls)
                {
                    var label = child as Label;
                    if (label != null && label.Text != null && label.Text.IndexOf("headphones", StringComparison.OrdinalIgnoreCase) >= 0)
                    {
                        sawGuidance = true;
                        if (label.AutoEllipsis)
                            throw new InvalidOperationException("Voice tuning guidance is still forced to ellipsize.");
                        if (label.Parent != null && label.Bottom > label.Parent.ClientSize.Height)
                            throw new InvalidOperationException("Voice tuning guidance is clipped by its row.");
                    }
                    voices(child);
                }
            };
            voices(voiceTuningContent);
            cases.Add(sawGuidance
                ? "voice tuning: explanatory text wraps inside its row"
                : "voice tuning: explanatory-text check skipped because tuning controls were not built");

            Size voiceClient = ClientSize;
            try
            {
                ClientSize = new Size(Ui.S(900), Ui.S(700));
                Navigate("Voice");
                LayoutShell();
                if (!compactLayout)
                    cases.Add("compact voice sheet: Close inset skipped because the window is not compact");
                else
                {
                    if (!sheetOpen) ToggleSheet();
                    LayoutShell();
                    if (voiceTuning == null || !voiceTuning.Visible)
                        cases.Add("compact voice sheet: Close inset skipped because voice tuning is not shown");
                    else
                    {
                        RequireSheetDismissClear(voiceTuneClose, voiceTuning, "Voice");
                        voiceTuneClose.PerformClick();
                        if (sheetOpen) throw new InvalidOperationException("Close did not dismiss the voice sheet.");
                        cases.Add("compact voice sheet: Close sits inset from the corner and dismisses tuning");
                    }
                }
            }
            finally
            {
                if (sheetOpen) ToggleSheet();
                ClientSize = voiceClient;
                Navigate("Studio");
                LayoutShell();
            }
        }

        // The compact Close control used to stay at the sheet origin, where the
        // rounded corner clipped the caption. Dismissal alone did not catch it.
        private static void RequireSheetDismissClear(FluxButton close, Control host, string name)
        {
            if (close == null || !close.Visible || host == null || close.Parent != host)
                throw new InvalidOperationException(name + " sheet Close is not parented to the sheet.");
            var panel = host as PrismPanel;
            int radius = panel != null ? panel.Radius : Ui.S(10);
            int inset = Math.Max(Ui.S(12), radius + Ui.S(6));
            if (close.Left < inset || close.Top < inset || close.Right > host.ClientSize.Width - inset)
                throw new InvalidOperationException(name + " Close sits on the sheet edge at " + close.Bounds +
                    " inside " + host.ClientSize + " (inset " + inset + ").");
            int caption = TextRenderer.MeasureText(close.Text ?? "", close.Font,
                new Size(int.MaxValue, int.MaxValue),
                TextFormatFlags.NoPadding | TextFormatFlags.NoPrefix | TextFormatFlags.SingleLine).Width;
            if (caption + Ui.S(16) > close.ClientSize.Width)
                throw new InvalidOperationException(name + " Close caption does not fit the control (" +
                    caption.ToString(CultureInfo.InvariantCulture) + "px in " +
                    close.Width.ToString(CultureInfo.InvariantCulture) + "px).");
        }


        private void RequireStudioFooterChrome(string label)
        {
            foreach (Control control in new Control[] { lookButton, cameraSelect, cueDeckToggle, captureMetric,
                    transformMetric, outputButton, outputMenuButton, privacyCutControl, sessionButton })
            {
                if (control == null || !control.Visible) continue;
                if (!studioBar.ClientRectangle.Contains(control.Bounds))
                    throw new InvalidOperationException(label + ": footer control escapes its measured region: " + control.Bounds + ".");
                foreach (Control other in new Control[] { lookButton, cameraSelect, cueDeckToggle, captureMetric,
                        transformMetric, outputButton, outputMenuButton, privacyCutControl, sessionButton })
                {
                    if (other == null || ReferenceEquals(control, other) || !other.Visible) continue;
                    if (control.Bounds.IntersectsWith(other.Bounds))
                        throw new InvalidOperationException(label + ": footer controls overlap: " + control.Bounds + " vs " + other.Bounds + ".");
                }
            }
        }

        // Compact-threshold, repeated-resize and maximize/restore coverage for
        // the adaptive shell.  The loop deliberately crosses the production
        // width threshold in both directions with both optional Studio rows
        // visible; geometry assertions use the real footer controls rather
        // than screenshot coordinates.
        private async Task ValidateShellResizeStability(List<string> cases)
        {
            Size backupClient = ClientSize;
            FormWindowState backupState = WindowState;
            bool cuesBackup = directorCuesExpanded;
            bool voiceBackup = voiceStripShown;
            bool collapsedBackup = lookInspectorCollapsed;
            try
            {
                directorCuesExpanded = true;
                voiceStrip.SetPresentation(new VoiceStudioStrip.Presentation {
                    Status = "Voice converting", Model = "Deffy", InputAvailable = true, OutputAvailable = true,
                    InputDb = -18, OutputDb = -21, InputPeakDb = -7, OutputPeakDb = -9, LatencyMs = 84 });
                voiceStripShown = true;
                lookInspectorCollapsed = false;
                Navigate("Studio");

                int narrowWidth = Ui.S(992);
                int referenceWidth = Ui.S(1040);
                var sizes = new[] {
                    new Size(referenceWidth, Ui.S(700)),
                    new Size(narrowWidth, Ui.S(700)),
                    new Size(Ui.S(760), Ui.S(420)),
                    new Size(Ui.S(1280), Ui.S(720)),
                    new Size(Ui.S(1024), Ui.S(768)) };
                for (int cycle = 0; cycle < 3; cycle++)
                {
                    foreach (Size size in sizes)
                    {
                        if (WindowState != FormWindowState.Normal) WindowState = FormWindowState.Normal;
                        ClientSize = size;
                        LayoutShell();
                        await Task.Delay(20);
                        RequireStudioFooterChrome("resize cycle " + (cycle + 1) + " at " + size.Width + "×" + size.Height);
                        if (size.Width == narrowWidth && !compactLayout)
                            throw new InvalidOperationException("The shell did not enter compact layout below the production width threshold.");
                        if (size.Width == referenceWidth && compactLayout)
                            throw new InvalidOperationException("The shell incorrectly stayed compact above the production width threshold.");
                    }
                }
                cases.Add("shell sizing: repeated resize cycles cross the compact threshold in both directions with cues and voice visible without footer overlap or drift");

                WindowState = FormWindowState.Maximized;
                await Task.Delay(140);
                LayoutShell();
                if (WindowState != FormWindowState.Maximized)
                    throw new InvalidOperationException("The shell did not enter the maximized window state.");
                RequireStudioFooterChrome("maximized shell");
                if (!studioBar.Visible || studioBar.Width < Ui.S(900))
                    throw new InvalidOperationException("Maximized Studio footer did not expand with the shell: " + studioBar.Bounds + ".");
                WindowState = FormWindowState.Normal;
                await Task.Delay(140);
                ClientSize = new Size(Ui.S(1024), Ui.S(768));
                LayoutShell();
                RequireStudioFooterChrome("restored shell");
                if (compactLayout)
                    throw new InvalidOperationException("Restore after maximize incorrectly left a 1024×768 reference shell compact.");
                cases.Add("shell sizing: maximize expands the operator footer and restore returns a stable non-compact reference layout");
            }
            finally
            {
                if (WindowState != backupState) WindowState = FormWindowState.Normal;
                ClientSize = backupClient;
                directorCuesExpanded = cuesBackup;
                voiceStripShown = voiceBackup;
                lookInspectorCollapsed = collapsedBackup;
                UpdateDirectorCueToggle();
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


        private void ValidateMotionSettings(List<string> cases)
        {
            MotionMode prior = Motion.Mode;
            try
            {
                Motion.ApplyMode(MotionMode.Static);
                Navigate("Interface");
                var mode = right.Controls.OfType<FluxDropdown>().Single(box => box.AccessibleName == "Interface motion");
                PolishProof((string)mode.SelectedItem == "Static" && !right.Controls.OfType<FluxToggleRow>().Any(row => row.Text == "Reduce motion")
                    && right.Controls.OfType<FluxButton>().Any(x => x.Text == "Reset layout preferences"),
                    "Interface uses one motion selector and retains layout reset", cases);
            }
            finally
            {
                Motion.ApplyMode(prior);
                Navigate("Studio");
                LayoutShell();
            }
        }

        private void ValidateLookInspector(List<string> cases)
        {
            string query = refinementSearch, filter = refinementFilter;
            bool customize = makeupCustomizeOpen;
            var before = Profiles.Format(geometry);
            try
            {
                refinementSearch = "iris";
                refinementFilter = "modified";
                makeupCustomizeOpen = true;
                Navigate("Makeup");
                if (!DescendantControls<PrecisionControl>(right).Any() ||
                    !DescendantControls<FluxToggle>(right).Any(t => t.AccessibleName == "Identity Swap"))
                    throw new InvalidOperationException("Refinement filters hid makeup controls.");
                Navigate("HYBRATRIX");
                var controls = DescendantControls<PrecisionControl>(right)
                    .Where(c => HybratrixAxes.Contains(c.ParameterKey)).ToArray();
                if (controls.Length != HybratrixAxes.Length)
                    throw new InvalidOperationException("Lighting is missing a control.");
                foreach (var control in controls)
                {
                    var track = control.Controls.OfType<FluxSlider>().Single();
                    var editorBox = control.Controls.OfType<FluxTextBox>().Single();
                    foreach (int width in new[] { 320, 620, 380 })
                    {
                        control.Width = Ui.S(width);
                        control.PerformLayout();
                        if (!control.ClientRectangle.Contains(track.Bounds) || track.Bounds.IntersectsWith(editorBox.Bounds) ||
                            (width < 450 ? track.Top < editorBox.Bottom : track.Right >= editorBox.Left))
                            throw new InvalidOperationException("Lighting rail did not reflow at width " + width + ".");
                    }
                }
                if (Profiles.Format(geometry) != before)
                    throw new InvalidOperationException("Inspector navigation or reflow changed appearance.");
                cases.Add("Edit look: makeup isolated from refinement filters, five lighting rails reflow without changing values");
            }
            finally
            {
                refinementSearch = query;
                refinementFilter = filter;
                makeupCustomizeOpen = customize;
                Navigate("Studio");
            }
        }

        // Minimum-height editing relies on the production FluxScrollView rather
        // than clipping the parameter surface.  Drive that same scroll owner:
        // the first parameter grid must be able to reach the top, and maximum
        // scroll must expose the end of the content extent.
        private void ValidateCompactEditorScroll(List<string> cases)
        {
            Size backup = ClientSize;
            try
            {
                ClientSize = new Size(Ui.S(760), Ui.S(420));
                Navigate("Refinement");
                LayoutShell();
                if (!compactLayout) throw new InvalidOperationException("760×420 refinement validation did not enter the compact shell.");
                if (rightScroll == null || rightScroll.Content == null)
                    throw new InvalidOperationException("Compact refinement does not use the production inspector scroll view.");
                rightScroll.FitContent();
                if (rightScroll.Content.Height <= rightScroll.Height)
                    throw new InvalidOperationException("Compact refinement unexpectedly fits without overflow; scroll reachability was not exercised.");
                var grid = right.Controls.OfType<Panel>().FirstOrDefault(c => string.Equals(c.Tag as string, "param_grid", StringComparison.Ordinal));
                if (grid == null) throw new InvalidOperationException("Compact refinement did not build its parameter grid.");
                int initialViewportTop = rightScroll.Content.Top + grid.Top;
                rightScroll.ScrollTo(Math.Max(0, grid.Top - Ui.S(8)));
                int scrolledViewportTop = rightScroll.Content.Top + grid.Top;
                if (scrolledViewportTop >= initialViewportTop || scrolledViewportTop < -Ui.S(2) || scrolledViewportTop > Ui.S(24))
                    throw new InvalidOperationException("Compact refinement scroll did not bring the first parameter grid to the viewport top (initial " +
                        initialViewportTop + ", scrolled " + scrolledViewportTop + ").");
                rightScroll.ScrollTo(int.MaxValue);
                int expectedMax = Math.Max(0, rightScroll.Content.Height - rightScroll.Height + 8);
                if (rightScroll.Content.Top != -expectedMax)
                    throw new InvalidOperationException("Compact refinement scroll cannot reach the bottom extent (top " + rightScroll.Content.Top +
                        ", expected " + (-expectedMax) + ").");
                cases.Add("compact refinement editor: production scrolling reaches the first parameter grid and the bottom content extent at the supported minimum");
            }
            finally
            {
                rightScroll.ResetScroll();
                ClientSize = backup;
                Navigate("Studio");
                LayoutShell();
            }
        }

        // Lightweight deterministic harness: no camera, engine, GPU or replay
        // fixtures.  Validates the complete refinement-authoring state machine
        // in seconds on any machine.
        private void ValidateBrandCaptionHitTest(List<string> cases)
        {
            // Check the real child HWND, its header container and the form,
            // rather than only testing the caption geometry helper.
            RefreshChromeHooks();
            Point[] points = {
                new Point(Ui.S(22), brandMark.Height / 2),
                new Point(brandMark.Width - Ui.S(10), brandMark.Height / 2)
            };
            foreach (Point point in points)
            {
                IntPtr packed = MouseLParam(brandMark.PointToScreen(point));
                if (SendMessage(brandMark.Handle, WmNcHitTest, IntPtr.Zero, packed).ToInt64() != -1 ||
                    SendMessage(header.Handle, WmNcHitTest, IntPtr.Zero, packed).ToInt64() != -1 ||
                    SendMessage(Handle, WmNcHitTest, IntPtr.Zero, packed).ToInt64() != HtCaption)
                    throw new InvalidOperationException("Brand caption hit-test did not reach the native window frame.");
            }
            foreach (Control control in new Control[] { destinationTabs, searchButton, helpButton, settingsButton, captionButtons })
            {
                if (!control.Visible || !control.IsHandleCreated) continue;
                IntPtr packed = MouseLParam(control.PointToScreen(new Point(control.Width / 2, control.Height / 2)));
                if (SendMessage(control.Handle, WmNcHitTest, IntPtr.Zero, packed).ToInt64() != HtClient)
                    throw new InvalidOperationException("Header interactive control lost client hit-testing: " + control.AccessibleName);
            }
            cases.Add("brand caption: logo and wordmark pass native caption hit-tests through the header; navigation and window controls retain client input");
        }

        [System.Runtime.InteropServices.DllImport("user32.dll", EntryPoint="GetWindow")]
        private static extern IntPtr ProbeWindowOwner(IntPtr hwnd, uint relation);

        private async Task ValidatePaletteLifetime(List<string> cases, string result)
        {
            var priorMode = Motion.Mode;
            Motion.ApplyMode(MotionMode.Living);
            int dispatched = 0;
            string trace = result + ".modal";
            for (int cycle = 0; cycle < 100; cycle++)
            {
                int kind = cycle % 5, previous = dispatched, dismissed = 0;
                Exception error = null;
                using (var menu = new PaletteSurface(new List<PaletteCommand> {
                    new PaletteCommand { Group="Test", Title="Selection", Detail="Fixture", Enabled=kind!=3, Action=()=>dispatched++ }
                }, this))
                {
                    menu.Shown += delegate {
                        var tip = FluxTipBubble.ShowBeside(menu, "Test");
                        menu.InstructionTip = tip;
                        tip.Dismissed += ()=>dismissed++;
                        menu.BeginInvoke(new Action(delegate {
                            try {
                                File.AppendAllText(trace, cycle + " modal=" + menu.Modal + " managed=" + (menu.Owner == this && tip.Owner == menu)
                                    + " native=" + (ProbeWindowOwner(tip.Handle,4)==menu.Handle && ProbeWindowOwner(menu.Handle,4)==Handle)
                                    + " portalOwned=" + (Owner!=null) + " parent=" + (Parent!=null) + " fading=" + tip.FadeOutInProgress + Environment.NewLine);
                                if (kind==4) menu.SearchBox.Text="unmatched";
                                menu.TestInput(kind);
                                if (kind>=3 && !menu.IsDisposed && menu.Visible) menu.TestInput(2);
                                File.AppendAllText(trace, "closed disposed="+tip.IsDisposed+" fading="+tip.FadeOutInProgress+Environment.NewLine);
                            } catch(Exception ex) { error=ex; menu.Close(); }
                        }));
                    };
                    menu.ShowDialog(this);
                }
                if(error!=null) throw new InvalidOperationException("Modal cycle " + cycle, error);
                await Task.Delay(10);
                if (dispatched!=previous+(kind<2 ? 1:0) || dismissed!=1)
                    throw new InvalidOperationException("Modal callback counts at " + cycle + " = " + dispatched + "/" + dismissed);
            }
            var quiesceClock = Stopwatch.StartNew();
            while (true)
            {
                bool orphansRemain = false;
                foreach(Form form in Application.OpenForms)
                    if(form is ClosingSurface || form is FluxTipBubble || form is PaletteSurface) { orphansRemain = true; break; }
                if (!orphansRemain) break;
                if (quiesceClock.ElapsedMilliseconds >= 10000) throw new InvalidOperationException("Orphan overlay");
                await Task.Delay(100);
            }
            int completed = 0;
            using (var timerTip = FluxTipBubble.ShowBeside(this, "Timed completion"))
            {
                timerTip.Dismissed += () => completed++;
                timerTip.AdvanceTo(9900);
                if (timerTip.FadeOutInProgress || completed != 0) throw new InvalidOperationException("Early tip expiry");
                timerTip.AdvanceTo(10000);
                timerTip.AdvanceTo(11000);
                if (!timerTip.FadeOutInProgress || completed != 0 || Math.Abs(timerTip.Opacity - .5) > .02)
                    throw new InvalidOperationException("Incorrect fade envelope");
                timerTip.AdvanceTo(12000);
                if (completed != 1 || !timerTip.IsDisposed) throw new InvalidOperationException("Incomplete timed dismissal");
            }
            using (var retired = FluxTipBubble.ShowBeside(this, "Replaced during expiry"))
            {
                retired.Dismissed += () => completed++;
                retired.AdvanceTo(11000);
                retired.Close();
                if (completed != 1) throw new InvalidOperationException("Replacement counted as completion");
            }
            using (var unsafeTip = FluxTipBubble.ShowBeside(this, "Invalid transfer"))
            {
                unsafeTip.Dismissed += () => completed++;
                unsafeTip.FadeOutAndCloseDetached(unsafeTip);
                if (completed != 2 || !unsafeTip.IsDisposed) throw new InvalidOperationException("Self transfer did not retire");
            }
            if (Environment.GetEnvironmentVariable("FLUXFORM_VALIDATE_TIP_CLOCK") == "1")
            {
                using (var wall = FluxTipBubble.ShowBeside(this, "Reading time"))
                {
                    var elapsed = Stopwatch.StartNew();
                    wall.Dismissed += () => completed++;
                    while (!wall.IsDisposed && elapsed.ElapsedMilliseconds < 15000) await Task.Delay(40);
                    if (!wall.IsDisposed || completed != 3 || elapsed.ElapsedMilliseconds < 11950)
                        throw new InvalidOperationException("Wall clock expiration interrupted or pointer hovering");
                    cases.Add("Living wall clock expiry in " + elapsed.ElapsedMilliseconds + " ms");
                }
            }
            using (var doc = new FluxTextWindow("Wheel test", string.Join(Environment.NewLine, Enumerable.Range(1,300))))
            {
                doc.Size = new Size(440,300);
                var copy = doc.AddAction("Copy", delegate {});
                doc.Show(this);
                copy.Focus();
                var view = (FluxInputWell)doc.Content.Parent;
                Func<long> first = () => SendMessage(doc.Content.Handle, 0xCE, IntPtr.Zero, IntPtr.Zero).ToInt64();
                view.ScrollDocument(-60);
                if (first()!=0) throw new InvalidOperationException("Partial wheel moved too early");
                view.ScrollDocument(-60);
                if (SystemInformation.MouseWheelScrollLines != 0 && first() <= 0) throw new InvalidOperationException("Wheel did not scroll");
                view.ScrollDocument(120);
                if (first()!=0) throw new InvalidOperationException("Wheel failed to return");
                doc.Close();
            }
            cases.Add("Wheel accumulates partial deltas with Copy focused. Timed tips complete once, replacement remains unseen and unsafe ownership retires");
            Motion.ApplyMode(priorMode);
            cases.Add("100 real modal cycles including mouse, keyboard, disabled and empty rows");
        }

        private async Task ValidateSearchRendering(string folder, List<string> cases)
        {
            Directory.CreateDirectory(folder);
            foreach (bool ids in new[] { true, false })
            {
                Navigate(ids ? "Identities" : "Refinement");
                await Task.Delay(600);
                var box = ids ? wardrobeSearch : DescendantControls<FluxTextBox>(right).First(t => t.AccessibleName == "Search parameters");
                var target = ids ? wardrobeMain.Controls["wardrobeSearchIcon"] : box.Parent;
                string prefix = Path.Combine(folder, ids ? "identities" : "parameters");
                int layouts = 0, invalid = 0, paints = 0, created = 0;
                target.Layout += delegate { layouts++; };
                target.Invalidated += delegate { invalid++; };
                target.Paint += delegate { paints++; };
                box.HandleCreated += delegate { created++; };
                var initial = box.Handle;
                CaptureHandle(Handle, prefix + "-context.png");
                var clock = Stopwatch.StartNew();
                int frames = 0;
                while (clock.ElapsedMilliseconds < 30000)
                {
                    CaptureHandle(target.Handle, prefix + "-" + frames++ + ".png");
                    await Task.Delay(100);
                }
                cases.Add(prefix + " idle ms=" + clock.ElapsedMilliseconds + " frames=" + frames + " layouts=" + layouts +
                    " invalidations=" + invalid + " paints including capture=" + paints + " handle recreations=" + created);
                box.Focus();
                box.Text = "e"; box.Text = "ey"; box.Text = "eye"; box.Select(1,1);
                await Task.Delay(650);
                if (box.IsDisposed || initial != box.Handle || box.SelectionStart != 1 || box.SelectionLength != 1 || created != 0)
                    throw new InvalidOperationException("Filter lost the native edit or selection: " + prefix);
                CaptureHandle(Handle, prefix + "-selection.png");
                box.Clear();
                await Task.Delay(500);
            }
            Navigate("Studio");
        }

        private void ValidateFavoritePin(List<string> cases, string result)
        {
            var oldLayout = symmetrixPinLayout;
            var oldPref = symmetrixPinsPreference;
            bool hadPref = symmetrixPinsPreferencePresent, all = refinementAllOpen;
            string priorFilter = refinementFilter, priorSearch = refinementSearch;
            string why;
            var parameters = Registry.Params.Where(p => SymmetrixPinCatalog.EligibleParameter(p, out why)).Take(8).ToArray();
            var p0 = Registry.Get("jaw_width");
            string id = SymmetrixPinCatalog.RegistryPin(p0.Id);
            bool existed = favoriteParams.Contains(p0.Id);
            try
            {
                symmetrixPinLayout = SymmetrixPinCatalog.LoadLayout("", true);
                string error;
                if (!CommitSymmetrixPinLayout(new string[0], out error)) throw new InvalidOperationException(error);
                favoriteParams.Add(p0.Id);
                refinementFilter = "favorites"; refinementSearch = p0.Id; refinementAllOpen = true;
                Navigate("Refinement");
                var add = DescendantControls<FluxButton>(right).FirstOrDefault(x => x.Text == "Add to pins");
                if (add == null || SymmetrixPins().Pins.Count() != 0) throw new InvalidOperationException("Favorite pin action absent or auto-pinned");
                add.PerformClick();
                AddSymmetrixPin(id, add);
                if (SymmetrixPins().Pins.Count() != 1 || SymmetrixPins().Pins[0] != id || add.Enabled)
                    throw new InvalidOperationException("Pin did not append exactly once");
                favoriteParams.Remove(p0.Id);
                if (!SymmetrixPins().Pins.Contains(id)) throw new InvalidOperationException("Unstar removed pin");
                foreach (var p in parameters)
                {
                    if (SymmetrixPins().Pins.Count() == 6) break;
                    AddSymmetrixPin(SymmetrixPinCatalog.RegistryPin(p.Id), add);
                }
                var six = SymmetrixPins().Pins.ToArray();
                if (six.Length != 6 || six[0] != id) throw new InvalidOperationException("Pin order changed");
                CaptureHandle(Handle, result + ".pinned.png");
                var candidate = parameters.Select(p => SymmetrixPinCatalog.RegistryPin(p.Id)).First(key => !six.Contains(key));
                AddSymmetrixPin(candidate, right);
                var chooser = Application.OpenForms.Cast<Form>().FirstOrDefault(f => f is PaletteSurface);
                if (chooser != null || !six.SequenceEqual(SymmetrixPins().Pins)) throw new InvalidOperationException("Silent pin replacement");
                if (activeReplacement != null) activeReplacement.Close();
                AddSymmetrixPin(candidate, right);
                if (activeReplacement == null) throw new InvalidOperationException("Pin chooser missing");
                activeReplacement.Items[2].PerformClick();
                if (activeReplacement != null) activeReplacement.Close();
                six[2] = candidate;
                if (!six.SequenceEqual(SymmetrixPins().Pins)) throw new InvalidOperationException("Wrong pin replaced");
                cases.Add("Favorites plus search, no auto-pin, append, deduplication, independent unstar, six-slot cancellation and chosen replacement");
            }
            finally
            {
                if (existed) favoriteParams.Add(p0.Id); else favoriteParams.Remove(p0.Id);
                symmetrixPinLayout = oldLayout; symmetrixPinsPreference = oldPref; symmetrixPinsPreferencePresent = hadPref;
                refinementFilter = priorFilter; refinementSearch = priorSearch; refinementAllOpen = all;
                Navigate("Studio"); RebuildSymmetrixQuickPins();
            }
        }

        private async Task AuthoringTest(string result)
        {
            try
            {
                var cases = new List<string>();
                await Task.Delay(50);
                ValidateBrandCaptionHitTest(cases);
                await ValidatePaletteLifetime(cases, result);
                if (Environment.GetEnvironmentVariable("FLUXFORM_SEARCH_EVIDENCE") == "1")
                    await ValidateSearchRendering(result + ".frames", cases);
                ValidateFavoritePin(cases, result);
                foreach (Font font in new[] { Ui.Heading, Ui.Section, Ui.Tab, Ui.TabStrong, Ui.Subhead, Ui.DialogTitle,
                        Prism.Display, Prism.Title, Prism.Tab, Prism.TabStrong })
                    if (string.Equals(font.FontFamily.Name, "Creature Display", StringComparison.Ordinal))
                        throw new InvalidOperationException("Non-brand display typography incorrectly resolved to Creature Display: " + font.FontFamily.Name + ".");
                foreach (Font font in new[] { Prism.Wordmark, Prism.WordmarkSub })
                    if (!string.Equals(font.FontFamily.Name, "Creature Display", StringComparison.Ordinal))
                        throw new InvalidOperationException("Official wordmark typography did not resolve to Creature Display: " + font.FontFamily.Name + ".");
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
                    Size measured = TextRenderer.MeasureText(graphics, "FLUXFORM", Prism.Wordmark);
                    if (measured.Width <= 0 || measured.Height <= 0)
                        throw new InvalidOperationException("Creature Display GDI measurement returned an empty extent.");
                    TextRenderer.DrawText(graphics, "FLUXFORM", Prism.Wordmark, new Rectangle(0, 0, bitmap.Width, bitmap.Height),
                        Ui.Spectral, TextFormatFlags.NoPrefix);
                }
                cases.Add("brand typography boundary: Creature Display resolves only in the official wordmark; navigation, titles, body, controls and mono use legible UI fonts");
                ValidateMotionModeCompletion(cases);
                ValidatePolishMotion(cases);
                await ValidatePolishInputs(cases);
                ValidateAccessibilityContrast(cases);
                ValidateChromaticBrand(cases);
                ValidateNoticeOverlay(cases);
                await ValidateShellResizeStability(cases);
                Navigate("Capture");
                var captureCards = workspaceContent.Controls.OfType<SummaryCard>().ToArray();
                int cardRepaints = 0;
                foreach (var card in captureCards) card.Invalidated += delegate { cardRepaints++; };
                for (int refresh = 0; refresh < 20; refresh++) RenderWorkspaceSurface("Capture");
                if (captureCards.Length != 4 || cardRepaints != 0 ||
                    !captureCards.SequenceEqual(workspaceContent.Controls.OfType<SummaryCard>()))
                    throw new InvalidOperationException("Capture refresh replaced or invalidated stable cards.");
                string originalGpu = gpu;
                try
                {
                    gpu += " probe";
                    RenderWorkspaceSurface("Capture");
                    if (!discoverySummary.AccessibleDescription.EndsWith(" probe") || discoverySummary != captureCards[3])
                        throw new InvalidOperationException("Camera discovery failed to update in place.");
                }
                finally { gpu = originalGpu; Navigate("Studio"); }
                cases.Add("Camera summary keeps all four cards stable through 20 refreshes and updates discovery in place");
                Navigate("About");
                var summary = runtimeSummary;
                for (int refresh = 0; refresh < 20; refresh++) RenderWorkspaceSurface("Settings");
                if (summary.IsDisposed || summary != runtimeSummary || right.Controls.Cast<Control>().Any(c => c.Text == "Workspace" || c.Text == "deffy.me" || c.Text == "About FLUXFORM"))
                    throw new InvalidOperationException("About refresh or cleanup failed.");
                Navigate("Help");
                if (!summary.IsDisposed || !right.Controls.OfType<FluxButton>().Any(b => b.Text == "Replay first-run guide") ||
                    right.Controls.OfType<FluxButton>().Count(b => b.Text == "deffy.me" && b.Icon == FluxIcon.External) != 1)
                    throw new InvalidOperationException("Help actions missing.");
                cases.Add("About summaries stable over 20 refreshes, guide and creator link on Help");
                Navigate("Output");
                var mirrorRow = right.Controls.OfType<FluxPanel>().Single(row =>
                    row.Controls.OfType<FluxToggle>().Any(toggle => toggle.AccessibleName == "Mirror Studio preview"));
                using (var frame = new Bitmap(mirrorRow.Width, mirrorRow.Height))
                {
                    for (int pass = 0; pass < 12; pass++)
                    {
                        mirrorRow.Refresh();
                        mirrorRow.DrawToBitmap(frame, mirrorRow.ClientRectangle);
                        for (int x = 0; x < frame.Width; x++)
                            if (frame.GetPixel(x, frame.Height - 1).ToArgb() != Ui.StructureSoft.ToArgb())
                                throw new InvalidOperationException("Mirror preview divider lost pixels during repaint.");
                    }
                }
                Navigate("Studio");
                cases.Add("Mirror Studio preview divider stays solid across 12 buffered row repaints");
                ValidateSplitCompareAuthoring(cases);
                ValidateSymmetrixSectionTransitions(cases);
                ValidateVoiceLoadProgress(cases);
                ValidateTooltipPresentation(cases);
                ValidateVoiceTuningScrollPersistence(cases);
                ValidateFirstRunSetupLaunch(cases);
                ValidateRefinementAuthoring(cases);
                ValidateCompactEditorScroll(cases);
                ValidateLookInspector(cases);
                ValidateMotionSettings(cases);
                ValidateDirectorAuthoring(cases);
                ValidateTempoAuthoring(cases);
                ValidateTransformPaceAuthoring(cases);
                ValidateCameraTips(cases);
                ValidateVoiceModelLibrary(cases);
                ValidateIdentityBasePortrait(cases);
                ValidateGenesisIdentities(cases);
                ValidateObsidianComposition(cases);
                ValidateCleanOutputBounds(cases);
                ValidateRenderStudioExposure(cases);
                ValidateProgramOutputSinkAuthoring(cases);
                ValidateVirtualCameraTransport(cases);
                ValidateUpdateLogic();
                cases.Add("update metadata: semantic version ordering and acquisition-manifest component accounting");
                ValidateVirtualCameraComposition(cases);
                ValidateHoldReasons(cases);
                ValidateRigAndSyncAuthoring(cases);
                ValidateRenderProgress(cases);
                await ValidateWardrobeSearch(cases);
                // Registry invariants that anchor the authoring surface.
                if (Registry.Params.Length != 166)
                    throw new InvalidOperationException("Registry holds " + Registry.Params.Length + " parameters, expected 166.");
                foreach (string id in new[] { "neotrix_enabled", "refinement_enabled", "midline_enabled",
                        "oculatrix_enabled", "philtrix_enabled", "liptrix_enabled", "crease_enabled", "gpen_enabled" })
                {
                    ParamDef switchDef;
                    if (!Registry.TryGet(id, out switchDef) || switchDef.Type != "bool" ||
                        !object.Equals(switchDef.Neutral, true))
                        throw new InvalidOperationException("Execution switch " + id + " missing or not a true-neutral bool.");
                }
                cases.Add("registry: 166 parameters, all 8 execution switches true-neutral bools");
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

        private void ValidateRenderProgress(List<string> cases)
        {
            const string id = "authoring-render";
            var job = new Dictionary<string, object> { { "id", id }, { "state", "running" },
                { "committed", 274 }, { "total_frames", 720 } };
            MotionMode prior = Motion.Mode;
            try
            {
                renderLive[id] = Tuple.Create(360L, 720L);
                if (RenderFrameSummary(job) != "50% · 360 of 720 frames saved")
                    throw new InvalidOperationException("An active export did not show its latest frame count.");
                job["state"] = "paused";
                if (RenderFrameSummary(job) != "38% · 274 of 720 frames saved")
                    throw new InvalidOperationException("A paused export used a stale heartbeat.");
                job["total_frames"] = 0;
                if (RenderFrameSummary(job) != "274 saved frames")
                    throw new InvalidOperationException("An unknown frame total invented a percentage.");
                cases.Add("Render progress follows live counts, persisted paused counts and unknown totals");
                Motion.ApplyMode(MotionMode.Living);
                using (var bar = new RenderProgressBar())
                {
                    bar.Running(true);
                    if (bar.Pulsing) throw new InvalidOperationException("Determinate render progress animates.");
                    bar.Indeterminate = true;
                    if (!bar.Pulsing) throw new InvalidOperationException("Indeterminate progress lost its animation.");
                    bar.Visible = false;
                    if (bar.Pulsing) throw new InvalidOperationException("Hidden progress is still animating.");
                    bar.Visible = true;
                    if (!bar.Pulsing) throw new InvalidOperationException("Revealed progress did not resume.");
                    bar.Indeterminate = false;
                    if (bar.Pulsing) throw new InvalidOperationException("Known progress kept its animation timer.");
                    Motion.ApplyMode(MotionMode.Static);
                    bar.Indeterminate = true;
                    if (bar.Pulsing) throw new InvalidOperationException("Static mode started a progress timer.");
                }
                cases.Add("Render progress animates only for visible indeterminate work with motion enabled");
            }
            finally { renderLive.Remove(id); Motion.ApplyMode(prior); }
        }

        private async Task ValidateWardrobeSearch(List<string> cases)
        {
            string prior = testPrefsFile;
            string probe = Path.Combine(Path.GetTempPath(), "portal-favorites-" + Guid.NewGuid().ToString("N") + ".xml");
            testPrefsFile = probe;
            try
            {
                BrowseWardrobe(null, false);
                var lyra = wardrobeEntries.Single(x => x.Valid && x.Record.Name == "LYRA");
                identitySort = "name";
                favoriteIdentities.Clear();
                ToggleIdentityFavorite(lyra);
                favoriteIdentities.Clear();
                identitySort = "modified";
                RestorePreferences();
                if (!IsFavoriteIdentity(lyra.Record) || identitySort != "name")
                    throw new InvalidOperationException("Favorites and sorting failed to survive a preferences reload.");
                wardrobeFavorites.PerformClick();
                if (wardrobeEntries.Count != 1 || !wardrobeCards[0].Favorite || wardrobeEntries[0].Path != lyra.Path)
                    throw new InvalidOperationException("Favorite filter did not isolate the starred card.");
                cases.Add("Favorites and sorting survive preference reload and filter the identity library");
                wardrobeSearch.Text = "missing-identity-xyz";
                await Until(() => identitySearch == "missing-identity-xyz", 5000, "wardrobe search debounce");
                if (wardrobeEntries.Count != 0 || wardrobePrimary.Text != "Show all identities")
                    throw new InvalidOperationException("Filtered empty state did not offer to restore the wardrobe.");
                var priorIdentity = activeIdentity;
                string priorAvatar = avatar;
                using (var palette = (PaletteSurface)BuildCommandPaletteForm())
                {
                    palette.Show(this);
                    palette.Entrance.Complete();
                    palette.SearchBox.Text = "width jaw";
                    string match = palette.SelectedTitle;
                    if (match == null || match.IndexOf("jaw", StringComparison.OrdinalIgnoreCase) < 0)
                        throw new InvalidOperationException("Multi-word palette search did not find Jaw width.");
                    palette.SearchBox.Text = "jaw_width";
                    if (palette.SelectedTitle != match)
                        throw new InvalidOperationException("Technical ID did not select the same Jaw width control.");
                    palette.SearchBox.Text = "missing-identity-xyz";
                    if (palette.MatchCount != 0 || palette.SelectedTitle != null)
                        throw new InvalidOperationException("Empty command search retained an active result.");
                    palette.SearchBox.Text = "lyra";
                    if (palette.SelectedTitle != "LYRA")
                        throw new InvalidOperationException("Exact identity name lost ranking to another command.");
                    palette.TestInput(1);
                }
                await Until(() => wardrobeSelectedPath == lyra.Path, 5000, "palette wardrobe selection");
                if (destination != DestIdentities || wardrobeSelectedPath != lyra.Path ||
                    wardrobeFavoritesOnly || wardrobeSearch.Text != "" || wardrobeEntries.Count < 4 ||
                    activeIdentity != priorIdentity || avatar != priorAvatar)
                    throw new InvalidOperationException("Palette browse changed the live identity or left stale filters.");
                cases.Add("Command search matches words and parameter IDs and opens a wardrobe card without changing the active look");
                wardrobeFavorites.PerformClick();
                ToggleIdentityFavorite(lyra);
                await Until(() => wardrobeEntries.Count == 0, 5000, "favorite removal");
                if (wardrobeEntries.Count != 0 || wardrobeEmpty == null || wardrobePrimary.Text != "Show all identities")
                    throw new InvalidOperationException("Removing the last favorite did not offer a way back.");
                wardrobePrimary.PerformClick();
                if (wardrobeFavoritesOnly || wardrobeEntries.Count < 4)
                    throw new InvalidOperationException("Show all identities did not restore the wardrobe.");
                Navigate(DestStudio);
                RefreshSessionPresentation();
                if (standbyActions.Controls.Count > 0 && preview.Visible && !standbyActions.Visible)
                    throw new InvalidOperationException("Returning from the wardrobe hid the standby actions.");
                cases.Add("Removing the last favorite offers a working reset and returning to Studio restores its actions");
            }
            finally
            {
                testPrefsFile = prior;
                File.Delete(probe);
                File.Delete(probe + ".bak");
            }
        }

        // In-process proofs for the camera-rig snapshot shape and the sync
        // starting-point arithmetic.  The rig round trip stays in memory — the
        // consumer portable tree is never written by harnesses — because the
        // failure-prone surface is JSON type fidelity, not file IO.
        private void ValidateRigAndSyncAuthoring(List<string> cases)
        {
            var snapshot = new Dictionary<string, object> {
                { "exposure", new Dictionary<string, object> { { "value", 47 }, { "flags", 2 } } },
                { "focus", new Dictionary<string, object> { { "value", 120 }, { "flags", 1 } } } };
            var copy = CloneJson(snapshot);
            if (Convert.ToInt64(((Dictionary<string, object>)copy["exposure"])["value"], CultureInfo.InvariantCulture) != 47 ||
                Convert.ToInt64(((Dictionary<string, object>)copy["focus"])["flags"], CultureInfo.InvariantCulture) != 1)
                throw new InvalidOperationException("Camera rig snapshot did not survive the JSON round trip.");
            ((Dictionary<string, object>)((Dictionary<string, object>)snapshot["exposure"]))["value"] = 99;
            if (Convert.ToInt64(((Dictionary<string, object>)copy["exposure"])["value"], CultureInfo.InvariantCulture) != 47)
                throw new InvalidOperationException("Camera rig snapshot copy is not independent of the captured original.");
            cases.Add("camera rig snapshot: JSON round trip preserves driver values and flags, copies are independent");

            if (VoiceSuggestedVideoDelayMs(320.0, 0) != 320)
                throw new InvalidOperationException("Sync suggestion did not map voice latency onto video delay.");
            if (VoiceSuggestedVideoDelayMs(320.0, 150.0) != 470)
                throw new InvalidOperationException("Sync suggestion did not include the operator's voice delay.");
            if (VoiceSuggestedVideoDelayMs(6400.0, 0) != 5000 || VoiceSuggestedVideoDelayMs(-50.0, 0) != 0)
                throw new InvalidOperationException("Sync suggestion escapes the video-delay range.");
            cases.Add("sync starting point: video delay = voice latency + voice delay, clamped to the control range");
        }

        // Portrait cards must keep a face-shaped window, a short voice studio must
        // keep a usable level history, and acoustic preset captions must fit.
        private void ValidateObsidianComposition(List<string> cases)
        {
            Size previous = ClientSize;
            try
            {
                ClientSize = new Size(1280, 720);
                Navigate("Identities");
                LayoutShell();
                if (wardrobeCards.Count >= 4)
                {
                    int minAspect = 1000;
                    int columns = 1;
                    for (int i = 1; i < wardrobeCards.Count; i++)
                    {
                        if (wardrobeCards[i].Top != wardrobeCards[0].Top) break;
                        columns++;
                    }
                    int orphan = wardrobeCards.Count % columns;
                    foreach (var card in wardrobeCards)
                    {
                        if (card.Width <= 0) throw new InvalidOperationException("Identity card has no width.");
                        int aspect = card.Height * 1000 / card.Width;
                        if (aspect < minAspect) minAspect = aspect;
                    }
                    if (minAspect < 820)
                        throw new InvalidOperationException("Identity cards at 1280×720 collapsed to aspect " +
                            (minAspect / 1000.0).ToString("0.00", CultureInfo.InvariantCulture) + ".");
                    if (orphan != 0 && wardrobeCards.Count <= 6)
                        throw new InvalidOperationException("Small identity collection left an orphan row at 1280×720 (" +
                            columns + " columns, " + wardrobeCards.Count + " cards).");
                    cases.Add("identity gallery: 1280×720 keeps a face-shaped card and a balanced small collection");
                }
                else cases.Add("identity gallery: compact aspect check skipped because fewer than four identities are present");

                ClientSize = new Size(1920, 1080);
                Navigate("Identities");
                LayoutShell();
                if (wardrobeCards.Count == 4)
                {
                    int columns = 1;
                    for (int i = 1; i < wardrobeCards.Count; i++)
                    {
                        if (wardrobeCards[i].Top != wardrobeCards[0].Top) break;
                        columns++;
                    }
                    if (columns == 3)
                        throw new InvalidOperationException("Four identities still lay out as three-plus-one at 1920×1080.");
                    cases.Add("identity gallery: four identities at 1920×1080 do not use a three-plus-one row");
                }

                ClientSize = new Size(1280, 720);
                Navigate("Voice");
                LayoutShell();
                Action validateVoiceHeader = () => {
                    if (voiceTitle.Left < Ui.S(18) || voiceTitle.Top < Ui.S(8) ||
                        voiceTitle.Left != voiceSubtitle.Left || voiceSubtitle.Top - voiceTitle.Bottom < Ui.S(2) ||
                        voiceSubtitle.Height < WrappedTextHeight(voiceSubtitle.Text, voiceSubtitle.Font, voiceSubtitle.Width, 0) ||
                        voiceHeader.Height - Math.Max(voiceSubtitle.Bottom, voiceChip.Bottom) < Ui.S(8) ||
                        !voiceHeader.ClientRectangle.Contains(voiceTitle.Bounds) || !voiceHeader.ClientRectangle.Contains(voiceSubtitle.Bounds) ||
                        !voiceHeader.ClientRectangle.Contains(voiceChip.Bounds) ||
                        voiceChip.Bounds.IntersectsWith(voiceTitle.Bounds) || voiceChip.Bounds.IntersectsWith(voiceSubtitle.Bounds))
                        throw new InvalidOperationException("Voice studio header has clipped or overlapping content or insufficient inset padding.");
                };
                validateVoiceHeader();
                Size voiceStudioSize = voiceStudio.Size;
                try
                {
                    voiceStudio.Size = new Size(Ui.S(520), voiceStudio.Height);
                    LayoutVoiceStudio();
                    validateVoiceHeader();
                    if (voiceChip.Top <= voiceSubtitle.Bottom)
                        throw new InvalidOperationException("Narrow Voice studio header did not stack status below the subtitle.");
                }
                finally { voiceStudio.Size = voiceStudioSize; LayoutShell(); }
                cases.Add("voice studio header: measured title and subtitle retain consistent padding, with status clear of text at wide and stacked widths");
                if (voiceHistory != null && voiceHistory.Visible && voiceSetup != null && !voiceSetup.Visible)
                {
                    if (voiceHistory.Height < 120)
                        throw new InvalidOperationException("Voice level history is only " + voiceHistory.Height + "px at 1280×720.");
                    cases.Add("voice studio: level history stays usable at 1280×720");
                }
                else cases.Add("voice studio: level-history check skipped because the setup path is showing");

                ClientSize = new Size(Ui.S(760), Ui.S(420));
                Navigate("Voice");
                LayoutShell();
                if (voiceSetup != null && voiceSetup.Visible)
                {
                    var setupSurface = voiceSetup.Controls.OfType<VoiceSetupSurface>().FirstOrDefault();
                    var setupButtons = setupSurface == null ? new FluxButton[0] : setupSurface.Controls.OfType<FluxButton>().ToArray();
                    if (setupSurface == null || setupButtons.Length != 2)
                        throw new InvalidOperationException("Compact voice setup does not expose exactly its folder and recheck actions.");
                    foreach (FluxButton button in setupButtons)
                    {
                        if (!setupSurface.ClientRectangle.Contains(button.Bounds))
                            throw new InvalidOperationException("Compact voice setup action escapes the guidance card: " + button.Bounds + ".");
                        int needed = TextRenderer.MeasureText(button.Text ?? "", button.Font).Width + Ui.S(46);
                        if (button.Width < needed)
                            throw new InvalidOperationException("Compact voice setup action clips its caption: \"" + button.Text + "\" in " + button.Width + " px.");
                    }
                    if (setupButtons[0].Bounds.IntersectsWith(setupButtons[1].Bounds))
                        throw new InvalidOperationException("Compact voice setup actions overlap.");
                    cases.Add("voice setup compact state: concise guidance keeps folder/recheck actions inside the card with readable captions");
                }
                else cases.Add("voice setup compact state: setup-path geometry check skipped because the voice runtime is available");

                if (RenderStudioAvailable)
                {
                    Navigate(DestRender);
                    LayoutShell();
                    if (renderQueue.Items.Count == 0)
                    {
                        if (!renderQueueEmpty.Visible || renderQueueEmpty.Height < Ui.S(30) || renderQueueEmpty.Width < Ui.S(240))
                            throw new InvalidOperationException("Compact Render Studio collapses its empty queue region instead of preserving a readable empty state: " + renderQueueEmpty.Bounds + ".");
                        cases.Add("render studio compact empty state: minimum-size layout preserves a readable queue explanation below the compact picker rows");
                    }
                    else cases.Add("render studio compact empty state: skipped because the isolated queue already contains jobs");
                }
                else cases.Add("render studio compact empty state: skipped because Render Studio is unavailable in this dependency inventory");

                int clipped = 0;
                Action<Control> presets = null;
                presets = parent => {
                    if (parent == null) return;
                    foreach (Control child in parent.Controls)
                    {
                        var button = child as FluxButton;
                        if (button != null && button.AccessibleName != null &&
                            button.AccessibleName.StartsWith("Apply acoustic profile ", StringComparison.Ordinal))
                        {
                            int needed = TextRenderer.MeasureText(button.Text ?? "", button.Font).Width + 16;
                            if (button.Width < needed) clipped++;
                        }
                        presets(child);
                    }
                };
                presets(voiceTuningContent);
                if (clipped != 0)
                    throw new InvalidOperationException(clipped + " acoustic preset captions are wider than their buttons.");
                cases.Add("voice presets: acoustic profile captions fit their buttons");
            }
            finally
            {
                ClientSize = previous;
                Navigate("Studio");
                LayoutShell();
            }
        }

        // Granular hold-reason naming: the deterministic reason-to-chip table.
        // Every holdable worker state must exist verbatim in the worker source,
        // must classify through the single shared holdable list, and must map
        // to a distinct honest cause and chip — a fold of "No verified face
        // replacement" or "Multiple faces in frame" into the face-loss wording
        // is exactly the dishonesty this feature removes.
        private void ValidateHoldReasons(List<string> cases)
        {
            string workerPath = Path.Combine(root, "engine", "heartlink.py");
            if (!File.Exists(workerPath)) throw new InvalidOperationException("Worker source missing at " + workerPath + ".");
            string worker = File.ReadAllText(workerPath);
            foreach (string state in HoldableState.All)
                if (!worker.Contains("\"" + state + "\""))
                    throw new InvalidOperationException("Holdable state '" + state + "' has no emitter in the worker source.");
            cases.Add("hold reasons: every holdable state is emitted verbatim by the worker");

            if (HoldableState.All.Length != 5)
                throw new InvalidOperationException("Holdable state count drifted — review the reason-to-chip table before adding states.");
            foreach (string state in HoldableState.All)
                if (!HoldableState.Is(state)) throw new InvalidOperationException("Shared classification rejects its own state '" + state + "'.");
            foreach (string lookalike in new[] { "", "tracking lost", "No verified face replacemen", "Multiple faces",
                    "Multiple faces in frame ", "Waiting for CAMTRIX ", "Live", "Switching avatar", "Applying appearance" })
                if (HoldableState.Is(lookalike))
                    throw new InvalidOperationException("Shared classification accepted a non-holdable lookalike '" + lookalike + "'.");
            cases.Add("hold reasons: one shared classification accepts exactly the five holdable states and rejects lookalikes");

            var causes = new HashSet<string>(StringComparer.Ordinal);
            var chips = new HashSet<string>(StringComparer.Ordinal);
            foreach (string state in HoldableState.All)
            {
                string cause = HoldCauseText(state);
                string chip = HoldingChipText(state);
                if (string.IsNullOrEmpty(cause) || string.IsNullOrEmpty(chip))
                    throw new InvalidOperationException("Holdable state '" + state + "' maps to an empty cause or chip.");
                if (!chip.EndsWith("holding last frame", StringComparison.Ordinal))
                    throw new InvalidOperationException("Hold chip for '" + state + "' does not disclose that a frame is being held.");
                causes.Add(cause);
                chips.Add(chip);
            }
            // The two camera-stall states share one cause intentionally; every
            // other state must own a distinct cause — five states, four causes.
            if (causes.Count != 4)
                throw new InvalidOperationException("Hold causes do not separate camera stall, tracking loss, unverified replacement and multiple faces.");
            if (!chips.Contains("Multiple faces · holding last frame") || !chips.Contains("Replacement unverified · holding last frame") ||
                !chips.Contains("Face lost · holding last frame") || !chips.Contains("Camera stalled · holding last frame"))
                throw new InvalidOperationException("Hold chips folded distinct refusal reasons together.");
            cases.Add("hold reasons: camera stall, tracking loss, unverified replacement and multiple faces each map to a distinct cause and chip");

            if (HoldCauseText("Multiple faces in frame") == HoldCauseText("Tracking lost") ||
                HoldingChipText("No verified face replacement") == HoldingChipText("Tracking lost"))
                throw new InvalidOperationException("The refusal naming regression returned: distinct states folded into face loss.");
            if (HoldingDetailText("Multiple faces in frame") == null || HoldingDetailText("No verified face replacement") == null)
                throw new InvalidOperationException("Actionable detail copy missing for a non-stall refusal reason.");
            cases.Add("hold reasons: no refusal reason folds into the face-loss wording");
        }

        // Remembered clean-output placement: the machine-local bounds round
        // trip, the off-screen clamp, and a real host window created at the
        // saved client size rather than the centered default.
        private void ValidateCleanOutputBounds(List<string> cases)
        {
            int px, py, pw, ph;
            if (!ParseOutputBounds("-140,250,960,540", out px, out py, out pw, out ph) ||
                px != -140 || py != 250 || pw != 960 || ph != 540)
                throw new InvalidOperationException("Clean-output bounds did not parse a valid serialized rectangle.");
            foreach (string malformed in new[] { "", "1,2,3", "1,2,3,4,5", "a,b,c,d", "10,10,0,540", "10,10,960,-5" })
                if (ParseOutputBounds(malformed, out px, out py, out pw, out ph))
                    throw new InvalidOperationException("Clean-output bounds accepted malformed input '" + malformed + "'.");
            cases.Add("clean-output placement: preference serialization parses strictly and rejects malformed input");

            var screens = new[] { new Rectangle(0, 0, 1920, 1080), new Rectangle(1920, 0, 1920, 1080) };
            var kept = CleanOutputHost.ClampOutputBounds(3000, 200, 960, 540, screens);
            if (kept.X != 3000 || kept.Y != 200 || kept.Width != 960 || kept.Height != 540)
                throw new InvalidOperationException("On-screen clean-output bounds were needlessly clamped.");
            var lost = CleanOutputHost.ClampOutputBounds(5000, -3000, 960, 540, screens);
            if (!lost.IntersectsWith(screens[0]) || lost.X < screens[0].X || lost.Y < screens[0].Y)
                throw new InvalidOperationException("Off-screen clean-output bounds were not brought back onto a display.");
            var tiny = CleanOutputHost.ClampOutputBounds(100, 100, 40, 20, screens);
            if (tiny.Width != 320 || tiny.Height != 180)
                throw new InvalidOperationException("Undersized clean-output bounds were not clamped to the usable floor.");
            var none = CleanOutputHost.ClampOutputBounds(-500, -500, 960, 540, new Rectangle[0]);
            if (none.X != -500 || none.Y != -500)
                throw new InvalidOperationException("Bounds clamping must pass values through when no display geometry is knowable.");
            cases.Add("clean-output placement: off-screen rectangles recenter on a display, visible placements survive, sizes clamp to a usable floor");

            int priorX, priorY, priorW, priorH;
            bool hadPrior = CleanOutputHost.TryGetSavedBounds(out priorX, out priorY, out priorW, out priorH);
            CleanOutputHost host = null;
            try
            {
                var display = Screen.AllScreens.OrderByDescending(x => x.WorkingArea.Width).First().WorkingArea;
                int leftPx = display.Left + 70, topPx = display.Top + 60;
                int clientWidth = Math.Min(1120, display.Width - 110);
                CleanOutputHost.SetSavedBounds(leftPx, topPx, clientWidth, 630);
                host = new CleanOutputHost();
                var actual = host.BoundsForValidation;
                if (actual.Width != clientWidth || actual.Height != 630)
                    throw new InvalidOperationException("Remembered clean-output client size did not apply: got " +
                        actual.Width + "x" + actual.Height + ".");
                if (actual.X != leftPx || actual.Y != topPx)
                    throw new InvalidOperationException("Remembered clean-output position did not apply: got " +
                        actual.X + "," + actual.Y + ".");
            }
            finally
            {
                if (host != null) host.Dispose();
                if (hadPrior) CleanOutputHost.SetSavedBounds(priorX, priorY, priorW, priorH);
            }
            cases.Add("clean-output placement: a new output window opens at the remembered client size and screen position");
        }

        private sealed class ThrowingProgramOutputSink : IProgramOutputSink
        {
            public void OnProgramOutputEvent(ProgramOutputEvent outputEvent)
            {
                throw new InvalidOperationException("Deliberate sink failure probe.");
            }
        }

        private static void WaitProgramOutput(Func<bool> condition, int timeoutMs, string label)
        {
            long deadline = Stopwatch.GetTimestamp() + (long)timeoutMs * Stopwatch.Frequency / 1000;
            while (!condition())
            {
                if (Stopwatch.GetTimestamp() >= deadline)
                    throw new InvalidOperationException("Timed out waiting for " + label + ".");
                System.Threading.Thread.Sleep(10);
            }
        }

        private static OutputFrame SyntheticProgramFrame(long sequence, byte fill, long deadlineQpc, bool reference)
        {
            const int width = 4, height = 3, stride = width * 3;
            var bgr = new byte[stride * height];
            for (int i = 0; i < bgr.Length; i++) bgr[i] = (byte)(fill + i % 7);
            var frame = new OutputFrame {
                Bgr = bgr,
                Width = width,
                Height = height,
                Stride = stride,
                Sequence = sequence,
                Generation = 7,
                Revision = (int)sequence,
                AvatarGeneration = 3,
                CaptureQpc = Stopwatch.GetTimestamp(),
                DeadlineQpc = deadlineQpc,
                Passthrough = sequence == 1,
                ManualCamera = sequence == 2
            };
            if (reference)
            {
                frame.ReferenceBgr = new byte[stride * height];
                for (int i = 0; i < frame.ReferenceBgr.Length; i++) frame.ReferenceBgr[i] = (byte)(fill + 31 + i % 5);
            }
            return frame;
        }

        private void ValidateRenderStudioExposure(List<string> cases)
        {
            if (RenderStudioAvailable)
            {
                cases.Add("render studio: development worker payload exposes the optional Render Studio destination");
                return;
            }
            Navigate(DestRender);
            if (destination == DestRender)
                throw new InvalidOperationException("Consumer build without the CHRONOTRIX worker navigated to Render Studio.");
            Navigate("Studio");
            cases.Add("render studio: consumer builds without the CHRONOTRIX worker refuse hidden Render Studio navigation");
        }

        private void ValidateProgramOutputSinkAuthoring(List<string> cases)
        {
            int previousDelay = CleanOutputHost.VideoDelayMs;
            CleanOutputHost host = null;
            var sink = new RecordingProgramOutputSink();
            try
            {
                CleanOutputHost.VideoDelayMs = 0;
                host = new CleanOutputHost();
                host.AddProgramOutputSink(new ThrowingProgramOutputSink());
                host.AddProgramOutputSink(sink);
                host.Show();

                host.SetSplitPosition(.37);
                var first = SyntheticProgramFrame(1, 17, Stopwatch.GetTimestamp() + 5 * Stopwatch.Frequency, true);
                string firstPayloadHash = ProgramOutputEvent.HashBytes(first.Bgr);
                string firstReferenceHash = ProgramOutputEvent.HashBytes(first.ReferenceBgr);
                host.PresentFrame(first);
                first.Bgr[0] ^= 0xff;
                first.ReferenceBgr[0] ^= 0xff;
                WaitProgramOutput(() => sink.Count >= 1 && host.HasFrame, 2000, "the first canonical output frame");
                if (!host.HasFrame || host.FrameSequence != 1)
                    throw new InvalidOperationException("The clean host did not accept the first synthetic output frame.");

                long holdDeadline = Stopwatch.GetTimestamp() + 10 * Stopwatch.Frequency;
                host.HoldUntil(holdDeadline);
                WaitProgramOutput(() => sink.Count >= 2, 1000, "the canonical hold event");

                CleanOutputHost.VideoDelayMs = 450;
                var delayed = SyntheticProgramFrame(2, 61, Stopwatch.GetTimestamp() + 5 * Stopwatch.Frequency, false);
                host.PresentFrame(delayed);
                host.ClearImmediate(ProgramOutputBlackReason.PrivacyCut);
                WaitProgramOutput(() => sink.Count >= 3, 1000, "the privacy-cut black event");
                int nonBlack;
                if (!host.IsEntirelyBlack(out nonBlack))
                    throw new InvalidOperationException("Privacy cut did not leave the clean host black (" + nonBlack + " non-black pixels).");
                System.Threading.Thread.Sleep(700);
                if (sink.Count != 3)
                    throw new InvalidOperationException("A delayed frame resurrected after the privacy cut.");
                CleanOutputHost.VideoDelayMs = 0;

                var expiring = SyntheticProgramFrame(3, 93, Stopwatch.GetTimestamp() + 100 * Stopwatch.Frequency / 1000, false);
                host.PresentFrame(expiring);
                WaitProgramOutput(() => sink.Count >= 4, 1000, "the expiring output frame");
                WaitProgramOutput(() => sink.Count >= 5, 1500, "deadline-expiry black");
                if (sink.Count != 5)
                    throw new InvalidOperationException("Unexpected canonical output event count: " + sink.Count + ".");

                host.CloseWindow();
                WaitProgramOutput(() => !host.IsOpen, 1000, "clean-output window close");
                var hidden = SyntheticProgramFrame(4, 121, Stopwatch.GetTimestamp() + 100 * Stopwatch.Frequency / 1000, false);
                host.PresentFrame(hidden);
                WaitProgramOutput(() => sink.Count >= 6, 1000, "the hidden-renderer output frame");
                WaitProgramOutput(() => sink.Count >= 7, 1500, "hidden-renderer deadline black");
                if (sink.Count != 7)
                    throw new InvalidOperationException("Unexpected hidden-renderer canonical output event count: " + sink.Count + ".");

                var events = sink.Snapshot();
                if (events[0].Kind != ProgramOutputEventKind.Present || events[0].Sequence != 1 ||
                    events[0].Generation != 7 || events[0].Revision != 1 || events[0].AvatarGeneration != 3 ||
                    !events[0].Passthrough || events[0].ManualCamera)
                    throw new InvalidOperationException("The first canonical frame lost its output metadata.");
                if (events[0].PayloadHash != firstPayloadHash || events[0].ReferenceHash != firstReferenceHash)
                    throw new InvalidOperationException("The canonical frame or split-reference hash changed with pooled/source storage.");
                if (events[0].Payload == null || events[0].Reference == null || events[0].PayloadBytes != 36 || events[0].ReferenceBytes != 36 ||
                    events[0].PayloadFormat != ProgramOutputPayloadFormat.Bgr24 || events[0].ReferenceFormat != ProgramOutputPayloadFormat.Bgr24 ||
                    Math.Abs(events[0].SplitPosition - .37) > .0001)
                    throw new InvalidOperationException("The canonical frame did not carry immutable payload and split-reference bytes with their wire formats.");
                if (events[1].Kind != ProgramOutputEventKind.Hold || events[1].DeadlineQpc != holdDeadline)
                    throw new InvalidOperationException("The hold event did not carry the exact output deadline.");
                if (events[2].Kind != ProgramOutputEventKind.Black || events[2].BlackReason != ProgramOutputBlackReason.PrivacyCut)
                    throw new InvalidOperationException("Privacy cut was not published as a canonical black event.");
                if (events[3].Kind != ProgramOutputEventKind.Present || events[3].Sequence != 3)
                    throw new InvalidOperationException("The post-cut verified frame did not reach the canonical transcript.");
                if (events[4].Kind != ProgramOutputEventKind.Black || events[4].BlackReason != ProgramOutputBlackReason.DeadlineExpired)
                    throw new InvalidOperationException("Deadline expiry was not published as canonical black.");
                if (events[5].Kind != ProgramOutputEventKind.Present || events[5].Sequence != 4)
                    throw new InvalidOperationException("The canonical transcript stopped when the clean-output window closed.");
                if (events[6].Kind != ProgramOutputEventKind.Black || events[6].BlackReason != ProgramOutputBlackReason.DeadlineExpired)
                    throw new InvalidOperationException("Hidden-renderer deadline expiry was not published as canonical black.");

                // Canonical identity veil with the window closed: the gate must
                // install without a window, the veil event must publish, pre-swap
                // frames must never reach the transcript, the unbounded hold must
                // suppress deadline black, and the first frame carrying the
                // barrier revision and target avatar generation ends the hold.
                var veilBase = SyntheticProgramFrame(5, 140, Stopwatch.GetTimestamp() + 800 * Stopwatch.Frequency / 1000, false);
                host.PresentFrame(veilBase);
                WaitProgramOutput(() => sink.Count >= 8, 1000, "the veil base frame");
                if (!host.BeginIdentityBlurHold(6, 4))
                {
                    var trace = new System.Text.StringBuilder();
                    foreach (var ev in sink.Snapshot()) trace.Append(ev.Kind).Append(':').Append(ev.Sequence).Append(' ');
                    throw new InvalidOperationException("The canonical identity veil was refused with the window closed. transcript=" + trace);
                }
                WaitProgramOutput(() => sink.Count >= 9, 1000, "the canonical identity-veil event");
                var preSwap = SyntheticProgramFrame(6, 150, Stopwatch.GetTimestamp() + 5 * Stopwatch.Frequency, false);
                preSwap.Revision = 5;
                host.PresentFrame(preSwap);
                System.Threading.Thread.Sleep(400);
                if (sink.Count != 9)
                    throw new InvalidOperationException("A pre-swap frame reached the canonical transcript underneath the veil.");
                System.Threading.Thread.Sleep(600);
                if (sink.Count != 9)
                    throw new InvalidOperationException("The unbounded identity veil allowed deadline black.");
                var transition = SyntheticProgramFrame(7, 160, Stopwatch.GetTimestamp() + 5 * Stopwatch.Frequency, false);
                transition.Revision = 6;
                transition.AvatarGeneration = 4;
                host.PresentFrame(transition);
                WaitProgramOutput(() => sink.Count >= 10, 1000, "the post-swap transition frame");
                var extended = sink.Snapshot();
                if (extended[8].Kind != ProgramOutputEventKind.IdentityBlurBegin)
                    throw new InvalidOperationException("The identity veil did not publish as a canonical event.");
                if (extended[9].Kind != ProgramOutputEventKind.Present || extended[9].Sequence != 7 ||
                    extended[9].Revision != 6 || extended[9].AvatarGeneration != 4)
                    throw new InvalidOperationException("The first post-swap frame did not end the canonical identity hold.");
                cases.Add("program-output sink: canonical identity veil installs without a window, pre-swap frames never publish, the hold is unbounded, and the barrier revision/avatar-generation frame ends it");
                cases.Add("program-output sink: accepted frames, hold deadline, privacy cut and deadline black publish as one ordered canonical transcript independent of window visibility");
                cases.Add("program-output sink: pixel/reference hashes survive source mutation, delayed frames cannot resurrect after privacy cut, and a throwing sink cannot affect output");

                CleanOutputHost delayHost = null;
                try
                {
                    delayHost = new CleanOutputHost();
                    CleanOutputHost.VideoDelayMs = 1000;
                    for (int i = 0; i < 245; i++)
                        delayHost.PresentFrame(SyntheticProgramFrame(100 + i, (byte)(30 + i), long.MaxValue, false));
                    if (delayHost.DelayQueuedFrames != 240 || delayHost.DelayDroppedFrames != 5)
                        throw new InvalidOperationException("Video-delay queue did not enforce its count bound truthfully (queued " +
                            delayHost.DelayQueuedFrames + ", dropped " + delayHost.DelayDroppedFrames + ").");
                    delayHost.ClearImmediate(ProgramOutputBlackReason.PrivacyCut);
                    if (delayHost.DelayQueuedFrames != 0 || delayHost.DelayQueuedBytes != 0)
                        throw new InvalidOperationException("Privacy cut did not retire every bounded delayed frame.");
                    cases.Add("clean-output video delay: queue is count/byte bounded, drops are countable, and privacy cut retires the entire backlog");
                }
                finally
                {
                    CleanOutputHost.VideoDelayMs = 0;
                    if (delayHost != null) delayHost.Dispose();
                }
            }
            finally
            {
                if (host != null)
                {
                    host.RemoveProgramOutputSink(sink);
                    host.Dispose();
                }
                CleanOutputHost.VideoDelayMs = previousDelay;
            }
        }

        private static byte[] ReadSharedFileBytes(string path)
        {
            using (var stream = new FileStream(path, FileMode.Open, FileAccess.Read, FileShare.ReadWrite | FileShare.Delete))
            {
                var bytes = new byte[stream.Length];
                int offset = 0;
                while (offset < bytes.Length)
                {
                    int read = stream.Read(bytes, offset, bytes.Length - offset);
                    if (read == 0) break;
                    offset += read;
                }
                if (offset != bytes.Length) throw new EndOfStreamException();
                return bytes;
            }
        }

        private void ValidateVirtualCameraTransport(List<string> cases)
        {
            string previousPath = Environment.GetEnvironmentVariable("FLUXFORM_VCAM_TRANSPORT");
            string path = Path.Combine(Path.GetTempPath(), "fluxform-vcam-transport-test-" + Guid.NewGuid().ToString("N") + ".bin");
            VirtualCameraOutputSink sink = null;
            try
            {
                Environment.SetEnvironmentVariable("FLUXFORM_VCAM_TRANSPORT", path);
                sink = new VirtualCameraOutputSink();
                var payload = new byte[4 * 2 * 3];
                for (int i = 0; i < payload.Length; i++) payload[i] = (byte)(40 + i);
                sink.OnProgramOutputEvent(new ProgramOutputEvent {
                    Kind = ProgramOutputEventKind.Present,
                    Width = 4,
                    Height = 2,
                    Stride = 12,
                    Sequence = 42,
                    PayloadFormat = ProgramOutputPayloadFormat.Bgr24,
                    Payload = payload,
                    PayloadBytes = payload.Length
                });
                WaitProgramOutput(() => {
                    if (!File.Exists(path)) return false;
                    byte[] probe = ReadSharedFileBytes(path);
                    long probeBegin = BitConverter.ToInt64(probe, 0);
                    return BitConverter.ToUInt32(probe, 16) == 1 && probeBegin == BitConverter.ToInt64(probe, 96) &&
                        (probeBegin & 1) == 0 && BitConverter.ToInt64(probe, 40) == 42;
                }, 2000, "the virtual-camera transport live frame");
                byte[] written = ReadSharedFileBytes(path);
                if (BitConverter.ToUInt32(written, 8) != 0x43564646 || BitConverter.ToUInt32(written, 12) != 1 ||
                    BitConverter.ToUInt32(written, 20) != 4 || BitConverter.ToUInt32(written, 24) != 2 ||
                    BitConverter.ToUInt32(written, 28) != 12)
                    throw new InvalidOperationException("The virtual-camera transport header did not preserve its wire format.");
                for (int i = 0; i < payload.Length; i++)
                    if (written[128 + i] != payload[i])
                        throw new InvalidOperationException("The virtual-camera transport changed BGR payload bytes.");
                long begin = BitConverter.ToInt64(written, 0);
                long end = BitConverter.ToInt64(written, 96);
                if (begin != end || (begin & 1) != 0)
                    throw new InvalidOperationException("The virtual-camera transport write sequence was left torn.");

                sink.OnProgramOutputEvent(ProgramOutputEvent.Black(ProgramOutputBlackReason.PrivacyCut));
                WaitProgramOutput(() => BitConverter.ToUInt32(ReadSharedFileBytes(path), 16) == 2,
                    2000, "the virtual-camera transport black state");
                sink.OnProgramOutputEvent(new ProgramOutputEvent {
                    Kind = ProgramOutputEventKind.Present,
                    Width = 4,
                    Height = 2,
                    Stride = 12,
                    Sequence = 43,
                    PayloadFormat = ProgramOutputPayloadFormat.Bgr24,
                    Payload = payload,
                    PayloadBytes = payload.Length
                });
                WaitProgramOutput(() => {
                    byte[] probe = ReadSharedFileBytes(path);
                    long probeBegin = BitConverter.ToInt64(probe, 0);
                    return BitConverter.ToUInt32(probe, 16) == 1 && probeBegin == BitConverter.ToInt64(probe, 96) &&
                        (probeBegin & 1) == 0 && BitConverter.ToInt64(probe, 40) == 43;
                }, 2000, "the post-black live transport frame");
                sink.Dispose();
                sink = null;
                if (BitConverter.ToUInt32(ReadSharedFileBytes(path), 16) != 2)
                    throw new InvalidOperationException("Disposing the virtual-camera sink did not leave the transport black.");
                cases.Add("virtual-camera transport: BGR payload, wire header, sequence consistency, explicit black state and disposal-black round-trip through the managed writer");
            }
            finally
            {
                if (sink != null) sink.Dispose();
                Environment.SetEnvironmentVariable("FLUXFORM_VCAM_TRANSPORT", previousPath);
                try { if (File.Exists(path)) File.Delete(path); } catch (Exception) { }
            }
        }

        // Virtual-camera composition parity: split comparison is composed as
        // exact columns, identity veils derive from the canonical algorithm
        // applied to the last transformed frame, raw passthrough imagery is
        // never veil-eligible, and crossfades complete to the pure new frame.
        private void ValidateVirtualCameraComposition(List<string> cases)
        {
            string previousPath = Environment.GetEnvironmentVariable("FLUXFORM_VCAM_TRANSPORT");
            string path = Path.Combine(Path.GetTempPath(), "fluxform-vcam-compose-test-" + Guid.NewGuid().ToString("N") + ".bin");
            VirtualCameraOutputSink sink = null;
            try
            {
                Environment.SetEnvironmentVariable("FLUXFORM_VCAM_TRANSPORT", path);
                sink = new VirtualCameraOutputSink();

                // 6x2 pixels: transformed columns bright, raw reference dark.
                const int w = 6, h = 2, stride = 18;
                var payload = new byte[stride * h];
                var reference = new byte[stride * h];
                for (int i = 0; i < payload.Length; i++) { payload[i] = 200; reference[i] = 20; }
                var present = new ProgramOutputEvent {
                    Kind = ProgramOutputEventKind.Present,
                    Width = w, Height = h, Stride = stride,
                    Sequence = 7,
                    SplitPosition = .5,
                    PayloadFormat = ProgramOutputPayloadFormat.Bgr24,
                    Payload = payload, PayloadBytes = payload.Length,
                    ReferenceFormat = ProgramOutputPayloadFormat.Bgr24,
                    Reference = reference, ReferenceBytes = reference.Length
                };
                sink.OnProgramOutputEvent(present);
                WaitProgramOutput(() => File.Exists(path) && BitConverter.ToUInt32(ReadSharedFileBytes(path), 16) == 1,
                    2000, "the split-composed transport frame");
                byte[] written = ReadSharedFileBytes(path);
                // Boundary at round(6 * .5) = 3 columns = 9 bytes: reference
                // bytes below the boundary, transformed bytes at/after it.
                for (int y = 0; y < h; y++)
                    for (int x = 0; x < stride; x++)
                    {
                        byte expected = x < 9 ? (byte)20 : (byte)200;
                        if (written[128 + y * stride + x] != expected)
                            throw new InvalidOperationException("Split composition column mismatch at row " + y + " byte " + x + ".");
                    }

                // Veil derivation: the transport must carry the canonical blur
                // of the pure transformation — never the split composition.
                sink.OnProgramOutputEvent(ProgramOutputEvent.IdentityBlurHold(long.MaxValue));
                WaitProgramOutput(() => BitConverter.ToInt64(ReadSharedFileBytes(path), 0) >= 4,
                    2000, "the veil transport write");
                byte[] veilWritten = ReadSharedFileBytes(path);
                byte[] expectedVeil;
                using (var sharp = new Bitmap(w, h, System.Drawing.Imaging.PixelFormat.Format24bppRgb))
                {
                    OutputComposition.FillBitmap24(sharp, payload, w, h);
                    using (var blurred = OutputComposition.CreateBlurredBitmap(sharp))
                        expectedVeil = OutputComposition.BitmapToPackedBgr24(blurred);
                }
                for (int i = 0; i < expectedVeil.Length; i++)
                    if (veilWritten[128 + i] != expectedVeil[i])
                        throw new InvalidOperationException("The veil does not match the canonical blur of the pure transformation at byte " + i + ".");
                for (int y = 0; y < h; y++)
                    for (int x = 0; x < 9; x++)
                        if (veilWritten[128 + y * stride + x] == 20)
                            throw new InvalidOperationException("The veil leaked raw split-reference columns.");

                // First post-swap frame: crossfade begins; after the fade
                // duration elapses the transport holds the pure new frame.
                var replacement = new byte[stride * h];
                for (int i = 0; i < replacement.Length; i++) replacement[i] = 140;
                sink.OnProgramOutputEvent(new ProgramOutputEvent {
                    Kind = ProgramOutputEventKind.Present,
                    Width = w, Height = h, Stride = stride,
                    Sequence = 8,
                    SplitPosition = .5,
                    PayloadFormat = ProgramOutputPayloadFormat.Bgr24,
                    Payload = replacement, PayloadBytes = replacement.Length
                });
                WaitProgramOutput(() => {
                    byte[] probe = ReadSharedFileBytes(path);
                    for (int i = 0; i < replacement.Length; i++)
                        if (probe[128 + i] != replacement[i]) return false;
                    return true;
                }, 3000, "the completed crossfade frame");

                // Passthrough frames are never veil-eligible: the hold must
                // present black rather than a blurred derivative of raw imagery.
                sink.Dispose();
                try { if (File.Exists(path)) File.Delete(path); } catch (Exception) { }
                sink = new VirtualCameraOutputSink();
                sink.OnProgramOutputEvent(new ProgramOutputEvent {
                    Kind = ProgramOutputEventKind.Present,
                    Width = w, Height = h, Stride = stride,
                    Sequence = 9,
                    Passthrough = true,
                    PayloadFormat = ProgramOutputPayloadFormat.Bgr24,
                    Payload = payload, PayloadBytes = payload.Length
                });
                WaitProgramOutput(() => File.Exists(path) && BitConverter.ToUInt32(ReadSharedFileBytes(path), 16) == 1,
                    2000, "the passthrough transport frame");
                sink.OnProgramOutputEvent(ProgramOutputEvent.IdentityBlurHold(long.MaxValue));
                WaitProgramOutput(() => BitConverter.ToUInt32(ReadSharedFileBytes(path), 16) == 2,
                    2000, "the passthrough veil black state");

                // Fade compositing endpoints are exact: alpha zero is the pure
                // veil, alpha one is the pure incoming frame.
                var bottom = new byte[stride * h];
                var top = new byte[stride * h];
                for (int i = 0; i < bottom.Length; i++) { bottom[i] = 30; top[i] = 220; }
                var atZero = new byte[stride * h];
                var atOne = new byte[stride * h];
                OutputComposition.CompositeFadeBgr24(bottom, top, w, h, 0f, atZero);
                OutputComposition.CompositeFadeBgr24(bottom, top, w, h, 1f, atOne);
                for (int i = 0; i < bottom.Length; i++)
                {
                    if (Math.Abs(atZero[i] - bottom[i]) > 1)
                        throw new InvalidOperationException("Alpha-zero fade composite is not the veil.");
                    if (Math.Abs(atOne[i] - top[i]) > 1)
                        throw new InvalidOperationException("Alpha-one fade composite is not the incoming frame.");
                }
                cases.Add("virtual-camera composition: split comparison composes exact reference/transformation columns without overlay chrome");
                cases.Add("virtual-camera composition: identity veil is the canonical blur of the pure transformation, passthrough frames veil as black, and crossfades complete to the pure new frame");
            }
            finally
            {
                if (sink != null) sink.Dispose();
                Environment.SetEnvironmentVariable("FLUXFORM_VCAM_TRANSPORT", previousPath);
                try { if (File.Exists(path)) File.Delete(path); } catch (Exception) { }
            }
        }

        private void ValidateIdentityBasePortrait(List<string> cases)
        {
            Directory.CreateDirectory(IdentityStore.ImportedFaceFolder(root));
            string avatarPath = Path.Combine(IdentityStore.ImportedFaceFolder(root), "base-portrait-probe.png");
            using (var source = new Bitmap(80, 80))
            using (var graphics = Graphics.FromImage(source))
            {
                graphics.Clear(Color.FromArgb(0, 190, 0));
                source.Save(avatarPath, System.Drawing.Imaging.ImageFormat.Png);
            }
            var record = IdentityStore.Create("Base portrait probe", Profiles.Neutral(),
                IdentityStore.PortableReference(root, avatarPath), "Bare", null);
            if (IdentityImagePath(record) != null)
                throw new InvalidOperationException("An uncaptured custom identity still resolved its inherited face source as the card portrait.");
            var baseImage = IdentityThumb(record, new Size(96, 64)) as Bitmap;
            if (baseImage == null || baseImage.Width != 96 || baseImage.Height != 64)
                throw new InvalidOperationException("The FLUXFORM base portrait was not generated at the expected card size.");
            if (!ReferenceEquals(baseImage, IdentityThumb(record, new Size(96, 64))))
                throw new InvalidOperationException("The generated identity base portrait did not reuse the bounded thumbnail cache.");
            int violet = 0, inheritedGreen = 0;
            for (int y = 0; y < baseImage.Height; y++)
                for (int x = 0; x < baseImage.Width; x++)
                {
                    var pixel = baseImage.GetPixel(x, y);
                    if (pixel.B > 120 && pixel.R > 55 && pixel.B > pixel.G + 30) violet++;
                    if (pixel.G > 170 && pixel.G > pixel.R + 50 && pixel.G > pixel.B + 50) inheritedGreen++;
                }
            if (violet < 200 || inheritedGreen != 0)
                throw new InvalidOperationException("The base portrait did not render the violet FLUXFORM artwork or leaked the inherited face image.");

            Directory.CreateDirectory(IdentityStore.PreviewFolder(root));
            string previewPath = Path.Combine(IdentityStore.PreviewFolder(root), "preview-base-portrait-probe.png");
            using (var preview = new Bitmap(24, 24))
            using (var graphics = Graphics.FromImage(preview))
            {
                graphics.Clear(Color.FromArgb(240, 112, 32));
                preview.Save(previewPath, System.Drawing.Imaging.ImageFormat.Png);
            }
            record.PreviewReference = IdentityStore.PortableReference(root, previewPath);
            if (!string.Equals(IdentityImagePath(record), previewPath, StringComparison.OrdinalIgnoreCase))
                throw new InvalidOperationException("A captured transformed preview did not take precedence over the base portrait.");
            var previewThumb = IdentityThumb(record, new Size(96, 64)) as Bitmap;
            var center = previewThumb == null ? Color.Empty : previewThumb.GetPixel(previewThumb.Width / 2, previewThumb.Height / 2);
            if (Math.Abs(center.R - 240) > 8 || Math.Abs(center.G - 112) > 8 || Math.Abs(center.B - 32) > 8)
                throw new InvalidOperationException("The captured transformed preview was not rendered instead of the base portrait.");

            var bundled = IdentityStore.Create("Bundled portrait probe", Profiles.Neutral(),
                GenesisCatalog.Definitions[0].AssetReference, "Bare", null);
            bundled.Id = GenesisCatalog.Definitions[0].Id;
            string bundledPath = IdentityImagePath(bundled);
            if (bundledPath == null || !string.Equals(Path.GetFileName(bundledPath), GenesisCatalog.Definitions[0].FileName, StringComparison.OrdinalIgnoreCase))
                throw new InvalidOperationException("A bundled GENESIS identity lost its shipped portrait.");
            cases.Add("identity base portrait: uncaptured custom identities render the zoomed violet FLUXFORM mark instead of an inherited face source, while captured previews and bundled GENESIS portraits retain precedence");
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

        // Voice-model library: bounded MRU mechanics, strict preference
        // persistence, five-row popup geometry, accessory non-commit behavior
        // and the guarded real file rename with identity-reference migration.
        // Deterministic — temp probe files only, harness-redirected identity
        // state, no audio runtime.
        private void ValidateVoiceModelLibrary(List<string> cases)
        {
            string modelBackup = voiceModelPath;
            string indexBackup2 = voiceIndexPath;
            var historyBackup = voiceModelHistory.Select(x => new VoiceModelEntry {
                ModelPath = x.ModelPath, Nickname = x.Nickname, IsBundled = x.IsBundled }).ToList();
            string previousPrefs = testPrefsFile;
            string probeDir = Path.Combine(Path.GetTempPath(), "fluxform-voicemodel-" + Guid.NewGuid().ToString("N"));
            var probeIdentityPaths = new List<string>();
            try
            {
                Directory.CreateDirectory(probeDir);
                // MRU ordering, case/separator-insensitive dedupe, cap.
                voiceModelHistory.Clear();
                voiceModelPath = null;
                string alpha = Path.Combine(probeDir, "alpha.pth");
                string beta = Path.Combine(probeDir, "beta.pth");
                string ai = Path.ChangeExtension(alpha, ".index"), bi = Path.ChangeExtension(beta, ".index");
                File.WriteAllText(ai, "a");
                File.WriteAllText(bi, "b");
                SelectVoicePair(alpha);
                if (voiceIndexPath != ai) throw new InvalidOperationException("Automatic A");
                SelectVoicePair(beta);
                if (voiceIndexPath != bi) throw new InvalidOperationException("Automatic B");
                SelectVoicePair(alpha);
                if (voiceIndexPath != ai) throw new InvalidOperationException("Cross-model index");
                SelectVoicePair(Path.Combine(probeDir, "other", "alpha.pth"));
                if (voiceIndexPath != null) throw new InvalidOperationException("Same stem leaked");
                voiceModelHistory[VoiceModelIndex(alpha)].IndexChoice = "";
                voiceModelHistory[VoiceModelIndex(beta)].IndexChoice = bi;
                var map = VoiceIndexMap();
                LoadVoiceModelHistory(SerializeVoiceModelHistory());
                RestoreVoiceIndexes(new Dictionary<string,string>{{"voice_indexes",map}});
                SelectVoicePair(alpha);
                if (voiceIndexPath != null) throw new InvalidOperationException("Off did not survive reload");
                voiceModelHistory[0].IndexChoice = null;
                SelectVoicePair(alpha);
                if (voiceIndexPath != ai) throw new InvalidOperationException("Automatic not restored");
                File.Delete(bi);
                SelectVoicePair(beta);
                if (voiceIndexPath != null || voiceModelHistory[0].IndexChoice != bi) throw new InvalidOperationException("Missing index forgotten");
                File.WriteAllText(bi, "b");
                SelectVoicePair(beta);
                if (voiceIndexPath != bi) throw new InvalidOperationException("Repaired index not recognized");
                cases.Add("Index mapping: A/B/A, same stem in another folder, Off/reload, Automatic, missing and repaired assignment");
                File.Delete(ai); File.Delete(bi);
                voiceModelHistory.Clear(); voiceModelPath = voiceIndexPath = null;
                RememberVoiceModel(alpha);
                RememberVoiceModel(beta);
                if (voiceModelHistory.Count != 2 || !VoicePathEqual(voiceModelHistory[0].ModelPath, beta))
                    throw new InvalidOperationException("Voice model MRU did not order the most recent first.");
                RememberVoiceModel(alpha.Replace('\\', '/'));
                if (voiceModelHistory.Count != 2 || !VoicePathEqual(voiceModelHistory[0].ModelPath, alpha))
                    throw new InvalidOperationException("Voice model MRU did not dedupe separator-variant paths.");
                voiceModelHistory[0].Nickname = "Hero voice";
                RememberVoiceModel(alpha.ToUpperInvariant());
                if (voiceModelHistory.Count != 2 || voiceModelHistory[0].Nickname != "Hero voice")
                    throw new InvalidOperationException("Voice model MRU did not preserve the nickname across re-selection.");
                for (int i = 0; i < 14; i++) RememberVoiceModel(Path.Combine(probeDir, "extra" + i + ".pth"));
                if (voiceModelHistory.Count != VoiceModelHistoryLimit ||
                        !voiceModelHistory[0].ModelPath.EndsWith("extra13.pth", StringComparison.OrdinalIgnoreCase) ||
                        VoiceModelIndex(alpha) >= 0)
                    throw new InvalidOperationException("Voice model MRU did not trim to twelve entries.");
                // Display text: stem, nickname composition, missing suffix.
                voiceModelHistory.Clear();
                var display = RememberVoiceModel(alpha);
                if (display.ToString() != "alpha  (missing)")
                    throw new InvalidOperationException("Missing voice model display was not the bare stem with the missing suffix: " + display.ToString());
                display.Nickname = "Hero voice";
                if (display.ToString() != "Hero voice  ·  alpha  (missing)")
                    throw new InvalidOperationException("Nickname display did not compose label and stem: " + display.ToString());
                // Normalizer strictness.
                foreach (string bad in new[] { "", "   ", "con", "COM1", "bad<name", "dot.", new string('x', 121) })
                    try { NormalizeVoiceModelFileStem(bad); throw new InvalidOperationException("File-stem validation accepted '" + bad + "'."); }
                    catch (FormatException) { }
                if (NormalizeVoiceModelFileStem("  renamed.pth ") != "renamed")
                    throw new InvalidOperationException("File-stem validation did not strip the forced extension and whitespace.");
                try { NormalizeVoiceModelNickname("bad\nname"); throw new InvalidOperationException("Nickname validation accepted a control character."); }
                catch (FormatException) { }
                // Strict payload decoding: malformed shapes must throw.
                foreach (string badPayload in new[] {
                        "not json", "[{\"path\":123}]", "[{\"path\":\"\"}]",
                        "[{\"path\":\"a.pth\",\"extra\":1}]",
                        "[{\"path\":\"..\\\\escape.pth\"}]",
                        "[" + string.Join(",", Enumerable.Range(0, VoiceModelHistoryLimit + 1).Select(i => "{\"path\":\"m" + i + ".pth\"}")) + "]" })
                    try { LoadVoiceModelHistory(badPayload); throw new InvalidOperationException("Voice model history accepted malformed payload: " + badPayload); }
                    catch (FormatException) { }
                voiceModelHistory.Clear();

                // Preference round trip through the isolated harness file.
                testPrefsFile = Path.Combine(Path.GetTempPath(), "portal-voicemodel-" + Guid.NewGuid().ToString("N") + ".xml");
                voiceModelHistory.Clear();
                var roundTrip = RememberVoiceModel(alpha);
                roundTrip.Nickname = "Hero voice";
                RememberVoiceModel(beta);
                voiceModelPath = beta;
                Remember();
                if (!File.ReadAllText(testPrefsFile).Contains("<voice_model_history>"))
                    throw new InvalidOperationException("Preferences did not write the voice_model_history element.");
                voiceModelHistory.Clear();
                voiceModelPath = null;
                RestorePreferences();
                if (voiceModelHistory.Count != 2 || !VoicePathEqual(voiceModelHistory[0].ModelPath, beta) ||
                        !VoicePathEqual(voiceModelHistory[1].ModelPath, alpha) ||
                        voiceModelHistory[1].Nickname != "Hero voice")
                    throw new InvalidOperationException("Voice model history did not round trip through preferences.");
                // Legacy files without the element seed the library from voice_model.
                string xml = File.ReadAllText(testPrefsFile);
                int tagStart = xml.IndexOf("<voice_model_history>", StringComparison.Ordinal);
                int tagEnd = xml.IndexOf("</voice_model_history>", StringComparison.Ordinal);
                if (tagStart < 0 || tagEnd < 0) throw new InvalidOperationException("voice_model_history element missing for the legacy mutation.");
                xml = xml.Remove(tagStart, tagEnd + "</voice_model_history>".Length - tagStart);
                File.WriteAllText(testPrefsFile, xml);
                voiceModelHistory.Clear();
                RestorePreferences();
                if (voiceModelHistory.Count != 1 || !VoicePathEqual(voiceModelHistory[0].ModelPath, beta))
                    throw new InvalidOperationException("Legacy preferences did not seed the library from voice_model.");
                cases.Add("voice model library: MRU ordering/dedupe/cap, nickname preservation, strict preference round trip, legacy seeding from voice_model");

                // Popup geometry: five rows for the voice picker, nine for default pickers.
                int rowHeight = Ui.S(27);
                var geometryProbe = new FluxDropdown { Width = Ui.S(320), MaxPopupRows = 5, AccessibleName = "Probe voice model" };
                var defaultProbe = new FluxDropdown { Width = Ui.S(320), AccessibleName = "Probe default picker" };
                try
                {
                    for (int i = 0; i < 12; i++)
                    {
                        var item = new VoiceModelEntry { ModelPath = Path.Combine(probeDir, "row" + i + ".pth") };
                        geometryProbe.Items.Add(item);
                        defaultProbe.Items.Add(item);
                    }
                    int selectionNotifications = 0;
                    defaultProbe.SelectedIndexChanged += (s, e) => selectionNotifications++;
                    defaultProbe.SelectedIndex = 3;
                    if (defaultProbe.SelectedIndex != 3 || !object.Equals(defaultProbe.SelectedItem, defaultProbe.Items[3]) || selectionNotifications != 1)
                        throw new InvalidOperationException("The custom dropdown did not commit a programmatic index selection exactly once.");
                    defaultProbe.SelectedIndex = 3;
                    if (selectionNotifications != 1)
                        throw new InvalidOperationException("Reassigning the same dropdown selection raised a spurious change notification.");
                    defaultProbe.SelectedIndex = -1;
                    if (defaultProbe.SelectedItem != null || selectionNotifications != 2)
                        throw new InvalidOperationException("The custom dropdown did not clear a programmatic selection exactly once.");
                    cases.Add("custom dropdown compatibility: programmatic index selection and clearing raise exactly one change notification");
                    bool accessoryFired = false;
                    object accessoryRow = null;
                    geometryProbe.ItemHasAccessory = item => item is VoiceModelEntry;
                    geometryProbe.ItemAccessoryInvoked += row => { accessoryFired = true; accessoryRow = row; };
                    geometryProbe.FooterActions.Add(new PickerAction { Text = "Choose model file…", Run = () => { } });
                    Form popup = null;
                    try
                    {
                        geometryProbe.OpenPopupAt(cameraSelect, true);
                        popup = Application.OpenForms.Cast<Form>().FirstOrDefault(
                            f => f != this && f.TopMost && f.FormBorderStyle == FormBorderStyle.None &&
                                f.Controls.OfType<FluxList>().Any());
                        if (popup == null) throw new InvalidOperationException("Voice model probe popup did not open.");
                        Rectangle popupArea = Screen.FromControl(cameraSelect).WorkingArea;
                        if (!popupArea.Contains(popup.Bounds))
                            throw new InvalidOperationException("Picker popup escapes its display work area: popup " + popup.Bounds + ", area " + popupArea + ".");
                        var rows = popup.Controls.OfType<FluxList>().First();
                        if (rows.Height != 5 * rowHeight)
                            throw new InvalidOperationException("Voice model popup did not cap at five rows: height " + rows.Height + ".");
                        if (rows.Items.Count != 13)
                            throw new InvalidOperationException("Voice model popup did not compose twelve rows plus the footer action.");
                        // Clicking the gear strip closes the popup and invokes
                        // the accessory without committing the row.
                        Rectangle accessoryRect = FluxDropdown.ItemAccessoryBounds(rows.GetItemRectangle(0));
                        popup.Activate();
                        rows.Focus();
                        Application.DoEvents();
                        var clickPoint = new Point(accessoryRect.Left + accessoryRect.Width / 2,
                            accessoryRect.Top + accessoryRect.Height / 2);
                        SendMouseClick(rows, clickPoint, false);
                        if (!accessoryFired || accessoryRow != geometryProbe.Items[0])
                            throw new InvalidOperationException("The row accessory did not invoke for the clicked row " +
                                "(point " + clickPoint + ", rect " + accessoryRect + ", list " + rows.ClientRectangle +
                                ", hit " + rows.IndexFromPoint(clickPoint) + ", popup disposed " + popup.IsDisposed + ").");
                        if (geometryProbe.SelectedItem != null)
                            throw new InvalidOperationException("The row accessory committed a selection.");
                        if (!popup.IsDisposed) throw new InvalidOperationException("The popup did not close after the accessory invoke.");
                    }
                    finally
                    {
                        if (popup != null && !popup.IsDisposed) popup.Close();
                    }
                    // Row-body clicks still commit; default pickers keep nine rows.
                    Form commitPopup = null;
                    try
                    {
                        geometryProbe.OpenPopupAt(cameraSelect, true);
                        commitPopup = Application.OpenForms.Cast<Form>().FirstOrDefault(
                            f => f != this && f.TopMost && f.FormBorderStyle == FormBorderStyle.None &&
                                f.Controls.OfType<FluxList>().Any());
                        var rows = commitPopup.Controls.OfType<FluxList>().First();
                        Rectangle firstRow = rows.GetItemRectangle(0);
                        SendMouseClick(rows, new Point(firstRow.Left + Ui.S(20), firstRow.Top + firstRow.Height / 2), false);
                        if (!object.Equals(geometryProbe.SelectedItem, geometryProbe.Items[0]))
                            throw new InvalidOperationException("A row-body click did not commit the model row.");
                        if (!commitPopup.IsDisposed) commitPopup.Close();
                        defaultProbe.OpenPopupAt(cameraSelect, true);
                        commitPopup = Application.OpenForms.Cast<Form>().FirstOrDefault(
                            f => f != this && f.TopMost && f.FormBorderStyle == FormBorderStyle.None &&
                                f.Controls.OfType<FluxList>().Any());
                        rows = commitPopup.Controls.OfType<FluxList>().First();
                        if (rows.Height != 9 * rowHeight)
                            throw new InvalidOperationException("Default picker did not keep the nine-row cap: height " + rows.Height + ".");
                    }
                    finally
                    {
                        if (commitPopup != null && !commitPopup.IsDisposed) commitPopup.Close();
                    }
                }
                finally
                {
                    geometryProbe.Dispose();
                    defaultProbe.Dispose();
                }
                cases.Add("voice model popup: five visible rows with scroll beyond, default pickers unchanged at nine, popups remain inside the display work area and gear accessory invokes without committing");

                // Guarded real rename: migration of identity references.
                string sourceModel = Path.Combine(probeDir, "hero.pth");
                File.WriteAllBytes(sourceModel, new byte[] { 1, 2, 3, 4 });
                voiceModelHistory.Clear();
                var heroEntry = RememberVoiceModel(sourceModel);
                voiceModelPath = sourceModel;
                var probeVoice = new IdentityVoice {
                    ModelReference = IdentityStore.PortableReference(root, sourceModel),
                    Pitch = 2.0, Formant = 0.5, IndexRate = 0.4 };
                var probeRecord = IdentityStore.Create("Voice model rename probe", Profiles.Neutral(), null, "Bare", probeVoice);
                string probeIdentityPath = IdentityStore.Save(root, probeRecord);
                probeIdentityPaths.Add(probeIdentityPath);
                if (VoiceIdentitiesUsingModel(sourceModel).Count != 1)
                    throw new InvalidOperationException("The reference scan did not find the probe identity.");
                RenameVoiceModelFile(heroEntry, "hero-renamed");
                string renamedModel = Path.Combine(probeDir, "hero-renamed.pth");
                if (!File.Exists(renamedModel) || File.Exists(sourceModel))
                    throw new InvalidOperationException("The guarded rename did not move the real file.");
                if (!VoicePathEqual(heroEntry.ModelPath, renamedModel) || !VoicePathEqual(voiceModelPath, renamedModel))
                    throw new InvalidOperationException("The guarded rename did not update the library entry and current path.");
                if (!VoicePathEqual(voiceModelHistory[0].ModelPath, renamedModel))
                    throw new InvalidOperationException("The guarded rename did not move the entry to the library front.");
                var migrated = IdentityStore.Load(probeIdentityPath, root);
                string migratedPath = IdentityStore.ResolveReference(root, migrated.Voice.ModelReference);
                if (!VoicePathEqual(migratedPath, renamedModel))
                    throw new InvalidOperationException("The guarded rename did not migrate the identity reference.");
                // Refusals: overwrite and missing source.
                string occupiedSource = Path.Combine(probeDir, "occupied.pth");
                string blockingTarget = Path.Combine(probeDir, "blocked.pth");
                File.WriteAllBytes(occupiedSource, new byte[] { 5 });
                File.WriteAllBytes(blockingTarget, new byte[] { 6 });
                var occupiedEntry = RememberVoiceModel(occupiedSource);
                try
                {
                    RenameVoiceModelFile(occupiedEntry, "blocked");
                    throw new InvalidOperationException("The guarded rename overwrote an existing file.");
                }
                catch (IOException) { }
                if (!File.Exists(occupiedSource) || !VoicePathEqual(occupiedEntry.ModelPath, occupiedSource))
                    throw new InvalidOperationException("The refused overwrite still mutated state.");
                var missingEntry = new VoiceModelEntry { ModelPath = Path.Combine(probeDir, "absent.pth") };
                try
                {
                    RenameVoiceModelFile(missingEntry, "anything");
                    throw new InvalidOperationException("The guarded rename accepted a missing source.");
                }
                catch (FileNotFoundException) { }
                cases.Add("voice model rename: real file move, identity-reference migration, current path/library update, overwrite and missing-source refusals");
            }
            finally
            {
                foreach (string identityFile in probeIdentityPaths)
                    try { if (File.Exists(identityFile)) File.Delete(identityFile); }
                    catch (IOException) { }
                try { if (Directory.Exists(probeDir)) Directory.Delete(probeDir, true); }
                catch (IOException) { }
                if (testPrefsFile != null && testPrefsFile != previousPrefs)
                {
                    try { File.Delete(testPrefsFile); } catch (IOException) { }
                    try { File.Delete(testPrefsFile + ".bak"); } catch (IOException) { }
                }
                testPrefsFile = previousPrefs;
                voiceModelPath = modelBackup;
                voiceIndexPath = indexBackup2;
                voiceModelHistory.Clear();
                voiceModelHistory.AddRange(historyBackup);
                FillVoiceModelBox();
            }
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

            bool tipTestRunBackup = testRun;
            string tipPrefsBackup = testPrefsFile;
            string tipPrefsProbe = Path.Combine(Path.GetTempPath(), "portal-tip-completion-" + Guid.NewGuid().ToString("N") + ".xml");
            MotionMode tipMotionBackup = Motion.Mode;
            try
            {
                testPrefsFile = tipPrefsProbe;
                testRun = false;
                Motion.ApplyMode(MotionMode.Living);
                Navigate("Studio");
                LayoutShell();
                Application.DoEvents();
                ShowFirstTip(TipSliderReset, "sample", cameraSelect);
                var completedTip = activeTip;
                if (completedTip == null || completedTip.IsDisposed)
                    throw new InvalidOperationException("Actionable first-run tip did not open outside the test suppression.");
                CompleteTip(TipSliderReset);
                if (!seenTips.Contains(TipSliderReset))
                    throw new InvalidOperationException("Completing a tip action did not count the tip as seen.");
                if (!completedTip.FadeOutInProgress)
                    throw new InvalidOperationException("Completing a tip action did not start the fade-out.");
                if (activeTip != null || activeTipId != null)
                    throw new InvalidOperationException("A completed tip remained registered as the active tip.");
                int tipWaitStarted = Environment.TickCount;
                while (!completedTip.IsDisposed && completedTip.Visible && Environment.TickCount - tipWaitStarted < 1000)
                {
                    Application.DoEvents();
                    System.Threading.Thread.Sleep(10);
                }
                if (!completedTip.IsDisposed && completedTip.Visible)
                    throw new InvalidOperationException("A completed tip did not finish fading out.");

                string replacementTip = "replacement_probe";
                seenTips.Remove(TipSliderReset);
                ShowFirstTip(TipSliderReset, "sample", cameraSelect);
                if (activeTip == null || activeTip.IsDisposed)
                    throw new InvalidOperationException("The replacement-lifecycle tip did not open.");
                ShowFirstTip(replacementTip, "sample", cameraSelect);
                if (activeTipId != replacementTip)
                    throw new InvalidOperationException("A replacement tip did not become the active tip.");
                if (seenTips.Contains(TipSliderReset))
                    throw new InvalidOperationException("Replacing a tip incorrectly counted it as seen.");
                CompleteTip(TipSliderReset);
                if (!seenTips.Contains(TipSliderReset))
                    throw new InvalidOperationException("Completing a replaced tip's action did not count it as seen.");
                if (activeTip == null || activeTip.IsDisposed || activeTipId != replacementTip)
                    throw new InvalidOperationException("Completing a replaced tip disturbed the visible replacement tip.");
                activeTip.Close();
                activeTip = null;
                activeTipId = null;
                pendingTips.Remove(replacementTip);
            }
            finally
            {
                if (activeTip != null && !activeTip.IsDisposed) activeTip.Close();
                activeTip = null;
                activeTipId = null;
                pendingTips.Remove(TipSliderReset);
                pendingTips.Remove("replacement_probe");
                seenTips.Remove(TipSliderReset);
                seenTips.Remove("replacement_probe");
                testRun = tipTestRunBackup;
                testPrefsFile = tipPrefsBackup;
                try { File.Delete(tipPrefsProbe); } catch (IOException) { }
                try { File.Delete(tipPrefsProbe + ".bak"); } catch (IOException) { }
                Motion.ApplyMode(tipMotionBackup);
            }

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
            probe.PopupTipSatisfied = row => row == probe.Items[1];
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
                        f.Controls.OfType<FluxList>().Any());
                if (popup == null) throw new InvalidOperationException("Camera picker popup did not open.");
                var tabs = popup.Controls.OfType<FluxSegmented>().FirstOrDefault();
                var rows = popup.Controls.OfType<FluxList>().FirstOrDefault();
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

                probe.OpenPopupAt(cameraSelect, true);
                popup = Application.OpenForms.Cast<Form>().FirstOrDefault(
                    f => f != this && f.TopMost && f.Visible && f.FormBorderStyle == FormBorderStyle.None &&
                        f.Controls.OfType<FluxList>().Any());
                if (popup == null) throw new InvalidOperationException("Camera picker popup did not reopen for the completion proof.");
                var completionBubble = popup.OwnedForms.OfType<FluxTipBubble>().FirstOrDefault();
                rows = popup.Controls.OfType<FluxList>().FirstOrDefault();
                if (completionBubble == null || rows == null)
                    throw new InvalidOperationException("Camera picker completion proof is missing its tip or row list.");
                rows.SelectedIndex = 0;
                SendMessage(rows.Handle, 0x0100, (IntPtr)(int)Keys.Enter, IntPtr.Zero); // WM_KEYDOWN
                if (!completionBubble.FadeOutInProgress)
                    throw new InvalidOperationException("Committing the suggested picker row did not start the tip fade-out.");
                if (!ReferenceEquals(completionBubble.Owner, this))
                    throw new InvalidOperationException("A completing picker tip did not re-owner to the main window for its fade-out. Mode=" + Motion.Mode + " disposed=" + completionBubble.IsDisposed + " portalVisible=" + Visible);
                int fadeWaitStarted = Environment.TickCount;
                while (!completionBubble.IsDisposed && completionBubble.Visible && Environment.TickCount - fadeWaitStarted < 1000)
                {
                    Application.DoEvents();
                    System.Threading.Thread.Sleep(10);
                }
                if (!completionBubble.IsDisposed && completionBubble.Visible)
                    throw new InvalidOperationException("A completing picker tip did not finish fading out.");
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
            if (CameraPickerWidth(500, Ui.S(340), 1920) != 500 + Ui.S(54))
                throw new InvalidOperationException("Long camera endpoint text did not widen the picker popup by its measured extent.");
            if (CameraPickerWidth(100, Ui.S(340), 1920) != Ui.S(340))
                throw new InvalidOperationException("Ordinary camera endpoint text changed the baseline picker width.");
            if (CameraPickerWidth(4000, Ui.S(340), 1024) > 1024 - Ui.S(12))
                throw new InvalidOperationException("Camera picker popup width escaped the monitor work area.");
            cases.Add("camera picker: MSMF/DSHOW tab ordering, long-endpoint popup measurement with work-area clamp, first-run tip once-only lifecycle, action-completion fade-out, tips preference round trip + legacy defaults");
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
                if (Registry.Params.Length != 166)
                    throw new InvalidOperationException("Registry holds " + Registry.Params.Length +
                        " parameters, expected 166.");
                if (Registry.Subsystem("neotrix_geometry").Length != 19 ||
                    Profiles.Eyes.Length != 37 || Registry.Subsystem("philtrix").Length != 5 ||
                    Registry.Subsystem("liptrix").Length != 6 || Registry.Subsystem("neotrix_complexion").Length != 8 ||
                    Registry.Subsystem("cosmetrix").Length != 62 ||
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
                cases.Add("registry: 166 parameters, exact group counts and non-zero neutrals");
                cases.Add("spectrix: companion registry covers all 166 controls and canonical anatomy fixtures resolve");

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
                    "{\"schema_version\":1,\"eye_width\":201}", "{\"schema_version\":1,}" })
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

                var terminatingEngine = engine;
                engine.TerminateForValidation();
                await Until(() => !ReferenceEquals(engine, terminatingEngine), 8000, "worker termination");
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
                // The occlusion phases validate fail-closed blackout mechanics;
                // pin the Balanced output policy so the harness is independent
                // of the product default.
                ApplyOutputPolicy(OutputPolicy.Balanced, continuityHoldMs);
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
                    StageWindowMean(metrics, "philtrum_geometry") >= 0 &&
                    StageWindowMean(metrics, "lip_geometry") >= 0 &&
                    "active".Equals(Convert.ToString(EffectiveStage(metrics, "philtrix"))) &&
                    "active".Equals(Convert.ToString(EffectiveStage(metrics, "liptrix"))) &&
                    "active".Equals(Convert.ToString(EffectiveStage(metrics, "ocular"))),
                    15000, "cosmetic stages under edge motion");
                if (MetricInt("roi_calls") <= 0 || MetricDouble("roi_pixel_ratio") <= 0 ||
                    MetricDouble("roi_pixel_ratio") >= 1 || MetricInt("roi_pixels") >= MetricInt("full_pixels"))
                    throw new InvalidOperationException("roi_bucket counters do not prove reduced compositor work: calls=" +
                        MetricInt("roi_calls") + " ratio=" + metrics["roi_pixel_ratio"]);
                cases.Add("PHILTRIX/LIPTRIX/OCULATRIX/crease active; nested anatomy stages, real ocular stage and roi counters verified");

                // An extreme pose can legitimately refuse before the scripted
                // gap. Require a verified single face after the complete sweep,
                // then observe the planned blackout and the actual return.
                await Until(() => preview.Frame != null && output.HasFrame &&
                    !preview.IsHeldFrame && preview.FrameSequence >= 22 * fps,
                    60000, "post-sweep single-face reference");
                await Until(() => preview.Frame == null && !output.HasFrame &&
                    (preview.Caption == "Tracking lost" || preview.Caption == "No verified face replacement"),
                    90000, "edge-motion tracking loss");
                AssertBlackOutput();
                await Until(() => preview.Frame != null && output.HasFrame && !preview.IsHeldFrame &&
                    preview.FrameSequence >= 26.2 * fps, 20000, "edge-motion recovery");
                cases.Add("verified sequence " + preview.FrameSequence + " after the scheduled 25-26.2 s loss");
                if (MetricInt("wire_invalid") != 0)
                    throw new InvalidOperationException("Wire invalid frames under edge motion.");
                cases.Add("edge-motion occlusion + recovery clean, zero wire-invalid frames");

                // 4 — modeless Session diagnostics while streaming.
                OpenSessionDiagnostics();
                await Task.Delay(2200);
                if (diagForm == null || diagForm.IsDisposed)
                    throw new InvalidOperationException("Session diagnostics window did not open.");
                bool sections = false;
                var diagnosticsWindow = diagForm as FluxTextWindow;
                var box = diagnosticsWindow != null ? diagnosticsWindow.Content : null;
                if (box != null && box.Text.Contains("THROUGHPUT") &&
                    box.Text.Contains("RESOURCES & EXECUTION PROFILE"))
                    sections = true;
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

                // Death-is-final here: the transport benchmark ends at
                // termination, and the relaunch path is proven in --test.
                WarmRestartMax = 0;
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

        private async Task ObservatoryTest(string folder)
        {
            var checks = new List<string>();
            Action<bool,string> check = (ok,name) => {
                if (!ok) throw new InvalidOperationException(name);
                checks.Add(name);
            };
            Directory.CreateDirectory(folder);
            string result = Path.Combine(folder,"verdict.json");
            var json = new JavaScriptSerializer();
            try {
                check(monitor==null && observatoryWindow==null,"default off");
                Navigate("Advanced");
                for (int i=0;i<10;i++) {
                    OpenObservatory();
                    var active=observatoryWindow;
                    OpenObservatory();
                    if (active==null || active!=observatoryWindow) throw new InvalidOperationException("duplicate window");
                    active.Close();
                    if (monitor==null || !active.IsDisposed) throw new InvalidOperationException("close lost state");
                    DisableObservatory();
                }
                check(monitor==null,"ten enable, reopen, close and disable cycles");
                OpenObservatory();
                var m=monitor;
                var live=CurrentFacts(m);
                string sentinel="SECRET_/private/name.pth?key=ABC";
                var raw=new Dictionary<string,object> {
                    {"capture_requested",60},{"capture_negotiated",30},{"capture_interval",30.0},
                    {"capture_state","streaming"},{"window_seconds",1.02},{"processed",13.0},
                    {"sent",13},{"processing_p95",49.2},{"manual_camera_bypass",false},{"split_compare",false},
                    {"manual_camera_fps",0},{"live_camera_fps",0},{"split_reference_fps",0},{"held_active",false},
                    {"live_camera_active",false},{"identity_transition_active",false},{"wire_accepted_fps",13},
                    {"requested_revision",2},{"applied_revision",2},{"applied_revision_csharp",2},
                    {"avatar_generation",1},{"expected_avatar_generation",1},{"applied_avatar_generation_csharp",1},
                    {"transport_mode","shm"},{"restoration_provider",sentinel},{"capture_backend",new string('x',50000)},
                    {"capture_format",sentinel},{"effective_config",new Dictionary<string,object>{{sentinel,sentinel}}},
                    {"worker_cpu_cores",Double.PositiveInfinity},{"gpu_percent",Double.NaN},{"gpu_vram_used_mib",-1},
                    {"last_rejected_command",sentinel},{"wire_invalid",false},{"age95","123"},
                    {"studio_paint_unique_fps",11},{"studio_paint_held_fps",1},{"studio_paint_total_fps",14},
                    {"output_policy","Adaptive"},{"shm_drops",2},{sentinel,new byte[123]}
                };
                m.Components["sharing"]="metadata missing";
                check(m.Findings(live,m.Windows).Any(x=>Equals(x["rule"],"sharing.unavailable")),"idle missing metadata");
                m.Components["sharing"]="helper missing";
                check(m.Findings(live,m.Windows).Any(x=>Equals(x["rule"],"sharing.unavailable")),"missing helper separate from metadata");
                m.Components["sharing"]="uploads off";
                check(!m.Findings(live,m.Windows).Any(x=>Equals(x["rule"],"sharing.unavailable")),"disabled sharing is not failure");
                m.Components["voice"]="incompatible";
                check(m.Findings(live,m.Windows).Any(x=>Equals(x["rule"],"voice.incompatible")),"incompatible component");
                ComponentSnapshot(m);
                m.Begin(Observatory.Work.generated_replay,false,false);
                m.Origin-=10000;
                live["studio_visible"]=true;
                Func<string,bool> found=rule=>m.Findings(live,m.Windows).Any(x=>Equals(x["rule"],rule));
                long ts=Observatory.Now;
                for (int i=5;i>=1;i--) m.Sample(raw,1.01,.98,live,ts-i*1000);
                var w=m.Latest;
                check(w!=null && Equals(w["worker_s"],1.01) && Equals(w["wire_s"],.98) && Equals(w["ui_s"],1.02),"independent intervals");
                check(Equals(w["studio_repeat_fps"],2.0) && Equals(w["transformed_fps"],13.0) &&
                    Equals(w["shm_drops"],2.0) && w["clean_paint_unique_fps"]==null,"role, legacy and repeat accounting");
                check(w["age95"]==null && w["wire_invalid"]==null && w["worker_cpu_cores"]==null &&
                    w["gpu_percent"]==null && w["gpu_vram_used_mib"]==null && Equals(w["backend"],"unknown"),"malformed and nonfinite data withdrawn");
                check(found("camera.mode") && found("processing.pressure"),"mismatch and sustained pressure");
                raw["applied_revision_csharp"]=1;
                m.Sample(raw,1,1,live,ts-800);
                check(!found("processing.pressure"),"out-of-order ACK suppresses inference");
                raw["applied_revision_csharp"]=2;
                raw["capture_interval"]=16;
                for (int i=6;i>=3;i--) m.Sample(raw,1,1,live,ts-i*100);
                check(found("capture.low") && !found("processing.pressure"),"acquisition below negotiated pace");
                m.Last-=4000;
                check(found("worker.silent") && !found("capture.low"),"stale windows withdraw diagnosis");
                m.Sample(raw,1,1,live,ts-100);
                check(m.Gaps==1 && !found("capture.low"),"gap resets screen");
                live["studio_held"]=true; live["reason"]=Observatory.Refusal("Waiting for CAMTRIX");
                check(found("surface.hold") && Equals(live["reason"],"camera_stall"),"camera hold classified");
                m.Gates(false,true); m.Gates(true,true);
                check(found("output.cut") && !found("output.barrier"),"cut supersedes barrier");
                m.Gates(false,true);
                check(found("output.barrier"),"barrier survives cut release");
                m.Gates(false,false);
                m.Death(true);
                check(m.Worker==2 && m.Latest==null && found("worker.fault"),"worker boundary retires previous evidence");
                m.Sample(null,1,1,live,ts-5);
                check(m.Errors==1,"adapter exception contained");
                m.Begin(Observatory.Work.generated_replay,false,false);
                m.Origin-=130000;
                ts=Observatory.Now;
                live=CurrentFacts(m);
                for (int i=125;i>=0;i--) {
                    m.Sample(raw,1.01,.98,live,ts-900*i);
                    m.Record(Observatory.Code.transport_invalid);
                    m.Record(Observatory.Code.transport_expired);
                }
                m.Record(Observatory.Code.output_cut_on);
                for (int i=0;i<400;i++) m.Record(i%2==0 ? Observatory.Code.transport_invalid : Observatory.Code.transport_expired);
                check(m.Windows.Count==120 && m.Events.Count<=256 && m.Evictions>0 &&
                    m.Events.Any(e=>e.Id==Observatory.Code.output_cut_on),"bounded history and reserved integrity events");
                var draft=m.Freeze(CurrentFacts(m),120,true,true);
                check(draft.Bytes<=262144 && !draft.Json.Contains("SECRET") && !draft.Markdown.Contains("SECRET") &&
                    !draft.Json.Contains("effective_config") && !draft.Json.Contains("last_rejected_command"),"adversarial nested private fields and size limit");
                var decoded=json.Deserialize<Dictionary<string,object>>(draft.Json);
                check(Equals(decoded["schema"],"fluxform.support/1.0") && draft.Json.Contains("\"truncated\":true"),"schema and overflow re-projection");
                var small=m.Freeze(CurrentFacts(m),15,false,false);
                check(!small.Json.Contains("\"events\":") && !small.Json.Contains("gpu_percent"),"optional sections excluded");
                string temp=Path.Combine(folder,Guid.NewGuid().ToString("N")+".json");
                m.End(); draft.Save(temp,true);
                bool refused=false;
                try { draft.Save(temp,false); } catch (IOException) { refused=true; }
                check(refused && File.ReadAllText(temp)==draft.Json && Directory.GetFiles(folder,".flux-*.tmp").Length==0,"collision refusal, exact frozen bytes and cleanup");
                File.Delete(temp);
                refused=false;
                try { draft.Save(Path.Combine(temp,"missing.json"),true); } catch (IOException) { refused=true; }
                check(refused && !File.Exists(temp),"write failure leaves no artifact");
                DisableObservatory();
                Navigate("Studio");
                PreviewSupport();
                supportPreview.Close();
                check(monitor==null && supportPreview==null,"ordinary report cancel stays off");
                OpenObservatory();
                m=monitor;
                // Use an explicit, non-neutral test sculpt across restart. The product's
                // neutral demo overlay is only synthesized at Start, not on relaunch.
                geometry=Profiles.Neutral();
                geometry["jaw_width"]=-32;
                OpenOutput();
                Start(true);
                await Until(()=>m.Latest!=null && output.HasFrame && metricsUpdates>=2,16000,"monitored synthetic startup");
                check(m.Latest["transformed_fps"]==null && m.Latest["worker_s"]==null && m.Latest["demo_sent_fps"]!=null,"synthetic worker omits incompatible measures");
                check(MetricRowCreated==null && metricHistory.Count>=2,"ordinary history preserved");
                observatoryWindow.UpdateView();
                CaptureHandle(observatoryWindow.Handle,Path.Combine(folder,"overview.png"));
                observatoryWindow.SelectPage(1);
                CaptureHandle(observatoryWindow.Handle,Path.Combine(folder,"runtime.png"));
                PreviewSupport();
                await Task.Delay(250);
                check(supportPreview.MatchesDraft(true) && supportPreview.MatchesDraft(false),"both previews match frozen text");
                CaptureHandle(supportPreview.Handle,Path.Combine(folder,"report.png"));
                CloseDraft();
                var normalSize=observatoryWindow.Size;
                observatoryWindow.Size=observatoryWindow.MinimumSize;
                observatoryWindow.SelectPage(0);
                CaptureHandle(observatoryWindow.Handle,Path.Combine(folder,"compact.png"));
                observatoryWindow.Size=normalSize;
                int delay=CleanOutputHost.VideoDelayMs;
                CleanOutputHost.VideoDelayMs=1200;
                await Until(()=>output.DelayQueuedFrames>0,5000,"delay queue fill");
                var original=engine;
                m.Failed();
                TogglePrivacyCut();
                await Until(()=>!output.HasFrame && output.DelayQueuedFrames==0,2500,"privacy queue retirement");
                AssertBlackOutput();
                check(m.Cut && privacyCut && VoiceProgramMutedEffective && ReferenceEquals(original,engine),"privacy blackout with observer failure");
                TogglePrivacyCut();
                CleanOutputHost.VideoDelayMs=delay;
                await Until(()=>output.HasFrame && !m.Cut,8000,"release");
                check(m.Events.Any(e=>e.Id==Observatory.Code.output_cut_on) && m.Events.Any(e=>e.Id==Observatory.Code.output_cut_off),"immediate protection transitions");
                observatoryWindow.SelectPage(3);
                await Task.Delay(160);
                CaptureHandle(observatoryWindow.Handle,Path.Combine(folder,"integrity.png"));
                original.TerminateForValidation();
                await Until(()=>m.Worker==2 && engine!=null && !ReferenceEquals(original,engine),10000,"worker restart");
                await Until(()=>m.Latest!=null && output.HasFrame,15000,"replacement worker");
                check(!m.Fault && m.Events.Any(e=>e.Id==Observatory.Code.worker_replaced),"worker death and recovery");
                Stop();
                check(m.Stopped && m.Windows.Count>0,"stop retains labeled history");
                PreviewSupport();
                DisableObservatory();
                check(monitor==null && supportPreview==null && observatoryWindow==null,"disable retires preview and UI");
                File.WriteAllText(result,json.Serialize(new { result="passed",checks }));
            } catch(Exception error) {
                File.WriteAllText(result,json.Serialize(new { result="failed",checks,error=error.ToString() }));
                Environment.ExitCode=2;
            } finally { Close(); }
        }

        // Generated replay qualification only. No observer registration in ordinary use.
        // Read existing paint metadata on the Clean STA, never the bitmap. A bounded,
        // single-writer buffer avoids extra per-row IO and preserves the actual cohort.
        private async Task ObservatoryPilot(string result, int seconds, string mode)
        {
            if (seconds<1 || seconds>180) throw new ArgumentOutOfRangeException("seconds");
            var field=typeof(CleanOutputHost).GetField("surface",System.Reflection.BindingFlags.Instance | System.Reflection.BindingFlags.NonPublic);
            var surface=(VideoSurface)field.GetValue(output);
            var ticks=new long[65536];
            var ages=new double[ticks.Length];
            int count=0;
            Action paint=delegate {
                long now=Stopwatch.GetTimestamp(), captured=surface.CaptureQpc;
                int n=count;
                if (n<ticks.Length) {
                    ticks[n]=now;
                    ages[n]=captured>0 && now>=captured ? (now-captured)*1000.0/Stopwatch.Frequency : -1;
                }
                System.Threading.Volatile.Write(ref count,n+1);
            };
            long first=output.TotalUniquePaints, start=Stopwatch.GetTimestamp(), end, last;
            var cadence=new List<double>();
            long previous=start;
            int updates=metricsUpdates;
            double before=GC.GetTotalMemory(false)/1048576.0;
            surface.UniquePainted+=paint;
            try {
                do {
                    await Task.Delay(100);
                    long now=Stopwatch.GetTimestamp();
                    cadence.Add((now-previous)*1000.0/Stopwatch.Frequency);
                    previous=now;
                } while (previous-start < seconds*Stopwatch.Frequency);
                end=Stopwatch.GetTimestamp(); last=output.TotalUniquePaints;
            } finally { surface.UniquePainted-=paint; }
            int nPaints=System.Threading.Volatile.Read(ref count);
            if (nPaints>ticks.Length || nPaints==0 || monitor!=null && monitor.Errors>0 ||
                (mode=="hidden" || mode=="visible") && monitor==null)
                throw new InvalidOperationException("Pilot coverage failed.");
            var cohort=Enumerable.Range(0,nPaints).Where(i=>ticks[i]>=start && ticks[i]<end).Select(i=>ages[i]).ToList();
            var valid=cohort.Where(x=>x>=0).ToList();
            var samples=metricHistory.Where(x=>(long)x["telemetry_qpc"]<=end &&
                (long)x["telemetry_qpc"]-Convert.ToDouble(x["window_seconds"])*Stopwatch.Frequency>=start).ToList();
            if (samples.Count==0 || valid.Count==0) throw new InvalidOperationException("No complete samples.");
            var measures=new Dictionary<string,object>();
            foreach (string key in new[]{"gui_cpu_cores","worker_cpu_cores","working_set_mib","managed_mib","gpu_percent",
                "gpu_vram_used_mib","wire_received_fps","wire_accepted_fps","clean_paint_cost_mean_ms","gdi_objects","process_handles"}) {
                var data=samples.Where(r=>r.ContainsKey(key) && r[key]!=null).Select(r=>Convert.ToDouble(r[key])).ToList();
                measures[key]=data.Count==0 ? null : (object)data.Average();
            }
            var r0=samples[0];
            bool stable=samples.All(r=>new[]{"transport_mode","overlap_effective","restoration_provider","applied_revision",
                "avatar_generation","output_policy","composite_effective"}.All(k=>Equals(r[k],r0[k])) &&
                Equals(r["held_active"],false) && Equals(r["live_camera_active"],false) && Equals(r["split_compare"],false) &&
                Equals(r["identity_transition_active"],false) && Convert.ToDouble(r["wire_invalid"])==0 &&
                Convert.ToDouble(r["wire_expired"])==0);
            double elapsed=(end-start)/(double)Stopwatch.Frequency;
            File.WriteAllText(result+".pilot.json",new JavaScriptSerializer().Serialize(new {
                mode=Observatory.Token(mode,"off","hidden","visible"),elapsed, width,height,fps, stable,
                transport=r0["transport_mode"],overlap=r0["overlap_effective"],provider=r0["restoration_provider"],
                revision=r0["applied_revision"],policy=r0["output_policy"],compositor=r0["composite_effective"],
                complete_ui_rows=samples.Count, row_updates=metricsUpdates-updates, retained=metricHistory.Count,
                unique=cohort.Count, counter_delta=last-first, measured=valid.Count, unique_fps=cohort.Count/elapsed,
                paint_age_p95_ms=MetricMath.Percentile(valid,95), ui_100ms_interval_p95=MetricMath.Percentile(cadence,95),
                ui_100ms_interval_p99=MetricMath.Percentile(cadence,99), heap_before_mib=before, means=measures,
                rejected=samples.Sum(r=>Convert.ToDouble(r["wire_invalid"])), expired=samples.Sum(r=>Convert.ToDouble(r["wire_expired"])),
                mixed_overwrites=samples.Sum(r=>Convert.ToDouble(r["wire_overwritten"]))
            }));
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
                bool benchCuesExpanded = Environment.GetEnvironmentVariable("FLUXFORM_BENCH_CUES") == "1";
                bool benchVoiceStrip = Environment.GetEnvironmentVariable("FLUXFORM_BENCH_VOICE_STRIP") == "1";
                bool benchLookCollapsed = Environment.GetEnvironmentVariable("FLUXFORM_BENCH_LOOK_COLLAPSED") == "1";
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
                if (benchLookCollapsed) lookInspectorCollapsed = true;
                if (benchCuesExpanded)
                {
                    directorCuesExpanded = true;
                    RefreshDirectorCues();
                    UpdateDirectorCueToggle();
                }
                if (benchVoiceStrip)
                {
                    // Expanded-row performance instrumentation is injected at
                    // the presenter boundary only.  It does not synthesize
                    // telemetry, start a voice host or alter production state.
                    voiceStrip.SetPresentation(new VoiceStudioStrip.Presentation {
                        Status = "Voice converting", Model = "Benchmark fixture", InputAvailable = true, OutputAvailable = true,
                        InputDb = -20, OutputDb = -23, InputPeakDb = -8, OutputPeakDb = -10, LatencyMs = 88 });
                    voiceStripShown = true;
                }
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
                bool pilot = Environment.GetEnvironmentVariable("FLUXFORM_BENCH_PAINT_PILOT")=="1";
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
                    if (!pilot) MetricRowCreated += sink;
                    try
                    {
                        partial.WriteLine(rowSerializer.Serialize(new {
                            type = "header", width, height, fps, warmup, duration,
                            schedulerPriority, schedulerAffinity, compositorMode,
                            replayEdgeMotion, gpen, benchCuesExpanded, benchVoiceStrip, benchLookCollapsed,
                            qpcFrequency = Stopwatch.Frequency,
                            format = "one JSON object per line; row events are authoritative full-fidelity telemetry" }));
                        partial.Flush();
                        mark("session_starting");
                        // Test-only arms. Never consumed on an ordinary launch.
                        string observation = Environment.GetEnvironmentVariable("FLUXFORM_BENCH_OBSERVATORY");
                        if (observation == "hidden") EnableMonitor();
                        if (observation == "visible") OpenObservatory();
                        Start(false);
                        await Until(() => preview.Frame != null && output.HasFrame, 90000,
                            "benchmark session frame");
                        firstFrameQpc = Stopwatch.GetTimestamp();
                        mark("first_frame");
                        readyQpc = firstFrameQpc;
                        await Task.Delay(warmup * 1000);
                        activeStartQpc = Stopwatch.GetTimestamp();
                        mark("active_start");
                        if (pilot) await ObservatoryPilot(result,duration,observation);
                        else for (int elapsed = 0; elapsed < duration; elapsed++)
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
                        if (monitor != null)
                        {
                            var draft = monitor.Freeze(CurrentFacts(monitor), 60, true, true);
                            draft.Save(result + ".support.json", true);
                            draft.Save(result + ".support.md", false);
                            if (observatoryWindow != null)
                            {
                                observatoryWindow.SelectPage(0);
                                CaptureHandle(observatoryWindow.Handle, result + ".overview.png");
                                observatoryWindow.SelectPage(1);
                                CaptureHandle(observatoryWindow.Handle, result + ".runtime.png");
                            }
                        }
                    }
                    finally { MetricRowCreated -= sink; }
                }
                WarmRestartMax = 0;
                if (engine != null) engine.TerminateForValidation();
                await Until(() => engine == null, 10000, "benchmark stop");
                File.WriteAllText(result, new JavaScriptSerializer { MaxJsonLength = int.MaxValue }.Serialize(new {
                    result = "passed",
                    config = new { width, height, fps, schedulerPriority, schedulerAffinity,
                        compositorMode, warmup, duration, replayEdgeMotion, gpen,
                        benchCuesExpanded, benchVoiceStrip, benchLookCollapsed,
                        readyQpc, firstFrameQpc, activeStartQpc, activeEndQpc,
                        qpcFrequency = Stopwatch.Frequency,
                        rows_ndjson = partialPath, streamed_rows = streamedRows,
                        active_window_rule = pilot ? "Dedicated unique-paint pilot. Use paired .pilot.json, no NDJSON rows." : "NDJSON row events are authoritative; select rows whose telemetry_qpc endpoint lies inside [activeStartQpc, activeEndQpc] using the active_start/active_end markers" },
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

        // PRISMATIX IX resource-retention evidence.  The cycle deliberately
        // exercises the adaptive shell rather than creating a synthetic leak:
        // resize classes, dense/header geometry, two-line footer geometry,
        // inspector collapse/restore, DIRECTOR expansion and VOXTRIX row
        // visibility all repeat through the production layout path.  Warm-up
        // pays one-time font/cache/control initialization before baseline.
        private async Task StudioResourceTest(string result)
        {
            try
            {
                Func<int> controlCount = () => {
                    int count = 0;
                    Action<Control> walk = null;
                    walk = parent => {
                        if (parent == null) return;
                        count++;
                        foreach (Control child in parent.Controls) walk(child);
                    };
                    walk(this);
                    return count;
                };
                Func<Dictionary<string, object>> sample = () => {
                    var process = CurrentProcess();
                    process.Refresh();
                    return new Dictionary<string, object> {
                        { "gdi_objects", GetGuiResources(process.Handle, 0) },
                        { "user_objects", GetGuiResources(process.Handle, 1) },
                        { "process_handles", process.HandleCount },
                        { "managed_mib", Math.Round(GC.GetTotalMemory(false) / 1048576.0, 3) },
                        { "working_set_mib", Math.Round(process.WorkingSet64 / 1048576.0, 3) },
                        { "gc_gen0", GC.CollectionCount(0) },
                        { "gc_gen1", GC.CollectionCount(1) },
                        { "gc_gen2", GC.CollectionCount(2) },
                        { "control_count", controlCount() }
                    };
                };
                Func<int, bool, bool, bool, Task> presentState = async (sizeIndex, cues, voice, collapsed) => {
                    var sizes = new[] {
                        new Size(Ui.S(1280), Ui.S(720)),
                        new Size(Ui.S(1024), Ui.S(768)),
                        new Size(Ui.S(760), Ui.S(420)) };
                    ClientSize = sizes[sizeIndex % sizes.Length];
                    Navigate("Studio");
                    lookInspectorCollapsed = collapsed;
                    directorCuesExpanded = cues;
                    voiceStripShown = voice;
                    if (voice)
                        voiceStrip.SetPresentation(new VoiceStudioStrip.Presentation {
                            Status = "Voice converting", Model = "Resource fixture", InputAvailable = true, OutputAvailable = true,
                            InputDb = -24, OutputDb = -27, InputPeakDb = -10, OutputPeakDb = -12, LatencyMs = 92 });
                    UpdateDirectorCueToggle();
                    LayoutShell();
                    Refresh();
                    Application.DoEvents();
                    await Task.Delay(2);
                };

                // Run a complete unmeasured pass first.  The first pass is not
                // evidence: WinForms, the thread pool and the messaging runtime
                // may perform one-time lazy initialization there and acquire a
                // small bounded set of process handles.  The measured pass below
                // is the leak verdict; it must not confuse that bounded runtime
                // warm-up with retention caused by repeated Studio restructuring.
                const int warmupCycles = 50;
                for (int warm = 0; warm < warmupCycles; warm++)
                    await presentState(warm % 3, warm % 2 == 0, warm % 4 < 2, warm % 3 == 0);
                await presentState(0, false, false, false);
                GC.Collect();
                GC.WaitForPendingFinalizers();
                GC.Collect();
                await Task.Delay(250);
                var baseline = sample();
                var samples = new List<object>();

                const int cycles = 50;
                for (int cycle = 0; cycle < cycles; cycle++)
                {
                    await presentState(cycle % 3, cycle % 2 == 0, cycle % 4 < 2, cycle % 3 == 0);
                    if ((cycle + 1) % 10 == 0)
                    {
                        var row = sample();
                        row["cycle"] = cycle + 1;
                        samples.Add(row);
                    }
                }

                await presentState(0, false, false, false);
                GC.Collect();
                GC.WaitForPendingFinalizers();
                GC.Collect();
                await Task.Delay(500);
                Application.DoEvents();
                var settled = sample();

                Func<string, int> integer = key => Convert.ToInt32(settled[key], CultureInfo.InvariantCulture);
                Func<string, int> baselineInteger = key => Convert.ToInt32(baseline[key], CultureInfo.InvariantCulture);
                int gdiGrowth = integer("gdi_objects") - baselineInteger("gdi_objects");
                int userGrowth = integer("user_objects") - baselineInteger("user_objects");
                int handleGrowth = integer("process_handles") - baselineInteger("process_handles");
                int controlGrowth = integer("control_count") - baselineInteger("control_count");
                double managedGrowth = Convert.ToDouble(settled["managed_mib"], CultureInfo.InvariantCulture) -
                    Convert.ToDouble(baseline["managed_mib"], CultureInfo.InvariantCulture);
                bool passed = gdiGrowth <= 2 && userGrowth <= 2 && handleGrowth <= 5 &&
                    controlGrowth == 0 && managedGrowth <= 4.0;
                File.WriteAllText(result, new JavaScriptSerializer { MaxJsonLength = int.MaxValue }.Serialize(new {
                    result = passed ? "passed" : "failed",
                    cycles,
                    warmup_cycles = warmupCycles,
                    state_operations_per_cycle = "resize class + DIRECTOR visibility + VOXTRIX visibility + inspector collapse/restore",
                    baseline,
                    samples,
                    settled,
                    growth = new {
                        gdi_objects = gdiGrowth,
                        user_objects = userGrowth,
                        process_handles = handleGrowth,
                        control_count = controlGrowth,
                        managed_mib = Math.Round(managedGrowth, 3),
                        thresholds = new { gdi_objects = 2, user_objects = 2, process_handles = 5, control_count = 0, managed_mib = 4.0 }
                    },
                    method = "post-GC settled process counts after 50 production-layout cycles; working set recorded but not used as a leak verdict because Windows may trim it independently"
                }));
                if (!passed) Environment.ExitCode = 2;
            }
            catch (Exception exception)
            {
                File.WriteAllText(result, new JavaScriptSerializer().Serialize(new {
                    result = "failed", error = exception.ToString() }));
                Environment.ExitCode = 2;
            }
            finally { Close(); }
        }
    }
}
