"""Finish an interrupted portable candidate whose trees were fully staged.

build_portable.py removes partial trees on its own failures, but an external
kill (power loss, operator interrupt) can leave a candidate whose FLUXFORM/
and VOXTRIX-Addon/FLUXFORM/ trees are complete while the voice zip and the
candidate metadata were never written.  This finisher refuses to guess: it
verifies the staged payload against its own addon manifest, then completes
exactly the steps build_portable.py would have performed — voice zip, zip
audits, multipart distribution records, voice-addon.json, candidate.json —
using the same library functions so the evidence chain is identical.

Usage:
    py packaging/finish_candidate.py --candidate artifacts/candidates/<id>

Exit codes: 0 = finished (or already complete), 1 = preflight/verification
error, 2 = the candidate is not finishable (stage trees incomplete).
"""
import argparse
import json
import sys
from pathlib import Path

HERE = Path(__file__).resolve().parent
sys.path.insert(0, str(HERE))

import build_portable
import build_voxtrix_addon


def fail(problems, code):
    for problem in problems:
        print("  - " + problem, file=sys.stderr)
    return code


def load_config():
    cfg_path = HERE / "portable-build.config.json"
    if not cfg_path.is_file():
        raise SystemExit("error: packaging/portable-build.config.json missing; "
                         "voice input hashes cannot be recomputed without it")
    return json.loads(cfg_path.read_text(encoding="utf-8"))


def main():
    parser = argparse.ArgumentParser(description=__doc__,
                                     formatter_class=argparse.RawDescriptionHelpFormatter)
    parser.add_argument("--candidate", required=True, type=Path,
                        help="candidate root containing FLUXFORM/ and optionally VOXTRIX-Addon/")
    args = parser.parse_args()

    root = args.candidate.resolve()
    dest = root / "FLUXFORM"
    problems = []
    if not dest.is_dir():
        problems.append("base tree missing: " + str(dest))
    build_info_path = dest / "engine" / "portable-build.json"
    if dest.is_dir() and not build_info_path.is_file():
        problems.append("engine/portable-build.json missing — tree copy never completed")
    base_zip = root / "FLUXFORM-Portable-Win64.zip"
    if not base_zip.is_file():
        problems.append("base zip missing: " + str(base_zip))
    if problems:
        print("error: candidate is not finishable:", file=sys.stderr)
        return fail(problems, 2)

    if (root / "candidate.json").is_file():
        print("candidate.json already exists — nothing to finish")
        return 0

    build_info = json.loads(build_info_path.read_text(encoding="utf-8"))
    build_id = build_info.get("build_id")
    created_utc = build_info.get("created_utc")
    portal_version = build_info.get("portal_version")

    addon_tree = root / "VOXTRIX-Addon" / "FLUXFORM"
    voice_meta = None
    voice_zip = root / "FLUXFORM-VOXTRIX-Addon-Win64.zip"
    if addon_tree.is_dir():
        payload = addon_tree / "voxtrix"
        addon_json = payload / "addon.json"
        addon_manifest = payload / "addon-manifest.json"
        problems = []
        for path in (addon_json, addon_manifest):
            if not path.is_file():
                problems.append("staged voice payload incomplete, missing: " + str(path))
        if problems:
            print("error: voice payload staging never completed:", file=sys.stderr)
            return fail(problems, 2)

        # Verify the tree on disk matches the manifest written before the
        # interruption; a manifest is only evidence if it describes reality.
        manifest = json.loads(addon_manifest.read_text(encoding="utf-8"))
        recorded = {row["path"] for row in manifest["files"]}
        actual = set()
        for path in sorted(payload.rglob("*")):
            if path.is_file():
                rel = path.relative_to(payload).as_posix()
                # addon-manifest.json is written after the manifest rows are
                # computed, so it can never list itself.
                if rel != "addon-manifest.json":
                    actual.add(rel)
        if recorded != actual:
            missing = sorted(recorded - actual)[:5]
            extra = sorted(actual - recorded)[:5]
            print("error: staged voice payload does not match its manifest:", file=sys.stderr)
            if missing:
                print("  manifest-only: " + ", ".join(missing), file=sys.stderr)
            if extra:
                print("  tree-only: " + ", ".join(extra), file=sys.stderr)
            return 2
        print("voice payload verified against manifest: %d files" % len(actual))

        cfg = load_config()
        voice_inputs = {
            "voice_python": Path(cfg["inputs"]["voice_python"]),
            "voice_venv": Path(cfg["inputs"]["voice_venv"]),
            "voice_host": Path(cfg["inputs"]["voice_host"]),
            "voice_worker": Path(cfg["inputs"]["voice_worker"]),
        }
        for name, path in voice_inputs.items():
            if not path.exists():
                print("error: voice input missing, cannot recompute hashes: %s" % path,
                      file=sys.stderr)
                return 1

        print("verifying relocated voice runtime...")
        runtime_info = build_voxtrix_addon.verify_relocated_runtime(payload / "runtime")

        print("writing voice add-on zip...")
        sys.stdout.flush()
        build_voxtrix_addon.add_zip(addon_tree, voice_zip)
        zip_info = {
            "path": str(voice_zip),
            "name": voice_zip.name,
            "size": voice_zip.stat().st_size,
            "sha256": build_voxtrix_addon.digest(voice_zip),
        }
        print(str(voice_zip), round(voice_zip.stat().st_size / 2 ** 20, 1), "MiB")

        addon_doc = json.loads(addon_json.read_text(encoding="utf-8"))
        voice_meta = {
            "schema_version": 1,
            "kind": addon_doc["kind"],
            "layout": addon_doc["layout"],
            "build_id": build_id,
            "created_utc": addon_doc["created_utc"],
            "compatible_portal_version": portal_version,
            "protocol_version": 1,
            "tree": str(addon_tree),
            "payload": str(payload),
            "zip": zip_info,
            "manifest": "FLUXFORM/voxtrix/addon-manifest.json",
            "file_count": len(manifest["files"]),
            "total_bytes": sum(row["size"] for row in manifest["files"]),
            "input_hashes": {
                "voice_host": build_voxtrix_addon.digest(voice_inputs["voice_host"]),
                "voice_worker_rvc_worker": build_voxtrix_addon.digest(
                    voice_inputs["voice_worker"] / "rvc_worker.py"),
                "voice_worker_model_security": build_voxtrix_addon.digest(
                    voice_inputs["voice_worker"] / "model_security.py"),
                "voice_worker_rtrvc": build_voxtrix_addon.digest(
                    voice_inputs["voice_worker"] / "rvc_core" / "infer" / "rtrvc.py"),
            },
            "runtime": runtime_info,
        }
        (root / "voice-addon.json").write_text(
            json.dumps(voice_meta, indent=2) + "\n", encoding="utf-8")
    elif voice_zip.is_file() or voice_zip.with_suffix("").exists():
        print("error: voice zip exists but VOXTRIX-Addon tree missing — cannot verify payload",
              file=sys.stderr)
        return 2

    print("hashing base zip...")
    zip_info = {
        "name": base_zip.name,
        "size": base_zip.stat().st_size,
        "sha256": build_portable.digest(base_zip),
    }

    distribution = {
        "base": None,
        "voice_addon": None,
        "github_asset_limit_bytes": build_portable.split_release_asset.GITHUB_ASSET_LIMIT,
    }
    print("auditing base zip...")
    build_portable.audit_release_zip(base_zip)
    distribution["base"] = build_portable.distribution_record(base_zip)
    if voice_meta is not None:
        print("auditing voice zip...")
        build_portable.audit_release_zip(voice_zip)
        distribution["voice_addon"] = build_portable.distribution_record(voice_zip)

    # The finished metadata must carry the same distribution identity the
    # uninterrupted builder would have written; the release gate reads these
    # fields to decide whether inference evidence applies.
    checkpoint_free = bool(build_info.get("checkpoint_free"))
    candidate = {
        "schema_version": 1,
        "build_id": build_id,
        "created_utc": created_utc,
        "builder_version": build_portable.BUILDER_VERSION,
        "artifact_tree": dest.name,
        "zip": zip_info,
        "distribution_class": build_info.get("distribution_class") or
            ("PUBLIC_CORE_CANDIDATE" if checkpoint_free else "PRIVATE_REFERENCE"),
        "checkpoint_free": checkpoint_free,
        "status": "unvalidated",
        "validation": {},
        "voice_addon": voice_meta,
        "distribution": distribution,
        "manifests": {
            "build": dest.name + "/engine/portable-build.json",
            "inputs": dest.name + "/engine/build-input-manifest.json",
            "files": dest.name + "/engine/file-manifest.json",
        },
    }
    (root / "candidate.json").write_text(json.dumps(candidate, indent=2), encoding="utf-8")
    print("candidate finished:", str(root))
    print(str(dest))
    return 0


if __name__ == "__main__":
    sys.exit(main())
