"""Restoration provider loading without a static restricted-source import.

The public core must be importable when the unlicensed GPEN implementation is
absent.  Providers are trusted build-time components only; this module never
loads arbitrary user-supplied Python paths.
"""
import importlib


class RestorationUnavailable(RuntimeError):
    """The selected restoration provider is not present in this source tree."""


def _load_gpen_legacy(size, model, channel_multiplier, narrow, use_gpu, base_dir, defer_detector):
    try:
        module = importlib.import_module("dot.gpen.face_enhancement")
    except ModuleNotFoundError as exc:
        name = getattr(exc, "name", "") or ""
        if name == "dot.gpen" or name.startswith("dot.gpen."):
            raise RestorationUnavailable(
                "GPEN restoration is unavailable in this source tree. The GPEN implementation "
                "is permission-restricted and is not part of the public core. Complete first-run "
                "setup to acquire the upstream restoration provider, or use degraded SimSwap mode."
            ) from exc
        raise
    from . import gpen_upstream
    gpen_upstream.activate(module)
    enhancer = module.FaceEnhancement(
        size=size,
        model=model,
        channel_multiplier=channel_multiplier,
        narrow=narrow,
        use_gpu=use_gpu,
        base_dir=base_dir,
        defer_detector=defer_detector,
    )
    try:
        enhancer.restoration_provider = {
            "id": "gpen-legacy",
            "display_name": "GPEN Legacy",
            "rights_class": "PERMISSION_REQUIRED",
            "crop_native": True,
            "full_frame": True,
        }
    except Exception:
        pass
    return enhancer


def load_restoration_provider(gpen_type=None, gpen_path="saved_models/gpen", use_gpu=True,
                              defer_gpen_detector=False):
    """Construct the configured restoration backend or return None when disabled.

    The legacy configuration keys are intentionally retained for profile and
    command compatibility.  New providers must be added here explicitly after
    rights, quality and performance qualification.
    """
    if not gpen_type:
        return None
    if gpen_type == "gpen_512":
        model = {"name": "GPEN-BFR-512", "size": 512, "channel_multiplier": 2, "narrow": 1}
    elif gpen_type == "gpen_256":
        model = {"name": "GPEN-BFR-256", "size": 256, "channel_multiplier": 1, "narrow": 0.5}
    else:
        raise RestorationUnavailable("Unknown restoration provider type: " + str(gpen_type))
    return _load_gpen_legacy(
        size=model["size"], model=model["name"], channel_multiplier=model["channel_multiplier"],
        narrow=model["narrow"], use_gpu=use_gpu, base_dir=gpen_path,
        defer_detector=defer_gpen_detector)
