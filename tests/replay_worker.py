"""Test-only process entry point; uses the packaged worker and real RC3 inference."""
import json
import os
import sys
from pathlib import Path

edge_motion = "--edge-motion" in sys.argv
if edge_motion:
    sys.argv.remove("--edge-motion")

for arg in ("--worker-library", "--replay-target"):
    position = sys.argv.index(arg)
    value = Path(sys.argv[position + 1])
    del sys.argv[position:position + 2]
    if arg == "--worker-library":
        sys.path.insert(0, str(value))
    else:
        target_path = value


def arg_value(name, default):
    return int(sys.argv[sys.argv.index(name) + 1]) if name in sys.argv else default


import cv2
import numpy as np
import heartlink
import portal_worker

sys.path.append(str(Path(__file__).resolve().parent))
from verify_heartlink import replay_factory

target = cv2.imdecode(np.fromfile(target_path, dtype=np.uint8), cv2.IMREAD_COLOR)
width = arg_value("--width", 1280)
height = arg_value("--height", 720)
# The replay scene always matches the negotiated capture size exactly; the face
# patch scales with frame height so 1080p replays a proportionally larger face.
size = min(height - 80, int(height * 0.89))
patch = cv2.resize(target, (size, size))
scene = np.full((height, width, 3), 110, np.uint8)
y0, x0 = (height - size) // 2, (width - size) // 2
scene[y0:y0 + size, x0:x0 + size] = patch
real = heartlink.run


class EdgeMotion:
    """Sweeps the face patch around the frame edges with mild scale/rotation,
    stressing crop re-alignment near boundaries while cosmetic stages run."""
    def __init__(self, canvas, face):
        # The input already contains the centered target. Stamping another
        # face over that canvas makes the single-subject sweep a two-face test.
        self.canvas = np.full_like(canvas, canvas[0, 0])
        self.face = face
        self.h, self.w = canvas.shape[:2]

    def placement(self, dt):
        phase = dt * 0.45
        cx = self.w * (0.5 + 0.38 * np.cos(phase))
        cy = self.h * (0.5 + 0.38 * np.sin(phase * 0.7))
        scale = 0.75 + 0.25 * np.sin(phase * 1.3)
        angle = 12.0 * np.sin(phase * 0.9)
        return cx, cy, scale, angle

    def frame(self, dt):
        # Sweep clipped edges for 22 seconds. Return to the centered single
        # face for the timed blackout, recovery and live diagnostics checks.
        # The diagnostics assertion requires uninterrupted trackable input.
        if dt >= 22.0:
            return np.roll(scene, int(dt * 60) % 9, axis=1)
        cx, cy, scale, angle = self.placement(dt)
        edge = max(8, int(self.face.shape[0] * scale))
        matrix = cv2.getRotationMatrix2D(
            (self.face.shape[1] / 2, self.face.shape[0] / 2), angle, scale)
        warped = cv2.warpAffine(self.face, matrix, (edge, edge))
        canvas = self.canvas.copy()
        x, y = int(cx - edge / 2), int(cy - edge / 2)
        sx, sy = max(0, -x), max(0, -y)
        ex, ey = min(self.w, x + edge), min(self.h, y + edge)
        if ex > x + sx and ey > y + sy:
            canvas[y + sy:ey, x + sx:ex] = warped[sy:ey - y, sx:ex - x]
        return canvas

    def covered(self, dt):
        # Deterministic no-face occlusion: return a uniform background frame.
        # The moving patch may be partially or wholly outside the central
        # ellipse that used to be drawn here, so drawing an occlusion shape on
        # top of the scene could not prove the face was covered.  A uniform
        # frame contains no facial features at any patch position.
        return np.full_like(self.canvas, self.canvas[0, 0])


motion = EdgeMotion(scene, patch) if edge_motion else None

# FLUXFORM_REPLAY_PLAN lets --alpha2-test schedule multiple occlusion windows
# for the output-policy phase; absent, the classic single blackout runs.
plan = json.loads(os.environ.get("FLUXFORM_REPLAY_PLAN") or "null")
if plan:
    factory = replay_factory(scene, plan.get("blank_start"), plan.get("blank_end"),
        plan.get("disconnect_end"), plan["duration"],
        windows=[tuple(span) for span in plan.get("windows", [])] or None,
        motion=motion, trigger=plan.get("trigger"))
else:
    factory = replay_factory(scene, 8.0, 9.4, 10.4, 45.0, motion=motion)


def replay(*args):
    return real(*args, camera_factory=factory)


heartlink.run = replay
sys.exit(portal_worker.main())
