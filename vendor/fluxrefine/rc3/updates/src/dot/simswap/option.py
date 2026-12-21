#!/usr/bin/env python3

import copy
import os
import time

import cv2
import numpy as np
import torch
import torch.nn.functional as F
from PIL import Image
from torchvision import transforms

from dot.commons import ModelOption
from dot.fluxscope import run_stage
from dot.config import flux_value
from dot.simswap.fs_model import create_model
from dot.simswap.fluxcore import SimSwapCore, requested_mode
from dot.simswap.flux_resident import Residency
from dot.simswap.mediapipe.face_mesh import FaceMesh
from dot.simswap.parsing_model.model import BiSeNet
from dot.simswap.util.norm import SpecificNorm
from dot.simswap.util.reverse2original import reverse2wholeimage
from dot.simswap import fluxdetail
from dot.simswap.util.util import _totensor
from dot.simswap.util.feminize_geometry import FeminizeGeometryWarper, MidlineAligner
from dot.simswap.util.crease_smooth import (
    project_landmarks_to_crop,
    smooth_swapped_creases,
    smooth_target_creases,
)
from dot.simswap.util.witness import expression_amplitudes, ema, prepare_arcface_input
from dot.stabilize import GeometryStabilizer
from dot.color_match import match_color


class SimswapOption(ModelOption):
    """Extends `ModelOption` and initializes models."""

    def __init__(
        self,
        use_gpu=True,
        use_mask=False,
        crop_size=224,
        gpen_type=None,
        gpen_path=None,
        gpen_route: str = "crop_native",
        gpen_strength: float = 0.6,
        jaw_narrow: float = 0.0,
        neck_thin: float = 0.0,
        chin_lift: float = 0.0,
        face_compress: float = 0.0,
        face_scale: float = 0.0,
        crease_smooth: float = 0.0,
        midline_align: float = 1.0,
    ):
        super(SimswapOption, self).__init__(
            gpen_type=gpen_type,
            use_gpu=use_gpu,
            crop_size=crop_size,
            gpen_path=gpen_path,
            defer_gpen_detector=(gpen_route == "crop_native" and
                                 flux_value("DOT_FLUX_GPEN_LOAD", "eager", "crop") == "crop"),
        )
        # use_mask=True relies on BiSeNet parsing, which can fail/erode
        # nose/mouth on out-of-distribution targets. Default False for robust
        # full-crop paste; hard edges are less jarring than mask holes.
        self.use_mask = bool(use_mask)
        self.fluxscope = None
        self._residency = Residency()
        self.host_mouth_handoff = False  # FLUXBENCH experiment only
        self.matrix_only_target = False  # benchmark only; source embedding still needs its crop
        # gpen_route:
        #   "crop_native" - run GPEN-BFR-256 directly on the swapped aligned
        #     crop before the single paste-back. Reuses SimSwap's detection and
        #     affine transform; skips GPEN's redundant full-frame RetinaFace and
        #     second warp/paste-back. (default, new optimized path)
        #   "full_frame"  - legacy route: SimSwap paste-back first, then GPEN
        #     re-detects the whole frame and pastes back again.
        self.gpen_route = gpen_route
        # gpen_strength: 0..1 blend of GPEN-restored crop vs raw swapped crop.
        # <1 avoids the waxy/over-restored look while keeping GPEN-256 active.
        self.gpen_strength = float(max(0.0, min(1.0, gpen_strength)))
        self.preset = "natural_live"  # overwritten by PipelineSettings when applied
        # temporal geometry stabilization (applied to affine matrices only,
        # never to final face pixels). Lazily created in create_model.
        self.stabilize = True
        self.detector_cadence = 1
        # color matching: LAB-space transfer from target crop to swapped crop
        self.color_match = "subtle"
        self.color_match_strength = 0.5
        # mask feathering
        self.feather_frac = 0.06
        # debug overlay
        self.debug_overlay = False
        # threaded decoupled pipeline (disabled by default: MediaPipe's
        # persistent FaceMesh is not thread-safe)
        self.threaded_pipeline = False
        self._stab: GeometryStabilizer = None
        self._frame_idx = 0
        self._last_mats = None  # cache for detector cadence
        self._last_target_crops = None  # for color_match reference
        # geometric feminization warp (pixel-space, applied to the composited
        # frame after the swap). All values are fractions; 0 = off. Lazily
        # created in create_model when any value is > 0.
        self.jaw_narrow = float(jaw_narrow or 0.0)
        self.neck_thin = float(neck_thin or 0.0)
        self.chin_lift = float(chin_lift or 0.0)
        self.face_compress = float(face_compress or 0.0)
        self.face_scale = float(face_scale or 0.0)
        # post-swap midline correction (nose onto the eye line, philtrum and
        # mouth onto that line). 0 = off. Overwritten by PipelineSettings.
        self.midline_align = float(1.0 if midline_align is None else midline_align)
        # Hard execution switches. They default on for compatibility; a false
        # value bypasses the section regardless of its amplitude settings.
        self.refinement_enabled = True
        self.midline_enabled = True
        self.oculatrix_enabled = True
        self.philtrix_enabled = True
        self.liptrix_enabled = True
        self.crease_enabled = True
        # FLUX//WITNESS observe-only instrumentation. None of this state ever
        # alters a frame, a provenance bit or a publish decision; it exists so
        # telemetry can report what the pipeline already computes.
        # VERIDRIX: cosine similarity of the final swapped crop against the
        # stored source embedding, sampled every witness_cadence frames.
        self.witness_cadence = 8
        self._witness_similarity = None
        self._witness_similarity_ema = None
        self._witness_samples = 0
        self._witness_errors = 0
        # KINETIC (measurement only): similarity-invariant expression ratios
        # of the input mesh every frame, and of the swapped-crop mesh when
        # the midline refinement path already detects one.
        self._expr_input = {"mouth_open": None, "eye_open": None, "brow_raise": None}
        self._expr_input_ema = {"mouth_open": None, "eye_open": None, "brow_raise": None}
        self._expr_input_samples = 0
        self._expr_output = {"mouth_open": None, "eye_open": None, "brow_raise": None}
        self._expr_output_ema = {"mouth_open": None, "eye_open": None, "brow_raise": None}
        self._expr_output_samples = 0
        # HALO: magnitude of the correction the geometry stabilizer applies,
        # in crop-matrix units (translation column and linear part).
        self._strain_t_last = None
        self._strain_t_ema = None
        self._strain_t_max = None
        self._strain_l_last = None
        self._strain_l_ema = None
        self.gpen_enabled = True
        # PHILTRIX. All zero reproduces the pre-philtrum crop. Overwritten
        # by PipelineSettings. Width is signed.
        self.philtrum_shorten = 0.0
        self.philtrum_soften = 0.0
        self.philtrum_flatten = 0.0
        self.philtrum_width = 0.0
        self.philtrum_shadow_reduce = 0.0
        self.philtrum_debug = False
        self._philtrum_debug_view = None
        # LIPTRIX. All zero preserves the current mouth. Width and fullness
        # are signed. Overwritten by PipelineSettings.
        self.lip_width = 0.0
        self.lip_upper_fullness = 0.0
        self.lip_lower_fullness = 0.0
        self.lip_cupid_definition = 0.0
        self.lip_corner_lift = 0.0
        self.lip_edge_soften = 0.0
        self.ocular = {}
        self.ocular_source = "./configs/simswap.yaml"
        self._ocular_engine = None
        self.lip_debug = False
        self._lip_debug_view = None
        # DERMATRIX. Off unless derma_enabled is set. Does not touch the
        # camera buffer; it only sees the already composited frame.
        self.derma_enabled = False
        self.derma_mode = "hybrid"
        self.derma_auto_detect = True
        self.derma_manual_targets = True
        self.derma_mole_remove = 0.0
        self.derma_freckle_remove = 0.0
        self.derma_acne_remove = 0.0
        self.derma_spot_remove = 0.0
        self.derma_detection_sensitivity = 0.65
        self.derma_confidence_threshold = 0.80
        self.derma_max_spot_size = 0.025
        self.derma_min_persistence = 8
        self.derma_texture_preserve = 0.90
        self.derma_color_match = 0.95
        self.derma_lighting_preserve = 0.95
        self.derma_edge_feather = 0.15
        self.derma_max_coverage = 0.03
        self.derma_temporal_stability = 0.85
        self.derma_tracking_confidence = 0.75
        self.derma_reacquire = True
        self.derma_face = True
        self.derma_neck = True
        self.derma_chest = True
        self.derma_arms = False
        self.derma_hands = False
        self.derma_protect_lips = True
        self.derma_protect_eyes = True
        self.derma_protect_eyebrows = True
        self.derma_protect_hair = True
        self.derma_protect_nostrils = True
        self.derma_protect_facial_hair = True
        self.derma_protect_tattoos = True
        self.derma_protect_clothing = True
        self.derma_debug = False
        self.derma_register = False
        self._derma = None
        self._derma_debug_view = None
        # TRACHEATRIX. Off unless trachea_enabled. Does not change neck_thin.
        self.trachea_enabled = False
        self.trachea_mode = "hybrid"
        self.trachea_projection_reduce = 0.0
        self.trachea_contour_smooth = 0.0
        self.trachea_shadow_reduce = 0.0
        self.trachea_highlight_reduce = 0.0
        self.trachea_texture_preserve = 0.95
        self.trachea_region_width = 0.25
        self.trachea_region_height = 0.30
        self.trachea_vertical_offset = 0.0
        self.trachea_horizontal_offset = 0.0
        self.trachea_edge_feather = 0.35
        self.trachea_tracking_confidence = 0.80
        self.trachea_temporal_stability = 0.90
        self.trachea_auto_reacquire = True
        self.trachea_swallow_protect = True
        self.trachea_speech_protect = True
        self.trachea_motion_attenuation = 0.65
        self.trachea_pose_adaptive = True
        self.trachea_frontal_strength = 1.0
        self.trachea_oblique_strength = 0.85
        self.trachea_profile_strength = 0.75
        self.trachea_protect_jaw = True
        self.trachea_protect_clothing = True
        self.trachea_protect_background = True
        self.trachea_debug = False
        self.trachea_register = False
        self._trachea = None
        self._trachea_debug_view = None
        # LIMBTRIX / VOIDPLATE. Both off until enabled. They run on the
        # composited frame and do not rewrite the camera buffer.
        self.limb_enabled = False
        self.limb_left_arm = True
        self.limb_right_arm = True
        self.limb_upper_arm = True
        self.limb_forearm = True
        self.limb_wrist = True
        self.limb_shoulder = False
        self.limb_upper_arm_thin = 0.10
        self.limb_forearm_thin = 0.12
        self.limb_wrist_thin = 0.05
        self.limb_shoulder_narrow = 0.0
        self.limb_muscle_contour_reduce = 0.15
        self.limb_contour_smooth = 0.25
        self.limb_vein_reduce = 0.35
        self.limb_hair_reduce = 0.25
        self.limb_muscle_shadow_reduce = 0.30
        self.limb_muscle_highlight_reduce = 0.15
        self.limb_texture_preserve = 0.95
        self.limb_skin_color_match = 0.0
        self.limb_tracking_confidence = 0.80
        self.limb_temporal_stability = 0.85
        self.limb_motion_adaptive = True
        self.limb_motion_attenuation = 0.60
        self.limb_auto_reacquire = True
        self.limb_joint_protect = True
        self.limb_hand_protect = True
        self.limb_clothing_protect = True
        self.limb_tattoo_protect = True
        self.limb_background_protect = True
        self.limb_background_mode = "auto"
        self.limb_background_confidence = 0.85
        self.limb_debug = False
        self.limb_compare = "off"
        self.limb_skin_pick = False
        self.voidplate_enabled = False
        self.voidplate_mode = "clean_plate"
        self.voidplate_auto_update = True
        self.voidplate_update_confidence = 0.98
        self.voidplate_update_rate = 0.02
        self.voidplate_motion_protect = True
        self.voidplate_exposure_match = True
        self.voidplate_registration = True
        self.voidplate_edge_feather = 0.15
        self.voidplate_local_inpaint = True
        self.voidplate_max_inpaint_distance = 8
        self.voidplate_reconstruction_confidence = 0.85
        self.voidplate_persist = False
        self.voidplate_debug = False
        self.voidplate_virtual_path = ""
        self.voidplate_calibrating = False
        self._voidplate = None
        self._void_status = None
        self._limb = None
        self._limb_debug_view = None
        self._limb_preview = None
        self._limb_status = ""
        self._limb_pick_frame = None
        # perioral crease smoothing (philtrum / nasolabial / side-of-lip /
        # labiomental zones) applied pre-swap on the target crop and post-swap
        # on the swapped crop. 0 = off; 0.65 default via PipelineSettings.
        # _crease_smooth_prev holds the last non-zero strength for the live
        # 'c' toggle hotkey in the camera pipeline.
        self.crease_smooth = float(crease_smooth or 0.0)
        self._crease_smooth_prev = self.crease_smooth
        self._geometry_warper: FeminizeGeometryWarper = None
        self._midline_aligner: MidlineAligner = None

    def create_model(  # type: ignore
        self,
        detection_threshold=0.6,
        det_size=(640, 640),
        opt_verbose=False,
        opt_crop_size=224,
        opt_gpu_ids=[0],
        opt_fp16=False,
        checkpoints_dir="./checkpoints",
        opt_name="people",
        opt_resize_or_crop="scale_width",
        opt_load_pretrain="",
        opt_which_epoch="latest",
        opt_continue_train="store_true",
        parsing_model_path="./parsing_model/checkpoint/79999_iter.pth",
        arcface_model_path="./arcface_model/arcface_checkpoint.tar",
        # streaming face-mesh: persistent + temporal tracking for camera/video.
        # Set static_face_mesh=True to preserve the original per-frame static
        # detection behavior (used by the image-swap path for exactness).
        static_face_mesh: bool = False,
        **kwargs
    ) -> None:
        core_mode = requested_mode()
        if core_mode != "legacy" and opt_fp16:
            raise ValueError("FLUXCORE experiments require legacy fp16 disabled")
        self._fluxcore = None
        if self.gpen_type and self.gpen_route == "full_frame":
            self.face_enhancer.prepare_detector()
        # preprocess_f
        self.transformer_Arcface = transforms.Compose(
            [
                transforms.ToTensor(),
                transforms.Normalize([0.485, 0.456, 0.406], [0.229, 0.224, 0.225]),
            ]
        )

        if opt_crop_size == 512:
            opt_which_epoch = 550000
            opt_name = "512"
            self.mode = "ffhq"
        else:
            self.mode = "None"

        # Persistent FaceMesh avoids re-initializing the MediaPipe graph every
        # frame (~50ms saved). With static_image_mode=False it also enables
        # temporal tracking, lowering per-frame detection cost and landmark
        # jitter. The image-swap path passes static_face_mesh=True to keep the
        # original discrete-image detection semantics.
        self.detect_model = FaceMesh(
            static_image_mode=static_face_mesh,
            max_num_faces=2,
            refine_landmarks=True,
            min_detection_confidence=0.5,
            mode=self.mode,
            persistent=True,
        )

        # Tod check if we need this
        self.spNorm = SpecificNorm(use_gpu=self.use_gpu)
        if self.use_mask:
            n_classes = 19
            self.net = BiSeNet(n_classes=n_classes)
            if self.use_gpu:
                device = "mps" if torch.backends.mps.is_available() else "cuda"
                self.net.to(device)
                self.net.load_state_dict(
                    torch.load(parsing_model_path, map_location=device)
                )
            else:
                self.net.cpu()
                self.net.load_state_dict(
                    torch.load(parsing_model_path, map_location=torch.device("cpu"))
                )

            self.net.eval()
        else:
            self.net = None

        torch.nn.Module.dump_patches = False

        # Model
        self.model = create_model(
            opt_verbose,
            opt_crop_size,
            opt_fp16,
            opt_gpu_ids,
            checkpoints_dir,
            opt_name,
            opt_resize_or_crop,
            opt_load_pretrain,
            opt_which_epoch,
            opt_continue_train,
            arcface_model_path,
            use_gpu=self.use_gpu,
        )
        self.model.eval()
        if core_mode != "legacy":
            self._fluxcore = SimSwapCore(self.model, core_mode)
        # Remember the fp16 request so the hot path can apply real autocast.
        # opt_fp16 was historically plumbed but never applied; we now wrap the
        # SimSwap generator and GPEN FaceGAN forwards in autocast when enabled,
        # with an automatic fp32 fallback on NaN/Inf.
        self.opt_fp16 = bool(opt_fp16) and self.use_gpu
        if self.opt_fp16:
            # TF32 + high-precision matmul are safe, cheap wins on Ada.
            torch.backends.cudnn.benchmark = True
            torch.set_float32_matmul_precision("high")
        # propagate fp16 to the GPEN FaceGAN (crop-native and full-frame routes)
        if self.gpen_type and getattr(self, "face_enhancer", None) is not None:
            self.face_enhancer.facegan.use_fp16 = self.opt_fp16
            if (self.gpen_type == "gpen_256" and self.gpen_route == "crop_native"
                    and flux_value("DOT_FLUX_GPEN_GRAPH", "off", "on") == "on"):
                coexist = os.environ.get("DOT_FLUX_PROFILE", "").lower() == "coexist"
                headroom = int(os.environ.get("DOT_FLUX_RESERVE_MIB", 4096 if coexist else 2048))
                self.face_enhancer.facegan.prepare_graph(headroom)
        # geometry stabilizer (One Euro on affine matrices)
        if self.stabilize:
            self._stab = GeometryStabilizer()
        # geometric feminization warper (reuses detect_model's cached 468-pt
        # landmarks, so the per-frame cost is just one cv2.remap)
        if (
            self.jaw_narrow > 0.0
            or self.neck_thin > 0.0
            or self.chin_lift > 0.0
            or self.face_compress > 0.0
            or self.face_scale > 0.0
        ):
            self._geometry_warper = FeminizeGeometryWarper()
            print(
                f"[feminize] geometry warp enabled: "
                f"jaw_narrow={self.jaw_narrow}, neck_thin={self.neck_thin}, "
                f"chin_lift={self.chin_lift}, face_compress={self.face_compress}, "
                f"face_scale={self.face_scale}"
            )
        if self.crease_smooth > 0.0:
            print(f"[crease_smooth] enabled: strength={self.crease_smooth}")
        if self.midline_align > 0.0 or self._philtrum_enabled() or self._lip_enabled():
            self._midline_aligner = MidlineAligner()
            print(f"[midline_align] enabled: strength={self.midline_align}")
        if self._philtrum_enabled():
            print(
                "[philtrix] enabled: "
                f"shorten={self.philtrum_shorten:.3f}, "
                f"soften={self.philtrum_soften:.3f}, "
                f"flatten={self.philtrum_flatten:.3f}, "
                f"width={self.philtrum_width:.3f}, "
                f"shadow={self.philtrum_shadow_reduce:.3f}"
            )
        if self._lip_enabled():
            print(
                "[liptrix] enabled: "
                f"width={self.lip_width:.3f}, "
                f"upper={self.lip_upper_fullness:.3f}, "
                f"lower={self.lip_lower_fullness:.3f}, "
                f"cupid={self.lip_cupid_definition:.3f}, "
                f"corner={self.lip_corner_lift:.3f}, "
                f"edge={self.lip_edge_soften:.3f}"
            )

    def change_option(self, image: np.array, **kwargs) -> None:
        """Sets the source image in source/target pair face-swap.

        Args:
            image (np.array): Source image.
        """
        img_a_align_crop, _ = self.detect_model.get(image, self.crop_size)
        img_a_align_crop_pil = Image.fromarray(
            cv2.cvtColor(img_a_align_crop[0], cv2.COLOR_BGR2RGB)
        )
        img_a = self.transformer_Arcface(img_a_align_crop_pil)
        img_id = img_a.view(-1, img_a.shape[0], img_a.shape[1], img_a.shape[2])

        # convert numpy to tensor
        if self.use_gpu:
            img_id = (
                img_id.to("mps")
                if torch.backends.mps.is_available()
                else img_id.to("cuda")
            )
        else:
            img_id = img_id.cpu()

        # create latent id
        img_id_downsample = F.interpolate(img_id, size=(112, 112))
        source_image = self.model.netArc(img_id_downsample)
        # normalize the identity embedding on its device (avoid the old
        # GPU -> CPU -> NumPy -> GPU round trip)
        source_image = source_image.detach()
        source_image = source_image / source_image.norm(dim=1, keepdim=True).clamp_min(1e-12)
        self.source_image = source_image
        # VERIDRIX observe-only: a new identity means a new comparison target;
        # the EMA must never blend evidence across identities.
        self._witness_similarity = None
        self._witness_similarity_ema = None
        self._witness_samples = 0

    def _witness_embed(self, swap_tensor):
        """Observe-only VERIDRIX sample: embed the final swapped crop with the
        already-resident ArcFace network and compare it with the stored source
        embedding.  Measurement state only — the frame is never altered, and
        a failure here must never cost a verified frame, so errors are counted
        rather than raised."""
        source = getattr(self, "source_image", None)
        if source is None:
            return
        try:
            with torch.inference_mode():
                x = prepare_arcface_input(swap_tensor)
                if x.device != source.device:
                    x = x.to(source.device)
                emb = self.model.netArc(x)
                emb = emb / emb.norm(dim=1, keepdim=True).clamp_min(1e-12)
                sim = float((emb * source).sum().clamp(-1.0, 1.0).item())
        except Exception:
            self._witness_errors += 1
            scope = getattr(self, "fluxscope", None)
            if scope is not None:
                scope.count["witness_errors"] += 1
            return
        if not np.isfinite(sim):
            return
        self._witness_similarity = sim
        self._witness_similarity_ema = ema(self._witness_similarity_ema, sim)
        self._witness_samples += 1

    def _expression_update(self, side, pts):
        """Fold one mesh into the observe-only KINETIC amplitude series.
        `side` is "input" (camera mesh) or "output" (swapped-crop mesh).
        Arithmetic on landmarks already computed; never triggers detection."""
        amp = expression_amplitudes(pts)
        last = getattr(self, "_expr_" + side, None)
        emas = getattr(self, "_expr_" + side + "_ema", None)
        if last is None or emas is None:
            return
        for key in ("mouth_open", "eye_open", "brow_raise"):
            value = amp.get(key)
            if value is not None:
                last[key] = value
                emas[key] = ema(emas.get(key), value)
        if side == "input":
            self._expr_input_samples += 1
        else:
            self._expr_output_samples += 1

    def process_image(self, image: np.array, **kwargs) -> np.array:
        """Main process of simswap method. There are 3 main steps:
        * face detection and alignment of target image.
        * swap with `self.source_image`.
        * face segmentation and reverse to whole image.

        Args:
            image (np.array): Target frame where face from `self.source_image` will be swapped with.

        Returns:
            np.array: Resulted face-swap image
        """

        import time as _time
        t_now = kwargs.get("frame_time")
        if t_now is None:
            t_now = _time.monotonic()
        scope = getattr(self, "fluxscope", None)
        preview_warmup = kwargs.get("preview_warmup", False)
        self._frame_idx += 1
        # detector cadence: full detection every N frames; reuse last geometry
        # on intermediate frames (re-warp from the current frame so the crop
        # stays aligned to the last detected affine). On cadence=1 this is a
        # no-op (detect every frame).
        do_detect = (
            self.detector_cadence <= 1
            or self._last_mats is None
            or (self._frame_idx % self.detector_cadence == 1)
        )
        packet = kwargs.get("_fluxcore_detection")
        if packet is not None:
            if packet.frame is not image or self.detector_cadence != 1 or preview_warmup:
                raise RuntimeError("FLUXCORE detection packet/frame mismatch or incompatible cadence")
            detect_results = packet.results
            # Only the main-thread wrapper's cache is updated; its MediaPipe
            # graph is never used or touched by the worker.
            self.detect_model._last_full_landmarks = packet.landmarks
            self._last_mats = None if detect_results is None else detect_results[1]
            if scope is not None and scope.sample:
                scope.samples["detection_align"].append(packet.detection_ms)
            if scope is not None and self.matrix_only_target and detect_results is not None:
                scope.count["target_crops_avoided"] += len(detect_results[1])
        elif do_detect:
            if self.matrix_only_target:
                detect_results = run_stage(scope, "detection_align", self.detect_model.get,
                                           image, self.crop_size, build_crops=False)
                if scope is not None and detect_results is not None:
                    scope.count["target_crops_avoided"] += len(detect_results[1])
            else:
                detect_results = run_stage(scope, "detection_align", self.detect_model.get, image, self.crop_size)
            if detect_results is not None:
                self._last_mats = detect_results[1]
        else:
            detect_results = None if self._last_mats is None else (
                None, self._last_mats
            )

        neotrix_token = kwargs.get("_neotrix_token")
        neotrix = self._neotrix if neotrix_token is not None else None
        raw_image = image
        if neotrix:
            captured = neotrix.begin(neotrix_token, scope)
            image, mapped, detect_results = neotrix.prepare(
                image, self.detect_model.get_last_full_landmarks(), detect_results, self, captured, scope)
            if neotrix.reset_pending:
                if self._stab is not None:
                    self._stab.reset()
                neotrix.reset_pending = False
            self.detect_model._last_full_landmarks = mapped
            self._last_mats = None if detect_results is None else detect_results[1]

        if detect_results is not None and self._last_mats is not None:
            frame_mat_list = self._last_mats
            # Launch-ahead consumption: reuse the early-dispatched crop+swap
            # only when the packet, detection matrix, frame object and
            # configuration epoch are exactly what prepare_ahead captured.
            # Anything else discards it (restoring the stabilizer) and the
            # serial path runs unchanged.
            ahead = getattr(self, "_ahead_inflight", None)
            use_ahead = False
            if ahead is not None:
                use_ahead = (packet is not None and ahead["packet"] is packet
                             and len(frame_mat_list) == 1
                             and frame_mat_list[0] is ahead["raw_mat"]
                             and image is ahead["packet"].frame
                             and getattr(self, "fluxcore_epoch", 0) == ahead["epoch"])
                if use_ahead:
                    self._ahead_inflight = None
                    if scope is not None:
                        scope.count["fluxcore_ahead.consumed"] += 1
                else:
                    self._discard_ahead()
                    ahead = None
            # stabilize geometry (affine matrices) and re-warp crops from the
            # current frame using the stabilized matrices. Stabilizing geometry
            # rather than face pixels avoids ghosting.
            frame_align_crop_list = []
            stab_mat_list = []
            for fi, mat in enumerate(frame_mat_list):
                if use_ahead and fi == 0:
                    mat = ahead["mat"]
                    crop = ahead["crop"]
                else:
                    mat = np.asarray(mat, dtype=np.float32)
                    if self._stab is not None:
                        raw_mat = mat
                        mat = self._stab.stabilize(fi, mat, t_now,
                                                   face_size=float(self.crop_size))
                        # HALO observe-only: how far the stabilizer pulled this
                        # matrix, split into translation (crop pixels) and the
                        # linear part.  Large strain during legitimate fast
                        # motion is expected — this is a trend signal, never
                        # a hold or publish input.
                        if fi == 0:
                            delta = mat.astype(np.float64) - raw_mat.astype(np.float64)
                            strain_t = float(np.max(np.abs(delta[:, 2])))
                            strain_l = float(np.mean(np.abs(delta[:, :2])))
                            if np.isfinite(strain_t) and np.isfinite(strain_l):
                                self._strain_t_last = strain_t
                                self._strain_t_ema = ema(self._strain_t_ema, strain_t)
                                self._strain_t_max = (strain_t if self._strain_t_max is None
                                                      else max(self._strain_t_max, strain_t))
                                self._strain_l_last = strain_l
                                self._strain_l_ema = ema(self._strain_l_ema, strain_l)
                    crop = cv2.warpAffine(image, mat, (self.crop_size, self.crop_size),
                                          borderValue=0.0)
                stab_mat_list.append(mat)
                frame_align_crop_list.append(crop)
            frame_mat_list = stab_mat_list

            swap_result_list = []
            frame_align_crop_tenor_list = []
            # full-frame 468-pt landmarks (first detected face) projected into
            # each aligned crop for landmark-guided crease zone masks. Only the
            # first face's landmarks are cached by detect_model; later faces
            # fall back to the canonical template inside crease_smooth.
            full_lm = self.detect_model.get_last_full_landmarks()
            # KINETIC observe-only (input side): expression amplitude of the
            # camera mesh that drives this frame.  Arithmetic on landmarks
            # already in memory; no detection is ever triggered for this.
            if full_lm is not None and not preview_warmup:
                self._expression_update("input", full_lm)
            for face_idx, frame_align_crop in enumerate(frame_align_crop_list):
                if use_ahead and face_idx == 0:
                    # crop upload, pre-crease and the swap dispatch already ran
                    # in prepare_ahead with identical inputs and ordering; the
                    # bookkeeping stage preserves face_count and provenance.
                    lm_crop = ahead["lm_crop"]
                    frame_align_crop_tenor = ahead["tensor"]
                    swap_result = run_stage(scope, "simswap", lambda r: r, ahead["result"])
                else:
                    lm_crop = (
                        project_landmarks_to_crop(full_lm, frame_mat_list[face_idx])
                        if face_idx == 0 and full_lm is not None
                        else None
                    )
                    # pre-swap de-creasing: remove philtrum / nasolabial /
                    # side-of-lip shadow troughs from the TARGET crop before the
                    # generator sees it. SimSwap's InstanceNorm + AdaIN preserves
                    # spatial luminance troughs as content, so smoothing here
                    # stops target creases (or upstream baby-filter pinch lines)
                    # being baked into the swapped face.
                    if self.crease_smooth > 0.0:
                        frame_align_crop = run_stage(scope, "pre_crease", smooth_target_creases,
                            frame_align_crop,
                            strength=self.crease_smooth,
                            landmarks_crop=lm_crop,
                        )
                        frame_align_crop_list[face_idx] = frame_align_crop
                    if self.use_gpu:
                        frame_align_crop_tenor = _totensor(
                            cv2.cvtColor(frame_align_crop, cv2.COLOR_BGR2RGB)
                        )[None, ...].to(
                            "mps" if torch.backends.mps.is_available() else "cuda"
                        )
                    else:
                        frame_align_crop_tenor = _totensor(
                            cv2.cvtColor(frame_align_crop, cv2.COLOR_BGR2RGB)
                        )[None, ...].cpu()

                    swap_result = run_stage(scope, "simswap", self._swap_forward, frame_align_crop_tenor)
                if use_ahead and face_idx == 0:
                    self._consumed_ahead_gpen = ahead.get("gpen")
                else:
                    self._consumed_ahead_gpen = None
                swap_result = self._refine_swapped_crop(swap_result, frame_align_crop, lm_crop, face_idx)
                self._consumed_ahead_gpen = None
                # VERIDRIX observe-only: embed the finished crop on a cadence
                # and compare with the stored source embedding.  The warmup
                # frame processes the avatar itself and would report a
                # trivially perfect score, so it is excluded.  Telemetry only;
                # publish behavior is untouched.
                if (face_idx == 0 and not preview_warmup and self.witness_cadence > 0
                        and self._frame_idx % self.witness_cadence == 0):
                    run_stage(scope, "veridrix_embed", self._witness_embed, swap_result)
                swap_result_list.append(swap_result)
                frame_align_crop_tenor_list.append(frame_align_crop_tenor)

            result_frame = run_stage(scope, "composite", reverse2wholeimage,
                frame_align_crop_tenor_list,
                swap_result_list,
                frame_mat_list,
                self.crop_size,
                image,
                pasring_model=self.net,
                use_mask=self.use_mask,
                norm=self.spNorm,
                use_gpu=self.use_gpu,
                use_cam=kwargs.get("use_cam", True),
                feather_frac=self.feather_frac,
                packed=getattr(self, "packed_composite", None),
                blend_scope=scope,
            )
            if neotrix and neotrix.settings.geometry_stage == "post":
                result_frame, mapped = neotrix.after_composite(result_frame, scope)
                self.detect_model._last_full_landmarks = mapped
            # geometric feminization: narrow jawline, lift chin, thin neck in
            # pixel space on the composited frame (after swap + GPEN blend).
            # Reuses the landmarks already computed by detect_model.
            if self._geometry_warper is not None:
                result_frame = run_stage(scope, "face_geometry", self._geometry_warper.warp,
                    result_frame,
                    jaw_narrow=self.jaw_narrow,
                    neck_thin=self.neck_thin,
                    chin_lift=self.chin_lift,
                    face_compress=self.face_compress,
                    face_scale=self.face_scale,
                    landmarks=self.detect_model.get_last_full_landmarks(),
                )
            tracks = self._observe_background(raw_image) if self._body_requested() else None
            if getattr(self, "trachea_enabled", False):
                result_frame = run_stage(scope, "trachea", self._apply_trachea, result_frame)
            if getattr(self, "limb_enabled", False):
                result_frame = run_stage(scope, "limbs", self._apply_limb, result_frame, raw_image, tracks)
            # This preview bootstrap runs on the avatar image, before camera
            # frames arrive. Saved skin marks must acquire on the camera.
            if preview_warmup:
                # At a reduced detector cadence, the first webcam frame must
                # obtain its own landmarks instead of reusing the avatar's.
                self._last_mats = None
            elif getattr(self, "derma_enabled", False):
                result_frame = run_stage(scope, "derma", self._apply_derma, result_frame)
            hook = getattr(self, "_ahead_launch", None)
            if hook is not None:
                hook()
            return result_frame
        else:
            if self._ocular_engine is not None:
                self._ocular_engine.reset()
            if self._midline_aligner is not None:
                self._midline_aligner.reset()
            if self._derma is not None:
                self._derma.last_frame = None
                self._derma.pick_frame = None
                self._derma_debug_view = None
            if neotrix:
                return neotrix.occluded(image)
            if self._body_requested():
                tracks = self._observe_background(image)
                if getattr(self, "limb_enabled", False):
                    return self._apply_limb(image, image, tracks)
            return image

    def _apply_trachea(self, frame):
        from pathlib import Path
        from dot.simswap.util.trachea import TracheaEngine, TracheaSettings
        if self._trachea is None:
            self._trachea = TracheaEngine(Path("configs") / "trachea_target.json")
        lm = None
        detect = getattr(self, "detect_model", None)
        if detect is not None:
            lm = detect.get_last_full_landmarks()
        plate = self._voidplate if getattr(self, "voidplate_enabled", False) else None
        out = self._trachea.apply(
            frame, landmarks=lm, settings=TracheaSettings.from_option(self), background=plate,
        )
        self._trachea_debug_view = self._trachea.debug_view
        return out

    def _apply_derma(self, frame):
        from pathlib import Path
        from dot.simswap.util.derma import DermEngine, DermSettings
        if self._derma is None:
            store = Path("configs") / "derma_targets.json"
            self._derma = DermEngine(store)
            if self._derma.targets:
                print(f"[derma] loaded {len(self._derma.targets)} saved manual marks")
        lm = None
        detect = getattr(self, "detect_model", None)
        if detect is not None:
            lm = detect.get_last_full_landmarks()
        # These landmarks are from the input frame, before the small jaw warp.
        # Reusing them avoids a second face mesh. A strong jaw change can
        # leave a spot a few pixels off; that is reported as a limitation.
        space = self._limb.space if self._limb is not None else None
        out = self._derma.apply(
            frame, landmarks=lm, settings=DermSettings.from_option(self), limb_space=space,
            picking=self.derma_register,
        )
        self._derma_debug_view = self._derma.debug_view
        return out

    def _body_requested(self):
        return bool(
            getattr(self, "limb_enabled", False)
            or getattr(self, "voidplate_enabled", False)
            or getattr(self, "voidplate_calibrating", False)
        )

    def _ensure_plate(self, void_s):
        from pathlib import Path
        from dot.simswap.util.voidplate import VoidPlate
        path = Path("configs") / "voidplate_plate.npz" if void_s.persist else None
        if self._voidplate is None:
            self._voidplate = VoidPlate(path)
        elif void_s.persist and self._voidplate.store_path is None:
            self._voidplate.store_path = path
            if path is not None and path.exists() and self._voidplate.color is None:
                self._voidplate.load()

    def _observe_background(self, raw):
        """Learn the plate from the raw frame, before any silhouette edit."""
        from dot.simswap.util.limbtrix import LimbEngine, LimbSettings
        from dot.simswap.util.voidplate import VoidSettings
        limb_s = LimbSettings.from_option(self)
        void_s = VoidSettings.from_option(self)
        scope = getattr(self, "fluxscope", None)
        tracks = None
        updating_plate = (
            void_s.enabled and void_s.auto_update and not void_s.calibrating
            and void_s.mode in ("adaptive_plate", "auto")
        )
        need_tracks = (limb_s.enabled and (limb_s.photo_active() or limb_s.geom_active())) or updating_plate
        if need_tracks or void_s.calibrating:
            if self._limb is None:
                self._limb = LimbEngine()
            tracks = run_stage(scope, "body_track", self._limb.tracker.update,
                               raw, limb_s, fresh=void_s.calibrating or updating_plate)
        if void_s.enabled or void_s.calibrating or (
            self._voidplate is not None and self._voidplate.calibrating
        ):
            self._ensure_plate(void_s)
            if void_s.calibrating and not self._voidplate.calibrating:
                self._voidplate.begin_calibration()
            if not void_s.calibrating and self._voidplate.calibrating:
                self._voidplate.cancel_calibration()
            fg = None if tracks is None else tracks.foreground
            hint = None
            if tracks is not None and tracks.pose_source != "none":
                hint = not tracks.person_present
            if self.detect_model.get_last_full_landmarks() is not None:
                hint = False
            previous = self._voidplate.status
            run_stage(scope, "voidplate", self._voidplate.observe, raw, fg, void_s, clear_hint=hint)
            if self._voidplate.status == "ready" and not self._voidplate.calibrating:
                self.voidplate_calibrating = False
            if previous != self._voidplate.status and self._voidplate.status in ("ready", "stale"):
                self._void_notice_until = time.monotonic() + 4.0
            self._void_status = {
                "status": self._voidplate.status,
                "reason": self._voidplate.reason,
                "progress": float(self._voidplate.progress),
                "coverage": float(self._voidplate.coverage),
                "kind": self._voidplate.kind,
            }
        return tracks

    def _apply_limb(self, frame, raw, tracks):
        from dot.simswap.util.limbtrix import LimbEngine, LimbSettings
        from dot.simswap.util.voidplate import VoidSettings
        if self._limb is None:
            self._limb = LimbEngine()
        if getattr(self, "limb_skin_pick", False) and raw is not None:
            self._limb_pick_frame = raw
        else:
            self._limb_pick_frame = None
        out = self._limb.apply(
            frame,
            LimbSettings.from_option(self),
            plate=self._voidplate,
            void_settings=VoidSettings.from_option(self),
            tracks=tracks,
            raw=raw,
        )
        self._limb_debug_view = self._limb.debug_view
        self._limb_preview = self._limb.preview
        self._limb_status = self._limb.status
        return out

    @property
    def ocular(self):
        return self._ocular_state[0]

    @ocular.setter
    def ocular(self, values):
        from dot.ocular_settings import EFFECTS, resolve
        settings = resolve(values)
        active = settings["enabled"] and settings["strength"] > 0 and (
            settings["debug"] or any(settings[key] for key in EFFECTS)
            or (not settings["linked"] and any(any(settings[side].values()) for side in ("left","right"))))
        self._ocular_state = settings, active

    def _lip_enabled(self) -> bool:
        return (
            abs(float(self.lip_width)) > 1e-6
            or abs(float(self.lip_upper_fullness)) > 1e-6
            or abs(float(self.lip_lower_fullness)) > 1e-6
            or abs(float(self.lip_cupid_definition)) > 1e-6
            or abs(float(self.lip_corner_lift)) > 1e-6
            or abs(float(self.lip_edge_soften)) > 1e-6
        )

    def _philtrum_enabled(self) -> bool:
        return (
            abs(float(self.philtrum_shorten)) > 1e-6
            or abs(float(self.philtrum_soften)) > 1e-6
            or abs(float(self.philtrum_flatten)) > 1e-6
            or abs(float(self.philtrum_width)) > 1e-6
            or abs(float(self.philtrum_shadow_reduce)) > 1e-6
        )


    def _discard_ahead(self):
        """Drop an unconsumed launch-ahead frame and restore the stabilizer."""
        ahead = self._ahead_inflight
        self._ahead_inflight = None
        if ahead is None:
            return
        scope = getattr(self, "fluxscope", None)
        if scope is not None:
            scope.count["fluxcore_ahead.discarded"] += 1
        snap = ahead.get("snapshot")
        stab = self._stab
        if snap is not None and stab is not None:
            stab._filters.clear()
            stab._filters.update(copy.deepcopy(snap[0]))
            stab._last_mats.clear()
            stab._last_mats.update(copy.deepcopy(snap[1]))
            stab._last_t = snap[2]

    def _ahead_eligible_packet(self, packet):
        """Preconditions under which ahead dispatch provably matches serial."""
        if not self.use_gpu or getattr(self, "cosmetrix_camera_only", False):
            return False
        if self.detector_cadence != 1:
            return False
        if self._neotrix is None:
            return False
        if packet is None or packet.results is None or packet.landmarks is None:
            return False
        if len(packet.results[1]) != 1:
            return False
        neotrix = self._neotrix
        if neotrix.reset_pending:
            return False
        # pre-stage geometry rewrites the frame and matrices in prepare(); only
        # post-stage or strength-free configurations pass the input through.
        if neotrix.settings.geometry_stage != "post" and neotrix.active("geometry"):
            return False
        return True

    def prepare_ahead(self, packet):
        """Dispatch a packet's crop upload + SimSwap before its iteration starts.

        Runs exactly the operations the serial per-frame path would run for a
        single-face cadence-1 post-geometry frame, in the same order, using the
        packet's own capture timestamp.  No NEOTRIX begin/prepare, no landmark
        reassignment, no scope.begin: those remain at consumption time so the
        serial state ordering is preserved.  The stabilizer is deep-copied
        first so a discarded ahead frame restores it exactly.
        """
        scope = self.fluxscope
        stab = self._stab
        snapshot = None
        if stab is not None:
            snapshot = (copy.deepcopy(stab._filters), copy.deepcopy(stab._last_mats), stab._last_t)
        try:
            raw_mat = packet.results[1][0]
            mat = np.asarray(raw_mat, dtype=np.float32)
            if stab is not None:
                mat = stab.stabilize(0, mat, packet.captured,
                                     face_size=float(self.crop_size))
            crop = cv2.warpAffine(packet.frame, mat, (self.crop_size, self.crop_size),
                                  borderValue=0.0)
            lm_crop = project_landmarks_to_crop(packet.landmarks, mat)
            if self.crease_smooth > 0.0:
                crop = run_stage(scope, "pre_crease", smooth_target_creases,
                                 crop, strength=self.crease_smooth, landmarks_crop=lm_crop)
            tensor = _totensor(cv2.cvtColor(crop, cv2.COLOR_BGR2RGB))[None, ...].to(
                "mps" if torch.backends.mps.is_available() else "cuda")
            result = run_stage(scope, "simswap_ahead", self._swap_forward, tensor)
            # Speculative resident GPEN front: exactness is preserved because
            # launch_ahead performs no state mutation and run() revalidates
            # object identity, size, strength and handoff at consumption.
            gpen_ahead = None
            if (getattr(self, "_fluxcore_gpen_ahead", "on") != "off"
                    and getattr(self, "gpen_enabled", True) and self.gpen_type
                    and self.gpen_route == "crop_native" and self.face_enhancer is not None
                    and getattr(self, "_residency", None) is not None):
                refine = bool(getattr(self, "refinement_enabled", True))
                mouth = refine and (
                    (getattr(self, "midline_enabled", True) and self.midline_align > 0.0)
                    or (getattr(self, "philtrix_enabled", True) and self._philtrum_enabled())
                    or (getattr(self, "liptrix_enabled", True) and self._lip_enabled()))
                eyes, active = self._ocular_state
                ocular = (refine and getattr(self, "oculatrix_enabled", True) and active
                          and self.detector_cadence == 1 and lm_crop is not None)
                local = ocular or (self.host_mouth_handoff and mouth)
                gpen_ahead = self._residency.launch_ahead(self, result, local)
        except Exception:
            if snapshot is not None and stab is not None:
                stab._filters.clear()
                stab._filters.update(snapshot[0])
                stab._last_mats.clear()
                stab._last_mats.update(snapshot[1])
                stab._last_t = snapshot[2]
            raise
        if scope is not None:
            scope.count["fluxcore_ahead.dispatched"] += 1
        return {"packet": packet, "raw_mat": raw_mat, "mat": mat, "crop": crop,
                "lm_crop": lm_crop, "tensor": tensor, "result": result,
                "gpen": gpen_ahead,
                "snapshot": snapshot, "epoch": getattr(self, "fluxcore_epoch", 0)}

    def _refine_swapped_crop(self, swapped, target, landmarks, face_idx):
        scope = self.fluxscope
        device = swapped.device
        refine = bool(getattr(self, "refinement_enabled", True))
        mouth = refine and (
            (getattr(self, "midline_enabled", True) and self.midline_align > 0.0)
            or (getattr(self, "philtrix_enabled", True) and self._philtrum_enabled())
            or (getattr(self, "liptrix_enabled", True) and self._lip_enabled())
        )
        crop_gpen = (getattr(self, "gpen_enabled", True) and self.gpen_type
                     and self.gpen_route == "crop_native" and self.face_enhancer is not None)
        eyes, active = self._ocular_state
        # A cadence-skipped target cannot corroborate a current wink or gaze.
        ocular = (refine and getattr(self, "oculatrix_enabled", True) and active
                  and face_idx == 0 and self.detector_cadence == 1 and landmarks is not None)
        if face_idx == 0 and not ocular and self._ocular_engine is not None:
            self._ocular_engine.reset()
        # The eye pass already needs host pixels. Keep crop GPEN on the host
        # through both landmark edits and upload once at the compositor boundary.
        local = crop_gpen and (ocular or (self.host_mouth_handoff and mouth))
        if crop_gpen:
            swapped = run_stage(scope, "gpen_crop", self._enhance_crop_gpen,
                                swapped, target, landmarks_crop=landmarks, keep_on_host=local)
        elif refine and getattr(self, "crease_enabled", True) and self.crease_smooth > 0.0:
            swapped = run_stage(scope, "post_crease", self._post_smooth_swap,
                                swapped, landmarks_crop=landmarks)
        if mouth or ocular:
            # Re-detect on the restored crop: the target landmarks precede the swap.
            swapped = run_stage(scope, "mouth_landmarks_warp", self._align_midline_crop,
                                swapped, face_idx=face_idx, **(dict(ocular=(eyes, landmarks, target),
                                eye_only=not mouth) if ocular else {}))
        if local:
            swapped = run_stage(scope, "mouth_upload", swapped.to, device)
            if scope is not None:
                scope.count["host_mouth_crops"] += 1
        if crop_gpen and fluxdetail.MODE != "off" and self.crop_size != self.face_enhancer.size and scope is not None:
            scope.count["fluxdetail.resample_crops"] += 1
        if fluxdetail.MODE == "detail" and swapped.ndim == 3 and swapped.shape[0] == 3 and swapped.dtype == torch.float32:
            swapped = run_stage(scope, "fluxdetail.detail", fluxdetail.detail_crop, swapped)
            if scope is not None:
                scope.count["fluxdetail.detail_crops"] += 1
        return swapped

    def _align_midline_crop(self, swap_tensor: torch.Tensor,
                            face_idx: int = 0, ocular=None, eye_only=False) -> torch.Tensor:
        """Center nose, philtrum, and mouth on one swapped crop tensor.

        Input/output matches the swap result: [3,H,W] or [1,3,H,W], RGB,
        in [0,1], on the model device.
        """
        if self._midline_aligner is None:
            self._midline_aligner = MidlineAligner()
        from dot.simswap.util.liptrix import LipParams
        from dot.simswap.util.philtrix import PhiltrumParams
        batched = swap_tensor.dim() == 4
        t = swap_tensor[0] if batched else swap_tensor
        scope = getattr(self, "fluxscope", None)

        def acquire_host():
            return (t.clamp(0.0, 1.0) * 255.0).byte().permute(1, 2, 0).cpu().numpy()

        rgb = run_stage(scope, "mouth_host_download", acquire_host)
        hook = getattr(self, "_ahead_launch", None)
        if hook is not None:
            hook()
        bgr = run_stage(scope, "mouth_host_convert", cv2.cvtColor, rgb, cv2.COLOR_RGB2BGR)
        philtrum_on = bool(getattr(self, "philtrix_enabled", True))
        lip_on = bool(getattr(self, "liptrix_enabled", True))
        philtrum = PhiltrumParams(
            shorten=self.philtrum_shorten if philtrum_on else 0.0,
            soften=self.philtrum_soften if philtrum_on else 0.0,
            flatten=self.philtrum_flatten if philtrum_on else 0.0,
            width=self.philtrum_width if philtrum_on else 0.0,
            shadow_reduce=self.philtrum_shadow_reduce if philtrum_on else 0.0,
            debug=bool(self.philtrum_debug and philtrum_on),
        )
        lip = LipParams(
            width=self.lip_width if lip_on else 0.0,
            upper_fullness=self.lip_upper_fullness if lip_on else 0.0,
            lower_fullness=self.lip_lower_fullness if lip_on else 0.0,
            cupid_definition=self.lip_cupid_definition if lip_on else 0.0,
            corner_lift=self.lip_corner_lift if lip_on else 0.0,
            edge_soften=self.lip_edge_soften if lip_on else 0.0,
            debug=bool(self.lip_debug and lip_on),
        )
        options = {}
        if ocular is not None:
            from dot.simswap.util.ocular import OcularEngine
            if self._ocular_engine is None:
                self._ocular_engine = OcularEngine()
            settings, target, camera_crop = ocular
            def apply_eyes(image, pts):
                return run_stage(self.fluxscope, "ocular", self._ocular_engine.apply,
                                 image, pts, target, settings, camera_crop)
            options["eye_filter"] = apply_eyes
        original = bgr
        self._midline_aligner.fluxscope = scope
        midline_strength = (float(self.midline_align)
                            if getattr(self, "midline_enabled", True) else 0.0)
        bgr = self._midline_aligner.apply(
            bgr, strength=midline_strength, face_idx=face_idx,
            philtrum=philtrum, lip=lip, **options,
        )
        # KINETIC observe-only (output side): the mesh just detected on the
        # pre-warp swapped crop answers "did the generator flatten the
        # expression" independently of the post-warps.  No output measurement
        # exists when this refinement path is off; telemetry stays null.
        if face_idx == 0:
            out_pts = (getattr(self._midline_aligner, "_last_pts", None) or {}).get(face_idx)
            if out_pts is not None:
                self._expression_update("output", out_pts)
        if eye_only and bgr is original:
            return swap_tensor
        self._philtrum_debug_view = philtrum.debug_view
        self._lip_debug_view = lip.debug_view
        rgb = run_stage(scope, "mouth_host_convert_back", cv2.cvtColor, bgr, cv2.COLOR_BGR2RGB)

        def reupload():
            out = torch.from_numpy(rgb).float().div_(255.0).permute(2, 0, 1)
            return out.to(t.device)

        out = run_stage(scope, "mouth_reupload", reupload)
        if eye_only:
            # Keep float precision everywhere the byte-domain operation did not edit.
            changed = torch.from_numpy(np.any(original != bgr, axis=2)).to(t.device)
            out = torch.where(changed.unsqueeze(0), out, t)
        if batched:
            out = out[None, ...]
        return out

    def _swap_forward(self, att_tensor: torch.Tensor) -> torch.Tensor:
        """Run the SimSwap generator with optional fp16 autocast and an
        automatic fp32 fallback on NaN/Inf output."""
        core = getattr(self, "_fluxcore", None)
        if core is not None:
            return core(att_tensor, self.source_image)
        if self.opt_fp16:
            with torch.autocast("cuda", dtype=torch.float16):
                out = self.model(None, att_tensor, self.source_image, None, True)[0]
            if torch.isfinite(out).all():
                return out.float()
            # fallback: re-run in fp32
            with torch.inference_mode():
                return self.model(None, att_tensor, self.source_image, None, True)[0]
        return self.model(None, att_tensor, self.source_image, None, True)[0]

    def _post_smooth_swap(self, swap_tensor: torch.Tensor,
                          landmarks_crop: np.ndarray = None) -> torch.Tensor:
        """Apply post-swap crease smoothing to a swapped crop tensor when the
        crop-native GPEN path is not active (GPEN off or full_frame route).

        Input/output: tensor [3,crop,crop] in [0,1], RGB, on the model device.
        """
        t = swap_tensor[0] if swap_tensor.dim() == 4 else swap_tensor
        rgb = (t.clamp(0.0, 1.0) * 255.0).byte().permute(1, 2, 0).cpu().numpy()
        bgr = cv2.cvtColor(rgb, cv2.COLOR_RGB2BGR)
        bgr = smooth_swapped_creases(
            bgr, strength=self.crease_smooth, landmarks_crop=landmarks_crop
        )
        rgb = cv2.cvtColor(bgr, cv2.COLOR_BGR2RGB)
        out = torch.from_numpy(rgb).float().div_(255.0).permute(2, 0, 1)
        return out.to(t.device)

    def _enhance_crop_gpen(self, swap_tensor, target_crop=None,
                           landmarks_crop=None, *, keep_on_host=False):
        return self._residency.run(self, swap_tensor, target_crop, landmarks_crop,
                                   keep_on_host, self._enhance_crop_gpen_legacy,
                                   self._gpen_host_suffix,
                                   ahead=getattr(self, "_consumed_ahead_gpen", None))

    def _enhance_crop_gpen_legacy(self, swap_tensor: torch.Tensor,
                           target_crop: np.ndarray = None,
                           landmarks_crop: np.ndarray = None, *, keep_on_host=False) -> torch.Tensor:
        """Run GPEN-BFR-256 directly on a swapped aligned crop and blend with
        the raw swapped crop by `gpen_strength`.

        Input/output: tensor [3,crop,crop] in [0,1], RGB, on the model device.
        Reuses the already-loaded FaceGAN (no RetinaFace, no second warp).
        If `target_crop` is provided and color_match != "off", LAB-space color
        transfer is applied to the swapped crop before GPEN to correct skin-tone
        mismatch with the target scene.
        """
        device = swap_tensor.device
        size = self.face_enhancer.size  # 256 for gpen_256
        # swapped crop [0,1] RGB -> BGR uint8 HWC (CPU numpy for cv2).
        # swap_tensor may be [3,H,W] (already batch-indexed) or [1,3,H,W].
        # NOTE: the SimSwap generator emits (x+1)/2 i.e. [0,1]; decoding it
        # with the [-1,1] formula lifts every pixel to >=127 (washed input to
        # GPEN) and crushes dark features to black on the way back.
        t = swap_tensor[0] if swap_tensor.dim() == 4 else swap_tensor
        raw01 = (t.clamp(0.0, 1.0) * 255.0).byte()
        raw_rgb = run_stage(getattr(self, "fluxscope", None), "gpen_download",
                            raw01.permute(1, 2, 0).cpu).numpy()
        raw_bgr = cv2.cvtColor(raw_rgb, cv2.COLOR_RGB2BGR)

        # color matching: transfer target color statistics to swapped crop
        # before GPEN, so restoration works on color-corrected skin tones
        if target_crop is not None and self.color_match != "off":
            raw_bgr = match_color(
                raw_bgr, target_crop,
                mode=self.color_match,
                strength=float(self.color_match_strength),
            )

        raw_256 = cv2.resize(raw_bgr, (size, size), interpolation=cv2.INTER_CUBIC)
        # strength blend in [0,1] linear space.  At exactly zero strength the
        # enhanced crop is mathematically discarded; do not invoke FaceGAN.
        # Preserve the legacy float/byte round trip and every downstream raw-crop
        # operation so zero-strength output and landmark behavior remain unchanged.
        a = float(self.gpen_strength)
        raw_f = raw_256.astype(np.float32) / 255.0
        scope = getattr(self, "fluxscope", None)
        if a == 0.0:
            if scope is not None:
                scope.count["gpen_forward_bypassed_zero"] += 1
            blended = raw_f.clip(0.0, 1.0)
        else:
            # GPEN FaceGAN expects BGR uint8; it handles resize/normalize/flip.
            enhanced_256 = run_stage(scope, "gpen_forward",
                                     self.face_enhancer.facegan.process, raw_256, use_gpu=self.use_gpu)
            enh_f = enhanced_256.astype(np.float32) / 255.0
            blended = (raw_f * (1.0 - a) + enh_f * a).clip(0.0, 1.0)
        blended_bgr = (blended * 255.0).astype(np.uint8)
        return self._gpen_host_suffix(blended_bgr, device, size, landmarks_crop, keep_on_host)

    def _gpen_host_suffix(self, blended_bgr, device, size, landmarks_crop, keep_on_host):
        # post-swap de-creasing: damp the mid-frequency crease band that
        # SimSwap preserved and GPEN sharpened, in the philtrum / nasolabial /
        # lip-corner zones only. Landmarks are in crop_size space; scale into
        # the 256 GPEN space (raw_256 is a straight resize of the aligned crop).
        scope = getattr(self, "fluxscope", None)
        if self.crease_smooth > 0.0:
            lm_gpen = (
                landmarks_crop * (float(size) / float(self.crop_size))
                if landmarks_crop is not None
                else None
            )
            blended_bgr = run_stage(
                scope, "gpen_host_crease", smooth_swapped_creases,
                blended_bgr, strength=self.crease_smooth, landmarks_crop=lm_gpen
            )
        blended_rgb = run_stage(scope, "gpen_host_convert", cv2.cvtColor,
                                blended_bgr, cv2.COLOR_BGR2RGB)
        # back to [0,1] RGB tensor [3,crop,crop] on device (matches the
        # shape/range of the original swap_result; reverse2wholeimage adds
        # batch dim)
        def host_tensor():
            return torch.from_numpy(blended_rgb).float().div_(255.0).permute(2, 0, 1)

        t = run_stage(scope, "gpen_host_tensor", host_tensor)
        if self.crop_size != size:
            t = run_stage(scope, "gpen_host_resize", fluxdetail.resize_crop, t, self.crop_size)
        # Preserve the same float bilinear resize and byte truncation in the mouth stage.
        # Delay only the device transfer; changing resize/rounding would change landmarks.
        if keep_on_host:
            return t
        return run_stage(getattr(self, "fluxscope", None), "gpen_upload", t.to, device)

    def post_process_image(self, image, **kwargs):
        """Apply GPEN face restoration. For the crop_native route, GPEN has
        already been applied inside `process_image`, so this is a no-op to
        avoid the legacy redundant full-frame pass. The full_frame route keeps
        the original behavior."""
        if (getattr(self, "gpen_enabled", True) and self.gpen_type
                and self.gpen_route == "full_frame" and self.face_enhancer is not None):
            image, _orig, _enh = run_stage(
                getattr(self, "fluxscope", None), "gpen_full_frame", self.face_enhancer.process,
                img=image, use_gpu=self.use_gpu,
            )
        return image
