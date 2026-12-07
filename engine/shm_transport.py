"""ShmProtocol v1 - bounded shared-memory BGR24 frame transport (producer side).

Layout (little-endian):
  Ring header, 64 bytes at offset 0:            <IIIIIIIIIIIIqq
  Slot header, 64 bytes at each slot offset:    <IIiiIIIIdqqII
  kind=6 notification payload, 40 bytes:        <IIqIIqq
  kind=7 JPEG fallback header, 40 bytes:        <qIIqqII

The named mutex is only held while slot-state words are inspected or updated.
Pixels are copied while holding no lock, so a stalled consumer can never block
inference.
"""
import ctypes
from ctypes import wintypes
import mmap
import struct
import time
import zlib

RING_MAGIC = 0x46585348            # "FXSH"
SLOT_MAGIC = 0x58554C46            # "FLUX"
PROTOCOL_VERSION = 1
SLOT_COUNT = 4
RING_HEADER_BYTES = 64
SLOT_HEADER_BYTES = 64
PIXEL_FORMAT_BGR24 = 1
MIN_PAYLOAD_BYTES = 1280 * 720 * 3
MAX_PAYLOAD_BYTES = 3840 * 2160 * 3

RING_STRUCT = struct.Struct("<IIIIIIIIIIIIqq")
SLOT_STRUCT = struct.Struct("<IIiiIIIIdqqII")
NOTIFY_STRUCT = struct.Struct("<IIqIIqq")        # kind=6 payload
JPEG_HEADER_STRUCT = struct.Struct("<qIIqqII")   # kind=7 header

FREE, WRITING, READY, READING = 0, 1, 2, 3

PROV_SESSION_TOKEN = 0x01
PROV_SEQUENCE_MONO = 0x02
PROV_FACE_DETECTED = 0x04
PROV_SIMSWAP_INFERRED = 0x08
PROV_COMPOSITED = 0x10
PROV_PIXEL_CHANGED = 0x20
PROV_FRESH_DEADLINE = 0x40
PROV_SYNTHETIC = 0x80
PROV_COSMETRIX_RENDERED = 0x100
PROV_CAMERA_BASE = 0x200
PROV_TRACKING_PASSTHROUGH = 0x400
PROV_MANUAL_CAMERA = 0x800
PROV_SPLIT_REFERENCE = 0x1000
PROV_REPLACE_REQUIRED = 0x7F
PROV_SYNTHETIC_REQUIRED = 0xE2
PROV_PASSTHROUGH_REQUIRED = (PROV_SESSION_TOKEN | PROV_SEQUENCE_MONO |
                             PROV_FRESH_DEADLINE | PROV_TRACKING_PASSTHROUGH)
PROV_MANUAL_CAMERA_REQUIRED = (PROV_SESSION_TOKEN | PROV_SEQUENCE_MONO |
                               PROV_FRESH_DEADLINE | PROV_CAMERA_BASE | PROV_MANUAL_CAMERA)
PROV_SPLIT_REFERENCE_REQUIRED = (PROV_SESSION_TOKEN | PROV_SEQUENCE_MONO |
                                 PROV_FRESH_DEADLINE | PROV_CAMERA_BASE | PROV_SPLIT_REFERENCE)

WAIT_OBJECT_0 = 0
WAIT_ABANDONED = 0x00000080
WAIT_TIMEOUT = 0x00000102
SYNCHRONIZE = 0x00100000
MUTEX_MODIFY_STATE = 0x00000001

_kernel = None


def _kernel32():
    global _kernel
    if _kernel is None:
        k = ctypes.WinDLL("kernel32", use_last_error=True)
        k.QueryPerformanceCounter.argtypes = (ctypes.POINTER(wintypes.LARGE_INTEGER),)
        k.QueryPerformanceCounter.restype = wintypes.BOOL
        k.QueryPerformanceFrequency.argtypes = (ctypes.POINTER(wintypes.LARGE_INTEGER),)
        k.QueryPerformanceFrequency.restype = wintypes.BOOL
        k.OpenMutexW.argtypes = (wintypes.DWORD, wintypes.BOOL, wintypes.LPCWSTR)
        k.OpenMutexW.restype = wintypes.HANDLE
        k.WaitForSingleObject.argtypes = (wintypes.HANDLE, wintypes.DWORD)
        k.WaitForSingleObject.restype = wintypes.DWORD
        k.ReleaseMutex.argtypes = (wintypes.HANDLE,)
        k.ReleaseMutex.restype = wintypes.BOOL
        k.CloseHandle.argtypes = (wintypes.HANDLE,)
        k.CloseHandle.restype = wintypes.BOOL
        _kernel = k
    return _kernel


def qpc():
    value = wintypes.LARGE_INTEGER()
    _kernel32().QueryPerformanceCounter(ctypes.byref(value))
    return value.value


def qpf():
    value = wintypes.LARGE_INTEGER()
    _kernel32().QueryPerformanceFrequency(ctypes.byref(value))
    return value.value


def capture_qpc(captured_perf, now_qpc=None, frequency=None):
    """QPC tick at frame capture; immune to any perf_counter epoch offset."""
    if now_qpc is None:
        now_qpc = qpc()
    if frequency is None:
        frequency = qpf()
    return now_qpc - int(round(max(0.0, time.perf_counter() - captured_perf) * frequency))


def align64(value):
    return (int(value) + 63) & ~63


def slot_payload_bytes(width, height):
    needed = max(int(width) * int(height) * 3, MIN_PAYLOAD_BYTES)
    if needed > MAX_PAYLOAD_BYTES:
        raise ValueError("Requested capture mode exceeds the shared-memory capacity.")
    return align64(needed)


def mapping_size(payload_bytes):
    return RING_HEADER_BYTES + SLOT_COUNT * (SLOT_HEADER_BYTES + int(payload_bytes))


def slot_offset(payload_bytes, index):
    return RING_HEADER_BYTES + index * (SLOT_HEADER_BYTES + payload_bytes)


def checksum_rows(view, stride, height):
    """Diagnostic CRC32 over the first, middle and last payload rows."""
    middle = height // 2
    crc = zlib.crc32(view[0:stride])
    crc = zlib.crc32(view[middle * stride:(middle + 1) * stride], crc)
    return zlib.crc32(view[(height - 1) * stride:height * stride], crc)


class TransportError(RuntimeError):
    """SHM open/handshake failure; carries the telemetry fallback reason."""

    def __init__(self, reason, detail=""):
        super().__init__(reason + (" - " + detail if detail else ""))
        self.reason = reason


def open_from_args(args):
    """Return (producer, mode, fallback_reason) for the parsed worker arguments.

    mode is "shm" when the ring opened, "jpeg" for protocol v1, or
    "jpeg_fallback" for v2 sessions that must stay on the hardened JPEG path.
    """
    if getattr(args, "protocol_version", 1) < 2:
        return None, "jpeg", None
    if getattr(args, "no_shm", False) or not getattr(args, "shm_name", None):
        return None, "jpeg_fallback", "disabled"
    try:
        producer = Producer.open(args.shm_name, args.shm_mutex, args.shm_slot_bytes)
        return producer, "shm", None
    except TransportError as error:
        return None, "jpeg_fallback", error.reason
    except OSError as error:
        return None, "jpeg_fallback", "shm_open_failed"


class Producer:
    """Latest-frame-wins publisher for one session-scoped ShmProtocol ring."""

    MUTEX_WAIT_MS = 20

    def __init__(self, mm, mutex, payload_bytes, frequency):
        self.mm = mm
        self.mutex = mutex
        self.payload_bytes = payload_bytes
        self.frequency = frequency
        self.write_seq = 0
        self.dead = False
        self.drops = 0
        self.abandoned = 0
        self.last_write_ms = 0.0
        self.last_reason = None

    @classmethod
    def open(cls, map_name, mutex_name, expected_payload_bytes):
        k = _kernel32()
        mutex = k.OpenMutexW(SYNCHRONIZE | MUTEX_MODIFY_STATE, False, mutex_name)
        if not mutex:
            raise TransportError("open_mutex_failed", "error=%d" % ctypes.get_last_error())
        try:
            mm = mmap.mmap(-1, mapping_size(expected_payload_bytes), tagname=map_name,
                           access=mmap.ACCESS_WRITE)
        except OSError as error:
            k.CloseHandle(mutex)
            raise TransportError("mmap_failed", str(error))
        try:
            (magic, version, slots, header_bytes, payload, _max_w, _max_h, pixel_format,
             s0, s1, s2, s3, frequency, _latest) = RING_STRUCT.unpack(mm[:RING_HEADER_BYTES])
            if (magic != RING_MAGIC or version != PROTOCOL_VERSION or slots != SLOT_COUNT or
                    header_bytes != SLOT_HEADER_BYTES or payload != expected_payload_bytes or
                    pixel_format != PIXEL_FORMAT_BGR24):
                raise TransportError("ring_invalid")
            if (s0, s1, s2, s3) != (FREE, FREE, FREE, FREE):
                raise TransportError("ring_invalid")
            if frequency != qpf():
                raise TransportError("qpc_frequency_mismatch")
        except Exception:
            mm.close()
            k.CloseHandle(mutex)
            raise
        return cls(mm, mutex, expected_payload_bytes, frequency)

    def close(self):
        try:
            self.mm.close()
        except Exception:
            pass
        if self.mutex:
            _kernel32().CloseHandle(self.mutex)
            self.mutex = None

    def _acquire(self, wait_ms):
        result = _kernel32().WaitForSingleObject(self.mutex, wait_ms)
        if result == WAIT_ABANDONED:
            # WAIT_ABANDONED still grants ownership; release it and report a drop
            # rather than wedging the ring or blocking inference.
            self.abandoned += 1
            _kernel32().ReleaseMutex(self.mutex)
            return False
        return result == WAIT_OBJECT_0

    def _states(self):
        return struct.unpack_from("<4I", self.mm, 32)

    def _set_state(self, index, state):
        struct.pack_into("<I", self.mm, 32 + 4 * index, state)

    def _bump_latest(self):
        latest = struct.unpack_from("<q", self.mm, 56)[0]
        struct.pack_into("<q", self.mm, 56, latest + 1)

    def _claim(self):
        if not self._acquire(self.MUTEX_WAIT_MS):
            return None
        try:
            states = self._states()
            choice = None
            for index, state in enumerate(states):
                if state == FREE:
                    choice = index
                    break
            if choice is None:
                oldest = None
                for index, state in enumerate(states):
                    if state != READY:
                        continue
                    seq = struct.unpack_from("<I", self.mm, slot_offset(self.payload_bytes, index) + 4)[0]
                    if oldest is None or seq < oldest[1]:
                        oldest = (index, seq)
                if oldest is not None:
                    choice = oldest[0]
            if choice is None:
                return None
            self._set_state(choice, WRITING)
            return choice
        finally:
            _kernel32().ReleaseMutex(self.mutex)

    def _mark_ready(self, index):
        if not self._acquire(self.MUTEX_WAIT_MS):
            self.dead = True
            return False
        try:
            self._set_state(index, READY)
            self._bump_latest()
            return True
        finally:
            _kernel32().ReleaseMutex(self.mutex)

    def publish(self, bgr, revision, generation, frame_sequence, avatar_generation,
                provenance, capture_tick, np):
        """Publish one contiguous BGR24 frame. Returns the 40-byte kind=6 payload,
        None for a transient drop, or raises TransportError for capacity loss."""
        height, width = bgr.shape[:2]
        nbytes = height * width * 3
        if nbytes > self.payload_bytes:
            raise TransportError("frame_exceeds_shm_capacity")
        if self.dead:
            self.drops += 1
            self.last_reason = "shm_dead"
            return None
        slot = self._claim()
        if slot is None:
            self.drops += 1
            self.last_reason = "shm_busy"
            return None
        started = time.perf_counter()
        offset = slot_offset(self.payload_bytes, slot)
        payload_at = offset + SLOT_HEADER_BYTES
        view = np.frombuffer(self.mm, dtype=np.uint8, count=nbytes, offset=payload_at)
        view[:] = bgr.reshape(nbytes)
        checksum = checksum_rows(view, width * 3, height)
        self.write_seq = (self.write_seq + 1) & 0xFFFFFFFF or 1
        now = qpc()
        age_ms = (now - capture_tick) * 1000.0 / self.frequency
        self.mm[offset:offset + SLOT_HEADER_BYTES] = SLOT_STRUCT.pack(
            SLOT_MAGIC, self.write_seq, revision, generation, width, height, width * 3,
            checksum, age_ms, capture_tick, frame_sequence, avatar_generation, provenance)
        publish_tick = qpc()
        self.last_write_ms = (time.perf_counter() - started) * 1000.0
        if not self._mark_ready(slot):
            self.drops += 1
            self.last_reason = "shm_dead"
            return None
        return NOTIFY_STRUCT.pack(slot, self.write_seq, frame_sequence, generation,
                                  avatar_generation, publish_tick, capture_tick)
