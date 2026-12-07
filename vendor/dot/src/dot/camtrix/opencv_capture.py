"""Explicit Windows backend/index compatibility for cameras OpenCV can open."""
from time import perf_counter

import cv2

from .devices import Mode, inventory

API = {"dshow": cv2.CAP_DSHOW, "msmf": cv2.CAP_MSMF}


def index_still_matches(device):
    devices, _ = inventory()
    return any(item.backend == device.backend and item.index == device.index and item.path == device.path
               for item in devices)


class OpenCVReader:
    def __init__(self, device, settings):
        if settings.fps == "max":
            raise ValueError("The OpenCV compatibility engine requires a numeric frame rate")
        if settings.controls:
            raise ValueError("Use native capture to verify hardware control capabilities")
        if not index_still_matches(device):
            raise OSError("Camera index mapping changed before OpenCV open")
        self.cap = cv2.VideoCapture(device.index, API[device.backend])
        try:
            if not self.cap.isOpened():
                raise OSError("OpenCV could not open the selected camera index")
            if settings.pixel_format != "auto":
                if len(settings.pixel_format) != 4:
                    raise ValueError("OpenCV requires a four-character FourCC")
                self.cap.set(cv2.CAP_PROP_FOURCC, cv2.VideoWriter_fourcc(*settings.pixel_format))
            self.cap.set(cv2.CAP_PROP_FRAME_WIDTH, settings.resolution[0])
            self.cap.set(cv2.CAP_PROP_FRAME_HEIGHT, settings.resolution[1])
            self.cap.set(cv2.CAP_PROP_FPS, settings.fps)
            if not index_still_matches(device):
                raise OSError("Camera index mapping changed during OpenCV open")
            code = int(self.cap.get(cv2.CAP_PROP_FOURCC))
            tag = "".join(chr((code >> (8 * i)) & 255) for i in range(4))
            if not code or not tag.isprintable():
                tag = "unknown"
            self.mode = Mode(int(self.cap.get(cv2.CAP_PROP_FRAME_WIDTH)),
                             int(self.cap.get(cv2.CAP_PROP_FRAME_HEIGHT)),
                             self.cap.get(cv2.CAP_PROP_FPS) or None, tag)
            if settings.pixel_format != "auto" and tag != settings.pixel_format:
                raise OSError("OpenCV did not confirm the requested FourCC")
        except BaseException:
            self.close()
            raise

    def read(self):
        ok, frame = self.cap.read()
        now = perf_counter()
        return (frame, None, now, None) if ok else (None, None, None, None)

    def close(self):
        self.cap.release()
