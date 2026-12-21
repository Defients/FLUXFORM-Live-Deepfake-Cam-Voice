"""Build the optional FLUXFORM Camera virtual-camera add-on payload.

The add-on is intentionally separate from the visual base package.  Its zip uses
the same FLUXFORM/ root so the acquisition engine can lay it beside the core
payload and have the driver binaries and install scripts land in FLUXFORM/vcam
without machine-local references.  Nothing in the payload is active: the driver
registers only through the explicit one-time elevated install step.
"""
import argparse
import datetime
import hashlib
import json
import sys
import zipfile
from pathlib import Path

ROOT = Path(__file__).resolve().parent.parent
ADDON_SCHEMA = 1
ADDON_LAYOUT = "vcam-portable-v1"
ADDON_KIND = "fluxform-vcam-addon"

DLL_BUILD_REL = Path("vcam/native/FluxformVcamSource/x64/Release/FluxformVcamSource.dll")
CTL_BUILD_REL = Path("vcam/native/FluxformVcamCtl/x64/Release/FluxformVcamCtl.exe")

# Shipped layout is flat: FLUXFORM/vcam/native/<binary>.  Install-Vcam.ps1
# resolves the flat layout first and falls back to the deep build layout in
# development trees.
PAYLOAD = [
    (DLL_BUILD_REL, "native/FluxformVcamSource.dll"),
    (CTL_BUILD_REL, "native/FluxformVcamCtl.exe"),
    (Path("vcam/Install-Vcam.ps1"), "Install-Vcam.ps1"),
    (Path("vcam/Uninstall-Vcam.ps1"), "Uninstall-Vcam.ps1"),
]


def utcnow():
    return datetime.datetime.now(datetime.timezone.utc).strftime("%Y-%m-%dT%H:%M:%SZ")


def digest(path):
    h = hashlib.sha256()
    with open(str(path), "rb") as handle:
        for block in iter(lambda: handle.read(1 << 20), b""):
            h.update(block)
    return h.hexdigest()


def fail(message):
    raise ValueError(message)


def main():
    parser = argparse.ArgumentParser(description="Build the FLUXFORM Camera virtual-camera add-on zip")
    parser.add_argument("--dest", required=True, help="output zip path")
    parser.add_argument("--manifest", default="", help="optional manifest JSON output path")
    args = parser.parse_args()

    entries = []
    for source_rel, arcname in PAYLOAD:
        source = ROOT / source_rel
        if not source.is_file():
            fail("payload input missing: " + str(source) +
                 " — build the native projects first (vcam/Build-Vcam.ps1)")
        entries.append((source, "FLUXFORM/vcam/" + arcname))

    dest = Path(args.dest)
    dest.parent.mkdir(parents=True, exist_ok=True)
    if dest.exists():
        dest.unlink()
    with zipfile.ZipFile(str(dest), "w", zipfile.ZIP_DEFLATED) as archive:
        for source, arcname in entries:
            archive.write(str(source), arcname)

    # verify round trip: every entry present, non-empty, correct prefix
    with zipfile.ZipFile(str(dest), "r") as archive:
        names = archive.namelist()
        for _, arcname in entries:
            if arcname not in names:
                fail("assembled archive missing entry: " + arcname)
            if archive.getinfo(arcname).file_size == 0:
                fail("assembled archive entry is empty: " + arcname)
        for name in names:
            if not name.startswith("FLUXFORM/vcam/"):
                fail("archive entry escapes the vcam payload root: " + name)

    record = {
        "kind": ADDON_KIND,
        "schema": ADDON_SCHEMA,
        "layout": ADDON_LAYOUT,
        "built_utc": utcnow(),
        "file": dest.name,
        "bytes": dest.stat().st_size,
        "sha256": digest(dest),
        "entries": len(entries),
    }
    if args.manifest:
        Path(args.manifest).parent.mkdir(parents=True, exist_ok=True)
        Path(args.manifest).write_text(json.dumps(record, indent=2) + chr(10), encoding="utf-8")
    print("vcam add-on assembled: " + str(dest) + " (" + str(record["bytes"]) + " bytes, " +
          str(len(entries)) + " entries)")
    return 0


if __name__ == "__main__":
    sys.exit(main())
