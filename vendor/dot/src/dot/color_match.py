#!/usr/bin/env python3
"""Color matching for face-swap compositing.

Transfers the color statistics (mean/std) of the target face onto the swapped
crop in LAB space, blended by `strength`. This addresses the visible skin-tone
mismatch between the source identity and the target scene without altering
identity features.

Modes:
  "off"      - no color matching (passthrough)
  "subtle"   - light L-channel mean shift only (cheap, safe)
  "adaptive" - full LAB mean+std transfer (stronger, handles lighting shifts)

All modes operate on the swapped crop BEFORE paste-back, so the correction
stays within the face region and never bleeds into the background.
"""
from __future__ import annotations

import cv2
import numpy as np


def _to_lab(bgr_uint8: np.ndarray) -> np.ndarray:
    return cv2.cvtColor(bgr_uint8, cv2.COLOR_BGR2LAB).astype(np.float32)


def _to_bgr(lab_float: np.ndarray) -> np.ndarray:
    return cv2.cvtColor(lab_float.clip(0, 255).astype(np.uint8), cv2.COLOR_LAB2BGR)


def match_color_subtle(swapped_bgr: np.ndarray, target_bgr: np.ndarray,
                       strength: float = 0.5) -> np.ndarray:
    """Subtle: shift L-channel mean of swapped toward target. Preserves
    chromatic identity of the swap; only corrects brightness mismatch."""
    if strength <= 0.0:
        return swapped_bgr
    sw_lab = _to_lab(swapped_bgr)
    tg_lab = _to_lab(target_bgr)
    sw_mean_l = sw_lab[:, :, 0].mean()
    tg_mean_l = tg_lab[:, :, 0].mean()
    delta = (tg_mean_l - sw_mean_l) * strength
    sw_lab[:, :, 0] = sw_lab[:, :, 0] + delta
    return _to_bgr(sw_lab)


def match_color_adaptive(swapped_bgr: np.ndarray, target_bgr: np.ndarray,
                         strength: float = 0.5) -> np.ndarray:
    """Adaptive: transfer mean+std of all LAB channels from target to swapped.
    Handles both brightness and color temperature shifts. The std transfer is
    capped to avoid amplifying noise in low-variance target regions."""
    if strength <= 0.0:
        return swapped_bgr
    sw_lab = _to_lab(swapped_bgr)
    tg_lab = _to_lab(target_bgr)
    result = sw_lab.copy()
    for c in range(3):
        sw_mean, sw_std = sw_lab[:, :, c].mean(), sw_lab[:, :, c].std() + 1e-6
        tg_mean, tg_std = tg_lab[:, :, c].mean(), tg_lab[:, :, c].std() + 1e-6
        # normalize swapped channel, then scale by target std and shift by target mean
        normalized = (sw_lab[:, :, c] - sw_mean) / sw_std
        # cap target std to 1.5x swapped std to avoid over-amplifying noise
        capped_tg_std = min(tg_std, sw_std * 1.5)
        adapted = normalized * capped_tg_std + tg_mean
        # blend by strength
        result[:, :, c] = sw_lab[:, :, c] * (1.0 - strength) + adapted * strength
    return _to_bgr(result)


def match_color(swapped_bgr: np.ndarray, target_bgr: np.ndarray,
                mode: str = "subtle", strength: float = 0.5) -> np.ndarray:
    """Dispatch color matching by mode. Returns BGR uint8 same shape as input."""
    if mode == "off" or strength <= 0.0:
        return swapped_bgr
    # ensure same size (resize target to match swapped if needed)
    if target_bgr.shape[:2] != swapped_bgr.shape[:2]:
        target_bgr = cv2.resize(target_bgr, (swapped_bgr.shape[1], swapped_bgr.shape[0]),
                                interpolation=cv2.INTER_AREA)
    if mode == "adaptive":
        return match_color_adaptive(swapped_bgr, target_bgr, strength)
    # default: subtle
    return match_color_subtle(swapped_bgr, target_bgr, strength)
