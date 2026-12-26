"""PORTAL adapter for the hash-pinned FLUXREFINE RC3 engine."""
from collections import deque
from contextlib import nullcontext
import hashlib
import json
import os
from pathlib import Path
import shutil
import struct
import sys
import tempfile
import threading
import time

SOURCE_MANIFEST = "0006b80323fc2c4449f6f4e483e9747b52717371ca0da7adaf9421b83ae5943e"
UPDATE_MANIFEST = "6e0fe4d4508480e6300a36881c69b7e58371bb86c779055bcc4a987f925f5902"
GPEN_SOURCE_MANIFEST = "a228e0575b48681f1ade4b586db1318f8cfc499c42d5f162a2864b9e868d9589"
import registry
registry.ensure_loaded()
GEOMETRY_IDS = tuple(registry.subsystem_ids("neotrix_geometry"))
COMPLEXION_IDS = tuple(registry.subsystem_ids("neotrix_complexion"))
APPEARANCE = tuple(p["engine_field"].rsplit(".", 1)[-1]
                   for p in registry.PARAMS.values() if p["subsystem"] == "neotrix_complexion")
OCULAR_IDS = tuple(k for k in registry.PARAMS if k.startswith("eye_fx_"))
OCULAR = tuple(k[7:] for k in OCULAR_IDS if k not in ("eye_fx_strength", "eye_fx_iris_color"))
OCULAR_EFFECT_IDS = tuple(k for k in OCULAR_IDS if k not in ("eye_fx_strength", "eye_fx_iris_color"))
# Gains and ring shape ride along inside the ocular dict but never enable the
# pass on their own — enabled requires master strength and one of the 31
# active effect keys (ocular_settings.EFFECTS), exactly like the reference UI.
OCULAR_GATE_KEYS = frozenset(("eye_fx_ring_width", "eye_fx_ring_softness",
                              "eye_fx_left_gain", "eye_fx_right_gain"))
PHILTRIX_IDS = tuple(registry.subsystem_ids("philtrix"))
LIPTRIX_IDS = tuple(registry.subsystem_ids("liptrix"))
COSMETRIX_IDS = tuple(registry.subsystem_ids("cosmetrix"))
DERMATRIX_IDS = tuple(registry.subsystem_ids("dermatrix"))
HYBRATRIX_IDS = tuple(registry.subsystem_ids("hybratrix"))
OPT_SCALARS = PHILTRIX_IDS + LIPTRIX_IDS + ("crease_smooth", "midline_align")
OPTION_SWITCH_IDS = ("refinement_enabled", "midline_enabled", "oculatrix_enabled",
                     "philtrix_enabled", "liptrix_enabled", "crease_enabled", "gpen_enabled")
MAX_AGE = .300


def verified(path, digest, description):
    if not path.is_file() or hashlib.sha256(path.read_bytes()).hexdigest() != digest:
        raise ValueError(description + " is missing or differs from the audited revision: " + str(path))


def replace_once(source, before, after):
    if source.count(before) != 1:
        raise RuntimeError("RC3 camera bridge boundary changed: " + before.splitlines()[0].strip())
    return source.replace(before, after)


def stage(source_dir, rc3, work):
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
    path = work / "dot" / "dot.py"
    code = path.read_text(encoding="utf-8")
    code = replace_once(code, "from .faceswap_cv2 import FaceswapCVOption\nfrom .fomm import FOMMOption\nfrom .simswap import SimswapOption",
                        "from .simswap import SimswapOption")
    code = replace_once(code, "    ) -> FaceswapCVOption:\n", "    ):\n")
    code = replace_once(code, "        return FaceswapCVOption(\n",
                        "        from .faceswap_cv2 import FaceswapCVOption\n        return FaceswapCVOption(\n")
    code = replace_once(code, "    ) -> FOMMOption:\n", "    ):\n")
    code = replace_once(code, "        return FOMMOption(\n",
                        "        from .fomm import FOMMOption\n        return FOMMOption(\n")
    compile(code, str(path), "exec")
    path.write_text(code, encoding="utf-8")
    path = work / "dot" / "commons" / "camera_utils.py"
    code = path.read_text(encoding="utf-8")
    code = replace_once(code, "    source = find_images_from_path(source)\n    # If a single",
        "    from portal_rc3_sink import bridge\n"
        "    if bridge.probe:\n"
        "        bridge.models_ready(opt)\n"
        "        return\n"
        "    source = find_images_from_path(source)\n    # If a single")
    sibling_start = code.index("    # If a single file was passed")
    sibling_end = code.index("    print(f\"Loaded {len(source)} avatars", sibling_start)
    code = code[:sibling_start] + code[sibling_end:]
    code = replace_once(code, "    pic_a = source[0]\n\n    img_a_whole = cv2.imread(pic_a)\n    change_option(img_a_whole)",
                        "    if not source:\n"
                        "        raise ValueError('No selected avatar image was found')\n"
                        "    pic_a = source[0]\n\n    img_a_whole = cv2.imread(pic_a)\n    change_option(img_a_whole)")
    code = replace_once(code, "    pic_a = source[0]\n\n    img_a_whole = cv2.imread(pic_a)\n    change_option(img_a_whole)",
                        "    pic_a = source[0]\n\n    img_a_whole = bridge.read_image(pic_a)\n    change_option(img_a_whole)")
    code = replace_once(code, '    cap.start()\n    cv2.namedWindow("cam", cv2.WINDOW_GUI_NORMAL)\n'
                              '    cv2.moveWindow("cam", 500, 250)\n    if not locked:\n'
                              '        cv2.setMouseCallback("cam", lambda e, x, y, f, p: _on_derma_mouse(e, x, y, f, process_image))',
                        '    bridge.models_ready(opt)\n    cap.start()')
    code = replace_once(code, '            key = probe.key()\n',
                        '            _tick_res = bridge.tick(neotrix, opt, scope, cap, change_option, worker)\n'
                        '            if not _tick_res:\n'
                        '                break\n'
                        '            if _tick_res is not True:\n'
                        '                source_changed_at = _tick_res\n'
                        '            key = -1\n')
    code = replace_once(code, '                probe.info["timeouts"] += 1\n'
                              '                if stable is not None',
                        '                probe.info["timeouts"] += 1\n'
                        '                if cap.state != "streaming":\n'
                        '                    bridge.black("Waiting for CAMTRIX")\n'
                        '                if stable is not None')
    code = replace_once(code, '                    if neotrix.covered:\n'
                              '                        if scope:\n'
                              '                            scope.finish()\n',
                        '                    if neotrix.covered:\n'
                        '                        if scope:\n'
                        '                            scope.finish()\n'
                        '                        bridge.offer(frame, frame, token, scope, cap, captured, sequence, opt, neotrix)\n')
    code = replace_once(code, '                        else:\n'
                              '                            cv2.imshow("cam", result_frame)\n'
                              '                            if scope:\n'
                              '                                scope.present("preview")\n'
                              '                        continue',
                        '                        continue')
    code = replace_once(code, '                if scope:\n'
                              '                    scope.finish()\n'
                              '                phase = probe.clock()',
                        '                if scope:\n'
                        '                    scope.finish()\n'
                        '                bridge.offer(frame, result_frame, token, scope, cap, captured, sequence, opt, neotrix)\n'
                        '                probe.elapsed("loop_processed", loop_start)\n'
                        '                continue\n'
                        '                phase = probe.clock()')
    compile(code, str(path), "exec")
    path.write_text(code, encoding="utf-8")
    path = work / "dot" / "simswap" / "option.py"
    code = path.read_text(encoding="utf-8")
    code = replace_once(code,
        "        else:\n"
        "            detect_results = None if self._last_mats is None else (\n"
        "                None, self._last_mats\n"
        "            )\n"
        "\n"
        "        neotrix_token = kwargs.get(\"_neotrix_token\")\n",
        "        else:\n"
        "            detect_results = None if self._last_mats is None else (\n"
        "                None, self._last_mats\n"
        "            )\n"
        "\n"
        "        # FLUXFORM adaptive output policy: fresh per-frame detector outcome.\n"
        "        # 0 = detection ran on this frame and found no face; >=1 faces found;\n"
        "        # -1 = no fresh detection this frame (cadence reuse), treated as unsafe.\n"
        "        if packet is not None or do_detect:\n"
        "            self._detect_faces = 0 if detect_results is None else len(detect_results[1])\n"
        "        else:\n"
        "            self._detect_faces = -1\n"
        "        neotrix_token = kwargs.get(\"_neotrix_token\")\n")
    before = (
        "            self.detect_model._last_full_landmarks = mapped\n"
        "            self._last_mats = None if detect_results is None else detect_results[1]\n"
        "\n"
        "        if detect_results is not None and self._last_mats is not None:"
    )
    after = (
        "            self.detect_model._last_full_landmarks = mapped\n"
        "            self._last_mats = None if detect_results is None else detect_results[1]\n"
        "\n"
        "        if getattr(self, \"cosmetrix_camera_only\", False):\n"
        "            if detect_results is not None and self._last_mats is not None:\n"
        "                result_frame = image\n"
        "                if scope is not None:\n"
        "                    scope.face_count += 1\n"
        "                if neotrix and neotrix.settings.geometry_stage == \"post\":\n"
        "                    result_frame, mapped = neotrix.after_composite(result_frame, scope)\n"
        "                    self.detect_model._last_full_landmarks = mapped\n"
        "                return result_frame\n"
        "            return image\n"
        "\n"
        "        if detect_results is not None and self._last_mats is not None:"
    )
    code = replace_once(code, before, after)
    compile(code, str(path), "exec")
    path.write_text(code, encoding="utf-8")
    path = work / "dot" / "__main__.py"
    code = path.read_text(encoding="utf-8")
    code = replace_once(code,
        "        for k, v in settings.asdict().items():\n"
        "            if hasattr(option, k):\n"
        "                setattr(option, k, v)\n"
        "\n"
        "        if swap_type == \"simswap\":",
        "        for k, v in settings.asdict().items():\n"
        "            if hasattr(option, k):\n"
        "                setattr(option, k, v)\n"
        "        option.gpen_type = gpen_type\n"
        "        if option.gpen_type is None:\n"
        "            option.face_enhancer = None\n"
        "\n"
        "        if swap_type == \"simswap\":")
    path = work / "dot" / "neotrix" / "settings.py"
    code = path.read_text(encoding="utf-8")
    code = replace_once(code,
        "key not in allowed or type(value) is not int or not -100 <= value <= 100",
        "key not in allowed or type(value) is not int or not -200 <= value <= 200")
    code = replace_once(code,
        "raise ValueError('Invalid NEOTRIX control or value outside -100 to 100')",
        "raise ValueError('Invalid NEOTRIX control or value outside -200 to 200')")
    compile(code, str(path), "exec")
    path.write_text(code, encoding="utf-8")
    return root


# Atomic NEOTRIX settings update. Validates BEFORE mutating so a rejected
# command leaves the active configuration untouched. Returns "alignment" when
# the pre-swap crop alignment had to reset and "none" when the soft update
# preserved center/last_time/gain (and reset_pending stays False).
# Identity-local blemish store resolution.  Manual target coordinates are
# positions on a real face, so one global file would inpaint identity B at
# identity A's clicks.  Saved identities key to their own file beneath
# settings/blemish-targets/; the unsaved look keeps the legacy shared file.
# The sanitizer keeps only lowercase hex and dashes — identity ids are GUIDs —
# so nothing the wire carries can ever escape the settings tree.
def blemish_store_for_key(identity_key):
    base = Path.cwd() / "settings"
    if identity_key:
        safe = "".join(c for c in str(identity_key).lower() if c in "0123456789abcdef-")
        if safe:
            return base / "blemish-targets" / (safe + ".json")
    return base / "blemish-targets.json"


def apply_neotrix_update(neotrix, new_settings, reset_alignment=False):
    new_settings.validate()
    needs_alignment_reset = (reset_alignment or
        new_settings.geometry_stage != neotrix.settings.geometry_stage or
        (new_settings.geometry_stage == "pre" and
         new_settings.geometry != neotrix.settings.geometry))
    if needs_alignment_reset:
        neotrix.replace(new_settings)
        return "alignment"
    if new_settings != neotrix.settings:
        neotrix.history.append(neotrix.settings)
        neotrix.settings = new_settings
    return "none"


# Scheduler profile (Addendum IX.A): applies the requested Win32 priority class
# and CPU affinity to THIS worker process, then reads back what the OS actually
# granted so telemetry reports requested-vs-effective honestly. "realtime" is
# always rejected — it can starve the desktop and the camera stack itself.
SCHEDULER_CLASSES = {"normal": 0x00000020, "above_normal": 0x00008000, "high": 0x00000080}
SCHEDULER_NAMES = {value: key for key, value in SCHEDULER_CLASSES.items()}


def apply_scheduler(priority, affinity):
    info = {"priority_requested": priority, "affinity_requested": affinity,
            "priority_effective": None, "affinity_effective_hex": None,
            "logical_cpus": None, "scheduler_note": None}
    if priority == "realtime":
        raise ValueError("Scheduler priority 'realtime' is rejected — "
                         "choose normal, above_normal or high.")
    if priority not in SCHEDULER_CLASSES:
        raise ValueError("Scheduler priority must be normal, above_normal or high.")
    if sys.platform != "win32":
        info["scheduler_note"] = "scheduler control is Windows-only; request ignored"
        return info
    import ctypes
    kernel32 = ctypes.windll.kernel32
    # GetCurrentProcess returns the -1 pseudo-handle; without explicit
    # signatures ctypes truncates it to 32 bits and every call fails.
    kernel32.GetCurrentProcess.restype = ctypes.c_void_p
    kernel32.SetPriorityClass.argtypes = [ctypes.c_void_p, ctypes.c_uint]
    kernel32.GetPriorityClass.argtypes = [ctypes.c_void_p]
    kernel32.GetPriorityClass.restype = ctypes.c_uint
    kernel32.GetProcessAffinityMask.argtypes = [
        ctypes.c_void_p, ctypes.POINTER(ctypes.c_size_t), ctypes.POINTER(ctypes.c_size_t)]
    kernel32.SetProcessAffinityMask.argtypes = [ctypes.c_void_p, ctypes.c_size_t]
    handle = kernel32.GetCurrentProcess()
    if not kernel32.SetPriorityClass(handle, SCHEDULER_CLASSES[priority]):
        info["scheduler_note"] = "SetPriorityClass failed (error %d)" % ctypes.GetLastError()
    proc_mask = ctypes.c_size_t()
    sys_mask = ctypes.c_size_t()
    if not kernel32.GetProcessAffinityMask(handle, ctypes.byref(proc_mask), ctypes.byref(sys_mask)):
        info["scheduler_note"] = "GetProcessAffinityMask failed (error %d)" % ctypes.GetLastError()
        info["priority_effective"] = SCHEDULER_NAMES.get(kernel32.GetPriorityClass(handle), "unknown")
        return info
    machine = sys_mask.value
    info["logical_cpus"] = bin(machine).count("1")
    note = None
    if affinity == "os":
        target = None
    elif affinity in ("unleashed", "first_16"):
        target = 0xFFFF & machine
    elif affinity == "first_8":
        target = 0xFF & machine
    else:
        try:
            target = int(affinity, 16) & machine
        except ValueError:
            raise ValueError("Affinity must be os, unleashed, first_8, first_16 or a hex mask.")
    if target is not None and target == 0:
        target = machine
        note = "affinity mask intersected no system CPUs; kept OS-managed mask"
    if target is not None and target != proc_mask.value:
        if not kernel32.SetProcessAffinityMask(handle, target):
            note = "SetProcessAffinityMask failed (error %d); kept existing mask" % ctypes.GetLastError()
        else:
            kernel32.GetProcessAffinityMask(handle, ctypes.byref(proc_mask), ctypes.byref(sys_mask))
    if affinity in ("unleashed", "first_16") and (0xFFFF & machine) != 0xFFFF:
        clipped = bin(0xFFFF & machine).count("1")
        note = ("system exposes %d logical CPUs; UNLEASHED mask clipped to %d"
                % (info["logical_cpus"], clipped))
    effective = kernel32.GetPriorityClass(handle)
    info["priority_effective"] = SCHEDULER_NAMES.get(effective, "0x%04x" % effective)
    info["affinity_effective_hex"] = "0x%X" % proc_mask.value
    if note is not None:
        info["scheduler_note"] = note
    return info


def config_for(root, work, args, yaml):
    class StrictYaml(yaml.SafeLoader):
        pass

    def mapping(loader, node):
        pairs = loader.construct_pairs(node)
        result = {}
        for k, v in pairs:
            if k in result:
                raise ValueError("Duplicate engine configuration parameter: " + str(k))
            result[k] = v
        return result

    StrictYaml.add_constructor(yaml.resolver.BaseResolver.DEFAULT_MAPPING_TAG, mapping)
    config_source = root / "configs" / "simswap.aesthetrix.yaml"
    try:
        config = yaml.load(config_source.read_text(encoding="utf-8-sig"), Loader=StrictYaml)
    except (ValueError, yaml.YAMLError) as error:
        raise ValueError("{}: {}".format(config_source, error)) from error
    if not isinstance(config, dict) or config.get("swap_type") != "simswap":
        raise ValueError(str(config_source) + ": swap_type must be simswap.")
    # All other engine tuning and weight paths come from the established config.
    required_paths = ["arcface_model_path", "checkpoints_dir"]
    if bool(config.get("use_mask", False)):
        required_paths.insert(0, "parsing_model_path")
    for key in required_paths:
        value = config.get(key)
        if not isinstance(value, str) or not value or not (root / value).exists():
            raise ValueError("{}: {} received {!r}; expected an existing local model path."
                             .format(config_source, key, value))
    restoration_present = (root / "src" / "dot" / "gpen" / "face_enhancement.py").is_file()
    config.update(gpen_type="gpen_256" if restoration_present else None,
                  gpen_strength=args.gpen / 100, crop_size=224,
                  crease_smooth=0., midline_align=0., detector_cadence=1, head_pose=False,
                  derma_enabled=False, trachea_enabled=False, limb_enabled=False, voidplate_enabled=False,
                  ocular={"enabled": False})
    for key in list(config):
        if key.startswith(("philtrum_", "lip_")):
            config[key] = False if key.endswith("_debug") else 0.
    for key in ("jaw_narrow", "neck_thin", "chin_lift", "face_compress", "face_scale"):
        config[key] = 0.
    path = work / "engine.yaml"
    path.write_text(yaml.safe_dump(config), encoding="utf-8")
    return path


def frames_equal_exact(np, left, right):
    """Exact ndarray equality with a cheap negative probe.

    np.array_equal does not short-circuit for ordinary ndarray inputs, so a
    successful transformed frame paid a full-frame scan merely to prove that
    pixels differed.  A sparse deterministic probe can prove inequality in a
    small fraction of the pixels.  If the probe is equal, the complete exact
    comparison still runs; therefore a pixel difference anywhere can never be
    missed.  This is an execution-order optimization only, not approximate
    equality.
    """
    if left is right:
        return True
    if getattr(left, "shape", None) != getattr(right, "shape", None):
        return False
    if getattr(left, "ndim", 0) >= 2 and left.shape[0] >= 32 and left.shape[1] >= 32:
        if not np.array_equal(left[::32, ::32], right[::32, ::32]):
            return False
    return np.array_equal(left, right)


class Bridge:
    def __init__(self, args, commands, controls, send, event, cv, np):
        self.args = args
        self.probe = args.mode == "engine-probe"
        self.commands = commands
        self.controls = controls
        self.send, self.event, self.cv, self.np = send, event, cv, np
        self.revision = self.generation = 0
        self.condition = threading.Condition()
        self.pending = self.message = self.telemetry = None
        self.state = None
        self.closed = False
        self.error = None
        self.last_report = time.perf_counter()
        self.last_unique = 0
        self.encode_cost = deque(maxlen=180)
        self.pipe_cost = deque(maxlen=180)
        self.ages = deque(maxlen=180)
        self.queue_wait = deque(maxlen=180)
        self.send_intervals = deque(maxlen=180)
        self.jpeg_bytes = deque(maxlen=180)
        self.dropped = self.sent = 0
        self.offered = self.dropped_window = 0
        self.encode_expired_window = self.encode_invalid_window = 0
        self.last_sent_end = None
        self.last_capture_frames = None
        self.encoder = None
        self.shm = None
        self.transport_mode = "jpeg"
        self.transport_fallback_reason = None
        self.shm_drops = 0
        self.shm_writes = deque(maxlen=180)
        self.scheduler_info = None
        self.qpc_frequency = None
        self.prov_simswap_seq = self.prov_composite_seq = -1
        self.prov_simswap_avatar_gen = 0
        self.avatar_generation = 0
        self.avatar_failed = False
        self.last_offered_seq = 0
        self.wrapped_scope = None
        self.stab_wrapped = False
        self.stabilizer_resets = 0
        self.acks = deque()
        self.capacity_fallback = False
        self.output_width = None
        self.output_height = None
        self.output_policy = "balanced"
        self.manual_camera_bypass = False
        self.split_compare_enabled = False
        self.split_reference_sent = 0
        self.passthrough_sent = 0
        # Adaptive policy proof: the detector+transform pipeline must produce one
        # verified transformation before zero-face live frames may publish. Without
        # this a silently broken detector could pass the real face through forever.
        self.adaptive_proven = False
        self.manual_camera_sent = 0
        # Per-telemetry-row host-stage timings observed at the scope.call
        # boundary.  FLUXSCOPE's report distributions are rolling diagnostics,
        # not clean one-second benchmark windows; these windowed values are the
        # values used for bottleneck analysis.  Raw report means remain as
        # *_lifetime_mean diagnostic fields.
        self.stage_windows = {}
        self.stage_lock = threading.Lock()
        # Worker CPU is measured from process_time deltas over the same wall
        # window as the one-second telemetry row.  cpu_cores is the raw
        # core-seconds/second value; cpu_percent is normalized by all logical
        # processors (0-100 for the whole machine, not per core).
        self.last_cpu_time = time.process_time()
        self.last_cpu_wall = self.last_report
        import cosmetrix
        blemish_store = Path.cwd() / "settings" / "blemish-targets.json"
        self.cosmetrix = cosmetrix.CosmetrixEngine(blemish_store_path=blemish_store)
        self.cosmetrix_times = deque(maxlen=180)
        # FLUX//HYBRATRIX — software lighting state (identity-persisted
        # parameters plus the momentary, non-persisted Compare bypass) and the
        # serialized hardware control plane.  The LUT rebuilds only when a
        # lighting parameter revision lands; neutral or bypassed lighting
        # costs exactly zero per frame.
        import hybratrix
        self.hybratrix = hybratrix
        self.lighting = {"enabled": True, "brightness": 0, "warmth": 0, "contrast": 0, "face_harmony": 0, "natural_detail": 0}
        self.lighting_lut = None
        self.lighting_compare = False
        self.lighting_times = deque(maxlen=180)
        self.control_lock = threading.Lock()
        self.capture_handles = {}
        self.control_exec = None
        self.cap = None

    def attach_transport(self):
        import shm_transport
        self.shm, self.transport_mode, self.transport_fallback_reason = \
            shm_transport.open_from_args(self.args)
        self.qpc_frequency = shm_transport.qpf()

    def observe_stages(self, scope):
        """Wrap scope.call once per scope so SimSwap/composite provenance is
        observable on every frame without touching the RC3 sources."""
        if scope is None or self.wrapped_scope is scope:
            return
        original_call = scope.call
        bridge = self

        def observed(name, fn, *a, **kw):
            started = time.perf_counter()
            try:
                res = original_call(name, fn, *a, **kw)
            finally:
                with bridge.stage_lock:
                    bridge.stage_windows.setdefault(name, []).append((time.perf_counter() - started) * 1000.0)
            try:
                if name == "simswap" and res is not None:
                    bridge.prov_simswap_seq = scope.sequence
                    bridge.prov_simswap_avatar_gen = bridge.avatar_generation
                elif name == "composite" and res is not None and (len(a) < 5 or res is not a[4]):
                    bridge.prov_composite_seq = scope.sequence
            except Exception:
                pass
            return res

        scope.call = observed

        # FLUXCORE's one-frame-ahead detector and the outer processing total are
        # appended directly to scope.samples rather than passing through
        # scope.call.  Replace those two diagnostic deques with equivalent
        # deques whose append also feeds the one-second benchmark window.  This
        # is runtime observation only; protected DOT/RC3 files are untouched.
        class WindowedSampleDeque(deque):
            def __init__(self, stage_name, existing):
                deque.__init__(self, existing or (), maxlen=getattr(existing, "maxlen", 4096) or 4096)
                self.stage_name = stage_name
            def append(self, value):
                deque.append(self, value)
                with bridge.stage_lock:
                    bridge.stage_windows.setdefault(self.stage_name, []).append(float(value))

        for direct_stage in ("processing", "detection_align"):
            scope.samples[direct_stage] = WindowedSampleDeque(
                direct_stage, scope.samples.get(direct_stage))

        def append_windowed_sample(stage_name, value):
            with bridge.stage_lock:
                bridge.stage_windows.setdefault(stage_name, []).append(float(value))

        scope.sample_append_hook = append_windowed_sample
        self.wrapped_scope = scope

    def observe_stabilizer(self, opt):
        """Count temporal-stabilizer resets so soft cosmetic updates can prove
        they preserved the face alignment pipeline."""
        if opt is None or self.stab_wrapped:
            return
        stab = getattr(opt, "_stab", None)
        if stab is None:
            return
        original_reset = stab.reset
        bridge = self

        def counted(*a, **kw):
            bridge.stabilizer_resets += 1
            return original_reset(*a, **kw)

        stab.reset = counted
        self.stab_wrapped = True

    def start(self):
        self.encoder = threading.Thread(target=self.encode, daemon=True, name="PORTAL-ENCODER")
        self.encoder.start()

    def close(self):
        with self.condition:
            self.closed = True
            self.condition.notify_all()
        if self.encoder is not None:
            self.encoder.join(1)
        if self.shm is not None:
            self.shm.close()
            self.shm = None

    def distribution(self, values):
        if not values:
            return None
        return {"mean": float(self.np.mean(values)), "p95": float(self.np.percentile(values, 95)),
                "p99": float(self.np.percentile(values, 99))}

    def read_image(self, path):
        data = self.np.fromfile(path, dtype=self.np.uint8)
        frame = self.cv.imdecode(data, self.cv.IMREAD_COLOR)
        if frame is None:
            raise ValueError("Select a readable avatar image (PNG, JPEG or WebP).")
        return frame

    def models_ready(self, opt):
        import torch
        cuda = torch.cuda.is_available() and bool(opt.use_gpu)
        if not cuda:
            raise RuntimeError("RC3 requires a working NVIDIA CUDA device.")
        enhancer = getattr(opt, "face_enhancer", None)
        if getattr(opt, "gpen_type", None) and enhancer is None:
            raise RuntimeError("RC3 could not initialize the configured GPEN-256 restoration provider.")
        degraded = enhancer is None
        provider = getattr(enhancer, "restoration_provider", None) or {}
        provider_name = provider.get("display_name", "GPEN Legacy")
        ready = {"state": "SimSwap and " + provider_name + " on CUDA" if not degraded else
                         "SimSwap on CUDA · neural restoration unavailable",
                 "device": torch.cuda.get_device_name(0),
                 "gpen_route": opt.gpen_route if not degraded else None,
                 "gpen_strength": opt.gpen_strength if not degraded else None,
                 "restoration_provider": provider.get("id", "gpen-legacy") if not degraded else "none",
                 "restoration_degraded": degraded,
                 "restoration_reason": "" if not degraded else
                     "The license-restricted GPEN restoration provider is not installed in this tree. "
                     "Run first-run setup from the dependency center to acquire the upstream restoration "
                     "provider; every file is hash-verified against pinned upstream bytes."}
        if self.avatar_generation == 0:
            self.avatar_generation = 1
        if self.probe:
            self.event(5, 0, ready)
        else:
            if hasattr(self.commands, "read"):
                threading.Thread(target=self.commands.read, daemon=True, name="PORTAL-COMMANDS").start()
            self.black("Models and avatar ready · opening CAMTRIX" if not degraded else
                       "Models and avatar ready · restoration unavailable · opening CAMTRIX")

    # revision overrides the packet revision so barrier state messages emit at
    # the requested revision — the GUI drops kind=2 packets whose revision does
    # not match the revision it last dispatched.
    def black(self, state, revision=None):
        with self.condition:
            if self.state != state:
                self.state = state
                self.generation += 1
                self.pending = None
                self.last_sent_end = None
                self.message = (self.revision if revision is None else revision, state)
                self.condition.notify()

    # Command acknowledgments ride the same condition/encoder path as state and
    # telemetry so every wire write still happens on the encoder thread.
    def ack(self, requested, status, reset_kind, opt, error=None, neotrix=None, scope=None):
        import shm_transport
        with self.condition:
            self.acks.append({"status": status, "requested_revision": requested,
                              "applied_revision": self.revision,
                              "avatar_generation": self.avatar_generation,
                              "reset_kind": reset_kind,
                              "gpen_strength": getattr(opt, "gpen_strength", None),
                              "effective_config": self.effective_config(neotrix, opt, scope),
                              "error": error, "apply_qpc": shm_transport.qpc()})
            self.condition.notify()

    @staticmethod
    def stage_sum(stages, names):
        means = [stages[name]["mean"] for name in names
                 if name in stages and stages[name].get("mean") is not None]
        return sum(means) if means else None

    def consume_stage_window(self):
        result = {}
        include_raw = bool(getattr(self.args, "benchmark_raw_stages", False))
        with self.stage_lock:
            snapshot = {name: list(values) for name, values in self.stage_windows.items()}
            self.stage_windows.clear()

        def quantile(ordered, p):
            pos = (len(ordered) - 1) * p
            lo = int(pos)
            hi = min(len(ordered) - 1, lo + 1)
            frac = pos - lo
            return ordered[lo] * (1.0 - frac) + ordered[hi] * frac

        for name, values in snapshot.items():
            if not values:
                continue
            ordered = sorted(values)
            row = {"n": len(values), "mean": sum(values) / len(values),
                   "p50": quantile(ordered, .50), "p95": quantile(ordered, .95),
                   "p99": quantile(ordered, .99), "max": ordered[-1]}
            if include_raw:
                row["values"] = values
            result[name] = row
        return result

    @staticmethod
    def window_stage(windowed, name):
        value = windowed.get(name) or {}
        return value.get("mean")

    @classmethod
    def window_stage_sum(cls, windowed, names):
        values = [cls.window_stage(windowed, name) for name in names]
        values = [value for value in values if value is not None]
        return sum(values) if values else None

    @staticmethod
    def gpu_sample(scope, key):
        resources = getattr(scope, "resources", None)
        if resources is None:
            return None
        try:
            # DeviceSamples internally throttles to one NVML read per second.
            # Always offer the current timestamp; gating on samples being empty
            # freezes utilization/VRAM at the first sample for the whole run.
            resources.sample(time.perf_counter())
            samples = resources.samples
            return samples[-1].get(key) if samples else None
        except Exception:
            return None

    @staticmethod
    def working_set_mib():
        """Current worker process working set in MiB (Windows psapi)."""
        if os.name != "nt":
            return None
        try:
            import ctypes
            class Counters(ctypes.Structure):
                _fields_ = [("cb", ctypes.c_uint32), ("faults", ctypes.c_uint32)] + [
                    (key, ctypes.c_size_t) for key in
                    ("peak", "working", "peak_paged", "paged", "peak_nonpaged",
                     "nonpaged", "page", "peak_page")]
            counters = Counters()
            counters.cb = ctypes.sizeof(counters)
            kernel32 = ctypes.windll.kernel32
            kernel32.GetCurrentProcess.restype = ctypes.c_void_p
            handle = kernel32.GetCurrentProcess()
            psapi = ctypes.windll.psapi
            psapi.GetProcessMemoryInfo.argtypes = [
                ctypes.c_void_p, ctypes.POINTER(Counters), ctypes.c_uint32]
            psapi.GetProcessMemoryInfo.restype = ctypes.c_int
            if psapi.GetProcessMemoryInfo(handle, ctypes.byref(counters), counters.cb):
                return counters.working / 2**20
        except Exception:
            pass
        return None

    def worker_cpu_metrics(self, elapsed):
        now_wall = time.perf_counter()
        now_cpu = time.process_time()
        wall = max(1e-9, now_wall - self.last_cpu_wall)
        delta = max(0.0, now_cpu - self.last_cpu_time)
        self.last_cpu_wall = now_wall
        self.last_cpu_time = now_cpu
        logical = os.cpu_count() or 1
        cores = delta / wall
        # Normalization definition: Total processor-seconds consumed by this
        # worker during the row's wall-clock window, divided by the window and
        # by the machine's logical processor count, times 100.  Thus 100%
        # means every logical CPU in the machine fully busy; worker_cpu_cores
        # is the unnormalized number of busy-core equivalents.
        return {"worker_cpu_cores": cores,
                "worker_cpu_percent": 100.0 * cores / logical,
                "worker_cpu_logical_cpus": logical,
                "worker_cpu_normalization":
                    "process_time_delta / wall_elapsed / logical_cpus * 100; cores is unnormalized",
                "worker_cpu_row_elapsed_s": elapsed,
                "worker_working_set_mib": self.working_set_mib()}

    @staticmethod
    def roi_counters():
        module = sys.modules.get("dot.simswap.util.reverse2original")
        counts = getattr(module, "_FLUXCORE_ROI_COUNTS", None)
        if counts is None:
            return {"roi_calls": 0, "full_fallback_calls": 0, "roi_pixels": 0,
                    "full_pixels": 0, "roi_shape_buckets": {}, "roi_pixel_ratio": None}
        data = dict(counts)
        shapes = {key[6:]: value for key, value in data.items() if key.startswith("shape_")}
        roi_pixels = int(data.get("roi_pixels", 0))
        full_pixels = int(data.get("full_pixels", 0))
        return {"roi_calls": int(data.get("roi_calls", 0)),
                "full_fallback_calls": int(data.get("full_fallback_calls", 0)),
                "roi_pixels": roi_pixels,
                "full_pixels": full_pixels,
                "roi_shape_buckets": shapes,
                "roi_pixel_ratio": (roi_pixels / full_pixels) if full_pixels else None}

    # Effective configuration snapshot: the values the engine is actually
    # applying right now (in UI units) plus the active/disabled state of every
    # pipeline stage. Reported in every command ack and every telemetry row so
    # PORTAL can show requested-vs-applied and tests can prove each stage ran.
    def effective_config(self, neotrix, opt, scope):
        values = {}
        settings = getattr(neotrix, "settings", None)
        if settings is not None:
            values["neotrix_enabled"] = bool(settings.enabled)
            values["neotrix_strength"] = settings.strength
            values["neotrix_pose_adaptation"] = settings.pose_adaptation
            values["neotrix_geometry_stage"] = settings.geometry_stage
            for key in GEOMETRY_IDS:
                value = settings.geometry.get(key)
                if value:
                    values[key] = int(value)
            for key in APPEARANCE:
                value = settings.appearance.get(key)
                if value:
                    values["look_" + key] = int(value)
        if COSMETRIX_IDS:
            values.update(self.cosmetrix.values)
        eyes = {}
        if opt is not None:
            for key in OPTION_SWITCH_IDS:
                values[key] = bool(getattr(opt, key, True))
            values["gpen_strength"] = round(float(getattr(opt, "gpen_strength", 0.0)) * 100, 2)
            values["crease_smooth"] = round(float(getattr(opt, "crease_smooth", 0.0)) * 100, 2)
            values["midline_align"] = round(float(getattr(opt, "midline_align", 0.0)) * 100, 2)
            for key in PHILTRIX_IDS + LIPTRIX_IDS:
                value = float(getattr(opt, key, 0.0) or 0.0)
                if abs(value) > 1e-9:
                    values[key] = round(value / float(registry.PARAMS[key]["scale"]), 2)
            eyes = getattr(opt, "_ocular_state", ({}, False))[0] or {}
            values["eye_fx_strength"] = round(float(eyes.get("strength", 0.0)) * 100, 2)
            color = eyes.get("color")
            if isinstance(color, str):
                values["eye_fx_iris_color"] = color.lower()
            elif isinstance(color, (list, tuple)) and len(color) == 3:
                values["eye_fx_iris_color"] = "#%02x%02x%02x" % tuple(int(c) & 255 for c in color)
            for key in OCULAR_EFFECT_IDS:
                value = eyes.get(key[7:])
                if value:
                    values[key] = round(float(value) * 100, 2)
            values["color_match_mode"] = getattr(opt, "color_match", "off")
            values["color_match_strength"] = round(
                float(getattr(opt, "color_match_strength", 0.0) or 0.0) * 100, 2)
        runtime = sys.modules.get("dot.neotrix.runtime")
        values["fluxshadow_strength"] = (round(getattr(runtime, "SHADOW_STRENGTH", 0.0) * 100, 2)
                                         if runtime is not None else 0)
        values["output_policy"] = self.output_policy
        values["camera_bypass"] = self.manual_camera_bypass
        values["split_compare"] = self.split_compare_enabled
        values["hybratrix_lighting_enabled"] = self.lighting["enabled"]
        for axis in ("brightness", "warmth", "contrast", "face_harmony", "natural_detail"):
            values["hybratrix_" + axis] = self.lighting.get(axis, 0)

        res = getattr(opt, "_residency", None) if opt is not None else None
        color_match = values.get("color_match_mode", "off")
        if opt is not None and color_match != "off" and values.get("color_match_strength", 0) > 0:
            residency = "host_color_match"
        elif res is None or getattr(res, "requested", "legacy") != "resident":
            residency = "legacy"
        elif getattr(res, "disabled", None):
            residency = "disabled"
        else:
            residency = "resident" if getattr(res, "good", 0) >= 8 else "auditing"
        geometry_active = bool(settings is not None and any(settings.geometry.values()))
        complexion_active = bool(settings is not None and any(settings.appearance.values()))
        pose_guard = (sys.modules.get("dot.neotrix.geometry") and
                      getattr(sys.modules["dot.neotrix.geometry"], "POSE_GUARD_MODE", "off"))
        refine_on = bool(opt is not None and getattr(opt, "refinement_enabled", True))
        switch_on = lambda name: bool(opt is not None and getattr(opt, name, True))
        restoration_available = opt is not None and getattr(opt, "face_enhancer", None) is not None
        stages = {
            "simswap": "fp32_graph",
            "gpen_route": getattr(opt, "gpen_route", "crop_native") if restoration_available else None,
            "gpen_residency": residency if restoration_available else "unavailable",
            "gpen_master": ("active" if switch_on("gpen_enabled") else "disabled")
                           if restoration_available else "unavailable",
            "restoration_provider": (getattr(getattr(opt, "face_enhancer", None), "restoration_provider", None) or {}).get(
                "id", "unavailable"),
            "restoration_provider_rights": (getattr(getattr(opt, "face_enhancer", None), "restoration_provider", None) or {}).get(
                "rights_class", "unavailable"),
            "refinement_master": "active" if refine_on else "disabled",
            "neotrix_geometry": ("active (" + settings.geometry_stage + ")"
                                 if geometry_active and settings.enabled else "neutral"),
            "neotrix_complexion": "active" if complexion_active and settings.enabled else "neutral",
            "transformation": "manual camera bypass" if self.manual_camera_bypass else "verified",
            "split_compare": "preview sideband" if self.split_compare_enabled else "off",
            "hybratrix_lighting": self.lighting_state(),
            "cosmetrix": ("camera-only" if self.cosmetrix.active and self.cosmetrix.camera_only
                          else "active" if self.cosmetrix.active else "bypass"),
            "dermatrix": ("active " + str(self.cosmetrix.blemish_metrics().get("mode"))
                          if self.cosmetrix.derma_active else "inactive"),
            "neotrix_master": ("active" if settings is not None and settings.strength
                               and settings.enabled else "inactive"),
            "ocular": ("active" if refine_on and switch_on("oculatrix_enabled") and
                       getattr(opt, "_ocular_state", (None, False))[1] else "inactive"),
            "philtrix": ("active" if refine_on and switch_on("philtrix_enabled") and opt is not None
                         and getattr(opt, "_philtrum_enabled", lambda: False)() else "inactive"),
            "liptrix": ("active" if refine_on and switch_on("liptrix_enabled") and opt is not None
                        and getattr(opt, "_lip_enabled", lambda: False)() else "inactive"),
            "crease_smooth": ("active" if refine_on and switch_on("crease_enabled")
                              and values.get("crease_smooth", 0) > 0 else "inactive"),
            "midline_align": ("active" if refine_on and switch_on("midline_enabled")
                              and values.get("midline_align", 0) > 0 else "inactive"),
            "fluxshadow": getattr(runtime, "SHADOW_MODE", "off") if runtime is not None else "off",
            "color_match": color_match,
            "pose_guard": pose_guard if settings is not None and settings.pose_adaptation else "off",
            "composite": os.environ.get("DOT_FLUXCORE_COMPOSITE", "full"),
            "scheduler": ((self.scheduler_info or {}).get("priority_effective", "unknown") + " / " +
                          (self.scheduler_info or {}).get("affinity_effective_hex", "os")),
            "deferred_stages": ["TRACHEATRIX (0.4.0)",
                                "LIMBTRIX (0.5.0)", "VOIDPLATE (0.5.0)"]}
        return {"applied_revision": self.revision,
                "avatar_generation": self.avatar_generation,
                "values": values, "stages": stages}

    # Maps every registry parameter in the command payload onto the live
    # engine in one atomic step. NEOTRIX fields go through
    # apply_neotrix_update (alignment resets only for stage changes, pre-stage
    # geometry edits or explicit barriers); everything else is a hot scalar.
    def apply_settings(self, command, neotrix, opt, scope):
        if opt is not None:
            opt.fluxcore_epoch = getattr(opt, "fluxcore_epoch", 0) + 1
        from dataclasses import replace
        values = command["geometry"]
        update = {}
        geometry = {key: int(values[key]) for key in GEOMETRY_IDS if key in values}
        if geometry:
            update["geometry"] = geometry
        appearance = {key[5:]: int(values[key]) for key in COMPLEXION_IDS if key in values}
        if appearance:
            update["appearance"] = appearance
        if "neotrix_enabled" in values:
            update["enabled"] = bool(values["neotrix_enabled"])
        if "neotrix_strength" in values:
            update["strength"] = int(values["neotrix_strength"])
        if "neotrix_pose_adaptation" in values:
            update["pose_adaptation"] = bool(values["neotrix_pose_adaptation"])
        if "neotrix_geometry_stage" in values:
            update["geometry_stage"] = values["neotrix_geometry_stage"]
        reset_kind = "none"
        if update:
            reset_kind = apply_neotrix_update(neotrix, replace(neotrix.settings, **update),
                                              reset_alignment=command["kind"] == "barrier")
        for key in OPTION_SWITCH_IDS:
            if key in values:
                setattr(opt, key, bool(values[key]))
        if any(key in values for key in OCULAR_IDS):
            eyes = {key[7:]: values[key] * 0.01 for key in OCULAR_EFFECT_IDS if key in values}
            if "eye_fx_iris_color" in values:
                eyes["color"] = values["eye_fx_iris_color"]
            strength = values.get("eye_fx_strength", 100) * 0.01
            # enabled only when the master strength and at least one active
            # effect are non-zero — gains, ring shape and color alone are not
            # an enabled OCULATRIX pass.
            eyes["enabled"] = strength > 0 and any(
                abs(values.get(key, 0) * 0.01) > 1e-9
                for key in OCULAR_EFFECT_IDS if key not in OCULAR_GATE_KEYS)
            eyes["strength"] = strength
            opt.ocular = eyes
        for key in OPT_SCALARS + ("gpen_strength",):
            if key not in values:
                continue
            value = values[key] * float(registry.PARAMS[key]["scale"])
            # crease_smooth and gpen_strength join the residency signature —
            # skip no-op writes so audits never re-trigger spuriously.
            if key in ("crease_smooth", "gpen_strength") and \
                    abs(value - float(getattr(opt, key))) <= 1e-7:
                continue
            setattr(opt, key, value)
        if "fluxshadow_strength" in values:
            strength = int(values["fluxshadow_strength"])
            runtime = sys.modules.get("dot.neotrix.runtime")
            if runtime is not None:
                runtime.SHADOW_STRENGTH = strength / 100.0
                runtime.SHADOW_MODE = ("off" if strength <= 0 else "soft" if strength == 60
                                       else "strong" if strength == 100 else "custom")
        if "color_match_mode" in values or "color_match_strength" in values:
            mode = values.get("color_match_mode", getattr(opt, "color_match", "off"))
            strength = values.get("color_match_strength",
                                  round(float(getattr(opt, "color_match_strength", 0.0)) * 100))
            opt.color_match = "off" if mode == "off" or strength <= 0 else mode
            opt.color_match_strength = strength / 100.0
        cosmetic_keys = COSMETRIX_IDS + DERMATRIX_IDS + PHILTRIX_IDS + LIPTRIX_IDS
        cosmetic_values = {key: values[key] for key in cosmetic_keys if key in values}
        if cosmetic_values:
            merged = dict(self.cosmetrix.values)
            merged.update(cosmetic_values)
            merged["refinement_enabled"] = bool(
                getattr(opt, "refinement_enabled", merged.get("refinement_enabled", True)))
            self.cosmetrix.configure(merged)
            opt.cosmetrix_camera_only = self.cosmetrix.camera_route_active
        if command.get("gpen") is not None:
            new_ratio = command["gpen"] / 100.0
            if abs(new_ratio - float(opt.gpen_strength)) > 1e-7:
                opt.gpen_strength = new_ratio
        # Identity-local blemish maps: manual target coordinates are positions
        # on a real face, so one global file would inpaint identity B at
        # identity A's clicks.  The store keys by the local identity id under
        # settings/; the unsaved look keeps the legacy shared file, and a
        # missing file means no marks rather than another identity's marks.
        # The key rides the ordinary appearance stream, so switching maps is
        # cosmetic ordering — it never relaxes the avatar barrier.
        identity_key = command.get("identity_key")
        if identity_key != getattr(self, "_blemish_identity_key", None):
            self._blemish_identity_key = identity_key
            self.cosmetrix.set_blemish_store_path(blemish_store_for_key(identity_key))
        action = command.get("blemish_action")
        if action is not None:
            if action.get("op") == "clear_manual":
                self.cosmetrix.clear_manual_blemishes()
            else:
                self.cosmetrix.queue_blemish_action(action)
        policy = command.get("output_policy")
        if policy is not None:
            if policy not in ("strict", "balanced", "continuity", "persistent", "passthrough", "adaptive"):
                raise ValueError("output_policy must be strict, balanced, continuity, persistent, passthrough or adaptive.")
            self.output_policy = policy
        if command.get("camera_bypass") is not None:
            if type(command.get("camera_bypass")) is not bool:
                raise ValueError("camera_bypass must be a boolean.")
            self.manual_camera_bypass = command["camera_bypass"]
        if command.get("split_compare") is not None:
            if type(command.get("split_compare")) is not bool:
                raise ValueError("split_compare must be a boolean.")
            self.split_compare_enabled = command["split_compare"]
        if any(key in values for key in HYBRATRIX_IDS):
            self.set_lighting(values)
        if command.get("lighting_bypass") is not None:
            if type(command.get("lighting_bypass")) is not bool:
                raise ValueError("lighting_bypass must be a boolean.")
            self.lighting_compare = command["lighting_bypass"]
        scope.neotrix = neotrix.metadata()
        return reset_kind

    def switch_avatar(self, command, neotrix, opt, scope, change_option, worker):
        if opt is not None:
            opt.fluxcore_epoch = getattr(opt, "fluxcore_epoch", 0) + 1
        rev = command["revision"]
        self.black("Switching avatar", rev)
        self.avatar_failed = True
        self.prov_simswap_seq = -1
        path = command.get("avatar")
        try:
            if not path or not os.path.isfile(path):
                raise ValueError("Select a readable avatar image (PNG, JPEG or WebP).")
            img = self.read_image(path)
            if worker is not None:
                opt.detect_model.close()
            try:
                old_emb = getattr(opt, "source_image", None)
                change_option(img)
            finally:
                if worker is not None:
                    opt.detect_model.close()
            emb = getattr(opt, "source_image", None)
            if emb is None or emb is old_emb:
                raise ValueError("Avatar switch produced no new identity embedding.")
            import torch
            if not bool(torch.isfinite(emb).all()):
                raise ValueError("Avatar switch produced an invalid identity embedding.")
        except Exception as error:
            print("PORTAL avatar switch rejected: " + str(error), file=sys.stderr)
            self.black("Avatar switch failed — output black", rev)
            self.ack(rev, "rejected", "none", opt, str(error), neotrix, scope)
            return None
        self.avatar_generation = command.get("avatar_generation") or self.avatar_generation + 1
        self.avatar_failed = False
        # Ratchet so post-switch frames carry the barrier revision; on failure
        # the revision intentionally stays old so stale-avatar frames keep
        # failing the GUI's min-accepted-revision gate (output stays black).
        with self.condition:
            self.revision = rev
            self.state = None
        neotrix.reset(reset_alignment=True)
        self.ack(rev, "applied", "avatar_barrier", opt, None, neotrix, scope)
        print("PORTAL avatar switched to generation " + str(self.avatar_generation),
              file=sys.stderr, flush=True)
        return time.perf_counter()

    def apply_command(self, command, neotrix, opt, scope, cap, change_option, worker):
        rev = command["revision"]
        if command.get("avatar"):
            changed_at = self.switch_avatar(command, neotrix, opt, scope, change_option, worker)
            # An avatar switch may also carry updated appearance settings —
            # apply them after the identity embedding lands.
            if changed_at is not None and (command["geometry"] or command.get("gpen") is not None or
                                           command.get("output_policy") is not None or
                                           command.get("camera_bypass") is not None or
                                           command.get("split_compare") is not None or
                                           command.get("lighting_bypass") is not None or
                                           command.get("blemish_action") is not None):
                try:
                    self.apply_settings(command, neotrix, opt, scope)
                except Exception as error:
                    print("PORTAL command rejected: " + str(error), file=sys.stderr)
                    self.ack(rev, "rejected", "none", opt, str(error), neotrix, scope)
            return changed_at
        barrier = command["kind"] == "barrier"
        if barrier:
            self.black("Applying engine appearance", rev)
        error = None
        reset_kind = "none"
        try:
            reset_kind = self.apply_settings(command, neotrix, opt, scope)
        except Exception as exc:
            error = str(exc)
            print("PORTAL command rejected: " + error, file=sys.stderr)
        if error is None:
            with self.condition:
                self.revision = rev
                if barrier:
                    self.state = None
        self.ack(rev, "rejected" if error else "applied", reset_kind, opt, error, neotrix, scope)
        return True

    def tick(self, neotrix, opt, scope, cap, change_option=None, worker=None):
        if self.error is not None:
            raise RuntimeError("PORTAL frame encoder failed: " + str(self.error))
        if getattr(self.commands, "error", None):
            raise ValueError(self.commands.error)
        if self.commands.stop.is_set():
            return False
        if neotrix is None or scope is None:
            raise RuntimeError("The RC3 privacy guard requires NEOTRIX and FLUXSCOPE.")
        self.observe_stages(scope)
        self.observe_stabilizer(opt)
        if hasattr(self.commands, "drain"):
            pending, rejects = self.commands.drain()
            for requested, reason in rejects:
                self.ack(requested, "rejected", "none", opt, reason, neotrix, scope)
            changed_at = None
            for command in pending:
                result = self.apply_command(command, neotrix, opt, scope, cap, change_option, worker)
                if result is not None and result is not True and changed_at is None:
                    changed_at = result
            if changed_at is not None:
                return changed_at
        else:
            revision, values = self.commands.current
            if revision != self.revision:
                ui = (values if getattr(self.commands, "extended", None)
                      else {key: value * 100 for key, value in values.items()})
                self.apply_settings({"revision": revision, "kind": "barrier",
                                     "geometry": ui, "gpen": None}, neotrix, opt, scope)
                with self.condition:
                    self.revision = revision
                    self.state = None
                self.black("Applying engine appearance")
        now = time.perf_counter()
        if now - self.last_report >= 1:
            report = scope.report()
            count = scope.count["unique_transformed"]
            stages = report["stages_ms"]
            camera = report.get("camtrix") or {}
            camera_mode = camera.get("mode") or {}
            camera_fps = camera.get("fps") or {}
            camera_counts = camera.get("counts") or {}
            camera_device = camera.get("device") or {}
            encode = self.distribution(self.encode_cost) or {}
            pipe = self.distribution(self.pipe_cost) or {}
            queue_wait = self.distribution(self.queue_wait) or {}
            send_interval = self.distribution(self.send_intervals) or {}
            jpeg = self.distribution(self.jpeg_bytes) or {}
            elapsed = now - self.last_report
            unique_transformed_fps = (count - self.last_unique) / elapsed
            frames = camera_counts.get("frames")
            capture_interval = ((frames - self.last_capture_frames) / elapsed
                                if frames is not None and self.last_capture_frames is not None else None)
            res = getattr(opt, "_residency", None)
            windowed_stages = self.consume_stage_window()
            cosmetrix_effect_window = (self.cosmetrix.consume_effect_window()
                                       if hasattr(self.cosmetrix, "consume_effect_window") else {})
            # FLUX//WITNESS observe-only instrumentation.  Every value is
            # measurement state the worker option accumulates as a side effect
            # of work the pipeline already performs; none of it participates
            # in provenance or publish decisions.  The strain max is a
            # per-window statistic, so it is consumed and reset here (the tick
            # and the pipeline run on the same worker thread).
            expr_in = getattr(opt, "_expr_input", None) or {}
            expr_in_ema = getattr(opt, "_expr_input_ema", None) or {}
            expr_out = getattr(opt, "_expr_output", None) or {}
            expr_out_ema = getattr(opt, "_expr_output_ema", None) or {}
            strain_t_max = getattr(opt, "_strain_t_max", None)
            if hasattr(opt, "_strain_t_max"):
                opt._strain_t_max = None
            transfer_open = None
            if (expr_in_ema.get("mouth_open") and expr_out_ema.get("mouth_open")
                    and expr_in_ema["mouth_open"] > 1e-6):
                transfer_open = expr_out_ema["mouth_open"] / expr_in_ema["mouth_open"]
            with self.condition:
                metrics = {
                    "capture": report["fps"]["capture"], "capture_interval": capture_interval,
                    "capture_requested": self.args.fps, "capture_negotiated": camera_mode.get("fps"),
                    "capture_width": camera_mode.get("width"), "capture_height": camera_mode.get("height"),
                    "capture_format": camera_mode.get("pixel_format"), "capture_backend": camera_device.get("backend"),
                    "capture_state": camera.get("state"), "capture_distinct": camera_fps.get("sample_distinct_estimate"),
                    "capture_slot_overwrites": camera_counts.get("backend_slot_overwrites"),
                    "processed": unique_transformed_fps,
                    # processed is the unique transformed-frame rate.  Keep the
                    # historical key and expose the explicit name required by
                    # benchmark consumers so it cannot be confused with wire sends.
                    "transformed_fps": unique_transformed_fps,
                    "offered": self.offered / elapsed,
                    "sent": self.sent / elapsed,
                    "live_camera_fps": self.passthrough_sent / elapsed,
                    "manual_camera_fps": self.manual_camera_sent / elapsed,
                    "manual_camera_bypass": self.manual_camera_bypass,
                    "split_reference_fps": self.split_reference_sent / elapsed,
                    "split_compare": self.split_compare_enabled,
                    "mode": "%dx%d" % (self.args.width, self.args.height),
                    "mean": self.window_stage(windowed_stages, "processing"),
                    "processing_p95": (windowed_stages.get("processing") or {}).get("p95"),
                    "processing_lifetime_mean": (stages.get("processing") or {}).get("mean"),
                    "input_age_mean": (stages.get("age_to_processing") or {}).get("mean"),
                    "input_age_p95": (stages.get("age_to_processing") or {}).get("p95"),
                    "loop_mean": (stages.get("live.loop_processed") or {}).get("mean"),
                    "loop_p95": (stages.get("live.loop_processed") or {}).get("p95"),
                    "misses": scope.count["passthrough"],
                    "skipped": scope.count["skipped_inputs"], "queue_drops": self.dropped,
                    "queue_drop_fps": self.dropped_window / elapsed,
                    "encode_expired": self.encode_expired_window, "encode_invalid": self.encode_invalid_window,
                    "age50": float(self.np.percentile(self.ages, 50)) if self.ages else None,
                    "age95": float(self.np.percentile(self.ages, 95)) if self.ages else None,
                    "age99": float(self.np.percentile(self.ages, 99)) if self.ages else None,
                    "detection_mean": self.window_stage(windowed_stages, "detection_align"),
                    "detection_lifetime_mean": (stages.get("detection_align") or {}).get("mean"),
                    # With launch-ahead overlap the real swap dispatch is timed
                    # as simswap_ahead (in the dispatching frame's window) while
                    # consumption fires a near-zero bookkeeping "simswap" stage;
                    # on serial or discarded frames "simswap" carries the true
                    # cost. Summing both keeps per-frame cost attribution honest
                    # in every mode, including the double cost of discards.
                    "simswap_mean": self.window_stage_sum(windowed_stages, ("simswap", "simswap_ahead")),
                    "simswap_lifetime_mean": self.stage_sum(stages, ("simswap", "simswap_ahead")),
                    "composite_mean": self.window_stage(windowed_stages, "composite"),
                    "composite_lifetime_mean": (stages.get("composite") or {}).get("mean"),
                    "neotrix_geom_mean": self.window_stage_sum(windowed_stages,
                        ("neotrix.geometry", "neotrix.landmarks", "neotrix.warp")),
                    "neotrix_geom_lifetime_mean": self.stage_sum(stages,
                        ("neotrix.geometry", "neotrix.landmarks", "neotrix.warp")),
                    "neotrix_look_mean": self.window_stage(windowed_stages, "neotrix.appearance"),
                    "neotrix_look_lifetime_mean": (stages.get("neotrix.appearance") or {}).get("mean"),
                    "shadow_mean": self.window_stage(windowed_stages, "neotrix.shadow"),
                    "cosmetrix_mean": self.distribution(self.cosmetrix_times).get("mean") if self.cosmetrix_times else None,
                    "cosmetrix_p95": self.distribution(self.cosmetrix_times).get("p95") if self.cosmetrix_times else None,
                    "cosmetrix_frames": self.cosmetrix.frames,
                    "cosmetrix_rendered": self.cosmetrix.rendered,
                    "cosmetrix_bypassed": self.cosmetrix.bypassed,
                    "cosmetrix_configured_active": self.cosmetrix.active,
                    "cosmetrix_effective": self.cosmetrix.cosmetic_effective,
                    "cosmetrix_execution_active": self.cosmetrix.execution_active,
                    "cosmetrix_render_active": self.cosmetrix.render_active,
                    "cosmetrix_camera_route": self.cosmetrix.camera_route_active,
                    "cosmetrix_effective_effects": sorted(key for key, active in self.cosmetrix.effect_effective.items() if active),
                    "cosmetrix_skipped_tracking": self.cosmetrix.skipped_tracking,
                    "cosmetrix_confidence": self.cosmetrix.last_confidence,
                    "cosmetrix_effects": self.cosmetrix.active_effect_names(),
                    "cosmetrix_error": self.cosmetrix.last_error,
                    "cosmetrix_profile_mode": getattr(self.cosmetrix, "profile_mode", None),
                    "cosmetrix_profile_interval": getattr(self.cosmetrix, "profile_interval", None),
                    "cosmetrix_effect_window": cosmetrix_effect_window,
                    "cosmetrix_effect_lifetime": (self.cosmetrix.effect_lifetime()
                                                  if hasattr(self.cosmetrix, "effect_lifetime") else {}),
                    "cosmetrix_mask_hits": getattr(getattr(self.cosmetrix, "_mask_cache", None), "hits", None),
                    "cosmetrix_mask_misses": getattr(getattr(self.cosmetrix, "_mask_cache", None), "misses", None),
                    "cosmetrix_mask_key_hits": dict(getattr(getattr(self.cosmetrix, "_mask_cache", None), "key_hits", {}) or {}),
                    "cosmetrix_mask_key_misses": dict(getattr(getattr(self.cosmetrix, "_mask_cache", None), "key_misses", {}) or {}),
                    "dermatrix_active": self.cosmetrix.derma_active,
                    "dermatrix_render_active": self.cosmetrix.derma_render_active,
                    "dermatrix_mode": self.cosmetrix.blemish_metrics().get("mode"),
                    "dermatrix_manual_targets": self.cosmetrix.blemish_metrics().get("manual_targets"),
                    "dermatrix_auto_targets": self.cosmetrix.blemish_metrics().get("auto_targets"),
                    "dermatrix_candidates": self.cosmetrix.blemish_metrics().get("candidates"),
                    "dermatrix_healed": self.cosmetrix.blemish_metrics().get("healed"),
                    "dermatrix_pixels": self.cosmetrix.blemish_metrics().get("pixels"),
                    "dermatrix_ms": self.cosmetrix.blemish_metrics().get("ms"),
                    "dermatrix_manual_inpainted": self.cosmetrix.blemish_metrics().get("manual_inpainted"),
                    "dermatrix_brush_radius_px": self.cosmetrix.blemish_metrics().get("brush_radius_px"),
                    "dermatrix_last_action": self.cosmetrix.blemish_metrics().get("last_action"),
                    "dermatrix_error": self.cosmetrix.blemish_metrics().get("error"),
                    "shadow_lifetime_mean": (stages.get("neotrix.shadow") or {}).get("mean"),
                    "gpu_percent": self.gpu_sample(scope, "gpu_percent"),
                    "gpu_vram_used_mib": self.gpu_sample(scope, "used_mib"),
                    "shm_slot_bytes": getattr(self.args, "shm_slot_bytes", None),
                    # Actual transformed-frame shape observed at the publish/
                    # encode boundary.  It remains null until a frame exists;
                    # requested capture arguments are reported separately above.
                    "output_width": self.output_width, "output_height": self.output_height,
                    "requested_output_width": self.args.width,
                    "requested_output_height": self.args.height,
                    "inference_size": int(getattr(opt, "crop_size", 224) or 224),
                    "priority_requested": (self.scheduler_info or {}).get("priority_requested"),
                    "priority_effective": (self.scheduler_info or {}).get("priority_effective"),
                    "affinity_requested": (self.scheduler_info or {}).get("affinity_requested"),
                    "affinity_effective_hex": (self.scheduler_info or {}).get("affinity_effective_hex"),
                    "logical_cpus": (self.scheduler_info or {}).get("logical_cpus"),
                    "scheduler_note": (self.scheduler_info or {}).get("scheduler_note"),
                    "composite_requested": getattr(self.args, "composite", "full"),
                    # reverse2original re-reads this env var for every frame —
                    # it IS the effective compositor mode, not a startup echo.
                    "composite_effective": os.environ.get("DOT_FLUXCORE_COMPOSITE"),
                    # Unlike composite (re-read per frame), overlap is latched once
                    # at pipeline setup on the options object — report that latched
                    # value, not the env echo. "off" also covers serial concurrency,
                    # where the attribute is never created.
                    "overlap_effective": getattr(opt, "_fluxcore_overlap", "off") if opt is not None else None,
                    "gpen_mean": (self.window_stage(windowed_stages, "gpen_crop") if self.window_stage(windowed_stages, "gpen_crop") is not None
                              else self.window_stage(windowed_stages, "gpen_full_frame")),
                    "restoration_mean": (self.window_stage(windowed_stages, "gpen_crop") if self.window_stage(windowed_stages, "gpen_crop") is not None
                              else self.window_stage(windowed_stages, "gpen_full_frame")),
                    "restoration_provider": (getattr(getattr(opt, "face_enhancer", None), "restoration_provider", None) or {}).get(
                        "id", "unavailable"),
                    "gpen_lifetime_mean": (stages.get("gpen_crop") or {}).get("mean"),
                    # OCULATRIX is its own FLUXSCOPE stage nested by the mouth/
                    # midline refinement path; mouth_landmarks_warp remains a
                    # separate transport-of-landmarks stage below.
                    "ocular_mean": self.window_stage(windowed_stages, "ocular"),
                    "ocular_lifetime_mean": (stages.get("ocular") or {}).get("mean"),
                    "ocular_active": opt._ocular_state[1],
                    "encode_mean": encode.get("mean"), "encode_p95": encode.get("p95"),
                    "pipe_mean": pipe.get("mean"), "pipe_p95": pipe.get("p95"),
                    "queue_wait_mean": queue_wait.get("mean"), "queue_wait_p95": queue_wait.get("p95"),
                    "send_interval_mean": send_interval.get("mean"), "send_interval_p95": send_interval.get("p95"),
                    "send_interval_p99": send_interval.get("p99"),
                    "jpeg_kib_mean": jpeg.get("mean") / 1024 if jpeg else None,
                    "transport_mode": "jpeg_fallback" if self.capacity_fallback else self.transport_mode,
                    "transport_fallback_reason":
                        "frame_exceeds_shm_capacity" if self.capacity_fallback
                        else self.transport_fallback_reason,
                    "shm_write_mean_ms": float(self.np.mean(self.shm_writes)) if self.shm_writes else None,
                    "shm_drops": self.shm_drops + (self.shm.drops if self.shm is not None else 0),
                    "gpen_strength_applied": (round(float(opt.gpen_strength) * 100.0, 2)
                                              if getattr(opt, "face_enhancer", None) is not None
                                              and hasattr(opt, "gpen_strength") else None),
                    "gpen_forward_bypassed_zero": scope.count.get("gpen_forward_bypassed_zero", 0),
                    "fluxcore_ahead_dispatched": scope.count.get("fluxcore_ahead.dispatched", 0),
                    "fluxcore_ahead_consumed": scope.count.get("fluxcore_ahead.consumed", 0),
                    "fluxcore_ahead_discarded": scope.count.get("fluxcore_ahead.discarded", 0),
                    "residency_forward_bypassed_zero": res.count.get("gpen_forward_bypassed_zero", 0) if res is not None else None,
                    "residency_audit_calls": res.count.get("audit_calls", 0) if res is not None else None,
                    "residency_resident_returned": res.count.get("resident_returned", 0) if res is not None else None,
                    "residency_consecutive_passes": res.good if res is not None else None,
                    "residency_disabled": res.disabled if res is not None else None,
                    "stabilizer_resets": self.stabilizer_resets,
                    # FLUX//WITNESS observe-only instruments.  Null means the
                    # measurement honestly does not exist (e.g. output-mesh
                    # amplitudes while mouth/ocular refinement is inactive);
                    # it is never a zero and never a verdict.
                    "witness_similarity": getattr(opt, "_witness_similarity", None),
                    "witness_similarity_ema": getattr(opt, "_witness_similarity_ema", None),
                    "witness_samples": getattr(opt, "_witness_samples", 0),
                    "witness_errors": getattr(opt, "_witness_errors", 0),
                    "witness_mean": self.window_stage(windowed_stages, "veridrix_embed"),
                    "witness_lifetime_mean": (stages.get("veridrix_embed") or {}).get("mean"),
                    "witness_cadence": getattr(opt, "witness_cadence", None),
                    "expr_input_open": expr_in.get("mouth_open"),
                    "expr_input_open_ema": expr_in_ema.get("mouth_open"),
                    "expr_input_eye_ema": expr_in_ema.get("eye_open"),
                    "expr_input_brow_ema": expr_in_ema.get("brow_raise"),
                    "expr_input_samples": getattr(opt, "_expr_input_samples", 0),
                    "expr_output_open": expr_out.get("mouth_open"),
                    "expr_output_open_ema": expr_out_ema.get("mouth_open"),
                    "expr_output_eye_ema": expr_out_ema.get("eye_open"),
                    "expr_output_samples": getattr(opt, "_expr_output_samples", 0),
                    "expr_transfer_open": transfer_open,
                    "stab_strain_t_last": getattr(opt, "_strain_t_last", None),
                    "stab_strain_t_ema": getattr(opt, "_strain_t_ema", None),
                    "stab_strain_t_max": strain_t_max,
                    "stab_strain_l_ema": getattr(opt, "_strain_l_ema", None),
                    "neotrix_tracking_loss": scope.count.get("neotrix.tracking_loss", 0),
                    "neotrix_unsupported_tracking": scope.count.get("neotrix.unsupported_tracking", 0),
                    "neotrix_capture_session_resets": scope.count.get("neotrix.capture_session_resets", 0),
                    "neotrix_geometry_frames": scope.count.get("neotrix.geometry_frames", 0),
                    "neotrix_appearance_frames": scope.count.get("neotrix.appearance_frames", 0),
                    "shadow_calls": scope.count.get("neotrix.shadow_calls", 0),
                    "pre_crease_calls": len(scope.samples.get("pre_crease", ())),
                    "mouth_warp_mean": self.window_stage(windowed_stages, "mouth_landmarks_warp"),
                    "mouth_warp_lifetime_mean": (stages.get("mouth_landmarks_warp") or {}).get("mean"),
                    "stage_window_ms": windowed_stages,
                    "window_seconds": elapsed,
                    "worker_perf_time": now,
                    **self.worker_cpu_metrics(elapsed),
                    **self.roi_counters(),
                    "effective_config": self.effective_config(neotrix, opt, scope),
                    "applied_revision": self.revision,
                    "avatar_generation": self.avatar_generation}
                self.telemetry = (self.revision, metrics)
                self.sent = 0
                self.passthrough_sent = 0
                self.manual_camera_sent = 0
                self.split_reference_sent = 0
                self.offered = self.dropped_window = 0
                self.encode_expired_window = self.encode_invalid_window = 0
                self.condition.notify()
            self.last_unique, self.last_report = count, now
            self.last_capture_frames = frames
        return True

    def provenance(self, original, frame, token, scope, cap, captured, sequence, opt, neotrix,
                   capture_tick, now_tick, passthrough=False, pixel_changed=None, manual_camera=False):
        import shm_transport
        p = 0
        if (token is not None and cap.neotrix_frame_token(sequence, captured) == token and
                getattr(neotrix, "session", None) == token[:2]):
            p |= shm_transport.PROV_SESSION_TOKEN
        if sequence > self.last_offered_seq and scope.sequence == sequence:
            p |= shm_transport.PROV_SEQUENCE_MONO
        if self.qpc_frequency and 0 <= (now_tick - capture_tick) * 1000.0 / self.qpc_frequency < MAX_AGE * 1000:
            p |= shm_transport.PROV_FRESH_DEADLINE
        if passthrough:
            return p | shm_transport.PROV_TRACKING_PASSTHROUGH
        if manual_camera:
            return p | shm_transport.PROV_CAMERA_BASE | shm_transport.PROV_MANUAL_CAMERA
        if (scope.face_count == 1 and not getattr(neotrix, "covered", True) and
                getattr(neotrix, "appearance_ok", False)):
            p |= shm_transport.PROV_FACE_DETECTED
        if (getattr(opt, "source_image", None) is not None and
                self.prov_simswap_seq == sequence and
                self.prov_simswap_avatar_gen == self.avatar_generation):
            p |= shm_transport.PROV_SIMSWAP_INFERRED
        if self.prov_composite_seq == sequence:
            p |= shm_transport.PROV_COMPOSITED
        if pixel_changed is None:
            pixel_changed = frame is not original and not self.np.array_equal(original, frame)
        if pixel_changed:
            p |= shm_transport.PROV_PIXEL_CHANGED
        if getattr(self, "_cosmetrix_rendered_frame", False):
            p |= shm_transport.PROV_COSMETRIX_RENDERED
        if self.cosmetrix.camera_route_active:
            p |= shm_transport.PROV_CAMERA_BASE
        return p

    def offer(self, original, frame, token, scope, cap, captured, sequence, opt=None, neotrix=None):
        covered = bool(neotrix is not None and getattr(neotrix, "covered", False))
        protocol2 = getattr(self.args, "protocol_version", 1) >= 2
        passthrough_enabled = self.output_policy == "passthrough" and protocol2
        # Adaptive live: pass the camera through only while the fresh per-frame
        # detector outcome proves zero faces in frame, and only after one verified
        # transformation this session has proven the detector pipeline is alive.
        # Anything else (face present, detection unknown, pipeline unproven) falls
        # back to black-state handling, which the compositor holds per its
        # Persistent-class rules.  Detector false negatives are the accepted
        # residual leak surface of this policy and are documented as such.
        adaptive_live = False
        if self.output_policy == "adaptive" and protocol2 and self.adaptive_proven:
            detected = getattr(opt, "_detect_faces", -1) if opt is not None else -1
            adaptive_live = detected == 0
        live_ok = passthrough_enabled or adaptive_live
        manual_camera = self.manual_camera_bypass
        raw_capable = passthrough_enabled or (self.output_policy == "adaptive" and protocol2)
        preserve_raw = manual_camera or self.split_compare_enabled or raw_capable and not covered
        raw = (original.copy() if preserve_raw and self.np.may_share_memory(original, frame) else original)
        self._cosmetrix_rendered_frame = False
        if not covered and not manual_camera:
            points = getattr(neotrix, "points", None) if neotrix is not None else None
            tracking_valid = bool(neotrix is not None and getattr(neotrix, "appearance_ok", False))
            started = time.perf_counter()
            rendered_before = self.cosmetrix.rendered
            frame = self.cosmetrix.apply(frame, points, tracking_valid)
            self._cosmetrix_rendered_frame = self.cosmetrix.rendered > rendered_before
            self.cosmetrix_times.append((time.perf_counter() - started) * 1000.0)
        if self.avatar_failed:
            self.black("Avatar switch failed — output black")
            return
        token_valid = token is not None and cap.neotrix_frame_token(sequence, captured) == token
        passthrough = False
        pixel_equal = None
        camera_base = self.cosmetrix.camera_route_active
        if manual_camera:
            frame = raw
            self._cosmetrix_rendered_frame = False
        elif camera_base and not covered:
            if not token_valid:
                self.black("Stale camera frame")
                return
        elif covered:
            if live_ok and token_valid:
                passthrough = True
                frame = raw
            else:
                self.black("Tracking lost")
                return
        else:
            unverified = (token is None or scope.face_count != 1 or
                          scope.last_inferred != sequence or frame is original)
            pixel_equal = None
            if not unverified:
                pixel_equal = frames_equal_exact(self.np, raw, frame)
                unverified = pixel_equal
            if unverified:
                if live_ok and token_valid:
                    passthrough = True
                    frame = raw
                    self._cosmetrix_rendered_frame = False
                else:
                    # Granular refusal naming: a frame that provably carried
                    # two or more swapped faces names that cause distinctly —
                    # the operator action (ask the second person to step out)
                    # is different from a stale inference or an unchanged
                    # pixel result, which keep the generic unverified state.
                    # face_count only exceeds 1 when this frame was actually
                    # processed, so the string can never mask a pipeline stall.
                    self.black("Multiple faces in frame" if scope.face_count > 1
                               else "No verified face replacement")
                    return
            else:
                # A fully verified transformed frame published: detection,
                # inference and compositing are all demonstrably alive.  Only
                # now may the adaptive policy trust zero-face detector verdicts.
                self.adaptive_proven = True
        if time.perf_counter() - captured >= MAX_AGE:
            return
        if not token_valid:
            self.black("Stale camera frame")
            return
        capture_tick = now_tick = 0
        if self.qpc_frequency:
            import shm_transport
            now_tick = shm_transport.qpc()
            capture_tick = shm_transport.capture_qpc(captured, now_tick, self.qpc_frequency)
        pixel_changed = False if manual_camera else (None if pixel_equal is None else not pixel_equal)
        provenance = (self.provenance(raw, frame, token, scope, cap, captured, sequence,
                                      opt, neotrix, capture_tick, now_tick, passthrough,
                                      pixel_changed=pixel_changed, manual_camera=manual_camera)
                      if opt is not None and neotrix is not None else 0)
        reference = None
        reference_provenance = 0
        if self.split_compare_enabled and not manual_camera and not passthrough:
            # The comparison reference is an unmodified input copy paired by
            # capture timestamp.  It travels as a provenance-marked sideband,
            # never inside the verified transformed-frame stream; the Studio
            # preview composites it and, while the operator has the split
            # armed, the clean output mirrors the same split (the Studio warns
            # the operator for as long as it is armed).  Disarming the split
            # ends it everywhere.
            reference = raw.copy()
            import shm_transport
            reference_provenance = ((provenance & (shm_transport.PROV_SESSION_TOKEN |
                                                   shm_transport.PROV_SEQUENCE_MONO |
                                                   shm_transport.PROV_FRESH_DEADLINE)) |
                                    shm_transport.PROV_CAMERA_BASE |
                                    shm_transport.PROV_SPLIT_REFERENCE)
        harmony = self.lighting.get("face_harmony", 0)
        detail = self.lighting.get("natural_detail", 0)
        import shm_transport
        required = shm_transport.PROV_REPLACE_REQUIRED
        if ((harmony or detail) and self.lighting["enabled"] and not self.lighting_compare
                and not (manual_camera or passthrough or camera_base or covered)
                and (provenance & required) == required):
            frame = self.cosmetrix.adaptive_finish(
                frame, raw, points, harmony, detail, (token[:2], self.avatar_generation), captured)
        else:
            self.cosmetrix.reset_finish()
        frame = self.apply_hybratrix_lighting(frame, manual_camera)
        self.publish_frame(frame, captured, cap, token, sequence, provenance, capture_tick,
                           reference=reference, reference_provenance=reference_provenance)

    def apply_hybratrix_lighting(self, frame, manual_camera):
        """Final full-frame software lighting, applied once per published frame.

        Runs after privacy validation and provenance, so it never changes what
        was verified.  Manual camera comparison frames are the unmodified camera
        by definition and are left alone.  Neutral, disabled and Compare states
        return the frame object itself: no pass, no allocation, no cost."""
        lut = self.lighting_lut
        if manual_camera or lut is None or self.lighting_compare or not self.lighting["enabled"]:
            return frame
        started = time.perf_counter()
        out = self.hybratrix.apply_lighting(frame, lut, self.np, self.cv)
        self.lighting_times.append((time.perf_counter() - started) * 1000.0)
        return out

    def lighting_state(self):
        if not self.lighting["enabled"]:
            return "bypassed"
        if self.lighting_compare:
            return "compare"
        return "active" if (self.lighting_lut is not None or self.lighting.get("face_harmony") or self.lighting.get("natural_detail")) else "neutral"

    def set_lighting(self, values):
        state = dict(self.lighting)
        if "hybratrix_lighting_enabled" in values:
            state["enabled"] = bool(values["hybratrix_lighting_enabled"])
        for axis in ("brightness", "warmth", "contrast", "face_harmony", "natural_detail"):
            key = "hybratrix_" + axis
            if key in values:
                state[axis] = int(values[key])
        self.lighting = state
        self.lighting_lut = self.hybratrix.build_lighting_lut(
            state["brightness"], state["warmth"], state["contrast"], self.np)

    def publish_frame(self, frame, captured, cap, token, sequence, provenance, capture_tick,
                      reference=None, reference_provenance=0):
        """Queue one fully rendered and privacy-validated frame for transport.

        Benchmark harnesses may replace this narrow boundary to measure the
        complete render path without encode/transport.  Replacing offer() is
        not equivalent because offer() also performs COSMETRIX, DERMATRIX and
        fail-closed source validation.
        """
        self.last_offered_seq = max(self.last_offered_seq, sequence)
        with self.condition:
            self.offered += 1
            self.output_height, self.output_width = frame.shape[:2]
            if self.pending is not None:
                self.dropped += 1
                self.dropped_window += 1
            self.pending = (self.revision, self.generation, frame, captured, cap, token, sequence,
                            time.perf_counter(), provenance, capture_tick, reference, reference_provenance)
            self.condition.notify()

    def encode(self):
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
                if frame is None:
                    continue
                if len(frame) == 10:
                    frame = frame + (None, 0)
                rev, generation, output, captured, cap, token, seq, offered_at, prov, capture_tick, reference, reference_prov = frame
                with self.condition:
                    self.output_height, self.output_width = output.shape[:2]
                now = time.perf_counter()
                with self.condition:
                    self.queue_wait.append((now - offered_at) * 1000)
                    if now - captured >= MAX_AGE:
                        self.encode_expired_window += 1
                        continue
                import shm_transport
                shm_frame = (self.shm is not None and not self.capacity_fallback and
                             output.shape[0] * output.shape[1] * 3 <= self.shm.payload_bytes)
                if self.shm is not None and not self.capacity_fallback and not shm_frame:
                    self.capacity_fallback = True
                jpg = None
                if not shm_frame:
                    ok, jpg = self.cv.imencode(".jpg", output, [self.cv.IMWRITE_JPEG_QUALITY, 87])
                    if not ok:
                        raise RuntimeError("JPEG encoding failed")
                encoded = time.perf_counter()
                age = encoded - captured
                with self.condition:
                    if (self.closed or generation != self.generation or rev != self.commands.current[0] or
                            age >= MAX_AGE or cap.neotrix_frame_token(seq, captured) != token):
                        self.encode_invalid_window += 1
                        continue
                    self.state = "Live"
                    self.encode_cost.append((encoded - now) * 1000)
                reference_notify = None
                if shm_frame:
                    try:
                        if reference is not None:
                            reference_notify = self.shm.publish(self.np.ascontiguousarray(reference), rev, generation,
                                                                seq, self.avatar_generation, reference_prov,
                                                                capture_tick, self.np)
                            if reference_notify is None:
                                self.shm_drops += 1
                        notify = self.shm.publish(self.np.ascontiguousarray(output), rev, generation,
                                                  seq, self.avatar_generation, prov, capture_tick, self.np)
                    except shm_transport.TransportError as error:
                        if error.reason != "frame_exceeds_shm_capacity":
                            raise
                        self.capacity_fallback = True
                        shm_frame = False
                        notify = None
                        reference_notify = None
                    else:
                        if notify is None:
                            self.shm_drops += 1
                            continue
                        self.shm_writes.append(self.shm.last_write_ms)
                if shm_frame:
                    # The sideband intentionally precedes its transformed pair;
                    # the GUI pairs them by the shared capture QPC and sequence.
                    if reference_notify is not None:
                        self.send(6, rev, reference_notify)
                        self.split_reference_sent += 1
                    self.send(6, rev, notify)
                else:
                    if jpg is None:
                        ok, jpg = self.cv.imencode(".jpg", output, [self.cv.IMWRITE_JPEG_QUALITY, 87])
                        if not ok:
                            raise RuntimeError("JPEG encoding failed")
                    if getattr(self.args, "protocol_version", 1) >= 2:
                        if reference is not None and reference.shape == output.shape:
                            ok, reference_jpg = self.cv.imencode(
                                ".jpg", reference, [self.cv.IMWRITE_JPEG_QUALITY, 87])
                            if not ok:
                                raise RuntimeError("Split-reference JPEG encoding failed")
                            # JPEG fallback carries the same sideband ordering as
                            # SHM: reference first, paired by capture QPC/sequence.
                            self.send(7, rev, shm_transport.JPEG_HEADER_STRUCT.pack(
                                seq, generation, self.avatar_generation, shm_transport.qpc(),
                                capture_tick, reference_prov, 0) + reference_jpg.tobytes())
                            self.split_reference_sent += 1
                        self.send(7, rev, shm_transport.JPEG_HEADER_STRUCT.pack(
                            seq, generation, self.avatar_generation, shm_transport.qpc(),
                            capture_tick, prov, 0) + jpg.tobytes())
                    else:
                        self.send(1, rev, struct.pack("<dq", age * 1000,
                                                      time.time_ns() // 100) + jpg.tobytes())
                ended = time.perf_counter()
                with self.condition:
                    self.ages.append(age * 1000)
                    self.pipe_cost.append((ended - encoded) * 1000)
                    if jpg is not None:
                        self.jpeg_bytes.append(len(jpg))
                    if self.last_sent_end is not None:
                        self.send_intervals.append((ended - self.last_sent_end) * 1000)
                    self.last_sent_end = ended
                    self.sent += 1
                    if prov & shm_transport.PROV_TRACKING_PASSTHROUGH:
                        self.passthrough_sent += 1
                    if prov & shm_transport.PROV_MANUAL_CAMERA:
                        self.manual_camera_sent += 1
        except Exception as error:
            self.error = error


def run(args, commands, controls, send, event, camera_factory=None):
    from types import ModuleType
    import cv2
    import numpy as np
    import yaml

    if not args.rc3:
        raise ValueError("Select the existing FLUXREFINE RC3 folder in Advanced.")
    if args.mode == "replace" and (not args.avatar or not args.avatar.is_file() or not args.device):
        raise ValueError("Select one camera and a readable, consented avatar image.")
    supplied = getattr(args, "session_dir", None)
    context = nullcontext(supplied) if supplied else tempfile.TemporaryDirectory(prefix="fluxform-heartlink-")
    with context as directory:
        work = Path(directory)
        event(2, 1 if args.mode == "replace" else 0, {"state": "Verifying audited RC3 sources"})
        root = stage(args.source, args.rc3, work)
        config = config_for(root, work, args, yaml)
        camera = work / "camera.json"
        camera.write_text(json.dumps({"camtrix": {
            "device_id": args.device or ("cam-" + "0" * 24), "backend": args.backend,
            "engine": "native", "resolution": [args.width, args.height], "fps": args.fps,
            "allow_physical": True, "mirror": True}}), encoding="utf-8")
        look = work / "appearance.json"
        look.write_text('{"enabled":true,"preset":"neutral","geometry_stage":"post"}', encoding="utf-8")
        for name in list(os.environ):
            if name.startswith(("DOT_", "FLUXFORM_")):
                os.environ.pop(name, None)
        os.environ.update(DOT_FLUX_PROFILE="equilibrium", DOT_FLUXCORE_MODE="fp32_graph",
                          DOT_FLUXCORE_CONCURRENCY="ahead", DOT_FLUXCORE_RESIDENCY="resident",
                          DOT_FLUXCORE_HUD="cached",
                          DOT_FLUXCORE_COMPOSITE=getattr(args, "composite", None) or "full",
                          DOT_FLUXCORE_OVERLAP=getattr(args, "overlap", None) or "off",
                          DOT_FLUXCORE_GPEN_AHEAD=getattr(args, "gpen_ahead", None) or "on",
                          DOT_FLUXCORE_UI="wait",
                          DOT_FLUXSCOPE=getattr(args, "fluxscope", "sampled"), DOT_FLUXSCOPE_OVERLAY="off",
                          DOT_FLUXDETAIL_MODE="resample", DOT_FLUXPOSE_MODE="guarded",
                          DOT_FLUXBLEND_MODE="off", DOT_FLUXSHADOW_MODE="off", DOT_FLUXSTABLE_MODE="off",
                          DOT_NEOTRIX_PROFILE=str(look), DOT_FLUXSCOPE_REPORT=str(work / "scope.json"))
        bridge = Bridge(args, commands, controls, send, event, cv2, np)
        bridge.scheduler_info = apply_scheduler(getattr(args, "priority", "normal"),
                                                getattr(args, "affinity", "os"))
        bridge.attach_transport()
        module = ModuleType("portal_rc3_sink")
        module.bridge = bridge
        sys.modules[module.__name__] = module
        sys.path.insert(0, str(work))
        old = Path.cwd()
        os.chdir(root)
        try:
            from dot.__main__ import main
            if camera_factory is not None:
                from dot.camtrix import capture
                capture.Camera = camera_factory(capture)
            if not bridge.probe:
                bridge.start()
            launch = ["-c", str(config), "--source", str(args.avatar or work / "probe.png"),
                      "--use_gpu", "--preset", "natural_live", "--gpen_strength", str(args.gpen / 100),
                      "--camtrix-profile", str(camera)]
            if (root / "src" / "dot" / "gpen" / "face_enhancement.py").is_file():
                launch.extend(("--gpen_type", "gpen_256"))
            main.main(args=launch, prog_name="FLUXFORM HEARTLINK", standalone_mode=False)
        finally:
            bridge.close()
            os.chdir(old)
