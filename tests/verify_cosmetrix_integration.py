"""Full-pipeline COSMETRIX integration proof using generated camera replay."""
import argparse
import contextlib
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
from verify_heartlink import replay_factory


def main():
    p = argparse.ArgumentParser()
    p.add_argument("--source", type=Path, required=True)
    p.add_argument("--rc3", type=Path, required=True)
    p.add_argument("--avatar", type=Path, required=True)
    p.add_argument("--target", type=Path, required=True)
    p.add_argument("--camera-only", action="store_true")
    opt = p.parse_args()
    photo = cv2.imdecode(np.fromfile(opt.target, dtype=np.uint8), cv2.IMREAD_COLOR)
    target = np.full((720, 1280, 3), 110, np.uint8)
    target[40:680, 320:960] = cv2.resize(photo, (640, 640))
    commands = SimpleNamespace(stop=threading.Event(), current=(1, {}), extended=True)
    opts = SimpleNamespace(mode="replace", source=opt.source.resolve(), rc3=opt.rc3.resolve(),
                           avatar=opt.avatar.resolve(), device="cam-" + "0" * 24, backend="auto",
                           width=1280, height=720, fps=60, gpen=70)
    events=[]; metrics=[]; decoded=[]; revisions=set()
    timeout=threading.Timer(55, commands.stop.set); timeout.start()

    def send(kind, rev, payload):
        assert kind == 1 and len(payload) > 16
        frame = cv2.imdecode(np.frombuffer(payload[16:], dtype=np.uint8), cv2.IMREAD_COLOR)
        decoded.append((rev, frame))
        revisions.add(rev)

    def change():
        values = {
            "cosmetrix_enabled": True,
            "cosmetrix_identity_swap": not opt.camera_only,
            "complexion_foundation_enabled": True,
            "complexion_foundation_intensity": 42,
            "complexion_blush_enabled": True,
            "complexion_blush_intensity": 48,
            "lip_color_enabled": True,
            "lip_color_opacity": 82,
            "lip_color_color": "#B32655",
            "lip_color_saturation": 86,
            "complexion_blemish_enabled": True,
            "complexion_blemish_mode": "manual",
            "complexion_blemish_strength": 75,
            "complexion_blemish_texture": 90,
        }
        commands.current=(2, values)

    def event(kind, revision, payload):
        if kind == 2:
            events.append(payload.get("state"))
            if str(payload.get("state", "")).startswith("Models"):
                threading.Timer(3.0, change).start()
                threading.Timer(15.0, commands.stop.set).start()
        elif kind == 4:
            metrics.append(payload)
        elif kind == 8 and payload.get("status") == "rejected":
            events.append("rejected:" + str(payload.get("error")))

    try:
        with contextlib.redirect_stdout(sys.stderr):
            heartlink.run(opts, commands, CONTROLS, send, event, replay_factory(target, 20.0, None, None, 15.0))
    finally:
        timeout.cancel()
    tail=[row for row in metrics if row.get("processed", 0) > 0]
    assert len(tail) >= 4, "insufficient active telemetry rows"
    last=tail[-1]
    assert not any(str(item).startswith("rejected:") for item in events), events
    assert last.get("cosmetrix_rendered", 0) > 0, last
    assert last.get("cosmetrix_error") is None, last.get("cosmetrix_error")
    assert "lip_color" in (last.get("cosmetrix_effects") or []), last.get("cosmetrix_effects")
    assert "blemish_removal" in (last.get("cosmetrix_effects") or []), last.get("cosmetrix_effects")
    assert last.get("dermatrix_active") is True, last.get("dermatrix_active")
    assert last.get("dermatrix_error") is None, last.get("dermatrix_error")
    config=(last.get("effective_config") or {}).get("values") or {}
    assert config.get("cosmetrix_enabled") is True, config
    before=[f for r,f in decoded if r == 1]
    after=[f for r,f in decoded if r == 2]
    assert before and after, (len(before), len(after), revisions)
    roi=(slice(180,535),slice(440,820))
    delta=float(np.mean(np.abs(after[-1][roi].astype(np.int16)-before[-1][roi].astype(np.int16))))
    assert delta > .05, delta
    outdir = Path(__file__).resolve().parent / "generated"
    suffix = "camera" if opt.camera_only else "swap"
    cv2.imwrite(str(outdir / ("cosmetrix-integration-before-" + suffix + ".png")), before[-1])
    cv2.imwrite(str(outdir / ("cosmetrix-integration-after-" + suffix + ".png")), after[-1])
    result={
        "frames": len(decoded), "revisions": sorted(revisions), "pixel_delta": delta,
        "cosmetrix_rendered": last.get("cosmetrix_rendered"),
        "cosmetrix_mean": last.get("cosmetrix_mean"), "cosmetrix_p95": last.get("cosmetrix_p95"),
        "confidence": last.get("cosmetrix_confidence"), "effects": last.get("cosmetrix_effects"),
        "dermatrix_active": last.get("dermatrix_active"),
        "dermatrix_mode": last.get("dermatrix_mode"),
        "dermatrix_manual_targets": last.get("dermatrix_manual_targets"),
        "camera_only": opt.camera_only, "events": events[-8:],
        "transformed_fps": last.get("transformed_fps"), "processing_mean": last.get("mean"),
    }
    print(json.dumps(result))

if __name__ == "__main__":
    main()
