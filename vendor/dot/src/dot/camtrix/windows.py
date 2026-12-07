"""Windows camera identities and native Media Foundation capture (64-bit Win32 COM)."""

import ctypes as C
import os
from contextlib import ExitStack, contextmanager
from threading import Condition, Lock
from time import perf_counter
from uuid import UUID

import cv2
import numpy as np

from .devices import Device, Mode

P = C.c_void_p
U32 = C.c_uint32
U64 = C.c_uint64
HR = C.c_long
VIDEO = 0xFFFFFFFC  # MF_SOURCE_READER_FIRST_VIDEO_STREAM
ALL = 0xFFFFFFFE  # MF_SOURCE_READER_ALL_STREAMS
NO_MORE_TYPES = 0xC00D36B9


class GUID(C.Structure):
    _fields_ = [("bytes", C.c_ubyte * 16)]


def guid(value):
    return GUID.from_buffer_copy(UUID(value).bytes_le)


def ref(value):
    return C.byref(value)


def check(hr, operation):
    if hr < 0:
        raise OSError("%s failed (HRESULT 0x%08X)" % (operation, hr & 0xFFFFFFFF))
    return hr


def vcall(ptr, slot, *signature, result=HR):
    vtable = C.cast(ptr, C.POINTER(C.POINTER(P))).contents
    return C.WINFUNCTYPE(result, P, *signature)(vtable[slot])


def call(ptr, slot, signature, *args):
    return vcall(ptr, slot, *signature)(ptr, *args)


def release(ptr):
    if ptr:
        vcall(ptr, 2, result=U32)(ptr)


class ComCallback:
    """Keep the ctypes callable table alive while its native owner is active."""

    def __init__(self, iid, methods):
        self.iids = (bytes(guid("00000000-0000-0000-c000-000000000046").bytes), bytes(guid(iid).bytes))
        self.ref_lock = Lock()
        self.references = 1
        self.functions = (
            C.WINFUNCTYPE(HR, P, C.POINTER(GUID), C.POINTER(P))(self._query),
            C.WINFUNCTYPE(U32, P)(self._add_ref),
            C.WINFUNCTYPE(U32, P)(self._release),
        ) + tuple(C.WINFUNCTYPE(HR, P, *args)(function) for args, function in methods)
        self.vtable = (P * len(self.functions))(*(C.cast(function, P) for function in self.functions))
        self.interface = C.cast(C.pointer(C.cast(self.vtable, P)), P)

    def _query(self, this, iid, out):
        if not out or not iid:
            return -2147467261  # E_POINTER
        if bytes(iid.contents.bytes) in self.iids:
            out[0] = this
            self._add_ref(this)
            return 0
        out[0] = None
        return -2147467262  # E_NOINTERFACE

    def _add_ref(self, _):
        with self.ref_lock:
            self.references += 1
            return self.references

    def _release(self, _):
        with self.ref_lock:
            self.references -= 1
            return self.references


@contextmanager
def com():
    if os.name != "nt":
        raise OSError("Windows camera APIs require Windows")
    ole = C.WinDLL("ole32")
    ole.CoTaskMemFree.argtypes = (P,)
    ole.CoTaskMemFree.restype = None
    hr = ole.CoInitializeEx(None, 0)
    check(hr, "CoInitializeEx")
    try:
        yield ole
    finally:
        ole.CoUninitialize()


def string_and_free(pointer, ole):
    try:
        return C.wstring_at(pointer) if pointer else None
    finally:
        ole.CoTaskMemFree(pointer)


@contextmanager
def dshow_monikers(ole):
    enum_device, enumerator = P(), P()
    check(ole.CoCreateInstance(ref(guid("62be5d10-60eb-11d0-bd3b-00a0c911ce86")), None, 1,
                               ref(guid("29840822-5b84-11d0-bd3b-00a0c911ce86")),
                               ref(enum_device)), "DirectShow system device enumerator")
    monikers = []
    try:
        created = check(call(enum_device, 3, (P, P, U32),
                             ref(guid("860bb310-5d01-11d0-bd3b-00a0c911ce86")), ref(enumerator), 0),
                        "CreateClassEnumerator")
        if created == 0:
            while True:
                moniker = P()
                if check(call(enumerator, 3, (U32, P, P), 1, ref(moniker), None),
                         "IEnumMoniker::Next") != 0:
                    break
                monikers.append(moniker)
        yield monikers
    finally:
        for moniker in monikers:
            release(moniker)
        release(enumerator)
        release(enum_device)


class Variant(C.Structure):
    _fields_ = [("kind", C.c_ushort), ("reserved", C.c_ushort * 3),
                ("pointer", P), ("record", P)]


def dshow_name(moniker, ole):
    bag = P()
    check(call(moniker, 9, (P, P, P, P), None, None,
               ref(guid("55272a00-42cb-11ce-8135-00aa004bb851")), ref(bag)), "BindToStorage")
    try:
        for key in ("Description", "FriendlyName"):
            variant = Variant()
            try:
                if (call(bag, 3, (C.c_wchar_p, P, P), key, ref(variant), None) >= 0
                        and variant.kind == 8 and variant.pointer):
                    return C.wstring_at(variant.pointer)
            finally:
                C.WinDLL("oleaut32").VariantClear(ref(variant))
        return None
    finally:
        release(bag)


def dshow_path(moniker, ole):
    ctx, name = P(), P()
    check(ole.CreateBindCtx(0, ref(ctx)), "CreateBindCtx")
    try:
        check(call(moniker, 20, (P, P, P), ctx, None, ref(name)), "GetDisplayName")
        return string_and_free(name, ole)
    finally:
        release(ctx)


def enumerate_dshow():
    with com() as ole, dshow_monikers(ole) as monikers:
        devices = []
        for index, moniker in enumerate(monikers):
            name = dshow_name(moniker, ole)
            path = dshow_path(moniker, ole)
            devices.append(Device("dshow", index, name, path, None))
        return devices


SOURCE_TYPE = guid("c60ac5fe-252a-478f-a0ef-bc8fa5f7cad3")
VIDCAP = guid("8ac3587a-4ae7-42d8-99e0-0a6013eef90f")
FRIENDLY = guid("60d0e559-52f8-4fa2-bbce-acdb34a8ec01")
SYMBOLIC = guid("58f0aad8-22bf-4f8a-bb3d-d2c4978c6e2f")
HARDWARE = guid("de7046ba-54d6-4487-a2a4-ec7c0d1bd163")
FRAME_SIZE = guid("1652c33d-d6b2-4012-b834-72030849a37d")
FRAME_RATE = guid("c459a2e8-3d2c-4e44-b132-fee5156c7bb0")
RATE_MIN = guid("d2e7558c-dc1f-403f-9a72-d28bb1eb3b5e")
RATE_MAX = guid("e3371d41-b4cf-4a05-bd4e-20b88bb2c4d6")
SUBTYPE = guid("f7e34c9a-42e8-4714-b74b-cb29d72c35e5")
STRIDE = guid("644b4e48-1e02-4516-b0eb-c01ca9d49ac6")
ASYNC_CALLBACK = guid("1e3dbeac-bb43-4c35-b507-cd644464c965")


@contextmanager
def media_foundation():
    with com() as ole:
        plat = C.WinDLL("mfplat")
        check(plat.MFStartup(0x00020070, 0), "MFStartup")
        try:
            yield ole, C.WinDLL("mf"), plat
        finally:
            plat.MFShutdown()


@contextmanager
def source_attributes(plat, path=None):
    attrs = P()
    check(plat.MFCreateAttributes(ref(attrs), 2), "MFCreateAttributes")
    try:
        check(call(attrs, 24, (P, P), ref(SOURCE_TYPE), ref(VIDCAP)), "SetGUID video capture")
        if path is not None:
            check(call(attrs, 25, (P, C.c_wchar_p), ref(SYMBOLIC), path), "SetString symbolic link")
        yield attrs
    finally:
        release(attrs)


def attr_string(attrs, key, ole):
    value, length = P(), U32()
    if call(attrs, 13, (P, P, P), ref(key), ref(value), ref(length)) < 0:
        return None
    return string_and_free(value, ole)


def attr_number(attrs, key, kind):
    value = kind()
    slot = 7 if kind == U32 else 8
    if call(attrs, slot, (P, P), ref(key), ref(value)) >= 0:
        return value.value
    return None


def enumerate_msmf():
    with media_foundation() as (ole, mf, plat), source_attributes(plat) as attrs:
        devices, count = C.POINTER(P)(), U32()
        check(mf.MFEnumDeviceSources(attrs, ref(devices), ref(count)), "MFEnumDeviceSources")
        try:
            return [
                Device("msmf", index, attr_string(devices[index], FRIENDLY, ole),
                       attr_string(devices[index], SYMBOLIC, ole),
                       attr_number(devices[index], HARDWARE, U32))
                for index in range(count.value)
            ]
        finally:
            for index in range(count.value):
                release(devices[index])
            ole.CoTaskMemFree(devices)


def decode_subtype(subtype):
    value = UUID(bytes_le=bytes(subtype.bytes))
    if value.fields[1:] != UUID("00000000-0000-0010-8000-00aa00389b71").fields[1:]:
        return str(value)
    if value.time_low in (20, 21, 22):
        return {20: "RGB24", 21: "ARGB32", 22: "RGB32"}[value.time_low]
    tag = value.time_low.to_bytes(4, "little")
    return tag.decode("ascii") if all(32 <= ch < 127 for ch in tag) else str(value)


def unpack_pair(packed):
    return (packed >> 32, packed & 0xFFFFFFFF) if packed is not None else (0, 0)


def unpack_rate(packed):
    numerator, denominator = unpack_pair(packed)
    return numerator / denominator if denominator else None


def read_mode(media):
    subtype = GUID()
    check(call(media, 10, (P, P), ref(SUBTYPE), ref(subtype)), "GetGUID for media subtype")
    w, h = unpack_pair(attr_number(media, FRAME_SIZE, U64))
    return Mode(w, h, unpack_rate(attr_number(media, FRAME_RATE, U64)),
                decode_subtype(subtype), unpack_rate(attr_number(media, RATE_MIN, U64)),
                unpack_rate(attr_number(media, RATE_MAX, U64)))


def set_rate(media, fps):
    # The fixed-rate types can be 30000/1001 or 60000/1001.
    milli = round(fps * 1000)
    check(call(media, 22, (P, U64), ref(FRAME_RATE), (milli << 32) | 1000), "Set requested frame rate")


class ReaderCallback(ComCallback):
    def __init__(self):
        self.condition = Condition()
        self.result = None
        self.stopped = False
        super().__init__("deec8d99-fa1d-4d82-84c2-2c8969944867", (
            ((HR, U32, U32, C.c_int64, P), self._read),
            ((U32,), lambda *_: 0), ((U32, P), lambda *_: 0),
        ))

    def _read(self, _, status, stream, flags, timestamp, sample):
        received = perf_counter()
        with self.condition:
            if not self.stopped:
                if sample:
                    vcall(sample, 1, result=U32)(sample)
                self.result = status, flags, timestamp, sample, received
                self.condition.notify()
        return 0

    def take(self):
        with self.condition:
            self.condition.wait_for(lambda: self.result is not None or self.stopped, timeout=.1)
            result, self.result = self.result, None
            return result

    def close(self):
        with self.condition:
            self.stopped = True
            result, self.result = self.result, None
            self.condition.notify_all()
        if result is not None:
            release(result[3])


class MediaReader:
    """The calling thread owns source, reader, and buffers until close."""

    def __init__(self, device):
        self.stack = ExitStack()
        try:
            _, mf, plat = self.stack.enter_context(media_foundation())
            self.source = P()
            with source_attributes(plat, device.path) as attrs:
                check(mf.MFCreateDeviceSource(attrs, ref(self.source)), "MFCreateDeviceSource")
            self.stack.callback(release, self.source)
            self.stack.callback(call, self.source, 12, ())  # IMFMediaSource::Shutdown
            self.reader = P()
            self.callback = ReaderCallback()
            self.pending = False
            attrs = P()
            check(plat.MFCreateAttributes(ref(attrs), 1), "MFCreateAttributes (source reader)")
            try:
                check(call(attrs, 27, (P, P), ref(ASYNC_CALLBACK), self.callback.interface),
                      "SetUnknown async source reader callback")
                check(C.WinDLL("mfreadwrite").MFCreateSourceReaderFromMediaSource(
                    self.source, attrs, ref(self.reader)), "MFCreateSourceReaderFromMediaSource")
            finally:
                release(attrs)
            self.stack.callback(release, self.reader)
            self.stack.callback(self.callback.close)
        except BaseException:
            self.stack.close()
            raise

    def modes(self):
        modes = []
        for index in range(4096):
            media = P()
            hr = call(self.reader, 5, (U32, U32, P), VIDEO, index, ref(media))
            if hr & 0xFFFFFFFF == NO_MORE_TYPES:
                return modes
            check(hr, "GetNativeMediaType")
            self.stack.callback(release, media)
            modes.append((read_mode(media), media))
        raise RuntimeError("Windows returned an unbounded media type list")

    def configure(self, mode, media, fps):
        if fps is not None and mode.fps != fps:
            set_rate(media, fps)
        check(call(self.reader, 4, (U32, C.c_int), ALL, 0), "Disable unrelated streams")
        check(call(self.reader, 4, (U32, C.c_int), VIDEO, 1), "Select video stream")
        check(call(self.reader, 7, (U32, P, P), VIDEO, None, media), "SetCurrentMediaType")
        self._read_current()

    def _read_current(self):
        media = P()
        check(call(self.reader, 6, (U32, P), VIDEO, ref(media)), "GetCurrentMediaType")
        try:
            self.mode = read_mode(media)
            stride = attr_number(media, STRIDE, U32)
            self.stride = C.c_int32(stride).value if stride is not None else None
        finally:
            release(media)

    def close(self):
        self.stack.close()

    def read(self):
        if not self.pending:
            check(call(self.reader, 9, (U32, U32, P, P, P, P),
                       VIDEO, 0, None, None, None, None), "ReadSample")
            self.pending = True
        response = self.callback.take()
        if response is None:
            return None, None, None, None
        self.pending = False
        hr, flags, device_stamp, sample, received = response
        try:
            check(hr, "ReadSample callback")
            if flags & 0x03:  # error or end of stream
                raise OSError("Media Foundation capture stream ended")
            if flags & 0x30:  # native or current media type change
                previous = self.mode
                self._read_current()
                if self.mode != previous:
                    raise OSError("Media Foundation changed the negotiated camera format")
            if not sample:
                return None, None, None, None
            start = perf_counter()
            buffer = P()
            check(call(sample, 41, (P,), ref(buffer)), "ConvertToContiguousBuffer")
            try:
                pointer, size = P(), U32()
                check(call(buffer, 3, (P, P, P), ref(pointer), None, ref(size)), "Lock sample buffer")
                try:
                    if not pointer or not size.value:
                        return None, None, None, None
                    data = np.ctypeslib.as_array((C.c_ubyte * size.value).from_address(pointer.value))
                    frame = decode_frame(data, self.mode, self.stride)
                    return frame, device_stamp, received, (perf_counter() - start) * 1000
                finally:
                    call(buffer, 4, ())
            finally:
                release(buffer)
        finally:
            release(sample)


CONVERT = {"NV12": cv2.COLOR_YUV2BGR_NV12, "YUY2": cv2.COLOR_YUV2BGR_YUY2,
           "UYVY": cv2.COLOR_YUV2BGR_UYVY, "RGB32": cv2.COLOR_BGRA2BGR,
           "ARGB32": cv2.COLOR_BGRA2BGR, "I420": cv2.COLOR_YUV2BGR_I420,
           "YV12": cv2.COLOR_YUV2BGR_YV12}
NATIVE_FORMATS = ("NV12", "MJPG", "YUY2", "UYVY", "RGB32", "ARGB32", "RGB24", "I420", "YV12")


def decode_frame(data, mode, stride=None):
    if mode.pixel_format == "MJPG":
        return cv2.imdecode(data, cv2.IMREAD_COLOR)
    width, height = mode.width, mode.height
    channels = {"RGB24": 3, "RGB32": 4, "ARGB32": 4,
                "NV12": 1, "YUY2": 2, "UYVY": 2, "I420": 1, "YV12": 1}[mode.pixel_format]
    rows = height * 3 // 2 if mode.pixel_format in ("NV12", "I420", "YV12") else height
    useful = width * channels
    if stride is None and mode.pixel_format.startswith(("RGB", "ARGB")):
        stride = -((useful + 3) & ~3)  # Windows uncompressed RGB is bottom-up by default.
    pitch = abs(stride) if stride is not None else useful
    if mode.pixel_format in ("I420", "YV12") and pitch != useful:
        raise OSError("Padded planar I420/YV12 is unsupported")
    required = (rows - 1) * pitch + useful
    if not rows or pitch < useful or len(data) < required:
        raise OSError("Camera sample has invalid row stride or byte count")
    pixels = np.lib.stride_tricks.as_strided(data, (rows, useful), (pitch, 1), writeable=False)
    if stride is not None and stride < 0:
        pixels = pixels[::-1]
    if channels > 1:
        pixels = pixels.reshape(rows, width, channels)
    if mode.pixel_format == "RGB24":
        return pixels.copy(order="C")
    return cv2.cvtColor(pixels, CONVERT[mode.pixel_format])
