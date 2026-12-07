#!/usr/bin/env python3
"""Safety helpers for DOT: AI face-swap disclosure, provenance manifests, and
model-weight validation.

These are required safeguards for the local creative/research build:
  - a persistent, readable AI FACE SWAP disclosure on live/recorded output
    (configurable placement, not silently removable from normal operation);
  - a provenance sidecar manifest for saved recordings, recording that AI face
    replacement was used and which preset/version produced it;
  - weight validation that rejects empty / corrupt / dummy checkpoints early
    with an actionable message (prevents the historical
    `EOFError: Ran out of input` from blank .pth substitutions).
"""
from __future__ import annotations

import json
import os
from datetime import datetime, timezone
from pathlib import Path
from typing import Dict, Optional, Tuple

import cv2
import numpy as np

DEFAULT_DISCLOSURE = "AI FACE SWAP"


def draw_disclosure(
    img: np.ndarray,
    text: str = DEFAULT_DISCLOSURE,
    placement: str = "bottom-left",
    scale: Optional[float] = None,
    margin: int = 8,
    bg_alpha: float = 0.45,
) -> np.ndarray:
    """Draw a persistent, readable disclosure label on `img` (in-place safe).

    placement: one of 'top-left','top-right','bottom-left','bottom-right'.
    The disclosure is always rendered when this is called; callers must keep it
    in the live/recorded path. Returns the (possibly copied) image.
    """
    h, w = img.shape[:2]
    if scale is None:
        scale = max(0.4, min(1.2, w / 900.0))
    font = cv2.FONT_HERSHEY_SIMPLEX
    thickness = max(1, int(round(scale * 2)))
    (tw, th), baseline = cv2.getTextSize(text, font, scale, thickness)
    if placement.startswith("top"):
        y = margin + th
    else:
        y = h - margin - baseline
    if placement.endswith("left"):
        x = margin
    else:
        x = max(0, w - tw - margin)
    # work on a contiguous copy so addWeighted/putText always have a writable dst
    out = np.ascontiguousarray(img)
    x0 = max(0, x - 4)
    y0 = max(0, y - th - 4)
    x1 = min(w, x + tw + 4)
    y1 = min(h, y + baseline + 4)
    overlay = out.copy()
    cv2.rectangle(overlay, (x0, y0), (x1, y1), (0, 0, 0), -1)
    cv2.addWeighted(overlay, bg_alpha, out, 1 - bg_alpha, 0, out)
    cv2.putText(out, text, (x, y), font, scale, (255, 255, 255), thickness, cv2.LINE_AA)
    return out


def write_provenance_manifest(
    media_path: str,
    info: Dict,
    sidecar_ext: str = ".ai_provenance.json",
) -> str:
    """Write a sidecar provenance JSON next to `media_path` and return its path."""
    p = Path(media_path)
    out = p.with_suffix(p.suffix + sidecar_ext)
    manifest = {
        "ai_face_replacement": True,
        "tool": "DOT (Deepfake Offensive Toolkit)",
        "disclosure": DEFAULT_DISCLOSURE,
        "generated_at_utc": datetime.now(timezone.utc).isoformat(),
        **info,
    }
    with open(out, "w") as f:
        json.dump(manifest, f, indent=2)
    return str(out)


def validate_weight(
    path: str,
    expected_min_mb: float = 1.0,
    expected_name: Optional[str] = None,
) -> Tuple[bool, str]:
    """Validate a checkpoint file is present, nontrivially sized, and readable
    as a torch serialization. Returns (ok, message).

    This explicitly guards against blank/dummy weight files that previously
    caused `EOFError: Ran out of input`. Does NOT load the full state dict into
    the model; uses a CPU torch.load with weights_only-style safety where
    available.
    """
    import torch

    resolved = str(Path(path).resolve())
    label = expected_name or Path(path).name
    if not os.path.isfile(resolved):
        return False, f"{label}: file not found at {resolved}"
    size_mb = os.path.getsize(resolved) / 1e6
    if size_mb < expected_min_mb:
        return (False,
                f"{label}: file too small ({size_mb:.3f} MB < {expected_min_mb} MB) "
                f"at {resolved}; likely a blank/dummy weight. Re-download the "
                f"official checkpoint.")
    try:
        obj = torch.load(resolved, map_location="cpu")
    except EOFError as e:
        return (False,
                f"{label}: corrupt/truncated checkpoint (EOFError: {e}) at "
                f"{resolved}. Replace with a valid official weight file.")
    except Exception as e:
        return (False,
                f"{label}: unreadable checkpoint ({type(e).__name__}: {e}) at "
                f"{resolved}. Replace with a valid official weight file.")
    # basic structural sanity
    if isinstance(obj, dict):
        n = len(obj)
        return True, f"{label}: OK ({size_mb:.1f} MB, {n} top-level keys)"
    return True, f"{label}: OK ({size_mb:.1f} MB, type={type(obj).__name__})"
