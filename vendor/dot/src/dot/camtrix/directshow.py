"""Identity-bound DirectShow graph using the Windows Sample Grabber filter."""

import ctypes as C
from contextlib import ExitStack
from threading import Condition
from time import perf_counter

import numpy as np

from .devices import Mode
from .windows import (ComCallback, GUID, P, U32, call, check, com, decode_frame, decode_subtype,
                      dshow_monikers, dshow_path, guid, ref, release)

BASE_FILTER = "56a86895-0ad4-11ce-b03a-0020af0ba770"
STREAM_CONFIG = "c6e13340-30ac-11d0-a18c-00a0c9118956"
VIDEO_INFO = bytes(guid("05589f80-c356-11ce-bf01-00aa0055595a").bytes)
VIDEO_INFO_2 = bytes(guid("f72a76a0-eb0a-11d0-ace4-0000c0cc16ba").bytes)
VIDEO = bytes(guid("73646976-0000-0010-8000-00aa00389b71").bytes)
SAMPLE_CALLBACK = "0579154a-2b53-4994-b0d0-e773148eff85"
SAMPLE_GRABBER = "6b652fff-11fe-4fce-92ad-0266b5d7c78f"


class MediaType(C.Structure):
    _fields_ = [("major", GUID), ("subtype", GUID), ("fixed", C.c_int),
                ("temporal", C.c_int), ("sample_size", U32), ("format_type", GUID),
                ("unknown", P), ("length", U32), ("data", P)]


class Rect(C.Structure):
    _fields_ = [(field, C.c_long) for field in ("left", "top", "right", "bottom")]


class VideoHeader(C.Structure):
    _fields_ = [("src", Rect), ("dst", Rect), ("bitrate", U32), ("error_rate", U32),
                ("interval", C.c_int64)]


class Bitmap(C.Structure):
    _fields_ = [("size", U32), ("width", C.c_long), ("height", C.c_long),
                ("planes", C.c_uint16), ("bits", C.c_uint16), ("compression", U32),
                ("image_size", U32)]


class StreamCaps(C.Structure):
    _fields_ = [("guid", GUID), ("standard", U32), ("sizes", C.c_long * 20),
                ("shortest_interval", C.c_int64), ("longest_interval", C.c_int64),
                ("min_bits", C.c_long), ("max_bits", C.c_long)]


def query(interface, iid):
    obj = P()
    if call(interface, 0, (P, P), ref(guid(iid)), ref(obj)) >= 0:
        return obj
    return None


def create(ole, clsid, iid, label, stack):
    obj = P()
    check(ole.CoCreateInstance(ref(guid(clsid)), None, 1, ref(guid(iid)), ref(obj)), label)
    stack.callback(release, obj)
    return obj


def find_pin(filter_, direction, stack, stream_config=False):
    enum = P()
    check(call(filter_, 10, (P,), ref(enum)), "IBaseFilter::EnumPins")
    try:
        while True:
            pin = P()
            if check(call(enum, 3, (U32, P, P), 1, ref(pin), None), "IEnumPins::Next") != 0:
                raise OSError("DirectShow filter has no compatible capture pin")
            native_direction = C.c_int()
            if (call(pin, 9, (P,), ref(native_direction)) >= 0
                    and native_direction.value == direction):
                if not stream_config:
                    stack.callback(release, pin)
                    return pin
                config = query(pin, STREAM_CONFIG)
                if config:
                    stack.callback(release, pin)
                    stack.callback(release, config)
                    return pin, config
            release(pin)
    finally:
        release(enum)


def release_media_type(media, ole):
    ole.CoTaskMemFree(media.data)
    release(media.unknown)


def rate(interval):
    return 10_000_000 / interval if interval > 0 else None


def parse_media_type(media, caps=None):
    kind = bytes(media.format_type.bytes)
    if kind not in (VIDEO_INFO, VIDEO_INFO_2) or bytes(media.major.bytes) != VIDEO or not media.data:
        return None, None
    offset = C.sizeof(VideoHeader) + (24 if kind == VIDEO_INFO_2 else 0)
    if media.length < offset + C.sizeof(Bitmap):
        return None, None
    header = VideoHeader.from_address(media.data)
    bitmap = Bitmap.from_address(media.data + offset)
    pixel = decode_subtype(media.subtype)
    if bitmap.compression == 0 and bitmap.bits in (24, 32):
        pixel = "RGB%d" % bitmap.bits
    w, h = bitmap.width, abs(bitmap.height)
    if w < 2 or h < 2:
        return None, None
    stride = None
    if pixel.startswith(("RGB", "ARGB")):
        stride = ((w * bitmap.bits + 31) // 32) * 4
        if bitmap.height > 0:
            stride = -stride
    return Mode(w, h, rate(header.interval), pixel,
                rate(caps.longest_interval) if caps else None,
                rate(caps.shortest_interval) if caps else None), stride


class SampleCallback(ComCallback):
    """Copy or convert a driver-owned sample before the callback returns."""

    def __init__(self, mode, stride):
        self.mode, self.stride = mode, stride
        self.condition = Condition()
        self.slot = None
        self.error = None
        self.stopped = False
        self.skipped = 0
        super().__init__(SAMPLE_CALLBACK, (
            ((C.c_double, P), lambda *_: 0),
            ((C.c_double, P, C.c_long), self._buffer),
        ))

    def _buffer(self, _, stamp, pointer, length):
        if self.stopped or not pointer or length <= 0:
            return 0
        received = perf_counter()
        try:
            data = np.ctypeslib.as_array((C.c_ubyte * length).from_address(pointer))
            frame = decode_frame(data, self.mode, self.stride)
            with self.condition:
                if not self.stopped and frame is not None:
                    if self.slot is not None:
                        self.skipped += 1
                    self.slot = frame, round(stamp * 10_000_000), received, (perf_counter() - received) * 1000
                    self.condition.notify()
        except Exception as exc:
            with self.condition:
                self.error = exc
                self.condition.notify()
        return 0

    def read(self):
        with self.condition:
            self.condition.wait_for(lambda: self.slot is not None or self.error or self.stopped, timeout=.1)
            if self.error:
                raise OSError("DirectShow sample conversion failed: %s" % self.error) from self.error
            result, self.slot = self.slot, None
            return result or (None, None, None, None)

    def close(self):
        with self.condition:
            self.stopped = True
            self.slot = None
            self.condition.notify_all()


class DirectReader:
    def __init__(self, device):
        self.stack = ExitStack()
        self.callback = None
        try:
            self.ole = self.stack.enter_context(com())
            self.filter = P()
            with dshow_monikers(self.ole) as monikers:
                matches = [m for m in monikers if dshow_path(m, self.ole).casefold() == device.path.casefold()]
                if len(matches) != 1:
                    raise OSError("DirectShow endpoint is missing or ambiguous")
                check(call(matches[0], 8, (P, P, P, P), None, None,
                           ref(guid(BASE_FILTER)), ref(self.filter)), "DirectShow BindToObject")
            self.stack.callback(release, self.filter)
            self.capture, self.config = find_pin(self.filter, 1, self.stack, stream_config=True)
        except BaseException:
            self.stack.close()
            raise

    def modes(self):
        count, size = C.c_int(), C.c_int()
        check(call(self.config, 5, (P, P), ref(count), ref(size)), "GetNumberOfCapabilities")
        if not 0 <= count.value <= 4096 or not 1 <= size.value <= 4096:
            raise OSError("Invalid DirectShow capability table")
        modes = []
        for index in range(count.value):
            pointer = C.POINTER(MediaType)()
            data = C.create_string_buffer(size.value)
            result = call(self.config, 6, (C.c_int, P, P), index, ref(pointer), data)
            if result != 0 or not pointer:
                continue
            media = pointer.contents
            self.stack.callback(self.ole.CoTaskMemFree, pointer)
            self.stack.callback(release_media_type, media, self.ole)
            caps = StreamCaps.from_buffer(data) if size.value >= C.sizeof(StreamCaps) else None
            mode, _ = parse_media_type(media, caps)
            if mode:
                modes.append((mode, media))
        return modes

    def configure(self, mode, media, fps):
        if fps != mode.fps:
            VideoHeader.from_address(media.data).interval = round(10_000_000 / fps)
        check(call(self.config, 3, (P,), ref(media)), "IAMStreamConfig::SetFormat")
        graph = create(self.ole, "e436ebb3-524f-11ce-9f53-0020af0ba770",
                       "56a868a9-0ad4-11ce-b03a-0020af0ba770", "DirectShow FilterGraph", self.stack)
        grab_filter = create(self.ole, "c1f400a0-3f08-11d3-9f0b-006008039e37", BASE_FILTER,
                             "Windows Sample Grabber", self.stack)
        renderer = create(self.ole, "c1f400a4-3f08-11d3-9f0b-006008039e37", BASE_FILTER,
                          "Windows Null Renderer", self.stack)
        grab = query(grab_filter, SAMPLE_GRABBER)
        control = query(graph, "56a868b1-0ad4-11ce-b03a-0020af0ba770")
        for interface in (grab, control):
            self.stack.callback(release, interface)
        if not grab or not control:
            raise OSError("Windows graph does not expose capture controls")
        for name, filter_ in (("Camera", self.filter), ("Grabber", grab_filter), ("Sink", renderer)):
            check(call(graph, 3, (P, C.c_wchar_p), filter_, name), "AddFilter " + name)
        grab_in = find_pin(grab_filter, 0, self.stack)
        grab_out = find_pin(grab_filter, 1, self.stack)
        sink_in = find_pin(renderer, 0, self.stack)
        check(call(graph, 7, (P, P, P), self.capture, grab_in, ref(media)), "ConnectDirect camera to grabber")
        check(call(graph, 7, (P, P, P), grab_out, sink_in, None), "ConnectDirect grabber to sink")
        current = MediaType()
        check(call(grab, 5, (P,), ref(current)), "GetConnectedMediaType")
        try:
            self.mode, stride = parse_media_type(current)
        finally:
            release_media_type(current, self.ole)
        if self.mode is None:
            raise OSError("DirectShow connected without a usable video format")
        self.callback = SampleCallback(self.mode, stride)
        check(call(grab, 9, (P, C.c_long), self.callback.interface, 1), "SetCallback")
        self.stack.callback(call, grab, 9, (P, C.c_long), None, 1)
        self.stack.callback(call, control, 9, ())  # IMediaControl::Stop
        check(call(control, 7, ()), "IMediaControl::Run")

    @property
    def skipped(self):
        return self.callback.skipped if self.callback is not None else 0

    def read(self):
        return self.callback.read()

    def close(self):
        if self.callback is not None:
            self.callback.close()
        self.stack.close()
