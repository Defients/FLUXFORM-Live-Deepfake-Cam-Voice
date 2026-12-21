"""Windows/CUDA proof for explicit subject anchors, preserved spectators and recovery."""

import argparse
import hashlib
import json
import os
from pathlib import Path
import struct
import subprocess
import sys
import uuid
import zlib

import numpy as np
import av


ROOT = Path(__file__).resolve().parents[1]
WIDTH, HEIGHT = 1280, 720
FRAME_INFO = struct.Struct("<qqI")


def portrait(path):
    with av.open(str(path)) as image:
        return next(image.decode(video=0)).reformat(width=420, height=420, format="bgr24").to_ndarray()


def build_clip(path, ffmpeg, crossing=False):
    participant = portrait(ROOT / "tests/generated/art1.png")
    spectator = portrait(ROOT / "src/Resources/genesis/GENESIS-LYRA.png")
    command = [ffmpeg, "-nostdin", "-hide_banner", "-loglevel", "error", "-f", "rawvideo", "-pix_fmt", "bgr24",
               "-video_size", f"{WIDTH}x{HEIGHT}", "-framerate", "24", "-i", "-", "-vf",
               "scale=out_color_matrix=bt709", "-pix_fmt", "yuv420p", "-c:v", "libx264", "-preset", "ultrafast",
               "-colorspace", "bt709", "-color_primaries", "bt709", "-color_trc", "bt709", str(path)]
    with subprocess.Popen(command, stdin=subprocess.PIPE) as writer:
        for index in range(48 if crossing else 40):
            if crossing:
                image = np.full((HEIGHT, WIDTH, 3), 40, dtype=np.uint8)
                toward = max(0, min(index - 7, 16))
                away = max(0, min(index - 31, 16))
                foreground_x = 750 - 40 * (toward - away)
                image[160:580, 110:530] = participant
                image[160:580, foreground_x:foreground_x + 420] = spectator
                writer.stdin.write(image.tobytes())
                continue
            background = 242 if 16 <= index < 20 else (40 if index < 16 else 68)
            image = np.full((HEIGHT, WIDTH, 3), background, dtype=np.uint8)
            if not 16 <= index < 20:
                dx = index % 10 * 2
                left, right = (participant, spectator) if index < 16 else (spectator, participant)
                image[160:580, 110 + dx:530 + dx] = left
                image[160:580, 750 - dx:1170 - dx] = right
            writer.stdin.write(image.tobytes())
        writer.stdin.close()
        assert writer.wait(timeout=20) == 0


def cache(job):
    state = json.loads((job / "state.json").read_text(encoding="utf-8"))
    for unit, metadata in zip(sorted(job.glob("unit-*.frames")), state["units"]):
        with unit.open("rb") as reader:
            for ordinal in range(len(metadata["timeline"])):
                pts, duration, size = FRAME_INFO.unpack(reader.read(FRAME_INFO.size))
                assert [pts, duration] == metadata["timeline"][ordinal]
                yield np.frombuffer(zlib.decompress(reader.read(size)), dtype=np.uint8).reshape(HEIGHT, WIDTH, 3)
            assert not reader.read(1)


def main():
    parser = argparse.ArgumentParser(description=__doc__)
    parser.add_argument("--identity-exe", required=True, type=Path)
    parser.add_argument("--output", required=True, type=Path)
    parser.add_argument("--ffmpeg", default="ffmpeg")
    args = parser.parse_args()
    output = args.output.resolve()
    output.mkdir(parents=True, exist_ok=True)
    root = output / ("subjects-" + uuid.uuid4().hex[:8])
    root.mkdir()
    queue = root / "jobs"
    identity = root / "test identity.json"
    identity.write_text(json.dumps({"schema_version": 1, "kind": "fluxform-identity",
        "id": "77593bfe-8805-4bd4-8131-ed79e2655e7e", "name": "Authorized synthetic avatar",
        "face": {"avatar_path": str(ROOT / "tests/generated/art0.png"), "source_kind": "image"},
        "appearance": {"values": {"jaw_width": -12, "look_warmth": 8}}}), encoding="utf-8")
    snapshot = root / "identity snapshot.json"
    identity_state = root / "isolated identity state"
    identity_state.mkdir()
    identity_environment = os.environ.copy()
    identity_environment["FLUXFORM_IDENTITY_STATE_ROOT"] = str(identity_state)
    subprocess.run([str(args.identity_exe.resolve()), "--chronotrix-identity", str(identity), str(snapshot)],
                   check=True, timeout=15, env=identity_environment)
    clip = root / "moving subjects.mp4"
    build_clip(clip, args.ffmpeg)
    before = hashlib.sha256(clip.read_bytes()).hexdigest()
    worker = [sys.executable, "-I", "-B", str(ROOT / "chronotrix/worker.py")]

    def call(*args, success=True):
        result = subprocess.run(worker + list(map(str, args)), capture_output=True, text=True, timeout=90)
        assert (result.returncode == 0) == success, (result.stdout, result.stderr)
        return json.loads(result.stdout.splitlines()[-1])

    first = call("source-frame", clip, 0, 1)
    reentry = call("source-frame", clip, 0, 21)
    assert first["time_seconds"] == 0 and abs(reentry["time_seconds"] - 20 / 24) < 1e-8
    assert first["source_modified_ns"] == reentry["source_modified_ns"]

    anchors = ["--subject-anchor", "1", ".25", ".49", "--subject-anchor", "21", ".75", ".49"]
    def enqueue(name, workflow, extra=(), source=None):
        destination = root / (name + ".mp4")
        values = ["create", queue, source or clip, destination, "--video", 0, "--workflow", workflow]
        if workflow == "transform":
            values += ["--identity-snapshot", snapshot, "--visual-root", ROOT]
        result = call(*values, *extra)
        return queue / result["id"]

    reject = call("create", queue, clip, root / "stale.mp4", "--video", 0, "--workflow", "transform",
                  "--subject-anchor", "1", ".25", ".49", "--subject-source-stamp", 1, 1, success=False)
    assert "source changed" in reject["detail"].lower(), reject
    baseline = enqueue("bypass", "bypass")
    assert call("run", baseline)["state"] == "completed"
    uninterrupted = enqueue("uninterrupted", "transform", anchors)
    proof = call("run", uninterrupted)["verification"]
    assert proof["subject_anchors"] == 2 and proof["transformed_frames"] == 36, proof
    assert proof["subject_outcomes"] == {"transformed": 36, "cut": 1, "scanning": 3}, proof

    for index, (source, target) in enumerate(zip(cache(baseline), cache(uninterrupted)), 1):
        if index <= 16:
            assert np.array_equal(source[:, WIDTH // 2:], target[:, WIDTH // 2:]), index
            assert not np.array_equal(source[:, :WIDTH // 2], target[:, :WIDTH // 2]), index
        elif index <= 20:
            assert np.array_equal(source, target), index
        else:
            assert np.array_equal(source[:, :WIDTH // 2], target[:, :WIDTH // 2]), index
            assert not np.array_equal(source[:, WIDTH // 2:], target[:, WIDTH // 2:]), index
    for index, track, outcome in [(0, 1, "transformed"), (16, 1, "cut"), (17, 1, "scanning"), (20, 21, "transformed")]:
        row = call("preview", uninterrupted, index)
        assert (row["subject_track"], row["subject_outcome"]) == (track, outcome), row.keys()

    resumed = enqueue("resumed", "transform", anchors)
    with subprocess.Popen(worker + ["run", str(resumed)], stdout=subprocess.PIPE, text=True,
                          stderr=subprocess.DEVNULL) as process:
        try:
            for line in process.stdout:
                status = json.loads(line)
                if status.get("committed", 0) >= 24:
                    process.kill()
                    break
        finally:
            if process.poll() is None:
                process.kill()
            process.wait(timeout=8)
    checkpoint = call("status", resumed)
    assert checkpoint["state"] == "interrupted" and 24 <= checkpoint["committed"] < 40, checkpoint
    resumed_proof = call("run", resumed)["verification"]
    assert resumed_proof["subject_replay_from_frame"] == 21, resumed_proof
    assert resumed_proof["subject_outcomes"] == proof["subject_outcomes"], resumed_proof
    max_delta = max(int(np.max(np.abs(x.astype(np.int16) - y.astype(np.int16))))
                    for x, y in zip(cache(uninterrupted), cache(resumed)))
    assert max_delta <= 1, max_delta
    assert hashlib.sha256(clip.read_bytes()).hexdigest() == before

    crossing = root / "foreground crossing.mp4"
    build_clip(crossing, args.ffmpeg, crossing=True)
    crossing_source = enqueue("crossing-bypass", "bypass", source=crossing)
    crossing_job = enqueue("crossing", "transform", anchors[:4], source=crossing)
    assert call("run", crossing_source)["state"] == "completed"
    crossing_proof = call("run", crossing_job)["verification"]
    outcomes = crossing_proof["subject_outcomes"]
    events = crossing_proof["subject_events"]
    assert (outcomes.get("ambiguous", 0) + outcomes.get("lost", 0) == 1 and outcomes["transformed"] > 8 and
            outcomes.get("scanning", 0) > 16 and "waiting_for_anchor" not in outcomes), crossing_proof
    # The foreground face leaves after frame 31. Identity search must pick the
    # participant up again by itself, and never before the foreground is clear.
    assert len(events["reacquired"]) == 1 and events["reacquired"][0] > 32, crossing_proof
    reacquired = events["reacquired"][0]
    changed = []
    for number, (original, result) in enumerate(zip(cache(crossing_source), cache(crossing_job)), 1):
        changed.append(not np.array_equal(original, result))
        # Only the participant's face box may ever change.
        assert np.array_equal(original[:, 560:], result[:, 560:]), number
    first_retained = changed.index(False) + 1
    assert 8 <= first_retained - 1 < 24, changed
    assert all(changed[:first_retained - 1]) and not any(changed[first_retained - 1:reacquired - 1]), changed
    assert all(changed[reacquired - 1:]), changed

    report = {"status": "passed", "fixture_directory": str(root), "verification": proof,
              "spectator_raw_pixels_identical": True, "source_sha256": before,
              "stale_preview_refused": True, "retained_on_interruption": checkpoint["committed"],
              "resume_replay_from_frame": resumed_proof["subject_replay_from_frame"], "resume_max_delta_8bit": max_delta,
              "foreground_crossing": {"first_retained_frame": first_retained, "outcomes": outcomes,
                                       "reacquired_frame": reacquired, "events": events,
                                       "raw_frames_identical_until_reacquired": True}}
    (output / "subjects-regression.json").write_text(json.dumps(report, indent=2), encoding="utf-8")
    print(json.dumps(report, indent=2))


if __name__ == "__main__":
    main()
