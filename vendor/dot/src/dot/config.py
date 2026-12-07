#!/usr/bin/env python3
"""Typed, validated configuration and presets for the DOT SimSwap + GPEN-256
pipeline. Additive: legacy CLI/config behavior continues to work; these
settings layer on top and are given safe defaults.
"""
from __future__ import annotations

import os
from dataclasses import dataclass, field, asdict
from typing import Optional

def flux_value(key, reference, accelerated):
    """Execution policy is independent of visual presets and their strengths."""
    profile = os.environ.get("DOT_FLUX_PROFILE", "fidelity").lower()
    if profile not in ("fidelity", "equilibrium", "coexist"):
        raise ValueError("DOT_FLUX_PROFILE must be fidelity, equilibrium or coexist")
    value = os.environ.get(key, reference if profile == "fidelity" else accelerated).lower()
    if value not in (reference, accelerated):
        raise ValueError("{} must be {} or {}".format(key, reference, accelerated))
    return value


PRESETS = {
    "natural_live": {
        "capture_w": 1280, "capture_h": 720, "target_fps": 30,
        "max_faces": 1, "detector_cadence": 1,
        # use_mask=False with the elliptical mask is the safe default: parsing
        # is unreliable on many real targets and erodes nose/mouth into holes.
        "use_mask": False, "gpen_route": "crop_native", "gpen_strength": 0.5,
        # color matching is off by default: it can shift skin tones
        # aggressively when source and target differ (e.g. painting->photo).
        "color_match": "off", "stabilize": True,
        "disclosure": False, "fp16": False,
        # perioral crease smoothing: removes philtrum / nasolabial / lip-side
        # crease troughs before SimSwap and damps GPEN-sharpened lines after.
        "crease_smooth": 0.65,
        # threaded_pipeline=False: MediaPipe's persistent FaceMesh is not
        # thread-safe and silently fails to detect faces when called from a
        # worker thread. Keep inference on the main thread for reliability.
        "threaded_pipeline": False,
    },
    "quality_live": {
        "capture_w": 1920, "capture_h": 1080, "target_fps": 30,
        "max_faces": 1, "detector_cadence": 1,
        "use_mask": False, "gpen_route": "crop_native", "gpen_strength": 0.6,
        "color_match": "off", "stabilize": True,
        "disclosure": False, "fp16": False,
        "crease_smooth": 0.65,
        "threaded_pipeline": False,
    },
    "low_light": {
        "capture_w": 1280, "capture_h": 720, "target_fps": 30,
        "max_faces": 1, "detector_cadence": 1,
        "use_mask": False, "gpen_route": "crop_native", "gpen_strength": 0.4,
        "color_match": "off", "stabilize": True,
        "disclosure": False, "fp16": False,
        "crease_smooth": 0.65,
        "threaded_pipeline": False,
    },
    "fast_live": {
        "capture_w": 1280, "capture_h": 720, "target_fps": 30,
        "max_faces": 1, "detector_cadence": 2,
        "use_mask": False, "gpen_route": "crop_native", "gpen_strength": 0.35,
        "color_match": "off", "stabilize": True,
        "disclosure": False, "fp16": False,
        "crease_smooth": 0.65,
        "threaded_pipeline": False,
    },
}


@dataclass
class PipelineSettings:
    # identity / engine
    preset: str = "natural_live"
    crop_size: int = 224  # standard SimSwap; 512 is HQ and out of scope here
    gpen_type: Optional[str] = "gpen_256"
    gpen_route: str = "crop_native"  # "crop_native" | "full_frame"
    gpen_strength: float = 0.6  # 0..1 blend of GPEN-restored vs raw swapped crop
    fp16: bool = False  # fp16 autocast (evaluated slower on this path; off by default)
    use_mask: bool = True  # BiSeNet parsing mask
    # capture / output
    capture_w: int = 1280
    capture_h: int = 720
    target_fps: int = 30
    preview_w: int = 1280
    preview_h: int = 720
    # detection / tracking
    max_faces: int = 1
    detector_cadence: int = 1  # full detection every N frames (1 = every frame)
    det_confidence: float = 0.5
    # temporal stabilization (geometry/mask params only; never face pixels)
    stabilize: bool = True
    stab_min_cutoff: float = 1.5
    stab_beta: float = 0.02
    # compositing
    color_match: str = "subtle"  # "off" | "subtle" | "adaptive"
    color_match_strength: float = 0.5  # 0..1
    feather_frac: float = 0.06  # mask feather as fraction of face size
    # geometric feminization warp (pixel-space, applied to composited frame;
    # fractions of face dimensions, 0 = off — see simswap/util/feminize_geometry.py)
    jaw_narrow: float = 0.0
    neck_thin: float = 0.0
    chin_lift: float = 0.0
    face_compress: float = 0.0
    face_scale: float = 0.0
    # post-swap midline correction on the aligned crop (0=off, 1=full).
    # Frontal faces only: slides the philtrum and mouth under the nose.
    # The nasal bridge is not warped. Capped at 6% of the eye distance —
    # see simswap/util/feminize_geometry.py align_midline.
    midline_align: float = 1.0
    # perioral crease smoothing strength (0=off, 1=max). Applied pre-swap on
    # the aligned target crop and post-swap on the swapped/enhanced crop —
    # see simswap/util/crease_smooth.py
    crease_smooth: float = 0.65
    # PHILTRIX. Zero keeps the pre-philtrum image. Ranges are enforced in
    # validate(). Width is signed. See simswap/util/philtrix.py.
    philtrum_shorten: float = 0.0
    philtrum_soften: float = 0.0
    philtrum_flatten: float = 0.0
    philtrum_width: float = 0.0
    philtrum_shadow_reduce: float = 0.0
    philtrum_debug: bool = False
    # LIPTRIX. Zero preserves the mouth. Fullness and width are signed.
    # See simswap/util/liptrix.py.
    lip_width: float = 0.0
    lip_upper_fullness: float = 0.0
    lip_lower_fullness: float = 0.0
    lip_cupid_definition: float = 0.0
    lip_corner_lift: float = 0.0
    lip_edge_soften: float = 0.0
    lip_debug: bool = False
    # DERMATRIX. Disabled unless derma_enabled is set. Sizes are fractions
    # of face width (max_spot_size) or of zone area (max_coverage).
    # See simswap/util/derma.py. Arms and hands are accepted and ignored.
    derma_enabled: bool = False
    derma_mode: str = "hybrid"
    derma_auto_detect: bool = True
    derma_manual_targets: bool = True
    derma_mole_remove: float = 0.0
    derma_freckle_remove: float = 0.0
    derma_acne_remove: float = 0.0
    derma_spot_remove: float = 0.0
    derma_detection_sensitivity: float = 0.65
    derma_confidence_threshold: float = 0.80
    derma_max_spot_size: float = 0.025
    derma_min_persistence: int = 8
    derma_texture_preserve: float = 0.90
    derma_color_match: float = 0.95
    derma_lighting_preserve: float = 0.95
    derma_edge_feather: float = 0.15
    derma_max_coverage: float = 0.03
    derma_temporal_stability: float = 0.85
    derma_tracking_confidence: float = 0.75
    derma_reacquire: bool = True
    derma_face: bool = True
    derma_neck: bool = True
    derma_chest: bool = True
    derma_arms: bool = False
    derma_hands: bool = False
    derma_protect_lips: bool = True
    derma_protect_eyes: bool = True
    derma_protect_eyebrows: bool = True
    derma_protect_hair: bool = True
    derma_protect_nostrils: bool = True
    derma_protect_facial_hair: bool = True
    derma_protect_tattoos: bool = True
    derma_protect_clothing: bool = True
    derma_debug: bool = False
    # TRACHEATRIX. Off unless trachea_enabled. Strength 0 skips that term.
    # Region width/height are fractions of the neck, not a strength.
    # See simswap/util/trachea.py.
    trachea_enabled: bool = False
    trachea_mode: str = "hybrid"
    trachea_projection_reduce: float = 0.0
    trachea_contour_smooth: float = 0.0
    trachea_shadow_reduce: float = 0.0
    trachea_highlight_reduce: float = 0.0
    trachea_texture_preserve: float = 0.95
    trachea_region_width: float = 0.25
    trachea_region_height: float = 0.30
    trachea_vertical_offset: float = 0.0
    trachea_horizontal_offset: float = 0.0
    trachea_edge_feather: float = 0.35
    trachea_tracking_confidence: float = 0.80
    trachea_temporal_stability: float = 0.90
    trachea_auto_reacquire: bool = True
    trachea_swallow_protect: bool = True
    trachea_speech_protect: bool = True
    trachea_motion_attenuation: float = 0.65
    trachea_pose_adaptive: bool = True
    trachea_frontal_strength: float = 1.0
    trachea_oblique_strength: float = 0.85
    trachea_profile_strength: float = 0.75
    trachea_protect_jaw: bool = True
    trachea_protect_clothing: bool = True
    trachea_protect_background: bool = True
    trachea_debug: bool = False
    # LIMBTRIX. Off unless limb_enabled. Widths are fractions of the local
    # limb, not of the frame. See simswap/util/limbtrix.py.
    limb_enabled: bool = False
    limb_left_arm: bool = True
    limb_right_arm: bool = True
    limb_upper_arm: bool = True
    limb_forearm: bool = True
    limb_wrist: bool = True
    limb_shoulder: bool = False
    limb_upper_arm_thin: float = 0.10
    limb_forearm_thin: float = 0.12
    limb_wrist_thin: float = 0.05
    limb_shoulder_narrow: float = 0.0
    limb_muscle_contour_reduce: float = 0.15
    limb_contour_smooth: float = 0.25
    limb_vein_reduce: float = 0.35
    limb_hair_reduce: float = 0.25
    limb_muscle_shadow_reduce: float = 0.30
    limb_muscle_highlight_reduce: float = 0.15
    limb_texture_preserve: float = 0.95
    limb_skin_color_match: float = 0.0
    limb_tracking_confidence: float = 0.80
    limb_temporal_stability: float = 0.85
    limb_motion_adaptive: bool = True
    limb_motion_attenuation: float = 0.60
    limb_auto_reacquire: bool = True
    limb_joint_protect: bool = True
    limb_hand_protect: bool = True
    limb_clothing_protect: bool = True
    limb_tattoo_protect: bool = True
    limb_background_protect: bool = True
    limb_background_mode: str = "auto"
    limb_background_confidence: float = 0.85
    limb_debug: bool = False
    limb_compare: str = "off"
    limb_skin_pick: bool = False
    # VOIDPLATE. Off unless voidplate_enabled. In memory unless persist is set.
    # See simswap/util/voidplate.py.
    voidplate_enabled: bool = False
    voidplate_mode: str = "clean_plate"
    voidplate_auto_update: bool = True
    voidplate_update_confidence: float = 0.98
    voidplate_update_rate: float = 0.02
    voidplate_motion_protect: bool = True
    voidplate_exposure_match: bool = True
    voidplate_registration: bool = True
    voidplate_edge_feather: float = 0.15
    voidplate_local_inpaint: bool = True
    voidplate_max_inpaint_distance: int = 8
    voidplate_reconstruction_confidence: float = 0.85
    voidplate_persist: bool = False
    voidplate_debug: bool = False
    voidplate_virtual_path: str = ""
    voidplate_calibrating: bool = False
    ocular: dict = field(default_factory=dict)
    # diagnostics
    debug_overlay: bool = False
    profile: bool = False
    # architecture
    threaded_pipeline: bool = True  # decouple inference from presentation

    def validate(self) -> "PipelineSettings":
        from .ocular_settings import resolve
        self.ocular = resolve(self.ocular)
        if self.crop_size not in (224, 512):
            raise ValueError(f"crop_size must be 224 (standard) or 512 (HQ); got {self.crop_size}")
        if self.gpen_type not in (None, "gpen_256", "gpen_512"):
            raise ValueError(f"gpen_type must be None|gpen_256|gpen_512; got {self.gpen_type}")
        if self.gpen_route not in ("crop_native", "full_frame"):
            raise ValueError(f"gpen_route must be crop_native|full_frame; got {self.gpen_route}")
        if not (0.0 <= self.gpen_strength <= 1.0):
            raise ValueError(f"gpen_strength must be 0..1; got {self.gpen_strength}")
        if not (1 <= self.max_faces <= 2):
            raise ValueError(f"max_faces must be 1 or 2; got {self.max_faces}")
        if self.detector_cadence < 1:
            raise ValueError(f"detector_cadence must be >= 1; got {self.detector_cadence}")
        if self.color_match not in ("off", "subtle", "adaptive"):
            raise ValueError(f"color_match must be off|subtle|adaptive; got {self.color_match}")
        if not (0.0 <= self.color_match_strength <= 1.0):
            raise ValueError(f"color_match_strength must be 0..1; got {self.color_match_strength}")
        if not (0.0 <= self.feather_frac <= 0.25):
            raise ValueError(f"feather_frac must be 0..0.25; got {self.feather_frac}")
        # GPEN-512 with crop_size 224 is incompatible (different generator)
        if self.gpen_type == "gpen_512" and self.crop_size != 512:
            raise ValueError("gpen_512 requires crop_size 512 (HQ path); use gpen_256 for 224")
        for f in ("jaw_narrow", "neck_thin", "chin_lift", "face_compress",
                  "face_scale", "crease_smooth", "midline_align"):
            v = getattr(self, f)
            if not (0.0 <= v <= 1.0):
                raise ValueError(f"{f} must be 0..1; got {v}")
        ranges = {
            "philtrum_shorten": (0.0, 0.20),
            "philtrum_soften": (0.0, 0.50),
            "philtrum_flatten": (0.0, 0.40),
            "philtrum_width": (-0.15, 0.15),
            "philtrum_shadow_reduce": (0.0, 0.50),
            "lip_width": (-0.15, 0.15),
            "lip_upper_fullness": (-0.25, 0.25),
            "lip_lower_fullness": (-0.25, 0.25),
            "lip_cupid_definition": (-0.15, 0.15),
            "lip_corner_lift": (-0.08, 0.08),
            "lip_edge_soften": (0.0, 0.30),
            "derma_mole_remove": (0.0, 1.0),
            "derma_freckle_remove": (0.0, 1.0),
            "derma_acne_remove": (0.0, 1.0),
            "derma_spot_remove": (0.0, 1.0),
            "derma_detection_sensitivity": (0.0, 1.0),
            "derma_confidence_threshold": (0.0, 1.0),
            "derma_max_spot_size": (0.005, 0.08),
            "derma_texture_preserve": (0.0, 1.0),
            "derma_color_match": (0.0, 1.0),
            "derma_lighting_preserve": (0.0, 1.0),
            "derma_edge_feather": (0.0, 0.50),
            "derma_max_coverage": (0.001, 0.15),
            "derma_temporal_stability": (0.0, 0.98),
            "derma_tracking_confidence": (0.0, 1.0),
            "trachea_projection_reduce": (0.0, 1.0),
            "trachea_contour_smooth": (0.0, 1.0),
            "trachea_shadow_reduce": (0.0, 1.0),
            "trachea_highlight_reduce": (0.0, 1.0),
            "trachea_texture_preserve": (0.0, 1.0),
            "trachea_region_width": (0.05, 1.0),
            "trachea_region_height": (0.05, 1.0),
            "trachea_vertical_offset": (-0.30, 0.30),
            "trachea_horizontal_offset": (-0.30, 0.30),
            "trachea_edge_feather": (0.0, 1.0),
            "trachea_tracking_confidence": (0.0, 1.0),
            "trachea_temporal_stability": (0.0, 1.0),
            "trachea_motion_attenuation": (0.0, 1.0),
            "trachea_frontal_strength": (0.0, 1.0),
            "trachea_oblique_strength": (0.0, 1.0),
            "trachea_profile_strength": (0.0, 1.0),
            "limb_upper_arm_thin": (0.0, 0.30),
            "limb_forearm_thin": (0.0, 0.30),
            "limb_wrist_thin": (0.0, 0.15),
            "limb_shoulder_narrow": (0.0, 0.15),
            "limb_muscle_contour_reduce": (0.0, 1.0),
            "limb_contour_smooth": (0.0, 1.0),
            "limb_vein_reduce": (0.0, 1.0),
            "limb_hair_reduce": (0.0, 1.0),
            "limb_muscle_shadow_reduce": (0.0, 1.0),
            "limb_muscle_highlight_reduce": (0.0, 1.0),
            "limb_texture_preserve": (0.0, 1.0),
            "limb_skin_color_match": (0.0, 1.0),
            "limb_tracking_confidence": (0.0, 1.0),
            "limb_temporal_stability": (0.0, 0.98),
            "limb_motion_attenuation": (0.0, 1.0),
            "limb_background_confidence": (0.0, 1.0),
            "voidplate_update_confidence": (0.0, 1.0),
            "voidplate_update_rate": (0.0, 0.5),
            "voidplate_edge_feather": (0.0, 1.0),
            "voidplate_reconstruction_confidence": (0.0, 1.0),
        }
        for f, (lo, hi) in ranges.items():
            v = getattr(self, f)
            if not (lo <= v <= hi):
                raise ValueError(f"{f} must be {lo}..{hi}; got {v}")
        if self.derma_mode not in ("hybrid", "manual", "auto"):
            raise ValueError(f"derma_mode must be hybrid|manual|auto; got {self.derma_mode}")
        if self.trachea_mode not in ("hybrid", "manual", "auto"):
            raise ValueError(f"trachea_mode must be hybrid|manual|auto; got {self.trachea_mode}")
        if self.limb_background_mode not in (
            "off", "clean_plate", "adaptive_plate", "local_inpaint", "virtual_background", "auto",
        ):
            raise ValueError(f"limb_background_mode is not a supported mode; got {self.limb_background_mode}")
        if self.limb_compare not in ("off", "split", "geometry", "photo", "plate"):
            raise ValueError(f"limb_compare must be off|split|geometry|photo|plate; got {self.limb_compare}")
        if self.voidplate_mode not in (
            "off", "clean_plate", "adaptive_plate", "local_inpaint", "virtual_background", "auto",
        ):
            raise ValueError(f"voidplate_mode is not a supported mode; got {self.voidplate_mode}")
        if not (1 <= int(self.voidplate_max_inpaint_distance) <= 32):
            raise ValueError(
                f"voidplate_max_inpaint_distance must be 1..32 px; got {self.voidplate_max_inpaint_distance}"
            )
        if not (1 <= int(self.derma_min_persistence) <= 60):
            raise ValueError(f"derma_min_persistence must be 1..60; got {self.derma_min_persistence}")
        return self

    def summary(self) -> str:
        d = asdict(self)
        lines = [f"  {k}: {v}" for k, v in d.items()]
        return "Resolved pipeline settings:\n" + "\n".join(lines)

    def asdict(self) -> dict:
        return asdict(self)


def load_settings(preset: Optional[str] = None, **overrides) -> PipelineSettings:
    """Build validated settings from a preset name plus keyword overrides."""
    s = PipelineSettings()
    if preset:
        if preset not in PRESETS:
            raise ValueError(f"unknown preset '{preset}'; choose from {list(PRESETS)}")
        for k, v in PRESETS[preset].items():
            setattr(s, k, v)
        s.preset = preset
    for k, v in overrides.items():
        if v is not None and hasattr(s, k):
            setattr(s, k, v)
    return s.validate()
