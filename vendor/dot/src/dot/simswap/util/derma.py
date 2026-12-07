#!/usr/bin/env python3
"""DERMATRIX: cosmetic removal of small, persistent skin spots on the output frame.

This is not a dermatological diagnosis. Labels such as "mole-like" only
describe appearance. The original camera frame is never written.

Disabled processing returns the same array. Healing runs on a copy, and
only inside a tight feathered disk. Automatic candidates must persist for
several frames and stay inside an approved skin zone. Manual targets are
stored in face-relative units (eye-distance), not raw pixels.
"""

from __future__ import annotations

import json
import time
import uuid
from collections import Counter
from dataclasses import dataclass
from math import sqrt
from pathlib import Path

import cv2
import numpy as np

from dot.simswap.mediapipe.utils.mediapipe_landmarks import MediaPipeLandmarks

PRESETS = {
    "off": {"derma_enabled": False},
    "mole_only": {
        "derma_enabled": True,
        "derma_mode": "hybrid",
        "derma_auto_detect": True,
        "derma_mole_remove": 0.95,
        "derma_freckle_remove": 0.0,
        "derma_acne_remove": 0.0,
        "derma_spot_remove": 0.0,
        "derma_texture_preserve": 0.95,
        "derma_face": True,
        "derma_neck": True,
        "derma_chest": True,
    },
    "manual_precision": {
        "derma_enabled": True,
        "derma_mode": "manual",
        "derma_auto_detect": False,
        "derma_manual_targets": True,
        "derma_texture_preserve": 0.95,
        "derma_temporal_stability": 0.90,
    },
    "natural_clean": {
        "derma_enabled": True,
        "derma_mode": "hybrid",
        "derma_mole_remove": 0.85,
        "derma_freckle_remove": 0.0,
        "derma_acne_remove": 0.35,
        "derma_spot_remove": 0.55,
        "derma_texture_preserve": 0.95,
    },
    "clean_skin": {
        "derma_enabled": True,
        "derma_mode": "hybrid",
        "derma_mole_remove": 0.95,
        "derma_freckle_remove": 0.25,
        "derma_acne_remove": 0.65,
        "derma_spot_remove": 0.85,
        "derma_texture_preserve": 0.85,
    },
}

_LEFT = MediaPipeLandmarks.LEFT_EYE_OUTER
_RIGHT = MediaPipeLandmarks.RIGHT_EYE_OUTER
_LM_CHIN = 152
_LM_FOREHEAD = 10
_LM_FACE_R = 234
_LM_FACE_L = 454
_LM_NOSE = 4
_LM_LIP_TOP = 0
_LM_LIP_BOT = 17
_LM_MOUTH_L = 61
_LM_MOUTH_R = 291
_LM_ALA_L = 98
_LM_ALA_R = 327
_FACE_OVAL = (
    10, 338, 297, 332, 284, 251, 389, 356, 454, 323, 361, 288, 397, 365,
    379, 378, 400, 377, 152, 148, 176, 149, 150, 136, 172, 58, 132, 93,
    234, 127, 162, 21, 54, 103, 67, 109,
)
_BODY_ZONES = frozenset(("neck", "chest"))
_AUTO_LIMITS = {"face": 6, "neck": 6, "chest": 12}

# Arms and hands are healed only when LIMBTRIX passes a limb-local frame.
# Without that frame the zones stay ignored.
_UNSUPPORTED_ZONES = ("arms", "hands")


@dataclass
class DermSettings:
    enabled: bool = False
    mode: str = "hybrid"  # hybrid | manual | auto
    auto_detect: bool = True
    manual_targets: bool = True
    mole_remove: float = 0.0
    freckle_remove: float = 0.0
    acne_remove: float = 0.0
    spot_remove: float = 0.0
    # 0 = only extreme contrast, 1 = faint spots too. Scales the black-hat gate.
    detection_sensitivity: float = 0.65
    confidence_threshold: float = 0.80
    # Max automatic spot diameter as a fraction of face width.
    max_spot_size: float = 0.025
    min_persistence: int = 8
    # 1 keeps pores (high frequency). 0 replaces the disk with flat surround.
    texture_preserve: float = 0.90
    color_match: float = 0.95
    lighting_preserve: float = 0.95
    # Feather width as a fraction of the spot radius.
    edge_feather: float = 0.15
    # Max healed area as a fraction of each zone's area.
    max_coverage: float = 0.03
    # 1 = removal strength changes slowly. Position is not lagged.
    temporal_stability: float = 0.85
    tracking_confidence: float = 0.75
    reacquire: bool = True
    face: bool = True
    neck: bool = True
    chest: bool = True
    arms: bool = False
    hands: bool = False
    protect_lips: bool = True
    protect_eyes: bool = True
    protect_eyebrows: bool = True
    protect_hair: bool = True
    protect_nostrils: bool = True
    protect_facial_hair: bool = True
    protect_tattoos: bool = True
    protect_clothing: bool = True
    debug: bool = False

    @classmethod
    def from_option(cls, opt) -> "DermSettings":
        def g(name, default):
            return getattr(opt, name, default)
        return cls(
            enabled=bool(g("derma_enabled", False)),
            mode=str(g("derma_mode", "hybrid")),
            auto_detect=bool(g("derma_auto_detect", True)),
            manual_targets=bool(g("derma_manual_targets", True)),
            mole_remove=float(g("derma_mole_remove", 0.0)),
            freckle_remove=float(g("derma_freckle_remove", 0.0)),
            acne_remove=float(g("derma_acne_remove", 0.0)),
            spot_remove=float(g("derma_spot_remove", 0.0)),
            detection_sensitivity=float(g("derma_detection_sensitivity", 0.65)),
            confidence_threshold=float(g("derma_confidence_threshold", 0.80)),
            max_spot_size=float(g("derma_max_spot_size", 0.025)),
            min_persistence=int(g("derma_min_persistence", 8)),
            texture_preserve=float(g("derma_texture_preserve", 0.90)),
            color_match=float(g("derma_color_match", 0.95)),
            lighting_preserve=float(g("derma_lighting_preserve", 0.95)),
            edge_feather=float(g("derma_edge_feather", 0.15)),
            max_coverage=float(g("derma_max_coverage", 0.03)),
            temporal_stability=float(g("derma_temporal_stability", 0.85)),
            tracking_confidence=float(g("derma_tracking_confidence", 0.75)),
            reacquire=bool(g("derma_reacquire", True)),
            face=bool(g("derma_face", True)),
            neck=bool(g("derma_neck", True)),
            chest=bool(g("derma_chest", True)),
            arms=bool(g("derma_arms", False)),
            hands=bool(g("derma_hands", False)),
            protect_lips=bool(g("derma_protect_lips", True)),
            protect_eyes=bool(g("derma_protect_eyes", True)),
            protect_eyebrows=bool(g("derma_protect_eyebrows", True)),
            protect_hair=bool(g("derma_protect_hair", True)),
            protect_nostrils=bool(g("derma_protect_nostrils", True)),
            protect_facial_hair=bool(g("derma_protect_facial_hair", True)),
            protect_tattoos=bool(g("derma_protect_tattoos", True)),
            protect_clothing=bool(g("derma_protect_clothing", True)),
            debug=bool(g("derma_debug", False)),
        )


def _face_frame(lm):
    pts = np.asarray(lm, dtype=np.float64)
    if pts.ndim != 2 or pts.shape[0] < 468 or pts.shape[1] < 2:
        return None
    if not np.isfinite(pts[:468, :2]).all():
        return None
    left = pts[_LEFT, :2].mean(axis=0)
    right = pts[_RIGHT, :2].mean(axis=0)
    eye = right - left
    dist = float(np.linalg.norm(eye))
    if dist < 8.0:
        return None
    axis = eye / dist
    origin = (left + right) * 0.5
    down = np.array([axis[1], -axis[0]], dtype=np.float64)
    chin = pts[_LM_CHIN, :2]
    if float(np.dot(chin - origin, down)) < 0.0:
        down = -down
    jaw = pts[_FACE_OVAL[8:29], :2]
    if np.unique(jaw[1:-1], axis=0).shape[0] < 4:
        # With sparse landmarks, protect the known chin without inferring
        # where an unobserved jawline crosses the cheek.
        jaw = pts[[_LM_CHIN, _LM_CHIN], :2]
    return {
        "pts": pts,
        "outline": cv2.convexHull(np.ascontiguousarray(pts[_FACE_OVAL, :2], dtype=np.float32)),
        "jaw": jaw,
        "origin": origin,
        "axis": axis,
        "down": down,
        "eye": dist,
        "chin": chin,
        "forehead": pts[_LM_FOREHEAD, :2],
        "face_r": pts[_LM_FACE_R, :2],
        "face_l": pts[_LM_FACE_L, :2],
    }


def _project(frame, lat, ver):
    eye = frame["eye"]
    return frame["origin"] + frame["axis"] * lat * eye + frame["down"] * ver * eye


def _to_face(frame, x, y):
    p = np.array([x, y], dtype=np.float64) - frame["origin"]
    eye = max(frame["eye"], 1.0)
    return float(np.dot(p, frame["axis"]) / eye), float(np.dot(p, frame["down"]) / eye)


def _zone_of(frame, x, y, settings):
    lat, ver = _to_face(frame, x, y)
    return _zone_at(_body_zones(frame, settings), lat, ver)


def _target_zone(frame, target, x, y, settings):
    zone = target["zone"]
    if zone in _BODY_ZONES:
        if getattr(settings, zone) and cv2.pointPolygonTest(frame["outline"], (x, y), False) < 0:
            return zone
        return None
    return _zone_of(frame, x, y, settings)


def _zone_at(zones, lat, ver):
    for zone, start, end, half in zones:
        if start < ver <= end and abs(lat) <= half:
            return zone
    return None


def _body_zones(frame, settings):
    chin_v = float(np.dot(frame["chin"] - frame["origin"], frame["down"]) / frame["eye"])
    forehead_v = float(np.dot(frame["forehead"] - frame["origin"], frame["down"]) / frame["eye"])
    face_w = abs(float(np.dot(frame["face_l"] - frame["face_r"], frame["axis"]))) / frame["eye"]
    half = max(face_w * 0.55, 0.8)
    if settings.face:
        yield "face", forehead_v - 0.05, chin_v, half
    if settings.neck:
        yield "neck", chin_v, chin_v + 0.85, half * 0.86
    if settings.chest:
        # The clavicle can be visible alongside the neck well above the
        # center of the chest. Neck wins the overlap in _zone_of.
        yield "chest", chin_v + 0.30, chin_v + 2.45, half * 1.35


def _saturated(image, x, y):
    """True for a vividly colored pixel, used to leave clothing unhealed on an arm."""
    h, w = image.shape[:2]
    xi = int(np.clip(x, 0, w - 1))
    yi = int(np.clip(y, 0, h - 1))
    hsv = cv2.cvtColor(image[yi:yi + 1, xi:xi + 1], cv2.COLOR_BGR2HSV)
    return int(hsv[0, 0, 1]) > 90


def _chroma_far(image, frame, x, y, settings, reference=None):
    """True when the pixel differs strongly from the reference skin color."""
    if image is None or not settings.protect_clothing:
        return False
    h, w = image.shape[:2]
    if reference is None:
        cheek = _project(frame, 0.45, 0.38)
        cx, cy = int(np.clip(cheek[0], 0, w - 1)), int(np.clip(cheek[1], 0, h - 1))
        reference = image[cy, cx]
    px, py = int(np.clip(x, 0, w - 1)), int(np.clip(y, 0, h - 1))
    sample = np.stack([
        reference, image[py, px],
    ]).reshape(1, 2, 3)
    lab = cv2.cvtColor(sample, cv2.COLOR_BGR2LAB).astype(np.float32)[0]
    dist = float(np.sqrt(((lab[0, 1:] - lab[1, 1:]) ** 2).sum()))
    limit = 16.0 + 28.0 * float(np.clip(settings.detection_sensitivity, 0.0, 1.0))
    return dist > limit


def _protected(frame, x, y, settings):
    pts = frame["pts"]
    eye = frame["eye"]
    p = np.array([x, y], dtype=np.float64)
    if settings.protect_eyes or settings.protect_eyebrows:
        for ring, lift in ((_LEFT, 0.0), (_RIGHT, 0.0)):
            c = pts[ring, :2].mean(axis=0)
            if settings.protect_eyes and np.linalg.norm(p - c) < 0.22 * eye:
                return "eye"
            if settings.protect_eyebrows and np.linalg.norm(p - (c - frame["down"] * 0.18 * eye)) < 0.20 * eye:
                return "brow"
    if settings.protect_lips:
        top, bot = pts[_LM_LIP_TOP, :2], pts[_LM_LIP_BOT, :2]
        left, right = pts[_LM_MOUTH_L, :2], pts[_LM_MOUTH_R, :2]
        center = (top + bot) * 0.5
        rx = max(np.linalg.norm(right - left) * 0.55, 4.0)
        ry = max(np.linalg.norm(bot - top) * 0.70, 4.0)
        d = p - center
        if (np.dot(d, frame["axis"]) / rx) ** 2 + (np.dot(d, frame["down"]) / ry) ** 2 < 1.0:
            return "lips"
    if settings.protect_nostrils:
        for idx in (_LM_ALA_L, _LM_ALA_R):
            if np.linalg.norm(p - pts[idx, :2]) < 0.08 * eye:
                return "nostril"
    if settings.protect_hair:
        fore = frame["forehead"]
        if float(np.dot(p - fore, frame["down"])) < -0.05 * eye:
            return "hair"
    if settings.protect_facial_hair:
        # A narrow band on the lip itself is already protected. A broad dark
        # beard is rejected later by the surround test, not by blanking the chin.
        pass
    return None


def _jaw_band(frame, manual=False):
    # Include the shadow immediately beneath the tracked skin contour.
    jaw = frame["jaw"]
    band = max(2.0, 0.065 * frame["eye"])
    coverage = np.ones(len(jaw), dtype=np.float64)
    if manual:
        # The deeper crease sits under the chin. Follow the side of the
        # jaw more closely so a precise mark can reach adjacent skin.
        lateral = np.abs((jaw - frame["chin"]) @ frame["axis"]) / frame["eye"]
        coverage = np.clip((0.58 - lateral) / 0.38, 0.0, 1.0)
    shifted = jaw + (0.65 * band * coverage)[:, None] * frame["down"]
    return shifted, 1.5 + (band - 0.5) * coverage


def _near_jaw(jaw, band, cx, cy, reach):
    """Check the brush against the jawline and the crease just beneath it."""
    segments = np.diff(jaw, axis=0)
    dx = np.asarray(cx)[..., None] - jaw[:-1, 0]
    dy = np.asarray(cy)[..., None] - jaw[:-1, 1]
    sx, sy = segments.T
    length_sq = np.maximum(sx ** 2 + sy ** 2, 1e-6)
    projection = np.clip((dx * sx + dy * sy) / length_sq, 0.0, 1.0)
    distance_sq = (dx - projection * sx) ** 2 + (dy - projection * sy) ** 2
    width = band[:-1] + projection * np.diff(band)
    return np.any(distance_sq <= (reach + width) ** 2, axis=-1)


def _heal_disk(image, cx, cy, radius, alpha, texture_preserve, color_match, feather,
               lighting_preserve=0.95, *, source=None, outline=None, skin_reference=None,
               jaw_frame=None, manual=False):
    """Estimate shade and grain from unmarked pixels around the disk."""
    h, w = image.shape[:2]
    r = int(max(2, round(radius)))
    feather_px = max(1.0, float(feather) * r + 1.0)
    reach = r + feather_px
    outline_overlap = False
    if outline is not None:
        margin = cv2.pointPolygonTest(outline, (cx, cy), True)
        outline_overlap = margin < reach
        if outline_overlap and (not manual or margin < 0):
            return 0
    jaw_overlap = False
    if jaw_frame is not None:
        jaw, band = _jaw_band(jaw_frame, manual=manual)
        jaw_overlap = _near_jaw(jaw, band, cx, cy, reach)
        if jaw_overlap and (not manual or _near_jaw(jaw, band, cx, cy, 0)):
            return 0
    pad = int(r * 3 + 4)
    x0, x1 = max(0, int(cx) - pad), min(w, int(cx) + pad)
    y0, y1 = max(0, int(cy) - pad), min(h, int(cy) + pad)
    if x1 - x0 < 5 or y1 - y0 < 5:
        return 0
    roi = image[y0:y1, x0:x1]
    yy, xx = np.ogrid[y0:y1, x0:x1]
    dist = np.hypot(xx - cx, yy - cy)
    mask = np.clip((r + feather_px - dist) / feather_px, 0.0, 1.0).astype(np.float32)
    mask *= alpha
    write = mask > 0.02
    ring = (dist >= reach) & (dist <= reach + max(3, r))
    if jaw_overlap or outline_overlap:
        # Keep manual brushes and their color samples off the crease.
        offset = np.array([x0, y0])
        safe = np.ones(roi.shape[:2], dtype=np.uint8) if outline is None else np.zeros(
            roi.shape[:2], dtype=np.uint8,
        )
        face_outline = outline if outline is not None else jaw_frame["outline"]
        face = np.rint(face_outline.reshape(-1, 2) - offset).astype(np.int32)
        cv2.fillConvexPoly(safe, face, int(outline is not None))
        safe = cv2.erode(safe, np.ones((3, 3), dtype=np.uint8))
        if jaw_overlap:
            safe[_near_jaw(jaw, band, xx, yy, 0.5)] = 0
        write &= safe != 0
        ring &= safe != 0
    if not np.any(write):
        return 0
    src = roi.astype(np.float32)
    count = np.count_nonzero(ring)
    if count < 8:
        return 0
    sample = src if source is None else source[y0:y1, x0:x1]
    fill = np.median(sample[ring], axis=0).astype(np.float32)
    if skin_reference is not None:
        offset = fill - skin_reference
        if np.ptp(offset) > 24 or abs(offset.mean()) > 42:
            return 0
    # A blemish inside the disk can be dark. The ring surrounding the entire
    # brush should still be skin. Pause at a silhouette instead of blending
    # its near side over the background.
    difference = sample - fill
    chroma = np.ptp(difference, axis=2)
    ring &= (chroma <= 22) & (np.abs(difference.mean(axis=2)) <= 32)
    # Face and body callers provide the unretouched frame for this check.
    minimum_support = max(8, 0.90 * count) if source is not None else 8
    if np.count_nonzero(ring) < minimum_support:
        return 0
    sigma = max(1.2, r * 0.85)
    weights = ring.astype(np.float32)
    total = cv2.GaussianBlur(weights, (0, 0), sigma)
    shade = cv2.GaussianBlur(src * weights[..., None], (0, 0), sigma)
    local = np.broadcast_to(fill, src.shape).copy()
    np.divide(shade, total[..., None], out=local, where=total[..., None] > 1e-5)
    healed = fill + lighting_preserve * (local - fill)
    # Keep fine detail only within the variation measured on surrounding skin.
    # Without this bound, the dark mark itself comes back as high-frequency detail.
    grain = src - cv2.GaussianBlur(src, (0, 0), 0.8)
    grain_limit = np.clip(np.median(np.abs(grain[ring]), axis=0) * 2.5, 1.0, 6.0)
    healed += texture_preserve * np.clip(grain, -grain_limit, grain_limit)
    base = src[write]
    mixed = np.rint(base + (healed[write] - base) * (mask[write, None] * color_match))
    converted = np.clip(mixed, 0, 255).astype(np.uint8)
    roi[write] = converted
    return int(np.count_nonzero(np.any(converted != base, axis=1)))


class DermEngine:
    """Tracks manual and automatic spots and heals them on the output frame."""

    def __init__(self, store_path=None):
        self.store_path = Path(store_path) if store_path else None
        self.targets = []
        self.candidates = []
        self.provisional = None
        self.frame_index = 0
        self.last_frame = None
        self.pick_frame = None
        self.status = ""
        self.notes = []
        self.debug_view = None
        self._detection_debug = ({}, {})
        self._mesh = None
        self._warned_limbs = False
        if self.store_path and self.store_path.exists():
            self.load()

    def _mesh_landmarks(self, frame):
        import mediapipe as mp
        if self._mesh is None:
            self._mesh = mp.solutions.face_mesh.FaceMesh(
                static_image_mode=False, max_num_faces=1,
                refine_landmarks=False, min_detection_confidence=0.3,
            )
        h, w = frame.shape[:2]
        scale = 1.0
        view = frame
        if max(h, w) > 640:
            scale = 640.0 / max(h, w)
            view = cv2.resize(frame, (int(w * scale), int(h * scale)), interpolation=cv2.INTER_AREA)
        result = self._mesh.process(cv2.cvtColor(view, cv2.COLOR_BGR2RGB))
        if not result.multi_face_landmarks:
            return None
        lm = result.multi_face_landmarks[0].landmark
        vh, vw = view.shape[:2]
        pts = np.array([[p.x * vw, p.y * vh] for p in lm[:468]], dtype=np.float64)
        if scale != 1.0:
            pts /= scale
        return pts

    def place(self, x, y, landmarks, frame=None):
        """Start a provisional manual target. Returns False if rejected."""
        frame_g = _face_frame(landmarks)
        if frame_g is None:
            self.status = "no face"
            self.provisional = None
            return False
        settings = getattr(self, "_settings", None) or DermSettings(enabled=True, manual_targets=True)
        if not settings.enabled or not settings.manual_targets or settings.mode == "auto":
            self.status = "manual marks disabled"
            self.provisional = None
            return False
        zone = _zone_of(frame_g, x, y, settings)
        if settings.neck and zone in (None, "face") and cv2.pointPolygonTest(
            frame_g["outline"], (float(x), float(y)), False,
        ) < 0:
            jaw, band = _jaw_band(frame_g, manual=True)
            if _near_jaw(jaw, band, x, y, 0.14 * frame_g["eye"]):
                zone = "neck"
        if zone is None:
            self.status = "outside enabled zones"
            self.provisional = None
            return False
        why = _protected(frame_g, x, y, settings)
        if why:
            self.status = f"protected:{why}"
            self.provisional = None
            return False
        if frame is not None and _chroma_far(frame, frame_g, x, y, settings):
            self.status = "protected:clothing"
            self.provisional = None
            return False
        lat, ver = _to_face(frame_g, x, y)
        radius = max(3.0, 0.045 * frame_g["eye"])
        self.provisional = {
            "x": float(x), "y": float(y), "lat": lat, "ver": ver,
            "radius": radius,
            "radius_norm": radius / frame_g["eye"],
            "zone": zone,
        }
        if frame is not None and zone in ("neck", "chest"):
            self._track_body_point(frame, frame_g, self.provisional, settings)
        self.status = "provisional"
        return True

    def adjust_radius(self, factor):
        if not self.provisional:
            return
        self.provisional["radius"] = float(np.clip(self.provisional["radius"] * factor, 2.0, 48.0))
        if self.last_frame is not None:
            eye = self.provisional.get("body_eye", self.last_frame["eye"])
            self.provisional["radius_norm"] = self.provisional["radius"] / eye

    def confirm(self, frame=None):
        if not self.provisional:
            self.status = "nothing to confirm"
            return None
        p = self.provisional
        item = {
            "id": uuid.uuid4().hex[:8],
            "label": f"spot {len(self.targets) + 1}",
            "kind": "manual",
            "zone": p["zone"],
            "lat": p["lat"],
            "ver": p["ver"],
            "radius_norm": p.get("radius_norm"),
            "radius_px": p["radius"],
            "strength": 1.0,
            "enabled": True,
            "state": "tracking",
            "alpha": 0.0,
            "hits": 1,
            "appearance": "manual",
        }
        item.update({key: value for key, value in p.items() if key.startswith("body_")})
        self.targets.append(item)
        self.provisional = None
        self.status = f"saved {item['id']}"
        self.save()
        return item["id"]

    def cancel(self):
        self.provisional = None
        self.status = "cancelled"

    def delete(self, target_id):
        self.targets = [t for t in self.targets if t["id"] != target_id]
        self.save()

    def delete_nearest(self, pointer):
        manual = [target for target in self.targets if target["kind"] == "manual"]
        if not manual:
            return None
        selected = manual[-1]
        if pointer is not None and self.last_frame is not None:
            selected = min(
                manual,
                key=lambda t: np.linalg.norm(self.target_position(t) - pointer),
            )
        self.delete(selected["id"])
        return selected["id"]

    def target_position(self, target):
        if "body_xy" in target:
            return np.asarray(target["body_xy"])
        return _project(self.last_frame, target["lat"], target["ver"])

    def _track_body_point(self, frame, frame_g, target, settings):
        """Follow nearby skin texture from the frame before healing."""
        if target.get("body_tick") == self.frame_index:
            return target["body_xy"] if target.get("body_found") else None
        target["body_tick"] = self.frame_index
        target["body_found"] = False
        h, w = frame.shape[:2]
        patch = target.get("body_patch") if target.get("body_size") == (h, w) else None
        if patch is None:
            target.pop("body_xy", None)
            x, y = np.rint(_project(frame_g, target["lat"], target["ver"])).astype(int)
            radius = (target.get("radius_norm") or 0.045) * frame_g["eye"]
            half = int(np.clip(round(radius) + 3, 5, 12))
            if not (half <= x < w - half and half <= y < h - half):
                return None
            sample = frame[y - half:y + half + 1, x - half:x + half + 1]
            patch = cv2.cvtColor(sample, cv2.COLOR_BGR2GRAY)
            if patch.std() < 2.0:
                return None
            border = np.concatenate((sample[0], sample[-1], sample[1:-1, 0], sample[1:-1, -1]))
            target.update(
                body_patch=patch, body_size=(h, w), body_xy=(x, y), body_found=True,
                body_reference=np.median(border, axis=0).astype(np.uint8), body_eye=frame_g["eye"],
                body_zone_area=self._zone_areas(frame_g, settings).get(target["zone"], 0.0),
            )
            return x, y

        x, y = target["body_xy"]
        half = patch.shape[0] // 2
        reach = half + int(np.clip(round(frame_g["eye"] * 0.18), 8, 22))
        x0, x1 = max(0, x - reach), min(w, x + reach + 1)
        y0, y1 = max(0, y - reach), min(h, y + reach + 1)
        search = cv2.cvtColor(frame[y0:y1, x0:x1], cv2.COLOR_BGR2GRAY)
        scores = cv2.matchTemplate(search, patch, cv2.TM_CCOEFF_NORMED)
        _, confidence, _, (px, py) = cv2.minMaxLoc(scores)
        if confidence < 0.78:
            return None
        target["body_xy"] = (x0 + px + half, y0 + py + half)
        target["body_found"] = True
        return target["body_xy"]

    def clear(self):
        self.targets = []
        self.candidates = []
        self.provisional = None
        self.save()

    def save(self):
        if not self.store_path:
            return
        self.store_path.parent.mkdir(parents=True, exist_ok=True)
        payload = []
        for t in self.targets:
            if t["kind"] != "manual":
                continue
            payload.append({k: t[k] for k in (
                "id", "label", "kind", "zone", "lat", "ver", "radius_px",
                "strength", "enabled", "appearance",
            )})
            if t.get("radius_norm") is not None:
                payload[-1]["radius_norm"] = t["radius_norm"]
        pending = self.store_path.with_suffix(".tmp")
        pending.write_text(json.dumps(payload, indent=2), encoding="utf-8")
        pending.replace(self.store_path)

    def load(self):
        if not self.store_path or not self.store_path.exists():
            return
        try:
            payload = json.loads(self.store_path.read_text(encoding="utf-8"))
        except (OSError, json.JSONDecodeError):
            self.status = "store unreadable"
            return
        self.targets = []
        for raw in payload:
            item = dict(raw)
            item.setdefault("state", "tracking")
            item.setdefault("alpha", 0.0)
            item.setdefault("hits", 1)
            item.setdefault("enabled", True)
            self.targets.append(item)

    def _strength_for(self, appearance, settings):
        return {
            "mole": settings.mole_remove,
            "freckle": settings.freckle_remove,
            "acne": settings.acne_remove,
            "spot": settings.spot_remove,
            "manual": 1.0,
        }.get(appearance, 0.0)

    def _discover(self, frame, frame_g, settings):
        """Find compact marks at multiple scales inside the eligible skin ROI."""
        face_w = abs(float(np.dot(frame_g["face_l"] - frame_g["face_r"], frame_g["axis"])))
        max_d = max(4.0, settings.max_spot_size * max(face_w, frame_g["eye"] * 2.0))
        body_max_d = max_d * 1.45
        large = min(41, int(np.ceil(body_max_d * 1.45)) | 1)
        mask_data = self._skin_mask(frame, frame_g, settings, pad=large)
        rejects = Counter()
        if mask_data is None:
            return [], rejects
        x0, y0, lab, skin = mask_data
        light = lab[:, :, 0]
        black = np.zeros_like(light)
        # Rectangular morphology is separable in OpenCV. Keep the round
        # kernel for tiny marks and use the cheaper shape at larger scales.
        for k in sorted({5, max(5, large // 2 | 1), large}):
            shape = cv2.MORPH_ELLIPSE if k <= 5 else cv2.MORPH_RECT
            kernel = cv2.getStructuringElement(shape, (k, k))
            np.maximum(black, cv2.morphologyEx(light, cv2.MORPH_BLACKHAT, kernel), out=black)
        gate = 28.0 - 18.0 * float(np.clip(settings.detection_sensitivity, 0.0, 1.0))
        mask = ((black > gate) & skin).astype(np.uint8)
        n, _, stats, centroids = cv2.connectedComponentsWithStats(mask, connectivity=8)
        found = []
        max_area = np.pi * (body_max_d * 0.5) ** 2
        zones = tuple(_body_zones(frame_g, settings))
        for i in range(1, n):
            area = int(stats[i, cv2.CC_STAT_AREA])
            if area > max_area:
                rejects["size"] += 1
                continue
            dx, dy = centroids[i]
            contrast = float(black[int(round(dy)), int(round(dx))])
            if (area == 1 and contrast < 30) or (area == 2 and contrast < 21):
                rejects["size"] += 1
                continue
            bw = int(stats[i, cv2.CC_STAT_WIDTH])
            bh = int(stats[i, cv2.CC_STAT_HEIGHT])
            compact = area / max(1.0, bw * bh)
            if settings.protect_tattoos and (compact < 0.45 or min(bw, bh) < 0.48 * max(bw, bh)):
                rejects["shape"] += 1
                continue
            cx, cy = dx + x0, dy + y0
            lat, ver = _to_face(frame_g, cx, cy)
            zone = _zone_at(zones, lat, ver)
            if zone is None:
                rejects["zone"] += 1
                continue
            diameter_limit = max_d if zone == "face" else body_max_d
            if max(bw, bh) > diameter_limit + 1 or area > np.pi * (diameter_limit * 0.5) ** 2:
                rejects["shape"] += 1
                continue
            if zone == "face":
                reason = _protected(frame_g, cx, cy, settings)
                if reason:
                    rejects[reason] += 1
                    continue
                if settings.protect_facial_hair and compact < 0.58:
                    rejects["facial detail"] += 1
                    continue
            # A real mark can occupy a single pixel in a webcam frame.
            # Require higher contrast for that case and the same temporal
            # confirmation as other automatic marks.
            tiny_dark_body = (
                zone != "face" and compact >= 0.60 and contrast >= (30 if area == 1 else 21)
            )
            if area < 3 and not tiny_dark_body:
                rejects["size"] += 1
                continue
            # a* is LAB channel 1. Higher means redder. Cosmetic bucket only.
            if tiny_dark_body and area < 8:
                appearance = "mole"
            elif lab[int(round(dy)), int(round(dx)), 1] > 150 and contrast < 40:
                appearance = "acne"
            elif contrast > 22 and compact > 0.45 and area >= 6:
                appearance = "mole"
            elif area < 8:
                appearance = "freckle"
            else:
                appearance = "spot"
            strength = self._strength_for(appearance, settings)
            if strength <= 0.0:
                rejects["strength"] += 1
                continue
            conf = float(np.clip(0.45 * compact + 0.55 * min(contrast / 40.0, 1.0), 0.0, 1.0))
            if conf < settings.confidence_threshold * 0.75:
                rejects["confidence"] += 1
                continue
            # Confidence measures detector certainty. On the body a compact
            # single pixel may score higher than a much more visible mark.
            priority = conf if zone == "face" else contrast * sqrt(min(area, 25)) * strength
            found.append({
                "lat": lat, "ver": ver, "radius_norm": max(2.0, 0.6 * max(bw, bh)) / frame_g["eye"],
                "zone": zone, "appearance": appearance, "confidence": conf,
                "kind": "auto", "contrast": contrast, "priority": priority,
            })
        # Bound the matching and painting work on noisy frames. Give the
        # strongest marks a separate budget in each enabled region.
        counts = Counter()
        selected = []
        for mark in sorted(found, key=lambda f: (f["priority"], f["confidence"], f["contrast"]), reverse=True):
            zone = mark["zone"]
            if counts[zone] >= _AUTO_LIMITS[zone]:
                rejects["candidate budget"] += 1
                continue
            counts[zone] += 1
            selected.append(mark)
        return selected, rejects

    def _match_auto(self, found, frame_g, settings):
        eye = frame_g["eye"]
        used = set()
        for target in self.targets:
            if target["kind"] != "auto":
                continue
            zone = target["zone"]
            body_match = zone in _BODY_ZONES and target.get("body_found")
            matches = [
                (np.hypot(target["lat"] - mark["lat"], target["ver"] - mark["ver"]), index)
                for index, mark in enumerate(found)
                if index not in used and (mark["zone"] == zone or (body_match and mark["zone"] in _BODY_ZONES))
            ]
            distance, index = min(matches, default=(float("inf"), None))
            if distance < 0.08 and found[index]["confidence"] >= settings.tracking_confidence * 0.75:
                if target.get("body_tick") == self.frame_index and not target.get("body_found"):
                    # A fresh automatic detection can reseed a lost local patch.
                    target.pop("body_patch", None)
                    target.pop("body_tick", None)
                radius = target["radius_norm"] if body_match else found[index]["radius_norm"]
                target.update(found[index], miss=0)
                target.update(zone=zone if body_match else found[index]["zone"], radius_norm=radius)
                used.add(index)
            elif body_match:
                # A confident local match remains valid outside the discovery window.
                target["miss"] = 0
            else:
                target["miss"] = target.get("miss", 0) + 1
                target["state"] = "lost"
        self.targets = [t for t in self.targets if t["kind"] != "auto" or t.get("miss", 0) < 2]
        for cand in list(self.candidates):
            best, bi = 1e9, None
            for i, f in enumerate(found):
                if i in used or f["zone"] != cand["zone"]:
                    continue
                d = np.hypot((cand["lat"] - f["lat"]) * eye, (cand["ver"] - f["ver"]) * eye)
                if d < best:
                    best, bi = d, i
            if bi is not None and best < 0.06 * eye:
                f = found[bi]
                used.add(bi)
                cand.update(f)
                cand["hits"] = cand.get("hits", 1) + 1
                cand["miss"] = 0
                if cand["hits"] >= settings.min_persistence and cand["confidence"] >= settings.confidence_threshold:
                    if not any(self._same(t, cand) for t in self.targets):
                        cand["state"] = "tracking"
                        cand["alpha"] = 0.0
                        cand["id"] = uuid.uuid4().hex[:8]
                        cand["enabled"] = True
                        cand["strength"] = 1.0
                        cand["label"] = cand["appearance"]
                        self.targets.append(cand)
                        self.candidates.remove(cand)
            else:
                cand["miss"] = cand.get("miss", 0) + 1
        self.candidates = [c for c in self.candidates if c.get("miss", 0) < 4]
        for i, f in enumerate(found):
            if i in used:
                continue
            if any(self._same(t, f) for t in self.targets):
                continue
            f["hits"] = 1
            f["miss"] = 0
            f["state"] = "candidate"
            self.candidates.append(f)
        counts = Counter()
        retained = []
        for target in sorted(self.targets, key=lambda t: -t.get("priority", 0.0)):
            if target["kind"] == "auto":
                zone = target["zone"]
                if counts[zone] >= _AUTO_LIMITS[zone]:
                    continue
                counts[zone] += 1
            retained.append(target)
        self.targets = retained

    @staticmethod
    def _same(a, b):
        return a["zone"] == b["zone"] and np.hypot(a["lat"] - b["lat"], a["ver"] - b["ver"]) < 0.05

    def apply(self, frame, landmarks=None, settings=None, limb_space=None, picking=False):
        """Return the frame, or a healed copy. Never mutates ``frame``.

        ``limb_space`` is the post-warp arm frame from LIMBTRIX. Targets
        stored with ``segment``, ``along``, and ``perp`` follow that arm.
        Face targets are unchanged.
        """
        settings = settings or getattr(self, "_settings", None) or DermSettings()
        self._settings = settings
        started = time.perf_counter() if settings.debug else 0.0
        self.pick_frame = frame if picking else None
        if not settings.enabled:
            self.debug_view = None
            return frame
        if (settings.arms or settings.hands) and limb_space is None:
            if not self._warned_limbs:
                self.notes.append("arms and hands are not tracked; those zones are ignored")
                self._warned_limbs = True
        lm = landmarks if landmarks is not None else self._mesh_landmarks(frame)
        frame_g = _face_frame(lm) if lm is not None else None
        self.last_frame = frame_g
        self.frame_index += 1
        if frame_g is None and limb_space is None:
            for t in self.targets:
                t["state"] = "lost"
                t["alpha"] = float(t.get("alpha", 0.0)) * settings.temporal_stability
            self.candidates.clear()
            if not settings.reacquire:
                self.targets = [t for t in self.targets if t["kind"] != "auto"]
            self.debug_view = self._debug(0, {}, 0, started, "NO_LANDMARKS") if settings.debug else None
            return frame

        do_auto = (
            settings.mode in ("hybrid", "auto")
            and settings.auto_detect
            and self.frame_index % max(1, min(4, settings.min_persistence)) == 0
        )
        if do_auto and frame_g is not None:
            for target in self.targets:
                if target["kind"] == "auto" and target["zone"] in ("neck", "chest"):
                    point = self._track_body_point(frame, frame_g, target, settings)
                    if point is not None:
                        target["lat"], target["ver"] = _to_face(frame_g, *point)
            found, rejects = self._discover(frame, frame_g, settings)
            if settings.debug:
                self._detection_debug = (dict(Counter(mark["zone"] for mark in found)), dict(rejects))
            self._match_auto(found, frame_g, settings)

        work = None
        healed = 0
        pixels = 0
        coverage = {"face": 0.0, "neck": 0.0, "chest": 0.0, "arms": 0.0, "hands": 0.0}
        if frame_g is None:
            zone_area = {"arms": 6400.0, "hands": 1600.0}
        else:
            zone_area = self._zone_areas(frame_g, settings)
            zone_area["arms"] = 6400.0
            zone_area["hands"] = 1600.0
        order = sorted(
            [t for t in self.targets if t.get("enabled", True)],
            key=lambda t: (0 if t["kind"] == "manual" else 1, -float(t.get("priority", 1.0))),
        )
        allow_manual = settings.manual_targets and settings.mode in ("hybrid", "manual")
        allow_auto = settings.auto_detect and settings.mode in ("hybrid", "auto")
        for t in order:
            if t["kind"] == "manual" and not allow_manual:
                continue
            if t["kind"] == "auto" and not allow_auto:
                continue
            if t["kind"] == "auto" and t.get("miss", 0):
                continue
            if t.get("segment") and limb_space is not None:
                mapped = limb_space.from_local(
                    t["segment"], float(t.get("along", 0.5)), float(t.get("perp", 0.0)),
                )
                if mapped is None:
                    t["state"] = "lost"
                    continue
                x, y = float(mapped[0]), float(mapped[1])
                why = "clothing" if settings.protect_clothing and _saturated(frame, x, y) else None
                zone = "hands" if t.get("zone") == "hands" else "arms"
                if zone == "arms" and not settings.arms:
                    zone = None
                if zone == "hands" and not settings.hands:
                    zone = None
            else:
                if frame_g is None:
                    t["state"] = "lost"
                    continue
                body = t.get("zone") in ("neck", "chest")
                if body:
                    xy = self._track_body_point(frame, frame_g, t, settings)
                    if xy is None:
                        t["state"] = "lost"
                        continue
                else:
                    xy = _project(frame_g, t["lat"], t["ver"])
                x, y = float(xy[0]), float(xy[1])
                why = _protected(frame_g, x, y, settings)
                if why is None and _chroma_far(frame, frame_g, x, y, settings, t.get("body_reference")):
                    why = "clothing"
                zone = _target_zone(frame_g, t, x, y, settings)
            h, w = frame.shape[:2]
            if why is not None or zone is None or zone != t.get("zone") or not (0 <= x < w and 0 <= y < h):
                t["state"] = "lost" if zone is None else "occluded"
                t["alpha"] = 0.0
                continue
            desired = float(t.get("strength", 1.0))
            if t["kind"] == "auto":
                desired *= self._strength_for(t.get("appearance", "spot"), settings)
            t["state"] = "tracking"
            stab = float(np.clip(settings.temporal_stability, 0.0, 0.98))
            t["alpha"] = stab * float(t.get("alpha", 0.0)) + (1.0 - stab) * desired
            if t["alpha"] < 0.04:
                continue
            if t.get("radius_norm") and frame_g is not None:
                radius = float(t["radius_norm"]) * t.get("body_eye", frame_g["eye"])
            elif t.get("radius_px"):
                radius = float(t["radius_px"])
            elif frame_g is not None:
                radius = 0.045 * frame_g["eye"]
            else:
                radius = 6.0
            area = np.pi * radius ** 2
            cap = settings.max_coverage * max(zone_area.get(t.get("zone"), 1.0), t.get("body_zone_area", 0.0), 1.0)
            if coverage.get(t.get("zone"), 0.0) + area > cap:
                t["state"] = "budget"
                continue
            if work is None:
                work = frame.copy()
            changed = _heal_disk(
                work, x, y, radius, t["alpha"],
                settings.texture_preserve, settings.color_match, settings.edge_feather,
                settings.lighting_preserve,
                source=frame if zone in ("face", "neck", "chest") else None,
                outline=frame_g["outline"] if zone == "face" else None,
                skin_reference=t.get("body_reference"),
                jaw_frame=frame_g if zone == "face" or zone in _BODY_ZONES else None,
                manual=t["kind"] == "manual",
            )
            if changed:
                coverage[t.get("zone")] = coverage.get(t.get("zone"), 0.0) + area
                healed += 1
                pixels += changed
            elif settings.debug:
                t["state"] = "no change"
        if self.provisional and frame_g is not None and allow_manual:
            pending = self.provisional
            body = pending["zone"] in ("neck", "chest")
            xy = self._track_body_point(frame, frame_g, pending, settings) if body else _project(
                frame_g, pending["lat"], pending["ver"],
            )
            radius = float(pending.get("radius_norm") or 0.0) * pending.get("body_eye", frame_g["eye"])
            if radius < 2.0:
                radius = float(pending["radius"])
            if xy is not None:
                x, y = map(float, xy)
                zone = _target_zone(frame_g, pending, x, y, settings)
            else:
                zone = None
            if (zone == pending["zone"]
                    and not _protected(frame_g, x, y, settings)
                    and not _chroma_far(frame, frame_g, x, y, settings, pending.get("body_reference"))):
                if work is None:
                    work = frame.copy()
                pixels += _heal_disk(
                    work, x, y, radius, 0.85,
                    settings.texture_preserve, settings.color_match, settings.edge_feather,
                    settings.lighting_preserve,
                    source=frame,
                    outline=frame_g["outline"] if zone == "face" else None,
                    skin_reference=pending.get("body_reference"),
                    jaw_frame=frame_g,
                    manual=True,
                )
        self.debug_view = self._debug(healed, coverage, pixels, started) if settings.debug else None
        return work if pixels else frame

    def _zone_areas(self, frame_g, settings):
        eye_area = frame_g["eye"] ** 2
        zones = {name: (start, end, half) for name, start, end, half in _body_zones(frame_g, settings)}
        areas = {name: 2 * half * (end - start) * eye_area
                 for name, (start, end, half) in zones.items()}
        if "neck" in zones and "chest" in zones:
            neck_start, neck_end, neck_half = zones["neck"]
            chest_start, chest_end, chest_half = zones["chest"]
            overlap = max(0.0, min(neck_end, chest_end) - max(neck_start, chest_start))
            areas["chest"] -= 2 * min(neck_half, chest_half) * overlap * eye_area
        return areas

    def _skin_mask(self, frame, frame_g, settings, pad):
        h, w = frame.shape[:2]
        polygons = []
        for _, start, end, half in _body_zones(frame_g, settings):
            corners = ((-half, start), (half, start), (half, end), (-half, end))
            polygons.append(np.rint([_project(frame_g, a, b) for a, b in corners]).astype(np.int32))
        if not polygons:
            return None
        x, y, width, height = cv2.boundingRect(np.concatenate(polygons))
        x0, y0 = max(0, x - pad), max(0, y - pad)
        x1, y1 = min(w, x + width + pad), min(h, y + height + pad)
        if x0 >= x1 or y0 >= y1:
            return None
        canvas = np.zeros((y1 - y0, x1 - x0), np.uint8)
        offset = np.array([x0, y0], np.int32)
        for polygon in polygons:
            cv2.fillConvexPoly(canvas, polygon - offset, 1)
        cheek = _project(frame_g, 0.45, 0.38)
        cx, cy = int(np.clip(cheek[0], 0, w - 1)), int(np.clip(cheek[1], 0, h - 1))
        patch = frame[max(0, cy - 2):cy + 3, max(0, cx - 2):cx + 3]
        cheek_lab = np.median(cv2.cvtColor(patch, cv2.COLOR_BGR2LAB), axis=(0, 1))
        lab = cv2.cvtColor(frame[y0:y1, x0:x1], cv2.COLOR_BGR2LAB)
        dist = np.square(lab[..., 1:].astype(np.float32) - cheek_lab[1:]).sum(axis=2)
        limit = 16.0 + 28.0 * float(np.clip(settings.detection_sensitivity, 0.0, 1.0))
        return x0, y0, lab, (canvas > 0) & (dist < limit ** 2)

    def _debug(self, healed, coverage, pixels, started, reason=""):
        detections, rejections = self._detection_debug
        return {
            "healed": healed,
            "pixels": pixels,
            "targets": len(self.targets),
            "candidates": len(self.candidates),
            "detections": detections,
            "rejections": rejections,
            "ms": (time.perf_counter() - started) * 1000,
            "coverage": coverage,
            "status": reason or self.status,
            "notes": list(self.notes),
            "provisional": self.provisional is not None,
        }
