"""Mouse controls drawn in the camera preview, outside the processed frame."""

from time import monotonic

import cv2


_ROWS = (("Upper arms", "upper_arm_thin"), ("Forearms", "forearm_thin"), ("Wrists", "wrist_thin"))
_TEXT = (238, 240, 248)
_MUTED = (178, 188, 205)
_BG = (25, 22, 22)
_BUTTON = (62, 52, 44)
_REPEAT_DELAY = 0.35
_REPEAT_INTERVAL = 0.08


def draw_arm_panel(frame, opt):
    if not hasattr(opt, "limb_enabled"):
        return frame
    opt._arm_size_hitboxes = None
    h, w = frame.shape[:2]
    if not opt.limb_enabled or w < 238 or h < 150:
        opt._arm_size_hold = None
        return frame

    right, top = w - 12, 12
    toggle = (right - 104, top, right, top + 27)
    out = frame.copy()
    if not getattr(opt, "_arm_size_open", False):
        opt._arm_size_hold = None
        _draw_box(out, toggle, _BUTTON)
        _text(out, "Arm size", right - 91, top + 18)
        opt._arm_size_hitboxes = (toggle, toggle, ())
        return out

    left = right - 216
    panel = (left, top, right, top + 133)
    _draw_box(out, panel, _BG)
    _draw_box(out, toggle, _BUTTON)
    _text(out, "Arm size", right - 91, top + 18)
    _text(out, "Thinning", left + 10, top + 18)
    hits = []
    for i, (label, name) in enumerate(_ROWS):
        y = top + 34 + i * 25
        attr = "limb_" + name
        minus = (right - 86, y, right - 64, y + 20)
        plus = (right - 29, y, right - 7, y + 20)
        for rect, sign, step in ((minus, "-", -1), (plus, "+", 1)):
            _repeat_if_held(opt, rect)
            _draw_box(out, rect, _BUTTON)
            _text(out, sign, rect[0] + 7, y + 14)
            hits.append((rect, name, step))
        _text(out, label, left + 10, y + 14)
        _text(out, f"{getattr(opt, attr):.0%}", right - 60, y + 14)
    if getattr(opt, "voidplate_calibrating", False):
        status = "Calibrating background"
    elif not getattr(opt, "voidplate_enabled", False) or (
        (getattr(opt, "_void_status", None) or {}).get("status") != "ready"
    ):
        status = "Press B to calibrate background"
    else:
        status = "Background plate ready"
    _text(out, status, left + 10, top + 124, _MUTED, 0.38)
    opt._arm_size_hitboxes = (panel, toggle, tuple(hits))
    return out


def handle_arm_panel_click(opt, event, x, y, flags):
    held = getattr(opt, "_arm_size_hold", None)
    if held is not None and (
        event == cv2.EVENT_LBUTTONUP
        or event == cv2.EVENT_MOUSEMOVE and (
            not flags & cv2.EVENT_FLAG_LBUTTON or not _contains(held[0], x, y)
        )
    ):
        opt._arm_size_hold = None
    hitboxes = getattr(opt, "_arm_size_hitboxes", None)
    if event not in (cv2.EVENT_LBUTTONDOWN, cv2.EVENT_LBUTTONDBLCLK):
        return False
    if not getattr(opt, "limb_enabled", False) or hitboxes is None:
        return False
    opt._arm_size_hold = None
    panel, toggle, buttons = hitboxes
    if not _contains(panel, x, y):
        return False
    if _contains(toggle, x, y):
        opt._arm_size_open = not getattr(opt, "_arm_size_open", False)
        return True
    for rect, name, step in buttons:
        if _contains(rect, x, y):
            delta = step * (5 if flags & cv2.EVENT_FLAG_SHIFTKEY else 1)
            _adjust_thinning(opt, name, delta)
            opt._arm_size_hold = (rect, name, delta, monotonic() + _REPEAT_DELAY)
            break
    return True


def _repeat_if_held(opt, button):
    held = getattr(opt, "_arm_size_hold", None)
    if held is None or held[0] != button:
        return
    rect, name, delta, due_at = held
    now = monotonic()
    if now >= due_at:
        _adjust_thinning(opt, name, delta)
        opt._arm_size_hold = (rect, name, delta, now + _REPEAT_INTERVAL)


def _adjust_thinning(opt, name, delta):
    from dot.simswap.util.limbtrix import ARM_THIN_LIMITS

    attr = "limb_" + name
    limit = round(100 * ARM_THIN_LIMITS[name])
    value = round(100 * getattr(opt, attr)) + delta
    setattr(opt, attr, max(0, min(limit, value)) / 100)


def _contains(rect, x, y):
    left, top, right, bottom = rect
    return left <= x <= right and top <= y <= bottom


def _draw_box(frame, rect, fill):
    cv2.rectangle(frame, rect[:2], rect[2:], fill, -1)


def _text(frame, label, x, y, color=_TEXT, scale=0.43):
    cv2.putText(frame, label, (x, y), cv2.FONT_HERSHEY_SIMPLEX, scale, color, 1, cv2.LINE_AA)
