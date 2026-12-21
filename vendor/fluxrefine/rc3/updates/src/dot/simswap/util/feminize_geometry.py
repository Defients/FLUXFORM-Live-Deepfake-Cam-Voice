#!/usr/bin/env python3
"""Geometric feminization post-warp for swapped faces.

Narrows the jawline, lifts the chin to a V-shape, and thins the neck via a
smooth, landmark-driven image warp applied AFTER the face swap.  This operates
in pixel space (not embedding space) so the effect is immediately and strongly
visible regardless of how the swap generator responded to identity-embedding
manipulation.

Performance: ``FeminizeGeometryWarper`` caches a lightweight MediaPipe FaceMesh
instance (video-streaming mode, no iris refinement) so the per-frame cost is a
single detection pass + one ``cv2.remap`` — no context creation overhead.

``align_midline`` is a separate correction: it slides the philtrum and mouth
under the nose. The nasal bridge and tip are not moved.
"""

from functools import lru_cache

import cv2
import numpy as np
_clip = np.core.umath.clip


@lru_cache(maxsize=16)
def _full_grid(h, w):
    grid = np.mgrid[:h, :w].astype(np.float32)
    grid.flags.writeable = False
    return grid

from dot.simswap.mediapipe.utils.mediapipe_landmarks import MediaPipeLandmarks
from dot.fluxscope import run_stage


# --- MediaPipe 468-point landmark indices -----------------------------------

LM_FACE_RIGHT = 234   # right edge of face (subject's right, image left)
LM_FACE_LEFT = 454    # left edge of face (subject's left, image right)
LM_CHIN = 152         # bottom of chin
LM_FOREHEAD = 10      # top of forehead
LM_NOSE_TIP = 4       # nose tip
LM_NOSE_BRIDGE = 6    # nasion / top of the nasal bridge
LM_NOSE_BASE = 2      # subnasale, top of the philtrum
LM_NOSE_LEFT = 98     # nose wing, subject's right
LM_NOSE_RIGHT = 327   # nose wing, subject's left
# Eye corners, used only to tell a turned head from a frontal one.
LM_EYE_OUTER_R = 33
LM_EYE_INNER_R = 133
LM_EYE_INNER_L = 362
LM_EYE_OUTER_L = 263
LM_UPPER_LIP = 0      # upper lip top center (philtrum meets the cupid's bow)
LM_LOWER_LIP = 17     # lower lip bottom center
LM_MOUTH_LEFT = 61    # mouth corner, subject's right
LM_MOUTH_RIGHT = 291  # mouth corner, subject's left
LM_RIGHT_JAW = 93     # right jaw angle
LM_LEFT_JAW = 323     # left jaw angle

# Lateral shift cap, as a fraction of the eye-to-eye distance. Kept small so
# the correction is a nudge on a frontal face, not a reshape.
MIDLINE_CAP_FRAC = 0.06
# Largest extra mouth-vs-nose slide, so the philtrum is not sheared wide.
_MAX_SHEAR_FRAC = 0.08
# Upper-lip center vs mouth-corner midpoint when choosing the mouth anchor.
_MOUTH_LIP_WEIGHT = 0.7
# EMA on the live shift: 0.4 new, 0.6 previous.
_EMA_NEW = 0.4
_EMA_PREV = 0.6

_LEFT_EYE = MediaPipeLandmarks.LEFT_EYE_OUTER
_RIGHT_EYE = MediaPipeLandmarks.RIGHT_EYE_OUTER


def _smoothstep(t):
    """Hermite smoothstep: 0 at t=0, 1 at t=1, smooth in between."""
    t = _clip(t, 0.0, 1.0)
    return t * t * (3.0 - 2.0 * t)


class FeminizeGeometryWarper:
    """Caches a FaceMesh instance and applies the jaw/chin/neck warp per frame.

    Create once (e.g. in ``SimswapOption.create_model``) and call ``warp()``
    on each swapped frame.  Reusing the FaceMesh context avoids the heavy
    per-frame setup cost that caused lag when a fresh instance was created
    on every call.
    """

    def __init__(self, min_detection_confidence=0.3):
        import mediapipe as mp
        self._face_mesh = mp.solutions.face_mesh.FaceMesh(
            static_image_mode=False,   # streaming mode: faster for video/cam
            max_num_faces=1,
            refine_landmarks=False,    # we only need jaw/chin, not iris
            min_detection_confidence=min_detection_confidence,
        )

    def get_landmarks(self, image):
        """Return 468-point pixel-space landmarks for the first face, or None."""
        h, w = image.shape[:2]
        result = self._face_mesh.process(cv2.cvtColor(image, cv2.COLOR_BGR2RGB))
        if not result.multi_face_landmarks:
            return None
        lm = result.multi_face_landmarks[0].landmark
        return np.array([[p.x * w, p.y * h] for p in lm], dtype=np.float32)

    def warp(
        self,
        image,
        jaw_narrow=0.0,
        neck_thin=0.0,
        chin_lift=0.0,
        face_compress=0.0,
        face_scale=0.0,
        cheek_blend=0.15,
        neck_extent_factor=1.8,
        landmarks=None,
    ):
        """Narrow jaw, lift chin, compress face vertically, and thin neck.

        Args:
            image (np.ndarray): BGR image with a visible face.
            jaw_narrow (float): Fraction to narrow the jaw at chin level
                (0.0=off, 0.10=10%).  Pushes jaw sides inward.
            neck_thin (float): Fraction to thin the neck below the chin.
            chin_lift (float): Fraction of the cheek-to-chin distance to pull
                the chin upward (0.0=off, 0.04=4%).  Kept SUBTLE to avoid
                an alien/pointy look.
            face_compress (float): Fraction to compress the face vertically
                toward its center, counteracting the perceptual stretching
                from jaw narrowing and bringing the mouth closer to the
                nose (0.0=off, 0.06=6%).
            face_scale (float): Uniform inward scale of the whole face toward
                its center — a smaller face on the same head reads younger
                (0.0=off, 0.05=5% smaller). Smooth elliptical falloff so the
                neck and background are untouched.
            cheek_blend (float): Blend region above cheekbones.
            neck_extent_factor (float): Neck effect reach below chin, as a
                multiple of face width.
            landmarks (np.ndarray, optional): Pre-computed 468-point
                landmarks in pixel space (shape (468, 2)).  If provided,
                skips the FaceMesh detection entirely.

        Returns:
            np.ndarray: Warped BGR image (same shape as input).
        """
        if (
            jaw_narrow <= 0.0
            and neck_thin <= 0.0
            and chin_lift <= 0.0
            and face_compress <= 0.0
            and face_scale <= 0.0
        ):
            return image

        if landmarks is not None:
            pts = landmarks
        else:
            pts = self.get_landmarks(image)
        if pts is None:
            return image

        h, w = image.shape[:2]

        # --- key facial geometry from landmarks ----------------------------
        face_right = pts[LM_FACE_RIGHT]
        face_left = pts[LM_FACE_LEFT]
        chin = pts[LM_CHIN]
        forehead = pts[LM_FOREHEAD]
        nose = pts[LM_NOSE_TIP]

        center_x = (face_right[0] + face_left[0]) / 2.0
        cheek_y = (face_right[1] + face_left[1]) / 2.0
        chin_y = chin[1]
        forehead_y = forehead[1]
        nose_y = nose[1]
        face_width = abs(face_left[0] - face_right[0])
        face_height = max(chin_y - forehead_y, 1.0)
        face_center_y = (forehead_y + chin_y) / 2.0

        if face_width < 20 or chin_y <= cheek_y:
            return image

        cheek_to_chin = max(chin_y - cheek_y, 1.0)
        start_y = cheek_y - cheek_blend * cheek_to_chin
        start_to_chin = max(chin_y - start_y, 1.0)
        neck_extent = face_width * neck_extent_factor

        # --- crop to face/neck region for speed ----------------------------
        # Include the forehead if face_compress or face_scale is active (they
        # affect the full face vertically).
        top_y = (
            min(start_y, forehead_y)
            if face_compress > 0.0 or face_scale > 0.0
            else start_y
        )
        margin = face_width * 0.6
        crop_x0 = int(max(0, center_x - face_width * 1.1 - margin))
        crop_x1 = int(min(w, center_x + face_width * 1.1 + margin))
        crop_y0 = int(max(0, top_y - margin))
        crop_y1 = int(min(h, chin_y + neck_extent + margin))
        crop_w = crop_x1 - crop_x0
        crop_h = crop_y1 - crop_y0
        if crop_w < 20 or crop_h < 20:
            return image
        crop_img = image[crop_y0:crop_y1, crop_x0:crop_x1]

        # --- build displacement field at low res, then upscale ------------
        # The warp is smooth (Gaussian + smoothstep), so computing the
        # displacement at 1/4 resolution and upscaling is visually identical
        # but ~16x faster for the field computation.
        DS = 4  # downsample factor
        sw, sh = max(crop_w // DS, 1), max(crop_h // DS, 1)
        xs = np.arange(sw, dtype=np.float32) * DS
        ys = np.arange(sh, dtype=np.float32) * DS
        x_grid, y_grid = np.meshgrid(xs, ys)

        # coordinates are relative to the crop origin
        abs_x = x_grid + crop_x0
        abs_y = y_grid + crop_y0
        dx = abs_x - center_x

        # vertical weight: 0 above start_y, ramps to 1 at chin, fades for neck
        v_weight = np.zeros_like(y_grid, dtype=np.float32)

        jaw_mask = (abs_y >= start_y) & (abs_y <= chin_y)
        if jaw_mask.any():
            t = (abs_y[jaw_mask] - start_y) / start_to_chin
            v_weight[jaw_mask] = _smoothstep(t)

        neck_mask = abs_y > chin_y
        if neck_mask.any():
            t = (abs_y[neck_mask] - chin_y) / neck_extent
            v_weight[neck_mask] = 1.0 - _smoothstep(t)

        # horizontal Gaussian falloff: confine the pinch to the face/neck area
        h_sigma = face_width * 0.55
        h_falloff = np.exp(-(dx ** 2) / (2.0 * h_sigma ** 2))

        # --- horizontal displacement: narrow jaw + thin neck ---------------
        jaw_weight = _clip(
            1.0 - (abs_y - chin_y) / (face_width * 0.25), 0, 1
        )
        narrow = jaw_narrow * jaw_weight + neck_thin * (1.0 - jaw_weight)
        displacement_x = narrow * v_weight * dx * h_falloff

        # --- vertical displacement: lift chin (subtle, wide falloff) -------
        # Wider horizontal falloff (0.42 vs old 0.28) so the lift is a gentle
        # curve, not a sharp alien point.
        displacement_y = np.zeros_like(y_grid, dtype=np.float32)
        if chin_lift > 0.0:
            chin_v = np.zeros_like(y_grid, dtype=np.float32)
            lift_band = cheek_to_chin * 0.6
            below_mask = (abs_y > chin_y) & (abs_y <= chin_y + lift_band)
            if below_mask.any():
                t = (abs_y[below_mask] - chin_y) / lift_band
                chin_v[below_mask] = 1.0 - _smoothstep(t)
            if jaw_mask.any():
                t = (abs_y[jaw_mask] - start_y) / start_to_chin
                chin_v[jaw_mask] = _smoothstep(t) ** 2

            h_sigma_chin = face_width * 0.42
            h_falloff_chin = np.exp(
                -(dx ** 2) / (2.0 * h_sigma_chin ** 2)
            )
            lift_amount = chin_lift * cheek_to_chin
            displacement_y = displacement_y - lift_amount * chin_v * h_falloff_chin

        # --- vertical displacement: compress face (fix stretching + mouth) --
        # Gently compress the face vertically toward its center.  This
        # counteracts the perceptual "stretched tall" effect from jaw
        # narrowing and brings the mouth closer to the nose (reducing the
        # space between nose and upper lip).  Extra weight in the nose-to-
        # chin region where the stretching is most visible.
        if face_compress > 0.0:
            dy = abs_y - face_center_y
            # full-face vertical Gaussian, confined to face width
            h_sigma_fc = face_width * 0.50
            h_falloff_fc = np.exp(-(dx ** 2) / (2.0 * h_sigma_fc ** 2))
            # vertical weight: 1 within the face, fading out above forehead
            # and below chin
            v_sigma = face_height * 0.45
            v_falloff_fc = np.exp(
                -((abs_y - face_center_y) ** 2) / (2.0 * v_sigma ** 2)
            )
            # extra compression weight in the nose-to-chin region (mid-lower
            # face) to specifically target the mouth spacing
            nose_to_chin = max(chin_y - nose_y, 1.0)
            mid_center = (nose_y + chin_y) / 2.0
            mid_weight = np.exp(
                -((abs_y - mid_center) ** 2) / (2.0 * (nose_to_chin * 0.35) ** 2)
            )
            compress_weight = v_falloff_fc * (0.5 + 0.5 * mid_weight)
            # proportional pull toward the face centre line: displacement is
            # zero AT the centre and grows with distance from it. np.sign(dy)
            # previously used here jumped across the centre line and left a
            # visible horizontal seam at nose level.
            displacement_y = displacement_y - face_compress * compress_weight * h_falloff_fc * dy

        # --- uniform face scale: shrink whole face toward its centre -------
        # A smaller face on the same head reads younger (baby proportions).
        # Elliptical Gaussian falloff confined to the face region so the neck
        # and background are untouched; displacement is ~0 at the crop edges.
        if face_scale > 0.0:
            dy_s = abs_y - face_center_y
            ell = np.exp(
                -(
                    (dx / (face_width * 0.65)) ** 2
                    + (dy_s / (face_height * 0.65)) ** 2
                )
            )
            displacement_x = displacement_x - face_scale * dx * ell
            displacement_y = displacement_y - face_scale * dy_s * ell

        # Taper displacement to exactly zero at the crop border so the warped
        # crop always pastes back seamlessly. Some fields (face_scale,
        # face_compress) leave a ~1-2px residual at interior crop edges that
        # would otherwise show as a faint seam.
        bx = np.minimum(x_grid, (sw - 1) * DS - x_grid)
        by = np.minimum(y_grid, (sh - 1) * DS - y_grid)
        border = np.minimum(bx, by) / max(0.08 * min(crop_w, crop_h), 1.0)
        border = _smoothstep(_clip(border, 0.0, 1.0))
        displacement_x = displacement_x * border
        displacement_y = displacement_y * border

        # Upscale the displacement fields to crop resolution and add them to an
        # exact full-res coordinate ramp. Resizing the composed map (ramp +
        # displacement) instead misaligns it by ~(DS-1)/2 px: under
        # cv2.resize's INTER_LINEAR convention low-res node j lands at output
        # position j*DS + (DS-1)/2, not j*DS. That constant offset made remap
        # shift the whole crop ~1.5px, leaving a visible seam/tear where the
        # crop is pasted back.
        if DS > 1:
            displacement_x = cv2.resize(displacement_x, (crop_w, crop_h),
                                        interpolation=cv2.INTER_LINEAR)
            displacement_y = cv2.resize(displacement_y, (crop_w, crop_h),
                                        interpolation=cv2.INTER_LINEAR)

        full_y, full_x = _full_grid(crop_h, crop_w)
        map_x = full_x + displacement_x
        map_y = full_y + displacement_y

        result_crop = cv2.remap(
            crop_img,
            map_x,
            map_y,
            interpolation=cv2.INTER_LINEAR,
            borderMode=cv2.BORDER_REFLECT_101,
        )

        # paste warped crop back into the full image
        result = image.copy()
        result[crop_y0:crop_y1, crop_x0:crop_x1] = result_crop
        return result

    def close(self):
        """Release the FaceMesh context."""
        if self._face_mesh is not None:
            self._face_mesh.close()
            self._face_mesh = None


# --- midline alignment -------------------------------------------------------
# Slides the nose onto the eye midline and the philtrum + mouth onto that
# same line. Applied to the swapped aligned crop, where the similarity
# transform has already frontalized the face, so "lateral" follows the
# eye line rather than the image x-axis.


class _ShiftEMA:
    """Smooth the two lateral shifts so a live camera does not flicker."""

    def __init__(self):
        self.nose = None
        self.mouth = None

    def reset(self):
        self.nose = None
        self.mouth = None

    def update(self, nose_move, mouth_move):
        if self.nose is None:
            self.nose = float(nose_move)
            self.mouth = float(mouth_move)
        else:
            self.nose = _EMA_PREV * self.nose + _EMA_NEW * float(nose_move)
            self.mouth = _EMA_PREV * self.mouth + _EMA_NEW * float(mouth_move)
        return self.nose, self.mouth


def _eye_frame(pts):
    """Eye midpoint, unit eye-axis, downward unit axis, and eye distance.

    Returns None when the eyes are too close to define a midline.
    """
    left = pts[_LEFT_EYE].mean(axis=0)
    right = pts[_RIGHT_EYE].mean(axis=0)
    eye_vec = right - left
    eye_dist = float(np.linalg.norm(eye_vec))
    if not np.isfinite(eye_dist) or eye_dist < 8.0:
        return None
    axis = eye_vec / eye_dist
    origin = (left + right) * 0.5
    # Perpendicular pointing from the eyes toward the nose (image y is down).
    down = np.array([axis[1], -axis[0]], dtype=np.float64)
    if float(np.dot(pts[LM_NOSE_TIP] - origin, down)) < 0.0:
        down = -down
    return origin, axis, down, eye_dist


def _lat(point, origin, axis):
    return float(np.dot(np.asarray(point, dtype=np.float64) - origin, axis))


def _ver(point, origin, down):
    return float(np.dot(np.asarray(point, dtype=np.float64) - origin, down))


def _pose_gate(pts, origin, axis, down, eye_dist):
    """1 when the head is frontal, 0 when it is turned.

    A turned face is supposed to have the nose and mouth off the 2D eye
    line. Pulling them back warps the midface, so the correction fades out
    as soon as the eyes foreshorten, the nose points off its own bridge, or
    (when the detector provides it) the two eyes sit at different depths.
    """
    gates = []
    xy = pts[:, :2]
    wr = float(np.linalg.norm(xy[LM_EYE_OUTER_R] - xy[LM_EYE_INNER_R]))
    wl = float(np.linalg.norm(xy[LM_EYE_OUTER_L] - xy[LM_EYE_INNER_L]))
    if max(wr, wl) >= 2.0:
        asym = abs(wr - wl) / max(wr, wl)
        gates.append(1.0 - float(_smoothstep((asym - 0.08) / 0.10)))
    if pts.shape[1] >= 3:
        zl = float(pts[_LEFT_EYE, 2].mean())
        zr = float(pts[_RIGHT_EYE, 2].mean())
        yaw_z = abs(zl - zr) / eye_dist
        gates.append(1.0 - float(_smoothstep((yaw_z - 0.06) / 0.12)))
    v_tip = _ver(xy[LM_NOSE_TIP], origin, down)
    v_br = _ver(xy[LM_NOSE_BRIDGE], origin, down)
    if 0.10 * eye_dist < v_br < v_tip:
        pointed = abs(
            _lat(xy[LM_NOSE_TIP], origin, axis) - _lat(xy[LM_NOSE_BRIDGE], origin, axis)
        ) / eye_dist
        gates.append(1.0 - float(_smoothstep((pointed - 0.07) / 0.08)))
    if not gates:
        return 1.0
    return float(min(gates))


def _feature_moves(pts, origin, axis, down, eye_dist, strength, pose_gate=1.0):
    """Nose and mouth content-shifts, in pixels along ``axis``.

    Positive shift moves content toward the positive eye axis. Both are
    clamped, and the mouth is not allowed to slide far past the nose: a
    large disagreement shears the philtrum until it looks swollen. Returns
    None when the landmarks are not a usable frontal arrangement.
    """
    nose_lat = _lat(pts[LM_NOSE_TIP], origin, axis)
    corner_mid = (pts[LM_MOUTH_LEFT] + pts[LM_MOUTH_RIGHT]) * 0.5
    mouth_anchor = (
        _MOUTH_LIP_WEIGHT * pts[LM_UPPER_LIP]
        + (1.0 - _MOUTH_LIP_WEIGHT) * corner_mid
    )
    mouth_lat = _lat(mouth_anchor, origin, axis)
    v_nose = _ver(pts[LM_NOSE_TIP], origin, down)
    v_base = _ver(pts[LM_NOSE_BASE], origin, down)
    v_lip = _ver(pts[LM_UPPER_LIP], origin, down)
    v_lipbot = _ver(pts[LM_LOWER_LIP], origin, down)
    if v_nose <= 0.12 * eye_dist or v_lip <= v_base:
        return None
    # The bridge, dorsum, and tip stay where they are. Sliding them toward
    # the eye line is what kinked the bridge. The mouth is brought under
    # the nose instead, and only by a small amount.
    cap = min(MIDLINE_CAP_FRAC, _MAX_SHEAR_FRAC) * eye_dist * float(pose_gate)
    scale = float(strength)
    gap = mouth_lat - nose_lat
    nose_move = 0.0
    mouth_move = float(_clip(-gap * scale, -cap, cap))
    wing = abs(
        _lat(pts[LM_NOSE_LEFT], origin, axis)
        - _lat(pts[LM_NOSE_RIGHT], origin, axis)
    )
    mouth_span = abs(
        _lat(pts[LM_MOUTH_LEFT], origin, axis)
        - _lat(pts[LM_MOUTH_RIGHT], origin, axis)
    )
    # Plateaus extend past the wings and the lip corners. The falloff then
    # sits in the cheek, not across the nose or the mouth, so those features
    # translate instead of swelling.
    nose_half = max(0.5 * wing + 0.05 * eye_dist, 0.24 * eye_dist)
    mouth_half = max(0.5 * mouth_span + 0.08 * eye_dist, 0.52 * eye_dist)
    return {
        "nose_lat": nose_lat,
        "mouth_lat": mouth_lat,
        "nose_move": nose_move,
        "mouth_move": mouth_move,
        "v_nose": v_nose,
        "v_base": v_base,
        "v_lip": v_lip,
        "v_lipbot": v_lipbot,
        "nose_half": nose_half,
        "mouth_half": mouth_half,
        "origin": origin,
        "axis": axis,
        "down": down,
        "eye_dist": eye_dist,
    }


def _midline_displacement(h, w, geom):
    """Sampling displacement (opposite of the content motion).

    Built on the full crop. The philtrum span is only a few dozen pixels, and
    a quarter-resolution field (fine for the jaw warp on a full frame) would
    quantize that blend and leave the groove off the nose. The crop is 224
    or 512, so the grid is cheap. Displacement is added to an exact coordinate
    ramp — the ramp itself is never resized, which is what shifted the jaw
    warp by about (DS-1)/2 px.
    """
    yg, xg = _full_grid(h, w)
    origin = geom["origin"]
    axis = geom["axis"]
    down = geom["down"]
    dx = xg - np.float32(origin[0])
    dy = yg - np.float32(origin[1])
    lat = dx * np.float32(axis[0]) + dy * np.float32(axis[1])
    ver = dx * np.float32(down[0]) + dy * np.float32(down[1])

    span = max(float(geom["v_lip"] - geom["v_base"]), 1.0)
    # 0 at the nose base, 1 at the upper lip. Clipped smoothstep, so the
    # nose block above the base stays on nose_move and the mouth below the
    # lip stays on mouth_move. The philtrum between them is the blend.
    t = _smoothstep((ver - np.float32(geom["v_base"])) / np.float32(span))
    center = (1.0 - t) * np.float32(geom["nose_lat"]) + t * np.float32(geom["mouth_lat"])
    half = (1.0 - t) * np.float32(geom["nose_half"]) + t * np.float32(geom["mouth_half"])
    move = (1.0 - t) * np.float32(geom["nose_move"]) + t * np.float32(geom["mouth_move"])

    ed = float(geom["eye_dist"])
    # Gentle, and outside the plateau, so the gradient never crosses the
    # philtrum or lips (that gradient was enlarging them). Above the nose
    # base, ``move`` is already 0, so the bridge is not displaced at all.
    margin = max(0.14 * ed, 4.0)
    lat_w = 1.0 - _smoothstep((np.abs(lat - center) - half) / np.float32(margin))

    lip_span = max(float(geom["v_lipbot"] - geom["v_lip"]), 0.12 * ed)
    fade_end = np.float32(float(geom["v_lipbot"]) + 0.55 * lip_span)
    fall = 1.0 - _smoothstep(
        (ver - np.float32(geom["v_lipbot"]))
        / np.maximum(fade_end - np.float32(geom["v_lipbot"]), np.float32(1.0))
    )
    # Content motion along the eye axis. Sampling displacement is the opposite:
    # cv2.remap reads map(dest) from the source, so a feature that should
    # appear at p + move must be sampled from p.
    shift = move * lat_w * fall
    disp_x = -shift * np.float32(axis[0])
    disp_y = -shift * np.float32(axis[1])

    bx = np.minimum(xg, (w - 1) - xg)
    by = np.minimum(yg, (h - 1) - yg)
    border = np.minimum(bx, by) / max(0.08 * min(h, w), 1.0)
    border = _smoothstep(_clip(border, 0.0, 1.0))
    disp_x = (disp_x * border).astype(np.float32)
    disp_y = (disp_y * border).astype(np.float32)
    return disp_x, disp_y


def align_midline(image, landmarks, strength=1.0, smoother=None, philtrum=None, lip=None, instrument_scope=None):
    """Slide the philtrum and mouth under the nose. The bridge is not moved.

    When ``philtrum`` is active, photometric refinement and the philtrum
    displacement share this function's single remap with the midline field.
    A zero philtrum leaves the previous midline behavior unchanged.

    Args:
        image (np.ndarray): BGR crop. Returned unchanged when ``strength`` is
            0, philtrum is off, or the landmarks cannot support a midline.
        landmarks (np.ndarray): 468x2 landmarks in crop pixels, measured on
            this image (the swapped face, not the pre-swap target).
        strength (float): 0 leaves the midline untouched, 1 applies the full
            clamped correction.
        smoother (_ShiftEMA, optional): Live-camera smoothing of the two
            shift amounts. Reset when this frame cannot be aligned.
        philtrum (PhiltrumParams, optional): PHILTRIX controls. None or all
            zeros is a no-op.

    Returns:
        np.ndarray: Warped BGR image, same shape as ``image``.
    """
    from dot.simswap.util.liptrix import lip_is_active
    from dot.simswap.util.philtrix import philtrum_is_active, refine_philtrum

    p_on = philtrum_is_active(philtrum)
    l_on = lip_is_active(lip)
    if image is None or (strength <= 0.0 and not p_on and not l_on):
        return image
    if landmarks is None:
        if smoother is not None:
            smoother.reset()
        return image
    pts = np.asarray(landmarks, dtype=np.float64)
    if pts.ndim != 2 or pts.shape[0] < 468 or pts.shape[1] < 2:
        if smoother is not None:
            smoother.reset()
        return image
    pts = pts[:468]
    if not np.isfinite(pts[:, :2]).all():
        if smoother is not None:
            smoother.reset()
        return image
    # Depth is optional. Drop a non-finite z column rather than aborting.
    if pts.shape[1] >= 3 and not np.isfinite(pts[:, 2]).all():
        pts = pts[:, :2]
    xy = pts[:, :2]
    frame = _eye_frame(xy)
    if frame is None:
        if smoother is not None:
            smoother.reset()
        return image
    pose = _pose_gate(pts, *frame)
    if pose < 0.05:
        if smoother is not None:
            smoother.reset()
        return image

    extra = None
    if strength > 0.0:
        geom = _feature_moves(xy, *frame, strength, pose_gate=pose)
        if geom is None and not p_on and not l_on:
            if smoother is not None:
                smoother.reset()
            return image
        if geom is not None:
            if smoother is not None:
                geom["nose_move"], geom["mouth_move"] = smoother.update(
                    geom["nose_move"], geom["mouth_move"]
                )
            if abs(geom["nose_move"]) > 1e-3 or abs(geom["mouth_move"]) > 1e-3:
                h, w = image.shape[:2]
                extra = run_stage(instrument_scope, "midline_geometry", _midline_displacement, h, w, geom)
    if not p_on and not l_on:
        if extra is None:
            return image
        disp_x, disp_y = extra
        h, w = image.shape[:2]
        full_y, full_x = _full_grid(h, w)
        return run_stage(
            instrument_scope, "midline_remap", cv2.remap,
            image,
            full_x + disp_x,
            full_y + disp_y,
            interpolation=cv2.INTER_LINEAR,
            borderMode=cv2.BORDER_REFLECT_101,
        )
    try:
        return refine_philtrum(
            image, xy, philtrum, pose_gate=pose, extra_disp=extra, lip=lip, instrument_scope=instrument_scope,
        )
    except Exception:
        if extra is None:
            return image
        disp_x, disp_y = extra
        h, w = image.shape[:2]
        full_y, full_x = _full_grid(h, w)
        return cv2.remap(
            image,
            full_x + disp_x,
            full_y + disp_y,
            interpolation=cv2.INTER_LINEAR,
            borderMode=cv2.BORDER_REFLECT_101,
        )


class MidlineAligner:
    """FaceMesh on the swapped crop plus EMA, for the live pipeline.

    Separate from the full-frame detector: that one tracks the camera frame,
    and calling it on a 224 crop would throw off its temporal state.
    """

    def __init__(self, min_detection_confidence=0.3):
        import mediapipe as mp
        self._face_mesh = mp.solutions.face_mesh.FaceMesh(
            static_image_mode=False,
            max_num_faces=1,
            refine_landmarks=False,
            min_detection_confidence=min_detection_confidence,
        )
        self._ema = {}
        # Observe-only KINETIC instrumentation: the mesh most recently
        # detected on the swapped crop, keyed by face index.  Measurement
        # consumers read it after apply(); it is None for a face whose latest
        # call did not produce a detection, never a stale reuse.
        self._last_pts = {}

    def reset(self):
        """Drop smoothed shifts. Used when the face disappears."""
        self._ema.clear()
        self._last_pts.clear()

    def close(self):
        if self._face_mesh is not None:
            self._face_mesh.close()
            self._face_mesh = None

    def _detect(self, image):
        if self._face_mesh is None:
            return None
        h, w = image.shape[:2]
        result = self._face_mesh.process(cv2.cvtColor(image, cv2.COLOR_BGR2RGB))
        if not result.multi_face_landmarks:
            return None
        lm = result.multi_face_landmarks[0].landmark
        if len(lm) < 468:
            return None
        return np.array(
            [[p.x * w, p.y * h, p.z * w] for p in lm[:468]], dtype=np.float64
        )

    def apply(self, image, strength=1.0, face_idx=0, philtrum=None, lip=None, eye_filter=None):
        """Align one swapped crop. Failed detection returns it unchanged."""
        from dot.simswap.util.liptrix import lip_is_active
        from dot.simswap.util.philtrix import philtrum_is_active
        if image is None or (
            strength <= 0.0
            and not philtrum_is_active(philtrum)
            and not lip_is_active(lip) and eye_filter is None
        ):
            return image
        smoother = self._ema.get(face_idx)
        if smoother is None:
            smoother = _ShiftEMA()
            self._ema[face_idx] = smoother
        scope = getattr(self, "fluxscope", None)
        pts = run_stage(scope, "mouth_facemesh", self._detect, image)
        if pts is None:
            self._last_pts.pop(face_idx, None)
        else:
            self._last_pts[face_idx] = pts
        if eye_filter is not None:
            image = eye_filter(image, pts)
        if pts is None:
            smoother.reset()
            if philtrum is not None and philtrum.debug:
                philtrum.debug_view = {"confidence": 0.0, "atten": 0.0, "preview": None,
                                       "influence_max": 0.0, "photo_max": 0.0, "disp_max": 0.0}
            return image
        return run_stage(
            scope, "mouth_align_total", align_midline,
            image, pts, strength=strength, smoother=smoother,
            philtrum=philtrum, lip=lip, instrument_scope=scope,
        )
