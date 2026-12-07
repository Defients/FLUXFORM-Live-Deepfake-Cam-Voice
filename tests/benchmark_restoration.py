"""Isolated crop-native restoration benchmark harness.

This benchmark measures provider backends against fixtures captured at the exact
FLUXFORM crop-native restoration boundary. It is evidence infrastructure only:
prototype adapters are not production providers and a passing microbenchmark is
not sufficient for adoption.
"""
import argparse
import hashlib
import json
from pathlib import Path
import sys
import time

import cv2
import numpy as np

HERE = Path(__file__).resolve().parent
ROOT = HERE.parent


def sha256_bytes(data):
    return hashlib.sha256(data).hexdigest()


def sha256_file(path):
    return hashlib.sha256(Path(path).read_bytes()).hexdigest()


def percentile(values, p):
    values = sorted(float(v) for v in values)
    if not values:
        return None
    pos = (len(values) - 1) * p / 100.0
    lo = int(pos)
    hi = min(len(values) - 1, lo + 1)
    frac = pos - lo
    return values[lo] * (1 - frac) + values[hi] * frac


def summarize(values):
    values = [float(v) for v in values]
    return {"samples": len(values), "mean": sum(values) / len(values),
            "p50": percentile(values, 50), "p95": percentile(values, 95),
            "p99": percentile(values, 99), "min": min(values), "max": max(values)}


def load_fixtures(root):
    root = Path(root).resolve()
    manifest = root / "manifest.jsonl"
    if not manifest.is_file():
        raise SystemExit("fixture manifest missing: " + str(manifest))
    rows = []
    for line in manifest.read_text(encoding="utf-8").splitlines():
        if line.strip():
            rows.append(json.loads(line))
    if not rows:
        raise SystemExit("fixture manifest is empty")
    invocations = [int(row["invocation"]) for row in rows]
    if invocations != list(range(1, len(rows) + 1)):
        raise SystemExit("fixture invocation sequence is not monotonic/contiguous: " + repr(invocations))
    fixtures = []
    for row in rows:
        path = root / row["fixture"]
        if not path.is_file():
            raise SystemExit("fixture payload missing: " + str(path))
        data = np.load(path)
        inp = np.array(data["input_bgr"], copy=True)
        ref = np.array(data["reference_bgr"], copy=True)
        if sha256_bytes(np.ascontiguousarray(inp).tobytes()) != row["input"]["sha256"]:
            raise SystemExit("fixture input hash mismatch: " + row["fixture"])
        if sha256_bytes(np.ascontiguousarray(ref).tobytes()) != row["reference"]["sha256"]:
            raise SystemExit("fixture reference hash mismatch: " + row["fixture"])
        fixtures.append({"row": row, "input": inp, "reference": ref,
                         "payload_sha256": sha256_file(path)})
    return root, rows, fixtures, sha256_file(manifest)


def output_metrics(output, reference):
    if output.shape != reference.shape:
        return {"shape_match": False}
    diff = np.abs(output.astype(np.int16) - reference.astype(np.int16))
    return {"shape_match": True, "mean_abs": float(diff.mean()),
            "p95_abs": float(np.percentile(diff, 95)), "max_abs": int(diff.max()),
            "exact": bool(np.array_equal(output, reference))}


class NoRestoration:
    provider_id = "no-restoration-control"

    def __init__(self, fixtures):
        self.shape = fixtures[0]["input"].shape

    def process(self, img):
        return np.array(img, copy=True)

    def close(self):
        pass


class GpenLegacy:
    provider_id = "gpen-legacy"

    def __init__(self, args):
        source = Path(args.source).resolve()
        sys.path.insert(0, str(source.parent))
        from dot.gpen.face_model.face_gan import FaceGAN
        weights = Path(args.weights).resolve() if args.weights else source.parent.parent / "saved_models" / "gpen"
        self.facegan = FaceGAN(str(weights), size=256, model="GPEN-BFR-256",
                               channel_multiplier=1, narrow=.5, use_gpu=not args.cpu)
        if args.graph == "resident" and not args.cpu:
            self.facegan.prepare_graph()

    def process(self, img):
        return self.facegan.process(img)

    def close(self):
        pass


def make_provider(name, args, fixtures):
    if name == "none":
        return NoRestoration(fixtures)
    if name == "gpen-legacy":
        return GpenLegacy(args)
    raise SystemExit("unknown provider adapter: " + name)


def temporal_delta(frames):
    if len(frames) < 2:
        return None
    values = []
    for before, after in zip(frames, frames[1:]):
        values.append(float(np.abs(after.astype(np.int16) - before.astype(np.int16)).mean()))
    return summarize(values)


def main():
    parser = argparse.ArgumentParser()
    parser.add_argument("--fixtures", type=Path, required=True)
    parser.add_argument("--provider", choices=("gpen-legacy", "none"), required=True)
    parser.add_argument("--source", type=Path, default=ROOT / "vendor" / "dot" / "src" / "dot")
    parser.add_argument("--weights", type=Path, default=None)
    parser.add_argument("--trials", type=int, default=3)
    parser.add_argument("--warmup", type=int, default=1)
    parser.add_argument("--graph", choices=("resident", "native"), default="resident")
    parser.add_argument("--cpu", action="store_true")
    parser.add_argument("--json", type=Path, default=None)
    args = parser.parse_args()
    if args.trials < 1 or args.warmup < 0:
        raise SystemExit("trials must be >=1 and warmup >=0")

    fixture_root, rows, fixtures, manifest_hash = load_fixtures(args.fixtures)
    provider = make_provider(args.provider, args, fixtures)
    torch = None
    try:
        import torch as torch_module
        torch = torch_module
    except Exception:
        pass
    latencies = []
    outputs = []
    comparisons = []
    invocation = 0
    memory = {}
    try:
        if torch is not None and torch.cuda.is_available() and not args.cpu:
            torch.cuda.empty_cache()
            torch.cuda.reset_peak_memory_stats()
            memory["allocated_before_mib"] = torch.cuda.memory_allocated() / 2**20
            memory["reserved_before_mib"] = torch.cuda.memory_reserved() / 2**20
        # Warm-up is deliberately separated and never included in latency stats.
        for _ in range(args.warmup):
            for fixture in fixtures:
                provider.process(fixture["input"])
                if torch is not None and torch.cuda.is_available() and not args.cpu:
                    torch.cuda.synchronize()
        for trial in range(args.trials):
            trial_outputs = []
            for fixture in fixtures:
                if torch is not None and torch.cuda.is_available() and not args.cpu:
                    torch.cuda.synchronize()
                start = time.perf_counter()
                out = provider.process(fixture["input"])
                if torch is not None and torch.cuda.is_available() and not args.cpu:
                    torch.cuda.synchronize()
                elapsed = (time.perf_counter() - start) * 1000.0
                invocation += 1
                latencies.append(elapsed)
                metric = output_metrics(out, fixture["reference"])
                metric.update({"trial": trial + 1, "fixture_invocation": fixture["row"]["invocation"],
                               "benchmark_invocation": invocation, "latency_ms": elapsed})
                comparisons.append(metric)
                trial_outputs.append(np.array(out, copy=True))
            if trial == args.trials - 1:
                outputs = trial_outputs
        if torch is not None and torch.cuda.is_available() and not args.cpu:
            memory.update({
                "allocated_after_mib": torch.cuda.memory_allocated() / 2**20,
                "reserved_after_mib": torch.cuda.memory_reserved() / 2**20,
                "peak_allocated_mib": torch.cuda.max_memory_allocated() / 2**20,
                "peak_reserved_mib": torch.cuda.max_memory_reserved() / 2**20,
                "device": torch.cuda.get_device_name(0),
            })
    finally:
        provider.close()

    exact = [row for row in comparisons if row.get("exact")]
    shape_failures = [row for row in comparisons if not row.get("shape_match")]
    reference_outputs = [item["reference"] for item in fixtures]
    report = {
        "schema_version": 1,
        "status": "passed" if not shape_failures else "failed",
        "measurement_layer": "isolated crop-native restoration backend; excludes detection, swap, blending, crease suffix, compositing, encoding, transport and presentation",
        "provider": getattr(provider, "provider_id", args.provider),
        "graph_mode": args.graph,
        "device_mode": "cpu" if args.cpu else "cuda-if-available",
        "fixture_root": str(fixture_root),
        "integrity": {
            "harness": {"path": str(Path(__file__).resolve()), "sha256": sha256_file(Path(__file__).resolve())},
            "manifest_sha256": manifest_hash,
            "fixture_count": len(fixtures),
            "fixture_payload_sha256": [item["payload_sha256"] for item in fixtures],
            "fixture_invocations": [int(item["row"]["invocation"]) for item in fixtures],
            "benchmark_invocations": invocation,
        },
        "trials": args.trials,
        "warmup_passes": args.warmup,
        "latency_ms": summarize(latencies),
        "comparison_to_gpen_reference": {
            "mean_abs_mean": float(np.mean([row.get("mean_abs", np.nan) for row in comparisons])),
            "max_abs_max": int(max(row.get("max_abs", 0) for row in comparisons)),
            "exact_fraction": len(exact) / len(comparisons),
            "shape_failures": len(shape_failures),
        },
        "temporal_mean_abs_delta": temporal_delta(outputs),
        "reference_temporal_mean_abs_delta": temporal_delta(reference_outputs),
        "memory": memory,
        "limitations": [
            "Fixture corpus is captured from the current synthetic replay path unless broader lawful fixtures are added.",
            "Backend-only latency excludes production blending/crease suffix and pipeline integration effects.",
            "Identity preservation, perceptual quality, temporal flicker and owner visual review are not inferred from numeric proximity alone.",
        ],
    }
    if args.json:
        args.json.parent.mkdir(parents=True, exist_ok=True)
        args.json.write_text(json.dumps(report, indent=1) + "\n", encoding="utf-8")
    print(json.dumps({"status": report["status"], "provider": report["provider"],
                      "latency_ms": report["latency_ms"],
                      "reference_comparison": report["comparison_to_gpen_reference"]}, indent=1))
    return 0 if report["status"] == "passed" else 1


if __name__ == "__main__":
    sys.exit(main())
