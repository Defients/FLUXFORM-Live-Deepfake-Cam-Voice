"""Windows CHRONOTRIX media, recovery and publication regression."""

import argparse
import hashlib
import json
import os
from pathlib import Path
import subprocess
import sys
import uuid

import numpy as np


ROOT = Path(__file__).resolve().parents[1]


def digest(path):
    with path.open("rb") as source:
        return hashlib.file_digest(source, "sha256").hexdigest()


def main():
    parser = argparse.ArgumentParser(description=__doc__)
    parser.add_argument("--output", type=Path, required=True)
    parser.add_argument("--ffmpeg", default="ffmpeg")
    parser.add_argument("--long", action="store_true", help="exercise a 601-second flash/beep export")
    args = parser.parse_args()
    args.output.mkdir(parents=True, exist_ok=True)
    root = (args.output / ("media-" + uuid.uuid4().hex[:8])).resolve()
    root.mkdir()
    jobs = root / "jobs"
    worker = [sys.executable, "-B", str(ROOT / "chronotrix/worker.py")]
    report = {"cases": {}, "fixture_directory": str(root)}

    def command(*words, success=True):
        result = subprocess.run(worker + list(map(str, words)), capture_output=True, text=True, timeout=90)
        assert (result.returncode == 0) == success, (result.stdout.splitlines()[-3:], result.stderr[-1800:])
        lines = [json.loads(line) for line in result.stdout.splitlines()]
        assert all(line["protocol"] == 1 for line in lines)
        return lines[-1]

    def ffmpeg(*words):
        return subprocess.check_output([args.ffmpeg, "-nostdin", "-hide_banner", "-loglevel", "error",
                                        *map(str, words)], timeout=90)

    source = root / "source éclair.mp4"
    ffmpeg("-f", "lavfi", "-i", "testsrc2=size=1920x1080:rate=24:duration=2", "-f", "lavfi", "-i",
           "sine=frequency=880:sample_rate=48000:duration=2", "-f", "lavfi", "-i",
           "sine=frequency=330:sample_rate=48000:duration=2", "-map", "0:v", "-map", "1:a", "-map", "2:a",
           "-vf", "select=not(eq(mod(n\\,7)\\,3))", "-fps_mode", "vfr", "-c:v", "libx264", "-preset",
           "ultrafast", "-pix_fmt", "yuv420p", "-colorspace", "bt709", "-color_primaries", "bt709",
           "-color_trc", "bt709", "-c:a", "aac", "-metadata:s:a:1", "language=spa",
           "-disposition:a:0", "0", "-disposition:a:1", "default", source)
    silent = root / "silent cfr.mp4"
    ffmpeg("-f", "lavfi", "-i", "testsrc2=size=320x180:rate=25:duration=1", "-c:v", "libx264",
           "-pix_fmt", "yuv420p", silent)
    original = digest(source)
    probe = command("probe", source)
    assert [stream["index"] for stream in probe["streams"]] == [0, 1, 2]
    assert not probe["streams"][1]["default"] and probe["streams"][2]["default"]

    def create(out, clip=source, use_audio=True, workflow="restore", quality="refine-dev/1"):
        audio = ["--audio", "2"] if use_audio else []
        row = command("create", jobs, clip, out, "--video", "0", "--workflow", workflow, "--quality", quality, *audio)
        return jobs / row["id"]

    resumed_out = root / "resumed.mp4"
    resumed = create(resumed_out)
    with subprocess.Popen(worker + ["run", str(resumed)], stdout=subprocess.PIPE,
                          stderr=subprocess.DEVNULL, text=True) as child:
        try:
            for line in child.stdout:
                progress = json.loads(line)
                if progress.get("committed", 0) >= 8:
                    child.kill()
                    break
        finally:
            child.wait(timeout=10)
    interruption = command("status", resumed)
    assert interruption["state"] == "interrupted" and interruption["committed"] >= 8, interruption
    first_digest = digest(resumed / "unit-00000.frames")
    result = command("run", resumed)
    assert result["state"] == "completed" and result["verification"]["verified_frames"] == 41, result
    assert digest(resumed / "unit-00000.frames") == first_digest
    report["cases"]["worker_termination_and_resume"] = {"retained_frames": interruption["committed"],
                                                            **result["verification"]}

    complete_out = root / "uninterrupted.mp4"
    assert command("run", create(complete_out))["state"] == "completed"
    ffmpeg_args = ["-map", "0:v", "-map", "0:a", "-f", "framemd5", "-"]
    assert ffmpeg("-i", complete_out, *ffmpeg_args) == ffmpeg("-i", resumed_out, *ffmpeg_args)
    assert ffmpeg("-i", source, "-map", "0:a:1", "-f", "framemd5", "-") == ffmpeg(
        "-i", resumed_out, "-map", "0:a:0", "-f", "framemd5", "-")
    assert digest(source) == original
    report["cases"]["decoded_video_and_pcm"] = "identical resumed/uninterrupted and source/export PCM"

    direct_alias = command("create", jobs, source, source, "--video", "0", success=False)
    assert "points to the source" in direct_alias["detail"]
    alias = root / "hardlink.mp4"
    try:
        os.link(source, alias)
    except OSError as error:
        report["cases"]["hard_link_fixture"] = "blocked by filesystem access (%s)" % error.errno
    else:
        hardlink = command("create", jobs, source, alias, "--video", "0", success=False)
        assert "points to the source" in hardlink["detail"] and digest(alias) == original
        report["cases"]["hard_link_fixture"] = "refused"
    report["cases"]["direct_source_alias"] = "refused"

    silent_out = root / "silent export.mp4"
    assert command("run", create(silent_out, silent, False, "bypass"))["verification"]["verified_frames"] == 25
    assert len(command("probe", silent_out)["streams"]) == 1
    report["cases"]["silent_cfr"] = "25 verified frames with no audio stream"

    collision_out = root / "occupied.mp4"
    collision = create(collision_out, silent, False)
    collision_out.write_bytes(silent.read_bytes())
    existing = digest(collision_out)
    assert command("run", collision, success=False)["event"] == "error"
    assert digest(collision_out) == existing
    report["cases"]["destination_collision"] = "existing valid video preserved"

    canceled = create(root / "cancel.mp4", silent, False)
    assert command("cancel", canceled)["state"] == "canceled"
    assert command("run", canceled)["state"] == "canceled"
    assert not (root / "cancel.mp4").exists()
    report["cases"]["queued_cancel"] = "terminal, no output"

    reserved_out = root / "reserved.mp4"
    reserved = create(reserved_out, silent, False, "bypass")
    duplicate = command("create", jobs, silent, reserved_out, "--video", "0", success=False)
    assert "queue entry" in duplicate["detail"] and not reserved_out.exists(), duplicate
    assert command("cancel", reserved)["state"] == "canceled"
    assert command("run", create(reserved_out, silent, False, "bypass"))["state"] == "completed"
    report["cases"]["queue_destination_reservation"] = "pending duplicate refused, canceled reservation reusable"

    master_out = root / "max quality.mp4"
    master = create(master_out, silent, False, "bypass", "max-quality/1")
    proof = command("run", master)["verification"]
    assert proof["quality_profile"] == "max-quality/1" and proof["verified_frames"] == 25
    def luma(clip):
        raw = ffmpeg("-i", clip, "-map", "0:v", "-pix_fmt", "yuv420p", "-f", "rawvideo", "-")
        return np.frombuffer(raw, dtype=np.uint8).reshape(25, -1)[:, :320 * 180].astype(np.float32)
    reference = luma(silent)
    standard_error = np.mean((reference - luma(silent_out)) ** 2)
    max_error = np.mean((reference - luma(master_out)) ** 2)
    assert max_error < standard_error, (standard_error, max_error)
    report["cases"]["max_quality_encode"] = {"standard_luma_mse": float(standard_error),
                                             "max_luma_mse": float(max_error), "frames": 25}

    ack_out = root / "acknowledgement.mp4"
    ack = create(ack_out, silent, False, "bypass")
    kill_at_ack = (
        "import os,sys;sys.path.insert(0,sys.argv.pop(1));from worker import RenderJob,cli;"
        "original=RenderJob.save;"
        "RenderJob.save=lambda self,phase=None,**fields: os._exit(91) if phase=='completed' "
        "else original(self,phase,**fields);sys.exit(cli())"
    )
    fault = subprocess.run([sys.executable, "-B", "-c", kill_at_ack, str(ROOT / "chronotrix"), "run", str(ack)],
                           capture_output=True, text=True, timeout=40)
    assert fault.returncode == 91 and ack_out.is_file(), (fault.stdout, fault.stderr)
    published = digest(ack_out)
    assert command("status", ack)["state"] == "interrupted"
    assert command("run", ack)["state"] == "completed" and digest(ack_out) == published
    assert command("preview", ack, 12)["time_seconds"] == 0.48
    assert command("cleanup", ack)["cache_cleared"] and not (ack / "unit-00000.frames").exists()
    assert command("preview", ack, 12)["frame"] == 12 and digest(ack_out) == published
    report["cases"]["publication_ack_recovery"] = "worker killed after rename, existing digest verified on restart"
    report["cases"]["preview_and_cleanup"] = "matched frame at 0.480 s before and after cache cleanup"

    retry_out = root / "state write denied.mp4"
    retry = create(retry_out, silent, False, "bypass")
    fail_ack = (
        "import sys;sys.path.insert(0,sys.argv.pop(1));import worker\n"
        "write=worker.write_json\n"
        "def reject_completion(path,value):\n"
        "    if path.name=='state.json' and value.get('state')=='completed':\n"
        "        raise PermissionError('injected acknowledgement write denial')\n"
        "    write(path,value)\n"
        "worker.write_json=reject_completion;sys.exit(worker.cli())"
    )
    fault = subprocess.run([sys.executable, "-B", "-c", fail_ack, str(ROOT / "chronotrix"), "run", str(retry)],
                           capture_output=True, text=True, timeout=40)
    assert fault.returncode == 2 and retry_out.is_file(), (fault.stdout.splitlines()[-3:], fault.stderr)
    published = digest(retry_out)
    saved = json.loads((retry / "state.json").read_text(encoding="utf-8"))
    assert saved["state"] == "failed" and saved["publication"]["sha256"] == published
    assert command("run", retry)["state"] == "completed" and digest(retry_out) == published
    report["cases"]["publication_ack_write_denial"] = "intent retained after write denial, existing digest verified on restart"

    unit_out = root / "checkpoint write denied.mp4"
    unit_retry = create(unit_out, silent, False, "bypass")
    fail_unit = fail_ack.replace("value.get('state')=='completed'", "value.get('state')=='running' and value['committed']==16")
    fault = subprocess.run([sys.executable, "-B", "-c", fail_unit, str(ROOT / "chronotrix"), "run", str(unit_retry)],
                           capture_output=True, text=True, timeout=40)
    assert fault.returncode == 2 and not unit_out.exists(), (fault.stdout.splitlines()[-3:], fault.stderr)
    progress = command("status", unit_retry)
    assert (progress["state"], progress["committed"], progress["units"]) == ("failed", 8, 1), progress
    assert command("run", unit_retry)["verification"]["verified_frames"] == 25
    report["cases"]["checkpoint_state_write_denial"] = "prior unit retained, unpublished unit replaced on resume"

    pause_out = root / "paused then resumed.mp4"
    paused = create(pause_out)
    with subprocess.Popen(worker + ["run", str(paused)], stdout=subprocess.PIPE,
                          stderr=subprocess.DEVNULL, text=True) as child:
        try:
            for line in child.stdout:
                progress = json.loads(line)
                if progress.get("committed", 0) >= 8:
                    assert command("run", paused, success=False)["event"] == "error"
                    command("pause", paused)
                    break
            child.communicate(timeout=15)
        finally:
            if child.poll() is None:
                child.kill()
                child.wait(timeout=10)
    paused_status = command("status", paused)
    assert paused_status["state"] == "paused" and paused_status["committed"] >= 8, paused_status
    assert command("run", paused)["state"] == "completed"
    assert ffmpeg("-i", complete_out, *ffmpeg_args) == ffmpeg("-i", pause_out, *ffmpeg_args)
    report["cases"]["active_pause_and_lease"] = {"retained_frames": paused_status["committed"],
                                                    "second_writer_refused": True,
                                                    "decoded_equivalence": True}

    if args.long:
        import av

        long_clip = root / "601-second flash-beep.mp4"
        long_out = root / "long export.mp4"
        ffmpeg("-f", "lavfi", "-i", "color=black:size=320x180:rate=2:duration=601", "-itsoffset", "0.012",
               "-f", "lavfi", "-i", "aevalsrc=if(between(t\\,1\\,1.02)+between(t\\,600\\,600.02)\\,0.6*sin(2*PI*1000*t)\\,0):s=48000:d=600.5",
               "-vf", "drawbox=color=white:t=fill:enable=eq(n\\,2)+eq(n\\,1200)", "-c:v", "libx264",
               "-pix_fmt", "yuv420p", "-c:a", "aac", long_clip)
        long_row = command("create", jobs, long_clip, long_out, "--video", 0, "--audio", 1, "--workflow", "bypass")
        result = command("run", jobs / long_row["id"])
        assert result["verification"]["verified_frames"] == 1202, result

        def events(path):
            with av.open(str(path)) as clip:
                flashes = [float(frame.pts * frame.time_base) for frame in clip.decode(video=0)
                           if frame.to_ndarray(format="gray").mean() > 200]
            hits = []
            with av.open(str(path)) as clip:
                for frame in clip.decode(audio=0):
                    start = float(frame.pts * frame.time_base)
                    if not any(abs(start - second) < .14 for second in (1, 600)):
                        continue
                    peak = np.flatnonzero(np.abs(frame.to_ndarray().ravel()) > .18)
                    if len(peak) and (not hits or start - hits[-1] > 1):
                        hits.append(start + peak[0] / frame.sample_rate)
            assert len(flashes) == len(hits) == 2, (flashes, hits)
            return [round((audio - video) * 1000, 4) for audio, video in zip(hits, flashes)]

        source_offsets, output_offsets = events(long_clip), events(long_out)
        assert source_offsets == output_offsets and all(abs(value) < 40 for value in output_offsets)
        assert abs(output_offsets[1] - output_offsets[0]) < 40
        report["cases"]["long_av_sync"] = {"source_ms": source_offsets, "export_ms": output_offsets, "seconds": 601}

    report["status"] = "passed"
    (args.output / "media-regression.json").write_text(json.dumps(report, indent=2), encoding="utf-8")
    print(json.dumps(report, indent=2))


if __name__ == "__main__":
    main()
