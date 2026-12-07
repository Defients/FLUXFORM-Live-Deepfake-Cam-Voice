"""Separate, explicitly selected camera profiles. No default camera."""

import json
import os
from dataclasses import asdict, dataclass, field
from pathlib import Path
import re
import tempfile
from typing import Dict, Optional, Tuple, Union

import yaml


PIXELS = ("auto", "MJPG", "NV12", "YUY2", "UYVY", "RGB24", "RGB32", "ARGB32", "I420", "YV12")
CONTROLS = ("exposure", "auto_exposure", "gain", "focus", "autofocus", "white_balance",
            "auto_white_balance", "zoom", "brightness", "contrast", "saturation",
            "sharpness", "pan", "tilt", "backlight")


@dataclass(frozen=True)
class Settings:
    schema_version: int = 1
    device_id: Optional[str] = None
    device_name: Optional[str] = None
    camera_index: Optional[int] = None
    backend: str = "auto"
    engine: str = "native"
    resolution: Tuple[int, int] = (1280, 720)
    fps: Union[float, str] = 60
    pixel_format: str = "auto"
    allow_physical: bool = False
    mirror: bool = True
    crop: Optional[Tuple[int, int, int, int]] = None
    controls: Dict[str, float] = field(default_factory=dict)
    reconnect_attempts: int = 2
    startup_timeout: float = 8.0
    stall_timeout: float = 2.0

    def __post_init__(self):
        if type(self.schema_version) is not int or self.schema_version != 1:
            raise ValueError("Unsupported CAMTRIX profile schema")
        if sum(v is not None for v in (self.device_id, self.device_name, self.camera_index)) != 1:
            raise ValueError("Select exactly one camera device ID, name, or backend-specific index")
        if self.device_id is not None and (not isinstance(self.device_id, str)
                                           or not re.fullmatch(r"cam-[0-9a-f]{24}", self.device_id)):
            raise ValueError("Invalid CAMTRIX device ID")
        if self.device_name is not None and (not isinstance(self.device_name, str) or not self.device_name.strip()):
            raise ValueError("Camera name must be a nonempty exact device name")
        if self.backend not in ("auto", "msmf", "dshow") or self.engine not in ("native", "opencv"):
            raise ValueError("Invalid CAMTRIX backend or engine")
        if self.camera_index is not None:
            if type(self.camera_index) is not int or self.camera_index < 0 or self.backend == "auto":
                raise ValueError("Numerical camera selection requires a nonnegative index and explicit backend")
        if self.engine == "opencv" and (self.backend == "auto" or self.camera_index is None):
            raise ValueError("OpenCV compatibility requires an explicit backend and numerical index")
        if (not isinstance(self.resolution, (list, tuple)) or len(self.resolution) != 2
                or any(type(v) is not int or not 2 <= v <= 8192 for v in self.resolution)):
            raise ValueError("resolution must contain width and height from 2 to 8192")
        object.__setattr__(self, "resolution", tuple(self.resolution))
        if self.fps != "max" and not _number_between(self.fps, 1, 1000):
            raise ValueError("fps must be a positive camera rate or max")
        if self.pixel_format not in PIXELS:
            raise ValueError("Unsupported camera pixel format")
        if type(self.allow_physical) is not bool or type(self.mirror) is not bool:
            raise ValueError("allow_physical and mirror must be true or false")
        if self.crop is not None:
            if (not isinstance(self.crop, (list, tuple)) or len(self.crop) != 4
                    or any(type(v) is not int or v < 0 for v in self.crop)):
                raise ValueError("crop must be [x, y, width, height] in input pixels")
            x, y, w, h = self.crop
            if min(w, h) < 2 or x + w > self.resolution[0] or y + h > self.resolution[1]:
                raise ValueError("crop is outside the requested resolution")
            object.__setattr__(self, "crop", tuple(self.crop))
        if (not isinstance(self.controls, dict) or any(
                k not in CONTROLS or not _number_between(v, -1e6, 1e6) for k, v in self.controls.items())):
            raise ValueError("Invalid camera controls")
        object.__setattr__(self, "controls", self.controls.copy())
        if type(self.reconnect_attempts) is not int or not 0 <= self.reconnect_attempts <= 5:
            raise ValueError("reconnect_attempts must be 0 through 5")
        if not _number_between(self.startup_timeout, 1, 30) or not _number_between(self.stall_timeout, .5, 10):
            raise ValueError("Invalid startup or stall timeout")


def _number_between(value, low, high):
    return type(value) in (int, float) and low <= value <= high


def load(path):
    data = yaml.safe_load(Path(path).read_text(encoding="utf-8-sig"))
    if not isinstance(data, dict) or set(data) != {"camtrix"} or not isinstance(data["camtrix"], dict):
        raise ValueError("Expected a CAMTRIX settings file with a camtrix mapping")
    return Settings(**data["camtrix"])


def save(path, settings):
    path = Path(path)
    # JSON is a valid YAML subset and preserves the same portable scalar types.
    body = json.dumps({"camtrix": asdict(settings)}, indent=2, allow_nan=False)
    with tempfile.NamedTemporaryFile(mode="w", encoding="utf-8", dir=str(path.parent),
                                     prefix=".camtrix-", delete=False) as stream:
        temp = Path(stream.name)
    try:
        temp.write_text(body + "\n", encoding="utf-8")
        os.replace(temp, path)
    finally:
        if temp.exists():
            temp.unlink()
