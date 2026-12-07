"""Bounded per-stream telemetry. CUDA event spans can overlap host wall time."""
import json
import math
import os
from pathlib import Path
from collections import Counter, defaultdict, deque
from time import perf_counter

import torch


def distribution(values):
    if not values:
        return None
    ordered = sorted(values)

    def quantile(p):
        i = (len(ordered) - 1) * p
        lo = int(i)
        return ordered[lo] + (ordered[math.ceil(i)] - ordered[lo]) * (i - lo)

    return dict(n=len(ordered), mean=sum(ordered) / len(ordered),
                p50=quantile(.50), p95=quantile(.95), p99=quantile(.99),
                max=ordered[-1])


class FluxScope:
    """Single processing worker. Capture timestamps are taken after camera read."""
    def __init__(self, mode="sampled", cuda=False):
        if mode not in ("sampled", "detailed"):
            raise ValueError("FLUXSCOPE mode must be sampled or detailed")
        self.mode = mode
        self.cuda = cuda
        self.resources = None
        self.reset()

    def reset(self):
        self.started = perf_counter()
        self.count = Counter()
        self.samples = defaultdict(lambda: deque(maxlen=4096))
        self.pending = deque()
        self.sample = False
        self.last_input = self.last_inferred = self.first_capture = None
        self.last_capture = None
        self.last_preview = self.last_delivery = None
        self.face_count = 0
        self.capture_clock = None
        self.capture_frames = 0

    def begin(self, sequence, captured=None, camera=False):
        self.start_frame = perf_counter()
        self.captured = captured
        self.sequence = sequence
        self.face_count = 0
        self.count["inputs"] += 1
        self.sample = self.mode == "detailed" or (self.count["inputs"] - 1) % 10 == 0
        if self.last_input is not None:
            self.count["skipped_inputs"] += max(0, sequence - self.last_input - 1)
        self.last_input = sequence
        if camera:
            if captured is not None:
                self.samples["age_to_processing"].append((self.start_frame - captured) * 1000)
            if self.first_capture is None:
                self.first_capture = sequence
                self.capture_clock = captured
            self.capture_frames = sequence - self.first_capture
            self.last_capture = captured
        self.collect()

    def call(self, name, function, *args, **kwargs):
        if name == "simswap":
            self.face_count += 1
        if not self.sample:
            return function(*args, **kwargs)
        events = None
        if self.cuda and name in ("simswap", "simswap_ahead", "composite", "composite.upload", "composite.parsing", "composite.mask_prep", "composite.mask_warp", "composite.mask_finish", "composite.warp", "composite.blend", "composite.download", "gpen_forward", "gpen_upload", "gpen_download", "gpen_resident_prepare", "gpen_resident_blend", "gpen_resident_finish", "gpen_resident_download", "mouth_host_download", "mouth_reupload", "mouth_upload", "fluxdetail.detail", "fluxblend.boundary") and len(self.pending) < 64:
            events = [torch.cuda.Event(enable_timing=True) for _ in range(2)]
            events[0].record()
        then = perf_counter()
        result = function(*args, **kwargs)
        self.samples[name].append((perf_counter() - then) * 1000)
        if events:
            events[1].record()
            self.pending.append((name, *events))
        return result

    def collect(self):
        while self.pending and self.pending[0][2].query():
            name, start, end = self.pending.popleft()
            value = start.elapsed_time(end)
            self.samples["cuda_span." + name].append(value)
            hook = getattr(self, "sample_append_hook", None)
            if hook is not None:
                hook("cuda_span." + name, value)

    def finish(self):
        self.samples["processing"].append((perf_counter() - self.start_frame) * 1000)
        if self.face_count:
            self.count["face_forwards"] += self.face_count
            self.count["inferred"] += 1
            if self.last_inferred != self.sequence:
                self.count["unique_transformed"] += 1
            self.last_inferred = self.sequence
        else:
            self.count["passthrough"] += 1

    def present(self, sink, captured=None, sequence=None):
        if sequence is None:
            sequence = self.sequence
        if sequence == getattr(self, "last_" + sink, None):
            self.count["repeat_" + sink] += 1
        setattr(self, "last_" + sink, sequence)
        self.count[sink] += 1
        captured = self.captured if captured is None else captured
        if captured is not None:
            self.samples["age_to_" + sink].append((perf_counter() - captured) * 1000)

    def panel(self):
        report = self.report()
        age = report["stages_ms"].get("age_to_preview")
        capture = report["fps"]["capture"]
        header = "FLUXSCOPE  camera %s  swap %.1f FPS  age P95 %s ms  skipped %d" % (
            "--" if capture is None else "%.1f" % capture, report["fps"]["inference"],
            "--" if age is None else round(age["p95"]), report["counts"]["skipped_inputs"])
        # Compare disjoint host boundaries. CUDA and nested GPEN spans overlap.
        stages = [(report["stages_ms"][name]["mean"], name) for name in
                  ("detection_align", "pre_crease", "simswap", "gpen_crop", "gpen_full_frame",
                   "post_crease", "mouth_landmarks_warp", "composite", "face_geometry", "derma",
                   "trachea", "limbs") if name in report["stages_ms"]]
        detail = ""
        if stages:
            longest, name = max(stages)
            detail = "Largest sampled host stage: %s %.1f ms" % (name, longest)
        if self.resources:
            self.resources.sample(perf_counter())
            if self.resources.samples:
                device = self.resources.samples[-1]
                if device["gpu_percent"] is not None and device["used_mib"] is not None:
                    detail += "  GPU %d%%  %.1f GiB used" % (
                        device["gpu_percent"], device["used_mib"] / 1024)
        camera = report.get("camtrix")
        if camera:
            distinct = camera["fps"]["sample_distinct_estimate"]
            if distinct is not None:
                header += "  distinct est. %.1f / %s" % (distinct, camera["fps"]["requested"])
        return header, detail

    def report(self, elapsed=None):
        self.collect()
        if elapsed is None:
            elapsed = getattr(self, "final_elapsed", None)
        seconds = max(1e-9, elapsed if elapsed is not None else perf_counter() - self.started)
        counts = {k: self.count[k] for k in ("inputs", "inferred", "unique_transformed",
                  "face_forwards", "passthrough", "skipped_inputs", "preview", "delivery", "repeat_preview", "repeat_delivery", "processing_errors")}
        neotrix = getattr(self, "neotrix", None)
        if neotrix is not None:
            counts.update({key: value for key, value in self.count.items() if key.startswith("neotrix.")})
        counts.update({key: value for key, value in self.count.items() if key.startswith(("fluxdetail.", "fluxblend."))})
        capture_span = (self.last_capture - self.capture_clock
                        if self.last_capture is not None else 0)
        camera = getattr(self, "camera_report", None)
        if camera is None and getattr(self, "camera", None) is not None:
            camera = self.camera.snapshot()
        return dict(seconds=seconds, mode=self.mode, counts=counts, fps={
            "capture": (camera["fps"]["capture"] if camera else
                        (self.capture_frames / capture_span if capture_span > 0 else None)),
            "inference": counts["unique_transformed"] / seconds,
            "unique_transformed": counts["unique_transformed"] / seconds,
            "preview": counts["preview"] / seconds if counts["preview"] else None,
            "delivery": counts["delivery"] / seconds if counts["delivery"] else None,
        }, stages_ms={name: distribution(values) for name, values in self.samples.items()},
                    unread_cuda_spans=len(self.pending), **({"camtrix": camera} if camera else {}),
                    **({"neotrix": neotrix} if neotrix is not None else {}))


def live_scope(option, show_fps):
    mode = getattr(option, "fluxscope_mode", None) or os.environ.get(
        "DOT_FLUXSCOPE", "sampled" if show_fps else "off")
    if mode.lower() == "off" or not hasattr(option, "fluxscope"):
        return None
    scope = FluxScope(mode.lower(), cuda=option.use_gpu and torch.cuda.is_available())
    if scope.cuda:
        from .flux_resources import DeviceSamples
        scope.resources = DeviceSamples()
    return scope


def save_live(scope):
    out = Path(os.environ.get("DOT_FLUXSCOPE_REPORT", "reports/fluxscope-live.json"))
    out.parent.mkdir(parents=True, exist_ok=True)
    report = scope.report()
    if hasattr(scope, "live_loop"):
        report["live_loop"] = scope.live_loop
    if hasattr(scope, "trial_result"):
        report["trial"] = scope.trial_result
    if scope.resources:
        report["device_samples"] = scope.resources.report()
        scope.resources.close()
    out.write_text(json.dumps(report, indent=2), encoding="utf-8")


def run_stage(scope, name, function, *args, **kwargs):
    if scope is None:
        return function(*args, **kwargs)
    return scope.call(name, function, *args, **kwargs)
