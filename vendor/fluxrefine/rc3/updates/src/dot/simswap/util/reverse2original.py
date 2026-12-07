#!/usr/bin/env python3

import cv2
import os
from collections import Counter
from .fluxcore_roi import roi_bounds, validity_plane, bucket_bounds

_FLUXCORE_ROI_COUNTS = Counter()
import kornia as K
import numpy as np
import torch
import torch.nn as nn
from kornia.geometry import transform as ko_transform
from torch.nn import functional as F

from dot.config import flux_value
from dot.simswap import fluxblend
from dot.fluxscope import run_stage


def isin(ar1, ar2):
    return (ar1[..., None] == ar2).any(-1)


# Cached per-device tensors/buffers to avoid re-allocating every frame.
_SOFT_EROSION_CACHE = {}
_ID_TENSOR_CACHE = {}


def _get_soft_erosion(device):
    key = (str(device),)
    se = _SOFT_EROSION_CACHE.get(key)
    if se is None:
        se = SoftErosion(kernel_size=17, threshold=0.9, iterations=7).to(device)
        _SOFT_EROSION_CACHE[key] = se
    return se


def _get_id_tensor(ids, device):
    key = (tuple(ids), str(device))
    t = _ID_TENSOR_CACHE.get(key)
    if t is None:
        t = torch.tensor(ids).to(device)
        _ID_TENSOR_CACHE[key] = t
    return t


def _get_white_tile(crop_size, device):
    key = (int(crop_size), str(device))
    tile = _SOFT_EROSION_CACHE.get("white_" + str(key))
    if tile is None:
        tile = torch.full((1, 3, crop_size, crop_size), 1.0, dtype=torch.float).to(device)
        _SOFT_EROSION_CACHE["white_" + str(key)] = tile
    return tile


def _get_ellipse_tile(crop_size, device):
    """Soft elliptical face mask. Used when parsing is unavailable or
    unreliable (use_mask=False). Tall/narrow oval: covers the face including
    jawline/chin (facial hair removal) but avoids the source image's side
    hair/ear areas, which otherwise show up as colored background fringes."""
    key = (int(crop_size), str(device))
    tile = _SOFT_EROSION_CACHE.get("ellipse_" + str(key))
    if tile is None:
        h, w = crop_size, crop_size
        y, x = np.ogrid[:h, :w]
        cy, cx = h / 2.0, w / 2.0
        # face-only oval: covers eyes/nose/mouth/chin but stops above the
        # neck so the source's neck/shoulders don't paste onto the target.
        # Slightly shifted up so the chin is the lowest point covered.
        a, b = w * 0.38, h * 0.42
        cy = h * 0.46  # shift center up so chin is covered but neck is not
        mask = (((x - cx) / a) ** 2 + ((y - cy) / b) ** 2) <= 1.0
        mask = mask.astype(np.float32)
        # erode slightly to keep edge pixels (mixed source bg) out of the mask
        kernel = np.ones((5, 5), np.uint8)
        mask = cv2.erode(mask, kernel, iterations=1)

        # Full opacity across the lower-lip / upper-chin band: an earlier
        # 40% dip let the target's own lower-lip shadow and chin crease
        # bleed through under the bottom lip (visible as a dark line +
        # skin mismatch). Perioral crease handling now lives in
        # crease_smooth.py, which removes shadows selectively rather than
        # punching a hole in the mask.

        # feather edges so the boundary blends smoothly
        mask = cv2.GaussianBlur(mask, (31, 31), 0)
        mask = torch.from_numpy(mask)[None, None, :, :].repeat(1, 3, 1, 1).to(device)
        tile = mask
        _SOFT_EROSION_CACHE["ellipse_" + str(key)] = tile
    return tile


def encode_segmentation_rgb(segmentation, device, no_neck=True):
    parse = segmentation

    # CelebAMask-HQ 19-class mapping used by the BiSeNet parsing model:
    #  0=bg, 1=skin, 2=l_brow, 3=r_brow, 4=l_eye, 5=r_eye, 6=nose,
    #  7=u_lip, 8=mouth, 9=l_lip, 10=hair, 11=l_ear, 12=r_ear, 13=earring,
    #  14=neck, ...
    # The full face region (skin, brows, eyes, nose, lips, ears) must be
    # included or the mask will have holes at the mouth/eyes, causing the
    # original target face to show through the swapped face.
    #
    # The lower lip (class 9, l_lip) is handled separately: BiSeNet
    # systematically over-segments it, extending the label down past the
    # actual lip into the chin/skin. Including that extra area verbatim
    # makes the swapped lower lip look swollen ("puffy"). We erode the
    # l_lip mask before merging so only the real lip pixels are pasted.
    face_part_ids = (
        [1, 2, 3, 4, 5, 6, 7, 8, 11, 12, 13]
        if no_neck
        else [1, 2, 3, 4, 5, 6, 7, 8, 11, 12, 13, 14]
    )

    face_map = (
        isin(
            parse,
            _get_id_tensor(face_part_ids, device),
        )
        * 255.0
    ).to(device)

    # Constrain the lower lip (class 9) to the "lip zone": the region
    # within ~15px of the mouth anchor (u_lip + inner mouth, classes
    # 7+8). BiSeNet over-segments l_lip well below the actual lip into
    # the chin; uniform erosion alone doesn't reliably remove it. By
    # intersecting l_lip with a dilated mouth-anchor mask we keep only
    # the lip pixels directly below the mouth opening and drop the
    # deep chin spill-over. The dilation is a max-pool on-device.
    anchor = isin(parse, _get_id_tensor([7, 8], device)).float().to(device)
    lip_zone = F.max_pool2d(
        anchor[None, None, :, :], kernel_size=31, stride=1, padding=15
    )
    l_lip = isin(parse, _get_id_tensor([9], device)).float().to(device)
    l_lip = l_lip * lip_zone.squeeze()
    face_map = face_map + l_lip * 255.0

    # mouth map kept for compatibility; covers u_lip + inner mouth only
    # (l_lip is already in face_map via the eroded merge above).
    mouth_map = (
        isin(
            parse,
            _get_id_tensor([7, 8], device),
        )
        * 255.0
    ).to(device)
    mask_stack = torch.stack((face_map, mouth_map), axis=2)

    mask_out = torch.zeros([2, parse.shape[0], parse.shape[1]]).to(device)
    mask_out[0, :, :] = mask_stack[:, :, 0]
    mask_out[1, :, :] = mask_stack[:, :, 1]

    return mask_out


class SoftErosion(nn.Module):
    def __init__(self, kernel_size=15, threshold=0.6, iterations=1):
        super(SoftErosion, self).__init__()
        r = kernel_size // 2
        self.padding = r
        self.iterations = iterations
        self.threshold = threshold

        # Create kernel
        y_indices, x_indices = torch.meshgrid(
            torch.arange(0.0, kernel_size),
            torch.arange(0.0, kernel_size),
            indexing="xy",
        )
        dist = torch.sqrt((x_indices - r) ** 2 + (y_indices - r) ** 2)
        kernel = dist.max() - dist
        kernel /= kernel.sum()
        kernel = kernel.view(1, 1, *kernel.shape)
        self.register_buffer("weight", kernel)

    def forward(self, x):
        x = x.float()
        for i in range(self.iterations - 1):
            x = torch.min(
                x,
                F.conv2d(
                    x, weight=self.weight, groups=x.shape[1], padding=self.padding
                ),
            )
        x = F.conv2d(x, weight=self.weight, groups=x.shape[1], padding=self.padding)

        mask = x >= self.threshold
        x[mask] = 1.0
        x[~mask] /= x[~mask].max()

        return x, mask


def postprocess(swapped_face, target, target_mask, smooth_mask, device):

    target_mask /= 255.0

    face_mask_tensor = target_mask[0] + target_mask[1]

    soft_face_mask_tensor, _ = smooth_mask(face_mask_tensor.unsqueeze_(0).unsqueeze_(0))
    soft_face_mask_tensor.squeeze_()

    soft_face_mask_tensor = soft_face_mask_tensor[None, :, :]

    result = swapped_face * soft_face_mask_tensor + target * (1 - soft_face_mask_tensor)

    return result


def reverse2wholeimage(
    b_align_crop_tenor_list,
    swaped_imgs,
    mats,
    crop_size,
    oriimg,
    pasring_model=None,
    norm=None,
    use_mask=True,
    use_gpu=True,
    use_cam=True,
    feather_frac=0.06,
    packed=None,
    blend_scope=None,
):

    device = torch.device(
        ("mps" if torch.backends.mps.is_available() else "cuda") if use_gpu else "cpu"
    )
    if use_mask:
        smooth_mask = _get_soft_erosion(device)

    if packed is None:
        packed = flux_value("DOT_FLUX_COMPOSITE", "legacy", "packed") == "packed"
    packed = packed and device.type == "cuda" and use_cam and not use_mask and oriimg.dtype == np.uint8
    # Opt-in, single-face packed compositor. Retain full camera validity and
    # use the original affine, feather, blend and byte-conversion algorithms.
    full_image = oriimg
    full_size = oriimg.shape[:2]
    bounds = None
    composite_mode = os.environ.get("DOT_FLUXCORE_COMPOSITE", "full").lower()
    roi_requested = composite_mode in ("roi", "roi_bucket")
    if roi_requested and packed and len(mats) == len(swaped_imgs) == len(b_align_crop_tenor_list) == 1:
        bounds = roi_bounds(mats[0], crop_size, full_size)
        if bounds is not None and composite_mode == "roi_bucket":
            bounds = bucket_bounds(bounds, full_size)
    if bounds is not None:
        x0, y0, x1, y1 = bounds
        oriimg = np.ascontiguousarray(full_image[y0:y1, x0:x1])
        _FLUXCORE_ROI_COUNTS["roi_calls"] += 1
        if composite_mode == "roi_bucket":
            _FLUXCORE_ROI_COUNTS["shape_%dx%d" % (y1-y0, x1-x0)] += 1
        _FLUXCORE_ROI_COUNTS["roi_pixels"] += (x1-x0)*(y1-y0)
        _FLUXCORE_ROI_COUNTS["full_pixels"] += full_size[0]*full_size[1]
    elif roi_requested:
        _FLUXCORE_ROI_COUNTS["full_fallback_calls"] += 1
    def _upload_frame():
        tensor = K.utils.image_to_tensor(oriimg)
        tensor = tensor.to(device).float() if packed else tensor.float().to(device)
        tensor /= 255.0
        return tensor
    img = run_stage(blend_scope, "composite.upload", _upload_frame)
    if img.ndim == 3 and swaped_imgs:
        img = img.unsqueeze(0)
    orisize = (oriimg.shape[0], oriimg.shape[1])
    mat_rev_initial = np.ones([3, 3])
    mat_rev_initial[2, :] = np.array([0.0, 0.0, 1.0])
    # Use an elliptical face mask when parsing is disabled; it covers the face
    # without the rectangular crop background. When use_mask=True we still use
    # the white tile as a starter for the parsing-based mask.
    base_tile = _get_white_tile(crop_size, device) if use_mask else _get_ellipse_tile(crop_size, device)
    # Full-frame validity plane: warping this with the same affine tells us
    # which crop pixels actually came from inside the camera frame. Pixels
    # sampled from outside are black-filled and SimSwap hallucinates
    # saturated colour noise there, so they must be excluded from the paste.
    ones_frame = validity_plane(*full_size) if roi_requested else np.ones(orisize, dtype=np.float32)
    for swaped_img, mat, source_img in zip(swaped_imgs, mats, b_align_crop_tenor_list):
        img_white = base_tile[:, :1] if packed else base_tile

        if not use_mask:
            # restrict the ellipse to the in-frame region for this face
            def _validity_mask():
                v = cv2.warpAffine(
                    ones_frame, np.asarray(mat, dtype=np.float32),
                    (crop_size, crop_size), borderValue=0.0,
                )
                # erode so partially-sampled border pixels are dropped too
                v = cv2.erode(v, np.ones((7, 7), np.uint8), iterations=1)
                v = cv2.GaussianBlur(v, (15, 15), 0)
                return torch.from_numpy(v)[None, None, :, :].to(device)
            img_white = img_white * run_stage(blend_scope, "composite.mask_prep", _validity_mask)
            if fluxblend.MODE == "boundary" and use_cam:
                swaped_img = run_stage(blend_scope, "fluxblend.boundary", fluxblend.harmonize,
                    swaped_img, source_img[0], img_white[0, 0])
                if blend_scope is not None:
                    blend_scope.count["fluxblend.boundary_calls"] += 1

        # invert the Affine transformation matrix
        mat_rev_initial[0:2, :] = mat
        mat_rev = np.linalg.inv(mat_rev_initial.astype(np.float32))
        mat_rev = mat_rev[:2, :]
        if bounds is not None:
            # Aligned crop -> full frame -> local ROI; same pixel units.
            mat_rev[0, 2] -= x0
            mat_rev[1, 2] -= y0
        mat_rev = torch.tensor(mat_rev[None, ...]).to(device)

        if use_mask:
            def _parse_face():
                source_img_norm = norm(source_img, use_gpu=use_gpu)
                source_img_512 = F.interpolate(source_img_norm, size=(512, 512))
                out = pasring_model(source_img_512)[0]
                parsing = out.squeeze(0).argmax(0)

                mask = encode_segmentation_rgb(parsing, device)
                # If the mask is large
                return mask, bool(mask.sum() >= 5000)
            tgt_mask, mask_large = run_stage(blend_scope, "composite.parsing", _parse_face)

            if mask_large:
                def _soft_mask():
                    target_mask = ko_transform.resize(tgt_mask, (crop_size, crop_size))
                    return postprocess(
                        swaped_img,
                        source_img[0],
                        target_mask,
                        smooth_mask,
                        device=device,
                    )
                target_image_parsing = run_stage(
                    blend_scope, "composite.mask_prep", _soft_mask)[None, ...]
                swaped_img = swaped_img[None, ...]

                target_image = run_stage(
                    blend_scope, "composite.warp", ko_transform.warp_affine,
                    target_image_parsing, mat_rev, orisize)
            else:
                swaped_img = swaped_img[None, ...]
                target_image = run_stage(
                    blend_scope, "composite.warp", ko_transform.warp_affine,
                    swaped_img, mat_rev, orisize)
        elif packed:
            # RGB and the soft alpha use exactly the same affine sampling grid.
            def _warp_packed():
                rgba = torch.cat((swaped_img[None, ...], img_white), dim=1)
                return ko_transform.warp_affine(rgba, mat_rev, orisize)
            warped = run_stage(blend_scope, "composite.warp", _warp_packed)
            target_image, img_white = warped[:, :3], warped[:, 3:]
        else:
            target_image = run_stage(
                blend_scope, "composite.warp", ko_transform.warp_affine,
                swaped_img[None, ...], mat_rev, orisize)

        if not packed:
            img_white = run_stage(
                blend_scope, "composite.mask_warp", ko_transform.warp_affine,
                img_white, mat_rev, orisize)

        def _finish_mask():
            mask = img_white
            if use_mask:
                # parsing-based mask is binary by design
                mask[mask > 0.0784] = 1.0
            else:
                # keep the soft ellipse/validity gradient; just clamp to [0,1]
                mask = mask.clamp_(0.0, 1.0)
            if not use_mask:
                # Ellipse + validity mask is already soft and correctly shaped;
                # only apply the configurable feather. No erosion — that would
                # eat into the face region.
                if feather_frac > 0:
                    ksize = max(3, min(7, int(crop_size * feather_frac)))
                    if ksize % 2 == 0:
                        ksize += 1
                    sigma = ksize / 3.0
                    mask = K.filters.gaussian_blur2d(
                        mask, (ksize, ksize), (sigma, sigma)
                    )
            elif use_cam:
                mask = K.morphology.erosion(mask, torch.ones(5, 5, device=device))
                # Configurable edge feathering: Gaussian blur on the warped
                # compositing mask softens seam boundaries. Kernel size is capped
                # to keep cost bounded at high resolutions.
                if feather_frac > 0:
                    ksize = max(3, min(7, int(crop_size * feather_frac)))
                    if ksize % 2 == 0:
                        ksize += 1
                    sigma = ksize / 3.0
                    mask = K.filters.gaussian_blur2d(
                        mask, (ksize, ksize), (sigma, sigma)
                    )
            else:
                mask = K.utils.tensor_to_image(mask) * 255
                mask = cv2.erode(mask, np.ones((40, 40), np.uint8), iterations=1)
                mask = cv2.GaussianBlur(mask, (41, 41), 0)
                mask = K.utils.image_to_tensor(mask).to(device)
                mask /= 255.0
            return mask
        img_white = run_stage(blend_scope, "composite.mask_finish", _finish_mask)

        def _blend_face():
            # clamp the swapped pixels: SimSwap can emit out-of-range values at
            # crop borders which show up as saturated colour noise.
            pixels = K.color.rgb_to_bgr(target_image.clamp_(0.0, 1.0))
            img.mul_(1 - img_white)
            img.add_(img_white * pixels)
        run_stage(blend_scope, "composite.blend", _blend_face)

    def _download_frame():
        if packed:
            # Match the existing truncation and download the final uint8 BGR once.
            return (img * 255).byte()[0].permute(1, 2, 0).contiguous().cpu().numpy()
        final = K.utils.tensor_to_image(img)
        return (final * 255).astype(np.uint8)
    result = run_stage(blend_scope, "composite.download", _download_frame)
    if packed and bounds is not None:
        # Outside the conservative support the original BGR bytes are unchanged.
        output = full_image.copy()
        output[y0:y1, x0:x1] = result
        return output
    return result
