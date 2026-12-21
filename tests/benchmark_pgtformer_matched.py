"""Matched synthetic-clip PGTFormer benchmark driver; isolated test tooling only."""

import argparse
import hashlib
import json
import os
from pathlib import Path
import subprocess
import sys
import tempfile
import time
from datetime import datetime, timezone

import numpy as np

ROOT = Path(__file__).resolve().parents[1]
sys.path.insert(0, str(ROOT / "artifacts/chronotrix/dev-deps"))
sys.path.insert(0, str(ROOT / "chronotrix"))
sys.path.insert(0, str(ROOT / "tests"))

import evaluate
import media
import verify_chronotrix_quality as quality_harness


DEFAULT_CASES = ["compression", "low-light", "fast-motion", "occlusion", "cuts", "post-transform"]
SHEET_INDICES = quality_harness.SHEET_INDICES
IDENTITY_INDICES = quality_harness.IDENTITY_INDICES


def digest(path):
    with open(path, "rb") as source:
        return hashlib.file_digest(source, "sha256").hexdigest()


def write_png(path, image, ffmpeg):
    command = [str(ffmpeg), "-nostdin", "-hide_banner", "-loglevel", "error", "-y",
               "-f", "rawvideo", "-pix_fmt", "bgr24", "-video_size",
               f"{image.shape[1]}x{image.shape[0]}", "-i", "-", "-frames:v", "1", str(path)]
    result = subprocess.run(command, input=np.ascontiguousarray(image).tobytes(), capture_output=True, timeout=30)
    if result.returncode:
        raise AssertionError(result.stderr.decode("utf-8", "replace")[-1000:])


def contact_sheet(rows, width):
    separator = np.zeros((6, width, 3), dtype=np.uint8)
    pieces = []
    for row in rows:
        if pieces:
            pieces.append(separator)
        pieces.append(row)
    return np.concatenate(pieces, axis=0)


def write_raw(path, frames):
    count = len(frames)
    height, width = frames[0].shape[:2]
    raw = np.memmap(path, dtype=np.uint8, mode="w+", shape=(count, height, width, 3))
    for index, frame in enumerate(frames):
        raw[index] = frame
    raw.flush()
    del raw


def read_raw(path, count, width, height):
    raw = np.memmap(path, dtype=np.uint8, mode="r", shape=(count, height, width, 3))
    return [np.array(raw[index]) for index in range(count)]


def case_definition(case_id):
    for case in quality_harness.CASES + [quality_harness.POST_TRANSFORM_CASE]:
        if case["id"] == case_id:
            return case
    raise ValueError("unknown synthetic quality case: " + case_id)


def exact_boxes(case_id, count):
    case = case_definition(case_id)
    boxes = []
    for index in range(count):
        x, y = quality_harness.face_position(case, index)
        boxes.append((x, y, x + quality_harness.FACE_SIZE, y + quality_harness.FACE_SIZE))
    return boxes


def detect_cuts(frames, threshold=12.0):
    differences = [float(np.mean(np.abs(frames[index].astype(np.int16) - frames[index - 1].astype(np.int16))))
                   for index in range(1, len(frames))]
    cut_before = [False] + [value > threshold for value in differences]
    return cut_before, differences


def make_rois(boxes, width, height, side):
    rois = []
    for box in boxes:
        x0, y0, x1, y1 = box
        cx = (x0 + x1) / 2.0
        cy = (y0 + y1) / 2.0
        x = int(round(cx - side / 2.0))
        y = int(round(cy - side / 2.0))
        x = min(max(0, x), width - side)
        y = min(max(0, y), height - side)
        rois.append({"x": x, "y": y, "side": side, "face": [int(x0), int(y0), int(x1), int(y1)]})
    return rois


def boundary_evidence(input_frames, candidate_frames, rois):
    outside_max = 0
    crop_edge_max = 0
    for index, roi in enumerate(rois):
        x, y, side = roi["x"], roi["y"], roi["side"]
        before = input_frames[index]
        after = candidate_frames[index]
        mask = np.ones(before.shape[:2], dtype=bool)
        mask[y:y + side, x:x + side] = False
        if np.any(mask):
            outside_max = max(outside_max, int(np.max(np.abs(after[mask].astype(np.int16) - before[mask].astype(np.int16)))))
        crop_before = before[y:y + side, x:x + side].astype(np.int16)
        crop_after = after[y:y + side, x:x + side].astype(np.int16)
        edge = np.concatenate((
            np.abs(crop_after[0] - crop_before[0]).reshape(-1),
            np.abs(crop_after[-1] - crop_before[-1]).reshape(-1),
            np.abs(crop_after[:, 0] - crop_before[:, 0]).reshape(-1),
            np.abs(crop_after[:, -1] - crop_before[:, -1]).reshape(-1),
        ))
        crop_edge_max = max(crop_edge_max, int(np.max(edge)))
    return {"outside_crop_max_abs_delta": outside_max, "crop_edge_max_abs_delta": crop_edge_max}


def source_video_settings(input_path):
    with media.open_media(input_path) as container:
        stream = media.select_stream(container, 0, "video")
        width, height, scale = media.video_profile(stream)
        rate = stream.average_rate or 30
        audio_count = len(list(container.streams.audio))
    return width, height, scale, rate, audio_count


def encode_candidate(output_path, input_path, candidate, timeline, width, height, scale, origin, rate, case_id):
    def frame_rows():
        for row, frame in zip(timeline, candidate):
            yield int(row["source_pts"]), int(row["duration"]), frame

    media.encode(output_path, input_path, None, frame_rows(), width, height, scale, origin, rate,
                 "pgtformer-benchmark-" + case_id, lambda: None, "max-quality/1")
    verification_timeline = [(int(row["source_pts"]), int(row["duration"]), None) for row in timeline]
    return media.verify(output_path, input_path, None, verification_timeline, width, height, scale, origin, lambda: None)


def metric_subset(summary):
    keys = ["frame_count", "face_luma_mae_mean", "face_luma_mae_p95", "face_luma_mae_max", "face_psnr_mean",
            "face_psnr_min", "face_chroma_mae_mean", "full_luma_mae_mean", "full_psnr_mean",
            "texture_retention_mean", "texture_retention_p05", "seam_excess_mean", "seam_excess_abs_max",
            "color_bias_b", "color_bias_g", "color_bias_r", "frame_error_std", "temporal_delta_mae_mean",
            "temporal_delta_mae_p95", "temporal_signal_mae_mean", "temporal_signal_mae_p95"]
    return {key: summary.get(key) for key in keys}


def baseline_variant(row):
    return {
        "label": row.get("label"),
        "workflow": row.get("workflow"),
        "quality_profile": row.get("quality_profile"),
        "render_fps": row.get("render_fps"),
        "pre_encode_vs_reference": row.get("pre_encode_vs_reference"),
        "encoded_vs_reference": row.get("encoded_vs_reference"),
        "compression_cost_vs_cache": row.get("compression_cost_vs_cache"),
        "identity_vs_reference": row.get("identity_vs_reference"),
    }


def main():
    parser = argparse.ArgumentParser(description=__doc__)
    parser.add_argument("--quality-report", type=Path, default=ROOT / "tests/generated/chronotrix/quality-baseline/quality-baseline.json")
    parser.add_argument("--benchmark-root", type=Path, default=ROOT / "artifacts/chronotrix/pgtformer-benchmark")
    parser.add_argument("--output-root", type=Path, default=ROOT / "artifacts/chronotrix/pgtformer-benchmark/evidence/matched-clips")
    parser.add_argument("--overlay-python", type=Path, default=ROOT / "artifacts/chronotrix/pgtformer-benchmark/overlay/venv/Scripts/python.exe")
    parser.add_argument("--visual-python", type=Path, default=ROOT / "runtime/python.exe")
    parser.add_argument("--ffmpeg", default="ffmpeg")
    parser.add_argument("--cases", nargs="+", default=DEFAULT_CASES, choices=DEFAULT_CASES)
    parser.add_argument("--batch-size", type=int, default=1)
    parser.add_argument("--roi-side", type=int, default=240)
    parser.add_argument("--skip-identity", action="store_true")
    args = parser.parse_args()

    started = time.time()
    quality = json.loads(args.quality_report.read_text(encoding="utf-8"))
    benchmark_root = args.benchmark_root.resolve()
    acquisition = json.loads((benchmark_root / "acquisition.json").read_text(encoding="utf-8"))
    stamp = datetime.now(timezone.utc).strftime("%Y%m%dT%H%M%SZ")
    output_root = args.output_root / ("run-" + stamp)
    output_root.mkdir(parents=True, exist_ok=False)
    details_path = output_root / "pgtformer-matched-frames.ndjson"
    identity_pairs = []

    report = {
        "status": "running",
        "kind": "pgtformer-matched-clip-benchmark/1",
        "scope": "isolated local non-commercial benchmark measurement only; no production integration, redistribution, commercial use, public-core inclusion, or public quality claim",
        "started_utc": stamp,
        "quality_baseline_report": str(args.quality_report.resolve()),
        "quality_baseline_sha256": digest(args.quality_report),
        "benchmark_root": str(benchmark_root),
        "acquisition": {"status": acquisition.get("status"), "commit": acquisition.get("commit"), "hf_revision": acquisition.get("hf_revision"),
                        "manifest_sha256": digest(benchmark_root / "acquisition.json")},
        "method": {
            "input": "canonical synthetic degraded inputs from the CHRONOTRIX quality baseline",
            "roi": "fixed square crop centered on each exact synthetic face box; 240 px crop resized to 512 px for PGTFormer and restored back",
            "mask": "restored pixels confined by a rectangular feathered mask around the exact synthetic face box; outside-crop pixels are copied exactly",
            "temporal_window": "three frames centered on the target; segment-boundary duplication; hard cuts detected by full-frame mean absolute delta over 12",
            "w": 1.0,
            "batch_size": args.batch_size,
            "batching_limit": "the reviewed upstream TDResnetBlock shortcut broadcasting only supports one independent three-frame window per invocation; the canonical benchmark uses batch_size 1",
            "encode_profile": "max-quality/1",
            "comparators": "pre-existing Bypass, refine-dev/1 Standard, and max-quality/1 Max rows from the canonical quality baseline",
        },
        "cases": {},
    }

    with details_path.open("w", encoding="utf-8") as details:
        for case_id in args.cases:
            case_started = time.perf_counter()
            case_output = output_root / case_id
            case_output.mkdir()
            baseline_case = quality["cases"][case_id]
            input_path = Path(baseline_case["input"]["path"])
            reference_path = Path(baseline_case["reference"]["path"])
            input_frames, input_timeline, input_metadata = evaluate.decode_video(input_path)
            reference_frames, reference_timeline, reference_metadata = evaluate.decode_video(reference_path)
            count = len(input_frames)
            if len(reference_frames) != count:
                raise AssertionError((case_id, "reference/input frame count mismatch"))
            width, height = input_frames[0].shape[1], input_frames[0].shape[0]
            boxes = exact_boxes(case_id, count)
            rois = make_rois(boxes, width, height, args.roi_side)
            cut_before, differences = detect_cuts(input_frames)
            cut_indices = [index for index, value in enumerate(cut_before) if value]
            if case_id == "cuts" and cut_indices != [count // 2]:
                raise AssertionError((case_id, "unexpected cut detection", cut_indices))
            if case_id != "cuts" and cut_indices:
                raise AssertionError((case_id, "false hard-cut detection", cut_indices))

            with tempfile.TemporaryDirectory(prefix="pgtformer-matched-") as temporary:
                temporary = Path(temporary)
                raw_input = temporary / "input.bgr"
                raw_output = temporary / "output.bgr"
                write_raw(raw_input, input_frames)
                raw_output.touch()
                worker_manifest = {
                    "benchmark_root": str(benchmark_root),
                    "width": width,
                    "height": height,
                    "frame_count": count,
                    "input_bgr": str(raw_input),
                    "output_bgr": str(raw_output),
                    "result_json": str(case_output / "pgtformer-worker.json"),
                    "rois": rois,
                    "cut_before": cut_before,
                    "batch_size": args.batch_size,
                    "w": 1.0,
                    "feather": 10.0,
                }
                request_path = case_output / "pgtformer-worker-request.json"
                request_path.write_text(json.dumps(worker_manifest, indent=2), encoding="utf-8")
                command = [str(args.overlay_python.resolve()), "-I", "-B", str(ROOT / "tests/pgtformer_video_worker.py"), str(request_path)]
                environment = os.environ.copy()
                environment["HF_HUB_OFFLINE"] = "1"
                environment["TRANSFORMERS_OFFLINE"] = "1"
                run = subprocess.run(command, cwd=str(benchmark_root), capture_output=True, text=True, timeout=1800, env=environment)
                (case_output / "pgtformer-worker.stdout.txt").write_text(run.stdout, encoding="utf-8")
                (case_output / "pgtformer-worker.stderr.txt").write_text(run.stderr, encoding="utf-8")
                if run.returncode or not (case_output / "pgtformer-worker.json").is_file():
                    raise AssertionError((case_id, "PGTFormer worker failed", run.stdout[-1000:], run.stderr[-2000:]))
                worker = json.loads((case_output / "pgtformer-worker.json").read_text(encoding="utf-8"))
                candidate = read_raw(raw_output, count, width, height)

            for cut in cut_indices:
                before = worker["windows"][cut - 1]
                after = worker["windows"][cut]
                if before["following"] != cut - 1 or after["previous"] != cut:
                    raise AssertionError((case_id, "temporal window crossed a detected cut", before, after))

            bounds = boundary_evidence(input_frames, candidate, rois)
            if bounds["outside_crop_max_abs_delta"] != 0:
                raise AssertionError((case_id, "outside-crop pixels changed", bounds))
            pre_encode = evaluate.compare_sequences(candidate, reference_frames, boxes)
            cache_path = case_output / "pgtformer-cache.npz"
            np.savez_compressed(cache_path, frames=np.stack(candidate), indices=np.arange(count, dtype=np.int32))

            encoded_path = case_output / (case_id + "-pgtformer.mp4")
            video_width, video_height, scale, rate, audio_count = source_video_settings(input_path)
            if (video_width, video_height) != (width, height) or audio_count:
                raise AssertionError((case_id, "unexpected benchmark source profile", video_width, video_height, audio_count))
            origin = int(input_timeline[0]["source_pts"])
            verification = encode_candidate(encoded_path, input_path, candidate, input_timeline, width, height, scale, origin, rate, case_id)
            encoded_frames, encoded_timeline, encoded_metadata = evaluate.decode_video(encoded_path)
            encoded_comparison = evaluate.compare_sequences(encoded_frames, reference_frames, boxes)
            compression_cost = evaluate.compare_sequences(encoded_frames, candidate, boxes)
            timing = evaluate.timing_comparison(input_timeline, encoded_timeline)

            standard_frames, _, _ = evaluate.decode_video(baseline_case["variants"]["standard"]["destination"])
            max_frames, _, _ = evaluate.decode_video(baseline_case["variants"]["max"]["destination"])
            sheets = []
            for index in SHEET_INDICES:
                rows = [reference_frames[index], input_frames[index], candidate[index], encoded_frames[index], standard_frames[index], max_frames[index]]
                sheet_path = case_output / (case_id + "-pgtformer-frame-%02d-contact.png" % (index + 1))
                write_png(sheet_path, contact_sheet(rows, width), args.ffmpeg)
                sheets.append(str(sheet_path))

            identity_reference = case_output / "identity-reference.npz"
            identity_candidate = case_output / "identity-candidate.npz"
            indices = np.asarray(IDENTITY_INDICES, dtype=np.int32)
            np.savez_compressed(identity_reference, frames=np.stack([reference_frames[int(i)] for i in indices]), indices=indices)
            np.savez_compressed(identity_candidate, frames=np.stack([candidate[int(i)] for i in indices]), indices=indices)
            identity_pairs.append({"case": case_id, "variant": "pgtformer", "reference": str(identity_reference), "candidate": str(identity_candidate)})

            case_row = {
                "frames": count,
                "width": width,
                "height": height,
                "input": {"path": str(input_path), "sha256": baseline_case["input"]["sha256"]},
                "reference": {"path": str(reference_path), "sha256": baseline_case["reference"]["sha256"]},
                "roi_side": args.roi_side,
                "cut_detection": {"threshold_mean_abs_delta": 12.0, "cut_before": cut_indices,
                                   "max_noncut_mean_abs_delta": max(value for index, value in enumerate(differences, 1) if not cut_before[index]),
                                   "min_cut_mean_abs_delta": min((differences[index - 1] for index in cut_indices), default=None)},
                "worker": worker,
                "boundary_evidence": bounds,
                "pre_encode_vs_reference": pre_encode["summary"],
                "encoded_vs_reference": encoded_comparison["summary"],
                "compression_cost_vs_cache": compression_cost["summary"],
                "timing": timing,
                "verification": verification,
                "export": {"path": str(encoded_path), "sha256": digest(encoded_path), "bytes": encoded_path.stat().st_size},
                "cache": {"path": str(cache_path), "sha256": digest(cache_path), "bytes": cache_path.stat().st_size},
                "contact_sheets": {"frame_order": SHEET_INDICES,
                                    "row_order": ["reference", "input-decode", "pgtformer-cache", "pgtformer-encoded", "standard-encoded", "max-encoded"],
                                    "paths": sheets},
                "baseline_variants": {name: baseline_variant(baseline_case["variants"][name]) for name in ("bypass", "standard", "max")},
                "case_seconds": time.perf_counter() - case_started,
            }
            for kind, comparison in (("pre-encode", pre_encode), ("encoded", encoded_comparison), ("compression", compression_cost)):
                for frame_row in comparison["frames"]:
                    details.write(json.dumps({"case": case_id, "variant": "pgtformer", "kind": kind, **frame_row}) + "\n")
            for frame_row in worker["windows"]:
                details.write(json.dumps({"case": case_id, "variant": "pgtformer", "kind": "temporal-window", **frame_row}) + "\n")
            report["cases"][case_id] = case_row

    if not args.skip_identity:
        identity_root = output_root / "identity"
        identity_root.mkdir(exist_ok=True)
        request = identity_root / "identity-request.json"
        result_path = identity_root / "identity-result.json"
        request.write_text(json.dumps({"visual_root": str(ROOT), "device": "cuda", "pairs": identity_pairs}), encoding="utf-8")
        command = [str(args.visual_python.resolve()), "-I", "-B", str(ROOT / "tests/chronotrix_identity_metric.py"), str(request), str(result_path)]
        identity_run = subprocess.run(command, capture_output=True, text=True, timeout=600)
        (identity_root / "identity.stdout.txt").write_text(identity_run.stdout, encoding="utf-8")
        (identity_root / "identity.stderr.txt").write_text(identity_run.stderr, encoding="utf-8")
        if identity_run.returncode or not result_path.is_file():
            raise AssertionError(("identity proxy failed", identity_run.stdout[-1000:], identity_run.stderr[-2000:]))
        identity = json.loads(result_path.read_text(encoding="utf-8"))
        report["identity_metric"] = {"device": identity["device"], "sample_count_per_case": len(IDENTITY_INDICES)}
        for pair in identity["pairs"]:
            summary = {key: pair[key] for key in ("matched_frames", "identity_cosine_mean", "identity_cosine_min",
                                                   "identity_cosine_p05", "detected_reference_faces", "detected_candidate_faces")}
            report["cases"][pair["case"]]["identity_vs_reference"] = summary
            for frame in pair["frames"]:
                with details_path.open("a", encoding="utf-8") as details:
                    details.write(json.dumps({"case": pair["case"], "variant": pair["variant"], "kind": "identity", **frame}) + "\n")

    report["elapsed_seconds"] = time.time() - started
    report["status"] = "passed"
    report_path = output_root / "pgtformer-matched-benchmark.json"
    report_path.write_text(json.dumps(report, indent=2), encoding="utf-8")
    report_digest = digest(report_path)
    report_path.with_suffix(".sha256").write_text(report_digest + "  " + report_path.name + "\n", encoding="ascii")
    print(json.dumps({"status": "passed", "report": str(report_path), "report_sha256": report_digest,
                      "cases": list(report["cases"]), "elapsed_seconds": report["elapsed_seconds"]}))


if __name__ == "__main__":
    main()
