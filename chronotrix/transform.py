"""File-fed adapter for the pinned DOT/RC3 visual runtime (Python 3.8)."""

import contextlib
import json
import os
from pathlib import Path
import sys
import tempfile
import time
from types import SimpleNamespace

sys.path.insert(0, str(Path(__file__).resolve().parent))
from subjects import AnchoredSubject, Decision, FRAME_REPLY, FRAME_REQUEST, MAX_FACES, appearance_signature


def stage_all_landmarks(work, replace_once):
    # Extend only the private, hash-verified adapter copy. The alignment path
    # already runs FaceMesh for every candidate. Save the full points from that
    # exact detection pass rather than running a second detector on a crop.
    path = work / "dot" / "simswap" / "mediapipe" / "face_mesh.py"
    source = path.read_text(encoding="utf-8")
    source = replace_once(source, "            for face_landmarks in detection.multi_face_landmarks:\n",
                          "            self.chronotrix_faces = [np.array(\n"
                          "                [[lm.x * width, lm.y * height] for lm in face.landmark],\n"
                          "                dtype=np.float32) for face in detection.multi_face_landmarks]\n"
                          "            for face_landmarks in detection.multi_face_landmarks:\n")
    compile(source, str(path), "exec")
    path.write_text(source, encoding="utf-8")


def make_embedder(option, torch, np):
    """ArcFace identity embedding for subject re-identification.

    Reuses the exact alignment products the swap pipeline already computes:
    the detector's aligned crops are interpolated to 112x112 and passed through
    the same netArc instance that embeds the target avatar, so the comparison
    is intrinsically consistent. Returns None for crops that cannot embed —
    callers treat that as fail-safe (no identity evidence, no re-acquisition).
    """
    import torch.nn.functional as F
    from PIL import Image
    import cv2
    arc = option.model.netArc
    transformer = option.transformer_Arcface
    use_gpu = bool(option.use_gpu)

    def embed(crop_bgr):
        try:
            if crop_bgr is None or not crop_bgr.size:
                return None
            pil = Image.fromarray(cv2.cvtColor(crop_bgr, cv2.COLOR_BGR2RGB))
            tensor = transformer(pil)
            tensor = tensor.view(-1, tensor.shape[0], tensor.shape[1], tensor.shape[2])
            tensor = tensor.to("cuda" if use_gpu else "cpu")
            embedding = arc(F.interpolate(tensor, size=(112, 112))).detach()
            embedding = embedding / embedding.norm(dim=1, keepdim=True).clamp_min(1e-12)
            return embedding[0].cpu().numpy().astype(np.float32)
        except Exception:
            return None
    return embed


def setup(settings, work):
    visual = Path(settings["visual_root"])
    sys.path.insert(0, str(visual / "engine"))
    import cv2
    import heartlink
    import numpy as np
    import torch
    import yaml
    from portal_worker import CONTROLS

    if not torch.cuda.is_available():
        raise ValueError("The development Transform adapter requires CUDA.")
    free, total = torch.cuda.mem_get_info()
    reserve = 2 * 1024 ** 3
    budget = min(int(total * .8), free - reserve)
    if budget < 2 * 1024 ** 3:
        raise ValueError("Free at least 4 GiB of VRAM before starting Transform.")
    torch.cuda.set_per_process_memory_fraction(budget / total)

    for key in list(os.environ):
        if key.startswith(("DOT_", "FLUXFORM_")):
            os.environ.pop(key, None)
    os.environ.update(DOT_FLUXCORE_MODE="legacy", DOT_FLUXSTABLE_MODE="off",
                      DOT_FLUXSCOPE_OVERLAY="off", DOT_FLUXDETAIL_MODE="resample",
                      DOT_FLUXPOSE_MODE="guarded", DOT_FLUXBLEND_MODE="off")
    args = SimpleNamespace(mode="offline", gpen=0)
    home = heartlink.stage(visual / "vendor/dot/src/dot", visual / "vendor/fluxrefine/rc3", work)
    if settings.get("subject_anchors"):
        stage_all_landmarks(work, heartlink.replace_once)
    config = yaml.safe_load(heartlink.config_for(home, work, args, yaml).read_text(encoding="utf-8"))
    os.chdir(str(home))
    sys.path.insert(0, str(work))
    from dot.config import load_settings
    from dot.fluxscope import FluxScope
    from dot.neotrix.runtime import LiveEngine
    from dot.simswap import SimswapOption

    option = SimswapOption(use_gpu=True, gpen_type=None, crop_size=224,
                           use_mask=bool(config.get("use_mask", True)))
    for name, value in load_settings(preset="natural_live", crop_size=224, detector_cadence=1,
                                     gpen_strength=0).asdict().items():
        if hasattr(option, name):
            setattr(option, name, value)
    scope = option.fluxscope = FluxScope()
    profile = work / "appearance.json"
    profile.write_text('{"enabled":true,"preset":"neutral","geometry_stage":"post"}', encoding="utf-8")
    neotrix = option._neotrix = LiveEngine(profile)
    bridge = heartlink.Bridge(args, None, CONTROLS, None, None, cv2, np)
    bridge.cosmetrix.set_blemish_store_path(work / "offline-blemish-targets.json")
    option.create_model(opt_crop_size=224, static_face_mesh=True, **{
        name: config[name] for name in ("arcface_model_path", "checkpoints_dir", "parsing_model_path")
    })
    avatar = bridge.read_image(settings["identity"]["avatar"])
    option.change_option(avatar)
    if option.source_image is None:
        raise ValueError("The selected avatar did not produce an identity embedding.")
    if settings.get("subject_anchors"):
        option.detect_model.close()
        option.detect_model.max_num_faces = MAX_FACES
    values = dict(settings["identity"]["appearance"], gpen_enabled=False, gpen_strength=0,
                  derma_manual_targets=False)
    if values.get("cosmetrix_enabled") and not values.get("cosmetrix_identity_swap"):
        raise ValueError("Transform requires an Identity with face replacement enabled.")
    bridge.apply_settings({"kind": "barrier", "geometry": values, "gpen": 0}, neotrix, option, scope)
    return cv2, np, bridge, option, neotrix, scope


class SubjectGuard:
    """Phase-I single continuous subject profile, with no automatic reacquisition."""

    def __init__(self, cv, np):
        self.cv, self.np = cv, np
        self.previous = None
        self.seen = False
        self.blocked = False

    def accepts(self, frame, faces):
        thumb = self.cv.resize(frame, (32, 18), interpolation=self.cv.INTER_AREA).astype(self.np.int16)
        cut = self.previous is not None and self.np.mean(self.np.abs(thumb - self.previous)) > 28
        self.previous = thumb
        self.blocked |= faces > 1 or self.seen and (cut or faces != 1)
        return not self.blocked and faces == 1


def run(settings, wire):
    with tempfile.TemporaryDirectory(prefix="chronotrix-transform-") as temp:
        old_directory = Path.cwd()
        try:
            import torch
            with torch.inference_mode():
                render(settings, wire, Path(temp))
        finally:
            os.chdir(str(old_directory))


def render(settings, wire, work):
    import torch
    cv, np, bridge, option, neotrix, scope = setup(settings, work)
    width, height = settings["size"]
    size = width * height * 3
    anchors = settings.get("subject_anchors", [])
    tracker = (AnchoredSubject(cv, np, width, height, anchors, embed=make_embedder(option, torch, np),
                               appearance=lambda crop: appearance_signature(cv, np, crop)) if anchors else None)
    fast = bool(settings.get("fast_single_face")) and not anchors
    guard = None if tracker or fast else SubjectGuard(cv, np)
    # Swap-opacity ramp for fast mode: transitions crossfade over three frames
    # instead of popping. Both streams derive from the same frame, so the blend
    # is a perfectly aligned cross-dissolve of the swapped region, never a
    # misregistration. Steady states (0 and 1) cost nothing.
    swap_opacity = 0.0
    wire.write(b"R")
    wire.flush()
    source = sys.stdin.buffer
    stages = {"detect": 0.0, "swap": 0.0, "finish": 0.0, "verify": 0.0, "write": 0.0, "frames": 0}

    def dump_profile():
        try:
            import json as profile_json
            target = settings.get("profile_out")
            if target and stages["frames"]:
                rows = {name: round(value / stages["frames"] * 1000, 2) for name, value in stages.items() if name != "frames"}
                rows["frames"] = stages["frames"]
                profile_json.dump(rows, open(target, "w"))
        except Exception:
            pass

    while True:
        header = source.read(FRAME_REQUEST.size)
        if not header:
            dump_profile()
            return
        sequence, captured = FRAME_REQUEST.unpack(header)
        payload = source.read(size)
        if len(payload) != size:
            return
        frame = np.frombuffer(payload, dtype=np.uint8).reshape(height, width, 3)
        model = option.detect_model
        stage_mark = time.monotonic()
        detected = model.get(frame, option.crop_size) if not tracker or tracker.wants_detection(sequence) else None
        stages["detect"] += time.monotonic() - stage_mark
        points = model.get_last_full_landmarks()
        selected, box, track = None, None, 0
        decision = Decision.SOURCE
        if tracker:
            faces = model.chronotrix_faces if detected is not None else []
            crops = detected[0] if detected is not None else []
            selected, box, decision = tracker.choose(sequence, captured, frame, faces, crops, detected is not None)
            track = tracker.track
            if selected is not None:
                points = faces[selected]
                detected = ([detected[0][selected]], [detected[1][selected]])
                if sequence == track or tracker.reacquired:
                    reset_subject_effects(bridge, option)
            tracker.reacquired = False
        elif fast:
            # Per-frame consent invariant: exactly one face or the frame passes
            # through untouched. Detection runs every frame in this pipeline
            # (the finishing chain requires it), so the count check never has
            # an exposure window — unlike the latching guard, a violating frame
            # does not end the swap for the rest of the clip.
            if detected is not None and len(detected[1]) == 1:
                selected = 0
        elif guard.accepts(frame, len(detected[1]) if detected is not None else 0):
            selected = 0

        result = frame
        if selected is not None:
            packet = SimpleNamespace(frame=frame, results=detected, landmarks=points, detection_ms=0)
            scope.begin(sequence, captured)
            token = ("render", track or 1, sequence, captured)
            stage_mark = time.monotonic()
            swapped = option.process_image(frame, _fluxcore_detection=packet, _neotrix_token=token,
                                           frame_time=captured, crop_size=option.crop_size)
            stages["swap"] += time.monotonic() - stage_mark
            stage_mark = time.monotonic()
            if not neotrix.covered:
                swapped = option.post_process_image(swapped)
                swapped = neotrix.finish(swapped, scope)
                if scope.face_count == 1 and not heartlink_equal(bridge, frame, swapped):
                    styled = bridge.cosmetrix.apply(swapped, neotrix.points, neotrix.appearance_ok)
                    styled = bridge.apply_hybratrix_lighting(styled, False)
                    result = tracker.limit_to_subject(frame, styled, box) if tracker else styled
            stages["finish"] += time.monotonic() - stage_mark
            stage_mark = time.monotonic()
            if heartlink_equal(bridge, frame, result):
                decision = Decision.UNVERIFIED if tracker else Decision.SOURCE
                if tracker:
                    tracker.lose()
                elif guard is not None and guard.seen:
                    guard.blocked = True
            else:
                decision = Decision.TRANSFORMED
                if guard:
                    guard.seen = True
            scope.finish()
            stages["verify"] += time.monotonic() - stage_mark
        if fast:
            swapped = decision == Decision.TRANSFORMED
            swap_opacity = min(1.0, swap_opacity + 1 / 3) if swapped else max(0.0, swap_opacity - 1 / 3)
            if swap_opacity == 0.0:
                result = frame
            elif swap_opacity < 1.0 and result is not frame:
                delta = result.astype(np.int16) - frame.astype(np.int16)
                result = np.clip(frame.astype(np.int16) + np.rint(delta * swap_opacity), 0, 255).astype(np.uint8)
        stage_mark = time.monotonic()
        wire.write(FRAME_REPLY.pack(track, decision))
        wire.write(memoryview(np.ascontiguousarray(result)))
        wire.flush()
        stages["write"] += time.monotonic() - stage_mark
        stages["frames"] += 1
        if stages["frames"] % 32 == 0:
            dump_profile()


def reset_subject_effects(bridge, option):
    # NEOTRIX and affine stabilization reset from the new session token.
    # These additional render-local effects keep their own temporal histories.
    cosmetics = bridge.cosmetrix
    bridge.cosmetrix = type(cosmetics)(blemish_store_path=cosmetics.blemish_store_path)
    bridge.cosmetrix.configure(cosmetics.values)
    option._last_target_crops = None
    option._ocular_engine = option._derma = option._trachea = option._limb = option._voidplate = None
    option._midline_aligner = option._geometry_warper = None


def heartlink_equal(bridge, frame, swapped):
    from heartlink import frames_equal_exact
    return frames_equal_exact(bridge.np, frame, swapped)


if __name__ == "__main__":
    # Vendor diagnostics may be verbose. Reserve stdout for the bounded frame wire.
    output = sys.stdout.buffer
    with contextlib.redirect_stdout(sys.stderr):
        run(json.loads(Path(sys.argv[1]).read_text(encoding="utf-8")), output)
