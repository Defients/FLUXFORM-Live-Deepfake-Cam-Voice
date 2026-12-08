"""Build the optional relocatable VOXTRIX add-on payload for FLUXFORM.

The add-on is intentionally separate from the visual base package.  Its zip uses
the same FLUXFORM/ root so a user can extract it beside the base archive and have
the payload land in FLUXFORM/voxtrix without installer logic or machine-local
references.
"""
import argparse
import datetime
import hashlib
import importlib.metadata
import json
import os
import shutil
import subprocess
import sys
import zipfile
from pathlib import Path

ROOT = Path(__file__).resolve().parent.parent
ADDON_SCHEMA = 1
ADDON_LAYOUT = "voxtrix-portable-v1"
ADDON_KIND = "fluxform-voxtrix-addon"
HOST_REL = Path("host") / "voxtrix-host.exe"
RUNTIME_REL = Path("runtime") / "python.exe"
WORKER_REL = Path("worker") / "rvc_worker.py"
CORE_REL = Path("worker") / "rvc_core"
DEFAULT_VOICE_REL = Path("voices") / "deffy"
DEFAULT_VOICE_FILES = ("deffy.pth", "deffy.index")

# These are compile/link/debug artefacts, not runtime dependencies.  In
# particular torch ships hundreds of MiB of .lib linker files beside the DLLs
# that are actually loaded at runtime.
BASE_PRUNE_PATHS = [
    "include", "Include", "Tools", "Lib/test", "Lib/idlelib", "Lib/turtledemo",
    "Lib/ensurepip", "Lib/site-packages/pip", "Lib/site-packages/setuptools",
]
SITE_PRUNE_PATHS = [
    "torch/include", "torch/test", "torch/utils/benchmark",
    "torch/utils/tensorboard", "transformers/tests", "scipy/tests", "numpy/tests",
    "parselmouth", "praat-parselmouth.dist-info", "praat_parselmouth-0.4.5.dist-info",
]
PRUNE_SUFFIXES = {".pyc", ".pdb", ".lib", ".exp"}


def utcnow():
    return datetime.datetime.now(datetime.timezone.utc).strftime("%Y-%m-%dT%H:%M:%SZ")


def digest(path):
    h = hashlib.sha256()
    with open(str(path), "rb") as handle:
        for block in iter(lambda: handle.read(1 << 20), b""):
            h.update(block)
    return h.hexdigest()


def ignore_noise(directory, names):
    return [name for name in names if name == "__pycache__" or name.endswith(".pyc")]


def ignore_worker(directory, names):
    ignored = ignore_noise(directory, names)
    if "rmvpe.pt" in names:
        ignored.append("rmvpe.pt")
    return ignored


def remove_path(path):
    if path.is_dir():
        shutil.rmtree(str(path), ignore_errors=True)
    elif path.exists():
        path.unlink()


def prune_tree(root, relative_paths=(), suffixes=()):
    for rel in relative_paths:
        remove_path(root / rel)
    for path in sorted(root.rglob("*")):
        if path.is_file() and path.suffix.lower() in suffixes:
            path.unlink()
        elif path.is_dir() and path.name == "__pycache__":
            shutil.rmtree(str(path), ignore_errors=True)


def copy_base_python(source, dest):
    if not source.is_dir() or not (source / "python.exe").is_file():
        raise ValueError("voice_python must be a Python installation root containing python.exe: " + str(source))
    if (source / "pyvenv.cfg").is_file():
        raise ValueError("voice_python must be the base Python installation, not a venv: " + str(source))
    shutil.copytree(str(source), str(dest), ignore=ignore_noise, symlinks=False)
    prune_tree(dest, BASE_PRUNE_PATHS, {".pyc"})


def copy_venv_site_packages(venv, runtime):
    if not venv.is_dir() or not (venv / "Lib" / "site-packages").is_dir():
        raise ValueError("voice_venv must be a Python venv containing Lib/site-packages: " + str(venv))
    source = venv / "Lib" / "site-packages"
    target = runtime / "Lib" / "site-packages"
    target.mkdir(parents=True, exist_ok=True)
    for child in sorted(source.iterdir()):
        destination = target / child.name
        if child.is_dir():
            shutil.copytree(str(child), str(destination), ignore=ignore_noise, symlinks=False, dirs_exist_ok=True)
        elif child.is_file():
            shutil.copy2(str(child), str(destination))
    prune_tree(runtime, SITE_PRUNE_PATHS, PRUNE_SUFFIXES)


def python_version(exe):
    proc = subprocess.run([str(exe), "-c", "import sys; print(sys.version.split()[0])"],
                          stdout=subprocess.PIPE, stderr=subprocess.STDOUT, text=True, timeout=30)
    if proc.returncode != 0:
        raise ValueError("cannot execute Python at %s: %s" % (exe, proc.stdout.strip()))
    return proc.stdout.strip().splitlines()[-1]


def verify_relocated_runtime(runtime):
    exe = runtime / "python.exe"
    code = (
        "import sys, pathlib; "
        "root=pathlib.Path(sys.executable).resolve().parent; "
        "assert pathlib.Path(sys.prefix).resolve()==root, (sys.prefix,root); "
        "assert pathlib.Path(sys.base_prefix).resolve()==root, (sys.base_prefix,root); "
        "import torch, torchaudio, librosa, faiss, soundfile, transformers; "
        "print('prefix='+sys.prefix); "
        "print('torch='+torch.__version__); "
        "print('torchaudio='+torchaudio.__version__); "
        "print('librosa='+librosa.__version__); "
        "print('cuda='+str(torch.cuda.is_available()))"
    )
    proc = subprocess.run([str(exe), "-c", code], stdout=subprocess.PIPE,
                          stderr=subprocess.STDOUT, text=True, timeout=180)
    output = proc.stdout.strip()
    if proc.returncode != 0:
        raise ValueError("relocated voice runtime import verification failed:\n" + output)
    details = {}
    for line in output.splitlines():
        if "=" in line:
            key, value = line.split("=", 1)
            details[key] = value
    # The installed prefix is inherently machine-local.  Ship only proof that
    # the relocated interpreter resolved to its own portable root; retaining the
    # absolute build path in addon metadata would leak workspace information.
    details["prefix"] = "<portable-runtime>"
    details["verification_output"] = "\n".join(
        ("prefix=<portable-runtime>" if line.startswith("prefix=") else line)
        for line in output.splitlines()
    )
    return details


def copy_worker(source, dest):
    required = ["rvc_worker.py", "model_security.py", "model_assets.py", "rvc_convert.py",
                "RVC_REALTIME_VST_LICENSE.txt", "rvc_core",
                "rvc_core/RVC_UPSTREAM_LICENSE", "rvc_core/RMVPE_APACHE_LICENSE"]
    missing = [rel for rel in required if not (source / rel).exists()]
    if missing:
        raise ValueError("voice_worker incomplete at %s; missing: %s" % (source, ", ".join(missing)))
    rel = "assets/hubert_base/pytorch_model.bin"
    if not (source / "rvc_core" / rel).is_file():
        raise ValueError("voice_worker required model asset missing: " + str(source / "rvc_core" / rel))
    shutil.copytree(str(source), str(dest), ignore=ignore_worker, symlinks=False)
    rmvpe_dir = dest / "rvc_core" / "assets" / "rmvpe"
    remove_path(rmvpe_dir)
    rmvpe_dir.mkdir(parents=True, exist_ok=True)
    prune_tree(dest, (), {".pyc"})


def write_model_helper(payload):
    target = payload / "GET-VOXTRIX-MODELS.cmd"
    target.write_text(
        "@echo off\r\n"
        "setlocal\r\n"
        "cd /d \"%~dp0\"\r\n"
        "if not exist runtime\\python.exe (\r\n"
        "  echo runtime\\python.exe is missing.\r\n"
        "  pause\r\n"
        "  exit /b 1\r\n"
        ")\r\n"
        "runtime\\python.exe worker\\model_assets.py --assets-root worker\\rvc_core\\assets --download-rmvpe\r\n"
        "if errorlevel 1 pause\r\n"
        "endlocal\r\n",
        encoding="ascii",
    )
    return target


def copy_default_voice(worker_source, payload):
    source_dir = worker_source.parent / DEFAULT_VOICE_REL
    missing = [name for name in DEFAULT_VOICE_FILES if not (source_dir / name).is_file()]
    if missing:
        raise ValueError("bundled default voice incomplete at %s; missing: %s" %
                         (source_dir, ", ".join(missing)))
    dest_dir = payload / DEFAULT_VOICE_REL
    dest_dir.mkdir(parents=True, exist_ok=True)
    for name in DEFAULT_VOICE_FILES:
        shutil.copy2(str(source_dir / name), str(dest_dir / name))


def write_readme(payload):
    text = """VOXTRIX optional audio runtime for FLUXFORM

Install procedure:
1. Extract FLUXFORM-Portable-Win64.zip to a folder you control.
2. Extract FLUXFORM-VOXTRIX-Addon-Win64.zip into the same parent folder,
   allowing the FLUXFORM directories to merge.
3. Start FLUXFORM.exe and open Voice.
4. The bundled deffy starter voice is selected automatically when no voice
   model is configured. Choose a user-supplied, authorized RVC .pth model to
   replace it; user models and .index retrieval files remain local user data.

Expected payload layout:
  voxtrix/host/voxtrix-host.exe
  voxtrix/runtime/python.exe
  voxtrix/worker/rvc_worker.py
  voxtrix/worker/model_assets.py
  voxtrix/worker/rvc_core/
  voxtrix/voices/deffy/deffy.pth
  voxtrix/voices/deffy/deffy.index

RMVPE pitch model:
The rmvpe.pt weight is intentionally not bundled. For an explicit, verified
runtime download, run GET-VOXTRIX-MODELS.cmd inside the voxtrix folder. The
helper fetches the pinned RVC upstream artifact and verifies its byte count and
SHA-256 before enabling the RMVPE pitch backend.

The add-on is local-first and fail-closed. If conversion fails, the output is
silence rather than raw microphone passthrough.
"""
    (payload / "VOXTRIX-ADDON-README.txt").write_text(text, encoding="utf-8")


def payload_manifest(payload_root):
    rows = []
    for path in sorted(payload_root.rglob("*")):
        if not path.is_file() or path.name == "addon-manifest.json":
            continue
        rows.append({
            "path": path.relative_to(payload_root).as_posix(),
            "size": path.stat().st_size,
            "sha256": digest(path),
        })
    return rows


def add_zip(tree, zip_path):
    if zip_path.exists():
        zip_path.unlink()
    with zipfile.ZipFile(str(zip_path), "w", zipfile.ZIP_DEFLATED, compresslevel=6, allowZip64=True) as archive:
        for path in sorted(tree.rglob("*")):
            if path.is_file():
                archive.write(str(path), "FLUXFORM/" + path.relative_to(tree).as_posix())


def validate_inputs(inputs):
    errors = []
    for name in ("voice_python", "voice_venv", "voice_host", "voice_worker"):
        value = inputs.get(name)
        if value is None:
            errors.append(name + " is required when the voice add-on is enabled")
    if errors:
        return errors
    if not inputs["voice_python"].is_dir():
        errors.append("voice_python directory missing: " + str(inputs["voice_python"]))
    if not inputs["voice_venv"].is_dir():
        errors.append("voice_venv directory missing: " + str(inputs["voice_venv"]))
    if not inputs["voice_host"].is_file():
        errors.append("voice_host executable missing: " + str(inputs["voice_host"]))
    if not inputs["voice_worker"].is_dir():
        errors.append("voice_worker directory missing: " + str(inputs["voice_worker"]))
    return errors


def build_addon(inputs, addon_fluxform_tree, zip_path, build_id, portal_version, zip_enabled=True):
    """Build the addon payload tree beneath addon_fluxform_tree.

    addon_fluxform_tree is the FLUXFORM folder inside a staging root. The zip
    contains that folder as its top-level FLUXFORM/ entry, matching the base zip.
    """
    errors = validate_inputs(inputs)
    if errors:
        raise ValueError("voice input preflight failed:\n  " + "\n  ".join(errors))
    if addon_fluxform_tree.exists():
        shutil.rmtree(str(addon_fluxform_tree))
    payload = addon_fluxform_tree / "voxtrix"
    payload.mkdir(parents=True)

    host_target = payload / HOST_REL
    host_target.parent.mkdir(parents=True, exist_ok=True)
    shutil.copy2(str(inputs["voice_host"]), str(host_target))

    runtime = payload / "runtime"
    copy_base_python(inputs["voice_python"], runtime)
    copy_venv_site_packages(inputs["voice_venv"], runtime)
    runtime_info = verify_relocated_runtime(runtime)
    runtime_info["base_python"] = python_version(inputs["voice_python"] / "python.exe")

    copy_worker(inputs["voice_worker"], payload / "worker")
    copy_default_voice(inputs["voice_worker"], payload)
    write_model_helper(payload)
    write_readme(payload)

    created = utcnow()
    addon = {
        "schema_version": ADDON_SCHEMA,
        "kind": ADDON_KIND,
        "layout": ADDON_LAYOUT,
        "addon_version": portal_version,
        "compatible_portal_version": portal_version,
        "protocol_version": 1,
        "built_with_build_id": build_id,
        "created_utc": created,
        "components": {
            "host": HOST_REL.as_posix(),
            "python": RUNTIME_REL.as_posix(),
            "worker": WORKER_REL.as_posix(),
            "core": CORE_REL.as_posix(),
            "default_voice": {
                "id": "deffy",
                "model": (DEFAULT_VOICE_REL / "deffy.pth").as_posix(),
                "index": (DEFAULT_VOICE_REL / "deffy.index").as_posix(),
            },
        },
        "runtime": runtime_info,
        "runtime_model_acquisition": {
            "rmvpe": {
                "bundled": False,
                "helper": "GET-VOXTRIX-MODELS.cmd",
                "sha256": "6d62215f4306e3ca278246188607209f09af3dc77ed4232efdd069798c4ec193",
                "bytes": 181184272,
            },
        },
        "user_data_boundary": "Only the designated deffy starter voice is shipped. Other RVC .pth models and .index retrieval files remain user-supplied local data.",
    }
    (payload / "addon.json").write_text(json.dumps(addon, indent=2) + "\n", encoding="utf-8")

    rows = payload_manifest(payload)
    manifest = {
        "schema_version": 1,
        "kind": ADDON_KIND,
        "layout": ADDON_LAYOUT,
        "build_id": build_id,
        "created_utc": created,
        "file_count": len(rows),
        "total_bytes": sum(row["size"] for row in rows),
        "files": rows,
    }
    (payload / "addon-manifest.json").write_text(json.dumps(manifest, separators=(",", ":")), encoding="utf-8")

    zip_info = None
    if zip_enabled:
        zip_path.parent.mkdir(parents=True, exist_ok=True)
        add_zip(addon_fluxform_tree, zip_path)
        zip_info = {
            "path": str(zip_path),
            "name": zip_path.name,
            "size": zip_path.stat().st_size,
            "sha256": digest(zip_path),
        }

    return {
        "schema_version": 1,
        "kind": ADDON_KIND,
        "layout": ADDON_LAYOUT,
        "build_id": build_id,
        "created_utc": created,
        "compatible_portal_version": portal_version,
        "protocol_version": 1,
        "tree": str(addon_fluxform_tree),
        "payload": str(payload),
        "zip": zip_info,
        "manifest": "FLUXFORM/voxtrix/addon-manifest.json",
        "file_count": len(rows),
        "total_bytes": sum(row["size"] for row in rows),
        "input_hashes": {
            "voice_host": digest(inputs["voice_host"]),
            "voice_worker_rvc_worker": digest(inputs["voice_worker"] / "rvc_worker.py"),
            "voice_worker_model_security": digest(inputs["voice_worker"] / "model_security.py"),
            "voice_worker_model_assets": digest(inputs["voice_worker"] / "model_assets.py"),
            "voice_worker_rtrvc": digest(inputs["voice_worker"] / "rvc_core" / "infer" / "rtrvc.py"),
            "default_voice_model": digest(inputs["voice_worker"].parent / DEFAULT_VOICE_REL / "deffy.pth"),
            "default_voice_index": digest(inputs["voice_worker"].parent / DEFAULT_VOICE_REL / "deffy.index"),
        },
        "runtime": runtime_info,
    }


def main():
    parser = argparse.ArgumentParser(description=__doc__)
    parser.add_argument("--voice-python", type=Path, required=True, help="base Python 3.12 installation root")
    parser.add_argument("--voice-venv", type=Path, required=True, help="voice dependency venv root")
    parser.add_argument("--voice-host", type=Path, required=True, help="built voxtrix-host.exe")
    parser.add_argument("--voice-worker", type=Path, required=True,
                        help="complete voxtrix worker directory; voices/deffy is read beside it")
    parser.add_argument("--tree", type=Path, required=True, help="staging FLUXFORM tree to receive voxtrix/ (not the base application tree)")
    parser.add_argument("--zip", type=Path, required=True, help="addon zip output")
    parser.add_argument("--build-id", required=True)
    parser.add_argument("--portal-version", required=True)
    parser.add_argument("--no-zip", action="store_true")
    parser.add_argument("--json", type=Path)
    args = parser.parse_args()
    inputs = {
        "voice_python": args.voice_python.resolve(),
        "voice_venv": args.voice_venv.resolve(),
        "voice_host": args.voice_host.resolve(),
        "voice_worker": args.voice_worker.resolve(),
    }
    try:
        info = build_addon(inputs, args.tree.resolve(), args.zip.resolve(), args.build_id,
                           args.portal_version, not args.no_zip)
    except Exception as error:
        print("error: " + str(error), file=sys.stderr)
        return 2
    if args.json:
        args.json.parent.mkdir(parents=True, exist_ok=True)
        args.json.write_text(json.dumps(info, indent=2) + "\n", encoding="utf-8")
    print(json.dumps({k: info[k] for k in ("build_id", "file_count", "total_bytes", "zip")}, indent=2))
    return 0


if __name__ == "__main__":
    sys.exit(main())
