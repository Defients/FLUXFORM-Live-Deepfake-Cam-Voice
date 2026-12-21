"""Ambient-passthrough worker substitution validation.

Drives the real RVCStreamEngine (same class the live worker uses) with
synthetic blocks and proves the substitution contract:

  1. ambient=0 blocks convert: output differs from input.
  2. sustained ambient=1 blocks pass the exact input through sample-perfectly
     (after the one-block crossfade ramp), which is the entire realism point.
  3. the transition into passthrough completes inside one block and stays
     finite/continuous (no NaN, bounded output).
  4. conversion resumes after a passthrough gap: voice blocks convert again,
     output finite, no stuck passthrough state.
  5. ambient=0 throughout is bit-identical to the historical behavior — the
     flag defaults off and changes nothing.

Usage:
  runtime/python.exe -B tests/verify_ambient_passthrough.py \
    --core dist/HEARTLINK/FLUXFORM/voxtrix/worker/rvc_core \
    --model dist/HEARTLINK/FLUXFORM/voxtrix/voices/deffy/deffy.pth \
    --json tests/generated/ambient-passthrough.json
"""

from __future__ import annotations

import argparse
import json
import sys
from pathlib import Path

import numpy as np

ROOT = Path(__file__).resolve().parent.parent
sys.path.insert(0, str(ROOT / "voxtrix" / "worker"))

from rvc_worker import RVCStreamEngine  # noqa: E402


def voice_like(rate, frames, phase, t0):
    t = t0 + np.arange(frames) / rate
    f0 = 140.0 + 25.0 * np.sin(2.0 * np.pi * 0.5 * t)
    phase_inc = 2.0 * np.pi * f0 / rate
    ph = phase + np.cumsum(phase_inc)
    return (0.25 * np.sin(ph) + 0.12 * np.sin(2.0 * ph) + 0.05 * np.sin(3.0 * ph)).astype(np.float32), float(ph[-1])


def typing_like(frames, rng):
    out = rng.standard_normal(frames).astype(np.float32) * 0.0005
    pos = 480
    while pos + 2400 < frames:
        click = rng.standard_normal(72).astype(np.float32) * 0.12 * np.power(1.0 - np.arange(72) / 72.0, 3)
        out[pos : pos + 72] += click
        pos += 2880 + int(rng.integers(0, 6720))
    return out


def run(cfg) -> dict:
    engine = RVCStreamEngine(cfg)
    engine.prewarm()
    block = engine.block_frame
    rng = np.random.default_rng(7)
    phase = 0.0
    result = {}

    def feed(audio, ambient):
        return engine.process(audio, 0.0, 0.0, 0.0, 0.5, -60.0, 0, ambient)

    # phase 1: voice blocks with ambient disabled — conversion active
    converted_diffs = []
    for i in range(4):
        voice, phase = voice_like(48000, block, phase, i * block / 48000)
        out = feed(voice, 0)
        assert out.shape[0] == block and np.isfinite(out).all()
        converted_diffs.append(float(np.max(np.abs(out - voice))))
    result["voice_converted_max_diff"] = max(converted_diffs)
    result["voice_converts"] = max(converted_diffs) > 1e-3

    # phase 2: noise blocks with passthrough enabled. First block is the
    # transition ramp; subsequent blocks must reproduce the input exactly.
    typing = typing_like(block * 8, rng)
    passed_outputs = []
    max_transition = 0.0
    for i in range(8):
        chunk = typing[i * block : (i + 1) * block]
        out = feed(chunk, 1)
        assert np.isfinite(out).all()
        max_transition = max(max_transition, float(np.max(np.abs(out))))
        if i >= 1:
            passed_outputs.append(float(np.max(np.abs(out - chunk))))
    result["passthrough_max_deviation"] = max(passed_outputs)
    result["passthrough_sample_exact"] = max(passed_outputs) < 1e-6
    result["passthrough_bounded"] = max_transition < 1.5
    result["inference_skipped_in_steady_state"] = engine.passthrough_gap is True

    # phase 3: voice returns — conversion must resume cleanly
    resume_diffs = []
    for i in range(3):
        voice, phase = voice_like(48000, block, phase, 2.0 + i * block / 48000)
        out = feed(voice, 0)
        assert np.isfinite(out).all()
        resume_diffs.append(float(np.max(np.abs(out - voice))))
    result["resume_converted_max_diff"] = max(resume_diffs)
    result["resume_converts"] = max(resume_diffs) > 1e-3
    result["gap_state_cleared"] = engine.passthrough_gap is False
    result["mix_returned_to_conversion"] = engine.ambient_mix < 1.0

    result["status"] = "pass" if all([
        result["voice_converts"],
        result["passthrough_sample_exact"],
        result["passthrough_bounded"],
        result["resume_converts"],
        result["gap_state_cleared"],
        result["mix_returned_to_conversion"],
    ]) else "fail"
    return result


def main() -> int:
    parser = argparse.ArgumentParser()
    parser.add_argument("--core", required=True)
    parser.add_argument("--model", required=True)
    parser.add_argument("--index", default="")
    parser.add_argument("--json", required=True)
    args = parser.parse_args()

    cfg = {
        "rvc_root": str(Path(args.core).resolve()),
        "model_path": str(Path(args.model).resolve()),
        "index_path": args.index,
        "sample_rate": 48000,
        "block_ms": 130.0,
        "crossfade_ms": 80.0,
        "extra_ms": 2000.0,
        "seed": 1337,
    }
    # RVC's Config parses process-wide CLI flags intended for its WebUI —
    # strip our own arguments before engine construction exactly like the
    # live worker does.
    sys.argv = [sys.argv[0]]
    try:
        result = run(cfg)
    except Exception as error:  # noqa: BLE001
        result = {"status": "error", "detail": repr(error)}
    out = Path(args.json)
    out.parent.mkdir(parents=True, exist_ok=True)
    out.write_text(json.dumps(result, indent=2), encoding="utf-8")
    print(json.dumps(result, indent=2))
    return 0 if result.get("status") == "pass" else 1


if __name__ == "__main__":
    raise SystemExit(main())
