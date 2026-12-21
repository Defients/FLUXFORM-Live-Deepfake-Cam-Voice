"""Local-first generative Hyper-Realistic Restyle backends.

The media worker owns frame timing and final export.  This module owns only the
chunked visual transformation, provider-specific payload construction, model
acquisition metadata, and detailed non-secret inference logging.
"""

import json
import math
import os
from pathlib import Path
import shutil
import tempfile
import time
import urllib.request

import numpy as np


RESTYLE_PRESET = "hyper-realistic/1"
BACKEND_WAN_VACE = "wan-vace-local"
BACKEND_FAL_LTX = "fal-ltx23-render-to-real"
BACKENDS = (BACKEND_WAN_VACE, BACKEND_FAL_LTX)
CONTROL_MODES = ("gray", "depth")
WAN_MODEL_ID = "Wan-AI/Wan2.1-VACE-1.3B-diffusers"
WAN_MODEL_REVISION = "ec4d2cb062b548996b179d493fdd05340de702a1"
WAN_SOURCE_MODEL_ID = "Wan-AI/Wan2.1-VACE-1.3B"
WAN_SOURCE_REVISION = "574e6a744642ce3bee319afc31496b88bde8aac4"
DEPTH_MODEL_ID = "depth-anything/Depth-Anything-V2-Small-hf"
DEPTH_MODEL_REVISION = "5426e4f0f36572d16453bbda7a8389317b1bef99"
FAL_RESTYLE_ENDPOINT = "fal-ai/ltx-2.3-quality/render-to-real"
FAL_RESTORE_ENDPOINT = "fal-ai/seedvr/upscale/video"
REFERENCE_EXTENSIONS = (".png", ".jpg", ".jpeg", ".webp")
USER_REFERENCE_STEMS = ("restyle-realism-reference", "restyle-first-frame-anchor", "restyle-reference")
BUILTIN_REFERENCE_PARTS = ("assets", "identities", "genesis", "GENESIS-AEON.png")

DEFAULT_PROMPT = (
    "Photorealistic live-action footage of the same performer and scene, captured by a real camera with clean, "
    "balanced natural exposure, preserving the original motion, timing, camera framing, pose, facial expressions, "
    "gestures, composition, and scene layout without adding or removing people or objects. Realistic human skin "
    "texture with subtle pores and natural imperfections, detailed natural eyes, individual hair strands, fabric "
    "texture, natural lighting, shadows, depth, and ordinary camera detail. Stable identity "
    "and temporally consistent clean detail across every frame."
)
DEFAULT_NEGATIVE_PROMPT = (
    "cartoon, anime, CGI, doll-like skin, plastic texture, wax figure, blur, low resolution, compression "
    "artifacts, sensor noise, film grain, scanlines, banding, underexposed, flicker, temporal jitter, warped "
    "anatomy, changing facial identity, identity drift, melted hands, unstable eyes, mouth flicker, unrealistic "
    "lighting, over-smoothing, overexposed, worst quality, low quality, deformed, disfigured, extra fingers, "
    "extra people, crowd, added objects, text, subtitles, watermark, logo, picture-in-picture, screen border, "
    "monitor, television, poorly drawn hands, poorly drawn faces"
)

WAN_REQUIRED_FILES = (
    "model_index.json",
    "scheduler/scheduler_config.json",
    "text_encoder/config.json",
    "text_encoder/model-00001-of-00003.safetensors",
    "text_encoder/model-00002-of-00003.safetensors",
    "text_encoder/model-00003-of-00003.safetensors",
    "text_encoder/model.safetensors.index.json",
    "tokenizer/special_tokens_map.json",
    "tokenizer/spiece.model",
    "tokenizer/tokenizer.json",
    "tokenizer/tokenizer_config.json",
    "transformer/config.json",
    "transformer/diffusion_pytorch_model-00001-of-00002.safetensors",
    "transformer/diffusion_pytorch_model-00002-of-00002.safetensors",
    "transformer/diffusion_pytorch_model.safetensors.index.json",
    "vae/config.json",
    "vae/diffusion_pytorch_model.safetensors",
)
DEPTH_REQUIRED_FILES = ("config.json", "model.safetensors", "preprocessor_config.json")


class RestyleError(ValueError):
    pass


def default_model_root():
    override = os.environ.get("FLUXFORM_CHRONOTRIX_WAN_VACE_MODEL")
    if override:
        return Path(override)
    local = os.environ.get("LOCALAPPDATA")
    if local:
        return Path(local) / "FLUXFORM" / "chronotrix" / "restyle-models" / "wan2.1-vace-1.3b-diffusers"
    return Path.home() / ".fluxform" / "chronotrix" / "restyle-models" / "wan2.1-vace-1.3b-diffusers"


def default_depth_root():
    override = os.environ.get("FLUXFORM_CHRONOTRIX_DEPTH_MODEL")
    if override:
        return Path(override)
    return default_model_root().parent / "depth-anything-v2-small-hf"


def _reference_token(text):
    return "".join(character.casefold() for character in text if character.isalnum())


def _first_frame_anchor_rank(suffix):
    if "firstframeanchor" in suffix:
        return 0
    if "firstframe" in suffix:
        return 1
    if "frameanchor" in suffix:
        return 2
    if "realismreference" in suffix:
        return 3
    if "reference" in suffix:
        return 4
    if "anchor" in suffix:
        return 5
    return None


def find_first_frame_anchor(source):
    """Find a content-matched photoreal first-frame anchor beside a source video.

    The raw source frame is deliberately not used: for render-to-real input it
    usually carries the very CG appearance the job is trying to remove.  A
    caller-supplied ``<video>-first-frame.png`` (or a close naming variant) is
    the useful automatic anchor.
    """
    try:
        source = Path(source)
        stem = _reference_token(source.stem)
        if not stem or not source.parent.is_dir():
            return None
        best = None
        best_key = None
        for candidate in source.parent.iterdir():
            if not candidate.is_file() or candidate.suffix.lower() not in REFERENCE_EXTENSIONS:
                continue
            name = _reference_token(candidate.stem)
            if not name.startswith(stem):
                continue
            rank = _first_frame_anchor_rank(name[len(stem):])
            if rank is None:
                continue
            key = (rank, len(name), candidate.name.casefold())
            if best is None or key < best_key:
                best = candidate
                best_key = key
        return best
    except (OSError, ValueError):
        return None


def default_application_root():
    return Path(__file__).resolve().parent.parent


def default_state_root(application_root=None):
    isolated = os.environ.get("FLUXFORM_IDENTITY_STATE_ROOT")
    if isolated:
        return Path(isolated).resolve()
    return Path(application_root) if application_root is not None else default_application_root()


def user_default_reference(state_root=None):
    root = Path(state_root) if state_root is not None else default_state_root()
    settings = root / "settings"
    for stem in USER_REFERENCE_STEMS:
        for extension in REFERENCE_EXTENSIONS:
            candidate = settings / (stem + extension)
            if candidate.is_file() and candidate.stat().st_size:
                return candidate
    return None


def bundled_default_reference(application_root=None):
    root = Path(application_root) if application_root is not None else default_application_root()
    candidate = root.joinpath(*BUILTIN_REFERENCE_PARTS)
    return candidate if candidate.is_file() and candidate.stat().st_size else None


def default_config():
    return {
        "schema": 1,
        "preset": RESTYLE_PRESET,
        "backend": BACKEND_WAN_VACE,
        "model": {"id": WAN_MODEL_ID, "revision": WAN_MODEL_REVISION},
        "prompt": DEFAULT_PROMPT,
        "negative_prompt": DEFAULT_NEGATIVE_PROMPT,
        "transformation_strength": .8,
        "source_adherence": .6,
        "control_mode": "gray",
        "seed": 20261211,
        "num_inference_steps": None,
        "guidance_scale": 5.0,
        "reference_image": None,
        "generate_anchor": False,
        "temporal_reference": True,
        "restore_first": True,
        "cloud_upload_consent": False,
        "cloud_cost_acknowledged": False,
        "chunking": {"target_frames": 73, "context_frames": 8, "max_frames": 81},
        "provider": {
            "endpoint": FAL_RESTYLE_ENDPOINT,
            "restore_endpoint": FAL_RESTORE_ENDPOINT,
        },
    }


def _bounded_number(config, key, minimum, maximum):
    try:
        value = float(config[key])
    except (TypeError, ValueError) as error:
        raise RestyleError(f"{key} must be a number.") from error
    if not minimum <= value <= maximum:
        raise RestyleError(f"{key} must be between {minimum} and {maximum}.")
    return value


def normalize_config(overrides=None):
    config = default_config()
    if overrides:
        for key, value in overrides.items():
            if key == "provider" and isinstance(value, dict):
                config["provider"].update(value)
            elif key == "chunking" and isinstance(value, dict):
                config["chunking"].update(value)
            elif key in config:
                config[key] = value
            else:
                raise RestyleError(f"Unsupported restyle setting {key}.")
    if config["schema"] != 1 or config["preset"] != RESTYLE_PRESET:
        raise RestyleError("Unsupported Hyper-Realistic Restyle preset.")
    if config["backend"] not in BACKENDS:
        raise RestyleError("Choose a supported Hyper-Realistic Restyle backend.")
    if config["control_mode"] not in CONTROL_MODES:
        raise RestyleError("Choose a supported restyle control mode.")
    for key in ("prompt", "negative_prompt"):
        if not isinstance(config[key], str) or not config[key].strip():
            raise RestyleError(f"{key} must not be empty.")
        config[key] = " ".join(config[key].split())
        if len(config[key]) > 4000:
            raise RestyleError(f"{key} exceeds the supported length.")
    config["transformation_strength"] = _bounded_number(config, "transformation_strength", 0, 1)
    config["source_adherence"] = _bounded_number(config, "source_adherence", 0, 1)
    config["guidance_scale"] = _bounded_number(config, "guidance_scale", 1, 20)
    try:
        config["seed"] = int(config["seed"])
    except (TypeError, ValueError) as error:
        raise RestyleError("seed must be an integer.") from error
    if not 0 <= config["seed"] <= 2**31 - 1:
        raise RestyleError("seed must be between 0 and 2147483647.")
    if config["num_inference_steps"] is not None:
        try:
            config["num_inference_steps"] = int(config["num_inference_steps"])
        except (TypeError, ValueError) as error:
            raise RestyleError("num_inference_steps must be an integer.") from error
        if not 8 <= config["num_inference_steps"] <= 100:
            raise RestyleError("num_inference_steps must be between 8 and 100.")
    for key in ("temporal_reference", "restore_first", "cloud_upload_consent", "cloud_cost_acknowledged",
                "generate_anchor"):
        config[key] = bool(config[key])
    reference = config["reference_image"]
    if reference is not None:
        if not isinstance(reference, dict) or not reference.get("path") or not reference.get("sha256"):
            raise RestyleError("reference_image requires a validated path and sha256 digest.")
    chunking = config["chunking"]
    try:
        target = int(chunking["target_frames"])
        context = int(chunking["context_frames"])
        maximum = int(chunking["max_frames"])
    except (TypeError, ValueError) as error:
        raise RestyleError("Restyle chunking values must be integers.") from error
    if not 1 <= target < maximum <= 241 or not 0 <= context < maximum or target + context > maximum:
        raise RestyleError("Restyle chunking must satisfy target + context <= max_frames.")
    if (maximum - 1) % 4:
        raise RestyleError("Restyle max_frames must be a Wan-compatible 4n+1 count.")
    config["chunking"] = {"target_frames": target, "context_frames": context, "max_frames": maximum}
    if config["backend"] == BACKEND_FAL_LTX and not (
            config["cloud_upload_consent"] and config["cloud_cost_acknowledged"]):
        raise RestyleError("Cloud restyle requires explicit upload and per-job cost authorization for this job.")
    if config["backend"] == BACKEND_FAL_LTX and config["num_inference_steps"] is not None and (
            config["num_inference_steps"] > 30):
        raise RestyleError("The fal.ai render-to-real backend supports at most 30 inference steps.")
    return config


def quality_settings(config, quality):
    steps = config.get("num_inference_steps")
    if quality == "max-quality/1":
        return {
            "steps": steps or 50,
            "max_edge": 832,
            "pixel_budget": 832 * 480,
            "cloud_resolution": "720p",
            "cloud_video_quality": "maximum",
            "cloud_steps": steps or 30,
            "cloud_intensity": "strong-v2",
            "detail_refine": True,
        }
    return {
        "steps": steps or 30,
        "max_edge": 736,
        "pixel_budget": 736 * 416,
        "cloud_resolution": "480p",
        "cloud_video_quality": "high",
        "cloud_steps": steps or 15,
        "cloud_intensity": "strong",
        "detail_refine": False,
    }


def inference_size(width, height, quality):
    settings = quality_settings({"num_inference_steps": None}, quality)
    scale = min(settings["max_edge"] / max(width, height),
                math.sqrt(settings["pixel_budget"] / float(width * height)))
    inner_w = max(16, int(width * scale) // 16 * 16)
    inner_h = max(16, int(height * scale) // 16 * 16)
    return inner_w, inner_h


def valid_wan_frame_count(count):
    count = max(9, int(count))
    remainder = (count - 1) % 4
    if remainder:
        count += 4 - remainder
    return count


def missing_files(root, names):
    root = Path(root)
    return [name for name in names if not (root / name).is_file() or not (root / name).stat().st_size]


def module_versions(names):
    import importlib.metadata
    import importlib.util

    distributions = {"PIL": "Pillow", "fal_client": "fal-client"}
    result = {}
    for name in names:
        if importlib.util.find_spec(name) is None:
            result[name] = None
            continue
        try:
            result[name] = importlib.metadata.version(distributions.get(name, name))
        except importlib.metadata.PackageNotFoundError:
            result[name] = "present"
    return result


def quick_cuda_details():
    if os.name != "nt":
        return False, "CUDA probe unavailable on this platform", 0
    try:
        import subprocess
        completed = subprocess.run(
            ["nvidia-smi", "--query-gpu=name,memory.total", "--format=csv,noheader,nounits"],
            capture_output=True, text=True, timeout=2, creationflags=getattr(subprocess, "CREATE_NO_WINDOW", 0))
        if completed.returncode != 0 or not completed.stdout.strip():
            return False, "CUDA GPU not detected", 0
        name, memory = completed.stdout.strip().splitlines()[0].split(",", 1)
        return True, name.strip(), int(memory.strip()) * 1024 * 1024
    except Exception as error:
        return False, str(error), 0


def capabilities():
    versions = module_versions(("torch", "diffusers", "transformers", "accelerate", "PIL", "fal_client"))
    root = default_model_root()
    depth_root = default_depth_root()
    missing = missing_files(root, WAN_REQUIRED_FILES)
    depth_missing = missing_files(depth_root, DEPTH_REQUIRED_FILES)
    cuda, cuda_detail, vram = quick_cuda_details()
    local_missing = [name for name in ("torch", "diffusers", "transformers", "accelerate", "PIL") if not versions.get(name)]
    local_available = not local_missing and cuda and not missing
    fal_available = bool(versions.get("fal_client")) and bool(os.environ.get("FAL_KEY"))
    return {
        "available": local_available or fal_available,
        "default_config": default_config(),
        "local_model_root": str(root),
        "depth_model_root": str(depth_root),
        "backends": {
            BACKEND_WAN_VACE: {
                "available": local_available,
                "runtime_ready": not local_missing and cuda,
                "model_ready": not missing,
                "depth_model_ready": not depth_missing,
                "missing_modules": local_missing,
                "missing_model_files": len(missing),
                "missing_depth_files": len(depth_missing),
                "cuda": cuda,
                "cuda_detail": cuda_detail,
                "vram_bytes": vram,
                "model": {"id": WAN_MODEL_ID, "revision": WAN_MODEL_REVISION, "license": "apache-2.0"},
            },
            BACKEND_FAL_LTX: {
                "available": fal_available,
                "key_present": bool(os.environ.get("FAL_KEY")),
                "endpoint": FAL_RESTYLE_ENDPOINT,
                "restore_endpoint": FAL_RESTORE_ENDPOINT,
                "cloud": True,
            },
        },
    }


def acquire_assets(model_root=None, depth_root=None, include_depth=True, progress=print):
    from huggingface_hub import hf_hub_download, snapshot_download

    model_root = Path(model_root) if model_root else default_model_root()
    depth_root = Path(depth_root) if depth_root else default_depth_root()
    model_root.mkdir(parents=True, exist_ok=True)
    progress(f"Downloading {WAN_MODEL_ID}@{WAN_MODEL_REVISION} to {model_root}")
    snapshot_download(WAN_MODEL_ID, revision=WAN_MODEL_REVISION, local_dir=str(model_root),
                      allow_patterns=["model_index.json", "scheduler/**", "text_encoder/**", "tokenizer/**",
                                      "transformer/**", "vae/**"])
    license_target = model_root / "LICENSE.upstream.txt"
    if not license_target.is_file():
        license_source = hf_hub_download(WAN_SOURCE_MODEL_ID, "LICENSE.txt", revision=WAN_SOURCE_REVISION)
        shutil.copyfile(license_source, license_target)
    missing = missing_files(model_root, WAN_REQUIRED_FILES)
    if missing:
        raise RestyleError("Wan VACE acquisition is incomplete: " + ", ".join(missing[:4]))
    depth_files = {}
    if include_depth:
        depth_root.mkdir(parents=True, exist_ok=True)
        progress(f"Downloading {DEPTH_MODEL_ID}@{DEPTH_MODEL_REVISION} to {depth_root}")
        snapshot_download(DEPTH_MODEL_ID, revision=DEPTH_MODEL_REVISION, local_dir=str(depth_root),
                          allow_patterns=["config.json", "model.safetensors", "preprocessor_config.json", "README.md"])
        missing_depth = missing_files(depth_root, DEPTH_REQUIRED_FILES)
        if missing_depth:
            raise RestyleError("Depth-control acquisition is incomplete: " + ", ".join(missing_depth))
        depth_files = {name: (depth_root / name).stat().st_size for name in DEPTH_REQUIRED_FILES}
    manifest = {
        "schema": 1,
        "acquired_utc": time.strftime("%Y-%m-%dT%H:%M:%SZ", time.gmtime()),
        "wan_vace": {
            "diffusers_model": WAN_MODEL_ID,
            "diffusers_revision": WAN_MODEL_REVISION,
            "source_model": WAN_SOURCE_MODEL_ID,
            "source_revision": WAN_SOURCE_REVISION,
            "license": "apache-2.0",
            "files": {name: (model_root / name).stat().st_size for name in WAN_REQUIRED_FILES},
        },
        "depth_control": {
            "model": DEPTH_MODEL_ID,
            "revision": DEPTH_MODEL_REVISION,
            "license": "apache-2.0",
            "files": depth_files,
        } if include_depth else None,
    }
    (model_root.parent / "restyle-acquisition.json").write_text(json.dumps(manifest, indent=2), encoding="utf-8")
    progress("Restyle asset acquisition completed.")
    return manifest


def json_safe(value):
    if isinstance(value, dict):
        return {str(key): json_safe(item) for key, item in value.items()}
    if isinstance(value, (list, tuple)):
        return [json_safe(item) for item in value]
    if isinstance(value, (str, int, float, bool)) or value is None:
        return value
    return str(value)


class RestyleLogger:
    def __init__(self, job):
        self.path = job / "restyle-log.jsonl"

    def log(self, event, **fields):
        row = {"time": time.strftime("%Y-%m-%dT%H:%M:%SZ", time.gmtime()), "event": event}
        row.update(json_safe(fields))
        with self.path.open("a", encoding="utf-8") as output:
            output.write(json.dumps(row, ensure_ascii=True, allow_nan=False) + "\n")
            output.flush()


def control_scale(config):
    adherence = float(config["source_adherence"])
    return round(max(.05, min(1.25, adherence)), 4)


def effective_step_count(steps, strength):
    steps = int(steps)
    strength = max(.05, min(1.0, float(strength)))
    return min(max(1, int(steps * strength)), steps)


class StrengthScheduler:
    """Present a truncated video-to-video timestep schedule without corrupting scheduler state."""

    def __init__(self, scheduler, strength):
        self.scheduler = scheduler
        self.strength = max(.05, min(1.0, float(strength)))
        self.active_timesteps = None

    def set_timesteps(self, num_inference_steps, *args, **kwargs):
        result = self.scheduler.set_timesteps(num_inference_steps, *args, **kwargs)
        full = self.scheduler.timesteps
        init_timestep = effective_step_count(num_inference_steps, self.strength)
        t_start = max(num_inference_steps - init_timestep, 0)
        self.active_timesteps = full[t_start * self.scheduler.order:]
        return result

    @property
    def timesteps(self):
        if self.active_timesteps is not None:
            return self.active_timesteps
        return self.scheduler.timesteps

    def step(self, *args, **kwargs):
        return self.scheduler.step(*args, **kwargs)

    def __getattr__(self, name):
        return getattr(self.scheduler, name)


def fal_restyle_payload(config, quality, video_url, frame_count, fps, reference_url=None):
    settings = quality_settings(config, quality)
    prompt = config["prompt"]
    if not prompt.startswith("3DREAL"):
        prompt = "3DREAL. Make it photorealistic. " + prompt
    payload = {
        "video_url": video_url,
        "prompt": prompt,
        "negative_prompt": config["negative_prompt"],
        "intensity": settings["cloud_intensity"],
        "resolution": settings["cloud_resolution"],
        "frames_per_second": float(fps),
        "num_frames": int(frame_count),
        "num_inference_steps": int(settings["cloud_steps"]),
        "guidance_scale": float(config["guidance_scale"]),
        "enable_detail_refine": bool(settings["detail_refine"]),
        "detail_refine_strength": .75,
        "enable_prompt_expansion": False,
        "generate_audio": False,
        "seed": int(config["seed"]),
        "video_quality": settings["cloud_video_quality"],
    }
    if reference_url:
        payload["image_url"] = reference_url
    return payload


def fal_restore_payload(video_url, seed):
    return {
        "video_url": video_url,
        "upscale_mode": "factor",
        "upscale_factor": 1.0,
        "noise_scale": .1,
        "seed": int(seed),
        "output_format": "X264 (.mp4)",
        "output_quality": "high",
    }


def encode_chunk_video(path, frames, fps):
    import av

    if not frames:
        raise RestyleError("Cannot encode an empty restyle chunk.")
    height, width = frames[0].shape[:2]
    with av.open(str(path), "w") as output:
        stream = output.add_stream("libx264", rate=fps)
        stream.width, stream.height = width, height
        stream.pix_fmt = "yuv420p"
        stream.options = {"crf": "10", "preset": "fast"}
        for image in frames:
            rgb = np.ascontiguousarray(image[:, :, ::-1])
            frame = av.VideoFrame.from_ndarray(rgb, format="rgb24").reformat(width=width, height=height, format="yuv420p")
            for packet in stream.encode(frame):
                output.mux(packet)
        for packet in stream.encode(None):
            output.mux(packet)


def decode_video_frames(path):
    import av

    frames = []
    with av.open(str(path)) as container:
        stream = container.streams.video[0]
        for frame in container.decode(stream):
            frames.append(frame.reformat(format="bgr24").to_ndarray().copy())
    return frames


def resize_bgr(image, width, height):
    from PIL import Image

    rgb = Image.fromarray(image[:, :, ::-1], "RGB")
    resized = rgb.resize((width, height), Image.Resampling.LANCZOS)
    return np.asarray(resized, dtype=np.uint8)[:, :, ::-1].copy()


def denoise_control_frame(image):
    try:
        import cv2
    except Exception as error:
        raise RestyleError("Restore-first local control cleanup requires opencv-python-headless.") from error
    return cv2.fastNlMeansDenoisingColored(image, None, 6, 6, 7, 21)


class WanVACEBackend:
    def __init__(self, config, quality, source_width, source_height, logger):
        self.config = config
        self.quality = quality
        self.source_width = source_width
        self.source_height = source_height
        self.logger = logger
        self.inner_width, self.inner_height = inference_size(source_width, source_height, quality)
        self.pipeline = None
        self.depth_estimator = None
        self.reference = None
        self.last_output = None
        self.step_override = None
        self.torch = None
        self.prompt_embeds = None
        self.negative_prompt_embeds = None

    def __enter__(self):
        self.load()
        return self

    def __exit__(self, *_):
        if self.pipeline is not None:
            del self.pipeline
            self.pipeline = None
        if self.depth_estimator is not None:
            del self.depth_estimator
            self.depth_estimator = None
        self.prompt_embeds = None
        self.negative_prompt_embeds = None
        if self.torch is not None and self.torch.cuda.is_available():
            self.torch.cuda.empty_cache()

    def load(self):
        import torch
        from diffusers import AutoencoderKLWan, WanVACEPipeline
        from diffusers.schedulers.scheduling_unipc_multistep import UniPCMultistepScheduler
        from PIL import Image

        self.torch = torch
        root = default_model_root()
        missing = missing_files(root, WAN_REQUIRED_FILES)
        if missing:
            raise RestyleError(
                "The local Wan VACE model is not installed. Run worker.py acquire-restyle or set "
                "FLUXFORM_CHRONOTRIX_WAN_VACE_MODEL. Missing files: " + ", ".join(missing[:3]))
        if not torch.cuda.is_available():
            raise RestyleError("Local Hyper-Realistic Restyle requires a CUDA-capable GPU on this runtime.")
        started = time.monotonic()
        self.encode_prompts(root)
        vae = AutoencoderKLWan.from_pretrained(str(root), subfolder="vae", torch_dtype=torch.float32,
                                               local_files_only=True)
        pipe = WanVACEPipeline.from_pretrained(str(root), vae=vae, text_encoder=None,
                                               torch_dtype=torch.bfloat16, local_files_only=True)
        pipe.scheduler = UniPCMultistepScheduler.from_config(pipe.scheduler.config, flow_shift=3.0)
        pipe.enable_model_cpu_offload()
        self.pipeline = pipe
        reference = self.config.get("reference_image")
        if reference:
            self.reference = Image.open(reference["path"]).convert("RGB")
        if self.config["control_mode"] == "depth":
            depth_root = default_depth_root()
            depth_missing = missing_files(depth_root, DEPTH_REQUIRED_FILES)
            if depth_missing:
                raise RestyleError("Depth control is not installed. Run worker.py acquire-restyle.")
            from transformers import pipeline as transformers_pipeline
            self.depth_estimator = transformers_pipeline("depth-estimation", model=str(depth_root), device=0)
        self.logger.log("backend_ready", backend=BACKEND_WAN_VACE, model=WAN_MODEL_ID,
                        revision=WAN_MODEL_REVISION, load_seconds=round(time.monotonic() - started, 3),
                        input_resolution=[self.source_width, self.source_height],
                        inference_resolution=[self.inner_width, self.inner_height],
                        cuda_device=torch.cuda.get_device_name(0),
                        vram_total_bytes=int(torch.cuda.get_device_properties(0).total_memory),
                        offload="diffusers model cpu offload")

    def encode_prompts(self, root):
        import gc
        import hashlib
        from safetensors.torch import load_file, save_file
        from transformers import AutoTokenizer, UMT5EncoderModel

        torch = self.torch
        device = torch.device("cuda:0")
        encoder = None
        tokenizer = None
        started = time.monotonic()
        cache_key = hashlib.sha256((WAN_MODEL_REVISION + "\n" + self.config["prompt"] + "\n" +
                                    self.config["negative_prompt"]).encode("utf-8")).hexdigest()
        cache_path = Path(root) / "prompt-cache" / (cache_key + ".safetensors")
        if cache_path.is_file():
            tensors = load_file(str(cache_path))
            self.prompt_embeds = tensors["prompt"].to(device=device, dtype=torch.bfloat16)
            self.negative_prompt_embeds = tensors["negative_prompt"].to(device=device, dtype=torch.bfloat16)
            self.logger.log("text_encoder_ready", model="umt5-xxl", cache="hit",
                            embedding_shape=list(self.prompt_embeds.shape), device="cuda:0")
            return

        def batch_encode(texts):
            inputs = tokenizer(texts, padding="max_length", max_length=512, truncation=True,
                               add_special_tokens=True, return_attention_mask=True, return_tensors="pt")
            input_ids, mask = inputs.input_ids.to(device), inputs.attention_mask.to(device)
            with torch.inference_mode():
                hidden = encoder(input_ids, mask).last_hidden_state
            lengths = mask.gt(0).sum(dim=1).long()
            output = []
            for row, length in zip(hidden, lengths):
                length = int(length.item())
                trimmed = row[:length]
                padded = torch.cat([trimmed, trimmed.new_zeros(512 - length, trimmed.size(1))], dim=0)
                output.append(padded.unsqueeze(0).detach())
            return output

        try:
            tokenizer = AutoTokenizer.from_pretrained(str(root), subfolder="tokenizer", local_files_only=True)
            encoder = UMT5EncoderModel.from_pretrained(
                str(root), subfolder="text_encoder", dtype=torch.bfloat16, local_files_only=True,
                low_cpu_mem_usage=True, device_map={"": device})
            self.prompt_embeds, self.negative_prompt_embeds = batch_encode(
                [self.config["prompt"], self.config["negative_prompt"]])
            cache_path.parent.mkdir(parents=True, exist_ok=True)
            save_file({"prompt": self.prompt_embeds.cpu(), "negative_prompt": self.negative_prompt_embeds.cpu()},
                      str(cache_path))
            self.logger.log("text_encoder_ready", model="umt5-xxl", seconds=round(time.monotonic() - started, 3),
                            embedding_shape=list(self.prompt_embeds.shape), device="cuda:0", cache="written",
                            vram_allocated_bytes=int(torch.cuda.memory_allocated(0)))
        finally:
            if encoder is not None:
                del encoder
            if tokenizer is not None:
                del tokenizer
            gc.collect()
            torch.cuda.empty_cache()

    def resize_source_frame(self, image):
        from PIL import Image

        rgb = image[:, :, ::-1]
        return Image.fromarray(rgb, "RGB").resize((self.inner_width, self.inner_height), Image.Resampling.LANCZOS)

    def control_from_resized(self, pil):
        from PIL import Image

        if self.config["restore_first"]:
            bgr = np.asarray(pil, dtype=np.uint8)[:, :, ::-1].copy()
            restored = denoise_control_frame(bgr)
            pil = Image.fromarray(restored[:, :, ::-1], "RGB")
        if self.config["control_mode"] == "gray":
            array = np.asarray(pil, dtype=np.float32)
            luma = array[:, :, 0] * .2126 + array[:, :, 1] * .7152 + array[:, :, 2] * .0722
            gray = np.clip(np.rint(luma), 0, 255).astype(np.uint8)
            return Image.fromarray(np.stack((gray, gray, gray), axis=2), "RGB")
        if self.depth_estimator is None:
            raise RestyleError("Depth control did not initialize.")
        result = self.depth_estimator(pil)
        depth = result.get("depth") if isinstance(result, dict) else None
        if depth is None:
            raise RestyleError("Depth control did not return a depth image.")
        return depth.convert("RGB").resize((self.inner_width, self.inner_height), Image.Resampling.BILINEAR)

    def preprocess_frame(self, image):
        return self.control_from_resized(self.resize_source_frame(image))

    def conditioning_references(self):
        references = []
        if self.reference is not None:
            references.append(self.reference)
        if self.config["temporal_reference"] and self.last_output is not None and self.last_output is not self.reference:
            references.append(self.last_output)
        return references

    def prepare_images(self, frames):
        controls = []
        sources = []
        for frame in frames:
            if callable(frame):
                frame = frame()
            source = self.resize_source_frame(frame)
            sources.append(source)
            controls.append(self.control_from_resized(source))
        return controls, sources

    def control_images(self, frames):
        return self.prepare_images(frames)[0]

    def initial_latents(self, source_images, reference_count, timestep, generator):
        """Encode the source video and noise it to the first active video-to-video timestep."""
        if float(self.config["transformation_strength"]) >= .999:
            return None
        torch = self.torch
        pipe = self.pipeline
        device = torch.device("cuda" if torch.cuda.is_available() else "cpu")
        with torch.no_grad():
            video = pipe.video_processor.preprocess_video(
                source_images, height=self.inner_height, width=self.inner_width).to(device, dtype=torch.float32)
            encoded = pipe.vae.encode(video)
            if hasattr(encoded, "latent_dist"):
                init = encoded.latent_dist.mode()
            elif hasattr(encoded, "latents"):
                init = encoded.latents
            else:
                raise RestyleError("Wan VAE did not expose source latents.")
            latents_mean = torch.tensor(pipe.vae.config.latents_mean, device=device, dtype=torch.float32).view(
                1, pipe.vae.config.z_dim, 1, 1, 1)
            latents_std = 1.0 / torch.tensor(pipe.vae.config.latents_std, device=device, dtype=torch.float32).view(
                1, pipe.vae.config.z_dim, 1, 1, 1)
            init = ((init.float() - latents_mean) * latents_std).to(torch.float32)
            reference_shape = list(init.shape)
            reference_shape[2] = int(reference_count)
            if reference_count:
                init = torch.cat([init.new_zeros(reference_shape), init], dim=2)
            noise = torch.randn(init.shape, generator=generator, device="cpu", dtype=torch.float32).to(device)
            noisy = pipe.scheduler.add_noise(init, noise, timestep.to(device))
            if reference_count:
                noisy[:, :, :reference_count] = noise[:, :, :reference_count]
            return noisy.detach()

    def render_sequence(self, context_frames, target_frames, start_index, progress):
        return list(self.iter_sequence(context_frames, target_frames, start_index, progress))

    def set_reference_image(self, image):
        """Install a runtime-generated or restored first-frame anchor as the static realism reference."""
        self.reference = image.convert("RGB")

    def generate_first_frame_anchor(self, frames, progress):
        """Render a short high-step bootstrap clip and return frame zero as a PIL anchor image.

        The bootstrap reuses the ordinary chunk path so the anchor is exactly the
        kind of frame this backend produces; the elevated step count is affordable
        because only one Wan-compatible minimum-length clip is rendered.  The
        temporal-chain state is restored afterwards: the bootstrap clip must not
        become the "previous frame" of the real first chunk.
        """
        if self.pipeline is None:
            raise RestyleError("Wan VACE backend is not initialized.")
        frames = list(frames)[:9]
        if not frames:
            raise RestyleError("Cannot generate a first-frame anchor without source frames.")
        steps = quality_settings(self.config, self.quality)["steps"]
        self.step_override = min(max(int(round(steps * 1.5)), steps), 60)
        saved_output = self.last_output
        self.last_output = None
        try:
            output = self.render_sequence([], frames, 0, progress)
        finally:
            self.step_override = None
            self.last_output = saved_output
        if not output:
            raise RestyleError("First-frame anchor generation returned no frames.")
        from PIL import Image
        return Image.fromarray(output[0][:, :, ::-1], "RGB")

    def iter_sequence(self, context_frames, target_frames, start_index, progress):
        if self.pipeline is None:
            raise RestyleError("Wan VACE backend is not initialized.")
        combined = list(context_frames) + list(target_frames)
        if not target_frames:
            return []
        original_count = len(combined)
        padded_count = valid_wan_frame_count(original_count)
        while len(combined) < padded_count:
            combined.append(combined[-1])
        settings = quality_settings(self.config, self.quality)
        steps = int(self.step_override or settings["steps"])
        scale = control_scale(self.config)
        seed = int(self.config["seed"]) + int(start_index)
        control, source_images = self.prepare_images(combined)
        references = self.conditioning_references()
        generator = self.torch.Generator(device="cpu").manual_seed(seed)
        strength = float(self.config["transformation_strength"])
        original_scheduler = self.pipeline.scheduler
        scheduler = StrengthScheduler(original_scheduler, strength)
        scheduler.set_timesteps(
            steps, device=self.torch.device("cuda" if self.torch.cuda.is_available() else "cpu"))
        active_steps = len(scheduler.timesteps)
        latent_timestep = scheduler.timesteps[:1].repeat(1)
        latents = self.initial_latents(source_images, len(references), latent_timestep, generator)
        del source_images
        started = time.monotonic()

        def step_callback(pipe, step, timestep, callback_kwargs):
            progress({"stage": "diffusion", "step": int(step) + 1, "steps": active_steps,
                      "timestep": int(timestep) if hasattr(timestep, "__int__") else str(timestep)})
            return callback_kwargs

        self.logger.log("backend_chunk_start", backend=BACKEND_WAN_VACE, start_frame=start_index,
                        purpose="first-frame-anchor" if self.step_override else "chunk",
                        target_frames=len(target_frames), context_frames=len(context_frames),
                        input_frames=original_count, padded_frames=padded_count,
                        prompt=self.config["prompt"], negative_prompt=self.config["negative_prompt"],
                        transformation_strength=self.config["transformation_strength"],
                        source_adherence=self.config["source_adherence"],
                        conditioning_scale=scale, control_mode=self.config["control_mode"],
                        restore_first=self.config["restore_first"], seed=seed, steps=steps,
                        effective_steps=active_steps,
                        guidance_scale=self.config["guidance_scale"],
                        reference_images=len(references),
                        inference_resolution=[self.inner_width, self.inner_height])
        self.pipeline.scheduler = scheduler
        try:
            result = self.pipeline(
                video=control,
                mask=None,
                reference_images=references or None,
                prompt=None,
                negative_prompt=None,
                prompt_embeds=self.prompt_embeds,
                negative_prompt_embeds=self.negative_prompt_embeds,
                conditioning_scale=scale,
                height=self.inner_height,
                width=self.inner_width,
                num_frames=padded_count,
                num_inference_steps=steps,
                guidance_scale=float(self.config["guidance_scale"]),
                generator=generator,
                latents=latents,
                output_type="np",
                callback_on_step_end=step_callback,
                callback_on_step_end_tensor_inputs=["latents"],
            )
        finally:
            self.pipeline.scheduler = original_scheduler
        frames = result.frames[0]
        if isinstance(frames, list):
            frames = np.stack([np.asarray(frame) for frame in frames], axis=0)
        frames = np.asarray(frames)
        if frames.ndim != 4:
            raise RestyleError("Wan VACE returned an unexpected video tensor shape.")
        if np.issubdtype(frames.dtype, np.floating):
            frames = np.clip(frames, 0, 1) * 255
        frames = np.rint(frames).astype(np.uint8)
        first_target = len(context_frames)
        selected = frames[first_target:first_target + len(target_frames)]
        if len(selected) != len(target_frames):
            raise RestyleError("Wan VACE returned fewer frames than requested.")
        if self.torch.cuda.is_available():
            self.torch.cuda.empty_cache()
        count = 0
        last_rgb = None
        from PIL import Image
        for frame in selected:
            pil = Image.fromarray(frame, "RGB")
            if pil.size != (self.source_width, self.source_height):
                pil = pil.resize((self.source_width, self.source_height), Image.Resampling.LANCZOS)
            rgb = np.asarray(pil, dtype=np.uint8)
            last_rgb = rgb.copy()
            count += 1
            yield rgb[:, :, ::-1].copy()
        if last_rgb is not None:
            self.last_output = Image.fromarray(last_rgb, "RGB")
        self.logger.log("chunk_complete", backend=BACKEND_WAN_VACE, start_frame=start_index,
                        target_frames=len(target_frames), seconds=round(time.monotonic() - started, 3),
                        output_frames=count, output_resolution=[self.source_width, self.source_height],
                        vram_allocated_bytes=int(self.torch.cuda.memory_allocated(0)),
                        vram_reserved_bytes=int(self.torch.cuda.memory_reserved(0)))


class FalRenderToRealBackend:
    def __init__(self, config, quality, source_width, source_height, logger, job):
        self.config = config
        self.quality = quality
        self.source_width = source_width
        self.source_height = source_height
        self.logger = logger
        self.job = job
        self.client = None
        self.generated_anchors = {}

    def note_cached_output(self, index, image):
        """Seed generated first-frame anchors when a job resumes from cache."""
        context = max(0, int(self.config["chunking"]["context_frames"]))
        index = int(index)
        self.generated_anchors[index] = image.copy()
        keep_from = max(0, index - context)
        self.generated_anchors = {key: value for key, value in self.generated_anchors.items() if key >= keep_from}

    def remember_generated_output(self, start_index, frames):
        """Retain exactly the generated frame needed as the next chunk's first-frame anchor."""
        context = max(0, int(self.config["chunking"]["context_frames"]))
        start_index = int(start_index)
        next_start = start_index + len(frames)
        anchor_index = next_start - context
        self.generated_anchors = {}
        if start_index <= anchor_index < next_start:
            self.generated_anchors[anchor_index] = frames[anchor_index - start_index].copy()

    def first_frame_anchor(self, start_index, context_count):
        anchor_index = int(start_index) - int(context_count)
        generated = self.generated_anchors.get(anchor_index)
        if generated is not None:
            return anchor_index, generated, "generated"
        configured = self.config.get("reference_image")
        if anchor_index == 0 and configured:
            return anchor_index, Path(configured["path"]), "configured"
        return anchor_index, None, "none"

    @staticmethod
    def write_bgr_png(path, image):
        from PIL import Image
        Image.fromarray(image[:, :, ::-1], "RGB").save(path, format="PNG")

    def __enter__(self):
        import fal_client
        if not os.environ.get("FAL_KEY"):
            raise RestyleError("FAL_KEY is not configured for the optional cloud backend.")
        self.client = fal_client
        self.logger.log("backend_ready", backend=BACKEND_FAL_LTX, endpoint=FAL_RESTYLE_ENDPOINT,
                        input_resolution=[self.source_width, self.source_height])
        return self

    def __exit__(self, *_):
        self.client = None

    def upload_file(self, path):
        return self.client.upload_file(str(path))

    def run_endpoint(self, endpoint, payload, progress, stage):
        def update(status):
            progress({"stage": stage, "provider_status": type(status).__name__})

        self.logger.log("cloud_submit", endpoint=endpoint, stage=stage,
                        payload={key: ("<url>" if key.endswith("_url") else value)
                                 for key, value in payload.items()})
        return self.client.subscribe(endpoint, arguments=payload, with_logs=False, interval=2,
                                     on_queue_update=update)

    def render_sequence(self, context_frames, target_frames, start_index, progress):
        combined = [(frame() if callable(frame) else frame)
                    for frame in list(context_frames) + list(target_frames)]
        if not target_frames:
            return []
        started = time.monotonic()
        settings = quality_settings(self.config, self.quality)
        with tempfile.TemporaryDirectory(prefix="fluxform-restyle-", dir=str(self.job)) as temporary:
            temporary = Path(temporary)
            chunk_path = temporary / "input.mp4"
            encode_chunk_video(chunk_path, combined, self._fps)
            video_url = self.upload_file(chunk_path)
            if self.config["restore_first"]:
                restore_payload = fal_restore_payload(video_url, int(self.config["seed"]) + start_index)
                restored = self.run_endpoint(FAL_RESTORE_ENDPOINT, restore_payload, progress, "cloud_restore")
                restored_video = restored.get("video", {}) if isinstance(restored, dict) else {}
                if not restored_video.get("url"):
                    raise RestyleError("Cloud restoration did not return a video URL.")
                video_url = restored_video["url"]
            anchor_index, anchor, reference_mode = self.first_frame_anchor(start_index, len(context_frames))
            reference_url = None
            if anchor is not None:
                if isinstance(anchor, np.ndarray):
                    anchor_path = temporary / "first-frame-anchor.png"
                    self.write_bgr_png(anchor_path, anchor)
                else:
                    anchor_path = Path(anchor)
                reference_url = self.upload_file(anchor_path)
            payload = fal_restyle_payload(self.config, self.quality, video_url, len(combined), self._fps,
                                          reference_url=reference_url)
            self.logger.log("backend_chunk_start", backend=BACKEND_FAL_LTX, start_frame=start_index,
                            target_frames=len(target_frames), context_frames=len(context_frames),
                            input_frames=len(combined), prompt=payload["prompt"],
                            negative_prompt=payload["negative_prompt"], intensity=payload["intensity"],
                            resolution=payload["resolution"], steps=payload["num_inference_steps"],
                            detail_refine=payload["enable_detail_refine"],
                            restore_first=self.config["restore_first"],
                            reference_mode=reference_mode, reference_anchor_index=anchor_index,
                            reference_uploaded=reference_url is not None,
                            cloud_upload_consent=self.config["cloud_upload_consent"],
                            cloud_cost_acknowledged=self.config["cloud_cost_acknowledged"])
            result = self.run_endpoint(FAL_RESTYLE_ENDPOINT, payload, progress, "cloud_restyle")
            video = result.get("video", {}) if isinstance(result, dict) else {}
            url = video.get("url")
            if not url:
                raise RestyleError("Cloud restyle did not return a video URL.")
            output_path = temporary / "output.mp4"
            with urllib.request.urlopen(url, timeout=120) as response:
                output_path.write_bytes(response.read())
            frames = decode_video_frames(output_path)
        if len(frames) < len(combined):
            raise RestyleError("Cloud restyle returned fewer frames than requested.")
        first_target = len(context_frames)
        selected = frames[first_target:first_target + len(target_frames)]
        output = []
        for frame in selected:
            if frame.shape[:2] != (self.source_height, self.source_width):
                frame = resize_bgr(frame, self.source_width, self.source_height)
            output.append(frame.copy())
        self.remember_generated_output(start_index, output)
        self.logger.log("chunk_complete", backend=BACKEND_FAL_LTX, start_frame=start_index,
                        target_frames=len(target_frames), seconds=round(time.monotonic() - started, 3),
                        output_frames=len(output), output_resolution=[self.source_width, self.source_height],
                        intensity=settings["cloud_intensity"], detail_refine=settings["detail_refine"])
        return output

    @property
    def _fps(self):
        return getattr(self, "fps", 24)

    @_fps.setter
    def _fps(self, value):
        self.fps = value


def create_backend(config, quality, source_width, source_height, logger, job, fps):
    config = normalize_config(config)
    if config["backend"] == BACKEND_WAN_VACE:
        return WanVACEBackend(config, quality, source_width, source_height, logger)
    backend = FalRenderToRealBackend(config, quality, source_width, source_height, logger, job)
    backend._fps = fps
    return backend
