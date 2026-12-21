"""Isolated local-file PGTFormer video benchmark worker; no production integration."""

import argparse
import hashlib
import json
import os
from pathlib import Path
import sys
import time

os.environ.setdefault("HF_HUB_OFFLINE", "1")
os.environ.setdefault("TRANSFORMERS_OFFLINE", "1")

import cv2
import numpy as np
import torch
from safetensors.torch import load_file


MODEL_SIZE = 512


def sha256(path):
    digest = hashlib.sha256()
    with open(path, "rb") as source:
        for chunk in iter(lambda: source.read(1024 * 1024), b""):
            digest.update(chunk)
    return digest.hexdigest()


def verify_acquisition(root):
    manifest_path = root / "acquisition.json"
    manifest = json.loads(manifest_path.read_text(encoding="utf-8"))
    if manifest.get("status") != "passed":
        raise AssertionError("benchmark acquisition manifest is not passed")
    rows = []
    workspace = root.parents[2]
    for row in manifest["source_files"] + manifest["weight_files"]:
        path = Path(row["path"])
        if not path.is_absolute():
            path = workspace / path
        actual = {"path": row["path"], "exists": path.is_file()}
        if path.is_file():
            actual.update(bytes=path.stat().st_size, sha256=sha256(path))
        actual["expected_bytes"] = row["bytes"]
        actual["expected_sha256"] = row["sha256"]
        actual["match"] = actual.get("bytes") == row["bytes"] and actual.get("sha256") == row["sha256"]
        rows.append(actual)
    missing = [row for row in rows if not row["match"]]
    if missing:
        raise AssertionError(("local benchmark files failed verification", missing[:3]))
    return manifest, rows


def load_model(root):
    src = str((root / "src").resolve())
    if src not in sys.path:
        sys.path.insert(0, src)
    from archs.pgtformer_arch import PGTFormer

    config = json.loads((root / "weights/config.json").read_text(encoding="utf-8"))
    model = PGTFormer(**config)
    state = load_file(str(root / "weights/model.safetensors"), device="cpu")
    incompatible = model.load_state_dict(state, strict=False)
    if incompatible.missing_keys or incompatible.unexpected_keys:
        raise AssertionError(("checkpoint keys do not exactly match model", incompatible.missing_keys[:5], incompatible.unexpected_keys[:5]))
    model = model.cuda()
    model.eval()
    model.requires_grad_(False)
    return model, len(state)


def rectangular_mask(side, rect, feather):
    fx0, fy0, fx1, fy1 = [float(value) for value in rect]
    axis = np.arange(side, dtype=np.float32)
    ax = np.clip(np.minimum((axis - (fx0 - feather)) / feather, ((fx1 + feather) - axis) / feather), 0.0, 1.0)
    ay = np.clip(np.minimum((axis - (fy0 - feather)) / feather, ((fy1 + feather) - axis) / feather), 0.0, 1.0)
    return (ay[:, None] * ax[None, :])[:, :, None]


def tensor_crop(frame, roi):
    x, y, side = int(roi["x"]), int(roi["y"]), int(roi["side"])
    crop = frame[y:y + side, x:x + side]
    rgb = cv2.cvtColor(crop, cv2.COLOR_BGR2RGB)
    return cv2.resize(rgb, (MODEL_SIZE, MODEL_SIZE), interpolation=cv2.INTER_LINEAR)


def segment_bounds(cut_before, index):
    start = index
    while start > 0 and not cut_before[start]:
        start -= 1
    end = index
    while end + 1 < len(cut_before) and not cut_before[end + 1]:
        end += 1
    return start, end


def main():
    parser = argparse.ArgumentParser(description=__doc__)
    parser.add_argument("manifest", type=Path)
    args = parser.parse_args()
    request = json.loads(args.manifest.read_text(encoding="utf-8"))
    root = Path(request["benchmark_root"]).resolve()
    acquisition, acquisition_rows = verify_acquisition(root)
    if not torch.cuda.is_available():
        raise AssertionError("CUDA is required for this benchmark worker")
    torch.backends.cudnn.deterministic = True
    torch.backends.cudnn.benchmark = False

    width, height, count = int(request["width"]), int(request["height"]), int(request["frame_count"])
    rois = request["rois"]
    cut_before = [bool(value) for value in request["cut_before"]]
    if len(rois) != count or len(cut_before) != count:
        raise AssertionError("ROI or cut metadata does not match the frame count")
    for roi in rois:
        if roi["x"] < 0 or roi["y"] < 0 or roi["x"] + roi["side"] > width or roi["y"] + roi["side"] > height:
            raise AssertionError(("ROI escapes the frame", roi))

    shape = (count, height, width, 3)
    input_frames = np.memmap(request["input_bgr"], dtype=np.uint8, mode="r", shape=shape)
    output_frames = np.memmap(request["output_bgr"], dtype=np.uint8, mode="w+", shape=shape)
    output_frames[:] = input_frames[:]
    output_frames.flush()

    load_started = time.perf_counter()
    model, checkpoint_keys = load_model(root)
    torch.cuda.synchronize()
    load_seconds = time.perf_counter() - load_started
    torch.cuda.reset_peak_memory_stats()
    allocated_before = torch.cuda.memory_allocated() / (1024 * 1024)

    batch_size = max(1, int(request.get("batch_size", 1)))
    w = float(request.get("w", 1.0))
    batch_crops, batch_meta = [], []
    batch_times = []
    frame_times = []
    window_rows = []

    def flush_batch():
        if not batch_meta:
            return
        started = time.perf_counter()
        array = np.stack(batch_crops).astype(np.float32) / 255.0
        tensor = torch.from_numpy(array).permute(0, 3, 1, 2).contiguous().cuda()
        with torch.inference_mode():
            restored = model(tensor, w=w)[0]
        torch.cuda.synchronize()
        elapsed = time.perf_counter() - started
        centers = restored[1::3].detach().float().clamp(0.0, 1.0).permute(0, 2, 3, 1).cpu().numpy()
        batch_times.append({"targets": len(batch_meta), "seconds": elapsed})
        for center, meta in zip(centers, batch_meta):
            target = meta["target"]
            roi = rois[target]
            x, y, side = int(roi["x"]), int(roi["y"]), int(roi["side"])
            rgb = np.rint(center * 255.0).astype(np.uint8)
            rgb = cv2.resize(rgb, (side, side), interpolation=cv2.INTER_AREA)
            restored_bgr = cv2.cvtColor(rgb, cv2.COLOR_RGB2BGR).astype(np.float32)
            original = np.asarray(input_frames[target, y:y + side, x:x + side], dtype=np.float32)
            face = [float(roi["face"][0] - x), float(roi["face"][1] - y),
                    float(roi["face"][2] - x), float(roi["face"][3] - y)]
            mask = rectangular_mask(side, face, float(request.get("feather", 10.0)))
            blended = np.rint(restored_bgr * mask + original * (1.0 - mask)).astype(np.uint8)
            output_frames[target, y:y + side, x:x + side] = blended
            frame_times.append({"target": target, "seconds": elapsed / len(batch_meta)})
        output_frames.flush()
        batch_crops.clear()
        batch_meta.clear()

    for target in range(count):
        start, end = segment_bounds(cut_before, target)
        previous = max(target - 1, start)
        following = min(target + 1, end)
        for source_index in (previous, target, following):
            batch_crops.append(tensor_crop(input_frames[source_index], rois[source_index]))
        batch_meta.append({"target": target, "previous": previous, "following": following,
                           "segment_start": start, "segment_end": end})
        window_rows.append(batch_meta[-1])
        if len(batch_meta) >= batch_size:
            flush_batch()
    flush_batch()

    output_frames.flush()
    times = [row["seconds"] for row in frame_times]
    result = {
        "status": "passed",
        "scope": "isolated local non-commercial benchmark worker; no production integration",
        "offline_environment": {"HF_HUB_OFFLINE": os.environ.get("HF_HUB_OFFLINE"), "TRANSFORMERS_OFFLINE": os.environ.get("TRANSFORMERS_OFFLINE")},
        "acquisition": {"commit": acquisition.get("commit"), "hf_revision": acquisition.get("hf_revision"), "verified_files": len(acquisition_rows)},
        "checkpoint_keys": checkpoint_keys,
        "frame_count": count,
        "width": width,
        "height": height,
        "w": w,
        "batch_size": batch_size,
        "input_sha256": sha256(request["input_bgr"]),
        "output_sha256": sha256(request["output_bgr"]),
        "model_load_seconds": load_seconds,
        "inference_seconds_total": float(sum(times)),
        "inference_seconds_mean": float(np.mean(times)),
        "inference_seconds_median": float(np.median(times)),
        "inference_seconds_p95": float(np.percentile(times, 95)),
        "inference_fps_mean": float(1.0 / np.mean(times)),
        "batch_times": batch_times,
        "windows": window_rows,
        "cut_before": [index for index, value in enumerate(cut_before) if value],
        "cuda_memory": {
            "allocated_before_inference_mib": allocated_before,
            "peak_allocated_mib": torch.cuda.max_memory_allocated() / (1024 * 1024),
            "peak_reserved_mib": torch.cuda.max_memory_reserved() / (1024 * 1024),
        },
        "roi": {"model_size": MODEL_SIZE, "resize_up": "cv2.INTER_LINEAR", "resize_down": "cv2.INTER_AREA", "mask": "rectangular feathered face mask"},
    }
    Path(request["result_json"]).write_text(json.dumps(result, indent=2), encoding="utf-8")
    print(json.dumps({"status": "passed", "result": request["result_json"], "output_sha256": result["output_sha256"],
                      "mean_seconds": result["inference_seconds_mean"], "peak_allocated_mib": result["cuda_memory"]["peak_allocated_mib"]}))


if __name__ == "__main__":
    main()
