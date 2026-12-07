#!/usr/bin/env python3
"""LIPTRIX: localized lip refinement on the swapped face crop.

Width, fullness, Cupid's bow, and corner lift are a displacement field in
the same face axes PHILTRIX uses. Edge softening is photometric and runs
after the geometric remap. All zeros leave the image unchanged.

Displacement is composed with an optional PHILTRIX field by function
composition, not by adding the two fields: the lip warp is defined on the
mouth after PHILTRIX has moved it, then the philtrum warp is sampled at
that location.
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

from dot.simswap.util.philtrix import _frame, _lat, _smoothstep, _ver
from dot.fluxscope import run_stage

PRESETS = {
    "off": {
        "lip_width": 0.0,
        "lip_upper_fullness": 0.0,
        "lip_lower_fullness": 0.0,
        "lip_cupid_definition": 0.0,
        "lip_corner_lift": 0.0,
        "lip_edge_soften": 0.0,
    },
    "natural": {
        "lip_width": 0.0,
        "lip_upper_fullness": -0.025,
        "lip_lower_fullness": -0.040,
        "lip_cupid_definition": 0.0,
        "lip_corner_lift": 0.0,
        "lip_edge_soften": 0.025,
    },
    "delicate": {
        "lip_width": -0.015,
        "lip_upper_fullness": -0.040,
        "lip_lower_fullness": -0.065,
        "lip_cupid_definition": 0.025,
        "lip_corner_lift": 0.010,
        "lip_edge_soften": 0.05,
    },
    "petite": {
        "lip_width": -0.045,
        "lip_upper_fullness": -0.085,
        "lip_lower_fullness": -0.120,
        "lip_cupid_definition": 0.035,
        "lip_corner_lift": 0.005,
        "lip_edge_soften": 0.05,
    },
    "full": {
        "lip_width": 0.015,
        "lip_upper_fullness": 0.080,
        "lip_lower_fullness": 0.100,
        "lip_cupid_definition": 0.020,
        "lip_corner_lift": 0.005,
        "lip_edge_soften": 0.025,
    },
}

_LM_CORNER_L = 61
_LM_CORNER_R = 291
_LM_OUTER_U = 0
_LM_OUTER_L = 17
_LM_INNER_U = 13
_LM_INNER_L = 14
_LM_PEAK_L = 37
_LM_PEAK_R = 267

# Inward fullness cannot consume more than this fraction of vermilion thickness.
_MIN_THICKNESS_KEEP = 0.55
# Neighboring samples of the composed map must stay ordered.
_MAX_SLOPE = 0.70
_EDGE_L_CAP = 6.0


@dataclass
class LipParams:
    width: float = 0.0
    upper_fullness: float = 0.0
    lower_fullness: float = 0.0
    cupid_definition: float = 0.0
    corner_lift: float = 0.0
    edge_soften: float = 0.0
    debug: bool = False
    debug_view: object = None

    def clamped(self) -> "LipParams":
        return LipParams(
            width=float(_clip(self.width, -0.15, 0.15)),
            upper_fullness=float(_clip(self.upper_fullness, -0.25, 0.25)),
            lower_fullness=float(_clip(self.lower_fullness, -0.25, 0.25)),
            cupid_definition=float(_clip(self.cupid_definition, -0.15, 0.15)),
            corner_lift=float(_clip(self.corner_lift, -0.08, 0.08)),
            edge_soften=float(_clip(self.edge_soften, 0.0, 0.30)),
            debug=bool(self.debug),
        )

    def active(self) -> bool:
        p = self.clamped()
        return (
            abs(p.width) > 1e-6
            or abs(p.upper_fullness) > 1e-6
            or abs(p.lower_fullness) > 1e-6
            or abs(p.cupid_definition) > 1e-6
            or abs(p.corner_lift) > 1e-6
            or p.edge_soften > 1e-6
        )

    def geometry_active(self) -> bool:
        p = self.clamped()
        return (
            abs(p.width) > 1e-6
            or abs(p.upper_fullness) > 1e-6
            or abs(p.lower_fullness) > 1e-6
            or abs(p.cupid_definition) > 1e-6
            or abs(p.corner_lift) > 1e-6
        )


def lip_is_active(params) -> bool:
    return params is not None and params.active()


def _near(point, anchor, origin, axis, down, reach):
    return (
        abs(_lat(point, origin, axis) - _lat(anchor, origin, axis)) < reach
        and abs(_ver(point, origin, down) - _ver(anchor, origin, down)) < reach
    )


def analyze_mouth(landmarks):
    """Mouth frame, or None when the corners cannot define a mouth.

    Fine controls (fullness, Cupid's bow) are marked unsupported when the
    inner lip or the bow peaks are missing, instead of inventing them.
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
    corner_l = xy[_LM_CORNER_L]
    corner_r = xy[_LM_CORNER_R]
    mouth_w = abs(_lat(corner_r, origin, axis) - _lat(corner_l, origin, axis))
    if mouth_w < 0.20 * eye_dist:
        return None
    mid_lat = 0.5 * (
        _lat(corner_l, origin, axis) + _lat(corner_r, origin, axis)
    )
    outer_u = xy[_LM_OUTER_U]
    outer_l = xy[_LM_OUTER_L]
    reach = 0.70 * mouth_w
    if not _near(outer_u, corner_l, origin, axis, down, reach):
        return None

    inner_u = xy[_LM_INNER_U]
    inner_l = xy[_LM_INNER_L]
    peak_l = xy[_LM_PEAK_L]
    peak_r = xy[_LM_PEAK_R]
    fine = (
        _near(inner_u, outer_u, origin, axis, down, reach)
        and _near(inner_l, outer_l, origin, axis, down, reach)
        and _near(peak_l, outer_u, origin, axis, down, reach)
        and _near(peak_r, outer_u, origin, axis, down, reach)
    )
    t_up = _ver(inner_u, origin, down) - _ver(outer_u, origin, down)
    t_lo = _ver(outer_l, origin, down) - _ver(inner_l, origin, down)
    fine_upper = bool(fine and t_up >= 2.0)
    fine_lower = bool(fine and t_lo >= 2.0)
    # Cap inward travel so the outer contour cannot cross the inner one.
    if fine_upper:
        t_up = float(t_up)
    else:
        t_up = 0.0
    if fine_lower:
        t_lo = float(t_lo)
    else:
        t_lo = 0.0

    gap = max(_ver(inner_l, origin, down) - _ver(inner_u, origin, down), 0.0) if fine else 0.0
    open_ratio = gap / mouth_w
    corner_v = 0.5 * (
        _ver(corner_l, origin, down) + _ver(corner_r, origin, down)
    )
    # Corners sitting above the upper-lip center means the smile is already there.
    smile = max(_ver(outer_u, origin, down) - corner_v, 0.0) / mouth_w
    corner_atten = float(
        (1.0 - _smoothstep((open_ratio - 0.10) / 0.14))
        * (1.0 - _smoothstep((smile - 0.06) / 0.08))
    )
    # Ordinary speech keeps fullness. A very open or pursed mouth backs off.
    fullness_atten = float(1.0 - 0.70 * _smoothstep((open_ratio - 0.28) / 0.18))
    pursed = float(_smoothstep(((0.42 * eye_dist) - mouth_w) / (0.12 * eye_dist)))
    width_atten = float(1.0 - 0.55 * pursed)
    confidence = 1.0 if fine else 0.7

    return {
        "origin": origin,
        "axis": axis,
        "down": down,
        "eye_dist": float(eye_dist),
        "mouth_w": float(mouth_w),
        "mid_lat": float(mid_lat),
        "v_outer_u": _ver(outer_u, origin, down),
        "v_inner_u": _ver(inner_u, origin, down) if fine_upper else _ver(outer_u, origin, down),
        "v_inner_l": _ver(inner_l, origin, down) if fine_lower else _ver(outer_l, origin, down),
        "v_outer_l": _ver(outer_l, origin, down),
        "lat_outer_u": _lat(outer_u, origin, axis),
        "t_up": t_up,
        "t_lo": t_lo,
        "fine_upper": fine_upper,
        "fine_lower": fine_lower,
        "peak_l": peak_l,
        "peak_r": peak_r,
        "notch": outer_u,
        "corner_l": corner_l,
        "corner_r": corner_r,
        "corner_atten": float(_clip(corner_atten, 0.0, 1.0)),
        "fullness_atten": float(_clip(fullness_atten, 0.0, 1.0)),
        "width_atten": float(_clip(width_atten, 0.0, 1.0)),
        "open_ratio": float(open_ratio),
        "smile": float(smile),
        "confidence": float(confidence),
    }


def _window(h, w, mouth):
    cl = mouth["corner_l"]
    cr = mouth["corner_r"]
    pad = max(mouth["mouth_w"] * 0.55, mouth["t_up"] + mouth["t_lo"] + 8.0, 10.0)
    top = min(mouth["v_outer_u"], mouth["v_outer_l"])
    bot = max(mouth["v_outer_u"], mouth["v_outer_l"])
    origin = mouth["origin"]
    down = mouth["down"]
    # Convert the vertical span back toward pixel bounds with a loose pad.
    ys = [
        cl[1], cr[1],
        origin[1] + down[1] * (top - pad),
        origin[1] + down[1] * (bot + pad),
    ]
    xs = [cl[0], cr[0]]
    x0 = int(max(0, np.floor(min(xs) - pad)))
    x1 = int(min(w, np.ceil(max(xs) + pad)))
    y0 = int(max(0, np.floor(min(ys) - 4)))
    y1 = int(min(h, np.ceil(max(ys) + 4)))
    if x1 - x0 < 4 or y1 - y0 < 4:
        return None
    yy, xx = np.mgrid[y0:y1, x0:x1].astype(np.float32)
    dx = xx - np.float32(origin[0])
    dy = yy - np.float32(origin[1])
    axis = mouth["axis"]
    lat = dx * np.float32(axis[0]) + dy * np.float32(axis[1])
    ver = dx * np.float32(down[0]) + dy * np.float32(down[1])
    return (y0, y1, x0, x1), lat, ver


def _sample_disp(disp, x, y):
    if disp is None:
        return 0.0, 0.0
    dx, dy = disp
    h, w = dx.shape
    if not (0.0 <= x < w - 1 and 0.0 <= y < h - 1):
        return 0.0, 0.0
    x0, y0 = int(np.floor(x)), int(np.floor(y))
    tx, ty = x - x0, y - y0
    def bilerp(field):
        return (
            field[y0, x0] * (1 - tx) * (1 - ty)
            + field[y0, x0 + 1] * tx * (1 - ty)
            + field[y0 + 1, x0] * (1 - tx) * ty
            + field[y0 + 1, x0 + 1] * tx * ty
        )
    return float(bilerp(dx)), float(bilerp(dy))


def shift_mouth_landmarks(landmarks, philtrum_disp):
    """Move lip landmarks by the PHILTRIX content motion at each point.

    Sampling displacement ``d`` sends a source feature to source - d, so the
    content offset is ``-d``. Only lip indices move. Eyes stay put.
    """
    pts = np.asarray(landmarks, dtype=np.float64).copy()
    if philtrum_disp is None:
        return pts
    indices = (
        _LM_CORNER_L, _LM_CORNER_R, _LM_OUTER_U, _LM_OUTER_L,
        _LM_INNER_U, _LM_INNER_L, _LM_PEAK_L, _LM_PEAK_R,
        40, 39, 185, 267, 269, 270, 409, 84, 17, 314, 181, 91, 146,
    )
    for i in indices:
        if i >= pts.shape[0]:
            continue
        sx, sy = _sample_disp(philtrum_disp, pts[i, 0], pts[i, 1])
        pts[i, 0] -= sx
        pts[i, 1] -= sy
    return pts


def geometry_displacement(h, w, mouth, params, pose_gate=1.0):
    """Sampling displacement for the lip controls. None when nothing moves."""
    params = params.clamped()
    pose = float(_clip(pose_gate, 0.0, 1.0))
    if pose < 0.05:
        return None
    window = _window(h, w, mouth)
    if window is None:
        return None
    (y0, y1, x0, x1), lat, ver = window
    rel = lat - np.float32(mouth["mid_lat"])
    half = np.float32(0.5 * mouth["mouth_w"])
    t_up = float(mouth["t_up"])
    t_lo = float(mouth["t_lo"])
    v_ou = float(mouth["v_outer_u"])
    v_iu = float(mouth["v_inner_u"])
    v_il = float(mouth["v_inner_l"])
    v_ol = float(mouth["v_outer_l"])

    ribbon = 1.0 - _smoothstep((np.abs(rel) - half) / np.float32(max(0.28 * half, 3.0)))
    # Aperture (between the inner lips) keeps most of its pixels, so teeth
    # are not stretched with the corners.
    if mouth["fine_upper"] and mouth["fine_lower"] and v_il > v_iu + 1.0:
        aperture = _smoothstep((ver - np.float32(v_iu)) / np.float32(max(v_il - v_iu, 1.0)))
        aperture = aperture * (1.0 - _smoothstep((ver - np.float32(v_il)) / np.float32(max((v_il - v_iu) * 0.35, 1.0))))
    else:
        aperture = np.zeros(lat.shape, dtype=np.float32)

    content_down = np.zeros(lat.shape, dtype=np.float32)
    content_lat = np.zeros(lat.shape, dtype=np.float32)

    fa = mouth["fullness_atten"] * mouth["confidence"] * pose
    if mouth["fine_upper"] and abs(params.upper_fullness) > 1e-6:
        # 0 on the outer contour, 1 on the inner. Inward travel stops at
        # _MIN_THICKNESS_KEEP so the contours cannot cross.
        inward = min(abs(min(params.upper_fullness, 0.0)), 1.0 - _MIN_THICKNESS_KEEP)
        signed = params.upper_fullness if params.upper_fullness >= 0.0 else -inward
        travel = signed * t_up * fa
        s = (ver - np.float32(v_ou)) / np.float32(t_up)
        lip = _clip(1.0 - s, 0.0, 1.0) * _smoothstep((s + 0.55) / 0.55)
        skin = _smoothstep((np.float32(v_ou) - ver) / np.float32(max(0.45 * t_up, 1.5)))
        skin = skin * (1.0 - _smoothstep((np.float32(v_ou - 0.15 * t_up) - ver) / np.float32(max(0.55 * t_up, 2.0))))
        weight = np.maximum(lip, skin * 0.65) * ribbon * (1.0 - aperture)
        # Negative fullness moves the outer lip toward the inner lip (+down).
        content_down = content_down + np.float32(-travel) * weight

    if mouth["fine_lower"] and abs(params.lower_fullness) > 1e-6:
        inward = min(abs(min(params.lower_fullness, 0.0)), 1.0 - _MIN_THICKNESS_KEEP)
        signed = params.lower_fullness if params.lower_fullness >= 0.0 else -inward
        travel = signed * t_lo * fa
        s = (np.float32(v_ol) - ver) / np.float32(t_lo)
        lip = _clip(1.0 - s, 0.0, 1.0) * _smoothstep((s + 0.55) / 0.55)
        skin = _smoothstep((ver - np.float32(v_ol)) / np.float32(max(0.45 * t_lo, 1.5)))
        skin = skin * (1.0 - _smoothstep((ver - np.float32(v_ol + 0.70 * t_lo)) / np.float32(max(0.45 * t_lo, 2.0))))
        weight = np.maximum(lip, skin * 0.55) * ribbon * (1.0 - aperture)
        content_down = content_down + np.float32(travel) * weight

    if abs(params.width) > 1e-6:
        span = max(v_ol - v_ou, t_up + t_lo, 4.0)
        band = _smoothstep((ver - np.float32(v_ou - 0.35 * span)) / np.float32(0.25 * span))
        band = band * (1.0 - _smoothstep((ver - np.float32(v_ol + 0.20 * span)) / np.float32(0.30 * span)))
        gate = band * ribbon * (1.0 - 0.70 * aperture)
        content_lat = content_lat + rel * np.float32(params.width * mouth["width_atten"] * pose) * gate

    if mouth["fine_upper"] and abs(params.cupid_definition) > 1e-6:
        amp = params.cupid_definition * t_up * fa
        sep = max(abs(_lat(mouth["peak_r"], mouth["origin"], mouth["axis"])
                      - _lat(mouth["peak_l"], mouth["origin"], mouth["axis"])), 4.0)
        sig = max(0.22 * sep, 2.5)
        peaks = np.zeros(lat.shape, dtype=np.float32)
        for peak in (mouth["peak_l"], mouth["peak_r"]):
            plat = _lat(peak, mouth["origin"], mouth["axis"])
            pver = _ver(peak, mouth["origin"], mouth["down"])
            peaks = np.maximum(peaks, np.exp(
                -((lat - np.float32(plat)) ** 2 + (ver - np.float32(pver)) ** 2)
                / np.float32(2.0 * sig * sig)
            ))
        notch_lat = np.float32(mouth["lat_outer_u"])
        notch = np.exp(
            -((lat - notch_lat) ** 2) / np.float32(2.0 * (0.55 * sig) ** 2)
            - ((ver - np.float32(v_ou)) ** 2) / np.float32(2.0 * max(t_up, 2.0) ** 2)
        )
        # Peaks rise, the notch stays relatively low. Not a uniform thickening.
        bow = peaks - 0.55 * notch
        content_down = content_down + np.float32(-amp) * bow * ribbon

    if abs(params.corner_lift) > 1e-6 and mouth["corner_atten"] > 0.02:
        lift = params.corner_lift * mouth["mouth_w"] * mouth["corner_atten"] * pose
        sig_c = max(0.16 * mouth["mouth_w"], 3.0)
        corners = np.zeros(lat.shape, dtype=np.float32)
        v_c = 0.5 * (v_ou + v_ol)
        for corner in (mouth["corner_l"], mouth["corner_r"]):
            clat = _lat(corner, mouth["origin"], mouth["axis"])
            corners = np.maximum(corners, np.exp(
                -((lat - np.float32(clat)) ** 2) / np.float32(2.0 * sig_c * sig_c)
                - ((ver - np.float32(v_c)) ** 2) / np.float32(2.0 * (0.55 * mouth["mouth_w"]) ** 2)
            ))
        # Positive lift moves the corner toward the nose (negative down).
        content_down = content_down + np.float32(-lift) * corners

    if float(np.max(np.abs(content_down))) < 1e-4 and float(np.max(np.abs(content_lat))) < 1e-4:
        return None

    down = mouth["down"]
    axis = mouth["axis"]
    disp_x = np.zeros((h, w), dtype=np.float32)
    disp_y = np.zeros((h, w), dtype=np.float32)
    disp_x[y0:y1, x0:x1] = (
        -content_lat * np.float32(axis[0]) - content_down * np.float32(down[0])
    )
    disp_y[y0:y1, x0:x1] = (
        -content_lat * np.float32(axis[1]) - content_down * np.float32(down[1])
    )
    return disp_x, disp_y


def _max_slope(dx, dy):
    sx = float(np.max(np.abs(np.diff(dx, axis=1)))) if dx.shape[1] > 1 else 0.0
    sy = float(np.max(np.abs(np.diff(dy, axis=0)))) if dy.shape[0] > 1 else 0.0
    return max(sx, sy)


def _scale_until_smooth(dx, dy, limit):
    """Shrink a lip field until its own sampling slope cannot fold the map."""
    for _ in range(6):
        if _max_slope(dx, dy) <= limit:
            break
        dx = dx * np.float32(0.65)
        dy = dy * np.float32(0.65)
    return dx, dy


def compose_displacements(base, lip, limit=_MAX_SLOPE):
    """Compose sampling maps: look up the base warp at the lip-warped point.

    The lip field is scaled until it cannot fold on its own. The composed
    slope is not required to be flatter than the base field it was given.
    """
    if lip is None:
        return base
    lx, ly = _scale_until_smooth(lip[0], lip[1], limit)
    if base is None:
        return lx, ly
    h, w = base[0].shape
    xs = (np.arange(w, dtype=np.float32)[None, :] + lx).astype(np.float32)
    ys = (np.arange(h, dtype=np.float32)[:, None] + ly).astype(np.float32)
    sx = cv2.remap(base[0], xs, ys, cv2.INTER_LINEAR, borderMode=cv2.BORDER_CONSTANT)
    sy = cv2.remap(base[1], xs, ys, cv2.INTER_LINEAR, borderMode=cv2.BORDER_CONSTANT)
    return (lx + sx).astype(np.float32), (ly + sy).astype(np.float32)


def _remap(image, disp):
    if disp is None:
        return image
    dx, dy = disp
    if float(np.max(np.abs(dx))) < 1e-4 and float(np.max(np.abs(dy))) < 1e-4:
        return image
    h, w = image.shape[:2]
    full_y, full_x = _full_grid(h, w)
    return cv2.remap(
        image, full_x + dx, full_y + dy,
        interpolation=cv2.INTER_LINEAR, borderMode=cv2.BORDER_REFLECT_101,
    )


def soften_edges(image, mouth, params):
    """Reduce vermilion-border contrast. Does not shift the lip color's mean."""
    params = params.clamped()
    if params.edge_soften < 1e-6 or mouth is None:
        return image, 0.0
    if not mouth["fine_upper"]:
        return image, 0.0
    h, w = image.shape[:2]
    window = _window(h, w, mouth)
    if window is None:
        return image, 0.0
    (y0, y1, x0, x1), lat, ver = window
    t_up = max(mouth["t_up"], 2.0)
    v_ou = mouth["v_outer_u"]
    # A thin ring on the outer upper and lower borders, not the mouth cavity.
    ring_u = np.exp(-((ver - np.float32(v_ou)) ** 2) / np.float32(2.0 * (0.28 * t_up) ** 2))
    ring_l = np.exp(-((ver - np.float32(mouth["v_outer_l"])) ** 2) / np.float32(2.0 * (0.28 * max(mouth["t_lo"], 2.0)) ** 2))
    half = 0.5 * mouth["mouth_w"]
    rel = np.abs(lat - np.float32(mouth["mid_lat"]))
    lateral = 1.0 - _smoothstep((rel - np.float32(half * 0.92)) / np.float32(max(0.12 * half, 2.0)))
    # Stay off the aperture.
    if mouth["fine_lower"]:
        cavity = _smoothstep((ver - np.float32(mouth["v_inner_u"] + 0.3)) / 1.5)
        cavity = cavity * (1.0 - _smoothstep((ver - np.float32(mouth["v_inner_l"] - 0.3)) / 1.5))
    else:
        cavity = 0.0
    mask = (ring_u + ring_l) * lateral * (1.0 - cavity)
    mask = _clip(mask, 0.0, 1.0)
    roi = image[y0:y1, x0:x1]
    lab = cv2.cvtColor(roi, cv2.COLOR_BGR2LAB)
    L = lab[:, :, 0].astype(np.float32)
    blur = cv2.GaussianBlur(L, (0, 0), 1.15)
    delta = -(L - blur) * mask * np.float32(params.edge_soften * 0.85)
    if float(mask.sum()) > 1.0:
        delta -= float((delta * mask).sum() / mask.sum()) * mask
    peak = float(np.max(np.abs(delta))) if delta.size else 0.0
    if peak > _EDGE_L_CAP:
        delta *= _EDGE_L_CAP / peak
        peak = _EDGE_L_CAP
    changed = np.abs(delta) > 0.35
    if peak < 0.05 or not np.any(changed):
        return image, 0.0
    lab[:, :, 0] = _clip(L + delta, 0, 255).astype(np.uint8)
    converted = cv2.cvtColor(lab, cv2.COLOR_LAB2BGR)
    out = image.copy()
    view = out[y0:y1, x0:x1]
    view[changed] = converted[changed]
    return out, peak


def render_lips(image, landmarks, params, pose_gate=1.0, base_disp=None, instrument_scope=None):
    """Compose LIPTRIX onto an optional PHILTRIX/midline field and remap once.

    Sets ``params.debug_view`` when debug is on. The returned image is never
    painted with the diagnostic overlay.
    """
    if image is None or not lip_is_active(params):
        return _remap(image, base_disp)
    caller = params
    params = params.clamped()
    shifted = run_stage(instrument_scope, "lip_landmark_shift", shift_mouth_landmarks, landmarks, base_disp)
    mouth = run_stage(instrument_scope, "lip_analyze", analyze_mouth, shifted if base_disp is not None else landmarks)
    if mouth is None:
        if caller.debug:
            caller.debug_view = {
                "confidence": 0.0, "corner_atten": 0.0, "fullness_atten": 0.0,
                "preview": None, "photo_max": 0.0, "disp_max": 0.0, "budget": 0.0,
            }
        return _remap(image, base_disp)
    before = image if caller.debug else None
    lip_disp = (run_stage(instrument_scope, "lip_geometry", geometry_displacement,
                          image.shape[0], image.shape[1], mouth, params, pose_gate)
                if params.geometry_active() else None)
    composed = run_stage(instrument_scope, "lip_compose", compose_displacements, base_disp, lip_disp)
    warped = run_stage(instrument_scope, "lip_remap", _remap, image, composed)
    # Edge mask follows the post-PHILTRIX mouth, which is where the border lands.
    warped, photo_max = run_stage(instrument_scope, "lip_edge_soften", soften_edges, warped, mouth, params)
    disp_max = 0.0 if composed is None else float(max(np.max(np.abs(composed[0])), np.max(np.abs(composed[1]))))
    slope = 0.0 if composed is None else _max_slope(*composed)
    if caller.debug and before is not None:
        caller.debug_view = {
            "confidence": mouth["confidence"],
            "corner_atten": mouth["corner_atten"],
            "fullness_atten": mouth["fullness_atten"],
            "open_ratio": mouth["open_ratio"],
            "smile": mouth["smile"],
            "fine_upper": mouth["fine_upper"],
            "fine_lower": mouth["fine_lower"],
            "photo_max": photo_max,
            "disp_max": disp_max,
            "budget": slope / _MAX_SLOPE if _MAX_SLOPE else 0.0,
            "preview": _preview(before, warped, mouth),
        }
    return warped


def _preview(before, after, mouth):
    h, w = before.shape[:2]
    window = _window(h, w, mouth)
    if window is None:
        return None
    (y0, y1, x0, x1), _latg, _ver = window
    a = before[y0:y1, x0:x1]
    b = after[y0:y1, x0:x1]
    return np.concatenate([a, b], axis=1)
