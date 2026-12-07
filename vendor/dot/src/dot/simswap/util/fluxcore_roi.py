"""FLUXCORE 03: conservative single-face bounds for ROI compositing."""
from functools import lru_cache
import numpy as np

@lru_cache(maxsize=4)
def validity_plane(height, width):
    # Read-only: OpenCV warpAffine consumes but does not mutate its source.
    result = np.ones((height, width), dtype=np.float32)
    result.flags.writeable = False
    return result


def roi_bounds(mat, crop_size, frame_shape):
    """Return x0,y0,x1,y1 or None. mat maps frame to aligned crop.

    Include the entire bilinear-support rectangle plus a conservative
    16-pixel halo for mask feathering and numerical boundary differences.
    Never crop away camera validity information (the caller retains it).
    """
    h, w = frame_shape[:2]
    a = np.asarray(mat, dtype=np.float64)
    if a.shape != (2, 3) or not np.isfinite(a).all() or min(h,w,crop_size) < 16:
        return None
    try:
        inv = np.linalg.inv(np.vstack((a, [0., 0., 1.])))
    except np.linalg.LinAlgError:
        return None
    if not np.isfinite(inv).all():
        return None
    lo, hi = -2., float(crop_size) + 1.
    corners = np.array([[lo,lo,1.],[hi,lo,1.],[lo,hi,1.],[hi,hi,1.]])
    p = corners @ inv[:2].T
    if not np.isfinite(p).all():
        return None
    x0 = max(0, min(w, int(np.floor(p[:,0].min())) - 16))
    y0 = max(0, min(h, int(np.floor(p[:,1].min())) - 16))
    x1 = max(0, min(w, int(np.ceil(p[:,0].max())) + 17))
    y1 = max(0, min(h, int(np.ceil(p[:,1].max())) + 17))
    # Tiny/large/offscreen bounds are safer and/or faster on the old path.
    if min(x1-x0,y1-y0) < 16 or (x1-x0)*(y1-y0) >= .85*h*w:
        return None
    return x0,y0,x1,y1


def bucket_bounds(bounds, frame_shape, step=128):
    """Expand a conservative ROI into one of a small set of tensor shapes.

    Translate the bucket inward at frame edges instead of shrinking it.
    Never exclude any pixel in the original ROI. Fall back for large ROIs.
    """
    if bounds is None:
        return None
    h, w = frame_shape[:2]
    x0, y0, x1, y1 = bounds
    if not (0 <= x0 < x1 <= w and 0 <= y0 < y1 <= h):
        return None
    bw = min(w, ((x1-x0+step-1)//step)*step)
    bh = min(h, ((y1-y0+step-1)//step)*step)
    if bw*bh >= .85*h*w:
        return None
    left = max(0, min(w-bw, x0-(bw-(x1-x0))//2))
    top = max(0, min(h-bh, y0-(bh-(y1-y0))//2))
    return left, top, left+bw, top+bh
