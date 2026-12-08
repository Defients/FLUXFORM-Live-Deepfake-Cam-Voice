"""Pinned first-party helper for user-initiated VOXTRIX model downloads."""
from __future__ import annotations

import argparse
import hashlib
import json
import os
import shutil
import tempfile
import ssl
import urllib.request
from pathlib import Path

RMVPE_SHA256 = "6d62215f4306e3ca278246188607209f09af3dc77ed4232efdd069798c4ec193"
RMVPE_BYTES = 181_184_272
# Immutable revision linked by the RVC-Project model repository/documentation.
RMVPE_URL = (
    "https://huggingface.co/lj1995/VoiceConversionWebUI/resolve/"
    "59fba2c8198440c5efa520db869023ca8b12a815/rmvpe.pt"
)
RMVPE_REL = Path("rmvpe") / "rmvpe.pt"


def _ssl_context():
    try:
        import certifi
    except ImportError:
        return None
    return ssl.create_default_context(cafile=certifi.where())


def _hash_file(path: Path) -> tuple[str, int]:
    digest = hashlib.sha256()
    total = 0
    with path.open("rb") as handle:
        while True:
            block = handle.read(1024 * 1024)
            if not block:
                break
            total += len(block)
            digest.update(block)
    return digest.hexdigest(), total


def _download(url: str, target: Path, expected_sha256: str, expected_bytes: int) -> dict:
    target.parent.mkdir(parents=True, exist_ok=True)
    fd, temp_name = tempfile.mkstemp(prefix=target.name + ".", suffix=".download", dir=str(target.parent))
    temp = Path(temp_name)
    try:
        with os.fdopen(fd, "wb") as out, urllib.request.urlopen(url, timeout=120, context=_ssl_context()) as response:
            shutil.copyfileobj(response, out, 1024 * 1024)
        sha256, size = _hash_file(temp)
        if size != expected_bytes or sha256.lower() != expected_sha256.lower():
            raise RuntimeError(
                "downloaded asset failed pinned verification "
                f"(bytes={size}, sha256={sha256})"
            )
        os.replace(str(temp), str(target))
    except Exception:
        try:
            temp.unlink()
        except OSError:
            pass
        raise
    return {"path": str(target), "bytes": expected_bytes, "sha256": expected_sha256, "downloaded": True}


def ensure_rmvpe_asset(assets_root: Path, allow_download: bool = False) -> Path:
    """Return the verified RMVPE path, optionally downloading it from upstream."""
    target = Path(assets_root) / RMVPE_REL
    if target.is_file():
        sha256, size = _hash_file(target)
        if size == RMVPE_BYTES and sha256.lower() == RMVPE_SHA256:
            return target
        raise RuntimeError(
            "RMVPE asset exists but does not match the pinned upstream bytes; "
            f"remove or replace {target}"
        )
    if not allow_download:
        raise RuntimeError(
            "RMVPE pitch model is not installed. Run "
            "voxtrix/worker/model_assets.py --download-rmvpe or enable "
            "FLUXFORM_MODEL_DOWNLOADS=1 for an explicit runtime download."
        )
    _download(RMVPE_URL, target, RMVPE_SHA256, RMVPE_BYTES)
    return target


def main() -> int:
    parser = argparse.ArgumentParser(description=__doc__)
    parser.add_argument("--assets-root", type=Path,
                        default=Path(__file__).resolve().parent / "rvc_core" / "assets")
    parser.add_argument("--download-rmvpe", action="store_true",
                        help="download the pinned RMVPE model from the RVC upstream mirror")
    parser.add_argument("--json", type=Path)
    args = parser.parse_args()
    try:
        path = ensure_rmvpe_asset(args.assets_root.resolve(), args.download_rmvpe)
        sha256, size = _hash_file(path)
        result = {"status": "verified", "path": str(path), "bytes": size, "sha256": sha256,
                  "source_url": RMVPE_URL}
        rc = 0
    except Exception as exc:
        result = {"status": "failed", "error": str(exc), "source_url": RMVPE_URL}
        rc = 1
    text = json.dumps(result, indent=2)
    if args.json:
        args.json.write_text(text + "\n", encoding="utf-8")
    print(text)
    return rc


if __name__ == "__main__":
    raise SystemExit(main())
