#!/usr/bin/env python3
"""VOIDPLATE: shared background plate for silhouette-changing corrections.

LIMBTRIX, TRACHEATRIX, and any later body warp ask this object for pixels
that a narrower silhouette reveals. It does not upload frames. Disk storage
is off unless ``voidplate_persist`` is set.

Modes
-----
off
    Reconstruction is refused. Callers must keep the original silhouette.
clean_plate
    Median of frames captured while the foreground is clear. Pixels are not
    updated from ordinary video after that.
adaptive_plate
    Running estimate. Foreground pixels are never written. A large, stable
    difference lowers confidence instead of painting the new object in on
    the first frame.
local_inpaint
    Fills only holes whose pixels sit within ``max_inpaint_distance`` of
    known context. Large gaps are refused. This smears nearby colors and is
    not a substitute for a plate.
virtual_background
    Uses ``voidplate_virtual_path`` when that file loads. An empty path is
    refused rather than replaced with another mode.
auto
    Clean plate when its coverage is high enough, otherwise the adaptive
    plate, otherwise a small inpaint, otherwise a refusal.

A stale plate (camera moved, or confidence collapsed) is not treated as a
successful reconstruction.
"""

from __future__ import annotations

from dataclasses import dataclass
from pathlib import Path

import cv2
import numpy as np

MODES = (
    "off",
    "clean_plate",
    "adaptive_plate",
    "local_inpaint",
    "virtual_background",
    "auto",
)

MODE_NOTES = {
    "off": "No reconstruction. Silhouette changes must stay off.",
    "clean_plate": "Median of a clear-foreground calibration. Not updated from the live scene afterward.",
    "adaptive_plate": "Slow update of pixels the foreground mask says are background. Large changes drop confidence first.",
    "local_inpaint": "Bounded fill from surrounding pixels. Refused when the gap is larger than max_inpaint_distance.",
    "virtual_background": "A still image from voidplate_virtual_path. Refused when the path is empty or unreadable.",
    "auto": "Clean plate, then adaptive plate, then a small inpaint, then a refusal.",
}


@dataclass
class VoidSettings:
    enabled: bool = False
    mode: str = "clean_plate"
    auto_update: bool = True
    # Minimum confidence before a pixel may be blended into the plate.
    update_confidence: float = 0.98
    # Blend rate for an accepted background pixel. 0.02 is slow on purpose.
    update_rate: float = 0.02
    motion_protect: bool = True
    exposure_match: bool = True
    registration: bool = True
    # Fraction of the local gap used as a composite feather, clamped to 1..8 px.
    edge_feather: float = 0.15
    local_inpaint: bool = True
    max_inpaint_distance: int = 8
    reconstruction_confidence: float = 0.85
    persist: bool = False
    debug: bool = False
    virtual_path: str = ""
    calibrating: bool = False

    @classmethod
    def from_option(cls, opt) -> "VoidSettings":
        def g(name, default):
            return getattr(opt, name, default)
        return cls(
            enabled=bool(g("voidplate_enabled", False)),
            mode=str(g("voidplate_mode", "clean_plate")),
            auto_update=bool(g("voidplate_auto_update", True)),
            update_confidence=float(g("voidplate_update_confidence", 0.98)),
            update_rate=float(g("voidplate_update_rate", 0.02)),
            motion_protect=bool(g("voidplate_motion_protect", True)),
            exposure_match=bool(g("voidplate_exposure_match", True)),
            registration=bool(g("voidplate_registration", True)),
            edge_feather=float(g("voidplate_edge_feather", 0.15)),
            local_inpaint=bool(g("voidplate_local_inpaint", True)),
            max_inpaint_distance=int(g("voidplate_max_inpaint_distance", 8)),
            reconstruction_confidence=float(g("voidplate_reconstruction_confidence", 0.85)),
            persist=bool(g("voidplate_persist", False)),
            debug=bool(g("voidplate_debug", False)),
            virtual_path=str(g("voidplate_virtual_path", "") or ""),
            calibrating=bool(g("voidplate_calibrating", False)),
        )


class VoidPlate:
    """In-memory background estimate. ``observe`` never writes into ``frame``."""

    def __init__(self, store_path=None):
        self.store_path = Path(store_path) if store_path else None
        self.color = None
        self.conf = None
        self.kind = ""
        self.status = "empty"
        self.reason = ""
        self.progress = 0.0
        self.coverage = 0.0
        self.calibrating = False
        self._calib = []
        self._prev_gray = None
        self._reg_ref = None
        self._clean_frames = 0
        self._virtual = None
        self._virtual_path = ""
        if self.store_path and self.store_path.exists():
            self.load()

    def reset(self):
        self.color = None
        self.conf = None
        self.kind = ""
        self.status = "empty"
        self.reason = ""
        self.progress = 0.0
        self.coverage = 0.0
        self.calibrating = False
        self._calib = []
        self._prev_gray = None
        self._reg_ref = None
        self._clean_frames = 0

    def delete_store(self):
        """Drop the memory plate and the optional disk file."""
        self.reset()
        if self.store_path and self.store_path.exists():
            self.store_path.unlink()
        self.status = "deleted"

    def begin_calibration(self):
        self.calibrating = True
        self._calib = []
        self.progress = 0.0
        self.status = "calibrating"
        self.reason = ""

    def cancel_calibration(self):
        self.calibrating = False
        self._calib = []
        self.progress = 0.0
        self.status = "ready" if self.color is not None else "empty"

    def sample(self, x, y):
        """Return ``(bgr float32[3], confidence)`` or ``(None, 0)``."""
        if self.calibrating or self.status == "stale" or self.color is None or self.conf is None:
            return None, 0.0
        h, w = self.conf.shape
        xi, yi = int(round(x)), int(round(y))
        if not (0 <= xi < w and 0 <= yi < h):
            return None, 0.0
        return self.color[yi, xi].copy(), float(self.conf[yi, xi])

    def observe(self, frame, foreground=None, settings=None, clear_hint=None):
        """Learn background from ``frame``. Foreground pixels are not written.

        ``foreground`` is a float or bool mask, same height and width, where
        values above 0.5 are the person or another occluder. ``clear_hint``
        is an optional bool from a pose model: False means a person is present.
        """
        settings = settings or VoidSettings()
        if frame is None or frame.ndim != 3:
            return
        active = bool(settings.enabled) or self.calibrating or bool(settings.calibrating)
        if not active:
            return
        if settings.calibrating and not self.calibrating:
            self.begin_calibration()
        h, w = frame.shape[:2]
        if self.color is not None and self.color.shape[:2] != (h, w):
            self.reset()
            self.status = "stale"
            self.reason = "CAMERA_MOVED"
            if settings.calibrating:
                self.begin_calibration()
        if self._calib and self._calib[0].shape != frame.shape:
            self.begin_calibration()
        fg = _foreground(foreground, (h, w))
        if self.calibrating or settings.calibrating:
            person = clear_hint is False or float(fg.mean()) > 0.02
            if clear_hint is None:
                person = person or _skin_fraction(frame) > 0.015
            self._calibrate(frame, person)
            return
        if settings.mode == "clean_plate":
            self._clean_frames += 1
            if settings.registration and self.status == "ready" and self._clean_frames % 8 == 0:
                self._check_clean_registration(frame, fg, clear_hint)
            return
        if not settings.auto_update or settings.mode in ("off", "virtual_background"):
            return
        if self.color is None:
            self._prev_gray = cv2.cvtColor(frame, cv2.COLOR_BGR2GRAY)
            # Seed only pixels the mask calls background. An empty mask is not
            # evidence that the frame is empty, so it does not become a plate.
            if settings.mode == "adaptive_plate" and float(np.max(fg)) >= 0.5:
                self.color = frame.astype(np.float32)
                self.conf = np.where(fg < 0.5, np.float32(0.55), np.float32(0.0))
                self.color[fg >= 0.5] = 0
                self.kind = "adaptive"
                self.status = "ready"
                self._update_coverage()
            else:
                self.status = "empty"
            return
        self._match_exposure(frame, fg, settings)
        self._register(frame, settings)
        if self.status == "stale":
            self._prev_gray = cv2.cvtColor(frame, cv2.COLOR_BGR2GRAY)
            return
        self._blend(frame, fg, settings)
        self._prev_gray = cv2.cvtColor(frame, cv2.COLOR_BGR2GRAY)
        self._update_coverage()
        if settings.persist and self.store_path is not None:
            self.save()

    def reconstruct(self, frame, need, settings=None, prefer=None, bounds=None):
        """Fill ``need`` (bool mask). Does not modify ``frame``.

        Returns ``(color uint8, confidence float32, mode_used, reason)``.
        With bounds=(y0, y1, x0, x1), need and returned arrays are ROI sized.
        """
        settings = settings or VoidSettings()
        h, w = frame.shape[:2]
        y0, y1, x0, x1 = bounds or (0, h, 0, w)
        roi = np.s_[y0:y1, x0:x1]
        shape = (y1 - y0, x1 - x0)
        empty_c = np.zeros((*shape, 3), np.uint8)
        empty_k = np.zeros(shape, np.float32)
        if need is None or not np.any(need):
            return empty_c, empty_k, "off", ""
        mode = settings.mode if prefer in (None, "auto") and settings.mode != "auto" else prefer or settings.mode
        if mode not in MODES:
            mode = "off"
        if not settings.enabled or settings.mode == "off":
            return empty_c, empty_k, mode, "BACKGROUND_PLATE_UNAVAILABLE"
        if self.calibrating:
            return empty_c, empty_k, mode, "BACKGROUND_PLATE_CALIBRATING"
        if self.status == "stale" and mode in ("clean_plate", "adaptive_plate", "auto"):
            return empty_c, empty_k, mode, "BACKGROUND_PLATE_STALE"
        if mode == "auto":
            mode = self._auto_mode(need, settings, roi)
        if mode == "off":
            return empty_c, empty_k, "off", "BACKGROUND_PLATE_UNAVAILABLE"
        if mode in ("clean_plate", "adaptive_plate"):
            if self.color is None or self.conf is None:
                return empty_c, empty_k, mode, "BACKGROUND_PLATE_UNAVAILABLE"
            if mode == "clean_plate" and self.kind == "adaptive":
                return empty_c, empty_k, mode, "BACKGROUND_PLATE_UNAVAILABLE"
            if self.color.shape[:2] != (h, w):
                return empty_c, empty_k, mode, "BACKGROUND_PLATE_STALE"
            color = np.clip(self.color[roi], 0, 255).astype(np.uint8)
            conf = self.conf[roi].copy()
            cover = float(conf[need].mean())
            if cover < float(settings.reconstruction_confidence):
                return color, conf, mode, "BACKGROUND_RECONSTRUCTION_UNSAFE"
            return color, conf, mode, ""
        if mode == "local_inpaint":
            if bounds is None:
                return self._inpaint(frame, need, settings)
            full_need = np.zeros((h, w), np.bool_)
            full_need[roi] = need
            color, conf, name, reason = self._inpaint(frame, full_need, settings)
            return color[roi], conf[roi], name, reason
        if mode == "virtual_background":
            if bounds is None:
                return self._virtual_fill(frame, need, settings)
            full_need = np.zeros((h, w), np.bool_)
            full_need[roi] = need
            color, conf, name, reason = self._virtual_fill(frame, full_need, settings)
            return color[roi], conf[roi], name, reason
        return empty_c, empty_k, mode, "BACKGROUND_PLATE_UNAVAILABLE"

    def save(self):
        if not self.store_path or self.color is None or self.conf is None:
            return
        self.store_path.parent.mkdir(parents=True, exist_ok=True)
        np.savez_compressed(
            self.store_path,
            color=np.clip(self.color, 0, 255).astype(np.uint8),
            conf=self.conf.astype(np.float32),
            kind=np.array(self.kind),
        )

    def load(self):
        if not self.store_path or not self.store_path.exists():
            return
        try:
            data = np.load(self.store_path, allow_pickle=False)
            self.color = data["color"].astype(np.float32)
            self.conf = data["conf"].astype(np.float32)
            kind = data["kind"]
            self.kind = str(kind.item()) if getattr(kind, "shape", ()) == () else str(kind)
        except (OSError, ValueError, KeyError):
            self.status = "store unreadable"
            return
        self.status = "ready"
        self._update_coverage()

    def _calibrate(self, frame, person_present):
        if person_present:
            self._calib.clear()
            self.status = "foreground in frame"
            self.reason = "FOREGROUND_PRESENT"
            self.progress = 0.0
            return
        self._calib.append(frame.copy())
        self.progress = min(1.0, len(self._calib) / 8.0)
        self.status = "capturing"
        self.reason = ""
        if len(self._calib) < 8:
            return
        stack = np.stack(self._calib[-8:], axis=0)
        self.color = np.median(stack, axis=0).astype(np.float32)
        var = stack.var(axis=0, dtype=np.float32).mean(axis=2)
        self.conf = np.clip(1.0 - var / 60.0, 0.0, 1.0).astype(np.float32)
        self.kind = "clean"
        self.calibrating = False
        self._calib = []
        self.status = "ready"
        self.progress = 1.0
        self._update_coverage()
        self._reg_ref = None
        if self.store_path is not None:
            self.save()

    def _check_clean_registration(self, frame, fg, clear_hint):
        # Compare only visible, confident background at a reduced resolution.
        # A clear plate is never rewritten from live pixels.
        if self.color is None or self.conf is None or clear_hint is None:
            return
        h, w = frame.shape[:2]
        size = (min(w, 320), max(8, int(h * min(w, 320) / w)))
        if self._reg_ref is None:
            reference = cv2.resize(self.color, size, interpolation=cv2.INTER_AREA)
            self._reg_ref = cv2.cvtColor(reference, cv2.COLOR_BGR2GRAY)
        ref = self._reg_ref
        visible = cv2.resize(((fg < 0.12) & (self.conf > 0.85)).astype(np.float32), size,
                             interpolation=cv2.INTER_AREA) > 0.95
        if np.mean(visible) < 0.35 or np.std(ref[visible]) < 8:
            return
        gray = cv2.cvtColor(cv2.resize(frame, size, interpolation=cv2.INTER_AREA), cv2.COLOR_BGR2GRAY)
        a = np.where(visible, ref - np.mean(ref[visible]), 0).astype(np.float32)
        b = np.where(visible, gray - np.mean(gray[visible]), 0).astype(np.float32)
        (dx, dy), response = cv2.phaseCorrelate(a, b)
        if response >= 0.22 and np.hypot(dx, dy) * w / size[0] >= 4.0:
            self.status = "stale"
            self.reason = "CAMERA_MOVED"

    def _blend(self, frame, fg, settings):
        gray = cv2.cvtColor(frame, cv2.COLOR_BGR2GRAY)
        diff = cv2.absdiff(gray, cv2.cvtColor(
            np.clip(self.color, 0, 255).astype(np.uint8), cv2.COLOR_BGR2GRAY,
        )).astype(np.float32)
        if self._prev_gray is not None and settings.motion_protect:
            motion = cv2.absdiff(gray, self._prev_gray).astype(np.float32)
        else:
            motion = np.zeros_like(diff)
        # Stable background that already agrees with the plate can refresh.
        quiet = (fg < 0.5) & (motion < 8.0) & (diff < 18.0)
        # A big difference on an unoccluded pixel is a changed scene, not a
        # license to overwrite the plate this frame.
        changed = (fg < 0.5) & (diff >= 18.0)
        rate = float(np.clip(settings.update_rate, 0.0, 0.5))
        if rate > 0.0 and np.any(quiet):
            src = frame.astype(np.float32)
            gate = float(np.clip(settings.update_confidence, 0.0, 1.0))
            accept = quiet & (self.conf >= gate) if self.conf is not None else quiet
            # The first plate has to come from calibration or a seed. Adaptive
            # mode may seed pixels that have been quiet and empty.
            seed = quiet & (self.conf < 0.05)
            accept = accept | seed
            if np.any(accept):
                a = accept.astype(np.float32) * np.float32(rate)
                self.color = self.color * (1.0 - a[..., None]) + src * a[..., None]
                self.conf = np.clip(self.conf + accept.astype(np.float32) * 0.04, 0.0, 1.0)
                if self.kind != "clean":
                    self.kind = "adaptive"
                self.status = "ready"
        if np.any(changed):
            self.conf = np.where(changed, self.conf * 0.92, self.conf).astype(np.float32)
            if float(self.conf.mean()) < 0.35:
                self.status = "stale"
                self.reason = "BACKGROUND_PLATE_STALE"

    def _match_exposure(self, frame, fg, settings):
        if not settings.exposure_match or self.color is None:
            return
        gray = cv2.cvtColor(frame, cv2.COLOR_BGR2GRAY).astype(np.float32)
        plate = cv2.cvtColor(np.clip(self.color, 0, 255).astype(np.uint8), cv2.COLOR_BGR2GRAY).astype(np.float32)
        agree = (fg < 0.5) & (np.abs(gray - plate) < 12.0) & (self.conf > 0.5)
        if int(agree.sum()) < 64:
            return
        delta = float(gray[agree].mean() - plate[agree].mean())
        if abs(delta) < 0.4 or abs(delta) > 40.0:
            return
        self.color = np.clip(self.color + np.float32(delta), 0, 255)

    def _register(self, frame, settings):
        if not settings.registration or self.color is None:
            return
        small_w = 160
        gray = cv2.cvtColor(frame, cv2.COLOR_BGR2GRAY)
        plate = cv2.cvtColor(np.clip(self.color, 0, 255).astype(np.uint8), cv2.COLOR_BGR2GRAY)
        small = cv2.resize(gray, (small_w, max(8, int(gray.shape[0] * small_w / gray.shape[1]))))
        pref = cv2.resize(plate, (small.shape[1], small.shape[0]))
        try:
            shift, response = cv2.phaseCorrelate(
                pref.astype(np.float32), small.astype(np.float32),
            )
        except cv2.error:
            return
        scale = gray.shape[1] / float(small.shape[1])
        dx, dy = float(shift[0]) * scale, float(shift[1]) * scale
        h, w = gray.shape
        if abs(dx) > 0.04 * w or abs(dy) > 0.04 * h or float(response) < 0.05:
            if abs(dx) > 0.04 * w or abs(dy) > 0.04 * h:
                self.conf *= np.float32(0.25)
                self.status = "stale"
                self.reason = "CAMERA_MOVED"
            return
        if abs(dx) < 0.4 and abs(dy) < 0.4:
            return
        M = np.float32([[1, 0, dx], [0, 1, dy]])
        self.color = cv2.warpAffine(
            self.color, M, (w, h), flags=cv2.INTER_LINEAR, borderMode=cv2.BORDER_CONSTANT, borderValue=0,
        )
        self.conf = cv2.warpAffine(
            self.conf, M, (w, h), flags=cv2.INTER_LINEAR, borderMode=cv2.BORDER_CONSTANT, borderValue=0,
        )

    def _auto_mode(self, need, settings, roi):
        if self.status == "stale":
            return "off"
        if self.color is not None and self.conf is not None and self.conf[roi].shape == need.shape:
            cover = float(self.conf[roi][need].mean())
            if cover >= float(settings.reconstruction_confidence):
                return "clean_plate" if self.kind == "clean" else "adaptive_plate"
        if settings.local_inpaint and _hole_is_small(need, int(settings.max_inpaint_distance)):
            return "local_inpaint"
        return "off"

    def _inpaint(self, frame, need, settings):
        h, w = frame.shape[:2]
        empty_c = np.zeros((h, w, 3), np.uint8)
        empty_k = np.zeros((h, w), np.float32)
        if not settings.local_inpaint:
            return empty_c, empty_k, "local_inpaint", "BACKGROUND_RECONSTRUCTION_UNSAFE"
        radius = int(np.clip(settings.max_inpaint_distance, 1, 32))
        if not _hole_is_small(need, radius):
            return empty_c, empty_k, "local_inpaint", "BACKGROUND_RECONSTRUCTION_UNSAFE"
        mask = need.astype(np.uint8) * 255
        filled = cv2.inpaint(frame, mask, radius, cv2.INPAINT_TELEA)
        src = np.where(need, np.uint8(255), np.uint8(0))
        dist = cv2.distanceTransform(src, cv2.DIST_L2, 3)
        conf = np.clip(1.0 - dist / float(radius + 1), 0.0, 1.0).astype(np.float32)
        conf[~need] = 0.0
        if float(conf[need].mean()) < float(settings.reconstruction_confidence) * 0.5:
            return filled, conf, "local_inpaint", "BACKGROUND_RECONSTRUCTION_UNSAFE"
        return filled, conf, "local_inpaint", ""

    def _virtual_fill(self, frame, need, settings):
        h, w = frame.shape[:2]
        empty_c = np.zeros((h, w, 3), np.uint8)
        empty_k = np.zeros((h, w), np.float32)
        path = settings.virtual_path
        if not path:
            return empty_c, empty_k, "virtual_background", "VIRTUAL_BACKGROUND_UNSET"
        if self._virtual is None or self._virtual_path != path:
            image = cv2.imread(path, cv2.IMREAD_COLOR)
            if image is None:
                return empty_c, empty_k, "virtual_background", "VIRTUAL_BACKGROUND_UNSET"
            self._virtual = image
            self._virtual_path = path
        resized = cv2.resize(self._virtual, (w, h), interpolation=cv2.INTER_AREA)
        conf = np.zeros((h, w), np.float32)
        conf[need] = 1.0
        return resized, conf, "virtual_background", ""

    def _update_coverage(self):
        if self.conf is None:
            self.coverage = 0.0
            return
        self.coverage = float((self.conf >= 0.85).mean())


def _foreground(foreground, shape):
    h, w = shape
    if foreground is None:
        return np.zeros((h, w), np.float32)
    fg = np.asarray(foreground)
    if fg.shape[:2] != (h, w):
        fg = cv2.resize(fg.astype(np.float32), (w, h), interpolation=cv2.INTER_LINEAR)
    return fg.astype(np.float32)


def _skin_fraction(frame):
    ycrcb = cv2.cvtColor(frame, cv2.COLOR_BGR2YCrCb)
    cr = ycrcb[:, :, 1]
    cb = ycrcb[:, :, 2]
    skin = (cr > 135) & (cr < 180) & (cb > 85) & (cb < 135)
    return float(skin.mean())


def _hole_is_small(need, radius):
    if not np.any(need):
        return False
    src = np.where(need, np.uint8(255), np.uint8(0))
    dist = cv2.distanceTransform(src, cv2.DIST_L2, 3)
    inside = dist[need]
    if inside.size == 0:
        return False
    return float(np.mean(inside <= float(radius) + 0.5)) > 0.85 and float(need.mean()) < 0.08
