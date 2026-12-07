"""Validate the FLUX//CONTINUUM restoration source boundary.

This is an integration test for the architectural contract, not a model quality
test. It proves that the public/core module graph can be imported without the
permission-restricted GPEN implementation and that absence produces an explicit
provider error rather than a static import failure.
"""
import argparse
import importlib
import json
from pathlib import Path
import sys
import tempfile

HERE = Path(__file__).resolve().parent
ROOT = HERE.parent
if str(ROOT / "engine") not in sys.path:
    sys.path.insert(0, str(ROOT / "engine"))

import heartlink


def main():
    parser = argparse.ArgumentParser()
    parser.add_argument("--source", type=Path, default=ROOT / "vendor" / "dot" / "src" / "dot")
    parser.add_argument("--rc3", type=Path, default=ROOT / "vendor" / "fluxrefine" / "rc3")
    parser.add_argument("--json", type=Path, default=None)
    args = parser.parse_args()

    source = args.source.resolve()
    rc3 = args.rc3.resolve()
    dot_root = source.parent.parent
    restricted_present = ((dot_root / "src" / "dot" / "gpen" / "face_enhancement.py").is_file() or
        (dot_root / "src" / "dot" / "gpen" / "face_model").is_dir())
    result = {"restricted_source_present": restricted_present, "checks": []}

    def check(name, ok, detail=""):
        result["checks"].append({"name": name, "ok": bool(ok), "detail": detail})
        if not ok:
            raise SystemExit("restoration boundary check failed: " + name + " " + detail)

    with tempfile.TemporaryDirectory(prefix="fluxform-restoration-boundary-") as td:
        work = Path(td)
        heartlink.stage(source, rc3, work)
        check("hash-pinned staging", True)
        sys.path.insert(0, str(work))
        before = sorted(name for name in sys.modules if name.startswith("dot.gpen"))
        importlib.import_module("dot.commons.model_option")
        after = sorted(name for name in sys.modules if name.startswith("dot.gpen"))
        check("model option import", True)
        check("no static GPEN import", before == after == [], "before=%r after=%r" % (before, after))
        restoration = importlib.import_module("dot.restoration")
        check("provider boundary import", hasattr(restoration, "load_restoration_provider"))
        if not restricted_present:
            try:
                restoration.load_restoration_provider("gpen_256", use_gpu=False)
            except restoration.RestorationUnavailable as exc:
                message = str(exc)
                check("absent provider error", "permission-restricted" in message and "public core" in message, message)
            else:
                check("absent provider error", False, "provider unexpectedly constructed")
            retina = work / "dot" / "gpen" / "retinaface" / "retinaface_detection.py"
            check("cleared retinaface retained", retina.is_file())
            importlib.import_module("dot.gpen.retinaface.retinaface_detection")
            check("cleared retinaface import", True)
        else:
            check("restricted implementation preserved", (work / "dot" / "gpen" / "face_enhancement.py").is_file())

    result["status"] = "passed"
    if args.json:
        args.json.parent.mkdir(parents=True, exist_ok=True)
        args.json.write_text(json.dumps(result, indent=1) + "\n", encoding="utf-8")
    print("restoration boundary validation passed (restricted source %s)" %
          ("present" if restricted_present else "absent"))
    return 0


if __name__ == "__main__":
    sys.exit(main())
