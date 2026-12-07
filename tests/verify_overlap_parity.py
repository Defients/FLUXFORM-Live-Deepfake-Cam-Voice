"""FLUX//NULLTRIX V — deterministic byte-parity harness for launch-ahead overlap.

Three sequential in-process runs share one frozen packet sequence:

  A. RECORD  — real DetectionAhead, live replay camera; packets are captured
               verbatim (frame, results, landmarks, frozen captured stamps).
  B. SERIAL  — ReplayAhead serves the frozen packets, overlap off.
  C. OVERLAP — identical service order, DOT_FLUXCORE_OVERLAP=ahead.
  (+D. SERIAL again — control for intrinsic CUDA nondeterminism.)

Output frames are hashed per sequence inside Bridge.offer.  Verdicts:
  byte_exact   — every shared sequence digest matches in all replayed modes
  near_exact   — mismatch statistics reported (serial control distinguishes
                 intrinsic CUDA nondeterminism from overlap divergence)

Determinism basis: NEOTRIX temporal gain and the stabilizer both key off the
packet `captured` timestamp (frozen by recording), detection content is frozen,
and fp32 CUDA-graph replay executes identical kernels for identical inputs.

Usage:
  ./runtime/python.exe -B tests/verify_overlap_parity.py \
      --source vendor/dot/src/dot --rc3 vendor/fluxrefine/rc3 \
      --avatar tests/generated/art0.png --target tests/generated/art1.png \
      --settings audits/NULLTRIX-V/evidence/manifests/owner-workloads.json#ether_exact
"""
import argparse
import hashlib
import json
import sys
import threading
import time
from pathlib import Path
from types import SimpleNamespace

import cv2
import numpy as np

sys.path.insert(0, str(Path(__file__).resolve().parent))
sys.path.insert(0, str((Path(__file__).resolve().parent / "../engine").resolve()))

import heartlink  # noqa: E402
from benchmark_parity import replay_scene
from verify_heartlink import replay_factory

# Test-only determinism hardening: cudnn autotune picks convolution kernels by
# wall-clock measurement, so identical inputs otherwise amplify into byte diffs
# through the resampling warps.  This harness measures logic divergence, not
# kernel-selection noise; production keeps the faster autotuned path.
import torch  # noqa: E402
torch.backends.cudnn.benchmark = False
torch.backends.cudnn.deterministic = True  # noqa: E402


def load_settings(spec):
    if not spec:
        return {}
    path, _, key = spec.partition("#")
    data = json.loads(Path(path).read_text(encoding="utf-8"))
    if "workloads" in data:
        entry = data["workloads"][key] if key else data["workloads"]
    else:
        entry = data[key] if key else data
    settings = entry.get("settings", entry) if isinstance(entry, dict) else {}
    return {k: v for k, v in settings.items() if isinstance(v, (int, float))}


class Controller:
    """Mutable switchboard the patched DetectionAhead delegates through."""

    def __init__(self):
        self.mode = "record"
        self.packets = []
        self.index = 0
        self.real_cls = None
        self.stop = None
        self.packet_class = None
        self.shift = None
        self.frozen_shift = None


CTRL = Controller()


def copy_packet(p, captured=None, sequence=None):
    frame = p.frame.copy()
    results = None
    if p.results is not None:
        results = ([c.copy() for c in p.results[0]], [m.copy() for m in p.results[1]])
    lm = p.landmarks.copy() if p.landmarks is not None else None
    return CTRL.packet_class(frame, sequence if sequence is not None else p.sequence,
                             captured if captured is not None else p.captured,
                             results, lm, p.detection_ms, p.mirror_ms, p.ready)


class HybridAhead:
    """DetectionAhead facade: records in mode A, replays frozen packets in B/C."""

    def __init__(self, *args, **kwargs):
        self.inner = CTRL.real_cls(*args, **kwargs) if CTRL.mode == "record" else None

    def take(self, timeout=.015):
        if CTRL.mode == "record":
            packet = self.inner.take(timeout)
            if packet is not None:
                CTRL.packets.append(copy_packet(packet))
                if CTRL.packet_class is None:
                    CTRL.packet_class = type(packet)
            return packet
        if CTRL.index >= len(CTRL.packets):
            if CTRL.stop is not None:
                CTRL.stop.set()
            return None
        # Shift must be wall-clock relative per pass: the token gate requires
        # captured >= the new session start.  float64 rounding of the shift is
        # ~1e-13s, negligible against the intrinsic CUDA/CPU nondeterminism
        # measured by the serial-vs-serial control.
        CTRL.shift = time.perf_counter() - CTRL.packets[0].captured + 0.05
        source_packet = CTRL.packets[CTRL.index]
        # Dense renumbering: recorded sequences are sparse (detection skips)
        # but the fresh replay camera counts densely, and the token gate
        # requires sequence <= camera latest.  The camera free-runs during
        # model loading and produces faster than the loop consumes, so dense
        # numbering keeps every packet valid in both modes identically.
        packet = copy_packet(source_packet, captured=source_packet.captured + CTRL.shift,
                             sequence=CTRL.index + 1)
        CTRL.index += 1
        return packet

    def report(self):
        if self.inner is not None:
            return self.inner.report()
        return {"replay": CTRL.index}

    def close(self):
        if self.inner is not None:
            self.inner.close()


def run_pass(opts, commands, settings, digests, duration, warmup, frames_out=None, window=40):
    frames = [0]

    def send(kind, rev, payload):
        frames[0] += 1

    def event(kind, revision, payload):
        pass

    original_offer = heartlink.Bridge.offer

    def digest_offer(self, *args, **kw):
        frame = args[1] if len(args) > 1 else kw.get("frame")
        sequence = args[6] if len(args) > 6 else kw.get("sequence")
        if frame is not None and sequence is not None:
            digests.append((int(sequence), hashlib.sha256(np.ascontiguousarray(frame).tobytes()).hexdigest()))
            if frames_out is not None and int(sequence) <= window and int(sequence) not in frames_out:
                frames_out[int(sequence)] = np.ascontiguousarray(frame).copy()
        return original_offer(self, *args, **kw)

    def apply_profile():
        if settings:
            commands.current = (commands.current[0] + 1, dict(settings))

    heartlink.Bridge.offer = digest_offer
    target = cv2.imdecode(np.fromfile(opts.target, dtype=np.uint8), cv2.IMREAD_COLOR)
    scene = replay_scene(target, opts.width, opts.height)
    timer = threading.Timer(warmup + duration, commands.stop.set)
    profile_timer = threading.Timer(2.0, apply_profile)
    try:
        timer.start()
        profile_timer.start()
        heartlink.run(opts, commands, SimpleNamespace(), send, event,
                      replay_factory(scene, None, None, None, warmup + duration + 60))
    finally:
        timer.cancel()
        profile_timer.cancel()
        heartlink.Bridge.offer = original_offer
        commands.stop.clear()


def main():
    p = argparse.ArgumentParser()
    p.add_argument("--source", type=Path, required=True)
    p.add_argument("--rc3", type=Path, required=True)
    p.add_argument("--avatar", type=Path, required=True)
    p.add_argument("--target", type=Path, required=True)
    p.add_argument("--settings", type=str, default=None)
    p.add_argument("--frames", type=int, default=80)
    p.add_argument("--json", type=Path, default=None)
    args = p.parse_args()
    settings = load_settings(args.settings)

    # Pre-stage with heartlink's own staging so module caching reuses exactly
    # the production copy; then patch DetectionAhead before heartlink imports it.
    import tempfile
    prestage = Path(tempfile.mkdtemp(prefix="nt5-parity-stage-"))
    heartlink.stage(args.source.resolve(), args.rc3.resolve(), prestage)
    sys.path.insert(0, str(prestage))
    from dot.commons import camera_utils
    from dot.commons import flux_concurrent
    CTRL.real_cls = camera_utils.DetectionAhead
    CTRL.packet_class = flux_concurrent.DetectionPacket
    camera_utils.DetectionAhead = HybridAhead

    width, height = 1280, 720
    base = dict(mode="replace", source=args.source.resolve(), rc3=args.rc3.resolve(),
                avatar=args.avatar.resolve(), target=args.target.resolve(),
                device="cam-" + "0" * 24, backend="auto", width=width, height=height,
                fps=60, gpen=settings.get("gpen", 70), composite="full",
                fluxscope="sampled", priority="normal", affinity="os",
                benchmark_raw_stages=False, session_dir=None, shm_slot_bytes=None)

    results = {}
    passes = [("record", "off", 14.0), ("serial", "off", 30.0),
              ("overlap", "ahead", 30.0), ("serial2", "off", 30.0)]
    for name, overlap, duration in passes:
        commands = SimpleNamespace(stop=threading.Event(), current=(1, {}), extended=True)
        CTRL.mode = "record" if name == "record" else "replay"
        CTRL.stop = commands.stop
        if name != "record":
            CTRL.index = 0
            if name == "serial":
                CTRL.shift = None
        digests = []
        frames_out = {} if name != "record" else None
        opts = SimpleNamespace(overlap=overlap, **base)
        run_pass(opts, commands, settings, digests, duration, 4.0, frames_out=frames_out)
        results[name] = digests
        if frames_out is not None:
            results[name + "_frames"] = frames_out
        print("pass %s: %d frames digested, %d packets" % (name, len(digests), len(CTRL.packets)), flush=True)
        if name == "record" and len(CTRL.packets) < 20:
            print("FAIL: too few packets recorded", flush=True)
            return 2

    def as_map(rows):
        out = {}
        for seq, digest in rows:
            out.setdefault(seq, digest)
        return out

    serial, overlap, control = as_map(results["serial"]), as_map(results["overlap"]), as_map(results["serial2"])
    shared = sorted(set(serial) & set(overlap))
    exact = sum(1 for s in shared if serial[s] == overlap[s])
    ctrl_shared = sorted(set(serial) & set(control))
    ctrl_exact = sum(1 for s in ctrl_shared if serial[s] == control[s])
    report = {
        "shared_frames": len(shared), "overlap_exact": exact,
        "control_frames": len(ctrl_shared), "control_exact": ctrl_exact,
        "overlap_mismatch_sequences": [s for s in shared if serial[s] != overlap[s]][:20],
        "control_mismatch_sequences": [s for s in ctrl_shared if serial[s] != control[s]][:20],
        "packets": len(CTRL.packets),
    }
    report["byte_exact"] = bool(shared) and exact == len(shared)
    report["control_byte_exact"] = bool(ctrl_shared) and ctrl_exact == len(ctrl_shared)

    def diff_stats(a_key, b_key):
        fa, fb = results.get(a_key + "_frames", {}), results.get(b_key + "_frames", {})
        rows = []
        for seq in sorted(set(fa) & set(fb)):
            diff = np.abs(fa[seq].astype(np.int16) - fb[seq].astype(np.int16))
            rows.append({"seq": seq, "max": int(diff.max()), "mean": float(diff.mean()),
                         "pct_gt0": float((diff > 0).mean() * 100), "pct_gt2": float((diff > 2).mean() * 100)})
        return rows

    report["overlap_diff"] = diff_stats("serial", "overlap")
    report["control_diff"] = diff_stats("serial", "serial2")
    for key in ("overlap_diff", "control_diff"):
        rows = report[key]
        if rows:
            report[key + "_summary"] = {
                "frames_compared": len(rows),
                "frames_byte_exact": sum(1 for r in rows if r["max"] == 0),
                "worst_max": max(r["max"] for r in rows),
                "worst_pct_gt2": max(r["pct_gt2"] for r in rows),
                "mean_pct_gt0": sum(r["pct_gt0"] for r in rows) / len(rows),
            }
    verdict = "byte_exact" if report["byte_exact"] else "mismatch"
    report["result"] = verdict
    print(json.dumps(report, indent=1), flush=True)
    if args.json:
        args.json.write_text(json.dumps(report, indent=1), encoding="utf-8")
    return 0 if report["byte_exact"] else 1


if __name__ == "__main__":
    sys.exit(main())
