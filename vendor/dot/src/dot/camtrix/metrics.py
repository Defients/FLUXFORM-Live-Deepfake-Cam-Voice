"""Bounded producer-side measurements. Sample equality is a proxy for repeated content."""
from collections import Counter, deque
from math import ceil
import os
from time import perf_counter, process_time, thread_time

import numpy as np


def distribution(values):
    if not values:
        return None
    ordered = sorted(values)

    def quantile(percentile):
        point = (len(ordered) - 1) * percentile
        lo = int(point)
        return ordered[lo] + (ordered[ceil(point)] - ordered[lo]) * (point - lo)

    return dict(n=len(ordered), mean=sum(ordered) / len(ordered),
                p50=quantile(.5), p95=quantile(.95), p99=quantile(.99), max=ordered[-1])


class CaptureMetrics:
    def __init__(self):
        self.counts = Counter()
        self.samples = {name: deque(maxlen=4096) for name in ("conversion", "fingerprint", "source_interval")}
        self.first = self.last = self.previous = self.source_stamp = None
        self.started = perf_counter()
        self.cpu_start = process_time()
        self.worker_cpu = 0.0

    def reset_comparison(self):
        self.previous = self.source_stamp = None

    def observe(self, frame, stamp, device_stamp, conversion_ms):
        start, cpu = perf_counter(), thread_time()
        thumb = frame[::max(1, frame.shape[0] // 32), ::max(1, frame.shape[1] // 48), :]
        thumb = thumb.copy(order="C")
        duplicate = near = False
        if self.previous is not None:
            duplicate = np.array_equal(self.previous, thumb)
            if not duplicate:
                difference = np.abs(self.previous.astype(np.int16) - thumb)
                near = difference.mean() <= .25
        self.previous = thumb
        self.counts["frames"] += 1
        self.counts["sample_exact_duplicates"] += int(duplicate)
        self.counts["sample_near_duplicates"] += int(near)
        if self.first is None:
            self.first = stamp
        self.last = stamp
        if conversion_ms is not None:
            self.samples["conversion"].append(conversion_ms)
        if device_stamp is not None and self.source_stamp is not None:
            delta = (device_stamp - self.source_stamp) / 10_000
            if delta >= 0:
                self.samples["source_interval"].append(delta)
            if delta == 0:
                self.counts["duplicate_source_timestamps"] += 1
        self.source_stamp = device_stamp
        self.samples["fingerprint"].append((perf_counter() - start) * 1000)
        self.worker_cpu += thread_time() - cpu

    def report(self):
        now = perf_counter()
        seconds = max(now - self.started, 1e-9)
        span = self.last - self.first if self.last is not None else 0
        counts = dict(self.counts)
        arrivals = max(0, self.counts["frames"] - 1)
        dupes = self.counts["sample_exact_duplicates"]
        return dict(
            measurement_seconds=seconds, span_between_frames_seconds=span,
            fps={
                "capture": arrivals / span if span > 0 else None,
                "sample_distinct_estimate": max(0, arrivals - dupes) / span if span > 0 else None,
                "sample_duplicate": dupes / span if span > 0 else None,
                "sample_near_duplicate": self.counts["sample_near_duplicates"] / span if span > 0 else None,
                "arrivals_per_wall_second": self.counts["frames"] / seconds,
            },
            counts=counts,
            process_cpu_percent=100 * (process_time() - self.cpu_start) / seconds / (os.cpu_count() or 1),
            fingerprint_cpu_ms=self.worker_cpu * 1000,
            last_frame_age_ms=(now - self.last) * 1000 if self.last is not None else None,
            overhead_ms={name: distribution(values) for name, values in self.samples.items()},
        )
