#!/usr/bin/env python3
"""LIMBTRIX: cosmetic arm refinement on the already composited frame.

Photometric terms (shading, vein-like ridges, fine dark hair-like ridges)
run without a background plate. Silhouette thinning runs only when VOIDPLATE
can fill the pixels the narrower arm uncovers, and only along each limb's
own axis. The original frame object is returned unchanged when the module
is off or when a correction is refused.

This is an image-space effect. It does not measure anatomy and it does not
remove hair. ``limb_hair_reduce`` only fades thin dark ridges a few pixels
wide, and only where those ridges are actually resolved.

Shoulder narrowing is implemented and marked experimental. Presets leave it
at zero. It does not run unless ``limb_shoulder`` is on and the plate can
support the gap.
"""

from __future__ import annotations

import time
from dataclasses import dataclass

import cv2
import numpy as np

from dot.simswap.util.body_track import BodyTracker
from dot.simswap.util.voidplate import VoidSettings

PRESETS = {
    "off": {"limb_enabled": False},
    "soft_only": {
        "limb_enabled": True,
        "limb_upper_arm_thin": 0.0,
        "limb_forearm_thin": 0.0,
        "limb_wrist_thin": 0.0,
        "limb_shoulder_narrow": 0.0,
        "limb_muscle_contour_reduce": 0.0,
        "limb_vein_reduce": 0.30,
        "limb_hair_reduce": 0.20,
        "limb_muscle_shadow_reduce": 0.30,
        "limb_muscle_highlight_reduce": 0.15,
        "limb_texture_preserve": 0.95,
    },
    "natural": {
        "limb_enabled": True,
        "limb_upper_arm_thin": 0.07,
        "limb_forearm_thin": 0.09,
        "limb_wrist_thin": 0.03,
        "limb_shoulder_narrow": 0.0,
        "limb_muscle_contour_reduce": 0.10,
        "limb_vein_reduce": 0.30,
        "limb_hair_reduce": 0.25,
        "limb_muscle_shadow_reduce": 0.25,
        "limb_muscle_highlight_reduce": 0.15,
        "limb_texture_preserve": 0.95,
    },
    "delicate": {
        "limb_enabled": True,
        "limb_upper_arm_thin": 0.12,
        "limb_forearm_thin": 0.15,
        "limb_wrist_thin": 0.05,
        "limb_shoulder_narrow": 0.0,
        "limb_muscle_contour_reduce": 0.20,
        "limb_vein_reduce": 0.45,
        "limb_hair_reduce": 0.35,
        "limb_muscle_shadow_reduce": 0.35,
        "limb_muscle_highlight_reduce": 0.20,
        "limb_texture_preserve": 0.95,
    },
    "petite": {
        "limb_enabled": True,
        "limb_upper_arm_thin": 0.18,
        "limb_forearm_thin": 0.20,
        "limb_wrist_thin": 0.08,
        "limb_shoulder_narrow": 0.0,
        "limb_muscle_contour_reduce": 0.30,
        "limb_vein_reduce": 0.50,
        "limb_hair_reduce": 0.45,
        "limb_muscle_shadow_reduce": 0.40,
        "limb_muscle_highlight_reduce": 0.25,
        "limb_texture_preserve": 0.90,
    },
}

_ORDER = {"shoulder": 0, "upper": 1, "forearm": 2, "wrist": 3}
_PHOTO_BUDGET = 18.0
_CONTOUR_MARGIN = 5.5
ARM_THIN_LIMITS = {"upper_arm_thin": 0.30, "forearm_thin": 0.30, "wrist_thin": 0.15}


@dataclass
class LimbSettings:
    enabled: bool = False
    left_arm: bool = True
    right_arm: bool = True
    upper_arm: bool = True
    forearm: bool = True
    wrist: bool = True
    shoulder: bool = False
    # Fractions of local visible width. 0.10 asks for about 10% less width.
    upper_arm_thin: float = 0.10
    forearm_thin: float = 0.12
    wrist_thin: float = 0.05
    shoulder_narrow: float = 0.0
    muscle_contour_reduce: float = 0.15
    # 0 leaves the measured contour. 1 follows a smoothed width profile.
    # This is not an image blur.
    contour_smooth: float = 0.25
    vein_reduce: float = 0.35
    hair_reduce: float = 0.25
    muscle_shadow_reduce: float = 0.30
    muscle_highlight_reduce: float = 0.15
    texture_preserve: float = 0.95
    # 0 leaves arm color alone. Above 0 needs a reference set with set_skin_ref.
    skin_color_match: float = 0.0
    tracking_confidence: float = 0.80
    temporal_stability: float = 0.85
    motion_adaptive: bool = True
    motion_attenuation: float = 0.60
    auto_reacquire: bool = True
    joint_protect: bool = True
    hand_protect: bool = True
    clothing_protect: bool = True
    tattoo_protect: bool = True
    background_protect: bool = True
    background_mode: str = "auto"
    background_confidence: float = 0.85
    debug: bool = False
    compare: str = "off"
    skin_pick: bool = False

    @classmethod
    def from_option(cls, opt) -> "LimbSettings":
        def g(name, default):
            return getattr(opt, name, default)
        return cls(
            enabled=bool(g("limb_enabled", False)),
            left_arm=bool(g("limb_left_arm", True)),
            right_arm=bool(g("limb_right_arm", True)),
            upper_arm=bool(g("limb_upper_arm", True)),
            forearm=bool(g("limb_forearm", True)),
            wrist=bool(g("limb_wrist", True)),
            shoulder=bool(g("limb_shoulder", False)),
            upper_arm_thin=float(g("limb_upper_arm_thin", 0.10)),
            forearm_thin=float(g("limb_forearm_thin", 0.12)),
            wrist_thin=float(g("limb_wrist_thin", 0.05)),
            shoulder_narrow=float(g("limb_shoulder_narrow", 0.0)),
            muscle_contour_reduce=float(g("limb_muscle_contour_reduce", 0.15)),
            contour_smooth=float(g("limb_contour_smooth", 0.25)),
            vein_reduce=float(g("limb_vein_reduce", 0.35)),
            hair_reduce=float(g("limb_hair_reduce", 0.25)),
            muscle_shadow_reduce=float(g("limb_muscle_shadow_reduce", 0.30)),
            muscle_highlight_reduce=float(g("limb_muscle_highlight_reduce", 0.15)),
            texture_preserve=float(g("limb_texture_preserve", 0.95)),
            skin_color_match=float(g("limb_skin_color_match", 0.0)),
            tracking_confidence=float(g("limb_tracking_confidence", 0.80)),
            temporal_stability=float(g("limb_temporal_stability", 0.85)),
            motion_adaptive=bool(g("limb_motion_adaptive", True)),
            motion_attenuation=float(g("limb_motion_attenuation", 0.60)),
            auto_reacquire=bool(g("limb_auto_reacquire", True)),
            joint_protect=bool(g("limb_joint_protect", True)),
            hand_protect=bool(g("limb_hand_protect", True)),
            clothing_protect=bool(g("limb_clothing_protect", True)),
            tattoo_protect=bool(g("limb_tattoo_protect", True)),
            background_protect=bool(g("limb_background_protect", True)),
            background_mode=str(g("limb_background_mode", "auto")),
            background_confidence=float(g("limb_background_confidence", 0.85)),
            debug=bool(g("limb_debug", False)),
            compare=str(g("limb_compare", "off")),
            skin_pick=bool(g("limb_skin_pick", False)),
        )

    def photo_active(self):
        return (
            self.vein_reduce > 1e-6
            or self.hair_reduce > 1e-6
            or self.muscle_shadow_reduce > 1e-6
            or self.muscle_highlight_reduce > 1e-6
            or self.skin_color_match > 1e-6
        )

    def geom_active(self):
        return (
            (self.upper_arm and self.upper_arm_thin > 1e-6)
            or (self.forearm and self.forearm_thin > 1e-6)
            or (self.wrist and self.wrist_thin > 1e-6)
            or (self.shoulder and self.shoulder_narrow > 1e-6)
            or self.muscle_contour_reduce > 1e-6
        )


def apply_preset(opt, name):
    """Reset LIMBTRIX fields to defaults, then apply one preset.

    Other modules are not touched. Omitted preset keys keep those defaults.
    """
    if name not in PRESETS:
        raise ValueError(f"unknown limb preset '{name}'")
    base = LimbSettings()
    for field, value in _as_option(base).items():
        setattr(opt, field, value)
    for key, value in PRESETS[name].items():
        setattr(opt, key, value)


def _as_option(settings):
    return {
        "limb_enabled": settings.enabled,
        "limb_left_arm": settings.left_arm,
        "limb_right_arm": settings.right_arm,
        "limb_upper_arm": settings.upper_arm,
        "limb_forearm": settings.forearm,
        "limb_wrist": settings.wrist,
        "limb_shoulder": settings.shoulder,
        "limb_upper_arm_thin": settings.upper_arm_thin,
        "limb_forearm_thin": settings.forearm_thin,
        "limb_wrist_thin": settings.wrist_thin,
        "limb_shoulder_narrow": settings.shoulder_narrow,
        "limb_muscle_contour_reduce": settings.muscle_contour_reduce,
        "limb_contour_smooth": settings.contour_smooth,
        "limb_vein_reduce": settings.vein_reduce,
        "limb_hair_reduce": settings.hair_reduce,
        "limb_muscle_shadow_reduce": settings.muscle_shadow_reduce,
        "limb_muscle_highlight_reduce": settings.muscle_highlight_reduce,
        "limb_texture_preserve": settings.texture_preserve,
        "limb_skin_color_match": settings.skin_color_match,
        "limb_tracking_confidence": settings.tracking_confidence,
        "limb_temporal_stability": settings.temporal_stability,
        "limb_motion_adaptive": settings.motion_adaptive,
        "limb_motion_attenuation": settings.motion_attenuation,
        "limb_auto_reacquire": settings.auto_reacquire,
        "limb_joint_protect": settings.joint_protect,
        "limb_hand_protect": settings.hand_protect,
        "limb_clothing_protect": settings.clothing_protect,
        "limb_tattoo_protect": settings.tattoo_protect,
        "limb_background_protect": settings.background_protect,
        "limb_background_mode": settings.background_mode,
        "limb_background_confidence": settings.background_confidence,
        "limb_debug": settings.debug,
        "limb_compare": settings.compare,
        "limb_skin_pick": settings.skin_pick,
    }


class LimbSpace:
    """Post-warp lookup so DERMATRIX spots stay on the arm that moved."""

    def __init__(self, segments):
        self.by_key = {seg.key: seg for seg in segments}

    def from_local(self, key, along, perp):
        seg = self.by_key.get(key)
        if seg is None or seg.length < 1.0:
            return None
        s = float(np.clip(along, 0.0, 1.0))
        n = len(seg.hw_pos)
        i = s * (n - 1)
        i0 = int(np.floor(i))
        i1 = min(n - 1, i0 + 1)
        t = i - i0

        def mix(arr):
            return float(arr[i0] * (1.0 - t) + arr[i1] * t)

        if perp >= 0.0:
            hw = mix(seg.hw_pos)
            vis = mix(seg.visual_pos)
            direction = seg.perp
            mag = float(perp) * (vis / hw if hw > 1.0 else 1.0)
        else:
            hw = mix(seg.hw_neg)
            vis = mix(seg.visual_neg)
            direction = -seg.perp
            mag = float(-perp) * (vis / hw if hw > 1.0 else 1.0)
        return seg.proximal + seg.axis * (s * seg.length) + direction * mag

    def to_local(self, x, y):
        point = np.array([x, y], np.float64)
        best = None
        best_d = 1e9
        for key, seg in self.by_key.items():
            if seg.length < 1.0:
                continue
            rel = point - seg.proximal
            along = float(np.dot(rel, seg.axis))
            if along < -4.0 or along > seg.length + 4.0:
                continue
            perp_img = float(np.dot(rel, seg.perp))
            s = float(np.clip(along / seg.length, 0.0, 1.0))
            n = len(seg.hw_pos)
            i = s * (n - 1)
            i0 = int(np.floor(i))
            i1 = min(n - 1, i0 + 1)
            t = i - i0
            if perp_img >= 0.0:
                hw = float(seg.hw_pos[i0] * (1 - t) + seg.hw_pos[i1] * t)
                vis = float(seg.visual_pos[i0] * (1 - t) + seg.visual_pos[i1] * t)
                perp = perp_img * (hw / vis if vis > 1.0 else 1.0)
            else:
                hw = float(seg.hw_neg[i0] * (1 - t) + seg.hw_neg[i1] * t)
                vis = float(seg.visual_neg[i0] * (1 - t) + seg.visual_neg[i1] * t)
                perp = perp_img * (hw / vis if vis > 1.0 else 1.0)
            dist = abs(perp_img)
            if dist < best_d and dist <= max(hw, 4.0) + 6.0:
                best = (key, s, perp)
                best_d = dist
        return best


class LimbEngine:
    def __init__(self):
        self.tracker = BodyTracker()
        self.gains = {}
        self.reasons = []
        self.debug_view = None
        self.preview = None
        self.space = None
        self.skin_ref = None
        self.last_ms = 0.0
        self.status = ""

    def close(self):
        self.tracker.close()

    def set_skin_ref(self, frame, x, y):
        h, w = frame.shape[:2]
        xi, yi = int(np.clip(x, 1, w - 2)), int(np.clip(y, 1, h - 2))
        patch = frame[yi - 1:yi + 2, xi - 1:xi + 2]
        if patch.size == 0:
            self.status = "SKIN_REFERENCE_UNSET"
            return False
        self.skin_ref = patch.reshape(-1, 3).mean(axis=0).astype(np.float32)
        self.status = "skin reference set"
        return True

    def apply(self, frame, settings, plate=None, void_settings=None, tracks=None, raw=None):
        """Return ``frame`` itself when nothing is drawn on top of it."""
        t0 = time.perf_counter()
        settings = _clamped(settings)
        self.geometry_active = False
        self.photometric_active = False
        if not settings.enabled:
            self.reasons = []
            self.debug_view = None
            self.preview = None
            self.space = None
            self.status = ""
            self.last_ms = 0.0
            return frame
        if not settings.photo_active() and not settings.geom_active():
            self.reasons = []
            self.debug_view = None
            self.preview = None
            self.space = None
            self.status = ""
            self.last_ms = (time.perf_counter() - t0) * 1000.0
            return frame

        source = raw if raw is not None else frame
        if tracks is None:
            state = self.tracker.update(source, settings)
        else:
            state = tracks
        segments = [
            seg for seg in state.segments
            if _side_on(seg, settings) and _region_on(seg, settings)
        ]
        self.reasons = []
        if not segments:
            self.reasons.append("LOW_POSE_CONFIDENCE")
            self.space = LimbSpace([])
            self._finish(settings, state, t0, frame, None, None)
            return frame

        foreground = state.foreground
        if foreground is not None and foreground.shape != frame.shape[:2]:
            foreground = None
        photo_img = None
        if settings.photo_active():
            photo_img, photo_reasons = _photometric(frame, segments, settings, self.skin_ref, foreground)
            self.reasons.extend(photo_reasons)
        self.photometric_active = photo_img is not None

        geom_img = None
        geom_base = photo_img if photo_img is not None else frame
        preview_geom = None
        if settings.geom_active():
            blocked = _geometry_block(plate, void_settings, settings, foreground)
            if blocked:
                self.reasons.append(blocked)
            else:
                geom_img, geom_reasons = _sculpt(
                    geom_base, segments, settings, plate, void_settings, self.gains,
                    source, foreground, state.segments + getattr(state, "occluders", []),
                )
                self.reasons.extend(geom_reasons)
                self.geometry_active = geom_img is not None
                if settings.compare == "geometry" and photo_img is not None and self.geometry_active:
                    contours = [(seg.visual_neg, seg.visual_pos) for seg in segments]
                    preview_geom, _ = _sculpt(
                        frame, segments, settings, plate, void_settings, dict(self.gains),
                        source, foreground, state.segments + getattr(state, "occluders", []),
                    )
                    for seg, (negative, positive) in zip(segments, contours):
                        seg.visual_neg, seg.visual_pos = negative, positive

        self.space = LimbSpace(segments)
        out = geom_img if geom_img is not None else photo_img
        shown = (preview_geom if photo_img is not None else geom_img) if settings.compare == "geometry" else out
        self._finish(settings, state, t0, frame, photo_img, shown)
        return frame if out is None else out

    def _finish(self, settings, state, t0, before, photo, shown):
        self.last_ms = (time.perf_counter() - t0) * 1000.0
        self.status = self.reasons[0] if self.reasons else "ok"
        if not settings.debug and settings.compare == "off":
            self.debug_view = None
            self.preview = None
            return
        view = {
            "reasons": list(self.reasons),
            "latency_ms": self.last_ms,
            "pose_source": getattr(state, "pose_source", ""),
            "pose_confidence": getattr(state, "pose_confidence", 0.0),
            "geometry": self.geometry_active,
            "photometric": self.photometric_active,
            "segments": [_seg_brief(seg) for seg in state.segments],
        }
        self.debug_view = view if settings.debug or settings.compare != "off" else None
        if settings.compare == "off":
            self.preview = None
            return
        self.preview = {
            "mode": settings.compare,
            "before": before,
            "photo": photo if photo is not None else before,
            "after": shown if shown is not None else before,
        }


def _side_on(seg, settings):
    if seg.side == "left":
        return settings.left_arm
    if seg.side == "right":
        return settings.right_arm
    return True


def _region_on(seg, settings):
    return {
        "upper": settings.upper_arm,
        "forearm": settings.forearm,
        "wrist": settings.wrist,
        "shoulder": settings.shoulder,
    }.get(seg.name, False)


def _base_thin(seg, settings):
    if seg.name == "upper":
        return settings.upper_arm_thin
    if seg.name == "forearm":
        return settings.forearm_thin
    if seg.name == "wrist":
        return settings.wrist_thin
    if seg.name == "shoulder":
        return settings.shoulder_narrow
    return 0.0


def _clamped(settings):
    """Clamp a copy so a live edit cannot exceed the contract. The saved
    values on the option are not rewritten."""
    s = LimbSettings(**{k: getattr(settings, k) for k in LimbSettings.__dataclass_fields__})
    for name, limit in ARM_THIN_LIMITS.items():
        setattr(s, name, float(np.clip(getattr(s, name), 0.0, limit)))
    s.shoulder_narrow = float(np.clip(s.shoulder_narrow, 0.0, 0.15))
    for name in (
        "muscle_contour_reduce", "contour_smooth", "vein_reduce", "hair_reduce",
        "muscle_shadow_reduce", "muscle_highlight_reduce", "texture_preserve",
        "skin_color_match", "tracking_confidence", "temporal_stability",
        "motion_attenuation", "background_confidence",
    ):
        setattr(s, name, float(np.clip(getattr(s, name), 0.0, 1.0)))
    if s.background_mode not in ("off", "clean_plate", "adaptive_plate", "local_inpaint", "virtual_background", "auto"):
        s.background_mode = "auto"
    if s.compare not in ("off", "split", "geometry", "photo", "plate"):
        s.compare = "off"
    return s


def _gain(store, key, desired, stability):
    prev = float(store.get(key, 0.0))
    stab = float(np.clip(stability, 0.0, 0.98))
    value = stab * prev + (1.0 - stab) * float(desired)
    store[key] = value
    return value


def _photometric(frame, segments, settings, skin_ref, foreground):
    reasons = []
    if settings.skin_color_match > 1e-6 and skin_ref is None:
        reasons.append("SKIN_REFERENCE_UNSET")
    out = None
    for seg in segments:
        if seg.occluded or seg.confidence < settings.tracking_confidence:
            continue
        if float(np.max(seg.hw_neg + seg.hw_pos)) < 4.0:
            continue
        src = out if out is not None else frame
        patch, wrote = _photo_segment(src, seg, settings, skin_ref, foreground)
        if not wrote or patch is None:
            continue
        if out is None:
            out = frame.copy()
        y0, y1, x0, x1, roi = patch
        out[y0:y1, x0:x1] = roi
    return out, reasons


def _photo_segment(image, seg, settings, skin_ref, foreground):
    """Return ``((y0,y1,x0,x1,roi), wrote)``. Does not write ``image``."""
    y0, y1, x0, x1, along, perp_c, inside = _roi(image.shape, seg)
    if y1 - y0 < 2 or x1 - x0 < 2:
        return None, False
    hn, hp, gate = _lerp_stations(
        along, seg.length, seg.hw_neg, seg.hw_pos, _station_gate(seg, settings).astype(np.float32),
    )
    edge_distance = np.minimum(perp_c + hn, hp - perp_c)
    corridor = inside & (edge_distance >= 0.0) & (gate > 0.02)
    if foreground is not None:
        corridor &= foreground[y0:y1, x0:x1] > 0.5
    if int(corridor.sum()) < 40:
        return None, False
    roi = image[y0:y1, x0:x1]
    skin = _skin(roi, corridor) if settings.clothing_protect else corridor
    if np.count_nonzero(skin) < 30:
        return None, False
    lab = cv2.cvtColor(roi, cv2.COLOR_BGR2LAB).astype(np.float32)
    L = lab[:, :, 0]
    # Blackhat on the raw crop treats the darker room as a feature. Fill
    # non-skin with the local skin lightness first.
    L_work = L.copy()
    L_work[~skin] = np.median(L[skin])
    width = float(np.median((hn + hp)[corridor]))
    sig_mid = max(1.6, 0.14 * width)
    mid = _shade_blur(L_work, sig_mid)
    high = L_work - mid
    # Muscle shading lives in the mid band. Vein-like and hair-like ridges
    # live in the fine residual, so texture preservation must not add them back.
    band_delta = np.zeros_like(L)
    if settings.muscle_shadow_reduce > 0.0 or settings.muscle_highlight_reduce > 0.0:
        low = _shade_blur(L_work, max(4.0, 0.50 * width))
        band = mid - low
        band_delta -= np.minimum(band, 0.0) * np.float32(settings.muscle_shadow_reduce)
        band_delta -= np.maximum(band, 0.0) * np.float32(settings.muscle_highlight_reduce)
    k_len = max(5, int(round(0.22 * max(width, 8.0))) | 1)
    thin_dark = _thin_ridges(L_work, k_len)
    wide = _wide_dark(L_work)
    med_b = float(np.median(lab[:, :, 2][skin]))
    blue = np.clip(med_b - lab[:, :, 2], 0.0, None)
    vein = thin_dark * (0.65 + 0.35 * np.clip(blue / 8.0, 0.0, 1.0))
    hair = cv2.morphologyEx(L_work, cv2.MORPH_BLACKHAT, cv2.getStructuringElement(cv2.MORPH_ELLIPSE, (3, 3)))
    hair = np.clip(hair - thin_dark, 0.0, None)
    detail_cut = vein * np.float32(0.85 * settings.vein_reduce)
    detail_cut += np.clip(hair - 3.0, 0.0, 10.0) * np.float32(0.75 * settings.hair_reduce)
    if settings.tattoo_protect:
        # A wide dark patch is not a vein. Shading reduction still runs there,
        # because a muscle shadow is wide by nature.
        blob = cv2.morphologyEx(
            (wide > 8.0).astype(np.uint8), cv2.MORPH_OPEN,
            cv2.getStructuringElement(cv2.MORPH_ELLIPSE, (7, 7)),
        )
        detail_cut *= (blob == 0).astype(np.float32)
        # Dark detail from a color spike is ink rather than shadow.
        med_a = float(np.median(lab[:, :, 1][skin]))
        chroma = np.hypot(lab[:, :, 1] - med_a, lab[:, :, 2] - med_b)
        ink = (chroma - cv2.GaussianBlur(chroma, (0, 0), 6.0)) > 12.0
        skin = skin & ~ink
    weight = gate * _ss(edge_distance / max(3.0, 0.12 * width)) * skin
    band_delta[~skin] = 0
    detail_cut[~skin] = 0
    peak = float(max(np.max(np.abs(band_delta)), np.max(detail_cut))) if band_delta.size else 0.0
    if peak > _PHOTO_BUDGET:
        scale = _PHOTO_BUDGET / peak
        band_delta *= scale
        detail_cut *= scale
        peak = _PHOTO_BUDGET
    texture = float(settings.texture_preserve)
    # detail_cut is positive on a dark ridge. Adding it lifts that ridge.
    texture_delta = cv2.GaussianBlur(high, (0, 0), 1.0) - high
    out_L = L + band_delta + texture * detail_cut + (1.0 - texture) * texture_delta
    lab[:, :, 0] = np.clip(out_L, 0, 255)
    if settings.skin_color_match > 1e-6 and skin_ref is not None:
        ref = cv2.cvtColor(np.uint8([[skin_ref]]), cv2.COLOR_BGR2LAB).astype(np.float32)[0, 0]
        amount = np.float32(settings.skin_color_match)
        lab[:, :, 1] += (ref[1] - lab[:, :, 1]) * amount * np.float32(0.65)
        lab[:, :, 2] += (ref[2] - lab[:, :, 2]) * amount * np.float32(0.65)
        peak = max(peak, float(settings.skin_color_match) * 4.0)
    if peak < 0.35 and settings.skin_color_match <= 1e-6:
        return None, False
    converted = cv2.cvtColor(np.clip(lab, 0, 255).astype(np.uint8), cv2.COLOR_LAB2BGR)
    blended = roi.copy()
    write = weight > 0.02
    original = roi[write].astype(np.float32)
    blended[write] = np.rint(original + weight[write, None] * (converted[write] - original)).astype(np.uint8)
    return (y0, y1, x0, x1, blended), True


def _shade_blur(lightness, sigma):
    """Evaluate wide Gaussian shading bands on a smaller grid."""
    factor = min(4, int(sigma / 5.0))
    if factor < 2:
        return cv2.GaussianBlur(lightness, (0, 0), sigma)
    height, width = lightness.shape
    small = cv2.resize(lightness, (max(1, round(width / factor)), max(1, round(height / factor))),
                       interpolation=cv2.INTER_AREA)
    scale_x = small.shape[1] / width
    scale_y = small.shape[0] / height
    # Area downsampling and linear reconstruction contribute their own blur.
    sigma_x = np.sqrt(max(1.0, (sigma * scale_x) ** 2 - 0.25))
    sigma_y = np.sqrt(max(1.0, (sigma * scale_y) ** 2 - 0.25))
    blurred = cv2.GaussianBlur(small, (0, 0), sigma_x, sigmaY=sigma_y)
    return cv2.resize(blurred, (width, height), interpolation=cv2.INTER_LINEAR)


def _neighbor_band(core, vacated):
    """Kept pixels that touch the vacated band. Avoids cv2.dilate, which was
    hundreds of milliseconds on these masks under this OpenCV build."""
    band = np.zeros(core.shape, np.bool_)
    band[1:, :] |= core[:-1, :]
    band[:-1, :] |= core[1:, :]
    band[:, 1:] |= core[:, :-1]
    band[:, :-1] |= core[:, 1:]
    return band & vacated


def _thin_ridges(L, k_len):
    """Dark ridges a few pixels wide. Wider blotches are left for the shading pass."""
    horiz = cv2.getStructuringElement(cv2.MORPH_RECT, (k_len, 1))
    vert = cv2.getStructuringElement(cv2.MORPH_RECT, (1, k_len))
    black = np.maximum(
        cv2.morphologyEx(L, cv2.MORPH_BLACKHAT, horiz),
        cv2.morphologyEx(L, cv2.MORPH_BLACKHAT, vert),
    )
    support = (black > 5.0).astype(np.uint8)
    # Opening removes a line and keeps a blob. What opening deletes is the ridge.
    opened = cv2.morphologyEx(support, cv2.MORPH_OPEN, cv2.getStructuringElement(cv2.MORPH_ELLIPSE, (5, 5)))
    thin = support & (opened == 0)
    return black * thin.astype(np.float32)


def _wide_dark(L):
    """Broad dark patches, used to protect tattoos and moles from ridge removal."""
    kernel = cv2.getStructuringElement(cv2.MORPH_ELLIPSE, (9, 9))
    return cv2.morphologyEx(L, cv2.MORPH_BLACKHAT, kernel)


def _skin(roi, corridor):
    ycrcb = cv2.cvtColor(roi, cv2.COLOR_BGR2YCrCb)
    cr = ycrcb[:, :, 1]
    cb = ycrcb[:, :, 2]
    return (cr > 133) & (cr < 173) & (cb > 77) & (cb < 127) & corridor


def _geometry_block(plate, void_settings, settings, foreground):
    if not settings.background_protect:
        return "BACKGROUND_RECONSTRUCTION_UNSAFE"
    if plate is None or void_settings is None or not void_settings.enabled or void_settings.mode == "off":
        return "BACKGROUND_PLATE_UNAVAILABLE"
    if plate.calibrating:
        return "BACKGROUND_PLATE_CALIBRATING"
    if plate.status == "stale":
        return "BACKGROUND_PLATE_STALE"
    mode = void_settings.mode if settings.background_mode == "auto" else settings.background_mode
    if mode == "off" or (mode in ("clean_plate", "adaptive_plate") and plate.color is None):
        return "BACKGROUND_PLATE_UNAVAILABLE"
    if foreground is None:
        return "LOW_POSE_CONFIDENCE"
    return ""


def _sculpt(image, segments, settings, plate, void_settings, gains, raw, foreground, tracked=None):
    reasons = []
    ordered = sorted(segments, key=lambda s: _ORDER.get(s.name, 9))
    out = None
    seen = set()
    mode = void_settings.mode if settings.background_mode == "auto" else settings.background_mode
    chains = {}
    if mode in ("clean_plate", "adaptive_plate", "auto") and plate.color is not None:
        for side in ("left", "right"):
            arm = [s for s in ordered if s.side == side and s.name != "shoulder"]
            active = {_ORDER[s.name] for s in arm if _base_thin(s, settings) > 0}
            if any(index + 1 in active for index in active):
                chains[side] = []
    for seg in ordered:
        seen.add(seg.key)
        if seg.name == "shoulder":
            reasons.append("SHOULDER_EXPERIMENTAL")
        chained = seg.side in chains and seg.name != "shoulder" and (
            _base_thin(seg, settings) > 0 or settings.muscle_contour_reduce > 0
        )
        visible_crop = chained and seg.reason == "LIMB_OUT_OF_FRAME" and seg.length >= 8 and seg.stations.size > 1
        weak_crop = False
        if (chained and seg.cropped_wrist_hint and 0.2 <= seg.confidence < settings.tracking_confidence
                and seg.motion <= 0.35 * seg.tracking_length):
            _, (neg, pos) = _live_edges(raw, plate, seg)
            weak_crop = np.mean(neg & pos) >= 0.5
        if not weak_crop and ((seg.occluded and not visible_crop) or seg.confidence < settings.tracking_confidence):
            reasons.append(seg.reason or "LOW_POSE_CONFIDENCE")
            _hold_visual(seg)
            _gain(gains, seg.key, 0.0, settings.temporal_stability)
            continue
        thin = _base_thin(seg, settings)
        desired = 1.0
        if settings.motion_adaptive and seg.motion > 0.35 * seg.tracking_length:
            reasons.append("RAPID_LIMB_MOTION")
            _hold_visual(seg)
            _gain(gains, seg.key, 0.0, settings.temporal_stability)
            continue
        elif settings.motion_adaptive and seg.motion > 0.12 * seg.tracking_length:
            desired = 1.0 - float(settings.motion_attenuation)
            reasons.append("RAPID_LIMB_MOTION")
        gain = _gain(gains, seg.key, desired, settings.temporal_stability)
        thin *= min(gain, desired)
        if thin <= 1e-4 and settings.muscle_contour_reduce <= 1e-4:
            _hold_visual(seg)
            continue
        if chained:
            _hold_visual(seg)
            chains[seg.side].append((seg, thin))
            continue
        patch, reason = _render_segment(image, seg, thin, settings, plate, void_settings, raw, foreground)
        if reason:
            reasons.append(reason)
        if patch is None:
            _hold_visual(seg)
            continue
        if out is None:
            out = image.copy()
        y0, y1, x0, x1, roi, written = patch
        np.copyto(out[y0:y1, x0:x1], roi, where=written[..., None])
    for chain in chains.values():
        if not chain:
            continue
        patch, reason = _render_arm(image, raw, foreground, chain, settings, plate, void_settings,
                                    segments if tracked is None else tracked)
        if reason:
            reasons.append(reason)
        if patch is not None:
            if out is None:
                out = image.copy()
            y0, y1, x0, x1, roi, written = patch
            cv2.copyTo(roi, written.astype(np.uint8), out[y0:y1, x0:x1])
    # Decay segments that disappeared this frame.
    for key in list(gains):
        if key not in seen:
            gains[key] *= float(np.clip(settings.temporal_stability, 0.0, 0.98))
    return out, reasons


def _hold_visual(seg):
    seg.visual_neg = seg.hw_neg.copy()
    seg.visual_pos = seg.hw_pos.copy()


def _sleeve_mask(raw, fill, confidence, coarse=False):
    """Only room-colored pixels connected to the crop boundary can reveal the plate."""
    matched = cv2.inRange(cv2.absdiff(raw, fill), (0, 0, 0), (22, 22, 22))
    matched[confidence < 0.75] = 0
    if coarse:
        matched = cv2.morphologyEx(matched, cv2.MORPH_OPEN, np.ones((3, 3), np.uint8))
    surrounded = cv2.copyMakeBorder(matched, 1, 1, 1, 1, cv2.BORDER_CONSTANT, value=255)
    cv2.floodFill(surrounded, None, (0, 0), 128)
    return cv2.compare(surrounded[1:-1, 1:-1], 128, cv2.CMP_NE)


def _arm_width_field(seg, thin, raw, settings, names, distance, x, y, x0, y0, stride):
    dx, dy = x - float(seg.proximal[0]), y - float(seg.proximal[1])
    ux, uy = map(float, seg.axis)
    along = dx * ux + dy * uy
    t = np.clip(along, 0, seg.length)
    radial = cv2.magnitude(dx - t * ux, dy - t * uy)
    centers = seg.proximal + seg.stations[:, None] * seg.axis
    cx, cy = np.rint((centers - [x0, y0]) / stride).astype(int).T
    widths = distance[cy.clip(0, distance.shape[0]-1), cx.clip(0, distance.shape[1]-1)]
    limit = np.maximum(seg.hw_neg, seg.hw_pos).astype(np.float32)
    widths = np.minimum(widths, limit * 1.35 + 5)
    widths = cv2.GaussianBlur(widths[None, :], (5, 1), 1).ravel()
    # Each slider controls its own bone. Neighboring bones share a rounded end
    # at an internal joint, so both the outer and inner elbow stay connected.
    reach = np.interp(t, seg.stations, np.maximum(widths, limit)).astype(np.float32)
    weight = np.clip((reach * 1.35 + 9 - radial) / 8, 0, 1)
    fade = 0.18 if settings.joint_protect else 0.08
    if not seg.clipped_start and (seg.name == "upper" or
            (seg.name == "forearm" and "upper" not in names) or
            (seg.name == "wrist" and "forearm" not in names)):
        weight *= np.clip(along / max(8, seg.length * fade), 0, 1)
    if not seg.clipped_end and (seg.name == "wrist" or
            (seg.name == "forearm" and "wrist" not in names) or
            (seg.name == "upper" and "forearm" not in names)):
        weight *= np.clip((seg.length - along) / max(8, seg.length * fade), 0, 1)
    reductions = widths * thin + np.maximum(0, widths - _muscle(widths, 1, settings))
    if seg.name == "wrist" and settings.hand_protect:
        targets = widths - reductions
        _suppress_watch(raw, seg, targets, targets, widths, widths)
        reductions = widths - targets
    cut = np.interp(t, seg.stations, np.minimum(reductions, widths * 0.3)).astype(np.float32)
    return weight * cut


def _render_arm(image, raw, foreground, chain, settings, plate, void_settings, segments):
    """Contract one observed silhouette. Bone sliders define a continuous width field."""
    h, w = raw.shape[:2]
    if plate.color.shape != raw.shape or plate.conf is None or plate.conf.shape != (h, w):
        return None, "BACKGROUND_PLATE_STALE"
    if not any(np.any(seg.open_neg | seg.open_pos) for seg, _ in chain):
        return None, "FOREGROUND_OVERLAP"
    points = np.vstack([(seg.proximal, seg.distal) for seg, _ in chain])
    coarse_radius = max(max(seg.hw_neg.max(), seg.hw_pos.max()) for seg, _ in chain)
    pad = int(1.55 * coarse_radius + 24)
    x0, y0 = np.maximum(0, np.floor(points.min(axis=0)).astype(int) - pad)
    x1, y1 = np.minimum((w, h), np.ceil(points.max(axis=0)).astype(int) + pad + 1)
    # Anchor the analysis grid to the camera. Moving the wrist must not shift
    # the sample phase of the upper sleeve or switch its spatial resolution.
    stride = 1 + int(max(h, w) >= 360)
    if max(h, w) >= 896:
        stride = 4
    x0 -= x0 % stride
    y0 -= y0 % stride
    crop = image[y0:y1, x0:x1]
    sample = np.s_[y0:y1:stride, x0:x1:stride]
    silhouette = _sleeve_mask(raw[sample], cv2.convertScaleAbs(plate.color[sample]),
                              plate.conf[sample], coarse=True)
    exterior = cv2.bitwise_not(silhouette)
    if not cv2.countNonZero(exterior):
        return None, "LIMB_EDGE_UNVERIFIED"
    distance = cv2.distanceTransform(silhouette, cv2.DIST_L2, 5) * stride
    sy, sx = np.ogrid[:distance.shape[0], :distance.shape[1]]
    x = (x0 + sx * stride).astype(np.float32)
    y = (y0 + sy * stride).astype(np.float32)
    shrink = np.zeros_like(distance)
    names = {seg.name for seg, _ in chain}
    support = cv2.dilate((foreground[sample] > 0.4).astype(np.uint8),
                         np.ones((2 * (8 // stride) + 1,) * 2, np.uint8)).astype(bool)
    # A crossing is ambiguous in a monocular foreground silhouette.
    for other in segments:
        if other.side == chain[0][0].side or other.stations.size < 2:
            continue
        dx, dy = x - float(other.proximal[0]), y - float(other.proximal[1])
        t = np.clip(dx * float(other.axis[0]) + dy * float(other.axis[1]), 0, other.length)
        radius = float(max(np.median(other.hw_neg), np.median(other.hw_pos)))
        support &= (dx - t * float(other.axis[0])) ** 2 + (dy - t * float(other.axis[1])) ** 2 > (radius + 3) ** 2
    for seg, thin in chain:
        cut = _arm_width_field(seg, thin, raw, settings, names, distance, x, y, x0, y0, stride)
        np.maximum(shrink, cut, out=shrink)
    if settings.hand_protect:
        for seg in segments:
            if seg.hand is not None:
                center, radius = seg.hand
                support &= (x - float(center[0]))**2 + (y - float(center[1]))**2 > (radius + stride)**2
    shrink *= support
    # Distance and inward normals describe the live boundary, including bends.
    distance -= cv2.distanceTransform(exterior, cv2.DIST_L2, 5) * stride
    if not np.any((shrink > 0.6) & (distance > 0) & (distance <= shrink + stride)):
        return None, "LIMB_EDGE_UNVERIFIED"
    smooth = cv2.GaussianBlur(distance, (5, 5), 1)
    gx = cv2.Sobel(smooth, cv2.CV_32F, 1, 0, ksize=3, scale=1/(8*stride))
    gy = cv2.Sobel(smooth, cv2.CV_32F, 0, 1, ksize=3, scale=1/(8*stride))
    offset = shrink * np.clip(1 - np.maximum(distance - shrink, 0) / np.maximum(3 * shrink, 5), 0, 1)
    # Outside the observed outline the map is only needed for interpolation.
    offset[distance < -2 * stride] = 0
    local_x, local_y, local_w, local_h = cv2.boundingRect((offset > .1).astype(np.uint8))
    padding = int(np.ceil(float(shrink.max()))) + 2 * stride
    left, top = max(0, local_x * stride - padding), max(0, local_y * stride - padding)
    right = min(crop.shape[1], (local_x + local_w) * stride + padding)
    bottom = min(crop.shape[0], (local_y + local_h) * stride + padding)
    # Align the upsampled grid with camera pixels even when the ROI is clipped.
    left -= left % stride
    top -= top % stride
    small = np.s_[top//stride:(bottom+stride-1)//stride, left//stride:(right+stride-1)//stride]
    x0, y0, x1, y1 = x0 + left, y0 + top, x0 + right, y0 + bottom
    region = np.s_[y0:y1, x0:x1]
    crop = image[region]
    size = (x1 - x0, y1 - y0)
    field = cv2.merge(((gx * offset)[small], (gy * offset)[small]))
    if stride > 1:
        # Linear sampling anchored at the coarse pixel centers, not cell corners.
        transform = np.float32([[stride, 0, 0], [0, stride, 0]])
        field = cv2.warpAffine(field, transform, size, flags=cv2.INTER_LINEAR,
                               borderMode=cv2.BORDER_REPLICATE)
    ox, oy = cv2.split(field)
    vy, vx = np.ogrid[:size[1], :size[0]]
    mapx, mapy = vx.astype(np.float32) - ox, vy.astype(np.float32) - oy
    # A registered plate supplies the pixels uncovered by the warp. Compose
    # with the *warped* sleeve alpha so folds, cuff and anti-aliased edges
    # travel with the texture, independent of coarse field resolution.
    mode = void_settings.mode if settings.background_mode == "auto" else settings.background_mode
    if mode == "clean_plate" and plate.kind == "adaptive":
        return None, "BACKGROUND_PLATE_UNAVAILABLE"
    fill = cv2.convertScaleAbs(plate.color[region])
    live = _sleeve_mask(raw[region], fill, plate.conf[region])
    changed = (live != 0) & ((np.abs(ox) + np.abs(oy)) > .1)
    changed &= plate.conf[region] >= max(settings.background_confidence, void_settings.reconstruction_confidence)
    if not np.any(changed):
        return None, "BACKGROUND_RECONSTRUCTION_UNSAFE"
    alpha = cv2.remap(live, mapx, mapy, cv2.INTER_LINEAR, borderMode=cv2.BORDER_REPLICATE)
    # Premultiply before resampling, so the old room color cannot leak into cloth.
    source = cv2.bitwise_and(crop, crop, mask=live)
    warped = cv2.remap(source, mapx, mapy, cv2.INTER_LINEAR, borderMode=cv2.BORDER_REPLICATE)
    background_weight = (255 - alpha).astype(np.float32) * (1.0/255)
    roi = cv2.add(warped, cv2.multiply(fill, cv2.merge((background_weight,) * 3), dtype=cv2.CV_8U))
    # Report the displacement where each tracked edge actually met the live outline.
    for seg, _ in chain:
        centers = seg.proximal + seg.stations[:, None] * seg.axis
        for sign, original, visual in ((-1, seg.hw_neg, seg.visual_neg), (1, seg.hw_pos, seg.visual_pos)):
            edge = centers + sign * original[:, None] * seg.perp
            ix, iy = np.rint(edge - [x0, y0]).astype(int).T
            inside = (ix >= 0) & (ix < size[0]) & (iy >= 0) & (iy < size[1])
            ix, iy = ix.clip(0, size[0]-1), iy.clip(0, size[1]-1)
            cy = np.minimum((iy + top) // stride, distance.shape[0] - 1)
            cx = np.minimum((ix + left) // stride, distance.shape[1] - 1)
            verified = inside & (np.abs(distance[cy, cx]) < np.maximum(5, original * .3))
            verified &= plate.conf[region][iy, ix] >= settings.background_confidence
            visual[:] = np.maximum(0, original - shrink[cy, cx] * verified)
    return (y0, y1, x0, x1, roi, changed), ""


def _render_segment(image, seg, thin, settings, plate, void_settings, raw, foreground):
    if seg.hw_neg.size < 2 or seg.length < 8.0:
        return None, seg.reason or "LIMB_OCCLUDED"
    hw_n, hw_p = seg.hw_neg, seg.hw_pos
    mode = void_settings.mode if settings.background_mode == "auto" else settings.background_mode
    open_neg, open_pos = seg.open_neg, seg.open_pos
    reason = ""
    use_plate_edges = mode in ("clean_plate", "adaptive_plate", "auto") and plate.color is not None
    if use_plate_edges:
        (hw_n, hw_p), (open_neg, open_pos) = _live_edges(raw, plate, seg)
        if np.any((seg.open_neg & ~open_neg)[1:-1] | (seg.open_pos & ~open_pos)[1:-1]):
            reason = "LIMB_EDGE_UNVERIFIED"
    if not np.any(open_neg | open_pos):
        return None, reason or "FOREGROUND_OVERLAP"
    gate = _station_gate(seg, settings)
    base_n = np.minimum(_muscle(hw_n, gate, settings), hw_n)
    base_p = np.minimum(_muscle(hw_p, gate, settings), hw_p)
    gate_n = gate * _edge_gate(open_neg) if use_plate_edges else gate * open_neg
    gate_p = gate * _edge_gate(open_pos) if use_plate_edges else gate * open_pos
    target_n = hw_n - gate_n * (hw_n - base_n + base_n * thin)
    target_p = hw_p - gate_p * (hw_p - base_p + base_p * thin)
    target_n = np.minimum(np.maximum(target_n, 0.0), hw_n)
    target_p = np.minimum(np.maximum(target_p, 0.0), hw_p)
    if seg.name == "wrist" and settings.hand_protect:
        _suppress_watch(image, seg, target_n, target_p, hw_n, hw_p)
    shift = (hw_n - target_n) + (hw_p - target_p)
    cap = 0.30 * np.maximum(hw_n + hw_p, 1.0)
    over = shift > cap + 0.5
    if np.any(over):
        reason = "DEFORMATION_BUDGET_EXCEEDED"
        scale = np.ones_like(shift)
        scale[over] = cap[over] / np.maximum(shift[over], 1e-3)
        target_n = hw_n - (hw_n - target_n) * scale
        target_p = hw_p - (hw_p - target_p) * scale
    if float(np.max(shift)) < 0.6:
        if settings.joint_protect:
            return None, reason or "JOINT_PROTECTION_ACTIVE"
        return None, reason

    y0, y1, x0, x1, along, perp_c, inside = _roi(
        image.shape, seg, pad=_CONTOUR_MARGIN + 5.0 if use_plate_edges else 4.0,
        widths=(hw_n, hw_p),
    )
    if y1 <= y0 or x1 <= x0:
        return None, "LIMB_OUT_OF_FRAME"
    hn, hp, tn, tp = _lerp_stations(along, seg.length, hw_n, hw_p, target_n, target_p)
    old = inside & (perp_c >= -hn) & (perp_c <= hp)
    new = inside & (perp_c >= -tn) & (perp_c <= tp)
    vacated = old & ~new
    occupied = foreground[y0:y1, x0:x1] > 0.5
    if use_plate_edges:
        # The coarse pose mask can miss dark fabric or include nearby room
        # pixels. Use live evidence within the confirmed outline only.
        roi_slice = np.s_[y0:y1, x0:x1]
        live = raw[roi_slice]
        baseline = plate.color[roi_slice].astype(np.uint8)
        difference = cv2.absdiff(live, baseline)
        delta = np.maximum(np.maximum(difference[:, :, 0], difference[:, :, 1]), difference[:, :, 2])
        plate_confident = plate.conf[roi_slice] >= 0.75
        neg = perp_c < 0
        outer = np.where(neg, hn, hp)
        inner = np.where(neg, tn, tp)
        supported = outer - inner > 0.1
        differs = delta >= 24
        occupied = np.where(old & supported & plate_confident, differs, occupied)
        radius = np.abs(perp_c)
        # The sampled outline may land a few pixels inside the live sleeve.
        # Rejoin that narrow fringe to the exterior, only where both outer
        # probes still see the calibrated room on the current frame.
        cut = inside & supported & (radius > inner) & (radius <= outer + _CONTOUR_MARGIN) & differs
        vacated = _exterior_band(cut, plate_confident & (delta <= 22), perp_c, outer, seg.perp)
    else:
        vacated &= occupied
    new &= occupied
    protected = _hand_mask(seg, x0, y0, x1, y1, settings)
    if protected is not None:
        vacated &= ~protected
        new &= ~protected
        if protected.any() and not reason:
            reason = "HAND_PROTECTION_ACTIVE"
    if not np.any(vacated):
        return None, reason
    bounds = (y0, y1, x0, x1)
    fill, conf, _mode, plate_reason = plate.reconstruct(
        raw, vacated, void_settings, prefer=settings.background_mode, bounds=bounds,
    )
    if plate_reason:
        return None, plate_reason
    fill_confidence = conf[vacated]
    if float(fill_confidence.mean()) < settings.background_confidence or float(fill_confidence.min()) < 0.35:
        return None, "BACKGROUND_RECONSTRUCTION_UNSAFE"

    yy, xx = np.ogrid[y0:y1, x0:x1]
    neg = perp_c < 0
    scale = np.where(neg, hn / np.maximum(tn, 1.0), hp / np.maximum(tp, 1.0)).astype(np.float32)
    use = new & np.where(neg, hn - tn > 0.1, hp - tp > 0.1)
    src_perp = np.where(use, perp_c * scale, perp_c)
    src_perp = np.where(use & neg, np.clip(src_perp, -hn, 0), src_perp)
    src_perp = np.where(use & ~neg, np.clip(src_perp, 0, hp), src_perp)
    src_x = seg.proximal[0] + seg.axis[0] * along + seg.perp[0] * src_perp
    src_y = seg.proximal[1] + seg.axis[1] * along + seg.perp[1] * src_perp
    mapx = np.where(use, src_x - x0, xx - x0).astype(np.float32)
    mapy = np.where(use, src_y - y0, yy - y0).astype(np.float32)
    # Every resampled pixel needs foreground at the source as well as at
    # the destination. Edge interpolation alone can pull in the room.
    sampled = cv2.remap(occupied.astype(np.uint8) * 255, mapx, mapy, cv2.INTER_LINEAR)
    use &= sampled >= 225
    crop = image[y0:y1, x0:x1]
    warped = cv2.remap(crop, mapx, mapy, cv2.INTER_LINEAR, borderMode=cv2.BORDER_REPLICATE)
    roi = crop.copy()
    roi[use] = warped[use]
    roi[vacated] = fill[vacated]
    edge = _neighbor_band(vacated, new)
    if np.any(edge):
        blend = float(np.clip(0.4 + void_settings.edge_feather, 0.0, 0.85))
        roi[edge] = cv2.addWeighted(fill[edge], blend, crop[edge], 1.0 - blend, 0)
    seg.visual_neg = seg.hw_neg * target_n / np.maximum(hw_n, 1e-6)
    seg.visual_pos = seg.hw_pos * target_p / np.maximum(hw_p, 1e-6)
    return (y0, y1, x0, x1, roi, use | vacated | edge), reason


def _exterior_band(cut, matches_plate, perp, outer, direction):
    y, x = np.nonzero(cut)
    coord = perp[y, x]
    radius = outer[y, x]
    sign = np.where(coord < 0, -1, 1)
    offsets = sign[:, None] * (radius[:, None] + _CONTOUR_MARGIN + np.array([1.0, 3.0])) - coord[:, None]
    px = np.rint(x[:, None] + offsets * direction[0]).astype(np.intp)
    py = np.rint(y[:, None] + offsets * direction[1]).astype(np.intp)
    h, w = cut.shape
    inside = (0 <= px) & (px < w) & (0 <= py) & (py < h)
    clear = inside & matches_plate[py.clip(0, h - 1), px.clip(0, w - 1)]
    cut[y, x] = np.all(clear, axis=1)
    return cut


def _live_edges(raw, plate, seg):
    """Find a supported live contour close to each open pose-mask edge."""
    h, w = raw.shape[:2]
    widths = np.stack((seg.hw_neg, seg.hw_pos))
    if plate.color.shape != raw.shape or plate.conf is None or plate.conf.shape != (h, w):
        return widths, np.zeros_like(widths, dtype=bool)
    origins = seg.proximal + seg.stations[:, None] * seg.axis
    directions = np.stack((-seg.perp, seg.perp))
    # Sample the whole search ray once. A candidate requires live foreground
    # at its inner two probes and a return to the plate at its outer probes.
    offsets = np.arange(-22, 23)
    distances = widths[..., None] + offsets
    probes = origins[None, :, None] + distances[..., None] * directions[:, None, None]
    x, y = np.moveaxis(np.rint(probes).astype(np.intp), -1, 0)
    in_frame = (0 <= x) & (x < w) & (0 <= y) & (y < h)
    x, y = x.clip(0, w - 1), y.clip(0, h - 1)
    delta = np.abs(raw[y, x].astype(np.float32) - plate.color[y, x]).max(axis=-1)
    valid = in_frame & (plate.conf[y, x] >= 0.75) & (distances >= 3.0)
    fg = valid & (delta >= 24)
    bg = valid & (delta <= 22)
    candidate = fg[..., 2:-4] & fg[..., :-6] & bg[..., 4:-2] & bg[..., 6:]
    choices = offsets[2:-4]
    reach = np.clip(widths * 0.40, 5.0, 17.0)
    candidate &= np.abs(choices) <= reach[..., None]
    best = np.argmin(np.where(candidate, np.abs(choices), 100), axis=-1)
    found = np.any(candidate, axis=-1) & np.stack((seg.open_neg, seg.open_pos))
    correction = choices[best]
    # Require a neighboring station with a similar correction. On an
    # unsupported run the old width remains available for coordinates.
    continuous = found[:, :-1] & found[:, 1:] & (np.abs(np.diff(correction, axis=-1)) <= 7)
    found[:, 1:-1] &= continuous[:, :-1] | continuous[:, 1:]
    found[:, 0] = continuous[:, 0]
    found[:, -1] = continuous[:, -1]
    return widths + np.where(found, correction, 0), found


def _edge_gate(confirmed):
    # Taper at the ends of coherent runs so a station winking in or out
    # cannot abruptly apply the full narrowing.
    padded = np.pad(confirmed, 2)
    left = padded[1:-3] & padded[:-4]
    right = padded[3:-1] & padded[4:]
    run = left | right | (padded[1:-3] & padded[3:-1])
    return confirmed * run * (0.5 + 0.25 * left + 0.25 * right)


def _suppress_watch(image, seg, target_n, target_p, hw_n, hw_p):
    """Keep a thin high-contrast band inside the wrist from being squeezed."""
    centers = seg.proximal + seg.stations[:, None] * seg.axis
    widths = np.stack((-hw_n, hw_p))
    offsets = widths[:, :, None] * np.linspace(0, 0.85, 8)
    points = centers[None, :, None, :] + offsets[..., None] * seg.perp
    x, y = np.rint(points).astype(np.intp).transpose(3, 0, 1, 2)
    h, w = image.shape[:2]
    valid = ((x >= 0) & (x < w) & (y >= 0) & (y < h)).all(axis=2)
    colors = image[y.clip(0, h-1), x.clip(0, w-1)].astype(np.float32)
    luma = colors[..., 0]*0.114 + colors[..., 1]*0.587 + colors[..., 2]*0.299
    edges = np.abs(np.diff(luma, axis=2))
    protected = np.any(valid & (np.abs(widths) >= 8) & (edges.max(axis=2) >= 45)
                       & (edges.argmax(axis=2) >= 1), axis=0)
    target_n[protected] = hw_n[protected]
    target_p[protected] = hw_p[protected]


def _hand_mask(seg, x0, y0, x1, y1, settings):
    if not settings.hand_protect or seg.hand is None:
        return None
    center, radius = seg.hand
    yy, xx = np.ogrid[y0:y1, x0:x1]
    return (xx - center[0]) ** 2 + (yy - center[1]) ** 2 <= radius ** 2


def _muscle(hw, gate, settings):
    amount = float(settings.muscle_contour_reduce)
    smooth = float(settings.contour_smooth)
    if amount <= 1e-6 and smooth <= 1e-6:
        return hw
    softened = _smooth_1d(hw, max(smooth, 0.35 if amount > 0 else 0.0))
    dev = hw - softened
    reduced = softened + dev * (1.0 - amount)
    # contour_smooth pulls the profile toward the softened line. gate fades
    # that change out at the joints.
    mixed = hw * (1.0 - smooth) + reduced * smooth
    return hw + (mixed - hw) * gate


def _smooth_1d(values, amount):
    if amount <= 1e-6 or values.size < 5:
        return values.astype(np.float64)
    k = 3 + 2 * int(round(float(amount) * 3))
    limit = values.size if values.size % 2 else values.size - 1
    k = int(max(3, min(k, limit)))
    if k % 2 == 0:
        k -= 1
    blurred = cv2.GaussianBlur(values.astype(np.float32).reshape(-1, 1), (1, k), 0).ravel()
    return blurred.astype(np.float64)


def _station_gate(seg, settings):
    n = len(seg.hw_neg)
    s = np.linspace(0.0, 1.0, n)
    fade = 0.20 if settings.joint_protect else 0.08
    gate = _ss(s / fade) * _ss((1.0 - s) / fade)
    if seg.name == "wrist" and settings.hand_protect:
        gate = gate * _ss((1.0 - s) / 0.50)
    if seg.name == "shoulder":
        gate = gate * _ss(s / 0.40)
    return gate.astype(np.float64)


def _roi(shape, seg, pad=3.0, widths=None):
    h, w = shape[:2]
    width_neg, width_pos = widths if widths is not None else (seg.hw_neg, seg.hw_pos)
    centers = seg.proximal + seg.stations[:, None] * seg.axis
    left = centers - width_neg[:, None] * seg.perp
    right = centers + width_pos[:, None] * seg.perp
    lower = np.floor(np.minimum(left.min(axis=0), right.min(axis=0)) - pad).astype(int)
    upper = np.ceil(np.maximum(left.max(axis=0), right.max(axis=0)) + pad + 1).astype(int)
    x0, y0 = np.maximum(lower, 0)
    x1, y1 = np.minimum(upper, (w, h))
    if x1 <= x0 or y1 <= y0:
        empty = np.zeros((1, 1), np.float32)
        return 0, 1, 0, 1, empty, empty, empty.astype(bool)
    yy, xx = np.ogrid[y0:y1, x0:x1]
    relx = xx.astype(np.float32) - np.float32(seg.proximal[0])
    rely = yy.astype(np.float32) - np.float32(seg.proximal[1])
    axis, perp = seg.axis.astype(np.float32), seg.perp.astype(np.float32)
    along = relx * axis[0] + rely * axis[1]
    perp_c = relx * perp[0] + rely * perp[1]
    inside = (along >= -1.0) & (along <= seg.length + 1.0)
    return y0, y1, x0, x1, along, perp_c, inside


def _lerp_stations(along, length, *samples):
    n = len(samples[0])
    u = np.clip(along / max(length, 1.0), 0.0, 1.0)
    idx = u * (n - 1)
    i0 = np.floor(idx).astype(np.int32)
    i1 = np.clip(i0 + 1, 0, n - 1)
    t = idx - i0.astype(np.float32)
    inv_t = 1.0 - t
    values = (sample.astype(np.float32, copy=False) for sample in samples)
    return tuple(sample[i0] * inv_t + sample[i1] * t for sample in values)


def _ss(t):
    t = np.clip(t, 0.0, 1.0)
    return t * t * (3.0 - 2.0 * t)


def _seg_brief(seg):
    width = seg.hw_neg + seg.hw_pos
    visual = seg.visual_neg + seg.visual_pos
    narrowed = 1.0 - np.divide(visual, width, out=np.ones_like(width), where=width > 1.0)
    return {
        "key": seg.key,
        "confidence": float(seg.confidence),
        "occluded": bool(seg.occluded),
        "motion": float(seg.motion),
        "reason": seg.reason,
        "p0": (float(seg.proximal[0]), float(seg.proximal[1])),
        "p1": (float(seg.distal[0]), float(seg.distal[1])),
        "open": bool(np.any(seg.open_neg) or np.any(seg.open_pos)),
        "peak_narrow": float(np.max(narrowed)) if narrowed.size else 0.0,
    }


def measure_apply(frame, settings, tracks, plate, void_settings, repeats=5):
    """Median milliseconds for ``repeats`` applies. The engine state is fresh."""
    engine = LimbEngine()
    samples = []
    for _ in range(repeats):
        t0 = time.perf_counter()
        engine.apply(frame, settings, plate=plate, void_settings=void_settings, tracks=tracks)
        samples.append((time.perf_counter() - t0) * 1000.0)
    engine.close()
    samples.sort()
    return float(samples[len(samples) // 2])
