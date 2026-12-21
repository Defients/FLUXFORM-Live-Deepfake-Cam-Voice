"""Pre-render subject-check adapter.

Lightweight sibling of transform.py: loads ONLY the vendored MediaPipe face
detector/aligner and the pinned ArcFace embedding network — never the swap
generator — so a validation pass costs seconds instead of a full pipeline
load. Detection, alignment crop size, embedding normalization and the
appearance signature are the same operations the render pipeline performs,
which is what makes the check predictive.

Wire protocol (binary, mirrors transform.py):
  stdin:  subjects.FRAME_REQUEST header + raw BGR frame of the descriptor size
  stdout: b"R" once ready, then per frame:
          struct "<I" face count, then per face:
            struct "<4i" padded landmark bounds (x0, y0, x1, y1)
            512 float32 embedding (normalized; zeros when unavailable)
            3 regions x 4 float32 appearance statistics (zeros when unavailable)
"""

import contextlib
import json
import struct
import sys
from pathlib import Path

sys.path.insert(0, str(Path(__file__).resolve().parent))

import numpy as np
from subjects import APPEARANCE_REGIONS, FRAME_REQUEST, appearance_signature

APPEARANCE_FLOATS = len(APPEARANCE_REGIONS) * 4


def load(settings):
    visual = Path(settings["visual_root"])

    import mediapipe  # real package must resolve before the vendored shadow exists
    sys.path.insert(0, str(visual / "vendor/dot/src"))
    sys.path.insert(0, str(visual / "vendor/dot/src/dot/simswap"))

    import cv2
    import torch
    import torch.nn.functional as F
    import torchvision.transforms as transforms
    from PIL import Image
    from dot.simswap.mediapipe.face_mesh import FaceMesh

    detector = FaceMesh(static_image_mode=True, max_num_faces=4, refine_landmarks=True,
                        min_detection_confidence=0.5, mode="None", persistent=True)

    # The pinned checkpoint is the whole pickled model; unpickling needs the
    # vendored models package as top-level 'models', which the simswap path
    # above provides. The real mediapipe is already cached in sys.modules, so
    # the path shadow it creates is harmless.
    arcface = visual / "vendor/dot/saved_models/simswap/arcface_model/arcface_checkpoint.tar"
    net = torch.load(str(arcface), map_location="cpu", weights_only=False)
    use_gpu = torch.cuda.is_available()
    if use_gpu:
        net = net.cuda()
    net.eval()

    transformer = transforms.Compose([
        transforms.ToTensor(),
        transforms.Normalize([0.485, 0.456, 0.406], [0.229, 0.224, 0.225]),
    ])

    def embed(crop_bgr):
        try:
            if crop_bgr is None or not crop_bgr.size:
                return None
            pil = Image.fromarray(cv2.cvtColor(crop_bgr, cv2.COLOR_BGR2RGB))
            tensor = transformer(pil)
            tensor = tensor.view(-1, tensor.shape[0], tensor.shape[1], tensor.shape[2])
            tensor = tensor.to("cuda" if use_gpu else "cpu")
            embedding = net(F.interpolate(tensor, size=(112, 112))).detach()
            embedding = embedding / embedding.norm(dim=1, keepdim=True).clamp_min(1e-12)
            return embedding[0].cpu().numpy().astype(np.float32)
        except Exception:
            return None

    return cv2, torch, detector, embed


def analyze(cv2, detector, embed, frame):
    """Detect, align and embed every face; returns list of
    (bounds, embedding, appearance) with embedding/appearance possibly None."""
    crop_size = 224
    detected = detector.get(frame, crop_size)
    if detected is None:
        return []
    crops, _ = detected
    # The tracker's click-resolution bounds come from the full 468-point
    # landmarks, not the 5 alignment keypoints. The vendored wrapper only
    # caches the first face's full set, so re-run the detector's own persistent
    # mediapipe instance for the complete per-face landmark arrays. Detection
    # is deterministic on identical input, so face ordering corresponds.
    mesh = detector._face_mesh
    full = None
    if mesh is not None:
        detection = mesh.process(cv2.cvtColor(frame, cv2.COLOR_BGR2RGB))
        if detection.multi_face_landmarks:
            height, width = frame.shape[:2]
            full = [np.array([[lm.x * width, lm.y * height] for lm in face.landmark],
                             dtype=np.float32) for face in detection.multi_face_landmarks]
    if full is None or len(full) < len(crops):
        return []
    height, width = frame.shape[:2]
    faces = []
    for index in range(len(crops)):
        crop = crops[index]
        embedding = embed(crop)
        signature = appearance_signature(cv2, np, crop)
        kps = full[index]
        low, high = kps.min(axis=0), kps.max(axis=0)
        w, h = high - low
        x0 = max(0, int(low[0] - w * .12))
        y0 = max(0, int(low[1] - h * .12))
        x1 = min(width, int(high[0] + w * .12) + 1)
        y1 = min(height, int(high[1] + h * .12) + 1)
        faces.append(((x0, y0, x1, y1), embedding, signature))
    return faces


def run(settings, wire):
    cv2, torch, detector, embed = load(settings)
    width, height = settings["size"]
    size = width * height * 3
    frame_request = FRAME_REQUEST
    reply_face = struct.Struct("<4i")
    source = sys.stdin.buffer
    wire.write(b"R")
    wire.flush()
    with torch.inference_mode():
        while True:
            header = source.read(frame_request.size)
            if not header:
                return
            payload = source.read(size)
            if len(payload) != size:
                return
            frame = np.frombuffer(payload, dtype=np.uint8).reshape(height, width, 3)
            try:
                faces = analyze(cv2, detector, embed, frame)
            except Exception:
                faces = []
            wire.write(struct.pack("<I", len(faces)))
            for bounds, embedding, signature in faces:
                wire.write(reply_face.pack(*bounds))
                vector = embedding if embedding is not None else np.zeros(512, dtype=np.float32)
                wire.write(memoryview(np.ascontiguousarray(vector, dtype=np.float32)))
                flat = []
                if signature is not None:
                    for region in signature:
                        flat.extend(float(v) for v in region)
                if len(flat) != APPEARANCE_FLOATS:
                    flat = [0.0] * APPEARANCE_FLOATS
                wire.write(memoryview(np.ascontiguousarray(flat, dtype=np.float32)))
            wire.flush()


if __name__ == "__main__":
    output = sys.stdout.buffer
    with contextlib.redirect_stdout(sys.stderr):
        run(json.loads(Path(sys.argv[1]).read_text(encoding="utf-8")), output)
