"""Opt-in FP32 GPU crop handoff, audited against the existing CPU route."""
import os
from collections import Counter
import numpy as np
import torch
import torch.nn.functional as F

from dot.fluxscope import run_stage
from dot.simswap import fluxdetail

AUDITS = 8
AUDIT_INTERVAL = 150


def prepare_rgb(swapped, size):
    t = swapped[0] if swapped.dim() == 4 else swapped
    raw = (t.clamp(0, 1) * 255.0).byte()
    if tuple(raw.shape[-2:]) != (size, size):
        raw = F.interpolate(raw[None].float(), (size, size), mode="bicubic",
                            align_corners=False)[0].round().clamp(0, 255).byte()
    return raw


def blend_rgb(raw, enhanced, strength):
    a = float(strength)
    raw_f = raw.float().div_(255.0).mul_(1.0-a)
    enh_f = enhanced.float().div_(255.0).mul_(a)
    blended = raw_f.add_(enh_f).clamp_(0, 1)
    return (blended * 255.0).byte()


def blend_rgb_zero(raw):
    """Byte-exact zero-strength reduction of blend_rgb without the discarded input."""
    return (raw.float().div_(255.0).clamp_(0, 1) * 255.0).byte()


def finish_rgb(rgb, crop_size):
    t = rgb.float().div_(255.0)
    if tuple(t.shape[-2:]) != (crop_size, crop_size):
        t = fluxdetail.resize_crop(t, crop_size)
    return t


def quality(candidate, reference):
    if candidate.shape != reference.shape:
        return {"passed": False, "reason": "shape mismatch"}
    diff = ((candidate.float() - reference.to(candidate.device).float()).abs()*255.0)
    # Compute one combined readback only on audit frames. Bound both average
    # and local outliers. NaNs/Inf make the comparison fail closed.
    flat = diff.flatten()
    p99 = flat.kthvalue(max(1, int(flat.numel()*.99))).values
    mean, p99, maximum = torch.stack((flat.mean(), p99, flat.max())).cpu().tolist()
    passed = bool(np.isfinite([mean, p99, maximum]).all() and
                  mean <= .35 and p99 <= 2.0 and maximum <= 8.0)
    return dict(passed=passed, mean=mean, p99=p99, max=maximum)


class Residency:
    def __init__(self):
        self.requested = os.environ.get("DOT_FLUXCORE_RESIDENCY", "legacy").lower()
        self.count = Counter()
        self.signature = None
        self.good = 0
        self.disabled = None
        self.audit_results = []
        self.since_audit = 0

    def report(self):
        return dict(requested=self.requested, counts=dict(self.count),
                    disabled=self.disabled, consecutive_passes=self.good,
                    audits=self.audit_results[-64:])

    def eligible(self, opt, swapped, target):
        if self.requested != "resident": return "legacy_requested"
        if self.disabled: return "disabled"
        if swapped.device.type != "cuda" or swapped.dtype != torch.float32:
            return "unsupported_input"
        if target is not None and opt.color_match != "off" and opt.color_match_strength > 0:
            return "host_color_match"
        if not opt.face_enhancer.facegan.resident_ready(): return "graph_unavailable"
        return None

    def launch_ahead(self, opt, swapped, keep_on_host):
        """Speculatively dispatch the resident GPU front for a launch-ahead
        frame: prepare/forward/blend only, with no counters, no signature or
        audit state and no eligibility mutation.  The enqueued kernels are the
        same operations run() would dispatch, on the same stream, against the
        same immutable input tensor, so completion-time reuse is numerically
        exact; every state-carrying decision still happens inside run()."""
        scope = opt.fluxscope
        if self.requested != "resident" or self.disabled:
            return None
        if swapped.device.type != "cuda" or swapped.dtype != torch.float32:
            return None
        if opt.color_match != "off" and opt.color_match_strength > 0:
            return None
        if not opt.face_enhancer.facegan.resident_ready():
            return None
        size = opt.face_enhancer.size
        raw = run_stage(scope, "gpen_ahead_prepare", prepare_rgb, swapped, size)
        if float(opt.gpen_strength) == 0.0:
            enhanced = None
            blended = run_stage(scope, "gpen_ahead_blend", blend_rgb_zero, raw)
        else:
            enhanced = run_stage(scope, "gpen_ahead_forward",
                                 opt.face_enhancer.facegan.process_rgb_tensor, raw)
            blended = run_stage(scope, "gpen_ahead_blend", blend_rgb, raw, enhanced,
                                opt.gpen_strength)
        return {"swapped": swapped, "raw": raw, "enhanced": enhanced, "blended": blended,
                "keep_on_host": bool(keep_on_host), "size": size,
                "strength": float(opt.gpen_strength)}

    def run(self, opt, swapped, target, landmarks, keep_on_host, legacy, suffix, ahead=None):
        reason = self.eligible(opt, swapped, target)
        if reason:
            self.count[reason] += 1
            return legacy(swapped, target, landmarks, keep_on_host=keep_on_host)
        scope = opt.fluxscope
        size = opt.face_enhancer.size
        crease_active = bool(getattr(opt, "refinement_enabled", True)
                             and getattr(opt, "crease_enabled", True)
                             and opt.crease_smooth > 0)
        sig = (tuple(swapped.shape), str(swapped.device), size, opt.crop_size,
               float(opt.gpen_strength), float(opt.crease_smooth), crease_active,
               bool(keep_on_host), fluxdetail.MODE)
        if sig != self.signature:
            self.signature = sig
            self.good = self.since_audit = 0
        self.count["candidate_calls"] += 1
        reusable = (ahead is not None and ahead.get("swapped") is swapped
                    and ahead.get("keep_on_host") == bool(keep_on_host)
                    and ahead.get("size") == size
                    and ahead.get("strength") == float(opt.gpen_strength))
        if reusable:
            # The identical operations already ran in launch_ahead against this
            # exact tensor; bookkeeping stages preserve per-frame accounting.
            raw = run_stage(scope, "gpen_resident_prepare", lambda r: r, ahead["raw"])
            if float(opt.gpen_strength) == 0.0:
                self.count["gpen_forward_bypassed_zero"] += 1
                blended = run_stage(scope, "gpen_resident_blend", lambda r: r, ahead["blended"])
            else:
                enhanced = run_stage(scope, "gpen_forward", lambda r: r, ahead["enhanced"])
                blended = run_stage(scope, "gpen_resident_blend", lambda r: r, ahead["blended"])
            self.count["ahead_reused"] += 1
        else:
            raw = run_stage(scope, "gpen_resident_prepare", prepare_rgb, swapped, size)
            if float(opt.gpen_strength) == 0.0:
                self.count["gpen_forward_bypassed_zero"] += 1
                blended = run_stage(scope, "gpen_resident_blend", blend_rgb_zero, raw)
            else:
                enhanced = run_stage(scope, "gpen_forward", opt.face_enhancer.facegan.process_rgb_tensor, raw)
                blended = run_stage(scope, "gpen_resident_blend", blend_rgb, raw, enhanced, opt.gpen_strength)
        if crease_active or keep_on_host:
            # Retain the exact existing host crease and resize semantics.
            bgr = run_stage(scope, "gpen_resident_download", lambda: blended.flip(0).permute(1,2,0).contiguous().cpu().numpy())
            candidate = run_stage(scope, "gpen_host_suffix", suffix,
                                  bgr, swapped.device, size, landmarks, keep_on_host)
            self.count["host_suffix"] += 1
        else:
            candidate = run_stage(scope, "gpen_resident_finish", finish_rgb, blended, opt.crop_size)
            self.count["gpu_suffix"] += 1
        if self.good < AUDITS or self.since_audit >= AUDIT_INTERVAL:
            # Return reference during startup/audit; never display a rejected crop.
            reference = run_stage(scope, "gpen_resident_reference", legacy, swapped, target, landmarks, keep_on_host=keep_on_host)
            q = run_stage(scope, "gpen_resident_audit", quality, candidate, reference)
            self.count["audit_calls"] += 1
            self.audit_results.append(q)
            self.audit_results = self.audit_results[-64:]
            self.since_audit = 0
            if not q["passed"]:
                self.disabled = "numerical parity gate failed"
                self.count["audit_failed"] += 1
                print("[FLUXCORE 05] Residency rejected; retaining legacy GPEN:", q, flush=True)
            else:
                self.good += 1
                if self.good == AUDITS:
                    print("[FLUXCORE 05] Residency parity passed on %d live crops" % AUDITS, flush=True)
            return reference
        self.since_audit += 1
        self.count["resident_returned"] += 1
        return candidate
