#!/usr/bin/env python3
# https://github.com/gilbertfrancois/video-capture-async

import threading
import time

import cv2

WARMUP_TIMEOUT = 10.0


class VideoCaptureAsync:
    def __init__(self, src=0, width=640, height=480):
        self.src = src

        self.cap = cv2.VideoCapture(self.src)
        if not self.cap.isOpened():
            raise RuntimeError("Cannot open camera")

        self.cap.set(cv2.CAP_PROP_FRAME_WIDTH, width)
        self.cap.set(cv2.CAP_PROP_FRAME_HEIGHT, height)
        self.grabbed, self.frame = self.cap.read()
        self.grabbed = bool(self.grabbed and self.frame is not None and self.frame.size)
        self.sequence = int(self.grabbed)
        self.captured_at = time.perf_counter() if self.grabbed else None
        self.started = False
        self.read_lock = threading.Lock()
        self.new_frame = threading.Condition(self.read_lock)

    def set(self, var1, var2):
        self.cap.set(var1, var2)

    def isOpened(self):
        return self.cap.isOpened()

    def start(self):
        if self.started:
            print("[!] Asynchronous video capturing has already been started.")
            return None
        self.started = True
        self.thread = threading.Thread(target=self.update, args=(), daemon=True)
        self.thread.start()

        # (warmup) wait for the first successfully grabbed frame
        with self.new_frame:
            if not self.new_frame.wait_for(lambda: self.grabbed, timeout=WARMUP_TIMEOUT):
                raise RuntimeError(
                    f"Failed to grab a frame from "
                    f"the camera (timeout={WARMUP_TIMEOUT}s). "
                    f"Try to restart."
                )

        return self

    def update(self):
        while self.started:
            grabbed, frame = self.cap.read()
            captured_at = time.perf_counter()
            if not grabbed or frame is None or frame.size == 0:
                time.sleep(0.005)  # some disconnected drivers return immediately
                continue
            with self.new_frame:
                self.grabbed = grabbed
                self.frame = frame
                self.sequence += 1
                self.captured_at = captured_at
                self.new_frame.notify_all()

    def read_after(self, sequence, timeout):
        """Latest capture newer than the consumer's cursor, or no frame on timeout/stop."""
        with self.new_frame:
            self.new_frame.wait_for(
                lambda: not self.started or self.sequence > sequence, timeout=timeout
            )
            if not self.started or not self.grabbed or self.sequence <= sequence:
                return False, None, sequence, None
            return True, self.frame.copy(), self.sequence, self.captured_at

    def read_packet(self):
        with self.read_lock:
            frame = None if self.frame is None else self.frame.copy()
            return self.grabbed, frame, self.sequence, self.captured_at

    def read(self):
        grabbed, frame, _, _ = self.read_packet()
        return grabbed, frame

    def stop(self):
        with self.new_frame:
            self.started = False
            self.new_frame.notify_all()
        self.thread.join()

    def __exit__(self, exec_type, exc_value, traceback):
        self.cap.release()
