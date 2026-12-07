#!/usr/bin/env python3
"""
Copyright (c) 2022, Sensity B.V. All rights reserved.
licensed under the BSD 3-Clause "New" or "Revised" License.
"""

from typing import Any, Callable, Dict, List, Union
import os
import threading
import time as _time
from functools import lru_cache
from .flux_concurrent import DetectionAhead
from .fluxstable import PreviewHold

import cv2
import numpy as np

from .ocular_panel import handle_panel, preview as ocular_preview
from .limb_panel import draw_arm_panel, handle_arm_panel_click
from .cam.cam import draw_fps
from .utils import TicToc, find_images_from_path
from .video.videocaptureasync import VideoCaptureAsync


def fetch_camera(target: int) -> VideoCaptureAsync:
    """Fetches a VideoCaptureAsync object.

    Args:
        target (int): Camera ID descriptor.

    Raises:
        ValueError: If camera ID descriptor is not valid.

    Returns:
        VideoCaptureAsync: VideoCaptureAsync object.
    """
    try:
        return VideoCaptureAsync(target)
    except RuntimeError:
        raise ValueError(f"Camera {target} does not exist.")


def _crease_smooth_opt(process_image):
    """Return the ModelOption owning a bound `process_image` method when it
    supports crease smoothing (SimswapOption), else None."""
    opt = getattr(process_image, "__self__", None)
    if opt is not None and hasattr(opt, "crease_smooth"):
        return opt
    return None


def _adjust_crease_smooth(process_image, delta):
    """Nudge crease_smooth strength live. Bound-method lookup keeps this a
    no-op for engines without the attribute."""
    opt = _crease_smooth_opt(process_image)
    if opt is None:
        return
    opt.crease_smooth = float(max(0.0, min(1.0, opt.crease_smooth + delta)))
    if opt.crease_smooth > 0.0:
        opt._crease_smooth_prev = opt.crease_smooth
    print(f"[crease_smooth] {opt.crease_smooth:.2f}")


def _adjust_philtrum_shorten(process_image, delta):
    """Nudge PHILTRIX shorten live. Read every frame, so this is the hot reload."""
    opt = _crease_smooth_opt(process_image)
    if opt is None or not hasattr(opt, "philtrum_shorten"):
        return
    opt.philtrum_shorten = float(max(0.0, min(0.20, opt.philtrum_shorten + delta)))
    print(f"[philtrix] shorten={opt.philtrum_shorten:.3f}")


def _adjust_lip_upper(process_image, delta):
    opt = _crease_smooth_opt(process_image)
    if opt is None or not hasattr(opt, "lip_upper_fullness"):
        return
    opt.lip_upper_fullness = float(max(-0.25, min(0.25, opt.lip_upper_fullness + delta)))
    print(f"[liptrix] upper_fullness={opt.lip_upper_fullness:.3f}")


def _derma_engine(process_image):
    opt = _crease_smooth_opt(process_image)
    if opt is None:
        return None, None
    return opt, getattr(opt, "_derma", None)


def _toggle_derma(process_image):
    opt = _crease_smooth_opt(process_image)
    if opt is None or not hasattr(opt, "derma_enabled"):
        return
    opt.derma_enabled = not bool(opt.derma_enabled)
    print(f"[derma] {'ON' if opt.derma_enabled else 'OFF'}")


def _toggle_derma_debug(process_image):
    opt = _crease_smooth_opt(process_image)
    if opt is None or not hasattr(opt, "derma_debug"):
        return
    opt.derma_debug = not opt.derma_debug
    print(f"[derma] diagnostics {'ON' if opt.derma_debug else 'OFF'}")


def _toggle_derma_register(process_image):
    opt = _crease_smooth_opt(process_image)
    if opt is None or not hasattr(opt, "derma_register"):
        return
    opt.derma_register = not bool(opt.derma_register)
    if opt.derma_register:
        opt.trachea_register = False
    print(f"[derma] mark {'ON' if opt.derma_register else 'OFF'}")


def _derma_radius(process_image, factor):
    _opt, engine = _derma_engine(process_image)
    if engine is not None:
        engine.adjust_radius(factor)
        print(f"[derma] radius {engine.provisional['radius']:.1f}" if engine.provisional else "[derma] no mark")


def _derma_confirm(process_image):
    _opt, engine = _derma_engine(process_image)
    if engine is not None:
        engine.confirm()
        print(f"[derma] {engine.status}")


def _derma_cancel(process_image):
    _opt, engine = _derma_engine(process_image)
    if engine is not None:
        engine.cancel()


def _derma_delete_nearest(process_image):
    opt, engine = _derma_engine(process_image)
    if engine is None:
        return
    target_id = engine.delete_nearest(getattr(opt, "_derma_pointer", None))
    if target_id:
        print(f"[derma] deleted {target_id}")


def _trachea_engine(process_image):
    opt = _crease_smooth_opt(process_image)
    if opt is None:
        return None, None
    return opt, getattr(opt, "_trachea", None)


def _toggle_trachea(process_image):
    opt = _crease_smooth_opt(process_image)
    if opt is None or not hasattr(opt, "trachea_enabled"):
        return
    opt.trachea_enabled = not bool(opt.trachea_enabled)
    print(f"[trachea] {'ON' if opt.trachea_enabled else 'OFF'}")


def _toggle_trachea_register(process_image):
    opt = _crease_smooth_opt(process_image)
    if opt is None or not hasattr(opt, "trachea_register"):
        return
    opt.trachea_register = not bool(opt.trachea_register)
    if opt.trachea_register:
        opt.derma_register = False
    print(f"[trachea] mark {'ON' if opt.trachea_register else 'OFF'}")


def _draw_trachea_debug(frame, process_image):
    opt = _crease_smooth_opt(process_image)
    if opt is None or not getattr(opt, "trachea_debug", False):
        return frame
    view = getattr(opt, "_trachea_debug_view", None)
    if not isinstance(view, dict):
        return frame
    out = frame.copy()
    cv2.putText(
        out,
        f"trachea gain:{view.get('gain', 0):.2f} geom:{int(view.get('geometric', False))} {view.get('reason', '')}",
        (8, max(18, out.shape[0] - 28)),
        cv2.FONT_HERSHEY_SIMPLEX, 0.45, (255, 255, 255), 1, cv2.LINE_AA,
    )
    return out


def _toggle_limb(process_image):
    opt = _crease_smooth_opt(process_image)
    if opt is None or not hasattr(opt, "limb_enabled"):
        return
    opt.limb_enabled = not bool(opt.limb_enabled)
    opt._arm_size_hold = None
    print(f"[limb] {'ON' if opt.limb_enabled else 'OFF'}")


def _toggle_limb_debug(process_image):
    opt = _crease_smooth_opt(process_image)
    if opt is None or not hasattr(opt, "limb_debug"):
        return
    opt.limb_debug = not bool(opt.limb_debug)
    print(f"[limb] debug {'ON' if opt.limb_debug else 'OFF'}")


def _toggle_void_calib(process_image):
    opt = _crease_smooth_opt(process_image)
    if opt is None or not hasattr(opt, "voidplate_calibrating"):
        return
    opt.voidplate_calibrating = not bool(opt.voidplate_calibrating)
    if opt.voidplate_calibrating:
        opt.voidplate_enabled = True
        print("[voidplate] step out of frame until the banner says ready")
    else:
        print("[voidplate] calibration cancelled")


def _toggle_void_debug(process_image):
    opt = _crease_smooth_opt(process_image)
    if opt is None or not hasattr(opt, "voidplate_debug"):
        return
    opt.voidplate_debug = not bool(opt.voidplate_debug)
    print(f"[voidplate] debug {'ON' if opt.voidplate_debug else 'OFF'}")


def _toggle_limb_pick(process_image):
    opt = _crease_smooth_opt(process_image)
    if opt is None or not hasattr(opt, "limb_skin_pick"):
        return
    opt.limb_skin_pick = not bool(opt.limb_skin_pick)
    print(f"[limb] skin reference {'ON — click a patch' if opt.limb_skin_pick else 'OFF'}")


def _cycle_limb_compare(process_image):
    opt = _crease_smooth_opt(process_image)
    if opt is None or not hasattr(opt, "limb_compare"):
        return
    order = ("off", "split", "geometry", "photo", "plate")
    cur = str(getattr(opt, "limb_compare", "off"))
    nxt = order[(order.index(cur) + 1) % len(order)] if cur in order else "off"
    opt.limb_compare = nxt
    print(f"[limb] compare {nxt}")


def _wipe_voidplate(process_image):
    opt = _crease_smooth_opt(process_image)
    if opt is None:
        return
    plate = getattr(opt, "_voidplate", None)
    if plate is not None:
        plate.delete_store()
    opt.voidplate_calibrating = False
    print("[voidplate] plate deleted")


def _draw_limb_overlay(frame, process_image):
    """Preview-only limb and plate graphics. The processed frame is not modified upstream."""
    opt = _crease_smooth_opt(process_image)
    if opt is None:
        return frame
    out = frame
    status = getattr(opt, "_void_status", None)
    if isinstance(status, dict) and (
        getattr(opt, "voidplate_calibrating", False)
        or status.get("status") in ("ready", "stale") and _time.monotonic() < getattr(opt, "_void_notice_until", 0)
    ):
        out = out.copy()
        text = f"VOIDPLATE {status.get('status', '')} {float(status.get('progress', 0.0)):.0%}"
        if status.get("reason"):
            text += f"  {status['reason']}"
        width = cv2.getTextSize(text, cv2.FONT_HERSHEY_SIMPLEX, 0.55, 1)[0][0]
        cv2.rectangle(out, (8, 8), (20 + width, 36), (0, 0, 0), -1)
        color = (0, 220, 0) if status.get("status") in ("capturing", "ready") else (0, 180, 255)
        cv2.putText(out, text, (14, 30), cv2.FONT_HERSHEY_SIMPLEX, 0.55, color, 1, cv2.LINE_AA)
    compare = str(getattr(opt, "limb_compare", "off"))
    preview = getattr(opt, "_limb_preview", None)
    if compare == "split" and isinstance(preview, dict) and preview.get("before") is not None:
        before = preview["before"]
        after = preview.get("after")
        if after is None:
            after = out
        if before.shape == out.shape:
            mixed = out.copy()
            mid = mixed.shape[1] // 2
            mixed[:, :mid] = before[:, :mid]
            if after is not None and after.shape == out.shape:
                mixed[:, mid:] = after[:, mid:]
            cv2.line(mixed, (mid, 0), (mid, mixed.shape[0] - 1), (255, 255, 255), 1)
            out = mixed
    elif compare == "photo" and isinstance(preview, dict) and preview.get("photo") is not None:
        photo = preview["photo"]
        if photo.shape == out.shape:
            out = photo.copy()
    elif compare == "geometry" and isinstance(preview, dict) and preview.get("after") is not None:
        geom = preview["after"]
        if geom.shape == out.shape:
            out = geom.copy()
    elif compare == "plate":
        plate = getattr(opt, "_voidplate", None)
        if plate is not None and plate.conf is not None and plate.conf.shape[:2] == out.shape[:2]:
            heat = cv2.applyColorMap(np.clip(plate.conf * 255, 0, 255).astype(np.uint8), cv2.COLORMAP_VIRIDIS)
            out = cv2.addWeighted(out, 0.55, heat, 0.45, 0)
    if getattr(opt, "limb_debug", False):
        view = getattr(opt, "_limb_debug_view", None)
        if isinstance(view, dict):
            if out is frame:
                out = frame.copy()
            for seg in view.get("segments") or []:
                p0 = tuple(int(v) for v in seg.get("p0", (0, 0)))
                p1 = tuple(int(v) for v in seg.get("p1", (0, 0)))
                cv2.line(out, p0, p1, (255, 220, 0), 1, cv2.LINE_AA)
                if seg.get("peak_narrow", 0) > 0:
                    label = f"{seg['key']} {seg['peak_narrow']:.0%}"
                    cv2.putText(out, label, p0, cv2.FONT_HERSHEY_SIMPLEX, 0.4,
                                (255, 220, 0), 1, cv2.LINE_AA)
            reason = ",".join(view.get("reasons") or [])[:80]
            photo = "on" if view.get("photometric") else "off"
            geometry = "on" if view.get("geometry") else "off"
            cv2.putText(
                out,
                f"limb photo:{photo} geometry:{geometry} {view.get('latency_ms', 0):.1f}ms {reason}",
                (8, max(18, out.shape[0] - 68)),
                cv2.FONT_HERSHEY_SIMPLEX, 0.45, (255, 255, 255), 1, cv2.LINE_AA,
            )
    if getattr(opt, "voidplate_debug", False) and isinstance(status, dict):
        if out is frame:
            out = frame.copy()
        cv2.putText(
            out,
            f"plate {status.get('status', '')} {status.get('kind', '')}"
            f"  coverage:{float(status.get('coverage', 0)):.0%} {status.get('reason', '')}",
            (8, 52),
            cv2.FONT_HERSHEY_SIMPLEX, 0.45, (255, 255, 255), 1, cv2.LINE_AA,
        )
    return out


def _on_derma_mouse(event, x, y, flags, process_image):
    opt = _crease_smooth_opt(process_image)
    if opt is None:
        return
    if handle_arm_panel_click(opt, event, x, y, flags):
        return
    opt._derma_pointer = (x, y)
    if getattr(opt, "limb_skin_pick", False) and event == cv2.EVENT_LBUTTONDOWN:
        eng = getattr(opt, "_limb", None)
        src = getattr(opt, "_limb_pick_frame", None)
        if eng is None or src is None:
            print("[limb] no frame yet")
            return
        eng.set_skin_ref(src, x, y)
        print(f"[limb] {eng.status}")
        return
    if getattr(opt, "trachea_register", False) and event == cv2.EVENT_LBUTTONDOWN:
        teng = getattr(opt, "_trachea", None)
        if teng is None or teng.last_frame is None:
            print("[trachea] no face yet")
            return
        ok = teng.place(x, y, teng.last_frame["pts"])
        print("[trachea] marked — Enter to keep, Esc to drop" if ok else f"[trachea] {teng.status}")
        return
    if not getattr(opt, "derma_register", False):
        return
    engine = getattr(opt, "_derma", None)
    if engine is None or event != cv2.EVENT_LBUTTONDOWN:
        return
    frame = engine.last_frame
    if frame is None:
        print("[derma] no face yet")
        return
    ok = engine.place(x, y, frame["pts"], engine.pick_frame)
    print(f"[derma] {engine.status}" if not ok else "[derma] marked — Enter to keep, Esc to drop, n/m resize")


def _draw_derma_debug(frame, process_image):
    opt = _crease_smooth_opt(process_image)
    if opt is None or not getattr(opt, "derma_debug", False) or not getattr(opt, "derma_enabled", False):
        return frame
    view = getattr(opt, "_derma_debug_view", None)
    engine = getattr(opt, "_derma", None)
    if not isinstance(view, dict):
        return frame
    out = frame.copy()
    if engine is not None and engine.last_frame is not None:
        from dot.simswap.util.derma import _body_zones, _project

        fg = engine.last_frame
        for _, start, end, half in _body_zones(fg, engine._settings):
            corners = ((-half, start), (half, start), (half, end), (-half, end))
            points = np.rint([_project(fg, a, b) for a, b in corners]).astype(np.int32)
            cv2.polylines(out, [points], True, (160, 130, 55), 1, cv2.LINE_AA)
        for candidate in engine.candidates:
            xy = _project(fg, candidate["lat"], candidate["ver"])
            cv2.circle(out, (int(xy[0]), int(xy[1])), 4, (0, 230, 255), 1, cv2.LINE_AA)
        for t in engine.targets:
            if not t.get("enabled", True):
                continue
            xy = engine.target_position(t)
            color = (0, 255, 0) if t.get("state") == "tracking" else (0, 165, 255)
            cv2.circle(out, (int(xy[0]), int(xy[1])), 6, color, 1, cv2.LINE_AA)
        if engine.provisional:
            xy = engine.target_position(engine.provisional)
            color = (255, 255, 0) if engine.provisional.get("body_found", True) else (0, 165, 255)
            cv2.circle(
                out,
                (int(xy[0]), int(xy[1])),
                int(engine.provisional["radius"]),
                color, 1, cv2.LINE_AA,
            )
    label = (
        f"derma healed:{view.get('healed', 0)} "
        f"targets:{view.get('targets', 0)} px:{view.get('pixels', 0)} "
        f"{view.get('ms', 0):.1f}ms {view.get('status', '')}"
    )
    detected = " ".join(f"{key}:{value}" for key, value in view.get("detections", {}).items())
    rejected = " ".join(f"{key}:{value}" for key, value in view.get("rejections", {}).items())
    if detected or rejected:
        cv2.putText(out, f"detected {detected}   rejected {rejected}",
                    (8, out.shape[0] - 48), cv2.FONT_HERSHEY_SIMPLEX, 0.45,
                    (255, 255, 255), 1, cv2.LINE_AA)
    cv2.putText(out, label, (8, out.shape[0] - 12),
                cv2.FONT_HERSHEY_SIMPLEX, 0.45, (255, 255, 255), 1, cv2.LINE_AA)
    return out


def _toggle_lip_debug(process_image):
    opt = _crease_smooth_opt(process_image)
    if opt is None or not hasattr(opt, "lip_debug"):
        return
    opt.lip_debug = not bool(opt.lip_debug)
    print(f"[liptrix] debug {'ON' if opt.lip_debug else 'OFF'}")


def _draw_lip_debug(frame, process_image):
    opt = _crease_smooth_opt(process_image)
    if opt is None or not getattr(opt, "lip_debug", False):
        return frame
    view = getattr(opt, "_lip_debug_view", None)
    if not isinstance(view, dict):
        return frame
    out = frame
    preview = view.get("preview")
    y_off = 8
    phil = getattr(opt, "_philtrum_debug_view", None)
    if getattr(opt, "philtrum_debug", False) and isinstance(phil, dict) and phil.get("preview") is not None:
        y_off = 8 + phil["preview"].shape[0] + 28
    if preview is not None and preview.size:
        ph, pw = preview.shape[:2]
        scale = min(1.0, 300.0 / max(pw, 1))
        if scale < 1.0:
            preview = cv2.resize(
                preview, (max(1, int(pw * scale)), max(1, int(ph * scale))),
                interpolation=cv2.INTER_AREA,
            )
            ph, pw = preview.shape[:2]
        y1 = min(ph, out.shape[0] - y_off - 1)
        x1 = min(pw, out.shape[1] - 1)
        if y1 > 2 and x1 > 2:
            out = frame.copy() if out is frame else out
            out[y_off:y_off + y1, 8:8 + x1] = preview[:y1, :x1]
    label = (
        f"liptrix c:{view.get('confidence', 0):.2f} "
        f"full:{view.get('fullness_atten', 0):.2f} "
        f"corner:{view.get('corner_atten', 0):.2f} "
        f"budget:{view.get('budget', 0):.2f}"
    )
    out = frame.copy() if out is frame else out
    cv2.putText(out, label, (8, min(y_off + 16, out.shape[0] - 4)),
                cv2.FONT_HERSHEY_SIMPLEX, 0.45, (255, 255, 255), 1, cv2.LINE_AA)
    return out


def _toggle_philtrum_debug(process_image):
    opt = _crease_smooth_opt(process_image)
    if opt is None or not hasattr(opt, "philtrum_debug"):
        return
    opt.philtrum_debug = not bool(opt.philtrum_debug)
    state = "ON" if opt.philtrum_debug else "OFF"
    print(f"[philtrix] debug {state}")


def _draw_philtrum_debug(frame, process_image):
    """Blit the PHILTRIX inset onto the preview only. Never called when off."""
    opt = _crease_smooth_opt(process_image)
    if opt is None or not getattr(opt, "philtrum_debug", False):
        return frame
    view = getattr(opt, "_philtrum_debug_view", None)
    if not isinstance(view, dict):
        return frame
    out = frame
    preview = view.get("preview")
    if preview is not None and preview.size:
        ph, pw = preview.shape[:2]
        scale = min(1.0, 300.0 / max(pw, 1))
        if scale < 1.0:
            preview = cv2.resize(
                preview, (max(1, int(pw * scale)), max(1, int(ph * scale))),
                interpolation=cv2.INTER_AREA,
            )
            ph, pw = preview.shape[:2]
        y1, x1 = min(ph, out.shape[0] - 1), min(pw, out.shape[1] - 1)
        if y1 > 2 and x1 > 2:
            if out is frame:
                out = frame.copy()
            out[8:8 + y1, 8:8 + x1] = preview[:y1, :x1]
    label = (
        f"philtrix c:{view.get('confidence', 0):.2f} "
        f"a:{view.get('atten', 0):.2f} "
        f"d:{view.get('disp_max', 0):.1f}px "
        f"L:{view.get('photo_max', 0):.1f}"
    )
    text_y = 28
    if preview is not None and preview.size:
        text_y = 8 + preview.shape[0] + 18
    if out is frame:
        out = frame.copy()
    cv2.putText(out, label, (8, min(text_y, out.shape[0] - 4)),
                cv2.FONT_HERSHEY_SIMPLEX, 0.45, (255, 255, 255), 1, cv2.LINE_AA)
    return out


def _toggle_crease_smooth(process_image):
    """Toggle crease smoothing off/on, restoring the last non-zero strength."""
    opt = _crease_smooth_opt(process_image)
    if opt is None:
        return
    if opt.crease_smooth > 0.0:
        opt._crease_smooth_prev = opt.crease_smooth
        opt.crease_smooth = 0.0
    else:
        opt.crease_smooth = getattr(opt, "_crease_smooth_prev", 0.0) or 0.65
    state = "ON" if opt.crease_smooth > 0 else "OFF"
    print(f"[crease_smooth] {state} ({opt.crease_smooth:.2f})")


def _draw_flux_panel_legacy(frame, lines):
    preview = frame.copy()
    for index, line in enumerate(lines):
        pos = (8, 22 + 19 * index)
        cv2.putText(preview, line, pos, cv2.FONT_HERSHEY_SIMPLEX, .46, (0, 0, 0), 3, cv2.LINE_AA)
        cv2.putText(preview, line, pos, cv2.FONT_HERSHEY_SIMPLEX, .46, (0, 255, 255), 1, cv2.LINE_AA)
    return preview


@lru_cache(maxsize=1)
def _flux_panel_overlay(height, width, lines):
    """Rasterize text on black and white once; infer per-channel transmission.

    OpenCV AA uses integer rounding, so cached blending is near-equivalent,
    not guaranteed bit-exact. Only the HUD is affected, never inference.
    """
    font = cv2.FONT_HERSHEY_SIMPLEX
    text_width = max((cv2.getTextSize(line, font, .46, 3)[0][0]
                      for line in lines), default=0)
    h = min(height, 22 + 19*max(0, len(lines)-1) + 12)
    w = min(width, 8 + text_width + 8)
    black = np.zeros((h, w, 3), np.uint8)
    white = np.full_like(black, 255)
    for index, line in enumerate(lines):
        pos = (8, 22 + 19*index)
        for canvas in (black, white):
            cv2.putText(canvas, line, pos, font, .46, (0,0,0), 3, cv2.LINE_AA)
            cv2.putText(canvas, line, pos, font, .46, (0,255,255), 1, cv2.LINE_AA)
    transmission = cv2.subtract(white, black)
    return black, transmission


def _draw_flux_panel(frame, lines):
    if (os.environ.get("DOT_FLUXCORE_HUD", "legacy").lower() != "cached"
            or frame.dtype != np.uint8 or frame.ndim != 3 or frame.shape[2] != 3
            or not lines or min(frame.shape[:2]) == 0):
        return _draw_flux_panel_legacy(frame, lines)
    color, transmission = _flux_panel_overlay(*frame.shape[:2], tuple(lines))
    h, w = color.shape[:2]
    preview = frame.copy()
    region = preview[:h, :w]
    cv2.add(cv2.multiply(region, transmission, scale=1.0/255.0), color, dst=region)
    return preview


def _fluxcore_live_options(opt):
    """Record resolved values rather than inferring feature state from YAML."""
    keys = ("gpen_type", "gpen_route", "gpen_strength", "color_match", "color_match_strength", "use_mask", "crop_size",
            "detector_cadence", "packed_composite", "threaded_pipeline", "stabilize",
            "jaw_narrow", "neck_thin", "chin_lift", "face_compress", "face_scale",
            "crease_smooth", "midline_align", "philtrum_shorten", "philtrum_soften",
            "philtrum_flatten", "philtrum_width", "philtrum_shadow_reduce", "lip_width",
            "lip_upper_fullness", "lip_lower_fullness", "lip_cupid_definition",
            "lip_corner_lift", "lip_edge_soften", "derma_enabled", "trachea_enabled",
            "limb_enabled", "voidplate_enabled")
    result = {k: getattr(opt, k, None) for k in keys}
    ocular = getattr(opt, "ocular", None)
    if isinstance(ocular, dict):
        result["ocular_enabled"] = ocular.get("enabled")
        result["ocular_strength"] = ocular.get("strength")
    state = getattr(opt, "_ocular_state", None)
    if isinstance(state, tuple) and len(state) == 2:
        result["ocular_effectively_active"] = bool(state[1])
    return result


def _fluxcore_require_base(opt):
    values = _fluxcore_live_options(opt)
    zero = ("jaw_narrow", "neck_thin", "chin_lift", "face_compress", "face_scale",
            "crease_smooth", "midline_align", "philtrum_shorten", "philtrum_soften",
            "philtrum_flatten", "philtrum_width", "philtrum_shadow_reduce", "lip_width",
            "lip_upper_fullness", "lip_lower_fullness", "lip_cupid_definition",
            "lip_corner_lift", "lip_edge_soften", "ocular_strength")
    off = ("derma_enabled", "trachea_enabled", "limb_enabled", "voidplate_enabled",
           "ocular_enabled", "ocular_effectively_active", "threaded_pipeline")
    bad = [k for k in zero if values.get(k) != 0] + [k for k in off if values.get(k) is not False]
    for k,v in {"gpen_type":"gpen_256", "gpen_route":"crop_native", "gpen_strength":.25,
                "crop_size":224, "detector_cadence":1, "color_match":"off", "use_mask":False}.items():
        if values.get(k) != v:
            bad.append(k)
    if bad:
        raise RuntimeError("FLUXCORE benchmark is not isolated: " + ", ".join(bad))
    return values


def _fluxcore_roi_snapshot(reset=False):
    # Do not import SimSwap from the camera module (other engines use it too).
    import sys
    module = sys.modules.get("dot.simswap.util.reverse2original")
    counts = getattr(module, "_FLUXCORE_ROI_COUNTS", None)
    if counts is None:
        return {}
    if reset:
        counts.clear()
    return dict(counts)


class _LiveLoopProbe:
    def __init__(self, scope, opt):
        self.scope = scope
        self.requested = os.environ.get("DOT_FLUXCORE_UI", "wait").lower()
        self.poll = getattr(cv2, "pollKey", None) if self.requested == "poll" else None
        self.mode = "pollKey" if callable(self.poll) else "waitKey(1)"
        if not callable(self.poll):
            self.poll = None
        self.info = {"ui_requested": self.requested, "ui_api": self.mode,
                     "composite_requested": os.environ.get("DOT_FLUXCORE_COMPOSITE", "full"),
                     "hud_requested": os.environ.get("DOT_FLUXCORE_HUD", "legacy"),
                     "initial_options": _fluxcore_live_options(opt), "timeouts": 0,
                     "poll_fallbacks": 0, "frame_shape": None}
        if scope:
            scope.live_loop = self.info
            _fluxcore_roi_snapshot(reset=True)

    def clock(self):
        return _time.perf_counter() if self.scope else None

    def elapsed(self, name, start):
        if self.scope and start is not None:
            self.scope.samples["live." + name].append((_time.perf_counter()-start)*1000.)

    def key(self):
        if self.poll is not None:
            try:
                return self.poll()
            except (cv2.error, NotImplementedError):
                self.poll = None
                self.info["poll_fallbacks"] += 1
                self.info["ui_api"] = "waitKey(1)"
        return cv2.waitKey(1)

    def finish(self, opt):
        self.info["final_options"] = _fluxcore_live_options(opt)
        self.info["composite_counts"] = _fluxcore_roi_snapshot()
        resident = getattr(opt, "_residency", None)
        if resident is not None:
            self.info["residency"] = resident.report()



def _fluxcore_launch_ahead(opt, worker, cap):
    """Take the next detection packet early and dispatch its GPU front while
    the current frame's host refinement runs.  The packet is always stashed
    for the main loop even when ineligible or undispatchable, so packet
    accounting is unchanged; only the GPU dispatch is conditional."""
    if worker is None or opt is None:
        return
    if getattr(opt, "_fluxcore_overlap", "off") != "ahead":
        return
    if getattr(opt, "_ahead_inflight", None) is not None:
        return
    if getattr(opt, "_ahead_pending_packet", None) is not None:
        return
    packet = worker.take(timeout=0)
    if packet is None:
        return
    opt._ahead_pending_packet = packet
    if not opt._ahead_eligible_packet(packet):
        return
    try:
        opt._ahead_inflight = opt.prepare_ahead(packet)
    except Exception:
        opt._ahead_inflight = None


def _ahead_incompatibility(opt):
    """Do not silently change a preset or invoke a different swap engine."""
    if not hasattr(opt, "_residency") or not hasattr(opt, "detect_model"):
        return "requires SimSwap with FLUXCORE detector packet support"
    if getattr(opt, "detector_cadence", None) != 1:
        return "requires detector_cadence=1 (preset preserved)"
    if getattr(opt, "threaded_pipeline", False):
        return "incompatible with legacy threaded_pipeline"
    return None


def camera_pipeline(
    cap: VideoCaptureAsync,
    source: str,
    target: int,
    change_option: Callable[[np.ndarray], None],
    process_image: Callable[[np.ndarray], np.ndarray],
    post_process_image: Callable[[np.ndarray], np.ndarray],
    crop_size: int = 224,
    show_fps: bool = False,
    **kwargs: Dict,
) -> None:
    """Open a webcam stream `target` and performs face-swap based on `source` image by frame.

    Args:
        cap (VideoCaptureAsync): VideoCaptureAsync object.
        source (str): Path to source image folder.
        target (int): Camera ID descriptor.
        change_option (Callable[[np.ndarray], None]): Set `source` arg as faceswap source image.
        process_image (Callable[[np.ndarray], np.ndarray]): Performs actual face swap.
        post_process_image (Callable[[np.ndarray], np.ndarray]): Applies face restoration GPEN to result image.
        crop_size (int, optional): Face crop size. Defaults to 224.
        show_fps (bool, optional): Display FPS. Defaults to False.
    """
    locked = os.environ.get("DOT_FLUXCORE_BENCH_LOCK") == "1"
    requested = os.environ.get("DOT_FLUXCORE_CONCURRENCY", "serial")
    if requested not in ("serial", "ahead"):
        raise ValueError("Invalid FLUXCORE concurrency mode")
    ahead = requested == "ahead"
    opt = getattr(process_image, "__self__", None)
    incompatibility = _ahead_incompatibility(opt) if ahead else None
    if incompatibility:
        if locked:
            raise RuntimeError("FLUXCORE benchmark ahead unavailable: " + incompatibility)
        print("[FLUXCORE 07] Ahead unavailable; using serial: " + incompatibility, flush=True)
        ahead = False
    if locked:
        _fluxcore_require_base(opt)
    neotrix = None
    profile = os.environ.get("DOT_NEOTRIX_PROFILE")
    if profile:
        if not hasattr(cap, "neotrix_frame_token") or _ahead_incompatibility(opt):
            raise RuntimeError("NEOTRIX requires CAMTRIX, SimSwap and detector_cadence=1")
        from dot.neotrix.runtime import LiveEngine
        neotrix = opt._neotrix = LiveEngine(profile)
        print("[NEOTRIX] Loaded explicit profile: " + neotrix.settings.preset, flush=True)
    source = find_images_from_path(source)
    # If a single file was passed, also load its sibling images so the 1-9
    # hotkeys can switch avatars at runtime.
    if len(source) == 1 and os.path.isfile(source[0]):
        folder = os.path.dirname(source[0]) or "."
        siblings = find_images_from_path(folder)
        if len(siblings) > 1:
            # keep the requested image first, then the rest in sorted order
            rest = sorted(s for s in siblings if s != source[0])
            source = [source[0]] + rest
    print(f"Loaded {len(source)} avatars: {source}")

    # Todo describe controls available

    pic_a = source[0]

    img_a_whole = cv2.imread(pic_a)
    change_option(img_a_whole)

    img_a_align_crop = process_image(img_a_whole, preview_warmup=True)
    img_a_align_crop = post_process_image(img_a_align_crop)

    cap.start()
    cv2.namedWindow("cam", cv2.WINDOW_GUI_NORMAL)
    cv2.moveWindow("cam", 500, 250)
    if not locked:
        cv2.setMouseCallback("cam", lambda e, x, y, f, p: _on_derma_mouse(e, x, y, f, process_image))

    fps_hist: List = []
    fps: Union[Any, float] = 0

    scope = getattr(getattr(process_image, "__self__", None), "fluxscope", None)
    show_scope = os.environ.get("DOT_FLUXSCOPE_OVERLAY", "on").lower() == "on"
    stable = PreviewHold(1.5) if neotrix and scope and os.environ.get("DOT_FLUXSTABLE_MODE") == "hold" else None
    if scope:
        scope.reset()
    if scope and neotrix:
        scope.neotrix = neotrix.metadata()
    last_stats = 0.0
    panel = ()
    show_self = False
    last_sequence = 0
    opt = getattr(process_image, "__self__", None)
    probe = _LiveLoopProbe(scope, opt)
    camera_health = getattr(cap, "raise_if_terminal", None)
    accepts_capture = getattr(cap, "accepts_timestamp", None)
    prepare_frame = getattr(cap, "prepare_frame", None) or (lambda frame: cv2.flip(frame, 1))
    trial = None
    worker = None
    source_changed_at = 0.0
    probe.info.update(benchmark_locked=locked, concurrency_requested=requested, blocked_keys=0,
                      benchmark_state_ok=True, concurrency_effective="serial",
                      concurrency_unavailable=incompatibility, avatar_switches=0,
                      discarded_pre_switch=0, self_preview_frames=0)
    try:
        if os.environ.get("DOT_CAMTRIX_LIVE_TRIAL"):
            from dot.camtrix.trial import LiveTrial
            trial = LiveTrial.from_env(scope, cap)
        if locked:
            _fluxcore_require_base(opt)
        if locked or ahead:
            opt.detect_model.close()  # main-thread avatar tracker only
        if ahead:
            from dot.simswap.mediapipe.face_mesh import FaceMesh
            d = opt.detect_model
            settings = {k:getattr(d,k) for k in ("static_image_mode", "max_num_faces",
                         "refine_landmarks", "min_detection_confidence", "mode", "persistent")}
            worker = DetectionAhead(cap, lambda: FaceMesh(**settings), prepare_frame,
                                    opt.crop_size, build_crops=not opt.matrix_only_target)
            probe.info["concurrency_effective"] = "ahead"
            print("[FLUXCORE 07] Detector worker started; one-frame-ahead; GPU/UI stay on main thread", flush=True)
            opt._fluxcore_overlap = os.environ.get("DOT_FLUXCORE_OVERLAP", "off")
            opt._fluxcore_gpen_ahead = os.environ.get("DOT_FLUXCORE_GPEN_AHEAD", "on")
            if opt._fluxcore_overlap == "ahead":
                opt._ahead_inflight = None
                opt._ahead_pending_packet = None
                opt._ahead_launch = lambda: _fluxcore_launch_ahead(opt, worker, cap)
                print("[FLUXCORE 08] Launch-ahead overlap active: next-frame GPU front dispatches during host refinement", flush=True)
        if locked:
            print("[FLUXCORE 06] Benchmark locked: Q exits; all other controls disabled")
        else:
            print("[FLUXCORE 07] Interactive controls enabled; detection=%s; residency=%s; HUD=%s" % (
                probe.info["concurrency_effective"],
                getattr(getattr(opt, "_residency", None), "requested", "unavailable"),
                probe.info["hud_requested"]), flush=True)
        if scope:
            print("[FLUXCORE 03] UI=%s composite=%s (requested)" %
                  (probe.mode, probe.info["composite_requested"]))
        while True:
            if camera_health:
                camera_health()
            if trial and trial.is_finished():
                break
            loop_start = probe.clock()
            phase = probe.clock()
            key = probe.key()
            probe.elapsed("ui_events", phase)
            if locked and key not in (-1, ord("q")):
                probe.info["blocked_keys"] += 1
                key = -1
            phase = probe.clock()
            opt = getattr(process_image, "__self__", None)
            if key == ord("a") or getattr(opt, "_ocular_panel", None) is not None:
                handle_panel(opt, key)
            if neotrix and not locked and not trial:
                neotrix.update_panel(key)
            if 48 < key < 58:
                show_self = False
                source_image_i = min(key - 49, len(source) - 1)
                pic_a = source[source_image_i]
                print(f"Switching to avatar {source_image_i+1}: {pic_a}")
                img_a_whole = cv2.imread(pic_a)
                if img_a_whole is not None:
                    # Identity embedding and its detector remain on the main thread.
                    # The worker only computes target landmarks, not source identity.
                    if worker is not None:
                        opt.detect_model.close()
                    try:
                        change_option(img_a_whole)
                    finally:
                        if worker is not None:
                            opt.detect_model.close()
                    if worker is not None:
                        source_changed_at = _time.perf_counter()
                    if neotrix:
                        neotrix.reset()
                    if stable is not None:
                        if stable.frame is not None:
                            cv2.imshow("cam", neotrix.occluded(stable.frame))
                        stable.clear()
                    probe.info["avatar_switches"] += 1
                    print(f"  -> source changed")
                else:
                    print(f"  -> FAILED to read {pic_a}")
            elif key == ord("y"):
                # An explicit NEOTRIX session presents only transformed or covered frames.
                show_self = neotrix is None

            elif key == ord("q"):
                break
            elif key == ord("i"):
                if scope:
                    show_scope = not show_scope
                else:
                    show_fps = not show_fps
            elif key in (ord("["), ord("-")):
                _adjust_crease_smooth(process_image, -0.05)
            elif key in (ord("]"), ord("=")):
                _adjust_crease_smooth(process_image, +0.05)
            elif key == ord("c"):
                _toggle_crease_smooth(process_image)
            elif key == ord(","):
                _adjust_philtrum_shorten(process_image, -0.005)
            elif key == ord("."):
                _adjust_philtrum_shorten(process_image, 0.005)
            elif key == ord("p"):
                _toggle_philtrum_debug(process_image)
            elif key == ord("u"):
                _adjust_lip_upper(process_image, 0.01)
            elif key == ord("j"):
                _adjust_lip_upper(process_image, -0.01)
            elif key == ord("l"):
                _toggle_lip_debug(process_image)
            elif key == ord("g"):
                _toggle_derma(process_image)
            elif key == ord("f"):
                _toggle_derma_debug(process_image)
            elif key == ord("r"):
                _toggle_trachea(process_image)
            elif key == ord("t"):
                _toggle_trachea_register(process_image)
            elif key == ord("d"):
                _toggle_derma_register(process_image)
            elif key == ord("n"):
                _derma_radius(process_image, 0.85)
            elif key == ord("m"):
                _derma_radius(process_image, 1.18)
            elif key in (13, 10):
                _opt, _teng = _trachea_engine(process_image)
                if _teng is not None and _teng.provisional is not None:
                    _teng.confirm()
                    print(f"[trachea] {_teng.status}")
                else:
                    _derma_confirm(process_image)
            elif key == 27:
                _opt, _teng = _trachea_engine(process_image)
                if _teng is not None and _teng.provisional is not None:
                    _teng.cancel()
                else:
                    _derma_cancel(process_image)
            elif key == ord("x"):
                _derma_delete_nearest(process_image)
            elif key == ord("k"):
                _toggle_limb(process_image)
            elif key == ord("h"):
                _toggle_limb_debug(process_image)
            elif key == ord("b"):
                _toggle_void_calib(process_image)
            elif key == ord("v"):
                _toggle_void_debug(process_image)
            elif key == ord("e"):
                _toggle_limb_pick(process_image)
            elif key == ord("o"):
                _cycle_limb_compare(process_image)
            elif key == ord("w"):
                _wipe_voidplate(process_image)

            probe.elapsed("key_dispatch", phase)
            phase = probe.clock()
            packet = None
            if worker is not None:
                packet = getattr(opt, "_ahead_pending_packet", None)
                if packet is not None:
                    opt._ahead_pending_packet = None
                else:
                    packet = worker.take(timeout=.015)
                ret = packet is not None
                if ret:
                    frame, sequence, captured = packet.frame, packet.sequence, packet.captured
                    if sequence <= last_sequence:
                        raise RuntimeError("FLUXCORE repeated or out-of-order detector packet")
            else:
                ret, frame, sequence, captured = cap.read_after(last_sequence, timeout=.015)
            probe.elapsed("capture_wait_success" if ret else "capture_wait_timeout", phase)
            if not ret:
                probe.info["timeouts"] += 1
                if stable is not None and stable.frame is not None and _time.perf_counter()-stable.when >= stable.seconds:
                    cv2.imshow("cam", neotrix.occluded(stable.frame))
                    stable.clear()
                    scope.count["neotrix.stable_timeout_slate"] += 1
                probe.elapsed("loop_timeout", loop_start)
                continue
            last_sequence = sequence
            if accepts_capture and not accepts_capture(captured):
                probe.info["discarded_previous_capture_session"] = (
                    probe.info.get("discarded_previous_capture_session", 0) + 1)
                continue
            if packet is not None and captured < source_changed_at:
                # A slow avatar switch may leave a stale prefetched camera frame.
                # Consume it without presenting or counting it as transformed.
                probe.info["discarded_pre_switch"] += 1
                continue
            if probe.info["frame_shape"] is None:
                probe.info["frame_shape"] = list(frame.shape)
            phase = probe.clock()
            if packet is None:
                frame = prepare_frame(frame)
                probe.elapsed("mirror", phase)
            elif scope:
                scope.samples["live.mirror"].append(packet.mirror_ms)
                scope.samples["live.prefetch_ready_age"].append((_time.perf_counter()-packet.ready)*1000)
                scope.samples["live.prefetch_input_age"].append((_time.perf_counter()-captured)*1000)
            token = cap.neotrix_frame_token(sequence, captured) if neotrix else None
            if neotrix and token is None:
                neotrix.count(scope, "stale_capture")
                continue
            tt = TicToc()
            timing = {"preproc": 0, "predict": 0, "postproc": 0}
            tt.tic()
            if not show_self:
                if trial:
                    trial.frame()
                if scope:
                    scope.begin(sequence, captured, camera=True)
                if locked and (scope is None or scope.count["inputs"] % 30 == 1):
                    try:
                        _fluxcore_require_base(opt)
                    except RuntimeError:
                        probe.info["benchmark_state_ok"] = False
                        raise
                if neotrix:
                    result_frame = process_image(frame, crop_size=crop_size, _fluxcore_detection=packet,
                                                 _neotrix_token=token, frame_time=captured, **kwargs)
                elif packet is not None:
                    result_frame = process_image(frame, crop_size=crop_size, _fluxcore_detection=packet, **kwargs)
                else:
                    result_frame = process_image(frame, crop_size=crop_size, **kwargs)  # type: ignore
                timing["postproc"] = tt.toc()
                if not neotrix or not neotrix.covered:
                    result_frame = post_process_image(result_frame, **kwargs)
                if neotrix:
                    if cap.neotrix_frame_token(sequence, captured) != token:
                        neotrix.count(scope, "stale_capture")
                        continue
                    if neotrix.covered:
                        if scope:
                            scope.finish()
                        if stable is not None:
                            result_frame, held_sequence, held_captured, held = stable.select(
                                result_frame, token, _time.perf_counter())
                            scope.count["neotrix.stable_hold_frames" if held else "neotrix.stable_slate_frames"] += 1
                            cv2.imshow("cam", result_frame)
                            scope.present("preview", captured=held_captured, sequence=held_sequence)
                        else:
                            cv2.imshow("cam", result_frame)
                            if scope:
                                scope.present("preview")
                        continue
                    result_frame = neotrix.finish(result_frame, scope)
                    if stable is not None:
                        stable.remember(result_frame, token, _time.perf_counter(), scope.face_count > 0)

                if scope:
                    scope.finish()
                phase = probe.clock()
                if show_fps and not scope:
                    result_frame = draw_fps(np.array(result_frame), fps, timing)

                fps_hist.append(_time.perf_counter())
                if len(fps_hist) == 11:
                    fps = 10 / max(fps_hist[-1] - fps_hist[0], 1e-9)
                    fps_hist = fps_hist[-1:]

                if neotrix:
                    result_frame = neotrix.preview(result_frame, scope)
                result_frame = _draw_philtrum_debug(result_frame, process_image)
                result_frame = _draw_lip_debug(result_frame, process_image)
                result_frame = ocular_preview(result_frame, opt)
                result_frame = _draw_derma_debug(result_frame, process_image)
                result_frame = _draw_trachea_debug(result_frame, process_image)
                result_frame = _draw_limb_overlay(result_frame, process_image)
                probe.elapsed("overlays", phase)
                if scope and show_scope:
                    now = _time.perf_counter()
                    if now - last_stats >= 1:
                        phase = probe.clock()
                        panel = scope.panel()
                        probe.elapsed("hud_refresh", phase)
                        last_stats = now
                    phase = probe.clock()
                    result_frame = _draw_flux_panel(result_frame, panel)
                    probe.elapsed("hud_draw", phase)
                phase = probe.clock()
                result_frame = draw_arm_panel(result_frame, opt)
                probe.elapsed("arm_panel", phase)
                phase = probe.clock()
                cv2.imshow("cam", result_frame)
                probe.elapsed("imshow", phase)
                if scope:
                    scope.present("preview")
                probe.elapsed("loop_processed", loop_start)

            else:
                probe.info["self_preview_frames"] += 1
                cv2.imshow("cam", draw_arm_panel(frame, opt))

    finally:
        try:
            try:
                if trial:
                    trial.finish()
            finally:
                if worker is not None:
                    worker.close()
        finally:
            if worker is not None:
                probe.info["concurrency"] = worker.report()
            if locked:
                try:
                    _fluxcore_require_base(opt)
                except RuntimeError:
                    probe.info["benchmark_state_ok"] = False
            try:
                if scope:
                    probe.finish(opt)
                if ahead:
                    opt.detect_model.close()
            finally:
                try:
                    cap.stop()
                finally:
                    try:
                        if neotrix and neotrix.panel:
                            neotrix.panel.close()
                        eye_panel = getattr(opt, "_ocular_panel", None)
                        if eye_panel is not None:
                            eye_panel.close()
                    finally:
                        cv2.destroyAllWindows()


def camera_pipeline_threaded(
    cap: VideoCaptureAsync,
    source: str,
    target: int,
    change_option: Callable[[np.ndarray], None],
    process_image: Callable[[np.ndarray], np.ndarray],
    post_process_image: Callable[[np.ndarray], np.ndarray],
    crop_size: int = 224,
    show_fps: bool = False,
    **kwargs: Dict,
) -> None:
    """Decoupled live pipeline: capture (already async), inference in a worker
    thread, presentation on the main thread. Uses a latest-frame policy
    (queue size 1) so stale frames are dropped instead of building latency.

    Thread-safe and deadlock-free: a stop event cleanly halts the worker; on
    source change / camera loss the worker re-syncs to the latest frame. UI
    events (waitKey) cannot stall inference because they run on the main thread
    while inference runs concurrently.
    """
    source_imgs = find_images_from_path(source)

    pic_a = source_imgs[0]
    img_a_whole = cv2.imread(pic_a)
    change_option(img_a_whole)

    cap.start()
    cv2.namedWindow("cam", cv2.WINDOW_GUI_NORMAL)
    cv2.moveWindow("cam", 500, 250)
    cv2.setMouseCallback("cam", lambda e, x, y, f, p: _on_derma_mouse(e, x, y, f, process_image))

    state = {
        "frame": None,
        "result": None,
        "frame_idx": 0,
        "fps": 0.0,
        "fps_hist": [],
        "stop": False,
        "lock": threading.Lock(),
        "src_idx": 0,
        "latency_ms": 0.0,
    }

    scope = getattr(getattr(process_image, "__self__", None), "fluxscope", None)
    show_scope = os.environ.get("DOT_FLUXSCOPE_OVERLAY", "on").lower() == "on"
    if scope:
        scope.reset()
    state["panel"] = ()
    camera_health = getattr(cap, "raise_if_terminal", None)
    accepts_capture = getattr(cap, "accepts_timestamp", None)
    prepare_frame = getattr(cap, "prepare_frame", None) or (lambda frame: cv2.flip(frame, 1))

    def worker():
        last_panel = 0.0
        last_sequence = 0
        while not state["stop"]:
            ret, frame, sequence, captured = cap.read_after(last_sequence, timeout=.05)
            if not ret:
                continue
            last_sequence = sequence
            if accepts_capture and not accepts_capture(captured):
                continue
            frame = prepare_frame(frame)
            t_start = _time.perf_counter()
            if scope:
                scope.begin(sequence, captured, camera=True)
            try:
                r = process_image(frame, crop_size=crop_size, **kwargs)
                r = post_process_image(r, **kwargs)
            except Exception:
                if scope:
                    scope.face_count = 0
                    scope.count["processing_errors"] += 1
                r = frame  # on failure, prefer the real frame over a frozen fake
            latency = (_time.perf_counter() - t_start) * 1000.0
            with state["lock"]:
                if scope:
                    scope.finish()
                    state["packet"] = sequence, captured
                    if _time.perf_counter() - last_panel >= 1:
                        state["panel"] = scope.panel()
                        last_panel = _time.perf_counter()
                state["result"] = r
                state["frame_idx"] += 1
                state["latency_ms"] = latency
                state["fps_hist"].append(_time.perf_counter())
                if len(state["fps_hist"]) >= 10:
                    dt = state["fps_hist"][-1] - state["fps_hist"][0]
                    state["fps"] = (len(state["fps_hist"]) - 1) / max(dt, 1e-3)
                    state["fps_hist"] = state["fps_hist"][-1:]

    t = threading.Thread(target=worker, daemon=True)
    t.start()

    try:
        while True:
            if camera_health:
                camera_health()
            key = cv2.waitKey(1)
            opt = getattr(process_image, "__self__", None)
            if key == ord("a") or getattr(opt, "_ocular_panel", None) is not None:
                handle_panel(opt, key)
            if key == ord("q"):
                break
            elif key == ord("i"):
                if scope:
                    show_scope = not show_scope
                else:
                    show_fps = not show_fps
            elif key in (ord("["), ord("-")):
                _adjust_crease_smooth(process_image, -0.05)
            elif key in (ord("]"), ord("=")):
                _adjust_crease_smooth(process_image, +0.05)
            elif key == ord("c"):
                _toggle_crease_smooth(process_image)
            elif key == ord(","):
                _adjust_philtrum_shorten(process_image, -0.005)
            elif key == ord("."):
                _adjust_philtrum_shorten(process_image, 0.005)
            elif key == ord("p"):
                _toggle_philtrum_debug(process_image)
            elif key == ord("u"):
                _adjust_lip_upper(process_image, 0.01)
            elif key == ord("j"):
                _adjust_lip_upper(process_image, -0.01)
            elif key == ord("l"):
                _toggle_lip_debug(process_image)
            elif key == ord("g"):
                _toggle_derma(process_image)
            elif key == ord("f"):
                _toggle_derma_debug(process_image)
            elif key == ord("r"):
                _toggle_trachea(process_image)
            elif key == ord("t"):
                _toggle_trachea_register(process_image)
            elif key == ord("d"):
                _toggle_derma_register(process_image)
            elif key == ord("n"):
                _derma_radius(process_image, 0.85)
            elif key == ord("m"):
                _derma_radius(process_image, 1.18)
            elif key in (13, 10):
                _opt, _teng = _trachea_engine(process_image)
                if _teng is not None and _teng.provisional is not None:
                    _teng.confirm()
                    print(f"[trachea] {_teng.status}")
                else:
                    _derma_confirm(process_image)
            elif key == 27:
                _opt, _teng = _trachea_engine(process_image)
                if _teng is not None and _teng.provisional is not None:
                    _teng.cancel()
                else:
                    _derma_cancel(process_image)
            elif key == ord("x"):
                _derma_delete_nearest(process_image)
            elif key == ord("k"):
                _toggle_limb(process_image)
            elif key == ord("h"):
                _toggle_limb_debug(process_image)
            elif key == ord("b"):
                _toggle_void_calib(process_image)
            elif key == ord("v"):
                _toggle_void_debug(process_image)
            elif key == ord("e"):
                _toggle_limb_pick(process_image)
            elif key == ord("o"):
                _cycle_limb_compare(process_image)
            elif key == ord("w"):
                _wipe_voidplate(process_image)
            elif 48 < key < 58:
                idx = min(key - 49, len(source_imgs) - 1)
                state["src_idx"] = idx
                pic_a = source_imgs[idx]
                img_a_whole = cv2.imread(pic_a)
                change_option(img_a_whole, **kwargs)
            with state["lock"]:
                r = state["result"]
                fps = state["fps"]
                latency = state["latency_ms"]
                frame_idx = state["frame_idx"]
                packet = state.get("packet")
                panel = state["panel"]
            if r is not None:
                if scope and show_scope:
                    r = _draw_flux_panel(r, panel)
                _opt = _crease_smooth_opt(process_image)
                _cs = getattr(_opt, "crease_smooth", None)
                # show FPS overlay when requested
                if show_fps and not scope:
                    info = f"FPS: {fps:.1f}  latency: {latency:.0f}ms  frame: {frame_idx}"
                    if _cs:
                        info += f"  cs:{_cs:.2f}"
                    cv2.putText(r, info, (10, 25), cv2.FONT_HERSHEY_SIMPLEX,
                                0.6, (0, 255, 0), 1, cv2.LINE_AA)
                # debug overlay: additional diagnostics
                if kwargs.get("debug_overlay", False):
                    info = f"FPS:{fps:.1f} | {latency:.0f}ms | f:{frame_idx}"
                    if _cs:
                        info += f" | cs:{_cs:.2f}"
                    cv2.putText(r, info, (10, 50), cv2.FONT_HERSHEY_SIMPLEX,
                                0.6, (0, 255, 255), 1, cv2.LINE_AA)
                r = _draw_philtrum_debug(r, process_image)
                r = _draw_lip_debug(r, process_image)
                r = ocular_preview(r, opt)
                r = _draw_derma_debug(r, process_image)
                r = _draw_trachea_debug(r, process_image)
                r = _draw_limb_overlay(r, process_image)
                cv2.imshow("cam", draw_arm_panel(r, opt))
                if scope and packet:
                    with state["lock"]:
                        scope.present("preview", captured=packet[1], sequence=packet[0])
            else:
                ret, frame = cap.read()
                if ret:
                    cv2.imshow("cam", draw_arm_panel(prepare_frame(frame), opt))
    finally:
        state["stop"] = True
        t.join(timeout=2.0)
        cap.stop()
        eye_panel = getattr(getattr(process_image, "__self__", None), "_ocular_panel", None)
        if eye_panel is not None:
            eye_panel.close()
        cv2.destroyAllWindows()
