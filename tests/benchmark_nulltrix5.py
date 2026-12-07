"""NULLTRIX V Wave A baseline benchmark driver.

Runs ``./runtime/python.exe -B tests/benchmark_parity.py --worker <spec-json>``
subprocesses against named implementation variants (the same worker pattern as
``run_worker()`` in ``tests/benchmark_nulltrix.py`` and the owner culprit
``runner.log`` specs) and aggregates active-window metrics.

Variants are selected with ``--variants`` as a comma list of either built-in
names or explicit ``name=engine_dir|rc3_dir|dot_root`` triples:

- ``baseline`` -> ``artifacts/nulltrix5/variants/baseline/{engine,rc3,dot}``
- ``current``  -> live ``engine/``, ``vendor/fluxrefine/rc3``, ``vendor/dot``

The frozen variant's rc3 ``source_hashes.json`` / ``update_hashes.json`` are
hashed per variant and passed through the worker's ``source_manifest`` /
``update_manifest`` overrides (same approach as ``benchmark_nulltrix``) so a
variant whose manifests differ from the live heartlink constants still
verifies.

Raw worker output for every run is appended to a ``.ndjson`` sidecar next to
``--output``; the main JSON holds the summary rows, environment metadata,
variant hashes and harness sha256.  Worker failures are recorded as error
rows, never silently dropped.
"""
import argparse
import hashlib
import json
import os
from pathlib import Path
import random
import subprocess
import sys
import time
import zlib

HERE = Path(__file__).resolve().parent
ROOT = HERE.parent
sys.path.insert(0, str(HERE))
import benchmark_nulltrix as bn

DEFAULT_OWNER_WORKLOADS = (ROOT / "audits" / "NULLTRIX-V" / "evidence" /
                           "manifests" / "owner-workloads.json")

BUILTIN_VARIANTS = {
    "baseline": {
        "engine": ROOT / "artifacts" / "nulltrix5" / "variants" / "baseline" / "engine",
        "rc3": ROOT / "artifacts" / "nulltrix5" / "variants" / "baseline" / "rc3",
        "dot": ROOT / "artifacts" / "nulltrix5" / "variants" / "baseline" / "dot",
        "label": "frozen NULLTRIX V Wave A baseline variant",
    },
    "current": {
        "engine": ROOT / "engine",
        "rc3": ROOT / "vendor" / "fluxrefine" / "rc3",
        "dot": ROOT / "vendor" / "dot",
        "label": "live working tree",
    },
}


def sha256(path):
    return hashlib.sha256(Path(path).read_bytes()).hexdigest()


def parse_variants(text):
    """Parse --variants into {name: {engine, rc3, dot, label}}."""
    variants = {}
    for item in (text or "").split(","):
        item = item.strip()
        if not item:
            continue
        if "=" in item.split("@")[0]:
            name, _, paths = item.partition("=")
            parts = paths.split("|")
            if len(parts) != 3:
                raise SystemExit("variant %r must be name=engine_dir|rc3_dir|dot_root" % item)
            variants[name.strip()] = {
                "engine": Path(parts[0]).resolve(),
                "rc3": Path(parts[1]).resolve(),
                "dot": Path(parts[2]).resolve(),
                "label": "explicit variant " + name.strip(),
            }
        elif item.split("@")[0].split(":")[-1] in BUILTIN_VARIANTS:
            # alias:builtin@spec_key=value@... e.g. cur_roi:current@composite=roi_bucket
            head, *options = item.split("@")
            alias, _, base = head.rpartition(":")
            entry = dict(BUILTIN_VARIANTS[base])
            entry["spec"] = dict(option.split("=", 1) for option in options)
            variants[alias or base] = entry
        else:
            raise SystemExit("unknown variant %r (built-ins: %s)" %
                             (item, ", ".join(sorted(BUILTIN_VARIANTS))))
    return variants


def load_workloads(owner_path):
    """name -> (settings, meta).  clean0/clean70 mirror the owner culprit log."""
    base = {name: (settings, meta) for name, settings, meta in bn.workloads()}
    table = {
        "clean0": ({"gpen_strength": 0.0}, {}),
        "clean70": ({"gpen_strength": 70.0}, {}),
        "refinement_active": base["refinement_active"],
        "makeup_active": base["makeup_active"],
        "combined_active": base["combined_active"],
    }
    owner = {}
    path = Path(owner_path)
    if path.is_file():
        data = json.loads(path.read_text(encoding="utf-8"))
        owner = data.get("workloads") or {}
    for name in ("ether_exact", "mesofar_exact"):
        if name in owner:
            table[name] = (dict(owner[name]), {"owner_workload": True})
    return table


def run_worker(spec, args):
    cmd = [str(args.python), str(HERE / "benchmark_parity.py"), "--worker",
           json.dumps(spec)]
    env = dict(os.environ)
    env["DOT_FLUXCORE_COMPOSITE"] = spec.get("composite", "full")
    completed = subprocess.run(cmd, capture_output=True, text=True,
                               timeout=args.warmup + args.duration + 300, env=env)
    data = bn.parse_marker(completed.stdout, "BENCH_RESULT ")
    if data is None:
        tail = (completed.stderr or completed.stdout)[-3000:]
        raise RuntimeError("%s produced no result (rc=%s): %s" %
                           (spec["name"], completed.returncode, tail))
    return data


def variant_evidence(name, spec):
    files = {}
    files.update(bn.tree_file_hashes(spec["engine"], "engine"))
    files.update(bn.tree_file_hashes(spec["rc3"], "rc3"))
    source = Path(spec["dot"]) / "src" / "dot"
    dot = bn.dot_baseline_evidence(source) if source.is_dir() else {"missing": True}
    return {"name": name, "label": spec["label"],
            "engine": str(spec["engine"]), "rc3": str(spec["rc3"]),
            "dot": str(spec["dot"]),
            "sha256": files, "file_count": len(files),
            "snapshot_digest": bn.digest_manifest_entries(files),
            "dot_mutable_digest": dot.get("mutable_digest"),
            "dot_model_digest": dot.get("model_digest"),
            "dot_warnings": dot.get("warnings") or []}


def main():
    parser = argparse.ArgumentParser()
    parser.add_argument("--python", type=Path, default=ROOT / "runtime" / "python.exe")
    parser.add_argument("--avatar", type=Path, default=HERE / "generated" / "art0.png")
    parser.add_argument("--target", type=Path, default=HERE / "generated" / "art1.png")
    parser.add_argument("--variants", default="baseline")
    parser.add_argument("--workloads", default="clean70")
    parser.add_argument("--resolutions", default="1280x720",
                        help="comma list like 1280x720,1600x896,1600x900,1920x1080")
    parser.add_argument("--trials", type=int, default=2)
    parser.add_argument("--warmup", type=int, default=4)
    parser.add_argument("--duration", type=int, default=10)
    parser.add_argument("--fluxscope", choices=("sampled", "detailed"), default="sampled")
    parser.add_argument("--layer", choices=("transform", "render", "transport"),
                        default="render")
    parser.add_argument("--owner-workloads", type=Path, default=DEFAULT_OWNER_WORKLOADS)
    parser.add_argument("--output", type=Path, required=True)
    parser.add_argument("--seed", type=int, default=1337)
    args = parser.parse_args()

    resolutions = []
    for item in args.resolutions.split(","):
        item = item.strip()
        if not item:
            continue
        w, _, h = item.lower().partition("x")
        resolutions.append((int(w), int(h)))

    variants = parse_variants(args.variants)
    for name, spec in variants.items():
        missing = [key for key in ("engine", "rc3", "dot")
                   if not Path(spec[key]).is_dir()]
        if missing:
            raise SystemExit("variant %s missing dirs: %s" % (name, missing))

    workload_table = load_workloads(args.owner_workloads)
    wanted = [x.strip() for x in args.workloads.split(",") if x.strip()]
    unknown = [w for w in wanted if w not in workload_table]
    if unknown:
        raise SystemExit("unknown workloads: %s (known: %s)" %
                         (",".join(unknown), ",".join(sorted(workload_table))))

    sidecar = args.output.with_suffix(".ndjson")
    args.output.parent.mkdir(parents=True, exist_ok=True)

    payload = {
        "schema": "nulltrix5-benchmark-v1",
        "started_utc": time.strftime("%Y-%m-%dT%H:%M:%SZ", time.gmtime()),
        "hardware": bn.hardware_metadata(),
        "methodology": {
            "layer": args.layer,
            "fluxscope": args.fluxscope,
            "duration_s": args.duration, "warmup_s": args.warmup,
            "trials": args.trials, "seed": args.seed,
            "ordering": "seeded variant-order randomization within each "
                        "workload/resolution/trial",
            "scheduler": {"priority": "high", "affinity": "unleashed"},
            "owner_workloads": str(args.owner_workloads),
            "raw_sidecar": str(sidecar),
        },
        "harness": {"benchmark_nulltrix5": sha256(Path(__file__)),
                    "benchmark_nulltrix": sha256(HERE / "benchmark_nulltrix.py"),
                    "benchmark_parity": sha256(HERE / "benchmark_parity.py")},
        "variants": {name: variant_evidence(name, spec)
                     for name, spec in variants.items()},
        "runs": [], "errors": [],
    }

    with sidecar.open("a", encoding="utf-8") as raw:
        for width, height in resolutions:
            for workload_name in wanted:
                settings, workload_meta = workload_table[workload_name]
                for trial in range(args.trials):
                    order = list(variants)
                    random.Random(args.seed + zlib.crc32(
                        ("%s|%d|%d|%d" % (workload_name, width, height, trial))
                        .encode("ascii"))).shuffle(order)
                    for variant in order:
                        spec = variants[variant]
                        run_name = "%s_%s_%s_%dx%d_t%d" % (
                            variant, workload_name, args.layer, width, height, trial + 1)
                        rc3 = Path(spec["rc3"])
                        worker_spec = {
                            "name": run_name, "label": run_name,
                            "engine_dir": str(Path(spec["engine"]).resolve()),
                            "source": str((Path(spec["dot"]) / "src" / "dot").resolve()),
                            "rc3": str(rc3.resolve()),
                            "avatar": str(args.avatar.resolve()),
                            "target": str(args.target.resolve()),
                            "width": width, "height": height, "fps": 60,
                            "gpen": 70, "priority": "high", "affinity": "unleashed",
                            "composite": "full", "fluxscope": args.fluxscope,
                            "benchmark_raw_stages": True,
                            "benchmark_layer": args.layer,
                            "validation": "off",
                            "warmup": args.warmup, "duration": args.duration,
                            "settings": settings,
                            "source_manifest": sha256(rc3 / "source_hashes.json"),
                            "update_manifest": sha256(rc3 / "update_hashes.json"),
                        }
                        worker_spec.update(spec.get("spec") or {})
                        print("RUN", run_name, flush=True)
                        started = time.perf_counter()
                        try:
                            data = run_worker(worker_spec, args)
                            rows, window = bn.active_rows(data, args.warmup,
                                                        args.duration)
                            metrics = bn.collect_metrics(rows, data, window)
                            output = metrics.get("validated_output") or {}
                            validation = data.get("validation") or {}
                            result = {
                                "name": run_name, "variant": variant,
                                "workload": workload_name, "layer": args.layer,
                                "resolution": [width, height], "trial": trial + 1,
                                "settings": settings,
                                "workload_meta": workload_meta,
                                "metrics": metrics, "window": window,
                                "frames": data.get("frames"),
                                "render_sink_frames": data.get("render_sink_frames"),
                                "unique_validated_output_fps":
                                    output.get("validated_transformed_fps"),
                                "paired_critical_path":
                                    metrics.get("render_critical_path"),
                                "validation_error": validation.get("error"),
                                "elapsed_s": round(time.perf_counter() - started, 2),
                            }
                            payload["runs"].append(result)
                            raw.write(json.dumps({
                                "run": run_name, "variant": variant,
                                "workload": workload_name,
                                "resolution": [width, height], "trial": trial + 1,
                                "worker_spec": worker_spec, "data": data,
                            }) + "\n")
                            raw.flush()
                            proc = ((metrics.get("stage") or {}).get("processing") or {}).get("mean")
                            fps = output.get("validated_transformed_fps")
                            print("OK", run_name, "fps", fps, "proc", proc,
                                  "validation_error", validation.get("error"),
                                  flush=True)
                        except Exception as exc:
                            entry = {"run": run_name, "variant": variant,
                                     "workload": workload_name,
                                     "resolution": [width, height],
                                     "trial": trial + 1, "error": str(exc)}
                            payload["errors"].append(entry)
                            raw.write(json.dumps({"run": run_name, "error": str(exc),
                                                  "worker_spec": worker_spec}) + "\n")
                            raw.flush()
                            print("FAIL", run_name, str(exc), flush=True)
                        args.output.write_text(json.dumps(payload, indent=2),
                                               encoding="utf-8")
    payload["finished_utc"] = time.strftime("%Y-%m-%dT%H:%M:%SZ", time.gmtime())
    args.output.write_text(json.dumps(payload, indent=2), encoding="utf-8")
    print("wrote", args.output)
    return 2 if payload["errors"] else 0


if __name__ == "__main__":
    sys.exit(main())
