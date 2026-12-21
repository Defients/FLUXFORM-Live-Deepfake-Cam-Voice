"""Cross-language + adversarial verification for ShmProtocol v1 (0.3.0-alpha1).

Validates the Python producer in engine/shm_transport.py against the exact wire
contract the C# consumer in src/ShmTransport.cs enforces: struct layouts, QPC
timing, slot-state protocol, checksum, provenance masks, and fallback behavior.

Usage: python tests/verify_shm_protocol.py [--json <result-path>]
Exit 0 = all checks passed; non-zero = failure (details on stdout).
"""
import argparse
import ctypes
import json
import mmap
import struct
import sys
import time
import uuid
import zlib
from pathlib import Path

ROOT = Path(__file__).resolve().parent.parent
sys.path.insert(0, str(ROOT / "engine"))
import shm_transport as shm  # noqa: E402

import numpy as np  # noqa: E402

kernel32 = ctypes.WinDLL("kernel32", use_last_error=True)
CREATE_MUTEX = kernel32.CreateMutexW
CREATE_MUTEX.argtypes = [ctypes.c_void_p, ctypes.c_int, ctypes.c_wchar_p]
CREATE_MUTEX.restype = ctypes.c_void_p

CHECKS = []
FAILED = []


def check(ok, name):
    CHECKS.append(name)
    if not ok:
        FAILED.append(name)
        print("FAIL  " + name)
    else:
        print("ok    " + name)


def provenance_accepted(prov, required, allow_passthrough=False):
    if (prov & required) == required:
        return True
    if required != shm.PROV_REPLACE_REQUIRED:
        return False
    if prov & shm.PROV_SPLIT_REFERENCE:
        return (prov & shm.PROV_SPLIT_REFERENCE_REQUIRED) == shm.PROV_SPLIT_REFERENCE_REQUIRED
    if prov & shm.PROV_MANUAL_CAMERA:
        return (prov & shm.PROV_MANUAL_CAMERA_REQUIRED) == shm.PROV_MANUAL_CAMERA_REQUIRED
    if prov & shm.PROV_CAMERA_BASE:
        camera_required = (shm.PROV_SESSION_TOKEN | shm.PROV_SEQUENCE_MONO |
                           shm.PROV_FRESH_DEADLINE | shm.PROV_CAMERA_BASE)
        return (prov & camera_required) == camera_required
    return allow_passthrough and (prov & shm.PROV_PASSTHROUGH_REQUIRED) == shm.PROV_PASSTHROUGH_REQUIRED


class Host:
    """Simulates the C# consumer: creates the named mapping + mutex and
    implements the ReadSlot validation path against raw bytes."""

    def __init__(self, width, height):
        self.payload = shm.slot_payload_bytes(width, height)
        self.map_name = "Local\\fluxform-shm-" + uuid.uuid4().hex
        self.mutex_name = "Local\\fluxform-shmlock-" + uuid.uuid4().hex
        self.mm = mmap.mmap(-1, shm.mapping_size(self.payload), tagname=self.map_name)
        self.mutex = CREATE_MUTEX(None, 0, self.mutex_name)
        assert self.mutex, "CreateMutexW failed: %d" % ctypes.get_last_error()
        states = [shm.FREE] * shm.SLOT_COUNT
        self.mm[:shm.RING_HEADER_BYTES] = shm.RING_STRUCT.pack(
            shm.RING_MAGIC, shm.PROTOCOL_VERSION, shm.SLOT_COUNT,
            shm.SLOT_HEADER_BYTES, self.payload, max(width, 1280),
            max(height, 720), shm.PIXEL_FORMAT_BGR24, *states,
            shm.qpf(), 0)
        self.max_w, self.max_h = max(width, 1280), max(height, 720)
        self.overwritten = 0
        self.invalid = 0

    def states(self):
        return struct.unpack_from("<4I", self.mm, 32)

    def set_state(self, index, state):
        struct.pack_into("<I", self.mm, 32 + 4 * index, state)

    def read_slot(self, packet, revision, generation, avatar, required_prov, allow_passthrough=False):
        """Mirror of C# ShmRing.ReadSlot. Returns bytes or None."""
        index, wseq, fseq, gen, agen, publish, capture = shm.NOTIFY_STRUCT.unpack(packet)
        if index >= shm.SLOT_COUNT:
            self.invalid += 1
            return None
        if self.states()[index] != shm.READY:
            self.overwritten += 1
            return None
        at = shm.slot_offset(self.payload, index)
        (magic, seq, rev, sgen, w, h, stride, csum, age,
         scap, sfseq, sav, prov) = shm.SLOT_STRUCT.unpack(
            self.mm[at:at + shm.SLOT_HEADER_BYTES])
        if seq != wseq or sfseq != fseq:
            self.overwritten += 1
            return None
        if (magic != shm.SLOT_MAGIC or rev != revision or sgen != generation or
                sav != avatar or scap == 0):
            self.invalid += 1
            return None
        if (w <= 0 or w > self.max_w or h <= 0 or h > self.max_h or
                stride != w * 3 or w * h * 3 > self.payload):
            self.invalid += 1
            return None
        if not provenance_accepted(prov, required_prov, allow_passthrough):
            self.invalid += 1
            return None
        self.set_state(index, shm.READING)
        data = self.mm[at + shm.SLOT_HEADER_BYTES:at + shm.SLOT_HEADER_BYTES + h * stride]
        actual = shm.checksum_rows(np.frombuffer(bytearray(data), dtype=np.uint8), stride, h)
        if actual != csum:
            self.invalid += 1
            self.set_state(index, shm.FREE)
            return None
        self.set_state(index, shm.FREE)
        return bytes(data), (w, h, stride)

    def close(self):
        self.mm.close()
        kernel32.CloseHandle(self.mutex)


class Args:
    pass


def main():
    parser = argparse.ArgumentParser()
    parser.add_argument("--json", default=None)
    parsed = parser.parse_args()

    # --- Layout checks -------------------------------------------------------
    check(shm.RING_STRUCT.size == 64, "ring header is exactly 64 bytes")
    check(shm.SLOT_STRUCT.size == 64, "slot header is exactly 64 bytes")
    check(shm.NOTIFY_STRUCT.size == 40, "kind=6 notify is exactly 40 bytes")
    check(shm.JPEG_HEADER_STRUCT.size == 40, "kind=7 header is exactly 40 bytes")
    check(shm.align64(1) == 64 and shm.align64(64) == 64 and shm.align64(65) == 128,
          "align64")
    check(shm.slot_payload_bytes(640, 480) == shm.MIN_PAYLOAD_BYTES, "slot payload floor")
    check(shm.slot_payload_bytes(3840, 2160) == shm.MAX_PAYLOAD_BYTES, "slot payload cap")
    try:
        shm.slot_payload_bytes(8192, 8192)
        check(False, "oversized capture rejected")
    except Exception:
        check(True, "oversized capture rejected")
    check(shm.mapping_size(64) == 64 + 4 * 128, "mapping size")
    check(shm.qpf() > 0, "QPC frequency readable")
    now = shm.qpc()
    cap = shm.capture_qpc(time.perf_counter(), now)
    check(0 <= (now - cap) <= shm.qpf(), "capture_qpc epoch-immune")

    # crc32 chain matches zlib.crc32 over concatenated rows
    rows = [bytes(range(24)), bytes(reversed(range(24))), b"\xAA" * 24]
    chained = shm.checksum_rows(np.frombuffer(b"".join(rows), dtype=np.uint8), 24, 3)
    check(chained == zlib.crc32(b"".join(rows)) & 0xFFFFFFFF, "checksum matches zlib.crc32")

    # --- Fallback paths ------------------------------------------------------
    a = Args(); a.protocol_version = 1; a.no_shm = False; a.shm_name = None
    check(shm.open_from_args(a)[1:] == ("jpeg", None), "protocol v1 stays jpeg")
    a = Args(); a.protocol_version = 2; a.no_shm = True; a.shm_name = "x"; a.shm_mutex = "y"
    check(shm.open_from_args(a)[1:] == ("jpeg_fallback", "disabled"), "--no-shm fallback")
    a = Args(); a.protocol_version = 2; a.no_shm = False
    a.shm_name = "Local\\fluxform-shm-nonexistent"
    a.shm_mutex = "Local\\fluxform-shmlock-nonexistent"; a.shm_slot_bytes = 64
    mode, reason = shm.open_from_args(a)[1:]
    check(mode == "jpeg_fallback" and reason in ("open_mutex_failed", "shm_open_failed"),
          "missing ring -> jpeg_fallback")

    # --- Live round-trip through a real ring ---------------------------------
    host = Host(640, 480)
    try:
        producer = shm.Producer.open(host.map_name, host.mutex_name, host.payload)
        check(producer is not None, "producer opened host ring")
        rev, gen, avatar = 5, 7, 0
        prov = shm.PROV_SYNTHETIC | shm.PROV_SEQUENCE_MONO | shm.PROV_PIXEL_CHANGED | shm.PROV_FRESH_DEADLINE

        # Happy path + BGR ordering.
        frame = np.zeros((4, 8, 3), dtype=np.uint8)
        frame[..., 0] = 10   # B
        frame[..., 1] = 20   # G
        frame[..., 2] = 30   # R
        frame[0, 0] = (11, 22, 33)
        capture = shm.qpc() - 1000
        packet = producer.publish(frame, rev, gen, 9, avatar, prov, capture, np)
        check(packet is not None and len(packet) == 40, "publish returns 40-byte notify")
        result = host.read_slot(packet, rev, gen, avatar, shm.PROV_SYNTHETIC_REQUIRED)
        check(result is not None, "consumer accepts valid slot")
        data, (w, h, stride) = result
        check(w == 8 and h == 4 and stride == 24, "consumer dims")
        check(data[0] == 11 and data[1] == 22 and data[2] == 33, "BGR byte order round-trip")
        check(host.states() == (shm.FREE,) * 4, "slot freed after read")

        # Superseded write_seq -> consumer overwrite count.
        packet = producer.publish(frame, rev, gen, 10, avatar, prov, shm.qpc(), np)
        slot, wseq, fseq, g, ag, pub, cap = shm.NOTIFY_STRUCT.unpack(packet)
        stale = shm.NOTIFY_STRUCT.pack(slot, wseq + 1, fseq, g, ag, pub, cap)
        check(host.read_slot(stale, rev, gen, avatar, shm.PROV_SYNTHETIC_REQUIRED) is None
              and host.overwritten == 1, "superseded write_seq rejected")
        host.read_slot(packet, rev, gen, avatar, shm.PROV_SYNTHETIC_REQUIRED)

        # Corrupt magic -> invalid.
        packet = producer.publish(frame, rev, gen, 11, avatar, prov, shm.qpc(), np)
        slot = shm.NOTIFY_STRUCT.unpack(packet)[0]
        struct.pack_into("<I", host.mm, shm.slot_offset(host.payload, slot), 0xDEADBEEF)
        check(host.read_slot(packet, rev, gen, avatar, shm.PROV_SYNTHETIC_REQUIRED) is None
              and host.invalid == 1, "bad magic rejected")
        host.set_state(slot, shm.FREE)

        # Missing provenance -> invalid.
        packet = producer.publish(frame, rev, gen, 12, avatar,
                                  prov & ~shm.PROV_PIXEL_CHANGED, shm.qpc(), np)
        check(host.read_slot(packet, rev, gen, avatar, shm.PROV_SYNTHETIC_REQUIRED) is None
              and host.invalid == 2, "missing provenance rejected")

        # Live-camera passthrough requires both the provenance marker and the
        # shell's explicit policy allowance; it is never a synthetic frame.
        passprov = shm.PROV_PASSTHROUGH_REQUIRED
        packet = producer.publish(frame, rev, gen, 14, avatar, passprov, shm.qpc(), np)
        check(packet is not None, "passthrough provenance publishes")
        check(host.read_slot(packet, rev, gen, avatar, shm.PROV_REPLACE_REQUIRED) is None
              and host.invalid == 3, "passthrough rejected without policy")
        result = host.read_slot(packet, rev, gen, avatar, shm.PROV_REPLACE_REQUIRED, True)
        check(result is not None, "passthrough accepted with policy")
        check(not provenance_accepted(passprov, shm.PROV_SYNTHETIC_REQUIRED, True),
              "passthrough never satisfies synthetic provenance")
        check(not provenance_accepted(passprov & ~shm.PROV_FRESH_DEADLINE,
                                      shm.PROV_REPLACE_REQUIRED, True),
              "passthrough missing freshness rejected")

        manualprov = shm.PROV_MANUAL_CAMERA_REQUIRED
        packet = producer.publish(frame, rev, gen, 15, avatar, manualprov, shm.qpc(), np)
        check(packet is not None and host.read_slot(packet, rev, gen, avatar, shm.PROV_REPLACE_REQUIRED) is not None,
              "manual camera accepted for replace-mode comparison")
        check(not provenance_accepted(manualprov & ~shm.PROV_CAMERA_BASE,
                                      shm.PROV_REPLACE_REQUIRED),
              "manual camera missing camera-base provenance rejected")
        check(not provenance_accepted(manualprov & ~shm.PROV_FRESH_DEADLINE,
                                      shm.PROV_REPLACE_REQUIRED),
              "manual camera missing freshness rejected")
        check(not provenance_accepted(manualprov, shm.PROV_SYNTHETIC_REQUIRED),
              "manual camera never satisfies synthetic provenance")

        splitprov = shm.PROV_SPLIT_REFERENCE_REQUIRED
        packet = producer.publish(frame, rev, gen, 16, avatar, splitprov, shm.qpc(), np)
        check(packet is not None and host.read_slot(packet, rev, gen, avatar, shm.PROV_REPLACE_REQUIRED) is not None,
              "split reference accepted as preview sideband")
        check(not provenance_accepted(splitprov & ~shm.PROV_CAMERA_BASE,
                                      shm.PROV_REPLACE_REQUIRED),
              "split reference missing camera-base provenance rejected")
        check(not provenance_accepted(splitprov & ~shm.PROV_FRESH_DEADLINE,
                                      shm.PROV_REPLACE_REQUIRED),
              "split reference missing freshness rejected")
        check(not provenance_accepted(splitprov, shm.PROV_SYNTHETIC_REQUIRED),
              "split reference never satisfies synthetic provenance")

        # Stale generation -> invalid.
        packet = producer.publish(frame, rev, gen + 1, 13, avatar, prov, shm.qpc(), np)
        check(host.read_slot(packet, rev, gen, avatar, shm.PROV_SYNTHETIC_REQUIRED) is None
              and host.invalid == 4, "obsolete generation rejected")

        # Slot index out of bounds -> invalid.
        check(host.read_slot(shm.NOTIFY_STRUCT.pack(9, 1, 1, gen, 0, 0, 0),
                             rev, gen, avatar, 0) is None and host.invalid == 5,
              "out-of-range slot rejected")

        # Oversized frame -> explicit capacity error (jpeg_fallback upstream).
        huge = np.zeros((3840, 2160, 3), dtype=np.uint8)
        try:
            producer.publish(huge, rev, gen, 14, avatar, prov, shm.qpc(), np)
            check(False, "oversized frame -> frame_exceeds_shm_capacity")
        except shm.TransportError as error:
            check(error.reason == "frame_exceeds_shm_capacity",
                  "oversized frame -> frame_exceeds_shm_capacity")

        # WRITING-state slot -> treated as overwritten, never torn.
        host.set_state(0, shm.WRITING)
        ghost = shm.NOTIFY_STRUCT.pack(0, 1, 99, gen, 0, 0, 0)
        check(host.read_slot(ghost, rev, gen, avatar, 0) is None, "writing slot not read")
        host.set_state(0, shm.FREE)

        producer.close()
        check(producer.mm.closed, "producer closed")
    finally:
        host.close()

    # Command parser and Bridge.offer passthrough contract (no GPU required).
    from types import SimpleNamespace
    import cv2
    import heartlink
    import portal_worker

    parser = portal_worker.Commands()
    command = parser.parse(json.dumps({"revision": 1, "kind": "soft",
        "geometry": {"jaw_width": -10}, "output_policy": "passthrough"}))
    check(command.get("output_policy") == "passthrough", "command parser accepts passthrough policy")
    try:
        parser.parse(json.dumps({"revision": 2, "kind": "soft",
            "geometry": {"jaw_width": -10}, "output_policy": "sometimes"}))
        check(False, "command parser rejects invalid output policy")
    except ValueError:
        check(True, "command parser rejects invalid output policy")
    bypass = parser.parse(json.dumps({"revision": 3, "kind": "barrier", "geometry": {},
        "camera_bypass": True}))
    check(bypass.get("camera_bypass") is True, "command parser accepts camera bypass toggle")
    try:
        parser.parse(json.dumps({"revision": 3, "kind": "barrier", "geometry": {},
            "camera_bypass": "yes"}))
        check(False, "command parser rejects non-boolean camera bypass")
    except ValueError:
        check(True, "command parser rejects non-boolean camera bypass")
    split_command = parser.parse(json.dumps({"revision": 3, "kind": "soft", "geometry": {},
        "split_compare": True}))
    check(split_command.get("split_compare") is True, "command parser accepts split comparison toggle")
    try:
        parser.parse(json.dumps({"revision": 3, "kind": "soft", "geometry": {},
            "split_compare": "yes"}))
        check(False, "command parser rejects non-boolean split comparison")
    except ValueError:
        check(True, "command parser rejects non-boolean split comparison")
    action = parser.parse(json.dumps({"revision": 3, "kind": "soft", "geometry": {},
        "blemish_action": {"op": "add", "x": .5, "y": .4}}))
    check(action.get("blemish_action") == {"op": "add", "x": .5, "y": .4},
          "command parser accepts normalized blemish action")
    try:
        parser.parse(json.dumps({"revision": 4, "kind": "soft", "geometry": {},
            "blemish_action": {"op": "add", "x": 2.0, "y": .4}}))
        check(False, "command parser rejects invalid blemish coordinate")
    except ValueError:
        check(True, "command parser rejects invalid blemish coordinate")
    queue = portal_worker.Commands()
    queue.pending.append({"revision": 1, "kind": "soft", "geometry": {"jaw_width": 1}, "blemish_action": None})
    queue.pending.append({"revision": 2, "kind": "soft", "geometry": {}, "blemish_action": {"op": "add", "x": .5, "y": .4}})
    queue.pending.append({"revision": 3, "kind": "soft", "geometry": {}, "blemish_action": {"op": "remove_nearest", "x": .5, "y": .4}})
    drained, _rejects = queue.drain()
    check([item["revision"] for item in drained] == [1, 2, 3],
          "blemish actions preserved during soft-command coalescing")

    # The insert-side coalesce must not replace a queued action with a later
    # soft revision, nor let an action replace the soft tail.
    queue = portal_worker.Commands()
    queue._enqueue({"revision": 1, "kind": "soft", "geometry": {"jaw_width": 1}, "blemish_action": None})
    queue._enqueue({"revision": 2, "kind": "soft", "geometry": {}, "blemish_action": {"op": "add", "x": .5, "y": .4}})
    queue._enqueue({"revision": 3, "kind": "soft", "geometry": {"jaw_width": 5}, "blemish_action": None})
    check([item["revision"] for item in queue.pending] == [1, 2, 3],
          "a soft revision must not replace a queued blemish action")

    # Identity-local blemish maps: two identity ids must resolve to two
    # distinct per-identity files beneath settings/blemish-targets/, the
    # unsaved look (null/absent key) keeps the legacy shared file, and nothing
    # the wire carries can escape the settings tree.
    keyed = parser.parse(json.dumps({"revision": 5, "kind": "soft", "geometry": {},
        "identity_key": "a69ca84f-d8e7-5617-ad42-9b339f0d0f3e"}))
    check(keyed.get("identity_key") == "a69ca84f-d8e7-5617-ad42-9b339f0d0f3e",
          "command parser accepts identity key")
    try:
        parser.parse(json.dumps({"revision": 6, "kind": "soft", "geometry": {}, "identity_key": 42}))
        check(False, "command parser rejects non-string identity key")
    except ValueError:
        check(True, "command parser rejects non-string identity key")
    first = heartlink.blemish_store_for_key("a69ca84f-d8e7-5617-ad42-9b339f0d0f3e")
    second = heartlink.blemish_store_for_key("79c05ba0-5c9c-5982-a156-19b4dfac82e7")
    shared = heartlink.blemish_store_for_key(None)
    check(first != second, "two identity ids resolve to two distinct blemish stores")
    check(first.name == "a69ca84f-d8e7-5617-ad42-9b339f0d0f3e.json" and first.parent.name == "blemish-targets",
          "identity store keys by identity id beneath settings/blemish-targets/")
    check(second.name == "79c05ba0-5c9c-5982-a156-19b4dfac82e7.json",
          "second identity resolves to its own store file")
    check(shared.name == "blemish-targets.json" and shared.parent.name == "settings",
          "unsaved look keeps the legacy shared blemish store")
    evil = heartlink.blemish_store_for_key("../../outside")
    check(evil.parent.name in ("blemish-targets", "settings") and ".." not in evil.name,
          "store resolution cannot escape the settings tree")
    evil2 = heartlink.blemish_store_for_key("a/../../b" + "c" * 40)
    check(".." not in evil2.name and "/" not in evil2.name and "\\" not in evil2.name,
          "sanitized identity key strips path separators")

    # The store switch itself: swapping paths drops the live engine so the next
    # lazily built one reads the new file — a missing file means no marks,
    # never the previous identity's marks — and undrained clicks die with the
    # old map.
    import cosmetrix as cosmetrix_module
    engine_instance = cosmetrix_module.CosmetrixEngine(blemish_store_path=shared)
    engine_instance._derma_actions.append({"op": "add", "x": .5, "y": .4})
    engine_instance.set_blemish_store_path(first)
    check(engine_instance.blemish_store_path == first, "store switch updates the cosmetrix store path")
    check(len(engine_instance._derma_actions) == 0, "store switch discards clicks queued for the previous map")
    check(engine_instance._derma is None, "store switch drops the live engine for lazy reconstruction")
    engine_instance.set_blemish_store_path(first)
    check(engine_instance.blemish_store_path == first, "same-path store switch is a no-op")
    queue._enqueue({"revision": 4, "kind": "soft", "geometry": {"jaw_width": 7}, "blemish_action": None})
    check([item["revision"] for item in queue.pending] == [1, 2, 4],
          "plain soft revisions still coalesce after a queued action")
    queue._enqueue({"revision": 5, "kind": "soft", "geometry": {}, "blemish_action": {"op": "clear_manual"}})
    queue._enqueue({"revision": 6, "kind": "soft", "geometry": {}, "blemish_action": {"op": "add", "x": .2, "y": .3}})
    check([item["revision"] for item in queue.pending] == [1, 2, 4, 5, 6],
          "consecutive actions queue instead of replacing each other")

    queue = portal_worker.Commands()
    queue._enqueue({"revision": 1, "kind": "soft", "geometry": {}, "split_compare": False})
    queue._enqueue({"revision": 2, "kind": "soft", "geometry": {}, "camera_bypass": True})
    check([item["revision"] for item in queue.pending] == [1, 2],
          "split comparison transition is not coalesced away by camera comparison")
    queue = portal_worker.Commands()
    queue._enqueue({"revision": 1, "kind": "soft", "geometry": {}, "split_compare": True})
    queue._enqueue({"revision": 2, "kind": "soft", "geometry": {}, "split_compare": False})
    check([item["revision"] for item in queue.pending] == [1, 2],
          "consecutive split comparison transitions remain ordered")

    args = SimpleNamespace(mode="replace", protocol_version=2, width=1280, height=720, fps=30)
    commands = SimpleNamespace(current=(1, {}), stop=None)
    bridge = heartlink.Bridge(args, commands, None, lambda *a: None, lambda *a: None, cv2, np)
    bridge.revision = 1
    bridge.qpc_frequency = shm.qpf()
    raw = np.full((8, 8, 3), 110, dtype=np.uint8)
    scope = SimpleNamespace(sequence=9, face_count=0, last_inferred=None)
    neo = SimpleNamespace(covered=True, appearance_ok=False, points=None, session=("dev", 1))
    captured = time.perf_counter()
    token = ("dev", 1, 9, captured)

    class FakeCap:
        def __init__(self, value):
            self.value = value
        def neotrix_frame_token(self, sequence, captured_at):
            return self.value if sequence == self.value[2] and captured_at == self.value[3] else None

    bridge.offer(raw, raw, token, scope, FakeCap(token), captured, 9,
                 SimpleNamespace(source_image=None), neo)
    check(bridge.pending is None and bridge.state == "Tracking lost",
          "covered frame blacks under default policy")

    bridge.output_policy = "passthrough"
    scope.sequence = 10
    captured = time.perf_counter()
    token = ("dev", 1, 10, captured)
    bridge.offer(raw, raw, token, scope, FakeCap(token), captured, 10,
                 SimpleNamespace(source_image=None), neo)
    check(bridge.pending is not None and bridge.pending[2] is raw,
          "passthrough policy queues original camera frame")
    passthrough_prov = bridge.pending[8] if bridge.pending is not None else 0
    check((passthrough_prov & shm.PROV_PASSTHROUGH_REQUIRED) == shm.PROV_PASSTHROUGH_REQUIRED,
          "passthrough provenance carries session sequence freshness and marker")
    check((passthrough_prov & (shm.PROV_FACE_DETECTED | shm.PROV_SIMSWAP_INFERRED |
                               shm.PROV_COMPOSITED | shm.PROV_PIXEL_CHANGED)) == 0,
          "passthrough provenance does not claim transformation")

    cosmetic_calls = []
    def count_cosmetic(frame, points, tracking_valid=True):
        cosmetic_calls.append(1)
        return frame
    bridge.cosmetrix.apply = count_cosmetic
    bridge.manual_camera_bypass = True
    bridge.output_policy = "strict"
    manual_source = np.full((8, 8, 3), 133, dtype=np.uint8)
    manual_frame = manual_source.copy()
    scope.sequence = 13
    captured = time.perf_counter()
    token = ("dev", 1, 13, captured)
    bridge.offer(manual_source, manual_frame, token, scope, FakeCap(token), captured, 13,
                 SimpleNamespace(source_image=None), neo)
    check(bridge.pending is not None and int(bridge.pending[2][0, 0, 0]) == 133,
          "manual comparison queues the unmodified camera frame")
    check(not cosmetic_calls, "manual comparison skips cosmetic rendering")
    manual_prov = bridge.pending[8] if bridge.pending is not None else 0
    check((manual_prov & shm.PROV_MANUAL_CAMERA_REQUIRED) == shm.PROV_MANUAL_CAMERA_REQUIRED,
          "manual comparison carries camera provenance freshness and marker")
    check((manual_prov & (shm.PROV_FACE_DETECTED | shm.PROV_SIMSWAP_INFERRED |
                          shm.PROV_COMPOSITED | shm.PROV_PIXEL_CHANGED |
                          shm.PROV_TRACKING_PASSTHROUGH)) == 0,
          "manual comparison does not claim transformation or tracking passthrough")
    bridge.manual_camera_bypass = False
    bridge.output_policy = "passthrough"

    bridge.state = "Live"
    live_generation = bridge.generation
    stale_captured = time.perf_counter() - heartlink.MAX_AGE - .05
    stale_token = ("dev", 1, 11, stale_captured)
    scope.sequence = 11
    sequence_before_stale = bridge.pending[6] if bridge.pending is not None else None
    bridge.offer(raw, raw, stale_token, scope, FakeCap(stale_token), stale_captured, 11,
                 SimpleNamespace(source_image=None), neo)
    check(bridge.pending is not None and bridge.pending[6] == sequence_before_stale and
          bridge.state == "Live" and bridge.generation == live_generation,
          "expired candidate drops without blacking still-fresh live output")

    # A verification failure after an in-place cosmetic mutation must still
    # publish the pre-cosmetic camera copy, never the mutated frame object.
    mutable = np.full((8, 8, 3), 110, dtype=np.uint8)
    def mutate_in_place(frame, points, tracking_valid=True):
        frame[:] = 0
        return frame
    bridge.cosmetrix.apply = mutate_in_place
    scope.sequence = 12
    scope.face_count = 0
    neo.covered = False
    captured = time.perf_counter()
    token = ("dev", 1, 12, captured)
    bridge.offer(mutable, mutable, token, scope, FakeCap(token), captured, 12,
                 SimpleNamespace(source_image=None), neo)
    check(bridge.pending is not None and bridge.pending[2] is not mutable and
          int(bridge.pending[2][0, 0, 0]) == 110 and int(mutable[0, 0, 0]) == 0,
          "passthrough preserves pre-cosmetic raw camera frame")

    # Generation III/IV exact frame-equality helper contracts.  The helper is
    # intentionally exact: sparse probes may only prove inequality; equality
    # still requires a complete comparison.
    equal_a = np.full((64, 64, 3), 90, dtype=np.uint8)
    equal_b = equal_a.copy()
    check(heartlink.frames_equal_exact(np, equal_a, equal_b),
          "helper accepts identical byte-valued frames")
    check(not heartlink.frames_equal_exact(np, equal_a, equal_b[:32]),
          "helper rejects different frame shapes")
    off_grid = equal_a.copy(); off_grid[1, 1, 0] ^= 1
    on_grid = equal_a.copy(); on_grid[32, 32, 0] ^= 1
    boundary = equal_a.copy(); boundary[0, -1, 2] ^= 1
    check(not heartlink.frames_equal_exact(np, equal_a, off_grid),
          "helper rejects single off-grid difference")
    check(not heartlink.frames_equal_exact(np, equal_a, on_grid),
          "helper rejects single on-grid difference")
    check(not heartlink.frames_equal_exact(np, equal_a, boundary),
          "helper rejects boundary difference")
    base = np.full((128, 128, 3), 91, dtype=np.uint8)
    view_a = base[::2, ::2]
    view_b = base[::2, ::2].copy()
    check(heartlink.frames_equal_exact(np, view_a, view_b),
          "helper accepts noncontiguous equal views")
    view_b[1, 1, 0] ^= 1
    check(not heartlink.frames_equal_exact(np, view_a, view_b),
          "helper rejects noncontiguous unequal views")
    shared = np.full((64, 64, 3), 92, dtype=np.uint8)
    check(heartlink.frames_equal_exact(np, shared[1:, 1:], shared[1:, 1:]),
          "helper accepts shared-memory equal views")

    def fresh_bridge():
        b = heartlink.Bridge(args, commands, None, lambda *a: None, lambda *a: None, cv2, np)
        b.revision = 1
        b.qpc_frequency = shm.qpf()
        b.avatar_generation = 1
        b.cosmetrix.apply = lambda frame, points, tracking_valid=True: frame
        return b

    from verify_cosmetrix import fixture_landmarks
    for mode in ("live", "compare", "camera", "wrong_generation", "disabled"):
        b = fresh_bridge()
        b.set_lighting({"hybratrix_face_harmony": 80, "hybratrix_natural_detail": 40,
                        "hybratrix_lighting_enabled": mode != "disabled"})
        b.lighting_compare = mode == "compare"
        b.cosmetrix.camera_route_active = mode == "camera"
        b.split_compare_enabled = True
        b.prov_simswap_seq = b.prov_composite_seq = 26
        b.prov_simswap_avatar_gen = 2 if mode == "wrong_generation" else 1
        raw_skin = np.full((720, 1280, 3), 140, dtype=np.uint8)
        swap = np.full_like(raw_skin, 120)
        neo = SimpleNamespace(covered=False, appearance_ok=True, points=fixture_landmarks(), session=("dev", 1))
        capture = time.perf_counter()
        stamp = ("dev", 1, 26, capture)
        b.offer(raw_skin, swap, stamp, SimpleNamespace(sequence=26, face_count=1, last_inferred=26),
                FakeCap(stamp), capture, 26, SimpleNamespace(source_image=object()), neo)
        check(b.pending is not None and (int(b.pending[2][390, 575, 0]) > 120 if mode == "live"
              else np.all(b.pending[2] == 120)) and np.all(b.pending[10] == 140),
              "adaptive skin respects verified output and preserves split reference: " + mode)

    def transformed_case(seq, mutate=None, camera_route=False, split=False):
        b = fresh_bridge()
        b.split_compare_enabled = split
        raw = np.full((64, 64, 3), 110, dtype=np.uint8)
        frame = raw.copy()
        if mutate:
            mutate(frame)
        captured = time.perf_counter()
        token = ("dev", 1, seq, captured)
        sc = SimpleNamespace(sequence=seq, face_count=1, last_inferred=seq)
        neox = SimpleNamespace(covered=False, appearance_ok=True, points=None, session=("dev", 1))
        b.prov_simswap_seq = seq
        b.prov_composite_seq = seq
        b.prov_simswap_avatar_gen = 1
        b.cosmetrix.camera_route_active = camera_route
        optx = SimpleNamespace(source_image=object())
        b.offer(raw, frame, token, sc, FakeCap(token), captured, seq, optx, neox)
        return b

    hit = transformed_case(30, lambda f: f.__setitem__((32, 32, 0), 111))
    hit_prov = hit.pending[8] if hit.pending is not None else 0
    check(hit.pending is not None and (hit_prov & shm.PROV_PIXEL_CHANGED),
          "offer accepts verified on-grid transformed output")
    hit = transformed_case(31, lambda f: f.__setitem__((1, 1, 0), 111))
    hit_prov = hit.pending[8] if hit.pending is not None else 0
    check(hit.pending is not None and (hit_prov & shm.PROV_PIXEL_CHANGED),
          "offer accepts verified off-grid transformed output")
    hit = transformed_case(32, lambda f: f.__setitem__((0, -1, 2), 111))
    check(hit.pending is not None and (hit.pending[8] & shm.PROV_PIXEL_CHANGED),
          "offer accepts verified boundary-different output")

    split = transformed_case(41, lambda f: f.__setitem__((32, 32, 0), 111), split=True)
    check(split.pending is not None and len(split.pending) == 12 and split.pending[10] is not None,
          "split comparison queues a same-capture reference")
    if split.pending is not None and split.pending[10] is not None:
        check(split.pending[10] is not split.pending[2] and int(split.pending[10][32, 32, 0]) == 110,
              "split reference is an independent unmodified input copy")
        split_ref_prov = split.pending[11]
        check((split_ref_prov & shm.PROV_SPLIT_REFERENCE_REQUIRED) == shm.PROV_SPLIT_REFERENCE_REQUIRED,
              "split reference carries camera provenance freshness and marker")
        check((split_ref_prov & (shm.PROV_FACE_DETECTED | shm.PROV_SIMSWAP_INFERRED |
                                 shm.PROV_COMPOSITED | shm.PROV_PIXEL_CHANGED |
                                 shm.PROV_TRACKING_PASSTHROUGH | shm.PROV_MANUAL_CAMERA)) == 0,
              "split reference does not claim transformation or output-camera modes")

    unchanged = transformed_case(33)
    check(unchanged.pending is None and unchanged.state == "No verified face replacement",
          "offer rejects byte-identical unverified output")

    # Multi-face refusal naming: a frame processed with two swapped faces is
    # unverified (face_count != 1) but must name the actionable cause.  The
    # byte-different mutation guarantees face_count is the only failing gate.
    multi = fresh_bridge()
    raw_multi = np.full((64, 64, 3), 110, dtype=np.uint8)
    frame_multi = raw_multi.copy()
    frame_multi[32, 32, 0] = 111
    captured_multi = time.perf_counter()
    token_multi = ("dev", 1, 50, captured_multi)
    sc_multi = SimpleNamespace(sequence=50, face_count=2, last_inferred=50)
    neo_multi = SimpleNamespace(covered=False, appearance_ok=True, points=None, session=("dev", 1))
    multi.prov_simswap_seq = 50
    multi.prov_composite_seq = 50
    multi.prov_simswap_avatar_gen = 1
    multi.offer(raw_multi, frame_multi, token_multi, sc_multi, FakeCap(token_multi),
                captured_multi, 50, SimpleNamespace(source_image=object()), neo_multi)
    check(multi.pending is None and multi.state == "Multiple faces in frame",
          "multi-face frames are refused with the multiple-faces state, not the generic unverified state")

    # A single unverified face keeps the generic refusal: the granular string
    # is reserved for the provable multi-face case only.
    single = transformed_case(51)
    check(single.pending is None and single.state == "No verified face replacement",
          "single-face unverified frames keep the generic refusal state")

    adaptive = fresh_bridge()
    adaptive.output_policy = "adaptive"

    def adaptive_offer(seq, detected, face_count=0, mutate=False):
        raw = np.full((64, 64, 3), 110, dtype=np.uint8)
        frame = raw.copy()
        if mutate:
            frame[32, 32, 0] = 111
        captured = time.perf_counter()
        token = ("dev", 1, seq, captured)
        sc = SimpleNamespace(sequence=seq, face_count=face_count,
                             last_inferred=seq if face_count == 1 else None)
        neox = SimpleNamespace(covered=False, appearance_ok=True, points=None, session=("dev", 1))
        adaptive.prov_simswap_seq = seq if face_count == 1 else -1
        adaptive.prov_composite_seq = seq if face_count == 1 else -1
        adaptive.prov_simswap_avatar_gen = 1
        optx = SimpleNamespace(source_image=object(), _detect_faces=detected)
        adaptive.offer(raw, frame, token, sc, FakeCap(token), captured, seq, optx, neox)
        return raw

    adaptive_offer(60, 0, face_count=0)
    check(adaptive.pending is None and not adaptive.adaptive_proven and
          adaptive.state == "No verified face replacement",
          "adaptive zero-face frame is refused before detector pipeline proof")

    adaptive_offer(61, 1, face_count=1, mutate=True)
    check(adaptive.pending is not None and adaptive.adaptive_proven,
          "adaptive verified transformation proves detector pipeline")
    adaptive.pending = None
    adaptive.state = "Live"

    adaptive_offer(62, 1, face_count=1)
    check(adaptive.pending is None and adaptive.state == "No verified face replacement",
          "adaptive face-present unverified frame never passes camera through")

    adaptive_offer(63, -1, face_count=0)
    check(adaptive.pending is None and adaptive.state == "No verified face replacement",
          "adaptive unknown detector outcome never passes camera through")

    zero_raw = adaptive_offer(64, 0, face_count=0)
    adaptive_prov = adaptive.pending[8] if adaptive.pending is not None else 0
    check(adaptive.pending is not None and adaptive.pending[2] is zero_raw,
          "adaptive proven zero-face frame passes the original camera frame")
    check((adaptive_prov & shm.PROV_PASSTHROUGH_REQUIRED) == shm.PROV_PASSTHROUGH_REQUIRED,
          "adaptive zero-face passthrough carries required freshness provenance")
    check((adaptive_prov & (shm.PROV_FACE_DETECTED | shm.PROV_SIMSWAP_INFERRED |
                            shm.PROV_COMPOSITED | shm.PROV_PIXEL_CHANGED)) == 0,
          "adaptive zero-face passthrough does not claim transformation")

    shared_frame = transformed_case(34)
    # Reuse the same bridge to prove a prior positive equality result is not
    # cached across frames: a later byte-identical candidate must still fail.
    raw2 = np.full((64, 64, 3), 110, dtype=np.uint8)
    captured2 = time.perf_counter()
    token2 = ("dev", 1, 35, captured2)
    sc2 = SimpleNamespace(sequence=35, face_count=1, last_inferred=35)
    neo2 = SimpleNamespace(covered=False, appearance_ok=True, points=None, session=("dev", 1))
    shared_frame.prov_simswap_seq = 35
    shared_frame.prov_composite_seq = 35
    shared_frame.offer(raw2, raw2.copy(), token2, sc2, FakeCap(token2), captured2, 35,
                       SimpleNamespace(source_image=object()), neo2)
    check(shared_frame.pending is None and shared_frame.state == "No verified face replacement",
          "offer does not reuse stale positive equality across frames")

    camera = transformed_case(36, camera_route=True)
    camera_prov = camera.pending[8] if camera.pending is not None else 0
    check(camera.pending is not None and (camera_prov & shm.PROV_CAMERA_BASE) and
          not (camera_prov & shm.PROV_PIXEL_CHANGED),
          "camera-only routing publishes camera base without claiming pixel transformation")

    wrong_identity = transformed_case(37, lambda f: f.__setitem__((32, 32, 0), 111))
    # The output differs, but its inference evidence belongs to another avatar
    # generation; provenance must not claim SimSwap inference for this identity.
    seq = 38
    b = fresh_bridge()
    raw = np.full((64, 64, 3), 110, dtype=np.uint8)
    frame = raw.copy(); frame[32, 32, 0] = 111
    captured = time.perf_counter(); token = ("dev", 1, seq, captured)
    sc = SimpleNamespace(sequence=seq, face_count=1, last_inferred=seq)
    neox = SimpleNamespace(covered=False, appearance_ok=True, points=None, session=("dev", 1))
    b.prov_simswap_seq = seq
    b.prov_composite_seq = seq
    b.prov_simswap_avatar_gen = 999
    b.offer(raw, frame, token, sc, FakeCap(token), captured, seq,
            SimpleNamespace(source_image=object()), neox)
    wrong_prov = b.pending[8] if b.pending is not None else 0
    check(b.pending is not None and not (wrong_prov & shm.PROV_SIMSWAP_INFERRED),
          "wrong identity generation does not claim SimSwap provenance")

    failed_avatar = transformed_case(39, lambda f: f.__setitem__((32, 32, 0), 111))
    failed_avatar.avatar_failed = True
    seq = 40
    raw = np.full((64, 64, 3), 110, dtype=np.uint8)
    frame = raw.copy(); frame[32, 32, 0] = 111
    captured = time.perf_counter(); token = ("dev", 1, seq, captured)
    sc = SimpleNamespace(sequence=seq, face_count=1, last_inferred=seq)
    neox = SimpleNamespace(covered=False, appearance_ok=True, points=None, session=("dev", 1))
    failed_avatar.prov_simswap_seq = seq
    failed_avatar.prov_composite_seq = seq
    failed_avatar.offer(raw, frame, token, sc, FakeCap(token), captured, seq,
                        SimpleNamespace(source_image=object()), neox)
    check(failed_avatar.pending is None and failed_avatar.state == "Avatar switch failed — output black",
          "avatar switch failure remains fail-closed")

    # JPEG fallback must preserve the same reference-before-output ordering as
    # the SHM sideband.  The GUI pairs packets by the shared capture QPC, so
    # both packets carry one sequence and only the reference bears the split
    # provenance marker.
    sent_packets = []
    encode_bridge = heartlink.Bridge(args, commands, None, lambda *a: sent_packets.append(a),
                                     lambda *a: None, cv2, np)
    encode_bridge.revision = 1
    encode_bridge.generation = 1
    encode_bridge.avatar_generation = 1
    encode_bridge.qpc_frequency = shm.qpf()
    encode_bridge.state = "Live"
    encode_out = np.full((8, 8, 3), 120, dtype=np.uint8)
    encode_ref = np.full((8, 8, 3), 110, dtype=np.uint8)
    encode_captured = time.perf_counter()
    encode_capture_tick = shm.qpc()
    encode_token = ("dev", 1, 77, encode_captured)
    encode_cap = FakeCap(encode_token)
    encode_commands = SimpleNamespace(current=(1, {}), stop=None)
    encode_bridge.commands = encode_commands
    encode_bridge.pending = (1, 1, encode_out, encode_captured, encode_cap, encode_token, 77,
                             time.perf_counter(), shm.PROV_REPLACE_REQUIRED, encode_capture_tick,
                             encode_ref, shm.PROV_SPLIT_REFERENCE_REQUIRED)

    original_send = encode_bridge.send
    def close_after_output(*packet):
        original_send(*packet)
        if len(sent_packets) == 2:
            encode_bridge.closed = True
    encode_bridge.send = close_after_output
    encode_bridge.encode()
    check(len(sent_packets) == 2 and sent_packets[0][0] == 7 and sent_packets[1][0] == 7,
          "jpeg fallback sends split reference before transformed output")
    if len(sent_packets) == 2:
        ref_head = shm.JPEG_HEADER_STRUCT.unpack(sent_packets[0][2][:shm.JPEG_HEADER_STRUCT.size])
        out_head = shm.JPEG_HEADER_STRUCT.unpack(sent_packets[1][2][:shm.JPEG_HEADER_STRUCT.size])
        check(ref_head[0] == out_head[0] == 77 and ref_head[4] == out_head[4] == encode_capture_tick,
              "jpeg split packets share sequence and capture timing")
        check((ref_head[5] & shm.PROV_SPLIT_REFERENCE) and not (out_head[5] & shm.PROV_SPLIT_REFERENCE),
              "jpeg split marker appears only on the reference packet")
        check(not (ref_head[5] & (shm.PROV_FACE_DETECTED | shm.PROV_SIMSWAP_INFERRED |
                                  shm.PROV_COMPOSITED | shm.PROV_PIXEL_CHANGED)),
              "jpeg reference packet does not claim transformation")

    ok = not FAILED
    result = {"result": "passed" if ok else "failed", "checks": CHECKS, "failed": FAILED}
    if parsed.json:
        Path(parsed.json).write_text(json.dumps(result, indent=2))
    print(json.dumps({"result": result["result"], "passed": len(CHECKS) - len(FAILED),
                      "failed": len(FAILED)}))
    sys.exit(0 if ok else 1)


if __name__ == "__main__":
    main()
