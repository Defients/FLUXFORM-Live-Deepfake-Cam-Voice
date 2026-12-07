"""Opt-in restoration fixture recorder for isolated successor-backend evidence.

This module is inert unless FLUXFORM_RESTORATION_FIXTURE_DIR is set. When enabled
it observes the exact crop-native backend boundary inside the loaded restoration
provider and writes input/reference pairs outside the production artifact set.
It is diagnostic instrumentation, not a production code path or provider adapter.
"""
import hashlib
import json
import os
from pathlib import Path
import threading
import time

import numpy as np


def _array_sha256(array):
    return hashlib.sha256(np.ascontiguousarray(array).tobytes()).hexdigest()


class RestorationFixtureRecorder:
    def __init__(self, root, maximum):
        self.root = Path(root).resolve()
        self.maximum = maximum
        self.root.mkdir(parents=True, exist_ok=True)
        self.manifest_path = self.root / "manifest.jsonl"
        self.lock = threading.Lock()
        self.count = 0
        self.patched = False
        self.started = time.time()

    def attach(self, opt):
        with self.lock:
            if self.patched:
                return self
            enhancer = getattr(opt, "face_enhancer", None)
            facegan = getattr(enhancer, "facegan", None)
            if facegan is None or not hasattr(facegan, "process"):
                return None
            original = facegan.process
            recorder = self

            def observed(img, *args, **kwargs):
                # Copy before inference so later buffer reuse cannot mutate the fixture.
                fixture_input = np.array(img, copy=True)
                reference = original(img, *args, **kwargs)
                recorder.record(fixture_input, np.array(reference, copy=True), opt, enhancer, facegan)
                return reference

            facegan.process = observed

            if hasattr(facegan, "process_rgb_tensor"):
                original_resident = facegan.process_rgb_tensor

                def observed_resident(rgb, *args, **kwargs):
                    # Resident path uses RGB uint8 CHW on CUDA. Preserve the same
                    # logical fixture representation as the host path: BGR HWC uint8.
                    fixture_input = rgb.detach().cpu().numpy().transpose(1, 2, 0)[:, :, ::-1].copy()
                    reference = original_resident(rgb, *args, **kwargs)
                    reference_np = reference.detach().cpu().numpy().transpose(1, 2, 0)[:, :, ::-1].copy()
                    recorder.record(fixture_input, reference_np, opt, enhancer, facegan)
                    return reference

                facegan.process_rgb_tensor = observed_resident
            self.patched = True
            (self.root / "recorder.json").write_text(json.dumps({
                "schema_version": 1,
                "created_epoch": self.started,
                "created_utc": time.strftime("%Y-%m-%dT%H:%M:%SZ", time.gmtime(self.started)),
                "maximum": self.maximum,
                "boundary": "crop-native restoration backend input/output",
                "color_order": "BGR uint8 HWC",
                "note": "diagnostic fixture capture; not production evidence of successor quality",
            }, indent=1) + "\n", encoding="utf-8")
            return self

    def record(self, fixture_input, reference, opt, enhancer, facegan):
        with self.lock:
            if self.count >= self.maximum:
                return
            invocation = self.count + 1
            name = "crop-%04d.npz" % invocation
            path = self.root / name
            provider = getattr(enhancer, "restoration_provider", None) or {}
            metadata = {
                "schema_version": 1,
                "fixture": name,
                "invocation": invocation,
                "captured_epoch": time.time(),
                "provider": provider,
                "input": {"shape": list(fixture_input.shape), "dtype": str(fixture_input.dtype),
                          "sha256": _array_sha256(fixture_input)},
                "reference": {"shape": list(reference.shape), "dtype": str(reference.dtype),
                              "sha256": _array_sha256(reference)},
                "config": {
                    "crop_size": getattr(opt, "crop_size", None),
                    "restoration_size": getattr(enhancer, "size", None),
                    "gpen_strength": getattr(opt, "gpen_strength", None),
                    "gpen_route": getattr(opt, "gpen_route", None),
                    "color_match": getattr(opt, "color_match", None),
                    "color_match_strength": getattr(opt, "color_match_strength", None),
                    "crease_smooth": getattr(opt, "crease_smooth", None),
                    "use_fp16": getattr(facegan, "use_fp16", None),
                    "graph_status": getattr(facegan, "graph_status", None),
                },
            }
            np.savez_compressed(path, input_bgr=fixture_input, reference_bgr=reference,
                                metadata_json=np.array(json.dumps(metadata, sort_keys=True)))
            with self.manifest_path.open("a", encoding="utf-8") as stream:
                stream.write(json.dumps(metadata, sort_keys=True) + "\n")
            self.count = invocation
            if invocation == 1:
                print("[RESTORATION-FIXTURES] recording crop-native fixtures in " + str(self.root), flush=True)
            if invocation == self.maximum:
                print("[RESTORATION-FIXTURES] fixture capture limit reached: " + str(self.maximum), flush=True)


def attach_from_environment(opt):
    root = os.environ.get("FLUXFORM_RESTORATION_FIXTURE_DIR")
    if not root:
        return None
    try:
        maximum = int(os.environ.get("FLUXFORM_RESTORATION_FIXTURE_MAX", "32"))
    except ValueError:
        maximum = 32
    if maximum <= 0:
        return None
    recorder = getattr(opt, "_restoration_fixture_recorder", None)
    if recorder is None:
        recorder = RestorationFixtureRecorder(root, maximum)
        opt._restoration_fixture_recorder = recorder
    return recorder.attach(opt)
