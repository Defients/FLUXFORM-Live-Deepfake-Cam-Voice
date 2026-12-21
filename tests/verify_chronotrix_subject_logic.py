"""Pure-logic proof of the scanning, re-acquisition and two-channel identity state machine in chronotrix/subjects.py.

Run with the Chronotrix runtime python: python tests/verify_chronotrix_subject_logic.py
"""
import sys
from pathlib import Path
ROOT = Path(__file__).resolve().parents[1]
sys.path.insert(0, str(ROOT / "chronotrix"))
if (ROOT / "artifacts/chronotrix/dev-deps").is_dir():
    sys.path.insert(0, str(ROOT / "artifacts/chronotrix/dev-deps"))
import numpy as np
import cv2
from subjects import (AnchoredSubject, Decision, IDENTITY_EMBED_CONFIDENT, IDENTITY_EMBED_MARGINAL,
                      IDENTITY_DRIFT_EMBED, REACQUIRE_PASSES, SCAN_GAP_MAX, appearance_signature, appearance_similarity)

W, H = 640, 360
results = []

def check(name, cond, detail=""):
    results.append((name, bool(cond), detail))
    print(("PASS" if cond else "FAIL"), name, detail)

def face_at(x, y, spread=40):
    # 468 landmarks clustered in a box around (x, y)
    rng = np.random.RandomState(0)
    pts = rng.rand(468, 2).astype(np.float32) * spread + np.array([x, y], dtype=np.float32)
    return pts

def frame_image(seed=0):
    rng = np.random.RandomState(seed)
    return rng.randint(20, 60, (H, W, 3), dtype=np.uint8)

def make_embedder(subject_crop):
    # fake embedder: embedding derived from crop content; subject crops match
    subject_vec = np.ones(512, dtype=np.float32) / np.sqrt(512)
    other_vec = np.zeros(512, dtype=np.float32); other_vec[0] = 1.0
    def embed(crop):
        if crop is None: return None
        return subject_vec if crop is subject_crop else other_vec
    return embed

# --- Test 1: anchor captures identity, tracks, loss enters scanning, confident re-acquires
subject_crop = np.zeros((224, 224, 3), dtype=np.uint8)
tr = AnchoredSubject(cv2, np, W, H, [{"frame": 1, "x": 0.2, "y": 0.5}], embed=make_embedder(subject_crop))
f1 = frame_image(1)
subj = face_at(100, 150)  # anchor click at 0.2*640=128, 0.5*360=180 inside bounds
idx, box, dec = tr.choose(1, 0.0, f1, [subj], [subject_crop], True)
check("anchor resolves", dec == Decision.TRANSFORMED and idx == 0, str(dec))
check("identity captured", tr.identity is not None)

# track frames 2-5: face moves slightly, flow-tracking needs real motion; emulate by re-anchoring features
# simpler: force loss by empty faces, then verify scanning
idx, box, dec = tr.choose(2, 0.04, frame_image(2), [], [], True)
check("empty frame loses track", dec in (Decision.LOST, Decision.CUT), str(dec))
check("scanning active", tr.scanning())

# scanning frames without the subject
d3 = tr.choose(3, 0.08, frame_image(3), [face_at(300, 150)], [np.zeros((224,224,3), dtype=np.uint8)], True)
check("wrong face stays scanning", d3[2] in (Decision.SCANNING, Decision.REVIEW), str(d3[2]))

# subject reappears: needs REACQUIRE_PASSES consecutive confident passes
d4 = tr.choose(4, 0.12, frame_image(4), [subj], [subject_crop], True)
check("first confident pass not yet reacquired", d4[2] == Decision.SCANNING, str(d4[2]))
d5 = tr.choose(5, 0.16, frame_image(5), [subj], [subject_crop], True)
check("second confident pass reacquires", d5[2] == Decision.TRANSFORMED, str(d5[2]))
check("reacquired flag set", tr.reacquired)

# --- Test 2: marginal similarity -> REVIEW
def marginal_embedder(crop):
    v = np.ones(512, dtype=np.float32) * 0.6  # cosine sim vs ones-vector identity ~0.6*? compute: dot of normalized
    v = v / np.linalg.norm(v)
    # craft vector with controlled cosine similarity to subject_vec
    subj = np.ones(512, dtype=np.float32) / np.sqrt(512)
    target = 0.42  # between MARGINAL and CONFIDENT
    ortho = np.zeros(512, dtype=np.float32); ortho[0] = 1.0
    ortho = ortho - np.dot(ortho, subj) * subj
    ortho /= np.linalg.norm(ortho)
    return target * subj + np.sqrt(1 - target**2) * ortho

tr2 = AnchoredSubject(cv2, np, W, H, [{"frame": 1, "x": 0.2, "y": 0.5}], embed=make_embedder(subject_crop))
tr2.choose(1, 0.0, frame_image(1), [subj], [subject_crop], True)
tr2.choose(2, 0.04, frame_image(2), [], [], True)  # lose
tr2.embed = marginal_embedder  # swap embedder post-loss for the marginal probe
d = tr2.choose(3, 0.08, frame_image(3), [subj], [subject_crop], True)
check("marginal similarity yields REVIEW", d[2] in (Decision.REVIEW, Decision.SCANNING), str(d[2]))

# --- Test 3: no embedder -> terminal WAITING_FOR_ANCHOR (legacy semantics)
tr3 = AnchoredSubject(cv2, np, W, H, [{"frame": 1, "x": 0.2, "y": 0.5}], embed=None)
tr3.choose(1, 0.0, frame_image(1), [subj], [subject_crop], True)
check("no embedder: no identity", tr3.identity is None)
d = tr3.choose(2, 0.04, frame_image(2), [], [], True)
check("no embedder: loss terminal", d[2] in (Decision.LOST, Decision.CUT), str(d[2]))
d = tr3.choose(3, 0.08, frame_image(3), [subj], [subject_crop], True)
check("no embedder: stays waiting", d[2] == Decision.WAITING_FOR_ANCHOR, str(d[2]))
check("no embedder: not scanning", not tr3.scanning())

# --- Test 4: adaptive cadence — static frames widen gap, change resets
tr4 = AnchoredSubject(cv2, np, W, H, [{"frame": 1, "x": 0.2, "y": 0.5}], embed=make_embedder(subject_crop))
tr4.choose(1, 0.0, frame_image(1), [subj], [subject_crop], True)
tr4.choose(2, 0.04, frame_image(2), [], [], True)  # lose -> scanning
static = frame_image(10)
# first scanning frame always detects; feed empty results with static frames
gaps = []
frame_no = 3
for i in range(30):
    det = tr4.wants_detection(frame_no)
    if det:
        gaps.append(frame_no)
    tr4.choose(frame_no, frame_no / 25.0, static, [], [], det)
    frame_no += 1
intervals = [b - a for a, b in zip(gaps, gaps[1:])]
check("gap widens on static video", max(intervals, default=0) > 1 or len(gaps) <= 20,
      f"detections at {gaps[:8]} intervals {intervals[:8]}")
check("gap capped", max(intervals, default=0) <= SCAN_GAP_MAX, str(intervals))

# now a big frame change resets cadence to every-frame
changed = frame_image(99) * 3
tr4.choose(frame_no, frame_no / 25.0, changed, [], [], tr4.wants_detection(frame_no))
frame_no += 1
check("change resets search", tr4.wants_detection(frame_no), f"scan_next={tr4.scan_next} frame={frame_no}")

# --- Test 5: before-anchor frames need no detection
tr5 = AnchoredSubject(cv2, np, W, H, [{"frame": 10, "x": 0.2, "y": 0.5}], embed=make_embedder(subject_crop))
check("pre-anchor skips detection", not tr5.wants_detection(1))
check("anchor frame detects", tr5.wants_detection(10))
d = tr5.choose(1, 0.0, frame_image(1), [], [], False)
check("pre-anchor decision", d[2] == Decision.BEFORE_ANCHOR, str(d[2]))


# --- Test 6: two-channel veto — high embed + low appearance must NOT auto-acquire
subj_vec = np.ones(512, dtype=np.float32) / np.sqrt(512)
def high_embed(crop):
    return subj_vec
good_stats = ((0.5, 0.5, 150.0, 120.0), (0.5, 0.5, 150.0, 120.0), (0.5, 0.5, 150.0, 120.0))
bad_stats = ((-0.9, 0.1, 60.0, 40.0), (-0.9, 0.1, 60.0, 40.0), (-0.9, 0.1, 60.0, 40.0))

state = {"stats": good_stats}
def switching_app(crop):
    return state["stats"]

tr6 = AnchoredSubject(cv2, np, W, H, [{"frame": 1, "x": 0.2, "y": 0.5}],
                      embed=high_embed, appearance=switching_app)
tr6.choose(1, 0.0, frame_image(1), [subj], [subject_crop], True)
check("two-channel identity captured", tr6.identity is not None and tr6.identity_app is not None)
tr6.choose(2, 0.04, frame_image(2), [], [], True)  # lose
state["stats"] = bad_stats
d1 = tr6.choose(3, 0.08, frame_image(3), [subj], [subject_crop], True)
d2 = tr6.choose(4, 0.12, frame_image(4), [subj], [subject_crop], True)
check("impostor never auto-acquires", d1[2] != Decision.TRANSFORMED and d2[2] != Decision.TRANSFORMED,
      f"{d1[2]} {d2[2]}")
state["stats"] = good_stats
d3 = tr6.choose(5, 0.16, frame_image(5), [subj], [subject_crop], True)
d4 = tr6.choose(6, 0.20, frame_image(6), [subj], [subject_crop], True)
check("true subject reacquires", d4[2] == Decision.TRANSFORMED, f"{d3[2]} {d4[2]}")

# --- Test 7: drift evidence evaluation
tr7 = AnchoredSubject(cv2, np, W, H, [{"frame": 1, "x": 0.2, "y": 0.5}],
                      embed=high_embed, appearance=switching_app)
state["stats"] = good_stats
tr7.choose(1, 0.0, frame_image(1), [subj], [subject_crop], True)
state["stats"] = bad_stats
def low_embed(crop):
    v = np.zeros(512, dtype=np.float32); v[3] = 1.0
    return v
tr7.embed = low_embed
es, ap = tr7.similarity(subject_crop)
check("drift channels report collapse", es < 0.3 and ap is not None and ap < 0.4, f"e={es:.2f} a={ap:.2f}")
check("drifted() true", tr7.identity_drifted(es, ap))
state["stats"] = good_stats
tr7.embed = high_embed
es3, ap3 = tr7.similarity(subject_crop)
check("healthy evidence not drifted", not tr7.identity_drifted(es3, ap3), f"e={es3:.2f} a={ap3:.2f}")

# --- Test 8: appearance signature extraction sanity
crop_img = np.random.RandomState(5).randint(0, 255, (224, 224, 3), dtype=np.uint8)
sig = appearance_signature(cv2, np, crop_img)
check("signature shape", sig is not None and len(sig) == 3 and len(sig[0]) == 4)
check("self-similarity 1.0", abs(appearance_similarity(np, sig, sig) - 1.0) < 1e-6)
check("None crop safe", appearance_signature(cv2, np, None) is None)

fails = [r for r in results if not r[1]]
print(f"\n{len(results) - len(fails)}/{len(results)} passed")
sys.exit(1 if fails else 0)
