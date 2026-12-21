"""Generate final-archive checksum, privacy, and licensing-disposition evidence.

This does not clear redistribution.  It binds the existing license matrices to
the actual candidate archives and records unresolved owner decisions explicitly.
"""
import argparse
import hashlib
import json
import zipfile
from datetime import datetime, timezone
from pathlib import Path

import sys
sys.path.insert(0, str(Path(__file__).resolve().parent))
from privacy_markers import GENERIC_MARKERS, private_markers  # noqa: E402

# Generic markers are recorded verbatim; account-derived private markers are
# scanned but only ever reported as a redacted placeholder.
_PRIVATE = private_markers(Path(__file__).resolve().parent.parent)
SENSITIVE_MARKERS = [m.encode("utf-8") for m in GENERIC_MARKERS + tuple(_PRIVATE)]


def marker_label(marker):
    text = marker.decode("utf-8")
    return "<private-account-marker>" if text in _PRIVATE else text
USER_STATE_PREFIXES = ("FLUXFORM/identities/", "FLUXFORM/faces/", "FLUXFORM/profiles/", "FLUXFORM/settings/", "FLUXFORM/recordings/")


def utcnow():
    return datetime.now(timezone.utc).strftime("%Y-%m-%dT%H:%M:%SZ")


def sha256(path):
    h = hashlib.sha256()
    with open(str(path), "rb") as handle:
        for block in iter(lambda: handle.read(1 << 20), b""):
            h.update(block)
    return h.hexdigest()


def scan_zip(path):
    result = {"path": str(path), "name": path.name, "sha256": sha256(path), "bytes": path.stat().st_size,
              "file_count": 0, "uncompressed_bytes": 0, "user_state_entries": [], "machine_path_markers": [],
              "root_executable_entries": [], "voice_payload_entries": 0,
              "visual_checkpoint_entries": 0, "restricted_gpen_entries": 0, "chronotrix_entries": 0}
    text_ext = (".py", ".json", ".txt", ".xml", ".cfg", ".pth", ".md", ".toml", ".ini", ".yaml", ".yml")
    with zipfile.ZipFile(str(path)) as archive:
        infos = archive.infolist()
        result["file_count"] = sum(1 for info in infos if not info.is_dir())
        result["uncompressed_bytes"] = sum(info.file_size for info in infos if not info.is_dir())
        for info in infos:
            name = info.filename.replace("\\", "/")
            if name.startswith(USER_STATE_PREFIXES) and not name.endswith("README.txt") and \
                    name != "FLUXFORM/profiles/Neutral.json" and info.file_size:
                result["user_state_entries"].append({"path": name, "bytes": info.file_size})
            if name.startswith("FLUXFORM/") and name.count("/") == 1 and name.lower().endswith(".exe"):
                result["root_executable_entries"].append(name)
            if name.startswith("FLUXFORM/voxtrix/") and not name.endswith("/"):
                result["voice_payload_entries"] += 1
            if name.startswith("FLUXFORM/chronotrix/") and not name.endswith("/"):
                result["chronotrix_entries"] += 1
            if name.startswith("FLUXFORM/vendor/dot/saved_models/") and not name.endswith(("README.txt", "/")):
                result["visual_checkpoint_entries"] += 1
            if name.startswith("FLUXFORM/vendor/dot/src/dot/gpen/") and \
                    not name.startswith("FLUXFORM/vendor/dot/src/dot/gpen/retinaface/") and not name.endswith("/"):
                result["restricted_gpen_entries"] += 1
            if info.file_size and info.file_size < 32 * 1024 * 1024 and (name.lower().endswith(text_ext) or not name.lower().endswith((".dll", ".pyd", ".so", ".bin", ".pt", ".onnx", ".tflite"))):
                try:
                    data = archive.read(info)
                except Exception:
                    continue
                markers = sorted({marker_label(m) for m in SENSITIVE_MARKERS if m.lower() in data.lower()})
                if markers:
                    lower=name.lower()
                    if lower.endswith(".pth") or "easy-install" in lower or "__editable__" in lower:
                        classification="runtime_dependency"
                    elif lower.endswith((".pc",".cmake",".pyc")):
                        classification="inert_build_metadata"
                    elif "/dist-info/" in lower or lower.endswith((".dist-info/record",".dist-info/metadata","direct_url.json")):
                        classification="inert_install_metadata"
                    elif lower.endswith((".dll",".pyd",".exe",".bin",".pt",".onnx",".tflite")):
                        classification="inert_compiler_metadata"
                    else:
                        classification="personal_reference"
                    result["machine_path_markers"].append({"path": name, "markers": markers, "classification": classification})
    return result


def component_inventory():
    return [
        {"component": "Creature Display interface font", "source": "src/Resources/creature.ttf embedded in FLUXFORM.exe and copied to assets/fonts", "license_or_grant": "maintainer-attested secured rights; embedded metadata requires Prototype.txt with redistribution", "disposition": "eligible with notice obligations", "notice": "Prototype.txt must remain beside the packaged font"},
        {"component": "SimSwap 224 generator checkpoint", "source": "pinned build input", "license_or_grant": "CC-BY-NC 4.0 / non-commercial notice", "disposition": "owner decision required; public redistribution blocked", "notice": "preserve attribution; replacement or separate license required"},
        {"component": "SimSwap ArcFace identity checkpoint", "source": "pinned build input", "license_or_grant": "research/non-commercial model terms; exact artifact provenance unresolved", "disposition": "owner decision required; public redistribution blocked", "notice": "replacement or separate license required"},
        {"component": "BiSeNet face parsing checkpoint", "source": "pinned build input", "license_or_grant": "implementation MIT claims; training-data/downstream terms uncertain", "disposition": "unresolved", "notice": "do not treat as cleared"},
        {"component": "GPEN-BFR-256 restoration checkpoint", "source": "pinned build input", "license_or_grant": "academic/non-commercial notices; redistribution grant unresolved", "disposition": "owner decision required; public redistribution blocked", "notice": "replacement or separate license required"},
        {"component": "RetinaFace-R50 detector checkpoint", "source": "pinned build input", "license_or_grant": "research/non-commercial model terms", "disposition": "owner decision required; public redistribution blocked", "notice": "replacement or separate license required"},
        {"component": "RVC upstream inference tree", "source": "vendored rvc_core", "license_or_grant": "MIT", "disposition": "eligible with attribution", "notice": "RVC_UPSTREAM_LICENSE must ship"},
        {"component": "RVCRealtimeVST worker reference", "source": "adapted rvc_worker.py", "license_or_grant": "MIT", "disposition": "eligible with attribution", "notice": "RVC_REALTIME_VST_LICENSE.txt must ship; VST wrapper not extracted"},
        {"component": "RMVPE implementation", "source": "vendored infer/rmvpe.py", "license_or_grant": "Apache-2.0 (Dream-High/RMVPE)", "disposition": "eligible with attribution", "notice": "RMVPE_APACHE_LICENSE must ship and modification marker retained"},
        {"component": "ContentVec-500 speech encoder weights", "source": "worker/rvc_core/assets/hubert_base/pytorch_model.bin", "license_or_grant": "MIT (upstream ContentVec); vendored file is tensor-identical to checkpoint_best_legacy_500.pt", "disposition": "eligible with attribution after owner release-license sign-off", "notice": "preserve ContentVec MIT attribution; engineering evidence is not legal advice"},
        {"component": "RMVPE weights", "source": "user-acquired runtime cache at worker/rvc_core/assets/rmvpe/rmvpe.pt", "license_or_grant": "Apache-2.0 implementation; weight redistribution not asserted", "disposition": "not shipped; explicit user download from pinned RVC upstream mirror only", "notice": "GET-VOXTRIX-MODELS.cmd/model_assets.py verifies pinned byte count and SHA-256 before use"},
        {"component": "PyTorch / CUDA runtime", "source": "voice Python site-packages", "license_or_grant": "BSD-3-Clause plus NVIDIA CUDA library terms", "disposition": "engineering inventory only; owner license review required", "notice": "preserve licenses and NVIDIA notices"},
        {"component": "transformers", "source": "voice Python site-packages", "license_or_grant": "Apache-2.0", "disposition": "eligible with obligations", "notice": "include license and NOTICE"},
        {"component": "soundfile / bundled libsndfile", "source": "voice Python site-packages", "license_or_grant": "BSD-3-Clause / LGPL-2.1 dynamic binary", "disposition": "eligible only with LGPL obligations satisfied", "notice": "include LGPL notice and preserve relinkability"},
        {"component": "faiss-cpu, numpy, scipy, librosa, torchaudio, torchfcpe", "source": "voice Python site-packages", "license_or_grant": "permissive licenses recorded in docs/voxtrix/LICENSE-AUDIT.md", "disposition": "eligible with obligations pending final SBOM", "notice": "aggregate attribution required"},
        {"component": "deffy starter voice model and retrieval index", "source": "voxtrix/voices/deffy", "license_or_grant": "owner-created voice asset with explicit owner redistribution grant", "disposition": "bundled with the VOXTRIX add-on only; excluded from source export", "notice": "retain owner attestation and do not bundle any other voice payload"},
        {"component": "user RVC voice models and indexes", "source": "user-supplied at runtime", "license_or_grant": "rights remain with model authors/users", "disposition": "not shipped", "notice": "must remain outside both archives"},
    ]


def main():
    parser = argparse.ArgumentParser(description=__doc__)
    parser.add_argument("--candidate", required=True, type=Path)
    parser.add_argument("--json", required=True, type=Path)
    args = parser.parse_args()
    root = args.candidate.resolve()
    archives = []
    for name in ("FLUXFORM-Portable-Win64.zip", "FLUXFORM-VOXTRIX-Addon-Win64.zip", "FLUXFORM-VCam-Addon-Win64.zip"):
        path = root / name
        if path.is_file():
            archives.append(scan_zip(path))
    privacy_failures = []
    hygiene_failures = []
    candidate_doc = {}
    try:
        candidate_doc = json.loads((root / "candidate.json").read_text(encoding="utf-8"))
    except Exception:
        pass
    checkpoint_free = bool(candidate_doc.get("checkpoint_free") or
                           candidate_doc.get("distribution_class") == "PUBLIC_CORE_CANDIDATE")
    for archive in archives:
        for entry in archive["user_state_entries"]:
            privacy_failures.append(archive["name"] + ": user-state payload " + entry["path"])
        for entry in archive["machine_path_markers"]:
            if entry.get("classification") in ("personal_reference", "runtime_dependency"):
                privacy_failures.append(archive["name"] + ": actionable machine-specific marker (" +
                    entry.get("classification", "unclassified") + ") in " + entry["path"])
        if archive["name"] == "FLUXFORM-Portable-Win64.zip":
            unexpected = [name for name in archive["root_executable_entries"] if name != "FLUXFORM/FLUXFORM.exe"]
            if unexpected:
                hygiene_failures.append(archive["name"] + ": unexpected root executables " + ", ".join(unexpected))
            if archive["voice_payload_entries"]:
                hygiene_failures.append(archive["name"] + ": base archive contains inherited VOXTRIX payload (%d files)" %
                                        archive["voice_payload_entries"])
            if archive["chronotrix_entries"]:
                hygiene_failures.append(archive["name"] + ": base archive contains undecided development Render Studio payload (%d files)" %
                                        archive["chronotrix_entries"])
            if checkpoint_free and archive["visual_checkpoint_entries"]:
                hygiene_failures.append(archive["name"] + ": public-core archive contains visual checkpoints (%d files)" %
                                        archive["visual_checkpoint_entries"])
            if checkpoint_free and archive["restricted_gpen_entries"]:
                hygiene_failures.append(archive["name"] + ": public-core archive contains restricted GPEN implementation files (%d files)" %
                                        archive["restricted_gpen_entries"])
    report = {
        "schema_version": 1,
        "generated_utc": utcnow(),
        "candidate": str(root),
        "archives": archives,
        "components": component_inventory(),
        "archive_hygiene": {
            "status": "failed" if hygiene_failures else "passed",
            "failures": hygiene_failures,
        },
        "privacy_scan": {
            "status": "failed" if privacy_failures else "passed",
            "failures": privacy_failures,
            "user_state_prefixes": list(USER_STATE_PREFIXES),
            "machine_markers": list(GENERIC_MARKERS) + (["<private-account-marker>"] if _PRIVATE else []),
            "classification_note": "personal_reference and runtime_dependency are actionable failures; inert_install_metadata and inert_compiler_metadata are documented residues requiring owner disposition rather than automatic engineering failure",
        },
        "signing": {"status": "unsigned", "note": "no Authenticode or archive signing was performed in this engineering qualification"},
        "public_distribution": "blocked pending owner licensing/provenance decisions recorded in components",
    }
    args.json.parent.mkdir(parents=True, exist_ok=True)
    args.json.write_text(json.dumps(report, indent=1) + "\n", encoding="utf-8")
    sum_entries = []
    for archive in archives:
        sum_entries.append((archive["sha256"], archive["name"]))
        stem = archive["name"]
        for part in sorted(root.glob(stem + ".part[0-9][0-9][0-9]")):
            if part.is_file():
                sum_entries.append((sha256(part), part.name))
        manifest = root / (stem + ".parts.json")
        if manifest.is_file():
            sum_entries.append((sha256(manifest), manifest.name))
    sums = "".join("%s  %s\n" % (digest, name) for digest, name in sum_entries)
    (args.json.parent / "SHA256SUMS.txt").write_text(sums, encoding="utf-8")
    print(json.dumps({"archives": len(archives), "privacy": report["privacy_scan"]["status"],
                      "archive_hygiene": report["archive_hygiene"]["status"], "json": str(args.json)}, indent=1))
    return 2 if (privacy_failures or hygiene_failures) else 0


if __name__ == "__main__":
    raise SystemExit(main())
