"""Bounded camera lifecycle and a single latest-frame mailbox for DOT."""

from dataclasses import dataclass
from threading import Condition, Event, Thread
from time import perf_counter
from typing import Optional

import cv2
import numpy as np

from .controls import camera_controls
from .devices import inventory, negotiate, resolve
from .directshow import DirectReader
from .metrics import CaptureMetrics
from .opencv_capture import OpenCVReader
from .windows import MediaReader, NATIVE_FORMATS


@dataclass(frozen=True)
class FramePacket:
    frame: np.ndarray
    sequence: int
    captured_at: float
    device_id: str
    session: int
    backend: str
    capture_format: str
    width: int
    height: int
    source_time_100ns: Optional[int]


class Camera:
    def __init__(self, settings, *, discover=inventory, open_native=None, open_compat=OpenCVReader):
        self.settings = settings
        self.discover = discover
        self.open_native = open_native or {"msmf": MediaReader, "dshow": DirectReader}
        self.open_compat = open_compat
        self.condition = Condition()
        self.halt = Event()
        self.thread = None
        self.started = False
        self.identity = None
        self.latest = None
        self.sequence = 0
        self.session = 0
        self.error = None
        self.state = "idle"
        self.device = self.mode = None
        self.advertised = None
        self.controls = {}
        self.evidence = {}
        self.recent_errors = []
        self.metrics = CaptureMetrics()
        self.deadline = float("inf")

    def start(self):
        if self.thread is not None:
            raise RuntimeError("CAMTRIX camera instances can be started once")
        self.started = True
        self.state = "initializing"
        self.deadline = perf_counter() + self.settings.startup_timeout + 1
        self.thread = Thread(target=self._run, name="CAMTRIX-CAPTURE", daemon=True)
        self.thread.start()
        return self

    def _run(self):
        try:
            rounds = self.settings.reconnect_attempts + 1
            for attempt in range(rounds):
                if self.halt.is_set():
                    return
                if attempt:
                    with self.condition:
                        self.state = "reconnecting"
                        self.metrics.counts["reconnect_attempts"] += 1
                    if self.halt.wait(min(1.5, .25 * 2 ** (attempt - 1))):
                        return
                deadline = perf_counter() + self.settings.startup_timeout
                self.deadline = deadline + 1
                devices, errors = self.discover()
                if self.identity is None:
                    try:
                        selected = resolve(devices, self.settings)
                    except ValueError as exc:
                        self._failure(str(exc) + (": " + str(errors) if errors else ""))
                        continue
                    self.identity = selected[0].identity
                    self.initial_backend = selected[0].backend
                    self.initial_index = selected[0].index
                selected = [device for device in devices if device.identity == self.identity
                            and (self.settings.backend == "auto" or device.backend == self.settings.backend)]
                if not selected or len(selected) != len({d.backend for d in selected}):
                    self._failure("The selected camera is absent or its endpoint is ambiguous")
                    continue
                if any(d.classification != "virtual" for d in selected) and not self.settings.allow_physical:
                    raise ValueError("Set allow_physical: true to authorize this camera's unfiltered input")
                if self.settings.engine == "opencv":
                    if any(d.index != self.initial_index or d.backend != self.initial_backend for d in selected):
                        self._failure("OpenCV index changed; select it explicitly again or use native capture")
                        continue
                    self._run_compat(selected[0], deadline)
                else:
                    self._run_native(selected, deadline)
            if not self.halt.is_set():
                raise RuntimeError("Camera unavailable after %d attempt(s): %s" %
                                   (rounds, "; ".join(self.recent_errors[-5:])))
        except Exception as exc:
            with self.condition:
                if not self.halt.is_set():
                    self.error = exc
                    self.state = "failed"
        finally:
            with self.condition:
                self.latest = None
                self.condition.notify_all()

    def _failure(self, message):
        with self.condition:
            self.latest = None
            if self.state == "streaming":
                self.state = "interrupted"
            self.metrics.counts["acquisition_failures"] += 1
            self.recent_errors = (self.recent_errors + [message])[-16:]
            self.condition.notify_all()

    def _backend_evidence(self, device, key, value):
        with self.condition:
            self.evidence.setdefault(device.backend, {})[key] = value

    def _try_open(self, device):
        self._backend_evidence(device, "open_attempted", True)
        reader = self.open_native[device.backend](device)
        self._backend_evidence(device, "opened", True)
        return reader

    def _run_native(self, devices, deadline):
        ordered = [(device, None) for device in devices]
        settings = self.settings
        if settings.fps == "max" and len(devices) > 1:
            ordered = []
            for device in devices:
                if self.halt.is_set() or perf_counter() >= deadline:
                    return
                reader = None
                try:
                    reader = self._try_open(device)
                    for mode, _, fps in negotiate(reader.modes(), settings, NATIVE_FORMATS):
                        ordered.append((device, (mode, fps)))
                except (OSError, ValueError, RuntimeError) as exc:
                    self._failure("%s: %s" % (device.backend, exc))
                finally:
                    if reader is not None:
                        reader.close()
            ordered.sort(key=lambda entry: -entry[1][1])

        for device, expected in dict.fromkeys(ordered):
            candidate_index = 0
            while not self.halt.is_set() and perf_counter() < deadline:
                self.deadline = deadline + 1
                reader = None
                try:
                    reader = self._try_open(device)
                    options = negotiate(reader.modes(), settings, NATIVE_FORMATS)
                    if expected is not None:
                        options = [row for row in options if (row[0], row[2]) == expected]
                    if candidate_index >= len(options):
                        if candidate_index == 0:
                            self._failure("%s: no advertised mode satisfies %sx%s at %s FPS, format %s" %
                                          (device.backend, *settings.resolution, settings.fps, settings.pixel_format))
                        break
                    mode, token, fps = options[candidate_index]
                    self._backend_evidence(device, "matching_format_advertised", True)
                    reader.configure(mode, token, fps)
                    self._backend_evidence(device, "configured", True)
                    source = getattr(reader, "source", None) or getattr(reader, "filter", None)
                    controls = camera_controls(source, settings.controls, reader.stack) if source else {}
                    self._validate_mode(reader.mode, fps)
                    before = self.sequence
                    try:
                        self._stream(reader, device, mode, controls, deadline)
                        return
                    except (OSError, RuntimeError) as exc:
                        self._failure("%s: %s" % (device.backend, exc))
                        if self.sequence > before:
                            return
                except (OSError, ValueError, RuntimeError, cv2.error) as exc:
                    self._failure("%s: %s" % (device.backend, exc))
                    if reader is None:
                        break
                finally:
                    if reader is not None:
                        reader.close()
                candidate_index += 1

    def _run_compat(self, device, deadline):
        reader = None
        try:
            self._backend_evidence(device, "open_attempted", True)
            reader = self.open_compat(device, self.settings)
            self._backend_evidence(device, "opened", True)
            self._validate_mode(reader.mode, self.settings.fps)
            self._stream(reader, device, None, {}, deadline)
        except (OSError, ValueError, RuntimeError, cv2.error) as exc:
            self._failure("%s/OpenCV: %s" % (device.backend, exc))
        finally:
            if reader is not None:
                reader.close()

    def _validate_mode(self, mode, fps):
        if (mode.width, mode.height) != self.settings.resolution:
            raise OSError("Camera negotiated a different resolution: %sx%s" % (mode.width, mode.height))
        if mode.fps is not None and abs(fps - mode.fps) > max(.1, fps * .002):
            raise OSError("Camera negotiated %.3f FPS for a %.3f FPS request" % (mode.fps, fps))

    def _stream(self, reader, device, advertised, controls, deadline):
        last_valid = None
        session_frames = 0
        self.deadline = min(deadline, perf_counter() + self.settings.stall_timeout) + 1
        previous_skips = 0
        try:
            while not self.halt.is_set():
                frame, source_stamp, captured, conversion = reader.read()
                with self.condition:
                    if self.halt.is_set():
                        return
                    skipped = getattr(reader, "skipped", 0)
                    self.metrics.counts["backend_slot_overwrites"] += skipped - previous_skips
                    previous_skips = skipped
                    if frame is not None:
                        evidence = self.evidence[device.backend]
                        if frame.ndim != 3 or frame.shape[2] != 3 or frame.dtype != np.uint8:
                            self.metrics.counts["invalid_format_frames"] += 1
                            raise OSError("Camera did not return a valid 8-bit BGR frame")
                        evidence["valid_bgr_frames"] = evidence.get("valid_bgr_frames", 0) + 1
                        width, height = frame.shape[1], frame.shape[0]
                        if (width, height) != self.settings.resolution:
                            self.metrics.counts["invalid_format_frames"] += 1
                            raise OSError("A camera frame did not match the negotiated BGR output dimensions")
                        evidence["requested_dimensions_observed"] = True
                        if last_valid is None:
                            self.session += 1
                            if self.session > 1:
                                self.metrics.counts["reconnections"] += 1
                            self.metrics.reset_comparison()
                            self.device, self.mode, self.controls = device, reader.mode, controls
                            self.advertised = advertised
                            self._session_started_at = captured
                            print("[CAMTRIX] %s via %s, %dx%d %s, requested %s FPS, negotiated %s FPS" %
                                  (device.name or device.identity, device.backend, width, height,
                                   reader.mode.pixel_format, self.settings.fps, reader.mode.fps), flush=True)
                        self.metrics.observe(frame, captured, source_stamp, conversion)
                        session_frames += 1
                        span = captured - self._session_started_at
                        if span >= 3 and not self.evidence[device.backend].get("initial_rate_checked"):
                            self.evidence[device.backend]["initial_rate_checked"] = True
                            goal = reader.mode.fps if self.settings.fps == "max" else self.settings.fps
                            rate = (session_frames - 1) / span
                            if goal and rate < goal * .97:
                                print("[CAMTRIX] %.1f measured camera FPS after startup, requested %s" %
                                      (rate, self.settings.fps), flush=True)
                        self.sequence += 1
                        frame.flags.writeable = False
                        self.latest = FramePacket(frame, self.sequence, captured, self.identity, self.session,
                                                  device.backend, reader.mode.pixel_format, width, height, source_stamp)
                        self.state = "streaming"
                        last_valid = perf_counter()
                        self.deadline = last_valid + self.settings.stall_timeout + 1
                        self.condition.notify_all()
                        continue
                    self.metrics.counts["empty_reads"] += 1
                now = perf_counter()
                limit = last_valid + self.settings.stall_timeout if last_valid else self.deadline - 1
                if now >= limit:
                    raise OSError("No fresh camera frames for %.1f seconds" % self.settings.stall_timeout)
                self.halt.wait(.005)
        finally:
            self.deadline = perf_counter() + 2.0

    def raise_if_terminal(self):
        with self.condition:
            if self.started and self.error is None and perf_counter() > self.deadline:
                self.error = RuntimeError("CAMTRIX driver call timed out; close DOT to release a blocked driver")
                self.state = "failed"
                self.halt.set()
                self.latest = None
                self.condition.notify_all()
            if self.error is not None:
                raise RuntimeError(str(self.error)) from self.error

    def wait_ready(self, timeout):
        deadline = perf_counter() + timeout
        with self.condition:
            while not self.session and self.error is None and not self.halt.is_set() and perf_counter() < deadline:
                self.condition.wait(min(.1, max(0, deadline - perf_counter())))
                self.raise_if_terminal()
            self.raise_if_terminal()
            if not self.session:
                raise RuntimeError("No valid CAMTRIX frame before the test deadline")

    def read_latest(self, after=0, timeout=0):
        with self.condition:
            self.condition.wait_for(lambda: self.halt.is_set() or
                                    (self.latest is not None and self.latest.sequence > after),
                                    timeout=timeout)
            packet = self.latest
            return packet if packet is not None and packet.sequence > after and not self.halt.is_set() else None

    def read_after(self, sequence, timeout):
        packet = self.read_latest(sequence, timeout)
        if packet is None:
            return False, None, sequence, None
        return True, packet.frame, packet.sequence, packet.captured_at

    def read(self):
        packet = self.read_latest()
        return (True, packet.frame) if packet is not None else (False, None)

    def accepts_timestamp(self, captured_at):
        with self.condition:
            return self.latest is not None and captured_at >= self._session_started_at

    def neotrix_frame_token(self, sequence, captured_at):
        with self.condition:
            latest = self.latest
            if latest is None or captured_at < self._session_started_at or sequence > latest.sequence:
                return None
            return latest.device_id, latest.session, sequence, captured_at

    def prepare_frame(self, frame):
        if self.settings.crop is not None:
            x, y, width, height = self.settings.crop
            frame = frame[y:y + height, x:x + width]
        # DOT owns and may modify the prepared frame. The raw mailbox remains immutable.
        return cv2.flip(frame, 1) if self.settings.mirror else frame.copy(order="C")

    def reset_metrics(self):
        with self.condition:
            self.metrics = CaptureMetrics()

    def snapshot(self):
        from dataclasses import asdict
        with self.condition:
            report = self.metrics.report()
            fps = report["fps"]
            requested = self.settings.fps
            goal = self.mode.fps if requested == "max" and self.mode else requested
            measured = fps["arrivals_per_wall_second"]
            enough = report["measurement_seconds"] >= 3 and report["counts"].get("frames", 0) >= 3
            fps["requested"] = requested
            fps["mode_advertised"] = self.advertised.fps if self.advertised else None
            fps["negotiated"] = self.mode.fps if self.mode else None
            estimated = fps["sample_distinct_estimate"]
            return dict(
                report, state=self.state,
                selected_device_id=self.identity, engine=self.settings.engine,
                device=self.device.report() if self.device else None,
                mode=asdict(self.mode) if self.mode else None,
                requested_resolution=list(self.settings.resolution),
                requested_pixel_format=self.settings.pixel_format,
                observed_rate_meets_request=(min(measured, fps["capture"]) >= goal * .97
                                             if enough and type(goal) in (int, float) and fps["capture"] else None),
                sample_distinct_rate_meets_request=(min(measured, estimated) >= goal * .97
                                                     if enough and type(goal) in (int, float)
                                                     and estimated is not None else None),
                controls=self.controls.copy(), total_frames=self.sequence,
                backend_evidence={k: v.copy() for k, v in self.evidence.items()},
                errors=self.recent_errors.copy(), error=str(self.error) if self.error is not None else None,
            )

    def stop(self):
        with self.condition:
            self.started = False
            self.halt.set()
            self.latest = None
            self.condition.notify_all()
        if self.thread is not None:
            self.thread.join(timeout=.75)
        with self.condition:
            if self.thread is not None and self.thread.is_alive():
                self.state = "driver_busy_on_shutdown"
            elif self.state != "failed":
                self.state = "stopped"
