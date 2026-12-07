#!/usr/bin/env python3
"""Shared neck frame for modules that need a chin-relative neck axis.

Built from the face mesh already computed for the swap. It is not a second
neural tracker. The neck is not assumed to be rigid with the head: callers
compare a throat patch across frames for local motion. Disabled consumers
never construct this frame.
"""

from __future__ import annotations

import numpy as np

from dot.simswap.mediapipe.utils.mediapipe_landmarks import MediaPipeLandmarks

_LEFT = MediaPipeLandmarks.LEFT_EYE_OUTER
_RIGHT = MediaPipeLandmarks.RIGHT_EYE_OUTER
_CHIN = 152
_FOREHEAD = 10
_FACE_R = 234
_FACE_L = 454
_NOSE = 4
_LIP_TOP = 0
_LIP_BOT = 17
_MOUTH_L = 61
_MOUTH_R = 291


def neck_frame(landmarks):
    """Return a neck coordinate frame, or None.

    ``axis`` points toward the subject's anatomical right in the image the
    landmarks were measured on (including a mirrored preview). ``down``
    points from the eyes toward the chin and continues down the neck.
    Pose ``yaw`` is the nose's lateral offset in eye-distance units: near
    0 is frontal, larger values are turned.
    """
    pts = np.asarray(landmarks, dtype=np.float64)
    if pts.ndim != 2 or pts.shape[0] < 468 or pts.shape[1] < 2:
        return None
    if not np.isfinite(pts[:468, :2]).all():
        return None
    left = pts[_LEFT, :2].mean(axis=0)
    right = pts[_RIGHT, :2].mean(axis=0)
    eye_vec = right - left
    eye = float(np.linalg.norm(eye_vec))
    if eye < 8.0:
        return None
    axis = eye_vec / eye
    origin = (left + right) * 0.5
    down = np.array([axis[1], -axis[0]], dtype=np.float64)
    chin = pts[_CHIN, :2]
    if float(np.dot(chin - origin, down)) < 0.0:
        down = -down
    nose = pts[_NOSE, :2]
    yaw = abs(float(np.dot(nose - origin, axis))) / eye
    face_w = abs(float(np.dot(pts[_FACE_L, :2] - pts[_FACE_R, :2], axis)))
    lip_top = pts[_LIP_TOP, :2]
    lip_bot = pts[_LIP_BOT, :2]
    mouth_w = abs(float(np.dot(pts[_MOUTH_R, :2] - pts[_MOUTH_L, :2], axis)))
    mouth_open = float(np.dot(lip_bot - lip_top, down)) / max(mouth_w, 1.0)
    return {
        "pts": pts,
        "origin": origin,
        "axis": axis,
        "down": down,
        "eye": eye,
        "chin": chin,
        "forehead": pts[_FOREHEAD, :2],
        "yaw": float(yaw),
        "face_w": float(max(face_w, eye)),
        "mouth_open": float(mouth_open),
        "neck_width": float(max(face_w * 0.62, eye * 0.9)),
        "neck_height": float(max(eye * 1.15, 12.0)),
    }


def to_neck(frame, x, y):
    p = np.array([x, y], dtype=np.float64) - frame["origin"]
    eye = max(frame["eye"], 1.0)
    lat = float(np.dot(p, frame["axis"])) / eye
    ver = float(np.dot(p, frame["down"])) / eye
    return lat, ver


def from_neck(frame, lat, ver):
    eye = frame["eye"]
    return frame["origin"] + frame["axis"] * lat * eye + frame["down"] * ver * eye


def pose_weights(yaw):
    """Continuous frontal / oblique / profile weights. They sum to 1."""
    # yaw is nose offset / eye distance.
    frontal = float(1.0 - _smooth(yaw / 0.10))
    profile = float(_smooth((yaw - 0.14) / 0.10))
    oblique = float(max(0.0, 1.0 - frontal - profile))
    total = frontal + oblique + profile
    if total <= 1e-6:
        return 1.0, 0.0, 0.0
    return frontal / total, oblique / total, profile / total


def _smooth(t):
    t = float(np.clip(t, 0.0, 1.0))
    return t * t * (3.0 - 2.0 * t)
