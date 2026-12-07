"""Decisive adjacent pairwise b3 benchmark: stock UNLEASHED vs FLUXFORM GUI.

Unlike the confounded fixed-order b2 matrix, measured pairs alternate exact
execution order and are analyzed as paired differences/ratios.  One burn-in
pair per target is executed with the same workload and explicitly excluded.
Parent-side nvidia-smi sampling accompanies every child run.
"""
import argparse
import csv
import json
import os
from pathlib import Path
import re
import subprocess
import sys
import threading
import time
import traceback
from types import SimpleNamespace

HERE = Path(__file__).resolve().parent
ROOT = HERE.parent
sys.path.insert(0, str(HERE))
import benchmark_parity as base  # noqa: E402

NVIDIA_SMI = r"C:\Windows\System32\nvidia-smi.exe"
GPU_FIELDS = ("utilization_gpu", "memory_used_mib", "clocks_sm_mhz", "clocks_mem_mhz",
              "temperature_gpu_c", "power_draw_w")


def _floats(text):
    return [float(x) for x in re.findall(r"[-+]?\d+(?:\.\d+)?", text)]


class GpuSampler:
    """Parent-side ~1 Hz system GPU sampler; independent of DOT/RC3 sources."""
    def __init__(self, label):
        self.label = label
        self.samples = []
        self.errors = []
        self.stop = threading.Event()
        self.thread = None
        self.started_perf = self.started_wall = None

    def snapshot(self):
        rec = {"perf_time": time.perf_counter(), "unix_ms": int(time.time() * 1000)}
        try:
            out = subprocess.check_output([
                NVIDIA_SMI,
                "--query-gpu=utilization.gpu,memory.used,clocks.sm,clocks.mem,temperature.gpu,power.draw",
                "--format=csv,noheader,nounits"], stderr=subprocess.STDOUT, timeout=2,
                creationflags=getattr(subprocess, "CREATE_NO_WINDOW", 0)).decode("utf-8", "replace")
            nums = _floats(out.splitlines()[0] if out.splitlines() else "")
            for key, value in zip(GPU_FIELDS, nums):
                rec[key] = value
        except Exception as exc:
            rec["gpu_query_error"] = str(exc)
        try:
            apps = subprocess.check_output([
                NVIDIA_SMI, "--query-compute-apps=pid,process_name,used_memory",
                "--format=csv,noheader"], stderr=subprocess.STDOUT, timeout=2,
                creationflags=getattr(subprocess, "CREATE_NO_WINDOW", 0)).decode("utf-8", "replace")
            rec["compute_apps_raw"] = apps.strip()
        except Exception as exc:
            rec["compute_apps_error"] = str(exc)
        return rec

    def run(self):
        while not self.stop.is_set():
            self.samples.append(self.snapshot())
            self.stop.wait(1.0)

    def start(self):
        self.started_perf = time.perf_counter()
        self.started_wall = time.time()
        self.thread = threading.Thread(target=self.run, name="b3-gpu-sampler-" + self.label)
        self.thread.daemon = True
        self.thread.start()

    def finish(self):
        self.stop.set()
        if self.thread is not None:
            self.thread.join(3)
        # Guarantee an endpoint sample close to child completion.
        self.samples.append(self.snapshot())
        return {"label": self.label, "started_unix": self.started_wall,
                "duration_s": time.perf_counter() - self.started_perf,
                "sample_count": len(self.samples), "samples": self.samples,
                "summary": summarize_gpu(self.samples), "errors": self.errors}


def summarize_gpu(samples):
    out = {}
    for key in GPU_FIELDS:
        vals = [float(s[key]) for s in samples if s.get(key) is not None]
        if vals:
            out[key] = {"mean": sum(vals) / len(vals), "min": min(vals), "max": max(vals),
                        "first": vals[0], "last": vals[-1], "n": len(vals)}
    return out


def run_with_gpu(label, fn):
    sampler = GpuSampler(label)
    sampler.start()
    error = None
    try:
        rows, evidence = fn()
    except Exception as exc:
        rows, evidence = [], {"error": str(exc), "traceback_tail": traceback.format_exc()[-2000:]}
        error = str(exc)
    gpu = sampler.finish()
    evidence["gpu_system_samples"] = gpu
    return rows, evidence, error


def metric(run, key):
    return ((run.get("summary") or {}).get(key) or {}).get("mean")


def execute_stock(args):
    config = {"name": "unleashed_live_replay_full", "layer": "stock", "width": 1280,
              "height": 720, "fps": 60, "composite": "full",
              "label": "stock UNLEASHED live replay, full output path"}
    rows, evidence, error = run_with_gpu("stock", lambda: base.stock_config(config, args))
    summary = base.summarize(rows, base.STOCK_KEYS) if rows else {}
    return {"kind": "stock", "config": "unleashed_live_replay_full", "rows": rows,
            "evidence": evidence, "summary": summary, "error": error,
            "fps": metric({"summary": summary}, "delivered_fps"),
            "age95": (metric({"summary": summary}, "clean_paint_age_p95_ms") if
                     metric({"summary": summary}, "clean_paint_age_p95_ms") is not None else
                     metric({"summary": summary}, "display_age_p95_ms"))}


def execute_gui(target, args, tag):
    config = dict(target)
    result_path = args.json.parent / ("b3-pair-%s-%s.json" % (target["name"], tag))
    rows, evidence, error = run_with_gpu(target["name"], lambda: base.gui_config(config, args, result_path))
    summary = base.summarize(rows, base.GUI_KEYS) if rows else {}
    return {"kind": "target", "config": target["name"], "rows": rows,
            "evidence": evidence, "summary": summary, "error": error,
            "fps": metric({"summary": summary}, "clean_paint_unique_fps"),
            # Stock FLUXSCOPE age_to_preview ends when cv2.imshow returns, before
            # the next waitKey desktop paint cycle.  The comparable FLUXFORM
            # boundary is therefore clean-present readiness after the back-buffer
            # copy, not completion of the asynchronous STA paint.  Paint-completion
            # age remains in the rows as supplementary user-visible evidence.
            "age95": (metric({"summary": summary}, "clean_present_age_p95_ms") if
                     metric({"summary": summary}, "clean_present_age_p95_ms") is not None else
                     metric({"summary": summary}, "display_age_p95_ms"))}


def median(values):
    vals = sorted(v for v in values if v is not None)
    if not vals:
        return None
    mid = len(vals) // 2
    return vals[mid] if len(vals) % 2 else (vals[mid - 1] + vals[mid]) / 2


def mean(values):
    vals = [v for v in values if v is not None]
    return sum(vals) / len(vals) if vals else None


def analyze_pairs(runs, targets):
    analysis = {}
    measured = [r for r in runs if not r.get("excluded")]
    for target in targets:
        name = target["name"]
        rows = []
        for pair in sorted({r["pair"] for r in measured if r.get("target") == name}):
            members = [r for r in measured if r.get("target") == name and r["pair"] == pair]
            stock = next((r for r in members if r["kind"] == "stock"), None)
            gui = next((r for r in members if r["kind"] == "target"), None)
            if not stock or not gui or stock.get("fps") is None or gui.get("fps") is None:
                rows.append({"pair": pair, "error": "missing or failed paired run",
                             "stock_error": stock and stock.get("error"), "target_error": gui and gui.get("error")})
                continue
            stock_first = bool(gui.get("stock_first"))
            rows.append({
                "pair": pair, "order": "stock_then_target" if stock_first else "target_then_stock",
                "stock_fps": stock["fps"], "target_fps": gui["fps"],
                "throughput_ratio": gui["fps"] / stock["fps"] if stock["fps"] else None,
                "stock_age_p95_ms": stock.get("age95"), "target_age_p95_ms": gui.get("age95"),
                "age_delta_ms": (gui.get("age95") - stock.get("age95")
                                  if gui.get("age95") is not None and stock.get("age95") is not None else None),
                "stock_first": stock_first,
                "stock_error": stock.get("error"), "target_error": gui.get("error")})
        valid = [r for r in rows if r.get("throughput_ratio") is not None and r.get("age_delta_ms") is not None]
        stock_first = [r["throughput_ratio"] for r in valid if r["stock_first"]]
        target_first = [r["throughput_ratio"] for r in valid if not r["stock_first"]]
        med_ratio = median([r["throughput_ratio"] for r in valid])
        med_age_delta = median([r["age_delta_ms"] for r in valid])
        analysis[name] = {
            "pairs": rows, "valid_pairs": len(valid),
            "parity_required": bool(target.get("parity_required")),
            "median_paired_throughput_ratio": med_ratio,
            "median_paired_throughput_percent": med_ratio * 100 if med_ratio is not None else None,
            "median_paired_age_delta_ms": med_age_delta,
            "order_effect": {
                "stock_first_mean_ratio": mean(stock_first), "target_first_mean_ratio": mean(target_first),
                "mean_ratio_delta_target_first_minus_stock_first":
                    (mean(target_first) - mean(stock_first) if target_first and stock_first else None)},
            "target_met": bool(med_ratio is not None and med_ratio >= .95 and
                               med_age_delta is not None and med_age_delta <= 0),
            "rule": "median paired throughput ratio >=0.95 and median paired age delta <=0 ms"}
    return analysis


def main():
    parser = argparse.ArgumentParser()
    parser.add_argument("--exe", type=Path, required=True)
    parser.add_argument("--python", type=Path, required=True)
    parser.add_argument("--source", type=Path, required=True)
    parser.add_argument("--rc3", type=Path, required=True)
    parser.add_argument("--avatar", type=Path, required=True)
    parser.add_argument("--target", type=Path, required=True)
    parser.add_argument("--pairs", type=int, default=4)
    parser.add_argument("--duration", type=int, default=12)
    parser.add_argument("--warmup", type=int, default=5)
    parser.add_argument("--json", type=Path, default=HERE / "generated" / "b3-benchmark-parity-pairwise.json")
    parser.add_argument("--include-balanced", action="store_true", default=True)
    args = parser.parse_args()
    args.json.parent.mkdir(parents=True, exist_ok=True)

    targets = [
        {"name": "b3_shm_unleashed_parity_full", "layer": "gui", "width": 1280, "height": 720,
         "fps": 60, "unleashed": True, "priority": "high", "affinity": "unleashed", "composite": "full",
         "parity_required": True},
        {"name": "b3_shm_unleashed_parity_roi", "layer": "gui", "width": 1280, "height": 720,
         "fps": 60, "unleashed": True, "priority": "high", "affinity": "unleashed", "composite": "roi_bucket",
         "parity_required": False},
    ]
    if args.include_balanced:
        targets.append({"name": "b3_shm_balanced_full", "layer": "gui", "width": 1280, "height": 720,
                        "fps": 60, "unleashed": True, "priority": "normal", "affinity": "os", "composite": "full",
                        "parity_required": False})

    runs = []
    sequence = 0
    for target in targets:
        # Same-workload burn-in pair, explicitly excluded from the decision.
        for kind in ("stock", "target"):
            sequence += 1
            print("burn-in %-34s %-6s run %02d" % (target["name"], kind, sequence), flush=True)
            run = execute_stock(args) if kind == "stock" else execute_gui(target, args, "burn%d" % sequence)
            run.update(pair=0, target=target["name"], excluded=True, sequence=sequence,
                       stock_first=True, order_position=kind)
            runs.append(run)
        for pair in range(1, args.pairs + 1):
            stock_first = pair % 2 == 1
            order = ("stock", "target") if stock_first else ("target", "stock")
            for kind in order:
                sequence += 1
                print("pair %d %-34s %-6s run %02d order=%s" %
                      (pair, target["name"], kind, sequence, ">".join(order)), flush=True)
                run = execute_stock(args) if kind == "stock" else execute_gui(target, args, "p%ds%d" % (pair, sequence))
                run.update(pair=pair, target=target["name"], excluded=False, sequence=sequence,
                           stock_first=stock_first, order_position=kind)
                runs.append(run)

    analysis = analyze_pairs(runs, targets)
    payload = {
        "portal_version": "0.3.0-b3",
        "methodology": {
            "ordering": "direct adjacent A/B pairs; order alternates by pair and every measured pair direction is exactly recorded",
            "pairs_per_target": args.pairs,
            "burn_in": "one same-workload stock+target pair per target, sequence-labeled and excluded",
            "decision_rule": "median paired throughput ratio >=95% and median paired P95 age delta <=0 ms",
            "age_boundary": "stock age_to_preview ends at cv2.imshow return; target uses clean_present_age at back-buffer-present readiness, with paint-completion age retained separately",
            "raw_rows": "all GUI rows are parsed from streamed NDJSON; stock raw FLUXSCOPE reports and parent GPU samples are retained",
            "gpu_sampling": "parent-side nvidia-smi approximately 1 Hz, independent of stock DOT FLUXSCOPE device_samples",
            "stage_timing": "heartlink/GUI stage means are per-telemetry-row windowed host timings where available; cumulative diagnostic fields remain suffixed lifetime"},
        "ordering_exact": [{"sequence": r["sequence"], "target": r["target"], "pair": r["pair"],
                            "kind": r["kind"], "excluded": r["excluded"],
                            "stock_first": r.get("stock_first")} for r in runs],
        "runs": runs,
        "analysis": analysis,
        # The milestone target is the UNLEASHED Parity full-composite clean-output
        # configuration.  ROI and Balanced rows are retained as diagnostic/profile
        # evidence even when they do not meet the primary parity gate.
        "milestone_target_met": bool((analysis.get("b3_shm_unleashed_parity_full") or {}).get("target_met")),
    }
    args.json.write_text(json.dumps(payload, indent=2), encoding="utf-8")
    print("\n=== b3 pairwise summary ===")
    for name, entry in analysis.items():
        print("%-36s ratio=%s age_delta=%s target_met=%s order_effect=%s" % (
            name,
            "%.3f" % entry["median_paired_throughput_ratio"] if entry["median_paired_throughput_ratio"] is not None else "—",
            "%.1fms" % entry["median_paired_age_delta_ms"] if entry["median_paired_age_delta_ms"] is not None else "—",
            entry["target_met"], entry["order_effect"]))
    print("results:", args.json)


if __name__ == "__main__":
    main()
