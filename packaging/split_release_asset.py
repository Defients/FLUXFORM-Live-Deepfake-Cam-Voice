"""Split a release archive into GitHub-sized binary parts with a verifiable manifest."""
import argparse
import hashlib
import json
from datetime import datetime, timezone
from pathlib import Path

GITHUB_ASSET_LIMIT = 2 * 1024 * 1024 * 1024
DEFAULT_PART_BYTES = 1900 * 1000 * 1000


def sha256(path):
    h = hashlib.sha256()
    with open(str(path), "rb") as handle:
        for block in iter(lambda: handle.read(1 << 20), b""):
            h.update(block)
    return h.hexdigest()


def utcnow():
    return datetime.now(timezone.utc).strftime("%Y-%m-%dT%H:%M:%SZ")


def split_asset(source, output_dir=None, part_bytes=DEFAULT_PART_BYTES):
    source = Path(source).resolve()
    output_dir = Path(output_dir).resolve() if output_dir else source.parent
    if part_bytes <= 0 or part_bytes >= GITHUB_ASSET_LIMIT:
        raise ValueError("part size must be positive and below the 2 GiB GitHub asset limit")
    output_dir.mkdir(parents=True, exist_ok=True)
    stem = source.name
    for old in output_dir.glob(stem + ".part*"):
        if old.is_file():
            old.unlink()
    parts = []
    index = 1
    with open(str(source), "rb") as src:
        while True:
            chunk = src.read(part_bytes)
            if not chunk:
                break
            name = "%s.part%03d" % (stem, index)
            path = output_dir / name
            with open(str(path), "wb") as dst:
                dst.write(chunk)
            parts.append({"name": name, "bytes": path.stat().st_size, "sha256": sha256(path)})
            index += 1
    manifest = {
        "schema_version": 1,
        "kind": "fluxform-split-release-asset",
        "created_utc": utcnow(),
        "archive": {"name": source.name, "bytes": source.stat().st_size, "sha256": sha256(source)},
        "github_asset_limit_bytes": GITHUB_ASSET_LIMIT,
        "part_bytes": part_bytes,
        "parts": parts,
        "assembly": {
            "windows_command": "cmd /c copy /b " + "+".join(part["name"] for part in parts) + " " + source.name,
            "verify_with": "py packaging/assemble_release_asset.py --manifest " + stem + ".parts.json --output " + source.name,
        },
    }
    manifest_path = output_dir / (stem + ".parts.json")
    manifest_path.write_text(json.dumps(manifest, indent=2) + "\n", encoding="utf-8")
    return manifest, manifest_path


def main():
    parser = argparse.ArgumentParser(description=__doc__)
    parser.add_argument("source", type=Path)
    parser.add_argument("--output-dir", type=Path, default=None)
    parser.add_argument("--part-bytes", type=int, default=DEFAULT_PART_BYTES)
    args = parser.parse_args()
    manifest, path = split_asset(args.source, args.output_dir, args.part_bytes)
    print(json.dumps({"manifest": str(path), "parts": len(manifest["parts"]),
                      "largest_part": max(p["bytes"] for p in manifest["parts"])}, indent=1))
    return 0


if __name__ == "__main__":
    raise SystemExit(main())
