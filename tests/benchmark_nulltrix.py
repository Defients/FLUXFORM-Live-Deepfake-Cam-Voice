"""NULLTRIX VERITAS matched real-inference benchmarks.

This harness runs ordinary HEARTLINK workers against isolated implementation
variants.  Every run declares its measurement layer explicitly:

- transform: detection/alignment/swap/restoration/refinement only; offer() is
  suppressed, therefore COSMETRIX and output validation are excluded.
- render: complete transformation plus production COSMETRIX/DERMATRIX and
  fail-closed output validation; publication/encoding/transport are suppressed
  at the narrow post-validation boundary.
- transport: render plus queue/encode/shared-memory work; pipe peer and GUI
  presentation remain excluded.

The GUI parity harness remains the APPLICATION-layer measurement path.
"""
import argparse
import hashlib
import json
import os
from pathlib import Path
import platform
import random
import shutil
import subprocess
import zlib
import sys
import time

HERE = Path(__file__).resolve().parent
ROOT = HERE.parent
VARIANT_ROOT = ROOT / "artifacts" / "nulltrix3" / "variants"

IMMUTABLE_MODEL_PAYLOADS = {
    "saved_models/simswap/checkpoints/people/latest_net_G.pth",
    "saved_models/simswap/arcface_model/arcface_checkpoint.tar",
    "saved_models/simswap/parsing_model/checkpoint/79999_iter.pth",
    "saved_models/gpen/weights/RetinaFace-R50.pth",
    "saved_models/gpen/weights/GPEN-BFR-256.pth",
}


def sha256(path):
    return hashlib.sha256(Path(path).read_bytes()).hexdigest()


def parse_marker(text, marker):
    for line in reversed(text.splitlines()):
        if line.startswith(marker):
            return json.loads(line[len(marker):])
    return None


def percentile(values, p):
    values = sorted(float(v) for v in values)
    if not values:
        return None
    pos = (len(values) - 1) * p / 100.0
    lo = int(pos)
    hi = min(len(values) - 1, lo + 1)
    frac = pos - lo
    return values[lo] * (1 - frac) + values[hi] * frac


def summarize(values):
    values = [float(v) for v in values if v is not None]
    if not values:
        return None
    return {"mean": sum(values) / len(values), "p50": percentile(values, 50),
            "p95": percentile(values, 95), "p99": percentile(values, 99),
            "min": min(values), "max": max(values), "samples": len(values)}


def summarize_rows(rows, key):
    return summarize(row.get(key) for row in rows)


def stage_values(rows, stage):
    values = []
    fallback_n = 0
    fallback_total = 0.0
    for row in rows:
        item = (row.get("stage_window_ms") or {}).get(stage) or {}
        if isinstance(item.get("values"), list):
            values.extend(float(v) for v in item["values"])
        elif item.get("n") and item.get("mean") is not None:
            fallback_n += int(item["n"])
            fallback_total += float(item["mean"]) * int(item["n"])
    if values:
        return summarize(values), len(values), True
    if fallback_n:
        return {"mean": fallback_total / fallback_n, "samples": fallback_n,
                "p50": None, "p95": None, "p99": None}, fallback_n, False
    return None, 0, True


def active_rows(data, warmup, duration):
    rows = data["rows"]
    if data.get("profile_applied_at") is None:
        raise RuntimeError("profile application timestamp missing")
    start = float(data["profile_applied_at"]) + warmup
    end = start + duration
    active = []
    for row in rows:
        row_end = float(row["_bench_time"])
        row_start = float(row.get("_window_start_bench_time", row_end - 1.0))
        if row_start >= start - .05 and row_end <= end + .75:
            active.append(row)
    if len(active) < max(2, duration - 2):
        raise RuntimeError("insufficient active rows: %d of %d" % (len(active), len(rows)))
    return active, {"target_window": [start, end],
                    "actual_window": [active[0].get("_window_start_bench_time"), active[-1].get("_bench_time")],
                    "row_indices": [row["_row_index"] for row in active]}


def values_equal(actual, expected):
    if isinstance(expected, bool):
        return bool(actual) is expected
    if isinstance(expected, (int, float)) and not isinstance(expected, bool):
        try:
            return abs(float(actual) - float(expected)) <= .51
        except (TypeError, ValueError):
            return False
    return str(actual).lower() == str(expected).lower()


def validate_applied(rows, settings):
    last = rows[-1]
    effective = ((last.get("effective_config") or {}).get("values") or {})
    mismatches = []
    for key, expected in settings.items():
        actual = effective.get(key)
        if not values_equal(actual, expected):
            mismatches.append("%s expected %r got %r" % (key, expected, actual))
    revision = int(last.get("applied_revision") or 0)
    if revision < 2:
        mismatches.append("applied revision expected >=2 got %r" % revision)
    return {"passed": not mismatches, "mismatches": mismatches,
            "revision": revision, "effective_values": effective,
            "effective_stages": ((last.get("effective_config") or {}).get("stages") or {})}


def series_in_window(data, window):
    series = ((data.get("validation") or {}).get("cosmetrix_series") or [])
    start, end = window["target_window"]
    return [item for item in series if start - .10 <= float(item[0]) <= end + .10]


def span_series_in_window(data, key, window):
    start, end = window["target_window"]
    return [item for item in ((data.get("validation") or {}).get(key) or [])
            if start - .10 <= float(item[0]) <= end + .10]


def paired_critical_path(data, window):
    processing = {}
    offer = {}
    for _t, sequence, value in span_series_in_window(data, "processing_spans", window):
        if sequence is not None:
            processing[int(sequence)] = float(value)
    for _t, sequence, value in span_series_in_window(data, "offer_spans", window):
        if sequence is not None:
            offer[int(sequence)] = float(value)
    common = sorted(set(processing) & set(offer))
    return {
        "paired": summarize(processing[s] + offer[s] for s in common),
        "paired_sequences": len(common),
        "unmatched_processing": len(processing) - len(common),
        "unmatched_offer": len(offer) - len(common),
    }


def forward_delta_in_window(data, window):
    series = span_series_in_window(data, "gpen_forward_series", window)
    if len(series) < 2:
        return {"entries": len(series), "legacy": None, "resident": None, "total": None,
                "sufficient": False}
    legacy = int(series[-1][1]) - int(series[0][1])
    resident = int(series[-1][2]) - int(series[0][2])
    return {"entries": len(series), "legacy": legacy, "resident": resident,
            "total": legacy + resident, "sufficient": True}


def sink_entries_in_window(data, window):
    start, end = window["target_window"]
    entries = []
    for item in data.get("render_sink_sequences") or []:
        if isinstance(item, dict):
            stamp = item.get("time")
            if stamp is not None and start - .10 <= float(stamp) <= end + .10:
                entries.append(item)
        elif isinstance(item, (list, tuple)) and len(item) >= 2:
            # Compatibility with the initial Generation IV smoke schema.
            stamp, sequence = item[0], item[1]
            if sequence is not None and start - .10 <= float(stamp) <= end + .10:
                entries.append({"time": stamp, "sequence": sequence, "kind": "unknown"})
    return entries


def sink_sequences_in_window(data, window):
    return [item["sequence"] for item in sink_entries_in_window(data, window)
            if item.get("sequence") is not None]


def validate_execution(data, rows, window, workload, layer, variant):
    proof = {"layer": layer, "checks": [], "failed": []}

    def require(name, condition, detail):
        proof["checks"].append({"name": name, "passed": bool(condition), "detail": detail})
        if not condition:
            proof["failed"].append(name)

    validation = data.get("validation") or {}
    require("benchmark instrumentation clean", not validation.get("error"),
            validation.get("error") or "no instrumentation exception")
    require("GPEN counter instrumentation attached", validation.get("gpen_counter_attached") is True,
            "attached=%r" % validation.get("gpen_counter_attached"))

    if layer in ("render", "transport"):
        series = series_in_window(data, window)
        frames_delta = rendered_delta = 0
        if len(series) >= 2:
            frames_delta = int(series[-1][1]) - int(series[0][1])
            rendered_delta = int(series[-1][2]) - int(series[0][2])
        proof["cosmetrix_series_entries"] = len(series)
        proof["cosmetrix_frames_delta"] = frames_delta
        proof["cosmetrix_rendered_delta"] = rendered_delta
        require("cosmetrix invoked in renderer-inclusive layer", frames_delta > 0,
                "frames_delta=%s" % frames_delta)
        if workload.get("expect_cosmetic_render"):
            require("nonzero cosmetic workload rendered pixels", rendered_delta > 0,
                    "rendered_delta=%s" % rendered_delta)
        output = output_throughput(data, window)
        proof["validated_output"] = output
        require("render sink entries structurally valid", output["invalid_entries"] == 0,
                "invalid=%s" % output["invalid_entries"])
        if workload.get("expect_camera_base"):
            require("camera-only output reaches validated sink", output["camera_base_unique"] > 0,
                    "camera_base_unique=%s" % output["camera_base_unique"])
        else:
            require("validated transformed output reaches sink", output["validated_transformed_unique"] > 0,
                    "validated_transformed_unique=%s" % output["validated_transformed_unique"])
    else:
        require("transform layer explicitly excludes renderer", True, "offer suppressed")

    strength = float((workload.get("settings") or {}).get("gpen_strength", 70.0))
    forward = stage_values(rows, "gpen_forward")[1]
    forward_counts = forward_delta_in_window(data, window)
    proof["gpen_forward_stage_samples"] = forward
    proof["gpen_forward_invocations"] = forward_counts
    require("sufficient GPEN counter samples", forward_counts.get("sufficient") is True,
            "entries=%s" % forward_counts.get("entries"))
    if strength > 0 and not workload.get("gpen_optional") and forward_counts.get("sufficient"):
        require("nonzero GPEN neural forward observed", forward_counts["total"] > 0,
                "monotonic invocations=%r stage samples=%s" % (forward_counts, forward))
    first, last = rows[0], rows[-1]
    legacy_bypass = int(last.get("gpen_forward_bypassed_zero") or 0) - int(first.get("gpen_forward_bypassed_zero") or 0)
    resident_bypass = int(last.get("residency_forward_bypassed_zero") or 0) - int(first.get("residency_forward_bypassed_zero") or 0)
    proof["gpen_zero_bypass_delta"] = {"legacy": legacy_bypass, "resident": resident_bypass}
    if strength == 0 and variant != "pre-nulltrix":
        require("optimized zero GPEN bypass observed", legacy_bypass > 0 or resident_bypass > 0,
                proof["gpen_zero_bypass_delta"])
        require("zero GPEN performs zero neural forward", forward_counts.get("sufficient") and forward_counts["total"] == 0,
                "monotonic invocations=%r" % forward_counts)
    return proof


def run_worker(spec, args):
    cmd = [str(args.python), str(HERE / "benchmark_parity.py"), "--worker", json.dumps(spec)]
    env = dict(os.environ)
    env["DOT_FLUXCORE_COMPOSITE"] = spec.get("composite", "full")
    if getattr(args, "cosmetrix_profile", None):
        env["DOT_COSMETRIX_PROFILE"] = args.cosmetrix_profile
    completed = subprocess.run(cmd, capture_output=True, text=True,
                               timeout=args.warmup + args.duration + 300, env=env)
    data = parse_marker(completed.stdout, "BENCH_RESULT ")
    if data is None:
        tail = (completed.stderr or completed.stdout)[-3000:]
        raise RuntimeError("%s produced no result (rc=%s): %s" % (spec["name"], completed.returncode, tail))
    rows, window = active_rows(data, args.warmup, args.duration)
    return data, rows, window


def cosmetrix_effect_metrics(rows):
    effects = {}
    for row in rows:
        window = row.get("cosmetrix_effect_window") or {}
        for name, item in window.items():
            values = item.get("values") or []
            effects.setdefault(name, []).extend(float(v) for v in values)
    result = {}
    for name, values in sorted(effects.items()):
        summary = summarize(values)
        if summary is not None:
            result[name] = summary
    first, last = rows[0], rows[-1]
    hits = int(last.get("cosmetrix_mask_hits") or 0) - int(first.get("cosmetrix_mask_hits") or 0)
    misses = int(last.get("cosmetrix_mask_misses") or 0) - int(first.get("cosmetrix_mask_misses") or 0)
    return {"effects": result, "mask_hits_delta": hits, "mask_misses_delta": misses,
            "mask_hit_rate": (hits / float(hits + misses)) if hits + misses else None}


def output_throughput(data, window):
    entries = sink_entries_in_window(data, window)
    sequences = [item["sequence"] for item in entries if item.get("sequence") is not None]
    start, end = window["target_window"]
    duration = max(0.001, float(end) - float(start))
    unique = len(set(sequences))
    by_kind = {}
    transformed_sequences = set()
    passthrough_sequences = set()
    camera_sequences = set()
    revisions = set()
    generations = set()
    avatar_generations = set()
    invalid = 0
    for item in entries:
        kind = item.get("kind", "unknown")
        by_kind[kind] = by_kind.get(kind, 0) + 1
        seq = item.get("sequence")
        if seq is None or item.get("error"):
            invalid += 1
            continue
        if item.get("validated_transformed"):
            transformed_sequences.add(seq)
        if item.get("passthrough"):
            passthrough_sequences.add(seq)
        if item.get("camera_base"):
            camera_sequences.add(seq)
        if item.get("revision") is not None:
            revisions.add(item.get("revision"))
        if item.get("generation") is not None:
            generations.add(item.get("generation"))
        if item.get("avatar_generation_at_sink") is not None:
            avatar_generations.add(item.get("avatar_generation_at_sink"))
    return {"render_sink_sequences": len(sequences), "render_sink_unique": unique,
            "render_sink_unique_fps": unique / duration,
            "render_sink_repeats": len(sequences) - unique,
            "validated_transformed_unique": len(transformed_sequences),
            "validated_transformed_fps": len(transformed_sequences) / duration,
            "passthrough_unique": len(passthrough_sequences),
            "camera_base_unique": len(camera_sequences),
            "kind_counts": by_kind, "invalid_entries": invalid,
            "revisions": sorted(revisions), "generations": sorted(generations),
            "avatar_generations_at_sink": sorted(avatar_generations),
            "sequence_min": min(sequences) if sequences else None,
            "sequence_max": max(sequences) if sequences else None}


def collect_metrics(rows, data=None, window=None):
    metrics = {}
    for key in ("transformed_fps", "processed", "capture", "capture_interval", "capture_distinct",
                "worker_cpu_percent", "gpu_percent", "gpu_vram_used_mib", "worker_working_set_mib",
                "cosmetrix_mean", "cosmetrix_p95", "gpen_mean", "detection_mean", "simswap_mean",
                "composite_mean", "mouth_warp_mean", "ocular_mean"):
        metrics[key] = summarize_rows(rows, key)
    stages = ("processing", "offer_render_validation", "detection_align", "simswap", "gpen_crop", "gpen_forward",
              "gpen_download", "gpen_upload", "gpen_resident_prepare", "gpen_resident_blend",
              "gpen_resident_finish", "gpen_resident_reference", "gpen_resident_download",
              "gpen_host_suffix", "gpen_host_crease", "gpen_host_convert", "gpen_host_tensor",
              "gpen_host_resize", "composite",
              "mouth_landmarks_warp", "mouth_host_download", "mouth_host_convert",
              "mouth_facemesh", "mouth_align_total", "midline_geometry", "midline_remap",
              "philtrum_analyze", "philtrum_photometric", "philtrum_geometry",
              "lip_render_total", "lip_landmark_shift", "lip_analyze", "lip_geometry",
              "lip_compose", "lip_remap", "lip_edge_soften", "mouth_shared_remap",
              "mouth_host_convert_back", "mouth_reupload", "mouth_upload", "ocular",
              "fluxdetail.detail", "pre_crease", "post_crease",
              "cuda_span.simswap", "cuda_span.gpen_forward", "cuda_span.gpen_upload",
              "cuda_span.gpen_download", "cuda_span.gpen_resident_prepare",
              "cuda_span.gpen_resident_blend", "cuda_span.gpen_resident_finish",
              "cuda_span.gpen_resident_download", "cuda_span.mouth_host_download",
              "cuda_span.mouth_reupload", "cuda_span.mouth_upload", "cuda_span.fluxdetail.detail",
              "neotrix.geometry", "neotrix.appearance", "face_geometry")
    stage_metrics = {}
    exact_flags = {}
    counts = {}
    for stage in stages:
        summary, count, exact = stage_values(rows, stage)
        if summary is not None:
            stage_metrics[stage] = summary
            counts[stage] = count
            exact_flags[stage] = exact
    # Pair timing spans by explicit capture sequence.  Matching array lengths
    # alone are not evidence that samples belong to the same frame.
    if data is not None and window is not None:
        paired = paired_critical_path(data, window)
        metrics["render_critical_path"] = paired["paired"]
        metrics["render_critical_path_samples"] = paired["paired_sequences"]
        metrics["render_critical_path_unmatched"] = {
            "processing": paired["unmatched_processing"], "offer": paired["unmatched_offer"]}
    metrics["cosmetrix_effects"] = cosmetrix_effect_metrics(rows)
    if data is not None and window is not None:
        metrics["validated_output"] = output_throughput(data, window)
    metrics["stage"] = stage_metrics
    metrics["stage_samples"] = counts
    metrics["stage_exact_frame_values"] = exact_flags
    return metrics


def hardware_metadata():
    meta = {"platform": platform.platform(), "processor": platform.processor(),
            "python": sys.version, "machine": platform.machine()}
    try:
        import torch
        meta.update({"torch": torch.__version__, "cuda_available": torch.cuda.is_available(),
                     "torch_cuda": torch.version.cuda,
                     "gpu_name": torch.cuda.get_device_name(0) if torch.cuda.is_available() else None,
                     "gpu_capability": torch.cuda.get_device_capability(0) if torch.cuda.is_available() else None})
        if torch.cuda.is_available():
            p = torch.cuda.get_device_properties(0)
            meta["gpu_total_memory_mib"] = round(p.total_memory / 1048576, 1)
    except Exception as exc:
        meta["torch_error"] = repr(exc)
    try:
        import cv2
        meta["opencv"] = cv2.__version__
    except Exception:
        pass
    return meta


def settings_for(gpen, extra=None):
    values = {"gpen_strength": float(gpen)}
    if extra:
        values.update(extra)
    return values


def workloads():
    active_complexion = {
        "cosmetrix_enabled": True, "cosmetrix_identity_swap": True,
        "complexion_foundation_enabled": True, "complexion_foundation_intensity": 35,
        "complexion_redness_reduction": 20,
        "complexion_blush_enabled": True, "complexion_blush_intensity": 20,
    }
    active_makeup = dict(active_complexion)
    active_makeup.update({
        "eyeshadow_enabled": True, "eyeshadow_intensity": 30,
        "eyebrow_enabled": True, "eyebrow_intensity": 25,
        "lip_color_enabled": True, "lip_color_opacity": 45,
        "lip_color_finish": "satin",
    })
    mixed_cosmetics = {
        "cosmetrix_enabled": True, "cosmetrix_identity_swap": True,
        "complexion_foundation_enabled": True, "complexion_foundation_intensity": 35,
        "complexion_blush_enabled": True, "complexion_blush_intensity": 0,
        "lip_color_enabled": True, "lip_color_opacity": 0,
        "lip_color_finish": "satin",
    }
    zero_cosmetics = {
        "cosmetrix_enabled": True, "cosmetrix_identity_swap": True,
        "complexion_foundation_enabled": True, "complexion_foundation_intensity": 0,
    }
    ocular = {"eye_fx_strength": 55, "eye_fx_width": 22, "eye_fx_almond": 18}
    mouth = {"philtrum_shorten": 14, "philtrum_soften": 12,
             "lip_width": 10, "lip_upper_fullness": 12, "crease_smooth": 25}
    geometry = {"jaw_width": -25, "chin_length": 8, "neotrix_strength": 70}
    refinement = dict(ocular)
    refinement.update({"midline_align": 18, "crease_smooth": 25})
    dermatrix = {
        "cosmetrix_enabled": True, "cosmetrix_identity_swap": True,
        "complexion_blemish_enabled": True, "complexion_blemish_mode": "automatic",
        "complexion_blemish_strength": 60,
    }
    camera_only = {
        "cosmetrix_enabled": True, "cosmetrix_identity_swap": False,
        "complexion_foundation_enabled": True, "complexion_foundation_intensity": 25,
    }
    combined = dict(active_makeup)
    combined.update(refinement)
    return [
        ("gpen0", settings_for(0), {}),
        ("gpen1", settings_for(1), {}),
        ("gpen35", settings_for(35), {}),
        ("gpen60", settings_for(60), {}),
        ("gpen70", settings_for(70), {}),
        ("gpen100", settings_for(100), {}),
        ("geometry_active", settings_for(70, geometry), {}),
        ("mouth_active", settings_for(70, mouth), {}),
        ("ocular_active", settings_for(70, ocular), {}),
        ("refinement_active", settings_for(70, refinement), {}),
        ("gpen0_refinement", settings_for(0, refinement), {}),
        ("complexion_active", settings_for(70, active_complexion), {"expect_cosmetic_render": True}),
        ("makeup_active", settings_for(70, active_makeup), {"expect_cosmetic_render": True}),
        ("cosmetic_zero", settings_for(70, zero_cosmetics), {}),
        ("cosmetic_mixed", settings_for(70, mixed_cosmetics), {"expect_cosmetic_render": True}),
        ("dermatrix_active", settings_for(70, dermatrix), {}),
        ("camera_only_cosmetics", settings_for(70, camera_only), {"expect_cosmetic_render": True, "gpen_optional": True, "expect_camera_base": True}),
        ("combined_active", settings_for(70, combined), {"expect_cosmetic_render": True}),
    ]


def freeze_dot_baseline(series_dir):
    """Freeze the complete manifest-rooted DOT tree for one benchmark series."""
    source_root = ROOT / "vendor" / "dot"
    baseline_root = Path(series_dir) / "dot-root"
    copied = hardlinked = 0
    for path in sorted(source_root.rglob("*")):
        if path.is_dir() or "__pycache__" in path.parts or path.suffix == ".pyc":
            continue
        rel = path.relative_to(source_root).as_posix()
        target = baseline_root / rel
        target.parent.mkdir(parents=True, exist_ok=True)
        if rel in IMMUTABLE_MODEL_PAYLOADS:
            try:
                os.link(path, target)
                hardlinked += 1
            except OSError:
                shutil.copyfile(path, target)
                copied += 1
        else:
            shutil.copyfile(path, target)
            copied += 1
    return {"root": baseline_root, "source": baseline_root / "src" / "dot",
            "copied_files": copied, "hardlinked_model_payloads": hardlinked}


def freeze_current_variant(series_dir):
    """Freeze the working Gen III/IV first-party implementation for a series."""
    dest = Path(series_dir) / "gen3-current"
    dest.parent.mkdir(parents=True, exist_ok=True)
    shutil.copytree(ROOT / "engine", dest / "engine",
                    ignore=shutil.ignore_patterns("__pycache__", "*.pyc"))
    shutil.copytree(ROOT / "vendor" / "fluxrefine" / "rc3", dest / "rc3",
                    ignore=shutil.ignore_patterns("__pycache__", "*.pyc"))
    return {"engine": dest / "engine", "rc3": dest / "rc3",
            "label": "frozen current Generation III/IV implementation"}


def variant_map():
    return {
        "pre-nulltrix": {
            "engine": VARIANT_ROOT / "pre-nulltrix" / "engine",
            "rc3": VARIANT_ROOT / "pre-nulltrix" / "rc3",
            "label": "pre-NULLTRIX isolated recovery implementation",
        },
        "gen1-reconstructed": {
            "engine": VARIANT_ROOT / "gen1-reconstructed" / "engine",
            "rc3": VARIANT_ROOT / "gen1-reconstructed" / "rc3",
            "label": "partial Generation I reconstruction; Gen II eye guards reverted",
        },
        "gen2": {
            "engine": VARIANT_ROOT / "gen2" / "engine",
            "rc3": VARIANT_ROOT / "gen2" / "rc3",
            "label": "frozen Generation II implementation",
        },
        "gen3-precosmetrix": {
            "engine": VARIANT_ROOT / "gen3-precosmetrix" / "engine",
            "rc3": VARIANT_ROOT / "gen3-precosmetrix" / "rc3",
            "label": "frozen Generation III implementation immediately before NULLTRIX IV COSMETRIX optimization",
        },
        "gen3-prerefinement": {
            "engine": VARIANT_ROOT / "gen3-prerefinement" / "engine",
            "rc3": VARIANT_ROOT / "gen3-prerefinement" / "rc3",
            "label": "frozen Generation III implementation before NULLTRIX IV refinement arithmetic optimization",
        },
        "gen3-current": {
            "engine": ROOT / "engine",
            "rc3": ROOT / "vendor" / "fluxrefine" / "rc3",
            "label": "current Generation III production implementation",
        },
    }


def tree_file_hashes(root, prefix):
    root = Path(root)
    files = {}
    if not root.exists():
        return files
    for path in sorted(root.rglob("*")):
        if path.is_dir() or "__pycache__" in path.parts or path.suffix == ".pyc":
            continue
        rel = path.relative_to(root).as_posix()
        files[prefix + "/" + rel] = sha256(path)
    return files


def digest_manifest_entries(entries):
    canonical = json.dumps(entries, sort_keys=True, separators=(",", ":")).encode("utf-8")
    return hashlib.sha256(canonical).hexdigest()


def dot_baseline_evidence(source):
    source = Path(source)
    dot_root = source.parent.parent
    mutable = {}
    models = {}
    for path in sorted(dot_root.rglob("*")):
        if path.is_dir() or "__pycache__" in path.parts or path.suffix == ".pyc":
            continue
        rel = path.relative_to(dot_root).as_posix()
        if rel in IMMUTABLE_MODEL_PAYLOADS:
            models[rel] = {"sha256": sha256(path), "bytes": path.stat().st_size,
                           "identity": "immutable-model-payload"}
        else:
            mutable["dot/" + rel] = sha256(path)
    missing = sorted(set(IMMUTABLE_MODEL_PAYLOADS) - set(models))
    return {"root": str(dot_root), "source": str(source),
            "mutable_files": mutable, "model_payloads": models,
            "mutable_digest": digest_manifest_entries(mutable),
            "model_digest": digest_manifest_entries(models),
            "mutable_file_count": len(mutable), "model_count": len(models),
            "warnings": (["missing model payloads: " + ",".join(missing)] if missing else [])}


def variant_evidence(name, spec):
    files = {}
    files.update(tree_file_hashes(spec["engine"], "engine"))
    files.update(tree_file_hashes(spec["rc3"], "rc3"))
    registry = spec["engine"] / "parameter_registry.json"
    return {"name": name, "label": spec["label"], "engine": str(spec["engine"]),
            "rc3": str(spec["rc3"]), "sha256": files,
            "file_count": len(files),
            "snapshot_digest": digest_manifest_entries(files),
            "parameter_registry_sha256": sha256(registry) if registry.is_file() else None}


def main():
    parser = argparse.ArgumentParser()
    parser.add_argument("--python", type=Path, default=ROOT / "runtime" / "python.exe")
    parser.add_argument("--source", type=Path, default=ROOT / "vendor" / "dot" / "src" / "dot")
    parser.add_argument("--avatar", type=Path, default=HERE / "generated" / "art0.png")
    parser.add_argument("--target", type=Path, default=HERE / "generated" / "art1.png")
    parser.add_argument("--trials", type=int, default=2)
    parser.add_argument("--duration", type=int, default=10)
    parser.add_argument("--warmup", type=int, default=4)
    parser.add_argument("--output", type=Path, default=HERE / "generated" / "nulltrix3-benchmark.json")
    parser.add_argument("--resolutions", type=lambda s: tuple(int(x) for x in s.split("x")),
                        action="append", default=None)
    parser.add_argument("--variants", default="pre-nulltrix,gen2")
    parser.add_argument("--workloads", default=None,
                        help="comma-separated workload names; default core proof matrix")
    parser.add_argument("--layer", choices=("transform", "render", "transport"), default="render")
    parser.add_argument("--fluxscope", choices=("sampled", "detailed"), default="sampled")
    parser.add_argument("--cosmetrix-profile", choices=("off", "sampled", "detailed"), default=None)
    parser.add_argument("--seed", type=int, default=1337)
    parser.add_argument("--full-matrix", action="store_true")
    args = parser.parse_args()
    if not args.resolutions:
        args.resolutions = [(1280, 720)]

    all_workloads = workloads()
    if args.workloads:
        wanted = set(x.strip() for x in args.workloads.split(",") if x.strip())
        selected = [item for item in all_workloads if item[0] in wanted]
        missing = wanted - {item[0] for item in selected}
        if missing:
            raise SystemExit("unknown workloads: " + ",".join(sorted(missing)))
    elif args.full_matrix:
        selected = all_workloads
    else:
        selected = [item for item in all_workloads if item[0] in
                    ("gpen0", "gpen1", "gpen70", "gpen0_refinement", "refinement_active",
                     "cosmetic_zero", "cosmetic_mixed", "makeup_active")]
    variants = variant_map()
    names = [x.strip() for x in args.variants.split(",") if x.strip()]
    series_stamp = time.strftime("%Y%m%dT%H%M%SZ", time.gmtime()) + ("-%d" % os.getpid())
    series_dir = ROOT / "artifacts" / "nulltrix4" / "variants" / ("series-" + series_stamp)
    frozen_baseline = freeze_dot_baseline(series_dir)
    series_source = frozen_baseline["source"]
    if "gen3-current" in names:
        variants["gen3-current"] = freeze_current_variant(series_dir)
    unknown = set(names) - set(variants)
    if unknown:
        raise SystemExit("unknown variants: " + ",".join(sorted(unknown)))
    for name in names:
        spec = variants[name]
        if not spec["engine"].is_dir() or not spec["rc3"].is_dir():
            raise SystemExit("variant %s is missing isolated engine/rc3 content" % name)

    payload = {
        "schema": "nulltrix-veritas-benchmark-v1",
        "started_utc": time.strftime("%Y-%m-%dT%H:%M:%SZ", time.gmtime()),
        "hardware": hardware_metadata(),
        "methodology": {
            "layer": args.layer,
            "layer_scope": {
                "transform": "offer suppressed; excludes COSMETRIX, validation, queue, encode and transport",
                "render": "production offer path preserved; post-validation publication suppressed",
                "transport": "render plus queue/encode/shared memory; pipe peer and GUI excluded",
            }[args.layer],
            "duration_s": args.duration, "warmup_s": args.warmup, "trials": args.trials,
            "ordering": "deterministic seeded variant-order randomization within each workload/trial",
            "fluxscope": args.fluxscope,
            "frame_metrics": "processing percentiles pooled from raw per-frame benchmark values where available",
        },
        "harness_revision": {"benchmark_nulltrix": sha256(Path(__file__)),
                              "benchmark_parity": sha256(HERE / "benchmark_parity.py"),
                              "verify_heartlink": sha256(HERE / "verify_heartlink.py")},
        "frozen_dot_baseline": dot_baseline_evidence(series_source),
        "frozen_baseline_copying": {"copied_files": frozen_baseline["copied_files"],
                                     "hardlinked_model_payloads": frozen_baseline["hardlinked_model_payloads"]},
        "variants": {name: variant_evidence(name, variants[name]) for name in names},
        "runs": [], "errors": [],
    }

    for width, height in args.resolutions:
        for workload_name, settings, workload_meta in selected:
            workload = dict(workload_meta)
            workload["settings"] = settings
            for trial in range(args.trials):
                order = list(names)
                random.Random(args.seed + zlib.crc32(("%s|%d|%d|%d" % (workload_name, width, height, trial)).encode("ascii"))).shuffle(order)
                for variant in order:
                    spec = variants[variant]
                    run_name = "%s_%s_%s_%dx%d_t%d" % (variant, workload_name, args.layer, width, height, trial + 1)
                    rc3 = spec["rc3"]
                    worker_spec = {
                        "name": run_name, "engine_dir": str(spec["engine"].resolve()),
                        "source": str(series_source.resolve()), "rc3": str(rc3.resolve()),
                        "avatar": str(args.avatar.resolve()), "target": str(args.target.resolve()),
                        "width": width, "height": height, "fps": 60,
                        "gpen": float(settings.get("gpen_strength", 70)),
                        "priority": "normal", "affinity": "os", "composite": "full",
                        "settings": settings, "validation": "off",
                        "duration": args.duration, "warmup": args.warmup,
                        "benchmark_layer": args.layer,
                        "benchmark_raw_stages": True,
                        "fluxscope": args.fluxscope,
                        "source_manifest": sha256(rc3 / "source_hashes.json"),
                        "update_manifest": sha256(rc3 / "update_hashes.json"),
                        "label": variant + " " + workload_name,
                    }
                    print("RUN", run_name, flush=True)
                    started = time.perf_counter()
                    try:
                        data, rows, window = run_worker(worker_spec, args)
                        applied = validate_applied(rows, settings)
                        execution = validate_execution(data, rows, window, workload, args.layer, variant)
                        errors = list(applied["mismatches"]) + execution["failed"]
                        result = {
                            "name": run_name, "variant": variant, "workload": workload_name,
                            "layer": args.layer, "resolution": [width, height], "trial": trial + 1,
                            "settings": settings, "metrics": collect_metrics(rows, data, window), "window": window,
                            "applied_validation": applied, "execution_validation": execution,
                            "rows": rows, "states": data.get("states"),
                            "benchmark_layer": data.get("benchmark_layer"),
                            "render_sink_frames": data.get("render_sink_frames"),
                            "elapsed_s": time.perf_counter() - started,
                            "qualified": not errors,
                        }
                        payload["runs"].append(result)
                        fps = (result["metrics"].get("transformed_fps") or {}).get("mean")
                        proc = ((result["metrics"].get("stage") or {}).get("processing") or {}).get("mean")
                        print(("OK" if not errors else "INVALID"), run_name, "fps", fps, "proc", proc,
                              "errors", errors, flush=True)
                        if errors:
                            payload["errors"].append({"run": run_name, "error": "qualification failed", "details": errors})
                    except Exception as exc:
                        payload["errors"].append({"run": run_name, "error": str(exc)})
                        print("FAIL", run_name, str(exc), flush=True)
                    args.output.parent.mkdir(parents=True, exist_ok=True)
                    args.output.write_text(json.dumps(payload, indent=2), encoding="utf-8")
    payload["finished_utc"] = time.strftime("%Y-%m-%dT%H:%M:%SZ", time.gmtime())
    final_evidence = {name: variant_evidence(name, variants[name]) for name in names}
    payload["variant_integrity_final"] = final_evidence
    final_baseline = dot_baseline_evidence(series_source)
    payload["frozen_dot_baseline_final"] = final_baseline
    mismatched = [name for name in names if final_evidence[name].get("snapshot_digest") != payload["variants"][name].get("snapshot_digest")]
    baseline_stable = (final_baseline.get("mutable_digest") == payload["frozen_dot_baseline"].get("mutable_digest") and
                       final_baseline.get("model_digest") == payload["frozen_dot_baseline"].get("model_digest"))
    payload["frozen_dot_baseline_stable"] = baseline_stable
    payload["variant_integrity_stable"] = not mismatched and baseline_stable
    if mismatched or not baseline_stable:
        payload["errors"].append({"run": "series", "error": "variant or frozen baseline mutated during benchmark", "variants": mismatched, "baseline_stable": baseline_stable})
    args.output.write_text(json.dumps(payload, indent=2), encoding="utf-8")
    print("wrote", args.output)
    return 2 if payload["errors"] else 0


if __name__ == "__main__":
    sys.exit(main())
