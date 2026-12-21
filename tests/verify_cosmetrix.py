"""Deterministic COSMETRIX renderer regression tests.

These tests use a procedural 468-point landmark fixture and synthetic 720p skin
texture. They validate geometry contracts and implementation regressions; they
are not a substitute for controlled visual review.
"""
import json
from pathlib import Path
import sys
import time

import cv2
import numpy as np

ROOT = Path(__file__).resolve().parents[1]
sys.path.insert(0, str(ROOT / "engine"))
sys.path.insert(0, str(ROOT / "vendor" / "dot" / "src"))
import cosmetrix


def fixture_landmarks():
    p = np.zeros((468, 2), np.float32)
    cx, cy, rx, ry = 640.0, 350.0, 125.0, 175.0
    for k, index in enumerate(cosmetrix.OVAL):
        angle = 2 * np.pi * k / len(cosmetrix.OVAL) - np.pi / 2
        p[index] = (cx + rx * np.cos(angle), cy + ry * np.sin(angle))
    p[10] = (640, 190); p[152] = (640, 510); p[4] = (640, 382); p[168] = (640, 335)
    for side, (top, bottom, brows) in enumerate(cosmetrix.EYES):
        ex, ey, width = (565 if side == 0 else 715), 320.0, 56.0
        xs = np.linspace(ex - width / 2, ex + width / 2, len(top))
        for j, index in enumerate(top):
            t = j / (len(top) - 1)
            p[index] = (xs[j], ey - 7 * np.sin(np.pi * t))
        for j, index in enumerate(bottom):
            t = j / (len(bottom) - 1)
            p[index] = (xs[j], ey + 11 * np.sin(np.pi * t))
        for j, index in enumerate(brows):
            t = j / (len(brows) - 1)
            p[index] = (ex - width * .55 + width * 1.1 * t, ey - 34 - 7 * np.sin(np.pi * t))
    p[33] = (537, 320); p[133] = (593, 320); p[263] = (687, 320); p[362] = (743, 320)
    # DERMATRIX consumes the fuller MediaPipe eye rings, not only the compact
    # aperture/brow control points used by COSMETRIX.
    for k, index in enumerate((130, 247, 30, 29, 27, 28, 56, 190, 243, 112, 26, 22, 23, 24, 110, 25)):
        p[index] = (540 + (k % 4) * 15, 310 + (k // 4) * 7)
    for k, index in enumerate((463, 414, 286, 258, 257, 259, 260, 467, 359, 255, 339, 254, 253, 252, 256, 341)):
        p[index] = (690 + (k % 4) * 15, 310 + (k // 4) * 7)
    cx, cy, mw, mh = 640.0, 455.0, 96.0, 38.0
    for j, index in enumerate(cosmetrix.LIPS_OUTER):
        angle = 2 * np.pi * j / len(cosmetrix.LIPS_OUTER) + np.pi
        p[index] = (cx + mw / 2 * np.cos(angle), cy + mh / 2 * np.sin(angle) * .8)
    for j, index in enumerate(cosmetrix.LIPS_INNER):
        angle = 2 * np.pi * j / len(cosmetrix.LIPS_INNER) + np.pi
        p[index] = (cx + mw * .38 * np.cos(angle), cy + mh * .19 * np.sin(angle))
    p[61] = (592, 455); p[291] = (688, 455); p[0] = (640, 438); p[17] = (640, 476)
    p[13] = (640, 450); p[14] = (640, 462)
    p[50] = (560, 405); p[280] = (720, 405); p[172] = (535, 470); p[397] = (745, 470)
    # Nose protection group.  Without these the nose underside degenerates to
    # the image origin, which leaves the mustache band without its anatomical
    # upper boundary and outside the nose protection contract.
    p[98] = (598, 404); p[97] = (619, 405); p[2] = (640, 406)
    p[326] = (661, 405); p[327] = (682, 404); p[164] = (640, 388)
    return p


def fixture_frame():
    rng = np.random.RandomState(19)
    frame = np.zeros((720, 1280, 3), np.uint8)
    frame[:] = (28, 31, 38)
    cv2.ellipse(frame, (640, 350), (125, 175), 0, 0, 360, (155, 115, 92), -1)
    texture = rng.randn(720, 1280, 1) * 2.8
    frame = np.clip(frame.astype(np.float32) + texture, 0, 255).astype(np.uint8)
    cv2.ellipse(frame, (565, 320), (28, 9), 0, 0, 360, (235, 235, 235), -1)
    cv2.ellipse(frame, (715, 320), (28, 9), 0, 0, 360, (235, 235, 235), -1)
    cv2.ellipse(frame, (640, 455), (38, 7), 0, 0, 360, (242, 242, 240), -1)
    return frame


def diff(a, b):
    return float(np.mean(np.abs(a.astype(np.float32) - b.astype(np.float32))))


def run():
    failures = []

    def check(name, condition, detail=""):
        print(("PASS" if condition else "FAIL"), name, detail)
        if not condition:
            failures.append(name)

    skipped = []
    try:
        import dot.simswap.util.derma as _derma_probe  # noqa: F401
        derma_available = True
    except Exception as derma_exc:
        derma_available = False
        print("INFO DERMATRIX implementation unavailable:", derma_exc)

    registry = json.loads((ROOT / "engine" / "parameter_registry.json").read_text(encoding="utf8"))
    params = {row["id"]: row for row in registry["parameters"]}
    cosmetrix_rows = [row for row in registry["parameters"] if row["subsystem"] == "cosmetrix"]
    check("registry cosmetrix count", len(cosmetrix_rows) == 62, str(len(cosmetrix_rows)))
    check("registry master neutral disabled", params["cosmetrix_enabled"]["neutral"] is False)
    preset = registry["presets"]["cosmetrix"]
    check("look preset completeness", all(set(preset[name]) == set(p["id"] for p in cosmetrix_rows)
                                          for name in preset["order"]))

    points = fixture_landmarks()
    source = fixture_frame()

    engine = cosmetrix.CosmetrixEngine()
    engine.configure({})
    out = engine.apply(source, points, True)
    check("disabled bypass identity", out is source)

    # DERMATRIX is governed by the same Makeup master: blemish configuration
    # without cosmetrix_enabled must stay fully bypassed and never render.
    derma_off = cosmetrix.CosmetrixEngine()
    derma_off.configure({"complexion_blemish_enabled": True, "complexion_blemish_mode": "manual",
                         "complexion_blemish_strength": 80})
    out = derma_off.apply(source, points, True)
    check("dermatrix master-off bypass", out is source and not derma_off.derma_active
          and not derma_off.execution_active)

    derma_check_names = ["dermatrix manual target tracked", "dermatrix manual healing local", "dermatrix manual persistence written", "dermatrix protected eye rejected", "dermatrix automatic excludes manual target", "dermatrix manual persistence reload", "dermatrix corrected radius not double-scaled", "dermatrix legacy radius migrated once", "dermatrix noisy large manual blemish healed", "dermatrix clear manual", "dermatrix clear supersedes queued click", "dermatrix automatic acne target", "dermatrix automatic healing", "dermatrix manual excludes automatic target"]
    if not derma_available:
        for skip_name in derma_check_names:
            print("SKIP", skip_name, "- permission-restricted GPEN restoration implementation absent (public core); DERMATRIX inpainting unavailable by design")
            skipped.append(skip_name)
    else:
        # DERMATRIX manual click: face-relative target creation, texture-preserving
        # healing, protected-region rejection, machine-local persistence and clear.
        blemish = source.copy()
        cv2.circle(blemish, (560, 405), 5, (40, 40, 130), -1)
        store = out_dir = ROOT / "tests" / "generated"
        store.mkdir(exist_ok=True)
        store = store / "blemish-targets-test.json"
        if store.exists():
            store.unlink()
        manual = cosmetrix.CosmetrixEngine(blemish_store_path=store)
        manual.configure({"cosmetrix_enabled": True, "complexion_blemish_enabled": True,
                          "complexion_blemish_mode": "manual",
                          "complexion_blemish_strength": 80, "complexion_blemish_texture": 90,
                          "complexion_blemish_brush_size": 100})
        manual.queue_blemish_action({"op": "add", "x": 560 / 1279.0, "y": 405 / 719.0})
        healed = None
        for _ in range(8):
            healed = manual.apply(blemish, points, True)
        metrics = manual.blemish_metrics()
        center_delta = diff(healed[398:413, 553:568], blemish[398:413, 553:568])
        check("dermatrix manual target tracked", metrics["manual_targets"] == 1, str(metrics))
        check("dermatrix manual healing local", healed is not blemish and center_delta > 2.0,
              "local %.3f" % center_delta)
        check("dermatrix manual persistence written", store.exists() and "radius_norm" in store.read_text(encoding="utf-8"))
        manual.queue_blemish_action({"op": "add", "x": 565 / 1279.0, "y": 320 / 719.0})
        manual.apply(blemish, points, True)
        metrics = manual.blemish_metrics()
        check("dermatrix protected eye rejected", metrics["manual_targets"] == 1 and
              "protected" in str(metrics["last_action"]), str(metrics["last_action"]))
        manual.configure({"cosmetrix_enabled": True, "complexion_blemish_enabled": True,
                          "complexion_blemish_mode": "automatic", "complexion_blemish_strength": 80})
        manual.frames = 1  # skip this detection-cadence frame; isolate manual-target semantics
        automatic_only = manual.apply(blemish, points, True)
        check("dermatrix automatic excludes manual target", automatic_only is blemish and
              manual.blemish_metrics()["manual_targets"] == 1)
        reloaded = cosmetrix.CosmetrixEngine(blemish_store_path=store)
        reloaded.configure({"cosmetrix_enabled": True, "complexion_blemish_enabled": True,
                            "complexion_blemish_mode": "manual"})
        reloaded.apply(blemish, points, True)
        check("dermatrix manual persistence reload", reloaded.blemish_metrics()["manual_targets"] == 1)
        reloaded_radius = float(reloaded._derma.targets[0]["radius_norm"])
        check("dermatrix corrected radius not double-scaled", 0.096 < reloaded_radius < 0.120,
              "radius_norm %.4f" % reloaded_radius)
        legacy_store = store.with_name("blemish-targets-legacy-test.json")
        legacy_payload = json.loads(store.read_text(encoding="utf-8"))
        for row in legacy_payload:
            row["radius_norm"] = 0.045
        legacy_store.write_text(json.dumps(legacy_payload), encoding="utf-8")
        legacy = cosmetrix.CosmetrixEngine(blemish_store_path=legacy_store)
        legacy.configure({"cosmetrix_enabled": True, "complexion_blemish_enabled": True,
                          "complexion_blemish_mode": "manual"})
        legacy.apply(blemish, points, True)
        legacy_radius = float(legacy._derma.targets[0]["radius_norm"])
        check("dermatrix legacy radius migrated once", 0.096 < legacy_radius < 0.120,
              "radius_norm %.4f" % legacy_radius)

        noisy = source.copy()
        noise_rng = np.random.RandomState(41)
        noisy = np.clip(noisy.astype(np.float32) + noise_rng.randn(*noisy.shape) * 12.0, 0, 255).astype(np.uint8)
        cv2.circle(noisy, (560, 405), 18, (35, 35, 145), -1)
        noisy_store = store.with_name("blemish-targets-noisy-test.json")
        if noisy_store.exists():
            noisy_store.unlink()
        noisy_engine = cosmetrix.CosmetrixEngine(blemish_store_path=noisy_store)
        noisy_engine.configure({"cosmetrix_enabled": True, "complexion_blemish_enabled": True,
                                "complexion_blemish_mode": "manual",
                                "complexion_blemish_strength": 100, "complexion_blemish_texture": 90,
                                "complexion_blemish_brush_size": 100})
        noisy_engine.queue_blemish_action({"op": "add", "x": 560 / 1279.0, "y": 405 / 719.0})
        noisy_out = None
        for _ in range(8):
            noisy_out = noisy_engine.apply(noisy, points, True)
        noisy_delta = diff(noisy_out[390:421, 545:576], noisy[390:421, 545:576])
        noisy_metrics = noisy_engine.blemish_metrics()
        check("dermatrix noisy large manual blemish healed", noisy_delta > 8.0 and noisy_metrics["manual_inpainted"] >= 1,
              "local %.3f inpainted %s" % (noisy_delta, noisy_metrics["manual_inpainted"]))
        reloaded.clear_manual_blemishes()
        check("dermatrix clear manual", reloaded.blemish_metrics()["manual_targets"] == 0)
        pending_clear = cosmetrix.CosmetrixEngine(blemish_store_path=store)
        pending_clear.configure({"cosmetrix_enabled": True, "complexion_blemish_enabled": True,
                                 "complexion_blemish_mode": "manual"})
        pending_clear.queue_blemish_action({"op": "add", "x": 560 / 1279.0, "y": 405 / 719.0})
        pending_clear.clear_manual_blemishes()
        pending_clear.apply(blemish, points, True)
        check("dermatrix clear supersedes queued click", pending_clear.blemish_metrics()["manual_targets"] == 0)

        automatic = cosmetrix.CosmetrixEngine()
        automatic.configure({"cosmetrix_enabled": True, "complexion_blemish_enabled": True,
                             "complexion_blemish_mode": "automatic",
                             "complexion_blemish_strength": 75, "complexion_blemish_sensitivity": 85,
                             "complexion_blemish_texture": 90})
        auto_out = None
        for _ in range(50):
            auto_out = automatic.apply(blemish, points, True)
        auto_metrics = automatic.blemish_metrics()
        auto_delta = diff(auto_out[398:413, 553:568], blemish[398:413, 553:568])
        check("dermatrix automatic acne target", auto_metrics["auto_targets"] == 1, str(auto_metrics))
        check("dermatrix automatic healing", auto_out is not blemish and auto_delta > 2.0,
              "local %.3f" % auto_delta)
        automatic.configure({"cosmetrix_enabled": True, "complexion_blemish_enabled": True,
                             "complexion_blemish_mode": "manual"})
        manual_only = automatic.apply(blemish, points, True)
        check("dermatrix manual excludes automatic target", manual_only is blemish and
              automatic.blemish_metrics()["auto_targets"] == 1)

    cfg = {"cosmetrix_enabled": True, "lip_color_enabled": True,
           "lip_color_opacity": 90, "lip_color_saturation": 90, "lip_color_color": "#B02050"}
    engine.configure(cfg)
    rendered = None
    for _ in range(7):
        rendered = engine.apply(source.copy(), points, True)
    upper = diff(rendered[430:442, 625:655], source[430:442, 625:655])
    cavity = diff(rendered[450:460, 625:655], source[450:460, 625:655])
    far = diff(rendered[:100, :100], source[:100, :100])
    check("lipstick changes vermilion", upper > 2.0, "upper %.2f" % upper)
    check("mouth cavity excluded", cavity == 0.0, "cavity %.3f" % cavity)
    check("far field untouched", far == 0.0, "far %.3f" % far)

    cfg = {"cosmetrix_enabled": True, "complexion_foundation_enabled": True,
           "complexion_blush_enabled": True, "complexion_blush_intensity": 55}
    engine.configure(cfg)
    rendered = None
    for _ in range(7):
        rendered = engine.apply(source.copy(), points, True)
    cheek = diff(rendered[385:425, 535:585], source[385:425, 535:585])
    forehead = diff(rendered[220:270, 610:670], source[220:270, 610:670])
    eye = diff(rendered[312:328, 545:585], source[312:328, 545:585])
    check("blush changes cheek", cheek > .15, "cheek %.3f" % cheek)
    check("foundation changes skin", forehead > .02, "forehead %.3f" % forehead)
    check("eye aperture protected", eye < .05, "eye %.3f" % eye)

    # A zero-amplitude foundation toggle must not cause the shared foundation
    # mask to be prepared when another complexion operation is active.  The
    # effective-pixel result is required to be byte-identical to the same
    # profile with the inert foundation toggle disabled.
    zero_cfg = {"cosmetrix_enabled": True,
                "complexion_foundation_enabled": True, "complexion_foundation_intensity": 0,
                "complexion_blush_enabled": True, "complexion_blush_intensity": 55}
    off_cfg = dict(zero_cfg)
    off_cfg["complexion_foundation_enabled"] = False
    zero_engine = cosmetrix.CosmetrixEngine(); zero_engine.configure(zero_cfg)
    off_engine = cosmetrix.CosmetrixEngine(); off_engine.configure(off_cfg)
    zero_out = off_out = None
    for _ in range(5):
        zero_out = zero_engine.apply(source.copy(), points, True)
        off_out = off_engine.apply(source.copy(), points, True)
    foundation_touches = (zero_engine._mask_cache.key_hits.get("foundation", 0) +
                          zero_engine._mask_cache.key_misses.get("foundation", 0))
    check("zero foundation skips shared mask", foundation_touches == 0,
          "foundation cache touches %d" % foundation_touches)
    check("zero foundation byte parity", np.array_equal(zero_out, off_out),
          "delta %.5f" % diff(zero_out, off_out))

    invalid = points.copy()
    invalid[20:30] = np.nan
    fresh = source.copy()
    invalid_out = engine.apply(fresh, invalid, True)
    check("invalid tracking unchanged", invalid_out is fresh and np.array_equal(invalid_out, source))

    # Stateless determinism and articulation safety: identical geometry produces
    # identical pixels, while speech-scale mouth motion must never admit pigment
    # into the oral cavity.
    for _ in range(30):
        engine.apply(source.copy(), points, True)
    repeat_a = engine.apply(source.copy(), points, True)
    repeat_b = engine.apply(source.copy(), points, True)
    check("steady-state temporal stability", diff(repeat_a, repeat_b) < .05, "delta %.5f" % diff(repeat_a, repeat_b))
    max_cavity = 0.0
    for step in range(7):
        articulated = points.copy()
        opening = step * 2.2
        for index in (13, 14, 17):
            articulated[index, 1] += opening
        articulated[0, 1] -= opening * .25
        moved = engine.apply(source.copy(), articulated, True)
        max_cavity = max(max_cavity, diff(moved[450:466, 625:655], source[450:466, 625:655]))
    check("speech mouth cavity stable", max_cavity == 0.0, "max cavity %.3f" % max_cavity)

    # Five o'clock shadow: pigment reaches the jaw band, chin and philtrum
    # while the vermilion, oral cavity, eyes and nose underside stay clean.
    stubble_cfg = {"cosmetrix_enabled": True, "facial_hair_stubble_enabled": True,
                   "facial_hair_stubble_density": 55, "facial_hair_stubble_opacity": 70}
    stubble_engine = cosmetrix.CosmetrixEngine()
    stubble_engine.configure(stubble_cfg)
    rendered = None
    for _ in range(90):
        rendered = stubble_engine.apply(source.copy(), points, True)
    chin = diff(rendered[485:512, 615:665], source[485:512, 615:665])
    jaw = diff(rendered[425:460, 530:565], source[425:460, 530:565])
    philtrum = diff(rendered[412:432, 625:655], source[412:432, 625:655])
    vermilion = diff(rendered[452:464, 625:655], source[452:464, 625:655])
    cavity = diff(rendered[450:460, 625:655], source[450:460, 625:655])
    eye = diff(rendered[312:328, 545:585], source[312:328, 545:585])
    nose = diff(rendered[392:402, 632:648], source[392:402, 632:648])
    far = diff(rendered[:100, :100], source[:100, :100])
    check("stubble changes chin", chin > 1.0, "chin %.3f" % chin)
    check("stubble changes jaw", jaw > 1.0, "jaw %.3f" % jaw)
    check("stubble changes philtrum", philtrum > 1.0, "philtrum %.3f" % philtrum)
    check("stubble vermilion protected", vermilion == 0.0, "vermilion %.3f" % vermilion)
    check("stubble mouth cavity protected", cavity == 0.0, "cavity %.3f" % cavity)
    check("stubble eye aperture protected", eye == 0.0, "eye %.3f" % eye)
    check("stubble nose underside protected", nose == 0.0, "nose %.3f" % nose)
    check("stubble far field untouched", far == 0.0, "far %.3f" % far)
    check("stubble reported no error", stubble_engine.last_error is None, str(stubble_engine.last_error))

    repeat_a = stubble_engine.apply(source.copy(), points, True)
    repeat_b = stubble_engine.apply(source.copy(), points, True)
    check("stubble deterministic repeated render", np.array_equal(repeat_a, repeat_b),
          "delta %.5f" % diff(repeat_a, repeat_b))

    # Speech articulation must keep pigment out of the enlarging oral cavity:
    # the lip hole is rebuilt from the articulated landmarks, so the interior
    # remains byte-stable even though the surrounding mask moves.
    max_cavity = 0.0
    for step in range(7):
        articulated = points.copy()
        opening = step * 2.2
        for index in (13, 14, 17):
            articulated[index, 1] += opening
        articulated[0, 1] -= opening * .25
        moved = stubble_engine.apply(source.copy(), articulated, True)
        max_cavity = max(max_cavity, diff(moved[450:466, 625:655], source[450:466, 625:655]))
    check("stubble speech mouth cavity stable", max_cavity == 0.0, "max cavity %.3f" % max_cavity)

    # Remove mode clears camera stubble inside the same zone.  The painted
    # cast and follicles stay off the vermilion, oral cavity, nose and eyes,
    # and off the cheek chips the clearer uses as its skin reference.
    def luma_mean(image):
        sample = image.astype(np.float32)
        return float((sample[:, :, 0] * 0.114 + sample[:, :, 1] * 0.587 +
                      sample[:, :, 2] * 0.299).mean())

    def paint_camera_stubble(image):
        frame = image.copy()
        regions = ((478, 520, 590, 690), (428, 458, 528, 568), (414, 430, 620, 660))
        for y0, y1, x0, x1 in regions:
            patch = frame[y0:y1, x0:x1].astype(np.int16) - 30
            frame[y0:y1, x0:x1] = np.clip(patch, 0, 255).astype(np.uint8)
            frame[y0:y1:3, x0:x1:3] = (42, 34, 28)
        return frame

    stubbled = paint_camera_stubble(source)
    clear_cfg = {"cosmetrix_enabled": True, "facial_hair_stubble_enabled": True,
                 "facial_hair_stubble_mode": "remove",
                 "facial_hair_stubble_removal_strength": 100,
                 "facial_hair_stubble_removal_shadow": 100,
                 "facial_hair_stubble_removal_detail": 40,
                 "facial_hair_stubble_softness": 35}
    clear_engine = cosmetrix.CosmetrixEngine()
    clear_engine.configure(clear_cfg)
    cleared = None
    for _ in range(90):
        cleared = clear_engine.apply(stubbled.copy(), points, True)
    chin_before = luma_mean(stubbled[485:512, 615:665])
    chin_after = luma_mean(cleared[485:512, 615:665])
    chin_clean = luma_mean(source[485:512, 615:665])
    jaw_before = luma_mean(stubbled[430:455, 532:562])
    jaw_after = luma_mean(cleared[430:455, 532:562])
    check("stubble removal lifts chin", chin_after > chin_before + 8.0,
          "before %.2f after %.2f clean %.2f" % (chin_before, chin_after, chin_clean))
    check("stubble removal lifts jaw", jaw_after > jaw_before + 6.0,
          "before %.2f after %.2f" % (jaw_before, jaw_after))
    check("stubble removal moves chin toward skin",
          abs(chin_after - chin_clean) < abs(chin_before - chin_clean) * 0.55,
          "remaining %.2f of %.2f" % (abs(chin_after - chin_clean), abs(chin_before - chin_clean)))
    check("stubble removal vermilion protected",
          np.array_equal(cleared[452:464, 625:655], stubbled[452:464, 625:655]))
    check("stubble removal mouth cavity protected",
          np.array_equal(cleared[450:466, 625:655], stubbled[450:466, 625:655]))
    check("stubble removal eye aperture protected",
          np.array_equal(cleared[312:328, 545:585], stubbled[312:328, 545:585]))
    check("stubble removal nose underside protected",
          np.array_equal(cleared[392:402, 632:648], stubbled[392:402, 632:648]))
    check("stubble removal far field untouched",
          np.array_equal(cleared[:100, :100], stubbled[:100, :100]))
    check("stubble removal reported no error", clear_engine.last_error is None, str(clear_engine.last_error))
    clear_a = clear_engine.apply(stubbled.copy(), points, True)
    clear_b = clear_engine.apply(stubbled.copy(), points, True)
    check("stubble removal deterministic", np.array_equal(clear_a, clear_b))
    # Registry defaults, not only the ceiling settings, have to clear a real cast.
    clear_engine.configure({"cosmetrix_enabled": True, "facial_hair_stubble_enabled": True,
                            "facial_hair_stubble_mode": "remove"})
    default_cleared = clear_engine.apply(stubbled.copy(), points, True)
    default_chin = luma_mean(default_cleared[485:512, 615:665])
    check("default removal settings lift chin", default_chin > chin_before + 8.0,
          "before %.2f default %.2f" % (chin_before, default_chin))
    max_cavity = 0.0
    for step in range(7):
        articulated = points.copy()
        opening = step * 2.2
        for index in (13, 14, 17):
            articulated[index, 1] += opening
        articulated[0, 1] -= opening * .25
        moved = clear_engine.apply(stubbled.copy(), articulated, True)
        max_cavity = max(max_cavity, diff(moved[450:466, 625:655], stubbled[450:466, 625:655]))
    check("stubble removal speech mouth cavity stable", max_cavity == 0.0, "max cavity %.3f" % max_cavity)
    clean_engine = cosmetrix.CosmetrixEngine()
    clean_engine.configure(clear_cfg)
    clean_out = None
    for _ in range(30):
        clean_out = clean_engine.apply(source.copy(), points, True)
    clean_delta = diff(clean_out[485:512, 615:665], source[485:512, 615:665])
    check("removal leaves clean chin textured", clean_delta < 2.5, "chin delta %.3f" % clean_delta)
    # Add mode must keep painting.  High removal sliders do not clear.
    paint_engine = cosmetrix.CosmetrixEngine()
    paint_engine.configure({"cosmetrix_enabled": True, "facial_hair_stubble_enabled": True,
                            "facial_hair_stubble_mode": "add",
                            "facial_hair_stubble_density": 60, "facial_hair_stubble_opacity": 70,
                            "facial_hair_stubble_removal_strength": 100,
                            "facial_hair_stubble_removal_shadow": 100})
    painted = None
    for _ in range(40):
        painted = paint_engine.apply(stubbled.copy(), points, True)
    painted_chin = luma_mean(painted[485:512, 615:665])
    check("add mode does not lift existing stubble", painted_chin <= chin_before + 1.0,
          "painted %.2f stubbled %.2f" % (painted_chin, chin_before))

    # Zero-amplitude stubble is configured but inert: no mask work is invoked
    # and the pixel result is byte-identical to the disabled toggle.
    zero_cfg = {"cosmetrix_enabled": True,
                "facial_hair_stubble_enabled": True, "facial_hair_stubble_density": 0,
                "complexion_blush_enabled": True, "complexion_blush_intensity": 55}
    off_cfg = dict(zero_cfg)
    off_cfg["facial_hair_stubble_enabled"] = False
    zero_engine = cosmetrix.CosmetrixEngine(); zero_engine.configure(zero_cfg)
    off_engine = cosmetrix.CosmetrixEngine(); off_engine.configure(off_cfg)
    zero_out = off_out = None
    for _ in range(5):
        zero_out = zero_engine.apply(source.copy(), points, True)
        off_out = off_engine.apply(source.copy(), points, True)
    stubble_touches = (zero_engine._mask_cache.key_hits.get("stubble_region", 0) +
                       zero_engine._mask_cache.key_misses.get("stubble_region", 0))
    check("zero-density stubble skips mask", stubble_touches == 0,
          "stubble cache touches %d" % stubble_touches)
    check("zero-density stubble byte parity", np.array_equal(zero_out, off_out),
          "delta %.5f" % diff(zero_out, off_out))
    zero_opacity_cfg = dict(zero_cfg)
    zero_opacity_cfg["facial_hair_stubble_density"] = 55
    zero_opacity_cfg["facial_hair_stubble_opacity"] = 0
    zero_opacity = cosmetrix.CosmetrixEngine(); zero_opacity.configure(zero_opacity_cfg)
    zero_opacity_out = None
    for _ in range(5):
        zero_opacity_out = zero_opacity.apply(source.copy(), points, True)
    opacity_touches = (zero_opacity._mask_cache.key_hits.get("stubble_region", 0) +
                       zero_opacity._mask_cache.key_misses.get("stubble_region", 0))
    check("zero-opacity stubble skips mask", opacity_touches == 0,
          "stubble cache touches %d" % opacity_touches)
    check("zero-opacity stubble byte parity", np.array_equal(zero_opacity_out, off_out),
          "delta %.5f" % diff(zero_opacity_out, off_out))

    # Five O'Clock Shadow follows the Refinement master rather than the Makeup
    # master. With refinement enabled it can execute even while decorative
    # makeup is off; with refinement disabled it is fully inactive and returns
    # the exact input object like every other inactive cosmetic state.
    split_gate = cosmetrix.CosmetrixEngine()
    split_gate.configure({"cosmetrix_enabled": False, "refinement_enabled": True,
                          "facial_hair_stubble_enabled": True,
                          "facial_hair_stubble_density": 60, "facial_hair_stubble_opacity": 60})
    check("stubble runs with makeup master off", split_gate.cosmetic_effective and
          split_gate.facial_hair_effective and split_gate.execution_active)
    split_gate.configure({"cosmetrix_enabled": True, "refinement_enabled": False,
                          "facial_hair_stubble_enabled": True,
                          "facial_hair_stubble_density": 60, "facial_hair_stubble_opacity": 60})
    check("stubble follows refinement master off", not split_gate.facial_hair_effective and
          not split_gate.execution_active)
    exact_input = source.copy()
    master_off_out = split_gate.apply(exact_input, points, True)
    check("stubble refinement-off exact-input bypass", master_off_out is exact_input)

    cfg = {"cosmetrix_enabled": True, "complexion_foundation_enabled": True,
           "complexion_blush_enabled": True, "lip_color_enabled": True,
           "lip_color_opacity": 70, "eyeshadow_enabled": True,
           "eyebrow_enabled": True, "facial_hair_stubble_enabled": True}
    engine.configure(cfg)
    advanced_rendered = None
    for _ in range(6):
        advanced_rendered = engine.apply(source.copy(), points, True)
    times = []
    for _ in range(60):
        frame = source.copy()
        started = time.perf_counter()
        advanced_rendered = engine.apply(frame, points, True)
        times.append((time.perf_counter() - started) * 1000.0)
    mean = float(np.mean(times)); p95 = float(np.percentile(times, 95))
    # External interference strictly ADDS time to an iteration, so the fastest
    # iteration is the only machine-load-independent cost measurement: mean/p95
    # drift with transient background load even though the renderer is unchanged
    # (same-day proof: unmodified pre-release code measured mean 22.5 ms/p95
    # 35.7 ms under interference vs mean 11.06 ms/p95 12.94 ms quiet, while its
    # minimum stayed at the quiet-machine cost).  The regression ceiling is
    # therefore enforced on the minimum; mean/p95 remain informational.
    fastest = min(times)
    print("INFO advanced-all timing mean %.2f ms p95 %.2f ms min %.2f ms" % (mean, p95, fastest))
    check("renderer regression ceiling", fastest < 18.0, "min %.2f ms (mean %.2f, p95 %.2f)" % (fastest, mean, p95))
    check("renderer reported no error", engine.last_error is None, str(engine.last_error))

    out_dir = ROOT / "tests" / "generated"
    out_dir.mkdir(exist_ok=True)
    cv2.imwrite(str(out_dir / "cosmetrix-before.png"), source)
    cv2.imwrite(str(out_dir / "cosmetrix-after.png"), advanced_rendered)
    print("INFO wrote controlled comparison captures", out_dir)
    print("INFO cosmetrix checks: %d skipped, %d failed" % (len(skipped), len(failures)))
    return 2 if failures else 0


if __name__ == "__main__":
    sys.exit(run())
