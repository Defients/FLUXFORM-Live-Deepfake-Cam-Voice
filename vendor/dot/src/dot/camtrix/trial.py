"""Explicitly timed measurement window inside DOT's existing live preview loop."""

import json
import os
from time import perf_counter


class LiveTrial:
    def __init__(self, specification, scope, capture):
        options = json.loads(specification)
        self.duration = float(options["seconds"])
        self.warmup = float(options["warmup"])
        if not 3 <= self.duration <= 600 or not 0 <= self.warmup <= 120:
            raise ValueError("Invalid CAMTRIX benchmark window")
        if scope is None:
            raise ValueError("CAMTRIX live comparison requires FLUXSCOPE")
        self.scope, self.capture = scope, capture
        self.first_frame = self.started = None
        self.deadline = perf_counter() + self.duration + self.warmup + 45
        self.complete = False

    @classmethod
    def from_env(cls, scope, capture):
        spec = os.environ.get("DOT_CAMTRIX_LIVE_TRIAL")
        return cls(spec, scope, capture) if spec else None

    def frame(self):
        now = perf_counter()
        if self.first_frame is None:
            self.first_frame = now
        if self.started is None and now - self.first_frame >= self.warmup:
            self.scope.reset()
            if self.scope.resources:
                self.scope.resources.samples.clear()
            if hasattr(self.capture, "reset_metrics"):
                self.capture.reset_metrics()
            self.started = perf_counter()
            print("[CAMTRIX] Measuring live pipeline for %.1f seconds" % self.duration, flush=True)

    def is_finished(self):
        now = perf_counter()
        if self.started is not None and now - self.started >= self.duration:
            self.complete = True
            return True
        if now > self.deadline:
            raise RuntimeError("Live benchmark timed out before establishing its measurement window")
        return False

    def finish(self):
        self.scope.trial_result = dict(completed=self.complete, target_seconds=self.duration, warmup=self.warmup)
        if self.started is not None:
            self.scope.final_elapsed = max(0, perf_counter() - self.scope.started)
        if hasattr(self.capture, "snapshot"):
            self.scope.camera_report = self.capture.snapshot()
