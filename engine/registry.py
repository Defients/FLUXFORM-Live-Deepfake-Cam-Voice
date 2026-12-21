"""Single-source parameter registry shared by FLUXFORM and the DOT engine.

Loads ``parameter_registry.json`` once per worker and validates live command
payloads against it. Every parameter id, domain and preset lives in the JSON
file — there is no duplicated list here.
"""
import json
import re
from pathlib import Path

HERE = Path(__file__).resolve().parent

COLOR_RE = re.compile(r"^#[0-9a-fA-F]{6}$")
_TOP_FIELDS = frozenset(("revision", "kind", "geometry", "gpen", "avatar", "avatar_generation",
                         "output_policy", "blemish_action", "camera_bypass", "lighting_bypass"))

PARAMS = {}
ORDER = []
PRESETS = {}
GROUPS = {}
TABS = {}
NEUTRAL = {}
LOADED_PATH = None


def load(path=None):
    global PARAMS, ORDER, PRESETS, GROUPS, TABS, NEUTRAL, LOADED_PATH
    path = Path(path) if path else HERE / "parameter_registry.json"
    doc = json.loads(path.read_text(encoding="utf-8"))
    if doc.get("schema_version") != 1:
        raise ValueError("parameter_registry.json: unsupported schema_version {!r}"
                         .format(doc.get("schema_version")))
    params = {}
    order = []
    groups = {}
    tabs = {}
    neutral = {}
    for entry in doc["parameters"]:
        pid = entry["id"]
        if pid in params:
            raise ValueError("parameter_registry.json: duplicate parameter {!r}".format(pid))
        if not isinstance(entry.get("label"), str) or not entry["label"]:
            raise ValueError("parameter_registry.json: {!r} missing label".format(pid))
        if entry.get("type") not in ("int", "decimal", "enum", "color", "bool"):
            raise ValueError("parameter_registry.json: {!r} bad type".format(pid))
        params[pid] = entry
        order.append(pid)
        groups.setdefault((entry["tab"], entry["group"]), []).append(pid)
        tabs.setdefault(entry["tab"], []).append(pid)
        neutral[pid] = entry["neutral"]
    PARAMS = params
    ORDER = order
    PRESETS = doc.get("presets", {})
    GROUPS = groups
    TABS = tabs
    NEUTRAL = neutral
    LOADED_PATH = path
    return PARAMS


def ensure_loaded():
    if not PARAMS:
        load()
    return PARAMS


def subsystem_ids(subsystem):
    return [p["id"] for p in PARAMS.values() if p["subsystem"] == subsystem]


def group_ids(tab, group):
    return list(GROUPS.get((tab, group), ()))


def tab_ids(tab):
    return list(TABS.get(tab, ()))


def all_ids():
    return list(ORDER)


def _validate_number(pid, p, value):
    if isinstance(value, bool) or not isinstance(value, (int, float)):
        raise ValueError("{}: expected a number, got {!r}".format(pid, value))
    lo = p.get("entry_min", p.get("min"))
    hi = p.get("entry_max", p.get("max"))
    if lo is not None and value < lo or hi is not None and value > hi:
        raise ValueError("{}: {} out of entry range [{}, {}]".format(pid, value, lo, hi))
    if p["type"] == "int":
        if float(value) != int(value):
            raise ValueError("{}: expected an integer, got {!r}".format(pid, value))
        return int(value)
    return round(float(value), p.get("precision", 2))


def validate_value(pid, value):
    """Validate one registry value; returns the cleaned value in UI units."""
    p = PARAMS.get(pid)
    if p is None:
        raise ValueError("unknown control {!r}".format(pid))
    kind = p["type"]
    if kind == "bool":
        if not isinstance(value, bool):
            raise ValueError("{}: expected bool, got {!r}".format(pid, value))
        return value
    if kind == "enum":
        if not isinstance(value, str) or value not in (p.get("options") or []):
            raise ValueError("{}: expected one of {}, got {!r}".format(pid, p.get("options"), value))
        return value
    if kind == "color":
        if not isinstance(value, str) or not COLOR_RE.match(value):
            raise ValueError("{}: expected #RRGGBB, got {!r}".format(pid, value))
        return value.lower()
    return _validate_number(pid, p, value)


def validate_values(values):
    """Validate a command ``geometry`` payload; returns a cleaned dict.

    Raises ValueError on the first invalid key/value — the caller turns it
    into a rejected ack (kind = 8).
    """
    if not isinstance(values, dict):
        raise ValueError("geometry payload must be an object")
    cleaned = {}
    for key, value in values.items():
        cleaned[key] = validate_value(key, value)
    return cleaned


def top_level_fields():
    return _TOP_FIELDS


def neutral_values():
    return dict(NEUTRAL)


def preset_names(group):
    presets = PRESETS.get(group) or {}
    return list(presets.get("order") or [])


def preset_values(group, name):
    presets = PRESETS.get(group) or {}
    values = presets.get(name)
    return dict(values) if isinstance(values, dict) else None
