"""Opt-in FLUXDETAIL crop reconstruction; no source-face pixels or model changes."""
import os
from functools import lru_cache
import torch
import torch.nn.functional as F

MODE = os.environ.get('DOT_FLUXDETAIL_MODE', 'off').lower()
if MODE not in ('off', 'resample', 'detail'):
    raise ValueError('Invalid DOT_FLUXDETAIL_MODE: ' + MODE)


def resize_crop(t, crop_size):
    """CHW float RGB, same resize convention on host and GPU parity routes."""
    if tuple(t.shape[-2:]) == (crop_size, crop_size):
        return t
    if MODE == 'off':
        return F.interpolate(t[None], (crop_size, crop_size), mode='bilinear', align_corners=False)[0]
    return F.interpolate(t[None], (crop_size, crop_size), mode='bicubic', align_corners=False)[0].clamp(0., 1.)


@lru_cache(maxsize=8)
def _weight(h, w, device, dtype):
    y = torch.linspace(-1., 1., h, device=device, dtype=dtype)[:, None]
    x = torch.linspace(-1., 1., w, device=device, dtype=dtype)[None, :]
    # Conservative interior crop ellipse; zero at outer boundaries. Not a semantic face mask.
    r2 = (x / .70).square() + ((y + .06) / .78).square()
    v = ((1. - r2) / .45).clamp(0., 1.)
    return v.square() * (3. - 2. * v)


def detail_crop(t):
    """Small, luminance-only residual, after existing cosmetic edits and parity audit."""
    if MODE != 'detail' or t.ndim != 3 or t.shape[0] != 3 or t.dtype != torch.float32:
        return t
    h, w = t.shape[-2:]
    if min(h, w) < 8:
        return t
    luma = .299 * t[0] + .587 * t[1] + .114 * t[2]
    low = F.avg_pool2d(luma[None, None], 3, stride=1, padding=1, count_include_pad=False)[0, 0]
    residual = ((luma - low) * .22).clamp(-3./255., 3./255.) * _weight(h, w, t.device, t.dtype)
    # Same RGB delta in all channels; avoid clipping by respecting headroom.
    residual = torch.minimum(residual, (1. - t.amax(dim=0)).clamp(min=0.))
    residual = torch.maximum(residual, -t.amin(dim=0).clamp(min=0.))
    return t + residual[None]
