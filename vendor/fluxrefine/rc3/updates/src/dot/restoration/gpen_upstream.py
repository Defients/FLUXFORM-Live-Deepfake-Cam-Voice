"""FLUXFORM-owned runtime adaptation for user-acquired upstream GPEN files.

The GPEN restoration implementation is license-restricted: neither the public
core nor any FLUXFORM artifact may redistribute it.  Users acquire the pristine
upstream files (sensity-ai/dot, pinned commit) through first-run setup.  This
module re-applies the FLUXTRIX performance extensions — CUDA graph residency,
optional fp16 autocast, weight validation and lazy detector construction — as
subclasses and module bindings layered over the acquired upstream classes.  No
upstream code is copied, shipped or modified; everything here is original
FLUXFORM engineering that operates on whatever implementation the user
acquired.
"""
import threading
from pathlib import Path

import numpy as np
import torch


class _LazyRetinaFace:
    """Defers real detector construction until the first use.

    Upstream ``FaceEnhancement`` builds the RetinaFace detector eagerly inside
    its constructor.  FLUXFORM historically deferred that cost until the first
    frame needed it; this proxy reproduces the behaviour around pristine
    upstream code without modifying it.
    """

    def __init__(self, real_class, args, kwargs):
        self._real_class = real_class
        self._args = args
        self._kwargs = kwargs
        self._real = None

    def materialize(self):
        if self._real is None:
            self._real = self._real_class(*self._args, **self._kwargs)
        return self._real

    def __getattr__(self, name):
        if name.startswith("_"):
            raise AttributeError(name)
        return getattr(self.materialize(), name)


def _port_face_gan(base):
    """Build the FLUXTRIX FaceGAN subclass over the acquired upstream class."""

    class FluxGraphFaceGAN(base):
        def __init__(self, *args, **kwargs):
            # opt-in fp16 autocast for the generator forward (set by the caller).
            # Disabled by default; the GPEN StyleGAN ops can be fp16-sensitive so
            # callers enable it only after a visual/finite check passes.
            self.use_fp16 = False
            self._graph = None
            self._graph_lock = threading.Lock()
            self.graph_status = "off"
            super().__init__(*args, **kwargs)

        def load_model(self, channel_multiplier=2, narrow=1, use_gpu=True):
            # validate the checkpoint before loading to fail fast with an
            # actionable message on missing/blank/corrupt weights (guards against
            # the historical `EOFError: Ran out of input` from dummy .pth files)
            try:
                from dot.safety import validate_weight
                ok, msg = validate_weight(self.mfile, expected_min_mb=1.0,
                                          expected_name=Path(self.mfile).name)
                if not ok:
                    raise FileNotFoundError(msg)
            except ModuleNotFoundError:
                if not Path(self.mfile).is_file():
                    raise FileNotFoundError(
                        "Restoration weights are missing: " + str(self.mfile))
            super().load_model(channel_multiplier=channel_multiplier, narrow=narrow,
                               use_gpu=use_gpu)

        def prepare_graph(self, reserve_mib=2048):
            """Capture the fixed FP32 restoration forward during model initialization."""
            if self._graph is not None:
                return
            self.graph_status = "native"
            if self.device != "cuda" or self.use_fp16 or not hasattr(torch.cuda, "CUDAGraph"):
                print("[FLUXTRIX] GPEN graph requires PyTorch CUDA FP32; using native forward")
                return
            if reserve_mib < 0:
                raise ValueError("DOT_FLUX_RESERVE_MIB must be nonnegative")
            try:
                with torch.inference_mode():
                    if torch.cuda.mem_get_info()[0] < reserve_mib * 2**20:
                        raise RuntimeError("GPU free memory is below the configured headroom")
                    size = self.resolution
                    # Match the real BGR loader's dtype, strides and channel ordering.
                    tile = np.arange(size * size * 3, dtype=np.uint8).reshape(size, size, 3)
                    static_input = self.img2tensor(tile)
                    warm = torch.cuda.Stream()
                    warm.wait_stream(torch.cuda.current_stream())
                    with torch.cuda.stream(warm):
                        for _ in range(3):
                            reference, _ = self.model(static_input)
                    torch.cuda.current_stream().wait_stream(warm)
                    graph = torch.cuda.CUDAGraph()
                    with torch.cuda.graph(graph):
                        static_output, _ = self.model(static_input)
                    graph.replay()
                    diff = (static_output - reference).abs().max().item()
                    if not np.isfinite(diff) or diff > 1 / 255:
                        raise RuntimeError("GPEN graph failed the startup FP32 comparison")
                    if torch.cuda.mem_get_info()[0] < reserve_mib * 2**20:
                        raise RuntimeError("GPEN graph would exceed the configured headroom")
                    self._graph = graph, static_input, static_output
                    self._resident_owner = (threading.get_ident(), torch.cuda.current_stream().cuda_stream)
                    self.graph_status = "active"
                    print("[FLUXTRIX] GPEN-256 FP32 graph ready")
            except (RuntimeError, NotImplementedError) as exc:
                self.graph_status = "fallback: " + str(exc)
                print("[FLUXTRIX] GPEN graph unavailable; using native FP32:", exc)

        def process(self, img, use_gpu=True):
            import cv2
            img = cv2.resize(img, (self.resolution, self.resolution))
            img_t = self.img2tensor(img, use_gpu)

            if self._graph is not None and not self.use_fp16:
                # The staging buffers belong to this FaceGAN. Consume the output on
                # the submitting stream before another caller can overwrite it.
                with self._graph_lock, torch.inference_mode():
                    if self._graph is not None:
                        graph, static_input, static_output = self._graph
                        try:
                            static_input.copy_(img_t)
                            graph.replay()
                            return self.tensor2img(static_output)
                        except RuntimeError as exc:
                            self._graph = None
                            self.graph_status = "fallback: " + str(exc)
                            print("[FLUXTRIX] GPEN replay failed; using native FP32:", exc)

            if self.use_fp16 and isinstance(self.device, str) and self.device == "cuda":
                with torch.autocast("cuda", dtype=torch.float16):
                    out, __ = self.model(img_t)
                if not torch.isfinite(out).all():
                    with torch.inference_mode():
                        out, __ = self.model(img_t)
                out = out.float()
            else:
                with torch.inference_mode():
                    out, __ = self.model(img_t)

            out = self.tensor2img(out)

            return out

        def resident_ready(self):
            return (self._graph is not None and not self.use_fp16 and self.device == "cuda"
                    and getattr(self, "_resident_owner", None) ==
                    (threading.get_ident(), torch.cuda.current_stream().cuda_stream))

        @torch.inference_mode()
        def process_rgb_tensor(self, rgb):
            """RGB uint8 CHW -> RGB uint8 CHW, on the owning CUDA stream."""
            if not self.resident_ready():
                raise RuntimeError("GPEN resident graph not ready on this stream")
            if (rgb.dtype != torch.uint8 or rgb.device.type != "cuda" or
                    tuple(rgb.shape) != (3, self.resolution, self.resolution)):
                raise ValueError("Unexpected resident GPEN input")
            with self._graph_lock:
                graph, static_input, static_output = self._graph
                img_t = rgb.float().div(255.0)
                if self.is_norm:
                    img_t = (img_t - 0.5) / 0.5
                static_input.copy_(img_t.unsqueeze(0))
                graph.replay()
                output = static_output[0]
                if self.is_norm:
                    output = output * 0.5 + 0.5
                # Own the returned allocation; never expose graph staging memory.
                return (output.float().clamp(0, 1) * 255.0).byte()

    FluxGraphFaceGAN.__name__ = "FaceGAN"
    return FluxGraphFaceGAN


def activate(fe_module):
    """Layer the FLUXTRIX extensions over the acquired upstream GPEN module.

    Returns "native" when the tree already carries the historical FLUXFORM-
    patched implementation (private builds predating the upstream-acquisition
    architecture), "adapted" when pristine upstream files were extended at
    runtime, or "absent" when no usable implementation is present.
    """
    base_enhancement = getattr(fe_module, "FaceEnhancement", None)
    base_gan = getattr(fe_module, "FaceGAN", None)
    if base_enhancement is None or base_gan is None:
        return "absent"
    if hasattr(base_gan, "prepare_graph") and hasattr(base_gan, "process_rgb_tensor"):
        return "native"

    import inspect
    ctor_params = inspect.signature(base_enhancement.__init__).parameters
    if "defer_detector" in ctor_params:
        # Patched implementation without the graph methods is not a supported
        # configuration; refuse to guess at its semantics.
        raise RuntimeError("Unsupported GPEN implementation variant in this tree")

    flux_gan = _port_face_gan(base_gan)

    class FluxFaceEnhancement(base_enhancement):
        def __init__(self, *args, defer_detector=False, **kwargs):
            if defer_detector:
                real = fe_module.RetinaFaceDetection

                def lazy_ctor(*dargs, **dkwargs):
                    return _LazyRetinaFace(real, dargs, dkwargs)

                fe_module.RetinaFaceDetection = lazy_ctor
                try:
                    super().__init__(*args, **kwargs)
                finally:
                    fe_module.RetinaFaceDetection = real
            else:
                super().__init__(*args, **kwargs)

        def prepare_detector(self):
            detector = self.facedetector
            if isinstance(detector, _LazyRetinaFace):
                return detector.materialize()
            return detector

    FluxFaceEnhancement.__name__ = "FaceEnhancement"

    fe_module.FaceGAN = flux_gan
    fe_module.FaceEnhancement = FluxFaceEnhancement
    return "adapted"
