"""Versioned CHRONOTRIX development worker. One writer per durable job."""

import argparse
import base64
from collections import Counter, deque
from concurrent.futures import ThreadPoolExecutor, TimeoutError as FutureTimeout
from contextlib import ExitStack, contextmanager, nullcontext
from fractions import Fraction
import hashlib
import json
import os
from pathlib import Path
import shutil
import struct
import subprocess
import sys
import threading
import time
import uuid
import zlib

# A portable runtime installs its own site-packages. In a development tree the
# optional restyle dependencies and the CUDA torch runtime can live outside the
# compact media-worker runtime; make those explicitly provisioned development
# overlays visible without ever falling back to the live engine interpreter.
sys.path.insert(0, str(Path(__file__).resolve().parent))


def dependency_overlays():
    paths = []
    # The user-acquired restyle runtime (torch + diffusers stack) installs
    # user-writably so machine installs and runtime upgrades never touch it.
    # Only completed installs — the manifest is written last — are visible.
    acquired = os.environ.get("FLUXFORM_CHRONOTRIX_RESTYLE_RUNTIME")
    if not acquired:
        local = os.environ.get("LOCALAPPDATA")
        acquired = str(Path(local) / "FLUXFORM" / "chronotrix" / "restyle-runtime") if local else None
    if acquired and (Path(acquired) / "restyle-runtime.json").is_file():
        paths.append(Path(acquired))
    explicit = os.environ.get("FLUXFORM_CHRONOTRIX_DEV_DEPS")
    if explicit:
        paths.extend(Path(item) for item in explicit.split(os.pathsep) if item)
    else:
        for parent in (Path(__file__).resolve().parent,) + tuple(Path(__file__).resolve().parents):
            candidate = parent / "artifacts" / "chronotrix" / "dev-deps"
            if candidate.is_dir():
                paths.append(candidate)
                break
    torch_override = os.environ.get("FLUXFORM_CHRONOTRIX_TORCH_SITE_PACKAGES")
    if torch_override:
        paths.append(Path(torch_override))
    else:
        for parent in (Path(__file__).resolve().parent,) + tuple(Path(__file__).resolve().parents):
            candidate = parent / "voxtrix" / "runtime-dev" / "Lib" / "site-packages"
            if (candidate / "torch").is_dir():
                paths.append(candidate)
                break
    return paths


for overlay in reversed(dependency_overlays()):
    if overlay.is_dir():
        sys.path.insert(0, str(overlay))

import av
import numpy as np
from av.video.reformatter import VideoReformatter

import media
import restyle
from subjects import (Decision, FRAME_REPLY, FRAME_REQUEST, appearance_similarity,
                         identity_verdict, parse_anchors)


PROTOCOL = 1
SCHEMA = 1
UNIT_SIZE = 8
MIN_FREE = 256 * 1024 * 1024
DEFAULT_CACHE = 12 * 1024 * 1024 * 1024
FRAME_HEADER = struct.Struct("<qqI")
RESTYLE_CHECKPOINT = struct.Struct("<qI32s")
TRANSFORM_WORKFLOWS = {"transform", "restyle-transform"}
RESTYLE_WORKFLOWS = {"restyle", "restyle-transform"}
ACTIVE = {"analyzing", "running", "finalizing"}
RESUMABLE = {"queued", "paused", "interrupted", "failed"}
WORKER_FILES = ("worker.py", "media.py", "transform.py", "subjects.py", "restyle.py")
# The immediately preceding shipped development runtime used the same Standard
# render and cache contract. Admit that exact fingerprint for existing jobs.
STANDARD_PREDECESSOR = {
    "worker.py": "990704e27313cc23dd01a887295db331728774d2e2de807f899185107dff8bb7",
    "media.py": "13038584acaad242839f6ed87f9ec6fcd8f6cc6dba4db1ddae3a3d8d57f32b93",
    "transform.py": "a10d4233dbf639a2c39494d5e014efb2af359e46914fd53a79565d0f7ba2ac9c",
    "subjects.py": "ff8568c6200be5efe54d14999d8f12c8f7726c0f7a43ce45e7705f38d8a823b2",
}
RESTYLE_PREDECESSOR = {
    "worker.py": "8bbcb8f2602bc7ea22d457f43c0adefb9869dc669a358e45dee156afffb18216",
    "media.py": "a6fc01a0224eb64a15c7af8d74fcf0c6e206eddd643f62d6b782bee9b3e0ec4c",
    "transform.py": "a10d4233dbf639a2c39494d5e014efb2af359e46914fd53a79565d0f7ba2ac9c",
    "subjects.py": "ff8568c6200be5efe54d14999d8f12c8f7726c0f7a43ce45e7705f38d8a823b2",
    "restyle.py": "02822c8a0316fe808341535a1f462899744895d1fd8dd4f094acd80d19dfea51",
}
RESTYLE_REFERENCE_PREDECESSOR = {
    "worker.py": "f4e7c7203c887572b1a849c5abf727a04ac2f0d5c398097e6f51bf6d7b1b33a6",
    "media.py": "a6fc01a0224eb64a15c7af8d74fcf0c6e206eddd643f62d6b782bee9b3e0ec4c",
    "transform.py": "a10d4233dbf639a2c39494d5e014efb2af359e46914fd53a79565d0f7ba2ac9c",
    "subjects.py": "ff8568c6200be5efe54d14999d8f12c8f7726c0f7a43ce45e7705f38d8a823b2",
    "restyle.py": "904217015b947a2b281333a5da880c48c4d4c0064fc26882d6f2d334ec5c2457",
}
ANCHOR_GENERATION_PREDECESSOR = {
    "worker.py": "cc9e12f204f09e7e03a6493844dcd8db1addbeb3f376df6f85c3775742972988",
    "media.py": "a6fc01a0224eb64a15c7af8d74fcf0c6e206eddd643f62d6b782bee9b3e0ec4c",
    "transform.py": "a10d4233dbf639a2c39494d5e014efb2af359e46914fd53a79565d0f7ba2ac9c",
    "subjects.py": "ff8568c6200be5efe54d14999d8f12c8f7726c0f7a43ce45e7705f38d8a823b2",
    "restyle.py": "ac8af5653166fe25599240f4b086477c9e623c8d3252efc354a6368f9e1fd422",
}
SUBJECT_INTELLIGENCE_PREDECESSOR = {
    "worker.py": "70981263dde8a86ff72ba9cf3ac921369951db9d52cc64c411eb1a847469e36d",
    "media.py": "a6fc01a0224eb64a15c7af8d74fcf0c6e206eddd643f62d6b782bee9b3e0ec4c",
    "transform.py": "a10d4233dbf639a2c39494d5e014efb2af359e46914fd53a79565d0f7ba2ac9c",
    "subjects.py": "ff8568c6200be5efe54d14999d8f12c8f7726c0f7a43ce45e7705f38d8a823b2",
    "restyle.py": "c9bb587a77ffa8a68fde4183c6c04895838fede40664f8fab73454e43d5f0356",
}
TIMING_PREDECESSOR = {
    "worker.py": "3a61551891bdb154a3e0d7d553b9c95ffb2b555626ee6f9f20810319381d3fda",
    "media.py": "a6fc01a0224eb64a15c7af8d74fcf0c6e206eddd643f62d6b782bee9b3e0ec4c",
    "transform.py": "3ccdf73b96f2aba28ec0ebce90846f0efbfa3aa3f63e182cab1691adcf7b7ddb",
    "subjects.py": "63e249158566ab8b9bc19dbba415af8e96415a6c0582488bb1c543227335edb9",
    "restyle.py": "c9bb587a77ffa8a68fde4183c6c04895838fede40664f8fab73454e43d5f0356"
}
# v2.0.1 shipped fingerprint (verified against the installed v2.0.1 copies).
# The following delta only added acquisition/probe surface (acquire-runtime,
# per-file model acquisition with byte progress, source-frames batch
# extraction, exact probe frame counts) and thread-safe event emission — no
# render, extraction or tracking behavior changed, so committed frames stay
# valid for every workflow while the subject tracker files remain unchanged.
RELEASE_2_0_1_PREDECESSOR = {
    "worker.py": "aa5e1a9dab45f479a3991851a80bdfd8467301b33abfa1a1d754f3f37dd74871",
    "media.py": "abf1b2f3bb4b299359fcca9350769e85ad3404f473282cfc9cf701a51c0ea083",
    "transform.py": "3ccdf73b96f2aba28ec0ebce90846f0efbfa3aa3f63e182cab1691adcf7b7ddb",
    "subjects.py": "63e249158566ab8b9bc19dbba415af8e96415a6c0582488bb1c543227335edb9",
    "restyle.py": "c9bb587a77ffa8a68fde4183c6c04895838fede40664f8fab73454e43d5f0356"
}
# v2.0.2 pre-colorimetry fingerprint (verified against the dist build shipped
# before broad input support). That delta added sRGB/HLG/PQ transfer
# conversion, BT.2020 gamut mapping, BT.601 correction, 10-bit input and
# display-matrix rotation — all confined to inputs the predecessor REJECTED
# outright; the BT.709 fast path is byte-identical (proven in
# tests/verify_chronotrix_colorimetry.py), so committed frames match for every
# input either build ever admitted, in every workflow.
COLORIMETRY_PREDECESSOR = {
    "worker.py": "eaaf736b0fa792f603cbf45338c692a83ec97677137b1fa70bb635a7c072bdc2",
    "media.py": "e88c2934f4298675e7f0238e9a8d136034487e01c94905ea6d75501fd2298be4",
    "transform.py": "3ccdf73b96f2aba28ec0ebce90846f0efbfa3aa3f63e182cab1691adcf7b7ddb",
    "subjects.py": "63e249158566ab8b9bc19dbba415af8e96415a6c0582488bb1c543227335edb9",
    "restyle.py": "7b02022055143c72e17c3e8a9538c8951e73a5567c117110f87dc04aca57c304"
}
# v2.0.2 shipped fingerprint (verified byte-exact against the dist build).
# The current delta adds elapsed-time accounting, render ETA reporting,
# hardware-calibration surfacing and the practice-preview sample command —
# sideband metadata and reporting only. No frame extraction, processing,
# tracking or commitment logic changed in any workflow. restyle.py's delta is
# confined to capability reporting and diffusion-backend setup; chunks commit
# atomically (an interrupted chunk restarts whole), so backend-setup numeric
# drift can never straddle a resume boundary or invalidate committed frames.
V2_0_2_PREDECESSOR = {
    "worker.py": "58760656a0e69d7020cf7e673b9c89f54188932e06afc70f447996c3b5aa8648",
    "media.py": "f9ea6f81a387f5a23205d371a43830d3c81bac16cd1525a2a324d8ecd4d653f6",
    "transform.py": "3ccdf73b96f2aba28ec0ebce90846f0efbfa3aa3f63e182cab1691adcf7b7ddb",
    "subjects.py": "63e249158566ab8b9bc19dbba415af8e96415a6c0582488bb1c543227335edb9",
    "restyle.py": "7b02022055143c72e17c3e8a9538c8951e73a5567c117110f87dc04aca57c304"
}
SPEED_SURFACE_PREDECESSOR = {
    # The cudnn-residency/ETA/elapsed/sample build. Its worker.py and restyle.py
    # deltas against this build are progress reporting (decode-stage naming,
    # elapsed/ETA), the residency DECISION (output-independent — the bench pair
    # proved resident and offloaded diffusion bit-identical), calibration
    # bookkeeping and enqueue-time frame counting. No committed-frame encoding
    # path changes; transform.py/subjects.py/media.py are unchanged outright.
    "worker.py": "d1248fc6248a9d208f8cccd8d670014fa3f97c2e8ca708d937726ce9e28083ee",
    "media.py": "512fa4853f4e06c1159017dd88df2b0926c51d51835161e78d976a05c8df0c68",
    "transform.py": "3ccdf73b96f2aba28ec0ebce90846f0efbfa3aa3f63e182cab1691adcf7b7ddb",
    "subjects.py": "63e249158566ab8b9bc19dbba415af8e96415a6c0582488bb1c543227335edb9",
    "restyle.py": "157f5fd859f5365764035fa1a1578d8b5aec0ebb2a3668377bd82bd7675dc90a"
}
AUDIO_VERIFY_PREDECESSOR = {
    # The fast-pass build. The audio-verification redesign in media.py compares
    # playback semantics (edit-list-aware epoch, shift-invariant rhythm) instead
    # of raw packet structure — cache format, frame pipeline and every pixel
    # path are untouched, so committed frames replay identically in every
    # workflow.
    "worker.py": "b1bd04a9e9bffa6e903b4d9001add358fca31003029ccd234fa02b0fd703cf02",
    "media.py": "512fa4853f4e06c1159017dd88df2b0926c51d51835161e78d976a05c8df0c68",
    "transform.py": "396ae7fa543709a807f784e832ddf5c69ad418a515a46a284859794ede397735",
    "subjects.py": "63e249158566ab8b9bc19dbba415af8e96415a6c0582488bb1c543227335edb9",
    "restyle.py": "67a69a75c17dad49698ffced5a5c2b9ffc765ac0c1ee69fda966540676b36304",
}

FAST_PASS_PREDECESSOR = {
    # The T1-T6 polish build (queue projections, decode stages, anchor cost,
    # sample cancellation, cloud language). The fast-pass feature adds an
    # opt-in mode only: anchorless jobs without the flag execute the identical
    # guard path, and the timing instrumentation is reporting-only — committed
    # frames are unaffected in every workflow.
    "worker.py": "5de25f486820ec0ee4e8c2670191cf2aa75bd2308297a33205b50489345dd803",
    "media.py": "512fa4853f4e06c1159017dd88df2b0926c51d51835161e78d976a05c8df0c68",
    "transform.py": "3ccdf73b96f2aba28ec0ebce90846f0efbfa3aa3f63e182cab1691adcf7b7ddb",
    "subjects.py": "63e249158566ab8b9bc19dbba415af8e96415a6c0582488bb1c543227335edb9",
    "restyle.py": "bebc2645c49c83e3ea5a16f184075c9f854f21647a82c3fea68ec1bcd3cfa2f7"
}
STANDARD_PREDECESSORS = (STANDARD_PREDECESSOR, RESTYLE_PREDECESSOR, RESTYLE_REFERENCE_PREDECESSOR,
                         ANCHOR_GENERATION_PREDECESSOR, SUBJECT_INTELLIGENCE_PREDECESSOR)
VISUAL_ASSETS = (
    "engine/heartlink.py", "engine/portal_worker.py", "engine/cosmetrix.py", "engine/hybratrix.py",
    "engine/registry.py", "engine/parameter_registry.json", "runtime/python.exe",
    "vendor/fluxrefine/rc3/source_hashes.json", "vendor/fluxrefine/rc3/update_hashes.json",
    "vendor/dot/configs/simswap.aesthetrix.yaml",
    "vendor/dot/saved_models/simswap/checkpoints/people/latest_net_G.pth",
    "vendor/dot/saved_models/simswap/arcface_model/arcface_checkpoint.tar",
    "vendor/dot/saved_models/simswap/parsing_model/checkpoint/79999_iter.pth",
)


emit_lock = threading.Lock()


def emit(event, **fields):
    with emit_lock:
        print(json.dumps({"protocol": PROTOCOL, "event": event, **fields}, ensure_ascii=True,
                         allow_nan=False), flush=True)


def sha256(path, check=lambda: None, progress=None):
    digest = hashlib.sha256()
    hashed = 0
    with path.open("rb") as file:
        while True:
            check()
            block = file.read(2 * 1024 * 1024)
            if not block:
                return digest.hexdigest()
            digest.update(block)
            hashed += len(block)
            if progress is not None:
                progress(hashed)


def version():
    return {"schema": SCHEMA, "pyav": av.__version__, "numpy": np.__version__,
            "libraries": {k: list(v) for k, v in av.library_versions.items()},
            "implementation": {name: sha256(Path(__file__).with_name(name)) for name in WORKER_FILES}}


def supports_snapshot(settings):
    current = version()
    if settings["version"] == current:
        return True
    if settings["version"] == {**current, "implementation": TIMING_PREDECESSOR}:
        return all(current["implementation"][k] == TIMING_PREDECESSOR[k]
                   for k in ("transform.py", "subjects.py", "restyle.py"))
    if settings["version"] == {**current, "implementation": RELEASE_2_0_1_PREDECESSOR}:
        return all(current["implementation"][k] == RELEASE_2_0_1_PREDECESSOR[k]
                   for k in ("transform.py", "subjects.py"))
    if settings["version"] == {**current, "implementation": V2_0_2_PREDECESSOR}:
        # Elapsed/ETA/calibration/sample are reporting-only; committed frames
        # are unaffected. Subject intelligence is unchanged outright.
        return all(current["implementation"][k] == V2_0_2_PREDECESSOR[k]
                   for k in ("transform.py", "subjects.py"))
    if settings["version"] == {**current, "implementation": SPEED_SURFACE_PREDECESSOR}:
        # Everything frame-producing is unchanged or output-invariant (see the
        # table comment); even restyle-transform chains resume consistently.
        return all(current["implementation"][k] == SPEED_SURFACE_PREDECESSOR[k]
                   for k in ("transform.py", "subjects.py"))
    if settings["version"] == {**current, "implementation": AUDIO_VERIFY_PREDECESSOR}:
        # Only media.py differs, and the delta is verification-semantics only.
        return True
    if settings["version"] == {**current, "implementation": FAST_PASS_PREDECESSOR}:
        # transform.py differs by hash but every delta is inert for predecessor
        # jobs: the fast pass is opt-in (they never carry the flag), the guard
        # and tracker paths are byte-preserved, and the stage instrumentation is
        # timing-only. Committed frames replay identically in every workflow.
        return True
    if settings["version"] == {**current, "implementation": COLORIMETRY_PREDECESSOR}:
        # Colorimetry conversion only widened admission — output for inputs the
        # predecessor accepted is byte-identical in every workflow.
        return all(current["implementation"][k] == COLORIMETRY_PREDECESSOR[k]
                   for k in ("transform.py", "subjects.py"))
    if settings["preset"] != "refine-dev/1":
        return False
    predecessor = any(settings["version"] == {**current, "implementation": implementation}
                      for implementation in STANDARD_PREDECESSORS)
    if not predecessor:
        return False
    if all(current["implementation"][name] == STANDARD_PREDECESSOR[name] for name in ("transform.py", "subjects.py")):
        return True
    # Subject tracking changed (identity search, re-acquisition, drift repair).
    # Frames a predecessor already committed would not match what this build
    # produces, so only jobs that never ran the subject tracker may continue.
    return settings["workflow"] not in TRANSFORM_WORKFLOWS


def local_path(value, exists=True):
    if os.name == "nt":
        import ctypes

        def check(path):
            drive, tail = os.path.splitdrive(str(path))
            if (len(drive) != 2 or drive[1] != ":" or ":" in tail or Path(path).is_reserved() or
                    any(part not in {".", ".."} and part.endswith((" ", ".")) for part in Path(tail).parts)):
                raise ValueError("Choose a local drive path. Network, device and stream paths are unsupported.")
            if ctypes.windll.kernel32.GetDriveTypeW(drive + "\\") not in (2, 3, 6):
                raise ValueError("Choose a local disk.")

        check(value)
    path = Path(value)
    if not path.is_absolute():
        raise ValueError("Choose an absolute local path.")
    path = path.resolve(strict=exists)
    if os.name == "nt":
        check(path)
    return path


def read_json(path):
    if path.stat().st_size > 8 * 1024 * 1024:
        raise ValueError("Saved job state exceeds its supported size.")
    return json.loads(path.read_text(encoding="utf-8"))


def replace_with_retry(source, destination, operation=os.replace):
    # Another reader or Windows sync software can briefly hold a handle
    # without FILE_SHARE_DELETE. Keep successful replacements atomic.
    for delay in (.025, .05, .1, .2, .4):
        try:
            operation(source, destination)
            return
        except OSError as error:
            if getattr(error, "winerror", None) not in (5, 32, 33):
                raise
            time.sleep(delay)
    operation(source, destination)


def write_json(path, value):
    temporary = path.with_name("." + uuid.uuid4().hex + ".json.tmp")
    try:
        with temporary.open("x", encoding="utf-8") as out:
            json.dump(value, out, ensure_ascii=True, allow_nan=False, separators=(",", ":"))
            out.flush()
            os.fsync(out.fileno())
        replace_with_retry(temporary, path)
    finally:
        temporary.unlink(missing_ok=True)


class JobBusy(Exception):
    pass


@contextmanager
def lease(path):
    with path.open("a+b") as lock:
        if lock.tell() == 0:
            lock.write(b"\0")
            lock.flush()
        lock.seek(0)
        try:
            if os.name == "nt":
                import msvcrt
                msvcrt.locking(lock.fileno(), msvcrt.LK_NBLCK, 1)
            else:
                import fcntl
                fcntl.flock(lock.fileno(), fcntl.LOCK_EX | fcntl.LOCK_NB)
        except OSError as error:
            raise JobBusy("Another worker owns this job.") from error
        yield  # Closing the handle releases the OS lease, including on termination.


def manifest(job):
    state = read_json(job / "state.json")
    settings = read_json(job / "request.json")
    if settings.get("schema") != SCHEMA or state.get("schema") != SCHEMA:
        raise ValueError("Saved job version is incompatible. Start a new job.")
    if job.name != settings.get("id") or settings["id"] != state.get("id"):
        raise ValueError("Saved job identifiers do not match.")
    if sha256(job / "request.json") != state.get("request_sha256"):
        raise ValueError("The immutable job snapshot has changed. Start a new job.")
    return settings, state


def summary(settings, state):
    return {"id": settings["id"], "state": state["state"], "workflow": settings["workflow"],
            "preset": settings["preset"],
            "committed": state["committed"], "total_frames": state.get("total_frames", 0), "units": len(state["units"]),
            "source": settings["source"], "destination": settings["destination"],
            "error": state.get("error"), "verification": state.get("verification"),
            "cache_cleared": state.get("cache_cleared", False),
            "fps": state.get("fps"), "elapsed": round(state.get("elapsed", 0)), "updated": state.get("updated")}


def destination_for(source, value):
    requested = Path(value)
    if requested.suffix.lower() != ".mp4" or not requested.name:
        raise ValueError("Choose an MP4 destination.")
    parent = local_path(str(requested.parent))
    destination = parent / requested.name
    if destination.is_symlink():
        raise ValueError("Choose a new filename. Export destinations cannot be symbolic links.")
    destination = local_path(str(destination), exists=False)
    if destination.exists() or destination.is_symlink():
        if destination.exists() and os.path.samefile(source, destination):
            raise ValueError("The output points to the source file.")
        raise ValueError("This destination already exists. Choose a new filename.")
    if source == destination:
        raise ValueError("The output points to the source file.")
    return destination


def dependency_hashes(root, check=lambda: None):
    return {name: sha256(local_path(str(root / name)), check) for name in VISUAL_ASSETS}


def check_destination_reserved(root, destination):
    for job in root.iterdir():
        if len(job.name) != 32 or not job.is_dir() or job.is_symlink():
            continue
        try:
            request = read_json(job / "request.json")
        except (FileNotFoundError, ValueError):
            continue
        if Path(request.get("destination", "")) == destination:
            try:
                state = read_json(job / "state.json")
            except FileNotFoundError:
                continue  # A job without its initial state was never queued.
            if state["state"] not in {"canceled", "completed"}:
                raise ValueError("Another queue entry uses that export filename. Choose a different name.")


def transform_snapshot(args):
    if not args.identity_snapshot or not args.visual_root:
        raise ValueError("Transform requires a saved Identity snapshot and the visual runtime.")
    identity = read_json(local_path(args.identity_snapshot))
    if identity.get("schema") != 1 or not isinstance(identity.get("appearance"), dict):
        raise ValueError("Open the Identity with FLUXFORM to create a compatible snapshot.")
    for field in ("avatar", "identity_file"):
        if sha256(local_path(identity[field])) != identity[field + "_sha256"]:
            raise ValueError("The Identity or avatar changed. Create a fresh snapshot.")
    root = local_path(args.visual_root)
    return {"identity": identity, "visual_root": str(root), "dependencies": dependency_hashes(root)}


def validated_restyle_reference(reference, origin):
    reference = local_path(reference)
    if not reference.is_file():
        raise ValueError("Choose a readable realism reference image.")
    try:
        from PIL import Image
        with Image.open(reference) as image:
            image.verify()
    except Exception as error:
        raise ValueError("Choose a valid PNG, JPEG or WebP realism reference image.") from error
    digest = sha256(reference)
    stat = reference.stat()
    if sha256(reference) != digest:
        raise ValueError("The realism reference changed while the job was created.")
    return {"path": str(reference), "sha256": digest, "bytes": stat.st_size, "origin": origin}


def restyle_snapshot(args):
    overrides = {}
    if args.restyle_backend:
        overrides["backend"] = args.restyle_backend
    if args.restyle_control:
        overrides["control_mode"] = args.restyle_control
    for argument, key in (("restyle_strength", "transformation_strength"),
                          ("restyle_adherence", "source_adherence"),
                          ("restyle_seed", "seed"), ("restyle_steps", "num_inference_steps"),
                          ("restyle_guidance", "guidance_scale"), ("prompt", "prompt"),
                          ("negative_prompt", "negative_prompt")):
        value = getattr(args, argument)
        if value is not None:
            overrides[key] = value
    if args.restyle_restore_first:
        overrides["restore_first"] = True
    if getattr(args, "restyle_no_restore_first", False):
        overrides["restore_first"] = False
    if args.restyle_no_temporal_reference:
        overrides["temporal_reference"] = False
    if args.restyle_cloud_consent:
        overrides["cloud_upload_consent"] = True
    if args.restyle_cloud_cost_acknowledged:
        overrides["cloud_cost_acknowledged"] = True
    if args.restyle_reference and getattr(args, "restyle_no_reference", False):
        raise ValueError("Choose either a realism reference or the no-reference override, not both.")
    if args.restyle_reference:
        overrides["reference_image"] = validated_restyle_reference(args.restyle_reference, "manual")
    elif not getattr(args, "restyle_no_reference", False):
        anchor = restyle.find_first_frame_anchor(local_path(args.source))
        if anchor is not None:
            overrides["reference_image"] = validated_restyle_reference(anchor, "first-frame-anchor")
        else:
            user = restyle.user_default_reference()
            if user is not None:
                overrides["reference_image"] = validated_restyle_reference(user, "user-default")
            else:
                overrides["generate_anchor"] = True
    config = restyle.normalize_config(overrides)
    if config["backend"] == restyle.BACKEND_WAN_VACE:
        missing = restyle.missing_files(restyle.default_model_root(), restyle.WAN_REQUIRED_FILES)
        if missing:
            raise ValueError("The local Hyper-Realistic model is not installed. Run worker.py acquire-restyle first.")
        if config["control_mode"] == "depth":
            missing = restyle.missing_files(restyle.default_depth_root(), restyle.DEPTH_REQUIRED_FILES)
            if missing:
                raise ValueError("The local depth-control model is not installed. Run worker.py acquire-restyle first.")
    elif not os.environ.get("FAL_KEY"):
        raise ValueError("FAL_KEY is not configured for the optional cloud backend.")
    return {"restyle": config}


def create(args):
    source = local_path(args.source)
    if not source.is_file():
        raise ValueError("Choose a readable media file.")
    destination = destination_for(source, args.destination)
    probe = media.probe(source)
    declared_frames = 0
    with media.open_media(source) as container:
        stream = media.select_stream(container, args.video, "video")
        media.video_profile(stream)
        declared_frames = int(stream.frames or 0)
        if args.audio is not None:
            stream = media.select_stream(container, args.audio, "audio")
            if stream.codec_context.name not in media.AUDIO_CODECS:
                raise ValueError("The selected audio codec cannot be copied to MP4.")
    if args.audio is None and not args.silent and any(s["kind"] == "audio" for s in probe["streams"]):
        raise ValueError("Choose the audio stream to preserve, or explicitly export without audio.")
    stat = source.stat()
    source_hash = sha256(source)
    if (stat.st_size, stat.st_mtime_ns) != (source.stat().st_size, source.stat().st_mtime_ns):
        raise ValueError("The source changed while the job was created. Choose a stable file.")
    job_id = uuid.uuid4().hex
    settings = {"schema": SCHEMA, "id": job_id, "source": str(source),
                "source_sha256": source_hash, "source_bytes": stat.st_size,
                "source_modified_ns": stat.st_mtime_ns,
                "destination": str(destination), "video": args.video, "audio": args.audio,
                "workflow": args.workflow, "preset": args.quality, "version": version(),
                "cache_bytes": args.cache_mb * 1024 * 1024, "created": time.time()}
    anchors = parse_anchors(args.subject_anchor, media.MAX_FRAMES)
    if anchors and args.workflow not in TRANSFORM_WORKFLOWS:
        raise ValueError("Subject anchors are available for Transform jobs.")
    if args.fast_single_face:
        if args.workflow not in TRANSFORM_WORKFLOWS:
            raise ValueError("The fast single-face pass is available for Transform jobs.")
        if anchors:
            raise ValueError("The fast single-face pass skips identity verification — subject anchors contradict it. Choose one.")
    if args.subject_source_stamp is not None and tuple(args.subject_source_stamp) != (stat.st_size, stat.st_mtime_ns):
        raise ValueError("The source changed after choosing the subject. Open the source frame and choose again.")
    if args.workflow in TRANSFORM_WORKFLOWS:
        settings.update(transform_snapshot(args))
        settings["subject_anchors"] = anchors
        if args.fast_single_face:
            settings["fast_single_face"] = True
    if args.workflow in RESTYLE_WORKFLOWS:
        settings.update(restyle_snapshot(args))
    root = local_path(args.queue, exists=False)
    root.mkdir(parents=True, exist_ok=True)
    with lease(root / "enqueue.lease"):
        destination_for(source, str(destination))
        check_destination_reserved(root, destination)
        job = root / job_id
        job.mkdir()
        write_json(job / "request.json", settings)
        state = {"schema": SCHEMA, "id": job.name, "state": "queued", "units": [], "committed": 0,
                 "request_sha256": sha256(job / "request.json"), "updated": time.time()}
        if declared_frames:
            # Container-declared count — close enough for cost projection and
            # replaced by the exact decoded count once validation runs.
            state["total_frames"] = declared_frames
        write_json(job / "state.json", state)
    emit("job", **summary(settings, state))


class JobStopped(Exception):
    pass


def restore_max_quality(image):
    """Bound fine luma detail and damp low-contrast noise without altering hue."""
    pixels = image.astype(np.uint16)
    luma = ((pixels[:, :, 0] * 19 + pixels[:, :, 1] * 183 + pixels[:, :, 2] * 54 + 128) >> 8).astype(np.int16)
    center = luma[1:-1, 1:-1]
    differences = np.stack((luma[:-2, 1:-1] - center, luma[2:, 1:-1] - center,
                            luma[1:-1, :-2] - center, luma[1:-1, 2:] - center))
    contrast = np.max(np.abs(differences), axis=0)
    mean_delta = np.mean(differences, axis=0, dtype=np.float32)
    # Dampen very flat neighborhoods. Sharpen mid-contrast detail and taper
    # back to zero at strong edges to avoid visible halos.
    texture = np.minimum(np.clip((contrast - 5) / 7, 0, 1), np.clip((29 - contrast) / 12, 0, 1))
    detail = np.clip(-mean_delta * .35 * texture, -2, 2)
    flat = np.where(contrast <= 5, np.clip(mean_delta * .4, -2, 2), 0)
    correction = np.rint(detail + flat).astype(np.int16)
    result = image.copy()
    source = image[1:-1, 1:-1].astype(np.int16)
    # Preserve channel differences even when the brightest/darkest channel
    # leaves no room for the full correction.
    correction = np.minimum(np.maximum(correction, -source.min(axis=2)), 255 - source.max(axis=2))
    result[1:-1, 1:-1] = source + correction[:, :, None]
    return result


def subject_audit(units, anchor_frames):
    """Analyze the per-frame subject decision timeline into audit evidence.

    The decision stream itself encodes the tracking story: a TRANSFORMED ->
    SCANNING transition can only come from identity drift (ordinary loss paths
    emit their causal decision first), and scanning/review -> TRANSFORMED is
    an automatic re-acquisition. Marginal matches surface as REVIEW runs so
    the operator knows exactly which spans to inspect. Frame numbers are the
    1-based positions in the flattened timeline. Anchor frames are excluded
    from re-acquisition detection because they restart the track by explicit
    operator intent, not by the identity search.
    """
    rows = [row for unit in units for row in unit.get("subjects", [])]
    outcomes = Counter(Decision(code).name.lower() for _, code in rows)
    events = {"reacquired": [], "drifted": [], "review_spans": []}
    previous = None
    review_start = None
    for position, (_, code) in enumerate(rows):
        frame = position + 1
        decision = Decision(code)
        if previous == Decision.TRANSFORMED and decision == Decision.SCANNING:
            events["drifted"].append(frame)
        scanning = previous in (Decision.SCANNING, Decision.REVIEW, Decision.LOST,
                                Decision.CUT, Decision.AMBIGUOUS, Decision.UNVERIFIED)
        if scanning and decision == Decision.TRANSFORMED and frame not in anchor_frames and previous != Decision.TRANSFORMED:
            events["reacquired"].append(frame)
        if decision == Decision.REVIEW and review_start is None:
            review_start = frame
        elif decision != Decision.REVIEW and review_start is not None:
            events["review_spans"].append({"start": review_start, "frames": frame - review_start})
            review_start = None
        previous = decision
    if review_start is not None:
        events["review_spans"].append({"start": review_start, "frames": len(rows) - review_start + 1})
    return dict(outcomes), events


class TransformAdapter:
    def __init__(self, job, width, height):
        self.job = job
        self.shape = height, width, 3
        self.size = height * width * 3
        self.child = None
        self.thread = ThreadPoolExecutor(max_workers=1)
        self.exchanged = False

    def __enter__(self):
        settings = self.job.settings
        descriptor = self.job.job / "transform-session.json"
        write_json(descriptor, {"visual_root": settings["visual_root"], "identity": settings["identity"],
                                "subject_anchors": settings["subject_anchors"],
                                "fast_single_face": bool(settings.get("fast_single_face")),
                                "profile_out": str(self.job.job / "transform-profile.json"),
                                "size": [self.shape[1], self.shape[0]]})
        visual_python = Path(settings["visual_root"]) / "runtime/python.exe"
        try:
            self.child = subprocess.Popen([str(visual_python), "-I", "-B", "-u",
                                           str(Path(__file__).with_name("transform.py")), str(descriptor)],
                                          stdin=subprocess.PIPE, stdout=subprocess.PIPE, stderr=subprocess.DEVNULL,
                                          creationflags=getattr(subprocess, "CREATE_NO_WINDOW", 0))
            if self.await_io(lambda: self.child.stdout.read(1), 180) != b"R":
                raise ValueError("Transform could not initialize. Check the Identity, pinned visual dependencies and GPU.")
            return self
        except BaseException:
            self.__exit__(None, None, None)
            raise

    def __exit__(self, *_):
        if self.child is not None:
            if self.child.poll() is None:
                self.child.kill()
            self.child.wait()
            self.child.stdin.close()
            self.child.stdout.close()
        self.thread.shutdown(wait=True)

    def await_io(self, operation, seconds):
        future = self.thread.submit(operation)
        deadline = time.monotonic() + seconds
        while time.monotonic() < deadline:
            self.job.check()
            try:
                return future.result(timeout=.2)
            except FutureTimeout:
                continue
        raise ValueError("Transform worker timed out. The last verified unit is retained.")

    def frame(self, image, frame_number, time_seconds):
        def exchange():
            self.child.stdin.write(FRAME_REQUEST.pack(frame_number, time_seconds))
            self.child.stdin.write(memoryview(image))
            self.child.stdin.flush()
            header = self.child.stdout.read(FRAME_REPLY.size)
            return header, self.child.stdout.read(self.size) if len(header) == FRAME_REPLY.size else b""

        # The first exchange of a session pays the one-time GPU warmup (cuDNN
        # autotune benchmarks every convolution shape in the swap path); later
        # frames reuse the warm kernels and must answer quickly.
        header, result = self.await_io(exchange, 300 if not self.exchanged else 20)
        self.exchanged = True
        if len(result) != self.size:
            raise ValueError("Transform worker stopped before returning a complete frame.")
        track, code = FRAME_REPLY.unpack(header)
        if track > frame_number:
            raise ValueError("Transform worker returned invalid subject evidence.")
        return np.frombuffer(result, dtype=np.uint8).reshape(self.shape), [track, int(Decision(code))]


class RenderJob:
    def __init__(self, job):
        self.job = job
        self.settings, self.state = manifest(job)
        self.attempt = uuid.uuid4().hex
        self.source = Path(self.settings["source"])
        self.destination = Path(self.settings["destination"])
        self.stage = self.destination.with_name(".chronotrix-" + self.job.name + ".part.mp4")
        self.signal = self.job / "signal.json"
        self.started = time.monotonic()
        self.last_heartbeat = self.started
        self.last_tick = self.started
        self.step_mark = None
        self.step_rate = None
        self.chunk_wall = []
        self.chunk_mark = None
        self.prior_frames = self.state["committed"]

    def save(self, phase=None, **fields):
        next_state = {**self.state, **fields, "state": phase or self.state["state"],
                      "attempt": self.attempt, "updated": time.time()}
        write_json(self.job / "state.json", next_state)
        self.state = next_state
        # Phase labels only describe the state that produced them — a stale
        # "rendering first frames" must not outlive the analyzing phase.
        if next_state["state"] != "analyzing" and phase is not None:
            self.analysis = None
        emit("job", **summary(self.settings, self.state))

    def render_eta(self):
        """Projected remaining seconds for the restyle diffusion, or None until measurable."""
        total = getattr(self, "total_chunks", 0)
        if not total:
            return None
        done = int(self.state.get("restyle_chunks", 0) or 0)
        spc = getattr(self, "steps_per_chunk", 0)
        step = 0
        analyze = getattr(self, "analysis", None)
        if analyze and str(analyze[0]).startswith(("diffusing", "decoding", "finalizing")):
            step = int(analyze[1] or 0)
            if analyze[2]:
                spc = int(analyze[2])
        if self.chunk_wall:
            per_chunk = sum(self.chunk_wall) / len(self.chunk_wall)
            remaining_chunks = max(0, total - done)
            frac = (step / spc) if spc else 0
            return max(0.0, remaining_chunks - frac) * per_chunk
        if self.step_rate and spc:
            remaining_steps = max(0, total - done) * spc - step
            return max(0.0, remaining_steps) * self.step_rate
        return None

    def check(self):
        if self.signal.exists():
            try:
                signal = read_json(self.signal)
            except FileNotFoundError:
                signal = {}
            if signal.get("attempt") == self.attempt and signal.get("op") in {"pause", "cancel"}:
                raise JobStopped(signal["op"])
        now = time.monotonic()
        self.state["elapsed"] = self.state.get("elapsed", 0.0) + now - self.last_tick
        self.last_tick = now
        if now - self.last_heartbeat > 1:
            self.last_heartbeat = now
            analyze = getattr(self, "analysis", None)
            detail = {}
            frames = getattr(self, "analyzed_frames", 0) or self.state.get("total_frames", 0)
            if frames:
                detail["frames"] = frames
            if analyze is not None and self.state["state"] in {"analyzing", "running"}:
                phase, done, total = analyze
                detail = {"analyze_phase": phase, "analyze_done": done}
                if total:
                    detail["analyze_total"] = total
                if getattr(self, "chunk_now", None):
                    detail["chunk"], detail["chunk_total"] = self.chunk_now
            eta = self.render_eta()
            if eta is not None:
                detail["eta_seconds"] = round(eta)
            emit("heartbeat", id=self.job.name, state=self.state["state"], committed=self.state["committed"],
                 elapsed=round(self.state.get("elapsed", 0)), **detail)

    def validate_source(self):
        if local_path(str(self.source)) != self.source or self.source.stat().st_size != self.settings["source_bytes"]:
            raise ValueError("The source changed. Relocate the original file or start a new job.")
        total = self.settings["source_bytes"]
        self.analysis = ("hashing source", 0, total)
        try:
            mismatch = sha256(self.source, self.check,
                              lambda done: setattr(self, "analysis", ("hashing source", done, total))) != \
                self.settings["source_sha256"]
        finally:
            self.analysis = None
        if mismatch:
            raise ValueError("The source changed. Relocate the original file or start a new job.")

    def unit_path(self, index):
        return self.job / f"unit-{index:05}.frames"

    def cached_timeline(self):
        expected_start = 0
        for index, unit in enumerate(self.state["units"]):
            self.check()
            path = self.unit_path(index)
            if (unit["start"] != expected_start or not 1 <= len(unit["timeline"]) <= UNIT_SIZE or
                    not path.is_file() or path.stat().st_size != unit["bytes"] or
                    sha256(path, self.check) != unit["sha256"]):
                raise ValueError("A committed unit is missing or corrupted. Start a new job.")
            for row in unit["timeline"]:
                yield row
            expected_start += len(unit["timeline"])
        if expected_start != self.state["committed"]:
            raise ValueError("The saved checkpoint length is inconsistent.")

    def commit(self, frames, subjects=None):
        index = len(self.state["units"])
        path = self.unit_path(index)
        pending = path.with_suffix(".part")
        timeline = []
        written = 0
        try:
            with pending.open("wb") as file:
                for pts, duration, image in frames:
                    self.check()
                    # Frames may arrive as compression futures — the render loop
                    # overlaps the CPU-bound deflate with the next frame's GPU
                    # round-trip; resolving here preserves write order exactly.
                    if not isinstance(image, np.ndarray):
                        block = image.result()
                    else:
                        block = zlib.compress(memoryview(image), 1)
                    size = FRAME_HEADER.size + len(block)
                    if (self.state.get("cache_bytes", 0) + written + size > self.settings["cache_bytes"] or
                            shutil.disk_usage(self.job).free < MIN_FREE + size):
                        raise ValueError("The cache budget is exhausted. Verified earlier units remain saved.")
                    file.write(FRAME_HEADER.pack(pts, duration, len(block)))
                    file.write(block)
                    written += size
                    timeline.append([pts, duration])
                file.flush()
                os.fsync(file.fileno())
            self.check()
            checksum = sha256(pending, self.check)
            replace_with_retry(pending, path)
        finally:
            pending.unlink(missing_ok=True)
        unit = {"start": self.state["committed"], "timeline": timeline, "bytes": written, "sha256": checksum}
        if subjects is not None:
            unit["subjects"] = subjects.copy()
        total = self.state["committed"] + len(timeline)
        self.save("running", units=self.state["units"] + [unit], committed=total,
                  cache_bytes=self.state.get("cache_bytes", 0) + written,
                  fps=round((total - self.prior_frames) / max(.001, time.monotonic() - self.started), 2))

    def frames(self, width, height):
        raw_size = width * height * 3
        for index, unit in enumerate(self.state["units"]):
            with self.unit_path(index).open("rb") as file:
                for pts, duration in unit["timeline"]:
                    self.check()
                    saved_pts, saved_duration, size = FRAME_HEADER.unpack(file.read(FRAME_HEADER.size))
                    if (saved_pts, saved_duration) != (pts, duration) or not 0 < size <= raw_size + 65536:
                        raise ValueError("A cached frame header does not match the checkpoint.")
                    decoder = zlib.decompressobj()
                    frame = decoder.decompress(file.read(size), raw_size + 1)
                    if len(frame) != raw_size or not decoder.eof or decoder.unused_data:
                        raise ValueError("A cached frame could not be decoded faithfully.")
                    yield pts, duration, np.frombuffer(frame, dtype=np.uint8).reshape(height, width, 3)
                if file.read(1):
                    raise ValueError("The cached unit contains unexpected data.")

    def process(self, image):
        if self.settings["workflow"] == "bypass":
            return image
        if self.settings["preset"] == "max-quality/1":
            return restore_max_quality(image)
        # Conservative, bounded luma detail baseline using immediate neighbors.
        # Apply an identical signed correction to each channel to preserve hue.
        center = image[1:-1, 1:-1].astype(np.int16)
        lum = ((center[:, :, 0] * 19 + center[:, :, 1] * 62 + center[:, :, 2] * 19) // 100)
        correction = lum * 4
        for neighbor in (image[:-2, 1:-1], image[2:, 1:-1], image[1:-1, :-2], image[1:-1, 2:]):
            correction -= (neighbor[:, :, 0].astype(np.int16) * 19 + neighbor[:, :, 1].astype(np.int16) * 62 +
                           neighbor[:, :, 2].astype(np.int16) * 19) // 100
        correction = np.clip(np.rint(correction / 32), -4, 4).astype(np.int16)
        result = image.copy()
        result[1:-1, 1:-1] = np.clip(center + correction[:, :, None], 0, 255)
        return result

    def render_frames(self):
        if self.settings["workflow"] in RESTYLE_WORKFLOWS:
            return self.render_restyle_frames()
        existing = list(self.cached_timeline())
        transform = self.settings["workflow"] == "transform"
        anchors = {anchor["frame"] for anchor in self.settings.get("subject_anchors", [])}
        saved_subjects = [row for unit in self.state["units"] for row in unit.get("subjects", [])]
        if transform and len(saved_subjects) != len(existing):
            raise ValueError("The saved subject decisions are incomplete. Start a new job.")
        replay_start = max((frame for frame in anchors if frame <= len(existing) + 1), default=min(anchors, default=1))
        self.state["subject_replay_from_frame"] = replay_start if transform and existing else None
        with media.open_media(self.source) as source:
            stream = media.select_stream(source, self.settings["video"], "video")
            profile = media.video_profile(stream)
            width, height, scale = profile
            rate = stream.average_rate or 30
            reformatter = VideoReformatter()
            with TransformAdapter(self, width, height) if transform else nullcontext() as adapter:
                ready, subjects = [], []
                compress_pool = ThreadPoolExecutor(max_workers=1)
                origin = None
                profile_start = time.monotonic()
                profile_adapter = 0.0
                profile_count = 0
                frames = media.timed_frames(source, stream, scale, width, height)
                for index, (pts, duration, frame) in enumerate(frames):
                    self.check()
                    if self.state["state"] == "analyzing":
                        self.analysis = ("rendering first frames", index + 1,
                                         getattr(self, "analyzed_frames", 0))
                    if origin is None:
                        origin = pts
                    cached = index < len(existing)
                    if cached and existing[index] != [pts, duration]:
                        raise ValueError("Source timeline differs from the checkpoint.")
                    frame_number = index + 1
                    if cached and (not transform or frame_number < replay_start):
                        continue
                    image = media.to_bgr(frame, reformatter, profile)
                    if transform:
                        adapter_mark = time.monotonic()
                        image, subject = adapter.frame(image, frame_number, (pts - origin) / scale)
                        profile_adapter += time.monotonic() - adapter_mark
                        profile_count += 1
                        if frame_number in anchors and subject[1] != Decision.TRANSFORMED:
                            raise ValueError(f"Subject anchor on frame {frame_number} could not verify one face. Choose a clearer frame.")
                        if cached and subject != saved_subjects[index]:
                            raise ValueError("Replayed subject decisions differ from the checkpoint. Start a new job.")
                        if not cached:
                            subjects.append(subject)
                    else:
                        image = self.process(image)
                    if cached:
                        continue
                    ready.append((pts, duration, compress_pool.submit(
                        zlib.compress, memoryview(np.ascontiguousarray(image)), 1)))
                    if len(ready) == UNIT_SIZE:
                        self.commit(ready, subjects if transform else None)
                        ready.clear()
                        subjects.clear()
                if index + 1 < len(existing):
                    raise ValueError("Source is shorter than its verified checkpoint.")
                if anchors and max(anchors) > index + 1:
                    raise ValueError("A subject anchor is outside the clip. Choose a frame inside the selected stream.")
                if ready:
                    self.commit(ready, subjects if transform else None)
                compress_pool.shutdown(wait=True)
            if transform and profile_count:
                # Per-frame cost breakdown, wall-clock honest: the adapter figure
                # is the full GPU round-trip (pipe write, detect+swap+finish, pipe
                # read); the remainder is decode, conversion, commit compression
                # and cache writes — the overhead a fast pass must explain.
                emit("render-profile", id=self.job.name, frames=profile_count,
                     wall_seconds=round(time.monotonic() - profile_start, 2),
                     adapter_seconds=round(profile_adapter, 2),
                     adapter_ms_per_frame=round(profile_adapter / profile_count * 1000, 1),
                     overhead_ms_per_frame=round((time.monotonic() - profile_start - profile_adapter) / profile_count * 1000, 1))
            outcomes, events = subject_audit(self.state["units"], anchors)
            if transform and not outcomes["transformed"]:
                raise ValueError("No verified face replacements. Choose a clear subject or use an explicit anchor.")
            self.state["subject_outcomes"] = outcomes
            self.state["subject_events"] = events
        return width, height, scale, rate

    @staticmethod
    def pack_frame(image):
        return zlib.compress(memoryview(np.ascontiguousarray(image)), 1)

    @staticmethod
    def unpack_frame(packed, shape):
        data = zlib.decompress(packed)
        expected = shape[0] * shape[1] * 3
        if len(data) != expected:
            raise ValueError("A restyle source frame could not be decoded faithfully.")
        return np.frombuffer(data, dtype=np.uint8).reshape(shape).copy()

    def restyle_checkpoint_path(self):
        return self.job / "restyle-last.frame"

    def write_restyle_checkpoint(self, committed, image):
        packed = self.pack_frame(image)
        path = self.restyle_checkpoint_path()
        pending = path.with_suffix(".part")
        try:
            with pending.open("wb") as file:
                file.write(RESTYLE_CHECKPOINT.pack(committed, len(packed), hashlib.sha256(packed).digest()))
                file.write(packed)
                file.flush()
                os.fsync(file.fileno())
            replace_with_retry(pending, path)
        finally:
            pending.unlink(missing_ok=True)

    def read_restyle_checkpoint(self, shape, committed):
        path = self.restyle_checkpoint_path()
        try:
            data = path.read_bytes()
        except FileNotFoundError:
            return None
        if len(data) < RESTYLE_CHECKPOINT.size:
            return None
        saved_committed, packed_size, digest = RESTYLE_CHECKPOINT.unpack(data[:RESTYLE_CHECKPOINT.size])
        packed = data[RESTYLE_CHECKPOINT.size:]
        if (saved_committed > committed or len(packed) != packed_size or
                hashlib.sha256(packed).digest() != digest):
            return None
        try:
            return self.unpack_frame(packed, shape)
        except (ValueError, zlib.error):
            return None

    def read_source_head(self, width, height, scale, count, profile=None):
        """Decode up to ``count`` leading source frames for anchor generation."""
        frames = []
        reformatter = VideoReformatter()
        with media.open_media(self.source) as container:
            stream = media.select_stream(container, self.settings["video"], "video")
            for _, _, frame in media.timed_frames(container, stream, scale, width, height):
                frames.append(media.to_bgr(frame, reformatter, profile))
                if len(frames) >= count:
                    break
        if not frames:
            raise ValueError("The selected stream contains no decodable video frames.")
        return frames

    def write_anchor_sidecar(self, image):
        """Best-effort write of ``<video>-first-frame.png`` beside the source.

        Never overwrites an existing file: an operator- or pipeline-supplied
        sidecar always wins over a generated one.  The image is a PIL RGB image.
        """
        sidecar = self.source.with_name(self.source.stem + "-first-frame.png")
        try:
            if sidecar.exists():
                return False
            temporary = sidecar.with_name(sidecar.name + ".tmp")
            image.save(temporary, format="PNG")
            if sidecar.exists():
                temporary.unlink()
                return False
            os.replace(temporary, sidecar)
            return True
        except OSError:
            return False

    def restyle_anchor_info(self):
        """Evidence record for the generated/restored first-frame anchor, if any."""
        anchor = self.job / "restyle-anchor.png"
        if not anchor.is_file():
            return None
        try:
            meta = read_json(self.job / "restyle-anchor.json")
        except (FileNotFoundError, ValueError, OSError):
            meta = {}
        return {"origin": meta.get("origin"), "sha256": sha256(anchor), "bytes": anchor.stat().st_size}

    def ensure_restyle_anchor(self, backend, config, logger, width, height, scale, progress, profile=None):
        """Generate or restore the automatic content-matched first-frame anchor.

        Generation runs once per job, before the first chunk, inside the backend
        that will render the job, so the anchor is exactly the kind of photoreal
        frame the render pipeline produces.  The anchor is persisted inside the
        job directory for deterministic resume and mirrored beside the source as
        the conventional ``<video>-first-frame.png`` sidecar for future jobs.
        Backends without generation support (cloud) instead seed the sidecar
        from the first committed output frame; their per-chunk generated-anchor
        progression already keeps the render self-consistent.
        """
        if not hasattr(backend, "generate_first_frame_anchor"):
            return
        anchor_path = self.job / "restyle-anchor.png"
        image = None
        origin = None
        if anchor_path.is_file():
            try:
                from PIL import Image
                with Image.open(anchor_path) as loaded:
                    image = loaded.convert("RGB")
                try:
                    origin = read_json(self.job / "restyle-anchor.json").get("origin")
                except (FileNotFoundError, ValueError, OSError):
                    origin = "generated"
                logger.log("anchor_restored", bytes=anchor_path.stat().st_size)
            except Exception:
                image = None
        if image is None:
            try:
                progress({"stage": "first_frame_anchor"})
                frames = self.read_source_head(width, height, scale, 9, profile)
                anchor_mark = time.monotonic()
                generated = backend.generate_first_frame_anchor(frames, progress)
                self.anchor_seconds = time.monotonic() - anchor_mark
                pending = self.job / "restyle-anchor.tmp"
                generated.save(pending, format="PNG")
                os.replace(pending, anchor_path)
                write_json(self.job / "restyle-anchor.json", {"origin": "generated", "schema": 1})
                image = generated
                origin = "generated"
                logger.log("anchor_generated", bytes=anchor_path.stat().st_size,
                           sidecar_written=self.write_anchor_sidecar(generated))
            except JobStopped:
                raise
            except Exception as error:
                logger.log("anchor_generation_failed", error=str(error)[:300])
                fallback = restyle.user_default_reference()
                fallback_origin = "user-default-fallback"
                if fallback is None:
                    fallback = restyle.bundled_default_reference()
                    fallback_origin = "built-in-fallback"
                if fallback is not None:
                    try:
                        from PIL import Image
                        with Image.open(fallback) as loaded:
                            image = loaded.convert("RGB")
                        pending = self.job / "restyle-anchor.tmp"
                        image.save(pending, format="PNG")
                        os.replace(pending, anchor_path)
                        write_json(self.job / "restyle-anchor.json", {"origin": fallback_origin, "schema": 1})
                        origin = fallback_origin
                        logger.log("anchor_fallback", origin=origin, path=str(fallback))
                    except Exception:
                        image = None
        if image is not None and hasattr(backend, "set_reference_image"):
            backend.set_reference_image(image)

    def render_restyle_frames(self):
        existing = list(self.cached_timeline())
        config = restyle.normalize_config(self.settings.get("restyle"))
        logger = restyle.RestyleLogger(self.job)
        transform = self.settings["workflow"] == "restyle-transform"
        anchors = {anchor["frame"] for anchor in self.settings.get("subject_anchors", [])}
        if transform:
            saved_subjects = [subject for unit in self.state["units"] for subject in unit.get("subjects", [])]
            if len(saved_subjects) != len(existing):
                raise ValueError("Saved subject decisions do not match the checkpoint. Start a new job.")
            self.state["subject_replay_from_frame"] = None
        chunking = config["chunking"]
        target_length = chunking["target_frames"]
        context_length = chunking["context_frames"]
        chunks = int(self.state.get("restyle_chunks", 0) or 0)
        source_frames = getattr(self, "analyzed_frames", 0) or 0
        total_chunks = (source_frames + target_length - 1) // target_length if source_frames else 0
        self.total_chunks = total_chunks
        with media.open_media(self.source) as source:
            stream = media.select_stream(source, self.settings["video"], "video")
            profile = media.video_profile(stream)
            width, height, scale = profile
            rate = stream.average_rate or 30
            shape = (height, width, 3)
            reformatter = VideoReformatter()
            logger.log("job_start", config=config, quality_profile=self.settings["preset"],
                       input_resolution=[width, height], frame_rate=float(rate),
                       cached_frames=len(existing), backend=config["backend"])
            try:
                # restyle-transform runs the simswap subprocess beside the
                # diffusion backend for the whole job; the residency decision
                # must leave room for it or the two overcommit the card.
                transform_reserve = 3 * 2 ** 30 if self.settings["workflow"] == "restyle-transform" else 0
                with restyle.create_backend(config, self.settings["preset"], width, height, logger,
                                            self.job, float(rate), vram_reserve_bytes=transform_reserve) as backend, ExitStack() as transform_stack:
                    adapter_holder = {"adapter": None}

                    def visual_adapter():
                        if adapter_holder["adapter"] is None:
                            adapter_holder["adapter"] = transform_stack.enter_context(TransformAdapter(self, width, height))
                        return adapter_holder["adapter"]
                    if existing:
                        image = None
                        if transform:
                            image = self.read_restyle_checkpoint(shape, len(existing))
                            if image is None:
                                logger.log("temporal_reference_missing", committed_frames=len(existing))
                        scan_cache = not transform and (hasattr(backend, "note_cached_output") or hasattr(backend, "last_output"))
                        if scan_cache:
                            last_index = len(existing) - 1
                            for ordinal, (_, _, cached_image) in enumerate(self.frames(width, height)):
                                if hasattr(backend, "note_cached_output"):
                                    backend.note_cached_output(ordinal, cached_image)
                                if not transform and ordinal == last_index:
                                    image = cached_image
                        if image is not None and hasattr(backend, "last_output"):
                            try:
                                from PIL import Image
                                backend.last_output = Image.fromarray(image[:, :, ::-1], "RGB")
                            except Exception:
                                pass
                    context = deque(maxlen=context_length)
                    chunk_context = []
                    pending = []
                    ready = []
                    checkpoint_images = {}
                    last_restyle = {"count": 0, "image": None}
                    subject_ready = []
                    count = 0
                    origin = None

                    def progress(info):
                        self.check()
                        if info.get("stage") == "diffusion":
                            first = self.state["state"] == "analyzing"
                            self.analysis = ("diffusing first chunk" if first else "diffusing chunk",
                                             int(info.get("step", 0)), int(info.get("steps", 0)))
                            self.chunk_now = (min(chunks + 1, total_chunks or chunks + 1), total_chunks)
                            now = time.monotonic()
                            step, total = int(info.get("step", 0)), int(info.get("steps", 0))
                            if self.step_mark is not None and step > 1:
                                delta = now - self.step_mark
                                if 0 < delta < 600:
                                    self.step_rate = delta if self.step_rate is None else self.step_rate * .7 + delta * .3
                            self.step_mark = now
                            if total:
                                self.steps_per_chunk = total
                        elif info.get("stage") in ("decoding", "finalizing-chunk"):
                            # Keep the completed step count in the tuple — the
                            # ETA engine reads it for the in-chunk fraction, and
                            # a chunk in decode is effectively whole.
                            previous = self.analysis or (None, 0, 0)
                            self.analysis = (info["stage"].replace("-", " ") + " chunk" if info["stage"] == "decoding"
                                             else "finalizing chunk",
                                             int(info.get("step", previous[1] or 0) or 0),
                                             int(info.get("steps", previous[2] or 0) or 0))
                        logger.log("progress", **info)

                    def commit_ready(force=False):
                        while ready and (force or len(ready) >= UNIT_SIZE):
                            amount = len(ready) if force and len(ready) < UNIT_SIZE else UNIT_SIZE
                            checkpoint_image = None
                            checkpoint_count = self.state["committed"] + amount
                            if transform:
                                if checkpoint_count % UNIT_SIZE == 0:
                                    checkpoint_image = checkpoint_images.pop(checkpoint_count, None)
                                elif last_restyle["count"] == checkpoint_count:
                                    checkpoint_image = last_restyle["image"]
                                if checkpoint_image is None:
                                    raise ValueError("The chained restyle checkpoint could not be matched to its frame.")
                            self.commit(ready[:amount], subject_ready[:amount] if transform else None)
                            if transform:
                                self.write_restyle_checkpoint(checkpoint_count, checkpoint_image)
                            del ready[:amount]
                            del subject_ready[:amount]
                            if force:
                                break

                    def accept_output(row, restyled):
                        index, pts, duration, _ = row
                        image = restyled
                        sequence_count = self.state["committed"] + len(ready) + 1
                        if sequence_count == 1 and config.get("generate_anchor"):
                            from PIL import Image
                            first_rgb = np.ascontiguousarray(restyled[:, :, ::-1])
                            if self.write_anchor_sidecar(Image.fromarray(first_rgb, "RGB")):
                                logger.log("anchor_sidecar_written", source="first-output-frame")
                        if transform:
                            frame_number = index + 1
                            image, subject = visual_adapter().frame(image, frame_number, (pts - origin) / scale)
                            if frame_number in anchors and subject[1] != Decision.TRANSFORMED:
                                raise ValueError(f"Subject anchor on frame {frame_number} could not verify one face. Choose a clearer frame.")
                            subject_ready.append(subject)
                        ready.append((pts, duration, image))
                        if transform:
                            if sequence_count % UNIT_SIZE == 0:
                                checkpoint_images[sequence_count] = restyled
                            last_restyle["count"] = sequence_count
                            last_restyle["image"] = restyled

                    def flush_chunk():
                        nonlocal chunks
                        if not pending:
                            return
                        targets = [(lambda packed=packed: self.unpack_frame(packed, shape))
                                   for _, _, _, packed in pending]
                        controls = [(lambda packed=packed: self.unpack_frame(packed, shape))
                                    for packed in chunk_context]
                        self.chunk_mark = time.monotonic()
                        logger.log("chunk_start", backend=config["backend"], start_frame=pending[0][0],
                                   target_frames=len(targets), context_frames=len(controls),
                                   prompt=config["prompt"], negative_prompt=config["negative_prompt"],
                                   transformation_strength=config["transformation_strength"],
                                   source_adherence=config["source_adherence"], seed=config["seed"] + pending[0][0],
                                   steps=restyle.quality_settings(config, self.settings["preset"])[
                                       "steps" if config["backend"] == restyle.BACKEND_WAN_VACE else "cloud_steps"],
                                   inference_resolution=list(restyle.inference_size(width, height, self.settings["preset"]))
                                   if config["backend"] == restyle.BACKEND_WAN_VACE else None)
                        if hasattr(backend, "iter_sequence"):
                            expected = iter(pending)
                            produced = 0
                            for image in backend.iter_sequence(controls, targets, pending[0][0], progress):
                                try:
                                    row = next(expected)
                                except StopIteration:
                                    raise ValueError("The restyle backend returned too many frames.")
                                accept_output(row, image)
                                produced += 1
                                commit_ready()
                            try:
                                next(expected)
                            except StopIteration:
                                pass
                            else:
                                raise ValueError("The restyle backend returned an incomplete chunk.")
                            if produced != len(targets):
                                raise ValueError("The restyle backend returned an incomplete chunk.")
                        else:
                            outputs = backend.render_sequence(controls, targets, pending[0][0], progress)
                            if len(outputs) != len(targets):
                                raise ValueError("The restyle backend returned an incomplete chunk.")
                            for row, image in zip(pending, outputs):
                                accept_output(row, image)
                        chunks += 1
                        self.state["restyle_chunks"] = chunks
                        if self.chunk_mark is not None:
                            wall = time.monotonic() - self.chunk_mark
                            if wall > 1:
                                self.chunk_wall.append(wall)
                                if len(self.chunk_wall) > 4:
                                    del self.chunk_wall[:-4]
                                write_restyle_calibration(self.step_rate, getattr(self, "steps_per_chunk", 0),
                                                          target_length, self.chunk_wall,
                                                          getattr(self, "anchor_seconds", None))
                            self.chunk_mark = None
                        pending.clear()
                        commit_ready()

                    if config.get("generate_anchor") and not config.get("reference_image"):
                        self.ensure_restyle_anchor(backend, config, logger, width, height, scale, progress, profile)

                    frames = media.timed_frames(source, stream, scale, width, height)
                    for index, (pts, duration, frame) in enumerate(frames):
                        self.check()
                        count = index + 1
                        if self.state["state"] == "analyzing":
                            self.analysis = ("rendering first frames", count,
                                             getattr(self, "analyzed_frames", 0))
                        if origin is None:
                            origin = pts
                        cached = index < len(existing)
                        if cached and existing[index] != [pts, duration]:
                            raise ValueError("Source timeline differs from the checkpoint.")
                        image = media.to_bgr(frame, reformatter, profile)
                        packed = self.pack_frame(image)
                        if cached:
                            context.append(packed)
                            continue
                        if not pending:
                            chunk_context = list(context)
                        pending.append((index, pts, duration, packed))
                        context.append(packed)
                        if len(pending) == target_length:
                            flush_chunk()
                    flush_chunk()
                    commit_ready(force=True)
                    if count < len(existing):
                        raise ValueError("Source is shorter than its verified checkpoint.")
                    if transform and anchors and max(anchors) > count:
                        raise ValueError("A subject anchor is outside the clip. Choose a frame inside the selected stream.")
            except Exception as error:
                logger.log("job_error", backend=config["backend"], error=str(error)[:500])
                raise
            if transform:
                anchor_frames = {anchor["frame"] for anchor in self.settings.get("subject_anchors", [])}
                outcomes, events = subject_audit(self.state["units"], anchor_frames)
                if not outcomes["transformed"]:
                    raise ValueError("No verified face replacements. Choose a clear subject or use an explicit anchor.")
                self.state["subject_outcomes"] = outcomes
                self.state["subject_events"] = events
            else:
                self.state["subject_outcomes"] = {}
                self.state["subject_events"] = {}
            self.state["restyle_chunks"] = chunks
            logger.log("job_render_complete", backend=config["backend"], chunks=chunks,
                       committed=self.state["committed"])
        return width, height, scale, rate

    def publish(self, intent):
        if self.destination.exists():
            if self.destination.is_symlink() or sha256(self.destination, self.check) != intent["sha256"]:
                raise ValueError("The export filename is occupied. Existing files were preserved.")
        else:
            if not self.stage.is_file() or sha256(self.stage, self.check) != intent["sha256"]:
                raise ValueError("The staged export is missing or changed. Retry finalization.")
            destination_for(self.source, str(self.destination))
            self.check()
            if os.name == "nt":
                replace_with_retry(self.stage, self.destination, os.rename)  # Refuses an occupied destination.
            else:
                os.link(self.stage, self.destination)
                self.stage.unlink()
        stat = self.destination.stat()
        self.save("completed", verification=intent["verification"], publication=None, error=None,
                  export_sha256=intent["sha256"], export_bytes=stat.st_size, export_modified_ns=stat.st_mtime_ns)

    def run(self):
        if self.state["state"] in {"completed", "canceled"}:
            emit("job", **summary(self.settings, self.state))
            return
        if not supports_snapshot(self.settings):
            raise ValueError("Runtime changed since this job was created. Start a new job.")
        self.save("analyzing", error=None)
        try:
            self.validate_source()
            if self.settings["workflow"] in RESTYLE_WORKFLOWS | TRANSFORM_WORKFLOWS:
                with media.open_media(self.source) as probe:
                    video = media.select_stream(probe, self.settings["video"], "video")
                    w, h, clock = media.video_profile(video)
                    # The validation pass decodes every frame; the total is the
                    # declared count or a rate×duration estimate — honest
                    # progress, not a promise of exactness on irregular media.
                    declared = int(video.frames or 0)
                    if declared <= 0 and probe.duration and video.average_rate:
                        declared = int(round(float(video.average_rate) * probe.duration / av.time_base))
                    self.analysis = ("validating frames", 0, declared)
                    try:
                        for i, row in enumerate(media.timed_frames(probe, video, clock, w, h)):
                            self.analysis = ("validating frames", i + 1, declared)
                            if i % 30 == 0:
                                self.check()
                        del row
                        self.analyzed_frames = i + 1
                        self.save(total_frames=i + 1)
                    finally:
                        self.analysis = None
            if self.settings["workflow"] in TRANSFORM_WORKFLOWS:
                if dependency_hashes(Path(self.settings["visual_root"]), self.check) != self.settings["dependencies"]:
                    raise ValueError("The pinned visual runtime changed. Start a new job.")
                for field in ("avatar", "identity_file"):
                    identity = self.settings["identity"]
                    if sha256(local_path(identity[field]), self.check) != identity[field + "_sha256"]:
                        raise ValueError("The saved Identity or avatar changed. Start a new job.")
            if self.settings["workflow"] in RESTYLE_WORKFLOWS:
                config = restyle.normalize_config(self.settings.get("restyle"))
                reference = config.get("reference_image")
                if reference and sha256(local_path(reference["path"]), self.check) != reference["sha256"]:
                    raise ValueError("The realism reference image changed. Start a new job.")
                if config["backend"] == restyle.BACKEND_WAN_VACE:
                    missing = restyle.missing_files(restyle.default_model_root(), restyle.WAN_REQUIRED_FILES)
                    if missing:
                        raise ValueError("The local Hyper-Realistic model changed or is incomplete. Re-run acquire-restyle or start a new job.")
                    if config["control_mode"] == "depth" and restyle.missing_files(
                            restyle.default_depth_root(), restyle.DEPTH_REQUIRED_FILES):
                        raise ValueError("The local depth-control model changed or is incomplete. Re-run acquire-restyle or start a new job.")
                elif not os.environ.get("FAL_KEY"):
                    raise ValueError("FAL_KEY is not configured for the optional cloud backend.")
            intent = self.state.get("publication")
            if intent and (self.stage.is_file() or self.destination.exists()):
                self.publish(intent)
                return
            destination_for(self.source, str(self.destination))
            if self.stage.exists():
                if not self.state.get("stage_reserved") or self.stage.is_symlink():
                    raise ValueError("The private staging filename is occupied.")
                self.stage.unlink()
            # Model load, GPU warmup and the first uncommitted frames all run
            # before the first commit flips the state to running — until then
            # heartbeats carry what the renderer is doing instead of a bare
            # "analyzing" that looks stuck for minutes under GPU contention.
            self.analysis = ("preparing renderer", 0, 0)
            width, height, scale, rate = self.render_frames()
            self.analysis = None
            timeline = list(self.cached_timeline())
            origin = timeline[0][0]
            if shutil.disk_usage(self.destination.parent).free < MIN_FREE + self.state["cache_bytes"]:
                raise ValueError("Free disk space at the export destination and retry.")
            self.save("finalizing", publication=None, stage_reserved=True)
            with self.stage.open("xb"):
                pass
            media.encode(self.stage, self.source, self.settings["audio"], self.frames(width, height),
                         width, height, scale, origin, rate, self.job.name, self.check, self.settings["preset"])
            verification = media.verify(self.stage, self.source, self.settings["audio"], timeline,
                                        width, height, scale, origin, self.check)
            verification["quality_profile"] = self.settings["preset"]
            if self.settings["workflow"] == "restyle-transform":
                verification["workflow_order"] = ["restyle", "transform"]
            if self.settings["workflow"] in RESTYLE_WORKFLOWS:
                config = restyle.normalize_config(self.settings.get("restyle"))
                reference = config.get("reference_image")
                verification["restyle"] = {
                    "preset": config["preset"], "backend": config["backend"], "prompt": config["prompt"],
                    "negative_prompt": config["negative_prompt"],
                    "transformation_strength": config["transformation_strength"],
                    "source_adherence": config["source_adherence"],
                    "conditioning_scale": restyle.control_scale(config),
                    "control_mode": config["control_mode"],
                    "control_mask": "all-generation/default" if config["backend"] == restyle.BACKEND_WAN_VACE else None,
                    "seed": config["seed"],
                    "guidance_scale": config["guidance_scale"],
                    "restore_first": config["restore_first"],
                    "temporal_reference": config["temporal_reference"],
                    "generate_anchor": config["generate_anchor"],
                    "auto_anchor": self.restyle_anchor_info(),
                    "reference_image": {"origin": reference.get("origin"), "sha256": reference["sha256"],
                                        "bytes": reference.get("bytes")} if reference else None,
                    "input_resolution": [width, height], "output_resolution": [width, height],
                    "inference_resolution": list(restyle.inference_size(width, height, self.settings["preset"]))
                        if config["backend"] == restyle.BACKEND_WAN_VACE else None,
                    "quality_steps": restyle.quality_settings(config, self.settings["preset"])[
                        "steps" if config["backend"] == restyle.BACKEND_WAN_VACE else "cloud_steps"],
                    "effective_quality_steps": restyle.effective_step_count(
                        restyle.quality_settings(config, self.settings["preset"])["steps"],
                        config["transformation_strength"])
                        if config["backend"] == restyle.BACKEND_WAN_VACE else None,
                    "chunks": self.state.get("restyle_chunks", 0),
                    "model": config.get("model") if config["backend"] == restyle.BACKEND_WAN_VACE else {
                        "endpoint": restyle.FAL_RESTYLE_ENDPOINT,
                        "restore_endpoint": restyle.FAL_RESTORE_ENDPOINT if config["restore_first"] else None,
                    },
                    "cloud_upload_consent": config["cloud_upload_consent"],
                    "cloud_cost_acknowledged": config["cloud_cost_acknowledged"],
                }
            if self.state["subject_outcomes"]:
                outcomes = self.state["subject_outcomes"]
                verification["transformed_frames"] = outcomes["transformed"]
                verification["unmodified_frames"] = len(timeline) - outcomes["transformed"]
                verification["subject_outcomes"] = outcomes
                verification["subject_events"] = self.state.get("subject_events")
                verification["subject_anchors"] = len(self.settings["subject_anchors"])
                verification["subject_replay_from_frame"] = self.state.get("subject_replay_from_frame")
            self.validate_source()
            with self.stage.open("r+b") as file:
                os.fsync(file.fileno())
            intent = {"sha256": sha256(self.stage, self.check), "verification": verification}
            self.save("finalizing", publication=intent)
            self.publish(intent)
        except JobStopped as exc:
            if self.state.get("publication") and self.destination.exists():
                # Publication already won the race. Recovery finishes acknowledgement.
                self.save("interrupted")
            else:
                self.save("paused" if str(exc) == "pause" else "canceled")
        except (ValueError, OSError, av.error.FFmpegError) as exc:
            self.save("failed", error=actionable(exc))
            raise


def write_restyle_calibration(step_rate, steps_per_chunk, frames_per_chunk, chunk_wall, anchor_seconds=None):
    """Persist measured diffusion cost next to the runtime overlay so the host can
    set honest expectations before a job is queued."""
    try:
        overlay = restyle.default_runtime_overlay()
        path = overlay.parent / "restyle-calibration.json"
        if anchor_seconds is None:
            # Anchor cost is hardware-bound, not job-bound — a job without
            # generation inherits the last measurement rather than dropping it.
            try:
                anchor_seconds = read_json(path).get("anchor_seconds")
            except Exception:
                anchor_seconds = None
        payload = {"step_seconds": round(step_rate, 3) if step_rate else None,
                   "steps_per_chunk": steps_per_chunk or 0,
                   "frames_per_chunk": frames_per_chunk,
                   "chunk_seconds": round(sum(chunk_wall) / len(chunk_wall), 2) if chunk_wall else None,
                   "anchor_seconds": round(anchor_seconds, 1) if anchor_seconds else None,
                   "measured_at": time.time()}
        write_json(path, payload)
    except Exception:
        pass


def actionable(error):
    if isinstance(error, ValueError) and not isinstance(error, av.error.FFmpegError):
        return str(error)[:400]
    if isinstance(error, av.error.FFmpegError):
        return "Media decoding or encoding failed. Verify the clip and runtime (code %s)." % error.errno
    return "A required local file could not be accessed. Check disk space and file permissions."


def operate(args):
    job = local_path(args.job)
    if args.cmd == "run":
        with lease(job.parent / "render.lease"), lease(job / "lease"):
            RenderJob(job).run()
        return
    try:
        with lease(job / "lease"):
            settings, state = manifest(job)
            if state["state"] in ACTIVE:
                state["state"] = "interrupted"
            if args.cmd == "cancel" and state["state"] in RESUMABLE:
                if state.get("publication") and Path(settings["destination"]).exists():
                    raise ValueError("The export may already be published. Resume to verify it.")
                state["state"] = "canceled"
                write_json(job / "state.json", state)
            if args.cmd == "cleanup":
                if state["state"] not in {"completed", "canceled"}:
                    raise ValueError("Cancel the job or finish the export before clearing its cache.")
                for path in job.iterdir():
                    stem = path.stem
                    if stem.startswith("unit-") and stem[5:].isdigit() and path.suffix in {".frames", ".part"}:
                        path.unlink()
                destination = Path(settings["destination"])
                stage = destination.with_name(".chronotrix-" + job.name + ".part.mp4")
                if state.get("stage_reserved") and stage.is_file() and not stage.is_symlink():
                    stage.unlink()
                (job / "transform-session.json").unlink(missing_ok=True)
                (job / "restyle-last.frame").unlink(missing_ok=True)
                (job / "restyle-last.part").unlink(missing_ok=True)
                state.update(cache_cleared=True, cache_bytes=0)
                write_json(job / "state.json", state)
            if args.cmd == "discard":
                # Removal is terminal: active work must pause or cancel first,
                # then the whole job directory goes — checkpoint, cache and
                # manifest. The published export at the destination is the
                # operator's artifact and is never touched; only a stranded
                # staging wedge is reclaimed so discard leaves no residue.
                # The lease file is open until this block exits, so the
                # directory is emptied here and removed after the release.
                if state["state"] in ACTIVE:
                    raise ValueError("Pause or cancel the job before removing it from the queue.")
                destination = Path(settings["destination"])
                stage = destination.with_name(".chronotrix-" + job.name + ".part.mp4")
                if state.get("stage_reserved") and stage.is_file() and not stage.is_symlink():
                    stage.unlink()
                for child in job.iterdir():
                    if child.name == "lease":
                        continue
                    if child.is_dir() and not child.is_symlink():
                        shutil.rmtree(child)
                    else:
                        child.unlink()
    except JobBusy:
        settings, state = manifest(job)
        if args.cmd in {"pause", "cancel"} and state["state"] in ACTIVE and state.get("attempt"):
            write_json(job / "signal.json", {"attempt": state["attempt"], "op": args.cmd})
        if args.cmd in {"cleanup", "discard"}:
            raise
    if args.cmd == "discard":
        (job / "lease").unlink(missing_ok=True)
        job.rmdir()
        emit("discarded", id=job.name)
        return
    emit("job", **summary(settings, state))


class SubjectCheckAdapter:
    """Client for the lightweight checksubjects.py validation adapter."""

    def __init__(self, visual_root, width, height):
        self.visual_root = visual_root
        self.width, self.height = width, height
        self.size = width * height * 3
        self.child = None

    def __enter__(self):
        import tempfile
        folder = tempfile.mkdtemp(prefix="chronotrix-check-")
        descriptor = Path(folder) / "check-session.json"
        write_json(descriptor, {"visual_root": str(self.visual_root), "size": [self.width, self.height]})
        visual_python = Path(self.visual_root) / "runtime/python.exe"
        self.child = subprocess.Popen([str(visual_python), "-I", "-B", "-u",
                                       str(Path(__file__).with_name("checksubjects.py")), str(descriptor)],
                                      stdin=subprocess.PIPE, stdout=subprocess.PIPE, stderr=subprocess.DEVNULL,
                                      creationflags=getattr(subprocess, "CREATE_NO_WINDOW", 0))
        deadline = time.monotonic() + 120
        ready = b""
        while time.monotonic() < deadline and not ready:
            if self.child.poll() is not None:
                break
            ready = self.child.stdout.read(1)
        if ready != b"R":
            self.__exit__(None, None, None)
            raise ValueError("Subject check could not initialize the pinned visual runtime.")
        return self

    def __exit__(self, *_):
        if self.child is not None:
            if self.child.poll() is None:
                self.child.kill()
            try:
                self.child.wait()
            except Exception:
                pass
        self.child = None
        return False

    def analyze(self, image, ordinal):
        self.child.stdin.write(FRAME_REQUEST.pack(ordinal, 0.0))
        self.child.stdin.write(memoryview(image))
        self.child.stdin.flush()
        count = struct.unpack("<I", self.child.stdout.read(4))[0]
        faces = []
        face_struct = struct.Struct("<4i")
        for _ in range(count):
            bounds = face_struct.unpack(self.child.stdout.read(face_struct.size))
            embedding = np.frombuffer(self.child.stdout.read(512 * 4), dtype=np.float32).copy()
            appearance = np.frombuffer(self.child.stdout.read(12 * 4), dtype=np.float32)
            vector = embedding if np.any(embedding) else None
            signature = None
            if np.any(appearance):
                signature = tuple(tuple(float(v) for v in appearance[r * 4:(r + 1) * 4]) for r in range(3))
            faces.append({"bounds": bounds, "embedding": vector, "appearance": signature})
        return faces


def check_subjects(args):
    """Pre-render validation: resolve every anchor on its frame and predict how
    much of the clip the anchored subject is confidently visible in."""
    source = local_path(args.source)
    if not args.visual_root:
        raise ValueError("Subject check needs the pinned visual runtime root.")
    anchors = parse_anchors(args.subject_anchor, media.MAX_FRAMES)
    if not anchors:
        raise ValueError("Choose at least one subject anchor to check.")
    visual_root = local_path(args.visual_root)
    with media.open_media(source) as container:
        stream = media.select_stream(container, args.video, "video")
        profile = media.video_profile(stream)
        width, height, scale = profile
        total = stream.frames or 0
        if total <= 0 and stream.duration and stream.time_base:
            rate = stream.average_rate or stream.base_rate
            if rate:
                total = int(stream.duration * stream.time_base * rate)
        sample_count = max(4, min(32, args.samples))
        if total > sample_count:
            stride = total / sample_count
            samples = sorted({1 + round(index * stride) for index in range(sample_count)})
        else:
            samples = []
        needed = sorted({anchor["frame"] for anchor in anchors} | set(samples))
        results = {}
        with SubjectCheckAdapter(visual_root, width, height) as adapter:
            reformatter = VideoReformatter()
            ordinal = 0
            for pts, _, frame in media.timed_frames(container, stream, scale, width, height):
                ordinal += 1
                if ordinal not in needed:
                    continue
                image = np.ascontiguousarray(media.to_bgr(frame, reformatter, profile))
                results[ordinal] = adapter.analyze(image, ordinal)
                if ordinal >= needed[-1]:
                    break
    if any(anchor["frame"] not in results for anchor in anchors):
        raise ValueError("The clip ended before every anchor frame.")

    # Resolve each anchor on its own frame: exactly one padded landmark box
    # must contain the click, exactly as the render tracker resolves it.
    width_f, height_f = float(width), float(height)
    reports = []
    for anchor in anchors:
        faces = results.get(anchor["frame"], [])
        px, py = anchor["x"] * width_f, anchor["y"] * height_f
        hits = [index for index, face in enumerate(faces)
                if face["bounds"][0] <= px < face["bounds"][2] and face["bounds"][1] <= py < face["bounds"][3]]
        report = {"frame": anchor["frame"], "faces": len(faces)}
        if len(hits) == 1:
            face = faces[hits[0]]
            if face["embedding"] is None:
                report["status"] = "unverifiable"
            else:
                report["status"] = "resolved"
                report["embedding"] = face["embedding"]
                report["appearance"] = face["appearance"]
        elif len(hits) > 1:
            report["status"] = "ambiguous"
        elif faces:
            report["status"] = "no-face-at-point"
        else:
            report["status"] = "no-faces"
        reports.append(report)

    # Visibility prediction: each sample belongs to the latest anchor at or
    # before it (the render tracker's governing-anchor rule), and the best
    # two-channel verdict across the frame's faces classifies the sample.
    visible = {"confident": 0, "marginal": 0, "missing": 0, "unanchored": 0}
    detail = []
    for number in samples:
        if number not in results:
            continue
        governing = None
        for report in reports:
            if report["frame"] <= number and report.get("embedding") is not None:
                governing = report
        if governing is None:
            visible["unanchored"] += 1
            detail.append({"frame": number, "verdict": "unanchored"})
            continue
        best = "missing"
        best_embed = best_app = None
        for face in results[number]:
            embed_sim = app_sim = None
            if face["embedding"] is not None:
                embed_sim = float(np.dot(face["embedding"], governing["embedding"]))
            if face["appearance"] is not None and governing.get("appearance") is not None:
                app_sim = appearance_similarity(np, face["appearance"], governing["appearance"])
            verdict = identity_verdict(embed_sim, app_sim, governing.get("appearance") is not None)
            if verdict == "confident":
                best = "confident"
                best_embed, best_app = embed_sim, app_sim
                break
            if verdict == "marginal":
                best = "marginal"
                best_embed, best_app = embed_sim, app_sim
        visible[best] += 1
        row = {"frame": number, "verdict": best, "faces": len(results[number])}
        if best_embed is not None:
            row["embedding_similarity"] = round(best_embed, 3)
        if best_app is not None:
            row["appearance_similarity"] = round(best_app, 3)
        detail.append(row)
    for report in reports:
        report.pop("embedding", None)
        report.pop("appearance", None)
    emit("subject-check", anchors=reports, samples=detail, visibility=visible,
         frames_examined=len(results), clip_frames=total or None)



def preview(args):
    settings, state = manifest(local_path(args.job))
    if state["state"] != "completed" or not 0 <= args.frame < state["committed"]:
        raise ValueError("Choose a completed export and a frame inside its verified range.")
    source = local_path(settings["source"])
    destination = local_path(settings["destination"])
    stat = source.stat()
    if (stat.st_size, stat.st_mtime_ns) != (settings["source_bytes"], settings["source_modified_ns"]):
        raise ValueError("The original clip changed. Preview cannot match it to this export.")
    stat = destination.stat()
    if (stat.st_size, stat.st_mtime_ns) != (state.get("export_bytes"), state.get("export_modified_ns")):
        raise ValueError("The exported file changed. Preview cannot match it to this job.")
    proof = state["verification"]
    denominator = proof["video_time_base"][1]
    origin = proof["source_first_pts"]
    unit = state["units"][args.frame // UNIT_SIZE]
    pts, _ = unit["timeline"][args.frame - unit["start"]]
    source_time = Fraction(pts, denominator)
    output_time = Fraction(pts - origin, denominator)
    original = media.preview_jpeg(source, settings["video"], source_time)
    result = media.preview_jpeg(destination, 0, output_time)
    subject = unit.get("subjects")
    evidence = {}
    if subject:
        track, outcome = subject[args.frame - unit["start"]]
        evidence = {"subject_track": track, "subject_outcome": Decision(outcome).name.lower()}
    emit("preview", frame=args.frame, time_seconds=float(output_time),
         original=base64.b64encode(original).decode("ascii"), processed=base64.b64encode(result).decode("ascii"), **evidence)


def sample_frame(args):
    """Render a small finalized preview of a restyle job's real pipeline output.

    Nine source frames at the requested window are diffused with the job's own
    configuration at full quality — the honest cost of knowing what hours of
    compute will produce before committing to them. Anchor generation is shared
    with the real job: work done here is reused there, never repeated.
    """
    job = local_path(args.job)
    settings, state = manifest(job)
    if settings["workflow"] not in RESTYLE_WORKFLOWS:
        raise ValueError("Sample preview is available for Hyper-Realistic Restyle jobs.")
    config = restyle.normalize_config(settings.get("restyle"))
    if config["backend"] != restyle.BACKEND_WAN_VACE:
        raise ValueError("Sample preview is implemented for the local restyle backend.")
    if state["state"] in ACTIVE:
        raise ValueError("Pause or finish the job before rendering a sample — both need the GPU.")
    source = local_path(settings["source"])
    stat = source.stat()
    if (stat.st_size, stat.st_mtime_ns) != (settings["source_bytes"], settings["source_modified_ns"]):
        raise ValueError("The original clip changed.")
    job_obj = RenderJob(job)
    logger = restyle.RestyleLogger(job)

    def progress(info):
        job_obj.check()
        emit("sample-progress", id=job.name, **info)

    with media.open_media(source) as container:
        stream = media.select_stream(container, settings["video"], "video")
        profile = media.video_profile(stream)
        width, height, scale = profile
        rate = float(stream.average_rate or 30)
        reformatter = VideoReformatter()
        total = int(state.get("total_frames", 0) or 0)
        # 9 frames is the minimum Wan-compatible window and the cheapest honest
        # preview. Longer windows add cost without adding fidelity here: the
        # noise that short windows showed in earlier testing was caused by the
        # reference latent slots (see below), not by the window length.
        window = int(args.frames) if args.frames else 9
        start = int(args.frame) if args.frame else max(0, (total or 1) // 2 - window // 2)
        frames = []
        for index, (_, _, frame) in enumerate(media.timed_frames(container, stream, scale, width, height)):
            job_obj.check()
            if index < start:
                continue
            frames.append(media.to_bgr(frame, reformatter, profile))
            if len(frames) == window:
                break
            if index > start + window * 4:
                break
        if len(frames) < 5:
            raise ValueError("The clip does not have enough frames at that position for a sample.")
        with restyle.create_backend(config, settings["preset"], width, height, logger, job, rate) as backend:
            # Deliberately NO first-frame anchor / reference image. Measured on
            # this pipeline: the reference slots enter the latent stream as
            # pure noise, and at preview lengths their share of the temporal
            # lattice (1/4 at nine frames vs 1/20 in production chunks) poisons
            # color convergence — 9-frame with-reference samples render as
            # chromatic noise while the identical no-reference run is clean.
            # The reference exists for cross-chunk consistency, which a single
            # isolated preview frame does not exercise; per-frame look — the
            # thing a preview exists to show — is faithful without it.
            progress({"stage": "sample_diffusion"})
            output = backend.render_sequence([], frames, start, progress)
            if not output:
                raise ValueError("The backend returned no sample frames.")
            image = output[len(output) // 2]
    # The display jpeg inherits the peek encoder but at inspection resolution;
    # the full-quality frame is kept as a PNG artifact in the job directory —
    # a preview users judge quality on must not be a 480x270 thumbnail.
    from PIL import Image
    png_path = job / "sample-preview.png"
    pending = job / "sample-preview.tmp"
    Image.fromarray(image[:, :, ::-1], "RGB").save(pending, format="PNG")
    os.replace(pending, png_path)
    frame = av.VideoFrame.from_ndarray(np.ascontiguousarray(image), format="bgr24")
    emit("sample", id=job.name, frame_index=start, png=png_path.name,
         image=base64.b64encode(media.frame_jpeg(frame, None, 960, 540)).decode("ascii"))


def latest_frame(args):
    """Serve the newest committed frame so a running job can be watched.

    Unit files are written atomically (.part → fsync → rename), so a completed
    unit is always a consistent read; state.json names the verified units.
    """
    job = local_path(args.job)
    settings, state = manifest(job)
    if state["committed"] < 1 or not state["units"]:
        raise ValueError("No processed frames are committed yet.")
    source = local_path(settings["source"])
    stat = source.stat()
    if (stat.st_size, stat.st_mtime_ns) != (settings["source_bytes"], settings["source_modified_ns"]):
        raise ValueError("The original clip changed.")
    with media.open_media(source) as probe:
        stream = media.select_stream(probe, settings["video"], "video")
        width, height, _ = media.video_profile(stream)
    index = len(state["units"]) - 1
    unit = state["units"][index]
    path = job / f"unit-{index:05}.frames"
    if not path.is_file() or path.stat().st_size != unit["bytes"]:
        raise ValueError("The latest committed unit is not readable.")
    pts = duration = block = None
    with path.open("rb") as file:
        for pts, duration in unit["timeline"]:
            saved_pts, saved_duration, size = FRAME_HEADER.unpack(file.read(FRAME_HEADER.size))
            if (saved_pts, saved_duration) != (pts, duration) or not 0 < size <= width * height * 3 + 65536:
                raise ValueError("The latest committed unit does not match the checkpoint.")
            block = file.read(size)
    image = zlib.decompress(block)
    if len(image) != width * height * 3:
        raise ValueError("The latest committed frame could not be decoded faithfully.")
    frame = av.VideoFrame.from_ndarray(
        np.frombuffer(image, dtype=np.uint8).reshape(height, width, 3), format="bgr24")
    emit("latest-frame", id=job.name, frame=unit["start"] + len(unit["timeline"]), pts=pts,
         image=base64.b64encode(media.frame_jpeg(frame)).decode("ascii"))


def source_frame(args):
    source = local_path(args.source)
    if not 1 <= args.frame <= media.MAX_FRAMES:
        raise ValueError("Choose a source frame between 1 and 60,000.")
    stat = source.stat()
    jpeg, pts, scale, relative = media.source_frame_jpeg(source, args.video, args.frame)
    now = source.stat()
    if (stat.st_size, stat.st_mtime_ns) != (now.st_size, now.st_mtime_ns):
        raise ValueError("The source changed while opening the frame. Import it again.")
    emit("source-frame", frame=args.frame, pts=pts, timescale=scale, time_seconds=float(relative),
         source_bytes=str(stat.st_size), source_modified_ns=str(stat.st_mtime_ns), image=base64.b64encode(jpeg).decode("ascii"))


def source_frames(args):
    """Decode once in presentation order and emit a consecutive run of frames.

    Anchor picking steps forward far more often than it jumps: one pass that
    yields a batch keeps stepping linear instead of quadratic in the ordinal.
    """
    source = local_path(args.source)
    count = min(max(1, args.count), 32)
    if not 1 <= args.frame <= media.MAX_FRAMES:
        raise ValueError("Choose a source frame between 1 and 60,000.")
    stat = source.stat()
    emitted = 0
    with media.open_media(source) as container:
        stream = media.select_stream(container, args.video, "video")
        profile = media.video_profile(stream)
        width, height, scale = profile
        for ordinal, (pts, _, frame) in enumerate(media.timed_frames(container, stream, scale, width, height), 1):
            if ordinal == 1:
                origin = pts
            if ordinal < args.frame:
                continue
            if ordinal >= args.frame + count:
                break
            emit("source-frame", frame=ordinal, pts=pts, timescale=scale,
                 time_seconds=float(Fraction(pts - origin, scale)), batch=True,
                 image=base64.b64encode(media.frame_jpeg(frame, profile)).decode("ascii"))
            emitted += 1
    now = source.stat()
    if (stat.st_size, stat.st_mtime_ns) != (now.st_size, now.st_mtime_ns):
        raise ValueError("The source changed while opening the frames. Import it again.")
    if emitted == 0:
        raise ValueError("The selected stream does not contain that frame.")
    emit("source-frames-batch", first=args.frame, count=emitted,
         source_bytes=str(stat.st_size), source_modified_ns=str(stat.st_mtime_ns))


def queue_rows(directory):
    root = local_path(directory, exists=False)
    if not root.is_dir():
        return
    entries = sorted((path for path in root.iterdir() if len(path.name) == 32 and path.is_dir()
                      and not path.is_symlink()), key=lambda path: path.stat().st_mtime, reverse=True)
    for job in entries[:100]:
        try:
            with lease(job / "lease"):
                settings, state = manifest(job)
                if state["state"] in ACTIVE:
                    state["state"] = "interrupted"
        except JobBusy:
            settings, state = manifest(job)
        except (FileNotFoundError, ValueError):
            continue
        emit("job", **summary(settings, state))


def cli():
    parser = argparse.ArgumentParser(description=__doc__)
    commands = parser.add_subparsers(dest="cmd", required=True)
    commands.add_parser("hello")
    probe = commands.add_parser("probe")
    probe.add_argument("source")
    commands.add_parser("list").add_argument("queue")
    batch = commands.add_parser("source-frames")
    batch.add_argument("source")
    batch.add_argument("video", type=int)
    batch.add_argument("frame", type=int)
    batch.add_argument("--count", type=int, default=8)
    frame = commands.add_parser("source-frame")
    frame.add_argument("source")
    frame.add_argument("video", type=int)
    frame.add_argument("frame", type=int)
    add = commands.add_parser("create")
    for name in ("queue", "source", "destination"):
        add.add_argument(name)
    add.add_argument("--video", type=int, required=True)
    sound = add.add_mutually_exclusive_group()
    sound.add_argument("--audio", type=int)
    sound.add_argument("--silent", action="store_true")
    add.add_argument("--workflow", choices=("bypass", "restore", "transform", "restyle", "restyle-transform"), default="restore")
    add.add_argument("--quality", choices=tuple(media.ENCODE_PROFILES), default="refine-dev/1")
    add.add_argument("--restyle-backend", choices=restyle.BACKENDS)
    add.add_argument("--restyle-control", choices=restyle.CONTROL_MODES)
    add.add_argument("--restyle-strength", type=float)
    add.add_argument("--restyle-adherence", type=float)
    add.add_argument("--restyle-seed", type=int)
    add.add_argument("--restyle-steps", type=int)
    add.add_argument("--restyle-guidance", type=float)
    add.add_argument("--prompt")
    add.add_argument("--negative-prompt")
    add.add_argument("--restyle-reference")
    add.add_argument("--restyle-no-reference", action="store_true")
    add.add_argument("--restyle-restore-first", action="store_true")
    add.add_argument("--restyle-no-restore-first", action="store_true")
    add.add_argument("--restyle-no-temporal-reference", action="store_true")
    add.add_argument("--fast-single-face", action="store_true")
    add.add_argument("--restyle-cloud-consent", action="store_true")
    add.add_argument("--restyle-cloud-cost-acknowledged", action="store_true")
    add.add_argument("--identity-snapshot")
    add.add_argument("--visual-root")
    add.add_argument("--subject-anchor", action="append", nargs=3, metavar=("FRAME", "X", "Y"), default=[])
    add.add_argument("--subject-source-stamp", type=int, nargs=2, metavar=("BYTES", "MTIME_NS"))
    add.add_argument("--cache-mb", type=int, choices=range(16, 65537), default=DEFAULT_CACHE // 1048576,
                     metavar="16..65536")
    check = commands.add_parser("check-subjects")
    check.add_argument("source")
    check.add_argument("video", type=int)
    check.add_argument("--subject-anchor", action="append", nargs=3, metavar=("FRAME", "X", "Y"), default=[])
    check.add_argument("--visual-root")
    check.add_argument("--samples", type=int, default=24)
    acquire = commands.add_parser("acquire-restyle")
    acquire.add_argument("--model-root")
    acquire.add_argument("--skip-depth", action="store_true")
    commands.add_parser("acquire-runtime")
    for op in ("run", "status", "pause", "cancel", "cleanup", "discard"):
        commands.add_parser(op).add_argument("job")
    still = commands.add_parser("preview")
    still.add_argument("job")
    still.add_argument("frame", type=int)
    commands.add_parser("latest-frame").add_argument("job")
    sample = commands.add_parser("sample")
    sample.add_argument("job")
    sample.add_argument("--frame", type=int, default=0)
    sample.add_argument("--frames", type=int, default=0)
    args = parser.parse_args()
    try:
        if args.cmd == "hello":
            av.codec.Codec("libx264", "w")
            try:
                restyle_capabilities = restyle.capabilities()
            except Exception as error:
                restyle_capabilities = {"available": False, "error": str(error), "backends": {}}
            emit("hello", runtime=version(), workflows=["bypass", "restore", "transform", "restyle", "restyle-transform"],
                 max_size=[1920, 1080], subject_anchors=True, max_quality=True, restyle=restyle_capabilities)
        elif args.cmd == "probe":
            emit("probe", **media.probe(local_path(args.source), count=True))
        elif args.cmd == "create":
            create(args)
        elif args.cmd == "check-subjects":
            check_subjects(args)
        elif args.cmd == "acquire-restyle":
            emit("restyle-acquisition", manifest=restyle.acquire_assets(
                args.model_root, include_depth=not args.skip_depth,
                progress=lambda **detail: emit("acquire-progress", **detail)))
        elif args.cmd == "list":
            queue_rows(args.queue)
        elif args.cmd == "preview":
            preview(args)
        elif args.cmd == "latest-frame":
            latest_frame(args)
        elif args.cmd == "sample":
            sample_frame(args)
        elif args.cmd == "source-frame":
            source_frame(args)
        elif args.cmd == "source-frames":
            source_frames(args)
        elif args.cmd == "acquire-runtime":
            emit("runtime-acquisition", manifest=restyle.acquire_runtime(
                progress=lambda **detail: emit("acquire-progress", **detail)))
        else:
            operate(args)
    except (ValueError, OSError, av.error.FFmpegError, JobBusy) as exc:
        emit("error", detail=str(exc) if isinstance(exc, JobBusy) else actionable(exc))
        return 2
    return 0


if __name__ == "__main__":
    sys.exit(cli())
