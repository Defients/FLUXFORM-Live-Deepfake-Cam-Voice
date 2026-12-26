using System;
using System.Collections.Generic;
using System.Globalization;
using System.Linq;

namespace Fluxform
{
    internal enum TempoHealth { Unavailable, CameraBound, Healthy, Strained, Critical }
    internal enum TempoActionKind { None, Navigate, Parameter }

    internal sealed class TempoStage
    {
        public string Id, Label, Detail;
        public string ParentId;
        public double MeanMs, P95Ms, Share;
        public int Count;
        public bool Nested, Available;
        public double? GpuMs;
    }

    internal sealed class TempoAdvice
    {
        public string Id, Title, Evidence, QualityNote, Destination, Search, ParameterKey;
        public object ParameterValue;
        public TempoActionKind ActionKind;
        public int Priority;
    }

    internal sealed class TempoAnalysis
    {
        public TempoHealth Health = TempoHealth.Unavailable;
        public string Verdict = "Waiting for live measurements";
        public string Summary = "TEMPO reports only measured engine evidence.";
        public double? CaptureFps, TransformFps, ProcessingMeanMs, ProcessingP95Ms, DisplayAgeP95Ms;
        public double FrameBudgetMs;
        public TempoStage Dominant;
        public readonly List<TempoStage> Stages = new List<TempoStage>();
        public readonly List<TempoAdvice> Advice = new List<TempoAdvice>();
    }

    internal enum TransformPaceState { Unavailable, Warming, Steady, Uneven, Underperforming }

    internal sealed class TransformPaceAssessment
    {
        public TransformPaceState State = TransformPaceState.Unavailable;
        public double TargetFps;
        public double MeanFps;
        public double MinFps;
        public double MaxFps;
        public int Samples;
        public int SevereDrops;
        public bool PacingUneven;
    }

    // Compact footer assessment over the same measured telemetry rows used by
    // FLUXSCOPE/TEMPO.  It is intentionally pure and conservative: startup,
    // telemetry discontinuities and deliberate non-transforming presentation
    // states never become invented performance faults, while persistent
    // undershoot and repeated drops are distinguished from transient jitter.
    internal static class TransformPaceAnalyzer
    {
        private const int WindowSamples = 4;
        private const int MinimumSamples = 3;
        private const double TelemetryGapBoundarySeconds = 2.75;

        private static double? Number(object value)
        {
            if (value == null || value is bool) return null;
            try { return Convert.ToDouble(value, CultureInfo.InvariantCulture); }
            catch (Exception) { return null; }
        }

        private static double? Metric(Dictionary<string, object> row, params string[] keys)
        {
            if (row == null) return null;
            foreach (string key in keys)
            {
                object value;
                if (!row.TryGetValue(key, out value)) continue;
                double? number = Number(value);
                if (number != null) return number;
            }
            return null;
        }

        private static bool Flag(Dictionary<string, object> row, string key)
        {
            object value;
            if (row == null || !row.TryGetValue(key, out value) || value == null) return false;
            try { return Convert.ToBoolean(value, CultureInfo.InvariantCulture); }
            catch (Exception) { return false; }
        }

        private static bool IntentionallyNotTransforming(Dictionary<string, object> row)
        {
            return Flag(row, "identity_transition_active") || Flag(row, "manual_camera_active") ||
                Flag(row, "live_camera_active") || Flag(row, "held_active");
        }

        private static bool UnevenFramePacing(Dictionary<string, object> row)
        {
            double? mean = Metric(row, "send_interval_mean", "wire_interval_mean_ms");
            if (mean == null || mean.Value <= 0) return false;
            double? p95 = Metric(row, "send_interval_p95", "wire_interval_p95_ms");
            double? p99 = Metric(row, "send_interval_p99", "wire_interval_p99_ms");
            return p95 != null && p95.Value > mean.Value * 1.55 ||
                p99 != null && p99.Value > mean.Value * 1.85;
        }

        public static TransformPaceAssessment Analyze(List<Dictionary<string, object>> rows, int requestedFps)
        {
            var result = new TransformPaceAssessment();
            if (rows == null || rows.Count == 0) return result;

            var samples = new List<double>();
            var sampleRows = new List<Dictionary<string, object>>();
            bool sawPositive = false;
            double negotiatedTarget = 0, captureRequested = 0, lastTelemetryUnixMs = 0;
            bool haveTelemetryTimestamp = false;
            foreach (var row in rows)
            {
                if (row == null) continue;
                double? telemetryUnixMs = Metric(row, "telemetry_unix_ms");
                if (telemetryUnixMs != null)
                {
                    if (haveTelemetryTimestamp &&
                        (telemetryUnixMs.Value - lastTelemetryUnixMs) / 1000.0 > TelemetryGapBoundarySeconds)
                    {
                        samples.Clear();
                        sampleRows.Clear();
                    }
                    lastTelemetryUnixMs = telemetryUnixMs.Value;
                    haveTelemetryTimestamp = true;
                }
                double? negotiated = Metric(row, "capture_negotiated");
                if (negotiated != null && negotiated.Value > 0) negotiatedTarget = negotiated.Value;
                double? rowRequested = Metric(row, "capture_requested");
                if (rowRequested != null && rowRequested.Value > 0) captureRequested = rowRequested.Value;

                double? transformed = Metric(row, "transformed_fps", "processed");
                if (transformed == null) continue;
                if (IntentionallyNotTransforming(row))
                {
                    samples.Clear();
                    sampleRows.Clear();
                    sawPositive = false;
                    continue;
                }
                if (!sawPositive)
                {
                    if (transformed.Value <= .05) continue;
                    sawPositive = true;
                }
                samples.Add(transformed.Value);
                sampleRows.Add(row);
            }
            while (samples.Count > WindowSamples)
            {
                samples.RemoveAt(0);
                sampleRows.RemoveAt(0);
            }

            double target = requestedFps > 0 ? requestedFps : captureRequested;
            if (target <= 0) target = negotiatedTarget;
            else if (negotiatedTarget > 0) target = Math.Min(target, negotiatedTarget);
            result.TargetFps = target;
            result.Samples = samples.Count;
            if (samples.Count == 0 || target <= 0) return result;
            if (samples.Count < MinimumSamples)
            {
                result.State = TransformPaceState.Warming;
                return result;
            }

            double mean = 0, minimum = double.MaxValue, maximum = 0;
            foreach (double sample in samples)
            {
                mean += sample;
                minimum = Math.Min(minimum, sample);
                maximum = Math.Max(maximum, sample);
            }
            mean /= samples.Count;
            result.MeanFps = mean;
            result.MinFps = minimum;
            result.MaxFps = maximum;

            double meanRatio = mean / target;
            double minimumRatio = minimum / target;
            double spread = mean > .001 ? (maximum - minimum) / mean : 1.0;
            int severeDrops = 0;
            foreach (double sample in samples)
                if (sample < target * .55) severeDrops++;
            result.SevereDrops = severeDrops;
            foreach (var row in sampleRows)
                result.PacingUneven = result.PacingUneven || UnevenFramePacing(row);

            if (meanRatio < .70 || severeDrops >= 2)
                result.State = TransformPaceState.Underperforming;
            else if (meanRatio < .88 || minimumRatio < .78 || spread > .22 || result.PacingUneven)
                result.State = TransformPaceState.Uneven;
            else
                result.State = TransformPaceState.Steady;
            return result;
        }
    }

    // FLUX//TEMPO is deliberately pure analysis: it reads the same telemetry the
    // engine already emits, never mutates appearance state, and never fabricates
    // unavailable measurements.  Nested stages remain labelled as nested because
    // mouth/refinement and restoration spans overlap rather than forming an exact sum.
    internal static class TempoAnalyzer
    {
        private static double? Number(object value)
        {
            if (value == null || value is bool) return null;
            try { return Convert.ToDouble(value, CultureInfo.InvariantCulture); }
            catch (Exception) { return null; }
        }

        private static Dictionary<string, object> Map(object value)
        {
            return value as Dictionary<string, object>;
        }

        private static bool On(Dictionary<string, object> geometry, string key)
        {
            object value;
            if (geometry == null || !geometry.TryGetValue(key, out value) || value == null) return false;
            try { return Convert.ToBoolean(value, CultureInfo.InvariantCulture); }
            catch (Exception) { return false; }
        }

        private sealed class Stat
        {
            public double Mean, P95; public int Count; public bool Present;
        }

        private static Stat StageStat(Dictionary<string, object> window, string key)
        {
            var result = new Stat();
            object row;
            if (window == null || !window.TryGetValue(key, out row)) return result;
            var map = Map(row);
            if (map == null) return result;
            double? mean = Number(map.ContainsKey("mean") ? map["mean"] : null);
            if (mean == null) return result;
            result.Present = true;
            result.Mean = mean.Value;
            result.P95 = Number(map.ContainsKey("p95") ? map["p95"] : null) ?? mean.Value;
            double? n = Number(map.ContainsKey("n") ? map["n"] : null);
            result.Count = n == null ? 0 : (int)n.Value;
            return result;
        }

        // Launch-ahead overlap times the real identity dispatch as simswap_ahead
        // (in the dispatching frame's window) while consumption fires a near-zero
        // bookkeeping "simswap" stage. Neither row alone is the per-frame cost:
        // each fires at most once per processed frame, so the honest identity cost
        // is the sum of means. P95 sums are a conservative upper bound; Count uses
        // the larger sample count so cadence amortization treats the pair as the
        // single per-frame operation it is.
        private static Stat CombinedStageStat(Dictionary<string, object> window, params string[] keys)
        {
            var result = new Stat();
            double mean = 0, p95 = 0;
            int count = 0;
            bool any = false;
            foreach (string key in keys)
            {
                var stat = StageStat(window, key);
                if (!stat.Present) continue;
                any = true;
                mean += stat.Mean;
                p95 += stat.P95;
                if (stat.Count > count) count = stat.Count;
            }
            if (!any) return result;
            result.Present = true;
            result.Mean = mean;
            result.P95 = p95;
            result.Count = count;
            return result;
        }

        private static void AddStage(TempoAnalysis result, string id, string label, string detail,
                                     Stat stat, double processingMean, int processingCount, bool nested,
                                     string parentId = null)
        {
            if (!stat.Present || stat.Count <= 0 || stat.Mean <= 0) return;
            double cadence = processingCount > 0 && stat.Count > 0 ? Math.Min(1.0, (double)stat.Count / processingCount) : 1.0;
            double amortizedMean = stat.Mean * cadence;
            double amortizedP95 = stat.P95 * cadence;
            result.Stages.Add(new TempoStage {
                Id = id, Label = label, Detail = detail + (cadence < .999 ? " · cadence-amortized" : ""),
                ParentId = parentId,
                MeanMs = amortizedMean, P95Ms = amortizedP95,
                Count = stat.Count, Share = processingMean > 0 ? amortizedMean / processingMean : 0,
                Nested = nested, Available = true
            });
        }

        private static void AddScalarStage(TempoAnalysis result, Dictionary<string, object> metrics,
                                           string id, string label, string detail, string meanKey, string p95Key,
                                           double processingMean, bool nested)
        {
            double? mean = Number(metrics.ContainsKey(meanKey) ? metrics[meanKey] : null);
            if (mean == null || mean.Value <= 0) return;
            double? p95 = Number(metrics.ContainsKey(p95Key) ? metrics[p95Key] : null);
            result.Stages.Add(new TempoStage {
                Id = id, Label = label, Detail = detail, MeanMs = mean.Value, P95Ms = p95 ?? mean.Value,
                Count = 1, Share = processingMean > 0 ? mean.Value / processingMean : 0,
                Nested = nested, Available = true
            });
        }

        private static TempoStage Find(TempoAnalysis result, string id)
        {
            return result.Stages.FirstOrDefault(s => s.Id == id);
        }

        // Composite sub-stages are nested inside the host "composite" span and
        // carry an optional CUDA-event span (cuda_span.<id>) recorded on sampled
        // frames: the GPU number isolates device work from host time spent
        // absorbing queued async kernels at a synchronization point.
        private static void AddCompositeStage(TempoAnalysis result, Dictionary<string, object> window,
                                              string id, string label, string detail,
                                              double processingMean, int processingCount)
        {
            AddStage(result, id, label, detail, StageStat(window, id), processingMean, processingCount, true, "composite");
            var stage = Find(result, id);
            var gpu = StageStat(window, "cuda_span." + id);
            if (stage != null && gpu.Present && gpu.Count > 0 && gpu.Mean > 0)
            {
                stage.GpuMs = gpu.Mean;
                stage.Detail += " · GPU " + gpu.Mean.ToString("0.0", CultureInfo.InvariantCulture) + " ms";
            }
        }

        private static void Advice(TempoAnalysis result, string id, string title, string evidence,
                                   string quality, string destination, string search,
                                   TempoActionKind kind, string parameterKey, object parameterValue, int priority)
        {
            if (result.Advice.Any(a => a.Id == id)) return;
            result.Advice.Add(new TempoAdvice {
                Id = id, Title = title, Evidence = evidence, QualityNote = quality,
                Destination = destination, Search = search, ActionKind = kind,
                ParameterKey = parameterKey, ParameterValue = parameterValue, Priority = priority
            });
        }

        public static TempoAnalysis Analyze(Dictionary<string, object> metrics, int requestedFps,
                                            Dictionary<string, object> geometry)
        {
            var result = new TempoAnalysis();
            result.FrameBudgetMs = requestedFps > 0 ? 1000.0 / requestedFps : 0;
            if (metrics == null) return result;

            object raw;
            result.CaptureFps = metrics.TryGetValue("capture", out raw) ? Number(raw) : null;
            result.TransformFps = metrics.TryGetValue("transformed_fps", out raw) ? Number(raw) : null;
            result.ProcessingMeanMs = metrics.TryGetValue("mean", out raw) ? Number(raw) : null;
            result.ProcessingP95Ms = metrics.TryGetValue("processing_p95", out raw) ? Number(raw) : null;
            result.DisplayAgeP95Ms = metrics.TryGetValue("display_age_p95_ms", out raw) ? Number(raw) : null;
            var window = metrics.TryGetValue("stage_window_ms", out raw) ? Map(raw) : null;
            if (result.ProcessingMeanMs == null || result.TransformFps == null)
            {
                result.Verdict = "Waiting for measured transform telemetry";
                result.Summary = "Start the camera or synthetic demo; TEMPO will use the engine's measured window rather than estimates.";
                return result;
            }

            double processing = result.ProcessingMeanMs.Value;
            int processingCount = Math.Max(1, StageStat(window, "processing").Count);
            AddStage(result, "detection", "Detection + alignment", "face tracking and crop setup", StageStat(window, "detection_align"), processing, processingCount, false);
            AddStage(result, "identity", "Identity generation", "neural identity synthesis", CombinedStageStat(window, "simswap", "simswap_ahead"), processing, processingCount, false);
            var crop = StageStat(window, "gpen_crop");
            var full = StageStat(window, "gpen_full_frame");
            AddStage(result, "restoration", "Restoration", "face detail restoration span", crop.Present ? crop : full, processing, processingCount, false);
            AddStage(result, "mouth", "Mouth refinement", "midline / Philtrum / Lip shape host span", StageStat(window, "mouth_landmarks_warp"), processing, processingCount, true);
            AddStage(result, "ocular", "Eye refinement", "Eye effects nested inside mouth refinement", StageStat(window, "ocular"), processing, processingCount, true, "mouth");
            AddStage(result, "composite", "Compositing", "final face/frame compositor", StageStat(window, "composite"), processing, processingCount, false);
            AddCompositeStage(result, window, "composite.upload", "Frame upload", "H2D frame tensor + normalize", processing, processingCount);
            AddCompositeStage(result, window, "composite.parsing", "Face parsing", "BiSeNet segmentation + soft mask (parsing compositor)", processing, processingCount);
            AddCompositeStage(result, window, "composite.mask_prep", "Mask prep", "validity/ellipse mask construction", processing, processingCount);
            AddCompositeStage(result, window, "composite.mask_warp", "Mask warp", "compositing mask affine resample (unpacked path)", processing, processingCount);
            AddCompositeStage(result, window, "composite.mask_finish", "Mask finish", "threshold, erosion and edge feather", processing, processingCount);
            AddCompositeStage(result, window, "composite.warp", "Inverse warp", "crop-to-frame affine resample", processing, processingCount);
            AddCompositeStage(result, window, "composite.blend", "Frame blend", "mask multiply-add into the camera frame", processing, processingCount);
            AddCompositeStage(result, window, "composite.download", "Frame download", "D2H readback + uint8; synchronizes queued CUDA work", processing, processingCount);
            AddScalarStage(result, metrics, "cosmetrix", "Makeup renderer", "Makeup deterministic render pass", "cosmetrix_mean", "cosmetrix_p95", processing, false);
            AddScalarStage(result, metrics, "encode", "Encode + publish", "frame encode and publish cost", "encode_mean", "encode_p95", processing, false);
            AddScalarStage(result, metrics, "transport", "Transport handoff", "pipe/shared-memory handoff", "pipe_mean", "pipe_p95", processing, false);
            result.Stages.Sort((a, b) => b.MeanMs.CompareTo(a.MeanMs));
            result.Dominant = result.Stages.Count == 0 ? null : result.Stages[0];

            double fps = result.TransformFps.Value;
            double capture = result.CaptureFps ?? 0;
            bool captureLimited = requestedFps > 0 && capture > 0 && capture < requestedFps * .88 &&
                                  fps >= capture * .78;
            bool overBudget = result.FrameBudgetMs > 0 && processing > result.FrameBudgetMs;
            bool p95BadlyOver = result.FrameBudgetMs > 0 && result.ProcessingP95Ms != null &&
                                result.ProcessingP95Ms.Value > result.FrameBudgetMs * 1.35;

            if (captureLimited)
            {
                result.Health = TempoHealth.CameraBound;
                result.Verdict = "Capture is the current limiter";
                result.Summary = "The camera is supplying about " + capture.ToString("0.0", CultureInfo.InvariantCulture) +
                    " fps against a " + requestedFps.ToString(CultureInfo.InvariantCulture) +
                    " fps request; processing is not the primary bottleneck in this window.";
                Advice(result, "inspect-capture", "Inspect negotiated camera mode",
                    "Measured capture is below the requested frame rate while transformed output is tracking the camera supply.",
                    "No visual-quality tradeoff. Use a camera mode that truly advertises the desired rate.",
                    "Capture", "", TempoActionKind.Navigate, null, null, 100);
            }
            else
            {
                bool critical = p95BadlyOver || (requestedFps > 0 && fps < requestedFps * .55);
                bool strained = critical || overBudget || (requestedFps > 0 && fps < requestedFps * .85);
                result.Health = critical ? TempoHealth.Critical : strained ? TempoHealth.Strained : TempoHealth.Healthy;
                result.Verdict = critical ? "Transform pipeline is critically over budget" :
                    strained ? "Transform pipeline is under strain" : "Transform pipeline is within budget";
                if (result.Dominant != null)
                    result.Summary = result.Dominant.Label + " is the largest measured span: " +
                        result.Dominant.MeanMs.ToString("0.0", CultureInfo.InvariantCulture) + " ms mean (" +
                        (result.Dominant.Share * 100).ToString("0", CultureInfo.InvariantCulture) +
                        "% of the measured processing span; nested spans may overlap).";
                else
                    result.Summary = "Measured processing is " + processing.ToString("0.0", CultureInfo.InvariantCulture) +
                        " ms mean; detailed stage spans are not yet available.";
            }

            var ocular = Find(result, "ocular");
            if (!captureLimited && ocular != null && ocular.MeanMs >= 2.0 &&
                (ocular.Share >= .07 || ocular.MeanMs >= 4.0) && On(geometry, "oculatrix_enabled"))
            {
                Advice(result, "disable-ocular", "Temporarily disable eye refinement",
                    "Eye effects measured " + ocular.MeanMs.ToString("0.0", CultureInfo.InvariantCulture) +
                    " ms mean inside the mouth/refinement span.",
                    "Eye detail shaping stops until re-enabled; the rest of the look is retained. This is a normal undoable edit.",
                    "Performance", "Eye effects", TempoActionKind.Parameter, "oculatrix_enabled", false, 90);
            }

            var mouth = Find(result, "mouth");
            if (!captureLimited && mouth != null && (mouth.MeanMs >= 7.0 || mouth.Share >= .18) &&
                (On(geometry, "philtrix_enabled") || On(geometry, "liptrix_enabled") || On(geometry, "midline_enabled")))
            {
                Advice(result, "tune-mouth", "Review mouth refinement switches",
                    "Mouth refinement measured " + mouth.MeanMs.ToString("0.0", CultureInfo.InvariantCulture) +
                    " ms mean and is a host span that includes nested eye work.",
                    "Disabling Philtrum, Lip shape or midline work reduces facial detail shaping; choose the least important subsystem rather than blindly clearing the look.",
                    "Refinement", "Philtrum", TempoActionKind.Navigate, null, null, 80);
            }

            var restoration = Find(result, "restoration");
            if (!captureLimited && restoration != null && (restoration.MeanMs >= 12.0 || restoration.Share >= .25))
            {
                Advice(result, "tune-restoration", "Review restoration blend",
                    "Restoration measured " + restoration.MeanMs.ToString("0.0", CultureInfo.InvariantCulture) +
                    " ms mean, including CUDA synchronization inside the provider span.",
                    "Lower restoration strength preserves geometry but may reduce fine detail. Do not use this as evidence against the core swap itself.",
                    "Refinement", "GPEN", TempoActionKind.Navigate, null, null, 70);
            }

            var cosmetrix = Find(result, "cosmetrix");
            if (!captureLimited && cosmetrix != null && (cosmetrix.MeanMs >= 2.0 || cosmetrix.Share >= .07) &&
                On(geometry, "cosmetrix_enabled"))
            {
                Advice(result, "tune-cosmetrix", "Review makeup and blemish passes",
                    "Makeup measured " + cosmetrix.MeanMs.ToString("0.0", CultureInfo.InvariantCulture) +
                    " ms mean in the final renderer.",
                    "Reducing complexion, Blemish or effect intensity can soften the finish; the underlying transformation is unchanged.",
                    "Makeup", "blemish", TempoActionKind.Navigate, null, null, 60);
            }

            var composite = Find(result, "composite");
            var encode = Find(result, "encode");
            var transport = Find(result, "transport");
            double tail = (composite == null ? 0 : composite.MeanMs) + (encode == null ? 0 : encode.MeanMs) +
                          (transport == null ? 0 : transport.MeanMs);
            if (!captureLimited && tail >= 10.0)
            {
                Advice(result, "inspect-output-path", "Inspect compositor and output path",
                    "Composite/encode/transport together measured about " + tail.ToString("0.0", CultureInfo.InvariantCulture) + " ms.",
                    "Changing compositor or capture/output settings affects delivery cost rather than facial appearance.",
                    "Settings", "compositor", TempoActionKind.Navigate, null, null, 50);
            }

            result.Advice.Sort((a, b) => b.Priority.CompareTo(a.Priority));
            while (result.Advice.Count > 3) result.Advice.RemoveAt(result.Advice.Count - 1);
            return result;
        }
    }
}
