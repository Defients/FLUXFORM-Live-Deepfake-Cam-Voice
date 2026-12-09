"""FLUX//NEXUS dependency state engine.

Machine-readable inventory of every external artifact the application can use,
with verification and secure user-import support. Deliberately standard-library
only so it runs even when the inference stack is unprovisioned.

States: not_installed, hash_mismatch, size_mismatch, verified, unverified_size,
optional_inactive. A hash match establishes integrity relative to a known
artifact only — never safety, ownership, or legal eligibility.
"""
import hashlib
import json
import os
from pathlib import Path
import shutil
import tempfile

SCHEMA_VERSION = 3

# Acquisition guidance intentionally names authoritative upstream locations by
# project identity, not download URLs: users must obtain artifacts through the
# upstream project's own release channels and accept whatever terms apply.
DEPENDENCIES = (
    {
        "id": "simswap-generator",
        "name": "SimSwap 224 generator checkpoint",
        "engine": "visual",
        "required": True,
        "active_in_default_config": True,
        "path": "vendor/dot/saved_models/simswap/checkpoints/people/latest_net_G.pth",
        "size": 220243703,
        "sha256": "24caf144e9aabd5acd1127b06f13ed3528240adb9e747d77a94ac3f33e672330",
        "license": "CC-BY-NC 4.0",
        "restrictions": "Non-commercial use only. Attribution required.",
        "classification": "USER_ACQUIRED",
        "acquisition": "SimSwap project (neuralchen/SimSwap) official release channels",
        "format": "pytorch-checkpoint",
    },
    {
        "id": "arcface-identity",
        "name": "ArcFace identity checkpoint",
        "engine": "visual",
        "required": True,
        "active_in_default_config": True,
        "path": "vendor/dot/saved_models/simswap/arcface_model/arcface_checkpoint.tar",
        "size": 209280521,
        "sha256": "52ea5ce4902017b77a2bb811dd9a82f57dee3883e06c18a42d288437263c7a20",
        "license": "Non-commercial research (InsightFace model policy)",
        "restrictions": "Non-commercial research only. Commercial licensing exists via InsightFace.",
        "classification": "USER_ACQUIRED",
        "acquisition": "SimSwap project release channels (insightface lineage)",
        "format": "pytorch-checkpoint",
    },
    {
        "id": "retinaface-detector",
        "name": "RetinaFace detector checkpoint",
        "engine": "visual",
        "required": True,
        "active_in_default_config": True,
        "path": "vendor/dot/saved_models/gpen/weights/RetinaFace-R50.pth",
        "size": 109497761,
        "sha256": "6d1de9c2944f2ccddca5f5e010ea5ae64a39845a86311af6fdf30841b0a5a16d",
        "license": "Implementation MIT; weights trained on WIDER FACE (non-commercial data lineage)",
        "restrictions": "Treat as non-commercial pending weight-level grant verification.",
        "classification": "USER_ACQUIRED",
        "acquisition": "GPEN/Pytorch_Retinaface project release channels",
        "format": "pytorch-checkpoint",
    },
    {
        "id": "gpen-restoration",
        "name": "GPEN-BFR-256 restoration checkpoint",
        "engine": "visual",
        "required": True,
        "active_in_default_config": True,
        "path": "vendor/dot/saved_models/gpen/weights/GPEN-BFR-256.pth",
        "size": 75573183,
        "sha256": "56ba6ed9d19e1e1c2ec36bc63e1ef9d54ed1bc544b4f8f0769222660d255ddc5",
        "license": "No license granted upstream (all rights reserved)",
        "restrictions": "No redistribution grant; commercial use explicitly constrained by the author. Acquisition for personal use only.",
        "classification": "PERMISSION_REQUIRED",
        "acquisition": "GPEN project (yangxy/GPEN) release channels",
        "format": "pytorch-checkpoint",
    },
    {
        "id": "bisenet-parsing",
        "name": "BiSeNet face parsing checkpoint (optional)",
        "engine": "visual",
        "required": False,
        "active_in_default_config": False,
        "path": "vendor/dot/saved_models/simswap/parsing_model/checkpoint/79999_iter.pth",
        "size": 53289463,
        "sha256": "468e13ca13a9b43cc0881a9f99083a430e9c0a38abd935431d1c28ee94b26567",
        "license": "Implementation MIT; CelebAMask-HQ training lineage (non-commercial)",
        "restrictions": "Non-commercial. Inactive: FLUXFORM runs use_mask=false, so this file is never loaded at runtime.",
        "classification": "USER_ACQUIRED",
        "acquisition": "face-parsing.PyTorch project release channels",
        "format": "pytorch-checkpoint",
    },
    {
        "id": "resnet18-backbone",
        "name": "torchvision ResNet18 backbone (optional)",
        "engine": "visual",
        "required": False,
        "active_in_default_config": False,
        "path": "vendor/dot/saved_models/simswap/resnet18-5c106cde.pth",
        "size": 46827520,
        "sha256": None,
        "license": "torchvision/ImageNet lineage",
        "restrictions": "Inactive: only reachable with use_mask=true, which FLUXFORM never enables.",
        "classification": "USER_ACQUIRED",
        "acquisition": "torchvision automatic download (standard PyTorch channel)",
        "format": "pytorch-checkpoint",
    },
    {
        "id": "contentvec-encoder",
        "name": "ContentVec 500-class speech encoder (VOXTRIX)",
        "engine": "audio",
        "required": True,
        "active_in_default_config": True,
        "path": "voxtrix/worker/rvc_core/assets/hubert_base/pytorch_model.bin",
        "size": 189206711,
        "sha256": "cc8c20f4b90a520757260197a3ff2505705a7adbd20ad9eeaa4e1a9b38442ef5",
        "license": "MIT (ContentVec, auspicious3000/contentvec — mislabeled hubert_base in RVC lineage)",
        "restrictions": "MIT attribution. Tensor identity with upstream checkpoint_best_legacy_500.pt verified 2026-12-06; release use still requires owner license sign-off.",
        "classification": "CLEARED_WITH_OBLIGATIONS",
        "acquisition": "auspicious3000/contentvec checkpoint_best_legacy_500.pt (or RVC hubert_base distribution)",
        "format": "pytorch-checkpoint",
    },
    {
        "id": "rmvpe-pitch",
        "name": "RMVPE pitch extraction model (VOXTRIX)",
        "engine": "audio",
        "required": True,
        "active_in_default_config": True,
        "path": "voxtrix/worker/rvc_core/assets/rmvpe/rmvpe.pt",
        "size": 181184272,
        "sha256": "6d62215f4306e3ca278246188607209f09af3dc77ed4232efdd069798c4ec193",
        "license": "Apache-2.0 implementation (Dream-High/RMVPE); weight is user-acquired from the pinned RVC upstream mirror and is not asserted as redistributable",
        "restrictions": "Do not bundle or source-export. Explicit user-initiated download must come from the pinned upstream URL and pass byte/SHA-256 verification before use.",
        "classification": "USER_ACQUIRED",
        "acquisition": "https://huggingface.co/lj1995/VoiceConversionWebUI/resolve/59fba2c8198440c5efa520db869023ca8b12a815/rmvpe.pt",
        "format": "pytorch-checkpoint",
    },
)


def dependency_role(entry):
    if entry["engine"] == "audio":
        return "voice_runtime"
    if entry["id"] in ("gpen-restoration", "retinaface-detector"):
        return "restoration"
    if not entry.get("required", False):
        return "optional_inactive"
    return "core_visual_swap"


for _entry in DEPENDENCIES:
    _entry.setdefault("dependency_role", dependency_role(_entry))
    _entry.setdefault("provider", "gpen-legacy" if _entry["dependency_role"] == "restoration" else "core")


def sha256_of(path, limit=None):
    digest = hashlib.sha256()
    read_total = 0
    with open(str(path), "rb") as stream:
        while True:
            block = stream.read(1024 * 1024)
            if not block:
                break
            digest.update(block)
            read_total += len(block)
            if limit and read_total >= limit:
                break
    return digest.hexdigest()


def dependency_state(root, entry):
    """Compute the state of one dependency relative to an install root."""
    target = Path(root) / entry["path"]
    state = {
        "id": entry["id"],
        "name": entry["name"],
        "engine": entry["engine"],
        "required": entry["required"],
        "active_in_default_config": entry["active_in_default_config"],
        "dependency_role": entry["dependency_role"],
        "provider": entry["provider"],
        "path": entry["path"],
        "license": entry["license"],
        "restrictions": entry["restrictions"],
        "classification": entry["classification"],
        "acquisition": entry["acquisition"],
        "installed": False,
        "state": "not_installed",
    }
    if not target.is_file():
        if not entry["required"] and not entry["active_in_default_config"]:
            state["state"] = "optional_inactive"
        return state
    state["installed"] = True
    size = target.stat().st_size
    state["size"] = size
    if entry.get("size") and size != entry["size"]:
        state["state"] = "size_mismatch"
        return state
    digest = sha256_of(target)
    expected = entry.get("sha256")
    if expected is None:
        state["state"] = "unverified_size" if not entry.get("size") else "unhashable_pinned"
        state["sha256"] = digest
        return state
    state["sha256"] = digest
    state["state"] = "verified" if digest == expected else "hash_mismatch"
    return state


def inventory(root):
    """Full dependency inventory for an install root."""
    rows = [dependency_state(root, entry) for entry in DEPENDENCIES]
    visual_required = [r for r in rows if r["engine"] == "visual" and r["required"]]
    core_visual_required = [r for r in visual_required if r.get("dependency_role") == "core_visual_swap"]
    restoration_required = [r for r in visual_required
                            if r.get("dependency_role") == "restoration" and r.get("active_in_default_config")]
    audio_required = [r for r in rows if r["engine"] == "audio" and r["required"]]
    restoration_implementation_present = (
        Path(root) / "vendor" / "dot" / "src" / "dot" / "gpen" / "face_enhancement.py").is_file()
    def ready(group):
        return all(r["state"] == "verified" for r in group)
    restoration_ready = restoration_implementation_present and ready(restoration_required)
    core_visual_ready = ready(core_visual_required)
    restoration_applicable = restoration_implementation_present
    return {
        "schema_version": SCHEMA_VERSION,
        "root": str(Path(root).resolve()),
        "dependencies": rows,
        "readiness": {
            # visual is the startable composite.  Public cores without the
            # restricted GPEN implementation may run an explicitly degraded
            # SimSwap-only mode; a present provider remains fail-closed until
            # its required artifacts verify.
            "visual": core_visual_ready and (not restoration_applicable or restoration_ready),
            "visual_degraded": core_visual_ready and not restoration_implementation_present,
            "visual_full": core_visual_ready and restoration_ready,
            "core_visual": core_visual_ready,
            "restoration": restoration_ready,
            "restoration_implementation_present": restoration_implementation_present,
            "audio": ready(audio_required),
            "visual_missing": [r["id"] for r in core_visual_required if r["state"] != "verified"],
            "core_visual_missing": [r["id"] for r in core_visual_required if r["state"] != "verified"],
            "restoration_missing": [r["id"] for r in restoration_required if r["state"] != "verified"],
            "audio_missing": [r["id"] for r in audio_required if r["state"] != "verified"],
        },
    }


def visual_ready(root):
    return inventory(root)["readiness"]["visual"]


def audio_ready(root):
    return inventory(root)["readiness"]["audio"]


class ImportError_(Exception):
    """Import refusal with an actionable message."""


def safe_target(root, rel):
    root = Path(root).resolve()
    target = (root / rel).resolve()
    try:
        target.relative_to(root)
    except ValueError:
        raise ImportError_("Refusing to install outside the FLUXFORM folder: " + rel)
    if any(part.startswith(".") and part not in (".",) for part in target.parts[len(root.parts):]):
        raise ImportError_("Refusing hidden-path install target: " + rel)
    return target


def import_dependency(root, dependency_id, source_file, expect_digest=None):
    """Atomically import a user-acquired artifact with integrity verification.

    Security contract:
    - the artifact identity is pinned by the manifest; arbitrary ids are refused
    - the destination is pinned by the manifest; caller-supplied paths are refused
    - hash verification runs BEFORE activation; mismatches are rejected, never installed
    - installation is atomic (same-volume temp file + os.replace)
    - no execution, no deserialization, no archive expansion — the bytes are copied verbatim
    - pytorch checkpoints remain unsafe serialized formats; the runtime loads them
      through weights_only-safe loaders where the upstream format permits it
    """
    entry = next((e for e in DEPENDENCIES if e["id"] == dependency_id), None)
    if entry is None:
        raise ImportError_("Unknown dependency id: " + str(dependency_id))
    source = Path(source_file)
    if not source.is_file():
        raise ImportError_("Import source does not exist: " + str(source))
    root = Path(root).resolve()
    target = safe_target(root, entry["path"])

    digest = sha256_of(source)
    expected = entry.get("sha256")
    if expect_digest:
        expected = expect_digest
    if expected is not None:
        if digest != expected:
            raise ImportError_(
                "Integrity verification failed for " + entry["name"] + ".\n"
                "Expected SHA-256 " + str(expected) + "\nGot      " + digest + "\n"
                "The file was NOT installed. Acquire the exact artifact from the upstream "
                "project's official release channel: " + entry["acquisition"])
    if entry.get("size") and source.stat().st_size != entry["size"]:
        raise ImportError_(
            "Size mismatch for " + entry["name"] + ": expected " + str(entry["size"]) +
            " bytes, got " + str(source.stat().st_size) + ". The file was NOT installed.")

    target.parent.mkdir(parents=True, exist_ok=True)
    free = shutil.disk_usage(str(target.parent)).free
    needed = source.stat().st_size
    if free < needed * 2:
        raise ImportError_(
            "Insufficient disk space: need ~" + str(needed // 1048576) + " MB plus staging headroom, " +
            str(free // 1048576) + " MB free.")
    fd, tempname = tempfile.mkstemp(prefix=".nexus-import-", dir=str(target.parent))
    try:
        with os.fdopen(fd, "wb") as out, open(str(source), "rb") as inp:
            shutil.copyfileobj(inp, out, 1024 * 1024)
        verify = sha256_of(tempname)
        if verify != digest:
            raise ImportError_("Staging copy corrupted during import; nothing was installed.")
        os.replace(tempname, str(target))
    except Exception:
        try:
            os.unlink(tempname)
        except OSError:
            pass
        raise
    return dependency_state(root, entry)


def main():
    import sys
    root = sys.argv[1] if len(sys.argv) > 1 else Path(__file__).resolve().parent.parent
    report = inventory(root)
    print(json.dumps(report, indent=2))
    return 0


if __name__ == "__main__":
    raise SystemExit(main())
