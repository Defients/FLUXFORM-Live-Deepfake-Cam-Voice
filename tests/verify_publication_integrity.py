"""Verify pinned-file integrity and restoration rights boundary in a publication export."""
import argparse
import hashlib
import json
from pathlib import Path
import sys


def sha256(path):
    return hashlib.sha256(Path(path).read_bytes()).hexdigest()


def main():
    parser = argparse.ArgumentParser()
    parser.add_argument("export", type=Path)
    parser.add_argument("--json", type=Path, default=None)
    args = parser.parse_args()
    export = args.export.resolve()
    errors = []
    checks = {"baseline_files": 0, "overlay_files": 0, "retinaface_files": 0,
              "restricted_entries": 0, "restricted_absent": 0}

    def fail(message):
        errors.append(message)

    rc3 = export / "vendor" / "fluxrefine" / "rc3"
    dot_root = export / "vendor" / "dot"
    for name in ("source_hashes.json", "update_hashes.json", "restricted_gpen_hashes.json"):
        if not (rc3 / name).is_file():
            fail("missing RC3 manifest: " + name)
    if errors:
        raise SystemExit("publication integrity failed:\n" + "\n".join(errors))
    baseline = json.loads((rc3 / "source_hashes.json").read_text(encoding="utf-8"))
    overlay = json.loads((rc3 / "update_hashes.json").read_text(encoding="utf-8"))
    restricted = json.loads((rc3 / "restricted_gpen_hashes.json").read_text(encoding="utf-8"))
    checks["restricted_entries"] = len(restricted)

    omitted = {"run_omnitrix.bat"}
    for rel in sorted(omitted):
        if (dot_root / rel).exists():
            fail("development-only launcher staged despite machine-local path residue: " + rel)
    for rel, digest in sorted(baseline.items()):
        if rel in omitted:
            continue
        path = dot_root / rel
        if not path.is_file():
            fail("public baseline file missing: " + rel)
        elif sha256(path) != digest:
            fail("public baseline hash mismatch: " + rel)
        else:
            checks["baseline_files"] += 1
            if rel.startswith("src/dot/gpen/retinaface/"):
                checks["retinaface_files"] += 1
    for rel, digest in sorted(overlay.items()):
        path = rc3 / "updates" / rel
        if not path.is_file():
            fail("overlay file missing: " + rel)
        elif sha256(path) != digest:
            fail("overlay hash mismatch: " + rel)
        else:
            checks["overlay_files"] += 1
    for rel in sorted(restricted):
        if (dot_root / rel).exists():
            fail("restricted GPEN restoration file staged: " + rel)
        else:
            checks["restricted_absent"] += 1

    gpen = dot_root / "src" / "dot" / "gpen"
    if gpen.exists():
        for path in gpen.rglob("*"):
            if path.is_file() and "retinaface" not in path.relative_to(gpen).parts:
                fail("non-retinaface file beneath gpen staged: " + path.relative_to(export).as_posix())
    if not (gpen / "retinaface" / "retinaface_detection.py").is_file():
        fail("cleared retinaface implementation missing")
    attrs = export / ".gitattributes"
    if not attrs.is_file():
        fail(".gitattributes missing")
    else:
        text = attrs.read_text(encoding="utf-8")
        for needle in ("vendor/**", "voxtrix/**", "-text"):
            if needle not in text:
                fail(".gitattributes missing " + needle)
    if checks["retinaface_files"] == 0:
        fail("source manifest contains no retinaface implementation entries")
    if errors:
        raise SystemExit("publication integrity failed:\n" + "\n".join(errors))
    result = {"status": "passed", "export": str(export), "checks": checks}
    if args.json:
        args.json.parent.mkdir(parents=True, exist_ok=True)
        args.json.write_text(json.dumps(result, indent=1) + "\n", encoding="utf-8")
    print("publication integrity validation passed:", json.dumps(checks, sort_keys=True))
    return 0


if __name__ == "__main__":
    sys.exit(main())
