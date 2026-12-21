"""CHRONOTRIX subject tracking for the isolated visual worker (Python 3.8)."""

from enum import IntEnum
import math
import struct


FRAME_REQUEST = struct.Struct("<Id")
FRAME_REPLY = struct.Struct("<IB")
MAX_ANCHORS = 32
MAX_FACES = 4


class Decision(IntEnum):
    SOURCE = 0
    TRANSFORMED = 1
    BEFORE_ANCHOR = 2
    INVALID_ANCHOR = 3
    CUT = 4
    LOST = 5
    AMBIGUOUS = 6
    UNVERIFIED = 7
    WAITING_FOR_ANCHOR = 8
    SCANNING = 9
    REVIEW = 10


# Two-channel identity evidence, calibrated against pipeline-exact measurements
# (tests/generated/subject-logic/calibrate3.py + appmeasure2.py):
#
#   pair                              embed   appearance
#   same cartoon face, perturbed      >= .94  >= .79
#   same real face, perturbed         >= .96  >= .96
#   cartoon vs similar cartoon         .90    .36
#   cartoon vs real                  -.10     .81
#   real vs similar real               .45    .94
#
# ArcFace alone cannot separate look-alike stylized characters (.90!), and
# appearance alone cannot separate look-alike real people (.94) — but each
# channel vetoes what the other misses, so CONFIDENT requires BOTH. Marginal
# evidence is surfaced as REVIEW rather than risking a wrong-person swap.
# Drift uses a looser floor: either channel collapsing means the flow tracker
# has jumped faces, because pose/expression variation never collapses both.
IDENTITY_EMBED_CONFIDENT = 0.55
IDENTITY_APP_CONFIDENT = 0.6
IDENTITY_EMBED_MARGINAL = 0.35
IDENTITY_APP_MARGINAL = 0.45
IDENTITY_DRIFT_EMBED = 0.3
IDENTITY_DRIFT_APP = 0.4
# Re-acquisition requires this many consecutive detection passes at or above
# CONFIDENT so a single-frame flash can never resurrect a track.
REACQUIRE_PASSES = 2
# Drift requires consecutive failures so a blink or occlusion frame cannot
# tear down a healthy track.
DRIFT_PASSES = 2
# Scanning detection cadence bounds: static scenes widen the search gap up to
# SCAN_GAP_MAX frames; any meaningful frame change resets the search to every
# frame. SCAN_CHANGE is the mean 32x18-thumbnail absolute difference above
# which a frame counts as changed.
SCAN_GAP_MAX = 8
SCAN_CHANGE = 8.0


def parse_anchors(rows, max_frames):
    if len(rows) > MAX_ANCHORS:
        raise ValueError("A render can have up to 32 explicit subject anchors.")
    anchors = []
    for frame_number, x, y in rows:
        try:
            frame_number, x, y = int(frame_number), float(x), float(y)
        except (TypeError, ValueError) as error:
            raise ValueError("A subject anchor needs a frame number and coordinates from 0 to 1.") from error
        if not (1 <= frame_number <= max_frames and 0 <= x < 1 and 0 <= y < 1):
            raise ValueError("A subject anchor needs a valid frame number and coordinates from 0 to 1.")
        anchors.append({"frame": frame_number, "x": x, "y": y})
    anchors.sort(key=lambda anchor: anchor["frame"])
    if len({anchor["frame"] for anchor in anchors}) != len(anchors):
        raise ValueError("Choose a single subject on each anchor frame.")
    return anchors


def overlaps(a, b):
    return min(a[2], b[2]) > max(a[0], b[0]) and min(a[3], b[3]) > max(a[1], b[1])


# Regional appearance signature geometry. FFHQ-aligned crops place the face in
# a consistent frame, so fixed regions carry semantic meaning: crown captures
# hair color, the eye strip captures eye color and makeup, the face center
# captures skin tone. These are the features that distinguish look-alike
# stylized characters where structural embeddings fail.
APPEARANCE_REGIONS = (("crown", .02, .22, .25, .75, 2.0),
                      ("eyes", .38, .52, .2, .8, 1.5),
                      ("face", .35, .8, .25, .75, 1.0))


def appearance_signature(cv, np, crop):
    """Per-region circular-hue + saturation/value statistics of an aligned
    crop. Returns a compact tuple or None for an unusable crop. Calibrated in
    tests/generated/subject-logic/appmeasure2.py."""
    if crop is None or crop.ndim != 3 or crop.shape[0] < 32 or crop.shape[1] < 32:
        return None
    hsv = cv.cvtColor(crop, cv.COLOR_BGR2HSV).astype(np.float32)
    height, width = hsv.shape[:2]
    stats = []
    for _, y0, y1, x0, x1, _ in APPEARANCE_REGIONS:
        region = hsv[int(height * y0):int(height * y1), int(width * x0):int(width * x1)]
        if region.size == 0:
            return None
        hh, ss, vv = region[:, :, 0], region[:, :, 1], region[:, :, 2]
        saturated = ss > 40
        if np.count_nonzero(saturated) > 20:
            angles = hh[saturated] * 2 * np.pi / 180.0
            hue = float(np.mean(np.sin(angles))), float(np.mean(np.cos(angles)))
        else:
            hue = 0.0, 0.0
        stats.append((hue[0], hue[1], float(np.mean(ss)), float(np.mean(vv))))
    return tuple(stats)


def appearance_similarity(np, a, b):
    if a is None or b is None or len(a) != len(b):
        return None
    total = weight = 0.0
    for index, (_, _, _, _, _, w) in enumerate(APPEARANCE_REGIONS):
        sa, sb = a[index], b[index]
        na = (sa[0] ** 2 + sa[1] ** 2) ** .5
        nb = (sb[0] ** 2 + sb[1] ** 2) ** .5
        # Circular hue agreement, normalized: identical directions score 0
        # distance regardless of resultant length. Two fully desaturated
        # (achromatic) regions carry no hue evidence and count as neutral.
        cos_h = (sa[0] * sb[0] + sa[1] * sb[1]) / (na * nb) if na > 1e-6 and nb > 1e-6 else 1.0
        hue_d = (1.0 - cos_h) / 2.0
        sat_d = abs(sa[2] - sb[2]) / 255.0
        val_d = abs(sa[3] - sb[3]) / 255.0
        total += w * max(0.0, 1.0 - hue_d - sat_d * .5 - val_d * .5)
        weight += w
    return total / weight if weight else None


def identity_confident(embed_sim, app_sim, has_app_channel):
    """Conjunctive two-channel verdict shared by the tracker, the pre-render
    check and the post-render audit. Both channels must confirm when both
    exist; a missing appearance channel degrades to embedding-only evidence
    (test and fallback mode)."""
    if embed_sim is None or embed_sim < IDENTITY_EMBED_CONFIDENT:
        return False
    if has_app_channel:
        return app_sim is not None and app_sim >= IDENTITY_APP_CONFIDENT
    return True


def identity_marginal(embed_sim, app_sim, has_app_channel):
    if embed_sim is None or embed_sim < IDENTITY_EMBED_MARGINAL:
        return False
    if has_app_channel:
        return app_sim is not None and app_sim >= IDENTITY_APP_MARGINAL
    return True


def identity_verdict(embed_sim, app_sim, has_app_channel):
    if identity_confident(embed_sim, app_sim, has_app_channel):
        return "confident"
    if identity_marginal(embed_sim, app_sim, has_app_channel):
        return "marginal"
    return "missing"


class AnchoredSubject:
    # Landmark IDs distributed across lightly articulated areas of the face.
    FEATURES = [1, 6, 10, 33, 133, 152, 168, 197, 234, 263, 362, 454]

    def __init__(self, cv, np, width, height, anchors, embed=None, appearance=None):
        self.cv, self.np = cv, np
        self.width, self.height = width, height
        scale = min(1.0, 640.0 / max(width, height))
        self.flow_size = max(1, round(width * scale)), max(1, round(height * scale))
        self.flow_scale = np.array([self.flow_size[0] / width, self.flow_size[1] / height], dtype=np.float32)
        self.anchors = {anchor["frame"]: anchor for anchor in anchors}
        # embed(crop_bgr) -> normalized identity vector; appearance(crop_bgr)
        # -> regional color signature. Either may be None, in which case the
        # channel is ignored — but with no embedder at all the tracker keeps
        # the original terminal-loss semantics because re-acquisition can
        # never be identity-verified.
        self.embed = embed
        self.appearance = appearance
        self.identity = None
        self.identity_app = None
        self.track = 0
        self.gray = self.features = self.thumb = self.time = None
        # Scanning (post-loss identity search) state.
        self.scan_gap = 1
        self.scan_next = 0
        self.scan_thumb = None
        self.match_run = 0
        self.drift_run = 0
        # Set for exactly one frame when scanning re-acquires the subject, so
        # the render loop can restart temporal effect histories — they went
        # stale while untransformed frames passed through.
        self.reacquired = False

    def lose(self):
        self.gray = self.features = self.thumb = self.time = None
        self.drift_run = 0

    def scanning(self):
        # True when the subject was anchored and lost, and an identity
        # embedding exists to search for. Without an embedding there is no
        # safe re-acquisition, so loss stays terminal exactly as before.
        return self.track > 0 and self.features is None and self.identity is not None

    def wants_detection(self, frame_number):
        # Tracking consumes the aligned crop of the subject every frame, so
        # detection can never skip while a track is live. Before the first
        # anchor there is nothing to search for. In scanning the gap adapts:
        # frames that barely change reuse the previous search outcome, and any
        # meaningful change falls back to every-frame searching.
        if frame_number in self.anchors or self.features is not None:
            return True
        if not self.scanning():
            return False
        return frame_number >= self.scan_next

    def similarity(self, crop):
        """(embed_sim, appearance_sim) against the anchored identity.
        Either channel may be None when its extractor or signature is
        unavailable; None means no evidence, never a match."""
        if crop is None or self.identity is None:
            return None, None
        embed_sim = app_sim = None
        if self.embed is not None:
            probe = self.embed(crop)
            if probe is not None:
                embed_sim = float(self.np.dot(probe.reshape(-1), self.identity.reshape(-1)))
        if self.appearance is not None and self.identity_app is not None:
            stats = self.appearance(crop)
            if stats is not None:
                app_sim = appearance_similarity(self.np, stats, self.identity_app)
        return embed_sim, app_sim

    def identity_confident(self, embed_sim, app_sim):
        return identity_confident(embed_sim, app_sim, self.identity_app is not None)

    def identity_marginal(self, embed_sim, app_sim):
        return identity_marginal(embed_sim, app_sim, self.identity_app is not None)

    def identity_drifted(self, embed_sim, app_sim):
        # Either channel collapsing is evidence the tracked face is no longer
        # the subject; pose and expression never collapse both channels at
        # once, but a wrong face collapses at least one in every calibrated
        # pair. A missing channel simply yields no evidence from it.
        embed_low = embed_sim is not None and embed_sim < IDENTITY_DRIFT_EMBED
        app_low = (self.identity_app is not None and app_sim is not None and
                   app_sim < IDENTITY_DRIFT_APP)
        return embed_low or app_low

    def capture_identity(self, crop):
        if self.embed is None or crop is None:
            self.identity = self.identity_app = None
            return
        probe = self.embed(crop)
        self.identity = None if probe is None else probe.reshape(-1).copy()
        if self.appearance is not None and self.identity is not None:
            self.identity_app = self.appearance(crop)
        else:
            self.identity_app = None

    def bounds(self, points):
        low, high = points.min(axis=0), points.max(axis=0)
        width, height = high - low
        return (max(0, math.floor(low[0] - width * .12)), max(0, math.floor(low[1] - height * .12)),
                min(self.width, math.ceil(high[0] + width * .12)),
                min(self.height, math.ceil(high[1] + height * .12)))

    def follow(self, gray, faces):
        np, cv = self.np, self.cv
        points = self.features.reshape(-1, 1, 2)
        forward, forward_ok, _ = cv.calcOpticalFlowPyrLK(self.gray, gray, points, None, winSize=(17, 17), maxLevel=2)
        if forward is None or forward_ok is None or not np.isfinite(forward).all():
            return None, Decision.LOST
        reverse, reverse_ok, _ = cv.calcOpticalFlowPyrLK(gray, self.gray, forward, None, winSize=(17, 17), maxLevel=2)
        if reverse is None or reverse_ok is None:
            return None, Decision.LOST
        roundtrip = np.linalg.norm((reverse - points).reshape(-1, 2), axis=1)
        valid = forward_ok.ravel().astype(bool) & reverse_ok.ravel().astype(bool) & (roundtrip <= 1.5)
        if np.count_nonzero(valid) < 7:
            return None, Decision.LOST
        expected = forward.reshape(-1, 2)[valid]
        extent = max(14.0, float(np.ptp(self.features, axis=0).max()))
        matches = []
        for index, face in enumerate(faces):
            if face is None:
                continue
            features = face[self.FEATURES] * self.flow_scale
            extent_ratio = float(np.ptp(features, axis=0).max()) / extent
            distance = np.linalg.norm(features[valid] - expected, axis=1)
            if .65 <= extent_ratio <= 1.55 and np.median(distance) <= max(2.5, .11 * extent):
                matches.append(index)
        if len(matches) != 1:
            return None, Decision.AMBIGUOUS if matches else Decision.LOST
        return matches[0], Decision.TRANSFORMED

    def scan(self, frame_number, timestamp, image, thumb, faces, crops, detected):
        # Post-loss identity search. Frames pass untransformed while the
        # subject is missing; a strong, persistent embedding match re-acquires
        # the track automatically, a marginal one is surfaced for review.
        np, cv = self.np, self.cv
        change = None if self.scan_thumb is None else float(np.mean(np.abs(self.scan_thumb - thumb)))
        self.scan_thumb = thumb
        if change is not None and change > SCAN_CHANGE:
            # Content moved: the subject may be re-entering right now, so the
            # search runs every frame until the scene settles again.
            self.scan_gap = 1
            self.scan_next = frame_number + 1
        elif detected:
            self.scan_gap = min(self.scan_gap * 2, SCAN_GAP_MAX)
            self.scan_next = frame_number + self.scan_gap
        if not detected or not faces:
            return None, None, Decision.SCANNING

        gray = cv.cvtColor(cv.resize(image, self.flow_size, interpolation=cv.INTER_AREA), cv.COLOR_BGR2GRAY)
        best = None  # (embed_sim, app_sim, index, box)
        for index, face in enumerate(faces):
            if face is None or not np.isfinite(face).all():
                continue
            crop = crops[index] if crops is not None and index < len(crops) else None
            embed_sim, app_sim = self.similarity(crop)
            if embed_sim is None:
                continue
            if best is None or embed_sim > best[0]:
                best = (embed_sim, app_sim, index, self.bounds(face))
        if best is None or not self.identity_marginal(best[0], best[1]):
            self.match_run = 0
            return None, None, Decision.SCANNING
        embed_sim, app_sim, best_index, best_box = best
        if not self.identity_confident(embed_sim, app_sim):
            self.match_run = 0
            return None, None, Decision.REVIEW
        boxes = [self.bounds(face) if face is not None else None for face in faces]
        if any(i != best_index and other is not None and overlaps(best_box, other)
               for i, other in enumerate(boxes)):
            # Crowded overlapping faces are never auto-re-acquired; the search
            # continues rather than risking a wrong-person swap.
            self.match_run = 0
            return None, None, Decision.SCANNING
        self.match_run += 1
        if self.match_run < REACQUIRE_PASSES:
            # A candidate is on screen: confirm on the very next frame rather
            # than after a widened static-scene gap.
            self.scan_gap = 1
            self.scan_next = frame_number + 1
            return None, None, Decision.SCANNING
        features = faces[best_index][self.FEATURES] * self.flow_scale
        if float(np.ptp(features, axis=0).max()) < 14 or best_box[2] <= best_box[0] or best_box[3] <= best_box[1]:
            self.match_run = 0
            return None, None, Decision.SCANNING
        self.gray, self.features, self.thumb, self.time = gray, features, thumb, timestamp
        self.match_run = self.drift_run = 0
        self.reacquired = True
        return best_index, best_box, Decision.TRANSFORMED

    def choose(self, frame_number, timestamp, image, faces, crops=None, detected=True):
        anchor = self.anchors.get(frame_number)
        if anchor:
            self.track = frame_number  # Stable across detector order changes and recovery.
            self.lose()
            self.identity = self.identity_app = None
        elif self.features is None:
            if self.track == 0:
                return None, None, Decision.BEFORE_ANCHOR
            np, cv = self.np, self.cv
            thumb = cv.resize(image, (32, 18), interpolation=cv.INTER_AREA).astype(np.int16)
            if self.identity is None:
                return None, None, Decision.WAITING_FOR_ANCHOR
            return self.scan(frame_number, timestamp, image, thumb, faces, crops, detected)
        if len(faces) >= MAX_FACES:
            self.lose()
            return None, None, Decision.AMBIGUOUS

        np, cv = self.np, self.cv
        thumb = cv.resize(image, (32, 18), interpolation=cv.INTER_AREA).astype(np.int16)
        if self.thumb is not None and (timestamp - self.time > .5 or np.mean(np.abs(self.thumb - thumb)) > 28):
            self.lose()
            return None, None, Decision.CUT
        gray = cv.cvtColor(cv.resize(image, self.flow_size, interpolation=cv.INTER_AREA), cv.COLOR_BGR2GRAY)
        boxes = []
        for face in faces:
            if face is None or not np.isfinite(face).all():
                self.lose()
                return None, None, Decision.AMBIGUOUS
            boxes.append(self.bounds(face))
        if anchor:
            x, y = anchor["x"] * self.width, anchor["y"] * self.height
            hits = [i for i, (x0, y0, x1, y1) in enumerate(boxes) if x0 <= x < x1 and y0 <= y < y1]
            index, decision = (hits[0], Decision.TRANSFORMED) if len(hits) == 1 else (None, Decision.INVALID_ANCHOR)
        else:
            index, decision = self.follow(gray, faces) if faces else (None, Decision.LOST)
        if index is None:
            self.lose()
            return None, None, decision
        box = boxes[index]
        if any(other != index and overlaps(box, other_box) for other, other_box in enumerate(boxes)):
            self.lose()
            return None, None, Decision.AMBIGUOUS
        features = faces[index][self.FEATURES] * self.flow_scale
        if float(np.ptp(features, axis=0).max()) < 14 or box[2] <= box[0] or box[3] <= box[1]:
            self.lose()
            return None, None, Decision.LOST
        # Identity capture and verification. The anchor frame establishes the
        # two-channel identity signature every later frame is compared
        # against; tracked frames are verified so a flow-tracker jump to a
        # wrong face is caught within DRIFT_PASSES consecutive alarmed frames
        # rather than swapping the wrong person for the rest of the take.
        crop = crops[index] if crops is not None and index < len(crops) else None
        if anchor and crop is not None:
            self.capture_identity(crop)
        elif self.identity is not None:
            embed_sim, app_sim = self.similarity(crop)
            if embed_sim is not None:
                self.drift_run = self.drift_run + 1 if self.identity_drifted(embed_sim, app_sim) else 0
                if self.drift_run >= DRIFT_PASSES:
                    self.lose()
                    return None, None, Decision.SCANNING
        self.gray, self.features, self.thumb, self.time = gray, features, thumb, timestamp
        return index, box, Decision.TRANSFORMED

    def limit_to_subject(self, original, changed, box):
        np = self.np
        x0, y0, x1, y1 = box
        width, height = x1 - x0, y1 - y0
        feather = max(2, round(min(width, height) * .09))
        x = np.arange(width)
        y = np.arange(height)
        edge = np.minimum(np.minimum(y, height - 1 - y)[:, None], np.minimum(x, width - 1 - x)[None, :])
        alpha = np.minimum(edge / feather, 1).astype(np.float32)[:, :, None]
        result = original.copy()
        source = original[y0:y1, x0:x1].astype(np.float32)
        result[y0:y1, x0:x1] = np.rint(source + (changed[y0:y1, x0:x1] - source) * alpha).astype(np.uint8)
        return result
