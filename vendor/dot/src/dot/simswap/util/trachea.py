#!/usr/bin/env python3
"""TRACHEATRIX: cosmetic reduction of the apparent laryngeal prominence.

Frontal views are corrected with local shadow and highlight only. A
silhouette nudge runs only in a turned view, and only when the pixels
just outside the neck edge are a flat background. This is an image-space
effect, not a change to physical anatomy and not a medical assessment.

Disabled, or all strengths at zero, returns the same array.
"""

from __future__ import annotations

import json
import uuid
from dataclasses import dataclass
from pathlib import Path

import cv2
import numpy as np

from dot.simswap.util.neck_track import from_neck, neck_frame, pose_weights, to_neck

PRESETS = {
    "off": {"trachea_enabled": False},
    "light_only": {
        "trachea_enabled": True,
        "trachea_projection_reduce": 0.0,
        "trachea_contour_smooth": 0.0,
        "trachea_shadow_reduce": 0.25,
        "trachea_highlight_reduce": 0.20,
        "trachea_texture_preserve": 0.95,
    },
    "subtle": {
        "trachea_enabled": True,
        "trachea_projection_reduce": 0.20,
        "trachea_contour_smooth": 0.15,
        "trachea_shadow_reduce": 0.20,
        "trachea_highlight_reduce": 0.15,
        "trachea_texture_preserve": 0.95,
        "trachea_temporal_stability": 0.90,
    },
    "natural": {
        "trachea_enabled": True,
        "trachea_projection_reduce": 0.35,
        "trachea_contour_smooth": 0.20,
        "trachea_shadow_reduce": 0.30,
        "trachea_highlight_reduce": 0.25,
        "trachea_texture_preserve": 0.95,
        "trachea_temporal_stability": 0.90,
    },
    "soft_neck": {
        "trachea_enabled": True,
        "trachea_projection_reduce": 0.55,
        "trachea_contour_smooth": 0.30,
        "trachea_shadow_reduce": 0.45,
        "trachea_highlight_reduce": 0.35,
        "trachea_texture_preserve": 0.95,
        "trachea_temporal_stability": 0.90,
    },
    "strong": {
        "trachea_enabled": True,
        "trachea_projection_reduce": 0.75,
        "trachea_contour_smooth": 0.40,
        "trachea_shadow_reduce": 0.60,
        "trachea_highlight_reduce": 0.45,
        "trachea_texture_preserve": 0.90,
        "trachea_temporal_stability": 0.92,
    },
}

# Shared cap on low-frequency brightness change, in 0..255 L.
_PHOTO_BUDGET = 16.0


@dataclass
class TracheaSettings:
    enabled: bool = False
    mode: str = "hybrid"  # hybrid | manual | auto
    projection_reduce: float = 0.0
    contour_smooth: float = 0.0
    shadow_reduce: float = 0.0
    highlight_reduce: float = 0.0
    texture_preserve: float = 0.95
    # Fractions of estimated neck width and visible neck height. Not a strength.
    region_width: float = 0.25
    region_height: float = 0.30
    vertical_offset: float = 0.0
    horizontal_offset: float = 0.0
    edge_feather: float = 0.35
    tracking_confidence: float = 0.80
    temporal_stability: float = 0.90
    auto_reacquire: bool = True
    swallow_protect: bool = True
    speech_protect: bool = True
    motion_attenuation: float = 0.65
    pose_adaptive: bool = True
    frontal_strength: float = 1.0
    oblique_strength: float = 0.85
    profile_strength: float = 0.75
    protect_jaw: bool = True
    protect_clothing: bool = True
    protect_background: bool = True
    debug: bool = False

    @classmethod
    def from_option(cls, opt) -> "TracheaSettings":
        def g(name, default):
            return getattr(opt, name, default)
        return cls(
            enabled=bool(g("trachea_enabled", False)),
            mode=str(g("trachea_mode", "hybrid")),
            projection_reduce=float(g("trachea_projection_reduce", 0.0)),
            contour_smooth=float(g("trachea_contour_smooth", 0.0)),
            shadow_reduce=float(g("trachea_shadow_reduce", 0.0)),
            highlight_reduce=float(g("trachea_highlight_reduce", 0.0)),
            texture_preserve=float(g("trachea_texture_preserve", 0.95)),
            region_width=float(g("trachea_region_width", 0.25)),
            region_height=float(g("trachea_region_height", 0.30)),
            vertical_offset=float(g("trachea_vertical_offset", 0.0)),
            horizontal_offset=float(g("trachea_horizontal_offset", 0.0)),
            edge_feather=float(g("trachea_edge_feather", 0.35)),
            tracking_confidence=float(g("trachea_tracking_confidence", 0.80)),
            temporal_stability=float(g("trachea_temporal_stability", 0.90)),
            auto_reacquire=bool(g("trachea_auto_reacquire", True)),
            swallow_protect=bool(g("trachea_swallow_protect", True)),
            speech_protect=bool(g("trachea_speech_protect", True)),
            motion_attenuation=float(g("trachea_motion_attenuation", 0.65)),
            pose_adaptive=bool(g("trachea_pose_adaptive", True)),
            frontal_strength=float(g("trachea_frontal_strength", 1.0)),
            oblique_strength=float(g("trachea_oblique_strength", 0.85)),
            profile_strength=float(g("trachea_profile_strength", 0.75)),
            protect_jaw=bool(g("trachea_protect_jaw", True)),
            protect_clothing=bool(g("trachea_protect_clothing", True)),
            protect_background=bool(g("trachea_protect_background", True)),
            debug=bool(g("trachea_debug", False)),
        )


class TracheaEngine:
    def __init__(self, store_path=None):
        self.store_path = Path(store_path) if store_path else None
        self.target = None
        self.provisional = None
        self.gain = 0.0
        self.prev_chin = None
        self.prev_patch = None
        self.status = ""
        self.reason = ""
        self.debug_view = None
        self.last_frame = None
        if self.store_path and self.store_path.exists():
            self.load()

    def place(self, x, y, landmarks):
        frame = neck_frame(landmarks)
        if frame is None:
            self.status = "NECK_REGION_UNAVAILABLE"
            self.provisional = None
            return False
        lat, ver = to_neck(frame, x, y)
        chin_v = float(np.dot(frame["chin"] - frame["origin"], frame["down"]) / frame["eye"])
        if ver < chin_v - 0.02:
            self.status = "protected:jaw"
            self.provisional = None
            return False
        self.provisional = {"lat": lat, "ver": ver, "x": float(x), "y": float(y)}
        self.status = "provisional"
        return True

    def confirm(self):
        if not self.provisional:
            self.status = "nothing to confirm"
            return None
        self.target = {
            "id": uuid.uuid4().hex[:8],
            "source": "manual",
            "lat": self.provisional["lat"],
            "ver": self.provisional["ver"],
            "enabled": True,
        }
        self.provisional = None
        self.gain = 0.0
        self.status = "saved"
        self.save()
        return self.target["id"]

    def cancel(self):
        self.provisional = None
        self.status = "cancelled"

    def clear(self):
        self.target = None
        self.provisional = None
        self.gain = 0.0
        self.prev_chin = None
        self.prev_patch = None
        self.save()

    def save(self):
        if not self.store_path:
            return
        self.store_path.parent.mkdir(parents=True, exist_ok=True)
        payload = None if self.target is None else {
            k: self.target[k] for k in ("id", "source", "lat", "ver", "enabled")
        }
        self.store_path.write_text(json.dumps(payload), encoding="utf-8")

    def load(self):
        if not self.store_path or not self.store_path.exists():
            return
        try:
            payload = json.loads(self.store_path.read_text(encoding="utf-8"))
        except (OSError, json.JSONDecodeError):
            self.status = "store unreadable"
            return
        if isinstance(payload, dict) and "lat" in payload:
            payload.setdefault("enabled", True)
            payload.setdefault("source", "manual")
            self.target = payload

    def apply(self, frame, landmarks=None, settings=None, background=None):
        """Return ``frame`` unchanged when off or when nothing is corrected."""
        settings = settings or TracheaSettings()
        if not settings.enabled:
            self.debug_view = None
            self.reason = ""
            return frame
        frame_g = neck_frame(landmarks) if landmarks is not None else None
        self.last_frame = frame_g
        if frame_g is None:
            self.reason = "NECK_REGION_UNAVAILABLE"
            self.gain *= float(settings.temporal_stability)
            self.debug_view = self._debug(settings, 0.0, False)
            return frame

        photo = settings.shadow_reduce > 1e-6 or settings.highlight_reduce > 1e-6
        geom = settings.projection_reduce > 1e-6
        if not photo and not geom:
            self.reason = ""
            self.debug_view = self._debug(settings, 0.0, False) if settings.debug else None
            return frame

        center, reason = self._center(frame, frame_g, settings)
        if center is None:
            self.reason = reason
            self.gain *= float(settings.temporal_stability)
            self.debug_view = self._debug(settings, 0.0, False) if settings.debug else None
            return frame

        pose_gain = self._pose_gain(frame_g, settings)
        motion_gain, motion_reason = self._motion_gain(frame, frame_g, center, settings)
        desired = pose_gain * motion_gain
        if motion_reason:
            reason = motion_reason
        stab = float(np.clip(settings.temporal_stability, 0.0, 0.98))
        self.gain = stab * self.gain + (1.0 - stab) * desired
        if self.gain < 0.03:
            self.reason = reason or "LOW_TRACKING_CONFIDENCE"
            self.debug_view = self._debug(settings, self.gain, False) if settings.debug else None
            return frame

        out = frame
        changed = False
        # Geometry first, only for a turned view with a safe background.
        # Frontal projection is not faked with a shrink.
        did_geom = False
        if geom and frame_g["yaw"] >= 0.12:
            warped, did_geom, geom_reason = _silhouette(
                out, frame_g, center, settings, self.gain, background=background,
            )
            if did_geom:
                out = warped
                changed = True
            elif geom_reason:
                reason = geom_reason
        elif geom and frame_g["yaw"] < 0.12:
            reason = reason or "FRONTAL_PHOTOMETRIC_ONLY"

        if photo:
            lit, did_photo = _photometric(out, frame_g, center, settings, self.gain)
            if did_photo:
                out = lit
                changed = True
            elif not did_geom:
                reason = reason or "INSUFFICIENT_CONTRAST"

        self.reason = reason
        self.prev_chin = frame_g["chin"].copy()
        self.debug_view = self._debug(settings, self.gain, did_geom) if settings.debug else None
        return out if changed else frame

    def _center(self, frame, frame_g, settings):
        mode = settings.mode
        if self.provisional is not None:
            return (self.provisional["lat"], self.provisional["ver"]), "provisional"
        if self.target is not None and self.target.get("enabled", True) and mode in ("hybrid", "manual"):
            lat = self.target["lat"] + settings.horizontal_offset
            ver = self.target["ver"] + settings.vertical_offset
            return (lat, ver), ""
        if mode == "manual":
            return None, "NECK_REGION_UNAVAILABLE"
        found = _auto_center(frame, frame_g, settings)
        if found is None:
            return None, "INSUFFICIENT_EVIDENCE"
        return found, ""

    def _pose_gain(self, frame_g, settings):
        if not settings.pose_adaptive:
            return 1.0
        fw, ow, pw = pose_weights(frame_g["yaw"])
        return (
            fw * settings.frontal_strength
            + ow * settings.oblique_strength
            + pw * settings.profile_strength
        )

    def _motion_gain(self, frame, frame_g, center, settings):
        xy = from_neck(frame_g, center[0], center[1])
        x, y = int(xy[0]), int(xy[1])
        h, w = frame.shape[:2]
        if not (2 <= x < w - 2 and 2 <= y < h - 2):
            return 0.0, "TARGET_OCCLUDED"
        patch = frame[y - 2:y + 3, x - 2:x + 3].astype(np.float32)
        gain = 1.0
        reason = ""
        if self.prev_patch is not None and self.prev_patch.shape == patch.shape:
            mad = float(np.mean(np.abs(patch - self.prev_patch)))
            if settings.swallow_protect and mad > 18.0:
                gain *= 1.0 - float(np.clip(settings.motion_attenuation, 0.0, 1.0))
                reason = "RAPID_LOCAL_MOTION"
        if settings.speech_protect and frame_g["mouth_open"] > 0.45:
            gain *= 1.0 - 0.45 * float(np.clip(settings.motion_attenuation, 0.0, 1.0))
            reason = reason or "SPEECH_MOTION"
        if self.prev_chin is not None:
            jump = float(np.linalg.norm(frame_g["chin"] - self.prev_chin)) / frame_g["eye"]
            if jump > 0.18:
                gain *= 0.35
                reason = "LOW_TRACKING_CONFIDENCE"
        self.prev_patch = patch
        chin_v = float(np.dot(frame_g["chin"] - frame_g["origin"], frame_g["down"]) / frame_g["eye"])
        if settings.protect_jaw and center[1] < chin_v - 0.02:
            return 0.0, "protected:jaw"
        return float(np.clip(gain, 0.0, 1.0)), reason

    def _debug(self, settings, gain, did_geom):
        return {
            "gain": float(gain),
            "reason": self.reason,
            "geometric": bool(did_geom),
            "status": self.status,
            "manual": self.target is not None,
        }


def _auto_center(frame, frame_g, settings):
    """Search the anterior neck for a local light/dark pair. None if weak."""
    chin_v = float(np.dot(frame_g["chin"] - frame_g["origin"], frame_g["down"]) / frame_g["eye"])
    best = None
    best_score = 4.0 + 4.0 * float(np.clip(settings.tracking_confidence, 0.0, 1.0))
    for ver in np.linspace(chin_v + 0.18, chin_v + 0.70, 8):
        xy = from_neck(frame_g, settings.horizontal_offset, ver + settings.vertical_offset)
        x, y = int(xy[0]), int(xy[1])
        h, w = frame.shape[:2]
        if not (4 <= x < w - 4 and 4 <= y < h - 4):
            continue
        patch = frame[y - 3:y + 4, x - 3:x + 4]
        lab = cv2.cvtColor(patch, cv2.COLOR_BGR2LAB)[:, :, 0].astype(np.float32)
        score = float(lab.max() - lab.min())
        if score > best_score:
            best_score = score
            best = (settings.horizontal_offset, float(ver + settings.vertical_offset))
    return best


def _region_mask(shape, frame_g, center, settings):
    h, w = shape[:2]
    lat, ver = center
    xy = from_neck(frame_g, lat, ver)
    rw = 0.5 * float(np.clip(settings.region_width, 0.05, 1.0)) * frame_g["neck_width"]
    rh = 0.5 * float(np.clip(settings.region_height, 0.05, 1.0)) * frame_g["neck_height"]
    feather = float(np.clip(settings.edge_feather, 0.0, 1.0))
    # A zero feather still keeps a two-pixel transition.
    fade = max(2.0, feather * min(rw, rh))
    pad = int(max(rw, rh) + 8)
    x0, x1 = max(0, int(xy[0]) - pad), min(w, int(xy[0]) + pad + 1)
    y0, y1 = max(0, int(xy[1]) - pad), min(h, int(xy[1]) + pad + 1)
    yy, xx = np.ogrid[y0:y1, x0:x1]
    dx, dy = xx - xy[0], yy - xy[1]
    axis_x, axis_y = frame_g["axis"]
    down_x, down_y = frame_g["down"]
    along = dx * axis_x + dy * axis_y
    down = dx * down_x + dy * down_y
    # Ellipse in neck axes. Inside the core the weight is 1, then it falls.
    norm = np.sqrt((along / max(rw, 1.0)) ** 2 + (down / max(rh, 1.0)) ** 2)
    mask = np.clip((1.0 + fade / max(rw, 1.0) - norm) / (fade / max(rw, 1.0)), 0.0, 1.0)
    # Keep the correction off the jaw and chin. neck_thin owns that contour.
    chin_v = float(np.dot(frame_g["chin"] - frame_g["origin"], frame_g["down"]) / frame_g["eye"])
    ver_u = float(center[1]) + down / frame_g["eye"]
    below = np.clip((ver_u - (chin_v + 0.02)) / 0.06, 0.0, 1.0)
    below = below * below * (3.0 - 2.0 * below)
    if settings.protect_jaw:
        mask *= below
    return mask.astype(np.float32), (y0, y1, x0, x1), rw, rh


def _photometric(frame, frame_g, center, settings, gain):
    sub, (y0, y1, x0, x1), rw, rh = _region_mask(frame.shape, frame_g, center, settings)
    if not sub.size or float(sub.max()) < 0.2:
        return frame, False
    roi = frame[y0:y1, x0:x1]
    lab = cv2.cvtColor(roi, cv2.COLOR_BGR2LAB).astype(np.float32)
    L = lab[:, :, 0]
    if settings.protect_clothing:
        chin = frame_g["chin"] + 0.13 * frame_g["eye"] * frame_g["down"]
        h, w = frame.shape[:2]
        x, y = int(np.clip(chin[0], 0, w - 1)), int(np.clip(chin[1], 0, h - 1))
        anchor = frame[max(0, y - 2):y + 3, max(0, x - 2):x + 3]
        reference = np.median(cv2.cvtColor(anchor, cv2.COLOR_BGR2LAB), axis=(0, 1))
        chroma = np.linalg.norm(lab[..., 1:] - reference[1:], axis=2)
        sub *= np.clip((28.0 - chroma) / 10.0, 0.0, 1.0)
    sigma = max(1.6, 0.18 * max(rw, rh))
    low = cv2.GaussianBlur(L, (0, 0), sigma)
    broad = cv2.GaussianBlur(L, (0, 0), sigma * 3.2)
    contrast = low - broad
    delta = np.zeros_like(L)
    if settings.shadow_reduce > 0.0:
        delta += -np.minimum(contrast, 0.0) * np.float32(settings.shadow_reduce)
    if settings.highlight_reduce > 0.0:
        delta += -np.maximum(contrast, 0.0) * np.float32(settings.highlight_reduce)
    delta *= sub * np.float32(gain)
    budget = min(_PHOTO_BUDGET, 4.0 + 14.0 * max(settings.shadow_reduce, settings.highlight_reduce))
    peak = float(np.max(np.abs(delta))) if delta.size else 0.0
    if peak > budget:
        delta *= budget / peak
        peak = budget
    if peak < 0.4:
        return frame, False
    high = L - low
    texture = float(np.clip(settings.texture_preserve, 0.0, 1.0))
    # Replace only the coarse local contrast. Fine detail is `high`.
    out_L = np.clip(low + delta + texture * high + (1.0 - texture) * cv2.GaussianBlur(high, (0, 0), 0.8), 0, 255)
    lab[:, :, 0] = out_L
    converted = cv2.cvtColor(lab.astype(np.uint8), cv2.COLOR_LAB2BGR)
    write = sub > 0.02
    out = frame.copy()
    view = out[y0:y1, x0:x1]
    view[write] = converted[write]
    return out, True


def _silhouette(frame, frame_g, center, settings, gain, background=None):
    """Nudge a neck bulge inward when the outside strip is flat background.

    Returns (image, applied, reason). Frontal callers should not use this.
    """
    if not settings.protect_background:
        return frame, False, "BACKGROUND_RECONSTRUCTION_UNSAFE"
    h, w = frame.shape[:2]
    xy = from_neck(frame_g, center[0], center[1])
    cx, cy = int(xy[0]), int(xy[1])
    rh = 0.5 * float(np.clip(settings.region_height, 0.05, 1.0)) * frame_g["neck_height"]
    # Anterior direction follows the nose: the side the nose has shifted toward.
    nose = frame_g["pts"][4, :2]
    front = 1.0 if float(np.dot(nose - frame_g["origin"], frame_g["axis"])) >= 0.0 else -1.0
    y0 = max(0, int(cy - rh))
    y1 = min(h - 1, int(cy + rh))
    if y1 - y0 < 8:
        return frame, False, "PROFILE_CONTOUR_UNRELIABLE"
    # Skin reference from the cheek side of the center.
    if not (1 <= cx < w - 1 and 1 <= cy < h - 1):
        return frame, False, "TARGET_OCCLUDED"
    skin = frame[cy, cx].astype(np.float32)
    bounds = []
    for y in range(y0, y1):
        edge = None
        x = cx
        while 1 <= x < w - 1:
            if np.linalg.norm(frame[y, x].astype(np.float32) - skin) > 48.0:
                edge = x
                break
            x += int(front) if front != 0 else 1
            if abs(x - cx) > int(0.45 * frame_g["neck_width"]):
                break
        bounds.append(edge if edge is not None else cx)
    bounds = np.array(bounds, np.float32)
    # Reference contour: a straight line, then extra vertical smoothing.
    line = np.linspace(bounds[0], bounds[-1], bounds.size).astype(np.float32)
    smooth = float(np.clip(settings.contour_smooth, 0.0, 1.0))
    if smooth > 0.0:
        k = int(max(3, round(3 + smooth * 12)))
        if k % 2 == 0:
            k += 1
        line = cv2.GaussianBlur(line.reshape(-1, 1), (1, k), 0).ravel()
    # Outward deviation toward `front`.
    if front >= 0:
        dev = bounds - line
    else:
        dev = line - bounds
    if float(np.max(dev)) < 2.0:
        return frame, False, "PROFILE_CONTOUR_UNRELIABLE"
    if background is not None and (background.calibrating or background.status == "stale"):
        return frame, False, "BACKGROUND_RECONSTRUCTION_UNSAFE"
    has_plate = background is not None and background.color is not None
    if not has_plate:
        outside = []
        for i, y in enumerate(range(y0, y1)):
            ox = int(bounds[i] + front * 4)
            if 0 <= ox < w:
                outside.append(frame[y, ox].astype(np.float32))
        if len(outside) < 6:
            return frame, False, "BACKGROUND_RECONSTRUCTION_UNSAFE"
        outside = np.stack(outside, axis=0)
        if float(outside.std(axis=0).max()) > 12.0:
            return frame, False, "BACKGROUND_RECONSTRUCTION_UNSAFE"
        fill = np.median(outside, axis=0)
    amount = float(np.clip(settings.projection_reduce, 0.0, 1.0)) * float(gain)
    out = None
    span = max(y1 - y0 - 1, 1)
    for i, y in enumerate(range(y0, y1)):
        # Fade the correction at the ends of the segment. contour_smooth
        # lengthens that fade. This is not an image blur.
        end = 0.08 + 0.22 * smooth
        t = i / span
        fade = _smoothstep(t / end) * _smoothstep((1.0 - t) / end) if end > 1e-3 else 1.0
        shift = dev[i] * amount * fade
        if shift < 0.6:
            continue
        edge = int(round(bounds[i]))
        new_edge = int(round(edge - front * shift))
        lo, hi = sorted((edge, new_edge))
        lo = max(0, lo)
        hi = min(w - 1, hi)
        if has_plate:
            if background.color.shape[:2] != frame.shape[:2] or np.any(background.conf[y, lo:hi + 1] < 0.85):
                return frame, False, "BACKGROUND_RECONSTRUCTION_UNSAFE"
            fill = background.color[y, lo:hi + 1]
        view = frame[y, lo:hi + 1]
        if np.array_equal(view, fill):
            continue
        if out is None:
            out = frame.copy()
        out[y, lo:hi + 1] = fill
    if out is None:
        return frame, False, "PROFILE_SHIFT_SUBPIXEL"
    return out, True, ""


def _smoothstep(t):
    t = float(np.clip(t, 0.0, 1.0))
    return t * t * (3.0 - 2.0 * t)
