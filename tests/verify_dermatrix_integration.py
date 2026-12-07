"""End-to-end DERMATRIX command-path proof using generated camera replay.

Unlike the deterministic renderer tests, this harness runs the real HEARTLINK
pipeline and feeds authenticated registry commands through Commands.read(),
Commands.parse(), soft-command queueing, drain() and Bridge.apply_command().
"""
import argparse
import contextlib
import json
import os
from pathlib import Path
import sys
import tempfile
import threading
import time
from types import SimpleNamespace

import cv2
import numpy as np

ROOT = Path(__file__).resolve().parents[1]
sys.path.insert(0, str(ROOT / "engine"))
sys.path.insert(0, str(ROOT / "tests"))

import heartlink
import portal_worker
import registry
from verify_heartlink import replay_factory


class StaticMotion:
    def __init__(self, frame):
        self.source = frame

    def frame(self, _dt):
        return self.source.copy()

    def covered(self, _dt):
        return np.full_like(self.source, self.source[0, 0])


class ScriptedCommands(portal_worker.Commands):
    """Real command parser/queue with a deterministic script replacing stdin."""

    def __init__(self, extended, script):
        super().__init__(extended)
        self.script = list(script)

    def lines(self):
        started = time.perf_counter()
        for at, line in self.script:
            while not self.stop.is_set():
                remaining = at - (time.perf_counter() - started)
                if remaining <= 0.0:
                    break
                time.sleep(min(.02, remaining))
            if self.stop.is_set():
                return
            yield line
        while not self.stop.wait(.05):
            pass


def diff(a, b):
    return float(np.mean(np.abs(a.astype(np.float32) - b.astype(np.float32))))


def main():
    parser = argparse.ArgumentParser()
    parser.add_argument("--source", type=Path, required=True)
    parser.add_argument("--rc3", type=Path, required=True)
    parser.add_argument("--avatar", type=Path, required=True)
    parser.add_argument("--target", type=Path, required=True)
    opt = parser.parse_args()

    outdir = ROOT / "tests" / "generated"
    outdir.mkdir(exist_ok=True)
    photo = cv2.imdecode(np.fromfile(opt.target, dtype=np.uint8), cv2.IMREAD_COLOR)
    assert photo is not None, opt.target
    target = np.full((720, 1280, 3), 110, np.uint8)
    target[40:680, 320:960] = cv2.resize(photo, (640, 640))
    # Draw on both cheeks in scene space so exactly one aligns with the output
    # click regardless of CAMTRIX's horizontal mirror. Manual-mode DERMATRIX
    # does not automatically detect or remove the other spot.
    for x in (560, 719):
        cv2.circle(target, (x, 405), 7, (20, 20, 80), -1, cv2.LINE_AA)

    click_x = 560 / 1279.0
    click_y = 405 / 719.0

    def command(revision, geometry=None, action=None):
        body = {"revision": revision, "kind": "soft", "geometry": geometry or {}}
        if action is not None:
            body["blemish_action"] = action
        return json.dumps(body, separators=(",", ":"))

    script = [
        (.7, command(1, {
            "cosmetrix_enabled": True,
            "cosmetrix_identity_swap": True,
            "complexion_blemish_enabled": True,
            "complexion_blemish_mode": "manual",
            "complexion_blemish_strength": 80,
            "complexion_blemish_sensitivity": 65,
            "complexion_blemish_texture": 90,
            "complexion_blemish_brush_size": 100,
        })),
        (3.0, command(2, action={"op": "add", "x": click_x, "y": click_y})),
        (7.0, command(3, action={"op": "remove_nearest", "x": click_x, "y": click_y})),
        (9.0, command(4, action={"op": "add", "x": click_x, "y": click_y})),
        (12.0, command(5, action={"op": "clear_manual"})),
        (15.0, json.dumps({"stop": True})),
    ]

    commands = ScriptedCommands(tuple(registry.ensure_loaded()), script)
    opts = SimpleNamespace(mode="replace", source=opt.source.resolve(), rc3=opt.rc3.resolve(),
                           avatar=opt.avatar.resolve(), device="cam-" + "0" * 24, backend="auto",
                           width=1280, height=720, fps=60, gpen=70)
    frames = {}
    frame_counts = {}
    metrics = []
    acks = []
    states = []

    def send(kind, rev, payload):
        assert kind == 1 and len(payload) > 16, (kind, len(payload))
        frame = cv2.imdecode(np.frombuffer(payload[16:], dtype=np.uint8), cv2.IMREAD_COLOR)
        assert frame is not None
        frames[rev] = frame
        frame_counts[rev] = frame_counts.get(rev, 0) + 1

    def event(kind, revision, payload):
        if kind == 2:
            states.append(str(payload.get("state")))
        elif kind == 4:
            metrics.append(payload)
        elif kind == 8:
            acks.append(payload)

    # Bridge deliberately resolves the production store as cwd/settings. Run
    # the worker from an isolated machine-local home so the proof exercises
    # that path without touching the developer's real settings directory.
    home = Path(tempfile.mkdtemp(prefix="derma-e2e-home-", dir=outdir))
    store = home / "settings" / "blemish-targets.json"
    snapshots = []
    watcher_stop = threading.Event()

    def watch_store():
        while not watcher_stop.is_set():
            try:
                if store.is_file() and '"radius_norm"' in store.read_text(encoding="utf-8"):
                    snapshots.append(store.read_text(encoding="utf-8"))
                    return
            except (OSError, UnicodeDecodeError):
                pass
            watcher_stop.wait(.1)

    watcher = threading.Thread(target=watch_store, daemon=True)
    timeout = threading.Timer(40.0, commands.stop.set)
    old_cwd = Path.cwd()
    try:
        os.chdir(home)
        watcher.start()
        timeout.start()
        motion = StaticMotion(target)
        with contextlib.redirect_stdout(sys.stderr):
            heartlink.run(opts, commands, portal_worker.CONTROLS, send, event,
                          replay_factory(target, None, None, None, 25.0, motion=motion))
    finally:
        timeout.cancel()
        watcher_stop.set()
        watcher.join(timeout=2.0)
        os.chdir(old_cwd)

    for rev in range(1, 6):
        assert any(row.get("requested_revision") == rev and row.get("status") == "applied"
                   for row in acks), (rev, acks)
        assert frame_counts.get(rev, 0) > 0, (rev, frame_counts)

    roi = (slice(393, 418), slice(548, 573))
    baseline = frames[1][roi]
    added = diff(frames[2][roi], baseline)
    removed = diff(frames[3][roi], baseline)
    readded = diff(frames[4][roi], baseline)
    cleared = diff(frames[5][roi], baseline)
    assert added > 1.5, added
    assert readded > 1.5, readded
    assert removed < added * .55, (removed, added)
    assert cleared < readded * .55, (cleared, readded)

    processed = [row for row in metrics if row.get("processed", 0) > 0]
    assert processed, "no telemetry rows"
    max_manual = max(int(row.get("dermatrix_manual_targets") or 0) for row in processed)
    max_healed = max(int(row.get("dermatrix_healed") or 0) for row in processed)
    last = processed[-1]
    assert max_manual == 1, max_manual
    assert max_healed >= 1, max_healed
    assert last.get("dermatrix_active") is True, last
    assert last.get("dermatrix_mode") == "manual", last.get("dermatrix_mode")
    assert int(last.get("dermatrix_manual_targets") or 0) == 0, last
    assert "clear" in str(last.get("dermatrix_last_action")), last.get("dermatrix_last_action")
    assert last.get("dermatrix_error") is None, last.get("dermatrix_error")
    assert snapshots, "manual target was never persisted to the production settings path"
    assert '"radius_norm"' in snapshots[0]
    assert store.is_file(), store
    assert json.loads(store.read_text(encoding="utf-8")) == []

    (outdir / "derma-integration-targets-snapshot.json").write_text(snapshots[0], encoding="utf-8")
    cv2.imwrite(str(outdir / "derma-integration-before.png"), frames[1])
    cv2.imwrite(str(outdir / "derma-integration-added.png"), frames[2])
    cv2.imwrite(str(outdir / "derma-integration-cleared.png"), frames[5])
    result = {
        "frame_counts": frame_counts,
        "acks": [{"requested": row.get("requested_revision"), "status": row.get("status")}
                 for row in acks],
        "roi_delta": {"added": added, "removed": removed, "readded": readded, "cleared": cleared},
        "max_manual_targets": max_manual,
        "max_healed": max_healed,
        "final_metrics": {key: last.get(key) for key in (
            "dermatrix_active", "dermatrix_mode", "dermatrix_manual_targets",
            "dermatrix_auto_targets", "dermatrix_healed", "dermatrix_pixels",
            "dermatrix_ms", "dermatrix_last_action", "dermatrix_error")},
        "persistence_snapshot": True,
        "final_store_empty": True,
        "states": states[-6:],
    }
    print(json.dumps(result))


if __name__ == "__main__":
    main()
