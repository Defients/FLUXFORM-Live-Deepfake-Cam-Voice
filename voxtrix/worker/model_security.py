"""Untrusted RVC model/index preflight validation for VOXTRIX.

This module deliberately performs a restricted torch load before any RVC code is
allowed to instantiate a model. It is a risk-reduction boundary, not a complete
pickle sandbox. Files that cannot be represented by ordinary tensors and primitive
RVC metadata are rejected; there is no automatic unsafe retry.
"""
from __future__ import annotations

import argparse
import json
import math
import os
from pathlib import Path
from typing import Any

MAX_CHECKPOINT_BYTES = 768 * 1024 * 1024
MAX_INDEX_BYTES = 1024 * 1024 * 1024
MAX_TENSOR_ELEMENTS = 250_000_000
MAX_METADATA_BYTES = 8 * 1024 * 1024


class ModelSecurityError(ValueError):
    pass


def _canonical(path: str | os.PathLike[str], label: str) -> Path:
    try:
        p = Path(path).expanduser().resolve(strict=True)
    except Exception as exc:
        raise ModelSecurityError(f"{label} does not exist or cannot be resolved: {path}") from exc
    if not p.is_file():
        raise ModelSecurityError(f"{label} is not a regular file: {p}")
    if "\x00" in str(p):
        raise ModelSecurityError(f"{label} contains an invalid NUL byte")
    return p


def _primitive(value: Any, depth: int = 0) -> bool:
    if depth > 12:
        return False
    if value is None or isinstance(value, (str, int, float, bool)):
        return isinstance(value, str) and len(value) <= 4096 or not isinstance(value, str)
    if isinstance(value, (list, tuple)):
        return len(value) <= 4096 and all(_primitive(v, depth + 1) for v in value)
    if isinstance(value, dict):
        return len(value) <= 4096 and all(
            isinstance(k, str) and len(k) <= 256 and _primitive(v, depth + 1)
            for k, v in value.items()
        )
    return False


def inspect_checkpoint(path: str | os.PathLike[str]) -> dict[str, Any]:
    """Inspect an RVC checkpoint using restricted deserialization.

    Expected RVC documents are dictionaries containing at least `config` and
    `weight`, with `weight` mapping strings to finite tensors. `version` must be
    v1/v2 when present and `f0` must be boolean-like when present.
    """
    p = _canonical(path, "checkpoint")
    size = p.stat().st_size
    if size <= 0 or size > MAX_CHECKPOINT_BYTES:
        raise ModelSecurityError(f"checkpoint size {size} bytes is outside the supported limit")
    try:
        import torch
    except Exception as exc:
        raise ModelSecurityError("PyTorch is unavailable in the isolated inference runtime") from exc
    try:
        doc = torch.load(str(p), map_location="cpu", weights_only=True)
    except Exception as exc:
        raise ModelSecurityError(
            "checkpoint rejected: restricted weights_only loading failed; unsafe pickle fallback is not permitted"
        ) from exc
    if not isinstance(doc, dict):
        raise ModelSecurityError("checkpoint root must be a dictionary")
    if "config" not in doc or "weight" not in doc:
        raise ModelSecurityError("checkpoint lacks required RVC config/weight members")
    if not _primitive(doc.get("config")):
        raise ModelSecurityError("checkpoint config contains unsupported non-primitive metadata")
    version = doc.get("version", "v1")
    if version not in ("v1", "v2"):
        raise ModelSecurityError(f"unsupported RVC architecture version: {version!r}")
    f0 = doc.get("f0", 1)
    if f0 not in (0, 1, False, True):
        raise ModelSecurityError("checkpoint f0 flag must be 0/1 or boolean")
    weight = doc["weight"]
    if not isinstance(weight, dict) or not weight:
        raise ModelSecurityError("checkpoint weight member must be a non-empty tensor dictionary")
    total = 0
    tensors = 0
    for name, tensor in weight.items():
        if not isinstance(name, str) or not name or len(name) > 512:
            raise ModelSecurityError("checkpoint contains an invalid tensor name")
        if not torch.is_tensor(tensor):
            raise ModelSecurityError(f"checkpoint member {name!r} is not a tensor")
        if not tensor.is_floating_point() and not tensor.dtype in (torch.int8, torch.int16, torch.int32, torch.int64, torch.uint8):
            raise ModelSecurityError(f"checkpoint tensor {name!r} uses unsupported dtype {tensor.dtype}")
        n = int(tensor.numel())
        total += n
        tensors += 1
        if n < 0 or total > MAX_TENSOR_ELEMENTS:
            raise ModelSecurityError("checkpoint tensor allocation exceeds the supported limit")
        if tensor.is_floating_point() and n and not bool(torch.isfinite(tensor).all()):
            raise ModelSecurityError(f"checkpoint tensor {name!r} contains NaN or infinity")
    emb = weight.get("emb_g.weight")
    if emb is None or emb.dim() != 2:
        raise ModelSecurityError("checkpoint lacks a valid emb_g.weight speaker embedding")
    config = doc.get("config")
    if not isinstance(config, (list, tuple)) or len(config) < 3:
        raise ModelSecurityError("checkpoint config has an unexpected shape")
    sample_rate = config[-1] if config else None
    if sample_rate not in (32000, 40000, 48000):
        raise ModelSecurityError(f"unsupported RVC model sample rate: {sample_rate!r}")
    return {
        "path": str(p),
        "bytes": size,
        "version": version,
        "f0": bool(f0),
        "sample_rate": int(sample_rate),
        "speakers": int(emb.shape[0]),
        "embedding_channels": int(emb.shape[1]),
        "tensor_count": tensors,
        "tensor_elements": total,
        "status": "accepted-restricted",
    }


def inspect_index(path: str | os.PathLike[str] | None) -> dict[str, Any] | None:
    if path in (None, ""):
        return None
    p = _canonical(path, "retrieval index")
    size = p.stat().st_size
    if size <= 0 or size > MAX_INDEX_BYTES:
        raise ModelSecurityError(f"retrieval index size {size} bytes is outside the supported limit")
    if p.suffix.lower() != ".index":
        raise ModelSecurityError("retrieval index must use the .index extension")
    # Faiss parsing is native code and therefore belongs inside the isolated worker.
    # This preflight intentionally checks only bounded file properties.
    return {"path": str(p), "bytes": size, "status": "accepted-unparsed-native"}


def main() -> int:
    parser = argparse.ArgumentParser()
    parser.add_argument("checkpoint")
    parser.add_argument("index", nargs="?")
    parser.add_argument("--json")
    args = parser.parse_args()
    try:
        report = {
            "checkpoint": inspect_checkpoint(args.checkpoint),
            "index": inspect_index(args.index),
        }
    except ModelSecurityError as exc:
        report = {"error": str(exc), "status": "rejected"}
        text = json.dumps(report, indent=2)
        if args.json:
            Path(args.json).write_text(text, encoding="utf-8")
        print(text)
        return 1
    text = json.dumps(report, indent=2)
    if args.json:
        Path(args.json).write_text(text, encoding="utf-8")
    print(text)
    return 0


if __name__ == "__main__":
    raise SystemExit(main())
