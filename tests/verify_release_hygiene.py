"""Release-packaging hygiene and core-gate contract tests.

These tests are deliberately lightweight: they use synthetic trees, never the
multi-GiB runtime or checkpoints.  They pin two release-safety invariants:
development staging contamination must be stripped before authoritative inputs
are copied, and checkpoint-free core candidates must be gateable without a
fabricated inference stamp.
"""
import importlib.util
import json
from pathlib import Path
import sys
import tempfile
import zipfile

ROOT = Path(__file__).resolve().parent.parent


def load_module(name, path):
    spec = importlib.util.spec_from_file_location(name, str(path))
    module = importlib.util.module_from_spec(spec)
    spec.loader.exec_module(module)
    return module


sys.path.insert(0, str(ROOT / "packaging"))
build_portable = load_module("fluxform_build_portable_test", ROOT / "packaging" / "build_portable.py")
build_voxtrix_addon = load_module("fluxform_voxtrix_addon_test", ROOT / "packaging" / "build_voxtrix_addon.py")
release_gate = load_module("fluxform_release_gate_test", ROOT / "packaging" / "release_gate.py")
release_inventory = load_module("fluxform_release_inventory_test", ROOT / "packaging" / "release_inventory.py")

errors = []


def check(ok, name):
    if not ok:
        errors.append(name)
        print("FAIL  " + name)
    else:
        print("ok    " + name)


with tempfile.TemporaryDirectory(prefix="fluxform-release-hygiene-") as tmp:
    dest = Path(tmp) / "FLUXFORM"
    for rel in ("vendor/dot/saved_models", "voxtrix/voices/deffy", "runtime", "repair",
                "chronotrix", "engine/__pycache__", "assets"):
        (dest / rel).mkdir(parents=True, exist_ok=True)
    (dest / "FLUXFORM.exe").write_bytes(b"primary")
    (dest / "FLUXFORM-TEST.exe").write_bytes(b"test-only")
    (dest / "FLUXFORM.triad.exe").write_bytes(b"experiment")
    (dest / "vendor/dot/saved_models/checkpoint.pth").write_bytes(b"checkpoint")
    (dest / "voxtrix/voices/deffy/deffy.pth").write_bytes(b"voice")
    (dest / "runtime/python.exe").write_bytes(b"python")
    (dest / "repair/stale-file").write_bytes(b"stale")
    (dest / "chronotrix/worker.py").write_text("# development render worker\n", encoding="utf-8")
    (dest / "engine/heartlink.py").write_text("# engine\n", encoding="utf-8")
    (dest / "engine/__pycache__/heartlink.cpython-38.pyc").write_bytes(b"pyc")
    (dest / "assets/ff-icon.png").write_bytes(b"asset")
    (dest / "FLUXFORM.exe.before-picker-20990101000000.bak").write_bytes(b"backup")
    (dest / "vcam" / "native").mkdir(parents=True, exist_ok=True)
    (dest / "vcam/native/FluxformVcamSource.dll").write_bytes(b"vcam")
    (dest / "torrent-state").mkdir(parents=True, exist_ok=True)
    (dest / "torrent-state/stop.request").write_bytes(b"stop")

    build_portable.clean_inherited_app_payload(dest)

    check((dest / "FLUXFORM.exe").is_file(), "primary executable retained")
    check(not (dest / "FLUXFORM-TEST.exe").exists(), "test executable stripped")
    check(not (dest / "FLUXFORM.triad.exe").exists(), "experimental executable stripped")
    check(not (dest / "vendor").exists(), "inherited vendor tree stripped")
    check(not (dest / "voxtrix").exists(), "locally installed voice payload stripped")
    check(not (dest / "runtime").exists(), "inherited runtime stripped")
    check(not (dest / "repair").exists(), "stale repair payload stripped")
    check(not (dest / "chronotrix").exists(), "development Render Studio payload stripped")
    check(not (dest / "engine/__pycache__").exists(), "Python cache stripped")
    check((dest / "engine/heartlink.py").is_file(), "engine source retained")
    check((dest / "assets/ff-icon.png").is_file(), "application asset retained")
    check(not (dest / "FLUXFORM.exe.before-picker-20990101000000.bak").exists(),
          "editor backup artifact stripped")
    check(not (dest / "vcam").exists(), "inherited vcam payload stripped")
    check(not (dest / "torrent-state").exists(), "torrent runtime state stripped")

    worker = Path(tmp) / "voice-worker"
    (worker / "rvc_core" / "assets" / "hubert_base").mkdir(parents=True)
    (worker / "rvc_core" / "assets" / "rmvpe").mkdir(parents=True)
    for name in ("rvc_worker.py", "model_security.py", "model_assets.py", "rvc_convert.py",
                 "RVC_REALTIME_VST_LICENSE.txt"):
        (worker / name).write_text("# test\n", encoding="utf-8")
    for name in ("RVC_UPSTREAM_LICENSE", "RMVPE_APACHE_LICENSE"):
        (worker / "rvc_core" / name).write_text("license\n", encoding="utf-8")
    (worker / "rvc_core" / "assets" / "hubert_base" / "pytorch_model.bin").write_bytes(b"hubert")
    (worker / "rvc_core" / "assets" / "rmvpe" / "rmvpe.pt").write_bytes(b"rmvpe")
    copied_worker = Path(tmp) / "voxtrix" / "worker"
    build_voxtrix_addon.copy_worker(worker, copied_worker)
    check((copied_worker / "model_assets.py").is_file(), "VOXTRIX model helper shipped")
    check((copied_worker / "rvc_core" / "assets" / "hubert_base" / "pytorch_model.bin").is_file(),
          "VOXTRIX bundled HuBERT retained")
    check((copied_worker / "rvc_core" / "assets" / "rmvpe").is_dir() and
          not (copied_worker / "rvc_core" / "assets" / "rmvpe" / "rmvpe.pt").exists(),
          "VOXTRIX add-on excludes rmvpe.pt")
    helper = build_voxtrix_addon.write_model_helper(Path(tmp) / "voxtrix")
    check("model_assets.py --assets-root" in helper.read_text(encoding="ascii"),
          "VOXTRIX model helper invokes pinned downloader")


def synthetic_candidate(root, checkpoint_free):
    tree = root / "FLUXFORM"
    (tree / "engine").mkdir(parents=True)
    build_id = root.name
    (tree / "engine/portable-build.json").write_text(json.dumps({"build_id": build_id}), encoding="utf-8")
    mode = "public-core" if checkpoint_free else "full-inference"
    report = {
        "status": "passed",
        "target": {"build_id": build_id},
        "validation_mode": mode,
        "steps": [{"name": "core_degradation", "rc": 0}] if checkpoint_free else [],
    }
    (root / "release-validation.json").write_text(json.dumps(report), encoding="utf-8")
    candidate = {
        "build_id": build_id,
        "distribution_class": "PUBLIC_CORE_CANDIDATE" if checkpoint_free else "PRIVATE_REFERENCE",
        "checkpoint_free": checkpoint_free,
        "validation": {"release": {"status": "passed", "failures": [], "report": "release-validation.json"}},
    }
    (root / "candidate.json").write_text(json.dumps(candidate), encoding="utf-8")


with tempfile.TemporaryDirectory(prefix="fluxform-core-gate-") as tmp:
    root = Path(tmp) / "core-win64-test"
    root.mkdir()
    synthetic_candidate(root, True)
    failures, _warnings, _detail = release_gate.evaluate(root)
    check(failures == [], "checkpoint-free core gate does not require inference evidence: " + "; ".join(failures))

with tempfile.TemporaryDirectory(prefix="fluxform-full-gate-") as tmp:
    root = Path(tmp) / "portable-win64-test"
    root.mkdir()
    synthetic_candidate(root, False)
    failures, _warnings, _detail = release_gate.evaluate(root)
    check(any("inference" in failure for failure in failures),
          "full candidate still requires inference evidence")

with tempfile.TemporaryDirectory(prefix="fluxform-archive-inventory-") as tmp:
    archive_path = Path(tmp) / "sample.zip"
    with zipfile.ZipFile(str(archive_path), "w") as archive:
        archive.writestr("FLUXFORM/FLUXFORM.exe", b"primary")
        archive.writestr("FLUXFORM/FLUXFORM-TEST.exe", b"test-only")
        archive.writestr("FLUXFORM/voxtrix/worker/payload.py", b"voice")
        archive.writestr("FLUXFORM/chronotrix/worker.py", b"render")
        archive.writestr("FLUXFORM/vendor/dot/saved_models/model.pth", b"checkpoint")
        archive.writestr("FLUXFORM/vendor/dot/src/dot/gpen/face_enhancement.py", b"restricted")
    scan = release_inventory.scan_zip(archive_path)
    check(scan["root_executable_entries"] == ["FLUXFORM/FLUXFORM.exe", "FLUXFORM/FLUXFORM-TEST.exe"],
          "archive inventory records root executables")
    check(scan["voice_payload_entries"] == 1, "archive inventory counts inherited voice payload")
    check(scan["visual_checkpoint_entries"] == 1, "archive inventory counts visual checkpoints")
    check(scan["chronotrix_entries"] == 1, "archive inventory counts development Render Studio payload")
    check(scan["restricted_gpen_entries"] == 1, "archive inventory counts restricted GPEN implementation")

# User-facing release metadata must move in lockstep with the assembly
# version.  v1.1.1 shipped while the README and installer-facing fallback copy
# still pointed at v1.1.0; because v1.1.0 was later non-distributable, that was
# a release-safety fault rather than cosmetic drift.
assembly = (ROOT / "src" / "Assembly.cs").read_text(encoding="utf-8")
version_marker = 'AssemblyInformationalVersion("'
version_start = assembly.index(version_marker) + len(version_marker)
version = assembly[version_start:assembly.index('"', version_start)]
readme = (ROOT / "README.md").read_text(encoding="utf-8")
building = (ROOT / "BUILDING.md").read_text(encoding="utf-8")
nsis = (ROOT / "packaging" / "installer" / "FLUXFORM.nsi").read_text(encoding="utf-8")
bootstrapper = (ROOT / "packaging" / "installer" / "FluxformBootstrapper.cs").read_text(encoding="utf-8")

# Pre-releases must link to the matching tag, never the stable channel.
public_version = version
if "-rc." in version:
    check(("v" + version + " is a pre-release") in readme, "README identifies the pre-release")
    base = "https://github.com/Defients/FLUXFORM-Live-Deepfake-Cam-Voice/releases/download/v" + version + "/"
    for asset in ["FLUXFORM-Bundle-" + version + ".exe", "FLUXFORM-Setup-" + version + ".exe", "SHA256SUMS.txt"]:
        check(base + asset in readme, "tagged release link for " + asset)
    check("/releases/latest/" not in readme and "/releases/tag/v" + version in readme, "direct RC tag only")
else:
    check(("FLUXFORM-Bundle-" + public_version + ".exe") in readme and
          ("FLUXFORM-Setup-" + public_version + ".exe") in readme,
          "README installer links use the published release version")
    base = "https://github.com/Defients/FLUXFORM-Live-Deepfake-Cam-Voice/releases/download/v" + version + "/"
    check(("v" + version + " is available") in readme and "/releases/tag/v" + version in readme, "README names the published release")
    for asset in ["FLUXFORM-Bundle-" + version + ".exe", "FLUXFORM-Setup-" + version + ".exe", "SHA256SUMS.txt"]:
        check(base + asset in readme, "published release link for " + asset)
check(("currently `" + version + "`") in building,
      "BUILDING portable-version note uses the assembly release version")
check(('!define PRODUCT_VERSION "' + version + '"') in nsis and
      ("/download/v" + version + "/fluxform-acquisition-manifest.json") in nsis,
      "NSIS fallback version and manifest URL use the assembly release version")
check("v1.1.0 preview" not in bootstrapper and "v1.1.0 size metadata" not in bootstrapper and
      "v1.1.0 first-run" not in bootstrapper,
      "bootstrapper fallback copy has no stale hard-coded release version")

if errors:
    raise SystemExit("release hygiene validation failed:\n" + "\n".join(errors))
print("release hygiene validation passed")
