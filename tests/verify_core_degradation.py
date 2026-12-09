"""Prove honest degradation of a public-core tree.

A checkpoint-free core must not silently transform, while an installed public
core without the restricted restoration implementation must report explicit
degraded SimSwap readiness. The GUI smoke expectation therefore follows the
fixture's core-checkpoint state rather than assuming every public tree is empty.
"""
import argparse
import json
from pathlib import Path
import subprocess
import sys
import tempfile
from types import SimpleNamespace

HERE = Path(__file__).resolve().parent
ROOT = HERE.parent
sys.path.insert(0, str(ROOT / "engine"))
import dependencies


def main():
    parser = argparse.ArgumentParser()
    parser.add_argument("--tree", type=Path, required=True, help="portable core tree containing FLUXFORM.exe")
    parser.add_argument("--json", type=Path, default=None)
    parser.add_argument("--skip-gui", action="store_true", help="only inspect static dependency state")
    args = parser.parse_args()
    tree = args.tree.resolve()
    exe = tree / "FLUXFORM.exe"
    py = tree / "runtime" / "python.exe"
    source = tree / "vendor" / "dot" / "src" / "dot"
    checks = []

    def check(name, ok, detail=""):
        checks.append({"name": name, "ok": bool(ok), "detail": detail})
        if not ok:
            raise SystemExit("core degradation check failed: " + name + " " + detail)

    check("tree", tree.is_dir(), str(tree))
    check("restricted implementation absent", not (source / "gpen" / "face_enhancement.py").exists())
    check("restricted model absent", not (source / "gpen" / "face_model").exists())
    check("cleared retinaface retained", (source / "gpen" / "retinaface" / "retinaface_detection.py").is_file())
    inv = dependencies.inventory(tree)
    readiness = inv["readiness"]
    check("python restoration implementation state", readiness.get("restoration_implementation_present") is False,
          json.dumps(readiness, sort_keys=True))
    check("python restoration unavailable", readiness.get("restoration") is False, json.dumps(readiness, sort_keys=True))
    if readiness.get("core_visual") is True:
        check("python degraded visual composite open", readiness.get("visual") is True,
              json.dumps(readiness, sort_keys=True))
        check("python degraded mode offered with core", readiness.get("visual_degraded") is True,
              json.dumps(readiness, sort_keys=True))
    else:
        check("python visual composite closed", readiness.get("visual") is False, json.dumps(readiness, sort_keys=True))
        check("python degraded mode not offered without core", readiness.get("visual_degraded") is False,
              json.dumps(readiness, sort_keys=True))
    check("python full visual mode not claimed", readiness.get("visual_full") is False,
          json.dumps(readiness, sort_keys=True))

    import heartlink
    events = []
    bridge = heartlink.Bridge.__new__(heartlink.Bridge)
    bridge.probe = True
    bridge.avatar_generation = 0
    bridge.event = lambda kind, revision, payload: events.append(payload)
    bridge.commands = SimpleNamespace()
    bridge.black = lambda *unused_args, **unused_kwargs: None
    old_torch = sys.modules.get("torch")
    fake_torch = SimpleNamespace(cuda=SimpleNamespace(
        is_available=lambda: True,
        get_device_name=lambda index: "Degraded Test CUDA"))
    sys.modules["torch"] = fake_torch
    try:
        opt = SimpleNamespace(use_gpu=True, gpen_type=None, face_enhancer=None,
                              gpen_route="crop_native", gpen_strength=.7)
        bridge.models_ready(opt)
        check("worker reports degraded SimSwap readiness", events and
              events[-1].get("restoration_degraded") is True and
              events[-1].get("restoration_provider") == "none", repr(events[-1] if events else None))
        events.clear()
        opt.gpen_type = "gpen_256"
        try:
            bridge.models_ready(opt)
        except RuntimeError as error:
            check("configured provider still fails closed", "restoration provider" in str(error), str(error))
        else:
            check("configured provider still fails closed", False, "models_ready accepted a missing configured provider")
        fake_torch.cuda.is_available = lambda: False
        opt.gpen_type = None
        try:
            bridge.models_ready(opt)
        except RuntimeError as error:
            check("CUDA remains required in degraded mode", "CUDA" in str(error), str(error))
        else:
            check("CUDA remains required in degraded mode", False, "models_ready accepted no CUDA")
    finally:
        if old_torch is None:
            sys.modules.pop("torch", None)
        else:
            sys.modules["torch"] = old_torch

    gui = {"skipped": bool(args.skip_gui)}
    if not args.skip_gui:
        check("gui executable", exe.is_file(), str(exe))
        check("bundled python", py.is_file(), str(py))
        with tempfile.TemporaryDirectory(prefix="fluxform-core-degradation-") as td:
            result = Path(td) / "test.json"
            proc = subprocess.run([str(exe), "--test", str(py), str(source), str(result)],
                                  stdout=subprocess.PIPE, stderr=subprocess.STDOUT, timeout=45)
            body = result.read_text(encoding="utf-8", errors="replace") if result.is_file() else ""
            combined = body + "\n" + proc.stdout.decode("utf-8", "replace")
            gui = {"returncode": proc.returncode, "result_exists": result.is_file(),
                   "excerpt": combined[-1600:]}
            if readiness.get("core_visual") is True:
                check("gui runs degraded transformation", proc.returncode == 0, "rc=%r" % proc.returncode)
                check("gui reports degraded transform result", '"result": "passed"' in combined,
                      combined[-500:])
            else:
                check("gui refuses transformation", proc.returncode != 0, "rc=%r" % proc.returncode)
                check("gui does not misidentify swap core", "core visual swap checkpoints missing" in combined,
                      combined[-500:])

    report = {"schema_version": 1, "status": "passed", "tree": str(tree),
              "readiness": readiness, "checks": checks, "gui": gui}
    if args.json:
        args.json.parent.mkdir(parents=True, exist_ok=True)
        args.json.write_text(json.dumps(report, indent=1) + "\n", encoding="utf-8")
    print("core degradation validation passed: public-core readiness and restoration boundaries are honest")
    return 0


if __name__ == "__main__":
    sys.exit(main())
