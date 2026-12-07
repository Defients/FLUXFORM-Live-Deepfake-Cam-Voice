"""Rewrite a zip while replacing a small set of payload entries.

Used only for controlled candidate repair when a packaging omission is found.
The result is a new archive rather than duplicate zip entries; all unaffected
bytes are copied from the prior archive, never from post-validation mutable state.
"""
import argparse
import hashlib
import os
import zipfile
from pathlib import Path


def sha256(path):
    h = hashlib.sha256()
    with open(str(path), "rb") as handle:
        for block in iter(lambda: handle.read(1 << 20), b""):
            h.update(block)
    return h.hexdigest()


def main():
    parser = argparse.ArgumentParser(description=__doc__)
    parser.add_argument("--zip", required=True, type=Path)
    parser.add_argument("--replace", action="append", default=[],
                        help="archive-entry=local-file replacement; may repeat")
    args = parser.parse_args()
    zip_path = args.zip.resolve()
    replacements = {}
    for item in args.replace:
        entry, local = item.split("=", 1)
        replacements[entry.replace("\\", "/")] = Path(local).resolve()
    temporary = zip_path.with_suffix(".rewrite-tmp")
    if temporary.exists():
        temporary.unlink()
    with zipfile.ZipFile(str(zip_path), "r") as source, zipfile.ZipFile(
            str(temporary), "w", zipfile.ZIP_DEFLATED, compresslevel=6, allowZip64=True) as target:
        written = set()
        for info in source.infolist():
            name = info.filename.replace("\\", "/")
            if name in written or name in replacements:
                continue
            target.writestr(info, source.read(info))
            written.add(name)
        for name, local in sorted(replacements.items()):
            target.write(str(local), name)
    os.replace(str(temporary), str(zip_path))
    print(zip_path, zip_path.stat().st_size, sha256(zip_path))


if __name__ == "__main__":
    main()
