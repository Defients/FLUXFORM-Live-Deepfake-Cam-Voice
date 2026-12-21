#!/usr/bin/env python3
"""FLUX//WITNESS — observe-only measurement math for the live pipeline.

Everything here is instrumentation: nothing in this module touches a frame,
a provenance bit, or a publish decision. Three measurement families share one
home:

* VERIDRIX (observe-only): ArcFace embedding of the final swapped crop,
  compared with the stored source embedding.  `prepare_arcface_input`
  replicates the exact source-side preprocessing on an already-RGB float
  tensor so the comparison happens in one consistent alignment space.
* KINETIC (measurement): expression amplitudes as similarity-invariant
  landmark ratios — both numerator and denominator are Euclidean distances,
  so rotation, translation and uniform scale cancel.  Computed on meshes the
  pipeline already produces; never triggers a detection of its own.
* HALO (telemetry): stabilizer strain is computed inline in option.py; the
  shared EMA helper lives here.

The expression ratios are measurements, not visemes, not identity.  They are
meaningful as trends over a session, not as absolute truths about a face.
"""

import numpy as np

# MediaPipe FaceMesh canonical indices. 13/14 are the inner lips (the same
# pair LIPTRIX uses for open_ratio). 33/263 are the outer eye corners; their
# distance spans the face and is the scale normalizer. 159/145 and 386/374
# are the upper/lower eyelid midpoint pairs; 105/334 are the brow points
# above them.
LM_LIP_INNER_UPPER = 13
LM_LIP_INNER_LOWER = 14
LM_EYE_OUTER_R = 33
LM_EYE_OUTER_L = 263
LM_EYE_TOP_R = 159
LM_EYE_BOTTOM_R = 145
LM_EYE_TOP_L = 386
LM_EYE_BOTTOM_L = 374
LM_BROW_R = 105
LM_BROW_L = 334

MIN_EYE_SPAN = 8.0


def _pt(pts, index):
    return np.asarray(pts[index], dtype=np.float64)[:2]


def expression_amplitudes(pts):
    """Similarity-invariant expression ratios from a 468-point mesh.

    Args:
        pts: array-like (N,2) or (N,3) landmark positions in any consistent
            pixel space — full-frame camera coordinates or aligned-crop
            coordinates both work because every ratio divides one Euclidean
            distance by another.

    Returns:
        dict with ``mouth_open``, ``eye_open`` and ``brow_raise``.  Any field
        is None when its landmarks are missing or non-finite; every field is
        None when the inter-eye span is degenerate.  Values are ratios, not
        pixels: mouth_open of 0.2 means the inner lip aperture is one fifth
        of the outer-eye span.
    """
    empty = {"mouth_open": None, "eye_open": None, "brow_raise": None}
    if pts is None:
        return empty
    arr = np.asarray(pts, dtype=np.float64)
    if arr.ndim != 2 or arr.shape[0] <= LM_BROW_L or arr.shape[1] < 2:
        return empty
    needed = (LM_LIP_INNER_UPPER, LM_LIP_INNER_LOWER, LM_EYE_OUTER_R,
              LM_EYE_OUTER_L, LM_EYE_TOP_R, LM_EYE_BOTTOM_R,
              LM_EYE_TOP_L, LM_EYE_BOTTOM_L, LM_BROW_R, LM_BROW_L)
    if not np.isfinite(arr[list(needed), :2]).all():
        return empty

    span = float(np.linalg.norm(_pt(arr, LM_EYE_OUTER_R) - _pt(arr, LM_EYE_OUTER_L)))
    if not np.isfinite(span) or span < MIN_EYE_SPAN:
        return empty

    def ratio(distance):
        value = float(distance) / span
        return value if np.isfinite(value) else None

    mouth = np.linalg.norm(_pt(arr, LM_LIP_INNER_UPPER) - _pt(arr, LM_LIP_INNER_LOWER))
    eye_r = np.linalg.norm(_pt(arr, LM_EYE_TOP_R) - _pt(arr, LM_EYE_BOTTOM_R))
    eye_l = np.linalg.norm(_pt(arr, LM_EYE_TOP_L) - _pt(arr, LM_EYE_BOTTOM_L))
    brow_r = np.linalg.norm(_pt(arr, LM_BROW_R) - _pt(arr, LM_EYE_TOP_R))
    brow_l = np.linalg.norm(_pt(arr, LM_BROW_L) - _pt(arr, LM_EYE_TOP_L))
    return {
        "mouth_open": ratio(mouth),
        "eye_open": ratio((eye_r + eye_l) * 0.5),
        "brow_raise": ratio((brow_r + brow_l) * 0.5),
    }


def ema(previous, value, alpha=0.2):
    """One exponential-moving-average step; None seeds or passes through."""
    if value is None or not np.isfinite(value):
        return previous
    if previous is None or not np.isfinite(previous):
        return float(value)
    return float(alpha * value + (1.0 - alpha) * previous)


def prepare_arcface_input(crop_tensor):
    """Replicate the source-embedding input pipeline on a swapped crop tensor.

    `change_option` feeds the aligned source crop through ToTensor() — an RGB
    float tensor in [0,1] — then Normalize(ImageNet mean/std), then
    `F.interpolate(size=(112,112))` with torch's default nearest mode.  The
    refined swap result is already an RGB float tensor in [0,1], so the honest
    replication is normalize-then-interpolate in exactly that order and mode.
    Input may be [3,H,W] or [1,3,H,W] on any device; output is [1,3,112,112]
    fp32 on the input device.
    """
    import torch
    import torch.nn.functional as F

    t = crop_tensor[0] if crop_tensor.dim() == 4 else crop_tensor
    x = t.to(dtype=torch.float32)
    mean = torch.tensor([0.485, 0.456, 0.406], dtype=x.dtype, device=x.device).view(3, 1, 1)
    std = torch.tensor([0.229, 0.224, 0.225], dtype=x.dtype, device=x.device).view(3, 1, 1)
    x = (x - mean) / std
    x = x[None, ...]
    if tuple(x.shape[-2:]) != (112, 112):
        x = F.interpolate(x, size=(112, 112))
    return x
