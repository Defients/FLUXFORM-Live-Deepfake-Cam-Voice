"""Forge the complete single-archive FLUXFORM bundle (portable base + VOXTRIX addon).

Merges the two validated release payloads into one zip that extracts to a
single FLUXFORM/ tree which runs without any assembly step. The VOXTRIX addon
supplies the full voice payload under FLUXFORM/voxtrix/; the USER_ACQUIRED
rmvpe weight stays excluded by release boundary (GET-VOXTRIX-MODELS.cmd fetches
and verifies it on first use).
"""
import argparse
import hashlib
import json
import os
import zipfile
from pathlib import Path

CHUNK = 1 << 22

QUICKSTART = """FLUXFORM v{version} - complete bundle
=================================

1. Extract this archive (right-click -> Extract All, or any zip tool).
2. Open FLUXFORM\\FLUXFORM.exe.

Everything is already in place: engine, runtime, vendor payloads and the
full VOXTRIX voice runtime under FLUXFORM\\voxtrix\\.

Optional voice model weight: the RMVPE pitch model is user-acquired.
Run FLUXFORM\\voxtrix\\GET-VOXTRIX-MODELS.cmd once to fetch and verify it
(only needed for voice conversion).
"""


def sha256(path):
    h = hashlib.sha256()
    with open(str(path), "rb") as handle:
        for block in iter(lambda: handle.read(CHUNK), b""):
            h.update(block)
    return h.hexdigest()


def copy_entry(zin, info, zout):
    zi = zipfile.ZipInfo(info.filename, date_time=info.date_time)
    zi.compress_type = info.compress_type
    zi.comment = info.comment
    zi.extra = info.extra
    zi.internal_attr = info.internal_attr
    zi.external_attr = info.external_attr
    zi.create_system = info.create_system
    if info.is_dir():
        zout.writestr(zi, b"")
        return
    with zin.open(info, "r") as src, zout.open(zi, "w") as dst:
        for block in iter(lambda: src.read(CHUNK), b""):
            dst.write(block)


def build(portable_zip, addon_zip, output, extras):
    portable_zip = Path(portable_zip).resolve()
    addon_zip = Path(addon_zip).resolve()
    output = Path(output).resolve()
    output.parent.mkdir(parents=True, exist_ok=True)
    temporary = output.with_suffix(output.suffix + ".bundle-tmp")
    if temporary.exists():
        temporary.unlink()

    written = set()
    count = 0
    try:
        with zipfile.ZipFile(str(temporary), "w", zipfile.ZIP_DEFLATED, allowZip64=True) as zout:
            for name, data in extras:
                zout.writestr(name, data)
                written.add(name)
            for source in (portable_zip, addon_zip):
                with zipfile.ZipFile(str(source), "r") as zin:
                    for info in zin.infolist():
                        if info.filename in written:
                            raise ValueError("duplicate bundle entry: " + info.filename)
                        copy_entry(zin, info, zout)
                        written.add(info.filename)
                        count += 1
                        if count % 5000 == 0:
                            print(f"  ...{count} entries", flush=True)

        report = {"output": str(output), "entries": len(written)}
        report["bytes"] = temporary.stat().st_size
        report["sha256"] = sha256(temporary)

        with zipfile.ZipFile(str(temporary), "r") as check:
            names = set(check.namelist())
            required = [
                "FLUXFORM/FLUXFORM.exe",
                "FLUXFORM/voxtrix/host/voxtrix-host.exe",
                "FLUXFORM/voxtrix/GET-VOXTRIX-MODELS.cmd",
            ]
            for req in required:
                if req not in names:
                    raise ValueError("bundle missing required entry: " + req)
            bad = [
                n
                for n in names
                if n.endswith("rmvpe.pt")
                or ("vendor/fluxrefine/rc3/updates/" in n and "__pycache__" in n)
            ]
            if bad:
                raise ValueError("bundle contains excluded residue: " + bad[0])

        os.replace(str(temporary), str(output))
        return report
    except BaseException:
        if temporary.exists():
            temporary.unlink()
        raise


def main():
    parser = argparse.ArgumentParser(description=__doc__)
    parser.add_argument("--portable", required=True, type=Path)
    parser.add_argument("--addon", required=True, type=Path)
    parser.add_argument("--output", required=True, type=Path)
    parser.add_argument("--version", default="1.0.5")
    parser.add_argument("--release-notes", type=Path, default=None)
    parser.add_argument("--sha256sums", type=Path, default=None)
    args = parser.parse_args()

    extras = [("READ-ME-FIRST.txt", QUICKSTART.format(version=args.version))]
    if args.release_notes:
        extras.append((args.release_notes.name, args.release_notes.read_bytes()))
    if args.sha256sums:
        extras.append((args.sha256sums.name, args.sha256sums.read_bytes()))

    report = build(args.portable, args.addon, args.output, extras)
    sidecar = Path(report["output"]).with_suffix(".zip.bundle.json")
    sidecar.write_text(json.dumps(report, indent=1) + "\n", encoding="utf-8")
    print(json.dumps(report, indent=1))
    return 0


if __name__ == "__main__":
    raise SystemExit(main())
