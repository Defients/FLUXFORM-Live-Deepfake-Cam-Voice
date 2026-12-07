"""OCULATRIX settings shared by the camera panel, YAML loader and renderer."""
from math import isfinite
from pathlib import Path
import os
import tempfile

import yaml


# Field order also defines the live panel. Signed controls use -1..1.
GROUPS = {
    "Morph": ("width", "upper_open", "lower_open", "outer_tilt", "inner_tilt",
              "almond", "upper_arch", "lower_curve"),
    "Optics": ("iris_size", "iris_brightness", "iris_saturation", "iris_contrast",
               "iris_clarity", "iris_warmth", "iris_recolor", "ring_strength",
               "ring_width", "ring_softness"),
    "Sclera": ("sclera_light", "sclera_red", "sclera_neutral"),
    "Orbit": ("under_light", "trough", "texture", "upper_shadow"),
    "Brows": ("brow_lift", "brow_arch", "brow_tail", "brow_inner"),
    "Lashes": ("upper_lash", "lower_lash", "outer_lash"),
    "Balance": ("left_gain", "right_gain", "symmetry"),
}
SIGNED = set(GROUPS["Morph"] + GROUPS["Brows"] + GROUPS["Optics"][:4] + ("iris_warmth",))
DEFAULT = {key: 0. for keys in GROUPS.values() for key in keys}
DEFAULT.update(left={}, right={}, enabled=False, strength=1., debug=False, linked=True, left_gain=1.,
               right_gain=1., ring_width=.4, ring_softness=.6, color="#75928e", preset="Custom")
PRESETS = {
    "Natural": dict(upper_open=.10, iris_contrast=.12, under_light=.15),
    "Soft Feminine": dict(width=.18, upper_open=.42, lower_open=.12, almond=.32,
                          outer_tilt=.30, brow_tail=.18, upper_lash=.24,
                          iris_contrast=.16, under_light=.32, trough=.18),
    "Expressive": dict(width=.32, upper_open=.58, lower_open=.22, outer_tilt=.25,
                       upper_arch=.32, iris_size=.30, iris_contrast=.25, upper_lash=.25),
    "Defined": dict(upper_lash=.58, lower_lash=.18, outer_lash=.45,
                    iris_contrast=.38, iris_clarity=.25, ring_strength=.32, trough=.24),
    "Performance": dict(upper_open=.38, width=.15, almond=.24, outer_tilt=.22),
    "Custom": {},
}
NON_EFFECT = {"left_gain", "right_gain", "ring_width", "ring_softness"}
EFFECTS = set(DEFAULT) - NON_EFFECT - {"left","right","enabled","strength","debug","linked","color","preset"}


def resolve(values=None):
    if values is None:
        values = {}
    if not isinstance(values, dict):
        raise ValueError("ocular must be a YAML mapping")
    unknown = set(values) - set(DEFAULT)
    if unknown:
        raise ValueError("Unknown ocular settings: " + ", ".join(sorted(unknown)))
    name = values.get("preset", "Custom")
    if name not in PRESETS:
        raise ValueError("Unknown ocular preset: " + str(name))
    result = dict(DEFAULT, **PRESETS[name])
    result.update(values)
    for key, value in result.items():
        if key in ("left","right"):
            if not isinstance(value,dict) or set(value)-(EFFECTS-{"symmetry"}):
                raise ValueError("ocular." + key + " must contain known eye controls")
            for k,v in value.items():
                low = -1 if k in SIGNED else 0
                if type(v) not in (int,float) or not isfinite(v) or not low <= v <= 1:
                    raise ValueError("Invalid side override: "+k)
        elif key in ("enabled", "debug", "linked"):
            if type(value) is not bool:
                raise ValueError("ocular." + key + " must be true or false")
        elif key == "color":
            if not isinstance(value, str) or len(value) != 7 or value[0] != "#" or any(
                c not in "0123456789abcdefABCDEF" for c in value[1:]):
                raise ValueError("ocular.color must be #RRGGBB")
        elif key != "preset":
            low = -1 if key in SIGNED else 0
            if type(value) not in (int, float) or not isfinite(value) or not low <= value <= 1:
                raise ValueError("ocular.{} must be {}..1".format(key, low))
    return result


def sidecar(path):
    p = Path(path)
    return p.with_name(p.stem + ".ocular.yaml")


def load_profile(config, source):
    saved = sidecar(source)
    if saved.is_file():
        return resolve(yaml.safe_load(saved.read_text(encoding="utf-8")))
    return resolve(config.get("ocular"))


def save_profile(values, source):
    path = sidecar(source)
    fd, tmp = tempfile.mkstemp(dir=str(path.parent), prefix=path.name, suffix=".tmp")
    try:
        with os.fdopen(fd, "w", encoding="utf-8") as f:
            yaml.safe_dump(resolve(values), f, sort_keys=False)
        os.replace(tmp, path)
    finally:
        if os.path.exists(tmp):
            os.unlink(tmp)

