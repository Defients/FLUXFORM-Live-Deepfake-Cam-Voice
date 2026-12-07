#!/usr/bin/env python3
"""Shared limb frame for LIMBTRIX.

MediaPipe Pose (complexity 0, with its person mask) is used when this
install exposes ``mediapipe.solutions.pose``. Robust Video Matting is not
bundled: it would be a second full-frame network and a new weight download.
The pose mask is the foreground. Exposed skin is a separate chroma test.

Each segment carries its own axis. A horizontal squeeze is never applied
to an arm that is not horizontal. When a joint is missing, outside the
frame, or covered, that segment is marked and left alone.

The tracker is created only while a consumer is enabled. It is not safe to
run on a second thread beside another MediaPipe graph.
"""

from __future__ import annotations

from pathlib import Path

import numpy as np
import cv2

# MediaPipe Pose landmark indices. Left and right are the person's, which
# matches a mirrored preview because the preview is mirrored before tracking.
_JOINTS = {
    "left_shoulder": 11,
    "right_shoulder": 12,
    "left_elbow": 13,
    "right_elbow": 14,
    "left_wrist": 15,
    "right_wrist": 16,
    "left_pinky": 17,
    "right_pinky": 18,
    "left_index": 19,
    "right_index": 20,
    "left_hip": 23,
    "right_hip": 24,
}


class Segment:
    """One limb bone in image pixels."""

    def __init__(self, side, name, proximal, distal, confidence, occluded=False,
                 motion=0.0, reason=""):
        self.side = side
        self.name = name
        self.proximal = np.asarray(proximal, np.float64)
        self.distal = np.asarray(distal, np.float64)
        delta = self.distal - self.proximal
        length = float(np.linalg.norm(delta))
        self.length = length
        self.tracking_length = length
        self.cropped_wrist_hint = False
        if length < 1.0:
            self.axis = np.array([1.0, 0.0])
            self.perp = np.array([0.0, 1.0])
        else:
            self.axis = delta / length
            self.perp = np.array([-self.axis[1], self.axis[0]])
        self.confidence = float(confidence)
        self.occluded = bool(occluded)
        self.clipped_start = False
        self.clipped_end = False
        self.motion = float(motion)
        self.reason = reason
        self.stations = np.zeros(1, np.float64)
        self.hw_neg = np.zeros(1, np.float64)
        self.hw_pos = np.zeros(1, np.float64)
        self.open_neg = np.zeros(1, np.bool_)
        self.open_pos = np.zeros(1, np.bool_)
        self.visual_neg = self.hw_neg.copy()
        self.visual_pos = self.hw_pos.copy()
        self.hand = None
        self.n_missing = 0

    @property
    def key(self):
        return f"{self.side}_{self.name}"


class BodyState:
    def __init__(self, segments=None, foreground=None, pose_confidence=0.0,
                 pose_source="none", person_present=False, occluders=None):
        self.segments = list(segments or [])
        self.foreground = foreground
        self.pose_confidence = float(pose_confidence)
        self.pose_source = pose_source
        self.person_present = bool(person_present)
        self.occluders = list(occluders or [])


class BodyTracker:
    def __init__(self):
        self._pose = None
        self._pose_failed = False
        self._fail_reason = ""
        self.pose_ms = 0.0
        self._frame = 0
        self._pose_frame = 0
        self._pose_thumbnail = None
        self._cached_joints = None
        self._cached_fg = None
        self._prev_mid = {}
        self._frame_shape = None

    def close(self):
        pose = self._pose
        self._pose = None
        if pose is not None:
            close = getattr(pose, "close", None)
            if close:
                try:
                    close()
                except Exception as exc:
                    print(f"[limb] pose tracker cleanup: {exc}")

    def backend(self):
        if self._pose_failed:
            return "unavailable"
        if self._pose is not None:
            return "mediapipe_pose"
        return self._probe()

    def _probe(self):
        try:
            import mediapipe as mp
        except ImportError:
            self._pose_failed = True
            self._fail_reason = "mediapipe is not installed"
            return "unavailable"
        solutions = getattr(mp, "solutions", None)
        if solutions is None or not hasattr(solutions, "pose"):
            self._pose_failed = True
            self._fail_reason = "this mediapipe build has no solutions.pose"
            return "unavailable"
        return "mediapipe_pose"

    def update(self, frame, settings, joints=None, foreground=None, fresh=False):
        """Track one frame.

        ``joints`` skips the network. Values are ``(x, y, confidence)`` in
        pixels. Used by tests and by a caller that already has a pose.
        """
        self._frame += 1
        if joints is None:
            joints, fg, source, present = self._infer(frame, settings, fresh=fresh)
        else:
            fg = foreground
            source = "injected"
            present = bool(joints)
        if fg is None and frame is not None:
            fg = np.zeros(frame.shape[:2], np.float32)
        want_occluders = getattr(settings, "geom_active", lambda: False)()
        occluders = [] if want_occluders else None
        segments = segments_from_joints(
            joints or {}, frame.shape if frame is not None else (1, 1, 3),
            fg, settings, self._prev_mid, occluders,
        )
        for seg in segments:
            mid = 0.5 * (seg.proximal + seg.distal)
            self._prev_mid[seg.key] = mid
        conf = 0.0
        if joints:
            conf = float(np.mean([j[2] for j in joints.values()]))
        return BodyState(segments, fg, conf, source, present, occluders)

    def _infer(self, frame, settings, fresh=False):
        if frame is None:
            return {}, None, "none", False
        shape = frame.shape[:2]
        if self._frame_shape is not None and shape != self._frame_shape:
            self.close()
            self._cached_joints = None
            self._cached_fg = None
            self._prev_mid.clear()
        self._frame_shape = shape
        h, w = shape
        scale = min(1.0, 128.0 / max(h, w))
        thumbnail = cv2.cvtColor(
            cv2.resize(frame, (max(1, round(w * scale)), max(1, round(h * scale))),
                       interpolation=cv2.INTER_AREA),
            cv2.COLOR_BGR2GRAY,
        )
        interval = 3 if self._cached_joints else 2
        if not fresh and self._cached_joints is not None and self._frame - self._pose_frame < interval:
            difference = cv2.absdiff(thumbnail, self._pose_thumbnail)
            if np.count_nonzero(difference > 14) <= max(6, difference.size // 300):
                return self._cached_joints, self._cached_fg, "mediapipe_pose", bool(self._cached_joints)
        pose = self._ensure()
        if pose is None:
            return {}, None, "none", False
        import time
        h, w = frame.shape[:2]
        scale = 256.0 / max(h, w, 1)
        if scale < 1.0:
            small = cv2.resize(frame, (max(8, int(w * scale)), max(8, int(h * scale))))
        else:
            small = frame
        rgb = cv2.cvtColor(small, cv2.COLOR_BGR2RGB)
        t0 = time.perf_counter()
        try:
            result = pose.process(rgb)
        except Exception as exc:
            self._fail_reason = str(exc)
            self.close()
            self._cached_joints = None
            self._cached_fg = None
            self._prev_mid.clear()
            print(f"[limb] pose tracker reset after error: {exc}")
            pose = self._ensure()
            if pose is None:
                return {}, None, "none", False
            try:
                result = pose.process(rgb)
            except Exception as retry_exc:
                self._pose_failed = True
                self._fail_reason = str(retry_exc)
                self.close()
                print(f"[limb] pose tracking unavailable: {retry_exc}")
                return {}, None, "none", False
        self.pose_ms = (time.perf_counter() - t0) * 1000.0
        self._pose_frame = self._frame
        self._pose_thumbnail = thumbnail
        if result.pose_landmarks is None:
            self._cached_joints = {}
            self._cached_fg = np.zeros((h, w), np.float32)
            return {}, self._cached_fg, "mediapipe_pose", False
        joints = {}
        lms = result.pose_landmarks.landmark
        for name, index in _JOINTS.items():
            lm = lms[index]
            vis = float(getattr(lm, "visibility", 0.0) or 0.0)
            joints[name] = (float(lm.x) * w, float(lm.y) * h, vis)
        fg = np.zeros((h, w), np.float32)
        mask = getattr(result, "segmentation_mask", None)
        if mask is not None:
            fg = cv2.resize(np.asarray(mask, np.float32), (w, h), interpolation=cv2.INTER_LINEAR)
        elif float(np.max(fg)) < 0.05:
            # This build returned landmarks without a person mask. Exposed
            # skin is a weaker stand-in and does not cover sleeves.
            fg = chroma_foreground(frame)
        self._cached_joints = joints
        self._cached_fg = fg
        return joints, fg, "mediapipe_pose", True

    def _ensure(self):
        if self._pose_failed:
            return None
        if self._pose is not None:
            return self._pose
        if self._probe() != "mediapipe_pose":
            return None
        import mediapipe as mp
        # The installed MediaPipe wheel contains Full; Lite can require a download.
        model_dir = Path(mp.__file__).resolve().parent / "modules" / "pose_landmark"
        lite = model_dir / "pose_landmark_lite.tflite"
        full = model_dir / "pose_landmark_full.tflite"
        if not any(path.is_file() and path.stat().st_size > 0 for path in (lite, full)):
            self._pose_failed = True
            self._fail_reason = "No local MediaPipe Pose model"
            return None
        complexity = 0 if lite.is_file() and lite.stat().st_size > 0 else 1
        try:
            self._pose = mp.solutions.pose.Pose(
                static_image_mode=False,
                model_complexity=complexity,
                enable_segmentation=True,
                min_detection_confidence=0.5,
                min_tracking_confidence=0.5,
            )
        except Exception as exc:
            self._pose_failed = True
            self._fail_reason = str(exc)
            return None
        return self._pose


def segments_from_joints(joints, shape, foreground, settings, prev_mid=None, occluders=None):
    """Build upper arm, forearm, and wrist segments from joint pixels.

    The forearm stops at 78% of the elbow-to-wrist span. The wrist segment
    is the remainder, so the two widths do not edit the same pixels.
    """
    h, w = shape[:2]
    prev_mid = prev_mid or {}
    person = None
    if foreground is not None:
        person = np.asarray(foreground)
        if person.shape[:2] != (h, w):
            person = cv2.resize(person.astype(np.float32), (w, h))
        person = person > 0.5
    out = []
    shoulder_ok = (
        bool(getattr(settings, "shoulder", False))
        and _conf(joints, "left_shoulder") >= 0.7
        and _conf(joints, "right_shoulder") >= 0.7
    )
    if shoulder_ok:
        left = np.array(joints["left_shoulder"][:2], np.float64)
        right = np.array(joints["right_shoulder"][:2], np.float64)
        mid = 0.5 * (left + right)
        for side, end in (("left", left), ("right", right)):
            seg = _make(side, "shoulder", mid, end, min(_conf(joints, f"{side}_shoulder"), 1.0),
                        (h, w), person, prev_mid, settings)
            if seg is not None:
                seg.reason = "SHOULDER_EXPERIMENTAL"
                out.append(seg)
    for side in ("left", "right"):
        enabled = True
        if side == "left" and not getattr(settings, "left_arm", True):
            enabled = False
        if side == "right" and not getattr(settings, "right_arm", True):
            enabled = False
        if not enabled and occluders is None:
            continue
        sh = joints.get(f"{side}_shoulder")
        el = joints.get(f"{side}_elbow")
        wr = joints.get(f"{side}_wrist")
        upper = enabled and getattr(settings, "upper_arm", True)
        if sh is not None and el is not None and (upper or occluders is not None):
            seg = _make(side, "upper", sh[:2], el[:2], min(sh[2], el[2]),
                        (h, w), person, prev_mid, settings)
            if seg is not None:
                (out if upper else occluders).append(seg)
        if el is None or wr is None:
            continue
        elbow = np.array(el[:2], np.float64)
        wrist = np.array(wr[:2], np.float64)
        span = wrist - elbow
        conf = min(el[2], wr[2])
        # The offscreen wrist's visibility can drop while the elbow and most
        # of the sleeve remain visible. The renderer verifies this hint on RGB.
        wrist_out = not (0 <= wrist[0] < w and 0 <= wrist[1] < h)
        anchored = wrist_out and el[2] >= getattr(settings, "tracking_confidence", 0.8)
        forearm = enabled and getattr(settings, "forearm", True)
        if forearm or occluders is not None:
            seg = _make(side, "forearm", elbow, elbow + span * 0.78, conf,
                        (h, w), person, prev_mid, settings)
            if seg is not None:
                seg.cropped_wrist_hint = anchored and seg.n_missing <= 2 and seg.stations.size > 1
                seg.hand = _hand(side, joints, elbow, wrist)
                (out if forearm else occluders).append(seg)
        distal = enabled and getattr(settings, "wrist", True)
        if distal or occluders is not None:
            seg = _make(side, "wrist", elbow + span * 0.78, wrist, conf,
                        (h, w), person, prev_mid, settings)
            if seg is not None:
                seg.cropped_wrist_hint = anchored and seg.n_missing <= 2 and seg.stations.size > 1
                seg.hand = _hand(side, joints, elbow, wrist)
                (out if distal else occluders).append(seg)
    return out


def _conf(joints, name):
    item = joints.get(name)
    if item is None:
        return 0.0
    return float(item[2])


def _hand(side, joints, elbow, wrist):
    index = joints.get(f"{side}_index")
    forearm = wrist - elbow
    reach = float(np.linalg.norm(forearm))
    if index is not None and index[2] >= 0.3:
        tip = np.array(index[:2], np.float64)
        center = wrist + 0.55 * (tip - wrist)
        radius = max(12.0, 0.40 * float(np.linalg.norm(tip - wrist)))
        return center, radius
    if reach < 1.0:
        return None
    direction = forearm / reach
    return wrist + direction * 0.35 * reach, max(14.0, 0.22 * reach)


def _make(side, name, p0, p1, confidence, shape, person, prev_mid, settings):
    p0 = np.asarray(p0, np.float64)
    p1 = np.asarray(p1, np.float64)
    h, w = shape
    clipped = _clip_to_frame(p0, p1, w, h)
    if clipped is None:
        seg = Segment(side, name, p0, p1, 0.0, occluded=True, reason="LIMB_OUT_OF_FRAME")
        return seg
    a, b, frac = clipped
    visible = frac > 0.98
    full = float(np.linalg.norm(p1 - p0))
    seg = Segment(side, name, a, b, float(confidence), occluded=False, reason="" if visible else "LIMB_OUT_OF_FRAME")
    seg.tracking_length = full
    if not visible:
        seg.occluded = True
    seg.clipped_start = np.linalg.norm(a - p0) > 0.5
    seg.clipped_end = np.linalg.norm(b - p1) > 0.5
    if seg.length < 8.0:
        seg.occluded = True
        seg.reason = seg.reason or "LIMB_OCCLUDED"
        return seg
    key = seg.key
    if key in prev_mid:
        seg.motion = float(np.linalg.norm(0.5 * (a + b) - prev_mid[key]))
    if person is not None:
        _measure(seg, person)
    else:
        seg.reason = seg.reason or "LOW_POSE_CONFIDENCE"
        seg.confidence *= 0.25
    gate = float(getattr(settings, "tracking_confidence", 0.8))
    if seg.confidence < gate:
        seg.occluded = True
        seg.reason = seg.reason or "LOW_POSE_CONFIDENCE"
    if seg.n_missing > 0.55 * max(len(seg.stations), 1):
        seg.occluded = True
        seg.reason = "LIMB_OCCLUDED"
    # A jump this large is a reacquire, not a gesture we should slim through.
    if full > 1.0 and seg.motion > 0.45 * full and not getattr(settings, "auto_reacquire", True):
        seg.occluded = True
        seg.reason = "LOW_POSE_CONFIDENCE"
    return seg


def _clip_to_frame(p0, p1, w, h):
    """Return ``(a, b, visible_fraction)`` or None when the span misses the frame."""
    p0 = p0.copy()
    p1 = p1.copy()
    d = p1 - p0
    length = float(np.linalg.norm(d))
    if length < 1.0:
        inside = 0.0 <= p0[0] < w and 0.0 <= p0[1] < h
        return (p0, p1, 1.0 if inside else 0.0) if inside else None
    ts = [0.0, 1.0]
    for axis, limit in ((0, w - 1.0), (1, h - 1.0)):
        if abs(d[axis]) < 1e-6:
            if p0[axis] < 0.0 or p0[axis] > limit:
                return None
            continue
        for bound in (0.0, limit):
            t = (bound - p0[axis]) / d[axis]
            if 0.0 <= t <= 1.0:
                ts.append(float(t))
    ts = sorted(set(np.clip(ts, 0.0, 1.0)))
    best = None
    for t0, t1 in zip(ts, ts[1:]):
        if t1 - t0 < 1e-3:
            continue
        mid = p0 + d * (0.5 * (t0 + t1))
        if 0.0 <= mid[0] < w and 0.0 <= mid[1] < h:
            if best is None or (t1 - t0) > (best[1] - best[0]):
                best = (t0, t1)
    if best is None:
        return None
    a = p0 + d * best[0]
    b = p0 + d * best[1]
    return a, b, float(best[1] - best[0])


def _measure(seg, person):
    n = 17
    length = max(seg.length, 1.0)
    max_r = float(min(max(0.28 * length, 28.0), 120.0))
    stations = np.linspace(0.0, length, n)
    origins = seg.proximal + stations[:, None] * seg.axis
    directions = np.stack((-seg.perp, seg.perp))
    radii = np.arange(int(max_r) + 1, dtype=np.float64)
    positions = origins[None, :, None, :] + directions[:, None, None, :] * radii[None, None, :, None]
    hits, _ = _sample_mask(person, positions)
    first_empty = np.argmax(np.concatenate((~hits, np.ones((*hits.shape[:2], 1), bool)), axis=2), axis=2)
    edges = np.maximum(first_empty - 1, 0).astype(np.float64)
    outside = origins[None, :, :] + directions[:, None, :] * (edges + 6.0)[..., None]
    inside_mask, in_frame = _sample_mask(person, outside)
    opens = hits[:, :, 0] & in_frame & ~inside_mask
    hw_neg, hw_pos = edges
    open_neg, open_pos = opens
    missing = int(np.count_nonzero(hw_neg + hw_pos < 3.0))
    seg.stations = stations
    seg.hw_neg = hw_neg
    seg.hw_pos = hw_pos
    seg.open_neg = open_neg
    seg.open_pos = open_pos
    seg.visual_neg = hw_neg.copy()
    seg.visual_pos = hw_pos.copy()
    seg.n_missing = missing
    if missing > 0.55 * n:
        seg.confidence *= 0.4


def _sample_mask(mask, positions):
    """Round and sample all ray stations at once, treating off-frame as empty."""
    h, w = mask.shape
    x, y = np.moveaxis(np.rint(positions).astype(np.intp), -1, 0)
    valid = (0 <= x) & (x < w) & (0 <= y) & (y < h)
    return valid & mask[y.clip(0, h - 1), x.clip(0, w - 1)], valid


def chroma_foreground(frame):
    """Exposed-skin mask in YCrCb. Sleeves and the room are left out."""
    ycrcb = cv2.cvtColor(frame, cv2.COLOR_BGR2YCrCb)
    cr = ycrcb[:, :, 1]
    cb = ycrcb[:, :, 2]
    skin = (cr > 133) & (cr < 173) & (cb > 77) & (cb < 127)
    kernel = np.ones((3, 3), np.uint8)
    skin = cv2.morphologyEx(skin.astype(np.uint8), cv2.MORPH_OPEN, kernel)
    return skin.astype(np.float32)


