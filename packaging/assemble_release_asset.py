"""Assemble and verify a split FLUXFORM release archive."""
import argparse
import hashlib
import json
import os
from pathlib import Path


def sha256(path):
    h = hashlib.sha256()
    with open(str(path), "rb") as handle:
        for block in iter(lambda: handle.read(1 << 20), b""):
            h.update(block)
    return h.hexdigest()


def assemble(manifest_path, output=None):
    manifest_path = Path(manifest_path).resolve()
    manifest = json.loads(manifest_path.read_text(encoding="utf-8"))
    if manifest.get("kind") != "fluxform-split-release-asset":
        raise ValueError("not a FLUXFORM split-asset manifest")
    expected = manifest["archive"]
    output = Path(output).resolve() if output else manifest_path.parent / expected["name"]
    parts = []
    for part in manifest["parts"]:
        path = manifest_path.parent / part["name"]
        if not path.is_file():
            raise FileNotFoundError("missing release asset part: " + part["name"])
        if path.stat().st_size != part["bytes"] or sha256(path) != part["sha256"]:
            raise ValueError("release asset part hash mismatch: " + part["name"])
        parts.append(path)
    temporary = output.with_suffix(output.suffix + ".assemble-tmp")
    if temporary.exists():
        temporary.unlink()
    with open(str(temporary), "wb") as dst:
        for path in parts:
            with open(str(path), "rb") as src:
                while True:
                    block = src.read(1 << 20)
                    if not block:
                        break
                    dst.write(block)
    if temporary.stat().st_size != expected["bytes"] or sha256(temporary) != expected["sha256"]:
        temporary.unlink()
        raise ValueError("assembled archive hash mismatch")
    os.replace(str(temporary), str(output))
    return {"output": str(output), "sha256": expected["sha256"], "bytes": expected["bytes"], "parts": len(parts)}


def main():
    parser = argparse.ArgumentParser(description=__doc__)
    parser.add_argument("--manifest", required=True, type=Path)
    parser.add_argument("--output", type=Path, default=None)
    args = parser.parse_args()
    print(json.dumps(assemble(args.manifest, args.output), indent=1))
    return 0


if __name__ == "__main__":
    raise SystemExit(main())
