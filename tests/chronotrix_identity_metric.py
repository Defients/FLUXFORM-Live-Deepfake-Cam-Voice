"""ArcFace identity-similarity worker for CHRONOTRIX matched-clip evaluation."""

import argparse
import json
from pathlib import Path
import sys

import numpy as np


def load_model(root, device):
    vendor = Path(root) / "vendor/dot/src"
    sys.path.insert(0, str(vendor))
    import importlib
    import torch
    import types

    arcface = importlib.import_module("dot.simswap.models.arcface_models")
    package = types.ModuleType("models")
    package.__path__ = []
    package.arcface_models = arcface
    sys.modules.setdefault("models", package)
    sys.modules["models.arcface_models"] = arcface
    checkpoint = Path(root) / "vendor/dot/saved_models/simswap/arcface_model/arcface_checkpoint.tar"
    model = torch.load(str(checkpoint), map_location="cpu")
    model.to(device)
    model.eval()
    return torch, model


def sequence_embeddings(root, torch, model, package, device):
    vendor = Path(root) / "vendor/dot/src"
    sys.path.insert(0, str(vendor))
    import cv2
    import torch.nn.functional as F
    from PIL import Image
    from torchvision import transforms
    from dot.simswap.mediapipe.face_mesh import FaceMesh

    data = np.load(package)
    frames, indices = data["frames"], data["indices"]
    detector = FaceMesh(static_image_mode=True, max_num_faces=1, refine_landmarks=True,
                        min_detection_confidence=.5, mode="None", persistent=True)
    normalize = transforms.Compose([
        transforms.ToTensor(),
        transforms.Normalize([.485, .456, .406], [.229, .224, .225]),
    ])
    tensors, tensor_indices = [], []
    try:
        for frame, ordinal in zip(frames, indices):
            image = np.ascontiguousarray(frame)
            detected = detector.get(image, 224)
            if not detected or not detected[0]:
                continue
            crop = cv2.cvtColor(detected[0][0], cv2.COLOR_BGR2RGB)
            tensor = normalize(Image.fromarray(crop)).unsqueeze(0)
            tensor = F.interpolate(tensor, size=(112, 112))
            tensors.append(tensor)
            tensor_indices.append(int(ordinal))
    finally:
        detector.close()

    result = {}
    with torch.inference_mode():
        for start in range(0, len(tensors), 8):
            batch = torch.cat(tensors[start:start + 8]).to(device)
            embedding = model(batch)
            embedding = embedding / embedding.norm(dim=1, keepdim=True).clamp_min(1e-12)
            embedding = embedding.detach().cpu().numpy()
            for ordinal, row in zip(tensor_indices[start:start + 8], embedding):
                result[ordinal] = row
    return result, len(frames)


def main():
    parser = argparse.ArgumentParser(description=__doc__)
    parser.add_argument("manifest")
    parser.add_argument("result")
    args = parser.parse_args()
    request = json.loads(Path(args.manifest).read_text(encoding="utf-8"))
    root = request["visual_root"]
    sys.path.insert(0, str(Path(root) / "vendor/dot/src"))
    import torch
    device = torch.device("cuda" if request.get("device") == "cuda" and torch.cuda.is_available() else "cpu")
    torch, model = load_model(root, device)
    report = {"status": "passed", "device": str(device), "pairs": []}
    for pair in request["pairs"]:
        reference, reference_count = sequence_embeddings(root, torch, model, pair["reference"], device)
        candidate, candidate_count = sequence_embeddings(root, torch, model, pair["candidate"], device)
        common = sorted(set(reference) & set(candidate))
        rows = []
        for ordinal in common:
            cosine = float(np.sum(reference[ordinal] * candidate[ordinal]) /
                           (np.linalg.norm(reference[ordinal]) * np.linalg.norm(candidate[ordinal]) + 1e-12))
            rows.append({"frame": ordinal, "cosine": cosine})
        values = [row["cosine"] for row in rows]
        report["pairs"].append({
            "case": pair["case"], "variant": pair["variant"],
            "sampled_reference_frames": reference_count, "sampled_candidate_frames": candidate_count,
            "detected_reference_faces": len(reference), "detected_candidate_faces": len(candidate),
            "matched_frames": len(rows),
            "identity_cosine_mean": float(np.mean(values)) if values else None,
            "identity_cosine_min": float(np.min(values)) if values else None,
            "identity_cosine_p05": float(np.percentile(values, 5)) if values else None,
            "frames": rows,
        })
    Path(args.result).write_text(json.dumps(report, indent=2), encoding="utf-8")
    print(json.dumps({"status": report["status"], "pairs": len(report["pairs"]), "device": report["device"]}))


if __name__ == "__main__":
    main()
