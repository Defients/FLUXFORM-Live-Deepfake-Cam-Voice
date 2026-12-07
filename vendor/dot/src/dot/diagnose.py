#!/usr/bin/env python3
"""`dot --diagnose` implementation: reports environment, resolved model paths,
weight validation, device/dtype placement, and a one-frame smoke test of the
standard SimSwap 224 + GPEN-256 route without opening the live UI.
"""
from __future__ import annotations

import sys
from pathlib import Path

import cv2
import numpy as np
import torch
import yaml

from dot.safety import validate_weight


def _ok(m): print(f"  [OK]   {m}")
def _warn(m): print(f"  [WARN] {m}")
def _fail(m): print(f"  [FAIL] {m}")


def diagnose(config_path: str = "./configs/simswap.yaml",
             gpen_path: str = "saved_models/gpen",
             crop_size: int = 224) -> int:
    failures = 0
    repo = Path(__file__).resolve().parents[2]

    print("=== 1. Environment ===")
    print(f"  python      {sys.version.split()[0]}")
    print(f"  torch       {torch.__version__}")
    print(f"  cuda build  {torch.version.cuda}")
    print(f"  cuda avail  {torch.cuda.is_available()}")
    if torch.cuda.is_available():
        print(f"  gpu         {torch.cuda.get_device_name(0)}")
        print(f"  capability  {torch.cuda.get_device_capability(0)}")
        print(f"  cudnn       {torch.backends.cudnn.version()}")
    else:
        _warn("CUDA not available; GPU path disabled")
    import cv2 as _cv2
    print(f"  opencv      {_cv2.__version__}")

    print("\n=== 2. Config ===")
    with open(config_path) as f:
        cfg = yaml.safe_load(f)
    print(f"  config: {config_path}")
    print(f"  swap_type: {cfg.get('swap_type')}")
    print(f"  crop_size: {crop_size} ({'standard' if crop_size == 224 else 'HQ'})")

    print("\n=== 3. Model weights ===")
    checks = [
        (cfg.get("parsing_model_path"), 1.0, "parsing 79999_iter.pth"),
        (cfg.get("arcface_model_path"), 1.0, "arcface_checkpoint.tar"),
        (str(Path(cfg.get("checkpoints_dir")) / "people" / "latest_net_G.pth"), 1.0,
         "SimSwap latest_net_G.pth"),
        (str(Path(gpen_path) / "weights" / "GPEN-BFR-256.pth"), 1.0, "GPEN-BFR-256.pth"),
        (str(Path(gpen_path) / "weights" / "RetinaFace-R50.pth"), 1.0, "RetinaFace-R50.pth"),
    ]
    for rel, minmb, name in checks:
        p = rel if Path(rel).is_absolute() else str(repo / rel)
        ok, msg = validate_weight(p, expected_min_mb=minmb, expected_name=name)
        if ok:
            _ok(msg)
        else:
            _fail(msg)
            failures += 1

    print("\n=== 4. One-frame smoke test (standard SimSwap + GPEN-256, crop_native) ===")
    try:
        from dot.simswap import SimswapOption
        opt = SimswapOption(
            use_gpu=torch.cuda.is_available(),
            gpen_type="gpen_256", gpen_path=gpen_path,
            crop_size=crop_size, use_mask=True,
            gpen_route="crop_native", gpen_strength=0.6,
        )
        opt.create_model(
            parsing_model_path=cfg["parsing_model_path"],
            arcface_model_path=cfg["arcface_model_path"],
            checkpoints_dir=cfg["checkpoints_dir"],
            opt_crop_size=crop_size, opt_fp16=False,
        )
        # synthetic face-like frame is not detectable; use a repo public-domain
        # painting fixture if present, else a deterministic synthetic frame.
        fixture = repo / "data" / "mona.jpg"
        if fixture.exists():
            img = cv2.imread(str(fixture))
        else:
            img = np.zeros((480, 640, 3), np.uint8)
        opt.change_option(img)
        out = opt.process_image(img, use_cam=False)
        out = opt.post_process_image(out)
        opt.detect_model.close()
        finite = bool(np.isfinite(out).all())
        ok = isinstance(out, np.ndarray) and out.size > 0 and finite
        print(f"  output: shape={out.shape} dtype={out.dtype} "
              f"mean={out.mean():.1f} finite={finite}")
        if ok:
            _ok("smoke test passed (standard 224 + GPEN-256 crop_native)")
        else:
            _fail("smoke test produced invalid output")
            failures += 1
    except Exception as e:
        import traceback
        _fail(f"smoke test raised: {type(e).__name__}: {e}")
        print(traceback.format_exc())
        failures += 1

    print("\n=== RESULT ===")
    if failures == 0:
        print("  All checks passed.")
        return 0
    print(f"  {failures} failure(s).")
    return 1
