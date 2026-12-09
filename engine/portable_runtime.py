"""Portable runtime validation and bounded self-repair for FLUXFORM.

This module is intentionally standard-library first: the GUI can invoke it even
when the inference stack is broken. Heavy imports are attempted only as part of
individual checks so one damaged dependency does not hide the remaining
 diagnostics.
"""
import datetime
import hashlib
import importlib
import json
import os
from pathlib import Path
import platform
import shutil
import struct
import subprocess
import sys
import tempfile
import zipfile

SCHEMA_VERSION = 1
GEOMETRY_HASH = "468852bb6b8b9fe6be9954f62d2097aa07d905ecee83d26988cd8a50c87c1359"
SOURCE_MANIFEST = "0006b80323fc2c4449f6f4e483e9747b52717371ca0da7adaf9421b83ae5943e"
UPDATE_MANIFEST = "7d394c5c4974d4cb4ad7c66c11cfe1adfeee985a019f2a976b8198ebc62fd77d"
GPEN_SOURCE_MANIFEST = "6fe1bee46053db6a1dbcb8ea99412366335b649e154ae8b8aca3b3e08ad1b857"

MODELS = (
    {
        "path": "saved_models/simswap/arcface_model/arcface_checkpoint.tar",
        "name": "SimSwap ArcFace identity checkpoint",
        "size": 209280521,
        "sha256": "52ea5ce4902017b77a2bb811dd9a82f57dee3883e06c18a42d288437263c7a20",
        "license": "Non-commercial research checkpoint; provenance/redistribution review required",
    },
    {
        "path": "saved_models/simswap/checkpoints/people/latest_net_G.pth",
        "name": "SimSwap 224 generator checkpoint",
        "size": 220243703,
        "sha256": "24caf144e9aabd5acd1127b06f13ed3528240adb9e747d77a94ac3f33e672330",
        "license": "CC-BY-NC 4.0 project checkpoint; non-commercial use and attribution required",
    },
    {
        "path": "saved_models/simswap/parsing_model/checkpoint/79999_iter.pth",
        "name": "BiSeNet face parsing checkpoint",
        "size": 53289463,
        "sha256": "468e13ca13a9b43cc0881a9f99083a430e9c0a38abd935431d1c28ee94b26567",
        "license": "Checkpoint provenance/redistribution review required",
    },
    {
        "path": "saved_models/gpen/weights/GPEN-BFR-256.pth",
        "name": "GPEN-BFR-256 restoration checkpoint",
        "size": 75573183,
        "sha256": "56ba6ed9d19e1e1c2ec36bc63e1ef9d54ed1bc544b4f8f0769222660d255ddc5",
        "license": "Academic/non-commercial notice; redistribution terms require owner review",
    },
    {
        "path": "saved_models/gpen/weights/RetinaFace-R50.pth",
        "name": "RetinaFace detector checkpoint",
        "size": 109497761,
        "sha256": "6d1de9c2944f2ccddca5f5e010ea5ae64a39845a86311af6fdf30841b0a5a16d",
        "license": "Detector checkpoint provenance/redistribution review required",
    },
)

REQUIRED_MODULES = (
    ("numpy", "NumPy"),
    ("cv2", "OpenCV"),
    ("yaml", "PyYAML"),
    ("PIL", "Pillow"),
    ("torch", "PyTorch CUDA"),
    ("torchvision", "Torchvision"),
    ("mediapipe", "MediaPipe"),
    ("skimage", "scikit-image"),
    ("kornia", "Kornia"),
)

MEDIAPIPE_ASSETS = (
    "modules/face_detection/face_detection_short_range.tflite",
    "modules/face_landmark/face_landmark.tflite",
    "modules/face_landmark/face_landmark_with_attention.tflite",
    "modules/iris_landmark/iris_landmark.tflite",
)

REPAIR_PREFIXES = (
    "engine/",
    "vendor/dot/src/",
    "vendor/dot/configs/",
    "vendor/dot/scripts/",
    "vendor/fluxrefine/rc3/",
    "profiles/",
    "assets/",
)
REPAIR_FILES = {
    "vendor/dot/run_omnitrix.bat",
    "vendor/dot/LICENSE",
    "README.txt",
    "THIRD-PARTY.txt",
}


def sha256(path):
    digest = hashlib.sha256()
    with open(str(path), "rb") as stream:
        for block in iter(lambda: stream.read(1024 * 1024), b""):
            digest.update(block)
    return digest.hexdigest()


def relative(root, path):
    try:
        return str(Path(path).resolve().relative_to(Path(root).resolve()))
    except (OSError, ValueError):
        return str(path)


def same_path(left, right):
    try:
        return os.path.samefile(str(left), str(right))
    except (OSError, ValueError):
        return os.path.normcase(os.path.abspath(str(left))) == os.path.normcase(os.path.abspath(str(right)))


def add(report, identifier, name, status, detail, remediation=""):
    row = {
        "id": identifier,
        "name": name,
        "status": status,
        "detail": detail,
    }
    if remediation:
        row["remediation"] = remediation
    report["checks"].append(row)
    return row


def root_from_module():
    return Path(__file__).resolve().parent.parent


def portable_paths(root):
    return {
        "python": root / "runtime" / "python.exe",
        "source": root / "vendor" / "dot" / "src" / "dot",
        "dot_root": root / "vendor" / "dot",
        "rc3": root / "vendor" / "fluxrefine" / "rc3",
        "manifest": root / "engine" / "portable-build.json",
        "repair_zip": root / "repair" / "portable-repair.zip",
        "diagnostics": root / "diagnostics",
        "settings": root / "settings",
        "profiles": root / "profiles",
    }


def build_info(root):
    path = portable_paths(root)["manifest"]
    if not path.is_file():
        return {"build_id": "development", "schema_version": SCHEMA_VERSION}
    try:
        data = json.loads(path.read_text(encoding="utf-8"))
        if isinstance(data, dict) and data.get("build_id"):
            return data
    except (OSError, ValueError):
        pass
    return {"build_id": "unreadable", "schema_version": SCHEMA_VERSION}


def check_write_access(report, root, paths):
    failures = []
    for name, folder in paths:
        try:
            folder.mkdir(parents=True, exist_ok=True)
            probe = folder / (".fluxform-write-" + os.urandom(4).hex())
            probe.write_text("ok", encoding="ascii")
            probe.unlink()
        except (OSError, UnicodeError) as exc:
            failures.append(name + ": " + str(exc))
    if failures:
        add(report, "write-access", "Portable folders writable", "fail", "; ".join(failures),
            "Extract FLUXFORM to a user-writable folder such as Desktop or Documents, not Program Files or a read-only share.")
    else:
        add(report, "write-access", "Portable folders writable", "pass",
            "settings, profiles and diagnostics accept local writes.")


def module_version(module):
    return getattr(module, "__version__", None) or getattr(module, "VERSION", None) or "present"


def check_imports(report):
    modules = {}
    failures = []
    versions = {}
    for import_name, label in REQUIRED_MODULES:
        try:
            module = importlib.import_module(import_name)
            modules[import_name] = module
            versions[import_name] = str(module_version(module))
        except Exception as exc:  # deliberately broad: a broken native DLL must not stop later checks
            failures.append(label + " (" + import_name + "): " + type(exc).__name__ + ": " + str(exc))
    report["module_versions"] = versions
    if failures:
        add(report, "python-imports", "Python inference dependencies", "fail", "\n".join(failures),
            "Use Repair portable runtime. If the same module remains broken, re-extract the complete ZIP; do not install a global Python replacement.")
    else:
        detail = ", ".join(name + "=" + versions[name] for name, _ in REQUIRED_MODULES)
        add(report, "python-imports", "Python inference dependencies", "pass", detail)
    return modules


def check_gpu(report, modules):
    torch = modules.get("torch")
    if torch is None:
        add(report, "gpu-cuda", "NVIDIA CUDA inference", "fail",
            "PyTorch could not be imported, so CUDA cannot be tested.",
            "Repair or re-extract the bundled runtime before checking the graphics driver.")
        return
    try:
        cuda_build = torch.version.cuda
        available = torch.cuda.is_available()
        if not available:
            add(report, "gpu-cuda", "NVIDIA CUDA inference", "fail",
                "PyTorch CUDA build " + str(cuda_build) + " is present, but no CUDA device is available.",
                "Install or update the NVIDIA driver, reboot, connect the GPU monitor/power correctly, then run validation again. No Conda or system CUDA installation is required.")
        device = torch.cuda.get_device_name(0)
        capability = torch.cuda.get_device_capability(0)
        free_bytes, total_bytes = torch.cuda.mem_get_info(0)
        # Execute a small real CUDA kernel instead of relying only on device enumeration.
        a = torch.randn((256, 256), device="cuda")
        b = torch.mm(a, a)
        torch.cuda.synchronize()
        value = float(b.mean().detach().cpu())
        if value != value or abs(value) > 1000:
            raise RuntimeError("CUDA sanity calculation returned an implausible result")
        gib = 1024.0 ** 3
        status = "pass"
        detail = (device + "; compute capability " + str(capability[0]) + "." + str(capability[1]) +
                  "; CUDA build " + str(cuda_build) + "; VRAM free/total " +
                  format(free_bytes / gib, ".2f") + "/" + format(total_bytes / gib, ".2f") + " GiB")
        remediation = ""
        if total_bytes < 3 * 1024 ** 3:
            status = "warn"
            remediation = "The model pipeline is memory-intensive. A GPU with at least 4 GiB VRAM is recommended."
        elif free_bytes < 1.5 * 1024 ** 3:
            status = "warn"
            remediation = "Close other GPU-heavy applications before starting inference."
        report["gpu"] = {
            "name": device,
            "compute_capability": list(capability),
            "torch_cuda": cuda_build,
            "vram_total_bytes": total_bytes,
            "vram_free_bytes_at_check": free_bytes,
        }
        add(report, "gpu-cuda", "NVIDIA CUDA inference", status, detail, remediation)
    except Exception as exc:
        add(report, "gpu-cuda", "NVIDIA CUDA inference", "fail",
            type(exc).__name__ + ": " + str(exc),
            "Update the NVIDIA driver and validate again. If the failure persists, capture diagnostics and do not fall back to a global PyTorch installation.")


def check_mediapipe(report, modules):
    mediapipe = modules.get("mediapipe")
    if mediapipe is None:
        return
    base = Path(mediapipe.__file__).resolve().parent
    missing = []
    for rel in MEDIAPIPE_ASSETS:
        path = base / rel
        if not path.is_file() or path.stat().st_size == 0:
            missing.append(rel)
    if missing:
        add(report, "mediapipe-assets", "MediaPipe embedded model assets", "fail",
            "Missing or empty: " + ", ".join(missing),
            "Repair the portable runtime or re-extract the ZIP; these assets must remain inside the private runtime.")
    else:
        add(report, "mediapipe-assets", "MediaPipe embedded model assets", "pass",
            "Face detection, face landmark, attention and iris assets are bundled.")


def verify_rc3_sources(report, source, rc3):
    geometry = source / "neotrix" / "geometry.py"
    if not geometry.is_file():
        add(report, "dot-geometry", "Audited NEOTRIX geometry", "fail", "Missing " + str(geometry),
            "Use Repair portable runtime or re-extract the ZIP.")
    elif sha256(geometry) == GEOMETRY_HASH:
        add(report, "dot-geometry", "Audited NEOTRIX geometry", "pass", "Geometry hash matches the audited revision.")
    else:
        add(report, "dot-geometry", "Audited NEOTRIX geometry", "fail", "Geometry hash differs from the audited revision.",
            "Use Repair portable runtime. Do not edit vendor/dot inside the portable package.")

    source_manifest = rc3 / "source_hashes.json"
    update_manifest = rc3 / "update_hashes.json"
    for path, expected, label in ((source_manifest, SOURCE_MANIFEST, "RC3 source manifest"),
                                  (update_manifest, UPDATE_MANIFEST, "RC3 overlay manifest")):
        if not path.is_file():
            add(report, "rc3-manifest", label, "fail", "Missing " + str(path),
                "Repair or re-extract the portable package.")
            return
        actual = sha256(path)
        if actual != expected:
            add(report, "rc3-manifest", label, "fail", "Manifest hash differs from the audited revision.",
                "Repair or re-extract the portable package; do not bypass the integrity check.")
            return
    try:
        baseline = json.loads(source_manifest.read_text(encoding="utf-8"))
        overlay = json.loads(update_manifest.read_text(encoding="utf-8"))
    except ValueError as exc:
        add(report, "rc3-manifest", "RC3 manifests", "fail", "Manifest JSON is invalid: " + str(exc),
            "Repair or re-extract the portable package.")
        return

    dot_root = Path(source).resolve().parent.parent
    mismatches = []
    for rel, expected in sorted(baseline.items()):
        path = dot_root / rel
        if not path.is_file() or sha256(path) != expected:
            mismatches.append(rel)
    restricted_count = 0
    if ((dot_root / "src" / "dot" / "gpen" / "face_enhancement.py").exists() or
        (dot_root / "src" / "dot" / "gpen" / "face_model").exists()):
        gpen_manifest = rc3 / "restricted_gpen_hashes.json"
        if not gpen_manifest.is_file() or sha256(gpen_manifest) != GPEN_SOURCE_MANIFEST:
            mismatches.append("restricted_gpen_hashes.json")
        else:
            try:
                restricted = json.loads(gpen_manifest.read_text(encoding="utf-8"))
                restricted_count = len(restricted)
                for rel, expected in sorted(restricted.items()):
                    path = dot_root / rel
                    if not path.is_file() or sha256(path) != expected:
                        mismatches.append(rel)
            except ValueError:
                mismatches.append("restricted_gpen_hashes.json")
    overlay_mismatches = []
    for rel, expected in sorted(overlay.items()):
        path = rc3 / "updates" / rel
        if not path.is_file() or sha256(path) != expected:
            overlay_mismatches.append(rel)
    if mismatches or overlay_mismatches:
        rows = mismatches[:5] + [x + " (overlay)" for x in overlay_mismatches[:5]]
        more = len(mismatches) + len(overlay_mismatches) - len(rows)
        if more > 0:
            rows.append("and " + str(more) + " more")
        add(report, "rc3-source-integrity", "DOT and FLUXREFINE RC3 source integrity", "fail",
            "Hash mismatch or missing file: " + ", ".join(rows),
            "Use Repair portable runtime. Files that cannot be restored from the bounded repair payload must be re-extracted from the original ZIP.")
    else:
        add(report, "rc3-source-integrity", "DOT and FLUXREFINE RC3 source integrity", "pass",
            str(len(baseline)) + " baseline files, " + str(restricted_count) +
            " restricted restoration files and " + str(len(overlay)) + " overlay files match the audited hashes.")


def check_models(report, dot_root):
    failures = []
    rows = []
    for item in MODELS:
        path = dot_root / item["path"]
        row = dict(item)
        row["present"] = path.is_file()
        if not path.is_file():
            row["status"] = "missing"
            failures.append(item["name"] + ": missing")
        else:
            size = path.stat().st_size
            row["actual_size"] = size
            if size != item["size"]:
                row["status"] = "wrong-size"
                failures.append(item["name"] + ": expected " + str(item["size"]) + " bytes, found " + str(size))
            elif sha256(path) != item["sha256"]:
                row["status"] = "wrong-sha256"
                failures.append(item["name"] + ": SHA-256 mismatch")
            else:
                row["status"] = "verified"
        rows.append(row)
    report["models"] = rows
    corrupt = [r for r in rows if r["status"] in ("wrong-size", "wrong-sha256")]
    missing = [r for r in rows if r["status"] == "missing"]
    verified_rows = [r for r in rows if r["status"] == "verified"]
    if corrupt:
        add(report, "model-integrity", "Inference model integrity", "fail", "\n".join(failures),
            "Installed checkpoint files are corrupted or truncated. Re-import the exact artifacts through the dependency center or restore them from a trusted backup.")
    elif missing and not verified_rows:
        add(report, "model-integrity", "Inference model integrity", "warn",
            "No inference checkpoints are installed. FLUXFORM visual models are user-acquired dependencies and are not bundled with the application.",
            "Use the Camera button's first-run setup action to download and verify the official SimSwap artifacts automatically, or open the dependency center in Settings for manual import. The application itself is intact.")
    elif missing:
        add(report, "model-integrity", "Inference model integrity", "warn",
            "Some inference checkpoints are not yet installed: " + "; ".join(r["name"] for r in missing) + ".",
            "Use first-run setup or import the remaining artifacts through the dependency center in Settings.")
    else:
        add(report, "model-integrity", "Inference model integrity", "pass",
            "SimSwap generator, ArcFace, parsing, GPEN-256 and RetinaFace checkpoints match pinned SHA-256 values.")


def check_configuration(report, dot_root, modules, checkpoint_free=False):
    yaml = modules.get("yaml")
    config = dot_root / "configs" / "simswap.aesthetrix.yaml"
    if yaml is None:
        return
    if not config.is_file():
        add(report, "engine-config", "Audited SimSwap configuration", "fail", "Missing " + str(config),
            "Repair or re-extract the portable package.")
        return
    try:
        data = yaml.safe_load(config.read_text(encoding="utf-8-sig"))
        missing = []
        required_keys = ["arcface_model_path", "checkpoints_dir"]
        if isinstance(data, dict) and bool(data.get("use_mask", False)):
            required_keys.insert(0, "parsing_model_path")
        for key in required_keys:
            value = data.get(key) if isinstance(data, dict) else None
            if not isinstance(value, str) or not value or not (dot_root / value).exists():
                missing.append(key)
        if not isinstance(data, dict) or data.get("swap_type") != "simswap":
            missing.append("swap_type")
        if missing:
            if checkpoint_free and sorted(missing) == ["arcface_model_path", "checkpoints_dir"]:
                add(report, "engine-config", "Audited SimSwap configuration", "warn",
                    "Declared checkpoint paths are intentionally unresolved until user-acquired dependencies are imported.",
                    "Use first-run setup or the dependency center to install the required visual checkpoints before running inference.")
            else:
                add(report, "engine-config", "Audited SimSwap configuration", "fail",
                    "Invalid or unresolved fields: " + ", ".join(missing),
                    "Repair the portable package; do not edit the pinned configuration manually.")
        else:
            add(report, "engine-config", "Audited SimSwap configuration", "pass",
                "simswap.aesthetrix.yaml resolves every declared engine model path inside the portable tree.")
    except Exception as exc:
        add(report, "engine-config", "Audited SimSwap configuration", "fail",
            type(exc).__name__ + ": " + str(exc),
            "Repair or re-extract the pinned configuration.")


def inference_manifest_rows(path):
    try:
        data = json.loads(path.read_text(encoding="utf-8"))
    except (OSError, ValueError):
        return None
    rows = data.get("files") if isinstance(data, dict) else None
    if not isinstance(rows, list):
        return None
    result = {}
    for row in rows:
        if not isinstance(row, dict):
            return None
        rel = str(row.get("path") or "").replace("\\", "/")
        size = row.get("size")
        expected = row.get("sha256")
        if not rel or not isinstance(size, int) or not isinstance(expected, str):
            return None
        result[rel] = row
    return result


def inference_critical_paths(rows):
    """Runtime-affecting files covered by a packaged file manifest.

    The complete manifest is multi-GiB release evidence and is deliberately not
    rehashed at every startup.  Inference evidence, however, is meaningless if
    the shell executable, embedded interpreter or direct engine payload changed
    after the probe.  Those files are small, so they are cheap to rebind here.
    Direct engine .py/.json payloads are included without hardcoding a version-
    specific module list; nested __pycache__ entries are intentionally excluded.
    """
    required = ["FLUXFORM.exe", "runtime/python.exe"]
    for rel in sorted(rows):
        if not rel.startswith("engine/"):
            continue
        tail = rel[len("engine/"):]
        if "/" in tail or tail == "file-manifest.json":
            continue
        if tail.endswith(".py") or tail.endswith(".json"):
            required.append(rel)
    return required


def inference_artifact_problems(root, stamp):
    artifact = stamp.get("artifact") if isinstance(stamp, dict) else None
    if not isinstance(artifact, dict):
        return ["stamp has no artifact binding"]
    recorded = artifact.get("file_manifest_sha256")
    if not recorded:
        return ["stamp does not record the file-manifest hash"]
    manifest_path = root / "engine" / "file-manifest.json"
    if not manifest_path.is_file():
        return ["engine/file-manifest.json is missing"]
    try:
        if sha256(manifest_path) != recorded:
            return ["file-manifest hash changed after validation"]
    except OSError:
        return ["engine/file-manifest.json is unreadable"]
    rows = inference_manifest_rows(manifest_path)
    if rows is None:
        return ["engine/file-manifest.json is invalid"]
    problems = []
    for rel in inference_critical_paths(rows):
        row = rows.get(rel)
        target = root.joinpath(*rel.split("/"))
        if row is None:
            problems.append(rel + " missing from file manifest")
            continue
        if not target.is_file():
            problems.append(rel + " missing")
            continue
        try:
            if target.stat().st_size != row["size"] or sha256(target) != row["sha256"]:
                problems.append(rel + " changed after validation")
        except OSError:
            problems.append(rel + " unreadable")
    return problems


def inference_packaged_tree(root):
    engine = root / "engine"
    return ((engine / "portable-build.json").is_file() or
            (engine / "build-input-manifest.json").is_file() or
            (engine / "file-manifest.json").is_file())


def inference_probe_problem(root, info):
    path = root / "diagnostics" / "inference-healthy.json"
    try:
        data = json.loads(path.read_text(encoding="utf-8"))
    except (OSError, ValueError):
        return "no readable prior probe evidence"
    if not (isinstance(data, dict) and data.get("build_id") == info.get("build_id")):
        return "prior probe evidence describes a different build"
    # Development staging has no packaged file manifest and uses the stable
    # build id "development" across frequent recompiles.  Preserve the prior
    # lightweight behavior there rather than forcing a multi-second CUDA probe
    # after every csc invocation.  Packaged trees are identified by their build
    # provenance/manifests and always require artifact-bound schema v2 evidence.
    if not inference_packaged_tree(root):
        return None
    if data.get("schema_version") != 2:
        return "prior probe evidence predates artifact binding"
    problems = inference_artifact_problems(root, data)
    if problems:
        return "; ".join(problems[:3]) + ("; …" if len(problems) > 3 else "")
    return None


def inference_probe_required(root, info):
    return inference_probe_problem(root, info) is not None


def validate(source=None, rc3=None, root=None, repair=False):
    root = Path(root).resolve() if root else root_from_module()
    paths = portable_paths(root)
    source = Path(source).resolve() if source else paths["source"]
    rc3 = Path(rc3).resolve() if rc3 else paths["rc3"]
    info = build_info(root)
    now = datetime.datetime.utcnow().replace(microsecond=0).isoformat() + "Z"
    report = {
        "schema_version": SCHEMA_VERSION,
        "generated_utc": now,
        "build_id": info.get("build_id"),
        "root": str(root),
        "paths": {
            "python": str(Path(sys.executable).resolve()),
            "source": str(source),
            "rc3": str(rc3),
        },
        "checks": [],
        "distribution_class": info.get("distribution_class", "PRIVATE_REFERENCE"),
        "checkpoint_free": bool(info.get("checkpoint_free")),
        "repair": {"attempted": bool(repair), "actions": [], "irreparable": []},
    }

    python_path = Path(sys.executable).resolve()
    expected_python = paths["python"].resolve()
    if same_path(python_path, expected_python):
        add(report, "runtime-location", "Private Python runtime location", "pass",
            "The inference worker is running from the bundled runtime; global Python and Conda are not used.")
    else:
        add(report, "runtime-location", "Private Python runtime location", "warn",
            "Running from manual override " + str(python_path) + " instead of " + str(expected_python) + ".",
            "Use Reset portable defaults for normal operation. Overrides are intended only for development and troubleshooting.")

    bits = struct.calcsize("P") * 8
    version = platform.python_version()
    if bits == 64 and sys.version_info[:2] == (3, 8):
        add(report, "python-version", "Python runtime version", "pass", "Python " + version + " x64.")
    else:
        add(report, "python-version", "Python runtime version", "fail",
            "Python " + version + ", " + str(bits) + "-bit; the audited runtime is Python 3.8 x64.",
            "Use the bundled runtime or a development override known to match the pinned dependency set.")

    for identifier, path, label in (
            ("python-file", expected_python, "Private Python executable"),
            ("dot-folder", source, "DOT package folder"),
            ("rc3-folder", rc3, "FLUXREFINE RC3 folder")):
        if path.exists():
            override = ""
            expected = {"python-file": expected_python, "dot-folder": paths["source"], "rc3-folder": paths["rc3"]}[identifier]
            if not same_path(path, expected):
                override = " Manual override active; portable default is " + str(expected) + "."
            add(report, identifier, label, "pass", "Present at " + str(path) + "." + override)
        else:
            add(report, identifier, label, "fail", "Missing " + str(path),
                "Re-extract the complete portable ZIP or use Reset portable defaults if this is a stale manual override.")

    if str(root).startswith("\\\\"):
        add(report, "portable-location", "Portable install location", "warn",
            "The package is running from a network/UNC path. Camera and native DLL performance or policy may be affected.",
            "Copy the folder to local user-writable storage and retry.")
    elif len(str(root)) > 150:
        add(report, "portable-location", "Portable install location", "warn",
            "The install path is very long and may exceed legacy native loader limits.",
            "Move the folder closer to a drive root, for example C:\\FLUXFORM.")
    else:
        add(report, "portable-location", "Portable install location", "pass",
            "Local path length and layout are within expected limits.")

    check_write_access(report, root, (
        ("settings", paths["settings"]),
        ("profiles", paths["profiles"]),
        ("diagnostics", paths["diagnostics"]),
    ))
    modules = check_imports(report)
    check_gpu(report, modules)
    check_mediapipe(report, modules)

    if source.exists() and rc3.exists():
        verify_rc3_sources(report, source, rc3)
        check_models(report, Path(source).resolve().parent.parent)
        check_configuration(report, Path(source).resolve().parent.parent, modules,
                            checkpoint_free=bool(info.get("checkpoint_free")))
    else:
        add(report, "engine-tree", "Bundled engine tree", "fail",
            "DOT or RC3 is missing, so source and model integrity cannot be evaluated.",
            "Re-extract the complete ZIP.")

    if info.get("checkpoint_free"):
        report["inference_probe_required"] = False
        add(report, "inference-startup", "Inference startup validation", "warn",
            "Not run: this checkpoint-free public-core artifact intentionally has no bundled inference checkpoints.",
            "Import required visual dependencies through the dependency center, then run the normal inference startup probe.")
    else:
        probe_problem = inference_probe_problem(root, info)
        report["inference_probe_required"] = probe_problem is not None
        if report["inference_probe_required"]:
            add(report, "inference-startup", "Inference startup validation", "warn",
                "A full SimSwap/GPEN CUDA startup probe is required: " + probe_problem + ".",
                "The GUI will run the probe automatically. No camera is opened.")
        else:
            add(report, "inference-startup", "Inference startup validation", "pass",
                "A prior model startup probe matches this build identifier and the current executable, runtime and engine payload hashes.")

    failures = sum(1 for row in report["checks"] if row["status"] == "fail")
    warnings = sum(1 for row in report["checks"] if row["status"] == "warn")
    passed = sum(1 for row in report["checks"] if row["status"] == "pass")
    report["summary"] = {
        "status": "failed" if failures else ("passed_with_warnings" if warnings else "passed"),
        "failures": failures,
        "warnings": warnings,
        "passed": passed,
    }
    return report


def safe_extract_member(archive, member, root):
    name = member.filename.replace("\\", "/")
    if name.endswith("/") or name.startswith("/") or ".." in name.split("/"):
        return None
    allowed = any(name.startswith(prefix) for prefix in REPAIR_PREFIXES) or name in REPAIR_FILES
    if not allowed:
        return None
    return root / name


def restore_small_payload(root, report):
    archive_path = portable_paths(root)["repair_zip"]
    actions = report["repair"]["actions"]
    irreparable = report["repair"]["irreparable"]
    if not archive_path.is_file():
        irreparable.append("Small-file repair payload is missing: " + str(archive_path) +
                           ". Re-extract the original ZIP.")
        return
    restored = 0
    try:
        with zipfile.ZipFile(str(archive_path), "r") as archive:
            for member in archive.infolist():
                target = safe_extract_member(archive, member, root)
                if target is None:
                    continue
                desired = archive.read(member)
                current = None
                if target.is_file():
                    try:
                        current = target.read_bytes()
                    except OSError:
                        current = None
                if current != desired:
                    target.parent.mkdir(parents=True, exist_ok=True)
                    target.write_bytes(desired)
                    restored += 1
                    actions.append("Restored " + relative(root, target) + " from the bounded repair payload.")
        if restored == 0:
            actions.append("All small runtime, DOT, RC3 and configuration files already matched the repair payload.")
    except (OSError, zipfile.BadZipFile) as exc:
        irreparable.append("Could not read the repair payload: " + str(exc) +
                           ". Re-extract the original ZIP.")


def cleanup_staging(report):
    actions = report["repair"]["actions"]
    removed = 0
    temp = Path(tempfile.gettempdir())
    cutoff = datetime.datetime.now() - datetime.timedelta(hours=2)
    try:
        for child in temp.glob("fluxform-heartlink-*"):
            try:
                if not child.is_dir():
                    continue
                stamp = datetime.datetime.fromtimestamp(child.stat().st_mtime)
                if stamp < cutoff:
                    shutil.rmtree(str(child), ignore_errors=True)
                    removed += 1
            except OSError:
                pass
    except OSError:
        pass
    if removed:
        actions.append("Removed " + str(removed) + " stale FLUXFORM staging directories from the user temp folder.")
    else:
        actions.append("No stale FLUXFORM staging directories required cleanup.")


def ensure_mutable_folders(root, report):
    created = []
    for rel in ("settings", "profiles", "diagnostics"):
        folder = root / rel
        try:
            if not folder.is_dir():
                folder.mkdir(parents=True, exist_ok=True)
                created.append(rel)
        except OSError as exc:
            report["repair"]["irreparable"].append("Could not create " + rel + ": " + str(exc))
    if created:
        report["repair"]["actions"].append("Recreated missing portable folders: " + ", ".join(created) + ".")


def invalidate_inference_stamp(root, report):
    """Repair always invalidates prior inference evidence.

    The tree state was suspect enough to repair; a stamp written against the
    pre-repair state cannot honestly cover the post-repair state, even when the
    immutable build identifier is unchanged. The report previously claimed a
    probe was required while the stale stamp quietly waived it on the next run.
    """
    stamp = Path(root) / "diagnostics" / "inference-healthy.json"
    try:
        if stamp.is_file():
            stamp.unlink()
            report["repair"]["actions"].append("Invalidated prior inference startup evidence; a new probe is required for the repaired state.")
    except OSError as exc:
        report["repair"]["irreparable"].append("Could not invalidate inference evidence at " + str(stamp) + ": " + str(exc))


def repair_and_validate(source=None, rc3=None, root=None):
    root = Path(root).resolve() if root else root_from_module()
    first = validate(source=source, rc3=rc3, root=root, repair=True)
    first["repair"]["actions"].insert(0, "Bounded repair started. It restores small audited text/source/config files only; large runtime DLLs and model checkpoints are verified but not duplicated.")
    ensure_mutable_folders(root, first)
    cleanup_staging(first)
    restore_small_payload(root, first)
    invalidate_inference_stamp(root, first)

    # Large binary mismatches cannot honestly be repaired from a payload that
    # would double the distribution size. Report exact re-extract instructions.
    for row in first["checks"]:
        if row["status"] == "fail" and row["id"] in ("model-integrity", "python-imports", "python-file"):
            first["repair"]["irreparable"].append(row["name"] + " requires re-extraction if Repair did not restore it: " + row.get("remediation", ""))

    second = validate(source=source, rc3=rc3, root=root, repair=True)
    second["repair"] = first["repair"]
    if second["summary"]["status"] == "failed":
        second["repair"]["actions"].append("Automatic repair is incomplete. Re-extract the complete original ZIP into a new folder, then copy only your settings/profiles if needed.")
    else:
        second["repair"]["actions"].append("Automatic repair completed; run the inference startup probe before camera use.")
    second["inference_probe_required"] = True
    return second


def text_report(report):
    lines = [
        "FLUXFORM portable validation",
        "Build: " + str(report.get("build_id")),
        "Generated UTC: " + str(report.get("generated_utc")),
        "Status: " + str(report.get("summary", {}).get("status", "unknown")).upper().replace("_", " "),
        "",
        "Checks:",
    ]
    for row in report.get("checks", []):
        lines.append("[" + row.get("status", "?").upper() + "] " + row.get("name", row.get("id", "check")))
        detail = row.get("detail") or ""
        for part in detail.splitlines():
            lines.append("  " + part)
        if row.get("remediation"):
            lines.append("  Action: " + row["remediation"])
    repair = report.get("repair") or {}
    if repair.get("attempted"):
        lines.extend(["", "Repair actions:"])
        for action in repair.get("actions", []):
            lines.append("  - " + action)
        if repair.get("irreparable"):
            lines.append("Items requiring re-extraction:")
            for item in repair.get("irreparable", []):
                lines.append("  - " + item)
    return "\r\n".join(lines) + "\r\n"


def write_report(root, report):
    folder = Path(root) / "diagnostics"
    folder.mkdir(parents=True, exist_ok=True)
    stamp = datetime.datetime.utcnow().strftime("%Y%m%d-%H%M%S")
    json_path = folder / ("portable-check-" + stamp + ".json")
    text_path = folder / ("portable-check-" + stamp + ".txt")
    body = json.dumps(report, indent=2, sort_keys=True)
    json_path.write_text(body, encoding="utf-8")
    text_path.write_text(text_report(report), encoding="utf-8")
    (folder / "latest-portable-check.json").write_text(body, encoding="utf-8")
    (folder / "latest-portable-check.txt").write_text(text_report(report), encoding="utf-8")
    report["report_json"] = str(json_path)
    report["report_text"] = str(text_path)
    return report


def run_check(source=None, rc3=None, root=None, repair=False):
    root = Path(root).resolve() if root else root_from_module()
    if repair:
        report = repair_and_validate(source=source, rc3=rc3, root=root)
    else:
        report = validate(source=source, rc3=rc3, root=root)
    try:
        write_report(root, report)
    except OSError as exc:
        report["report_error"] = "Could not write diagnostics: " + str(exc)
    return report
