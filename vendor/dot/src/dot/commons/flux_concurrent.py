"""One-frame-ahead camera detector. Only this worker owns its FaceMesh.
All CUDA, option state, telemetry and UI remain on the original thread.
"""
from threading import Condition, Thread
from time import perf_counter
from collections import Counter
from dataclasses import dataclass


@dataclass(frozen=True)
class DetectionPacket:
    frame: object
    sequence: int
    captured: float
    results: object
    landmarks: object
    detection_ms: float
    mirror_ms: float
    ready: float


class DetectionAhead:
    def __init__(self, cap, factory, mirror, crop_size, build_crops=True):
        self.cap, self.factory, self.mirror = cap, factory, mirror
        self.crop_size, self.build_crops = crop_size, build_crops
        self.cv = Condition()
        self.slot = None
        self.requested = True
        self.stopping = False
        self.error = None
        self.count = Counter()
        self.thread = Thread(target=self._run, name='FLUX-DETECT', daemon=True)
        self.thread.start()

    def _run(self):
        detector = None
        cursor = 0
        try:
            detector = self.factory()
            while True:
                with self.cv:
                    self.cv.wait_for(lambda: self.stopping or self.requested)
                    if self.stopping:
                        break
                    self.requested = False
                while True:
                    with self.cv:
                        if self.stopping:
                            return
                    ok, frame, sequence, captured = self.cap.read_after(cursor, timeout=.05)
                    if ok:
                        break
                cursor = sequence
                start = perf_counter()
                frame = self.mirror(frame)
                mirror_ms = (perf_counter()-start)*1000
                start = perf_counter()
                results = detector.get(frame, self.crop_size, build_crops=self.build_crops)
                lm = detector.get_last_full_landmarks()
                # Own all geometry until the consumer completes its frame.
                if lm is not None:
                    lm = lm.copy()
                if results is not None:
                    results = ([c.copy() for c in results[0]], [m.copy() for m in results[1]])
                packet = DetectionPacket(frame, sequence, captured, results, lm,
                                         (perf_counter()-start)*1000, mirror_ms, perf_counter())
                with self.cv:
                    if self.stopping:
                        break
                    if self.slot is not None:
                        raise RuntimeError('Detector mailbox invariant violated')
                    self.slot = packet
                    self.count['produced'] += 1
                    self.cv.notify_all()
        except BaseException as e:
            with self.cv:
                self.error = e
                self.cv.notify_all()
        finally:
            if detector is not None:
                try:
                    detector.close()
                except BaseException as e:
                    with self.cv:
                        if self.error is None:
                            self.error = e
                        self.cv.notify_all()

    def take(self, timeout=.015):
        with self.cv:
            self.cv.wait_for(lambda: self.slot is not None or self.error is not None or self.stopping,
                             timeout=timeout)
            if self.error is not None:
                raise RuntimeError('FLUXCORE detector worker failed') from self.error
            packet = self.slot
            if packet is not None:
                self.slot = None
                self.count['consumed'] += 1
                self.requested = True
                self.cv.notify_all()
            return packet

    def close(self):
        with self.cv:
            self.stopping = True
            self.cv.notify_all()
        self.thread.join(timeout=10)
        if self.thread.is_alive():
            raise RuntimeError('FLUXCORE detector worker did not stop; restart DOT')
        if self.error is not None:
            raise RuntimeError('FLUXCORE detector worker failed') from self.error

    def report(self):
        with self.cv:
            return dict(self.count, pending=int(self.slot is not None), worker_error=repr(self.error) if self.error else None)
