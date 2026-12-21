"""Focused Hyper-Realistic Restyle payload, routing, ordering and checkpoint tests."""

import argparse
import contextlib
import io
import json
import os
from pathlib import Path
import sys
import tempfile
from unittest import mock

ROOT = Path(__file__).resolve().parents[1]
DEV_DEPS = ROOT / "artifacts/chronotrix/dev-deps"
if DEV_DEPS.is_dir():
    sys.path.insert(0, str(DEV_DEPS))
sys.path.insert(0, str(ROOT / "chronotrix"))

import av
import numpy as np

import media
import restyle
import worker
from subjects import Decision


SOURCE = ROOT / "tests/generated/chronotrix/quality-baseline/quality-1b63d535/compression/compression-input.mp4"


def create_args(queue, source, destination, **overrides):
    values = {
        "queue": str(queue), "source": str(source), "destination": str(destination),
        "video": 0, "audio": None, "silent": True, "workflow": "restyle", "quality": "refine-dev/1",
        "identity_snapshot": None, "visual_root": None, "subject_anchor": [], "subject_source_stamp": None,
        "cache_mb": 1024, "restyle_backend": None, "restyle_control": None, "restyle_strength": .81,
        "restyle_adherence": .69, "restyle_seed": 1234, "restyle_steps": None, "restyle_guidance": 5.5,
        "prompt": "test photorealistic prompt", "negative_prompt": "test negative prompt",
        "restyle_reference": None, "restyle_no_reference": True,
        "restyle_restore_first": False, "restyle_no_restore_first": False,
        "restyle_no_temporal_reference": False,
        "restyle_cloud_consent": False, "restyle_cloud_cost_acknowledged": False,
    }
    values.update(overrides)
    return argparse.Namespace(**values)


def invoke_create(args):
    output = io.StringIO()
    with contextlib.redirect_stdout(output):
        worker.create(args)
    rows = [json.loads(line) for line in output.getvalue().splitlines() if line.strip()]
    return rows[-1]


def decode_frames(path):
    frames = []
    with av.open(str(path)) as container:
        stream = container.streams.video[0]
        for frame in container.decode(stream):
            frames.append(frame.reformat(format="bgr24").to_ndarray().copy())
    return frames


def test_config_payload_and_quality_routing():
    config = restyle.normalize_config()
    assert config["backend"] == restyle.BACKEND_WAN_VACE
    assert "photorealistic live-action" in config["prompt"].lower()
    assert "temporal jitter" in config["negative_prompt"].lower()
    assert .05 <= restyle.control_scale(config) <= 1.25

    weak = dict(config, source_adherence=.4)
    anchored = dict(config, source_adherence=.95)
    assert restyle.control_scale(anchored) > restyle.control_scale(weak)
    assert restyle.control_scale(dict(config, transformation_strength=.2)) == restyle.control_scale(
        dict(config, transformation_strength=.95))

    class FakeScheduler:
        order = 1

        def set_timesteps(self, count, device=None):
            self.timesteps = list(range(count))

    fake = FakeScheduler()
    truncated = restyle.StrengthScheduler(fake, .8)
    truncated.set_timesteps(30)
    assert len(truncated.timesteps) == 24
    assert truncated.timesteps[0] == 6
    assert restyle.effective_step_count(30, .8) == 24
    assert restyle.effective_step_count(30, 1.0) == 30

    standard = restyle.quality_settings(config, "refine-dev/1")
    maximum = restyle.quality_settings(config, "max-quality/1")
    assert maximum["steps"] > standard["steps"]
    assert maximum["pixel_budget"] > standard["pixel_budget"]
    assert maximum["cloud_intensity"] == "strong-v2"
    assert standard["cloud_intensity"] == "strong"
    assert maximum["detail_refine"] and not standard["detail_refine"]
    assert restyle.inference_size(1920, 1080, "max-quality/1") != restyle.inference_size(1920, 1080, "refine-dev/1")

    cloud = dict(config, backend=restyle.BACKEND_FAL_LTX, cloud_upload_consent=True, cloud_cost_acknowledged=True)
    standard_payload = restyle.fal_restyle_payload(cloud, "refine-dev/1", "https://example.invalid/in.mp4", 49, 24,
                                                   reference_url="https://example.invalid/ref.png")
    max_payload = restyle.fal_restyle_payload(cloud, "max-quality/1", "https://example.invalid/in.mp4", 49, 24)
    assert standard_payload["negative_prompt"] == cloud["negative_prompt"]
    assert standard_payload["image_url"] == "https://example.invalid/ref.png"
    assert standard_payload["resolution"] == "480p" and max_payload["resolution"] == "720p"
    assert standard_payload["generate_audio"] is False and max_payload["generate_audio"] is False
    assert max_payload["enable_detail_refine"] and not standard_payload["enable_detail_refine"]
    assert max_payload["num_inference_steps"] > standard_payload["num_inference_steps"]

    current = worker.version()
    for implementation in worker.STANDARD_PREDECESSORS:
        assert worker.supports_snapshot({"preset": "refine-dev/1", "workflow": "restyle",
                                         "version": {**current, "implementation": implementation}})
        # Subject tracking changed in this build: a predecessor job that ran
        # the tracker must restart instead of mixing two tracking behaviours.
        assert not worker.supports_snapshot({"preset": "refine-dev/1", "workflow": "transform",
                                             "version": {**current, "implementation": implementation}})
    assert not worker.supports_snapshot({"preset": "max-quality/1", "workflow": "restyle",
                                         "version": {**current, "implementation": worker.RESTYLE_PREDECESSOR}})

    try:
        restyle.normalize_config({"backend": restyle.BACKEND_FAL_LTX, "cloud_upload_consent": True})
    except restyle.RestyleError as error:
        assert "authorization" in str(error)
    else:
        raise AssertionError("cloud restyle without both explicit consent fields was accepted")


def test_cloud_restore_precedes_restyle():
    config = restyle.normalize_config({"backend": restyle.BACKEND_FAL_LTX, "restore_first": True,
                                       "cloud_upload_consent": True, "cloud_cost_acknowledged": True})
    with tempfile.TemporaryDirectory() as temporary:
        job = Path(temporary)
        logger = mock.Mock()
        backend = restyle.FalRenderToRealBackend(config, "max-quality/1", 640, 360, logger, job)
        backend._fps = 24
        calls = []

        def upload(path):
            return "uploaded-reference" if Path(path).suffix != ".mp4" else "uploaded-input"

        def run(endpoint, payload, progress, stage):
            calls.append((endpoint, dict(payload), stage))
            return {"video": {"url": "restored-input" if endpoint == restyle.FAL_RESTORE_ENDPOINT else "restyled-output"}}

        class Response:
            def __enter__(self):
                return self
            def __exit__(self, *_):
                return False
            def read(self):
                return b"encoded-output"

        context = np.zeros((360, 640, 3), dtype=np.uint8)
        target = np.full((360, 640, 3), 80, dtype=np.uint8)
        decoded = [context, target]
        backend.client = object()
        with mock.patch.object(backend, "upload_file", side_effect=upload), \
             mock.patch.object(backend, "run_endpoint", side_effect=run), \
             mock.patch.object(restyle, "encode_chunk_video", side_effect=lambda path, frames, fps: Path(path).write_bytes(b"in")), \
             mock.patch.object(restyle, "decode_video_frames", return_value=decoded), \
             mock.patch.object(restyle.urllib.request, "urlopen", return_value=Response()):
            output = backend.render_sequence([context], [target], 8, lambda info: None)
        assert [endpoint for endpoint, _, _ in calls] == [restyle.FAL_RESTORE_ENDPOINT, restyle.FAL_RESTYLE_ENDPOINT]
        assert calls[0][1]["noise_scale"] == .1
        assert calls[1][1]["video_url"] == "restored-input"
        assert calls[1][1]["intensity"] == "strong-v2"
        assert len(output) == 1 and output[0].shape == target.shape


class FakeBackend:
    def __init__(self):
        self.calls = []
        self.last_output = None

    def __enter__(self):
        return self

    def __exit__(self, *_):
        return False

    def render_sequence(self, context, targets, start, progress):
        progress({"stage": "fake", "step": 1, "steps": 1})
        self.calls.append({"context": len(context), "targets": len(targets), "start": start})
        output = []
        for frame in targets:
            if callable(frame):
                frame = frame()
            changed = frame.copy()
            changed[:, :, 0] = 255 - changed[:, :, 0]
            output.append(changed)
        return output


class ChainFakeBackend(FakeBackend):
    def __init__(self):
        super().__init__()
        self.cached_notes = []

    def note_cached_output(self, index, image):
        self.cached_notes.append(index)

    def render_sequence(self, context, targets, start, progress):
        progress({"stage": "fake-chain", "step": 1, "steps": 1})
        self.calls.append({"context": len(context), "targets": len(targets), "start": start})
        output = []
        for frame in targets:
            if callable(frame):
                frame = frame()
            changed = frame.copy()
            changed[:, :, 0] = 255 - changed[:, :, 0]
            changed[0, 0] = (213, 11, 91)
            output.append(changed)
        return output


class ChainIterFakeBackend(ChainFakeBackend):
    def iter_sequence(self, context, targets, start, progress):
        for image in self.render_sequence(context, targets, start, progress):
            yield image


class ChainTransformAdapter:
    instances = []

    def __init__(self, job, width, height):
        self.calls = []
        ChainTransformAdapter.instances.append(self)

    def __enter__(self):
        return self

    def __exit__(self, *_):
        return False

    def frame(self, image, frame_number, time_seconds):
        if tuple(int(value) for value in image[0, 0]) != (213, 11, 91):
            raise AssertionError("Transform did not receive the restyled frame")
        output = image.copy()
        output[:, :, 1] = 255 - output[:, :, 1]
        output[0, 0] = (213, 37, 199)
        self.calls.append((frame_number, time_seconds))
        return output, [1, int(Decision.TRANSFORMED)]


def write_chain_identity_snapshot(root):
    identity_file = root / "chain identity.json"
    avatar = root / "chain avatar.bin"
    identity_file.write_text('{"kind":"fluxform-identity","appearance":{}}', encoding="utf-8")
    avatar.write_bytes(b"avatar fixture")
    snapshot = root / "chain snapshot.json"
    snapshot.write_text(json.dumps({
        "schema": 1,
        "appearance": {},
        "identity_file": str(identity_file),
        "identity_file_sha256": worker.sha256(identity_file),
        "avatar": str(avatar),
        "avatar_sha256": worker.sha256(avatar),
    }), encoding="utf-8")
    return snapshot


def test_local_restore_precedes_control_extraction():
    backend = object.__new__(restyle.WanVACEBackend)
    backend.config = restyle.normalize_config({"control_mode": "depth", "restore_first": True})
    backend.inner_width, backend.inner_height = 64, 64
    calls = []
    source = np.full((32, 32, 3), 80, dtype=np.uint8)

    def cleanup(image):
        calls.append(("cleanup", float(image.mean())))
        return np.full_like(image, 140)

    class Depth:
        def __call__(self, image):
            calls.append(("depth", float(np.asarray(image).mean())))
            from PIL import Image
            return {"depth": Image.fromarray(np.zeros((64, 64), dtype=np.uint8), "L")}

    backend.depth_estimator = Depth()
    with mock.patch.object(restyle, "denoise_control_frame", side_effect=cleanup):
        backend.preprocess_frame(source)
    assert calls == [("cleanup", 80.0), ("depth", 140.0)]


def test_restyle_checkpoint_payload_and_media(tmp_path=None):
    if not SOURCE.is_file():
        raise AssertionError("matched compression fixture is missing: " + str(SOURCE))
    temporary = tempfile.TemporaryDirectory()
    root = Path(temporary.name)
    queue = root / "jobs"
    destination = root / "restyled.mp4"
    reference = root / "manual-reference.png"
    write_reference_png(reference, 55)
    fake = FakeBackend()
    real_default = restyle.default_config

    def small_chunks():
        config = real_default()
        config["chunking"] = {"target_frames": 9, "context_frames": 8, "max_frames": 17}
        return config

    with mock.patch.object(restyle, "missing_files", return_value=[]), \
         mock.patch.object(restyle, "default_config", side_effect=small_chunks), \
         mock.patch.object(restyle, "create_backend", return_value=fake):
        row = invoke_create(create_args(queue, SOURCE, destination,
                                        restyle_reference=str(reference), restyle_no_reference=False))
        job = queue / row["id"]
        request = json.loads((job / "request.json").read_text(encoding="utf-8"))
        assert request["workflow"] == "restyle"
        assert request["restyle"]["prompt"] == "test photorealistic prompt"
        assert request["restyle"]["negative_prompt"] == "test negative prompt"
        assert request["restyle"]["transformation_strength"] == .81
        assert request["restyle"]["source_adherence"] == .69
        assert request["restyle"]["seed"] == 1234
        assert request["restyle"]["reference_image"]["origin"] == "manual"
        output = io.StringIO()
        with contextlib.redirect_stdout(output):
            worker.RenderJob(job).run()

    state = json.loads((job / "state.json").read_text(encoding="utf-8"))
    assert state["state"] == "completed"
    assert state["committed"] == 48
    assert state["restyle_chunks"] == 6
    proof = state["verification"]
    assert proof["verified_frames"] == 48
    restyle_proof = proof["restyle"]
    assert restyle_proof["prompt"] == "test photorealistic prompt"
    assert restyle_proof["transformation_strength"] == .81
    assert restyle_proof["source_adherence"] == .69
    assert restyle_proof["chunks"] == 6
    assert restyle_proof["quality_steps"] == 30
    assert restyle_proof["reference_image"]["origin"] == "manual"
    assert restyle_proof["reference_image"]["sha256"] == worker.sha256(reference)
    assert fake.calls[0]["context"] == 0
    assert sum(call["targets"] for call in fake.calls) == 48
    assert all(call["targets"] <= 9 for call in fake.calls)

    log_rows = [json.loads(line) for line in (job / "restyle-log.jsonl").read_text(encoding="utf-8").splitlines()]
    starts = [row for row in log_rows if row["event"] == "chunk_start"]
    assert len(starts) == 6
    assert starts[0]["prompt"] == "test photorealistic prompt"
    assert starts[0]["negative_prompt"] == "test negative prompt"
    assert starts[0]["inference_resolution"]

    original = decode_frames(SOURCE)
    rendered = decode_frames(destination)
    assert len(original) == len(rendered) == 48
    differences = [float(np.mean(np.abs(a.astype(np.int16) - b.astype(np.int16))))
                   for a, b in zip(original[::12], rendered[::12])]
    assert min(differences) > 20, differences
    temporary.cleanup()


def test_restyle_transform_chain_order_checkpoint_and_resume():
    if not SOURCE.is_file():
        raise AssertionError("matched compression fixture is missing: " + str(SOURCE))
    temporary = tempfile.TemporaryDirectory()
    root = Path(temporary.name)
    queue = root / "jobs"
    destination = root / "restyle-transform.mp4"
    snapshot = write_chain_identity_snapshot(root)
    backends = []
    real_default = restyle.default_config

    def small_chunks():
        config = real_default()
        config["chunking"] = {"target_frames": 9, "context_frames": 8, "max_frames": 17}
        return config

    def backend_factory(*args, **kwargs):
        backend = ChainIterFakeBackend()
        backends.append(backend)
        return backend

    ChainTransformAdapter.instances = []
    with mock.patch.object(restyle, "missing_files", return_value=[]), \
         mock.patch.object(restyle, "default_config", side_effect=small_chunks), \
         mock.patch.object(restyle, "create_backend", side_effect=backend_factory), \
         mock.patch.object(worker, "TransformAdapter", ChainTransformAdapter):
        row = invoke_create(create_args(
            queue, SOURCE, destination, workflow="restyle-transform",
            identity_snapshot=str(snapshot), visual_root=str(ROOT),
            subject_anchor=[["1", ".5", ".5"]]))
        job = queue / row["id"]
        request = json.loads((job / "request.json").read_text(encoding="utf-8"))
        assert request["workflow"] == "restyle-transform"
        assert request["restyle"]["prompt"] == "test photorealistic prompt"
        assert request["identity"]["schema"] == 1
        assert request["subject_anchors"] == [{"frame": 1, "x": .5, "y": .5}]

        original_commit = worker.RenderJob.commit
        commits = {"count": 0}

        def pausing_commit(self, frames, subjects=None):
            original_commit(self, frames, subjects)
            commits["count"] += 1
            if commits["count"] == 3:
                worker.write_json(self.job / "signal.json", {"attempt": self.attempt, "op": "pause"})

        with mock.patch.object(worker.RenderJob, "commit", pausing_commit), \
             contextlib.redirect_stdout(io.StringIO()):
            worker.RenderJob(job).run()
        paused = json.loads((job / "state.json").read_text(encoding="utf-8"))
        assert paused["state"] == "paused"
        assert paused["committed"] == 24
        assert len(paused["units"]) == 3
        assert sum(len(unit.get("subjects", [])) for unit in paused["units"]) == 24
        assert len(backends) == 1
        assert len(ChainTransformAdapter.instances) == 1
        assert len(ChainTransformAdapter.instances[0].calls) >= 24

        checkpoint_bytes = (job / "restyle-last.frame").read_bytes()
        checkpoint_count, packed_size, digest = worker.RESTYLE_CHECKPOINT.unpack(
            checkpoint_bytes[:worker.RESTYLE_CHECKPOINT.size])
        assert checkpoint_count == 24
        checkpoint = worker.RenderJob(job).read_restyle_checkpoint((360, 640, 3), 24)
        assert checkpoint is not None
        assert tuple(int(value) for value in checkpoint[0, 0]) == (213, 11, 91)

        with contextlib.redirect_stdout(io.StringIO()):
            worker.RenderJob(job).run()

    state = json.loads((job / "state.json").read_text(encoding="utf-8"))
    assert state["state"] == "completed"
    assert state["committed"] == 48
    assert state["subject_outcomes"] == {"transformed": 48}
    proof = state["verification"]
    assert proof["transformed_frames"] == 48
    assert proof["unmodified_frames"] == 0
    assert proof["subject_anchors"] == 1
    assert proof["subject_replay_from_frame"] is None
    assert proof["workflow_order"] == ["restyle", "transform"]
    assert proof["restyle"]["prompt"] == "test photorealistic prompt"
    assert proof["restyle"]["backend"] == restyle.BACKEND_WAN_VACE
    assert proof["restyle"]["chunks"] == 6
    assert destination.is_file()

    assert len(backends) == 2
    assert backends[1].cached_notes == []
    assert backends[1].calls[0]["context"] == 8
    assert len(ChainTransformAdapter.instances) == 2
    assert len(ChainTransformAdapter.instances[1].calls) == 24
    last_output = backends[1].last_output
    assert last_output is not None
    last_rgb = np.asarray(last_output)
    assert tuple(int(value) for value in last_rgb[0, 0]) == (91, 11, 213)

    checkpoint_bytes = (job / "restyle-last.frame").read_bytes()
    checkpoint_count, _, _ = worker.RESTYLE_CHECKPOINT.unpack(checkpoint_bytes[:worker.RESTYLE_CHECKPOINT.size])
    assert checkpoint_count == 48
    reader = worker.RenderJob(job)
    cached = [image.copy() for _, _, image in reader.frames(640, 360)]
    assert len(cached) == 48
    assert all(tuple(int(value) for value in frame[0, 0]) == (213, 37, 199) for frame in cached)
    temporary.cleanup()


def write_reference_png(path, value=80):
    from PIL import Image
    path.parent.mkdir(parents=True, exist_ok=True)
    Image.fromarray(np.full((12, 12, 3), value, dtype=np.uint8), "RGB").save(path)


def test_reference_auto_discovery_defaults_and_disable():
    if not SOURCE.is_file():
        raise AssertionError("matched compression fixture is missing: " + str(SOURCE))
    with tempfile.TemporaryDirectory() as temporary:
        root = Path(temporary)
        source = root / "clip alpha.mp4"
        source.write_bytes(SOURCE.read_bytes())
        generic = root / "clip alpha-reference.png"
        first_frame = root / "clip alpha-first-frame.png"
        write_reference_png(generic, 40)
        write_reference_png(first_frame, 90)
        assert restyle.find_first_frame_anchor(source) == first_frame

        plain_source = root / "plain.mp4"
        plain_source.write_bytes(SOURCE.read_bytes())
        user_root = root / "user-state"
        user_default = user_root / "settings" / "restyle-realism-reference.png"
        write_reference_png(user_default, 120)
        empty_state = root / "empty-state"
        empty_state.mkdir()
        assert restyle.user_default_reference(user_root) == user_default
        assert restyle.user_default_reference(empty_state) is None

        queue = root / "jobs"
        with mock.patch.object(restyle, "missing_files", return_value=[]):
            row = invoke_create(create_args(queue, source, root / "automatic.mp4", restyle_no_reference=False))
            request = json.loads((queue / row["id"] / "request.json").read_text(encoding="utf-8"))
            reference = request["restyle"]["reference_image"]
            assert reference is not None
            assert Path(reference["path"]) == first_frame
            assert reference["origin"] == "first-frame-anchor"
            assert reference["sha256"] == worker.sha256(first_frame)
            assert request["restyle"]["generate_anchor"] is False

            row = invoke_create(create_args(queue, source, root / "disabled.mp4", restyle_no_reference=True))
            request = json.loads((queue / row["id"] / "request.json").read_text(encoding="utf-8"))
            assert request["restyle"]["reference_image"] is None
            assert request["restyle"]["generate_anchor"] is False

            with mock.patch.dict(os.environ, {"FLUXFORM_IDENTITY_STATE_ROOT": str(user_root)}):
                row = invoke_create(create_args(queue, plain_source, root / "user-default.mp4",
                                                restyle_no_reference=False))
            request = json.loads((queue / row["id"] / "request.json").read_text(encoding="utf-8"))
            assert request["restyle"]["reference_image"]["origin"] == "user-default"
            assert Path(request["restyle"]["reference_image"]["path"]) == user_default
            assert request["restyle"]["generate_anchor"] is False

            with mock.patch.dict(os.environ, {"FLUXFORM_IDENTITY_STATE_ROOT": str(empty_state)}):
                row = invoke_create(create_args(queue, plain_source, root / "generate.mp4",
                                                restyle_no_reference=False))
            request = json.loads((queue / row["id"] / "request.json").read_text(encoding="utf-8"))
            assert request["restyle"]["reference_image"] is None
            assert request["restyle"]["generate_anchor"] is True


class GeneratingFakeBackend(FakeBackend):
    instances = []

    def __init__(self):
        super().__init__()
        self.generate_calls = 0
        self.reference_images = []
        GeneratingFakeBackend.instances.append(self)

    def generate_first_frame_anchor(self, frames, progress):
        from PIL import Image
        self.generate_calls += 1
        assert 1 <= len(frames) <= 9
        return Image.fromarray(np.full((360, 640, 3), 128, dtype=np.uint8), "RGB")

    def set_reference_image(self, image):
        self.reference_images.append(image.copy())


def test_generated_anchor_runtime_and_resume():
    if not SOURCE.is_file():
        raise AssertionError("matched compression fixture is missing: " + str(SOURCE))
    temporary = tempfile.TemporaryDirectory()
    root = Path(temporary.name)
    source = root / "gen clip.mp4"
    source.write_bytes(SOURCE.read_bytes())
    empty_state = root / "empty-state"
    empty_state.mkdir()
    queue = root / "jobs"
    destination = root / "generated.mp4"
    real_default = restyle.default_config

    def small_chunks():
        config = real_default()
        config["chunking"] = {"target_frames": 9, "context_frames": 8, "max_frames": 17}
        return config

    def backend_factory(*args, **kwargs):
        return GeneratingFakeBackend()

    GeneratingFakeBackend.instances = []
    with mock.patch.dict(os.environ, {"FLUXFORM_IDENTITY_STATE_ROOT": str(empty_state)}), \
         mock.patch.object(restyle, "missing_files", return_value=[]), \
         mock.patch.object(restyle, "default_config", side_effect=small_chunks), \
         mock.patch.object(restyle, "create_backend", side_effect=backend_factory):
        row = invoke_create(create_args(queue, source, destination, restyle_no_reference=False))
        job = queue / row["id"]
        request = json.loads((job / "request.json").read_text(encoding="utf-8"))
        assert request["restyle"]["generate_anchor"] is True
        assert request["restyle"]["reference_image"] is None

        original_commit = worker.RenderJob.commit
        commits = {"count": 0}

        def pausing_commit(self, frames, subjects=None):
            original_commit(self, frames, subjects)
            commits["count"] += 1
            if commits["count"] == 2:
                worker.write_json(self.job / "signal.json", {"attempt": self.attempt, "op": "pause"})

        with mock.patch.object(worker.RenderJob, "commit", pausing_commit), \
             contextlib.redirect_stdout(io.StringIO()):
            worker.RenderJob(job).run()
        paused = json.loads((job / "state.json").read_text(encoding="utf-8"))
        assert paused["state"] == "paused"
        assert len(GeneratingFakeBackend.instances) == 1
        first = GeneratingFakeBackend.instances[0]
        assert first.generate_calls == 1
        assert len(first.reference_images) == 1
        assert tuple(int(value) for value in np.asarray(first.reference_images[0])[0, 0]) == (128, 128, 128)

        with contextlib.redirect_stdout(io.StringIO()):
            worker.RenderJob(job).run()

    assert len(GeneratingFakeBackend.instances) == 2
    resumed = GeneratingFakeBackend.instances[1]
    assert resumed.generate_calls == 0
    assert len(resumed.reference_images) == 1
    state = json.loads((job / "state.json").read_text(encoding="utf-8"))
    assert state["state"] == "completed"
    anchor_png = job / "restyle-anchor.png"
    assert anchor_png.is_file() and anchor_png.stat().st_size > 0
    meta = json.loads((job / "restyle-anchor.json").read_text(encoding="utf-8"))
    assert meta["origin"] == "generated"
    sidecar = root / "gen clip-first-frame.png"
    assert sidecar.is_file()
    from PIL import Image
    with Image.open(sidecar) as image:
        assert tuple(int(value) for value in np.asarray(image)[0, 0]) == (128, 128, 128)
    proof = state["verification"]["restyle"]
    assert proof["generate_anchor"] is True
    assert proof["auto_anchor"]["origin"] == "generated"
    assert proof["auto_anchor"]["sha256"] == worker.sha256(anchor_png)
    temporary.cleanup()


class FailingAnchorBackend(FakeBackend):
    def __init__(self):
        super().__init__()
        self.generate_calls = 0
        self.reference_images = []

    def generate_first_frame_anchor(self, frames, progress):
        self.generate_calls += 1
        raise restyle.RestyleError("simulated anchor generation failure")

    def set_reference_image(self, image):
        self.reference_images.append(image.copy())


def test_generated_anchor_failure_falls_back():
    if not SOURCE.is_file():
        raise AssertionError("matched compression fixture is missing: " + str(SOURCE))
    temporary = tempfile.TemporaryDirectory()
    root = Path(temporary.name)
    source = root / "fallback clip.mp4"
    source.write_bytes(SOURCE.read_bytes())
    user_root = root / "user-state"
    user_default = user_root / "settings" / "restyle-realism-reference.png"
    write_reference_png(user_default, 120)
    queue = root / "jobs"
    destination = root / "fallback.mp4"
    backends = []

    def backend_factory(*args, **kwargs):
        backend = FailingAnchorBackend()
        backends.append(backend)
        return backend

    real_default = restyle.default_config

    def small_chunks():
        config = real_default()
        config["chunking"] = {"target_frames": 9, "context_frames": 8, "max_frames": 17}
        return config

    with mock.patch.dict(os.environ, {"FLUXFORM_IDENTITY_STATE_ROOT": str(user_root)}), \
         mock.patch.object(restyle, "missing_files", return_value=[]), \
         mock.patch.object(restyle, "default_config", side_effect=small_chunks), \
         mock.patch.object(restyle, "create_backend", side_effect=backend_factory):
        # A user default at creation time wins over generation, so remove it for creation
        # and restore it before the run to exercise the runtime fallback ordering.
        user_default.rename(user_root / "settings" / "hidden.png")
        row = invoke_create(create_args(queue, source, destination, restyle_no_reference=False))
        (user_root / "settings" / "hidden.png").rename(user_default)
        job = queue / row["id"]
        request = json.loads((job / "request.json").read_text(encoding="utf-8"))
        assert request["restyle"]["generate_anchor"] is True
        with contextlib.redirect_stdout(io.StringIO()):
            worker.RenderJob(job).run()

    state = json.loads((job / "state.json").read_text(encoding="utf-8"))
    assert state["state"] == "completed"
    assert len(backends) == 1
    assert backends[0].generate_calls == 1
    assert len(backends[0].reference_images) == 1
    assert tuple(int(value) for value in np.asarray(backends[0].reference_images[0])[0, 0]) == (120, 120, 120)
    meta = json.loads((job / "restyle-anchor.json").read_text(encoding="utf-8"))
    assert meta["origin"] == "user-default-fallback"
    assert state["verification"]["restyle"]["auto_anchor"]["origin"] == "user-default-fallback"
    log_rows = [json.loads(line) for line in (job / "restyle-log.jsonl").read_text(encoding="utf-8").splitlines()]
    assert any(row["event"] == "anchor_generation_failed" for row in log_rows)
    assert any(row["event"] == "anchor_fallback" for row in log_rows)
    temporary.cleanup()


def test_local_reference_and_temporal_anchor_are_independent():
    backend = object.__new__(restyle.WanVACEBackend)
    backend.config = restyle.normalize_config()
    backend.reference = object()
    backend.last_output = object()
    assert backend.conditioning_references() == [backend.reference, backend.last_output]
    backend.config["temporal_reference"] = False
    assert backend.conditioning_references() == [backend.reference]
    backend.reference = None
    backend.config["temporal_reference"] = True
    assert backend.conditioning_references() == [backend.last_output]


def test_cloud_generated_first_frame_anchor_progression():
    config = restyle.normalize_config({
        "backend": restyle.BACKEND_FAL_LTX,
        "restore_first": False,
        "cloud_upload_consent": True,
        "cloud_cost_acknowledged": True,
        "chunking": {"target_frames": 2, "context_frames": 1, "max_frames": 5},
    })
    with tempfile.TemporaryDirectory() as temporary:
        job = Path(temporary)
        configured = job / "configured.png"
        write_reference_png(configured, 70)
        config["reference_image"] = {"path": str(configured), "sha256": "fixture", "bytes": configured.stat().st_size}
        backend = restyle.FalRenderToRealBackend(config, "refine-dev/1", 4, 4, mock.Mock(), job)
        backend._fps = 24
        backend.client = object()
        encoded_batches = []
        decoded_batches = []
        uploaded = []
        payloads = []

        def encode(path, frames, fps):
            encoded_batches.append([frame.copy() for frame in frames])
            Path(path).write_bytes(b"encoded-input")

        def invert(frame):
            result = frame.copy()
            result[:, :, 0] = 255 - result[:, :, 0]
            return result

        def decode(path):
            batch = encoded_batches[len(decoded_batches)]
            decoded_batches.append(batch)
            return [invert(frame) for frame in batch]

        def upload(path):
            path = Path(path)
            uploaded.append((path.suffix.lower(), path.read_bytes(), path.name))
            return "upload-" + str(len(uploaded))

        def run(endpoint, payload, progress, stage):
            payloads.append(dict(payload))
            return {"video": {"url": "https://example.invalid/output.mp4"}}

        class Response:
            def __enter__(self):
                return self
            def __exit__(self, *_):
                return False
            def read(self):
                return b"encoded-output"

        def frame(value):
            return np.full((4, 4, 3), value, dtype=np.uint8)

        with mock.patch.object(backend, "upload_file", side_effect=upload), \
             mock.patch.object(backend, "run_endpoint", side_effect=run), \
             mock.patch.object(restyle, "encode_chunk_video", side_effect=encode), \
             mock.patch.object(restyle, "decode_video_frames", side_effect=decode), \
             mock.patch.object(restyle.urllib.request, "urlopen", return_value=Response()):
            first_output = backend.render_sequence([], [frame(10), frame(20)], 0, lambda info: None)
            second_output = backend.render_sequence([frame(30)], [frame(40), frame(50)], 2, lambda info: None)

        assert len(first_output) == len(second_output) == 2
        assert len(payloads) == 2
        assert payloads[0]["image_url"] == "upload-2"
        assert payloads[1]["image_url"] == "upload-4"
        assert uploaded[1][0] == ".png" and uploaded[1][2] == "configured.png"
        assert uploaded[3][0] == ".png" and uploaded[3][2] == "first-frame-anchor.png"

        from PIL import Image
        actual_anchor = np.asarray(Image.open(io.BytesIO(uploaded[3][1])).convert("RGB"))
        expected_anchor = first_output[1][:, :, ::-1]
        assert np.array_equal(actual_anchor, expected_anchor)

        backend.generated_anchors = {}
        for index, image in enumerate(first_output):
            backend.note_cached_output(index, image)
        anchor_index, cached_anchor, mode = backend.first_frame_anchor(2, 1)
        assert anchor_index == 1 and mode == "generated"
        assert np.array_equal(cached_anchor, first_output[1])


def main():
    tests = [test_config_payload_and_quality_routing, test_cloud_restore_precedes_restyle,
             test_local_restore_precedes_control_extraction, test_restyle_checkpoint_payload_and_media,
             test_restyle_transform_chain_order_checkpoint_and_resume,
             test_reference_auto_discovery_defaults_and_disable,
             test_generated_anchor_runtime_and_resume,
             test_generated_anchor_failure_falls_back,
             test_local_reference_and_temporal_anchor_are_independent,
             test_cloud_generated_first_frame_anchor_progression]
    for test in tests:
        test()
        print("passed", test.__name__)
    print(json.dumps({"status": "passed", "tests": len(tests)}))


if __name__ == "__main__":
    main()
