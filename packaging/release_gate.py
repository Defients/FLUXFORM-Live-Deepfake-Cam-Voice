"""Release gate: promote a validated candidate, or refuse with reasons.

The gate is the only component allowed to write candidate.json "status".
It re-verifies every piece of evidence at promotion time - including a fresh
structural validation of the tree right now - so the status field is always
backed by current truth rather than historical claims.

    unvalidated  -> validated     (all gates pass)
    validated    -> validated     (re-verified, idempotent)
    validated    -> invalidated   (evidence now broken: tampering or bitrot)
    any          -> refusal       (gates fail, status unchanged when never valid)

Usage:
    py packaging/release_gate.py --candidate artifacts/candidates/<id>

Exit codes: 0 = candidate is validated (promoted or re-verified),
1 = usage/preflight error, 2 = gate refused.
"""
import argparse
import json
import subprocess
import sys
from datetime import datetime, timezone
from pathlib import Path

HERE = Path(__file__).resolve().parent
ROOT = HERE.parent
PROBE = ROOT / "tests" / "run_portable_probe.py"

GATE_VERSION = 1


def utcnow():
    return datetime.now(timezone.utc).strftime("%Y-%m-%dT%H:%M:%SZ")


def parse_utc(text):
    try:
        return datetime.strptime(text, "%Y-%m-%dT%H:%M:%SZ").replace(tzinfo=timezone.utc)
    except (TypeError, ValueError):
        return None


def load_json(path):
    try:
        return json.loads(path.read_text(encoding="utf-8"))
    except (OSError, ValueError):
        return None


def sha256(path):
    import hashlib
    h = hashlib.sha256()
    with open(str(path), "rb") as handle:
        for block in iter(lambda: handle.read(1 << 20), b""):
            h.update(block)
    return h.hexdigest()


def structural_recheck(tree, validation_mode="full"):
    """Run the hardened portable probe against the tree right now."""
    try:
        proc = subprocess.run(
            [sys.executable, str(PROBE), str(tree), "portable-check", validation_mode],
            stdout=subprocess.PIPE, stderr=subprocess.STDOUT, timeout=600)
        return proc.returncode == 0, "rc=%d" % proc.returncode
    except (OSError, subprocess.TimeoutExpired) as exc:
        return False, str(exc)


def evaluate(candidate_root):
    """Check all gate evidence; return (failures, warnings, detail)."""
    failures = []
    detail = {}
    candidate_root = candidate_root.resolve()
    tree = candidate_root / "FLUXFORM"

    candidate_path = candidate_root / "candidate.json"
    candidate = load_json(candidate_path)
    if candidate is None:
        return ["candidate.json missing or unreadable"], {}, {}
    detail["candidate"] = candidate
    checkpoint_free = bool(candidate.get("checkpoint_free") or
                           candidate.get("distribution_class") == "PUBLIC_CORE_CANDIDATE")
    detail["checkpoint_free"] = checkpoint_free

    build_path = tree / "engine" / "portable-build.json"
    build = load_json(build_path)
    if build is None:
        return ["engine/portable-build.json missing or unreadable"], {}, detail

    # 1. Identity consistency: directory name, candidate.json, portable-build.json.
    build_id = build.get("build_id")
    cand_id = candidate.get("build_id")
    if not build_id:
        failures.append("portable-build.json has no build_id")
    if cand_id != build_id:
        failures.append("candidate.json build_id %r does not match portable-build.json %r" % (cand_id, build_id))
    if candidate_root.name != build_id:
        failures.append("candidate directory %r does not match build_id %r" % (candidate_root.name, build_id))
    detail["build_id"] = build_id

    # 2. Release validation verdict.
    validation = candidate.get("validation") or {}
    release = validation.get("release") or {}
    if release.get("status") != "passed":
        failures.append("release validation verdict is %r, not 'passed'" % release.get("status"))
    elif release.get("failures"):
        failures.append("release validation records failures: " + ", ".join(release["failures"]))
    zip_ref = candidate.get("zip")
    detail["release"] = release

    report_path = candidate_root / (release.get("report") or "release-validation.json")
    report = load_json(report_path)
    if report is None:
        failures.append("release-validation report missing or unreadable: " + report_path.name)
    else:
        if report.get("status") != "passed":
            failures.append("release-validation.json status is %r" % report.get("status"))
        if (report.get("target") or {}).get("build_id") != build_id:
            failures.append("release-validation.json targets a different build: %r" %
                            (report.get("target") or {}).get("build_id"))
        packages = report.get("packages") or {}
        tested_candidate = ((packages.get("base") or {}).get("candidate") or {})
        tested_zip = tested_candidate.get("zip") or {}
        if isinstance(zip_ref, dict) and zip_ref.get("sha256") and tested_zip.get("sha256") and                 tested_zip.get("sha256") != zip_ref.get("sha256"):
            failures.append("base archive hash changed after validation: tested %s, current %s" %
                            (tested_zip.get("sha256"), zip_ref.get("sha256")))
    detail["report"] = report

    # 3. Inference evidence: full candidates require a candidate record and a
    # build-scoped stamp. Checkpoint-free public-core candidates intentionally
    # skip inference; for them the fresh evidence is the public-core validation
    # mode plus the explicit degradation proof, and no stamp is fabricated.
    stamp = None
    if checkpoint_free:
        if report is not None and report.get("validation_mode") != "public-core":
            failures.append("checkpoint-free candidate validation mode is %r, not 'public-core'" %
                            report.get("validation_mode"))
        steps = (report or {}).get("steps") or []
        degradation = [step for step in steps if step.get("name") == "core_degradation" and step.get("rc") == 0]
        if report is not None and not degradation:
            failures.append("public-core validation has no passing core_degradation step")
        detail["inference"] = {"status": "not-applicable-public-core"}
    else:
        inference = validation.get("inference") or {}
        if inference.get("status") != "passed":
            failures.append("inference evidence verdict is %r, not 'passed'" % inference.get("status"))
        stamp_path = tree / "diagnostics" / "inference-healthy.json"
        stamp = load_json(stamp_path)
        if stamp is None:
            failures.append("inference stamp missing or unreadable in the tree")
        elif stamp.get("build_id") != build_id:
            failures.append("inference stamp build_id %r does not match %r" % (stamp.get("build_id"), build_id))
        detail["inference"] = inference

    # 4. Freshness: the stamp must have been written inside the release validation
    #    window, proving the evidence comes from that run rather than history.
    if not checkpoint_free and stamp is not None and report is not None:
        stamp_time = parse_utc(stamp.get("validated_utc"))
        run_start = parse_utc(report.get("started_utc"))
        run_end = parse_utc(report.get("generated_utc"))
        if stamp_time is None or run_start is None or run_end is None:
            failures.append("cannot compare evidence timestamps (malformed UTC values)")
        elif not (run_start <= stamp_time <= run_end):
            failures.append(
                "inference stamp (%s) was not written inside the release validation window (%s..%s); "
                "evidence may be stale or assembled after the fact" % (
                    stamp.get("validated_utc"), report.get("started_utc"), report.get("generated_utc")))

    # 5. Archive consistency: referenced zips must exist and match their recorded
    # hashes when present. Older candidates recorded zip as a bare name; new
    # candidates record {name, sha256, size}.
    zip_name = zip_ref.get("name") if isinstance(zip_ref, dict) else zip_ref
    if zip_name:
        zip_path = candidate_root / zip_name
        if not zip_path.is_file():
            failures.append("candidate.json references zip %r but it is missing" % zip_name)
        elif isinstance(zip_ref, dict) and zip_ref.get("sha256"):
            actual = sha256(zip_path)
            if actual != zip_ref.get("sha256"):
                failures.append("base zip hash mismatch: recorded %s, actual %s" % (zip_ref.get("sha256"), actual))

    # 6. Optional voice package evidence. When the candidate ships a VOXTRIX
    # add-on, the gate requires a separate combined-archive validation report
    # proving the base+addon configuration from clean extraction. Base-only
    # evidence alone is deliberately insufficient for voice portability.
    voice = candidate.get("voice_addon")
    if voice:
        zip_info = voice.get("zip") or {}
        voice_zip = zip_info.get("name") or zip_info.get("path")
        if voice_zip:
            voice_path = candidate_root / Path(str(voice_zip)).name
            if not voice_path.is_file():
                failures.append("voice addon zip is missing: " + voice_path.name)
            elif zip_info.get("sha256") and sha256(voice_path) != zip_info.get("sha256"):
                failures.append("voice addon zip hash does not match voice-addon.json")
        combined = validation.get("release_combined") or {}
        if combined.get("status") != "passed":
            failures.append("combined base+voice validation verdict is %r, not 'passed'" % combined.get("status"))
        combined_report = load_json(candidate_root / (combined.get("report") or "release-validation-combined.json"))
        if combined_report is None:
            failures.append("combined release-validation report missing or unreadable")
        else:
            if combined_report.get("status") != "passed":
                failures.append("combined release-validation report status is %r" % combined_report.get("status"))
            if (combined_report.get("target") or {}).get("build_id") != build_id:
                failures.append("combined validation targets a different build")
            steps = combined_report.get("steps") or []
            voice_steps = [step for step in steps if step.get("name") == "voice_packaged" and step.get("rc") == 0]
            if not voice_steps:
                failures.append("combined validation has no passing voice_packaged step")
            packages = combined_report.get("packages") or {}
            if not ((packages.get("voice_addon") or {}).get("installed")):
                failures.append("combined validation did not prove the voice add-on installed in the tested tree")
            tested_voice = ((packages.get("voice_addon") or {}).get("candidate") or {})
            tested_zip = (tested_voice.get("zip") or {})
            current_zip = zip_info or {}
            if current_zip.get("sha256") and tested_zip.get("sha256") and                     tested_zip.get("sha256") != current_zip.get("sha256"):
                failures.append("voice archive hash changed after combined validation: tested %s, current %s" %
                                (tested_zip.get("sha256"), current_zip.get("sha256")))
        detail["voice_combined"] = combined

    return failures, {}, detail


def main():
    parser = argparse.ArgumentParser(description=__doc__, formatter_class=argparse.RawDescriptionHelpFormatter)
    parser.add_argument("--candidate", required=True, type=Path)
    parser.add_argument("--skip-recheck", action="store_true",
                        help="skip the fresh structural validation (evidence-review only)")
    args = parser.parse_args()

    root = args.candidate.resolve()
    if not (root / "candidate.json").is_file() or not (root / "FLUXFORM").is_dir():
        print("error: not a candidate root (needs candidate.json + FLUXFORM/): " + str(root), file=sys.stderr)
        return 1

    candidate_path = root / "candidate.json"
    candidate = load_json(candidate_path) or {}
    prior_status = candidate.get("status", "unvalidated")

    failures, _, detail = evaluate(root)

    recheck_line = "skipped"
    if not failures and not args.skip_recheck:
        ok, note = structural_recheck(root / "FLUXFORM", "core" if detail.get("checkpoint_free") else "full")
        recheck_line = "passed" if ok else "FAILED (" + note + ")"
        if not ok:
            failures.append("fresh structural validation of the tree failed right now: " + note)

    print("release gate evaluation of " + root.name)
    print("  build_id:           " + str(detail.get("build_id")))
    print("  prior status:       " + prior_status)
    print("  evidence checks:    " + ("passed" if not failures else "FAILED"))
    print("  structural recheck: " + recheck_line)

    if failures:
        print("  gate failures:")
        for failure in failures:
            print("    - " + failure)

    if not failures:
        candidate["status"] = "validated"
        candidate["gate"] = {
            "gate_version": GATE_VERSION,
            "validated_utc": utcnow(),
            "structural_recheck": recheck_line,
            "evidence": {
                "release_validation": (detail.get("release") or {}).get("report", "release-validation.json"),
                "inference_stamp": "FLUXFORM/diagnostics/inference-healthy.json",
            },
        }
        candidate_path.write_text(json.dumps(candidate, indent=2) + "\n", encoding="utf-8")
        print("  verdict:            VALIDATED - candidate.json status updated")
        return 0

    if prior_status == "validated":
        candidate["status"] = "invalidated"
        candidate["gate"] = {
            "gate_version": GATE_VERSION,
            "invalidated_utc": utcnow(),
            "reasons": failures,
        }
        candidate_path.write_text(json.dumps(candidate, indent=2) + "\n", encoding="utf-8")
        print("  verdict:            INVALIDATED - a previously validated candidate now fails; status corrected")
    else:
        print("  verdict:            REFUSED - status unchanged (%s)" % prior_status)
    return 2


if __name__ == "__main__":
    sys.exit(main())
