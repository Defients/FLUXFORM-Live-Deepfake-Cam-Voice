"""Versioned NEOTRIX profiles. Slider values are signed strength percentages."""

from dataclasses import dataclass, field
import json
from pathlib import Path
from tempfile import NamedTemporaryFile


GEOMETRY = (
    'eye_width', 'eye_height', 'eye_roundness', 'iris_scale', 'eye_spacing',
    'eyebrow_geometry', 'nose_width', 'nose_length', 'midface_compression',
    'cheek_volume', 'cheek_contour', 'jaw_width', 'jaw_taper', 'chin_length',
    'chin_width', 'chin_curvature', 'lower_face_compression', 'forehead', 'temples',
)
APPEARANCE = ('brightness', 'uniformity', 'contrast', 'texture_preservation',
              'contour_softness', 'under_eye', 'warmth', 'redness')
PRESETS = {
    'neutral': {},
    'conservative': {'eye_width': 9, 'eye_height': 13, 'nose_width': -7,
                     'jaw_width': -10, 'chin_length': -9},
    'experimental': {'eye_width': 18, 'eye_height': 24, 'eye_roundness': 12,
                     'eye_spacing': 5, 'nose_width': -14, 'nose_length': -7,
                     'cheek_volume': 9, 'jaw_width': -18, 'jaw_taper': 7,
                     'chin_length': -16, 'lower_face_compression': 8,
                     'brightness': 8, 'under_eye': 8},
}


@dataclass
class Settings:
    version: int = 1
    enabled: bool = False
    preset: str = 'neutral'
    strength: int = 100
    geometry_stage: str = 'pre'
    temporal: bool = True
    pose_adaptation: bool = True
    geometry: dict = field(default_factory=dict)
    appearance: dict = field(default_factory=dict)

    @classmethod
    def from_preset(cls, name, enabled=False):
        defaults = PRESETS[name]
        return cls(enabled=enabled, preset=name,
                   geometry={key: defaults[key] for key in GEOMETRY if key in defaults},
                   appearance={key: defaults[key] for key in APPEARANCE if key in defaults})

    def validate(self):
        if type(self.version) is not int or self.version != 1:
            raise ValueError('Unsupported NEOTRIX profile version')
        if any(type(value) is not bool for value in (self.enabled, self.temporal, self.pose_adaptation)):
            raise ValueError('Enable, temporal and pose settings must be booleans')
        if self.preset not in (*PRESETS, 'personalized'):
            raise ValueError('Unknown NEOTRIX preset')
        if self.geometry_stage not in ('pre', 'post'):
            raise ValueError('Geometry stage must be pre or post')
        if type(self.strength) is not int or not 0 <= self.strength <= 100:
            raise ValueError('Strength must be an integer from 0 to 100')
        for group, allowed in ((self.geometry, GEOMETRY), (self.appearance, APPEARANCE)):
            if not isinstance(group, dict) or any(
                key not in allowed or type(value) is not int or not -100 <= value <= 100
                for key, value in group.items()
            ):
                raise ValueError('Invalid NEOTRIX control or value outside -100 to 100')
        return self

    def effective(self, section):
        if not self.enabled or self.strength == 0:
            return {}
        return {key: value * self.strength / 10000 for key, value in getattr(self, section).items() if value}

    def data(self):
        return dict(vars(self), geometry=dict(self.geometry), appearance=dict(self.appearance))


def load(path):
    return Settings(**json.loads(Path(path).read_text(encoding='utf-8-sig'))).validate()


def save(path, settings):
    path = Path(path)
    settings.validate()
    path.parent.mkdir(parents=True, exist_ok=True)
    with NamedTemporaryFile(mode='w', encoding='utf-8', dir=path.parent, delete=False) as stream:
        temporary = Path(stream.name)
    try:
        temporary.write_text(json.dumps(settings.data(), indent=2) + '\n', encoding='utf-8')
        temporary.replace(path)
    finally:
        if temporary.exists():
            temporary.unlink()
