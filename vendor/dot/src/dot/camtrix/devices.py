"""Camera identity, format negotiation, and backend-specific discovery."""

from dataclasses import asdict, dataclass
import hashlib
import re
from typing import Optional


@dataclass(frozen=True)
class Device:
    backend: str
    index: int
    name: Optional[str]
    path: Optional[str]
    hardware: Optional[int] = None

    @property
    def identity(self):
        if not self.path:
            return None
        path = self.path.casefold()
        if path.startswith("@device:pnp:"):
            path = path[len("@device:pnp:"):]
        if path.startswith("\\\\?\\"):
            # These two interface categories expose the same PnP instance and
            # endpoint reference through the two Windows capture APIs.
            path = re.sub(r"#\{(?:e5323777-f976-4f5b-9b55-b94699c46e44|65e8773d-8f56-11d0-a3b9-00a0c9223196)\}(?=\\|$)", "",
                          path, count=1)
        return "cam-" + hashlib.sha256(path.encode("utf-8")).hexdigest()[:24]

    @property
    def classification(self):
        path = (self.path or "").casefold()
        if path.startswith("@device:sw:") or "#vcamdevapi#" in path:
            return "virtual"
        if (self.name or "").casefold() in ("snap camera", "camo", "obs virtual camera"):
            return "virtual"
        if self.hardware == 1 or path.startswith(("\\\\?\\usb#", "@device:pnp:\\\\?\\usb#")):
            return "physical"
        if self.hardware == 0:
            return "software"
        return "unknown"

    def report(self):
        return dict(asdict(self), device_id=self.identity, classification=self.classification,
                    availability="enumerated")


@dataclass(frozen=True)
class Mode:
    width: int
    height: int
    fps: Optional[float]
    pixel_format: str
    min_fps: Optional[float] = None
    max_fps: Optional[float] = None


def inventory():
    from .windows import enumerate_dshow, enumerate_msmf
    devices, errors = [], {}
    for backend, enumerate_devices in (("msmf", enumerate_msmf), ("dshow", enumerate_dshow)):
        try:
            devices.extend(enumerate_devices())
        except (OSError, RuntimeError) as exc:
            errors[backend] = str(exc)
    return devices, errors


def resolve(devices, settings):
    # Name lookup is a one-time bootstrap. Fallback and reconnect use path identity.
    if settings.device_id:
        selected = [device for device in devices if device.identity == settings.device_id]
    elif settings.device_name:
        selected = [device for device in devices
                    if device.identity and (device.name or "").casefold() == settings.device_name.casefold()
                    and (settings.backend == "auto" or device.backend == settings.backend)]
        if len({device.identity for device in selected}) > 1:
            raise ValueError("Camera name is ambiguous; select a device ID from the probe")
        if selected and settings.backend == "auto":
            selected = [device for device in devices if device.identity == selected[0].identity]
    else:
        selected = [device for device in devices
                    if device.backend == settings.backend and device.index == settings.camera_index]
    if settings.backend != "auto":
        selected = [device for device in selected if device.backend == settings.backend]
    if not selected or not selected[0].identity:
        raise ValueError("Selected camera has no matching persistent Windows endpoint")
    if len({device.identity for device in selected}) != 1:
        raise ValueError("Camera selection resolved to multiple endpoints")
    if len({device.backend for device in selected}) != len(selected):
        raise ValueError("The camera identity maps to multiple endpoints on the same backend")
    return selected


def compatible_rate(mode, requested):
    if requested == "max":
        return mode.max_fps or mode.fps
    if mode.fps is not None and abs(mode.fps - requested) <= max(.1, requested * .002):
        return mode.fps
    if mode.min_fps is not None and mode.max_fps is not None and mode.min_fps <= requested <= mode.max_fps:
        return requested
    return None


def negotiate(modes, settings, formats):
    """Rank exact-size modes. Report unsupported requests instead of lowering them."""
    options = []
    for mode, token in modes:
        if (mode.width, mode.height) != settings.resolution or mode.pixel_format not in formats:
            continue
        if settings.pixel_format != "auto" and mode.pixel_format != settings.pixel_format:
            continue
        rate = compatible_rate(mode, settings.fps)
        if rate is not None:
            options.append((mode, token, rate))
    return sorted(options, key=lambda item: (
        -item[2] if settings.fps == "max" else 0, formats.index(item[0].pixel_format)))
