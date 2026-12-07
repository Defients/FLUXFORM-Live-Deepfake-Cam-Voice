#!/usr/bin/env python3
"""Temporal stabilization helpers for the live face-swap pipeline.

Provides a One Euro filter for affine transforms / landmarks to suppress
micro-jitter while remaining responsive to intentional fast motion, plus a
small tracker that detects scene cuts / identity jumps and resets the filter.

Stabilization is applied to geometry (landmarks / affine matrices) and mask
parameters only - never to final generated face pixels across frames, which
would produce ghosting.
"""
from __future__ import annotations

import math
from typing import Optional, Tuple

import numpy as np


class LowPassFilter:
    def __init__(self, alpha: float):
        self.alpha = float(alpha)
        self.y: Optional[np.ndarray] = None
        self.has_prev = False

    def reset(self):
        self.y = None
        self.has_prev = False

    def __call__(self, x: np.ndarray) -> np.ndarray:
        if not self.has_prev:
            self.y = x.astype(np.float64).copy()
            self.has_prev = True
        else:
            self.y = self.alpha * x + (1.0 - self.alpha) * self.y
        return self.y


class OneEuroFilter:
    """One Euro low-pass filter (Casiez et al.) for arrays of floats.

    min_cutoff:  lower bound on cutoff frequency -> more smoothing when slow.
    beta:        speed coefficient -> higher = less lag during fast motion.
    d_cutoff:    cutoff for the speed estimator (default 1.0).
    """

    def __init__(self, min_cutoff: float = 1.5, beta: float = 0.02, d_cutoff: float = 1.0):
        self.min_cutoff = float(min_cutoff)
        self.beta = float(beta)
        self.d_cutoff = float(d_cutoff)
        self._x_filter = LowPassFilter(0.0)
        self._dx_filter = LowPassFilter(0.0)
        self._last_t: Optional[float] = None

    def reset(self):
        self._x_filter.reset()
        self._dx_filter.reset()
        self._last_t = None

    @staticmethod
    def _alpha(cutoff: float, dt: float) -> float:
        tau = 1.0 / (2.0 * math.pi * cutoff)
        return 1.0 / (1.0 + tau / max(dt, 1e-6))

    def __call__(self, x: np.ndarray, t: float) -> np.ndarray:
        x = np.asarray(x, dtype=np.float64)
        if self._last_t is None:
            dt = 1.0 / 30.0  # assume ~30fps on first frame
        else:
            dt = max(t - self._last_t, 1e-3)
        self._last_t = t
        # estimate speed
        dx = np.zeros_like(x) if not self._x_filter.has_prev else (x - self._x_filter.y)
        a_d = self._alpha(self.d_cutoff, dt)
        dx_hat = self._dx_filter(dx) if self._x_filter.has_prev else dx
        # the dx_filter alpha needs updating each call (dt varies)
        self._dx_filter.alpha = a_d
        dx_hat = self._dx_filter(dx)
        speed = float(np.mean(np.abs(dx_hat)))
        cutoff = self.min_cutoff + self.beta * speed
        a_x = self._alpha(cutoff, dt)
        self._x_filter.alpha = a_x
        return self._x_filter(x)


class GeometryStabilizer:
    """Stabilizes per-face affine matrices (2x3) with a One Euro filter and
    detects resets (scene cut, identity jump, long gap, implausible jump).

    Reset triggers:
      - elapsed time since last frame > max_gap_s (e.g. 0.5s)
      - landmark/affine jump beyond max_jump (relative to face size)
      - explicit reset() call (face lost, source change, resolution change)
    """

    def __init__(
        self,
        min_cutoff: float = 1.5,
        beta: float = 0.02,
        max_gap_s: float = 0.5,
        max_jump_frac: float = 0.35,
    ):
        self.min_cutoff = min_cutoff
        self.beta = beta
        self.max_gap_s = max_gap_s
        self.max_jump_frac = max_jump_frac
        self._filters = {}  # face_idx -> OneEuroFilter
        self._last_t: Optional[float] = None
        self._last_mats: dict = {}

    def reset(self, face_idx: Optional[int] = None):
        if face_idx is None:
            self._filters.clear()
            self._last_mats.clear()
        else:
            self._filters.pop(face_idx, None)
            self._last_mats.pop(face_idx, None)

    def stabilize(self, face_idx: int, mat: np.ndarray, t: float,
                  face_size: float = 224.0) -> np.ndarray:
        """Return a stabilized version of the 2x3 affine matrix `mat`.

        face_size: approximate face pixel size, used to scale the jump test.
        """
        # global reset on long gap
        if self._last_t is not None and (t - self._last_t) > self.max_gap_s:
            self.reset()
        self._last_t = t

        prev = self._last_mats.get(face_idx)
        if prev is not None:
            # jump measured on the translation columns (pixel units); a mean
            # over all 6 matrix entries would dilute a pure-translation jump.
            jump = float(np.max(np.abs(mat[:, 2] - prev[:, 2])))
            if jump > self.max_jump_frac * face_size:
                # implausible jump -> treat as new track, reset this face
                self.reset(face_idx)

        f = self._filters.get(face_idx)
        if f is None:
            f = OneEuroFilter(self.min_cutoff, self.beta)
            self._filters[face_idx] = f
        smat = f(mat.reshape(-1), t).reshape(2, 3)
        self._last_mats[face_idx] = mat.astype(np.float64).copy()
        return smat.astype(np.float32)
