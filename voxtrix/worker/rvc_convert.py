"""Deterministic file-based VOXTRIX RVC conversion proof harness.

This intentionally uses the streaming RVC block path rather than the offline batch
pipeline, so file validation exercises the same rolling-context/SOLA behavior that
will later be driven by the native realtime audio core.
"""
from __future__ import annotations

import argparse
import json
import sys
import time
from pathlib import Path

import numpy as np

WORKER_DIR = Path(__file__).resolve().parent
CORE_DIR = WORKER_DIR / "rvc_core"
sys.path.insert(0, str(WORKER_DIR))

from model_security import inspect_checkpoint, inspect_index  # noqa: E402
import rvc_worker  # noqa: E402


def read_audio(path: Path) -> tuple[np.ndarray, int]:
    try:
        import soundfile as sf
    except Exception as exc:
        raise RuntimeError("soundfile is unavailable in the isolated inference runtime") from exc
    data, rate = sf.read(str(path), dtype="float32", always_2d=True)
    if data.size == 0:
        raise ValueError("input audio is empty")
    mono = data.mean(axis=1, dtype=np.float32)
    return np.asarray(mono, dtype=np.float32), int(rate)


def write_audio(path: Path, audio: np.ndarray, rate: int) -> None:
    import soundfile as sf
    path.parent.mkdir(parents=True, exist_ok=True)
    sf.write(str(path), np.asarray(audio, dtype=np.float32), rate, subtype="FLOAT")


def rms_db(x: np.ndarray) -> float:
    if x.size == 0:
        return -100.0
    return float(20.0 * np.log10(max(float(np.sqrt(np.mean(np.square(x, dtype=np.float64)))), 1e-8)))


def convert(args: argparse.Namespace) -> dict:
    input_path = Path(args.input).resolve()
    output_path = Path(args.output).resolve()
    model_report = inspect_checkpoint(args.model)
    index_report = inspect_index(args.index)
    source, rate = read_audio(input_path)
    if args.sample_rate and args.sample_rate != rate:
        import torch
        import torchaudio.transforms as tat
        resampler = tat.Resample(orig_freq=rate, new_freq=args.sample_rate, dtype=torch.float32)
        source = resampler(torch.from_numpy(source).view(1, -1))[0].numpy().astype(np.float32)
        rate = int(args.sample_rate)
    cfg = {
        "rvc_root": str(CORE_DIR),
        "model_path": str(Path(args.model).resolve()),
        "index_path": str(Path(args.index).resolve()) if args.index else "",
        "sample_rate": rate,
        "block_ms": args.block_ms,
        "crossfade_ms": args.crossfade_ms,
        "extra_ms": args.extra_ms,
    }
    if args.seed is not None and args.seed >= 0:
        import torch
        torch.manual_seed(int(args.seed))
        if torch.cuda.is_available():
            torch.cuda.manual_seed_all(int(args.seed))
    started = time.perf_counter()
    # configs.Config parses process-wide WebUI arguments. Keep converter CLI
    # arguments out of that legacy parser, matching the upstream worker.
    sys.argv = [sys.argv[0]]
    engine = rvc_worker.RVCStreamEngine(cfg)
    load_ms = (time.perf_counter() - started) * 1000.0
    if getattr(engine.rvc, "net_g", None) is None:
        raise RuntimeError("RVC synthesizer did not initialize; see worker traceback output")
    if not args.no_prewarm:
        engine.prewarm()

    block = int(engine.block_frame)
    original_len = int(source.shape[0])
    blocks = int(np.ceil(original_len / block))
    padded_len = blocks * block
    if padded_len != original_len:
        source = np.pad(source, (0, padded_len - original_len))

    output = np.empty(padded_len, dtype=np.float32)
    infer_ms: list[float] = []
    for i in range(blocks):
        chunk = source[i * block : (i + 1) * block]
        t0 = time.perf_counter()
        converted = engine.process(
            chunk,
            float(args.pitch),
            float(args.formant),
            float(args.index_rate),
            float(args.rms_mix),
            float(args.threshold),
            int(args.f0_method),
        )
        infer_ms.append((time.perf_counter() - t0) * 1000.0)
        converted = np.asarray(converted, dtype=np.float32)
        if converted.shape[0] != block:
            raise RuntimeError(f"engine returned {converted.shape[0]} frames for block size {block}")
        output[i * block : (i + 1) * block] = converted
    output = output[:original_len]
    if not np.all(np.isfinite(output)):
        raise RuntimeError("converted audio contains NaN or infinity")
    write_audio(output_path, output, rate)
    arr = np.asarray(infer_ms, dtype=np.float64)
    report = {
        "input": str(input_path),
        "output": str(output_path),
        "sample_rate": rate,
        "input_frames": original_len,
        "blocks": blocks,
        "block_ms": float(args.block_ms),
        "crossfade_ms": float(args.crossfade_ms),
        "extra_ms": float(args.extra_ms),
        "pitch": float(args.pitch),
        "formant": float(args.formant),
        "index_rate": float(args.index_rate),
        "rms_mix": float(args.rms_mix),
        "threshold": float(args.threshold),
        "f0_method": int(args.f0_method),
        "seed": args.seed,
        "load_ms": load_ms,
        "inference_ms_mean": float(arr.mean()) if arr.size else 0.0,
        "inference_ms_p95": float(np.percentile(arr, 95)) if arr.size else 0.0,
        "inference_ms_worst": float(arr.max()) if arr.size else 0.0,
        "audio_duration_ms": 1000.0 * original_len / rate,
        "realtime_factor_mean": (1000.0 * original_len / rate / max(arr.sum(), 1e-9)) if arr.size else 0.0,
        "input_rms_db": rms_db(source[:original_len]),
        "output_rms_db": rms_db(output),
        "output_peak": float(np.max(np.abs(output))) if output.size else 0.0,
        "model": model_report,
        "index": index_report,
    }
    return report


def parse_args() -> argparse.Namespace:
    p = argparse.ArgumentParser()
    p.add_argument("input")
    p.add_argument("output")
    p.add_argument("--model", required=True)
    p.add_argument("--index")
    p.add_argument("--pitch", type=float, default=0.0)
    p.add_argument("--formant", type=float, default=0.0)
    p.add_argument("--index-rate", type=float, default=0.0)
    p.add_argument("--rms-mix", type=float, default=0.5)
    p.add_argument("--threshold", type=float, default=-60.0)
    p.add_argument("--f0-method", type=int, choices=(0, 1, 2), default=0, help="0=RMVPE, 1=FCPE")
    p.add_argument("--block-ms", type=float, default=130.0)
    p.add_argument("--crossfade-ms", type=float, default=80.0)
    p.add_argument("--extra-ms", type=float, default=2000.0)
    p.add_argument("--sample-rate", type=int, default=48000, help="engine interface rate; 0 preserves input rate")
    p.add_argument("--seed", type=int, default=1337, help="fixed torch noise seed; use negative values for unseeded")
    p.add_argument("--no-prewarm", action="store_true")
    p.add_argument("--json")
    return p.parse_args()


def main() -> int:
    args = parse_args()
    json_path = Path(args.json).resolve() if args.json else None
    try:
        report = convert(args)
    except Exception as exc:
        report = {"status": "failed", "error": f"{type(exc).__name__}: {exc}"}
        text = json.dumps(report, indent=2)
        if json_path is not None:
            json_path.write_text(text, encoding="utf-8")
        print(text)
        return 1
    report["status"] = "passed"
    text = json.dumps(report, indent=2)
    if json_path is not None:
        json_path.write_text(text, encoding="utf-8")
    print(text)
    return 0


if __name__ == "__main__":
    raise SystemExit(main())
