"""Private PORTAL adapter. Camera pixels travel only through the transform gate."""
import argparse
import hashlib
import importlib
import json
import math
from pathlib import Path
import struct
import subprocess
import sys
import threading
import time
import types
from collections import deque

GEOMETRY_HASH = "468852bb6b8b9fe6be9954f62d2097aa07d905ecee83d26988cd8a50c87c1359"
CONTROLS = ("eye_width", "eye_height", "eye_roundness", "iris_scale", "eye_spacing",
            "eyebrow_geometry", "nose_width", "nose_length", "midface_compression",
            "cheek_volume", "cheek_contour", "jaw_width", "jaw_taper", "chin_length",
            "chin_width", "chin_curvature", "lower_face_compression", "forehead", "temples")
wire = None


def send(kind, revision, payload=b""):
    wire.write(struct.pack("<BII", kind, revision, len(payload)))
    wire.write(payload)
    wire.flush()


def event(kind, revision, value):
    send(kind, revision, json.dumps(value, ensure_ascii=True, allow_nan=False).encode("utf-8"))


def unique(pairs):
    result = {}
    for key, value in pairs:
        if key in result:
            raise ValueError("Duplicate key: " + key)
        result[key] = value
    return result


def load_geometry(root):
    path = root / "neotrix" / "geometry.py"
    source = path.read_bytes()
    if hashlib.sha256(source).hexdigest() != GEOMETRY_HASH:
        raise ValueError("NEOTRIX geometry differs from the audited local revision.")
    module = types.ModuleType("portal_local_geometry")
    sys.modules[module.__name__] = module
    exec(compile(source, str(path), "exec"), module.__dict__)
    return module


def load_camera(root):
    # Import only CAMTRIX. DOT's package initializer loads unrelated models.
    package = types.ModuleType("portal_local_dot")
    package.__path__ = [str(root)]
    sys.modules[package.__name__] = package
    devices = importlib.import_module("portal_local_dot.camtrix.devices")
    capture = importlib.import_module("portal_local_dot.camtrix.capture")
    config = importlib.import_module("portal_local_dot.camtrix.config")
    return devices, capture, config


def gpu_inventory():
    try:
        out = subprocess.check_output(
            ["nvidia-smi", "--query-gpu=name,memory.total,memory.used,utilization.gpu,driver_version",
             "--format=csv,noheader"], timeout=3, stderr=subprocess.DEVNULL,
            creationflags=getattr(subprocess, "CREATE_NO_WINDOW", 0))
        return out.decode("utf-8", errors="replace").strip()
    except (OSError, subprocess.SubprocessError):
        return "NVIDIA metrics unavailable"


def devices_for_ui(devices):
    rows, errors = devices.inventory()
    return {"devices": [{"device": row.identity, "backend": row.backend,
                          "name": row.name or "Camera", "classification": row.classification}
                         for row in rows if row.identity],
            "backend_errors": sorted(errors), "gpu": gpu_inventory()}


def capabilities(bundle, args):
    devices, capture, _ = bundle
    rows, _ = devices.inventory()
    matches = [d for d in rows if d.identity == args.device and d.backend == args.backend]
    if len(matches) != 1:
        raise ValueError("Selected camera unavailable. Refresh camera discovery.")
    reader = (capture.MediaReader if args.backend == "msmf" else capture.DirectReader)(matches[0])
    try:
        return [dict(vars(mode)) for mode in dict.fromkeys(mode for mode, _ in reader.modes())]
    finally:
        reader.close()


def camera_control_session(args):
    """Independent hardware-control helper: binds one DirectShow endpoint without
    streaming and serves JSON control operations from stdin.  Every outcome is
    emitted as event kind 9 correlated by op_id; the device is fixed for the
    life of the process, so an operation naming another device is stale."""
    import hybratrix
    devices, capture, _ = load_camera(args.source)
    rows, _ = devices.inventory()
    matches = [d for d in rows if d.identity == args.device and d.backend == "dshow"]
    if len(matches) != 1:
        raise ValueError("Selected camera unavailable. Refresh camera discovery.")
    reader = capture.DirectReader(matches[0])
    identity = matches[0].identity

    def sample(seconds, cancel):
        # A short-lived capture graph on this endpoint only for the analysis
        # window; the control binding stays unstreamed the rest of the time.
        capture_reader = capture.DirectReader(matches[0])
        try:
            modes = capture_reader.modes()
            if not modes:
                raise OSError("The camera advertised no usable capture modes.")
            mode, media = min(modes, key=lambda item: (abs(item[0].width * item[0].height - 640 * 480),
                                                       -(item[0].fps or 0)))
            capture_reader.configure(mode, media, mode.fps or 30)
            frames = []
            started = time.perf_counter()
            while time.perf_counter() - started < seconds and not cancel.is_set():
                frame = capture_reader.read()[0]
                if frame is not None:
                    frames.append(frame)
            elapsed = time.perf_counter() - started
            return {"frames": frames, "elapsed": elapsed,
                    "mode": {"width": mode.width, "height": mode.height, "fps": mode.fps,
                             "pixel_format": mode.pixel_format}}
        finally:
            capture_reader.close()

    def open_settings(op, source, actual):
        """The driver's own settings dialog must be created on the thread that
        bound its filter.  This runs on the executor's worker thread, so a
        second, non-streaming binding of the same endpoint is made there; the
        modal call returns when the user closes the sheet."""
        hwnd = int(op.get("hwnd") or 0)
        page_reader = capture.DirectReader(matches[0])
        try:
            return hybratrix.open_property_page(page_reader.filter, hwnd,
                                                "FLUXFORM — " + (matches[0].name or "Camera settings"))
        finally:
            page_reader.close()

    try:
        executor = hybratrix.ControlExecutor(
            lambda wanted: (reader.filter, identity),
            lambda op_id, payload: event(9, 0, dict(payload, op_id=op_id)),
            sampler=sample)
        executor.property_page = open_settings
        event(9, 0, {"op_id": None, "op": "ready", "status": "ok", "device": identity})
        for line in sys.stdin:
            try:
                body = json.loads(line, object_pairs_hook=unique)
            except ValueError as error:
                event(9, 0, {"op_id": None, "op": None, "status": "rejected", "reason": str(error)})
                continue
            if body == {"stop": True}:
                break
            if not isinstance(body, dict) or not isinstance(body.get("op_id"), str):
                event(9, 0, {"op_id": None, "op": None, "status": "rejected", "reason": "op_id is required"})
                continue
            executor.submit(body.pop("op_id"), body)
        executor.close()
    finally:
        reader.close()


class Commands:
    def __init__(self, extended=()):
        if extended:
            import registry
            registry.ensure_loaded()
        self.extended = extended
        self.error = None
        self.stop = threading.Event()
        self.current = (0, {})
        self.lock = threading.Lock()
        self.pending = deque()
        self.rejected = deque(maxlen=64)
        self.last_cmd_rev = 0

    def lines(self):
        if not self.extended or sys.platform != "win32":
            yield from sys.stdin
            return

        # Avoid a blocking CRT pipe read while legacy numerical libraries
        # initialize native DLLs in the same process.
        import ctypes
        from ctypes import wintypes
        import msvcrt
        import os

        check = ctypes.WinDLL("kernel32", use_last_error=True).PeekNamedPipe
        check.argtypes = (wintypes.HANDLE, wintypes.LPVOID, wintypes.DWORD,
                          wintypes.LPVOID, ctypes.POINTER(wintypes.DWORD), wintypes.LPVOID)
        check.restype = wintypes.BOOL
        fd = sys.stdin.fileno()
        handle = msvcrt.get_osfhandle(fd)
        available = wintypes.DWORD()
        pending = bytearray()
        while not self.stop.is_set():
            if not check(handle, None, 0, None, ctypes.byref(available), None):
                error = ctypes.get_last_error()
                if error in (109, 232):
                    return
                raise ctypes.WinError(error)
            if not available.value:
                self.stop.wait(.012)
                continue
            chunk = os.read(fd, min(available.value, 4096))
            if not chunk:
                return
            pending.extend(chunk)
            while b"\n" in pending:
                line, _, tail = pending.partition(b"\n")
                pending = tail
                yield line
            if len(pending) > 65536:
                raise ValueError("PORTAL command exceeds 64 KiB.")

    # Parse one command line. Returns the command dict, or None for {"stop":true}.
    # Raises ValueError on anything malformed — the caller emits a kind=8
    # rejection instead of killing the worker.
    def parse(self, line):
        body = json.loads(line, object_pairs_hook=unique)
        if body == {"stop": True}:
            return None
        if not isinstance(body, dict):
            raise ValueError("Invalid PORTAL command.")
        extra = set(body) - {"revision", "kind", "geometry", "gpen", "avatar", "avatar_generation", "output_policy", "blemish_action", "camera_bypass", "lighting_bypass", "split_compare", "identity_key"}
        if extra:
            raise ValueError("Unsupported command fields: " + ", ".join(sorted(str(k) for k in extra)))
        identity_key = body.get("identity_key")
        if identity_key is not None and type(identity_key) is not str:
            raise ValueError("identity_key must be a string or null.")
        revision, values = body.get("revision"), body.get("geometry")
        if type(revision) is not int or not self.last_cmd_rev < revision < 2**31:
            raise ValueError("Invalid profile revision.")
        if not isinstance(values, dict):
            raise ValueError("geometry must contain a parameter payload.")
        if self.extended:
            # The parameter registry is the single source for the extended
            # control surface: ints, decimals, bools, enums and #RRGGBB colors.
            import registry
            values = registry.validate_values(values)
        else:
            for key, value in values.items():
                if key not in CONTROLS or type(value) is not int or not -100 <= value <= 100:
                    raise ValueError("{} received {!r}; expected a known control and an integer -100 to 100."
                                     .format(key, value))
        kind = body.get("kind", "soft")
        if kind not in ("soft", "barrier"):
            raise ValueError("Invalid command kind {!r}.".format(kind))
        avatar = body.get("avatar")
        if avatar is not None:
            if not isinstance(avatar, str):
                raise ValueError("avatar must be an image path.")
            kind = "barrier"
        gpen = body.get("gpen")
        if gpen is not None and (isinstance(gpen, bool) or not isinstance(gpen, (int, float))
                                 or not 0 <= gpen <= 100):
            raise ValueError("gpen must be a percentage from 0 to 100.")
        generation = body.get("avatar_generation")
        if generation is not None and (type(generation) is not int or generation < 0):
            raise ValueError("avatar_generation must be a non-negative integer.")
        policy = body.get("output_policy")
        if policy is not None and policy not in ("strict", "balanced", "continuity", "persistent", "passthrough", "adaptive"):
            raise ValueError("output_policy must be strict, balanced, continuity, persistent, passthrough or adaptive.")
        camera_bypass = body.get("camera_bypass")
        if camera_bypass is not None and type(camera_bypass) is not bool:
            raise ValueError("camera_bypass must be a boolean.")
        lighting_bypass = body.get("lighting_bypass")
        if lighting_bypass is not None and type(lighting_bypass) is not bool:
            raise ValueError("lighting_bypass must be a boolean.")
        split_compare = body.get("split_compare")
        if split_compare is not None and type(split_compare) is not bool:
            raise ValueError("split_compare must be a boolean.")
        action = body.get("blemish_action")
        if action is not None:
            if not isinstance(action, dict):
                raise ValueError("blemish_action must be an object.")
            extra_action = set(action) - {"op", "x", "y"}
            if extra_action:
                raise ValueError("Unsupported blemish action fields: " + ", ".join(sorted(str(k) for k in extra_action)))
            op = action.get("op")
            if op not in ("add", "remove_nearest", "clear_manual"):
                raise ValueError("blemish action op must be add, remove_nearest or clear_manual.")
            needs_point = op in ("add", "remove_nearest")
            point = {}
            for axis in ("x", "y"):
                value = action.get(axis)
                if needs_point and (isinstance(value, bool) or not isinstance(value, (int, float)) or
                                    not 0.0 <= float(value) <= 1.0):
                    raise ValueError("blemish action " + axis + " must be a normalized number from 0 to 1.")
                if value is not None:
                    if isinstance(value, bool) or not isinstance(value, (int, float)) or not 0.0 <= float(value) <= 1.0:
                        raise ValueError("blemish action " + axis + " must be a normalized number from 0 to 1.")
                    point[axis] = float(value)
            action = {"op": op}
            action.update(point)
        return {"revision": revision, "kind": kind, "geometry": values,
                "gpen": gpen, "avatar": avatar, "avatar_generation": generation,
                "output_policy": policy, "blemish_action": action, "camera_bypass": camera_bypass,
                "lighting_bypass": lighting_bypass, "split_compare": split_compare,
                "identity_key": identity_key}

    def read(self):
        try:
            for line in self.lines():
                try:
                    command = self.parse(line)
                except (TypeError, ValueError) as error:
                    with self.lock:
                        self.rejected.append((None, str(error)))
                    print(str(error), file=sys.stderr)
                    continue
                if command is None:
                    break
                with self.lock:
                    self.last_cmd_rev = command["revision"]
                    # Only the replace pipeline drains(); the synthetic stream
                    # reads self.current directly, so queueing there would leak.
                    # Soft commands coalesce at insert into the latest tail.
                    if self.extended:
                        self._enqueue(command)
                    values = command["geometry"]
                    self.current = (command["revision"],
                                    values if self.extended else {k: v / 100 for k, v in values.items() if v})
        except (TypeError, ValueError, OSError) as error:
            self.error = str(error)
            print(self.error, file=sys.stderr)
        finally:
            self.stop.set()

    # Soft commands coalesce into the latest state, but commands carrying an
    # action or a preview-sideband transition are events, not pure state:
    # replacing them with a plain soft tail would silently drop the transition.
    def _enqueue(self, command):
        def eventful(item):
            return item.get("blemish_action") is not None or item.get("split_compare") is not None
        if command["kind"] == "soft" and self.pending and \
                self.pending[-1]["kind"] == "soft" and \
                not eventful(self.pending[-1]) and not eventful(command):
            self.pending[-1] = command
        else:
            self.pending.append(command)

    # Drain pending commands at a frame boundary. Consecutive soft commands
    # coalesce into the latest complete soft state; every barrier command is
    # preserved in exact order so a hard reset can never be dropped behind a
    # slider burst.
    def drain(self):
        with self.lock:
            items = list(self.pending)
            self.pending.clear()
            rejects = list(self.rejected)
            self.rejected.clear()
        merged, soft = [], None
        for command in items:
            if command["kind"] == "soft":
                if command.get("blemish_action") is not None or command.get("split_compare") is not None:
                    if soft is not None:
                        merged.append(soft)
                        soft = None
                    merged.append(command)
                else:
                    soft = command
            else:
                if soft is not None:
                    merged.append(soft)
                    soft = None
                merged.append(command)
        if soft is not None:
            merged.append(soft)
        return merged, rejects


def fixture(geometry, width, height):
    """Generated artwork and landmarks for exercising NEOTRIX without a camera."""
    cv, np = geometry.cv2, geometry.np
    frame = np.full((height, width, 3), (26, 20, 20), dtype=np.uint8)
    scale = min(width / 350, height / 300)
    offset = np.array([(width - 350 * scale) / 2, (height - 300 * scale) / 2])

    def xy(x, y):
        return tuple(np.rint(np.array([x, y]) * scale + offset).astype(int))

    def oval(x, y, w, h, color, thickness=-1):
        axes = tuple(np.rint([w * scale, h * scale]).astype(int))
        cv.ellipse(frame, xy(x, y), axes, 0, 0, 360, color, thickness, cv.LINE_AA)

    oval(175, 148, 82, 96, (97, 63, 126), 2)
    oval(175, 148, 76, 90, (135, 98, 190))
    for pos in (135, 215):
        oval(pos, 118, 20, 8, (226, 213, 240))
        oval(pos, 118, 6, 7, (72, 48, 58))
    oval(175, 189, 29, 6, (75, 37, 113))
    cv.line(frame, xy(175, 134), xy(164, 163), (89, 52, 122), 2, cv.LINE_AA)
    cv.line(frame, xy(164, 163), xy(184, 164), (89, 52, 122), 2, cv.LINE_AA)
    p = np.full((478, 2), (175, 148), dtype=np.float32)
    for index, angle in zip(geometry.OVAL, np.linspace(-np.pi / 2, 3 * np.pi / 2,
                                                     len(geometry.OVAL), endpoint=False)):
        p[index] = 175 + 76 * math.cos(angle), 148 + 90 * math.sin(angle)
    for index, point in {10: (175, 58), 152: (175, 238), 33: (114, 118), 133: (155, 119),
                         362: (193, 118), 263: (234, 117), 159: (135, 111), 145: (135, 126),
                         386: (215, 111), 374: (215, 125), 4: (174, 155), 168: (175, 122),
                         50: (123, 156), 280: (227, 156), 172: (111, 203), 397: (240, 203),
                         17: (175, 194), 13: (175, 185), 14: (175, 188), 61: (146, 186),
                         291: (201, 186), 468: (135, 118), 469: (132, 118),
                         473: (215, 118), 474: (212, 118)}.items():
        p[index] = point
    return frame, (p * scale + offset).astype(np.float32)


def transform_verified(geometry, frame, points, values):
    if not values or points is None:
        return None
    try:
        output, _, field, _ = geometry.transform(frame, points, values)
    except geometry.GeometryRejected:
        return None
    if field is None or output is frame:
        return None
    x0, y0, x1, y1 = field.bounds
    if geometry.np.array_equal(frame[y0:y1, x0:x1], output[y0:y1, x0:x1]):
        return None
    return output


def stream(args, geometry):
    """Run the generated geometry demo. This mode never opens a camera."""
    cv, np = geometry.cv2, geometry.np
    import shm_transport
    commands = Commands()
    threading.Thread(target=commands.read, daemon=True).start()
    previous = None
    sample, points = fixture(geometry, args.width, args.height)
    sequence = received = processed = 0
    last_report = target = time.perf_counter()
    ages = deque(maxlen=180)
    shm_writes = deque(maxlen=180)
    generation = 0
    shm_drops = 0
    producer, transport_mode, fallback_reason = shm_transport.open_from_args(args)

    def status(revision, state):
        nonlocal previous, generation
        if (revision, state) != previous:
            generation += 1
            event(2, revision, {"state": state})
            previous = (revision, state)

    def publish(output, revision, captured_perf):
        nonlocal shm_drops
        provenance = (shm_transport.PROV_SYNTHETIC | shm_transport.PROV_SEQUENCE_MONO |
                      shm_transport.PROV_PIXEL_CHANGED)
        if producer is not None:
            capture_tick = shm_transport.capture_qpc(captured_perf)
            if (shm_transport.qpc() - capture_tick) * 1000.0 / producer.frequency < 300.0:
                provenance |= shm_transport.PROV_FRESH_DEADLINE
            notify = producer.publish(output, revision, generation, sequence, 0,
                                      provenance, capture_tick, np)
            if notify is not None:
                shm_writes.append(producer.last_write_ms)
                send(6, revision, notify)
                return True
            shm_drops += 1
            return False
        capture_tick = shm_transport.capture_qpc(captured_perf)
        if (shm_transport.qpc() - capture_tick) * 1000.0 / shm_transport.qpf() < 300.0:
            provenance |= shm_transport.PROV_FRESH_DEADLINE
        ok, jpeg = cv.imencode(".jpg", output, [cv.IMWRITE_JPEG_QUALITY, 87])
        if not ok:
            raise RuntimeError("Transformed preview encoding failed.")
        if getattr(args, "protocol_version", 1) >= 2:
            send(7, revision, shm_transport.JPEG_HEADER_STRUCT.pack(
                sequence, generation, 0, shm_transport.qpc(), capture_tick,
                provenance, 0) + jpeg.tobytes())
        else:
            age = time.perf_counter() - captured_perf
            send(1, revision, struct.pack("<dq", age * 1000, time.time_ns() // 100) + jpeg.tobytes())
        return True

    while not commands.stop.is_set():
        now = time.perf_counter()
        target = max(target + 1 / args.fps, now)
        if commands.stop.wait(max(0, target - now)):
            break
        revision, values = commands.current
        sequence += 1
        if 130 <= sequence % 150 < 150:
            status(revision, "Synthetic tracking loss")
            continue
        started = time.perf_counter()
        received += 1
        output = transform_verified(geometry, sample, points, values)
        if output is None:
            status(revision, "No verified transformation" if values else "Adjust geometry to enable output")
        else:
            if commands.current[0] == revision and not commands.stop.is_set():
                try:
                    published = publish(np.ascontiguousarray(output), revision, started)
                except shm_transport.TransportError as error:
                    if error.reason == "frame_exceeds_shm_capacity":
                        producer = None
                        fallback_reason = error.reason
                        transport_mode = "jpeg_fallback"
                        published = publish(np.ascontiguousarray(output), revision, started)
                    else:
                        raise
                if published:
                    previous = None
                    processed += 1
                    ages.append((time.perf_counter() - started) * 1000)
        now = time.perf_counter()
        if now - last_report >= 1:
            elapsed = now - last_report
            transformed = processed / elapsed
            event(4, revision, {"capture": received / elapsed, "processed": transformed,
                                "transformed_fps": transformed,
                                "sent": transformed, "mode": "%sx%s" % (args.width, args.height),
                                "age95": float(np.percentile(ages, 95)) if ages else None,
                                "age99": float(np.percentile(ages, 99)) if ages else None,
                                "mean": float(np.mean(ages)) if ages else None, "skipped": 0, "misses": 0,
                                "transport_mode": transport_mode,
                                "transport_fallback_reason": fallback_reason,
                                "shm_write_mean_ms": float(np.mean(shm_writes)) if shm_writes else None,
                                "shm_drops": shm_drops})
            last_report = now
            received = processed = 0
    if producer is not None:
        producer.close()




def self_test(geometry, args):
    cv, np = geometry.cv2, geometry.np
    frame, points = fixture(geometry, args.width, args.height)
    values = {"jaw_width": -.32, "eye_height": .25}
    expected = transform_verified(geometry, frame, points, values)
    assert expected is not None and not np.array_equal(expected, frame)
    assert transform_verified(geometry, frame, None, values) is None
    assert transform_verified(geometry, frame, points - 10000, values) is None
    assert transform_verified(geometry, frame, points, {}) is None
    assert transform_verified(geometry, np.zeros_like(frame), points, values) is None
    result = {}
    for encode in (False, True):
        elapsed = []
        for _ in range(180):
            start = time.perf_counter()
            output = transform_verified(geometry, frame, points, values)
            if encode:
                assert cv.imencode(".jpg", output, [cv.IMWRITE_JPEG_QUALITY, 87])[0]
            elapsed.append(time.perf_counter() - start)
        result["geometry_and_jpeg" if encode else "geometry_only"] = {
            "fps": len(elapsed) / sum(elapsed), "mean_ms": float(np.mean(elapsed) * 1000),
            "p95_ms": float(np.percentile(elapsed, 95) * 1000)}
    return result


def main():
    global wire
    sys.stdout.flush()
    wire = sys.stdout.buffer
    sys.stdout = sys.stderr
    parser = argparse.ArgumentParser()
    parser.add_argument("mode", choices=("discover", "caps", "replace", "engine-probe", "synthetic", "self-test", "portable-check", "portable-repair", "camera-control"))
    parser.add_argument("--source", required=True, type=Path)
    parser.add_argument("--rc3", type=Path)
    parser.add_argument("--session-dir", type=Path)
    parser.add_argument("--avatar", type=Path)
    parser.add_argument("--gpen", type=float, default=70)
    parser.add_argument("--device")
    parser.add_argument("--backend", choices=("auto", "dshow", "msmf"), default="auto")
    parser.add_argument("--width", type=int, default=1280)
    parser.add_argument("--height", type=int, default=720)
    parser.add_argument("--fps", type=int, default=30)
    parser.add_argument("--shm-name")
    parser.add_argument("--shm-mutex")
    parser.add_argument("--shm-slot-bytes", type=int)
    parser.add_argument("--protocol-version", type=int, default=1)
    parser.add_argument("--no-shm", action="store_true")
    parser.add_argument("--priority", choices=("normal", "above_normal", "high", "realtime"),
                        default="normal")
    parser.add_argument("--affinity", default="os")
    parser.add_argument("--composite", choices=("full", "roi_bucket"), default="full")
    parser.add_argument("--overlap", default="off", choices=["off", "ahead"])
    args = parser.parse_args()
    if args.priority == "realtime":
        parser.error("--priority realtime is rejected; use normal, above_normal or high")
    if not 0 <= args.gpen <= 100:
        parser.error('--gpen must be a percentage from 0 to 100')
    worker_dir = str(Path(__file__).resolve().parent)
    if worker_dir not in sys.path:
        sys.path.insert(0, worker_dir)
    try:
        if not (320 <= args.width <= 1920 and 240 <= args.height <= 1080 and 1 <= args.fps <= 60):
            raise ValueError("Invalid capture mode. Use 320x240 to 1920x1080 at 1–60 FPS.")
        if args.mode == "discover":
            event(5, 0, devices_for_ui(load_camera(args.source)[0]))
        elif args.mode == "caps":
            event(5, 0, {"formats": capabilities(load_camera(args.source), args)})
        elif args.mode == "camera-control":
            if not args.device:
                parser.error("camera-control requires --device")
            camera_control_session(args)
        elif args.mode in ("replace", "engine-probe"):
            sys.path.insert(0, str(Path(__file__).resolve().parent))
            import heartlink
            import registry
            # The parameter registry is the single source for the live
            # command surface — no duplicated key lists here.
            commands = Commands(tuple(registry.ensure_loaded()))
            heartlink.run(args, commands, CONTROLS, send, event)
        elif args.mode in ("portable-check", "portable-repair"):
            sys.path.insert(0, str(Path(__file__).resolve().parent))
            import portable_runtime
            event(5, 0, portable_runtime.run_check(source=args.source, rc3=args.rc3,
                                                   repair=args.mode == "portable-repair"))
        elif args.mode == "self-test":
            sys.stderr.write(json.dumps(self_test(load_geometry(args.source), args)) + "\n")
        else:
            stream(args, load_geometry(args.source))
        return 0
    except Exception as exc:
        # The GUI displays a diagnostic without paths or machine identifiers.
        print(repr(exc), file=sys.stderr)
        message = str(exc) if isinstance(exc, (ValueError, RuntimeError, OSError)) or args.mode in ("replace", "engine-probe") else (
            type(exc).__name__ + ": check the selected runtime, CAMTRIX source and model.")
        if "0x80070005" in str(exc):
            message = "Windows denied camera access (0x80070005). Check desktop camera access and retry."
        event(3, 0, {"error": message})
        return 2


if __name__ == "__main__":
    sys.exit(main())
