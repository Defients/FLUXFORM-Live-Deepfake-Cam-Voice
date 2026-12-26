using System;
using System.Collections.Generic;
using System.Diagnostics;
using System.Drawing;
using System.Globalization;
using System.IO;
using System.Linq;
using System.Threading.Tasks;
using System.Web.Script.Serialization;
using System.Windows.Forms;

namespace Fluxform
{
    internal sealed partial class Portal
    {
        private int metricsUpdates;
        private int frameUpdatePosted;
        private static double guiCpuBaselineSeconds = -1;
        private static long guiCpuBaselineStamp;
        private static bool guiAffinityCaptured;
        private static long guiInitialAffinityMask;
        private static Process currentProcess;

        // Process.GetCurrentProcess() returns a finalizable object that owns an
        // OS handle once process properties are read.  Telemetry samples once
        // per second, so constructing a new instance there creates a sawtooth
        // handle pileup between GCs.  The process identity never changes; keep
        // one instance for the application lifetime.
        private static Process CurrentProcess()
        {
            if (currentProcess == null) currentProcess = Process.GetCurrentProcess();
            return currentProcess;
        }
        private string guiSchedulerNote;
        private long heldSince;
        private string holdReason;
        // Benchmark-only observer invoked synchronously when a complete row is
        // materialized.  Long-running evidence can therefore stream to disk
        // without forcing metricHistory to grow beyond the interactive bound.
        private event Action<Dictionary<string, object>> MetricRowCreated;

        private void QueueFrameUpdate()
        {
            if (System.Threading.Interlocked.Exchange(ref frameUpdatePosted, 1) != 0)
                return;
            try
            {
                BeginInvoke(new Action(() => {
                    System.Threading.Interlocked.Exchange(ref frameUpdatePosted, 0);
                    Poll();
                }));
            }
            catch (InvalidOperationException)
            {
                System.Threading.Interlocked.Exchange(ref frameUpdatePosted, 0);
            }
        }
        private double decodeMs, transferMs, studioAgeMs;
        private string replayWorker, replayTarget;
        private bool replayEdgeMotion;

        // The stock UNLEASHED comparator is one high-priority/affinity-managed
        // process containing both inference and display.  FLUXFORM splits those
        // roles across the Python worker and this GUI; a parity scheduler profile
        // must therefore apply to both sides rather than only the worker.
        private void ApplyGuiScheduler(string priority, string affinity)
        {
            var process = CurrentProcess();
            if (!guiAffinityCaptured)
            {
                guiInitialAffinityMask = process.ProcessorAffinity.ToInt64();
                guiAffinityCaptured = true;
            }
            guiSchedulerNote = null;
            ProcessPriorityClass priorityClass;
            if (priority == "normal") priorityClass = ProcessPriorityClass.Normal;
            else if (priority == "above_normal") priorityClass = ProcessPriorityClass.AboveNormal;
            else if (priority == "high") priorityClass = ProcessPriorityClass.High;
            else if (priority == "realtime")
                throw new InvalidOperationException("Scheduler priority 'realtime' is rejected — choose normal, above_normal or high.");
            else throw new InvalidOperationException("Scheduler priority must be normal, above_normal or high.");
            try { process.PriorityClass = priorityClass; }
            catch (Exception error) { guiSchedulerNote = "GUI priority request failed: " + error.Message; }

            long initial = guiInitialAffinityMask;
            long target = initial;
            if (affinity == "os") target = initial;
            else if (affinity == "unleashed" || affinity == "first_16") target = initial & 0xFFFF;
            else if (affinity == "first_8") target = initial & 0xFF;
            else if (affinity.StartsWith("0x", StringComparison.OrdinalIgnoreCase))
            {
                try { target = Convert.ToInt64(affinity.Substring(2), 16) & initial; }
                catch (FormatException) { throw new InvalidOperationException("Affinity must be os, unleashed, first_8, first_16 or a hex mask."); }
                catch (OverflowException) { throw new InvalidOperationException("Affinity mask is too large for this process."); }
            }
            else throw new InvalidOperationException("Affinity must be os, unleashed, first_8, first_16 or a hex mask.");
            if (target == 0)
            {
                target = initial;
                guiSchedulerNote = (guiSchedulerNote == null ? "" : guiSchedulerNote + "; ") +
                    "GUI affinity mask intersected no initial CPUs; kept initial mask";
            }
            try { process.ProcessorAffinity = new IntPtr(target); }
            catch (Exception error)
            {
                guiSchedulerNote = (guiSchedulerNote == null ? "" : guiSchedulerNote + "; ") +
                    "GUI affinity request failed: " + error.Message;
            }
        }

        private Engine OpenEngine(string mode)
        {
            return new Engine(root, python, replayWorker ?? Path.Combine(root, "engine", "portal_worker.py"), mode,
                source, width, height, fps, camera == null ? null : camera.Id,
                camera == null ? "auto" : camera.Backend, rc3, avatar, gpen, replayTarget,
                schedulerPriority, schedulerAffinity, compositorMode, replayEdgeMotion);
        }

        // PRISMATIX IV: one state-aware start/stop control.  Availability and
        // captions derive from the same facts as the session presenter.
        private void Buttons()
        {
            RefreshContextChips();
        }

        private void Start(bool generated)
        {
            if (engine != null || querying) return;
            if (RenderYieldForLive(() => Start(generated))) return;
            if (!generated && camera == null)
            {
                SetStatus("Choose a camera before starting. Use the camera selector in Studio.", true);
                RefreshContextChips();
                return;
            }
            if (!generated && !File.Exists(avatar))
            {
                Navigate("Avatars");
                Clear("Choose a consented avatar before starting face replacement.", true);
                return;
            }
            if (!VisualDependenciesReady())
            {
                var missingDeps = Dependencies.VisualMissing(root);
                Navigate("Advanced");
                Clear("Inference dependencies are incomplete. FLUXFORM does not bundle them — review the license terms and import each artifact in the dependency center below. " +
                    Dependencies.MissingSummary(root), true);
                return;
            }
            // Suppression begins at the user's live-processing request, not at
            // first-frame arrival.  This is editor presentation state only and
            // never participates in frame generation or output policy.
            spectrixVisualLiveRequested = true;
            manualCameraBypass = false;
            DisarmSplitCompareForSessionChange();
            SpectrixClearInteraction();
            SpectrixResolve();
            bool degraded = VisualDependenciesDegraded();
            Clear(degraded ? "Starting SimSwap · neural restoration unavailable" : "Starting engine");
            try
            {
                ApplyGuiScheduler(schedulerPriority, schedulerAffinity);
                OnSessionStarted();
                sessionDegraded = degraded;
                engine = OpenEngine(generated ? "synthetic" : "replace");
                // A voice-only cut can already be active when video starts.
                RefreshCleanOutputSuppression();
                engine.FrameReady += QueueFrameUpdate;
                if (output != null) engine.AttachCleanOutput(output);
                engine.SetOutputPolicy(outputPolicy, continuityHoldMs);
                synthetic = generated;
                if (monitor != null) monitor.Begin(Workload(), privacyCut, applyBarrier);
                if (supportPreview != null) CloseDraft();
                var applied = geometry;
                if (generated && Profiles.Geometry.All(key => Profiles.GetInt(geometry, key) == 0))
                {
                    applied = Profiles.Clone(geometry);
                    applied["jaw_width"] = -32;
                    applied["eye_height"] = 25;
                }
                engine.Apply(applied);
                metrics = null;
                guiFrames = cleanFrames = metricsUpdates = 0;
                displayExpired = displayDecodeFailed = 0;
                lastDisplayFrame = 0;
                displayIntervals.Clear();
                decodeTimes.Clear();
                bitmapUpdateTimes.Clear();
                displayAges.Clear();
                metricHistory.Clear();
                statsSince = Stopwatch.GetTimestamp();
                session.Text = synthetic ? "SYNTHETIC DEMO" + (degraded ? " · DEGRADED" : "") :
                    degraded ? "CAMERA STARTING · DEGRADED" : "CAMERA STARTING";
                Navigate(page);
                Buttons();
            }
            catch (Exception error)
            {
                Stop();
                OnSessionFault(error.Message);
                Clear(error.Message, true);
                RefreshContextChips();
            }
        }

        // Bounded warm-restart budget.  The count resets only on a verified
        // frame (proof the relaunched worker is genuinely healthy), so a crash
        // loop exhausts exactly WarmRestartMax relaunches no matter how fast it
        // spins; slowness is never death — the relaunch simply waits through
        // the same model load a manual start would.  Harnesses pin the budget
        // to zero when they exercise the legacy death-is-final fault path.
        internal static int WarmRestartMax = 2;
        private int warmRestartAttempts;

        // Relaunches the visual worker after proven death with the session's
        // own parameters.  Returns false when the relaunch itself cannot even
        // be constructed — the caller then takes the ordinary fault path.
        // Output stays black until the first verified frame of the new worker;
        // nothing about the dead process (held frames, bypass states) survives.
        private bool TryWarmRestart()
        {
            var dead = engine;
            try
            {
                warmRestartAttempts++;
                engine = null;
                if (dead != null)
                {
                    dead.FrameReady -= QueueFrameUpdate;
                    dead.Dispose();
                }
                manualCameraBypass = false;
                DisarmSplitCompareForSessionChange();
                heldSince = 0;
                holdReason = null;
                sessionDegraded = VisualDependenciesDegraded();
                engine = OpenEngine(synthetic ? "synthetic" : "replace");
                RefreshCleanOutputSuppression();
                engine.FrameReady += QueueFrameUpdate;
                if (output != null) engine.AttachCleanOutput(output);
                engine.SetOutputPolicy(outputPolicy, continuityHoldMs);
                engine.Apply(geometry);
                Clear("The transformation engine stopped — restarting automatically (" +
                    warmRestartAttempts + " of " + WarmRestartMax + "). Output returns on the next verified frame.");
                return true;
            }
            catch (Exception)
            {
                var failed = engine;
                engine = null;
                if (failed != null)
                {
                    failed.FrameReady -= QueueFrameUpdate;
                    try { failed.Dispose(); } catch (Exception) { }
                }
                return false;
            }
        }

        private void ResetPrivacyCutForVisualSessionStop()
        {
            if (!privacyCut) return;
            privacyCut = false;
            // Ending the visual session is the documented end of the
            // session-scoped cut, but the voice host holds its own chain state.
            // Push the cleared effective mute back to that host so the
            // operator-visible state and the audio path cannot diverge, and
            // record that this was a session reset rather than a Ctrl+M release.
            VoiceApplyLive();
            VoiceAudit.Log("privacy_cut_reset", "cause", "visual_session_stop");
        }

        private void Stop()
        {
            applyClock.Stop();
            applying = false;
            manualCameraBypass = false;
            ResetPrivacyCutForVisualSessionStop();
            warmRestartAttempts = 0;
            DisarmSplitCompareForSessionChange();
            identityApplyPending = false;
            identityAvatarChangePending = false;
            identityVisualTransitionActive = false;
            identityPreviewTransitionActive = false;
            Clear("Camera standby");
            var stopped = engine;
            engine = null;
            spectrixVisualLiveRequested = false;
            if (monitor != null) monitor.End();
            if (stopped != null)
            {
                stopped.FrameReady -= QueueFrameUpdate;
                stopped.Dispose();
            }
            session.Text = "STANDBY";
            diag.Text = "Capture —   •   Transformed —   •   Preview —";
            SpectrixResolve();
            Buttons();
            if (!closing) Navigate(page);
        }

        private void Poll()
        {
            if (engine == null) return;
            inSessionPoll = true;
            try { PollCore(); }
            finally { inSessionPoll = false; }
            if (engine != null) RefreshSessionPresentation();
        }

        private void PollCore()
        {
            bool identityWasPending = identityApplyPending;
            UpdateIdentityMeasurement();
            if (identityWasPending != identityApplyPending) RefreshContextChips();
            if (engine == null) return;
            engine.IdentityKey = activeIdentity != null ? activeIdentity.Id : null;
            Engine.Snapshot packet = engine.Poll();
            if (packet.Error != null || packet.Exited)
            {
                if (packet.NewFrame != null) packet.NewFrame.ReleasePooled();
                string fault = packet.Error ?? "The engine exited. Output is black.";
                // Warm restart: a proven-dead visual worker is relaunched in
                // place instead of ending the show.  Death still fails closed —
                // the engine reader already cleared the clean output, no held
                // frame survives across the process boundary, and the next
                // verified frame is the first thing allowed back on the wire.
                // Retries are capped; exhausting them is the operator-visible
                // fault the session used to hit immediately.
                if (warmRestartAttempts < WarmRestartMax && TryWarmRestart())
                {
                    if (monitor != null) monitor.Death(true);
                    inSessionPoll = false;
                    return;
                }
                if (monitor != null) monitor.Death(false);
                Stop();
                OnSessionFault(fault);
                inSessionPoll = false;
                Clear(fault, true);
                RefreshContextChips();
                return;
            }
            long now = Stopwatch.GetTimestamp();
            bool holdable = !synthetic && HoldableState.Is(packet.State);
            if (!holdable) { heldSince = 0; holdReason = null; }
            else
            {
                if (heldSince == 0) heldSince = now;
                holdReason = packet.State;
            }
            // Strict never holds.  Balanced may retain the already verified
            // frame only until its original capture-derived 300 ms deadline;
            // it must never extend that deadline.  Continuity is bounded from
            // the first lost state; Persistent is the explicit unbounded opt-in.
            long originalFrameDeadline = lastCaptureDeadline;
            long holdUntil = outputPolicy == OutputPolicy.Continuity && heldSince != 0
                ? heldSince + continuityHoldMs * Stopwatch.Frequency / 1000
                : (outputPolicy == OutputPolicy.Persistent || outputPolicy == OutputPolicy.Adaptive) && heldSince != 0 ? long.MaxValue
                : outputPolicy == OutputPolicy.Balanced ? originalFrameDeadline : 0;
            bool hold = !identityPreviewTransitionActive && !applying && packet.Black && holdable &&
                preview.Frame != null && now < holdUntil;
            if (hold)
            {
                if (outputPolicy == OutputPolicy.Continuity || outputPolicy == OutputPolicy.Persistent ||
                    outputPolicy == OutputPolicy.Adaptive)
                    frameUntil = preview.FrameUntil = holdUntil;
                // Balanced deliberately leaves frameUntil/preview.FrameUntil
                // unchanged: the original capture+300 ms deadline is invariant.
                preview.IsHeldFrame = true;
                if (output != null) output.HoldUntil(holdUntil);
                if (measureBalanced && measuredHoldAt == 0 && outputPolicy == OutputPolicy.Balanced)
                {
                    measuredHoldAt = Stopwatch.GetTimestamp();
                    measuredHoldDeadline = preview.FrameUntil;
                    measuredHoldSequence = preview.FrameSequence;
                    measuredUniqueAtHold = output.TotalUniquePaints;
                }
                string holdCause = HoldCauseText(packet.State);
                SetStatus(outputPolicy == OutputPolicy.Continuity
                    ? holdCause + " - continuity hold" : outputPolicy == OutputPolicy.Persistent
                    ? holdCause + " - persistent verified-frame hold" : outputPolicy == OutputPolicy.Adaptive
                    ? holdCause + " - adaptive hold" : holdCause + " - holding last verified frame", false);
            }
            else if (identityVisualTransitionActive && packet.Black)
            {
                if (identityPreviewTransitionActive)
                {
                    string transitionState = string.IsNullOrEmpty(packet.State) ? "Switching identity" : packet.State;
                    if (transitionState == "Switching avatar") transitionState = "Switching identity";
                    else if (transitionState.IndexOf("Avatar switch failed", StringComparison.Ordinal) >= 0)
                        transitionState = "Identity switch failed";
                    SetStatus(transitionState + " — blurred previous transformation held", false);
                }
                else
                    // The clean output can have an eligible veil even when the
                    // preview does not (or vice versa).  Never let a preview-only
                    // hard clear tear down the independent clean-output hold.
                    ClearPreview(packet.State ?? "Switching identity", false);
            }
            else if (applying || packet.Black || now >= frameUntil && packet.NewFrame == null)
                Clear(applying ? "Applying appearance" : packet.Black ? packet.State : "Waiting for a fresh frame");
            if (measureBalanced && measuredHoldAt != 0 && measuredClearAt == 0 &&
                preview.Frame == null && !output.HasFrame)
            {
                measuredClearAt = Stopwatch.GetTimestamp();
                measuredUniqueAtClear = output.TotalUniquePaints;
            }
            if (!applying && !packet.Black && packet.NewFrame != null)
            {
                if (identityVisualTransitionActive) identityVisualTransitionActive = false;
                if (identityPreviewTransitionActive) identityPreviewTransitionActive = false;
                Display(packet.NewFrame, now);
            }
            else if (packet.NewFrame != null)
                packet.NewFrame.ReleasePooled();
            string state = synthetic ? "SYNTHETIC DEMO" :
                preview.Frame == null ? "CAMERA / BLACK OUTPUT" :
                preview.IsIdentityTransitionActive ? "IDENTITY / TRANSITIONING" :
                preview.IsManualCameraFrame ? "CAMERA / COMPARISON" :
                preview.IsPassthroughFrame ? "CAMERA / LIVE PASSTHROUGH" : "SIMSWAP / TRANSFORMING";
            if (session.Text != state) session.Text = state;
            if (packet.Metrics != null && packet.Metrics != metrics)
            {
                double seconds = Math.Max(.001, (now - statsSince) / (double)Stopwatch.Frequency);
                guiFps = guiFrames / seconds;
                cleanFps = output == null ? 0 : output.ConsumeAcceptedCount() / seconds;
                var row = packet.Metrics;
                Engine.WireStats wire = engine.ConsumeWireStats();
                object workerSeconds = monitor == null ? null : Observatory.Get(row, "window_seconds");
                row["window_seconds"] = seconds;
                row["wire_received_fps"] = wire.Fps;
                row["wire_accepted_fps"] = wire.AcceptedFps;
                row["wire_overwritten"] = wire.Overwritten;
                row["wire_pool_empty"] = wire.PoolEmpty;
                row["wire_expired"] = wire.Expired;
                row["wire_revision_skips"] = wire.Revision;
                row["wire_invalid"] = wire.Invalid;
                row["wire_interval_mean_ms"] = wire.IntervalMean;
                row["wire_interval_p95_ms"] = wire.IntervalP95;
                row["wire_interval_p99_ms"] = wire.IntervalP99;
                row["wire_transfer_mean_ms"] = wire.TransferMean;
                row["wire_transfer_p95_ms"] = wire.TransferP95;
                row["wire_transfer_p99_ms"] = wire.TransferP99;
                row["studio_accepted_fps"] = guiFps;
                row["clean_accepted_fps"] = output == null ? (object)null : cleanFps;
                row["clean_sta_ticks"] = output == null ? (object)null : output.StaTicks;
                row["clean_sta_queue"] = output == null ? (object)null : output.StaQueueDepth;
                row["display_interval_mean_ms"] = MetricMath.Mean(displayIntervals);
                row["display_interval_p95_ms"] = MetricMath.Percentile(displayIntervals, 95);
                row["display_interval_p99_ms"] = MetricMath.Percentile(displayIntervals, 99);
                row["decode_mean_ms"] = MetricMath.Mean(decodeTimes);
                row["decode_p95_ms"] = MetricMath.Percentile(decodeTimes, 95);
                row["decode_p99_ms"] = MetricMath.Percentile(decodeTimes, 99);
                row["display_expired"] = displayExpired;
                row["display_decode_failed"] = displayDecodeFailed;
                row["identity_transition_active"] = identityVisualTransitionActive ||
                    preview.IsIdentityTransitionActive || (output != null && output.IsIdentityTransitionActive);
                row["identity_transition_fading"] = preview.IsIdentityTransitionFading ||
                    (output != null && output.IsIdentityTransitionFading);
                row["shm_copy_mean_ms"] = wire.ShmCopyMean;
                row["output_policy"] = outputPolicy.ToString();
                row["continuity_hold_ms"] = continuityHoldMs;
                row["held_active"] = hold;
                row["manual_camera_active"] = preview.IsManualCameraFrame ||
                    output != null && output.IsManualCameraFrame;
                row["live_camera_active"] = preview.IsPassthroughFrame || preview.IsManualCameraFrame ||
                    output != null && (output.IsPassthroughFrame || output.IsManualCameraFrame);
                row["requested_revision"] = engine.RequestedRevision;
                row["applied_revision_csharp"] = engine.AppliedRevision;
                row["min_accepted_revision"] = engine.MinAcceptedRevision;
                row["expected_avatar_generation"] = engine.ExpectedAvatarGeneration;
                row["applied_avatar_generation_csharp"] = engine.AppliedAvatarGeneration;
                row["last_reset_kind"] = engine.LastResetKind;
                row["last_revision_latency_ms"] = engine.LastRevisionLatencyMs;
                row["applied_gpen_strength"] = engine.AppliedGpenStrength;
                row["last_rejected_command"] = engine.LastRejectedCommand;
                row["identity_switch_configuration_only_ms"] = identitySwitchLatencies["configuration-only"] < 0 ? (object)null : identitySwitchLatencies["configuration-only"];
                row["identity_switch_makeup_only_ms"] = identitySwitchLatencies["makeup-only"] < 0 ? (object)null : identitySwitchLatencies["makeup-only"];
                row["identity_switch_face_model_ms"] = identitySwitchLatencies["face-model"] < 0 ? (object)null : identitySwitchLatencies["face-model"];
                row["identity_switch_full_identity_ms"] = identitySwitchLatencies["full-identity"] < 0 ? (object)null : identitySwitchLatencies["full-identity"];
                row["bitmap_update_mean_ms"] = MetricMath.Mean(bitmapUpdateTimes);
                row["bitmap_update_p95_ms"] = MetricMath.Percentile(bitmapUpdateTimes, 95);
                row["display_age_p50_ms"] = MetricMath.Percentile(displayAges, 50);
                row["display_age_p95_ms"] = MetricMath.Percentile(displayAges, 95);
                row["display_age_p99_ms"] = MetricMath.Percentile(displayAges, 99);
                row["telemetry_unix_ms"] = DateTimeOffset.UtcNow.ToUnixTimeMilliseconds();
                row["telemetry_qpc"] = now;
                AddMemoryMetrics(row);
                AddPaintMetrics(row, "studio", preview.ConsumePaintStats(), seconds);
                AddPaintMetrics(row, "clean", output == null ? null : output.ConsumePaintStats(), seconds);
                metrics = row;
                if (monitor != null) ObserveMetrics(row, workerSeconds, wire.ElapsedSeconds, now, packet.State);
                metricsUpdates++;
                UpdatePerformanceSurface();
                UpdateBlemishTelemetrySurface();
                var rowCreated = MetricRowCreated;
                if (rowCreated != null) rowCreated(row);
                // Telemetry history is bounded even in benchmark mode.  Long
                // benchmark evidence belongs in the streaming NDJSON sink, not
                // in large rows retained long enough to be promoted to gen2.
                // Interactive sessions keep 512 rows for diagnostics; a streaming
                // benchmark keeps only the latest rows needed by the live UI.
                int historyCap = MetricRowCreated != null ? 4 : 512;
                while (metricHistory.Count >= historyCap) metricHistory.RemoveAt(0);
                metricHistory.Add(row);
                diag.Text = metrics["mode"] + "  •  " + preset + "  •  Capture " + Metric("capture") +
                    "  •  Transform " + TransformFpsMetric() + "  •  Preview " + guiFps.ToString("F1") +
                    "  •  P95 " + Metric("age95") + " ms";
                guiFrames = cleanFrames = 0;
                displayExpired = displayDecodeFailed = 0;
                displayIntervals.Clear();
                decodeTimes.Clear();
                bitmapUpdateTimes.Clear();
                displayAges.Clear();
                statsSince = now;
                RefreshStudioBar();
                RefreshLookPanel();
            }
        }

        private string Metric(string key)
        {
            return metrics == null || !metrics.ContainsKey(key) || metrics[key] == null ? "—" : Convert.ToDouble(metrics[key], CultureInfo.InvariantCulture).ToString("F1");
        }

        // FLUX//WITNESS instrumentation values are ratios/similarities where
        // one decimal is meaningless; three decimals are honest about the
        // resolution actually available.
        private string MetricFine(string key)
        {
            return metrics == null || !metrics.ContainsKey(key) || metrics[key] == null ? "—" : Convert.ToDouble(metrics[key], CultureInfo.InvariantCulture).ToString("F3");
        }

        private string TransformFpsMetric()
        {
            string explicitMetric = Metric("transformed_fps");
            return explicitMetric == "—" ? Metric("processed") : explicitMetric;
        }

        private string TextMetric(string key)
        {
            return !metrics.ContainsKey(key) || metrics[key] == null ? "—" : Convert.ToString(metrics[key], CultureInfo.InvariantCulture);
        }

        private static void AddPaintMetrics(Dictionary<string, object> row, string prefix, PaintStats paint, double seconds)
        {
            row[prefix + "_paint_total_fps"] = paint == null ? (object)null : paint.Total / seconds;
            row[prefix + "_paint_unique_fps"] = paint == null ? (object)null : paint.Unique / seconds;
            row[prefix + "_paint_held_fps"] = paint == null ? (object)null : paint.Held / seconds;
            row[prefix + "_paint_interval_mean_ms"] = paint == null ? (object)null : paint.IntervalMean;
            row[prefix + "_paint_interval_p95_ms"] = paint == null ? (object)null : paint.IntervalP95;
            row[prefix + "_paint_interval_p99_ms"] = paint == null ? (object)null : paint.IntervalP99;
            row[prefix + "_paint_cost_mean_ms"] = paint == null ? (object)null : paint.CostMean;
            row[prefix + "_paint_cost_p95_ms"] = paint == null ? (object)null : paint.CostP95;
            row[prefix + "_paint_age_mean_ms"] = paint == null ? (object)null : paint.AgeMean;
            row[prefix + "_paint_age_p95_ms"] = paint == null ? (object)null : paint.AgeP95;
            row[prefix + "_paint_age_p99_ms"] = paint == null ? (object)null : paint.AgeP99;
            row[prefix + "_present_age_mean_ms"] = paint == null ? (object)null : paint.PresentAgeMean;
            row[prefix + "_present_age_p95_ms"] = paint == null ? (object)null : paint.PresentAgeP95;
            row[prefix + "_present_age_p99_ms"] = paint == null ? (object)null : paint.PresentAgeP99;
        }

        [System.Runtime.InteropServices.DllImport("user32.dll")]
        private static extern int GetGuiResources(IntPtr process, int flags);

        private void AddMemoryMetrics(Dictionary<string, object> row)
        {
            var process = CurrentProcess();
            row["gui_priority_requested"] = schedulerPriority;
            row["gui_priority_effective"] = process.PriorityClass == ProcessPriorityClass.AboveNormal ? "above_normal" :
                process.PriorityClass.ToString().ToLowerInvariant();
            row["gui_affinity_requested"] = schedulerAffinity;
            row["gui_affinity_effective_hex"] = "0x" + process.ProcessorAffinity.ToInt64().ToString("X", CultureInfo.InvariantCulture);
            row["gui_scheduler_note"] = guiSchedulerNote;
            row["gc_gen0"] = GC.CollectionCount(0);
            row["gc_gen1"] = GC.CollectionCount(1);
            row["gc_gen2"] = GC.CollectionCount(2);
            row["managed_mib"] = GC.GetTotalMemory(false) / 1048576.0;
            row["working_set_mib"] = process.WorkingSet64 / 1048576.0;
            row["gdi_objects"] = GetGuiResources(process.Handle, 0);
            row["process_handles"] = process.HandleCount;

            // GUI CPU normalization: TotalProcessorTime is cumulative CPU
            // seconds across every thread/core.  Divide its delta by the wall
            // window for busy-core equivalents (gui_cpu_cores), then divide by
            // Environment.ProcessorCount for a whole-machine 0-100 percentage.
            // The first row only establishes the baseline and reports null.
            long stamp = Stopwatch.GetTimestamp();
            double cpuSeconds = process.TotalProcessorTime.TotalSeconds;
            if (guiCpuBaselineSeconds >= 0)
            {
                double elapsed = Math.Max(.001, (stamp - guiCpuBaselineStamp) / (double)Stopwatch.Frequency);
                double cores = Math.Max(0.0, cpuSeconds - guiCpuBaselineSeconds) / elapsed;
                row["gui_cpu_cores"] = cores;
                row["gui_cpu_percent"] = 100.0 * cores / Math.Max(1, Environment.ProcessorCount);
            }
            else
            {
                row["gui_cpu_cores"] = null;
                row["gui_cpu_percent"] = null;
            }
            row["gui_logical_cpus"] = Environment.ProcessorCount;
            row["gui_cpu_normalization"] = "TotalProcessorTime_delta / wall_elapsed / logical_processor_count * 100; cores is unnormalized";
            guiCpuBaselineSeconds = cpuSeconds;
            guiCpuBaselineStamp = stamp;
        }

        private void Display(Engine.Frame packet, long now)
        {
            long deadline = packet.Received + (long)((300 - packet.Age) / 1000 * Stopwatch.Frequency);
            if (now >= deadline)
            {
                displayExpired++;
                packet.ReleasePooled();
                // A late Studio callback must never admit this packet or
                // invalidate an independently delivered replacement. Retain
                // only the already unbounded, same-generation presentation.
                const uint excluded = ShmProtocol.ProvTrackingPassthrough | ShmProtocol.ProvManualCamera |
                    ShmProtocol.ProvCameraBase | ShmProtocol.ProvSplitReference | ShmProtocol.ProvSynthetic;
                if ((outputPolicy == OutputPolicy.Adaptive || outputPolicy == OutputPolicy.Persistent) &&
                    (packet.Provenance & (ShmProtocol.ProvReplaceRequired | excluded)) == ShmProtocol.ProvReplaceRequired &&
                    !privacyCut && !applying && !synthetic && !manualCameraBypass && !splitCompareArmed &&
                    !identityVisualTransitionActive && !identityPreviewTransitionActive &&
                    preview.Frame != null && !preview.IsIdentityTransitionActive &&
                    !preview.IsPassthroughFrame && !preview.IsManualCameraFrame &&
                    preview.FrameGeneration == packet.Generation && preview.FrameSequence < packet.Sequence &&
                    frameUntil == long.MaxValue && preview.FrameUntil == long.MaxValue)
                {
                    preview.IsHeldFrame = true;
                    SetStatus("Waiting for a fresh frame", false);
                }
                else Clear("Expired transformed frame");
                return;
            }
            Bitmap decoded = null;
            Bitmap decodedReference = null;
            byte[] bgr = null;
            int frameWidth = width, frameHeight = height, frameStride = width * 3;
            try
            {
                if (packet.Pooled != null)
                {
                    bgr = packet.Pooled.Data;
                    frameWidth = packet.Pooled.Width;
                    frameHeight = packet.Pooled.Height;
                    frameStride = packet.Pooled.Stride;
                    if (frameWidth != width || frameHeight != height)
                        throw new InvalidDataException("Unexpected transformed dimensions.");
                }
                else
                {
                    byte[] jpeg = packet.Jpeg;
                    if (jpeg == null)
                    {
                        jpeg = new byte[packet.Payload.Length - 16];
                        Buffer.BlockCopy(packet.Payload, 16, jpeg, 0, jpeg.Length);
                    }
                    var decode = Stopwatch.StartNew();
                    try
                    {
                        using (var bytes = new MemoryStream(jpeg))
                        using (var image = Image.FromStream(bytes))
                        {
                            if (image.Width != width || image.Height != height)
                                throw new InvalidDataException("Unexpected transformed dimensions.");
                            decoded = new Bitmap(image);
                        }
                    }
                    catch (Exception error)
                    {
                        if (!(error is ArgumentException || error is IOException ||
                        error is System.Runtime.InteropServices.ExternalException)) throw;
                        displayDecodeFailed++;
                        Clear("Unreadable transformed frame", true);
                        return;
                    }
                    decodeMs = decode.Elapsed.TotalMilliseconds;
                    decodeTimes.Add(decodeMs);
                }
                if (packet.ReferenceJpeg != null)
                {
                    // The JPEG fallback reference is preview-only. A corrupt or
                    // mismatched sideband degrades to ordinary transformed view;
                    // it never invalidates the verified output frame itself.
                    try
                    {
                        using (var bytes = new MemoryStream(packet.ReferenceJpeg))
                        using (var image = Image.FromStream(bytes))
                        {
                            if (image.Width == width && image.Height == height)
                                decodedReference = new Bitmap(image);
                        }
                    }
                    catch (Exception error)
                    {
                        if (!(error is ArgumentException || error is IOException ||
                              error is System.Runtime.InteropServices.ExternalException)) throw;
                    }
                }
                long acceptedAt = Stopwatch.GetTimestamp();
                if (lastDisplayFrame != 0)
                    displayIntervals.Add((acceptedAt - lastDisplayFrame) * 1000.0 / Stopwatch.Frequency);
                lastDisplayFrame = acceptedAt;
                transferMs = packet.TransferAge;
                studioAgeMs = packet.Age + (acceptedAt - packet.Received) * 1000.0 / Stopwatch.Frequency;
                displayAges.Add(studioAgeMs);
                long presentationDeadline = outputPolicy == OutputPolicy.Persistent || outputPolicy == OutputPolicy.Adaptive ? long.MaxValue : deadline;
                lastCaptureDeadline = deadline;
                frameUntil = presentationDeadline;
                long sequence = packet.Sequence;
                int generation = packet.Generation;
                bool passthrough = (packet.Provenance & ShmProtocol.ProvTrackingPassthrough) != 0;
                bool manualCamera = (packet.Provenance & ShmProtocol.ProvManualCamera) != 0;
                preview.IsPassthroughFrame = passthrough;
                preview.IsManualCameraFrame = manualCamera;
                if (WindowState == FormWindowState.Minimized)
                    preview.CommitFrameMeta(sequence, generation, false, presentationDeadline);
                else
                {
                    var back = preview.BeginUpdate(frameWidth, frameHeight);
                    if (packet.Reference != null && packet.Reference.Width == frameWidth && packet.Reference.Height == frameHeight)
                    {
                        var referenceBack = preview.BeginReferenceUpdate(frameWidth, frameHeight);
                        VideoSurface.FillBitmap(referenceBack, packet.Reference.Data, frameWidth, frameHeight, packet.Reference.Stride);
                    }
                    else if (decodedReference != null)
                    {
                        var referenceBack = preview.BeginReferenceUpdate(frameWidth, frameHeight);
                        VideoSurface.FillBitmapFrom(referenceBack, decodedReference);
                    }
                    long copyStarted = Stopwatch.GetTimestamp();
                    if (bgr != null)
                        VideoSurface.FillBitmap(back, bgr, frameWidth, frameHeight, frameStride);
                    else
                        VideoSurface.FillBitmapFrom(back, decoded);
                    bitmapUpdateTimes.Add((Stopwatch.GetTimestamp() - copyStarted) * 1000.0 / Stopwatch.Frequency);
                    preview.CommitFrame(sequence, generation, false, presentationDeadline);
                }
                guiFrames++;
                sessionHadFrame = true;
                warmRestartAttempts = 0;
                packet.ReleasePooled();
                SetStatus(manualCamera ? "Camera comparison — transformation off" :
                    passthrough ? (outputPolicy == OutputPolicy.Adaptive
                        ? "Live camera — no face in frame" : "Live camera passthrough — tracking lost") :
                    synthetic || replayWorker != null ? "Generated input • no camera access" : "Transformed output", false);
            }
            finally
            {
                if (decoded != null) decoded.Dispose();
                if (decodedReference != null) decodedReference.Dispose();
                packet.ReleasePooled();
            }
        }

        private void SetStatus(string text, bool error)
        {
            SetStatus(text, error, null);
        }

        private void SetStatus(string text, bool error, string detail)
        {
            bool changed = status.Text != text;
            if (changed) status.Text = text;
            status.ForeColor = error ? Theme.Crimson : Theme.Ash;
            // Frame-path state belongs to the session presenter; only results,
            // prerequisites and faults raise a notice.
            if ((changed || error) && (!inSessionPoll || error)) ShowNotice(text, error, detail);
        }

        private bool savingLiveScreenshot;

        private void SaveLiveScreenshot()
        {
            if (savingLiveScreenshot || closing) return;
            savingLiveScreenshot = true;
            try
            {
                // Freeze the frame at the moment of the click, before the save
                // dialog starts its nested message loop and newer frames arrive.
                using (Bitmap captured = engine == null || applying ||
                    WindowState == FormWindowState.Minimized ? null :
                    preview.CloneFreshFrame(lastCaptureDeadline))
                {
                    if (captured == null)
                    {
                        FluxDialog.Inform(this, "FLUXFORM Screenshot", "A fresh live output frame is not available yet. Start the camera or demo and try again when the output is visible.", FluxIcon.Info);
                        return;
                    }
                    string kind = preview.IsManualCameraFrame ? "camera-comparison" : preview.IsPassthroughFrame ? "passthrough" : "transformed";
                    using (var dialog = new FluxPathDialog(FluxPathDialog.Purpose.Save) {
                        Title = "Save native-resolution screenshot",
                        Filter = "PNG image (*.png)|*.png", DefaultExt = "png", AddExtension = true,
                        OverwritePrompt = true, FileName = "FLUXFORM-" + kind + "-" + captured.Width + "x" + captured.Height + "-" +
                            DateTime.Now.ToString("yyyyMMdd-HHmmss-fff", CultureInfo.InvariantCulture) + ".png"
                    })
                    {
                        if (dialog.ShowDialog(this) != DialogResult.OK) return;
                        string path = dialog.FileName;
                        // Encode to a sibling temporary file so a failed write
                        // cannot leave an existing screenshot partially replaced.
                        string temp = Path.Combine(Path.GetDirectoryName(path), ".fluxform-shot-" + Guid.NewGuid().ToString("N") + ".tmp");
                        try
                        {
                            captured.Save(temp, System.Drawing.Imaging.ImageFormat.Png);
                            if (File.Exists(path)) File.Replace(temp, path, null);
                            else File.Move(temp, path);
                        }
                        finally
                        {
                            if (File.Exists(temp)) File.Delete(temp);
                        }
                        SetStatus("Saved " + captured.Width + " x " + captured.Height + " screenshot: " + Path.GetFileName(path), false);
                    }
                }
            }
            catch (Exception error)
            {
                FluxDialog.Inform(this, "FLUXFORM Screenshot", "Could not save the screenshot: " + error.Message, FluxIcon.Error);
            }
            finally { savingLiveScreenshot = false; }
        }

        private void ClearPreview(string reason, bool error = false)
        {
            identityPreviewTransitionActive = false;
            heldSince = 0;
            holdReason = null;
            preview.IsPassthroughFrame = false;
            preview.IsManualCameraFrame = false;
            bool changed = preview.Caption != reason;
            preview.Caption = reason;
            if (preview.Frame != null) preview.ClearSurface();
            else if (changed) preview.Invalidate();
            SetStatus(reason, error);
        }

        private void Clear(string reason, bool error = false)
        {
            identityVisualTransitionActive = false;
            identityPreviewTransitionActive = false;
            heldSince = 0;
            holdReason = null;
            preview.IsPassthroughFrame = false;
            preview.IsManualCameraFrame = false;
            bool changed = preview.Caption != reason;
            preview.Caption = reason;
            if (preview.Frame != null) preview.ClearSurface();
            else if (changed) preview.Invalidate();
            if (output != null && (output.HasProgramFrame || changed)) output.ClearImmediate(ProgramOutputBlackReason.OutputInvalidated);
            SetStatus(reason, error);
        }

        private void ApplyOutputPolicy(OutputPolicy policy, int holdMs)
        {
            OutputPolicy previous = outputPolicy;
            outputPolicy = policy;
            continuityHoldMs = Math.Max(0, Math.Min(1500, holdMs));
            if (engine != null)
            {
                engine.SetOutputPolicy(outputPolicy, continuityHoldMs);
                if (previous != policy) engine.Apply(geometry, false, gpen);
            }
            bool liveCameraActive = preview.IsPassthroughFrame ||
                output != null && output.IsPassthroughFrame;
            if (policy != OutputPolicy.Passthrough && policy != OutputPolicy.Adaptive && liveCameraActive)
            {
                Clear("Tracking lost", false);
                return;
            }
            if (heldSince == 0 || preview.Frame == null) return;

            // A policy change can arrive after the worker's single state packet
            // has already been consumed.  Re-evaluate the active hold here so
            // Studio and Clean Output cannot drift into different policies.
            long now = Stopwatch.GetTimestamp();
            long holdUntil = policy == OutputPolicy.Continuity
                ? heldSince + continuityHoldMs * Stopwatch.Frequency / 1000
                : policy == OutputPolicy.Persistent || policy == OutputPolicy.Adaptive ? long.MaxValue
                : policy == OutputPolicy.Balanced ? lastCaptureDeadline : 0;
            if (policy == OutputPolicy.Strict || now >= holdUntil)
            {
                Clear("Tracking lost", false);
                return;
            }
            frameUntil = preview.FrameUntil = policy == OutputPolicy.Balanced ? lastCaptureDeadline : holdUntil;
            preview.IsHeldFrame = true;
            string policyHoldCause = HoldCauseText(holdReason);
            SetStatus(policy == OutputPolicy.Continuity
                ? policyHoldCause + " - continuity hold" : policy == OutputPolicy.Persistent
                ? policyHoldCause + " - persistent verified-frame hold" : policy == OutputPolicy.Adaptive
                ? policyHoldCause + " - adaptive hold" : policyHoldCause + " - holding last verified frame", false);
        }

        private void HoldSoftRevisionOutput()
        {
            // Soft revisions do not invalidate the session/avatar.  Strict and
            // Balanced therefore continue showing existing verified frames, but
            // neither may extend their original capture+300 ms deadline.  Only
            // the explicit Continuity and Persistent policies may relax that
            // deadline, always visibly marked as held.
            if (outputPolicy != OutputPolicy.Continuity && outputPolicy != OutputPolicy.Persistent &&
                outputPolicy != OutputPolicy.Adaptive) return;
            long holdUntil = outputPolicy == OutputPolicy.Persistent || outputPolicy == OutputPolicy.Adaptive ? long.MaxValue :
                Stopwatch.GetTimestamp() + continuityHoldMs * Stopwatch.Frequency / 1000;
            if (preview.Frame != null)
            {
                frameUntil = preview.FrameUntil = holdUntil;
                preview.IsHeldFrame = true;
            }
            if (output != null && output.HasProgramFrame) output.HoldUntil(holdUntil);
        }

        private void Changed()
        {
            Title();
            if (engine == null) return;
            // Soft live sculpting in replace mode never blacks out; barriers
            // (synthetic mode or the explicit strict toggle) keep the α1
            // immediate-blackout semantics.
            applyBarrier = synthetic || strictApplyBlackout;
            if (applyBarrier)
            {
                applying = true;
                RefreshCleanOutputSuppression();
                Clear("Applying appearance");
            }
            else
            {
                // A soft sculpting revision is not a privacy barrier.  Frames
                // already in flight with the prior revision are legitimately
                // discarded by the worker, so hold the last verified frame for
                // the bounded continuity window instead of flashing black.
                HoldSoftRevisionOutput();
                SetStatus("Updating appearance…", false);
            }
            applyClock.Stop();
            applyClock.Start();
        }

        // Live avatar/identity hot-swap: install the blurred veil before the
        // barrier is dispatched.  The engine still rejects every pre-swap frame
        // at the revision/generation boundary, but preview and clean output keep
        // a blurred derivative of the last transformed frame until the first
        // verified frame of the new identity arrives and fades in.
        private void SwitchAvatarLive(string path)
        {
            if (engine == null || synthetic) return;
            avatar = path;
            Remember();
            applyClock.Stop();
            identityAvatarTransitionRevision = engine.RequestedRevision + 1;
            identityAvatarTransitionAvatarGeneration = engine.ExpectedAvatarGeneration + 1;
            bool outputHeld = output != null && (output.IsOpen || output.HasProgramOutputSinks) &&
                output.BeginIdentityBlurHold(identityAvatarTransitionRevision,
                    (uint)identityAvatarTransitionAvatarGeneration);
            bool previewHeld = preview.BeginIdentityBlurHold();
            if (previewHeld) frameUntil = preview.FrameUntil;
            identityVisualTransitionActive = outputHeld || previewHeld;
            identityPreviewTransitionActive = previewHeld;
            identityAvatarTransitionOutputHeld = outputHeld;
            identityAvatarTransitionPreviewHeld = previewHeld;
            identityAvatarTransitionQpc = Stopwatch.GetTimestamp();
            // A surface without an eligible transformed frame still takes the
            // hard black barrier immediately.  After that boundary the engine
            // treats this as an identity transition regardless of which surfaces
            // could contribute a veil, so a rejection/stall state cannot later
            // black out a veil installed when the clean output is reopened.
            if (!outputHeld && output != null && (output.IsOpen || output.HasProgramOutputSinks)) output.ClearImmediate();
            engine.Apply(geometry, true, null, path, identityVisualTransitionActive);
            if (identityVisualTransitionActive)
                SetStatus("Switching identity — holding blurred previous transformation", false);
        }

        private void OpenOutput()
        {
            OpenOutput(true);
        }

        private void OpenOutput(bool show)
        {
            if (output != null && !output.IsAlive) { output.Dispose(); output = null; }
            if (output == null)
            {
                var host = new CleanOutputHost();
                host.WindowClosed += () => {
                    if (!host.HasProgramOutputSinks)
                    {
                        if (output == host) output = null;
                        host.Dispose();
                    }
                    if (!closing && !IsDisposed) BeginInvoke(new Action(RefreshContextChips));
                };
                host.BoundsChanged += () => {
                    // The host STA thread owns program-video paint; marshal the
                    // preference write onto the Portal UI thread.
                    if (!closing && !IsDisposed) BeginInvoke(new Action(Remember));
                };
                if (VirtualCameraProbe.Enabled)
                {
                    if (virtualCameraSink == null) virtualCameraSink = new VirtualCameraOutputSink();
                    host.AddProgramOutputSink(virtualCameraSink);
                    VcamDiag.Log("vcam sink registered on output host");
                }
                else VcamDiag.Log("vcam probe disabled at host creation");
                output = host;
            }
            if (engine != null) engine.AttachCleanOutput(output);
            if (show) output.Show();
            output.SetSplitPosition(splitComparePosition);
            if (show) ShowFirstTip("clean_output", "In OBS add a Window Capture source and choose FLUXFORM Clean Output. It shows verified transformed frames or black, with no controls or watermark.", outputButton);
            if (!privacyCut && Stopwatch.GetTimestamp() < frameUntil && preview.Frame != null)
            {
                var presented = new OutputFrame {
                    Width = width, Height = height, Stride = width * 3,
                    Sequence = preview.FrameSequence, Generation = preview.FrameGeneration,
                    Held = preview.IsHeldFrame, Passthrough = preview.IsPassthroughFrame,
                    ManualCamera = preview.IsManualCameraFrame, DeadlineQpc = frameUntil,
                    Bitmap = new Bitmap(preview.Frame)
                };
                presented.Release = presented.Bitmap.Dispose;
                output.PresentFrame(presented);
                if (identityVisualTransitionActive)
                    output.BeginIdentityBlurHold(identityAvatarTransitionRevision,
                        (uint)identityAvatarTransitionAvatarGeneration);
            }
        }

        private void ClosePortal(object sender, FormClosingEventArgs e)
        {
            CloseHardware();
            if (benchmarkActive && e.CloseReason == CloseReason.UserClosing)
            {
                e.Cancel = true;
                return;
            }
            if (exitFadeActive)
            {
                // A second close request during the exit fade collapses into
                // the one already in flight.
                e.Cancel = true;
                return;
            }
            if (!testRun && !exitFadeComplete && !updateCloseApproved && !renderCloseApproved &&
                renderActiveId != null && !RenderConfirmClose(e))
                return;
            if (!testRun && !exitFadeComplete && !updateCloseApproved && !ConfirmDraft("Close FLUXFORM with unsaved appearance changes?",
                "Save & exit", "Exit without saving"))
            {
                e.Cancel = true;
                return;
            }
            if (!testRun && !exitFadeComplete && Motion.InteractionEnabled && Opacity > .9 &&
                (e.CloseReason == CloseReason.UserClosing || e.CloseReason == CloseReason.None))
            {
                // Fade the window to transparent before teardown; the real
                // close is re-issued once the envelope finishes.
                e.Cancel = true;
                BeginAppFadeOut();
                return;
            }
            closing = true;
            DisableObservatory();
            // An in-flight sample render is a GUI-launched GPU-holding process
            // with no value orphaned — unlike a real job it cannot be resumed.
            if (renderSampleCancel != null) renderSampleCancel.Cancel();
            SharingClose();
            VoiceShutdown();
            clock.Stop();
            queryDotsClock.Stop();
            if (probe != null) { probe.Dispose(); probe = null; }
            Stop();
            foreach (var cached in identityPreviewCache.Values) cached.Dispose();
            identityPreviewCache.Clear();
            ReleasePortraitCache();
            if (virtualCameraSink != null) { virtualCameraSink.Dispose(); virtualCameraSink = null; }
            ShutdownSymmetrix();
            if (output != null) { output.Dispose(); output = null; }
        }

        // Window-level envelopes: the composed shell fades in on first show,
        // and the window fades out before session teardown on close.  Both are
        // skipped under harnesses and reduced/static motion.
        private void BeginAppFadeIn()
        {
            Opacity = 0;
            int started = Environment.TickCount;
            var fade = new Timer { Interval = 15 };
            fade.Tick += (s, e) =>
            {
                double p = Math.Min(1.0, (Environment.TickCount - started) / (double)Motion.AppFadeMs);
                if (p >= 1.0)
                {
                    Opacity = 1;
                    fade.Stop();
                    fade.Dispose();
                }
                else Opacity = Motion.EaseOutCubic(p);
            };
            fade.Start();
        }

        private void BeginAppFadeOut()
        {
            exitFadeActive = true;
            int started = Environment.TickCount;
            double from = Opacity;
            var fade = new Timer { Interval = 15 };
            fade.Tick += (s, e) =>
            {
                double p = Math.Min(1.0, (Environment.TickCount - started) / (double)Motion.AppFadeMs);
                if (p >= 1.0)
                {
                    fade.Stop();
                    fade.Dispose();
                    exitFadeActive = false;
                    exitFadeComplete = true;
                    Opacity = 0;
                    Close();
                }
                else Opacity = from * (1.0 - Motion.EaseInOutCubic(p));
            };
            fade.Start();
        }

        private void AssertBlackOutput()
        {
            if (output == null || output.HasFrame)
                throw new InvalidOperationException("Output retained a frame at " + DateTime.UtcNow.ToString("yyyy-MM-dd'T'HH:mm:ss.fff'Z'") + " qpc=" + Stopwatch.GetTimestamp() + ".");
            int nonBlack;
            if (!output.IsEntirelyBlack(out nonBlack))
                throw new InvalidOperationException("Expected a black clean output surface (" + nonBlack + " non-black pixels).");
        }

        private static async Task Until(Func<bool> state, int timeout, string label)
        {
            var clock = Stopwatch.StartNew();
            while (!state() && clock.ElapsedMilliseconds < timeout) await Task.Delay(20);
            if (!state()) throw new TimeoutException("Timed out: " + label);
        }

        // Like Until, but the state must hold continuously for `hold` milliseconds before
        // it counts — transient flickers (for example a one-frame detection gap while an
        // identity switch restabilizes) must not satisfy the wait.
        private static async Task UntilStable(Func<bool> state, int hold, int timeout, string label)
        {
            var clock = Stopwatch.StartNew();
            long since = -1;
            while (clock.ElapsedMilliseconds < timeout)
            {
                if (state())
                {
                    if (since < 0) since = clock.ElapsedMilliseconds;
                    if (clock.ElapsedMilliseconds - since >= hold) return;
                }
                else since = -1;
                await Task.Delay(20);
            }
            throw new TimeoutException("Timed out: " + label);
        }

        private static void ExpectIdentityReject(string path, string text, string root, string label)
        {
            File.WriteAllText(path, text);
            try { IdentityStore.Load(path, root); }
            catch (FormatException) { return; }
            throw new InvalidOperationException("Identity loader accepted invalid voice schema case: " + label);
        }

        private static void TestIdentityStore()
        {
            string folder = Path.Combine(Path.GetTempPath(), "fluxform-identity-test-" + Guid.NewGuid().ToString("N"));
            Directory.CreateDirectory(folder);
            try
            {
                string assetFolder = Path.Combine(folder, "assets");
                Directory.CreateDirectory(assetFolder);
                string avatarPath = Path.Combine(assetFolder, "face.png");
                using (var image = new Bitmap(24, 24))
                {
                    using (var graphics = Graphics.FromImage(image)) graphics.Clear(Color.FromArgb(90, 120, 180));
                    image.Save(avatarPath, System.Drawing.Imaging.ImageFormat.Png);
                }
                var values = Profiles.Neutral();
                values["jaw_width"] = -22;
                values["cosmetrix_enabled"] = true;
                var record = IdentityStore.Create("Validation identity", values,
                    IdentityStore.PortableReference(folder, avatarPath), "Natural", null);
                string path = IdentityStore.Save(folder, record);
                var loaded = IdentityStore.Load(path, folder);
                if (loaded.Name != record.Name || Profiles.GetInt(loaded.Appearance, "jaw_width") != -22 ||
                    loaded.MakeupPreset != "Natural" || loaded.AvatarReference != record.AvatarReference)
                    throw new InvalidOperationException("Identity round trip failed.");
                string originalTextCheck = File.ReadAllText(path);
                if (!originalTextCheck.Contains("\"schema_version\": 1"))
                    throw new InvalidOperationException("Visual-only identities must remain schema v1 compatible.");

                string modelPath = Path.Combine(assetFolder, "voice.pth");
                string indexPath = Path.Combine(assetFolder, "voice.index");
                File.WriteAllBytes(modelPath, new byte[] { 1, 2, 3, 4 });
                File.WriteAllBytes(indexPath, new byte[] { 5, 6, 7, 8 });
                var voice = new IdentityVoice {
                    ModelReference = IdentityStore.PortableReference(folder, modelPath),
                    IndexReference = IdentityStore.PortableReference(folder, indexPath),
                    Pitch = 3.5,
                    Formant = -0.5,
                    IndexRate = 0.25,
                    RmsMix = 0.7,
                    BlockMs = 130.0,
                    CrossfadeMs = 80.0,
                    ExtraMs = 2000.0,
                    LatencyBlocks = 2,
                    NoiseSuppress = true,
                    EchoCancel = true,
                    OutputDelayMs = 120.0
                };
                var voiceRecord = IdentityStore.Create("Validation voice identity", values,
                    IdentityStore.PortableReference(folder, avatarPath), "Natural", voice);
                string voicePath = IdentityStore.Save(folder, voiceRecord);
                string voiceText = File.ReadAllText(voicePath);
                if (!voiceText.Contains("\"schema_version\": 2") || !voiceText.Contains("\"rms_mix\""))
                    throw new InvalidOperationException("Voice-aware identity did not write schema v2 voice state.");
                var voiceLoaded = IdentityStore.Load(voicePath, folder);
                if (voiceLoaded.Voice == null || !voiceLoaded.Voice.ConfigurationEquals(voiceRecord.Voice))
                    throw new InvalidOperationException("Voice identity round trip failed.");
                if (IdentityStore.MissingVoiceAssets(folder, voiceLoaded).Count != 0)
                    throw new InvalidOperationException("Voice identity reported present assets as missing.");

                ExpectIdentityReject(Path.Combine(folder, "voice-version1.json"),
                    voiceText.Replace("\"schema_version\": 2", "\"schema_version\": 1"), folder, "voice member in schema v1");
                ExpectIdentityReject(Path.Combine(folder, "voice-wrong-type.json"),
                    voiceText.Replace("\"pitch\": 3.5", "\"pitch\": \"3.5\""), folder, "string pitch");
                ExpectIdentityReject(Path.Combine(folder, "voice-unknown.json"),
                    voiceText.Replace("\"voice\": {", "\"voice\": {\n    \"unexpected\": true,"), folder, "unknown voice member");
                string encodedVoiceReference = voiceRecord.Voice.ModelReference.Replace("\\", "\\\\");
                string traversalVoice = voiceText.Replace(encodedVoiceReference, "..\\evil.pth");
                if (traversalVoice == voiceText)
                    throw new InvalidOperationException("Voice traversal fixture did not mutate the model reference.");
                ExpectIdentityReject(Path.Combine(folder, "voice-traversal.json"), traversalVoice, folder, "voice traversal reference");
                string missingModelVoice = voiceText.Replace("\"model_path\": \"" + encodedVoiceReference + "\"", "\"model_path\": \"\"");
                ExpectIdentityReject(Path.Combine(folder, "voice-empty-model.json"), missingModelVoice, folder, "empty voice model");

                string exportPath = Path.Combine(folder, "portable-export.json");
                IdentityStore.Export(folder, loaded, exportPath, true, true);
                string importRoot = Path.Combine(folder, "import-root");
                Directory.CreateDirectory(importRoot);
                string importedPath;
                var imported = IdentityStore.Import(importRoot, exportPath, out importedPath);
                string importedAvatar = IdentityStore.ResolveAvatar(importRoot, imported);
                if (importedAvatar == null || !File.Exists(importedAvatar))
                    throw new InvalidOperationException("Embedded identity avatar was not imported.");
                if (Profiles.GetInt(imported.Appearance, "jaw_width") != -22 || imported.Id == loaded.Id)
                    throw new InvalidOperationException("Imported identity did not preserve configuration with a fresh identifier.");

                string originalText = File.ReadAllText(path);
                string encodedReference = record.AvatarReference.Replace("\\", "\\\\");
                string traversalText = originalText.Replace(encodedReference, "..\\\\evil.png");
                if (traversalText == originalText) throw new InvalidOperationException("Identity traversal fixture did not mutate the reference.");
                string traversalPath = Path.Combine(folder, "traversal.json");
                File.WriteAllText(traversalPath, traversalText);
                try { IdentityStore.Load(traversalPath, folder); }
                catch (FormatException) { goto TraversalRejected; }
                throw new InvalidOperationException("Identity loader accepted a traversal reference.");
                TraversalRejected:

                string versionPath = Path.Combine(folder, "version.json");
                string versionText = originalText.Replace("\"schema_version\": 1", "\"schema_version\": 99");
                if (versionText == originalText) throw new InvalidOperationException("Identity schema fixture did not mutate the version.");
                File.WriteAllText(versionPath, versionText);
                try { IdentityStore.Load(versionPath, folder); }
                catch (FormatException) { goto VersionRejected; }
                throw new InvalidOperationException("Identity loader accepted an unsupported schema version.");
                VersionRejected:

                string malformedPath = Path.Combine(folder, "malformed.json");
                File.WriteAllText(malformedPath, "{\"schema_version\":1,\"schema_version\":1}");
                try { IdentityStore.Load(malformedPath, folder); }
                catch (FormatException) { return; }
                throw new InvalidOperationException("Identity loader accepted malformed duplicate JSON.");
            }
            finally
            {
                try { if (Directory.Exists(folder)) Directory.Delete(folder, true); }
                catch (Exception) { }
            }
        }

        private async Task Test(string testPython, string testSource, string resultPath)
        {
            try
            {
                python = testPython;
                source = testSource;
                string temp = Path.Combine(root, "test-" + Guid.NewGuid().ToString("N") + ".json");
                try
                {
                    var values = Profiles.Neutral();
                    Profiles.Save(temp, values, false);
                    values["jaw_width"] = -33;
                    Profiles.Save(temp, values, true);
                    if (Profiles.GetInt(Profiles.Load(temp), "jaw_width") != -33)
                        throw new InvalidOperationException("Profile round trip failed.");
                    foreach (string invalid in new[] { "{\"schema_version\":1,\"eye_width\":100.5}",
                        "{\"schema_version\":1,\"schema_version\":1}", "{\"eye_width\":1}",
                        "{\"schema_version\":1,\"eye_width\":201}", "{\"schema_version\":1,}" })
                    {
                        try { Profiles.Parse(invalid); }
                        catch (FormatException) { continue; }
                        throw new InvalidOperationException("Accepted invalid profile: " + invalid);
                    }
                }
                finally { if (File.Exists(temp)) File.Delete(temp); if (File.Exists(temp + ".bak")) File.Delete(temp + ".bak"); }
                TestIdentityStore();

                OpenOutput();
                AssertBlackOutput();
                output.CloseWindow();
                await Until(() => output == null || !output.IsAlive || !output.IsOpen, 3000, "clean window close");
                Start(true);
                await Until(() => preview.Frame != null && metricsUpdates >= 2, 12000, "sustained transformed preview");
                double studio = guiFps;
                OpenOutput();
                if (output.FrameSequence != preview.FrameSequence || output.FrameGeneration != preview.FrameGeneration)
                    throw new InvalidOperationException("Pop-out routing failed.");
                output.ResizeClient(640, 420);
                await Until(() => cleanFps > 0, 5000, "clean window metrics");
                double clean = cleanFps;
                var measured = metrics;
                AssertTransformedFpsVisible(measured);
                await Until(() => preview.Caption == "Synthetic tracking loss" && !output.HasFrame, 12500, "tracking loss");
                AssertBlackOutput();
                await Until(() => preview.Frame != null && output.HasFrame &&
                    output.FrameSequence == preview.FrameSequence && output.FrameGeneration == preview.FrameGeneration, 5000, "recovery");
                geometry = Profiles.Neutral();
                Changed();
                if (output.HasFrame) throw new InvalidOperationException("Apply retained prior output.");
                await Until(() => preview.Caption == "Adjust geometry to enable output", 3000, "neutral");
                AssertBlackOutput();
                geometry["jaw_width"] = -32;
                Changed();
                await Until(() => preview.Frame != null, 5000, "live reapply");
                // Exercise immediate delivery independently of the delayed
                // HEARTLINK proof. Check the actual surface as well as flags.
                var running = engine;
                for (int cut = 0; cut < 6; cut++)
                {
                    await Until(() => output.HasFrame && preview.Frame != null, 10000, "cut precondition");
                    TogglePrivacyCut();
                    AssertBlackOutput();
                    await Task.Delay(80 + cut * 7);
                    AssertBlackOutput();
                    if (output.HasProgramFrame || output.DelayQueuedBytes != 0 || !privacyCut ||
                        !ReferenceEquals(engine, running) || manualCameraBypass || splitCompareArmed)
                        throw new InvalidOperationException("Cut leaked program state or disrupted the worker.");
                    TogglePrivacyCut();
                }
                await Until(() => output.HasFrame, 10000, "post-cut recovery");
                Stop();
                if (preview.Frame != null || (output != null && output.HasFrame))
                    throw new InvalidOperationException("Stop retained a frame.");
                Start(true);
                await Until(() => preview.Frame != null, 5000, "restart");
                Stop();
                File.WriteAllText(resultPath, new JavaScriptSerializer().Serialize(new {
                    result = "passed", cases = new[] { "profile validation", "profile round trip", "startup output pixels black", "transform",
                    "pop-out resized", "tracking loss pixels black", "recovery", "apply blackout", "neutral blackout",
                    "reapply", "six immediate cut pixel checks and release", "stop blackout", "relaunch" }, metrics = measured, preview_fps = studio,
                    clean_window_fps = clean }));
            }
            catch (Exception error)
            {
                File.WriteAllText(resultPath, error.ToString() + "\r\n" + status.Text + "\r\n" +
                    (engine == null ? "" : engine.DiagnosticTail()) + "\r\n" +
                    new JavaScriptSerializer().Serialize(metricHistory));
                Environment.ExitCode = 2;
            }
            finally { Close(); }
        }
    }
}
