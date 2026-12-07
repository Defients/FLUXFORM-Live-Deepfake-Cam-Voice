"""Bounded complexion pass with eyelid, brow, lip and nostril protection."""

import cv2
import numpy as np

from .geometry import OVAL, landmarks_checked


PROTECTED = (
    (33, 133, 159, 145, 160, 144, 161, 163, 158, 153, 157, 154),
    (362, 263, 386, 374, 385, 380, 387, 373, 388, 390, 384, 381),
    (70, 63, 105, 66, 107, 46, 53, 52, 65, 55),
    (336, 296, 334, 293, 300, 285, 295, 282, 283, 276),
    (61, 0, 291, 17, 185, 409, 375, 146, 84, 314),
    (98, 97, 2, 326, 327, 164),
)


def apply(frame, points, values):
    if not values:
        return frame
    lo, hi = landmarks_checked(points, frame.shape)
    x0, y0 = np.floor(lo).astype(int)
    x1, y1 = np.ceil(hi).astype(int)+1
    roi = frame[y0:y1, x0:x1]
    height, width = roi.shape[:2]
    # Masks are rasterized at reduced resolution and feathered before upsampling.
    dw, dh = max(12, width//3), max(12, height//3)
    coords = np.rint((points-(x0, y0))*(dw/width, dh/height)).astype(np.int32)
    mask = np.zeros((dh, dw), dtype=np.uint8)
    detail = mask.copy()
    cv2.fillConvexPoly(mask, cv2.convexHull(coords[list(OVAL)]), 255)
    for polygon in PROTECTED:
        cv2.fillConvexPoly(detail, cv2.convexHull(coords[list(polygon)]), 255)
    # Keep the contour inside the facial silhouette, even at high slider values.
    inset = 5 + 2*int(max(0., -values.get('contour_softness', 0.))*3)
    mask = cv2.erode(mask, np.ones((inset, inset), dtype=np.uint8), borderType=cv2.BORDER_CONSTANT, borderValue=0)
    detail = cv2.dilate(detail, np.ones((3, 3), dtype=np.uint8))
    feather = 5+2*int(max(0., values.get('contour_softness', 0.))*3)
    mask = cv2.GaussianBlur(mask, (feather, feather), 0, borderType=cv2.BORDER_CONSTANT)
    alpha = cv2.resize(cv2.bitwise_and(mask, cv2.bitwise_not(detail)), (width, height))
    alpha[[0, -1], :] = 0
    alpha[:, [0, -1]] = 0
    brightness = values.get('brightness', 0.)*23
    contrast = .22*values.get('contrast', 0.)
    uniform = values.get('uniformity', 0.)
    texture = values.get('texture_preservation', 0.)
    if contrast or uniform or texture:
        lum = cv2.cvtColor(roi, cv2.COLOR_BGR2GRAY)
        delta = cv2.addWeighted(lum, contrast, lum, 0, brightness-128*contrast, dtype=cv2.CV_32F)
    else:
        delta = np.full((height, width), brightness, dtype=np.float32)
    if uniform or texture:
        low = cv2.GaussianBlur(lum, (9, 9), 1.8)
        preserve = .40*uniform-.30*texture
        delta += cv2.addWeighted(low, preserve, lum, -preserve, 0, dtype=cv2.CV_32F)
    under_eye = values.get('under_eye', 0.)
    if under_eye:
        shade = np.zeros((dh, dw), np.uint8)
        for a, b, lower in ((33, 133, 145), (362, 263, 374)):
            span = max(2, round(np.linalg.norm(coords[a]-coords[b])*.43))
            center = tuple(coords[lower]+(0, max(2, span//2)))
            cv2.ellipse(shade, center, (span, max(2, span//2)), 0, 0, 360, 255, -1)
        shade = cv2.resize(cv2.GaussianBlur(shade, (7, 7), 0), (width, height))
        delta = cv2.addWeighted(delta, 1, shade, 14*under_eye/255, 0, dtype=cv2.CV_32F)
    output = frame.copy()
    warmth = 8*values.get('warmth', 0.)/255
    redness = 16*values.get('redness', 0.)/255
    delta = cv2.multiply(delta, alpha, scale=1/255, dtype=cv2.CV_32F)
    if warmth or redness:
        blue = cv2.addWeighted(delta, 1, alpha, -warmth, 0, dtype=cv2.CV_32F)
        green = cv2.addWeighted(delta, 1, alpha, -.45*redness, 0, dtype=cv2.CV_32F)
        red = cv2.addWeighted(delta, 1, alpha, warmth+redness, 0, dtype=cv2.CV_32F)
        delta = cv2.merge((blue, green, red))
    else:
        delta = cv2.cvtColor(delta, cv2.COLOR_GRAY2BGR)
    cv2.add(roi, delta, dst=output[y0:y1, x0:x1], dtype=cv2.CV_8U)
    return output
