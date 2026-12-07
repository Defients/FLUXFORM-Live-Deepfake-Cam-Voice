"""One camera consumer owns NEOTRIX state. Inference keeps its original owner."""

from collections import deque
from pathlib import Path
from time import perf_counter

import os
import cv2
import numpy as np

from dot.simswap.mediapipe.utils import face_align_ffhqandnewarc as face_align
from dot.simswap.mediapipe.utils.mediapipe_landmarks import MediaPipeLandmarks as LM

from . import appearance, fluxshadow

SHADOW_MODE = os.environ.get("DOT_FLUXSHADOW_MODE", "off")
SHADOW_STRENGTH = {"off": 0., "soft": .60, "strong": 1.}.get(SHADOW_MODE, 0.)
from .geometry import GeometryRejected, OVAL, transform, POSE_GUARD_MODE, pose_proxy, pose_guard_weight
from .settings import Settings, load


def alignment(points, crop_size, mode):
    lips = points[LM.LIPS_OUTER]
    anchors = np.array([points[LM.LEFT_EYE_OUTER].mean(axis=0),
                        points[LM.RIGHT_EYE_OUTER].mean(axis=0), points[LM.NOSE_TIP],
                        lips[np.argmin(lips[:, 0])], lips[np.argmax(lips[:, 0])]])
    # Solve the same orientation-preserving similarity fit against DOT's
    # templates as a batch. Avoid five separate small SVDs on the consumer.
    templates = (face_align.ffhq_src*crop_size/512 if mode == 'ffhq'
                 else face_align.src_map.astype(np.float64)*crop_size/112)
    origin = anchors.astype(np.float64).mean(axis=0)
    source = anchors-origin
    centers = templates.mean(axis=1)
    target = templates-centers[:, None, :]
    energy = np.sum(source*source)
    if not np.isfinite(energy) or energy <= 1e-8:
        raise GeometryRejected('alignment_rejected')
    a = (target[:, :, 0] @ source[:, 0]+target[:, :, 1] @ source[:, 1])/energy
    b = (target[:, :, 1] @ source[:, 0]-target[:, :, 0] @ source[:, 1])/energy
    linear = np.stack((a, -b, b, a), axis=1).reshape(-1, 2, 2)
    error = np.linalg.norm(source @ linear.transpose(0, 2, 1)-target, axis=2).sum(axis=1)
    best = int(np.argmin(error))
    if not np.isfinite(error[best]) or a[best]**2+b[best]**2 <= 1e-8:
        raise GeometryRejected('alignment_rejected')
    return np.column_stack((linear[best], centers[best]-linear[best] @ origin))


class LiveEngine:
    def __init__(self, path):
        self.path = Path(path)
        self.save_path = self.path
        if self.path.parent.name == 'neotrix' and self.path.parent.parent.name == 'configs':
            self.save_path = self.path.parent.parent / 'neotrix-user' / self.path.name
        self.settings = load(path)
        self.history = deque(maxlen=24)
        self.compare = self.debug = False
        self.panel = None
        self.black = None
        self.covered = False
        self.session = None
        self.sequence = 0
        self.reset_pending = True
        self.reset()

    def reset(self, reset_alignment=True):
        self.center = self.last_time = self.points = self.field = None
        self.gain = .35
        self.appearance_ok = False
        if reset_alignment:
            self.reset_pending = True

    def replace(self, settings):
        settings.validate()
        if settings != self.settings:
            self.history.append(self.settings)
            self.settings = settings
            self.reset()

    def undo(self):
        if self.history:
            self.settings = self.history.pop()
            self.reset()

    def active(self, section):
        return {} if self.compare else self.settings.effective(section)

    def metadata(self):
        return dict(profile=self.settings.data(), bypass=self.compare,
                    geometry=self.active('geometry'), appearance=self.active('appearance'),
                    geometry_stage=self.settings.geometry_stage, appearance_stage='after_refinements',
                    backend='cpu_opencv', pose_guard_mode=POSE_GUARD_MODE, shadow_mode=SHADOW_MODE,
                    additional_cuda_synchronizations=0)

    def begin(self, token, scope):
        capture_id, session, sequence, captured = token
        if self.session != (capture_id, session):
            self.session = (capture_id, session)
            self.reset()
            self.count(scope, 'capture_session_resets')
        if sequence <= self.sequence:
            raise RuntimeError('NEOTRIX received a repeated or out-of-order capture sequence')
        self.sequence = sequence
        self.covered = False
        self.points = self.field = None
        self.appearance_ok = False
        if scope is not None and scope.sample:
            scope.neotrix = self.metadata()
        return captured

    @staticmethod
    def count(scope, name):
        if scope is not None:
            scope.count['neotrix.'+name] += 1

    @staticmethod
    def record(scope, name, start):
        if start is not None:
            scope.samples['neotrix.'+name].append((perf_counter()-start)*1000)

    def prepare(self, frame, points, result, opt, captured, scope):
        if result is None:
            self.reset(reset_alignment=self.last_time is not None)
            self.count(scope, 'tracking_loss')
            return frame, points, result
        settings = self.settings
        strengths = self.active('geometry')
        self.points = points
        self.appearance_ok = points is not None and len(result[1]) == 1
        if not strengths or not self.appearance_ok:
            if strengths:
                self.count(scope, 'unsupported_tracking')
                self.reset(reset_alignment=self.last_time is not None)
            return frame, points, result
        sampled = scope is not None and scope.sample
        started = perf_counter() if sampled else None
        # Stabilize the contribution, never the points from the current frame.
        had_geometry = self.last_time is not None
        center = np.mean(points[[33, 263]], axis=0)
        dt = captured-self.last_time if self.last_time is not None else 0.
        if settings.temporal:
            if self.center is not None and 0 < dt < .25:
                speed = float(np.linalg.norm(center-self.center)) / dt
                tau = .09 if speed < 150 else .035
                self.gain += (1.-self.gain)*dt/(tau+dt)
            else:
                self.gain = .35
        else:
            self.gain = 1.
        self.center, self.last_time = center, captured
        self.record(scope, 'temporal', started)
        if settings.geometry_stage == 'post':
            return frame, points, result
        try:
            warped, mapped, field = self.warp(frame, points, strengths, scope)
            started = perf_counter() if sampled else None
            matrix = alignment(mapped, opt.crop_size, opt.detect_model.mode)
            self.record(scope, 'alignment', started)
        except GeometryRejected as error:
            self.count(scope, 'rejected.'+str(error))
            self.reset(reset_alignment=had_geometry)
            return frame, points, result
        except (cv2.error, ValueError, np.linalg.LinAlgError):
            self.count(scope, 'processing_errors')
            self.reset(reset_alignment=had_geometry)
            return frame, points, result
        self.count(scope, 'geometry_frames')
        self.points = mapped
        self.field = field if self.debug else None
        # SimSwap rewarps a crop from each matrix after affine stabilization.
        return warped, mapped, ([], [matrix])

    def warp(self, frame, points, strengths, scope):
        timings = {} if scope is not None and scope.sample else None
        warped, mapped, field, limited = transform(frame, points, strengths, self.gain,
                                                   self.settings.pose_adaptation, timings)
        if timings:
            for stage, duration in timings.items():
                scope.samples['neotrix.'+stage].append(duration)
        if POSE_GUARD_MODE == 'guarded' and self.settings.pose_adaptation:
            weight = pose_guard_weight(pose_proxy(points))
            self.count(scope, 'pose_guard_calls')
            if weight < .999:
                self.count(scope, 'pose_guard_attenuated')
            if weight <= .25:
                self.count(scope, 'pose_guard_strong')
        if limited:
            self.count(scope, 'foldover_limit')
        return warped, mapped, field

    def after_composite(self, frame, scope):
        points = self.points
        if self.settings.geometry_stage != 'post' or not self.appearance_ok:
            return frame, points
        strengths = self.active('geometry')
        if not strengths:
            return frame, points
        try:
            warped, self.points, field = self.warp(frame, points, strengths, scope)
        except GeometryRejected as error:
            self.count(scope, 'rejected.'+str(error))
        except (cv2.error, ValueError):
            self.count(scope, 'processing_errors')
        else:
            self.field = field if self.debug else None
            self.count(scope, 'geometry_frames')
            return warped, self.points
        # Downstream refinements keep the current, unwarped coordinate space.
        self.reset(reset_alignment=False)
        return frame, points

    def finish(self, frame, scope):
        if not self.appearance_ok:
            return frame
        if SHADOW_STRENGTH and not self.compare and self.settings.enabled:
            started = perf_counter() if scope is not None and scope.sample else None
            self.count(scope, 'shadow_calls')
            try:
                frame, changed = fluxshadow.apply(frame, self.points, SHADOW_STRENGTH)
            except (cv2.error, ValueError, TypeError):
                self.count(scope, 'shadow_errors')
            else:
                if changed:
                    self.count(scope, 'shadow_changed_frames')
                    if scope is not None:
                        scope.count['neotrix.shadow_changed_pixels'] += changed
                else:
                    self.count(scope, 'shadow_no_change')
            self.record(scope, 'shadow', started)
        strengths = self.active('appearance')
        if not strengths:
            return frame
        started = perf_counter() if scope is not None and scope.sample else None
        try:
            result = appearance.apply(frame, self.points, strengths)
        except GeometryRejected:
            self.count(scope, 'appearance_rejected')
            return frame
        except (cv2.error, ValueError):
            self.count(scope, 'processing_errors')
            return frame
        self.count(scope, 'appearance_frames')
        self.record(scope, 'appearance', started)
        return result

    def occluded(self, frame):
        self.covered = True
        if self.black is None or self.black.shape != frame.shape:
            self.black = np.zeros_like(frame)
            cv2.putText(self.black, 'Face tracking paused', (14, 25), cv2.FONT_HERSHEY_SIMPLEX,
                        .55, (201, 201, 217), 1, cv2.LINE_AA)
        return self.black

    def preview(self, frame, scope):
        if not self.debug or self.points is None:
            return frame
        started = perf_counter() if scope is not None and scope.sample else None
        out = frame.copy()
        cv2.polylines(out, [np.rint(self.points[list(OVAL)]).astype(np.int32)], True, (255, 155, 15), 1)
        for p in self.points[::5].astype(np.int32):
            cv2.circle(out, tuple(p), 1, (255, 155, 15), -1)
        if self.field is not None:
            x0, y0, x1, y1 = self.field.bounds
            cv2.rectangle(out, (x0, y0), (x1-1, y1-1), (45, 215, 255), 1)
            y, x = np.mgrid[y0:y1:14, x0:x1:14]
            nodes = np.column_stack((x.ravel(), y.ravel()))
            shifts = self.field.shift(nodes)
            for node, shift in zip(nodes, shifts):
                if np.linalg.norm(shift) >= .12:
                    end = np.rint(node-shift*3).astype(int)
                    cv2.arrowedLine(out, tuple(node), tuple(end), (210, 120, 255), 1, tipLength=.28)
        self.record(scope, 'debug_overlay', started)
        return out

    def set_compare(self, bypass):
        if bypass != self.compare:
            self.compare = bypass
            self.reset()

    def update_panel(self, key):
        if key == ord('z') and self.panel is None:
            from .panel import Panel
            self.panel = Panel(self)
        if self.panel:
            self.panel.window.update()
