"""Import helper so first-party DOT submodules stay testable in a public core.

The vendored dot package executes an unconditional ``gpen.face_enhancement``
import chain in its package ``__init__`` files.  In a checkpoint-free public
core that permission-restricted implementation is absent *by design* (see
docs/sanctum/RESTORATION_RIGHTS_REVIEW.md), so ``import dot`` fails before any
first-party module is even reached.

The modules the tests validate here (``reverse2original`` compositing math,
``ocular_settings`` parameter data) do not use restoration at all; the import
failure is incidental package-initialisation coupling, not a functional
dependency.  This helper tries the honest import first and, only when it fails
specifically because the restricted GPEN implementation is absent, bypasses
the package-initialisation chain so the exact same production module files are
still validated as written.  It changes no production behavior, is test
tooling only, and must never be imported by engine code.
"""
import sys
import types
from pathlib import Path


def _shim_package_chain(dot_src):
    dot_src = Path(dot_src).resolve()
    parent = str(dot_src.parent)
    if parent not in sys.path:
        sys.path.insert(0, parent)
    segments = {
        "dot": dot_src,
        "dot.simswap": dot_src / "simswap",
        "dot.simswap.util": dot_src / "simswap" / "util",
    }
    for name, path in segments.items():
        if name not in sys.modules:
            pkg = types.ModuleType(name)
            pkg.__path__ = [str(path)]
            pkg.__doc__ = "test shim bypassing package __init__ (public core)"
            sys.modules[name] = pkg


def import_dot_module(dot_src, module_name):
    """Import ``module_name`` from the vendored tree at ``dot_src``.

    Returns the module.  Raises the original ImportError when the failure is
    unrelated to the absent GPEN restoration implementation.
    """
    dot_src = Path(dot_src).resolve()
    parent = str(dot_src.parent)
    if parent not in sys.path:
        sys.path.insert(0, str(parent))
    try:
        return __import__(module_name, fromlist=["*"])
    except ImportError as exc:
        if "gpen" not in str(exc):
            raise
        first_error = exc
    _shim_package_chain(dot_src)
    try:
        return __import__(module_name, fromlist=["*"])
    except ImportError:
        # Surface the original (pre-shim) error: it describes the real
        # package state; the shim failure would only obscure it.
        raise first_error
