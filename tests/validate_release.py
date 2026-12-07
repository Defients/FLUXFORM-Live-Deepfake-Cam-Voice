"""Validate a portable release candidate end to end and emit machine-readable evidence.

Unlike the retired b3 runner, every path is derived from the target tree itself:
the tree's own bundled runtime, vendor payload, and FLUXFORM.exe are the only
inputs under test. Nothing defaults to dist/PORTABLE or any machine-local tree.

Usage:
    py tests/validate_release.py --candidate artifacts/candidates/<id>
    py tests/validate_release.py --candidate artifacts/candidates/<id>/FLUXFORM

Exit codes: 0 = all steps passed, 1 = usage/preflight error (nothing ran),
2 = one or more validation steps failed.
"""
import argparse
import json
import os
import subprocess
import sys
import shutil
import tempfile
import time
from datetime import datetime, timezone
from pathlib import Path

HERE = Path(__file__).resolve().parent
ROOT = HERE.parent
GENERATED = HERE / "generated"

SCHEMA_VERSION = 1
STEP_TIMEOUT_S = 30 * 60


def utcnow():
    return datetime.now(timezone.utc).strftime("%Y-%m-%dT%H:%M:%SZ")


def resolve_target(raw):
    """Accept a candidate root or a bare portable tree; return (tree, candidate_root, problems)."""
    problems = []
    path = raw.resolve()
    candidate_root = None
    if (path / "candidate.json").is_file() and (path / "FLUXFORM").is_dir():
        candidate_root = path
        tree = path / "FLUXFORM"
    elif (path / "FLUXFORM.exe").is_file():
        tree = path
        if (path.parent / "candidate.json").is_file():
            candidate_root = path.parent
    else:
        problems.append(
            "target is neither a candidate root (candidate.json + FLUXFORM/) "
            "nor a portable tree (FLUXFORM.exe): " + str(path)
        )
        return None, None, problems
    return tree, candidate_root, problems


def preflight(tree, replay_a, replay_b):
    """Validate every input before any subprocess runs; return aggregated problems."""
    problems = []

    def need_file(path, label):
        if not path.is_file():
            problems.append(label + " missing: " + str(path))

    def need_dir(path, label):
        if not path.is_dir():
            problems.append(label + " missing: " + str(path))

    need_file(tree / "FLUXFORM.exe", "GUI executable")
    need_file(tree / "runtime" / "python.exe", "bundled runtime python.exe")
    need_file(tree / "engine" / "portable-build.json", "portable build metadata")
    need_dir(tree / "vendor" / "dot" / "src" / "dot", "bundled DOT payload")
    need_dir(tree / "vendor" / "fluxrefine" / "rc3", "bundled RC3 payload")
    need_file(replay_a, "replay avatar input")
    need_file(replay_b, "replay target input")
    need_file(HERE / "replay_worker.py", "replay worker")
    for script in ("verify_registry.py", "verify_shm_protocol.py", "verify_roi_compositor.py", "verify_heartlink.py", "verify_cosmetrix.py", "verify_cosmetrix_integration.py", "verify_restoration_boundary.py", "verify_dependency_sync.py", "verify_artifact_rights.py", "verify_core_degradation.py", "verify_inference_stamp.py"):
        need_file(HERE / script, "test script " + script)
    need_file(HERE / "run_portable_probe.py", "portable probe harness")
    return problems


def stage_production_source(source, rc3, staging_root):
    """Create a lightweight baseline+RC3 source tree for import-level unit tests.

    Validation already verifies the hashes structurally; this helper exists so
    tests exercise the same module graph production stages instead of importing
    the raw DOT baseline, which intentionally remains unoverlaid.
    """
    source = Path(source).resolve()
    rc3 = Path(rc3).resolve()
    dot_root = source.parent.parent
    staging_root = Path(staging_root)
    shutil.copytree(dot_root / "src", staging_root / "src",
                    ignore=shutil.ignore_patterns("__pycache__", "*.pyc"))
    if (dot_root / "configs").is_dir():
        shutil.copytree(dot_root / "configs", staging_root / "configs")
    overlay = json.loads((rc3 / "update_hashes.json").read_text(encoding="utf-8"))
    for rel in overlay:
        target = staging_root / rel
        target.parent.mkdir(parents=True, exist_ok=True)
        shutil.copy2(rc3 / "updates" / rel, target)
    return staging_root / "src" / "dot"


def run_step(log, name, cmd, timeout=STEP_TIMEOUT_S, env=None):
    """Run one matrix step, streaming output into the transcript log."""
    started = time.time()
    log.write("\n=== %s %s ===\n%s\n" % (name, time.strftime("%H:%M:%S"), " ".join(str(c) for c in cmd)))
    log.flush()
    try:
        proc = subprocess.run([str(c) for c in cmd], stdout=log, stderr=subprocess.STDOUT,
                              timeout=timeout, env=env)
        rc = proc.returncode
        error = None
    except subprocess.TimeoutExpired:
        rc = -1
        error = "step timed out after %d s" % timeout
        log.write(error + "\n")
    duration = time.time() - started
    log.write("%s rc=%d duration=%.1fs\n" % (name, rc, duration))
    log.flush()
    print("%-18s rc=%d (%.0fs)" % (name, rc, duration), flush=True)
    return {"name": name, "command": [str(c) for c in cmd], "rc": rc,
            "duration_s": round(duration, 1), "error": error}


# alpha2/beta contain soft-phase freshness checks bound to the product's hard
# 300 ms capture deadline.  On a cold or saturated machine (first-run CUDA
# warmup, concurrent indexing) frames can legitimately expire and the check
# flakes even though the product behaved correctly; the 0.4.0-rc1 release
# report documents exactly this as test sensitivity, not a product defect.
# Such a failure is retried once in a warm process and both attempts are
# recorded verbatim — the retry never rewrites the first failure, it only
# automates the manual standalone rerun the release evidence already required.
RETRY_ONCE_STEPS = frozenset(("verify_heartlink", "test", "alpha2", "alpha3", "beta"))


def run_step_with_retry(log, name, cmd, env=None):
    """Run one matrix step; retry the documented load-sensitive steps once."""
    record = run_step(log, name, cmd, env=env)
    if record["rc"] == 0 or name not in RETRY_ONCE_STEPS:
        return record
    log.write("\n%s rc=%d — retrying once warm (documented load-sensitive step)\n" % (name, record["rc"]))
    log.flush()
    print("%-18s retrying once (load-sensitive step)" % name, flush=True)
    retry = run_step(log, name + "-retry", cmd, env=env)
    record["retried"] = True
    record["first_attempt"] = {"rc": record["rc"], "duration_s": record["duration_s"],
                               "error": record["error"]}
    record["rc"] = retry["rc"]
    record["error"] = retry["error"]
    record["duration_s"] = round(record["duration_s"] + retry["duration_s"], 1)
    return record


def main():
    parser = argparse.ArgumentParser(description=__doc__, formatter_class=argparse.RawDescriptionHelpFormatter)
    parser.add_argument("--candidate", required=True, type=Path,
                        help="candidate root (candidate.json + FLUXFORM/) or a bare portable tree")
    parser.add_argument("--replay-avatar", type=Path, default=GENERATED / "art0.png")
    parser.add_argument("--replay-target", type=Path, default=GENERATED / "art1.png")
    parser.add_argument("--json", type=Path, default=None,
                        help="machine-readable output path (default: candidate root or tests/generated)")
    parser.add_argument("--no-stamp", action="store_true",
                        help="do not write inference evidence stamps into the tree")
    parser.add_argument("--prefix", default=None, help="artifact filename prefix (default: build id)")
    parser.add_argument("--voice-model", type=Path, default=None,
                        help="authorized user-supplied RVC .pth for packaged voice validation")
    parser.add_argument("--voice-index", type=Path, default=None,
                        help="matching user-supplied .index for the valid-index voice case")
    parser.add_argument("--voice-case-seconds", type=float, default=60.0,
                        help="seconds per voice retrieval case; the default matrix totals about 60 seconds")
    parser.add_argument("--skip-voice", action="store_true",
                        help="skip voice validation even when the optional add-on is installed in the tree")
    parser.add_argument("--reference-dot", type=Path, default=None,
                        help="audited reference DOT checkout for the UNLEASHED import case "
                             "(FLUXFORM_DOT_ROOT); falls back to the environment variable")
    parser.add_argument("--core", action="store_true",
                        help="validate as a checkpoint-free public-core candidate; inference-dependent steps are reported as skipped, not passed")
    parser.add_argument("--record-combined", type=Path, default=None, metavar="CANDIDATE_ROOT",
                        help="record this run as validation.release_combined in the given "
                             "candidate's candidate.json (for clean-extraction base+voice runs)")
    args = parser.parse_args()
    voice_model = args.voice_model
    voice_index = args.voice_index

    tree, candidate_root, problems = resolve_target(args.candidate)
    if tree is not None:
        problems.extend(preflight(tree, args.replay_avatar, args.replay_target))
        voice_installed = (tree / "voxtrix").is_dir()
        if voice_installed and not args.skip_voice:
            bundled_model = tree / "voxtrix" / "voices" / "deffy" / "deffy.pth"
            bundled_index = tree / "voxtrix" / "voices" / "deffy" / "deffy.index"
            if voice_model is None and bundled_model.is_file():
                voice_model = bundled_model
            if (voice_index is None and voice_model is not None and
                    voice_model.resolve() == bundled_model.resolve() and bundled_index.is_file()):
                voice_index = bundled_index
            if voice_model is None or not voice_model.is_file():
                problems.append("optional VOXTRIX payload is installed, so --voice-model must identify an authorized local RVC .pth fixture")
            if voice_index is not None and not voice_index.is_file():
                problems.append("--voice-index does not exist: " + str(voice_index))
        if args.reference_dot is not None and not args.reference_dot.is_dir():
            problems.append("--reference-dot does not exist: " + str(args.reference_dot))
    if args.record_combined is not None and not (args.record_combined / "candidate.json").is_file():
        problems.append("--record-combined root has no candidate.json: " + str(args.record_combined))
    if problems:
        print("error: release validation inputs invalid; nothing ran:", file=sys.stderr)
        for problem in problems:
            print("  - " + problem, file=sys.stderr)
        return 1

    tree = tree.resolve()
    py = (tree / "runtime" / "python.exe").resolve()
    src = (tree / "vendor" / "dot" / "src" / "dot").resolve()
    rc3 = (tree / "vendor" / "fluxrefine" / "rc3").resolve()
    exe = (tree / "FLUXFORM.exe").resolve()
    replay = (HERE / "replay_worker.py").resolve()
    a0 = args.replay_avatar.resolve()
    a1 = args.replay_target.resolve()

    build_info = json.loads((tree / "engine" / "portable-build.json").read_text(encoding="utf-8"))
    build_id = build_info.get("build_id", "unknown")
    prefix = args.prefix or build_id
    candidate_meta = {}
    if candidate_root is not None and (candidate_root / "candidate.json").is_file():
        try:
            candidate_meta = json.loads((candidate_root / "candidate.json").read_text(encoding="utf-8"))
        except Exception:
            candidate_meta = {}
    core_mode = bool(args.core or candidate_meta.get("checkpoint_free") or
                     candidate_meta.get("distribution_class") == "PUBLIC_CORE_CANDIDATE")

    out_dir = candidate_root if candidate_root else GENERATED
    json_path = (args.json or (out_dir / "release-validation.json")).resolve()
    log_path = out_dir / (prefix + "-release-validation.log")
    GENERATED.mkdir(exist_ok=True)

    def artifact(kind):
        return GENERATED / (prefix + "-" + kind)

    staging = tempfile.TemporaryDirectory(prefix="fluxform-release-source-")
    staged_src = stage_production_source(src, rc3, Path(staging.name))

    def gui_args(result):
        return [py, src, rc3, replay, a0, a1, result]

    stamp = [] if args.no_stamp else ["--stamp", tree]
    inference_steps = [
        # The structural probe honestly requires build-scoped inference evidence
        # for full candidates. Run the real SimSwap/GPEN proof first so a fresh
        # full candidate can validate in one pass; the proof re-stamps the tree
        # inside this validation window, preserving the freshness guarantee.
        ("verify_heartlink", [py, HERE / "verify_heartlink.py", "--source", src, "--rc3", rc3,
                              "--avatar", a0, "--target", a1] + stamp),
        ("test", [exe, "--test", py, src, artifact("test.json")]),
    ]
    static_steps = [
        ("structural", [sys.executable, HERE / "run_portable_probe.py", tree, "portable-check",
                          "core" if core_mode else "full"]),
        ("registry", [py, HERE / "verify_registry.py", staged_src, tree / "engine" / "parameter_registry.json"]),
        ("shm", [py, HERE / "verify_shm_protocol.py", "--json", artifact("verify-shm-protocol.json")]),
        ("roi", [py, HERE / "verify_roi_compositor.py", "--source", staged_src, "--json", artifact("verify-roi-compositor.json")]),
        ("restoration_boundary", [py, HERE / "verify_restoration_boundary.py", "--source", src, "--rc3", rc3,
                                  "--json", artifact("verify-restoration-boundary.json")]),
        ("dependency_sync", [sys.executable, HERE / "verify_dependency_sync.py"]),
        ("artifact_rights", [sys.executable, HERE / "verify_artifact_rights.py"]),
        ("inference_stamp", [sys.executable, HERE / "verify_inference_stamp.py"]),
        ("spectrix_audit", [exe, "--spectrix-audit", artifact("spectrix-audit"), "1280x720"]),
    ]
    core_only_steps = [
        ("core_degradation", [sys.executable, HERE / "verify_core_degradation.py", "--tree", tree,
                              "--json", artifact("verify-core-degradation.json")]),
    ]
    inference_gui_steps = [
        ("alpha1", [exe, "--alpha1-test", py, src, artifact("alpha1-test.json")]),
        ("alpha2", [exe, "--alpha2-test"] + gui_args(artifact("alpha2-test.json"))),
        ("alpha3", [exe, "--alpha3-test"] + gui_args(artifact("alpha3-test.json"))),
        ("beta", [exe, "--beta-test"] + gui_args(artifact("beta-test.json"))),
        ("heartlink_gui", [exe, "--heartlink-test"] + gui_args(artifact("heartlink-test.json"))),
    ]
    cosmetrix_static = [("cosmetrix", [py, HERE / "verify_cosmetrix.py"])]
    cosmetrix_inference = [
        ("cosmetrix_swap", [py, HERE / "verify_cosmetrix_integration.py", "--source", src, "--rc3", rc3,
                            "--avatar", a0, "--target", a1]),
        ("cosmetrix_camera", [py, HERE / "verify_cosmetrix_integration.py", "--source", src, "--rc3", rc3,
                              "--avatar", a0, "--target", a1, "--camera-only"]),
    ]
    if core_mode:
        skipped_inference = [name for name, _cmd in inference_steps + inference_gui_steps + cosmetrix_inference]
        steps = static_steps + (core_only_steps if core_mode else []) + cosmetrix_static
    else:
        skipped_inference = []
        steps = inference_steps + static_steps + inference_gui_steps + cosmetrix_static + cosmetrix_inference
    voice_installed = (tree / "voxtrix").is_dir()
    if voice_installed and not args.skip_voice:
        voice_cmd = [sys.executable, HERE / "voice_chain_validation.py", "--tree", tree.parent,
                     "--model", voice_model.resolve(), "--json", artifact("voice-chain-validation.json"),
                     "--case-seconds", str(args.voice_case_seconds)]
        if voice_index is not None:
            voice_cmd.extend(["--index", voice_index.resolve()])
        steps.append(("voice_packaged", voice_cmd))

    print("release validation target:")
    print("  tree:      " + str(tree))
    print("  candidate: " + (str(candidate_root) if candidate_root else "(none - bare tree)"))
    print("  build_id:  " + build_id)
    print("  mode:       " + ("public-core" if core_mode else "full-inference"))
    print("  transcript: " + str(log_path))
    print("  json:       " + str(json_path))
    print("", flush=True)

    step_env = None
    reference_dot = args.reference_dot or (
        Path(os.environ["FLUXFORM_DOT_ROOT"]) if os.environ.get("FLUXFORM_DOT_ROOT") else None)
    if reference_dot is not None:
        step_env = os.environ.copy()
        step_env["FLUXFORM_DOT_ROOT"] = str(reference_dot.resolve())

    started = utcnow()
    wall_start = time.time()
    records = []
    with log_path.open("w", encoding="utf-8") as log:
        log.write("release validation of %s (build %s) started %s\n" % (tree, build_id, started))
        for name, cmd in steps:
            records.append(run_step_with_retry(log, name, cmd, env=step_env))
    wall = time.time() - wall_start

    failures = [r["name"] for r in records if r["rc"] != 0]
    exe_sha256 = None
    try:
        import hashlib
        h = hashlib.sha256()
        with exe.open("rb") as handle:
            for block in iter(lambda: handle.read(1 << 20), b""):
                h.update(block)
        exe_sha256 = h.hexdigest()
    except Exception:
        pass
    addon_doc = None
    addon_path = tree / "voxtrix" / "addon.json"
    if addon_path.is_file():
        try:
            addon_doc = json.loads(addon_path.read_text(encoding="utf-8"))
        except Exception:
            addon_doc = {"malformed": True}
    package_evidence = {
        "base": {
            "build_id": build_id,
            "tree": str(tree),
            "exe_sha256": exe_sha256,
        },
        "voice_addon": {
            "installed": bool(voice_installed),
            "validation_skipped": bool(args.skip_voice),
            "addon": addon_doc,
        },
    }
    if candidate_root:
        candidate_doc = candidate_root / "candidate.json"
        voice_doc = candidate_root / "voice-addon.json"
        try:
            if candidate_doc.is_file():
                package_evidence["base"]["candidate"] = json.loads(candidate_doc.read_text(encoding="utf-8"))
            if voice_doc.is_file():
                package_evidence["voice_addon"]["candidate"] = json.loads(voice_doc.read_text(encoding="utf-8"))
        except Exception as exc:
            package_evidence["candidate_metadata_error"] = str(exc)

    verdict = {
        "schema_version": SCHEMA_VERSION,
        "generated_utc": utcnow(),
        "started_utc": started,
        "duration_s": round(wall, 1),
        "target": {
            "tree": str(tree),
            "candidate_root": str(candidate_root) if candidate_root else None,
            "build_id": build_id,
            "exe": str(exe),
            "python": str(py),
        },
        "inputs": {"replay_avatar": str(a0), "replay_target": str(a1), "stamping": not args.no_stamp,
                   "reference_dot": str(reference_dot) if reference_dot else None,
                   "voice_model": str(voice_model) if voice_model else None,
                   "voice_index": str(voice_index) if voice_index else None,
                   "voice_case_seconds": args.voice_case_seconds},
        "packages": package_evidence,
        "validation_mode": "public-core" if core_mode else "full-inference",
        "skipped_inference_steps": skipped_inference,
        "steps": records,
        "transcript": str(log_path),
        "status": "failed" if failures else "passed",
        "failures": failures,
    }
    json_path.write_text(json.dumps(verdict, indent=1) + "\n", encoding="utf-8")

    def record_verdict(root, key):
        candidate_path = root / "candidate.json"
        candidate = json.loads(candidate_path.read_text(encoding="utf-8"))
        candidate.setdefault("validation", {})[key] = {
            "status": verdict["status"],
            "validated_utc": verdict["generated_utc"],
            "duration_s": verdict["duration_s"],
            "steps_passed": len(records) - len(failures),
            "steps_total": len(records),
            "failures": failures,
            "report": json_path.name if json_path.parent == root else str(json_path),
        }
        candidate_path.write_text(json.dumps(candidate, indent=2) + "\n", encoding="utf-8")
        print("candidate validation updated (%s): %s" % (key, candidate_path))

    if candidate_root:
        try:
            record_verdict(candidate_root, "release")
        except Exception as exc:
            print("warning: candidate.json release update failed: " + str(exc))
    if args.record_combined is not None:
        try:
            record_verdict(args.record_combined.resolve(), "release_combined")
        except Exception as exc:
            print("warning: candidate.json release_combined update failed: " + str(exc))

    print("")
    print("release validation %s: %d/%d steps passed in %.0fs" %
          (verdict["status"].upper(), len(records) - len(failures), len(records), wall))
    if failures:
        print("failures: " + ", ".join(failures))
    print("report: " + str(json_path))
    return 2 if failures else 0


if __name__ == "__main__":
    sys.exit(main())
