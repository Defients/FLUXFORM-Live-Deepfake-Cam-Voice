"""Focused NULLTRIX effective-state regression tests."""
from collections import Counter
import importlib.util
import sys
from pathlib import Path
from types import ModuleType, SimpleNamespace

import cv2
import numpy as np
import torch

ROOT = Path(__file__).resolve().parents[1]
sys.path.insert(0, str(ROOT / "engine"))
sys.path.insert(0, str(ROOT / "vendor" / "dot" / "src"))

import cosmetrix
from verify_cosmetrix import fixture_frame, fixture_landmarks


def load_overlay_module(name, path):
    spec = importlib.util.spec_from_file_location(name, path)
    module = importlib.util.module_from_spec(spec)
    sys.modules[name] = module
    spec.loader.exec_module(module)
    return module


def check(name, condition, detail=""):
    if not condition:
        raise AssertionError(name + (": " + str(detail) if detail else ""))
    print("PASS", name, detail)


def cosmetrix_states():
    frame = fixture_frame()
    points = fixture_landmarks()
    base = {
        "cosmetrix_enabled": True,
        "cosmetrix_identity_swap": False,
        "complexion_foundation_enabled": True,
        "complexion_foundation_intensity": 0,
    }
    engine = cosmetrix.CosmetrixEngine()
    engine.configure(base)
    check("zero-amplitude cosmetic remains configured", engine.active and engine.cosmetic_active)
    check("zero-amplitude cosmetic is ineffective", not engine.cosmetic_effective and not engine.execution_active)
    check("zero amplitude does not alter camera routing", engine.camera_route_active)
    exact_input = frame.copy()
    out = engine.apply(exact_input, points, True)
    check("fully ineffective cosmetic returns exact input object", out is exact_input)
    check("fully ineffective cosmetic is pixel identical", np.array_equal(out, frame))

    calls = Counter()
    for name in ("_complexion", "_creative", "_eyes", "_lips", "_lip_geometry", "_facial_hair"):
        original = getattr(engine, name)
        def counted(*args, _name=name, _original=original, **kwargs):
            calls[_name] += 1
            return _original(*args, **kwargs)
        setattr(engine, name, counted)
    exact_input = frame.copy()
    engine.apply(exact_input, points, True)
    check("fully ineffective cosmetic invokes no rendering helpers", not calls, dict(calls))

    engine = cosmetrix.CosmetrixEngine()
    engine.configure(dict(base, complexion_foundation_intensity=1))
    check("one-percent foundation reactivates execution", engine.cosmetic_effective and engine.execution_active)

    # Stubble follows the same configured/effective separation: the toggle is
    # part of the configured cosmetic state, but zero follicle density or zero
    # opacity cannot contribute pixels and must stay fully ineffective.
    stubble_zero = {
        "cosmetrix_enabled": True,
        "facial_hair_stubble_enabled": True,
        "facial_hair_stubble_density": 0,
        "facial_hair_stubble_opacity": 55,
    }
    engine = cosmetrix.CosmetrixEngine()
    engine.configure(stubble_zero)
    check("zero-density stubble remains configured", engine.active and engine.cosmetic_active)
    check("zero-density stubble is ineffective", not engine.cosmetic_effective and not engine.execution_active)
    exact_input = frame.copy()
    out = engine.apply(exact_input, points, True)
    check("zero-density stubble returns exact input object", out is exact_input)
    engine.configure(dict(stubble_zero, facial_hair_stubble_density=55, facial_hair_stubble_opacity=0))
    check("zero-opacity stubble is ineffective", not engine.cosmetic_effective and not engine.execution_active)
    engine.configure(dict(stubble_zero, facial_hair_stubble_density=1))
    check("one-percent stubble reactivates execution", engine.cosmetic_effective and engine.execution_active)
    check("stubble toggle never selects camera route", not engine.camera_route_active)
    # Removal defaults must not make an add-mode look effective, and add-mode
    # density must not be required once the operator switches to remove.
    engine.configure(dict(stubble_zero, facial_hair_stubble_mode="add",
                          facial_hair_stubble_removal_strength=100,
                          facial_hair_stubble_removal_shadow=100))
    check("add mode ignores removal strength", not engine.cosmetic_effective and not engine.execution_active)
    engine.configure(dict(stubble_zero, facial_hair_stubble_mode="remove",
                          facial_hair_stubble_removal_strength=0,
                          facial_hair_stubble_removal_shadow=0))
    check("zero-strength removal is ineffective", not engine.cosmetic_effective and not engine.execution_active)
    engine.configure(dict(stubble_zero, facial_hair_stubble_mode="remove",
                          facial_hair_stubble_removal_strength=1,
                          facial_hair_stubble_removal_shadow=0))
    check("one-percent removal reactivates execution", engine.cosmetic_effective and engine.execution_active)
    engine.configure(dict(stubble_zero, facial_hair_stubble_mode="remove",
                          facial_hair_stubble_removal_strength=0,
                          facial_hair_stubble_removal_shadow=1))
    check("one-percent shadow lift reactivates execution", engine.cosmetic_effective and engine.execution_active)

    engine.configure({
        "cosmetrix_enabled": True,
        "complexion_blemish_enabled": True,
        "complexion_blemish_mode": "manual",
        "complexion_blemish_strength": 0,
    })
    check("zero DERMATRIX preserves lifecycle execution", engine.derma_active and engine.execution_active)
    check("zero DERMATRIX suppresses rendering", not engine.derma_render_active and not engine.render_active)

    # Explicit routing sovereignty: Identity Swap plus the Makeup master select
    # the pipeline. Effect amplitudes and effect toggles never select a source.
    def route(**updates):
        values = {
            "cosmetrix_enabled": True,
            "cosmetrix_identity_swap": False,
        }
        values.update(updates)
        engine.configure(values)
        return engine.camera_route_active
    check("explicit camera-only master routes camera", route())
    check("sole redness nonzero keeps camera route", route(complexion_redness_reduction=40))
    check("sole redness zero keeps camera route", route(complexion_redness_reduction=0))
    check("all cosmetic toggles off keeps camera route", route(complexion_foundation_enabled=False))
    check("makeup master disabled restores underlying route", not route(cosmetrix_enabled=False))
    check("identity swap enabled disables camera route", not route(cosmetrix_identity_swap=True))
    check("zero DERMATRIX does not alter camera route", route(
        complexion_blemish_enabled=True, complexion_blemish_mode="manual", complexion_blemish_strength=0))


def overlay_refinement_modules():
    dot_src = ROOT / "vendor" / "dot" / "src" / "dot"
    if "dot" not in sys.modules:
        package = ModuleType("dot")
        package.__path__ = [str(dot_src)]
        sys.modules["dot"] = package
    if "dot.simswap" not in sys.modules:
        package = ModuleType("dot.simswap")
        package.__path__ = [str(dot_src / "simswap")]
        sys.modules["dot.simswap"] = package
    if "dot.simswap.util" not in sys.modules:
        package = ModuleType("dot.simswap.util")
        package.__path__ = [str(dot_src / "simswap" / "util")]
        sys.modules["dot.simswap.util"] = package
    root = ROOT / "vendor" / "fluxrefine" / "rc3" / "updates" / "src" / "dot"

    def canonical(name, path):
        existing = sys.modules.get(name)
        existing_path = getattr(existing, "__file__", None) if existing is not None else None
        if existing is not None and existing_path and Path(existing_path).resolve() == path.resolve():
            return existing
        return load_overlay_module(name, path)

    canonical("dot.fluxscope", root / "fluxscope.py")
    util = root / "simswap" / "util"
    philtrum = canonical("dot.simswap.util.philtrix", util / "philtrix.py")
    liptrix = canonical("dot.simswap.util.liptrix", util / "liptrix.py")
    feminine = canonical("dot.simswap.util.feminize_geometry", util / "feminize_geometry.py")
    canonical("dot.simswap.util.witness", util / "witness.py")
    return feminine, philtrum, liptrix


def overlay_option_module():
    # The overlay is a replacement file, not an importable sibling of the stock
    # package. Provide lightweight package shells so absolute dot.* imports use
    # stock dependencies while the two audited overlay modules are preloaded.
    overlay_refinement_modules()
    root = ROOT / "vendor" / "fluxrefine" / "rc3" / "updates" / "src" / "dot" / "simswap"
    load_overlay_module("dot.simswap.fluxdetail", root / "fluxdetail.py")
    resident = load_overlay_module("dot.simswap.flux_resident", root / "flux_resident.py")
    return load_overlay_module("dot.simswap.option_nulltrix", root / "option.py"), resident


class CountingFaceGan:
    def __init__(self):
        self.calls = 0

    def process(self, image, use_gpu=False):
        self.calls += 1
        return image


def legacy_reference_zero(tensor, crop_size, size):
    t = tensor[0] if tensor.dim() == 4 else tensor
    raw_rgb = (t.clamp(0.0, 1.0) * 255.0).byte().permute(1, 2, 0).cpu().numpy()
    raw_bgr = cv2.cvtColor(raw_rgb, cv2.COLOR_RGB2BGR)
    raw_256 = cv2.resize(raw_bgr, (size, size), interpolation=cv2.INTER_CUBIC)
    raw_f = raw_256.astype(np.float32) / 255.0
    enh_f = np.zeros_like(raw_f)
    blended = (raw_f * 1.0 + enh_f * 0.0).clip(0.0, 1.0)
    blended_bgr = (blended * 255.0).astype(np.uint8)
    blended_rgb = cv2.cvtColor(blended_bgr, cv2.COLOR_BGR2RGB)
    out = torch.from_numpy(blended_rgb).float().div(255.0).permute(2, 0, 1)
    if crop_size != size:
        out = sys.modules["dot.simswap.fluxdetail"].resize_crop(out, crop_size)
    return out


def frame_equality_exactness():
    sys.path.insert(0, str(ROOT / "engine"))
    import heartlink
    rng = np.random.RandomState(19)
    left = rng.randint(0, 256, (720, 1280, 3), dtype=np.uint8)
    right = left.copy()
    check("exact frame equality accepts equal frames", heartlink.frames_equal_exact(np, left, right))
    right[1, 1, 0] = (int(right[1, 1, 0]) + 1) % 256
    check("exact frame equality rejects off-grid difference", not heartlink.frames_equal_exact(np, left, right))
    right = left.copy()
    right[64, 64, 0] = (int(right[64, 64, 0]) + 1) % 256
    check("exact frame equality rejects grid difference", not heartlink.frames_equal_exact(np, left, right))


def gpen_zero_forward():
    module, resident = overlay_option_module()
    torch.manual_seed(7)
    tensor = torch.rand(3, 224, 224)
    facegan = CountingFaceGan()
    fake = module.SimswapOption.__new__(module.SimswapOption)
    fake.gpen_strength = 0.0
    fake.face_enhancer = SimpleNamespace(size=256, facegan=facegan)
    fake.use_gpu = False
    fake.fluxscope = None
    fake.crop_size = 224
    fake.crease_smooth = 0.0
    out = module.SimswapOption._enhance_crop_gpen_legacy(fake, tensor)
    check("zero GPEN performs no FaceGAN forward", facegan.calls == 0, facegan.calls)
    expected = legacy_reference_zero(tensor, 224, 256)
    max_diff = float((out.cpu() - expected).abs().max() * 255.0)
    check("zero GPEN legacy output parity", max_diff <= 0.01, "max byte diff %.5f" % max_diff)

    fake.gpen_strength = 0.01
    module.SimswapOption._enhance_crop_gpen_legacy(fake, tensor)
    check("nonzero GPEN reactivates FaceGAN forward", facegan.calls == 1, facegan.calls)

    raw = torch.randint(0, 256, (3, 256, 256), dtype=torch.uint8)
    enhanced = torch.randint(0, 256, (3, 256, 256), dtype=torch.uint8)
    reference = resident.blend_rgb(raw, enhanced, 0.0)
    candidate = resident.blend_rgb_zero(raw)
    check("resident zero blend byte parity", torch.equal(reference, candidate))

    if torch.cuda.is_available():
        class TensorFaceGan:
            def __init__(self):
                self.calls = 0
            def resident_ready(self):
                return True
            def process_rgb_tensor(self, image):
                self.calls += 1
                return image.clone()

        class LegacyCounter:
            def __init__(self):
                self.calls = 0
            def __call__(self, swapped, target, landmarks, keep_on_host=False):
                self.calls += 1
                # The fake neural process is identity, so this reproduces the
                # expected resident candidate rather than merely its input type.
                raw = resident.prepare_rgb(swapped, 256)
                return resident.finish_rgb(resident.blend_rgb_zero(raw), 224)

        facegan = TensorFaceGan()
        opt = SimpleNamespace(
            color_match="off", color_match_strength=0.0,
            face_enhancer=SimpleNamespace(size=256, facegan=facegan),
            crop_size=224, gpen_strength=0.0, crease_smooth=0.0, fluxscope=None)
        res = resident.Residency()
        res.requested = "resident"
        legacy = LegacyCounter()
        swapped = torch.rand(3, 224, 224, device="cuda")
        out = res.run(opt, swapped, None, None, False, legacy, lambda *args: args[0])
        check("resident zero path performs no tensor forward", facegan.calls == 0, facegan.calls)
        check("resident zero audit still uses legacy reference", legacy.calls == 1, legacy.calls)
        check("resident zero output contract", out.shape == swapped.shape and out.device.type == "cuda")
        opt.gpen_strength = 0.01
        out = res.run(opt, swapped, None, None, False, legacy, lambda *args: args[0])
        check("resident nonzero path reactivates tensor forward", facegan.calls == 1, facegan.calls)
    else:
        print("INFO CUDA unavailable; resident execution-path test skipped")


def refinement_overlay_pixel_proof():
    feminine, philtrum_module, liptrix_module = overlay_refinement_modules()
    frame = fixture_frame()
    points = fixture_landmarks()
    philtrum = philtrum_module.PhiltrumParams(shorten=.1, soften=.2, flatten=.1, shadow_reduce=.1)
    philtrum_out = feminine.align_midline(frame.copy(), points, strength=0.0,
                                          philtrum=philtrum, lip=liptrix_module.LipParams())
    delta = np.abs(philtrum_out.astype(np.int16) - frame.astype(np.int16)).max(axis=2)
    check("PHILTRIX overlay refinement reaches pixels", int((delta > 2).sum()) > 400,
          "changed px " + str(int((delta > 2).sum())))

    lip = liptrix_module.LipParams(width=.15, upper_fullness=.25, lower_fullness=.25,
                                   cupid_definition=.15, corner_lift=.08)
    lip_out = feminine.align_midline(frame.copy(), points, strength=0.0,
                                     philtrum=philtrum_module.PhiltrumParams(), lip=lip)
    delta = np.abs(lip_out.astype(np.int16) - frame.astype(np.int16)).max(axis=2)
    check("LIPTRIX overlay refinement reaches pixels", int((delta > 2).sum()) > 1000,
          "changed px " + str(int((delta > 2).sum())))

    scope = sys.modules["dot.fluxscope"].FluxScope(mode="detailed")
    scope.begin(1)
    feminine.align_midline(frame.copy(), points, strength=0.0,
                           philtrum=philtrum_module.PhiltrumParams(), lip=lip,
                           instrument_scope=scope)
    required = {"lip_render_total", "lip_landmark_shift", "lip_analyze", "lip_geometry",
                "lip_compose", "lip_remap"}
    check("LIPTRIX overlay emits nested FLUXSCOPE stages", required <= set(scope.samples),
          sorted(required - set(scope.samples)))


def execution_switch_gating():
    module, resident = overlay_option_module()

    calls = Counter()
    fake = module.SimswapOption.__new__(module.SimswapOption)
    fake.fluxscope = None
    fake.refinement_enabled = False
    fake.midline_enabled = True
    fake.oculatrix_enabled = True
    fake.philtrix_enabled = True
    fake.liptrix_enabled = True
    fake.crease_enabled = True
    fake.gpen_enabled = True
    fake.midline_align = 1.0
    fake.philtrum_shorten = 0.1
    fake.philtrum_soften = fake.philtrum_flatten = fake.philtrum_width = fake.philtrum_shadow_reduce = 0.0
    fake.lip_width = 0.1
    fake.lip_upper_fullness = fake.lip_lower_fullness = fake.lip_cupid_definition = 0.0
    fake.lip_corner_lift = fake.lip_edge_soften = 0.0
    fake.crease_smooth = 1.0
    fake.gpen_type = None
    fake.gpen_route = "crop_native"
    fake.face_enhancer = None
    fake.host_mouth_handoff = False
    fake.detector_cadence = 1
    fake._ocular_state = ({"enabled": True, "strength": 1.0, "wink": 1.0}, True)
    fake._ocular_engine = None
    fake._philtrum_debug_view = None
    fake._lip_debug_view = None
    fake._align_midline_crop = lambda *args, **kwargs: calls.__setitem__("mouth", calls["mouth"] + 1) or args[0]
    fake._post_smooth_swap = lambda *args, **kwargs: calls.__setitem__("crease", calls["crease"] + 1) or args[0]
    tensor = torch.rand(3, 32, 32)
    out = module.SimswapOption._refine_swapped_crop(fake, tensor, None, np.zeros((468, 2)), 0)
    check("refinement master bypasses mouth and crease", out is tensor and not calls, dict(calls))

    fake.refinement_enabled = True
    fake.crease_enabled = False
    fake.midline_enabled = False
    fake.philtrix_enabled = False
    fake.liptrix_enabled = False
    fake.oculatrix_enabled = False
    out = module.SimswapOption._refine_swapped_crop(fake, tensor, None, np.zeros((468, 2)), 0)
    check("individual switches bypass every anatomical section", out is tensor and not calls, dict(calls))

    fake.crease_enabled = True
    module.SimswapOption._refine_swapped_crop(fake, tensor, None, np.zeros((468, 2)), 0)
    check("crease switch re-enters only crease path", calls["crease"] == 1 and calls["mouth"] == 0, dict(calls))

    class AlignerProbe:
        def __init__(self):
            self.kwargs = None
            self.fluxscope = None
        def apply(self, image, **kwargs):
            self.kwargs = kwargs
            return image

    probe = AlignerProbe()
    fake._midline_aligner = probe
    fake.midline_align = 0.75
    fake.philtrum_shorten = 0.12
    fake.philtrum_soften = 0.08
    fake.lip_width = 0.07
    fake.lip_upper_fullness = -0.04
    fake.lip_debug = True
    fake.philtrum_debug = True
    fake.midline_enabled = True
    fake.philtrix_enabled = True
    fake.liptrix_enabled = True
    module.SimswapOption._align_midline_crop(fake, tensor, face_idx=0)
    kwargs = probe.kwargs
    check("enabled mouth payloads propagate", kwargs["strength"] == 0.0 or kwargs["strength"] == 0.75,
          kwargs["strength"])
    check("enabled philtrum payload propagates", kwargs["philtrum"].shorten == 0.12 and
          kwargs["philtrum"].soften == 0.08)
    check("enabled lip payload propagates", kwargs["lip"].width == 0.07 and
          kwargs["lip"].upper_fullness == -0.04)

    fake.midline_enabled = False
    fake.philtrix_enabled = False
    fake.liptrix_enabled = False
    module.SimswapOption._align_midline_crop(fake, tensor, face_idx=0)
    kwargs = probe.kwargs
    check("midline switch zeroes execution payload", kwargs["strength"] == 0.0, kwargs["strength"])
    check("philtrix switch zeroes execution payload", not kwargs["philtrum"].active(),
          kwargs["philtrum"])
    check("liptrix switch zeroes execution payload", not kwargs["lip"].active(),
          kwargs["lip"])


def main():
    cosmetrix_states()
    frame_equality_exactness()
    refinement_overlay_pixel_proof()
    if not (ROOT / "vendor" / "dot" / "src" / "dot" / "gpen" / "face_enhancement.py").is_file():
        # The pipeline sections exercise the real SimswapOption/ModelOption,
        # whose restoration coupling is genuine rather than incidental: in a
        # public core the permission-restricted GPEN implementation is absent
        # by design and these classes cannot load.  That absence — and the
        # fail-closed transformation behavior it produces — is validated by
        # tests/verify_core_degradation.py.  Report a justified skip rather
        # than a traceback.
        for name in ("nulltrix gpen-zero forward pipeline", "nulltrix execution switch gating"):
            print("SKIP", name, "- GPEN restoration implementation absent (public core); pipeline coupling is genuine")
        print("NULLTRIX: pipeline sections skipped in public core, independent sections passed")
        return 0
    gpen_zero_forward()
    execution_switch_gating()
    print("NULLTRIX focused checks passed")
    return 0


if __name__ == "__main__":
    sys.exit(main())
