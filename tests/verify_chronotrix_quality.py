"""CHRONOTRIX matched-clip quality baseline for Bypass, Standard and Max quality."""

import argparse
import hashlib
import json
import os
from pathlib import Path
import subprocess
import sys
import tempfile
import time
import uuid

ROOT = Path(__file__).resolve().parents[1]
DEV_DEPS = ROOT / "artifacts/chronotrix/dev-deps"
if DEV_DEPS.is_dir():
    sys.path.insert(0, str(DEV_DEPS))
sys.path.insert(0, str(ROOT / "chronotrix"))

import av
import numpy as np

import evaluate


WIDTH, HEIGHT, FRAMES, FPS = 640, 360, 48, 24
FACE_SIZE = 180
VARIANTS = [
    {"id": "bypass", "label": "Bypass", "workflow": "bypass", "quality": "refine-dev/1", "cuda": False},
    {"id": "standard", "label": "Standard restore", "workflow": "restore", "quality": "refine-dev/1", "cuda": False},
    {"id": "max", "label": "Max quality restore", "workflow": "restore", "quality": "max-quality/1", "cuda": False},
]
CASES = [
    {"id": "compression", "seed": 101, "crf": "33", "noise": .9,
     "note": "high-frequency texture, moving authorized synthetic portrait, heavy x264 compression"},
    {"id": "low-light", "seed": 202, "crf": "24", "noise": 1.7, "low_light": True,
     "note": "low illumination with gain reduction, gamma compression and sensor-like noise"},
    {"id": "fast-motion", "seed": 303, "crf": "22", "noise": .35, "fast": True,
     "note": "rapid lateral subject motion with compression blur"},
    {"id": "occlusion", "seed": 404, "crf": "22", "noise": .35, "occlusion": True,
     "note": "synthetic foreground occluder crosses the face and withdraws"},
    {"id": "cuts", "seed": 505, "crf": "22", "noise": .35, "cuts": True,
     "note": "hard shot cut at the midpoint with changed background and subject position"},
]
POST_TRANSFORM_CASE = {"id": "post-transform", "seed": 606, "crf": "30", "noise": .7,
                       "note": "compressed degraded footage generated through the offline Identity Transform path first"}
SHEET_INDICES = [0, FRAMES // 4, FRAMES // 2, min(FRAMES - 1, 3 * FRAMES // 4)]
IDENTITY_INDICES = [int(value) for value in np.unique(np.linspace(0, FRAMES - 1, min(16, FRAMES), dtype=np.int32))]
RETAINED_INDICES = sorted(set(SHEET_INDICES + IDENTITY_INDICES))


def digest(path):
    with path.open("rb") as source:
        return hashlib.file_digest(source, "sha256").hexdigest()


def decode_png(path, size):
    with av.open(str(path)) as image:
        return next(image.decode(video=0)).reformat(width=size, height=size, format="bgr24").to_ndarray()


def background(seed, shot):
    rng = np.random.default_rng(seed + shot * 997)
    yy, xx = np.mgrid[0:HEIGHT, 0:WIDTH]
    noise = rng.normal(0, 7.0, (HEIGHT, WIDTH))
    fine = rng.integers(0, 18, (HEIGHT, WIDTH), dtype=np.uint8).astype(np.float32)
    result = np.empty((HEIGHT, WIDTH, 3), dtype=np.float32)
    result[:, :, 0] = 46 + shot * 24 + xx * .045 + noise + fine
    result[:, :, 1] = 58 + shot * 18 + yy * .065 + noise * .8 + fine
    result[:, :, 2] = 72 + shot * 16 + (xx + yy) * .035 + noise * .65 + fine
    for index in range(7):
        x = int(rng.integers(20, WIDTH - 90))
        y = int(rng.integers(18, HEIGHT - 70))
        w = int(rng.integers(18, 76))
        h = int(rng.integers(8, 48))
        color = rng.uniform(-24, 34, 3)
        result[y:y + h, x:x + w] += color
    return np.clip(result, 0, 255).astype(np.uint8)


def face_position(case, index):
    if case.get("fast"):
        x = 230 + round(165 * np.sin(index * .82))
        y = 90 + round(20 * np.sin(index * 1.61))
    elif case.get("cuts"):
        if index < FRAMES // 2:
            x = 92 + round(8 * np.sin(index * .35))
            y = 88 + round(5 * np.cos(index * .42))
        else:
            x = 365 + round(8 * np.sin(index * .35))
            y = 92 + round(5 * np.cos(index * .42))
    elif case["id"] == "low-light":
        x = 336 + round(11 * np.sin(index * .3))
        y = 91 + round(6 * np.cos(index * .37))
    else:
        x = 105 + round(20 * np.sin(index * .23))
        y = 86 + round(8 * np.cos(index * .31))
    return int(np.clip(x, 8, WIDTH - FACE_SIZE - 8)), int(np.clip(y, 8, HEIGHT - FACE_SIZE - 8))


def add_occluder(image, box, index):
    if not 14 <= index <= 34:
        return
    x0, y0, x1, _ = box
    progress = (index - 14) / 20.0
    center_x = x0 - 40 + progress * (x1 - x0 + 115)
    center_y = y0 + FACE_SIZE * .52 + 10 * np.sin(index * .7)
    yy, xx = np.mgrid[0:HEIGHT, 0:WIDTH]
    ellipse = ((xx - center_x) / 42.0) ** 2 + ((yy - center_y) / 64.0) ** 2 <= 1.0
    color = np.array([42, 54, 72], dtype=np.float32)
    image[ellipse] = np.rint(image[ellipse].astype(np.float32) * .18 + color * .82).astype(np.uint8)


def generate_case(case, portrait):
    frames, boxes = [], []
    backgrounds = [background(case["seed"], 0), background(case["seed"], 1)]
    for index in range(FRAMES):
        shot = int(bool(case.get("cuts")) and index >= FRAMES // 2)
        image = backgrounds[shot].copy()
        x, y = face_position(case, index)
        image[y:y + FACE_SIZE, x:x + FACE_SIZE] = portrait
        box = (x, y, x + FACE_SIZE, y + FACE_SIZE)
        if case.get("occlusion"):
            add_occluder(image, box, index)
        frames.append(image)
        boxes.append(box)

    return frames, degrade_frames(frames, case), boxes


def degrade_frames(frames, case):
    degraded = []
    rng = np.random.default_rng(case["seed"] + 5000)
    for image in frames:
        result = image.astype(np.float32)
        if case.get("low_light"):
            result = np.clip(result / 255.0 * .58, 0, 1) ** 1.22 * 255.0
        if case.get("noise"):
            result += rng.normal(0, case["noise"], result.shape)
        degraded.append(np.clip(np.rint(result), 0, 255).astype(np.uint8))
    return degraded


def encode_frames(path, frames, ffmpeg, codec, crf=None):
    payload = np.ascontiguousarray(np.stack(frames)).tobytes()
    command = [ffmpeg, "-nostdin", "-hide_banner", "-loglevel", "error", "-y",
               "-f", "rawvideo", "-pix_fmt", "bgr24", "-video_size", f"{WIDTH}x{HEIGHT}",
               "-framerate", str(FPS), "-i", "-", "-vf", "scale=out_color_matrix=bt709",
               "-pix_fmt", "yuv420p"]
    if codec == "ffv1":
        command += ["-c:v", "ffv1"]
    else:
        command += ["-c:v", "libx264", "-preset", "medium", "-crf", crf,
                    "-x264-params", "threads=1", "-video_track_timescale", str(FPS * 640)]
    command += ["-colorspace", "bt709", "-color_primaries", "bt709", "-color_trc", "bt709", str(path)]
    result = subprocess.run(command, input=payload, capture_output=True, timeout=90)
    if result.returncode:
        raise AssertionError(result.stderr.decode("utf-8", "replace")[-1600:])


def write_png(path, image, ffmpeg):
    command = [ffmpeg, "-nostdin", "-hide_banner", "-loglevel", "error", "-y",
               "-f", "rawvideo", "-pix_fmt", "bgr24", "-video_size",
               f"{image.shape[1]}x{image.shape[0]}", "-i", "-", "-frames:v", "1", str(path)]
    result = subprocess.run(command, input=np.ascontiguousarray(image).tobytes(),
                            capture_output=True, timeout=30)
    if result.returncode:
        raise AssertionError(result.stderr.decode("utf-8", "replace")[-1000:])


def contact_sheet(rows):
    separator = np.zeros((6, WIDTH, 3), dtype=np.uint8)
    pieces = []
    for row in rows:
        if pieces:
            pieces.append(separator)
        pieces.append(row)
    return np.concatenate(pieces, axis=0)


def ffmpeg_version(ffmpeg):
    result = subprocess.run([ffmpeg, "-version"], capture_output=True, text=True, timeout=10)
    return result.stdout.splitlines()[0] if result.stdout else "unavailable"


def main():
    parser = argparse.ArgumentParser(description=__doc__)
    parser.add_argument("--output", type=Path, required=True)
    parser.add_argument("--ffmpeg", default="ffmpeg")
    parser.add_argument("--visual-python", default=str(ROOT / "runtime/python.exe"))
    parser.add_argument("--identity-exe", type=Path,
                        help="FLUXFORM executable used to snapshot the synthetic Identity for the post-transform fixture")
    parser.add_argument("--cases", help="comma-separated fixture ids to evaluate")
    parser.add_argument("--variants", default=",".join(variant["id"] for variant in VARIANTS),
                        help="comma-separated variant ids to render")
    parser.add_argument("--skip-identity", action="store_true")
    args = parser.parse_args()
    available_cases = CASES + [POST_TRANSFORM_CASE]
    if args.cases:
        selected_cases = {part.strip() for part in args.cases.split(",") if part.strip()}
    else:
        selected_cases = {case["id"] for case in CASES}
        if args.identity_exe:
            selected_cases.add(POST_TRANSFORM_CASE["id"])
    selected_variant_ids = {part.strip() for part in args.variants.split(",") if part.strip()}
    unknown_cases = selected_cases - {case["id"] for case in available_cases}
    unknown_variants = selected_variant_ids - {variant["id"] for variant in VARIANTS}
    if unknown_cases or unknown_variants or not selected_cases or not selected_variant_ids:
        raise SystemExit("unknown or empty quality selection: cases=%s variants=%s" %
                         (sorted(unknown_cases), sorted(unknown_variants)))
    if POST_TRANSFORM_CASE["id"] in selected_cases and not args.identity_exe:
        raise SystemExit("the post-transform case requires --identity-exe")
    if args.identity_exe and not args.identity_exe.is_file():
        raise SystemExit("identity executable does not exist: " + str(args.identity_exe))
    cases = [case for case in available_cases if case["id"] in selected_cases]
    variants = [variant for variant in VARIANTS if variant["id"] in selected_variant_ids]
    output = args.output.resolve()
    output.mkdir(parents=True, exist_ok=True)
    root = (output / ("quality-" + uuid.uuid4().hex[:8])).resolve()
    root.mkdir()
    queue = root / "jobs"
    worker = [sys.executable, "-B", str(ROOT / "chronotrix/worker.py")]
    child_environment = os.environ.copy()
    child_environment["FLUXFORM_CHRONOTRIX_DEV_DEPS"] = str(DEV_DEPS)
    child_environment["PYTHONPATH"] = str(DEV_DEPS) + os.pathsep + str(ROOT / "chronotrix") + os.pathsep + child_environment.get("PYTHONPATH", "")

    def call(*words, timeout=120):
        result = subprocess.run(worker + list(map(str, words)), capture_output=True, text=True,
                                timeout=timeout, env=child_environment)
        if result.returncode:
            raise AssertionError((result.stdout[-1200:], result.stderr[-1600:]))
        rows = [json.loads(line) for line in result.stdout.splitlines() if line.strip()]
        if not rows or not all(row.get("protocol") == 1 for row in rows):
            raise AssertionError("The media worker emitted an invalid protocol stream.")
        return rows[-1]

    identity_snapshot = None
    identity_report = None
    if any(case["id"] == POST_TRANSFORM_CASE["id"] for case in cases):
        identity_document = root / "post-transform identity.json"
        identity_document.write_text(json.dumps({"schema_version": 1, "kind": "fluxform-identity",
            "id": "7f8d8f70-cc94-4c5a-a85f-8855331de86d", "name": "Authorized synthetic quality avatar",
            "face": {"avatar_path": str(ROOT / "tests/generated/art0.png"), "source_kind": "image"},
            "appearance": {"values": {"jaw_width": -12, "look_warmth": 8}}}), encoding="utf-8")
        identity_snapshot = root / "post-transform identity snapshot.json"
        identity_exe = args.identity_exe.resolve()
        identity_state = root / "isolated identity state"
        identity_state.mkdir()
        identity_environment = os.environ.copy()
        identity_environment["FLUXFORM_IDENTITY_STATE_ROOT"] = str(identity_state)
        snapshot_run = subprocess.run([str(identity_exe), "--chronotrix-identity", str(identity_document), str(identity_snapshot)],
                                      capture_output=True, text=True, timeout=30, env=identity_environment)
        if snapshot_run.returncode or not identity_snapshot.is_file():
            raise AssertionError(("identity snapshot failed", snapshot_run.stdout[-1000:], snapshot_run.stderr[-1000:]))
        identity_report = {"executable": str(identity_exe), "executable_sha256": digest(identity_exe),
                           "document_sha256": digest(identity_document), "snapshot": str(identity_snapshot),
                           "snapshot_sha256": digest(identity_snapshot), "isolated_state_root": str(identity_state)}

    hello = call("hello")
    portrait = decode_png(ROOT / "tests/generated/art1.png", FACE_SIZE)
    report = {
        "status": "passed", "schema": 1, "generated": time.strftime("%Y-%m-%dT%H:%M:%SZ", time.gmtime()),
        "fixture_directory": str(root),
        "method": {
            "appearance_reference": "generated unmodified frames encoded losslessly as FFV1 yuv420p and decoded through the same BT.709 conversion",
            "pre_encode_appearance": "lossless zlib job cache before H.264 encode",
            "compression_cost": "decoded export compared with its own lossless pre-encode cache",
            "temporal": "per-frame presentation timestamps and adjacent-frame luma deltas on exactly aligned frames",
            "identity": "MediaPipe-aligned pinned ArcFace checkpoint cosine, sampled pre-encode frames",
            "vram": "best-effort system-wide nvidia-smi total; not process attribution",
        },
        "runtime": {"python": sys.version.split()[0], "pyav": av.__version__, "numpy": np.__version__,
                    "ffmpeg": ffmpeg_version(args.ffmpeg), "worker": hello["runtime"],
                    "harness": {
                        "verify_chronotrix_quality.py": digest(ROOT / "tests/verify_chronotrix_quality.py"),
                        "evaluate.py": digest(ROOT / "chronotrix/evaluate.py"),
                        "chronotrix_identity_metric.py": digest(ROOT / "tests/chronotrix_identity_metric.py"),
                    }},
        "selection": {"cases": [case["id"] for case in cases], "variants": [variant["id"] for variant in variants]},
        "post_transform_identity": identity_report,
        "cases": {}, "frames_detail_path": "quality-frames.ndjson",
    }
    detail_path = output / "quality-frames.ndjson"
    details = detail_path.open("w", encoding="utf-8")
    variant_data = {}

    for case in cases:
        case_root = root / case["id"]
        case_root.mkdir()
        reference_path = case_root / (case["id"] + "-reference.mkv")
        input_path = case_root / (case["id"] + "-input.mp4")
        reference_raw, degraded_raw, boxes = generate_case(case, portrait)
        post_transform_report = None
        if case["id"] == POST_TRANSFORM_CASE["id"]:
            transform_source_path = case_root / (case["id"] + "-source-lossless.mkv")
            transform_destination = case_root / (case["id"] + "-transformed-reference-h264.mp4")
            encode_frames(transform_source_path, reference_raw, args.ffmpeg, "ffv1")
            created = call("create", queue, transform_source_path, transform_destination, "--video", 0,
                           "--workflow", "transform", "--quality", "refine-dev/1", "--silent",
                           "--identity-snapshot", identity_snapshot, "--visual-root", ROOT)
            transform_job = queue / created["id"]
            transform_sampler = evaluate.GpuSampler()
            transform_sampler.start()
            transform_started = time.monotonic()
            transformed = call("run", transform_job, timeout=240)
            transform_elapsed = time.monotonic() - transform_started
            transform_gpu = transform_sampler.stop()
            if transformed["state"] != "completed":
                raise AssertionError(transformed)
            transformed_cache = evaluate.cached_frames(transform_job, WIDTH, HEIGHT)
            transform_verification = transformed["verification"]
            if len(transformed_cache) != FRAMES or transform_verification.get("transformed_frames") != FRAMES:
                raise AssertionError(("post-transform fixture did not transform every frame", transform_verification))
            cleanup = call("cleanup", transform_job)
            if not cleanup.get("cache_cleared"):
                raise AssertionError(("post-transform cache cleanup failed", transform_job, cleanup))
            reference_raw = transformed_cache
            degraded_raw = degrade_frames(reference_raw, case)
            post_transform_report = {
                "source": {"path": str(transform_source_path), "sha256": digest(transform_source_path)},
                "transform_export": {"path": str(transform_destination), "sha256": digest(transform_destination)},
                "job": str(transform_job), "verification": transform_verification,
                "render_seconds": round(transform_elapsed, 3), "gpu": transform_gpu,
                "cache_cleared_after_reference_capture": True,
            }
        encode_frames(reference_path, reference_raw, args.ffmpeg, "ffv1")
        encode_frames(input_path, degraded_raw, args.ffmpeg, "h264", case["crf"])
        reference, reference_timeline, reference_meta = evaluate.decode_video(reference_path)
        degraded, input_timeline, input_meta = evaluate.decode_video(input_path)
        input_comparison = evaluate.compare_sequences(degraded, reference, boxes)
        case_report = {
            "note": case["note"], "encoder_crf": int(case["crf"]), "frames": FRAMES,
            "width": WIDTH, "height": HEIGHT, "fps": FPS,
            "reference": {"path": str(reference_path), "sha256": digest(reference_path), "metadata": reference_meta},
            "input": {"path": str(input_path), "sha256": digest(input_path), "metadata": input_meta,
                      "vs_reference": input_comparison["summary"]},
            "post_transform": post_transform_report,
            "variants": {},
        }
        for row in input_comparison["frames"]:
            details.write(json.dumps({"case": case["id"], "variant": "input-decode", "kind": "appearance", **row}) + "\n")

        for variant in variants:
            destination = case_root / (case["id"] + "-" + variant["id"] + ".mp4")
            created = call("create", queue, input_path, destination, "--video", 0, "--workflow", variant["workflow"],
                           "--quality", variant["quality"], "--silent")
            job = queue / created["id"]
            sampler = evaluate.GpuSampler()
            sampler.start()
            started = time.monotonic()
            completed = call("run", job)
            elapsed = time.monotonic() - started
            gpu = sampler.stop()
            if completed["state"] != "completed":
                raise AssertionError(completed)
            decoded, output_timeline, output_meta = evaluate.decode_video(destination)
            cache = evaluate.cached_frames(job, WIDTH, HEIGHT)
            if len(cache) != len(reference) or len(decoded) != len(reference):
                raise AssertionError("A matched export changed the frame count.")
            pre_encode = evaluate.compare_sequences(cache, reference, boxes)
            encoded = evaluate.compare_sequences(decoded, reference, boxes)
            compression = evaluate.compare_sequences(decoded, cache, boxes)
            cleanup = call("cleanup", job)
            if not cleanup.get("cache_cleared"):
                raise AssertionError(("cache cleanup failed", job, cleanup))
            timing = evaluate.timing_comparison(input_timeline, output_timeline)
            if not timing["same_frame_count"] or timing["max_abs_pts_ticks"] > 1 or timing["max_abs_duration_ticks"] > 1:
                raise AssertionError((case["id"], variant["id"], timing))
            if (output_meta["width"], output_meta["height"], output_meta["timescale"]) != (WIDTH, HEIGHT, input_meta["timescale"]):
                raise AssertionError((case["id"], variant["id"], output_meta, input_meta))
            if output_meta["colorspace"] != 1 or output_meta["color_trc"] != 1 or output_meta["pixel_format"] != "yuv420p":
                raise AssertionError((case["id"], variant["id"], output_meta))
            row = {
                "label": variant["label"], "workflow": variant["workflow"], "quality_profile": variant["quality"],
                "job": str(job), "destination": str(destination), "export_sha256": digest(destination),
                "render_seconds": round(elapsed, 3), "render_fps": round(FRAMES / elapsed, 3), "gpu": gpu,
                "cuda_expected": bool(variant.get("cuda")),
                "verification": completed["verification"], "cache_cleared_after_measurement": True,
                "timing": timing, "output_metadata": output_meta,
                "pre_encode_vs_reference": pre_encode["summary"],
                "encoded_vs_reference": encoded["summary"],
                "compression_cost_vs_cache": compression["summary"],
            }
            case_report["variants"][variant["id"]] = row
            variant_data[(case["id"], variant["id"])] = {index: cache[index] for index in RETAINED_INDICES}
            for kind, comparison in (("pre-encode", pre_encode), ("encoded", encoded), ("compression", compression)):
                for frame_row in comparison["frames"]:
                    details.write(json.dumps({"case": case["id"], "variant": variant["id"], "kind": kind, **frame_row}) + "\n")

        sheets = []
        for index in SHEET_INDICES:
            rows = [reference[index], degraded[index]]
            rows.extend(variant_data[(case["id"], variant["id"])][index] for variant in variants)
            sheet_path = case_root / (case["id"] + "-frame-%02d-contact.png" % (index + 1))
            write_png(sheet_path, contact_sheet(rows), args.ffmpeg)
            sheets.append(str(sheet_path))
        case_report["contact_sheets"] = {"frame_order": SHEET_INDICES,
                                         "row_order": ["reference", "input-decode"] + [variant["id"] + "-cache" for variant in variants],
                                         "paths": sheets}
        case_report["reference_timeline"] = reference_timeline
        report["cases"][case["id"]] = case_report

    if not args.skip_identity:
        with tempfile.TemporaryDirectory(prefix="chronotrix-identity-") as temp:
            temp = Path(temp)
            manifest = {"visual_root": str(ROOT), "device": "cuda", "pairs": []}
            indices = np.asarray(IDENTITY_INDICES, dtype=np.int32)
            for case in cases:
                case_id = case["id"]
                reference, _, _ = evaluate.decode_video(root / case_id / (case_id + "-reference.mkv"))
                package = temp / (case_id + "-reference.npz")
                np.savez_compressed(package, frames=np.stack([reference[int(i)] for i in indices]), indices=indices)
                for variant in variants:
                    cache = variant_data[(case_id, variant["id"])]
                    candidate = temp / (case_id + "-" + variant["id"] + ".npz")
                    np.savez_compressed(candidate, frames=np.stack([cache[int(i)] for i in indices]), indices=indices)
                    manifest["pairs"].append({"case": case_id, "variant": variant["id"],
                                              "reference": str(package), "candidate": str(candidate)})
            request = temp / "identity-request.json"
            result_path = temp / "identity-result.json"
            request.write_text(json.dumps(manifest), encoding="utf-8")
            command = [str(Path(args.visual_python).resolve()), "-I", "-B",
                       str(ROOT / "tests/chronotrix_identity_metric.py"), str(request), str(result_path)]
            identity_run = subprocess.run(command, capture_output=True, text=True, timeout=300)
            if identity_run.returncode or not result_path.exists():
                raise AssertionError((identity_run.stdout[-1200:], identity_run.stderr[-1800:]))
            identity = json.loads(result_path.read_text(encoding="utf-8"))
            report["identity_metric"] = {"device": identity["device"], "sample_count_per_variant": int(len(indices))}
            for pair in identity["pairs"]:
                summary = {key: pair[key] for key in ("matched_frames", "identity_cosine_mean", "identity_cosine_min",
                                                       "identity_cosine_p05", "detected_reference_faces",
                                                       "detected_candidate_faces")}
                report["cases"][pair["case"]]["variants"][pair["variant"]]["identity_vs_reference"] = summary
                if pair["matched_frames"] < 4:
                    raise AssertionError(("Identity detection matched too few frames", pair["case"], pair["variant"], summary))
                for frame in pair["frames"]:
                    details.write(json.dumps({"case": pair["case"], "variant": pair["variant"], "kind": "identity",
                                              **frame}) + "\n")

    details.close()
    report["fixture_files_bytes"] = sum(path.stat().st_size for path in root.rglob("*") if path.is_file())
    result_path = output / "quality-baseline.json"
    result_path.write_text(json.dumps(report, indent=2), encoding="utf-8")
    print(json.dumps({"status": report["status"], "report": str(result_path), "cases": len(report["cases"]),
                      "variants": [variant["id"] for variant in variants]}, indent=2))


if __name__ == "__main__":
    main()
