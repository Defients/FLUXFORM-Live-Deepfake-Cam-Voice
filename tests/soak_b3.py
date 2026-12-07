"""b3 30-minute SHM soak with explicit evidence gates.

Rows are authoritative in the benchmark NDJSON stream.  The compact child JSON
only proves clean final completion; if it is missing the NDJSON is still used
for diagnosis but the soak gate fails.
"""
import argparse
import json
import math
from pathlib import Path
import sys
import time

HERE = Path(__file__).resolve().parent
sys.path.insert(0, str(HERE))
import benchmark_parity as base  # noqa: E402

RESOURCE_KEYS = {
    "managed_mib": {"unit": "MiB/min", "slope_max": 0.15, "drift_max": 15.0},
    "working_set_mib": {"unit": "MiB/min", "slope_max": 0.50, "drift_max": 25.0},
    "worker_working_set_mib": {"unit": "MiB/min", "slope_max": 0.50, "drift_max": 50.0},
    "gdi_objects": {"unit": "objects/min", "slope_max": 0.20, "drift_max": 5.0},
    "process_handles": {"unit": "handles/min", "slope_max": 0.50, "drift_max": 10.0},
}


def linfit(xs, ys):
    if len(xs) < 3:
        return {"slope": None, "r2": None}
    xm = sum(xs) / len(xs); ym = sum(ys) / len(ys)
    sxx = sum((x - xm) ** 2 for x in xs)
    if sxx == 0:
        return {"slope": None, "r2": None}
    slope = sum((x - xm) * (y - ym) for x, y in zip(xs, ys)) / sxx
    intercept = ym - slope * xm
    ssres = sum((y - (intercept + slope * x)) ** 2 for x, y in zip(xs, ys))
    sstot = sum((y - ym) ** 2 for y in ys)
    return {"slope": slope, "intercept": intercept,
            "r2": (1 - ssres / sstot) if sstot else 1.0}


def minute_series(rows, key, qpf=10000000.0):
    points = []
    if not rows:
        return []
    t0 = float(rows[0].get("telemetry_qpc") or 0)
    buckets = {}
    for row in rows:
        value = row.get(key)
        qpc = row.get("telemetry_qpc")
        if value is None or qpc is None:
            continue
        minute = int(((float(qpc) - t0) / qpf) // 60)
        buckets.setdefault(minute, []).append(float(value))
    return [{"minute": minute, "mean": sum(vals) / len(vals), "n": len(vals)}
            for minute, vals in sorted(buckets.items())]


def resource_analysis(rows):
    out = {}
    for key, gate in RESOURCE_KEYS.items():
        series = minute_series(rows, key)
        # Ignore the first two minutes as initialization/caching warm-in.  The
        # gate is then the continuing post-warmup trend, not startup allocation.
        post = [p for p in series if p["minute"] >= 2]
        xs = [float(p["minute"]) for p in post]
        ys = [float(p["mean"]) for p in post]
        fit = linfit(xs, ys)
        first5 = [p["mean"] for p in post if p["minute"] < 7]
        last5 = [p["mean"] for p in post if p["minute"] >= max(xs or [0]) - 4]
        drift = None
        if first5 and last5:
            drift = sum(last5) / len(last5) - sum(first5) / len(first5)
        slope = fit.get("slope")
        continuing_positive = bool(slope is not None and slope > gate["slope_max"] and
                                   drift is not None and drift > gate["drift_max"])
        if continuing_positive:
            classification = "continuing_post_warmup_growth"
        elif slope is not None and abs(slope) <= gate["slope_max"]:
            classification = "flat_or_bounded_after_initialization"
        elif slope is not None and slope < 0:
            classification = "declining_after_initialization"
        else:
            classification = "positive_but_below_explicit_gate"
        out[key] = {"series": series, "post_warmup_fit": fit,
                    "first_post5_mean": sum(first5) / len(first5) if first5 else None,
                    "last_post5_mean": sum(last5) / len(last5) if last5 else None,
                    "post_warmup_drift": drift, "classification": classification,
                    "gate": {"slope_max_per_min": gate["slope_max"], "drift_max": gate["drift_max"],
                             "passed": not continuing_positive}}
    return out


def analyze_soak(rows, evidence, requested_duration):
    failures = []
    qpf = 10000000.0
    markers = evidence.get("stream_markers") or {}
    start = (markers.get("active_start") or {}).get("qpc")
    end = (markers.get("active_end") or {}).get("qpc")
    completion_defect = evidence.get("completion_defect")
    if completion_defect:
        failures.append("child/final serialization completion defect: " + str(completion_defect)[:300])
    duration_s = None
    if start is not None and end is not None:
        duration_s = (float(end) - float(start)) / qpf
    if duration_s is None or duration_s < requested_duration - .25:
        if duration_s is None:
            failures.append("active window incomplete: active_end marker/duration missing; requested %d s" % requested_duration)
        else:
            failures.append("active window incomplete: %.3f s of requested %d s" % (duration_s, requested_duration))
    qpcs = [float(r["telemetry_qpc"]) for r in rows if r.get("telemetry_qpc") is not None]
    gaps = []
    if len(qpcs) > 1:
        gaps = [(b - a) / qpf for a, b in zip(qpcs, qpcs[1:])]
    max_gap = max(gaps) if gaps else None
    if max_gap is None or max_gap > 1.5:
        failures.append("telemetry row gap exceeded 1.5 s or no row timing exists: max=%s" % max_gap)
    if qpcs and start is not None and end is not None:
        leading = (min(qpcs) - float(start)) / qpf
        trailing = (float(end) - max(qpcs)) / qpf
        if leading > 1.5 or trailing > 1.5:
            failures.append("rows do not cover active endpoints: leading %.3f s trailing %.3f s" %
                            (leading, trailing))
    else:
        leading = trailing = None

    production = []
    held_exceptions = 0
    zero_rows = []
    for row in rows:
        fps = row.get("clean_paint_unique_fps")
        held = bool(row.get("held_active"))
        if held:
            held_exceptions += 1
            continue
        if fps is not None:
            production.append(float(fps))
            if float(fps) <= 0:
                zero_rows.append(row.get("_streamed_index"))
    if not production or zero_rows:
        failures.append("non-held clean-output production was not continuously nonzero; zero rows=%s" %
                        (zero_rows[:20]))
    wire_invalid = sum(float(r.get("wire_invalid") or 0) for r in rows)
    if wire_invalid != 0:
        failures.append("wire-invalid frames observed: %.0f" % wire_invalid)
    pool_counts = [float(r.get("wire_pool_empty") or 0) for r in rows]
    persistent_pool = any(a > 0 and b > 0 for a, b in zip(pool_counts, pool_counts[1:]))
    if persistent_pool:
        failures.append("persistent pool exhaustion observed in consecutive rows")
    resources = resource_analysis(rows)
    for key, entry in resources.items():
        if not entry["gate"]["passed"]:
            failures.append("continuing post-warmup growth in " + key)
    return {
        "passed": not failures,
        "failures": failures,
        "timing": {"active_duration_s": duration_s, "row_count": len(rows), "max_row_gap_s": max_gap,
                   "leading_endpoint_gap_s": leading, "trailing_endpoint_gap_s": trailing,
                   "streamed_rows_total": evidence.get("streamed_rows_total")},
        "production": {"nonheld_rows": len(production), "held_exception_rows": held_exceptions,
                       "zero_nonheld_rows": zero_rows,
                       "mean_clean_unique_fps": sum(production) / len(production) if production else None},
        "wire": {"wire_invalid_total": wire_invalid, "pool_empty_total": sum(pool_counts),
                 "persistent_pool_exhaustion": persistent_pool},
        "resources": resources,
        "gate_definitions": {
            "duration": "active_start/active_end markers must span requested duration within 0.25 s and rows cover endpoints within 1.5 s",
            "row_gap": "no adjacent telemetry row gap >1.5 s",
            "production": "every non-held row must have nonzero clean_paint_unique_fps",
            "wire": "wire_invalid total exactly zero; no consecutive nonzero pool-empty rows",
            "resources": "post-minute-2 per-minute means must not exceed both explicit positive slope and drift thresholds",
            "completion": "child must exit rc=0 and write parseable passed compact final JSON"},
    }


def main():
    parser = argparse.ArgumentParser()
    parser.add_argument("--exe", type=Path, required=True)
    parser.add_argument("--python", type=Path, required=True)
    parser.add_argument("--source", type=Path, required=True)
    parser.add_argument("--rc3", type=Path, required=True)
    parser.add_argument("--avatar", type=Path, required=True)
    parser.add_argument("--target", type=Path, required=True)
    parser.add_argument("--duration", type=int, default=1800)
    parser.add_argument("--warmup", type=int, default=20)
    parser.add_argument("--json", type=Path, default=HERE / "generated" / "b3-soak-stability.json")
    args = parser.parse_args()
    args.json.parent.mkdir(parents=True, exist_ok=True)
    config = {"name": "b3_soak_shm_balanced_full", "width": 1280, "height": 720, "fps": 60,
              "priority": "normal", "affinity": "os", "composite": "full", "unleashed": True,
              "duration": args.duration}
    child_path = args.json.parent / (args.json.stem + ".child.json")
    print("starting b3 %d-second soak at %s" % (args.duration, time.strftime("%H:%M:%S")), flush=True)
    rows, evidence = base.gui_config(config, args, child_path, allow_partial=True)
    analysis = analyze_soak(rows, evidence, args.duration)
    payload = {"portal_version": "0.3.0-b3", "config": config,
               "rows_ndjson": str(child_path) + ".rows.ndjson",
               "compact_child_json": str(child_path),
               "completion_defect": evidence.get("completion_defect"),
               "streamed_rows_total": evidence.get("streamed_rows_total"),
               "stream_markers": evidence.get("stream_markers"),
               "analysis": analysis,
               "result": "passed" if analysis["passed"] else "failed"}
    args.json.write_text(json.dumps(payload, indent=2), encoding="utf-8")
    print("b3 soak result=%s rows=%d max_gap=%s failures=%s" %
          (payload["result"], len(rows), analysis["timing"]["max_row_gap_s"], analysis["failures"]), flush=True)
    print("artifact:", args.json, flush=True)
    if not analysis["passed"]:
        raise SystemExit(2)


if __name__ == "__main__":
    main()
