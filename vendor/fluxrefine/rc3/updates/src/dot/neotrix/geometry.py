"""Bounded inverse displacement field shared by pixels and forward landmarks."""

from dataclasses import dataclass
import math
import os
from time import perf_counter

import cv2
import numpy as np


OVAL = (10, 338, 297, 332, 284, 251, 389, 356, 454, 323, 361, 288, 397,
        365, 379, 378, 400, 377, 152, 148, 176, 149, 150, 136, 172, 58,
        132, 93, 234, 127, 162, 21, 54, 103, 67, 109)
EYES = ((33, 133, 159, 145, 468, 105), (362, 263, 386, 374, 473, 334))


POSE_GUARD_MODE = os.environ.get('DOT_FLUXPOSE_MODE', 'off').lower()


def pose_guard_weight(yaw):
    # Nose-offset proxy, not a calibrated yaw angle.
    t = float(np.clip((abs(yaw)-.12)/.26, 0., 1.))
    return 1. - .90*t*t*(3.-2.*t)


def pose_proxy(points):
    midpoint = (points[33]+points[133]+points[362]+points[263]) * .25
    horizontal = (points[362]+points[263]-points[33]-points[133]) * .5
    distance = float(np.linalg.norm(horizontal))
    if distance < 18:
        raise GeometryRejected('eye_baseline')
    return abs(float((points[4]-midpoint) @ (horizontal/distance))) / distance


class GeometryRejected(ValueError):
    pass


@dataclass
class Field:
    bounds: tuple
    grid: np.ndarray

    def shift(self, points):
        x0, y0, x1, y1 = self.bounds
        gh, gw = self.grid.shape[:2]
        local = ((points - (x0, y0) + .5) * (gw / (x1 - x0), gh / (y1 - y0)) - .5)
        local = np.clip(local, (0, 0), (gw - 1, gh - 1))
        low = local.astype(np.int32)
        high = np.minimum(low + 1, (gw - 1, gh - 1))
        x, y = low.T
        u, v = high.T
        a, b = (local - low).T[:, :, None]
        return ((1-b) * ((1-a)*self.grid[y, x] + a*self.grid[y, u]) +
                b * ((1-a)*self.grid[v, x] + a*self.grid[v, u]))

    def forward(self, points):
        estimate = points.astype(np.float32, copy=True)
        # The gradient guard makes this inversion contractive in both axes.
        for _ in range(12):
            revised = points - self.shift(estimate)
            if np.max(np.abs(revised - estimate)) < .015:
                return revised.astype(np.float32)
            estimate = revised
        if np.max(np.abs(estimate + self.shift(estimate) - points)) > .06:
            raise GeometryRejected('landmark_inverse')
        return estimate.astype(np.float32)

    def warp(self, frame):
        x0, y0, x1, y1 = self.bounds
        width, height = x1-x0, y1-y0
        maps = cv2.resize(self.grid, (width, height), interpolation=cv2.INTER_LINEAR)
        maps[:, :, 0] += np.arange(width, dtype=np.float32)
        maps[:, :, 1] += np.arange(height, dtype=np.float32)[:, None]
        roi = frame[y0:y1, x0:x1]
        output = frame.copy()
        output[y0:y1, x0:x1] = cv2.remap(roi, maps, None, cv2.INTER_LINEAR,
                                           borderMode=cv2.BORDER_REPLICATE)
        return output


def landmarks_checked(points, shape):
    if points is None or points.ndim != 2 or points.shape[0] < 468 or points.shape[1] != 2:
        raise GeometryRejected('tracking_loss')
    if not np.isfinite(points).all():
        raise GeometryRejected('invalid_landmarks')
    height, width = shape[:2]
    lo, hi = points[list(OVAL)].min(axis=0), points[list(OVAL)].max(axis=0)
    span = hi - lo
    if (span.min() < 38 or np.any(lo < (1, 1)) or np.any(hi > (width-2, height-2)) or
            not .35 < span[0] / span[1] < 1.65):
        raise GeometryRejected('edge_or_pose')
    return lo, hi


def build_field(points, shape, values, gain=1., adapt_pose=True):
    lo, hi = landmarks_checked(points, shape)
    midpoint = (points[33]+points[133]+points[362]+points[263]) * .25
    horizontal = (points[362]+points[263]-points[33]-points[133]) * .5
    eye_distance = float(np.linalg.norm(horizontal))
    if eye_distance < 18:
        raise GeometryRejected('eye_baseline')
    horizontal /= eye_distance
    vertical = np.array([-horizontal[1], horizontal[0]], dtype=np.float32)
    face_height = float((points[152]-points[10]) @ vertical)
    if face_height < 38 or vertical[1] < .62:
        raise GeometryRejected('head_rotation')
    yaw = abs(float((points[4]-midpoint) @ horizontal)) / eye_distance
    if yaw > .46:
        raise GeometryRejected('head_rotation')
    if adapt_pose:
        gain *= float(np.clip((.42-yaw)/.30, .14, 1))
    amounts = {key: amount*gain for key, amount in values.items()}
    extent = max(12, round(face_height*.085))
    x0, y0 = np.maximum(np.floor(lo).astype(int)-extent, 0)
    x1, y1 = np.minimum(np.ceil(hi).astype(int)+extent+1, shape[:2][::-1])
    width, height = x1-x0, y1-y0
    gw, gh = min(128, max(12, math.ceil(width/5))), min(128, max(12, math.ceil(height/5)))
    x = ((np.arange(gw, dtype=np.float32)+.5)*(width/gw) + x0-.5)[None, :]
    y = ((np.arange(gh, dtype=np.float32)+.5)*(height/gh) + y0-.5)[:, None]
    grid = np.zeros((gh, gw, 2), dtype=np.float32)

    def amount(key):
        return amounts.get(key, 0.)

    def lobe(center, rx, ry, sx=0., sy=0., tx=0., ty=0., roundness=0.):
        if not any((sx, sy, tx, ty, roundness)):
            return
        dx, dy = x-center[0], y-center[1]
        u = dx*horizontal[0]+dy*horizontal[1]
        v = dx*vertical[0]+dy*vertical[1]
        rx, ry = max(9., rx), max(9., ry)
        weight = np.maximum(0., 1.-(u/rx)**2-(v/ry)**2)**2
        du = weight*(u*sx+tx)
        dv = weight*(v*(sy+roundness*np.maximum(0., 1-np.abs(u)*2/rx))+ty)
        grid[:, :, 0] -= du*horizontal[0]+dv*vertical[0]
        grid[:, :, 1] -= du*horizontal[1]+dv*vertical[1]

    for side, (corner, inner, top, bottom, iris, brow) in zip((-1, 1), EYES):
        center = (points[corner]+points[inner])*.5
        w = float(np.linalg.norm(points[corner]-points[inner]))
        aperture = abs(float((points[top]-points[bottom]) @ vertical)) / max(1., w)
        open_weight = float(np.clip((aperture-.06)/.17, 0, 1))
        lobe(center, w*1.10, w*.67, sx=.32*amount('eye_width'),
             sy=.49*open_weight*amount('eye_height'),
             tx=side*eye_distance*.050*amount('eye_spacing'),
             roundness=.37*open_weight*amount('eye_roundness'))
        if len(points) >= 478:
            scale = .31*open_weight*amount('iris_scale')
            iris_radius = max(2., float(np.linalg.norm(points[iris]-points[iris+1])))
            lobe(points[iris], iris_radius*2.3, iris_radius*2.0, sx=scale, sy=scale)
        lobe(points[brow], w, w*.55, sy=.20*amount('eyebrow_geometry'),
             ty=-face_height*.027*amount('eyebrow_geometry'))

    depth, breadth = face_height, eye_distance
    lobe((points[98]+points[327])*.5, breadth*.54, depth*.14, sx=.48*amount('nose_width'))
    lobe((points[4]+points[168])*.5, breadth*.42, depth*.22,
         sy=.34*amount('nose_length'),
         ty=-depth*.055*amount('midface_compression'))
    mouth_open = abs(float((points[13]-points[14]) @ vertical)) / breadth
    expression = float(np.clip(1.-mouth_open*4, .25, 1))
    for side, cheek, jaw, temple in ((-1, 50, 172, 127), (1, 280, 397, 356)):
        lobe(points[cheek], breadth*.42, depth*.22, sx=.27*amount('cheek_volume'),
             sy=.17*amount('cheek_volume'), ty=-depth*.047*amount('cheek_contour'))
        lobe(points[jaw], breadth*.61, depth*.25,
             tx=side*breadth*(.087*amount('jaw_width')-.058*amount('jaw_taper')),
             ty=-depth*.054*amount('lower_face_compression')*expression)
        lobe(points[temple], breadth*.34, depth*.24,
             tx=side*breadth*.074*amount('temples'))
    lobe((points[149]+points[378])*.5, breadth*.73, depth*.17, sx=.29*amount('chin_width'))
    lobe((points[152]+points[17])*.5, breadth*.55, depth*.25,
         sy=.25*amount('chin_curvature'),
         ty=depth*(.079*amount('chin_length')-.065*amount('lower_face_compression'))*expression)
    lobe((points[10]+midpoint)*.5, breadth*.62, depth*.22,
         ty=-depth*.054*amount('forehead'))

    polygon = np.rint((points[list(OVAL)]-(x0, y0)+.5) * (gw/width, gh/height)-.5).astype(np.int32)
    mask = np.zeros((gh, gw), dtype=np.float32)
    cv2.fillConvexPoly(mask, cv2.convexHull(polygon), 1.)
    mask = cv2.GaussianBlur(mask, (5, 5), .95, borderType=cv2.BORDER_CONSTANT)
    grid *= mask[:, :, None]
    # A hard zero band provides exact identity at the ROI seam and frame edge.
    grid[:2] = grid[-2:] = 0
    grid[:, :2] = grid[:, -2:] = 0
    dx = np.max(np.linalg.norm(np.diff(grid, axis=1), axis=2)) * gw/width
    dy = np.max(np.linalg.norm(np.diff(grid, axis=0), axis=2)) * gh/height
    norm = math.hypot(dx, dy)
    limited = norm > .48
    if limited:
        grid *= .48/norm
    if adapt_pose and POSE_GUARD_MODE == 'guarded':
        # Apply after the contraction cap so saturated fields also attenuate.
        grid *= pose_guard_weight(yaw)
    return Field((int(x0), int(y0), int(x1), int(y1)), grid), limited


def transform(frame, points, values, gain=1., adapt_pose=True, timings=None):
    if not values:
        return frame, points, None, False
    start = perf_counter() if timings is not None else 0
    field, limited = build_field(points, frame.shape, values, gain, adapt_pose)
    if timings is not None:
        now = perf_counter()
        timings['geometry'] = (now-start)*1000
        start = now
    mapped = field.forward(points)
    if timings is not None:
        now = perf_counter()
        timings['landmarks'] = (now-start)*1000
        start = now
    output = field.warp(frame)
    if timings is not None:
        timings['warp'] = (perf_counter()-start)*1000
    return output, mapped, field, limited
