"""Isolated local-files-only PGTFormer compatibility smoke test."""

import argparse
import hashlib
import json
import os
from pathlib import Path
import subprocess
import sys
import time

os.environ["HF_HUB_OFFLINE"] = "1"
os.environ["TRANSFORMERS_OFFLINE"] = "1"

import numpy as np


ROOT = Path(__file__).resolve().parents[1]


def digest(path):
    result = hashlib.sha256()
    with path.open("rb") as source:
        for chunk in iter(lambda: source.read(1024 * 1024), b""):
            result.update(chunk)
    return result.hexdigest()


def gpu_total_mib():
    try:
        output = subprocess.check_output([
            "nvidia-smi", "--query-gpu=memory.used,memory.total", "--format=csv,noheader,nounits"
        ], text=True, timeout=3, stderr=subprocess.DEVNULL)
        used, total = output.strip().splitlines()[0].split(",")[:2]
        return {"used_mib": int(used), "total_mib": int(total)}
    except Exception:
        return None


def verify_acquired_files(root):
    manifest_path = root / "acquisition.json"
    manifest = json.loads(manifest_path.read_text(encoding="utf-8"))
    rows = manifest["source_files"] + manifest["weight_files"]
    verified = []
    for row in rows:
        path = Path(row["path"])
        if not path.is_absolute():
            path = ROOT / path
        actual = digest(path)
        size = path.stat().st_size
        if actual != row["sha256"] or size != row["bytes"]:
            raise AssertionError(("acquired file mismatch", str(path), size, actual, row["sha256"]))
        verified.append({"path": str(path), "bytes": size, "sha256": actual})
    return manifest, verified


def tensor_digest(tensor):
    return hashlib.sha256(tensor.detach().cpu().contiguous().numpy().tobytes()).hexdigest()


def main():
    parser = argparse.ArgumentParser(description=__doc__)
    parser.add_argument("--benchmark-root", type=Path, default=ROOT / "artifacts/chronotrix/pgtformer-benchmark")
    parser.add_argument("--output", type=Path, default=ROOT / "artifacts/chronotrix/pgtformer-benchmark/evidence/pgtformer-smoke.json")
    parser.add_argument("--image", type=Path, default=ROOT / "tests/generated/art1.png")
    parser.add_argument("--runs", type=int, default=5)
    args = parser.parse_args()
    root = args.benchmark_root.resolve()
    args.output.parent.mkdir(parents=True, exist_ok=True)

    started_gpu = gpu_total_mib()
    manifest, verified_files = verify_acquired_files(root)
    sys.path.insert(0, str(root / "src"))

    import cv2
    import torch
    import torchvision
    import yaml
    import basicsr
    import timm
    import huggingface_hub
    import safetensors
    from safetensors.torch import load_file
    from archs.pgtformer_arch import PGTFormer

    if not torch.cuda.is_available():
        raise AssertionError("CUDA is unavailable in the isolated overlay")
    torch.manual_seed(1337)
    torch.backends.cudnn.deterministic = True
    torch.backends.cudnn.benchmark = False

    report = {
        "status": "started",
        "scope": "isolated local non-commercial benchmark smoke only; no production integration",
        "python": sys.version,
        "executable": sys.executable,
        "offline_environment": {"HF_HUB_OFFLINE": os.environ.get("HF_HUB_OFFLINE"), "TRANSFORMERS_OFFLINE": os.environ.get("TRANSFORMERS_OFFLINE")},
        "network_loading": "not used; local config and safetensors state dict only",
        "acquisition": {"status": manifest.get("status"), "commit": manifest.get("commit"), "hf_revision": manifest.get("hf_revision"), "verified_files": len(verified_files)},
        "versions": {
            "torch": torch.__version__, "torchvision": torchvision.__version__, "cuda": torch.version.cuda,
            "numpy": np.__version__, "opencv": cv2.__version__, "yaml": yaml.__version__,
            "basicsr": getattr(basicsr, "__version__", "unknown"), "timm": timm.__version__,
            "huggingface_hub": huggingface_hub.__version__, "safetensors": safetensors.__version__,
        },
        "gpu_before": started_gpu,
    }

    config_path = root / "weights/config.json"
    weights_path = root / "weights/model.safetensors"
    config = json.loads(config_path.read_text(encoding="utf-8"))
    construct_start = time.perf_counter()
    model = PGTFormer(**config)
    construct_seconds = time.perf_counter() - construct_start

    load_start = time.perf_counter()
    state = load_file(str(weights_path), device="cpu")
    incompatible = model.load_state_dict(state, strict=False)
    load_seconds = time.perf_counter() - load_start
    report["state_dict"] = {
        "checkpoint_keys": len(state), "model_keys": len(model.state_dict()),
        "missing_keys": list(incompatible.missing_keys), "unexpected_keys": list(incompatible.unexpected_keys),
        "exact": not incompatible.missing_keys and not incompatible.unexpected_keys,
    }
    if incompatible.missing_keys or incompatible.unexpected_keys:
        report["status"] = "failed"
        args.output.write_text(json.dumps(report, indent=2), encoding="utf-8")
        raise AssertionError(("checkpoint keys do not exactly match model", incompatible.missing_keys[:5], incompatible.unexpected_keys[:5]))

    cuda_start = time.perf_counter()
    model = model.cuda()
    model.eval()
    model.requires_grad_(False)
    torch.cuda.synchronize()
    cuda_seconds = time.perf_counter() - cuda_start
    report["architecture"] = {"class": type(model).__name__, "construction_ms": construct_seconds * 1000.0,
                              "parameter_count": int(sum(parameter.numel() for parameter in model.parameters())),
                              "upstream_train_override_returns_none": model.eval() is None,
                              "eval_mode_after_side_effect_call": not model.training}

    source = cv2.imread(str(args.image), cv2.IMREAD_COLOR)
    if source is None:
        raise AssertionError(("input image unreadable", str(args.image)))
    rgb = cv2.cvtColor(cv2.resize(source, (512, 512), interpolation=cv2.INTER_AREA), cv2.COLOR_BGR2RGB)
    frames = []
    for shift in (0, 3, -3):
        frames.append(np.roll(rgb, shift, axis=1))
    rgb_frames = np.ascontiguousarray(np.stack(frames).astype(np.float32) / 255.0)
    input_hash = hashlib.sha256(rgb_frames.tobytes()).hexdigest()

    def tensor_from(frames_array):
        return torch.from_numpy(np.ascontiguousarray(frames_array)).permute(0, 3, 1, 2).cuda()

    def infer(frames_array, w=1.0):
        data = tensor_from(frames_array)
        torch.cuda.synchronize()
        start = time.perf_counter()
        with torch.inference_mode():
            output = model(data, w=w)
        torch.cuda.synchronize()
        elapsed = time.perf_counter() - start
        center = output[0][1].detach()
        return center, elapsed

    allocated_before = torch.cuda.memory_allocated()
    torch.cuda.reset_peak_memory_stats()
    warm_center, warm_ms = infer(rgb_frames)
    timings = []
    center = warm_center
    for _ in range(args.runs):
        center, elapsed = infer(rgb_frames)
        timings.append(elapsed)
    repeat_center, repeat_elapsed = infer(rgb_frames)
    timings.append(repeat_elapsed)
    peak_allocated = torch.cuda.max_memory_allocated()
    peak_reserved = torch.cuda.max_memory_reserved()

    clipped = torch.clamp(center, 0, 1)
    output_array = clipped.detach().cpu().permute(1, 2, 0).numpy()
    if output_array.shape != (512, 512, 3) or output_array.dtype != np.float32 or not np.isfinite(output_array).all():
        raise AssertionError(("bad output tensor", output_array.shape, output_array.dtype, np.isfinite(output_array).all()))

    swapped_frames = np.ascontiguousarray(rgb_frames[:, :, :, ::-1])
    swapped_center, swapped_elapsed = infer(swapped_frames)
    swapped_array = torch.clamp(swapped_center, 0, 1).detach().cpu().permute(1, 2, 0).numpy()
    correct_mean = output_array.reshape(-1, 3).mean(axis=0)
    swapped_mean = swapped_array.reshape(-1, 3).mean(axis=0)
    input_mean = rgb_frames[0].reshape(-1, 3).mean(axis=0)
    swapped_input_mean = swapped_frames[0].reshape(-1, 3).mean(axis=0)

    contact = np.zeros((512, 1024, 3), np.uint8)
    input_bgr = cv2.cvtColor((np.clip(rgb_frames[0], 0, 1) * 255).astype(np.uint8), cv2.COLOR_RGB2BGR)
    output_bgr = cv2.cvtColor((np.clip(output_array, 0, 1) * 255).astype(np.uint8), cv2.COLOR_RGB2BGR)
    contact[:, :512] = input_bgr
    contact[:, 512:] = output_bgr
    contact_path = args.output.with_suffix(".input-output.png")
    cv2.imwrite(str(contact_path), contact)

    report.update({
        "status": "passed",
        "hashes": {
            "config_sha256": digest(config_path), "weights_sha256": digest(weights_path),
            "input_rgb_frames_sha256": input_hash, "output_center_float32_sha256": tensor_digest(clipped),
        },
        "initialization": {
            "construct_seconds": construct_seconds, "state_load_seconds": load_seconds,
            "cuda_transfer_seconds": cuda_seconds, "total_before_first_inference_seconds": construct_seconds + load_seconds + cuda_seconds,
        },
        "inference": {
            "shape": list(output_array.shape), "dtype": str(output_array.dtype),
            "min": float(output_array.min()), "max": float(output_array.max()),
            "warmup_seconds": warm_ms, "run_seconds": timings,
            "median_seconds": float(np.median(timings)), "mean_seconds": float(np.mean(timings)),
            "repeat_bitexact": bool(torch.equal(center, repeat_center)),
            "repeat_max_abs_delta": float((center - repeat_center).abs().max().item()),
        },
        "cuda_memory": {
            "allocated_before_inference_mib": allocated_before / 1048576,
            "peak_allocated_mib": peak_allocated / 1048576,
            "peak_allocated_delta_mib": (peak_allocated - allocated_before) / 1048576,
            "peak_reserved_mib": peak_reserved / 1048576,
        },
        "color_orientation_probe": {
            "input_mean_rgb": input_mean.tolist(), "correct_output_mean_rgb": correct_mean.tolist(),
            "swapped_input_mean_rgb": swapped_input_mean.tolist(), "swapped_output_mean_rgb": swapped_mean.tolist(),
            "swapped_vs_correct_center_mae": float(np.abs(swapped_array - output_array).mean()),
            "swapped_inference_seconds": swapped_elapsed,
            "interpretation": "explicit probe only; correct pipeline uses RGB float tensors and treats output as RGB",
        },
        "contact_sheet": str(contact_path),
        "gpu_after": gpu_total_mib(),
        "notes": ["system GPU measurements are whole-device telemetry, not process attribution", "throughput is compatibility smoke evidence on a non-exclusive desktop, not a controlled benchmark"],
    })
    args.output.write_text(json.dumps(report, indent=2), encoding="utf-8")
    print(json.dumps({"status": "passed", "report": str(args.output), "median_seconds": report["inference"]["median_seconds"], "state_exact": report["state_dict"]["exact"]}, indent=2))


if __name__ == "__main__":
    main()
