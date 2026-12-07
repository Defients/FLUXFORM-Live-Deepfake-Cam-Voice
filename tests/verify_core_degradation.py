"""Prove honest degradation of a checkpoint-free public-core tree.

The core must not silently transform without its qualified restoration provider.
This harness expects the GUI synthetic-inference smoke to refuse startup and to
name the restoration implementation absence accurately. A nonzero GUI result is
therefore the expected pass condition here, unlike normal full-candidate tests.
"""
import argparse
import json
from pathlib import Path
import subprocess
import sys
import tempfile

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
    check("python visual composite closed", readiness.get("visual") is False, json.dumps(readiness, sort_keys=True))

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
            check("gui refuses transformation", proc.returncode != 0, "rc=%r" % proc.returncode)
            check("gui names implementation absence", "restoration implementation is absent" in combined,
                  combined[-500:])
            check("gui rejects checkpoint-only restoration", "checkpoint import alone cannot enable it" in combined,
                  combined[-500:])
            check("gui does not misidentify swap core", "core visual swap checkpoints missing" in combined,
                  combined[-500:])

    report = {"schema_version": 1, "status": "passed", "tree": str(tree),
              "readiness": readiness, "checks": checks, "gui": gui}
    if args.json:
        args.json.parent.mkdir(parents=True, exist_ok=True)
        args.json.write_text(json.dumps(report, indent=1) + "\n", encoding="utf-8")
    print("core degradation validation passed: restoration absence is explicit and transformation remains fail-closed")
    return 0


if __name__ == "__main__":
    sys.exit(main())
