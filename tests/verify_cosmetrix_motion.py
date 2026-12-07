"""Moving-sequence COSMETRIX cache/protection qualification.

This test uses affine-moving facial imagery and correspondingly transformed
landmarks. It validates protection alignment and temporal behavior on moving
sequences and records whether increasing the legacy 24-entry quantized mask
cache to 96 entries preserves byte parity. The capacity experiment is evidence,
not authorization to change the production default.
"""
import json
from pathlib import Path
import sys

import cv2
import numpy as np

ROOT = Path(__file__).resolve().parents[1]
sys.path.insert(0, str(ROOT / "tests"))
sys.path.insert(0, str(ROOT / "engine"))
sys.path.insert(0, str(ROOT / "vendor" / "dot" / "src"))

import cosmetrix
import verify_cosmetrix as vc

CFG = {"cosmetrix_enabled": True, "complexion_foundation_enabled": True,
       "complexion_blush_enabled": True, "lip_color_enabled": True,
       "lip_color_opacity": 70, "eyeshadow_enabled": True,
       "eyebrow_enabled": True, "facial_hair_stubble_enabled": True,
       "facial_hair_stubble_density": 55, "facial_hair_stubble_opacity": 65}

# The explicit protection-mask oracle uses complexion only. Eye makeup can
# feather near the aperture and is not part of the protection restoration
# contract being validated here.
PROTECTION_CFG = {"cosmetrix_enabled": True,
                  "complexion_foundation_enabled": True,
                  "complexion_blush_enabled": True}


def affine_pose(points, shape, index):
    center = (points[33] + points[133] + points[263] + points[362]) / 4.0
    angle = 2.8 * np.sin(index * .19)
    scale = 1.0 + .018 * np.sin(index * .11 + .4)
    tx = 17.0 * np.sin(index * .23)
    ty = 9.0 * np.cos(index * .17)
    matrix = cv2.getRotationMatrix2D((float(center[0]), float(center[1])), angle, scale)
    matrix[0, 2] += tx
    matrix[1, 2] += ty
    moved = points.copy()
    xy = np.column_stack((points[:, :2], np.ones(len(points), dtype=np.float32))) @ matrix.T.astype(np.float32)
    moved[:, :2] = xy.astype(np.float32)
    # Small deterministic feature articulation/jitter stresses quantized keys
    # while preserving anatomically valid eye/mouth relationships.
    rng = np.random.RandomState(1000 + index)
    moved[:, :2] += (rng.randn(len(points), 2).astype(np.float32) * .12)
    opening = 3.0 + 2.0 * np.sin(index * .31)
    for lip_index in (13, 14, 17):
        moved[lip_index, 1] += opening
    moved[0, 1] -= opening * .25
    frame = cv2.warpAffine(vc.fixture_frame(), matrix, (shape[1], shape[0]),
                           flags=cv2.INTER_LINEAR, borderMode=cv2.BORDER_REPLICATE)
    return frame, moved


def protection_samples(frame, points):
    left = np.rint((points[159] + points[145]) * .5).astype(int)
    right = np.rint((points[386] + points[374]) * .5).astype(int)
    mouth = np.rint(points[list(cosmetrix.LIPS_INNER)].mean(axis=0)).astype(int)
    samples = []
    for name, (x, y) in (("left_eye", left), ("right_eye", right), ("mouth", mouth)):
        if 2 <= x < frame.shape[1] - 2 and 2 <= y < frame.shape[0] - 2:
            samples.append((name, (slice(y - 1, y + 2), slice(x - 1, x + 2))))
    return samples


def run_sequence(cap, frames, poses, cfg=None):
    engine = cosmetrix.CosmetrixEngine()
    engine._mask_cache = cosmetrix.MaskCache(cap=cap)
    engine.configure(CFG if cfg is None else cfg)
    outputs = []
    protection_failures = []
    # Stabilize the temporal confidence gain before recording sequence outputs;
    # otherwise cold-start gain ramp is misattributed to mask-cache reuse.
    for _ in range(16):
        engine.apply(frames[0].copy(), poses[0], True)
    for index, (frame, points) in enumerate(zip(frames, poses)):
        out = engine.apply(frame.copy(), points, True)
        outputs.append(out.copy())
        for name, region in protection_samples(frame, points):
            delta = np.abs(out[region].astype(np.int16) - frame[region].astype(np.int16))
            bad = not np.array_equal(out[region], frame[region])
            if bad:
                protection_failures.append((index, name, int(delta.max()), float(delta.mean())))
                break
    return engine, outputs, protection_failures


def diff_stats(a, b):
    delta = np.abs(a.astype(np.int16) - b.astype(np.int16))
    return {"max": int(delta.max()), "mean": float(delta.mean())}


def run():
    source = vc.fixture_frame()
    base = vc.fixture_landmarks()
    posed = [affine_pose(base, source.shape, i) for i in range(96)]
    frames = [item[0] for item in posed]
    poses = [item[1] for item in posed]
    engines = {}
    outputs = {}
    protection = {}
    for cap in (24, 96):
        engines[cap], outputs[cap], protection[cap] = run_sequence(cap, frames, poses)

    protection_engine, _protection_outputs, protection_failures = run_sequence(
        24, frames, poses, PROTECTION_CFG)

    mismatches = []
    for index, (a, b) in enumerate(zip(outputs[24], outputs[96])):
        if not np.array_equal(a, b):
            item = diff_stats(a, b)
            item["frame"] = index
            mismatches.append(item)

    # Temporal oracle: force exact repetition of the first pose after the moving
    # sequence and measure residual output change. Quantized mask reuse is not
    # required to be byte-identical, but it must remain visually seamless.
    temporal = {}
    for cap in (24,):
        engine = engines[cap]
        repeat_a = engine.apply(frames[0].copy(), poses[0], True)
        repeat_b = engine.apply(frames[0].copy(), poses[0], True)
        temporal[str(cap)] = {"repeat": diff_stats(repeat_a, repeat_b),
                              "sequence_start": diff_stats(outputs[cap][0], repeat_a)}

    result = {
        "frames": len(frames),
        "default_capacity": cosmetrix.MaskCache().cap,
        "cache_stats": {str(cap): {"hits": engines[cap]._mask_cache.hits,
                                   "misses": engines[cap]._mask_cache.misses,
                                   "error": engines[cap].last_error}
                         for cap in (24, 96)},
        "protection_failure_frames": protection_failures,
        "capacity_parity": {"mismatch_count": len(mismatches),
                            "max_channel_delta": max((x["max"] for x in mismatches), default=0),
                            "max_mean_delta": max((x["mean"] for x in mismatches), default=0.0),
                            "examples": mismatches[:8]},
        "temporal": temporal,
    }
    out_path = ROOT / "tests" / "generated" / "cosmetrix-motion-capacity.json"
    out_path.parent.mkdir(exist_ok=True)
    out_path.write_text(json.dumps(result, indent=2), encoding="utf-8")
    print(json.dumps(result, indent=2))

    failures = []
    def check(name, condition, detail=""):
        print(("PASS" if condition else "FAIL"), name, detail)
        if not condition:
            failures.append(name)
    check("production mask cache remains conservative", result["default_capacity"] == 24,
          "capacity %s" % result["default_capacity"])
    check("moving protection alignment", not protection_failures, str(protection_failures[:8]))
    check("moving renderer errors absent", engines[24].last_error is None, str(engines[24].last_error))
    check("exact repeated pose stable", temporal["24"]["repeat"]["max"] == 0,
          str(temporal["24"]["repeat"]))
    check("moving quantized reuse visually seamless", temporal["24"]["sequence_start"]["mean"] < .05,
          str(temporal["24"]["sequence_start"]))
    print("INFO wrote", out_path)
    return 2 if failures else 0


if __name__ == "__main__":
    sys.exit(run())
