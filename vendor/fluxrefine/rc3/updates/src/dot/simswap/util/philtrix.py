#!/usr/bin/env python3
"""PHILTRIX: localized philtrum refinement on the swapped face crop.

Geometric shortening and width run as a displacement field. Photometric
soften / flatten / shadow-reduce edit only low- and mid-frequency shading
inside a feathered philtrum mask. High-frequency skin texture is left in
place. The nasal bridge, nostrils, and lip vermilion are excluded.

All strengths at 0 leave the image unchanged. The nose bridge is never
displaced: shortening ramps from zero at the subnasale to the upper lip.
"""

from __future__ import annotations

from dataclasses import dataclass

from functools import lru_cache

import cv2
import numpy as np
_clip = np.core.umath.clip


@lru_cache(maxsize=16)
def _full_grid(h, w):
    grid = np.mgrid[:h, :w].astype(np.float32)
    grid.flags.writeable = False
    return grid

from dot.simswap.mediapipe.utils.mediapipe_landmarks import MediaPipeLandmarks
from dot.fluxscope import run_stage

# Recommended starting points. "off" is the backward-compatible baseline.
PRESETS = {
    "off": {
        "philtrum_shorten": 0.0,
        "philtrum_soften": 0.0,
        "philtrum_flatten": 0.0,
        "philtrum_width": 0.0,
        "philtrum_shadow_reduce": 0.0,
    },
    # Subtle refinement used with the Snap Camera baby filter.
    "subtle": {
        "philtrum_shorten": 0.025,
        "philtrum_soften": 0.15,
        "philtrum_flatten": 0.05,
        "philtrum_width": 0.0,
        "philtrum_shadow_reduce": 0.10,
    },
    "moderate": {
        "philtrum_shorten": 0.06,
        "philtrum_soften": 0.28,
        "philtrum_flatten": 0.14,
        "philtrum_width": -0.04,
        "philtrum_shadow_reduce": 0.20,
    },
}

_LM_TIP = 4
_LM_SUB = 2
_LM_LIP = 0
_LM_CUPID_L = 37
_LM_CUPID_R = 267
_LM_INNER_U = 13
_LM_INNER_L = 14
_LM_ALA_L = 98
_LM_ALA_R = 327
_LM_MOUTH_L = 61
_LM_MOUTH_R = 291
_LM_LIP_BOT = 17

_LEFT_EYE = MediaPipeLandmarks.LEFT_EYE_OUTER
_RIGHT_EYE = MediaPipeLandmarks.RIGHT_EYE_OUTER

# Max |delta L| from the three photometric terms together, in 0..255.
_PHOTO_BUDGET = 12.0


def _smoothstep(t):
    t = _clip(t, 0.0, 1.0)
    return t * t * (3.0 - 2.0 * t)


@dataclass
class PhiltrumParams:
    """Strengths. Zero disables that term. ``width`` is signed."""

    shorten: float = 0.0
    soften: float = 0.0
    flatten: float = 0.0
    width: float = 0.0
    shadow_reduce: float = 0.0
    debug: bool = False
    debug_view: object = None

    def clamped(self) -> "PhiltrumParams":
        return PhiltrumParams(
            shorten=float(_clip(self.shorten, 0.0, 0.20)),
            soften=float(_clip(self.soften, 0.0, 0.50)),
            flatten=float(_clip(self.flatten, 0.0, 0.40)),
            width=float(_clip(self.width, -0.15, 0.15)),
            shadow_reduce=float(_clip(self.shadow_reduce, 0.0, 0.50)),
            debug=bool(self.debug),
        )

    def active(self) -> bool:
        p = self.clamped()
        return (
            p.shorten > 1e-6
            or p.soften > 1e-6
            or p.flatten > 1e-6
            or abs(p.width) > 1e-6
            or p.shadow_reduce > 1e-6
        )


def philtrum_is_active(params) -> bool:
    return params is not None and params.active()


def _lat(point, origin, axis):
    return float(np.dot(np.asarray(point, dtype=np.float64) - origin, axis))


def _ver(point, origin, down):
    return float(np.dot(np.asarray(point, dtype=np.float64) - origin, down))


def _frame(pts):
    left = pts[_LEFT_EYE, :2].mean(axis=0)
    right = pts[_RIGHT_EYE, :2].mean(axis=0)
    eye_vec = right - left
    eye_dist = float(np.linalg.norm(eye_vec))
    if not np.isfinite(eye_dist) or eye_dist < 8.0:
        return None
    axis = eye_vec / eye_dist
    origin = (left + right) * 0.5
    down = np.array([axis[1], -axis[0]], dtype=np.float64)
    probe = pts[_LM_LIP, :2]
    if float(np.dot(probe - origin, down)) < 0.0:
        down = -down
    return origin, axis, down, eye_dist


def _near(point, anchor, origin, axis, down, reach):
    return (
        abs(_lat(point, origin, axis) - _lat(anchor, origin, axis)) < reach
        and abs(_ver(point, origin, down) - _ver(anchor, origin, down)) < reach
    )


def analyze_philtrum(landmarks):
    """Return a region dict, or None when the philtrum cannot be localized.

    Cupid peaks and inner-lip points are estimated from the mouth when the
    detector did not place them on the lip. Confidence is 1 when those
    landmarks are real and lower when they were estimated.
    """
    pts = np.asarray(landmarks, dtype=np.float64)
    if pts.ndim != 2 or pts.shape[0] < 468 or pts.shape[1] < 2:
        return None
    if not np.isfinite(pts[:468, :2]).all():
        return None
    xy = pts[:468, :2]
    frame = _frame(xy)
    if frame is None:
        return None
    origin, axis, down, eye_dist = frame
    base = xy[_LM_SUB]
    lip = xy[_LM_LIP]
    mouth_l = xy[_LM_MOUTH_L]
    mouth_r = xy[_LM_MOUTH_R]
    mouth_w = abs(_lat(mouth_r, origin, axis) - _lat(mouth_l, origin, axis))
    if mouth_w < 0.25 * eye_dist:
        return None
    height = _ver(lip, origin, down) - _ver(base, origin, down)
    # Philtrum height, not face height. Reject collapsed or absurd spans.
    if not np.isfinite(height) or height < 4.0 or height > 0.85 * eye_dist:
        return None

    reach = 0.55 * mouth_w
    confidence = 1.0
    cupid_l = xy[_LM_CUPID_L]
    cupid_r = xy[_LM_CUPID_R]
    if not _near(cupid_l, lip, origin, axis, down, reach) or not _near(
        cupid_r, lip, origin, axis, down, reach
    ):
        cupid_l = lip - axis * (0.16 * mouth_w)
        cupid_r = lip + axis * (0.16 * mouth_w)
        confidence = 0.65
    half = 0.5 * abs(_lat(cupid_r, origin, axis) - _lat(cupid_l, origin, axis))
    half = float(max(half, 0.08 * eye_dist))

    inner_u = xy[_LM_INNER_U]
    inner_l = xy[_LM_INNER_L]
    if _near(inner_u, lip, origin, axis, down, reach) and _near(
        inner_l, lip, origin, axis, down, reach
    ):
        gap = abs(_ver(inner_l, origin, down) - _ver(inner_u, origin, down))
    else:
        gap = 0.04 * mouth_w
        confidence = min(confidence, 0.75)
    open_ratio = gap / mouth_w
    # Closed lips sit near ~0.05 of mouth width. Speech and laughter open
    # past ~0.12. Geometry backs off so the mouth is not pulled rubbery.
    atten = float(1.0 - _smoothstep((open_ratio - 0.12) / 0.20))
    smile = float(_smoothstep((mouth_w / height - 2.4) / 1.4))
    atten *= 1.0 - 0.55 * smile
    atten *= confidence

    return {
        "origin": origin,
        "axis": axis,
        "down": down,
        "eye_dist": eye_dist,
        "base": base,
        "lip": lip,
        "v_base": _ver(base, origin, down),
        "v_lip": _ver(lip, origin, down),
        "lat_base": _lat(base, origin, axis),
        "lat_lip": _lat(lip, origin, axis),
        "height": float(height),
        "half": half,
        "mouth_w": float(mouth_w),
        "alas": (xy[_LM_ALA_L], xy[_LM_ALA_R]),
        "atten": float(_clip(atten, 0.0, 1.0)),
        "open_ratio": float(open_ratio),
        "confidence": float(confidence),
    }


def _grids(h, w, region):
    """Crop a padded philtrum window. Returns slices and coordinate grids."""
    base = region["base"]
    lip = region["lip"]
    height = region["height"]
    half = region["half"]
    pad = max(height * 1.4, half * 2.2, 8.0)
    x0 = int(max(0, np.floor(min(base[0], lip[0]) - pad)))
    x1 = int(min(w, np.ceil(max(base[0], lip[0]) + pad)))
    y0 = int(max(0, np.floor(min(base[1], lip[1]) - pad)))
    y1 = int(min(h, np.ceil(max(base[1], lip[1]) + pad * 0.8)))
    if x1 - x0 < 4 or y1 - y0 < 4:
        return None
    ys, xs = np.mgrid[y0:y1, x0:x1].astype(np.float32)
    origin = region["origin"]
    axis = region["axis"]
    down = region["down"]
    dx = xs - np.float32(origin[0])
    dy = ys - np.float32(origin[1])
    lat = dx * np.float32(axis[0]) + dy * np.float32(axis[1])
    ver = dx * np.float32(down[0]) + dy * np.float32(down[1])
    return (y0, y1, x0, x1), xs, ys, lat, ver


def _column_weights(lat, ver, region):
    """Feathered philtrum skin mask, center groove, upper shadow, nostrils."""
    height = float(region["height"])
    half = float(region["half"])
    v_base = float(region["v_base"])
    v_lip = float(region["v_lip"])
    span = max(v_lip - v_base, 1.0)
    t = (ver - np.float32(v_base)) / np.float32(span)
    mid_lat = (1.0 - _clip(t, 0.0, 1.0)) * np.float32(region["lat_base"])
    mid_lat = mid_lat + _clip(t, 0.0, 1.0) * np.float32(region["lat_lip"])
    rel = lat - mid_lat

    skin_in = _smoothstep((ver - np.float32(v_base)) / np.float32(0.22 * height))
    skin_out = 1.0 - _smoothstep(
        (ver - np.float32(v_lip - 0.12 * height)) / np.float32(0.28 * height)
    )
    skin = skin_in * skin_out
    lat_feather = 1.0 - _smoothstep(
        (np.abs(rel) - np.float32(half)) / np.float32(max(0.40 * half, 2.0))
    )
    skin = skin * lat_feather

    # Columns sit off the midline; the groove is the midline itself.
    column = np.exp(-((np.abs(rel) - np.float32(0.55 * half)) ** 2) / np.float32((0.28 * half) ** 2))
    column = column * skin
    groove = np.exp(-(rel ** 2) / np.float32((0.32 * half) ** 2))
    groove = groove * skin
    upper = _smoothstep((ver - np.float32(v_base)) / np.float32(0.18 * height))
    upper = upper * (1.0 - _smoothstep((ver - np.float32(v_base + 0.55 * height)) / np.float32(0.30 * height)))
    upper = upper * lat_feather

    nostril = np.zeros(lat.shape, dtype=np.float32)
    sig = max(0.22 * height, 3.0)
    for ala in region["alas"]:
        nostril = np.maximum(
            nostril,
            np.exp(-((lat - np.float32(_lat(ala, region["origin"], region["axis"]))) ** 2
                     + (ver - np.float32(_ver(ala, region["origin"], region["down"]))) ** 2)
                   / np.float32(2.0 * sig * sig)),
        )
    keep = 1.0 - _clip(nostril, 0.0, 1.0)
    return rel, skin * keep, column * keep, groove * keep, upper * keep, keep


def geometry_displacement(h, w, region, params, pose_gate=1.0):
    """Sampling displacement for shorten + width. Zeros on the bridge.

    ``pose_gate`` is the frontal weight from the midline pose check, in 0..1.
    """
    params = params.clamped()
    pose = float(_clip(pose_gate, 0.0, 1.0))
    atten = region["atten"] * pose
    if abs(params.shorten) < 1e-6 and abs(params.width) < 1e-6:
        return None
    if atten < 0.02:
        return None
    window = _grids(h, w, region)
    if window is None:
        return None
    (y0, y1, x0, x1), xs, ys, lat, ver = window
    rel, skin, _column, _groove, _upper, keep = _column_weights(lat, ver, region)

    height = float(region["height"])
    v_base = float(region["v_base"])
    v_lip = float(region["v_lip"])
    span = max(v_lip - v_base, 1.0)
    t = _smoothstep((ver - np.float32(v_base)) / np.float32(span))
    hold_end = v_lip + 0.22 * height
    fall_end = v_lip + 0.50 * height
    hold = 1.0 - _smoothstep(
        (ver - np.float32(hold_end)) / np.float32(max(fall_end - hold_end, 1.0))
    )
    # Shorten is a fraction of philtrum height, not face height.
    amount = float(params.shorten) * height * atten
    up = amount * t * hold

    half = float(region["half"])
    lat_gate = 1.0 - _smoothstep(
        (np.abs(rel) - np.float32(half)) / np.float32(max(0.45 * half, 2.0))
    )
    # Width is a signed scale of the philtrum skin only. The lip border
    # (where ``skin`` is already 0) does not move, so the cupid's bow stays.
    content_axis = rel * np.float32(params.width * atten) * skin

    # Nostrils and anything outside the feather stay put.
    up = up * lat_gate * keep
    content_axis = content_axis * keep

    down = region["down"]
    axis = region["axis"]
    # Content moves up (toward the nose) by ``up`` and sideways by content_axis.
    # Remap samples the source, so the stored field is the opposite.
    disp_x = np.zeros((h, w), dtype=np.float32)
    disp_y = np.zeros((h, w), dtype=np.float32)
    disp_x[y0:y1, x0:x1] = (
        up * np.float32(down[0]) - content_axis * np.float32(axis[0])
    ).astype(np.float32)
    disp_y[y0:y1, x0:x1] = (
        up * np.float32(down[1]) - content_axis * np.float32(axis[1])
    ).astype(np.float32)
    if float(np.max(np.abs(disp_x))) < 1e-4 and float(np.max(np.abs(disp_y))) < 1e-4:
        return None
    return disp_x, disp_y


def _budget(params):
    """Shared cap so soften, flatten, and shadow cannot stack into a wash."""
    p = params.clamped()
    weighted = 0.45 * p.soften + 0.40 * p.flatten + 0.50 * p.shadow_reduce
    return float(min(_PHOTO_BUDGET, 3.0 + 22.0 * weighted))


def apply_photometric(image, region, params):
    """Return (image, max_abs_delta_L). Image is unchanged when strengths are 0."""
    params = params.clamped()
    if params.soften < 1e-6 and params.flatten < 1e-6 and params.shadow_reduce < 1e-6:
        return image, 0.0
    h, w = image.shape[:2]
    window = _grids(h, w, region)
    if window is None:
        return image, 0.0
    (y0, y1, x0, x1), _xs, _ys, lat, ver = window
    _rel, skin, column, groove, upper, keep = _column_weights(lat, ver, region)
    roi = image[y0:y1, x0:x1]
    if roi.size == 0:
        return image, 0.0
    lab = cv2.cvtColor(roi, cv2.COLOR_BGR2LAB)
    L = lab[:, :, 0].astype(np.float32)
    height = float(region["height"])
    # Three scales, on purpose: pores sit below sig_ridge, the two philtrum
    # columns sit between sig_ridge and sig_groove, the central valley sits
    # between sig_groove and sig_shade, and the under-nose shadow is sig_shade.
    sig_shade = max(height * 0.48, 2.2)
    sig_groove = max(height * 0.20, 1.5)
    sig_ridge = max(height * 0.09, 1.0)
    shade = cv2.GaussianBlur(L, (0, 0), sig_shade)
    groove_band = cv2.GaussianBlur(L, (0, 0), sig_groove)
    ridge_band = cv2.GaussianBlur(L, (0, 0), sig_ridge)
    ridges = ridge_band - groove_band
    dent = np.minimum(groove_band - shade, 0.0)

    atten = float(region["atten"])
    # Soften damps column ridges only. L - ridge_band (pores, noise) is kept.
    delta = np.zeros(L.shape, dtype=np.float32)
    if params.soften > 0.0:
        delta += -ridges * np.float32(params.soften * 0.65 * atten) * column
    if params.flatten > 0.0:
        # Lift only the dark valley. Bright skin is not pushed down.
        delta += -dent * np.float32(params.flatten * 1.35 * atten) * groove
    if params.shadow_reduce > 0.0:
        # Broad skin reference minus the pixel, then smoothed so pores and
        # nostril edges are not filled in. Only the soft under-nose shadow
        # remains, and only inside the upper-philtrum mask.
        broad = cv2.GaussianBlur(L, (0, 0), sig_shade * 1.6)
        raw = _clip(broad - L, 0.0, 18.0)
        deficit = cv2.GaussianBlur(raw, (0, 0), max(height * 0.12, 1.2))
        delta += deficit * np.float32(params.shadow_reduce * 0.70 * atten) * upper

    delta *= keep
    # Kill any residual on the lip side of the vermilion border.
    below_lip = ver > np.float32(region["v_lip"] - 0.04 * height)
    delta = np.where(below_lip, 0.0, delta)

    budget = _budget(params)
    peak = float(np.max(np.abs(delta))) if delta.size else 0.0
    if peak > budget > 0.0:
        delta *= budget / peak
        peak = budget
    changed = np.abs(delta) > 0.35
    if peak < 0.05 or not np.any(changed):
        return image, 0.0
    # Write only the pixels we actually corrected. A full LAB round-trip
    # would shift nostril and lip colors that the mask meant to leave alone.
    lab[:, :, 0] = _clip(L + delta, 0, 255).astype(np.uint8)
    converted = cv2.cvtColor(lab, cv2.COLOR_LAB2BGR)
    out = image.copy()
    roi_out = out[y0:y1, x0:x1]
    roi_out[changed] = converted[changed]
    return out, peak


def _debug_view(before, after, region, info):
    h, w = before.shape[:2]
    window = _grids(h, w, region)
    if window is None:
        return None
    (y0, y1, x0, x1), _xs, _ys, lat, ver = window
    _rel, skin, _c, _g, _u, _k = _column_weights(lat, ver, region)
    a = before[y0:y1, x0:x1]
    b = after[y0:y1, x0:x1]
    tint = a.copy()
    tint[:, :, 1] = _clip(tint[:, :, 1].astype(np.int16) + (skin * 80).astype(np.int16), 0, 255).astype(np.uint8)
    pair = np.concatenate([tint, b], axis=1)
    return {
        "preview": pair,
        "confidence": info["confidence"],
        "atten": info["atten"],
        "influence_max": float(skin.max()) if skin.size else 0.0,
        "photo_max": info["photo_max"],
        "disp_max": info["disp_max"],
    }


def _emit(image, disp, landmarks, lip, pose_gate, instrument_scope=None):
    """One resample, with LIPTRIX composed onto ``disp`` when it is active."""
    from dot.simswap.util.liptrix import lip_is_active, render_lips
    if lip_is_active(lip):
        return run_stage(instrument_scope, "lip_render_total", render_lips,
                         image, landmarks, lip, pose_gate=pose_gate, base_disp=disp, instrument_scope=instrument_scope)
    if disp is None:
        return image
    dx, dy = disp
    h, w = image.shape[:2]
    full_y, full_x = _full_grid(h, w)
    return run_stage(
        instrument_scope, "mouth_shared_remap", cv2.remap,
        image, full_x + dx, full_y + dy,
        interpolation=cv2.INTER_LINEAR, borderMode=cv2.BORDER_REFLECT_101,
    )


def refine_philtrum(image, landmarks, params, pose_gate=1.0, extra_disp=None, lip=None, instrument_scope=None):
    """Photometric pass, then one remap of philtrum plus optional extra displacement.

    ``extra_disp`` is an optional (disp_x, disp_y) pair already in sampling
    convention, so midline alignment and PHILTRIX share a single resample.
    Returns the image. When ``params.debug`` is set, ``params.debug_view``
    receives the diagnostic dict and nothing is drawn onto the image.
    """
    from dot.simswap.util.liptrix import lip_is_active
    if image is None or (not philtrum_is_active(params) and not lip_is_active(lip)):
        if extra_disp is None:
            return image
        disp_x, disp_y = extra_disp
    else:
        if not philtrum_is_active(params):
            return _emit(image, extra_disp, landmarks, lip, pose_gate, instrument_scope=instrument_scope)
        caller = params
        params = params.clamped()
        region = run_stage(instrument_scope, "philtrum_analyze", analyze_philtrum, landmarks)
        if region is None:
            if caller.debug:
                caller.debug_view = {"confidence": 0.0, "atten": 0.0, "preview": None,
                                     "influence_max": 0.0, "photo_max": 0.0, "disp_max": 0.0}
            if extra_disp is None:
                return _emit(image, None, landmarks, lip, pose_gate, instrument_scope=instrument_scope)
            disp_x, disp_y = extra_disp
            region = None
        else:
            before = image if caller.debug else None
            image, photo_max = run_stage(instrument_scope, "philtrum_photometric", apply_photometric, image, region, params)
            geom = run_stage(instrument_scope, "philtrum_geometry", geometry_displacement,
                             image.shape[0], image.shape[1], region, params, pose_gate)
            if extra_disp is None and geom is None:
                if caller.debug and before is not None:
                    caller.debug_view = _debug_view(before, image, region, {
                        "confidence": region["confidence"],
                        "atten": region["atten"],
                        "photo_max": photo_max,
                        "disp_max": 0.0,
                    })
                return _emit(image, None, landmarks, lip, pose_gate, instrument_scope=instrument_scope)
            if geom is None:
                disp_x, disp_y = extra_disp
            elif extra_disp is None:
                disp_x, disp_y = geom
            else:
                disp_x = extra_disp[0] + geom[0]
                disp_y = extra_disp[1] + geom[1]
            disp_peak = float(max(np.max(np.abs(disp_x)), np.max(np.abs(disp_y))))
            warped = _emit(image, (disp_x, disp_y), landmarks, lip, pose_gate, instrument_scope=instrument_scope)
            if caller.debug and before is not None:
                caller.debug_view = _debug_view(before, warped, region, {
                    "confidence": region["confidence"],
                    "atten": region["atten"],
                    "photo_max": photo_max,
                    "disp_max": disp_peak,
                })
            return warped

    return _emit(image, (disp_x, disp_y), landmarks, lip, pose_gate, instrument_scope=instrument_scope)
