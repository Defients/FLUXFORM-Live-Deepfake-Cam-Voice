"""FLUX//HYBRATRIX core — camera hardware control plane and software lighting.

This module is deliberately self-contained and free of pipeline imports so it
can serve three hosts identically:

- the engine worker (owner-handle control on the capture device's own COM
  object, lighting at the publish boundary, AutoTUNE sampling on the live
  frame mailbox);
- the camera-control helper worker (independent DirectShow binding with no
  streaming, for devices the session does not own);
- deterministic unit tests driving fake COM objects (rejection, clamping,
  stale targets) without hardware.

Hardware control semantics follow IAMCameraControl / IAMVideoProcAmp: each
property reports range/step/default plus current value and auto/manual flags.
Every write is verified by readback; the caller always learns what the driver
actually did, never what was merely requested.
"""
import ctypes as C
import threading
from uuid import UUID

P = C.c_void_p
U32 = C.c_uint32
HR = C.c_long
L = C.c_long

AUTO, MANUAL = 1, 2

# ISpecifyPropertyPages, the interface capture filters use to advertise the
# driver's own settings dialog (shown through OleCreatePropertyFrame).
SPECIFY_PROPERTY_PAGES = "{B196B28B-BAB4-101A-B69C-00AA00341D07}"


class GUID(C.Structure):
    _fields_ = [("bytes", C.c_ubyte * 16)]


class CAUUID(C.Structure):
    _fields_ = [("cElems", U32), ("pElems", P)]


def guid(value):
    return GUID.from_buffer_copy(UUID(value).bytes_le)


def ref(value):
    return C.byref(value)


def vcall(ptr, slot, *signature, result=HR):
    vtable = C.cast(ptr, C.POINTER(C.POINTER(P))).contents
    return C.WINFUNCTYPE(result, P, *signature)(vtable[slot])


def call(ptr, slot, signature, *args):
    return vcall(ptr, slot, *signature)(ptr, *args)


def release(ptr):
    if ptr:
        vcall(ptr, 2, result=U32)(ptr)


# KSPROPERTYSETID extended camera control / video proc amp, the same two
# property sets the Windows UVC driver surfaces on capture filters and MF
# media sources.  Property numbers are the documented KSPROPERTY_* ordinals.
CAMERA_CONTROL_SET = "c6e13370-30ac-11d0-a18c-00a0c9118956"
PROCAMP_SET = "c6e13360-30ac-11d0-a18c-00a0c9118956"

# name -> (interface set guid, property ordinal, auto-capable)
PROPERTY_DEFS = {
    "pan":           (CAMERA_CONTROL_SET, 0, False),
    "tilt":          (CAMERA_CONTROL_SET, 1, False),
    "zoom":          (CAMERA_CONTROL_SET, 3, False),
    "exposure":      (CAMERA_CONTROL_SET, 4, True),
    "focus":         (CAMERA_CONTROL_SET, 6, True),
    "brightness":    (PROCAMP_SET, 0, False),
    "contrast":      (PROCAMP_SET, 1, False),
    "saturation":    (PROCAMP_SET, 3, False),
    "sharpness":     (PROCAMP_SET, 4, False),
    "white_balance": (PROCAMP_SET, 7, True),
    "backlight":     (PROCAMP_SET, 8, False),
    "gain":          (PROCAMP_SET, 9, False),
}

# Presentation order: the adjustments a streamer reaches for first, then the
# secondary refinements.  Units are raw driver units unless noted.
PROPERTY_ORDER = ("exposure", "gain", "white_balance", "focus",
                  "zoom", "sharpness", "backlight", "brightness",
                  "contrast", "saturation", "pan", "tilt")

PROPERTY_LABELS = {
    "exposure": "Exposure", "gain": "Gain", "white_balance": "White balance",
    "focus": "Focus", "zoom": "Zoom", "sharpness": "Sharpness",
    "backlight": "Backlight compensation", "brightness": "Brightness",
    "contrast": "Contrast", "saturation": "Saturation", "pan": "Pan", "tilt": "Tilt",
}

# Driver units worth a human-readable note.  Everything else stays in raw
# driver units because conversion is not established per-device.
PROPERTY_UNIT_NOTES = {
    "exposure": "log2 seconds (each step halves or doubles the exposure time)",
    "white_balance": "kelvin",
}


def _query_interface(source, set_guid):
    interface = P()
    if call(source, 0, (P, P), ref(guid(set_guid)), ref(interface)) < 0:
        return None
    return interface


def read_property(interface, prop):
    """(value, flags) or None when the driver cannot report a current state."""
    current, flags = L(), L()
    if call(interface, 5, (L, P, P), prop, ref(current), ref(flags)) < 0:
        return None
    return current.value, flags.value


def read_range(interface, prop):
    values = [L() for _ in range(5)]
    if call(interface, 3, (L, P, P, P, P, P), prop, *map(ref, values)) < 0:
        return None
    return [v.value for v in values]


def write_property(interface, prop, value, flags):
    return call(interface, 4, (L, L, L), prop, int(value), int(flags))


def property_pages(source):
    """Advertised native settings-page GUIDs ([] when the driver offers none).

    Read-only: QueryInterface + GetPages, then the returned buffer is freed."""
    interface = _query_interface(source, SPECIFY_PROPERTY_PAGES)
    if interface is None:
        return []
    try:
        pages = CAUUID()
        if call(interface, 3, (P,), ref(pages)) < 0 or not pages.cElems:
            return []
        ids = [UUID(bytes_le=C.string_at(pages.pElems + index * 16, 16))
               for index in range(pages.cElems)]
        C.WinDLL("ole32").CoTaskMemFree(pages.pElems)
        return ids
    finally:
        release(interface)


def open_property_page(source, hwnd, caption="Camera settings"):
    """Show the driver's own settings dialog on the calling thread.

    OleCreatePropertyFrame is modal: it pumps the sheet's messages itself and
    returns only when the user closes it, which is why this must run on the
    thread that bound `source`.  Returns {"status": "ok"} on close."""
    pages = property_pages(source)
    if not pages:
        return {"status": "unsupported",
                "reason": "the driver does not advertise a settings page for this camera"}
    buffer = C.create_string_buffer(b"".join(page.bytes_le for page in pages))
    objects = (P * 1)(source if isinstance(source, int) else source.value)
    frame = C.WinDLL("oleaut32").OleCreatePropertyFrame
    frame.argtypes = (P, U32, U32, C.c_wchar_p, U32, P, U32, P, U32, U32, P)
    frame.restype = HR
    result = frame(P(hwnd), 0, 0, caption, 1, objects, len(pages), buffer, 0, 0, None)
    if result < 0:
        return {"status": "error",
                "reason": "the driver's settings window failed to open (HRESULT 0x%08X)" % (result & 0xFFFFFFFF)}
    return {"status": "ok"}


def enumerate_capabilities(source):
    """Discovery only — never writes.  Returns {name: capability} for every
    property the driver both ranges and reports, in presentation order.

    capability = {min, max, step, default, value, flags, auto, manual,
                  auto_active, unit_note}
    """
    interfaces = {}
    try:
        found = {}
        for name in PROPERTY_ORDER:
            set_guid, prop, auto_capable = PROPERTY_DEFS[name]
            if set_guid not in interfaces:
                interfaces[set_guid] = _query_interface(source, set_guid)
            interface = interfaces[set_guid]
            if not interface:
                continue
            span = read_range(interface, prop)
            if span is None:
                continue
            state = read_property(interface, prop)
            if state is None:
                continue
            low, high, step, default, modes = span
            if high < low or step < 0:
                continue
            value, flags = state
            entry = {
                "min": low, "max": high, "step": step, "default": default,
                "value": value, "flags": flags,
                "auto": bool(modes & AUTO) and auto_capable,
                "manual": bool(modes & MANUAL),
                "auto_active": bool(flags & AUTO) if auto_capable else False,
            }
            if name in PROPERTY_UNIT_NOTES:
                entry["unit_note"] = PROPERTY_UNIT_NOTES[name]
            found[name] = entry
        return found
    finally:
        for interface in interfaces.values():
            release(interface)


def _write_one(source, name, value, auto):
    """Write one property and verify by readback.

    Returns a result dict with status:
      confirmed  — readback matches the request and the requested mode
      clamped    — driver accepted the write but reports a different value
      rejected   — the driver refused the write (HRESULT failure)
      unconfirmed — write call succeeded but the state cannot be read back
      unsupported — property/mode not advertised as writable
    """
    if name not in PROPERTY_DEFS:
        return {"property": name, "status": "unsupported", "reason": "unknown property"}
    set_guid, prop, auto_capable = PROPERTY_DEFS[name]
    interface = _query_interface(source, set_guid)
    if not interface:
        return {"property": name, "status": "unsupported", "reason": "interface unavailable"}
    try:
        span = read_range(interface, prop)
        if span is None:
            return {"property": name, "status": "unsupported", "reason": "no capability range"}
        low, high, step, default, modes = span
        mode = AUTO if auto else MANUAL
        if auto and not auto_capable:
            return {"property": name, "status": "unsupported", "reason": "property has no automatic mode"}
        if not modes & mode:
            return {"property": name, "status": "unsupported",
                    "reason": "driver does not advertise the requested mode"}
        if not auto:
            if not low <= int(value) <= high:
                return {"property": name, "status": "rejected",
                        "reason": "requested value outside the driver range %d..%d" % (low, high)}
            if step > 0 and (int(value) - low) % step:
                return {"property": name, "status": "rejected",
                        "reason": "requested value does not align to the driver step"}
        hr = write_property(interface, prop, int(value), mode)
        if hr < 0:
            return {"property": name, "status": "rejected",
                    "reason": "driver refused the write (HRESULT 0x%08X)" % (hr & 0xFFFFFFFF)}
        state = read_property(interface, prop)
        if state is None:
            return {"property": name, "status": "unconfirmed",
                    "reason": "driver no longer reports the property"}
        observed, flags = state
        result = {"property": name, "requested": int(value), "readback": observed,
                  "flags": flags, "auto_requested": bool(auto),
                  "auto_active": bool(flags & AUTO) if auto_capable else False}
        if mode == AUTO:
            # In automatic mode the live value is driver-chosen feedback; the
            # mode flag is the confirmation.
            result["status"] = "confirmed" if flags & AUTO else "clamped"
            if not flags & AUTO:
                result["reason"] = "driver did not engage the automatic mode"
        elif observed == int(value) and not (auto_capable and flags & AUTO):
            result["status"] = "confirmed"
        else:
            result["status"] = "clamped"
            result["reason"] = ("driver reports %d after writing %d" % (observed, int(value))
                                if observed != int(value) else
                                "driver kept the automatic mode engaged")
        return result
    finally:
        release(interface)


def set_properties(source, writes):
    """Write several properties in request order.  Each entry is
    (name, value, auto).  Never raises for driver behavior — every outcome is
    reported per property."""
    return [_write_one(source, name, value, auto) for name, value, auto in writes]


def snapshot(source):
    """Pre-edit snapshot: value AND auto/manual flags for every writable
    property.  Restoration keys on this exact shape."""
    snap = {}
    for name, caps in enumerate_capabilities(source).items():
        if not caps["manual"] and not caps["auto"]:
            continue
        snap[name] = {"value": caps["value"], "flags": caps["flags"]}
    return snap


def restore(source, snap):
    """Best-effort restoration of a snapshot, property by property.

    Automatic-mode restorations write the mode flag; manual restorations write
    value+mode.  Manual values are restored before re-enabling automatic modes
    so a driver that keeps its last manual position underneath auto ends in the
    closest observable state.  Returns per-property results."""
    if not isinstance(snap, dict) or not snap:
        return [{"property": None, "status": "rejected", "reason": "empty or missing snapshot"}]
    writes = []
    for name, state in snap.items():
        if name not in PROPERTY_DEFS:
            continue
        flags = int(state.get("flags", MANUAL))
        auto = bool(flags & AUTO)
        writes.append((name, int(state.get("value", 0)), auto))
    # manual entries first, auto entries last (see docstring)
    writes.sort(key=lambda item: 1 if item[2] else 0)
    return set_properties(source, writes)


def driver_defaults(source):
    """Driver defaults: the advertised default value for every writable
    property, with automatic mode engaged where the driver supports it (the
    shipping state of UVC devices), manual otherwise."""
    caps = enumerate_capabilities(source)
    writes = []
    for name in PROPERTY_ORDER:
        entry = caps.get(name)
        if not entry or not entry["manual"]:
            continue
        auto = bool(entry["auto"])
        writes.append((name, entry["default"], auto))
    return set_properties(source, writes)


# --------------------------------------------------------------------------
# Serialized control executor.  One instance per control session; ops run in
# submission order on a single thread so driver state is never raced.
# Consecutive writes to the same property coalesce — the newest value wins,
# which is the only honest behavior while a slider is dragging.
# --------------------------------------------------------------------------

class ControlExecutor:
    def __init__(self, source_provider, report, sampler=None, guard=None):
        """source_provider(expected_identity) -> (source_ptr, actual_identity)
        or raises KeyError when the target is not currently controlled.
        report(op_id, payload) emits one result.  sampler, when present, is a
        callable(seconds, cancel_event) -> list of frames for AutoTUNE.  guard,
        when given, is a lock held for the whole execution of every operation
        so the owning capture pipeline cannot close the device mid-call."""
        self.source_provider = source_provider
        self.report = report
        self.sampler = sampler
        self.guard = guard
        self.lock = threading.Lock()
        self.pending = []
        self.wake = threading.Event()
        self.cancel = threading.Event()
        self.closed = False
        self.thread = threading.Thread(target=self._run, name="HYBRATRIX-CONTROL", daemon=True)
        self.thread.start()

    def submit(self, op_id, op):
        with self.lock:
            if self.closed:
                self.report(op_id, {"op": op.get("op"), "status": "unavailable",
                                    "reason": "control session closed"})
                return False
            if op.get("op") == "cancel":
                self.cancel.set()
                # cancel jumps the queue: it must land before pending sampling
                self.pending.insert(0, (op_id, op))
            elif op.get("op") == "set":
                # coalesce trailing writes per property: newest value wins
                merged = dict(op.get("writes") or {})
                kept = []
                for existing_id, existing in self.pending:
                    if existing.get("op") == "set":
                        for prop in list((existing.get("writes") or {}).keys()):
                            if prop in merged:
                                existing["writes"].pop(prop)
                                existing["superseded"] = existing.get("superseded", []) + [prop]
                        if not existing["writes"]:
                            continue
                    kept.append((existing_id, existing))
                self.pending = kept
                self.pending.append((op_id, op))
            else:
                self.pending.append((op_id, op))
            self.wake.set()
            return True

    def close(self):
        with self.lock:
            self.closed = True
            self.cancel.set()
            self.pending = []
            self.wake.set()
        self.thread.join(timeout=2.0)

    def _run(self):
        while True:
            with self.lock:
                if self.closed:
                    return
                item = self.pending.pop(0) if self.pending else None
                if item is None:
                    self.wake.clear()
            if item is None:
                self.wake.wait(0.5)
                continue
            op_id, op = item
            try:
                payload = self.execute(op)
            except Exception as exc:
                payload = {"op": op.get("op"), "status": "error", "reason": str(exc)}
            payload.setdefault("op", op.get("op"))
            self.report(op_id, payload)

    def execute(self, op):
        if self.guard is None:
            return self._execute(op)
        with self.guard:
            return self._execute(op)

    def _execute(self, op):
        kind = op.get("op")
        identity = op.get("device")
        if kind == "cancel":
            return {"status": "cancelled"}
        source, actual = self.source_provider(identity)
        if identity and actual != identity:
            return {"status": "stale",
                    "reason": "control target changed before the operation ran; nothing was written"}
        if kind == "enumerate":
            return {"status": "ok", "device": actual,
                    "capabilities": enumerate_capabilities(source)}
        if kind == "snapshot":
            return {"status": "ok", "device": actual, "snapshot": snapshot(source)}
        if kind == "set":
            writes = []
            for name, request in (op.get("writes") or {}).items():
                if name not in PROPERTY_DEFS:
                    return {"status": "rejected", "reason": "unknown property " + str(name)}
                value = request.get("value", 0)
                auto = bool(request.get("auto", False))
                if isinstance(value, bool) or not isinstance(value, (int, float)):
                    return {"status": "rejected", "reason": "invalid value for " + name}
                writes.append((name, int(round(value)), auto))
            results = set_properties(source, writes)
            answer = {"status": "ok", "device": actual, "results": results}
            if op.get("superseded"):
                answer["superseded"] = sorted(set(op["superseded"]))
            return answer
        if kind == "restore":
            snap = op.get("snapshot")
            return {"status": "ok", "device": actual, "results": restore(source, snap)}
        if kind == "defaults":
            return {"status": "ok", "device": actual, "results": driver_defaults(source)}
        if kind == "autotune":
            return self._autotune(op, source, actual)
        if kind == "property_page":
            return self.property_page(op, source, actual)
        return {"status": "rejected", "reason": "unknown op " + str(kind)}

    # Sessions that can offer the driver's own settings dialog override this.
    def property_page(self, op, source, actual):
        return {"status": "unavailable",
                "reason": "this control session cannot show device settings"}

    def _autotune(self, op, source, actual):
        if self.sampler is None:
            return {"status": "unavailable", "reason": "no frame source is available to analyze"}
        seconds = op.get("seconds", 3.0)
        if not 1.0 <= float(seconds) <= 8.0:
            seconds = 3.0
        self.cancel.clear()
        sample = self.sampler(float(seconds), self.cancel)
        if self.cancel.is_set():
            return {"status": "cancelled", "reason": "analysis was cancelled before completion"}
        frames = sample["frames"]
        if len(frames) < 6:
            return {"status": "inconclusive",
                    "reason": "only %d usable frames arrived in the sampling window" % len(frames)}
        caps = enumerate_capabilities(source) if source else {}
        analysis = analyze_frames(frames, caps)
        elapsed = max(1e-6, sample["elapsed"])
        analysis["device"] = actual
        analysis["status"] = "ok"
        analysis["cadence"] = {"frames": len(frames), "seconds": round(elapsed, 3),
                               "delivered_fps": round(len(frames) / elapsed, 2),
                               "mode": sample.get("mode")}
        return analysis


# --------------------------------------------------------------------------
# AutoTUNE — reversible one-shot calibration analysis.
# Pure statistics over frames the pipeline already receives; no face-specific
# assumptions, no target skin brightness, no exact white balance inference.
# --------------------------------------------------------------------------

def frame_statistics(frame, np):
    """Histogram-level facts about one BGR frame.  Luminance is the Rec. 601
    luma approximation; clipping/crush fractions count pixels whose luma sits
    at the encode rails."""
    lum = (frame[:, :, 0].astype(np.float32) * 0.114 +
           frame[:, :, 1].astype(np.float32) * 0.587 +
           frame[:, :, 2].astype(np.float32) * 0.299)
    total = float(lum.size)
    flat = lum.reshape(-1)
    return {
        "mean": float(flat.mean()),
        "p5": float(np.percentile(flat, 5)),
        "p50": float(np.percentile(flat, 50)),
        "p95": float(np.percentile(flat, 95)),
        "clip": float((flat >= 252).sum()) / total,
        "crush": float((flat <= 4).sum()) / total,
    }


def analyze_frames(frames, capabilities=None, np_module=None):
    """Analyze a bounded window of frames.  Returns findings in plain language
    plus bounded proposals keyed to driver-supported properties only.

    A bright lamp behind a correctly exposed face must NOT trigger an exposure
    finding: clipping findings require both a large clipped area and a high
    median luminance, not a small hot region."""
    if np_module is None:
        import numpy as np_module
    np = np_module
    rows = [frame_statistics(frame, np) for frame in frames]
    means = [row["mean"] for row in rows]
    clips = [row["clip"] for row in rows]
    crushes = [row["crush"] for row in rows]
    p50s = [row["p50"] for row in rows]
    findings = []
    proposals = []
    caps = capabilities or {}

    mean_of_means = sum(means) / len(means)
    heavy_clip = sum(1 for c in clips if c > 0.06) / len(clips)
    typical_p50 = sorted(p50s)[len(p50s) // 2]
    persistent_crush = sum(1 for c in crushes if c > 0.05) / len(crushes)
    dark_median = typical_p50 < 55

    # 1. persistent highlight clipping with a genuinely hot scene — the lamp
    # counterexample keeps median luminance moderate and clips a small area.
    if heavy_clip > 0.7 and typical_p50 > 175:
        findings.append({
            "id": "highlight-clipping",
            "summary": "Highlights are clipped across most of the frame in nearly every sampled frame.",
            "detail": "Large bright areas reach the maximum pixel value, so detail there is permanently lost.",
        })
        if caps.get("exposure", {}).get("manual") and not caps.get("exposure", {}).get("auto_active"):
            cur = caps["exposure"]["value"]
            target = max(caps["exposure"]["min"], cur - 1)
            if target != cur:
                proposals.append({"property": "exposure", "value": target, "auto": False,
                                  "reason": "one exposure step darker to recover highlight detail",
                                  "bounded": True})
        elif caps.get("exposure", {}).get("auto") and caps.get("exposure", {}).get("auto_active"):
            findings[-1]["detail"] += (" Automatic exposure is already engaged; the scene may simply be "
                                       "brighter than the meter expects. Manual compensation is available in Camera.")

    # 2. heavily compressed shadows with a dark median
    if persistent_crush > 0.7 and dark_median:
        findings.append({
            "id": "shadow-crush",
            "summary": "Shadow detail is crushed to black in most of the frame.",
            "detail": "Large dark areas sit at the minimum pixel value; raising gain or exposure slightly can recover visible detail.",
        })
        if caps.get("exposure", {}).get("manual") and not caps.get("exposure", {}).get("auto_active"):
            cur = caps["exposure"]["value"]
            target = min(caps["exposure"]["max"], cur + 1)
            if target != cur:
                proposals.append({"property": "exposure", "value": target, "auto": False,
                                  "reason": "one exposure step brighter to lift crushed shadows",
                                  "bounded": True})
        elif caps.get("gain", {}).get("manual"):
            cur = caps["gain"]["value"]
            span = caps["gain"]["max"] - caps["gain"]["min"]
            step_up = max(caps["gain"]["step"], span // 8)
            target = min(caps["gain"]["max"], cur + step_up)
            if target != cur:
                proposals.append({"property": "gain", "value": target, "auto": False,
                                  "reason": "a small gain increase to lift shadow detail",
                                  "bounded": True})

    # 3. unstable brightness across the window
    if len(means) >= 6:
        avg = sum(means) / len(means)
        if avg > 8:
            variance = sum((m - avg) ** 2 for m in means) / len(means)
            cv = (variance ** 0.5) / avg
            if cv > 0.12:
                findings.append({
                    "id": "unstable-brightness",
                    "summary": "Brightness fluctuated noticeably during the sampling window.",
                    "detail": "Frame brightness swung by more than 12% around its average. "
                              "This is normal with automatic exposure hunting; with manual exposure it suggests changing light.",
                    "cv": cv,
                })
                if caps.get("exposure", {}).get("auto") and not caps.get("exposure", {}).get("auto_active"):
                    proposals.append({"property": "exposure", "value": caps["exposure"]["value"], "auto": True,
                                      "reason": "automatic exposure can track the changing light",
                                      "bounded": True})

    if not findings:
        findings.append({
            "id": "balanced",
            "summary": "No persistent clipping, crush or instability detected in the sampling window.",
            "detail": "The analyzed frames hold highlight and shadow detail within measurable bounds.",
        })
    return {
        "findings": findings,
        "proposals": proposals,
        "statistics": {
            "frames": len(rows),
            "mean_luminance": mean_of_means,
            "median_luminance": typical_p50,
            "clip_fraction_max": max(clips),
            "crush_fraction_max": max(crushes),
        },
    }


def compare_statistics(before_rows, after_rows):
    """Plain-language before/after comparison for an AutoTUNE trial."""
    def digest(rows):
        return {
            "mean": sum(r["mean"] for r in rows) / len(rows),
            "clip": max(r["clip"] for r in rows),
            "crush": max(r["crush"] for r in rows),
        }
    b, a = digest(before_rows), digest(after_rows)
    return {
        "mean_before": b["mean"], "mean_after": a["mean"],
        "clip_before": b["clip"], "clip_after": a["clip"],
        "crush_before": b["crush"], "crush_after": a["crush"],
        "brightness_delta": a["mean"] - b["mean"],
        "clip_delta": a["clip"] - b["clip"],
        "crush_delta": a["crush"] - b["crush"],
    }


# --------------------------------------------------------------------------
# Software lighting — fused per-channel LUT treatment of the finished frame.
#
# Parameter semantics (UI units, -100..100, neutral 0):
#   brightness  exposure compensation in EV: gain 2^(v/100), +/-1 EV at extremes
#   warmth      channel rebalancing: at +100 red x1.22 blue x0.82, inverse at
#               negative extremes; green holds to preserve luminance balance
#   contrast    linear contrast around a 50% pivot: factor 1 + v/100*0.6
#
# Composition order per channel: exposure gain, then contrast around the
# pivot, then the warmth channel gain.  All three fuse into one 256-entry LUT
# per channel, so the per-frame cost is a single lookup pass — and exactly
# zero cost when neutral or bypassed.
# --------------------------------------------------------------------------

def lighting_is_neutral(brightness, warmth, contrast):
    return brightness == 0 and warmth == 0 and contrast == 0


def build_lighting_lut(brightness, warmth, contrast, np):
    if lighting_is_neutral(brightness, warmth, contrast):
        return None
    exposure_gain = 2.0 ** (brightness / 100.0)
    contrast_factor = 1.0 + contrast / 100.0 * 0.6
    if contrast < 0:
        contrast_factor = max(0.4, contrast_factor)
    warm = warmth / 100.0
    # BGR order — the pipeline frame is BGR
    channel_gains = (1.0 - warm * 0.18, 1.0 - abs(warm) * 0.03, 1.0 + warm * 0.22)
    base = np.arange(256, dtype=np.float32)
    lut = np.empty((256, 3), dtype=np.uint8)
    for channel in range(3):
        values = base * exposure_gain
        values = (values - 128.0) * contrast_factor + 128.0
        values = values * channel_gains[channel]
        lut[:, channel] = np.clip(np.round(values), 0, 255).astype(np.uint8)
    # detect a numerically identity lut (tiny values rounding away)
    identity = np.arange(256, dtype=np.uint8)
    if all(np.array_equal(lut[:, c], identity) for c in range(3)):
        return None
    return lut


def apply_lighting(frame, lut, np, cv=None):
    """Apply a fused LUT to a BGR frame, returning a NEW array.  The input is
    never mutated — passthrough frames may share memory with the raw camera
    mailbox.  cv2's native multi-channel LUT (~1 ms at 720p) is preferred;
    the numpy path exists for hosts without cv2."""
    if cv is not None:
        table = getattr(apply_lighting, "_table_cache", None)
        if table is None or table[0] is not lut:
            table = (lut, np.ascontiguousarray(lut.reshape(256, 1, 3)))
            apply_lighting._table_cache = table
        return cv.LUT(frame, table[1])
    out = np.empty_like(frame)
    for channel in range(3):
        out[:, :, channel] = lut[:, channel][frame[:, :, channel]]
    return out


def lighting_active(brightness, warmth, contrast, enabled, compare_bypass):
    """Whether the processing pass runs at all.  Neutral parameters or a
    disabled/compare state skip the pass entirely — zero cost."""
    if not enabled or compare_bypass:
        return False
    return not lighting_is_neutral(brightness, warmth, contrast)
