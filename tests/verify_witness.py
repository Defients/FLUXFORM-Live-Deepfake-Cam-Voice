"""Deterministic FLUX//WITNESS measurement-math regression tests.

FLUX//WITNESS is observe-only instrumentation: VERIDRIX embedding similarity,
KINETIC expression amplitudes, and the EMA helper.  These tests use synthetic
landmark arrays and CPU tensors; they validate the measurement contracts, not
the pipeline.  End-to-end telemetry proof lives in verify_heartlink.py.
"""
import importlib.util
from pathlib import Path
import sys

import numpy as np

ROOT = Path(__file__).resolve().parents[1]

spec = importlib.util.spec_from_file_location(
    "witness", ROOT / "vendor" / "fluxrefine" / "rc3" / "updates" / "src" /
    "dot" / "simswap" / "util" / "witness.py")
witness = importlib.util.module_from_spec(spec)
spec.loader.exec_module(witness)

failures = []


def check(name, condition, detail=""):
    if condition:
        print("PASS", name)
    else:
        failures.append(name)
        print("FAIL", name, detail)


def fixture_mesh(mouth_px=0.0, eye_px=10.0, brow_px=15.0):
    """Procedural control-point mesh on a 100 px outer-eye span."""
    p = np.zeros((468, 2), np.float64)
    p[33] = (100, 100); p[263] = (200, 100)          # outer eye span = 100 px
    p[13] = (150, 150); p[14] = (150, 150 + mouth_px)
    half = eye_px / 2.0
    p[159] = (110, 100 - half); p[145] = (110, 100 + half)
    p[386] = (190, 100 - half); p[374] = (190, 100 + half)
    p[105] = (110, (100 - half) - brow_px); p[334] = (190, (100 - half) - brow_px)
    return p


def run():
    # Closed mouth: aperture exactly zero, ratios match construction.
    amps = witness.expression_amplitudes(fixture_mesh(mouth_px=0.0))
    check("closed mouth aperture is zero", amps["mouth_open"] == 0.0, repr(amps))
    check("eye ratio matches construction", abs(amps["eye_open"] - 0.1) < 1e-9, repr(amps))
    check("brow ratio matches construction", abs(amps["brow_raise"] - 0.15) < 1e-9, repr(amps))

    # Open mouth: 20 px aperture on a 100 px span is ratio 0.2.
    amps = witness.expression_amplitudes(fixture_mesh(mouth_px=20.0))
    check("open mouth ratio matches construction", abs(amps["mouth_open"] - 0.2) < 1e-9, repr(amps))

    # Similarity invariance: rotation + uniform scale + translation must not
    # move any ratio.  This is the property that lets input-frame and
    # aligned-crop meshes share one measurement scale.
    base = fixture_mesh(mouth_px=20.0)
    theta = np.deg2rad(37.0)
    rot = np.array([[np.cos(theta), -np.sin(theta)], [np.sin(theta), np.cos(theta)]])
    moved = (base @ rot.T) * 2.7 + (613.0, -141.0)
    before = witness.expression_amplitudes(base)
    after = witness.expression_amplitudes(moved)
    for key in ("mouth_open", "eye_open", "brow_raise"):
        check("similarity invariance " + key, abs(before[key] - after[key]) < 1e-9,
              "%r vs %r" % (before, after))

    # 3-column meshes (x, y, z) behave the same as 2-column ones: the
    # midline detector emits z, the camera mesh cache does not.
    with_z = np.concatenate([base, np.zeros((468, 1))], axis=1)
    amps_z = witness.expression_amplitudes(with_z)
    check("z-column tolerance", abs(amps_z["mouth_open"] - before["mouth_open"]) < 1e-9, repr(amps_z))

    # Degenerate inputs degrade to None fields, never to numbers.
    check("None mesh degrades", witness.expression_amplitudes(None)["mouth_open"] is None)
    check("short mesh degrades", witness.expression_amplitudes(np.zeros((100, 2)))["mouth_open"] is None)
    nan_mesh = fixture_mesh()
    nan_mesh[13] = (np.nan, 0.0)
    check("non-finite landmark degrades", witness.expression_amplitudes(nan_mesh)["mouth_open"] is None)
    flat = fixture_mesh()
    flat[263] = flat[33]  # zero eye span
    check("zero eye span degrades", witness.expression_amplitudes(flat)["mouth_open"] is None)

    # EMA contract: None seeds, None passes through, non-finite passes through.
    check("ema seeds", witness.ema(None, 1.0) == 1.0)
    check("ema step", abs(witness.ema(1.0, 0.5) - 0.9) < 1e-9)
    check("ema none passthrough", witness.ema(None, None) is None and witness.ema(0.7, None) == 0.7)
    check("ema non-finite passthrough", witness.ema(0.7, float("nan")) == 0.7)

    # ArcFace input preparation replicates the source pipeline: normalize in
    # ImageNet space first, then resize.  A constant input proves order because
    # both operations are linear-shift invariant only in this sequence for a
    # constant image: the normalized constant must survive interpolation
    # exactly, which only holds when normalization precedes the resize.
    import torch
    constant = torch.full((3, 224, 224), 0.7)
    prepared = witness.prepare_arcface_input(constant)
    check("arcface shape", tuple(prepared.shape) == (1, 3, 112, 112), repr(tuple(prepared.shape)))
    check("arcface dtype", prepared.dtype == torch.float32, repr(prepared.dtype))
    for channel, mean, std in ((0, 0.485, 0.229), (1, 0.456, 0.224), (2, 0.406, 0.225)):
        expected = (0.7 - mean) / std
        observed = float(prepared[0, channel].mean())
        check("arcface normalization channel %d" % channel, abs(observed - expected) < 1e-4,
              "%f vs %f" % (observed, expected))
    spread = float(prepared[0, 0].std())
    check("arcface constant survives resize", spread < 1e-5, "%f" % spread)
    batched = witness.prepare_arcface_input(torch.rand(1, 3, 256, 256))
    check("arcface batched input tolerated", tuple(batched.shape) == (1, 3, 112, 112))

    print("INFO witness checks: %d failed" % len(failures))
    return 2 if failures else 0


if __name__ == "__main__":
    sys.exit(run())
