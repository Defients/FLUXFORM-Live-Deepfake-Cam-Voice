"""COSMETRIX real-time cosmetic compositor.

Local, deterministic OpenCV/NumPy rendering over final facial geometry. The
engine never performs a second face inference pass; callers supply the current
468-point landmark array in the same coordinate space as ``frame``.
"""
from collections import Counter, defaultdict, deque
import math
import os
import time

import cv2
import numpy as np


OVAL = (10, 338, 297, 332, 284, 251, 389, 356, 454, 323, 361, 288, 397,
        365, 379, 378, 400, 377, 152, 148, 176, 149, 150, 136, 172, 58,
        132, 93, 234, 127, 162, 21, 54, 103, 67, 109)
LIPS_OUTER = (61, 185, 40, 39, 37, 0, 267, 269, 270, 409, 291, 375,
              321, 405, 314, 17, 84, 181, 91, 146)
LIPS_INNER = (78, 191, 80, 81, 82, 13, 312, 311, 310, 415, 308,
              324, 318, 402, 317, 14, 87, 178, 88, 95)
EYES = (
    ((33, 246, 161, 160, 159, 158, 157, 173, 133),
     (33, 7, 163, 144, 145, 153, 154, 155, 133),
     (70, 63, 105, 66, 107)),
    ((263, 466, 388, 387, 386, 385, 384, 398, 362),
     (263, 249, 390, 373, 374, 380, 381, 382, 362),
     (300, 293, 334, 296, 336)),
)
PROTECTED = (
    (33, 133, 159, 145, 160, 144, 161, 163, 158, 153, 157, 154),
    (362, 263, 386, 374, 385, 380, 387, 373, 388, 390, 384, 381),
    (70, 63, 105, 66, 107, 46, 53, 52, 65, 55),
    (336, 296, 334, 293, 300, 285, 295, 282, 283, 276),
    (61, 0, 291, 17, 185, 409, 375, 146, 84, 314),
    (98, 97, 2, 326, 327, 164),
)

# Five o'clock geometry.  The beard region follows the jaw oval from the right
# sideburn down around the chin to the left sideburn and closes across the
# upper-lip contour, giving a conservative cheek line.  The mustache band sits
# between the nose underside and the upper lip.  Lips and the nose protection
# group are cut out as holes so neither painted pigment nor stubble removal
# reaches the vermilion, oral cavity or nose.  The same zone is the removal
# domain: camera stubble is cleared only where this mask is live.
STUBBLE_SKIN_REFERENCE = (50, 280, 117, 346)
STUBBLE_BEARD_CHAIN = (454, 323, 361, 288, 397, 365, 379, 378, 400, 377, 152,
                       148, 176, 149, 150, 136, 172, 58, 132, 93, 234)
STUBBLE_LIP_CLOSURE = (61, 37, 0, 267, 291)
STUBBLE_MUSTACHE = (61, 98, 97, 2, 326, 327, 291, 409, 270, 269, 267, 0, 37, 39, 40, 185)
STUBBLE_NOSE = (98, 97, 2, 326, 327, 164)
STUBBLE_INDICES = tuple(sorted(set(STUBBLE_BEARD_CHAIN + STUBBLE_LIP_CLOSURE +
                                   STUBBLE_MUSTACHE + STUBBLE_NOSE + tuple(LIPS_OUTER))))

# Canonical eye-normalized (u, v) positions of the beard chain and mustache
# band measured from the SPECTRIX canonical face.  Because uv coordinates are
# normalized by the eye baseline, this reference shape is stable across faces;
# the per-frame rasterized region mask performs the final clipping, so the
# follicle table only needs representative coverage of the domain.
STUBBLE_BEARD_UV = (
    (1.120, 0.291), (1.113, 0.481), (1.082, 0.687), (1.006, 0.900),
    (0.896, 1.065), (0.771, 1.182), (0.615, 1.285), (0.483, 1.357),
    (0.343, 1.424), (0.181, 1.475), (-0.026, 1.491), (-0.229, 1.467),
    (-0.381, 1.412), (-0.510, 1.342), (-0.633, 1.267), (-0.778, 1.163),
    (-0.891, 1.047), (-0.987, 0.881), (-1.049, 0.668), (-1.067, 0.463),
    (-1.061, 0.274),
    (-0.411, 0.855), (-0.117, 0.713), (0.008, 0.729), (0.134, 0.718), (0.431, 0.869),
)
STUBBLE_MUSTACHE_UV = (
    (-0.411, 0.855), (-0.281, 0.536), (-0.139, 0.542), (-0.026, 0.539),
    (0.091, 0.547), (0.243, 0.545), (0.431, 0.869), (0.401, 0.828),
    (0.343, 0.790), (0.261, 0.750), (0.134, 0.718), (0.008, 0.729),
    (-0.117, 0.713), (-0.241, 0.742), (-0.323, 0.779), (-0.380, 0.815),
)

BGR_WEIGHTS = np.array((0.114, 0.587, 0.299), dtype=np.float32)


def hex_bgr(value, fallback=(128, 96, 88)):
    try:
        if isinstance(value, str) and len(value) == 7 and value[0] == "#":
            return np.array((int(value[5:7], 16), int(value[3:5], 16), int(value[1:3], 16)),
                            dtype=np.float32)
    except (TypeError, ValueError):
        pass
    return np.array(fallback, dtype=np.float32)


def odd(value, minimum=3, maximum=61):
    value = int(max(minimum, min(maximum, round(value))))
    return value if value % 2 else value + 1


def percent(values, key, default=0.0):
    try:
        return float(values.get(key, default)) / 100.0
    except (TypeError, ValueError):
        return float(default) / 100.0


def enabled(values, key):
    return values.get(key) is True


def clamp01(value):
    return max(0.0, min(1.0, float(value)))


def luminance_plane(bgr):
    return (bgr[:, :, 0].astype(np.float32) * BGR_WEIGHTS[0] +
            bgr[:, :, 1].astype(np.float32) * BGR_WEIGHTS[1] +
            bgr[:, :, 2].astype(np.float32) * BGR_WEIGHTS[2])


def face_axes(points):
    right = (points[33] + points[133]) * .5
    left = (points[263] + points[362]) * .5
    axis = left - right
    eye_distance = float(np.linalg.norm(axis))
    if eye_distance < 8:
        return None
    axis = (axis / eye_distance).astype(np.float32)
    down = np.array((-axis[1], axis[0]), dtype=np.float32)
    if float(np.dot(points[152] - points[10], down)) < 0:
        down = -down
    center = (right + left) * .5
    face_height = max(1.0, float(np.dot(points[152] - points[10], down)))
    return center, axis, down, eye_distance, face_height


def face_confidence(points, shape):
    if points is None or not isinstance(points, np.ndarray) or points.ndim != 2 or \
            points.shape[0] < 468 or points.shape[1] < 2 or not np.isfinite(points).all():
        return 0.0
    height, width = shape[:2]
    oval = points[list(OVAL), :2]
    lo, hi = oval.min(axis=0), oval.max(axis=0)
    span = hi - lo
    if span[0] < 28 or span[1] < 34 or not .32 < span[0] / max(1.0, span[1]) < 1.8:
        return 0.0
    margin = min(lo[0], lo[1], width - hi[0], height - hi[1])
    edge = clamp01((margin + 2.0) / 18.0)
    axes = face_axes(points)
    if axes is None:
        return 0.0
    center, axis, down, eye_distance, _height = axes
    yaw = abs(float(np.dot(points[4] - center, axis))) / max(1.0, eye_distance)
    yaw_score = 1.0 - clamp01((yaw - .30) / .30)
    ratio = span[0] / max(1.0, span[1])
    ratio_score = 1.0 - clamp01((abs(ratio - .82) - .30) / .38)
    return clamp01(min(edge, yaw_score, ratio_score) * 1.15)


def eye_openness(points):
    result = []
    for top, bottom, _brow in EYES:
        upper = points[list(top), :2]
        lower = points[list(bottom), :2]
        width = max(1.0, float(np.linalg.norm(upper[0] - upper[-1])))
        axis = (upper[-1] - upper[0]) / width
        down = np.array((-axis[1], axis[0]), dtype=np.float32)
        if float(np.dot(lower[len(lower) // 2] - upper[len(upper) // 2], down)) < 0:
            down = -down
        opening = float(np.median((lower[2:7] - upper[2:7]) @ down)) / width
        result.append(clamp01((opening - .025) / .12))
    return result


def local_bounds(points, indices, shape, pad):
    xy = points[list(indices), :2]
    lo = np.floor(xy.min(axis=0)).astype(int) - int(pad)
    hi = np.ceil(xy.max(axis=0)).astype(int) + int(pad) + 1
    x0, y0 = np.maximum(lo, 0)
    x1, y1 = np.minimum(hi, (shape[1], shape[0]))
    if x1 - x0 < 8 or y1 - y0 < 8:
        return None
    return int(x0), int(y0), int(x1), int(y1)


def polygon_mask(shape, polygons, holes=(), feather=3.0, scale=.5, erode=0, hull=True):
    height, width = shape
    scale = max(.25, min(1.0, float(scale)))
    dw, dh = max(8, int(round(width * scale))), max(8, int(round(height * scale)))
    sx, sy = dw / float(width), dh / float(height)
    mask = np.zeros((dh, dw), dtype=np.uint8)
    for polygon in polygons:
        pts = np.rint(np.asarray(polygon, dtype=np.float32) * (sx, sy)).astype(np.int32)
        if len(pts) >= 3:
            if hull:
                cv2.fillConvexPoly(mask, cv2.convexHull(pts), 255)
            else:
                cv2.fillPoly(mask, [pts], 255)
    if erode:
        k = odd(erode, 3, 11)
        mask = cv2.erode(mask, np.ones((k, k), dtype=np.uint8), borderType=cv2.BORDER_CONSTANT, borderValue=0)
    for hole in holes:
        pts = np.rint(np.asarray(hole, dtype=np.float32) * (sx, sy)).astype(np.int32)
        if len(pts) >= 3:
            hole_mask = np.zeros_like(mask)
            cv2.fillConvexPoly(hole_mask, cv2.convexHull(pts), 255)
            hole_mask = cv2.dilate(hole_mask, np.ones((3, 3), dtype=np.uint8))
            mask[hole_mask != 0] = 0
    if feather > 0:
        kernel = odd(max(3, feather * scale * 2.0), 3, 41)
        mask = cv2.GaussianBlur(mask, (kernel, kernel), 0, borderType=cv2.BORDER_CONSTANT)
    return cv2.resize(mask, (width, height), interpolation=cv2.INTER_LINEAR).astype(np.float32) / 255.0


_AXIS_INDICES = (33, 133, 263, 362, 10, 152)
_PROTECTED_FLAT = tuple(index for group in PROTECTED for index in group)


def geometry_key(points, indices, precision=0.02):
    """Quantized, eye-normalized landmark positions for cache keys.

    Masks depend only on facial geometry, not frame content. Normalizing by
    the eye baseline makes the key invariant to nothing — translation, scale
    and rotation all move the normalized positions, as they must, because the
    rasterized mask changes with them. ``precision`` is in eye-distance units:
    0.02 is sub-pixel at typical camera eye distances and far inside the
    feather width of every consumer, so cache hits are visually seamless.
    """
    right = (points[33] + points[133]) * .5
    left = (points[263] + points[362]) * .5
    center = (right + left) * .5
    eye = float(np.linalg.norm(left - right))
    if eye < 8.0:
        return None
    rel = (points[list(indices), :2] - center) / (eye * precision)
    return tuple(np.round(rel).astype(np.int32).ravel().tolist())


class MaskCache:
    """Small LRU store for immutable alpha masks.

    Entries are treated as immutable: callers always multiply the cached
    mask by a per-frame scalar (gain/intensity), which allocates a fresh
    array, so cached arrays are never mutated in place.
    """

    def __init__(self, cap=24):
        self.cap = cap
        self.entries = {}
        self.order = deque()
        self.hits = 0
        self.misses = 0
        self.key_hits = Counter()
        self.key_misses = Counter()

    def clear(self):
        self.entries.clear()
        self.order.clear()

    def get(self, key):
        if key is None:
            return None
        value = self.entries.get(key)
        kind = key[0] if isinstance(key, tuple) and key else "unknown"
        if value is None:
            self.misses += 1
            self.key_misses[kind] += 1
            return None
        self.hits += 1
        self.key_hits[kind] += 1
        return value

    def put(self, key, value):
        if key is None:
            return
        if key not in self.entries:
            self.order.append(key)
            while len(self.order) > self.cap:
                self.entries.pop(self.order.popleft(), None)
        self.entries[key] = value


def apply_luminance_color(roi, alpha, color, opacity=1.0, saturation=1.0,
                          coverage=0.0, texture=1.0, finish="natural", finish_amount=0.0):
    if roi.size == 0 or alpha is None or float(np.max(alpha)) <= 0.001 or opacity <= 0:
        return roi
    a = (alpha * clamp01(opacity)).astype(np.float32)
    if float(np.max(a)) <= 0.001:
        return roi
    pigment = np.asarray(color, dtype=np.float32)
    if pigment.ndim == 3:
        pig_lum = np.maximum(8.0, luminance_plane(pigment))
    else:
        pig_lum = max(8.0, float(np.dot(pigment, BGR_WEIGHTS)))
    lum = cv2.cvtColor(roi, cv2.COLOR_BGR2GRAY).astype(np.float32)
    coverage = clamp01(coverage)
    if coverage > 0.001:
        low = cv2.GaussianBlur(lum, (9, 9), 1.7, borderType=cv2.BORDER_REPLICATE)
        detail_keep = .48 + .52 * clamp01(texture)
        lum *= detail_keep
        low *= 1.0 - detail_keep
        lum += low
        mean_lum = float(np.mean(lum[a > .08])) if np.any(a > .08) else float(np.mean(lum))
        pigment_reference = float(np.mean(pig_lum)) if np.ndim(pig_lum) else float(pig_lum)
        lum += (pigment_reference - mean_lum) * coverage * .12
    if finish == "matte" and finish_amount > 0:
        excess = np.maximum(0.0, lum - 188.0)
        lum -= excess * .38 * clamp01(finish_amount)
    elif finish in ("radiant", "gloss", "shimmer") and finish_amount > 0:
        highlight = np.maximum(0.0, lum - 142.0) / 113.0
        lum += highlight * 34.0 * clamp01(finish_amount)

    # target = saturation * pigment * (lum + 5)/(pigment_lum + 5)
    #          + (1 - saturation) * lum
    # is affine in lum, so evaluate it as two shared scalar fields and three
    # channel loops rather than constructing multiple full-color temporaries.
    saturation = max(0.0, min(1.5, float(saturation)))
    if np.ndim(pig_lum):
        ratio = pigment / (pig_lum + 5.0)[:, :, None]
    else:
        ratio = pigment / (pig_lum + 5.0)
    scale = ratio * saturation + (1.0 - saturation)
    offset = ratio * (5.0 * saturation)
    inverse = 1.0 - a
    luminance_alpha = lum * a
    out = np.empty(roi.shape, dtype=np.float32)
    scratch = np.empty(roi.shape[:2], dtype=np.float32)
    for channel in range(3):
        target = out[:, :, channel]
        np.multiply(roi[:, :, channel], inverse, out=target)
        scale_channel = scale[:, :, channel] if np.ndim(scale) == 3 else scale[channel]
        offset_channel = offset[:, :, channel] if np.ndim(offset) == 3 else offset[channel]
        # Preserve the multiply-then-add order exactly while avoiding two
        # temporary planes per channel.
        np.multiply(luminance_alpha, scale_channel, out=scratch)
        target += scratch
        np.multiply(a, offset_channel, out=scratch)
        target += scratch
    np.clip(out, 0.0, 255.0, out=out)
    return out.astype(np.uint8)


def adjust_light(roi, alpha, amount):
    if roi.size == 0 or alpha is None or abs(amount) < .001:
        return roi
    alpha_f = alpha.astype(np.float32, copy=False)
    factor = 1.0 + alpha_f * float(amount)
    out = roi.astype(np.float32) * factor[:, :, None]
    return np.clip(out, 0.0, 255.0).astype(np.uint8)


def blend_color(roi, alpha, color, opacity):
    if roi.size == 0 or alpha is None or opacity <= 0:
        return roi
    a = alpha * clamp01(opacity)
    if a.dtype != np.float32:
        a = a.astype(np.float32)
    if float(np.max(a)) <= .001:
        return roi
    pigment = np.asarray(color, dtype=np.float32).reshape(1, 1, 3)
    out = roi.astype(np.float32) * (1.0 - a[:, :, None]) + pigment * a[:, :, None]
    return np.clip(out, 0.0, 255.0).astype(np.uint8)


class CosmetrixEngine:
    def __init__(self, blemish_store_path=None):
        self.values = {}
        self.blemish_store_path = blemish_store_path
        self._derma = None
        self._derma_error = None
        self._derma_actions = deque()
        self.derma_last_debug = {}
        self.derma_last_action = None
        self.derma_brush_radius_px = None
        self.derma_manual_inpainted = 0
        self._blemish_noise_tile = np.random.RandomState(9173).randn(128, 128, 3).astype(np.float32)
        self.active = False
        self.cosmetic_active = False
        self.cosmetic_effective = False
        self.execution_active = False
        self.render_active = False
        self.camera_route_active = False
        self.derma_active = False
        self.derma_render_active = False
        self.camera_only = False
        self.effect_effective = {}
        self.complexion_effective = False
        self.eyes_effective = False
        self.lips_effective = False
        self.creative_effective = False
        self.facial_hair_effective = False
        self._stubble_table = None
        self._stubble_buffers = {}
        self._stubble_clear_buffers = {}
        self.gain = 0.0
        self.eye_gain = [0.0, 0.0]
        self.frames = 0
        self.rendered = 0
        self.skipped_tracking = 0
        self.bypassed = 0
        self.effects_applied = 0
        self.times = deque(maxlen=180)
        self.effect_times = defaultdict(lambda: deque(maxlen=4096))
        self.effect_lifetime_count = Counter()
        self.effect_lifetime_total = Counter()
        self.profile_mode = os.environ.get("DOT_COSMETRIX_PROFILE", "sampled").strip().lower()
        if self.profile_mode not in ("off", "sampled", "detailed"):
            self.profile_mode = "sampled"
        try:
            self.profile_interval = max(1, int(os.environ.get("DOT_COSMETRIX_PROFILE_INTERVAL", "8")))
        except Exception:
            self.profile_interval = 8
        self._profile_frame_serial = 0
        self._profile_active = False
        self.last_confidence = 0.0
        self.last_error = None
        self._mask_cache = MaskCache()
        self._eye_gradient_weights = {}

    def configure(self, values):
        self.values = dict(values or {})
        self._mask_cache.clear()
        self.camera_only = not bool(self.values.get("cosmetrix_identity_swap", True))
        makeup_effect_keys = (
            "complexion_foundation_enabled", "complexion_blush_enabled",
            "complexion_contour_enabled", "complexion_highlight_enabled",
            "complexion_concealer_enabled", "lip_color_enabled", "lip_gradient_enabled", "eyeshadow_enabled",
            "eyebrow_enabled", "creative_freckles_enabled")
        any_makeup_effect = any(enabled(self.values, key) for key in makeup_effect_keys) or \
            percent(self.values, "complexion_redness_reduction") > 0.0
        master = enabled(self.values, "cosmetrix_enabled")
        # Five O'Clock Shadow is facial refinement rather than decorative makeup:
        # it follows the Refinement master. A missing key keeps the registry's
        # neutral true value so direct engine/unit use preserves historical behavior.
        refinement_master = bool(self.values.get("refinement_enabled", True))
        stubble_configured = enabled(self.values, "facial_hair_stubble_enabled")
        # Configured state preserves historical toggle semantics used by routing,
        # presets and status. Effective state independently answers whether a
        # nonzero-amplitude contribution can reach pixels.
        self.cosmetic_active = (master and any_makeup_effect) or \
            (refinement_master and stubble_configured)
        lip_opacity = percent(self.values, "lip_color_opacity", 65)
        lip_specular = (str(self.values.get("lip_color_finish", "satin")) == "gloss" and
                        percent(self.values, "lip_color_specular", 35) > .01)
        self.effect_effective = {
            "foundation": enabled(self.values, "complexion_foundation_enabled") and
                          percent(self.values, "complexion_foundation_intensity", 35) > 0.0,
            "concealer": enabled(self.values, "complexion_concealer_enabled") and
                         percent(self.values, "complexion_concealer_intensity", 30) > 0.0,
            "contour": enabled(self.values, "complexion_contour_enabled") and
                       percent(self.values, "complexion_contour_intensity", 25) > 0.0,
            "highlight": enabled(self.values, "complexion_highlight_enabled") and
                         percent(self.values, "complexion_highlight_intensity", 25) > 0.0,
            "blush": enabled(self.values, "complexion_blush_enabled") and
                     percent(self.values, "complexion_blush_intensity", 35) > 0.0,
            "redness": percent(self.values, "complexion_redness_reduction") > 0.0,
            "lip_color": enabled(self.values, "lip_color_enabled") and (lip_opacity > 0.0 or lip_specular),
            "lip_gradient": enabled(self.values, "lip_gradient_enabled") and lip_opacity > 0.0,
            "eyeshadow": enabled(self.values, "eyeshadow_enabled") and
                         percent(self.values, "eyeshadow_intensity", 30) > 0.0,
            "eyebrow": enabled(self.values, "eyebrow_enabled") and
                       percent(self.values, "eyebrow_intensity", 35) > 0.0,
            "freckles": enabled(self.values, "creative_freckles_enabled") and
                        percent(self.values, "creative_freckles_density", 25) > 0.0 and
                        percent(self.values, "creative_freckles_opacity", 45) > 0.0,
            "stubble": self._stubble_is_effective(),
        }
        self.complexion_effective = master and any(self.effect_effective[key] for key in
            ("foundation", "concealer", "contour", "highlight", "blush", "redness"))
        self.eyes_effective = master and (self.effect_effective["eyeshadow"] or self.effect_effective["eyebrow"])
        self.lips_effective = master and (self.effect_effective["lip_color"] or self.effect_effective["lip_gradient"])
        self.creative_effective = master and self.effect_effective["freckles"]
        self.facial_hair_effective = refinement_master and self.effect_effective["stubble"]
        self.cosmetic_effective = (self.complexion_effective or self.eyes_effective or
                                   self.lips_effective or self.creative_effective or
                                   self.facial_hair_effective)
        self.derma_active = (
            master and
            enabled(self.values, "complexion_blemish_enabled") and
            self.values.get("complexion_blemish_mode", "hybrid") in ("hybrid", "automatic", "manual"))
        self.derma_render_active = self.derma_active and percent(self.values, "complexion_blemish_strength", 70) > 0.0
        self.execution_active = self.cosmetic_effective or self.derma_active
        self.render_active = self.cosmetic_effective or self.derma_render_active
        self.active = self.cosmetic_active or self.derma_active
        # Source selection is explicit: disabling Identity Swap selects the
        # camera base only while the Makeup master is enabled. Effect toggles and
        # amplitudes control rendering, never the underlying source identity.
        self.camera_route_active = self.camera_only and master
        if not self.active:
            self.gain = 0.0
            self.eye_gain = [0.0, 0.0]


    def _ensure_derma(self):
        if self._derma is not None:
            return self._derma
        if self._derma_error is not None:
            return None
        try:
            from dot.simswap.util.derma import DermEngine, DermSettings, _face_frame, _project, _protected
            self._derma_settings_class = DermSettings
            self._derma_face_frame = _face_frame
            self._derma_project = _project
            self._derma_protected = _protected
            self._derma = DermEngine(store_path=self.blemish_store_path)
            # Earlier manual marks used a very small 4.5%-eye-radius base, which
            # was often only a few pixels on a real camera frame. Bring stored
            # targets forward to the corrected scale in memory; the normal
            # engine save path persists them if the user later edits the set.
            for target in self._derma.targets:
                if target.get("kind") != "manual" or not target.get("radius_norm"):
                    continue
                radius = float(target["radius_norm"])
                if radius <= 0.046:
                    radius *= 2.4
                elif radius <= 0.100:
                    radius *= 1.5
                else:
                    continue
                target["radius_norm"] = min(0.18, radius)
            warm = np.zeros((8, 8), dtype=np.uint8)
            cv2.morphologyEx(warm, cv2.MORPH_BLACKHAT, np.ones((3, 3), dtype=np.uint8))
            cv2.connectedComponentsWithStats(warm, connectivity=8)
            return self._derma
        except Exception as error:
            self._derma_error = str(error)
            return None

    def set_blemish_store_path(self, path):
        """Switch the machine-local manual blemish store to a different file.

        Identity-local stores key manual targets by the local identity id.
        DermEngine persists eagerly on every mutation, so dropping the live
        engine loses nothing already applied: the next lazy construction
        rebuilds against the new store (including the legacy-radius migration)
        and loads that file's targets.  A missing file therefore means no
        marks — never the previous identity's marks.  Clicks queued but not
        yet drained belonged to the previous map and are discarded with it."""
        if path == self.blemish_store_path:
            return
        self.blemish_store_path = path
        self._derma = None
        self._derma_actions.clear()

    def queue_blemish_action(self, action):
        if not action:
            return
        self._derma_actions.append(dict(action))
        if not self.derma_active:
            # Actions drain inside _blemish, which requires the Makeup master
            # and an enabled blemish mode.  Surface the gated state instead of
            # letting the mark vanish silently.
            self.derma_last_action = "mark queued: enable the Makeup master and blemish removal to apply it"

    def clear_manual_blemishes(self, purge_pending=True):
        engine = self._ensure_derma()
        if engine is None:
            self.derma_last_action = "clear rejected: DERMATRIX unavailable"
            return False
        # A clear command is a barrier for clicks already queued but not yet
        # painted. Later clicks still queue after the barrier and must survive.
        if purge_pending:
            self._derma_actions.clear()
        engine.targets = [target for target in engine.targets if target.get("kind") != "manual"]
        engine.save()
        self.derma_last_action = "manual marks cleared"
        return True

    def _derma_settings(self):
        cls = self._derma_settings_class
        mode = str(self.values.get("complexion_blemish_mode", "hybrid"))
        upstream_mode = "auto" if mode == "automatic" else mode
        strength = percent(self.values, "complexion_blemish_strength", 70)
        return cls(
            enabled=True, mode=upstream_mode,
            auto_detect=mode in ("hybrid", "automatic"),
            manual_targets=mode in ("hybrid", "manual"),
            mole_remove=0.0, freckle_remove=0.0,
            acne_remove=strength, spot_remove=strength,
            detection_sensitivity=percent(self.values, "complexion_blemish_sensitivity", 65),
            confidence_threshold=.60, max_spot_size=.035, min_persistence=3,
            texture_preserve=percent(self.values, "complexion_blemish_texture", 90),
            color_match=.98, lighting_preserve=.97, edge_feather=.30,
            max_coverage=.08, temporal_stability=.88, tracking_confidence=.75,
            reacquire=True, face=True, neck=False, chest=False, arms=False, hands=False,
            protect_lips=True, protect_eyes=True, protect_eyebrows=True,
            protect_hair=True, protect_nostrils=True, protect_facial_hair=True,
            protect_tattoos=True, protect_clothing=False, debug=True)

    def _process_derma_actions(self, engine, frame, settings):
        height, width = frame.shape[:2]
        while self._derma_actions:
            action = self._derma_actions.popleft()
            op = action.get("op")
            if op == "clear_manual":
                self.clear_manual_blemishes(purge_pending=False)
                continue
            x = int(round(float(action.get("x", 0.0)) * max(1, width - 1)))
            y = int(round(float(action.get("y", 0.0)) * max(1, height - 1)))
            if op == "add":
                engine._settings = settings
                if engine.place(x, y, self._derma_points, frame=frame):
                    engine.adjust_radius(percent(self.values, "complexion_blemish_brush_size", 100) * 2.4)
                    frame_g = self._derma_face_frame(self._derma_points)
                    if engine.provisional and frame_g is not None:
                        engine.provisional["radius_norm"] = engine.provisional["radius"] / frame_g["eye"]
                    target_id = engine.confirm(frame)
                    if target_id:
                        for target in engine.targets:
                            if target.get("id") == target_id:
                                target["strength"] = percent(self.values, "complexion_blemish_strength", 70)
                                target["alpha"] = max(float(target.get("alpha", 0.0)), 0.35)
                                break
                        self.derma_last_action = "manual mark added"
                    else:
                        self.derma_last_action = "add rejected: " + engine.status
                else:
                    self.derma_last_action = "add rejected: " + engine.status
            elif op == "remove_nearest":
                removed = engine.delete_nearest(np.array((x, y), dtype=np.float32))
                self.derma_last_action = "manual mark removed" if removed else "no manual mark found"


    def _detect_derma_marks(self, frame, points, settings):
        """Fast face-only automatic spot discovery at reduced resolution.

        The upstream DERMATRIX healer owns persistence, tracking and painting;
        this detector deliberately returns only conservative spot/acne-like
        candidates. High-contrast compact mole-like marks and tiny freckle-like
        marks are rejected rather than automatically removed.
        """
        bounds = self._face_region(frame, points)
        frame_g = self._derma_face_frame(points)
        if bounds is None or frame_g is None:
            return [], {}
        x0, y0, x1, y1 = bounds
        scale = .50
        crop = frame[y0:y1, x0:x1]
        width = max(24, int(round((x1 - x0) * scale)))
        height = max(24, int(round((y1 - y0) * scale)))
        small = cv2.resize(crop, (width, height), interpolation=cv2.INTER_AREA)
        local_points = (points[:, :2] - (x0, y0)) * scale
        skin_mask = polygon_mask((height, width), [local_points[list(OVAL)]],
            holes=[local_points[list(group)] for group in PROTECTED], feather=2.0, scale=1.0, erode=2) > .45
        lab = cv2.cvtColor(small, cv2.COLOR_BGR2LAB)
        light = lab[:, :, 0]
        cheek = frame_g["origin"] + frame_g["axis"] * .45 * frame_g["eye"] + frame_g["down"] * .38 * frame_g["eye"]
        cx = int(np.clip((cheek[0] - x0) * scale, 0, width - 1))
        cy = int(np.clip((cheek[1] - y0) * scale, 0, height - 1))
        patch = lab[max(0, cy - 2):cy + 3, max(0, cx - 2):cx + 3]
        reference = np.median(patch.reshape(-1, 3), axis=0)
        chroma_dist = np.square(lab[:, :, 1:].astype(np.float32) - reference[1:]).sum(axis=2)
        sensitivity = float(np.clip(settings.detection_sensitivity, 0.0, 1.0))
        chroma_limit = 30.0 + 35.0 * sensitivity
        skin_mask &= chroma_dist < chroma_limit * chroma_limit
        black = np.zeros_like(light)
        for kernel_size in (3, 5, 7):
            kernel = cv2.getStructuringElement(cv2.MORPH_ELLIPSE, (kernel_size, kernel_size))
            np.maximum(black, cv2.morphologyEx(light, cv2.MORPH_BLACKHAT, kernel), out=black)
        gate = 20.0 - 12.0 * sensitivity
        mask = ((black > gate) & skin_mask).astype(np.uint8)
        count, _labels, stats, centroids = cv2.connectedComponentsWithStats(mask, connectivity=8)
        found = []
        rejects = {}
        for index in range(1, min(count, 160)):
            area = int(stats[index, cv2.CC_STAT_AREA])
            bw = int(stats[index, cv2.CC_STAT_WIDTH]); bh = int(stats[index, cv2.CC_STAT_HEIGHT])
            if area < 2 or area > 70 or max(bw, bh) > 12:
                continue
            compact = area / max(1.0, bw * bh)
            if compact < .45 or min(bw, bh) < .45 * max(bw, bh):
                continue
            dx, dy = centroids[index]
            ix, iy = int(round(dx)), int(round(dy))
            contrast = float(black[iy, ix])
            # Conservative scope: very dark compact mole-like marks and tiny
            # freckle-like marks require an explicit manual click.
            acne_like = lab[iy, ix, 1] > 150
            if not acne_like and contrast > 22.0 and compact > .45 and area >= 6:
                rejects["mole_like"] = rejects.get("mole_like", 0) + 1
                continue
            if area < 4 and contrast < 16.0:
                rejects["freckle_like"] = rejects.get("freckle_like", 0) + 1
                continue
            full_x = x0 + dx / scale; full_y = y0 + dy / scale
            point = np.array((full_x, full_y), dtype=np.float64) - frame_g["origin"]
            eye = max(float(frame_g["eye"]), 1.0)
            lat = float(np.dot(point, frame_g["axis"]) / eye)
            ver = float(np.dot(point, frame_g["down"]) / eye)
            appearance = "acne" if acne_like else "spot"
            confidence = float(np.clip(.45 * compact + .55 * min(contrast / 32.0, 1.0), 0.0, 1.0))
            if confidence < settings.confidence_threshold * .75:
                rejects["confidence"] = rejects.get("confidence", 0) + 1
                continue
            found.append({
                "lat": lat, "ver": ver,
                "radius_norm": max(2.0, .75 * max(bw, bh)) / (eye * scale),
                "zone": "face", "appearance": appearance, "confidence": confidence,
                "kind": "auto", "contrast": contrast, "priority": confidence,
            })
            if len(found) >= 6:
                break
        return found, rejects

    def _service_derma_detection(self, engine, frame, points, settings):
        if settings.mode not in ("hybrid", "auto") or self.frames % 12 != 0:
            return
        try:
            found, rejects = self._detect_derma_marks(frame, points, settings)
            from collections import Counter
            engine._detection_debug = (dict(Counter(mark["zone"] for mark in found)), dict(rejects))
            frame_g = self._derma_face_frame(points)
            if frame_g is not None:
                engine._match_auto(found, frame_g, settings)
                for target in engine.targets:
                    if target.get("kind") == "auto":
                        target["strength"] = engine._strength_for(target.get("appearance", "spot"), settings)
        except Exception as error:
            self.derma_last_action = "auto detection error: " + str(error)


    def _manual_inpaint_cluster(self, image, cluster, texture):
        height, width = image.shape[:2]
        max_radius = max(item[3] for item in cluster)
        margin = int(max(7, math.ceil(max_radius * 0.8)))
        x0 = int(math.floor(min(item[1] - item[3] * 1.45 for item in cluster) - margin))
        x1 = int(math.ceil(max(item[1] + item[3] * 1.45 for item in cluster) + margin))
        y0 = int(math.floor(min(item[2] - item[3] * 1.45 for item in cluster) - margin))
        y1 = int(math.ceil(max(item[2] + item[3] * 1.45 for item in cluster) + margin))
        x0, x1 = max(0, x0), min(width, x1)
        y0, y1 = max(0, y0), min(height, y1)
        if x1 - x0 < 7 or y1 - y0 < 7:
            return 0, 0
        roi = image[y0:y1, x0:x1]
        mask = np.zeros(roi.shape[:2], dtype=np.uint8)
        for target, x, y, radius, alpha in cluster:
            center = (int(round(x - x0)), int(round(y - y0)))
            cv2.circle(mask, center, int(max(2, round(radius * 1.45))), 255, -1)
        yy, xx = np.ogrid[y0:y1, x0:x1]
        visible = np.zeros(roi.shape[:2], dtype=np.float32)
        for target, x, y, radius, alpha in cluster:
            dist = np.hypot(xx - x, yy - y)
            feather = max(2.0, radius * 0.35)
            disk = np.clip((radius + feather - dist) / feather, 0.0, 1.0).astype(np.float32) * alpha
            visible = np.maximum(visible, disk)
        write = visible > 0.02
        if not np.any(write):
            return 0, 0
        kernel_size = int(max(3, round(max_radius * 0.8))) | 1
        kernel = np.ones((kernel_size, kernel_size), dtype=np.uint8)
        ring = (cv2.dilate(mask, kernel) > 0) & (mask == 0)
        if np.count_nonzero(ring) < 8:
            return 0, 0
        source = roi.astype(np.float32)
        fill = np.median(source[ring], axis=0).astype(np.float32)
        sigma = max(1.2, max_radius * 0.85)
        weights = ring.astype(np.float32)
        total = cv2.GaussianBlur(weights, (0, 0), sigma)
        shade = cv2.GaussianBlur(source * weights[..., None], (0, 0), sigma)
        local = np.broadcast_to(fill, source.shape).copy()
        np.divide(shade, total[..., None], out=local, where=total[..., None] > 1e-5)
        healed = fill + 0.97 * (local - fill)
        if texture > 0.0:
            high = source - cv2.GaussianBlur(source, (0, 0), 1.2)
            limit = np.clip(np.percentile(np.abs(high[ring]), 70, axis=0) * 2.0, 0.7, 8.0)
            seed_value = int(self.frames) * 2654435761
            for target, x, y, radius, alpha in cluster:
                seed_value = (seed_value + int(round(x * 31 + y * 17))) & 0xffffffff
            tile = self._blemish_noise_tile
            if roi.shape[0] <= tile.shape[0] and roi.shape[1] <= tile.shape[1]:
                y_span = tile.shape[0] - roi.shape[0] + 1
                x_span = tile.shape[1] - roi.shape[1] + 1
                y_off = seed_value % y_span
                x_off = (seed_value * 7) % x_span
                noise = tile[y_off:y_off + roi.shape[0], x_off:x_off + roi.shape[1], :]
            else:
                noise = np.random.RandomState(seed_value % (2 ** 32 - 1)).randn(
                    roi.shape[0], roi.shape[1], 3).astype(np.float32)
            grain = np.clip(noise, -1.5, 1.5) * limit.reshape(1, 1, 3)
            healed = healed + float(texture) * grain
        before = roi.copy()
        mixed = source + (healed.astype(np.float32) - source) * visible[:, :, None]
        roi[write] = np.clip(np.rint(mixed[write]), 0, 255).astype(np.uint8)
        delta = np.abs(roi.astype(np.int16) - before.astype(np.int16))
        return len(cluster), int(np.count_nonzero(np.any(delta > 1, axis=2)))

    def _manual_inpaint_pass(self, engine, output, frame, points, settings):
        frame_g = engine.last_frame if engine.last_frame is not None else self._derma_face_frame(points)
        if frame_g is None:
            return output, 0, 0
        brush_scale = percent(self.values, "complexion_blemish_brush_size", 100) * 2.4
        self.derma_brush_radius_px = max(2.0, 0.045 * float(frame_g["eye"]) * brush_scale)
        if settings.mode not in ("hybrid", "manual"):
            return output, 0, 0
        height, width = frame.shape[:2]
        candidates = []
        for target in engine.targets:
            if (target.get("kind") != "manual" or target.get("zone") != "face" or
                    not target.get("enabled", True)):
                continue
            xy = self._derma_project(frame_g, target["lat"], target["ver"])
            x, y = float(xy[0]), float(xy[1])
            inside = (0 <= x < width and 0 <= y < height and
                      cv2.pointPolygonTest(frame_g["outline"], (x, y), False) >= 0)
            protected = self._derma_protected(frame_g, x, y, settings) if inside else "outside"
            if protected:
                target["state"] = "occluded" if inside else "lost"
                target["alpha"] = 0.0
                continue
            desired = float(target.get("strength", 1.0))
            stab = float(np.clip(settings.temporal_stability, 0.0, 0.98))
            target["alpha"] = stab * float(target.get("alpha", 0.0)) + (1.0 - stab) * desired
            target["state"] = "tracking"
            radius = max(2.0, float(target.get("radius_norm") or 0.045) * float(frame_g["eye"]))
            alpha = float(target.get("alpha", 0.0))
            if alpha >= 0.04:
                candidates.append((target, x, y, min(48.0, radius), alpha))
        if not candidates:
            return output, 0, 0
        remaining = list(candidates)
        clusters = []
        while remaining:
            cluster = [remaining.pop(0)]
            changed = True
            while changed:
                changed = False
                for item in list(remaining):
                    for existing in cluster:
                        distance = math.hypot(item[1] - existing[1], item[2] - existing[2])
                        if distance < (item[3] + existing[3]) * 1.8 + 10.0:
                            cluster.append(item)
                            remaining.remove(item)
                            changed = True
                            break
                    if changed:
                        break
            clusters.append(cluster)
        if output is frame:
            output = frame.copy()
        inpainted = 0
        pixels = 0
        for cluster in clusters:
            count, changed_pixels = self._manual_inpaint_cluster(output, cluster, settings.texture_preserve)
            if changed_pixels:
                for target, x, y, radius, alpha in cluster:
                    target["state"] = "tracking"
                inpainted += count
                pixels += changed_pixels
        return output, inpainted, pixels

    def _blemish(self, frame, points):
        if not self.derma_active:
            return frame, 0
        engine = self._ensure_derma()
        if engine is None:
            self.derma_last_action = "DERMATRIX unavailable: " + str(self._derma_error)
            return frame, 0
        try:
            settings = self._derma_settings()
            self._derma_points = points
            self._process_derma_actions(engine, frame, settings)
            manual_strength = percent(self.values, "complexion_blemish_strength", 70)
            for target in engine.targets:
                if target.get("kind") == "manual":
                    target["strength"] = manual_strength
            self._service_derma_detection(engine, frame, points, settings)
            if manual_strength <= 0.0:
                # Zero amplitude suppresses healing/inpainting only. Queued edits,
                # persistence, automatic discovery and target identity maintenance
                # remain live so reactivation does not discard user state.
                self.derma_manual_inpainted = 0
                self.derma_last_debug = {"mode": settings.mode, "healed": 0, "pixels": 0,
                                         "ms": 0.0, "execution": "maintenance_only"}
                return frame, 0
            # DermEngine uses one flag for both discovery and permission to
            # heal automatic targets. Discovery is already serviced at a
            # bounded cadence above, so heal tracked auto targets through the
            # manual branch for this call only, then restore their identity.
            requested_mode = settings.mode
            flipped = []
            if requested_mode in ("hybrid", "auto"):
                for target in engine.targets:
                    if target.get("kind") == "auto":
                        target["kind"] = "manual"
                        flipped.append(target)
            original_targets = list(engine.targets)
            if requested_mode == "auto":
                engine.targets = [target for target in engine.targets if target.get("kind") != "manual" or target in flipped]
            suppressed_manual = []
            if requested_mode in ("hybrid", "manual"):
                for target in engine.targets:
                    if (target.get("kind") == "manual" and target.get("enabled", True) and
                            not any(target is auto_target for auto_target in flipped)):
                        target["enabled"] = False
                        suppressed_manual.append(target)
            old_mode, old_manual, old_auto = settings.mode, settings.manual_targets, settings.auto_detect
            settings.mode = "hybrid"
            settings.manual_targets = True
            settings.auto_detect = False
            try:
                output = engine.apply(frame, landmarks=points, settings=settings)
            finally:
                settings.mode, settings.manual_targets, settings.auto_detect = old_mode, old_manual, old_auto
                for target in suppressed_manual:
                    target["enabled"] = True
                engine.targets = original_targets
                for target in flipped:
                    target["kind"] = "auto"
            output, manual_inpainted, manual_pixels = self._manual_inpaint_pass(
                engine, output, frame, points, settings)
            debug = dict(getattr(engine, "debug_view", None) or {})
            if manual_inpainted:
                debug["healed"] = int(debug.get("healed") or 0) + manual_inpainted
                debug["pixels"] = int(debug.get("pixels") or 0) + manual_pixels
                debug["manual_inpainted"] = manual_inpainted
            self.derma_manual_inpainted = manual_inpainted
            self.derma_last_debug = debug
            changed = output is not frame
            return output, 1 if changed else 0
        except Exception as error:
            self.derma_last_action = "error: " + str(error)
            return frame, 0

    def blemish_metrics(self):
        engine = self._derma
        manual = auto = 0
        if engine is not None:
            manual = sum(1 for target in engine.targets if target.get("kind") == "manual")
            auto = sum(1 for target in engine.targets if target.get("kind") == "auto")
        debug = self.derma_last_debug or {}
        return {
            "active": self.derma_active,
            "mode": self.values.get("complexion_blemish_mode", "hybrid"),
            "manual_targets": manual,
            "auto_targets": auto,
            "candidates": len(engine.candidates) if engine is not None else 0,
            "healed": debug.get("healed"),
            "pixels": debug.get("pixels"),
            "ms": debug.get("ms"),
            "manual_inpainted": self.derma_manual_inpainted,
            "brush_radius_px": self.derma_brush_radius_px,
            "last_action": self.derma_last_action,
            "error": self._derma_error,
        }

    def active_effect_names(self):
        names = []
        if self.derma_active:
            names.append("blemish_removal")
        if not self.cosmetic_active:
            return names
        makeup_master = enabled(self.values, "cosmetrix_enabled")
        refinement_master = bool(self.values.get("refinement_enabled", True))
        for key, name in (
                ("complexion_foundation_enabled", "foundation"),
                ("complexion_blush_enabled", "blush"),
                ("complexion_contour_enabled", "contour"),
                ("complexion_highlight_enabled", "highlight"),
                ("complexion_concealer_enabled", "concealer"),
                ("lip_color_enabled", "lip_color"),
                ("lip_gradient_enabled", "gradient_lip"),
                ("eyeshadow_enabled", "eyeshadow"),
                ("eyebrow_enabled", "eyebrow"),
                ("creative_freckles_enabled", "freckles"),
                ("facial_hair_stubble_enabled", "stubble")):
            gate = refinement_master if key == "facial_hair_stubble_enabled" else makeup_master
            if gate and enabled(self.values, key):
                names.append(name)
        if percent(self.values, "complexion_redness_reduction") > 0:
            names.append("redness_reduction")
        return names

    def _profile_start(self):
        return time.perf_counter() if self._profile_active else None

    def _record_effect(self, name, started):
        if started is None:
            return
        elapsed = (time.perf_counter() - started) * 1000.0
        self.effect_times[name].append(elapsed)
        self.effect_lifetime_count[name] += 1
        self.effect_lifetime_total[name] += elapsed

    def _timed(self, name, function, *args, **kwargs):
        started = self._profile_start()
        try:
            return function(*args, **kwargs)
        finally:
            self._record_effect(name, started)

    @staticmethod
    def _effect_summary(values):
        if not values:
            return None
        ordered = sorted(float(v) for v in values)
        return {"n": len(ordered), "mean": float(np.mean(ordered)),
                "p50": float(np.percentile(ordered, 50)),
                "p95": float(np.percentile(ordered, 95)),
                "max": max(ordered)}

    def consume_effect_window(self):
        """Consume per-call effect timings for the current telemetry window.

        This is observability only; it does not alter renderer semantics.  The
        bounded deques are snapshotted and cleared by the same worker thread
        that performs cosmetic rendering, while lifetime counters remain
        monotonic for reconciliation.
        """
        snapshot = {}
        for name, values in list(self.effect_times.items()):
            current = list(values)
            values.clear()
            summary = self._effect_summary(current)
            if summary is not None:
                summary["values"] = current
                snapshot[name] = summary
        return snapshot

    def effect_lifetime(self):
        return {name: {"n": self.effect_lifetime_count[name],
                       "mean": self.effect_lifetime_total[name] / max(1, self.effect_lifetime_count[name])}
                for name in sorted(self.effect_lifetime_count)}

    def metrics(self):
        values = list(self.times)
        return {
            "frames": self.frames,
            "rendered": self.rendered,
            "bypassed": self.bypassed,
            "skipped_tracking": self.skipped_tracking,
            "effects_applied": self.effects_applied,
            "active": self.active,
            "camera_only": self.camera_only,
            "confidence": self.last_confidence,
            "mean_ms": float(np.mean(values)) if values else None,
            "p95_ms": float(np.percentile(values, 95)) if values else None,
            "effects": list(self.active_effect_names()),
            "error": self.last_error,
        }

    def _gain_for(self, confidence):
        if confidence < self.gain:
            self.gain = confidence
        else:
            self.gain += (confidence - self.gain) * .22
        return self.gain

    def apply(self, frame, points, tracking_valid=True):
        self.frames += 1
        self._profile_frame_serial += 1
        self._profile_active = (self.profile_mode == "detailed" or
                                (self.profile_mode == "sampled" and
                                 self._profile_frame_serial % self.profile_interval == 0))
        if not self.execution_active:
            self.bypassed += 1
            return frame
        started = time.perf_counter()
        try:
            confidence_started = self._profile_start()
            confidence = face_confidence(points, frame.shape) if tracking_valid else 0.0
            self.last_confidence = confidence
            gain = self._gain_for(confidence)
            self._record_effect("confidence_gain", confidence_started)
            if confidence <= .025 or gain <= .012:
                self.skipped_tracking += 1
                return frame
            output = frame
            count = 0
            if self.derma_active:
                output, healed = self._timed("dermatrix_total", self._blemish, output, points)
                count += healed
            if self.cosmetic_effective:
                if self.complexion_effective:
                    count += self._timed("complexion_total", self._complexion, output, points, gain)
                if self.facial_hair_effective:
                    count += self._timed("facial_hair_total", self._facial_hair, output, points, gain)
                if self.creative_effective:
                    count += self._timed("creative_total", self._creative, output, points, gain)
                if self.eyes_effective:
                    count += self._timed("eyes_total", self._eyes, output, points, gain)
                if self.lips_effective:
                    lip_points = self._timed("lip_geometry_total", self._lip_geometry, output, points)
                    count += self._timed("lips_total", self._lips, output, lip_points, gain)
            self.effects_applied += count
            self.rendered += 1 if count else 0
            return output if count else frame
        except Exception as error:
            self.last_error = str(error)
            self.skipped_tracking += 1
            return frame
        finally:
            self.times.append((time.perf_counter() - started) * 1000.0)

    def reset_finish(self):
        self._finish_state = None

    def adaptive_finish(self, frame, camera, points, harmony, detail, session, now):
        """Only the transformed ROI contributes spatial detail. Camera contributes three medians."""
        confidence = face_confidence(points, frame.shape)
        if confidence < .4 or camera.shape != frame.shape:
            self._finish_state = None
            return frame
        bounds = self._face_region(frame, points)
        if bounds is None:
            self._finish_state = None
            return frame
        x, y, right, bottom = bounds
        roi = frame[y:bottom, x:right]
        width = right - x
        alpha = self._foundation_alpha(points, bounds, max(2., width * .023), confidence)
        correction = np.zeros(3, np.float32)
        if harmony:
            # Sample across the protected skin mask. Reject clipped pairs and
            # inconsistent motion/occlusion before temporal integration.
            step = max(2, width // 48)
            a = roi[::step, ::step]
            b = camera[y:bottom:step, x:right:step]
            valid = (alpha[::step, ::step] > confidence * .72)
            valid &= ((a > 5) & (a < 250) & (b > 5) & (b < 250)).all(axis=2)
            if valid.sum() >= 64:
                delta = b[valid].astype(np.float32) - a[valid]
                median = np.median(delta, axis=0)
                spread = np.median(np.abs(delta - median))
                light = median @ np.array([.114, .587, .299], np.float32)
                correction = (np.clip(light, -22, 22) + np.clip(median - light, -10, 10))
                correction *= clamp01((32 - spread) / 20)
                previous = getattr(self, "_finish_state", None)
                if previous and previous[0] == session and 0 < now - previous[1] < .25:
                    mix = 1 - math.exp(-(now - previous[1]) / .18)
                    correction = previous[2] + mix * (correction - previous[2])
                self._finish_state = (session, now, correction)
            else:
                self._finish_state = None
        else:
            self._finish_state = None

        change = correction * (harmony * .01)
        if detail:
            # Face-scale luminance residual. Suppress amplification of flat
            # sensor noise, sharp contours and already high-contrast patches.
            gray = cv2.cvtColor(roi, cv2.COLOR_BGR2GRAY).astype(np.float32)
            blur = cv2.GaussianBlur(gray, (0, 0), max(.8, min(2., width / 180)))
            residual = gray - blur
            energy = cv2.boxFilter(np.abs(residual), -1, (9, 9))
            weight = 1 / (1 + (energy / 10) ** 2)
            if detail > 0:
                weight *= np.minimum(1., energy / 2.5)
            fine = np.clip(residual, -9, 9) * weight * (detail * .01)
            change = change + fine[:, :, None]
        roi[:] = np.clip(roi + alpha[:, :, None] * change, 0, 255).round().astype(np.uint8)
        return frame

    def _face_region(self, frame, points):
        return local_bounds(points, OVAL, frame.shape, 8)

    def _foundation_alpha(self, points, bounds, feather, intensity):
        x0, y0, x1, y1 = bounds
        shape = (y1 - y0, x1 - x0)
        key = ("foundation", shape, round(feather, 3),
               geometry_key(points, OVAL + _PROTECTED_FLAT + _AXIS_INDICES))
        mask = self._mask_cache.get(key)
        if mask is None:
            local = points[:, :2] - (x0, y0)
            mask = polygon_mask(shape, [local[list(OVAL)]],
                                holes=[local[list(group)] for group in PROTECTED],
                                feather=feather, scale=.48, erode=3)
            self._mask_cache.put(key, mask)
        return mask * intensity

    def _complexion(self, frame, points, gain):
        v = self.values
        redness = percent(v, "complexion_redness_reduction") if self.effect_effective.get("redness") else 0.0
        wanted = self.complexion_effective
        if not wanted:
            return 0
        bounds = self._face_region(frame, points)
        if bounds is None:
            return 0
        x0, y0, x1, y1 = bounds
        destination = frame[y0:y1, x0:x1]
        work_scale = .38
        work_width = max(24, int(round((x1 - x0) * work_scale)))
        work_height = max(24, int(round((y1 - y0) * work_scale)))
        source = cv2.resize(destination, (work_width, work_height), interpolation=cv2.INTER_AREA)
        roi = source.copy()
        local_points = (points[:, :2] - (x0, y0)) * work_scale
        axes = face_axes(local_points)
        if axes is None:
            return 0
        applied = 0
        feather = (4.0 + 20.0 * percent(v, "complexion_foundation_feathering", 55)) * work_scale
        foundation_effective = self.effect_effective.get("foundation")
        need_base = redness > 0 or foundation_effective
        base_alpha = self._foundation_alpha(
            local_points, (0, 0, work_width, work_height), feather, gain) if need_base else None
        if redness > 0:
            effect_started = self._profile_start()
            a = base_alpha * redness
            red = roi[:, :, 2].astype(np.float32)
            green = roi[:, :, 1].astype(np.float32)
            blue = roi[:, :, 0].astype(np.float32)
            excess = np.maximum(0.0, red - (green * .78 + blue * .22) - 9.0)
            reduction = excess * a * .72
            out = roi.astype(np.float32)
            out[:, :, 2] -= reduction
            out[:, :, 1] += reduction * .18
            roi[:] = np.clip(out, 0, 255).astype(np.uint8)
            applied += 1
            self._record_effect("redness", effect_started)

        if foundation_effective:
            effect_started = self._profile_start()
            intensity = percent(v, "complexion_foundation_intensity", 35)
            a = base_alpha * intensity
            finish = str(v.get("complexion_foundation_finish", "natural"))
            roi[:] = apply_luminance_color(
                roi, a, hex_bgr(v.get("complexion_foundation_color"), (150, 112, 96)),
                opacity=1.0, saturation=.92,
                coverage=percent(v, "complexion_foundation_coverage", 45),
                texture=percent(v, "complexion_foundation_texture", 78),
                finish=finish, finish_amount=.45)
            applied += 1
            self._record_effect("foundation", effect_started)

        center, axis, down, eye_distance, face_height = axes
        origin = np.array((0.0, 0.0), dtype=np.float32)

        def ellipse_alpha(center_point, rx, ry, feather_px):
            mask = np.zeros((max(8, roi.shape[0] // 2), max(8, roi.shape[1] // 2)), dtype=np.uint8)
            sx, sy = mask.shape[1] / float(roi.shape[1]), mask.shape[0] / float(roi.shape[0])
            c = (center_point - origin) * (sx, sy)
            degrees = math.degrees(math.atan2(axis[1], axis[0]))
            cv2.ellipse(mask, tuple(np.rint(c).astype(int)),
                        (max(2, int(rx * sx)), max(2, int(ry * sy))), degrees, 0, 360, 255, -1, cv2.LINE_AA)
            kernel = odd(feather_px * sx, 3, 35)
            mask = cv2.GaussianBlur(mask, (kernel, kernel), 0, borderType=cv2.BORDER_CONSTANT)
            return cv2.resize(mask, (roi.shape[1], roi.shape[0]), interpolation=cv2.INTER_LINEAR).astype(np.float32) / 255.0

        if axes is not None and enabled(v, "complexion_concealer_enabled") and self.effect_effective.get("concealer"):
            effect_started = self._profile_start()
            amount = percent(v, "complexion_concealer_intensity", 30) * gain
            key = ("concealer", roi.shape[:2],
                   geometry_key(local_points, (33, 133, 145, 362, 263, 374) + _AXIS_INDICES))
            mask = self._mask_cache.get(key)
            if mask is None:
                mask = np.zeros(roi.shape[:2], dtype=np.float32)
                for outer, inner, lower in ((33, 133, 145), (362, 263, 374)):
                    width = max(6.0, float(np.linalg.norm(local_points[outer] - local_points[inner])))
                    c = local_points[lower] + down * width * .34
                    mask = np.maximum(mask, ellipse_alpha(c, width * .66, width * .34, width * .34))
                self._mask_cache.put(key, mask)
            roi[:] = apply_luminance_color(
                roi, mask * amount, hex_bgr(v.get("complexion_concealer_color"), (168, 130, 108)),
                opacity=.72, saturation=.72, coverage=.28, texture=.82)
            roi[:] = adjust_light(roi, mask * amount, .10)
            applied += 1
            self._record_effect("concealer", effect_started)

        if axes is not None and enabled(v, "complexion_contour_enabled") and self.effect_effective.get("contour"):
            effect_started = self._profile_start()
            amount = percent(v, "complexion_contour_intensity", 25) * gain
            softness = percent(v, "complexion_contour_softness", 60)
            key = ("contour", roi.shape[:2], round(softness, 3),
                   geometry_key(local_points, (50, 172, 280, 397) + _AXIS_INDICES))
            mask = self._mask_cache.get(key)
            if mask is None:
                mask = np.zeros(roi.shape[:2], dtype=np.float32)
                for side, cheek, jaw in ((-1.0, 50, 172), (1.0, 280, 397)):
                    hollow = local_points[cheek] + down * face_height * .085 - axis * side * eye_distance * .05
                    mask = np.maximum(mask, ellipse_alpha(hollow, eye_distance * .34, face_height * .105,
                                                          eye_distance * .30))
                    jawline = local_points[jaw] + down * face_height * .025
                    mask = np.maximum(mask, ellipse_alpha(jawline, eye_distance * .28, face_height * .075,
                                                          eye_distance * .27) * .65)
                kernel = odd(7 + softness * 15)
                mask = cv2.GaussianBlur(mask, (kernel, kernel), 0, borderType=cv2.BORDER_CONSTANT)
                self._mask_cache.put(key, mask)
            roi[:] = adjust_light(roi, mask * amount, -.30)
            applied += 1
            self._record_effect("contour", effect_started)

        if axes is not None and enabled(v, "complexion_highlight_enabled") and self.effect_effective.get("highlight"):
            effect_started = self._profile_start()
            amount = percent(v, "complexion_highlight_intensity", 25) * gain
            softness = percent(v, "complexion_highlight_softness", 60)
            key = ("highlight", roi.shape[:2], round(softness, 3),
                   geometry_key(local_points, (168, 4, 50, 280) + _AXIS_INDICES))
            mask = self._mask_cache.get(key)
            if mask is None:
                mask = np.zeros(roi.shape[:2], dtype=np.float32)
                nose_mid = (local_points[168] + local_points[4]) * .5
                mask = np.maximum(mask, ellipse_alpha(nose_mid, eye_distance * .12, face_height * .20,
                                                      eye_distance * .18) * .72)
                for cheek in (50, 280):
                    high = local_points[cheek] - down * face_height * .045
                    mask = np.maximum(mask, ellipse_alpha(high, eye_distance * .28, face_height * .065,
                                                          eye_distance * .24) * .78)
                kernel = odd(7 + softness * 15)
                mask = cv2.GaussianBlur(mask, (kernel, kernel), 0, borderType=cv2.BORDER_CONSTANT)
                self._mask_cache.put(key, mask)
            roi[:] = adjust_light(roi, mask * amount, .24)
            applied += 1
            self._record_effect("highlight", effect_started)

        if axes is not None and enabled(v, "complexion_blush_enabled") and self.effect_effective.get("blush"):
            effect_started = self._profile_start()
            amount = percent(v, "complexion_blush_intensity", 35) * gain
            spread = .65 + .85 * percent(v, "complexion_blush_spread", 45)
            placement = str(v.get("complexion_blush_placement", "apple"))
            feathering = percent(v, "complexion_blush_feathering", 65)
            key = ("blush", roi.shape[:2], round(spread, 4), placement,
                   bool(v.get("complexion_blush_symmetry", True)), round(feathering, 3),
                   geometry_key(local_points, (50, 280) + _AXIS_INDICES))
            mask = self._mask_cache.get(key)
            if mask is None:
                mask = np.zeros(roi.shape[:2], dtype=np.float32)
                for side, cheek in ((-1.0, 50), (1.0, 280)):
                    c = local_points[cheek].copy()
                    if placement == "cheekbone":
                        c = c - down * face_height * .055 + axis * side * eye_distance * .08
                    elif placement == "extended":
                        c = c - down * face_height * .02 + axis * side * eye_distance * .04
                    weight = 1.0
                    if not bool(v.get("complexion_blush_symmetry", True)):
                        weight = 1.0 if side < 0 else .38
                    rx = eye_distance * (.31 if placement != "extended" else .43) * spread
                    ry = face_height * (.105 if placement != "extended" else .14) * spread
                    mask = np.maximum(mask, ellipse_alpha(c, rx, ry, max(8.0, rx * .65)) * weight)
                kernel = odd(7 + feathering * 19)
                mask = cv2.GaussianBlur(mask, (kernel, kernel), 0, borderType=cv2.BORDER_CONSTANT)
                self._mask_cache.put(key, mask)
            roi[:] = apply_luminance_color(
                roi, mask * amount, hex_bgr(v.get("complexion_blush_color"), (104, 91, 198)),
                opacity=.72, saturation=.88, coverage=.18, texture=.90)
            applied += 1
            self._record_effect("blush", effect_started)
        if applied:
            effect_started = self._profile_start()
            delta = roi.astype(np.float32)
            np.subtract(delta, source, out=delta)
            delta = cv2.resize(delta, (x1 - x0, y1 - y0), interpolation=cv2.INTER_LINEAR)
            merged = destination.astype(np.float32)
            np.add(merged, delta, out=merged)
            np.clip(merged, 0.0, 255.0, out=merged)
            merged_bytes = merged.astype(np.uint8)
            self._record_effect("complexion_reconstruct", effect_started)
            effect_started = self._profile_start()
            key = ("protect", destination.shape[:2],
                   geometry_key(points, _PROTECTED_FLAT + _AXIS_INDICES))
            protection = self._mask_cache.get(key)
            if protection is None:
                protection = np.zeros(destination.shape[:2], dtype=np.uint8)
                full_local = points[:, :2] - (x0, y0)
                for group in PROTECTED:
                    contour = np.rint(full_local[list(group)]).astype(np.int32)
                    if len(contour) >= 3:
                        cv2.fillConvexPoly(protection, cv2.convexHull(contour), 255)
                protection = cv2.dilate(protection, np.ones((5, 5), dtype=np.uint8))
                self._mask_cache.put(key, protection)
            # ``destination`` still contains the original pixels at this point:
            # every complexion operation above ran in the scaled ROI copy.  Put
            # protection restoration into the pending byte image rather than
            # copying the whole ROI before writing it and then restoring part
            # of it in a second indexed pass.  The resulting bytes are exactly
            # the same while eliminating one full-ROI copy per active frame.
            merged_bytes[protection != 0] = destination[protection != 0]
            destination[:] = merged_bytes
            self._record_effect("complexion_protection", effect_started)
        return applied

    def _creative(self, frame, points, gain):
        v = self.values
        if not self.creative_effective:
            return 0
        bounds = self._face_region(frame, points)
        axes = face_axes(points)
        if bounds is None or axes is None:
            return 0
        x0, y0, x1, y1 = bounds
        roi = frame[y0:y1, x0:x1]
        center, axis, down, eye_distance, face_height = axes
        density = percent(v, "creative_freckles_density", 25)
        size = .55 + 1.25 * percent(v, "creative_freckles_size", 25)
        opacity = percent(v, "creative_freckles_opacity", 45) * gain
        count = int(round(90 * density))
        if count <= 0 or opacity <= 0:
            return 0
        rng = np.random.RandomState(50511)
        oval = points[list(OVAL), :2].astype(np.float32)
        color = hex_bgr(v.get("creative_freckles_color"), (82, 62, 42))
        alpha_mask = np.zeros(roi.shape[:2], dtype=np.float32)
        placed = 0
        uv = rng.rand(90, 2)
        uv[:, 0] = (uv[:, 0] - .5) * 1.55
        uv[:, 1] = (uv[:, 1] - .38) * .72
        for u, vv in uv[:count]:
            xy = center + axis * (float(u) * eye_distance) + down * (float(vv) * face_height)
            if cv2.pointPolygonTest(oval, (float(xy[0]), float(xy[1])), False) < 4:
                continue
            if np.dot(xy - points[17], down) > -face_height * .03 and abs(float(u)) < .48:
                continue
            local = xy - (x0, y0)
            radius = max(.65, eye_distance * .012 * size)
            cv2.circle(alpha_mask, tuple(np.rint(local).astype(int)), int(math.ceil(radius)), 1.0, -1, cv2.LINE_AA)
            placed += 1
        if not placed:
            return 0
        alpha_mask = cv2.GaussianBlur(alpha_mask, (3, 3), .45, borderType=cv2.BORDER_CONSTANT)
        roi[:] = blend_color(roi, alpha_mask, color, opacity)
        return 1

    def _stubble_follicles(self):
        """Fixed-seed follicle table in eye-normalized face coordinates.

        Positions form a jittered grid inside the canonical uv beard and
        mustache domains.  The near-regular spacing reproduces follicle
        inhibition, which is what separates fine stubble grain from random
        dirt-like clumping; the jitter keeps the structure organic.  Because
        the grid lives in eye-normalized coordinates the physical spacing is
        invariant to face scale, rotation and translation, and the per-frame
        rasterized region mask performs the final articulation-aware clipping.
        Everything derives from one fixed seed, so repeated renders of
        identical geometry are byte-identical.
        """
        if self._stubble_table is not None:
            return self._stubble_table
        rng = np.random.RandomState(7331)
        umin, umax, vmin, vmax = -1.24, 1.24, 0.20, 1.56
        gw, gh = 160, 110
        domain = np.zeros((gh, gw), dtype=np.uint8)

        def grid_polygon(poly):
            arr = np.asarray(poly, dtype=np.float32)
            gx = (arr[:, 0] - umin) / (umax - umin) * (gw - 1)
            gy = (arr[:, 1] - vmin) / (vmax - vmin) * (gh - 1)
            return np.round(np.column_stack((gx, gy))).astype(np.int32)

        cv2.fillPoly(domain, [grid_polygon(STUBBLE_BEARD_UV)], 255)
        cv2.fillPoly(domain, [grid_polygon(STUBBLE_MUSTACHE_UV)], 255)
        # The mustache band is anatomically denser than the cheek and jaw, so
        # it is sampled separately at a finer pitch and excluded from the
        # beard pass; otherwise the overlapping passes would compound there.
        mustache_only = np.zeros((gh, gw), dtype=np.uint8)
        cv2.fillPoly(mustache_only, [grid_polygon(STUBBLE_MUSTACHE_UV)], 255)
        beard_only = domain.copy()
        beard_only[mustache_only != 0] = 0

        def lattice(spacing, box_u, box_v, target, jitter_frac):
            us = np.arange(box_u[0] + spacing / 2, box_u[1], spacing)
            vs = np.arange(box_v[0] + spacing / 2, box_v[1], spacing)
            cu, cv = np.meshgrid(us, vs)
            cu = cu.ravel()
            cv = cv.ravel()
            gx = np.clip(((cu - umin) / (umax - umin) * (gw - 1)).astype(np.int32), 0, gw - 1)
            gy = np.clip(((cv - vmin) / (vmax - vmin) * (gh - 1)).astype(np.int32), 0, gh - 1)
            inside = target[gy, gx] > 0
            cu = cu[inside]
            cv = cv[inside]
            count = len(cu)
            cu = cu + (rng.rand(count) * 2.0 - 1.0) * jitter_frac * spacing
            cv = cv + (rng.rand(count) * 2.0 - 1.0) * jitter_frac * spacing
            return cu, cv

        uu, vv = lattice(0.022, (umin, umax), (vmin, vmax), beard_only, 0.35)
        mu, mv = lattice(0.018, (-0.52, 0.54), (0.48, 0.95), mustache_only, 0.35)
        uu = np.concatenate((uu, mu))
        vv = np.concatenate((vv, mv))
        count = len(uu)
        table = (np.column_stack((uu, vv)).astype(np.float32),
                 rng.rand(count).astype(np.float32),
                 (0.75 + 0.25 * rng.rand(count)).astype(np.float32))
        self._stubble_table = table
        return table

    def _stubble_mode(self):
        mode = str(self.values.get("facial_hair_stubble_mode", "add") or "add").strip().lower()
        return "remove" if mode == "remove" else "add"

    def _stubble_is_effective(self):
        """True when the active mode can change pixels.

        Add mode needs follicle density and opacity.  Remove mode ignores those
        paint controls and instead needs clear strength or shadow lift, so a
        saved add-look can switch to removal without first dialing density up,
        and a zero-density add look stays inert even though the removal
        defaults are nonzero.
        """
        if not enabled(self.values, "facial_hair_stubble_enabled"):
            return False
        if self._stubble_mode() == "remove":
            return (percent(self.values, "facial_hair_stubble_removal_strength", 75) > 0.0 or
                    percent(self.values, "facial_hair_stubble_removal_shadow", 60) > 0.0)
        return (percent(self.values, "facial_hair_stubble_density", 40) > 0.0 and
                percent(self.values, "facial_hair_stubble_opacity", 50) > 0.0)

    def _stubble_clear_storage(self, height, width):
        key = (height, width)
        buffers = self._stubble_clear_buffers.get(key)
        if buffers is None:
            buffers = {
                "roi_f": np.empty((height, width, 3), np.float32),
                "low": np.empty((height, width, 3), np.float32),
                "color": np.empty((height, width, 3), np.float32),
                "u8": np.empty((height, width, 3), np.uint8),
                "med": np.empty((height, width, 3), np.uint8),
                "plane": np.empty((height, width), np.float32),
                "plane_b": np.empty((height, width), np.float32),
                "alpha": np.empty((height, width), np.float32),
            }
            self._stubble_clear_buffers[key] = buffers
        return buffers

    def _stubble_skin_reference(self, frame, points, down, eye_distance):
        """Median color of the lighter cheek chips above the mouth.

        Removal has to invent a skin tone to replace hair with.  Sampling the
        upper cheek, rather than the feathered edge of the beard mask, keeps
        the jaw silhouette and the dark background out of that estimate.  The
        lighter half of the chips resists a landmark that itself sits on
        stubble.  Unset fixture points and non-skin chips are rejected.
        """
        mouth = points[0, :2]
        height, width = frame.shape[:2]
        chips = []
        for index in STUBBLE_SKIN_REFERENCE:
            xy = points[index, :2]
            if float(np.dot(xy - mouth, down)) > -0.03 * eye_distance:
                continue
            xi = int(round(float(xy[0])))
            yi = int(round(float(xy[1])))
            if xi < 4 or yi < 4 or xi >= width - 4 or yi >= height - 4:
                continue
            chip = frame[yi - 2:yi + 3, xi - 2:xi + 3].astype(np.float32)
            color = np.median(chip.reshape(-1, 3), axis=0)
            luma = float(np.dot(color, BGR_WEIGHTS))
            if luma < 40.0 or luma > 235.0:
                continue
            chips.append(color)
        if not chips:
            return None
        chips.sort(key=lambda color: float(np.dot(color, BGR_WEIGHTS)), reverse=True)
        keep = chips[:max(1, (len(chips) + 1) // 2)]
        return np.median(np.stack(keep, axis=0), axis=0).astype(np.float32)

    def _clear_stubble(self, frame, roi, region, points, down, eye_distance, gain, softness):
        """Replace camera stubble inside the zone with surrounding skin.

        Two layers, because the two things a camera calls "stubble" are not the
        same signal.  Follicles are small dark spikes against local skin, so a
        median at hair scale supplies a replacement and only those spikes (plus
        a density-aware fill where the window is hair-dominated) are blended.
        The gray five-o'clock cast is low-frequency, so it is lifted toward
        cheek skin while the high-frequency pores ride along.  Lips, the oral
        cavity and the nose stay untouched because they are holes in ``region``.
        """
        v = self.values
        strength = percent(v, "facial_hair_stubble_removal_strength", 75) * gain
        shadow = percent(v, "facial_hair_stubble_removal_shadow", 60) * gain
        detail = percent(v, "facial_hair_stubble_removal_detail", 68)
        if strength <= 0.0 and shadow <= 0.0:
            return 0
        height, width = roi.shape[:2]
        buffers = self._stubble_clear_storage(height, width)
        roi_f = buffers["roi_f"]
        roi_f[:] = roi
        ref = self._stubble_skin_reference(frame, points, down, eye_distance) if shadow > 0.001 else None
        lift_max = 0.0
        if ref is not None and shadow > 0.001:
            sigma = max(2.2, min(16.0, eye_distance * (0.040 + 0.018 * softness)))
            low = cv2.GaussianBlur(roi_f, (0, 0), sigma, dst=buffers["low"],
                                    borderType=cv2.BORDER_REFLECT_101)
            low_luma = luminance_plane(low)
            ref_luma = float(np.dot(ref, BGR_WEIGHTS))
            dark = np.clip(ref_luma - low_luma, 0.0, 42.0)
            lift = buffers["alpha"]
            np.clip(dark * (1.0 / 15.0), 0.0, 1.0, out=lift)
            lift *= region
            lift *= shadow
            lift_max = float(np.max(lift))
            if lift_max > 0.001:
                delta = buffers["color"]
                np.subtract(ref.reshape(1, 1, 3), low, out=delta)
                np.clip(delta, -36.0, 36.0, out=delta)
                delta *= lift[:, :, None]
                roi_f += delta
                np.clip(roi_f, 0.0, 255.0, out=roi_f)
        alpha_max = 0.0
        if strength > 0.001:
            reach = max(1.35, min(7.2, eye_distance * (0.012 + 0.022 * (1.0 - detail))))
            kernel = odd(reach * 2.2, 3, 9)
            # medianBlur rejects a kernel larger than the ROI.  A distant or
            # cropped face can be only a few pixels across; keep the grain
            # pass inside that limit instead of failing the whole frame.
            limit = min(height, width)
            if limit % 2 == 0:
                limit -= 1
            kernel = min(kernel, limit)
        else:
            kernel = 0
        if strength > 0.001 and kernel >= 3:
            src_u8 = buffers["u8"]
            src_u8[:] = np.clip(roi_f, 0.0, 255.0).astype(np.uint8)
            med = buffers["med"]
            cv2.medianBlur(src_u8, kernel, dst=med)
            skin_f = buffers["color"]
            skin_f[:] = med
            med_luma = luminance_plane(skin_f)
            pix_luma = luminance_plane(roi_f)
            spike = buffers["plane"]
            np.subtract(med_luma, pix_luma, out=spike)
            broad = cv2.GaussianBlur(spike, (0, 0), max(1.8, reach * 2.35),
                                      dst=buffers["plane_b"], borderType=cv2.BORDER_REFLECT_101)
            spike -= broad * 0.55
            np.clip(spike, 0.0, None, out=spike)
            floor = 6.5 + 16.0 * (1.0 - strength)
            span = max(6.0, 8.0 + 12.0 * (1.0 - strength))
            alpha = buffers["alpha"]
            np.subtract(spike, floor, out=alpha)
            alpha *= 1.0 / span
            np.clip(alpha, 0.0, 1.0, out=alpha)
            alpha *= region
            alpha *= strength
            if ref is not None:
                ref_luma = float(np.dot(ref, BGR_WEIGHTS))
                dominated = buffers["plane_b"]
                np.subtract(ref_luma, med_luma, out=dominated)
                dominated *= 1.0 / 18.0
                np.clip(dominated, 0.0, 1.0, out=dominated)
                dominated *= region
                pull = 0.62 + 0.38 * (1.0 - detail)
                gap = buffers["low"]
                np.subtract(ref.reshape(1, 1, 3), skin_f, out=gap)
                gap *= dominated[:, :, None]
                gap *= pull
                skin_f += gap
                # Hair-dominated windows have no clean pixel for the median to
                # land on, so the fill has to cover the gaps between follicles
                # as well as the spikes.  Detail pulls that fill back; clean
                # skin stays put because its median is not darker than the cheek.
                base = (0.42 + 0.58 * (1.0 - detail)) * strength
                if base > 0.02:
                    np.maximum(alpha, dominated * base, out=alpha)
            if softness > 0.04:
                alpha = cv2.GaussianBlur(alpha, (0, 0), 0.35 + 1.6 * softness,
                                          dst=buffers["plane"], borderType=cv2.BORDER_REFLECT_101)
                alpha *= region
            alpha_max = float(np.max(alpha))
            if alpha_max > 0.001:
                diff = buffers["low"]
                np.subtract(skin_f, roi_f, out=diff)
                diff *= alpha[:, :, None]
                roi_f += diff
                np.clip(roi_f, 0.0, 255.0, out=roi_f)
        if lift_max <= 0.001 and alpha_max <= 0.001:
            return 0
        roi[:] = roi_f.astype(np.uint8)
        return 1

    def _facial_hair(self, frame, points, gain):
        v = self.values
        if not self.facial_hair_effective:
            return 0
        bounds = local_bounds(points, STUBBLE_INDICES, frame.shape, 6)
        axes = face_axes(points)
        if bounds is None or axes is None:
            return 0
        x0, y0, x1, y1 = bounds
        roi = frame[y0:y1, x0:x1]
        height, width = roi.shape[:2]
        center, axis, down, eye_distance, face_height = axes
        softness = percent(v, "facial_hair_stubble_softness", 40)
        mode = self._stubble_mode()
        if mode == "remove":
            strength = percent(v, "facial_hair_stubble_removal_strength", 75) * gain
            shadow = percent(v, "facial_hair_stubble_removal_shadow", 60) * gain
            if strength <= 0.0 and shadow <= 0.0:
                return 0
        else:
            density = percent(v, "facial_hair_stubble_density", 40)
            opacity = percent(v, "facial_hair_stubble_opacity", 50) * gain
            if density <= 0 or opacity <= 0:
                return 0
            color = hex_bgr(v.get("facial_hair_stubble_color"), (36, 43, 59))

        # Region mask: jaw/chin/lower-cheek beard plus the mustache band, with
        # lips and nose subtracted.  The beard polygon is concave at the cheek
        # line, so it must not be convex-hulled.  Geometry-dependent and cached;
        # lip articulation invalidates the key because lip indices are included.
        feather = 2.5 + 7.0 * softness
        key = ("stubble_region", (height, width), round(feather, 3),
               geometry_key(points, STUBBLE_INDICES + _AXIS_INDICES))
        region = self._mask_cache.get(key)
        if region is None:
            local = points[:, :2] - (x0, y0)
            # The cheek line must not pinch exactly at the mouth corners:
            # natural stubble bridges beside them, joining the mustache to the
            # jaw band.  Offset the two closure corners outward and slightly
            # downward in the face frame so the closure passes lateral to the
            # mouth; the lip hole still keeps pigment off the vermilion.
            closure = local[list(STUBBLE_LIP_CLOSURE)].copy()
            lip_mid = (local[61] + local[291]) * .5
            for position, corner in ((0, 61), (4, 291)):
                direction = local[corner] - lip_mid
                length = max(1.0, float(np.linalg.norm(direction)))
                outward = direction / length
                closure[position] = (local[corner] + outward * .09 * eye_distance +
                                     down * .03 * eye_distance)
            beard = np.vstack((local[list(STUBBLE_BEARD_CHAIN)], closure))
            mustache = local[list(STUBBLE_MUSTACHE)]
            holes = [local[list(LIPS_OUTER)], local[list(STUBBLE_NOSE)]]
            region = polygon_mask((height, width), [beard, mustache], holes=holes,
                                  feather=feather, scale=.55, hull=False)
            self._mask_cache.put(key, region)
        if float(np.max(region)) <= 0.001:
            return 0
        if mode == "remove":
            return self._clear_stubble(frame, roi, region, points, down, eye_distance, gain, softness)

        # Follicle grain: fixed uv positions affine-mapped into the current
        # frame.  The transform is exact for the rigid face motion that
        # dominates frame-to-frame movement, so the grain is attached to the
        # skin rather than the screen and does not swim or shimmer.  Working
        # buffers are reused per ROI shape because the splat/blend passes are
        # dominated by allocation and memory-traffic overhead at this size.
        uv, threshold, intensity = self._stubble_follicles()
        buffers = self._stubble_buffers.get((height, width))
        if buffers is None:
            buffers = {
                "grain": np.zeros((height, width), dtype=np.float32),
                "blurred": np.zeros((height, width), dtype=np.float32),
                "alpha": np.zeros((height, width), dtype=np.float32),
                "roi_f": np.empty((height, width, 3), dtype=np.float32),
                "a3": np.empty((height, width, 3), dtype=np.float32),
                "diff": np.empty((height, width, 3), dtype=np.float32),
            }
            self._stubble_buffers[(height, width)] = buffers
        grain = buffers["grain"]
        grain.fill(0.0)
        xy = (center + np.outer(uv[:, 0], axis) * eye_distance +
              np.outer(uv[:, 1], down) * eye_distance)
        xy -= (x0, y0)
        active = threshold < density
        xs = xy[:, 0]
        ys = xy[:, 1]
        xi = np.floor(xs).astype(np.int32)
        yi = np.floor(ys).astype(np.int32)
        fx = xs - xi
        fy = ys - yi
        valid = active & (xi >= 0) & (yi >= 0) & (xi < width - 1) & (yi < height - 1)
        if np.any(valid):
            weights = intensity[valid]
            xvi = xi[valid]
            yvi = yi[valid]
            fxv = fx[valid]
            fyv = fy[valid]
            np.add.at(grain, (yvi, xvi), weights * (1.0 - fxv) * (1.0 - fyv))
            np.add.at(grain, (yvi, xvi + 1), weights * fxv * (1.0 - fyv))
            np.add.at(grain, (yvi + 1, xvi), weights * (1.0 - fxv) * fyv)
            np.add.at(grain, (yvi + 1, xvi + 1), weights * fxv * fyv)
            sigma = (0.35 + 0.55 * softness) * max(0.7, min(1.5, eye_distance / 110.0))
            grain = cv2.GaussianBlur(grain, (0, 0), sigma, dst=buffers["blurred"],
                                     borderType=cv2.BORDER_CONSTANT)

        # Broad shadow plus granular structure: the low-amplitude base keeps
        # sparse densities reading as a continuous shadow, while the grain
        # supplies the follicle texture that separates stubble from a flat
        # tint.  Density acts through the active follicle count, so heavier
        # shadows saturate naturally instead of simply darkening uniformly.
        grain *= 1.8
        grain += 0.05 + 0.08 * density
        np.clip(grain, 0.0, 0.85, out=grain)
        alpha = buffers["alpha"]
        np.multiply(region, grain, out=alpha)
        alpha *= opacity
        if float(np.max(alpha)) <= .001:
            return 0

        # out = roi + (pigment - roi) * alpha, fused in-place.  Straight
        # pigment blending is deliberate: stubble contrast naturally scales
        # with the luminance difference between hair and the wearer's skin.
        roi_f = buffers["roi_f"]
        roi_f[:] = roi
        a3 = buffers["a3"]
        a3[:, :, 0] = alpha
        a3[:, :, 1] = alpha
        a3[:, :, 2] = alpha
        diff = buffers["diff"]
        np.subtract(color.reshape(1, 1, 3), roi_f, out=diff)
        diff *= a3
        roi_f += diff
        np.clip(roi_f, 0.0, 255.0, out=roi_f)
        roi[:] = roi_f.astype(np.uint8)
        return 1

    def _eyes(self, frame, points, gain):
        v = self.values
        if not self.eyes_effective:
            return 0
        applied = 0
        openness = eye_openness(points)
        for eye_index, (top_ids, bottom_ids, brow_ids) in enumerate(EYES):
            target = gain * openness[eye_index]
            if target < self.eye_gain[eye_index]:
                self.eye_gain[eye_index] = target
            else:
                self.eye_gain[eye_index] += (target - self.eye_gain[eye_index]) * .28
            egain = self.eye_gain[eye_index]
            indices = tuple(top_ids) + tuple(bottom_ids) + tuple(brow_ids)
            bounds = local_bounds(points, indices, frame.shape, 7)
            if bounds is None or egain <= .01:
                continue
            x0, y0, x1, y1 = bounds
            roi = frame[y0:y1, x0:x1]
            origin = np.array((x0, y0), dtype=np.float32)
            top = points[list(top_ids), :2] - origin
            bottom = points[list(bottom_ids), :2] - origin
            brow = points[list(brow_ids), :2] - origin
            width = max(6.0, float(np.linalg.norm(top[0] - top[-1])))

            if enabled(v, "eyeshadow_enabled") and self.effect_effective.get("eyeshadow"):
                effect_started = self._profile_start()
                intensity = percent(v, "eyeshadow_intensity", 30) * egain
                coverage = .35 + .75 * percent(v, "eyeshadow_coverage", 55)
                axis = top[-1] - top[0]
                norm = max(1.0, float(np.linalg.norm(axis)))
                axis = axis / norm
                down = np.array((-axis[1], axis[0]), dtype=np.float32)
                if float(np.dot(bottom[len(bottom) // 2] - top[len(top) // 2], down)) < 0:
                    down = -down
                sub_started = self._profile_start()
                lift = width * .34 * coverage
                outer = top - down * lift
                poly = np.vstack((top, outer[::-1]))
                feather = 2.0 + 9.0 * percent(v, "eyeshadow_feathering", 65)
                key = ("eyeshadow", eye_index, roi.shape[:2], round(coverage, 4), round(feather, 3),
                       geometry_key(points, tuple(indices) + _AXIS_INDICES))
                self._record_effect("eyeshadow_geometry", sub_started)
                sub_started = self._profile_start()
                mask = self._mask_cache.get(key)
                if mask is None:
                    mask = polygon_mask(roi.shape[:2], [poly], feather=feather, scale=.72)
                    self._mask_cache.put(key, mask)
                self._record_effect("eyeshadow_mask", sub_started)
                finish = str(v.get("eyeshadow_finish", "matte"))
                sub_started = self._profile_start()
                roi[:] = apply_luminance_color(
                    roi, mask * intensity, hex_bgr(v.get("eyeshadow_primary_color"), (118, 91, 122)),
                    opacity=.76, saturation=.90, coverage=.12, texture=.86,
                    finish="radiant" if finish == "shimmer" else "matte",
                    finish_amount=.34 if finish == "shimmer" else .22)
                self._record_effect("eyeshadow_primary_blend", sub_started)
                gradient = percent(v, "eyeshadow_gradient", 50)
                if gradient > .01:
                    sub_started = self._profile_start()
                    direction = bool(top[0, 0] < top[-1, 0])
                    weight_key = (int(roi.shape[1]), direction)
                    outer_weight = self._eye_gradient_weights.get(weight_key)
                    if outer_weight is None:
                        xx = np.linspace(0.0, 1.0, roi.shape[1], dtype=np.float32)[None, :]
                        temporal = xx if direction else 1.0 - xx
                        outer_weight = np.clip((temporal - .48) / .40, 0.0, 1.0)
                        self._eye_gradient_weights[weight_key] = outer_weight
                    self._record_effect("eyeshadow_gradient_prepare", sub_started)
                    sub_started = self._profile_start()
                    gradient_alpha = mask * outer_weight
                    gradient_alpha *= intensity
                    gradient_alpha *= gradient
                    roi[:] = apply_luminance_color(
                        roi, gradient_alpha,
                        hex_bgr(v.get("eyeshadow_secondary_color"), (182, 154, 201)),
                        opacity=.68, saturation=.94, coverage=.10, texture=.86,
                        finish="radiant" if finish == "shimmer" else "natural",
                        finish_amount=.42 if finish == "shimmer" else .18)
                    self._record_effect("eyeshadow_gradient_blend", sub_started)
                applied += 1
                self._record_effect("eyeshadow", effect_started)

            if enabled(v, "eyebrow_enabled") and self.effect_effective.get("eyebrow"):
                effect_started = self._profile_start()
                amount = percent(v, "eyebrow_intensity", 35) * gain
                key = ("eyebrow", eye_index, roi.shape[:2],
                       geometry_key(points, tuple(brow_ids) + _AXIS_INDICES))
                sub_started = self._profile_start()
                mask = self._mask_cache.get(key)
                if mask is None:
                    mask = polygon_mask(roi.shape[:2], [brow], feather=2.2, scale=.78, erode=0)
                    self._mask_cache.put(key, mask)
                self._record_effect("eyebrow_mask", sub_started)
                sub_started = self._profile_start()
                roi[:] = apply_luminance_color(
                    roi, mask * amount, hex_bgr(v.get("eyebrow_color"), (43, 51, 74)),
                    opacity=.58, saturation=.72, coverage=.08, texture=.94)
                self._record_effect("eyebrow_blend", sub_started)
                applied += 1
                self._record_effect("eyebrow", effect_started)

        return applied

    def _lip_geometry(self, frame, points):
        """Approximate nonlinear LIPTRIX content motion in final frame space.

        The displacement equations are normalized by the measured mouth size,
        so evaluating them on final-frame landmarks preserves the same ratios
        after the similarity transform back out of the crop. This avoids a
        second detector pass; failure falls back to the tracked landmarks.
        """
        try:
            scales = {
                "lip_width": .0015, "lip_upper_fullness": .0025,
                "lip_lower_fullness": .0025, "lip_cupid_definition": .0015,
                "lip_corner_lift": .0008,
            }
            amounts = {key: float(self.values.get(key, 0.0)) * scale
                       for key, scale in scales.items()}
            if not any(abs(value) > 1e-6 for value in amounts.values()):
                return points
            from dot.simswap.util.liptrix import LipParams, analyze_mouth, geometry_displacement
            params = LipParams(width=amounts["lip_width"],
                               upper_fullness=amounts["lip_upper_fullness"],
                               lower_fullness=amounts["lip_lower_fullness"],
                               cupid_definition=amounts["lip_cupid_definition"],
                               corner_lift=amounts["lip_corner_lift"])
            mouth = analyze_mouth(points)
            if mouth is None:
                return points
            # The adjusted landmarks depend only on mouth geometry, not frame
            # content. Cache them: the full-frame displacement allocation is
            # the dominant cost and speech-scale motion invalidates the key.
            key = ("lip_geometry", frame.shape[:2],
                   tuple(round(amounts[k], 6) for k in sorted(amounts)),
                   geometry_key(points, tuple(LIPS_OUTER + LIPS_INNER) + _AXIS_INDICES))
            cached = self._mask_cache.get(key)
            if cached is not None:
                adjusted = np.array(points, copy=True)
                for index, dx, dy in cached:
                    adjusted[index, 0] = points[index, 0] - dx
                    adjusted[index, 1] = points[index, 1] - dy
                return adjusted
            disp = geometry_displacement(frame.shape[0], frame.shape[1], mouth, params)
            if disp is None:
                return points
            adjusted = np.array(points, copy=True)
            deltas = []
            for index in LIPS_OUTER + LIPS_INNER:
                x, y = points[index, :2]
                xi = min(frame.shape[1] - 1, max(0, int(round(float(x)))))
                yi = min(frame.shape[0] - 1, max(0, int(round(float(y)))))
                dx = float(disp[0][yi, xi])
                dy = float(disp[1][yi, xi])
                adjusted[index, 0] = x - dx
                adjusted[index, 1] = y - dy
                deltas.append((index, dx, dy))
            self._mask_cache.put(key, tuple(deltas))
            return adjusted
        except Exception:
            return points

    def _lips(self, frame, points, gain):
        v = self.values
        if not self.lips_effective:
            return 0
        bounds = local_bounds(points, LIPS_OUTER + LIPS_INNER, frame.shape, 8)
        if bounds is None:
            return 0
        x0, y0, x1, y1 = bounds
        roi = frame[y0:y1, x0:x1]
        local = points[:, :2] - (x0, y0)
        outer = local[list(LIPS_OUTER)]
        inner = local[list(LIPS_INNER)]
        applied = 0
        if self.lips_effective:
            feather = .8 + 4.8 * percent(v, "lip_color_edge_softness", 35)
            key = ("lips", roi.shape[:2], round(feather, 3),
                   geometry_key(points, tuple(LIPS_OUTER + LIPS_INNER) + _AXIS_INDICES))
            mask = self._mask_cache.get(key)
            if mask is None:
                mask = polygon_mask(roi.shape[:2], [outer], holes=[inner], feather=feather, scale=.86, erode=0)
                self._mask_cache.put(key, mask)
            amount = percent(v, "lip_color_opacity", 65) * gain
            finish = str(v.get("lip_color_finish", "satin"))
            finish_amount = percent(v, "lip_color_finish_intensity", 40)
            color = hex_bgr(v.get("lip_color_color"), (70, 50, 168))
            if enabled(v, "lip_gradient_enabled"):
                gradient = percent(v, "lip_gradient_intensity", 40)
                yy = np.linspace(-1.0, 1.0, roi.shape[0], dtype=np.float32)[:, None]
                center_weight = np.clip(1.0 - np.abs(yy) * 1.7, 0.0, 1.0)
                first_alpha = mask * amount * (1.0 - center_weight * gradient * .55)
                second_alpha = mask * amount * center_weight * gradient
                roi[:] = apply_luminance_color(
                    roi, first_alpha, color, opacity=1.0,
                    saturation=percent(v, "lip_color_saturation", 70),
                    coverage=.30, texture=.82, finish=finish, finish_amount=finish_amount)
                roi[:] = apply_luminance_color(
                    roi, second_alpha, hex_bgr(v.get("lip_gradient_color"), (120, 107, 214)),
                    opacity=1.0, saturation=percent(v, "lip_color_saturation", 70),
                    coverage=.26, texture=.84, finish=finish, finish_amount=finish_amount)
            else:
                roi[:] = apply_luminance_color(
                    roi, mask * amount, color, opacity=1.0,
                    saturation=percent(v, "lip_color_saturation", 70),
                    coverage=.30, texture=.82, finish=finish, finish_amount=finish_amount)
            specular = percent(v, "lip_color_specular", 35)
            if finish == "gloss" and specular > .01:
                lum = luminance_plane(roi)
                highlight = np.clip((lum - 145.0) / 95.0, 0.0, 1.0) ** 2
                roi[:] = adjust_light(roi, mask * highlight * specular * gain, .32)
            applied += 1

        return applied
