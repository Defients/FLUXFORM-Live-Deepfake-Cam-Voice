"""FLUX//HYBRATRIX deterministic verification (no camera, GPU or driver required).

Covers the software lighting contract on the real heartlink.Bridge methods and
the hardware control executor's coalescing / stale-target behavior with
simulated driver results.  Physical driver evidence is produced separately by
the qualification probes; everything here is labelled simulated by design.

Usage: PYTHONPATH=engine ./runtime/python.exe -B tests/verify_hybratrix.py [--json out.json]
"""
import json
import sys
import time
from pathlib import Path
from types import SimpleNamespace

import numpy as np

ROOT = Path(__file__).resolve().parents[1]
sys.path.insert(0, str(ROOT / "engine"))
import cv2  # noqa: E402
import heartlink  # noqa: E402
import hybratrix  # noqa: E402
import registry  # noqa: E402

results = []


def check(name, ok, detail=""):
    results.append({"check": name, "ok": bool(ok), "detail": detail})
    print(("PASS " if ok else "FAIL ") + name + ("  " + detail if detail and not ok else ""))


def bridge_stub(**overrides):
    stub = SimpleNamespace(
        hybratrix=hybratrix, np=np, cv=cv2,
        lighting={"enabled": True, "brightness": 0, "warmth": 0, "contrast": 0},
        lighting_lut=None, lighting_compare=False, lighting_times=[])
    stub.__dict__.update(overrides)
    return stub


def run():
    rng = np.random.default_rng(7)
    frame = rng.integers(0, 256, (720, 1280, 3), dtype=np.uint8)

    # --- registry contract -------------------------------------------------
    ids = registry.subsystem_ids("hybratrix")
    check("registry: six HYBRATRIX lighting parameters",
          sorted(ids) == sorted(["hybratrix_lighting_enabled", "hybratrix_brightness",
                                 "hybratrix_warmth", "hybratrix_contrast",
                                 "hybratrix_face_harmony", "hybratrix_natural_detail"]), str(ids))
    neutral = {i: registry.NEUTRAL[i] for i in ids}
    check("registry: neutral values are bypass-free",
          neutral["hybratrix_lighting_enabled"] is True and
          all(neutral[i] == 0 for i in ids if i != "hybratrix_lighting_enabled"), str(neutral))
    presets = registry.PRESETS.get("hybratrix", {})
    check("registry: Neutral / Soft Studio / Warm Studio presets present",
          set(presets.get("order", [])) == {"Neutral", "Soft Studio", "Warm Studio"})
    check("registry: Neutral preset equals neutral table",
          all(presets["Neutral"][i] == neutral[i] for i in ids))

    # --- LUT math and neutral parity ----------------------------------------
    check("neutral values build no LUT", hybratrix.build_lighting_lut(0, 0, 0, np) is None)
    check("smallest nonzero brightness is a real, active pass",
          hybratrix.build_lighting_lut(1, 0, 0, np) is not None)

    lut = hybratrix.build_lighting_lut(20, 30, 15, np)
    check("active LUT is 256x3 uint8", lut is not None and lut.shape == (256, 3) and lut.dtype == np.uint8)
    out = hybratrix.apply_lighting(frame, lut, np, cv2)
    check("apply returns a new array and leaves the camera mailbox untouched",
          out is not frame and not np.shares_memory(out, frame))
    check("active lighting changes pixels", not np.array_equal(out, frame))
    ref = hybratrix.apply_lighting(frame, lut, np, None)
    check("native cv2 LUT matches numpy reference path", np.array_equal(out, ref))

    brighter = hybratrix.apply_lighting(frame, hybratrix.build_lighting_lut(50, 0, 0, np), np, cv2)
    darker = hybratrix.apply_lighting(frame, hybratrix.build_lighting_lut(-50, 0, 0, np), np, cv2)
    check("brightness is monotonic", brighter.mean() > frame.mean() > darker.mean(),
          "%.1f %.1f %.1f" % (darker.mean(), frame.mean(), brighter.mean()))
    warm = hybratrix.apply_lighting(frame, hybratrix.build_lighting_lut(0, 60, 0, np), np, cv2)
    check("warmth raises red relative to blue",
          warm[:, :, 2].mean() - warm[:, :, 0].mean() > frame[:, :, 2].mean() - frame[:, :, 0].mean())

    # --- Bridge contract on the real methods --------------------------------
    b = bridge_stub()
    heartlink.Bridge.set_lighting(b, {"hybratrix_brightness": 20, "hybratrix_warmth": 30,
                                      "hybratrix_contrast": 15, "hybratrix_lighting_enabled": True})
    check("set_lighting builds the LUT from registry values", b.lighting_lut is not None)
    before = frame.copy()
    processed = heartlink.Bridge.apply_hybratrix_lighting(b, frame, False)
    check("published frame carries the lighting treatment", not np.array_equal(processed, frame))
    check("apply_hybratrix_lighting does not mutate its input", np.array_equal(frame, before))
    check("lighting timing is recorded for active passes", len(b.lighting_times) == 1)

    b.lighting_compare = True
    check("Compare bypasses lighting for the momentary hold",
          heartlink.Bridge.apply_hybratrix_lighting(b, frame, False) is frame)
    check("Compare state is reported", heartlink.Bridge.lighting_state(b) == "compare")
    b.lighting_compare = False

    heartlink.Bridge.set_lighting(b, {"hybratrix_lighting_enabled": False})
    check("disabled lighting is a zero-cost pass-through",
          heartlink.Bridge.apply_hybratrix_lighting(b, frame, False) is frame)
    check("disabled state is reported as bypassed", heartlink.Bridge.lighting_state(b) == "bypassed")

    heartlink.Bridge.set_lighting(b, {"hybratrix_lighting_enabled": True, "hybratrix_brightness": 0,
                                      "hybratrix_warmth": 0, "hybratrix_contrast": 0})
    check("neutral parity: neutral lighting returns the identical frame object",
          heartlink.Bridge.apply_hybratrix_lighting(b, frame, False) is frame)
    check("neutral state is reported as neutral", heartlink.Bridge.lighting_state(b) == "neutral")

    heartlink.Bridge.set_lighting(b, {"hybratrix_brightness": 40})
    check("manual camera comparison frames are never lit",
          heartlink.Bridge.apply_hybratrix_lighting(b, frame, True) is frame)

    # --- AutoTUNE analysis --------------------------------------------------
    flat = np.full((720, 1280, 3), 128, np.uint8)
    lamp = np.full((720, 1280, 3), 118, np.uint8)
    lamp[100:180, 1000:1150] = 255
    face_fraction = hybratrix.analyze_frames([lamp] * 8, {}, np)
    check("lamp counterexample: small hot region is not highlight clipping",
          all(f["id"] != "highlight-clipping" for f in face_fraction["findings"]),
          str([f["id"] for f in face_fraction["findings"]]))
    blown = np.full((720, 1280, 3), 255, np.uint8)
    blown_result = hybratrix.analyze_frames([blown] * 8, {"exposure": {"manual": True, "auto_active": False,
                                              "value": -5, "min": -11, "max": -2, "step": 1}}, np)
    check("persistent clipping produces a bounded exposure-down proposal",
          any(f["id"] == "highlight-clipping" for f in blown_result["findings"]) and
          any(p["property"] == "exposure" and p["value"] == -6 for p in blown_result["proposals"]))
    crushed = np.full((720, 1280, 3), 2, np.uint8)
    crush_result = hybratrix.analyze_frames([crushed] * 8, {"gain": {"manual": True, "value": 0,
                                            "min": 0, "max": 255, "step": 1}}, np)
    check("persistent crush proposes a small gain increase",
          any(p["property"] == "gain" and 0 < p["value"] <= 255 for p in crush_result["proposals"]))
    check("balanced window reports no proposals",
          hybratrix.analyze_frames([flat] * 8, {}, np)["proposals"] == [])


    # --- control executor: coalescing and stale targets (simulated driver) ---
    reports = []
    written = []

    def fake_write(source, name, value, auto):
        written.append((name, value, auto))
        return {"property": name, "status": "confirmed", "requested": value, "readback": value}

    original_write = hybratrix._write_one
    hybratrix._write_one = fake_write
    try:
        provider_identity = {"id": "cam-A"}

        def provider(identity):
            if identity and identity != provider_identity["id"]:
                return None, provider_identity["id"]
            return object(), provider_identity["id"]

        done = []
        ex = hybratrix.ControlExecutor(provider, lambda op_id, payload: (reports.append((op_id, payload)), done.append(op_id)))
        ex.submit("s1", {"op": "set", "device": "cam-A", "writes": {"exposure": {"value": -7, "auto": False}}})
        ex.submit("s2", {"op": "set", "device": "cam-A", "writes": {"exposure": {"value": -6, "auto": False}}})
        ex.submit("s3", {"op": "set", "device": "cam-A", "writes": {"exposure": {"value": -5, "auto": False}}})
        deadline = time.time() + 5
        while len(done) < 1 and time.time() < deadline:
            time.sleep(0.02)
        time.sleep(0.2)
        exposure_writes = [w for w in written if w[0] == "exposure"]
        check("slider drag coalesces to the newest committed value",
              exposure_writes and exposure_writes[-1][1] == -5 and len(exposure_writes) <= 2,
              str(exposure_writes))

        written.clear(); reports.clear(); done.clear()
        provider_identity["id"] = "cam-B"
        ex.submit("s4", {"op": "set", "device": "cam-A", "writes": {"gain": {"value": 40, "auto": False}}})
        time.sleep(0.3)
        check("stale target: write for a replaced device is never dispatched",
              not any(w[0] == "gain" for w in written))
        check("stale target: operator is told nothing was written",
              any(p.get("status") == "stale" for _, p in reports) or
              any(p.get("status") == "error" for _, p in reports), str(reports))
        ex.close()
        def sampler_of(frames, elapsed=3.0):
            return lambda seconds, cancel: {"frames": frames, "elapsed": elapsed,
                                            "mode": {"width": 640, "height": 480, "fps": 30.0}}
        sparse = hybratrix.ControlExecutor(lambda identity: (None, identity), lambda *_: None,
                                           sampler=sampler_of([flat] * 2))
        check("too few frames yields an inconclusive result, not a finding",
              sparse.execute({"op": "autotune", "device": None, "seconds": 1.0})["status"] == "inconclusive")
        sparse.close()

        # AutoTUNE analysis path: cadence is measured from delivered frames, and the
        # analysis performs no hardware writes.
        writes_before = len(written)
        analyzing = hybratrix.ControlExecutor(lambda identity: (None, identity), lambda *_: None,
                                              sampler=sampler_of([flat] * 90, elapsed=3.0))
        analysis = analyzing.execute({"op": "autotune", "device": None, "seconds": 3.0})
        check("analysis reports delivered cadence from measured frames",
              analysis["status"] == "ok" and abs(analysis["cadence"]["delivered_fps"] - 30.0) < 0.01,
              str(analysis.get("cadence")))
        check("analysis reports the sampled mode", analysis["cadence"]["mode"]["width"] == 640)
        check("analysis performs no hardware writes", len(written) == writes_before)
        analyzing.close()

        cancelling = hybratrix.ControlExecutor(lambda identity: (None, identity), lambda *_: None,
                                               sampler=lambda seconds, cancel: (cancel.set(), {"frames": [flat] * 90, "elapsed": 1.0, "mode": {}})[1])
        check("cancel during sampling discards the analysis",
              cancelling.execute({"op": "autotune", "device": None, "seconds": 3.0})["status"] == "cancelled")
        cancelling.close()
    finally:
        hybratrix._write_one = original_write

    failed = [r for r in results if not r["ok"]]
    print("\n%d checks, %d failed" % (len(results), len(failed)))
    return results, failed


if __name__ == "__main__":
    results_list, failed = run()
    if "--json" in sys.argv:
        target = Path(sys.argv[sys.argv.index("--json") + 1])
        target.parent.mkdir(parents=True, exist_ok=True)
        target.write_text(json.dumps({"suite": "hybratrix", "simulated": True, "checks": results_list},
                                     indent=2), encoding="utf-8")
    sys.exit(1 if failed else 0)
