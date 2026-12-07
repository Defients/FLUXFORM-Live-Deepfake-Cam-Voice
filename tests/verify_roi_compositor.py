"""Direct visual-fidelity probe for FLUXCORE full vs roi_bucket compositing.

This test does not run SimSwap.  It feeds deterministic synthetic crops and
affine matrices directly into reverse2wholeimage, once with the production
full-frame compositor and once with roi_bucket, then compares the reassembled
full-frame outputs and the ROI counter evidence.
"""
import argparse
import json
import os
from pathlib import Path
import sys

import cv2
import numpy as np


def load_reverse_module(source):
    source = Path(source).resolve()
    sys.path.insert(0, str(Path(__file__).resolve().parent))
    from dot_test_shim import import_dot_module
    return import_dot_module(source, "dot.simswap.util.reverse2original")


def frame_pattern(width, height):
    y, x = np.mgrid[:height, :width]
    b = (x * 3 + y * 5) % 251
    g = (x * 7 + y * 2) % 241
    r = (x * 11 + y * 13) % 229
    frame = np.dstack((b, g, r)).astype(np.uint8)
    # Deterministic high-frequency detail makes affine-resampling differences
    # visible instead of letting flat colour hide them.
    checker = ((x // 3 + y // 3) % 2 * 37).astype(np.uint8)
    frame[:, :, 1] = np.clip(frame[:, :, 1].astype(np.int16) + checker, 0, 255).astype(np.uint8)
    return frame


def swapped_crop(crop_size):
    y, x = np.mgrid[:crop_size, :crop_size]
    cx = cy = crop_size / 2.0
    radial = np.sqrt((x - cx) ** 2 + (y - cy) ** 2) / (crop_size / 2.0)
    rgb = np.zeros((crop_size, crop_size, 3), dtype=np.float32)
    rgb[:, :, 0] = np.clip(0.90 - radial * 0.35 + (x % 9) / 255.0, 0, 1)
    rgb[:, :, 1] = np.clip(0.42 + (y % 11) / 255.0, 0, 1)
    rgb[:, :, 2] = np.clip(0.25 + radial * 0.45 + ((x + y) % 7) / 255.0, 0, 1)
    return rgb


def affine_centered(width, height, cx, cy, scale, angle, crop_size):
    """Frame->aligned-crop affine whose inverse places the crop centre at cx,cy."""
    theta = np.deg2rad(angle)
    rot = np.array([[np.cos(theta), -np.sin(theta)],
                    [np.sin(theta), np.cos(theta)]], dtype=np.float64) * scale
    center = np.array([crop_size / 2.0, crop_size / 2.0])
    translation = np.array([cx, cy], dtype=np.float64) - rot.dot(center)
    crop_to_frame = np.array([[rot[0, 0], rot[0, 1], translation[0]],
                              [rot[1, 0], rot[1, 1], translation[1]],
                              [0.0, 0.0, 1.0]], dtype=np.float64)
    frame_to_crop = np.linalg.inv(crop_to_frame)
    return frame_to_crop[:2].astype(np.float32)


def compare_outputs(full, roi, original, mat, crop_size, reverse):
    diff = np.abs(roi.astype(np.int16) - full.astype(np.int16))
    per_pixel_max = diff.max(axis=2)
    total = per_pixel_max.size
    bounds = reverse.roi_bounds(mat, crop_size, original.shape)
    exterior_exact = None
    exterior_changed = None
    if bounds is not None:
        x0, y0, x1, y1 = bounds
        outside = np.ones(original.shape[:2], dtype=bool)
        outside[y0:y1, x0:x1] = False
        exterior_changed = bool(np.any(roi[outside] != original[outside]))
        exterior_exact = not exterior_changed
    return {
        "mae_byte": float(diff.mean()),
        "max_byte_diff": int(diff.max()),
        "p99_byte_diff": float(np.percentile(diff, 99)),
        "different_pixel_ratio_gt2": float((per_pixel_max > 2).sum() / total),
        "different_pixel_ratio_gt8": float((per_pixel_max > 8).sum() / total),
        "conservative_bounds": list(bounds) if bounds is not None else None,
        "outside_conservative_support_exact": exterior_exact,
        "outside_conservative_support_changed": exterior_changed,
    }


def run_probe(source, output_path):
    import torch
    if not torch.cuda.is_available():
        raise RuntimeError("verify_roi_compositor requires CUDA because packed compositing is CUDA-only")
    reverse = load_reverse_module(source)
    crop_size = 224
    cases = []
    for width, height, label in ((1280, 720, "720p"), (1920, 1080, "1080p")):
        positions = [
            ("center", width * 0.50, height * 0.50, 1.00, 4.0),
            ("left_edge", width * 0.075, height * 0.48, 1.06, -7.0),
            ("right_edge", width * 0.925, height * 0.52, 0.92, 8.0),
            ("top_edge", width * 0.47, height * 0.075, 1.12, -11.0),
            ("bottom_edge", width * 0.53, height * 0.925, 0.86, 13.0),
            ("corner", width * 0.055, height * 0.075, 1.18, 17.0),
        ]
        for name, cx, cy, scale, angle in positions:
            cases.append((label + "_" + name, width, height, cx, cy, scale, angle))

    # Tolerance rationale: full compositing warps into an HxW tensor grid while
    # roi_bucket warps into a translated, bucket-shaped tensor grid.  The affine
    # is mathematically equivalent, but GPU bilinear sample rounding and final
    # float->uint8 truncation can move a sub-pixel boundary sample by a byte or
    # two.  The tolerance therefore requires very low mean error, allows at most
    # isolated <=8-byte samples, and requires exact preservation outside the
    # conservative support rectangle.  It is not a blanket bitwise-equality
    # waiver: >99.5% of pixels must differ by no more than 2 bytes.
    tolerance = {"mae_byte_max": 0.35, "p99_byte_diff_max": 2.0,
                 "max_byte_diff_max": 8, "different_pixel_ratio_gt2_max": 0.005,
                 "different_pixel_ratio_gt8_max": 0.0002}
    results = []
    failures = []
    for name, width, height, cx, cy, scale, angle in cases:
        original = frame_pattern(width, height)
        mat = affine_centered(width, height, cx, cy, scale, angle, crop_size)
        crop_bgr = cv2.warpAffine(original, mat, (crop_size, crop_size), borderValue=0.0)
        crop_rgb = cv2.cvtColor(crop_bgr, cv2.COLOR_BGR2RGB).astype(np.float32) / 255.0
        source_tensor = torch.from_numpy(crop_rgb).permute(2, 0, 1)[None].cuda()
        swap_rgb = swapped_crop(crop_size)
        swap_tensor = torch.from_numpy(swap_rgb).permute(2, 0, 1).cuda()
        outputs = {}
        counters = {}
        os.environ["DOT_FLUXCORE_COMPOSITE"] = "full"
        with torch.inference_mode():
            outputs["full_legacy"] = reverse.reverse2wholeimage(
                [source_tensor], [swap_tensor], [mat], crop_size, original,
                pasring_model=None, norm=None, use_mask=False, use_gpu=True,
                use_cam=True, feather_frac=0.06, packed=False)
        torch.cuda.synchronize()
        for mode in ("full", "roi_bucket"):
            os.environ["DOT_FLUXCORE_COMPOSITE"] = mode
            reverse._FLUXCORE_ROI_COUNTS.clear()
            with torch.inference_mode():
                outputs[mode] = reverse.reverse2wholeimage(
                    [source_tensor], [swap_tensor], [mat], crop_size, original,
                    pasring_model=None, norm=None, use_mask=False, use_gpu=True,
                    use_cam=True, feather_frac=0.06, packed=True)
            torch.cuda.synchronize()
            counters[mode] = dict(reverse._FLUXCORE_ROI_COUNTS)
        comparison = compare_outputs(outputs["full"], outputs["roi_bucket"], original,
                                     mat, crop_size, reverse)
        packed_comparison = compare_outputs(outputs["full_legacy"], outputs["full"], original,
                                            mat, crop_size, reverse)
        case_failures = []
        if packed_comparison["mae_byte"] > tolerance["mae_byte_max"]:
            case_failures.append("packed MAE above tolerance")
        if packed_comparison["p99_byte_diff"] > tolerance["p99_byte_diff_max"]:
            case_failures.append("packed p99 byte diff above tolerance")
        if packed_comparison["max_byte_diff"] > tolerance["max_byte_diff_max"]:
            case_failures.append("packed max byte diff above tolerance")
        if packed_comparison["different_pixel_ratio_gt2"] > tolerance["different_pixel_ratio_gt2_max"]:
            case_failures.append("packed too many pixels differ by more than 2 bytes")
        if packed_comparison["different_pixel_ratio_gt8"] > tolerance["different_pixel_ratio_gt8_max"]:
            case_failures.append("packed too many pixels differ by more than 8 bytes")
        if counters["roi_bucket"].get("roi_calls", 0) != 1:
            case_failures.append("roi_calls != 1")
        if counters["roi_bucket"].get("full_fallback_calls", 0) != 0:
            case_failures.append("unexpected full fallback")
        if counters["full"].get("roi_calls", 0) or counters["full"].get("full_fallback_calls", 0):
            case_failures.append("full compositor unexpectedly touched ROI counters")
        if comparison["mae_byte"] > tolerance["mae_byte_max"]:
            case_failures.append("MAE above tolerance")
        if comparison["p99_byte_diff"] > tolerance["p99_byte_diff_max"]:
            case_failures.append("p99 byte diff above tolerance")
        if comparison["max_byte_diff"] > tolerance["max_byte_diff_max"]:
            case_failures.append("max byte diff above tolerance")
        if comparison["different_pixel_ratio_gt2"] > tolerance["different_pixel_ratio_gt2_max"]:
            case_failures.append("too many pixels differ by more than 2 bytes")
        if comparison["different_pixel_ratio_gt8"] > tolerance["different_pixel_ratio_gt8_max"]:
            case_failures.append("too many pixels differ by more than 8 bytes")
        if comparison["outside_conservative_support_exact"] is not True:
            case_failures.append("outside conservative support changed")
        shape_buckets = {key[6:]: value for key, value in counters["roi_bucket"].items()
                         if key.startswith("shape_")}
        entry = {"case": name, "width": width, "height": height,
                 "affine": {"center": [cx, cy], "scale": scale, "angle_degrees": angle},
                 "comparison": comparison, "packed_comparison": packed_comparison, "counters": counters,
                 "roi_shape_buckets": shape_buckets, "failures": case_failures}
        results.append(entry)
        if case_failures:
            failures.append(name + ": " + ", ".join(case_failures))

    payload = {
        "result": "passed" if not failures else "failed",
        "probe": "reverse2wholeimage full vs roi_bucket, synthetic deterministic inputs",
        "use_mask": False, "use_cam": True, "packed": True, "crop_size": crop_size,
        "tolerance": tolerance,
        "tolerance_rationale": (
            "ROI and full compositing use mathematically equivalent affine coordinates, "
            "but GPU bilinear sampling is evaluated on different output tensor grids after "
            "ROI translation/bucketing and final byte truncation can shift isolated sub-pixel "
            "boundary samples. Exact bitwise equality is therefore not a valid expectation. "
            "The probe still requires MAE <=0.35 byte, p99 <=2 bytes, max <=8 bytes, at most "
            "0.5% pixels >2 bytes, at most 0.02% pixels >8 bytes, and byte-exact preservation "
            "outside the conservative support rectangle."),
        "cases": results,
        "failures": failures,
    }
    output_path = Path(output_path)
    output_path.parent.mkdir(parents=True, exist_ok=True)
    output_path.write_text(json.dumps(payload, indent=2), encoding="utf-8")
    print(json.dumps({"result": payload["result"], "cases": len(results),
                      "failures": failures, "json": str(output_path)}))
    return 0 if not failures else 2


def main():
    parser = argparse.ArgumentParser()
    parser.add_argument("--source", type=Path, required=True,
                        help="DOT package folder (src/dot)")
    parser.add_argument("--json", type=Path,
                        default=Path(__file__).resolve().parent / "generated" / "b2-verify-roi-compositor.json")
    args = parser.parse_args()
    try:
        return run_probe(args.source, args.json)
    except Exception as exc:
        args.json.parent.mkdir(parents=True, exist_ok=True)
        args.json.write_text(json.dumps({"result": "error", "error": repr(exc)}, indent=2),
                             encoding="utf-8")
        print(json.dumps({"result": "error", "error": repr(exc), "json": str(args.json)}))
        return 2


if __name__ == "__main__":
    sys.exit(main())
