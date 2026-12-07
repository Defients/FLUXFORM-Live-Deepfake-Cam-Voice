"""Matched multi-trial A/B benchmark + stability soak for FLUXFORM 0.3.0-b2.

The benchmark deliberately separates three different kinds of evidence:

* ``unleashed_live_replay_full`` — hash-verified stock DOT + RC3 sources running
  the ordinary live cv2 UI loop, with only Camera replaced by generated input.
* ``heartlink_engine_upper_bound`` — the heartlink engine loop with transport
  suppressed.  This is an engine-layer upper bound, not UNLEASHED parity.
* ``b2_*`` — the real FLUXFORM GUI, worker, transport, Clean Output and paint
  paths driven through --benchmark-run.

All rows are retained in the JSON evidence.  Trials are round-robin
interleaved across configurations so ordering effects are visible rather than
hidden by grouped execution.
"""
import argparse
import ctypes
import hashlib
import json
import os
from pathlib import Path
import shutil
import subprocess
import sys
import tempfile
import threading
import time
import traceback
from types import SimpleNamespace

HERE = Path(__file__).resolve().parent
ROOT = HERE.parent
# Audited reference DOT checkout; FLUXFORM_DOT_ROOT overrides the vendored copy.
DOT_ROOT = Path(os.environ.get("FLUXFORM_DOT_ROOT") or (ROOT / "vendor" / "dot"))
SOURCE_MANIFEST = "2d6ab40a99c1c02a39e42608bc65b1456074c6dbdeae8c2e8b1f611460f37c9f"
UPDATE_MANIFEST = "0023039b67defda226cc12c906112c867ab9f08df6a3d6acee1c7fb1d0900207"
GPEN_SOURCE_MANIFEST = "6fe1bee46053db6a1dbcb8ea99412366335b649e154ae8b8aca3b3e08ad1b857"


def sha256(path):
    return hashlib.sha256(Path(path).read_bytes()).hexdigest()


def verified(path, digest, description):
    path = Path(path)
    if not path.is_file() or sha256(path) != digest:
        raise ValueError(description + " is missing or differs from the audited revision: " + str(path))


def load_registry():
    sys.path.insert(0, str(ROOT / "engine"))
    import registry
    return registry.ensure_loaded()


def unleashed_values():
    """Raw UI-scale control payload reconciled from the UNLEASHED profile.

    Unlike the rejected b1 harness this never divides strings/enums blindly.
    Non-control YAML keys (enabled/linked/debug/preset and nested left/right
    maps) are recorded as skipped instead of being submitted as registry keys.
    """
    params = load_registry()
    import yaml
    values = {}
    skipped = []
    personal = DOT_ROOT / "configs" / "neotrix-user" / "personalized-start.json"
    if not personal.is_file():
        personal = DOT_ROOT / "configs" / "neotrix" / "personalized-start.json"
    data = json.loads(personal.read_text(encoding="utf-8-sig"))
    values["neotrix_strength"] = data.get("strength", 100)
    values["neotrix_geometry_stage"] = data.get("geometry_stage", "post")
    values["neotrix_pose_adaptation"] = data.get("pose_adaptation", True)
    values.update(data.get("geometry") or {})
    for key, value in (data.get("appearance") or {}).items():
        values["look_" + key] = value

    ocular_path = DOT_ROOT / "configs" / "simswap.aesthetrix.ocular.yaml"
    ocular = yaml.safe_load(ocular_path.read_text(encoding="utf-8-sig")) or {}
    for key, value in ocular.items():
        if key in ("enabled", "linked", "debug", "preset"):
            skipped.append("ocular." + key)
            continue
        if isinstance(value, dict):
            skipped.append("ocular." + key + " (nested map)")
            continue
        if key == "color":
            pid = "eye_fx_iris_color"
            ui = str(value).lower()
            if not ui.startswith("#"):
                ui = "#" + ui
        else:
            pid = "eye_fx_" + key
            if not isinstance(value, (int, float)) or isinstance(value, bool):
                skipped.append("ocular." + key + " (non-scalar)")
                continue
            ui = value * 100
            ui = int(round(ui)) if abs(ui - round(ui)) < 1e-9 else round(ui, 2)
        if pid in params:
            values[pid] = ui
        else:
            skipped.append("ocular." + key + " (no registry control)")

    values["gpen_strength"] = 70.0
    values["crease_smooth"] = 0.0
    values["midline_align"] = 0.0
    values["fluxshadow_strength"] = 0
    import registry
    values = registry.validate_values(values)
    return values, {"skipped_non_control_keys": skipped,
                    "personalized_start": str(personal),
                    "ocular_profile": str(ocular_path)}


def replay_scene(target, width, height):
    import cv2
    import numpy as np
    size = min(height - 80, int(height * 0.89))
    scene = np.full((height, width, 3), 110, np.uint8)
    patch = cv2.resize(target, (size, size))
    y0, x0 = (height - size) // 2, (width - size) // 2
    scene[y0:y0 + size, x0:x0 + size] = patch
    return scene


def validation_capture(heartlink, validation):
    """Wrap Bridge.tick solely to capture the live objects after application.

    This is evidence capture for the isolated benchmark worker, not an engine
    behavior change.  It lets the harness prove actual applied values rather
    than inferring them from the requested payload.
    """
    original_tick = heartlink.Bridge.tick

    def observed(self, neotrix, opt, scope, *args, **kwargs):
        # Benchmark-only monotonic instrumentation.  These counters are not
        # sampled; they wrap the actual neural entry points once the live
        # objects exist, without changing production source or call semantics.
        try:
            if scope is not None and not getattr(scope, "_bench_sequence_patch", False):
                original_finish = scope.finish
                def finish_with_sequence():
                    sequence = getattr(scope, "sequence", None)
                    before = len(scope.samples.get("processing", ()))
                    original_finish()
                    values = scope.samples.get("processing", ())
                    if len(values) > before:
                        validation.setdefault("processing_spans", []).append(
                            [time.perf_counter() - float(validation.get("t0") or 0.0),
                             sequence, float(values[-1])])
                scope.finish = finish_with_sequence
                scope._bench_sequence_patch = True
            enhancer = getattr(opt, "face_enhancer", None)
            facegan = getattr(enhancer, "facegan", None) if enhancer is not None else None
            if facegan is not None and not getattr(facegan, "_bench_forward_patch", False):
                wrapped_entrypoint = False
                if hasattr(facegan, "process"):
                    original_process = facegan.process
                    def process_counted(*args, **kwargs):
                        validation["gpen_legacy_forward_invocations"] = int(
                            validation.get("gpen_legacy_forward_invocations") or 0) + 1
                        return original_process(*args, **kwargs)
                    facegan.process = process_counted
                    wrapped_entrypoint = True
                if hasattr(facegan, "process_rgb_tensor"):
                    original_resident = facegan.process_rgb_tensor
                    def resident_counted(*args, **kwargs):
                        validation["gpen_resident_forward_invocations"] = int(
                            validation.get("gpen_resident_forward_invocations") or 0) + 1
                        return original_resident(*args, **kwargs)
                    facegan.process_rgb_tensor = resident_counted
                    wrapped_entrypoint = True
                facegan._bench_forward_patch = True
                validation["gpen_counter_attached"] = wrapped_entrypoint
        except Exception as exc:
            validation["error"] = "benchmark counter instrumentation failed: " + repr(exc)
        result = original_tick(self, neotrix, opt, scope, *args, **kwargs)
        try:
            if self.revision >= 2 and validation.get("sample") is None:
                settings = getattr(neotrix, "settings", None)
                eyes, active = getattr(opt, "_ocular_state", ({}, False))
                validation["sample"] = {
                    "jaw_width": getattr(settings, "geometry", {}).get("jaw_width"),
                    "neotrix_strength": getattr(settings, "strength", None),
                    "eye_fx_strength": round(float(eyes.get("strength", 0.0)) * 100, 3),
                    "eye_fx_almond": round(float(eyes.get("almond", 0.0)) * 100, 3),
                    "eye_fx_iris_color": eyes.get("color"),
                    "gpen_strength": round(float(getattr(opt, "gpen_strength", 0.0)) * 100, 3),
                    "ocular_active": bool(active),
                    "revision": self.revision,
                }
        except Exception as exc:
            validation["error"] = "validation capture failed: " + repr(exc)
        try:
            # Renderer invocation is execution evidence independent of whether a
            # particular benchmark layer queues or transports the finished frame.
            now = time.perf_counter() - float(validation.get("t0") or 0.0)
            validation.setdefault("cosmetrix_series", []).append([
                now, int(self.cosmetrix.frames), int(self.cosmetrix.rendered),
                int(self.cosmetrix.bypassed), int(self.revision),
            ])
            validation.setdefault("gpen_forward_series", []).append([
                now, int(validation.get("gpen_legacy_forward_invocations") or 0),
                int(validation.get("gpen_resident_forward_invocations") or 0),
            ])
        except Exception:
            pass
        return result

    heartlink.Bridge.tick = observed


def validate_representative(sample):
    expected = {"jaw_width": -60, "neotrix_strength": 85, "eye_fx_strength": 67,
                "eye_fx_almond": 32, "eye_fx_iris_color": "#400080", "gpen_strength": 70}
    mismatches = []
    for key, wanted in expected.items():
        actual = (sample or {}).get(key)
        if isinstance(wanted, str):
            ok = str(actual).lower() == wanted
        else:
            try:
                ok = abs(float(actual) - wanted) <= .51
            except (TypeError, ValueError):
                ok = False
        if not ok:
            mismatches.append("%s expected %r got %r" % (key, wanted, actual))
    if not (sample or {}).get("ocular_active"):
        mismatches.append("ocular pass is not active")
    return mismatches


def run_worker(config):
    """Isolated heartlink engine-layer worker.

    Transport is deliberately suppressed; the result is a raw engine upper
    bound only.  Settings are raw UI-scale values and commands.extended=True
    for b2, so no blind /100 conversion occurs.  Warm-up is trimmed by explicit
    telemetry timestamps in the parent process.
    """
    sys.path.insert(0, config["engine_dir"])
    sys.path.append(str(HERE))
    import cv2
    import numpy as np
    import heartlink
    import shm_transport
    # Focused A/B harnesses may carry an explicitly reconstructed pinned-source
    # manifest.  These per-process overrides never mutate production constants.
    if config.get("source_manifest"):
        heartlink.SOURCE_MANIFEST = config["source_manifest"]
    if config.get("update_manifest"):
        heartlink.UPDATE_MANIFEST = config["update_manifest"]
    from portal_worker import CONTROLS
    from verify_heartlink import replay_factory

    target = cv2.imdecode(np.fromfile(config["target"], dtype=np.uint8), cv2.IMREAD_COLOR)
    width, height = config["width"], config["height"]
    scene = replay_scene(target, width, height)
    commands = SimpleNamespace(stop=threading.Event(), current=(1, {}), extended=True)
    opts = SimpleNamespace(mode="replace", source=Path(config["source"]).resolve(),
                           rc3=Path(config["rc3"]).resolve(), avatar=Path(config["avatar"]).resolve(),
                           device="cam-" + "0" * 24, backend="auto", width=width, height=height,
                           fps=config["fps"], gpen=config.get("gpen", 70),
                           priority=config.get("priority", "normal"),
                           affinity=config.get("affinity", "os"),
                           composite=config.get("composite", "full"),
                           overlap=config.get("overlap", "off"),
                           gpen_ahead=config.get("gpen_ahead", "on"),
                           fluxscope=config.get("fluxscope", "sampled"),
                           benchmark_raw_stages=bool(config.get("benchmark_raw_stages")),
                           session_dir=None, shm_slot_bytes=None)
    rows = []
    frames = [0]
    t0 = time.perf_counter()
    profile_applied_at = [None]
    validation = {"mode": config.get("validation", "strict"), "sample": None,
                  "mismatches": [], "error": None, "t0": t0,
                  "gpen_counter_attached": False}
    validation_capture(heartlink, validation)

    def send(kind, rev, payload):
        frames[0] += 1

    def event(kind, revision, payload):
        if kind == 4:
            row = dict(payload)
            bench_time = time.perf_counter() - t0
            window = float(payload.get("window_seconds") or 1.0)
            row["_row_index"] = len(rows)
            row["_bench_time"] = bench_time
            row["_window_start_bench_time"] = bench_time - window
            rows.append(row)
        elif kind == 2:
            event_states.append(str(payload.get("state", "")))

    event_states = []
    if config.get("benchmark_raw_stages"):
        # Keep raw per-frame stage values in benchmark processes only.  This is
        # applied dynamically so historical engine variants expose the same
        # measurement schema without mutating recovery evidence.
        def consume_stage_window_raw(self):
            result = {}
            with self.stage_lock:
                snapshot = {name: list(values) for name, values in self.stage_windows.items()}
                self.stage_windows.clear()
            for name, values in snapshot.items():
                if values:
                    result[name] = {"n": len(values), "mean": sum(values) / len(values),
                                    "values": values}
            return result
        heartlink.Bridge.consume_stage_window = consume_stage_window_raw
    benchmark_layer = str(config.get("benchmark_layer", "transform")).lower()
    render_sink_frames = [0]
    render_sink_sequences = []
    original_offer = heartlink.Bridge.offer

    def timed_offer(self, *args, **kwargs):
        started = time.perf_counter()
        try:
            return original_offer(self, *args, **kwargs)
        finally:
            elapsed = (time.perf_counter() - started) * 1000.0
            with self.stage_lock:
                self.stage_windows.setdefault("offer_render_validation", []).append(elapsed)
            sequence = args[6] if len(args) > 6 else kwargs.get("sequence")
            validation.setdefault("offer_spans", []).append(
                [time.perf_counter() - float(validation.get("t0") or 0.0), sequence, elapsed])

    if benchmark_layer in ("render", "transport"):
        heartlink.Bridge.offer = timed_offer
    if benchmark_layer == "transform":
        # TRANSFORM excludes everything inside offer(): COSMETRIX/DERMATRIX,
        # fail-closed publication validation, queueing, encoding and transport.
        heartlink.Bridge.offer = lambda self, *unused, **kw: None
    elif benchmark_layer == "render":
        # RENDER preserves the complete production offer() path, including
        # COSMETRIX and privacy validation.  The encoder replacement below
        # preserves the control/telemetry side of the real encoder thread but
        # discards fully validated frames before JPEG/shared-memory transport.
        # This uniform benchmark sink also works for historical variants whose
        # offer() inlined publication before the current narrow hook existed.
        def render_encode_sink(self):
            try:
                while True:
                    with self.condition:
                        self.condition.wait_for(lambda: self.closed or self.message is not None or
                                                self.pending is not None or self.telemetry is not None or
                                                len(self.acks) > 0)
                        if self.closed:
                            return
                        message, self.message = self.message, None
                        telemetry, self.telemetry = self.telemetry, None
                        frame, self.pending = self.pending, None
                        acks = list(self.acks)
                        self.acks.clear()
                    if message:
                        self.event(2, message[0], {"state": message[1]})
                    for payload in acks:
                        requested = payload.get("requested_revision")
                        self.event(8, requested if type(requested) is int else self.revision, payload)
                    if telemetry:
                        self.event(4, *telemetry)
                    if frame is not None:
                        render_sink_frames[0] += 1
                        try:
                            prov = int(frame[8])
                            passthrough = bool(prov & shm_transport.PROV_TRACKING_PASSTHROUGH)
                            camera_base = bool(prov & shm_transport.PROV_CAMERA_BASE)
                            transformed = bool((prov & shm_transport.PROV_SIMSWAP_INFERRED) and
                                               (prov & shm_transport.PROV_COMPOSITED) and
                                               (prov & shm_transport.PROV_PIXEL_CHANGED) and
                                               not passthrough and not camera_base)
                            render_sink_sequences.append({
                                "time": time.perf_counter() - t0,
                                "sequence": int(frame[6]),
                                "revision": int(frame[0]),
                                "generation": int(frame[1]),
                                "avatar_generation_at_sink": int(getattr(self, "avatar_generation", 0)),
                                "provenance": prov,
                                "passthrough": passthrough,
                                "camera_base": camera_base,
                                "validated_transformed": transformed,
                                "kind": ("passthrough" if passthrough else
                                         "camera_base" if camera_base else
                                         "validated_transformed" if transformed else "other"),
                            })
                        except Exception as exc:
                            render_sink_sequences.append({"time": time.perf_counter() - t0,
                                "sequence": None, "error": repr(exc), "kind": "invalid"})
            except Exception as error:
                self.error = error
        heartlink.Bridge.encode = render_encode_sink
    elif benchmark_layer == "transport":
        # TRANSPORT preserves render, validation, queueing and encode/shared-
        # memory work.  The local send callback still suppresses the pipe peer,
        # so this layer does not include GUI presentation.
        pass
    else:
        raise ValueError("benchmark_layer must be transform, render or transport")
    settings = dict(config.get("settings") or {})
    strict = config.get("validation", "strict") == "strict"

    def apply_profile():
        profile_applied_at[0] = time.perf_counter() - t0
        commands.current = (2, settings)
        if strict:
            # Validate actual live engine objects before opening the measurement
            # window.  Warm-up is five seconds in normal use, ample for the next
            # frame boundary; a failure stops the run before measurement starts.
            deadline = time.perf_counter() + max(2.0, min(4.5, config["warmup"] - .2))
            while time.perf_counter() < deadline and validation.get("sample") is None and not commands.stop.is_set():
                time.sleep(.025)
            validation["mismatches"] = validate_representative(validation.get("sample"))
            if validation["mismatches"] or validation.get("error"):
                validation["error"] = "; ".join(validation["mismatches"]) or validation["error"]
                commands.stop.set()
                return
            validation["passed_before_measurement"] = True
        threading.Timer(config["warmup"] + config["duration"], commands.stop.set).start()

    def event_wrap(kind, revision, payload):
        if kind == 2 and str(payload.get("state", "")).startswith("Models"):
            threading.Timer(1.5, apply_profile).start()
        event(kind, revision, payload)

    timeout = threading.Timer(config["warmup"] + config["duration"] + 240, commands.stop.set)
    timeout.start()
    try:
        heartlink.run(opts, commands, CONTROLS, send, event_wrap,
                      replay_factory(scene, None, None, None,
                                     config["warmup"] + config["duration"] + 200))
    finally:
        timeout.cancel()
    payload = {"rows": rows, "frames": frames[0], "profile_applied_at": profile_applied_at[0],
               "validation": validation, "states": event_states,
               "benchmark_layer": benchmark_layer,
               "render_sink_frames": render_sink_frames[0],
               "render_sink_sequences": render_sink_sequences,
               "label": config.get("label", config["name"])}
    print("BENCH_RESULT " + json.dumps(payload))


def stage_stock(source_dir, rc3, work):
    """Hash-verify and stage stock DOT + RC3 overlay without heartlink patches."""
    source_dir = Path(source_dir).resolve()
    rc3 = Path(rc3).resolve()
    work = Path(work)
    root = source_dir.parent.parent
    source_manifest = rc3 / "source_hashes.json"
    update_manifest = rc3 / "update_hashes.json"
    verified(source_manifest, SOURCE_MANIFEST, "RC3 source manifest")
    verified(update_manifest, UPDATE_MANIFEST, "RC3 overlay manifest")
    baseline = json.loads(source_manifest.read_text(encoding="utf-8"))
    overlay = json.loads(update_manifest.read_text(encoding="utf-8"))
    for rel, digest in baseline.items():
        verified(root / rel, digest, "DOT source")
    if ((root / "src" / "dot" / "gpen" / "face_enhancement.py").exists() or
        (root / "src" / "dot" / "gpen" / "face_model").exists()):
        gpen_manifest = rc3 / "restricted_gpen_hashes.json"
        verified(gpen_manifest, GPEN_SOURCE_MANIFEST, "restricted GPEN source manifest")
        restricted = json.loads(gpen_manifest.read_text(encoding="utf-8"))
        for rel, digest in restricted.items():
            verified(root / rel, digest, "restricted GPEN source")
    for rel, digest in overlay.items():
        verified(rc3 / "updates" / rel, digest, "RC3 overlay source")
    shutil.copytree(source_dir, work / "dot", ignore=shutil.ignore_patterns("__pycache__", "*.pyc"))
    for rel in overlay:
        destination = work / Path(rel).relative_to("src")
        destination.parent.mkdir(parents=True, exist_ok=True)
        shutil.copyfile(rc3 / "updates" / rel, destination)
    return root, len(baseline), len(overlay)


def copy_unleashed_semantics(root, work):
    """Copy (never mutate) the same semantic config files used by run_unleashed."""
    evidence = {}
    profile_src = DOT_ROOT / "configs" / "neotrix-user" / "personalized-start.json"
    if not profile_src.is_file():
        profile_src = DOT_ROOT / "configs" / "neotrix" / "personalized-start.json"
    if not profile_src.is_file():
        raise RuntimeError("personalized-start.json required for the UNLEASHED comparator is missing")
    profile = Path(work) / "personalized-start.json"
    shutil.copyfile(profile_src, profile)

    config_src = DOT_ROOT / "configs" / "simswap.aesthetrix.yaml"
    sidecar_src = DOT_ROOT / "configs" / "simswap.aesthetrix.ocular.yaml"
    if not config_src.is_file():
        config_src = Path(root) / "configs" / "simswap.aesthetrix.yaml"
        sidecar_src = Path(root) / "configs" / "simswap.aesthetrix.ocular.yaml"
    config = Path(work) / "simswap.aesthetrix.yaml"
    sidecar = Path(work) / "simswap.aesthetrix.ocular.yaml"
    shutil.copyfile(config_src, config)
    shutil.copyfile(sidecar_src, sidecar)
    for key, path in (("personalized_start", profile_src), ("simswap_yaml", config_src),
                      ("ocular_sidecar", sidecar_src)):
        evidence[key] = {"source": str(path), "sha256": sha256(path)}
    return profile, config, evidence


def apply_unleashed_scheduler():
    """Match run_unleashed: high priority and hex FFFF affinity."""
    if os.name != "nt":
        return {"priority_requested": "high", "affinity_requested": "FFFF", "note": "Windows-only"}
    kernel32 = ctypes.windll.kernel32
    kernel32.GetCurrentProcess.restype = ctypes.c_void_p
    handle = kernel32.GetCurrentProcess()
    kernel32.SetPriorityClass.argtypes = [ctypes.c_void_p, ctypes.c_uint]
    kernel32.GetPriorityClass.argtypes = [ctypes.c_void_p]
    kernel32.GetPriorityClass.restype = ctypes.c_uint
    kernel32.SetProcessAffinityMask.argtypes = [ctypes.c_void_p, ctypes.c_size_t]
    kernel32.GetProcessAffinityMask.argtypes = [
        ctypes.c_void_p, ctypes.POINTER(ctypes.c_size_t), ctypes.POINTER(ctypes.c_size_t)]
    if not kernel32.SetPriorityClass(handle, 0x00000080):
        raise ctypes.WinError(ctypes.GetLastError())
    mask = 0xFFFF
    if not kernel32.SetProcessAffinityMask(handle, ctypes.c_size_t(mask)):
        raise ctypes.WinError(ctypes.GetLastError())
    proc = ctypes.c_size_t()
    system = ctypes.c_size_t()
    kernel32.GetProcessAffinityMask(handle, ctypes.byref(proc), ctypes.byref(system))
    return {"priority_requested": "high", "affinity_requested": "FFFF",
            "priority_effective": "high" if kernel32.GetPriorityClass(handle) == 0x80 else "unknown",
            "affinity_effective_hex": "0x%X" % proc.value,
            "system_mask_hex": "0x%X" % system.value}


def run_stock_worker(config):
    """True stock UNLEASHED live-replay comparator.

    Only dot.camtrix.capture.Camera is monkeypatched.  The normal stock live
    loop, including cv2.namedWindow/imshow/waitKey and FLUXCORE UI costs, runs.
    """
    result = {"label": "unleashed_live_replay_full"}
    try:
        import cv2
        import numpy as np
        sys.path.append(str(HERE))
        from verify_heartlink import replay_factory

        with tempfile.TemporaryDirectory(prefix="fluxform-stock-unleashed-") as tmp:
            work = Path(tmp)
            root, source_count, overlay_count = stage_stock(config["source"], config["rc3"], work)
            profile, engine_config_path, config_evidence = copy_unleashed_semantics(root, work)
            width, height, fps = config["width"], config["height"], config["fps"]
            camera = work / "camera.json"
            camera.write_text(json.dumps({"camtrix": {
                "device_id": "cam-" + "0" * 24, "backend": "auto", "engine": "native",
                "resolution": [width, height], "fps": fps,
                "allow_physical": True, "mirror": True}}), encoding="utf-8")
            report_path = work / "fluxscope-live.json"
            for name in list(os.environ):
                if name.startswith(("DOT_", "FLUXFORM_")):
                    os.environ.pop(name, None)
            flags = {
                "DOT_FLUX_PROFILE": "equilibrium", "DOT_FLUXCORE_MODE": "fp32_graph",
                "DOT_FLUXCORE_CONCURRENCY": "ahead", "DOT_FLUXCORE_RESIDENCY": "resident",
                "DOT_FLUXCORE_HUD": "cached", "DOT_FLUXCORE_COMPOSITE": config.get("composite", "full"),
                "DOT_FLUXCORE_UI": "wait", "DOT_FLUXSCOPE": "sampled",
                "DOT_FLUXSCOPE_OVERLAY": "off", "DOT_FLUXDETAIL_MODE": "resample",
                "DOT_FLUXPOSE_MODE": "guarded", "DOT_FLUXBLEND_MODE": "off",
                "DOT_FLUXSHADOW_MODE": "off", "DOT_FLUXSTABLE_MODE": "hold",
                "DOT_NEOTRIX_PROFILE": str(profile), "DOT_FLUXSCOPE_REPORT": str(report_path),
                "DOT_CAMTRIX_LIVE_TRIAL": json.dumps({"seconds": config["duration"], "warmup": config["warmup"]}, separators=(",", ":"))}
            os.environ.update(flags)
            scheduler = apply_unleashed_scheduler()

            target = cv2.imdecode(np.fromfile(config["target"], dtype=np.uint8), cv2.IMREAD_COLOR)
            scene = replay_scene(target, width, height)
            sys.path.insert(0, str(work))
            old = Path.cwd()
            os.chdir(root)
            try:
                from dot.camtrix import capture
                capture.Camera = replay_factory(scene, None, None, None,
                                                config["warmup"] + config["duration"] + 90)(capture)
                from dot.__main__ import main as dot_main
                dot_main(args=["-c", str(engine_config_path), "--source", str(config["avatar"]),
                               "--use_gpu", "--gpen_type", "gpen_256", "--preset", "natural_live",
                               "--gpen_strength", "0.70", "--crease_smooth", "0.00",
                               "--midline_align", "0.00", "--camtrix-profile", str(camera)],
                         prog_name="FLUXFORM UNLEASHED live replay", standalone_mode=False)
            finally:
                os.chdir(old)
            if not report_path.is_file():
                raise RuntimeError("stock live replay ended without a FLUXSCOPE report")
            report = json.loads(report_path.read_text(encoding="utf-8"))
            if not report.get("trial", {}).get("completed"):
                raise RuntimeError("stock live replay did not complete its active measurement window")
            if not report.get("counts", {}).get("unique_transformed"):
                raise RuntimeError("stock live replay produced no transformed frames")
            result.update({
                "report": report, "scheduler": scheduler, "flags": flags,
                "hash_verification": {"source_entries": source_count, "overlay_entries": overlay_count,
                                      "heartlink_camera_bridge_patches": False,
                                      "monkeypatched": ["dot.camtrix.capture.Camera"]},
                "config_evidence": config_evidence,
                "output_path": "ordinary stock cv2 namedWindow/imshow/waitKey live preview loop",
                "opencv_gui": "executed"})
    except Exception as exc:
        result["error"] = str(exc)
        result["traceback_tail"] = traceback.format_exc()[-3000:]
        if "cv2" in result["traceback_tail"].lower() or "opencv" in result["traceback_tail"].lower():
            result["opencv_gui"] = "failed in automation context"
    print("STOCK_RESULT " + json.dumps(result))
    if result.get("error"):
        raise SystemExit(2)


def summarize(rows, keys):
    out = {}
    for key in keys:
        vals = [row[key] for row in rows if row.get(key) is not None]
        if not vals:
            continue
        try:
            nums = [float(v) for v in vals]
        except (TypeError, ValueError):
            continue
        nums.sort()
        out[key] = {"mean": sum(nums) / len(nums),
                    "median": nums[len(nums) // 2], "samples": len(nums),
                    "min": nums[0], "max": nums[-1]}
    return out


def trial_summary(per_trial, keys):
    out = {}
    for key in keys:
        trial_means = [t[key]["mean"] for t in per_trial if t.get(key)]
        if not trial_means:
            continue
        trial_means.sort()
        out[key] = {"trial_means": trial_means,
                    "median": trial_means[len(trial_means) // 2],
                    "mean": sum(trial_means) / len(trial_means)}
    return out


GUI_KEYS = ["processed", "transformed_fps", "sent", "capture", "clean_paint_unique_fps",
            "studio_paint_unique_fps", "wire_accepted_fps", "age50", "age95", "age99",
            "display_age_p50_ms", "display_age_p95_ms", "display_age_p99_ms",
            "clean_paint_age_mean_ms", "clean_paint_age_p95_ms", "clean_paint_age_p99_ms",
            "clean_present_age_mean_ms", "clean_present_age_p95_ms", "clean_present_age_p99_ms",
            "shm_write_mean_ms", "shm_copy_mean_ms", "bitmap_update_mean_ms", "encode_mean",
            "decode_mean_ms", "pipe_mean", "queue_wait_mean", "managed_mib", "working_set_mib",
            "worker_working_set_mib", "gdi_objects", "process_handles", "gui_cpu_percent",
            "gui_cpu_cores", "worker_cpu_percent", "worker_cpu_cores", "wire_invalid",
            "wire_overwritten", "wire_pool_empty", "shm_drops", "gpu_percent", "gpu_vram_used_mib",
            "roi_calls", "full_fallback_calls", "roi_pixel_ratio"]
ENGINE_KEYS = ["processed", "transformed_fps", "age50", "age95", "age99", "mean", "processing_p95",
               "detection_mean", "simswap_mean", "composite_mean", "gpen_mean", "ocular_mean",
               "mouth_warp_mean", "neotrix_geom_mean", "neotrix_look_mean", "shadow_mean",
               "worker_cpu_percent", "worker_cpu_cores", "worker_working_set_mib",
               "gpu_percent", "gpu_vram_used_mib", "roi_calls", "full_fallback_calls"]
STOCK_KEYS = ["processed", "transformed_fps", "delivered_fps", "capture", "age50", "age95", "age99",
              "display_age_p50_ms", "display_age_p95_ms", "display_age_p99_ms",
              "detection_mean", "simswap_mean", "composite_mean", "gpen_mean", "ocular_mean",
              "mouth_warp_mean", "loop_mean", "loop_p95", "imshow_mean", "ui_events_mean",
              "gpu_percent", "gpu_vram_used_mib", "roi_calls", "full_fallback_calls"]


def stage_mean(stages, *names):
    for name in names:
        value = (stages.get(name) or {}).get("mean")
        if value is not None:
            return value
    return None


def stock_row(report):
    fps = report.get("fps") or {}
    stages = report.get("stages_ms") or {}
    age = stages.get("age_to_preview") or {}
    device = (report.get("device_samples") or {}).get("metrics") or {}
    live = report.get("live_loop") or {}
    counts = live.get("composite_counts") or {}
    row = {
        "processed": fps.get("unique_transformed"), "transformed_fps": fps.get("unique_transformed"),
        "delivered_fps": fps.get("preview"), "capture": fps.get("capture"),
        "age50": age.get("p50"), "age95": age.get("p95"), "age99": age.get("p99"),
        "display_age_p50_ms": age.get("p50"), "display_age_p95_ms": age.get("p95"),
        "display_age_p99_ms": age.get("p99"),
        "detection_mean": stage_mean(stages, "detection_align"),
        "simswap_mean": stage_mean(stages, "simswap"),
        "composite_mean": stage_mean(stages, "composite"),
        "gpen_mean": stage_mean(stages, "gpen_crop", "gpen_full_frame"),
        "ocular_mean": stage_mean(stages, "ocular"),
        "mouth_warp_mean": stage_mean(stages, "mouth_landmarks_warp"),
        "loop_mean": stage_mean(stages, "live.loop_processed"),
        "loop_p95": (stages.get("live.loop_processed") or {}).get("p95"),
        "imshow_mean": stage_mean(stages, "live.imshow"),
        "ui_events_mean": stage_mean(stages, "live.ui_events"),
        "gpu_percent": (device.get("gpu_percent") or {}).get("mean"),
        "gpu_vram_used_mib": (device.get("used_mib") or {}).get("mean"),
        "roi_calls": counts.get("roi_calls", 0),
        "full_fallback_calls": counts.get("full_fallback_calls", 0),
    }
    return row


def parse_marker(stdout, marker):
    for line in stdout.splitlines():
        if line.startswith(marker):
            return json.loads(line[len(marker):])
    return None


def engine_config(config, args):
    spec = dict(config)
    spec.update(engine_dir=str(config["engine_dir"]), source=str(args.source),
                rc3=str(args.rc3), avatar=str(args.avatar), target=str(args.target),
                duration=args.duration, warmup=args.warmup)
    cmd = [str(args.python), str(HERE / "benchmark_parity.py"), "--worker", json.dumps(spec)]
    env = dict(os.environ)
    env["DOT_FLUXCORE_COMPOSITE"] = config.get("composite", "full")
    completed = subprocess.run(cmd, capture_output=True, text=True,
                               timeout=args.duration + args.warmup + 300, env=env)
    data = parse_marker(completed.stdout, "BENCH_RESULT ")
    if data is None:
        tail = (completed.stderr or completed.stdout)[-2500:]
        raise RuntimeError("engine config %s produced no result (rc=%s): %s" %
                           (config["name"], completed.returncode, tail))
    if data.get("validation", {}).get("error"):
        raise RuntimeError("applied-value validation failed: " + str(data["validation"]))
    rows = data["rows"]
    if data.get("profile_applied_at") is None:
        raise RuntimeError("profile application timestamp missing")
    target_start = float(data["profile_applied_at"]) + args.warmup
    target_end = target_start + args.duration
    active = []
    warmup_rows = []
    for row in rows:
        start = float(row.get("_window_start_bench_time", row["_bench_time"] - 1.0))
        end = float(row["_bench_time"])
        if start >= target_start - .05 and end <= target_end + .75:
            active.append(row)
        elif end < target_start:
            warmup_rows.append(row)
    if len(active) < max(3, args.duration - 2):
        raise RuntimeError("insufficient explicitly-trimmed active rows: %d of %d" %
                           (len(active), len(rows)))
    evidence = {"raw_rows": rows, "active_rows": active, "warmup_rows": warmup_rows,
                "active_row_indices": [r["_row_index"] for r in active],
                "target_window": [target_start, target_end],
                "actual_window": [active[0].get("_window_start_bench_time"), active[-1].get("_bench_time")],
                "profile_applied_at": data["profile_applied_at"],
                "validation": data.get("validation"),
                "effective_config_first": active[0].get("effective_config"),
                "effective_config_last": active[-1].get("effective_config")}
    return active, evidence


def stock_config(config, args):
    spec = dict(config)
    spec.update(source=str(args.source), rc3=str(args.rc3), avatar=str(args.avatar),
                target=str(args.target), duration=args.duration, warmup=args.warmup)
    cmd = [str(args.python), str(HERE / "benchmark_parity.py"), "--stock-worker", json.dumps(spec)]
    completed = subprocess.run(cmd, capture_output=True, text=True,
                               timeout=args.duration + args.warmup + 300)
    data = parse_marker(completed.stdout, "STOCK_RESULT ")
    if data is None:
        tail = (completed.stderr or completed.stdout)[-2500:]
        raise RuntimeError("stock comparator produced no result (rc=%s): %s" % (completed.returncode, tail))
    if data.get("error"):
        raise RuntimeError("stock UNLEASHED live replay failed precisely as reported: " + data["error"])
    row = stock_row(data["report"])
    evidence = {"raw_report": data["report"], "scheduler": data.get("scheduler"),
                "hash_verification": data.get("hash_verification"),
                "config_evidence": data.get("config_evidence"),
                "flags": data.get("flags"), "output_path": data.get("output_path"),
                "opencv_gui": data.get("opencv_gui")}
    return [row], evidence



def read_rows_ndjson(path):
    """Parse benchmark NDJSON into (row events, marker events).

    The NDJSON stream is authoritative row evidence; the compact final JSON is
    only completion metadata.  Rows retain their streamed indices so capped
    in-process history cannot corrupt ordering.
    """
    path = Path(path)
    rows, markers = [], {}
    if not path.is_file():
        return rows, markers
    for line in path.read_text(encoding="utf-8", errors="replace").splitlines():
        if not line.strip():
            continue
        try:
            rec = json.loads(line)
        except ValueError:
            continue
        typ = rec.get("type")
        if typ == "row" and isinstance(rec.get("row"), dict):
            row = rec["row"]
            row["_streamed_index"] = rec.get("streamed_index")
            rows.append(row)
        elif typ:
            markers[typ] = rec
    return rows, markers

def gui_config(config, args, result_path, allow_partial=False):
    env = dict(os.environ)
    env.update({
        "FLUXFORM_BENCH_PRIORITY": config.get("priority", "normal"),
        "FLUXFORM_BENCH_AFFINITY": config.get("affinity", "os"),
        "FLUXFORM_BENCH_COMPOSITE": config.get("composite", "full"),
        "FLUXFORM_BENCH_WIDTH": str(config["width"]),
        "FLUXFORM_BENCH_HEIGHT": str(config["height"]),
        "FLUXFORM_BENCH_FPS": str(config["fps"]),
        "FLUXFORM_BENCH_WARMUP": str(args.warmup),
        "FLUXFORM_BENCH_DURATION": str(config.get("duration", args.duration)),
        "FLUXFORM_BENCH_UNLEASHED": "1" if config.get("unleashed") else "0",
        "FLUXFORM_BENCH_EDGE": "1" if config.get("edge") else "0"})
    if config.get("no_shm"):
        env["FLUXFORM_NO_SHM"] = "1"
    else:
        env.pop("FLUXFORM_NO_SHM", None)
    # The GUI inherits this harness's working directory, but the Python worker
    # is deliberately started in the portable application directory.  Any
    # relative input paths would therefore change meaning across that process
    # boundary; pin every path passed through the GUI/worker chain.
    cmd = [str(args.exe.resolve()), "--benchmark-run", str(args.python.resolve()),
           str(args.source.resolve()), str(args.rc3.resolve()),
           str(HERE / "replay_worker.py"), str(args.avatar.resolve()), str(args.target.resolve()),
           str(result_path.resolve())]
    completed = subprocess.run(cmd, env=env, timeout=config.get("duration", args.duration) + 300)
    ndjson_path = Path(str(result_path) + ".rows.ndjson")
    stream_rows, markers = read_rows_ndjson(ndjson_path)
    final_data = None
    final_error = None
    if result_path.is_file():
        try:
            final_data = json.loads(result_path.read_text(encoding="utf-8"))
        except ValueError:
            final_error = "compact final JSON is not parseable"
    else:
        final_error = "compact final JSON missing"
    if isinstance(final_data, str) or not isinstance(final_data, dict) or final_data.get("result") != "passed":
        final_error = final_error or ("benchmark final status not passed: " + str(final_data)[:500])
    elif final_data.get("stream_error"):
        final_error = "benchmark NDJSON stream error: " + str(final_data.get("stream_error"))[:500]
    if completed.returncode != 0:
        final_error = (final_error + "; " if final_error else "") + "child rc=" + str(completed.returncode)

    start_rec = markers.get("active_start") or {}
    end_rec = markers.get("active_end") or {}
    start_qpc = start_rec.get("qpc")
    end_qpc = end_rec.get("qpc")
    active, warmup_rows = [], []
    if start_qpc is not None:
        for row in stream_rows:
            qpc = row.get("telemetry_qpc")
            if qpc is None:
                continue
            if float(qpc) >= float(start_qpc) and (end_qpc is None or float(qpc) <= float(end_qpc)):
                active.append(row)
            elif float(qpc) < float(start_qpc):
                warmup_rows.append(row)
    evidence = {"raw_rows": active, "warmup_rows": warmup_rows,
                "streamed_rows_total": len(stream_rows), "stream_markers": markers,
                "rows_ndjson": str(ndjson_path),
                "active_row_indices": [r.get("_streamed_index") for r in active],
                "benchmark_config": (final_data or {}).get("config") if isinstance(final_data, dict) else None,
                "compact_final_present": final_error is None,
                "completion_defect": final_error}
    if final_error:
        evidence["ndjson_fallback_rows_preserved"] = len(stream_rows)
        if allow_partial and stream_rows:
            return active or stream_rows, evidence
        raise RuntimeError("gui config %s failed final completion (%s); NDJSON fallback preserved %d rows at %s" %
                           (config["name"], final_error, len(stream_rows), ndjson_path))
    if not active:
        raise RuntimeError("gui config %s completed but produced no active streamed rows" % config["name"])
    return active, evidence


def analyze(results):
    comparator = results.get("unleashed_live_replay_full", {}).get("summary", {})
    base_fps = (comparator.get("delivered_fps") or {}).get("median")
    base_age = (comparator.get("display_age_p95_ms") or {}).get("median")
    rows = []
    for name, entry in results.items():
        if entry.get("layer") != "gui" or entry.get("width") != 1280:
            continue
        summary = entry.get("summary", {})
        clean = (summary.get("clean_paint_unique_fps") or {}).get("median")
        age = (summary.get("display_age_p95_ms") or {}).get("median") or \
              (summary.get("age95") or {}).get("median")
        ratio = clean / base_fps if clean is not None and base_fps else None
        rows.append({"config": name, "clean_fps": clean, "comparator_delivered_fps": base_fps,
                     "throughput_ratio": ratio, "throughput_percent": ratio * 100 if ratio is not None else None,
                     "display_age_p95_ms": age, "comparator_age_p95_ms": base_age,
                     "age_not_worse": age <= base_age if age is not None and base_age is not None else None})
    target = next((row for row in rows if row["config"] == "b2_shm_unleashed_parity_full"), None)
    parity = bool(target and target["throughput_ratio"] is not None and
                  target["throughput_ratio"] >= .95 and target["age_not_worse"])
    return {"comparator": "unleashed_live_replay_full delivered cv2 preview fps",
            "target_config": "b2_shm_unleashed_parity_full",
            "target": ">=95% clean-output throughput and no worse P95 display age",
            "comparisons": rows, "parity_target_met": parity,
            "note": "heartlink_engine_upper_bound and LKG rows are engine-layer references only and are not used for the parity decision"}


def main():
    parser = argparse.ArgumentParser()
    parser.add_argument("--worker", default=None)
    parser.add_argument("--stock-worker", default=None)
    parser.add_argument("--exe", type=Path)
    parser.add_argument("--python", type=Path)
    parser.add_argument("--source", type=Path)
    parser.add_argument("--rc3", type=Path)
    parser.add_argument("--avatar", type=Path)
    parser.add_argument("--target", type=Path)
    parser.add_argument("--lkg-engine", type=Path,
                        default=ROOT / "recovery" / "0.2.0-heartlink-lkg" / "engine")
    parser.add_argument("--trials", type=int, default=3)
    parser.add_argument("--duration", type=int, default=12)
    parser.add_argument("--warmup", type=int, default=5)
    parser.add_argument("--soak", type=int, default=1800)
    parser.add_argument("--json", type=Path, default=HERE / "generated" / "b2-benchmark-parity.json")
    parser.add_argument("--soak-json", type=Path, default=HERE / "generated" / "b2-soak-stability.json")
    parser.add_argument("--skip-soak", action="store_true")
    parser.add_argument("--skip-engine", action="store_true")
    parser.add_argument("--skip-stock", action="store_true")
    parser.add_argument("--skip-lkg", action="store_true")
    args = parser.parse_args()
    if args.worker:
        run_worker(json.loads(args.worker))
        return
    if args.stock_worker:
        run_stock_worker(json.loads(args.stock_worker))
        return

    settings, settings_meta = unleashed_values()
    print("UNLEASHED profile: %d raw UI controls reconciled; skipped %d non-control keys" %
          (len(settings), len(settings_meta["skipped_non_control_keys"])), flush=True)
    configs = []
    if not args.skip_stock:
        configs.append({"name": "unleashed_live_replay_full", "layer": "stock", "width": 1280,
                        "height": 720, "fps": 60, "composite": "full",
                        "label": "stock UNLEASHED live replay, full output path"})
    if not args.skip_engine:
        configs.append({"name": "heartlink_engine_upper_bound", "layer": "engine",
                        "engine_dir": str(ROOT / "engine"), "width": 1280, "height": 720, "fps": 60,
                        "priority": "high", "affinity": "unleashed", "composite": "full",
                        "settings": settings, "validation": "strict", "benchmark_layer": "transform",
                        "label": "heartlink TRANSFORM-layer upper bound only; render and transport suppressed"})
        if not args.skip_lkg:
            configs.append({"name": "lkg_0.2.0_engine_partial_reference", "layer": "engine",
                            "engine_dir": str(args.lkg_engine), "width": 1280, "height": 720, "fps": 60,
                            "priority": "normal", "affinity": "os", "composite": "full",
                            "settings": settings, "validation": "legacy_partial",
                            "label": "partial engine-layer LKG reference only; legacy command surface does not apply the full AESTHETRIX control surface"})
    configs.extend([
        {"name": "b2_jpeg_balanced_full", "layer": "gui", "no_shm": True,
         "width": 1280, "height": 720, "fps": 60, "unleashed": True,
         "priority": "normal", "affinity": "os", "composite": "full"},
        {"name": "b2_shm_balanced_full", "layer": "gui",
         "width": 1280, "height": 720, "fps": 60, "unleashed": True,
         "priority": "normal", "affinity": "os", "composite": "full"},
        {"name": "b2_shm_accelerated_full", "layer": "gui",
         "width": 1280, "height": 720, "fps": 60, "unleashed": True,
         "priority": "above_normal", "affinity": "os", "composite": "full"},
        {"name": "b2_shm_unleashed_parity_full", "layer": "gui",
         "width": 1280, "height": 720, "fps": 60, "unleashed": True,
         "priority": "high", "affinity": "unleashed", "composite": "full"},
        {"name": "b2_shm_unleashed_parity_roi", "layer": "gui",
         "width": 1280, "height": 720, "fps": 60, "unleashed": True,
         "priority": "high", "affinity": "unleashed", "composite": "roi_bucket"},
        {"name": "b2_shm_1080p30_balanced_full", "layer": "gui",
         "width": 1920, "height": 1080, "fps": 30, "unleashed": True,
         "priority": "normal", "affinity": "os", "composite": "full"},
        {"name": "b2_shm_1080p30_balanced_roi", "layer": "gui",
         "width": 1920, "height": 1080, "fps": 30, "unleashed": True,
         "priority": "normal", "affinity": "os", "composite": "roi_bucket"},
    ])

    results = {config["name"]: {"layer": config["layer"], "width": config["width"],
                                "trials_detail": [], "errors": []} for config in configs}
    keys_for = {"gui": GUI_KEYS, "engine": ENGINE_KEYS, "stock": STOCK_KEYS}
    # Round-robin interleaving: trial 1 of every config, then trial 2, etc.
    for trial in range(args.trials):
        for config in configs:
            keys = keys_for[config["layer"]]
            started = time.perf_counter()
            name = config["name"]
            try:
                if config["layer"] == "engine":
                    rows, evidence = engine_config(config, args)
                elif config["layer"] == "stock":
                    rows, evidence = stock_config(config, args)
                else:
                    result_path = args.json.parent / ("b2-bench-%s-t%d.json" % (name, trial))
                    rows, evidence = gui_config(config, args, result_path)
                summary = summarize(rows, keys)
                detail = {"trial": trial + 1, "summary": summary, "row_count": len(rows),
                          "measurement_rows": rows, "evidence": evidence}
                results[name]["trials_detail"].append(detail)
                fps_seen = summary.get("processed", {}).get("mean")
                delivered = summary.get("clean_paint_unique_fps", summary.get("delivered_fps", {})).get("mean") \
                    if isinstance(summary.get("clean_paint_unique_fps", summary.get("delivered_fps", {})), dict) else None
                print("%-40s trial %d  %5.1fs  transformed=%s delivered=%s" %
                      (name, trial + 1, time.perf_counter() - started,
                       ("%.2f" % fps_seen) if fps_seen else "—",
                       ("%.2f" % delivered) if delivered else "—"), flush=True)
            except Exception as error:
                results[name]["errors"].append("trial %d: %s" % (trial + 1, error))
                print("%-40s trial %d  FAILED %s" % (name, trial + 1, error), flush=True)

    for name, entry in results.items():
        keys = keys_for[entry["layer"]]
        per_trial = [detail["summary"] for detail in entry["trials_detail"]]
        entry["trials_ok"] = len(per_trial)
        entry["trials_total"] = args.trials
        entry["per_trial"] = per_trial
        entry["summary"] = trial_summary(per_trial, keys)
        entry.pop("trials_detail", None) if False else None

    analysis = analyze(results)
    methodology = {
        "portal_version": "0.3.0-b3",
        "ordering": "round-robin interleaved trials across all configurations; grouped ordering effects are documented by per-trial ordering rather than hidden",
        "windowing": "all one-second rows in the declared active measurement window are summarized; no best-one-second cherry picking",
        "engine_upper_bound": "heartlink rows suppress Bridge.offer and therefore measure only engine-layer throughput, not delivered user-visible output",
        "stock_comparator": "unleashed_live_replay_full uses hash-verified stock DOT+RC3, ordinary cv2 namedWindow/imshow/waitKey output, DOT_CAMTRIX_LIVE_TRIAL warmup reset, and only Camera monkeypatched",
        "lkg_limitation": "LKG is a partial engine-layer reference because its legacy command surface predates the complete b2 registry/control semantics; it is not a full FLUXFORM 0.2.0 GUI A/B benchmark",
        "cpu_normalization": "worker/gui cpu_percent = processor-time delta / wall-clock elapsed / logical processor count * 100; *_cpu_cores is the unnormalized busy-core equivalent",
        "warmup": "engine rows carry per-row timestamps/window starts and are explicitly split; GUI benchmark rows carry telemetry_qpc endpoints and --benchmark-run selects rows inside explicit active QPC bounds",
        "profile_validation": "heartlink_engine_upper_bound validates live applied jaw_width=-60, neotrix_strength=85, eye_fx_strength=67, eye_fx_almond=32, iris #400080 and GPEN 70 before measurement",
        "settings_reconciliation": settings_meta,
    }
    payload = {"configs": results, "analysis": analysis, "methodology": methodology,
               "trials": args.trials, "duration_s": args.duration, "warmup_s": args.warmup,
               "unleashed_settings": settings}
    args.json.parent.mkdir(parents=True, exist_ok=True)
    args.json.write_text(json.dumps(payload, indent=2), encoding="utf-8")

    if not args.skip_soak:
        soak_config = {"name": "b2_soak_shm_balanced_full", "layer": "gui", "width": 1280, "height": 720,
                       "fps": 60, "unleashed": True, "priority": "normal", "affinity": "os",
                       "composite": "full", "duration": args.soak}
        print("soak: %ds continuous SHM session with Clean Output open..." % args.soak, flush=True)
        soak_path = args.soak_json.parent / "b2-bench-soak.json"
        try:
            rows, evidence = gui_config(soak_config, args, soak_path)
            minutes = {}
            for i, row in enumerate(rows):
                minutes.setdefault(i // 60, []).append(row)
            soak_keys = ["managed_mib", "working_set_mib", "worker_working_set_mib", "gdi_objects",
                         "process_handles", "gui_cpu_percent", "worker_cpu_percent",
                         "clean_paint_unique_fps", "age95", "wire_invalid", "wire_pool_empty"]
            per_minute = {str(k): summarize(v, soak_keys) for k, v in sorted(minutes.items())}
            first, last = rows[:30], rows[-30:]
            drift = {}
            for key in ("managed_mib", "working_set_mib", "worker_working_set_mib",
                        "gdi_objects", "process_handles", "gui_cpu_percent", "worker_cpu_percent"):
                head = summarize(first, [key]).get(key, {}).get("mean")
                tail = summarize(last, [key]).get(key, {}).get("mean")
                if head is not None and tail is not None:
                    drift[key] = round(tail - head, 3)
            soak_payload = {"result": "passed", "duration_s": args.soak, "rows": len(rows),
                            "per_minute": per_minute,
                            "resource_drift_first30s_vs_last30s": drift,
                            "wire_invalid_total": sum(int(r.get("wire_invalid") or 0) for r in rows),
                            "wire_pool_empty_total": sum(int(r.get("wire_pool_empty") or 0) for r in rows),
                            "raw_rows": rows, "evidence": evidence}
        except Exception as error:
            soak_payload = {"result": "failed", "duration_s": args.soak,
                            "error": str(error), "traceback_tail": traceback.format_exc()[-2500:]}
        args.soak_json.write_text(json.dumps(soak_payload, indent=2), encoding="utf-8")
        print("soak result: %s drift=%s" % (soak_payload["result"], soak_payload.get("resource_drift_first30s_vs_last30s")), flush=True)

    print("\n=== b2 MATCHED A/B SUMMARY (median across trials) ===")
    print("%-42s %11s %11s %9s %9s %9s" % ("config", "trans fps", "delivered", "age50", "age95", "CPU%"))
    for name, entry in results.items():
        s = entry["summary"]
        def m(key):
            return s.get(key, {}).get("median")
        delivered = m("clean_paint_unique_fps") if m("clean_paint_unique_fps") is not None else m("delivered_fps")
        cpu = m("worker_cpu_percent") if m("worker_cpu_percent") is not None else m("gui_cpu_percent")
        print("%-42s %11s %11s %9s %9s %9s" % (
            name,
            "%.2f" % m("transformed_fps") if m("transformed_fps") is not None else ("%.2f" % m("processed") if m("processed") is not None else "—"),
            "%.2f" % delivered if delivered is not None else "—",
            "%.1f" % m("age50") if m("age50") is not None else "—",
            "%.1f" % m("age95") if m("age95") is not None else "—",
            "%.1f" % cpu if cpu is not None else "—"))
    print("parity target met: %s" % analysis["parity_target_met"])
    print("results: %s | soak: %s" % (args.json, args.soak_json))


if __name__ == "__main__":
    main()
