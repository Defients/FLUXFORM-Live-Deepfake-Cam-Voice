#!/usr/bin/env python3
"""Landmark-aware, frequency-separated perioral crease smoothing.

Targets the unrealistic mid-frequency creases that appear around the philtrum
(between the nose and upper lip), the nasolabial / side-of-lip arcs, and below
the lower lip when running the pipeline with an upstream Snap Camera baby
filter or on targets with strong perioral wrinkles.

Two entry points:

* ``smooth_target_creases`` — applied to the aligned target crop BEFORE
  SimSwap's generator. SimSwap's InstanceNorm + spatially-uniform AdaIN
  preserves the target crop's luminance troughs as "content", so removing
  the crease shadows here prevents them being baked into the swapped face.

* ``smooth_swapped_creases`` — applied to the swapped crop AFTER SimSwap and
  after GPEN-256 restoration. GPEN hallucinates residual mid-frequency shading
  troughs as sharp wrinkles; a 3-band decomposition lets us damp those bands
  while keeping ``L_high`` micro-texture (skin pores) so the result stays
  realistic, not blurry/plastic.

Both stages use Normalized Convolution for low-pass filtering so dark pixels
from the nostril cavities and mouth opening cannot bleed halos into adjacent
skin, and a hard feature-protection gate keeps eyes, nostrils, and the lip
vermilion border at 100% sharpness.

Performance notes: all spatial field math (zone masks, low-pass bases,
strength maps) runs at ~1/4 resolution and is upscaled — every field is
smooth by construction, so this is ~16x cheaper with no visible change.
Geometry-only masks are additionally cached on quantized anchor positions
so a still head reuses the same masks every frame.
"""

from __future__ import annotations

import cv2
import numpy as np


# MediaPipe 468-point landmarks used when projecting into crop space.
_LM_NOSE_TIP = 4
_LM_NOSE_LEFT = 98
_LM_NOSE_RIGHT = 327
_LM_LIP_TOP = 0
_LM_LIP_BOTTOM = 17
_LM_MOUTH_L = 61
_LM_MOUTH_R = 291
_LM_CHIN = 152

_LIPS_OUTER = [
    61, 185, 40, 39, 37, 0, 267, 269, 270, 409, 291, 375, 321,
    405, 314, 17, 84, 181, 91, 146,
]

# Canonical aligned-crop facial anchors (fractions of crop size) matching the
# estimate_norm template used by SimSwap's affine alignment.
_CANON_NOSE = np.array([0.500, 0.612], dtype=np.float32)
_CANON_MOUTH_L = np.array([0.379, 0.777], dtype=np.float32)
_CANON_MOUTH_R = np.array([0.621, 0.777], dtype=np.float32)
_CANON_NOSE_L = np.array([0.430, 0.600], dtype=np.float32)
_CANON_NOSE_R = np.array([0.570, 0.600], dtype=np.float32)
_CANON_LIP_TOP = np.array([0.500, 0.712], dtype=np.float32)
_CANON_LIP_BOT = np.array([0.500, 0.795], dtype=np.float32)
_CANON_CHIN = np.array([0.500, 0.930], dtype=np.float32)

_DS = 4.0  # field computation downsample factor
_GRID_CACHE = {}
_GEOM_CACHE = {}


def _gaussian_lobe(xx, yy, cx, cy, sx, sy, angle=0.0):
    """Return an elliptical Gaussian weight map, peak=1 at (cx, cy)."""
    ca, sa = np.cos(angle), np.sin(angle)
    dx = xx - cx
    dy = yy - cy
    rx = dx * ca + dy * sa
    ry = -dx * sa + dy * ca
    return np.exp(-((rx / sx) ** 2 + (ry / sy) ** 2))


def project_landmarks_to_crop(landmarks_468, mat):
    """Project full-frame 468-point MediaPipe landmarks into aligned-crop
    space via the face's 2x3 affine matrix ``mat`` (frame -> crop).

    Returns None when landmarks or mat are unusable.
    """
    if landmarks_468 is None or mat is None:
        return None
    pts = np.asarray(landmarks_468, dtype=np.float32)
    m = np.asarray(mat, dtype=np.float32)
    if pts.shape[0] < 468 or m.shape != (2, 3):
        return None
    x = pts[:, 0] * m[0, 0] + pts[:, 1] * m[0, 1] + m[0, 2]
    y = pts[:, 0] * m[1, 0] + pts[:, 1] * m[1, 1] + m[1, 2]
    return np.stack([x, y], axis=1)


def _crop_anchors(size, landmarks_crop=None):
    """Return dict of facial anchors in pixel space for a ``size x size``
    aligned crop, from projected landmarks or the canonical template."""
    if landmarks_crop is not None and len(landmarks_crop) >= 468:
        lm = landmarks_crop.astype(np.float32)
        if np.isfinite(lm[:468]).all():
            return {
                "nose": lm[_LM_NOSE_TIP],
                "nose_l": lm[_LM_NOSE_LEFT],
                "nose_r": lm[_LM_NOSE_RIGHT],
                "lip_top": lm[_LM_LIP_TOP],
                "lip_bot": lm[_LM_LIP_BOTTOM],
                "mouth_l": lm[_LM_MOUTH_L],
                "mouth_r": lm[_LM_MOUTH_R],
                "chin": lm[_LM_CHIN],
                "lip_poly": lm[_LIPS_OUTER],
            }
    return {
        "nose": _CANON_NOSE * size,
        "nose_l": _CANON_NOSE_L * size,
        "nose_r": _CANON_NOSE_R * size,
        "lip_top": _CANON_LIP_TOP * size,
        "lip_bot": _CANON_LIP_BOT * size,
        "mouth_l": _CANON_MOUTH_L * size,
        "mouth_r": _CANON_MOUTH_R * size,
        "chin": _CANON_CHIN * size,
        "lip_poly": None,
    }


def _grid(size):
    """Cached low-res coordinate grids carrying full-res coordinates."""
    key = (int(size),)
    g = _GRID_CACHE.get(key)
    if g is None:
        g = np.mgrid[0:size:_DS, 0:size:_DS].astype(np.float32)
        _GRID_CACHE[key] = g
    return g


def _anchor_key(a, size):
    """Quantize anchors to ~4px so a still head reuses cached masks."""
    vals = [int(size)]
    for k in ("nose", "nose_l", "nose_r", "lip_top", "lip_bot",
              "mouth_l", "mouth_r", "chin"):
        p = a[k]
        vals += [int(round(float(p[0]) / 4)), int(round(float(p[1]) / 4))]
    if a["lip_poly"] is not None:
        poly = a["lip_poly"]
        vals += [
            1,
            int(round(float(poly[:, 0].min()) / 8)),
            int(round(float(poly[:, 1].min()) / 8)),
            int(round(float(poly[:, 0].max()) / 8)),
            int(round(float(poly[:, 1].max()) / 8)),
        ]
    else:
        vals.append(0)
    return tuple(vals)


def _zone_geometry(size, landmarks_crop=None):
    """Build (or fetch cached) geometry-only fields at 1/DS resolution.

    Returns a dict with:
      M       — crease-zone weight (float32, low-res)
      P       — geometry-only protection (lip polygon/ellipse, nose tip,
                nostril ellipses, eye guard; float32, low-res)
      gates   — extra geometry needed by the per-frame LAB gates
    """
    a = _crop_anchors(size, landmarks_crop)
    key = _anchor_key(a, size)
    hit = _GEOM_CACHE.get(key)
    if hit is not None:
        return hit
    if len(_GEOM_CACHE) > 48:
        _GEOM_CACHE.clear()

    yy, xx = _grid(size)
    ss = yy.shape[0]
    u = size / 224.0

    nose = a["nose"]
    lip_top = a["lip_top"]
    lip_bot = a["lip_bot"]
    chin = a["chin"]
    mouth_l = a["mouth_l"]
    mouth_r = a["mouth_r"]

    face_w = abs(mouth_r[0] - mouth_l[0]) / 0.242
    face_w = max(face_w, size * 0.4)

    # ---------------- crease zones ----------------
    M = np.zeros((ss, ss), dtype=np.float32)

    # 1) philtrum lobe: between nose base and upper-lip peak
    ph_cx = (nose[0] + lip_top[0]) * 0.5
    ph_cy = nose[1] * 0.55 + lip_top[1] * 0.45
    ph_sy = max((lip_top[1] - nose[1]) * 1.15, 8 * u)
    M = np.maximum(M, _gaussian_lobe(xx, yy, ph_cx, ph_cy,
                                     face_w * 0.115, ph_sy))

    # 2) left/right nasolabial + side-of-lip arcs.
    # Two angled lobes from beside the nose wings sweeping around the mouth
    # corners down into the marionette region.
    for side, nose_w, mouth_c in (("l", a["nose_l"], mouth_l),
                                  ("r", a["nose_r"], mouth_r)):
        sgn = -1.0 if side == "l" else 1.0
        # arc centre: offset outward from the nose-mouth line
        arc_cx = nose_w[0] + sgn * face_w * 0.075
        arc_cy = (nose_w[1] + mouth_c[1] + lip_bot[1] * 0.4) / 2.4 + face_w * 0.02
        ang = sgn * np.deg2rad(38)  # tilt to follow the ( ) curve
        M = np.maximum(M, _gaussian_lobe(
            xx, yy, arc_cx, arc_cy,
            face_w * 0.070, face_w * 0.150, angle=ang) * 0.95)

        # mouth-corner pocket (deeper crease right at the corner)
        M = np.maximum(M, _gaussian_lobe(
            xx, yy,
            mouth_c[0] + sgn * face_w * 0.035, mouth_c[1] + face_w * 0.010,
            face_w * 0.050, face_w * 0.058) * 0.90)

        # marionette zone below the corner
        M = np.maximum(M, _gaussian_lobe(
            xx, yy,
            mouth_c[0] + sgn * face_w * 0.015,
            mouth_c[1] + face_w * 0.085,
            face_w * 0.045, face_w * 0.070) * 0.55)

    # 3) labiomental (under-lip / upper-chin) lobe
    lm_cy = lip_bot[1] * 0.35 + chin[1] * 0.65 - face_w * 0.012
    M = np.maximum(M, _gaussian_lobe(
        xx, yy, lip_bot[0], lm_cy,
        face_w * 0.135, face_w * 0.052) * 0.85)

    # 4) low-weight blend into medial cheeks for a seamless edge
    M = np.maximum(M, _gaussian_lobe(
        xx, yy, ph_cx, (nose[1] + chin[1]) * 0.55,
        face_w * 0.30, face_w * 0.24) * 0.28)

    # no smoothing above the nose / into the eye region
    M *= 1.0 - _gaussian_lobe(xx, yy, ph_cx, nose[1] - face_w * 0.16,
                              face_w * 0.32, face_w * 0.14)
    # fade below the chin
    below = (yy - (chin[1] + face_w * 0.06)) / (face_w * 0.10)
    M *= np.clip(1.0 - below, 0.0, 1.0)

    M = cv2.GaussianBlur(np.clip(M, 0.0, 1.0), (0, 0), max(1.5, 3.0 * u / _DS))
    M = np.clip(M, 0.0, 1.0)

    # ---------------- protected features (geometry only) ----------------
    P = np.ones((ss, ss), dtype=np.float32)

    # The lip protection must only apply at and BELOW the upper-lip line:
    # the philtrum above it is skin that needs smoothing, so clip the lip
    # mask's top edge with a soft ramp ending a few px under the lip border.
    lip_top_y = float(lip_top[1])
    lip_top_gate = np.clip(
        (yy - (lip_top_y - 4.0 * u)) / (6.0 * u), 0.0, 1.0
    )

    if a["lip_poly"] is not None:
        poly = np.round(a["lip_poly"] / _DS).astype(np.int32)
        lip_mask = np.zeros((ss, ss), dtype=np.float32)
        cv2.fillPoly(lip_mask, [poly], 1.0)
        # dilate slightly so the vermilion border is fully protected
        k = max(3, int(round(4 * u / _DS)) | 1)
        lip_mask = cv2.dilate(lip_mask, np.ones((k, k), np.uint8))
        lip_mask = cv2.GaussianBlur(lip_mask, (0, 0), max(1.0, 1.5 * u / _DS))
        lip_mask = lip_mask * lip_top_gate
        P *= 1.0 - np.clip(lip_mask, 0.0, 1.0)
    else:
        # canonical lip ellipse: protects the whole mouth + vermilion border
        lip_c = (lip_top + lip_bot) * 0.5
        lw = abs(mouth_r[0] - mouth_l[0])
        lh = abs(lip_bot[1] - lip_top[1])
        P *= 1.0 - _gaussian_lobe(xx, yy, lip_c[0], lip_c[1],
                                  lw * 0.82, max(lh * 1.35, 10 * u)
                                  ) * lip_top_gate

    # nose tip / columella highlight: protected but tight — a deep lobe here
    # would freeze the upper philtrum where creases actually form.
    nose_h = abs(lip_top[1] - nose[1])
    P *= 1.0 - _gaussian_lobe(xx, yy, nose[0], nose[1] - nose_h * 0.15,
                              face_w * 0.055, nose_h * 0.32)
    # narrow nostril-wing ellipses (backup for the dark-pit gate below)
    for side in (-1.0, 1.0):
        P *= 1.0 - _gaussian_lobe(
            xx, yy,
            nose[0] + side * face_w * 0.055,
            nose[1] + nose_h * 0.25,
            face_w * 0.028, nose_h * 0.30)

    # eyes: nothing above ~y = 0.54h
    eye_line = yy < (nose[1] - nose_h * 1.55)
    P *= np.where(eye_line, 0.0, 1.0)

    P = np.clip(P, 0.0, 1.0)

    geo = {
        "M": M,
        "P": P,
        "ss": ss,
        "u": u,
        "nose": nose,
        "nose_h": nose_h,
        "lip_top_y": lip_top_y,
        "face_w": face_w,
        "mouth_c": (lip_top + lip_bot) * 0.5,
        "mouth_span": max(lip_bot[1] - nose[1], 20 * u),
    }
    _GEOM_CACHE[key] = geo
    return geo


def _build_zone_masks(size, landmarks_crop=None, lab=None):
    """Build full-res crease mask ``M`` and protection mask ``P``.

    Geometry fields are reused from ``_zone_geometry``; the LAB-dependent
    gates (nostril dark-pit, vermilion chroma) run per frame at 1/DS res.
    """
    geo = _zone_geometry(size, landmarks_crop)
    M = geo["M"]
    P = geo["P"]

    if lab is not None:
        ss = geo["ss"]
        u = geo["u"]
        nose = geo["nose"]
        nose_h = geo["nose_h"]
        face_w = geo["face_w"]
        yy, xx = _grid(size)
        P = P.copy()
        lab_s = cv2.resize(lab, (ss, ss), interpolation=cv2.INTER_AREA)

        # nostril cavities: dark luminance pits inside the nose zone are
        # protected precisely — the lighter crease grooves beside them
        # are NOT protected and still get smoothed.
        L_s = lab_s[:, :, 0]
        L_loc = cv2.GaussianBlur(L_s, (0, 0), max(1.5, 5.0 * u / _DS))
        dark_pit = np.clip((L_loc - L_s) / 12.0, 0.0, 1.0)
        nose_zone = _gaussian_lobe(
            xx, yy, nose[0], nose[1] + nose_h * 0.10,
            face_w * 0.16, nose_h * 1.0)
        nose_zone = nose_zone * np.clip(
            (yy - (nose[1] - nose_h * 1.3)) / (nose_h * 0.5), 0.0, 1.0)
        # bottom edge fades before mid-philtrum: true nostril pits sit around
        # nose_y + 0.2-0.4*nose_h; below that, dark pits are philtrum creases
        # which must be smoothed, not protected. Pit protection is capped at
        # 0.85 so even protected pixels get slight de-creasing.
        nose_zone = nose_zone * np.clip(
            ((nose[1] + nose_h * 0.35) - yy) / (nose_h * 0.25), 0.0, 1.0)
        P *= 1.0 - np.clip(
            dark_pit * np.clip(nose_zone, 0.0, 1.0), 0.0, 1.0) * 0.85

        # chromatic lip gate: strongly reddish pixels near the mouth are
        # vermilion lip skin — protect them even if the polygon is imperfect
        near_mouth = _gaussian_lobe(
            xx, yy, geo["mouth_c"][0], geo["mouth_c"][1],
            face_w * 0.28, geo["mouth_span"] * 1.1)
        a_chan = lab_s[:, :, 1]
        a_local = cv2.GaussianBlur(a_chan, (0, 0), max(1.5, 6.0 * u / _DS))
        a_med = float(np.median(a_local))
        red_excess = np.clip((a_local - a_med - 6.0) / 10.0, 0.0, 1.0)
        P *= 1.0 - np.clip(red_excess * near_mouth, 0.0, 1.0)
        P = np.clip(P, 0.0, 1.0)

    # upscale to full resolution — fields are smooth, bilinear is exact
    M = cv2.resize(M, (size, size), interpolation=cv2.INTER_LINEAR)
    P = cv2.resize(P, (size, size), interpolation=cv2.INTER_LINEAR)
    return M, P


def _norm_conv_lowpass(L, w, sigma):
    """Halo-free low-pass: blurred luminance weighted only over skin pixels.

    Equivalent to Gaussian filtering but numerator/denominator are masked so
    dark nostril / mouth-interior pixels never bleed into adjacent skin.
    """
    num = cv2.GaussianBlur(L * w, (0, 0), sigma)
    den = cv2.GaussianBlur(w, (0, 0), sigma) + 1e-5
    return num / den


def smooth_target_creases(crop_bgr, strength=0.65, landmarks_crop=None):
    """Remove shadow-trough creases from an aligned target crop BEFORE
    SimSwap so the generator doesn't bake them into the swapped face.

    Args:
        crop_bgr (np.ndarray): aligned crop, BGR uint8, ``size x size``.
        strength (float): 0..1. 0.65 ≈ 75% trough lift.
        landmarks_crop (np.ndarray, optional): 468x2 landmarks in crop space.

    Returns:
        np.ndarray: smoothed BGR uint8 crop (same shape).
    """
    strength = float(np.clip(strength, 0.0, 1.0))
    if strength <= 0.0:
        return crop_bgr

    size = crop_bgr.shape[0]
    lab = cv2.cvtColor(crop_bgr, cv2.COLOR_BGR2LAB).astype(np.float32)
    M_crease, M_protect = _build_zone_masks(size, landmarks_crop, lab=lab)
    Me_s = cv2.resize(M_crease * M_protect, None, fx=1.0 / _DS, fy=1.0 / _DS,
                      interpolation=cv2.INTER_AREA)
    if Me_s.max() < 0.01:
        return crop_bgr
    M_eff = cv2.resize(Me_s, (size, size),
                       interpolation=cv2.INTER_LINEAR)[..., None]

    ss = Me_s.shape[0]
    L = lab[:, :, 0]
    # all heavy low-pass work at 1/DS res: the bases are smooth fields
    P_s = cv2.resize(M_protect, (ss, ss), interpolation=cv2.INTER_AREA)
    L_s = cv2.resize(L, (ss, ss), interpolation=cv2.INTER_AREA)
    sigma_s = max(1.5, 0.070 * ss)
    L_low_s = _norm_conv_lowpass(L_s, P_s, sigma_s)
    L_detail_s = L_s - L_low_s

    # asymmetric attenuation at low res: dark troughs lifted harder than
    # adjacent pinch ridges, gated by the effective crease mask
    trough_s = np.clip(-L_detail_s / 14.0, 0.0, 1.0)
    alpha_s = Me_s * (
        trough_s * min(1.0, strength * 1.15)
        + (1.0 - trough_s) * (strength * 0.70)
    )
    alpha = cv2.resize(alpha_s, (size, size), interpolation=cv2.INTER_LINEAR)
    alpha = np.clip(alpha, 0.0, 1.0)
    L_low = cv2.resize(L_low_s, (size, size), interpolation=cv2.INTER_LINEAR)
    lab[:, :, 0] = L_low + (L - L_low) * (1.0 - alpha)

    # mild chroma smoothing inside creases (shadows carry a cool/red tint)
    chroma_alpha = M_eff[:, :, 0] * (strength * 0.35)
    for c in (1, 2):
        C = lab[:, :, c]
        C_s = cv2.resize(C, (ss, ss), interpolation=cv2.INTER_AREA)
        C_low_s = _norm_conv_lowpass(C_s, P_s, sigma_s)
        C_low = cv2.resize(C_low_s, (size, size),
                           interpolation=cv2.INTER_LINEAR)
        lab[:, :, c] = C_low + (C - C_low) * (1.0 - chroma_alpha)

    out = cv2.cvtColor(np.clip(lab, 0, 255).astype(np.uint8), cv2.COLOR_LAB2BGR)
    return out


def smooth_swapped_creases(crop_bgr, strength=0.65, landmarks_crop=None):
    """3-band frequency-separated crease damp on the swapped/enhanced crop.

    Splits L into high (micro-texture ~<3px), mid (crease band ~3-13px), and
    low (3D lighting) bands; attenuates only the mid band inside the crease
    zones, then re-injects the untouched high band so pores/skin texture
    survive and the face doesn't turn waxy.

    Args:
        crop_bgr (np.ndarray): swapped (optionally GPEN-enhanced) crop,
            BGR uint8, ``size x size``.
        strength (float): 0..1.
        landmarks_crop (np.ndarray, optional): 468x2 landmarks in crop space.

    Returns:
        np.ndarray: smoothed BGR uint8 crop (same shape).
    """
    strength = float(np.clip(strength, 0.0, 1.0))
    if strength <= 0.0:
        return crop_bgr

    size = crop_bgr.shape[0]
    lab = cv2.cvtColor(crop_bgr, cv2.COLOR_BGR2LAB).astype(np.float32)
    M_crease, M_protect = _build_zone_masks(size, landmarks_crop, lab=lab)
    Me_s = cv2.resize(M_crease * M_protect, None, fx=1.0 / _DS, fy=1.0 / _DS,
                      interpolation=cv2.INTER_AREA)
    if Me_s.max() < 0.01:
        return crop_bgr
    M_eff = cv2.resize(Me_s, (size, size),
                       interpolation=cv2.INTER_LINEAR)[..., None]

    ss = Me_s.shape[0]
    u = size / 224.0
    L = lab[:, :, 0]

    # high band must be split at full res (it holds ~3px micro-texture)
    sigma_high = max(1.0, 1.15 * u)
    L_fine = cv2.GaussianBlur(L, (0, 0), sigma_high)
    L_high = L - L_fine

    # low band at 1/DS res
    P_s = cv2.resize(M_protect, (ss, ss), interpolation=cv2.INTER_AREA)
    L_fine_s = cv2.resize(L_fine, (ss, ss), interpolation=cv2.INTER_AREA)
    sigma_s = max(1.5, 0.062 * ss)
    L_low_s = _norm_conv_lowpass(L_fine_s, P_s, sigma_s)
    L_mid_s = L_fine_s - L_low_s  # crease / fold band (low res)

    trough_s = np.clip(-L_mid_s / 12.0, 0.0, 1.0)
    alpha_s = Me_s * (
        trough_s * min(1.0, strength * 1.10)
        + (1.0 - trough_s) * (strength * 0.80)
    )
    alpha = cv2.resize(alpha_s, (size, size), interpolation=cv2.INTER_LINEAR)
    alpha = np.clip(alpha, 0.0, 1.0)
    L_low = cv2.resize(L_low_s, (size, size), interpolation=cv2.INTER_LINEAR)

    L_mid = L_fine - L_low
    L_mid_out = L_mid * (1.0 - alpha)
    # keep 75%+ of the micro-texture so skin never turns plastic
    L_high_out = L_high * (1.0 - M_eff[:, :, 0] * 0.25)

    lab[:, :, 0] = L_low + L_mid_out + L_high_out

    chroma_alpha = M_eff[:, :, 0] * (strength * 0.30)
    for c in (1, 2):
        C = lab[:, :, c]
        C_s = cv2.resize(C, (ss, ss), interpolation=cv2.INTER_AREA)
        C_low_s = _norm_conv_lowpass(C_s, P_s, sigma_s)
        C_low = cv2.resize(C_low_s, (size, size),
                           interpolation=cv2.INTER_LINEAR)
        lab[:, :, c] = C_low + (C - C_low) * (1.0 - chroma_alpha)

    out = cv2.cvtColor(np.clip(lab, 0, 255).astype(np.uint8), cv2.COLOR_LAB2BGR)
    return out
