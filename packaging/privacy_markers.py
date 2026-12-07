"""Machine-private marker discovery shared by the publication and release scanners.

Personal identifiers (account names, private folder names) must never be
committed just so a scanner can look for them.  Generic markers live here;
machine-specific ones are derived at runtime from the current account and the
repository location, plus two optional untracked sources:

- ``FLUXFORM_PRIVATE_MARKERS``: ``;``-separated extra markers
- ``packaging/publication-markers.local.txt``: one marker per line (gitignored,
  never staged)
"""
import os
from pathlib import Path

LOCAL_FILE = Path(__file__).resolve().parent / "publication-markers.local.txt"

GENERIC_MARKERS = (
    "OneDrive", "C:/dot", "C:\\dot", "C:/myProjects", "C:\\myProjects",
    "C:/Voice-Cloning", "C:\\Voice-Cloning", "C:/Python315", "C:\\Python315",
)

# Account names that are generic on every Windows machine / CI runner.
_GENERIC_ACCOUNTS = {"", "runneradmin", "runner", "administrator", "user", "public", "default"}


def private_markers(root=None):
    found = []
    for var in ("USERNAME", "USER"):
        value = os.environ.get(var, "").strip()
        if value.lower() not in _GENERIC_ACCOUNTS and len(value) >= 3:
            found.append(value)
    home = os.environ.get("USERPROFILE") or os.path.expanduser("~")
    name = Path(home).name if home else ""
    if name.lower() not in _GENERIC_ACCOUNTS and len(name) >= 3:
        found.append(name)
    for value in os.environ.get("FLUXFORM_PRIVATE_MARKERS", "").split(";"):
        if value.strip():
            found.append(value.strip())
    if LOCAL_FILE.is_file():
        for line in LOCAL_FILE.read_text(encoding="utf-8").splitlines():
            line = line.strip()
            if line and not line.startswith("#"):
                found.append(line)
    if root is not None:
        for part in Path(root).resolve().parts[1:]:
            if part.lower() == name.lower():
                found.append(part)
    seen, out = set(), []
    for m in found:
        if m.lower() not in seen:
            seen.add(m.lower())
            out.append(m)
    return out


def all_markers(root=None):
    """Byte markers for scanning: generic + machine-private (never persisted)."""
    return [m.encode("utf-8") for m in GENERIC_MARKERS + tuple(private_markers(root))]
