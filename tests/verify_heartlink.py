"""Run the actual pinned GPU pipeline with generated input in place of a physical camera."""
import argparse
import os
import contextlib
import datetime
import hashlib
import json
from pathlib import Path
import sys
import threading
import time
from types import SimpleNamespace

import cv2
import numpy as np

sys.path.insert(0, str(Path(__file__).resolve().parents[1] / "engine"))
import heartlink
from portal_worker import CONTROLS


def sha256(path):
    digest = hashlib.sha256()
    with open(str(path), "rb") as stream:
        for block in iter(lambda: stream.read(1024 * 1024), b""):
            digest.update(block)
    return digest.hexdigest()


def write_inference_stamp(tree, source, rc3, result, metric_rows):
    """Write build-scoped inference evidence after a fully successful pipeline run.

    The stamp is only honest when the verified engine tree IS the target tree:
    source and rc3 must be the exact portable payload paths inside the tree,
    never development overrides. Refusing otherwise prevents evidence laundering
    across artifacts.
    """
    tree = Path(tree).resolve()
    failures = []
    if not (tree / "FLUXFORM.exe").is_file():
        failures.append("not a portable tree (FLUXFORM.exe missing): " + str(tree))
    expected_source = (tree / "vendor" / "dot" / "src" / "dot").resolve()
    expected_rc3 = (tree / "vendor" / "fluxrefine" / "rc3").resolve()
    if Path(source).resolve() != expected_source:
        failures.append("source " + str(Path(source).resolve()) + " is not the tree payload path " + str(expected_source))
    if Path(rc3).resolve() != expected_rc3:
        failures.append("rc3 " + str(Path(rc3).resolve()) + " is not the tree payload path " + str(expected_rc3))
    build_path = tree / "engine" / "portable-build.json"
    if not build_path.is_file():
        failures.append("engine/portable-build.json missing in " + str(tree))
    # The verifier harness imports engine modules from the workspace, while the
    # pipeline payload comes from the tree. Evidence is build-scoped only when
    # the harness and the payload engine are byte-identical.
    workspace_engine = Path(__file__).resolve().parents[1] / "engine"
    for name in ("heartlink.py", "portal_worker.py", "registry.py", "shm_transport.py"):
        harness = workspace_engine / name
        payload = tree / "engine" / name
        if harness.is_file() and payload.is_file() and sha256(harness) != sha256(payload):
            failures.append("workspace engine/" + name + " differs from the tree payload; stamp would not describe this build")
    if failures:
        raise SystemExit("error: refusing to stamp inference evidence:\n  " + "\n  ".join(failures))
    build = json.loads(build_path.read_text(encoding="utf-8"))
    build_id = build.get("build_id")
    if not build_id:
        raise SystemExit("error: portable-build.json has no build_id in " + str(tree))

    device = None
    torch_version = None
    torch_cuda = None
    try:
        import torch
        torch_version = torch.__version__
        torch_cuda = torch.version.cuda
        if torch.cuda.is_available():
            device = torch.cuda.get_device_name(0)
    except Exception:
        pass
    stages = {}
    for row in reversed(metric_rows):
        config = row.get("effective_config") or {}
        if isinstance(config, dict) and isinstance(config.get("stages"), dict):
            stages = config["stages"]
            break
    processed = [row.get("processed") for row in result["active_tail"] if row.get("processed")]
    mean_fps = sum(processed) / len(processed) if processed else None
    artifact = {"tree": str(tree)}
    for key, rel in (("build_input_manifest_sha256", "engine/build-input-manifest.json"),
                     ("file_manifest_sha256", "engine/file-manifest.json")):
        path = tree / rel
        if path.is_file():
            artifact[key] = sha256(path)
    stamp = {
        "schema_version": 2,
        "build_id": build_id,
        "validated_utc": datetime.datetime.utcnow().replace(microsecond=0).isoformat() + "Z",
        "device": device,
        "gpen_route": stages.get("gpen_route"),
        "verifier": {
            "script": "tests/verify_heartlink.py",
            "sha256": sha256(Path(__file__).resolve()),
            "kind": "full-pipeline-replay",
        },
        "artifact": artifact,
        "evidence": {
            "transmitted": result["transmitted"],
            "revisions": result["revisions"],
            "tested_blackouts": result["tested_blackouts"],
            "metric_rows": result["worker_total"],
            "active_processed_fps": mean_fps,
            "stages": {k: stages.get(k) for k in ("simswap", "gpen_route", "gpen_residency", "composite")},
            "runtime": {"python": sys.version.split()[0], "torch": torch_version, "torch_cuda": torch_cuda},
            "source": str(Path(source).resolve()),
            "rc3": str(Path(rc3).resolve()),
        },
    }
    diagnostics = tree / "diagnostics"
    diagnostics.mkdir(exist_ok=True)
    target = diagnostics / "inference-healthy.json"
    target.write_text(json.dumps(stamp, indent=2), encoding="utf-8")
    print("inference stamp written: " + str(target))

    candidate_path = tree.parent / "candidate.json"
    if candidate_path.is_file():
        try:
            candidate = json.loads(candidate_path.read_text(encoding="utf-8"))
            validation = candidate.setdefault("validation", {})
            validation["inference"] = {
                "status": "passed",
                "stamped_utc": stamp["validated_utc"],
                "verifier": "tests/verify_heartlink.py",
                "kind": "full-pipeline-replay",
                "transmitted": result["transmitted"],
                "revisions": result["revisions"],
                "active_processed_fps": mean_fps,
                "device": device,
            }
            candidate_path.write_text(json.dumps(candidate, indent=2), encoding="utf-8")
            print("candidate validation updated: " + str(candidate_path))
        except (OSError, ValueError) as error:
            print("warning: candidate.json present but not updated: " + str(error), file=sys.stderr)


def replay_factory(target, blank_start, blank_end, disconnect_end, duration,
                   windows=None, motion=None, trigger=None):
    def factory(capture):
        class Replay(capture.Camera):
            def _run(self):
                start = time.perf_counter()
                fps = self.settings.fps
                position = 0
                occluded = np.full_like(target, target[0, 0])
                # windows overrides the single (blank_start, blank_end)
                # occlusion span so plans can schedule repeated tracking loss.
                origin = None if trigger else start
                spans = list(windows) if windows is not None else [(blank_start, blank_end)]
                spans = [span for span in spans if span[0] is not None and span[1] is not None]
                while not self.halt.is_set():
                    dt = time.perf_counter() - start
                    if dt >= duration:
                        with self.condition:
                            self.state, self.latest = "interrupted", None
                            self.condition.notify_all()
                        return
                    self.deadline = time.perf_counter() + 3
                    if origin is None and os.path.isfile(trigger):
                        origin = time.perf_counter()
                    phase = time.perf_counter() - origin if origin is not None else -1
                    if blank_end is not None and disconnect_end is not None and \
                            blank_end <= phase < disconnect_end:
                        with self.condition:
                            self.state, self.latest = "reconnecting", None
                            self.condition.notify_all()
                    else:
                        blocked = any(begin <= phase < end for begin, end in spans)
                        if motion is not None:
                            snap = motion.covered(dt) if blocked else motion.frame(dt)
                        else:
                            snap = occluded if blocked else np.roll(target, position % 9, axis=1)
                        stamp = time.perf_counter()
                        with self.condition:
                            if self.latest is None:
                                self.session += 1
                                self._session_started_at = stamp
                            self.sequence += 1
                            self.state = "streaming"
                            self.metrics.observe(snap, stamp, None, None)
                            self.latest = capture.FramePacket(
                                snap, self.sequence, stamp, "generated", self.session, "replay",
                                "BGR", snap.shape[1], snap.shape[0], None)
                            self.condition.notify_all()
                    position += 1
                    self.halt.wait(max(0, start + position / fps - time.perf_counter()))
        return Replay
    return factory


def install_restoration_fixture_observer():
    """Test-only opt-in crop capture; production heartlink remains unmodified."""
    import os
    if not os.environ.get("FLUXFORM_RESTORATION_FIXTURE_DIR"):
        return
    import restoration_capture
    original_tick = heartlink.Bridge.tick
    fixture_root = os.environ["FLUXFORM_RESTORATION_FIXTURE_DIR"]
    try:
        fixture_max = int(os.environ.get("FLUXFORM_RESTORATION_FIXTURE_MAX", "32"))
    except ValueError:
        fixture_max = 32
    recorder = restoration_capture.RestorationFixtureRecorder(fixture_root, fixture_max)

    def observed_tick(self, neotrix, opt, scope, cap, change_option=None, worker=None):
        recorder.attach(opt)
        return original_tick(self, neotrix, opt, scope, cap, change_option, worker)

    heartlink.Bridge.tick = observed_tick


def main():
    p = argparse.ArgumentParser()
    p.add_argument("--source", type=Path, required=True)
    p.add_argument("--rc3", type=Path, required=True)
    p.add_argument("--avatar", type=Path, required=True)
    p.add_argument("--target", type=Path, required=True)
    p.add_argument("--baseline", action="store_true")
    p.add_argument("--stamp", type=Path, default=None,
                   help="portable tree root to receive build-scoped inference evidence after a fully successful run")
    opt = p.parse_args()
    avatar = opt.avatar.resolve()
    photo = cv2.imdecode(np.fromfile(opt.target, dtype=np.uint8), cv2.IMREAD_COLOR)
    height, width = 720, 1280
    resized = cv2.resize(photo, (640, 640))
    target = np.full((height, width, 3), 110, np.uint8)
    target[40:680, 320:960] = resized
    commands = SimpleNamespace(stop=threading.Event(), current=(1, {}))
    opts = SimpleNamespace(mode="replace", source=opt.source.resolve(), rc3=opt.rc3.resolve(),
                           avatar=avatar, device="cam-" + "0" * 24, backend="auto",
                           width=width, height=height, fps=60, gpen=70,
                           overlap=os.environ.get("FLUXFORM_TEST_OVERLAP", "off"))
    events = []
    frames = [0]
    metric_rows = []
    last_revs = set()
    first = [None]
    run_end = [None]
    timeout = threading.Timer(70, commands.stop.set)
    timeout.start()

    def send(kind, rev, payload):
        assert kind == 1 and len(payload) > 16
        if first[0] is None:
            first[0] = time.perf_counter()
            decoded = cv2.imdecode(np.frombuffer(payload[16:], dtype=np.uint8), cv2.IMREAD_COLOR)
            assert decoded.shape == target.shape
            assert np.mean(np.abs(decoded[180:535, 440:820].astype(np.int16) -
                                  target[180:535, 440:820].astype(np.int16))) > 5
            timer = threading.Timer(1.1, change)
            timer.daemon = True
            timer.start()
        if rev == 2 and not run_end[0]:
            run_end[0] = True
        frames[0] += 1
        last_revs.add(rev)

    def change():
        # current stores engine-scale values, exactly as Commands.read queues
        # them for the non-extended wire ({k: v / 100}).
        commands.current = (2, {"jaw_width": -0.25, "look_warmth": 0.20,
                                "eye_fx_width": 0.25})

    def event(kind, revision, payload):
        if kind == 2:
            events.append(payload["state"])
            if payload["state"].startswith("Models"):
                timer = threading.Timer(17.0, commands.stop.set)
                timer.daemon = True
                timer.start()
                if opt.baseline:
                    change_timer = threading.Timer(2.5, change)
                    change_timer.daemon = True
                    change_timer.start()
        if kind == 4:
            metric_rows.append(payload)

    if opt.baseline:
        def suppress_transport(self, *unused):
            pass
        heartlink.Bridge.offer = suppress_transport
    try:
        with contextlib.redirect_stdout(sys.stderr):
            install_restoration_fixture_observer()
            heartlink.run(opts, commands, CONTROLS, send, event,
                          replay_factory(target, 8.0, 9.3, 10.2, 17.0))
    finally:
        timeout.cancel()
    assert any(s.startswith("Models") for s in events), events
    assert any("Tracking lost" in s for s in events), events
    assert any("Waiting for CAMTRIX" in s for s in events), events
    assert len(metric_rows) >= 7, metric_rows
    if not opt.baseline:
        assert frames[0] > 30 and last_revs == {1, 2}, (frames, last_revs, events)
    # Later active windows exclude graph warm-up and the scheduled blackout.
    active = [m for m in metric_rows[12:16] if m["processed"] > 0]
    assert active, metric_rows
    # FLUX//WITNESS observe-only instrumentation.  These assertions pin the
    # measurement contract — presence, sanity and honest absence — never a
    # publish verdict, because the instrumentation itself never produces one.
    for row in metric_rows:
        for key in ("witness_similarity", "witness_similarity_ema", "witness_samples",
                    "witness_errors", "witness_mean", "witness_cadence",
                    "expr_input_open", "expr_input_open_ema", "expr_output_open",
                    "expr_output_open_ema", "expr_output_samples", "expr_transfer_open",
                    "stab_strain_t_last", "stab_strain_t_ema", "stab_strain_t_max"):
            assert key in row, (key, sorted(row))
    witnessed = [m for m in active if m.get("witness_samples")]
    assert witnessed, "no VERIDRIX samples in active rows: " + json.dumps(
        [{k: m.get(k) for k in ("witness_samples", "witness_errors", "processed")} for m in metric_rows])
    for row in witnessed:
        sim = row["witness_similarity"]
        assert sim is not None and 0.0 < sim <= 1.0, sim
        ema_sim = row["witness_similarity_ema"]
        assert ema_sim is not None and 0.0 < ema_sim <= 1.0, ema_sim
        assert row["witness_cadence"] == 8, row["witness_cadence"]
        # The cadence cost must be measured where samples exist: cost
        # visibility is a first-class requirement of the instrumentation.
        assert row["witness_mean"] is not None and row["witness_mean"] >= 0.0, row["witness_mean"]
    expressed = [m for m in active if m.get("expr_input_samples")]
    assert expressed, "no KINETIC input samples in active rows"
    for row in expressed:
        opening = row["expr_input_open"]
        assert opening is not None and 0.0 <= opening < 1.0, opening
    # Output-mesh amplitudes are honestly absent when the mouth/ocular
    # refinement path never runs (this harness config) and numeric when it
    # does — the pairing is the contract, not either value alone.
    for row in metric_rows:
        if row.get("expr_output_samples"):
            assert row["expr_output_open"] is not None, row["expr_output_open"]
        else:
            assert row["expr_output_open"] is None and row["expr_output_open_ema"] is None, (
                row["expr_output_open"], row["expr_output_open_ema"])
    strained = [m for m in active if m.get("stab_strain_t_ema") is not None]
    assert strained, "no HALO strain evidence in active rows"
    result = {"transmitted": frames[0], "revisions": sorted(last_revs),
              "tested_blackouts": sorted({s for s in events if "lost" in s or "Waiting" in s}),
              "worker_total": len(metric_rows), "active_tail": active,
              "witness": {
                  "samples": witnessed[-1]["witness_samples"],
                  "similarity_ema": witnessed[-1]["witness_similarity_ema"],
                  "mean_ms": witnessed[-1]["witness_mean"],
                  "errors": witnessed[-1]["witness_errors"],
                  "expr_input_open_ema": expressed[-1].get("expr_input_open_ema"),
                  "stab_strain_t_ema": strained[-1]["stab_strain_t_ema"]}}
    print(json.dumps(result))
    if opt.stamp is not None:
        write_inference_stamp(opt.stamp, opt.source, opt.rc3, result, metric_rows)


if __name__ == "__main__":
    main()
