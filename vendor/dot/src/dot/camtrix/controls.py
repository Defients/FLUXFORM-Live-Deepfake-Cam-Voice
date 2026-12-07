"""Only advertise driver controls that return both capabilities and current values."""
import ctypes as C
import sys

from .windows import P, U32, call, check, guid, ref, release, vcall


PROPERTY_SETS = (
    ("c6e13370-30ac-11d0-a18c-00a0c9118956",
     {0: "pan", 1: "tilt", 3: "zoom", 4: "exposure", 6: "focus"}),
    ("c6e13360-30ac-11d0-a18c-00a0c9118956",
     {0: "brightness", 1: "contrast", 3: "saturation", 4: "sharpness",
      7: "white_balance", 8: "backlight", 9: "gain"}),
)
AUTO_NAMES = {"exposure": "auto_exposure", "focus": "autofocus", "white_balance": "auto_white_balance"}
AUTO, MANUAL = 1, 2
L = C.c_long


def get_control(interface, prop):
    current, flags = L(), L()
    if call(interface, 5, (L, P, P), prop, ref(current), ref(flags)) < 0:
        return None
    return current.value, flags.value


def restore_control(interface, prop, original, name):
    try:
        hr = call(interface, 4, (L, L, L), prop, *original)
        if hr < 0:
            print("[CAMTRIX] Camera declined to restore %s (0x%08X)" % (name, hr & 0xFFFFFFFF),
                  file=sys.stderr)
    finally:
        release(interface)


def camera_controls(source, requested, cleanup=None):
    inventory, applied = {}, set()
    for iid, properties in PROPERTY_SETS:
        interface = P()
        if call(source, 0, (P, P), ref(guid(iid)), ref(interface)) < 0:
            continue
        try:
            for prop, name in properties.items():
                values = [L() for _ in range(5)]
                if call(interface, 3, (L, P, P, P, P, P), prop, *map(ref, values)) < 0:
                    continue
                state = get_control(interface, prop)
                if state is None:
                    continue
                low, high, step, default, modes = [v.value for v in values]
                auto = AUTO_NAMES.get(name)
                desired = {key: requested[key] for key in (name, auto) if key in requested}
                if desired:
                    value, flags = state
                    enabled = desired.get(auto)
                    if enabled not in (None, 0, 1):
                        raise ValueError("%s requires 0 or 1" % auto)
                    if enabled and name in desired:
                        raise ValueError("Cannot set %s manually while enabling %s" % (name, auto))
                    target = desired.get(name, value)
                    mode = AUTO if enabled else MANUAL
                    if not modes & mode or int(target) != target or not low <= target <= high:
                        raise ValueError("Unsupported driver value or mode for %s" % name)
                    if mode == MANUAL and step > 0 and (target - low) % step:
                        raise ValueError("Driver value for %s must align to its reported step" % name)
                    vcall(interface, 1, result=U32)(interface)
                    cleanup.callback(restore_control, interface, prop, state, name)
                    check(call(interface, 4, (L, L, L), prop, int(target), mode), "Set " + name)
                    state = get_control(interface, prop)
                    if state is None or not state[1] & mode or (mode == MANUAL and state[0] != target):
                        raise OSError("Camera did not confirm the requested %s" % name)
                    applied.update(desired)
                if modes & MANUAL:
                    inventory[name] = dict(min=low, max=high, step=step, default=default, current=state[0])
                if auto and modes & AUTO and modes & MANUAL:
                    inventory[auto] = dict(min=0, max=1, step=1, current=int(bool(state[1] & AUTO)))
        finally:
            release(interface)
    unavailable = sorted(set(requested) - applied)
    if unavailable:
        raise ValueError("Selected backend did not expose the requested controls: " + ", ".join(unavailable))
    return inventory
