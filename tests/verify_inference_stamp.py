"""Regression checks for artifact-bound inference startup evidence.

The inference stamp is a convenience proof that a full model startup probe has
already run.  It must describe the mutable executable/runtime/engine payload,
not merely an immutable build label.  These checks use a tiny synthetic tree;
no inference dependencies or checkpoints are required.
"""
import hashlib
import json
import shutil
import sys
import tempfile
from pathlib import Path

HERE = Path(__file__).resolve().parent
ROOT = HERE.parent
sys.path.insert(0, str(ROOT / "engine"))

import portable_runtime

results = []


def check(name, condition, detail=""):
    results.append((name, bool(condition)))
    print(("PASS " if condition else "FAIL ") + name + (" " + detail if detail and not condition else ""))


def sha256(path):
    digest = hashlib.sha256()
    with open(str(path), "rb") as stream:
        for block in iter(lambda: stream.read(1024 * 1024), b""):
            digest.update(block)
    return digest.hexdigest()


def write(path, data):
    path.parent.mkdir(parents=True, exist_ok=True)
    path.write_bytes(data)


def make_tree():
    temp = Path(tempfile.mkdtemp(prefix="fluxform-stamp-test-"))
    tree = temp / "tree"
    payload = {
        "FLUXFORM.exe": b"gui executable v1",
        "runtime/python.exe": b"embedded python",
        "engine/portal_worker.py": b"worker v1\n",
        "engine/heartlink.py": b"heartlink v1\n",
        "engine/portable_runtime.py": b"runtime v1\n",
        "engine/registry.py": b"registry v1\n",
        "engine/shm_transport.py": b"shm v1\n",
        "engine/parameter_registry.json": b"{\"parameters\":[]}\n",
        "engine/portable-build.json": b"{\"build_id\":\"test-build\"}\n",
        "engine/__pycache__/heartlink.cpython-38.pyc": b"cache bytes",
    }
    for rel, data in payload.items():
        write(tree / rel, data)
    rows = []
    for rel, data in sorted(payload.items()):
        rows.append({"path": rel, "size": len(data), "sha256": sha256(tree / rel)})
    manifest = {"schema_version": 1, "files": rows}
    write(tree / "engine" / "file-manifest.json", json.dumps(manifest).encode("utf-8"))
    return temp, tree


def write_stamp(tree, build_id="test-build", schema=2, artifact=True):
    stamp = {
        "schema_version": schema,
        "build_id": build_id,
        "validated_utc": "2026-12-06T00:00:00Z",
    }
    if artifact:
        stamp["artifact"] = {
            "tree": str(tree),
            "file_manifest_sha256": sha256(tree / "engine" / "file-manifest.json"),
        }
    target = tree / "diagnostics" / "inference-healthy.json"
    target.parent.mkdir(parents=True, exist_ok=True)
    target.write_text(json.dumps(stamp), encoding="utf-8")


def required(tree, build_id="test-build"):
    return portable_runtime.inference_probe_required(tree, {"build_id": build_id})


def scenario(name, mutate, expect, build_id="test-build", schema=2, artifact=True):
    temp, tree = make_tree()
    try:
        write_stamp(tree, build_id=build_id, schema=schema, artifact=artifact)
        if mutate is not None:
            mutate(tree)
        check(name, required(tree) is expect,
              "expected " + str(expect) + " got " + str(required(tree)))
    finally:
        shutil.rmtree(str(temp), ignore_errors=True)


def main():
    scenario("valid artifact-bound stamp waives probe", None, False)
    scenario("packaged legacy build-only stamp requires probe", None, True, schema=1, artifact=False)
    scenario("wrong build id requires probe", None, True, build_id="other-build")
    scenario("missing artifact binding requires probe", None, True, artifact=False)
    scenario("GUI replacement requires probe",
             lambda tree: write(tree / "FLUXFORM.exe", b"replacement executable"), True)
    scenario("engine payload replacement requires probe",
             lambda tree: write(tree / "engine" / "heartlink.py", b"heartlink replacement\n"), True)
    scenario("runtime replacement requires probe",
             lambda tree: write(tree / "runtime" / "python.exe", b"replacement python"), True)
    scenario("file-manifest replacement requires probe",
             lambda tree: write(tree / "engine" / "file-manifest.json", b"{\"schema_version\":1,\"files\":[]}"), True)
    scenario("deleted engine payload requires probe",
             lambda tree: (tree / "engine" / "portal_worker.py").unlink(), True)

    for schema in (1, 2):
        temp = Path(tempfile.mkdtemp(prefix="fluxform-dev-stamp-test-"))
        tree = temp / "tree"
        try:
            write_stamp(tree, schema=schema, artifact=False)
            check("development schema v{} stamp remains lightweight".format(schema),
                  required(tree) is False)
        finally:
            shutil.rmtree(str(temp), ignore_errors=True)

    rows = portable_runtime.inference_manifest_rows(
        ROOT / "tests" / "generated" / "nonexistent-file-manifest.json")
    check("missing manifest parses as invalid", rows is None)

    builder = (ROOT / "packaging" / "build_portable.py").read_text(encoding="utf-8")
    check("release builder strips inherited diagnostics before rebuilding the folder",
          "'settings','diagnostics'" in builder or "'settings', 'diagnostics'" in builder or
          "'settings','diagnostics'" in builder.replace(" ", ""))

    failed = [name for name, ok in results if not ok]
    print("\n{} checks, {} failed".format(len(results), len(failed)))
    return 2 if failed else 0


if __name__ == "__main__":
    sys.exit(main())
